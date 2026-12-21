// Ported from TypeScript v7.1.2: tsc/internal/modulespecifiers/preferences.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.ModuleSpecifiers;

/// <summary>Go: <c>modulespecifiers.ModuleSpecifierPreferences</c>.</summary>
public struct ModuleSpecifierPreferences
{
    internal RelativePreferenceKind relativePreference;
    internal Func<ModuleKind, ModuleSpecifierEnding[]> getAllowedEndingsInPreferredOrder;
    internal string[]? excludeRegexes;
}

public static partial class ModuleSpecifiersUtil
{
    /// <summary>
    /// Go: <c>modulespecifiers.shouldAllowImportingTsExtension</c>.
    /// Program errors validate that `noEmit` or `emitDeclarationOnly` is also set,
    /// so this function doesn't check them to avoid propagating errors.
    /// </summary>
    internal static bool ShouldAllowImportingTsExtension(CompilerOptions compilerOptions, RootedFilePath fromFileName) =>
        compilerOptions.GetAllowImportingTsExtensions() || fromFileName.IsDeclarationFile();

    /// <summary>Go: <c>modulespecifiers.usesExtensionsOnImports</c>.</summary>
    internal static bool UsesExtensionsOnImports(SourceFileForSpecifierGeneration file)
    {
        foreach (Node @ref in file.Imports().AsSpan())
        {
            string text = @ref.Text();
            if (TsPathUtil.PathIsRelative(text) && !TsPathUtil.FileExtensionIsOneOf(text, TsPathUtil.ExtensionsNotSupportingExtensionlessResolution))
            {
                return TsPathUtil.HasTSFileExtension(text) || TsPathUtil.HasJSFileExtension(text);
            }
        }
        return false;
    }

    /// <summary>Go: <c>modulespecifiers.inferPreference</c>.</summary>
    internal static ModuleSpecifierEnding InferPreference(
        ModuleKind resolutionMode,
        SourceFileForSpecifierGeneration? sourceFile,
        bool moduleResolutionIsNodeNext)
    {
        bool usesJsExtensions = false;
        Node[]? specifiers = null;
        if (sourceFile is not null && sourceFile.Imports().Length > 0)
        {
            specifiers = sourceFile.Imports();
        }
        else if (sourceFile is not null && sourceFile.IsJS())
        {
            // !!! TODO: JS support
            // specifiers = core.Map(getRequiresAtTopOfFile(sourceFile), func(d *ast.Node) *ast.Node { return d.arguments[0] })
        }

        foreach (Node specifier in specifiers.AsSpan())
        {
            string path = specifier.Text();
            if (TsPathUtil.PathIsRelative(path))
            {
                // !!! TODO: proper resolutionMode support
                if (moduleResolutionIsNodeNext && resolutionMode == ResolutionMode.CommonJS /* && getModeForUsageLocation(sourceFile!, specifier, compilerOptions) === ModuleKind.ESNext */)
                {
                    // We're trying to decide a preference for a CommonJS module specifier, but looking at an ESM import.
                    continue;
                }
                if (TsPathUtil.FileExtensionIsOneOf(path, TsPathUtil.ExtensionsNotSupportingExtensionlessResolution))
                {
                    // These extensions are not optional, so do not indicate a preference.
                    continue;
                }
                if (TsPathUtil.HasTSFileExtension(path))
                {
                    return ModuleSpecifierEnding.TsExtension;
                }
                if (TsPathUtil.HasJSFileExtension(path))
                {
                    usesJsExtensions = true;
                }
            }
        }

        if (usesJsExtensions)
        {
            return ModuleSpecifierEnding.JsExtension;
        }
        return ModuleSpecifierEnding.Minimal;
    }

    /// <summary>Go: <c>modulespecifiers.getModuleSpecifierEndingPreference</c>.</summary>
    internal static ModuleSpecifierEnding GetModuleSpecifierEndingPreference(
        string? pref,
        ModuleKind resolutionMode,
        CompilerOptions compilerOptions,
        SourceFileForSpecifierGeneration? sourceFile)
    {
        ModuleResolutionKind moduleResolution = compilerOptions.GetModuleResolutionKind();
        bool moduleResolutionIsNodeNext = ModuleResolutionKind.Node16 <= moduleResolution && moduleResolution <= ModuleResolutionKind.NodeNext;

        if (pref == ImportModuleSpecifierEndingPreference.Js || resolutionMode == ResolutionMode.ESM && moduleResolutionIsNodeNext)
        {
            // Extensions are explicitly requested or required. Now choose between .js and .ts.
            if (!ShouldAllowImportingTsExtension(compilerOptions, default))
            {
                return ModuleSpecifierEnding.JsExtension;
            }
            // `allowImportingTsExtensions` is a strong signal, so use .ts unless the file
            // already uses .js extensions and no .ts extensions.
            if (InferPreference(resolutionMode, sourceFile, moduleResolutionIsNodeNext) != ModuleSpecifierEnding.JsExtension)
            {
                return ModuleSpecifierEnding.TsExtension;
            }
            return ModuleSpecifierEnding.JsExtension;
        }

        if (pref == ImportModuleSpecifierEndingPreference.Minimal)
        {
            return ModuleSpecifierEnding.Minimal;
        }

        if (pref == ImportModuleSpecifierEndingPreference.Index)
        {
            return ModuleSpecifierEnding.Index;
        }

        // No preference was specified.
        // Look at imports and/or requires to guess whether .js, .ts, or extensionless imports are preferred.
        // N.B. that `Index` detection is not supported since it would require file system probing to do
        // accurately, and more importantly, literally nobody wants `Index` and its existence is a mystery.
        if (!ShouldAllowImportingTsExtension(compilerOptions, default))
        {
            // If .ts imports are not valid, we only need to see one .js import to go with that.
            if (sourceFile is not null && UsesExtensionsOnImports(sourceFile))
            {
                return ModuleSpecifierEnding.JsExtension;
            }
            return ModuleSpecifierEnding.Minimal;
        }

        return InferPreference(resolutionMode, sourceFile, moduleResolutionIsNodeNext);
    }

    /// <summary>Go: <c>modulespecifiers.getPreferredEnding</c>.</summary>
    internal static ModuleSpecifierEnding GetPreferredEnding(
        UserPreferences prefs,
        ModuleSpecifierGenerationHost host,
        CompilerOptions compilerOptions,
        SourceFileForSpecifierGeneration importingSourceFile,
        string oldImportSpecifier,
        ModuleKind resolutionMode)
    {
        if (oldImportSpecifier.Length > 0)
        {
            if (TsPathUtil.HasJSFileExtension(oldImportSpecifier))
            {
                return ModuleSpecifierEnding.JsExtension;
            }
            if (oldImportSpecifier.EndsWith("/index", StringComparison.Ordinal))
            {
                return ModuleSpecifierEnding.Index;
            }
        }
        if (resolutionMode == ResolutionMode.None)
        {
            resolutionMode = host.GetDefaultResolutionModeForFile(importingSourceFile);
        }
        return GetModuleSpecifierEndingPreference(
            prefs.ImportModuleSpecifierEnding,
            resolutionMode,
            compilerOptions,
            importingSourceFile);
    }

    /// <summary>Go: <c>modulespecifiers.GetAllowedEndingsInPreferredOrder</c>.</summary>
    public static ModuleSpecifierEnding[] GetAllowedEndingsInPreferredOrder(
        UserPreferences prefs,
        ModuleSpecifierGenerationHost host,
        CompilerOptions compilerOptions,
        SourceFileForSpecifierGeneration importingSourceFile,
        string oldImportSpecifier,
        ModuleKind syntaxImpliedNodeFormat)
    {
        ModuleSpecifierEnding preferredEnding = GetPreferredEnding(
            prefs,
            host,
            compilerOptions,
            importingSourceFile,
            oldImportSpecifier,
            ResolutionMode.None);
        ModuleKind resolutionMode = host.GetDefaultResolutionModeForFile(importingSourceFile);
        if (resolutionMode != syntaxImpliedNodeFormat)
        {
            preferredEnding = GetPreferredEnding(
                prefs,
                host,
                compilerOptions,
                importingSourceFile,
                oldImportSpecifier,
                syntaxImpliedNodeFormat);
        }
        ModuleResolutionKind moduleResolution = compilerOptions.GetModuleResolutionKind();
        bool moduleResolutionIsNodeNext = ModuleResolutionKind.Node16 <= moduleResolution && moduleResolution <= ModuleResolutionKind.NodeNext;
        bool allowImportingTsExtension = ShouldAllowImportingTsExtension(compilerOptions, importingSourceFile.FileName());
        // TypeScript uses `(syntaxImpliedNodeFormat ?? impliedNodeFormat)` here - fall back to the
        // file's default resolution mode when no syntax-implied mode is given.
        ModuleKind effectiveSyntaxMode = syntaxImpliedNodeFormat;
        if (effectiveSyntaxMode == ResolutionMode.None)
        {
            effectiveSyntaxMode = resolutionMode;
        }
        if (effectiveSyntaxMode == ResolutionMode.ESM && moduleResolutionIsNodeNext)
        {
            if (allowImportingTsExtension)
            {
                return [ModuleSpecifierEnding.TsExtension, ModuleSpecifierEnding.JsExtension];
            }
            return [ModuleSpecifierEnding.JsExtension];
        }
        switch (preferredEnding)
        {
            case ModuleSpecifierEnding.JsExtension:
                if (allowImportingTsExtension)
                {
                    return [ModuleSpecifierEnding.JsExtension, ModuleSpecifierEnding.TsExtension, ModuleSpecifierEnding.Minimal, ModuleSpecifierEnding.Index];
                }
                return [ModuleSpecifierEnding.JsExtension, ModuleSpecifierEnding.Minimal, ModuleSpecifierEnding.Index];
            case ModuleSpecifierEnding.TsExtension:
                return [ModuleSpecifierEnding.TsExtension, ModuleSpecifierEnding.Minimal, ModuleSpecifierEnding.JsExtension, ModuleSpecifierEnding.Index];
            case ModuleSpecifierEnding.Index:
                if (allowImportingTsExtension)
                {
                    return [ModuleSpecifierEnding.Index, ModuleSpecifierEnding.Minimal, ModuleSpecifierEnding.TsExtension, ModuleSpecifierEnding.JsExtension];
                }
                return [ModuleSpecifierEnding.Index, ModuleSpecifierEnding.Minimal, ModuleSpecifierEnding.JsExtension];
            case ModuleSpecifierEnding.Minimal:
                if (allowImportingTsExtension)
                {
                    return [ModuleSpecifierEnding.Minimal, ModuleSpecifierEnding.Index, ModuleSpecifierEnding.TsExtension, ModuleSpecifierEnding.JsExtension];
                }
                return [ModuleSpecifierEnding.Minimal, ModuleSpecifierEnding.Index, ModuleSpecifierEnding.JsExtension];
            default:
                Debug.AssertNever(preferredEnding);
                break;
        }
        return [ModuleSpecifierEnding.Minimal];
    }

    /// <summary>Go: <c>modulespecifiers.getModuleSpecifierPreferences</c>.</summary>
    internal static ModuleSpecifierPreferences GetModuleSpecifierPreferences(
        UserPreferences prefs,
        ModuleSpecifierGenerationHost host,
        CompilerOptions compilerOptions,
        SourceFileForSpecifierGeneration importingSourceFile,
        string oldImportSpecifier)
    {
        string[]? excludes = prefs.AutoImportSpecifierExcludeRegexes;
        RelativePreferenceKind relativePreference = RelativePreferenceKind.Shortest;
        if (oldImportSpecifier.Length > 0)
        {
            if (TsPathUtil.IsExternalModuleNameRelative(oldImportSpecifier))
            {
                relativePreference = RelativePreferenceKind.Relative;
            }
            else
            {
                relativePreference = RelativePreferenceKind.NonRelative;
            }
        }
        else
        {
            switch (prefs.ImportModuleSpecifierPreference)
            {
                case ImportModuleSpecifierPreference.Relative:
                    relativePreference = RelativePreferenceKind.Relative;
                    break;
                case ImportModuleSpecifierPreference.NonRelative:
                    relativePreference = RelativePreferenceKind.NonRelative;
                    break;
                case ImportModuleSpecifierPreference.ProjectRelative:
                    relativePreference = RelativePreferenceKind.ExternalNonRelative;
                    break;
                    // all others are shortest
            }
        }

        ModuleSpecifierEnding[] getAllowedEndingsInPreferredOrder(ModuleKind syntaxImpliedNodeFormat) =>
            GetAllowedEndingsInPreferredOrder(
                prefs,
                host,
                compilerOptions,
                importingSourceFile,
                oldImportSpecifier,
                syntaxImpliedNodeFormat);

        return new ModuleSpecifierPreferences
        {
            excludeRegexes = excludes,
            relativePreference = relativePreference,
            getAllowedEndingsInPreferredOrder = getAllowedEndingsInPreferredOrder,
        };
    }
}

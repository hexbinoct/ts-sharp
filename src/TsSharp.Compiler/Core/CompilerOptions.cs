// Ported from TypeScript v7.1.2: tsc/internal/core/compileroptions.go, projectreference.go, typeacquisition.go,
//   and the tspath-dependent part of core.go (GetScriptKindFromFileName, ...)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.TsPath;

namespace TsSharp.Core;

public sealed partial class CompilerOptions
{
    /// <summary>Go: <c>core.EmptyCompilerOptions</c>. Never mutate it.</summary>
    public static readonly CompilerOptions EmptyCompilerOptions = new();

    public ScriptTarget GetEmitScriptTarget()
    {
        if (Target != ScriptTarget.None)
        {
            return Target;
        }
        return ScriptTarget.LatestStandard;
    }

    public ModuleKind GetEmitModuleKind()
    {
        if (Module != ModuleKind.None)
        {
            return Module;
        }

        ScriptTarget target = GetEmitScriptTarget();
        if (target == ScriptTarget.ESNext)
        {
            return ModuleKind.ESNext;
        }
        if (target >= ScriptTarget.ES2022)
        {
            return ModuleKind.ES2022;
        }
        if (target >= ScriptTarget.ES2020)
        {
            return ModuleKind.ES2020;
        }
        if (target >= ScriptTarget.ES2015)
        {
            return ModuleKind.ES2015;
        }
        return ModuleKind.CommonJS;
    }

    public ModuleResolutionKind GetModuleResolutionKind()
    {
        switch (ModuleResolution)
        {
            case ModuleResolutionKind.Unknown:
            case ModuleResolutionKind.Classic:
            case ModuleResolutionKind.Node10:
                switch (GetEmitModuleKind())
                {
                    case ModuleKind.Node16:
                    case ModuleKind.Node18:
                    case ModuleKind.Node20:
                        return ModuleResolutionKind.Node16;
                    case ModuleKind.NodeNext:
                        return ModuleResolutionKind.NodeNext;
                    default:
                        return ModuleResolutionKind.Bundler;
                }
            default:
                return ModuleResolution;
        }
    }

    public ModuleDetectionKind GetEmitModuleDetectionKind()
    {
        if (ModuleDetection != ModuleDetectionKind.None)
        {
            return ModuleDetection;
        }
        ModuleKind moduleKind = GetEmitModuleKind();
        if (ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext)
        {
            return ModuleDetectionKind.Force;
        }
        return ModuleDetectionKind.Auto;
    }

    public bool GetResolvePackageJsonExports() => ResolvePackageJsonExports.IsTrueOrUnknown();

    public bool GetResolvePackageJsonImports() => ResolvePackageJsonImports.IsTrueOrUnknown();

    public bool GetAllowImportingTsExtensions() => AllowImportingTsExtensions.IsTrue() || RewriteRelativeImportExtensions.IsTrue();

    public bool AllowImportingTsExtensionsFrom(RootedFilePath fileName) => GetAllowImportingTsExtensions() || fileName.IsDeclarationFile();

    public bool GetResolveJsonModule()
    {
        if (ResolveJsonModule != Tristate.TSUnknown)
        {
            return ResolveJsonModule == Tristate.TSTrue;
        }
        switch (GetEmitModuleKind())
        {
            // TODO in 6.0: add Node16/Node18
            case ModuleKind.Node20:
            case ModuleKind.NodeNext:
                return true;
        }
        return GetModuleResolutionKind() == ModuleResolutionKind.Bundler;
    }

    public bool ShouldPreserveConstEnums() => PreserveConstEnums == Tristate.TSTrue || GetIsolatedModules();

    public bool GetAllowJS()
    {
        if (AllowJs != Tristate.TSUnknown)
        {
            return AllowJs == Tristate.TSTrue;
        }
        return CheckJs == Tristate.TSTrue;
    }

    public bool GetJSXTransformEnabled()
    {
        JsxEmit jsx = Jsx;
        return jsx == JsxEmit.React || jsx == JsxEmit.ReactJSX || jsx == JsxEmit.ReactJSXDev;
    }

    public bool GetStrictOptionValue(Tristate value)
    {
        if (value != Tristate.TSUnknown)
        {
            return value == Tristate.TSTrue;
        }
        return Strict != Tristate.TSFalse;
    }

    public (RootedDirectoryPath[] result, bool fromConfig) GetEffectiveTypeRoots(RootedDirectoryPath currentDirectory)
    {
        if (TypeRoots is not null)
        {
            return (TypeRoots, true);
        }
        RootedDirectoryPath baseDir;
        if (!ConfigFilePath.IsEmpty)
        {
            baseDir = ConfigFilePath.Directory();
        }
        else
        {
            baseDir = currentDirectory;
            if (baseDir.IsEmpty)
            {
                // This was accounted for in the TS codebase, but only for third-party API usage where the module
                // resolution host does not provide a getCurrentDirectory().
                throw new InvalidOperationException("cannot get effective type roots without a config file path or current directory");
            }
        }

        var typeRoots = new List<RootedDirectoryPath>(baseDir.AsString().AsSpan().Count('/'));
        baseDir.ForEachAncestorDirectory<object?>(dir =>
        {
            typeRoots.Add(dir.ResolveDirectory("node_modules/@types"));
            return (null, false);
        });
        return (typeRoots.ToArray(), false);
    }

    /// <summary>Returns true if this option's types array includes "*".</summary>
    public bool UsesWildcardTypes() => Types is not null && Array.IndexOf(Types, "*") >= 0;

    public bool GetIsolatedModules() => IsolatedModules == Tristate.TSTrue || VerbatimModuleSyntax == Tristate.TSTrue;

    public bool IsIncremental() => Incremental.IsTrue() || Composite.IsTrue();

    public bool GetEmitStandardClassFields() =>
        UseDefineForClassFields != Tristate.TSFalse && GetEmitScriptTarget() >= ScriptTarget.ES2022;

    public bool GetUseDefineForClassFields()
    {
        if (UseDefineForClassFields == Tristate.TSUnknown)
        {
            return GetEmitScriptTarget() >= ScriptTarget.ES2022;
        }
        return UseDefineForClassFields == Tristate.TSTrue;
    }

    public bool GetEmitDeclarations() => Declaration.IsTrue() || Composite.IsTrue();

    public bool GetAreDeclarationMapsEnabled() => DeclarationMap == Tristate.TSTrue && GetEmitDeclarations();

    public bool HasJsonModuleEmitEnabled()
    {
        switch (GetEmitModuleKind())
        {
            case ModuleKind.System:
            case ModuleKind.UMD:
                return false;
        }
        return true;
    }

    public RootedDirectoryPath[]? GetEffectiveRootDirs() => RootDirs;

    public RootedDirectoryPath GetPathsBasePath(RootedDirectoryPath currentDirectory)
    {
        if (Paths.Size() == 0)
        {
            return default;
        }
        if (!PathsBasePath.IsEmpty)
        {
            return PathsBasePath;
        }
        return currentDirectory;
    }
}

public sealed partial class TypeAcquisition
{
    /// <summary>Go: <c>(*TypeAcquisition).Equals</c> (null-safe static form).</summary>
    public static bool AreEqual(TypeAcquisition? ta, TypeAcquisition? other)
    {
        if (ReferenceEquals(ta, other))
        {
            return true;
        }
        if (ta is null || other is null)
        {
            return false;
        }
        return ta.Enable == other.Enable &&
            CoreUtil.SliceEqual<string>(ta.Include, other.Include) &&
            CoreUtil.SliceEqual<string>(ta.Exclude, other.Exclude) &&
            ta.DisableFilenameBasedTypeAcquisition == other.DisableFilenameBasedTypeAcquisition;
    }

    public bool Equals(TypeAcquisition? other) => AreEqual(this, other);
}

/// <summary>Go: <c>core.ProjectReference</c>.</summary>
public sealed class ProjectReference
{
    /// <summary>A normalized path on disk.</summary>
    public RootedPath Path; // json:"path"

    /// <summary>The path as it was originally written.</summary>
    public string OriginalPath = ""; // json:"originalPath"

    /// <summary>Indicates that this reference is intended to form a circularity.</summary>
    public bool Circular; // json:"circular"
}

/// <summary>Methods of Go's <c>core.ModuleKind</c>.</summary>
public static class ModuleKindExtensions
{
    public static bool IsNonNodeESM(this ModuleKind moduleKind) => moduleKind >= ModuleKind.ES2015 && moduleKind <= ModuleKind.ESNext;

    public static bool SupportsImportAttributes(this ModuleKind moduleKind) =>
        (ModuleKind.Node18 <= moduleKind && moduleKind <= ModuleKind.NodeNext) ||
        moduleKind == ModuleKind.Preserve ||
        moduleKind == ModuleKind.ESNext;

    public static bool SupportsDeferredImports(this ModuleKind moduleKind) =>
        moduleKind == ModuleKind.ESNext || moduleKind == ModuleKind.Preserve;

    public static bool SupportsSourcePhaseImports(this ModuleKind moduleKind) =>
        moduleKind == ModuleKind.ESNext || moduleKind == ModuleKind.NodeNext || moduleKind == ModuleKind.Preserve;

    /// <summary>Go: <c>NewLineKind.GetNewLineCharacter()</c>.</summary>
    public static string GetNewLineCharacter(this NewLineKind newLine) => newLine == NewLineKind.CRLF ? "\r\n" : "\n";
}

/// <summary>
/// Go: <c>type ResolutionMode = ModuleKind</c> (None | CommonJS | ESNext). C# has no type alias across files without a
/// global using, so ResolutionMode values are <see cref="ModuleKind"/> values; use these constants.
/// </summary>
public static class ResolutionMode
{
    public const ModuleKind None = ModuleKind.None;
    public const ModuleKind CommonJS = ModuleKind.CommonJS;
    public const ModuleKind ESM = ModuleKind.ESNext;
}

public static partial class CoreUtil
{
    public static NewLineKind GetNewLineKind(string s) => s switch
    {
        "\r\n" => NewLineKind.CRLF,
        "\n" => NewLineKind.LF,
        _ => NewLineKind.None,
    };

    public static RootedFilePath ResolveProjectReferencePath(ProjectReference @ref) => ResolveConfigFileNameOfProjectReference(@ref.Path);

    public static RootedFilePath ResolveConfigFileNameOfProjectReference(RootedPath path)
    {
        RootedFilePath fileName = TsPathUtil.RootedFilePathFromPath(path);
        if (fileName.ExtensionIs(TsPathUtil.ExtensionJson))
        {
            return fileName;
        }
        return TsPathUtil.RootedDirectoryPathFromPath(path).ResolveFile("tsconfig.json");
    }

    public static ScriptKind GetScriptKindFromFileName(RootedFilePath fileName)
    {
        string extension = fileName.AnyExtension(default, TsPathUtil.CaseSensitive);
        if (extension != "")
        {
            switch (StringUtil.GoToLower(extension))
            {
                case TsPathUtil.ExtensionJs:
                case TsPathUtil.ExtensionCjs:
                case TsPathUtil.ExtensionMjs:
                    return ScriptKind.JS;
                case TsPathUtil.ExtensionJsx:
                    return ScriptKind.JSX;
                case TsPathUtil.ExtensionTs:
                case TsPathUtil.ExtensionCts:
                case TsPathUtil.ExtensionMts:
                    return ScriptKind.TS;
                case TsPathUtil.ExtensionTsx:
                    return ScriptKind.TSX;
                case TsPathUtil.ExtensionJson:
                    return ScriptKind.JSON;
            }
        }
        return ScriptKind.Unknown;
    }

    public static string GetDefaultExtensionForScriptKind(ScriptKind scriptKind) => scriptKind switch
    {
        ScriptKind.JS => TsPathUtil.ExtensionJs,
        ScriptKind.JSX => TsPathUtil.ExtensionJsx,
        ScriptKind.TSX => TsPathUtil.ExtensionTsx,
        ScriptKind.JSON => TsPathUtil.ExtensionJson,
        _ => TsPathUtil.ExtensionTs,
    };

    /// <summary>
    /// Like <see cref="GetScriptKindFromFileName"/>, but defaults to <see cref="ScriptKind.TS"/> when the file name
    /// has no recognized extension, so the result is always safe to hand to the parser.
    /// </summary>
    public static ScriptKind EnsureScriptKindFromFileName(RootedFilePath fileName)
    {
        ScriptKind kind = GetScriptKindFromFileName(fileName);
        if (kind != ScriptKind.Unknown)
        {
            return kind;
        }
        return ScriptKind.TS;
    }
}

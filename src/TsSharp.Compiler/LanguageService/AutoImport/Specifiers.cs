// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/specifiers.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Collections;
using TsSharp.ModuleSpecifiers;
using TsSharp.TsPath;
using UserPreferences = TsSharp.ModuleSpecifiers.UserPreferences;

namespace TsSharp.LanguageServices.AutoImport;

public sealed partial class View
{
    /// <summary>The specifier is empty, and its kind None, if there is none.</summary>
    public (ModuleSpecifier specifier, ResultKind kind) GetModuleSpecifier(Export export, in UserPreferences userPreferences)
    {
        if (!export.UnresolvedModuleSpecifier.IsEmpty)
        {
            var specifier = export.UnresolvedModuleSpecifier;
            if (specifier.IsRelative())
            {
                var (relativePath, ok) = program.CaseSensitivity().RelativePathFromDirectory(
                    importingFile.FileName().Directory(),
                    export.ModuleFileName);
                if (!ok)
                {
                    return default;
                }
                specifier = relativePath.AsModuleSpecifier();
            }
            return ModuleSpecifiersUtil.IsExcludedByRegex(specifier.AsString(), userPreferences.AutoImportSpecifierExcludeRegexes)
                ? default
                : (specifier, ResultKind.Relative);
        }

        if (export.ModuleID.AsModuleSpecifier() is (var ambientSpecifier, true))
        {
            return ModuleSpecifiersUtil.IsExcludedByRegex(ambientSpecifier.AsString(), userPreferences.AutoImportSpecifierExcludeRegexes)
                ? default
                : (ambientSpecifier, ResultKind.Ambient);
        }

        if (export.PackageName != "" && registry.entrypoints != null && registry.entrypoints.TryGetValue(export.Path, out var entrypoints))
        {
            foreach (var entrypoint in entrypoints)
            {
                if (entrypoint.IncludeConditions.IsSubsetOf(conditions) && !conditions.Intersects(entrypoint.ExcludeConditions))
                {
                    var specifier = ModuleSpecifiersUtil.ProcessEntrypointEnding(
                        entrypoint,
                        userPreferences,
                        program,
                        program.Options(),
                        importingFile,
                        getAllowedEndings());

                    if (!ModuleSpecifiersUtil.IsExcludedByRegex(specifier.AsString(), userPreferences.AutoImportSpecifierExcludeRegexes))
                    {
                        return (specifier, ResultKind.NodeModules);
                    }
                }
            }
            return default;
        }

        // DIVERGENCE: Go's key is export.Path, the file in which the export was found. For the export of a module augmentation
        // that is not the module, so one of the two gets the specifier of the other, in the random order of Go's search
        // (`import { immer } from "./vanilla"`, because middleware/immer.ts augments ./vanilla).
        var cache = registry.specifierCache[importingFilePath];
        var (module, _) = export.ModuleID.AsPathKey();
        if (export.PackageName == "" && cache.TryLoad(module, out var cached))
        {
            return cached.IsEmpty ? default : (cached, ResultKind.Relative);
        }

        var (specifiers, kind) = ModuleSpecifiersUtil.GetModuleSpecifiersForFileWithInfo(
            importingFile,
            export.ModuleFileName,
            program.Options(),
            program,
            userPreferences,
            new ModuleSpecifierOptions(),
            true);
        // !!! unsure when this could return multiple specifiers combined with the
        //     new node_modules code. Possibly with local symlinks, which should be
        //     very rare.
        foreach (var specifier in specifiers ?? [])
        {
            if (specifier.Contains("/node_modules/"))
            {
                continue;
            }
            cache.Store(module, specifier);
            return (specifier, kind);
        }
        cache.Store(module, default);
        return default;
    }
}

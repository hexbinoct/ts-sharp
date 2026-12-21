// Ported from TypeScript v7.1.2: tsc/internal/modulespecifiers/specifiers.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.OutputPathing;
using TsSharp.PackageJsonParsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.ModuleSpecifiers;

/// <summary>Go: <c>modulespecifiers.Info</c>.</summary>
public struct Info
{
    public CaseSensitivity CaseSensitivity;
    public RootedFilePath ImportingSourceFileName;
    public RootedDirectoryPath SourceDirectory;
}

/// <summary>Go: <c>modulespecifiers.ambientModuleInfo</c>.</summary>
internal struct AmbientModuleInfo
{
    internal ModuleSpecifier name;
    internal Symbol? symbol;
}

/// <summary>Go: <c>modulespecifiers.pkgJsonDirAttemptResult</c>.</summary>
internal struct PkgJsonDirAttemptResult
{
    internal RootedFilePath moduleFileToTry;
    internal RootedDirectoryPath packageRootDirectory;
    internal bool blockedByExports;
    internal ModuleSpecifier verbatimFromExports;
}

/// <summary>Go: <c>modulespecifiers.specPair</c>.</summary>
internal struct SpecPair
{
    internal ModuleSpecifierEnding ending;
    internal ModuleSpecifier value;
}

public static partial class ModuleSpecifiersUtil
{
    /// <summary>Go: <c>modulespecifiers.GetModuleSpecifiers</c>.</summary>
    public static ModuleSpecifiersResult GetModuleSpecifiers(
        Symbol moduleSymbol,
        CheckerShape checker,
        CompilerOptions compilerOptions,
        SourceFileForSpecifierGeneration importingSourceFile,
        ModuleSpecifierGenerationHost host,
        UserPreferences userPreferences,
        ModuleSpecifierOptions options,
        bool forAutoImports) =>
        GetModuleSpecifiersWithInfo(
            moduleSymbol,
            checker,
            compilerOptions,
            importingSourceFile,
            host,
            userPreferences,
            options,
            forAutoImports);

    /// <summary>Go: <c>modulespecifiers.GetModuleSpecifiersWithInfo</c>.</summary>
    public static ModuleSpecifiersResult GetModuleSpecifiersWithInfo(
        Symbol moduleSymbol,
        CheckerShape checker,
        CompilerOptions compilerOptions,
        SourceFileForSpecifierGeneration importingSourceFile,
        ModuleSpecifierGenerationHost host,
        UserPreferences userPreferences,
        ModuleSpecifierOptions options,
        bool forAutoImports)
    {
        AmbientModuleInfo ambient = TryGetModuleNameFromAmbientModule(moduleSymbol, checker);
        if (ambient.name.AsString().Length > 0)
        {
            if (forAutoImports && IsExcludedByRegex(ambient.name.AsString(), userPreferences.AutoImportSpecifierExcludeRegexes))
            {
                return new ModuleSpecifiersResult { Kind = ResultKind.Ambient, AmbientModuleSymbol = ambient.symbol };
            }
            return new ModuleSpecifiersResult { Specifiers = [ambient.name], Kind = ResultKind.Ambient, AmbientModuleSymbol = ambient.symbol };
        }

        SourceFile? moduleSourceFile = AstUtil.GetSourceFileOfModule(moduleSymbol);
        if (moduleSourceFile is null)
        {
            return default;
        }

        // Use original source file name when file is from project reference output
        RootedFilePath moduleFileName = host.GetSourceOfProjectReferenceIfOutputIncluded(moduleSourceFile);

        (ModuleSpecifier[]? specifiers, ResultKind kind) = GetModuleSpecifiersForFileWithInfo(
            importingSourceFile,
            moduleFileName,
            compilerOptions,
            host,
            userPreferences,
            options,
            forAutoImports);
        return new ModuleSpecifiersResult { Specifiers = specifiers, Kind = kind };
    }

    /// <summary>Go: <c>modulespecifiers.GetModuleSpecifiersForFileWithInfo</c>.</summary>
    public static (ModuleSpecifier[]? specifiers, ResultKind kind) GetModuleSpecifiersForFileWithInfo(
        SourceFileForSpecifierGeneration importingSourceFile,
        RootedFilePath moduleFileName,
        CompilerOptions compilerOptions,
        ModuleSpecifierGenerationHost host,
        UserPreferences userPreferences,
        ModuleSpecifierOptions options,
        bool forAutoImports)
    {
        List<ModulePath> modulePaths = GetAllModulePathsWorker(
            GetInfo(host.GetSourceOfProjectReferenceIfOutputIncluded(importingSourceFile), host),
            moduleFileName,
            host,
            compilerOptions,
            options);

        return ComputeModuleSpecifiers(
            modulePaths,
            compilerOptions,
            importingSourceFile,
            host,
            userPreferences,
            options,
            forAutoImports);
    }

    /// <summary>Go: <c>modulespecifiers.tryGetModuleNameFromAmbientModule</c>.</summary>
    internal static AmbientModuleInfo TryGetModuleNameFromAmbientModule(Symbol moduleSymbol, CheckerShape checker)
    {
        foreach (Node decl in moduleSymbol.Declarations().AsSpan())
        {
            if (AstUtil.IsModuleWithStringLiteralName(decl) && (!AstUtil.IsModuleAugmentationExternal(decl) || !TsPathUtil.IsExternalModuleNameRelative(decl.Name().Text())))
            {
                return new AmbientModuleInfo { name = TsPathUtil.ToModuleSpecifier(decl.Name().Text()), symbol = moduleSymbol };
            }
        }

        // the module could be a namespace, which is export through "export=" from an ambient module.
        /**
         * declare module "m" {
         *     namespace ns {
         *         class c {}
         *     }
         *     export = ns;
         * }
         */
        // `import {c} from "m";` is valid, in which case, `moduleSymbol` is "ns", but the module name should be "m"
        foreach (Node d in moduleSymbol.Declarations().AsSpan())
        {
            if (!AstUtil.IsModuleDeclaration(d))
            {
                continue;
            }

            Node? possibleContainer = AstUtil.FindAncestor(d, AstUtil.IsModuleWithStringLiteralName);
            if (possibleContainer is null || possibleContainer.Parent is null || !AstUtil.IsSourceFile(possibleContainer.Parent))
            {
                continue;
            }

            (Symbol? sym, bool ok) = possibleContainer.Symbol().Exports().Lookup(AstUtil.InternalSymbolNameExportEquals);
            if (!ok || sym is null)
            {
                continue;
            }
            Node? exportAssignmentDecl = sym.ValueDeclaration();
            if (exportAssignmentDecl is null || exportAssignmentDecl.Kind != Kind.ExportAssignment)
            {
                continue;
            }
            Symbol? exportSymbol = checker.GetSymbolAtLocation(exportAssignmentDecl.Expression());
            if (exportSymbol is null)
            {
                continue;
            }
            if ((exportSymbol.Flags() & SymbolFlags.Alias) != 0)
            {
                exportSymbol = checker.GetAliasedSymbol(exportSymbol);
            }
            // TODO: Possible strada bug - isn't this insufficient in the presence of merge symbols?
            if (exportSymbol == d.Symbol())
            {
                return new AmbientModuleInfo { name = TsPathUtil.ToModuleSpecifier(possibleContainer.Name().Text()), symbol = possibleContainer.Symbol() };
            }
        }
        return default;
    }

    /// <summary>Go: <c>modulespecifiers.getInfo</c>.</summary>
    internal static Info GetInfo(RootedFilePath importingSourceFileName, ModuleSpecifierGenerationHost host) => new()
    {
        ImportingSourceFileName = importingSourceFileName,
        SourceDirectory = importingSourceFileName.Directory(),
        CaseSensitivity = host.CaseSensitivity(),
    };

    /// <summary>Go: <c>modulespecifiers.getAllModulePaths</c>.</summary>
    internal static List<ModulePath> GetAllModulePaths(
        Info info,
        RootedFilePath importedFileName,
        ModuleSpecifierGenerationHost host,
        CompilerOptions compilerOptions,
        UserPreferences preferences,
        ModuleSpecifierOptions options)
    {
        // !!! use new cache model
        // importingFilePath := info.CaseSensitivity.PathKey(info.ImportingSourceFileName.AsPath())
        // importedFilePath := info.CaseSensitivity.PathKey(importedFileName.AsPath())
        // cache := host.getModuleSpecifierCache();
        // if (cache != nil) {
        //     cached := cache.get(importingFilePath, importedFilePath, preferences, options);
        //     if (cached.modulePaths) {return cached.modulePaths;}
        // }
        List<ModulePath> modulePaths = GetAllModulePathsWorker(info, importedFileName, host, compilerOptions, options);
        // if (cache != nil) {
        //     cache.setModulePaths(importingFilePath, importedFilePath, preferences, options, modulePaths);
        // }
        return modulePaths;
    }

    /// <summary>Go: <c>modulespecifiers.getAllModulePathsWorker</c>.</summary>
    internal static List<ModulePath> GetAllModulePathsWorker(
        Info info,
        RootedFilePath importedFileName,
        ModuleSpecifierGenerationHost host,
        CompilerOptions compilerOptions,
        ModuleSpecifierOptions options)
    {
        var allFileNames = new Dictionary<RootedFilePath, ModulePath>();
        List<ModulePath> paths = GetEachFileNameOfModule(info.ImportingSourceFileName, importedFileName, host, true);
        foreach (ModulePath p in paths)
        {
            allFileNames[p.FileName] = p;
        }

        CaseSensitivity caseSensitivity = info.CaseSensitivity;
        int comparePaths(ModulePath a, ModulePath b) => ComparePathsByRedirect(a, b, caseSensitivity);

        // Sort by paths closest to importing file Name directory
        var sortedPaths = new List<ModulePath>(paths.Count);
        for (RootedDirectoryPath directory = info.SourceDirectory; allFileNames.Count != 0;)
        {
            List<ModulePath>? pathsInDirectory = null;
            // Go deletes from the map while ranging over it; collect, then delete.
            List<RootedFilePath>? toDelete = null;
            foreach (KeyValuePair<RootedFilePath, ModulePath> entry in allFileNames)
            {
                if (caseSensitivity.StartsWithDirectory(entry.Key, directory))
                {
                    pathsInDirectory ??= new List<ModulePath>();
                    pathsInDirectory.Add(entry.Value);
                    toDelete ??= new List<RootedFilePath>();
                    toDelete.Add(entry.Key);
                }
            }
            if (toDelete is not null)
            {
                foreach (RootedFilePath fileName in toDelete)
                {
                    allFileNames.Remove(fileName);
                }
            }
            if (pathsInDirectory is not null && pathsInDirectory.Count > 0)
            {
                GoSort.SortFunc(pathsInDirectory, comparePaths);
                sortedPaths.AddRange(pathsInDirectory);
            }
            RootedDirectoryPath newDirectory = directory.AsPath().Directory();
            if (newDirectory == directory)
            {
                break;
            }
            directory = newDirectory;
        }
        if (allFileNames.Count > 0)
        {
            var remainingPaths = new List<ModulePath>(allFileNames.Values);
            GoSort.SortFunc(remainingPaths, comparePaths);
            sortedPaths.AddRange(remainingPaths);
        }
        return sortedPaths;
    }

    /// <summary>
    /// Go: <c>modulespecifiers.containsIgnoredPath</c> — checks if a path contains patterns that should be ignored.
    /// This is a local helper that duplicates tspath.ContainsIgnoredPath for performance.
    /// </summary>
    internal static bool ContainsIgnoredPath(RootedFilePath fileName) =>
        fileName.AsString().Contains("/node_modules/.", StringComparison.Ordinal) ||
        fileName.AsString().Contains("/.git", StringComparison.Ordinal) ||
        fileName.AsString().Contains(".#", StringComparison.Ordinal);

    /// <summary>Go: <c>modulespecifiers.moduleSpecifierContainsNodeModules</c>.</summary>
    internal static bool ModuleSpecifierContainsNodeModules(ModuleSpecifier specifier) => specifier.Contains("/node_modules/");

    /// <summary>
    /// Go: <c>modulespecifiers.GetEachFileNameOfModule</c> — returns all possible file paths for a module, including
    /// symlink alternatives. This function handles symlink resolution and provides multiple path options for module resolution.
    /// </summary>
    public static List<ModulePath> GetEachFileNameOfModule(
        RootedFilePath importingFileName,
        RootedFilePath importedFileName,
        ModuleSpecifierGenerationHost host,
        bool preferSymlinks)
    {
        CaseSensitivity caseSensitivity = host.CaseSensitivity();
        PathKey importedPath = caseSensitivity.PathKey((RootedPath)importedFileName);
        RootedFilePath referenceRedirect = default;
        SourceOutputAndProjectReference? outputAndReference = host.GetProjectReferenceFromSource(importedPath);
        if (outputAndReference is not null && !outputAndReference.OutputDts.IsEmpty)
        {
            referenceRedirect = outputAndReference.OutputDts;
        }

        RootedFilePath[]? redirects = host.GetRedirectTargets(importedPath);
        var importedFileNames = new List<RootedFilePath>(2 + (redirects?.Length ?? 0));
        if (!referenceRedirect.IsEmpty)
        {
            importedFileNames.Add(referenceRedirect);
        }
        importedFileNames.Add(importedFileName);
        importedFileNames.AddRange(redirects.AsSpan());
        List<RootedFilePath> targets = importedFileNames;
        bool shouldFilterIgnoredPaths = !CoreUtil.Every(targets, ContainsIgnoredPath);

        var results = new List<ModulePath>(2);
        if (!preferSymlinks)
        {
            foreach (RootedFilePath p in targets)
            {
                if (!(shouldFilterIgnoredPaths && ContainsIgnoredPath(p)))
                {
                    results.Add(new ModulePath
                    {
                        FileName = p,
                        IsInNodeModules = p.ContainsLowercaseDirectorySequence("/node_modules/"),
                        IsRedirect = referenceRedirect == p,
                    });
                }
            }
        }

        Symlinks.KnownSymlinks? symlinkCache = host.GetSymlinkCache();
        if (symlinkCache is not null)
        {
            TsPathUtil.ForEachAncestorDirectoryPathStoppingAtGlobalCache(
                host.GetGlobalTypingsCacheLocation(),
                importedFileName.Directory(),
                realPathDirectory =>
                {
                    (SyncSet<RootedDirectoryPath> symlinkSet, bool ok) = symlinkCache.DirectoriesByRealpath().Load(caseSensitivity.PathKey(realPathDirectory.AsPath()));
                    if (!ok)
                    {
                        return (false, false);
                    } // Continue to ancestor directory

                    // Don't want to a package to globally import from itself (importNameCodeFix_symlink_own_package.ts)
                    if (caseSensitivity.ContainsFilePath(realPathDirectory, importingFileName))
                    {
                        return (false, true); // Stop search, each ancestor directory will also hit this condition
                    }

                    foreach (RootedFilePath target in targets)
                    {
                        (RelativePath relative, bool relOk) = caseSensitivity.RelativeFilePathFromDirectory(realPathDirectory, target);
                        if (!relOk)
                        {
                            continue;
                        }
                        symlinkSet.Range(symlinkDirectory =>
                        {
                            RootedFilePath option = symlinkDirectory.ResolveRelativeFile(relative);
                            results.Add(new ModulePath
                            {
                                FileName = option,
                                IsInNodeModules = option.ContainsLowercaseDirectorySequence("/node_modules/"),
                                IsRedirect = target == referenceRedirect,
                            });
                            shouldFilterIgnoredPaths = true; // We found a non-ignored path in symlinks, so we can reject ignored-path realpaths
                            return true;
                        });
                    }

                    return (false, false);
                });
        }

        if (preferSymlinks)
        {
            foreach (RootedFilePath p in targets)
            {
                if (!(shouldFilterIgnoredPaths && ContainsIgnoredPath(p)))
                {
                    results.Add(new ModulePath
                    {
                        FileName = p,
                        IsInNodeModules = p.ContainsLowercaseDirectorySequence("/node_modules/"),
                        IsRedirect = referenceRedirect == p,
                    });
                }
            }
        }

        return results;
    }

    /// <summary>Go: <c>modulespecifiers.computeModuleSpecifiers</c>.</summary>
    internal static (ModuleSpecifier[]? specifiers, ResultKind kind) ComputeModuleSpecifiers(
        List<ModulePath> modulePaths,
        CompilerOptions compilerOptions,
        SourceFileForSpecifierGeneration importingSourceFile,
        ModuleSpecifierGenerationHost host,
        UserPreferences userPreferences,
        ModuleSpecifierOptions options,
        bool forAutoImport)
    {
        Info info = GetInfo(importingSourceFile.FileName(), host);
        ModuleSpecifierPreferences preferences = GetModuleSpecifierPreferences(userPreferences, host, compilerOptions, importingSourceFile, "");
        CaseSensitivity caseSensitivity = info.CaseSensitivity;

        ModuleSpecifier existingSpecifier = default;
        foreach (ModulePath modulePath in modulePaths)
        {
            PathKey targetPath = caseSensitivity.PathKey((RootedPath)modulePath.FileName);
            Node? existingImport = null;
            foreach (Node importSpecifier in importingSourceFile.Imports().AsSpan())
            {
                ResolvedModule? resolvedModule = host.GetResolvedModuleFromModuleSpecifier(importingSourceFile, importSpecifier);
                if (resolvedModule.IsResolved() && resolvedModule!.ResolvedPath == targetPath)
                {
                    existingImport = importSpecifier;
                    break;
                }
            }
            if (existingImport is not null)
            {
                if (preferences.relativePreference == RelativePreferenceKind.NonRelative && TsPathUtil.PathIsRelative(existingImport.Text()))
                {
                    // If the preference is for non-relative and the module specifier is relative, ignore it
                    continue;
                }
                ModuleKind existingMode = host.GetModeForUsageLocation(importingSourceFile, existingImport);
                ModuleKind targetMode = options.OverrideImportMode;
                if (targetMode == ResolutionMode.None)
                {
                    targetMode = host.GetDefaultResolutionModeForFile(importingSourceFile);
                }
                if (existingMode != targetMode && existingMode != ResolutionMode.None && targetMode != ResolutionMode.None)
                {
                    // If the candidate import mode doesn't match the mode we're generating for, don't consider it
                    continue;
                }
                existingSpecifier = TsPathUtil.ToModuleSpecifier(existingImport.Text());
                break;
            }
        }

        if (!existingSpecifier.IsEmpty)
        {
            return ([existingSpecifier], ResultKind.None);
        }

        bool importedFileIsInNodeModules = CoreUtil.Some(modulePaths, static p => p.IsInNodeModules);

        // Module specifier priority:
        //   1. "Bare package specifiers" (e.g. "@foo/bar") resulting from a path through node_modules to a package.json's "types" entry
        //   2. Specifiers generated using "paths" from tsconfig
        //   3. Non-relative specfiers resulting from a path through node_modules (e.g. "@foo/bar/path/to/file")
        //   4. Relative paths
        List<ModuleSpecifier>? pathsSpecifiers = null;
        List<ModuleSpecifier>? redirectPathsSpecifiers = null;
        List<ModuleSpecifier>? nodeModulesSpecifiers = null;
        List<ModuleSpecifier>? relativeSpecifiers = null;

        foreach (ModulePath modulePath in modulePaths)
        {
            ModuleSpecifier specifier = default;
            if (modulePath.IsInNodeModules)
            {
                specifier = TryGetModuleNameAsNodeModule(modulePath, info, importingSourceFile, host, compilerOptions, userPreferences /*packageNameOnly*/, false, options.OverrideImportMode);
            }
            if (specifier.AsString().Length > 0 && !(forAutoImport && IsExcludedByRegex(specifier.AsString(), preferences.excludeRegexes)))
            {
                (nodeModulesSpecifiers ??= new List<ModuleSpecifier>()).Add(specifier);
                if (modulePath.IsRedirect)
                {
                    // If we got a specifier for a redirect, it was a bare package specifier (e.g. "@foo/bar",
                    // not "@foo/bar/path/to/file"). No other specifier will be this good, so stop looking.
                    return (nodeModulesSpecifiers.ToArray(), ResultKind.NodeModules);
                }
            }

            ModuleKind importMode = options.OverrideImportMode;
            if (importMode == ResolutionMode.None)
            {
                importMode = host.GetDefaultResolutionModeForFile(importingSourceFile);
            }
            ModuleSpecifier local = GetLocalModuleSpecifier(
                modulePath.FileName,
                info,
                compilerOptions,
                host,
                importMode,
                preferences,
                /*pathsOnly*/ modulePath.IsRedirect || specifier.AsString().Length > 0);
            if (local.AsString().Length == 0 || forAutoImport && IsExcludedByRegex(local.AsString(), preferences.excludeRegexes))
            {
                continue;
            }
            if (modulePath.IsRedirect)
            {
                (redirectPathsSpecifiers ??= new List<ModuleSpecifier>()).Add(local);
            }
            else if (PathIsBareSpecifier(local))
            {
                if (ModuleSpecifierContainsNodeModules(local))
                {
                    // We could be in this branch due to inappropriate use of `baseUrl`, not intentional `paths`
                    // usage. It's impossible to reason about where to prioritize baseUrl-generated module
                    // specifiers, but if they contain `/node_modules/`, they're going to trigger a portability
                    // error, so *at least* don't prioritize those.
                    (relativeSpecifiers ??= new List<ModuleSpecifier>()).Add(local);
                }
                else
                {
                    (pathsSpecifiers ??= new List<ModuleSpecifier>()).Add(local);
                }
            }
            else if (forAutoImport || !importedFileIsInNodeModules || modulePath.IsInNodeModules)
            {
                // Why this extra conditional, not just an `else`? If some path to the file contained
                // 'node_modules', but we can't create a non-relative specifier (e.g. "@foo/bar/path/to/file"),
                // that means we had to go through a *sibling's* node_modules, not one we can access directly.
                // If some path to the file was in node_modules but another was not, this likely indicates that
                // we have a monorepo structure with symlinks. In this case, the non-nodeModules path is
                // probably the realpath, e.g. "../bar/path/to/file", but a relative path to another package
                // in a monorepo is probably not portable. So, the module specifier we actually go with will be
                // the relative path through node_modules, so that the declaration emitter can produce a
                // portability error. (See declarationEmitReexportedSymlinkReference3)
                (relativeSpecifiers ??= new List<ModuleSpecifier>()).Add(local);
            }
        }

        if (pathsSpecifiers is not null && pathsSpecifiers.Count > 0)
        {
            return (pathsSpecifiers.ToArray(), ResultKind.Paths);
        }
        if (redirectPathsSpecifiers is not null && redirectPathsSpecifiers.Count > 0)
        {
            return (redirectPathsSpecifiers.ToArray(), ResultKind.Redirect);
        }
        if (nodeModulesSpecifiers is not null && nodeModulesSpecifiers.Count > 0)
        {
            return (nodeModulesSpecifiers.ToArray(), ResultKind.NodeModules);
        }
        return (relativeSpecifiers?.ToArray(), ResultKind.Relative);
    }

    /// <summary>Go: <c>modulespecifiers.getLocalModuleSpecifier</c>.</summary>
    internal static ModuleSpecifier GetLocalModuleSpecifier(
        RootedFilePath moduleFileName,
        Info info,
        CompilerOptions compilerOptions,
        ModuleSpecifierGenerationHost host,
        ModuleKind importMode,
        ModuleSpecifierPreferences preferences,
        bool pathsOnly)
    {
        OrderedMap<string, string[]?>? paths = compilerOptions.Paths;
        RootedDirectoryPath[]? rootDirs = compilerOptions.GetEffectiveRootDirs();

        if (pathsOnly && paths is null)
        {
            return default;
        }

        RootedDirectoryPath sourceDirectory = info.SourceDirectory;

        ModuleSpecifierEnding[] allowedEndings = preferences.getAllowedEndingsInPreferredOrder(importMode);
        ModuleSpecifier relativePath = default;
        if (rootDirs is not null && rootDirs.Length > 0)
        {
            relativePath = TryGetModuleNameFromRootDirs(rootDirs, moduleFileName, sourceDirectory, allowedEndings, compilerOptions, host);
        }
        if (relativePath.AsString().Length == 0)
        {
            (RelativePath relativePathFromSource, bool ok) = host.CaseSensitivity().RelativePathFromDirectory(sourceDirectory, moduleFileName);
            string path = moduleFileName.AsString();
            if (ok)
            {
                path = relativePathFromSource.AsModuleSpecifier().AsString();
            }
            relativePath = ProcessEnding(
                TsPathUtil.ToModuleSpecifier(path),
                moduleFileName,
                allowedEndings,
                compilerOptions,
                host);
        }

        if ((paths is null && !compilerOptions.GetResolvePackageJsonImports()) || preferences.relativePreference == RelativePreferenceKind.Relative)
        {
            if (pathsOnly)
            {
                return default;
            }
            return relativePath;
        }

        RootedDirectoryPath baseDirectory = host.BaseDirectory();
        RootedDirectoryPath pathsBasePath = compilerOptions.GetPathsBasePath(baseDirectory);
        if (!pathsBasePath.IsEmpty)
        {
            baseDirectory = pathsBasePath;
        }
        RelativePath relativeToBaseUrl = GetRelativePathIfInSameVolume(moduleFileName, baseDirectory, host.CaseSensitivity());
        if (relativeToBaseUrl.AsString().Length == 0)
        {
            if (pathsOnly)
            {
                return default;
            }
            return relativePath;
        }

        ModuleSpecifier fromPackageJsonImports = default;
        if (!pathsOnly)
        {
            fromPackageJsonImports = TryGetModuleNameFromPackageJsonImports(
                moduleFileName,
                sourceDirectory,
                compilerOptions,
                host,
                importMode,
                PrefersTsExtension(allowedEndings));
        }

        string fromPaths = "";
        if ((pathsOnly || fromPackageJsonImports.AsString().Length == 0) && paths is not null)
        {
            fromPaths = TryGetModuleNameFromPaths(
                relativeToBaseUrl.AsString(),
                moduleFileName,
                paths,
                allowedEndings,
                baseDirectory,
                host,
                compilerOptions);
        }

        if (pathsOnly)
        {
            return TsPathUtil.ToModuleSpecifier(fromPaths);
        }

        string maybeNonRelative;
        if (fromPackageJsonImports.AsString().Length > 0)
        {
            maybeNonRelative = fromPackageJsonImports.AsString();
        }
        else
        {
            maybeNonRelative = fromPaths;
        }
        if (maybeNonRelative.Length == 0)
        {
            return relativePath;
        }

        bool relativeIsExcluded = IsExcludedByRegex(relativePath.AsString(), preferences.excludeRegexes);
        bool nonRelativeIsExcluded = IsExcludedByRegex(maybeNonRelative, preferences.excludeRegexes);
        if (!relativeIsExcluded && nonRelativeIsExcluded)
        {
            return relativePath;
        }
        if (relativeIsExcluded && !nonRelativeIsExcluded)
        {
            return TsPathUtil.ToModuleSpecifier(maybeNonRelative);
        }

        if (preferences.relativePreference == RelativePreferenceKind.NonRelative && !TsPathUtil.PathIsRelative(maybeNonRelative))
        {
            return TsPathUtil.ToModuleSpecifier(maybeNonRelative);
        }

        if (preferences.relativePreference == RelativePreferenceKind.ExternalNonRelative && !TsPathUtil.PathIsRelative(maybeNonRelative))
        {
            PathKey projectDirectory;
            RootedFilePath configFileName = compilerOptions.ConfigFilePath;
            if (!configFileName.IsEmpty)
            {
                projectDirectory = host.CaseSensitivity().PathKey(configFileName.Directory().AsPath());
            }
            else
            {
                projectDirectory = host.CaseSensitivity().PathKey(host.BaseDirectory().AsPath());
            }
            CaseSensitivity caseSensitivity = host.CaseSensitivity();
            PathKey canonicalSourceDirectory = caseSensitivity.PathKey(sourceDirectory.AsPath());
            PathKey modulePath = caseSensitivity.PathKey((RootedPath)moduleFileName);

            bool sourceIsInternal = projectDirectory.ContainsPath(canonicalSourceDirectory);
            bool targetIsInternal = projectDirectory.ContainsPath(modulePath);
            if (sourceIsInternal && !targetIsInternal || !sourceIsInternal && targetIsInternal)
            {
                // 1. The import path crosses the boundary of the tsconfig.json-containing directory.
                //
                //      src/
                //        tsconfig.json
                //        index.ts -------
                //      lib/              | (path crosses tsconfig.json)
                //        imported.ts <---
                //
                return TsPathUtil.ToModuleSpecifier(maybeNonRelative);
            }

            RootedDirectoryPath nearestTargetPackageJson = host.GetNearestAncestorDirectoryWithPackageJson(moduleFileName.Directory());
            RootedDirectoryPath nearestSourcePackageJson = host.GetNearestAncestorDirectoryWithPackageJson(sourceDirectory);

            if (!PackageJsonPathsAreEqual(nearestTargetPackageJson, nearestSourcePackageJson, host.CaseSensitivity()))
            {
                // 2. The importing and imported files are part of different packages.
                //
                //      packages/a/
                //        package.json
                //        index.ts --------
                //      packages/b/        | (path crosses package.json)
                //        package.json     |
                //        component.ts <---
                //
                return TsPathUtil.ToModuleSpecifier(maybeNonRelative);
            }

            return relativePath;
        }

        // Prefer a relative import over a baseUrl import if it has fewer components.
        if (maybeNonRelative.StartsWith("..", StringComparison.Ordinal) || CountPathComponents(relativePath.AsString()) < CountPathComponents(maybeNonRelative))
        {
            return relativePath;
        }
        return TsPathUtil.ToModuleSpecifier(maybeNonRelative);
    }

    /// <summary>Go: <c>modulespecifiers.processEnding</c>.</summary>
    internal static ModuleSpecifier ProcessEnding(
        ModuleSpecifier specifier,
        RootedFilePath sourceFileName,
        ModuleSpecifierEnding[] allowedEndings,
        CompilerOptions options,
        ModuleSpecifierGenerationHost? host)
    {
        string fileName = specifier.AsString();
        if (TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionJson, TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionCjs]))
        {
            return specifier;
        }

        string noExtension = TsPathUtil.RemoveFileExtension(fileName);
        if (fileName == noExtension)
        {
            return specifier;
        }

        int jsPriority = Array.IndexOf(allowedEndings, ModuleSpecifierEnding.JsExtension);
        int tsPriority = Array.IndexOf(allowedEndings, ModuleSpecifierEnding.TsExtension);
        if (TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionMts, TsPathUtil.ExtensionCts]) && tsPriority != -1 && tsPriority < jsPriority)
        {
            return specifier;
        }
        if (TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionDmts, TsPathUtil.ExtensionDcts]))
        {
            string inputExt = TsPathUtil.GetDeclarationFileExtension(fileName);
            string ext = GetJSExtensionForDeclarationFileExtension(inputExt);
            return TsPathUtil.ToModuleSpecifier(TsPathUtil.RemoveExtension(fileName, inputExt) + ext);
        }
        if (TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionMts, TsPathUtil.ExtensionCts]))
        {
            return TsPathUtil.ToModuleSpecifier(noExtension + GetJSExtensionForFile(fileName, options));
        }
        if (!TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionDts]) && TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionTs]) && fileName.Contains(".d.", StringComparison.Ordinal))
        {
            // `foo.d.json.ts` and the like - remap back to `foo.json`
            string result = TryGetRealFileNameForNonJSDeclarationFileName(fileName);
            if (result != "")
            {
                return TsPathUtil.ToModuleSpecifier(result);
            }
        }

        switch (allowedEndings[0])
        {
            case ModuleSpecifierEnding.Minimal:
            {
                string withoutIndex = TrimSuffix(noExtension, "/index");
                if (host is not null && withoutIndex != noExtension && TryGetAnyFileFromPath(host, TsPathUtil.RootedFilePathFromPath(sourceFileName.Directory().AsPath())))
                {
                    // Can't remove index if there's a file by the same name as the directory.
                    // Probably more callers should pass `host` so we can determine this?
                    return TsPathUtil.ToModuleSpecifier(noExtension);
                }
                return TsPathUtil.ToModuleSpecifier(withoutIndex);
            }
            case ModuleSpecifierEnding.Index:
                return TsPathUtil.ToModuleSpecifier(noExtension);
            case ModuleSpecifierEnding.JsExtension:
                return TsPathUtil.ToModuleSpecifier(noExtension + GetJSExtensionForFile(fileName, options));
            case ModuleSpecifierEnding.TsExtension:
                // For now, we don't know if this import is going to be type-only, which means we don't
                // know if a .d.ts extension is valid, so use no extension or a .js extension
                if (TsPathUtil.IsDeclarationFileName(fileName))
                {
                    int extensionlessPriority = -1;
                    for (int i = 0; i < allowedEndings.Length; i++)
                    {
                        ModuleSpecifierEnding e = allowedEndings[i];
                        if (e == ModuleSpecifierEnding.Minimal || e == ModuleSpecifierEnding.Index)
                        {
                            extensionlessPriority = i;
                            break;
                        }
                    }
                    if (extensionlessPriority != -1 && extensionlessPriority < jsPriority)
                    {
                        return TsPathUtil.ToModuleSpecifier(noExtension);
                    }
                    return TsPathUtil.ToModuleSpecifier(noExtension + GetJSExtensionForFile(fileName, options));
                }
                return specifier;
            default:
                Debug.AssertNever(allowedEndings[0]);
                return default;
        }
    }

    /// <summary>Go: <c>modulespecifiers.tryGetModuleNameFromRootDirs</c>.</summary>
    internal static ModuleSpecifier TryGetModuleNameFromRootDirs(
        RootedDirectoryPath[] rootDirs,
        RootedFilePath moduleFileName,
        RootedDirectoryPath sourceDirectory,
        ModuleSpecifierEnding[] allowedEndings,
        CompilerOptions compilerOptions,
        ModuleSpecifierGenerationHost host)
    {
        List<RelativePath>? normalizedTargetPaths = GetPathsRelativeToRootDirs(moduleFileName, rootDirs, host.CaseSensitivity());
        if (normalizedTargetPaths is null || normalizedTargetPaths.Count == 0)
        {
            return default;
        }

        List<RelativePath>? normalizedSourcePaths = GetPathsRelativeToRootDirs(TsPathUtil.RootedFilePathFromPath(sourceDirectory.AsPath()), rootDirs, host.CaseSensitivity());
        ModuleSpecifier shortest = default;
        int shortestSepCount = 0;
        if (normalizedSourcePaths is not null)
        {
            foreach (RelativePath sourcePath in normalizedSourcePaths)
            {
                foreach (RelativePath targetPath in normalizedTargetPaths)
                {
                    ModuleSpecifier candidate = host.CaseSensitivity().RelativePathFromRelativeDirectory(sourcePath, targetPath).AsModuleSpecifier();
                    int candidateSepCount = candidate.AsString().AsSpan().Count('/');
                    if (shortest.AsString().Length == 0 || candidateSepCount < shortestSepCount)
                    {
                        shortest = candidate;
                        shortestSepCount = candidateSepCount;
                    }
                }
            }
        }

        if (shortest.AsString().Length == 0)
        {
            return default;
        }
        return ProcessEnding(shortest, moduleFileName, allowedEndings, compilerOptions, host);
    }

    /// <summary>Go: <c>modulespecifiers.tryGetModuleNameAsNodeModule</c>.</summary>
    internal static ModuleSpecifier TryGetModuleNameAsNodeModule(
        ModulePath pathObj,
        Info info,
        SourceFileForSpecifierGeneration importingSourceFile,
        ModuleSpecifierGenerationHost host,
        CompilerOptions options,
        UserPreferences userPreferences,
        bool packageNameOnly,
        ModuleKind overrideMode)
    {
        NodeModulePathParts? parts = GetNodeModulePathParts(pathObj.FileName);
        if (parts is null)
        {
            return default;
        }

        CaseSensitivity caseSensitivity = host.CaseSensitivity();
        RootedDirectoryPath globalTypingsCacheLocation = host.GetGlobalTypingsCacheLocation();
        // Check reachability before consulting package.json exports, which can return
        // a bare specifier directly. An exported path is only usable if the importing
        // file can reach the package through node_modules, and packages under the
        // global typings cache are excluded.
        if (!caseSensitivity.ContainsPath(parts.TopLevelNodeModulesSearchRoot, info.SourceDirectory.AsPath()) ||
            !globalTypingsCacheLocation.IsEmpty && caseSensitivity.ContainsPath(parts.TopLevelNodeModulesSearchRoot, globalTypingsCacheLocation.AsPath()))
        {
            return default;
        }

        // Simplify the full file path to something that can be resolved by Node.
        ModuleSpecifierPreferences preferences = GetModuleSpecifierPreferences(userPreferences, host, options, importingSourceFile, "");
        ModuleSpecifierEnding[] allowedEndings = preferences.getAllowedEndingsInPreferredOrder(ResolutionMode.None);

        string moduleSpecifier = pathObj.FileName.AsString();
        bool isPackageRootPath = false;
        if (!packageNameOnly)
        {
            if (parts.IsDirectNodeModulesFile)
            {
                moduleSpecifier = ProcessEnding(pathObj.FileName.AsModuleSpecifier(), pathObj.FileName, allowedEndings, options, host).AsString();
            }
            else
            {
                RootedFilePath moduleFileName = default;
                RootedDirectoryPath packageRootDirectory = parts.PackageRootDirectory;
                string[] relativeComponents = parts.PackageRelativePath.AsString().Split('/');
                for (int i = 0; ; i++)
                {
                    (RelativePath packagePath, bool ok) = packageRootDirectory.AsPath().RelativeTo(parts.TopLevelNodeModulesDirectory);
                    if (!ok)
                    {
                        return default;
                    }
                    // If the module could be imported by a directory name, use that directory's name
                    PkgJsonDirAttemptResult pkgJsonResults = TryDirectoryWithPackageJson(
                        packageRootDirectory,
                        parts.PackageRootDirectory,
                        packagePath.AsString(),
                        pathObj,
                        importingSourceFile,
                        host,
                        overrideMode,
                        options,
                        allowedEndings);
                    RootedFilePath moduleFileToTry = pkgJsonResults.moduleFileToTry;
                    RootedDirectoryPath resolvedPackageRoot = pkgJsonResults.packageRootDirectory;
                    bool blockedByExports = pkgJsonResults.blockedByExports;
                    if (blockedByExports)
                    {
                        return default; // File is under this package.json, but is not publicly exported - there's no way to name it via `node_modules` resolution
                    }
                    if (!pkgJsonResults.verbatimFromExports.IsEmpty)
                    {
                        return pkgJsonResults.verbatimFromExports;
                    }
                    //}
                    if (!resolvedPackageRoot.IsEmpty)
                    {
                        moduleSpecifier = resolvedPackageRoot.AsString();
                        isPackageRootPath = true;
                        break;
                    }
                    if (moduleFileName.AsString().Length == 0)
                    {
                        moduleFileName = moduleFileToTry;
                    }
                    if (i >= relativeComponents.Length - 1)
                    {
                        moduleSpecifier = ProcessEnding(moduleFileName.AsModuleSpecifier(), moduleFileName, allowedEndings, options, host).AsString();
                        break;
                    }
                    packageRootDirectory = packageRootDirectory.ResolveDirectory(relativeComponents[i]);
                }
            }
        }

        if (pathObj.IsRedirect && !isPackageRootPath)
        {
            return default;
        }

        // If the module was found in @types, get the actual Node package name
        string nodeModulesPrefix = TsPathUtil.EnsureTrailingDirectorySeparator(parts.TopLevelNodeModulesDirectory.AsString());
        if (!moduleSpecifier.StartsWith(nodeModulesPrefix, StringComparison.Ordinal))
        {
            return default;
        }
        string nodeModulesDirectoryName = moduleSpecifier[nodeModulesPrefix.Length..];
        return TsPathUtil.ToModuleSpecifier(ModuleUtil.GetPackageNameFromTypesPackageName(nodeModulesDirectoryName));
    }

    /// <summary>Go: <c>modulespecifiers.tryDirectoryWithPackageJson</c>.</summary>
    internal static PkgJsonDirAttemptResult TryDirectoryWithPackageJson(
        RootedDirectoryPath packageRootDirectory,
        RootedDirectoryPath packageBaseDirectory,
        string packageName,
        ModulePath pathObj,
        SourceFileForSpecifierGeneration importingSourceFile,
        ModuleSpecifierGenerationHost host,
        ModuleKind overrideMode,
        CompilerOptions options,
        ModuleSpecifierEnding[] allowedEndings)
    {
        RootedFilePath packageJsonPath = packageRootDirectory.ResolveFile("package.json");
        RootedFilePath moduleFileToTry = pathObj.FileName;
        bool maybeBlockedByTypesVersions = false;
        InfoCacheEntry? packageJson = host.GetPackageJsonInfo(packageJsonPath);
        if (packageJson is null)
        {
            // No package.json exists; an index.js will still resolve as the package name
            (RelativePath relative, bool ok) = moduleFileToTry.RelativeTo(packageBaseDirectory);
            if (!ok)
            {
                throw new InvalidOperationException("module file was not contained by package root");
            }
            string fileName = relative.AsString();
            if (fileName == "index.d.ts" || fileName == "index.js" || fileName == "index.ts" || fileName == "index.tsx")
            {
                return new PkgJsonDirAttemptResult { moduleFileToTry = moduleFileToTry, packageRootDirectory = packageRootDirectory };
            }
            else
            {
                return new PkgJsonDirAttemptResult { moduleFileToTry = moduleFileToTry };
            }
        }

        ModuleKind importMode = overrideMode;
        if (importMode == ResolutionMode.None)
        {
            importMode = host.GetDefaultResolutionModeForFile(importingSourceFile);
        }

        PackageJson? packageJsonContent = packageJson.GetContents();
        if (options.GetResolvePackageJsonExports())
        {
            // The package name that we found in node_modules could be different from the package
            // name in the package.json content via url/filepath dependency specifiers. We need to
            // use the actual directory name, so don't look at `packageJsonContent.name` here.
            string unmangledPackageName = ModuleUtil.GetPackageNameFromTypesPackageName(packageName);

            // Determine resolution mode for package.json exports condition matching.
            // TypeScript's tryDirectoryWithPackageJson uses the importing file's mode (moduleSpecifiers.ts:1257),
            // but this causes incorrect exports resolution. We fix this by checking the target file's extension
            // using the logic from getImpliedNodeFormatForEmitWorker (program.ts:4827-4838).
            // .cjs/.cts/.d.cts → CommonJS → "require" condition
            // .mjs/.mts/.d.mts → ESM → "import" condition
            if (pathObj.FileName.ExtensionIsOneOf([TsPathUtil.ExtensionCjs, TsPathUtil.ExtensionCts, TsPathUtil.ExtensionDcts]))
            {
                importMode = ResolutionMode.CommonJS;
            }
            else if (pathObj.FileName.ExtensionIsOneOf([TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionMts, TsPathUtil.ExtensionDmts]))
            {
                importMode = ResolutionMode.ESM;
            }

            string[] conditions = ModuleUtil.GetConditions(options, importMode);

            ModuleSpecifier fromExports = default;
            if (packageJsonContent is not null && packageJsonContent.Fields.PathFields.Exports.Type != JSONValueType.NotPresent)
            {
                fromExports = TryGetModuleNameFromExports(
                    options,
                    host,
                    pathObj.FileName,
                    packageRootDirectory,
                    unmangledPackageName,
                    packageJsonContent.Fields.PathFields.Exports,
                    conditions);
            }
            if (fromExports.AsString().Length > 0)
            {
                return new PkgJsonDirAttemptResult
                {
                    verbatimFromExports = fromExports,
                };
            }
            if (packageJsonContent is not null && packageJsonContent.Fields.PathFields.Exports.Type != JSONValueType.NotPresent)
            {
                return new PkgJsonDirAttemptResult
                {
                    moduleFileToTry = moduleFileToTry,
                    blockedByExports = true,
                };
            }
        }

        VersionPaths versionPaths = default;
        if (packageJsonContent is not null && packageJsonContent.TypesVersions.Type == JSONValueType.Object)
        {
            versionPaths = packageJsonContent.GetVersionPaths(null);
        }
        if (versionPaths.GetPaths() is not null)
        {
            (RelativePath subModuleName, bool ok) = moduleFileToTry.RelativeTo(packageRootDirectory);
            if (!ok)
            {
                throw new InvalidOperationException("module file was not contained by package root");
            }
            string fromPaths = TryGetModuleNameFromPaths(
                subModuleName.AsString(),
                moduleFileToTry,
                versionPaths.GetPaths(),
                allowedEndings,
                packageRootDirectory,
                host,
                options);
            if (fromPaths.Length == 0)
            {
                maybeBlockedByTypesVersions = true;
            }
            else
            {
                moduleFileToTry = packageRootDirectory.ResolveFile(fromPaths);
            }
        }
        // If the file is the main module, it can be imported by the package name
        string mainFileRelative = "index.js";
        if (packageJsonContent is not null)
        {
            if (packageJsonContent.Typings.Valid)
            {
                mainFileRelative = packageJsonContent.Typings.Value ?? "";
            }
            else if (packageJsonContent.Types.Valid)
            {
                mainFileRelative = packageJsonContent.Types.Value ?? "";
            }
            else if (packageJsonContent.Main.Valid)
            {
                mainFileRelative = packageJsonContent.Main.Value ?? "";
            }
        }

        if (mainFileRelative.Length > 0 && !(maybeBlockedByTypesVersions && !IsZeroPattern(ModuleUtil.MatchPatternOrExact(ModuleUtil.TryParsePatterns(versionPaths.GetPaths()), mainFileRelative))))
        {
            // The 'main' file is also subject to mapping through typesVersions, and we couldn't come up with a path
            // explicitly through typesVersions, so if it matches a key in typesVersions now, it's not reachable.
            // (The only way this can happen is if some file in a package that's not resolvable from outside the
            // package got pulled into the program anyway, e.g. transitively through a file that *is* reachable. It
            // happens very easily in fourslash tests though, since every test file listed gets included. See
            // importNameCodeFix_typesVersions.ts for an example.)
            CaseSensitivity caseSensitivity = host.CaseSensitivity();
            string packageType = "";
            if (packageJsonContent is not null)
            {
                packageType = packageJsonContent.Type.Value ?? "";
            }
            if (IsPackageMainFile(moduleFileToTry, packageRootDirectory, mainFileRelative, packageType, caseSensitivity))
            {
                return new PkgJsonDirAttemptResult { packageRootDirectory = packageRootDirectory, moduleFileToTry = moduleFileToTry };
            }
        }

        return new PkgJsonDirAttemptResult { moduleFileToTry = moduleFileToTry };
    }

    /// <summary>Go: <c>p == core.Pattern{}</c>.</summary>
    private static bool IsZeroPattern(Pattern p) => string.IsNullOrEmpty(p.Text) && p.StarIndex == 0;

    /// <summary>Go: <c>modulespecifiers.isPackageMainFile</c>.</summary>
    internal static bool IsPackageMainFile(
        RootedFilePath moduleFileName,
        RootedDirectoryPath packageRootDirectory,
        string mainFileRelative,
        string packageType,
        CaseSensitivity caseSensitivity)
    {
        bool mainIsDirectory = TsPathUtil.HasTrailingDirectorySeparator(mainFileRelative);
        RootedFilePath mainExportFile = packageRootDirectory.ResolveFile(mainFileRelative);

        if (!mainIsDirectory && caseSensitivity.CompareFileNameStems(mainExportFile.RemoveFileExtension(), moduleFileName.RemoveFileExtension()) == 0)
        {
            // An arbitrary removal of file extension for this comparison is almost certainly wrong.
            return true;
        }
        RootedDirectoryPath mainExportDirectory = TsPathUtil.RootedDirectoryPathFromPath((RootedPath)mainExportFile);
        return packageType != "module" &&
            !moduleFileName.ExtensionIsOneOf(TsPathUtil.ExtensionsNotSupportingExtensionlessResolution) &&
            caseSensitivity.ComparePaths(moduleFileName.Directory().AsPath(), mainExportDirectory.AsPath()) == 0 &&
            TsPathUtil.RemoveFileExtension(moduleFileName.BaseName()) == "index";
    }

    /// <summary>Go: <c>modulespecifiers.tryGetModuleNameFromExports</c>.</summary>
    internal static ModuleSpecifier TryGetModuleNameFromExports(
        CompilerOptions options,
        ModuleSpecifierGenerationHost host,
        RootedFilePath targetFileName,
        RootedDirectoryPath packageDirectory,
        string packageName,
        ExportsOrImports exports,
        string[] conditions)
    {
        if (exports.IsSubpaths())
        {
            // sub-mappings
            // 3 cases:
            // * directory mappings (legacyish, key ends with / (technically allows index/extension resolution under cjs mode))
            // * pattern mappings (contains a *)
            // * exact mappings (no *, does not end with /)
            foreach (KeyValuePair<string, ExportsOrImports> entry in exports.AsObject().Entries())
            {
                string k = entry.Key;
                ExportsOrImports subk = entry.Value;
                string subPackageName = TsPathUtil.ResolvePathWithoutTrailingDirectorySeparator(packageName, k);
                MatchingMode mode = MatchingMode.Exact;
                if (k.EndsWith('/'))
                {
                    mode = MatchingMode.Directory;
                }
                else if (k.Contains('*'))
                {
                    mode = MatchingMode.Pattern;
                }
                string result = TryGetModuleNameFromExportsOrImports(options, host, targetFileName, packageDirectory, subPackageName, subk, conditions, mode /*isImports*/, false /*preferTsExtension*/, false);
                if (result.Length > 0)
                {
                    return TsPathUtil.ToModuleSpecifier(result);
                }
            }
        }
        return TsPathUtil.ToModuleSpecifier(TryGetModuleNameFromExportsOrImports(
            options,
            host,
            targetFileName,
            packageDirectory,
            packageName,
            exports,
            conditions,
            MatchingMode.Exact,
            /*isImports*/ false,
            /*preferTsExtension*/ false));
    }

    /// <summary>Go: <c>modulespecifiers.tryGetModuleNameFromPackageJsonImports</c>.</summary>
    internal static ModuleSpecifier TryGetModuleNameFromPackageJsonImports(
        RootedFilePath moduleFileName,
        RootedDirectoryPath sourceDirectory,
        CompilerOptions options,
        ModuleSpecifierGenerationHost host,
        ModuleKind importMode,
        bool preferTsExtension)
    {
        if (!options.GetResolvePackageJsonImports())
        {
            return default;
        }

        RootedDirectoryPath ancestorDirectoryWithPackageJson = host.GetNearestAncestorDirectoryWithPackageJson(sourceDirectory);
        if (ancestorDirectoryWithPackageJson.AsString().Length == 0)
        {
            return default;
        }
        RootedFilePath packageJsonPath = ancestorDirectoryWithPackageJson.ResolveFile("package.json");

        InfoCacheEntry? info = host.GetPackageJsonInfo(packageJsonPath);
        if (info is null)
        {
            return default;
        }

        // Go reads info.GetContents().Fields.Imports through a pointer that may be nil (a panic in Go).
        ExportsOrImports imports = info.GetContents()!.Fields.PathFields.Imports;
        switch (imports.Type)
        {
            case JSONValueType.NotPresent:
            case JSONValueType.Array:
            case JSONValueType.String:
                return default; // not present or invalid for imports
            case JSONValueType.Object:
            {
                string[] conditions = ModuleUtil.GetConditions(options, importMode);
                OrderedMap<string, ExportsOrImports> top = imports.AsObject();
                foreach (KeyValuePair<string, ExportsOrImports> entry in top.Entries())
                {
                    string k = entry.Key;
                    ExportsOrImports value = entry.Value;
                    if (k == "#" || k == "#/" || !k.StartsWith('#'))
                    {
                        continue; // invalid imports entry
                    }
                    if (k.StartsWith("#/", StringComparison.Ordinal) && options.GetModuleResolutionKind() != ModuleResolutionKind.NodeNext && options.GetModuleResolutionKind() != ModuleResolutionKind.Bundler)
                    {
                        continue; // "#/" imports keys are only valid in nodenext/bundler
                    }
                    MatchingMode mode = MatchingMode.Exact;
                    if (k.EndsWith('/'))
                    {
                        mode = MatchingMode.Directory;
                    }
                    else if (k.Contains('*'))
                    {
                        mode = MatchingMode.Pattern;
                    }
                    string result = TryGetModuleNameFromExportsOrImports(
                        options,
                        host,
                        moduleFileName,
                        ancestorDirectoryWithPackageJson,
                        k,
                        value,
                        conditions,
                        mode,
                        true,
                        preferTsExtension);
                    if (result.Length > 0)
                    {
                        return TsPathUtil.ToModuleSpecifier(result);
                    }
                }
                break;
            }
        }

        return default;
    }

    /// <summary>Go: <c>modulespecifiers.tryGetModuleNameFromPaths</c>.</summary>
    internal static string TryGetModuleNameFromPaths<TValues>(
        string relativeToBaseUrl,
        RootedFilePath fileName,
        OrderedMap<string, TValues>? paths,
        ModuleSpecifierEnding[] allowedEndings,
        RootedDirectoryPath baseDirectory,
        ModuleSpecifierGenerationHost host,
        CompilerOptions compilerOptions)
        where TValues : IReadOnlyList<string>?
    {
        CaseSensitivity caseSensitivity = host.CaseSensitivity();
        foreach (KeyValuePair<string, TValues> entry in paths.Entries())
        {
            string key = entry.Key;
            TValues values = entry.Value;
            if (values is null)
            {
                continue;
            }
            for (int vi = 0; vi < values.Count; vi++)
            {
                string patternText = values[vi];
                string normalized = TsPathUtil.NormalizePath(patternText);
                string pattern = ResolvePathPatternIfInSameVolume(normalized, baseDirectory, caseSensitivity);
                if (pattern.Length == 0)
                {
                    pattern = normalized;
                }
                (string prefix, string suffix, bool ok) = Cut(pattern, "*");

                // In module resolution, if `pattern` itself has an extension, a file with that extension is looked up directly,
                // meaning a '.ts' or '.d.ts' extension is allowed to resolve. This is distinct from the case where a '*' substitution
                // causes a module specifier to have an extension, i.e. the extension comes from the module specifier in a JS/TS file
                // and matches the '*'. For example:
                //
                // Module Specifier      | Path Mapping (key: [pattern]) | Interpolation       | Resolution Action
                // ---------------------->------------------------------->--------------------->---------------------------------------------------------------
                // import "@app/foo"    -> "@app/*": ["./src/app/*.ts"] -> "./src/app/foo.ts" -> tryFile("./src/app/foo.ts") || [continue resolution algorithm]
                // import "@app/foo.ts" -> "@app/*": ["./src/app/*"]    -> "./src/app/foo.ts" -> [continue resolution algorithm]
                //
                // (https://github.com/microsoft/TypeScript/blob/ad4ded80e1d58f0bf36ac16bea71bc10d9f09895/src/compiler/moduleNameResolver.ts#L2509-L2516)
                //
                // The interpolation produced by both scenarios is identical, but only in the former, where the extension is encoded in
                // the path mapping rather than in the module specifier, will we prioritize a file lookup on the interpolation result.
                // (In fact, currently, the latter scenario will necessarily fail since no resolution mode recognizes '.ts' as a valid
                // extension for a module specifier.)
                //
                // Here, this means we need to be careful about whether we generate a match from the target filename (typically with a
                // .ts extension) or the possible relative module specifiers representing that file:
                //
                // Filename            | Relative Module Specifier Candidates         | Path Mapping                 | Filename Result    | Module Specifier Results
                // --------------------<----------------------------------------------<------------------------------<-------------------||----------------------------
                // dist/haha.d.ts      <- dist/haha, dist/haha.js                     <- "@app/*": ["./dist/*.d.ts"] <- @app/haha        || (none)
                // dist/haha.d.ts      <- dist/haha, dist/haha.js                     <- "@app/*": ["./dist/*"]      <- (none)           || @app/haha, @app/haha.js
                // dist/foo/index.d.ts <- dist/foo, dist/foo/index, dist/foo/index.js <- "@app/*": ["./dist/*.d.ts"] <- @app/foo/index   || (none)
                // dist/foo/index.d.ts <- dist/foo, dist/foo/index, dist/foo/index.js <- "@app/*": ["./dist/*"]      <- (none)           || @app/foo, @app/foo/index, @app/foo/index.js
                // dist/wow.js.js      <- dist/wow.js, dist/wow.js.js                 <- "@app/*": ["./dist/*.js"]   <- @app/wow.js      || @app/wow, @app/wow.js
                //
                // The "Filename Result" can be generated only if `pattern` has an extension. Care must be taken that the list of
                // relative module specifiers to run the interpolation (a) is actually valid for the module resolution mode, (b) takes
                // into account the existence of other files (e.g. 'dist/wow.js' cannot refer to 'dist/wow.js.js' if 'dist/wow.js'
                // exists) and (c) that they are ordered by preference. The last row shows that the filename result and module
                // specifier results are not mutually exclusive. Note that the filename result is a higher priority in module
                // resolution, but as long criteria (b) above is met, I don't think its result needs to be the highest priority result
                // in module specifier generation. I have included it last, as it's difficult to tell exactly where it should be
                // sorted among the others for a particular value of `importModuleSpecifierEnding`.

                var candidates = new List<SpecPair>(allowedEndings.Length + 1);
                foreach (ModuleSpecifierEnding ending in allowedEndings)
                {
                    ModuleSpecifier result = ProcessEnding(
                        TsPathUtil.ToModuleSpecifier(relativeToBaseUrl),
                        fileName,
                        [ending],
                        compilerOptions,
                        host);
                    candidates.Add(new SpecPair
                    {
                        ending = ending,
                        value = result,
                    });
                }
                if (TsPathUtil.TryGetExtensionFromPath(pattern).Length > 0)
                {
                    candidates.Add(new SpecPair
                    {
                        ending = ModuleSpecifierEnding.JsExtension,
                        value = TsPathUtil.ToModuleSpecifier(relativeToBaseUrl),
                    });
                }

                if (ok)
                {
                    foreach (SpecPair c in candidates)
                    {
                        string value = c.value.AsString();
                        if (value.Length >= prefix.Length + suffix.Length &&
                            StringUtil.HasPrefix(value, prefix, caseSensitivity.IsCaseSensitive()) && // TODO: possible strada bug: these are not case-switched in strada
                            StringUtil.HasSuffix(value, suffix, caseSensitivity.IsCaseSensitive()) &&
                            ValidateEnding(c, relativeToBaseUrl, fileName, compilerOptions, host))
                        {
                            string matchedStar = value[prefix.Length..(value.Length - suffix.Length)];
                            if (!TsPathUtil.PathIsRelative(matchedStar))
                            {
                                return ReplaceFirstStar(key, matchedStar);
                            }
                        }
                    }
                }
                else
                {
                    bool anyNonMinimal = false;
                    bool anyMinimal = false;
                    foreach (SpecPair c in candidates)
                    {
                        if (c.ending != ModuleSpecifierEnding.Minimal && pattern == c.value.AsString())
                        {
                            anyNonMinimal = true;
                            break;
                        }
                    }
                    if (!anyNonMinimal)
                    {
                        foreach (SpecPair c in candidates)
                        {
                            if (c.ending == ModuleSpecifierEnding.Minimal && pattern == c.value.AsString() && ValidateEnding(c, relativeToBaseUrl, fileName, compilerOptions, host))
                            {
                                anyMinimal = true;
                                break;
                            }
                        }
                    }
                    if (anyNonMinimal || anyMinimal)
                    {
                        return key;
                    }
                }
            }
        }
        return "";
    }

    /// <summary>Go: <c>modulespecifiers.validateEnding</c>.</summary>
    internal static bool ValidateEnding(SpecPair c, string relativeToBaseUrl, RootedFilePath fileName, CompilerOptions compilerOptions, ModuleSpecifierGenerationHost host) =>
        // Optimization: `removeExtensionAndIndexPostFix` can query the file system (a good bit) if `ending` is `Minimal`, the basename
        // is 'index', and a `host` is provided. To avoid that until it's unavoidable, we ran the function with no `host` above. Only
        // here, after we've checked that the minimal ending is indeed a match (via the length and prefix/suffix checks / `some` calls),
        // do we check that the host-validated result is consistent with the answer we got before. If it's not, it falls back to the
        // `ModuleSpecifierEnding.Index` result, which should already be in the list of candidates if `Minimal` was. (Note: the assumption here is
        // that every module resolution mode that supports dropping extensions also supports dropping `/index`. Like literally
        // everything else in this file, this logic needs to be updated if that's not true in some future module resolution mode.)
        c.ending != ModuleSpecifierEnding.Minimal || c.value == ProcessEnding(TsPathUtil.ToModuleSpecifier(relativeToBaseUrl), fileName, [c.ending], compilerOptions, host);

    /// <summary>Go: <c>modulespecifiers.tryGetModuleNameFromExportsOrImports</c>.</summary>
    internal static string TryGetModuleNameFromExportsOrImports(
        CompilerOptions options,
        ModuleSpecifierGenerationHost host,
        RootedFilePath targetFileName,
        RootedDirectoryPath packageDirectory,
        string packageName,
        ExportsOrImports exports,
        string[]? conditions,
        MatchingMode mode,
        bool isImports,
        bool preferTsExtension)
    {
        ModuleSpecifier packageSpecifier = TsPathUtil.ToModuleSpecifier(packageName);
        switch (exports.Type)
        {
            case JSONValueType.NotPresent:
                return "";
            case JSONValueType.String:
            {
                string strValue = (string)exports.Value!;

                // possible strada bug? Always uses compilerOptions of the host project, not those applicable to the targeted package.json!
                RootedFilePath outputFile = default;
                RootedFilePath declarationFile = default;
                if (isImports)
                {
                    outputFile = OutputPathsUtil.GetOutputJSFileNameWorker(targetFileName, options, host);
                    declarationFile = OutputPathsUtil.GetOutputDeclarationFileNameWorker(targetFileName, options, host);
                }

                RootedFilePath extensionSwappedTarget = default;
                if (targetFileName.HasTSFileExtension())
                {
                    extensionSwappedTarget = targetFileName.RemoveFileExtension().AppendSuffix(ModuleUtil.TryGetJSExtensionForFileName(targetFileName, options));
                }
                bool canTryTsExtension = preferTsExtension && targetFileName.HasImplementationTSFileExtension();

                CaseSensitivity caseSensitivity = host.CaseSensitivity();

                switch (mode)
                {
                    case MatchingMode.Exact:
                    {
                        if (TsPathUtil.HasTrailingDirectorySeparator(strValue))
                        {
                            return "";
                        }
                        RootedFilePath resolvedTarget = packageDirectory.ResolveFile(strValue);
                        if (extensionSwappedTarget.AsString().Length > 0 && caseSensitivity.CompareFilePaths(extensionSwappedTarget, resolvedTarget) == 0 ||
                            caseSensitivity.CompareFilePaths(targetFileName, resolvedTarget) == 0 ||
                            outputFile.AsString().Length > 0 && caseSensitivity.CompareFilePaths(outputFile, resolvedTarget) == 0 ||
                            declarationFile.AsString().Length > 0 && caseSensitivity.CompareFilePaths(declarationFile, resolvedTarget) == 0)
                        {
                            return packageName;
                        }
                        break;
                    }
                    case MatchingMode.Directory:
                    {
                        RootedDirectoryPath resolvedTarget = packageDirectory.ResolveDirectory(TsPathUtil.RemoveTrailingDirectorySeparator(strValue));
                        if (canTryTsExtension && caseSensitivity.ContainsPath(TsPathUtil.RootedDirectoryPathFromPath(
                                (RootedPath)targetFileName),
                                (RootedPath)resolvedTarget))
                        {
                            (RelativePath fragment, _) = caseSensitivity.RelativePathFromDirectory(resolvedTarget, targetFileName);
                            return packageSpecifier.Resolve(strValue, fragment.AsString()).AsString();
                        }
                        if (extensionSwappedTarget.AsString().Length > 0 && caseSensitivity.ContainsFilePath(resolvedTarget, extensionSwappedTarget))
                        {
                            (RelativePath fragment, _) = caseSensitivity.RelativePathFromDirectory(resolvedTarget, extensionSwappedTarget);
                            return packageSpecifier.Resolve(strValue, fragment.AsString()).AsString();
                        }
                        if (!canTryTsExtension && caseSensitivity.ContainsFilePath(resolvedTarget, targetFileName))
                        {
                            (RelativePath fragment, _) = caseSensitivity.RelativePathFromDirectory(resolvedTarget, targetFileName);
                            return packageSpecifier.Resolve(strValue, fragment.AsString()).AsString();
                        }
                        if (outputFile.AsString().Length > 0 && caseSensitivity.ContainsFilePath(resolvedTarget, outputFile))
                        {
                            (RelativePath fragment, _) = caseSensitivity.RelativePathFromDirectory(resolvedTarget, outputFile);
                            return packageSpecifier.CombineRelative(fragment).AsString();
                        }
                        if (declarationFile.AsString().Length > 0 && caseSensitivity.ContainsFilePath(resolvedTarget, declarationFile))
                        {
                            (RelativePath fragment, _) = caseSensitivity.RelativePathFromDirectory(resolvedTarget, declarationFile);
                            string jsExtension = GetJSExtensionForFileName(declarationFile, options);
                            RelativePath fragmentWithJsExtension = fragment.ChangeExtension(jsExtension);
                            return packageSpecifier.CombineRelative(fragmentWithJsExtension).AsString();
                        }
                        break;
                    }
                    case MatchingMode.Pattern:
                    {
                        string pathOrPattern = TsPathUtil.ResolvePath(packageDirectory.AsString(), strValue);
                        (string leadingSlice, string trailingSlice, _) = Cut(pathOrPattern, "*");
                        CaseSensitivity patternCaseSensitivity = host.CaseSensitivity();
                        string targetFilePath = targetFileName.AsString();
                        if (canTryTsExtension && StringUtil.HasPrefixAndSuffixWithoutOverlap(targetFilePath, leadingSlice, trailingSlice, patternCaseSensitivity.IsCaseSensitive()))
                        {
                            string starReplacement = targetFilePath[leadingSlice.Length..(targetFilePath.Length - trailingSlice.Length)];
                            return ReplaceFirstStar(packageName, starReplacement);
                        }
                        string extensionSwappedTargetString = extensionSwappedTarget.AsString();
                        if (extensionSwappedTargetString.Length > 0 && StringUtil.HasPrefixAndSuffixWithoutOverlap(extensionSwappedTargetString, leadingSlice, trailingSlice, patternCaseSensitivity.IsCaseSensitive()))
                        {
                            string starReplacement = extensionSwappedTargetString[leadingSlice.Length..(extensionSwappedTargetString.Length - trailingSlice.Length)];
                            return ReplaceFirstStar(packageName, starReplacement);
                        }
                        if (!canTryTsExtension && StringUtil.HasPrefixAndSuffixWithoutOverlap(targetFilePath, leadingSlice, trailingSlice, patternCaseSensitivity.IsCaseSensitive()))
                        {
                            string starReplacement = targetFilePath[leadingSlice.Length..(targetFilePath.Length - trailingSlice.Length)];
                            return ReplaceFirstStar(packageName, starReplacement);
                        }
                        string outputFileString = outputFile.AsString();
                        if (outputFileString.Length > 0 && StringUtil.HasPrefixAndSuffixWithoutOverlap(outputFileString, leadingSlice, trailingSlice, patternCaseSensitivity.IsCaseSensitive()))
                        {
                            string starReplacement = outputFileString[leadingSlice.Length..(outputFileString.Length - trailingSlice.Length)];
                            return ReplaceFirstStar(packageName, starReplacement);
                        }
                        string declarationFileString = declarationFile.AsString();
                        if (declarationFileString.Length > 0 && StringUtil.HasPrefixAndSuffixWithoutOverlap(declarationFileString, leadingSlice, trailingSlice, patternCaseSensitivity.IsCaseSensitive()))
                        {
                            string starReplacement = declarationFileString[leadingSlice.Length..(declarationFileString.Length - trailingSlice.Length)];
                            string substituted = ReplaceFirstStar(packageName, starReplacement);
                            string jsExtension = ModuleUtil.TryGetJSExtensionForFileName(declarationFile, options);
                            if (jsExtension.Length > 0)
                            {
                                return TsPathUtil.ChangeFullExtension(substituted, jsExtension);
                            }
                        }
                        break;
                    }
                }
                return "";
            }
            case JSONValueType.Array:
            {
                ExportsOrImports[] arr = exports.AsArray();
                foreach (ExportsOrImports e in arr)
                {
                    string result = TryGetModuleNameFromExportsOrImports(options, host, targetFileName, packageDirectory, packageName, e, conditions, mode, isImports, preferTsExtension);
                    if (result.Length > 0)
                    {
                        return result;
                    }
                }
                break;
            }
            case JSONValueType.Object:
            {
                // conditional mapping
                OrderedMap<string, ExportsOrImports> obj = exports.AsObject();
                foreach (KeyValuePair<string, ExportsOrImports> entry in obj.Entries())
                {
                    string key = entry.Key;
                    if (key == "default" || Array.IndexOf(conditions ?? [], key) >= 0 || Array.IndexOf(conditions ?? [], "types") >= 0 && ModuleUtil.IsApplicableVersionedTypesKey(key))
                    {
                        string result = TryGetModuleNameFromExportsOrImports(options, host, targetFileName, packageDirectory, packageName, entry.Value, conditions, mode, isImports, preferTsExtension);
                        if (result.Length > 0)
                        {
                            return result;
                        }
                    }
                }
                break;
            }
            case JSONValueType.Null:
                return "";
        }
        return "";
    }

    /// <summary>
    /// Go: <c>modulespecifiers.GetModuleSpecifier</c>.
    /// `importingSourceFile` and `importingSourceFileName`? Why not just use `importingSourceFile.path`?
    /// Because when this is called by the declaration emitter, `importingSourceFile` is the implementation
    /// file, but `importingSourceFileName` and `toFileName` refer to declaration files (the former to the
    /// one currently being produced; the latter to the one being imported). We need an implementation file
    /// just to get its `impliedNodeFormat` and to detect certain preferences from existing import module
    /// specifiers.
    /// </summary>
    public static ModuleSpecifier GetModuleSpecifier(
        CompilerOptions compilerOptions,
        ModuleSpecifierGenerationHost host,
        SourceFile importingSourceFile, // !!! | FutureSourceFile
        RootedFilePath importingSourceFileName,
        ModuleSpecifier oldImportSpecifier, // used only in updatingModuleSpecifier
        RootedFilePath toFileName,
        ModuleSpecifierOptions options) =>
        GetModuleSpecifierWithPreferences(
            compilerOptions,
            host,
            importingSourceFile,
            importingSourceFileName,
            oldImportSpecifier,
            toFileName,
            default,
            options);

    /// <summary>Go: <c>modulespecifiers.UpdateModuleSpecifier</c>.</summary>
    public static ModuleSpecifier UpdateModuleSpecifier(
        CompilerOptions compilerOptions,
        ModuleSpecifierGenerationHost host,
        SourceFile importingSourceFile,
        RootedFilePath importingSourceFileName,
        ModuleSpecifier oldImportSpecifier,
        RootedFilePath toFileName,
        UserPreferences userPreferences,
        ModuleSpecifierOptions options) =>
        GetModuleSpecifierWithPreferences(
            compilerOptions,
            host,
            importingSourceFile,
            importingSourceFileName,
            oldImportSpecifier,
            toFileName,
            userPreferences,
            options);

    /// <summary>Go: <c>modulespecifiers.getModuleSpecifierWithPreferences</c>.</summary>
    internal static ModuleSpecifier GetModuleSpecifierWithPreferences(
        CompilerOptions compilerOptions,
        ModuleSpecifierGenerationHost host,
        SourceFile importingSourceFile, // !!! | FutureSourceFile
        RootedFilePath importingSourceFileName,
        ModuleSpecifier oldImportSpecifier, // used only in updatingModuleSpecifier
        RootedFilePath toFileName,
        UserPreferences userPreferences,
        ModuleSpecifierOptions options)
    {
        Info info = GetInfo(importingSourceFileName, host);
        List<ModulePath> modulePaths = GetAllModulePaths(info, toFileName, host, compilerOptions, userPreferences, options);
        ModuleSpecifierPreferences preferences = GetModuleSpecifierPreferences(userPreferences, host, compilerOptions, importingSourceFile, oldImportSpecifier.AsString());

        ModuleKind resolutionMode = options.OverrideImportMode;
        if (resolutionMode == ResolutionMode.None)
        {
            resolutionMode = host.GetDefaultResolutionModeForFile(importingSourceFile);
        }

        foreach (ModulePath modulePath in modulePaths)
        {
            ModuleSpecifier firstDefined = TryGetModuleNameAsNodeModule(modulePath, info, importingSourceFile, host, compilerOptions, userPreferences, false /*packageNameOnly*/, options.OverrideImportMode);
            if (firstDefined.AsString().Length > 0)
            {
                return firstDefined;
            }
        }

        return GetLocalModuleSpecifier(toFileName, info, compilerOptions, host, resolutionMode, preferences, false);
    }
}

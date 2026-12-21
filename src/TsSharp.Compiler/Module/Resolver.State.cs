// Ported from TypeScript v7.1.2: tsc/internal/module/resolver.go (resolutionState and its methods, package helpers)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Module;

/// <summary>Go: <c>resolutionKindSpecificLoader</c>.</summary>
internal delegate Resolved? ResolutionKindSpecificLoader(Extensions extensions, ResolutionCandidate candidate);

/// <summary>Go: <c>resolutionState</c>. A null <see cref="_tracer"/> means tracing is off.</summary>
internal sealed class ResolutionState
{
    private readonly DefaultResolver _resolver;
    private readonly Tracer? _tracer;

    // request fields
    private string _name = "";
    private RootedDirectoryPath _containingDirectory;
    private bool _containingDirectoryHasTrailingSeparator;
    private bool _isConfigLookup;
    private NodeResolutionFeatures _features;
    private bool _esmMode;
    private string[]? _conditions;
    private Extensions _extensions;
    private readonly CompilerOptions _compilerOptions;
    private string[]? _contentMapperExtensions;
    private FileMatcher? _contentMapperFileMatcher;
    private bool _resolvePackageDirectoryOnly;

    // state fields
    // candidateEndingIsFromConfig is set when the candidate file extension originated from
    // configuration (package.json fields, tsconfig.json paths entries, or wildcard substitutions)
    // rather than from the module specifier written in source code. When true, resolvedUsingTsExtension
    // is suppressed so the checker does not attempt to extract a TS extension from the original specifier.
    private bool _candidateEndingIsFromConfig;
    private bool _resolvedPackageDirectory;
    private readonly List<Diagnostic> _diagnostics = [];

    // unclaimedCandidate is the first existing file skipped because its content mapper
    // extension is outside every mapper's include.
    private RootedFilePath _unclaimedCandidate;

    /// <summary>Go: <c>&amp;resolutionState{compilerOptions: ..., resolver: ...}</c> (all other fields zero).</summary>
    internal ResolutionState(DefaultResolver resolver, CompilerOptions compilerOptions)
    {
        _resolver = resolver;
        _compilerOptions = compilerOptions;
    }

    /// <summary>Go: <c>newResolutionState</c>.</summary>
    internal ResolutionState(
        string name,
        RootedDirectoryPath containingDirectory,
        bool isTypeReferenceDirective,
        ModuleKind resolutionMode,
        CompilerOptions compilerOptions,
        IResolvedProjectReference? redirectedReference,
        DefaultResolver resolver,
        Tracer? traceBuilder)
    {
        _name = name;
        _containingDirectory = containingDirectory;
        _compilerOptions = ModuleUtil.GetCompilerOptionsWithRedirect(compilerOptions, redirectedReference);
        _resolver = resolver;
        _tracer = traceBuilder;
        _contentMapperExtensions = resolver.Data.ContentMappers.Extensions;
        _contentMapperFileMatcher = resolver.Data.ContentMappers.FileMatcher;
        if (redirectedReference is not null && redirectedReference.CompilerOptions() is not null)
        {
            _contentMapperExtensions = redirectedReference.ContentMapperExtensions();
            _contentMapperFileMatcher = redirectedReference.ContentMapperFileMatcher();
        }

        if (isTypeReferenceDirective)
        {
            _extensions = Extensions.Declaration;
        }
        else if (compilerOptions.NoDtsResolution == Tristate.TSTrue)
        {
            _extensions = Extensions.ImplementationFiles;
        }
        else
        {
            _extensions = Extensions.TypeScript | Extensions.JavaScript | Extensions.Declaration;
        }

        if (!isTypeReferenceDirective && compilerOptions.GetResolveJsonModule())
        {
            _extensions |= Extensions.Json;
        }

        switch (compilerOptions.GetModuleResolutionKind())
        {
            case ModuleResolutionKind.Node16:
                _features = NodeResolutionFeatures.Node16Default;
                _esmMode = resolutionMode == ModuleKind.ESNext;
                _conditions = ModuleUtil.GetConditions(compilerOptions, resolutionMode);
                break;
            case ModuleResolutionKind.NodeNext:
                _features = NodeResolutionFeatures.NodeNextDefault;
                _esmMode = resolutionMode == ModuleKind.ESNext;
                _conditions = ModuleUtil.GetConditions(compilerOptions, resolutionMode);
                break;
            case ModuleResolutionKind.Bundler:
                _features = ModuleUtil.GetNodeResolutionFeatures(compilerOptions);
                _conditions = ModuleUtil.GetConditions(compilerOptions, resolutionMode);
                break;
        }
    }

    /// <summary>The state <c>GetEntrypointsFromPackageJsonInfo</c> builds (no request name, no tracer).</summary>
    internal static ResolutionState ForEntrypoints(DefaultResolver resolver, Extensions extensions, NodeResolutionFeatures features) =>
        new(resolver, resolver.CompilerOptions)
        {
            _extensions = extensions,
            _features = features,
            _contentMapperExtensions = resolver.Data.ContentMappers.Extensions,
            _contentMapperFileMatcher = resolver.Data.ContentMappers.FileMatcher,
        };

    internal bool IsConfigLookup
    {
        get => _isConfigLookup;
        set => _isConfigLookup = value;
    }

    internal bool ResolvePackageDirectoryOnly
    {
        get => _resolvePackageDirectoryOnly;
        set => _resolvePackageDirectoryOnly = value;
    }

    internal RootedFilePath UnclaimedCandidate => _unclaimedCandidate;

    internal Extensions GetExtensions() => _extensions;

    internal void SetExtensions(Extensions extensions) => _extensions = extensions;

    private IFS Fs => _resolver.Fs;

    private string ContainingDirectoryPath()
    {
        if (_containingDirectoryHasTrailingSeparator)
        {
            return TsPathUtil.EnsureTrailingDirectorySeparator(_containingDirectory.AsString());
        }
        return _containingDirectory.AsString();
    }

    private Diagnostic[]? DiagnosticsSnapshot() => _diagnostics.Count == 0 ? null : _diagnostics.ToArray();

    internal ResolvedTypeReferenceDirective ResolveTypeReferenceDirective(RootedDirectoryPath[] typeRoots, bool fromConfig, bool fromInferredTypesContainingFile)
    {
        // Primary lookup
        if (typeRoots.Length > 0)
        {
            _tracer?.Write(Diagnostics.Resolving_with_primary_search_path_0, DefaultResolver.JoinDirectories(typeRoots, ", "));
            foreach (RootedDirectoryPath typeRoot in typeRoots)
            {
                ResolutionCandidate candidate = GetCandidateFromTypeRoot(typeRoot);
                bool directoryExists = Fs.DirectoryExists(typeRoot);
                if (!directoryExists)
                {
                    _tracer?.Write(Diagnostics.Directory_0_does_not_exist_skipping_all_lookups_in_it, typeRoot);
                    continue;
                }
                if (fromConfig)
                {
                    // Custom typeRoots resolve as file or directory just like we do modules
                    if (!candidate.HasTrailingDirectorySeparator())
                    {
                        Resolved? resolvedFromFile = LoadModuleFromFile(Extensions.Declaration, candidate);
                        if (!resolvedFromFile.ShouldContinueSearching())
                        {
                            RootedDirectoryPath packageDirectory = ModuleUtil.NodeModulePackageRootForFile(resolvedFromFile!.Path);
                            if (!packageDirectory.IsEmpty)
                            {
                                resolvedFromFile.PackageId = GetPackageId(resolvedFromFile.Path, GetPackageJsonInfo(PackageDirectoryOf(packageDirectory)));
                            }
                            return CreateResolvedTypeReferenceDirective(resolvedFromFile, primary: true);
                        }
                    }
                }
                Resolved? resolvedFromDirectory = LoadNodeModuleFromDirectory(Extensions.Declaration, candidate, considerPackageJson: true);
                if (!resolvedFromDirectory.ShouldContinueSearching())
                {
                    return CreateResolvedTypeReferenceDirective(resolvedFromDirectory, primary: true);
                }
            }
        }
        else
        {
            _tracer?.Write(Diagnostics.Root_directory_cannot_be_determined_skipping_primary_search_paths);
        }

        // Secondary lookup
        Resolved? resolved = null;
        if (!fromConfig || !fromInferredTypesContainingFile)
        {
            _tracer?.Write(Diagnostics.Looking_up_in_node_modules_folder_initial_location_0, ContainingDirectoryPath());
            if (!TsPathUtil.IsExternalModuleNameRelative(_name))
            {
                resolved = LoadModuleFromNearestNodeModulesDirectory(typesScopeOnly: false);
            }
            else
            {
                ResolutionCandidate candidate = ModuleUtil.NormalizePathForCJSResolution(_containingDirectory, _name);
                resolved = NodeLoadModuleByRelativeName(Extensions.Declaration, candidate, considerPackageJson: true);
            }
        }
        else
        {
            _tracer?.Write(Diagnostics.Resolving_type_reference_directive_for_program_that_specifies_custom_typeRoots_skipping_lookup_in_node_modules_folder);
        }
        return CreateResolvedTypeReferenceDirective(resolved, primary: false);
    }

    private ResolutionCandidate GetCandidateFromTypeRoot(RootedDirectoryPath typeRoot)
    {
        string nameForLookup = _name;
        if (typeRoot.BaseName() == "@types" && typeRoot.AsPath().Directory().BaseName() == "node_modules")
        {
            nameForLookup = MangleScopedPackageName(_name);
        }
        return ResolutionCandidate.FromDirectoryPath(typeRoot, nameForLookup);
    }

    private string MangleScopedPackageName(string name)
    {
        string mangled = ModuleUtil.MangleScopedPackageName(name);
        if (_tracer is not null && mangled != name)
        {
            _tracer.Write(Diagnostics.Scoped_package_detected_looking_in_0, mangled);
        }
        return mangled;
    }

    /// <summary>
    /// resolveFromTypeRoot tries to resolve a module name from the configured typeRoots.
    /// This is used as a fallback after node_modules resolution fails, for declaration file lookups.
    /// Returns nil if typeRoots is not configured or if no matching module is found in any typeRoot directory.
    /// </summary>
    private Resolved? ResolveFromTypeRoot()
    {
        if (_compilerOptions.TypeRoots is null)
        {
            return null;
        }
        foreach (RootedDirectoryPath typeRoot in _compilerOptions.TypeRoots)
        {
            ResolutionCandidate candidate = GetCandidateFromTypeRoot(typeRoot);
            bool directoryExists = Fs.DirectoryExists(typeRoot);
            if (!directoryExists)
            {
                _tracer?.Write(Diagnostics.Directory_0_does_not_exist_skipping_all_lookups_in_it, typeRoot);
                continue;
            }
            if (!candidate.HasTrailingDirectorySeparator())
            {
                Resolved? resolvedFromFile = LoadModuleFromFile(Extensions.Declaration, candidate);
                if (!resolvedFromFile.ShouldContinueSearching())
                {
                    RootedDirectoryPath packageDirectory = ModuleUtil.NodeModulePackageRootForFile(resolvedFromFile!.Path);
                    if (!packageDirectory.IsEmpty)
                    {
                        resolvedFromFile.PackageId = GetPackageId(resolvedFromFile.Path, GetPackageJsonInfo(PackageDirectoryOf(packageDirectory)));
                    }
                    return resolvedFromFile;
                }
            }
            Resolved? resolved = LoadNodeModuleFromDirectory(Extensions.Declaration, candidate, considerPackageJson: true);
            if (!resolved.ShouldContinueSearching())
            {
                return resolved;
            }
        }
        return null;
    }

    internal InfoCacheEntry? GetPackageScopeForPath(RootedDirectoryPath directory)
    {
        PackageDirectory packageDirectory = _resolver.Data.PackageJsonInfoCache.PackageDirectory(directory);
        return PackageJsonUtil.ForEachAncestorDirectoryStoppingAtGlobalCache(
            _resolver.Data.TypingsLocation,
            packageDirectory,
            dir =>
            {
                InfoCacheEntry? result = GetPackageJsonInfo(dir);
                return (result, result is not null);
            });
    }

    internal ResolvedModule ResolveNodeLike()
    {
        if (_tracer is not null)
        {
            string conditions = JoinQuoted(_conditions);
            if (_esmMode)
            {
                _tracer.Write(Diagnostics.Resolving_in_0_mode_with_conditions_1, "ESM", conditions);
            }
            else
            {
                _tracer.Write(Diagnostics.Resolving_in_0_mode_with_conditions_1, "CJS", conditions);
            }
        }
        ResolvedModule result = ResolveNodeLikeWorker();
        if (_resolvedPackageDirectory &&
            !_isConfigLookup &&
            (_features & NodeResolutionFeatures.Exports) != 0 &&
            (_extensions & (Extensions.TypeScript | Extensions.Declaration)) != 0 &&
            !TsPathUtil.IsExternalModuleNameRelative(_name) &&
            result.IsResolved() &&
            result.IsExternalLibraryImport &&
            !ModuleUtil.ExtensionIsOk(Extensions.TypeScript | Extensions.Declaration, result.Extension) &&
            _conditions.AsSpan().Contains("import"))
        {
            _tracer?.Write(Diagnostics.Resolution_of_non_relative_name_failed_trying_with_modern_Node_resolution_features_disabled_to_see_if_npm_library_needs_configuration_update);
            _features &= ~NodeResolutionFeatures.Exports;
            _extensions &= Extensions.TypeScript | Extensions.Declaration;
            int diagnosticsCount = _diagnostics.Count;
            ResolvedModule diagnosticResult = ResolveNodeLikeWorker();
            if (diagnosticResult.IsResolved() && diagnosticResult.IsExternalLibraryImport)
            {
                result.AlternateResult = diagnosticResult.ResolvedFileName;
            }
            _diagnostics.RemoveRange(diagnosticsCount, _diagnostics.Count - diagnosticsCount);
        }
        return result;
    }

    private static string JoinQuoted(string[]? conditions)
    {
        if (conditions is null || conditions.Length == 0)
        {
            return "";
        }
        var builder = new StringBuilder();
        for (int i = 0; i < conditions.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }
            builder.Append('\'').Append(conditions[i]).Append('\'');
        }
        return builder.ToString();
    }

    private ResolvedModule ResolveNodeLikeWorker()
    {
        Resolved? resolved = TryLoadModuleUsingOptionalResolutionSettings();
        if (!resolved.ShouldContinueSearching())
        {
            return CreateResolvedModuleHandlingSymlink(resolved);
        }

        if (!TsPathUtil.IsExternalModuleNameRelative(_name))
        {
            if ((_features & NodeResolutionFeatures.Imports) != 0 && _name.StartsWith('#'))
            {
                resolved = LoadModuleFromImports();
                if (!resolved.ShouldContinueSearching())
                {
                    return CreateResolvedModuleHandlingSymlink(resolved);
                }
            }
            if ((_features & NodeResolutionFeatures.SelfName) != 0)
            {
                resolved = LoadModuleFromSelfNameReference();
                if (!resolved.ShouldContinueSearching())
                {
                    return CreateResolvedModuleHandlingSymlink(resolved);
                }
            }
            if (_name.Contains(':'))
            {
                _tracer?.Write(Diagnostics.Skipping_module_0_that_looks_like_an_absolute_URI_target_file_types_Colon_1, _name, _extensions.String());
                return CreateResolvedModule(null, false);
            }
            _tracer?.Write(Diagnostics.Loading_module_0_from_node_modules_folder_target_file_types_Colon_1, _name, _extensions.String());
            resolved = LoadModuleFromNearestNodeModulesDirectory(typesScopeOnly: false);
            if (!resolved.ShouldContinueSearching())
            {
                return CreateResolvedModuleHandlingSymlink(resolved);
            }
            if ((_extensions & Extensions.Declaration) != 0)
            {
                resolved = ResolveFromTypeRoot();
                if (!resolved.ShouldContinueSearching())
                {
                    return CreateResolvedModuleHandlingSymlink(resolved);
                }
            }
        }
        else
        {
            ResolutionCandidate candidate = ModuleUtil.NormalizePathForCJSResolution(_containingDirectory, _name);
            Resolved? relative = NodeLoadModuleByRelativeName(_extensions, candidate, true);
            return CreateResolvedModule(
                relative,
                relative is not null && relative.Path.ContainsLowercaseDirectorySequence("/node_modules/"));
        }
        return CreateResolvedModule(null, false);
    }

    private Resolved? LoadModuleFromSelfNameReference()
    {
        InfoCacheEntry? scope = GetPackageScopeForPath(_containingDirectory);
        if (!scope.Exists() || scope!.Contents!.Exports.IsFalsy())
        {
            // !!! falsy check seems wrong?
            return Resolved.ContinueSearching();
        }
        (string name, bool ok) = scope.Contents.Name.GetValue();
        if (!ok)
        {
            return Resolved.ContinueSearching();
        }
        string[] parts = TsPathUtil.GetPathComponents(_name);
        string[] nameParts = TsPathUtil.GetPathComponents(name);
        if (parts.Length < nameParts.Length || !nameParts.AsSpan().SequenceEqual(parts.AsSpan(0, nameParts.Length)))
        {
            return Resolved.ContinueSearching();
        }
        ReadOnlySpan<string> trailingParts = parts.AsSpan(nameParts.Length);
        string subpath;
        if (trailingParts.Length > 0)
        {
            subpath = TsPathUtil.CombinePaths(".", trailingParts);
        }
        else
        {
            subpath = ".";
        }
        // Maybe TODO: splitting extensions into two priorities should be unnecessary, except
        // https://github.com/microsoft/TypeScript/issues/50762 makes the behavior different.
        // As long as that bug exists, we need to do two passes here in self-name loading
        // in order to be consistent with (non-self) library-name loading in
        // `loadModuleFromNearestNodeModulesDirectoryWorker`, which uses two passes in order
        // to prioritize `@types` packages higher up the directory tree over untyped
        // implementation packages. See the selfNameModuleAugmentation.ts test for why this
        // matters.
        //
        // However, there's an exception. If the user has `allowJs` and `declaration`, we need
        // to ensure that self-name imports of their own package can resolve back to their
        // input JS files via `tryLoadInputFileForPath` at a higher priority than their output
        // declaration files, so we need to do a single pass with all extensions for that case.
        if (_compilerOptions.GetAllowJS() && !_containingDirectory.ContainsLowercaseDirectorySequence("/node_modules/"))
        {
            return LoadModuleFromExports(scope, _extensions, subpath);
        }
        Extensions priorityExtensions = _extensions & (Extensions.TypeScript | Extensions.Declaration);
        Extensions secondaryExtensions = _extensions & ~(Extensions.TypeScript | Extensions.Declaration);
        Resolved? resolved = LoadModuleFromExports(scope, priorityExtensions, subpath);
        if (!resolved.ShouldContinueSearching())
        {
            return resolved;
        }
        return LoadModuleFromExports(scope, secondaryExtensions, subpath);
    }

    private Resolved? LoadModuleFromImports()
    {
        if (_name == "#" || (_name.StartsWith("#/", StringComparison.Ordinal) && (_features & NodeResolutionFeatures.ImportsPatternRoot) == 0))
        {
            _tracer?.Write(Diagnostics.Invalid_import_specifier_0_has_no_possible_resolutions, _name);
            return Resolved.ContinueSearching();
        }
        RootedDirectoryPath directoryPath = _containingDirectory;
        InfoCacheEntry? scope = GetPackageScopeForPath(directoryPath);
        if (!scope.Exists())
        {
            _tracer?.Write(Diagnostics.Directory_0_has_no_containing_package_json_scope_Imports_will_not_resolve, directoryPath.AsString());
            return Resolved.ContinueSearching();
        }
        if (scope!.Contents!.Imports.Type != JSONValueType.Object)
        {
            // !!! Old compiler only checks for undefined, but then assumes `imports` is an object if present.
            // Maybe should have a new diagnostic for imports of an invalid type. Also, array should be handled?
            _tracer?.Write(Diagnostics.X_package_json_scope_0_has_no_imports_defined, scope.PackageDirectory);
            return Resolved.ContinueSearching();
        }

        Resolved? result = LoadModuleFromExportsOrImports(_extensions, _name, scope.Contents.Imports.AsObject(), scope, isImports: true);
        if (!result.ShouldContinueSearching())
        {
            return result;
        }

        _tracer?.Write(Diagnostics.Import_specifier_0_does_not_exist_in_package_json_scope_at_path_1, _name, scope.PackageDirectory);
        return Resolved.ContinueSearching();
    }

    private Resolved? LoadModuleFromExports(InfoCacheEntry? packageInfo, Extensions ext, string subpath)
    {
        // !!! This is ported exactly, but the falsy check seems wrong
        if (!packageInfo.Exists() || packageInfo!.Contents!.Exports.IsFalsy())
        {
            return Resolved.ContinueSearching();
        }

        if (subpath == ".")
        {
            ExportsOrImports mainExport = default;
            switch (packageInfo.Contents.Exports.Type)
            {
                case JSONValueType.String:
                case JSONValueType.Array:
                    mainExport = packageInfo.Contents.Exports;
                    break;
                case JSONValueType.Object:
                    if (packageInfo.Contents.Exports.IsConditions())
                    {
                        mainExport = packageInfo.Contents.Exports;
                    }
                    else
                    {
                        (ExportsOrImports dot, bool ok) = packageInfo.Contents.Exports.AsObject().Get(".");
                        if (ok)
                        {
                            mainExport = dot;
                        }
                    }
                    break;
            }
            if (mainExport.Type != JSONValueType.NotPresent)
            {
                return LoadModuleFromTargetExportOrImport(ext, subpath, packageInfo, isImports: false, mainExport, "", isPattern: false, ".");
            }
        }
        else if (packageInfo.Contents.Exports.Type == JSONValueType.Object && packageInfo.Contents.Exports.IsSubpaths())
        {
            Resolved? result = LoadModuleFromExportsOrImports(ext, subpath, packageInfo.Contents.Exports.AsObject(), packageInfo, isImports: false);
            if (!result.ShouldContinueSearching())
            {
                return result;
            }
        }

        _tracer?.Write(Diagnostics.Export_specifier_0_does_not_exist_in_package_json_scope_at_path_1, subpath, packageInfo.PackageDirectory);
        return Resolved.ContinueSearching();
    }

    private Resolved? LoadModuleFromExportsOrImports(
        Extensions extensions,
        string moduleName,
        OrderedMap<string, ExportsOrImports> lookupTable,
        InfoCacheEntry scope,
        bool isImports)
    {
        if (!moduleName.EndsWith('/') && !moduleName.Contains('*'))
        {
            (ExportsOrImports target, bool ok) = lookupTable.Get(moduleName);
            if (ok)
            {
                return LoadModuleFromTargetExportOrImport(extensions, moduleName, scope, isImports, target, "", isPattern: false, moduleName);
            }
        }

        var expandingKeys = new List<string>(lookupTable.Size());
        foreach (string key in lookupTable.Keys())
        {
            if (key.AsSpan().Count('*') == 1 || key.EndsWith('/'))
            {
                expandingKeys.Add(key);
            }
        }
        GoSort.SortFunc(expandingKeys, ModuleUtil.ComparePatternKeys);

        foreach (string potentialTarget in expandingKeys)
        {
            if ((_features & NodeResolutionFeatures.ExportsPatternTrailers) != 0 && ModuleUtil.MatchesPatternWithTrailer(potentialTarget, moduleName))
            {
                (ExportsOrImports target, _) = lookupTable.Get(potentialTarget);
                int starPos = potentialTarget.IndexOf('*');
                string subpath = moduleName[starPos..(moduleName.Length - (potentialTarget.Length - 1 - starPos))];
                return LoadModuleFromTargetExportOrImport(extensions, moduleName, scope, isImports, target, subpath, isPattern: true, potentialTarget);
            }
            else if (potentialTarget.EndsWith('*') && moduleName.AsSpan().StartsWith(potentialTarget.AsSpan(0, potentialTarget.Length - 1), StringComparison.Ordinal))
            {
                (ExportsOrImports target, _) = lookupTable.Get(potentialTarget);
                string subpath = moduleName[(potentialTarget.Length - 1)..];
                return LoadModuleFromTargetExportOrImport(extensions, moduleName, scope, isImports, target, subpath, isPattern: true, potentialTarget);
            }
            else if (moduleName.StartsWith(potentialTarget, StringComparison.Ordinal))
            {
                (ExportsOrImports target, _) = lookupTable.Get(potentialTarget);
                string subpath = moduleName[potentialTarget.Length..];
                return LoadModuleFromTargetExportOrImport(extensions, moduleName, scope, isImports, target, subpath, isPattern: false, potentialTarget);
            }
        }

        return Resolved.ContinueSearching();
    }

    private static bool ContainsInvalidSegment(ReadOnlySpan<string> parts) =>
        parts.Contains("..") || parts.Contains(".") || parts.Contains("node_modules");

    private Resolved? LoadModuleFromTargetExportOrImport(Extensions extensions, string moduleName, InfoCacheEntry scope, bool isImports,
        ExportsOrImports target, string subpath, bool isPattern, string key)
    {
        switch (target.Type)
        {
            case JSONValueType.String:
            {
                string targetString = target.Value as string ?? "";
                if (!isPattern && subpath.Length > 0 && !targetString.EndsWith('/'))
                {
                    _tracer?.Write(Diagnostics.X_package_json_scope_0_has_invalid_type_for_target_of_specifier_1, scope.PackageDirectory, moduleName);
                    return Resolved.ContinueSearching();
                }
                if (!targetString.StartsWith("./", StringComparison.Ordinal))
                {
                    if (isImports && !targetString.StartsWith("../", StringComparison.Ordinal) && !targetString.StartsWith('/') && !TsPathUtil.IsRootedDiskPath(targetString))
                    {
                        string combinedLookup = targetString + subpath;
                        if (isPattern)
                        {
                            combinedLookup = targetString.Replace("*", subpath, StringComparison.Ordinal);
                        }
                        string scopeContainingDirectory = TsPathUtil.EnsureTrailingDirectorySeparator(scope.PackageDirectory.AsDirectoryPath().AsString());
                        if (_tracer is not null)
                        {
                            _tracer.Write(Diagnostics.Using_0_subpath_1_with_target_2, "imports", key, combinedLookup);
                            _tracer.Write(Diagnostics.Resolving_module_0_from_1, combinedLookup, scopeContainingDirectory);
                        }
                        (string name, RootedDirectoryPath containingDirectory, bool containingDirectoryHasTrailingSeparator) =
                            (_name, _containingDirectory, _containingDirectoryHasTrailingSeparator);
                        _name = combinedLookup;
                        _containingDirectory = scope.PackageDirectory.AsDirectoryPath();
                        _containingDirectoryHasTrailingSeparator = true;
                        try
                        {
                            ResolvedModule result = ResolveNodeLike();
                            if (result.IsResolved())
                            {
                                return new Resolved
                                {
                                    Path = result.ResolvedFileName,
                                    Extension = result.Extension,
                                    PackageId = result.PackageId,
                                    OriginalPath = result.OriginalPath,
                                    ResolvedUsingTsExtension = result.ResolvedUsingTsExtension,
                                };
                            }
                            return Resolved.ContinueSearching();
                        }
                        finally
                        {
                            (_name, _containingDirectory, _containingDirectoryHasTrailingSeparator) = (name, containingDirectory, containingDirectoryHasTrailingSeparator);
                        }
                    }
                    _tracer?.Write(Diagnostics.X_package_json_scope_0_has_invalid_type_for_target_of_specifier_1, scope.PackageDirectory, moduleName);
                    return Resolved.ContinueSearching();
                }
                string[] parts;
                if (TsPathUtil.PathIsRelative(targetString))
                {
                    parts = TsPathUtil.GetPathComponents(targetString)[1..];
                }
                else
                {
                    parts = TsPathUtil.GetPathComponents(targetString);
                }
                ReadOnlySpan<string> partsAfterFirst = parts.AsSpan(1);
                if (ContainsInvalidSegment(partsAfterFirst))
                {
                    _tracer?.Write(Diagnostics.X_package_json_scope_0_has_invalid_type_for_target_of_specifier_1, scope.PackageDirectory, moduleName);
                    return Resolved.ContinueSearching();
                }
                // TODO: Assert that `resolvedTarget` is actually within the package directory? That's what the spec says.... but I'm not sure we need
                // to be in the business of validating everyone's import and export map correctness.
                string[] subpathParts = TsPathUtil.GetPathComponents(subpath);
                if (ContainsInvalidSegment(subpathParts))
                {
                    _tracer?.Write(Diagnostics.X_package_json_scope_0_has_invalid_type_for_target_of_specifier_1, scope.PackageDirectory, moduleName);
                    return Resolved.ContinueSearching();
                }

                string targetPath;
                if (isPattern)
                {
                    targetPath = targetString.Replace("*", subpath, StringComparison.Ordinal);
                }
                else
                {
                    targetPath = targetString + subpath;
                }
                _tracer?.Write(Diagnostics.Using_0_subpath_1_with_target_2, isImports ? "imports" : "exports", key, targetPath);
                ResolutionCandidate finalPath = ResolutionCandidate.FromDirectoryPath(scope.PackageDirectory.AsDirectoryPath(), targetPath);
                Resolved? inputLink = TryLoadInputFileForPath(finalPath, subpath, scope.PackageDirectory.ResolveFile("package.json"), isImports);
                if (!inputLink.ShouldContinueSearching())
                {
                    inputLink!.PackageId = GetPackageId(inputLink.Path, scope);
                    return inputLink;
                }
                Resolved? fromField = LoadFileNameFromPackageJSONField(extensions, finalPath, targetString);
                if (!fromField.ShouldContinueSearching())
                {
                    fromField!.PackageId = GetPackageId(fromField.Path, scope);
                    return fromField;
                }
                return Resolved.ContinueSearching();
            }

            case JSONValueType.Object:
            {
                _tracer?.Write(Diagnostics.Entering_conditional_exports);
                foreach (string condition in target.AsObject().Keys())
                {
                    if (ConditionMatches(condition))
                    {
                        _tracer?.Write(Diagnostics.Matched_0_condition_1, isImports ? "imports" : "exports", condition);
                        (ExportsOrImports subTarget, _) = target.AsObject().Get(condition);
                        Resolved? result = LoadModuleFromTargetExportOrImport(extensions, moduleName, scope, isImports, subTarget, subpath, isPattern, key);
                        if (!result.ShouldContinueSearching())
                        {
                            if (result.IsResolved() && _tracer is not null)
                            {
                                _tracer.Write(Diagnostics.Resolved_under_condition_0, condition);
                            }
                            _tracer?.Write(Diagnostics.Exiting_conditional_exports);
                            return result;
                        }
                        else
                        {
                            _tracer?.Write(Diagnostics.Failed_to_resolve_under_condition_0, condition);
                        }
                    }
                    else
                    {
                        _tracer?.Write(Diagnostics.Saw_non_matching_condition_0, condition);
                    }
                }
                _tracer?.Write(Diagnostics.Exiting_conditional_exports);
                return Resolved.ContinueSearching();
            }

            case JSONValueType.Array:
            {
                ExportsOrImports[] elements = target.AsArray();
                if (elements.Length == 0)
                {
                    _tracer?.Write(Diagnostics.X_package_json_scope_0_has_invalid_type_for_target_of_specifier_1, scope.PackageDirectory, moduleName);
                    return Resolved.ContinueSearching();
                }
                foreach (ExportsOrImports elem in elements)
                {
                    Resolved? result = LoadModuleFromTargetExportOrImport(extensions, moduleName, scope, isImports, elem, subpath, isPattern, key);
                    if (!result.ShouldContinueSearching())
                    {
                        return result;
                    }
                }
                break;
            }

            case JSONValueType.Null:
                _tracer?.Write(Diagnostics.X_package_json_scope_0_explicitly_maps_specifier_1_to_null, scope.PackageDirectory, moduleName);
                return Resolved.Unresolved();
        }

        _tracer?.Write(Diagnostics.X_package_json_scope_0_has_invalid_type_for_target_of_specifier_1, scope.PackageDirectory, moduleName);
        return Resolved.ContinueSearching();
    }

    private Resolved? TryLoadInputFileForPath(ResolutionCandidate finalCandidate, string entry, RootedFilePath packagePath, bool isImports)
    {
        if (finalCandidate.DirectoryOnly)
        {
            return Resolved.ContinueSearching();
        }
        RootedPath finalPath = finalCandidate.Path;
        RootedFilePath finalFileName = TsPathUtil.RootedFilePathFromPath(finalPath);
        CaseSensitivity caseSensitivity = Fs.CaseSensitivity();
        // Replace any references to outputs for files in the program with the input files to support package self-names used with outDir
        if (!_isConfigLookup &&
            (!_compilerOptions.DeclarationDir.IsEmpty || !_compilerOptions.OutDir.IsEmpty) &&
            !finalFileName.ContainsLowercaseDirectorySequence("/node_modules/") &&
            (_compilerOptions.ConfigFilePath.IsEmpty || caseSensitivity.ContainsFilePath(
                packagePath.Directory(),
                _compilerOptions.ConfigFilePath)))
        {
            // Note: this differs from Strada's tryLoadInputFileForPath in that it
            // does not attempt to perform "guesses", instead requring a clear root indicator.

            RootedDirectoryPath rootDir;
            if (!_compilerOptions.RootDir.IsEmpty)
            {
                // A `rootDir` compiler option strongly indicates the root location
                rootDir = _compilerOptions.RootDir;
            }
            else if (!_compilerOptions.ConfigFilePath.IsEmpty)
            {
                // When no explicit rootDir is set, treat the config file's directory as the project root, which establishes the common source directory, so no other locations need to be checked.
                rootDir = _compilerOptions.ConfigFilePath.Directory();
            }
            else
            {
                Diagnostic diagnostic = AstUtil.NewDiagnostic(
                    null!,
                    default,
                    isImports
                        ? Diagnostics.The_project_root_is_ambiguous_but_is_required_to_resolve_import_map_entry_0_in_file_1_Supply_the_rootDir_compiler_option_to_disambiguate
                        : Diagnostics.The_project_root_is_ambiguous_but_is_required_to_resolve_export_map_entry_0_in_file_1_Supply_the_rootDir_compiler_option_to_disambiguate,
                    entry == "" ? "." : entry, // replace empty string with `.` - the reverse of the operation done when entries are built - so main entrypoint errors don't look weird
                    packagePath.AsString());
                _diagnostics.Add(diagnostic);
                return Resolved.Unresolved();
            }

            RootedDirectoryPath[]? candidateDirectories = GetOutputDirectories();
            foreach (RootedDirectoryPath candidateDir in candidateDirectories.AsSpan())
            {
                (RelativePath pathFragment, bool ok) = caseSensitivity.RelativeFilePathFromDirectory(candidateDir, finalFileName);
                if (ok)
                {
                    // The matched export is looking up something in either the out declaration or js dir, now map the written path back into the source dir and source extension
                    RootedFilePath possibleInputBase = rootDir.ResolveRelativeFile(pathFragment);
                    foreach (string ext in s_jsAndDtsExtensions)
                    {
                        if (possibleInputBase.ExtensionIs(ext))
                        {
                            string[] inputExts = possibleInputBase.PossibleOriginalInputExtensions();
                            foreach (string possibleExt in inputExts)
                            {
                                if (!ModuleUtil.ExtensionIsOk(_extensions, possibleExt))
                                {
                                    continue;
                                }
                                RootedFilePath possibleInputWithInputExtension = possibleInputBase.ChangeExtension(possibleExt);
                                if (Fs.FileExists(possibleInputWithInputExtension))
                                {
                                    Resolved? resolved = LoadFileNameFromPackageJSONField(_extensions, ResolutionCandidate.FromFileName(possibleInputWithInputExtension), "");
                                    if (!resolved.ShouldContinueSearching())
                                    {
                                        return resolved;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        return Resolved.ContinueSearching();
    }

    private static readonly string[] s_jsAndDtsExtensions =
    [
        TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionCjs, TsPathUtil.ExtensionJs, TsPathUtil.ExtensionJson,
        TsPathUtil.ExtensionDmts, TsPathUtil.ExtensionDcts, TsPathUtil.ExtensionDts,
    ];

    internal RootedDirectoryPath[]? GetOutputDirectories()
    {
        List<RootedDirectoryPath>? candidateDirectories = null;
        if (!_compilerOptions.DeclarationDir.IsEmpty)
        {
            (candidateDirectories ??= []).Add(_compilerOptions.DeclarationDir);
        }
        if (!_compilerOptions.OutDir.IsEmpty && _compilerOptions.OutDir != _compilerOptions.DeclarationDir)
        {
            (candidateDirectories ??= []).Add(_compilerOptions.OutDir);
        }
        return candidateDirectories?.ToArray();
    }

    internal Resolved? LoadModuleFromNearestNodeModulesDirectory(bool typesScopeOnly)
    {
        ModuleKind mode = ModuleKind.CommonJS;
        if (_esmMode || ConditionMatches("import"))
        {
            mode = ModuleKind.ESNext;
        }
        // Do (up to) two passes through node_modules:
        //   1. For each ancestor node_modules directory, try to find:
        //      i.  TS/DTS files in the implementation package
        //      ii. DTS files in the @types package
        //   2. For each ancestor node_modules directory, try to find:
        //      i.  JS files in the implementation package
        Extensions priorityExtensions = _extensions & (Extensions.TypeScript | Extensions.Declaration);
        Extensions secondaryExtensions = _extensions & ~(Extensions.TypeScript | Extensions.Declaration);
        // (1)
        if (priorityExtensions != 0)
        {
            _tracer?.Write(Diagnostics.Searching_all_ancestor_node_modules_directories_for_preferred_extensions_Colon_0, priorityExtensions.String());
            Resolved? result = LoadModuleFromNearestNodeModulesDirectoryWorker(priorityExtensions, mode, typesScopeOnly);
            if (!result.ShouldContinueSearching())
            {
                return result;
            }
        }
        // (2)
        if (secondaryExtensions != 0 && !typesScopeOnly)
        {
            _tracer?.Write(Diagnostics.Searching_all_ancestor_node_modules_directories_for_fallback_extensions_Colon_0, secondaryExtensions.String());
            return LoadModuleFromNearestNodeModulesDirectoryWorker(secondaryExtensions, mode, typesScopeOnly);
        }
        return Resolved.ContinueSearching();
    }

    private Resolved? LoadModuleFromNearestNodeModulesDirectoryWorker(Extensions ext, ModuleKind mode, bool typesScopeOnly)
    {
        _ = mode;
        (Resolved? result, _) = _containingDirectory.ForEachAncestorDirectory<Resolved?>(directory =>
        {
            // !!! stop at global cache
            if (directory.AsPath().BaseName() != "node_modules")
            {
                Resolved? result = LoadModuleFromImmediateNodeModulesDirectory(ext, directory, typesScopeOnly);
                return (result, !result.ShouldContinueSearching());
            }
            return (Resolved.ContinueSearching(), false);
        });
        return result;
    }

    internal Resolved? LoadModuleFromImmediateNodeModulesDirectory(Extensions extensions, RootedDirectoryPath directory, bool typesScopeOnly)
    {
        RootedDirectoryPath nodeModulesFolder = directory.ResolveDirectory("node_modules");
        if (!Fs.DirectoryExists(nodeModulesFolder))
        {
            _tracer?.Write(Diagnostics.Directory_0_does_not_exist_skipping_all_lookups_in_it, nodeModulesFolder);
            return Resolved.ContinueSearching();
        }

        if (!typesScopeOnly)
        {
            Resolved? packageResult = LoadModuleFromSpecificNodeModulesDirectory(extensions, _name, nodeModulesFolder);
            if (!packageResult.ShouldContinueSearching())
            {
                return packageResult;
            }
        }

        if ((extensions & Extensions.Declaration) != 0)
        {
            RootedDirectoryPath nodeModulesAtTypes = nodeModulesFolder.ResolveDirectory("@types");
            if (!Fs.DirectoryExists(nodeModulesAtTypes))
            {
                _tracer?.Write(Diagnostics.Directory_0_does_not_exist_skipping_all_lookups_in_it, nodeModulesAtTypes);
                return Resolved.ContinueSearching();
            }
            return LoadModuleFromSpecificNodeModulesDirectory(Extensions.Declaration, MangleScopedPackageName(_name), nodeModulesAtTypes);
        }

        return Resolved.ContinueSearching();
    }

    private Resolved? LoadModuleFromSpecificNodeModulesDirectory(Extensions ext, string moduleName, RootedDirectoryPath nodeModulesDirectory)
    {
        // Strip any trailing directory separator so that imports like `pkg/` and `pkg`
        // produce identical `candidate` and `packageDirectory` strings. Otherwise the
        // `package.json` info cache (which is keyed by normalized path but stores the
        // caller's `PackageDirectory` verbatim) can hand back, under concurrent
        // inserts, an entry whose `PackageDirectory` doesn't match `candidate`,
        // causing `loadNodeModuleFromDirectoryWorker`'s `ComparePaths(candidate, ...)`
        // check to fail and skip loading the package's `main`/`types` entry.
        // https://github.com/microsoft/TypeScript/tsc/issues/3526
        ResolutionCandidate candidate = ResolutionCandidate.FromDirectoryPath(nodeModulesDirectory, moduleName);
        RootedDirectoryPath candidateDirectory = candidate.AsDirectoryPath();
        (string packageName, string rest) = ModuleUtil.ParsePackageName(moduleName);
        RootedDirectoryPath packageDirectory;
        if (packageName == "")
        {
            packageDirectory = candidateDirectory;
        }
        else
        {
            packageDirectory = nodeModulesDirectory.ResolveDirectory(ResolutionCandidate.PathForDynamicResolution(nodeModulesDirectory, packageName, true));
        }

        if (_resolvePackageDirectoryOnly)
        {
            if (Fs.DirectoryExists(packageDirectory))
            {
                return new Resolved { Path = TsPathUtil.RootedFilePathFromPath(packageDirectory.AsPath()) };
            }
            return Resolved.ContinueSearching();
        }

        InfoCacheEntry? rootPackageInfo = null;
        // First look for a nested package.json, as in `node_modules/foo/bar/package.json`
        InfoCacheEntry? packageInfo = GetPackageJsonInfo(PackageDirectoryOf(candidateDirectory));
        // But only if we're not respecting export maps (if we are, we might redirect around this location)
        if (rest != "" && packageInfo.Exists())
        {
            if ((_features & NodeResolutionFeatures.Exports) != 0)
            {
                rootPackageInfo = GetPackageJsonInfo(PackageDirectoryOf(packageDirectory));
            }
            if (!rootPackageInfo.Exists() || rootPackageInfo!.Contents!.Exports.Type == JSONValueType.NotPresent)
            {
                Resolved? fromFile = LoadModuleFromFile(ext, candidate);
                if (!fromFile.ShouldContinueSearching())
                {
                    return fromFile;
                }

                Resolved? fromDirectory = LoadNodeModuleFromDirectoryWorker(ext, candidateDirectory, packageInfo);
                if (!fromDirectory.ShouldContinueSearching())
                {
                    fromDirectory!.PackageId = GetPackageId(fromDirectory.Path, packageInfo);
                    return fromDirectory;
                }
            }
        }

        Resolved? Loader(Extensions extensions, ResolutionCandidate candidate)
        {
            if (rest != "" || !_esmMode)
            {
                Resolved? fromFile = LoadModuleFromFile(extensions, candidate);
                if (!fromFile.ShouldContinueSearching())
                {
                    fromFile!.PackageId = GetPackageId(fromFile.Path, packageInfo);
                    return fromFile;
                }
            }
            Resolved? fromDirectory = LoadNodeModuleFromDirectoryWorker(extensions, candidate.AsDirectoryPath(), packageInfo);
            if (!fromDirectory.ShouldContinueSearching())
            {
                fromDirectory!.PackageId = GetPackageId(fromDirectory.Path, packageInfo);
                return fromDirectory;
            }
            if (rest == "" && packageInfo.Exists() &&
                (packageInfo!.Contents!.Exports.Type == JSONValueType.NotPresent || packageInfo.Contents.Exports.Type == JSONValueType.Null) &&
                _esmMode)
            {
                // EsmMode disables index lookup in `loadNodeModuleFromDirectoryWorker` generally, however non-relative package resolutions still assume
                // a default `index.js` entrypoint if no `main` or `exports` are present
                ResolutionCandidate indexCandidate = ResolutionCandidate.FromDirectoryPath(candidate.AsDirectoryPath(), "index.js");
                Resolved? indexResult = LoadModuleFromFile(extensions, indexCandidate);
                if (!indexResult.ShouldContinueSearching())
                {
                    indexResult!.PackageId = GetPackageId(indexResult.Path, packageInfo);
                    return indexResult;
                }
            }
            return Resolved.ContinueSearching();
        }

        if (rest != "")
        {
            packageInfo = rootPackageInfo;
            if (packageInfo is null)
            {
                // Previous `packageInfo` may have been from a nested package.json; ensure we have the one from the package root now.
                packageInfo = GetPackageJsonInfo(PackageDirectoryOf(packageDirectory));
            }
        }
        if (packageInfo is not null)
        {
            _resolvedPackageDirectory = true;
            if ((_features & NodeResolutionFeatures.Exports) != 0 &&
                packageInfo.Exists() &&
                !packageInfo.Contents!.Exports.IsFalsy())
            {
                // package exports are higher priority than file/directory/typesVersions lookups and (and, if there's exports present*, blocks them)
                // *Well, weirdly enough a top-level `"exports": null` does NOT block fallback resolution.
                // https://github.com/microsoft/TypeScript/pull/49327
                return LoadModuleFromExports(packageInfo, ext, TsPathUtil.CombinePaths(".", rest));
            }
            if (rest != "" && packageInfo.Exists())
            {
                VersionPaths versionPaths = packageInfo.Contents!.GetVersionPaths(GetTraceFunc());
                if (versionPaths.Exists())
                {
                    _tracer?.Write(Diagnostics.X_package_json_has_a_typesVersions_entry_0_that_matches_compiler_version_1_looking_for_a_pattern_to_match_module_name_2,
                        versionPaths.Version, CoreUtil.Version(), rest);
                    ParsedPatterns pathPatterns = ModuleUtil.TryParsePatterns(versionPaths.GetPaths());
                    Resolved? fromPaths = TryLoadModuleUsingPaths(ext, rest, packageDirectory, versionPaths.GetPaths(), pathPatterns, Loader);
                    if (!fromPaths.ShouldContinueSearching())
                    {
                        return fromPaths;
                    }
                }
            }
        }
        return Loader(ext, candidate);
    }

    internal ResolvedModule CreateResolvedModuleHandlingSymlink(Resolved? resolved)
    {
        bool isExternalLibraryImport = resolved is not null && resolved.Path.ContainsLowercaseDirectorySequence("/node_modules/");
        if (isExternalLibraryImport && resolved!.OriginalPath.IsEmpty && ShouldResolveSymlink(resolved.Path))
        {
            (RootedFilePath originalPath, RootedFilePath resolvedFileName) = GetOriginalAndResolvedFileName(resolved.Path);
            if (!originalPath.IsEmpty)
            {
                resolved.Path = resolvedFileName;
                resolved.OriginalPath = originalPath;
            }
        }
        return CreateResolvedModule(resolved, isExternalLibraryImport);
    }

    /// <summary>shouldResolveSymlink reports whether a module resolved at fileName is loaded under its realpath.</summary>
    private bool ShouldResolveSymlink(RootedFilePath fileName) =>
        _compilerOptions.PreserveSymlinks != Tristate.TSTrue &&
        fileName.ContainsLowercaseDirectorySequence("/node_modules/") &&
        !TsPathUtil.IsExternalModuleNameRelative(_name);

    internal ResolvedModule CreateResolvedModule(Resolved? resolved, bool isExternalLibraryImport)
    {
        var resolvedModule = new ResolvedModule
        {
            ResolutionDiagnostics = DiagnosticsSnapshot(),
        };

        if (resolved is not null)
        {
            if (resolved.IsResolved())
            {
                resolvedModule.ResolvedFileName = resolved.Path;
                resolvedModule.ResolvedPath = Fs.CaseSensitivity().PathKey(resolved.Path.AsPath());
                if (!resolved.OriginalPath.IsEmpty)
                {
                    resolvedModule.OriginalPath = resolved.OriginalPath;
                }
            }
            resolvedModule.IsExternalLibraryImport = isExternalLibraryImport;
            resolvedModule.ResolvedUsingTsExtension = resolved.ResolvedUsingTsExtension;
            resolvedModule.ResolvedUsingExtraExtensions = resolved.ResolvedUsingExtraExtensions;
            resolvedModule.Extension = resolved.Extension;
            resolvedModule.PackageId = resolved.PackageId;
        }
        return resolvedModule;
    }

    private ResolvedTypeReferenceDirective CreateResolvedTypeReferenceDirective(Resolved? resolved, bool primary)
    {
        var resolvedTypeReferenceDirective = new ResolvedTypeReferenceDirective
        {
            ResolutionDiagnostics = DiagnosticsSnapshot(),
        };

        if (resolved.IsResolved())
        {
            if (!TsPathUtil.ExtensionIsTs(resolved!.Extension))
            {
                throw new InvalidOperationException("expected a TypeScript file extension");
            }
            resolvedTypeReferenceDirective.ResolvedFileName = resolved.Path;
            resolvedTypeReferenceDirective.Primary = primary;
            resolvedTypeReferenceDirective.PackageId = resolved.PackageId;
            resolvedTypeReferenceDirective.IsExternalLibraryImport = resolved.Path.ContainsLowercaseDirectorySequence("/node_modules/");

            if (_compilerOptions.PreserveSymlinks != Tristate.TSTrue)
            {
                (RootedFilePath originalPath, RootedFilePath resolvedFileName) = GetOriginalAndResolvedFileName(resolved.Path);
                if (!originalPath.IsEmpty)
                {
                    resolvedTypeReferenceDirective.ResolvedFileName = resolvedFileName;
                    resolvedTypeReferenceDirective.OriginalPath = originalPath;
                }
            }
            resolvedTypeReferenceDirective.ResolvedPath = Fs.CaseSensitivity().PathKey(resolvedTypeReferenceDirective.ResolvedFileName.AsPath());
        }
        return resolvedTypeReferenceDirective;
    }

    internal (RootedFilePath originalPath, RootedFilePath resolvedFileName) GetOriginalAndResolvedFileName(RootedFilePath fileName)
    {
        RootedFilePath resolvedFileName = RealPath(fileName);
        CaseSensitivity caseSensitivity = Fs.CaseSensitivity();
        if (caseSensitivity.CompareFilePaths(fileName, resolvedFileName) == 0)
        {
            // If the fileName and realpath are differing only in casing, prefer fileName
            // so that we can issue correct errors for casing under forceConsistentCasingInFileNames
            return (default, fileName);
        }
        return (fileName, resolvedFileName);
    }

    private Resolved? TryLoadModuleUsingOptionalResolutionSettings()
    {
        Resolved? resolved = TryLoadModuleUsingPathsIfEligible();
        if (!resolved.ShouldContinueSearching())
        {
            return resolved;
        }

        if (!TsPathUtil.IsExternalModuleNameRelative(_name))
        {
            // No more tryLoadModuleUsingBaseUrl.
            return Resolved.ContinueSearching();
        }
        else
        {
            return TryLoadModuleUsingRootDirs();
        }
    }

    private ParsedPatterns GetParsedPatternsForPaths() => _resolver.GetParsedPatternsForPaths(_compilerOptions);

    private Resolved? TryLoadModuleUsingPathsIfEligible()
    {
        if (_compilerOptions.Paths.Size() > 0 && !TsPathUtil.PathIsRelative(_name))
        {
            _tracer?.Write(Diagnostics.X_paths_option_is_specified_looking_for_a_pattern_to_match_module_name_0, _name);
        }
        else
        {
            return Resolved.ContinueSearching();
        }
        RootedDirectoryPath baseDirectory = _compilerOptions.GetPathsBasePath(_resolver.BaseDirectory());
        ParsedPatterns pathPatterns = GetParsedPatternsForPaths();
        return TryLoadModuleUsingPaths(
            _extensions,
            _name,
            baseDirectory,
            _compilerOptions.Paths,
            pathPatterns,
            (extensions, candidate) => NodeLoadModuleByRelativeName(extensions, candidate, considerPackageJson: true));
    }

    private Resolved? TryLoadModuleUsingPaths<TValue>(Extensions extensions, string moduleName, RootedDirectoryPath containingDirectory,
        OrderedMap<string, TValue>? paths, ParsedPatterns pathPatterns, ResolutionKindSpecificLoader loader)
        where TValue : IReadOnlyList<string>?
    {
        Pattern matchedPattern = ModuleUtil.MatchPatternOrExact(pathPatterns, moduleName);
        if (matchedPattern.IsValid())
        {
            string matchedStar = matchedPattern.MatchedText(moduleName);
            _tracer?.Write(Diagnostics.Module_name_0_matched_pattern_1, moduleName, matchedPattern.Text);
            TValue substitutions = paths is null ? default! : paths.GetOrZero(matchedPattern.Text);
            int count = substitutions is null ? 0 : substitutions.Count;
            for (int i = 0; i < count; i++)
            {
                string subst = substitutions![i];
                string path = ModuleUtil.ReplaceFirst(subst, "*", matchedStar);
                ResolutionCandidate candidate = ResolutionCandidate.FromDirectoryPath(containingDirectory, path);
                _tracer?.Write(Diagnostics.Trying_substitution_0_candidate_module_location_Colon_1, subst, path);
                // A path mapping may have an extension
                string extensionFromSubst = TsPathUtil.TryGetExtensionFromPath(subst);
                if (extensionFromSubst != "")
                {
                    (RootedFilePath filePath, bool ok) = TryFile(candidate, extensionFromSubst);
                    if (ok)
                    {
                        return new Resolved
                        {
                            Path = filePath,
                            Extension = extensionFromSubst,
                        };
                    }
                }
                // When the substitution path has an explicit extension, the extension came from the
                // paths config, not the module specifier. Suppress resolvedUsingTsExtension in that case.
                bool saveCandidateEndingIsFromConfig = _candidateEndingIsFromConfig;
                if (extensionFromSubst != "")
                {
                    _candidateEndingIsFromConfig = true;
                }
                Resolved? resolved = loader(extensions, candidate);
                _candidateEndingIsFromConfig = saveCandidateEndingIsFromConfig;
                if (!resolved.ShouldContinueSearching())
                {
                    return resolved;
                }
            }
        }
        return Resolved.ContinueSearching();
    }

    private Resolved? TryLoadModuleUsingRootDirs()
    {
        RootedDirectoryPath[]? rootDirs = _compilerOptions.GetEffectiveRootDirs();
        if (rootDirs is null || rootDirs.Length == 0)
        {
            return Resolved.ContinueSearching();
        }

        _tracer?.Write(Diagnostics.X_rootDirs_option_is_set_using_it_to_resolve_relative_module_name_0, _name);

        ResolutionCandidate candidate = ResolutionCandidate.FromDirectoryPath(_containingDirectory, _name);

        RootedDirectoryPath matchedRootDir = default;
        foreach (RootedDirectoryPath rootDir in rootDirs)
        {
            bool isLongestMatchingPrefix = candidate.HasDirectoryPrefix(rootDir) &&
                (matchedRootDir.IsEmpty || matchedRootDir.AsString().Length < rootDir.AsString().Length);

            _tracer?.Write(Diagnostics.Checking_if_0_is_the_longest_matching_prefix_for_1_2,
                TsPathUtil.EnsureTrailingDirectorySeparator(rootDir.AsString()), candidate, isLongestMatchingPrefix);

            if (isLongestMatchingPrefix)
            {
                matchedRootDir = rootDir;
            }
        }

        if (!matchedRootDir.IsEmpty)
        {
            _tracer?.Write(Diagnostics.Longest_matching_prefix_for_0_is_1, candidate, TsPathUtil.EnsureTrailingDirectorySeparator(matchedRootDir.AsString()));
            RelativePath suffix = candidate.RelativeToDirectory(matchedRootDir);

            // first - try to load from a initial location
            _tracer?.Write(Diagnostics.Loading_0_from_the_root_dir_1_candidate_location_2,
                suffix.AsString(), TsPathUtil.EnsureTrailingDirectorySeparator(matchedRootDir.AsString()), candidate);
            Resolved? Loader(Extensions extensions, ResolutionCandidate candidate) =>
                NodeLoadModuleByRelativeName(extensions, candidate, considerPackageJson: true);
            Resolved? resolvedFileName = Loader(_extensions, candidate);
            if (!resolvedFileName.ShouldContinueSearching())
            {
                return resolvedFileName;
            }

            _tracer?.Write(Diagnostics.Trying_other_entries_in_rootDirs);
            // then try to resolve using remaining entries in rootDirs
            foreach (RootedDirectoryPath rootDir in rootDirs)
            {
                if (rootDir == matchedRootDir)
                {
                    // skip the initially matched entry
                    continue;
                }
                string logicalSuffix = suffix.AsString();
                bool directoryOnly = suffix.IsEmpty || suffix.HasTrailingDirectorySeparator();
                ResolutionCandidate rootCandidate;
                if (TsPathUtil.IsEncodedDynamicFileName(rootDir.AsString()))
                {
                    if (TsPathUtil.IsEncodedDynamicFileName(matchedRootDir.AsString()))
                    {
                        logicalSuffix = TsPathUtil.DecodeDynamicURIPath(logicalSuffix);
                    }
                    rootCandidate = ResolutionCandidate.FromDynamicLogicalPath(rootDir, logicalSuffix);
                }
                else if (TsPathUtil.IsEncodedDynamicFileName(matchedRootDir.AsString()))
                {
                    bool ok;
                    (logicalSuffix, ok) = TsPathUtil.DecodeDynamicURIPathForDisk(logicalSuffix);
                    if (!ok)
                    {
                        continue;
                    }
                    rootCandidate = ResolutionCandidate.FromDiskLogicalPath(rootDir, logicalSuffix, directoryOnly);
                }
                else
                {
                    rootCandidate = ResolutionCandidate.FromRelativePath(rootDir, suffix);
                }
                _tracer?.Write(Diagnostics.Loading_0_from_the_root_dir_1_candidate_location_2, suffix.AsString(), rootDir.AsString(), rootCandidate);
                resolvedFileName = Loader(_extensions, rootCandidate);
                if (!resolvedFileName.ShouldContinueSearching())
                {
                    return resolvedFileName;
                }
            }
            _tracer?.Write(Diagnostics.Module_resolution_using_rootDirs_has_failed);
        }
        return Resolved.ContinueSearching();
    }

    private Resolved? NodeLoadModuleByRelativeName(Extensions extensions, ResolutionCandidate candidate, bool considerPackageJson)
    {
        _tracer?.Write(Diagnostics.Loading_module_as_file_Slash_folder_candidate_module_location_0_target_file_types_Colon_1, candidate, extensions.String());
        if (!candidate.HasTrailingDirectorySeparator())
        {
            RootedDirectoryPath parentOfCandidate = candidate.Directory();
            if (!Fs.DirectoryExists(parentOfCandidate))
            {
                _tracer?.Write(Diagnostics.Directory_0_does_not_exist_skipping_all_lookups_in_it, parentOfCandidate);
                return Resolved.ContinueSearching();
            }
            Resolved? resolvedFromFile = LoadModuleFromFile(extensions, candidate);
            if (resolvedFromFile is not null)
            {
                if (considerPackageJson)
                {
                    RootedDirectoryPath packageDirectory = ModuleUtil.NodeModulePackageRootForFile(resolvedFromFile.Path);
                    if (!packageDirectory.IsEmpty)
                    {
                        resolvedFromFile.PackageId = GetPackageId(resolvedFromFile.Path, GetPackageJsonInfo(PackageDirectoryOf(packageDirectory)));
                    }
                }
                return resolvedFromFile;
            }
        }
        if (!Fs.DirectoryExists(candidate.AsDirectoryPath()))
        {
            _tracer?.Write(Diagnostics.Directory_0_does_not_exist_skipping_all_lookups_in_it, candidate);
            return Resolved.ContinueSearching();
        }
        // esm mode relative imports shouldn't do any directory lookups (either inside `package.json`
        // files or implicit `index.js`es). This is a notable departure from cjs norms, where `./foo/pkg`
        // could have been redirected by `./foo/pkg/package.json` to an arbitrary location!
        if (!_esmMode)
        {
            return LoadNodeModuleFromDirectory(extensions, candidate, considerPackageJson);
        }
        return Resolved.ContinueSearching();
    }

    private Resolved? LoadModuleFromFile(Extensions extensions, ResolutionCandidate candidate)
    {
        // ./foo.js -> ./foo.ts
        Resolved? resolvedByReplacingExtension = LoadModuleFromFileNoImplicitExtensions(extensions, candidate);
        if (resolvedByReplacingExtension is not null)
        {
            return resolvedByReplacingExtension;
        }

        // ./foo -> ./foo.ts
        if (!_esmMode)
        {
            return TryAddingExtensions(TsPathUtil.RootedFilePathFromPath(candidate.Path).AsStem(), candidate.Directory(), extensions, "");
        }

        return Resolved.ContinueSearching();
    }

    internal Resolved? LoadModuleFromFileNoImplicitExtensions(Extensions extensions, ResolutionCandidate candidate)
    {
        string @base = candidate.Path.BaseName();
        if (!@base.Contains('.'))
        {
            return Resolved.ContinueSearching(); // extensionless import, no lookups performed, since we don't support extensionless files
        }
        string[]? allContentMapperExtensions = _resolver.Data.AllContentMapperExtensions;
        if ((_extensions & Extensions.TypeScript) != 0 && allContentMapperExtensions is { Length: > 0 })
        {
            (FileNameStem mappedExtensionless, string mappedExtension) = candidate.SplitExtension(allContentMapperExtensions);
            if (!_contentMapperExtensions.AsSpan().Contains(mappedExtension) && allContentMapperExtensions.AsSpan().Contains(mappedExtension))
            {
                // Only a referenced project registers this extension, so only its exact mapped sources resolve.
                // Other files resolve as if the extension were not registered.
                Resolved? resolved = TryMappedProjectReferenceSource(mappedExtensionless, mappedExtension);
                if (!resolved.ShouldContinueSearching())
                {
                    return resolved;
                }
            }
        }
        (FileNameStem extensionless, string extension) = candidate.SplitExtension(_contentMapperExtensions);
        _tracer?.Write(Diagnostics.File_name_0_has_a_1_extension_stripping_it, candidate, extension);
        return TryAddingExtensions(extensionless, candidate.Directory(), extensions, extension);
    }

    private Resolved? TryAddingExtensions(FileNameStem extensionless, RootedDirectoryPath directory, Extensions extensions, string originalExtension)
    {
        if (!directory.IsEmpty && !Fs.DirectoryExists(directory))
        {
            return Resolved.ContinueSearching();
        }

        Resolved? resolved;
        switch (originalExtension)
        {
            case TsPathUtil.ExtensionMjs:
            case TsPathUtil.ExtensionMts:
            case TsPathUtil.ExtensionDmts:
                if ((extensions & Extensions.TypeScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionMts, extensionless, originalExtension == TsPathUtil.ExtensionMts || originalExtension == TsPathUtil.ExtensionDmts);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.Declaration) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionDmts, extensionless, originalExtension == TsPathUtil.ExtensionMts || originalExtension == TsPathUtil.ExtensionDmts);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.JavaScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionMjs, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                return Resolved.ContinueSearching();
            case TsPathUtil.ExtensionCjs:
            case TsPathUtil.ExtensionCts:
            case TsPathUtil.ExtensionDcts:
                if ((extensions & Extensions.TypeScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionCts, extensionless, originalExtension == TsPathUtil.ExtensionCts || originalExtension == TsPathUtil.ExtensionDcts);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.Declaration) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionDcts, extensionless, originalExtension == TsPathUtil.ExtensionCts || originalExtension == TsPathUtil.ExtensionDcts);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.JavaScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionCjs, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                return Resolved.ContinueSearching();
            case TsPathUtil.ExtensionJson:
                if ((extensions & Extensions.Declaration) != 0)
                {
                    resolved = TryExtension(".d.json.ts", extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.Json) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionJson, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                return Resolved.ContinueSearching();
            case TsPathUtil.ExtensionTsx:
            case TsPathUtil.ExtensionJsx:
                // basically idendical to the ts/js case below, but prefers matching tsx and jsx files exactly before falling back to the ts or js file path
                // (historically, we disallow having both a a.ts and a.tsx file in the same compilation, since their outputs clash)
                // TODO: We should probably error if `"./a.tsx"` resolved to `"./a.ts"`, right?
                if ((extensions & Extensions.TypeScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionTsx, extensionless, originalExtension == TsPathUtil.ExtensionTsx);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                    resolved = TryExtension(TsPathUtil.ExtensionTs, extensionless, originalExtension == TsPathUtil.ExtensionTsx);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.Declaration) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionDts, extensionless, originalExtension == TsPathUtil.ExtensionTsx);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.JavaScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionJsx, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                    resolved = TryExtension(TsPathUtil.ExtensionJs, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                return Resolved.ContinueSearching();
            case TsPathUtil.ExtensionTs:
            case TsPathUtil.ExtensionDts:
            case TsPathUtil.ExtensionJs:
            case "":
                if ((extensions & Extensions.TypeScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionTs, extensionless, originalExtension == TsPathUtil.ExtensionTs || originalExtension == TsPathUtil.ExtensionDts);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                    resolved = TryExtension(TsPathUtil.ExtensionTsx, extensionless, originalExtension == TsPathUtil.ExtensionTs || originalExtension == TsPathUtil.ExtensionDts);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.Declaration) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionDts, extensionless, originalExtension == TsPathUtil.ExtensionTs || originalExtension == TsPathUtil.ExtensionDts);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if ((extensions & Extensions.JavaScript) != 0)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionJs, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                    resolved = TryExtension(TsPathUtil.ExtensionJsx, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                if (_isConfigLookup)
                {
                    resolved = TryExtension(TsPathUtil.ExtensionJson, extensionless, false);
                    if (!resolved.ShouldContinueSearching()) return resolved;
                }
                return Resolved.ContinueSearching();
            default:
            {
                bool isExtraExtension = (_extensions & Extensions.TypeScript) != 0 && _contentMapperExtensions.AsSpan().Contains(originalExtension);
                if (isExtraExtension)
                {
                    // A fully specified import of an extraExtension resolves directly to the file.
                    resolved = TryExtension(originalExtension, extensionless, false);
                    if (!resolved.ShouldContinueSearching())
                    {
                        resolved!.ResolvedUsingExtraExtensions = true;
                        return resolved;
                    }
                }
                RootedFilePath fileName = extensionless.AppendSuffix(originalExtension);
                if ((extensions & Extensions.Declaration) != 0 && !fileName.IsDeclarationFile())
                {
                    // Overlapping registrations can emit declaration names using different extensions.
                    for (string extension = originalExtension; extension != "";
                        extension = TsPathUtil.GetLongestExtensionFromPath(extension[1..], _contentMapperExtensions, CaseSensitivity.CaseSensitive))
                    {
                        resolved = TryExtension(".d" + extension + ".ts", fileName.RemoveExtension(extension), false);
                        if (!resolved.ShouldContinueSearching()) return resolved;
                    }
                }
                return Resolved.ContinueSearching();
            }
        }
    }

    private Resolved? TryExtension(string extension, FileNameStem extensionless, bool resolvedUsingTsExtension)
    {
        ResolutionCandidate fileName = ResolutionCandidate.FromFileName(extensionless.AppendSuffix(extension));
        (RootedFilePath path, bool ok) = TryFile(fileName, extension);
        if (ok)
        {
            return new Resolved
            {
                Path = path,
                Extension = extension,
                ResolvedUsingTsExtension = !_candidateEndingIsFromConfig && resolvedUsingTsExtension,
            };
        }
        return Resolved.ContinueSearching();
    }

    private (RootedFilePath path, bool ok) TryFile(ResolutionCandidate fileName, string extension)
    {
        if (fileName.DirectoryOnly)
        {
            return (default, false);
        }
        bool isExtraExtension = _resolver.Data.AllContentMapperExtensions.AsSpan().Contains(extension);
        if (!isExtraExtension)
        {
            extension = TsPathUtil.RootedFilePathFromPath(fileName.Path).Extension();
        }
        string[]? moduleSuffixes = _compilerOptions.ModuleSuffixes;
        if (moduleSuffixes is null || moduleSuffixes.Length == 0)
        {
            RootedFilePath candidate = TsPathUtil.RootedFilePathFromPath(fileName.Path);
            if (TryFileLookup(candidate))
            {
                return (candidate, true);
            }
            return (default, false);
        }

        FileNameStem fileNameNoExtension = fileName.RemoveExtension(extension);
        foreach (string suffix in moduleSuffixes)
        {
            RootedFilePath path = fileNameNoExtension.AppendSuffix(suffix + extension);
            if (TryFileLookup(path))
            {
                return (path, true);
            }
        }
        return (default, false);
    }

    private bool TryFileLookup(RootedFilePath fileName)
    {
        if (Fs.FileExists(fileName))
        {
            RootedFilePath unclaimed = UnclaimedContentMapperFile(fileName);
            if (!unclaimed.IsEmpty)
            {
                if (_contentMapperFileMatcher is not null && _contentMapperFileMatcher.HasRegisteredExtension(unclaimed))
                {
                    _tracer?.Write(Diagnostics.File_0_has_a_registered_content_mapper_extension_but_does_not_match_any_content_mapper_s_include, unclaimed);
                    if (_unclaimedCandidate.IsEmpty)
                    {
                        _unclaimedCandidate = unclaimed;
                    }
                }
                return false;
            }
            _tracer?.Write(Diagnostics.File_0_exists_use_it_as_a_name_resolution_result, fileName);
            return true;
        }
        else
        {
            _tracer?.Write(Diagnostics.File_0_does_not_exist, fileName);
        }
        return false;
    }

    /// <summary>
    /// tryMappedProjectReferenceSource is like tryExtension, but only accepts referenced projects' mapped
    /// sources, so files claimed by the root project are left to the root project's extension split.
    /// </summary>
    private Resolved? TryMappedProjectReferenceSource(FileNameStem extensionless, string extension)
    {
        string[]? suffixes = _compilerOptions.ModuleSuffixes;
        if (suffixes is null || suffixes.Length == 0)
        {
            suffixes = [""];
        }
        foreach (string suffix in suffixes)
        {
            RootedFilePath path = extensionless.AppendSuffix(suffix + extension);
            if (!Fs.FileExists(path))
            {
                _tracer?.Write(Diagnostics.File_0_does_not_exist, path);
                continue;
            }
            if (!IsMappedProjectReferenceSource(LoadedPath(path)))
            {
                continue;
            }
            _tracer?.Write(Diagnostics.File_0_exists_use_it_as_a_name_resolution_result, path);
            return new Resolved { Path = path, Extension = extension, ResolvedUsingExtraExtensions = true };
        }
        return Resolved.ContinueSearching();
    }

    /// <summary>
    /// unclaimedContentMapperFile returns the path the existing file would be loaded under if it has a
    /// content mapper extension but neither the importing project's mappers nor a referenced project's
    /// mapped sources claim it.
    /// </summary>
    private RootedFilePath UnclaimedContentMapperFile(RootedFilePath fileName)
    {
        FileMatcher? matcher = _contentMapperFileMatcher;
        if (fileName.LongestExtension(_resolver.Data.AllContentMapperExtensions, CaseSensitivity.CaseSensitive) == "")
        {
            return default;
        }
        fileName = LoadedPath(fileName);
        if ((matcher is null && fileName.LongestExtension(_contentMapperExtensions, CaseSensitivity.CaseSensitive) != "") ||
            matcher?.GetMapperForFileName(fileName) is not null ||
            IsMappedProjectReferenceSource(fileName))
        {
            return default;
        }
        return fileName;
    }

    /// <summary>
    /// loadedPath returns the path a file is loaded under, which is the realpath when resolution
    /// resolves symlinks. Includes and referenced sources match this path.
    /// </summary>
    private RootedFilePath LoadedPath(RootedFilePath fileName)
    {
        if (ShouldResolveSymlink(fileName))
        {
            return RealPath(fileName);
        }
        return fileName;
    }

    private bool IsMappedProjectReferenceSource(RootedFilePath loadedPath) =>
        _resolver.Data.ContentMappers.ProjectReferenceSources.Has(Fs.CaseSensitivity().PathKey(loadedPath.AsPath()));

    private Resolved? LoadNodeModuleFromDirectory(Extensions extensions, ResolutionCandidate candidate, bool considerPackageJson)
    {
        RootedDirectoryPath candidateDirectory = candidate.AsDirectoryPath();
        InfoCacheEntry? packageInfo = null;
        if (considerPackageJson)
        {
            packageInfo = GetPackageJsonInfo(PackageDirectoryOf(candidateDirectory));
        }

        return LoadNodeModuleFromDirectoryWorker(extensions, candidateDirectory, packageInfo);
    }

    internal Resolved? LoadNodeModuleFromDirectoryWorker(Extensions ext, RootedDirectoryPath candidate, InfoCacheEntry? packageInfo)
    {
        ResolutionCandidate packageFile = default;
        VersionPaths versionPaths = default;
        if (packageInfo.Exists())
        {
            versionPaths = packageInfo!.Contents!.GetVersionPaths(GetTraceFunc());
            CaseSensitivity caseSensitivity = Fs.CaseSensitivity();
            if (caseSensitivity.ComparePaths(candidate.AsPath(), packageInfo.PackageDirectory.AsDirectoryPath().AsPath()) == 0)
            {
                (ResolutionCandidate file, bool ok) = GetPackageFile(ext, packageInfo);
                if (ok)
                {
                    packageFile = file;
                }
            }
        }

        Resolved? Loader(Extensions extensions, ResolutionCandidate candidate)
        {
            Resolved? fromFile = LoadFileNameFromPackageJSONField(extensions, candidate, packageFile.AsString());
            if (!fromFile.ShouldContinueSearching())
            {
                return fromFile;
            }

            // Even if `extensions == extensionsDeclaration`, we can still look up a .ts file as a result of package.json "types"
            // !!! should we not set this before the filename lookup above?
            Extensions expandedExtensions = extensions;
            if (extensions == Extensions.Declaration)
            {
                expandedExtensions = Extensions.TypeScript | Extensions.Declaration;
            }

            // Disable `esmMode` for the resolution of the package path for CJS-mode packages (so the `main` field can omit extensions)
            bool saveESMMode = _esmMode;
            bool saveCandidateEndingIsFromConfig = _candidateEndingIsFromConfig;
            _candidateEndingIsFromConfig = true;
            if (packageInfo.Exists() && packageInfo!.Contents!.Type.Value != "module")
            {
                _esmMode = false;
            }
            Resolved? result = NodeLoadModuleByRelativeName(expandedExtensions, candidate, considerPackageJson: false);
            _esmMode = saveESMMode;
            _candidateEndingIsFromConfig = saveCandidateEndingIsFromConfig;
            return result;
        }

        ResolutionCandidate indexPath;
        if (_isConfigLookup)
        {
            indexPath = ResolutionCandidate.FromFileName(candidate.ResolveFile("tsconfig"));
        }
        else
        {
            indexPath = ResolutionCandidate.FromFileName(candidate.ResolveFile("index"));
        }

        if (versionPaths.Exists() && (packageFile.Path.IsEmpty || CaseSensitivity.CaseInsensitive.ContainsPath(candidate, packageFile.Path)))
        {
            RootedPath modulePath = indexPath.Path;
            if (!packageFile.Path.IsEmpty)
            {
                modulePath = packageFile.Path;
            }
            (RelativePath relativeModulePath, bool ok) = CaseSensitivity.CaseInsensitive.RelativePathFromDirectory(candidate, TsPathUtil.RootedFilePathFromPath(modulePath));
            if (!ok)
            {
                throw new InvalidOperationException("package module path must have the same root as its candidate directory");
            }
            string moduleName = relativeModulePath.AsString();
            if (TsPathUtil.IsEncodedDynamicFileName(candidate.AsString()))
            {
                moduleName = TsPathUtil.DecodeDynamicURIPath(moduleName);
            }
            _tracer?.Write(Diagnostics.X_package_json_has_a_typesVersions_entry_0_that_matches_compiler_version_1_looking_for_a_pattern_to_match_module_name_2,
                versionPaths.Version, CoreUtil.Version(), moduleName);
            ParsedPatterns pathPatterns = ModuleUtil.TryParsePatterns(versionPaths.GetPaths());
            Resolved? result = TryLoadModuleUsingPaths(ext, moduleName, candidate, versionPaths.GetPaths(), pathPatterns, Loader);
            if (!result.ShouldContinueSearching())
            {
                if (!string.IsNullOrEmpty(result!.PackageId.Name))
                {
                    // !!! are these asserts really necessary?
                    throw new InvalidOperationException("expected packageId to be empty");
                }
                return result;
            }
        }

        if (!packageFile.Path.IsEmpty)
        {
            Resolved? packageFileResult = Loader(ext, packageFile);
            if (!packageFileResult.ShouldContinueSearching())
            {
                if (!string.IsNullOrEmpty(packageFileResult!.PackageId.Name))
                {
                    // !!! are these asserts really necessary?
                    throw new InvalidOperationException("expected packageId to be empty");
                }
                return packageFileResult;
            }
        }

        // ESM mode resolutions don't do package 'index' lookups
        if (!_esmMode)
        {
            if (!Fs.DirectoryExists(candidate))
            {
                return Resolved.ContinueSearching();
            }
            return LoadModuleFromFile(ext, indexPath);
        }
        return Resolved.ContinueSearching();
    }

    /// <summary>
    /// This function is only ever called with paths written in package.json files - never
    /// module specifiers written in source files - and so it always allows the
    /// candidate to end with a TS extension (but will also try substituting a JS extension for a TS extension).
    /// </summary>
    internal Resolved? LoadFileNameFromPackageJSONField(Extensions extensions, ResolutionCandidate candidate, string packageJSONValue)
    {
        if (candidate.DirectoryOnly)
        {
            return Resolved.ContinueSearching();
        }
        RootedFilePath fileName = TsPathUtil.RootedFilePathFromPath(candidate.Path);
        if (((extensions & Extensions.TypeScript) != 0 && fileName.HasImplementationTSFileExtension()) ||
            ((extensions & Extensions.Declaration) != 0 && fileName.IsDeclarationFile()))
        {
            (RootedFilePath path, bool ok) = TryFile(candidate, fileName.Extension());
            if (ok)
            {
                string extension = path.TryExtractTSExtension();
                // resolvedUsingTsExtension should be true when the pattern ends with * and the
                // candidate file ends in a TS extension. This means the * matched a TS extension
                // from the module specifier. For example:
                // - import "pkg/foo.ts" with pattern "./*" -> true
                // - import "pkg/foo.ts.omg" with pattern "./*.omg" -> true (star matched .ts)
                // - import "pkg/foo" with pattern "./*.ts" -> false (extension in pattern, not specifier)
                bool resolvedUsingTsExtension = packageJSONValue.EndsWith('*') && extension != "";
                return new Resolved
                {
                    Path = path,
                    Extension = extension,
                    ResolvedUsingTsExtension = resolvedUsingTsExtension,
                };
            }
            return Resolved.ContinueSearching();
        }

        if (_isConfigLookup && (extensions & Extensions.Json) != 0 && fileName.ExtensionIs(TsPathUtil.ExtensionJson))
        {
            (RootedFilePath path, bool ok) = TryFile(candidate, TsPathUtil.ExtensionJson);
            if (ok)
            {
                return new Resolved
                {
                    Path = path,
                    Extension = TsPathUtil.ExtensionJson,
                };
            }
        }

        return LoadModuleFromFileNoImplicitExtensions(extensions, candidate);
    }

    private (ResolutionCandidate candidate, bool ok) GetPackageFile(Extensions extensions, InfoCacheEntry? packageInfo)
    {
        if (!packageInfo.Exists())
        {
            return (default, false);
        }
        PackageJson contents = packageInfo!.Contents!;
        if (_isConfigLookup)
        {
            return GetPackageJSONPathField("tsconfig", contents.TSConfig, packageInfo.PackageDirectory.AsDirectoryPath());
        }
        if ((extensions & Extensions.Declaration) != 0)
        {
            (ResolutionCandidate packageFile, bool ok) = GetPackageJSONPathField("typings", contents.Typings, packageInfo.PackageDirectory.AsDirectoryPath());
            if (ok)
            {
                return (packageFile, ok);
            }
            (packageFile, ok) = GetPackageJSONPathField("types", contents.Types, packageInfo.PackageDirectory.AsDirectoryPath());
            if (ok)
            {
                return (packageFile, ok);
            }
        }
        if ((extensions & (Extensions.ImplementationFiles | Extensions.Declaration)) != 0)
        {
            return GetPackageJSONPathField("main", contents.Main, packageInfo.PackageDirectory.AsDirectoryPath());
        }
        return (default, false);
    }

    private InfoCacheEntry? GetPackageJsonInfo(PackageDirectory packageDirectory)
    {
        InfoCache packageJsonInfoCache = _resolver.Data.PackageJsonInfoCache;
        InfoCacheEntry? existing = packageJsonInfoCache.Get(packageDirectory);
        if (existing is not null)
        {
            if (existing.Contents is not null)
            {
                _tracer?.Write(Diagnostics.File_0_exists_according_to_earlier_cached_lookups, packageDirectory.ResolveFile("package.json"));
                return existing.WithPackageDirectory(packageDirectory);
            }
            else
            {
                if (existing.DirectoryExists && _tracer is not null)
                {
                    _tracer.Write(Diagnostics.File_0_does_not_exist_according_to_earlier_cached_lookups, packageDirectory.ResolveFile("package.json"));
                }
                return null;
            }
        }

        RootedFilePath packageJsonFileName = packageDirectory.ResolveFile("package.json");
        bool directoryExists = Fs.DirectoryExists(packageDirectory.AsDirectoryPath());
        if (directoryExists && Fs.FileExists(packageJsonFileName))
        {
            // Ignore error
            (string contents, _) = Fs.ReadFile(packageJsonFileName);
            (Fields packageJsonContent, Exception? err) = PackageJsonUtil.Parse(contents);
            _tracer?.Write(Diagnostics.Found_package_json_at_0, packageJsonFileName);
            var result = new InfoCacheEntry
            {
                PackageDirectory = packageDirectory,
                DirectoryExists = true,
                Contents = new PackageJson
                {
                    Fields = packageJsonContent,
                    Parseable = err is null,
                },
            };
            result = packageJsonInfoCache.Set(packageDirectory, result);
            return result.WithPackageDirectory(packageDirectory);
        }
        else
        {
            if (directoryExists && _tracer is not null)
            {
                _tracer.Write(Diagnostics.File_0_does_not_exist, packageJsonFileName);
            }
            _ = packageJsonInfoCache.Set(packageDirectory, new InfoCacheEntry
            {
                PackageDirectory = packageDirectory,
                DirectoryExists = directoryExists,
            });
        }
        return null;
    }

    /// <summary>Go: <c>(*resolutionState).packageDirectory</c>.</summary>
    private PackageDirectory PackageDirectoryOf(RootedDirectoryPath directory) => _resolver.Data.PackageJsonInfoCache.PackageDirectory(directory);

    private PackageId GetPackageId(RootedFilePath resolvedFileName, InfoCacheEntry? packageInfo)
    {
        if (packageInfo.Exists())
        {
            PackageJson packageJsonContent = packageInfo!.Contents!;
            (string name, bool ok) = packageJsonContent.Name.GetValue();
            if (ok)
            {
                (string version, bool versionOk) = packageJsonContent.Version.GetValue();
                if (versionOk)
                {
                    string subModuleName = "";
                    (RelativePath relative, bool relativeOk) = resolvedFileName.RelativeTo(packageInfo.PackageDirectory.AsDirectoryPath());
                    if (relativeOk)
                    {
                        subModuleName = relative.AsString();
                    }
                    return new PackageId
                    {
                        Name = name,
                        Version = version,
                        SubModuleName = subModuleName,
                        PeerDependencies = ReadPackageJsonPeerDependencies(packageInfo),
                    };
                }
            }
        }
        return default;
    }

    private string ReadPackageJsonPeerDependencies(InfoCacheEntry packageJsonInfo)
    {
        Expected<Dictionary<string, string>> peerDependencies = packageJsonInfo.Contents!.PeerDependencies;
        bool ok = ValidatePackageJSONField("peerDependencies", in peerDependencies);
        if (!ok || peerDependencies.Value is null || peerDependencies.Value.Count == 0)
        {
            return "";
        }
        _tracer?.Write(Diagnostics.X_package_json_has_a_peerDependencies_field);
        RootedFilePath packageDirectory = RealPath(TsPathUtil.RootedFilePathFromPath(packageJsonInfo.PackageDirectory.AsDirectoryPath().AsPath()));
        (_, RootedDirectoryPath nodeModules, bool found) = packageDirectory.SplitAtLastComponent("node_modules");
        if (!found)
        {
            return "";
        }
        string[] names = new string[peerDependencies.Value.Count];
        peerDependencies.Value.Keys.CopyTo(names, 0);
        GoSort.SortStrings(names);
        var builder = new StringBuilder();
        foreach (string name in names)
        {
            InfoCacheEntry? peerPackageJson = GetPackageJsonInfo(PackageDirectoryOf(nodeModules.ResolveDirectory(ResolutionCandidate.PathForDynamicResolution(nodeModules, name, true))));
            if (peerPackageJson.Exists())
            {
                string version = peerPackageJson!.Contents!.Version.Value ?? "";
                builder.Append('+');
                builder.Append(name);
                builder.Append('@');
                builder.Append(version);
                _tracer?.Write(Diagnostics.Found_peerDependency_0_with_1_version, name, version);
            }
            else
            {
                _tracer?.Write(Diagnostics.Failed_to_find_peerDependency_0, name);
            }
        }
        return builder.ToString();
    }

    private RootedFilePath RealPath(RootedFilePath path)
    {
        RootedPath rp = Fs.Realpath(path.AsPath());
        _tracer?.Write(Diagnostics.Resolving_real_path_for_0_result_1, path, rp);
        return TsPathUtil.RootedFilePathFromPath(rp);
    }

    private bool ValidatePackageJSONField<TField>(string fieldName, in TField field) where TField : ITypeValidatedField
    {
        if (field.IsPresent())
        {
            if (field.IsValid())
            {
                return true;
            }
            _tracer?.Write(Diagnostics.Expected_type_of_0_field_in_package_json_to_be_1_got_2, fieldName, field.ExpectedJSONType(), field.ActualJSONType());
        }
        _tracer?.Write(Diagnostics.X_package_json_does_not_have_a_0_field, fieldName);
        return false;
    }

    private (ResolutionCandidate candidate, bool ok) GetPackageJSONPathField(string fieldName, in Expected<string> field, RootedDirectoryPath directory)
    {
        if (!ValidatePackageJSONField(fieldName, in field))
        {
            return (default, false);
        }
        string value = field.Value ?? "";
        if (value == "")
        {
            _tracer?.Write(Diagnostics.X_package_json_had_a_falsy_0_field, fieldName);
            return (default, false);
        }
        ResolutionCandidate path = ResolutionCandidate.FromDirectoryPath(directory, value);
        _tracer?.Write(Diagnostics.X_package_json_has_0_field_1_that_references_2, fieldName, value, path);
        return (path, true);
    }

    private bool ConditionMatches(string condition)
    {
        if (condition == "default" || _conditions.AsSpan().Contains(condition))
        {
            return true;
        }
        if (!_conditions.AsSpan().Contains("types"))
        {
            return false; // only apply versioned types conditions if the types condition is applied
        }
        return ModuleUtil.IsApplicableVersionedTypesKey(condition);
    }

    private TraceFunc? GetTraceFunc()
    {
        if (_tracer is not null)
        {
            return _tracer.Write;
        }
        return null;
    }

    // ---- entrypoints (resolver.go: loadEntrypointsFromExportMap, getMatchedStarForPatternEntrypoint) ----

    internal List<ResolvedEntrypoint>? LoadEntrypointsFromExportMap(InfoCacheEntry packageJson, string packageName, ExportsOrImports exports)
    {
        List<ResolvedEntrypoint>? entrypoints = null;

        void LoadEntrypointsFromTargetExports(string subpath, Set<string>? includeConditions, Set<string>? excludeConditions, ExportsOrImports exports)
        {
            if (exports.Type == JSONValueType.String && exports.AsString().StartsWith("./", StringComparison.Ordinal))
            {
                string exportsString = exports.AsString();
                if (exportsString.Contains('*'))
                {
                    if (exportsString.IndexOf('*') != exportsString.LastIndexOf('*'))
                    {
                        return;
                    }
                    bool dynamicPackage = TsPathUtil.IsEncodedDynamicFileName(packageJson.PackageDirectory.ToString());
                    string[] includePatterns = [TsPathUtil.ChangeFullExtension(ModuleUtil.ReplaceFirst(exportsString, "*", "**/*"), ".*")];
                    if (dynamicPackage)
                    {
                        includePatterns = ["**/*"];
                    }
                    string patternPath = exportsString.StartsWith("./", StringComparison.Ordinal) ? exportsString[2..] : exportsString;
                    int star = patternPath.IndexOf('*');
                    string leadingSlice = star >= 0 ? patternPath[..star] : patternPath;
                    string trailingSlice = star >= 0 ? patternPath[(star + 1)..] : "";
                    RootedFilePath[] files = Vfs.VfsMatch.VfsMatchUtil.ReadDirectory<string>(
                        Fs,
                        packageJson.PackageDirectory.AsDirectoryPath(),
                        _extensions.Array(),
                        [],
                        includePatterns,
                        Vfs.VfsMatch.VfsMatchUtil.UnlimitedDepth);
                    foreach (RootedFilePath file in files)
                    {
                        (RelativePath relativeFile, bool ok) = Fs.CaseSensitivity().RelativeFilePathFromDirectory(
                            packageJson.PackageDirectory.AsDirectoryPath(),
                            file);
                        if (!ok)
                        {
                            continue;
                        }
                        string logicalFile = relativeFile.AsString();
                        if (dynamicPackage)
                        {
                            logicalFile = TsPathUtil.DecodeDynamicURIPath(logicalFile);
                        }
                        (string matchedStar, bool matched) = GetMatchedStarForPatternEntrypoint(logicalFile, leadingSlice, trailingSlice, dynamicPackage);
                        if (!matched)
                        {
                            continue;
                        }
                        if (dynamicPackage)
                        {
                            matchedStar = TsPathUtil.EncodeDynamicLogicalModuleSpecifier(matchedStar);
                        }
                        string resolvedSubpath = ModuleUtil.ReplaceFirst(subpath, "*", matchedStar);
                        if (resolvedSubpath.StartsWith("./", StringComparison.Ordinal))
                        {
                            resolvedSubpath = resolvedSubpath[2..];
                        }
                        if (resolvedSubpath == "")
                        {
                            continue;
                        }
                        ModuleSpecifier moduleSpecifier = TsPathUtil.ToModuleSpecifier(packageName + "/" + resolvedSubpath);
                        (entrypoints ??= []).Add(_resolver.CreateResolvedEntrypointHandlingSymlink(
                            file,
                            moduleSpecifier,
                            includeConditions,
                            excludeConditions,
                            exportsString.EndsWith('*') ? Ending.ExtensionChangeable : Ending.Fixed));
                    }
                }
                else
                {
                    ReadOnlySpan<string> partsAfterFirst = TsPathUtil.GetPathComponents(exportsString).AsSpan(2);
                    if (ContainsInvalidSegment(partsAfterFirst))
                    {
                        return;
                    }
                    ResolutionCandidate resolvedTarget = ResolutionCandidate.FromDirectoryPath(packageJson.PackageDirectory.AsDirectoryPath(), exportsString);
                    Resolved? result = LoadFileNameFromPackageJSONField(_extensions, resolvedTarget, exportsString);
                    if (result.IsResolved())
                    {
                        (entrypoints ??= []).Add(_resolver.CreateResolvedEntrypointHandlingSymlink(
                            result!.Path,
                            TsPathUtil.ToModuleSpecifier(TsPathUtil.ResolvePath(packageName, subpath)),
                            includeConditions,
                            excludeConditions,
                            exportsString.EndsWith('*') ? Ending.ExtensionChangeable : Ending.Fixed));
                    }
                }
            }
            else if (exports.Type == JSONValueType.Array)
            {
                foreach (ExportsOrImports element in exports.AsArray())
                {
                    LoadEntrypointsFromTargetExports(subpath, includeConditions, excludeConditions, element);
                }
            }
            else if (exports.Type == JSONValueType.Object)
            {
                List<string>? prevConditions = null;
                foreach (KeyValuePair<string, ExportsOrImports> entry in exports.AsObject().Entries())
                {
                    string condition = entry.Key;
                    ExportsOrImports export = entry.Value;
                    if (excludeConditions is not null && excludeConditions.Has(condition))
                    {
                        continue;
                    }

                    bool conditionAlwaysMatches = condition == "default" || condition == "types" || ModuleUtil.IsApplicableVersionedTypesKey(condition);
                    Set<string>? newIncludeConditions = includeConditions;
                    if (!conditionAlwaysMatches)
                    {
                        newIncludeConditions = includeConditions.Clone();
                        excludeConditions = excludeConditions.Clone();
                        newIncludeConditions ??= new Set<string>();
                        newIncludeConditions.Add(condition);
                        if (prevConditions is not null)
                        {
                            foreach (string prevCondition in prevConditions)
                            {
                                excludeConditions ??= new Set<string>();
                                excludeConditions.Add(prevCondition);
                            }
                        }
                    }

                    (prevConditions ??= []).Add(condition);
                    LoadEntrypointsFromTargetExports(subpath, newIncludeConditions, excludeConditions, export);
                    if (conditionAlwaysMatches)
                    {
                        break;
                    }
                }
            }
        }

        switch (exports.Type)
        {
            case JSONValueType.Array:
                foreach (ExportsOrImports element in exports.AsArray())
                {
                    LoadEntrypointsFromTargetExports(".", null, null, element);
                }
                break;
            case JSONValueType.Object:
                if (exports.IsSubpaths())
                {
                    foreach (KeyValuePair<string, ExportsOrImports> entry in exports.AsObject().Entries())
                    {
                        LoadEntrypointsFromTargetExports(entry.Key, null, null, entry.Value);
                    }
                }
                else
                {
                    LoadEntrypointsFromTargetExports(".", null, null, exports);
                }
                break;
            default:
                LoadEntrypointsFromTargetExports(".", null, null, exports);
                break;
        }

        return entrypoints;
    }

    private (string matchedStar, bool ok) GetMatchedStarForPatternEntrypoint(string file, string leadingSlice, string trailingSlice, bool forceCaseSensitive)
    {
        CaseSensitivity caseSensitivity = Fs.CaseSensitivity();
        bool isCaseSensitive = forceCaseSensitive || caseSensitivity.IsCaseSensitive();
        if (StringUtil.HasPrefixAndSuffixWithoutOverlap(file, leadingSlice, trailingSlice, isCaseSensitive))
        {
            return (file[leadingSlice.Length..(file.Length - trailingSlice.Length)], true);
        }

        string jsExtension = ModuleUtil.TryGetJSExtensionForFile(file, _compilerOptions);
        if (jsExtension.Length > 0)
        {
            string swapped = TsPathUtil.ChangeFullExtension(file, jsExtension);
            if (StringUtil.HasPrefixAndSuffixWithoutOverlap(swapped, leadingSlice, trailingSlice, isCaseSensitive))
            {
                return (swapped[leadingSlice.Length..(swapped.Length - trailingSlice.Length)], true);
            }
        }

        return ("", false);
    }
}

/// <summary>Go: <c>module.ParsedPatterns</c>.</summary>
public sealed class ParsedPatterns
{
    internal Set<string>? MatchableStringSet;
    internal Pattern[]? Patterns;
}

public static partial class ModuleUtil
{
    /// <summary>Go: <c>GetConditions</c>.</summary>
    public static string[] GetConditions(CompilerOptions options, ModuleKind resolutionMode)
    {
        ModuleResolutionKind moduleResolution = options.GetModuleResolutionKind();
        if (resolutionMode == ModuleKind.None && moduleResolution == ModuleResolutionKind.Bundler)
        {
            resolutionMode = ModuleKind.ESNext;
        }
        var conditions = new List<string>(3 + (options.CustomConditions?.Length ?? 0));
        if (resolutionMode == ModuleKind.ESNext)
        {
            conditions.Add("import");
        }
        else
        {
            conditions.Add("require");
        }

        if (options.NoDtsResolution != Tristate.TSTrue)
        {
            conditions.Add("types");
        }
        if (moduleResolution != ModuleResolutionKind.Bundler)
        {
            conditions.Add("node");
        }
        return CoreUtil.Concatenate(conditions.ToArray(), options.CustomConditions)!;
    }

    /// <summary>Go: <c>getNodeResolutionFeatures</c>.</summary>
    internal static NodeResolutionFeatures GetNodeResolutionFeatures(CompilerOptions options)
    {
        NodeResolutionFeatures features = NodeResolutionFeatures.None;

        switch (options.GetModuleResolutionKind())
        {
            case ModuleResolutionKind.Node16:
                features = NodeResolutionFeatures.Node16Default;
                break;
            case ModuleResolutionKind.NodeNext:
                features = NodeResolutionFeatures.NodeNextDefault;
                break;
            case ModuleResolutionKind.Bundler:
                features = NodeResolutionFeatures.BundlerDefault;
                break;
        }
        if (options.ResolvePackageJsonExports == Tristate.TSTrue)
        {
            features |= NodeResolutionFeatures.Exports;
        }
        else if (options.ResolvePackageJsonExports == Tristate.TSFalse)
        {
            features &= ~NodeResolutionFeatures.Exports;
        }
        if (options.ResolvePackageJsonImports == Tristate.TSTrue)
        {
            features |= NodeResolutionFeatures.Imports;
        }
        else if (options.ResolvePackageJsonImports == Tristate.TSFalse)
        {
            features &= ~NodeResolutionFeatures.Imports;
        }
        return features;
    }

    /// <summary>Go: <c>moveToNextDirectorySeparatorIfAvailable</c>.</summary>
    internal static int MoveToNextDirectorySeparatorIfAvailable(string path, int prevSeparatorIndex, bool isFolder)
    {
        int offset = prevSeparatorIndex + 1;
        int nextSeparatorIndex = -1;
        if (offset <= path.Length)
        {
            nextSeparatorIndex = path.AsSpan(offset).IndexOf('/');
        }
        if (nextSeparatorIndex == -1)
        {
            if (isFolder)
            {
                return path.Length;
            }
            return prevSeparatorIndex;
        }
        return nextSeparatorIndex + offset;
    }

    /// <summary>Go: <c>TryParsePatterns</c>.</summary>
    public static ParsedPatterns TryParsePatterns<TValue>(OrderedMap<string, TValue>? pathMappings)
    {
        int numPatterns = 0;
        int numMatchables = 0;
        foreach (string path in pathMappings.Keys())
        {
            Pattern pattern = CoreUtil.TryParsePattern(path);
            if (pattern.IsValid())
            {
                if (pattern.StarIndex == -1)
                {
                    numMatchables++;
                }
                else
                {
                    numPatterns++;
                }
            }
        }

        List<Pattern>? patterns = null;
        Set<string>? matchableStringSet = null;
        if (numPatterns != 0)
        {
            patterns = new List<Pattern>(numPatterns);
        }
        if (numMatchables != 0)
        {
            matchableStringSet = CollectionsUtil.NewSetWithSizeHint<string>(numMatchables);
        }

        foreach (string path in pathMappings.Keys())
        {
            Pattern pattern = CoreUtil.TryParsePattern(path);
            if (pattern.IsValid())
            {
                if (pattern.StarIndex == -1)
                {
                    (matchableStringSet ??= new Set<string>()).Add(path);
                }
                else
                {
                    (patterns ??= []).Add(pattern);
                }
            }
        }
        return new ParsedPatterns
        {
            MatchableStringSet = matchableStringSet,
            Patterns = patterns?.ToArray(),
        };
    }

    /// <summary>Go: <c>MatchPatternOrExact</c>.</summary>
    public static Pattern MatchPatternOrExact(ParsedPatterns patterns, string candidate)
    {
        if (patterns.MatchableStringSet.Has(candidate))
        {
            return new Pattern
            {
                Text = candidate,
                StarIndex = -1,
            };
        }
        if (patterns.Patterns is null || patterns.Patterns.Length == 0)
        {
            return default;
        }
        return CoreUtil.FindBestPatternMatch(patterns.Patterns, CoreUtil.Identity, candidate);
    }

    /// <summary>
    /// Go: <c>normalizePathForCJSResolution</c>. If you import from "." inside a containing directory "/foo", the
    /// result of <c>tspath.NormalizePath</c> would be "/foo", but this loses the information that `foo` is a directory
    /// and we intended to look inside of it. The Node CommonJS resolution algorithm doesn't call this out
    /// (https://nodejs.org/api/modules.html#all-together), but it seems that module paths ending
    /// in `.` are actually normalized to `./` before proceeding with the resolution algorithm.
    /// </summary>
    internal static ResolutionCandidate NormalizePathForCJSResolution(RootedDirectoryPath containingDirectory, string moduleName)
    {
        string trimmedModuleName = moduleName.TrimEnd('/', '\\');
        int lastSeparator = trimmedModuleName.LastIndexOfAny(['/', '\\']);
        string lastPart = trimmedModuleName[(lastSeparator + 1)..];
        ResolutionCandidate candidate = ResolutionCandidate.FromDirectoryPath(containingDirectory, moduleName);
        bool directoryOnly = trimmedModuleName.Length != moduleName.Length ||
            lastPart == "." ||
            lastPart == ".." ||
            TsPathUtil.HasTrailingDirectorySeparator(candidate.Path.AsString());
        candidate.DirectoryOnly = directoryOnly;
        return candidate;
    }

    /// <summary>Go: <c>matchesPatternWithTrailer</c>.</summary>
    internal static bool MatchesPatternWithTrailer(string target, string name)
    {
        if (target.EndsWith('*'))
        {
            return false;
        }
        int star = target.IndexOf('*');
        if (star < 0)
        {
            return false;
        }
        return name.AsSpan().StartsWith(target.AsSpan(0, star), StringComparison.Ordinal) &&
            name.AsSpan().EndsWith(target.AsSpan(star + 1), StringComparison.Ordinal);
    }

    /// <summary>Go: <c>extensionIsOk</c> — true if `extension` is one of the supported `extensions`.</summary>
    internal static bool ExtensionIsOk(Extensions extensions, string extension) =>
        ((extensions & Extensions.JavaScript) != 0 && (extension == TsPathUtil.ExtensionJs || extension == TsPathUtil.ExtensionJsx || extension == TsPathUtil.ExtensionMjs || extension == TsPathUtil.ExtensionCjs)) ||
        ((extensions & Extensions.TypeScript) != 0 && (extension == TsPathUtil.ExtensionTs || extension == TsPathUtil.ExtensionTsx || extension == TsPathUtil.ExtensionMts || extension == TsPathUtil.ExtensionCts)) ||
        ((extensions & Extensions.Declaration) != 0 && (extension == TsPathUtil.ExtensionDts || extension == TsPathUtil.ExtensionDmts || extension == TsPathUtil.ExtensionDcts)) ||
        ((extensions & Extensions.Json) != 0 && extension == TsPathUtil.ExtensionJson);

    /// <summary>Go: <c>strings.Replace(s, old, new, 1)</c>.</summary>
    internal static string ReplaceFirst(string s, string oldValue, string newValue)
    {
        int index = s.IndexOf(oldValue, StringComparison.Ordinal);
        if (index < 0)
        {
            return s;
        }
        return string.Concat(s.AsSpan(0, index), newValue, s.AsSpan(index + oldValue.Length));
    }
}

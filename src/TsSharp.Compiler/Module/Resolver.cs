// Ported from TypeScript v7.1.2: tsc/internal/module/resolver.go (DefaultResolver and its public entry points)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Module;

/// <summary>Go: <c>module.ResolverOptions</c>.</summary>
public sealed class ResolverOptions
{
    public IResolutionHost? Host { get; set; }
    public CompilerOptions? CompilerOptions { get; set; }
    public RootedDirectoryPath TypingsLocation { get; set; }
    public string? ProjectName { get; set; }
    public ContentMapperResolution? ContentMappers { get; set; }
    public InfoCache? PackageJsonCache { get; set; }
}

/// <summary>Go: <c>module.ContentMapperResolution</c> — describes the content-mapped files module resolution can load.</summary>
public struct ContentMapperResolution
{
    /// <summary>Extensions are the root project's registered content mapper extensions.</summary>
    public string[]? Extensions;

    /// <summary>FileMatcher selects the root project's mapper for a file, honoring includes.</summary>
    public FileMatcher? FileMatcher;

    /// <summary>ProjectReferenceSources are referenced projects' content-mapped source files, which resolve even if the
    /// root project's mappers don't claim them.</summary>
    public Set<PathKey>? ProjectReferenceSources;

    /// <summary>ProjectReferenceExtensions are the extensions of ProjectReferenceSources. Unlike Extensions, they only
    /// resolve imports of those exact sources.</summary>
    public string[]? ProjectReferenceExtensions;
}

/// <summary>Go: <c>module.DefaultResolver</c>. Go embeds <c>*ResolutionData</c>; it is <see cref="Data"/> here.</summary>
public sealed partial class DefaultResolver : IResolver
{
    internal readonly ResolutionData Data;
    internal readonly IFS Fs;
    private readonly RootedDirectoryPath _baseDirectory;

    internal readonly ModuleResolutionCache ModuleResolutionCache = new();
    internal readonly TypeRefDirectiveResolutionCache TypeRefDirectiveResolutionCache = new();

    // Cached representations for `core.CompilerOptions.paths`, keyed by the path mappings themselves. This does not
    // handle other path patterns such as `typesVersions`.
    internal readonly ParsedPatternsCache ParsedPatternsForPaths = new();

    /// <summary>Go: <c>&amp;DefaultResolver{ResolutionData: data, fs: fs}</c> (tests only).</summary>
    internal DefaultResolver(ResolutionData? data, IFS fs) : this(data!, fs, default)
    {
    }

    private DefaultResolver(ResolutionData data, IFS fs, RootedDirectoryPath baseDirectory)
    {
        Data = data;
        Fs = fs;
        _baseDirectory = baseDirectory;
    }

    internal CompilerOptions CompilerOptions => Data.CompilerOptions;

    public RootedDirectoryPath BaseDirectory() => _baseDirectory;

    public ResolutionData GetResolutionData() => Data;

    /// <summary>Go: <c>(*ResolutionData).NewResolver</c>.</summary>
    internal static DefaultResolver Create(ResolutionData d, IResolutionHost host)
    {
        IFS fs = host.FS();
        RootedDirectoryPath baseDirectory = host.GetCurrentDirectory();
        if (baseDirectory.IsEmpty) throw new InvalidOperationException("resolver must have a rooted base directory");
        if (d.PackageJsonInfoCache.CaseSensitivity() != fs.CaseSensitivity())
        {
            throw new InvalidOperationException("package JSON cache and resolver must use the same case sensitivity");
        }
        return new DefaultResolver(d, fs, baseDirectory);
    }

    private Tracer? NewTraceBuilder() => CompilerOptions.TraceResolution == Tristate.TSTrue ? new Tracer() : null;

    public InfoCacheEntry? GetPackageScopeForPath(RootedDirectoryPath directory) =>
        new ResolutionState(this, CompilerOptions).GetPackageScopeForPath(directory);

    public void PackageJsonCacheEntries(Func<PathKey, InfoCacheEntry, bool> f) => Data.PackageJsonCacheEntries(f);

    public (ResolvedTypeReferenceDirective directive, DiagAndArgs[]? traces) ResolveTypeReferenceDirective(
        string typeReferenceDirectiveName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference)
    {
        RootedDirectoryPath containingDirectory = containingFile.Directory();
        Tracer? traceBuilder = NewTraceBuilder();

        bool fromInferredTypesContainingFile = containingFile.BaseName() == ModuleUtil.InferredTypesContainingFile;

        var cacheKey = new TypeRefDirectiveResolutionCacheKey(
            containingDirectory, typeReferenceDirectiveName, resolutionMode, ModuleUtil.GetRedirectConfigName(redirectedReference), fromInferredTypesContainingFile);

        if (traceBuilder is null)
        {
            (ResolvedTypeReferenceDirective? cached, bool ok) = TypeRefDirectiveResolutionCache.Get(cacheKey);
            if (ok) return (cached!, null);
        }

        CompilerOptions compilerOptions = ModuleUtil.GetCompilerOptionsWithRedirect(CompilerOptions, redirectedReference);

        (RootedDirectoryPath[] typeRoots, bool fromConfig) = compilerOptions.GetEffectiveTypeRoots(_baseDirectory);
        if (traceBuilder is not null)
        {
            traceBuilder.Write(Diagnostics.Resolving_type_reference_directive_0_containing_file_1_root_directory_2,
                typeReferenceDirectiveName, containingFile.AsString(), JoinDirectories(typeRoots, ","));
            traceBuilder.TraceResolutionUsingProjectReference(redirectedReference);
        }

        var state = new ResolutionState(typeReferenceDirectiveName, containingDirectory, isTypeReferenceDirective: true, resolutionMode,
            compilerOptions, redirectedReference, this, traceBuilder);
        ResolvedTypeReferenceDirective result = state.ResolveTypeReferenceDirective(typeRoots, fromConfig, fromInferredTypesContainingFile);

        traceBuilder?.TraceTypeReferenceDirectiveResult(typeReferenceDirectiveName, result);

        TypeRefDirectiveResolutionCache.Set(cacheKey, result);

        return (result, traceBuilder?.GetTraces());
    }

    internal static string JoinDirectories(RootedDirectoryPath[]? directories, string separator)
    {
        if (directories is null || directories.Length == 0) return "";
        string[] parts = new string[directories.Length];
        for (int i = 0; i < parts.Length; i++) parts[i] = directories[i].AsString();
        return string.Join(separator, parts);
    }

    public (ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleName(
        string moduleName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference)
    {
        (ResolvedModule result, DiagAndArgs[]? trace) = ResolveModuleNameCore(moduleName, containingFile.AsPath(), containingFile.Directory(), resolutionMode, redirectedReference);
        return (result, trace, null);
    }

    public (ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleNameFromDirectory(
        string moduleName, RootedDirectoryPath containingDirectory, ModuleKind resolutionMode)
    {
        (ResolvedModule result, DiagAndArgs[]? trace) = ResolveModuleNameCore(moduleName, containingDirectory.AsPath(), containingDirectory, resolutionMode, null);
        return (result, trace, null);
    }

    private (ResolvedModule result, DiagAndArgs[]? traces) ResolveModuleNameCore(
        string moduleName, RootedPath containingFile, RootedDirectoryPath containingDirectory, ModuleKind resolutionMode,
        IResolvedProjectReference? redirectedReference)
    {
        Tracer? traceBuilder = NewTraceBuilder();

        var cacheKey = new ModuleResolutionCacheKey(containingDirectory, moduleName, resolutionMode, ModuleUtil.GetRedirectConfigName(redirectedReference));

        if (traceBuilder is null)
        {
            (ResolvedModule? cached, bool ok) = ModuleResolutionCache.Get(cacheKey);
            if (ok) return (cached!, null);
        }

        CompilerOptions compilerOptions = ModuleUtil.GetCompilerOptionsWithRedirect(CompilerOptions, redirectedReference);
        if (traceBuilder is not null)
        {
            traceBuilder.Write(Diagnostics.Resolving_module_0_from_1, moduleName, containingFile.AsString());
            traceBuilder.TraceResolutionUsingProjectReference(redirectedReference);
        }

        ModuleResolutionKind moduleResolution = compilerOptions.GetModuleResolutionKind();
        if (compilerOptions.ModuleResolution != moduleResolution)
        {
            traceBuilder?.Write(Diagnostics.Module_resolution_kind_is_not_specified_using_0, moduleResolution.String());
        }
        else
        {
            traceBuilder?.Write(Diagnostics.Explicitly_specified_module_resolution_kind_Colon_0, moduleResolution.String());
        }

        ResolvedModule result;
        switch (moduleResolution)
        {
            case ModuleResolutionKind.Node16:
            case ModuleResolutionKind.NodeNext:
            case ModuleResolutionKind.Bundler:
            {
                var state = new ResolutionState(moduleName, containingDirectory, isTypeReferenceDirective: false, resolutionMode,
                    compilerOptions, redirectedReference, this, traceBuilder);
                result = state.ResolveNodeLike();
                if (!result.IsResolved()) result.UnclaimedContentMapperFile = state.UnclaimedCandidate;
                break;
            }
            default:
                throw new InvalidOperationException($"Unexpected moduleResolution: {(int)moduleResolution}");
        }

        if (traceBuilder is not null)
        {
            if (result.IsResolved())
            {
                if (!string.IsNullOrEmpty(result.PackageId.Name))
                {
                    traceBuilder.Write(Diagnostics.Module_name_0_was_successfully_resolved_to_1_with_Package_ID_2, moduleName, result.ResolvedFileName, result.PackageId.ToString());
                }
                else
                {
                    traceBuilder.Write(Diagnostics.Module_name_0_was_successfully_resolved_to_1, moduleName, result.ResolvedFileName);
                }
            }
            else
            {
                traceBuilder.Write(Diagnostics.Module_name_0_was_not_resolved, moduleName);
            }
        }

        ResolvedModule finalResult = TryResolveFromTypingsLocation(moduleName, containingDirectory, result, traceBuilder);
        ModuleResolutionCache.Set(cacheKey, finalResult);

        return (finalResult, traceBuilder?.GetTraces());
    }

    public ResolvedModule? ResolvePackageDirectory(string moduleName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference)
    {
        CompilerOptions compilerOptions = ModuleUtil.GetCompilerOptionsWithRedirect(CompilerOptions, redirectedReference);
        RootedDirectoryPath containingDirectory = containingFile.Directory();
        var state = new ResolutionState(moduleName, containingDirectory, isTypeReferenceDirective: false, resolutionMode, compilerOptions, redirectedReference, this, null);
        if (TsPathUtil.IsExternalModuleNameRelative(moduleName))
        {
            RootedDirectoryPath packageDirectory = containingDirectory.ResolveDirectory(moduleName);
            if (Fs.DirectoryExists(packageDirectory))
            {
                (RootedFilePath originalPath, RootedFilePath resolvedPath) = state.GetOriginalAndResolvedFileName(TsPathUtil.RootedFilePathFromPath(packageDirectory.AsPath()));
                return state.CreateResolvedModuleHandlingSymlink(new Resolved { Path = resolvedPath, OriginalPath = originalPath });
            }
            return null;
        }
        state.ResolvePackageDirectoryOnly = true;
        Resolved? result = state.LoadModuleFromNearestNodeModulesDirectory(typesScopeOnly: false);
        if (result is not null && !result.Path.IsEmpty) return state.CreateResolvedModuleHandlingSymlink(result);
        return null;
    }

    private ResolvedModule TryResolveFromTypingsLocation(string moduleName, RootedDirectoryPath containingDirectory, ResolvedModule originalResult, Tracer? traceBuilder)
    {
        if (Data.TypingsLocation.IsEmpty ||
            TsPathUtil.IsExternalModuleNameRelative(moduleName) ||
            (!originalResult.ResolvedFileName.IsEmpty && TsPathUtil.ExtensionIsOneOf(originalResult.Extension, TsPathUtil.SupportedTSExtensionsWithJsonFlat)))
        {
            return originalResult;
        }

        var state = new ResolutionState(moduleName, containingDirectory, isTypeReferenceDirective: false, ModuleKind.None,
            CompilerOptions, null, this, traceBuilder);
        traceBuilder?.Write(Diagnostics.Auto_discovery_for_typings_is_enabled_in_project_0_Running_extra_resolution_pass_for_module_1_using_cache_location_2,
            Data.ProjectName, moduleName, Data.TypingsLocation.AsString());
        Resolved? globalResolved = state.LoadModuleFromImmediateNodeModulesDirectory(Extensions.Declaration, Data.TypingsLocation, false);
        if (globalResolved is null) return originalResult;
        ResolvedModule result = state.CreateResolvedModule(globalResolved, true);
        result.ResolutionDiagnostics = CoreUtil.Concatenate(originalResult.ResolutionDiagnostics, result.ResolutionDiagnostics);
        return result;
    }

    internal ResolvedModule ResolveConfigCore(string moduleName, RootedFilePath containingFile)
    {
        RootedDirectoryPath containingDirectory = containingFile.Directory();
        var state = new ResolutionState(moduleName, containingDirectory, isTypeReferenceDirective: false, ModuleKind.CommonJS, CompilerOptions, null, this, null)
        {
            IsConfigLookup = true,
        };
        state.SetExtensions(Extensions.Json);
        return state.ResolveNodeLike();
    }

    internal ParsedPatterns GetParsedPatternsForPaths(CompilerOptions compilerOptions) => ParsedPatternsForPaths.Get(compilerOptions.Paths!);
}

public static partial class ModuleUtil
{
    /// <summary>Go: <c>module.NewResolver</c>.</summary>
    public static DefaultResolver NewResolver(ResolverOptions opts) => NewResolver(ResolutionData.NewResolutionData(opts), opts.Host!);

    /// <summary>Go: <c>(*ResolutionData).NewResolver</c>.</summary>
    public static DefaultResolver NewResolver(ResolutionData data, IResolutionHost host) => DefaultResolver.Create(data, host);

    /// <summary>Go: <c>module.NewResolverWithOptions</c>.</summary>
    public static DefaultResolver NewResolverWithOptions(IResolutionHost host, CompilerOptions compilerOptions, RootedDirectoryPath typingsLocation,
        string projectName, ResolverOptions opts)
    {
        opts.Host = host;
        opts.CompilerOptions = compilerOptions;
        opts.TypingsLocation = typingsLocation;
        opts.ProjectName = projectName;
        return NewResolver(opts);
    }

    internal static RootedFilePath GetRedirectConfigName(IResolvedProjectReference? redirect) => redirect is null ? default : redirect.ConfigName();

    public static CompilerOptions GetCompilerOptionsWithRedirect(CompilerOptions compilerOptions, IResolvedProjectReference? redirectedReference)
    {
        if (redirectedReference is null) return compilerOptions;
        return redirectedReference.CompilerOptions() ?? compilerOptions;
    }

    /// <summary>Go: <c>fileSystemResolutionHost</c>.</summary>
    private sealed class FileSystemResolutionHost(IFS fs, RootedDirectoryPath currentDirectory) : IResolutionHost
    {
        public IFS FS() => fs;

        public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;
    }

    /// <summary>Go: <c>module.ResolveConfig</c>.</summary>
    public static ResolvedModule ResolveConfig(string moduleName, RootedFilePath containingFile, IFS fs)
    {
        DefaultResolver resolver = NewResolver(new ResolverOptions
        {
            Host = new FileSystemResolutionHost(fs, containingFile.Directory()),
            CompilerOptions = new CompilerOptions { ModuleResolution = ModuleResolutionKind.NodeNext },
        });
        return resolver.ResolveConfigCore(moduleName, containingFile);
    }

    /// <summary>Go: <c>module.GetAutomaticTypeDirectiveNames</c>.</summary>
    public static string[] GetAutomaticTypeDirectiveNames(CompilerOptions options, RootedDirectoryPath baseDirectory, IFS fs)
    {
        if (!options.UsesWildcardTypes()) return options.Types ?? [];

        // Walk the primary type lookup locations
        var wildcardMatches = new List<string>();
        (RootedDirectoryPath[] typeRoots, _) = options.GetEffectiveTypeRoots(baseDirectory);
        foreach (RootedDirectoryPath root in typeRoots)
        {
            if (!fs.DirectoryExists(root)) continue;
            foreach (string typeDirectivePath in fs.GetAccessibleEntries(root).Directories)
            {
                RootedDirectoryPath typeDirectiveDirectory = root.ResolveDirectory(typeDirectivePath);
                RootedFilePath packageJsonPath = typeDirectiveDirectory.ResolveFile("package.json");
                bool isNotNeededPackage = false;
                if (fs.FileExists(packageJsonPath))
                {
                    (string contents, _) = fs.ReadFile(packageJsonPath);
                    (Fields packageJsonContent, _) = PackageJsonUtil.Parse(contents);
                    // `types-publisher` sometimes creates packages with `"typings": null` for packages that don't provide their own types.
                    // See `createNotNeededPackageJSON` in the types-publisher` repo.
                    isNotNeededPackage = packageJsonContent.Typings.Null;
                }
                if (!isNotNeededPackage)
                {
                    string baseFileName = typeDirectiveDirectory.AsPath().BaseName();
                    if (!baseFileName.StartsWith('.')) wildcardMatches.Add(baseFileName);
                }
            }
        }

        // Order potentially matters in program construction, so substitute
        // in the wildcard in the position it was specified in the types array
        var result = new List<string>();
        foreach (string t in options.Types!)
        {
            if (t == "*") result.AddRange(wildcardMatches);
            else result.Add(t);
        }
        return CoreUtil.Deduplicate(result.ToArray()) ?? [];
    }
}

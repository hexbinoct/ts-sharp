// Ported from TypeScript v7.1.2: tsc/internal/module/cache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;

namespace TsSharp.Module;

/// <summary>Go: <c>moduleResolutionCacheKey</c>.</summary>
internal readonly record struct ModuleResolutionCacheKey(
    RootedDirectoryPath ContainingDirectory,
    string ModuleName,
    ModuleKind ResolutionMode,
    RootedFilePath RedirectConfigName);

/// <summary>Go: <c>moduleResolutionCache</c>.</summary>
internal sealed class ModuleResolutionCache
{
    private readonly SyncMap<ModuleResolutionCacheKey, ResolvedModule> _cache = new();

    public (ResolvedModule? value, bool ok) Get(ModuleResolutionCacheKey key) => _cache.Load(key);

    public void Set(ModuleResolutionCacheKey key, ResolvedModule value) => _cache.LoadOrStore(key, value);
}

/// <summary>Go: <c>typeRefDirectiveResolutionCacheKey</c>.</summary>
internal readonly record struct TypeRefDirectiveResolutionCacheKey(
    RootedDirectoryPath ContainingDirectory,
    string TypeReferenceName,
    ModuleKind ResolutionMode,
    RootedFilePath RedirectConfigName,
    bool FromInferredTypesContainingFile);

/// <summary>Go: <c>typeRefDirectiveResolutionCache</c>.</summary>
internal sealed class TypeRefDirectiveResolutionCache
{
    private readonly SyncMap<TypeRefDirectiveResolutionCacheKey, ResolvedTypeReferenceDirective> _cache = new();

    public (ResolvedTypeReferenceDirective? value, bool ok) Get(TypeRefDirectiveResolutionCacheKey key) => _cache.Load(key);

    public void Set(TypeRefDirectiveResolutionCacheKey key, ResolvedTypeReferenceDirective value) => _cache.Store(key, value);
}

/// <summary>Go: <c>parsedPatternsCache</c>, keyed by the path-mapping map's identity.</summary>
internal sealed class ParsedPatternsCache
{
    private readonly SyncMap<OrderedMap<string, string[]?>, ParsedPatterns> _cache = new();

    public ParsedPatterns Get(OrderedMap<string, string[]?> pathMappings)
    {
        (ParsedPatterns? patterns, bool ok) = _cache.Load(pathMappings);
        if (!ok) (patterns, _) = _cache.LoadOrStore(pathMappings, ModuleUtil.TryParsePatterns(pathMappings));
        return patterns!;
    }
}

/// <summary>Go: <c>module.ResolutionData</c> — the state shared by resolvers of one program.</summary>
public sealed class ResolutionData
{
    internal CompilerOptions CompilerOptions = null!;
    internal RootedDirectoryPath TypingsLocation;
    internal string ProjectName = "";
    internal ContentMapperResolution ContentMappers;

    /// <summary>allContentMapperExtensions combines the root's and referenced projects' extensions.</summary>
    internal string[]? AllContentMapperExtensions;

    internal InfoCache PackageJsonInfoCache = null!;

    private ResolutionData()
    {
    }

    internal static ResolutionData NewResolutionData(ResolverOptions opts)
    {
        var data = new ResolutionData
        {
            CompilerOptions = opts.CompilerOptions!,
            TypingsLocation = opts.TypingsLocation,
            ProjectName = opts.ProjectName ?? "",
            PackageJsonInfoCache = opts.PackageJsonCache!,
        };
        if (opts.ContentMappers is not null) data.ContentMappers = opts.ContentMappers.Value;
        data.AllContentMapperExtensions = data.ContentMappers.Extensions;
        if (data.ContentMappers.ProjectReferenceExtensions is { Length: > 0 })
        {
            data.AllContentMapperExtensions = CoreUtil.Deduplicate(CoreUtil.Concatenate(data.ContentMappers.Extensions, data.ContentMappers.ProjectReferenceExtensions));
        }
        data.PackageJsonInfoCache ??= PackageJsonUtil.NewInfoCache(opts.Host!.FS().CaseSensitivity());
        return data;
    }

    /// <summary>Copies the package-json cache table without copying its entries.</summary>
    public ResolutionData Clone() => new()
    {
        CompilerOptions = CompilerOptions,
        TypingsLocation = TypingsLocation,
        ProjectName = ProjectName,
        ContentMappers = ContentMappers,
        AllContentMapperExtensions = AllContentMapperExtensions,
        PackageJsonInfoCache = PackageJsonInfoCache.Clone(),
    };

    public void PackageJsonCacheEntries(Func<PathKey, InfoCacheEntry, bool> f) => PackageJsonInfoCache.Range(f);
}

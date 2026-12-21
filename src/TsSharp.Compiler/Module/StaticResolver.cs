// Ported from TypeScript v7.1.2: tsc/internal/module/staticresolver.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Module;

/// <summary>Go: <c>module.StaticResolutionEntry</c>.</summary>
public struct StaticResolutionEntry
{
    public string ModuleName;
    public RootedDirectoryPath ContainingDirectory;
    public ModuleKind? ResolutionMode;
    public ResolvedModule? Result;
}

/// <summary>Go: <c>staticResolutionKey</c>.</summary>
internal readonly record struct StaticResolutionKey(string ModuleName, PathKey Directory, ModuleKind Mode, bool HasDirectory, bool HasMode);

/// <summary>Go: <c>module.StaticResolutions</c>.</summary>
public sealed class StaticResolutions
{
    private readonly bool _fallbackToResolver;
    private readonly Dictionary<StaticResolutionKey, ResolvedModule?> _entries;
    private readonly RootedDirectoryPath _currentDirectory;
    private readonly CaseSensitivity _caseSensitivity;

    private StaticResolutions(bool fallbackToResolver, int count, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        _fallbackToResolver = fallbackToResolver;
        _entries = new Dictionary<StaticResolutionKey, ResolvedModule?>(count);
        _currentDirectory = currentDirectory;
        _caseSensitivity = caseSensitivity;
    }

    internal bool FallbackToResolver => _fallbackToResolver;

    /// <summary>Go: <c>module.NewStaticResolutions</c>.</summary>
    public static (StaticResolutions? resolutions, Exception? err) NewStaticResolutions(
        ReadOnlySpan<StaticResolutionEntry> entries, bool fallbackToResolver, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        var resolutions = new StaticResolutions(fallbackToResolver, entries.Length, currentDirectory, caseSensitivity);
        _ = resolutions._currentDirectory;
        foreach (StaticResolutionEntry entry in entries)
        {
            if (string.IsNullOrEmpty(entry.ModuleName)) return (null, new InvalidOperationException("module name is empty"));
            var key = new StaticResolutionKey(entry.ModuleName, default, default, false, false);
            if (!entry.ContainingDirectory.IsEmpty)
            {
                key = key with { Directory = caseSensitivity.PathKey(entry.ContainingDirectory.AsPath()), HasDirectory = true };
            }
            if (entry.ResolutionMode is ModuleKind mode) key = key with { Mode = mode, HasMode = true };
            if (!resolutions._entries.TryAdd(key, entry.Result))
            {
                return (null, new InvalidOperationException($"duplicate static module resolution for \"{entry.ModuleName}\""));
            }
        }
        return (resolutions, null);
    }

    internal (ResolvedModule? result, bool found) Lookup(string moduleName, RootedDirectoryPath containingDirectory, ModuleKind resolutionMode)
    {
        PathKey directory = _caseSensitivity.PathKey(containingDirectory.AsPath());
        ReadOnlySpan<StaticResolutionKey> keys =
        [
            new(moduleName, directory, resolutionMode, true, true),
            new(moduleName, directory, default, true, false),
            new(moduleName, default, resolutionMode, false, true),
            new(moduleName, default, default, false, false),
        ];
        foreach (StaticResolutionKey key in keys)
        {
            if (_entries.TryGetValue(key, out ResolvedModule? result)) return (result, true);
        }
        return (null, false);
    }
}

/// <summary>Go: <c>module.StaticResolver</c>.</summary>
public sealed class StaticResolver(IResolver fallback, StaticResolutions resolutions) : IResolver
{
    /// <summary>Go: <c>module.NewStaticResolver</c>.</summary>
    public static StaticResolver NewStaticResolver(IResolver fallback, StaticResolutions resolutions) => new(fallback, resolutions);

    public RootedDirectoryPath BaseDirectory() => fallback.BaseDirectory();

    public (ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleName(
        string moduleName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference) =>
        ResolveModuleNameCore(moduleName, containingFile, containingFile.Directory(), resolutionMode, redirectedReference);

    public (ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleNameFromDirectory(
        string moduleName, RootedDirectoryPath containingDirectory, ModuleKind resolutionMode)
    {
        (ResolvedModule? result, bool found) = resolutions.Lookup(moduleName, containingDirectory, resolutionMode);
        if (found) return (result, null, null);
        if (!resolutions.FallbackToResolver) return (null, null, null);
        return fallback.ResolveModuleNameFromDirectory(moduleName, containingDirectory, resolutionMode);
    }

    private (ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleNameCore(
        string moduleName, RootedFilePath containingFile, RootedDirectoryPath containingDirectory, ModuleKind resolutionMode,
        IResolvedProjectReference? redirectedReference)
    {
        (ResolvedModule? result, bool found) = resolutions.Lookup(moduleName, containingDirectory, resolutionMode);
        if (found) return (result, null, null);
        if (!resolutions.FallbackToResolver) return (null, null, null);
        return fallback.ResolveModuleName(moduleName, containingFile, resolutionMode, redirectedReference);
    }

    public (ResolvedTypeReferenceDirective directive, DiagAndArgs[]? traces) ResolveTypeReferenceDirective(
        string typeReferenceDirectiveName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference) =>
        fallback.ResolveTypeReferenceDirective(typeReferenceDirectiveName, containingFile, resolutionMode, redirectedReference);

    public ResolutionData GetResolutionData() => fallback.GetResolutionData();
}

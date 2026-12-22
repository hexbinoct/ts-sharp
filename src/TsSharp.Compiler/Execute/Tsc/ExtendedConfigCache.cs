// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/extendedconfigcache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Threading;
using TsSharp.Collections;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Execute.Tsc;

/// <summary>
/// Go: <c>tsc.ExtendedConfigCache</c>. extendedConfigCache is a minimal implementation of tsoptions.ExtendedConfigCache.
/// It is concurrency-safe, but stores cached entries permanently. This implementation
/// should not be used for long-running processes where configuration changes over the
/// course of multiple compilations.
/// </summary>
public sealed class ExtendedConfigCache : TsSharp.TsOptions.ExtendedConfigCache
{
    private readonly SyncMap<PathKey, extendedConfigCacheEntry> m = new();

    private sealed class extendedConfigCacheEntry
    {
        internal ExtendedConfigCacheEntry ExtendedConfigCacheEntry;
        internal readonly Lock mu = new();
    }

    /// <summary>GetExtendedConfig implements tsoptions.ExtendedConfigCache.</summary>
    public ExtendedConfigCacheEntry GetExtendedConfig(RootedFilePath fileName, PathKey path, PathKey[] resolutionStack, IFS fs)
    {
        var (entry, loaded) = loadOrStoreNewLockedEntry(path);
        try
        {
            if (!loaded)
            {
                entry.ExtendedConfigCacheEntry = TsOptionsUtil.ParseExtendedConfig(fileName, path, resolutionStack, fs, this);
            }
            return entry.ExtendedConfigCacheEntry;
        }
        finally
        {
            entry.mu.Exit();
        }
    }

    /// <summary>loadOrStoreNewLockedEntry loads an existing entry or creates a new one. The returned entry's mutex is locked.</summary>
    private (extendedConfigCacheEntry entry, bool loaded) loadOrStoreNewLockedEntry(PathKey path)
    {
        var entry = new extendedConfigCacheEntry();
        entry.mu.Enter();
        var (existing, loaded) = m.LoadOrStore(path, entry);
        if (loaded)
        {
            entry.mu.Exit();
            existing.mu.Enter();
            return (existing, true);
        }
        return (entry, false);
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/project/extendedconfigcache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.InteropServices;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Projects;

public readonly struct ExtendedConfigParseArgs
{
    public RootedFilePath FileName { get; init; }
    public UInt128 ContentHash { get; init; }
    public FileSource FS { get; init; }
    public IFS ConfigFS { get; init; }
    public PathKey[]? ResolutionStack { get; init; }
    public TsOptions.ExtendedConfigCache Cache { get; init; }
}

public sealed record HashedExtendedConfig(ExtendedConfigCacheEntry Entry, UInt128 Hash);

/// <summary>
/// The parsed configs that others extend. An entry is out of date if its text, or that of a config that it extends itself,
/// has changed.
/// </summary>
public sealed class SharedExtendedConfigCache() : OwnerCache<PathKey, HashedExtendedConfig, ExtendedConfigParseArgs>(
    static (path, args) =>
    {
        ExtendedConfigCacheEntry entry = TsOptionsUtil.ParseExtendedConfig(args.FileName, path, args.ResolutionStack, args.ConfigFS, args.Cache);
        return new HashedExtendedConfig(entry, HashOf(entry, args));
    },
    static (_, entry, args) => entry.Hash == default || entry.Hash != HashOf(entry.Entry, args))
{
    /// <summary>PERF: Go hashes all the texts here. The hash of each file is known already.</summary>
    /// <returns>0 if a file does not exist.</returns>
    private static UInt128 HashOf(ExtendedConfigCacheEntry entry, ExtendedConfigParseArgs args)
    {
        RootedFilePath[] fileNames = entry.ExtendedFileNames() ?? [];
        if (fileNames.Length == 0) return args.ContentHash;
        var hashes = new UInt128[fileNames.Length + 1];
        hashes[0] = args.ContentHash;
        for (int i = 0; i < fileNames.Length; i++)
        {
            if (args.FS.GetFile(fileNames[i]) is not { } fh) return default;
            hashes[i + 1] = fh.Hash();
        }
        return Xxh3.Hash128(MemoryMarshal.AsBytes(hashes.AsSpan())).ToUInt128();
    }
}

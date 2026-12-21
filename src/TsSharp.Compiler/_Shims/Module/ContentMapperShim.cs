// SHIM (module lane): the parts of tsc/internal/contentmapper (filematcher.go, contentmapper.go Mapper) that
// module resolution uses. No lane owns contentmapper yet; delete this file when it is ported.
// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/filematcher.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.TsPath;

namespace TsSharp.ContentMapper;

/// <summary>Go: <c>contentmapper.Mapper</c> (only the members the resolver's file matching needs).</summary>
public sealed partial class Mapper
{
    /// <summary>Go: <c>Definition.Extensions</c>.</summary>
    public string[] Extensions = [];

    /// <summary>Go: <c>Definition.Include</c> (null = no include filter).</summary>
    public string[]? Include;
}

/// <summary>Go: <c>contentmapper.FileMatcher</c> — the static, host-independent file association data for a
/// project. All methods are nil-safe as in Go (call them through the extension methods on a null matcher).</summary>
public sealed partial class FileMatcher
{
    private readonly Mapper[] _mappers;
    private readonly object?[] _includes; // Go: []*vfsmatch.SpecMatcher
    private readonly CaseSensitivity _caseSensitivity;

    private FileMatcher(Mapper[] mappers, object?[] includes, CaseSensitivity caseSensitivity)
    {
        _mappers = mappers;
        _includes = includes;
        _caseSensitivity = caseSensitivity;
    }

    /// <summary>Go: <c>contentmapper.NewFileMatcher</c>.</summary>
    public static FileMatcher NewFileMatcher(Mapper[] mappers, RootedDirectoryPath baseDirectory, CaseSensitivity caseSensitivity)
    {
        foreach (Mapper mapper in mappers)
        {
            if (mapper.Include is not null) throw new NotImplementedException("port: contentmapper/filematcher.go:NewFileMatcher (vfsmatch.NewSpecMatcher)");
        }
        _ = baseDirectory;
        return new FileMatcher(mappers, new object?[mappers.Length], caseSensitivity);
    }

    internal (Mapper? mapper, string extension) Match(RootedFilePath fileName)
    {
        Mapper? fallback = null;
        string longestExtension = "";
        for (int i = 0; i < _mappers.Length; i++)
        {
            Mapper mapper = _mappers[i];
            string extension = fileName.LongestExtension(mapper.Extensions, _caseSensitivity);
            if (extension.Length == 0) continue;
            if (mapper.Include is not null)
            {
                _ = _includes[i];
                throw new NotImplementedException("port: contentmapper/filematcher.go:match (include matching)");
            }
            if (extension.Length > longestExtension.Length)
            {
                fallback = mapper;
                longestExtension = extension;
            }
        }
        return (fallback, longestExtension);
    }

    internal bool HasRegisteredExtensionCore(RootedFilePath fileName)
    {
        foreach (Mapper mapper in _mappers)
        {
            if (fileName.LongestExtension(mapper.Extensions, _caseSensitivity).Length != 0) return true;
        }
        return false;
    }
}

public static class FileMatcherExtensions
{
    /// <summary>Go: <c>(*FileMatcher).GetMapperForFileName</c> (nil-safe).</summary>
    public static Mapper? GetMapperForFileName(this FileMatcher? m, RootedFilePath fileName) => m is null ? null : m.Match(fileName).mapper;

    /// <summary>Go: <c>(*FileMatcher).ExtensionForFileName</c> (nil-safe).</summary>
    public static string ExtensionForFileName(this FileMatcher? m, RootedFilePath fileName) => m is null ? "" : m.Match(fileName).extension;

    /// <summary>Go: <c>(*FileMatcher).HasRegisteredExtension</c> (nil-safe).</summary>
    public static bool HasRegisteredExtension(this FileMatcher? m, RootedFilePath fileName) => m is not null && m.HasRegisteredExtensionCore(fileName);

    /// <summary>Go: <c>(*FileMatcher).IsUnclaimed</c> (nil-safe).</summary>
    public static bool IsUnclaimed(this FileMatcher? m, RootedFilePath fileName) =>
        m.HasRegisteredExtension(fileName) && m.GetMapperForFileName(fileName) is null;
}

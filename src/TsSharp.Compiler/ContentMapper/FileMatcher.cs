// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/filematcher.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;

namespace TsSharp.ContentMapping;

/// <summary>Go: <c>contentmapper.FileMatcher</c> — the static, host-independent file association data for a project.</summary>
public sealed class FileMatcher
{
    private readonly Mapper[]? _mappers;
    private readonly List<SpecMatcher?> _includes = new();
    private readonly CaseSensitivity _caseSensitivity;

    internal FileMatcher(Mapper[]? mappers, CaseSensitivity caseSensitivity)
    {
        _mappers = mappers;
        _caseSensitivity = caseSensitivity;
    }

    internal void AddInclude(SpecMatcher? matcher) => _includes.Add(matcher);

    public Mapper? GetMapperForFileName(RootedFilePath fileName) => Match(this, fileName).mapper;

    public string ExtensionForFileName(RootedFilePath fileName) => Match(this, fileName).extension;

    private static (Mapper? mapper, string extension) Match(FileMatcher? m, RootedFilePath fileName)
    {
        if (m is null)
        {
            return (null, "");
        }
        Mapper? fallback = null;
        string longestExtension = "";
        ReadOnlySpan<Mapper> mappers = m._mappers;
        for (int i = 0; i < mappers.Length; i++)
        {
            Mapper mapper = mappers[i];
            string extension = fileName.LongestExtension(mapper.Extensions, m._caseSensitivity);
            if (extension == "")
            {
                continue;
            }
            if (mapper.Include is not null)
            {
                SpecMatcher? matcher = m._includes[i];
                if (matcher is null)
                {
                    // An empty include matches nothing.
                    continue;
                }
                if (!matcher.MatchFileName(fileName))
                {
                    continue;
                }
                return (mapper, extension);
            }
            if (extension.Length > longestExtension.Length)
            {
                fallback = mapper;
                longestExtension = extension;
            }
        }
        return (fallback, longestExtension);
    }

    /// <summary>HasRegisteredExtension reports whether any mapper registers the file's extension.</summary>
    public bool HasRegisteredExtension(RootedFilePath fileName)
    {
        foreach (Mapper mapper in _mappers.AsSpan())
        {
            if (fileName.LongestExtension(mapper.Extensions, _caseSensitivity) != "")
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>IsUnclaimed reports whether a registered extension matches but no mapper claims the file.</summary>
    public bool IsUnclaimed(RootedFilePath fileName) => HasRegisteredExtension(fileName) && GetMapperForFileName(fileName) is null;
}

public static partial class ContentMapperUtil
{
    /// <summary>Go: <c>contentmapper.NewFileMatcher</c>.</summary>
    public static FileMatcher NewFileMatcher(Mapper[]? mappers, RootedDirectoryPath baseDirectory, CaseSensitivity caseSensitivity)
    {
        var matcher = new FileMatcher(mappers, caseSensitivity);
        foreach (Mapper mapper in mappers.AsSpan())
        {
            matcher.AddInclude(VfsMatchUtil.NewSpecMatcher(mapper.Include, baseDirectory, Usage.UsageContentMapperInclude, caseSensitivity));
        }
        return matcher;
    }

    /// <summary>
    /// Go: <c>contentmapper.RewritesForImport</c> — RewritesForImport uses the source-relative spelling of the import, not
    /// its resolved target. The checker validates any disagreement with resolution.
    /// </summary>
    public static ReadOnlySpan<ExtensionRewrite> RewritesForImport(ExtensionRewrite[]? rewrites, RootedFilePath importingFile, ModuleSpecifier specifier, Func<RootedFilePath, string>? extensionForFileName, CaseSensitivity caseSensitivity)
    {
        if (!importingFile.IsEmpty && extensionForFileName is not null && specifier.IsRelative())
        {
            RootedFilePath path = importingFile.Directory().ResolveFile(specifier.AsString());
            return FilterExtensionRewrites(rewrites, extensionForFileName(path), caseSensitivity);
        }
        return rewrites;
    }

    /// <summary>
    /// Go: <c>contentmapper.FilterExtensionRewrites</c> — the one rewrite whose source is <paramref name="extension"/>
    /// (a sub-slice of <paramref name="rewrites"/>, as Go's <c>rewrites[i : i+1]</c>), or empty (Go: nil).
    /// </summary>
    public static ReadOnlySpan<ExtensionRewrite> FilterExtensionRewrites(ExtensionRewrite[]? rewrites, string extension, CaseSensitivity caseSensitivity)
    {
        if (extension != "" && rewrites is not null)
        {
            for (int i = 0; i < rewrites.Length; i++)
            {
                if (caseSensitivity.Canonicalize(rewrites[i].Source) == caseSensitivity.Canonicalize(extension))
                {
                    return rewrites.AsSpan(i, 1);
                }
            }
        }
        return default;
    }
}

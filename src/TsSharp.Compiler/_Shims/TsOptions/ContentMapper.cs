// SHIM (lane tsoptions): the parts of tsc/internal/contentmapper that tsoptions needs (no lane owns that package yet;
// expected namespace TsSharp.ContentMapping, class ContentMapperUtil). The bodies here are faithful ports, so they can be
// moved as-is into src/TsSharp.Compiler/ContentMapper/ when that package is ported. Delete from here at that point.
// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/contentmapper.go, filematcher.go, host.go (OptionPathSegment)
// (lane modulespecifiers added FilterExtensionRewrites, which outputpaths needs; lane moduletransforms added
// RewritesForImport, which transformers/moduletransforms needs.)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;

namespace TsSharp.ContentMapping;

/// <summary>
/// Go: <c>contentmapper.Definition</c> — a content mapper as declared in a tsconfig's "contentMappers".
/// A struct (Go value type) so <c>mapper.Definition.Extensions = …</c> mutates in place, as in Go.
/// </summary>
public struct Definition
{
    public string Package; // json:"package"
    public string[]? Extensions; // json:"extensions"
    public string[]? Include; // json:"include,omitzero"
    /// <summary>The resolved mapping after applying manifest defaults and project overrides.</summary>
    public Dictionary<string, string>? OutputExtensions; // json:"outputExtensions,omitzero"
    /// <summary>Go: <c>json.Value</c> (raw JSON text); null when absent.</summary>
    public string? Options; // json:"options,omitempty"
}

/// <summary>Go: <c>contentmapper.Manifest</c> — the content-mapper information read from a package's package.json.</summary>
public struct Manifest
{
    public string Name;
    public string Version;
    public string[]? Exec;
    public string[]? CompilerOptions;
    public bool DynamicConfig;
    public Dictionary<string, string>? DefaultOutputExtensions;
    public string[]? DefaultExtensions;
}

/// <summary>Go: <c>contentmapper.Mapper</c> (embeds Definition and Manifest; promoted fields are forwarded).</summary>
public sealed class Mapper
{
    public Definition Definition;
    public Manifest Manifest; // json:"-"
    /// <summary>The real path directory returned by package resolution for package-based mappers.</summary>
    public RootedDirectoryPath PackageDirectory; // json:"-"
    /// <summary>Provided by an LSP client extension for inferred project content mappers.</summary>
    public string ContributionID = ""; // json:"-"

    // Promoted fields (Go struct embedding).
    public string Package { get => Definition.Package ?? ""; set => Definition.Package = value; }
    public string[]? Extensions { get => Definition.Extensions; set => Definition.Extensions = value; }
    public string[]? Include { get => Definition.Include; set => Definition.Include = value; }
    public string? Options { get => Definition.Options; set => Definition.Options = value; }
    public string Name { get => Manifest.Name ?? ""; set => Manifest.Name = value; }
    public string Version { get => Manifest.Version ?? ""; set => Manifest.Version = value; }
    public string[]? Exec { get => Manifest.Exec; set => Manifest.Exec = value; }
    public string[]? CompilerOptions { get => Manifest.CompilerOptions; set => Manifest.CompilerOptions = value; }
    public bool DynamicConfig { get => Manifest.DynamicConfig; set => Manifest.DynamicConfig = value; }
    public string[]? DefaultExtensions { get => Manifest.DefaultExtensions; set => Manifest.DefaultExtensions = value; }

    /// <summary>Go: <c>(*Mapper).DiagnosticName</c>.</summary>
    public string DiagnosticName()
    {
        if (Name != "") return Name;
        if (Package != "") return Package;
        return ContributionID;
    }

    /// <summary>Go: <c>(*Mapper).Identity</c>.</summary>
    public string Identity()
    {
        if (ContributionID != "")
        {
            return ContributionID + " (" + ManifestIdentity() + ")";
        }
        return ManifestIdentity();
    }

    private string ManifestIdentity()
    {
        if (Name == "") return "";
        if (Version == "") return Name;
        return Name + "@" + Version;
    }

    /// <summary>Go: <c>(*Mapper).Equals</c> — compares the complete mapper configuration.</summary>
    public static bool AreEqual(Mapper? m, Mapper? other)
    {
        if (ReferenceEquals(m, other)) return true;
        if (m is null || other is null) return false;
        return m.Package == other.Package &&
            SliceEqual(m.Extensions, other.Extensions) &&
            SliceEqual(m.Include, other.Include) &&
            MapEqual(m.Definition.OutputExtensions, other.Definition.OutputExtensions) &&
            (m.Options is null) == (other.Options is null) &&
            m.Options == other.Options &&
            m.Name == other.Name &&
            m.Version == other.Version &&
            SliceEqual(m.Exec, other.Exec) &&
            SliceEqual(m.CompilerOptions, other.CompilerOptions) &&
            m.DynamicConfig == other.DynamicConfig &&
            SliceEqual(m.DefaultExtensions, other.DefaultExtensions) &&
            MapEqual(m.Manifest.DefaultOutputExtensions, other.Manifest.DefaultOutputExtensions) &&
            m.PackageDirectory == other.PackageDirectory &&
            m.ContributionID == other.ContributionID;
    }

    public bool Equals(Mapper? other) => AreEqual(this, other);

    private static bool SliceEqual(string[]? a, string[]? b) =>
        (a is null) == (b is null) && a.AsSpan().SequenceEqual(b.AsSpan());

    private static bool MapEqual(Dictionary<string, string>? a, Dictionary<string, string>? b)
    {
        if ((a is null) != (b is null)) return false;
        if (a is null || b is null) return true;
        if (a.Count != b.Count) return false;
        foreach (KeyValuePair<string, string> entry in a)
        {
            if (!b.TryGetValue(entry.Key, out string? value) || value != entry.Value) return false;
        }
        return true;
    }
}

/// <summary>Go: <c>contentmapper.OptionPathSegment</c>.</summary>
public struct OptionPathSegment
{
    public string Property;
    public int Index;
    public bool IsIndex;
}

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

    /// <summary>Go: <c>(*FileMatcher).HasRegisteredExtension</c>.</summary>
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

    /// <summary>Go: <c>(*FileMatcher).IsUnclaimed</c>.</summary>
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

    /// <summary>Go: <c>contentmapper.IsSupportedVirtualExtension</c>.</summary>
    public static bool IsSupportedVirtualExtension(string extension) => extension switch
    {
        ".js" or ".jsx" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".mts" or ".cts" or ".json" => true,
        _ => false,
    };

    /// <summary>Go: <c>contentmapper.IsValidExtension</c>.</summary>
    public static bool IsValidExtension(string extension) =>
        extension.Length > 1 && extension[0] == '.' && extension.AsSpan().IndexOfAny('/', '\\') < 0;

    /// <summary>Go: <c>contentmapper.HasReservedSourceExtension</c>.</summary>
    public static bool HasReservedSourceExtension(string extension)
    {
        foreach (string[] extensions in TsPathUtil.AllSupportedExtensionsWithJson)
        {
            foreach (string nativeExtension in extensions)
            {
                // UTF16: Go slices by byte length; the native extensions are ASCII, so the UTF-16 suffix is the same text.
                if (extension.Length >= nativeExtension.Length &&
                    StringUtil.EqualFold(extension.AsSpan(extension.Length - nativeExtension.Length), nativeExtension))
                {
                    return true;
                }
            }
        }
        return false;
    }
}

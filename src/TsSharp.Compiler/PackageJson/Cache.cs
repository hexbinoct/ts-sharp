// Ported from TypeScript v7.1.2: tsc/internal/packagejson/cache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Semver;
using TsSharp.TsPath;
using SemverVersion = TsSharp.Semver.Version;

namespace TsSharp.PackageJsonParsing;

/// <summary>Go: <c>func(m *diagnostics.Message, args ...any)</c>, the trace callback of the resolver.</summary>
public delegate void TraceFunc(Message message, params ReadOnlySpan<object?> args);

/// <summary>Go: <c>packagejson.PackageJson</c> — parsed package.json contents (Go embeds <see cref="Fields"/>;
/// promoted members are forwarded).</summary>
public sealed class PackageJson
{
    private static readonly SemverVersion TypeScriptVersion = SemverUtil.MustParse(CoreUtil.Version());

    public Fields Fields;

    public bool Parseable;

    private VersionPaths _versionPaths;
    private List<(Message message, object?[] args)>? _versionTraces;
    private int _once; // Go: sync.Once
    private readonly Lock _onceLock = new();

    public Expected<string> Name => Fields.HeaderFields.Name;
    public Expected<string> Version => Fields.HeaderFields.Version;
    public Expected<string> Type => Fields.HeaderFields.Type;
    public Expected<string> TSConfig => Fields.PathFields.TSConfig;
    public Expected<string> Main => Fields.PathFields.Main;
    public Expected<string> Types => Fields.PathFields.Types;
    public Expected<string> Typings => Fields.PathFields.Typings;
    public JSONValue TypesVersions => Fields.PathFields.TypesVersions;
    public ExportsOrImports Imports => Fields.PathFields.Imports;
    public ExportsOrImports Exports => Fields.PathFields.Exports;
    public Expected<Dictionary<string, string>> Dependencies => Fields.DependencyFields.Dependencies;
    public Expected<Dictionary<string, string>> DevDependencies => Fields.DependencyFields.DevDependencies;
    public Expected<Dictionary<string, string>> PeerDependencies => Fields.DependencyFields.PeerDependencies;
    public Expected<Dictionary<string, string>> OptionalDependencies => Fields.DependencyFields.OptionalDependencies;
    public Expected<ContentMapperFields> ContentMapper => Fields.ContentMapper;

    public bool HasDependency(string name) => Fields.HasDependency(name);

    public void RangeDependencies(Func<string, string, string, bool> f) => Fields.RangeDependencies(f);

    public Set<string> GetRuntimeDependencyNames() => Fields.GetRuntimeDependencyNames();

    /// <summary>Go: <c>(*PackageJson).GetVersionPaths</c>. The traces are computed once and replayed to every caller.</summary>
    public VersionPaths GetVersionPaths(TraceFunc? trace)
    {
        if (Volatile.Read(ref _once) == 0)
        {
            lock (_onceLock)
            {
                if (_once == 0)
                {
                    ComputeVersionPaths();
                    Volatile.Write(ref _once, 1);
                }
            }
        }
        if (trace is not null && _versionTraces is not null)
        {
            foreach ((Message message, object?[] args) in _versionTraces) trace(message, args);
        }
        return _versionPaths;
    }

    private void AddTrace(Message message, params object?[] args) => (_versionTraces ??= []).Add((message, args));

    private void ComputeVersionPaths()
    {
        JSONValue typesVersions = Fields.PathFields.TypesVersions;
        if (typesVersions.Type == JSONValueType.NotPresent)
        {
            AddTrace(Diagnostics.X_package_json_does_not_have_a_0_field, "typesVersions");
            return;
        }
        if (typesVersions.Type != JSONValueType.Object)
        {
            AddTrace(Diagnostics.Expected_type_of_0_field_in_package_json_to_be_1_got_2, "typesVersions", "object", typesVersions.Type.String());
            return;
        }

        AddTrace(Diagnostics.X_package_json_has_a_typesVersions_field_with_version_specific_path_mappings, "typesVersions");

        SemverVersion typeScriptVersion = TypeScriptVersion;
        foreach (KeyValuePair<string, JSONValue> entry in typesVersions.AsObject().Entries())
        {
            string key = entry.Key;
            JSONValue value = entry.Value;
            (VersionRange keyRange, bool ok) = SemverUtil.TryParseVersionRange(key);
            if (!ok)
            {
                AddTrace(Diagnostics.X_package_json_has_a_typesVersions_entry_0_that_is_not_a_valid_semver_range, key);
                continue;
            }
            if (keyRange.Test(in typeScriptVersion))
            {
                if (value.Type != JSONValueType.Object)
                {
                    AddTrace(Diagnostics.Expected_type_of_0_field_in_package_json_to_be_1_got_2, "typesVersions['" + key + "']", "object", value.Type.String());
                    return;
                }
                _versionPaths = new VersionPaths(key, value.AsObject());
                return;
            }
        }

        AddTrace(Diagnostics.X_package_json_does_not_have_a_typesVersions_entry_that_matches_version_0, CoreUtil.VersionMajorMinor());
    }
}

/// <summary>Go: <c>packagejson.VersionPaths</c>. Go stores it by value and caches <c>paths</c> through a pointer
/// receiver; the cache lives in a shared box here so copies see it too.</summary>
public struct VersionPaths
{
    public string Version;

    private readonly OrderedMap<string, JSONValue>? _pathsJSON;

    private readonly StrongBox<OrderedMap<string, string[]>?>? _paths;

    internal VersionPaths(string version, OrderedMap<string, JSONValue> pathsJSON)
    {
        Version = version;
        _pathsJSON = pathsJSON;
        _paths = new StrongBox<OrderedMap<string, string[]>?>();
    }

    public readonly bool Exists() => !string.IsNullOrEmpty(Version) && _pathsJSON is not null;

    public readonly OrderedMap<string, string[]>? GetPaths()
    {
        if (!Exists()) return null;
        if (_paths!.Value is not null) return _paths.Value;
        var paths = CollectionsUtil.NewOrderedMapWithSizeHint<string, string[]>(_pathsJSON.Size());
        foreach (KeyValuePair<string, JSONValue> entry in _pathsJSON.Entries())
        {
            JSONValue value = entry.Value;
            if (value.Type != JSONValueType.Array) continue;
            JSONValue[] array = value.AsArray();
            string[] slice = new string[array.Length];
            for (int i = 0; i < array.Length; i++)
            {
                // Go leaves non-string elements as "" (the zero value).
                slice[i] = array[i].Type == JSONValueType.String ? (string)array[i].Value! : "";
            }
            paths.Set(entry.Key, slice);
        }
        _paths.Value = paths;
        return paths;
    }
}

/// <summary>A minimal mutable box (System.Runtime.CompilerServices.StrongBox without the IStrongBox surface).</summary>
internal sealed class StrongBox<T>
{
    public T Value = default!;
}

/// <summary>Go: <c>packagejson.PackageDirectory</c> — a directory with its canonical cache key.</summary>
public readonly struct PackageDirectory : IEquatable<PackageDirectory>
{
    private readonly RootedDirectoryPath _name;
    private readonly PathKey _key;

    private PackageDirectory(RootedDirectoryPath name, PathKey key)
    {
        _name = name;
        _key = key;
    }

    /// <summary>Go: <c>packagejson.NewPackageDirectory</c>.</summary>
    public static PackageDirectory NewPackageDirectory(RootedDirectoryPath directory, CaseSensitivity caseSensitivity) =>
        new(directory, caseSensitivity.PathKey(directory.AsPath()));

    /// <summary>Go: <c>String()</c>.</summary>
    public override string ToString() => _name.AsString();

    public RootedDirectoryPath AsDirectoryPath() => _name;

    public PathKey PathKey() => _key;

    public PackageDirectory Parent()
    {
        RootedDirectoryPath parentName = _name.AsPath().Directory();
        PathKey parentKey = _key.Parent();
        if (parentName == _name) return this;
        return new PackageDirectory(parentName, parentKey);
    }

    public RootedFilePath ResolveFile(string path) => _name.ResolveFile(path);

    public bool Equals(PackageDirectory other) => _name == other._name && _key == other._key;

    public override bool Equals(object? obj) => obj is PackageDirectory other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_name, _key);

    public static bool operator ==(PackageDirectory left, PackageDirectory right) => left.Equals(right);

    public static bool operator !=(PackageDirectory left, PackageDirectory right) => !left.Equals(right);
}

/// <summary>Go: <c>packagejson.InfoCacheEntry</c>.</summary>
public sealed class InfoCacheEntry
{
    public PackageDirectory PackageDirectory;

    public bool DirectoryExists;

    public PackageJson? Contents;

    /// <summary>
    /// Returns an entry whose PackageDirectory matches the caller's value. The package.json info cache is keyed by
    /// the canonical package directory, but multiple callers may use directory paths whose presentation differs while
    /// their canonical identity is the same. Because the cache uses first-writer-wins semantics, a later caller may
    /// receive an entry whose PackageDirectory doesn't match its own candidate path. Downstream code compares the
    /// candidate against PackageDirectory, so return a corrected shallow copy when they diverge.
    /// See https://github.com/microsoft/TypeScript/pull/50740.
    /// </summary>
    public InfoCacheEntry WithPackageDirectory(PackageDirectory packageDirectory)
    {
        if (PackageDirectory == packageDirectory) return this;
        return new InfoCacheEntry { PackageDirectory = packageDirectory, DirectoryExists = DirectoryExists, Contents = Contents };
    }
}

public static class InfoCacheEntryExtensions
{
    /// <summary>Go: <c>(*InfoCacheEntry).Exists</c> (nil-safe).</summary>
    public static bool Exists(this InfoCacheEntry? p) => p is not null && p.Contents is not null;

    /// <summary>Go: <c>(*InfoCacheEntry).GetContents</c> (nil-safe).</summary>
    public static PackageJson? GetContents(this InfoCacheEntry? p) => p?.Contents;
}

/// <summary>
/// Go: <c>packagejson.InfoCache</c> — reads from an immutable base map without locking (contention on a shared lock
/// is costly during parallel module resolution) and records new entries in a concurrent overlay. Clone flattens both
/// into a new base map.
/// </summary>
public sealed class InfoCache
{
    private readonly Dictionary<PathKey, InfoCacheEntry>? _base;
    private readonly SyncMap<PathKey, InfoCacheEntry> _added = new();
    private readonly CaseSensitivity _caseSensitivity;

    private InfoCache(Dictionary<PathKey, InfoCacheEntry>? @base, CaseSensitivity caseSensitivity)
    {
        _base = @base;
        _caseSensitivity = caseSensitivity;
    }

    /// <summary>Go: <c>packagejson.NewInfoCache</c>.</summary>
    public static InfoCache NewInfoCache(CaseSensitivity caseSensitivity) => new(null, caseSensitivity);

    public InfoCache Clone()
    {
        Dictionary<PathKey, InfoCacheEntry>? @base = _base is null ? null : new Dictionary<PathKey, InfoCacheEntry>(_base);
        _added.Range((key, value) =>
        {
            @base ??= [];
            @base[key] = value;
            return true;
        });
        return new InfoCache(@base, _caseSensitivity);
    }

    public PackageDirectory PackageDirectory(RootedDirectoryPath directory) =>
        PackageJsonParsing.PackageDirectory.NewPackageDirectory(directory, _caseSensitivity);

    public CaseSensitivity CaseSensitivity() => _caseSensitivity;

    public InfoCacheEntry? Get(PackageDirectory directory)
    {
        PathKey key = directory.PathKey();
        if (_base is not null && _base.TryGetValue(key, out InfoCacheEntry? value)) return value;
        _added.TryLoad(key, out InfoCacheEntry? added);
        return added;
    }

    public InfoCacheEntry Set(PackageDirectory directory, InfoCacheEntry info)
    {
        PathKey key = directory.PathKey();
        if (_base is not null && _base.TryGetValue(key, out InfoCacheEntry? existing)) return existing;
        (InfoCacheEntry actual, _) = _added.LoadOrStore(key, info);
        return actual;
    }

    /// <summary>Go: <c>Range</c> (unspecified order, as in Go).</summary>
    public void Range(Func<PathKey, InfoCacheEntry, bool> f)
    {
        if (_base is not null)
        {
            foreach ((PathKey key, InfoCacheEntry value) in _base)
            {
                if (!f(key, value)) return;
            }
        }
        _added.Range(f);
    }
}

public static partial class PackageJsonUtil
{
    /// <summary>Go: <c>packagejson.NewPackageDirectory</c>.</summary>
    public static PackageDirectory NewPackageDirectory(RootedDirectoryPath directory, CaseSensitivity caseSensitivity) =>
        PackageDirectory.NewPackageDirectory(directory, caseSensitivity);

    /// <summary>Go: <c>packagejson.NewInfoCache</c>.</summary>
    public static InfoCache NewInfoCache(CaseSensitivity caseSensitivity) => InfoCache.NewInfoCache(caseSensitivity);

    /// <summary>
    /// Go: <c>packagejson.ForEachAncestorDirectoryStoppingAtGlobalCache</c> — calls callback for directory and its
    /// ancestors while advancing presentation and canonical identity together.
    /// </summary>
    public static T ForEachAncestorDirectoryStoppingAtGlobalCache<T>(RootedDirectoryPath globalCache, PackageDirectory directory,
        Func<PackageDirectory, (T result, bool stop)> callback)
    {
        while (true)
        {
            (T result, bool stop) = callback(directory);
            if (stop || directory.AsDirectoryPath() == globalCache) return result;
            PackageDirectory parent = directory.Parent();
            if (parent == directory) return default!;
            directory = parent;
        }
    }
}

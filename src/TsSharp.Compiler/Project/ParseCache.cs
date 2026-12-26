// Ported from TypeScript v7.1.2: tsc/internal/project/parsecache.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Localization;
using TsSharp.Parsing;
using TsSharp.TsPath;

namespace TsSharp.Projects;

/// <summary>What a parsed file depends on, apart from the text: compared by value.</summary>
public readonly struct ParseOptionsKey(SourceFileParseOptions options) : IEquatable<ParseOptionsKey>
{
    public readonly SourceFileParseOptions Options = options;

    public bool Equals(ParseOptionsKey other) =>
        Options.PathKey == other.Options.PathKey && Options.FileName == other.Options.FileName
        && Options.ExternalModuleIndicatorOptions.JSX == other.Options.ExternalModuleIndicatorOptions.JSX
        && Options.ExternalModuleIndicatorOptions.Force == other.Options.ExternalModuleIndicatorOptions.Force;

    public override bool Equals(object? obj) => obj is ParseOptionsKey other && Equals(other);

    public override int GetHashCode() => Options.PathKey.GetHashCode();
}

public readonly record struct ParseCacheKey(ParseOptionsKey Options, ScriptKind ScriptKind, UInt128 Hash)
{
    public ParseCacheKey(SourceFileParseOptions options, UInt128 hash, ScriptKind scriptKind)
        : this(new ParseOptionsKey(options), scriptKind == ScriptKind.Unknown ? CoreUtil.EnsureScriptKindFromFileName(options.FileName) : scriptKind, hash)
    {
    }

    /// <summary>parseCacheKeyForFile reconstructs the ordinary parse-cache key for a source file held by a program.</summary>
    internal static ParseCacheKey ForFile(SourceFile file) => new(file.ParseOptions(), file.Hash, file.ScriptKind);

    /// <summary>parseCacheKeyForDuplicate reconstructs an ordinary parse-cache key for a deduplicated source file.</summary>
    internal static ParseCacheKey ForDuplicate(DuplicateSourceFile file) => new(file.ParseOptions, file.Hash, file.ScriptKind);
}

/// <summary>
/// ContentMappedParseCacheKey identifies the complete output bundle for one mapped input. Hash folds the
/// original content, mapper transform identity, and diagnostic locale together.
/// </summary>
public readonly record struct ContentMappedParseCacheKey(ParseOptionsKey Options, UInt128 Hash)
{
    internal ContentMappedParseCacheKey(SourceFileParseOptions options, UInt128 rawHash, UInt128 transformIdentity, Locale diagnosticLocale)
        : this(new ParseOptionsKey(options), HashOf(rawHash, transformIdentity, diagnosticLocale))
    {
    }

    private static UInt128 HashOf(UInt128 rawHash, UInt128 transformIdentity, Locale diagnosticLocale)
    {
        string locale = diagnosticLocale.ToString();
        byte[] buf = new byte[32 + Encoding.UTF8.GetByteCount(locale)];
        BinaryPrimitives.WriteUInt128LittleEndian(buf, rawHash);
        BinaryPrimitives.WriteUInt128LittleEndian(buf.AsSpan(16), transformIdentity);
        Encoding.UTF8.GetBytes(locale, buf.AsSpan(32));
        return Xxh3.Hash128(buf).ToUInt128();
    }

    internal static ContentMappedParseCacheKey ForFile(SourceFile file) => new(new ParseOptionsKey(file.ContentMapperParseOptions()), file.Hash);

    internal static ContentMappedParseCacheKey ForDuplicate(DuplicateSourceFile file) => new(new ParseOptionsKey(file.ContentMapperParseOptions), file.Hash);
}

public sealed class ParseCache(RefCountCacheOptions? options) : RefCountCache<ParseCacheKey, SourceFile, FileHandle>(options, new LatestFiles().Parse)
{
    /// <summary>What was parsed last of each large file: with the tree of the text before an edit, several threads can parse the new one.</summary>
    private sealed class LatestFiles
    {
        /// <summary>Weak, because the snapshot before an edit keeps the file alive as long as it is of use.</summary>
        private readonly ConcurrentDictionary<PathKey, WeakReference<SourceFile>> _files = new();

        internal SourceFile Parse(ParseCacheKey key, FileHandle fh)
        {
            string text = fh.Content();
            SourceFileParseOptions options = key.Options.Options;
            SourceFile? previous = null;
            bool isLarge = text.Length >= ParseAhead.DefaultMinLength;
            if (isLarge && _files.TryGetValue(options.PathKey, out WeakReference<SourceFile>? latest)) latest.TryGetTarget(out previous);
            SourceFile file = ParserUtil.ParseSourceFile(options, text, key.ScriptKind, previous);
            file.Hash = fh.Hash();
            BinderUtil.BindSourceFile(file, inParts: true);
            if (isLarge) _files[options.PathKey] = new WeakReference<SourceFile>(file);
            return file;
        }
    }
}

/// <summary>
/// One reference owns the canonical file and all supplemental files as a bundle. Callers ref and
/// deref the canonical file only.
/// </summary>
public sealed class ContentMappedParseCache(RefCountCacheOptions? options)
    : RefCountCache<ContentMappedParseCacheKey, SourceFiles, ValueTuple>(options, static (_, _) => throw new InvalidOperationException("content-mapped source files must be produced with AcquireOrError"));

internal static class HashExtensions
{
    internal static UInt128 ToUInt128(this Uint128 hash) => new(hash.Hi, hash.Lo);

    /// <summary>Go: <c>xxh3.HashString128</c>.</summary>
    internal static UInt128 HashText(string text) => Xxh3.HashString128(text).ToUInt128();
}

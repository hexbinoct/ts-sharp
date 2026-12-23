// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Ast;
using TsSharp.Compiling;

namespace TsSharp.Projects;

/// <summary>
/// The caches that own the files of programs. A program that uses a file holds one reference to it, in the cache for its
/// kind. (Go repeats this choice at every place that adds or drops a reference.)
/// </summary>
internal sealed class ProgramFiles(ParseCache parseCache, ContentMappedParseCache contentMappedParseCache)
{
    internal readonly ParseCache ParseCache = parseCache;
    internal readonly ContentMappedParseCache ContentMappedParseCache = contentMappedParseCache;

    /// <summary>Stubs for files that could not be mapped are not cached, and supplemental files belong to the file that they came with.</summary>
    private static bool isCached(SourceFile file) => !file.IsContentMapperFailureStub() && !file.IsContentMapperSupplemental();

    internal void Ref(SourceFile file)
    {
        if (!isCached(file)) return;
        if (file.ContentMapper() != "") ContentMappedParseCache.Ref(ContentMappedParseCacheKey.ForFile(file));
        else ParseCache.Ref(ParseCacheKey.ForFile(file));
    }

    internal void Ref(DuplicateSourceFile file)
    {
        if (file.IsContentMapperFailureStub) return;
        if (!string.IsNullOrEmpty(file.ContentMapper)) ContentMappedParseCache.Ref(ContentMappedParseCacheKey.ForDuplicate(file));
        else ParseCache.Ref(ParseCacheKey.ForDuplicate(file));
    }

    internal void Deref(SourceFile file)
    {
        if (!isCached(file)) return;
        if (file.ContentMapper() != "") ContentMappedParseCache.Deref(ContentMappedParseCacheKey.ForFile(file));
        else ParseCache.Deref(ParseCacheKey.ForFile(file));
    }

    internal void Deref(DuplicateSourceFile file)
    {
        if (file.IsContentMapperFailureStub) return;
        if (!string.IsNullOrEmpty(file.ContentMapper)) ContentMappedParseCache.Deref(ContentMappedParseCacheKey.ForDuplicate(file));
        else ParseCache.Deref(ParseCacheKey.ForDuplicate(file));
    }
}

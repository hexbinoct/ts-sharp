// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/vfsmatch.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;
using static TsSharp.Vfs.VfsMatch.VfsMatchUtil;

namespace TsSharp.Vfs.VfsMatch;

// This file implements the glob matching algorithm specified in MATCHING_ALGORITHM.md.
//
// Text handling: Go works on UTF-8 byte strings; here paths are UTF-16 and the hot matching paths take
// ReadOnlySpan<char> slices of the (prefix, suffix) path pieces instead of Go's string slices, so matching a
// directory entry never allocates. Where Go slices a path by the UTF-8 byte length of a literal and compares
// case-insensitively, see EqualFoldSameUtf8Length for why the result is identical.

/// <summary>Go: <c>vfsmatch.Usage</c> (int8). Constant names are kept as in Go.</summary>
public enum Usage : sbyte
{
    UsageFiles = 0,
    UsageDirectories = 1,
    UsageExclude = 2,

    /// <summary>UsageContentMapperInclude matches include specs without discovery's hidden/package-folder exclusions.</summary>
    UsageContentMapperInclude = 3,
}

public static partial class VfsMatchUtil
{
    /// <summary>
    /// UnlimitedDepth can be passed as the depth argument to indicate there is no depth limit.
    /// (Go: <c>math.MaxInt</c>; depths are <c>int</c> here, so <c>int.MaxValue</c>.)
    /// </summary>
    public const int UnlimitedDepth = int.MaxValue;

    // Go: type PathPatternInput interface { string | tspath.PathPattern }. C# cannot express that union as a
    // constraint, so the generic functions below accept any T and reject anything else at run time. Callers
    // write ReadDirectory<string>(...) / ReadDirectory<PathPattern>(...) exactly where Go writes
    // ReadDirectory[string] / ReadDirectory[tspath.PathPattern].
    internal static string PathPatternInputToString<T>(T spec) => spec switch
    {
        string s => s,
        PathPattern p => p.AsString(),
        _ => throw new InvalidOperationException("vfsmatch: spec type must be string or tspath.PathPattern, got " + typeof(T).Name),
    };

    /// <summary>
    /// ReadDirectory returns the files below path matching the include and exclude
    /// patterns. Directories may be read concurrently.
    /// <typeparamref name="T"/> must be <see cref="string"/> or <see cref="PathPattern"/>.
    /// Go returns a nil slice when nothing matches; this returns an empty array.
    /// </summary>
    public static RootedFilePath[] ReadDirectory<T>(IFS host, RootedDirectoryPath path, ReadOnlySpan<string> extensions, ReadOnlySpan<T> excludes, ReadOnlySpan<T> includes, int depth) =>
        MatchFileNames(path, extensions, excludes, includes, depth, host);

    /// <summary>
    /// ReadDirectorySingleThreaded is ReadDirectory with all directory reads on the
    /// calling goroutine (thread).
    /// </summary>
    public static RootedFilePath[] ReadDirectorySingleThreaded<T>(IFS host, RootedDirectoryPath path, ReadOnlySpan<string> extensions, ReadOnlySpan<T> excludes, ReadOnlySpan<T> includes, int depth) =>
        MatchFileNamesWithPrefetch(path, extensions, excludes, includes, depth, host, 0);

    /// <summary>
    /// IsImplicitGlob checks if a path component is implicitly a glob.
    /// An "includes" path "foo" is implicitly a glob "foo/** /*" (without the space) if its last component has no extension,
    /// and does not contain any glob characters itself.
    /// </summary>
    public static bool IsImplicitGlob(string lastPathComponent) => lastPathComponent.AsSpan().IndexOfAny(".*?") < 0;

    // var wildcardCharCodes = []rune{'*', '?'}
    private const string WildcardCharCodes = "*?";

    internal static string GetIncludeBasePath(string absolute)
    {
        int wildcardOffset = absolute.AsSpan().IndexOfAny(WildcardCharCodes);
        if (wildcardOffset < 0)
        {
            // No "*" or "?" in the path
            if (!TsPathUtil.HasExtension(absolute))
            {
                return absolute;
            }
            else
            {
                return TsPathUtil.RemoveTrailingDirectorySeparator(TsPathUtil.GetDirectoryPath(absolute));
            }
        }
        return absolute[..Math.Max(absolute.AsSpan(0, wildcardOffset).LastIndexOf(TsPathUtil.DirectorySeparator), TsPathUtil.GetRootLength(absolute))];
    }

    /// <summary>GetBasePaths computes the unique non-wildcard base paths amongst the provided include patterns.</summary>
    internal static List<RootedDirectoryPath> GetBasePaths<T>(RootedDirectoryPath path, ReadOnlySpan<T> includes, CaseSensitivity caseSensitivity)
    {
        // Storage for our results in the form of literal paths (e.g. the paths as written by the user).
        List<RootedDirectoryPath> basePaths = [path];

        if (includes.Length > 0)
        {
            // Storage for literal base paths amongst the include patterns.
            RootedDirectoryPath[] includeBasePaths = new RootedDirectoryPath[includes.Length];
            for (int i = 0; i < includes.Length; i++)
            {
                string include = PathPatternInputToString(includes[i]);
                // We also need to check the relative paths by converting them to absolute and normalizing
                // in case they escape the base path (e.g "..\somedirectory")
                string absolute;
                if (TsPathUtil.IsRootedDiskPath(include))
                {
                    absolute = TsPathUtil.NormalizePath(include);
                }
                else
                {
                    absolute = TsPathUtil.NormalizePath(TsPathUtil.CombinePaths(path.AsString(), include));
                }
                // Append the literal and canonical candidate base paths.
                includeBasePaths[i] = TsPathUtil.ToRootedDirectoryPath(GetIncludeBasePath(absolute), path);
            }

            // Sort the offsets array using either the literal or canonical path representations.
            GoSort.SortStableFunc<RootedDirectoryPath>(includeBasePaths, (a, b) => caseSensitivity.ComparePaths(a.AsPath(), b.AsPath()));

            // Iterate over each include base path and include unique base paths that are not a
            // subpath of an existing base path
            foreach (RootedDirectoryPath includeBasePath in includeBasePaths)
            {
                // core.Every(basePaths, func(basepath) bool { return !caseSensitivity.ContainsPath(basepath, includeBasePath.AsPath()) })
                bool every = true;
                foreach (RootedDirectoryPath basepath in basePaths)
                {
                    if (caseSensitivity.ContainsPath(basepath, includeBasePath.AsPath()))
                    {
                        every = false;
                        break;
                    }
                }
                if (every)
                {
                    basePaths.Add(includeBasePath);
                }
            }
        }

        return basePaths;
    }
}

/// <summary>Go: <c>globPattern</c> — a compiled glob pattern for matching file paths without regex.</summary>
internal readonly struct GlobPattern
{
    internal readonly Component[] Components; // path segments to match (e.g., ["src", "**", "*.ts"])
    internal readonly bool IsExclude; // exclude patterns have different matching rules
    internal readonly CaseSensitivity CaseSensitivity;
    internal readonly bool ExcludeMinJs; // for "files" patterns, exclude .min.js by default
    internal readonly bool MatchAllNames;

    internal GlobPattern(Component[] components, bool isExclude, CaseSensitivity caseSensitivity, bool excludeMinJs, bool matchAllNames)
    {
        Components = components;
        IsExclude = isExclude;
        CaseSensitivity = caseSensitivity;
        ExcludeMinJs = excludeMinJs;
        MatchAllNames = matchAllNames;
    }

    /// <summary>Matches returns true if path matches this pattern.</summary>
    internal bool Matches(ReadOnlySpan<char> path) => MatchPathParts(path, "", 0, 0, false);

    /// <summary>
    /// MatchesParts returns true if prefix+suffix matches this pattern.
    /// This avoids allocating a combined string for common call sites where prefix ends with '/'.
    /// </summary>
    internal bool MatchesParts(ReadOnlySpan<char> prefix, ReadOnlySpan<char> suffix) =>
        MatchPathParts(prefix, suffix, 0, 0, false);

    /// <summary>MatchesPrefixParts returns true if files under prefix+suffix could match.</summary>
    internal bool MatchesPrefixParts(ReadOnlySpan<char> prefix, ReadOnlySpan<char> suffix) =>
        MatchPathParts(prefix, suffix, 0, 0, true);

    /// <summary>
    /// MatchPathParts is like matchPath, but operates on a virtual path formed by prefix+suffix.
    /// Offsets are in the combined string.
    /// </summary>
    internal bool MatchPathParts(ReadOnlySpan<char> prefix, ReadOnlySpan<char> suffix, int pathOffset, int compIdx, bool prefixOnly)
    {
        while (true)
        {
            if (!NextPathPartParts(prefix, suffix, pathOffset, out ReadOnlySpan<char> pathPart, out int nextOffset))
            {
                if (prefixOnly)
                {
                    return true;
                }
                return PatternSatisfied(compIdx);
            }

            if (compIdx >= Components.Length)
            {
                return IsExclude && !prefixOnly;
            }

            ref readonly Component comp = ref Components[compIdx];
            switch (comp.Kind)
            {
                case ComponentKind.KindDoubleAsterisk:
                    if (MatchPathParts(prefix, suffix, pathOffset, compIdx + 1, prefixOnly))
                    {
                        return true;
                    }
                    if (!IsExclude && !MatchAllNames && (IsHiddenPath(pathPart) || IsPackageFolder(pathPart)))
                    {
                        return false;
                    }
                    pathOffset = nextOffset;
                    continue;
                case ComponentKind.KindLiteral:
                    if (comp.SkipPackageFolders && IsPackageFolder(pathPart))
                    {
                        throw new InvalidOperationException("unreachable: literal components never have skipPackageFolders");
                    }
                    if (!StringsEqual(comp.Literal, pathPart))
                    {
                        return false;
                    }
                    break;
                case ComponentKind.KindWildcard:
                    if (comp.SkipPackageFolders && IsPackageFolder(pathPart))
                    {
                        return false;
                    }
                    if (!MatchWildcard(comp.Segments, pathPart))
                    {
                        return false;
                    }
                    break;
            }

            pathOffset = nextOffset;
            compIdx++;
        }
    }

    /// <summary>PatternSatisfied checks if remaining pattern components can match empty input.</summary>
    internal bool PatternSatisfied(int compIdx)
    {
        // A pattern is satisfied when remaining components can match empty input.
        // For both include and exclude patterns, only trailing "**" components may match nothing.
        foreach (ref readonly Component c in Components.AsSpan(compIdx))
        {
            if (c.Kind != ComponentKind.KindDoubleAsterisk)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>MatchWildcard matches a path component against wildcard segments.</summary>
    internal bool MatchWildcard(ReadOnlySpan<Segment> segs, ReadOnlySpan<char> s)
    {
        // Include patterns: wildcards at start cannot match hidden files
        if (!IsExclude && !MatchAllNames && segs.Length > 0 && IsHiddenPath(s) && (segs[0].Kind == SegmentKind.SegStar || segs[0].Kind == SegmentKind.SegQuestion))
        {
            return false;
        }

        // Fast path: single * followed by literal suffix (e.g., "*.ts")
        if (segs.Length == 2 && segs[0].Kind == SegmentKind.SegStar && segs[1].Kind == SegmentKind.SegLiteral)
        {
            string suffix = segs[1].Literal;
            // UTF16: Go compares the last len(suffix) bytes; see SliceEqual.
            if (s.Length < suffix.Length || !SliceEqual(suffix, s[(s.Length - suffix.Length)..]))
            {
                return false;
            }
            return ShouldIncludeMinJs(s, segs);
        }

        return MatchSegments(segs, s) && ShouldIncludeMinJs(s, segs);
    }

    /// <summary>
    /// MatchSegments matches segments against string s using an iterative algorithm.
    /// This avoids exponential backtracking by tracking only the last star position.
    /// The algorithm is O(n*m) where n is the string length and m is pattern length.
    /// </summary>
    internal bool MatchSegments(ReadOnlySpan<Segment> segs, ReadOnlySpan<char> s)
    {
        int segIdx = 0, sIdx = 0;
        int starSegIdx = -1, starSIdx = 0;

        while (sIdx < s.Length)
        {
            if (segIdx < segs.Length)
            {
                ref readonly Segment seg = ref segs[segIdx];
                switch (seg.Kind)
                {
                    case SegmentKind.SegLiteral:
                        // UTF16: Go slices len(seg.literal) bytes; see SliceEqual.
                        int end = sIdx + seg.Literal.Length;
                        if (end <= s.Length && SliceEqual(seg.Literal, s[sIdx..end]))
                        {
                            sIdx = end;
                            segIdx++;
                            continue;
                        }
                        break;
                    case SegmentKind.SegQuestion:
                        if (s[sIdx] != '/')
                        {
                            // utf8.DecodeRuneInString: ? consumes one code point (a surrogate pair is one).
                            CharUtil.CodePointAt(s, sIdx, out int size);
                            sIdx += size;
                            segIdx++;
                            continue;
                        }
                        break;
                    case SegmentKind.SegStar:
                        // Record star position for backtracking, then try matching zero chars.
                        starSegIdx = segIdx;
                        starSIdx = sIdx;
                        segIdx++;
                        continue;
                }
            }

            // Current segment didn't match. Backtrack to last star if possible.
            if (starSegIdx >= 0 && starSIdx < s.Length && s[starSIdx] != '/')
            {
                // Star consumes one more character (rune), retry from segment after star.
                CharUtil.CodePointAt(s, starSIdx, out int size);
                starSIdx += size;
                sIdx = starSIdx;
                segIdx = starSegIdx + 1;
                continue;
            }

            return false;
        }

        // Consume any trailing stars.
        while (segIdx < segs.Length && segs[segIdx].Kind == SegmentKind.SegStar)
        {
            segIdx++;
        }
        return segIdx >= segs.Length;
    }

    internal bool ShouldIncludeMinJs(ReadOnlySpan<char> filename, ReadOnlySpan<Segment> segs)
    {
        if (!ExcludeMinJs)
        {
            return true;
        }

        // Preserve legacy behavior:
        // - When matching is case-sensitive, only the exact ".min.js" suffix is excluded by default.
        // - When matching is case-insensitive, any casing variant is excluded by default.
        if (!HasMinJsSuffix(filename))
        {
            return true;
        }
        // Allow when the user's pattern explicitly references the .min. suffix.
        if (PatternMentionsMinSuffix(segs))
        {
            return true;
        }
        return false;
    }

    internal bool HasMinJsSuffix(ReadOnlySpan<char> filename)
    {
        const string minJs = ".min.js";
        if (CaseSensitivity.IsCaseSensitive())
        {
            return filename.EndsWith(minJs, StringComparison.Ordinal);
        }
        if (filename.Length < minJs.Length)
        {
            return false;
        }
        // Avoid allocating via strings.ToLower; compare suffix case-insensitively.
        // UTF16: Go folds the last len(minJs) bytes; see EqualFoldSameUtf8Length.
        return EqualFoldSameUtf8Length(filename[(filename.Length - minJs.Length)..], minJs);
    }

    internal bool PatternMentionsMinSuffix(ReadOnlySpan<Segment> segs)
    {
        foreach (ref readonly Segment seg in segs)
        {
            if (seg.Kind != SegmentKind.SegLiteral)
            {
                continue;
            }
            string lit = seg.Literal;
            if (CaseSensitivity.IsCaseInsensitive())
            {
                lit = StringUtil.GoToLower(lit);
            }
            if (lit.Contains(".min.js", StringComparison.Ordinal) || lit.Contains(".min.", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>StringsEqual compares strings with appropriate case sensitivity.</summary>
    internal bool StringsEqual(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (CaseSensitivity.IsCaseSensitive())
        {
            return a.SequenceEqual(b);
        }
        return StringUtil.EqualFold(a, b);
    }

    /// <summary>
    /// UTF16: Go calls stringsEqual(literal, s[i:i+len(literal)]) with a byte-length slice of s. Here
    /// <paramref name="slice"/> has the UTF-16 length of <paramref name="literal"/>; this returns what Go would
    /// return for the Go slice. Case-sensitive equality is the same in both encodings; for case-insensitive
    /// matching see <see cref="EqualFoldSameUtf8Length"/>.
    /// </summary>
    internal bool SliceEqual(ReadOnlySpan<char> literal, ReadOnlySpan<char> slice)
    {
        if (CaseSensitivity.IsCaseSensitive())
        {
            return literal.SequenceEqual(slice);
        }
        return EqualFoldSameUtf8Length(slice, literal);
    }

}

/// <summary>
/// Go: <c>component</c> — a single path segment in a glob pattern.
/// Examples: "src" (literal), "*" (wildcard), "*.ts" (wildcard), "**" (recursive)
/// </summary>
internal readonly struct Component
{
    internal readonly ComponentKind Kind;
    internal readonly string Literal; // for KindLiteral: the exact string to match
    internal readonly Segment[] Segments; // for KindWildcard: parsed wildcard pattern

    // Include patterns with wildcards skip common package folders (node_modules, etc.)
    internal readonly bool SkipPackageFolders;

    internal Component(ComponentKind kind, string literal = "", Segment[]? segments = null, bool skipPackageFolders = false)
    {
        Kind = kind;
        Literal = literal;
        Segments = segments ?? [];
        SkipPackageFolders = skipPackageFolders;
    }
}

internal enum ComponentKind
{
    KindLiteral = 0, // exact match (e.g., "src")
    KindWildcard = 1, // contains * or ? (e.g., "*.ts")
    KindDoubleAsterisk = 2, // ** matches zero or more directories
}

/// <summary>
/// Go: <c>segment</c> — a piece of a wildcard component.
/// Example: "*.ts" becomes [SegStar, SegLiteral(".ts")]
/// </summary>
internal readonly struct Segment
{
    internal readonly SegmentKind Kind;
    internal readonly string Literal; // only for SegLiteral

    internal Segment(SegmentKind kind, string literal = "")
    {
        Kind = kind;
        Literal = literal;
    }
}

internal enum SegmentKind
{
    SegLiteral = 0, // exact text
    SegStar = 1, // * matches any chars except /
    SegQuestion = 2, // ? matches single char except /
}

public static partial class VfsMatchUtil
{
    /// <summary>
    /// CompileGlobPattern compiles a glob spec (e.g., "src/**/*.ts") into a pattern.
    /// Returns (pattern, false) if the pattern would match nothing.
    /// </summary>
    internal static (GlobPattern pattern, bool ok) CompileGlobPattern(string spec, RootedDirectoryPath basePath, Usage usage, CaseSensitivity caseSensitivity)
    {
        List<string> parts = [.. TsPathUtil.GetNormalizedPathComponents(spec, basePath.AsString())];
        if (TsPathUtil.IsEncodedDynamicFileName(parts[0]))
        {
            caseSensitivity = CaseSensitivity.CaseSensitive;
        }

        // "src/**" without a filename matches nothing (for include patterns)
        if (usage != Usage.UsageExclude && CoreUtil.LastOrNil(parts) == "**")
        {
            return (default, false);
        }

        // Normalize root: "/home/" -> "/home"
        parts[0] = TsPathUtil.RemoveTrailingDirectorySeparator(parts[0]);
        if (TsPathUtil.IsEncodedDynamicFileName(parts[0]))
        {
            string[] rootParts = parts[0].Split('/');
            parts.RemoveAt(0);
            parts.InsertRange(0, rootParts);
        }

        // Directories implicitly match all files: "src" -> "src/**/*"
        if (IsImplicitGlob(CoreUtil.LastOrNil(parts)!))
        {
            parts.Add("**");
            parts.Add("*");
        }

        // Avoid slice growth during compilation.
        Component[] components = new Component[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            components[i] = ParseComponent(parts[i], usage != Usage.UsageExclude && usage != Usage.UsageContentMapperInclude);
        }
        GlobPattern p = new(
            components,
            isExclude: usage == Usage.UsageExclude,
            caseSensitivity: caseSensitivity,
            excludeMinJs: usage == Usage.UsageFiles,
            matchAllNames: usage == Usage.UsageContentMapperInclude);
        return (p, true);
    }

    /// <summary>ParseComponent converts a path segment string into a component.</summary>
    internal static Component ParseComponent(string s, bool isInclude)
    {
        if (s == "**")
        {
            return new Component(ComponentKind.KindDoubleAsterisk);
        }
        if (s.AsSpan().IndexOfAny(WildcardCharCodes) < 0)
        {
            return new Component(ComponentKind.KindLiteral, literal: s);
        }
        return new Component(
            ComponentKind.KindWildcard,
            segments: ParseSegments(s),
            skipPackageFolders: isInclude);
    }

    /// <summary>ParseSegments breaks "*.ts" into [SegStar, SegLiteral(".ts")]</summary>
    internal static Segment[] ParseSegments(string s)
    {
        ReadOnlySpan<char> text = s;
        // Preallocate based on wildcard count: each wildcard contributes 1 segment,
        // and each wildcard can split literals into at most one extra literal segment.
        int wildcards = text.Count('*') + text.Count('?');
        Segment[] result = new Segment[2 * wildcards + 1];
        int count = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '*':
                case '?':
                    if (i > start)
                    {
                        result[count++] = new Segment(SegmentKind.SegLiteral, s[start..i]);
                    }
                    if (text[i] == '*')
                    {
                        result[count++] = new Segment(SegmentKind.SegStar);
                    }
                    else
                    {
                        result[count++] = new Segment(SegmentKind.SegQuestion);
                    }
                    start = i + 1;
                    break;
            }
        }
        if (start < text.Length)
        {
            result[count++] = new Segment(SegmentKind.SegLiteral, s[start..]);
        }
        return count == result.Length ? result : result.AsSpan(0, count).ToArray();
    }

    /// <summary>NextPathPartSingle extracts the next path component from path starting at offset.</summary>
    internal static bool NextPathPartSingle(ReadOnlySpan<char> s, int offset, out ReadOnlySpan<char> part, out int nextOffset)
    {
        if (offset >= s.Length)
        {
            part = "";
            nextOffset = offset;
            return false;
        }
        if (offset == 0 && s.Length > 0 && s[0] == '/')
        {
            part = "";
            nextOffset = 1;
            return true;
        }
        while (offset < s.Length && s[offset] == '/')
        {
            offset++;
        }
        if (offset >= s.Length)
        {
            part = "";
            nextOffset = offset;
            return false;
        }
        ReadOnlySpan<char> rest = s[offset..];
        int idx = rest.IndexOf('/');
        if (idx >= 0)
        {
            part = rest[..idx];
            nextOffset = offset + idx;
            return true;
        }
        part = rest;
        nextOffset = s.Length;
        return true;
    }

    /// <summary>Go returns (part, nextOffset, ok); here ok is the result and the others are out parameters.</summary>
    internal static bool NextPathPartParts(ReadOnlySpan<char> prefix, ReadOnlySpan<char> suffix, int offset, out ReadOnlySpan<char> part, out int nextOffset)
    {
        // Fast paths: keep the hot single-string scan tight.
        if (suffix.Length == 0)
        {
            return NextPathPartSingle(prefix, offset, out part, out nextOffset);
        }
        if (prefix.Length == 0)
        {
            return NextPathPartSingle(suffix, offset, out part, out nextOffset);
        }

        // For matchFilesNoRegex call sites, prefix is a directory path ending in '/',
        // and suffix is a single entry name (no '/'). That makes this significantly
        // simpler than a general-purpose "virtual concatenation" scanner.

        int totalLen = prefix.Length + suffix.Length;
        if (offset >= totalLen)
        {
            part = "";
            nextOffset = offset;
            return false;
        }

        // Handle leading slash (root of absolute path)
        if (offset == 0 && prefix[0] == '/')
        {
            part = "";
            nextOffset = 1;
            return true;
        }

        // Scan within prefix.
        if (offset < prefix.Length)
        {
            while (offset < prefix.Length && prefix[offset] == '/')
            {
                offset++;
            }
            if (offset < prefix.Length)
            {
                ReadOnlySpan<char> rest = prefix[offset..];
                int idx = rest.IndexOf('/');
                // idx is guaranteed >= 0 for the call sites we care about because prefix ends in '/'.
                // (Go slices rest[:idx] and would panic for idx < 0; a span slice with -1 throws likewise.)
                part = rest[..idx];
                nextOffset = offset + idx;
                return true;
            }
            // Fall through into suffix region.
        }

        // Scan suffix: it's a single component.
        int sOff = offset - prefix.Length;
        if (sOff >= suffix.Length)
        {
            part = "";
            nextOffset = offset;
            return false;
        }
        part = suffix[sOff..];
        nextOffset = totalLen;
        return true;
    }

    /// <summary>
    /// UTF16: Go folds <c>s[i:i+len(t)]</c> (UTF-8 bytes) against t. Simple case folding never crosses the
    /// BMP/supplementary boundary, so two fold-equal strings have the same UTF-16 length; but they can differ in
    /// UTF-8 length (e.g. U+212A KELVIN SIGN, 3 bytes, folds to "k", 1 byte), and then Go's byte slice is a
    /// different range that cannot be fold-equal to t. So Go's result is: the UTF-16 slice of t's UTF-16 length is
    /// fold-equal to t and has t's UTF-8 length.
    /// </summary>
    internal static bool EqualFoldSameUtf8Length(ReadOnlySpan<char> s, ReadOnlySpan<char> t) =>
        StringUtil.EqualFold(s, t) && (s.SequenceEqual(t) || Utf8Length(s) == Utf8Length(t));

    private static int Utf8Length(ReadOnlySpan<char> s)
    {
        int n = 0;
        for (int i = 0; i < s.Length;)
        {
            int r = CharUtil.CodePointAt(s, i, out int size);
            n += CharUtil.Utf8Len(r);
            i += size;
        }
        return n;
    }

    /// <summary>IsHiddenPath checks if a path component is hidden (starts with dot).</summary>
    internal static bool IsHiddenPath(ReadOnlySpan<char> name) => name.Length > 0 && name[0] == '.';

    /// <summary>IsPackageFolder checks if name is a common package folder (node_modules, etc.)</summary>
    internal static bool IsPackageFolder(ReadOnlySpan<char> name)
    {
        // UTF16: Go switches on len(name) in bytes and then folds; EqualFoldSameUtf8Length gives the same answer
        // (a name fold-equal to an ASCII word has as many UTF-16 units as the word has characters).
        switch (name.Length)
        {
            case 12: // len("node_modules")
                return EqualFoldSameUtf8Length(name, "node_modules");
            case 13: // len("jspm_packages")
                return EqualFoldSameUtf8Length(name, "jspm_packages");
            case 16: // len("bower_components")
                return EqualFoldSameUtf8Length(name, "bower_components");
        }
        return false;
    }
}

/// <summary>Go: <c>globMatcher</c> — combines include and exclude patterns for file matching.</summary>
internal sealed class GlobMatcher
{
    internal readonly GlobPattern[] Includes;
    internal readonly GlobPattern[] Excludes;
    internal readonly bool HadIncludes; // true if include specs were provided (even if none compiled)

    private GlobMatcher(GlobPattern[] includes, GlobPattern[] excludes, bool hadIncludes)
    {
        Includes = includes;
        Excludes = excludes;
        HadIncludes = hadIncludes;
    }

    internal static GlobMatcher NewGlobMatcher<T>(ReadOnlySpan<T> includeSpecs, ReadOnlySpan<T> excludeSpecs, RootedDirectoryPath basePath, CaseSensitivity caseSensitivity, Usage usage)
    {
        GlobPattern[] includes = new GlobPattern[includeSpecs.Length];
        int includeCount = 0;
        foreach (T spec in includeSpecs)
        {
            (GlobPattern p, bool ok) = VfsMatchUtil.CompileGlobPattern(VfsMatchUtil.PathPatternInputToString(spec), basePath, usage, caseSensitivity);
            if (ok)
            {
                includes[includeCount++] = p;
            }
        }
        GlobPattern[] excludes = new GlobPattern[excludeSpecs.Length];
        int excludeCount = 0;
        foreach (T spec in excludeSpecs)
        {
            (GlobPattern p, bool ok) = VfsMatchUtil.CompileGlobPattern(VfsMatchUtil.PathPatternInputToString(spec), basePath, Usage.UsageExclude, caseSensitivity);
            if (ok)
            {
                excludes[excludeCount++] = p;
            }
        }
        return new GlobMatcher(
            includeCount == includes.Length ? includes : includes.AsSpan(0, includeCount).ToArray(),
            excludeCount == excludes.Length ? excludes : excludes.AsSpan(0, excludeCount).ToArray(),
            hadIncludes: includeSpecs.Length > 0);
    }

    /// <summary>
    /// MatchesFileParts checks if prefix+suffix matches against the glob patterns.
    /// Returns the index of the matching include pattern and true if matched, or (0, false) if not.
    /// </summary>
    internal (int index, bool ok) MatchesFileParts(ReadOnlySpan<char> prefix, ReadOnlySpan<char> suffix)
    {
        for (int i = 0; i < Excludes.Length; i++)
        {
            if (Excludes[i].MatchesParts(prefix, suffix))
            {
                return (0, false);
            }
        }
        if (Includes.Length == 0)
        {
            if (HadIncludes)
            {
                return (0, false);
            }
            return (0, true);
        }
        for (int i = 0; i < Includes.Length; i++)
        {
            if (Includes[i].MatchesParts(prefix, suffix))
            {
                return (i, true);
            }
        }
        return (0, false);
    }

    /// <summary>MatchesDirectoryParts checks if files under the directory prefix+suffix could match any pattern.</summary>
    internal bool MatchesDirectoryParts(ReadOnlySpan<char> prefix, ReadOnlySpan<char> suffix)
    {
        for (int i = 0; i < Excludes.Length; i++)
        {
            if (Excludes[i].MatchesParts(prefix, suffix))
            {
                return false;
            }
        }
        if (Includes.Length == 0)
        {
            return !HadIncludes;
        }
        for (int i = 0; i < Includes.Length; i++)
        {
            if (Includes[i].MatchesPrefixParts(prefix, suffix))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// Go: <c>globVisitor</c> — traverses directories matching files against glob patterns.
/// A ref struct so the caller's extensions span can be held without copying.
/// </summary>
internal ref struct GlobVisitor
{
    internal IFS Host;
    internal GlobMatcher FileMatcher;
    internal GlobMatcher DirectoryMatcher;
    internal ReadOnlySpan<string> Extensions;
    internal CaseSensitivity CaseSensitivity;
    internal HashSet<PathKey> Visited; // Go: collections.Set[tspath.PathKey]
    internal List<RootedFilePath>?[] Results; // Go: [][]tspath.RootedFilePath (nil buckets until first append)
    internal Dictionary<RootedDirectoryPath, PrefetchedDirectory>? Prefetched; // nil map when the prefetch is off

    /// <summary>
    /// Visit walks a directory tree, collecting files that match the glob patterns.
    /// resolvedRealPath, when non-empty, is the already-resolved real path for this
    /// directory (computed incrementally from the parent). When empty, Realpath is
    /// called to resolve symlinks.
    /// </summary>
    internal void Visit(RootedDirectoryPath absolutePath, int depth, RootedDirectoryPath resolvedRealPath)
    {
        // Detect symlink cycles
        PrefetchedDirectory prefetched = default;
        bool hasPrefetched = Prefetched is not null && Prefetched.TryGetValue(absolutePath, out prefetched);
        RootedDirectoryPath realPath;
        if (!resolvedRealPath.IsEmpty)
        {
            realPath = resolvedRealPath;
        }
        else if (hasPrefetched)
        {
            realPath = prefetched.RealPath;
        }
        else
        {
            realPath = TsPathUtil.RootedDirectoryPathFromPath(Host.Realpath(absolutePath.AsPath()));
        }
        PathKey canonicalPath = CaseSensitivity.PathKey(realPath.AsPath());
        if (Visited.Contains(canonicalPath))
        {
            return;
        }
        Visited.Add(canonicalPath);

        Entries entries;
        if (hasPrefetched)
        {
            entries = prefetched.Entries;
        }
        else
        {
            entries = Host.GetAccessibleEntries(absolutePath);
        }

        string absPrefix = TsPathUtil.EnsureTrailingDirectorySeparator(absolutePath.AsString());

        foreach (string file in entries.Files)
        {
            if (Extensions.Length > 0 && !TsPathUtil.FileExtensionIsOneOf(file, Extensions))
            {
                continue;
            }
            (int idx, bool ok) = FileMatcher.MatchesFileParts(absPrefix, file);
            if (ok)
            {
                (Results[idx] ??= []).Add(absolutePath.ResolveFile(file));
            }
        }

        if (depth != VfsMatchUtil.UnlimitedDepth)
        {
            depth--;
            if (depth == 0)
            {
                return;
            }
        }

        foreach (string dir in entries.Directories)
        {
            if (!DirectoryMatcher.MatchesDirectoryParts(absPrefix, dir))
            {
                continue;
            }
            RootedDirectoryPath absDir = absolutePath.ResolveDirectory(dir);
            RootedDirectoryPath childRealPath = default;
            if (entries.Symlinks is not null)
            {
                if (!entries.Symlinks.Contains(dir))
                {
                    // Non-symlink directory: compute realpath incrementally.
                    childRealPath = realPath.ResolveDirectory(dir);
                }
                // else: symlink directory; leave childRealPath empty to force Realpath call.
            }
            // If Symlinks is nil, the FS doesn't track symlinks;
            // leave childRealPath empty to call Realpath (preserving old behavior).
            Visit(absDir, depth, childRealPath);
        }
    }
}

public static partial class VfsMatchUtil
{
    internal static RootedFilePath[] MatchFileNames<T>(RootedDirectoryPath path, ReadOnlySpan<string> extensions, ReadOnlySpan<T> excludes, ReadOnlySpan<T> includes, int depth, IFS host) =>
        MatchFileNamesWithPrefetch(path, extensions, excludes, includes, depth, host, Environment.ProcessorCount); // runtime.GOMAXPROCS(0)

    /// <summary>
    /// MatchFileNamesWithPrefetch is matchFileNames with prefetchWorkers concurrent
    /// directory readers; zero disables the prefetch.
    /// </summary>
    internal static RootedFilePath[] MatchFileNamesWithPrefetch<T>(RootedDirectoryPath path, ReadOnlySpan<string> extensions, ReadOnlySpan<T> excludes, ReadOnlySpan<T> includes, int depth, IFS host, int prefetchWorkers)
    {
        CaseSensitivity caseSensitivity = host.CaseSensitivity();

        GlobMatcher fileMatcher = GlobMatcher.NewGlobMatcher(includes, excludes, path, caseSensitivity, Usage.UsageFiles);
        GlobMatcher directoryMatcher = GlobMatcher.NewGlobMatcher(includes, excludes, path, caseSensitivity, Usage.UsageDirectories);

        GlobVisitor v = new()
        {
            Host = host,
            FileMatcher = fileMatcher,
            DirectoryMatcher = directoryMatcher,
            Extensions = extensions,
            CaseSensitivity = caseSensitivity,
            Visited = [],
            Results = new List<RootedFilePath>?[Math.Max(fileMatcher.Includes.Length, 1)],
        };

        List<RootedDirectoryPath> basePaths = GetBasePaths(path, includes, caseSensitivity);
        if (prefetchWorkers > 0)
        {
            v.Prefetched = PrefetchDirectories(host, directoryMatcher, caseSensitivity, basePaths, depth, prefetchWorkers);
        }
        foreach (RootedDirectoryPath basePath in basePaths)
        {
            v.Visit(basePath, depth, default);
        }

        // Fast path: a single include bucket (or no includes) doesn't need flattening.
        if (v.Results.Length == 1)
        {
            return v.Results[0]?.ToArray() ?? [];
        }
        // core.Flatten(v.results)
        int total = 0;
        foreach (List<RootedFilePath>? bucket in v.Results)
        {
            total += bucket?.Count ?? 0;
        }
        RootedFilePath[] result = new RootedFilePath[total];
        int offset = 0;
        foreach (List<RootedFilePath>? bucket in v.Results)
        {
            if (bucket is not null)
            {
                bucket.CopyTo(result, offset);
                offset += bucket.Count;
            }
        }
        return result;
    }
}

/// <summary>Go: <c>SpecMatcher</c> — wraps multiple glob patterns for matching paths.</summary>
public sealed class SpecMatcher
{
    private readonly GlobPattern[] _patterns;

    internal SpecMatcher(GlobPattern[] patterns) => _patterns = patterns;

    /// <summary>MatchString returns true if any pattern matches the path.</summary>
    public bool MatchString(string path) => MatchString(path.AsSpan());

    /// <inheritdoc cref="MatchString(string)"/>
    public bool MatchString(ReadOnlySpan<char> path)
    {
        for (int i = 0; i < _patterns.Length; i++)
        {
            if (_patterns[i].Matches(path))
            {
                return true;
            }
        }
        return false;
    }

    public bool MatchFileName(RootedFilePath path) => MatchString(path.AsString());

    /// <summary>MatchIndex returns the index of the first matching pattern, or -1.</summary>
    public int MatchIndex(string path) => MatchIndex(path.AsSpan());

    /// <inheritdoc cref="MatchIndex(string)"/>
    public int MatchIndex(ReadOnlySpan<char> path)
    {
        for (int i = 0; i < _patterns.Length; i++)
        {
            if (_patterns[i].Matches(path))
            {
                return i;
            }
        }
        return -1;
    }

    public int MatchFileNameIndex(RootedFilePath path) => MatchIndex(path.AsString());
}

public static partial class VfsMatchUtil
{
    /// <summary>
    /// NewSpecMatcher creates a matcher for one or more glob specs.
    /// It returns a matcher that can test if paths match any of the patterns, or null (Go nil) when there are no
    /// specs or none of them can match anything. <typeparamref name="T"/> must be <see cref="string"/> or
    /// <see cref="PathPattern"/>.
    /// </summary>
    public static SpecMatcher? NewSpecMatcher<T>(ReadOnlySpan<T> specs, RootedDirectoryPath basePath, Usage usage, CaseSensitivity caseSensitivity)
    {
        if (specs.Length == 0)
        {
            return null;
        }
        GlobPattern[] patterns = new GlobPattern[specs.Length];
        int count = 0;
        foreach (T spec in specs)
        {
            (GlobPattern p, bool ok) = CompileGlobPattern(PathPatternInputToString(spec), basePath, usage, caseSensitivity);
            if (ok)
            {
                patterns[count++] = p;
            }
        }
        if (count == 0)
        {
            return null;
        }
        return new SpecMatcher(count == patterns.Length ? patterns : patterns.AsSpan(0, count).ToArray());
    }
}

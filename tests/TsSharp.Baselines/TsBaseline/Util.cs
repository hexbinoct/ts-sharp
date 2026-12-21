// Ported from TypeScript v7.1.2: tsc/internal/testutil/tsbaseline/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.TsPath;

namespace TsSharp.Baselines.TsBaseline;

public static partial class TsBaselineUtil
{
    /// <summary>tsbaseline: harnessNewLine.</summary>
    public const string HarnessNewLine = "\r\n";

    // util.go: lineDelimiter = "\r?\n"
    [GeneratedRegex("\r?\n", RegexOptions.CultureInvariant)]
    internal static partial Regex LineDelimiter();

    // util.go: testPathCharacters = `[\^<>:"|?*%]`
    [GeneratedRegex("[\\^<>:\"|?*%]", RegexOptions.CultureInvariant)]
    private static partial Regex TestPathCharacters();

    // util.go: testPathDotDot = `\.\.\/`
    [GeneratedRegex(@"\.\./", RegexOptions.CultureInvariant)]
    private static partial Regex TestPathDotDot();

    private const string LibFolder = "built/local/";
    private const string BuiltFolder = "/.ts";

    private static readonly (string Old, string New)[] s_testPathPrefixReplacer =
    [
        ("/.ts/", ""),
        ("/.lib/", ""),
        ("/.src/", ""),
        ("bundled:///libs/", ""),
        ("file:///./ts/", "file:///"),
        ("file:///./lib/", "file:///"),
        ("file:///./src/", "file:///"),
    ];

    private static readonly (string Old, string New)[] s_testPathTrailingReplacerTrailingSeparator =
    [
        ("/.ts/", "/"),
        ("/.lib/", "/"),
        ("/.src/", "/"),
        ("bundled:///libs/", "/"),
        ("file:///./ts/", "file:///"),
        ("file:///./lib/", "file:///"),
        ("file:///./src/", "file:///"),
    ];

    /// <summary>util.go: removeTestPathPrefixes (a strings.Replacer: at each position the first matching pair, in
    /// argument order, is replaced; scanning resumes after the match).</summary>
    public static string RemoveTestPathPrefixes(string text, bool retainTrailingDirectorySeparator)
    {
        var pairs = retainTrailingDirectorySeparator ? s_testPathTrailingReplacerTrailingSeparator : s_testPathPrefixReplacer;
        StringBuilder? sb = null;
        int last = 0;
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            int matched = -1;
            if (c is '/' or 'b' or 'f')
            {
                for (int p = 0; p < pairs.Length; p++)
                {
                    if (string.CompareOrdinal(text, i, pairs[p].Old, 0, pairs[p].Old.Length) == 0)
                    {
                        matched = p;
                        break;
                    }
                }
            }
            if (matched < 0)
            {
                i++;
                continue;
            }
            sb ??= new StringBuilder(text.Length);
            sb.Append(text, last, i - last).Append(pairs[matched].New);
            i += pairs[matched].Old.Length;
            last = i;
        }
        if (sb is null) return text;
        sb.Append(text, last, text.Length - last);
        return sb.ToString();
    }

    /// <summary>util.go: isDefaultLibraryFile.</summary>
    public static bool IsDefaultLibraryFile(string filePath)
    {
        string fileName = TsPathUtil.GetBaseFileName(filePath);
        return fileName.StartsWith("lib.", StringComparison.Ordinal) && fileName.EndsWith(TsPathUtil.ExtensionDts, StringComparison.Ordinal);
    }

    /// <summary>util.go: isBuiltFile.</summary>
    public static bool IsBuiltFile(string filePath) =>
        filePath.StartsWith(LibFolder, StringComparison.Ordinal) || filePath.StartsWith(TsPathUtil.EnsureTrailingDirectorySeparator(BuiltFolder), StringComparison.Ordinal);

    /// <summary>util.go: isTsConfigFile.</summary>
    public static bool IsTsConfigFile(string path) =>
        // !!! fix to check for just prefixes/suffixes
        path.Contains("tsconfig", StringComparison.Ordinal) && path.Contains("json", StringComparison.Ordinal);

    /// <summary>util.go: sanitizeTestFilePath.</summary>
    public static string SanitizeTestFilePath(string name)
    {
        string path = TestPathCharacters().Replace(name, "_");
        path = TsPathUtil.NormalizeSlashes(path);
        path = TestPathDotDot().Replace(path, "__dotdot/");
        path = TsPathUtil.CaseInsensitive.Canonicalize(TsPathUtil.NormalizePath(path));
        return path.StartsWith('/') ? path[1..] : path;
    }

    /// <summary>Go regexp <c>\s</c> (RE2: ASCII <c>[\t\n\f\r ]</c>).</summary>
    internal static bool IsGoSpace(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';

    /// <summary>Go <c>regexp.MustCompile(`\S`).ReplaceAllString(s, " ")</c>: every code point that is not RE2 whitespace
    /// becomes one space.</summary>
    internal static string ReplaceNonWhitespace(ReadOnlySpan<char> s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (IsGoSpace(c))
            {
                sb.Append(c);
                continue;
            }
            // UTF16: a surrogate pair is one rune in Go.
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
            sb.Append(' ');
        }
        return sb.ToString();
    }

    /// <summary>Go <c>utf8.RuneCountInString</c> of the same text (a surrogate pair counts once).</summary>
    internal static int RuneCount(ReadOnlySpan<char> s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
            n++;
        }
        return n;
    }

    /// <summary>Go <c>len(s)</c> of the same text (its UTF-8 byte count). Lone surrogates are U+FFFD (3 bytes) in Go.</summary>
    internal static int Utf8Length(ReadOnlySpan<char> s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < 0x80) n += 1;
            else if (c < 0x800) n += 2;
            else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { n += 4; i++; }
            else n += 3;
        }
        return n;
    }
}

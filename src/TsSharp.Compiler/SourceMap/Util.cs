// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;

namespace TsSharp.SourceMap;

public static partial class SourceMapUtil
{
    private const string SourceMappingURLPrefix = "sourceMappingURL=";

    // Tries to find the sourceMappingURL comment at the end of a file.
    public static string TryGetSourceMappingURL(ECMALineInfo? lineInfo)
    {
        if (lineInfo is not null)
        {
            for (int index = lineInfo.LineCount() - 1; index >= 0; index--)
            {
                ReadOnlySpan<char> line = lineInfo.LineTextSpan(index);
                // UTF16: unicode.IsSpace / stringutil.IsLineBreak only match BMP characters, so a per-char trim is
                // equivalent to Go's per-rune TrimLeftFunc/TrimRightFunc (a lone surrogate, like invalid UTF-8, is neither).
                line = TrimLeftSpace(line);
                line = TrimRightLineBreak(line);
                if (line.Length == 0)
                {
                    continue;
                }
                // UTF16: Go's byte-length check `len(line) < 4` gives the same outcome here: lines with fewer than 4
                // UTF-16 units but 4+ UTF-8 bytes contain a non-ASCII char among the first 4 and fail the prefix test.
                if (line.Length < 4 || !line.StartsWith("//", StringComparison.Ordinal) || line[2] != '#' && line[2] != '@' || line[3] != ' ')
                {
                    break;
                }
                ReadOnlySpan<char> rest = line[4..];
                if (rest.StartsWith(SourceMappingURLPrefix, StringComparison.Ordinal))
                {
                    return new string(TrimRightSpace(rest[SourceMappingURLPrefix.Length..]));
                }
            }
        }
        return "";
    }

    // strings.TrimLeftFunc(s, unicode.IsSpace)
    private static ReadOnlySpan<char> TrimLeftSpace(ReadOnlySpan<char> s)
    {
        int i = 0;
        while (i < s.Length && CharUtil.IsSpace(s[i]))
        {
            i++;
        }
        return s[i..];
    }

    // strings.TrimRightFunc(s, unicode.IsSpace)
    private static ReadOnlySpan<char> TrimRightSpace(ReadOnlySpan<char> s)
    {
        int end = s.Length;
        while (end > 0 && CharUtil.IsSpace(s[end - 1]))
        {
            end--;
        }
        return s[..end];
    }

    // strings.TrimRightFunc(s, stringutil.IsLineBreak)
    private static ReadOnlySpan<char> TrimRightLineBreak(ReadOnlySpan<char> s)
    {
        int end = s.Length;
        while (end > 0 && StringUtil.IsLineBreak(s[end - 1]))
        {
            end--;
        }
        return s[..end];
    }
}

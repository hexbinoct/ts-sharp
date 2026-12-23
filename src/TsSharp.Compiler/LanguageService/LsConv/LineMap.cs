// Ported from TypeScript v7.1.2: tsc/internal/ls/lsconv/linemap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;

namespace TsSharp.LanguageServices.LsConv;

/// <summary>
/// The lines of a text as the protocol counts them. Go: <c>lsconv.LSPLineMap</c>. The compiler's own line starts
/// (<c>SourceFile.ECMALineMap</c>) also break at U+2028 and U+2029, so the two must not be mixed.
/// </summary>
public sealed class LSPLineMap(int[] lineStarts, bool asciiOnly)
{
    /// <summary>UTF-16 offsets. Go: <c>LSPLineStarts</c>.</summary>
    public readonly int[] LineStarts = lineStarts;
    public readonly bool AsciiOnly = asciiOnly;

    /// <summary>The line that <paramref name="targetPos"/> is on; 0 for a position before the first line.</summary>
    public int ComputeIndexOfLineStart(int targetPos)
    {
        // port of computeLineOfPosition(lineStarts: readonly number[], position: number, lowerBound?: number): number {
        int lineNumber = Array.BinarySearch(LineStarts, targetPos);
        // If the actual position was not found, the binary search returns (the complement of) where the target line start
        // would be inserted if the target was in the slice.
        // e.g. if the line starts at [5, 10, 23, 80] and the position requested was 20
        // then the search will return 2.
        //
        // We want the index of the previous line start, so we subtract 1.
        return lineNumber >= 0 ? lineNumber : Math.Max(~lineNumber - 1, 0);
    }
}

/// <summary>Go: the package-level functions of <c>lsconv</c>.</summary>
public static partial class LsConvUtil
{
    public static LSPLineMap ComputeLSPLineStarts(string text)
    {
        // This is like core.ComputeLineStarts, but only considers "\n", "\r", and "\r\n" as line breaks,
        // and reports when the text is ASCII-only.
        var lineStarts = new List<int>(text.AsSpan().Count('\n') + 1) { 0 };
        int pos = 0;
        while (text.AsSpan(pos).IndexOfAny('\r', '\n') is var i and >= 0)
        {
            pos += i + 1;
            if (text[pos - 1] == '\r' && pos < text.Length && text[pos] == '\n')
            {
                pos++;
            }
            lineStarts.Add(pos);
        }
        return new LSPLineMap([.. lineStarts], Ascii.IsValid(text));
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/scanner/scanner.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// SHIM (PORTING.md §5): owned by the scanner lane; used by sourcemap/source_mapper.go. Delete when the real
// ScannerUtil.ComputePositionOfLineAndUTF16Character lands on main.
using System;
using TsSharp.Core;

namespace TsSharp.Scanning;

public static partial class ScannerUtil
{
    // ComputePositionOfLineAndUTF16Character converts a line and UTF-16 character offset
    // back to a byte position. The character parameter is measured in UTF-16 code units.
    // It scans from the line start to correctly handle multi-byte characters.
    // When allowEdits is true, out-of-range values are clamped instead of panicking.
    // UTF16: positions are UTF-16 offsets here, so the result is a UTF-16 position. The scan still steps by code point
    // (a surrogate pair is 2 units, as utf16.RuneLen gives 2), so a character offset inside a pair lands after it, as in Go.
    public static int ComputePositionOfLineAndUTF16Character(int[] lineStarts, int line, int character, string text, bool allowEdits)
    {
        if (line < 0 || line >= lineStarts.Length)
        {
            if (allowEdits)
            {
                // Clamp line to nearest allowable value
                if (line < 0)
                {
                    line = 0;
                }
                else if (line >= lineStarts.Length)
                {
                    line = lineStarts.Length - 1;
                }
            }
            else
            {
                throw new InvalidOperationException($"Bad line number. Line: {line}, lineStarts.length: {lineStarts.Length}.");
            }
        }

        int lineStart = lineStarts[line];

        if (character > 0)
        {
            // UTF-16 character offset: scan from line start counting UTF-16 code units.
            int lineEnd = text.Length;
            if (line + 1 < lineStarts.Length)
            {
                lineEnd = lineStarts[line + 1];
            }
            int utf16Count = 0;
            int pos = lineStart;
            while (pos < lineEnd)
            {
                if (utf16Count >= character)
                {
                    break;
                }
                if (pos > text.Length)
                {
                    // Go: text[pos:] panics (slice bounds out of range) with stale line starts.
                    throw new ArgumentOutOfRangeException(nameof(lineStarts), $"slice bounds out of range [{pos}:{text.Length}]");
                }
                CharUtil.CodePointAt(text, pos, out int size);
                if (size == 0)
                {
                    // Go: utf8.DecodeRuneInString("") returns (RuneError, 0); RuneLen(RuneError) is 1.
                    utf16Count += 1;
                    continue;
                }
                utf16Count += size;
                pos += size;
            }
            if (!allowEdits)
            {
                if (pos == lineEnd && utf16Count < character)
                {
                    throw new InvalidOperationException($"Bad UTF-16 character offset. Line: {line}, character: {character}.");
                }
                Debug.Assert(pos <= text.Length);
                return pos;
            }
            if (pos > text.Length)
            {
                return text.Length;
            }
            return pos;
        }

        // Character is 0: line start position.
        int res = lineStart;

        if (allowEdits)
        {
            if (res > text.Length)
            {
                return text.Length;
            }
            return res;
        }
        Debug.Assert(res <= text.Length); // Allow single character overflow for trailing newline
        return res;
    }
}

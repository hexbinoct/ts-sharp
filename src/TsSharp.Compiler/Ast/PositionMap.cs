// Ported from TypeScript v7.1.2: tsc/internal/ast/positionmap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;

namespace TsSharp.Ast;

/// <summary>
/// PositionMap provides bidirectional mapping between UTF-8 byte offsets and UTF-16 code unit offsets of a text.
///
/// UTF16: our source text and all AST positions are already UTF-16 (see DESIGN.md), so the compiler itself never
/// needs this map; it is kept with Go's exact semantics for consumers that speak UTF-8 offsets (e.g. tsgo-compatible
/// tooling and the Go oracle). The UTF-8 offsets are those of the text encoded as (WTF-)UTF-8: lone surrogates count
/// as 3 bytes, like Go's stringutil.DecodeJSStringRune on WTF-8 input.
///
/// For ASCII-only text, the two are identical. For text containing non-ASCII characters, the offsets diverge because
/// multi-byte UTF-8 sequences map to different numbers of UTF-16 code units:
///   - U+0000..U+007F:   1 byte  in UTF-8, 1 code unit  in UTF-16
///   - U+0080..U+07FF:   2 bytes in UTF-8, 1 code unit  in UTF-16
///   - U+0800..U+FFFF:   3 bytes in UTF-8, 1 code unit  in UTF-16
///   - U+10000..U+10FFFF: 4 bytes in UTF-8, 2 code units in UTF-16 (surrogate pair)
/// </summary>
public sealed class PositionMap
{
    // asciiOnly is true if the text contains only ASCII characters,
    // meaning UTF-8 byte offsets and UTF-16 code unit offsets are identical.
    internal bool asciiOnly;

    // For each multi-byte character, we store:
    //   - the UTF-8 byte offset of the character
    //   - the cumulative delta (utf8Offset - utf16Offset) at that character
    // This allows O(log n) conversion in either direction.
    internal positionMapEntry[] entries = [];

    internal struct positionMapEntry
    {
        internal int utf8Pos; // UTF-8 byte offset AFTER this multi-byte character
        internal int delta; // cumulative (utf8 - utf16) offset difference after this character
    }

    /// <summary>IsAsciiOnly returns true if the text is ASCII-only, meaning UTF-8 and UTF-16 offsets are identical.</summary>
    public bool IsAsciiOnly() => asciiOnly;

    /// <summary>UTF8ToUTF16 converts a UTF-8 byte offset to a UTF-16 code unit offset.</summary>
    public int UTF8ToUTF16(int utf8Offset)
    {
        if (asciiOnly)
        {
            return utf8Offset;
        }
        // Binary search: find the last entry where utf8Pos <= utf8Offset
        int lo = 0, hi = entries.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (entries[mid].utf8Pos <= utf8Offset)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        if (lo == 0)
        {
            // Before any multi-byte character
            return utf8Offset;
        }
        return utf8Offset - entries[lo - 1].delta;
    }

    /// <summary>UTF16ToUTF8 converts a UTF-16 code unit offset to a UTF-8 byte offset.</summary>
    public int UTF16ToUTF8(int utf16Offset)
    {
        if (asciiOnly)
        {
            return utf16Offset;
        }
        // We need the last entry where (utf8Pos - delta) <= utf16Offset.
        // (utf8Pos - delta) is the UTF-16 offset of that entry's character.
        int lo = 0, hi = entries.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            var utf16Pos = entries[mid].utf8Pos - entries[mid].delta;
            if (utf16Pos <= utf16Offset)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        if (lo == 0)
        {
            return utf16Offset;
        }
        return utf16Offset + entries[lo - 1].delta;
    }
}

public static partial class AstUtil
{
    /// <summary>ComputePositionMap builds a PositionMap for the given text.</summary>
    public static PositionMap ComputePositionMap(string text) => ComputePositionMap(text.AsSpan());

    /// <summary>ComputePositionMap builds a PositionMap for the given text (span form; no copy of the text).</summary>
    public static PositionMap ComputePositionMap(ReadOnlySpan<char> text)
    {
        var pm = new PositionMap();
        // PERF: most files are all ASCII, which this sees many characters at a time.
        if (System.Text.Ascii.IsValid(text))
        {
            pm.asciiOnly = true;
            return pm;
        }
        var entries = new List<PositionMap.positionMapEntry>();
        var delta = 0;
        var utf8Pos = 0;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c < 0x80)
            {
                i++;
                utf8Pos++;
                continue;
            }
            // UTF16: Go walks UTF-8 bytes; here we walk UTF-16 units and compute each character's UTF-8 size.
            int size, utf16Size;
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                size = 4;
                utf16Size = 2;
            }
            else
            {
                size = c < 0x800 ? 2 : 3;
                utf16Size = 1;
            }
            delta += size - utf16Size;
            utf8Pos += size;
            entries.Add(new PositionMap.positionMapEntry { utf8Pos = utf8Pos, delta = delta });
            i += utf16Size;
        }
        pm.entries = entries.ToArray();
        pm.asciiOnly = pm.entries.Length == 0;
        return pm;
    }
}

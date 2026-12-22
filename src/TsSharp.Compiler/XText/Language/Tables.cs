// Ported from golang.org/x/text v0.44.0: internal/language/tables.go, language/tables.go (table element types;
// the data is in Tables.Generated.cs, produced by scripts/gen_xtext_language.py) and internal/tag/tag.go.
// Copyright 2013 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file of golang.org/x/text (https://go.dev/LICENSE).
using System;

namespace TsSharp.XTextLanguage;

// Go: type FromTo struct { From, To uint16 }
internal readonly record struct FromTo(ushort From, ushort To);

// Go: type likelyLangRegion struct { lang, region uint16 }
internal readonly record struct LikelyLangRegion(ushort Lang, ushort Region);

// Go: type likelyScriptRegion struct { region, script uint16; flags uint8 }
internal readonly record struct LikelyScriptRegion(ushort Region, ushort Script, byte Flags);

// Go: type likelyLangScript struct { lang, script uint16; flags uint8 }
internal readonly record struct LikelyLangScript(ushort Lang, ushort Script, byte Flags);

// Go: type likelyTag struct { lang, region, script uint16 }
internal readonly record struct LikelyTag(ushort Lang, ushort Region, ushort Script);

// Go (language/tables.go): type mutualIntelligibility struct { want, have uint16; distance uint8; oneway bool }
internal readonly record struct MutualIntelligibility(ushort Want, ushort Have, byte Distance, bool Oneway);

// Go: type scriptIntelligibility struct { wantLang, haveLang uint16; wantScript, haveScript, distance uint8 }
internal readonly record struct ScriptIntelligibility(ushort WantLang, ushort HaveLang, byte WantScript, byte HaveScript, byte Distance);

// Go: type regionIntelligibility struct { lang uint16; script, group, distance uint8 }
internal readonly record struct RegionIntelligibility(ushort Lang, byte Script, byte Group, byte Distance);

/// <summary>
/// Go: <c>golang.org/x/text/internal/tag</c>. An Index converts tags to a compact numeric value: all elements are 4
/// bytes; tags may be up to 4 bytes long and excess bytes store additional information. Go's <c>tag.Index</c> is a
/// string; here it is a byte span.
/// </summary>
internal static class TagIndex
{
    // Go: func (s Index) Elem(x int) string
    internal static ReadOnlySpan<byte> Elem(ReadOnlySpan<byte> s, int x) => s.Slice(x * 4, 4);

    // Go: func (s Index) Index(key []byte) int — the index of the first entry whose first len(key) bytes equal key,
    // or -1. Like Go, slicing past the end of s fails (Go panics; the callers' recover turns that into ErrSyntax).
    internal static int Index(ReadOnlySpan<byte> s, ReadOnlySpan<byte> key)
    {
        int n = key.Length;
        // sort.Search(len(s)/4, func(i int) bool { return cmp(s[i*4:i*4+n], key) != -1 })
        int lo = 0, hi = s.Length / 4;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (Cmp(s.Slice(h * 4, n), key) == -1)
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        int i = lo * 4;
        if (Cmp(s.Slice(i, key.Length), key) != 0)
        {
            return -1;
        }
        return lo;
    }

    // Go: func (s Index) Next(key []byte, x int) int
    internal static int Next(ReadOnlySpan<byte> s, ReadOnlySpan<byte> key, int x)
    {
        x++;
        if (x * 4 < s.Length && Cmp(s.Slice(x * 4, key.Length), key) == 0)
        {
            return x;
        }
        return -1;
    }

    // Go: func cmp(a Index, b []byte) int
    internal static int Cmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int n = a.Length;
        if (b.Length < n)
        {
            n = b.Length;
        }
        for (int i = 0; i < n; i++)
        {
            byte c = b[i];
            if (a[i] > c)
            {
                return 1;
            }
            if (a[i] < c)
            {
                return -1;
            }
        }
        if (a.Length < b.Length)
        {
            return -1;
        }
        if (a.Length > b.Length)
        {
            return 1;
        }
        return 0;
    }

    // Go: func FixCase(form string, b []byte) bool — reformats b to the case pattern of form; false if b is malformed.
    internal static bool FixCase(string form, Span<byte> b)
    {
        if (form.Length != b.Length)
        {
            return false;
        }
        for (int i = 0; i < b.Length; i++)
        {
            byte c = b[i];
            if (form[i] <= 'Z')
            {
                if (c >= 'a')
                {
                    c -= 'z' - 'Z';
                }
                if (c < 'A' || 'Z' < c)
                {
                    return false;
                }
            }
            else
            {
                if (c <= 'Z')
                {
                    c += 'z' - 'Z';
                }
                if (c < 'a' || 'z' < c)
                {
                    return false;
                }
            }
            b[i] = c;
        }
        return true;
    }
}

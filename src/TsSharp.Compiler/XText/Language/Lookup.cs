// Ported from golang.org/x/text v0.44.0: internal/language/lookup.go and the Region methods of
// internal/language/language.go.
// Copyright 2013 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file of golang.org/x/text (https://go.dev/LICENSE).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TsSharp.XTextLanguage;

/// <summary>Go: <c>ValueError</c> — the input is well-formed but the subtag is not a recognized value.</summary>
internal sealed class LanguageValueError : Exception
{
    internal LanguageValueError(string subtag)
        : base("language: subtag \"" + subtag + "\" is well-formed but unknown")
    {
        Subtag = subtag;
    }

    internal string Subtag { get; }
}

/// <summary>Package-level functions of golang.org/x/text/internal/language.</summary>
internal static partial class LanguageUtil
{
    // Go: var ErrSyntax = errors.New("language: tag is not well-formed")
    internal static readonly Exception ErrSyntax = new FormatException("language: tag is not well-formed");

    // Go: var ErrDuplicateKey = errors.New("language: different values for same key in -u extension")
    internal static readonly Exception ErrDuplicateKey = new FormatException("language: different values for same key in -u extension");

    // Go: var ErrMissingLikelyTagsData = errors.New("missing likely tags data")
    internal static readonly Exception ErrMissingLikelyTagsData = new InvalidOperationException("missing likely tags data");

    // Go: type scriptRegionFlags uint8 (match.go)
    internal const byte IsList = 1 << 0;
    internal const byte ScriptInFrom = 1 << 1;
    internal const byte RegionInFrom = 1 << 2;

    // Go: func NewValueError(tag []byte) ValueError — keeps at most 8 bytes of the subtag.
    internal static LanguageValueError NewValueError(ReadOnlySpan<byte> tag) =>
        new(Encoding.Latin1.GetString(tag.Length > 8 ? tag[..8] : tag));

    // Go: func findIndex(idx tag.Index, key []byte, form string) (index int, err error)
    private static (int index, Exception? err) FindIndex(ReadOnlySpan<byte> idx, Span<byte> key, string form)
    {
        if (!TagIndex.FixCase(form, key))
        {
            return (0, ErrSyntax);
        }
        int i = TagIndex.Index(idx, key);
        if (i == -1)
        {
            return (0, NewValueError(key));
        }
        return (i, null);
    }

    // Go: func searchUint(imap []uint16, key uint16) int — sort.Search for the first element >= key.
    private static int SearchFromTo(FromTo[] m, ushort key)
    {
        int lo = 0, hi = m.Length;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (m[h].From < key)
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        return lo;
    }

    // ---- Language ----

    // Go: func getLangID(s []byte) (Language, error) — s is modified in place (case is normalized).
    internal static (ushort id, Exception? err) GetLangID(Span<byte> s)
    {
        if (s.Length == 2)
        {
            return GetLangISO2(s);
        }
        return GetLangISO3(s);
    }

    // Go: func (id Language) Canonicalize() (Language, AliasType) = normLang(id)
    internal static (ushort id, AliasType type) NormLang(ushort id)
    {
        FromTo[] m = LangTables.AliasMap;
        int k = SearchFromTo(m, id);
        if (k < m.Length && m[k].From == id)
        {
            return (m[k].To, (AliasType)LangTables.AliasTypes[k]);
        }
        return (id, AliasType.Unknown);
    }

    // Go: func getLangISO2(s []byte) (Language, error)
    private static (ushort id, Exception? err) GetLangISO2(Span<byte> s)
    {
        if (!TagIndex.FixCase("zz", s))
        {
            return (0, ErrSyntax);
        }
        int i = TagIndex.Index(LangTables.Lang, s);
        if (i != -1 && TagIndex.Elem(LangTables.Lang, i)[3] != 0)
        {
            return ((ushort)i, null);
        }
        return (0, NewValueError(s));
    }

    private const uint Base = 'z' - 'a' + 1;

    // Go: func strToInt(s []byte) uint
    private static uint StrToInt(ReadOnlySpan<byte> s)
    {
        uint v = 0;
        for (int i = 0; i < s.Length; i++)
        {
            v *= Base;
            v += (uint)(byte)(s[i] - 'a');
        }
        return v;
    }

    // Go: func intToStr(v uint, s []byte)
    private static void IntToStr(uint v, Span<byte> s)
    {
        for (int i = s.Length - 1; i >= 0; i--)
        {
            s[i] = (byte)(v % Base + 'a');
            v /= Base;
        }
    }

    // Go: func getLangISO3(s []byte) (Language, error)
    private static (ushort id, Exception? err) GetLangISO3(Span<byte> s)
    {
        if (TagIndex.FixCase("und", s))
        {
            ReadOnlySpan<byte> lang = LangTables.Lang;
            // first try to match canonical 3-letter entries
            for (int i = TagIndex.Index(lang, s[..2]); i != -1; i = TagIndex.Next(lang, s[..2], i))
            {
                ReadOnlySpan<byte> e = TagIndex.Elem(lang, i);
                if (e[3] == 0 && e[2] == s[2])
                {
                    // We treat "und" as special and always translate it to "unspecified". Note that ZZ and Zzzz
                    // are private use and are not treated as unspecified by default.
                    ushort id = (ushort)i;
                    if (id == LangTables.NonCanonicalUnd)
                    {
                        return (0, null);
                    }
                    return (id, null);
                }
            }
            int a = TagIndex.Index(LangTables.AltLangISO3, s);
            if (a != -1)
            {
                return (LangTables.AltLangIndex[TagIndex.Elem(LangTables.AltLangISO3, a)[3]], null);
            }
            uint n = StrToInt(s);
            if ((LangTables.LangNoIndex[(int)(n / 8)] & (1 << (int)(n % 8))) != 0)
            {
                return ((ushort)(n + LangTables.LangNoIndexOffset), null);
            }
            // Check for non-canonical uses of ISO3.
            for (int i = TagIndex.Index(lang, s[..1]); i != -1; i = TagIndex.Next(lang, s[..1], i))
            {
                ReadOnlySpan<byte> e = TagIndex.Elem(lang, i);
                if (e[2] == s[1] && e[3] == s[2])
                {
                    return ((ushort)i, null);
                }
            }
            return (0, NewValueError(s));
        }
        return (0, ErrSyntax);
    }

    // Go: func (b Language) String() string — the BCP 47 representation of the langID.
    internal static string LanguageString(ushort b)
    {
        if (b == 0)
        {
            return "und";
        }
        if (b >= LangTables.LangNoIndexOffset)
        {
            Span<byte> buf = stackalloc byte[3];
            IntToStr((uint)(b - LangTables.LangNoIndexOffset), buf);
            return Encoding.ASCII.GetString(buf);
        }
        ReadOnlySpan<byte> l = TagIndex.Elem(LangTables.Lang, b);
        if (l[3] == 0)
        {
            return Encoding.ASCII.GetString(l[..3]);
        }
        return Encoding.ASCII.GetString(l[..2]);
    }

    // Go: func (b Language) SuppressScript() Script
    internal static ushort SuppressScript(ushort b)
    {
        if (b < LangTables.LangNoIndexOffset)
        {
            return LangTables.SuppressScript[b];
        }
        return 0;
    }

    // ---- Region ----

    // Go: func getRegionID(s []byte) (Region, error)
    internal static (ushort id, Exception? err) GetRegionID(Span<byte> s)
    {
        if (s.Length == 3)
        {
            if (IsAlpha(s[0]))
            {
                return GetRegionISO3(s);
            }
            // strconv.ParseUint(string(s), 10, 10): three ASCII digits (always below 1<<10).
            if (s[0] is >= (byte)'0' and <= (byte)'9' && s[1] is >= (byte)'0' and <= (byte)'9' && s[2] is >= (byte)'0' and <= (byte)'9')
            {
                return GetRegionM49((s[0] - '0') * 100 + (s[1] - '0') * 10 + (s[2] - '0'));
            }
        }
        return GetRegionISO2(s);
    }

    // Go: func getRegionISO2(s []byte) (Region, error)
    private static (ushort id, Exception? err) GetRegionISO2(Span<byte> s)
    {
        (int i, Exception? err) = FindIndex(LangTables.RegionISO, s, "ZZ");
        if (err is not null)
        {
            return (0, err);
        }
        return ((ushort)(i + LangTables.IsoRegionOffset), null);
    }

    // Go: func getRegionISO3(s []byte) (Region, error)
    private static (ushort id, Exception? err) GetRegionISO3(Span<byte> s)
    {
        if (TagIndex.FixCase("ZZZ", s))
        {
            ReadOnlySpan<byte> regionISO = LangTables.RegionISO;
            for (int i = TagIndex.Index(regionISO, s[..1]); i != -1; i = TagIndex.Next(regionISO, s[..1], i))
            {
                ReadOnlySpan<byte> e = TagIndex.Elem(regionISO, i);
                if (e[2] == s[1] && e[3] == s[2])
                {
                    return ((ushort)(i + LangTables.IsoRegionOffset), null);
                }
            }
            string alt = LangTables.AltRegionISO3;
            for (int i = 0; i < alt.Length; i += 3)
            {
                if (alt[i] == s[0] && alt[i + 1] == s[1] && alt[i + 2] == s[2])
                {
                    return (LangTables.AltRegionIDs[i / 3], null);
                }
            }
            return (0, NewValueError(s));
        }
        return (0, ErrSyntax);
    }

    // Go: func getRegionM49(n int) (Region, error)
    internal static (ushort id, Exception? err) GetRegionM49(int n)
    {
        if (0 < n && n <= 999)
        {
            const int searchBits = 7;
            const int regionBits = 9;
            const int regionMask = (1 << regionBits) - 1;
            int idx = n >> searchBits;
            ReadOnlySpan<ushort> fromM49 = LangTables.FromM49;
            int lo0 = LangTables.M49Index[idx];
            ReadOnlySpan<ushort> buf = fromM49[lo0..LangTables.M49Index[idx + 1]];
            ushort val = (ushort)(n << regionBits); // we rely on bits shifting out
            int lo = 0, hi = buf.Length;
            while (lo < hi)
            {
                int h = (int)((uint)(lo + hi) >> 1);
                if (buf[h] < val)
                {
                    lo = h + 1;
                }
                else
                {
                    hi = h;
                }
            }
            ushort r = fromM49[lo0 + lo];
            if ((r & ~regionMask) == val)
            {
                return ((ushort)(r & regionMask), null);
            }
        }
        // Go writes n into a copy of the error's buffer, so the ValueError carries an empty subtag.
        return (0, new LanguageValueError(""));
    }

    // Go: func normRegion(r Region) Region — a region if r is deprecated or 0 otherwise.
    private static ushort NormRegion(ushort r)
    {
        FromTo[] m = LangTables.RegionOldMap;
        int k = SearchFromTo(m, r);
        if (k < m.Length && m[k].From == r)
        {
            return m[k].To;
        }
        return 0;
    }

    // Go: func (r Region) Canonicalize() Region
    internal static ushort RegionCanonicalize(ushort r)
    {
        ushort cr = NormRegion(r);
        if (cr != 0)
        {
            return cr;
        }
        return r;
    }

    // Go: func (r Region) String() string — "ZZ" for an unspecified region.
    internal static string RegionString(ushort r)
    {
        if (r < LangTables.IsoRegionOffset)
        {
            if (r == 0)
            {
                return "ZZ";
            }
            return RegionM49(r).ToString("000", CultureInfo.InvariantCulture);
        }
        r -= LangTables.IsoRegionOffset;
        return Encoding.ASCII.GetString(TagIndex.Elem(LangTables.RegionISO, r)[..2]);
    }

    // Go: func (r Region) M49() int
    internal static int RegionM49(ushort r) => LangTables.M49[r];

    // Go: func (r Region) Contains(c Region) bool — whether c is contained by r (true if c == r).
    internal static bool RegionContains(ushort r, ushort c)
    {
        if (r == c)
        {
            return true;
        }
        byte g = LangTables.RegionInclusion[r];
        if (g >= LangTables.NRegionGroups)
        {
            return false;
        }
        ulong m = LangTables.RegionContainment[g];

        byte d = LangTables.RegionInclusion[c];
        ulong b = LangTables.RegionInclusionBits[d];

        // A contained country may belong to multiple disjoint groups. Matching any of these indicates
        // containment. If the contained region is a group, it must strictly be a subset.
        if (d >= LangTables.NRegionGroups)
        {
            return (b & m) != 0;
        }
        return (b & ~m) == 0;
    }

    // ---- Script ----

    // Go: func getScriptID(idx tag.Index, s []byte) (Script, error)
    internal static (ushort id, Exception? err) GetScriptID(ReadOnlySpan<byte> idx, Span<byte> s)
    {
        (int i, Exception? err) = FindIndex(idx, s, "Zzzz");
        return ((ushort)i, err);
    }

    // Go: func (s Script) String() string — "Zzzz" for an unspecified script.
    internal static string ScriptString(ushort s)
    {
        if (s == 0)
        {
            return "Zzzz";
        }
        return Encoding.ASCII.GetString(TagIndex.Elem(LangTables.Script, s));
    }

    // ---- grandfathered tags ----

    // Go: maxAltTaglen = len("en-US-POSIX")
    internal const int MaxAltTaglen = 11;

    // Go: grandfatheredMap — legacy and grandfathered tags to their base language, or (negative) to an index into
    // altTags. The keys are the 11-byte arrays of Go, NUL padded.
    private static readonly Dictionary<string, short> GrandfatheredMap = BuildGrandfatheredMap();

    private static Dictionary<string, short> BuildGrandfatheredMap()
    {
        (string key, short value)[] entries =
        [
            ("art-lojban", (short)LangTables.Lang_jbo),
            ("i-ami", (short)LangTables.Lang_ami),
            ("i-bnn", (short)LangTables.Lang_bnn),
            ("i-hak", (short)LangTables.Lang_hak),
            ("i-klingon", (short)LangTables.Lang_tlh),
            ("i-lux", (short)LangTables.Lang_lb),
            ("i-navajo", (short)LangTables.Lang_nv),
            ("i-pwn", (short)LangTables.Lang_pwn),
            ("i-tao", (short)LangTables.Lang_tao),
            ("i-tay", (short)LangTables.Lang_tay),
            ("i-tsu", (short)LangTables.Lang_tsu),
            ("no-bok", (short)LangTables.Lang_nb),
            ("no-nyn", (short)LangTables.Lang_nn),
            ("sgn-be-fr", (short)LangTables.Lang_sfb),
            ("sgn-be-nl", (short)LangTables.Lang_vgt),
            ("sgn-ch-de", (short)LangTables.Lang_sgg),
            ("zh-guoyu", (short)LangTables.Lang_cmn),
            ("zh-hakka", (short)LangTables.Lang_hak),
            ("zh-min-nan", (short)LangTables.Lang_nan),
            ("zh-xiang", (short)LangTables.Lang_hsn),

            // Grandfathered tags with no modern replacement will be converted as follows:
            ("cel-gaulish", -1),
            ("en-gb-oed", -2),
            ("i-default", -3),
            ("i-enochian", -4),
            ("i-mingo", -5),
            ("zh-min", -6),

            // CLDR-specific tag.
            ("root", 0),
            ("en-us-posix", -7),
        ];
        var map = new Dictionary<string, short>(entries.Length, StringComparer.Ordinal);
        foreach ((string key, short value) in entries)
        {
            map[key.PadRight(MaxAltTaglen, '\0')] = value;
        }
        return map;
    }

    private static ReadOnlySpan<byte> AltTagIndex => [0, 17, 31, 45, 61, 74, 86, 102];

    private const string AltTags = "xtg-x-cel-gaulishen-GB-oxendicten-x-i-defaultund-x-i-enochiansee-x-i-mingonan-x-zh-minen-US-u-va-posix";

    // Go: func grandfathered(s [maxAltTaglen]byte) (t Tag, ok bool)
    internal static (LanguageTag tag, bool ok) Grandfathered(ReadOnlySpan<byte> s)
    {
        if (GrandfatheredMap.TryGetValue(Encoding.Latin1.GetString(s), out short v))
        {
            if (v < 0)
            {
                return (LanguageTag.Make(AltTags[AltTagIndex[-v - 1]..AltTagIndex[-v]]), true);
            }
            var t = default(LanguageTag);
            t.LangID = (ushort)v;
            return (t, true);
        }
        return (default, false);
    }
}

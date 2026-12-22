// Ported from golang.org/x/text v0.44.0: internal/language/compact/language.go, internal/language/compact/compact.go
// and internal/language/compact.go.
// Copyright 2013 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file of golang.org/x/text (https://go.dev/LICENSE).
//
// The public language.Tag is a compact.Tag: a compact ID for the language, one for the regional settings, and the
// full internal Tag when the IDs do not represent it exactly. language.Parse returns makeTag(t), and every use of
// the result (String, Match) reads it back with tag(). That round trip is the identity except where the compact
// core encoding collides: GetCompactCore packs the script into 8 bits, so the IDs of the scripts Zmth, Zsye, Zsym,
// Zxxx, Zyyy and Zzzz (256..261) carry into the language bits, and e.g. "is-Zmth" reads back as "it". Only the
// round trip is ported: compact IDs that are not exact (where Make keeps the full tag) are not computed.
using System;

namespace TsSharp.XTextLanguage;

internal static class CompactUtil
{
    // Go: type CompactCoreInfo uint32 / func GetCompactCore(t Tag) (cci CompactCoreInfo, ok bool) — a compact
    // integer with the three core tags encoded.
    private static (uint cci, bool ok) GetCompactCore(LanguageTag t)
    {
        if (t.LangID > LangTables.LangNoIndexOffset)
        {
            return (0, false);
        }
        uint cci = 0;
        cci |= (uint)t.LangID << (8 + 12);
        cci |= (uint)t.ScriptID << 12;
        cci |= t.RegionID;
        return (cci, true);
    }

    // Go: func (c CompactCoreInfo) Tag() Tag
    private static LanguageTag CoreInfoTag(uint c)
    {
        LanguageTag t = default;
        t.LangID = (ushort)(c >> 20);
        t.RegionID = (ushort)(c & 0x3ff);
        t.ScriptID = (ushort)((ushort)(c >> 12) & 0xff);
        return t;
    }

    // Go: func getCoreIndex(t language.Tag) (id ID, ok bool)
    private static (int id, bool ok) GetCoreIndex(LanguageTag t)
    {
        (uint cci, bool ok) = GetCompactCore(t);
        if (!ok)
        {
            return (0, false);
        }
        ReadOnlySpan<uint> coreTags = CompactTables.CoreTags;
        int lo = 0, hi = coreTags.Length;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (!(cci <= coreTags[h]))
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        if (lo == coreTags.Length || coreTags[lo] != cci)
        {
            return (0, false);
        }
        return (lo, true);
    }

    // Go: var specialTags []language.Tag (compact.go init: MustParse of each tag of specialTagsStr).
    private static readonly LanguageTag[] SpecialTags = BuildSpecialTags();

    private static LanguageTag[] BuildSpecialTags()
    {
        string[] tags = CompactTables.SpecialTagsStr.Split(' ');
        var result = new LanguageTag[tags.Length];
        for (int i = 0; i < tags.Length; i++)
        {
            (LanguageTag t, Exception? err) = LanguageUtil.Parse(tags[i]);
            if (err is not null)
            {
                throw new InvalidOperationException(err.Message);
            }
            result[i] = t;
        }
        return result;
    }

    // Go: func (id ID) Tag() language.Tag
    private static LanguageTag IdTag(int id)
    {
        int coreLen = CompactTables.CoreTags.Length;
        if (id >= coreLen)
        {
            return SpecialTags[id - coreLen];
        }
        return CoreInfoTag(CompactTables.CoreTags[id]);
    }

    // Go: func FromTag(t language.Tag) (id ID, exact bool). The ID is only computed when exact is true; otherwise
    // Go derives a nearby ID (via Builder, Maximize or Parent) that the round trip never reads, as Make then keeps
    // the full tag.
    private static (int id, bool exact) FromTag(LanguageTag t)
    {
        bool exact = true;

        if (t.HasString())
        {
            if (t.IsPrivateUse())
            {
                // We have no entries for user-defined tags.
                return (0, false);
            }
            bool hasExtra = false;
            if (t.HasVariants())
            {
                if (t.HasExtensions())
                {
                    // Go rebuilds the tag without the extensions for the ID lookup; the result is not exact.
                    return (0, false);
                }
                hasExtra = true;
            }
            else if (t.Extension((byte)'u').ok)
            {
                // TODO: va may mean something else. Consider not considering it.
                // Strip all but the 'va' entry.
                LanguageTag old = t;
                string variant = t.TypeForKey("va");
                LanguageTag core = default;
                core.LangID = t.LangID;
                core.ScriptID = t.ScriptID;
                core.RegionID = t.RegionID;
                t = core;
                if (variant != "")
                {
                    (t, _) = t.SetTypeForKey("va", variant);
                    hasExtra = true;
                }
                exact = old == t;
            }
            else
            {
                exact = false;
            }
            if (hasExtra)
            {
                // We have some variants.
                for (int i = 0; i < SpecialTags.Length; i++)
                {
                    if (SpecialTags[i] == t)
                    {
                        return (i + CompactTables.CoreTags.Length, exact);
                    }
                }
                exact = false;
            }
        }
        if (!exact)
        {
            return (0, false);
        }
        (int x, bool ok) = GetCoreIndex(t);
        if (ok)
        {
            return (x, exact);
        }
        return (0, false);
    }

    /// <summary>
    /// Go: <c>(*Tag).tag(makeTag(t))</c> of golang.org/x/text/language, i.e. <c>compact.Make(t).Tag()</c>: the
    /// internal tag that a public language.Tag built from t represents.
    /// </summary>
    internal static LanguageTag RoundTrip(LanguageTag t)
    {
        // Go: func Make(t language.Tag) (tag Tag)
        string region = t.TypeForKey("rg");
        if (region.Length == 6 && region[2..] == "zzzz")
        {
            (ushort r, Exception? err) = ParseRegion(region[..2]);
            if (err is null)
            {
                LanguageTag tFull = t;
                (t, _) = t.SetTypeForKey("rg", "");
                // TODO: should we not consider "va" for the language tag?
                (int language, bool exact1) = FromTag(t);
                t.RegionID = r;
                (int locale, bool exact2) = FromTag(t);
                if (!exact1 || !exact2)
                {
                    return tFull;
                }
                // Go: func (t Tag) Tag() language.Tag, with full == nil.
                LanguageTag tag = IdTag(language);
                if (language != locale)
                {
                    LanguageTag loc = IdTag(locale);
                    (tag, _) = tag.SetTypeForKey("rg", LanguageUtil.RegionString(loc.RegionID).ToLowerInvariant() + "zzzz");
                }
                return tag;
            }
        }
        (int lang, bool ok) = FromTag(t);
        if (!ok)
        {
            return t;
        }
        return IdTag(lang);
    }

    // Go: func ParseRegion(s string) (r Region, err error) (internal/language/language.go)
    private static (ushort region, Exception? err) ParseRegion(string s)
    {
        if (s.Length < 2 || 3 < s.Length)
        {
            return (0, LanguageUtil.ErrSyntax);
        }
        try
        {
            byte[] buf = System.Text.Encoding.UTF8.GetBytes(s);
            return LanguageUtil.GetRegionID(buf);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
        {
            return (0, LanguageUtil.ErrSyntax);
        }
    }
}

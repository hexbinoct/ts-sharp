// Ported from golang.org/x/text v0.44.0: language/match.go, language/parse.go (Parse) and language/language.go
// (CanonType, canonicalize, Confidence, Tag.Script).
// Copyright 2013 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file of golang.org/x/text (https://go.dev/LICENSE).
//
// The public language.Tag is compact.Tag; Parse applies its round trip (CompactUtil.RoundTrip) and the rest of the
// port works on the resulting internal LanguageTag. Matcher.Match returns the index and confidence, which is all tsgo uses; the matched tag
// itself (with -u-rg- and the extensions of the desired tag copied in) is not computed.
using System;
using System.Collections.Generic;

namespace TsSharp.XTextLanguage;

// Go: type CanonType int
[Flags]
internal enum CanonType
{
    // Replace deprecated base languages with their preferred replacements.
    DeprecatedBase = 1 << 0,
    // Replace deprecated scripts with their preferred replacements.
    DeprecatedScript = 1 << 1,
    // Replace deprecated regions with their preferred replacements.
    DeprecatedRegion = 1 << 2,
    // Remove redundant scripts.
    SuppressScript = 1 << 3,
    // Normalize legacy encodings. This includes legacy languages defined in CLDR as well as bibliographic codes
    // defined in ISO-639.
    Legacy = 1 << 4,
    // Map the dominant language of a macro language group to the macro language subtag. For example cmn -> zh.
    Macro = 1 << 5,
    // The CLDR flag should be used if full compatibility with CLDR is required.
    CLDR = 1 << 6,

    // Raw can be used to Compose or Parse without Canonicalization.
    Raw = 0,

    // Replace all deprecated tags with their preferred replacements.
    Deprecated = DeprecatedBase | DeprecatedScript | DeprecatedRegion,

    // All canonicalizations recommended by BCP 47.
    BCP47 = Deprecated | SuppressScript,

    // All canonicalizations.
    All = BCP47 | Legacy | Macro,

    // Default is the canonicalization used by Parse, Make and Compose.
    Default = Deprecated | Legacy,

    CanonLang = DeprecatedBase | Legacy | Macro,
}

// Go: type Confidence int
internal enum Confidence
{
    No = 0, // full confidence that there was no match
    Low = 1, // most likely value picked out of a set of alternatives
    High = 2, // value is generally assumed to be the correct match
    Exact = 3, // exact match or explicitly specified value
}

/// <summary>Package-level functions of golang.org/x/text/language.</summary>
internal static class LanguagePkg
{
    // Go (language/tables.go): language, script and region IDs.
    private const ushort _mo = MatchTables.Lang_mo;
    private const ushort _nb = MatchTables.Lang_nb;
    private const ushort _no = MatchTables.Lang_no;
    private const ushort _sh = MatchTables.Lang_sh;
    private const ushort _Latn = MatchTables.Script_Latn;
    private const ushort _Qaai = MatchTables.Script_Qaai;
    private const ushort _Zinh = MatchTables.Script_Zinh;
    private const ushort _Zzzz = MatchTables.Script_Zzzz;
    private const ushort _MD = MatchTables.Region_MD;

    /// <summary>
    /// Go: <c>func Parse(s string) (t Tag, err error)</c> = <c>Default.Parse(s)</c>: parses the BCP 47 string and
    /// canonicalizes the result with the Default canonicalization. On error it returns any part of the tag that
    /// could be parsed, uncanonicalized.
    /// </summary>
    internal static (LanguageTag tag, Exception? err) Parse(string s) => Parse(CanonType.Default, s);

    // Go: func (c CanonType) Parse(s string) (t Tag, err error)
    internal static (LanguageTag tag, Exception? err) Parse(CanonType c, string s)
    {
        // Go's result is makeTag(tt), a compact.Tag; CompactUtil.RoundTrip gives the internal tag it stands for.
        (LanguageTag tt, Exception? err) = LanguageUtil.Parse(s);
        if (err is not null)
        {
            return (CompactUtil.RoundTrip(tt), err);
        }
        (tt, bool changed) = Canonicalize(c, tt);
        if (changed)
        {
            tt.RemakeString();
        }
        return (CompactUtil.RoundTrip(tt), null);
    }

    // Go: func canonicalize(c CanonType, t language.Tag) (language.Tag, bool) — the canonicalized equivalent of the
    // tag and whether there was any change.
    internal static (LanguageTag tag, bool changed) Canonicalize(CanonType c, LanguageTag t)
    {
        if (c == CanonType.Raw)
        {
            return (t, false);
        }
        bool changed = false;
        if ((c & CanonType.SuppressScript) != 0)
        {
            if (LanguageUtil.SuppressScript(t.LangID) == t.ScriptID)
            {
                t.ScriptID = 0;
                changed = true;
            }
        }
        if ((c & CanonType.CanonLang) != 0)
        {
            while (true)
            {
                (ushort l, AliasType aliasType) = LanguageUtil.NormLang(t.LangID);
                if (l != t.LangID)
                {
                    switch (aliasType)
                    {
                        case AliasType.Legacy:
                            if ((c & CanonType.Legacy) != 0)
                            {
                                if (t.LangID == _sh && t.ScriptID == 0)
                                {
                                    t.ScriptID = _Latn;
                                }
                                t.LangID = l;
                                changed = true;
                            }
                            break;
                        case AliasType.Macro:
                            if ((c & CanonType.Macro) != 0)
                            {
                                // We deviate here from CLDR. The mapping "nb" -> "no" qualifies as a typical Macro
                                // language mapping. However, for legacy reasons, CLDR maps "no", the macro language
                                // code for Norwegian, to the dominant variant "nb".
                                if ((c & CanonType.CLDR) == 0 || t.LangID != _nb)
                                {
                                    changed = true;
                                    t.LangID = l;
                                }
                            }
                            break;
                        case AliasType.Deprecated:
                            if ((c & CanonType.DeprecatedBase) != 0)
                            {
                                if (t.LangID == _mo && t.RegionID == 0)
                                {
                                    t.RegionID = _MD;
                                }
                                t.LangID = l;
                                changed = true;
                                // Other canonicalization types may still apply.
                                continue;
                            }
                            break;
                    }
                }
                else if ((c & CanonType.Legacy) != 0 && t.LangID == _no && (c & CanonType.CLDR) != 0)
                {
                    t.LangID = _nb;
                    changed = true;
                }
                break;
            }
        }
        if ((c & CanonType.DeprecatedScript) != 0)
        {
            if (t.ScriptID == _Qaai)
            {
                changed = true;
                t.ScriptID = _Zinh;
            }
        }
        if ((c & CanonType.DeprecatedRegion) != 0)
        {
            ushort r = LanguageUtil.RegionCanonicalize(t.RegionID);
            if (r != t.RegionID)
            {
                changed = true;
                t.RegionID = r;
            }
        }
        return (t, changed);
    }

    // Go: func (t Tag) Script() (Script, Confidence) — the script for the language, inferred if not specified.
    internal static (ushort script, Confidence confidence) Script(LanguageTag tt)
    {
        ushort scr = tt.ScriptID;
        if (scr != 0)
        {
            return (scr, Confidence.Exact);
        }
        ushort sc = _Zzzz;
        Confidence c = Confidence.No;
        scr = LanguageUtil.SuppressScript(tt.LangID);
        if (scr != 0)
        {
            // Note: it is not always the case that a language with a suppress script value is only written in one
            // script (e.g. kk, ms, pa).
            if (tt.RegionID == 0)
            {
                return (scr, Confidence.High);
            }
            sc = scr;
            c = Confidence.High;
        }
        (LanguageTag tag, Exception? err) = tt.Maximize();
        if (err is null)
        {
            if (tag.ScriptID != sc)
            {
                sc = tag.ScriptID;
                c = Confidence.Low;
            }
        }
        else
        {
            (tt, _) = Canonicalize(CanonType.Deprecated | CanonType.Macro, tt);
            (tag, err) = tt.Maximize();
            if (err is null && tag.ScriptID != sc)
            {
                sc = tag.ScriptID;
                c = Confidence.Low;
            }
        }
        return (sc, c);
    }
}

/// <summary>
/// Go: <c>language.Matcher</c> as built by <c>language.NewMatcher</c> (the unexported <c>matcher</c> type): matches a
/// list of preferred tags against the supported tags based on written intelligibility, closeness of dialect,
/// equivalence of subtags and various other rules. The first supported tag is the default.
/// </summary>
internal sealed class Matcher
{
    // Go: type haveTag struct — a supported Tag and its maximized script and region.
    private sealed class HaveTag
    {
        internal LanguageTag Tag;
        // index of this tag in the original list of supported tags.
        internal int Index;
        // conf is the maximum confidence that can result from matching this haveTag. When conf < Exact this means
        // it was inserted after applying a CLDR equivalence rule.
        internal Confidence Conf;
        // Maximized region and script.
        internal ushort MaxRegion;
        internal ushort MaxScript;
        // altScript may be checked as an alternative match to maxScript. If altScript matches, the confidence level
        // for this match is Low.
        internal ushort AltScript;
        // nextMax is the index of the next haveTag with the same maximized tags.
        internal ushort NextMax;

        internal HaveTag Copy() => (HaveTag)MemberwiseClone();
    }

    // Go: type matchHeader struct — the lists of tags for exact matches and matches based on maximized and
    // canonicalized tags for a given language.
    private sealed class MatchHeader
    {
        internal readonly List<HaveTag> HaveTags = [];
        internal bool Original;

        // Go: func (h *matchHeader) addIfNew(n haveTag, exact bool) — adds a haveTag to the list of tags only if it
        // is a unique tag. Tags that have the same maximized values are linked by index.
        internal void AddIfNew(HaveTag n, bool exact)
        {
            Original = Original || exact;
            // Don't add new exact matches.
            foreach (HaveTag v in HaveTags)
            {
                if (EqualsRest(v.Tag, n.Tag))
                {
                    return;
                }
            }
            // Allow duplicate maximized tags, but create a linked list to allow quickly comparing the equivalents
            // and bail out.
            for (int i = 0; i < HaveTags.Count; i++)
            {
                HaveTag v = HaveTags[i];
                if (v.MaxScript == n.MaxScript && v.MaxRegion == n.MaxRegion &&
                    v.Tag.VariantOrPrivateUseTags() == n.Tag.VariantOrPrivateUseTags())
                {
                    while (HaveTags[i].NextMax != 0)
                    {
                        i = HaveTags[i].NextMax;
                    }
                    HaveTags[i].NextMax = (ushort)HaveTags.Count;
                    break;
                }
            }
            HaveTags.Add(n);
        }
    }

    private readonly HaveTag _default;
    private readonly List<HaveTag> _supported = [];
    private readonly Dictionary<ushort, MatchHeader> _index = [];
    private readonly bool _preferSameScript = true;

    // Go: var notEquivalent []language.Language (computed in match.go's init) — languages for which
    // canonicalization may alter the script or region.
    private static readonly HashSet<ushort> NotEquivalent = BuildNotEquivalent();

    private static HashSet<ushort> BuildNotEquivalent()
    {
        var result = new HashSet<ushort>();
        foreach (FromTo lm in LangTables.AliasMap)
        {
            LanguageTag tag = default;
            tag.LangID = lm.From;
            (tag, _) = LanguagePkg.Canonicalize(CanonType.All, tag);
            if (tag.ScriptID != 0 || tag.RegionID != 0)
            {
                result.Add(lm.From);
            }
        }
        return result;
    }

    // Go: func makeHaveTag(tag language.Tag, index int) (haveTag, language.Language)
    private static (HaveTag have, ushort lang) MakeHaveTag(LanguageTag tag, int index)
    {
        LanguageTag max = tag;
        if (tag.LangID != 0 || tag.RegionID != 0 || tag.ScriptID != 0)
        {
            (max, _) = LanguagePkg.Canonicalize(CanonType.All, max);
            (max, _) = max.Maximize();
            max.RemakeString();
        }
        var have = new HaveTag
        {
            Tag = tag,
            Index = index,
            Conf = Confidence.Exact,
            MaxRegion = max.RegionID,
            MaxScript = max.ScriptID,
            AltScript = AltScriptFor(max.LangID, max.ScriptID),
            NextMax = 0,
        };
        return (have, max.LangID);
    }

    // Go: func altScript(l language.Language, s language.Script) language.Script — an alternative script that may
    // match the given script with a low confidence.
    private static ushort AltScriptFor(ushort l, ushort s)
    {
        foreach (ScriptIntelligibility alt in MatchTables.MatchScript)
        {
            // TODO: also match cases where language is not the same.
            if ((alt.WantLang == l || alt.HaveLang == l) && alt.HaveScript == s)
            {
                return alt.WantScript;
            }
        }
        return 0;
    }

    // Go: func (m *matcher) header(l language.Language) *matchHeader — creates one if it doesn't already exist.
    private MatchHeader Header(ushort l)
    {
        if (_index.TryGetValue(l, out MatchHeader? h))
        {
            return h;
        }
        h = new MatchHeader();
        _index[l] = h;
        return h;
    }

    // Go: func toConf(d uint8) Confidence
    private static Confidence ToConf(byte d)
    {
        if (d <= 10)
        {
            return Confidence.High;
        }
        if (d < 30)
        {
            return Confidence.Low;
        }
        return Confidence.No;
    }

    /// <summary>
    /// Go: <c>func NewMatcher(t []Tag, options ...MatchOption) Matcher</c> (newMatcher) — builds an index for the
    /// given supported tags and expands it by considering various equivalence classes for a given tag.
    /// </summary>
    internal Matcher(ReadOnlySpan<LanguageTag> supported)
    {
        if (supported.Length == 0)
        {
            _default = new HaveTag();
            return;
        }
        // Add supported languages to the index. Add exact matches first to give them precedence.
        for (int i = 0; i < supported.Length; i++)
        {
            LanguageTag tt = supported[i];
            (HaveTag pair, _) = MakeHaveTag(tt, i);
            Header(tt.LangID).AddIfNew(pair.Copy(), true);
            _supported.Add(pair);
        }
        _default = Header(supported[0].LangID).HaveTags[0];
        // Keep these in two different loops to support the case that two equivalent languages are distinguished,
        // such as iw and he.
        for (int i = 0; i < supported.Length; i++)
        {
            LanguageTag tt = supported[i];
            (HaveTag pair, ushort max) = MakeHaveTag(tt, i);
            if (max != tt.LangID)
            {
                Header(max).AddIfNew(pair, true);
            }
        }

        // Add entries for languages with mutual intelligibility as defined by CLDR's languageMatch data.
        foreach (MutualIntelligibility ml in MatchTables.MatchLang)
        {
            Update(ml.Want, ml.Have, ToConf(ml.Distance));
            if (!ml.Oneway)
            {
                Update(ml.Have, ml.Want, ToConf(ml.Distance));
            }
        }

        // Add entries for possible canonicalizations. This is an optimization to ensure that only one map lookup
        // needs to be done at runtime per desired tag. First we match deprecated equivalents. If they are perfect
        // equivalents (their canonicalization simply substitutes a different language code, but nothing else), the
        // match confidence is Exact, otherwise it is High.
        FromTo[] aliasMap = LangTables.AliasMap;
        for (int i = 0; i < aliasMap.Length; i++)
        {
            FromTo lm = aliasMap[i];
            // If deprecated codes match and there is no fiddling with the script or region, we consider it an exact
            // match.
            Confidence conf = Confidence.Exact;
            if ((AliasType)LangTables.AliasTypes[i] != AliasType.Macro)
            {
                if (!IsExactEquivalent(lm.From))
                {
                    conf = Confidence.High;
                }
                Update(lm.To, lm.From, conf);
            }
            Update(lm.From, lm.To, conf);
        }
    }

    // Go: the update closure of newMatcher — adds indexes in the map for equivalent languages. It only adds entries
    // to original indexes, thus not computing any transitive relations.
    private void Update(ushort want, ushort have, Confidence conf)
    {
        if (_index.TryGetValue(have, out MatchHeader? hh))
        {
            if (!hh.Original)
            {
                return;
            }
            MatchHeader hw = Header(want);
            // Go ranges over hh.haveTags as evaluated once; when want == have the appended tags are not visited.
            int count = hh.HaveTags.Count;
            for (int i = 0; i < count; i++)
            {
                HaveTag v = hh.HaveTags[i].Copy();
                if (conf < v.Conf)
                {
                    v.Conf = conf;
                }
                v.NextMax = 0; // this value needs to be recomputed
                if (v.AltScript != 0)
                {
                    v.AltScript = AltScriptFor(want, v.MaxScript);
                }
                hw.AddIfNew(v, conf == Confidence.Exact && hh.Original);
            }
        }
    }

    // Go: func isExactEquivalent(l language.Language) bool — whether canonicalizing the language will not alter the
    // script or region of a tag.
    private static bool IsExactEquivalent(ushort l) => !NotEquivalent.Contains(l);

    /// <summary>
    /// Go: <c>func (m *matcher) Match(want ...Tag) (t Tag, index int, c Confidence)</c> — the best match for any of the
    /// given tags, as the index of the supported tag and a confidence score. Without a match the index is that of the
    /// default (or, with PreferSameScript, of the first supported tag with the script of a desired tag) and the
    /// confidence is No.
    /// </summary>
    internal (int index, Confidence confidence) Match(params ReadOnlySpan<LanguageTag> want)
    {
        int index = 0;
        (HaveTag? match, _, Confidence c) = GetBest(want);
        if (match is not null)
        {
            index = match.Index;
        }
        else
        {
            // TODO: this should be an option
            index = 0; // Go: tt = m.default_.tag; index stays 0.
            _ = _default;
            if (_preferSameScript)
            {
                foreach (LanguageTag w in want)
                {
                    (ushort script, _) = LanguagePkg.Script(w);
                    if (script == 0)
                    {
                        // Don't do anything if there is no script, such as with private subtags.
                        continue;
                    }
                    bool found = false;
                    for (int i = 0; i < _supported.Count; i++)
                    {
                        if (script == _supported[i].MaxScript)
                        {
                            index = i;
                            found = true;
                            break;
                        }
                    }
                    if (found)
                    {
                        break;
                    }
                }
            }
        }
        return (index, c);
    }

    // Go: func (m *matcher) getBest(want ...Tag) (got *haveTag, orig language.Tag, c Confidence) — the best matching
    // tag in m for any of the given tags, taking into account the order of preference of the given tags.
    private (HaveTag? got, LanguageTag orig, Confidence c) GetBest(ReadOnlySpan<LanguageTag> want)
    {
        var best = new BestMatch();
        for (int i = 0; i < want.Length; i++)
        {
            LanguageTag w = want[i];
            LanguageTag max;
            // Check for exact match first.
            _index.TryGetValue(w.LangID, out MatchHeader? h);
            if (w.LangID != 0)
            {
                if (h is null)
                {
                    continue;
                }
                // Base language is defined.
                (max, _) = LanguagePkg.Canonicalize(CanonType.Legacy | CanonType.Deprecated | CanonType.Macro, w);
                // A region that is added through canonicalization is stronger than a maximized region: set it in the
                // original (e.g. mo -> ro-MD).
                if (w.RegionID != max.RegionID)
                {
                    w.RegionID = max.RegionID;
                }
                // TODO: should we do the same for scripts?
                // See test case: en, sr, nl ; sh ; sr
                (max, _) = max.Maximize();
            }
            else
            {
                // Base language is not defined.
                if (h is not null)
                {
                    foreach (HaveTag have in h.HaveTags)
                    {
                        if (EqualsRest(have.Tag, w))
                        {
                            return (have, w, Confidence.Exact);
                        }
                    }
                }
                if (w.ScriptID == 0 && w.RegionID == 0)
                {
                    // We skip all tags matching und for approximate matching, including private tags.
                    continue;
                }
                (max, _) = w.Maximize();
                if (!_index.TryGetValue(max.LangID, out h))
                {
                    continue;
                }
            }
            bool pin = true;
            foreach (LanguageTag t in want[(i + 1)..])
            {
                if (w.LangID == t.LangID)
                {
                    pin = false;
                    break;
                }
            }
            // Check for match based on maximized tag.
            for (int k = 0; k < h.HaveTags.Count; k++)
            {
                HaveTag have = h.HaveTags[k];
                best.Update(have, w, max.ScriptID, max.RegionID, pin);
                if (best.Conf == Confidence.Exact)
                {
                    while (have.NextMax != 0)
                    {
                        have = h.HaveTags[have.NextMax];
                        best.Update(have, w, max.ScriptID, max.RegionID, pin);
                    }
                    return (best.Have, best.Want, best.Conf);
                }
            }
        }
        if (best.Conf <= Confidence.No)
        {
            if (want.Length != 0)
            {
                return (null, want[0], Confidence.No);
            }
            return (null, default, Confidence.No);
        }
        return (best.Have, best.Want, best.Conf);
    }

    // Go: type bestMatch struct — accumulates the best match so far.
    private sealed class BestMatch
    {
        internal HaveTag? Have;
        internal LanguageTag Want;
        internal Confidence Conf;
        internal ushort PinnedRegion;
        internal bool PinLanguage;
        internal bool SameRegionGroup;
        // Cached results from applying tie-breaking rules.
        internal bool OrigLang;
        internal bool OrigReg;
        internal bool ParadigmReg;
        internal byte RegGroupDist;
        internal bool OrigScript;

        // Go: func (m *bestMatch) update(have *haveTag, tag language.Tag, maxScript language.Script,
        // maxRegion language.Region, pin bool) — updates the existing best match if the new pair is considered to be
        // a better match: first by the rough confidence level, then by a series of tie-breaker rules. If there is no
        // conclusive winner, it leaves the current match as the preferred match.
        internal void Update(HaveTag have, LanguageTag tag, ushort maxScript, ushort maxRegion, bool pin)
        {
            // Bail if the maximum attainable confidence is below that of the current best match.
            Confidence c = have.Conf;
            if (c < Conf)
            {
                return;
            }
            // Don't change the language once we already have found an exact match.
            if (PinLanguage && tag.LangID != Want.LangID)
            {
                return;
            }
            // Pin the region group if we are comparing tags for the same language.
            if (tag.LangID == Want.LangID && SameRegionGroup)
            {
                (_, bool sameGroup0) = RegionGroupDist(PinnedRegion, have.MaxRegion, have.MaxScript, Want.LangID);
                if (!sameGroup0)
                {
                    return;
                }
            }
            if (c == Confidence.Exact && have.MaxScript == maxScript)
            {
                // If there is another language and then another entry of this language, don't pin anything,
                // otherwise pin the language.
                PinLanguage = pin;
            }
            if (EqualsRest(have.Tag, tag))
            {
            }
            else if (have.MaxScript != maxScript)
            {
                // There is usually very little comprehension between different scripts. In a few cases there may
                // still be Low comprehension. This possibility is pre-computed and stored in have.altScript.
                if (Confidence.Low < Conf || have.AltScript != maxScript)
                {
                    return;
                }
                c = Confidence.Low;
            }
            else if (have.MaxRegion != maxRegion)
            {
                if (Confidence.High < c)
                {
                    // There is usually a small difference between languages across regions.
                    c = Confidence.High;
                }
            }

            // We store the results of the computations of the tie-breaker rules along with the best match. There is
            // no need to do the checks once we determine we have a winner, but we do still need to do the
            // tie-breaker computations. We use "beaten" to keep track if we still need to do the checks.
            bool beaten = false; // true if the new pair defeats the current one.
            if (c != Conf)
            {
                if (c < Conf)
                {
                    return;
                }
                beaten = true;
            }

            // Tie-breaker rules:
            // We prefer if the pre-maximized language was specified and identical.
            bool origLang = have.Tag.LangID == tag.LangID && tag.LangID != 0;
            if (!beaten && OrigLang != origLang)
            {
                if (OrigLang)
                {
                    return;
                }
                beaten = true;
            }

            // We prefer if the pre-maximized region was specified and identical.
            bool origReg = have.Tag.RegionID == tag.RegionID && tag.RegionID != 0;
            if (!beaten && OrigReg != origReg)
            {
                if (OrigReg)
                {
                    return;
                }
                beaten = true;
            }

            (byte regGroupDist, bool sameGroup) = RegionGroupDist(have.MaxRegion, maxRegion, maxScript, tag.LangID);
            if (!beaten && RegGroupDist != regGroupDist)
            {
                if (regGroupDist > RegGroupDist)
                {
                    return;
                }
                beaten = true;
            }

            bool paradigmReg = IsParadigmLocale(tag.LangID, have.MaxRegion);
            if (!beaten && ParadigmReg != paradigmReg)
            {
                if (!paradigmReg)
                {
                    return;
                }
                beaten = true;
            }

            // Next we prefer if the pre-maximized script was specified and identical.
            bool origScript = have.Tag.ScriptID == tag.ScriptID && tag.ScriptID != 0;
            if (!beaten && OrigScript != origScript)
            {
                if (OrigScript)
                {
                    return;
                }
                beaten = true;
            }

            // Update m to the newly found best match.
            if (beaten)
            {
                Have = have;
                Want = tag;
                Conf = c;
                PinnedRegion = maxRegion;
                SameRegionGroup = sameGroup;
                OrigLang = origLang;
                OrigReg = origReg;
                ParadigmReg = paradigmReg;
                OrigScript = origScript;
                RegGroupDist = regGroupDist;
            }
        }
    }

    // Go: func isParadigmLocale(lang language.Language, r language.Region) bool
    private static bool IsParadigmLocale(ushort lang, ushort r)
    {
        foreach (ushort[] e in MatchTables.ParadigmLocales)
        {
            if (e[0] == lang && (r == e[1] || r == e[2]))
            {
                return true;
            }
        }
        return false;
    }

    // Go: func regionGroupDist(a, b language.Region, script language.Script, lang language.Language) (dist uint8,
    // same bool) — the distance between two regions based on their CLDR grouping.
    private static (byte dist, bool same) RegionGroupDist(ushort a, ushort b, ushort script, ushort lang)
    {
        const byte defaultDistance = 4;

        uint aGroup = (uint)MatchTables.RegionToGroups[a] << 1;
        uint bGroup = (uint)MatchTables.RegionToGroups[b] << 1;
        foreach (RegionIntelligibility ri in MatchTables.MatchRegion)
        {
            if (ri.Lang == lang && (ri.Script == 0 || ri.Script == script))
            {
                uint group = 1u << (ri.Group & ~0x80);
                if ((0x80 & ri.Group) == 0)
                {
                    if ((aGroup & bGroup & group) != 0)
                    {
                        // Both regions are in the group.
                        return (ri.Distance, ri.Distance == defaultDistance);
                    }
                }
                else
                {
                    if (((aGroup | bGroup) & group) == 0)
                    {
                        // Both regions are not in the group.
                        return (ri.Distance, ri.Distance == defaultDistance);
                    }
                }
            }
        }
        return (defaultDistance, true);
    }

    // Go: func equalsRest(a, b language.Tag) bool — compares everything except the language.
    private static bool EqualsRest(LanguageTag a, LanguageTag b) =>
        // TODO: don't include extensions in this comparison. To do this efficiently, though, we should handle
        // private tags separately.
        a.ScriptID == b.ScriptID && a.RegionID == b.RegionID && a.VariantOrPrivateUseTags() == b.VariantOrPrivateUseTags();
}

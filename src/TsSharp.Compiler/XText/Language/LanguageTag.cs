// Ported from golang.org/x/text v0.44.0: internal/language/language.go, internal/language/match.go (likely
// subtags) and internal/language/common.go.
// Copyright 2013 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file of golang.org/x/text (https://go.dev/LICENSE).
//
// Only what tsgo reaches is ported: parsing (language.Parse), the likely-subtags expansion (Maximize) and the
// language.Matcher used for localized diagnostics. Not ported: Compose/Builder, Parent, SetTypeForKey and the
// display names; Go types Language, Script and Region (all uint16) are plain ushort values here.
using System;
using System.Text;

namespace TsSharp.XTextLanguage;

// Go: type AliasType int8
internal enum AliasType : sbyte
{
    Deprecated = 0,
    Macro = 1,
    Legacy = 2,
    Unknown = -1,
}

/// <summary>
/// Go: <c>language.Tag</c> of golang.org/x/text/internal/language. A BCP 47 language tag. The zero value is Und.
/// </summary>
internal struct LanguageTag : IEquatable<LanguageTag>
{
    internal ushort LangID;
    internal ushort RegionID;
    internal ushort ScriptID;
    internal byte PVariant; // offset in str, includes preceding '-'
    internal ushort PExt; // offset of first extension, includes preceding '-'

    // str is the string representation of the Tag. It will only be used if the tag has variants or extensions.
    // Go's zero string is ""; null stands for it here.
    private string? _str;

    internal string Str
    {
        readonly get => _str ?? "";
        set => _str = value;
    }

    // Go: var Und Tag
    internal static LanguageTag Und => default;

    // Go: struct equality (==).
    public readonly bool Equals(LanguageTag other) =>
        LangID == other.LangID && RegionID == other.RegionID && ScriptID == other.ScriptID &&
        PVariant == other.PVariant && PExt == other.PExt && string.Equals(Str, other.Str, StringComparison.Ordinal);

    public override readonly bool Equals(object? obj) => obj is LanguageTag other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(LangID, RegionID, ScriptID, PVariant, PExt, StringComparer.Ordinal.GetHashCode(Str));

    public static bool operator ==(LanguageTag left, LanguageTag right) => left.Equals(right);
    public static bool operator !=(LanguageTag left, LanguageTag right) => !left.Equals(right);

    // Go: func Make(s string) Tag — Parse that omits the error.
    internal static LanguageTag Make(string s) => LanguageUtil.Parse(s).tag;

    // Go: func (t Tag) equalTags(a Tag) bool — compares language, script and region subtags only.
    internal readonly bool EqualTags(LanguageTag a) => LangID == a.LangID && ScriptID == a.ScriptID && RegionID == a.RegionID;

    // Go: func (t Tag) IsRoot() bool
    internal readonly bool IsRoot()
    {
        if (PVariant < Str.Length)
        {
            return false;
        }
        return EqualTags(Und);
    }

    // Go: func (t Tag) IsPrivateUse() bool — whether the Tag consists solely of a private use tag.
    internal readonly bool IsPrivateUse() => Str != "" && PVariant == 0;

    // Go: func (t *Tag) RemakeString() — updates str in case lang, script or region changed.
    internal void RemakeString()
    {
        if (Str == "")
        {
            return;
        }
        string extra = Str[PVariant..];
        if (PVariant > 0)
        {
            extra = extra[1..];
        }
        if (EqualTags(Und) && extra.StartsWith("x-", StringComparison.Ordinal))
        {
            Str = extra;
            PVariant = 0;
            PExt = 0;
            return;
        }
        var b = new StringBuilder(32);
        GenCoreBytes(b);
        if (extra != "")
        {
            int diff = b.Length - PVariant;
            b.Append('-');
            b.Append(extra);
            PVariant = (byte)(PVariant + diff);
            PExt = (ushort)(PExt + diff);
        }
        else
        {
            PVariant = (byte)b.Length;
            PExt = (ushort)b.Length;
        }
        Str = b.ToString();
    }

    // Go: func (t *Tag) genCoreBytes(buf []byte) int — writes the base language, script and region.
    internal readonly void GenCoreBytes(StringBuilder b)
    {
        b.Append(LanguageUtil.LanguageString(LangID));
        if (ScriptID != 0)
        {
            b.Append('-');
            b.Append(LanguageUtil.ScriptString(ScriptID));
        }
        if (RegionID != 0)
        {
            b.Append('-');
            b.Append(LanguageUtil.RegionString(RegionID));
        }
    }

    // Go: func (t Tag) String() string — the canonical string representation of the language tag.
    public override readonly string ToString()
    {
        if (Str != "")
        {
            return Str;
        }
        if (ScriptID == 0 && RegionID == 0)
        {
            return LanguageUtil.LanguageString(LangID);
        }
        var b = new StringBuilder(12);
        GenCoreBytes(b);
        return b.ToString();
    }

    // Go: func (t Tag) Variants() string
    internal readonly string Variants()
    {
        if (PVariant == 0)
        {
            return "";
        }
        return Str[PVariant..PExt];
    }

    // Go: func (t Tag) VariantOrPrivateUseTags() string
    internal readonly string VariantOrPrivateUseTags()
    {
        if (PExt > 0)
        {
            return Str[PVariant..PExt];
        }
        return Str[PVariant..];
    }

    // Go: func (t Tag) HasString() bool
    internal readonly bool HasString() => Str != "";

    // Go: func (t Tag) HasVariants() bool
    internal readonly bool HasVariants() => PVariant < PExt;

    // Go: func (t Tag) HasExtensions() bool
    internal readonly bool HasExtensions() => PExt < Str.Length;

    // Go: func (t Tag) Extension(x byte) (ext string, ok bool) — the extension of type x for tag t.
    internal readonly (string ext, bool ok) Extension(byte x)
    {
        string str = Str;
        for (int i = PExt; i < str.Length - 1;)
        {
            string ext;
            (i, ext) = LanguageUtil.GetExtension(str, i);
            if (ext[0] == x)
            {
                return (ext, true);
            }
        }
        return ("", false);
    }

    // Go: func (t Tag) TypeForKey(key string) string — the type associated with the given key of the Unicode locale
    // extension ('u'); the first type if there are several, "" if there is none.
    internal readonly string TypeForKey(string key)
    {
        // Go: if _, start, end, _ := t.findTypeForKey(key); end != start — "start" is the separator position.
        (_, int start, int end, _) = FindTypeForKey(key);
        if (end != start)
        {
            string s = Str[start..end];
            int p = s.IndexOf('-', StringComparison.Ordinal);
            if (p >= 0)
            {
                s = s[..p];
            }
            return s;
        }
        return "";
    }

    // Go: errPrivateUse, errInvalidArguments
    private static readonly Exception ErrPrivateUse = new InvalidOperationException("cannot set a key on a private use tag");
    private static readonly Exception ErrInvalidArguments = new ArgumentException("invalid key or type");

    // Go: func (t Tag) SetTypeForKey(key, value string) (Tag, error) — a new Tag with the key set to type, where key
    // and type are of the allowed values defined for the Unicode locale extension ('u'). An empty value removes an
    // existing pair with the same key.
    internal readonly (LanguageTag tag, Exception? err) SetTypeForKey(string key, string value)
    {
        LanguageTag t = this;
        if (t.IsPrivateUse())
        {
            return (t, ErrPrivateUse);
        }
        if (key.Length != 2)
        {
            return (t, ErrInvalidArguments);
        }

        // Remove the setting if value is "".
        if (value == "")
        {
            (int start, int sep, int end, _) = t.FindTypeForKey(key);
            if (start != sep)
            {
                string str = t.Str;
                // Remove a possible empty extension.
                if (str[start - 2] != '-')
                {
                    // has previous elements.
                }
                else if (end == str.Length || (end + 2 < str.Length && str[end + 2] == '-'))
                {
                    // end of string, end of extension
                    start -= 2;
                }
                if (start == t.PVariant && end == str.Length)
                {
                    t.Str = "";
                    t.PVariant = 0;
                    t.PExt = 0;
                }
                else
                {
                    t.Str = str[..start] + str[end..];
                }
            }
            return (t, null);
        }

        if (value.Length < 3 || value.Length > 8)
        {
            return (t, ErrInvalidArguments);
        }

        // Generate the tag string if needed.
        var core = new StringBuilder();
        int uStart = 0; // start of the -u extension.
        if (t.Str == "")
        {
            t.GenCoreBytes(core);
            core.Append('-');
            uStart = core.Length;
        }

        // Create new key-type pair and parse it to verify.
        string pair = "u-" + key + "-" + value;
        // Go: scan := makeScanner(b); if parseExtensions(&scan); scan.err != nil { ... }. For a single key-type pair
        // parseExtensions does not rewrite the buffer, so b keeps the pair as built.
        string b = pair;
        Exception? err = LanguageUtil.ParseExtensionsError(pair);
        if (err is not null)
        {
            return (t, err);
        }

        // Assemble the replacement string.
        if (t.Str == "")
        {
            t.PVariant = (byte)(uStart - 1);
            t.PExt = (ushort)(uStart - 1);
            t.Str = core.ToString() + b;
        }
        else
        {
            string s = t.Str;
            (int start, int sep, int end, bool hasExt) = t.FindTypeForKey(key);
            if (start == sep)
            {
                if (hasExt)
                {
                    b = b[2..];
                }
                t.Str = s[..sep] + "-" + b + s[end..];
            }
            else
            {
                t.Str = s[..(start + 3)] + "-" + value + s[end..];
            }
        }
        return (t, null);
    }

    // Go: func (t Tag) findTypeForKey(key string) (start, sep, end int, hasExt bool) — the start and end position
    // for the type corresponding to key or the point at which to insert the key-value pair if the type wasn't
    // found. hasExt reports whether an -u extension was present.
    private readonly (int start, int sep, int end, bool hasExt) FindTypeForKey(string key)
    {
        int p = PExt;
        string s = Str;
        if (key.Length != 2 || p == s.Length || p == 0)
        {
            return (p, p, p, false);
        }

        // Find the correct extension.
        for (p++; s[p] != 'u'; p++)
        {
            if (s[p] > 'u')
            {
                p--;
                return (p, p, p, false);
            }
            p = LanguageUtil.NextExtension(s, p);
            if (p == s.Length)
            {
                return (s.Length, s.Length, s.Length, false);
            }
        }
        // Proceed to the hyphen following the extension name.
        p++;

        // curKey is the key currently being processed.
        string curKey = "";
        int start = 0, sep = 0, end;

        // Iterate over keys until we get the end of a section.
        while (true)
        {
            end = p;
            for (p++; p < s.Length && s[p] != '-'; p++)
            {
            }
            int n = p - end - 1;
            if (n <= 2 && curKey == key)
            {
                if (sep < end)
                {
                    sep++;
                }
                return (start, sep, end, true);
            }
            switch (n)
            {
                case 0: // invalid string
                case 1: // next extension
                    return (end, end, end, true);
                case 2:
                    // next key
                    curKey = s[(end + 1)..p];
                    if (string.CompareOrdinal(curKey, key) > 0)
                    {
                        return (end, end, end, true);
                    }
                    start = end;
                    sep = p;
                    break;
            }
        }
    }

    // ---- internal/language/match.go ----

    // Go: func (t *Tag) setUndefinedLang(id Language)
    private void SetUndefinedLang(ushort id)
    {
        if (LangID == 0)
        {
            LangID = id;
        }
    }

    // Go: func (t *Tag) setUndefinedScript(id Script)
    private void SetUndefinedScript(ushort id)
    {
        if (ScriptID == 0)
        {
            ScriptID = id;
        }
    }

    // Go: func (t *Tag) setUndefinedRegion(id Region)
    private void SetUndefinedRegion(ushort id)
    {
        if (RegionID == 0 || LanguageUtil.RegionContains(RegionID, id))
        {
            RegionID = id;
        }
    }

    // Go: func specializeRegion(t *Tag) bool — attempts to specialize a group region.
    private static bool SpecializeRegion(ref LanguageTag t)
    {
        byte i = LangTables.RegionInclusion[t.RegionID];
        if (i < LangTables.NRegionGroups)
        {
            LikelyTag x = LangTables.LikelyRegionGroup[i];
            if (x.Lang == t.LangID && x.Script == t.ScriptID)
            {
                t.RegionID = x.Region;
            }
            return true;
        }
        return false;
    }

    // Go: func (t Tag) Maximize() (Tag, error) — a new tag with missing tags filled in. The error is
    // ErrMissingLikelyTagsData (non-null) when no likely-subtags data exists for the language.
    internal readonly (LanguageTag tag, Exception? err) Maximize() => AddTags(this);

    // Go: func addTags(t Tag) (Tag, error)
    private static (LanguageTag tag, Exception? err) AddTags(LanguageTag t)
    {
        // We leave private use identifiers alone.
        if (t.IsPrivateUse())
        {
            return (t, null);
        }
        if (t.ScriptID != 0 && t.RegionID != 0)
        {
            if (t.LangID != 0)
            {
                // already fully specified
                SpecializeRegion(ref t);
                return (t, null);
            }
            // Search matches for und-script-region. Note that for these cases region will never be a group so
            // there is no need to check for this.
            ReadOnlySpan<LikelyLangScript> list = LangTables.LikelyRegion.AsSpan(t.RegionID, 1);
            LikelyLangScript x0 = list[0];
            if ((x0.Flags & LanguageUtil.IsList) != 0)
            {
                list = LangTables.LikelyRegionList.AsSpan(x0.Lang, x0.Script);
            }
            foreach (LikelyLangScript x in list)
            {
                // Deviating from the spec. See match_test.go for details.
                if (x.Script == t.ScriptID)
                {
                    t.SetUndefinedLang(x.Lang);
                    return (t, null);
                }
            }
        }
        if (t.LangID != 0)
        {
            // Search matches for lang-script and lang-region, where lang != und.
            if (t.LangID < LangTables.LangNoIndexOffset)
            {
                LikelyScriptRegion x = LangTables.LikelyLang[t.LangID];
                if ((x.Flags & LanguageUtil.IsList) != 0)
                {
                    ReadOnlySpan<LikelyScriptRegion> list = LangTables.LikelyLangList.AsSpan(x.Region, x.Script);
                    if (t.ScriptID != 0)
                    {
                        foreach (LikelyScriptRegion y in list)
                        {
                            if (y.Script == t.ScriptID && (y.Flags & LanguageUtil.ScriptInFrom) != 0)
                            {
                                t.SetUndefinedRegion(y.Region);
                                return (t, null);
                            }
                        }
                    }
                    else if (t.RegionID != 0)
                    {
                        int count = 0;
                        bool goodScript = true;
                        LanguageTag tt = t;
                        foreach (LikelyScriptRegion y in list)
                        {
                            // We visit all entries for which the script was not defined, including the ones where
                            // the region was not defined. This allows for proper disambiguation within regions.
                            if ((y.Flags & LanguageUtil.ScriptInFrom) == 0 && LanguageUtil.RegionContains(t.RegionID, y.Region))
                            {
                                tt.RegionID = y.Region;
                                tt.SetUndefinedScript(y.Script);
                                goodScript = goodScript && tt.ScriptID == y.Script;
                                count++;
                            }
                        }
                        if (count == 1)
                        {
                            return (tt, null);
                        }
                        // Even if we fail to find a unique Region, we might have an unambiguous script.
                        if (goodScript)
                        {
                            t.ScriptID = tt.ScriptID;
                        }
                    }
                }
            }
        }
        else
        {
            // Search matches for und-script.
            if (t.ScriptID != 0)
            {
                LikelyLangRegion x = LangTables.LikelyScript[t.ScriptID];
                if (x.Region != 0)
                {
                    t.SetUndefinedRegion(x.Region);
                    t.SetUndefinedLang(x.Lang);
                    return (t, null);
                }
            }
            // Search matches for und-region. If und-script-region exists, it would have been found earlier.
            if (t.RegionID != 0)
            {
                byte i = LangTables.RegionInclusion[t.RegionID];
                if (i < LangTables.NRegionGroups)
                {
                    LikelyTag x = LangTables.LikelyRegionGroup[i];
                    if (x.Region != 0)
                    {
                        t.SetUndefinedLang(x.Lang);
                        t.SetUndefinedScript(x.Script);
                        t.RegionID = x.Region;
                    }
                }
                else
                {
                    LikelyLangScript x = LangTables.LikelyRegion[t.RegionID];
                    if ((x.Flags & LanguageUtil.IsList) != 0)
                    {
                        x = LangTables.LikelyRegionList[x.Lang];
                    }
                    if (x.Script != 0 && x.Flags != LanguageUtil.ScriptInFrom)
                    {
                        t.SetUndefinedLang(x.Lang);
                        t.SetUndefinedScript(x.Script);
                        return (t, null);
                    }
                }
            }
        }

        // Search matches for lang.
        if (t.LangID < LangTables.LangNoIndexOffset)
        {
            LikelyScriptRegion x = LangTables.LikelyLang[t.LangID];
            if ((x.Flags & LanguageUtil.IsList) != 0)
            {
                x = LangTables.LikelyLangList[x.Region];
            }
            if (x.Region != 0)
            {
                t.SetUndefinedScript(x.Script);
                t.SetUndefinedRegion(x.Region);
            }
            SpecializeRegion(ref t);
            if (t.LangID == 0)
            {
                t.LangID = LangTables.Lang_en; // default language
            }
            return (t, null);
        }
        return (t, LanguageUtil.ErrMissingLikelyTagsData);
    }
}

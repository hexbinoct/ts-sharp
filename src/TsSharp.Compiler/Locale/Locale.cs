// Ported from TypeScript v7.1.2: tsc/internal/locale/locale.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Namespace: Go package `locale` maps to TsSharp.Localization (NOT TsSharp.Locale), so that the struct `Locale` can be
// used unqualified inside TsSharp.* namespaces.
using System;
using System.Collections.Generic;
using System.Text;

namespace TsSharp.Localization;

/// <summary>
/// Go: <c>type Locale language.Tag</c>. Wraps a canonical BCP 47 tag string; the default value
/// (<see cref="Default"/>) is the undetermined tag (Go: the zero <c>language.Tag</c> == <c>language.Und</c>).
/// </summary>
public readonly struct Locale : IEquatable<Locale>
{
    // Canonical tag text as golang.org/x/text/language would print it; null for und (= Default).
    private readonly string? _tag;

    internal Locale(string? tag) => _tag = tag;

    // Go: var Default Locale
    public static Locale Default => default;

    /// <summary>The canonical tag text, or null for <see cref="Default"/>. For the (future) localized-message matcher.</summary>
    internal string? Tag => _tag;

    // Go: func (l Locale) String() string — "" for Default, otherwise language.Tag(l).String().
    public override string ToString() => _tag ?? "";

    public bool Equals(Locale other) => string.Equals(_tag, other._tag, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is Locale other && Equals(other);
    public override int GetHashCode() => _tag is null ? 0 : StringComparer.Ordinal.GetHashCode(_tag);
    public static bool operator ==(Locale left, Locale right) => left.Equals(right);
    public static bool operator !=(Locale left, Locale right) => !left.Equals(right);
}

public static partial class LocaleUtil
{
    // port: locale/locale.go:WithLocale/FromContext/HasLocale (needs context abstraction)

    /// <summary>
    /// Go: <c>func Parse(localeStr string) (locale Locale, ok bool)</c> = <c>language.Parse</c> (Default
    /// canonicalization). Like Go, a malformed input yields ok=false together with whatever part of the tag
    /// could be parsed (e.g. "en-" → ("en", false)); callers frequently ignore ok.
    /// </summary>
    /// <remarks>
    /// Simplified port of golang.org/x/text/language (v0.44.0) parsing, verified against it for the cases in
    /// the tests. Reproduced: '_' accepted as separator; case normalization (language/variants/extensions
    /// lower, Script title, region upper); "und"/"root" → Default; 3-letter ISO 639-2 codes of common
    /// languages → 2-letter codes; deprecated codes (iw→he, in→id, ji→yi, jw→jv, mo→ro-MD, sh→sr-Latn);
    /// lang-extlang → extlang; duplicate variants dropped; extensions sorted by singleton; malformed subtags
    /// dropped with ok=false; a few grandfathered tags.
    /// DIVERGENCE (simplified): subtags are not validated against the IANA registry (x/text rejects unknown
    /// languages/scripts/regions/variants with a ValueError and drops them), variants are not reordered by
    /// registry index, numeric regions are not mapped (x/text: "en-840" → "en-US"), -u extension keys are not
    /// sorted, and legacy forms like "en-US-POSIX" are not rewritten. These only affect unusual tags.
    /// </remarks>
    public static (Locale locale, bool ok) Parse(string localeStr)
    {
        if (localeStr.Length == 0)
        {
            return (Locale.Default, false);
        }

        // Lower-case and normalize separators first (as x/text does for the grandfathered lookup).
        var sb = new StringBuilder(localeStr.Length);
        foreach (char c in localeStr)
        {
            sb.Append(c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c == '_' ? '-' : c);
        }
        string lower = sb.ToString();
        if (Grandfathered.TryGetValue(lower, out string? gf))
        {
            return (gf.Length == 0 ? Locale.Default : new Locale(gf), true);
        }

        // Scanner: tokens separated by '-'; tokens that are empty, longer than 8 or not ASCII alphanumeric
        // are removed and set a syntax error.
        bool ok = true;
        var tokens = new List<string>();
        foreach (string token in lower.Split('-'))
        {
            if (token.Length < 1 || token.Length > 8 || !IsAlphaNum(token))
            {
                ok = false;
                continue;
            }
            tokens.Add(token);
        }

        if (tokens.Count == 0)
        {
            return (Locale.Default, false);
        }

        int i = 0;
        string language;
        string? script = null;
        string? region = null;
        var variants = new List<string>();
        var extensions = new List<string>();
        string? privateUse = null;

        string first = tokens[0];
        if (first.Length == 1)
        {
            if (first != "x")
            {
                return (Locale.Default, false);
            }
            language = "und";
        }
        else if (first.Length >= 4 || !IsAlpha(first))
        {
            return (Locale.Default, false);
        }
        else
        {
            language = CanonicalLanguage(first, ref script, ref region);
            i = 1;
            // <lang>-<extlang> is equivalent to <extlang>.
            while (i < tokens.Count && tokens[i].Length == 3 && IsAlpha(tokens[i]))
            {
                language = CanonicalLanguage(tokens[i], ref script, ref region);
                i++;
            }
            if (i < tokens.Count && tokens[i].Length == 4 && IsAlpha(tokens[i]))
            {
                string t = tokens[i++];
                script = char.ToUpperInvariant(t[0]) + t[1..];
            }
            if (i < tokens.Count && (tokens[i].Length == 2 && IsAlpha(tokens[i]) || tokens[i].Length == 3 && IsDigits(tokens[i])))
            {
                region = tokens[i++].ToUpperInvariant();
            }
            while (i < tokens.Count && tokens[i].Length >= 4)
            {
                string v = tokens[i++];
                if (!(v.Length >= 5 || v[0] is >= '0' and <= '9'))
                {
                    ok = false; // not a well-formed variant
                    continue;
                }
                if (!variants.Contains(v)) variants.Add(v);
            }
        }

        // Extensions and private use.
        while (i < tokens.Count)
        {
            string singleton = tokens[i];
            if (singleton.Length != 1)
            {
                // Trailing garbage: x/text truncates the tag here and reports a syntax error.
                ok = false;
                break;
            }
            i++;
            int start = i;
            if (singleton == "x")
            {
                while (i < tokens.Count) i++;
                if (i == start) { ok = false; break; }
                privateUse = "x-" + string.Join('-', tokens.GetRange(start, i - start));
                break;
            }
            while (i < tokens.Count && tokens[i].Length >= 2) i++;
            if (i == start)
            {
                ok = false;
                continue;
            }
            extensions.Add(singleton + "-" + string.Join('-', tokens.GetRange(start, i - start)));
        }
        // sort.Sort(bytesSort{exts, 1}): by singleton.
        extensions.Sort(static (a, b) => a[0].CompareTo(b[0]));

        var result = new StringBuilder();
        if (language != "und" || (script is null && region is null && variants.Count == 0 && extensions.Count == 0 && privateUse is null))
        {
            result.Append(language);
        }
        else if (script is not null || region is not null || variants.Count > 0 || extensions.Count > 0)
        {
            result.Append("und");
        }
        if (script is not null) Append(result, script);
        if (region is not null) Append(result, region);
        foreach (string v in variants) Append(result, v);
        foreach (string e in extensions) Append(result, e);
        if (privateUse is not null) Append(result, privateUse);

        string tag = result.ToString();
        return (tag == "und" ? Locale.Default : new Locale(tag), ok);

        static void Append(StringBuilder sb, string part)
        {
            if (sb.Length > 0) sb.Append('-');
            sb.Append(part);
        }
    }

    private static string CanonicalLanguage(string lang, ref string? script, ref string? region)
    {
        switch (lang)
        {
            // Deprecated / legacy (x/text Default = Deprecated | Legacy).
            case "mo":
                region ??= "MD";
                return "ro";
            case "sh":
                script ??= "Latn";
                return "sr";
        }
        return LanguageAliases.TryGetValue(lang, out string? canonical) ? canonical : lang;
    }

    private static readonly Dictionary<string, string> LanguageAliases = new(StringComparer.Ordinal)
    {
        // Deprecated two-letter codes.
        ["iw"] = "he", ["in"] = "id", ["ji"] = "yi", ["jw"] = "jv",
        // ISO 639-2 (T and B) codes that have an ISO 639-1 equivalent; covers the locales TypeScript ships
        // translations for plus other common ones.
        ["eng"] = "en", ["deu"] = "de", ["ger"] = "de", ["fra"] = "fr", ["fre"] = "fr", ["jpn"] = "ja",
        ["kor"] = "ko", ["zho"] = "zh", ["chi"] = "zh", ["spa"] = "es", ["por"] = "pt", ["rus"] = "ru",
        ["tur"] = "tr", ["pol"] = "pl", ["ces"] = "cs", ["cze"] = "cs", ["ita"] = "it", ["nld"] = "nl",
        ["dut"] = "nl", ["ara"] = "ar", ["heb"] = "he", ["hin"] = "hi", ["swe"] = "sv", ["dan"] = "da",
        ["fin"] = "fi", ["nor"] = "no", ["nob"] = "nb", ["nno"] = "nn", ["hun"] = "hu", ["ell"] = "el",
        ["gre"] = "el", ["ukr"] = "uk", ["vie"] = "vi", ["tha"] = "th", ["ind"] = "id", ["msa"] = "ms",
        ["may"] = "ms", ["ron"] = "ro", ["rum"] = "ro", ["bul"] = "bg", ["cat"] = "ca", ["hrv"] = "hr",
        ["slk"] = "sk", ["slo"] = "sk", ["slv"] = "sl", ["srp"] = "sr", ["est"] = "et", ["lav"] = "lv",
        ["lit"] = "lt", ["fas"] = "fa", ["per"] = "fa", ["kat"] = "ka", ["geo"] = "ka", ["hye"] = "hy",
        ["arm"] = "hy", ["eus"] = "eu", ["baq"] = "eu", ["glg"] = "gl", ["isl"] = "is", ["ice"] = "is",
    };

    // Grandfathered / special tags verified against x/text v0.44.0 ("" = und).
    private static readonly Dictionary<string, string> Grandfathered = new(StringComparer.Ordinal)
    {
        ["root"] = "",
        ["i-klingon"] = "tlh",
        ["art-lojban"] = "jbo",
        ["zh-min-nan"] = "nan",
        ["en-gb-oed"] = "en-GB-oxendict",
        ["sgn-be-fr"] = "sfb",
    };

    private static bool IsAlphaNum(string s)
    {
        foreach (char c in s)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')) return false;
        }
        return true;
    }

    private static bool IsAlpha(string s)
    {
        foreach (char c in s)
        {
            if (!(c is >= 'a' and <= 'z')) return false;
        }
        return true;
    }

    private static bool IsDigits(string s)
    {
        foreach (char c in s)
        {
            if (!(c is >= '0' and <= '9')) return false;
        }
        return true;
    }
}

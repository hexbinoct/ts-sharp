// Ported from TypeScript v7.1.2: tsc/internal/semver/version.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Core;

namespace TsSharp.Semver;

// Go regexp (RE2) -> .NET notes, applied to every pattern in this package:
//  - Go `$` (no (?m)) matches only at the very end of the text; .NET `$` also matches before a final '\n',
//    so every `$` becomes `\z`.
//  - Go `\d` is ASCII-only -> `[0-9]`; Go `\s` is `[\t\n\f\r ]` (no '\v', no Unicode spaces).
//  - Go `(?i)` folds with Unicode simple folding, so `(?i)[a-z]` also matches U+017F (LATIN SMALL LETTER LONG S,
//    orbit of 's') and U+212A (KELVIN SIGN, orbit of 'k'); `(?i)x` matches 'x'/'X'. Rather than rely on .NET's
//    IgnoreCase tables we spell the folded classes out explicitly and use no IgnoreCase.
//  - Matching is anchored, so RE2's leftmost-first submatches equal .NET's backtracking submatches.

public static partial class SemverUtil
{
    // https://semver.org/#spec-item-2
    // > A normal version number MUST take the form X.Y.Z where X, Y, and Z are non-negative
    // > integers, and MUST NOT contain leading zeroes. X is the major version, Y is the minor
    // > version, and Z is the patch version. Each element MUST increase numerically.
    //
    // NOTE: We differ here in that we allow X and X.Y, with missing parts having the default
    // value of `0`.
    // Go: (?i)^(0|[1-9]\d*)(?:\.(0|[1-9]\d*)(?:\.(0|[1-9]\d*)(?:-([a-z0-9-.]+))?(?:\+([a-z0-9-.]+))?)?)?$
    [GeneratedRegex(@"^(0|[1-9][0-9]*)(?:\.(0|[1-9][0-9]*)(?:\.(0|[1-9][0-9]*)(?:-([a-zA-Z\u017F\u212A0-9.\-]+))?(?:\+([a-zA-Z\u017F\u212A0-9.\-]+))?)?)?\z", RegexOptions.CultureInvariant)]
    internal static partial Regex VersionRegexp { get; }

    // https://semver.org/#spec-item-9
    // > A pre-release version MAY be denoted by appending a hyphen and a series of dot separated
    // > identifiers immediately following the patch version. Identifiers MUST comprise only ASCII
    // > alphanumerics and hyphen [0-9A-Za-z-]. Identifiers MUST NOT be empty. Numeric identifiers
    // > MUST NOT include leading zeroes.
    // Go: (?i)^(?:0|[1-9]\d*|[a-z-][a-z0-9-]*)(?:\.(?:0|[1-9]\d*|[a-zA-Z-][a-zA-Z0-9-]*))*$
    [GeneratedRegex(@"^(?:0|[1-9][0-9]*|[a-zA-Z\u017F\u212A\-][a-zA-Z\u017F\u212A0-9\-]*)(?:\.(?:0|[1-9][0-9]*|[a-zA-Z\u017F\u212A\-][a-zA-Z\u017F\u212A0-9\-]*))*\z", RegexOptions.CultureInvariant)]
    internal static partial Regex PrereleaseRegexp { get; }

    // Go: (?i)^(?:0|[1-9]\d*|[a-z-][a-z0-9-]*)$ (declared but unused in Go, kept for parity)
    [GeneratedRegex(@"^(?:0|[1-9][0-9]*|[a-zA-Z\u017F\u212A\-][a-zA-Z\u017F\u212A0-9\-]*)\z", RegexOptions.CultureInvariant)]
    internal static partial Regex PrereleasePartRegexp { get; }

    // https://semver.org/#spec-item-10
    // > Build metadata MAY be denoted by appending a plus sign and a series of dot separated
    // > identifiers immediately following the patch or pre-release version. Identifiers MUST
    // > comprise only ASCII alphanumerics and hyphen [0-9A-Za-z-]. Identifiers MUST NOT be empty.
    // Go: (?i)^[a-z0-9-]+(?:\.[a-z0-9-]+)*$
    [GeneratedRegex(@"^[a-zA-Z\u017F\u212A0-9\-]+(?:\.[a-zA-Z\u017F\u212A0-9\-]+)*\z", RegexOptions.CultureInvariant)]
    internal static partial Regex BuildRegExp { get; }

    // Go: (?i)^[a-z0-9-]+$ (declared but unused in Go, kept for parity)
    [GeneratedRegex(@"^[a-zA-Z\u017F\u212A0-9\-]+\z", RegexOptions.CultureInvariant)]
    internal static partial Regex BuildPartRegExp { get; }

    // https://semver.org/#spec-item-9
    // > Numeric identifiers MUST NOT include leading zeroes.
    // Go: ^(?:0|[1-9]\d*)$
    [GeneratedRegex(@"^(?:0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant)]
    internal static partial Regex NumericIdentifierRegExp { get; }

    internal static readonly Version VersionZero = new(0, 0, 0, prerelease: ["0"]);

    internal const int ComparisonLessThan = -1;
    internal const int ComparisonEqualTo = 0;
    internal const int ComparisonGreaterThan = 1;

    internal static int ComparePreReleaseIdentifiers(string[]? left, string[]? right)
    {
        // https://semver.org/#spec-item-11
        // > When major, minor, and patch are equal, a pre-release version has lower precedence
        // > than a normal version.
        int leftLen = left?.Length ?? 0;
        int rightLen = right?.Length ?? 0;
        if (leftLen == 0)
        {
            if (rightLen == 0)
            {
                return ComparisonEqualTo;
            }
            return ComparisonGreaterThan;
        }
        else if (rightLen == 0)
        {
            return ComparisonLessThan;
        }

        // https://semver.org/#spec-item-11
        // > Precedence for two pre-release versions with the same major, minor, and patch version
        // > MUST be determined by comparing each dot separated identifier from left to right until
        // > a difference is found [...]
        // Go: slices.CompareFunc(left, right, comparePreReleaseIdentifier)
        for (int i = 0; i < leftLen; i++)
        {
            if (i >= rightLen)
            {
                return 1;
            }
            int c = ComparePreReleaseIdentifier(left![i], right![i]);
            if (c != 0)
            {
                return c;
            }
        }
        if (leftLen < rightLen)
        {
            return -1;
        }
        return 0;
    }

    internal static int ComparePreReleaseIdentifier(string left, string right)
    {
        // https://semver.org/#spec-item-11
        // > Precedence for two pre-release versions with the same major, minor, and patch version
        // > MUST be determined by comparing each dot separated identifier from left to right until
        // > a difference is found [...]
        int compareResult = StringUtil.CompareCodePoints(left, right);
        if (compareResult == 0)
        {
            return compareResult;
        }

        bool leftIsNumeric = NumericIdentifierRegExp.IsMatch(left);
        bool rightIsNumeric = NumericIdentifierRegExp.IsMatch(right);

        if (leftIsNumeric || rightIsNumeric)
        {
            // https://semver.org/#spec-item-11
            // > Numeric identifiers always have lower precedence than non-numeric identifiers.
            if (!rightIsNumeric)
            {
                return ComparisonLessThan;
            }
            if (!leftIsNumeric)
            {
                return ComparisonGreaterThan;
            }

            // https://semver.org/#spec-item-11
            // > identifiers consisting of only digits are compared numerically
            var (leftAsNumber, leftErr) = GetUintComponent(left);
            var (rightAsNumber, rightErr) = GetUintComponent(right);
            if (leftErr != null || rightErr != null)
            {
                // This should only happen in the event of an overflow.
                // If so, use the lengths or fall back to string comparison.
                // UTF16: both strings are ASCII digits here, so UTF-16 length == Go byte length.
                int leftLen = left.Length;
                int rightLen = right.Length;
                int lenCompare = leftLen.CompareTo(rightLen) switch { < 0 => -1, > 0 => 1, _ => 0 };
                if (lenCompare == 0)
                {
                    return compareResult;
                }
                else
                {
                    return lenCompare;
                }
            }
            return leftAsNumber < rightAsNumber ? -1 : leftAsNumber > rightAsNumber ? 1 : 0;
        }

        // https://semver.org/#spec-item-11
        // > identifiers with letters or hyphens are compared lexically in ASCII sort order.
        return compareResult;
    }

    /// <summary>
    /// Go: <c>TryParseVersion(text string) (Version, error)</c>. On failure <c>err</c> is a
    /// <see cref="SemverParseError"/> (or a strconv-style range error on numeric overflow) and <c>version</c> holds
    /// whatever Go would have filled in so far.
    /// </summary>
    public static (Version version, Exception? err) TryParseVersion(string text)
    {
        uint major = 0, minor = 0, patch = 0;
        string[]? prerelease = null;
        string[]? build = null;

        Match match = VersionRegexp.Match(text);
        if (!match.Success)
        {
            return (default, new SemverParseError(text));
        }

        string majorStr = match.Groups[1].Value;
        string minorStr = match.Groups[2].Value;
        string patchStr = match.Groups[3].Value;
        string prereleaseStr = match.Groups[4].Value;
        string buildStr = match.Groups[5].Value;

        Exception? err;

        (major, err) = GetUintComponent(majorStr);
        if (err != null)
        {
            return (new Version(major, minor, patch, prerelease, build), err);
        }

        if (minorStr != "")
        {
            (minor, err) = GetUintComponent(minorStr);
            if (err != null)
            {
                return (new Version(major, minor, patch, prerelease, build), err);
            }
        }

        if (patchStr != "")
        {
            (patch, err) = GetUintComponent(patchStr);
            if (err != null)
            {
                return (new Version(major, minor, patch, prerelease, build), err);
            }
        }

        if (prereleaseStr != "")
        {
            if (!PrereleaseRegexp.IsMatch(prereleaseStr))
            {
                return (new Version(major, minor, patch, prerelease, build), new SemverParseError(text));
            }

            prerelease = prereleaseStr.Split('.');
        }
        if (buildStr != "")
        {
            if (!BuildRegExp.IsMatch(buildStr))
            {
                return (new Version(major, minor, patch, prerelease, build), new SemverParseError(text));
            }

            build = buildStr.Split('.');
        }

        return (new Version(major, minor, patch, prerelease, build), null);
    }

    /// <summary>Go: <c>MustParse</c> — panics (throws) if <paramref name="text"/> is not a valid version.</summary>
    public static Version MustParse(string text)
    {
        var (v, err) = TryParseVersion(text);
        if (err != null)
        {
            throw new InvalidOperationException(err.Message, err);
        }
        return v;
    }

    /// <summary>Go: <c>getUintComponent</c> = <c>strconv.ParseUint(text, 10, 32)</c> truncated to uint32.</summary>
    internal static (uint value, Exception? err) GetUintComponent(string text)
    {
        var (r, err) = ParseUint32(text);
        return (r, err);
    }

    /// <summary>
    /// Go: <c>strconv.ParseUint(s, 10, 32)</c> — digits only (no sign, no underscores for base 10). On overflow
    /// returns <see cref="uint.MaxValue"/> with a range error; on bad syntax returns 0 with a syntax error. Error
    /// messages match Go's <c>*strconv.NumError</c>.
    /// </summary>
    internal static (uint value, Exception? err) ParseUint32(string s)
    {
        const ulong maxVal = uint.MaxValue; // 1<<32 - 1
        if (s.Length == 0)
        {
            return (0, new StrconvNumError("ParseUint", s, StrconvNumError.SyntaxError));
        }

        ReadOnlySpan<char> span = s;
        ulong n = 0;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c is < '0' or > '9')
            {
                return (0, new StrconvNumError("ParseUint", s, StrconvNumError.SyntaxError));
            }
            ulong d = (ulong)(c - '0');
            // Go's cutoff check (maxUint64/10 + 1) is subsumed by the bitSize check for 32 bits.
            ulong n1 = n * 10 + d;
            if (n1 > maxVal)
            {
                return ((uint)maxVal, new StrconvNumError("ParseUint", s, StrconvNumError.RangeError));
            }
            n = n1;
        }
        return ((uint)n, null);
    }

    /// <summary>
    /// Go: <c>strconv.Quote(s)</c> (what <c>fmt</c>'s <c>%q</c> verb produces for a string). Printability follows
    /// Go's <c>strconv.IsPrint</c> (categories L, M, N, P, S plus ASCII space), approximated with .NET's Unicode
    /// category data for non-Latin-1 runes. A lone surrogate is treated as its WTF-8 bytes, each of which Go
    /// would escape as <c>\xNN</c>.
    /// </summary>
    internal static string GoQuote(string s)
    {
        const string lowerhex = "0123456789abcdef";
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        ReadOnlySpan<char> text = s;
        Span<byte> buf = stackalloc byte[4];
        for (int i = 0; i < text.Length;)
        {
            int r = text[i];
            int width = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                r = char.ConvertToUtf32(text[i], text[i + 1]);
                width = 2;
            }
            else if (char.IsSurrogate(text[i]))
            {
                // Invalid UTF-8 in Go: each byte is escaped as \xNN.
                int n = StringUtil.EncodeWtf8(r, buf);
                for (int j = 0; j < n; j++)
                {
                    sb.Append(@"\x").Append(lowerhex[buf[j] >> 4]).Append(lowerhex[buf[j] & 0xF]);
                }
                i++;
                continue;
            }
            i += width;

            if (r == '"' || r == '\\')
            {
                sb.Append('\\').Append((char)r);
                continue;
            }
            if (IsGoPrint(r))
            {
                CharUtil.AppendCodePoint(sb, r);
                continue;
            }
            switch (r)
            {
                case '\a': sb.Append(@"\a"); break;
                case '\b': sb.Append(@"\b"); break;
                case '\f': sb.Append(@"\f"); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                case '\v': sb.Append(@"\v"); break;
                default:
                    if (r < ' ' || r == 0x7F)
                    {
                        sb.Append(@"\x").Append(lowerhex[(r >> 4) & 0xF]).Append(lowerhex[r & 0xF]);
                    }
                    else if (r < 0x10000)
                    {
                        sb.Append(@"\u");
                        for (int shift = 12; shift >= 0; shift -= 4)
                        {
                            sb.Append(lowerhex[(r >> shift) & 0xF]);
                        }
                    }
                    else
                    {
                        sb.Append(@"\U");
                        for (int shift = 28; shift >= 0; shift -= 4)
                        {
                            sb.Append(lowerhex[(r >> shift) & 0xF]);
                        }
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Go: <c>strconv.IsPrint(r)</c>.</summary>
    internal static bool IsGoPrint(int r)
    {
        if (r <= 0xFF)
        {
            if (r is >= 0x20 and <= 0x7E)
            {
                return true;
            }
            if (r is >= 0xA1 and <= 0xFF)
            {
                return r != 0xAD;
            }
            return false;
        }
        if (!Rune.IsValid(r))
        {
            return false;
        }
        switch (Rune.GetUnicodeCategory(new Rune(r)))
        {
            case UnicodeCategory.UppercaseLetter:
            case UnicodeCategory.LowercaseLetter:
            case UnicodeCategory.TitlecaseLetter:
            case UnicodeCategory.ModifierLetter:
            case UnicodeCategory.OtherLetter:
            case UnicodeCategory.NonSpacingMark:
            case UnicodeCategory.SpacingCombiningMark:
            case UnicodeCategory.EnclosingMark:
            case UnicodeCategory.DecimalDigitNumber:
            case UnicodeCategory.LetterNumber:
            case UnicodeCategory.OtherNumber:
            case UnicodeCategory.ConnectorPunctuation:
            case UnicodeCategory.DashPunctuation:
            case UnicodeCategory.OpenPunctuation:
            case UnicodeCategory.ClosePunctuation:
            case UnicodeCategory.InitialQuotePunctuation:
            case UnicodeCategory.FinalQuotePunctuation:
            case UnicodeCategory.OtherPunctuation:
            case UnicodeCategory.MathSymbol:
            case UnicodeCategory.CurrencySymbol:
            case UnicodeCategory.ModifierSymbol:
            case UnicodeCategory.OtherSymbol:
                return true;
            default:
                return false;
        }
    }
}

/// <summary>Go: <c>type Version struct</c>. <c>default(Version)</c> is Go's zero <c>Version{}</c> (0.0.0).</summary>
public readonly struct Version
{
    internal uint Major { get; init; }
    internal uint Minor { get; init; }
    internal uint Patch { get; init; }
    /// <summary>Go <c>[]string</c>; <c>null</c> where Go has a nil slice.</summary>
    internal string[]? Prerelease { get; init; }
    /// <summary>Go <c>[]string</c>; <c>null</c> where Go has a nil slice.</summary>
    internal string[]? Build { get; init; }

    internal Version(uint major, uint minor, uint patch, string[]? prerelease = null, string[]? build = null)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = prerelease;
        Build = build;
    }

    internal Version IncrementMajor() => new(Major + 1, 0, 0);

    internal Version IncrementMinor() => new(Major, Minor + 1, 0);

    internal Version IncrementPatch() => new(Major, Minor, Patch + 1);

    /// <summary>Go: <c>(a *Version) Compare(b *Version) int</c> with non-nil <paramref name="b"/>.</summary>
    public int Compare(in Version b)
    {
        // https://semver.org/#spec-item-11
        // > Precedence is determined by the first difference when comparing each of these
        // > identifiers from left to right as follows: Major, minor, and patch versions are
        // > always compared numerically.
        //
        // https://semver.org/#spec-item-11
        // > Precedence for two pre-release versions with the same major, minor, and patch version
        // > MUST be determined by comparing each dot separated identifier from left to right until
        // > a difference is found [...]
        //
        // https://semver.org/#spec-item-11
        // > Build metadata does not figure into precedence
        // (Go's `a == b` pointer shortcut is an optimisation only: comparing a version with itself yields 0.)
        int r = CompareUint(Major, b.Major);
        if (r != 0)
        {
            return r;
        }

        r = CompareUint(Minor, b.Minor);
        if (r != 0)
        {
            return r;
        }

        r = CompareUint(Patch, b.Patch);
        if (r != 0)
        {
            return r;
        }

        return SemverUtil.ComparePreReleaseIdentifiers(Prerelease, b.Prerelease);
    }

    /// <summary>Go: <c>(a *Version) Compare(b *Version) int</c> where <paramref name="b"/> may be nil.</summary>
    public int Compare(Version? b) => b is { } bv ? Compare(in bv) : SemverUtil.ComparisonGreaterThan;

    /// <summary>Go: <c>(a *Version) Compare(b *Version) int</c> where either pointer may be nil.</summary>
    public static int Compare(Version? a, Version? b)
    {
        if (a is not { } av)
        {
            return b is null ? SemverUtil.ComparisonEqualTo : SemverUtil.ComparisonLessThan;
        }
        return av.Compare(b);
    }

    private static int CompareUint(uint x, uint y) => x < y ? -1 : x > y ? 1 : 0;

    /// <summary>Go: <c>(v *Version) String() string</c>.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
        if (Prerelease is { Length: > 0 })
        {
            sb.Append('-').AppendJoin('.', Prerelease);
        }
        if (Build is { Length: > 0 })
        {
            sb.Append('+').AppendJoin('.', Build);
        }
        return sb.ToString();
    }
}

/// <summary>Go: <c>type SemverParseError struct</c>; <see cref="Exception.Message"/> is Go's <c>Error()</c>.</summary>
public sealed class SemverParseError : Exception
{
    internal string OrigInput { get; }

    internal SemverParseError(string origInput)
        : base("Could not parse version string from " + SemverUtil.GoQuote(origInput))
    {
        OrigInput = origInput;
    }
}

/// <summary>
/// Go: <c>*strconv.NumError</c> as returned by <c>strconv.ParseUint</c>; <see cref="Exception.Message"/> is Go's
/// <c>Error()</c>: <c>strconv.ParseUint: parsing "NUM": value out of range</c>.
/// </summary>
public sealed class StrconvNumError : Exception
{
    internal const string SyntaxError = "invalid syntax";
    internal const string RangeError = "value out of range";

    public string Func { get; }
    public string Num { get; }
    public string Err { get; }

    internal StrconvNumError(string func, string num, string err)
        : base("strconv." + func + ": parsing " + SemverUtil.GoQuote(num) + ": " + err)
    {
        Func = func;
        Num = num;
        Err = err;
    }
}

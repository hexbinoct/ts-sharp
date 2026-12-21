// Ported from TypeScript v7.1.2: tsc/internal/semver/version_range.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Core;

namespace TsSharp.Semver;

// See the RE2 -> .NET translation notes at the top of Version.cs.

public static partial class SemverUtil
{
    // https://github.com/npm/node-semver#range-grammar
    //
    // range-set    ::= range ( logical-or range ) *
    // range        ::= hyphen | simple ( ' ' simple ) * | ''
    // logical-or   ::= ( ' ' ) * '||' ( ' ' ) *
    // Go: \|\|
    [GeneratedRegex(@"\|\|", RegexOptions.CultureInvariant)]
    internal static partial Regex LogicalOrRegExp { get; }

    // Go: \s+   (Go \s = [\t\n\f\r ])
    [GeneratedRegex(@"[\t\n\f\r ]+", RegexOptions.CultureInvariant)]
    internal static partial Regex WhitespaceRegExp { get; }

    // https://github.com/npm/node-semver#range-grammar
    //
    // partial      ::= xr ( '.' xr ( '.' xr qualifier ? )? )?
    // xr           ::= 'x' | 'X' | '*' | nr
    // nr           ::= '0' | ['1'-'9'] ( ['0'-'9'] ) *
    // qualifier    ::= ( '-' pre )? ( '+' build )?
    // pre          ::= parts
    // build        ::= parts
    // parts        ::= part ( '.' part ) *
    // part         ::= nr | [-0-9A-Za-z]+
    // Go: (?i)^([x*0]|[1-9]\d*)(?:\.([x*0]|[1-9]\d*)(?:\.([x*0]|[1-9]\d*)(?:-([a-z0-9-.]+))?(?:\+([a-z0-9-.]+))?)?)?$
    [GeneratedRegex(@"^([xX*0]|[1-9][0-9]*)(?:\.([xX*0]|[1-9][0-9]*)(?:\.([xX*0]|[1-9][0-9]*)(?:-([a-zA-Z\u017F\u212A0-9.\-]+))?(?:\+([a-zA-Z\u017F\u212A0-9.\-]+))?)?)?\z", RegexOptions.CultureInvariant)]
    internal static partial Regex PartialRegExp { get; }

    // https://github.com/npm/node-semver#range-grammar
    //
    // hyphen       ::= partial ' - ' partial
    // Go: (?i)^\s*([a-z0-9-+.*]+)\s+-\s+([a-z0-9-+.*]+)\s*$
    [GeneratedRegex(@"^[\t\n\f\r ]*([a-zA-Z\u017F\u212A0-9+.*\-]+)[\t\n\f\r ]+-[\t\n\f\r ]+([a-zA-Z\u017F\u212A0-9+.*\-]+)[\t\n\f\r ]*\z", RegexOptions.CultureInvariant)]
    internal static partial Regex HyphenRegExp { get; }

    // https://github.com/npm/node-semver#range-grammar
    //
    // simple       ::= primitive | partial | tilde | caret
    // primitive    ::= ( '<' | '>' | '>=' | '<=' | '=' ) partial
    // tilde        ::= '~' partial
    // caret        ::= '^' partial
    // Go: (?i)^([~^<>=]|<=|>=)?\s*([a-z0-9-+.*]+)$
    [GeneratedRegex(@"^([~^<>=]|<=|>=)?[\t\n\f\r ]*([a-zA-Z\u017F\u212A0-9+.*\-]+)\z", RegexOptions.CultureInvariant)]
    internal static partial Regex RangeRegExp { get; }

    // Go: type comparatorOperator string
    internal const string RangeLessThan = "<";
    internal const string RangeLessThanEqual = "<=";
    internal const string RangeEqual = "=";
    internal const string RangeGreaterThanEqual = ">=";
    internal const string RangeGreaterThan = ">";

    internal static void FormatDisjunction(StringBuilder sb, VersionComparator[][]? alternatives)
    {
        int origLen = sb.Length;

        if (alternatives != null)
        {
            for (int i = 0; i < alternatives.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(" || ");
                }
                FormatAlternative(sb, alternatives[i]);
            }
        }

        if (sb.Length == origLen)
        {
            sb.Append('*');
        }
    }

    internal static void FormatAlternative(StringBuilder sb, VersionComparator[] comparators)
    {
        for (int i = 0; i < comparators.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }
            FormatComparator(sb, comparators[i]);
        }
    }

    internal static void FormatComparator(StringBuilder sb, in VersionComparator comparator)
    {
        sb.Append(comparator.Operator);
        sb.Append(comparator.Operand.ToString());
    }

    internal static bool TestDisjunction(VersionComparator[][]? alternatives, in Version version)
    {
        // an empty disjunction is treated as "*" (all versions)
        if (alternatives == null || alternatives.Length == 0)
        {
            return true;
        }

        foreach (VersionComparator[] alternative in alternatives)
        {
            if (TestAlternative(alternative, version))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TestAlternative(VersionComparator[] alternative, in Version version)
    {
        foreach (ref readonly VersionComparator comparator in alternative.AsSpan())
        {
            if (!TestComparator(comparator, version))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool TestComparator(in VersionComparator comparator, in Version version)
    {
        int cmp = version.Compare(comparator.Operand);
        switch (comparator.Operator)
        {
            case RangeLessThan:
                return cmp < 0;
            case RangeLessThanEqual:
                return cmp <= 0;
            case RangeEqual:
                return cmp == 0;
            case RangeGreaterThanEqual:
                return cmp >= 0;
            case RangeGreaterThan:
                return cmp > 0;
            default:
                throw new InvalidOperationException("Unexpected operator: " + comparator.Operator);
        }
    }

    /// <summary>Go: <c>TryParseVersionRange(text string) (VersionRange, bool)</c>.</summary>
    public static (VersionRange range, bool ok) TryParseVersionRange(string text)
    {
        var (alternatives, ok) = ParseAlternatives(text);
        return (new VersionRange(alternatives), ok);
    }

    internal static (VersionComparator[][]? alternatives, bool ok) ParseAlternatives(string text)
    {
        List<VersionComparator[]>? alternatives = null;

        text = TrimSpace(text);
        List<string> ranges = RegexpSplit(LogicalOrRegExp, text);
        foreach (string r0 in ranges)
        {
            string r = TrimSpace(r0);
            if (r == "")
            {
                continue;
            }

            var comparators = new List<VersionComparator>();

            Match hyphenMatch = HyphenRegExp.Match(r);
            if (hyphenMatch.Success)
            {
                var (parsedComparators, ok) = ParseHyphen(hyphenMatch.Groups[1].Value, hyphenMatch.Groups[2].Value);
                if (ok)
                {
                    if (parsedComparators != null)
                    {
                        comparators.AddRange(parsedComparators);
                    }
                }
                else
                {
                    return (null, false);
                }
            }
            else
            {
                foreach (string simple in RegexpSplit(WhitespaceRegExp, r))
                {
                    Match match = RangeRegExp.Match(TrimSpace(simple));
                    if (!match.Success)
                    {
                        return (null, false);
                    }

                    var (parsedComparators, ok) = ParseComparator(match.Groups[1].Value, match.Groups[2].Value);
                    if (ok)
                    {
                        if (parsedComparators != null)
                        {
                            comparators.AddRange(parsedComparators);
                        }
                    }
                    else
                    {
                        return (null, false);
                    }
                }
            }

            (alternatives ??= []).Add(comparators.ToArray());
        }

        return (alternatives?.ToArray(), true);
    }

    internal static (VersionComparator[]? comparators, bool ok) ParseHyphen(string left, string right)
    {
        var (leftResult, leftOk) = ParsePartial(left);
        if (!leftOk)
        {
            return (null, false);
        }

        var (rightResult, rightOk) = ParsePartial(right);
        if (!rightOk)
        {
            return (null, false);
        }

        var comparators = new List<VersionComparator>(2);
        if (!IsWildcard(leftResult.MajorStr))
        {
            // `MAJOR.*.*-...` gives us `>=MAJOR.0.0 ...`
            comparators.Add(new VersionComparator(RangeGreaterThanEqual, leftResult.Version));
        }

        if (!IsWildcard(rightResult.MajorStr))
        {
            string @operator;
            Version operand = rightResult.Version;

            if (IsWildcard(rightResult.MinorStr))
            {
                // `...-MAJOR.*.*` gives us `... <(MAJOR+1).0.0`
                operand = operand.IncrementMajor();
                @operator = RangeLessThan;
            }
            else if (IsWildcard(rightResult.PatchStr))
            {
                // `...-MAJOR.MINOR.*` gives us `... <MAJOR.(MINOR+1).0`
                operand = operand.IncrementMinor();
                @operator = RangeLessThan;
            }
            else
            {
                // `...-MAJOR.MINOR.PATCH` gives us `... <=MAJOR.MINOR.PATCH`
                @operator = RangeLessThanEqual;
            }

            comparators.Add(new VersionComparator(@operator, operand));
        }

        // Go returns a nil slice when nothing was appended.
        return (comparators.Count == 0 ? null : comparators.ToArray(), true);
    }

    // Produces a "partial" version
    internal static (PartialVersion partial, bool ok) ParsePartial(string text)
    {
        Match match = PartialRegExp.Match(text);
        if (!match.Success)
        {
            return (default, false);
        }

        string majorStr = match.Groups[1].Value;
        string minorStr = match.Groups[2].Value;
        string patchStr = match.Groups[3].Value;
        string prereleaseStr = match.Groups[4].Value;
        string buildStr = match.Groups[5].Value;

        if (minorStr == "")
        {
            minorStr = "*";
        }
        if (patchStr == "")
        {
            patchStr = "*";
        }

        uint majorNumeric, minorNumeric, patchNumeric;
        Exception? err;

        if (IsWildcard(majorStr))
        {
            majorNumeric = 0;
            minorNumeric = 0;
            patchNumeric = 0;
        }
        else
        {
            (majorNumeric, err) = GetUintComponent(majorStr);
            if (err != null)
            {
                return (default, false);
            }

            if (IsWildcard(minorStr))
            {
                minorNumeric = 0;
                patchNumeric = 0;
            }
            else
            {
                (minorNumeric, err) = GetUintComponent(minorStr);
                if (err != null)
                {
                    return (default, false);
                }

                if (IsWildcard(patchStr))
                {
                    patchNumeric = 0;
                }
                else
                {
                    (patchNumeric, err) = GetUintComponent(patchStr);
                    if (err != null)
                    {
                        return (default, false);
                    }
                }
            }
        }

        string[]? prerelease = null;
        if (prereleaseStr != "")
        {
            prerelease = prereleaseStr.Split('.');
        }

        string[]? build = null;
        if (buildStr != "")
        {
            build = buildStr.Split('.');
        }

        var result = new PartialVersion(
            new Version(majorNumeric, minorNumeric, patchNumeric, prerelease, build),
            majorStr,
            minorStr,
            patchStr);

        return (result, true);
    }

    internal static (VersionComparator[]? comparators, bool ok) ParseComparator(string op, string text)
    {
        string @operator = op;

        var (result, ok) = ParsePartial(text);
        if (!ok)
        {
            return (null, false);
        }

        VersionComparator[]? comparatorsResult = null;

        if (!IsWildcard(result.MajorStr))
        {
            switch (@operator)
            {
                case "~":
                {
                    var first = new VersionComparator(RangeGreaterThanEqual, result.Version);

                    Version secondVersion;
                    if (IsWildcard(result.MinorStr))
                    {
                        secondVersion = result.Version.IncrementMajor();
                    }
                    else
                    {
                        secondVersion = result.Version.IncrementMinor();
                    }

                    var second = new VersionComparator(RangeLessThan, secondVersion);
                    comparatorsResult = [first, second];
                    break;
                }

                case "^":
                {
                    var first = new VersionComparator(RangeGreaterThanEqual, result.Version);

                    Version secondVersion;
                    if (result.Version.Major > 0 || IsWildcard(result.MinorStr))
                    {
                        secondVersion = result.Version.IncrementMajor();
                    }
                    else if (result.Version.Minor > 0 || IsWildcard(result.PatchStr))
                    {
                        secondVersion = result.Version.IncrementMinor();
                    }
                    else
                    {
                        secondVersion = result.Version.IncrementPatch();
                    }
                    var second = new VersionComparator(RangeLessThan, secondVersion);
                    comparatorsResult = [first, second];
                    break;
                }

                case "<":
                case ">=":
                {
                    Version version = result.Version;
                    if (IsWildcard(result.MinorStr) || IsWildcard(result.PatchStr))
                    {
                        version = version with { Prerelease = ["0"] };
                    }
                    comparatorsResult = [new VersionComparator(@operator, version)];
                    break;
                }

                case "<=":
                case ">":
                {
                    Version version = result.Version;
                    if (IsWildcard(result.MinorStr))
                    {
                        if (@operator == RangeLessThanEqual)
                        {
                            @operator = RangeLessThan;
                        }
                        else
                        {
                            @operator = RangeGreaterThanEqual;
                        }

                        version = version.IncrementMajor();
                        version = version with { Prerelease = ["0"] };
                    }
                    else if (IsWildcard(result.PatchStr))
                    {
                        if (@operator == RangeLessThanEqual)
                        {
                            @operator = RangeLessThan;
                        }
                        else
                        {
                            @operator = RangeGreaterThanEqual;
                        }

                        version = version.IncrementMinor();
                        version = version with { Prerelease = ["0"] };
                    }

                    comparatorsResult = [new VersionComparator(@operator, version)];
                    break;
                }

                case "=":
                case "":
                {
                    // normalize empty string to `=`
                    @operator = RangeEqual;

                    if (IsWildcard(result.MinorStr) || IsWildcard(result.PatchStr))
                    {
                        Version originalVersion = result.Version;

                        Version firstVersion = originalVersion with { Prerelease = ["0"] };

                        Version secondVersion;
                        if (IsWildcard(result.MinorStr))
                        {
                            secondVersion = originalVersion.IncrementMajor();
                        }
                        else
                        {
                            secondVersion = originalVersion.IncrementMinor();
                        }
                        secondVersion = secondVersion with { Prerelease = ["0"] };

                        comparatorsResult =
                        [
                            new VersionComparator(RangeGreaterThanEqual, firstVersion),
                            new VersionComparator(RangeLessThan, secondVersion),
                        ];
                    }
                    else
                    {
                        comparatorsResult = [new VersionComparator(@operator, result.Version)];
                    }
                    break;
                }

                default:
                    throw new InvalidOperationException("Unexpected operator: " + @operator);
            }
        }
        else
        {
            if (@operator == "<" || @operator == ">")
            {
                comparatorsResult =
                [
                    // < 0.0.0-0
                    new VersionComparator(RangeLessThan, VersionZero),
                ];
            }
        }

        return (comparatorsResult, true);
    }

    internal static bool IsWildcard(string text) => text == "*" || text == "x" || text == "X";

    // ---- C#-only helpers for Go standard-library semantics ------------------------------------------------

    /// <summary>
    /// Go: <c>strings.TrimSpace(s)</c> — trims leading and trailing Unicode white space (<c>unicode.IsSpace</c>,
    /// which includes '\v', U+0085 and U+00A0). All such characters are in the BMP, so a per-char scan is exact.
    /// </summary>
    internal static string TrimSpace(string s)
    {
        ReadOnlySpan<char> span = s;
        int start = 0;
        while (start < span.Length && CharUtil.IsSpace(span[start]))
        {
            start++;
        }
        int end = span.Length;
        while (end > start && CharUtil.IsSpace(span[end - 1]))
        {
            end--;
        }
        if (start == 0 && end == span.Length)
        {
            return s;
        }
        return span[start..end].ToString();
    }

    /// <summary>Go: <c>(*regexp.Regexp).Split(s, -1)</c>, including its empty-match quirks.</summary>
    internal static List<string> RegexpSplit(Regex re, string s)
    {
        // Go: if len(re.expr) > 0 && len(s) == 0 { return []string{""} } (all our patterns are non-empty)
        if (s.Length == 0)
        {
            return [""];
        }

        var strings = new List<string>();
        int beg = 0;
        int end = 0;
        foreach (ValueMatch match in re.EnumerateMatches(s))
        {
            end = match.Index;
            if (match.Index + match.Length != 0)
            {
                strings.Add(s[beg..end]);
            }
            beg = match.Index + match.Length;
        }

        if (end != s.Length)
        {
            strings.Add(s[beg..]);
        }

        return strings;
    }
}

/// <summary>Go: <c>type VersionRange struct</c>. <c>default(VersionRange)</c> is the zero value (matches everything).</summary>
public readonly struct VersionRange
{
    /// <summary>Go <c>[][]versionComparator</c>; <c>null</c> where Go has a nil slice.</summary>
    internal VersionComparator[][]? Alternatives { get; }

    internal VersionRange(VersionComparator[][]? alternatives)
    {
        Alternatives = alternatives;
    }

    /// <summary>Go: <c>(v *VersionRange) String() string</c>.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        SemverUtil.FormatDisjunction(sb, Alternatives);
        return sb.ToString();
    }

    /// <summary>Go: <c>(v *VersionRange) Test(version *Version) bool</c>.</summary>
    public bool Test(in Version version) => SemverUtil.TestDisjunction(Alternatives, version);
}

/// <summary>Go: <c>type versionComparator struct</c>.</summary>
internal readonly struct VersionComparator
{
    internal string Operator { get; }
    internal Version Operand { get; }

    internal VersionComparator(string @operator, Version operand)
    {
        Operator = @operator;
        Operand = operand;
    }
}

/// <summary>Go: <c>type partialVersion struct</c>.</summary>
internal readonly struct PartialVersion
{
    internal Version Version { get; }
    internal string MajorStr { get; }
    internal string MinorStr { get; }
    internal string PatchStr { get; }

    internal PartialVersion(Version version, string majorStr, string minorStr, string patchStr)
    {
        Version = version;
        MajorStr = majorStr;
        MinorStr = minorStr;
        PatchStr = patchStr;
    }
}

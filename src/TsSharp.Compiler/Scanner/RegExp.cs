// Ported from TypeScript v7.1.2: tsc/internal/scanner/regexp.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Text is UTF-16 (PORTING.md §2). Go's regexp checker reads the source one UTF-8 byte at a time through char()
// and decodes runes where it matters; here char() reads one UTF-16 unit and CharUtil.CodePointAt decodes. Every
// position is a UTF-16 offset. Spots where the byte/unit difference needs reasoning are marked `// UTF16:`; the
// goal is the diagnostics tsgo reports, converted to UTF-16 positions.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using static TsSharp.Scanning.ScannerUtil;

namespace TsSharp.Scanning;

[Flags]
internal enum RegularExpressionFlags
{
    None = 0,
    HasIndices = 1 << 0, // d
    Global = 1 << 1, // g
    IgnoreCase = 1 << 2, // i
    Multiline = 1 << 3, // m
    DotAll = 1 << 4, // s
    Unicode = 1 << 5, // u
    UnicodeSets = 1 << 6, // v
    Sticky = 1 << 7, // y
    AnyUnicodeMode = Unicode | UnicodeSets,
    Modifiers = IgnoreCase | Multiline | DotAll,
}

public sealed partial class Scanner
{
    /// <summary>Go: <c>charCodeToRegExpFlag[ch]</c>; returns None when the map has no entry.</summary>
    internal static RegularExpressionFlags charCodeToRegExpFlag(int ch) => ch switch
    {
        'd' => RegularExpressionFlags.HasIndices,
        'g' => RegularExpressionFlags.Global,
        'i' => RegularExpressionFlags.IgnoreCase,
        'm' => RegularExpressionFlags.Multiline,
        's' => RegularExpressionFlags.DotAll,
        'u' => RegularExpressionFlags.Unicode,
        'v' => RegularExpressionFlags.UnicodeSets,
        'y' => RegularExpressionFlags.Sticky,
        _ => RegularExpressionFlags.None,
    };

    /// <summary>Go: <c>regExpFlagToFirstAvailableLanguageVersion[flag]</c>; returns None when the map has no entry.</summary>
    internal static ScriptTarget regExpFlagToFirstAvailableLanguageVersion(RegularExpressionFlags flag) => flag switch
    {
        RegularExpressionFlags.HasIndices => ScriptTarget.ES2022,
        RegularExpressionFlags.DotAll => ScriptTarget.ES2018,
        RegularExpressionFlags.UnicodeSets => ScriptTarget.ES2024,
        _ => ScriptTarget.None,
    };

    internal void checkRegularExpressionFlagAvailability(RegularExpressionFlags flag, int pos, int size)
    {
        var availableFrom = regExpFlagToFirstAvailableLanguageVersion(flag);
        if (availableFrom != ScriptTarget.None && languageVersion() < availableFrom)
        {
            errorAt(Diagnostics.This_regular_expression_flag_is_only_available_when_targeting_0_or_later, pos, size, availableFrom.String().ToLowerInvariant());
        }
    }
}

internal enum ClassSetExpressionType
{
    Unknown = 0,
    ClassUnion = 1,
    ClassIntersection = 2,
    ClassSubtraction = 3,
}

internal readonly struct GroupNameReference(int pos, int end, string name)
{
    internal readonly int pos = pos;
    internal readonly int end = end;
    internal readonly string name = name;
}

internal readonly struct DecimalEscapeValue(int pos, int end, long value)
{
    internal readonly int pos = pos;
    internal readonly int end = end;
    // Go: int (64-bit); strconv.Atoi overflow saturates to math.MaxInt.
    internal readonly long value = value;
}

internal sealed class RegExpParser
{
    internal readonly Scanner scanner;
    internal readonly int end;
    internal readonly RegularExpressionFlags regExpFlags;
    internal readonly bool anyUnicodeMode;
    internal readonly bool unicodeSetsMode;
    internal readonly bool annexB;

    internal bool anyUnicodeModeOrNonAnnexB;
    internal readonly bool namedCaptureGroups;

    // See scanClassSetExpression.
    internal bool mayContainStrings;
    // The number of all (named and unnamed) capturing groups defined in the regex.
    internal int numberOfCapturingGroups;
    // All named capturing groups defined in the regex.
    // Go: map[string]bool whose values are always true (created by ReScanSlashToken as make(map[string]bool)).
    internal readonly HashSet<string> groupSpecifiers = new(StringComparer.Ordinal);
    // All references to named capturing groups in the regex.
    internal List<GroupNameReference> groupNameReferences;
    // All numeric backreferences within the regex.
    internal List<DecimalEscapeValue> decimalEscapes;
    // A stack of scopes for named capturing groups. See scanGroupName.
    // PERF: Go pushes a fresh map per alternative; here an entry stays null until a name is added to it.
    internal readonly List<HashSet<string>> namedCapturingGroups = [];

    // pendingLowSurrogate holds the low surrogate to emit on the next
    // scanSourceCharacter call when Corsa has to split a non-BMP rune into
    // UTF-16 surrogate code units in non-unicode mode. Strada did not need
    // this bookkeeping because its source text was already indexed as UTF-16.
    // UTF16: kept although our text is UTF-16, because tsgo's positions depend on it: the high surrogate is
    // returned *without advancing*, so the second (low) atom starts at the pair's first unit (Strada: second unit).
    internal int pendingLowSurrogate;

    internal RegExpParser(Scanner scanner, int end, RegularExpressionFlags regExpFlags, bool anyUnicodeMode, bool unicodeSetsMode, bool annexB, bool namedCaptureGroups)
    {
        this.scanner = scanner;
        this.end = end;
        this.regExpFlags = regExpFlags;
        this.anyUnicodeMode = anyUnicodeMode;
        this.unicodeSetsMode = unicodeSetsMode;
        this.annexB = annexB;
        this.namedCaptureGroups = namedCaptureGroups;
    }

    internal int pos() => scanner.st.pos;

    internal void setPos(int v) => scanner.st.pos = v;

    internal void incPos(int n) => scanner.st.pos += n;

    internal int @char() => scanner.@char();

    internal int charAt(int pos) => scanner.charAt(pos - this.pos());

    internal void error(Message msg, int pos, int length, params ReadOnlySpan<object> args) => scanner.errorAt(msg, pos, length, args);

    internal string text() => scanner.text;

    // PERF: C#-only. Go's string(ch) for an ASCII rune does not allocate; cache the 128 one-unit strings.
    private static readonly string[] s_asciiStrings = createAsciiStrings();

    private static string[] createAsciiStrings()
    {
        var result = new string[CharUtil.RuneSelf];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = ((char)i).ToString();
        }
        return result;
    }

    /// <summary>
    /// Go: <c>string(ch)</c> for a rune; out-of-range runes (including -1) become U+FFFD.
    /// UTF16: a lone surrogate is kept as that unit (Go would give U+FFFD, but Go text never yields one here).
    /// </summary>
    internal static string runeString(int ch)
    {
        if ((uint)ch < (uint)CharUtil.RuneSelf)
        {
            return s_asciiStrings[ch];
        }
        if (ch < 0)
        {
            return "\uFFFD";
        }
        return CharUtil.FromCodePoint(ch);
    }

    internal static int compareDecimalStrings(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        if (a.IsEmpty)
        {
            a = "0";
        }
        if (b.IsEmpty)
        {
            b = "0";
        }
        if (a.Length != b.Length)
        {
            if (a.Length < b.Length)
            {
                return -1;
            }
            return 1;
        }
        // Go: strings.Compare; the operands are ASCII digits, so ordinal order is byte order.
        return Math.Sign(a.SequenceCompareTo(b));
    }

    // Disjunction ::= Alternative ('|' Alternative)*
    internal void scanDisjunction(bool isInGroup)
    {
        // Names defined by any of this disjunction's alternatives. Since exactly one
        // alternative is chosen at runtime, these names are unioned together (rather
        // than intersected) and, when this disjunction is nested inside a group,
        // bubbled up into the enclosing alternative's scope once the group closes.
        // This ensures a name defined inside a nested group (e.g. `(?:(?<a>x))`) is
        // still visible to a duplicate check for a sibling group later in the same
        // enclosing alternative (e.g. `(?:(?<a>x))(?<a>z)`).
        HashSet<string> disjunctionNames = null; // Go: collections.Set[string] (zero value is empty)
        while (true)
        {
            namedCapturingGroups.Add(null);
            scanAlternative(isInGroup);
            var alternativeNames = namedCapturingGroups[^1];
            namedCapturingGroups.RemoveAt(namedCapturingGroups.Count - 1);
            if (alternativeNames != null)
            {
                disjunctionNames ??= new HashSet<string>(StringComparer.Ordinal);
                disjunctionNames.UnionWith(alternativeNames);
            }
            if (@char() != '|')
            {
                break;
            }
            incPos(1);
        }
        if (isInGroup && namedCapturingGroups.Count > 0 && disjunctionNames != null)
        {
            var parentScope = namedCapturingGroups[^1] ??= new HashSet<string>(StringComparer.Ordinal);
            parentScope.UnionWith(disjunctionNames);
        }
    }

    // Alternative ::= Term*
    // Term ::=
    //
    //	| Assertion
    //	| Atom Quantifier?
    //
    // Assertion ::=
    //
    //	| '^'
    //	| '$'
    //	| '\b'
    //	| '\B'
    //	| '(?=' Disjunction ')'
    //	| '(?!' Disjunction ')'
    //	| '(?<=' Disjunction ')'
    //	| '(?<!' Disjunction ')'
    //
    // Quantifier ::= QuantifierPrefix '?'?
    // QuantifierPrefix ::=
    //
    //	| '*'
    //	| '+'
    //	| '?'
    //	| '{' DecimalDigits (',' DecimalDigits?)? '}'
    //
    // Atom ::=
    //
    //	| PatternCharacter
    //	| '.'
    //	| '\' AtomEscape
    //	| CharacterClass
    //	| '(?<' RegExpIdentifierName '>' Disjunction ')'
    //	| '(?' RegularExpressionFlags ('-' RegularExpressionFlags)? ':' Disjunction ')'
    //
    // CharacterClass ::= unicodeMode
    //
    //	? '[' ClassRanges ']'
    //	: '[' ClassSetExpression ']'
    internal void scanAlternative(bool isInGroup)
    {
        var isPreviousTermQuantifiable = false;
        while (pos() < end)
        {
            var start = pos();
            var ch = @char();
            switch (ch)
            {
                case '^':
                case '$':
                    incPos(1);
                    isPreviousTermQuantifiable = false;
                    break;
                case '\\':
                    incPos(1);
                    switch (@char())
                    {
                        case 'b':
                        case 'B':
                            incPos(1);
                            isPreviousTermQuantifiable = false;
                            break;
                        default:
                            scanAtomEscape();
                            isPreviousTermQuantifiable = true;
                            break;
                    }
                    break;
                case '(':
                    incPos(1);
                    if (@char() == '?')
                    {
                        incPos(1);
                        switch (@char())
                        {
                            case '=':
                            case '!':
                                incPos(1);
                                // In Annex B, `(?=Disjunction)` and `(?!Disjunction)` are quantifiable
                                isPreviousTermQuantifiable = !anyUnicodeModeOrNonAnnexB;
                                break;
                            case '<':
                                var groupNameStart = pos();
                                incPos(1);
                                switch (@char())
                                {
                                    case '=':
                                    case '!':
                                        incPos(1);
                                        isPreviousTermQuantifiable = false;
                                        break;
                                    default:
                                        scanGroupName(false /*isReference*/);
                                        scanExpectedChar('>');
                                        if (scanner.languageVersion() < ScriptTarget.ES2018)
                                        {
                                            error(Diagnostics.Named_capturing_groups_are_only_available_when_targeting_ES2018_or_later, groupNameStart, pos() - groupNameStart);
                                        }
                                        numberOfCapturingGroups++;
                                        isPreviousTermQuantifiable = true;
                                        break;
                                }
                                break;
                            default:
                                var flagsStart = pos();
                                var setFlags = scanPatternModifiers(RegularExpressionFlags.None);
                                if (@char() == '-')
                                {
                                    incPos(1);
                                    scanPatternModifiers(setFlags);
                                    if (pos() == flagsStart + 1)
                                    {
                                        error(Diagnostics.Subpattern_flags_must_be_present_when_there_is_a_minus_sign, flagsStart, pos() - flagsStart);
                                    }
                                }
                                // Modifier characters were consumed, so this is `(?flags:` rather than a plain `(?:` group.
                                if (pos() != flagsStart && scanner.languageVersion() < ScriptTarget.ES2025)
                                {
                                    error(Diagnostics.Regular_expression_pattern_modifiers_are_only_available_when_targeting_0_or_later, flagsStart, pos() - flagsStart, ScriptTarget.ES2025.String().ToLowerInvariant());
                                }
                                scanExpectedChar(':');
                                isPreviousTermQuantifiable = true;
                                break;
                        }
                    }
                    else
                    {
                        numberOfCapturingGroups++;
                        isPreviousTermQuantifiable = true;
                    }
                    scanDisjunction(true /*isInGroup*/);
                    scanExpectedChar(')');
                    break;
                case '{':
                {
                    incPos(1);
                    var digitsStart = pos();
                    var minStr = scanDigits();
                    if (!anyUnicodeModeOrNonAnnexB && minStr.IsEmpty)
                    {
                        isPreviousTermQuantifiable = true;
                        continue;
                    }
                    if (@char() == ',')
                    {
                        incPos(1);
                        var maxStr = scanDigits();
                        if (minStr.IsEmpty)
                        {
                            if (!maxStr.IsEmpty || @char() == '}')
                            {
                                error(Diagnostics.Incomplete_quantifier_Digit_expected, digitsStart, 0);
                            }
                            else
                            {
                                error(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, start, 1, runeString(ch));
                                isPreviousTermQuantifiable = true;
                                continue;
                            }
                        }
                        else if (!maxStr.IsEmpty)
                        {
                            if (compareDecimalStrings(minStr, maxStr) > 0 && (anyUnicodeModeOrNonAnnexB || @char() == '}'))
                            {
                                error(Diagnostics.Numbers_out_of_order_in_quantifier, digitsStart, pos() - digitsStart);
                            }
                        }
                    }
                    else if (minStr.IsEmpty)
                    {
                        if (anyUnicodeModeOrNonAnnexB)
                        {
                            error(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, start, 1, runeString(ch));
                        }
                        isPreviousTermQuantifiable = true;
                        continue;
                    }
                    if (@char() != '}')
                    {
                        if (anyUnicodeModeOrNonAnnexB)
                        {
                            error(Diagnostics.X_0_expected, pos(), 0, "}");
                            incPos(-1);
                        }
                        else
                        {
                            isPreviousTermQuantifiable = true;
                            continue;
                        }
                    }
                    goto case '*';
                }
                case '*':
                case '+':
                case '?':
                    incPos(1);
                    if (@char() == '?')
                    {
                        // Non-greedy
                        incPos(1);
                    }
                    if (!isPreviousTermQuantifiable)
                    {
                        error(Diagnostics.There_is_nothing_available_for_repetition, start, pos() - start);
                    }
                    isPreviousTermQuantifiable = false;
                    break;
                case '.':
                    incPos(1);
                    isPreviousTermQuantifiable = true;
                    break;
                case '[':
                    incPos(1);
                    if (unicodeSetsMode)
                    {
                        scanClassSetExpression();
                    }
                    else
                    {
                        scanClassRanges();
                        pendingLowSurrogate = 0;
                    }
                    scanExpectedChar(']');
                    isPreviousTermQuantifiable = true;
                    break;
                case ')':
                    if (isInGroup)
                    {
                        return;
                    }
                    goto case ']';
                case ']':
                case '}':
                    if (anyUnicodeModeOrNonAnnexB || ch == ')')
                    {
                        error(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, pos(), 1, runeString(ch));
                    }
                    incPos(1);
                    isPreviousTermQuantifiable = true;
                    break;
                case '/':
                case '|':
                    return;
                default:
                    scanSourceCharacter();
                    isPreviousTermQuantifiable = true;
                    break;
            }
        }
    }

    internal RegularExpressionFlags scanPatternModifiers(RegularExpressionFlags currFlags)
    {
        while (pos() < end)
        {
            var ch = CharUtil.CodePointAt(text(), pos(), out var size);
            if (ch == CharUtil.RuneError || !IsIdentifierPart(ch))
            {
                break;
            }
            var flag = Scanner.charCodeToRegExpFlag(ch);
            if (flag == RegularExpressionFlags.None)
            {
                error(Diagnostics.Unknown_regular_expression_flag, pos(), size);
            }
            else if ((currFlags & flag) != 0)
            {
                error(Diagnostics.Duplicate_regular_expression_flag, pos(), size);
            }
            else if ((flag & RegularExpressionFlags.Modifiers) == 0)
            {
                error(Diagnostics.This_regular_expression_flag_cannot_be_toggled_within_a_subpattern, pos(), size);
            }
            else
            {
                // Modifier syntax itself requires ES2025, which is later than any flag that can appear
                // here, so the group's own diagnostic already covers availability.
                currFlags |= flag;
            }
            incPos(size);
        }
        return currFlags;
    }

    // AtomEscape ::=
    //
    //	| DecimalEscape
    //	| CharacterClassEscape
    //	| CharacterEscape
    //	| 'k<' RegExpIdentifierName '>'
    internal void scanAtomEscape()
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '\\');
        switch (@char())
        {
            case 'k':
                incPos(1);
                if (@char() == '<')
                {
                    incPos(1);
                    scanGroupName(true /*isReference*/);
                    scanExpectedChar('>');
                }
                else if (anyUnicodeModeOrNonAnnexB || namedCaptureGroups)
                {
                    error(Diagnostics.X_k_must_be_followed_by_a_capturing_group_name_enclosed_in_angle_brackets, pos() - 2, 2);
                }
                break;
            case 'q':
                if (unicodeSetsMode)
                {
                    incPos(1);
                    error(Diagnostics.X_q_is_only_available_inside_character_class, pos() - 2, 2);
                    return;
                }
                goto default;
            default:
                if (!scanCharacterClassEscape() && !scanDecimalEscape())
                {
                    // Regex literals cannot contain line breaks here, so a character escape must consume something.
                    Debug.Assert(scanCharacterEscape(true /*atomEscape*/) != "");
                }
                break;
        }
    }

    // DecimalEscape ::= [1-9] [0-9]*
    internal bool scanDecimalEscape()
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '\\');
        var ch = @char();
        if (ch >= '1' && ch <= '9')
        {
            var start = pos();
            var digits = scanDigits();
            // Go: strconv.Atoi (64-bit int); on overflow the error path uses math.MaxInt.
            if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var val))
            {
                val = long.MaxValue;
            }
            (decimalEscapes ??= []).Add(new DecimalEscapeValue(start, pos(), val));
            return true;
        }
        return false;
    }

    // CharacterEscape ::=
    //
    //	| `c` ControlLetter
    //	| IdentityEscape
    //	| (Other sequences handled by `scanEscapeSequence`)
    //
    // IdentityEscape ::=
    //
    //	| '^' | '$' | '/' | '\' | '.' | '*' | '+' | '?' | '(' | ')' | '[' | ']' | '{' | '}' | '|'
    //	| [~AnyUnicodeMode] (any other non-identifier characters)
    internal string scanCharacterEscape(bool atomEscape)
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '\\');
        var ch = @char();
        switch (ch)
        {
            case -1:
                error(Diagnostics.Undetermined_character_escape, pos() - 1, 1);
                return "\\";
            case 'c':
                incPos(1);
                ch = @char();
                if (StringUtil.IsASCIILetter(ch))
                {
                    incPos(1);
                    return runeString(ch & 0x1f);
                }
                if (anyUnicodeModeOrNonAnnexB)
                {
                    error(Diagnostics.X_c_must_be_followed_by_an_ASCII_letter, pos() - 2, 2);
                }
                else if (atomEscape)
                {
                    incPos(-1);
                    return "\\";
                }
                // UTF16: Go's char() is the first UTF-8 *byte* of a non-ASCII character, so tsgo returns
                // string(rune(leadByte)) here, and that value is what a following class range compares against.
                return runeString(goLeadByte(ch));
            case '^':
            case '$':
            case '/':
            case '\\':
            case '.':
            case '*':
            case '+':
            case '?':
            case '(':
            case ')':
            case '[':
            case ']':
            case '{':
            case '}':
            case '|':
                incPos(1);
                return runeString(ch);
            default:
                incPos(-1); // back up to include the backslash for scanEscapeSequence
                var flags = EscapeSequenceScanningFlags.RegularExpression;
                if (annexB)
                {
                    flags |= EscapeSequenceScanningFlags.AnnexB;
                }
                if (anyUnicodeMode)
                {
                    flags |= EscapeSequenceScanningFlags.AnyUnicodeMode;
                }
                if (atomEscape)
                {
                    flags |= EscapeSequenceScanningFlags.AtomEscape;
                }
                return scanner.scanEscapeSequence(flags);
        }
    }

    /// <summary>
    /// C#-only (UTF16): the value Go's byte-wise <c>char()</c> would have returned for the unit <paramref name="ch"/> at
    /// the current position, i.e. the lead byte of the UTF-8 (WTF-8 for a lone surrogate) encoding of the code point.
    /// ASCII and -1 are returned unchanged.
    /// </summary>
    private int goLeadByte(int ch)
    {
        if (ch < CharUtil.RuneSelf)
        {
            return ch;
        }
        var cp = CharUtil.CodePointAt(text(), pos(), out _);
        if (cp < 0x800)
        {
            return 0xC0 | (cp >> 6);
        }
        if (cp < 0x10000)
        {
            return 0xE0 | (cp >> 12);
        }
        return 0xF0 | (cp >> 18);
    }

    internal void scanGroupName(bool isReference)
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '<');
        scanner.st.tokenStart = pos();
        if (!scanner.scanIdentifier(0, IdentifierVariant.RegExpGroupName))
        {
            error(Diagnostics.Expected_a_capturing_group_name, pos(), 0);
        }
        else if (isReference)
        {
            (groupNameReferences ??= []).Add(new GroupNameReference(scanner.st.tokenStart, pos(), scanner.st.tokenValue));
        }
        else if (namedCapturingGroupsContains(scanner.st.tokenValue))
        {
            error(Diagnostics.Named_capturing_groups_with_the_same_name_must_be_mutually_exclusive_to_each_other, scanner.st.tokenStart, pos() - scanner.st.tokenStart);
        }
        else
        {
            // A previous definition can only have come from a mutually exclusive alternative.
            // Below ES2018 the group itself is already reported, so don't stack a second error on it.
            if (groupSpecifiers.Contains(scanner.st.tokenValue) &&
                scanner.languageVersion() >= ScriptTarget.ES2018 &&
                scanner.languageVersion() < ScriptTarget.ES2025)
            {
                error(Diagnostics.Duplicate_named_capturing_groups_are_only_available_when_targeting_0_or_later, scanner.st.tokenStart, pos() - scanner.st.tokenStart, ScriptTarget.ES2025.String().ToLowerInvariant());
            }
            if (namedCapturingGroups.Count > 0)
            {
                (namedCapturingGroups[^1] ??= new HashSet<string>(StringComparer.Ordinal)).Add(scanner.st.tokenValue);
            }
            groupSpecifiers.Add(scanner.st.tokenValue);
        }
    }

    internal bool namedCapturingGroupsContains(string name)
    {
        foreach (var group in namedCapturingGroups)
        {
            if (group != null && group.Contains(name))
            {
                return true;
            }
        }
        return false;
    }

    internal bool isClassContentExit(int ch) => ch == ']' || pos() >= end;

    // ClassRanges ::= '^'? (ClassAtom ('-' ClassAtom)?)*
    internal void scanClassRanges()
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '[');
        pendingLowSurrogate = 0;
        if (@char() == '^')
        {
            incPos(1);
        }
        while (pos() < end)
        {
            var ch = @char();
            if (isClassContentExit(ch))
            {
                return;
            }
            var minStart = pos();
            var minCharacter = scanClassAtom();
            if (@char() == '-')
            {
                incPos(1);
                ch = @char();
                if (isClassContentExit(ch))
                {
                    return;
                }
                if (minCharacter == "" && anyUnicodeModeOrNonAnnexB)
                {
                    error(Diagnostics.A_character_class_range_must_not_be_bounded_by_another_character_class, minStart, pos() - 1 - minStart);
                }
                var maxStart = pos();
                var maxCharacter = scanClassAtom();
                if (maxCharacter == "" && anyUnicodeModeOrNonAnnexB)
                {
                    error(Diagnostics.A_character_class_range_must_not_be_bounded_by_another_character_class, maxStart, pos() - maxStart);
                    continue;
                }
                if (minCharacter == "")
                {
                    continue;
                }
                // UTF16: Go decodes one rune (or one CESU-8 lone-surrogate sentinel) and checks it spans the whole
                // string; for UTF-16 strings that is "the string is exactly one code point (or one lone surrogate)".
                var (minCharacterValue, minSize) = StringUtil.DecodeJSStringRune(minCharacter);
                var (maxCharacterValue, maxSize) = StringUtil.DecodeJSStringRune(maxCharacter);
                if (minCharacter.Length == minSize && maxCharacter.Length == maxSize && minCharacterValue > maxCharacterValue)
                {
                    error(Diagnostics.Range_out_of_order_in_character_class, minStart, pos() - minStart);
                }
            }
        }
    }

    // Static Semantics: MayContainStrings
    //     ClassUnion: ClassSetOperands.some(ClassSetOperand => ClassSetOperand.MayContainStrings)
    //     ClassIntersection: ClassSetOperands.every(ClassSetOperand => ClassSetOperand.MayContainStrings)
    //     ClassSubtraction: ClassSetOperands[0].MayContainStrings
    //     ClassSetOperand:
    //         || ClassStringDisjunctionContents.MayContainStrings
    //         || CharacterClassEscape.UnicodePropertyValueExpression.LoneUnicodePropertyNameOrValue.MayContainStrings
    //     ClassStringDisjunctionContents: ClassStrings.some(ClassString => ClassString.ClassSetCharacters.length !== 1)
    //     LoneUnicodePropertyNameOrValue: isBinaryUnicodePropertyOfStrings(LoneUnicodePropertyNameOrValue)

    // ClassSetExpression ::= '^'? (ClassUnion | ClassIntersection | ClassSubtraction)
    // ClassUnion ::= (ClassSetRange | ClassSetOperand)*
    // ClassIntersection ::= ClassSetOperand ('&&' ClassSetOperand)+
    // ClassSubtraction ::= ClassSetOperand ('--' ClassSetOperand)+
    // ClassSetRange ::= ClassSetCharacter '-' ClassSetCharacter
    internal void scanClassSetExpression()
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '[');
        var isCharacterComplement = false;
        if (@char() == '^')
        {
            incPos(1);
            isCharacterComplement = true;
        }
        var expressionMayContainStrings = false;
        var ch = @char();
        if (isClassContentExit(ch))
        {
            return;
        }
        var start = pos();
        var operand = "";
        // UTF16: Go slices two bytes; it only matters when both are ASCII, which are two units here too.
        ReadOnlySpan<char> twoChars = default;
        if (pos() + 1 < end)
        {
            twoChars = text().AsSpan(pos(), 2);
        }
        if (twoChars is "--" or "&&")
        {
            error(Diagnostics.Expected_a_class_set_operand, pos(), 0);
            mayContainStrings = false;
        }
        else
        {
            operand = scanClassSetOperand();
        }
        switch (@char())
        {
            case '-':
                if (pos() + 1 < end && charAt(pos() + 1) == '-')
                {
                    if (isCharacterComplement && mayContainStrings)
                    {
                        error(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, start, pos() - start);
                    }
                    expressionMayContainStrings = mayContainStrings;
                    scanClassSetSubExpression(ClassSetExpressionType.ClassSubtraction);
                    mayContainStrings = !isCharacterComplement && expressionMayContainStrings;
                    return;
                }
                break;
            case '&':
                if (pos() + 1 < end && charAt(pos() + 1) == '&')
                {
                    scanClassSetSubExpression(ClassSetExpressionType.ClassIntersection);
                    if (isCharacterComplement && mayContainStrings)
                    {
                        error(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, start, pos() - start);
                    }
                    expressionMayContainStrings = mayContainStrings;
                    mayContainStrings = !isCharacterComplement && expressionMayContainStrings;
                    return;
                }
                break;
            default:
                if (isCharacterComplement && mayContainStrings)
                {
                    error(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, start, pos() - start);
                }
                expressionMayContainStrings = mayContainStrings;
                break;
        }
        while (pos() < end)
        {
            ch = @char();
            switch (ch)
            {
                case '-':
                    incPos(1);
                    ch = @char();
                    if (isClassContentExit(ch))
                    {
                        mayContainStrings = !isCharacterComplement && expressionMayContainStrings;
                        return;
                    }
                    if (ch == '-')
                    {
                        incPos(1);
                        error(Diagnostics.Operators_must_not_be_mixed_within_a_character_class_Wrap_it_in_a_nested_class_instead, pos() - 2, 2);
                        start = pos() - 2;
                        operand = text().Substring(start, pos() - start);
                        continue;
                    }
                    else
                    {
                        if (operand == "")
                        {
                            error(Diagnostics.A_character_class_range_must_not_be_bounded_by_another_character_class, start, pos() - 1 - start);
                        }
                        var secondStart = pos();
                        var secondOperand = scanClassSetOperand();
                        if (isCharacterComplement && mayContainStrings)
                        {
                            error(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, secondStart, pos() - secondStart);
                        }
                        expressionMayContainStrings = expressionMayContainStrings || mayContainStrings;
                        if (secondOperand == "")
                        {
                            error(Diagnostics.A_character_class_range_must_not_be_bounded_by_another_character_class, secondStart, pos() - secondStart);
                        }
                        else if (operand != "")
                        {
                            // UTF16: see scanClassRanges.
                            var (minCharacterValue, minSize) = StringUtil.DecodeJSStringRune(operand);
                            var (maxCharacterValue, maxSize) = StringUtil.DecodeJSStringRune(secondOperand);
                            if (operand.Length == minSize && secondOperand.Length == maxSize && minCharacterValue > maxCharacterValue)
                            {
                                error(Diagnostics.Range_out_of_order_in_character_class, start, pos() - start);
                            }
                        }
                    }
                    break;
                case '&':
                    if (pos() + 1 < end && charAt(pos() + 1) == '&')
                    {
                        start = pos();
                        incPos(2);
                        error(Diagnostics.Operators_must_not_be_mixed_within_a_character_class_Wrap_it_in_a_nested_class_instead, pos() - 2, 2);
                        if (@char() == '&')
                        {
                            error(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, pos(), 1, runeString(ch));
                            incPos(1);
                        }
                        operand = text().Substring(start, pos() - start);
                        continue;
                    }
                    break;
            }
            if (isClassContentExit(@char()))
            {
                break;
            }
            start = pos();
            twoChars = default;
            if (pos() + 1 < end)
            {
                twoChars = text().AsSpan(pos(), 2);
            }
            if (twoChars is "--" or "&&")
            {
                error(Diagnostics.Operators_must_not_be_mixed_within_a_character_class_Wrap_it_in_a_nested_class_instead, pos(), 2);
                incPos(2);
                operand = text().Substring(start, pos() - start);
            }
            else
            {
                operand = scanClassSetOperand();
                if (isCharacterComplement && mayContainStrings)
                {
                    error(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, start, pos() - start);
                }
                expressionMayContainStrings = expressionMayContainStrings || mayContainStrings;
            }
        }
        mayContainStrings = !isCharacterComplement && expressionMayContainStrings;
    }

    internal void scanClassSetSubExpression(ClassSetExpressionType expressionType)
    {
        var expressionMayContainStrings = mayContainStrings;
        while (pos() < end)
        {
            var ch = @char();
            if (isClassContentExit(ch))
            {
                break;
            }
            switch (ch)
            {
                case '-':
                    incPos(1);
                    if (@char() == '-')
                    {
                        incPos(1);
                        if (expressionType != ClassSetExpressionType.ClassSubtraction)
                        {
                            error(Diagnostics.Operators_must_not_be_mixed_within_a_character_class_Wrap_it_in_a_nested_class_instead, pos() - 2, 2);
                        }
                    }
                    else
                    {
                        error(Diagnostics.Operators_must_not_be_mixed_within_a_character_class_Wrap_it_in_a_nested_class_instead, pos() - 1, 1);
                    }
                    break;
                case '&':
                    incPos(1);
                    if (@char() == '&')
                    {
                        incPos(1);
                        if (expressionType != ClassSetExpressionType.ClassIntersection)
                        {
                            error(Diagnostics.Operators_must_not_be_mixed_within_a_character_class_Wrap_it_in_a_nested_class_instead, pos() - 2, 2);
                        }
                        if (@char() == '&')
                        {
                            error(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, pos(), 1, runeString(ch));
                            incPos(1);
                        }
                    }
                    else
                    {
                        error(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, pos() - 1, 1, runeString(ch));
                    }
                    break;
                default:
                    switch (expressionType)
                    {
                        case ClassSetExpressionType.ClassSubtraction:
                            error(Diagnostics.X_0_expected, pos(), 0, "--");
                            break;
                        case ClassSetExpressionType.ClassIntersection:
                            error(Diagnostics.X_0_expected, pos(), 0, "&&");
                            break;
                    }
                    break;
            }
            ch = @char();
            if (isClassContentExit(ch))
            {
                error(Diagnostics.Expected_a_class_set_operand, pos(), 0);
                break;
            }
            scanClassSetOperand();
            if (expressionType == ClassSetExpressionType.ClassIntersection)
            {
                expressionMayContainStrings = expressionMayContainStrings && mayContainStrings;
            }
        }
        mayContainStrings = expressionMayContainStrings;
    }

    // ClassSetOperand ::=
    //
    //	| '[' ClassSetExpression ']'
    //	| '\' CharacterClassEscape
    //	| '\q{' ClassStringDisjunctionContents '}'
    //	| ClassSetCharacter
    internal string scanClassSetOperand()
    {
        mayContainStrings = false;
        switch (@char())
        {
            case '[':
                incPos(1);
                scanClassSetExpression();
                scanExpectedChar(']');
                return "";
            case '\\':
                incPos(1);
                if (scanCharacterClassEscape())
                {
                    return "";
                }
                else if (@char() == 'q')
                {
                    incPos(1);
                    if (@char() == '{')
                    {
                        incPos(1);
                        scanClassStringDisjunctionContents();
                        scanExpectedChar('}');
                        return "";
                    }
                    else
                    {
                        error(Diagnostics.X_q_must_be_followed_by_string_alternatives_enclosed_in_braces, pos() - 2, 2);
                        return "q";
                    }
                }
                incPos(-1);
                goto default;
            default:
                return scanClassSetCharacter();
        }
    }

    // ClassStringDisjunctionContents ::= ClassSetCharacter* ('|' ClassSetCharacter*)*
    internal void scanClassStringDisjunctionContents()
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '{');
        var characterCount = 0;
        while (pos() < end)
        {
            var ch = @char();
            switch (ch)
            {
                case '}':
                    if (characterCount != 1)
                    {
                        mayContainStrings = true;
                    }
                    return;
                case '|':
                    if (characterCount != 1)
                    {
                        mayContainStrings = true;
                    }
                    incPos(1);
                    characterCount = 0;
                    break;
                default:
                    scanClassSetCharacter();
                    characterCount++;
                    break;
            }
        }
    }

    // ClassSetCharacter ::=
    //
    //	| SourceCharacter -- ClassSetSyntaxCharacter -- ClassSetReservedDoublePunctuator
    //	| '\' (CharacterEscape | ClassSetReservedPunctuator | 'b')
    internal string scanClassSetCharacter()
    {
        var ch = @char();
        if (ch == '\\')
        {
            incPos(1);
            var innerCh = @char();
            switch (innerCh)
            {
                case 'b':
                    incPos(1);
                    return "\b";
                case '&':
                case '-':
                case '!':
                case '#':
                case '%':
                case ',':
                case ':':
                case ';':
                case '<':
                case '=':
                case '>':
                case '@':
                case '`':
                case '~':
                    incPos(1);
                    return runeString(innerCh);
                default:
                    return scanCharacterEscape(false /*atomEscape*/);
            }
        }
        else if (pos() + 1 < end && ch == charAt(pos() + 1))
        {
            switch (ch)
            {
                case '&':
                case '!':
                case '#':
                case '%':
                case '*':
                case '+':
                case ',':
                case '.':
                case ':':
                case ';':
                case '<':
                case '=':
                case '>':
                case '?':
                case '@':
                case '`':
                case '~':
                    error(Diagnostics.A_character_class_must_not_contain_a_reserved_double_punctuator_Did_you_mean_to_escape_it_with_backslash, pos(), 2);
                    incPos(2);
                    return text().Substring(pos() - 2, 2);
            }
        }
        switch (ch)
        {
            case '/':
            case '(':
            case ')':
            case '[':
            case ']':
            case '{':
            case '}':
            case '-':
            case '|':
                error(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, pos(), 1, runeString(ch));
                incPos(1);
                return runeString(ch);
        }
        return scanSourceCharacter();
    }

    // ClassAtom ::=
    //
    //	| SourceCharacter but not one of '\' or ']'
    //	| '\' ClassEscape
    //
    // ClassEscape ::=
    //
    //	| 'b'
    //	| '-'
    //	| CharacterClassEscape
    //	| CharacterEscape
    internal string scanClassAtom()
    {
        if (@char() == '\\')
        {
            incPos(1);
            var ch = @char();
            switch (ch)
            {
                case 'b':
                    incPos(1);
                    return "\b";
                case '-':
                    incPos(1);
                    return runeString(ch);
                default:
                    if (scanCharacterClassEscape())
                    {
                        return "";
                    }
                    return scanCharacterEscape(false /*atomEscape*/);
            }
        }
        else
        {
            return scanSourceCharacter();
        }
    }

    // CharacterClassEscape ::=
    //
    //	| 'd' | 'D' | 's' | 'S' | 'w' | 'W'
    //	| [+AnyUnicodeMode] ('P' | 'p') '{' UnicodePropertyValueExpression '}'
    internal bool scanCharacterClassEscape()
    {
        Debug.Assert(pos() > 0 && text()[pos() - 1] == '\\');
        var isCharacterComplement = false;
        var start = pos() - 1;
        var ch = @char();
        switch (ch)
        {
            case 'd':
            case 'D':
            case 's':
            case 'S':
            case 'w':
            case 'W':
                incPos(1);
                return true;
            case 'P':
                isCharacterComplement = true;
                goto case 'p';
            case 'p':
                incPos(1);
                if (@char() == '{')
                {
                    incPos(1);
                    var propertyNameOrValueStart = pos();
                    var propertyNameOrValue = scanWordCharacters();
                    if (@char() == '=')
                    {
                        // Go: nonBinaryUnicodeProperties[propertyNameOrValue] ("" when absent).
                        if (!nonBinaryUnicodePropertiesBySpan.TryGetValue(propertyNameOrValue, out var propertyName))
                        {
                            propertyName = "";
                        }
                        if (pos() == propertyNameOrValueStart)
                        {
                            error(Diagnostics.Expected_a_Unicode_property_name, pos(), 0);
                        }
                        else if (propertyName == "")
                        {
                            error(Diagnostics.Unknown_Unicode_property_name, propertyNameOrValueStart, pos() - propertyNameOrValueStart);
                            var suggestion = getSpellingSuggestionForUnicodePropertyName(propertyNameOrValue.ToString());
                            if (!string.IsNullOrEmpty(suggestion))
                            {
                                error(Diagnostics.Did_you_mean_0, propertyNameOrValueStart, pos() - propertyNameOrValueStart, suggestion);
                            }
                        }
                        incPos(1);
                        var propertyValueStart = pos();
                        var propertyValue = scanWordCharacters();
                        if (pos() == propertyValueStart)
                        {
                            error(Diagnostics.Expected_a_Unicode_property_value, pos(), 0);
                        }
                        else if (propertyName != "")
                        {
                            valuesOfNonBinaryUnicodeProperties.TryGetValue(propertyName, out var values);
                            if (values != null && !unicodePropertySetHas(values, propertyValue))
                            {
                                error(Diagnostics.Unknown_Unicode_property_value, propertyValueStart, pos() - propertyValueStart);
                                var suggestion = getSpellingSuggestionForUnicodePropertyValue(propertyName, propertyValue.ToString());
                                if (!string.IsNullOrEmpty(suggestion))
                                {
                                    error(Diagnostics.Did_you_mean_0, propertyValueStart, pos() - propertyValueStart, suggestion);
                                }
                            }
                        }
                    }
                    else
                    {
                        if (pos() == propertyNameOrValueStart)
                        {
                            error(Diagnostics.Expected_a_Unicode_property_name_or_value, pos(), 0);
                        }
                        else if (unicodePropertySetHas(binaryUnicodePropertiesOfStrings, propertyNameOrValue))
                        {
                            if (!unicodeSetsMode)
                            {
                                error(Diagnostics.Any_Unicode_property_that_would_possibly_match_more_than_a_single_character_is_only_available_when_the_Unicode_Sets_v_flag_is_set, propertyNameOrValueStart, pos() - propertyNameOrValueStart);
                            }
                            else if (isCharacterComplement)
                            {
                                error(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, propertyNameOrValueStart, pos() - propertyNameOrValueStart);
                            }
                            else
                            {
                                mayContainStrings = true;
                            }
                        }
                        else if (!unicodePropertySetHas(valuesOfNonBinaryUnicodeProperties["General_Category"], propertyNameOrValue) && !unicodePropertySetHas(binaryUnicodeProperties, propertyNameOrValue))
                        {
                            error(Diagnostics.Unknown_Unicode_property_name_or_value, propertyNameOrValueStart, pos() - propertyNameOrValueStart);
                            var suggestion = getSpellingSuggestionForUnicodePropertyNameOrValue(propertyNameOrValue.ToString());
                            if (!string.IsNullOrEmpty(suggestion))
                            {
                                error(Diagnostics.Did_you_mean_0, propertyNameOrValueStart, pos() - propertyNameOrValueStart, suggestion);
                            }
                        }
                    }
                    scanExpectedChar('}');
                    if (!anyUnicodeMode)
                    {
                        error(Diagnostics.Unicode_property_value_expressions_are_only_available_when_the_Unicode_u_flag_or_the_Unicode_Sets_v_flag_is_set, start, pos() - start);
                    }
                }
                else if (anyUnicodeModeOrNonAnnexB)
                {
                    error(Diagnostics.X_0_must_be_followed_by_a_Unicode_property_value_expression_enclosed_in_braces, pos() - 2, 2, runeString(ch));
                }
                else
                {
                    incPos(-1);
                    return false;
                }
                return true;
        }
        return false;
    }

    internal string getSpellingSuggestionForUnicodePropertyName(string name)
    {
        // Go iterates maps.Keys (random order); GetSpellingSuggestion breaks distance ties by string order, so the
        // result does not depend on candidate order.
        return CoreUtil.GetSpellingSuggestionForStrings(name, nonBinaryUnicodeProperties.Keys);
    }

    internal string getSpellingSuggestionForUnicodePropertyValue(string propertyName, string value)
    {
        if (!valuesOfNonBinaryUnicodeProperties.TryGetValue(propertyName, out var values) || values == null)
        {
            return "";
        }
        return CoreUtil.GetSpellingSuggestionForStrings(value, values);
    }

    internal string getSpellingSuggestionForUnicodePropertyNameOrValue(string name)
    {
        return CoreUtil.GetSpellingSuggestionForStrings(name, s_unicodePropertyNameOrValueCandidates ??= concatenateUnicodePropertyNameOrValueCandidates());
    }

    // Go: core.ConcatenateSeq(General_Category values, binaryUnicodeProperties, binaryUnicodePropertiesOfStrings),
    // built once here (cold path; order is irrelevant, see getSpellingSuggestionForUnicodePropertyName).
    private static string[] s_unicodePropertyNameOrValueCandidates;

    private static string[] concatenateUnicodePropertyNameOrValueCandidates()
    {
        var generalCategory = valuesOfNonBinaryUnicodeProperties["General_Category"].Items;
        var binary = binaryUnicodeProperties.Items;
        var ofStrings = binaryUnicodePropertiesOfStrings.Items;
        var result = new string[generalCategory.Length + binary.Length + ofStrings.Length];
        generalCategory.CopyTo(result, 0);
        binary.CopyTo(result, generalCategory.Length);
        ofStrings.CopyTo(result, generalCategory.Length + binary.Length);
        return result;
    }

    /// <summary>Go returns <c>p.text()[start:p.pos()]</c>; PERF: a span over the source (no substring).</summary>
    internal ReadOnlySpan<char> scanWordCharacters()
    {
        var start = pos();
        while (pos() < end)
        {
            var ch = @char();
            if (!isWordCharacter(ch))
            {
                break;
            }
            incPos(1);
        }
        return text().AsSpan(start, pos() - start);
    }

    internal string scanSourceCharacter()
    {
        if (pos() >= end)
        {
            return "";
        }
        if (!anyUnicodeMode)
        {
            if (pendingLowSurrogate != 0)
            {
                // Second of two surrogate code units for the same non-BMP character.
                // Now advance past the full UTF-8 sequence (the high surrogate call did not advance).
                // UTF16: the full sequence is the surrogate pair, 2 units.
                CharUtil.CodePointAt(text(), pos(), out var pendingSize);
                incPos(pendingSize);
                var low = pendingLowSurrogate;
                pendingLowSurrogate = 0;
                return StringUtil.EncodeJSStringRune(low);
            }
            var ch = CharUtil.CodePointAt(text(), pos(), out var size);
            if (size == 0)
            {
                return "";
            }
            // UTF16: Go's `ch == utf8.RuneError && size == 1` branch (an invalid UTF-8 byte, consumed raw) has no
            // UTF-16 counterpart: every unit decodes, and a lone surrogate (the closest analogue) is a single code
            // unit, which is exactly what the BMP path below returns for it.
            if (CharUtil.CharSize(ch) == 2)
            {
                // Non-BMP character: emit the high surrogate first WITHOUT advancing.
                // The low surrogate will be emitted on the next call, which also advances.
                var (high, lowSurrogate) = StringUtil.CodePointToSurrogatePair(ch);
                pendingLowSurrogate = lowSurrogate;
                return StringUtil.EncodeJSStringRune(high);
            }
            incPos(size);
            return runeString(ch);
        }
        {
            var ch = CharUtil.CodePointAt(text(), pos(), out var size);
            if (size == 0)
            {
                return "";
            }
            // UTF16: Go consumes an invalid UTF-8 byte and returns "" here. UTF-16 text has no invalid units; a lone
            // surrogate (which tsgo could only see as WTF-8, i.e. three invalid bytes) is returned as itself.
            incPos(size);
            if (size == 2)
            {
                return text().Substring(pos() - 2, 2);
            }
            return runeString(ch);
        }
    }

    internal void scanExpectedChar(int ch)
    {
        if (@char() == ch)
        {
            incPos(1);
        }
        else
        {
            error(Diagnostics.X_0_expected, pos(), 0, runeString(ch));
        }
    }

    /// <summary>
    /// PERF: Go stores the digits in <c>p.scanner.tokenValue</c> and callers read it back; here the digits are
    /// returned as a span over the source. Nothing else reads that tokenValue: <c>ReScanSlashToken</c> overwrites it
    /// after <see cref="run"/>.
    /// </summary>
    internal ReadOnlySpan<char> scanDigits()
    {
        var start = pos();
        while (pos() < end && StringUtil.IsDigit(@char()))
        {
            incPos(1);
        }
        return text().AsSpan(start, pos() - start);
    }

    internal void run()
    {
        // Regular expressions are checked more strictly when either in 'u' or 'v' mode, or
        // when not using the looser interpretation of the syntax from ECMA-262 Annex B.
        anyUnicodeModeOrNonAnnexB = anyUnicodeMode || !annexB;

        scanDisjunction(false /*isInGroup*/);

        if (groupNameReferences != null)
        {
            foreach (var reference in groupNameReferences)
            {
                if (!groupSpecifiers.Contains(reference.name))
                {
                    error(Diagnostics.There_is_no_capturing_group_named_0_in_this_regular_expression, reference.pos, reference.end - reference.pos, reference.name);
                    if (groupSpecifiers.Count > 0)
                    {
                        // Order-independent; see getSpellingSuggestionForUnicodePropertyName.
                        var suggestion = CoreUtil.GetSpellingSuggestionForStrings(reference.name, groupSpecifiers);
                        if (!string.IsNullOrEmpty(suggestion))
                        {
                            error(Diagnostics.Did_you_mean_0, reference.pos, reference.end - reference.pos, suggestion);
                        }
                    }
                }
            }
        }
        if (decimalEscapes != null)
        {
            foreach (var escape in decimalEscapes)
            {
                // Although a DecimalEscape with a value greater than the number of capturing groups
                // is treated as either a LegacyOctalEscapeSequence or an IdentityEscape in Annex B,
                // an error is nevertheless reported since it's most likely a mistake.
                if (escape.value > numberOfCapturingGroups)
                {
                    if (numberOfCapturingGroups > 0)
                    {
                        error(Diagnostics.This_backreference_refers_to_a_group_that_does_not_exist_There_are_only_0_capturing_groups_in_this_regular_expression, escape.pos, escape.end - escape.pos, numberOfCapturingGroups);
                    }
                    else
                    {
                        error(Diagnostics.This_backreference_refers_to_a_group_that_does_not_exist_There_are_no_capturing_groups_in_this_regular_expression, escape.pos, escape.end - escape.pos);
                    }
                }
            }
        }
    }
}

// C#-only tests for the port of tsc/internal/scanner/regexp.go (the regular expression checker).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using Xunit;

namespace TsSharp.Tests.ScannerTests;

public class RegExpCheckerTests
{
    private readonly record struct Diag(int Code, int Start, int Length, string Text);

    /// <summary>All diagnostics reported while rescanning the regular expression literal that starts <paramref name="text"/>.</summary>
    private static List<Diag> Check(string text, ScriptTarget target = ScriptTarget.ESNext)
    {
        var diags = new List<Diag>();
        var s = Scanner.NewScanner();
        s.SetScriptTarget(target);
        s.SetOnError((m, start, length, args) =>
            diags.Add(new Diag(m.Code(), start, length, DiagnosticsUtil.Format(m.ToString(), DiagnosticsUtil.StringifyArgs(args) ?? []))));
        s.SetText(text);
        var tok = s.Scan();
        Assert.True(tok is Kind.SlashToken or Kind.SlashEqualsToken);
        Assert.Equal(Kind.RegularExpressionLiteral, s.ReScanSlashToken(true));
        return diags;
    }

    private static Diag D(Message m, int start, int length, params ReadOnlySpan<object> args) =>
        new(m.Code(), start, length, DiagnosticsUtil.Format(m.ToString(), DiagnosticsUtil.StringifyArgs(args) ?? []));

    private static void AssertDiags(string text, ScriptTarget target, params Diag[] expected) =>
        Assert.Equal(expected, Check(text, target).ToArray());

    [Fact]
    public void NoErrors() =>
        AssertDiags(@"/^(?<year>\d{4})-(?:a|b)+?[\w\-.]*\k<year>\1$/dgimsy", ScriptTarget.ESNext);

    [Fact]
    public void InvalidFlags()
    {
        AssertDiags("/a/gx", ScriptTarget.ESNext, D(Diagnostics.Unknown_regular_expression_flag, 4, 1));
        AssertDiags("/a/gg", ScriptTarget.ESNext, D(Diagnostics.Duplicate_regular_expression_flag, 4, 1));
        AssertDiags("/a/uv", ScriptTarget.ESNext, D(Diagnostics.The_Unicode_u_flag_and_the_Unicode_Sets_v_flag_cannot_be_set_simultaneously, 4, 1));
        AssertDiags("/a/s", ScriptTarget.ES2015, D(Diagnostics.This_regular_expression_flag_is_only_available_when_targeting_0_or_later, 3, 1, "es2018"));
    }

    [Fact]
    public void UnterminatedGroupAndClass()
    {
        AssertDiags("/(a/", ScriptTarget.ESNext, D(Diagnostics.X_0_expected, 3, 0, ")"));
        AssertDiags("/[a/", ScriptTarget.ESNext, // '/' is inside the class, so the literal is unterminated and never checked
            D(Diagnostics.Unterminated_regular_expression_literal, 0, 4));
        AssertDiags("/a)/", ScriptTarget.ESNext, D(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, 2, 1, ")"));
    }

    [Fact]
    public void NamedGroups()
    {
        AssertDiags("/(?<a>x)(?<a>y)/", ScriptTarget.ESNext,
            D(Diagnostics.Named_capturing_groups_with_the_same_name_must_be_mutually_exclusive_to_each_other, 11, 1));
        AssertDiags("/(?<a>x)|(?<a>y)/", ScriptTarget.ESNext);
        AssertDiags("/(?<a>x)|(?<a>y)/", ScriptTarget.ES2018,
            D(Diagnostics.Duplicate_named_capturing_groups_are_only_available_when_targeting_0_or_later, 12, 1, "es2025"));
        // A name defined in a nested group stays visible to a later sibling in the enclosing alternative.
        AssertDiags("/(?:(?<a>x))(?<a>z)/", ScriptTarget.ESNext,
            D(Diagnostics.Named_capturing_groups_with_the_same_name_must_be_mutually_exclusive_to_each_other, 15, 1));
        AssertDiags("/(?<a>x)/", ScriptTarget.ES2015,
            D(Diagnostics.Named_capturing_groups_are_only_available_when_targeting_ES2018_or_later, 3, 3));
        AssertDiags(@"/(?<foo>x)\k<Foo>/", ScriptTarget.ESNext,
            D(Diagnostics.There_is_no_capturing_group_named_0_in_this_regular_expression, 13, 3, "Foo"),
            D(Diagnostics.Did_you_mean_0, 13, 3, "foo"));
        AssertDiags(@"/\k<a>/", ScriptTarget.ESNext,
            D(Diagnostics.There_is_no_capturing_group_named_0_in_this_regular_expression, 4, 1, "a"));
        AssertDiags("/(?<>x)/", ScriptTarget.ESNext, D(Diagnostics.Expected_a_capturing_group_name, 4, 0));
    }

    [Fact]
    public void Backreferences()
    {
        AssertDiags(@"/(a)\2/", ScriptTarget.ESNext,
            D(Diagnostics.This_backreference_refers_to_a_group_that_does_not_exist_There_are_only_0_capturing_groups_in_this_regular_expression, 5, 1, 1));
        AssertDiags(@"/\1/", ScriptTarget.ESNext,
            D(Diagnostics.This_backreference_refers_to_a_group_that_does_not_exist_There_are_no_capturing_groups_in_this_regular_expression, 2, 1));
        AssertDiags(@"/(a)\99999999999999999999/", ScriptTarget.ESNext,
            D(Diagnostics.This_backreference_refers_to_a_group_that_does_not_exist_There_are_only_0_capturing_groups_in_this_regular_expression, 5, 20, 1));
    }

    [Fact]
    public void Quantifiers()
    {
        AssertDiags("/a{2,1}/", ScriptTarget.ESNext, D(Diagnostics.Numbers_out_of_order_in_quantifier, 3, 3));
        AssertDiags("/a{002,10}/", ScriptTarget.ESNext);
        AssertDiags("/a**/", ScriptTarget.ESNext, D(Diagnostics.There_is_nothing_available_for_repetition, 3, 1));
        AssertDiags("/a{,5}/u", ScriptTarget.ESNext, D(Diagnostics.Incomplete_quantifier_Digit_expected, 3, 0));
        AssertDiags("/a{/", ScriptTarget.ESNext); // Annex B: a lone '{' is a pattern character
        AssertDiags("/a{/u", ScriptTarget.ESNext, D(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, 2, 1, "{"));
    }

    [Fact]
    public void PatternModifiers()
    {
        AssertDiags("/(?i-i:a)/", ScriptTarget.ESNext, D(Diagnostics.Duplicate_regular_expression_flag, 5, 1));
        AssertDiags("/(?g:a)/", ScriptTarget.ESNext, D(Diagnostics.This_regular_expression_flag_cannot_be_toggled_within_a_subpattern, 3, 1));
        AssertDiags("/(?-:a)/", ScriptTarget.ESNext, D(Diagnostics.Subpattern_flags_must_be_present_when_there_is_a_minus_sign, 3, 1));
        AssertDiags("/(?i:a)/", ScriptTarget.ES2022,
            D(Diagnostics.Regular_expression_pattern_modifiers_are_only_available_when_targeting_0_or_later, 3, 1, "es2025"));
    }

    [Fact]
    public void UnicodePropertyNames()
    {
        AssertDiags(@"/\p{ascii}/u", ScriptTarget.ESNext,
            D(Diagnostics.Unknown_Unicode_property_name_or_value, 4, 5),
            D(Diagnostics.Did_you_mean_0, 4, 5, "ASCII"));
        AssertDiags(@"/\p{L}\P{Script=Latin}\p{gc=Lu}\p{ASCII_Hex_Digit}/u", ScriptTarget.ESNext);
        AssertDiags(@"/\p{L}/", ScriptTarget.ESNext,
            D(Diagnostics.Unicode_property_value_expressions_are_only_available_when_the_Unicode_u_flag_or_the_Unicode_Sets_v_flag_is_set, 1, 5));
        AssertDiags(@"/\p{sc=Latn}\p{Sc=Latn}/u", ScriptTarget.ESNext,
            D(Diagnostics.Unknown_Unicode_property_name, 15, 2),
            D(Diagnostics.Did_you_mean_0, 15, 2, "sc"));
        AssertDiags(@"/\p{sc=Lati}/u", ScriptTarget.ESNext,
            D(Diagnostics.Unknown_Unicode_property_value, 7, 4),
            D(Diagnostics.Did_you_mean_0, 7, 4, "Latin")); // "Latn" and "Latin" tie at distance 1; the smaller string wins
        AssertDiags(@"/\p{RGI_Emoji}/u", ScriptTarget.ESNext,
            D(Diagnostics.Any_Unicode_property_that_would_possibly_match_more_than_a_single_character_is_only_available_when_the_Unicode_Sets_v_flag_is_set, 4, 9));
        AssertDiags(@"/[\p{RGI_Emoji}]/v", ScriptTarget.ESNext);
        AssertDiags(@"/[^\p{RGI_Emoji}]/v", ScriptTarget.ESNext,
            D(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, 3, 13));
        AssertDiags(@"/\p{}/u", ScriptTarget.ESNext, D(Diagnostics.Expected_a_Unicode_property_name_or_value, 4, 0));
        AssertDiags(@"/\p/u", ScriptTarget.ESNext,
            D(Diagnostics.X_0_must_be_followed_by_a_Unicode_property_value_expression_enclosed_in_braces, 1, 2, "p"));
    }

    [Fact]
    public void SurrogatesAndNonBmpCharacters()
    {
        // Non-unicode mode splits 😀 into two atoms; like tsgo (not Strada), the low-surrogate atom starts at the
        // pair's first unit, because the high surrogate is returned without advancing.
        AssertDiags("/[😀-a]/", ScriptTarget.ESNext, D(Diagnostics.Range_out_of_order_in_character_class, 2, 4));
        AssertDiags("/[😀-a]/u", ScriptTarget.ESNext, D(Diagnostics.Range_out_of_order_in_character_class, 2, 4));
        AssertDiags("/[a-😀]/", ScriptTarget.ESNext);
        AssertDiags("/[a-😀]/u", ScriptTarget.ESNext);
        // Escaped surrogate pairs combine only in a Unicode mode.
        AssertDiags(@"/[\uD83D\uDE00-a]/u", ScriptTarget.ESNext, D(Diagnostics.Range_out_of_order_in_character_class, 2, 14));
        AssertDiags(@"/[\uD83D\uDE00-a]/", ScriptTarget.ESNext, D(Diagnostics.Range_out_of_order_in_character_class, 8, 8));
        AssertDiags(@"/[\u{1F600}-a]/u", ScriptTarget.ESNext, D(Diagnostics.Range_out_of_order_in_character_class, 2, 11));
        // Group names accept \uLead\uTrail escapes even outside Unicode mode.
        AssertDiags(@"/(?<\uD835\uDC00>.)\k<𝐀>/", ScriptTarget.ESNext);
        // Non-BMP pattern modifiers are measured in UTF-16 units.
        AssertDiags("/(?𝘴:a)/", ScriptTarget.ESNext, D(Diagnostics.Unknown_regular_expression_flag, 3, 2));
    }

    [Fact]
    public void UnicodeSets()
    {
        AssertDiags("/[a&&b--c]/v", ScriptTarget.ESNext,
            D(Diagnostics.Operators_must_not_be_mixed_within_a_character_class_Wrap_it_in_a_nested_class_instead, 6, 2));
        AssertDiags("/[&&a]/v", ScriptTarget.ESNext, D(Diagnostics.Expected_a_class_set_operand, 2, 0));
        AssertDiags(@"/[\q{abc|d}]/v", ScriptTarget.ESNext);
        AssertDiags(@"/[^\q{abc}]/v", ScriptTarget.ESNext,
            D(Diagnostics.Anything_that_would_possibly_match_more_than_a_single_character_is_invalid_inside_a_negated_character_class, 3, 7));
        AssertDiags(@"/\q{a}/v", ScriptTarget.ESNext,
            D(Diagnostics.X_q_is_only_available_inside_character_class, 1, 2),
            D(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, 3, 1, "{"),
            D(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, 5, 1, "}"));
        AssertDiags("/[a--]/v", ScriptTarget.ESNext, D(Diagnostics.Expected_a_class_set_operand, 5, 0));
        AssertDiags("/[(]/v", ScriptTarget.ESNext, D(Diagnostics.Unexpected_0_Did_you_mean_to_escape_it_with_backslash, 2, 1, "("));
        AssertDiags("/[a!!b]/v", ScriptTarget.ESNext,
            D(Diagnostics.A_character_class_must_not_contain_a_reserved_double_punctuator_Did_you_mean_to_escape_it_with_backslash, 3, 2));
    }

    // ---- tsgo baselines -------------------------------------------------------------------------------------------
    //
    // tsgo reports regular expression errors from the checker (checkGrammarRegularExpressionLiteral), not the
    // parser, so the parsediag oracle has none of them. Instead this compares against the reference *.errors.txt
    // baselines of the regularExpression* compiler tests: every error inside a regular expression literal must match
    // (line, UTF-16 column, code, message), and so must related "Did you mean" infos. Regex literals are found with
    // the usual previous-token heuristic (enough for these files; the parser is not ported yet), and diagnostics go
    // through a copy of the checker's onError callback (one error per start position, Message-category diagnostics at
    // the same span become related information).

    private static string FindTestData()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "external", "TypeScript", "tsc", "testdata");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static readonly Regex s_optionRegex = new(@"^\/{2}\s*@(\w+)\s*:\s*([^\r\n]*)", RegexOptions.CultureInvariant);
    private static readonly Regex s_errorLine = new(@"^(?<file>[^(]+)\((?<line>\d+),(?<col>\d+)\): error TS(?<code>\d+): (?<msg>.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex s_relatedLine = new(@"^!!! related TS(?<code>\d+)(?:\s[^:]*)?: (?<msg>.*)$", RegexOptions.CultureInvariant);

    /// <summary>Single-file test content as the harness builds it (option lines removed, leading blank lines dropped).</summary>
    private static string TestContent(string code)
    {
        var sb = new StringBuilder();
        foreach (var line in Regex.Split(code, "\r?\n"))
        {
            if (s_optionRegex.IsMatch(line))
            {
                continue;
            }
            if (sb.Length != 0)
            {
                sb.Append('\n');
            }
            sb.Append(line);
        }
        return sb.ToString();
    }

    private sealed class CheckerDiag
    {
        public int Code, Start, Length;
        public string Text;
        public List<(int code, string text)> Related = [];
    }

    private static bool RegexAllowedAfter(Kind prev) => prev switch
    {
        Kind.Identifier or Kind.NumericLiteral or Kind.BigIntLiteral or Kind.StringLiteral or Kind.RegularExpressionLiteral or
            Kind.NoSubstitutionTemplateLiteral or Kind.CloseParenToken or Kind.CloseBracketToken or Kind.CloseBraceToken or
            Kind.ThisKeyword or Kind.SuperKeyword or Kind.TrueKeyword or Kind.FalseKeyword or Kind.NullKeyword => false,
        _ => true,
    };

    private static List<CheckerDiag> CheckFile(string text, ScriptTarget target, List<(int pos, int end)> regexRanges)
    {
        var result = new List<CheckerDiag>();
        var s = Scanner.NewScanner();
        s.SetScriptTarget(target);
        s.SetText(text);
        var regExpScanner = Scanner.NewScanner();
        var prev = Kind.Unknown;
        while (true)
        {
            var tok = s.Scan();
            if (tok == Kind.EndOfFile)
            {
                break;
            }
            if ((tok == Kind.SlashToken || tok == Kind.SlashEqualsToken) && RegexAllowedAfter(prev))
            {
                var fullStart = s.TokenFullStart();
                tok = s.ReScanSlashToken();
                regexRanges.Add((s.TokenStart(), s.TokenEnd()));
                // Go: checker.checkGrammarRegularExpressionLiteral.
                CheckerDiag lastError = null;
                regExpScanner.SetScriptTarget(target);
                regExpScanner.SetOnError((message, start, length, args) =>
                {
                    var msgText = DiagnosticsUtil.Format(message.ToString(), DiagnosticsUtil.StringifyArgs(args) ?? []);
                    if (message.Category() == Category.Message && lastError != null && start == lastError.Start && length == lastError.Length)
                    {
                        lastError.Related.Add((message.Code(), msgText));
                    }
                    else if (lastError == null || start != lastError.Start)
                    {
                        lastError = new CheckerDiag { Code = message.Code(), Start = start, Length = length, Text = msgText };
                        result.Add(lastError);
                    }
                });
                regExpScanner.SetText(text);
                regExpScanner.ResetTokenState(fullStart);
                regExpScanner.Scan();
                Assert.Equal(Kind.RegularExpressionLiteral, regExpScanner.ReScanSlashToken(true));
                regExpScanner.SetOnError(null);
            }
            prev = tok;
        }
        return result;
    }

    public static TheoryData<string> BaselineNames() => new()
    {
        "regularExpressionAnnexB.errors.txt",
        "regularExpressionCharacterClassRangeOrder.errors.txt",
        "regularExpressionES2025Syntax(target=es2017).errors.txt",
        "regularExpressionES2025Syntax(target=es2022).errors.txt",
        "regularExpressionES2025Syntax(target=es2025).errors.txt",
        "regularExpressionExtendedUnicodeEscapes.errors.txt",
        "regularExpressionGroupNameSuggestions.errors.txt",
        "regularExpressionGroupNameUnicodeEscapes.errors.txt",
        "regularExpressionQuantifierBounds1.errors.txt",
        "regularExpressionScanning(target=es2015).errors.txt",
        "regularExpressionScanning(target=esnext).errors.txt",
        "regularExpressionUnicodePropertyValueExpressionSuggestions(target=es2015).errors.txt",
        "regularExpressionUnicodeSetsLoneAmpersand.errors.txt",
        "regularExpressionWithNonBMPFlags.errors.txt",
    };

    [Theory]
    [MemberData(nameof(BaselineNames))]
    public void MatchesTsgoBaseline(string baselineName)
    {
        var testData = FindTestData();
        if (testData == null)
        {
            Assert.Skip("external/TypeScript/tsc/testdata not found");
        }
        var m = Regex.Match(baselineName, @"^(?<name>[^(.]+)(?:\(target=(?<target>\w+)\))?\.errors\.txt$");
        var testName = m.Groups["name"].Value;
        var code = File.ReadAllText(Path.Combine(testData, "tests", "cases", "compiler", testName + ".ts"));
        string targetName = m.Groups["target"].Success ? m.Groups["target"].Value : null;
        foreach (var line in Regex.Split(code, "\r?\n"))
        {
            var option = s_optionRegex.Match(line);
            if (targetName == null && option.Success && option.Groups[1].Value.Equals("target", StringComparison.OrdinalIgnoreCase))
            {
                targetName = option.Groups[2].Value.Trim();
            }
        }
        Assert.True(Enum.TryParse<ScriptTarget>(targetName ?? "ESNext", true, out var target), targetName);
        var text = TestContent(code);

        var ranges = new List<(int pos, int end)>();
        var ours = CheckFile(text, target, ranges);
        Assert.NotEmpty(ranges);
        var lineStarts = CoreUtil.ComputeECMALineStarts(text);

        // tsgo's baselines list diagnostics sorted by position; the checker emits them in scan order (flags first).
        // Go: ast.CompareDiagnostics (pos, end, code, ...).
        ours.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.Code.CompareTo(b.Code));
        var actual = new List<string>();
        foreach (var d in ours)
        {
            var line = Array.BinarySearch(lineStarts, d.Start);
            if (line < 0)
            {
                line = ~line - 1;
            }
            actual.Add($"({line + 1},{d.Start - lineStarts[line] + 1}): error TS{d.Code}: {d.Text}");
            foreach (var (rc, rt) in d.Related)
            {
                actual.Add($"  related TS{rc}: {rt}");
            }
        }

        var expected = new List<string>();
        var baselinePath = Path.Combine(testData, "baselines", "reference", "compiler", baselineName);
        if (File.Exists(baselinePath))
        {
            var baseline = File.ReadAllLines(baselinePath);
            // Header: one line per error. Related infos only appear in the body, after their error's `!!! error` line.
            var headerErrors = new List<(int line, int col, string text)>();
            foreach (var l in baseline)
            {
                if (l.StartsWith("====", StringComparison.Ordinal))
                {
                    break;
                }
                var e = s_errorLine.Match(l);
                if (e.Success)
                {
                    headerErrors.Add((int.Parse(e.Groups["line"].Value), int.Parse(e.Groups["col"].Value), $"error TS{e.Groups["code"].Value}: {e.Groups["msg"].Value}"));
                }
            }
            // Body: collect related lines in order, attached to the preceding "!!! error" (body errors are in header order).
            var relatedPerError = new List<List<string>>();
            var inBody = false;
            foreach (var l in baseline)
            {
                if (l.StartsWith("====", StringComparison.Ordinal))
                {
                    inBody = true;
                    continue;
                }
                if (!inBody)
                {
                    continue;
                }
                if (l.StartsWith("!!! error", StringComparison.Ordinal))
                {
                    relatedPerError.Add([]);
                }
                else if (l.StartsWith("!!! related", StringComparison.Ordinal) && relatedPerError.Count > 0)
                {
                    var r = s_relatedLine.Match(l);
                    Assert.True(r.Success, l);
                    relatedPerError[^1].Add($"  related TS{r.Groups["code"].Value}: {r.Groups["msg"].Value}");
                }
            }
            for (var i = 0; i < headerErrors.Count; i++)
            {
                var (line, col, msg) = headerErrors[i];
                var pos = lineStarts[line - 1] + col - 1;
                var inRegex = false;
                foreach (var (rp, re) in ranges)
                {
                    if (pos >= rp && pos < re)
                    {
                        inRegex = true;
                        break;
                    }
                }
                if (!inRegex)
                {
                    continue;
                }
                expected.Add($"({line},{col}): {msg}");
                if (i < relatedPerError.Count)
                {
                    expected.AddRange(relatedPerError[i]);
                }
            }
        }

        // Every listed baseline that exists has regular expression errors, so an empty comparison would be a harness bug.
        Assert.Equal(File.Exists(baselinePath), expected.Count > 0);
        Assert.Equal(string.Join("\n", expected), string.Join("\n", actual));
    }
}

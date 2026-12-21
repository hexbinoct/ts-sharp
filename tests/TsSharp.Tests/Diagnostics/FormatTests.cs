// Tests for tsc/internal/diagnostics/diagnostics.go Format / StringifyArgs and tsc/internal/locale/locale.go.
// Expected values for %v and language.Parse were produced with go1.26.3 and golang.org/x/text v0.44.0.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Numerics;
using System.Text;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using Xunit;
using Loc = TsSharp.Localization.Locale;

namespace TsSharp.Tests;

public class DiagnosticsFormatTests
{
    [Fact]
    public void NoArgsReturnsTextUnchanged()
    {
        const string text = "'{0}' expected {5}.";
        Assert.Same(text, DiagnosticsUtil.Format(text, []));
    }

    [Fact]
    public void NoPlaceholdersReturnsSameInstance()
    {
        string text = "Identifier expected.";
        Assert.Same(text, DiagnosticsUtil.Format(text, ["a"]));
        string braces = "{a} {} {-1} { 0} {0 }";
        Assert.Same(braces, DiagnosticsUtil.Format(braces, ["x"]));
    }

    [Theory]
    [InlineData("{0} and {1}", "a and b")]
    [InlineData("{1} before {0}", "b before a")]
    [InlineData("{0}{0}{1}{0}", "aaba")]
    [InlineData("{{0}}", "{a}")]
    [InlineData("{00}-{01}", "a-b")]
    [InlineData("x{0", "x{0")]
    [InlineData("{0}}", "a}")]
    [InlineData("{{1}", "{b")]
    [InlineData("{0x}{1}", "{0x}b")]
    [InlineData("{１}", "{１}")] // fullwidth digit: RE2 \d is ASCII only
    public void Placeholders(string text, string expected)
    {
        Assert.Equal(expected, DiagnosticsUtil.Format(text, ["a", "b"]));
    }

    [Theory]
    [InlineData("{2}")]
    [InlineData("ok {0} then {9}")]
    [InlineData("{99999999999999999999999}")] // ParseInt overflow also panics
    public void OutOfRangePlaceholderThrows(string text)
    {
        var e = Assert.Throws<InvalidOperationException>(() => DiagnosticsUtil.Format(text, ["a", "b"]));
        Assert.Equal("Invalid formatting placeholder", e.Message);
    }

    [Fact]
    public void NonAsciiArguments()
    {
        Assert.Equal("'日本語' and '😀'", DiagnosticsUtil.Format("'{0}' and '{1}'", ["日本語", "😀"]));
        Assert.Equal("Ünïcödé expected.", DiagnosticsUtil.Format("{0} expected.", ["Ünïcödé"]));
    }

    [Fact]
    public void InvalidUtf16ArgumentsAreReplaced()
    {
        // strings.ToValidUTF8 replaces each run of invalid sequences with one U+FFFD.
        Assert.Equal("[\uFFFD]", DiagnosticsUtil.Format("[{0}]", ["\uD800"]));
        Assert.Equal("[a\uFFFDb]", DiagnosticsUtil.Format("[{0}]", ["a\uDC00\uD800b"]));
        Assert.Equal("[\uFFFDx\uFFFD]", DiagnosticsUtil.Format("[{0}]", ["\uDC00x\uD800"]));
        // A valid surrogate pair is kept.
        Assert.Equal("[\uD83D\uDE00]", DiagnosticsUtil.Format("[{0}]", ["\uD83D\uDE00"]));
        // Only the changed argument is replaced; others untouched.
        Assert.Equal("ok \uFFFD", DiagnosticsUtil.Format("{1} {0}", ["\uDFFF", "ok"]));
    }

    [Fact]
    public void StringifyArgsEmptyIsNull()
    {
        Assert.Null(DiagnosticsUtil.StringifyArgs([]));
    }

    private enum Plain { A = 0, B = 5 }

    private sealed class Stringer
    {
        public override string ToString() => "stringer!";
    }

    [Fact]
    public void StringifyArgsMatchesGoSprintV()
    {
        string[]? result = DiagnosticsUtil.StringifyArgs([
            "s", 42, -7L, (short)3, (byte)255, 18446744073709551615UL, 4000000000U, true, false, null,
            'a', new Rune(0x1F600), Category.Error, Plain.B, (Category)9, new Stringer(),
            BigInteger.Parse("123456789012345678901234567890", System.Globalization.CultureInfo.InvariantCulture),
        ]);
        Assert.NotNull(result);
        Assert.Equal([
            "s", "42", "-7", "3", "255", "18446744073709551615", "4000000000", "true", "false", "<nil>",
            "97", "128512", "CategoryError", "5", "Category(9)", "stringer!",
            "123456789012345678901234567890",
        ], result);
    }

    // (input, Go fmt.Sprintf("%v", float64(input)))
    [Theory]
    [InlineData(0.0, "0")]
    [InlineData(-0.0, "-0")]
    [InlineData(1.0, "1")]
    [InlineData(-1.0, "-1")]
    [InlineData(0.5, "0.5")]
    [InlineData(1.5, "1.5")]
    [InlineData(3.14159, "3.14159")]
    [InlineData(100.0, "100")]
    [InlineData(123456.0, "123456")]
    [InlineData(1234567.0, "1.234567e+06")]
    [InlineData(1e6, "1e+06")]
    [InlineData(999999.0, "999999")]
    [InlineData(1e20, "1e+20")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1e22, "1e+22")]
    [InlineData(123456789012345678.0, "1.2345678901234568e+17")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(0.00001, "1e-05")]
    [InlineData(1.5e-7, "1.5e-07")]
    [InlineData(1e-300, "1e-300")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(double.MaxValue, "1.7976931348623157e+308")]
    [InlineData(double.PositiveInfinity, "+Inf")]
    [InlineData(double.NegativeInfinity, "-Inf")]
    [InlineData(double.NaN, "NaN")]
    [InlineData(0.1, "0.1")]
    [InlineData(0.1 + 0.2, "0.30000000000000004")]
    [InlineData(1.0 / 3, "0.3333333333333333")]
    [InlineData(12345.678, "12345.678")]
    [InlineData(2.5e10, "2.5e+10")]
    [InlineData(-2.5e-10, "-2.5e-10")]
    [InlineData(100000.0, "100000")]
    public void Float64FormatsLikeGo(double value, string expected)
    {
        Assert.Equal(expected, DiagnosticsUtil.StringifyArgs([value])![0]);
    }

    // (input, Go fmt.Sprintf("%v", float32(input)))
    [Theory]
    [InlineData(0.1f, "0.1")]
    [InlineData(1.5f, "1.5")]
    [InlineData(3.4028235e38f, "3.4028235e+38")]
    [InlineData(1e-7f, "1e-07")]
    [InlineData(16777216f, "1.6777216e+07")]
    [InlineData(0.3f, "0.3")]
    [InlineData(123456.7f, "123456.7")]
    public void Float32FormatsLikeGo(float value, string expected)
    {
        Assert.Equal(expected, DiagnosticsUtil.StringifyArgs([value])![0]);
    }

    [Fact]
    public void LocalizeStringifiesArguments()
    {
        Message m = DiagnosticsUtil.NewAdHocMessage("{0}|{1}|{2}|{3}");
        Assert.Equal("1.5|true|<nil>|1e+21", m.Localize(Loc.Default, 1.5, true, null, 1e21));
    }
}

public class LocaleTests
{
    [Fact]
    public void DefaultLocale()
    {
        Assert.Equal("", Loc.Default.ToString());
        Assert.Equal(default, Loc.Default);
        Assert.True(Loc.Default == new Loc());
    }

    // (input, expected String() — "" for Default, ok) — all verified with golang.org/x/text v0.44.0.
    [Theory]
    [InlineData("", "", false)]
    [InlineData("und", "", true)]
    [InlineData("root", "", true)]
    [InlineData("en", "en", true)]
    [InlineData("EN", "en", true)]
    [InlineData("en-us", "en-US", true)]
    [InlineData("en_US", "en-US", true)]
    [InlineData("zh-CN", "zh-CN", true)]
    [InlineData("zh-cn", "zh-CN", true)]
    [InlineData("zh-TW", "zh-TW", true)]
    [InlineData("zh-Hans-CN", "zh-Hans-CN", true)]
    [InlineData("zh-hans", "zh-Hans", true)]
    [InlineData("zh_Hant_TW", "zh-Hant-TW", true)]
    [InlineData("pt-BR", "pt-BR", true)]
    [InlineData("pt-br", "pt-BR", true)]
    [InlineData("de-DE", "de-DE", true)]
    [InlineData("ja-JP", "ja-JP", true)]
    [InlineData("ko-kr", "ko-KR", true)]
    [InlineData("EN-LATN-us", "en-Latn-US", true)]
    [InlineData("sr-latn-rs", "sr-Latn-RS", true)]
    [InlineData("es-419", "es-419", true)]
    [InlineData("eng", "en", true)]
    [InlineData("deu", "de", true)]
    [InlineData("ger", "de", true)]
    [InlineData("jpn", "ja", true)]
    [InlineData("zho", "zh", true)]
    [InlineData("iw", "he", true)]
    [InlineData("in", "id", true)]
    [InlineData("mo", "ro-MD", true)]
    [InlineData("sh", "sr-Latn", true)]
    [InlineData("cmn", "cmn", true)]
    [InlineData("zh-cmn", "cmn", true)]
    [InlineData("abc-def", "def", true)]
    [InlineData("en-USA", "usa", true)]
    [InlineData("tlh", "tlh", true)]
    [InlineData("fil", "fil", true)]
    [InlineData("nb", "nb", true)]
    [InlineData("i-klingon", "tlh", true)]
    [InlineData("art-lojban", "jbo", true)]
    [InlineData("zh-min-nan", "nan", true)]
    [InlineData("en-GB-oed", "en-GB-oxendict", true)]
    [InlineData("x-foo", "x-foo", true)]
    [InlineData("en-x-foo", "en-x-foo", true)]
    [InlineData("de-CH-1996", "de-CH-1996", true)]
    [InlineData("de-1901-1901", "de-1901", true)]
    [InlineData("en-US-u-co-phonebk", "en-US-u-co-phonebk", true)]
    [InlineData("en-a-bbb-x-a-ccc", "en-a-bbb-x-a-ccc", true)]
    [InlineData("toolongtag", "", false)]
    [InlineData("e", "", false)]
    [InlineData("123", "", false)]
    [InlineData("C", "", false)]
    [InlineData("POSIX", "", false)]
    [InlineData("en.UTF-8", "", false)]
    [InlineData("en-", "en", false)]
    [InlineData("-en", "en", false)]
    [InlineData("en--US", "en-US", false)]
    [InlineData("en-u", "en", false)]
    public void ParseMatchesXText(string input, string expected, bool expectedOk)
    {
        (Loc locale, bool ok) = LocaleUtil.Parse(input);
        Assert.Equal(expected, locale.ToString());
        Assert.Equal(expectedOk, ok);
        if (expected.Length == 0) Assert.Equal(Loc.Default, locale);
    }

    [Fact]
    public void Equality()
    {
        Assert.Equal(LocaleUtil.Parse("en-us").locale, LocaleUtil.Parse("EN_US").locale);
        Assert.NotEqual(LocaleUtil.Parse("en").locale, LocaleUtil.Parse("en-US").locale);
        Assert.Equal(LocaleUtil.Parse("en-us").locale.GetHashCode(), LocaleUtil.Parse("en-US").locale.GetHashCode());
        Assert.True(LocaleUtil.Parse("de").locale != Loc.Default);
    }
}

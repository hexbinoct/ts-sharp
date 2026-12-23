// Ported from TypeScript v7.1.2: tsc/internal/stringutil/js_case_test.go, util_test.go (+ C#-specific cases)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.StringUtilTests;

public class JsCaseTests
{
    private static string L(string s) => StringUtil.ToLowerJS(s);
    private static string U(string s) => StringUtil.ToUpperJS(s);
    private static string E(int ch) => StringUtil.EncodeJSStringRune(ch);

    public static TheoryData<string, string, string> Cases() => new()
    {
        { "ascii lowercase", L("HELLO"), "hello" },
        { "ascii uppercase", U("hello"), "HELLO" },
        { "lowercase dotted i", L("İSPANYOL"), "i̇spanyol" },
        { "lowercase lone sigma", L("Σ"), "σ" },
        { "lowercase final sigma", L("ΟΣ"), "ος" },
        { "lowercase non-sigma greek", L("Ω"), "ω" },
        { "uppercase sharp s", U("ßfoo"), "SSFOO" },
        { "uppercase non-ascii simple mapping", U("ω"), "Ω" },
        { "uppercase ligature", U("ﬁoo"), "FIOO" },
        { "capitalize-style uppercase", U("ß") + "foo", "SSfoo" },
        { "uncapitalize-style lowercase", L("İ") + "foo", "i̇foo" },
        { "lowercase final sigma after lowercase letter without uppercase mapping", L("ʕΣ"), "ʕς" },
        { "lowercase sigma after modifier letter", L("ʰΣ"), "ʰσ" },
        { "lowercase sigma after case ignorable ypogegrammeni", L("ͅΣ"), "ͅσ" },
        { "lowercase final sigma after feminine ordinal indicator", L("ªΣ"), "ªς" },
        { "lowercase final sigma after masculine ordinal indicator", L("ºΣ"), "ºς" },
        { "lowercase final sigma after roman numeral", L("ⅠΣ"), "ⅰς" },
        { "lowercase sigma after uppercase property added after unicode 15", L("\u1C89Σ"), "\u1C89σ" },
        { "lowercase sigma after uppercase property skewed from local v8 unicode data", L("\uA7CBΣ"), "\uA7CBσ" },
        { "lowercase sigma before immediate latin letter", L("ΣA"), "σa" },
        { "lowercase sigma before immediate roman numeral letter", L("ΣⅠ"), "σⅰ" },
        { "lowercase sigma before case ignorable then latin letter", L("ΣͅA"), "σͅa" },
        { "uppercase lone surrogate", U(E(0xD800)), E(0xD800) },
        { "lowercase lone surrogate", L("A" + E(0xD800) + "B"), "a" + E(0xD800) + "b" },
        { "uppercase lone low surrogate with text", U(E(0xDC00) + "x"), E(0xDC00) + "X" },
        { "lowercase lone surrogate before sigma", L(E(0xD800) + "Σ"), E(0xD800) + "σ" },
        // C#-specific: supplementary-plane letters (Deseret) map across surrogate pairs.
        { "lowercase supplementary", L("\U00010400"), "\U00010428" },
        { "uppercase supplementary", U("\U00010428x"), "\U00010400X" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TestJSCasing(string name, string got, string want)
    {
        Assert.True(got == want, $"{name}: got {got}, want {want}");
    }

    [Fact]
    public void AsciiReturnsSameInstanceWhenUnchanged()
    {
        string s = "already lower";
        Assert.Same(s, StringUtil.ToLowerJS(s));
    }
}

public class UtilTests
{
    [Theory]
    [InlineData("encodes spaces as percent20", "a b", "a%20b")]
    [InlineData("preserves reserved uri characters", ";/?:@&=+$,#", ";/?:@&=+$,#")]
    [InlineData("encodes brackets and unicode using utf8 bytes", "①Ⅻㄨㄩ U1[abc]", "%E2%91%A0%E2%85%AB%E3%84%A8%E3%84%A9%20U1%5Babc%5D")]
    [InlineData("encodes supplementary code points as 4 utf8 bytes", "\U0001F600", "%F0%9F%98%80")]
    public void TestEncodeURI(string name, string input, string expected)
    {
        Assert.True(StringUtil.EncodeURI(input) == expected, name);
    }

    [Fact]
    public void SplitLines()
    {
        Assert.Equal(["a", "b", "", "c", "d"], StringUtil.SplitLines("a\nb\r\n\rc\nd"));
        Assert.Equal(["a", ""], StringUtil.SplitLines("a\n\n"));
        Assert.Empty(StringUtil.SplitLines(""));
    }

    [Fact]
    public void GuessIndentation()
    {
        Assert.Equal(2, StringUtil.GuessIndentation(["    a", "  b", "", "      c"]));
        Assert.Equal(0, StringUtil.GuessIndentation(["", ""]));
        Assert.Equal(0, StringUtil.GuessIndentation(["x", "  y"]));
    }

    [Theory]
    [InlineData("'abc'", "abc")]
    [InlineData("\"abc\"", "abc")]
    [InlineData("`abc`", "abc")]
    [InlineData("'abc\"", "'abc\"")]
    [InlineData("a", "a")]
    public void StripQuotes(string input, string expected) => Assert.Equal(expected, StringUtil.StripQuotes(input));

    [Theory]
    [InlineData("'a\\'b'", "a'b")]
    [InlineData("'a\\\\b'", "a\\b")]
    [InlineData("'a\\\nb'", "a\\\nb")]
    [InlineData("'a\\nb'", "anb")]
    public void UnquoteString(string input, string expected) => Assert.Equal(expected, StringUtil.UnquoteString(input));

    [Fact]
    public void ByteOrderMark()
    {
        Assert.Equal("abc", StringUtil.RemoveByteOrderMark("\uFEFFabc"));
        Assert.Equal("abc", StringUtil.RemoveByteOrderMark("abc"));
        Assert.Equal("\uFEFFabc", StringUtil.AddUTF8ByteOrderMark("abc"));
        Assert.Equal("\uFEFFabc", StringUtil.AddUTF8ByteOrderMark("\uFEFFabc"));
    }

    [Fact]
    public void TruncateByRunes()
    {
        Assert.Equal("ab", StringUtil.TruncateByRunes("abc", 2));
        Assert.Equal("abc", StringUtil.TruncateByRunes("abc", 5));
        Assert.Equal("a\U0001F600", StringUtil.TruncateByRunes("a\U0001F600b", 2));
        Assert.Equal("", StringUtil.TruncateByRunes("abc", 0));
    }

    [Fact]
    public void Surrogates()
    {
        Assert.True(StringUtil.IsHighSurrogate(0xD800));
        Assert.False(StringUtil.IsHighSurrogate(0xDC00));
        Assert.True(StringUtil.IsLowSurrogate(0xDFFF));
        Assert.Equal(0x1F600, StringUtil.SurrogatePairToCodePoint(0xD83D, 0xDE00));
        Assert.Equal((0xD83D, 0xDE00), StringUtil.CodePointToSurrogatePair(0x1F600));
        Assert.Equal("\U0001F600", StringUtil.CombineSurrogatePairs(E(0xD83D) + E(0xDE00)));
    }

    private static string E(int ch) => StringUtil.EncodeJSStringRune(ch);

    [Fact]
    public void LowerFirstChar()
    {
        Assert.Equal("abc", StringUtil.LowerFirstChar("Abc"));
        Assert.Equal("", StringUtil.LowerFirstChar(""));
        Assert.Equal("\U00010428x", StringUtil.LowerFirstChar("\U00010400x"));
    }

    [Fact]
    public void IdentifierTables()
    {
        Assert.True(StringUtil.IsUnicodeIdentifierStart('a'));
        Assert.True(StringUtil.IsUnicodeIdentifierStart('Z'));
        Assert.False(StringUtil.IsUnicodeIdentifierStart('1'));
        Assert.True(StringUtil.IsUnicodeIdentifierPart('1'));
        Assert.True(StringUtil.IsUnicodeIdentifierStart(0xAA)); // ª (stride table entry {0xAA, 0xB5, 11})
        Assert.True(StringUtil.IsUnicodeIdentifierStart(0xB5));
        Assert.False(StringUtil.IsUnicodeIdentifierStart(0xAB));
        Assert.True(StringUtil.IsUnicodeIdentifierStart(0x10000)); // LINEAR B SYLLABLE B008 A
        Assert.True(StringUtil.IsUnicodeIdentifierStart(0x4E00)); // CJK
        Assert.False(StringUtil.IsUnicodeIdentifierStart(0x2028));
        Assert.True(StringUtil.IsUnicodeIdentifierPart(0x200C)); // ZWNJ: ID_Continue since Unicode 15.1
        Assert.False(StringUtil.IsUnicodeIdentifierStart(0x200C));
        Assert.False(StringUtil.IsUnicodeIdentifierPart(' '));
    }
}

public class CompareTests
{
    [Fact]
    public void CompareCodePointsDiffersFromOrdinalForSurrogates()
    {
        string bmpHigh = "\uFF5E"; // U+FF5E
        string astral = "\U0001F600"; // D83D DE00
        Assert.True(string.CompareOrdinal(astral, bmpHigh) < 0); // UTF-16 order
        Assert.Equal(1, StringUtil.CompareCodePoints(astral, bmpHigh)); // code point (Go) order
        Assert.Equal(-1, StringUtil.CompareCodePoints(bmpHigh, astral));
        Assert.Equal(0, StringUtil.CompareCodePoints("abc", "abc"));
        Assert.Equal(-1, StringUtil.CompareCodePoints("ab", "abc"));
        Assert.Equal(1, StringUtil.CompareCodePoints("abd", "abc"));
        Assert.Equal(-1, StringUtil.CompareCodePoints("", "a"));
        Assert.Equal(-1, StringUtil.CompareCodePoints("A", "a"));
    }

    [Fact]
    public void CaseInsensitive()
    {
        Assert.True(StringUtil.EquateStringCaseInsensitive("Hello", "hELLO"));
        Assert.True(StringUtil.EquateStringCaseInsensitive("k", "\u212A")); // Kelvin sign folds to k (Go EqualFold)
        Assert.True(StringUtil.EquateStringCaseInsensitive("S", "\u017F")); // long s
        Assert.False(StringUtil.EquateStringCaseInsensitive("a", "ab"));
        Assert.Equal(0, StringUtil.CompareStringsCaseInsensitive("ABC", "abc"));
        Assert.Equal(-1, StringUtil.CompareStringsCaseInsensitive("abc", "ABD"));
        Assert.Equal(1, StringUtil.CompareStringsCaseInsensitive("abcd", "ABC"));
        // '_' (0x5F) vs 'a': lowercase comparison puts '_' before letters.
        Assert.Equal(-1, StringUtil.CompareStringsCaseInsensitive("_", "A"));
        Assert.Equal(-1, StringUtil.CompareStringsCaseInsensitiveThenSensitive("ABC", "abc"));
        Assert.Equal(-1, StringUtil.CompareStringsCaseInsensitiveEslintCompatible("_a", "Ba"));
    }

    [Fact]
    public void GoCasingTablesMatchGoForEveryRune()
    {
        // Expected hash produced by Go 1.27 (unicode.ToLower/ToUpper/ToTitle/SimpleFold for 0..MaxRune, FNV-1a 64).
        ulong h = 14695981039346656037;
        void Mix(int v)
        {
            for (int k = 0; k < 4; k++)
            {
                h ^= (byte)(v >> (8 * k));
                h *= 1099511628211;
            }
        }
        for (int r = 0; r <= CharUtil.MaxRune; r++)
        {
            Mix(CharUtil.ToLower(r));
            Mix(CharUtil.ToUpper(r));
            Mix(CharUtil.ToTitle(r));
            Mix(CharUtil.SimpleFold(r));
        }
        Assert.Equal(0xFCA77AB658E6562EUL, h);
        Assert.True(StringUtil.EqualFold("\u01C5", "\u01C6"));
        Assert.True(StringUtil.EqualFold("\u00DF", "\u1E9E"));
        Assert.False(StringUtil.EqualFold("\u00DF", "ss"));
        Assert.True(StringUtil.EqualFold("\u03C3", "\u03C2"));
    }

    [Fact]
    public void PrefixSuffix()
    {
        Assert.True(StringUtil.HasPrefix("FooBar", "foo", caseSensitive: false));
        Assert.False(StringUtil.HasPrefix("FooBar", "foo", caseSensitive: true));
        Assert.True(StringUtil.HasSuffix("FooBar", "BAR", caseSensitive: false));
        Assert.False(StringUtil.HasPrefixAndSuffixWithoutOverlap("ab", "ab", "b", true));
        Assert.True(StringUtil.HasPrefixAndSuffixWithoutOverlap("abb", "ab", "b", true));
    }

    [Fact]
    public void CodePointAt()
    {
        string s = "a\U0001F600\uD800";
        Assert.Equal('a', CharUtil.CodePointAt(s, 0, out int size));
        Assert.Equal(1, size);
        Assert.Equal(0x1F600, CharUtil.CodePointAt(s, 1, out size));
        Assert.Equal(2, size);
        Assert.Equal(0xD800, CharUtil.CodePointAt(s, 3, out size)); // lone surrogate kept
        Assert.Equal(1, size);
        Assert.Equal(CharUtil.RuneError, CharUtil.CodePointAt(s, 4, out size));
        Assert.Equal(0, size);
        Assert.Equal(0x1F600, CharUtil.CodePointBefore(s, 3, out size));
        Assert.Equal(2, size);
        Assert.Equal(3, CharUtil.CodePointCount(s));
    }
}

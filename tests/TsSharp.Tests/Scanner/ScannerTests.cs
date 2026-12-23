// Ported from TypeScript v7.1.2: tsc/internal/scanner/scanner_test.go (+ C#-specific regular expression checker tests)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Reflection;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using Xunit;
using static TsSharp.Scanning.ScannerUtil;

namespace TsSharp.Tests.ScannerTests;

public class ScannerTests
{
    [Fact]
    public void ScanStringPreservesLoneSurrogates()
    {
        var s = Scanner.NewScanner();
        s.SetText("\"🦀\\ud7ff\\ud800\\ud801\\uD83E\\uDD80\"");
        Assert.Equal(Kind.StringLiteral, s.Scan());
        Assert.Equal("🦀" +
            StringUtil.EncodeJSStringRune(0xD7FF) +
            StringUtil.EncodeJSStringRune(0xD800) +
            StringUtil.EncodeJSStringRune(0xD801) +
            "🦀", s.TokenValue());
    }

    public static TheoryData<string, string, string[]> NormalizeJSDocTypeSourceTextCases() => new()
    {
        { "single line", " \t* \tFoo", ["Foo"] },
        { "ECMAScript line breaks", "Foo\r\n * Bar\r\t* Baz\u2028 * Qux\u2029* Quux", ["Foo", "Bar", "Baz", "Qux", "Quux"] },
        { "blank and trailing lines", "Foo\r\n *\r\n", ["Foo", "", ""] },
        { "line without marker", "Foo\n  Bar", ["Foo", "Bar"] },
        { "only leading marker", "**Foo", ["*Foo"] },
    };

    [Theory]
    [MemberData(nameof(NormalizeJSDocTypeSourceTextCases))]
    public void NormalizeJSDocTypeSourceText(string name, string text, string[] expectedLines)
    {
        _ = name;
        var expected = string.Join(NewLineKind.LF.GetNewLineCharacter(), expectedLines);
        Assert.Equal(expected, normalizeJSDocTypeSourceText(text));
    }

    private static Node WithFlags(Node n, NodeFlags flags, Node parent)
    {
        n.Flags = flags;
        n.Parent = parent;
        return n;
    }

    [Fact]
    public void IsJSDocTypeExpressionOrChild()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var jsDocType = WithFlags(factory.NewTypeReferenceNode(factory.NewIdentifier("T"), null), NodeFlags.JSDoc, null);
        var jsDocTypeChild = WithFlags(factory.NewIdentifier("T"), NodeFlags.JSDoc, jsDocType);
        var reparsedType = WithFlags(factory.NewTypeLiteralNode(null), NodeFlags.Reparsed, null);
        var reparsedTypeChild = WithFlags(factory.NewIdentifier("T"), NodeFlags.Reparsed, reparsedType);
        var ordinaryType = factory.NewTypeReferenceNode(factory.NewIdentifier("T"), null);
        var jsDocTag = WithFlags(factory.NewJSDocParameterOrPropertyTag(Kind.JSDocParameterTag, factory.NewIdentifier("param"), factory.NewIdentifier("p"), false, null, false, null), NodeFlags.JSDoc, null);
        var jsDocTagChild = WithFlags(factory.NewIdentifier("T"), NodeFlags.JSDoc, jsDocTag);

        (string name, Node node, bool expected)[] tests =
        [
            ("type expression", factory.NewJSDocTypeExpression(ordinaryType), true),
            ("JSDoc type", jsDocType, true),
            ("JSDoc type child", jsDocTypeChild, true),
            ("reparsed type", reparsedType, true),
            ("reparsed type child", reparsedTypeChild, true),
            ("ordinary type", ordinaryType, false),
            ("other JSDoc child", jsDocTagChild, false),
        ];
        foreach (var (name, node, expected) in tests)
        {
            Assert.True(expected == isJSDocTypeExpressionOrChild(node), name);
        }
    }

    [Fact]
    public void GetTextOfNodeFromJSDocTypePreservesAsteriskType()
    {
        var sourceText = string.Join(NewLineKind.LF.GetNewLineCharacter(), "", " * *");
        var node = AstUtil.NewNodeFactory(default).NewJSDocAllType();
        node.Flags = NodeFlags.JSDoc;
        node.Loc = CoreUtil.NewTextRange(0, sourceText.Length);
        Assert.Equal("*", GetTextOfNodeFromSourceText(sourceText, node, false /*includeTrivia*/));
    }

    [Fact]
    public void ScanSourceKeyword()
    {
        var s = Scanner.NewScanner();
        s.SetText("source sourceValue");
        Assert.Equal(Kind.SourceKeyword, s.Scan());
        Assert.Equal("source", TokenToString(Kind.SourceKeyword));
        Assert.Equal(Kind.SourceKeyword, StringToToken("source"));
        Assert.Equal(Kind.Identifier, s.Scan());
        Assert.Equal("sourceValue", s.TokenValue());
    }

    // UTF16: Go's "invalid UTF-8 byte" prefixes have no UTF-16 form; a lone surrogate is the closest analogue
    // (a non-ASCII unit that is not a line break), so those cases use U+DCFF / U+DCFF U+DCFE.
    public static TheoryData<string, string, bool> ConflictMarkerLineStartCases() => new()
    {
        { "start of file", "", true },
        { "line feed", "\n", true },
        { "carriage return", "\r", true },
        { "CRLF", "\r\n", true },
        { "line separator", "\u2028", true },
        { "paragraph separator", "\u2029", true },
        { "text then line separator", "a\u2028", true },
        { "one ASCII byte", "a", false },
        { "two ASCII bytes", "ab", false },
        { "ASCII after line feed", "\nab", false },
        { "spaces after line feed", "\n  ", false },
        { "two byte rune after line feed", "\né", false },
        { "three byte rune after line feed", "\n€", false },
        { "four byte rune after line feed", "\n🦀", false },
        { "ASCII after line separator", "\u2028ab", false },
        { "ASCII after paragraph separator", "\u2029ab", false },
        { "invalid UTF-8 byte", "\uDCFF", false },
        { "invalid UTF-8 after line feed", "\n\uDCFF\uDCFE", false },
    };

    [Theory]
    [MemberData(nameof(ConflictMarkerLineStartCases))]
    public void ConflictMarkerLineStart(string name, string prefix, bool expected)
    {
        _ = name;
        foreach (var marker in (string[])["<<<<<<< x", "======= x", ">>>>>>> x", "||||||| x"])
        {
            var text = prefix + marker;
            Assert.True(expected == isConflictMarkerTrivia(text, prefix.Length), text);
        }
    }

    // Go iterates the unexported textToKeyword map; C# keeps it as a private entry array, read via reflection.
    private static (string text, Kind kind)[] TextToKeyword() =>
        ((string text, Kind kind)[])typeof(ScannerUtil)
            .GetField("s_textToKeywordEntries", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null);

    [Fact]
    public void LookupKeywordMatchesKeywordMap()
    {
        var entries = TextToKeyword();
        var textToKeyword = new Dictionary<string, Kind>(StringComparer.Ordinal);
        foreach (var (text, kind) in entries)
        {
            textToKeyword[text] = kind;
        }
        Assert.NotEmpty(textToKeyword);
        foreach (var (text, kind) in textToKeyword)
        {
            Assert.True(kind == lookupKeyword(text), text);
            Assert.True(kind == GetIdentifierToken(text), text);
            foreach (var other in (string[])[text + "s", text[..^1], char.ToUpperInvariant(text[0]) + text[1..], "x" + text[1..], "_" + text])
            {
                if (!textToKeyword.ContainsKey(other))
                {
                    Assert.True(Kind.Unknown == lookupKeyword(other), other);
                    Assert.True(Kind.Identifier == GetIdentifierToken(other), other);
                }
            }
        }
        foreach (var text in (string[])["", "a", "\0\0", "élse"])
        {
            Assert.True(Kind.Unknown == lookupKeyword(text), text);
            Assert.True(Kind.Identifier == GetIdentifierToken(text), text);
        }
    }

    // https://github.com/microsoft/TypeScript/issues/65076
    // A literal U+FFFD in a regex character-class range must not be mistaken for
    // utf8.RuneError (which is the same code point, but only signals invalid UTF-8
    // when DecodeRune returns size 1).
    public static TheoryData<string, string> RegExpLiteralReplacementCharacterInClassRangeCases()
    {
        const string fffd = "\uFFFD"; // Go: 3 UTF-8 bytes; one UTF-16 unit here
        return new()
        {
            { "range ending in literal U+FFFD", "export const r = /[\\uFFF9-" + fffd + "]/;" },
            { "range ending in literal U+FFFD with u flag", "export const r = /[\\uFFF9-" + fffd + "]/u;" },
            { "escaped U+FFFD range end", "export const r = /[\\uFFF9-\\uFFFD]/;" },
            { "lone literal U+FFFD", "export const r = /" + fffd + "/;" },
            { "range starting with literal U+FFFD", "export const r = /[" + fffd + "-\\uFFFF]/;" },
        };
    }

    [Theory]
    [MemberData(nameof(RegExpLiteralReplacementCharacterInClassRangeCases))]
    public void RegExpLiteralReplacementCharacterInClassRange(string name, string text)
    {
        _ = name;
        var s = Scanner.NewScanner();
        var codes = new List<int>();
        s.SetOnError((d, start, length, args) => codes.Add(d.Code()));
        s.SetText(text);
        while (true)
        {
            var tok = s.Scan();
            if (tok == Kind.SlashToken || tok == Kind.SlashEqualsToken)
            {
                tok = s.ReScanSlashToken(true);
            }
            if (tok == Kind.EndOfFile)
            {
                break;
            }
        }
        foreach (var code in codes)
        {
            Assert.True(code != 1516 && code != 1517, $"unexpected regex character-class diagnostic {code} for {text} (got {string.Join(",", codes)})");
        }
    }

    // C#-only: Go looks for the end of the line byte by byte here, so only LF and CR end an unterminated expression.
    [Theory]
    [InlineData("/a\nb", 2)]
    [InlineData("/a\rb", 2)]
    [InlineData("/a\u2028b", 4)]
    [InlineData("/a\u2029b", 4)]
    [InlineData("/a\u2028", 2)] // trailing white space is dropped
    public void UnterminatedRegExpLiteral(string text, int length)
    {
        var s = Scanner.NewScanner();
        s.SetText(text);
        s.Scan();
        Assert.Equal(Kind.RegularExpressionLiteral, s.ReScanSlashToken(true));
        Assert.Equal(length, s.TokenEnd());
    }
}

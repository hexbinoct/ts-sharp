// Ported from TypeScript v7.1.2: tsc/internal/printer/utilities_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// TestEscapeString / TestEscapeNonAsciiString / TestEscapeJsxAttributeString / TestIsRecognizedTripleSlashComment are
// ported case for case. The "GoOracle" tables were produced by running the Go functions themselves (escapeStringWorker,
// EscapeString, escapeNonAsciiString, escapeJsxAttributeString and makeIdentifierFromModuleName copied verbatim from
// utilities.go into a scratch Go program); lone surrogates were passed to Go as EncodeJSStringRune sentinels. The other
// tests follow the Go source.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Printing;

public class UtilitiesTests
{
    private static readonly NodeFactory f = AstUtil.NewNodeFactory(default);

    // ---- utilities_test.go ----

    public static TheoryData<string, QuoteChar, string> EscapeStringCases => new()
    {
        { "", QuoteChar.DoubleQuote, "" },
        { "abc", QuoteChar.DoubleQuote, "abc" },
        { "ab\"c", QuoteChar.DoubleQuote, "ab\\\"c" },
        { "ab\tc", QuoteChar.DoubleQuote, "ab\\tc" },
        { "ab\nc", QuoteChar.DoubleQuote, "ab\\nc" },
        { "ab'c", QuoteChar.DoubleQuote, "ab'c" },
        { "ab'c", QuoteChar.SingleQuote, "ab\\'c" },
        { "ab\"c", QuoteChar.SingleQuote, "ab\"c" },
        { "ab`c", QuoteChar.Backtick, "ab\\`c" },
        { "\u001f", QuoteChar.Backtick, "\\u001F" },
    };

    [Theory]
    [MemberData(nameof(EscapeStringCases))]
    public void EscapeString(string s, QuoteChar quoteChar, string expected)
    {
        Assert.Equal(expected, PrinterUtil.EscapeString(s, quoteChar));
    }

    public static TheoryData<string, QuoteChar, string> EscapeNonAsciiStringCases => new()
    {
        { "", QuoteChar.DoubleQuote, "" },
        { "abc", QuoteChar.DoubleQuote, "abc" },
        { "ab\"c", QuoteChar.DoubleQuote, "ab\\\"c" },
        { "ab\tc", QuoteChar.DoubleQuote, "ab\\tc" },
        { "ab\nc", QuoteChar.DoubleQuote, "ab\\nc" },
        { "ab'c", QuoteChar.DoubleQuote, "ab'c" },
        { "ab'c", QuoteChar.SingleQuote, "ab\\'c" },
        { "ab\"c", QuoteChar.SingleQuote, "ab\"c" },
        { "ab`c", QuoteChar.Backtick, "ab\\`c" },
        { "ab\u008fc", QuoteChar.DoubleQuote, "ab\\u008Fc" },
        { "\U0001D7D8\U0001D7D9", QuoteChar.DoubleQuote, "\\uD835\\uDFD8\\uD835\\uDFD9" },
    };

    [Theory]
    [MemberData(nameof(EscapeNonAsciiStringCases))]
    public void EscapeNonAsciiString(string s, QuoteChar quoteChar, string expected)
    {
        Assert.Equal(expected, PrinterUtil.escapeNonAsciiString(s, quoteChar));
    }

    public static TheoryData<string, QuoteChar, string> EscapeJsxAttributeStringCases => new()
    {
        { "", QuoteChar.DoubleQuote, "" },
        { "abc", QuoteChar.DoubleQuote, "abc" },
        { "ab\"c", QuoteChar.DoubleQuote, "ab&quot;c" },
        { "ab\tc", QuoteChar.DoubleQuote, "ab&#x9;c" },
        { "ab\nc", QuoteChar.DoubleQuote, "ab&#xA;c" },
        { "ab'c", QuoteChar.DoubleQuote, "ab'c" },
        { "ab'c", QuoteChar.SingleQuote, "ab&apos;c" },
        { "ab\"c", QuoteChar.SingleQuote, "ab\"c" },
        { "ab\u008fc", QuoteChar.DoubleQuote, "ab\u008Fc" },
        { "\U0001D7D8\U0001D7D9", QuoteChar.DoubleQuote, "\U0001D7D8\U0001D7D9" },
    };

    [Theory]
    [MemberData(nameof(EscapeJsxAttributeStringCases))]
    public void EscapeJsxAttributeString(string s, QuoteChar quoteChar, string expected)
    {
        Assert.Equal(expected, PrinterUtil.escapeJsxAttributeString(s, quoteChar));
    }

    public static TheoryData<string, int, bool> TripleSlashCases => new()
    {
        // kind: 0 = Go's zero value (defaulted to a single-line comment over the whole string), else the Kind to use
        // over an empty range.
        { "", (int)Kind.MultiLineCommentTrivia, false },
        { "", (int)Kind.SingleLineCommentTrivia, false },
        { "/a", 0, false },
        { "//", 0, false },
        { "//a", 0, false },
        { "///", 0, false },
        { "///a", 0, false },
        { "///<reference path=\"foo\" />", 0, true },
        { "///<reference types=\"foo\" />", 0, true },
        { "///<reference lib=\"foo\" />", 0, true },
        { "///<reference no-default-lib=\"foo\" />", 0, true },
        { "///<amd-dependency path=\"foo\" />", 0, true },
        { "///<amd-module />", 0, true },
        { "/// <reference path=\"foo\" />", 0, true },
        { "/// <reference types=\"foo\" />", 0, true },
        { "/// <reference lib=\"foo\" />", 0, true },
        { "/// <reference no-default-lib=\"foo\" />", 0, true },
        { "/// <amd-dependency path=\"foo\" />", 0, true },
        { "/// <amd-module />", 0, true },
        { "/// <reference path=\"foo\"/>", 0, true },
        { "/// <reference types=\"foo\"/>", 0, true },
        { "/// <reference lib=\"foo\"/>", 0, true },
        { "/// <reference no-default-lib=\"foo\"/>", 0, true },
        { "/// <amd-dependency path=\"foo\"/>", 0, true },
        { "/// <amd-module/>", 0, true },
        { "/// <reference path='foo' />", 0, true },
        { "/// <reference types='foo' />", 0, true },
        { "/// <reference lib='foo' />", 0, true },
        { "/// <reference no-default-lib='foo' />", 0, true },
        { "/// <amd-dependency path='foo' />", 0, true },
        { "/// <reference path=\"foo\" />  ", 0, true },
        { "/// <reference types=\"foo\" />  ", 0, true },
        { "/// <reference lib=\"foo\" />  ", 0, true },
        { "/// <reference no-default-lib=\"foo\" />  ", 0, true },
        { "/// <amd-dependency path=\"foo\" />  ", 0, true },
        { "/// <amd-module />  ", 0, true },
        { "/// <foo />", 0, false },
        { "/// <reference />", 0, false },
        { "/// <amd-dependency />", 0, false },
    };

    [Theory]
    [MemberData(nameof(TripleSlashCases))]
    public void IsRecognizedTripleSlashComment(string s, int kind, bool expected)
    {
        var commentRange = new CommentRange { Kind = (Kind)kind };
        if (commentRange.Kind == Kind.Unknown)
        {
            commentRange.Kind = Kind.SingleLineCommentTrivia;
            commentRange.TextRange = TextRange.NewTextRange(0, s.Length);
        }
        Assert.Equal(expected, PrinterUtil.IsRecognizedTripleSlashComment(s, commentRange));
    }

    // ---- Go-oracle escape tables ----

    private static string escapeWith(char mode, string s, QuoteChar quoteChar) => mode switch
    {
        'E' => PrinterUtil.EscapeString(s, quoteChar),
        'N' => PrinterUtil.escapeNonAsciiString(s, quoteChar),
        'J' => PrinterUtil.escapeJsxAttributeString(s, quoteChar),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    [Theory]
    [MemberData(nameof(GoOracleEscapeCases))]
    public void EscapeMatchesGoOracle(string s, QuoteChar quoteChar, char mode, string expected)
    {
        Assert.Equal(expected, escapeWith(mode, s, quoteChar));
    }

    [Theory]
    [MemberData(nameof(GoOracleModuleNameCases))]
    public void MakeIdentifierFromModuleNameMatchesGoOracle(string moduleName, string expected)
    {
        Assert.Equal(expected, PrinterUtil.makeIdentifierFromModuleName(moduleName));
    }

    public static TheoryData<string, QuoteChar, char, string> GoOracleEscapeCases => new()
    {
        { "a\u2028b", QuoteChar.DoubleQuote, 'E', "a\\u2028b" }, // ls
        { "a\u2028b", QuoteChar.DoubleQuote, 'N', "a\\u2028b" }, // ls
        { "a\u2028b", QuoteChar.DoubleQuote, 'J', "a&#x2028;b" }, // ls
        { "a\u2028b", QuoteChar.SingleQuote, 'E', "a\\u2028b" }, // ls
        { "a\u2028b", QuoteChar.SingleQuote, 'N', "a\\u2028b" }, // ls
        { "a\u2028b", QuoteChar.SingleQuote, 'J', "a&#x2028;b" }, // ls
        { "a\u2028b", QuoteChar.Backtick, 'E', "a\\u2028b" }, // ls
        { "a\u2028b", QuoteChar.Backtick, 'N', "a\\u2028b" }, // ls
        { "a\u2028b", QuoteChar.Backtick, 'J', "a&#x2028;b" }, // ls
        { "a\u2029b\u0085c", QuoteChar.DoubleQuote, 'E', "a\\u2029b\\u0085c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.DoubleQuote, 'N', "a\\u2029b\\u0085c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.DoubleQuote, 'J', "a&#x2029;b&#x85;c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.SingleQuote, 'E', "a\\u2029b\\u0085c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.SingleQuote, 'N', "a\\u2029b\\u0085c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.SingleQuote, 'J', "a&#x2029;b&#x85;c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.Backtick, 'E', "a\\u2029b\\u0085c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.Backtick, 'N', "a\\u2029b\\u0085c" }, // ps_nel
        { "a\u2029b\u0085c", QuoteChar.Backtick, 'J', "a&#x2029;b&#x85;c" }, // ps_nel
        { "\0", QuoteChar.DoubleQuote, 'E', "\\0" }, // nul
        { "\0", QuoteChar.DoubleQuote, 'N', "\\0" }, // nul
        { "\0", QuoteChar.DoubleQuote, 'J', "&#0;" }, // nul
        { "\0", QuoteChar.SingleQuote, 'E', "\\0" }, // nul
        { "\0", QuoteChar.SingleQuote, 'N', "\\0" }, // nul
        { "\0", QuoteChar.SingleQuote, 'J', "&#0;" }, // nul
        { "\0", QuoteChar.Backtick, 'E', "\\0" }, // nul
        { "\0", QuoteChar.Backtick, 'N', "\\0" }, // nul
        { "\0", QuoteChar.Backtick, 'J', "&#0;" }, // nul
        { "\u00001", QuoteChar.DoubleQuote, 'E', "\\x001" }, // nul_digit
        { "\u00001", QuoteChar.DoubleQuote, 'N', "\\x001" }, // nul_digit
        { "\u00001", QuoteChar.DoubleQuote, 'J', "&#0;1" }, // nul_digit
        { "\u00001", QuoteChar.SingleQuote, 'E', "\\x001" }, // nul_digit
        { "\u00001", QuoteChar.SingleQuote, 'N', "\\x001" }, // nul_digit
        { "\u00001", QuoteChar.SingleQuote, 'J', "&#0;1" }, // nul_digit
        { "\u00001", QuoteChar.Backtick, 'E', "\\x001" }, // nul_digit
        { "\u00001", QuoteChar.Backtick, 'N', "\\x001" }, // nul_digit
        { "\u00001", QuoteChar.Backtick, 'J', "&#0;1" }, // nul_digit
        { "\0x", QuoteChar.DoubleQuote, 'E', "\\0x" }, // nul_x
        { "\0x", QuoteChar.DoubleQuote, 'N', "\\0x" }, // nul_x
        { "\0x", QuoteChar.DoubleQuote, 'J', "&#0;x" }, // nul_x
        { "\0x", QuoteChar.SingleQuote, 'E', "\\0x" }, // nul_x
        { "\0x", QuoteChar.SingleQuote, 'N', "\\0x" }, // nul_x
        { "\0x", QuoteChar.SingleQuote, 'J', "&#0;x" }, // nul_x
        { "\0x", QuoteChar.Backtick, 'E', "\\0x" }, // nul_x
        { "\0x", QuoteChar.Backtick, 'N', "\\0x" }, // nul_x
        { "\0x", QuoteChar.Backtick, 'J', "&#0;x" }, // nul_x
        { "${a}", QuoteChar.DoubleQuote, 'E', "${a}" }, // dollar_brace
        { "${a}", QuoteChar.DoubleQuote, 'N', "${a}" }, // dollar_brace
        { "${a}", QuoteChar.DoubleQuote, 'J', "${a}" }, // dollar_brace
        { "${a}", QuoteChar.SingleQuote, 'E', "${a}" }, // dollar_brace
        { "${a}", QuoteChar.SingleQuote, 'N', "${a}" }, // dollar_brace
        { "${a}", QuoteChar.SingleQuote, 'J', "${a}" }, // dollar_brace
        { "${a}", QuoteChar.Backtick, 'E', "\\${a}" }, // dollar_brace
        { "${a}", QuoteChar.Backtick, 'N', "\\${a}" }, // dollar_brace
        { "${a}", QuoteChar.Backtick, 'J', "&#x24;{a}" }, // dollar_brace
        { "$a", QuoteChar.DoubleQuote, 'E', "$a" }, // dollar
        { "$a", QuoteChar.DoubleQuote, 'N', "$a" }, // dollar
        { "$a", QuoteChar.DoubleQuote, 'J', "$a" }, // dollar
        { "$a", QuoteChar.SingleQuote, 'E', "$a" }, // dollar
        { "$a", QuoteChar.SingleQuote, 'N', "$a" }, // dollar
        { "$a", QuoteChar.SingleQuote, 'J', "$a" }, // dollar
        { "$a", QuoteChar.Backtick, 'E', "$a" }, // dollar
        { "$a", QuoteChar.Backtick, 'N', "$a" }, // dollar
        { "$a", QuoteChar.Backtick, 'J', "$a" }, // dollar
        { "a$", QuoteChar.DoubleQuote, 'E', "a$" }, // dollar_end
        { "a$", QuoteChar.DoubleQuote, 'N', "a$" }, // dollar_end
        { "a$", QuoteChar.DoubleQuote, 'J', "a$" }, // dollar_end
        { "a$", QuoteChar.SingleQuote, 'E', "a$" }, // dollar_end
        { "a$", QuoteChar.SingleQuote, 'N', "a$" }, // dollar_end
        { "a$", QuoteChar.SingleQuote, 'J', "a$" }, // dollar_end
        { "a$", QuoteChar.Backtick, 'E', "a$" }, // dollar_end
        { "a$", QuoteChar.Backtick, 'N', "a$" }, // dollar_end
        { "a$", QuoteChar.Backtick, 'J', "a$" }, // dollar_end
        { "a\r\nb", QuoteChar.DoubleQuote, 'E', "a\\r\\nb" }, // crlf
        { "a\r\nb", QuoteChar.DoubleQuote, 'N', "a\\r\\nb" }, // crlf
        { "a\r\nb", QuoteChar.DoubleQuote, 'J', "a&#xD;&#xA;b" }, // crlf
        { "a\r\nb", QuoteChar.SingleQuote, 'E', "a\\r\\nb" }, // crlf
        { "a\r\nb", QuoteChar.SingleQuote, 'N', "a\\r\\nb" }, // crlf
        { "a\r\nb", QuoteChar.SingleQuote, 'J', "a&#xD;&#xA;b" }, // crlf
        { "a\r\nb", QuoteChar.Backtick, 'E', "a\\r\\nb" }, // crlf
        { "a\r\nb", QuoteChar.Backtick, 'N', "a\\r\\nb" }, // crlf
        { "a\r\nb", QuoteChar.Backtick, 'J', "a&#xD;\u000Ab" }, // crlf
        { "a\nb", QuoteChar.DoubleQuote, 'E', "a\\nb" }, // lf
        { "a\nb", QuoteChar.DoubleQuote, 'N', "a\\nb" }, // lf
        { "a\nb", QuoteChar.DoubleQuote, 'J', "a&#xA;b" }, // lf
        { "a\nb", QuoteChar.SingleQuote, 'E', "a\\nb" }, // lf
        { "a\nb", QuoteChar.SingleQuote, 'N', "a\\nb" }, // lf
        { "a\nb", QuoteChar.SingleQuote, 'J', "a&#xA;b" }, // lf
        { "a\nb", QuoteChar.Backtick, 'E', "a\u000Ab" }, // lf
        { "a\nb", QuoteChar.Backtick, 'N', "a\u000Ab" }, // lf
        { "a\nb", QuoteChar.Backtick, 'J', "a\u000Ab" }, // lf
        { "a\rb", QuoteChar.DoubleQuote, 'E', "a\\rb" }, // cr
        { "a\rb", QuoteChar.DoubleQuote, 'N', "a\\rb" }, // cr
        { "a\rb", QuoteChar.DoubleQuote, 'J', "a&#xD;b" }, // cr
        { "a\rb", QuoteChar.SingleQuote, 'E', "a\\rb" }, // cr
        { "a\rb", QuoteChar.SingleQuote, 'N', "a\\rb" }, // cr
        { "a\rb", QuoteChar.SingleQuote, 'J', "a&#xD;b" }, // cr
        { "a\rb", QuoteChar.Backtick, 'E', "a\\rb" }, // cr
        { "a\rb", QuoteChar.Backtick, 'N', "a\\rb" }, // cr
        { "a\rb", QuoteChar.Backtick, 'J', "a&#xD;b" }, // cr
        { "\uD83D\uDE00", QuoteChar.DoubleQuote, 'E', "\uD83D\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.DoubleQuote, 'N', "\\uD83D\\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.DoubleQuote, 'J', "\uD83D\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.SingleQuote, 'E', "\uD83D\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.SingleQuote, 'N', "\\uD83D\\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.SingleQuote, 'J', "\uD83D\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.Backtick, 'E', "\uD83D\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.Backtick, 'N', "\\uD83D\\uDE00" }, // emoji
        { "\uD83D\uDE00", QuoteChar.Backtick, 'J', "\uD83D\uDE00" }, // emoji
        { "\uD800x", QuoteChar.DoubleQuote, 'E', "\\uD800x" }, // lone_hi
        { "\uD800x", QuoteChar.DoubleQuote, 'N', "\\uD800x" }, // lone_hi
        { "\uD800x", QuoteChar.DoubleQuote, 'J', "&#xD800;x" }, // lone_hi
        { "\uD800x", QuoteChar.SingleQuote, 'E', "\\uD800x" }, // lone_hi
        { "\uD800x", QuoteChar.SingleQuote, 'N', "\\uD800x" }, // lone_hi
        { "\uD800x", QuoteChar.SingleQuote, 'J', "&#xD800;x" }, // lone_hi
        { "\uD800x", QuoteChar.Backtick, 'E', "\\uD800x" }, // lone_hi
        { "\uD800x", QuoteChar.Backtick, 'N', "\\uD800x" }, // lone_hi
        { "\uD800x", QuoteChar.Backtick, 'J', "&#xD800;x" }, // lone_hi
        { "x\uDFFF", QuoteChar.DoubleQuote, 'E', "x\\uDFFF" }, // lone_lo
        { "x\uDFFF", QuoteChar.DoubleQuote, 'N', "x\\uDFFF" }, // lone_lo
        { "x\uDFFF", QuoteChar.DoubleQuote, 'J', "x&#xDFFF;" }, // lone_lo
        { "x\uDFFF", QuoteChar.SingleQuote, 'E', "x\\uDFFF" }, // lone_lo
        { "x\uDFFF", QuoteChar.SingleQuote, 'N', "x\\uDFFF" }, // lone_lo
        { "x\uDFFF", QuoteChar.SingleQuote, 'J', "x&#xDFFF;" }, // lone_lo
        { "x\uDFFF", QuoteChar.Backtick, 'E', "x\\uDFFF" }, // lone_lo
        { "x\uDFFF", QuoteChar.Backtick, 'N', "x\\uDFFF" }, // lone_lo
        { "x\uDFFF", QuoteChar.Backtick, 'J', "x&#xDFFF;" }, // lone_lo
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.DoubleQuote, 'E', "\\b\\f\\v\u007F\\u001B\\u0001" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.DoubleQuote, 'N', "\\b\\f\\v\u007F\\u001B\\u0001" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.DoubleQuote, 'J', "&#x8;&#xC;&#xB;\u007F&#x1B;&#x1;" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.SingleQuote, 'E', "\\b\\f\\v\u007F\\u001B\\u0001" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.SingleQuote, 'N', "\\b\\f\\v\u007F\\u001B\\u0001" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.SingleQuote, 'J', "&#x8;&#xC;&#xB;\u007F&#x1B;&#x1;" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.Backtick, 'E', "\\b\\f\\v\u007F\\u001B\\u0001" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.Backtick, 'N', "\\b\\f\\v\u007F\\u001B\\u0001" }, // controls
        { "\b\f\v\u007F\u001B\u0001", QuoteChar.Backtick, 'J', "&#x8;&#xC;&#xB;\u007F&#x1B;&#x1;" }, // controls
        { "a\\b", QuoteChar.DoubleQuote, 'E', "a\\\\b" }, // backslash
        { "a\\b", QuoteChar.DoubleQuote, 'N', "a\\\\b" }, // backslash
        { "a\\b", QuoteChar.DoubleQuote, 'J', "a\\b" }, // backslash
        { "a\\b", QuoteChar.SingleQuote, 'E', "a\\\\b" }, // backslash
        { "a\\b", QuoteChar.SingleQuote, 'N', "a\\\\b" }, // backslash
        { "a\\b", QuoteChar.SingleQuote, 'J', "a\\b" }, // backslash
        { "a\\b", QuoteChar.Backtick, 'E', "a\\\\b" }, // backslash
        { "a\\b", QuoteChar.Backtick, 'N', "a\\\\b" }, // backslash
        { "a\\b", QuoteChar.Backtick, 'J', "a\\b" }, // backslash
        { "'\"`", QuoteChar.DoubleQuote, 'E', "'\\\"`" }, // quotes
        { "'\"`", QuoteChar.DoubleQuote, 'N', "'\\\"`" }, // quotes
        { "'\"`", QuoteChar.DoubleQuote, 'J', "'&quot;`" }, // quotes
        { "'\"`", QuoteChar.SingleQuote, 'E', "\\'\"`" }, // quotes
        { "'\"`", QuoteChar.SingleQuote, 'N', "\\'\"`" }, // quotes
        { "'\"`", QuoteChar.SingleQuote, 'J', "&apos;\"`" }, // quotes
        { "'\"`", QuoteChar.Backtick, 'E', "'\"\\`" }, // quotes
        { "'\"`", QuoteChar.Backtick, 'N', "'\"\\`" }, // quotes
        { "'\"`", QuoteChar.Backtick, 'J', "'\"&#x60;" }, // quotes
        { "\u00E9", QuoteChar.DoubleQuote, 'E', "\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.DoubleQuote, 'N', "\\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.DoubleQuote, 'J', "\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.SingleQuote, 'E', "\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.SingleQuote, 'N', "\\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.SingleQuote, 'J', "\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.Backtick, 'E', "\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.Backtick, 'N', "\\u00E9" }, // e_acute
        { "\u00E9", QuoteChar.Backtick, 'J', "\u00E9" }, // e_acute
        { "\u00FF\uFFFF", QuoteChar.DoubleQuote, 'E', "\u00FF\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.DoubleQuote, 'N', "\\u00FF\\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.DoubleQuote, 'J', "\u00FF\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.SingleQuote, 'E', "\u00FF\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.SingleQuote, 'N', "\\u00FF\\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.SingleQuote, 'J', "\u00FF\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.Backtick, 'E', "\u00FF\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.Backtick, 'N', "\\u00FF\\uFFFF" }, // ff
        { "\u00FF\uFFFF", QuoteChar.Backtick, 'J', "\u00FF\uFFFF" }, // ff
        { "\uDBFF\uDFFF", QuoteChar.DoubleQuote, 'E', "\uDBFF\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.DoubleQuote, 'N', "\\uDBFF\\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.DoubleQuote, 'J', "\uDBFF\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.SingleQuote, 'E', "\uDBFF\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.SingleQuote, 'N', "\\uDBFF\\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.SingleQuote, 'J', "\uDBFF\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.Backtick, 'E', "\uDBFF\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.Backtick, 'N', "\\uDBFF\\uDFFF" }, // maxcp
        { "\uDBFF\uDFFF", QuoteChar.Backtick, 'J', "\uDBFF\uDFFF" }, // maxcp
        { "\uFEFF", QuoteChar.DoubleQuote, 'E', "\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.DoubleQuote, 'N', "\\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.DoubleQuote, 'J', "\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.SingleQuote, 'E', "\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.SingleQuote, 'N', "\\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.SingleQuote, 'J', "\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.Backtick, 'E', "\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.Backtick, 'N', "\\uFEFF" }, // bom
        { "\uFEFF", QuoteChar.Backtick, 'J', "\uFEFF" }, // bom
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.DoubleQuote, 'E', "x\u00E9\uD83D\uDE00\\n'" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.DoubleQuote, 'N', "x\\u00E9\\uD83D\\uDE00\\n'" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.DoubleQuote, 'J', "x\u00E9\uD83D\uDE00&#xA;'" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.SingleQuote, 'E', "x\u00E9\uD83D\uDE00\\n\\'" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.SingleQuote, 'N', "x\\u00E9\\uD83D\\uDE00\\n\\'" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.SingleQuote, 'J', "x\u00E9\uD83D\uDE00&#xA;&apos;" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.Backtick, 'E', "x\u00E9\uD83D\uDE00\u000A'" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.Backtick, 'N', "x\\u00E9\\uD83D\\uDE00\u000A'" }, // mixed
        { "x\u00E9\uD83D\uDE00\n'", QuoteChar.Backtick, 'J', "x\u00E9\uD83D\uDE00\u000A'" }, // mixed
    };

    public static TheoryData<string, string> GoOracleModuleNameCases => new()
    {
        { "foo", "foo" },
        { "foo-bar", "foo_bar" },
        { "./foo/bar.js", "bar_js" },
        { "1abc", "_1abc" },
        { "\u00E9", "__" },
        { "a\uD83D\uDE00b", "a____b" },
        { "a\u2028b", "a___b" },
        { "@scope/pkg", "pkg" },
        { "", "" },
        { "9", "_9" },
        { "a\uD800b", "a___b" }, // Go input: "a" + EncodeJSStringRune(0xD800) + "b"
        { "a1", "a1" },
        { "_x$y", "_x_y" },
        { "lodash.debounce", "lodash_debounce" },
        { "\u4E2D\u6587", "______" },
    };
}

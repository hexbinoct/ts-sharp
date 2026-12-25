// C#-only test (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Scanning;
using Xunit;

namespace TsSharp.Tests.ScannerTests;

public class IdentifierTableTests
{
    [Fact]
    public void MatchFindsTheEndOfAnIdentifier()
    {
        const string part = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_$";
        for (int c = 0; c <= char.MaxValue; c++)
        {
            string text = "a" + (char)c + "bcdefghijklmnopq";
            Assert.Equal(part.Contains((char)c) ? 16 : 1, IdentifierTable.Match(text, out _, out _));
        }
        for (int length = 0; length <= 15; length++)
        {
            string name = "aZ09_$xyz012345"[..length];
            Assert.Equal(length, IdentifierTable.Match(name + " aaaaaaaaaaaaaaaa", out ulong low, out ulong high));
            byte[] bytes = [.. BitConverter.GetBytes(low), .. BitConverter.GetBytes(high)];
            Assert.Equal(name, Encoding.ASCII.GetString(bytes).TrimEnd('\0'));
        }
    }

    [Fact]
    public void FindsWhatWasAddedAlsoAfterGrowing()
    {
        var table = new IdentifierTable();
        for (int round = 0; round < 3; round++)
        {
            table.Reset(round == 1 ? 1 : 100_000); // a small file after a large one, and the other way round
            var added = new Dictionary<string, string>();
            for (int i = 0; i < 5000; i++)
            {
                string name = "n" + i * 7919 % 4000;
                IdentifierTable.Match(name.PadRight(16), out ulong low, out ulong high);
                var (text, token) = table.Find(low, high, out int slot);
                Assert.Equal(added.GetValueOrDefault(name), text);
                if (text is null)
                {
                    table.Add(slot, low, high, added[name] = name, Kind.Identifier);
                }
                else
                {
                    Assert.Same(added[name], text);
                    Assert.Equal(Kind.Identifier, token);
                }
            }
            IdentifierTable.Match("instanceof      ", out ulong keywordLow, out ulong keywordHigh);
            Assert.Equal(("instanceof", Kind.InstanceOfKeyword), table.Find(keywordLow, keywordHigh, out _));
        }
    }

    [Theory]
    [InlineData("var abc")] // the text ends less than 16 characters after the identifier
    [InlineData("var abc                              ")]
    [InlineData("typeof constructor instanceof a2345678901234 a23456789012345 a234567890123456 a2345678901234567                 ")]
    [InlineData("abc\\u0064 abc\u00e4 abc\u4e2d \ud835\udc9c $ _ $_ a\\u{62}c d\\ e                                              ")]
    [InlineData("a.b?.c#d @e `f${g}h` <i>j</i> 0k 1n 'l'                                                                    ")]
    public void SameTokensWithAndWithoutTheTable(string text)
    {
        var expected = Scan(text, false);
        Assert.Equal(expected, Scan(text, true));
    }

    private static List<(Kind, int, int, string?)> Scan(string text, bool useTable)
    {
        var scanner = Scanner.NewScanner();
        scanner.SetText(text);
        if (useTable)
        {
            scanner.UseIdentifierTable(text.Length);
        }
        var tokens = new List<(Kind, int, int, string?)>();
        Kind kind;
        do
        {
            kind = scanner.Scan();
            string? value = kind == Kind.Identifier || AstUtil.IsKeyword(kind) ? scanner.TokenValue() : null;
            tokens.Add((kind, scanner.TokenStart(), scanner.TokenEnd(), value));
        }
        while (kind != Kind.EndOfFile);
        return tokens;
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/glob/glob_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Globbing;
using Xunit;

namespace TsSharp.Tests.Glob;

public class GlobTests
{
    [Theory]
    [InlineData("[0-9]")]
    [InlineData("[!0-9]")]
    [InlineData("example.[!α-ω]")]
    public void String(string pattern)
    {
        var (g, err) = GlobUtil.Parse(pattern);
        Assert.Null(err);
        Assert.Equal(pattern, g!.ToString());
    }

    [Theory]
    [InlineData("[!0-9]", "a", true)]
    [InlineData("[!0-9]", "0", false)]
    [InlineData("[!0-9]", "5", false)]
    [InlineData("[!0-9]", "9", false)]
    [InlineData("[!0-9]", "/", false)]
    [InlineData("[!0-9]", "", false)]
    [InlineData("[!α-ω]", "a", true)]
    [InlineData("[!α-ω]", "β", false)]
    [InlineData("a/*/c", "a/b/c", true)]
    [InlineData("*/c", "b/c", true)]
    [InlineData("a/*/c", "a/b//c", true)]
    [InlineData("a/*/c", "a/b/d/c", false)]
    [InlineData("*/c", "bc", false)]
    [InlineData("*b/c", "abbb/c", true)]
    [InlineData("*b/c", "abbb/d", false)]
    [InlineData("a/", "a", false)]
    [InlineData("a/", "a/", true)]
    [InlineData("a/", "a///", true)]
    [InlineData("*/", "b/", true)]
    public void Match(string pattern, string input, bool want)
    {
        var (g, err) = GlobUtil.Parse(pattern);
        Assert.Null(err);
        Assert.Equal(want, g!.Match(input));
    }

    // C#-only (no Go counterpart): the parse errors and the patterns tsoptions builds (wildcard directory globs).
    [Theory]
    [InlineData("a**", "** may only be adjacent to '/'")]
    [InlineData("**a", "** may only be adjacent to '/'")]
    [InlineData("{a,b", "unmatched '{'")]
    [InlineData("[", "'[' patterns must be of the form [x-y]")]
    [InlineData("[a]", "'[' patterns must be of the form [x-y]")]
    [InlineData("[a-b", "'[' patterns must be of the form [x-y]")]
    [InlineData("[!", "'[' patterns must be of the form [x-y]")]
    public void ParseErrors(string pattern, string message)
    {
        var (g, err) = GlobUtil.Parse(pattern);
        Assert.Null(g);
        Assert.Equal(message, err!.Message);
    }

    [Fact]
    public void ParseErrorLoneSurrogate()
    {
        // UTF16: a lone surrogate stands for Go's invalid UTF-8 byte (theory data cannot carry one).
        var (g, err) = GlobUtil.Parse("[" + (char)0xD800 + "-b]");
        Assert.Null(g);
        Assert.Equal("invalid UTF-8 encoding", err!.Message);
    }

    [Theory]
    [InlineData("/src/**/*.{ts,tsx,d.ts}", "/src/a.ts", true)]
    [InlineData("/src/**/*.{ts,tsx,d.ts}", "/src/x/y/a.tsx", true)]
    [InlineData("/src/**/*.{ts,tsx,d.ts}", "/src/x/y/a.js", false)]
    [InlineData("/src/*.{ts,tsx}", "/src/x/a.ts", false)]
    [InlineData("/src/*.{ts,tsx}", "/src/a.ts", true)]
    [InlineData("**/", "anything/at/all", true)]
    [InlineData("**/a", "a", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "a/c", false)]
    public void MatchWildcardPatterns(string pattern, string input, bool want)
    {
        var (g, err) = GlobUtil.Parse(pattern);
        Assert.Null(err);
        Assert.Equal(want, g!.Match(input));
        Assert.Equal(pattern, g.ToString());
    }
}

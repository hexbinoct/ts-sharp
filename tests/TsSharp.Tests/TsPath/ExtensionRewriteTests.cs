// Ported from TypeScript v7.1.2: tsc/internal/tspath/extensionrewrite_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.TsPath;

// Go: package tspath_test (external test package), so everything is qualified.
public class ExtensionRewriteTests
{
    [Fact]
    public void TestRewriteExtension()
    {
        ExtensionRewrite[] rewrites =
        [
            new() { Source = ".z", Target = ".js" },
            new() { Source = ".y.z", Target = ".mjs" },
        ];

        (ModuleSpecifier rewritten, bool ok) = TsPathUtil.ToModuleSpecifier("./Widget.y.z").RewriteExtension(rewrites, TsPathUtil.CaseSensitive);
        Assert.True(ok);
        Assert.Equal(TsPathUtil.ToModuleSpecifier("./Widget.mjs"), rewritten);

        (rewritten, ok) = TsPathUtil.ToModuleSpecifier("./Widget.Y.Z").RewriteExtension(rewrites, TsPathUtil.CaseInsensitive);
        Assert.True(ok);
        Assert.Equal(TsPathUtil.ToModuleSpecifier("./Widget.mjs"), rewritten);

        (rewritten, ok) = TsPathUtil.ToModuleSpecifier(".y").RewriteExtension(rewrites, TsPathUtil.CaseSensitive);
        Assert.False(ok);
        Assert.Equal(TsPathUtil.ToModuleSpecifier(".y"), rewritten);

        rewrites = [.. rewrites, new() { Source = ".identity.y.z", Target = ".identity.y.z" }];
        (rewritten, ok) = TsPathUtil.ToModuleSpecifier("./Widget.IDENTITY.Y.Z").RewriteExtension(rewrites, TsPathUtil.CaseInsensitive);
        Assert.False(ok);
        Assert.Equal(TsPathUtil.ToModuleSpecifier("./Widget.IDENTITY.Y.Z"), rewritten);
        Assert.False(TsPathUtil.ToModuleSpecifier("./Widget.identity.y.z").ShouldRewriteExtension(rewrites, TsPathUtil.CaseSensitive));
    }

    [Theory]
    [InlineData("/src/Widget.y.z", "/src/Widget.mjs", CaseSensitivity.CaseSensitive, true)]
    [InlineData("/src/Widget.Y.Z", "/src/Widget.mjs", CaseSensitivity.CaseInsensitive, true)]
    [InlineData("/src/Widget.Y.Z", "/src/Widget.Y.Z", CaseSensitivity.CaseSensitive, false)]
    [InlineData("/src/Widget.IDENTITY.Y.Z", "/src/Widget.IDENTITY.Y.Z", CaseSensitivity.CaseInsensitive, false)]
    [InlineData("/src/Widget.txt", "/src/Widget.txt", CaseSensitivity.CaseSensitive, false)]
    public void TestRootedFilePathRewriteExtension(string path, string expected, CaseSensitivity caseSensitivity, bool expectedChanged)
    {
        ExtensionRewrite[] rewrites =
        [
            new(".z", ".js"),
            new(".y.z", ".mjs"),
            new(".identity.y.z", ".identity.y.z"),
        ];
        RootedFilePath file = TsPathUtil.RootedFilePathFromNormalized(path);
        (RootedFilePath rewritten, bool changed) = file.RewriteExtension(rewrites, caseSensitivity);
        Assert.Equal(TsPathUtil.RootedFilePathFromNormalized(expected), rewritten);
        Assert.Equal(expectedChanged, changed);
    }

    [Theory]
    [InlineData("./Card.astro", true)]
    [InlineData("../Card.astro", true)]
    [InlineData("./file.ts", true)]
    [InlineData("./file.d.ts", false)]
    [InlineData("./file.d.astro.ts", false)]
    [InlineData("./file.js", false)]
    [InlineData("package.astro", false)]
    [InlineData("/Card.astro", false)]
    public void TestModuleSpecifierShouldRewriteExtension(string specifier, bool expected)
    {
        ExtensionRewrite[] rewrites = [new() { Source = ".astro", Target = ".js" }];
        Assert.Equal(expected, TsPathUtil.ToModuleSpecifier(specifier).ShouldRewriteExtension(rewrites, TsPathUtil.CaseSensitive));
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/extendedconfigcache_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Execute.Tsc;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Execute;

public sealed class ExtendedConfigCacheTests
{
    [Theory]
    // Regression test: a tsconfig extends cycle should produce an error, not a deadlock when using the tsc ExtendedConfigCache.
    [InlineData("self-referencing extends", """{"extends": "./base.json"}""", "/project/base.json", """{"extends": "./base.json"}""")]
    // Two config files that extend each other.
    [InlineData("mutual extends cycle", """{"extends": "./other.json"}""", "/project/other.json", """{"extends": "./tsconfig.json"}""")]
    // On a case-insensitive FS, ./Base.json and ./base.json resolve to the same cache entry. The cycle check must use
    // canonical paths to avoid deadlock.
    [InlineData("case-insensitive self-referencing extends", """{"extends": "./Base.json"}""", "/project/base.json", """{"extends": "./base.json"}""")]
    public void TestExtendedConfigCacheExtendsCircularity(string name, string tsconfig, string otherPath, string other)
    {
        _ = name;
        var files = new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = tsconfig,
            [otherPath] = other,
            ["/project/main.ts"] = "// Hello World!",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var cache = new TsSharp.Execute.Tsc.ExtendedConfigCache();

        var (cmd, _) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(TsPathUtil.RootedFilePathFromNormalized("/project/tsconfig.json"), null, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), cache);
        Assert.NotNull(cmd);
        Assert.Contains(cmd.Errors, d => d != null && d.Code() == 18000);
    }

    [Fact]
    public void TestExtendedConfigCacheNullExtendsDoesNotPanic()
    {
        var files = new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = """{"extends": null}""",
            ["/project/main.ts"] = "// Hello World!",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var cache = new TsSharp.Execute.Tsc.ExtendedConfigCache();

        var (cmd, _) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(TsPathUtil.RootedFilePathFromNormalized("/project/tsconfig.json"), null, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), cache);
        Assert.NotNull(cmd);
        Assert.NotEmpty(cmd.Errors);
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/vfsmatch_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using TsSharp.Vfs.VfsTest;
using TsSharp.Vfs.WrapVfs;
using Xunit;
using static TsSharp.Vfs.VfsMatch.VfsMatchUtil;

namespace TsSharp.Tests.Vfs.VfsMatchTests;

// Test cases modeled after TypeScript's matchFiles tests in
// tsc/testdata/fixtures/testRunner/unittests/config/matchFiles.ts

internal sealed record ReadDirTestCase(
    string Name,
    Func<IFS> Host,
    Action<List<string>> Expect,
    string[]? Extensions = null,
    string[]? Excludes = null,
    string[]? Includes = null,
    int Depth = 0,
    string CurrentDir = "",
    string Path = "");

internal static class VfsMatchTestHosts
{
    private static IFS FromMap(Dictionary<string, string> m, CaseSensitivity cs) => VfsTestUtil.FromMap(m, cs);

    // caseInsensitiveHost simulates a Windows-like file system
    internal static IFS CaseInsensitiveHost() => FromMap(new()
    {
        ["/dev/a.ts"] = "",
        ["/dev/a.d.ts"] = "",
        ["/dev/a.js"] = "",
        ["/dev/b.ts"] = "",
        ["/dev/b.js"] = "",
        ["/dev/c.d.ts"] = "",
        ["/dev/z/a.ts"] = "",
        ["/dev/z/abz.ts"] = "",
        ["/dev/z/aba.ts"] = "",
        ["/dev/z/b.ts"] = "",
        ["/dev/z/bbz.ts"] = "",
        ["/dev/z/bba.ts"] = "",
        ["/dev/x/a.ts"] = "",
        ["/dev/x/aa.ts"] = "",
        ["/dev/x/b.ts"] = "",
        ["/dev/x/y/a.ts"] = "",
        ["/dev/x/y/b.ts"] = "",
        ["/dev/js/a.js"] = "",
        ["/dev/js/b.js"] = "",
        ["/dev/js/d.min.js"] = "",
        ["/dev/js/ab.min.js"] = "",
        ["/ext/ext.ts"] = "",
        ["/ext/b/a..b.ts"] = "",
    }, CaseSensitivity.CaseInsensitive);

    // caseSensitiveHost simulates a Unix-like case-sensitive file system
    internal static IFS CaseSensitiveHost() => FromMap(new()
    {
        ["/dev/a.ts"] = "",
        ["/dev/a.d.ts"] = "",
        ["/dev/a.js"] = "",
        ["/dev/b.ts"] = "",
        ["/dev/b.js"] = "",
        ["/dev/A.ts"] = "",
        ["/dev/B.ts"] = "",
        ["/dev/c.d.ts"] = "",
        ["/dev/z/a.ts"] = "",
        ["/dev/z/abz.ts"] = "",
        ["/dev/z/aba.ts"] = "",
        ["/dev/z/b.ts"] = "",
        ["/dev/z/bbz.ts"] = "",
        ["/dev/z/bba.ts"] = "",
        ["/dev/x/a.ts"] = "",
        ["/dev/x/b.ts"] = "",
        ["/dev/x/y/a.ts"] = "",
        ["/dev/x/y/b.ts"] = "",
        ["/dev/q/a/c/b/d.ts"] = "",
        ["/dev/js/a.js"] = "",
        ["/dev/js/b.js"] = "",
        ["/dev/js/d.MIN.js"] = "",
    }, CaseSensitivity.CaseSensitive);

    // commonFoldersHost includes node_modules, bower_components, jspm_packages
    internal static IFS CommonFoldersHost() => FromMap(new()
    {
        ["/dev/a.ts"] = "",
        ["/dev/a.d.ts"] = "",
        ["/dev/a.js"] = "",
        ["/dev/b.ts"] = "",
        ["/dev/x/a.ts"] = "",
        ["/dev/node_modules/a.ts"] = "",
        ["/dev/bower_components/a.ts"] = "",
        ["/dev/jspm_packages/a.ts"] = "",
    }, CaseSensitivity.CaseInsensitive);

    // dottedFoldersHost includes files and folders starting with a dot
    internal static IFS DottedFoldersHost() => FromMap(new()
    {
        ["/dev/x/d.ts"] = "",
        ["/dev/x/y/d.ts"] = "",
        ["/dev/x/y/.e.ts"] = "",
        ["/dev/x/.y/a.ts"] = "",
        ["/dev/.z/.b.ts"] = "",
        ["/dev/.z/c.ts"] = "",
        ["/dev/w/.u/e.ts"] = "",
        ["/dev/g.min.js/.g/g.ts"] = "",
    }, CaseSensitivity.CaseInsensitive);

    // mixedExtensionHost has various file extensions
    internal static IFS MixedExtensionHost() => FromMap(new()
    {
        ["/dev/a.ts"] = "",
        ["/dev/a.d.ts"] = "",
        ["/dev/a.js"] = "",
        ["/dev/b.tsx"] = "",
        ["/dev/b.d.ts"] = "",
        ["/dev/b.jsx"] = "",
        ["/dev/c.tsx"] = "",
        ["/dev/c.js"] = "",
        ["/dev/d.js"] = "",
        ["/dev/e.jsx"] = "",
        ["/dev/f.other"] = "",
    }, CaseSensitivity.CaseInsensitive);

    // sameNamedDeclarationsHost has files with same names but different extensions
    internal static IFS SameNamedDeclarationsHost() => FromMap(new()
    {
        ["/dev/a.tsx"] = "",
        ["/dev/a.d.ts"] = "",
        ["/dev/b.tsx"] = "",
        ["/dev/b.ts"] = "",
        ["/dev/c.tsx"] = "",
        ["/dev/m.ts"] = "",
        ["/dev/m.d.ts"] = "",
        ["/dev/n.tsx"] = "",
        ["/dev/n.ts"] = "",
        ["/dev/n.d.ts"] = "",
        ["/dev/o.ts"] = "",
        ["/dev/x.d.ts"] = "",
    }, CaseSensitivity.CaseInsensitive);

    internal static IFS Map(CaseSensitivity cs, params ReadOnlySpan<string> paths)
    {
        Dictionary<string, string> m = [];
        foreach (string p in paths)
        {
            m[p] = "";
        }
        return FromMap(m, cs);
    }

    internal static void RunReadDirectoryCase(ReadDirTestCase tc)
    {
        string currentDir = tc.CurrentDir;
        if (currentDir == "")
        {
            currentDir = "/";
        }
        string path = tc.Path;
        if (path == "")
        {
            path = "/dev";
        }
        int depth = tc.Depth;
        if (depth == 0)
        {
            depth = UnlimitedDepth;
        }
        IFS host = tc.Host();
        RootedDirectoryPath basePath = TsPathUtil.ToRootedDirectoryPath(path, TsPathUtil.RootedDirectoryPathFromAbsolute(currentDir));
        List<string> got = Strings(MatchFileNames<string>(basePath, tc.Extensions, tc.Excludes, tc.Includes, depth, host));
        tc.Expect(got);
    }

    internal static List<string> Strings(RootedFilePath[] files)
    {
        List<string> result = new(files.Length);
        foreach (RootedFilePath f in files)
        {
            result.Add(f.AsString());
        }
        return result;
    }

    internal static TheoryData<string> Names(ReadDirTestCase[] cases)
    {
        TheoryData<string> data = [];
        foreach (ReadDirTestCase tc in cases)
        {
            data.Add(tc.Name);
        }
        return data;
    }

    internal static void Run(ReadDirTestCase[] cases, string name)
    {
        foreach (ReadDirTestCase tc in cases)
        {
            if (tc.Name == name)
            {
                RunReadDirectoryCase(tc);
                return;
            }
        }
        Assert.Fail("unknown case " + name);
    }

    // Helper functions (Go: contains, hasSuffix)
    internal static bool Contains(string s, string substr) => s.Contains(substr, StringComparison.Ordinal);

    internal static bool HasSuffix(string s, string suffix) => s.EndsWith(suffix, StringComparison.Ordinal);
}

public class TestReadDirectory
{
    private static readonly string[] s_tsExts = [".ts", ".tsx", ".d.ts"];

    private static readonly ReadDirTestCase[] s_cases =
    [
        new("defaults include common package folders", VfsMatchTestHosts.CommonFoldersHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/b.ts", got);
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/node_modules/a.ts", got);
            Assert.Contains("/dev/bower_components/a.ts", got);
            Assert.Contains("/dev/jspm_packages/a.ts", got);
        }, Extensions: s_tsExts),
        new("literal includes without exclusions", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/a.ts", "/dev/b.ts"], got),
            Extensions: s_tsExts, Includes: ["a.ts", "b.ts"]),
        new("literal includes with non ts extensions excluded", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Empty(got),
            Extensions: s_tsExts, Includes: ["a.js", "b.js"]),
        new("literal includes missing files excluded", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Empty(got),
            Extensions: s_tsExts, Includes: ["z.ts", "x.ts"]),
        new("literal includes with literal excludes", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/a.ts"], got),
            Extensions: s_tsExts, Excludes: ["b.ts"], Includes: ["a.ts", "b.ts"]),
        new("literal includes with wildcard excludes", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/z/a.ts", "/dev/z/aba.ts"], got),
            Extensions: s_tsExts, Excludes: ["*.ts", "z/??z.ts", "*/b.ts"], Includes: ["a.ts", "b.ts", "z/a.ts", "z/abz.ts", "z/aba.ts", "x/b.ts"]),
        new("literal includes with recursive excludes", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/a.ts", "/dev/x/a.ts", "/dev/x/y/a.ts"], got),
            Extensions: s_tsExts, Excludes: ["**/b.ts"], Includes: ["a.ts", "b.ts", "x/a.ts", "x/b.ts", "x/y/a.ts", "x/y/b.ts"]),
        new("case sensitive exclude is respected", VfsMatchTestHosts.CaseSensitiveHost,
            got => Assert.Equal(["/dev/B.ts"], got),
            Extensions: s_tsExts, Excludes: ["**/b.ts"], Includes: ["B.ts"]),
        new("explicit includes keep common package folders", VfsMatchTestHosts.CommonFoldersHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/b.ts", got);
            Assert.Contains("/dev/node_modules/a.ts", got);
            Assert.Contains("/dev/bower_components/a.ts", got);
            Assert.Contains("/dev/jspm_packages/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["a.ts", "b.ts", "node_modules/a.ts", "bower_components/a.ts", "jspm_packages/a.ts"]),
        new("wildcard include sorted order", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            string[] expected =
            [
                "/dev/z/a.ts", "/dev/z/aba.ts", "/dev/z/abz.ts", "/dev/z/b.ts", "/dev/z/bba.ts", "/dev/z/bbz.ts",
                "/dev/x/a.ts", "/dev/x/aa.ts", "/dev/x/b.ts",
            ];
            Assert.Equal(expected, got);
        }, Extensions: s_tsExts, Includes: ["z/*.ts", "x/*.ts"]),
        new("wildcard include same named declarations excluded", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/b.ts", got);
            Assert.Contains("/dev/a.d.ts", got);
            Assert.Contains("/dev/c.d.ts", got);
        }, Extensions: s_tsExts, Includes: ["*.ts"]),
        new("wildcard star matches only ts files", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(VfsMatchTestHosts.Contains(f, ".ts") || VfsMatchTestHosts.Contains(f, ".tsx") || VfsMatchTestHosts.Contains(f, ".d.ts"), "unexpected file: " + f);
            }
            Assert.DoesNotContain("/dev/a.js", got);
            Assert.DoesNotContain("/dev/b.js", got);
        }, Extensions: s_tsExts, Includes: ["*"]),
        new("wildcard question mark single character", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/x/a.ts", "/dev/x/b.ts"], got),
            Extensions: s_tsExts, Includes: ["x/?.ts"]),
        new("wildcard recursive directory", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/z/a.ts", got);
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/x/y/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/a.ts"]),
        new("double asterisk matches zero-or-more directories", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Equal(2, got.Count);
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/x/y/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["x/**/a.ts"]),
        new("wildcard multiple recursive directories", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.True(got.Count > 0),
            Extensions: s_tsExts, Includes: ["x/y/**/a.ts", "x/**/a.ts", "z/**/a.ts"]),
        new("wildcard case sensitive matching", VfsMatchTestHosts.CaseSensitiveHost,
            got => Assert.Equal(["/dev/A.ts"], got),
            Extensions: s_tsExts, Includes: ["**/A.ts"]),
        new("wildcard missing files excluded", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Empty(got),
            Extensions: s_tsExts, Includes: ["*/z.ts"]),
        new("exclude folders with wildcards", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(!VfsMatchTestHosts.Contains(f, "/z/") && !VfsMatchTestHosts.Contains(f, "/x/"), "should not contain z or x: " + f);
            }
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/b.ts", got);
        }, Extensions: s_tsExts, Excludes: ["z", "x"], Includes: ["**/*"]),
        new("include paths outside project absolute", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/ext/ext.ts", got);
        }, Extensions: s_tsExts, Includes: ["*", "/ext/*"]),
        new("include paths outside project relative", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Contains("/ext/ext.ts", got),
            Extensions: s_tsExts, Excludes: ["**"], Includes: ["*", "../ext/*"]),
        new("include files containing double dots", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Contains("/ext/b/a..b.ts", got),
            Extensions: s_tsExts, Excludes: ["**"], Includes: ["/ext/b/a..b.ts"]),
        new("exclude files containing double dots", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/ext/ext.ts", got);
            Assert.DoesNotContain("/ext/b/a..b.ts", got);
        }, Extensions: s_tsExts, Excludes: ["/ext/b/a..b.ts"], Includes: ["/ext/**/*"]),
        new("common package folders implicitly excluded", VfsMatchTestHosts.CommonFoldersHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/x/a.ts", got);
            Assert.DoesNotContain("/dev/node_modules/a.ts", got);
            Assert.DoesNotContain("/dev/bower_components/a.ts", got);
            Assert.DoesNotContain("/dev/jspm_packages/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/a.ts"]),
        new("common package folders explicit recursive include", VfsMatchTestHosts.CommonFoldersHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/node_modules/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/a.ts", "**/node_modules/a.ts"]),
        new("common package folders wildcard include", VfsMatchTestHosts.CommonFoldersHost, got =>
        {
            Assert.Contains("/dev/x/a.ts", got);
            Assert.DoesNotContain("/dev/node_modules/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["*/a.ts"]),
        new("common package folders explicit wildcard include", VfsMatchTestHosts.CommonFoldersHost, got =>
        {
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/node_modules/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["*/a.ts", "node_modules/a.ts"]),
        new("dotted folders not implicitly included", VfsMatchTestHosts.DottedFoldersHost, got =>
        {
            Assert.Contains("/dev/x/d.ts", got);
            Assert.Contains("/dev/x/y/d.ts", got);
            Assert.DoesNotContain("/dev/x/.y/a.ts", got);
            Assert.DoesNotContain("/dev/x/y/.e.ts", got);
            Assert.DoesNotContain("/dev/w/.u/e.ts", got);
        }, Extensions: s_tsExts, Includes: ["x/**/*", "w/*/*"]),
        new("dotted folders explicitly included", VfsMatchTestHosts.DottedFoldersHost, got =>
        {
            Assert.Contains("/dev/x/.y/a.ts", got);
            Assert.Contains("/dev/.z/.b.ts", got);
        }, Extensions: s_tsExts, Includes: ["x/.y/a.ts", "/dev/.z/.b.ts"]),
        new("dotted folders recursive wildcard matches directories", VfsMatchTestHosts.DottedFoldersHost, got =>
        {
            Assert.Contains("/dev/x/.y/a.ts", got);
            Assert.Contains("/dev/.z/c.ts", got);
            Assert.Contains("/dev/w/.u/e.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/.*/*"]),
        new("trailing recursive include returns empty", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Empty(got),
            Extensions: s_tsExts, Includes: ["**"]),
        new("trailing recursive exclude removes everything", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Empty(got),
            Extensions: s_tsExts, Excludes: ["**"], Includes: ["**/*"]),
        new("multiple recursive directory patterns in includes", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/x/y/a.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/x/**/*"]),
        new("multiple recursive directory patterns in excludes", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/z/a.ts", got);
            Assert.DoesNotContain("/dev/x/a.ts", got);
            Assert.DoesNotContain("/dev/x/y/a.ts", got);
        }, Extensions: s_tsExts, Excludes: ["**/x/**"], Includes: ["**/a.ts"]),
        new("implicit globbification expands directory", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/z/a.ts", got);
            Assert.Contains("/dev/z/aba.ts", got);
            Assert.Contains("/dev/z/b.ts", got);
        }, Extensions: s_tsExts, Includes: ["z"]),
        new("exclude patterns starting with starstar", VfsMatchTestHosts.CaseSensitiveHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(!VfsMatchTestHosts.Contains(f, "/x/"), "should not contain /x/: " + f);
            }
        }, Extensions: s_tsExts, Excludes: ["**/x"]),
        new("include patterns starting with starstar", VfsMatchTestHosts.CaseSensitiveHost, got =>
        {
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/q/a/c/b/d.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/x", "**/a/**/b"]),
        new("depth limit one", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            foreach (string f in got)
            {
                string suffix = f["/dev/".Length..];
                Assert.True(!VfsMatchTestHosts.Contains(suffix, "/"), "depth 1 should not include nested files: " + f);
            }
        }, Extensions: s_tsExts, Depth: 1),
        new("depth limit two", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/z/a.ts", got);
            Assert.DoesNotContain("/dev/x/y/a.ts", got);
        }, Extensions: s_tsExts, Depth: 2),
        new("mixed extensions only ts", VfsMatchTestHosts.MixedExtensionHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(VfsMatchTestHosts.HasSuffix(f, ".ts"), "should only have .ts files: " + f);
            }
        }, Extensions: [".ts"]),
        new("mixed extensions ts and tsx", VfsMatchTestHosts.MixedExtensionHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(VfsMatchTestHosts.HasSuffix(f, ".ts") || VfsMatchTestHosts.HasSuffix(f, ".tsx"), "should only have .ts or .tsx files: " + f);
            }
        }, Extensions: [".ts", ".tsx"]),
        new("mixed extensions js and jsx", VfsMatchTestHosts.MixedExtensionHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(VfsMatchTestHosts.HasSuffix(f, ".js") || VfsMatchTestHosts.HasSuffix(f, ".jsx"), "should only have .js or .jsx files: " + f);
            }
        }, Extensions: [".js", ".jsx"]),
        new("min js files excluded by wildcard", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/js/a.js", got);
            Assert.Contains("/dev/js/b.js", got);
            Assert.DoesNotContain("/dev/js/d.min.js", got);
            Assert.DoesNotContain("/dev/js/ab.min.js", got);
        }, Extensions: [".js"], Includes: ["js/*"]),
        new("min js exclusion is case-sensitive on case-sensitive FS", VfsMatchTestHosts.CaseSensitiveHost, got =>
        {
            Assert.Contains("/dev/js/a.js", got);
            Assert.Contains("/dev/js/b.js", got);
            // Legacy behavior: only lowercase ".min.js" is excluded by default when matching is case-sensitive.
            Assert.Contains("/dev/js/d.MIN.js", got);
        }, Extensions: [".js"], Includes: ["js/*"]),
        new("min js files explicitly included", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/js/d.min.js", got);
            Assert.Contains("/dev/js/ab.min.js", got);
        }, Extensions: [".js"], Includes: ["js/*.min.js"]),
        new("min js files included when pattern mentions .min.", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Equal(2, got.Count);
            Assert.Contains("/dev/js/d.min.js", got);
            Assert.Contains("/dev/js/ab.min.js", got);
        }, Extensions: [".js"], Includes: ["js/*.min.*"]),
        new("exclude literal node_modules folder", VfsMatchTestHosts.CommonFoldersHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.DoesNotContain("/dev/node_modules/a.ts", got);
        }, Extensions: s_tsExts, Excludes: ["node_modules"], Includes: ["**/*"]),
        new("same named declarations include ts", VfsMatchTestHosts.SameNamedDeclarationsHost,
            got => Assert.True(got.Count > 0),
            Extensions: s_tsExts, Includes: ["*.ts"]),
        new("same named declarations include tsx", VfsMatchTestHosts.SameNamedDeclarationsHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(VfsMatchTestHosts.HasSuffix(f, ".tsx"), "should only have .tsx files: " + f);
            }
        }, Extensions: s_tsExts, Includes: ["*.tsx"]),
        new("empty includes returns all matching files", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.True(got.Count > 0);
            Assert.Contains("/dev/a.ts", got);
        }, Extensions: s_tsExts),
        new("nil extensions returns all files", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/a.js", got);
        }),
        new("empty extensions slice returns all files", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.True(got.Count > 0, "expected files to be returned"),
            Extensions: []),
    ];

    public static TheoryData<string> Cases => VfsMatchTestHosts.Names(s_cases);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name) => VfsMatchTestHosts.Run(s_cases, name);
}

public class TestIsImplicitGlob
{
    [Theory]
    [InlineData("simple", "foo", true)]
    [InlineData("folder", "src", true)]
    [InlineData("with extension", "foo.ts", false)]
    [InlineData("trailing dot", "foo.", false)]
    [InlineData("star", "*", false)]
    [InlineData("question", "?", false)]
    [InlineData("star suffix", "foo*", false)]
    [InlineData("question suffix", "foo?", false)]
    [InlineData("dot name", "foo.bar", false)]
    [InlineData("empty", "", true)]
    public void Run(string name, string input, bool expected)
    {
        _ = name;
        Assert.Equal(expected, IsImplicitGlob(input));
    }
}

// Edge case tests for various pattern scenarios
public class TestReadDirectoryEdgeCases
{
    private static readonly ReadDirTestCase[] s_cases =
    [
        new("rooted include path", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Contains("/dev/a.ts", got),
            Extensions: [".ts"], Includes: ["/dev/a.ts"]),
        new("include with extension in path", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Contains("/dev/a.ts", got),
            Extensions: [".ts"], Includes: ["a.ts"]),
        new("special regex characters in path",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive,
                "/dev/file+test.ts", "/dev/file[0].ts", "/dev/file(1).ts", "/dev/file$money.ts", "/dev/file^start.ts", "/dev/file|pipe.ts", "/dev/file#hash.ts"),
            got => Assert.Contains("/dev/file+test.ts", got),
            Extensions: [".ts"], Includes: ["file+test.ts"]),
        new("include pattern starting with question mark", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/b.ts", got);
        }, Extensions: [".ts"], Includes: ["?.ts"]),
        new("include pattern starting with star", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Contains("/dev/b.ts", got),
            Extensions: [".ts"], Includes: ["*b.ts"]),
        new("case insensitive file matching",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseSensitive, "/dev/File.ts", "/dev/FILE.ts"),
            got => Assert.True(got.Count == 2),
            Extensions: [".ts"], Includes: ["*.ts"]),
        new("nested subdirectory base path", VfsMatchTestHosts.CaseSensitiveHost,
            got => Assert.Contains("/dev/q/a/c/b/d.ts", got),
            Extensions: [".ts"], Includes: ["q/a/c/b/d.ts"]),
        new("current directory differs from path", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.True(got.Count > 0),
            Extensions: [".ts"], Includes: ["z/*.ts"]),
    ];

    public static TheoryData<string> Cases => VfsMatchTestHosts.Names(s_cases);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name) => VfsMatchTestHosts.Run(s_cases, name);
}

public class TestReadDirectoryEmptyIncludes
{
    [Fact]
    public void EmptyIncludesSliceBehavior()
    {
        VfsMatchTestHosts.RunReadDirectoryCase(new ReadDirTestCase(
            "empty includes slice behavior",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseSensitive, "/root/a.ts"),
            got =>
            {
                if (got.Count == 0)
                {
                    return;
                }
                Assert.Contains("/root/a.ts", got);
            },
            Extensions: [".ts"], Includes: [], CurrentDir: "/", Path: "/root"));
    }
}

// TestReadDirectorySymlinkCycle tests that cyclic symlinks don't cause infinite loops.
// The cycle is detected by the vfs package using Realpath for cycle detection.
// This means directories with cyclic symlinks will be skipped during traversal.
public class TestReadDirectorySymlinkCycle
{
    [Fact]
    public void DetectsAndSkipsSymlinkCycles()
    {
        VfsMatchTestHosts.RunReadDirectoryCase(new ReadDirTestCase(
            "detects and skips symlink cycles",
            () => VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/root/file.ts"] = "",
                ["/root/a/file.ts"] = "",
                ["/root/a/b"] = MapFS.Symlink("/root/a"),
            }, CaseSensitivity.CaseSensitive),
            got => Assert.Equal(["/root/file.ts", "/root/a/file.ts"], got),
            Extensions: [".ts"], Includes: ["**/*"], CurrentDir: "/", Path: "/root"));
    }
}

// TestReadDirectoryMatchesTypeScriptBaselines contains tests that verify the Go implementation
// matches the promoted TypeScript baseline outputs
public class TestReadDirectoryMatchesTypeScriptBaselines
{
    private static readonly string[] s_tsExts = [".ts", ".tsx", ".d.ts"];

    private static readonly ReadDirTestCase[] s_cases =
    [
        new("sorted in include order then alphabetical",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive,
                "/dev/z/a.ts", "/dev/z/aba.ts", "/dev/z/abz.ts", "/dev/z/b.ts", "/dev/z/bba.ts", "/dev/z/bbz.ts",
                "/dev/x/a.ts", "/dev/x/aa.ts", "/dev/x/b.ts"),
            got =>
            {
                string[] expected =
                [
                    "/dev/z/a.ts", "/dev/z/aba.ts", "/dev/z/abz.ts", "/dev/z/b.ts", "/dev/z/bba.ts", "/dev/z/bbz.ts",
                    "/dev/x/a.ts", "/dev/x/aa.ts", "/dev/x/b.ts",
                ];
                Assert.Equal(expected, got);
            }, Extensions: s_tsExts, Includes: ["z/*.ts", "x/*.ts"]),
        new("recursive wildcards match dotted directories",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive,
                "/dev/x/d.ts", "/dev/x/y/d.ts", "/dev/x/y/.e.ts", "/dev/x/.y/a.ts", "/dev/.z/.b.ts", "/dev/.z/c.ts", "/dev/w/.u/e.ts", "/dev/g.min.js/.g/g.ts"),
            got =>
            {
                string[] expected = ["/dev/.z/c.ts", "/dev/g.min.js/.g/g.ts", "/dev/w/.u/e.ts", "/dev/x/.y/a.ts"];
                Assert.Equal(expected.Length, got.Count);
                foreach (string want in expected)
                {
                    Assert.Contains(want, got);
                }
            }, Extensions: s_tsExts, Includes: ["**/.*/*"]),
        new("common package folders implicitly excluded with wildcard",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive,
                "/dev/a.ts", "/dev/a.d.ts", "/dev/a.js", "/dev/b.ts", "/dev/x/a.ts", "/dev/node_modules/a.ts", "/dev/bower_components/a.ts", "/dev/jspm_packages/a.ts"),
            got => Assert.Equal(["/dev/a.ts", "/dev/x/a.ts"], got),
            Extensions: s_tsExts, Includes: ["**/a.ts"]),
        new("js wildcard excludes min js files",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive, "/dev/js/a.js", "/dev/js/b.js", "/dev/js/d.min.js", "/dev/js/ab.min.js"),
            got => Assert.Equal(["/dev/js/a.js", "/dev/js/b.js"], got),
            Extensions: [".js"], Includes: ["js/*"]),
        new("explicit min js pattern includes min files",
            () => VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive, "/dev/js/a.js", "/dev/js/b.js", "/dev/js/d.min.js", "/dev/js/ab.min.js"),
            got =>
            {
                string[] expected = ["/dev/js/ab.min.js", "/dev/js/d.min.js"];
                Assert.Equal(expected.Length, got.Count);
                foreach (string want in expected)
                {
                    Assert.Contains(want, got);
                }
            }, Extensions: [".js"], Includes: ["js/*.min.js"]),
        new("literal excludes baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/a.ts"], got),
            Extensions: s_tsExts, Excludes: ["b.ts"], Includes: ["a.ts", "b.ts"]),
        new("wildcard excludes baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/z/a.ts", "/dev/z/aba.ts"], got),
            Extensions: s_tsExts, Excludes: ["*.ts", "z/??z.ts", "*/b.ts"], Includes: ["a.ts", "b.ts", "z/a.ts", "z/abz.ts", "z/aba.ts", "x/b.ts"]),
        new("recursive excludes baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/a.ts", "/dev/x/a.ts", "/dev/x/y/a.ts"], got),
            Extensions: s_tsExts, Excludes: ["**/b.ts"], Includes: ["a.ts", "b.ts", "x/a.ts", "x/b.ts", "x/y/a.ts", "x/y/b.ts"]),
        new("question mark baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/x/a.ts", "/dev/x/b.ts"], got),
            Extensions: s_tsExts, Includes: ["x/?.ts"]),
        new("recursive directory pattern baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/a.ts", "/dev/x/a.ts", "/dev/x/y/a.ts", "/dev/z/a.ts"], got),
            Extensions: s_tsExts, Includes: ["**/a.ts"]),
        new("case sensitive baseline", VfsMatchTestHosts.CaseSensitiveHost,
            got => Assert.Equal(["/dev/A.ts"], got),
            Extensions: s_tsExts, Includes: ["**/A.ts"]),
        new("exclude folders baseline", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            foreach (string f in got)
            {
                Assert.True(!VfsMatchTestHosts.Contains(f, "/z/") && !VfsMatchTestHosts.Contains(f, "/x/"), "should not contain z or x: " + f);
            }
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/dev/b.ts", got);
        }, Extensions: s_tsExts, Excludes: ["z", "x"], Includes: ["**/*"]),
        new("implicit glob expansion baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Equal(["/dev/z/a.ts", "/dev/z/aba.ts", "/dev/z/abz.ts", "/dev/z/b.ts", "/dev/z/bba.ts", "/dev/z/bbz.ts"], got),
            Extensions: s_tsExts, Includes: ["z"]),
        new("trailing recursive directory baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Empty(got),
            Extensions: s_tsExts, Includes: ["**"]),
        new("exclude trailing recursive directory baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Empty(got),
            Extensions: s_tsExts, Excludes: ["**"], Includes: ["**/*"]),
        new("multiple recursive directory patterns baseline", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/x/aa.ts", got);
            Assert.Contains("/dev/x/b.ts", got);
            Assert.Contains("/dev/x/y/a.ts", got);
            Assert.Contains("/dev/x/y/b.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/x/**/*"]),
        new("include dirs with starstar prefix baseline", VfsMatchTestHosts.CaseSensitiveHost, got =>
        {
            Assert.Contains("/dev/x/a.ts", got);
            Assert.Contains("/dev/x/b.ts", got);
            Assert.Contains("/dev/q/a/c/b/d.ts", got);
        }, Extensions: s_tsExts, Includes: ["**/x", "**/a/**/b"]),
        new("dotted folders not implicitly included baseline", VfsMatchTestHosts.DottedFoldersHost, got =>
        {
            Assert.Contains("/dev/x/d.ts", got);
            Assert.Contains("/dev/x/y/d.ts", got);
            Assert.DoesNotContain("/dev/x/.y/a.ts", got);
            Assert.DoesNotContain("/dev/x/y/.e.ts", got);
            Assert.DoesNotContain("/dev/w/.u/e.ts", got);
        }, Extensions: s_tsExts, Includes: ["x/**/*", "w/*/*"]),
        new("include paths outside project baseline", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/dev/a.ts", got);
            Assert.Contains("/ext/ext.ts", got);
        }, Extensions: s_tsExts, Includes: ["*", "/ext/*"]),
        new("include files with double dots baseline", VfsMatchTestHosts.CaseInsensitiveHost,
            got => Assert.Contains("/ext/b/a..b.ts", got),
            Extensions: s_tsExts, Excludes: ["**"], Includes: ["/ext/b/a..b.ts"]),
        new("exclude files with double dots baseline", VfsMatchTestHosts.CaseInsensitiveHost, got =>
        {
            Assert.Contains("/ext/ext.ts", got);
            Assert.DoesNotContain("/ext/b/a..b.ts", got);
        }, Extensions: s_tsExts, Excludes: ["/ext/b/a..b.ts"], Includes: ["/ext/**/*"]),
    ];

    public static TheoryData<string> Cases => VfsMatchTestHosts.Names(s_cases);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name) => VfsMatchTestHosts.Run(s_cases, name);
}

public class TestDynamicRoots
{
    [Fact]
    public void TestReadDirectoryWithExtendedDynamicRoot()
    {
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg";
        IFS host = VfsMatchTestHosts.Map(CaseSensitivity.CaseSensitive,
            packageDirectory + "/value.d.ts",
            packageDirectory + "/node_modules/dep/index.d.ts");
        RootedFilePath[] got = ReadDirectory<string>(
            host,
            TsPathUtil.RootedDirectoryPathFromNormalized(packageDirectory),
            [".d.ts"],
            null,
            ["**/*"],
            UnlimitedDepth);
        Assert.Equal([(RootedFilePath)(packageDirectory + "/value.d.ts")], got);
    }

    [Fact]
    public void TestReadDirectoryDynamicRootUsesCaseSensitivePatterns()
    {
        const string root = "^/~ts-uri~/custom/ts-nul-authority";
        IFS host = CaseInsensitiveMatchFS(VfsMatchTestHosts.Map(CaseSensitivity.CaseSensitive,
            root + "/Foo/a.ts",
            root + "/foo/b.ts"));
        RootedFilePath[] got = ReadDirectory<string>(
            host,
            TsPathUtil.RootedDirectoryPathFromNormalized(root + "/"),
            [".ts"],
            null,
            ["Foo/**/*.ts"],
            UnlimitedDepth);
        Assert.Equal([(RootedFilePath)(root + "/Foo/a.ts")], got);
    }

    [Fact]
    public void TestDynamicAbsoluteGlobUsesCaseSensitivePattern()
    {
        const string root = "^/~ts-uri~/custom/ts-nul-authority";
        SpecMatcher? matcher = NewSpecMatcher<string>(
            [root + "/Foo/**/*.ts"],
            (RootedDirectoryPath)"/dev",
            Usage.UsageFiles,
            CaseSensitivity.CaseInsensitive);
        Assert.NotNull(matcher);
        Assert.True(matcher.MatchString(root + "/Foo/a.ts"));
        Assert.False(matcher.MatchString(root + "/foo/a.ts"));
    }

    // Go: type caseInsensitiveMatchFS struct{ vfs.FS } overriding CaseSensitivity.
    private static IFS CaseInsensitiveMatchFS(IFS fs) =>
        WrapVfsUtil.Wrap(fs, new Replacements { CaseSensitivity = static () => CaseSensitivity.CaseInsensitive });
}

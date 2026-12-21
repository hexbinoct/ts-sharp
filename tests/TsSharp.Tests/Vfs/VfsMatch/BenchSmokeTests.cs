// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/bench_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.CachedVfs;
using TsSharp.Vfs.VfsMatch;
using TsSharp.Vfs.VfsTest;
using Xunit;
using static TsSharp.Vfs.VfsMatch.VfsMatchUtil;

namespace TsSharp.Tests.Vfs.VfsMatchTests;

// The Go benchmarks run as smoke tests here: each benchmark body runs a few iterations (b.Loop) and the cached
// iterations must agree with the first. Real timing belongs in bench/ (BenchmarkDotNet).
public class BenchSmokeTests
{
    private static readonly string[] s_tsExts = [".ts", ".tsx", ".d.ts"];

    private sealed record BenchCase(string Name, Func<IFS> Host, string Path, string[] Extensions, string[]? Excludes = null, string[]? Includes = null);

    private static readonly BenchCase[] s_benchCases =
    [
        new("LiteralIncludes", VfsMatchTestHosts.CaseInsensitiveHost, "/dev", s_tsExts, Includes: ["a.ts", "b.ts"]),
        new("WildcardIncludes", VfsMatchTestHosts.CaseInsensitiveHost, "/dev", s_tsExts, Includes: ["z/*.ts", "x/*.ts"]),
        new("RecursiveWildcard", VfsMatchTestHosts.CaseInsensitiveHost, "/dev", s_tsExts, Includes: ["**/a.ts"]),
        new("RecursiveWithExcludes", VfsMatchTestHosts.CaseInsensitiveHost, "/dev", s_tsExts, Excludes: ["**/b.ts"], Includes: ["**/*.ts"]),
        new("ComplexPattern", VfsMatchTestHosts.CaseInsensitiveHost, "/dev", s_tsExts,
            Excludes: ["*.ts", "z/??z.ts", "*/b.ts"], Includes: ["a.ts", "b.ts", "z/a.ts", "z/abz.ts", "z/aba.ts", "x/b.ts"]),
        new("DottedFolders", VfsMatchTestHosts.DottedFoldersHost, "/dev", s_tsExts, Includes: ["**/.*/*"]),
        new("CommonPackageFolders", VfsMatchTestHosts.CommonFoldersHost, "/dev", s_tsExts, Includes: ["**/a.ts"]),
        new("NoIncludes", VfsMatchTestHosts.CaseInsensitiveHost, "/dev", s_tsExts),
        new("MultipleRecursive", VfsMatchTestHosts.CaseInsensitiveHost, "/dev", s_tsExts, Includes: ["**/x/**/*"]),
        new("LargeFileSystem", LargeFileSystemHost, "/project", s_tsExts, Excludes: ["**/node_modules/**", "**/*.test.ts"], Includes: ["src/**/*.ts"]),
        new("LargeAllFiles", LargeFileSystemHost, "/project", [".ts", ".tsx", ".js"], Excludes: ["**/node_modules/**"], Includes: ["**/*"]),
    ];

    public static TheoryData<string> BenchCases()
    {
        TheoryData<string> data = [];
        foreach (BenchCase bc in s_benchCases)
        {
            data.Add(bc.Name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(BenchCases))]
    public void BenchmarkReadDirectory(string name)
    {
        BenchCase bc = Array.Find(s_benchCases, c => c.Name == name)!;
        CachedFS host = CachedFS.From(bc.Host());
        RootedFilePath[]? first = null;
        for (int i = 0; i < 3; i++)
        {
            RootedFilePath[] got = MatchFileNames<string>(TsPathUtil.ToRootedDirectoryPath(bc.Path, (RootedDirectoryPath)"/"), bc.Extensions, bc.Excludes, bc.Includes, UnlimitedDepth, host);
            first ??= got;
            Assert.Equal(first, got);
        }
    }

    // largeFileSystemHost creates a more realistic file system with many files
    private static IFS LargeFileSystemHost()
    {
        Dictionary<string, string> files = [];

        // Create a realistic project structure
        string[] dirs =
        [
            "/project/src",
            "/project/src/components",
            "/project/src/utils",
            "/project/src/services",
            "/project/src/models",
            "/project/src/hooks",
            "/project/test",
            "/project/node_modules/react",
            "/project/node_modules/typescript",
            "/project/node_modules/@types/node",
        ];

        // Add files to each directory
        foreach (string dir in dirs)
        {
            for (int j = 0; j < 20; j++)
            {
                files[dir + "/file" + (char)('a' + j) + ".ts"] = "";
                files[dir + "/file" + (char)('a' + j) + ".test.ts"] = "";
            }
        }

        // Add some dotted directories
        files["/project/src/.hidden/secret.ts"] = "";
        files["/project/.config/settings.ts"] = "";

        return VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
    }

    // BenchmarkPatternCompilation benchmarks the pattern compilation step
    [Theory]
    [InlineData("Literal", "src/file.ts")]
    [InlineData("SingleWildcard", "src/*.ts")]
    [InlineData("QuestionMark", "src/?.ts")]
    [InlineData("DoubleAsterisk", "**/file.ts")]
    [InlineData("Complex", "src/**/components/*.tsx")]
    [InlineData("DottedPattern", "**/.*/*")]
    public void BenchmarkPatternCompilation(string name, string spec)
    {
        _ = name;
        for (int i = 0; i < 3; i++)
        {
            _ = CompileGlobPattern(spec, (RootedDirectoryPath)"/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        }
    }

    // BenchmarkPatternMatching benchmarks pattern matching against paths
    [Theory]
    [InlineData("LiteralMatch", "src/file.ts", new[] { "/project/src/file.ts", "/project/src/other.ts", "/project/lib/file.ts" })]
    [InlineData("WildcardMatch", "src/*.ts", new[] { "/project/src/file.ts", "/project/src/component.ts", "/project/src/deep/file.ts", "/project/lib/file.ts" })]
    [InlineData("RecursiveMatch", "**/file.ts", new[] { "/project/file.ts", "/project/src/file.ts", "/project/src/deep/nested/file.ts", "/project/src/other.ts" })]
    [InlineData("ComplexMatch", "src/**/components/*.tsx", new[] { "/project/src/components/Button.tsx", "/project/src/features/auth/components/Login.tsx", "/project/src/components/Button.ts", "/project/lib/components/Button.tsx" })]
    public void BenchmarkPatternMatching(string name, string spec, string[] paths)
    {
        _ = name;
        (GlobPattern pattern, bool ok) = CompileGlobPattern(spec, (RootedDirectoryPath)"/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        if (!ok)
        {
            return;
        }
        for (int i = 0; i < 3; i++)
        {
            foreach (string path in paths)
            {
                _ = pattern.Matches(path);
            }
        }
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/outputpaths/outputpaths_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Core;
using TsSharp.OutputPathing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.OutputPaths;

public class OutputPathsTests
{
    private sealed class TestOutputPathsHost : OutputPathsHost
    {
        public RootedDirectoryPath commonSourceDirectory;
        public string[]? contentMapperExtensions;
        public ExtensionRewrite[]? contentMapperExtensionRewrites;

        public RootedDirectoryPath CommonSourceDirectory() => commonSourceDirectory;

        public string ContentMapperExtensionForFileName(RootedFilePath fileName) =>
            fileName.LongestExtension(contentMapperExtensions, CaseSensitivity());

        public ExtensionRewrite[]? ContentMapperExtensionRewrites() => contentMapperExtensionRewrites;

        public CaseSensitivity CaseSensitivity() => TsSharp.TsPath.CaseSensitivity.CaseInsensitive;
    }

    [Fact]
    public void ContentMapperOutputExtensionCaseInsensitivePaths()
    {
        var host = new TestOutputPathsHost
        {
            commonSourceDirectory = (RootedDirectoryPath)"/src",
            contentMapperExtensions = [".y.z"],
            contentMapperExtensionRewrites = [new ExtensionRewrite { Source = ".y.z", Target = ".mjs" }],
        };
        var options = new CompilerOptions { OutDir = (RootedDirectoryPath)"/dist" };
        var fileName = (RootedFilePath)"/src/Widget.Y.Z";
        Assert.Equal((RootedFilePath)"/dist/Widget.mjs", OutputPathsUtil.GetExternalOutputFileName(fileName, options, host));
        Assert.Equal((RootedFilePath)"/dist/Widget.d.mts", OutputPathsUtil.GetOutputDeclarationFileNameWorker(fileName, options, host));
    }

    [Fact]
    public void GetSourceFileNameInNewDirSourceMatchesCommonDirectory()
    {
        RootedFilePath actual = OutputPathsUtil.GetSourceFileNameInNewDir(
            (RootedFilePath)"/project/src",
            (RootedDirectoryPath)"/project/out",
            (RootedDirectoryPath)"/project/src",
            CaseSensitivity.CaseSensitive);
        Assert.Equal((RootedFilePath)"/project/src", actual);
    }

    [Fact]
    public void GetSourceFileNameInNewDirCanonicalizationShrinksCommonDirectory()
    {
        // Each Kelvin sign '\u212A' case-folds to the single-byte 'k', so the raw
        // (non-canonicalized) commonSourceDirectory is longer, in bytes, than the source
        // file path it's a case-insensitive prefix of, even though the file path itself
        // is longer overall once its own (already-lowercase) suffix is included.
        // Slicing sourceFilePath by len(commonSourceDirectory) bytes would still panic
        // here ([14:11]); this must clamp per-rune instead, like the reference
        // implementation's substring does.
        RootedFilePath actual = OutputPathsUtil.GetSourceFileNameInNewDir(
            (RootedFilePath)"/kkkk/a.ts",
            (RootedDirectoryPath)"/out",
            (RootedDirectoryPath)"/\u212A\u212A\u212A\u212A",
            CaseSensitivity.CaseInsensitive);
        Assert.Equal((RootedFilePath)"/out/a.ts", actual);
    }

    [Theory]
    [InlineData("same root", "c:/src", "c:/out", "c:/src/project/tsconfig.json", "c:/out/project/tsconfig.tsbuildinfo")]
    [InlineData("empty stem", "c:/src", "c:/out", "c:/src/project/.json", "c:/out/project/.tsbuildinfo")]
    [InlineData("dot stem", "c:/src", "c:/out", "c:/src/project/..json", "c:/out/project/..tsbuildinfo")]
    [InlineData("empty filename stem without rootDir", "", "c:/out", "c:/src/project/.json", "c:/out/.tsbuildinfo")]
    [InlineData("parent-dot filename stem without rootDir", "", "c:/out", "c:/src/project/...json", "c:/out/...tsbuildinfo")]
    [InlineData("empty filename stem without outDir", "", "", "c:/src/project/.json", "c:/src/project/.tsbuildinfo")]
    [InlineData("dot filename stem without outDir", "", "", "c:/src/project/..json", "c:/src/project/..tsbuildinfo")]
    [InlineData("different drive", "c:/src", "c:/out", "d:/project/tsconfig.json", "d:/project/tsconfig.tsbuildinfo")]
    [InlineData("different UNC authority", "//server-a/src", "//server-a/out", "//server-b/project/tsconfig.json", "//server-b/project/tsconfig.tsbuildinfo")]
    [InlineData("different URL authority", "file://server-a/src", "file://server-a/out", "file://server-b/project/tsconfig.json", "file://server-b/project/tsconfig.tsbuildinfo")]
    public void GetBuildInfoFileNameAcrossRoots(string name, string rootDir, string outDir, string configFilePath, string expected)
    {
        _ = name;
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            RootDir = (RootedDirectoryPath)rootDir,
            OutDir = (RootedDirectoryPath)outDir,
            ConfigFilePath = (RootedFilePath)configFilePath,
        };
        RootedFilePath actual = OutputPathsUtil.GetBuildInfoFileName(options, CaseSensitivity.CaseInsensitive);
        Assert.Equal((RootedFilePath)expected, actual);
    }

    [Fact]
    public void GetOutputFileNameAcrossRoots()
    {
        var input = (RootedFilePath)"d:/shared.ts";
        var options = new CompilerOptions { OutDir = (RootedDirectoryPath)"c:/dist" };
        var host = new TestOutputPathsHost { commonSourceDirectory = (RootedDirectoryPath)"c:/src" };
        Assert.Equal((RootedFilePath)"d:/shared.js", OutputPathsUtil.GetOutputJSFileNameWorker(input, options, host));
        Assert.Equal((RootedFilePath)"d:/shared.d.ts", OutputPathsUtil.GetOutputDeclarationFileNameWorker(input, options, host));
    }

    [Theory]
    [InlineData("/project/src/.ts", "/project/out/.js", "/project/out/.d.ts")]
    [InlineData("/project/src/..ts", "/project/out/..js", "/project/out/..d.ts")]
    [InlineData("/project/src/...ts", "/project/out/...js", "/project/out/...d.ts")]
    [InlineData("/project/src/.mts", "/project/out/.mjs", "/project/out/.d.mts")]
    [InlineData("/project/src/.d.ts", "/project/out/.js", "/project/out/.d.ts")]
    [InlineData("/project/src/.css", "/project/out/.css", "/project/out/.d.css.ts")]
    public void OutputFileNamesPreserveEmptyAndDotStems(string input, string js, string declaration)
    {
        var host = new TestOutputPathsHost
        {
            commonSourceDirectory = (RootedDirectoryPath)"/project/src",
            contentMapperExtensions = [".css"],
        };
        var options = new CompilerOptions { OutDir = (RootedDirectoryPath)"/project/out" };
        Assert.Equal((RootedFilePath)js, OutputPathsUtil.GetOutputJSFileNameWorker((RootedFilePath)input, options, host));
        Assert.Equal((RootedFilePath)declaration, OutputPathsUtil.GetOutputDeclarationFileNameWorker((RootedFilePath)input, options, host));
    }
}

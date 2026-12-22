// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/parsedcommandline_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.TsOptions;

public class ParsedCommandLineTests
{
    private static readonly Dictionary<string, string> s_noFiles = new();

    private static readonly Dictionary<string, string> s_files = new()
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
    };

    private static readonly RootedDirectoryPath s_dev = (RootedDirectoryPath)"/dev";

    private static void AssertMatches(ParsedCommandLine parsedCommandLine, Dictionary<string, string> files, string[] matches)
    {
        foreach (string fileName in files.Keys)
        {
            bool actual = parsedCommandLine.PossiblyMatchesFileName(TsPathUtil.ToRootedFilePath(fileName, parsedCommandLine.BaseDirectory()));
            bool expected = System.Array.IndexOf(matches, fileName) >= 0;
            Assert.True(actual == expected, $"fileName: {fileName}");
        }
        foreach (string fileName in matches)
        {
            if (!files.ContainsKey(fileName))
            {
                bool actual = parsedCommandLine.PossiblyMatchesFileName(TsPathUtil.ToRootedFilePath(fileName, parsedCommandLine.BaseDirectory()));
                Assert.True(actual, $"fileName: {fileName}");
            }
        }
    }

    [Fact]
    public void TestPossiblyMatchesFileName_WithLiteralFileList_WithoutExclude()
    {
        ParsedCommandLine parsedCommandLine = TsOptionsTestUtil.GetParsedCommandLine(
            """
            {
            	"files": [
            		"a.ts",
            		"b.ts"
            	]
            }
            """,
            s_files,
            s_dev,
            CaseSensitivity.CaseSensitive);

        AssertMatches(parsedCommandLine, s_files, ["/dev/a.ts", "/dev/b.ts"]);
    }

    [Fact]
    public void TestPossiblyMatchesFileName_WithLiteralFileList_AreNotRemovedDueToExcludes()
    {
        ParsedCommandLine parsedCommandLine = TsOptionsTestUtil.GetParsedCommandLine(
            """
            {
            	"files": [
            		"a.ts",
            		"b.ts"
            	],
            	"exclude": [
            		"b.ts"
            	]
            }
            """,
            s_files,
            s_dev,
            CaseSensitivity.CaseSensitive);

        AssertMatches(parsedCommandLine, s_files, ["/dev/a.ts", "/dev/b.ts"]);

        ParsedCommandLine emptyParsedCommandLine = parsedCommandLine.ReloadFileNamesOfParsedCommandLine(VfsTestUtil.FromMap(s_noFiles, CaseSensitivity.CaseSensitive));
        AssertMatches(emptyParsedCommandLine, s_noFiles, ["/dev/a.ts", "/dev/b.ts"]);
    }

    [Fact]
    public void TestPossiblyMatchesFileName_WithLiteralFileList_Duplicates()
    {
        ParsedCommandLine parsedCommandLine = TsOptionsTestUtil.GetParsedCommandLine(
            """
            {
            	"files": [
            		"a.ts",
            		"a.ts",
            		"b.ts",
            	]
            }
            """,
            s_files,
            s_dev,
            CaseSensitivity.CaseSensitive);

        Assert.Equal([(RootedFilePath)"/dev/a.ts", (RootedFilePath)"/dev/b.ts"], parsedCommandLine.LiteralFileNames()!);
    }

    [Fact]
    public void TestPossiblyMatchesFileName_WithLiteralIncludeList_WithoutExclude()
    {
        ParsedCommandLine parsedCommandLine = TsOptionsTestUtil.GetParsedCommandLine(
            """
            {
            	"include": [
            		"a.ts",
            		"b.ts"
            	]
            }
            """,
            s_files,
            s_dev,
            CaseSensitivity.CaseSensitive);

        AssertMatches(parsedCommandLine, s_files, ["/dev/a.ts", "/dev/b.ts"]);

        ParsedCommandLine emptyParsedCommandLine = parsedCommandLine.ReloadFileNamesOfParsedCommandLine(VfsTestUtil.FromMap(s_noFiles, CaseSensitivity.CaseSensitive));
        AssertMatches(emptyParsedCommandLine, s_noFiles, ["/dev/a.ts", "/dev/b.ts"]);
    }

    private const string MapperPackageJson = """{ "name": "mapper", "version": "1.0.0", "typescript": { "contentMapper": { "exec": ["mapper"] } } }""";

    [Fact]
    public void TestPossiblyMatchesFileName_WithContentMapperExtensions()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new() { ["/dev/node_modules/mapper/package.json"] = MapperPackageJson }, CaseSensitivity.CaseSensitive);
        const string configFileName = "/dev/tsconfig.json";
        const string jsonText = """
            {
            			"include": ["src"],
            			"contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            		}
            """;
        TsConfigSourceFile tsconfigSourceFile = TsOptionsUtil.NewTsconfigSourceFileFromFilePath(TsPathUtil.RootedFilePathFromNormalized(configFileName), TsPathUtil.PathKeyFromCanonical("/dev/tsconfig.json"), jsonText);
        ParsedCommandLine parsedCommandLine = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            tsconfigSourceFile,
            TsOptionsUtil.NewDefaultParseConfigHost(fs),
            s_dev,
            new CompilerOptions { RunExternalCode = Tristate.TSTrue },
            null,
            null,
            null);

        // A created content-mapped file under an included directory must be recognized as a
        // possible root file, or the config's root files are never reloaded for it.
        Assert.True(parsedCommandLine.PossiblyMatchesFileName((RootedFilePath)"/dev/src/new.box"));
        Assert.True(parsedCommandLine.PossiblyMatchesFileName((RootedFilePath)"/dev/src/new.ts"));
        Assert.False(parsedCommandLine.PossiblyMatchesFileName((RootedFilePath)"/dev/src/new.vue"));
        Assert.False(parsedCommandLine.PossiblyMatchesFileName((RootedFilePath)"/dev/other/new.box"));

        IFS insensitiveFS = TsOptionsTestUtil.NewVFS(new() { ["/dev/node_modules/mapper/package.json"] = MapperPackageJson }, CaseSensitivity.CaseInsensitive);
        ParsedCommandLine insensitiveCommandLine = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            tsconfigSourceFile,
            TsOptionsUtil.NewDefaultParseConfigHost(insensitiveFS),
            s_dev,
            new CompilerOptions { RunExternalCode = Tristate.TSTrue },
            null,
            null,
            null);
        Assert.True(insensitiveCommandLine.PossiblyMatchesFileName((RootedFilePath)"/dev/src/new.BOX"));
    }

    [Fact]
    public void TestConfigFileSpecsAreOwnedByTheParsedCommandLine()
    {
        var configFileName = (RootedFilePath)"/dev/tsconfig.json";
        TsConfigSourceFile tsconfigSourceFile = TsOptionsUtil.NewTsconfigSourceFileFromFilePath(
            configFileName,
            CaseSensitivity.CaseSensitive.PathKey((RootedPath)configFileName),
            """{ "files": ["SRC/a.ts"] }""");
        ParsedCommandLine sensitiveCommandLine = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            tsconfigSourceFile,
            TsOptionsUtil.NewDefaultParseConfigHost(TsOptionsTestUtil.NewVFS(null, CaseSensitivity.CaseSensitive)),
            s_dev,
            null,
            null,
            null,
            null);
        _ = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            tsconfigSourceFile,
            TsOptionsUtil.NewDefaultParseConfigHost(TsOptionsTestUtil.NewVFS(null, CaseSensitivity.CaseInsensitive)),
            s_dev,
            null,
            null,
            null,
            null);

        Assert.Equal("SRC/a.ts", sensitiveCommandLine.GetMatchedFileSpec((RootedFilePath)"/dev/SRC/a.ts"));
    }

    [Fact]
    public void TestLiteralFilesAndIncludeMatchesShareCanonicalKeys()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new() { ["/dev/src/a.ts"] = "" }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine commandLine = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            TsOptionsUtil.NewTsconfigSourceFileFromFilePath(
                (RootedFilePath)"/dev/tsconfig.json",
                CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/dev/tsconfig.json"),
                """{ "files": ["src/a.ts"], "include": ["src/*.ts"] }"""),
            TsOptionsUtil.NewDefaultParseConfigHost(fs),
            s_dev,
            null,
            null,
            null,
            null);

        Assert.Equal([(RootedFilePath)"/dev/src/a.ts"], commandLine.FileNames());
    }

    [Fact]
    public void TestWithFileNamesPreservesConfigIdentity()
    {
        const string configFileName = "/dev/tsconfig.json";
        TsConfigSourceFile tsconfigSourceFile = TsOptionsUtil.NewTsconfigSourceFileFromFilePath(TsPathUtil.RootedFilePathFromNormalized(configFileName), TsPathUtil.PathKeyFromCanonical(configFileName), "{}");
        ParsedCommandLine parsedCommandLine = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            tsconfigSourceFile,
            TsOptionsUtil.NewDefaultParseConfigHost(TsOptionsTestUtil.NewVFS(new(), CaseSensitivity.CaseSensitive)),
            s_dev,
            null,
            null,
            null,
            null);

        ParsedCommandLine withTypings = parsedCommandLine.WithFileNames(
        [
            TsPathUtil.ToRootedFilePath("/dev/index.ts", parsedCommandLine.BaseDirectory()),
            TsPathUtil.ToRootedFilePath("/cache/@types/pkg/index.d.ts", parsedCommandLine.BaseDirectory()),
        ]);
        Assert.Equal(configFileName, withTypings.ConfigName().AsString());
        Assert.Equal([(RootedFilePath)"/dev/index.ts", (RootedFilePath)"/cache/@types/pkg/index.d.ts"], withTypings.FileNames());
    }

    [Fact]
    public void TestCommonSourceDirectoryDoesNotMutateErrors()
    {
        // "other/outside.ts" is not under rootDir, so computing the common source
        // directory must not append a "not under rootDir" diagnostic to Errors.
        IFS fs = TsOptionsTestUtil.NewVFS(new()
        {
            ["/dev/src/index.ts"] = "",
            ["/dev/other/outside.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsedCommandLine = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            TsOptionsUtil.NewTsconfigSourceFileFromFilePath(
                (RootedFilePath)"/dev/tsconfig.json",
                CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/dev/tsconfig.json"),
                """
                {
                					"compilerOptions": {
                						"rootDir": "./src"
                					},
                					"files": ["src/index.ts", "other/outside.ts"]
                				}
                """),
            TsOptionsUtil.NewDefaultParseConfigHost(fs),
            s_dev,
            null,
            null,
            null,
            null);

        int initialErrorsLen = parsedCommandLine.Errors.Count;
        RootedDirectoryPath commonDir = parsedCommandLine.CommonSourceDirectory();
        Assert.Equal("/dev/src", commonDir.AsString());
        Assert.Equal(initialErrorsLen, parsedCommandLine.Errors.Count);
    }
}

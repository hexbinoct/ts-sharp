// Ported from TypeScript v7.1.2: tsc/internal/tspath/typed_paths_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text.Json;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.TsPath.TsPathUtil;

namespace TsSharp.Tests.TsPath;

public class TypedPathsTests
{
    private static RootedDirectoryPath D(string s) => (RootedDirectoryPath)s;

    private static RootedFilePath F(string s) => (RootedFilePath)s;

    private static RootedPath P(string s) => (RootedPath)s;

    private static PathKey K(string s) => (PathKey)s;

    // Go: assertPanics. Go panics (explicit or runtime) surface as exceptions here.
    internal static void AssertPanics(Action f) => Assert.ThrowsAny<Exception>(f);

    [Fact]
    public void TestToRootedFilePath()
    {
        Assert.Equal("/project/src/a.ts", ToRootedFilePath("./src/../src/a.ts", D("/project")).AsString());
        Assert.Equal("/project/src", ToRootedFilePath("/project/src/", D("/ignored")).AsString());
        Assert.Equal("/", ToRootedFilePath("/", D("/ignored")).AsString());
        Assert.Equal("file:///project/src/a.ts", ToRootedFilePath("file:///project/src/a.ts", D("/ignored")).AsString());
        Assert.Equal("^/untitled/ts-nul-authority/Untitled-1", ToRootedFilePath("^/untitled/ts-nul-authority/Untitled-1", D("/ignored")).AsString());
        foreach ((string input, string expected) in new Dictionary<string, string>
        {
            ["c:"] = "c:/",
            ["//server"] = "//server/",
            ["file://server"] = "file://server/",
            ["^/~ts-uri~/custom/ts-nul-authority"] = "^/~ts-uri~/custom/ts-nul-authority/",
            ["^/~ts-uri~/custom/authority?query"] = "^/~ts-uri~/custom/authority?query/",
        })
        {
            Assert.Equal(expected, ToRootedPath(input, D("/ignored")).AsString());
            Assert.Equal(expected, ToRootedFilePath(input, D("/ignored")).AsString());
            Assert.Equal(expected, ToRootedDirectoryPath(input, D("/ignored")).AsString());
        }
        RootedPath diskWithSchemeText = ToRootedPath("/a://b?x/../y", D("/ignored"));
        Assert.Equal("/a:/y", diskWithSchemeText.AsString());
        (_, bool ok) = TryRootedPathFromNormalized(diskWithSchemeText.AsString());
        Assert.True(ok);
        foreach (string input in new[]
        {
            "http://server?query#fragment",
            "http://server?x/../y",
            "file:///c:?query/path",
        })
        {
            AssertPanics(() => ToRootedPath(input, D("/ignored")));
            (_, ok) = TryRootedPathFromAbsolute(input);
            Assert.False(ok);
            (_, ok) = TryRootedPathFromNormalized(input);
            Assert.False(ok);
        }
        RootedDirectoryPath urlDirectory = RootedDirectoryPathFromNormalized("http://server/base");
        foreach (Action resolve in new Action[]
        {
            () => ToRootedPath("file.ts?query/..", urlDirectory),
            () => urlDirectory.ResolveFile("file.ts?query"),
            () => urlDirectory.ResolveFile("file.ts?query/.."),
            () => urlDirectory.ResolveRelativeFile((RelativePath)"file.ts?query"),
            () => urlDirectory.ResolveFileFromNormalizedRelative("file.ts?query"),
            () => RootedFilePathFromNormalized("http://server/file.ts").AppendSuffix("?query"),
            () => K("http://server/file.ts").AppendCanonicalSuffix("#fragment"),
            () => K("http://server/base").AppendCanonicalComponent("file.ts?query"),
            () => RootedFilePathFromNormalized("http://server/file.ts").ChangeExtension(".js?query"),
            () => RootedFilePathFromNormalized("http://server/file.ts").ChangeFullExtension(".js#fragment"),
            () => RootedFilePathFromNormalized("http://server/file.ts").ChangeAnyExtension(".js?query", [".ts"], CaseSensitive),
        })
        {
            AssertPanics(resolve);
        }
        Assert.Equal(F("/disk/file?name.ts"), urlDirectory.ResolveFile("/disk/file?name.ts"));
        Assert.Equal(
            D("^/~ts-uri~/custom/authority?query/"),
            urlDirectory.ResolveDirectory("^/~ts-uri~/custom/authority?query/"));
    }

    [Fact]
    public void TestEncodedDynamicPathsPreserveOpaqueIdentity()
    {
        const string root = "^/~ts-uri~/custom/authority";
        RootedPath rootWithSeparator = P(root + "/");
        RootedFilePath upper = RootedFilePathFromNormalized(root + "/Foo.ts");
        RootedFilePath lower = RootedFilePathFromNormalized(root + "/foo.ts");

        Assert.Equal(root.Length, GetRootLength(root));
        Assert.Equal(CaseInsensitive.PathKey(rootWithSeparator), CaseInsensitive.PathKey(P(root)));
        Assert.True(CaseInsensitive.CompareFilePaths(upper, lower) != 0);
        Assert.False(CaseInsensitive.ContainsFilePath(D(root + "/Folder"), F(root + "/folder/file.ts")));
        (RelativePath relative, bool ok) = CaseInsensitive.RelativeFilePathFromDirectory(D(root), upper);
        Assert.True(ok);
        Assert.Equal((RelativePath)"Foo.ts", relative);
        (_, ok) = CaseInsensitive.RelativePathFromPath(
            D("^/~ts-uri~/custom/Authority/src"),
            P("^/~ts-uri~/custom/authority/lib/x.ts"));
        Assert.False(ok);
        Assert.False(
            K("^/~ts-uri~/custom/Authority/src").ContainsPath(
                K("^/~ts-uri~/custom/authority/src/file.ts")));
    }

    [Fact]
    public void TestPathKeyFromCanonicalRejectsURLSuffix()
    {
        const string path = "http://server/?x/../y";
        (_, bool ok) = TryPathKeyFromCanonical(path);
        Assert.False(ok);
    }

    [Fact]
    public void TestDynamicPathKeyCaseInsensitiveKeyPreservesIdentity()
    {
        PathKey upper = CaseInsensitive.PathKey(RootedPathFromNormalized("^/~ts-uri~/custom/ts-nul-authority/Foo.ts"));
        PathKey lower = CaseInsensitive.PathKey(RootedPathFromNormalized("^/~ts-uri~/custom/ts-nul-authority/foo.ts"));

        Assert.Equal(upper, upper.CaseInsensitiveKey());
        Assert.Equal(lower, lower.CaseInsensitiveKey());
        Assert.True(upper.CaseInsensitiveKey() != lower.CaseInsensitiveKey());
    }

    [Fact]
    public void TestExtensionMutationsPreserveNormalizedInvariant()
    {
        foreach (Func<RootedFilePath> mutate in new Func<RootedFilePath>[]
        {
            () => RootedFilePathFromNormalized("/project/.ts").RemoveFileExtension().AppendSuffix(""),
            () => RootedFilePathFromNormalized("/project/.ts").RemoveExtension(".ts").AppendSuffix(""),
            () => RootedFilePathFromNormalized("/project/.ts").ChangeExtension(""),
            () => RootedFilePathFromNormalized("/project/.d.ts").ChangeFullExtension(""),
            () => RootedFilePathFromNormalized("/project/.ts").ChangeAnyExtension("", [".ts"], CaseSensitive),
            () => RootedFilePathFromNormalized("/project/..ts").RemoveFileExtension().AppendSuffix(""),
            () => RootedFilePathFromNormalized("/project/..ts").RemoveExtension(".ts").AppendSuffix(""),
            () => RootedFilePathFromNormalized("/project/..ts").ChangeExtension(""),
            () => RootedFilePathFromNormalized("/project/...ts").ChangeFullExtension(""),
            () => RootedFilePathFromNormalized("/project/..ts").ChangeAnyExtension("", [".ts"], CaseSensitive),
            () => RootedFilePathFromNormalized("http://example.com/file.ts").ChangeAnyExtension("", [".com/file.ts"], CaseSensitive),
        })
        {
            AssertPanics(() => mutate());
        }

        foreach ((RootedFilePath fileName, string component) in new (RootedFilePath, string)[]
        {
            (F("//node_modules/pkg/index.d.ts"), "node_modules"),
            (F("http://node_modules/pkg/index.d.ts"), "node_modules"),
            (F("file:///c:/pkg/index.d.ts"), "c:"),
            (F("^/~ts-uri~/https/node_modules/file.ts"), "node_modules"),
        })
        {
            (_, _, bool splitOk) = fileName.SplitAtComponent(component);
            Assert.False(splitOk);
            (_, _, splitOk) = fileName.SplitAtLastComponent(component);
            Assert.False(splitOk);
            (_, _, splitOk) = CaseSensitive.PathKey(fileName.AsPath()).SplitAtCanonicalComponent(component);
            Assert.False(splitOk);
        }

        (_, _, bool ok) = K("").SplitAtCanonicalComponent("node_modules");
        Assert.False(ok);
        (_, _, ok) = F("").SplitAtComponent("node_modules");
        Assert.False(ok);
    }

    public static TheoryData<string, string, string> FileNameStemCases() => new()
    {
        { "", "", "" },
        { "/project/file.ts", "/project/file", "/project/file.js" },
        { "/project/.ts", "/project/", "/project/.js" },
        { "/project/..ts", "/project/.", "/project/..js" },
        { "/project/...ts", "/project/..", "/project/...js" },
        { "/project/.d.ts", "/project/", "/project/.js" },
        { "/.ts", "/", "/.js" },
        { "c:/.ts", "c:/", "c:/.js" },
        { "//server/.ts", "//server/", "//server/.js" },
        { "file:///.ts", "file:///", "file:///.js" },
        { "^/~ts-uri~/custom/ts-nul-authority/.ts", "^/~ts-uri~/custom/ts-nul-authority/", "^/~ts-uri~/custom/ts-nul-authority/.js" },
    };

    [Theory]
    [MemberData(nameof(FileNameStemCases))]
    public void TestFileNameStemsPreserveFilenamePrefixes(string fileNameText, string stemText, string outputText)
    {
        RootedFilePath fileName = F(fileNameText);
        FileNameStem testStem = (FileNameStem)stemText;
        RootedFilePath testOutput = F(outputText);

        Assert.Equal(fileName.AsString(), fileName.AsStem().AsString());
        Assert.Equal(fileName, fileName.AsStem().AppendSuffix(""));
        FileNameStem stem = fileName.RemoveFileExtension();
        Assert.Equal(testStem, stem);
        if (fileName.IsEmpty)
        {
            Assert.Equal(testOutput, testStem.AppendSuffix(""));
            AssertPanics(() => testStem.AppendSuffix(".js"));
        }
        else
        {
            RootedFilePath output = testStem.AppendSuffix(".js");
            Assert.Equal(testOutput, output);
            Assert.Equal(output, RootedFilePathFromNormalized(output.AsString()));
            Assert.Equal(fileName, fileName.RemoveExtension(".ts").AppendSuffix(".ts"));
        }
    }

    [Fact]
    public void TestFileNameStemsPreserveFilenamePrefixes_Panics()
    {
        foreach (RootedFilePath fileName in new[] { F("/project/.ts"), F("/project/..ts"), F("/project/...ts") })
        {
            AssertPanics(() => fileName.RemoveFileExtension().AppendSuffix(""));
        }
        FileNameStem stem = F("/project/file.ts").RemoveFileExtension();
        AssertPanics(() => stem.AppendSuffix("/other.js"));
        AssertPanics(() => stem.AppendSuffix(@"\other.js"));
        AssertPanics(() => F("http://example.com/.ts").RemoveFileExtension().AppendSuffix("?query"));
        AssertPanics(() => F("/project/file.ts").RemoveExtension(".js"));
        AssertPanics(() => F("/project/file.ts").RemoveExtension("/file.ts"));
    }

    [Theory]
    [InlineData("/project/.ts", "/project/.d.ts", true, true)]
    [InlineData("/project/..ts", "/project.ts", false, false)]
    [InlineData("/project/...ts", "/.ts", false, false)]
    [InlineData("c:/project/.ts", "C:/project/.d.ts", true, true)]
    [InlineData("/project/File.ts", "/project/file.js", false, true)]
    [InlineData("^/~ts-uri~/custom/ts-nul-authority/Foo.ts", "^/~ts-uri~/custom/ts-nul-authority/foo.js", false, false)]
    public void TestCompareFileNameStemsKeepsLiteralDotComponentsAndCasingPolicy(string a, string b, bool equalSensitive, bool equalInsensitive)
    {
        FileNameStem aStem = F(a).RemoveFileExtension(), bStem = F(b).RemoveFileExtension();
        Assert.Equal(equalSensitive, CaseSensitive.CompareFileNameStems(aStem, bStem) == 0);
        Assert.Equal(equalInsensitive, CaseInsensitive.CompareFileNameStems(aStem, bStem) == 0);
    }

    [Theory]
    [InlineData("/node_modules/pkg/index.d.ts")]
    [InlineData("c:/node_modules/pkg/index.d.ts")]
    [InlineData("file:///node_modules/pkg/index.d.ts")]
    public void TestSplitAtRootLevelComponentKeepsRoot(string fileNameText)
    {
        RootedFilePath fileName = F(fileNameText);
        (RootedDirectoryPath before, RootedDirectoryPath through, bool ok) = fileName.SplitAtComponent("node_modules");
        Assert.True(ok);
        (RootedDirectoryPath root, _) = fileName.RootAndRelativePath();
        Assert.Equal(root, before);
        Assert.Equal(root.ResolveDirectory("node_modules"), through);

        (before, through, ok) = fileName.SplitAtLastComponent("node_modules");
        Assert.True(ok);
        Assert.Equal(root, before);
        Assert.Equal(root.ResolveDirectory("node_modules"), through);

        (PathKey keyBefore, PathKey keyThrough, bool keyOk) = CaseSensitive.PathKey(fileName.AsPath()).SplitAtCanonicalComponent("node_modules");
        Assert.True(keyOk);
        Assert.Equal(CaseSensitive.PathKey(root.AsPath()), keyBefore);
        Assert.Equal(CaseSensitive.PathKey(root.ResolveDirectory("node_modules").AsPath()), keyThrough);
    }

    [Fact]
    public void TestToRootedFilePathRequiresRoot()
    {
        AssertPanics(() => ToRootedFilePath("", D("/project")));
        AssertPanics(() => ToRootedFilePath("src/a.ts", D("")));
    }

    [Fact]
    public void TestRootedFilePathFromAbsolute()
    {
        Assert.Equal(RootedFilePathFromNormalized("C:/project/a.ts"), RootedFilePathFromAbsolute(@"C:\project\src\..\a.ts"));
        AssertPanics(() => RootedFilePathFromAbsolute("src/a.ts"));
        (_, bool ok) = TryRootedFilePathFromAbsolute("src/a.ts");
        Assert.False(ok);
        (RootedFilePath absolute, bool ok2) = TryRootedFilePathFromAbsolute("/project/src/../a.ts");
        Assert.True(ok2);
        Assert.Equal(RootedFilePathFromNormalized("/project/a.ts"), absolute);
        foreach ((string input, string expected) in new Dictionary<string, string>
        {
            ["c:"] = "c:/",
            ["//server"] = "//server/",
            ["file://server"] = "file://server/",
        })
        {
            Assert.Equal(expected, RootedFilePathFromAbsolute(input).AsString());
        }
    }

    [Fact]
    public void TestRootedFilePathFromNormalized()
    {
        Assert.Equal("/project/src/a.ts", RootedFilePathFromNormalized("/project/src/a.ts").AsString());
        Assert.Equal("c:/", RootedFilePathFromNormalized("c:/").AsString());
        Assert.Equal("//server/", RootedFilePathFromNormalized("//server/").AsString());
        Assert.Equal("file://server/", RootedFilePathFromNormalized("file://server/").AsString());
        AssertPanics(() => RootedFilePathFromNormalized("/project/src/../a.ts"));
        AssertPanics(() => RootedFilePathFromNormalized("src/a.ts"));
        AssertPanics(() => RootedFilePathFromNormalized("/project/src/"));
        AssertPanics(() => RootedFilePathFromNormalized(@"/project\src\a.ts"));
        AssertPanics(() => RootedFilePathFromNormalized("/project//src/a.ts"));
        AssertPanics(() => RootedFilePathFromNormalized("c:"));
        AssertPanics(() => RootedFilePathFromNormalized("//server"));
        AssertPanics(() => RootedFilePathFromNormalized("file://server"));

        foreach (string fileName in new[]
        {
            "/project/src/a.ts",
            "c:/",
            "//server/",
            "file://server/",
        })
        {
            (RootedFilePath result, bool ok) = TryRootedFilePathFromNormalized(fileName);
            Assert.True(ok);
            Assert.Equal(fileName, result.AsString());
        }
        foreach (string fileName in new[]
        {
            "",
            "/project/src/../a.ts",
            "src/a.ts",
            "/project/src/",
            @"/project\src\a.ts",
            "/project//src/a.ts",
            "c://project/src/a.ts",
            "//server//share/a.ts",
            "file://server//a.ts",
            "c:",
            "//server",
            "file://server",
        })
        {
            (_, bool ok) = TryRootedFilePathFromNormalized(fileName);
            Assert.False(ok);
        }
    }

    [Fact]
    public void TestTypedPathConstructorsAndDecoders()
    {
        Assert.Equal("/project/src", ToRootedDirectoryPath("./src", D("/project")).AsString());
        Assert.Equal("/project/lib", RootedDirectoryPathFromAbsolute("/project/src/../lib/").AsString());
        Assert.Equal("c:/project/lib", RootedDirectoryPathFromAbsolute("c:\\project\\src\\..\\lib\\").AsString());
        Assert.Equal("file:///project/lib", RootedDirectoryPathFromAbsolute("file:///project/src/../lib/").AsString());
        Assert.Equal("/project/src", RootedDirectoryPathFromNormalized("/project/src").AsString());
        Assert.Equal("/project/src", (string)PathKeyFromCanonical("/project/src"));
        Assert.Equal(K("/project/src"), CaseSensitive.PathKey(RootedPathFromAbsolute("/project/src/")));
        (PathKey path, bool ok) = TryPathKeyFromCanonical("/project/src");
        Assert.True(ok);
        Assert.Equal("/project/src", (string)path);
        Assert.Equal("./src", ToModuleSpecifier("./src").AsString());

        AssertPanics(() => RootedDirectoryPathFromAbsolute("project/src"));
        AssertPanics(() => RootedDirectoryPathFromNormalized("/project/src/"));
        AssertPanics(() => PathKeyFromCanonical("/project/../src"));
        AssertPanics(() => PathKeyFromCanonical("project/src"));
        foreach (string value in new[]
        {
            "/project/../src",
            "project/src",
            "c:",
            "//server",
            "http://server",
            "file:///c:",
        })
        {
            (_, ok) = TryPathKeyFromCanonical(value);
            Assert.False(ok);
        }
        AssertPanics(() => CaseSensitive.PathKey(ToRootedPath("project/src", D(""))));
    }

    [Fact]
    public void TestRelativePath()
    {
        Assert.Equal("lib/file.ts", ToRelativePath(@".\src\..\lib\file.ts").AsString());
        Assert.Equal("../lib/file.ts", RelativePathFromNormalized("../lib/file.ts").AsString());
        Assert.Equal("", RelativePathFromNormalized("").AsString());
        AssertPanics(() => RelativePathFromNormalized("./lib/file.ts"));
        AssertPanics(() => ToRelativePath("/lib/file.ts"));

        Assert.Equal("./lib/file.ts", RelativePathFromNormalized("lib/file.ts").AsModuleSpecifier().AsString());
        Assert.Equal("../lib/file.ts", RelativePathFromNormalized("../lib/file.ts").AsModuleSpecifier().AsString());
        Assert.Equal((ModuleSpecifier)"/project/lib/file.ts", RootedFilePathFromNormalized("/project/lib/file.ts").AsModuleSpecifier());
        Assert.True(ToModuleSpecifier("./lib/file.ts").IsRelative());
        Assert.False(ToModuleSpecifier("lib").IsRelative());
        Assert.True(ToModuleSpecifier("/project/lib").IsAbsolute());
        Assert.False(ToModuleSpecifier("lib").IsAbsolute());
        Assert.Equal((ModuleSpecifier)"pkg/dist/file.js", ToModuleSpecifier("pkg").Resolve("./dist", "file.js"));
        Assert.Equal((ModuleSpecifier)"pkg/lib/file.js", ToModuleSpecifier("pkg").ResolveRelative(RelativePathFromNormalized("lib/file.js")));
        Assert.Equal((ModuleSpecifier)"pkg/lib/file.js", ToModuleSpecifier("pkg").CombineRelative(RelativePathFromNormalized("lib/file.js")));
        Assert.Equal((ModuleSpecifier)"pkg/lib/file", ToModuleSpecifier("pkg/lib/file.d.ts").RemoveFileExtension());
        Assert.True(RelativePathFromNormalized("../lib/file.ts").IsParentRelative());
        Assert.False(RelativePathFromNormalized("..file.ts").IsParentRelative());
        Assert.True(RelativePathFromNormalized("lib/").HasTrailingDirectorySeparator());
        Assert.Equal((RelativePath)"lib/", RelativePathFromNormalized("lib").WithTrailingDirectorySeparator());
        Assert.Equal(
            RootedFilePathFromNormalized("/project/src/file.ts"),
            RootedDirectoryPathFromNormalized("/project/dist").ResolveRelativeFile(RelativePathFromNormalized("../src/file.ts")));
    }

    [Fact]
    public void TestTypedPathComponents()
    {
        RootedFilePath fileName = RootedFilePathFromNormalized("/project/node_modules/pkg/index.ts");
        Assert.True(fileName.ContainsLowercaseDirectorySequence("/node_modules/"));
        Assert.False(RootedFilePathFromNormalized("/project/node_modules").ContainsLowercaseDirectorySequence("/node_modules/"));
        Assert.False(RootedFilePathFromNormalized("/project/not_node_modules/pkg/index.ts").ContainsLowercaseDirectorySequence("/node_modules/"));

        PathKey path = PathKeyFromCanonical("/project/node_modules/@types/node/index.d.ts");
        Assert.True(path.ContainsLowercaseDirectorySequence("/node_modules/@types/node/"));
        Assert.False(PathKeyFromCanonical("/project/node_modules/@types/node").ContainsLowercaseDirectorySequence("/node_modules/@types/node/"));
    }

    [Fact]
    public void TestTryRelativePathBetweenFilePaths()
    {
        RootedDirectoryPath from = RootedDirectoryPathFromNormalized("/project/src");
        RootedFilePath to = RootedFilePathFromNormalized("/project/lib/file.ts");
        (RelativePath relative, bool ok) = CaseSensitive.RelativePathFromDirectory(from, to);
        Assert.True(ok);
        Assert.Equal("../lib/file.ts", relative.AsString());

        (_, ok) = CaseSensitive.RelativePathFromDirectory(
            RootedDirectoryPathFromNormalized("c:/project/src"),
            RootedFilePathFromNormalized("d:/project/lib/file.ts"));
        Assert.False(ok);
    }

    [Fact]
    public void TestRootedFilePathDirectory()
    {
        Assert.Equal("/project/src", RootedFilePathFromNormalized("/project/src/a.ts").Directory().AsString());
        Assert.Equal("/", RootedFilePathFromNormalized("/").Directory().AsString());
        Assert.Equal("c:/project/src", RootedFilePathFromNormalized("c:/project/src/a.ts").Directory().AsString());
        Assert.Equal("file:///project/src", RootedFilePathFromNormalized("file:///project/src/a.ts").Directory().AsString());
    }

    [Fact]
    public void TestRootedFilePathWithoutRoot()
    {
        Assert.Equal("project/src/a.ts", RootedFilePathFromNormalized("/project/src/a.ts").WithoutRoot());
        Assert.Equal("project/src/a.ts", RootedFilePathFromNormalized("c:/project/src/a.ts").WithoutRoot());
        Assert.Equal("project/src/a.ts", RootedFilePathFromNormalized("file:///project/src/a.ts").WithoutRoot());
    }

    [Fact]
    public void TestRootedFilePathRootAndRelativePath()
    {
        (RootedDirectoryPath root, string relative) = RootedFilePathFromNormalized("file:///project/src/a.ts").RootAndRelativePath();
        Assert.Equal("file:///", root.AsString());
        Assert.Equal("project/src/a.ts", relative);
        Assert.Equal(RootedFilePathFromNormalized("file:///project/src/a.ts"), root.ResolveFileFromNormalizedRelative(relative));
        Assert.Equal(RootedFilePathFromNormalized("/C:/src/a.ts"), RootedDirectoryPathFromNormalized("/").ResolveFileFromNormalizedRelative("C:/src/a.ts"));
        AssertPanics(() => root.ResolveFileFromNormalizedRelative(""));
        AssertPanics(() => root.ResolveFileFromNormalizedRelative("../a.ts"));
    }

    [Fact]
    public void TestCommonDirectoryOfFiles()
    {
        RootedFilePath[] fileNames =
        [
            RootedFilePathFromNormalized("/Project/src/a.ts"),
            RootedFilePathFromNormalized("/project/src/nested/b.ts"),
            RootedFilePathFromNormalized("/project/test/c.ts"),
        ];
        Assert.Equal(RootedDirectoryPathFromNormalized("/Project"), CaseInsensitive.CommonDirectoryOfFiles(fileNames));
        Assert.Equal(RootedDirectoryPathFromNormalized("/"), CaseSensitive.CommonDirectoryOfFiles(fileNames));
        Assert.Equal(RootedDirectoryPathFromNormalized("/repo"), CaseInsensitive.CommonDirectoryOfFiles(
        [
            RootedFilePathFromNormalized("/repo/İproject/a.ts"),
            RootedFilePathFromNormalized("/repo/iproject/b.ts"),
        ]));
    }

    [Fact]
    public void TestRelativePathsFromTypedPaths()
    {
        RootedDirectoryPath fromDirectory = RootedDirectoryPathFromNormalized("/project/src");
        RootedFilePath fromFile = RootedFilePathFromNormalized("/project/src/index.ts");
        RootedFilePath toFile = RootedFilePathFromNormalized("/project/lib/util.ts");

        (RelativePath relative, bool ok) = CaseSensitive.RelativePathFromDirectory(fromDirectory, toFile);
        Assert.True(ok);
        Assert.Equal("../lib/util.ts", relative.AsString());
        (relative, ok) = CaseSensitive.RelativePathFromFile(fromFile, toFile);
        Assert.True(ok);
        Assert.Equal("../lib/util.ts", relative.AsString());
        (relative, ok) = CaseInsensitive.RelativePathFromDirectory(
            RootedDirectoryPathFromNormalized("/PROJECT/src"),
            toFile);
        Assert.True(ok);
        Assert.Equal("../lib/util.ts", relative.AsString());
        (relative, ok) = CaseInsensitive.RelativeFilePathFromDirectory(
            RootedDirectoryPathFromNormalized("/repo/K"),
            RootedFilePathFromNormalized("/repo/k/a.ts"));
        Assert.True(ok);
        Assert.Equal("a.ts", relative.AsString());
    }

    public static TheoryData<string, CaseSensitivity, string, string, string, bool> ContainsFilePathCases() => new()
    {
        { "same path", CaseSensitivity.CaseSensitive, "/project/src", "/project/src", "", true },
        { "child", CaseSensitivity.CaseSensitive, "/project/src", "/project/src/a.ts", "a.ts", true },
        { "prefix sibling", CaseSensitivity.CaseSensitive, "/project/src", "/project/source/a.ts", "", false },
        { "root", CaseSensitivity.CaseSensitive, "/", "/project/src/a.ts", "project/src/a.ts", true },
        { "case sensitive mismatch", CaseSensitivity.CaseSensitive, "/PROJECT", "/project/a.ts", "", false },
        { "case insensitive", CaseSensitivity.CaseInsensitive, "/PROJECT", "/project/a.ts", "a.ts", true },
        { "case folded rune", CaseSensitivity.CaseInsensitive, "/repo/K", "/repo/k/a.ts", "a.ts", true },
        { "drive root casing", CaseSensitivity.CaseSensitive, "C:/project", "c:/project/a.ts", "a.ts", true },
        { "file URL scheme and drive casing", CaseSensitivity.CaseSensitive, "FILE:///C:/project", "file:///c:/project/a.ts", "a.ts", true },
        { "file URL localhost and drive casing", CaseSensitivity.CaseSensitive, "file://LOCALHOST/C:/project", "file://localhost/c:/project/a.ts", "a.ts", true },
        { "different root", CaseSensitivity.CaseInsensitive, "c:/project", "d:/project/a.ts", "", false },
    };

    [Theory]
    [MemberData(nameof(ContainsFilePathCases))]
    public void TestContainsFilePath(string name, CaseSensitivity caseSensitivity, string directoryText, string fileNameText, string expectedRelative, bool contained)
    {
        _ = name;
        RootedDirectoryPath directory = RootedDirectoryPathFromNormalized(directoryText);
        RootedFilePath fileName = RootedFilePathFromNormalized(fileNameText);
        Assert.Equal(contained, caseSensitivity.ContainsFilePath(directory, fileName));
        Assert.Equal(contained, caseSensitivity.ContainsPath(directory, fileName.AsPath()));
        Assert.Equal(contained && expectedRelative != "", caseSensitivity.StartsWithDirectory(fileName, directory));
        (RelativePath relative, bool ok) = caseSensitivity.RelativeFilePathFromDirectory(directory, fileName);
        Assert.Equal(contained, ok);
        if (ok)
        {
            Assert.Equal(expectedRelative, relative.AsString());
        }
    }

    [Fact]
    public void TestContainsFilePath_Keys()
    {
        PathKey parentKey = CaseSensitive.PathKey(RootedDirectoryPathFromNormalized("C:/project").AsPath());
        PathKey childKey = CaseSensitive.PathKey(RootedFilePathFromNormalized("c:/project/a.ts").AsPath());
        Assert.True(parentKey.ContainsPath(childKey));

        (RelativePath relative, bool ok) = RootedFilePathFromNormalized("c:/project/a.ts").RelativeTo(
            RootedDirectoryPathFromNormalized("C:/project"));
        Assert.True(ok);
        Assert.Equal((RelativePath)"a.ts", relative);
    }

    [Fact]
    public void TestSourceMapLocation()
    {
        SourceMapLocation relative = ToSourceMapLocation(@"maps\generated");
        Assert.Equal("maps/generated", relative.AsString());
        Assert.True(relative.IsRelative());
        Assert.Equal(
            "/project/src/maps/generated",
            relative.ResolveDirectory(RootedDirectoryPathFromNormalized("/project/src"), RootedDirectoryPathFromNormalized("/project")).AsString());

        SourceMapLocation rooted = ToSourceMapLocation(@"/maps\generated");
        Assert.False(rooted.IsRelative());
        Assert.Equal(
            "/maps/generated",
            rooted.ResolveDirectory(RootedDirectoryPathFromNormalized("/project/src"), RootedDirectoryPathFromNormalized("/project")).AsString());

        SourceMapLocation decoded = JsonSerializer.Deserialize<SourceMapLocation>("\"maps\\\\generated\"");
        Assert.Equal("maps/generated", decoded.AsString());
        string encoded = JsonSerializer.Serialize(decoded);
        Assert.Equal("\"maps/generated\"", encoded);

        // The TextUnmarshaler/TextMarshaler pair directly.
        Assert.Equal("maps/generated", SourceMapLocation.UnmarshalText("maps\\generated"u8).AsString());
        Assert.Equal("maps/generated"u8.ToArray(), decoded.MarshalText());
    }

    [Fact]
    public void TestRootedPath()
    {
        RootedPath path = ToRootedPath(@"src\config.json", RootedDirectoryPathFromNormalized("/project"));
        Assert.Equal("/project/src/config.json", path.AsString());
        Assert.Equal(RootedFilePathFromNormalized("/project/src/config.json"), RootedFilePathFromPath(path));
        Assert.Equal(RootedDirectoryPathFromNormalized("/project/src/config.json"), RootedDirectoryPathFromPath(path));
        Assert.Equal(
            RootedPathFromNormalized("/project/src"),
            (RootedPath)RootedDirectoryPathFromNormalized("/project/src"));
    }

    [Fact]
    public void TestRootedPathCompare()
    {
        Assert.Equal(-1, RootedPathFromNormalized("/a").Compare(RootedPathFromNormalized("/b")));
        Assert.Equal(0, RootedFilePathFromNormalized("/a").Compare(RootedFilePathFromNormalized("/a")));
        Assert.Equal(1, RootedDirectoryPathFromNormalized("/b").Compare(RootedDirectoryPathFromNormalized("/a")));
    }

    [Fact]
    public void TestPathOperationsSeparateRooting()
    {
        Assert.Equal(-1, ComparePaths("src/a.ts", "/project/src/a.ts", CaseSensitive));
        Assert.Equal(0, ComparePathsRelativeTo("src/a.ts", "/project/src/a.ts", D("/project"), CaseSensitive));
        Assert.True(ContainsPath("src", "src/a.ts", CaseSensitive));
        Assert.False(ContainsPath("/project/src", "src/a.ts", CaseSensitive));
        Assert.Equal("../lib/a.ts", GetRelativePathFromDirectory("src", "lib/a.ts", CaseSensitive));
        Assert.Equal("../lib/a.ts", ResolveRelativePathFromDirectory("src", "lib/a.ts", D("/project"), CaseSensitive));
    }

    [Fact]
    public void TestRootedFilePathExtensionOperationsPreserveInvariants()
    {
        RootedFilePath fileName = RootedFilePathFromNormalized("/project/src/file.ts");
        Assert.Equal((FileNameStem)"/project/src/file", fileName.RemoveFileExtension());
        Assert.Equal(RootedFilePathFromNormalized("/project/src/file.js"), fileName.ChangeExtension(".js"));
        Assert.Equal(RootedFilePathFromNormalized("/project/src/file"), RootedFilePathFromNormalized("/project/src/file.d.ts").ChangeFullExtension(""));
        AssertPanics(() => fileName.ChangeExtension("../other"));
        AssertPanics(() => fileName.ChangeFullExtension(@"\nested"));
        AssertPanics(() => fileName.RemoveExtension(".js"));
    }

    [Fact]
    public void TestForEachAncestorDirectoryPath()
    {
        List<RootedDirectoryPath> ancestors = [];
        RootedDirectoryPathFromNormalized("/project/src/lib").ForEachAncestorDirectory<ValueTuple>(directory =>
        {
            ancestors.Add(directory);
            return (default, false);
        });
        Assert.Equal(
        [
            RootedDirectoryPathFromNormalized("/project/src/lib"),
            RootedDirectoryPathFromNormalized("/project/src"),
            RootedDirectoryPathFromNormalized("/project"),
            RootedDirectoryPathFromNormalized("/"),
        ], ancestors);
    }

    [Fact]
    public void TestRootedFilePathComponents()
    {
        RootedFilePath fileName = RootedFilePathFromNormalized("/store/node_modules/pkg/node_modules/dep/index.d.ts");
        Assert.Equal(RootedDirectoryPathFromNormalized("/store/node_modules/pkg"), fileName.DirectoryBefore(23));
        Assert.Equal("node_modules/dep/index.d.ts", fileName.SuffixAfterSeparator(23));
        (RelativePath relative, bool ok) = fileName.RelativeTo(RootedDirectoryPathFromNormalized("/store/node_modules/pkg"));
        Assert.True(ok);
        Assert.Equal("node_modules/dep/index.d.ts", relative.AsString());
        (_, ok) = fileName.RelativeTo(RootedDirectoryPathFromNormalized("/other"));
        Assert.False(ok);

        (RootedDirectoryPath before, RootedDirectoryPath through, bool splitOk) = fileName.SplitAtComponent("node_modules");
        Assert.True(splitOk);
        Assert.Equal(RootedDirectoryPathFromNormalized("/store"), before);
        Assert.Equal(RootedDirectoryPathFromNormalized("/store/node_modules"), through);

        (before, through, splitOk) = fileName.SplitAtLastComponent("node_modules");
        Assert.True(splitOk);
        Assert.Equal(RootedDirectoryPathFromNormalized("/store/node_modules/pkg"), before);
        Assert.Equal(RootedDirectoryPathFromNormalized("/store/node_modules/pkg/node_modules"), through);
        AssertPanics(() => fileName.DirectoryBefore(22));
        AssertPanics(() => fileName.SuffixAfterSeparator(22));
    }

    [Fact]
    public void TestCaseSensitivityKey()
    {
        RootedFilePath fileName = RootedFilePathFromNormalized("/Project/SRC/a.ts");
        CaseSensitivity caseSensitive = CaseSensitive;
        CaseSensitivity caseInsensitive = CaseInsensitive;
        Assert.Equal("/Project/SRC/a.ts", (string)caseSensitive.PathKey((RootedPath)fileName));
        Assert.Equal("/project/src/a.ts", (string)caseInsensitive.PathKey((RootedPath)fileName));
        Assert.Equal(-1, caseSensitive.CompareFilePaths(fileName, RootedFilePathFromNormalized("/Project/SRC/b.ts")));
        Assert.Equal(0, caseInsensitive.CompareFilePaths(fileName, RootedFilePathFromNormalized("/project/src/A.ts")));
        Assert.Equal(3, fileName.DirectorySeparatorCount());
    }

    [Fact]
    public void TestPathKeyConstructionMethods()
    {
        PathKey path = K("/project/src");
        Assert.Equal("/project/src/node_modules", (string)path.AppendCanonicalComponent("node_modules"));
        Assert.Equal("/project/src.0.ts", (string)path.AppendCanonicalSuffix(".0.ts"));
        Assert.Equal(".ts", path.AppendCanonicalSuffix(".ts").Extension());
        (PathKey before, PathKey through, bool ok) = K("/project/node_modules/pkg/index.d.ts").SplitAtCanonicalComponent("node_modules");
        Assert.True(ok);
        Assert.Equal(K("/project"), before);
        Assert.Equal(K("/project/node_modules"), through);
        (_, _, ok) = K("/project/not_node_modules/pkg").SplitAtCanonicalComponent("node_modules");
        Assert.False(ok);
        AssertPanics(() => path.AppendCanonicalComponent("../src"));
        AssertPanics(() => path.AppendCanonicalSuffix("/src"));
        AssertPanics(() => K("").AppendCanonicalComponent("src"));
        AssertPanics(() => K("").AppendCanonicalSuffix(".ts"));
        AssertPanics(() => path.SplitAtCanonicalComponent("../node_modules"));
        AssertPanics(() => F("").AppendSuffix(".ts"));
        AssertPanics(() => D("").ResolveFile("file.ts"));
        Assert.Equal("/project/src/types", RootedDirectoryPathFromNormalized("/project/src").ResolveDirectory("types").AsString());
        Assert.Equal("/project/src/types", RootedDirectoryPathFromNormalized("/project/src").ResolveDirectory("types/").AsString());
        Assert.Equal("/project/src", RootedDirectoryPathFromNormalized("/project/src").ResolveDirectory("").AsString());
        Assert.Equal("/project/src/file.ts", RootedDirectoryPathFromNormalized("/project/src").ResolveFile("file.ts/").AsString());
        Assert.Equal("/project/src", RootedDirectoryPathFromNormalized("/project/src").ResolveFile("").AsString());
        AssertPanics(() => D("").ResolveDirectory("types"));
    }

    [Fact]
    public void TestTryResolveDirectoryRejectsURLQueryOrFragment()
    {
        RootedDirectoryPath diskDirectory = RootedDirectoryPathFromNormalized("/project/src");
        RootedDirectoryPath urlDirectory = RootedDirectoryPathFromNormalized("http://server/base");
        foreach ((RootedDirectoryPath directory, string path) in new[]
        {
            (diskDirectory, "https://example.com/a?b/"),
            (diskDirectory, "http://localhost/#/routes/"),
            (diskDirectory, "./foo https://example.com/?x/"),
            (urlDirectory, "./dir?query/"),
            (urlDirectory, "dir#fragment/"),
        })
        {
            (_, bool notOk) = directory.TryResolveDirectory(path);
            Assert.False(notOk, $"{directory} + {path}");
        }

        (RootedDirectoryPath resolved, bool ok) = diskDirectory.TryResolveDirectory("./dir?query/");
        Assert.True(ok);
        Assert.Equal(D("/project/src/dir?query"), resolved);
        (resolved, ok) = urlDirectory.TryResolveDirectory("../other/");
        Assert.True(ok);
        Assert.Equal(D("http://server/other"), resolved);
    }

    [Theory]
    [InlineData("file.ts")]
    [InlineData("nested/file.ts")]
    [InlineData("./file.ts")]
    [InlineData("../file.ts")]
    [InlineData(@"nested\file.ts")]
    [InlineData("nested/file.ts/")]
    [InlineData("/absolute/file.ts")]
    [InlineData("c:/absolute/file.ts")]
    [InlineData("file:///absolute/file.ts")]
    public void TestRootedDirectoryPathResolutionMatchesGeneralRooting(string path)
    {
        RootedDirectoryPath @base = RootedDirectoryPathFromNormalized("/project/src");
        Assert.Equal(ToRootedFilePath(path, @base), @base.ResolveFile(path));
        Assert.Equal(ToRootedDirectoryPath(path, @base), @base.ResolveDirectory(path));
    }

    // C#-specific: the zero value of every typed path is Go's "" (default(T) and (T)"" are interchangeable).
    [Fact]
    public void TestZeroValuesBehaveLikeEmptyString()
    {
        Assert.Equal(default(RootedPath), P(""));
        Assert.Equal(default(RootedFilePath), F(""));
        Assert.Equal(default(RootedDirectoryPath), D(""));
        Assert.Equal(default(PathKey), K(""));
        Assert.Equal(default(PathKey).GetHashCode(), K("").GetHashCode());
        Assert.True(default(RelativePath).IsEmpty);
        Assert.Equal("", default(ModuleSpecifier).AsString());
        Assert.Equal("", default(FileSpec).AsString());
        Assert.Equal("", default(PathPattern).AsString());
        Assert.Equal("", default(SourceMapLocation).AsString());
        Assert.Equal("", default(FileNameStem).AsString());
        Assert.Equal("", default(ExtensionRewrite).Source);
        Assert.Equal("false", CaseInsensitive.String());
        Assert.Equal("true", CaseSensitive.String());
        Assert.Equal("unknown", ((CaseSensitivity)2).String());
    }

    /// <summary>C#-only: the short way to a relative path gives what the components of the paths give, or nothing.</summary>
    [Fact]
    public void RelativePathWithoutComponentsIsTheSame()
    {
        string[] names = ["", "/", "/a", "/a/", "/ab", "/a/b", "/a/b/", "/a/bc", "/a/b/c", "/a/b/c/d.ts", "/a/c/d.ts", "/b/c", "/A/b", "//a/b", "/a//b", "/a/./b", "/a/../b", "/a/.b/c", "c:/a", "a/b", "/a/b\\c"];
        int found = 0;
        foreach (string from in names)
        {
            foreach (string to in names)
            {
                foreach (var caseSensitivity in new[] { CaseSensitive, CaseInsensitive })
                {
                    if (TryGetRelativePathWithoutComponents(from, to, caseSensitivity) is { } relative)
                    {
                        found++;
                        Assert.Equal(GetPathFromPathComponents(GetPathComponentsRelativeTo(from, to, caseSensitivity)), relative);
                    }
                }
            }
        }
        Assert.True(found > 80, found.ToString());
    }
}

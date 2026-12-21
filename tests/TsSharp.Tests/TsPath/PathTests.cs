// Ported from TypeScript v7.1.2: tsc/internal/tspath/path_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Core;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.TsPath.TsPathUtil;

namespace TsSharp.Tests.TsPath;

public partial class PathTests
{
    private static RootedDirectoryPath D(string s) => (RootedDirectoryPath)s;

    [Fact]
    public void TestNormalizeSlashes()
    {
        Assert.Equal("a", NormalizeSlashes("a"));
        Assert.Equal("a/b", NormalizeSlashes("a/b"));
        Assert.Equal("a/b", NormalizeSlashes("a\\b"));
        Assert.Equal("//server/path", NormalizeSlashes("\\\\server\\path"));
    }

    [Theory]
    [InlineData("a", 0)]
    [InlineData("/", 1)]
    [InlineData("/path", 1)]
    [InlineData("c:", 2)]
    [InlineData("c:d", 0)]
    [InlineData("c:/", 3)]
    [InlineData("c:\\", 3)]
    [InlineData("//server", 8)]
    [InlineData("//server/share", 9)]
    [InlineData("\\\\server", 8)]
    [InlineData("\\\\server\\share", 9)]
    [InlineData("file:///", 8)]
    [InlineData("file:///path", 8)]
    [InlineData("file:///c:", 10)]
    [InlineData("file:///c:d", 8)]
    [InlineData("file:///c:/path", 11)]
    [InlineData("file:///c%3a", 12)]
    [InlineData("file:///c%3ad", 8)]
    [InlineData("file:///c%3a/path", 13)]
    [InlineData("file:///c%3A", 12)]
    [InlineData("file:///c%3Ad", 8)]
    [InlineData("file:///c%3A/path", 13)]
    [InlineData("file://localhost", 16)]
    [InlineData("file://localhost/", 17)]
    [InlineData("file://localhost/path", 17)]
    [InlineData("file://localhost/c:", 19)]
    [InlineData("file://localhost/c:d", 17)]
    [InlineData("file://localhost/c:/path", 20)]
    [InlineData("file://localhost/c%3a", 21)]
    [InlineData("file://localhost/c%3ad", 17)]
    [InlineData("file://localhost/c%3a/path", 22)]
    [InlineData("file://localhost/c%3A", 21)]
    [InlineData("file://localhost/c%3Ad", 17)]
    [InlineData("file://localhost/c%3A/path", 22)]
    [InlineData("file://server", 13)]
    [InlineData("file://server/", 14)]
    [InlineData("file://server/path", 14)]
    [InlineData("file://server/c:", 14)]
    [InlineData("file://server/c:d", 14)]
    [InlineData("file://server/c:/d", 14)]
    [InlineData("file://server/c%3a", 14)]
    [InlineData("file://server/c%3ad", 14)]
    [InlineData("file://server/c%3a/d", 14)]
    [InlineData("file://server/c%3A", 14)]
    [InlineData("file://server/c%3Ad", 14)]
    [InlineData("file://server/c%3A/d", 14)]
    [InlineData("http://server", 13)]
    [InlineData("http://server/path", 14)]
    public void TestGetRootLength(string path, int expected) => Assert.Equal(expected, GetRootLength(path));

    [Fact]
    public void TestPathIsAbsolute()
    {
        // POSIX
        Assert.True(PathIsAbsolute("/path/to/file.ext"));
        // DOS
        Assert.True(PathIsAbsolute("c:/path/to/file.ext"));
        // URL
        Assert.True(PathIsAbsolute("file:///path/to/file.ext"));
        // Non-absolute
        Assert.False(PathIsAbsolute("path/to/file.ext"));
        Assert.False(PathIsAbsolute("./path/to/file.ext"));
    }

    [Theory]
    [InlineData("a", false)]
    [InlineData("/", false)]
    [InlineData("c:", false)]
    [InlineData("c:d", false)]
    [InlineData("c:/", false)]
    [InlineData("c:\\", false)]
    [InlineData("//server", false)]
    [InlineData("//server/share", false)]
    [InlineData("\\\\server", false)]
    [InlineData("\\\\server\\share", false)]
    [InlineData("file:///path", true)]
    [InlineData("file:///c:", true)]
    [InlineData("file:///c:d", true)]
    [InlineData("file:///c:/path", true)]
    [InlineData("file://server", true)]
    [InlineData("file://server/path", true)]
    [InlineData("http://server", true)]
    [InlineData("http://server/path", true)]
    public void TestIsUrl(string path, bool expected) => Assert.Equal(expected, IsUrl(path));

    [Theory]
    [InlineData("a", false)]
    [InlineData("/", true)]
    [InlineData("c:", true)]
    [InlineData("c:d", false)]
    [InlineData("c:/", true)]
    [InlineData("c:\\", true)]
    [InlineData("//server", true)]
    [InlineData("//server/share", true)]
    [InlineData("\\\\server", true)]
    [InlineData("\\\\server\\share", true)]
    [InlineData("file:///path", false)]
    [InlineData("file:///c:", false)]
    [InlineData("file:///c:d", false)]
    [InlineData("file:///c:/path", false)]
    [InlineData("file://server", false)]
    [InlineData("file://server/path", false)]
    [InlineData("http://server", false)]
    [InlineData("http://server/path", false)]
    public void TestIsRootedDiskPath(string path, bool expected) => Assert.Equal(expected, IsRootedDiskPath(path));

    [Theory]
    [InlineData("", "")]
    [InlineData("a", "")]
    [InlineData("a/b", "a")]
    [InlineData("/", "/")]
    [InlineData("/a", "/")]
    [InlineData("/a/", "/")]
    [InlineData("/a/b", "/a")]
    [InlineData("/a/b/", "/a")]
    [InlineData("c:", "c:")]
    [InlineData("c:d", "")]
    [InlineData("c:/", "c:/")]
    [InlineData("c:/path", "c:/")]
    [InlineData("c:/path/", "c:/")]
    [InlineData("//server", "//server")]
    [InlineData("//server/", "//server/")]
    [InlineData("//server/share", "//server/")]
    [InlineData("//server/share/", "//server/")]
    [InlineData("\\\\server", "//server")]
    [InlineData("\\\\server\\", "//server/")]
    [InlineData("\\\\server\\share", "//server/")]
    [InlineData("\\\\server\\share\\", "//server/")]
    [InlineData("file:///", "file:///")]
    [InlineData("file:///path", "file:///")]
    [InlineData("file:///path/", "file:///")]
    [InlineData("file:///c:", "file:///c:")]
    [InlineData("file:///c:d", "file:///")]
    [InlineData("file:///c:/", "file:///c:/")]
    [InlineData("file:///c:/path", "file:///c:/")]
    [InlineData("file:///c:/path/", "file:///c:/")]
    [InlineData("file://server", "file://server")]
    [InlineData("file://server/", "file://server/")]
    [InlineData("file://server/path", "file://server/")]
    [InlineData("file://server/path/", "file://server/")]
    [InlineData("http://server", "http://server")]
    [InlineData("http://server/", "http://server/")]
    [InlineData("http://server/path", "http://server/")]
    [InlineData("http://server/path/", "http://server/")]
    public void TestGetDirectoryPath(string path, string expected) => Assert.Equal(expected, GetDirectoryPath(path));

    [Fact]
    public void TestGetLongestExtensionFromPath()
    {
        string[] extensions = [".z", ".y.z", ".other"];
        Assert.Equal(".y.z", GetLongestExtensionFromPath("/src/Component.y.z", extensions, CaseSensitive));
        Assert.Equal(".z", GetLongestExtensionFromPath("/src/Component.z", extensions, CaseSensitive));
        Assert.Equal("", GetLongestExtensionFromPath("/src/Component.y.Z", extensions, CaseSensitive));
        Assert.Equal(".y.Z", GetLongestExtensionFromPath("/src/Component.y.Z", extensions, CaseInsensitive));
    }

    [Fact]
    public void TestRemoveAnyFileExtension()
    {
        Assert.Equal("/src/Component", RemoveAnyFileExtension("/src/Component.vue"));
        Assert.Equal("/src/Component", RemoveAnyFileExtension("/src/Component.d.ts"));
        Assert.Equal("/src/Component", RemoveAnyFileExtension("/src/Component"));
    }

    // !!!
    // getBaseFileName
    // getAnyExtensionFromPath

    [Fact]
    public void TestGetPathComponents()
    {
        Assert.Equal([""], GetPathComponents(""));
        Assert.Equal(["", "a"], GetPathComponents("a"));
        Assert.Equal(["", ".", "a"], GetPathComponents("./a"));
        Assert.Equal(["/"], GetPathComponents("/"));
        Assert.Equal(["/", "a"], GetPathComponents("/a"));
        Assert.Equal(["/", "a"], GetPathComponents("/a/"));
        Assert.Equal(["c:"], GetPathComponents("c:"));
        Assert.Equal(["", "c:d"], GetPathComponents("c:d"));
        Assert.Equal(["c:/"], GetPathComponents("c:/"));
        Assert.Equal(["c:/", "path"], GetPathComponents("c:/path"));
        Assert.Equal(["//server"], GetPathComponents("//server"));
        Assert.Equal(["//server/"], GetPathComponents("//server/"));
        Assert.Equal(["//server/", "share"], GetPathComponents("//server/share"));
        Assert.Equal(["file:///"], GetPathComponents("file:///"));
        Assert.Equal(["file:///", "path"], GetPathComponents("file:///path"));
        Assert.Equal(["file:///c:"], GetPathComponents("file:///c:"));
        Assert.Equal(["file:///", "c:d"], GetPathComponents("file:///c:d"));
        Assert.Equal(["file:///c:/"], GetPathComponents("file:///c:/"));
        Assert.Equal(["file:///c:/", "path"], GetPathComponents("file:///c:/path"));
        Assert.Equal(["file://server"], GetPathComponents("file://server"));
        Assert.Equal(["file://server/"], GetPathComponents("file://server/"));
        Assert.Equal(["file://server/", "path"], GetPathComponents("file://server/path"));
        Assert.Equal(["http://server"], GetPathComponents("http://server"));
        Assert.Equal(["http://server/"], GetPathComponents("http://server/"));
        Assert.Equal(["http://server/", "path"], GetPathComponents("http://server/path"));
    }

    [Fact]
    public void TestReducePathComponents()
    {
        Assert.Equal([""], ReducePathComponents([""]));
        Assert.Equal([""], ReducePathComponents(["", "."]));
        Assert.Equal(["", "a"], ReducePathComponents(["", ".", "a"]));
        Assert.Equal(["", "a"], ReducePathComponents(["", "a", "."]));
        Assert.Equal(["", ".."], ReducePathComponents(["", ".."]));
        Assert.Equal(["", "..", ".."], ReducePathComponents(["", "..", ".."]));
        Assert.Equal(["", "..", ".."], ReducePathComponents(["", "..", ".", ".."]));
        Assert.Equal([""], ReducePathComponents(["", "a", ".."]));
        Assert.Equal(["", "..", "a"], ReducePathComponents(["", "..", "a"]));
        Assert.Equal(["/"], ReducePathComponents(["/"]));
        Assert.Equal(["/"], ReducePathComponents(["/", "."]));
        Assert.Equal(["/"], ReducePathComponents(["/", ".."]));
        Assert.Equal(["/"], ReducePathComponents(["/", "a", ".."]));
    }

    [Fact]
    public void TestCombinePaths()
    {
        // Non-rooted
        Assert.Equal("path/to/file.ext", CombinePaths("path", "to", "file.ext"));
        Assert.Equal("path/dir/../to/file.ext", CombinePaths("path", "dir", "..", "to", "file.ext"));
        // POSIX
        Assert.Equal("/path/to/file.ext", CombinePaths("/path", "to", "file.ext"));
        Assert.Equal("/to/file.ext", CombinePaths("/path", "/to", "file.ext"));
        // DOS
        Assert.Equal("c:/path/to/file.ext", CombinePaths("c:/path", "to", "file.ext"));
        Assert.Equal("c:/to/file.ext", CombinePaths("c:/path", "c:/to", "file.ext"));
        // URL
        Assert.Equal("file:///path/to/file.ext", CombinePaths("file:///path", "to", "file.ext"));
        Assert.Equal("file:///to/file.ext", CombinePaths("file:///path", "file:///to", "file.ext"));

        Assert.Equal("/node_modules/@types", CombinePaths("/", "/node_modules/@types"));
        Assert.Equal("/a/..", CombinePaths("/a/..", ""));
        Assert.Equal("/a/../b", CombinePaths("/a/..", "b"));
        Assert.Equal("/a/../b/", CombinePaths("/a/..", "b/"));
        Assert.Equal("/", CombinePaths("/a/..", "/"));
        Assert.Equal("/b", CombinePaths("/a/..", "/b"));
    }

    [Fact]
    public void TestResolvePath()
    {
        Assert.Equal("", ResolvePath(""));
        Assert.Equal("", ResolvePath("."));
        Assert.Equal("", ResolvePath("./"));
        Assert.Equal("..", ResolvePath(".."));
        Assert.Equal("../", ResolvePath("../"));
        Assert.Equal("/", ResolvePath("/"));
        Assert.Equal("/", ResolvePath("/."));
        Assert.Equal("/", ResolvePath("/./"));
        Assert.Equal("/", ResolvePath("/../"));
        Assert.Equal("/a", ResolvePath("/a"));
        Assert.Equal("/a/", ResolvePath("/a/"));
        Assert.Equal("/a", ResolvePath("/a/."));
        Assert.Equal("/a/", ResolvePath("/a/./"));
        Assert.Equal("/a/b", ResolvePath("/a/./b"));
        Assert.Equal("/a/b/", ResolvePath("/a/./b/"));
        Assert.Equal("/", ResolvePath("/a/.."));
        Assert.Equal("/", ResolvePath("/a/../"));
        Assert.Equal("/b", ResolvePath("/a/../b"));
        Assert.Equal("/b/", ResolvePath("/a/../b/"));
        Assert.Equal("/b", ResolvePath("/a/..", "b"));
        Assert.Equal("/", ResolvePath("/a/..", "/"));
        Assert.Equal("/b/", ResolvePath("/a/..", "b/"));
        Assert.Equal("/b", ResolvePath("/a/..", "/b"));
        Assert.Equal("/a/b", ResolvePath("/a/.", "b"));
        Assert.Equal("/a", ResolvePath("/a/.", "."));
        Assert.Equal("a/b/c", ResolvePath("a", "b", "c"));
        Assert.Equal("/c", ResolvePath("a", "b", "/c"));
        Assert.Equal("a/c", ResolvePath("a", "b", "../c"));
    }

    [Fact]
    public void TestResolvePathWithoutTrailingDirectorySeparator()
    {
        Assert.Equal("/", ResolvePathWithoutTrailingDirectorySeparator("/"));
        Assert.Equal("c:/", ResolvePathWithoutTrailingDirectorySeparator("c:/"));
        Assert.Equal("/a", ResolvePathWithoutTrailingDirectorySeparator("/a/"));
        Assert.Equal("a/b", ResolvePathWithoutTrailingDirectorySeparator("a", "b/"));
    }

    [Fact]
    public void TestNormalizePathDriveRoot() => Assert.Equal("c:/", NormalizePath("c:"));

    [Theory]
    [InlineData("/", "", "/")]
    [InlineData("/.", "", "/")]
    [InlineData("/./", "", "/")]
    [InlineData("/../", "", "/")]
    [InlineData("/a", "", "/a")]
    [InlineData("/a/", "", "/a")]
    [InlineData("/a/.", "", "/a")]
    [InlineData("/a/foo.", "", "/a/foo.")]
    [InlineData("/a/./", "", "/a")]
    [InlineData("/a/./b", "", "/a/b")]
    [InlineData("/a/./b/", "", "/a/b")]
    [InlineData("/a/..", "", "/")]
    [InlineData("/a/../", "", "/")]
    [InlineData("/a/../b", "", "/b")]
    [InlineData("/a/../b/", "", "/b")]
    [InlineData("/a/..", "/", "/")]
    [InlineData("/a/..", "b/", "/")]
    [InlineData("/a/..", "/b", "/")]
    [InlineData("/a/.", "b", "/a")]
    [InlineData("/a/.", ".", "/a")]
    // Tests as above, but with backslashes.
    [InlineData("\\", "", "/")]
    [InlineData("\\.", "", "/")]
    [InlineData("\\.\\", "", "/")]
    [InlineData("\\..\\", "", "/")]
    [InlineData("\\a\\.\\", "", "/a")]
    [InlineData("\\a\\.\\b", "", "/a/b")]
    [InlineData("\\a\\.\\b\\", "", "/a/b")]
    [InlineData("\\a\\..", "", "/")]
    [InlineData("\\a\\..\\", "", "/")]
    [InlineData("\\a\\..\\b", "", "/b")]
    [InlineData("\\a\\..\\b\\", "", "/b")]
    [InlineData("\\a\\..", "\\", "/")]
    [InlineData("\\a\\..", "b\\", "/")]
    [InlineData("\\a\\..", "\\b", "/")]
    [InlineData("\\a\\.", "b", "/a")]
    [InlineData("\\a\\.", ".", "/a")]
    // Relative paths on an empty currentDirectory.
    [InlineData("", "", "")]
    [InlineData(".", "", "")]
    [InlineData("./", "", "")]
    // Strangely, these do not normalize to the empty string.
    [InlineData("..", "", "..")]
    [InlineData("../", "", "..")]
    // Interaction between relative paths and currentDirectory.
    [InlineData("", "/home", "/home")]
    [InlineData(".", "/home", "/home")]
    [InlineData("./", "/home", "/home")]
    [InlineData("..", "/home", "/")]
    [InlineData("../", "/home", "/")]
    [InlineData("a", "b", "b/a")]
    [InlineData("a", "b/c", "b/c/a")]
    // Base names starting or ending with a dot do not affect normalization.
    [InlineData(".a", "", ".a")]
    [InlineData("..a", "", "..a")]
    [InlineData("a.", "", "a.")]
    [InlineData("a..", "", "a..")]
    [InlineData("/base/./.a", "", "/base/.a")]
    [InlineData("/base/../.a", "", "/.a")]
    [InlineData("/base/./..a", "", "/base/..a")]
    [InlineData("/base/../..a", "", "/..a")]
    [InlineData("/base/./..a/b", "", "/base/..a/b")]
    [InlineData("/base/../..a/b", "", "/..a/b")]
    [InlineData("/base/./a.", "", "/base/a.")]
    [InlineData("/base/../a.", "", "/a.")]
    [InlineData("/base/./a..", "", "/base/a..")]
    [InlineData("/base/../a..", "", "/a..")]
    [InlineData("/base/./a../b", "", "/base/a../b")]
    [InlineData("/base/../a../b", "", "/a../b")]
    [InlineData("a/..", "", "")]
    [InlineData("/a//", "", "/a")]
    [InlineData("//a", "a", "//a/")]
    [InlineData("/\\", "", "//")]
    [InlineData("a///", "a", "a/a")]
    [InlineData("/.//", "", "/")]
    [InlineData("//\\\\", "", "///")]
    [InlineData(".//a", ".", "a")]
    [InlineData("a/../..", "", "..")]
    [InlineData("../..", "\\a", "/")]
    [InlineData("a:", "b", "a:/")]
    [InlineData("a/../..", "..", "../..")]
    [InlineData("a/../..", "b", "")]
    [InlineData("a//../..", "..", "../..")]
    // Consecutive intermediate slashes are normalized to a single slash.
    [InlineData("a//b", "", "a/b")]
    [InlineData("a///b", "", "a/b")]
    [InlineData("a/b//c", "", "a/b/c")]
    [InlineData("/a/b//c", "", "/a/b/c")]
    [InlineData("//a/b//c", "", "//a/b/c")]
    // Backslashes are converted to slashes,
    // and then consecutive intermediate slashes are normalized to a single slash
    [InlineData("a\\\\b", "", "a/b")]
    [InlineData("a\\\\\\b", "", "a/b")]
    [InlineData("a\\b\\\\c", "", "a/b/c")]
    [InlineData("\\a\\b\\\\c", "", "/a/b/c")]
    [InlineData("\\\\a\\b\\\\c", "", "//a/b/c")]
    // The same occurs for mixed slashes.
    [InlineData("a/\\b", "", "a/b")]
    [InlineData("a\\/b", "", "a/b")]
    [InlineData("a\\/\\b", "", "a/b")]
    [InlineData("a\\b//c", "", "a/b/c")]
    public void TestGetNormalizedAbsolutePath(string fileName, string currentDirectory, string expected) =>
        Assert.Equal(expected, GetNormalizedAbsolutePath(fileName, D(currentDirectory)));

    internal static readonly Dictionary<string, string[][]> GetNormalizedAbsolutePathTests = new()
    {
        ["non-normalized inputs"] =
        [
            ["/.", ""],
            ["/./", ""],
            ["/../", ""],
            ["/a/", ""],
            ["/a/.", ""],
            ["/a/foo.", ""],
            ["/a/./", ""],
            ["/a/./b", ""],
            ["/a/./b/", ""],
            ["/a/..", ""],
            ["/a/../", ""],
            ["/a/../", ""],
            ["/a/../b", ""],
            ["/a/../b/", ""],
            ["/a/..", ""],
            ["/a/..", "/"],
            ["/a/..", "b/"],
            ["/a/..", "/b"],
            ["/a/.", "b"],
            ["/a/.", "."],
        ],
        ["normalized inputs"] =
        [
            ["/a/b", ""],
            ["/one/two/three", ""],
            ["/users/root/project/src/foo.ts", ""],
        ],
        ["normalized inputs (long)"] =
        [
            ["/a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q/r/s/t/u/v/w/x/y/z", ""],
            ["/one/two/three/four/five/six/seven/eight/nine/ten/eleven/twelve/thirteen/fourteen/fifteen/sixteen/seventeen/eighteen/nineteen/twenty", ""],
            ["/users/root/project/src/foo/bar/baz/qux/quux/corge/grault/garply/waldo/fred/plugh/xyzzy/thud", ""],
            ["/lorem/ipsum/dolor/sit/amet/consectetur/adipiscing/elit/sed/do/eiusmod/tempor/incididunt/ut/labore/et/dolore/magna/aliqua/ut/enim/ad/minim/veniam", ""],
        ],
    };

    private static RootedDirectoryPath NormalizedTestDirectory(string path)
    {
        if (path == "")
        {
            return default;
        }
        return ToRootedDirectoryPath(path, D("/"));
    }

    // Go: FuzzGetNormalizedAbsolutePath (run with its seed corpus, as `go test` does; see also the randomized
    // differential tests in PathFuzzTests.cs).
    public static TheoryData<string, string> GetNormalizedAbsolutePathSeeds()
    {
        TheoryData<string, string> data = [];
        foreach (KeyValuePair<string, string[][]> pair in GetNormalizedAbsolutePathTests)
        {
            foreach (string[] test in pair.Value)
            {
                data.Add(test[0], test[1]);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(GetNormalizedAbsolutePathSeeds))]
    public void FuzzGetNormalizedAbsolutePath(string p, string dir) => CheckGetNormalizedAbsolutePath(p, dir);

    internal static void CheckGetNormalizedAbsolutePath(string p, string dir)
    {
        RootedDirectoryPath currentDirectory = NormalizedTestDirectory(dir);
        Assert.Equal(GetNormalizedAbsolutePathOld(p, currentDirectory.AsString()), GetNormalizedAbsolutePath(p, currentDirectory));
    }

    [Fact]
    public void TestGetRelativePathToDirectoryOrUrl()
    {
        // !!!
        // Based on tests for `getRelativePathFromDirectory`.

        Assert.Equal("", GetRelativePathToDirectoryOrUrl("/", "/", false, CaseInsensitive));
        Assert.Equal("", GetRelativePathToDirectoryOrUrl("/a", "/a", false, CaseInsensitive));
        Assert.Equal("", GetRelativePathToDirectoryOrUrl("/a/", "/a", false, CaseInsensitive));
        Assert.Equal("..", GetRelativePathToDirectoryOrUrl("/a", "/", false, CaseInsensitive));
        Assert.Equal("../b", GetRelativePathToDirectoryOrUrl("/a", "/b", false, CaseInsensitive));
        Assert.Equal("../../b", GetRelativePathToDirectoryOrUrl("/a/b", "/b", false, CaseInsensitive));
        Assert.Equal("../../../b", GetRelativePathToDirectoryOrUrl("/a/b/c", "/b", false, CaseInsensitive));
        Assert.Equal("../../../b/c", GetRelativePathToDirectoryOrUrl("/a/b/c", "/b/c", false, CaseInsensitive));
        Assert.Equal("..", GetRelativePathToDirectoryOrUrl("/a/b/c", "/a/b", false, CaseInsensitive));
        Assert.Equal("d:/", GetRelativePathToDirectoryOrUrl("c:", "d:", false, CaseInsensitive));
        Assert.Equal("", GetRelativePathToDirectoryOrUrl("file:///", "file:///", false, CaseInsensitive));
        Assert.Equal("", GetRelativePathToDirectoryOrUrl("file:///a", "file:///a", false, CaseInsensitive));
        Assert.Equal("", GetRelativePathToDirectoryOrUrl("file:///a/", "file:///a", false, CaseInsensitive));
        Assert.Equal("..", GetRelativePathToDirectoryOrUrl("file:///a", "file:///", false, CaseInsensitive));
        Assert.Equal("../b", GetRelativePathToDirectoryOrUrl("file:///a", "file:///b", false, CaseInsensitive));
        Assert.Equal("../../b", GetRelativePathToDirectoryOrUrl("file:///a/b", "file:///b", false, CaseInsensitive));
        Assert.Equal("../../../b", GetRelativePathToDirectoryOrUrl("file:///a/b/c", "file:///b", false, CaseInsensitive));
        Assert.Equal("../../../b/c", GetRelativePathToDirectoryOrUrl("file:///a/b/c", "file:///b/c", false, CaseInsensitive));
        Assert.Equal("..", GetRelativePathToDirectoryOrUrl("file:///a/b/c", "file:///a/b", false, CaseInsensitive));
        Assert.Equal("file:///d:/", GetRelativePathToDirectoryOrUrl("file:///c:", "file:///d:", false, CaseInsensitive));
    }

    [Fact]
    public void TestToFileNameLowerCase()
    {
        Assert.Equal("/user/username/projects/project/file.ts", ToFileNameLowerCase("/user/UserName/projects/Project/file.ts"));
        Assert.Equal("/user/username/projects/projectß/file.ts", ToFileNameLowerCase("/user/UserName/projects/projectß/file.ts"));
        Assert.Equal("/user/username/projects/İproject/file.ts", ToFileNameLowerCase("/user/UserName/projects/İproject/file.ts"));
        Assert.Equal("/user/username/projects/ı/file.ts", ToFileNameLowerCase("/user/UserName/projects/ı/file.ts"));
    }

    internal static readonly string[] ToFileNameLowerCaseTests =
    [
        "/path/to/file.ext",
        "/PATH/TO/FILE.EXT",
        "/path/to/FILE.EXT",
        "/user/UserName/projects/Project/file.ts",
        "/user/UserName/projects/projectß/file.ts",
        "/user/UserName/projects/İproject/file.ts",
        "/user/UserName/projects/ı/file.ts",
        Repeat("FoO/", 100),
    ];

    // See [toFileNameLowerCase] for more info.
    //
    // To avoid having to do string building for most common cases, also ignore
    // a-z, 0-9, \u0131, \u00DF, \, /, ., : and space
    // Go: regexp.MustCompile(`[^\x{0130}\x{0131}\x{00DF}a-z0-9\\/:\-_. ]+`) with ReplaceAllStringFunc(strings.ToLower).
    // Implemented by hand: runs of characters outside the class are lowercased with Go's strings.ToLower.
    // (A surrogate pair is outside the class as a whole, as the rune it encodes is in Go.)
    internal static string OldToFileNameLowerCase(string fileName)
    {
        static bool InClass(char c) =>
            c is '\u0130' or '\u0131' or '\u00DF' or >= 'a' and <= 'z' or >= '0' and <= '9' or '\\' or '/' or ':' or '-' or '_' or '.' or ' ';

        StringBuilder sb = new(fileName.Length);
        int i = 0;
        while (i < fileName.Length)
        {
            if (InClass(fileName[i]))
            {
                sb.Append(fileName[i]);
                i++;
                continue;
            }
            int start = i;
            while (i < fileName.Length && !InClass(fileName[i]))
            {
                i++;
            }
            sb.Append(StringUtil.GoToLower(fileName[start..i]));
        }
        return sb.ToString();
    }

    public static TheoryData<string> ToFileNameLowerCaseSeeds() => [.. ToFileNameLowerCaseTests];

    [Theory]
    [MemberData(nameof(ToFileNameLowerCaseSeeds))]
    public void FuzzToFileNameLowerCase(string p) => Assert.Equal(OldToFileNameLowerCase(p), ToFileNameLowerCase(p));

    [Fact]
    public void TestCaseSensitivityTrimPrefix_CaseSensitiveExactMatch()
    {
        (string suffix, bool ok) = CaseSensitive.TrimPrefix("/project/src/file.ts", "/project/src");
        Assert.True(ok);
        Assert.Equal("/file.ts", suffix);
    }

    [Fact]
    public void TestCaseSensitivityTrimPrefix_CaseSensitiveMismatch()
    {
        (string suffix, bool ok) = CaseSensitive.TrimPrefix("/project/SRC/file.ts", "/project/src");
        Assert.False(ok);
        Assert.Equal("/project/SRC/file.ts", suffix);
    }

    [Fact]
    public void TestCaseSensitivityTrimPrefix_CaseInsensitiveMatch()
    {
        (string suffix, bool ok) = CaseInsensitive.TrimPrefix("/project/SRC/file.ts", "/project/src");
        Assert.True(ok);
        Assert.Equal("/file.ts", suffix);
    }

    [Fact]
    public void TestCaseSensitivityTrimPrefix_NoMatch()
    {
        (string suffix, bool ok) = CaseInsensitive.TrimPrefix("/other/file.ts", "/project/src");
        Assert.False(ok);
        Assert.Equal("/other/file.ts", suffix);
    }

    [Fact]
    public void TestCaseSensitivityTrimPrefix_CaseFoldingShrinksPrefixByteLengthWithoutChangingRuneCount()
    {
        // Each Kelvin sign '\u212A' case-folds to the single-byte 'k', so the raw
        // (non-canonicalized) prefix is longer, in bytes, than the path it's a
        // case-insensitive prefix of, even though the path itself is longer overall
        // once its own (already-lowercase) suffix is included. Slicing path by
        // len(prefix) bytes would panic here ([10:9]); TrimPrefix must
        // clamp per-rune instead, like the reference implementation's substring
        // does.
        (string suffix, bool ok) = CaseInsensitive.TrimPrefix("/kkk/a.ts", "/\u212A\u212A\u212A");
        Assert.True(ok);
        Assert.Equal("/a.ts", suffix);
    }

    [Fact]
    public void TestCaseSensitivityTrimPrefix_PathEqualToPrefix()
    {
        (string suffix, bool ok) = CaseSensitive.TrimPrefix("/project/src", "/project/src");
        Assert.True(ok);
        Assert.Equal("", suffix);
    }

    // Go: regexp.MustCompile(`//|(?:^|/)\.\.?(?:$|/)`). .NET's `$` also matches before a final '\n', so `\z` is
    // used for Go's (non-multiline) `$`.
    private static readonly Regex RelativePathSegmentRegExp = new(@"//|(?:^|/)\.\.?(?:\z|/)", RegexOptions.CultureInvariant);

    internal static bool OldHasRelativePathSegment(string p) => RelativePathSegmentRegExp.IsMatch(p);

    internal static readonly (string p, bool bench)[] HasRelativePathSegmentTests =
    [
        ("//", false),
        ("foo/bar/baz", true),
        ("foo/./baz", false),
        ("foo/../baz", false),
        ("foo/bar/baz/.", false),
        ("./some/path", true),
        ("/foo//bar/", false),
        ("/foo/./bar/../../.", true),
        (Repeat("foo/", 100) + "..", true),
    ];

    public static TheoryData<string> HasRelativePathSegmentSeeds()
    {
        TheoryData<string> data = [];
        foreach ((string p, _) in HasRelativePathSegmentTests)
        {
            data.Add(p);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(HasRelativePathSegmentSeeds))]
    public void FuzzHasRelativePathSegment(string p) => Assert.Equal(OldHasRelativePathSegment(p), HasRelativePathSegment(p));

    private static readonly (string p, bool isRelative, bool benchmark)[] PathIsRelativeTestsBase =
    [
        // relative
        (".", true, false),
        ("..", true, false),
        ("./", true, false),
        ("../", true, false),
        ("./foo/bar", true, true),
        ("../foo/bar", true, true),
        ("../" + Repeat("foo/", 100), true, true),
        // non-relative
        ("", false, false),
        ("foo", false, false),
        ("foo/bar", false, false),
        ("/foo/bar", false, false),
        ("c:/foo/bar", false, false),
    ];

    // Go's init() appends every case again with '/' replaced by '\'.
    public static TheoryData<string, bool> PathIsRelativeTests()
    {
        TheoryData<string, bool> data = [];
        foreach ((string p, bool isRelative, _) in PathIsRelativeTestsBase)
        {
            data.Add(p, isRelative);
        }
        foreach ((string p, bool isRelative, _) in PathIsRelativeTestsBase)
        {
            data.Add(p.Replace("/", "\\"), isRelative);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(PathIsRelativeTests))]
    public void TestPathIsRelative(string p, bool isRelative) => Assert.Equal(isRelative, PathIsRelative(p));

    private static string Repeat(string s, int count)
    {
        StringBuilder sb = new(s.Length * count);
        for (int i = 0; i < count; i++)
        {
            sb.Append(s);
        }
        return sb.ToString();
    }

    internal static string NormalizePathOld(string path)
    {
        path = NormalizeSlashes(path);
        // Most paths don't require normalization
        if (!HasRelativePathSegment(path))
        {
            return path;
        }
        // Some paths only require cleanup of `/./` or leading `./`
        string simplified = path.Replace("/./", "/");
        if (simplified.StartsWith("./", StringComparison.Ordinal))
        {
            simplified = simplified[2..];
        }
        if (simplified != path && !HasRelativePathSegment(simplified))
        {
            path = simplified;
            return path;
        }
        // Other paths require full normalization
        string normalized = GetPathFromPathComponents(ReducePathComponents(GetPathComponents(path)));
        if (normalized != "" && HasTrailingDirectorySeparator(path))
        {
            normalized = EnsureTrailingDirectorySeparator(normalized);
        }
        return normalized;
    }

    internal static string GetNormalizedAbsolutePathOld(string fileName, string currentDirectory) =>
        GetPathFromPathComponents(GetNormalizedPathComponents(fileName, currentDirectory));

    private static readonly CaseSensitivity Opts = CaseInsensitive;

    private static void AssertNoIgnored(HashSet<string>? ignored) => Assert.Equal(0, ignored?.Count ?? 0);

    private static void AssertGot(string[] expected, string[]? got)
    {
        Assert.NotNull(got);
        Assert.Equal(expected, got);
    }

    [Fact]
    public void TestGetCommonParents_EmptyInput()
    {
        string[] paths = [];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 1, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        Assert.Null(got);
    }

    [Fact]
    public void TestGetCommonParents_SinglePathReturnsItself()
    {
        string[] paths = ["/a/b/c/d"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 1, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot([paths[0]], got);
    }

    [Fact]
    public void TestGetCommonParents_PathsShorterThanMinComponentsAreIgnored()
    {
        string[] paths = ["/a/b/c/d", "/a/b/c/e", "/a/b/f/g", "/x/y"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 4, GetPathComponents, Opts);
        Assert.NotNull(ignored);
        Assert.Equal(new HashSet<string> { "/x/y" }, ignored);
        AssertGot(["/a/b/c", "/a/b/f/g"], got);
    }

    [Fact]
    public void TestGetCommonParents_ThreePathsShareAB()
    {
        string[] paths = ["/a/b/c/d", "/a/b/c/e", "/a/b/f/g"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 1, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot(["/a/b"], got);
    }

    [Fact]
    public void TestGetCommonParents_MixedWithShortPathCollapsesToRootWhenMinComponents1()
    {
        string[] paths = ["/a/b/c/d", "/a/b/c/e", "/a/b/f/g", "/x/y/z"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 1, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot(["/"], got);
    }

    [Fact]
    public void TestGetCommonParents_MixedWithShortPathPreservesBothWhenMinComponents3()
    {
        string[] paths = ["/a/b/c/d", "/a/b/c/e", "/a/b/f/g", "/x/y/z"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 3, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot(["/a/b", "/x/y/z"], got);
    }

    [Fact]
    public void TestGetCommonParents_DifferentVolumesAreReturnedIndividually()
    {
        string[] paths = ["c:/a/b/c/d", "d:/a/b/c/d"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 1, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot([paths[0], paths[1]], got);
    }

    [Fact]
    public void TestGetCommonParents_DuplicatePathsDeduplicateResult()
    {
        string[] paths = ["/a/b/c/d", "/a/b/c/d"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 1, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot([paths[0]], got);
    }

    [Fact]
    public void TestGetCommonParents_PathsWithFewComponentsAreReturnedAsIsWhenMinComponentsMet()
    {
        string[] paths = ["/a/b/c/d", "/x/y"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 2, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot(["/a/b/c/d", "/x/y"], got);
    }

    [Fact]
    public void TestGetCommonParents_MinComponents2()
    {
        string[] paths = ["/a/b/c/d", "/a/z/c/e", "/a/aaa/f/g", "/x/y/z"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 2, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot(["/a", "/x/y/z"], got);
    }

    [Fact]
    public void TestGetCommonParents_TrailingSeparatorsAreHandled()
    {
        string[] paths = ["/a/b/", "/a/b/c"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 1, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot(["/a/b"], got);
    }

    [Fact]
    public void TestGetCommonParents_NestedFanOutKeepsEveryResult()
    {
        string[] paths = ["/a/x/1/p", "/a/x/2/q", "/a/y/3/r"];
        (string[]? got, HashSet<string>? ignored) = GetCommonParents(paths, 4, GetPathComponents, Opts);
        AssertNoIgnored(ignored);
        AssertGot(["/a/x/1/p", "/a/x/2/q", "/a/y/3/r"], got);
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfstest/vfstest_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Vfs;

public class VfsTestTests
{
    internal static RootedFilePath F(string s) => (RootedFilePath)s;

    internal static RootedDirectoryPath D(string s) => (RootedDirectoryPath)s;

    internal static RootedPath P(string s) => (RootedPath)s;

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    private static FsTestMapFS Fstest(params (string name, MapFile file)[] files)
    {
        var m = new FsTestMapFS();
        foreach ((string name, MapFile file) in files) m[name] = file;
        return m;
    }

    private static string[] DirEntriesToNames(IDirEntry[] entries)
    {
        string[] names = new string[entries.Length];
        for (int i = 0; i < entries.Length; i++) names[i] = entries[i].Name;
        return names;
    }

    private static void AssertPanics(Action f, string message)
    {
        Exception e = Assert.ThrowsAny<Exception>(f);
        Assert.Equal(message, e.Message);
    }

    private static void AssertErrorContains(Exception? err, string substring)
    {
        Assert.NotNull(err);
        Assert.Contains(substring, err.Message, StringComparison.Ordinal);
    }

    private static void AssertError(Exception? err, string message)
    {
        Assert.NotNull(err);
        Assert.Equal(message, err.Message);
    }

    private static MapFS ThreeFiles(string a, string b, string c, CaseSensitivity cs) =>
        MapFS.ConvertMapFS(Fstest(
            (a, new MapFile { Data = B("bar"), Sys = 1234 }),
            (b, new MapFile { Data = B("bar"), Sys = 1234 }),
            (c, new MapFile { Data = B("bar"), Sys = 1234 })), cs, null);

    [Fact]
    public void TestInsensitive()
    {
        byte[] contents = B("bar");
        MapFS vfs = ThreeFiles("foo/bar/baz", "foo/bar2/baz2", "foo/bar3/baz3", CaseSensitivity.CaseInsensitive);

        (byte[]? sensitive, Exception? err) = GoFsUtil.ReadFile(vfs, "foo/bar/baz");
        Assert.Null(err);
        Assert.Equal(contents, sensitive);
        (IFileInfo? sensitiveInfo, err) = GoFsUtil.Stat(vfs, "foo/bar/baz");
        Assert.Null(err);
        Assert.Equal(1234, sensitiveInfo!.Sys);
        (string sensitiveRealPath, err) = vfs.Realpath("foo/bar/baz");
        Assert.Null(err);
        Assert.Equal("foo/bar/baz", sensitiveRealPath);
        (IDirEntry[]? entries, err) = GoFsUtil.ReadDir(vfs, "foo");
        Assert.Null(err);
        Assert.Equal(["bar", "bar2", "bar3"], DirEntriesToNames(entries!));

        (_, err) = vfs.Realpath("does/not/exist");
        AssertErrorContains(err, "file does not exist");
        (_, err) = GoFsUtil.Stat(vfs, "does/not/exist");
        AssertErrorContains(err, "file does not exist");

        // fstest.TestFS(vfs, "foo/bar/baz") is not ported (Go's generic fs.FS conformance checker).

        (byte[]? insensitive, err) = GoFsUtil.ReadFile(vfs, "Foo/Bar/Baz");
        Assert.Null(err);
        Assert.Equal(contents, insensitive);
        (IFileInfo? insensitiveInfo, err) = GoFsUtil.Stat(vfs, "Foo/Bar/Baz");
        Assert.Null(err);
        Assert.Equal(1234, insensitiveInfo!.Sys);
        (string insensitiveRealPath, err) = vfs.Realpath("Foo/Bar/Baz");
        Assert.Null(err);
        Assert.Equal("foo/bar/baz", insensitiveRealPath);
        (entries, err) = GoFsUtil.ReadDir(vfs, "Foo");
        Assert.Null(err);
        Assert.Equal(["bar", "bar2", "bar3"], DirEntriesToNames(entries!));

        (_, err) = vfs.Realpath("Does/Not/Exist");
        AssertErrorContains(err, "file does not exist");
        (_, err) = GoFsUtil.Stat(vfs, "Does/Not/Exist");
        AssertErrorContains(err, "file does not exist");
    }

    [Fact]
    public void TestInsensitiveUpper()
    {
        byte[] contents = B("bar");
        MapFS vfs = ThreeFiles("Foo/Bar/Baz", "Foo/Bar2/Baz2", "Foo/Bar3/Baz3", CaseSensitivity.CaseInsensitive);

        (byte[]? sensitive, Exception? err) = GoFsUtil.ReadFile(vfs, "foo/bar/baz");
        Assert.Null(err);
        Assert.Equal(contents, sensitive);
        (IFileInfo? sensitiveInfo, err) = GoFsUtil.Stat(vfs, "foo/bar/baz");
        Assert.Null(err);
        Assert.Equal(1234, sensitiveInfo!.Sys);
        (IDirEntry[]? entries, err) = GoFsUtil.ReadDir(vfs, "foo");
        Assert.Null(err);
        Assert.Equal(["Bar", "Bar2", "Bar3"], DirEntriesToNames(entries!));

        (byte[]? insensitive, err) = GoFsUtil.ReadFile(vfs, "Foo/Bar/Baz");
        Assert.Null(err);
        Assert.Equal(contents, insensitive);
        (IFileInfo? insensitiveInfo, err) = GoFsUtil.Stat(vfs, "Foo/Bar/Baz");
        Assert.Null(err);
        Assert.Equal(1234, insensitiveInfo!.Sys);
        (entries, err) = GoFsUtil.ReadDir(vfs, "Foo");
        Assert.Null(err);
        Assert.Equal(["Bar", "Bar2", "Bar3"], DirEntriesToNames(entries!));
    }

    [Fact]
    public void TestSensitive()
    {
        byte[] contents = B("bar");
        MapFS vfs = ThreeFiles("foo/bar/baz", "foo/bar2/baz2", "foo/bar3/baz3", CaseSensitivity.CaseSensitive);

        (byte[]? sensitive, Exception? err) = GoFsUtil.ReadFile(vfs, "foo/bar/baz");
        Assert.Null(err);
        Assert.Equal(contents, sensitive);
        (IFileInfo? sensitiveInfo, err) = GoFsUtil.Stat(vfs, "foo/bar/baz");
        Assert.Null(err);
        Assert.Equal(1234, sensitiveInfo!.Sys);

        (_, err) = GoFsUtil.ReadFile(vfs, "Foo/Bar/Baz");
        AssertErrorContains(err, "file does not exist");
    }

    [Fact]
    public void TestSensitiveDuplicatePath()
    {
        FsTestMapFS testfs = Fstest(("foo", new MapFile { Data = B("bar") }), ("Foo", new MapFile { Data = B("baz") }));
        AssertPanics(() => MapFS.ConvertMapFS(testfs, CaseSensitivity.CaseInsensitive, null),
            "duplicate path: \"Foo\" and \"foo\" have the same canonical path");
    }

    [Fact]
    public void TestInsensitiveDuplicatePath()
    {
        FsTestMapFS testfs = Fstest(("foo", new MapFile { Data = B("bar") }), ("Foo", new MapFile { Data = B("baz") }));
        MapFS.ConvertMapFS(testfs, CaseSensitivity.CaseSensitive, null);
    }

    private static IFS Empty() => VfsTestUtil.FromMap(new Dictionary<string, object>(), CaseSensitivity.CaseInsensitive);

    [Fact]
    public void TestWritableFS()
    {
        IFS fs = Empty();

        Assert.Null(fs.WriteFile(F("/foo/bar/baz"), "hello, world"));
        (string content, bool ok) = fs.ReadFile(F("/foo/bar/baz"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);

        Assert.Null(fs.WriteFile(F("/foo/bar/baz"), "goodbye, world"));
        (content, ok) = fs.ReadFile(F("/foo/bar/baz"));
        Assert.True(ok);
        Assert.Equal("goodbye, world", content);

        Exception? err = fs.WriteFile(F("/foo/bar/baz/oops"), "goodbye, world");
        AssertErrorContains(err, "mkdir \"foo/bar/baz\": path exists but is not a directory");
    }

    [Fact]
    public void TestWritableFSDelete()
    {
        IFS fs = Empty();

        _ = fs.WriteFile(F("/foo/bar/file.ts"), "remove");
        Assert.True(fs.FileExists(F("/foo/bar/file.ts")));
        Assert.Null(fs.Remove(P("/foo/bar/file.ts")));
        Assert.False(fs.FileExists(F("/foo/bar/file.ts")));

        _ = fs.WriteFile(F("/foo/bar/test/remove2.ts"), "remove2");
        Assert.True(fs.DirectoryExists(D("/foo/bar/test")));
        Assert.Null(fs.Remove(P("/foo/bar/test")));
        Assert.False(fs.FileExists(F("/foo/bar/test/remove2.ts")));
        Assert.False(fs.DirectoryExists(D("/foo/bar/test")));

        // no errors when removing file/dir that does not exist
        Assert.Null(fs.Remove(P("/foo/bar/test")));
        Assert.Null(fs.Remove(P("/foo/bar/file.ts")));

        _ = fs.WriteFile(F("/foo/barbar"), "remove2");
        _ = fs.Remove(P("/foo/bar"));
        Assert.True(fs.FileExists(F("/foo/barbar")));
    }

    [Fact]
    public async Task TestStress()
    {
        IFS fs = Empty();

        Action[] ops =
        [
            () => _ = fs.WriteFile(F("/foo/bar/baz.txt"), "hello, world"),
            () => fs.ReadFile(F("/foo/bar/baz.txt")),
            () => fs.DirectoryExists(D("/foo/bar")),
            () => fs.FileExists(F("/foo/bar")),
            () => fs.FileExists(F("/foo/bar/baz.txt")),
            () => fs.GetAccessibleEntries(D("/foo/bar")),
            () => fs.Realpath(P("/foo/bar/baz.txt")),
            () => fs.Stat(P("/foo/bar/baz.txt")),
        ];

        var tasks = new Task[Environment.ProcessorCount];
        for (int t = 0; t < tasks.Length; t++)
        {
            int seed = t;
            tasks[t] = Task.Run(() =>
            {
                Action[] randomOps = (Action[])ops.Clone();
                new Random(seed).Shuffle(randomOps);
                for (int i = 0; i < 10000; i++) randomOps[i % randomOps.Length]();
            }, TestContext.Current.CancellationToken);
        }
        await Task.WhenAll(tasks);
    }

    [Fact]
    public void TestParentDirFile()
    {
        FsTestMapFS testfs = Fstest(("foo", new MapFile { Data = B("bar") }), ("foo/oops", new MapFile { Data = B("baz") }));
        AssertPanics(() => MapFS.ConvertMapFS(testfs, CaseSensitivity.CaseInsensitive, null),
            "failed to create intermediate directories for \"foo/oops\": mkdir \"foo\": path exists but is not a directory");
    }

    [Fact]
    public void TestFromMapPOSIX()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/string"] = "hello, world",
            ["/bytes"] = B("hello, world"),
            ["/mapfile"] = new MapFile { Data = B("hello, world") },
        }, CaseSensitivity.CaseInsensitive);

        foreach (string p in new[] { "/string", "/bytes", "/mapfile" })
        {
            (string content, bool ok) = fs.ReadFile(F(p));
            Assert.True(ok);
            Assert.Equal("hello, world", content);
        }
    }

    [Fact]
    public void TestFromMapWindows()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["c:/string"] = "hello, world",
            ["d:/bytes"] = B("hello, world"),
            ["e:/mapfile"] = new MapFile { Data = B("hello, world") },
        }, CaseSensitivity.CaseInsensitive);

        foreach (string p in new[] { "c:/string", "d:/bytes", "e:/mapfile" })
        {
            (string content, bool ok) = fs.ReadFile(F(p));
            Assert.True(ok);
            Assert.Equal("hello, world", content);
        }
    }

    [Fact]
    public void TestFromMapMixed() =>
        AssertPanics(() => VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/string"] = "hello, world",
            ["c:/bytes"] = B("hello, world"),
        }, CaseSensitivity.CaseInsensitive), "mixed posix and windows paths");

    [Fact]
    public void TestFromMapNonRooted() =>
        AssertPanics(() => VfsTestUtil.FromMap(new Dictionary<string, object> { ["string"] = "hello, world" }, CaseSensitivity.CaseInsensitive),
            "non-rooted path \"string\"");

    [Fact]
    public void TestFromMapNonNormalized() =>
        AssertPanics(() => VfsTestUtil.FromMap(new Dictionary<string, object> { ["/string/"] = "hello, world" }, CaseSensitivity.CaseInsensitive),
            "non-normalized path \"/string/\"");

    [Fact]
    public void TestFromMapNonNormalized2() =>
        AssertPanics(() => VfsTestUtil.FromMap(new Dictionary<string, object> { ["/string/../foo"] = "hello, world" }, CaseSensitivity.CaseInsensitive),
            "non-normalized path \"/string/../foo\"");

    [Fact]
    public void TestFromMapInvalidFile() =>
        // Go prints the Go type name ("int"); we print the .NET one.
        AssertPanics(() => VfsTestUtil.FromMap(new Dictionary<string, object> { ["/string"] = 1234 }, CaseSensitivity.CaseInsensitive),
            "invalid file type Int32");

    [Fact]
    public void TestVFSTestMapFS()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/foo.ts"] = "hello, world",
            ["/dir1/file1.ts"] = "export const foo = 42;",
            ["/dir1/file2.ts"] = "export const foo = 42;",
            ["/dir2/file1.ts"] = "export const foo = 42;",
        }, CaseSensitivity.CaseInsensitive);

        // ReadFile
        (string content, bool ok) = fs.ReadFile(F("/foo.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("/does/not/exist.ts"));
        Assert.False(ok);
        Assert.Equal("", content);

        // Realpath
        Assert.Equal("/foo.ts", fs.Realpath(P("/foo.ts")).AsString());
        Assert.Equal("/foo.ts", fs.Realpath(P("/Foo.ts")).AsString());
        Assert.Equal("/does/not/exist.ts", fs.Realpath(P("/does/not/exist.ts")).AsString());

        // CaseSensitivity
        Assert.True(fs.CaseSensitivity().IsCaseInsensitive());
    }

    [Fact]
    public void TestVFSTestMapFSWindows()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["c:/foo.ts"] = "hello, world",
            ["c:/dir1/file1.ts"] = "export const foo = 42;",
            ["c:/dir1/file2.ts"] = "export const foo = 42;",
            ["c:/dir2/file1.ts"] = "export const foo = 42;",
        }, CaseSensitivity.CaseInsensitive);

        (string content, bool ok) = fs.ReadFile(F("c:/foo.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("c:/does/not/exist.ts"));
        Assert.False(ok);
        Assert.Equal("", content);

        Assert.Equal("c:/foo.ts", fs.Realpath(P("c:/foo.ts")).AsString());
        Assert.Equal("c:/foo.ts", fs.Realpath(P("c:/Foo.ts")).AsString());
        Assert.Equal("c:/does/not/exist.ts", fs.Realpath(P("c:/does/not/exist.ts")).AsString());
    }

    [Theory]
    [InlineData(false, new byte[] { 0xFE, 0xFF })]
    [InlineData(true, new byte[] { 0xFF, 0xFE })]
    public void TestBOM(bool littleEndian, byte[] bom)
    {
        const string expected = "hello, world";
        var buf = new List<byte>(bom);
        foreach (char c in expected)
        {
            if (littleEndian)
            {
                buf.Add((byte)c);
                buf.Add((byte)(c >> 8));
            }
            else
            {
                buf.Add((byte)(c >> 8));
                buf.Add((byte)c);
            }
        }

        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, byte[]> { ["/foo.ts"] = buf.ToArray() }, CaseSensitivity.CaseSensitive);
        (string content, bool ok) = fs.ReadFile(F("/foo.ts"));
        Assert.True(ok);
        Assert.Equal(expected, content);
    }

    [Fact]
    public void TestBOMUTF8()
    {
        const string expected = "hello, world";
        byte[] data = [0xEF, 0xBB, 0xBF, .. B(expected)];
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, byte[]> { ["/foo.ts"] = data }, CaseSensitivity.CaseSensitive);
        (string content, bool ok) = fs.ReadFile(F("/foo.ts"));
        Assert.True(ok);
        Assert.Equal(expected, content);
    }

    [Fact]
    public void TestSymlink()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/foo.ts"] = "hello, world",
            ["/symlink.ts"] = MapFS.Symlink("/foo.ts"),
            ["/some/dir/file.ts"] = "hello, world",
            ["/some/dirlink"] = MapFS.Symlink("/some/dir"),
            ["/a"] = MapFS.Symlink("/b"),
            ["/b"] = MapFS.Symlink("/c"),
            ["/c"] = MapFS.Symlink("/d"),
            ["/d/existing.ts"] = "this is existing.ts",
        }, CaseSensitivity.CaseInsensitive);

        // ReadFile
        (string content, bool ok) = fs.ReadFile(F("/symlink.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("/some/dirlink/file.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("/a/existing.ts"));
        Assert.True(ok);
        Assert.Equal("this is existing.ts", content);

        // Realpath
        Assert.Equal("/foo.ts", fs.Realpath(P("/symlink.ts")).AsString());
        Assert.Equal("/some/dir", fs.Realpath(P("/some/dirlink")).AsString());
        Assert.Equal("/some/dir/file.ts", fs.Realpath(P("/some/dirlink/file.ts")).AsString());

        // FileExists
        Assert.True(fs.FileExists(F("/symlink.ts")));
        Assert.True(fs.FileExists(F("/some/dirlink/file.ts")));
        Assert.True(fs.FileExists(F("/a/existing.ts")));

        // DirectoryExists
        Assert.True(fs.DirectoryExists(D("/some/dirlink")));
        Assert.True(fs.DirectoryExists(D("/d")));
        Assert.True(fs.DirectoryExists(D("/c")));
        Assert.True(fs.DirectoryExists(D("/b")));
        Assert.True(fs.DirectoryExists(D("/a")));
    }

    private static IFS SymlinkFixture() => VfsTestUtil.FromMap(new Dictionary<string, object>
    {
        ["/some/dir/other.ts"] = "NOTHING",
        ["/other.ts"] = MapFS.Symlink("/some/dir/other.ts"),
        ["/some/dirlink"] = MapFS.Symlink("/some/dir"),
        ["/brokenlink"] = MapFS.Symlink("/does/not/exist"),
        ["/a"] = MapFS.Symlink("/b"),
        ["/b"] = MapFS.Symlink("/c"),
        ["/c"] = MapFS.Symlink("/d"),
        ["/d/existing.ts"] = "hello, world",
    }, CaseSensitivity.CaseInsensitive);

    [Fact]
    public void TestWritableFSSymlink()
    {
        IFS fs = SymlinkFixture();

        Assert.Null(fs.WriteFile(F("/some/dirlink/file.ts"), "hello, world"));
        (string content, bool ok) = fs.ReadFile(F("/some/dirlink/file.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("/some/dir/file.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);

        Assert.Null(fs.WriteFile(F("/some/dirlink/file.ts"), "goodbye, world"));
        (content, ok) = fs.ReadFile(F("/some/dirlink/file.ts"));
        Assert.True(ok);
        Assert.Equal("goodbye, world", content);

        Assert.Null(fs.WriteFile(F("/other.ts"), "hello, world"));
        (content, ok) = fs.ReadFile(F("/other.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("/some/dir/other.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);

        AssertError(fs.WriteFile(F("/some/dirlink"), "hello, world"), "write \"some/dirlink\": path exists but is not a regular file");

        // Can't write inside a broken dir symlink
        AssertError(fs.WriteFile(F("/brokenlink/file.ts"), "hello, world"), "broken symlink \"brokenlink\" -> \"does/not/exist\"");
        AssertError(fs.WriteFile(F("/brokenlink/also/wrong/file.ts"), "hello, world"), "broken symlink \"brokenlink\" -> \"does/not/exist\"");

        // But we can write to a broken file symlink
        Assert.Null(fs.WriteFile(F("/brokenlink"), "hello, world"));
        (content, ok) = fs.ReadFile(F("/brokenlink"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("/does/not/exist"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
    }

    [Fact]
    public void TestWritableFSSymlinkChain()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/a"] = MapFS.Symlink("/b"),
            ["/b"] = MapFS.Symlink("/c"),
            ["/c"] = MapFS.Symlink("/d"),
            ["/d/existing.ts"] = "hello, world",
        }, CaseSensitivity.CaseInsensitive);

        Assert.Null(fs.WriteFile(F("/a/foo/bar/new.ts"), "this is new.ts"));
        foreach (string p in new[] { "/a/foo/bar/new.ts", "/b/foo/bar/new.ts", "/d/foo/bar/new.ts" })
        {
            (string content, bool ok) = fs.ReadFile(F(p));
            Assert.True(ok);
            Assert.Equal("this is new.ts", content);
        }
    }

    [Fact]
    public void TestWritableFSSymlinkChainNotDir()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/a"] = MapFS.Symlink("/b"),
            ["/b"] = MapFS.Symlink("/c"),
            ["/c"] = MapFS.Symlink("/d"),
            ["/d"] = "hello, world",
        }, CaseSensitivity.CaseInsensitive);

        AssertError(fs.WriteFile(F("/a/foo/bar/new.ts"), "this is new.ts"), "mkdir \"d\": path exists but is not a directory");
    }

    [Fact]
    public void TestWritableFSSymlinkDelete()
    {
        IFS fs = SymlinkFixture();

        Assert.Null(fs.Remove(P("/a")));
        Assert.False(fs.DirectoryExists(D("/a")));
        Assert.True(fs.DirectoryExists(D("/b")));
        Assert.True(fs.DirectoryExists(D("/c")));
        Assert.True(fs.FileExists(F("/d/existing.ts")));

        // symlinks should still exist even if underlying file/dir is deleted
        Assert.Null(fs.Remove(P("/d")));
        Assert.False(fs.DirectoryExists(D("/b")));
        Assert.False(fs.DirectoryExists(D("/c")));
        Assert.False(fs.DirectoryExists(D("/d")));
        Assert.False(fs.FileExists(F("/d/again.ts")));
        Assert.Null(fs.WriteFile(F("/d/again.ts"), "d exists again"));
        Assert.True(fs.DirectoryExists(D("/b")));
        Assert.True(fs.DirectoryExists(D("/c")));
        (string content, _) = fs.ReadFile(F("/b/again.ts"));
        Assert.Equal("d exists again", content);

        Assert.False(fs.FileExists(F("/brokenlink")));
        Assert.False(fs.DirectoryExists(D("/brokenlink")));
        Assert.Null(fs.Remove(P("/does/not/exist"))); // should do nothing
        Assert.False(fs.FileExists(F("/brokenlink")));
        Assert.False(fs.DirectoryExists(D("/brokenlink")));
        Assert.Null(fs.WriteFile(F("/does/not/exist"), "hello, world"));
        Assert.True(fs.FileExists(F("/brokenlink")));
    }
}

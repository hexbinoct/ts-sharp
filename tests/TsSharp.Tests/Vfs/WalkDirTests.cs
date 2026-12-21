// Ported from TypeScript v7.1.2: tsc/internal/vfs/walkdir_test.go, tsc/internal/vfs/iovfs/iofs_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Vfs.VfsTest;
using TsSharp.Vfs.WrapVfs;
using Xunit;
using static TsSharp.Tests.Vfs.VfsTestTests;

namespace TsSharp.Tests.Vfs;

public class WalkDirTests
{
    private static IFS Map(CaseSensitivity cs, params string[] files)
    {
        var m = new Dictionary<string, string>();
        foreach (string f in files) m[f] = "";
        return VfsTestUtil.FromMap(m, cs);
    }

    [Fact]
    public void TestWalkDir()
    {
        IFS @base = Map(CaseSensitivity.CaseSensitive, "/root/a.ts", "/root/dir/b.ts", "/root/link/hidden.ts", "/target/hidden.ts");

        IFS fileSystem = WrapVfsUtil.Wrap(@base, new Replacements
        {
            GetAccessibleEntries = path =>
            {
                Entries entries = @base.GetAccessibleEntries(path);
                entries.Symlinks = null;
                if (path.AsString() == "/root") entries.Files = [.. entries.Files, "C:/foreign.ts"];
                return entries;
            },
            Realpath = path => path.AsString() switch
            {
                "/root/link" => P("/target"),
                "/root/link/hidden.ts" => P("/target/hidden.ts"),
                _ => path,
            },
        });

        var paths = new List<string>();
        var modes = new List<FileMode>();
        Exception? err = VfsUtil.WalkDir(fileSystem, P("/root"), (path, entry, err) =>
        {
            Assert.Null(err);
            paths.Add(path.AsString());
            modes.Add(entry!.Type);
            if ((entry.Type & FileMode.ModeSymlink) != 0)
            {
                (IFileInfo? info, Exception? infoErr) = entry.Info();
                Assert.Null(infoErr);
                Assert.Equal(FileMode.ModeSymlink, info!.Mode);
                Assert.False(info.IsDir);
            }
            return null;
        });
        Assert.Null(err);
        Assert.Equal(["/root", "/root/a.ts", "/root/dir", "/root/dir/b.ts", "/root/link"], paths);
        Assert.Equal([FileMode.ModeDir, FileMode.None, FileMode.ModeDir, FileMode.None, FileMode.ModeSymlink], modes);
    }

    [Fact]
    public void TestWalkDirDoesNotFollowRootSymlink()
    {
        IFS @base = Map(CaseSensitivity.CaseSensitive, "/root/link/hidden.ts", "/target/hidden.ts");

        IFS fileSystem = WrapVfsUtil.Wrap(@base, new Replacements
        {
            GetAccessibleEntries = path =>
            {
                Entries entries = @base.GetAccessibleEntries(path);
                entries.Symlinks = null;
                return entries;
            },
            Realpath = path => path.AsString() == "/root/link" ? P("/target") : path,
        });

        var paths = new List<string>();
        Exception? err = VfsUtil.WalkDir(fileSystem, P("/root/link"), (path, entry, err) =>
        {
            Assert.Null(err);
            paths.Add(path.AsString());
            Assert.Equal(FileMode.ModeSymlink, entry!.Type);
            return null;
        });
        Assert.Null(err);
        Assert.Equal(["/root/link"], paths);
    }

    [Fact]
    public void TestWalkDirReportsRootFileSymlink()
    {
        IFS @base = Map(CaseSensitivity.CaseSensitive, "/target/file.ts");

        IFS fileSystem = WrapVfsUtil.Wrap(@base, new Replacements
        {
            Stat = path => path.AsString() == "/root/link.ts" ? @base.Stat(P("/target/file.ts")) : @base.Stat(path),
            Realpath = path => path.AsString() == "/root/link.ts" ? P("/target/file.ts") : path,
        });

        Exception? err = VfsUtil.WalkDir(fileSystem, P("/root/link.ts"), (path, entry, err) =>
        {
            Assert.Null(err);
            Assert.Equal("/root/link.ts", path.AsString());
            Assert.Equal("link.ts", entry!.Name);
            Assert.Equal(FileMode.ModeSymlink, entry.Type);
            return null;
        });
        Assert.Null(err);
    }

    [Fact]
    public void TestWalkDirSkipDir()
    {
        IFS fileSystem = Map(CaseSensitivity.CaseSensitive, "/root/a/hidden.ts", "/root/b.ts");
        var paths = new List<string>();
        Exception? err = VfsUtil.WalkDir(fileSystem, P("/root"), (path, entry, err) =>
        {
            Assert.Null(err);
            paths.Add(path.AsString());
            return path.AsString() == "/root/a" ? VfsUtil.SkipDir : null;
        });
        Assert.Null(err);
        Assert.Equal(["/root", "/root/a", "/root/b.ts"], paths);
    }

    [Fact]
    public void TestWalkDirSkipAll()
    {
        IFS fileSystem = Map(CaseSensitivity.CaseSensitive, "/root/a.ts", "/root/b.ts");
        var paths = new List<string>();
        Exception? err = VfsUtil.WalkDir(fileSystem, P("/root"), (path, entry, err) =>
        {
            Assert.Null(err);
            paths.Add(path.AsString());
            return path.AsString() == "/root/a.ts" ? VfsUtil.SkipAll : null;
        });
        Assert.Null(err);
        Assert.Equal(["/root", "/root/a.ts"], paths);
    }

    [Fact]
    public void TestWalkDirConsumesSkipDirForRootFile()
    {
        IFS fileSystem = Map(CaseSensitivity.CaseSensitive, "/root.ts");
        Exception? err = VfsUtil.WalkDir(fileSystem, P("/root.ts"), (path, entry, err) =>
        {
            Assert.Null(err);
            return VfsUtil.SkipDir;
        });
        Assert.Null(err);
    }

    [Fact]
    public void TestWalkDirConsumesSkipForMissingRoot()
    {
        IFS fileSystem = Map(CaseSensitivity.CaseSensitive);
        foreach (Exception sentinel in new[] { VfsUtil.SkipDir, VfsUtil.SkipAll })
        {
            Exception? err = VfsUtil.WalkDir(fileSystem, P("/missing"), (path, entry, err) =>
            {
                Assert.True(GoFsUtil.ErrorIs(err, VfsUtil.ErrNotExist));
                return sentinel;
            });
            Assert.Null(err);
        }
    }

    [Fact]
    public void TestWalkDirUsesSymlinkMetadataWithoutRealpathCalls()
    {
        IFS @base = Map(CaseSensitivity.CaseSensitive, "/root/dir/file.ts");
        var realpathCalls = new List<string>();
        IFS fileSystem = WrapVfsUtil.Wrap(@base, new Replacements
        {
            Realpath = path =>
            {
                realpathCalls.Add(path.AsString());
                return path;
            },
        });

        Exception? err = VfsUtil.WalkDir(fileSystem, P("/root"), (path, entry, err) => err);
        Assert.Null(err);
        Assert.DoesNotContain("/root/dir", realpathCalls);
    }

    [Fact]
    public void TestIOFS()
    {
        var testfs = new FsTestMapFS();
        testfs["foo.ts"] = new MapFile { Data = Encoding.UTF8.GetBytes("hello, world") };
        testfs["dir1/file1.ts"] = new MapFile { Data = Encoding.UTF8.GetBytes("export const foo = 42;") };
        testfs["dir1/file2.ts"] = new MapFile { Data = Encoding.UTF8.GetBytes("export const foo = 42;") };
        testfs["dir2/file1.ts"] = new MapFile { Data = Encoding.UTF8.GetBytes("export const foo = 42;") };

        IFsWithSys fs = IoVfsUtil.From(testfs, CaseSensitivity.CaseSensitive);

        // ReadFile
        (string content, bool ok) = fs.ReadFile(F("/foo.ts"));
        Assert.True(ok);
        Assert.Equal("hello, world", content);
        (content, ok) = fs.ReadFile(F("/does/not/exist.ts"));
        Assert.False(ok);
        Assert.Equal("", content);

        // FileExists
        Assert.True(fs.FileExists(F("/foo.ts")));
        Assert.False(fs.FileExists(F("/bar")));

        // DirectoryExists
        Assert.True(fs.DirectoryExists(D("/")));
        Assert.True(fs.DirectoryExists(D("/dir1")));
        Assert.True(fs.DirectoryExists(TsPathUtil.RootedDirectoryPathFromAbsolute("/dir1/")));
        Assert.True(fs.DirectoryExists(TsPathUtil.RootedDirectoryPathFromAbsolute("/dir1/./")));
        Assert.False(fs.DirectoryExists(D("/bar")));

        // GetAccessibleEntries
        Entries entries = fs.GetAccessibleEntries(D("/"));
        Assert.Equal(["dir1", "dir2"], entries.Directories);
        Assert.Equal(["foo.ts"], entries.Files);

        // Realpath
        Assert.Equal("/foo.ts", fs.Realpath(P("/foo.ts")).AsString());

        // CaseSensitivity
        Assert.True(fs.CaseSensitivity().IsCaseSensitive());
    }
}

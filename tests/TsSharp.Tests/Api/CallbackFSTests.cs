// Ported from TypeScript v7.1.2: tsc/internal/api/callbackfs_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Api;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Api;

public sealed class CallbackFSTests
{
    private sealed class CallbackTestConn : Conn
    {
        public readonly Dictionary<string, string> Responses = [];

        public Exception? Run(Context ctx) => null;

        public (JsonValue result, Exception? err) Call(Context ctx, string method, object? @params) =>
            (new JsonValue(Responses.GetValueOrDefault(method)), null);

        public Exception? Notify(Context ctx, string method, object? @params) => null;
    }

    private static IFS Base(CaseSensitivity caseSensitivity, params (string name, string content)[] files)
    {
        var map = new Dictionary<string, object>();
        foreach ((string name, string content) in files)
        {
            map[name] = content;
        }
        return VfsTestUtil.FromMap(map, caseSensitivity);
    }

    private static (CallbackFS fs, CallbackTestConn conn) Connected(IFS @base, params string[] callbacks)
    {
        var fs = new CallbackFS(@base, callbacks, null);
        var conn = new CallbackTestConn();
        fs.SetConnection(Context.Background, conn);
        return (fs, conn);
    }

    private static bool Panics(string expected, Action action)
    {
        Assert.Contains(expected, Assert.Throws<InvalidOperationException>(action).Message);
        return true;
    }

    [Fact]
    public void CallbackFSDefaults()
    {
        var fs = new CallbackFS(Base(CaseSensitivity.CaseInsensitive, ("/file.ts", "content")), ["realpath:identity", "stat:fakeStat"], true);

        Assert.True(fs.CaseSensitivity().IsCaseSensitive());
        Assert.Equal("/file.ts", fs.Realpath((RootedPath)"/file.ts").AsString());
        IFileInfo? file = fs.Stat((RootedPath)"/file.ts");
        Assert.True(file is { IsDir: false, Size: 0 });
        Assert.True(fs.Stat((RootedPath)"/") is { IsDir: true });
        Assert.Null(fs.Stat((RootedPath)"/missing"));
    }

    [Fact]
    public void CallbackFSStatAndEntries()
    {
        var (fs, conn) = Connected(Base(CaseSensitivity.CaseSensitive), "stat", "getAccessibleEntries");
        conn.Responses["stat"] = """{"kind":"value","value":{"mode":33060,"size":12,"mtime":"2024-01-02T03:04:05.000Z"}}""";
        conn.Responses["getAccessibleEntries"] = """{"kind":"value","value":{"files":["link.ts"],"directories":["pkg"],"symlinks":["link.ts","pkg"]}}""";

        IFileInfo info = fs.Stat((RootedPath)"/link.ts")!;
        Assert.False(info.IsDir);
        Assert.Equal(12, info.Size);
        Assert.Equal((FileMode)Convert.ToUInt32("444", 8), info.Mode);
        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc), info.ModTime);
        conn.Responses["stat"] = """{"kind":"missing"}""";
        Assert.Null(fs.Stat((RootedPath)"/missing.ts"));

        Entries entries = fs.GetAccessibleEntries((RootedDirectoryPath)"/");
        Assert.Contains("link.ts", entries.Symlinks!);
        Assert.Contains("pkg", entries.Symlinks!);

        // Known to be empty is not the same as not known.
        conn.Responses["getAccessibleEntries"] = """{"kind":"value","value":{"files":[],"directories":["src"],"symlinks":[]}}""";
        Assert.NotNull(fs.GetAccessibleEntries((RootedDirectoryPath)"/").Symlinks);
        conn.Responses["getAccessibleEntries"] = """{"kind":"value","value":{"files":[],"directories":["src"]}}""";
        Assert.Null(fs.GetAccessibleEntries((RootedDirectoryPath)"/").Symlinks);
    }

    [Theory]
    [InlineData("directory", "040755", FileMode.ModeDir, "755")]
    [InlineData("regular", "100644", (FileMode)0, "644")]
    [InlineData("symlink", "120777", FileMode.ModeSymlink, "777")]
    [InlineData("fifo", "010600", FileMode.ModeNamedPipe, "600")]
    [InlineData("socket", "140600", FileMode.ModeSocket, "600")]
    [InlineData("setuid", "104755", FileMode.ModeSetuid, "755")]
    public void NodeFileModeToGoFileMode(string name, string node, FileMode mode, string permissions)
    {
        _ = name;
        Assert.Equal(mode | (FileMode)Convert.ToUInt32(permissions, 8), CallbackFS.NodeFileModeToGoFileMode(Convert.ToUInt32(node, 8)));
    }

    [Fact]
    public void CallbackFSWriteFilePassthrough()
    {
        IFS @base = Base(CaseSensitivity.CaseSensitive);
        var (fs, conn) = Connected(@base, "writeFile");
        conn.Responses["writeFile"] = """{"kind":"useOS"}""";
        Assert.Null(fs.WriteFile((RootedFilePath)"/use-os.ts", "content"));
        Assert.Equal(("content", true), @base.ReadFile((RootedFilePath)"/use-os.ts"));

        conn.Responses["writeFile"] = """{"kind":"value"}""";
        Assert.Null(fs.WriteFile((RootedFilePath)"/handled.ts", "content"));
        Assert.False(@base.ReadFile((RootedFilePath)"/handled.ts").ok);

        conn.Responses["writeFile"] = """{"kind":"noop"}""";
        Assert.Null(fs.WriteFile((RootedFilePath)"/noop.ts", "content"));
        Assert.False(@base.ReadFile((RootedFilePath)"/noop.ts").ok);
    }

    [Fact]
    public void CallbackFSWriteFileNoop()
    {
        IFS @base = Base(CaseSensitivity.CaseSensitive);
        Assert.Null(new CallbackFS(@base, ["writeFile:noop"], null).WriteFile((RootedFilePath)"/ignored.ts", "content"));
        Assert.False(@base.ReadFile((RootedFilePath)"/ignored.ts").ok);
    }

    [Fact]
    public void CallbackFSPerCallFakeStat()
    {
        var (fs, conn) = Connected(Base(CaseSensitivity.CaseSensitive), "stat", "directoryExists", "fileExists");
        conn.Responses["stat"] = """{"kind":"fakeStat"}""";
        conn.Responses["directoryExists"] = """{"kind":"value","value":false}""";
        conn.Responses["fileExists"] = """{"kind":"value","value":true}""";
        Assert.True(fs.Stat((RootedPath)"/virtual.ts") is { IsDir: false });
    }

    [Fact]
    public void CallbackFSPerCallIdentityRealpath()
    {
        var (fs, conn) = Connected(Base(CaseSensitivity.CaseSensitive), "realpath");
        conn.Responses["realpath"] = """{"kind":"identity"}""";
        Assert.Equal("/virtual.ts", fs.Realpath((RootedPath)"/virtual.ts").AsString());
    }

    [Fact]
    public void CallbackFSError()
    {
        IFS @base = Base(CaseSensitivity.CaseSensitive);
        var failing = new CallbackFS(@base,
            ["readFile:error", "fileExists:error", "directoryExists:error", "getAccessibleEntries:error", "realpath:error", "stat:error", "writeFile:error", "removeFile:error"], null);
        Panics("serverFS.error: readFile", () => failing.ReadFile((RootedFilePath)"/unexpected.ts"));
        Panics("serverFS.error: fileExists", () => failing.FileExists((RootedFilePath)"/unexpected.ts"));
        Panics("serverFS.error: directoryExists", () => failing.DirectoryExists((RootedDirectoryPath)"/unexpected"));
        Panics("serverFS.error: getAccessibleEntries", () => failing.GetAccessibleEntries((RootedDirectoryPath)"/unexpected"));
        Panics("serverFS.error: realpath", () => failing.Realpath((RootedPath)"/unexpected.ts"));
        Panics("serverFS.error: stat", () => failing.Stat((RootedPath)"/unexpected.ts"));
        Panics("serverFS.error: writeFile", () => failing.WriteFile((RootedFilePath)"/unexpected.ts", ""));
        Panics("serverFS.error: removeFile", () => failing.Remove((RootedPath)"/unexpected.ts"));

        var (fs, conn) = Connected(@base, "fileExists");
        conn.Responses["fileExists"] = """{"kind":"error"}""";
        Panics("serverFS.error: fileExists", () => fs.FileExists((RootedFilePath)"/unexpected.ts"));
    }

    [Fact]
    public void CallbackFSRemoveFileNoop()
    {
        IFS @base = Base(CaseSensitivity.CaseSensitive, ("/retained.ts", "content"));
        Assert.Null(new CallbackFS(@base, ["removeFile:noop"], null).Remove((RootedPath)"/retained.ts"));
        Assert.True(@base.ReadFile((RootedFilePath)"/retained.ts").ok);
    }
}

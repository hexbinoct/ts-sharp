// Ported from TypeScript v7.1.2: tsc/internal/vfs/cachedvfs/cachedvfs_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.TsPath;
using TsSharp.Vfs.CachedVfs;
using TsSharp.Vfs.VfsMock;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Vfs.CachedVfsTests;

public class CachedVfsTests
{
    private static FSMock CreateMockFS() => VfsMockUtil.Wrap(VfsTestUtil.FromMap(new Dictionary<string, string>
    {
        ["/some/path/file.txt"] = "hello world",
    }, CaseSensitivity.CaseSensitive));

    private static readonly RootedDirectoryPath s_someDir = (RootedDirectoryPath)"/some/path";
    private static readonly RootedDirectoryPath s_otherDir = (RootedDirectoryPath)"/other/path";
    private static readonly RootedFilePath s_someFile = (RootedFilePath)"/some/path/file.txt";
    private static readonly RootedFilePath s_otherFile = (RootedFilePath)"/other/path/file.txt";
    private static readonly RootedPath s_somePath = (RootedPath)"/some/path";
    private static readonly RootedPath s_otherPath = (RootedPath)"/other/path";
    private static readonly RootedPath s_someFilePath = (RootedPath)"/some/path/file.txt";

    [Fact]
    public void TestDirectoryExists()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        cached.DirectoryExists(s_someDir);
        Assert.Single(underlying.DirectoryExistsCalls());

        cached.DirectoryExists(s_someDir);
        Assert.Single(underlying.DirectoryExistsCalls());

        cached.ClearCache();
        cached.DirectoryExists(s_someDir);
        Assert.Equal(2, underlying.DirectoryExistsCalls().Length);

        cached.DirectoryExists(s_otherDir);
        Assert.Equal(3, underlying.DirectoryExistsCalls().Length);

        cached.DisableAndClearCache();
        cached.DirectoryExists(s_someDir);
        Assert.Equal(4, underlying.DirectoryExistsCalls().Length);

        cached.DirectoryExists(s_someDir);
        Assert.Equal(5, underlying.DirectoryExistsCalls().Length);

        cached.Enable();
        cached.DirectoryExists(s_someDir);
        Assert.Equal(6, underlying.DirectoryExistsCalls().Length);

        cached.DirectoryExists(s_someDir);
        Assert.Equal(6, underlying.DirectoryExistsCalls().Length);
    }

    [Fact]
    public void TestFileExists()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        cached.FileExists(s_someFile);
        Assert.Single(underlying.FileExistsCalls());

        cached.FileExists(s_someFile);
        Assert.Single(underlying.FileExistsCalls());

        cached.ClearCache();
        cached.FileExists(s_someFile);
        Assert.Equal(2, underlying.FileExistsCalls().Length);

        cached.FileExists(s_otherFile);
        Assert.Equal(3, underlying.FileExistsCalls().Length);

        cached.DisableAndClearCache();
        cached.FileExists(s_someFile);
        Assert.Equal(4, underlying.FileExistsCalls().Length);

        cached.FileExists(s_someFile);
        Assert.Equal(5, underlying.FileExistsCalls().Length);

        cached.Enable();
        cached.FileExists(s_someFile);
        Assert.Equal(6, underlying.FileExistsCalls().Length);

        cached.FileExists(s_someFile);
        Assert.Equal(6, underlying.FileExistsCalls().Length);
    }

    [Fact]
    public void TestGetAccessibleEntries()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        cached.GetAccessibleEntries(s_someDir);
        Assert.Single(underlying.GetAccessibleEntriesCalls());

        cached.GetAccessibleEntries(s_someDir);
        Assert.Single(underlying.GetAccessibleEntriesCalls());

        cached.ClearCache();
        cached.GetAccessibleEntries(s_someDir);
        Assert.Equal(2, underlying.GetAccessibleEntriesCalls().Length);

        cached.GetAccessibleEntries(s_otherDir);
        Assert.Equal(3, underlying.GetAccessibleEntriesCalls().Length);

        cached.DisableAndClearCache();
        cached.GetAccessibleEntries(s_someDir);
        Assert.Equal(4, underlying.GetAccessibleEntriesCalls().Length);

        cached.GetAccessibleEntries(s_someDir);
        Assert.Equal(5, underlying.GetAccessibleEntriesCalls().Length);

        cached.Enable();
        cached.GetAccessibleEntries(s_someDir);
        Assert.Equal(6, underlying.GetAccessibleEntriesCalls().Length);

        cached.GetAccessibleEntries(s_someDir);
        Assert.Equal(6, underlying.GetAccessibleEntriesCalls().Length);
    }

    [Fact]
    public void TestRealpath()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        cached.Realpath(s_somePath);
        Assert.Single(underlying.RealpathCalls());

        cached.Realpath(s_somePath);
        Assert.Single(underlying.RealpathCalls());

        cached.ClearCache();
        cached.Realpath(s_somePath);
        Assert.Equal(2, underlying.RealpathCalls().Length);

        cached.Realpath(s_otherPath);
        Assert.Equal(3, underlying.RealpathCalls().Length);

        cached.DisableAndClearCache();
        cached.Realpath(s_somePath);
        Assert.Equal(4, underlying.RealpathCalls().Length);

        cached.Realpath(s_somePath);
        Assert.Equal(5, underlying.RealpathCalls().Length);

        cached.Enable();
        cached.Realpath(s_somePath);
        Assert.Equal(6, underlying.RealpathCalls().Length);

        cached.Realpath(s_somePath);
        Assert.Equal(6, underlying.RealpathCalls().Length);
    }

    [Fact]
    public void TestStat()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        cached.Stat(s_somePath);
        Assert.Single(underlying.StatCalls());

        cached.Stat(s_somePath);
        Assert.Single(underlying.StatCalls());

        cached.ClearCache();
        cached.Stat(s_somePath);
        Assert.Equal(2, underlying.StatCalls().Length);

        cached.Stat(s_otherPath);
        Assert.Equal(3, underlying.StatCalls().Length);

        cached.DisableAndClearCache();
        cached.Stat(s_somePath);
        Assert.Equal(4, underlying.StatCalls().Length);

        cached.Stat(s_somePath);
        Assert.Equal(5, underlying.StatCalls().Length);

        cached.Enable();
        cached.Stat(s_somePath);
        Assert.Equal(6, underlying.StatCalls().Length);

        cached.Stat(s_somePath);
        Assert.Equal(6, underlying.StatCalls().Length);
    }

    [Fact]
    public void TestReadFile()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        cached.ReadFile(s_someFile);
        Assert.Single(underlying.ReadFileCalls());

        cached.ReadFile(s_someFile);
        Assert.Equal(2, underlying.ReadFileCalls().Length);

        cached.ClearCache();
        cached.ReadFile(s_someFile);
        Assert.Equal(3, underlying.ReadFileCalls().Length);

        cached.DisableAndClearCache();
        cached.ReadFile(s_someFile);
        Assert.Equal(4, underlying.ReadFileCalls().Length);

        cached.ReadFile(s_someFile);
        Assert.Equal(5, underlying.ReadFileCalls().Length);

        cached.Enable();
        cached.ReadFile(s_someFile);
        Assert.Equal(6, underlying.ReadFileCalls().Length);

        cached.ReadFile(s_someFile);
        Assert.Equal(7, underlying.ReadFileCalls().Length);
    }

    [Fact]
    public void TestCaseSensitivity()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        cached.CaseSensitivity();
        Assert.Single(underlying.CaseSensitivityCalls());

        cached.CaseSensitivity();
        Assert.Equal(2, underlying.CaseSensitivityCalls().Length);

        cached.ClearCache();
        cached.CaseSensitivity();
        Assert.Equal(3, underlying.CaseSensitivityCalls().Length);

        cached.DisableAndClearCache();
        cached.CaseSensitivity();
        Assert.Equal(4, underlying.CaseSensitivityCalls().Length);

        cached.CaseSensitivity();
        Assert.Equal(5, underlying.CaseSensitivityCalls().Length);

        cached.Enable();
        cached.CaseSensitivity();
        Assert.Equal(6, underlying.CaseSensitivityCalls().Length);

        cached.CaseSensitivity();
        Assert.Equal(7, underlying.CaseSensitivityCalls().Length);
    }

    [Fact]
    public void TestRemove()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        _ = cached.Remove(s_someFilePath);
        Assert.Single(underlying.RemoveCalls());

        _ = cached.Remove(s_someFilePath);
        Assert.Equal(2, underlying.RemoveCalls().Length);

        cached.ClearCache();
        _ = cached.Remove(s_someFilePath);
        Assert.Equal(3, underlying.RemoveCalls().Length);

        cached.DisableAndClearCache();
        _ = cached.Remove(s_someFilePath);
        Assert.Equal(4, underlying.RemoveCalls().Length);

        _ = cached.Remove(s_someFilePath);
        Assert.Equal(5, underlying.RemoveCalls().Length);

        cached.Enable();
        _ = cached.Remove(s_someFilePath);
        Assert.Equal(6, underlying.RemoveCalls().Length);

        _ = cached.Remove(s_someFilePath);
        Assert.Equal(7, underlying.RemoveCalls().Length);
    }

    [Fact]
    public void TestWriteFile()
    {
        FSMock underlying = CreateMockFS();
        CachedFS cached = CachedFS.From(underlying);

        _ = cached.WriteFile(s_someFile, "new content");
        Assert.Single(underlying.WriteFileCalls());

        _ = cached.WriteFile(s_someFile, "another content");
        Assert.Equal(2, underlying.WriteFileCalls().Length);

        cached.ClearCache();
        _ = cached.WriteFile(s_someFile, "third content");
        Assert.Equal(3, underlying.WriteFileCalls().Length);

        FSMock.WriteFileCall call = underlying.WriteFileCalls()[2];
        Assert.Equal("/some/path/file.txt", call.Path.AsString());
        Assert.Equal("third content", call.Data);

        cached.DisableAndClearCache();
        _ = cached.WriteFile(s_someFile, "fourth content");
        Assert.Equal(4, underlying.WriteFileCalls().Length);

        _ = cached.WriteFile(s_someFile, "fifth content");
        Assert.Equal(5, underlying.WriteFileCalls().Length);

        cached.Enable();
        _ = cached.WriteFile(s_someFile, "sixth content");
        Assert.Equal(6, underlying.WriteFileCalls().Length);

        _ = cached.WriteFile(s_someFile, "seventh content");
        Assert.Equal(7, underlying.WriteFileCalls().Length);
    }
}

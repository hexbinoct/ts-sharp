// Ported from TypeScript v7.1.2: tsc/internal/tspath/untitled_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.TsPath;

// Go: package tspath_test (external test package), so everything is qualified.
public class UntitledTests
{
    [Fact]
    public void TestUntitledPathHandling()
    {
        // Test that untitled paths are treated as rooted
        const string untitledPath = "^/untitled/ts-nul-authority/Untitled-2";

        // GetEncodedRootLength should return 2 for "^/"
        int rootLength = TsPathUtil.GetEncodedRootLength(untitledPath);
        Assert.Equal(2, rootLength);

        // IsRootedDiskPath should return true
        bool isRooted = TsPathUtil.IsRootedDiskPath(untitledPath);
        Assert.True(isRooted, "IsRootedDiskPath should return true for untitled paths");

        // Rooting should not resolve untitled paths against current directory.
        RootedDirectoryPath currentDir = (RootedDirectoryPath)"/home/user/project";
        PathKey path = TsPathUtil.CaseSensitive.PathKey(TsPathUtil.ToRootedPath(untitledPath, currentDir));
        // The path should be the original untitled path
        Assert.Equal("^/untitled/ts-nul-authority/Untitled-2", (string)path);

        // Test GetNormalizedAbsolutePath doesn't resolve untitled paths
        string normalized = TsPathUtil.GetNormalizedAbsolutePath(untitledPath, currentDir);
        Assert.Equal("^/untitled/ts-nul-authority/Untitled-2", normalized);
    }

    [Theory]
    [InlineData("^/", 2, true)] // Minimal untitled path
    [InlineData("^/untitled/ts-nul-authority/test", 2, true)] // Normal untitled path
    [InlineData("^", 0, false)] // Just ^ is not rooted
    [InlineData("^x", 0, false)] // ^x is not untitled
    [InlineData("^^/", 0, false)] // ^^/ is not untitled
    [InlineData("x^/", 0, false)] // x^/ is not untitled (doesn't start with ^)
    [InlineData("^/untitled/ts-nul-authority/path/with/deeper/structure", 2, true)] // Deeper path
    public void TestUntitledPathEdgeCases(string path, int expected, bool expectedIsRooted)
    {
        int rootLength = TsPathUtil.GetEncodedRootLength(path);
        Assert.Equal(expected, rootLength);

        bool isRooted = TsPathUtil.IsRootedDiskPath(path);
        Assert.Equal(expectedIsRooted, isRooted);
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/tspath/startsWithDirectory_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.TsPath;
using Xunit;
using static TsSharp.TsPath.TsPathUtil;

namespace TsSharp.Tests.TsPath;

public class StartsWithDirectoryTests
{
    [Theory]
    [InlineData("exact match case sensitive", "/project/src/file.ts", "/project/src", CaseSensitivity.CaseSensitive, true)]
    [InlineData("exact match case insensitive", "/project/src/file.ts", "/PROJECT/SRC", CaseSensitivity.CaseInsensitive, true)]
    [InlineData("case sensitive mismatch", "/project/src/file.ts", "/PROJECT/SRC", CaseSensitivity.CaseSensitive, false)]
    [InlineData("file not in directory", "/project/lib/file.ts", "/project/src", CaseSensitivity.CaseSensitive, false)]
    [InlineData("file in subdirectory", "/project/src/components/Button.tsx", "/project/src", CaseSensitivity.CaseSensitive, true)]
    [InlineData("file in parent directory", "/project/file.ts", "/project/src", CaseSensitivity.CaseSensitive, false)]
    [InlineData("windows style separators", "C:\\project\\src\\file.ts", "C:\\project\\src", CaseSensitivity.CaseSensitive, true)]
    [InlineData("mixed separators", "/project/src/file.ts", "\\project\\src", CaseSensitivity.CaseSensitive, false)]
    [InlineData("empty directory name", "/project/src/file.ts", "", CaseSensitivity.CaseSensitive, false)]
    [InlineData("empty file name", "", "/project/src", CaseSensitivity.CaseSensitive, false)]
    [InlineData("identical paths", "/project/src", "/project/src", CaseSensitivity.CaseSensitive, false)] // File name doesn't start with directory + separator
    [InlineData("directory with trailing separator", "/project/src/file.ts", "/project/src/", CaseSensitivity.CaseSensitive, true)]
    [InlineData("unicode characters", "/project/测试/file.ts", "/project/测试", CaseSensitivity.CaseSensitive, true)]
    [InlineData("unicode case insensitive", "/project/测试/file.ts", "/PROJECT/测试", CaseSensitivity.CaseInsensitive, true)]
    public void TestStartsWithDirectory(string name, string fileName, string directoryName, CaseSensitivity caseSensitivity, bool expected)
    {
        bool result = StartsWithDirectory(fileName, directoryName, caseSensitivity);
        Assert.True(result == expected,
            $"{name}: StartsWithDirectory(\"{fileName}\", \"{directoryName}\", {caseSensitivity.String()}) = {result}, expected {expected}");
    }

    [Theory]
    [InlineData("file name shorter than directory", "/proj", "/project", CaseSensitivity.CaseSensitive, false)]
    [InlineData("file name starts with directory but no separator", "/projectsrc/file.ts", "/project", CaseSensitivity.CaseSensitive, false)]
    [InlineData("relative paths", "src/file.ts", "src", CaseSensitivity.CaseSensitive, true)]
    [InlineData("absolute vs relative", "/project/src/file.ts", "project/src", CaseSensitivity.CaseSensitive, false)]
    public void TestStartsWithDirectoryEdgeCases(string name, string fileName, string directoryName, CaseSensitivity caseSensitivity, bool expected)
    {
        bool result = StartsWithDirectory(fileName, directoryName, caseSensitivity);
        Assert.True(result == expected,
            $"{name}: StartsWithDirectory(\"{fileName}\", \"{directoryName}\", {caseSensitivity.String()}) = {result}, expected {expected}");
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/tspath/ignoredpaths_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using Xunit;
using static TsSharp.TsPath.TsPathUtil;

namespace TsSharp.Tests.TsPath;

public class IgnoredPathsTests
{
    [Theory]
    [InlineData("node_modules dot path", "/project/node_modules/.pnpm/file.ts", true)]
    [InlineData("git directory", "/project/.git/hooks/pre-commit", true)]
    [InlineData("emacs lock file", "/project/src/file.ts.#", true)]
    [InlineData("regular file path", "/project/src/file.ts", false)]
    [InlineData("node_modules without dot", "/project/node_modules/lodash/index.js", false)]
    [InlineData("empty path", "", false)]
    [InlineData("path with multiple ignored patterns", "/project/node_modules/.pnpm/.git/.#file.ts", true)]
    [InlineData("case sensitive test", "/project/NODE_MODULES/.PNPM/file.ts", false)] // Should be case sensitive
    [InlineData("path with ignored pattern in middle", "/project/src/node_modules/.pnpm/dist/file.js", true)]
    [InlineData("path with ignored pattern at end", "/project/src/file.ts.#", true)]
    public void TestContainsIgnoredPath(string name, string path, bool expected)
    {
        bool result = ContainsIgnoredPathInternal(path);
        Assert.True(result == expected, $"{name}: ContainsIgnoredPath(\"{path}\") = {result}, expected {expected}");
    }

    [Fact]
    public void TestIgnoredPathsPatterns()
    {
        // Test that all expected patterns are present
        string[] expectedPatterns = ["/node_modules/.", "/.git", ".#"];

        foreach (string pattern in expectedPatterns)
        {
            string testPath = "/test" + pattern + "/file.ts";
            Assert.True(ContainsIgnoredPathInternal(testPath), $"Expected pattern '{pattern}' to be detected in path '{testPath}'");
        }
    }

    [Theory]
    [InlineData("pattern at start", "/node_modules./file.ts", false)] // Pattern is "/node_modules/." not "/node_modules."
    [InlineData("pattern at end", "/project/file.ts.#", true)]
    [InlineData("multiple occurrences", "/project/.git/node_modules./.git/file.ts", true)]
    [InlineData("no slashes", "node_modules.file.ts", false)]
    [InlineData("single slash", "/file.ts", false)]
    public void TestIgnoredPathsEdgeCases(string name, string path, bool expected)
    {
        bool result = ContainsIgnoredPathInternal(path);
        Assert.True(result == expected, $"{name}: ContainsIgnoredPath(\"{path}\") = {result}, expected {expected}");
    }
}

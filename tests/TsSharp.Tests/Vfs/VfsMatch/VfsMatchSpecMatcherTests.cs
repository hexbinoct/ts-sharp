// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/vfsmatch_test.go (SpecMatcher, internals, edge cases)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using Xunit;
using static TsSharp.Vfs.VfsMatch.VfsMatchUtil;

namespace TsSharp.Tests.Vfs.VfsMatchTests;

// TestSpecMatcher tests the SpecMatcher API
public class TestSpecMatcher
{
    private sealed record Case(string Name, string[] Specs, string BasePath, Usage Usage, CaseSensitivity CaseSensitivity, string[] MatchingPaths, string[] NonMatchingPaths);

    private static readonly Case[] s_cases =
    [
        new("simple wildcard", ["*.ts"], "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/b.ts", "/project/foo.ts"], ["/project/a.js", "/project/sub/a.ts"]),
        new("recursive wildcard", ["**/*.ts"], "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/sub/a.ts", "/project/sub/deep/a.ts"], ["/project/a.js"]),
        new("exclude pattern", ["node_modules"], "/project", Usage.UsageExclude, CaseSensitivity.CaseSensitive,
            ["/project/node_modules/foo"], ["/project/node_modules", "/project/src"]),
        new("case insensitive", ["*.ts"], "/project", Usage.UsageFiles, CaseSensitivity.CaseInsensitive,
            ["/project/A.TS", "/project/B.Ts"], ["/project/a.js"]),
        new("multiple specs", ["*.ts", "*.tsx"], "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/b.tsx"], ["/project/a.js"]),
    ];

    public static TheoryData<string> Cases()
    {
        TheoryData<string> data = [];
        foreach (Case c in s_cases)
        {
            data.Add(c.Name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name)
    {
        Case tc = Array.Find(s_cases, c => c.Name == name)!;
        SpecMatcher? matcher = NewSpecMatcher<string>(tc.Specs, (RootedDirectoryPath)tc.BasePath, tc.Usage, tc.CaseSensitivity);
        Assert.True(matcher is not null, "matcher should not be nil");
        foreach (string path in tc.MatchingPaths)
        {
            Assert.True(matcher.MatchString(path), "should match: " + path);
        }
        foreach (string path in tc.NonMatchingPaths)
        {
            Assert.False(matcher.MatchString(path), "should not match: " + path);
        }
    }
}

public class TestSpecMatcher_MatchString
{
    public static TheoryData<string, string[], string, Usage, CaseSensitivity, string[], bool[]> Cases => new()
    {
        { "simple wildcard files", ["*.ts"], "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/sub/a.ts", "/project/a.js"], [true, false, false] },
        { "recursive wildcard files", ["**/*.ts"], "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/sub/a.ts", "/project/a.js"], [true, true, false] },
        { "exclude pattern matches prefix", ["node_modules"], "/project", Usage.UsageExclude, CaseSensitivity.CaseSensitive,
            ["/project/node_modules", "/project/node_modules/foo", "/project/src"], [false, true, false] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name, string[] specs, string basePath, Usage usage, CaseSensitivity caseSensitivity, string[] paths, bool[] expected)
    {
        _ = name;
        Assert.Equal(paths.Length, expected.Length);
        SpecMatcher? m = NewSpecMatcher<string>(specs, (RootedDirectoryPath)basePath, usage, caseSensitivity);
        Assert.NotNull(m);
        for (int i = 0; i < paths.Length; i++)
        {
            Assert.True(m.MatchString(paths[i]) == expected[i], "path: " + paths[i]);
        }
    }
}

public class TestSingleSpecMatcher_MatchString
{
    public static TheoryData<string, string, string, Usage, CaseSensitivity, string[], bool[]> Cases => new()
    {
        { "single spec wildcard", "*.ts", "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/sub/a.ts", "/project/a.js"], [true, false, false] },
        { "single spec trailing starstar exclude allowed", "**", "/project", Usage.UsageExclude, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/sub/a.ts"], [true, true] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name, string spec, string basePath, Usage usage, CaseSensitivity caseSensitivity, string[] paths, bool[] expected)
    {
        _ = name;
        Assert.Equal(paths.Length, expected.Length);
        SpecMatcher? m = NewSpecMatcher<string>([spec], (RootedDirectoryPath)basePath, usage, caseSensitivity);
        Assert.NotNull(m);
        for (int i = 0; i < paths.Length; i++)
        {
            Assert.True(m.MatchString(paths[i]) == expected[i], "path: " + paths[i]);
        }
    }
}

public class TestSpecMatchers_MatchIndex
{
    public static TheoryData<string, string[], string, Usage, CaseSensitivity, string[], int[]> Cases => new()
    {
        { "index lookup prefers first match", ["*.ts", "*.tsx"], "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive,
            ["/project/a.ts", "/project/a.tsx", "/project/a.js"], [0, 1, -1] },
        { "exclude index lookup", ["node_modules", "bower_components"], "/project", Usage.UsageExclude, CaseSensitivity.CaseSensitive,
            ["/project/node_modules", "/project/node_modules/foo", "/project/bower_components", "/project/bower_components/bar", "/project/src"], [-1, 0, -1, 1, -1] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name, string[] specs, string basePath, Usage usage, CaseSensitivity caseSensitivity, string[] paths, int[] expected)
    {
        _ = name;
        Assert.Equal(paths.Length, expected.Length);
        SpecMatcher? m = NewSpecMatcher<string>(specs, (RootedDirectoryPath)basePath, usage, caseSensitivity);
        Assert.NotNull(m);
        for (int i = 0; i < paths.Length; i++)
        {
            Assert.True(m.MatchIndex(paths[i]) == expected[i], "path: " + paths[i]);
        }
    }
}

public class TestSingleSpecMatcher
{
    public static TheoryData<string, string, string, Usage, CaseSensitivity, bool, string[], string[]> Cases => new()
    {
        { "simple spec", "*.ts", "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive, false, ["/project/a.ts"], ["/project/a.js"] },
        { "trailing ** non-exclude returns nil", "**", "/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive, true, [], [] },
        { "trailing ** exclude works", "**", "/project", Usage.UsageExclude, CaseSensitivity.CaseSensitive, false, ["/project/anything", "/project/deep/path"], [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Run(string name, string spec, string basePath, Usage usage, CaseSensitivity caseSensitivity, bool expectNil, string[] matchingPaths, string[] nonMatchingPaths)
    {
        _ = name;
        SpecMatcher? matcher = NewSpecMatcher<string>([spec], (RootedDirectoryPath)basePath, usage, caseSensitivity);
        if (expectNil)
        {
            Assert.True(matcher is null, "should be nil");
            return;
        }
        Assert.True(matcher is not null, "matcher should not be nil");
        foreach (string path in matchingPaths)
        {
            Assert.True(matcher.MatchString(path), "should match: " + path);
        }
        foreach (string path in nonMatchingPaths)
        {
            Assert.False(matcher.MatchString(path), "should not match: " + path);
        }
    }
}

public class TestSpecMatchers
{
    [Fact]
    public void MultipleSpecsReturnCorrectIndex()
    {
        SpecMatcher? matchers = NewSpecMatcher<string>(["*.ts", "*.tsx", "*.js"], (RootedDirectoryPath)"/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        Assert.True(matchers is not null, "matchers should not be nil");
        Dictionary<string, int> pathToIndex = new()
        {
            ["/project/a.ts"] = 0,
            ["/project/b.tsx"] = 1,
            ["/project/c.js"] = 2,
            ["/project/d.css"] = -1, // no match
        };
        foreach ((string path, int expectedIndex) in pathToIndex)
        {
            Assert.True(matchers.MatchIndex(path) == expectedIndex, "path: " + path);
        }
    }

    [Fact]
    public void EmptySpecsReturnsNil()
    {
        SpecMatcher? matchers = NewSpecMatcher<string>([], (RootedDirectoryPath)"/project", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        Assert.True(matchers is null, "should be nil");
    }
}

// TestGlobPatternInternals tests internal glob pattern matching logic
// to ensure edge cases are covered that may not be hit by ReadDirectory tests
public class TestGlobPatternInternals
{
    private static (string part, int offset, bool ok) Next(string prefix, string suffix, int offset)
    {
        bool ok = NextPathPartParts(prefix, suffix, offset, out ReadOnlySpan<char> part, out int nextOffset);
        return (part.ToString(), nextOffset, ok);
    }

    [Fact]
    public void NextPathPartHandlesConsecutiveSlashes()
    {
        // Test path with consecutive slashes
        string path = "/dev//foo///bar";

        // First call - returns empty for root
        (string part, int offset, bool ok) = Next(path, "", 0);
        Assert.True(ok);
        Assert.Equal("", part);
        Assert.Equal(1, offset);

        // Second call - should skip consecutive slashes after /dev
        (part, offset, ok) = Next(path, "", 1);
        Assert.True(ok);
        Assert.Equal("dev", part);

        // Third call - should skip the double slashes before foo
        (part, offset, ok) = Next(path, "", offset);
        Assert.True(ok);
        Assert.Equal("foo", part);

        // Fourth call - should skip the triple slashes before bar
        (part, _, ok) = Next(path, "", offset);
        Assert.True(ok);
        Assert.Equal("bar", part);
    }

    [Fact]
    public void NextPathPartHandlesPathEndingWithSlashes()
    {
        string path = "/dev/";

        // Skip to after "dev"
        (_, int offset, bool ok) = Next(path, "", 0); // root
        Assert.True(ok);
        (_, offset, ok) = Next(path, "", offset); // dev
        Assert.True(ok);
        // Now at trailing slash, should return not ok
        (_, _, ok) = Next(path, "", offset);
        Assert.False(ok);
    }

    [Fact]
    public void NextPathPartPartsHandlesEmptyPrefix()
    {
        string path = "/dev//foo";

        (string part, int offset, bool ok) = Next("", path, 0);
        Assert.True(ok);
        Assert.Equal("", part);
        Assert.Equal(1, offset);

        (part, offset, ok) = Next("", path, offset);
        Assert.True(ok);
        Assert.Equal("dev", part);

        (part, _, ok) = Next("", path, offset);
        Assert.True(ok);
        Assert.Equal("foo", part);
    }

    [Fact]
    public void NextPathPartPartsReturnsNotOkWhenOnlySlashesRemain()
    {
        string prefix = "/dev/";
        string suffix = "foo";

        (_, int offset, bool ok) = Next(prefix, suffix, 0); // root
        Assert.True(ok);

        (string part, int offset2, bool ok2) = Next(prefix, suffix, offset); // dev
        Assert.True(ok2);
        Assert.Equal("dev", part);

        (part, offset2, ok2) = Next(prefix, suffix, offset2); // foo
        Assert.True(ok2);
        Assert.Equal("foo", part);
        Assert.Equal(prefix.Length + suffix.Length, offset2);

        (_, _, ok2) = Next(prefix, suffix, offset2);
        Assert.False(ok2);
    }

    [Fact]
    public void NextPathPartPartsParsesFromSuffixRegion()
    {
        string prefix = "/";
        string suffix = "a";

        (string part, int offset, bool ok) = Next(prefix, suffix, 0); // root
        Assert.True(ok);
        Assert.Equal("", part);
        Assert.Equal(1, offset);

        (part, _, ok) = Next(prefix, suffix, offset);
        Assert.True(ok);
        Assert.Equal("a", part);
    }

    [Fact]
    public void QuestionMarkSegmentAtEndOfString()
    {
        // Create pattern with question mark that should fail when string is exhausted
        (GlobPattern p, bool ok) = CompileGlobPattern("a?", (RootedDirectoryPath)"/", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        Assert.True(ok);

        // Should match "ab"
        Assert.True(p.Matches("/ab"));

        // Should NOT match "a" (question mark requires a character)
        Assert.False(p.Matches("/a"));
    }

    [Fact]
    public void StarSegmentWithComplexPattern()
    {
        // Pattern like "a*b*c" requires backtracking in star matching
        (GlobPattern p, bool ok) = CompileGlobPattern("a*b*c", (RootedDirectoryPath)"/", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        Assert.True(ok);

        Assert.True(p.Matches("/abc"));
        Assert.True(p.Matches("/aXbYc"));
        Assert.True(p.Matches("/aXXXbYYYc"));
        // Should NOT match "aXbY" (no trailing c)
        Assert.False(p.Matches("/aXbY"));
    }

    [Fact]
    public void LiteralComponentWithPackageFolderInInclude()
    {
        // When a literal include path goes through a package folder,
        // the skipPackageFolders flag on literal components should not block it
        // because literal components in includes don't have skipPackageFolders=true
        IFS host = VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive, "/dev/node_modules/pkg/index.ts");

        // Explicit literal path should work
        RootedFilePath[] got = MatchFileNames<string>((RootedDirectoryPath)"/dev", [".ts"], null,
            ["node_modules/pkg/index.ts"], UnlimitedDepth, host);
        Assert.Contains((RootedFilePath)"/dev/node_modules/pkg/index.ts", got);
    }
}

// TestMatchSegmentsEdgeCases tests edge cases in the matchSegments function
public class TestMatchSegmentsEdgeCases
{
    private static GlobPattern Compile(string spec)
    {
        (GlobPattern p, bool ok) = CompileGlobPattern(spec, (RootedDirectoryPath)"/", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        Assert.True(ok);
        return p;
    }

    [Fact]
    public void QuestionMarkBeforeSlashInString()
    {
        // This tests the case where question mark encounters a slash character
        // which should fail since ? doesn't match /
        GlobPattern p = Compile("a?b");

        Assert.True(p.Matches("/aXb")); // X matches ?
        Assert.False(p.Matches("/ab")); // nothing to match ?
        Assert.False(p.Matches("/aXYb")); // XY is too many chars for ?
    }

    [Fact]
    public void StarWithNoTrailingContent()
    {
        // Test that star can match to end of string
        GlobPattern p = Compile("a*");

        Assert.True(p.Matches("/a"));
        Assert.True(p.Matches("/abc"));
        Assert.True(p.Matches("/aXYZ"));
    }

    [Fact]
    public void MultipleStarsInPattern()
    {
        // Test patterns with multiple stars that require backtracking
        GlobPattern p = Compile("*a*");

        Assert.True(p.Matches("/a"));
        Assert.True(p.Matches("/Xa"));
        Assert.True(p.Matches("/aX"));
        Assert.True(p.Matches("/XaY"));
        Assert.False(p.Matches("/XYZ")); // no 'a'
    }

    [Fact]
    public void MultipleStarsRequiringBacktracking()
    {
        // These patterns require proper backtracking to match correctly.
        // A naive greedy algorithm would fail on these.

        // Pattern: *a*a - must find two 'a' characters
        GlobPattern p1 = Compile("*a*a");
        Assert.True(p1.Matches("/aa")); // minimal: first * matches "", second * matches ""
        Assert.True(p1.Matches("/Xaa")); // first * matches "X"
        Assert.True(p1.Matches("/aXa")); // second * matches "X"
        Assert.True(p1.Matches("/XaYa")); // both * match chars
        Assert.True(p1.Matches("/aaaa")); // multiple a's
        Assert.False(p1.Matches("/a")); // only one 'a'
        Assert.False(p1.Matches("/Xa")); // only one 'a'
        Assert.False(p1.Matches("/aX")); // only one 'a', doesn't end with 'a'
        Assert.False(p1.Matches("/XaYaZ")); // doesn't end with 'a'

        // Pattern: *a*b*c - must find a, then b, then c in order
        GlobPattern p2 = Compile("*a*b*c");
        Assert.True(p2.Matches("/abc")); // minimal
        Assert.True(p2.Matches("/XaYbZc")); // chars between
        Assert.True(p2.Matches("/aXbYc")); // chars between
        Assert.True(p2.Matches("/aaabbbccc")); // repeated chars
        Assert.False(p2.Matches("/ab")); // missing c
        Assert.False(p2.Matches("/ac")); // missing b
        Assert.False(p2.Matches("/cba")); // wrong order
        Assert.False(p2.Matches("/abcX")); // doesn't end with c

        // Pattern: *a*a*a - must find three 'a' characters
        GlobPattern p3 = Compile("*a*a*a");
        Assert.True(p3.Matches("/aaa"));
        Assert.True(p3.Matches("/aXaYa"));
        Assert.True(p3.Matches("/XaYaZa"));
        Assert.False(p3.Matches("/aa")); // only two 'a's
        Assert.False(p3.Matches("/aaX")); // doesn't end with 'a'

        // Pattern: a*b*a - starts with a, ends with a, has b in middle
        GlobPattern p4 = Compile("a*b*a");
        Assert.True(p4.Matches("/aba"));
        Assert.True(p4.Matches("/aXbYa"));
        Assert.True(p4.Matches("/abba")); // b appears, ends with a
        Assert.False(p4.Matches("/ab")); // doesn't end with a
        Assert.False(p4.Matches("/aba ")); // trailing space
        Assert.False(p4.Matches("/Xaba")); // doesn't start with a (hidden file rule may affect)
    }

    [Fact]
    public void PathologicalPatternPerformance()
    {
        // This pattern could cause exponential backtracking in naive implementations.
        // Pattern: *a*a*a*a*b against "aaaaaaaaaaaaaaaa" (no b)
        // Should return false quickly, not hang.
        GlobPattern p = Compile("*a*a*a*a*b");

        // These should complete quickly (not hang)
        Assert.False(p.Matches("/aaaaaaaaaaaaaaaa")); // no 'b' at end
        Assert.False(p.Matches("/aaaaaaaaaaaaaaaaX")); // ends with X not b
        Assert.True(p.Matches("/aaaab")); // minimal match
        Assert.True(p.Matches("/XaYaZaWab")); // complex match
    }

    [Fact]
    public void LiteralSegmentNotMatching()
    {
        // Test literal segment that's longer than remaining string
        GlobPattern p = Compile("abcdefgh.ts");

        Assert.False(p.Matches("/abc.ts")); // different literal
        Assert.True(p.Matches("/abcdefgh.ts")); // exact match
    }

    [Fact]
    public void QuestionMarkMatchesMultiByteUnicodeRune()
    {
        // ? should match one full Unicode codepoint, not one byte (or one UTF-16 unit).
        // 'é' is 2 bytes in UTF-8, '🎉' is 4 bytes, '中' is 3 bytes.
        GlobPattern p1 = Compile("?.ts");

        Assert.True(p1.Matches("/a.ts")); // single ASCII char
        Assert.True(p1.Matches("/é.ts")); // 2-byte rune
        Assert.True(p1.Matches("/中.ts")); // 3-byte rune
        Assert.True(p1.Matches("/🎉.ts")); // 4-byte rune (surrogate pair in UTF-16)
        Assert.False(p1.Matches("/.ts")); // empty - no char for ? to match
        Assert.False(p1.Matches("/ab.ts")); // two chars

        // Two question marks should match exactly two runes
        GlobPattern p2 = Compile("??.ts");

        Assert.True(p2.Matches("/ab.ts")); // two ASCII chars
        Assert.True(p2.Matches("/é中.ts")); // two multi-byte runes
        Assert.True(p2.Matches("/🎉é.ts")); // 4-byte + 2-byte runes
        Assert.False(p2.Matches("/a.ts")); // only one char
        Assert.False(p2.Matches("/abc.ts")); // three chars
    }

    [Fact]
    public void StarMatchesMultiByteUnicodeRunesCorrectly()
    {
        // * should advance by full runes during backtracking.

        // Pattern: *é.ts - anything ending in é.ts
        GlobPattern p = Compile("*é.ts");

        Assert.True(p.Matches("/é.ts"));
        Assert.True(p.Matches("/café.ts"));
        Assert.False(p.Matches("/cafe.ts")); // 'e' != 'é'

        // Pattern: *🎉* - contains 🎉 somewhere
        GlobPattern p2 = Compile("*🎉*");

        Assert.True(p2.Matches("/🎉"));
        Assert.True(p2.Matches("/a🎉b"));
        Assert.False(p2.Matches("/abc"));
    }
}

// TestReadDirectoryConsecutiveSlashes tests handling of paths with consecutive slashes
public class TestReadDirectoryConsecutiveSlashes
{
    [Fact]
    public void Run()
    {
        IFS host = VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive, "/dev/a.ts", "/dev/x/b.ts");

        // The matchFilesNoRegex function normalizes paths, but we can test internal handling
        RootedFilePath[] got = MatchFileNames<string>((RootedDirectoryPath)"/dev", [".ts"], null, ["**/*.ts"], UnlimitedDepth, host);
        Assert.True(got.Length >= 2, "should find files");
        Assert.Contains((RootedFilePath)"/dev/a.ts", got);
        Assert.Contains((RootedFilePath)"/dev/x/b.ts", got);
    }
}

// TestGlobPatternLiteralWithPackageFolders tests literal component behavior with package folders
public class TestGlobPatternLiteralWithPackageFolders
{
    [Fact]
    public void WildcardSkipsPackageFolders()
    {
        // Wildcard patterns should skip node_modules
        IFS host = VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive, "/dev/a.ts", "/dev/node_modules/b.ts");

        RootedFilePath[] got = MatchFileNames<string>((RootedDirectoryPath)"/dev", [".ts"], null, ["*/*.ts"], UnlimitedDepth, host);
        Assert.DoesNotContain((RootedFilePath)"/dev/node_modules/b.ts", got);
    }

    [Fact]
    public void ExplicitLiteralIncludesPackageFolder()
    {
        // Explicit literal paths should include package folders
        IFS host = VfsMatchTestHosts.Map(CaseSensitivity.CaseInsensitive, "/dev/node_modules/b.ts");

        RootedFilePath[] got = MatchFileNames<string>((RootedDirectoryPath)"/dev", [".ts"], null, ["node_modules/b.ts"], UnlimitedDepth, host);
        Assert.Contains((RootedFilePath)"/dev/node_modules/b.ts", got);
    }
}

// TestGetBasePathsCaseSensitivity verifies that getBasePaths uses the correct
// case-sensitivity when deduplicating base paths. On a case-sensitive file system,
// paths that differ only by case (e.g., "/Dev/src" and "/dev/src") are distinct
// and should not be deduplicated.
public class TestGetBasePathsCaseSensitivity
{
    [Fact]
    public void CaseSensitiveDoesNotDedupDifferentlyCasedPaths()
    {
        // On a case-sensitive file system, /root/src/Dev and /root/src/dev are distinct directories.
        // When they're both included as base paths, they should not be deduplicated.
        // Use include patterns that point to directories outside the root path so the root
        // path doesn't subsume them via containsPath.
        List<RootedDirectoryPath> basePaths = GetBasePaths<string>((RootedDirectoryPath)"/root", ["../Other/**/*.ts", "../other/**/*.ts"], CaseSensitivity.CaseSensitive);
        // Both /Other and /other should appear because they differ by case on a case-sensitive FS.
        Assert.Contains((RootedDirectoryPath)"/Other", basePaths);
        Assert.Contains((RootedDirectoryPath)"/other", basePaths);
    }

    [Fact]
    public void CaseInsensitiveDedupsDifferentlyCasedPaths()
    {
        // On a case-insensitive file system, /Other and /other refer to the same directory;
        // only one should appear.
        List<RootedDirectoryPath> basePaths = GetBasePaths<string>((RootedDirectoryPath)"/root", ["../Other/**/*.ts", "../other/**/*.ts"], CaseSensitivity.CaseInsensitive);
        int count = 0;
        foreach (RootedDirectoryPath bp in basePaths)
        {
            if (bp == (RootedDirectoryPath)"/Other" || bp == (RootedDirectoryPath)"/other")
            {
                count++;
            }
        }
        Assert.True(count <= 1, "expected at most one of /Other or /other in base paths");
    }
}

// C#-only: pins the UTF-16/UTF-8 equivalence argued in VfsMatch.cs (EqualFoldSameUtf8Length) and the stringer.
public class TestVfsMatchUtf16Parity
{
    [Fact]
    public void KelvinSignDoesNotFoldIntoByteSlicedLiteral()
    {
        // Go: "*k.ts" with case-insensitive matching compares the last 4 bytes of "\u212A.ts" (5 bytes) against
        // "k.ts", which slices the 3-byte KELVIN SIGN; the match fails. A plain UTF-16 EqualFold would succeed.
        (GlobPattern p, bool ok) = CompileGlobPattern("*k.ts", (RootedDirectoryPath)"/", Usage.UsageFiles, CaseSensitivity.CaseInsensitive);
        Assert.True(ok);
        Assert.False(p.Matches("/\u212A.ts"));
        Assert.True(p.Matches("/K.ts"));
        // Go: a literal component is compared whole with strings.EqualFold, so KELVIN SIGN matches "k" there.
        (GlobPattern lit, bool ok2) = CompileGlobPattern("k.ts", (RootedDirectoryPath)"/", Usage.UsageFiles, CaseSensitivity.CaseInsensitive);
        Assert.True(ok2);
        Assert.True(lit.Matches("/\u212A.ts"));
    }

    [Fact]
    public void PackageFolderNeedsSameUtf8Length()
    {
        Assert.True(IsPackageFolder("NODE_MODULES"));
        Assert.False(IsPackageFolder("node_module\u017F")); // LATIN SMALL LETTER LONG S folds to 's' but is 2 bytes
    }

    [Fact]
    public void UsageString()
    {
        Assert.Equal("Files", Usage.UsageFiles.String());
        Assert.Equal("Directories", Usage.UsageDirectories.String());
        Assert.Equal("Exclude", Usage.UsageExclude.String());
        Assert.Equal("ContentMapperInclude", Usage.UsageContentMapperInclude.String());
        Assert.Equal("Usage(4)", ((Usage)4).String());
        Assert.Equal("Usage(-1)", ((Usage)(-1)).String());
    }

    [Fact]
    public void PathPatternInputs()
    {
        IFS host = VfsMatchTestHosts.Map(CaseSensitivity.CaseSensitive, "/dev/a.ts", "/dev/b.ts");
        RootedFilePath[] got = ReadDirectory<PathPattern>(host, (RootedDirectoryPath)"/dev", [".ts"], [(PathPattern)"b.ts"], [(PathPattern)"*.ts"], UnlimitedDepth);
        Assert.Equal([(RootedFilePath)"/dev/a.ts"], got);
        RootedFilePath[] single = ReadDirectorySingleThreaded<PathPattern>(host, (RootedDirectoryPath)"/dev", [".ts"], [(PathPattern)"b.ts"], [(PathPattern)"*.ts"], UnlimitedDepth);
        Assert.Equal(got, single);
        SpecMatcher? m = NewSpecMatcher<PathPattern>([(PathPattern)"*.ts"], (RootedDirectoryPath)"/dev", Usage.UsageFiles, CaseSensitivity.CaseSensitive);
        Assert.NotNull(m);
        Assert.True(m.MatchFileName((RootedFilePath)"/dev/a.ts"));
        Assert.Equal(0, m.MatchFileNameIndex((RootedFilePath)"/dev/a.ts"));
        Assert.Equal(-1, m.MatchFileNameIndex((RootedFilePath)"/dev/a.js"));
    }
}

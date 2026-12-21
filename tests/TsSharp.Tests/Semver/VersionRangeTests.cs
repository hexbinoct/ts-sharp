// Ported from TypeScript v7.1.2: tsc/internal/semver/version_range_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.Semver;
using Xunit;
using static TsSharp.Semver.SemverUtil;

namespace TsSharp.Tests.Semver;

public partial class VersionRangeTests
{
    [Fact]
    public void TestWildcardsHaveSameString()
    {
        string[] majorWildcardStrings =
        [
            "",
            "*",
            "*.*",
            "*.*.*",
            "x",
            "x.x",
            "x.x.x",
            "X",
            "X.X",
            "X.X.X",
        ];

        string[] minorWildcardStrings =
        [
            "1",
            "1.*",
            "1.*.*",
            "1.x",
            "1.x.x",
            "1.X",
            "1.X.X",
        ];

        string[] patchWildcardStrings =
        [
            "1.2",
            "1.2.*",
            "1.2.x",
            "1.2.X",
        ];

        string[] mixedCaseWildcardStrings =
        [
            "x",
            "X",
            "*",
            "x.X.x",
            "X.x.*",
        ];

        AssertAllVersionRangesHaveIdenticalStrings("majorWildcardStrings", majorWildcardStrings);
        AssertAllVersionRangesHaveIdenticalStrings("minorWildcardStrings", minorWildcardStrings);
        AssertAllVersionRangesHaveIdenticalStrings("patchWildcardStrings", patchWildcardStrings);
        AssertAllVersionRangesHaveIdenticalStrings("mixedCaseWildcardStrings", mixedCaseWildcardStrings);
    }

    private static void AssertAllVersionRangesHaveIdenticalStrings(string name, string[] strs)
    {
        foreach (string s1 in strs)
        {
            foreach (string s2 in strs)
            {
                var (v1, ok1) = TryParseVersionRange(s1);
                Assert.True(ok1, $"{name}: {s1} == {s2}");
                var (v2, ok2) = TryParseVersionRange(s2);
                Assert.True(ok2, $"{name}: {s1} == {s2}");
                Assert.Equal(v1.ToString(), v2.ToString());
            }
        }
    }

    private sealed record TestGoodBad(string[] Good, string[] Bad);

    [Fact]
    public void TestVersionRanges()
    {
        AssertRangesGoodBad("1", new TestGoodBad(
            Good: ["1.0.0", "1.9.9", "1.0.0-pre", "1.0.0+build"],
            Bad: ["0.0.0", "2.0.0", "0.0.0-pre", "0.0.0+build"]));
        AssertRangesGoodBad("1.2", new TestGoodBad(
            Good: ["1.2.0", "1.2.9", "1.2.0-pre", "1.2.0+build"],
            Bad: ["1.1.0", "1.3.0", "1.1.0-pre", "1.1.0+build"]));

        AssertRangesGoodBad("1.2.3", new TestGoodBad(
            Good: ["1.2.3", "1.2.3+build"],
            Bad: ["1.2.2", "1.2.4", "1.2.2-pre", "1.2.2+build", "1.2.3-pre"]));

        AssertRangesGoodBad("1.2.3-pre", new TestGoodBad(
            Good: ["1.2.3-pre", "1.2.3-pre+build.stuff"],
            Bad: ["1.2.3", "1.2.3-pre.0", "1.2.3-pre.9", "1.2.3-pre.0+build", "1.2.3-pre.9+build", "1.2.3+build", "1.2.4"]));

        AssertRangesGoodBad("<3.8.0", new TestGoodBad(
            Good: ["3.6", "3.7"],
            Bad: ["3.8", "3.9", "4.0"]));

        AssertRangesGoodBad("<=3.8.0", new TestGoodBad(
            Good: ["3.6", "3.7", "3.8"],
            Bad: ["3.9", "4.0"]));
        AssertRangesGoodBad(">3.8.0", new TestGoodBad(
            Good: ["3.9", "4.0"],
            Bad: ["3.6", "3.7", "3.8"]));
        AssertRangesGoodBad(">=3.8.0", new TestGoodBad(
            Good: ["3.8", "3.9", "4.0"],
            Bad: ["3.6", "3.7"]));

        AssertRangesGoodBad("<3.8.0-0", new TestGoodBad(
            Good: ["3.6", "3.7"],
            Bad: ["3.8", "3.9", "4.0"]));

        AssertRangesGoodBad("<=3.8.0-0", new TestGoodBad(
            Good: ["3.6", "3.7"],
            Bad: ["3.8", "3.9", "4.0"]));

        // Big numbers in prerelease strings.
        string lotsaOnes = new('1', 320);
        AssertRangesGoodBad(">=1.2.3-1" + lotsaOnes, new TestGoodBad(
            Good: ["1.2.3-1" + lotsaOnes, "1.2.3-11" + lotsaOnes + ".1", "1.2.3-1" + lotsaOnes + ".1+build"],
            Bad: ["1.2.3-" + lotsaOnes + ".1+build"]));
    }

    private static void AssertRangesGoodBad(string versionRangeString, TestGoodBad tests)
    {
        var (versionRange, ok) = TryParseVersionRange(versionRangeString);
        Assert.True(ok, versionRangeString);
        foreach (string good in tests.Good)
        {
            var (v, err) = TryParseVersion(good);
            Assert.Null(err);
            Assert.True(versionRange.Test(v), $"{good} should be matched by range {versionRangeString}");
        }

        foreach (string bad in tests.Bad)
        {
            var (v, err) = TryParseVersion(bad);
            Assert.Null(err);
            Assert.False(versionRange.Test(v), $"{bad} should not be matched by range {versionRangeString}");
        }
    }

    // The range-on-version tables (comparators, conjunctions, disjunctions, hyphens, tildes, carets) are in
    // VersionRangeTests.Tables.cs.

    private static void AssertRangeTest(string name, string rangeText, string versionText, bool inRange)
    {
        string testName = $"{name} (version {versionText} in range {rangeText}) == {(inRange ? "true" : "false")}";
        var (versionRange, ok) = TryParseVersionRange(rangeText);
        Assert.True(ok, testName);
        var (version, err) = TryParseVersion(versionText);
        Assert.Null(err);
        Assert.True(versionRange.Test(version) == inRange, testName);
    }
}

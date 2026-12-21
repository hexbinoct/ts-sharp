// Ported from TypeScript v7.1.2: tsc/internal/semver/version_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Semver;
using Xunit;
using static TsSharp.Semver.SemverUtil;
using Version = TsSharp.Semver.Version;

namespace TsSharp.Tests.Semver;

public class VersionTests
{
    private static readonly (string input, Version output)[] s_tryParseSemverTests =
    [
        ("1.2.3-pre.4+build.5", new Version(1, 2, 3, prerelease: ["pre", "4"], build: ["build", "5"])),
        ("1.2.3-pre.4", new Version(1, 2, 3, prerelease: ["pre", "4"])),
        ("1.2.3+build.4", new Version(1, 2, 3, build: ["build", "4"])),
        ("1.2.3", new Version(1, 2, 3)),
    ];

    public static TheoryData<int> TryParseSemverIndices => Indices(s_tryParseSemverTests.Length);

    [Theory]
    [MemberData(nameof(TryParseSemverIndices))]
    public void TestTryParseSemver(int index)
    {
        var (input, output) = s_tryParseSemverTests[index];
        var (v, err) = TryParseVersion(input);
        Assert.Null(err);
        AssertVersion(v, output);
    }

    private static readonly (Version input, string output)[] s_versionStringTests =
    [
        (new Version(1, 2, 3, prerelease: ["pre", "4"], build: ["build", "5"]), "1.2.3-pre.4+build.5"),
        (new Version(1, 2, 3, prerelease: ["pre", "4"], build: ["build"]), "1.2.3-pre.4+build"),
        (new Version(1, 2, 3, build: ["build"]), "1.2.3+build"),
        (new Version(1, 2, 3, prerelease: ["pre", "4"]), "1.2.3-pre.4"),
        (new Version(1, 2, 3, build: ["build", "4"]), "1.2.3+build.4"),
        (new Version(1, 2, 3), "1.2.3"),
    ];

    public static TheoryData<int> VersionStringIndices => Indices(s_versionStringTests.Length);

    [Theory]
    [MemberData(nameof(VersionStringIndices))]
    public void TestVersionString(int index)
    {
        var (input, output) = s_versionStringTests[index];
        Assert.Equal(output, input.ToString());
    }

    [Theory]
    // https://semver.org/#spec-item-11
    // > Precedence is determined by the first difference when comparing each of these
    // > identifiers from left to right as follows: Major, minor, and patch versions are
    // > always compared numerically.
    [InlineData("1.0.0", "2.0.0", ComparisonLessThan)]
    [InlineData("1.0.0", "1.1.0", ComparisonLessThan)]
    [InlineData("1.0.0", "1.0.1", ComparisonLessThan)]
    [InlineData("2.0.0", "1.0.0", ComparisonGreaterThan)]
    [InlineData("1.1.0", "1.0.0", ComparisonGreaterThan)]
    [InlineData("1.0.1", "1.0.0", ComparisonGreaterThan)]
    [InlineData("1.0.0", "1.0.0", ComparisonEqualTo)]

    // https://semver.org/#spec-item-11
    // > When major, minor, and patch are equal, a pre-release version has lower
    // > precedence than a normal version.
    [InlineData("1.0.0", "1.0.0-pre", ComparisonGreaterThan)]
    [InlineData("1.0.1-pre", "1.0.0", ComparisonGreaterThan)]
    [InlineData("1.0.0-pre", "1.0.0", ComparisonLessThan)]

    // https://semver.org/#spec-item-11
    // > identifiers consisting of only digits are compared numerically
    [InlineData("1.0.0-0", "1.0.0-1", ComparisonLessThan)]
    [InlineData("1.0.0-1", "1.0.0-0", ComparisonGreaterThan)]
    [InlineData("1.0.0-2", "1.0.0-10", ComparisonLessThan)]
    [InlineData("1.0.0-10", "1.0.0-2", ComparisonGreaterThan)]
    [InlineData("1.0.0-0", "1.0.0-0", ComparisonEqualTo)]

    // https://semver.org/#spec-item-11
    // > identifiers with letters or hyphens are compared lexically in ASCII sort order.
    [InlineData("1.0.0-a", "1.0.0-b", ComparisonLessThan)]
    [InlineData("1.0.0-a-2", "1.0.0-a-10", ComparisonGreaterThan)]
    [InlineData("1.0.0-b", "1.0.0-a", ComparisonGreaterThan)]
    [InlineData("1.0.0-a", "1.0.0-a", ComparisonEqualTo)]
    [InlineData("1.0.0-A", "1.0.0-a", ComparisonLessThan)]

    // https://semver.org/#spec-item-11
    // > Numeric identifiers always have lower precedence than non-numeric identifiers.
    [InlineData("1.0.0-0", "1.0.0-alpha", ComparisonLessThan)]
    [InlineData("1.0.0-alpha", "1.0.0-0", ComparisonGreaterThan)]
    // (Go repeats {"1.0.0-0", "1.0.0-0", comparisonEqualTo} here; xUnit rejects duplicate InlineData rows, so that
    // row is kept as TestVersionCompareGoDuplicateRow below.)
    [InlineData("1.0.0-alpha", "1.0.0-alpha", ComparisonEqualTo)]

    // https://semver.org/#spec-item-11
    // > A larger set of pre-release fields has a higher precedence than a smaller set, if all
    // > of the preceding identifiers are equal.
    [InlineData("1.0.0-alpha", "1.0.0-alpha.0", ComparisonLessThan)]
    [InlineData("1.0.0-alpha.0", "1.0.0-alpha", ComparisonGreaterThan)]

    // https://semver.org/#spec-item-11
    // > Precedence for two pre-release versions with the same major, minor, and patch version
    // > MUST be determined by comparing each dot separated identifier from left to right until
    // > a difference is found [...]
    [InlineData("1.0.0-a.0.b.1", "1.0.0-a.0.b.2", ComparisonLessThan)]
    [InlineData("1.0.0-a.0.b.1", "1.0.0-b.0.a.1", ComparisonLessThan)]
    [InlineData("1.0.0-a.0.b.2", "1.0.0-a.0.b.1", ComparisonGreaterThan)]
    [InlineData("1.0.0-b.0.a.1", "1.0.0-a.0.b.1", ComparisonGreaterThan)]

    // https://semver.org/#spec-item-11
    // > Build metadata does not figure into precedence
    [InlineData("1.0.0+build", "1.0.0", ComparisonEqualTo)]
    [InlineData("1.0.0+build.stuff", "1.0.0", ComparisonEqualTo)]
    [InlineData("1.0.0", "1.0.0+build", ComparisonEqualTo)]
    [InlineData("1.0.0+build", "1.0.0+stuff", ComparisonEqualTo)]

    // https://semver.org/#spec-item-11
    // Edge cases for numeric and lexical comparison of prerelease identifiers.
    [InlineData("1.0.0-alpha.99999", "1.0.0-alpha.100000", ComparisonLessThan)]
    [InlineData("1.0.0-alpha.beta", "1.0.0-alpha.alpha", ComparisonGreaterThan)]
    public void TestVersionCompare(string v1Text, string v2Text, int want)
    {
        var (v1, err1) = TryParseVersion(v1Text);
        Assert.Null(err1);
        var (v2, err2) = TryParseVersion(v2Text);
        Assert.Null(err2);
        Assert.Equal(want, v1.Compare(v2));
    }

    [Fact]
    public void TestVersionCompareGoDuplicateRow() => TestVersionCompare("1.0.0-0", "1.0.0-0", ComparisonEqualTo);

    internal static void AssertVersion(Version a, Version b)
    {
        Assert.Equal(b.Major, a.Major);
        Assert.Equal(b.Minor, a.Minor);
        Assert.Equal(b.Patch, a.Patch);
        AssertDeepEqualSlice(b.Prerelease, a.Prerelease);
        AssertDeepEqualSlice(b.Build, a.Build);
    }

    // go-cmp DeepEqual distinguishes a nil slice from an empty one.
    private static void AssertDeepEqualSlice(string[]? expected, string[]? actual)
    {
        if (expected == null)
        {
            Assert.Null(actual);
            return;
        }
        Assert.NotNull(actual);
        Assert.Equal(expected, actual);
    }

    internal static TheoryData<int> Indices(int count)
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < count; i++)
        {
            data.Add(i);
        }
        return data;
    }
}

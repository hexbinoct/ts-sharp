// C#-only tests (no Go counterpart): edge cases where Go RE2 / strconv / strings semantics differ from .NET defaults.
// Expected values were produced by running the Go v7.1.2 semver package on the same inputs.
using System;
using TsSharp.Semver;
using Xunit;
using static TsSharp.Semver.SemverUtil;
using Version = TsSharp.Semver.Version;

namespace TsSharp.Tests.Semver;

public class SemverGoParityTests
{
    [Theory]
    // Go (?i)[a-z] folds to U+212A KELVIN SIGN and U+017F LONG S.
    [InlineData("1.0.0-\u212A", "1.0.0-\u212A", null)]
    [InlineData("1.0.0-\u017Fx", "1.0.0-\u017Fx", null)]
    // Go `$` does not match before a trailing newline.
    [InlineData("1.0.0\n", "0.0.0", "Could not parse version string from \"1.0.0\\n\"")]
    [InlineData("1.0.0-01", "1.0.0", "Could not parse version string from \"1.0.0-01\"")]
    // strconv.ParseUint(s, 10, 32) overflow: value is MaxUint32, error is a range error.
    [InlineData("4294967296", "4294967295.0.0", "strconv.ParseUint: parsing \"4294967296\": value out of range")]
    [InlineData("1.4294967296", "1.4294967295.0", "strconv.ParseUint: parsing \"4294967296\": value out of range")]
    [InlineData("4294967295.1.1", "4294967295.1.1", null)]
    // %q quoting of the original input.
    [InlineData("bad\"\\\u0001\u00a0\u00e9\U0001F600", "0.0.0", "Could not parse version string from \"bad\\\"\\\\\\x01\\u00a0\u00e9\U0001F600\"")]
    [InlineData("", "0.0.0", "Could not parse version string from \"\"")]
    [InlineData("1.2.3-ab+", "0.0.0", "Could not parse version string from \"1.2.3-ab+\"")]
    [InlineData("1.2.3-a..b", "1.2.3", "Could not parse version string from \"1.2.3-a..b\"")]
    [InlineData("1.2.3+a..b", "1.2.3", "Could not parse version string from \"1.2.3+a..b\"")]
    [InlineData("1.0.0-4294967296", "1.0.0-4294967296", null)]
    [InlineData("\t1.0.0", "0.0.0", "Could not parse version string from \"\\t1.0.0\"")]
    public void TryParseVersionMatchesGo(string input, string expectedString, string? expectedError)
    {
        var (v, err) = TryParseVersion(input);
        Assert.Equal(expectedString, v.ToString());
        Assert.Equal(expectedError, err?.Message);
    }

    [Fact]
    public void ParseErrorTypes()
    {
        Assert.IsType<SemverParseError>(TryParseVersion("x").err);
        var numErr = Assert.IsType<StrconvNumError>(TryParseVersion("99999999999").err);
        Assert.Equal("ParseUint", numErr.Func);
        Assert.Equal("99999999999", numErr.Num);
    }

    [Fact]
    public void MustParseThrowsOnInvalid()
    {
        Assert.Equal("1.2.3-beta", MustParse("1.2.3-beta").ToString());
        var ex = Assert.Throws<InvalidOperationException>(() => MustParse("nope"));
        Assert.Equal("Could not parse version string from \"nope\"", ex.Message);
    }

    [Fact]
    public void CompareWithNil()
    {
        Version v = MustParse("1.0.0");
        Assert.Equal(ComparisonGreaterThan, v.Compare((Version?)null));
        Assert.Equal(ComparisonLessThan, Version.Compare(null, v));
        Assert.Equal(ComparisonEqualTo, Version.Compare(null, null));
        Assert.Equal(ComparisonEqualTo, Version.Compare(v, v));
    }

    [Theory]
    [InlineData("", true, "*")]
    [InlineData("*", true, "*")]
    [InlineData("* || 1", true, " || >=1.0.0-0 <2.0.0-0")]
    [InlineData("1 ||", true, ">=1.0.0-0 <2.0.0-0")]
    [InlineData("|| 1", true, ">=1.0.0-0 <2.0.0-0")]
    [InlineData("1.x", true, ">=1.0.0-0 <2.0.0-0")]
    // strings.TrimSpace trims '\v'; regexp \s does not match it.
    [InlineData("\v1.0.0\v", true, "=1.0.0")]
    [InlineData("1.0.0\v2.0.0", false, "*")]
    [InlineData("1.0.0 \v 2.0.0", false, "*")]
    [InlineData("1.0.0\n", true, "=1.0.0")]
    [InlineData(">=1.0.0\n<2", true, ">=1.0.0 <2.0.0-0")]
    [InlineData("1.0.0 - 2", true, ">=1.0.0 <3.0.0")]
    [InlineData("1.0.0 - 2.x", true, ">=1.0.0 <3.0.0")]
    [InlineData("* - 2.0.0", true, "<=2.0.0")]
    [InlineData("1.0.0 - *", true, ">=1.0.0")]
    [InlineData("< 1.0", false, "*")]
    [InlineData("<=*", true, "*")]
    [InlineData(">*", true, "<0.0.0-0")]
    [InlineData("~1.\u212A", false, "*")]
    [InlineData("1.0.0-\u212A", true, "=1.0.0-\u212A")]
    [InlineData("x.1.2", true, "*")]
    [InlineData("1.x.2", true, ">=1.0.0-0 <2.0.0-0")]
    [InlineData("4294967296", false, "*")]
    [InlineData("=1.2.3", true, "=1.2.3")]
    [InlineData("~*", true, "*")]
    [InlineData("^0.0.1", true, ">=0.0.1 <0.0.2")]
    [InlineData("^0.0", true, ">=0.0.0 <0.1.0")]
    [InlineData("1 2 3", true, ">=1.0.0-0 <2.0.0-0 >=2.0.0-0 <3.0.0-0 >=3.0.0-0 <4.0.0-0")]
    [InlineData(">=1.2.3-pre+b <2", true, ">=1.2.3-pre+b <2.0.0-0")]
    [InlineData("1.2.3 - 4.5.6 || ^7", true, ">=1.2.3 <=4.5.6 || >=7.0.0 <8.0.0")]
    public void TryParseVersionRangeMatchesGo(string input, bool expectedOk, string expectedString)
    {
        var (r, ok) = TryParseVersionRange(input);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedString, r.ToString());
    }
}

// The tsc execute baselines (Go: TestTsc*, TestShowConfig in tsc/internal/execute/tsctests), run through the
// TsSharp.Baselines tsc harness and compared byte-exactly with testdata/baselines/reference/tsc.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TsSharp.Baselines.Infrastructure;
using TsSharp.Baselines.Tsc;
using Xunit;

namespace TsSharp.Tests.Execute;

public sealed class TscBaselineTests
{
    private static readonly Lazy<(string baselineRoot, Dictionary<string, TscCase> cases)> s_cases = new(() =>
    {
        string repoRoot = ReferenceLocator.FindRepoRoot();
        string referenceRoot = ReferenceLocator.FindReference(repoRoot, null);
        var cases = new Dictionary<string, TscCase>(StringComparer.Ordinal);
        foreach (var c in TscCase.Load(Path.Combine(repoRoot, "tests", "fixtures", "tsccases", "cases.json")))
        {
            if (c.Subfolder == "tsc")
            {
                cases[c.Name] = c;
            }
        }
        return (Path.Combine(referenceRoot, "tsc", "testdata", "baselines", "reference"), cases);
    });

    /// <summary>Known differences (see docs/KNOWN_DIFFS.md).</summary>
    private static readonly Dictionary<string, string> s_knownDiffs = new(StringComparer.Ordinal)
    {
        ["tsc/commandLine/locale.js"] = "needs the generated localized messages (loc_generated.go), as the locale tests on main",
    };

    /// <summary>
    /// The cases that apply: those needing --build/--watch (lane 19), the content mapper or tracing (lane 17) are
    /// left out here (TsSharp.Baselines tsc reports them as skipped).
    /// </summary>
    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var (name, c) in s_cases.Value.cases)
        {
            if (TscCommand.SkipReason(c) == null)
            {
                data.Add(name);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TestTscBaseline(string name)
    {
        var (baselineRoot, cases) = s_cases.Value;
        var c = cases[name];
        string skip = s_knownDiffs.GetValueOrDefault(name);
        Assert.SkipWhen(skip != null, skip ?? "");

        string actual = null;
        Exception failure = null;
        // The baseline runner gives every case a large stack, as Go's goroutines grow theirs.
        var thread = new Thread(() =>
        {
            try
            {
                actual = TscRunner.Run(c, out _);
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, 256 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (failure != null)
        {
            throw new InvalidOperationException("tsc case " + name + " crashed", failure);
        }
        string expected = GoText.ReadFile(Path.Combine(baselineRoot, c.Subfolder, c.Scenario, c.BaselineFileName));
        Assert.Equal(expected, actual);
    }
}

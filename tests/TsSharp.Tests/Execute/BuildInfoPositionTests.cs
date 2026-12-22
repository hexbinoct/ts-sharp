// Not a Go test: regression tests from the differential run (docs/DIFFERENTIAL.md). Expected values were captured
// from tsgo 7.1.2 on the same input.
#nullable disable
using System;
using TsSharp.Baselines.Tsc;
using TsSharp.Core;
using TsSharp.Execute;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Execute;

public sealed class BuildInfoPositionTests
{
    private const string project = "/home/src/workspaces/project";

    // Line 1 holds 9 non-ASCII characters (ü, ß, —, 日, 本: 1+1+2+2+2 extra UTF-8 bytes), so every position after it is
    // 8 larger in UTF-8 bytes than in UTF-16 units.
    private const string source = "// Grüße — 日本\nexport const s: string = \"é\";\nexport const n: number = \"ü\";\nexport const C = class { private x = \"—\"; };\n";

    private static TestSys newSys(string config)
    {
        var input = new TscCase();
        input.Files.Add((project + "/tsconfig.json", config, null));
        input.Files.Add((project + "/a.ts", source, null));
        return TestSys.newTestSys(input, false);
    }

    private static (string output, string buildInfo) run(TestSys sys)
    {
        sys.clearOutput();
        ExecuteUtil.CommandLine(Context.Background, sys, ["--pretty", "false"], sys);
        var (buildInfo, ok) = sys.FS().ReadFile(TsPathUtil.RootedFilePathFromNormalized(project + "/tsconfig.tsbuildinfo"));
        Assert.True(ok);
        return (sys.currentWrite.ToString(), buildInfo);
    }

    /// <summary>
    /// .tsbuildinfo stores Go's diagnostic positions, which are UTF-8 byte offsets (tsgo writes pos 66 / 97 here, where
    /// the UTF-16 offsets are 58 / 89), and a second run reads them back into the same line and column.
    /// </summary>
    [Fact]
    public void TestDiagnosticPositionsAreUtf8Offsets()
    {
        var sys = newSys("{ \"compilerOptions\": { \"incremental\": true, \"declaration\": true, \"types\": [] } }");
        var (first, buildInfo) = run(sys);
        Assert.Contains("a.ts(3,14): error TS2322", first, StringComparison.Ordinal);
        Assert.Contains("a.ts(4,14): error TS4094", first, StringComparison.Ordinal);
        Assert.Contains("{\"pos\":66,\"end\":67,\"code\":2322,", buildInfo, StringComparison.Ordinal);
        Assert.Contains("{\"pos\":97,\"end\":98,\"code\":4094,", buildInfo, StringComparison.Ordinal);
        Assert.Contains("{\"pos\":97,\"end\":98,\"code\":9027,", buildInfo, StringComparison.Ordinal);

        var (second, buildInfo2) = run(sys);
        Assert.Equal(first, second);
        Assert.Equal(buildInfo, buildInfo2);
    }

    /// <summary>
    /// The signature of a declaration file emitted with diagnostics hashes "(pos,len)" of each diagnostic in Go's
    /// UTF-8 offsets (Go: diagnosticToStringBuilder). The test harness hashes with the text, so it shows.
    /// </summary>
    [Fact]
    public void TestSignatureDiagnosticPositionsAreUtf8Offsets()
    {
        var sys = newSys("{ \"compilerOptions\": { \"composite\": true, \"types\": [] } }");
        run(sys);
        sys.writeFileNoError(project + "/a.ts", source + "export const m = 1;\n");
        var (_, buildInfo) = run(sys);
        Assert.Contains("(97,1): error4094: ", buildInfo, StringComparison.Ordinal);
        Assert.Contains("(97,1): error9027: ", buildInfo, StringComparison.Ordinal);
    }
}

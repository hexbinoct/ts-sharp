using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using TsSharp.Baselines.Baselines;
using TsSharp.Baselines.Harness;
using TsSharp.Baselines.Infrastructure;

namespace TsSharp.Baselines.Commands;

/// <summary>Command-line options shared by the commands.</summary>
public sealed class RunOptions
{
    public string? Reference { get; set; }
    public Regex? Filter { get; set; }
    public List<string> Suites { get; } = [];
    public HashSet<BaselineKind> Kinds { get; } = [];
    public int MaxParallel { get; set; } = Environment.ProcessorCount;
    public bool WriteDeleteMarkers { get; set; }
    public int ShowFirst { get; set; } = 20;
    public string? OracleDir { get; set; }
    /// <summary>`run`: "compiler" (default) or "null".</summary>
    public string Producer { get; set; } = "compiler";
    /// <summary>`run`: seconds a test file (all its configurations) may take before it is recorded as a crash.</summary>
    public int TimeoutSeconds { get; set; } = 120;
    public bool Progress { get; set; }
    public bool WriteScoreboard { get; set; } = true;
}

/// <summary>Resolved paths and the enumerated test files.</summary>
public sealed class RunContext
{
    public required string RepoRoot { get; init; }
    public required string ReferencePath { get; init; }
    public required string TestDataPath { get; init; }
    public required BaselineStore Store { get; init; }
    public required RunOptions Options { get; init; }

    public static RunContext Create(RunOptions options)
    {
        string repo = ReferenceLocator.FindRepoRoot();
        string reference = ReferenceLocator.FindReference(repo, options.Reference);
        string testData = reference + "/tsc/testdata";
        if (options.Suites.Count == 0) options.Suites.AddRange(CompilerTestLoader.Suites);
        if (options.Kinds.Count == 0) options.Kinds.UnionWith(BaselineKinds.All);
        return new RunContext
        {
            RepoRoot = repo,
            ReferencePath = reference,
            TestDataPath = testData,
            Store = new BaselineStore(testData + "/baselines/reference", repo + "/artifacts/baselines/local"),
            Options = options,
        };
    }

    /// <summary>The test files of a suite after --filter (matched against "&lt;suite&gt;/&lt;path relative to the suite&gt;").</summary>
    public List<string> EnumerateCases(string suite)
    {
        List<string> files = CompilerTestLoader.EnumerateTestFiles(TestDataPath, suite);
        if (Options.Filter is null) return files;
        string prefix = TestDataPath + "/tests/cases/";
        return files.FindAll(f => Options.Filter.IsMatch(f.StartsWith(prefix, StringComparison.Ordinal) ? f[prefix.Length..] : f));
    }
}

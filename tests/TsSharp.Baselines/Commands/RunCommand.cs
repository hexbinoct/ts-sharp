using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using TsSharp.Baselines.Baselines;
using TsSharp.Baselines.Harness;

namespace TsSharp.Baselines.Commands;

/// <summary>Outcome of one (configured test, kind) slot.</summary>
public enum SlotOutcome
{
    Pass,
    Fail,
    Crash,
}

public sealed record SlotResult(string Suite, string FileName, BaselineKind Kind, SlotOutcome Outcome, bool ReferenceExists);

public sealed record CrashRecord(string Suite, string ConfiguredName, string Message);

/// <summary>`run`: produce baselines for every configured test with a producer and compare them with the reference.</summary>
public static class RunCommand
{
    public static int Execute(RunContext ctx, IBaselineProducer producer)
    {
        var sw = Stopwatch.StartNew();
        var slots = new ConcurrentBag<SlotResult>();
        var crashes = new ConcurrentBag<CrashRecord>();
        int cases = 0, configs = 0, skippedConfigs = 0;

        foreach (string suite in ctx.Options.Suites)
        {
            List<string> files = ctx.EnumerateCases(suite);
            if (ctx.Options.Filter is null) ctx.Store.CleanLocal(suite);
            ctx.Store.ReferenceFiles(suite);
            cases += files.Count;
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = ctx.Options.MaxParallel }, file =>
            {
                CompilerTestCase testCase;
                try
                {
                    testCase = CompilerTestLoader.Load(ctx.TestDataPath, suite, file);
                }
                catch (Exception e)
                {
                    crashes.Add(new CrashRecord(suite, Path.GetFileName(file), "load: " + Describe(e)));
                    return;
                }
                foreach (ConfiguredTest test in testCase.Configurations)
                {
                    System.Threading.Interlocked.Increment(ref configs);
                    if (test.Status != ConfigStatus.Ok)
                    {
                        System.Threading.Interlocked.Increment(ref skippedConfigs);
                        continue;
                    }
                    RunOne(ctx, producer, test, slots, crashes);
                }
            });
        }

        var scoreboard = Scoreboard.Build(producer.Name, ctx, slots, crashes, cases, configs, skippedConfigs, sw.Elapsed);
        string jsonPath = Path.Combine(ctx.RepoRoot, "artifacts", "scoreboard.json");
        string mdPath = Path.Combine(ctx.RepoRoot, "docs", "SCOREBOARD.md");
        Scoreboard? previous = Scoreboard.TryLoad(jsonPath);
        if (ctx.Options.Filter is null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
            scoreboard.Save(jsonPath);
            File.WriteAllText(mdPath, scoreboard.ToMarkdown(previous));
            Console.WriteLine($"wrote {jsonPath} and {mdPath}");
        }
        else
        {
            Console.WriteLine("(--filter given: scoreboard.json / SCOREBOARD.md not updated)");
        }
        Console.Write(scoreboard.ToConsoleSummary(previous));
        return 0;
    }

    private static void RunOne(RunContext ctx, IBaselineProducer producer, ConfiguredTest test,
        ConcurrentBag<SlotResult> slots, ConcurrentBag<CrashRecord> crashes)
    {
        var kinds = new List<BaselineKind>();
        foreach (BaselineKind kind in BaselineKinds.All)
        {
            if (ctx.Options.Kinds.Contains(kind) && BaselineKinds.GetApplicability(test, kind) != Applicability.NotApplicable) kinds.Add(kind);
        }
        if (kinds.Count == 0) return;
        string suite = test.Case.Suite;

        IReadOnlyDictionary<BaselineKind, string?> produced;
        try
        {
            produced = producer.Produce(test, kinds);
        }
        catch (Exception e)
        {
            crashes.Add(new CrashRecord(suite, test.ConfiguredName, Describe(e)));
            foreach (BaselineKind kind in kinds)
            {
                string name = BaselineKinds.FileName(test.ConfiguredName, kind);
                slots.Add(new SlotResult(suite, name, kind, SlotOutcome.Crash, ctx.Store.ReferenceExists(suite, name)));
            }
            return;
        }

        foreach (BaselineKind kind in kinds)
        {
            string name = BaselineKinds.FileName(test.ConfiguredName, kind);
            bool refExists = ctx.Store.ReferenceExists(suite, name);
            produced.TryGetValue(kind, out string? text);
            bool pass = ctx.Store.Compare(suite, name, text, ctx.Options.WriteDeleteMarkers);
            slots.Add(new SlotResult(suite, name, kind, pass ? SlotOutcome.Pass : SlotOutcome.Fail, refExists));
        }
    }

    private static string Describe(Exception e)
    {
        string msg = e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" ");
        string? frame = e.StackTrace?.Split('\n', 2)[0].Trim();
        return frame is null ? msg : msg + " | " + frame;
    }
}

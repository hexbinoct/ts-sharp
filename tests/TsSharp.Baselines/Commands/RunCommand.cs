using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using TsSharp.Baselines.Baselines;
using TsSharp.Baselines.Harness;
using TsSharp.Core;

namespace TsSharp.Baselines.Commands;

/// <summary>Outcome of one (configured test, kind) slot.</summary>
public enum SlotOutcome
{
    Pass,
    Fail,
    Crash,
}

public sealed record SlotResult(string Suite, string FileName, BaselineKind Kind, SlotOutcome Outcome, bool ReferenceExists, bool Approximate = false);

public sealed record CrashRecord(string Suite, string ConfiguredName, string Message, string Kind = "*");

/// <summary>
/// `run`: produce baselines for every configured test with a producer and compare them with the reference. Test files
/// run on dedicated threads (large stacks: the checker recurses deeply); a test file that exceeds the timeout is
/// recorded as a crash for every slot of its configurations, its thread is abandoned (its context cancelled) and a
/// fresh worker takes its place.
/// </summary>
public static class RunCommand
{
    private const int StackSize = 256 * 1024 * 1024;

    private sealed record WorkItem(string Suite, string File);

    private sealed class Worker
    {
        public readonly Lock Gate = new();
        public int Item = -1;
        public long StartTicks;
        public CancellationTokenSource? Cts;
        public bool Abandoned;
    }

    private sealed class FileResults
    {
        public readonly List<SlotResult> Slots = [];
        public readonly List<CrashRecord> Crashes = [];
        public readonly List<string> Details = [];
        public int Configs;
        public int SkippedConfigs;
    }

    public static int Execute(RunContext ctx, IBaselineProducer producer)
    {
        var sw = Stopwatch.StartNew();
        var slots = new ConcurrentBag<SlotResult>();
        var crashes = new ConcurrentBag<CrashRecord>();
        var details = new ConcurrentBag<string>();
        int configs = 0, skippedConfigs = 0;

        var work = new List<WorkItem>();
        foreach (string suite in ctx.Options.Suites)
        {
            List<string> files = ctx.EnumerateCases(suite);
            if (ctx.Options.Filter is null) ctx.Store.CleanLocal(suite);
            ctx.Store.ReferenceFiles(suite);
            foreach (string f in files) work.Add(new WorkItem(suite, f));
        }
        int cases = work.Count;

        int next = -1;
        int done = 0;
        var timeout = TimeSpan.FromSeconds(ctx.Options.TimeoutSeconds);
        var workers = new List<Worker>();
        var threads = new List<Thread>();
        var timedOut = new ConcurrentBag<string>();

        void Commit(FileResults r)
        {
            foreach (SlotResult s in r.Slots) slots.Add(s);
            foreach (CrashRecord c in r.Crashes) crashes.Add(c);
            foreach (string d in r.Details) details.Add(d);
            Interlocked.Add(ref configs, r.Configs);
            Interlocked.Add(ref skippedConfigs, r.SkippedConfigs);
        }

        void WorkerLoop(Worker w)
        {
            for (int i; (i = Interlocked.Increment(ref next)) < work.Count;)
            {
                var cts = new CancellationTokenSource();
                lock (w.Gate)
                {
                    w.Item = i;
                    w.StartTicks = Stopwatch.GetTimestamp();
                    w.Cts = cts;
                }
                var r = new FileResults();
                RunFile(ctx, producer, work[i], Context.WithCancellation(Context.Background, cts.Token), r);
                lock (w.Gate)
                {
                    if (w.Abandoned) return;
                    w.Item = -1;
                    Commit(r);
                }
                int n = Interlocked.Increment(ref done);
                if (ctx.Options.Progress && n % 1000 == 0) Console.Error.WriteLine($"  {n}/{work.Count} files, {sw.Elapsed.TotalSeconds:F0}s");
            }
        }

        Thread Start(Worker w)
        {
            var t = new Thread(() => WorkerLoop(w), StackSize) { IsBackground = true, Name = "baseline worker" };
            t.Start();
            return t;
        }

        int threadCount = Math.Min(ctx.Options.MaxParallel, Math.Max(1, work.Count));
        for (int t = 0; t < threadCount; t++)
        {
            var w = new Worker();
            workers.Add(w);
            threads.Add(Start(w));
        }

        // Watchdog: wait for every live worker, abandoning the ones stuck on a test file past the timeout.
        while (true)
        {
            bool anyAlive = false;
            for (int k = 0; k < workers.Count; k++)
            {
                Worker w = workers[k];
                if (w.Abandoned || !threads[k].IsAlive) continue;
                anyAlive = true;
                int item = -1;
                lock (w.Gate)
                {
                    if (w.Item >= 0 && Stopwatch.GetElapsedTime(w.StartTicks) > timeout)
                    {
                        w.Abandoned = true;
                        item = w.Item;
                        w.Cts?.Cancel();
                    }
                }
                if (item < 0) continue;
                WorkItem wi = work[item];
                timedOut.Add(wi.Suite + "/" + Path.GetFileName(wi.File));
                var r = new FileResults();
                RecordTimeout(ctx, wi, r);
                Commit(r);
                Interlocked.Increment(ref done);
                var replacement = new Worker();
                workers.Add(replacement);
                threads.Add(Start(replacement));
            }
            if (!anyAlive) break;
            Thread.Sleep(200);
        }

        var scoreboard = Scoreboard.Build(producer.Name, ctx, slots, crashes, cases, configs, skippedConfigs, sw.Elapsed);
        string jsonPath = Path.Combine(ctx.RepoRoot, "artifacts", "scoreboard.json");
        string mdPath = Path.Combine(ctx.RepoRoot, "docs", "SCOREBOARD.md");
        string detailsPath = Path.Combine(ctx.RepoRoot, "artifacts", "baselines", "results.tsv");
        Directory.CreateDirectory(Path.GetDirectoryName(detailsPath)!);
        var detailList = new List<string>(details);
        detailList.Sort(string.CompareOrdinal);
        File.WriteAllText(detailsPath, string.Join("\n", detailList) + "\n", new UTF8Encoding(false));
        Scoreboard? previous = Scoreboard.TryLoad(jsonPath);
        if (ctx.Options.Filter is null && ctx.Options.WriteScoreboard)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
            scoreboard.Save(jsonPath);
            File.WriteAllText(mdPath, scoreboard.ToMarkdown(previous));
            Console.WriteLine($"wrote {jsonPath} and {mdPath}");
        }
        else
        {
            Console.WriteLine("(--filter or --no-scoreboard given: scoreboard.json / SCOREBOARD.md not updated)");
        }
        Console.WriteLine($"slot details: {detailsPath}; local baselines: {ctx.Store.LocalRoot}");
        foreach (string t in timedOut) Console.WriteLine("  timeout: " + t);
        Console.Write(scoreboard.ToConsoleSummary(previous));
        return 0;
    }

    private static void RunFile(RunContext ctx, IBaselineProducer producer, WorkItem wi, Context cancel, FileResults r)
    {
        CompilerTestCase testCase;
        try
        {
            testCase = CompilerTestLoader.Load(ctx.TestDataPath, wi.Suite, wi.File);
        }
        catch (Exception e)
        {
            r.Crashes.Add(new CrashRecord(wi.Suite, Path.GetFileName(wi.File), "load: " + Describe(e)));
            return;
        }
        foreach (ConfiguredTest test in testCase.Configurations)
        {
            r.Configs++;
            if (test.Status != ConfigStatus.Ok)
            {
                r.SkippedConfigs++;
                continue;
            }
            RunOne(ctx, producer, test, cancel, r);
        }
    }

    /// <summary>The kinds counted for a configured test: the applicable ones plus any with a reference file.</summary>
    private static List<BaselineKind> SlotKinds(RunContext ctx, ConfiguredTest test)
    {
        var kinds = new List<BaselineKind>();
        foreach (BaselineKind kind in BaselineKinds.All)
        {
            if (!ctx.Options.Kinds.Contains(kind)) continue;
            if (BaselineKinds.GetApplicability(test, kind) != Applicability.NotApplicable ||
                ctx.Store.ReferenceExists(test.Case.Suite, BaselineKinds.FileName(test.ConfiguredName, kind)))
            {
                kinds.Add(kind);
            }
        }
        return kinds;
    }

    private static void RecordTimeout(RunContext ctx, WorkItem wi, FileResults r)
    {
        CompilerTestCase testCase;
        try
        {
            testCase = CompilerTestLoader.Load(ctx.TestDataPath, wi.Suite, wi.File);
        }
        catch (Exception)
        {
            return;
        }
        string msg = $"timeout after {ctx.Options.TimeoutSeconds} s";
        foreach (ConfiguredTest test in testCase.Configurations)
        {
            r.Configs++;
            if (test.Status != ConfigStatus.Ok)
            {
                r.SkippedConfigs++;
                continue;
            }
            r.Crashes.Add(new CrashRecord(wi.Suite, test.ConfiguredName, msg));
            foreach (BaselineKind kind in SlotKinds(ctx, test))
            {
                string name = BaselineKinds.FileName(test.ConfiguredName, kind);
                r.Slots.Add(new SlotResult(wi.Suite, name, kind, SlotOutcome.Crash, ctx.Store.ReferenceExists(wi.Suite, name)));
                r.Details.Add($"{wi.Suite}/{name}\tcrash\t{msg}");
            }
        }
    }

    private static void RunOne(RunContext ctx, IBaselineProducer producer, ConfiguredTest test, Context cancel, FileResults r)
    {
        var kinds = SlotKinds(ctx, test);
        string suite = test.Case.Suite;

        ProducedBaselines produced;
        try
        {
            produced = producer.Produce(test, ctx.Options.Kinds, cancel);
        }
        catch (Exception e)
        {
            if (Environment.GetEnvironmentVariable("TSSHARP_STACK") is not null) Console.Error.WriteLine(test.ConfiguredName + ": " + e);
            string msg = Describe(e);
            r.Crashes.Add(new CrashRecord(suite, test.ConfiguredName, msg));
            foreach (BaselineKind kind in kinds)
            {
                string name = BaselineKinds.FileName(test.ConfiguredName, kind);
                r.Slots.Add(new SlotResult(suite, name, kind, SlotOutcome.Crash, ctx.Store.ReferenceExists(suite, name)));
                r.Details.Add($"{suite}/{name}\tcrash\t{msg}");
            }
            return;
        }

        // Kinds the producer made something of (content or a crash) count even where the text-level applicability
        // guess said they do not apply.
        foreach (BaselineKind kind in BaselineKinds.All)
        {
            if (kinds.Contains(kind) || !ctx.Options.Kinds.Contains(kind)) continue;
            if (produced.Crashes.ContainsKey(kind) || produced.Texts.TryGetValue(kind, out string? t) && t is not null) kinds.Add(kind);
        }

        foreach (BaselineKind kind in kinds)
        {
            string name = BaselineKinds.FileName(test.ConfiguredName, kind);
            bool refExists = ctx.Store.ReferenceExists(suite, name);
            bool approximate = produced.Approximate.Contains(kind);
            if (produced.Crashes.TryGetValue(kind, out Exception? crash))
            {
                if (Environment.GetEnvironmentVariable("TSSHARP_STACK") is not null) Console.Error.WriteLine(name + ": " + crash);
                string msg = Describe(crash);
                r.Crashes.Add(new CrashRecord(suite, test.ConfiguredName, msg, BaselineKinds.ShortName(kind)));
                r.Slots.Add(new SlotResult(suite, name, kind, SlotOutcome.Crash, refExists, approximate));
                r.Details.Add($"{suite}/{name}\tcrash\t{msg}");
                continue;
            }
            produced.Texts.TryGetValue(kind, out string? text);
            bool pass = ctx.Store.Compare(suite, name, text, ctx.Options.WriteDeleteMarkers);
            r.Slots.Add(new SlotResult(suite, name, kind, pass ? SlotOutcome.Pass : SlotOutcome.Fail, refExists, approximate));
            string state = pass ? "pass" : (text is null ? "fail-missing" : refExists ? "fail" : "fail-extra");
            r.Details.Add($"{suite}/{name}\t{state}\t{(approximate ? "approximate" : "")}{(produced.NoBaselines is null ? "" : " " + produced.NoBaselines)}");
        }
    }

    internal static string Describe(Exception e)
    {
        string msg = e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" ");
        string? frame = null;
        foreach (string l in (e.StackTrace ?? "").Split('\n'))
        {
            if (l.Contains("TsSharp.", StringComparison.Ordinal) && !l.Contains("TsSharp.Core.Debug", StringComparison.Ordinal))
            {
                frame = l.Trim();
                break;
            }
        }
        return frame is null ? msg : msg + " | " + frame;
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Baselines.Commands;
using TsSharp.Baselines.Harness;
using TsSharp.Baselines.Infrastructure;
using TsSharp.Parsing;

namespace TsSharp.Baselines.Dump;

/// <summary>
/// `check-parents`: parses every input the oracle's manifests list (the same inputs, texts and parse options as
/// `dump`) and runs <see cref="ParentChecker"/> over each tree, JSDoc forced. Exit code 1 if any violation is found.
/// </summary>
internal static class CheckParentsCommand
{
    public const string Usage = """
        usage: TsSharp.Baselines check-parents [options]

          --filter <regex>      only test files whose base name (e.g. enumBasics.ts) matches
          --suite <name>        compiler, conformance or libs (repeatable; default all three)
          --oracle <dir>        oracle output whose manifests list the inputs (default as for dump)
          --reference <path>    reference TypeScript checkout (for test files and tests/lib)
          --max-parallel <n>    worker threads (default: processor count)
          --show <n>            violations to print (default 20)

        Checks that every node reachable from each SourceFile (ForEachChild children, JSDoc nodes and reparsed
        nodes) has as its Parent the node whose walk reached it (rules: tests/TsSharp.Baselines/Dump/ParentCheck.cs).
        """;

    /// <summary>
    /// Violations that tsgo itself has (the oracle's parents mode reports them identically), keyed by
    /// "&lt;suite&gt;/&lt;test&gt; &lt;file&gt;" and reason. They are printed but do not fail the check.
    /// </summary>
    private static readonly Dictionary<string, (string Reason, string Why)> s_knownTsgo = new(StringComparer.Ordinal)
    {
        // parseSourceFileWorker reparses the statements around a top-level `await` identifier in await context and
        // then rewinds the parser state, which truncates jsdocInfos: the reparsed VariableStatement keeps HasJSDoc
        // but has no JSDoc, while the @typedef's JSTypeAliasDeclaration from the first parse still shares the JSDoc
        // whose Parent is the discarded first-parse statement.
        ["compiler/jsDocAwaitMemberAccessTopLevel.ts /.src/repro.js"] = ("unreached-shared-jsdoc",
            "tsgo: the top-level-await reparse drops the statement's JSDoc; the typedef's shared JSDoc keeps the discarded statement as Parent"),
    };

    private sealed class Totals
    {
        public long Nodes, JSDoc, Reparsed, Shared, Violations, Known;
        public int Inputs, FilesWithViolations, Crashes, Skipped;
    }

    public static int Execute(ReadOnlySpan<string> args)
    {
        Regex? filter = null;
        var suites = new List<string>();
        string? oracleArg = null, reference = null;
        int maxParallel = Environment.ProcessorCount, show = 20;
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next(ReadOnlySpan<string> args) => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
                switch (a)
                {
                    case "--filter": filter = new Regex(Next(args), RegexOptions.CultureInvariant); break;
                    case "--suite":
                        string s = Next(args);
                        if (Array.IndexOf(DumpCommand.s_allSuites, s) < 0) throw new ArgumentException("unknown suite " + s);
                        suites.Add(s);
                        break;
                    case "--oracle": oracleArg = Next(args); break;
                    case "--reference": reference = Next(args); break;
                    case "--max-parallel": maxParallel = Math.Max(1, int.Parse(Next(args), CultureInfo.InvariantCulture)); break;
                    case "--show": show = Math.Max(0, int.Parse(Next(args), CultureInfo.InvariantCulture)); break;
                    case "-h" or "--help": Console.WriteLine(Usage); return 0;
                    default: throw new ArgumentException($"unknown option {a}");
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (suites.Count == 0) suites.AddRange(DumpCommand.s_allSuites);

        RunContext ctx = RunContext.Create(new RunOptions { Reference = reference });
        string oracle = ReferenceLocator.Normalize(Path.GetFullPath(oracleArg ?? DumpCommand.DefaultOracle(ctx)));
        Console.WriteLine($"reference: {ctx.ReferencePath}");
        Console.WriteLine($"oracle:    {oracle}");
        if (!Directory.Exists(oracle + "/manifest"))
        {
            Console.Error.WriteLine($"no oracle manifests at {oracle}/manifest; run scripts/run_oracle.py or pass --oracle");
            return 2;
        }

        var sw = Stopwatch.StartNew();
        List<DumpCommand.WorkItem> work = DumpCommand.CollectWork(ctx, oracle, suites, filter, out int unmatched);
        var inputs = new DumpInputs(ctx.TestDataPath);
        var totals = new Totals();
        var reports = new ConcurrentBag<(string Key, string Line)>();
        var failures = new ConcurrentBag<string>();
        int next = -1;
        int threadCount = Math.Min(maxParallel, Math.Max(1, work.Count));
        var threads = new Thread[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            threads[t] = new Thread(() =>
            {
                for (int i; (i = Interlocked.Increment(ref next)) < work.Count;)
                {
                    DumpCommand.WorkItem w = work[i];
                    try
                    {
                        CheckTest(w, ctx.TestDataPath, inputs, totals, reports, show);
                    }
                    catch (Exception e)
                    {
                        failures.Add($"{w.Suite}/{w.BaseName}: {e.GetType().Name}: {e.Message}");
                    }
                }
            }, maxStackSize: 256 * 1024 * 1024);
            threads[t].Start();
        }
        foreach (Thread t in threads) t.Join();
        sw.Stop();

        Console.WriteLine($"check-parents: test files={work.Count} inputs={totals.Inputs} skipped inputs={totals.Skipped} " +
                          $"crashed inputs={totals.Crashes} elapsed={sw.Elapsed.TotalSeconds:F2}s threads={threadCount}");
        Console.WriteLine($"  nodes checked={totals.Nodes} (jsdoc={totals.JSDoc} reparsed={totals.Reparsed} shared typedef/callback jsdoc={totals.Shared})");
        Console.WriteLine($"  violations={totals.Violations} in {totals.FilesWithViolations} input(s); known tsgo violations={totals.Known} (not counted)");
        if (unmatched > 0) Console.WriteLine($"  {unmatched} manifest(s) without a matching test file (their units were not found)");
        var list = new List<(string Key, string Line)>(reports);
        list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        for (int i = 0; i < Math.Min(show, list.Count); i++) Console.WriteLine("  " + list[i].Line);
        foreach (string f in failures) Console.WriteLine("  FAILED " + f);
        return failures.IsEmpty && totals.Violations == 0 && totals.Crashes == 0 ? 0 : 1;
    }

    private static void CheckTest(DumpCommand.WorkItem w, string testDataPath, DumpInputs inputs, Totals totals,
        ConcurrentBag<(string Key, string Line)> reports, int show)
    {
        List<ManifestEntry> manifest = DumpInputs.ReadManifest(w.ManifestPath);
        DumpInputs.TestFiles? files = null;
        if (w.TestFilePath is not null)
        {
            CompilerTestCase c = CompilerTestLoader.Load(testDataPath, w.Suite, w.TestFilePath);
            files = DumpInputs.CollectFiles(c);
        }
        for (int k = 0; k < manifest.Count; k++)
        {
            ManifestEntry e = manifest[k];
            string? text = inputs.Resolve(e.FileName, files);
            if (text is null || text.Length != e.Length)
            {
                Interlocked.Increment(ref totals.Skipped);
                continue;
            }
            Interlocked.Increment(ref totals.Inputs);
            var input = new DumpInput(e.FileName, e.ScriptKind, e.Jsx, e.Force, e.Length, text);
            string where = w.Suite + "/" + w.BaseName + " " + e.FileName;
            ParentCheckResult r;
            try
            {
                SourceFile file = ParserUtil.ParseSourceFile(DumpWriter.ParseOptionsOf(input), text, e.ScriptKind);
                r = ParentChecker.Check(file, maxViolations: 1000);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Interlocked.Increment(ref totals.Crashes);
                reports.Add((where, $"{where}: crash: {ex.GetType().Name}: {ex.Message}"));
                continue;
            }
            Interlocked.Add(ref totals.Nodes, r.Nodes);
            Interlocked.Add(ref totals.JSDoc, r.JSDocNodes);
            Interlocked.Add(ref totals.Reparsed, r.ReparsedNodes);
            Interlocked.Add(ref totals.Shared, r.SharedJSDoc);
            if (r.ViolationCount == 0) continue;
            int known = 0;
            for (int v = 0; v < r.Violations.Count; v++)
            {
                ParentViolation pv = r.Violations[v];
                (int line, int col) = LineCol(text, pv.Node.Pos());
                string line0 = $"{where}:{line}:{col} {pv}";
                if (s_knownTsgo.TryGetValue(where, out var k0) && k0.Reason == pv.Reason)
                {
                    known++;
                    line0 = "known " + line0 + " (" + k0.Why + ")";
                }
                if (v < show) reports.Add(($"{where}\t{k:D5}\t{v:D5}", line0));
            }
            Interlocked.Add(ref totals.Known, known);
            if (r.ViolationCount == known) continue;
            Interlocked.Add(ref totals.Violations, r.ViolationCount - known);
            Interlocked.Increment(ref totals.FilesWithViolations);
        }
    }

    // 1-based line and column (UTF-16 units) of pos.
    private static (int Line, int Col) LineCol(string text, int pos)
    {
        int line = 1, start = 0;
        for (int i = 0; i < pos && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                start = i + 1;
            }
        }
        return (line, pos - start + 1);
    }
}

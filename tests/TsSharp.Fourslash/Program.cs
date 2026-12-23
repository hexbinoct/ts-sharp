// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TsSharp.Fourslash;

/// <summary>Runs the fourslash tests and prints a scoreboard per feature.</summary>
internal static class Program
{
    private const string Usage = """
        usage: TsSharp.Fourslash [options]

        Runs the language service tests of the reference checkout (translate them first: python scripts/gen_fourslash_tests.py).
        A test that needs something that is not ported yet is counted as "not implemented"; it is not a failure.

          --feature <key>[,<key>]  only tests of these features: {0}
          --filter <regex>         only tests whose name matches
          --jobs <n>               tests at the same time (default: processor count)
          --show <n>               failures to print in full (default 10; all are in artifacts/fourslash/results.txt)
          --server                 through a real server, over a pipe, instead of calling the handlers
          --missing                print what the "not implemented" tests wait for, most frequent first
          --list                   print the names of the tests instead of running them
          --update-known           rewrite known_failures.txt with the failures of this run

        exit code: 0 if no test fails except those in tests/TsSharp.Fourslash/known_failures.txt, and none of those passes
        """;

    /// <summary>What the project system will bring. Go: tests with a tsconfig, content mappers, project state baselines.</summary>
    private static bool IsProjectSystem(string missing) => missing.StartsWith("port: project", StringComparison.Ordinal)
        || missing.StartsWith("port: fourslash", StringComparison.Ordinal);

    private enum Status
    {
        Pass,
        Fail,
        NotImplemented,
        Skipped,
    }

    private sealed record Result(TestCase Test, Status Status, string Detail, TimeSpan Time);

    private static int Main(string[] args)
    {
        var features = new HashSet<string>();
        Regex? filter = null;
        int jobs = Environment.ProcessorCount;
        int show = 10;
        bool list = false, missing = false, updateKnown = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value");
            try
            {
                switch (args[i])
                {
                    case "--feature":
                        foreach (string key in Value().Split(',')) features.Add(key);
                        break;
                    case "--filter":
                        filter = new Regex(Value(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                        break;
                    case "--jobs":
                        jobs = int.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--show":
                        show = int.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--server":
                        FourslashTest.UsesServer = true;
                        break;
                    case "--missing":
                        missing = true;
                        break;
                    case "--list":
                        list = true;
                        break;
                    case "--update-known":
                        updateKnown = true;
                        break;
                    default:
                        throw new ArgumentException($"unknown option {args[i]}");
                }
            }
            catch (Exception e) when (e is ArgumentException or FormatException)
            {
                Console.Error.WriteLine(e.Message);
                Console.Error.WriteLine(Usage, string.Join(' ', Array.ConvertAll(TestTable.Features, static f => f.Key)));
                return 2;
            }
        }
        foreach (string key in features)
        {
            if (!Array.Exists(TestTable.Features, f => f.Key == key))
            {
                Console.Error.WriteLine($"unknown feature {key}; known: {string.Join(' ', Array.ConvertAll(TestTable.Features, static f => f.Key))}");
                return 2;
            }
        }

        List<string> problems = SelfTests.Run();
        if (problems.Count > 0)
        {
            Console.Error.WriteLine("The harness itself does not work:\n" + string.Join('\n', problems));
            return 3;
        }
        List<TestCase> all = Tests.All().Tests;
        if (all.Count == 0)
        {
            Console.Error.WriteLine("There are no tests in this build. Run python scripts/gen_fourslash_tests.py and build again.");
            return 2;
        }
        List<TestCase> tests = all.FindAll(test => (features.Count == 0 || features.Overlaps(test.Features)) && (filter is null || filter.IsMatch(test.Name)));
        if (list)
        {
            foreach (TestCase test in tests) Console.WriteLine($"{test.Name}  [{string.Join(' ', test.Features)}]{(test.SkipReason is null ? "" : "  skipped: " + test.SkipReason)}");
            return 0;
        }

        var watch = Stopwatch.StartNew();
        Result[] results = Run(tests, jobs);
        watch.Stop();
        return Report(results, watch.Elapsed, isCompleteRun: tests.Count == all.Count, show, missing, updateKnown);
    }

    private static Result[] Run(List<TestCase> tests, int jobs)
    {
        var results = new Result[tests.Count];
        var running = new (string? name, long since)[jobs];
        int next = -1;
        var threads = new Thread[jobs];
        for (int w = 0; w < jobs; w++)
        {
            int worker = w;
            // The checker recurses deeply, as on the threads of the other test runners.
            threads[w] = new Thread(() =>
            {
                for (int i; (i = Interlocked.Increment(ref next)) < tests.Count;)
                {
                    running[worker] = (tests[i].Name, Stopwatch.GetTimestamp());
                    results[i] = RunTest(tests[i]);
                    running[worker] = default;
                }
            }, 256 * 1024 * 1024) { IsBackground = true };
            threads[w].Start();
        }
        foreach (Thread thread in threads)
        {
            while (!thread.Join(TimeSpan.FromSeconds(60)))
            {
                foreach ((string? name, long since) in running)
                {
                    if (name is not null && Stopwatch.GetElapsedTime(since) is { TotalSeconds: > 60 } time) Console.Error.WriteLine($"{name} has been running for {time.TotalSeconds:F0} s");
                }
            }
        }
        return results;
    }

    private static Result RunTest(TestCase test)
    {
        if (test.SkipReason is not null) return new Result(test, Status.Skipped, test.SkipReason, default);
        long start = Stopwatch.GetTimestamp();
        var t = new T(test.Name, test.File);
        t.Execute(test.Body);
        TimeSpan time = Stopwatch.GetElapsedTime(start);
        // A part that is not ported wins: what a test finds afterwards or before may follow from it.
        if (t.NotImplemented is not null) return new Result(test, Status.NotImplemented, t.NotImplemented, time);
        if (t.Failures.Count > 0) return new Result(test, Status.Fail, string.Join('\n', t.Failures), time);
        return t.Skipped is not null ? new Result(test, Status.Skipped, t.Skipped, time) : new Result(test, Status.Pass, "", time);
    }

    private static int Report(Result[] results, TimeSpan elapsed, bool isCompleteRun, int show, bool missing, bool updateKnown)
    {
        string knownPath = Path.Combine(Path.GetDirectoryName(BaselineFiles.LocalDirectory)!, "..", "..", "tests", "TsSharp.Fourslash", "known_failures.txt");
        HashSet<string> known = [];
        if (File.Exists(knownPath))
        {
            foreach (string line in File.ReadLines(knownPath))
            {
                string name = line.Split('#')[0].Trim();
                if (name != "") known.Add(name);
            }
        }

        var failures = new List<Result>();
        var repaired = new List<string>();
        foreach (Result result in results)
        {
            if (result.Status == Status.Fail && !known.Contains(result.Test.Name)) failures.Add(result);
            if (result.Status == Status.Pass && known.Contains(result.Test.Name)) repaired.Add(result.Test.Name);
        }
        for (int i = 0; i < Math.Min(show, failures.Count); i++)
        {
            Console.WriteLine($"--- FAIL {failures[i].Test.Name} ({failures[i].Test.File})\n{failures[i].Detail}\n");
        }

        if (missing)
        {
            var counts = new Dictionary<string, int>();
            foreach (Result result in results)
            {
                if (result.Status == Status.NotImplemented) counts[result.Detail] = counts.GetValueOrDefault(result.Detail) + 1;
            }
            var sorted = new List<KeyValuePair<string, int>>(counts);
            sorted.Sort(static (a, b) => b.Value != a.Value ? b.Value - a.Value : string.CompareOrdinal(a.Key, b.Key));
            foreach ((string what, int count) in sorted) Console.WriteLine($"{count,6}  {what}");
            Console.WriteLine();
        }

        // A test may count for more than one feature, so the rows add up to more than the last line.
        Console.WriteLine($"{"",-42}{"Live",6}{"Pass",7}{"Fail",7}{"Not impl.",11}{"(project)",11}");
        foreach ((string key, string title) in TestTable.Features) Row(title, Array.FindAll(results, r => Contains(r.Test.Features, key)));
        Row("All tests", results);
        int skipped = Array.FindAll(results, static r => r.Status == Status.Skipped).Length;
        Console.WriteLine($"{results.Length} tests in {elapsed.TotalSeconds:F1} s; {skipped} are skipped upstream. \"(project)\": the part of \"Not impl.\" that needs the project system.");

        string directory = Path.GetDirectoryName(BaselineFiles.LocalDirectory)!;
        Directory.CreateDirectory(directory);
        var text = new StringBuilder();
        foreach (Result result in results) text.Append(result.Status).Append('\t').Append(result.Test.Name).Append('\t').Append((int)result.Time.TotalMilliseconds).Append(" ms\t").Append(result.Detail.Replace("\n", "\n\t", StringComparison.Ordinal)).Append('\n');
        File.WriteAllText(Path.Combine(directory, "results.txt"), text.ToString());

        if (updateKnown && isCompleteRun)
        {
            var lines = new List<string> { "# Fourslash tests that fail and are not regressions. Give a reason after the name." };
            foreach (Result result in results)
            {
                if (result.Status == Status.Fail) lines.Add(result.Test.Name);
            }
            File.WriteAllLines(knownPath, lines);
            return 0;
        }
        if (repaired.Count > 0) Console.WriteLine($"in known_failures.txt, but they pass: {string.Join(' ', repaired)}");
        if (failures.Count > 0) Console.WriteLine($"{failures.Count} unexpected failures: {string.Join(' ', failures.ConvertAll(static r => r.Test.Name))}");
        return failures.Count == 0 && repaired.Count == 0 ? 0 : 1;
    }

    private static bool Contains(IReadOnlyList<string> features, string key)
    {
        foreach (string feature in features)
        {
            if (feature == key) return true;
        }
        return false;
    }

    private static void Row(string title, Result[] results)
    {
        int pass = 0, fail = 0, notImplemented = 0, project = 0;
        foreach (Result result in results)
        {
            switch (result.Status)
            {
                case Status.Pass:
                    pass++;
                    break;
                case Status.Fail:
                    fail++;
                    break;
                case Status.NotImplemented:
                    notImplemented++;
                    if (IsProjectSystem(result.Detail)) project++;
                    break;
            }
        }
        if (pass + fail + notImplemented > 0) Console.WriteLine($"{title,-42}{pass + fail + notImplemented,6}{pass,7}{fail,7}{notImplemented,11}{project,11}");
    }
}

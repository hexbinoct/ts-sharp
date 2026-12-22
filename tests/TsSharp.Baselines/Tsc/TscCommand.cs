// The `tsc` command: runs the tsc execute baselines (testdata/baselines/reference/tsc) through ts-sharp's execute
// package and compares them byte-exactly with the reference (Go: TestTsc* in tsc/internal/execute/tsctests).
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using TsSharp.Baselines.Infrastructure;

namespace TsSharp.Baselines.Tsc;

public static class TscCommand
{
    private const string Usage = """
        usage: TsSharp.Baselines tsc [options]

        Runs the tsc execute baselines (tsc/testdata/baselines/reference/<subfolder>) from the cases dumped by
        tests/fixtures/tsccases and compares them byte-exactly with the reference.

        options:
          --reference <path>     reference TypeScript checkout
          --filter <regex>       only cases whose "<subfolder>/<scenario>/<name>.js" matches
          --subfolder <name>     tsc (default), tsbuild, tscWatch or tsbuildWatch
          --max-parallel <n>     degree of parallelism (default: processor count)
          --out <dir>            write failing baselines here (default artifacts/tsc/local)
          --list                 print every case with its outcome
        """;

    /// <summary>Scenarios that need packages other lanes port; they are reported as skipped, not failed.</summary>
    internal static string SkipReason(TscCase c)
    {
        if (c.Subfolder != "tsc")
        {
            return "needs execute/build, watchmanager and fswatch (lane 19)";
        }
        static bool isBuild(string[] args) => args is { Length: > 0 } && args[0].ToLowerInvariant() is "-b" or "--b" or "-build" or "--build";
        if (isBuild(c.CommandLineArgs) || c.Edits.Exists(e => isBuild(e.CommandLineArgs)))
        {
            return "runs tsc --build, which needs execute/build (lane 19)";
        }
        if (c.Scenario.StartsWith("contentMapper", StringComparison.Ordinal))
        {
            return "needs the contentmapper host and contentmappertest (lane 17)";
        }
        if (c.Scenario == "generateTrace")
        {
            return "needs the tracing package (lane 17)";
        }
        return null;
    }

    public static int Execute(ReadOnlySpan<string> argSpan)
    {
        string[] args = argSpan.ToArray();
        string reference = null;
        Regex filter = null;
        string subfolder = "tsc";
        int maxParallel = Environment.ProcessorCount;
        string outDir = null;
        bool list = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException(a + " needs a value");
            switch (a)
            {
                case "--reference": reference = next(); break;
                case "--filter": filter = new Regex(next(), RegexOptions.CultureInvariant); break;
                case "--subfolder": subfolder = next(); break;
                case "--max-parallel": maxParallel = Math.Max(1, int.Parse(next(), CultureInfo.InvariantCulture)); break;
                case "--out": outDir = next(); break;
                case "--list": list = true; break;
                case "-h":
                case "--help":
                    Console.WriteLine(Usage);
                    return 0;
                default:
                    Console.Error.WriteLine("unknown option " + a);
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }

        string repoRoot = ReferenceLocator.FindRepoRoot();
        string referenceRoot = ReferenceLocator.FindReference(repoRoot, reference);
        string baselineRoot = Path.Combine(referenceRoot, "tsc", "testdata", "baselines", "reference");
        outDir ??= Path.Combine(repoRoot, "artifacts", "tsc", "local");
        var cases = TscCase.Load(Path.Combine(repoRoot, "tests", "fixtures", "tsccases", "cases.json"));
        cases = cases.FindAll(c => c.Subfolder == subfolder && (filter == null || filter.IsMatch(c.Name)));

        var outcomes = new ConcurrentDictionary<string, (string outcome, string detail)>();
        var queue = new ConcurrentQueue<TscCase>(cases);
        var threads = new List<Thread>();
        for (int t = 0; t < Math.Min(maxParallel, Math.Max(1, cases.Count)); t++)
        {
            var thread = new Thread(() =>
            {
                while (queue.TryDequeue(out var c))
                {
                    outcomes[c.Name] = runOne(c, baselineRoot, outDir);
                }
            }, 256 * 1024 * 1024);
            thread.Start();
            threads.Add(thread);
        }
        foreach (var thread in threads)
        {
            thread.Join();
        }

        int passed = 0, failed = 0, skipped = 0, crashed = 0;
        var byOutcome = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var c in cases)
        {
            var (outcome, detail) = outcomes[c.Name];
            switch (outcome)
            {
                case "pass": passed++; break;
                case "skip": skipped++; break;
                case "crash": crashed++; break;
                default: failed++; break;
            }
            if (list || outcome != "pass" && outcome != "skip")
            {
                Console.WriteLine($"{outcome,-5} {c.Name}{(detail != null ? "  " + detail : "")}");
            }
            if (outcome == "skip")
            {
                if (!byOutcome.TryGetValue(detail, out var names))
                {
                    byOutcome[detail] = names = [];
                }
                names.Add(c.Name);
            }
        }
        foreach (var (reason, names) in byOutcome)
        {
            Console.WriteLine($"skipped {names.Count}: {reason}");
        }
        int applicable = passed + failed + crashed;
        double rate = applicable == 0 ? 0 : 100.0 * passed / applicable;
        Console.WriteLine($"{subfolder}: {passed}/{applicable} passed ({rate.ToString("F1", CultureInfo.InvariantCulture)} %), {failed} differ, {crashed} crashed, {skipped} skipped");
        return failed + crashed == 0 ? 0 : 1;
    }

    private static (string outcome, string detail) runOne(TscCase c, string baselineRoot, string outDir)
    {
        string skip = SkipReason(c);
        if (skip != null)
        {
            return ("skip", skip);
        }
        string referencePath = Path.Combine(baselineRoot, c.Subfolder, c.Scenario, c.BaselineFileName);
        string localPath = Path.Combine(outDir, c.Subfolder, c.Scenario, c.BaselineFileName);
        string actual;
        try
        {
            actual = TscRunner.Run(c, out _);
        }
        catch (Exception e)
        {
            string message = e.GetType().Name + ": " + e.Message.Split('\n')[0];
            Directory.CreateDirectory(Path.GetDirectoryName(localPath));
            File.WriteAllText(localPath + ".crash.txt", e.ToString());
            return ("crash", message);
        }
        string expected = File.Exists(referencePath) ? GoText.ReadFile(referencePath) : null;
        if (expected == actual)
        {
            if (File.Exists(localPath))
            {
                File.Delete(localPath);
            }
            return ("pass", null);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(localPath));
        File.WriteAllBytes(localPath, GoText.ToUtf8(actual));
        return ("diff", expected == null ? "no reference baseline" : null);
    }
}

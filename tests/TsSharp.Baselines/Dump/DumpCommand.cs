using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TsSharp.Baselines.Commands;
using TsSharp.Baselines.Harness;
using TsSharp.Baselines.Infrastructure;

namespace TsSharp.Baselines.Dump;

/// <summary>
/// `dump`: writes the scanner/parser/binder dumps of the Go oracle (tools/oracle, docs/ORACLE.md) from our own scanner and
/// parser, for every parse input listed in the oracle's manifests, into an identical tree
/// (&lt;out&gt;/&lt;mode&gt;/&lt;suite&gt;/&lt;test&gt;.txt) so that scripts/oracle_diff.py can compare them byte for byte.
/// </summary>
internal static class DumpCommand
{
    public const string Usage = """
        usage: TsSharp.Baselines dump [options]

          --mode <m>            tokens, ast, parsediag, parents, bind or all (= tokens,ast,parsediag,bind); comma lists
                                allowed (default all). parents: the parent-pointer check per input (see check-parents);
                                format: the edits of the formatter
          --filter <regex>      only test files whose base name (e.g. enumBasics.ts) matches
          --suite <name>        compiler, conformance or libs (repeatable; default all three)
          --files <dir>         also the suite "files": the oracle's -files directory
          --out <dir>           output root (default <repo>/artifacts/ours)
          --oracle <dir>        oracle output whose manifests list the inputs (default <repo>/artifacts/oracle, or
                                the main checkout's in a git worktree)
          --reference <path>    reference TypeScript checkout (for test files and tests/lib)
          --max-parallel <n>    worker threads (default: processor count)

        Without --filter, <out>/<mode>/<suite> is emptied first. Inputs whose text cannot be found or whose UTF-16
        length differs from the manifest are skipped and listed in <out>/dump-skipped.log.
        """;

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false);

    internal static readonly string[] s_allSuites = ["compiler", "conformance", "libs"];

    private sealed class Options
    {
        public DumpModes Modes;
        public Regex? Filter;
        public readonly List<string> Suites = [];
        public string? Out;
        public string? Oracle;
        public string? Reference;
        public string? Files;
        public int MaxParallel = Environment.ProcessorCount;
    }

    internal sealed record WorkItem(string Suite, string BaseName, string ManifestPath, string? TestFilePath);

    public static int Execute(ReadOnlySpan<string> args)
    {
        var o = new Options();
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next(ReadOnlySpan<string> args) => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
                switch (a)
                {
                    case "--mode": o.Modes |= ParseModes(Next(args)); break;
                    case "--filter": o.Filter = new Regex(Next(args), RegexOptions.CultureInvariant); break;
                    case "--suite":
                        string s = Next(args);
                        if (Array.IndexOf(s_allSuites, s) < 0) throw new ArgumentException("unknown suite " + s);
                        o.Suites.Add(s);
                        break;
                    case "--files": o.Files = Next(args); break;
                    case "--out": o.Out = Next(args); break;
                    case "--oracle": o.Oracle = Next(args); break;
                    case "--reference": o.Reference = Next(args); break;
                    case "--max-parallel": o.MaxParallel = Math.Max(1, int.Parse(Next(args), CultureInfo.InvariantCulture)); break;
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
        if (o.Modes == DumpModes.None) o.Modes = DumpModes.All;
        if (o.Suites.Count == 0) o.Suites.AddRange(s_allSuites);
        if (o.Files is not null) o.Suites.Add("files");

        RunContext ctx = RunContext.Create(new RunOptions { Reference = o.Reference });
        string oracle = ReferenceLocator.Normalize(Path.GetFullPath(o.Oracle ?? DefaultOracle(ctx)));
        string outRoot = ReferenceLocator.Normalize(Path.GetFullPath(o.Out ?? ctx.RepoRoot + "/artifacts/ours"));
        Console.WriteLine($"reference: {ctx.ReferencePath}");
        Console.WriteLine($"oracle:    {oracle}");
        Console.WriteLine($"out:       {outRoot}");
        if (!Directory.Exists(oracle + "/manifest"))
        {
            Console.Error.WriteLine($"no oracle manifests at {oracle}/manifest; run scripts/run_oracle.py or pass --oracle");
            return 2;
        }

        var sw = Stopwatch.StartNew();
        List<(DumpModes Mode, string Dir)> modeDirs = [];
        if ((o.Modes & DumpModes.Tokens) != 0) modeDirs.Add((DumpModes.Tokens, "tokens"));
        if ((o.Modes & DumpModes.Ast) != 0) modeDirs.Add((DumpModes.Ast, "ast"));
        if ((o.Modes & DumpModes.ParseDiag) != 0) modeDirs.Add((DumpModes.ParseDiag, "parsediag"));
        if ((o.Modes & DumpModes.Parents) != 0) modeDirs.Add((DumpModes.Parents, "parents"));
        if ((o.Modes & DumpModes.Bind) != 0) modeDirs.Add((DumpModes.Bind, "bind"));
        if ((o.Modes & DumpModes.Format) != 0) modeDirs.Add((DumpModes.Format, "format"));

        List<WorkItem> work = CollectWork(ctx, oracle, o.Suites, o.Filter, out int unmatched);
        foreach (string suite in o.Suites)
        {
            if (!Directory.Exists(oracle + "/manifest/" + suite)) continue;
            foreach ((DumpModes _, string modeDir) in modeDirs)
            {
                string target = outRoot + "/" + modeDir + "/" + suite;
                if (o.Filter is null && Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.CreateDirectory(target);
            }
        }

        // Run on dedicated threads with large stacks: the tree walks (and the parser) recurse as deep as the source
        // nests, which Go's growable stacks absorb.
        var inputs = new DumpInputs(ctx.TestDataPath, o.Files);
        var skipped = new ConcurrentBag<string>();
        var crashes = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var crashExamples = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var failures = new ConcurrentBag<string>();
        int next = -1, inputCount = 0, crashCount = 0, filesWritten = 0;
        int threadCount = Math.Min(o.MaxParallel, Math.Max(1, work.Count));
        var threads = new Thread[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            threads[t] = new Thread(() =>
            {
                for (int i; (i = Interlocked.Increment(ref next)) < work.Count;)
                {
                    WorkItem w = work[i];
                    try
                    {
                        (int n, int c) = DumpTest(w, o.Modes, modeDirs, outRoot, ctx.TestDataPath, inputs, skipped, crashes, crashExamples);
                        Interlocked.Add(ref inputCount, n);
                        Interlocked.Add(ref crashCount, c);
                        Interlocked.Increment(ref filesWritten);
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

        var skippedList = new List<string>(skipped);
        skippedList.Sort(string.CompareOrdinal);
        Directory.CreateDirectory(outRoot);
        File.WriteAllText(outRoot + "/dump-skipped.log", string.Join("\n", skippedList) + (skippedList.Count > 0 ? "\n" : ""), s_utf8);

        Console.WriteLine($"dump: modes={string.Join(",", modeDirs.ConvertAll(m => m.Dir))} test files={filesWritten}/{work.Count} inputs={inputCount} " +
                          $"skipped inputs={skippedList.Count} crashed inputs={crashCount} elapsed={sw.Elapsed.TotalSeconds:F2}s threads={threadCount}");
        if (unmatched > 0) Console.WriteLine($"  {unmatched} manifest(s) without a matching test file (their units were not found)");
        if (skippedList.Count > 0)
        {
            Console.WriteLine($"  skipped inputs (see {outRoot}/dump-skipped.log):");
            for (int i = 0; i < Math.Min(10, skippedList.Count); i++) Console.WriteLine("    " + skippedList[i]);
        }
        if (!crashes.IsEmpty)
        {
            var list = new List<KeyValuePair<string, int>>(crashes);
            list.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            Console.WriteLine($"  distinct crash messages: {list.Count}");
            for (int i = 0; i < Math.Min(10, list.Count); i++)
                Console.WriteLine($"    {list[i].Value,6} x {list[i].Key}   (e.g. {crashExamples[list[i].Key]})");
        }
        foreach (string f in failures) Console.WriteLine("  FAILED " + f);
        return failures.IsEmpty ? 0 : 1;
    }

    /// <summary>The work list: every manifest of the selected suites (sorted by name), matched to its test file.</summary>
    internal static List<WorkItem> CollectWork(RunContext ctx, string oracle, List<string> suites, Regex? filter, out int unmatched)
    {
        var work = new List<WorkItem>();
        unmatched = 0;
        foreach (string suite in suites)
        {
            string dir = oracle + "/manifest/" + suite;
            if (!Directory.Exists(dir)) continue;
            Dictionary<string, string>? testFiles = null;
            if (suite is not ("libs" or "files"))
            {
                testFiles = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string f in CompilerTestLoader.EnumerateTestFiles(ctx.TestDataPath, suite)) testFiles.TryAdd(HarnessPath.GetBaseFileName(f), f);
            }
            var manifests = new List<string>(Directory.EnumerateFiles(dir, "*.txt"));
            manifests.Sort(string.CompareOrdinal);
            foreach (string m in manifests)
            {
                string baseName = Path.GetFileName(m)[..^4];
                if (filter is not null && !filter.IsMatch(baseName)) continue;
                string? testPath = null;
                if (testFiles is not null && !testFiles.TryGetValue(baseName, out testPath)) unmatched++;
                work.Add(new WorkItem(suite, baseName, m, testPath));
            }
        }
        return work;
    }

    internal static string DefaultOracle(RunContext ctx)
    {
        string local = ctx.RepoRoot + "/artifacts/oracle";
        if (Directory.Exists(local + "/manifest")) return local;
        // In a git worktree the oracle output lives in the main checkout, next to its external/TypeScript.
        string? main = Path.GetDirectoryName(Path.GetDirectoryName(ctx.ReferencePath));
        return main is not null && Directory.Exists(main + "/artifacts/oracle/manifest") ? main + "/artifacts/oracle" : local;
    }

    private static DumpModes ParseModes(string s)
    {
        DumpModes m = DumpModes.None;
        foreach (string part in s.Split(','))
        {
            m |= part.Trim() switch
            {
                "tokens" => DumpModes.Tokens,
                "ast" => DumpModes.Ast,
                "parsediag" => DumpModes.ParseDiag,
                "parents" => DumpModes.Parents,
                "bind" => DumpModes.Bind,
                "format" => DumpModes.Format,
                "all" => DumpModes.All,
                _ => throw new ArgumentException("unknown mode " + part + " (tokens, ast, parsediag, parents, bind, format, all)"),
            };
        }
        return m;
    }

    /// <summary>dump.go writeCaseDumps for one test file. Returns (inputs dumped, inputs that crashed).</summary>
    private static (int Inputs, int Crashes) DumpTest(WorkItem w, DumpModes modes, List<(DumpModes Mode, string Dir)> modeDirs, string outRoot,
        string testDataPath, DumpInputs inputs, ConcurrentBag<string> skipped, ConcurrentDictionary<string, int> crashes,
        ConcurrentDictionary<string, string> crashExamples)
    {
        List<ManifestEntry> manifest = DumpInputs.ReadManifest(w.ManifestPath);
        DumpInputs.TestFiles? files = null;
        if (w.TestFilePath is not null)
        {
            CompilerTestCase c = CompilerTestLoader.Load(testDataPath, w.Suite, w.TestFilePath);
            files = DumpInputs.CollectFiles(c);
        }
        var outputs = new DumpOutputs(modes);
        int n = 0, crashed = 0;
        foreach (ManifestEntry e in manifest)
        {
            string? text = inputs.Resolve(e.FileName, files);
            if (text is null)
            {
                skipped.Add($"{w.Suite}/{w.BaseName}\t{e.FileName}\tno text found");
                continue;
            }
            if (text.Length != e.Length)
            {
                skipped.Add($"{w.Suite}/{w.BaseName}\t{e.FileName}\tUTF-16 length {text.Length}, manifest {e.Length}");
                continue;
            }
            n++;
            string? crash = DumpWriter.DumpFile(new DumpInput(e.FileName, e.ScriptKind, e.Jsx, e.Force, e.Length, text), outputs);
            if (crash is not null)
            {
                crashed++;
                crashes.AddOrUpdate(crash, 1, static (_, v) => v + 1);
                crashExamples.TryAdd(crash, w.Suite + "/" + w.BaseName + " " + e.FileName);
            }
        }
        foreach ((DumpModes mode, string dir) in modeDirs)
        {
            StringBuilder sb = mode switch
            {
                DumpModes.Tokens => outputs.Tokens!,
                DumpModes.Ast => outputs.Ast!,
                DumpModes.Parents => outputs.Parents!,
                DumpModes.Bind => outputs.Bind!,
                DumpModes.Format => outputs.Format!,
                _ => outputs.ParseDiag!,
            };
            WriteFile(outRoot + "/" + dir + "/" + w.Suite + "/" + w.BaseName + ".txt", sb);
        }
        return (n, crashed);
    }

    // Pure ASCII by construction (every non-ASCII code unit is escaped); UTF-8 without BOM keeps any slip visible.
    private static void WriteFile(string path, StringBuilder sb) => File.WriteAllText(path, sb.ToString(), s_utf8);
}

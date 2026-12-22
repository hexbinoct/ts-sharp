using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Baselines.Commands;
using TsSharp.Baselines.Harness;
using TsSharp.Baselines.Infrastructure;
using TsSharp.Core;
using TsSharp.Localization;
using TsSharp.TsPath;

namespace TsSharp.Baselines.Dump;

/// <summary>
/// `program` (M3 gate): builds, for every configuration of every test, the same Program as the Go oracle's `program`
/// mode (tools/oracle/program.go, docs/ORACLE.md) and writes the same dump (roots, files, ExplainFiles, program-level
/// diagnostics) to &lt;out&gt;/program/&lt;suite&gt;/&lt;test&gt;.txt, then compares with the oracle. With --trace it also
/// compares the module-resolution traces of configurations with traceResolution against the reference .trace.json
/// baselines.
/// </summary>
internal static partial class ProgramCommand
{
    public const string Usage = """
        usage: TsSharp.Baselines program [options]

          --filter <regex>      only test files whose base name matches
          --suite <name>        compiler or conformance (repeatable; default both)
          --out <dir>           output root (default <repo>/artifacts/ours)
          --oracle <dir>        oracle output with program/<suite>/<test>.txt (default <repo>/artifacts/oracle-local)
          --reference <path>    reference TypeScript checkout
          --max-parallel <n>    worker threads (default: processor count)
          --trace               also compare module-resolution traces with the reference .trace.json baselines
          --emit                also emit JS (configurations without declaration emit) and compare every output file
                                with its section of the reference .js baseline
          --dts                 the same for the configurations with declaration emit (.js and .d.ts outputs)
          --show <n>            differences to list (default 40)
        """;

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false);

    [GeneratedRegex(@"\.tsx?$", RegexOptions.CultureInvariant)]
    private static partial Regex TsExtension();

    private sealed class Options
    {
        public Regex? Filter;
        public readonly List<string> Suites = [];
        public string? Out;
        public string? Oracle;
        public string? Reference;
        public int MaxParallel = Environment.ProcessorCount;
        public bool Trace;
        public bool Emit;
        public bool Dts;
        public int Show = 40;
    }

    private sealed record WorkItem(string Suite, string FilePath, string BaseName);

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
                    case "--filter": o.Filter = new Regex(Next(args), RegexOptions.CultureInvariant); break;
                    case "--suite": o.Suites.Add(Next(args)); break;
                    case "--out": o.Out = Next(args); break;
                    case "--oracle": o.Oracle = Next(args); break;
                    case "--reference": o.Reference = Next(args); break;
                    case "--max-parallel": o.MaxParallel = Math.Max(1, int.Parse(Next(args), CultureInfo.InvariantCulture)); break;
                    case "--trace": o.Trace = true; break;
                    case "--emit": o.Emit = true; break;
                    case "--dts": o.Dts = true; break;
                    case "--show": o.Show = int.Parse(Next(args), CultureInfo.InvariantCulture); break;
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
        if (o.Suites.Count == 0) o.Suites.AddRange(CompilerTestLoader.Suites);

        RunContext ctx = RunContext.Create(new RunOptions { Reference = o.Reference });
        string oracle = ReferenceLocator.Normalize(Path.GetFullPath(o.Oracle ?? ctx.RepoRoot + "/artifacts/oracle-local"));
        string outRoot = ReferenceLocator.Normalize(Path.GetFullPath(o.Out ?? ctx.RepoRoot + "/artifacts/ours"));
        Console.WriteLine($"reference: {ctx.ReferencePath}");
        Console.WriteLine($"oracle:    {oracle}");
        Console.WriteLine($"out:       {outRoot}");

        var work = new List<WorkItem>();
        foreach (string suite in o.Suites)
        {
            string target = outRoot + "/program/" + suite;
            if (o.Filter is null && Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.CreateDirectory(target);
            foreach (string f in CompilerTestLoader.EnumerateTestFiles(ctx.TestDataPath, suite))
            {
                string baseName = HarnessPath.GetBaseFileName(f);
                if (o.Filter is not null && !o.Filter.IsMatch(baseName)) continue;
                work.Add(new WorkItem(suite, f, baseName));
            }
        }

        var sw = Stopwatch.StartNew();
        var failures = new ConcurrentBag<string>();
        var traceResults = new ConcurrentBag<(string Name, bool Pass, string Detail)>();
        var emitResults = new ConcurrentBag<(string Name, string Outcome, string Detail)>();
        int next = -1;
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
                        string? text = DumpCase(ctx, w, o.Trace, traceResults, o.Emit || o.Dts ? emitResults : null, o.Dts);
                        if (text is not null)
                        {
                            File.WriteAllText(outRoot + "/program/" + w.Suite + "/" + w.BaseName + ".txt", text, s_utf8);
                        }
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
        Console.WriteLine($"program: {work.Count} test files in {sw.Elapsed.TotalSeconds:F1}s ({threadCount} threads)");
        foreach (string f in failures) Console.WriteLine("  failure: " + f);

        int rc = Compare(o, oracle, outRoot, work);
        if (o.Trace) ReportTraces(o, outRoot, traceResults);
        if (o.Emit || o.Dts) ReportEmit(o, outRoot, emitResults);
        return rc;
    }

    /// <summary>tools/oracle/harness.go processCase, program part.</summary>
    private static string? DumpCase(RunContext ctx, WorkItem w, bool trace, ConcurrentBag<(string, bool, string)> traceResults, ConcurrentBag<(string, string, string)>? emitResults, bool declarations)
    {
        if (CompilerTestLoader.SkippedTests.Contains(w.BaseName)) return null;
        var sb = new StringBuilder();
        string content = GoText.ReadFile(w.FilePath);
        List<NamedTestConfiguration?> configurations;
        try
        {
            Dictionary<string, string> settings = TestCaseParser.ExtractCompilerSettings(content);
            var named = TestConfigurations.GetFileBasedTestConfigurations(settings, OptionTables.CompilerTestVaryBy);
            named.Sort(static (a, b) => CompilerTestLoader.CompareUtf8(a.Name, b.Name));
            configurations = named.Count == 0 ? [null] : named.ConvertAll<NamedTestConfiguration?>(static c => c);
        }
        catch (Exception e)
        {
            DumpProgram(sb, "*", StatusOf(e), null);
            return sb.ToString();
        }
        foreach (NamedTestConfiguration? config in configurations)
        {
            string configuredName = CompilerTestLoader.GetConfiguredName(w.BaseName, config);
            BuiltProgram built;
            try
            {
                built = ProgramBuilder.Build(ctx.TestDataPath, w.FilePath, content, config!, trace);
            }
            catch (Exception e)
            {
                DumpProgram(sb, configuredName, StatusOf(e), null);
                continue;
            }
            string line = "ok";
            try
            {
                ProgramBuilder.SkipUnsupportedCompilerOptions(built.Options);
            }
            catch (Exception e)
            {
                line = StatusOf(e);
            }
            DumpProgram(sb, configuredName, line, built);
            if (trace && line == "ok" && built.Options.TraceResolution.IsTrue())
            {
                CompareTrace(ctx, w, configuredName, built, traceResults);
            }
            if (emitResults is not null && line == "ok")
            {
                // The reference baselines ran the content mappers (harnessutil.CompileFilesEx); the oracle dumps did not.
                BuiltProgram emitBuilt = built;
                try
                {
                    if (built.UsesContentMappers)
                    {
                        emitBuilt = ProgramBuilder.Build(ctx.TestDataPath, w.FilePath, content, config!, false, runContentMappers: true);
                    }
                    CompareEmit(ctx, w, configuredName, emitBuilt, emitResults, declarations);
                }
                catch (Exception e)
                {
                    emitResults.Add((w.Suite + "/" + CompilerTestLoader.GetConfiguredName(w.BaseName, config) + " (content mappers)", "crash", FirstLine(e.GetType().Name + ": " + e.Message)));
                }
                finally
                {
                    emitBuilt.Close();
                }
            }
        }
        return sb.ToString();
    }

    private static string StatusOf(Exception e) => e switch
    {
        HarnessSkip s => "skip: " + s.Message,
        HarnessFatal or HarnessFatalException => "fatal",
        _ => "crash: " + FirstLine(e.GetType().Name + ": " + e.Message),
    };

    private static string FirstLine(string s)
    {
        int i = s.IndexOfAny(['\r', '\n']);
        if (i >= 0) s = s[..i];
        return s.Replace('\t', ' ');
    }

    /// <summary>tools/oracle/program.go dumpProgram.</summary>
    private static void DumpProgram(StringBuilder sb, string configuredName, string status, BuiltProgram? bp)
    {
        sb.Append("==== ").Append(DumpWriter.Quote(configuredName)).Append('\t').Append(DumpWriter.Quote(status)).Append('\n');
        if (bp?.Program is null) return;
        int mark = sb.Length;
        try
        {
            var p = bp.Program;
            RootedFilePath[] roots = bp.Config.FileNames() ?? [];
            sb.Append("roots ").Append(roots.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (RootedFilePath r in roots) sb.Append("  ").Append(DumpWriter.Quote(r.AsString())).Append('\n');
            SourceFile[] files = p.GetSourceFiles();
            sb.Append("files ").Append(files.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (SourceFile f in files) sb.Append("  ").Append(DumpWriter.Quote(f.FileName().AsString())).Append('\n');
            var explain = new StringWriter { NewLine = "\n" };
            p.ExplainFiles(Context.Background, explain, Locale.Default, bp.CurrentDirectory);
            string text = explain.ToString();
            string[] lines = text.Length == 0 ? [] : text[..^(text.EndsWith('\n') ? 1 : 0)].Split('\n');
            sb.Append("explain ").Append(lines.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (string l in lines) sb.Append("  ").Append(DumpWriter.Quote(l)).Append('\n');
            var diags = new List<Diagnostic>();
            diags.AddRange(bp.Config.GetConfigFileParsingDiagnostics() ?? []);
            diags.AddRange(p.GetProgramDiagnostics() ?? []);
            foreach (SourceFile f in files) diags.AddRange(p.GetIncludeProcessorDiagnostics(f) ?? []);
            sb.Append("diagnostics ").Append(diags.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (Diagnostic d in diags) DumpWriter.WriteDiagnosticLine(sb, "  ", "", d, null);
        }
        catch (Exception e)
        {
            // Go recovers mid-section and keeps what was written; keep ours too.
            _ = mark;
            sb.Append("!! crash: ").Append(DumpWriter.Quote(FirstLine(e.GetType().Name + ": " + e.Message))).Append('\n');
        }
    }

    private static void CompareTrace(RunContext ctx, WorkItem w, string configuredName, BuiltProgram built, ConcurrentBag<(string, bool, string)> results)
    {
        string baselineName = TsExtension().Replace(configuredName, ".trace.json");
        string referencePath = ctx.TestDataPath + "/baselines/reference/" + w.Suite + "/" + baselineName;
        string actual = built.Tracer?.ToString() ?? "";
        bool referenceExists = File.Exists(referencePath);
        if (actual.Length == 0)
        {
            results.Add((w.Suite + "/" + baselineName, !referenceExists, referenceExists ? "no trace, reference exists" : ""));
            return;
        }
        Directory.CreateDirectory(ctx.RepoRoot + "/artifacts/ours/trace/" + w.Suite);
        File.WriteAllText(ctx.RepoRoot + "/artifacts/ours/trace/" + w.Suite + "/" + baselineName, actual, s_utf8);
        if (!referenceExists)
        {
            results.Add((w.Suite + "/" + baselineName, false, "trace, no reference"));
            return;
        }
        string expected = File.ReadAllText(referencePath);
        bool pass = expected == actual || expected.Replace("\r\n", "\n") == actual;
        string detail = "";
        if (!pass)
        {
            string[] e = expected.Replace("\r\n", "\n").Split('\n');
            string[] a = actual.Split('\n');
            int k = 0;
            while (k < e.Length && k < a.Length && e[k] == a[k]) k++;
            detail = $"line {k + 1}: expected {(k < e.Length ? e[k] : "<eof>")} | actual {(k < a.Length ? a[k] : "<eof>")}";
        }
        results.Add((w.Suite + "/" + baselineName, pass, detail));
    }

    /// <summary>
    /// Emits the program and checks every emitted file against its "//// [name]" section of the reference .js baseline
    /// (tsbaseline.DoJSEmitBaseline writes each output as a header line followed by the file text). Without
    /// <paramref name="declarations"/> only configurations without declaration emit are checked (--emit); with it only
    /// those with declaration emit, .d.ts outputs included (--dts).
    /// </summary>
    private static void CompareEmit(RunContext ctx, WorkItem w, string configuredName, BuiltProgram built, ConcurrentBag<(string, string, string)> results, bool declarations)
    {
        var options = built.Options;
        if (options.NoEmit.IsTrue() || options.GetEmitDeclarations() != declarations || (!declarations && options.EmitDeclarationOnly.IsTrue())) return;
        string baselineName = TsExtension().Replace(configuredName, ".js");
        string referencePath = ctx.TestDataPath + "/baselines/reference/" + w.Suite + "/" + baselineName;
        if (!File.Exists(referencePath)) return;
        string name = w.Suite + "/" + baselineName;
        var outputs = new List<(string FileName, string Text)>();
        try
        {
            built.Program.Emit(Context.Background, new TsSharp.Compiling.EmitOptions
            {
                WriteFile = (fileName, text, data) =>
                {
                    outputs.Add((fileName.AsString(), text));
                    return null;
                },
            });
        }
        catch (Exception e)
        {
            string frame = "";
            foreach (string l in (e.StackTrace ?? "").Split('\n'))
            {
                if (l.Contains("TsSharp.", StringComparison.Ordinal)) { frame = l.Trim(); break; }
            }
            if (Environment.GetEnvironmentVariable("TSSHARP_STACK") is not null) Console.Error.WriteLine(name + ": " + e);
            results.Add((name, "crash", FirstLine(e.GetType().Name + ": " + e.Message) + " " + frame));
            return;
        }
        string reference = File.ReadAllText(referencePath);
        foreach (var (fileName, text) in outputs)
        {
            if (fileName.EndsWith(".map", StringComparison.Ordinal)) continue;
            // Every "//// [<base name>]" or (@fullEmitPaths) "//// [<path>/<base name>]" section is a candidate: several
            // outputs can share a base name, and inputs (e.g. .json) can have the same name as outputs.
            string baseName = HarnessPath.GetBaseFileName(fileName);
            var candidates = Regex.Matches(reference, @"//// \[(?:[^\]\r\n]*/)?" + Regex.Escape(baseName) + @"\]\r\n");
            if (candidates.Count == 0)
            {
                results.Add((name, "missing", baseName));
                return;
            }
            bool any = false;
            string expected = "";
            foreach (Match c in candidates)
            {
                expected = reference[(c.Index + c.Length)..];
                if (expected.StartsWith(text, StringComparison.Ordinal)) { any = true; break; }
            }
            if (!any)
            {
                int k = 0;
                while (k < text.Length && k < expected.Length && text[k] == expected[k]) k++;
                int lineStart = text.LastIndexOf('\n', Math.Max(0, Math.Min(k, text.Length - 1))) + 1;
                string ourLine = text[lineStart..].Split('\n')[0].TrimEnd('\r');
                string theirLine = expected[Math.Min(lineStart, expected.Length)..].Split('\n')[0].TrimEnd('\r');
                results.Add((name, "different", $"{baseName} at {k}: expected {theirLine} | actual {ourLine}"));
                return;
            }
        }
        results.Add((name, outputs.Count == 0 ? "nothing" : "ok", ""));
    }

    private static void ReportEmit(Options o, string outRoot, ConcurrentBag<(string Name, string Outcome, string Detail)> results)
    {
        var list = new List<(string Name, string Outcome, string Detail)>(results);
        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in list) counts[r.Outcome] = counts.GetValueOrDefault(r.Outcome) + 1;
        var parts = new List<string>();
        foreach (var (k, v) in counts) parts.Add($"{k} {v}");
        Console.WriteLine($"emit vs reference .js baselines ({(o.Dts ? "configurations with declaration emit, .d.ts included" : "configurations without declaration emit")}): {list.Count} checked: {string.Join(", ", parts)}");
        var lines = new List<string>();
        foreach (var r in list)
        {
            if (r.Outcome != "ok") lines.Add($"{r.Name}: {r.Outcome}: {r.Detail}");
        }
        File.WriteAllText(outRoot + "/emit-diff.txt", string.Join("\n", lines) + "\n", s_utf8);
        var crashKinds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in list)
        {
            if (r.Outcome == "crash") crashKinds[r.Detail] = crashKinds.GetValueOrDefault(r.Detail) + 1;
        }
        var top = new List<KeyValuePair<string, int>>(crashKinds);
        top.Sort(static (a, b) => b.Value.CompareTo(a.Value));
        for (int i = 0; i < Math.Min(15, top.Count); i++) Console.WriteLine($"  crash x{top[i].Value}: {top[i].Key}");
        for (int i = 0, shown = 0; i < lines.Count && shown < o.Show; i++)
        {
            if (lines[i].Contains(": different: ", StringComparison.Ordinal)) { Console.WriteLine("  " + lines[i]); shown++; }
        }
    }

    private static int Compare(Options o, string oracle, string outRoot, List<WorkItem> work)
    {
        int identical = 0, different = 0, missingOurs = 0, missingOracle = 0;
        var diffs = new List<string>();
        foreach (WorkItem w in work)
        {
            string ours = outRoot + "/program/" + w.Suite + "/" + w.BaseName + ".txt";
            string theirs = oracle + "/program/" + w.Suite + "/" + w.BaseName + ".txt";
            bool hasOurs = File.Exists(ours), hasTheirs = File.Exists(theirs);
            if (!hasOurs && !hasTheirs) continue;
            if (!hasOurs) { missingOurs++; diffs.Add($"{w.Suite}/{w.BaseName}: missing ours"); continue; }
            if (!hasTheirs) { missingOracle++; diffs.Add($"{w.Suite}/{w.BaseName}: missing oracle"); continue; }
            string a = File.ReadAllText(ours), b = File.ReadAllText(theirs);
            if (a == b) { identical++; continue; }
            different++;
            string[] al = a.Split('\n'), bl = b.Split('\n');
            int k = 0;
            while (k < al.Length && k < bl.Length && al[k] == bl[k]) k++;
            diffs.Add($"{w.Suite}/{w.BaseName}: line {k + 1}\n    oracle: {(k < bl.Length ? bl[k] : "<eof>")}\n    ours:   {(k < al.Length ? al[k] : "<eof>")}");
        }
        int total = identical + different + missingOurs + missingOracle;
        Console.WriteLine($"program dumps vs oracle: identical {identical}/{total}, different {different}, missing ours {missingOurs}, missing oracle {missingOracle}");
        File.WriteAllText(outRoot + "/program-diff.txt", string.Join("\n", diffs) + "\n", s_utf8);
        for (int i = 0; i < Math.Min(o.Show, diffs.Count); i++) Console.WriteLine("  " + diffs[i]);
        if (diffs.Count > 0) Console.WriteLine($"  (all differences: {outRoot}/program-diff.txt)");
        return different + missingOurs + missingOracle == 0 ? 0 : 1;
    }

    private static void ReportTraces(Options o, string outRoot, ConcurrentBag<(string Name, bool Pass, string Detail)> results)
    {
        var list = new List<(string Name, bool Pass, string Detail)>(results);
        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        int pass = list.FindAll(static r => r.Pass).Count;
        Console.WriteLine($"module resolution traces vs reference .trace.json: {pass}/{list.Count} identical ({(list.Count == 0 ? 0 : 100.0 * pass / list.Count):F1}%)" +
            $" ({list.FindAll(static r => r.Detail.Length == 0 && r.Pass).Count} with a trace or neither trace nor reference)");
        var lines = new List<string>();
        foreach (var r in list)
        {
            if (!r.Pass) lines.Add($"{r.Name}: {r.Detail}");
        }
        File.WriteAllText(outRoot + "/trace-diff.txt", string.Join("\n", lines) + "\n", s_utf8);
        for (int i = 0; i < Math.Min(o.Show, lines.Count); i++) Console.WriteLine("  " + lines[i]);
    }
}

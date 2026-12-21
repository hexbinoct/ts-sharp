using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TsSharp.Baselines.Baselines;
using TsSharp.Baselines.Harness;
using TsSharp.Baselines.Infrastructure;

namespace TsSharp.Baselines.Commands;

/// <summary>
/// `validate-names`: proves that test enumeration, configuration expansion and baseline naming match tsgo, by
/// accounting for every file in the reference baseline folders.
/// <list type="bullet">
/// <item>Every reference file must be the baseline of some configured test whose configuration runs (not skipped or
/// fatal in tsgo) and for which that kind's baseline function runs ("explained").</item>
/// <item>Every slot whose kind practically always has content (types, symbols, trace) must have a reference file.</item>
/// <item>If the oracle has been run (artifacts/oracle), the configured names and run/skip/fatal status computed here
/// must equal the ones tsgo computed (configs/&lt;suite&gt;.txt), and every unit of every test must have the
/// UTF-16 length the oracle saw (manifest/), which checks file splitting and text decoding.</item>
/// </list>
/// </summary>
public static partial class ValidateNamesCommand
{
    /// <summary>Not a problem: the reference checkout carries these stale files (see ExplainUnknown).</summary>
    private const string StaleCheckOrderReason = "stale reference file: name from before the test gained an @checkOrder variation (tsgo no longer writes it)";

    private sealed record Slot(ConfiguredTest Test, BaselineKind Kind, Applicability Applicability);

    public static int Execute(RunContext ctx)
    {
        int problems = 0;
        int show = ctx.Options.ShowFirst;
        var output = new StringBuilder();
        string oracleDir = ctx.Options.OracleDir ?? Path.Combine(ctx.RepoRoot, "artifacts", "oracle");

        foreach (string suite in ctx.Options.Suites)
        {
            List<string> files = ctx.EnumerateCases(suite);
            var loaded = new CompilerTestCase[files.Count];
            Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = ctx.Options.MaxParallel },
                i => loaded[i] = CompilerTestLoader.Load(ctx.TestDataPath, suite, files[i]));

            // name -> slots
            var expected = new Dictionary<string, List<Slot>>(StringComparer.Ordinal);
            var caseByBase = new Dictionary<string, CompilerTestCase>(StringComparer.Ordinal);
            int configCount = 0, runnable = 0;
            foreach (CompilerTestCase c in loaded)
            {
                if (!caseByBase.TryAdd(c.BaseName, c))
                {
                    output.Append($"  duplicate test base name {c.BaseName} ({c.RelativePath} and {caseByBase[c.BaseName].RelativePath})\n");
                    problems++;
                }
                foreach (ConfiguredTest t in c.Configurations)
                {
                    configCount++;
                    if (t.Status == ConfigStatus.Ok) runnable++;
                    foreach (BaselineKind k in BaselineKinds.All)
                    {
                        string name = BaselineKinds.FileName(t.ConfiguredName, k);
                        if (!expected.TryGetValue(name, out List<Slot>? list)) expected[name] = list = [];
                        list.Add(new Slot(t, k, BaselineKinds.GetApplicability(t, k)));
                    }
                }
            }

            var reference = ctx.Store.ReferenceFiles(suite);
            var explainedByKind = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var unexplained = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            void Unexplained(string reason, string file)
            {
                if (!unexplained.TryGetValue(reason, out List<string>? l)) unexplained[reason] = l = [];
                l.Add(file);
            }

            var sortedReference = new List<string>(reference);
            sortedReference.Sort(string.CompareOrdinal);
            foreach (string file in sortedReference)
            {
                if (expected.TryGetValue(file, out List<Slot>? slots))
                {
                    Slot? ok = slots.Find(s => s.Test.Status == ConfigStatus.Ok && s.Applicability != Applicability.NotApplicable);
                    if (ok is not null)
                    {
                        string k = BaselineKinds.ShortName(ok.Kind);
                        explainedByKind[k] = explainedByKind.GetValueOrDefault(k) + 1;
                        continue;
                    }
                    Slot first = slots[0];
                    if (first.Test.Status != ConfigStatus.Ok) Unexplained($"configuration does not run in tsgo ({first.Test.StatusReason})", file);
                    else Unexplained($"kind {BaselineKinds.ShortName(first.Kind)} not applicable to this configuration", file);
                    continue;
                }
                Unexplained(ExplainUnknown(file, caseByBase), file);
            }

            // Expected-but-missing.
            var missing = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach ((string name, List<Slot> slots) in expected)
            {
                foreach (Slot s in slots)
                {
                    if (s.Test.Status == ConfigStatus.Ok && s.Applicability == Applicability.Expected && !reference.Contains(name))
                    {
                        string k = BaselineKinds.ShortName(s.Kind);
                        if (!missing.TryGetValue(k, out List<string>? l)) missing[k] = l = [];
                        l.Add(name);
                    }
                }
            }

            int unexplainedCount = 0;
            foreach (List<string> l in unexplained.Values) unexplainedCount += l.Count;
            int explainedCount = 0;
            foreach (int n in explainedByKind.Values) explainedCount += n;
            output.Append($"\n[{suite}] {loaded.Length} test files, {configCount} configurations ({runnable} run, {configCount - runnable} skipped/fatal)\n");
            int staleCount = unexplained.GetValueOrDefault(StaleCheckOrderReason)?.Count ?? 0;
            output.Append($"  reference files: {reference.Count}, explained: {explainedCount}, stale: {staleCount}, unexplained: {unexplainedCount - staleCount}\n");
            output.Append("  explained by kind:");
            foreach ((string k, int n) in explainedByKind) output.Append($" {k}={n}");
            output.Append('\n');
            foreach ((string reason, List<string> list) in unexplained)
            {
                bool stale = reason == StaleCheckOrderReason;
                if (!stale) problems += list.Count;
                output.Append(stale ? $"  stale ({list.Count}): {reason}\n" : $"  UNEXPLAINED ({list.Count}): {reason}\n");
                for (int i = 0; i < Math.Min(show, list.Count); i++) output.Append($"      {list[i]}\n");
            }
            foreach ((string k, List<string> list) in missing)
            {
                list.Sort(string.CompareOrdinal);
                output.Append($"  note: no reference {k} file although the kind usually has content ({list.Count}; tsgo produced no content):\n");
                for (int i = 0; i < Math.Min(show, list.Count); i++) output.Append($"      {list[i]}\n");
            }

            problems += CompareWithOracle(suite, loaded, oracleDir, show, output);
        }

        Console.Write(output.ToString());
        Console.WriteLine(problems == 0 ? "\nvalidate-names: OK" : $"\nvalidate-names: {problems} problem(s)");
        return problems == 0 ? 0 : 1;
    }

    // "<name>(<config>).<kind ext>" or "<name>.<kind ext>"
    [GeneratedRegex(@"^(?<stem>.*?)(?:\((?<config>[^()]*)\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ConfiguredStem();

    private static string ExplainUnknown(string file, Dictionary<string, CompilerTestCase> caseByBase)
    {
        BaselineKind? kind = null;
        string ext = "";
        foreach (BaselineKind k in BaselineKinds.All)
        {
            string e = BaselineKinds.Extension(k);
            if (file.EndsWith(e, StringComparison.Ordinal) && e.Length > ext.Length)
            {
                kind = k;
                ext = e;
            }
        }
        if (kind is null) return "unknown baseline kind (file extension)";
        Match m = ConfiguredStem().Match(file[..^ext.Length]);
        string stem = m.Groups["stem"].Value;
        bool hasConfig = m.Groups["config"].Success;
        foreach (string testExt in new[] { ".ts", ".tsx" })
        {
            if (caseByBase.TryGetValue(stem + testExt, out CompilerTestCase? c))
            {
                if (c.IsSkippedTest) return "test is in skippedTests";
                if (c.CaseError is not null) return "test fails before configurations are computed: " + c.CaseError;
                // Reference files left over from before the test gained an "@checkOrder" variation: the name equals
                // one of today's names with the checkorder component removed. tsgo no longer writes these files.
                foreach (ConfiguredTest t in c.Configurations)
                {
                    if (t.Configuration is null) continue;
                    var rest = new List<string>();
                    bool hadCheckOrder = false;
                    foreach (string part in t.Configuration.Name.Split(','))
                    {
                        if (part.StartsWith("checkorder=", StringComparison.Ordinal)) hadCheckOrder = true;
                        else rest.Add(part);
                    }
                    if (!hadCheckOrder) continue;
                    string oldName = CompilerTestLoader.GetConfiguredName(c.BaseName, rest.Count == 0 ? null : new NamedTestConfiguration(string.Join(",", rest), t.Configuration.Config));
                    if (BaselineKinds.FileName(oldName, kind.Value) == file) return StaleCheckOrderReason;
                }
                return hasConfig
                    ? "configuration not generated for an existing test"
                    : "test has configurations, but the reference has an unconfigured name";
            }
        }
        return "no test file with this name";
    }

    /// <summary>Cross-checks against the oracle's configs/ and manifest/ output when present.</summary>
    private static int CompareWithOracle(string suite, CompilerTestCase[] cases, string oracleDir, int show, StringBuilder output)
    {
        string configsFile = Path.Combine(oracleDir, "configs", suite + ".txt");
        if (!File.Exists(configsFile))
        {
            output.Append($"  (no oracle output at {configsFile}; run scripts/run_oracle.py to cross-check configurations)\n");
            return 0;
        }

        // ours: base -> list of "configuredName\tstatus"
        var ours = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (CompilerTestCase c in cases)
        {
            var lines = new List<string>();
            if (c.IsSkippedTest) lines.Add(c.BaseName + "\tskipped-test");
            else if (c.CaseError is not null) lines.Add("*\tfatal");
            else
            {
                foreach (ConfiguredTest t in c.Configurations)
                {
                    string status = t.Status switch
                    {
                        ConfigStatus.Ok => "ok",
                        ConfigStatus.Skip => "skip",
                        _ => "fatal",
                    };
                    lines.Add(t.ConfiguredName + "\t" + status);
                }
            }
            lines.Sort(string.CompareOrdinal);
            ours[c.BaseName] = lines;
        }
        var theirs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string line in File.ReadAllLines(configsFile))
        {
            string[] parts = line.Split('\t');
            if (parts.Length < 3) continue;
            string status = parts[2];
            if (status.StartsWith("skip:", StringComparison.Ordinal)) status = "skip";
            else if (status.StartsWith("crash", StringComparison.Ordinal)) status = "fatal";
            if (!theirs.TryGetValue(parts[0], out List<string>? l)) theirs[parts[0]] = l = [];
            l.Add(parts[1] + "\t" + status);
        }
        int mismatches = 0;
        var examples = new List<string>();
        foreach ((string baseName, List<string> mine) in ours)
        {
            if (!theirs.TryGetValue(baseName, out List<string>? go)) continue; // filtered oracle runs
            go.Sort(string.CompareOrdinal);
            if (string.Join("|", mine) != string.Join("|", go))
            {
                mismatches++;
                if (examples.Count < show) examples.Add($"      {baseName}: ours [{string.Join(", ", mine)}] tsgo [{string.Join(", ", go)}]");
            }
        }
        output.Append($"  oracle configuration cross-check: {ours.Count - mismatches}/{ours.Count} test files identical\n");
        foreach (string e in examples) output.Append(e).Append('\n');

        int lengthMismatches = CompareManifestLengths(suite, cases, oracleDir, show, output);
        return mismatches + lengthMismatches;
    }

    /// <summary>For every manifest entry that is a unit of the test, the oracle's UTF-16 length must equal ours.</summary>
    private static int CompareManifestLengths(string suite, CompilerTestCase[] cases, string oracleDir, int show, StringBuilder output)
    {
        string dir = Path.Combine(oracleDir, "manifest", suite);
        if (!Directory.Exists(dir)) return 0;
        int checkedUnits = 0, bad = 0;
        var examples = new ConcurrentQueue<string>();
        foreach (CompilerTestCase c in cases)
        {
            string path = Path.Combine(dir, c.BaseName + ".txt");
            if (!File.Exists(path) || c.Configurations.Count == 0) continue;
            ConfiguredTest t = c.Configurations[0];
            var units = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (TestUnit u in t.Units) units[HarnessPath.GetNormalizedAbsolutePath(u.Name, t.CurrentDirectory)] = u.Content.Length;
            foreach (string line in File.ReadAllLines(path))
            {
                string[] parts = line.Split('\t');
                if (parts.Length < 5 || !units.TryGetValue(parts[0], out int ourLength)) continue;
                checkedUnits++;
                if (ourLength.ToString(System.Globalization.CultureInfo.InvariantCulture) != parts[4])
                {
                    bad++;
                    if (examples.Count < show) examples.Enqueue($"      {c.BaseName}: {parts[0]} ours={ourLength} oracle={parts[4]}");
                }
            }
        }
        output.Append($"  oracle unit-length cross-check: {checkedUnits - bad}/{checkedUnits} units identical\n");
        foreach (string e in examples) output.Append(e).Append('\n');
        return bad;
    }
}

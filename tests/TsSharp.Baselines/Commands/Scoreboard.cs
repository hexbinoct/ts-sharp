using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using TsSharp.Baselines.Baselines;

namespace TsSharp.Baselines.Commands;

/// <summary>Counts for one baseline kind (optionally within one suite).</summary>
public sealed class KindCounts
{
    /// <summary>Applicable (configured test, kind) slots.</summary>
    public int Total { get; set; }
    /// <summary>Byte-identical to the reference, or absent on both sides.</summary>
    public int Pass { get; set; }
    public int Fail { get; set; }
    /// <summary>The producer threw.</summary>
    public int Crash { get; set; }
    /// <summary>Slots for which a reference file exists.</summary>
    public int WithReference { get; set; }
    /// <summary>Passing slots for which a reference file exists (the number that measures real progress).</summary>
    public int PassWithReference { get; set; }
    /// <summary>Slots produced while a part of the pipeline that is not ported yet was skipped (declaration emit,
    /// incremental programs).</summary>
    public int Approximate { get; set; }

    public void Add(SlotResult r)
    {
        Total++;
        if (r.Approximate) Approximate++;
        if (r.ReferenceExists) WithReference++;
        switch (r.Outcome)
        {
            case SlotOutcome.Pass:
                Pass++;
                if (r.ReferenceExists) PassWithReference++;
                break;
            case SlotOutcome.Fail: Fail++; break;
            case SlotOutcome.Crash: Crash++; break;
        }
    }
}

/// <summary>artifacts/scoreboard.json + docs/SCOREBOARD.md.</summary>
public sealed class Scoreboard
{
    public string Producer { get; set; } = "";
    public string Generated { get; set; } = "";
    public int Cases { get; set; }
    public int Configurations { get; set; }
    public int SkippedConfigurations { get; set; }
    public double Seconds { get; set; }
    /// <summary>kind short name → counts (all suites).</summary>
    public SortedDictionary<string, KindCounts> Kinds { get; } = new(StringComparer.Ordinal);
    /// <summary>suite → kind short name → counts.</summary>
    public SortedDictionary<string, SortedDictionary<string, KindCounts>> Suites { get; } = new(StringComparer.Ordinal);
    /// <summary>"suite/file" of every passing slot that has a reference file (used for the regression list).</summary>
    public List<string> PassingWithReference { get; } = [];
    public List<CrashRecord> Crashes { get; } = [];

    public static Scoreboard Build(string producer, RunContext ctx, IEnumerable<SlotResult> slots, IEnumerable<CrashRecord> crashes,
        int cases, int configs, int skippedConfigs, TimeSpan elapsed)
    {
        var s = new Scoreboard
        {
            Producer = producer,
            Generated = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
            Cases = cases,
            Configurations = configs,
            SkippedConfigurations = skippedConfigs,
            Seconds = Math.Round(elapsed.TotalSeconds, 1),
        };
        foreach (BaselineKind k in BaselineKinds.All)
        {
            if (ctx.Options.Kinds.Contains(k)) s.Kinds[BaselineKinds.ShortName(k)] = new KindCounts();
        }
        foreach (string suite in ctx.Options.Suites)
        {
            var perKind = new SortedDictionary<string, KindCounts>(StringComparer.Ordinal);
            foreach (string k in s.Kinds.Keys) perKind[k] = new KindCounts();
            s.Suites[suite] = perKind;
        }
        foreach (SlotResult r in slots)
        {
            string k = BaselineKinds.ShortName(r.Kind);
            s.Kinds[k].Add(r);
            s.Suites[r.Suite][k].Add(r);
            if (r.Outcome == SlotOutcome.Pass && r.ReferenceExists) s.PassingWithReference.Add(r.Suite + "/" + r.FileName);
        }
        s.PassingWithReference.Sort(string.CompareOrdinal);
        s.Crashes.AddRange(crashes);
        s.Crashes.Sort(static (a, b) => string.CompareOrdinal(a.Suite + "/" + a.ConfiguredName, b.Suite + "/" + b.ConfiguredName));
        return s;
    }

    // ---------------------------------------------------------------- JSON

    public void Save(string path)
    {
        using var stream = File.Create(path);
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        w.WriteStartObject();
        w.WriteString("producer", Producer);
        w.WriteString("generated", Generated);
        w.WriteNumber("cases", Cases);
        w.WriteNumber("configurations", Configurations);
        w.WriteNumber("skippedConfigurations", SkippedConfigurations);
        w.WriteNumber("seconds", Seconds);
        w.WritePropertyName("kinds");
        WriteKinds(w, Kinds);
        w.WritePropertyName("suites");
        w.WriteStartObject();
        foreach ((string suite, SortedDictionary<string, KindCounts> kinds) in Suites)
        {
            w.WritePropertyName(suite);
            WriteKinds(w, kinds);
        }
        w.WriteEndObject();
        w.WritePropertyName("crashes");
        w.WriteStartArray();
        foreach (CrashRecord c in Crashes)
        {
            w.WriteStartObject();
            w.WriteString("suite", c.Suite);
            w.WriteString("test", c.ConfiguredName);
            w.WriteString("kind", c.Kind);
            w.WriteString("message", c.Message);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WritePropertyName("passingWithReference");
        w.WriteStartArray();
        foreach (string p in PassingWithReference) w.WriteStringValue(p);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteKinds(Utf8JsonWriter w, SortedDictionary<string, KindCounts> kinds)
    {
        w.WriteStartObject();
        foreach ((string name, KindCounts c) in kinds)
        {
            w.WritePropertyName(name);
            w.WriteStartObject();
            w.WriteNumber("total", c.Total);
            w.WriteNumber("pass", c.Pass);
            w.WriteNumber("fail", c.Fail);
            w.WriteNumber("crash", c.Crash);
            w.WriteNumber("withReference", c.WithReference);
            w.WriteNumber("passWithReference", c.PassWithReference);
            w.WriteNumber("approximate", c.Approximate);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    public static Scoreboard? TryLoad(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement root = doc.RootElement;
            var s = new Scoreboard
            {
                Producer = root.GetProperty("producer").GetString() ?? "",
                Generated = root.GetProperty("generated").GetString() ?? "",
            };
            ReadKinds(root.GetProperty("kinds"), s.Kinds);
            foreach (JsonProperty suite in root.GetProperty("suites").EnumerateObject())
            {
                var kinds = new SortedDictionary<string, KindCounts>(StringComparer.Ordinal);
                ReadKinds(suite.Value, kinds);
                s.Suites[suite.Name] = kinds;
            }
            if (root.TryGetProperty("passingWithReference", out JsonElement passing))
            {
                foreach (JsonElement p in passing.EnumerateArray()) s.PassingWithReference.Add(p.GetString() ?? "");
            }
            return s;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static void ReadKinds(JsonElement e, SortedDictionary<string, KindCounts> into)
    {
        foreach (JsonProperty p in e.EnumerateObject())
        {
            into[p.Name] = new KindCounts
            {
                Total = p.Value.GetProperty("total").GetInt32(),
                Pass = p.Value.GetProperty("pass").GetInt32(),
                Fail = p.Value.GetProperty("fail").GetInt32(),
                Crash = p.Value.GetProperty("crash").GetInt32(),
                WithReference = p.Value.GetProperty("withReference").GetInt32(),
                PassWithReference = p.Value.GetProperty("passWithReference").GetInt32(),
                Approximate = p.Value.TryGetProperty("approximate", out JsonElement a) ? a.GetInt32() : 0,
            };
        }
    }

    // ---------------------------------------------------------------- Markdown

    private static string Delta(int now, int? before)
    {
        if (before is null) return "";
        int d = now - before.Value;
        return d == 0 ? " (+0)" : d > 0 ? $" (+{d})" : $" ({d})";
    }

    private static string Percent(int part, int whole) =>
        whole == 0 ? "-" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static void Table(StringBuilder sb, SortedDictionary<string, KindCounts> kinds, SortedDictionary<string, KindCounts>? previous)
    {
        sb.Append("| Kind | Total | Pass | Fail | Crash | With reference | Pass with reference | % of reference | Approx. |\n");
        sb.Append("|------|------:|-----:|-----:|------:|---------------:|--------------------:|---------------:|--------:|\n");
        foreach (BaselineKind k in BaselineKinds.All)
        {
            string name = BaselineKinds.ShortName(k);
            if (!kinds.TryGetValue(name, out KindCounts? c)) continue;
            KindCounts? p = previous?.GetValueOrDefault(name);
            sb.Append($"| {name} ({BaselineKinds.Extension(k)}) | {c.Total} | {c.Pass}{Delta(c.Pass, p?.Pass)} | {c.Fail}{Delta(c.Fail, p?.Fail)} | {c.Crash}{Delta(c.Crash, p?.Crash)} | {c.WithReference} | {c.PassWithReference}{Delta(c.PassWithReference, p?.PassWithReference)} | {Percent(c.PassWithReference, c.WithReference)} | {c.Approximate} |\n");
        }
    }

    public string ToMarkdown(Scoreboard? previous)
    {
        var sb = new StringBuilder();
        sb.Append("# Scoreboard\n\n");
        sb.Append("<!-- Generated by `dotnet run --project tests/TsSharp.Baselines -- run`. Do not edit by hand. -->\n\n");
        sb.Append($"Producer: `{Producer}` · generated {Generated} · {Cases} test files, {Configurations} configurations ");
        sb.Append($"({SkippedConfigurations} skipped/fatal in tsgo too) · {Seconds.ToString(CultureInfo.InvariantCulture)} s\n\n");
        sb.Append("\"Pass\" = byte-identical to the reference baseline, or absent on both sides. ");
        sb.Append("\"Pass with reference\" counts only slots where the reference file exists — the number that measures progress. ");
        sb.Append("\"Approx.\" counts slots produced while a part of the pipeline that is not ported yet was skipped (the declarations ");
        sb.Append("transformer is a shim until lane 16 lands: no .d.ts output, no declaration diagnostics; incremental programs are not ported).");
        if (previous is not null) sb.Append($" Deltas are against the previous run ({previous.Generated}).");
        sb.Append("\n\n## All suites\n\n");
        Table(sb, Kinds, previous?.Kinds);
        foreach ((string suite, SortedDictionary<string, KindCounts> kinds) in Suites)
        {
            sb.Append($"\n## {suite}\n\n");
            Table(sb, kinds, previous?.Suites.GetValueOrDefault(suite));
        }

        if (previous is not null)
        {
            var now = new HashSet<string>(PassingWithReference, StringComparer.Ordinal);
            var regressions = previous.PassingWithReference.FindAll(p => !now.Contains(p));
            sb.Append($"\n## Regressions ({regressions.Count})\n\n");
            if (regressions.Count == 0) sb.Append("None.\n");
            for (int i = 0; i < Math.Min(regressions.Count, 100); i++) sb.Append($"- `{regressions[i]}`\n");
            if (regressions.Count > 100) sb.Append($"- … and {regressions.Count - 100} more\n");
        }

        sb.Append($"\n## Crashes ({Crashes.Count})\n\n");
        if (Crashes.Count == 0) sb.Append("None.\n");
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (CrashRecord c in Crashes) groups[CrashCause(c.Message)] = groups.GetValueOrDefault(CrashCause(c.Message)) + 1;
        var top = new List<KeyValuePair<string, int>>(groups);
        top.Sort(static (a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
        if (top.Count > 0)
        {
            sb.Append("By cause (top 25):\n\n| Count | Cause |\n|------:|-------|\n");
            for (int i = 0; i < Math.Min(25, top.Count); i++) sb.Append($"| {top[i].Value} | {top[i].Key.Replace("|", "\\|")} |\n");
            sb.Append("\nFirst 50:\n\n");
        }
        for (int i = 0; i < Math.Min(Crashes.Count, 50); i++)
        {
            CrashRecord c = Crashes[i];
            sb.Append($"- `{c.Suite}/{c.ConfiguredName}` ({c.Kind}): {c.Message.Replace("|", "\\|")}\n");
        }
        if (Crashes.Count > 50) sb.Append($"- … and {Crashes.Count - 50} more (see artifacts/scoreboard.json)\n");
        return sb.ToString();
    }

    /// <summary>A crash message without the test-specific parts (for grouping): the exception type, the first part of
    /// its message and the first frame.</summary>
    public static string CrashCause(string message)
    {
        int bar = message.IndexOf(" | ", StringComparison.Ordinal);
        string head = bar < 0 ? message : message[..bar];
        string frame = bar < 0 ? "" : message[(bar + 3)..];
        int inIdx = frame.IndexOf(" in ", StringComparison.Ordinal);
        if (inIdx >= 0) frame = frame[..inIdx];
        if (head.Length > 120) head = head[..120] + "…";
        return frame.Length == 0 ? head : head + " | " + frame;
    }

    public string ToConsoleSummary(Scoreboard? previous)
    {
        var sb = new StringBuilder();
        sb.Append($"{Cases} files, {Configurations} configurations ({SkippedConfigurations} skipped/fatal), {Seconds.ToString(CultureInfo.InvariantCulture)} s, producer '{Producer}'\n");
        sb.Append($"{"kind",-14}{"total",8}{"pass",8}{"fail",8}{"crash",7}{"withRef",9}{"passRef",9}{"%",7}{"approx",8}\n");
        foreach ((string name, KindCounts c) in Kinds)
        {
            KindCounts? p = previous?.Kinds.GetValueOrDefault(name);
            sb.Append($"{name,-14}{c.Total,8}{c.Pass,8}{c.Fail,8}{c.Crash,7}{c.WithReference,9}{c.PassWithReference,9}{Percent(c.PassWithReference, c.WithReference),7}{c.Approximate,8}{Delta(c.PassWithReference, p?.PassWithReference)}\n");
        }
        return sb.ToString();
    }
}

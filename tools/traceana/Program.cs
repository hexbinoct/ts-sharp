using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Analysis;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

// traceana <file.nettrace> [topN]: GC statistics and allocation by type (AllocationTick samples) of a trace taken
// with `dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x1:5 -- <JIT build of tssharp> ...`.
// traceana <file.nettrace> [topN] --sites [closures|large|TYPE-SUBSTRING]: allocation by (type, allocating method) from the
// events' stacks (EventPipe collects them by default), optionally only closures/delegates, objects of the
// large object heap, or types containing the substring. Set DOTNET_JitObjectStackAllocation=0 for the traced process so the JIT's escape analysis does not hide
// allocations that NativeAOT makes.
// With --callers N, methods of .NET and helpers such as lists are skipped, and the first N functions after them are shown.
// traceana <file.nettrace> --gcs: every collection, with its cause, its pauses, and what kept the survivors alive. Works for
// an executable of NativeAOT, too, if it is published with -p:EventSourceSupport=true: run it with DOTNET_EnableEventPipe=1,
// DOTNET_EventPipeConfig=Microsoft-Windows-DotNETRuntime:0x1:4 and DOTNET_EventPipeOutputPath=<file.nettrace>.
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: traceana <file.nettrace> [topN] [--sites [closures|large|TYPE-SUBSTRING] [--callers N]] [--gcs]");
    return 2;
}
var file = args[0];
int top = args.Length > 1 && !args[1].StartsWith("--") ? int.Parse(args[1]) : 30;
var sitesAt = Array.IndexOf(args, "--sites");
if (sitesAt >= 0)
{
    int callersAt = Array.IndexOf(args, "--callers");
    var filter = sitesAt + 1 < args.Length && !args[sitesAt + 1].StartsWith("--") ? args[sitesAt + 1] : null;
    return AllocationSites.Run(file, top, filter, callersAt >= 0 ? int.Parse(args[callersAt + 1]) : 0);
}
using var source = new EventPipeEventSource(file);
source.NeedLoadedDotNetRuntimes();
var byType = new Dictionary<string, (long bytes, long ticks)>();
long tickBytes = 0;
source.Clr.GCAllocationTick += e =>
{
    var name = e.TypeName ?? "?";
    long amount = e.AllocationAmount64;
    byType.TryGetValue(name, out var v);
    byType[name] = (v.bytes + amount, v.ticks + 1);
    tickBytes += amount;
};
double firstTs = -1, lastTs = 0;
source.AllEvents += e => { if (firstTs < 0) firstTs = e.TimeStampRelativeMSec; lastTs = e.TimeStampRelativeMSec; };
source.Process();
foreach (var proc in source.Processes())
{
    var rt = proc.LoadedDotNetRuntime();
    if (rt == null) continue;
    var gcs = rt.GC.GCs;
    if (gcs.Count == 0) continue;
    var st = rt.GC.Stats();
    Console.WriteLine($"process {proc.ProcessID} {proc.Name}: trace span {(lastTs - firstTs) / 1000:F2}s");
    Console.WriteLine($"  GCs: {gcs.Count}  total pause {st.TotalPauseTimeMSec / 1000:F2}s  max pause {st.MaxPauseDurationMSec:F1}ms  " +
                      $"allocated {st.TotalAllocatedMB / 1024:F2}GB  max heap {st.MaxSizePeakMB:F0}MB  " +
                      $"pause/span {st.TotalPauseTimeMSec / (lastTs - firstTs) * 100:F1}%");
    foreach (var gen in new[] { 0, 1, 2 })
    {
        var g = rt.GC.Generations()[gen];
        Console.WriteLine($"  gen{gen}: count {g.Count}  pause {g.TotalPauseTimeMSec / 1000:F2}s  mean pause {g.MeanPauseDurationMSec:F1}ms  " +
                          $"promoted {g.TotalPromotedMB / 1024:F2}GB  background {gcs.Count(x => x.Generation == gen && x.Type == GCType.BackgroundGC)}");
    }
    if (args.Contains("--gcs"))
    {
        foreach (var gc in gcs)
        {
            var marked = new SortedDictionary<string, long>();
            foreach (var heap in gc.PerHeapMarkTimes?.Values.ToArray() ?? [])
            {
                for (int i = 0; i < heap.MarkPromoted.Length; i++)
                {
                    if (heap.MarkPromoted[i] <= 0) continue;
                    var root = ((MarkRootType)i).ToString();
                    marked.TryGetValue(root, out var bytes);
                    marked[root] = bytes + heap.MarkPromoted[i];
                }
            }
            Console.WriteLine($"  #{gc.Number,-3} {gc.StartRelativeMSec,8:F0} ms  gen{gc.Generation} {gc.Type,-22} {gc.Reason,-16} pause {gc.PauseDurationMSec,6:F1} ms  " +
                              $"heap {gc.HeapSizeBeforeMB,4:F0} -> {gc.HeapSizeAfterMB,4:F0} MB  gen0/1/2/large after " +
                              $"{string.Join('/', new[] { Gens.Gen0, Gens.Gen1, Gens.Gen2, Gens.GenLargeObj }.Select(g => gc.GenSizeAfterMB(g).ToString("F0")))}  " +
                              $"promoted {gc.PromotedMB:F0} MB: {string.Join(", ", marked.Select(m => $"{m.Key} {m.Value >> 20}"))}  {gc.GlobalHeapHistory?.GlobalMechanisms}");
        }
    }
    Console.WriteLine($"  mean gen0 survival: {gcs.Where(x => x.Generation == 0).Select(x => x.SurvivalPercent(0)).Where(x => !double.IsNaN(x)).DefaultIfEmpty(0).Average():F1}%");
}
Console.WriteLine($"allocation ticks: {tickBytes / 1e9:F2} GB sampled");
foreach (var (name, v) in byType.OrderByDescending(kv => kv.Value.bytes).Take(top).Select(kv => (kv.Key, kv.Value)))
{
    Console.WriteLine($"  {v.bytes * 100.0 / tickBytes,5:F1}%  {v.bytes / 1e6,9:F0} MB  {name}");
}
return 0;

static class AllocationSites
{
    static bool IsClosure(string type) =>
        type.Contains("<>c__DisplayClass") || type.StartsWith("System.Func`") || type.StartsWith("System.Action") ||
        type.StartsWith("System.Predicate`") || type.StartsWith("System.Comparison`");

    /// <summary>Code that allocates for whoever calls it: with --callers, the site is the caller.</summary>
    static bool IsHelper(string method) =>
        method.StartsWith("System.") || method.StartsWith("TsSharp.Core.") || method.StartsWith("TsSharp.Ast.NodeFactory.") ||
        method.StartsWith("TsSharp.Ast.SymbolTable.") || method.StartsWith("TsSharp.Checking.clearableMap") || method.StartsWith("TsSharp.Checking.CacheHashMap");

    static string Short(string method)
    {
        int end = method.IndexOf('(');
        return (end < 0 ? method : method[..end]).Replace("TsSharp.", "");
    }

    internal static int Run(string file, int top, string filter, int callers)
    {
        var etlx = Microsoft.Diagnostics.Tracing.Etlx.TraceLog.CreateFromEventPipeDataFile(file);
        using var log = new Microsoft.Diagnostics.Tracing.Etlx.TraceLog(etlx);
        var bySite = new Dictionary<string, long>();
        long total = 0, closures = 0;
        foreach (var ev in log.Events)
        {
            if (ev is not GCAllocationTickTraceData e)
            {
                continue;
            }
            var type = e.TypeName ?? "?";
            long amount = e.AllocationAmount64;
            total += amount;
            var closure = IsClosure(type);
            if (filter == "large" && e.AllocationKind != GCAllocationKind.Large) continue;
            if (closure)
            {
                closures += amount;
            }
            if (filter is not (null or "large") && !(filter == "closures" ? closure : type.Contains(filter)))
            {
                continue;
            }
            string method = "?";
            int depth = filter == "large" ? 4 : 1; // Large objects come from the insides of collections.
            for (var frame = ev.CallStack(); frame != null; frame = frame.Caller)
            {
                var name = frame.CodeAddress.FullMethodName;
                if (!string.IsNullOrEmpty(name))
                {
                    if (callers > 0)
                    {
                        if (IsHelper(name)) continue;
                        name = Short(name);
                        depth = method == "?" ? callers : depth;
                    }
                    method = method == "?" ? name : method + " < " + name;
                    if (--depth == 0) break;
                }
            }
            var key = (callers > 0 ? type.Replace("TsSharp.", "").Replace("System.Collections.Generic.", "") : type) + " @ " + method;
            bySite.TryGetValue(key, out var v);
            bySite[key] = v + amount;
        }
        Console.WriteLine($"allocation ticks: {total / 1e9:F2} GB sampled; closures and delegates {closures / 1e6:F0} MB ({closures * 100.0 / total:F1}%)");
        foreach (var (key, bytes) in bySite.OrderByDescending(kv => kv.Value).Take(top).Select(kv => (kv.Key, kv.Value)))
        {
            Console.WriteLine($"  {bytes * 100.0 / total,5:F2}%  {bytes / 1e6,9:F0} MB  {key}");
        }
        return 0;
    }
}

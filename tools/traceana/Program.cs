using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Analysis;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

// traceana <file.nettrace> [topN]: GC statistics and allocation by type (AllocationTick samples) of a trace taken
// with `dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x1:5 -- <JIT build of tssharp> ...`.
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: traceana <file.nettrace> [topN]");
    return 2;
}
var file = args[0];
int top = args.Length > 1 ? int.Parse(args[1]) : 30;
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
    Console.WriteLine($"  mean gen0 survival: {gcs.Where(x => x.Generation == 0).Select(x => x.SurvivalPercent(0)).Where(x => !double.IsNaN(x)).DefaultIfEmpty(0).Average():F1}%");
}
Console.WriteLine($"allocation ticks: {tickBytes / 1e9:F2} GB sampled");
foreach (var (name, v) in byType.OrderByDescending(kv => kv.Value.bytes).Take(top).Select(kv => (kv.Key, kv.Value)))
{
    Console.WriteLine($"  {v.bytes * 100.0 / tickBytes,5:F1}%  {v.bytes / 1e6,9:F0} MB  {name}");
}
return 0;

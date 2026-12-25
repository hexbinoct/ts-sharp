#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace TsSharp.Core;

/// <summary>
/// Switches and measurements for experiments with the garbage collector (docs/GC-BASELINE.md, scripts/bench_gc.py). Only on
/// this experimental branch. Nothing here runs unless one of these environment variables is set:
/// <list type="bullet">
/// <item><c>TSSHARP_GC_ALLOWANCE</c>: MB that <see cref="BatchHeap"/> may allocate before the first collection; 0 for none.</item>
/// <item><c>TSSHARP_GC_HUGEPAGES=0</c>: does not ask for 2 MB pages.</item>
/// <item><c>TSSHARP_GC_STATS=FILE</c>: at the end, appends one line of JSON: collections, pauses, allocated bytes.</item>
/// <item><c>TSSHARP_GC_FORCE_MS=N</c>: a blocking, compacting full collection every N ms; each is a line in the file: this is
/// the curve of the live heap.</item>
/// <item><c>TSSHARP_GC_LOG_MS=N</c>: looks every N ms whether there was a collection, and writes its pause to the file.</item>
/// <item><c>TSSHARP_GC_PACE=PERCENT</c>: Go's policy with this collector: a full collection when PERCENT of what survived the
/// last one was allocated since, but at least 32 MB.</item>
/// <item><c>TSSHARP_GC_HINTS</c>: 1: a blocking full collection when a program is loaded (parsed and bound), if more than 64 MB were
/// allocated since the last one, 2: when a project of <c>-b</c> has ended and its program is garbage, if more than 32 MB were,
/// 3: both. It also ends the allowance, so that with the allowance of <see cref="BatchHeap"/> nothing is collected before. The
/// same moments are proposed for a collector of our own.</item>
/// </list>
/// </summary>
public static class GcExperiment
{
    private static readonly string? s_stats = Environment.GetEnvironmentVariable("TSSHARP_GC_STATS");
    private static readonly Stopwatch s_watch = Stopwatch.StartNew();
    private static readonly StringBuilder s_lines = new();
    private static volatile bool s_done;
    private static int s_pacedCollections;

    internal static long? Allowance { get; } = number("TSSHARP_GC_ALLOWANCE") is long mb ? mb << 20 : null;
    internal static bool HugePages { get; } = number("TSSHARP_GC_HUGEPAGES") is not 0;

    private static long? number(string name) =>
        long.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out long value) ? value : null;

    private static readonly long s_hints = number("TSSHARP_GC_HINTS") ?? 0;
    private static long s_allocatedAtHint;
    private static readonly Lock s_hintLock = new();

    /// <summary>Call when all files of a program are parsed and bound.</summary>
    internal static void LoadingDone()
    {
        if ((s_hints & 1) != 0)
        {
            hint(64L << 20);
        }
    }

    /// <summary>Call when a project of a build has ended, and nothing refers to its program any more.</summary>
    internal static void ProjectEnded()
    {
        if ((s_hints & 2) != 0)
        {
            hint(32L << 20);
        }
    }

    private static void hint(long minimum)
    {
        lock (s_hintLock)
        {
            if (GC.GetTotalAllocatedBytes(false) - s_allocatedAtHint < minimum)
            {
                return;
            }
            if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
            {
                try
                {
                    GC.EndNoGCRegion();
                }
                catch (InvalidOperationException)
                {
                    // More than the allowance was allocated, and the collector has ended it.
                }
            }
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            s_allocatedAtHint = GC.GetTotalAllocatedBytes(false);
        }
    }

    /// <summary>Call when the process starts.</summary>
    public static void Start()
    {
        if (number("TSSHARP_GC_FORCE_MS") is long force)
        {
            start(() => forceCollections((int)force));
        }
        else if (number("TSSHARP_GC_LOG_MS") is long log)
        {
            start(() => logCollections((int)log));
        }
        if (number("TSSHARP_GC_PACE") is long percent)
        {
            start(() => pace(percent));
        }
    }

    private static void start(ThreadStart loop) => new Thread(loop, 256 << 10) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();

    /// <summary>Call when the process ends.</summary>
    public static void Finish()
    {
        s_done = true;
        if (s_stats == null)
        {
            return;
        }
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        string last = string.Create(CultureInfo.InvariantCulture,
            $"{{\"end\":{s_watch.Elapsed.TotalSeconds:F4},\"gen0\":{GC.CollectionCount(0)},\"gen1\":{GC.CollectionCount(1)},\"gen2\":{GC.CollectionCount(2)},\"gcs\":{info.Index},\"paced\":{s_pacedCollections},\"pause_ms\":{GC.GetTotalPauseDuration().TotalMilliseconds:F2},\"allocated\":{GC.GetTotalAllocatedBytes(true)},\"committed\":{info.TotalCommittedBytes},\"server\":{(GCSettings.IsServerGC ? 1 : 0)}}}\n");
        lock (s_lines)
        {
            File.AppendAllText(s_stats, s_lines.ToString() + last);
        }
    }

    private static void write(string line)
    {
        lock (s_lines)
        {
            s_lines.Append(line).Append('\n');
        }
    }

    private static unsafe void forceCollections(int milliseconds)
    {
        while (!s_done)
        {
            // Allocated before: what is allocated while the collection is on its way counts as live, or for the next one.
            double begin = s_watch.Elapsed.TotalSeconds;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            long allocated = GC.GetTotalAllocatedBytes(true);
            var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            write(string.Create(CultureInfo.InvariantCulture,
                $"{{\"t\":{begin:F4},\"took\":{s_watch.Elapsed.TotalSeconds - begin:F4},\"allocated\":{allocated},\"live\":{info.HeapSizeBytes - info.FragmentedBytes},\"heap\":{info.HeapSizeBytes},\"committed\":{info.TotalCommittedBytes},\"pause_ms\":{info.PauseDurations[0].TotalMilliseconds:F2}}}"));
            Thread.Sleep(milliseconds);
        }
    }

    private static void logCollections(int milliseconds)
    {
        long last = 0;
        while (!s_done)
        {
            var info = GC.GetGCMemoryInfo(GCKind.Any);
            if (info.Index != last)
            {
                last = info.Index;
                var pauses = info.PauseDurations;
                write(string.Create(CultureInfo.InvariantCulture,
                    $"{{\"t\":{s_watch.Elapsed.TotalSeconds:F4},\"index\":{info.Index},\"gen\":{info.Generation},\"background\":{(info.Concurrent ? 1 : 0)},\"pause_ms\":{pauses[0].TotalMilliseconds + (pauses.Length > 1 ? pauses[1].TotalMilliseconds : 0):F2},\"longest_ms\":{Math.Max(pauses[0].TotalMilliseconds, pauses.Length > 1 ? pauses[1].TotalMilliseconds : 0):F2},\"heap\":{info.HeapSizeBytes},\"promoted\":{info.PromotedBytes}}}"));
            }
            Thread.Sleep(milliseconds);
        }
    }

    private static void pace(long percent)
    {
        long base_ = GC.GetTotalAllocatedBytes(false);
        long live = 0;
        while (!s_done)
        {
            long allowance = Math.Max(live * percent / 100, 32L << 20);
            if (GC.GetTotalAllocatedBytes(false) - base_ >= allowance)
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
                s_pacedCollections++;
                base_ = GC.GetTotalAllocatedBytes(false);
                var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
                live = info.HeapSizeBytes - info.FragmentedBytes;
            }
            Thread.Sleep(1);
        }
    }
}

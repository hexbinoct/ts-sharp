using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace TsSharp.Core;

/// <summary>
/// Heap set-up for a process that runs one compilation and exits. No Go counterpart: Go's collector is tuned with GOGC.
///
/// A compiler keeps almost everything it allocates until it is done, so a collection in the middle of a run finds
/// little garbage and pays for marking and compacting the whole program (up to 0.7 s of pauses on a 4 s build).
/// <see cref="Begin"/> therefore asks the GC not to collect before an allowance has been allocated; a run that needs
/// more goes on with normal collections. Measurements: docs/BENCHMARKS.md, "Lane 24F".
///
/// This changes the whole process, so it does nothing until the executable calls <see cref="Enable"/>: hosts and tests
/// that compile in-process are not affected. Watch mode does not use it, since that process lives on.
/// </summary>
public static partial class BatchHeap
{
    private const long MaxAllowance = 2L << 30;
    private const long MinAllowance = 64L << 20;

    private static int s_enabled;

    public static void Enable() => s_enabled = 1;

    /// <summary>Call when the work is about to start, while the heap is still small. Never fails.</summary>
    internal static void Begin()
    {
        if (Volatile.Read(ref s_enabled) == 0 || Interlocked.Exchange(ref s_enabled, 0) == 0) // once per process
        {
            return;
        }
        if (OperatingSystem.IsLinux() && GcExperiment.HugePages)
        {
            adviseHugePages();
        }
        long allowance = GcExperiment.Allowance ?? AllowanceFor(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        if (allowance == 0)
        {
            return;
        }
        try
        {
            if (!GC.TryStartNoGCRegion(allowance))
            {
                return;
            }
            // Starting the region has measured the memory load: do not add to it on a machine that is already short.
            var info = GC.GetGCMemoryInfo();
            if (info.MemoryLoadBytes + allowance > info.HighMemoryLoadThresholdBytes && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
            {
                GC.EndNoGCRegion();
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or InvalidOperationException)
        {
            // More than this GC configuration can set aside, or the region has already ended: collect as usual.
        }
    }

    /// <summary>An eighth of the memory the process may use, up to 2 GB; 0 when that is too little to matter.</summary>
    internal static long AllowanceFor(long availableBytes)
    {
        long allowance = Math.Min(availableBytes / 8, MaxAllowance);
        return allowance < MinAllowance ? 0 : allowance;
    }

    /// <summary>
    /// Asks Linux to back the managed heap with 2 MB pages. Most distributions grant them only on request ("madvise"),
    /// and .NET does not ask. A compilation touches hundreds of MB of fresh memory, which is one page fault per 4 KB
    /// and many TLB misses otherwise. The GC reserves its whole address range at start-up, so one call covers the heap.
    /// </summary>
    private static unsafe void adviseHugePages()
    {
        try
        {
            object probe = new();
            ulong address = (ulong)*(nint*)Unsafe.AsPointer(ref probe);
            if (FindMapping(File.ReadLines("/proc/self/maps"), address) is var (start, end))
            {
                madvise((nint)start, (nint)(end - start), MADV_HUGEPAGE); // advice: a failure changes nothing
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
        }
    }

    /// <summary>
    /// The run of adjacent anonymous mappings around address, given lines of /proc/self/maps:
    /// "start-end perms offset dev inode [path]".
    /// </summary>
    internal static (ulong start, ulong end)? FindMapping(IEnumerable<string> maps, ulong address)
    {
        ulong start = 0, end = 0;
        bool found = false;
        Span<Range> fields = stackalloc Range[6];
        foreach (string text in maps)
        {
            var line = text.AsSpan();
            int count = line.Split(fields, ' ', StringSplitOptions.RemoveEmptyEntries);
            var range = line[fields[0]];
            int dash = range.IndexOf('-');
            ulong low = ulong.Parse(range[..dash], NumberStyles.AllowHexSpecifier);
            ulong high = ulong.Parse(range[(dash + 1)..], NumberStyles.AllowHexSpecifier);
            bool anonymous = count == 5 && line[fields[4]] is "0";
            if (!anonymous || low != end)
            {
                if (found)
                {
                    break;
                }
                start = low;
            }
            end = anonymous ? high : 0; // 0: a file mapping does not join its neighbours
            found |= anonymous && low <= address && address < high;
        }
        return found ? (start, end) : null;
    }

    private const int MADV_HUGEPAGE = 14;

    [LibraryImport("libc", EntryPoint = "madvise")]
    private static partial int madvise(nint address, nint length, int advice);
}

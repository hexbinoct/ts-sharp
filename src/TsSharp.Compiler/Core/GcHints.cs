#nullable enable
using System;
using System.Runtime;
using System.Threading;

namespace TsSharp.Core;

/// <summary>
/// Tells our own garbage collector (src/TsSharp.Gc) that a project of a build has ended: at that moment most of the heap is garbage,
/// and a collection costs least. With .NET's collector nothing here has an effect.
/// </summary>
public static class GcHints
{
    /// <summary>
    /// This process is a language server. Returns whether the collector has changed its ways for that (Collector::becomeServer):
    /// what was allocated since the last collection can then be collected in a few milliseconds. Before anything is loaded.
    /// </summary>
    internal static bool StartServer()
    {
        if (!IsOurs) return false;
        // For another collector it means the same, more or less: short pauses for as long as the process runs.
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        return IsAging;
    }

    /// <summary>
    /// The first collection of a server switches the write barriers on. It can find out that the system does not allow that; then this is
    /// false afterwards.
    /// </summary>
    internal static bool IsAging => GC.GetConfigurationVariables().TryGetValue("TsGcAging", out object? aging) && aging is not 0L;

    /// <summary>Projects that have allocated less than this, together, are not worth a collection.</summary>
    private const long WorthCollecting = 96L << 20;

    internal static readonly bool IsOurs = GC.GetConfigurationVariables().ContainsKey("TsGcThreads");
    private static readonly Lock s_lock = new();
    private static int s_active;
    private static long s_allocatedByEnded;

    /// <summary>One project that is being compiled. Dispose when nothing refers to its program any more, and others will follow.</summary>
    public sealed class Project : IDisposable
    {
        private readonly long _before = GC.GetTotalAllocatedBytes();
        private readonly int _together;

        internal Project()
        {
            lock (s_lock) _together = ++s_active;
        }

        public void Dispose()
        {
            lock (s_lock)
            {
                // Who allocated what is not known if several projects are compiled at the same time: each gets an equal part.
                s_allocatedByEnded += (GC.GetTotalAllocatedBytes() - _before) / Math.Max(_together, s_active);
                s_active--;
                if (s_allocatedByEnded < WorthCollecting) return;
                s_allocatedByEnded = 0;
            }
            BufferPool.Trim();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: true);
        }
    }

    private static long s_allocatedAtIdle;

    /// <summary>
    /// With --watch, a program was compiled, its errors are printed, and nothing happens until the user saves a file. The next
    /// compilation makes new checkers, and those of this one die while it runs. So this is the time to give memory back.
    /// </summary>
    internal static void WaitsForChanges()
    {
        if (!IsOurs || GC.GetTotalAllocatedBytes() - s_allocatedAtIdle < WorthCollecting) return;
        BufferPool.Trim();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        s_allocatedAtIdle = GC.GetTotalAllocatedBytes();
    }

    /// <summary>Null unless our own collector is there.</summary>
    public static Project? StartProject() => IsOurs ? new Project() : null;
}

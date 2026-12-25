#nullable enable
using System;
using System.Threading;

namespace TsSharp.Core;

/// <summary>
/// Tells our own garbage collector (src/TsSharp.Gc) that a project of a build has ended: at that moment most of the heap is garbage,
/// and a collection costs least. With .NET's collector nothing here has an effect.
/// </summary>
public static class GcHints
{
    /// <summary>Projects that have allocated less than this, together, are not worth a collection.</summary>
    private const long WorthCollecting = 96L << 20;

    private static readonly bool s_isOurs = GC.GetConfigurationVariables().ContainsKey("TsGcThreads");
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
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: true);
        }
    }

    /// <summary>Null unless our own collector is there.</summary>
    public static Project? StartProject() => s_isOurs ? new Project() : null;
}

#nullable enable
using System;
using System.Threading;

namespace TsSharp.Core;

/// <summary>
/// Tells our own garbage collector (src/TsSharp.Gc) what it cannot know: how large the heap of a compilation is going to be, and
/// when one has ended. It only uses this to choose good moments. With .NET's collector nothing here has an effect.
///
/// When a project is parsed and bound, what it will need in the end can be estimated from what that has allocated: about 1.25
/// times as much stays alive (measured on 5 projects, docs/GC.md 4.3.1). The heap may then grow to 1.5 times the estimate before the first
/// collection. If a project needs more, the collector notices.
/// </summary>
public static class GcHints
{
    private const double LivePerLoaded = 1.25, HeapPerLive = 1.5;

    private static readonly Lock s_lock = new();
    private static readonly bool s_isOurs = GC.GetConfigurationVariables().ContainsKey("TsGcThreads");
    private static int s_active, s_loading;
    private static long s_expected, s_shared;

    /// <summary>One project that is being compiled. Dispose when nothing refers to its program any more.</summary>
    public sealed class Project : IDisposable
    {
        private long _start, _expected;
        private int _loadedWith;
        private bool _isLoaded;

        internal Project()
        {
            _start = GC.GetTotalAllocatedBytes();
            _loadedWith = ++s_loading;
            s_active++;
        }

        /// <summary>All files are parsed and bound. Only the first call counts.</summary>
        public void IsLoaded()
        {
            lock (s_lock)
            {
                if (_isLoaded) return;
                _isLoaded = true;
                // Several projects can be loading at the same time. Each is given an equal part of what was allocated.
                long allocated = (GC.GetTotalAllocatedBytes() - _start) / Math.Max(_loadedWith, s_loading);
                s_loading--;
                _expected = (long)(allocated * LivePerLoaded);
                s_expected += _expected;
                expect();
            }
        }

        /// <summary>The project has ended, and others will follow: now most of the heap is garbage.</summary>
        public void Dispose()
        {
            lock (s_lock)
            {
                if (!_isLoaded) s_loading--;
                _isLoaded = true;
                s_active--;
                s_expected -= _expected;
                if (s_active == 0)
                {
                    s_shared = 0;
                }
            }
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: true);
            lock (s_lock)
            {
                // What stays between projects: declaration files that others will need, too.
                if (s_active == 0) s_shared = GC.GetTotalMemory(forceFullCollection: false);
                expect();
            }
        }
    }

    private static void expect()
    {
        long limit = (long)((s_expected + s_shared) * HeapPerLive);
        if (limit > 0) GC.TryStartNoGCRegion(limit);
    }

    /// <summary>Null unless our own collector is there.</summary>
    public static Project? StartProject()
    {
        if (!s_isOurs) return null;
        lock (s_lock) return new Project();
    }
}

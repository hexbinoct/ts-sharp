// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime;
using System.Threading;
using TsSharp.Core;

namespace TsSharp.Lsp;

/// <summary>
/// Collects garbage while the user does not need the server, so that it happens less often while he waits for an answer. The
/// garbage collector is set up for speed, and by itself lets the heap grow to several times of what is in use. Go calls
/// <c>runtime.GC()</c> after 30 idle seconds.
/// <list type="bullet">
/// <item>Between two letters that the user types: what was allocated since the last collection. An edit makes about 20 MB of
/// garbage, the checker of the text before it. This takes some 20 ms, and less memory that is used again means fewer page
/// faults, too.</item>
/// <item>After a pause: everything, and the memory goes back to the operating system.</item>
/// </list>
/// Measurements: docs/M8.md, 3.8.
/// </summary>
internal sealed class HeapTrimmer : IDisposable
{
    /// <summary>The last answer has to be written first, and other requests may come with the same letter.</summary>
    private static readonly TimeSpan s_gap = TimeSpan.FromMilliseconds(10);

    /// <summary>For the collections after a project was loaded, which take 50 to 150 ms.</summary>
    private static readonly TimeSpan s_longGap = TimeSpan.FromMilliseconds(100);

    /// <summary>With much to give back, a short pause is enough.</summary>
    private static readonly TimeSpan s_shortIdle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_longIdle = TimeSpan.FromSeconds(30);
    private const long MuchMemory = 300L << 20;

    /// <summary>Of new objects, until they are collected in the next gap.</summary>
    internal const long MuchGarbage = 100L << 20;

    /// <summary>What may be allocated while no gap is long enough.</summary>
    private const long TooMuchGarbage = 100L << 20;

    /// <summary>If so much survives, it is a project that was just loaded.</summary>
    private const long ManySurvivors = 60L << 20;
    private const int ProjectIsYoung = 2;

    /// <summary>A request came during a collection, which has ended without a result.</summary>
    internal const long GivenUp = -1;

    /// <summary>What the trimmer needs of the garbage collector. Tests have another.</summary>
    internal class Heap
    {
        /// <summary>The memory of the process, in bytes.</summary>
        internal virtual long Used => Environment.WorkingSet;

        /// <summary>Since the process started.</summary>
        internal virtual long Allocated => GC.GetTotalAllocatedBytes(precise: false);

        internal virtual int Collections => GC.CollectionCount(0);

        /// <summary>Returns the size of what is still in use, of those objects that were looked at. Or <see cref="GivenUp"/>.</summary>
        internal virtual long Collect(int generation)
        {
            long before = GC.GetGCMemoryInfo(GCKind.Ephemeral).Index;
            GC.Collect(generation, GCCollectionMode.Forced, blocking: true);
            GCMemoryInfo info = GC.GetGCMemoryInfo(GCKind.Ephemeral);
            // Not after a full collection, which the collector may prefer to the one that was asked for.
            return info.Index == before ? 0 : info.PromotedBytes;
        }

        /// <summary>Returns false if it was given up, because a request came.</summary>
        internal virtual bool Trim()
        {
            HeapTrimmer.Collect();
            return true;
        }

        /// <summary>Of new objects, until they are collected in the next gap.</summary>
        internal virtual long MuchGarbage => HeapTrimmer.MuchGarbage;

        /// <summary>How many collections look at everything after a project was loaded.</summary>
        internal virtual int ProjectIsYoung => HeapTrimmer.ProjectIsYoung;

        internal static Heap Create() => GcHints.StartServer() ? new AgingHeap() : new Heap();
    }

    /// <summary>
    /// With our own collector (src/TsSharp.Gc). It forgets the checker of the text before an edit in a collection
    /// that does not look at the rest of the heap, and so takes a few milliseconds. That can be done after each letter.
    /// </summary>
    private sealed class AgingHeap : Heap
    {
        private const int MostAttempts = 5;
        private static readonly long s_muchGarbage = (long.TryParse(Environment.GetEnvironmentVariable("TSSHARP_GC_GAP_MB"), out long mb) ? mb : 12) << 20;
        private long _aliveAtFull;
        private int _givenUp;

        /// <summary>False if the first collection found out that all of them have to look at everything.</summary>
        private bool _ages = true;
        private bool _isFirst = true;

        internal override long MuchGarbage => _ages ? s_muchGarbage : base.MuchGarbage;

        internal override int ProjectIsYoung => _ages ? 1 : base.ProjectIsYoung;

        /// <summary>Without those that were given up.</summary>
        internal override int Collections => (int)GC.GetGCMemoryInfo(GCKind.Any).Index;

        internal override long Collect(int generation)
        {
            if (!_ages) return base.Collect(generation);
            int before = Collections;
            // The timer of the trimmer has woken threads of the pool. They would look like a request.
            if (generation == 2) Thread.Sleep(5);
            // Not blocking: it is given up when a request comes, if it is a long one. Then again in the next long gap.
            GC.Collect(generation, GCCollectionMode.Forced, blocking: _givenUp >= MostAttempts);
            if (_isFirst)
            {
                _isFirst = false;
                _ages = GcHints.IsAging;
            }
            if (Collections == before)
            {
                _givenUp++;
                return GivenUp;
            }
            _givenUp = 0;
            long alive = GC.GetGCMemoryInfo(GCKind.Any).PromotedBytes;
            if (generation == 2) _aliveAtFull = alive;
            // What died after it had become old is only found by looking at everything.
            return alive > _aliveAtFull + _aliveAtFull / 4 ? ManySurvivors : 0;
        }

        internal override bool Trim()
        {
            int before = Collections;
            Thread.Sleep(5);
            base.Trim(); // After several attempts, the collector does not give up any more.
            if (Collections == before) return false;
            _aliveAtFull = GC.GetGCMemoryInfo(GCKind.Any).PromotedBytes;
            return true;
        }
    }

    /// <summary>Everything, and gives the memory back.</summary>
    internal static void Collect()
    {
        BufferPool.Trim();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private readonly TimeProvider _time;
    private readonly Heap _heap;
    private readonly ITimer _timer;
    private readonly Lock _lock = new();
    private int _running;
    private long _idleSince;

    /// <summary>What the process used after the last trim.</summary>
    private long _baseline;

    /// <summary>How many collections there were, and how much had been allocated then.</summary>
    private (int collections, long allocated) _last;

    /// <summary>How much had been allocated when a long gap was first waited for, or null.</summary>
    private long? _waitingSince;

    /// <summary>How many of the next collections look at everything, because a project was loaded, or the server has just started.</summary>
    private int _young;
    private bool _isCollecting;

    /// <summary>The timer fired during a collection: there was a request since that began.</summary>
    private bool _firedMeanwhile;

    public HeapTrimmer(TimeProvider time, Heap? heap = null)
    {
        _time = time;
        _heap = heap ?? Heap.Create();
        _young = _heap.ProjectIsYoung + 1;
        _timer = time.CreateTimer(static trimmer => ((HeapTrimmer)trimmer!).IdleTimeIsOver(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>A message of the client is being handled. Several can be, at the same time.</summary>
    public void Begin()
    {
        lock (_lock) _running++;
    }

    public void End()
    {
        lock (_lock)
        {
            if (--_running > 0) return;
            _idleSince = _time.GetTimestamp();
            _timer.Change(NextIdleTime(), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>There may be more to give back than when the client was last served.</summary>
    public void StartIdleTime()
    {
        Begin();
        End();
    }

    /// <summary>How long the server must have been idle until there is something to do.</summary>
    private TimeSpan NextIdleTime()
    {
        long allocated = _heap.Allocated;
        int collections = _heap.Collections;
        if (collections != _last.collections) _last = (collections, allocated); // It was collected by itself.
        if (allocated - _last.allocated < _heap.MuchGarbage && _young != _heap.ProjectIsYoung) return s_shortIdle;
        if (_young < _heap.ProjectIsYoung) return s_gap;
        _waitingSince ??= allocated;
        return allocated - _waitingSince < TooMuchGarbage ? s_longGap : s_gap;
    }

    private void IdleTimeIsOver()
    {
        bool trims = false;
        long? waitingSince;
        lock (_lock)
        {
            if (_running > 0) return;
            // On another thread. A collection in the background can hold it up for longer than a request takes.
            if (_isCollecting)
            {
                _firedMeanwhile = true;
                return;
            }
            TimeSpan idle = _time.GetElapsedTime(_idleSince);
            TimeSpan wanted = NextIdleTime();
            // There was work since the timer fired, or it fired too early: its clock is not as exact as this one.
            if (idle < wanted)
            {
                WaitFor(wanted - idle);
                return;
            }
            if (wanted == s_shortIdle)
            {
                if (idle < s_longIdle && _heap.Used - _baseline < MuchMemory)
                {
                    WaitFor(s_longIdle - idle);
                    return;
                }
                trims = true;
            }
            _isCollecting = true;
            _firedMeanwhile = false;
            waitingSince = _waitingSince;
            _waitingSince = null;
        }
        // Not under the lock: a request may begin now. It has to wait for the collection, but not to be read.
        if (trims)
        {
            if (!_heap.Trim())
            {
                // If there was no request, it was some other thread that woke up, as happens on a busy machine.
                lock (_lock)
                {
                    _isCollecting = false;
                    if (_running == 0) WaitFor(s_shortIdle);
                }
                return;
            }
            long used = _heap.Used;
            lock (_lock)
            {
                _baseline = used;
                _last = (_heap.Collections, _heap.Allocated);
                _isCollecting = false;
                _young = 0;
                if (_firedMeanwhile && _running == 0) WaitFor(NextIdleTime());
            }
            return;
        }
        // Objects are moved twice, by two collections, until no short one looks at them again. For a whole project, that is
        // done as soon as possible, but one after the other: a request may come between them. Without a third one, which knows
        // how large the project is, the collector would soon look at everything in the background, for longer than it takes here.
        long survivors = _heap.Collect(_young > 0 ? 2 : 1);
        lock (_lock)
        {
            if (survivors == GivenUp)
            {
                _waitingSince = waitingSince; // Again in the next gap, and a short one is enough as soon as it would have been.
            }
            else
            {
                if (_young > 0) _young--;
                else if (survivors >= ManySurvivors) _young = _heap.ProjectIsYoung;
                _last = (_heap.Collections, _heap.Allocated);
            }
            _isCollecting = false;
            if (_running == 0) WaitFor(NextIdleTime());
        }
    }

    /// <summary>Timers cut off parts of a millisecond.</summary>
    private void WaitFor(TimeSpan time) => _timer.Change(time + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);

    public void Dispose() => _timer.Dispose();
}

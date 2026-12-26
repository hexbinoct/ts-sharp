using System;
using System.Collections.Generic;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Threading;

namespace TsSharp.GcStress;

/// <summary>The GC class: answers that make sense, whatever the collector, and no crash.</summary>
internal static class ApiTests
{
    public static readonly Test[] All =
    [
        new("api.counts", Counts, Quiet: true),
        new("api.sizes", Sizes, Quiet: true),
        new("api.allocated-bytes", AllocatedBytes, Quiet: true),
        new("api.allocated-bytes-of-thread", AllocatedBytesOfThread),
        new("api.memory-info", MemoryInfo, Quiet: true),
        new("api.collect-modes", CollectModes),
        new("api.collect-arguments", CollectArguments),
        new("api.generations", Generations),
        new("api.no-gc-region", NoGCRegion, Quiet: true),
        new("api.no-gc-region-errors", NoGCRegionErrors, Quiet: true),
        new("api.no-gc-region-exceeded", NoGCRegionExceeded, Quiet: true),
        new("api.no-gc-region-callback", NoGCRegionCallback, Quiet: true),
        new("api.latency-modes", LatencyModes, Quiet: true),
        new("api.memory-pressure", MemoryPressure, Quiet: true),
        new("api.notifications", Notifications, Quiet: true),
        new("api.configuration", Configuration),
        new("api.pause-duration", PauseDuration, Quiet: true),
    ];

    private static void Counts(Run run)
    {
        for (int generation = 0; generation <= GC.MaxGeneration; generation++)
        {
            int before = GC.CollectionCount(generation);
            GC.Collect(generation, GCCollectionMode.Forced, blocking: true);
            int after = GC.CollectionCount(generation);
            Check.That(after > before, $"CollectionCount({generation}) stayed {before} after GC.Collect({generation})");
        }
        // .NET counts a collection of a generation as one of all younger ones, too.
        for (int generation = 1; generation <= GC.MaxGeneration; generation++)
        {
            Check.That(GC.CollectionCount(generation) <= GC.CollectionCount(generation - 1), $"there were more collections of generation {generation} than of {generation - 1}");
        }
        int full = GC.CollectionCount(GC.MaxGeneration);
        GC.Collect();
        Check.That(GC.CollectionCount(GC.MaxGeneration) > full, "GC.Collect() was not a full collection");
        // Collections that nobody asks for
        int own = GC.CollectionCount(0);
        for (int i = 0; i < 40_000 && GC.CollectionCount(0) == own; i++)
        {
            Heap.Garbage(run.Rng, 1000);
        }
        Check.That(GC.CollectionCount(0) > own, "gigabytes of garbage did not lead to a collection");
    }

    private static void Sizes(Run run)
    {
        Heap.Full();
        long before = GC.GetTotalMemory(true);
        Check.That(before is > 0 and < 4L << 30, $"GetTotalMemory returned {before}");
        var data = new List<byte[]>();
        for (int i = 0; i < 1000; i++)
        {
            data.Add(new byte[50_000]);
        }
        long with = GC.GetTotalMemory(false);
        // Garbage counts, too, and free memory between objects that a collection has left where they are.
        Check.That(with - before is > 45_000_000 and < 200_000_000, $"50 MB of live objects changed GetTotalMemory from {before} to {with}");
        long still = GC.GetTotalMemory(true);
        Check.That(still - before is > 45_000_000 and < 200_000_000, $"50 MB of live objects changed GetTotalMemory(true) from {before} to {still}");
        GC.KeepAlive(data);
        data = null;
        long after = GC.GetTotalMemory(true);
        Check.That(Math.Abs(after - before) < 10_000_000, $"GetTotalMemory(true) went from {before} to {after}, with the same live objects");
    }

    private static void AllocatedBytes(Run run)
    {
        long before = GC.GetTotalAllocatedBytes(precise: true);
        const int count = 200, size = 100_000;
        for (int i = 0; i < count; i++)
        {
            GC.KeepAlive(new byte[size]);
        }
        long after = GC.GetTotalAllocatedBytes(precise: true);
        Check.That(after - before is >= (long)count * size and < (long)count * size * 11 / 10, $"GetTotalAllocatedBytes grew by {after - before} for {(long)count * size} bytes");
        before = after;
        for (int i = 0; i < 100_000; i++)
        {
            GC.KeepAlive(Heap.Opaque(new int[3 + 2 - Heap.HeaderSize / 4])); // 40 bytes
        }
        after = GC.GetTotalAllocatedBytes(precise: true);
        Check.That(after - before is >= 4_000_000 and < 4_500_000, $"GetTotalAllocatedBytes grew by {after - before} for 4,000,000 bytes in small objects");
        GC.Collect();
        long later = GC.GetTotalAllocatedBytes(precise: false);
        Check.That(later >= before, $"GetTotalAllocatedBytes went down from {before} to {later} with a collection");
        // Much more than one allocation budget, and collections in between
        before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < 1_000_000; i++)
        {
            GC.KeepAlive(Heap.Opaque(new byte[1000 + 8 - Heap.HeaderSize])); // 1,024 bytes
        }
        after = GC.GetTotalAllocatedBytes(precise: true);
        Check.That(after - before is >= 1_024_000_000 and < 1_100_000_000, $"GetTotalAllocatedBytes grew by {after - before} for 1,024,000,000 bytes");
    }

    private static void AllocatedBytesOfThread(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(100); i > 0; i--)
            {
                int length = rng.OneIn(4) ? rng.Next(1_500_000) : rng.Next(5000), count = rng.Between(1, 20);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int j = 0; j < count; j++)
                {
                    GC.KeepAlive(Heap.Opaque(new byte[length]));
                }
                long expected = ((length + 16L + Heap.HeaderSize + 7) & ~7L) * count, actual = GC.GetAllocatedBytesForCurrentThread() - before;
                // Exact up to what a collection throws away at the end of a thread's allocation area.
                Check.That(actual >= expected && actual <= expected + (expected >> 3) + 200_000, $"{count} arrays of {length} bytes were counted as {actual} bytes instead of {expected}");
            }
        });
    }

    private static void MemoryInfo(Run run)
    {
        var live = new List<byte[]>();
        for (int i = 0; i < 300; i++)
        {
            live.Add(new byte[100_000]);
        }
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        foreach (GCKind kind in Enum.GetValues<GCKind>())
        {
            var info = GC.GetGCMemoryInfo(kind);
            Check.That(info.HeapSizeBytes >= 0 && info.FragmentedBytes >= 0 && info.TotalCommittedBytes >= 0 && info.PromotedBytes >= 0 && info.PinnedObjectsCount >= 0
                && info.FinalizationPendingCount >= 0 && info.Index >= 0 && info.MemoryLoadBytes >= 0, $"GetGCMemoryInfo({kind}) has a negative number");
            Check.That(info.Generation >= 0 && info.Generation <= GC.MaxGeneration, $"GetGCMemoryInfo({kind}).Generation is {info.Generation}");
            Check.That(info.PauseTimePercentage is >= 0 and <= 100, $"GetGCMemoryInfo({kind}).PauseTimePercentage is {info.PauseTimePercentage}");
            Check.That(info.GenerationInfo.Length == GC.MaxGeneration + 3, $"GetGCMemoryInfo({kind}).GenerationInfo has {info.GenerationInfo.Length} entries"); // and those for large and pinned objects
            foreach (var pause in info.PauseDurations)
            {
                Check.That(pause >= TimeSpan.Zero && pause < TimeSpan.FromMinutes(5), $"GetGCMemoryInfo({kind}) has a pause of {pause}");
            }
        }
        // This can be a limit of a container, and less than what the threshold is computed from.
        long physical = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        Check.That(physical is > 100 << 20 and < 1L << 50, $"TotalAvailableMemoryBytes is {physical}");
        var last = GC.GetGCMemoryInfo(GCKind.Any);
        Check.That(last.HighMemoryLoadThresholdBytes > physical / 4 && last.HighMemoryLoadThresholdBytes <= physical * 2, $"HighMemoryLoadThresholdBytes is {last.HighMemoryLoadThresholdBytes} of {physical}");
        Check.That(last.HeapSizeBytes is > 30_000_000 and < 2_000_000_000, $"HeapSizeBytes is {last.HeapSizeBytes} with 30 MB of live objects");
        Check.That(last.TotalCommittedBytes >= last.HeapSizeBytes - last.FragmentedBytes, $"TotalCommittedBytes ({last.TotalCommittedBytes}) is less than HeapSizeBytes ({last.HeapSizeBytes})");
        Check.That(last.MemoryLoadBytes > 0 && last.MemoryLoadBytes <= physical * 2, $"MemoryLoadBytes is {last.MemoryLoadBytes} of {physical}");
        GC.Collect();
        Check.That(GC.GetGCMemoryInfo(GCKind.Any).Index > last.Index, "the index of the last collection did not change with a collection");
        GC.KeepAlive(live);
    }

    private static void CollectModes(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var model = new GraphTests.Model(rng);
            for (int i = 0; i < run.Scale(3); i++)
            {
                foreach (GCCollectionMode mode in Enum.GetValues<GCCollectionMode>())
                {
                    for (int generation = 0; generation <= GC.MaxGeneration; generation++)
                    {
                        if (mode == GCCollectionMode.Aggressive && generation != GC.MaxGeneration)
                        {
                            continue;
                        }
                        foreach (var (blocking, compacting) in new[] { (true, true), (true, false), (false, false) })
                        {
                            if (mode == GCCollectionMode.Aggressive && !(blocking && compacting))
                            {
                                continue;
                            }
                            model.Change(30);
                            GC.Collect(generation, mode, blocking, compacting);
                            model.Verify();
                        }
                    }
                }
            }
        });
    }

    private static void CollectArguments(Run run)
    {
        Throws<ArgumentOutOfRangeException>(() => GC.Collect(-1));
        Throws<ArgumentOutOfRangeException>(() => GC.Collect(0, (GCCollectionMode)77));
        Throws<ArgumentOutOfRangeException>(() => GC.CollectionCount(-1));
        Throws<ArgumentException>(() => GC.Collect(0, GCCollectionMode.Aggressive));
        GC.Collect(100); // as good as the highest generation
        Check.That(GC.CollectionCount(100) == 0, "there were collections of generation 100");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        Check.Fail($"no {typeof(T).Name}");
    }

    private static void Generations(Run run)
    {
        Check.That(GC.MaxGeneration is >= 0 and <= 2, $"MaxGeneration is {GC.MaxGeneration}");
        var objects = new object[] { new object(), new byte[10], new byte[100_000], new byte[5_000_000], GC.AllocateArray<byte>(10, pinned: true), "text", new string('x', 10) };
        for (int round = 0; round < 4; round++)
        {
            foreach (object one in objects)
            {
                foreach (int generation in new[] { GC.GetGeneration(one), GC.GetGeneration(new WeakReference(one)) })
                {
                    Check.That(generation >= 0 && (generation <= GC.MaxGeneration || one is "text"), $"GetGeneration of a {one.GetType().Name} returned {generation}");
                }
            }
            Heap.Some(run.Rng);
        }
    }

    /// <summary>
    /// ts-sharp starts one for each compilation (BatchHeap). If the answer is yes, there must be no collection until as much
    /// as was asked for is allocated.
    /// </summary>
    private static void NoGCRegion(Run run)
    {
        foreach (long size in new[] { 1L << 20, 50L << 20, 230L << 20 })
        {
            foreach (int objectSize in new[] { 40, 1000, 200_000 })
            {
                Heap.Full();
                bool started = objectSize < 85_000 ? GC.TryStartNoGCRegion(size) : GC.TryStartNoGCRegion(size, size / 2);
                if (!started)
                {
                    Run.Note($"TryStartNoGCRegion({size}) returned false");
                    Check.That(GCSettings.LatencyMode != GCLatencyMode.NoGCRegion, "the latency mode is NoGCRegion, but TryStartNoGCRegion returned false");
                    continue;
                }
                Check.That(GCSettings.LatencyMode == GCLatencyMode.NoGCRegion, $"the latency mode is {GCSettings.LatencyMode} after TryStartNoGCRegion returned true");
                int before = GC.CollectionCount(0);
                for (long allocated = 0; allocated < size * 4 / 10; allocated += objectSize + 24)
                {
                    GC.KeepAlive(Heap.Opaque(new byte[objectSize]));
                }
                Check.Equal(before, GC.CollectionCount(0), $"collections in a region without collections of {size} bytes");
                GC.EndNoGCRegion();
                Check.That(GCSettings.LatencyMode != GCLatencyMode.NoGCRegion, "the latency mode is still NoGCRegion after EndNoGCRegion");
                GC.Collect();
                Check.That(GC.CollectionCount(0) > before, "no collection after EndNoGCRegion");
            }
        }
    }

    private static void NoGCRegionErrors(Run run)
    {
        Throws<InvalidOperationException>(GC.EndNoGCRegion);
        Throws<ArgumentOutOfRangeException>(() => GC.TryStartNoGCRegion(0));
        Throws<ArgumentOutOfRangeException>(() => GC.TryStartNoGCRegion(100, 200));
        try
        {
            if (GC.TryStartNoGCRegion(1L << 46)) // 64 TB
            {
                GC.EndNoGCRegion();
                Check.Fail("TryStartNoGCRegion promised 64 TB");
            }
        }
        catch (ArgumentOutOfRangeException)
        {
        }
        if (GC.TryStartNoGCRegion(10 << 20))
        {
            Throws<InvalidOperationException>(() => GCSettings.LatencyMode = GCLatencyMode.Batch);
            Throws<InvalidOperationException>(() => GC.TryStartNoGCRegion(10 << 20));
            // .NET's own collector is confused now: it has ended the region, or not.
            TryEnd();
        }
        for (int i = 0; i < 3; i++)
        {
            if (GC.TryStartNoGCRegion(10 << 20))
            {
                TryEnd();
            }
            GC.Collect();
        }
        Throws<InvalidOperationException>(GC.EndNoGCRegion);
    }

    private static void TryEnd()
    {
        try
        {
            GC.EndNoGCRegion();
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>Whoever allocates more ends the region. Afterwards everything goes on as before.</summary>
    private static void NoGCRegionExceeded(Run run)
    {
        var model = new GraphTests.Model(run.Rng);
        model.Change(3000);
        if (!GC.TryStartNoGCRegion(20 << 20))
        {
            return;
        }
        for (int i = 0; i < 40; i++)
        {
            model.Change(300);
            for (int j = 0; j < 30_000; j++)
            {
                GC.KeepAlive(Heap.Opaque(new byte[1000]));
            }
            model.Verify();
        }
        Check.That(GCSettings.LatencyMode != GCLatencyMode.NoGCRegion, "a region of 20 MB is still there after 1.2 GB");
        Throws<InvalidOperationException>(GC.EndNoGCRegion);
        // A collection that is asked for ends it, too.
        Check.That(GC.TryStartNoGCRegion(20 << 20), "no second region");
        GC.Collect();
        model.Verify();
        if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
        {
            GC.EndNoGCRegion();
        }
        else
        {
            Throws<InvalidOperationException>(GC.EndNoGCRegion);
        }
    }

    private static void NoGCRegionCallback(Run run)
    {
        if (!GC.TryStartNoGCRegion(50 << 20))
        {
            return;
        }
        int called = 0;
        try
        {
            GC.RegisterNoGCRegionCallback(10 << 20, () => Interlocked.Increment(ref called));
        }
        catch (InvalidOperationException)
        {
            Run.Note("RegisterNoGCRegionCallback is refused");
            GC.EndNoGCRegion();
            return;
        }
        for (int i = 0; i < 30_000 && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion; i++)
        {
            GC.KeepAlive(Heap.Opaque(new byte[1000]));
        }
        for (int i = 0; i < 100 && Volatile.Read(ref called) == 0; i++)
        {
            Thread.Sleep(10);
        }
        if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
        {
            GC.EndNoGCRegion();
        }
        Check.Equal(1, called, "how often the callback of a region was called");
    }

    private static void LatencyModes(Run run)
    {
        var original = GCSettings.LatencyMode;
        var model = new GraphTests.Model(run.Rng);
        foreach (var mode in new[] { GCLatencyMode.Batch, GCLatencyMode.Interactive, GCLatencyMode.LowLatency, GCLatencyMode.SustainedLowLatency, original })
        {
            GCSettings.LatencyMode = mode;
            var actual = GCSettings.LatencyMode;
            // Not every collector has all of them: without collections in the background, there is no sustained low latency, and with
            // several heaps no low latency.
            Check.That(Enum.IsDefined(actual) && actual != GCLatencyMode.NoGCRegion, $"the latency mode is {actual} after it was set to {mode}");
            if (actual != mode)
            {
                Run.Note($"latency mode {mode} becomes {actual}");
            }
            for (int i = 0; i < 5; i++)
            {
                model.Change(500);
                Heap.Garbage(run.Rng, 20_000);
                model.Verify();
            }
        }
        GCSettings.LatencyMode = original;
        Check.That(GCSettings.LatencyMode == original, "the first latency mode could not be set again");

        Check.That(GCSettings.LargeObjectHeapCompactionMode == GCLargeObjectHeapCompactionMode.Default, "large objects are compacted by default");
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        var large = new List<byte[]>();
        for (int i = 0; i < 100; i++)
        {
            var data = new byte[200_000];
            data[i] = 1;
            if (i % 2 == 0) large.Add(data);
        }
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        for (int i = 0; i < large.Count; i++)
        {
            Check.That(large[i][2 * i] == 1, "a large array changed when large objects were compacted");
        }
        if (GCSettings.LargeObjectHeapCompactionMode != GCLargeObjectHeapCompactionMode.Default)
        {
            Run.Note("LargeObjectHeapCompactionMode is not reset by a full collection");
        }
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.Default;
    }

    private static void MemoryPressure(Run run)
    {
        int before = GC.CollectionCount(GC.MaxGeneration);
        for (int i = 0; i < 200; i++)
        {
            GC.AddMemoryPressure(50 << 20);
            Heap.Garbage(run.Rng, 100);
        }
        Thread.Sleep(50);
        for (int i = 0; i < 200; i++)
        {
            GC.AddMemoryPressure(50 << 20);
        }
        int after = GC.CollectionCount(GC.MaxGeneration);
        for (int i = 0; i < 400; i++)
        {
            GC.RemoveMemoryPressure(50 << 20);
        }
        if (after == before)
        {
            Run.Note("20 GB of memory pressure did not lead to a full collection");
        }
        Throws<ArgumentOutOfRangeException>(() => GC.AddMemoryPressure(0));
    }

    /// <summary>
    /// With collections in the background, .NET refuses the registration. The waits are for 0 ms: NativeAOT ends the process
    /// when any collection looks at the stack of a thread that waits here (it calls the collector without a frame that marks
    /// the way out of managed code).
    /// </summary>
    private static void Notifications(Run run)
    {
        GC.Collect();
        try
        {
            GC.RegisterForFullGCNotification(10, 10);
        }
        catch (InvalidOperationException)
        {
            Check.That(GC.WaitForFullGCApproach(0) is GCNotificationStatus.NotApplicable or GCNotificationStatus.Canceled, "a notification that was refused can be waited for");
            return;
        }
        var status = GC.WaitForFullGCApproach(0);
        Check.That(Enum.IsDefined(status), $"WaitForFullGCApproach returned {status}");
        status = GC.WaitForFullGCComplete(0);
        Check.That(Enum.IsDefined(status), $"WaitForFullGCComplete returned {status}");
        GC.CancelFullGCNotification();
        Check.That(GC.WaitForFullGCApproach(0) != GCNotificationStatus.Succeeded, "a notification came after it was cancelled");
    }

    private static void Configuration(Run run)
    {
        var configuration = GC.GetConfigurationVariables();
        Check.That(configuration != null, "GetConfigurationVariables returned null");
        GC.RefreshMemoryLimit();
        GC.Collect();
    }

    private static void PauseDuration(Run run)
    {
        var before = GC.GetTotalPauseDuration();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var keep = new object[200_000];
        for (int i = 0; i < keep.Length; i++) keep[i] = new object();
        for (int i = 0; i < 5; i++) GC.Collect();
        var pauses = GC.GetTotalPauseDuration() - before;
        Check.That(pauses > TimeSpan.Zero && pauses <= clock.Elapsed + TimeSpan.FromMilliseconds(50), $"the pauses of 5 collections take {pauses} of {clock.Elapsed}");
        GC.KeepAlive(keep);
    }
}

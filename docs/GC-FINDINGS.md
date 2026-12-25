# Findings of the stress tests, for the collector

State at the pause of 2026-12-25. Each has a test in tests/TsSharp.GcStress. Fixes are in progress on wip/gc.

## Critical finalizers run together with ordinary ones

Commit 5f82668 (and 9872fc2). `gcstress --only finalizer.critical-last` fails with every seed:
"the first critical finalizer ran after 0 of 300 ordinary ones". .NET's own (built-in, libclrgc) passes.

Promise: of objects that die in the same collection, those derived from CriticalFinalizerObject are finalized after all others. FileStream relies on it:
its finalizer flushes through a SafeFileHandle, which is critical.

    var h = new Critical();            // class Critical : CriticalFinalizerObject { ~Critical() => Console.WriteLine("critical"); }
    var o = new Ordinary(h);           // class Ordinary { ~Ordinary() => Console.WriteLine("ordinary"); }
    // both die in one GC.Collect(): "ordinary" must be first, also with 300 pairs

Cause: collect.cpp, findDeadFinalizable adds to one list in the order of allocation. The method table says it: not HasComponentSize and flag 0x2
(MTFlag_HasCriticalFinalizer in gc/env/gcenv.object.h). Two lists, ordinary first, are enough. (.NET empties the ordinary list again before each critical one.)

## A collection of a tiny heap takes 8-35 ms when the processors are busy

5f82668. The whole of gcstress takes 210 s instead of 20 s with .NET's own. TSGC_STATS=1 for the run with seed 5:

    17126 collections, 200807 ms (stop 1779, roots 34277, clear 3947, mark 9091, weak 147371, sweep 1202), longest 3273 ms

"weak" is three quarters. The heaps have a few MB; .NET's own takes 0.3-0.8 ms for such a collection (root.exception-filters: 3.3 s for 8,400).

    gcstress --only '^root.exception-filters$' --seed 5        65 s for 3840 collections
    gcstress --only '^dependent.chain$' --seed 5               11 s for 12 collections

What I think happens (from reading, not proven): each markAll() wakes all marking threads and waits for all of them, however little there is to mark.
In markDependent and after finalizers that is often one object. While the program's threads were just stopped, or other processes run, a woken thread gets a processor only after
milliseconds; meanwhile the others call sched_yield in Marker::run. dependent.chain is the worst case: a table whose entries depend on each other in reverse order needs one round for each entry, 1200 rounds x ~1-2 ms.

Ideas: mark alone while there are fewer than, say, 1000 objects on the stack, and wake others only when a chunk is full. For chains: after a pass over the dependent handles,
go on with those whose second object is new, or build a table from first object to handle when a second pass is needed.

## System.GC: small differences

5f82668. None of them matters to ts-sharp; the first two are one line each.

1. `GC.CollectionCount(100)` returns the number of collections; .NET returns 0 for generations that do not exist (`gcstress --only api.collect-arguments`).
2. `GCSettings.LargeObjectHeapCompactionMode = CompactOnce` stays; .NET sets it back to Default with the next full blocking collection. (A note, no failure.)
3. `GC.GetTotalAllocatedBytes(true)` counts whole runs, not objects: 1,106,430,848 for 1,000,000 arrays of 1,024 bytes (+8 %), with 5 collections in between.
   It fails api.allocated-bytes with some seeds (limit +7 %). .NET takes back what is left of each allocation area at a collection. It matters if a benchmark reads this number.
4. `TryStartNoGCRegion` always returns false, which is allowed. BatchHeap handles it.

## GC.SuppressFinalize searches a list

9872fc2 to 39a6be1. `gcstress --only finalizer.suppress-many`: 300,000 live objects with finalizers, then GC.SuppressFinalize for each, oldest first (what
Dispose does). More than 10 s (the test gives up); .NET's own takes 0.03 s for the whole test. Collector::removeFinalizable goes through the list from its end:
the time grows with the square of the number of objects.

A program that disposes the newest first does not notice, and ts-sharp has few such objects (FileStream, SafeFileHandle, threads).

Ideas, without a bit in the header: a hash table of suppressed objects, which the next collection compares with the list (then it is one lookup for each entry of the list and none in SuppressFinalize,
and ReRegisterForFinalize takes the object out of the table).

## 39a6be1: a new large array writes to all of its memory, if the place was used before

This is what the kernel killed at 10:31:47 and 10:31:49 UTC: `gcstress`, test memory.too-large, with TSGC_STICKY=1 and without, 6.9 and 12.3 GB. It is a regression:
9872fc2 and 5f82668 pass the same test with less than 400 MB.

    gcstress --only '^memory.too-large$'

    for (int i = 0; i < 2; i++)
    {
        GC.KeepAlive(GC.AllocateUninitializedArray<long>(Array.MaxLength)); // 16 GB, never touched
        GC.Collect();
    }

The first array costs one page. It dies, and its pages stay in largeFree as "not zero" (memory is not given back during a run any more). The second gets the same place, and
Heap::allocateLarge clears 16 GB with memset, so that all of it becomes resident.

Two independent things:

1. The flag GC_ALLOC_ZEROING_OPTIONAL (AllocateUninitializedArray, for arrays without references) is not looked at. .NET itself uses it for buffers of ArrayPool, File.ReadAllBytes,
   StringBuilder and others: they are cleared for nothing.
2. Clearing a large free place by memset makes pages resident that nobody has ever touched. Above some size (some MB), madvise(MADV_DONTNEED) is cheaper, and it costs memory only for
   what the program writes to.

The realistic case is a large table that is allocated, sparsely filled, and dropped: the next one of that size costs its whole size.

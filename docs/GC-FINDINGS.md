# Findings of the stress tests, for the collector

Each has a test in tests/TsSharp.GcStress. The newest come first; the commits are those of wip/gc.

| Finding | Seen in | State |
|---|---|---|
| Locks of dead objects stay in the table (no object headers) | 272831c | open: slow, not wrong |
| Cards of neighbouring large objects | ffa5d1a | fixed in b7da684 |
| Errors that reviewers found by reading (below) | fd6d995 to 015d11c | fixed up to 272831c |
| Table of locks grows without end | 0d04b5a | new table in 302ff84 |
| "Handle is not initialized" in a lock | 2b8fc13 | seen once, never again; new table in 302ff84 |
| The end of an array does not keep it alive | 82bae2a | passes with 9872fc2 |
| Critical finalizers, slow small collections, SuppressFinalize, cleared large arrays | 5f82668 to 39a6be1 | their tests pass with 302ff84 |
| LargeObjectHeapCompactionMode is not reset | 5f82668 | still so in fd6d995; harmless here: HeapTrimmer sets it before each use and never reads it |

## Locks of dead objects stay in the table

272831c without object headers. `thread.locks-of-the-dead` locks up to 2.4 million objects, each once, on four threads, with 2,000 calls of `GC.Collect(0)`. One run was stopped by the
watchdog after 100 s and looked like a hang. It was not: repeated with the same seed and options, the collections went on, only slower and slower.

| Time for seed 131 | Alone | Beside 12 busy processes |
|---|---:|---:|
| no headers, all collections full | not measured | 54 s |
| no headers, partial collections and the card check | 3.7 s; no collection was partial | more than 100 s |
| with headers | 0.3 s | 0.7 to 0.9 s |
| .NET's collector | 0.3 s | 0.5 to 0.7 s |

- **With partial collections,** an entry that has become old stays until the next full collection, and `GC.Collect(0)` never is one. 3.6 million objects (125 MB) were alive after 1,600 to 1,800
  collections. The card check walks over all of them each time and is most of those 100 s: without it, the same run takes 5 s.
- **With full collections only,** 140,000 to 200,000 objects stayed alive, where there are 1,100 with headers. From reading `ObjectHeader.cs`: a part of the table drops the entries of the dead only
  when it is full, and never gets smaller. After many locks at one time, it stays large. Not checked by an experiment.
- Whether it takes seconds or minutes for the same seed depends on whether the heap reaches the size from which on collections are partial.

ts-sharp calls `GC.Collect(0)` only in the language server, whose collections are all full. How many different objects it locks with `Monitor` has not been measured. The test now ends after 10 s.

## Found by reading, not by these tests

Two reviews of the collector, at fd6d995 and later, found a dozen errors that no test had shown. These are the ones that got a test, all fixed in 272831c. "Proven" means that the
test was seen to fail with the error and to pass without it:

| Error | Test | Proven |
|---|---|---|
| A marking thread that could not be made at the first collection: hang | `test_gc.py --only limits` | yes: fails with 6844a08 |
| No start under `ulimit -v`; a full address space did not lead to a collection | `test_gc.py --only limits` | yes: no start with 6844a08 |
| After a failed allocation the next one wrote to address 0 | `memory.exhausted` under `ulimit -v` | yes: crash with 2ed8632 |
| Medium objects that died young kept their gap until the next full collection | `memory.reuse-medium-gaps` | yes: planted fault 26 |
| Reference counted handles of dead objects were not cleared | `handle.ref-counted-dead` | **no: passes 6 of 6 times with 6844a08, which has the error** |
| Memory that could not be given back was taken for zero | `memory.locked-pages` | yes: fails with 015d11c |
| A store under a debugger's breakpoint kept no barrier when they were switched on | by hand, with gdb | by the reviewer, before the fix |

## Partial collections missed the beginning of a large object

ffa5d1a, only with TSGC_STICKY=1. `gcstress --only graph.large-neighbours --region 64` failed in 20 of 20 runs (10 seeds, with and without TSGC_VERIFY=1); with fd6d995 in none of
20 without object headers, and none of 20 with them.

If a program stored references into the end of one large array and into the beginning of the next one in memory, the walk over the cards looked only at the first array, and
cleared the card of the second. The new object in the second one was freed while in use. Cause: mark.cpp, markFromBundle went on in steps of a page from an address that was
not the beginning of a page.

The hunts had not shown it: their check ran after marking and noticed only what nothing else had kept alive. It came up with a check before marking, which was made
to find planted errors.

## Locks without object headers

`thread.locks-need-no-memory`: with 0d04b5a, 8 of 8 and 16 of 16 runs grew without end (598 MB). `thread.many-locks` and others: 98f4e54 loses locks in 9 of 47 and 14 of 49 runs.
With 2b8fc13, one run (seed 30084) ended with "Handle is not initialized"; 79 more did not. 302ff84: 262 runs, none failed. Since the third error was seen only once, that these
runs are clean does not prove that it is gone; the code that it was in is.

## The end of an array does not keep it alive

82bae2a, `interior.end-of-{small,medium,large}-array`. A ref or an empty span may point just behind the last element, and be the only reference to the array. .NET keeps the array.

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

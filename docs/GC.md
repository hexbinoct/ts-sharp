# A garbage collector for ts-sharp: design review

Goal: a new collector for .NET NativeAOT that serves one program, and brings its memory close to that of tsgo (the Go original)
without making it slower. This document reviews the possible designs, recommends one in stages with a measurable gate for each,
and says how it could fail.

**What became of it.** The collector exists ([src/TsSharp.Gc](../src/TsSharp.Gc/README.md)), and [GC-SHOWCASE.md](GC-SHOWCASE.md) has the result on all projects. This document was written before and while it was built, so most numbers in it are older: the live heap was
11 to 16 % larger, and marking slower (4 to 6 GB/s, now 6.2 with 4 threads and 2.2 with one). Where the design was not followed, or did not hold:

- *Collecting:* a plain rule (4.3.2) in place of an estimate of the final heap (4.3.1). Collections look at everything up to 512 MB, and only then at what is new (4.4.1), so decision 2 below holds for one project of nine.
- *Large objects* kept a space of their own (4.1 proposed one range for all).
- *Evacuation* (4.7) and collections that can be abandoned (section 5) were not built.
- *"The collector alone cannot reach tsgo"* (decision 5) held for time and memory together only until the headers went and the program's live data shrank: on `-b` and emit it now needs less memory than tsgo at the same speed, on `--noEmit` 18 % more.

Where a number comes from is marked:

- **[M]** measured on this project ([BENCHMARKS.md](BENCHMARKS.md), mostly lanes 24A, 24E, 24F and 36)
- **[S]** from a source, linked in section 9
- **[C]** read in the code of the .NET runtime, v11.0.1
- **[E]** an estimate, or the result of a model in `tools/gcmodel`. To be replaced by a measurement.

## 0. The five decisions that matter most

1. **Reuse memory in steps of 16 bytes, not of 128-byte lines.** Immix without its defragmentation needs 45 % more memory on average,
   up to 361 % [S], and a design that never moves objects has given up that defragmentation. One *bit* per 16 bytes takes exactly the space of one
   *byte* per 128 bytes. Measured with the first version of the collector, dead and live objects alternate every 3-5 objects. With lines and holes from 512 bytes, the setting it began with, 58 % of the garbage of
   `--noEmit` can be used again; with exact gaps from 128 bytes 83 % (section 4.1) [M].
2. **After binding, collect only what is new.** This speaks against the starting idea "no generations". What survives its first few MB of allocation stays alive until its project ends (about 1 % of the old heap dies between two
   collections), and the checker hardly writes to old objects (1-3 % of the old heap lies on a card with a store) [M]. "Sticky" mark bits use that without moving anything: they are kept, and a collection marks new objects and what the cards name. Then 4 collections
   cost 75 ms instead of 141 for the 8 of Go's rule, with a smaller peak (298 against 340 MB) [E]. The runtime's own card barrier is enough. But then it cannot be removed, which would gain 2-3 % [M], so this is a trade: ~100 MB against 2-4 % of the time. Measure both.
3. **Do not copy Go's rule "collect at twice the live heap".** With everything stopped and 4 GB/s on 4 threads (measured: 3.9-4.8 at first, 5.1-5.6 now, section 4.2), it costs 12-25 % of a run [E]. Go hides that on idle cores; a stop-the-world collector cannot.
   No collection while files are loaded and bound. Mark everything when a project of `-b` ends: at that moment 41-60 MB are live instead of 250-290 [M]. In between, every 64 MB (new objects only), or up to a limit (if everything must be marked).
4. **Marking speed is worth as much as policy.** The time of all policies is inversely proportional to it. It went from 4.8 to 5.6 GB/s while this was written, and 4 threads are 2.9 times as fast as one, so up to 7.8 is possible [M]. And keep one door open that costs nothing now: a second bitmap,
   for collections that can be abandoned when a request arrives (language server). Evacuation is the other door; removing object headers closes it, and that is worth more (section 7).
5. **The collector alone cannot reach tsgo.** With no garbage at all the process would need about 310 MB for `src/compiler --noEmit`; tsgo takes
   312 MB *with* its garbage [M]. Realistic is 1.2-1.3× there instead of 1.8× with decision 2, and 1.45× without it; and 1.1-1.3× on `-b` instead of 3.4×. The rest is the live
   heap. The largest part that can be had without rewriting the program is the 8-byte header of each object: 26.5 MB, 11.5 % of the live heap, already shown to work on `wip/gc-runtime` [M].

## 1. The target in numbers

TypeScript 6, parallel, peak resident memory in MB [M]:

| | `-p src/compiler --noEmit` | `-b src` |
|---|---:|---:|
| tsgo: memory of the process | 312 | 408 |
| ts-sharp: memory of the process | 562 | 1,387 |
| ts-sharp: allocated in total | ~520 | ~1,400 |
| ts-sharp: live at the peak | 282 | 296 |
| tsgo: live | 220 | not known |
| ts-sharp: outside the managed heap | 15-25 | 15-25 |
| **ts-sharp: garbage and unused memory of the heap** | **~255** | **~1,070** |

Today's process runs these without any collection (lane 24F), so the peak is everything that was ever allocated.

What each idea can close, for `--noEmit` / `-b` [E, from the numbers above]:

| Part of the gap | Size | What helps |
|---|---:|---|
| Garbage that is not collected | 238 / ~1,070 MB | Collecting at all. How often: section 4.3 |
| Garbage that is collected but cannot be reused | 17 % of the garbage with exact gaps, 30-42 % with lines [M]: 27 or 47-66 MB | Granules instead of lines; evacuation |
| Metadata of the collector | 2.3 % of the heap (7 MB); .NET has some of its own today | Section 4.1. Not worth more effort |
| Headers: 3.3 M × 16 bytes | ~50 MB | Half of it can go: 26.5 MB measured on `wip/gc-runtime` (section 7) |
| Rounding of sizes | 0 | .NET objects are multiples of 8 bytes; Go's size classes round up by 3-5 % for such sizes |
| Source text as UTF-16, copied identifiers | 13 + 7 MB | The application |
| Outside the heap | 15-25 MB | Little: 10-14 MB are there before the program starts working |

So the floor is 282 + 7 + 20 ≈ **310 MB** (~280 without object headers, section 7), and the peak is that plus the garbage that we tolerate. Proposed targets:

| | today | target | stretch |
|---|---:|---:|---:|
| `--noEmit`, memory | 562 (1.80×) | ≤ 400 (1.28×) | 360 (1.15×) |
| `-b src`, memory | 1,387 (3.40×) | ≤ 510 (1.25×) | 430 (1.05×) |
| Time against today's default, paired runs | | ≤ +5 % | ±0 % |
| Language server after edits, `src/compiler` | 490 (tsgo 283) | ≤ 350 | 300 |
| Longest wait for a collection within a request | 130 ms seen | ≤ 10 ms | |

Whether 400 MB and 5 % fit together depends on what is marked. In parallel mode, 400 MB is a heap of 370 MB with 282 MB alive. If every collection marks everything, that is about two collections with 400-450 MB to mark: 8 % of the run
at 4.8 GB/s, 7 % at 5.6. If only new objects are marked, it is about 5 % [E].

type-fest is different: gigabytes are live, and memory is already equal to tsgo (6.6 against 6.8 GB). There the only question is the time to mark
a heap of that size, and that no table of the collector is sized for small heaps.

## 2. What the runtime allows

The interface was made for .NET's own collector. These parts of it decide between the designs. All read in the code [C].

- **One allocation pointer per thread, for all sizes.** `AllocFast.S` adds the size to `alloc_ptr` and compares with a limit. A free list per
  size, as in Go, cannot be reached from there: each object would take the slow path through `RhpGcAlloc`. With about 7 million objects and
  15 ns more for each that is 0.1 s of CPU [E]. *This rules out Go's design as long as the runtime is unchanged, whatever its other merits.*
- **Memory given to the fast path must be zero**, with the 8 bytes in front of the first object.
- **The write barrier stores first and then records.** The old value of the field is gone. So reference counting (which must decrement it) and
  snapshot marking (which must mark it) are impossible without a new barrier. What it does record, with no change to the runtime:
  - *cards*: one byte per 2 KB, if the new reference lies in `[g_ephemeral_low, g_ephemeral_high)`. A low of 1 records every reference except null:
    enough for generations that do not move;
  - *write watch*: one byte per 4 KB, if `g_write_watch_table` is set: enough for marking at the same time as the program runs.
- **The heap bounds must be the true ones.** It is tempting to set `g_lowest_address = g_highest_address`, so that copying an array does not touch
  the card table. That is right only for a collector that never collects. Otherwise it is a bug: `GcEnumObjectsConservatively` drops every value outside of these bounds. It is used even with precise
  stacks, for the arguments of an interface call that is being resolved (`HasStackRangeToReportConservatively`), so live objects would be freed,
  rarely. On arm64, `RhBulkMoveWithWriteBarrier` would also lose the fence that makes publication safe. Give the true range and
  a reserved card table; its cost is 0.05 % of the heap.
- **So some roots are guesses.** They come with `GC_CALL_INTERIOR | GC_CALL_PINNED`, and may point anywhere, also at free memory. The lookup must be able to say
  "no object here".
- **Objects may move.** The runtime reports the *addresses* of its roots, knows pinned ones, and keeps identity hash codes in the header, not in
  the address (`ObjectHeader.NativeAot.cs`). Pinned are: `fixed` variables, pinned handles, and the objects of static fields, which are
  allocated with `GC_ALLOC_PINNED_OBJECT_HEAP`.
- **Objects that are part of the executable (literals, precomputed objects) need no marking.** The compiler puts an object there only if its reference fields are
  read-only (`TypePreinit.cs`: "write barriers can't handle that"), and `RuntimeType` has no reference fields. A test of the address range skips them.
- **Several threads can scan the stacks**: `GcScanRoots` asks `IsThreadUsingAllocationContextHeap(context, number)` for each thread. An atomic claim in that function
  distributes them. Such workers should come from `IGCToCLR::CreateThread`, which marks them as "GC special" (debug builds of the runtime check that).
- **A thread that wants to continue says so.** `Thread::WaitForGC` calls our `WaitUntilGCComplete`. An unhurried collection can take that as a request to stop
  (section 5).
- **Stopping all threads** polls first, then sends signals, with waits of 5-100 µs. Expect 0.1-0.5 ms [E].

[Satori](https://github.com/VSadov/Satori), a complete alternative collector for .NET by one of its engineers, shows what the other way costs: 31,000 lines,
its own barrier of 560 lines of assembly for x64 alone, and 28 files of the NativeAOT runtime that differ from v11.0.1 (some only because
its base is another version). Its best idea, collecting the objects
of one thread without stopping the others, depends on that barrier, because each store must notice when an object escapes. Its structure is close to what is
recommended here: 2 MB regions, a bitmap with one bit per 8 bytes, prefetching through a queue of 8 and 16 objects.

## 3. Candidate designs

Memory is what is needed on top of the live heap. Costs for ts-sharp are estimates unless marked otherwise.

| Design | Extra memory | Cost of a collection | Allocation | Barrier | Pause | Complexity, risk in this contract |
|---|---|---|---|---|---|---|
| **A. Mark-region, never moves, 128-byte lines** (the starting idea) | 2.4 % tables; 19-34 % of the garbage lost within a project [M]; 45 % larger minimum heap than Immix with evacuation [S] | One mark | Bump into holes; fast path as it is | none | ~70 ms for 280 MB at 4 GB/s | Low. Fragmentation is the open question |
| **B. The same with exact gaps** (one bit per 16 bytes) — **recommended base** | 2.4 % tables; 11-22 % of the garbage lost within a project, ~0 after one [M] | One mark, +5-10 % for a second bit operation | as A, more and smaller holes | none | as A | Low |
| **C. B + evacuation of sparse blocks while marking** (Immix) | as B, plus 2-3 % of reserve [S] | Mark + copy of what moves | as B, in fuller blocks | none | + ~1 ms per 2-4 MB moved | Medium. All references to a moved object must be found: easy when all is marked in one stop |
| **D. Mark-compact, sliding** | Least: no gaps, no reserve | 2-3 passes over the heap. In .NET's collector marking is only ~20 % of such a pause [M] | Always at the end | none | 3-5 × A | High: relocation of all roots, pinned objects leave gaps anyway |
| **E. Size classes, mark-sweep** (Go) | 3-5 % rounding, 1.6 % bitmap; free slots of one size are useless to others | One mark; sweep is ~10 % [S] | **Not reachable from the fast path** | none | as A | Low, but the contract makes it slow |
| **F. Copying: semispace, or generations** | Room for a copy of all survivors. Survivors are > 50 % here, so up to 2 × live | Copies most of what it finds | Best | cards | as D | Medium. This is what .NET does, and lane 24A shows the result: collections promote nearly everything |
| **G. Reference counting with regions** (LXR) | 2 bits per 16 bytes | Work per store instead of per live object; a trace for cycles | as A | Needs the old value: **new barrier** (1.6 % in LXR [S]) | < 1 ms | Very high. The AST is full of cycles (parent links), so a trace is needed for nearly everything |
| **H. Arenas per phase, with handling of escapes** | 0 for what dies with its arena | 0 | as A | needs one to find escapes, or trust | 0 | Unsafe if trusted. As *placement* (section 6) most of the gain remains without risk |
| **I. B + sticky mark bits** (generations without moving) — **recommended after the base** | B + old objects that died since the last full mark: ~1 % of the old heap per collection [M] | Only what is new, and 1-3 % of the old heap [M]: ~20 instead of 235 MB late in a run | as B | cards, as today. Without barriers a run is 2-3 % faster [M], which this design gives up | 5-15 ms after the first | Medium. Every missing card is a crash, but the cards are the runtime's own |
| **J. B with marking beside the program** | Garbage that arises while marking; what is allocated meanwhile counts as live | More work than A in total (pages written to are marked again) | as B | write watch (no change) | 1-5 ms, twice | High. For the server, and for idle cores in a batch run |

Reasons for the choice:

- **Survival is high.** Of 520 MB, 282 stay (54 %). Every design that copies survivors pays for most of the heap, and collections with moving are what makes
  .NET's pauses 0.35-0.4 s long, with 20 % marking in them [M].
- **What is old stays.** Measured in section 4.4. It speaks for I, and against copying.
- **The heap grows until the end.** The curves behind section 4.3 rise until the end without emit; with emit, the peak is at 80 % of the allocation. The peak is what users see, so what counts is how much garbage is still there at that moment, not the average.
- **The Immix paper measures what matters here:** minimum heaps 14 % smaller than with size classes, 3 % larger than with sliding compaction, but *with*
  evacuation. Without it, "waste would inflate the amount marked by 23 % on average", and `javac`, a compiler, loses 20-25 % to its
  conservative line marks alone [S]. This is the strongest argument in the literature against design A, and the reason for B.
- **Mesh** (merges half-empty pages without moving addresses) needs slots of the same size at different offsets in a page, so it belongs to E. It saved 16-39 % in long-running
  programs and 2 % on SPECint [S]. Not for us.

## 4. The recommended collector

### 4.1 Data structures

One reserved range of addresses, 32 KB blocks, everything about the heap in tables beside it. Nothing is written into objects: a collection does not dirty
their pages.

| Table | Unit | Cost |
|---|---|---:|
| `marks`: start of each live object | 1 bit per 8 bytes | 1.56 % |
| `used`: memory covered by live objects | 1 bit per 16 bytes | 0.78 % |
| `blocks`: state, "reads as zero", number of gaps, free bytes, "do not move" | 8 bytes per 32 KB | 0.02 % |
| cards (required by the runtime for copied arrays) | 1 byte per 2 KB | 0.05 % |
| write watch (language server only, if ever) | 1 byte per 4 KB | 0.02 % |
| second `marks` (language server only, section 5) | | 1.56 % |
| **Batch compiler** | | **2.4 %** |

**Why `used` instead of lines.** The usual line table has one byte per 128 bytes. Those 8 bits can as well be 8 granules of 16 bytes. The part of the
garbage that becomes usable again, from `tools/gcmodel/holes.py`: blocks full of objects with sizes like ours (24 bytes to 2 KB, mean 78), half of them dead [E]:

| Dead objects come in runs of | lines of 256 | lines of 128 | lines of 64 | gaps ≥ 64 bytes | gaps ≥ 128 | gaps ≥ 256 |
|---|---:|---:|---:|---:|---:|---:|
| 2 (lifetimes independent of each other) | 24 % | 45 % | 58 % | 89 % | 72 % | 47 % |
| 4 | 46 % | 68 % | 80 % | 96 % | 91 % | 77 % |
| 16 (1.2 KB) | 83 % | 92 % | 96 % | 100 % | 100 % | 98 % |
| 64 (5 KB) | 96 % | 98 % | 100 % | 100 % | 100 % | 100 % |

So the question is how lifetimes cluster in ts-sharp. **They do not.** The first version of our collector (296424d, with `tools/gcmodel/gaps.patch`, which measures the gaps after marking), one collection at the given point of a parallel run [M]:

| | `--noEmit` at 300 MB | at 450 MB | react-hook-form-tests at 400 MB | at 600 MB | `-b src` at 1,000 MB, after `compiler` |
|---|---:|---:|---:|---:|---:|
| Live in small blocks | 169 MB | 221 MB | 176 MB | 242 MB | 55 MB |
| Garbage in small blocks | 77 MB | 158 MB | 181 MB | 290 MB | 757 MB |
| of it in empty blocks | 13 % | 8 % | 37 % | 24 % | 91 % |
| Usable: lines of 128, holes ≥ 512 (first version) | 55 % | 58 % | 73 % | 69 % | 99 % |
| Usable: lines of 128, all holes (Immix) | 66 % | 70 % | 81 % | 79 % | 99 % |
| Usable: exact gaps ≥ 256 bytes | 67 % | 72 % | 84 % | 83 % | 99 % |
| **Usable: exact gaps ≥ 128 bytes** | **78 %** | **83 %** | **89 %** | **89 %** | **99 %** |
| Usable: exact gaps ≥ 64 bytes | 87 % | 91 % | 94 % | 94 % | 100 % |

- The mean gap is 160-270 bytes, 3-5 objects. That is the upper half of the first table.
- Within a project, exact gaps from 128 bytes give 8-13 percentage points more than Immix lines without a minimum, and 16-25 more than the first version. For `--noEmit` that is 40 MB of the peak.
- The price is the number of gaps: 197,000 instead of 44,000 for 131 instead of 92 MB. At 50 ns for each that is 10 ms of CPU, spread over all threads. So the minimum should depend on need: 256 bytes while the heap is far from its limit, 128 near it.
- One run each. "Garbage" includes what threads had not used yet of their runs, at most a few hundred KB.
- When a project ends, nearly everything is in empty blocks, and every design works.
- 1,815 of 11,700 used blocks are less than a quarter full at 450 MB. They hold 6.4 MB. Moving that out would give 50 MB back as whole blocks, but most of it is usable in place. What only evacuation can reach is the 17 % that the gaps lose: 27 MB,
  12 % of the live heap in small blocks. So evacuation stays possible, and gaps from 64 bytes are the cheaper first try.

**Marking `used`.** When an object is scanned, its size is known. An object lies within one 64-bit word of the map (1 KB of heap) in > 90 % of the cases, so this is one
atomic OR with a mask, about 20 cycles: 3.3 M objects × 20 cycles / 4 threads = 6 ms per full mark at 2.8 GHz, against 2-3 ms for plain bytes [E]. If that
is too much: lines of 64 bytes as bytes (1.56 %).

**Small objects** (≤ 1 KB, nearly all) fill gaps by moving a pointer. A thread owns a whole block and takes its gaps in order, so gaps need no synchronisation. The smallest gap that is used
is a parameter (start with 128 bytes): below it, the slow path is taken for one or two objects, about 50 ns each.

**Medium objects** (1-16 KB) do not go into gaps of recycled blocks. They take a free block of the thread, and what is left of that block becomes an ordinary run for small objects. It
must not be thrown away when the next object does not fit: with 8 KB buffers that would lose a quarter of each block.

**Large objects** (> 16 KB) take whole blocks *of the same range*, and the tail of the last block goes to small objects. A separate space
for them means that memory freed there never serves small objects and the other way round, and both peaks add up. The hash tables of
a dead checker are the typical case. If separate spaces stay, freed large runs must be returned to the system at once.

**Threads**: two runs each, 64 KB for each of about 10 threads. Not relevant.

**Zeroing**: when a gap is opened, only that gap; free blocks in pieces of 8 KB (they stay in the 32 KB first-level cache); never for pages that are new from the system.

### 4.2 Marking

This is where the time goes: 90 % of a collection in Go, with at least 35 % of it waiting for memory [S].

**The loop.** The state of the art is the same everywhere: a stack of objects, with a small queue in front so that memory has time to arrive. OCaml 5 uses a ring of 256
that it keeps at least 64 full, .NET 16 slots, Satori 8 and 16 [S, C]. Garner et al. found that prefetching is worth 20-30 % of the collection time only
together with *late* marking (test the mark when an object leaves the queue, not when it enters) [S], because otherwise the test itself misses the cache. With a bitmap
beside the heap the two misses are separate, so use two stages:

```
scan(object):            for each reference r that lies in the heap: prefetch(bitmap word of r); put r into ring 1 (16)
r leaves ring 1:         already marked? drop it. Otherwise set the bit atomically; if this thread set it: push r on the stack
r leaves the stack:      prefetch(r), prefetch(r + 56 bytes); put it into ring 2 (16)
r leaves ring 2:         read its type and size, set `used`, add its size to the live bytes, scan it if it has references
```

- Test before the atomic operation: many references lead to objects that are already marked, and a plain read keeps the cache line shared.
- Ring 1 pays only if the bitmap does not fit into the second-level cache: 4.4 MB for 282 MB, against 1 MB per core here. Measure with and without it.
- Where we are: one collection near the end of a parallel run, machine otherwise idle, medians of 3 (min-max). The first version marks when a reference is found and shares full chunks; the second (7f167eb) has both rings and shares on demand. The two were measured an hour apart, not in turns [M]:

  | | Threads | Alive | Marking, first version | Second version | Speed | Whole pause |
  |---|---:|---:|---:|---:|---:|---:|
  | TypeScript 6 `--noEmit` | 1 | 273 MB, 3.8 M objects | 150 ms (140-192) | 140 ms (140-186) | 1.9 GB/s | 144 ms |
  | | 2 | | 87 ms (84-87) | 82 ms (82-95) | 3.3 GB/s | 85 ms |
  | | 4 | | 57 ms (46-73) | 49 ms (45-51) | 5.6 GB/s | 52 ms |
  | react-hook-form-tests | 4 | 288 MB, 4.1 M objects | 74 ms (69-74) | 56 ms (51-63) | 5.1 GB/s | 60 ms |

  Everything else is small: stopping the threads 0.1 ms, roots 1 ms, clearing the tables 0.8 ms, sweep 1.4 ms.
- Sharing on demand helped with 4 threads (scaling 2.6 → 2.9, and much less spread), the second ring hardly with one. One thread needs 37 ns per object, less than half of one cache miss of ~90 ns, so prefetching works, and the loop itself has perhaps 20 % left [E].
  Perfect scaling would be 7.8 GB/s. Suspects for the rest: atomic operations on the same bitmap words, memory bandwidth.
- Objects without references (strings, number arrays) still need a visit, for their size.

**Distribution.** Each thread has a private stack of 4 KB chunks (510 objects). It must share when *others are idle*, not when a chunk is full: a deep and narrow part of the heap (syntax
trees, linked lists of links) never fills one while three threads wait. Rule: every 64 objects, if a counter of idle threads is not zero and more than 32
objects are here, give half of them away. Arrays with more than 2,048 references are cut into pieces.

**The stack counts as memory.** It is needed exactly at the peak. In the worst case it holds every object once (26 MB for 3.3 M); usually far less. Chunks should come from free
blocks and go back there.

**End.** A thread that finds no work increases `idle`. One that sees shared work decrements `idle` *before* it takes the work. The marking is over when `idle` equals the number of
threads. Proof: work is held by a thread that is not counted, or it is shared. If all are counted, nobody holds any; the last one that was counted had seen no shared work, and only a thread that is not counted can share. Those who see
the end never go back.

**Order at the end of marking** (the runtime expects this one): strong and pinned handles, stacks → mark → dependent handles until nothing changes → clear short weak handles → queue unreachable objects with finalizers and mark from them → dependent
handles again → clear long weak handles and dead dependent ones.

**Green Tea**, Go's new marking, collects the marked objects of an 8 KB page and scans them together. It saves 10-40 % of the collection time [S], but it depends on one object size
per page, so that a bit number is an address. For us, ordering ring 2 by block would be the same idea. Only worth a try when the plain loop is measured.

### 4.3 When to collect

**The trade in one formula.** With a live heap *L*, an allocation rate *g*, and a marking speed *s*, a program that allocates only garbage and may use *E* more than *L* spends this part of its time marking:

    r = L · g / (s · E)          so          E = L · g / (s · r)

For `-b src`: g = 1,400 MB / 2.37 s = 590 MB/s, L ≈ 170 MB on average [E]:

| Extra memory E that is needed for | 4 GB/s | 8 GB/s | 12 GB/s |
|---|---:|---:|---:|
| 5 % of the time | 500 MB | 250 MB | 170 MB |
| 10 % of the time | 250 MB | 125 MB | 85 MB |

*Twice the marking speed is worth as much memory as half of the garbage.* This is why section 4.2 comes before all policies. Kirisame et al. show that if the exchange rate between
time and memory is to be the same everywhere, E should grow with the *square root* of L·g/s, not with L: `M = L + sqrt(L·g/(c·s))` [S]. That is a good rule for the server.

**A compiler run is not in a steady state**, so `tools/gcmodel/pacing.py` plays curves of the live heap. They were measured while this was written (a full collection every 20 MB, JIT build,
`--singleThreaded`; the parallel mode has 15-20 % more alive). The rest is a model: marking at 4 GB/s, 1.5 ms per collection besides, 85 % of the garbage reusable (as measured in 4.1). Time is the share of today's *parallel* run [E]:

| Policy | `--noEmit` (236 MB live at the end) | emit (299 MB) | `-b src` (248 MB) | react-hook-form-tests (290 MB) |
|---|---|---|---|---|
| never | 440 MB | 771 MB | 1,114 MB | 632 MB |
| live × 2, at least 4 MB (Go) | 8 collections, 12 %, 340 MB | 10, 14 %, 511 MB | 14, 13 %, 508 MB | 11, 26 %, 391 MB |
| live × 2, at least 64 MB | 4, 13 %, 362 MB | 5, 12 %, 498 MB | 9, 12 %, 494 MB | 5, 25 %, 410 MB |
| the same, and at the end of each project | | | 14, 15 %, 362 MB | |
| live × 1.5, at least 64 MB | 5, 17 %, 304 MB | 8, 21 %, 435 MB | 15, 20 %, 376 MB | 7, 36 %, 361 MB |
| **after loading, only what is new, every 64 MB; everything at the end of a project** (4.4) | **4, 7 %, 298 MB** | **8, 9 %, 397 MB** | **15, 10 %, 347 MB** | **7, 13 %, 370 MB** |
| the same, every 128 MB | 2, 5 %, 329 MB | 5, 8 %, 407 MB | 10, 9 %, 375 MB | 4, 11 %, 399 MB |
| **up to a limit: 1.5 × the final live heap** | **1, 5 %, 354 MB** | **2, 7 %, 476 MB** | **5, 5 %, 380 MB** | **1, 7 %, 451 MB** |
| up to a limit: 1.3 × | 2, 10 %, 323 MB | 3, 10 %, 413 MB | 6, 7 %, 340 MB | 2, 15 %, 404 MB |
| 1.3 ×, guessed 20 % too low | 3, 14 %, 288 MB | 6, 20 %, 360 MB | 9, 13 %, 322 MB | 4, 30 %, 342 MB |
| 1.3 ×, guessed 25 % too high | 1, 5 %, 384 MB | 2, 7 %, 486 MB | 5, 5 %, 403 MB | 1, 8 %, 471 MB |
| **a limit from what loading has allocated** (4.3.1) | **1, 5 %, 403 MB** | **3, 10 %, 429 MB** | not modelled | **2, 16 %, 430 MB** |
| the best possible for 1.3 × | 2, 8 %, 307 MB | 3, 10 %, 389 MB | 5, 7 %, 322 MB | 2, 13 %, 377 MB |

Memory outside of the heap and the tables, about 30 MB, is not included. Part of the time comes back, because reused memory needs no page faults (11 % of the CPU in lane 24F, before 2 MB pages).

What follows from it:

- **Marking only what is new beats everything that marks all of it**, also the best possible placement: 298 MB for 75 ms, against 307 MB for 96 ms. And it needs no guess.
- **A limit beats a factor**, if everything is marked. The factor collects often while the heap is small, when nearly everything is alive, and then allows the largest garbage at the end, where it counts. The limit does the opposite, and comes close to the best possible.
- With a guess that only uses what is known (section 4.3.1), about half of this advantage remains.
- A wrong guess is not a disaster: too low costs time, too high costs memory, and the results stay in the range of the factors.
- `-b` profits most: 380 MB and 30 MB outside the heap are about what tsgo takes. With the larger live heap of the parallel mode it would be ~480 MB, 1.2×.
- react-hook-form-tests is the expensive case: it allocates 810 MB/s, and a collection of 60 ms is 7 % of 0.78 s. But it has room: it takes 0.70 × the time of tsgo today.
- A small first threshold is a waste. Go's own compiler raises it to 128 MB for the same reason [S].

**The rule** for the batch compiler, as long as each collection marks everything (with section 4.4 it becomes simpler, see there):

1. No collection before 64 MB are in use, nor while files are being parsed and bound.
2. When loading is done, with *A* bytes allocated: *X* = 1.25 · A. Collect when the heap in use reaches `P = 1.5 · X`.
3. After a collection with *L* alive: if `P - L < 0.35 · L`, the guess was too low; set `X = 1.33 · L`, so P is twice the live heap, as in Go. The next collection is due after `max(48 MB, P - L)`.
4. When the program says that a project has ended (section 6): collect if at least 32 MB were allocated since the last time, and start again with 1.
5. When it says that the last phase has begun: no further collection below 2 · X. The end is near, and exiting is the cheapest collection.
6. Never above 3/4 of the memory limit of the container: from there on E shrinks to what is left, at least 16 MB.

In the model this costs about half of the time of Go's rule for a similar peak. It is not as good as a limit that is known exactly. What remains to be won is in steps 4 and 5, and in section 4.4.

For the server, whose live heap is constant, use the formula: `E = L · g / (s · r)` with the measured *g* and *s*, and *r* = 3 %.

#### 4.3.1 What predicts the final live heap?

Not the source text, which was the first idea. Loading does: the bytes that were *allocated* when parsing and binding are done. Measured with `--noEmit --singleThreaded`, the heap after two forced collections at the end,
and the same with `--noCheck` (one run each):

| Project | Final live heap *X* | Source text | X per byte of it | Allocated by loading *A* | X / A | Guess 1.25 · A |
|---|---:|---:|---:|---:|---:|---:|
| ky | 32 MB | 0.2 MB (without the built-in libraries) | 158 | 40 MB | 0.78 | below the minimum of 64 MB: no collection |
| yjs-ts7 | 115 MB | 1.1 MB | 102 | 92 MB | 1.24 | 0 % |
| vscode-languageserver, client | 64 MB | 3.2 MB | 20 | 51 MB | 1.26 | 0 % |
| react-hook-form-tests | 307 MB | 6.6 MB | 47 | 214 MB | 1.43 | -13 % |
| TypeScript 6 `src/compiler` | 248 MB | 12.4 MB | 20 | 215 MB | 1.15 | +9 % |

Five projects, and the 1.25 was fitted to the same five: check it on others. It cannot work for type-fest, where little text makes gigabytes of types, and it does not know of emit. So the rule must notice when it was wrong.

**Memory back to the system.** During a batch run: no. Reusing a block costs less than a page fault, and returning memory does not lower a peak that has
already happened. After a collection that finds less than half of the heap alive (a project of `-b` has ended), free runs above the next trigger may go.

**2 MB pages** were worth 4-13 % of the time in lane 24F, but they work against small heaps: up to 50 % more memory according to Go's guide [S]. The tables of the
collector must not get them (six tables, each with up to 2 MB for its first byte, are 12 MB, as much as a whole small project needs; note that `BatchHeap.FindMapping` asks for all adjacent anonymous mappings, so tables
next to the heap would be included), and blocks must be
handed out from low to high addresses. In the server they should be off: with `max_ptes_none` = 511, the default, the kernel later fills returned holes with zeros
again.

#### 4.3.2 The rule as it was built

**The first collection after 288 MB have been allocated, each further one after max(128 MB, a quarter of what is alive), and one when a project of `-b` ends.
While a compilation runs, none before the memory that the process already has is used up again.** No guess, no hint about the size. The steps above are not in the code.

*What the last sentence is worth.* Only the largest amount of memory counts, so filling freed memory again costs nothing. `-b`, 3 rounds: 11 collections in place of 15, 256 ms of pauses in place of 353, at the
same peak (485 against 488 MB, library).

*Close to a limit.* The heap may use three quarters of what the machine or the container has. When less than the usual amount is left, the next collection comes when that is used, at the earliest after 16 MB or a sixteenth of what is alive.

*Early collections buy next to nothing.* `--noEmit`, 6 paired rounds, linked in, no barriers and headers; today's program 1.06 s and 557 MB, tsgo 309 MB:

| First / then, MB | Collections | Pauses | Peak | Wall against today |
|---|---:|---:|---:|---:|
| 48 / 48 | 9 | 268 ms | 365 MB | +17.6 % ± 3 |
| 64 / 64 | 7 | 223 ms | 366 MB | +17.9 % ± 7 |
| 96 / 96 | 4 | 125 ms | 386 MB | +7.1 % ± 2 |
| 128 / 128 | 3 | 98 ms | 384 MB | +6.9 % ± 6 |
| 192 / 96 | 3 | 114 ms | 386 MB | +10.5 % ± 5 |
| **288 / 128** | 2 | 88 ms | 390 MB | +3.7 % ± 4 |
| 256 / 192 | 2 | 89 ms | 426 MB | +1.9 % ± 3 |
| 384 / 128 | 1 | 45 ms | 420 MB | -6.1 % ± 2 |
| never | 0 | 0 | 495 MB | -10.2 % ± 4 |

*Judged on projects of all sizes*, since where a project happens to end can make any rule look good. 5 paired rounds each, median peak in MB, mean of the paired differences of the wall time ± standard error:

| | Allocated | Today | Never collect | 288 / 128 | tsgo |
|---|---:|---:|---:|---:|---:|
| ky | 44 | 79 | 68, -22 % ± 4 | 68, -22 % ± 5 | 52, -13 % ± 5 |
| yjs | 194 | 254 | 224, +4 % ± 4 | 224, +2 % ± 8 | 139, +24 % ± 10 |
| react-hook-form | 214 | 278 | 244, 0 % ± 7 | 245, -4 % ± 9 | 144, +13 % ± 4 |
| react-hook-form with tests | 655 | 788 | 695, -15 % ± 3 | 471, -1 % ± 5 | 381, +16 % ± 6 |
| vscode-languageserver `-b` | 1,087 | 1,266 | 1,138, -9 % ± 2 | 304, -1 % ± 4 | 228, +1 % ± 4 |
| TypeScript 6 `--noEmit` | 464 | 555 | 497, -3 % ± 3 | 398, +6 % ± 5 | 310, +4 % ± 4 |
| TypeScript 6 emit | 771 | 887 | 810, -13 % ± 3 | 516, -3 % ± 3 | 492, -1 % ± 3 |
| TypeScript 6 `-b` | 1,213 | 1,372 | 1,259, -9 % ± 3 | 436, to be repeated | 417, +7 % ± 3 |

(These builds could hang, see "Correctness" in section 8; runs that hung are not in the medians, and spoil the mean of `-b`.)

*What did not help.* `tools/gcmodel/rules.py` plays rules on the measured curves of nine projects, and agrees with the measurements (391 MB, 2 collections, 448 MB marked for `--noEmit`; measured 390, 2, 450).

- **The square root of the live heap**, which theory recommends for a steady state: 10 times the root of the live MB was measured on all projects. It is as good as the quarter, not better: less memory on vscode-languageserver (271 MB) and more on emit (543).
- **A first collection after 96 MB** saves 25 to 45 MB in projects that allocate 100 to 288 MB, and costs large ones two collections that change nothing. Projects below 288 MB are not collected at all; they still need 12 % less than today, because their objects have no headers.
- **An estimate of the final size** when loading is done (4.3.1): 3 collections and 422 MB on `--noEmit`, no better than a constant, and wrong for type-fest. Taken out.

### 4.4 Collect only what is new

The study of lifetimes (`wip/gc-study`) recorded every object of a run. TypeScript 6 `--noEmit` [M]:

- 41 % of the bytes are dead before the next 2 MB have been allocated. Of the rest, almost nothing dies any more: 58 % of all bytes are alive after 4 MB, and 60 % after 56 MB. Of objects older than 126 MB, none dies before the end.
- Old objects that die between two collections 32 MB apart: 0-2.6 MB of 60-285 MB, at most 1.2 %. In react-hook-form-tests and type-fest it is the same: type-fest loses 0-60 MB of up to 5,400 per *512 MB* allocated.
- Stores, counted in the barriers, parallel run, one collection every 32 MB:

| Allocated | New and alive | Old | Old objects on cards of 2 KB with a store | Stores |
|---:|---:|---:|---:|---:|
| 95 MB (parsing) | 30 MB | 58 MB | 3.2 MB (6 %) | 1.8 M |
| 159 MB (**binding**) | 23 MB | 116 MB | **48 MB (41 %)** | 2.4 M |
| 191 MB (**binding**) | 21 MB | 140 MB | **33 MB (24 %)** | 1.9 M |
| 255 MB (checking) | 17 MB | 176 MB | 2.6 MB (1.5 %) | 2.0 M |
| 352 MB | 16 MB | 219 MB | 5.7 MB (2.6 %) | 2.2 M |
| 448 MB | 14 MB | 260 MB | 6.0 MB (2.3 %) | 2.9 M |

So while checking, a collection has to look at 20 MB instead of 190-270 MB. That is about 5 ms on 4 threads. .NET has generations, too, and lane 24A found them expensive. The reason was not the idea, but the copying: everything that survives was moved, and
survivors are most of the heap.

**How it works.** Sticky mark bits (Demers et al. 1990; "Sticky Immix" in the literature of section 11): marks are not cleared. A marked object is old. A partial collection:

1. Roots as always. A marked object is not followed.
2. For each dirty card: the marked objects that overlap it are scanned again. The bitmap gives their starts; the last one before the card may reach into it, so go back to the previous bit. Then the card is cleared.
3. Mark, sweep and reuse as always. New survivors are old from now on.
4. A full collection clears marks and cards first. It is due when a project ends, when partial collections have found less than 20 % of what they looked at to be garbage, and in the server in idle time.

**What it needs from the runtime: nothing new.** `g_ephemeral_low` = 1 and `g_ephemeral_high` = the end of the heap make the barrier set a card for each reference it stores, except null and references to objects of the program. The card table is there anyway, for copied arrays.

Cost: *nothing compared with today.* .NET's own collector sets exactly these two values (`gc.cpp`, "ephemeral_low = 1"), so today's program already goes through the whole barrier, 40 M times in this run. What we give up is a gain: `wip/gc-runtime` removes the barriers from the
program and measured 2-3 % of the time. So a partial collection has to save more than that against a well-placed full one. In the model it does on `--noEmit` (298 instead of 403 MB for 1.4 % more time, without barriers 2-3 % less), but not by much. *It is a trade of ~100 MB against 2-4 % of the time, and must be measured as such.*
A middle way: switch the cards on only when loading is done (`StompWriteBarrier` during a stop), with a full mark at that moment. That skips the 10 M stores of parsing and binding, and the dirty cards of binding.

**Two conflicts with the code of today** (7f167eb):

- The bitmap also holds a bit for the first object of each *run*. Kept over a collection, such a bit would declare a possibly dead object old. Run starts need their own place, or must be taken out at the beginning of a collection.
- `wip/gc-runtime` links the collector into the program *without* write barriers. That excludes this section. Decide by measurement, not by order of arrival.

**The rule for the batch compiler with it:** nothing before loading and binding are done; then a full mark; then a partial collection every `max(64 MB, L / 4)`; a full one when a project ends. The L / 4 is for type-fest, where 64 MB would mean 290 collections.

#### 4.4.1 Barriers that are switched on when they pay

Section 0 calls it a trade: sticky marks need a write barrier, and no barrier is worth 2 to 4 % of the time. It turned out not to be one. **The program starts without barriers. When a collection finds more than 512 MB alive, the
collector turns the plain stores in the program's code into calls**, while all threads are stopped, and from then on most collections look only at what is new.

- *How.* When the program is linked, the 43,000 calls of .NET's barrier are replaced by stores with a prefix that no compiler writes (docs/GC-RUNTIME.md, section 2). They are as long as a call, so they can become calls again. The build stops if the code contains the
  same bytes anywhere else. Searching 11 MB of code and changing it takes 11 to 20 ms, once, and 11 MB of code become private memory of the process.
- *What the barrier records.* Only stores into old objects. An object is old if the map of used memory (4.1) has it, since that map is only written by collections. Before the barrier asked that, stores into new objects set cards, too, and since new objects fill the gaps between old ones, a partial
  collection of type-fest had to look at 770 MB of old memory. Now it is 10 to 80 MB, and it takes 25 to 65 ms at 4.6 GB alive, where a full one takes 500.
- *If the system does not allow to change code* (macOS on ARM, hardened Linux): all collections stay full. Nothing else depends on it.

type-fest, median of 2 to 3 paired rounds in quiet series (today: with the smaller live data of main 4c577e9):

| | Peak | Wall against today | Collections (partial) | Pauses |
|---|---:|---:|---:|---:|
| today | 5,591 MB | | | |
| tsgo | 6,855 MB | -6 % | | |
| all collections full (older main: today 6,430 MB) | 6,921 MB | +14 % ± 5 | 36 | 14.8 s |
| partial ones after 1/4 of what is alive | 5,807 MB | -13 % ± 2 | 38 (27) | 3.1 s |
| **after 1/8** | 5,623-5,678 MB | -7 to -10 % ± 2 | 67 (56) | 3.3 s |
| after 1/16 | 5,441 MB | +3 % ± 3 | 118 (106) | 4.4 s |
| after 1/25 | 5,368 MB | +9 % ± 2 | 162 (151) | 4.9 s |

(The last two are not slower because of their pauses, but because threads fill smaller and smaller gaps: 7 to 9 s of CPU in place of 4.7.)

*Why 512 MB.* The switch and the barriers cost time at once, and pay only with further collections. Switched on at 256 MB, TypeScript 6 emit takes 1.4 % longer, at 180 MB 4 %; react-hook-form with tests at 150 MB 10 %. The peak falls by 11 MB at most. For type-fest, 256 and 512 MB are equal.

*How it is checked.* A store without its card is an object freed too early, much later. So with `TSGC_VERIFY=1` or `TSGC_CHECK_CARDS=1`, before each partial collection all old objects are searched: each reference to a new object must have its card. Afterwards, each object that is kept may refer only to
others that are kept. The first of the two finds a planted error (every 200th place keeps its plain store) in one run of `-b`. The second would have found the one real error of this part: a card at the end of a large object hid the beginning of the next one.

### 4.5 Interior pointers and guesses

References into the middle of an object come only from stacks and registers: some dozens per collection. No table is needed. The heap of a block is a gapless sequence
of runs, so: take the last bit of `marks` at or before the address (object starts of the last collection, plus one bit for the start of each run), then walk from object to object. Before
the walk, the runs of all threads are closed. At most 32 KB are read: 1-2 µs. If the walk ends in memory without a type, or behind the end of its run, there is
no object, and a guessed root is ignored.

This needs the bits of the *last* collection, so all roots are looked up before the bitmap is cleared. That is fine with one stop per collection, but it is the reason
why a collection cannot be abandoned unless there is a second bitmap (section 5).

### 4.6 Sweeping

There is none in the usual sense. The free memory *is* the zeros in `used`: 2.2 MB of bitmap for 282 MB of heap. One pass, 0.2-0.5 ms on 4 threads, counts for every block the free bytes and gaps, and sorts it: free, usable, full. No object is touched, no list is
written into free memory. Blocks are then handed out by address, lowest first, so that the end of the heap stays empty.

### 4.7 Evacuation, if the numbers ask for it

Only possible as long as objects have headers: without them the address is the hash code (section 7).

The Immix way, simplified: *an object that is a direct root stays where it is.* Then no stack is ever rewritten. This is what conservative collectors do, and it costs next to nothing: with all of the stack as guesses,
0.03 % of the heap is pinned [S].

1. Before marking: choose blocks with less than 1/4 in use at the last collection, as many as fit into the free blocks at hand. Clear the choice for each block with a direct root or a pinned object.
2. Mark with a second version of the loop, in which the queues hold the addresses of fields. For a reference into a chosen block: copy the object, publish the new address in its type field with a compare-and-swap (bit 0 set), and write the new address into the field.
3. Chosen blocks are free afterwards, except those in which a copy failed for lack of room.

The normal loop does not change. Cost: ~1 ms per 2-4 MB. Gate: more than 8 % of the live heap in unusable gaps at the peak.

## 5. The language server

**Everything must be marked here, section 4.4 does not apply.** The study recorded a session with edits: live 150-170 MB, and per 8 MB allocated up to 12 MB of *old* objects die, the checker of the text before [M]. A collection of new objects only would keep it, which is the problem of lane 36.

The state today [M]: live 160 MB and constant, 16-20 MB of garbage per edit, 490 MB of memory after the edits (tsgo 283), collections of 20-55 ms between two answers. The old checker is garbage from a single moment on: the next edit.

- **A collection that can be abandoned.** Marking changes nothing in the heap. With a second bitmap, a collection that is under way in an idle moment can simply be dropped when a request arrives: the old bitmap is still valid. The signal costs nothing: a thread that wants to run managed code
  calls `WaitUntilGCComplete`, which sets a flag, and markers look at it every 64 objects. The wait is then ~0.1 ms plus the restart, not the 30-50 ms of a full mark. A compacting collector cannot do this. After three attempts, or when memory reaches twice the live
  heap, the collection runs to its end.
- **When.** 10 ms after an answer, if at least `E = L · g / (s · r)` was allocated: with L = 160 MB, g = 110 MB/s (16 MB per edit, 7 edits per second at the fastest), s = 4 GB/s and r = 3 % that is ~150 MB, or 75 MB at 8 GB/s. So ~260 MB in place of 490.
- **After 5 seconds without a request**: a full collection, then all free runs of 64 KB or more go back with `MADV_DONTNEED` (not `MADV_FREE`, which leaves the memory in our account until the system is short of it). 2 MB pages off.
- **Marking beside the program** (design J) only if abandoned collections turn out to be common while someone types. The write watch makes it possible: Boehm's "mostly parallel" scheme, also used by .NET's background collection. Order: switch the watch on in a short stop and take the roots; mark while the program runs, with new
  objects born marked; in a second stop look at the roots and every page written to again.

## 6. What only we can do

The collector knows its program. The rule that keeps it honest: **a hint may change when a collection happens and where an object is put, never whether an object is alive.** A wrong hint costs time or memory, and never correctness.

| What the program can say | How, without a new interface | What it saves |
|---|---|---|
| "A phase ended": after binding, after the checkers, at the end of a project in `-b` | `GC.Collect(0, GCCollectionMode.Optimized)`, which a collector may ignore | `-b`: 41 instead of 248 MB to mark, and ~100 MB of the peak [E] |
| "Loading is done" | `GC.TryStartNoGCRegion(size)`, with the size that is expected to come | The limit of section 4.3: 1-3 collections instead of 4-11, 4-10 % of the time [E] |
| "This is the last phase" | `GCSettings.LatencyMode` | The last, most expensive collection: 40-70 ms |
| "What this thread allocates now belongs together": syntax trees, one checker, one emitted file | needs an exported function | Blocks that die as a whole: longer runs of garbage, less need for evacuation. Same idea as the arenas of tsgo for its nodes, but safe |
| "This checker is dead" (language server, when a snapshot is released) | as a phase end | The right moment for the next idle collection |
| "This lives forever": the `lib.*.d.ts` trees in the server | as a separate place. Their blocks are marked once, and again only if cards show changes | Marking of up to 1/4 of the server's heap [E] |
| Types that never contain garbage, or never survive | nothing to say: the collector can count this per type itself | |

**Is it still a fair showcase?** Yes, with two conditions. The same hints must be given to .NET's collector in the comparison, and we must publish the result without hints next to it. tsgo itself has hand-written arenas for its nodes and collects the garbage of the
server after 30 idle seconds, so knowledge about the program is part of the game on both sides. *Not* fair, and not proposed: freeing memory because the program says so, or leaving out reference fields that "cannot matter".

Compilers without a collector go further. DMD frees nothing unless asked to (`-lowmem`), and Clang has a flag to skip freeing at exit (`-disable-free`) [S]. Today's `BatchHeap` is the same decision. It is right for time, and it is what made the memory 1.8-3.4 times that of tsgo.

## 7. The live heap: next to the collector

If the collector meets its targets, two thirds of what remains is the live heap. `wip/gc-runtime` works on this part, and its document has the details. What it means for the design:

1. **No object headers.** Each object has 8 bytes in front: 4 unused, 4 for lock and hash code. That branch runs without them, with the .NET SDK as it is and one replaced class of CoreLib: -26.5 MB, -11.5 % of the live heap of TypeScript 6 [M]. For comparison, HotSpot went from 12 to 8 bytes in Java 25 and
   reports 22 % less heap on SPECjbb2015 [S]. This is more than any policy of this document brings at the same time, and it makes the floor of section 1 ~280 MB instead of 310. Consequences:
   - The hash code is then the address. **So objects can never move**, and evacuation (4.7) is out. That is the better side of the trade: 26 MB for certain against at most 27 MB of gaps, most of which smaller gaps can recover.
   - The smallest object has 16 bytes. One bit per 8 bytes is still enough for the starts, and so is a granule of 16 for `used`, if gaps are rounded inwards.
   - A `ref` to the end of an array is also the address of the next object. Both have to be kept.
2. **UTF-8 source text**: 13 MB, and all positions change meaning. An application decision that has been taken the other way.
3. **32-bit references**: 49 MB more by the estimate of that branch, but a compiler of our own. No.

## 8. Stages and gates

All times are paired runs against today's default, at least 15 pairs, on the machine of BENCHMARKS.md. All outputs byte for byte the same.

| Stage | Content | Gate | If it fails |
|---|---|---|---|
| **0. Facts** | A collector that never collects. Log of lifetimes. Marking speed on a copy of the real heap | Floor ≤ 330 MB for `--noEmit`. Known: garbage runs, X / A on more projects, GB/s with 1, 2, 4 threads | Floor too high: find native memory first |
| **1. Stop, mark, reuse** | B, with Go's rule, no hints. Handles, finalizers, large objects | All tests, also with a collection every 1 MB and freed memory poisoned. ≥ 6.5 GB/s on 4 threads (now 5.1-5.6). ≥ 85 % of the garbage reused after the first collection | Marking slow: section 4.2, sharing first. Reuse low: smaller gaps, then evacuation |
| **2. Placement of collections** | Section 4.3, hints | `--noEmit` ≤ 400 MB and `-b` ≤ 510 MB at ≤ +5 %; small projects (ky, yjs) not slower: no marking thread is started before the first collection | Above +5 %: go on to stage 3; if that fails, a limit of 2 · X, still half of today's memory on `-b` |
| **3. Only what is new** | Section 4.4 | Against the same collector without barriers (2-3 % faster): ≥ 60 MB less on `--noEmit` for ≤ 4 % more time. A partial collection while checking ≤ 15 ms | Drop, and take the barriers out |
| **3b. Evacuation** | Section 4.7 | Only if > 8 % of the live heap is unusable at the peak. Must bring ≥ 5 % of memory | Drop |
| **4. Language server** | Section 5 | No request waits > 10 ms for a collection; ≤ 350 MB after the edits; ≤ 200 MB after 30 s | Marking beside the program |
| **5. type-fest, many cores** | Pauses with GBs alive; 8-16 threads | Not slower than today, ≤ today's memory | A larger E above 1 GB; at most 8 markers |
| **6. Headers** | Section 7, 1. Done on its own branch | ≥ 20 MB on TypeScript 6, no time lost | Keep them, and evacuation becomes possible again |

**Not to build:** size classes, semispace, reference counting, Mesh, per-thread collection, a concurrent sweep (there is nothing to sweep), NUMA support.

### Correctness: each race and why it is none

| Race | Argument |
|---|---|
| Two threads mark the same object | `fetch_or` returns the old word: exactly one sees the bit clear, and only that one scans. Order does not matter, since the heap does not change while threads are stopped |
| `used` bits of neighbours in one word | Atomic OR. A plain store would lose bits |
| The collector reads an object that a program thread has just made | A thread stops only at a safe point. `RhpNewFast` stores the type before it moves `alloc_ptr`, and it is not a safe point; `RhpGcAlloc` sets type and length before it returns. On arm64, `SuspendAllThreads` ends with a process-wide barrier |
| Threads outside of managed code keep running | They may hold references only in handles or pinned, and write only into pinned memory. Nothing moves, or pinned blocks do not. They stop at the return, in `WaitForGC` |
| A thread between store and card (sticky) | The barrier is a leaf helper without a safe point: "no GC can occur between here and the card table update" (`WriteBarriers.S`) |
| Allocation context of a stopped thread | Closed at the start of each collection. The runtime then resets `combined_limit` itself, if `alloc_limit` is 0 (`GcEnumAllocContexts`) |
| A thread ends | `Thread::Detach` calls `FixAllocContext` with the thread list locked: give back the run and our data there |
| Two threads want to collect | One lock. The second one looks at the counter again when it has it, and must wait in preemptive mode, or the first one never stops it |
| Page written to while its watch byte is cleared (design J) | The barrier skips the byte if it is already set, without a fence. So: clear the byte, *then* a process-wide memory barrier, *then* read the page. .NET does it the same way (`softwarewritewatch.cpp`) |
| A copy races with another copy (evacuation) | Compare-and-swap on the type field. The loser takes back its bump. Nobody else reads the type meanwhile, except through a check of bit 0 |
| `Monitor.Exit` while the table of locks grows (objects without headers) | **Was one:** the search without a lock could miss the entry, so a lock was never released. About one parallel `-b` in 40 ended with an exception or never, also without any collection. Now a search that finds nothing is repeated under the table's lock (`tools/corelib/patch/ObjectHeader.cs`) |
| A collection is abandoned | The bitmaps are swapped only after the end of marking. Handles, finalizers and `used` are not touched before |

### What tests and reviews found

Each of these was in a version that had passed hundreds of compilations with the right output. Kept here because the next collector, or the next change of this one, can make the same mistakes.

| Error | Seen as | Found by |
|---|---|---|
| `Monitor.Exit` searched the table of locks while it was growing (objects without headers) | one parallel run in 40 hung or ended with an exception, also without a collection | a benchmark that did not end, and gdb |
| the repair of it freed a handle that another thread was looking at | an exception, once in 134 runs | stress test |
| a card at the end of a large object hid the beginning of the next one from partial collections | an object freed too early | stress test that had been written against planted errors |
| a store under a debugger's breakpoint was not turned into a call | the same, later | review, proven with gdb. Now the stores are counted first |
| a marking thread that the system refused at the first collection, and gave at a later one, ran old rounds | the program hangs | review |
| after a failed allocation, compiled code went on with the old limit and the new address, null | a crash instead of an OutOfMemoryException | review |
| 512 GB of address space, or no start at all | no message under `ulimit -v` | review |

Runs with the right output prove little about errors that need two rare things at once. What found them: checks inside of the collector that see a mistake when it is made and not when it does damage (`TSGC_VERIFY`, `TSGC_CHECK_CARDS`), errors planted on purpose
to see whether the tests can find any, comparing all output of hundreds of runs, a time limit for every run, and two reviews by reading alone.

## 9. How it could fail, and the cheapest way to find out

1. **Garbage is mixed too finely with live objects.** Then collections cost their full price and give back little; the heap grows anyway, and also becomes slower to allocate from. *Evidence for the danger*: Immix without defragmentation (45 % [S]), and that closures and delegates were 20-31 % of all allocated bytes, arrays another 20-45 % (before lane 24B) [M]. *Experiment*: count the gaps after marking. **Done, see section 4.1: the danger is real.** The first version reused 55-73 % of the garbage within a project. What is still open is how the heap develops over several collections: whether the small gaps that remain are
   joined by the death of their neighbours, or pile up. The same 60 lines answer it, printed at each collection.
2. **Marking is too slow for the memory that we want.** The model says 12-25 % at 4 GB/s with Go's rule, 5-7 % with a limit that is known, 7-13 % for partial collections every 64 MB. The whole gain of lane 24F (collections out of the run: 4.08 → 3.17 s) would be given back. *Experiment*: one collection at a fixed point, with 1, 2 and 4 threads. **Done, section 4.2: 5.1-5.6 GB/s.** If the target of section 1 is missed with that,
   change the target, not the code: a limit of 2 · X costs one collection per project and is still 1.5× instead of 3.4× on `-b`.
3. **The heap is not the process.** The live heap at the peak is 282 MB, but it is spread over tables, 2 MB pages, runs of ten threads, large objects in their own space, the marking stack at the worst moment, buffers of the runtime, and pages of the executable. 5 MB here and there are all of the
   distance between 1.2× and 1.3×. *Experiment, half an hour*: a collector that never collects, and `/proc/PID/smaps` at the end. Resident memory minus allocated bytes must be below 30 MB, and each mapping above 2 MB needs an explanation.

Three more that are less likely but worse:

- **A bug that shows once in 10,000 runs**, in what compilers rarely do: dependent handles, weak references that are read during a collection, the guessed stack ranges, a finalizer that revives its object. The test is a stress mode (collect every *n* allocations, poison
  what is freed, compare with a second, simple marker) on the 55,000 compiler tests, from stage 1 on.
- **The comparison turns against us on other machines.** All numbers come from 4 cores. With 16 cores there is more allocation per second and more to mark with, but marking stops scaling when memory bandwidth is used up, and stopping 16 threads takes longer. tsgo marks on idle cores. ts-sharp keeps only
  2.3 of 4 cores busy in `--noEmit` (2.57 s CPU in 1.14 s [M]), so there *is* idle time that a stop throws away. If stages 2 and 3 fail on time but not on CPU, design J is the answer for the batch compiler as well.
- **We win on slack and are still at 1.3×**, and it looks like a failure. It is arithmetic: 282 against 220 MB live. Say so from the beginning.

## 10. Notes on the code so far

`src/TsSharp.Gc` on `wip/gc`. The measurements in 4.1 and 4.2 were made with its first version (296424d: lines of 128 bytes, holes from 512, marks when a reference is found). While this review was written, version 7f167eb took over exact gaps, two-stage
prefetching, sharing on demand, and a limit for the heap size (`TSGC_LIMIT_MB`). Read; no error found. The true heap bounds, the guessed roots, and the order of weak handles and finalizers are as described here.

**One difference that is worth a measurement.** Version 7f167eb has no table of used memory at all. A thread that takes a recycled block walks from live object to live object and reads the size of each. That saves 0.78 % of memory and the second bit operation
while marking, and moves the work to where the memory is needed anyway. The price: every live object in a recycled block is read once more. If all blocks are recycled, that is 3 M objects at 5-15 ns = 15-45 ms of CPU for each collection, spread over
all threads [E], against 6 ms for `used`. For one or two collections per run both are fine. For the server, whose blocks are recycled again and again, `used` may win.

Open points, in the order of what they are likely to be worth:

1. The limit is a setting so far. It needs the word from the program when loading is done (4.3.1), and the ends of the projects of `-b`.
2. Medium objects (1-16 KB): the rest of the block is given up when the next one does not fit, on average a quarter for sizes near 8 KB. Let it become a run for small objects.
3. An object of up to 1 KB that does not fit gives up the rest of the gap. With a limit of 256 bytes in recycled blocks, larger ones would go to the medium block instead.
4. `sweep` gives back every empty block beyond the next budget. In a batch run this only buys page faults.
5. Roots are found by one thread, 1 ms. `IsThreadUsingAllocationContextHeap` always says yes, which is right for one thread; for several it has to hand out each stack once.
6. The program's own objects are searched for references each time. They have only references among each other (section 2), so nothing is ever found.
7. For the language server, the only bitmap of object starts is cleared at the beginning, so a collection cannot be abandoned.

### 10.1 Changes after 272831c

**Handles.** They were one array with a list of free ones, and a collection went through all that had ever been used, about five times. It became smaller only if its end was free. In a program that has once made ten million weak
references, each later collection took 100 to 200 ms, for some hundred handles. Now each handle has a bit in a map that says whether it is in use. New ones get the first free place, so they stay together; a collection reads the map and
looks only at handles in use; and free parts (512 handles) go back to the system, wherever they are. Passes for kinds of handles that do not exist are left out. A handle takes 24 bytes in place of 32. The 20 tests of handles,
weak and dependent references in one process, in the mode of the language server (`TSGC_AGING=1`), one run each:

| | before | now |
|---|---:|---:|
| Time | 34.6 s | 3.0 s |
| Pauses, sum of 1,008 | 32.8 s | 1.3 s |

Test: `handle.few-of-many`.

**Handles and finalizers count as allocation**, and for more than their size: 128 bytes for a handle, 64 for an object with a finalizer. A collection takes about as long for them as for that much of other garbage (55 ns for a weak reference
that dies). Before, a server collected for the first time after five million weak references. `weak.churn`, ten million of them, two runs each:

| | counted by size | counted by work |
|---|---:|---:|
| Peak | 162 / 161 MB | 82 / 82 MB |
| Longest pause | 134 / 173 ms | 62 / 87 ms |
| Peak as a server | 473 / 470 MB (one failed: 423 MB stayed) | 96 / 96 MB |
| Longest pause as a server | 383 ms | 77 / 94 ms |
| Time of all collections | 0.7 to 0.8 s | 0.6 to 0.8 s |

ts-sharp makes few handles, so nothing changes for it.

**The end of a project counts even right after a collection.** TypeScript 6 `-b src` needed 426 MB with the main of 99b1a3a, where the checker makes fewer objects, and 383 MB before. The statistics (`TSGC_STATS=2`) show why: the second collection, due after 128 MB, came
4 MB before the end of the largest project and found 253 MB alive. When the project ended, there were only those 4 MB of new objects. That was less than the 32 MB for which the collector listened, so nothing was collected, and the
process grew by 58 MB until the next collection. What matters at the end of a project is not only what is new, but also what the last collection found alive. So the collector now also listens if 96 MB more are alive than after the last end of a
project. Paired runs in turns, 7 each, medians; the same build twice as a check:

| | before | before, again | now |
|---|---:|---:|---:|
| `-b src`: peak | 425 MB (at most 450) | 425 (451) | **362 MB** (at most 364; 473 in a second series, see below) |
| `-b src`: wall time | 1.92 s | 1.91 | 1.84 s |
| vscode-languageserver-node `-b`: peak | 300 MB (335) | 301 (335) | 299 MB (301) |
| vscode-languageserver-node `-b`: wall time | 1.40 s | 1.42 | 1.44 s |

The other way, a budget of 96 MB in place of 128, gave 356 MB for `-b src`, but cost vscode-languageserver-node three collections more (4 % of its time, one series of 5 rounds; peak 253 MB in place of 300). Test: `memory.end-of-project`.

The limit is 64 MB now, for what is new and what stayed alive since the last end of a project together, since projects have less garbage with the next version of the checker (fd243c4). With that version no collection happens to come right before the end
of the large project any more, and the rule changes nothing for `-b src`: 327 MB with and without it.

**Peaks that were 110 to 150 MB higher now and then**, in about one run of ten: a whole project stayed alive to the end. A copy of the collector that measures how much each root keeps alive showed what held it. While a thread waits, compiled
code has the address of the thread's static fields on the stack, as a reference into an object that points to its very beginning. Without object headers, this is also the end of the object before, and a reference to the end of
an array must keep the array alive (`foundRoot`). So the neighbour stayed, here an array of types that was allocated much later. The object with the static fields was the first in its block, and the other one the last in the block before. Now the last
16 bytes of each block stay free if objects have no headers (0.05 %), so no object ends where a block begins. Peaks of `-b src`, 45 runs each in turns:

| | 324-329 MB | 437-477 MB |
|---|---:|---:|
| before | 41 | 4 |
| now | 45 | 0 |

Two neighbours inside of a block can still be confused; that happened in one of the three cases that were looked at. Test: `interior.beginning`.

**Tried again with the new checker, and not changed: the budgets.** Medians of 7 to 15 rounds in turns (type-fest 3), wall time as the mean change of the pairs against the present budgets (first collection after 288 MB, then after 128); the same build again
differs by up to 3.5 %, and by 4.5 % for `--noEmit`:

| | now | at least 96 | at least 112 | first after 224 |
|---|---:|---:|---:|---:|
| TypeScript 6 `-b src` | 327 MB | 325 MB | 327 MB | 317 MB |
| TypeScript 6 `--noEmit` | 321 | 321 | 321 | 303 |
| TypeScript 6 with output | 431 | 418, +2 % | 423, +2 % | 445 |
| vscode-languageserver-node `-b` | 238 | 227 | 260 | |
| react-hook-form with tests | 365 | 366, **+7 %** | | |
| type-fest | 4,363 | 4,277 | | |

(No time where it did not get longer than the noise.) A collection more only helps if it comes at the right moment, and which moment that is changes with every version of the checker. react-hook-form pays for one and gets nothing.

Small projects end before the first collection. One after 96 MB takes yjs from 172 to 149 MB (tsgo: 137) and costs 6 % of its time, zustand from 143 to 130 MB for 14 %; ky and class-validator stay at 58 and 43 MB, since they never allocate as much. Not
done: it would cost time.

**Tried and dropped: asking for the next gap early.** In type-fest with one thread, 5.2 million gaps are filled (2.7 of 7.3 GB). Finding them took 0.9 s and clearing them 1.1 s of 32 s, measured inside. With a version that finds the next gap when it opens
one, and prefetches its first 4 or 8 lines, clearing took 0.65 s, but the whole did not get faster: 25.5 s with it and 25.4 s without (5 pairs; two series of 2 pairs before had shown 1 to 2 %). The same for TypeScript 6 with one thread and small
budgets (14 pairs: -0.3 %). For medium objects, what is given up is now 39 MB for 1,356 MB of them, since they have been going into gaps (`gapForMedium`): nothing to gain there.

### 10.2 Open

- **Two neighbours inside of a block** can still keep each other alive for as long as a thread waits (10.1). It needs a thread's static fields right behind an object that dies. Not seen in the last 45 builds, but nothing prevents it.
- **The first edit after idling in the language server** has not been measured. 40 MB of empty blocks, the whole pages in gaps and the older marks have gone back then, and the next collection looks at everything.
- **Gaps after idling**, 48 MB in TypeScript 6: only moving objects would help (4.7).
- **When to collect.** One collection more helps or not, depending on where it falls (the table in 10.1). A rule that looks at what the process has already used, and not at what was allocated, has not been tried.
- **Marking** is most of what the collector costs in type-fest: 2.2 of 32 s with one thread that compiles, against about 2 s for finding and clearing gaps.
- Not run with the present version: hunts longer than 200 s, `ulimit -v` with TypeScript's own projects, and TypeScript's own compiler tests on the last commits.

## 11. Sources

Read for this review (code at the state of 2026-12-25):

- .NET runtime v11.0.1: [collector interface](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/gc/gcinterface.h), [NativeAOT runtime](https://github.com/dotnet/runtime/tree/v11.0.1/src/coreclr/nativeaot/Runtime), [barriers and allocation](https://github.com/dotnet/runtime/tree/v11.0.1/src/coreclr/runtime/amd64), [mark queue](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/gc/mark_phase.cpp), [precomputed objects](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs)
- [Satori](https://github.com/VSadov/Satori/tree/main/src/coreclr/gc/satori) (README, region, prefetch queue, barrier; the recycler only in parts)
- Go: [Green Tea](https://github.com/golang/go/blob/master/src/runtime/mgcmark_greenteagc.go) and [its description](https://go.dev/blog/greenteagc), [pacer](https://github.com/golang/go/blob/master/src/runtime/mgcpacer.go), [scavenger](https://github.com/golang/go/blob/master/src/runtime/mgcscavenge.go), [size classes](https://github.com/golang/go/blob/master/src/internal/runtime/gc/sizeclasses.go), [guide](https://go.dev/doc/gc-guide), [starting heap of the Go compiler](https://github.com/golang/go/blob/master/src/cmd/compile/internal/base/startheap.go)
- [Object log and analysis](../tools/gcstudy) of the study lane
- Blackburn, McKinley: [Immix](https://www.steveblackburn.org/pubs/papers/immix-pldi-2008.pdf), PLDI 2008. Without defragmentation: section 5.4. [Block and line constants in MMTk](https://github.com/mmtk/mmtk-core/tree/master/src/policy/immix)
- Shahriyar, Blackburn, McKinley: [Fast Conservative Garbage Collection](https://www.steveblackburn.org/pubs/papers/consrc-oopsla-2014.pdf), OOPSLA 2014
- Zhao, Blackburn, McKinley: [LXR](https://arxiv.org/abs/2210.17175), PLDI 2022
- Garner, Blackburn, Frampton: [Effective Prefetch for Mark-Sweep Garbage Collection](https://www.steveblackburn.org/pubs/papers/pf-ismm-2007.pdf), ISMM 2007
- Kirisame, Shenoy, Panchekha: [Optimal Heap Limits for Reducing Browser Memory Use](https://arxiv.org/abs/2204.10455), OOPSLA 2022
- OCaml 5: [major_gc.c](https://github.com/ocaml/ocaml/blob/trunk/runtime/major_gc.c). JavaScriptCore: [Riptide](https://webkit.org/blog/7122/introducing-riptide-webkits-retreating-wavefront-concurrent-garbage-collector/), which also describes Boehm's page-based scheme
- Powers et al.: [Mesh](https://arxiv.org/abs/1902.04738), PLDI 2019
- HotSpot: [JEP 450](https://openjdk.org/jeps/450) and [JEP 519](https://openjdk.org/jeps/519), compact object headers
- [Options of DMD](https://dlang.org/dmd-linux.html), [front-end options of Clang](https://github.com/llvm/llvm-project/blob/main/clang/include/clang/Frontend/FrontendOptions.h)

Not read, so nothing here relies on them: G1, Shenandoah and ZGC in the source, V8's Oilpan, BEAM, snmalloc, mimalloc.

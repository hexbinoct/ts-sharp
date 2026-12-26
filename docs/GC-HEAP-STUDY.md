# What the heap of ts-sharp looks like

Measurements for the design of a garbage collector made for this program ([GC.md](GC.md) is the design). A collector that never frees recorded every object of a run:
type, size, thread, part of the compiler, birth, death. The tools are in [tools/gcstudy](../tools/gcstudy). NativeAOT, Linux x64, 4 cores, December 2026.

## In short

1. **60 % of what is allocated stays; the other 40 % dies at once.** What survives its first 2-4 MB of further allocation stays until its project, or its edit, ends.
   There is hardly anything in between, so no nursery size is "right": 2 MB finds the same garbage as 64 MB.
2. **The dead lie between the living, object by object.** After a whole run, blocks of 32 KB are 8-13 % of the garbage. Lines of 128 bytes lose 28-30 % of it, lines of 256 bytes 40 %. That speaks
   against Immix as it is in the literature.
3. **Blocks of one object size waste the least**, against our expectation: over a whole run the heap peaks at 388 MB instead of 428 MB (lines of 128 bytes), with the same collections. Without any waste it would be 363 MB.
   Exact gaps instead of lines reach 410-416 MB, and keep the allocation that the runtime has.
4. **Marking is cheap**: the whole heap of TypeScript 6 (293 MB, 4 M objects) in 34 ms with 4 threads, 120 ms with one. The graph is shallow and wide.
5. **Collect by amount, not by a factor of the live heap.** The heap grows until the end of a run, so the last collections decide the peak. Collecting every 96 MB instead of after 0.5 x live lowers the peak in all four cases, by 18-58 MB, for -24 to +17 % of the work.
6. **Collecting only new objects works while checking, not everywhere.** After 340 MB of checking, 6 % of dead memory is left behind. In the language server and across the projects of `-b` it grows without limit, so full marks must come at the end of a project and by growth.
7. **8-11 % of the live heap are headers**, which stay zero in 86-99 % of the objects.

## How it was measured

All allocations go through a library loaded with `DOTNET_GCPath`. It hands out runs of 8 KB, never uses an address twice, and stops the program every few MB (of all threads together) for a full trace. What
the trace does not reach is overwritten. So the traces were right as far as we can tell: all runs ended as usual, and the 313 files of an emit of TypeScript 6 are identical to those of a normal run.

- An object that dies between two traces counts as dead at the second one: times are exact to the interval in the table below. "Dead at the first trace" means within half an interval of allocation on average.
- The part of the compiler is found by looking for its functions on the stack, once per 8 KB of allocation. "Other" is mostly reading files. "Server" is the code of the language server around the compiler.
- Each case was recorded once or twice; two recordings of the same case differ by less than 2 % in every total. Parallel runs differ in the order of allocation.
- type-fest: one region of 1 MB out of 16 was recorded, the totals are exact. The language server: `scripts/bench_lsp.py`, all of TypeScript 6 with `src/compiler/program.ts` open, 30 edits before each kind of question (150 in all).
- Times (section 6 and the cards in section 3) were taken alone on the machine, everything else is counted in bytes and does not depend on it.

| Case | trace every | allocated | objects | live at the peak | objects | mean size, live |
|---|---:|---:|---:|---:|---:|---:|
| ky `--noEmit` | 1 MB | 48 MB | 0.63 M | 33 MB | 0.45 M | 76 |
| TypeScript 6 `src/compiler --noEmit` | 4 MB | 524 MB | 7.9 M | 296 MB | 4.1 M | 76 |
| the same, `--singleThreaded` | 4 MB | 437 MB | 7.0 M | 237 MB | 3.5 M | 71 |
| TypeScript 6 `src/compiler`, emit | 8 MB | 857 MB | 10.9 M | 358 MB | 4.5 M | 83 |
| TypeScript 6 `-b src` | 8 MB | 1,359 MB | 17.8 M | 308 MB | 4.1 M | 79 |
| react-hook-form-tests `--noEmit` | 8 MB | 755 MB | 13.0 M | 348 MB | 4.9 M | 75 |
| type-fest `--noEmit` | 512 MB | 18,382 MB | 226 M | 5,581 MB | 57.7 M | 95 |
| language server | 8 MB | 2,052 MB | 28.9 M | 312 MB (150-170 during the edits) | 4.1 M | 80 |

## 1. Sizes

Share of the live objects and bytes at the peak that are larger than

| | 128 B | 256 B | 1 KB | 8 KB | 32 KB | 85 KB |
|---|---:|---:|---:|---:|---:|---:|
| ky | 1.7 % / 33 % | 0.6 % / 30 % | 0.2 % / 28 % | 0.03 % / 23 % | 0.01 % / 20 % | 17 % |
| TypeScript 6 `--noEmit` | 2.4 % / 35 % | 0.5 % / 31 % | 0.3 % / 30 % | 0.04 % / 23 % | < 0.01 % / 19 % | 16 % |
| TypeScript 6 emit | 2.4 % / 39 % | 0.5 % / 35 % | 0.3 % / 34 % | 0.04 % / 28 % | < 0.01 % / 24 % | 22 % |
| react-hook-form-tests | 4.9 % / 37 % | 0.8 % / 29 % | 0.3 % / 26 % | 0.04 % / 20 % | < 0.01 % / 15 % | 12 % |
| type-fest | 5.5 % / 44 % | 0.9 % / 37 % | 0.6 % / 35 % | 0.1 % / 20 % | 0.01 % / 8 % | 3 % |
| language server | 1.6 % / 30 % | 0.3 % / 27 % | 0.1 % / 26 % | 0.03 % / 24 % | 0.01 % / 21 % | 17 % |

TypeScript 6 `--noEmit` in detail:

| Size up to | allocated: objects | bytes | live at the peak: objects | bytes |
|---:|---:|---:|---:|---:|
| 24 | 9 % | 3 % | 12 % | 4 % |
| 32 | 33 % | 15 % | 19 % | 8 % |
| 48 | 31 % | 19 % | 31 % | 18 % |
| 64 | 14 % | 12 % | 21 % | 17 % |
| 96 | 7 % | 8 % | 10 % | 11 % |
| 128 | 3 % | 5 % | 5 % | 7 % |
| 256 | 2.2 % | 6 % | 1.9 % | 4 % |
| 2 KB | 0.5 % | 4 % | 0.3 % | 2 % |
| 4 KB | 0.2 % | 7 % | 0.2 % | 5 % |
| 32 KB | 0.05 % | 5 % | 0.05 % | 5 % |
| more | < 0.01 % | 14 % | < 0.01 % | 19 % |

- Two kinds of objects: 97.6 % are up to 128 bytes, and hold two thirds of the bytes. A few hundred arrays above 32 KB hold a fifth.
- The peak at 4 KB are the pages of `LinkStore` (2,072 and 4,120 bytes).
- **Rounding to Go's size classes** adds 5-6 % (7 % in type-fest) to the live bytes; classes in steps of 8 bytes up to 256 add nothing below that. Aligning to 16 bytes adds 4.4 %.
- **Headers**: 10.6 % of the live heap are the 8 bytes in front of each object, another 10.6 % the type pointers. Unused bytes at the end of strings and arrays: 0.1 %. Every header has 4 bytes that nobody uses. Padding between fields cannot be seen from outside.

Which types (`--noEmit`, share of allocated / of live bytes; dead at the first trace, 4 MB):

| Type | allocated | live | dead at once | | Type | allocated | live | dead at once |
|---|---:|---:|---:|---|---|---:|---:|---:|
| `Type[]` | **10.4 %** | 2.0 % | **89 %** | | `ValueSymbolLinks` | 2.0 % | 3.6 % | 0 % |
| `string` | 9.5 % | 10.6 % | 35 % | | `Symbol`, `symbolData` | 3.6 % | 6.2 % | 1 % |
| `Identifier` | 5.2 % | 8.9 % | 3 % | | `FlowNode` | 1.8 % | 1.9 % | 38 % |
| `byte[]` (files) | 5.2 % | 3.7 % | 49 % | | `Signature[]` | 1.6 % | 0.5 % | 83 % |
| `Node[]` | 3.0 % | 3.6 % | 27 % | | `SymbolWithData` | 1.0 % | 0 % | 100 % |
| `Symbol[]` | 2.8 % | 2.6 % | 46 % | | `TypeResolution` | 0.9 % | 0 % | 100 % |
| slots of `SymbolTable` | 2.7 % | 4.1 % | 12 % | | `List<Type>` | 0.9 % | 0 % | 99 % |

In type-fest, `Type[]` is 27 % of all bytes (87 % dead at once), arrays of `TupleElementInfo` 11 % (92 %), `char[]` 6 % (98 %). No collector can compete with not allocating those.

## 2. Lifetimes

Share of the bytes that are still in use after so many further MB (the start of each row is the interval of its traces):

| | first trace | 8 MB | 32 MB | 72 MB | 150 MB | 340 MB |
|---|---:|---:|---:|---:|---:|---:|
| TypeScript 6 `--noEmit` | 62 % | 61 % | 62 % | 62 % | 63 % | 80 % |
| - parse / bind / check | 93 / 70 / 50 % | 93 / 70 / 49 % | 92 / 69 / 48 % | 92 / 69 / 46 % | 93 / 69 / 42 % | |
| react-hook-form-tests | 53 % | 52 % | 51 % | 50 % | 49 % | 50 % |
| TypeScript 6, emit | 58 % | 53 % | 47 % | 43 % | 45 % | 58 % |
| - the emit phase alone | 52 % | 43 % | 30 % | 19 % | 11 % | |
| TypeScript 6 `-b src` | 58 % | 53 % | 49 % | 44 % | 35 % | 22 % |
| language server | 61 % | 40 % | 16 % | 16 % | 14 % | 9 % |
| type-fest (after 512 MB, 2 GB, 6.6 GB) | 33 % | | | | 33 % | 34 % |

(Rows can rise: the later columns only contain what was allocated early, which is the syntax tree.)

- **The generational hypothesis holds, in an extreme form.** The young die: 38-67 % of the bytes. Of what has survived 4 MB, 0.02-0.3 % dies per further 4 MB while checking. With traces every 2 MB the first number is 41 % (single-threaded) instead of 42 % at 4 MB: the dead die within less than 2 MB.
- Exceptions are events, not ages: the emit of a file (printed text and transformed trees), the end of a project of `-b` (then 40-240 MB die), and the next edit in the server.
- In the server, an edit allocates 16-20 MB, of which a third dies at once, and nearly all of the rest with the next edit. After 24 MB, 16 % are left.
- **Threads** do not differ: 55-68 % for the four checkers of `--noEmit`; threads that only parse have 87-95 %.
- **Types decide well**: 1,056 types with at most 5 % early deaths are 38 % of the allocation, 61 % of the live heap, and 1 % of the early garbage. 508 types with more than 80 % are 27 % of the allocation, 66 % of the early garbage, and 3 % of the live heap. In between are strings, and arrays of nodes and symbols.

### Where the garbage is

One collection near the end of `--noEmit` (512 MB allocated, objects up to 8 KB: 227 MB live, 192 MB dead), memory not reused before:

| Heap | in empty blocks | in free lines, gaps or slots | lost | number of gaps | mean gap | blocks in use / live |
|---|---:|---:|---:|---:|---:|---:|
| 32 KB, lines of 64 B | 8 % | 73 % | **19 %** | 352,000 | 0.4 KB | 1.78 |
| 32 KB, lines of 128 B | 8 % | 62 % | **30 %** | 183,000 | 0.7 KB | 1.78 |
| 32 KB, lines of 256 B | 8 % | 51 % | **41 %** | 90,000 | 1.1 KB | 1.78 |
| 32 KB, lines of 512 B | 8 % | 40 % | **53 %** | 44,000 | 1.8 KB | 1.78 |
| 64 KB, lines of 128 B | 5 % | 66 % | 30 % | 182,000 | 0.7 KB | 1.81 |
| 256 KB, lines of 128 B | 0.4 % | 70 % | 29 % | 180,000 | 0.8 KB | 1.85 |
| 32 KB, every gap (16 B steps) | 8 % | 89 % | 3 % | 807,000 | 0.2 KB | 1.78 |
| 32 KB / 128 B, objects without references apart | 14 % | 56 % | 30 % | 180,000 | 0.6 KB | 1.73 |
| 32 KB / 128 B, by part of the compiler | 8 % | 62 % | 30 % | 183,000 | 0.7 KB | 1.78 |
| 32 KB / 128 B, types that die early apart (known in advance) | 11 % | 72 % | 17 % | 131,000 | 1.1 KB | 1.75 |
| Go's size classes | 28 % | 66 % | 6 % (rounding) | | | 1.70 |
| classes in steps of 8 B, spans of 8 KB | 25 % | 72 % | 2 % | | | **1.67** |

The same holds after 135, 259 and 383 MB, with less garbage. In type-fest more is in empty blocks (37 % after 18 GB; 62 % with Go's classes), because garbage comes in larger objects.

**So objects of the same size share their fate more than neighbours in time do.** Separation by phase does nothing: a chunk of memory belongs to one phase anyway. Separation by type would help, but only as much as smaller lines do.

### Whole runs

`simulate` replays all allocations with reuse of memory: threads take gaps or slots first, then empty blocks. Objects over 8 KB (32 KB for Go's classes) have pages of their own. Peak of the heap in MB:

Collections after 0.25 / 0.5 times the live heap, but at least 32 MB:

| | `--noEmit` | react-hook-form-tests | emit | `-b src` | server |
|---|---:|---:|---:|---:|---:|
| no waste at all (moving objects) | 333 / 363 | 397 / 443 | 401 / 479 | 382 / 426 | 381 / 400 |
| gaps from 64 B | 377 / 410 | 453 / 505 | 465 / 543 | 446 / 482 | 408 / 425 |
| gaps from 128 B | 384 / 416 | 467 / 516 | 471 / 550 | 454 / 489 | 412 / 427 |
| lines of 128 B | 397 / 428 | 489 / 534 | 489 / 566 | 466 / 503 | 420 / 435 |
| lines of 256 B | 412 / 439 | 519 / 561 | 504 / 582 | 483 / 517 | 426 / 443 |
| Go's size classes | 354 / 389 | 426 / 475 | 438 / 519 | 411 / 456 | 407 / 427 |
| **classes in steps of 8 B** | 357 / 388 | 420 / 468 | 436 / 516 | 412 / 455 | 400 / 420 |
| collections | 11 / 7 | 14 / 9 | 14 / 9 | 30 / 20 | 46 / 25 |
| MB marked in all | 1,840 / 974 | 2,424 / 1,333 | 2,963 / 1,700 | 4,329 / 2,609 | 7,433 / 3,836 |

Variants, `--noEmit`, 0.5 x live: blocks of 32 KB and 64 KB are equal (428), 256 KB costs 4 MB, 1 MB 12 MB. Gaps only from 256 B 425 MB, from 512 B 437 (with 16 B steps); from 32 B 404, but with four times as many gaps as from 128 B. Spans of 8 or 16 KB for the size
classes 390, 32 KB 400, 64 KB 418. Own pages from 1 KB 443, from 2 KB 439, from 4 KB to 32 KB 429-430. Objects without references apart: nothing (427), and 2-17 MB worse with size classes.

### How the gaps develop

The same replay, collection by collection, with exact gaps in blocks of 32 KB. "Free" is all memory of the heap that holds no live object, "lost" the part in gaps that are too small.

`--noEmit`, every 64 MB:

| Collection | live MB | free MB | lost, gaps from 64 B | from 128 B | from 256 B | usable part of the free: 64 / 128 / 256 B |
|---:|---:|---:|---:|---:|---:|---:|
| 2 | 123 | 6 | 1.1 MB | 2.3 | 2.5 | 82 / 64 / 58 % |
| 3 (after binding) | 165 | 23 | 7.5 | 11.1 | 14.4 | 67 / 52 / 38 % |
| 4 | 197 | 46-49 | 9.3 | 14.9 | 21.9 | 80 / 69 / 55 % |
| 5 | 227 | 57-63 | 11.8 | 20.2 | 30.7 | 79 / 66 / 51 % |
| 6 | 254 | 65-75 | 14.3 | 25.3 | 39.8 | 78 / 64 / 47 % |
| 7 | 282 | 68-84 | 17.1 (6.1 % of the live) | 31.3 (11.1 %) | 50.0 (17.7 %) | 75 / 58 / 40 % |

- **The usable part falls once, not with each collection.** A single first collection finds 83 % of the garbage usable from 128 B (the design's own measurement). With repeated ones it is 58-69 %, because the small rests of earlier rounds stay. After that, what is lost follows the live heap: about 6 % of it from 64 B, 11-12 % from 128 B.
  In react-hook-form-tests it is 7 and 13 % after nine collections.
- **With 256 B it does get worse**: 11, 14, 16, 18 % of the live heap in the last four collections.
- In the server, where the heap does not grow, nothing changes over 45 collections: 4.4-4.9 % of the live heap lost from 64 B, 6.2-6.8 % from 128 B, and half of the free memory is in empty blocks.
- When a project of `-b` ends, 80 % of the free memory is in empty blocks, and the loss is 1-2 %.
- The price of 64 B: twice as many refills as with 128 B (883,000 against 433,000 in this run).

## 3. References

TypeScript 6 `--noEmit`, after 490 MB: 4.05 M objects, 293 MB.

| | |
|---|---|
| Fields that hold references | 15.2 M, 3.75 per object, 39.5 % of the bytes |
| null / into the heap / into frozen objects of the program | 33.7 % / 65.8 % / 0.5 % |
| Objects without references | 5.4 % of the objects, 22 % of the bytes (strings, `byte[]`, `int[]`) |
| Fields per object: 0, 1, 2, 3, 4-6, 7 and more | 5 %, 31 %, 14 %, 23 %, 20 %, 7 % |
| Referenced once / twice / 3-9 / 10-254 / more | 72 % / 9 % / 17 % / 2.1 % / 0.03 % |
| Target in the same line of 64 B / 128 / 256 / page of 4 KB | 5 % / 12 % / 20 % / 39 % (each includes the ones before) |
| the same block of 32 KB / 256 KB / page of 2 MB | 44 % / 50 % / 54 % |
| Depth, breadth first | **51 levels**, half of the objects within 9. 15 levels have fewer than 64 objects, 350 together |

Long chains do not exist (sibling nodes are arrays, not lists), so nothing in the graph limits a parallel mark to fewer than 16 threads. 72 % of the objects are found by one reference only: marks at the place of discovery are rarely in vain.

**Stores.** Counted by replacing the write barriers:

| | into the heap | null | to other places | copied (arrays) | seconds without traces |
|---|---:|---:|---:|---:|---:|
| TypeScript 6 `--noEmit` | 39.6 M | 7.0 M | 2.5 M | 7.9 M in 1.2 M calls | about 1.3 |
| `-b src` | 81.1 M | 13.8 M | 5.7 M | 18.0 M in 2.2 M | about 3 |
| language server, 150 edits | 128 M | 18 M | 9.9 M | 21.5 M in 3.0 M | |

That is about 30 M stores per second of a parallel run, 14-16 M per second of one thread. Between two traces 32 MB apart, stores hit 1-2.6 % of the old heap (cards of 2 KB: 1,200-4,100 of them), except while files are bound, when each node gets its symbol: 41 % and 24 %.

What cards cost: the same program with a collector that never collects, 2 MB pages; every store marks a card, or none does.

| | median, no cards | cards | |
|---|---:|---:|---|
| `--noEmit --singleThreaded`, 14 pairs | 2.233 s | 2.299 s | +3.0 % of the medians, +1.3 % of the fastest runs |
| `--noEmit`, 14 pairs, CPU | 2.96 s | 2.84 s | -2 % ± 3: not measurable |
| react-hook-form-tests, 10 pairs, CPU | 2.99 s | 2.94 s | +5 % ± 3 paired, -1 % of the medians: not measurable |

The machine was too restless for more; something of 1-3 % is likely, in line with what the runtime lane found for removing the barriers.

### Only new objects

A collector can keep its marks, and look only at new objects and at old ones on a card with a store ("sticky mark bits"). What dies among the old ones stays until everything is marked. The recorder carried this out beside its full traces, with the cards of the counting barriers
and the memory of dead objects intact, so what dead objects keep alive is included. A partial collection every 32 MB, everything marked until 170 MB, when files are bound:

| | after | live MB | dead but kept | of the live heap | dies per collection, of the old heap | marked by a partial collection |
|---|---:|---:|---:|---:|---:|---:|
| `--noEmit` | 512 MB | 298 | 18.5 MB | 6 % | 0.6-1.1 % | 14-21 MB (54 the first time) |
| react-hook-form-tests | 738 MB | 343 | 34 MB | 10 % | 0.3-1.5 % | 8-20 MB |
| emit, at the end of checking | 512 MB | 300 | 18 MB | 6 % | 0.5-1 % | 17-21 MB |
| emit, at its end | 833 MB | 353 | **107 MB** | 30 % | **up to 4 %**, 10 MB on average | 8-20 MB |
| `-b`, `compiler` nearly done | 550 MB | 306 | 25 MB | 8 % | 1 %, then 2 % | 14-21 MB |
| `-b`, next project | 582 MB | 57 | **290 MB** | 508 % | | |
| `-b`, at the end | 1,350 MB | 204 | **556 MB** | 272 % | | 12-48 MB |
| language server, 150 edits | 1,728 MB | 160 | **619 MB** | 387 % | **7-24 MB each time, 13 on average** | 5-21 MB |

- **About 1 % per collection is right for checking.** It is wrong for emitting, for the change of projects, and for the server, where each edit leaves one dead checker behind: it survived the collection before.
- With a full mark whenever the heap is 1.5 times what the last one left, `-b` stays below 338 MB (live peak 312), but carries up to 170 MB of dead projects for a while. A full mark at the end of each project is needed as well.
- "Most of what a partial collection looked at was alive" is no sign that a full one is due: in the server and while emitting, new objects go on dying as before.

Replayed with size classes, peak MB / MB marked:

| | `--noEmit` | react-hook-form-tests | emit | `-b src` | server |
|---|---:|---:|---:|---:|---:|
| all, after 0.5 x live | 388 / 974 | 468 / 1,333 | 516 / 1,700 | 455 / 2,609 | 420 / 3,836 |
| all, after 0.25 x live | 357 / 1,840 | 420 / 2,424 | 436 / 2,963 | 412 / 4,329 | 400 / 7,433 |
| new every 32 MB, all after 0.5 x | 356 / 953 | 397 / 1,214 | 463 / 1,467 | 463 / 2,237 | 364 / 2,438 |
| new every 32 MB, all after 1 x | 356 / 635 | 395 / 978 | 492 / 801 | 520 / 1,354 | 370 / 1,511 |

(This replay does not count the old objects on cards, nor what dead objects keep alive. In type-fest, partial collections every 512 MB would mark a third of what full ones do at 0.25 x live, for the same peak.)

## 4. Headers

| | objects that ever got a hash code | in the table of locks |
|---|---:|---:|
| `--noEmit` | 270,000 (3.4 %) | 0 |
| emit | **1,538,000 (14 %)** | 0 |
| `-b src` | 598,000 (3.4 %) | 32 |
| react-hook-form-tests | 232,000 (1.8 %) | 1 |
| type-fest | 0.7 % | 0 |
| language server | 382,000 (1.3 %) | 17 |

They are the keys of dictionaries: a third of all `Symbol`s, 18 % of the `FlowNode`s, statements, `ArrowFunction` (100 %), `EnumMember` (100 %), `AsExpression`. No type needs them always except rare ones, and hardly any large type never, so "some types without a header" would need code to follow.
Locks are taken on a few objects per file or project. A simple lock is not visible afterwards (the header is 0 again), so the last column only counts those with waiting threads or both; in the source, locks are on `Lock` objects, plain `object`s, and a few long-lived ones.

So 31 MB (10.6 %) of `--noEmit` are headers, of which 96 % stay zero. If hash codes came from the address (which excludes moving objects) or a table on the side (270,000 entries of 12 bytes and more: 3-5 MB), all could go. This needs changes in the compiler ILC and the runtime.

## 5. Handles, finalizers, roots

| At the end | weak | strong | dependent | pinned, others | objects with a finalizer |
|---|---:|---:|---:|---:|---:|
| `--noEmit` | 13 | 36 | 13 | 0 | 185 |
| `-b src` | 13 | 77 | 72 | 0 | 607 |
| type-fest | 14 | 11 | 16 | 0 | 78 |
| language server | 15 | 65 | 69 | 0 | 301 |

Nothing here needs to be fast. Roots from stacks, registers and thread statics: 60-3,500 per trace, typically 500, of which 1-78 point into the middle of an object. The 20,610 frozen objects (1.5 MB, mostly string literals) are never written, and references to them are 0.5 % of all.

## 6. The least a mark can cost

The heap above, copied to its original addresses in a program of its own. A mark must touch 4.37 M cache lines, 266 of 293 MB. Median of 5, in ms:

| | 1 thread | shared, 1 thread | 2 threads | 4 threads | 4 threads, pages of 4 KB |
|---|---:|---:|---:|---:|---:|
| Bitmap beside the heap | 165 | 177 | 117 | 46 | 73 |
| the same, prefetching 4 / 8 / 16 / 32 objects ahead | 126 / 123 / **120** / 121 | 138 | 70 | **34** | 44 |
| and marking lines of 128 B in use | 158 | 173 | 89 | 44 | 56 |
| Bit in the header, 16 ahead | 166 | 182 | 90 | 45 | 65 |

- 30 ns per object with one thread, 8.5 ns with four: 8.4 GB/s.
- **Prefetching gives 27 %**; the distance hardly matters between 8 and 32. **Marks beside the heap are 25-30 % faster than in the header**: an object that was seen before is not touched at all.
- **2 MB pages give 22 % on 4 threads**, 6 % on one. Knowing the lines in use costs 30 %, since then the size of each object is needed at once.
- Sharing (atomic marks) costs 15 % on one thread; from there it scales by 4.0.

At that speed, all collections of a whole run cost, on 4 threads: `--noEmit` 110 ms at 0.5 x live and 215 ms at 0.25 x; `-b` 300 and 500 ms. That is the price of memory in this program.

## 7. When to collect

Size classes, `at least` 32 MB if not said. MB at the peak / MB marked:

| | `--noEmit` | react-hook-form-tests | emit | `-b src` |
|---|---:|---:|---:|---:|
| 1 x live | 407 / 670 | 476 / 845 | 629 / 1,048 | 631 / 1,369 |
| 0.5 x live (Go collects at 1 x) | 388 / 974 | 468 / 1,333 | 516 / 1,700 | 455 / 2,609 |
| 0.25 x live | 357 / 1,840 | 420 / 2,424 | 436 / 2,963 | 412 / 4,329 |
| every 32 MB | 349 / 2,846 | 396 / 3,766 | 414 / 5,606 | 366 / 5,415 |
| **every 64 MB** | 367 / 1,309 | 415 / 2,003 | 427 / 2,953 | 406 / 3,028 |
| **every 96 MB** | **370 / 1,006** | **418 / 1,492** | **458 / 1,989** | **431 / 1,972** |
| every 128 MB | 403 / 855 | 438 / 1,048 | 479 / 1,517 | 476 / 1,649 |
| 4 x the square root of live | 364 / 1,606 | 413 / 2,628 | 436 / 3,225 | 414 / 3,950 |

A fixed amount wins because a compiler's heap does not oscillate around a size, it grows until the program ends. A factor of the live heap collects too often while it is small, and too seldom when it is largest. For heaps of several GB (type-fest), it must become a share again: `max(96 MB, live / 4)`.
A single run has luck in it (whether the last collection falls right before the peak), about ±15 MB.

## 8. Recommendations

| Question | Recommendation | Number behind it |
|---|---|---|
| Lines or not | **No lines.** Exact gaps, or slots of one size | lines of 128 B lose 30 % of the garbage of a first collection, exact gaps from 128 B 17 %; whole runs peak 12 MB lower, 18 with gaps from 64 B |
| Size classes | Worth a trial after the first version: 22-48 MB less than gaps, 40-66 less than lines (server: 5-7 and 15). Price: allocation can no longer add to one pointer per thread, so `RhpNewFast` must choose a list by size, and spans must be small | 388 against 410-428 MB, 1.05-1.2 x live in place of 1.2-1.3 |
| Block size | 32 KB (64 KB is equal). With size classes 8-16 KB | 428 / 428 / 432 / 440 MB for 32 / 64 / 256 / 1,024 KB; 390 / 390 / 400 / 418 for spans of 8 / 16 / 32 / 64 KB |
| Smallest gap | 64 B if finding gaps is cheap, 128 B otherwise; not 256 or more | 410 / 416 / 425 / 437 MB from 64 / 128 / 256 / 512 B. Lost after 7 collections: 6 / 11 / 18 % of the live heap |
| Large objects | Own pages from 8 KB | 430 MB from 4 to 32 KB; 443 from 1 KB |
| Apart by type or phase | No | phase 0 %, without references 0 %. By type, known in advance: -21 MB, as much as exact gaps give without knowing anything |
| Moving objects | No | at most 25 MB below size classes, 47-53 below gaps |
| Generations | Not in the first version. Then sticky marks, first of all for the server and type-fest, with full marks at the end of a project and when the heap is 1.25-1.5 x what the last one left | `--noEmit`: 356 MB / 635 MB marked against 370 / 1,006 for "every 96 MB", which is about 45 ms of 1.1 s, and barriers cost 1-3 % of the time. A draw. Server: 370 / 1,511 against 420 / 3,836 |
| When | `max(96 MB, live / 4)` since the last collection, and when a project ends | section 7 |
| Marks | A bitmap beside the heap, marked when a reference is found, prefetch 8-16 ahead | 120 against 166 ms |
| 2 MB pages | Yes, for heap and bitmap | 34 against 44 ms |
| Headers | The largest single gain that is left: 10.6 % of the live heap | 96-99 % never used (86 % when emitting) |
| Outside of the collector | `Type[]` in the checker | 10 % of all bytes, 27 % in type-fest, 89 % dead at once |

### What surprised us, and what speaks against the starting idea

- *Immix is the wrong shape for this program.* Its bet is that neighbours in time die together. Here 40 % dies at once and 60 % never, mixed object by object (mean size 70 bytes, line 128).
- *Size classes, "Go's old way", waste less than the modern design.* Rounding costs 5 %, scattered gaps cost more. Go's own classes are as good as finer ones over a whole run.
- *"No generations" is not obvious*: old objects hardly die, and are hardly written to. But marking is so cheap that little is left to gain in a single compilation.
- *GOGC-like growth is a bad fit* for a program whose heap grows until it exits.
- *Separating the phases*, which looked natural for a compiler, does nothing.

### Not measured

macOS and Windows, more than 4 cores, the wasted bytes between fields, short locks, objects that die within the first 2 MB in finer steps. The simulation knows nothing about time: neither what slower allocation from gaps costs, nor the page faults that reuse saves.

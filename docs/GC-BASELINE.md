# What a new garbage collector has to beat

A collector of our own (docs/GC.md) is only worth it if it is better than what settings of .NET's collector can reach. This file has the
measurements for that: peak memory *against* time, because each can be had for the other. The collector was measured with the same tool, in the
same series.

## In short

- **With settings alone, about half of the memory can be had, for a quarter to a third more time.** The settings that come nearest to tsgo's memory need 0.54 of today's, for 1.29 times the wall time (three cases together, section 2).
  tsgo needs 0.45, for 1.03. No setting gives memory back for free: at 10 % more time, a quarter of it can be saved.
- **Best setting that can be shipped:** `Gen0MaxBudget` 16 MB, no background collections, no `BatchHeap` (`b16-nc`): 425 MB on TypeScript 6 `--noEmit`, about 610 MB on `-b src`, 460 MB on react-hook-form-tests,
  each about 25-45 % slower than today. For a user that is a bad trade, so the settings of today stay right as long as time counts more.
- **What to beat, therefore:** less than 0.58 of the memory at less than 1.3 times the time. Our collector does (section 4): linked into the program, without write barriers and object headers, it needs
  386 MB for 9 % more time than today on `--noEmit`, and 411 MB for no more time on `-b src`. Except on type-fest, where an earlier version needed 14 % more than .NET's tuned collector. These are measurements of a version with a rare error in its locks (section 4); the final table is still to come.
- **What the data costs:** with main 7f7f1b8, 295 MB were alive at the end of `--noEmit`, and tsgo needs 308 MB for everything, so no collector could have reached it. Since 4c577e9 it is 249 MB (section 7), and it is possible in principle.
  On `-b src` the collector was all that mattered from the start.


**State of main:** sections 2 to 6 were measured with main 7f7f1b8. Then came 4c577e9 with 11-16 % less live data. What that brought is in section 7. "Today" means the program with .NET's collector as it is shipped.

## 1. How it was measured

- `scripts/bench_gc.py`. The variants take turns, in random order, and every second round in the reverse order of the one before. Each run starts from a copy of the
  project without anything that an earlier run has written. One round does not count. Alone on the machine: 4 virtual cores (Intel Xeon, 2.8 GHz), 16 GB, Linux 6.18, .NET 11.0.1, NativeAOT.
- **Numbers:** medians, and *paired* differences, that is the average of the differences to today's tssharp in the same round, ± standard error. The machine changes its speed: a
  single run is 10-15 % off, so 4 rounds give ± 5-8 % and 20 rounds ± 3 %. Compare times only within a table. Peak memory of tssharp is exact to 1 %.
- **Runs that other processes disturbed do not count** (more than 0.3 cores). In most series there were none; in the worst one 18 of 50.
- **Failed runs do not count, and are reported:** a run that is killed at the time limit, or that ends with another exit code, prints something else or writes other files than today's program. (Checked in the series from 0d04b5a on. Before that only the exit code
  was, which was the same in all 2,250 runs; it cannot tell a crash from type errors.)
- **Sampling the memory costs nothing that can be seen.** The average RSS is read from `/proc/PID/statm` every 5 ms. That takes no lock of the program and stops none of its threads, and needs 1 % of one of the 4 cores.
  With and without it, 20 rounds each: TypeScript 6 `--noEmit` wall -2.6 % ± 4.0, CPU -1.3 % ± 2.9, peak +0.1 % ± 0.2. The program with the switches of this branch
  is as fast as the one from `main` (-3.6 % ± 3.5) and needs the same memory (0.0 % ± 0.1).
- **tsgo's peak on `-b src` is not a stable number:** 61 runs with the settings it is shipped with gave a median of 420 MB, quartiles 378-491, range 340-565. A fresh copy, no sampling, or `GOGC` not set at all make no difference.
  docs/BENCHMARKS.md has 408 MB from 5 runs, which fits. A median of 5 or 7 runs can be anywhere between 380 and 490.
- What tssharp's switches do is in `src/TsSharp.Compiler/Core/GcExperiment.cs`, which is not in `main` but only on the branch `wip/gc-bench`: build that one for the variants with `TSSHARP_GC_...`.

## 2. Settings of .NET's collector

"Off" means without `BatchHeap`, which forbids collections before 2 GB were allocated. For each case: peak RSS in MB, wall time against today in %, collections and the sum of their pauses. The last three columns are
the geometric means over the three cases, today = 1. Sorted by memory. The second column has the rounds for each case.

| Variant | What it is | n | `--noEmit` MB | wall | GCs | react-hook-form-tests MB | wall | GCs | `-b` MB | wall | GCs | **wall** | CPU | **memory** |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `b16-g16-loh32m-nc` | the same, large objects from 32 MB, not concurrent | 4/3/3 | 392 | +26 ± 8 | 8, 400 ms | 461 | +38 ± 7 | 12, 540 ms | 467 | +25 ± 5 | 21, 892 ms | 1.29 ± 0.04 | 1.33 | 0.54 |
| `b16-lat0` | b16, `GCLatencyLevel` 0 | 4/2/3 | 412 | +26 ± 8 | 8, 473 ms | 448 | +32 ± 11 | 12, 512 ms | 519 | +33 ± 8 | 22, 1047 ms | 1.30 ± 0.05 | 1.35 | 0.54 |
| `b16-g16` | b16, Gen1 budget 16 MB | 4/3/3 | 411 | +27 ± 4 | 10, 439 ms | 461 | +51 ± 8 | 13, 518 ms | 520 | +28 ± 5 | 26, 930 ms | 1.35 ± 0.03 | 1.35 | 0.55 |
| `b8` | off, Gen0 budget 8 MB per core | 4/3/3 | 398 | +30 ± 6 | 18, 446 ms | 446 | +67 ± 7 | 24, 570 ms | 573 | +37 ± 6 | 45, 1016 ms | 1.44 ± 0.04 | 1.43 | 0.56 |
| `b16-nc` |  | 11/3/10 | 426 | +26 ± 2 | 8, 290 ms | 464 | +43 ± 6 | 11, 479 ms | 616 | +27 ± 2 | 21, 706 ms | 1.32 ± 0.02 | 1.35 | 0.58 |
| `ram2g` | off, `GCTotalPhysicalMemory` 2 GB | 4/3/3 | 423 | +20 ± 5 | 8, 384 ms | 456 | +36 ± 4 | 11, 480 ms | 638 | +12 ± 1 | 4, 209 ms | 1.22 ± 0.02 | 1.25 | 0.59 |
| `a128-b16` |  | 4/3/3 | 408 | +27 ± 8 | 9, 446 ms | 494 | +56 ± 4 | 12, 483 ms | 654 | +25 ± 5 | 23, 830 ms | 1.35 ± 0.03 | 1.39 | 0.60 |
| `b16-conserve9` |  | 4/3/3 | 426 | +29 ± 5 | 10, 420 ms | 464 | +50 ± 10 | 12, 489 ms | 634 | +33 ± 8 | 24, 900 ms | 1.37 ± 0.05 | 1.39 | 0.60 |
| `b16` | 16 MB | 8/6/6 | 428 | +36 ± 3 | 10, 451 ms | 497 | +43 ± 7 | 13, 495 ms | 665 | +30 ± 6 | 23, 840 ms | 1.36 ± 0.03 | 1.40 | 0.61 |
| `b16-loh32m` |  | 4/3/3 | 440 | +30 ± 5 | 10, 447 ms | 489 | +56 ± 9 | 14, 536 ms | 658 | +31 ± 5 | 24, 900 ms | 1.39 ± 0.04 | 1.39 | 0.61 |
| `b16-r1m` | b16, regions of 1 MB | 4/3/3 | 435 | +30 ± 6 | 10, 403 ms | 502 | +55 ± 7 | 13, 447 ms | 656 | +36 ± 5 | 24, 810 ms | 1.40 ± 0.03 | 1.39 | 0.62 |
| `datas-nc` |  | 12/3/10 | 421 | +25 ± 4 | 7, 246 ms | 505 | +24 ± 11 | 9, 362 ms | 687 | +29 ± 3 | 16, 609 ms | 1.26 ± 0.04 | 1.26 | 0.62 |
| `b32` | 32 MB | 4/4/3 | 429 | +34 ± 8 | 6, 359 ms | 495 | +50 ± 6 | 8, 620 ms | 655 | +32 ± 2 | 14, 823 ms | 1.38 ± 0.03 | 1.44 | 0.62 |
| `b32-nc` |  | 4/2/3 | 447 | +18 ± 4 | 4, 397 ms | 477 | +57 ± 13 | 6, 441 ms | 677 | +31 ± 10 | 10, 694 ms | 1.35 ± 0.06 | 1.39 | 0.63 |
| `h2-b64` |  | 4/3/3 | 400 | +52 ± 7 | 7, 573 ms | 568 | +43 ± 4 | 7, 663 ms | 736 | +40 ± 5 | 15, 1003 ms | 1.45 ± 0.03 | 1.34 | 0.65 |
| `h2` | off, 2 heaps | 4/3/3 | 452 | +36 ± 6 | 4, 329 ms | 611 | +33 ± 2 | 4, 431 ms | 621 | +34 ± 3 | 9, 830 ms | 1.34 ± 0.02 | 1.26 | 0.65 |
| `a256-b16` |  | 4/3/3 | 499 | +11 ± 9 | 5, 237 ms | 541 | +22 ± 6 | 9, 358 ms | 650 | +27 ± 3 | 20, 750 ms | 1.20 ± 0.04 | 1.21 | 0.67 |
| `a256-b32` |  | 4/2/3 | 531 | +12 ± 2 | 4, 234 ms | 516 | +37 ± 18 | 6, 357 ms | 657 | +16 ± 6 | 12, 644 ms | 1.21 ± 0.07 | 1.25 | 0.68 |
| `h1` | off, 1 heap | 4/4/3 | 490 | +83 ± 5 | 7, 860 ms | 581 | +94 ± 4 | 8, 1115 ms | 722 | +78 ± 4 | 15, 1836 ms | 1.85 ± 0.03 | 1.36 | 0.69 |
| `datas` | off, DATAS on | 4/4/3 | 443 | +45 ± 9 | 12, 415 ms | 541 | +47 ± 4 | 14, 606 ms | 819 | +31 ± 4 | 14, 770 ms | 1.41 ± 0.03 | 1.43 | 0.69 |
| `datas-tcp10` | datas, `GCDTargetTCP` 10 | 4/3/3 | 470 | +27 ± 11 | 11, 294 ms | 561 | +85 ± 12 | 13, 639 ms | 840 | +37 ± 4 | 16, 782 ms | 1.47 ± 0.06 | 1.40 | 0.71 |
| `off` | no allowance: the first collection when the Gen0 budgets are used up | 24/4/3 | 543 | +14 ± 3 | 2, 81 ms | 653 | +18 ± 7 | 3, 373 ms | 643 | +11 ± 6 | 4, 153 ms | 1.14 ± 0.03 | 1.13 | 0.72 |
| `b64-nc` |  | 4/4/3 | 544 | +24 ± 7 | 2, 125 ms | 631 | +17 ± 5 | 3, 273 ms | 715 | +23 ± 7 | 6, 540 ms | 1.21 ± 0.04 | 1.24 | 0.73 |
| `b64` | 64 MB | 4/4/3 | 550 | +18 ± 5 | 3, 169 ms | 524 | +16 ± 5 | 4, 378 ms | 800 | +34 ± 2 | 8, 739 ms | 1.22 ± 0.03 | 1.24 | 0.74 |
| `a256` | allowance 256 MB | 4/4/3 | 552 | +6 ± 10 | 2, 87 ms | 639 | +11 ± 5 | 3, 336 ms | 829 | +13 ± 3 | 6, 579 ms | 1.10 ± 0.04 | 1.13 | 0.76 |
| `a384-b32` |  | 4/2/3 | 565 | +9 ± 8 | 3, 265 ms | 651 | +48 ± 3 | 5, 365 ms | 743 | +20 ± 6 | 10, 846 ms | 1.25 ± 0.04 | 1.27 | 0.77 |
| `nc` | off, without background collections | 4/4/3 | 544 | +8 ± 6 | 1, 37 ms | 637 | +23 ± 5 | 2, 332 ms | 856 | +17 ± 3 | 3, 250 ms | 1.16 ± 0.03 | 1.16 | 0.78 |
| `off-no-thp` | off, without 2 MB pages | 4/4/3 | 545 | +23 ± 3 | 2, 75 ms | 647 | +32 ± 4 | 3, 397 ms | 850 | +19 ± 3 | 4, 295 ms | 1.25 ± 0.02 | 1.24 | 0.78 |
| `conserve9` | off, `GCConserveMemory` 9 | 4/4/3 | 543 | +16 ± 6 | 2, 82 ms | 658 | +26 ± 4 | 3, 388 ms | 854 | +29 ± 0 | 5, 651 ms | 1.23 ± 0.02 | 1.25 | 0.79 |
| `b96` | 96 MB | 4/3/3 | 550 | +27 ± 2 | 3, 245 ms | 588 | +22 ± 6 | 3, 302 ms | 1012 | +25 ± 4 | 6, 519 ms | 1.25 ± 0.03 | 1.24 | 0.82 |
| `a512` | 512 MB | 4/4/3 | 557 | +0 ± 7 | 1, 4 ms | 791 | +6 ± 4 | 2, 256 ms | 923 | +27 ± 6 | 5, 630 ms | 1.10 ± 0.03 | 1.12 | 0.87 |
| `a1024` | 1 GB | 4/3/3 | 562 | -0 ± 3 | 1, 5 ms | 799 | -13 ± 7 | 1, 3 ms | 1372 | +7 ± 2 | 2, 136 ms | 0.97 ± 0.03 | 1.02 | 1.00 |
| `shipped` | today: Gen0 budget 128 MB per core, first collection after 2 GB | 40/11/13 | 559 | +0 ± 0 | 1, 4 ms | 793 | +0 ± 0 | 1, 4 ms | 1378 | +0 ± 0 | 1, 3 ms | 1.00 ± 0.00 | 1.00 | 1.00 |
| `hint-b16-nc` | b16-nc with hints (section 3) | 7/-/7 | 440 | +17 ± 5 | 7, 211 ms |  |  |  | 595 | +32 ± 2 | 26, 825 ms |  |  |  |
| `ws-nc` |  | 4/4/- | 399 | +111 ± 7 | 5, 1150 ms | 458 | +93 ± 3 | 7, 1335 ms |  |  |  |  |  |  |
| `ws-b32-nc` |  | 4/4/- | 398 | +102 ± 7 | 17, 1131 ms | 474 | +102 ± 2 | 24, 1420 ms |  |  |  |  |  |  |
| `hint-b32-nc` |  | 7/-/7 | 488 | +16 ± 3 | 5, 230 ms |  |  |  | 680 | +29 ± 3 | 17, 677 ms |  |  |  |
| `ws-b64` |  | 4/4/- | 408 | +117 ± 7 | 11, 1214 ms | 465 | +142 ± 3 | 15, 1711 ms |  |  |  |  |  |  |
| `pace100-no-thp` |  | 4/4/- | 435 | +44 ± 2 | 5, 379 ms | 494 | +33 ± 4 | 6, 546 ms |  |  |  |  |  |  |
| `pace100` | off, a full collection whenever 100 % of what survived the last one was allocated, as in Go | 4/4/- | 442 | +53 ± 6 | 5, 434 ms | 505 | +38 ± 4 | 6, 553 ms |  |  |  |  |  |  |
| `pace50` |  | 4/4/- | 469 | +35 ± 4 | 7, 396 ms | 501 | +54 ± 4 | 10, 815 ms |  |  |  |  |  |  |
| `ws` | off, Workstation GC | 4/4/- | 469 | +98 ± 6 | 7, 865 ms | 519 | +106 ± 3 | 8, 1242 ms |  |  |  |  |  |  |
| `pace200` |  | 4/4/- | 502 | +28 ± 7 | 3, 215 ms | 553 | +25 ± 3 | 4, 433 ms |  |  |  |  |  |  |
| `loh85k` | off, large objects from 85 KB | 4/4/- | 533 | +44 ± 12 | 4, 219 ms | 627 | +33 ± 3 | 3, 288 ms |  |  |  |  |  |  |
| `loh8m` | off, large objects from 8 MB | 4/4/- | 546 | +23 ± 11 | 2, 75 ms | 642 | +28 ± 2 | 3, 376 ms |  |  |  |  |  |  |
| `reg` | off, `libclrgcexp.so` (regions, as built in) | 4/4/- | 546 | +18 ± 2 | 2, 87 ms | 649 | +32 ± 3 | 3, 400 ms |  |  |  |  |  |  |
| `seg-b64` |  | 4/4/- | 589 | +36 ± 2 | 3, 308 ms | 657 | +22 ± 4 | 4, 326 ms |  |  |  |  |  |  |
| `seg` | off, `libclrgc.so` (segments) | 4/4/- | 588 | +20 ± 3 | 2, 83 ms | 659 | +41 ± 4 | 3, 514 ms |  |  |  |  |  |  |
| `eps` | our collector that never collects | 4/4/- | 563 | +16 ± 7 | 0, 0 ms | 802 | -5 ± 3 | 0, 0 ms |  |  |  |  |  |  |
| `go50` |  | 4/4/3 | 299 | +12 ± 10 | 13, 9 ms | 367 | +21 ± 3 | 18, 11 ms | 326 | +0 ± 3 | 31, 12 ms | 1.11 ± 0.04 | 1.29 | 0.40 |
| `go100` | tsgo as it is | 20/11/13 | 308 | -1 ± 3 | 7, 3 ms | 389 | +10 ± 3 | 8, 3 ms | 485 | +1 ± 2 | 14, 6 ms | 1.03 ± 0.01 | 1.16 | 0.45 |
| `go200` |  | 4/4/3 | 308 | -4 ± 7 | 4, 1 ms | 416 | -2 ± 6 | 4, 2 ms | 501 | -11 ± 4 | 7, 3 ms | 0.94 ± 0.03 | 1.06 | 0.47 |
| `go25` |  | 4/4/- | 288 | +37 ± 4 | 23, 13 ms | 352 | +44 ± 7 | 31, 12 ms |  |  |  |  |  |  |
| `golimit300` | tsgo, `GOGC=off`, `GOMEMLIMIT=300MiB` | 4/4/- | 303 | +2 ± 5 | 1, 0 ms | 355 | +67 ± 5 | 9, 4 ms |  |  |  |  |  |  |
| `go400` |  | 4/4/- | 337 | +2 ± 9 | 2, 1 ms | 439 | +2 ± 7 | 2, 1 ms |  |  |  |  |  |  |
| `gooff` | tsgo, `GOGC=off` | 4/4/- | 339 | -3 ± 4 | 0, 0 ms | 450 | -11 ± 6 | 0, 0 ms |  |  |  |  |  |  |

`--noEmit` is TypeScript 6 `-p src/compiler --noEmit`, `-b` is TypeScript 6 `-b src`. All of this is the default parallel mode.

What it says:

- **Memory costs 0.5 to 1 % of wall time for each percent.** The best points: allowance 256 MB (memory 0.76, time 1.10), no allowance (0.72, 1.14), allowance 256 MB and then 16 MB budgets (0.67, 1.20),
  2 GB of pretended RAM (0.59, 1.22), small budgets for Gen0 and Gen1 (0.54, 1.29). Everything else is worse than one of these, or cannot be told from it.
- **Medium budgets are the worst of both.** 64 to 96 MB for each core still let the heap grow to nearly everything that is allocated, and the few collections find nothing to free.
- **The time is the pauses.** On `--noEmit`, 16 MB budgets give 10 collections with 450 ms together, in a run of 1.5 s. Nearly all of what they look at stays alive, and is moved to the next generation, twice.
- **Go's policy does not help this collector.** A full collection at twice the live heap gives 440-505 MB for 38-53 % more time: 5 or 6 collections, 90 ms each. Go marks beside the program, and does not move anything.
- **Workstation GC** needs the least memory with the default settings (400-460 MB), and doubles the time: one thread collects while four checkers wait.
- **DATAS** (heaps adapt to the load) and fewer heaps are slower than small budgets at the same memory. Smaller regions, `GCConserveMemory`, another threshold for large objects,
  the segments of `libclrgc.so`: no gain. Background collections cost time in a run this short; without them it is 5-10 % faster at the same memory.
- **2 MB pages** save 8-12 % of the time and cost at most 1 % of memory, also without the allowance.
- An allowance of 1 GB instead of 2 is as good on all three. The memory it could save shows only between 1 and 2 GB of allocation.
- Not everything here can be shipped. `Gen0MaxBudget`, `Concurrent`, DATAS and the threshold can be built into the program. The Gen1 budget, `GCLatencyLevel` and the size of the RAM are only read from the environment,
  so the program would have to start itself again.

Single runs with tsgo: `GOGC=off` peaks at 339 and 450 MB on the two `--noEmit` cases, only 10-16 % above its normal peak, and is 5-10 % faster. **On `--noEmit`, tsgo allocates in total (310 MB) about as much as tssharp has alive at the end (295 MB).** Its collector is not what makes
it small there. On `-b`, `GOGC=off` needs 930 MB, and the collector halves that.

## 3. The same hints for .NET

Our collector is told when a project is loaded and when it has ended (docs/GC.md, section 6). To be fair, .NET's got the same: a blocking full collection at these two moments, nothing before the first, and 16 MB budgets after it (`hint-b16-nc`).

It helps where one project is compiled: `--noEmit` +17-22 % instead of +26-36 % for about the same memory. On `-b` it changes nothing: the small budgets collect often enough anyway. The tables in section 4 have both.

## 4. Our collector

"Linked in" is part of the program instead of a library; the last two steps are described in docs/GC-RUNTIME.md. All variants of a table ran in the same rounds. Two versions of `wip/gc` were measured:
f4151d9 on the two TypeScript 6 cases (4.1), and before it 39a6be1 on everything, with the steps in between (4.2).

> **No version without headers that was measured here is usable.** `Monitor` could lose a lock while the table of locks was growing: about 1 of 40 parallel compilations hung or ended with an exception. 0d04b5a fixed one cause of that,
> and a second one was found after it. The runs here finished with the right exit code, so times and memory count. Output and written files were not compared in these series; from 0d04b5a on they are.
> 0d04b5a, with the later rule for when to collect (first after 288 MB, then after max(128 MB, live / 4)), on `-b src`, 14 rounds: 424 MB [424-426], wall +3.6 % ± 2.5, CPU +4.0 % ± 2.2; tsgo 420 MB [374-453], +4.0 % ± 1.6 and +20.8 % ± 1.2;
> today against itself +4.2 % ± 1.9. No run failed.

What the tables say, for the last form (linked in, no barriers, no headers):

- **On `-b src` it costs no time any more** (+0.7 % ± 1.6 against today), at 411 instead of 1372 MB. That is the memory of tsgo (median 420 MB over 61 runs), and about its time.
- **On `--noEmit` it costs 9 % ± 3**, at 386 instead of 557 MB. tsgo needs 310 MB and is 6 % ± 2 faster. Section 5 says why: 295 MB of tssharp's heap are alive there (a ninth less without headers), and 215 of tsgo's.
- **Against .NET's tuned collector:** 17 % ± 3 less time and 9 % less memory on `--noEmit`, 26 % ± 2 and 30 % on `-b`. In 39a6be1 it needed less memory in every case but type-fest.
- **What brings it** (39a6be1): no write barriers, 4 points of time on `--noEmit`, 2 (not certain) on `-b`. No headers, 41 MB in both, and no measurable time. Being part of the program, 1-2 points, not certain. In f4151d9 all three together are 9-10 %.
- **CPU:** 5-11 % more than today, where tsgo uses 16-23 % more. tsgo's marking runs beside the program on cores that would have nothing to do; ours stops it, and its pauses are 60 ms at most here. For a compiler that is no problem, for the language server it is.
- **type-fest is where it is worse** (39a6be1): 5 % more memory than today, 14 % more than .NET tuned. Gigabytes are alive there, so a collection takes up to 1.2 s. The times say little: runs of the same program took 23 to 31 s.
- A against A shows what a series can see: 1-3 % in most, 8-9 % on type-fest and on `--noEmit` single-threaded. Differences below twice the standard error mean nothing.
- On ky there is no collection at all. The gain is start-up and allocation.

### 4.1 f4151d9

**TypeScript 6 `--noEmit`**, 12 rounds (2026-12-25 18:04 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 1.40 |  | 3.69 |  | 557 [555-559] | 385 | 1 | 3 | 3 K |
| today, once more (A against A) | 1.46 | +3.0 % ± 3.1 | 3.74 | +1.6 % ± 3.1 | 555 [553-556] | 384 | 1 | 3 | 3 K |
| .NET, tuned (`b16-nc`) | 1.81 | +31.1 % ± 4.1 | 4.85 | +31.9 % ± 3.1 | 424 [422-425] | 307 | 8 | 352 | 39 K |
| .NET, tuned, with hints | 1.72 | +21.6 % ± 3.4 | 4.52 | +20.7 % ± 3.9 | 448 [442-451] | 337 | 7 | 320 | 4 K |
| ours, as a library | 1.63 | +19.2 % ± 3.7 | 4.44 | +21.3 % ± 3.5 | 415 [414-415] | 323 | 5 | 211 | 2 K |
| **ours, linked in, no barriers, no headers** | 1.53 | +9.0 % ± 2.7 | 4.02 | +10.8 % ± 3.5 | 386 [386-387] | 291 | 4 | 159 | 2 K |
| tsgo | 1.43 | +3.1 % ± 2.6 | 4.24 | +16.1 % ± 3.2 | 310 [300-310] | 225 | 7 | 3 | 28 K |

**TypeScript 6 `-b src`**, 12 rounds (2026-12-25 18:33 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 3.04 |  | 8.58 |  | 1372 [1370-1378] | 706 | 1 | 4 | 4 K |
| today, once more (A against A) | 3.04 | +0.6 % ± 2.5 | 8.60 | +1.8 % ± 1.7 | 1378 [1373-1381] | 702 | 1 | 4 | 4 K |
| .NET, tuned (`b16-nc`) | 4.35 | +36.4 % ± 2.3 | 12.25 | +42.3 % ± 2.0 | 602 [584-623] | 436 | 21 | 957 | 61 K |
| .NET, tuned, with hints | 4.07 | +35.6 % ± 2.7 | 12.17 | +41.4 % ± 2.1 | 578 [555-610] | 432 | 26 | 1087 | 8 K |
| ours, as a library | 3.41 | +12.0 % ± 2.1 | 9.67 | +15.1 % ± 1.9 | 483 [482-486] | 387 | 11 | 356 | 5 K |
| **ours, linked in, no barriers, no headers** | 3.04 | +0.7 % ± 1.6 | 8.85 | +4.9 % ± 1.6 | 411 [409-412] | 338 | 10 | 305 | 6 K |
| tsgo | 3.21 | +5.8 % ± 3.0 | 10.40 | +23.1 % ± 2.7 | 446 [413-498] | 335 | 14 | 6 | 44 K |

### 4.2 39a6be1

**TypeScript 6 `--noEmit`**, 12 rounds (2026-12-25 13:35 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 1.06 |  | 2.51 |  | 555 [553-557] | 388 | 1 | 2 | 3 K |
| today, once more (A against A) | 1.05 | -0.8 % ± 1.1 | 2.51 | +0.5 % ± 1.9 | 556 [553-558] | 390 | 1 | 2 | 3 K |
| .NET, tuned (`b16-nc`) | 1.40 | +33.5 % ± 1.4 | 3.54 | +41.9 % ± 1.8 | 425 [422-428] | 312 | 8 | 272 | 39 K |
| .NET, tuned, with hints | 1.26 | +22.7 % ± 2.2 | 3.20 | +29.1 % ± 2.4 | 449 [447-457] | 344 | 7 | 244 | 4 K |
| ours, as a library | 1.22 | +18.3 % ± 2.0 | 3.20 | +27.3 % ± 1.9 | 422 [420-424] | 334 | 3 | 126 | 3 K |
| ours, linked in, .NET's barriers and headers | 1.21 | +16.1 % ± 0.9 | 3.15 | +25.6 % ± 1.3 | 423 [422-424] | 337 | 3 | 123 | 3 K |
| ours, linked in, no barriers | 1.17 | +11.7 % ± 1.1 | 3.04 | +20.4 % ± 1.3 | 423 [422-424] | 339 | 3 | 125 | 3 K |
| **ours, linked in, no barriers, no headers** | 1.15 | +11.5 % ± 1.9 | 2.95 | +18.6 % ± 1.7 | 382 [380-384] | 305 | 3 | 124 | 2 K |
| tsgo | 1.05 | +1.9 % ± 2.3 | 3.01 | +20.2 % ± 2.2 | 305 [298-311] | 231 | 7 | 3 | 28 K |

**TypeScript 6 `-b src`**, 12 rounds (2026-12-25 14:39 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 2.32 |  | 6.39 |  | 1376 [1371-1380] | 705 | 1 | 3 | 4 K |
| today, once more (A against A) | 2.24 | -2.5 % ± 1.8 | 5.75 | -3.8 % ± 1.8 | 1373 [1367-1375] | 699 | 1 | 3 | 4 K |
| .NET, tuned (`b16-nc`) | 3.05 | +32.5 % ± 2.0 | 8.58 | +37.1 % ± 2.0 | 611 [587-626] | 438 | 21 | 723 | 61 K |
| .NET, tuned, with hints | 3.19 | +34.6 % ± 2.1 | 9.17 | +41.6 % ± 2.4 | 542 [507-591] | 415 | 26 | 898 | 8 K |
| ours, as a library | 2.74 | +15.0 % ± 2.7 | 7.69 | +19.9 % ± 3.0 | 448 [446-450] | 364 | 18 | 421 | 7 K |
| ours, linked in, .NET's barriers and headers | 2.69 | +14.4 % ± 2.5 | 7.59 | +18.6 % ± 2.8 | 452 [449-453] | 369 | 18 | 417 | 8 K |
| ours, linked in, no barriers | 2.63 | +12.2 % ± 2.7 | 7.46 | +18.1 % ± 3.0 | 452 [450-453] | 367 | 18 | 420 | 8 K |
| **ours, linked in, no barriers, no headers** | 2.64 | +9.3 % ± 2.8 | 7.47 | +15.6 % ± 3.3 | 411 [409-414] | 333 | 16 | 428 | 8 K |
| tsgo | 2.31 | +1.7 % ± 2.5 | 7.20 | +15.4 % ± 2.6 | 406 [360-499] | 313 | 15 | 5 | 40 K |

**react-hook-form-tests `--noEmit`**, 9 rounds (2026-12-25 10:08 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 1.33 |  | 4.66 |  | 795 [793-798] | 501 | 1 | 3 | 8 K |
| .NET, tuned (`b16-nc`) | 1.63 | +26.1 % ± 3.5 | 5.55 | +25.5 % ± 4.0 | 459 [457-462] | 311 | 11 | 459 | 47 K |
| .NET, tuned, with hints | 1.47 | +18.4 % ± 4.0 | 5.12 | +20.8 % ± 4.2 | 553 [547-555] | 384 | 11 | 411 | 9 K |
| ours, as a library | 1.49 | +19.6 % ± 3.5 | 5.45 | +25.6 % ± 3.8 | 495 [493-496] | 357 | 6 | 351 | 3 K |
| **ours, linked in, no barriers, no headers** | 1.38 | +5.9 % ± 3.6 | 5.00 | +10.6 % ± 3.4 | 442 [441-443] | 312 | 5 | 262 | 3 K |
| tsgo | 1.40 | +11.4 % ± 3.9 | 5.08 | +19.4 % ± 3.7 | 383 [382-400] | 257 | 8 | 3 | 39 K |

**type-fest `--noEmit`**, 4 rounds (2026-12-25 15:11; 2026-12-25 15:43 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 27.56 |  | 85.52 |  | 6657 [6517-6686] | 4180 | 40 | 6378 | 558 K |
| today, once more (A against A) | 27.18 | -0.4 % ± 8.0 | 86.35 | +1.0 % ± 6.9 | 6584 [6429-6656] | 4202 | 39 | 7123 | 538 K |
| .NET, tuned (`b16-nc`) | 27.40 | +0.3 % ± 5.8 | 87.02 | +2.2 % ± 5.8 | 6134 [6113-6149] | 3525 | 288 | 9273 | 651 K |
| .NET, tuned, with hints | 28.40 | +4.0 % ± 8.1 | 91.15 | +5.7 % ± 7.1 | 6048 [6045-6051] | 3625 | 288 | 9584 | 532 K |
| ours, as a library | 31.38 | +15.9 % ± 5.1 | 105.53 | +23.4 % ± 4.6 | 7538 [7513-7563] | 4515 | 30 | 11438 | 187 K |
| ours, linked in, .NET's barriers and headers | 29.46 | +10.2 % ± 7.3 | 99.06 | +17.7 % ± 5.8 | 7587 [7545-7667] | 4525 | 30 | 10938 | 191 K |
| ours, linked in, no barriers | 32.54 | +20.3 % ± 7.9 | 107.90 | +26.7 % ± 6.8 | 7545 [7492-7572] | 4624 | 30 | 12073 | 189 K |
| **ours, linked in, no barriers, no headers** | 31.00 | +12.7 % ± 6.3 | 103.14 | +18.6 % ± 5.6 | 6972 [6959-7021] | 4244 | 30 | 11856 | 165 K |
| tsgo | 28.99 | +8.7 % ± 8.7 | 99.98 | +18.4 % ± 7.4 | 6779 [6736-6794] | 3963 | 14 | 6 | 954 K |

**TypeScript 6 emit**, 8 rounds (2026-12-25 16:17 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 2.60 |  | 6.37 |  | 887 [887-890] | 557 | 1 | 4 | 5 K |
| today, once more (A against A) | 2.72 | +2.5 % ± 3.1 | 6.46 | +1.3 % ± 2.0 | 887 [885-888] | 547 | 1 | 4 | 5 K |
| .NET, tuned (`b16-nc`) | 3.66 | +38.7 % ± 2.3 | 9.12 | +42.7 % ± 1.6 | 522 [512-526] | 380 | 12 | 654 | 45 K |
| .NET, tuned, with hints | 3.40 | +26.4 % ± 3.7 | 8.59 | +31.2 % ± 3.7 | 590 [587-613] | 420 | 12 | 643 | 7 K |
| ours, as a library | 3.19 | +20.5 % ± 2.9 | 8.50 | +31.6 % ± 2.3 | 536 [526-540] | 405 | 6 | 423 | 7 K |
| ours, linked in, .NET's barriers and headers | 3.15 | +24.5 % ± 4.0 | 8.08 | +31.1 % ± 3.6 | 522 [515-528] | 406 | 6 | 408 | 7 K |
| ours, linked in, no barriers | 3.16 | +18.9 % ± 3.5 | 8.41 | +28.0 % ± 3.0 | 537 [528-542] | 408 | 6 | 422 | 7 K |
| **ours, linked in, no barriers, no headers** | 2.90 | +13.3 % ± 4.1 | 7.84 | +22.4 % ± 3.3 | 485 [474-493] | 367 | 6 | 413 | 6 K |
| tsgo | 2.79 | +5.0 % ± 3.6 | 7.77 | +17.8 % ± 3.4 | 483 [479-493] | 322 | 8 | 3 | 46 K |

**ky `--noEmit`**, 20 rounds (2026-12-25 16:21 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 0.13 |  | 0.21 |  | 80 [78-81] | 55 | 1 | 4 | 2 K |
| today, once more (A against A) | 0.14 | +4.7 % ± 2.9 | 0.21 | +2.8 % ± 2.2 | 78 [77-79] | 55 | 1 | 4 | 2 K |
| .NET, tuned (`b16-nc`) | 0.15 | +8.0 % ± 3.9 | 0.21 | +1.0 % ± 2.9 | 71 [70-71] | 50 | 0 | 0 | 6 K |
| .NET, tuned, with hints | 0.13 | +1.9 % ± 2.6 | 0.21 | -0.1 % ± 2.0 | 77 [76-79] | 54 | 1 | 4 | 2 K |
| ours, as a library | 0.12 | -9.0 % ± 2.8 | 0.19 | -7.7 % ± 1.7 | 72 [72-72] | 51 | 0 | 0 | 2 K |
| ours, linked in, .NET's barriers and headers | 0.12 | -7.7 % ± 2.5 | 0.19 | -8.0 % ± 1.6 | 73 [73-73] | 52 | 0 | 0 | 2 K |
| ours, linked in, no barriers | 0.11 | -10.1 % ± 4.0 | 0.18 | -9.8 % ± 2.8 | 73 [73-73] | 52 | 0 | 0 | 2 K |
| **ours, linked in, no barriers, no headers** | 0.11 | -14.7 % ± 3.6 | 0.18 | -13.9 % ± 2.5 | 70 [70-70] | 51 | 0 | 0 | 2 K |
| tsgo | 0.12 | -3.1 % ± 3.0 | 0.26 | +27.3 % ± 2.2 | 52 [52-53] | 37 | 5 | 2 | 4 K |

**TypeScript 6 `--noEmit`, `--singleThreaded`**, 6 rounds (2026-12-25 15:57 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 2.49 |  | 2.50 |  | 468 [467-469] | 313 | 1 | 3 | 3 K |
| today, once more (A against A) | 2.57 | -1.9 % ± 9.2 | 2.57 | -1.9 % ± 9.2 | 468 [467-469] | 313 | 1 | 3 | 3 K |
| .NET, tuned (`b16-nc`) | 3.17 | +17.7 % ± 6.5 | 3.80 | +40.5 % ± 6.6 | 369 [369-372] | 264 | 6 | 312 | 33 K |
| .NET, tuned, with hints | 2.95 | +11.7 % ± 6.6 | 3.49 | +31.8 % ± 6.5 | 396 [391-399] | 307 | 6 | 351 | 4 K |
| ours, as a library | 2.53 | +6.4 % ± 4.7 | 2.80 | +16.5 % ± 4.3 | 371 [371-371] | 294 | 2 | 97 | 2 K |
| ours, linked in, .NET's barriers and headers | 2.91 | +8.9 % ± 7.2 | 3.16 | +19.0 % ± 6.8 | 372 [372-372] | 296 | 2 | 106 | 2 K |
| ours, linked in, no barriers | 2.73 | +1.0 % ± 7.9 | 3.04 | +11.7 % ± 7.6 | 372 [372-373] | 288 | 2 | 105 | 2 K |
| **ours, linked in, no barriers, no headers** | 2.48 | -2.3 % ± 7.7 | 2.77 | +7.8 % ± 7.3 | 334 [333-335] | 263 | 2 | 97 | 2 K |
| tsgo | 2.35 | -8.1 % ± 4.6 | 2.97 | +10.9 % ± 6.1 | 262 [260-263] | 189 | 8 | 2 | 20 K |

**TypeScript 6 `-b src`, `--singleThreaded`**, 6 rounds (2026-12-25 16:00 UTC)

| | wall, s | against today | CPU, s | against today | peak RSS, MB [quartiles] | average | GCs | pauses, ms | page faults |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| today | 5.27 |  | 5.28 |  | 1124 [1123-1125] | 576 | 1 | 4 | 4 K |
| today, once more (A against A) | 5.40 | +3.0 % ± 4.1 | 5.40 | +3.0 % ± 4.1 | 1125 [1124-1127] | 575 | 1 | 4 | 4 K |
| .NET, tuned (`b16-nc`) | 6.46 | +20.5 % ± 1.8 | 8.24 | +51.1 % ± 2.0 | 439 [434-447] | 342 | 17 | 793 | 42 K |
| .NET, tuned, with hints | 6.81 | +23.7 % ± 3.0 | 8.17 | +48.6 % ± 2.8 | 471 [463-476] | 375 | 20 | 840 | 7 K |
| ours, as a library | 5.61 | +7.4 % ± 3.8 | 6.36 | +21.2 % ± 3.7 | 398 [397-399] | 330 | 12 | 274 | 6 K |
| ours, linked in, .NET's barriers and headers | 5.70 | +6.2 % ± 4.9 | 6.44 | +20.0 % ± 4.6 | 400 [396-402] | 331 | 12 | 274 | 6 K |
| ours, linked in, no barriers | 5.62 | +3.3 % ± 3.9 | 6.38 | +17.2 % ± 3.9 | 398 [398-400] | 334 | 12 | 280 | 6 K |
| **ours, linked in, no barriers, no headers** | 5.63 | +6.7 % ± 6.1 | 6.34 | +22.1 % ± 5.1 | 361 [357-363] | 300 | 11 | 262 | 6 K |
| tsgo | 5.12 | -3.1 % ± 4.7 | 6.36 | +19.6 % ± 4.4 | 353 [348-360] | 263 | 16 | 3 | 29 K |


## 5. How small could it be?

The live heap was measured with a full collection every 40 ms (tssharp), and with `GOGC=5` and stop-the-world marking (tsgo). From this curve one can calculate the peak of a collector that frees everything dead at once, without any waste,
and collects when the heap has grown to *f* times of what survived the last time (at least by 32 MB). One run each; the points are 5-100 MB of allocation apart, so ± 5 %.

| Case | Program | Allocated | Live at the peak = 1.0× | 1.25× | 1.5× | 2× | Outside of the heap | Peak RSS today |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| TS6 `--noEmit` | tssharp | 523 | **295** | 339 (9 GCs, 1.6 GB marked) | 351 (6, 1.0) | 377 (4, 0.6) | 25-31 | 558 |
| | tsgo | ~310 | **215** | 236 | 257 | 269 | 28-30 | 308 |
| TS6 emit | tssharp | 848 | **356** | 404 (13, 3.0) | 462 (7, 1.5) | 610 (5, 1.1) | 26-35 | 894 |
| | tsgo | ~560 | **265** | 311 | 375 | 442 | 35 | 475-524 |
| TS6 `-b src` | tssharp | 1351 | **305** | 382 (25, 3.8) | 428 (16, 2.1) | 493 (10, 1.2) | 26-35 | 1378 |
| | tsgo | ~890 | **219** | 274 | 324 | 330 | 31-39 | 420 |
| react-hook-form-tests | tssharp | 754 | **350** | 389 (13, 2.5) | 431 (8, 1.5) | 447 (5, 0.8) | 27-36 | 794 |
| | tsgo | ~420 | **271** | 291 | 316 | 316 | 32-35 | 389 |
| ky | tssharp | 43 | **31** | 32 | 32 | 32 | 25 | 80 |
| | tsgo | ~28 | **21** | | | | 25 | 52 |
| TS6 `--noEmit`, single | tssharp | 437 | **237** | 270 (9, 1.4) | 286 (6, 0.8) | 319 (4, 0.5) | 21 | 468 |
| | tsgo | | **179** | 198 | 219 | 209 | 27 | 267 |
| TS6 `-b src`, single | tssharp | 1098 | **242** | 299 (27, 3.1) | 361 (18, 1.9) | 479 (10, 1.1) | 21 | 1129 |
| | tsgo | | **182** | 225 | 268 | 298 | 31 | 344-354 |

In MB. tsgo's total allocation is its heap with `GOGC=off`.

**Where the peak goes** (`/proc/PID/smaps` at the moment of the largest RSS, `bench_gc.py smaps`), in MB:

| | tssharp today: `--noEmit` | `-b` | with 16 MB budgets: `--noEmit` | `-b` | tsgo: `--noEmit` | `-b` |
|---|---:|---:|---:|---:|---:|---:|
| Heap | 530 | 1354 | 402 | 621 | 278 | 308-388 |
| of it alive at the peak | 295 | 305 | 295 | 305 | 215 | 219 |
| Program file (code, constants) | 15 | 15 | 16 | 16 | 19 | 20 |
| Types and other data of the program | 5 | 5 | 5 | 5 | 0 | 0 |
| Libraries (libc) | 2 | 2 | 2 | 2 | 2 | 2 |
| Stacks | 3 | 4 | 4 | 4 | in the heap | |
| Tables of the runtime and the collector, `malloc` | 0.3 | 0.3 | 7 | 7 | 9 | 10 |
| **Total** | **555** | **1380** | **435** | **655** | **307** | **340-413** |
| Page tables (not part of RSS) | 1 | 3 | 1 | 2 | 1 | 1 |

- **The heap is everything.** What is outside of it is the same as in tsgo, 25-35 MB, and more than half of that is the program file.
- **So on `--noEmit` tssharp cannot get below about 323 MB with any collector**, where tsgo has 308. With *f* = 1.5 and no waste it is about 380. The rest is the live heap: 295 against 215 MB. Only smaller objects help there (docs/GC.md, section 7).
- On `-b` a good collector is enough: 382-428 MB + 30 against tsgo's 420.

## 6. Language server

TypeScript 6, `src/compiler/program.ts` open, 100 edits (letter by letter, 50 ms after each answer), then references. `scripts/bench_lsp.py --memory`, 4 sessions each. Hover and diagnostics are p50 / p95 / max in ms.

| | today | budget 64 MB | budget 16 MB | DATAS | Workstation | 2 heaps | tsgo GOGC=50 | tsgo | tsgo GOGC=200 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Memory while typing, average, MB | 422 | 387 | 342 | 348 | 309 | 394 | 213 | 249 | 312 |
| Memory while typing, peak, MB | 477 | 418 | 449 | 409 | 319 | 426 | 221 | 274 | 351 |
| Peak with references, MB | 545 | 482 | 622 | 540 | 487 | 512 | 347 | 338 | 422 |
| After 60 s without a request, MB (1 session) | 310 | | 310 | 314 | 304 | | 348 | 323 | 413 |
| Collections | 10 | 12 | 26 | 21 | 16 | 12 | 32 | 16 | 8 |
| Pauses, sum, ms | 424 | 567 | 595 | 570 | 1512 | 739 | 8 | 4 | 2 |
| Longest pause, median and maximum of all, ms | 23, 127 | 42, 162 | 17, 156 | 18, 145 | 57, 309 | 28, 221 | 0.2, 2 | 0.2, 3 | 0.2, 2 |
| Edit to hover | 12/18/20 | 12/19/143 | 12/33/98 | 13/20/100 | 13/73/322 | 12/14/100 | 12/28/30 | 12/22/29 | 11/17/20 |
| Edit to diagnostics | 99/163/192 | 97/142/160 | 105/167/193 | 101/153/258 | 100/248/335 | 98/179/296 | 91/134/179 | 89/129/144 | 89/128/150 |
| References, first (median) | 176 | 190 | 325 | 280 | 447 | 250 | 319 | 253 | 259 |

- Today's settings are right for the server: every setting that saves memory puts pauses of 100-300 ms into requests. `HeapTrimmer` collects between them.
- Memory while typing is 1.7 times that of tsgo, and a pause of tsgo is a hundred times shorter, because it marks beside the program. This is where a collector that needs less for each collection helps most: the pauses are 20-40 ms at the median now.
- After the references of the whole project, the budgets matter less than what is alive. In idle time tssharp gives memory back, and is no larger than tsgo.

## 7. What the smaller data brought

"Today" from main 7f7f1b8 against 4c577e9, both with .NET's collector and today's settings. Both programs ran twice in every round. The first difference is the mean of the rounds, the second that of the medians
of all runs: the machine slows single runs by up to 80 % at times, which the mean follows and the median does not. Exit code, output and written files were the same in all runs. The repetitions of react-hook-form-tests and `-b src` single-threaded ran on another processor (Xeon 2.1 GHz).

| Project | rounds | wall, mean | CPU, mean | wall, medians | CPU, medians | peak RSS, MB, old → new | peak RSS | new against itself, CPU | left out |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| ky:noemit:parallel | 20 | +1.8 % ± 1.2 | +0.0 % ± 1.4 | +1.7 % ± 1.4 | -0.1 % ± 1.7 | 79 → 77 | -2.3 % ± 0.5 | -3.1 % ± 1.4 | 0 |
| ky:noemit:single | 20 | +2.4 % ± 1.2 | +2.2 % ± 1.2 | +0.9 % ± 0.4 | +0.8 % ± 0.4 | 75 → 75 | -0.7 % ± 0.5 | -2.9 % ± 2.2 | 0 |
| react-hook-form-tests:noemit:parallel | 20 | -1.9 % ± 2.8 | -0.9 % ± 2.8 | -5.2 % ± 2.2 | +0.2 % ± 3.2 | 792 → 728 | -8.3 % ± 0.1 | +0.9 % ± 3.8 | 0 |
| react-hook-form-tests:noemit:single | 50 | -1.0 % ± 1.4 | -1.0 % ± 1.4 | -2.9 % ± 1.3 | -2.7 % ± 1.3 | 660 → 608 | -7.8 % ± 0.0 | -0.3 % ± 1.9 | 1 |
| type-fest:noemit:parallel | 10 | -10.6 % ± 1.6 | -10.4 % ± 1.5 | -10.0 % ± 3.4 | -10.5 % ± 3.0 | 6666 → 5722 | -14.4 % ± 0.8 | +4.8 % ± 2.3 | 0 |
| type-fest:noemit:single | 6 | -3.9 % ± 1.1 | -4.0 % ± 1.2 | -4.6 % ± 1.7 | -5.9 % ± 2.2 | 6161 → 5067 | -16.9 % ± 0.6 | +5.1 % ± 3.5 | 0 |
| typescript6:build:parallel | 16 | -2.0 % ± 1.7 | -3.1 % ± 1.7 | -6.9 % ± 3.4 | -8.6 % ± 3.9 | 1377 → 1209 | -12.0 % ± 0.1 | +4.7 % ± 2.5 | 1 |
| typescript6:build:single | 44 | +0.2 % ± 1.2 | +0.1 % ± 1.2 | -1.4 % ± 1.4 | -1.4 % ± 1.4 | 1123 → 1017 | -9.5 % ± 0.0 | +0.6 % ± 1.9 | 0 |
| typescript6:compiler-emit:parallel | 14 | -0.9 % ± 2.0 | +1.2 % ± 2.5 | +1.1 % ± 3.8 | +0.4 % ± 4.9 | 887 → 827 | -6.8 % ± 0.1 | +1.9 % ± 3.2 | 0 |
| typescript6:compiler-emit:single | 10 | -2.3 % ± 1.1 | -2.3 % ± 1.1 | -2.2 % ± 1.1 | -2.2 % ± 1.1 | 798 → 755 | -5.3 % ± 0.1 | -1.7 % ± 1.0 | 0 |
| typescript6:compiler-noemit:parallel | 20 | -1.7 % ± 1.7 | -2.0 % ± 2.3 | -2.2 % ± 3.3 | -7.5 % ± 5.8 | 555 → 499 | -10.3 % ± 0.1 | +0.5 % ± 3.0 | 0 |
| typescript6:compiler-noemit:single | 20 | -5.0 % ± 1.8 | -5.0 % ± 1.8 | -0.2 % ± 0.8 | -0.2 % ± 0.8 | 469 → 429 | -8.4 % ± 0.1 | +0.3 % ± 1.1 | 0 |
| vscode-languageserver-node-ts7:build:parallel | 10 | +0.4 % ± 1.1 | +0.9 % ± 1.3 | +0.7 % ± 2.0 | +2.7 % ± 2.4 | 1264 → 1077 | -14.9 % ± 0.1 | +2.6 % ± 4.7 | 0 |
| vscode-languageserver-node-ts7:build:single | 8 | -1.5 % ± 0.8 | -1.5 % ± 0.8 | -1.6 % ± 0.8 | -1.6 % ± 0.8 | 1106 → 888 | -19.8 % ± 0.1 | +3.1 % ± 1.7 | 0 |
| yjs-ts7:noemit:parallel | 20 | +1.2 % ± 2.8 | -0.7 % ± 2.5 | +10.1 % ± 5.7 | -1.9 % ± 3.8 | 252 → 228 | -9.7 % ± 0.2 | +4.4 % ± 3.2 | 0 |
| yjs-ts7:noemit:single | 20 | -1.0 % ± 1.8 | -1.1 % ± 1.8 | +0.1 % ± 0.5 | -0.1 % ± 0.5 | 229 → 207 | -9.7 % ± 0.1 | +4.9 % ± 2.6 | 0 |

**Less memory everywhere, and slower nowhere.** Certainly faster is only type-fest. The live heap: alive at the peak are now 249 instead of 295 MB on TypeScript 6 `--noEmit` (tsgo: 215), 261 instead of 310 on `-b src` (219), 304 instead of 352 for emit (265), 299 instead of 350 on
react-hook-form-tests (271); single-threaded 205 instead of 236 (179), and 211 instead of 245 (182). One run each, as in section 5.

**So the floor on `--noEmit` moves from about 323 to about 277 MB, below the 308 MB that tsgo needs.** With *f* = 1.5 and no waste it would be about 350. Without object headers it is lower still.

## 8. How to repeat

```sh
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:IlcStandaloneGCSupport=true -o OUT/svr                                    # this branch
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:IlcStandaloneGCSupport=true -p:ServerGarbageCollection=false -o OUT/ws
python3 scripts/bench_gc.py run --projects WORKDIR/src --bin svr=OUT/svr/tssharp --bin ws=OUT/ws/tssharp --bin go=OUT/tsgo \
    --case typescript6:build:parallel --repeat 12 --json build.json shipped again b16-nc go100 mine=svr:DOTNET_GCPath=$PWD/artifacts/gc/libtsgc.so
python3 scripts/bench_gc.py report --pool *.json                # several series together
python3 scripts/bench_gc.py live  ... --interval 40 no-thp go100 # section 5
python3 scripts/bench_gc.py smaps ... shipped b16 go100
python3 scripts/bench_lsp.py --memory --server s=OUT/svr/tssharp --env s:TSSHARP_GC_LOG_MS=1 --env s:TSSHARP_GC_STATS=/tmp/s.st ...
```

`VARIANTS` in the script has all names of section 2 with their environment variables.

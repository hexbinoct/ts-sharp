# Our garbage collector on macOS (Apple silicon)

Branch `wip/gc-macos`. **Steps 1 and 2 run** (see "Results"), and are the default on Apple silicon; step 3 has not been begun. The plan was made from the Linux code and the Windows port ([GC-WINDOWS.md](GC-WINDOWS.md)).

**Goal:** the memory of ts-sharp near that of tsc. Measured on an M4 Pro with .NET's collector (few rounds): TypeScript 6 `-b src` 870 MB (tsc 451), vscode-languageserver 828 (212), tldraw `-b` 2,372 (693), Bluesky 2,092 (1,133), VS Code 8,997 (7,594).

## What is different on a Mac

1. **Pages have 16 KB.** The collector's `PageSize` (heap.h) is 4 KB, and some ranges that it gives back are not whole pages of 16 KB. `mmap`, `madvise` and `munmap` fail for those. Leave `PageSize` as it is (other sizes depend on it), and let `darwin/os.h` handle it: see `release` below.
2. **A program must not change its own code** (code signing). So `link/patch.cpp` cannot work, and stores cannot be turned into calls while the program runs. .NET's own write barriers stay: `-p:TsSharpGcBarriers=true`.
   They do set cards and bundles on Unix, so collections that look only at new objects can work (on Linux they do, in this mode). VS Code and type-fest need them.
3. **ARM reorders memory accesses more than x64.** The collector has run on x64 only. A `memory_order_relaxed` that is wrong does not show there. After the first success, look at every place where one thread publishes something for another: new blocks and their state, `committedBlocks`,
   the handle table, the lock table, and the queues between marking threads in `mark.cpp`.
4. **ld has no `--wrap`.** With .NET's barriers, allocation and headers, nothing has to be wrapped. The Windows port does the same in its first step.
5. No assembler of ours is needed for the steps here. `link/alloc.S`, `barriers.S`, `bulk.cpp`, `patch.cpp` and `windows/` stay out.

## Step 1: as a library that .NET loads

No change to the build of ts-sharp is needed, so this shows quickly whether it works.

1. `src/TsSharp.Gc/darwin/os.h`, with the functions that `os.h` lists, from `linux/os.h`; and the choice in `os.h` (`__APPLE__`). What has to be different:
   - `reserve`: `MAP_NORESERVE` is accepted and ignored. No gap needed.
   - `release`: must read as zero afterwards. `MADV_DONTNEED` and `MADV_FREE` do **not** promise that on macOS. For the whole 16 KB pages inside: `mmap` again over them with `MAP_FIXED | MAP_PRIVATE | MAP_ANON`. For the parts at both ends: `memset`. If there is no whole page inside: only `memset`.
   - `futexWait`, `futexWake`: `os_sync_wait_on_address` and `os_sync_wake_by_address_any`/`_all` (macOS 14.4), or `__ulock_wait`/`__ulock_wake` before that.
   - `touch`: `__atomic_fetch_or(p, 0, __ATOMIC_RELAXED)` on a `uint32_t`. `useHugePages`: nothing.
   - `addressSpaceLimit`: `RLIMIT_AS` works; `physicalMemory`: `sysctl hw.memsize`; `residentMemory`: `task_info` with `MACH_TASK_BASIC_INFO`; `ru_maxrss` is in bytes, not KB.
   - `pthread_setname_np` takes only the name. `pthread_mutex_t` is fine for `Lock`.
2. `scripts/build_gc.py`: on macOS `clang++ -dynamiclib -arch arm64`, without `-march=x86-64-v3` (`-mcpu=apple-m1`), output `libtsgc.dylib`. Everything that only Linux has (`<linux/...>`, `SYS_...`, `/proc`) must be behind `os.h`; what is left elsewhere belongs there, too.
3. Then:

```sh
python3 scripts/build_gc.py
dotnet publish src/TsSharp.Cli        -c Release -r osx-arm64 -p:IlcStandaloneGCSupport=true -o out/lib
dotnet publish tests/TsSharp.GcStress -c Release -r osx-arm64 -p:IlcStandaloneGCSupport=true -o out/lib
export DOTNET_GCPath=$PWD/artifacts/gc/libtsgc.dylib
TSGC_STATS=1 out/lib/tssharp --version                 # must print lines that begin with "GC:"
out/lib/gcstress                                       # 142 tests, a few minutes: "0 failed"
TSGC_VERIFY=1 out/lib/gcstress
```

If the program does not load the library: it may have to be signed (`codesign -s - FILE`), and `DOTNET_GCPath` must be a full path.

4. Real work, with the same output as before: `python3 scripts/compare_builds.py --projects ~/ts-compare/src ~/ts-compare/tssharp/tssharp out/lib/tssharp` (its docstring has the options; `--only typescript6` first).
5. Time and memory: see "Measuring".

**Commit and push here.** This is the point at which we know whether it is worth going on.

## Step 2: inside the program

`-p:TsSharpGc=true -p:TsSharpGcBarriers=true -p:TsSharpGcHeaders=true` for `osx-arm64`: in `link/TsSharp.Gc.targets`, allow the system, compile with the flags of step 1 (no `alloc.S`, no `--wrap`), put our object files before .NET's libraries, and leave out `libstandalonegc-disabled.a`. `link/select.cpp` asks for a processor with AVX2: only on x64.
In the default of `src/TsSharp.Cli/TsSharp.Cli.csproj` change nothing yet.
Then the same tests as in step 1 without `DOTNET_GCPath`, and `gcstress` ten times with `TSGC_THREADS=4` and different `--seed`s, to look for point 3 above.

## Step 3, only if there is time

What costs most then: allocation that goes through .NET's helper, headers, or the barrier. Measure first (`TSGC_STATS=2`, Instruments). Our own allocation for ARM (`link/alloc.S` is 118 lines) comes before anything else.

## Measuring

In turns, on a quiet machine, with the power supply. For a first look, three runs each of tsc, the program of `~/ts-compare`, and the new one:

```sh
python3 scripts/bench_abba.py --projects ~/ts-compare/src typescript6 build parallel base=$HOME/ts-compare/tssharp/tssharp new=$PWD/out/lib/tssharp --rounds 5
```

Also `vscode-languageserver-node-ts7 build`, `type-fest noemit`, `react-hook-form-tests noemit`. On Linux, this mode took a third to a half of the memory of .NET's collector, at up to 10 % more time.

## Rules

- Work on `wip/gc-macos` only; small commits, pushed often. Never push `main`, no pull requests, no GitHub workflow files.
- The code for Linux and Windows must stay as it is: put what is different into `darwin/`. A change to a shared file has to be written down here, because those systems have to be tested again.
- When a step is done or stuck, write into this file what ran, what failed and the numbers.

## Results

### Step 1 (M4 Pro, macOS 27.2.1, .NET SDK 11.0.101)

- `darwin/os.h` and `build_gc.py` as planned. .NET loads `libtsgc.dylib` without a signature of its own making. The instructions of x64 that shared files name (`__builtin_ia32_pause`, `_rdtsc`,
  `_clflush`, `_mfence`) are macros in `darwin/os.h`, as in `windows/msvc.h`.
- `gcstress`: 142 tests, 0 failed; the same with `TSGC_VERIFY=1`.
- At first `weak.churn` failed (75 MB larger): malloc of macOS keeps large blocks that were freed, with their memory. The collector's lists grow and shrink with each collection, and left 304 MB there.
  Now lists from 256 KB on come from `mmap` (`resize` and `discard` in `darwin/os.h`).
- `compare_builds.py`: the same output for ts6, ts6-build, react-hook-form, vscode-languageserver, yjs, ky, type-fest. class-validator and zustand are not among the projects of `compare.py setup`, so they were not compared.
- Memory orders (point 3 above): those in `mark.cpp` (sharing work, end of marking, `inParallel`) and `heap.cpp` were reviewed on the Linux side. Nothing was found.

Time and memory: `bench_abba.py`, 5 rounds, so medians of 10 runs; power supply, load 2.1 at the start. Seconds of wall time / of all processors / MB at most.

| | tsc | .NET's collector | ours, as a library | ours against .NET's: time, processors, memory |
|---|---|---|---|---|
| TypeScript 6 `-b src` | 0.62 / 3.11 / 446 | 0.66 / 2.49 / 895 | 0.64 / 2.40 / 340 | -3.0 %, -3.7 %, -62 % |
| vscode-languageserver `-b` | 0.53 / 2.30 / 224 | 0.50 / 1.70 / 846 | 0.49 / 1.78 / 262 | -1.9 % (not certain), +4.9 %, -69 % |
| react-hook-form with tests | 0.29 / 1.46 / 377 | 0.28 / 1.17 / 581 | 0.28 / 1.29 / 412 | +2.8 %, +9.8 %, -29 % |
| type-fest | 5.02 / 21.93 / 5,766 | 3.85 / 14.45 / 5,913 | 4.11 / 18.27 / 4,531 | +6.6 %, +26 %, -24 % |

Why type-fest takes 26 % more processor time: its 18 collections all look at everything, 25.8 GB in all. With .NET's barriers, `TSGC_STICKY` is 0 by default (`interface.cpp`).

| type-fest, 3 rounds | .NET's | 2 threads | 4 | 6 | 8 | 10 | 14 (default) | 14, `TSGC_STICKY=1` |
|---|---|---|---|---|---|---|---|---|
| wall time, s | 3.79 | 5.86 | 4.79 | 4.42 | 4.25 | 4.15 | 4.07-4.13 | 4.17 |
| processors, s | 14.4 | 15.3 | 15.8 | 16.2 | 16.6 | 16.9 | 18.2-18.4 | 16.4 |

- The M4 Pro has 10 fast and 4 slow cores. 10 threads against 14, 5 rounds of `bench_abba.py`: 0.8 % more time [+0.5, +1.0], 7.2 % less of the processors. react-hook-form: 0.34, 0.30, 0.29, 0.28, 0.28 and
  0.28 s with 2, 4, 6, 8, 10 and 14 threads. Fewer threads are not faster, so the default stays.
- `sched_yield` in the wait loop of `mark.cpp` is not the cause: the whole process spends 0.5 s in the system, with 8 threads 0.4 s.
- `TSGC_STICKY=1`: 21 of 30 collections are partial, 10 % less of the processors, the same wall time. The default was not changed.

tldraw, Bluesky and VS Code are not among the projects of `bench_abba.py`, and were not measured.

### Step 2: inside the program

- `darwin/TsSharp.Gc.Darwin.targets`, imported by `link/TsSharp.Gc.targets`. Only with `-p:TsSharpGc=true -p:TsSharpGcBarriers=true -p:TsSharpGcHeaders=true`; other combinations are an error. `gcstress` also needs
  `-p:IlcStandaloneGCSupport=false`. No `alloc.S`, no wrapped functions, no change of ILC's object file. The default of the build is still .NET's collector.
- `gcstress` with `TSGC_THREADS=4` and the seeds 11 to 20: 142 tests, 0 failed, each time. With `TSGC_VERIFY=1`: 0 failed.
- `compare_builds.py`: the same output for ts6, ts6-build, react-hook-form, vscode-languageserver, yjs, ky, type-fest.

The large projects: `compare.py run --quick --only "cli/.*/default|editor"`, with the collector inside the program. **A first look only:** one to four rounds, and the load was 5.4 at the start. All results were the same.
Seconds of wall time / of all processors / MB at most.

| | rounds | tsc | .NET's collector | ours |
|---|---|---|---|---|
| vscode/noemit | 1 | 6.96 / 36.4 / 7,265 | 8.87 / 41.8 / 9,051 | 8.43 / 43.8 / 7,686 |
| vscode/emit | 1 | 8.64 / 54.5 / 10,650 | 10.04 / 53.8 / 9,551 | 9.94 / 57.7 / 8,718 |
| playwright/noemit | 3 | 0.38 / 2.1 / 626 | 0.37 / 1.6 / 863 | 0.42 / 2.2 / 651 |
| playwright/emit | 3 | 0.44 / 2.8 / 745 | 0.40 / 2.0 / 943 | 0.44 / 2.5 / 717 |
| typeorm/noemit | 3 | 0.38 / 2.5 / 475 | 0.36 / 1.9 / 632 | 0.38 / 2.1 / 429 |
| typeorm/emit | 1 | 1.22 / 8.9 / 820 | 0.85 / 5.9 / 1,035 | 0.94 / 6.6 / 638 |
| date-fns/noemit | 4 | 0.13 / 0.9 / 168 | 0.14 / 0.8 / 275 | 0.12 / 0.7 / 272 |
| date-fns/build | 2 | 0.37 / 2.5 / 424 | 0.39 / 2.1 / 759 | 0.43 / 2.3 / 436 |
| tldraw/noemit | 3 | 0.34 / 2.0 / 455 | 0.34 / 1.5 / 662 | 0.36 / 1.7 / 466 |
| tldraw/build | 1 | 1.11 / 7.1 / 772 | 1.18 / 6.0 / 2,387 | 1.23 / 6.5 / 573 |
| bluesky/noemit | 1 | 1.02 / 5.6 / 1,174 | 1.03 / 4.6 / 2,097 | 1.25 / 7.0 / 1,120 |
| bluesky/emit | 1 | 1.25 / 7.7 / 1,227 | 1.14 / 5.5 / 2,226 | 1.36 / 8.0 / 1,208 |
| trpc/noemit | 4 | 0.16 / 0.8 / 229 | 0.16 / 0.7 / 317 | 0.14 / 0.6 / 309 |
| trpc/emit | 4 | 0.17 / 0.9 / 244 | 0.17 / 0.8 / 334 | 0.16 / 0.8 / 320 |
| rxjs/noemit | 4 | 0.04 / 0.1 / 58 | 0.05 / 0.2 / 72 | 0.04 / 0.1 / 65 |
| rxjs/emit | 4 | 0.05 / 0.1 / 60 | 0.05 / 0.2 / 74 | 0.04 / 0.1 / 67 |
| sentry/build | 1 | 4.26 / 21.1 / 3,557 | 5.02 / 23.2 / 4,292 | 4.99 / 26.4 / 3,162 |
| type-fest/noemit | 1 | 5.06 / 22.7 / 6,251 | 3.86 / 14.4 / 5,957 | 4.24 / 18.4 / 4,520 |
| typescript6/compiler-noemit | 3 | 0.32 / 1.2 / 319 | 0.36 / 1.0 / 374 | 0.36 / 1.0 / 328 |
| typescript6/compiler-emit | 2 | 0.55 / 2.2 / 487 | 0.50 / 1.4 / 598 | 0.52 / 1.6 / 472 |
| typescript6/build | 2 | 0.65 / 3.1 / 396 | 0.68 / 2.4 / 869 | 0.68 / 2.4 / 338 |
| react-hook-form-tests/noemit | 4 | 0.30 / 1.5 / 377 | 0.29 / 1.2 / 577 | 0.29 / 1.3 / 412 |
| vscode-languageserver-node-ts7/build | 2 | 0.54 / 2.3 / 214 | 0.53 / 1.6 / 828 | 0.53 / 1.8 / 256 |
| yjs-ts7/noemit | 4 | 0.12 / 0.4 / 138 | 0.14 / 0.4 / 197 | 0.13 / 0.3 / 188 |
| ky/emit | 4 | 0.05 / 0.1 / 63 | 0.06 / 0.2 / 74 | 0.06 / 0.1 / 67 |

- Bluesky takes about 20 % longer than with .NET's collector (one round). Not looked at.
- The language server: vscode, typescript6 and vscode-languageserver-node-ts7 give the same answers as tsc. react-hook-form-tests ends with "StatisticsError: mean requires at least one data point", as it did with
  .NET's collector before this work.

**Changes to shared files, to be tested again on Linux and Windows:** `link/TsSharp.Gc.targets` (allows `osx-arm64`; the targets for Linux now ask for `linux-x64` instead of "not `win-x64`"),
`link/select.cpp` (no question about AVX2 on macOS), `os.h` (`List` calls `resize` and `discard`, which are `realloc` and `free` there; new `List::giveUp`; the choice of `darwin/os.h`),
`heap.cpp` (`endThread` calls `giveUp` for the list of runs), `scripts/build_gc.py` (flags for macOS; those for Linux are the same).

### When to collect: settings (D)

With `Tree` and `series` of `scripts/compare.py`, the programs in random order in each round, one round before to warm up. All results were the same. No default was changed.
Another program (`mediaanalysisd` of macOS) used about 3 of the 14 cores all the time, load 4 to 7; so compare the columns with each other, not with other tables.

- `net`: .NET's collector. `now`: ours, as it is built by default. `sticky`: `TSGC_STICKY=1`.
- `roomy`: `TSGC_FIRST_BUDGET_MB=576`, `TSGC_MIN_BUDGET_MB=256` (both doubled) and `TSGC_GROWTH=0.375` (1.5 times the default). `both`: `sticky` and `roomy`.
- `root`: the two budgets of `roomy`, and `TSGC_ROOT=15` in place of the growth. The square root is off by default (0); 15 is 1.5 times the 10 that GC.md speaks of.

Seconds of wall time / of all processors / MB at most:

| | rounds | tsc | net | now | sticky | roomy | both | root |
|---|---|---|---|---|---|---|---|---|
| bluesky noemit | 5 | 1.06 / 6.5 / 1,134 | 1.05 / 5.0 / 2,130 | 1.25 / 7.5 / 1,109 | 1.26 / 7.1 / 1,102 | 1.15 / 6.2 / 1,169 | 1.23 / 6.7 / 1,118 | 1.13 / 6.0 / 1,165 |
| playwright noemit | 5 | 0.39 / 2.2 / 634 | 0.37 / 1.8 / 869 | 0.41 / 2.3 / 649 | 0.42 / 2.3 / 650 | 0.38 / 2.0 / 699 | 0.38 / 2.0 / 699 | 0.36 / 1.7 / 703 |
| tldraw build | 5 | 1.13 / 7.4 / 823 | 1.22 / 6.6 / 2,432 | 1.21 / 7.1 / 571 | 1.21 / 7.1 / 572 | 1.17 / 6.8 / 658 | 1.16 / 6.6 / 659 | 1.17 / 6.7 / 659 |
| sentry build | 3 | 4.35 / 22.9 / 3,406 | 5.01 / 24.5 / 4,267 | 5.09 / 28.0 / 3,228 | 5.05 / 25.2 / 3,107 | 4.79 / 24.9 / 3,431 | 5.00 / 24.6 / 3,093 | 4.81 / 24.7 / 3,315 |
| vscode noemit | 3 | 6.87 / 34.9 / 7,300 | 9.33 / 43.1 / 9,177 | 8.30 / 43.9 / 7,626 | 8.32 / 39.9 / 7,719 | 7.99 / 40.3 / 8,347 | 8.15 / 39.3 / 7,573 | 8.49 / 45.2 / 7,577 |
| type-fest noemit | 3 | 4.98 / 21.3 / 5,929 | 3.85 / 14.4 / 5,936 | 4.09 / 18.5 / 4,524 | 4.11 / 16.6 / 4,505 | 3.79 / 15.1 / 4,826 | 4.09 / 16.6 / 4,589 | 3.91 / 15.9 / 4,619 |

Collections (partial ones), and how long all of them took, in one run each:

| | now | sticky | roomy | both | root |
|---|---|---|---|---|---|
| bluesky noemit | 13 (0), 201 ms | 19 (11), 170 ms | 6 (0), 105 ms | 14 (10), 138 ms | 5 (0), 87 ms |
| playwright noemit | 5 (0), 54 ms | 5 (0), 56 ms | 2 (0), 29 ms | 2 (0), 30 ms | 1 (0), 12 ms |
| tldraw build | 19 (0), 127 ms | 18 (0), 129 ms | 13 (0), 76 ms | 13 (0), 82 ms | 12 (0), 70 ms |
| sentry build | 25 (0), 757 ms | 40 (28), 574 ms | 16 (0), 505 ms | 36 (29), 515 ms | 15 (0), 494 ms |
| vscode noemit | 19 (0), 1136 ms | 34 (26), 856 ms | 12 (0), 906 ms | 29 (23), 849 ms | 14 (0), 1236 ms |
| type-fest noemit | 18 (0), 618 ms | 30 (21), 510 ms | 10 (0), 357 ms | 27 (21), 488 ms | 10 (0), 422 ms |

**Chosen: `roomy`**, for macOS only (`Budgets` in `darwin/os.h`). 3 to 8 % less time than with the settings of Linux, for 5 to 15 % more memory; it is still about what tsc needs, or less, on all of these but VS Code (14 % more).
A Mac allocates faster than the Linux machine that the settings were made on, so a collection has to wait for more garbage to be worth it.

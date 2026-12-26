# Benchmarks: tssharp vs tsgo 7.1.2

PLAN.md gates: **M1** "scanner/parser throughput benchmarked against tsgo"; **M7** "end-to-end type-check of large
projects within 1.5× of tsgo wall time".

**These are shared-cloud-VM numbers** (4 vCPU Intel Xeon @ 2.30 GHz, 15.7 GB, Linux 6.18 firecracker VM, Ubuntu
24.04; freshly booted, nothing else running; the script samples CPU use before every timed series and it stayed
below 1 %). Expect ±10 % run-to-run spread, and other ratios on another CPU: see below.

Status (2026-12-24, all parts merged). The headline table is `scripts/bench.py --suites e2e --diag-repeat 0`, alone on
the machine, on main 943576f: median of 5, type-fest median of 3. Later sections are older, each with its own commit, and
some were measured on another CPU.

| Gate | Status |
|---|---|
| M1: scan/parse/bind throughput benchmarked against tsgo | **Met.** Scan 0.4-0.6× tsgo's time (1.25× on the small JSX file), parse 0.8-1.2×, bind 0.5-1.3× (micro table). |
| M7: large projects within 1.5× of tsgo wall time | **Met on this VM, every project and mode.** Parallel (default): 0.70-1.16×. Single-threaded: 0.94-1.26×. |

**Part of this is memory traded for time.** tssharp does not collect before it has allocated 2 GB (lane 24F), so peak RSS is
1.0-1.2× on type-fest, 1.5-2.1× on the other projects and 3.2-5.7× on `-b` builds. Not a PLAN.md gate, but the weakest number
here. tsgo can make the same trade; against tsgo with a relaxed collector (medians of 5, parallel; 2026-12-23, CPU at 2.10 GHz):

| | tssharp | tsgo | tsgo GOGC=400 | tsgo GOGC=off |
|---|---:|---:|---:|---:|
| TS6 `-b src` | 2.28 s | 2.46 s | 2.21 s | 2.48 s |
| TS6 `src/compiler --noEmit` | 1.20 s | 1.27 s | 1.22 s | 1.15 s |
| react-hook-form-tests `--noEmit` | 1.06 s | 1.42 s | 1.42 s | 1.21 s |

### Headline: end to end (median of 5, type-fest of 3; wall and CPU in seconds, RSS in MB; ratio = tssharp / tsgo)

| Project | Case | Mode | tsgo wall | tssharp wall | ratio | tsgo CPU | tssharp CPU | ratio | tsgo RSS | tssharp RSS | ratio |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| type-fest | noemit | parallel | 19.69 | 21.78 | 1.11x | 67.69 | 73.42 | 1.08x | 6784 | 6633 | 0.98x |
| type-fest | noemit | single | 34.25 | 37.73 | 1.10x | 48.34 | 57.85 | 1.20x | 5268 | 6087 | 1.16x |
| type-fest | emit | parallel | 19.40 | 22.52 | 1.16x | 65.85 | 73.41 | 1.11x | 6563 | 6590 | 1.00x |
| type-fest | emit | single | 34.71 | 36.34 | 1.05x | 52.54 | 55.50 | 1.06x | 5538 | 6130 | 1.11x |
| typescript6 | compiler-noemit | parallel | 0.99 | 1.14 | 1.16x | 2.78 | 2.57 | 0.93x | 312 | 562 | 1.80x |
| typescript6 | compiler-noemit | single | 1.63 | 1.83 | 1.13x | 1.86 | 1.84 | 0.99x | 264 | 472 | 1.79x |
| typescript6 | compiler-emit | parallel | 1.76 | 1.88 | 1.07x | 4.55 | 4.13 | 0.91x | 484 | 891 | 1.84x |
| typescript6 | compiler-emit | single | 3.05 | 3.83 | 1.26x | 3.62 | 3.83 | 1.06x | 386 | 801 | 2.08x |
| typescript6 | build | parallel | 2.24 | 2.37 | 1.06x | 6.75 | 6.27 | 0.93x | 408 | 1387 | 3.40x |
| typescript6 | build | single | 4.11 | 4.53 | 1.10x | 4.89 | 4.53 | 0.93x | 360 | 1137 | 3.15x |
| react-hook-form-tests | noemit | parallel | 1.11 | 0.78 | 0.70x | 4.03 | 2.77 | 0.69x | 381 | 796 | 2.09x |
| react-hook-form-tests | noemit | single | 2.27 | 2.19 | 0.96x | 2.71 | 2.20 | 0.81x | 318 | 664 | 2.08x |
| react-hook-form-tests | emit | parallel | 1.34 | 1.03 | 0.77x | 4.84 | 3.62 | 0.75x | 483 | 918 | 1.90x |
| react-hook-form-tests | emit | single | 2.67 | 2.61 | 0.98x | 3.37 | 2.61 | 0.78x | 392 | 776 | 1.98x |
| vscode-languageserver-node-ts7 | client-noemit | parallel | 0.13 | 0.14 | 1.08x | 0.42 | 0.33 | 0.80x | 87 | 141 | 1.61x |
| vscode-languageserver-node-ts7 | client-noemit | single | 0.25 | 0.23 | 0.94x | 0.34 | 0.25 | 0.72x | 75 | 130 | 1.73x |
| vscode-languageserver-node-ts7 | build | parallel | 1.65 | 1.79 | 1.09x | 4.96 | 4.35 | 0.88x | 240 | 1277 | 5.33x |
| vscode-languageserver-node-ts7 | build | single | 2.66 | 3.17 | 1.19x | 3.41 | 3.18 | 0.93x | 197 | 1121 | 5.69x |
| yjs-ts7 | noemit | parallel | 0.36 | 0.34 | 0.93x | 1.08 | 0.78 | 0.72x | 137 | 254 | 1.85x |
| yjs-ts7 | noemit | single | 0.57 | 0.55 | 0.97x | 0.74 | 0.56 | 0.76x | 123 | 231 | 1.88x |
| yjs-ts7 | emit | parallel | 0.37 | 0.38 | 1.04x | 1.06 | 0.92 | 0.87x | 149 | 277 | 1.86x |
| yjs-ts7 | emit | single | 0.59 | 0.69 | 1.18x | 0.77 | 0.70 | 0.92x | 127 | 251 | 1.98x |
| ky | noemit | parallel | 0.08 | 0.09 | 1.10x | 0.17 | 0.15 | 0.87x | 52 | 81 | 1.54x |
| ky | noemit | single | 0.08 | 0.10 | 1.16x | 0.11 | 0.11 | 1.00x | 48 | 77 | 1.61x |
| ky | emit | parallel | 0.09 | 0.10 | 1.13x | 0.20 | 0.18 | 0.87x | 57 | 89 | 1.56x |
| ky | emit | single | 0.11 | 0.14 | 1.19x | 0.14 | 0.15 | 1.03x | 53 | 85 | 1.60x |

**The CPU matters.** The same table on 2026-12-23, on a VM with a 2.10 GHz Xeon, had 0.72-1.10× (parallel) and 0.91-1.16×
(single-threaded). To see whether the code or the CPU had changed, the build of 2026-12-23 before the language server ("old"), this
one ("new") and tsgo took turns on the 2.30 GHz machine. Ratio of paired runs, ± standard error:

| Project, case | Runs | new / old, wall | new / old, CPU | old / tsgo, wall | new / tsgo, wall |
|---|---:|---:|---:|---:|---:|
| TypeScript 6 `src/compiler --noEmit`, parallel | 20 | 0.94 ± 0.02 | 0.94 ± 0.02 | 1.10 ± 0.03 | 1.04 ± 0.04 |
| TypeScript 6 `src/compiler`, single | 10 | 1.08 ± 0.04 | 1.08 ± 0.04 | 1.08 ± 0.03 | 1.15 ± 0.04 |
| TypeScript 6 `-b src`, parallel | 12 | 1.01 ± 0.02 | 0.99 ± 0.02 | 1.01 ± 0.02 | 1.01 ± 0.02 |
| react-hook-form-tests `--noEmit`, parallel | 15 | 0.98 ± 0.03 | 0.99 ± 0.03 | 0.86 ± 0.04 | 0.82 ± 0.03 |
| type-fest `--noEmit`, parallel | 4 | 1.04 ± 0.03 | 1.11 ± 0.03 | 1.10 ± 0.03 | 1.14 ± 0.03 |

So most of the change is the CPU. type-fest pays about 10 % more CPU time for 13 % less memory (6.7 instead of 7.7 GB), since a core
may allocate at most 128 MB between collections (lane 36).

The VM's speed drifts by 15 % and more over an hour, so compare ratios, not seconds, between tables.

## How to reproduce

```
python3 scripts/bench.py --projects WORKDIR/src --out OUT --fetch   # first time: also clone + install the projects
python3 scripts/bench.py --projects WORKDIR/src --out OUT           # builds tsgo + tssharp (NativeAOT), runs everything
```

`scripts/bench.py` builds tsgo (`go -C external/TypeScript/tsc build ./cmd/tsc`, Go 1.27.0) and tssharp
(`dotnet publish src/TsSharp.Cli -c Release -r <host rid>`, NativeAOT, x86-64-v3 on x64), then:

- **micro**: `go test -bench '^Benchmark(Scan|Parse|Bind)$/^(checker|dom|Herebyfile|jsx)' -benchmem -count 5
  -benchtime 2s` in tsc/internal/{scanner,parser,binder} (Go has no scan benchmark; the script adds one through
  `go test -overlay`, nothing is written into external/) vs BenchmarkDotNet `--inProcess --warmupCount 3
  --iterationCount 20` on `ParseBenchmarks` (Parse, Scan) and `BindBenchmarks` (Bind), tsgo's BenchFixtures. Median
  ns/op; bytes/op from `-benchmem` and BenchmarkDotNet's MemoryDiagnoser (.NET does not count objects).
- **end to end**: per project case and mode, a fresh copy of the pristine tree per run (no .tsbuildinfo, nothing
  left over; the OS file cache is warm), one untimed warm-up, then `--repeat 5` timed runs with tsgo and tssharp
  interleaved; medians of wall time, user+sys CPU and peak RSS (wait4 on Unix, GetProcessTimes /
  GetProcessMemoryInfo on Windows). Phase times come from 3 separate `--extendedDiagnostics` runs (that flag adds
  work after the compile, two full GCs and the counts, which would distort wall time: +0.13 s on ky). Modes:
  `parallel` = the defaults (4 checkers, parallel parse), `single` = `--singleThreaded`.
- `--fetch` runs scripts/differential.py's clone + install steps (git, npm with `--ignore-scripts`; nothing from the
  projects is executed) into the parent of `--projects`, which must be named `src`.
- Output: `OUT/results.json` (every run) and `OUT/report.md`. `--only`, `--cases`, `--modes`, `--suites
  micro-go,micro-dotnet,e2e`, `--repeat`, `--tssharp <binary>` (e.g. to compare a variant build) select subsets.
- Shared machines: every run also records `foreign`, the CPU-seconds the rest of the machine used during it (Linux;
  the "other CPU" column of the report), and `--quiet-wait SECONDS` waits for an idle machine before each run. The
  same goes for scripts/bench_ab.py (A/B runs of build or GC variants), which also takes `--json`.

Projects (lane 22's differential set, pinned commits, see scripts/differential.py):

| Project | What | Cases (tsc arguments) |
|---|---|---|
| type-fest | .d.ts-heavy type-level tests, 68 M instantiations | noemit `-p .`; emit `-p . --noEmit false --declaration --rootDir . --outDir dist-bench` |
| typescript6 | TypeScript 6.0.3 sources | compiler-noemit `-p src/compiler --noEmit`; compiler-emit `-p src/compiler --emitDeclarationOnly false`; build `-b src` (13 projects, .d.ts) |
| react-hook-form-tests | React library + its JSX tests | `-p . --noEmit`; `-p . --noEmit false` |
| vscode-languageserver-node-ts7 | CommonJS monorepo | client-noemit `-p client/src/node/tsconfig.json --noEmit`; build `-b tsconfig.json --builders 1` |
| yjs-ts7 | JS + JSDoc, checkJs | `-p . --noEmit`; `-p . --noEmit false` |
| ky | small ESM package (start-up dominated) | `-p tsconfig.dist.json --noEmit`; `-p tsconfig.dist.json` |

## Micro (M1)

Median per operation; ratio = tssharp / tsgo (below 1 = tssharp faster).

| Benchmark | Fixture | tsgo | tssharp | ratio | tsgo B/op | tssharp B/op | ratio | tsgo allocs/op |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| Scan | checker.ts (3.1 MB) | 11.37 ms | 5.56 ms | 0.49x | 6.6 MB | 13.4 KB | - | 3115 |
| Scan | dom.generated.d.ts | 4.29 ms | 2.68 ms | 0.63x | 0 | 1.5 KB | - | 0 |
| Scan | jsxComplexSignature…tsx | 49.7 µs | 62.0 µs | 1.25x | 0 | 0 | - | 0 |
| Scan | Herebyfile.mjs | 0.14 ms | 54.3 µs | 0.38x | 123 KB | 0.4 KB | - | 136 |
| Parse | checker.ts | 61.30 ms | 74.68 ms | 1.22x | 20.2 MB | 25.0 MB | 1.24x | 51154 |
| Parse | dom.generated.d.ts | 23.29 ms | 22.94 ms | 0.98x | 7.4 MB | 9.4 MB | 1.28x | 17217 |
| Parse | jsxComplexSignature…tsx | 0.28 ms | 0.24 ms | 0.85x | 103 KB | 129 KB | 1.25x | 313 |
| Parse | Herebyfile.mjs | 1.16 ms | 0.89 ms | 0.77x | 307 KB | 398 KB | 1.29x | 1494 |
| Bind | checker.ts | 28.61 ms | 36.69 ms | 1.28x | 5.6 MB | 8.5 MB | 1.50x | 25776 |
| Bind | dom.generated.d.ts | 13.74 ms | 10.14 ms | 0.74x | 3.4 MB | 4.7 MB | 1.39x | 24455 |
| Bind | jsxComplexSignature…tsx | 0.18 ms | 0.14 ms | 0.75x | 54 KB | 74 KB | 1.37x | 357 |
| Bind | Herebyfile.mjs | 0.54 ms | 0.29 ms | 0.53x | 102 KB | 141 KB | 1.38x | 571 |

- The scanner allocates nothing per token (Go's allocates token value strings: 6.6 MB on checker.ts).
- Parse and bind allocate 1.25-1.5× Go's bytes for the same objects: every .NET object carries a 16-byte header
  (Go objects have none), and Go's parser allocates nodes from arenas. On checker.ts (one 3.1 MB file, ~26 MB of
  nodes) that shows as 1.2-1.3× time, probably GC (BenchmarkDotNet runs with Server GC, as the benchmark project
  is set; Go's benchmark includes its concurrent GC too).
- The BenchmarkDotNet job runs JIT code (Tiered PGO); the CLI is NativeAOT.

## End to end (M7): Workstation GC (phase 1)

The defaults before lane 24A (Workstation GC). For the current default (Server GC, DATAS off) see
["Lane 24A: GC configuration"](#lane-24a-gc-configuration) below.

Median of 5 cold runs; wall and CPU (user+sys) in seconds, peak RSS in MB; ratio = tssharp / tsgo.

| Project | Case | Mode | tsgo wall | tssharp wall | ratio | tsgo CPU | tssharp CPU | ratio | tsgo RSS | tssharp RSS |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| type-fest | noemit | parallel | 26.01 | 54.55 | **2.10x** | 87.9 | 101.4 | 1.15x | 6262 | 5554 |
| type-fest | noemit | single | 39.97 | 70.64 | **1.77x** | 54.6 | 72.8 | 1.33x | 5425 | 4851 |
| type-fest | emit | parallel | 25.36 | 55.85 | **2.20x** | 86.4 | 103.3 | 1.20x | 6347 | 5555 |
| type-fest | emit | single | 40.40 | 69.46 | **1.72x** | 54.5 | 71.3 | 1.31x | 5185 | 4851 |
| typescript6 | compiler-noemit | parallel | 1.51 | 3.55 | **2.36x** | 4.4 | 6.3 | 1.43x | 314 | 447 |
| typescript6 | compiler-noemit | single | 2.74 | 5.12 | **1.87x** | 3.0 | 5.3 | 1.74x | 253 | 397 |
| typescript6 | compiler-emit | parallel | 2.73 | 5.18 | **1.90x** | 7.4 | 9.2 | 1.24x | 487 | 620 |
| typescript6 | compiler-emit | single | 4.64 | 7.13 | **1.54x** | 5.3 | 7.6 | 1.44x | 411 | 556 |
| typescript6 | build | parallel | 2.89 | 6.94 | **2.40x** | 9.3 | 12.7 | 1.36x | 420 | 639 |
| typescript6 | build | single | 5.08 | 8.58 | **1.69x** | 5.8 | 8.8 | 1.51x | 358 | 516 |
| react-hook-form-tests | noemit | parallel | 1.51 | 3.60 | **2.39x** | 5.7 | 6.9 | 1.22x | 390 | 476 |
| react-hook-form-tests | noemit | single | 3.01 | 5.01 | **1.66x** | 3.6 | 5.1 | 1.44x | 304 | 415 |
| react-hook-form-tests | emit | parallel | 1.73 | 4.11 | **2.38x** | 6.3 | 8.2 | 1.30x | 460 | 527 |
| react-hook-form-tests | emit | single | 3.39 | 5.96 | **1.76x** | 4.2 | 6.2 | 1.49x | 383 | 455 |
| vscode-languageserver-node-ts7 | client-noemit | parallel | 0.21 | 0.25 | **1.19x** | 0.7 | 0.6 | 0.87x | 88 | 131 |
| vscode-languageserver-node-ts7 | client-noemit | single | 0.30 | 0.41 | **1.35x** | 0.4 | 0.4 | 1.09x | 78 | 119 |
| vscode-languageserver-node-ts7 | build | parallel | 2.21 | 4.57 | **2.07x** | 6.4 | 8.0 | 1.26x | 235 | 409 |
| vscode-languageserver-node-ts7 | build | single | 3.62 | 6.39 | **1.76x** | 4.4 | 6.5 | 1.50x | 197 | 473 |
| yjs-ts7 | noemit | parallel | 0.52 | 1.04 | **2.01x** | 1.5 | 1.8 | 1.20x | 135 | 292 |
| yjs-ts7 | noemit | single | 0.69 | 1.10 | **1.60x** | 0.8 | 1.1 | 1.28x | 121 | 215 |
| yjs-ts7 | emit | parallel | 0.55 | 1.17 | **2.14x** | 1.6 | 2.0 | 1.22x | 149 | 292 |
| yjs-ts7 | emit | single | 0.80 | 1.44 | **1.80x** | 1.0 | 1.4 | 1.46x | 132 | 232 |
| ky | noemit | parallel | 0.12 | 0.14 | **1.22x** | 0.2 | 0.2 | 0.89x | 51 | 65 |
| ky | noemit | single | 0.13 | 0.16 | **1.21x** | 0.2 | 0.2 | 0.91x | 47 | 64 |
| ky | emit | parallel | 0.14 | 0.16 | **1.21x** | 0.3 | 0.3 | 0.88x | 56 | 74 |
| ky | emit | single | 0.18 | 0.21 | **1.15x** | 0.2 | 0.2 | 1.03x | 52 | 71 |

Read across the modes: **in parallel mode tssharp's CPU is only 1.15-1.4× tsgo's but its wall time is 2.1-2.4×**:
tsgo keeps 3.4 of the 4 cores busy on type-fest (87.9 CPU-s in 26 s), tssharp 1.9 (101 CPU-s in 54.6 s). Single-
threaded the wall ratio is 1.5-1.9×, the CPU ratio 1.3-1.75×. Exit codes matched on every run (2 = the projects'
own type errors, as in the differential run). Peak RSS is 1.2-2× tsgo's except on type-fest, where it is 10 % lower.

### Phase split (--extendedDiagnostics, median of 3, seconds, tsgo / tssharp)

| Project | Case | Mode | Parse | Bind | Check | Emit | Total | check's share of the extra time |
|---|---|---|---:|---:|---:|---:|---:|---:|
| type-fest | noemit | parallel | 0.22 / 0.20 | 0.06 / 0.19 | 22.61 / 52.79 | - | 22.97 / 53.26 | 100% |
| type-fest | noemit | single | 0.31 / 0.41 | 0.07 / 0.28 | 41.68 / 72.31 | - | 42.16 / 73.14 | 99% |
| type-fest | emit | parallel | 0.23 / 0.20 | 0.06 / 0.17 | 22.10 / 53.39 | 0.14 / 0.22 | 22.55 / 54.06 | 99% |
| type-fest | emit | single | 0.33 / 0.36 | 0.10 / 0.26 | 46.64 / 81.19 | 0.61 / 0.70 | 47.70 / 82.41 | 100% |
| typescript6 | compiler-noemit | parallel | 0.22 / 0.17 | 0.00 / 0.00 | 1.21 / 3.20 | 0.01 / 0.01 | 1.64 / 3.96 | 86% |
| typescript6 | compiler-noemit | single | 0.31 / 0.35 | 0.00 / 0.00 | 1.91 / 3.92 | 0.01 / 0.01 | 2.53 / 4.87 | 86% |
| typescript6 | compiler-emit | parallel | 0.21 / 0.17 | 0.00 / 0.00 | 1.15 / 2.67 | 1.33 / 1.73 | 2.76 / 4.99 | 68% |
| typescript6 | compiler-emit | single | 0.29 / 0.40 | 0.00 / 0.00 | 1.97 / 3.75 | 2.26 / 3.17 | 4.65 / 7.54 | 62% |
| typescript6 | build | parallel | 0.55 / 0.56 | 0.00 / 0.00 | 2.19 / 5.58 | 0.42 / 1.04 | 3.44 / 9.44 | 57% |
| typescript6 | build | single | 0.60 / 0.64 | 0.00 / 0.00 | 3.53 / 6.21 | 0.70 / 0.91 | 5.70 / 11.16 | 49% |
| react-hook-form-tests | noemit | parallel | 0.17 / 0.17 | 0.08 / 0.05 | 1.19 / 3.18 | - | 1.44 / 3.42 | 100% |
| react-hook-form-tests | noemit | single | 0.24 / 0.35 | 0.10 / 0.12 | 2.46 / 4.45 | - | 2.81 / 4.90 | 95% |
| react-hook-form-tests | emit | parallel | 0.18 / 0.17 | 0.08 / 0.05 | 1.25 / 3.40 | 0.28 / 0.40 | 1.78 / 4.06 | 94% |
| react-hook-form-tests | emit | single | 0.27 / 0.40 | 0.09 / 0.12 | 2.64 / 4.68 | 0.66 / 0.98 | 3.67 / 6.19 | 81% |
| vscode-languageserver-node-ts7 | build | parallel | 0.15 / 0.15 | 0.00 / 0.00 | 1.28 / 1.64 | 0.47 / 0.69 | (see note) | - |
| yjs-ts7 | noemit | parallel | 0.07 / 0.09 | 0.03 / 0.02 | 0.36 / 0.87 | - | 0.46 / 0.99 | 97% |
| yjs-ts7 | emit | single | 0.11 / 0.12 | 0.03 / 0.05 | 0.58 / 1.21 | 0.09 / 0.46 | 0.80 / 1.85 | 60% |

(`-b` prints the sum of per-project phase times; its "Aggregate Total time" is the time since process start, so with
`--extendedDiagnostics` it includes the two forced GCs per project that the statistics do: see "Lane 24C" below, which
also shows the `-b` phase sums here are skewed by those GCs. yjs's single-threaded emit, 0.09 s vs 0.46 s, is the one
emit outlier.)

**The gap is in the checker**: 86-100 % of tssharp's extra time on every `--noEmit` run, 50-70 % where emit is
heavy (TypeScript 6). Parse is at parity in parallel mode and 1.1-1.5× single-threaded; bind is small everywhere
(type-fest's 0.19 s vs 0.06 s is the largest); emit is 1.0-1.4× except `-b src`'s parallel .d.ts emit (2.5×).

## Lane 24A: GC configuration

**Decision: the CLI is published with Server GC and DATAS off** (src/TsSharp.Cli/TsSharp.Cli.csproj:
`<ServerGarbageCollection>true</ServerGarbageCollection>`, `<GarbageCollectionAdaptationMode>0</GarbageCollectionAdaptationMode>`).
That means one GC heap and one GC thread per core, with fixed heaps, and background (concurrent) gen2 as before. The
other knobs stay at their defaults. Compared with the old Workstation default, in the same series on the same
machine: parallel wall time is down 40-57 % on mid-size projects (TypeScript 6 `-p src/compiler` 3.00 → 1.72 s,
react-hook-form-tests 3.03 → 1.30 s, yjs 1.20 → 0.59 s, TypeScript 6 `-b src` 7.09 → 4.27 s), single-threaded runs
are down 15-20 %, and small projects are unchanged (ky 0.11 s, the vscode-languageserver client 0.19-0.20 s). Peak RSS
on mid-size projects is up about 1.5× (react-hook-form-tests 476 → 732 MB, tsgo 393 MB). On type-fest it is 6.2 GB,
below tsgo's 6.4 GB.

**Measurement conditions.** The machine was the same 4-vCPU VM, shared with lane 24B. All numbers in this section,
and the end-to-end table below, were measured **exclusively**, except two that are marked shared-machine: each series ran under a machine-wide lock that kept
every other build, test and benchmark off the machine. `other CPU` (new: CPU-seconds the rest of the machine used
during a run) stayed at 0.0-0.3 CPU-s per run on the mid-size projects and 1-3 CPU-s per 20-50 s type-fest run.
An earlier round of A/B series overlapped 24B's builds and benchmarks (type-fest Server GC runs spread from 33 s to
60 s). It was discarded and re-run under the lock. The VM itself got faster during the day: tsgo needed 26 s for
type-fest in phase 1 and 19.8-25 s here. **Compare ratios to tsgo from the same series, not absolute times across
tables.**

### Which settings NativeAOT honours, and how they were verified

| Setting | Baked in at publish (csproj) | Environment (`DOTNET_…`, hex values) | Verified by |
|---|---|---|---|
| Server GC | `ServerGarbageCollection` (→ `System.GC.Server`) | **not read** (`DOTNET_gcServer` is ignored) | `GCSettings.IsServerGC` in a NativeAOT probe; 4 `.NET Server GC` threads in `/proc/<pid>/task/*/comm` of tssharp |
| DATAS (dynamic adaptation) | `GarbageCollectionAdaptationMode` (→ `System.GC.DynamicAdaptationMode`) | `GCDynamicAdaptationMode` | `GC.GetConfigurationVariables()` in the probe; effect on start-up time and RSS |
| Concurrent (background) GC | `ConcurrentGarbageCollection` | `gcConcurrent` | probe config dump; tssharp has no `.NET BGC` threads with it off |
| Heap count | `RuntimeHostConfigurationOption` `System.GC.HeapCount` | `GCHeapCount` | probe; thread count. It is capped at the core count (8 on 4 cores gives 4), and setting it also turns DATAS off |
| Heap affinity mask | `System.GC.HeapAffinitizeMask` | `GCHeapAffinitizeMask` | probe config dump |
| Conserve memory | `System.GC.ConserveMemory` | `GCConserveMemory` | probe config dump |
| RetainVM | `RetainVMGarbageCollection` | `GCRetainVM` | probe config dump |
| gen0 budget cap | `System.GC.Gen0MaxBudget` (decimal) | `GCGen0MaxBudget` (case-sensitive: `GCgen0MaxBudget` is ignored) | probe config dump; RSS falls with it |
| gen0 budget (minimum) | **not honoured**: `System.GC.Gen0Size` is accepted but has no effect | `GCgen0size` | GC counts of an allocation probe (30 gen0 GCs by default, 17 with the variable at 256 MB, 30 with the baked option) |

Environment variables override the baked values (checked in the probe), so `DOTNET_GCDynamicAdaptationMode=1` or
`DOTNET_GCgen0size=…` still work for experiments on the published binary. One thing specific to this VM: the bash
cgroup has a 13.4 GiB memory limit, so the GC sets a 10 GiB heap hard limit (`GCHeapHardLimit` in the dump). That is
far above type-fest's 6.2 GB.

### Experiments (A/B, interleaved, exclusive machine)

`scripts/bench_ab.py`, Server GC build with the variants set through the environment. Each cell gives the median
wall time in seconds, the ratio to tsgo in the same series, and the median peak RSS in MB. The run count is in
brackets. Variants:

- **ws**: Workstation, the old default.
- **svr**: Server GC, DATAS on (the .NET default for Server GC).
- **svr-nc**: as svr, non-concurrent.
- **nd**: Server GC, DATAS off (**chosen**).
- **nd-nc**: nd, non-concurrent.
- **nd-b64**: nd with a 64 MB gen0 budget per heap (`GCGen0MaxBudget`).

| Run | ws | svr | svr-nc | **nd** | nd-nc | nd-b64 | tsgo |
|---|---:|---:|---:|---:|---:|---:|---:|
| ky parallel [9] | 0.11 (1.13×) / 65 | 0.15 (1.56×) / 66 | 0.15 (1.54×) / 66 | **0.11 (1.08×) / 70** | 0.10 (1.07×) / 71 | - | 0.10 / 51 |
| ky single [9] | 0.13 (1.24×) / 64 | 0.17 (1.57×) / 62 | 0.18 (1.62×) / 62 | **0.13 (1.23×) / 66** | 0.13 (1.21×) / 66 | - | 0.11 / 47 |
| vscode-languageserver client parallel [9] | 0.20 (1.19×) / 130 | 0.27 (1.64×) / 119 | 0.23 (1.41×) / 138 | **0.19 (1.17×) / 131** | 0.17 (1.06×) / 142 | - | 0.16 / 87 |
| yjs-ts7 parallel [5] | 1.20 (2.19×) / 292 | 0.69 (1.25×) / 203 | - | **0.59 (1.07×) / 315** | 0.59 (1.07×) / 315 | 0.72 (1.31×) / 291 | 0.55 / 132 |
| TypeScript 6 `-p src/compiler` parallel [5] | 3.00 (2.57×) / 452 | 1.88 (1.61×) / 487 | 1.78 (1.52×) / 532 | **1.72 (1.48×) / 740** | 1.57 (1.35×) / 731 | - | 1.17 / 308 |
| TypeScript 6 `-p src/compiler` single [3] | 4.21 (1.90×) / 466 | 3.51 (1.59×) / 410 | - | **3.38 (1.53×) / 721** | 3.28 (1.48×) / 738 | 3.17 (1.43×) / 502 | 2.21 / 260 |
| react-hook-form-tests parallel [5] | 3.03 (2.52×) / 476 | 1.60 (1.34×) / 559 | 1.50 (1.25×) / 580 | **1.30 (1.08×) / 732** | 1.52 (1.26×) / 780 | - | 1.20 / 393 |
| react-hook-form-tests parallel [5] | - | - | - | **1.79 (1.11×) / 749** | 1.86 (1.16×) / 798 | 1.94 (1.21×) / 579 | 1.61 / 390 |
| react-hook-form-tests single [3] | 4.57 (1.58×) / 415 | 3.95 (1.36×) / 481 | - | **3.83 (1.32×) / 808** | 3.71 (1.28×) / 807 | 3.61 (1.25×) / 542 | 2.89 / 304 |
| TypeScript 6 `-b` parallel [3] | 7.09 (2.36×) / 639 | 4.92 (1.64×) / 801 | - | **4.27 (1.42×) / 1075** | 4.03 (1.34×) / 1043 | 4.47 (1.49×) / 646 | 3.00 / 344 |
| vscode-languageserver `-b` parallel [3] | 4.26 (1.98×) / 379 | 3.22 (1.49×) / 388 | - | **3.01 (1.40×) / 938** | 2.78 (1.29×) / 800 | 3.01 (1.40×) / 534 | 2.15 / 224 |
| type-fest parallel [3] | - | 26.26 (1.32×) / 5698 | - | **26.43 (1.33×) / 6225** | 26.53 (1.34×) / 6200 | 25.44 (1.28×) / 5706 | 19.82 / 6408 |
| type-fest single [2] | - | 51.21 (1.39×) / 5056 | - | **50.38 (1.37×) / 5961** | 51.03 (1.39×) / 5843 | - | 36.83 / 5340 |

The gen0 budget, DATAS off (same conditions):

| Run | nd (default budget) | b32 | b64 | b128 | nd, `GCgen0size` 24 MB | nd, `GCgen0size` 128 MB | nd-nc, `GCgen0size` 128 MB | tsgo |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| react-hook-form-tests parallel [5] | **1.66 (1.12×) / 742** | 2.23 (1.51×) / 479 | 1.80 (1.22×) / 579 | 1.75 (1.18×) / 778 | - | - | - | 1.47 / 395 |
| TypeScript 6 `-p src/compiler` parallel [5] | **1.81 (1.36×) / 736** | 2.06 (1.55×) / 493 | 1.98 (1.48×) / 572 | 1.68 (1.26×) / 610 | - | - | - | 1.33 / 309 |
| react-hook-form-tests parallel [5] | **1.46 (1.08×) / 727** | - | - | - | 1.46 (1.08×) / 815 | 1.38 (1.02×) / 830 | 1.44 (1.06×) / 757 | 1.35 / 391 |
| TypeScript 6 `-p src/compiler` parallel [5] | **1.99 (1.46×) / 732** | - | - | - | 1.91 (1.40×) / 639 | 1.86 (1.37×) / 628 | 1.72 (1.26×) / 635 | 1.36 / 307 |

What the numbers say:

- **DATAS costs start-up.** It starts with one heap and a small gen0 budget and grows from there. Small projects pay
  0.04-0.07 s for that (ky 0.11 → 0.15 s, the vscode-languageserver client 0.19 → 0.27 s), which is over the
  +0.05 s limit. Mid-size projects pay 10-20 % of wall time (TypeScript 6 1.72 → 1.88 s, react-hook-form-tests
  1.30 → 1.60 s, yjs 0.59 → 0.69 s, `-b src` 4.27 → 4.92 s). A 64 MB `GCgen0size` floor brings ky down to 0.16 s
  (shared-machine series), but the floor can only be set through the environment, and DATAS was slower on every
  mid-size run anyway. In return DATAS saves memory: RSS stays near Workstation's.
- **DATAS off is the fastest or within noise of the fastest everywhere**, and it adds nothing to start-up. Its cost is
  memory. This VM reports a 260 MB L3 cache, so Server GC's gen0 budget sits at its 200 MB-per-heap maximum: 4 heaps
  × 200 MB. That is +250-450 MB on mid-size projects (react-hook-form-tests 732 MB, `-b src` 1075 MB) and +0.5 GB on
  type-fest, which is still under tsgo. On machines with a normal 16-36 MB cache the starting budget is smaller, but
  it grows towards the same maximum: an `nd` run with `GCgen0size` forced to 24 MB (the starting budget a ~30 MB L3
  gives) was as fast as the default.
- **Capping the gen0 budget trades wall time for RSS almost linearly.** b128 roughly matches the default (TypeScript 6
  faster, react-hook-form-tests 5 % slower). b64 saves 150-430 MB but is 8-20 % slower in parallel mode (yjs
  +22 %); it is 3-6 % faster single-threaded and on type-fest parallel. b32 is 15-35 % slower. A higher floor (`GCgen0size` 128 MB, environment only) was 5-7 % faster than the default in one series, which is within the spread between series. Not adopted: the
  default is fastest across sizes and the RSS stays below tsgo's on the large project. `GCGen0MaxBudget` is the knob
  to use if a machine with many cores turns out to use too much memory (total gen0 ≈ heaps × budget).
- **Non-concurrent GC (nd-nc) is mixed**: 3-9 % faster on TypeScript 6 (`-p` and `-b`), the vscode-languageserver
  `-b`, and the single-threaded mid-size runs; 4-17 % slower on react-hook-form-tests in parallel mode; neutral on
  type-fest, yjs and ky. On this 4-core VM the background-GC threads compete with 4 checkers for 4 cores. On the
  10-16-core dedicated machines they have spare cores, which is what lets Go's concurrent marker cost tsgo so little
  wall time. So concurrent GC stays on. Re-measure there.
- **Heap count**: 2 heaps on 4 cores (`GCHeapCount=2`) was 20-35 % slower than 4 heaps on TypeScript 6 (shared-machine series), and
  `--singleThreaded` with 1 heap is as slow as Workstation (phase 1). The default of one heap per core is kept. It is
  not capped at the checker count: parse, emit and `-b --builders` use more threads, and the cap could only be
  checked on a machine with more than 4 cores.
- `GCConserveMemory` and `GCRetainVM` were checked to take effect but not timed. ConserveMemory only changes when gen2
  compacts, and type-fest's peak RSS is already under tsgo's. RetainVM keeps freed regions mapped, which a
  short-lived batch process does not need.
- **No size-dependent setting.** GC mode, heap count and DATAS are fixed when the runtime starts, before `Main`. A
  per-project choice would mean re-executing the process with a different environment after reading the tsconfig,
  for a gain of at most 0.04 s that DATAS off already removes. Not worth it.

### End to end with the chosen setting (current default)

This is a full `scripts/bench.py --suites e2e --repeat 5 --diag-repeat 1` run with the Server GC, DATAS-off build
against tsgo 7.1.2, on compiler sources as on main 3ad0d03 (this branch changes only the csproj and the scripts). It
ran on an **exclusive machine**: seven series, each under the lock (ky + yjs + vscode-languageserver,
react-hook-form-tests, TypeScript 6, and type-fest one case and mode at a time). Medians of 5 cold runs: wall and CPU
in seconds, peak RSS in MB, ratio = tssharp / tsgo. "Workstation ratio" is the wall ratio from the phase-1 table
above. It was a different series on a slower day of the VM, so compare ratios only. "Other CPU" is the larger of the
two tools' median CPU-seconds used by the rest of the machine per run.

| Project | Case | Mode | tsgo wall | tssharp wall | ratio | Workstation ratio (phase 1) | tsgo CPU | tssharp CPU | ratio | tsgo RSS | tssharp RSS | ratio | other CPU |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| type-fest | noemit | parallel | 24.85 | 32.54 | **1.31x** | 2.10x | 83.9 | 95.7 | 1.14x | 6122 | 6226 | 1.02x | 1.5 |
| type-fest | noemit | single | 40.64 | 58.12 | **1.43x** | 1.77x | 55.1 | 79.5 | 1.44x | 5276 | 5889 | 1.12x | 1.4 |
| type-fest | emit | parallel | 23.28 | 29.00 | **1.25x** | 2.20x | 77.7 | 85.9 | 1.11x | 6353 | 6223 | 0.98x | 1.5 |
| type-fest | emit | single | 36.80 | 51.88 | **1.41x** | 1.72x | 50.0 | 73.5 | 1.47x | 5464 | 5893 | 1.08x | 2.1 |
| typescript6 | compiler-noemit | parallel | 1.18 | 1.82 | **1.55x** | 2.36x | 3.3 | 4.6 | 1.37x | 310 | 733 | 2.37x | 0.1 |
| typescript6 | compiler-noemit | single | 2.07 | 3.14 | **1.51x** | 1.87x | 2.3 | 3.9 | 1.71x | 256 | 723 | 2.82x | 0.1 |
| typescript6 | compiler-emit | parallel | 2.08 | 2.69 | **1.29x** | 1.90x | 5.5 | 6.1 | 1.12x | 471 | 891 | 1.89x | 0.2 |
| typescript6 | compiler-emit | single | 3.75 | 5.00 | **1.34x** | 1.54x | 4.4 | 6.1 | 1.39x | 404 | 827 | 2.05x | 0.2 |
| typescript6 | build | parallel | 2.31 | 3.59 | **1.55x** | 2.40x | 7.2 | 9.3 | 1.29x | 420 | 1046 | 2.49x | 0.2 |
| typescript6 | build | single | 4.84 | 7.18 | **1.48x** | 1.69x | 5.6 | 9.2 | 1.64x | 379 | 1011 | 2.67x | 0.3 |
| react-hook-form-tests | noemit | parallel | 1.25 | 1.41 | **1.13x** | 2.39x | 4.4 | 4.5 | 1.02x | 390 | 746 | 1.91x | 0.1 |
| react-hook-form-tests | noemit | single | 2.58 | 3.38 | **1.31x** | 1.66x | 3.0 | 4.1 | 1.36x | 310 | 806 | 2.60x | 0.1 |
| react-hook-form-tests | emit | parallel | 1.61 | 1.69 | **1.05x** | 2.38x | 5.8 | 5.6 | 0.97x | 455 | 882 | 1.94x | 0.1 |
| react-hook-form-tests | emit | single | 3.13 | 4.16 | **1.33x** | 1.76x | 3.6 | 5.2 | 1.43x | 391 | 818 | 2.09x | 0.2 |
| vscode-languageserver-node-ts7 | client-noemit | parallel | 0.23 | 0.24 | **1.03x** | 1.19x | 0.7 | 0.5 | 0.72x | 88 | 130 | 1.48x | 0.0 |
| vscode-languageserver-node-ts7 | client-noemit | single | 0.33 | 0.41 | **1.23x** | 1.35x | 0.4 | 0.4 | 1.05x | 77 | 119 | 1.55x | 0.0 |
| vscode-languageserver-node-ts7 | build | parallel | 2.17 | 3.05 | **1.41x** | 2.07x | 6.4 | 7.8 | 1.21x | 240 | 937 | 3.91x | 0.2 |
| vscode-languageserver-node-ts7 | build | single | 3.71 | 4.96 | **1.34x** | 1.76x | 4.5 | 5.7 | 1.27x | 200 | 638 | 3.18x | 0.3 |
| yjs-ts7 | noemit | parallel | 0.51 | 0.64 | **1.26x** | 2.01x | 1.5 | 1.5 | 1.02x | 134 | 311 | 2.33x | 0.0 |
| yjs-ts7 | noemit | single | 0.71 | 1.03 | **1.44x** | 1.60x | 0.8 | 1.3 | 1.53x | 120 | 310 | 2.58x | 0.1 |
| yjs-ts7 | emit | parallel | 0.52 | 0.64 | **1.24x** | 2.14x | 1.5 | 1.4 | 0.95x | 143 | 315 | 2.21x | 0.1 |
| yjs-ts7 | emit | single | 0.73 | 1.00 | **1.37x** | 1.80x | 0.9 | 1.3 | 1.36x | 130 | 311 | 2.39x | 0.1 |
| ky | noemit | parallel | 0.10 | 0.12 | **1.12x** | 1.22x | 0.2 | 0.2 | 0.84x | 52 | 70 | 1.36x | 0.0 |
| ky | noemit | single | 0.12 | 0.13 | **1.11x** | 1.21x | 0.1 | 0.1 | 0.87x | 47 | 66 | 1.41x | 0.0 |
| ky | emit | parallel | 0.11 | 0.12 | **1.11x** | 1.21x | 0.2 | 0.2 | 0.82x | 56 | 79 | 1.41x | 0.0 |
| ky | emit | single | 0.14 | 0.16 | **1.16x** | 1.15x | 0.2 | 0.2 | 0.95x | 52 | 74 | 1.41x | 0.0 |

- **Large projects: type-fest is at 1.25-1.31× tsgo in the default parallel mode** (2.10-2.20× with Workstation) and
  1.41-1.43× single-threaded. TypeScript 6 `-b src` and `-p src/compiler --noEmit` are at 1.55×. They are the
  remaining M7 misses in parallel mode: the declaration-diagnostics path (lane C) and checker constant factors
  (lanes B and D).
- Mid-size projects in parallel mode: react-hook-form-tests 1.05-1.13×, TypeScript 6 full emit 1.29×, yjs 1.24-1.26×,
  the vscode-languageserver `-b` 1.41×. Single-threaded runs are 1.31-1.51×. GC is no longer the main cost of
  parallel mode: tssharp's CPU is 0.95-1.37× tsgo's there, about what its wall-time ratio is.
- Small projects are unchanged from phase 1: ky 0.12-0.16 s (1.11-1.16×), the vscode-languageserver client 0.24 s
  (1.03×).
- **Peak RSS**: type-fest 6.2 GB in parallel mode (tsgo 6.1-6.4 GB) and 5.9 GB single-threaded (tsgo 5.3-5.5 GB).
  Mid-size projects use 1.9-2.8× tsgo's memory (TypeScript 6 0.7-1.0 GB, react-hook-form-tests 0.75-0.9 GB), and
  the vscode-languageserver `-b` uses 0.64-0.94 GB (3-4×). That is the price of DATAS off, plus Server GC's 200 MB
  gen0 budget per heap on this VM's 260 MB L3. Check it on the dedicated machines, where it scales with the core
  count. If it needs bounding, `System.GC.Gen0MaxBudget` 128 MB cost nothing in the A/B series above, and 64 MB cost
  8-20 % in parallel mode.
- Exit codes matched on every run.

### What was checked with the chosen setting

On the published NativeAOT binary:

- Thread names: 4 `.NET Server GC` + 4 `.NET BGC` threads in the default, `--singleThreaded` and
  `-b src --builders 2` runs. The ILC response file has `--runtimeknob:System.GC.Server=true` and
  `--runtimeknob:System.GC.DynamicAdaptationMode=0`.
- Output identical to the Workstation build (stdout, exit code, and the md5 of every file written) for:
  - TypeScript 6 `-b src --builders 2`, and `-b src --builders 4 --singleThreaded` (1217 files);
  - vscode-languageserver `-b --builders 1`;
  - react-hook-form-tests with emit;
  - yjs `--singleThreaded`;
  - type-fest.
- Watch mode (`-w` on ky): 0 errors. Appending a type error to source/index.ts is picked up (2 errors). Removing it
  is picked up again (0 errors). SIGINT ends the process with 130.

On the JIT build: the execute baselines still pass 367/301/42/65, and `dotnet test` gives 10,120 passed and 15
skipped. Neither runs the NativeAOT CLI, so they only show that the csproj change broke nothing else.

## Where the time goes

Profiles of the NativeAOT binary with Linux `perf` (`perf record -g`, frame pointers; symbols from tssharp.dbg),
of tsgo with `--pprofDir`, and GC/allocation traces of the JIT build with `dotnet-trace` (GC keyword, verbose:
GC events and AllocationTick) analysed with TraceEvent. Scripts: see "Profiling recipes" below.

### 1. Garbage collection: a third of all CPU, and it serializes the parallel checkers

Share of perf samples in the GC (`WKS::gc_heap::*` / `SVR::gc_heap::*`) and allocation helpers (`RhpNew*`), NativeAOT:

| Run | GC + alloc helpers | of which background GC thread | tsgo (pprof): gcBgMarkWorker + mallocgc |
|---|---:|---:|---:|
| typescript6 compiler-noemit, single | 35.1 % + 4.6 % | 6.2 % | 14.8 % + 7.0 % |
| typescript6 compiler-noemit, parallel (Workstation GC) | 33.6 % + 5.5 % | | 7.3 % + 7.3 % |
| typescript6 compiler-noemit, parallel (Server GC) | 34.7 % + 4.8 % | | |
| react-hook-form-tests noemit, single | 33.9 % + 4.5 % | | 16.9 % + 8.2 % |
| type-fest noemit, single | 32.2 % + 5.5 % | 6.4 % | 24.7 % + 9.0 % |

GC events (JIT build, same GC; Workstation unless noted):

| Run | allocated | GCs (gen0/1/2) | total pause | max pause | mean gen1 pause |
|---|---:|---|---:|---:|---:|
| typescript6 compiler-noemit, single | 0.76 GB | 0 / 5 / 3 (2 background) | 1.07 s | 299 ms | 205 ms |
| typescript6 compiler-noemit, parallel | 0.89 GB | 1 / 5 / 3 | 1.59 s | 446 ms | 277 ms |
| typescript6 compiler-noemit, parallel, Server GC | 0.90 GB | 6 / 2 / 7 | 0.49 s | 103 ms | 87 ms |
| react-hook-form-tests noemit, single | 0.90 GB | 0 / 6 / 3 | 1.66 s | 369 ms | 265 ms |
| type-fest noemit, single | 23.3 GB | 36 / 134 / 6 | 21.2 s (25 % of the run) | 507 ms | 143 ms |

What it means:

- The checker's data is long-lived (types, symbols, links, relation caches), so most of what an ephemeral GC finds
  is alive and has to be **copied** (relocate/compact/plan phases are the top GC functions). Go's collector is
  non-moving and concurrent: it marks on spare cores while the program runs (tsgo's `--singleThreaded` still uses
  1.4 cores on type-fest: 54.6 CPU-s in 40 s), so its GC costs throughput but little wall time.
- **Workstation GC is single-threaded and stops every thread**: with 4 checkers allocating, each blocking gen1 GC
  (mean 140-280 ms, up to 0.5 s) idles all four. That is why parallel mode scales so poorly (next section).
- tssharp allocates **2.5-3× tsgo's bytes** (Go memprofile alloc_space vs .NET allocated bytes: type-fest 9.2 GB vs
  23.3 GB, TypeScript 6 compiler 0.25 GB vs 0.76 GB, react-hook-form-tests 0.31 GB vs 0.90 GB). Allocation by type
  (AllocationTick samples):

| Run | closures (`<>c__DisplayClass`) | delegates (`Func`/`Action`) | Type[] | other arrays | checker objects | AST/symbols | strings/StringBuilder | dictionary storage |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| type-fest single | 18.2 % | 2.4 % | 26.2 % | 20.1 % | 14.9 % | 3.5 % | 7.7 % | 3.8 % |
| typescript6 compiler single | 11.9 % | 10.4 % | 6.7 % | 23.8 % | 7.3 % | 24.1 % | 6.4 % | 4.6 % |
| react-hook-form-tests single | 18.5 % | 12.9 % | 9.5 % | 12.7 % | 12.7 % | 12.7 % | 4.7 % | 9.0 % |

  **Capturing lambdas are 20-31 % of all bytes allocated** (Go's escape analysis keeps the equivalent closures on
  the stack). The biggest single one: `Checker.findActiveMapper` (Checker.Instantiation.cs) allocates a closure per
  `instantiateType` call for `CoreUtil.FindLastIndex(activeMappers, m => m == mapper)`: 1.68 GB on type-fest (7 %
  of all bytes), and the GCs it triggers are 5.6 % of all type-fest samples. Others on the list:
  getObjectTypeInstantiation, getConditionalTypeInstantiation, instantiateTypeWithSingleGenericCallSignature,
  isConstTypeVariable, inferTypesFromTemplateLiteralType, getNormalizedUnionOrIntersectionType,
  isLiteralOfContextualType, getTemplateLiteralType's addSpans.
- **`TrackedSymbolArgs[]` is 13 % of TypeScript 6's allocation** (110 MB): NodeCopy.cs `createRecoveryBoundary`
  snapshots `ctx.trackedSymbols` with `ToArray()` and `finalizeBoundary` copies it back into a new List (Go shares
  the slice), once per recovery boundary in the isolatedDeclarations/declaration path. `TsSharp.Ast.Visitor`
  objects are another 9 % there.

### 2. Parallel scaling: Server GC fixes most of it

Wall time by checker count (`--checkers N`, everything else default; median of 3), NativeAOT Workstation (default),
NativeAOT Server GC, tsgo:

| Project | checkers | tssharp (Workstation) | tssharp (Server GC) | tsgo |
|---|---:|---:|---:|---:|
| typescript6 compiler-noemit | 1 | 4.36 | 3.66 | 2.58 |
| | 2 | 3.43 | 2.68 | 1.60 |
| | 4 | 3.52 | 2.40 | 1.55 |
| react-hook-form-tests noemit | 1 | 5.20 | 4.24 | 3.08 |
| | 2 | 4.74 | 3.05 | 2.46 |
| | 4 | 3.89 | 2.18 | 1.62 |

1 → 4 checkers: tsgo 1.66× / 1.90× faster, tssharp Workstation 1.24× / 1.34×, tssharp Server GC 1.53× / 1.94×. The
checker pool itself scales like tsgo's once the GC no longer stops the world on one thread.

### 3. GC mode experiments (phase 1: effect only; lane 24A below made the decision)

NativeAOT reads `DOTNET_GC*` environment variables, but **not `DOTNET_gcServer`** (no Server GC threads appear):
Server GC needs `-p:ServerGarbageCollection=true` at publish time. DATAS (dynamic adaptation, on by default with
Server GC since .NET 9) was switched off with `DOTNET_GCDynamicAdaptationMode=0`. Median wall / CPU / peak RSS:

| Run | Workstation (default) | Server GC (DATAS on) | Server GC, DATAS off | Workstation, non-concurrent | tsgo |
|---|---|---|---|---|---|
| typescript6 compiler-noemit, parallel (5 runs) | 3.72 s / 6.4 / 448 MB | 2.63 s / 5.9 / 491 MB | **2.13 s** / 5.6 / 727 MB | 3.39 s / 5.6 / 501 MB | 1.64 s / 4.7 / 297 MB |
| react-hook-form-tests noemit, parallel (5) | 4.03 s / 7.6 / 476 MB | 2.33 s / 7.0 / 560 MB | **1.74 s** / 5.9 / 732 MB | | 1.73 s / 6.4 / 384 MB |
| react-hook-form-tests noemit, single (5) | 5.02 s / 5.1 / 415 MB | 4.16 s / 5.7 / 475 MB | 4.07 s / 5.0 / 806 MB | | 2.96 s / 3.5 / 311 MB |
| type-fest noemit, parallel (3) | 53.9 s / 100 / 5548 MB | **32.8 s** / 100 / 5685 MB | 33.8 s / 98 / 6221 MB | | 26.5 s / 86 / 6306 MB |
| type-fest noemit, single (2) | 73.8 s / 76 / 4862 MB | **59.5 s** / 82 / 5046 MB | | | 40.0 s (5 runs) |

Other knobs: `DOTNET_GCgen0size=0x40000000` (1 GB gen0 budget, Workstation) takes react-hook-form-tests single from
4.67 s to 3.40 s (RSS 416 → 933 MB) but does nothing on type-fest (73.7 s), whose cost is gen1 GCs over a 5 GB
heap; 256 MB does nothing; `--singleThreaded` with Server GC limited to one heap (`DOTNET_GCHeapCount=1`) is as slow
as Workstation. The JIT build (framework-dependent, Tiered PGO) is 2.5× slower than NativeAOT on the mid-size
projects (8.9 s vs 3.4 s on TypeScript 6: 19.6 CPU-s, mostly JIT compiling the checker) and is not a contender for
the CLI.

**Recommendation (phase 2, lane A below; done in lane 24A, with DATAS off): publish the CLI with Server GC** (`<ServerGarbageCollection>true
</ServerGarbageCollection>` in src/TsSharp.Cli/TsSharp.Cli.csproj). DATAS on keeps memory within 1.0-1.2× of
Workstation but costs ~0.1 s of start-up on small projects; DATAS off has no start-up cost and buys another 20-25 %
on mid-size projects for +50-60 % RSS. Revisit the gen0 budget once allocations are down. Full-suite numbers with
Server GC (DATAS on) below.

#### Full suite with Server GC (DATAS on)

scripts/bench.py with `--tssharp <Server GC build> --repeat 3 --diag-repeat 1` (tsgo rerun in the same series; the
ratio column of the first table is repeated for comparison). Peak RSS in MB.

| Project | Case | Mode | tsgo wall | tssharp wall | ratio | Workstation ratio | tssharp RSS (Workstation) | tsgo RSS |
|---|---|---|---:|---:|---:|---:|---:|---:|
| type-fest | noemit | parallel | 26.56 | 33.14 | **1.25x** | 2.10x | 5709 (5554) | 6518 |
| type-fest | noemit | single | 49.20 | 63.26 | **1.29x** | 1.77x | 5124 (4851) | 5447 |
| type-fest | emit | parallel | 24.76 | 32.31 | **1.30x** | 2.20x | 5696 (5555) | 6630 |
| type-fest | emit | single | 46.43 | 62.51 | **1.35x** | 1.72x | 5062 (4851) | 5086 |
| typescript6 | compiler-noemit | parallel | 1.45 | 2.56 | **1.76x** | 2.36x | 450 (447) | 297 |
| typescript6 | compiler-noemit | single | 2.35 | 3.96 | **1.68x** | 1.87x | 411 (397) | 263 |
| typescript6 | compiler-emit | parallel | 2.81 | 3.65 | **1.30x** | 1.90x | 677 (620) | 483 |
| typescript6 | compiler-emit | single | 4.45 | 5.74 | **1.29x** | 1.54x | 534 (556) | 422 |
| typescript6 | build | parallel | 2.83 | 4.84 | **1.71x** | 2.40x | 605 (639) | 339 |
| typescript6 | build | single | 5.57 | 8.32 | **1.49x** | 1.69x | 746 (516) | 348 |
| react-hook-form-tests | noemit | parallel | 1.56 | 1.97 | **1.26x** | 2.39x | 583 (476) | 376 |
| react-hook-form-tests | noemit | single | 3.12 | 4.24 | **1.36x** | 1.66x | 471 (415) | 312 |
| react-hook-form-tests | emit | parallel | 1.84 | 2.47 | **1.34x** | 2.38x | 588 (527) | 472 |
| react-hook-form-tests | emit | single | 3.93 | 5.47 | **1.39x** | 1.76x | 510 (455) | 380 |
| vscode-languageserver-node-ts7 | client-noemit | parallel | 0.20 | 0.40 | **2.03x** | 1.19x | 113 (131) | 89 |
| vscode-languageserver-node-ts7 | client-noemit | single | 0.33 | 0.49 | **1.49x** | 1.35x | 102 (119) | 77 |
| vscode-languageserver-node-ts7 | build | parallel | 2.22 | 3.54 | **1.59x** | 2.07x | 374 (409) | 219 |
| vscode-languageserver-node-ts7 | build | single | 4.06 | 5.24 | **1.29x** | 1.76x | 399 (473) | 196 |
| yjs-ts7 | noemit | parallel | 0.55 | 0.78 | **1.42x** | 2.01x | 207 (292) | 132 |
| yjs-ts7 | noemit | single | 0.71 | 1.29 | **1.81x** | 1.60x | 180 (215) | 120 |
| yjs-ts7 | emit | parallel | 0.56 | 0.84 | **1.50x** | 2.14x | 224 (292) | 143 |
| yjs-ts7 | emit | single | 0.95 | 1.41 | **1.49x** | 1.80x | 198 (232) | 133 |
| ky | noemit | parallel | 0.14 | 0.23 | **1.68x** | 1.22x | 68 (65) | 51 |
| ky | noemit | single | 0.14 | 0.22 | **1.58x** | 1.21x | 62 (64) | 46 |
| ky | emit | parallel | 0.15 | 0.26 | **1.75x** | 1.21x | 86 (74) | 56 |
| ky | emit | single | 0.19 | 0.29 | **1.56x** | 1.15x | 78 (71) | 52 |

With Server GC the parallel runs of type-fest, react-hook-form-tests and TypeScript 6's full emit are at 1.25-1.35×
tsgo, yjs at 1.4-1.5×, the vscode-languageserver `-b` at 1.6×, TypeScript 6's `--noEmit` and `-b src` at 1.7-1.8×
(there the declaration-diagnostics path of lane C and the checker's constant factors remain). Its cost: **DATAS
starts small and adapts, which costs start-up** - ky 0.14 → 0.23 s, the vscode-languageserver client 0.25 → 0.40 s.
With DATAS off there is no start-up penalty (ky, 7 runs: Workstation 0.15 s, Server GC 0.21 s, Server GC without
DATAS 0.14 s, tsgo 0.13 s) but RSS on mid-size projects grows by 50-60 % (react-hook-form-tests 732 MB vs tsgo's
384 MB); on type-fest it is 6.2 GB, the same as tsgo's. Lane A has to pick the trade-off (or tune DATAS, e.g.
`GCDGen0GrowthPercent`, `GCgen0MaxBudget`). A 1 GB Workstation gen0 budget is no substitute: TypeScript 6 parallel
2.15 s (Server GC 2.4-2.8 s in the same series) but react-hook-form-tests 3.37 s (Server GC 2.11 s), RSS 0.9-1.1 GB.

### 4. Checker code (CPU outside the GC)

Top exclusive NativeAOT functions outside the GC, share of all samples (type-fest single / TypeScript 6 single):

| Function | type-fest | TS6 | Note |
|---|---:|---:|---|
| `ArrayTypeMapper.Map` (Mapper.cs) | 6.45 % | - | tsgo spends 2.7 % in the same loop: the C# loop re-reads `sources?.Length` and bounds-checks two field arrays per iteration; plus the `TypeMapper.Map` kind switch + `castType` (0.7 %) |
| `Dictionary<CacheHashKey, …>.FindValue` (two instantiations) | 4.5 % | 1.8 % | relation/instantiation caches keyed by a 128-bit `record struct`; Go's swiss-table map lookups (`mapaccess2`, `matchH2`) cost it ~9 % too, so the headroom is smaller than it looks |
| covariant array store checks (`StelemRef`, `LdelemaRef`) | 3.7 % | 1.1 % | stores into `Type[]`/`Symbol[]` arrays of non-sealed element types |
| write barrier (`RhpAssignRefAVLocation`, `RhBulkMoveWithWriteBarrier`) | 3.3 % | 2.4 % | reference stores into heap objects (Go has a barrier only while marking) |
| `SymbolTableExtensions.Find` (Ast/Symbol.cs) + `String.Equals` | 1.7 % | 2.8 % | plus `Marvin.ComputeHash32` (0.4-1.2 %): `string.GetHashCode(Ordinal)` is the randomized Marvin hash |
| `keyBuilder` (`hash`, `reserve`, `writeUint32`) + Xxh3 | 1.3 % (+1.7 % GC triggered by `hash`'s overflow `byte[]`) | | cache keys over 192 bytes spill into a `List<byte>` and a fresh `byte[]` per hash |
| `clearableMap.get/set`, `PagedLinkStore.Get`, `FindLastIndex` | 1.6 % | 0.9 % | |
| `DeclarationTransformer.setupDiagnosticContext`, `canProduceDiagnostics` | - | 1.4 % | isolatedDeclarations diagnostics path |

Inclusive, the checker's call tree has the same shape as tsgo's (type-fest: `instantiateTypeWithAlias` 87 % of
tssharp's samples, 67 % of tsgo's, ~89 % once tsgo's background GC samples are left out; `getConditionalType` 84 %
vs 64 %); no algorithmic divergence showed up, only constant factors and allocation.

### Estimated budget

Single-threaded react-hook-form-tests (4.67 s vs tsgo 2.96 s in the same series): a 1 GB gen0 budget, which all but
removes ephemeral GCs on this project, brings it to 3.40 s, so about 1.3 s of the 1.7 s gap is GC and ~0.45 s
(~15 %) is code. On type-fest single the CPU outside the GC and allocation helpers is ~1.25× tsgo's (≈45 vs ≈36
CPU-s: 72.8 × 0.62 vs 54.6 × 0.66).

## Proposed phase-2 lanes

Independent by file; expected gains are wall-time estimates from the measurements above.

| Lane | Area | Files | Expected gain |
|---|---|---|---|
| **A. GC configuration** (done: lane 24A, Server GC with DATAS off) | Server GC for the CLI; DATAS on/off or tuned (start-up cost on small projects vs RSS on mid-size ones), gen0 budget, `GCConserveMemory`, decided by measurement; check `--singleThreaded`, `-b --builders`, watch mode and the memory ceiling on type-fest; rerun scripts/bench.py | src/TsSharp.Cli/TsSharp.Cli.csproj (+ runtimeconfig template if needed), docs/BENCHMARKS.md | parallel wall -30 to -45 % (type-fest 54.6 → 33 s = 1.25× tsgo; react-hook-form-tests 3.6 → 2.0 s; TS6 3.55 → 2.6 s), single -10-25 %; must not regress ky-sized projects (+0.1 s with DATAS on) |
| **B. Checker allocations: closures and delegates** | replace capturing lambdas on hot paths with loops or static lambdas + explicit state (findActiveMapper first, then the list in section 1); allocation-free `CoreUtil.Some/Every/Filter/Map/FindLastIndex` overloads taking a struct predicate (`allows ref struct` generics) | src/TsSharp.Compiler/Checker/Checker.Instantiation.cs, Checker.TypeOps.cs, Checker.UnionIntersection.cs, Inference.cs, Checker.Calls.cs, Checker.Contextual.cs, Flow.cs, src/TsSharp.Compiler/Core/Core*.cs (new overloads only) | -20-30 % of bytes allocated → fewer gen1 GCs: -10-15 % CPU on checker-heavy projects (findActiveMapper alone ≈ -5 % on type-fest) |
| **C. Node builder / declaration-diagnostics path** | share `trackedSymbols` instead of `ToArray()` + new List per recovery boundary (Go shares the slice); `Visitor` allocations; `setupDiagnosticContext` / `canProduceDiagnostics`; the `-b` .d.ts emit (2.5× in parallel) | src/TsSharp.Compiler/Checker/NodeCopy*.cs, NodeBuilder*.cs, NodeBuilderImpl*.cs, SymbolTracker.cs, src/TsSharp.Compiler/Transformers/Declarations/, src/TsSharp.Compiler/Ast/Visitor*.cs | TS6 (isolatedDeclarations) -20 % allocation, -5-10 % wall on `-p src/compiler` and `-b src` |
| **D. Core data structures and codegen** | `ArrayTypeMapper.Map` / `TypeMapper.Map` dispatch (locals + spans, no repeated field loads); a custom `IEqualityComparer<CacheHashKey>` (or plain struct with hand-written `Equals`/`GetHashCode`) for the relation/instantiation dictionaries; `keyBuilder.hash` without the overflow `byte[]`; a non-randomized string hash for `SymbolTable`; avoid covariant array-store checks on `Type[]` hot paths (sealed element types or `Unsafe` stores) | src/TsSharp.Compiler/Checker/Mapper.cs, Checker.Keys.cs, ClearableMap.cs, Relater.Types.cs, src/TsSharp.Compiler/Ast/Symbol.cs, src/TsSharp.Compiler/Core/LinkStore*.cs | -6-10 % CPU on type-fest (mapper 6.5 % → ~2.5 %, array stores 3.7 % → ~1 %, dictionaries and hashing a little) |

Lanes B-D can run in parallel after A lands (A changes only the csproj, so B-D can also start at once; measure
against A's binary). Together they should bring single-threaded runs to ~1.2-1.3× and, with Server GC, parallel runs
of the large projects under the 1.5× gate. Parse/bind (1.2-1.3× on checker.ts, mostly GC and object headers) is
not worth a lane yet.

## Settings changed in this lane

- src/TsSharp.Cli/TsSharp.Cli.csproj: `IlcInstructionSet=x86-64-v3` is now set only for x64 targets, so the CLI
  publishes on arm64 (Apple silicon). No effect on x64 (`dotnet msbuild -getProperty:IlcInstructionSet` gives
  `x86-64-v3` for linux-x64/win-x64/no RID, empty for linux-arm64/osx-arm64).
- Tried and not adopted: `OptimizationPreference=Speed` (ILC `--Ot`; +5 % binary size): -5 % to +2 % wall on
  TypeScript 6 / react-hook-form-tests, parallel and single, 5 runs each: within noise. (`IlcOptimizationPreference`
  is silently ignored: same `-O` in the ILC response file.) For scale: two A/B series of identical binaries differed
  by up to 7 % on these 3-5 s runs.
- Not changed in phase 1: Server GC is the measured win, but the GC mode was left to lane A. Lane 24A made it the default (see below).
- Checked after the csproj change: build 0 warnings, `dotnet test` 10120 passed / 15 skipped, execute baselines
  775/775 (tsc 367, tsbuild 301, tscWatch 42, tsbuildWatch 65).

## Lane 24B: checker closures

Allocated bytes are `Memory allocs` of `--extendedDiagnostics --singleThreaded` (`GC.GetTotalAllocatedBytes`) with the
NativeAOT binary; they are deterministic to within 0.01 %. Before = main a0f3855, after = wip/perf-closures 4d82707.

| Project (case) | before | after | change |
|---|---:|---:|---:|
| type-fest (noemit) | 27.99 GB | 17.64 GB | **-37.0 %** |
| react-hook-form-tests (noemit) | 981 MB | 663 MB | **-32.5 %** |
| typescript6 (compiler-noemit) | 832 MB | 643 MB | **-22.8 %** |
| yjs-ts7 (noemit) | 275 MB | 195 MB | -29.2 % |
| vscode-languageserver-node-ts7 (client-noemit) | 110 MB | 101 MB | -8.5 % |
| ky (noemit) | 50.9 MB | 47.4 MB | -6.9 % |

Closures and delegates (`<>c__DisplayClass*`, `Func`/`Action`/`Comparison`), share of AllocationTick bytes in JIT traces
taken with `DOTNET_JitObjectStackAllocation=0` (so the JIT's escape analysis hides nothing NativeAOT allocates):
type-fest 34.1 % (9.8 GB) → 3.0 %, react-hook-form-tests 35.5 % → 3.3 %, TypeScript 6 22.5 % → 2.7 %. (The NativeAOT
binary allocates more than the JIT build: 28.0 vs 23.3 GB on type-fest, because ILC stack-allocates fewer closures.)

CPU and wall time (`scripts/bench_ab.py ... single`, base and new interleaved, medians, NativeAOT, Workstation GC;
each series run alone on the otherwise idle machine, CPU use before the series ≤ 0.3 %):

| Project (case), single-threaded | runs | CPU before | CPU after | change | wall before | wall after | change |
|---|---:|---:|---:|---:|---:|---:|---:|
| react-hook-form-tests (noemit) | 7 | 4.26 s | 4.05 s | -4.9 % | 4.18 s | 3.93 s | -6.0 % |
| typescript6 (compiler-noemit) | 7 | 3.71 s | 3.61 s | -2.7 % | 3.56 s | 3.45 s | -3.1 % |
| type-fest (noemit) | 3 | 67.7 s | 58.7 s | **-13.3 %** | 65.9 s | 56.4 s | **-14.5 %** |

(Measured earlier on the shared machine the gains looked larger, -7 to -11 % CPU: GC pauses cost more under load.)

Sites fixed (all output byte-identical; same type IDs, counts and diagnostic order):

- **`findActiveMapper`** (one closure + delegate per `instantiateType`): 5.6 GB on type-fest, 20 % of all its bytes.
- Closures over parameters, which C# allocates **on entry to the function even when the lambda is never reached**
  (cache hits included): `getConditionalTypeInstantiation` (+ the `mapper.Map` method group), `getObjectTypeInstantiation`,
  `getTypeFromConditionalTypeNode`, `getTemplateLiteralType`, `getIntersectionTypeEx`, `getConditionalType`,
  `getInferredType`, `getNormalizedUnionOrIntersectionType`, `getIndexTypeEx`, `isConstTypeVariable`,
  `isTypeParameterAtTopLevel`, `isLiteralOfContextualType`, `getWidenedTypeWithContext`, `getTypeWithThisArgument`,
  `getBaseSignature`, `inferFromMatchingTypes`, `inferTypesFromTemplateLiteralType`, `createNormalizedTupleTypeEx`,
  `checkIdentifier`, `checkPropertyAccessExpressionOrQualifiedName` (deferred diagnostic moved to its own method),
  `getNarrowedTypeWorker`, `narrowTypeByTruthiness`/`Optionality`/`TypePredicate`/`Equality`/`Switch*`,
  `narrowTypeByTypeFacts`, `getTypeWithFacts`, `discriminateContextualTypeByObjectMembers`,
  `getContextualTypeForElementExpression`/`ObjectLiteralElement`, `getTypeOfPropertyOfContextualTypeEx`,
  `structuredTypeRelatedTo`, `removeType`, `allTypesAssignableToKindEx`, `checkVariableLikeDeclaration`,
  `recordPotentialCollisionWith*` and more.
- Instance method groups passed as callbacks (a new delegate per conversion): `isDeprecatedSymbol`, `isReadonlySymbol`,
  `isSkipDirectInferenceNode`, `compareTypesIdentical`, `isRelatedToSimple`, `getNonMissingTypeOfSymbol`,
  `sortSymbols`' comparison, `getNarrowableTypeForReference`'s constraint helpers, `isWeakType`, `isPatternLiteralType`,
  `isDeferredType`, `getWidenedType`, `getUnionOrEvolvingArrayType` and others.
- Two non-closure sites found on the way: `intersectUnionsOfPrimitiveTypes` reallocated its sorted arrays on every
  insertion (`insertType`, 1.3 GB on type-fest; now lists, as Go's `slices.Insert` amortizes), and the tuple normalizer
  regrew its lists for long tuples (now presized; `TupleElementInfo[]` was 2.2 GB).

How: new `<TState>` overloads that take the captures as explicit state, so the callback is a `static` lambda (cached
delegate): `CoreUtil` Filter/Map/MapIndex/SameMap/Some/Every/Find/FindIndex/FindLastIndex/CountWhere
(src/TsSharp.Compiler/Core/Core.State.cs), `AstUtil.FindAncestor`/`FindAncestorOrQuit`, and in the checker
`mapType`/`mapTypeEx`/`mapTypeWithAlias`/`filterType`/`someType`/`everyType`/`someContainedType`/`everyContainedType`,
`applyToParameterTypes`/`applyToReturnTypes`, `narrowTypeByDiscriminant`; the existing overloads forward to them, so the
loops exist once. Delegates that must stay closures over the checker only are cached per checker
(Checker/Checker.Delegates.cs). Call sites keep Go's shape: `CoreUtil.FindLastIndex(activeMappers, mapper, static
(mapper, m) => m == mapper)`.

Remaining top allocation sites (follow-up lanes): **type-fest** `Type[]` 6.2 GB (`getIntersectionTypeEx` /
`getCrossProductIntersections` 1.0 GB, `getConditionalTypeInstantiation`'s type-argument arrays 0.4 GB,
`getUnionTypeWorker` 0.4 GB, `instantiateTypes` 0.3 GB, `createTupleTargetType` 0.2 GB), `StringBuilder`/`char[]`/`string`
2.4 GB (`getTemplateLiteralType` builds a `StringBuilder` per call; cache keys), `byte[]` 0.9 GB (`keyBuilder.hash`,
lane D), mappers (Simple/Merged/Composite/Array) 1.4 GB, `TypeParameter` 0.75 GB, relation/instantiation dictionary
resizes 0.6 GB. **TypeScript 6** `TrackedSymbolArgs[]` 16 % and `Visitor` 11 % (`aliasMarkingVisitorWorker`,
`markNodeAssignmentsWorker`; lane C). **react-hook-form-tests** dictionary resizes 7 %, `partE_delete` 2.8 %,
`inferTypesFromTemplateLiteralType`'s `string[]` 2.8 %. Remaining closures are a tail below 0.3 % each
(`hasVisibleDeclarations_nullable`, `resolveMappedTypeMembers`, `getIndexTypeForMappedType`, `instantiateMappedType`,
`signatureRelatedTo`, `resolveExternalModule`).

## Lane 24C: node builder / declaration path

Allocated bytes as in lane 24B (`Memory allocs` of `--extendedDiagnostics --singleThreaded`, NativeAOT; for `-b` the
largest of the per-project values, which are process totals so far). Before = 8278c5d (lane 24B's tip), after =
wip/perf-nodebuilder 3de77de.

| Project (case) | before | after | change |
|---|---:|---:|---:|
| typescript6 (compiler-noemit) | 644 MB | 471 MB | **-26.8 %** |
| typescript6 (compiler-emit) | 1073 MB | 829 MB | **-22.7 %** |
| typescript6 (build, `-b src`) | 1418 MB | 1197 MB | **-15.6 %** |
| react-hook-form-tests (emit) | 818 MB | 774 MB | -5.4 % |
| yjs-ts7 (emit) | 223 MB | 215 MB | -3.4 % |
| vscode-languageserver-node-ts7 (build) | 1038 MB | 1005 MB | -3.2 % |

CPU and wall time (`scripts/bench_ab.py`, base and new interleaved, 5 runs + 1 warm-up, medians, NativeAOT, Workstation
GC; each series run alone under `machine bench`, CPU use before the series ≤ 1.7 %):

| Project (case), mode | CPU before | CPU after | change | wall before | wall after | change |
|---|---:|---:|---:|---:|---:|---:|
| typescript6 (compiler-emit), single | 6.10 s | 5.92 s | -3.0 % | 5.72 s | 5.57 s | -2.6 % |
| typescript6 (compiler-emit), parallel | 6.62 s | 6.77 s | +2.3 % | 3.77 s | 3.75 s | -0.5 % |
| typescript6 (build), single | 7.85 s | 7.43 s | -5.4 % | 7.53 s | 7.14 s | **-5.2 %** |
| typescript6 (build), parallel | 9.57 s | 9.33 s | -2.5 % | 5.06 s | 4.88 s | -3.6 % |
| vscode-languageserver-node-ts7 (build), parallel | 6.51 s | 6.18 s | -5.1 % | 3.54 s | 3.30 s | **-6.8 %** |

(The parallel TS6 emit series is within noise; identical binaries differed by up to 7 % on these runs in lane A's
measurements.)

Sites fixed (output byte-identical):

- **`trackedSymbols` copies** (`TrackedSymbolArgs[]`, 10 % of TS6 emit bytes): `createRecoveryBoundary` /
  `finalizeBoundary` (NodeCopy.cs) snapshotted the list with `ToArray()` and restored it with `new List(...)`; they now
  keep and restore the same list, as Go keeps the slice. The serialized-type cache entry (NodeBuilderImpl2.cs) also
  keeps the list instead of a `ToArray()` copy. Both lists are no longer appended to once saved, so sharing is exact.
- **`Visitor` wrappers** (11 % of TS6 emit bytes): `aliasMarkingVisitor` (`new Visitor(func)` per node) and
  `markNodeAssignments` (`n => markNodeAssignments(n)` per node) are now `Visitor`-typed fields, so `ForEachChild` gets
  the cached delegate; `collectIdentifiersForSourceFile` passed a local function (a new delegate per node) and now uses a
  delegate variable, as Go does.
- `markLinkedReferences`: `FindManyAncestors` writes into an `[InlineArray(5)]` on the stack (new span overload).
- Closures allocated on entry but used only on a rare path: the printer's `getLinesBetweenNodes` /
  `get{Leading,Separating,Closing}LineTerminatorCount` (only with `preserveSourceNewlines`), and
  `GetReferencedExportContainer` (static lambda with state).
- `setupDiagnosticContext` / `canProduceDiagnostics` (0.8 % + 0.4 % of `-b src` samples) allocate nothing; their samples
  are struct copies of the saved context, 70 ms in all: left as is.

**The `-b` "Total time" (9.4 s vs 3.2 s on vscode-languageserver-node) is an `--extendedDiagnostics` artifact, not
real work.** `Aggregate Total time` is the time since process start in both compilers (Go: `SetTotalTime(SinceStart())`),
i.e. the wall time of that run. But with `--extendedDiagnostics`, `EmitAndReportStatistics` forces two full GCs per
project before reading the memory statistics, exactly as Go's `runtime.GC()` twice. Go's are concurrent-marking and
non-moving; .NET's `GC.Collect()` on Workstation GC is a single-threaded, blocking, compacting gen2 that stops every
thread, including the other projects' builders. Measured alone (median of 3, wall):

| -b, parallel | tsgo | tssharp | tssharp without the statistics GCs |
|---|---:|---:|---:|
| vscode-languageserver-node-ts7, no diagnostics | 2.05 s | 3.84 s | |
| vscode-languageserver-node-ts7, `--extendedDiagnostics` | 3.22 s, 2.55 s | 8.76 s, 7.77 s | 3.49 s |
| typescript6 `-b src`, `--extendedDiagnostics` | 2.94 s | 7.34 s | 5.08 s |

(Two series where two values are given. The last column is a scratch build that skips the two `GC.Collect()` calls; not committed.) In a perf profile of the
vscode `--extendedDiagnostics` run, `RhCollect` (GC.Collect) is 55 % of all samples. The same GCs skew the `-b` phase
sums: a forced GC in one project's statistics pauses the other projects' parse/check/emit. TS6 `-b src` parallel emit
sum: tsgo 0.38 s, tssharp 0.80 s before this lane, 0.55 s after, **0.31 s without the statistics GCs**. Without them the
pauses move to other phases (parse 0.58 → 0.93 s, check 3.98 → 4.29 s), so per-phase `-b` numbers are only good to
about ±0.5 s with Workstation GC; compare `-b` cases by wall and CPU time without `--extendedDiagnostics`. So the 2.5×
`-b` emit gap in the phase table above was GC, of which this lane removed part by allocating less. Not changed, since the
statistics follow Go: `GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false)` would roughly halve
the cost, and Server GC (lane A) parallelizes it.

Remaining top allocation sites (AllocationTick, JIT, after): **TypeScript 6 compiler-emit** (0.72 GB sampled) the emit
output: `String(char[],int,int)` 6.5 % and `CharBuffer.Grow`/ctor 5.7 % (source map mappings, SourceMap/), UTF-8
`byte[]`/`char[]` buffers 8 % (file read/write), `NewIdentifier` 4.3 %, `List<Type>.ToArray` 3.1 %, emit-node
dictionaries and `emitNode` 7 % (Printing/EmitContext); **TS6 `-b src`** file reading (`CreateStringFromEncoding`,
`Encoding.GetString`) 4 %, `Substring` and path joins 5 % (TsPath, module resolution), `Type[]` 2.9 %, binder symbols
and flow nodes 5 %; **vscode-languageserver-node** `Substring` 5.5 %, checker links (`ValueSymbolLinks`,
`TypeNodeLinks`) 5 %, relation/instantiation dictionary resizes 3 %, `recordPotentialCollisionWithReflectInGeneratedCode`'s
deferred-diagnostic closures 1.1 % (genuine: Go allocates them too). The node builder itself is no longer among the
top sites (`NodeBuilder.enterContext`'s per-context dictionaries are 0.5 %).

## Lane 24D: core data structures

Before = 2b94a6b (lane 24C's tip), after = wip/perf-core 7a62478. CPU and wall time: `scripts/bench_ab.py ... single`,
base and new interleaved (one warm-up round, then 7 runs, type-fest 3), medians, NativeAOT, Workstation GC; each series
one `machine bench` command, alone on the machine, CPU use before the series ≤ 2.3 %. Two independent series; the
second also ran tsgo (`--singleThreaded`) in the same rounds:

| Project (case), single-threaded | CPU before | CPU after | change | wall before | wall after | change | tsgo wall | wall ratio after (before) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| type-fest (noemit), series 1 | 59.65 s | 57.23 s | -4.1 % | 56.96 s | 53.98 s | **-5.2 %** | | |
| type-fest (noemit), series 2 | 66.42 s | 63.09 s | -5.0 % | 63.67 s | 58.65 s | **-7.9 %** | 42.87 s | 1.37× (1.49×) |
| react-hook-form-tests (noemit), series 1 | 4.76 s | 4.83 s | +1.5 % | 4.61 s | 4.63 s | +0.4 % | | |
| react-hook-form-tests (noemit), series 2 | 4.17 s | 4.07 s | -2.4 % | 4.02 s | 3.90 s | -3.0 % | 2.53 s | 1.54× (1.59×) |
| typescript6 (compiler-noemit), series 1 | 3.50 s | 3.47 s | -0.9 % | 3.26 s | 3.25 s | -0.3 % | | |
| typescript6 (compiler-noemit), series 2 | 3.53 s | 3.51 s | -0.6 % | 3.30 s | 3.30 s | 0 % | 2.28 s | 1.45× (1.45×) |
| yjs-ts7 (noemit) | 0.90 s | 0.90 s | 0 % | 0.90 s | 0.90 s | 0 % | | |
| vscode-languageserver-node-ts7 (client-noemit) | 0.33 s | 0.33 s | 0 % | 0.34 s | 0.33 s | -3 % | | |
| ky (noemit) | 0.14 s | 0.14 s | 0 % | 0.14 s | 0.14 s | 0 % | | |

(An earlier series on an intermediate build, before the instantiation-cache and `findActiveMapper` changes, gave
type-fest -7.4 % CPU / -7.9 % wall. The machine drifted between series: the same base binary took 55.6-63.7 s on
type-fest and 3.8-4.6 s on react-hook-form-tests, so only the type-fest gain is clearly outside the noise. The others
are within ±3 %.) tsgo's single-threaded CPU on type-fest is 60.9 s against its 42.9 s wall, because its GC marks
concurrently on other cores.

Allocated bytes (`Memory allocs`, `--extendedDiagnostics --singleThreaded`): type-fest 17.61 → 17.39 GB (-1.2 %), the
`keyBuilder` overflow copy. React-hook-form-tests 657 → 649 MB. TypeScript 6 470 → 473 MB and yjs 193 → 195 MB
(+0.6-1 %): the open-addressing caches start at 8 slots. Peak RSS on type-fest +62 MB (+1.3 %). Everything else is
unchanged.

Profile shares, exclusive, of all samples (`perf record -F 999/1999 -g`, single-threaded, before → after):

| Function | type-fest | react-hook-form-tests |
|---|---:|---:|
| `ArrayTypeMapper.Map` (+ `TypeMapper.Map`, `castTypeMapper`) | 5.65 + 0.64 + 0.23 → 2.49 + 0.71 + 0 % | 0.16 + 0.25 → 0.09 + 0.26 % |
| `CacheHashKey` maps: relation results + instantiation/interning caches + active-mapper caches (`Dictionary.FindValue`, `clearableMap.get/set`) | 6.5 → 5.9 % | 3.7 → 3.1 % |
| covariant array-store checks (`StelemRef`, `StelemRef_Helper`, `LdelemaRef`) | 4.27 → 1.50 % | 2.09 → 0.87 % |
| `SymbolTable.Find` + `String.Equals` + `SequenceEqual` + hash (Marvin before) | 2.35 → 2.14 % | 7.83 → 5.97 % |
| `castType<__Canon>` (the `As*` accessors) | 0.74 → 0 % (inlined) | 0.24 → 0 % |
| `CoreUtil.FindLastIndex` (`findActiveMapper`) | 0.33 → 0 % (inlined loop) | 0.10 → 0 % |
| write barrier (`RhpAssignRefAVLocation`, `RhBulkMoveWithWriteBarrier`) | 2.64 → 2.85 % | 1.55 → 1.70 % |

Changes (output byte-identical; same type IDs, counts and diagnostic order):

- **Mapper dispatch and loops** (Mapper.cs): `TypeMapper.Map` switches on the kind and casts with `Unsafe.As`, without
  `castTypeMapper`'s second kind check. `ArrayTypeMapper.Map` reads `sources` into a local, so its loop is 4
  instructions instead of 10: it re-read the field and its null-coalesced length on every iteration. `Deferred` and
  `Inference` likewise. `ArrayToSingleTypeMapper` compares references instead of calling `Array.IndexOf`
  (`Object.Equals`). The loop is memory-bound on long `sources` arrays, as in Go.
- **Cache maps** (ClearableMap.cs, Relater.Types.cs, field types in Types.cs and Checker.cs, three `new`s in
  Checker.TypeNodes.cs):
  - `Relation.results` is a `clearableMap` (never cleared).
  - The never-iterated `CacheHashKey` caches use `CacheHashMap<V>`, a `Dictionary`-shaped wrapper over `clearableMap`:
    type, alias and conditional instantiations, indexedAccess, templateLiteral, tuple, intersection, error,
    subtypeReduction and memberLayout.
  - An open-addressing probe reads one entry array, where `Dictionary` reads the bucket array and then the entry array.
  - `unionTypes` stays a `Dictionary`, since `UnionTypes()` iterates it.
  - `CacheHashKey` has hand-written `Equals`/`GetHashCode`.
- **`keyBuilder`** (Checker.Keys.cs): the overflow buffer is a `byte[]` with Go's slice growth, so `hash()` appends the
  inline bytes into the room `reserve()` left, as Go's `append` does. Before, it copied a `List<byte>` into a fresh
  array on every hash. A long key now allocates once, as in Go; TypesTests checks that again for 47, 256 and 4096
  types (3 new test cases). `writeGenericTypeReferences` keeps its type parameters in an 8-slot stack buffer
  (Go: `make([]*Type, 0, 8)`) and compares them by reference.
- **Covariant array stores**: a store into a `T[]` of a non-sealed class calls `StelemRef_Helper`, a cast-cache lookup.
  - New `RefList<T>` (Core/RefList.cs) always allocates its array as exactly `T[]` and stores without the check. It
    backs `instantiationStack`, `activeMappers` and `TupleNormalizer.types`.
  - `CoreUtil.Map`/`MapIndex`, `instantiateList` and `getCrossProductIntersections` store through a span of their new
    array, so the array type is checked once.
  - `PagedLinkStore.Get` reads the slot instead of taking `ref page[i]` (`LdelemaRef`).
- `findActiveMapper` is written out as Go's loop: the predicate was a delegate call per element. `castType` is
  `AggressiveInlining` with its throw moved out of line.
- **`SymbolTable`** (Ast/Symbol.cs):
  - A fixed string hash (two UTF-16 units per step, with a finalizer) replaces the randomized Marvin hash. Only
    lookup cost depends on it; tables iterate in insertion order.
  - The key comparison's reference and length tests are inlined, so most mismatches in a linear scan cost no call.
  - What remains is pointer-chasing (`entries[i].data.name`), the same layout as Go's.

Small edits outside the lane's files: Checker.Instantiation.cs (`instantiateList`, active-mapper stack,
`findActiveMapper`), Checker.UnionIntersection.cs (`getCrossProductIntersections`), Checker.Decls.cs and Checker.cs
(field types), CheckerUtil.Helpers.cs (`len(RefList)`), Core.cs / Core.State.cs (span stores in Map), and
TypesTests.cs.

Not done, and the top remaining CPU outside the GC (type-fest after): the `clearableMap` lookups (2.8 % get + 0.7 %
set for instantiation and active-mapper caches; 1.8 % relation), which are cache misses on large tables; `ArrayTypeMapper.Map`
2.5 % (tsgo 2.7 %); the write barrier 2.9 %; `SymbolTable.Find` 1.5 % (react-hook-form-tests 4.8 %,
`StructuredType.getMember`); `Dictionary<string,…>` (`getStringLiteralType`) 1.2 %; `StelemRef` 1.5 %, now mostly
`orderedSet.add` / `addTypesToUnion`'s `List<Type>` (shared with `temporaryTypeSet`, a larger change);
`PagedLinkStore.Get` 0.6 %; keys and xxh3 ~2 %. `getTemplateLiteralType`'s per-call `StringBuilder` was left as is
(it is not in the CPU profile). GC is still 35 % of type-fest's samples.

## Lane 24E: peak memory

Before = main 88cd7a4 (lanes 24A-D), after = wip/perf-memory 2cd11c6. NativeAOT, Server GC with DATAS off (the shipped
setting). Every RSS and timing run was one `machine bench` command, alone on the machine (CPU use before each round
≤ 2 %), from a fresh copy of the project. Memory was read three ways: peak RSS (wait4 in bench_ab.py, and VmHWM);
a probe build (the CLI linked into a wrapper, not committed) that samples RSS and the GC's numbers every 5 ms and, in
a second run, forces a blocking compacting gen2 every 100 ms to get the **live heap** curve; and gcdumps of the JIT
build, reduced to a dominator tree (retained size per object and type). tsgo's live heap is its own `Memory used`
(after two `runtime.GC()`, as ours) and `GODEBUG=gctrace=1`.

### Where the peak RSS goes (default parallel mode, main 88cd7a4)

| Case | peak RSS | live heap, peak (forced-GC run) | GC slack (dead objects not yet collected, free space) | native + runtime | tsgo RSS | tsgo live (`Memory used`) |
|---|---:|---:|---:|---:|---:|---:|
| TS6 `-b src` | 1041-1284 MB | 316 MB | 710-950 MB | ~15-25 MB | 382-420 MB | - (projects overlap) |
| TS6 compiler emit | 746-803 MB | 371 MB | 360-410 MB | ~15-25 MB | 473-526 MB | 234 MB |
| react-hook-form-tests `--noEmit` | 707-722 MB | 334 MB | 350-370 MB | ~15-25 MB | 386-395 MB | 282 MB |
| TS6 `-p src/compiler --noEmit` | 520-533 MB | 310 MB | 190-200 MB | ~15-25 MB | 293-310 MB | 220 MB |
| same, `--singleThreaded`: `-b` / emit / rhf / `--noEmit` | 785 / 687 / 636 / 433 MB | 266 / 311 / 277 / 253 MB | 500 / 360 / 340 / 160 MB | | 314-382 / 440-447 / 306-321 / 255-265 MB | 184 (end of `compiler`) / 197 / 237 / 183 MB |

- **GC slack is most of the gap.** Server GC on this VM gives each of the 4 heaps a 200 MB gen0 budget (the probe's
  `GC.GetConfigurationVariables()`: `GCGen0MaxBudget` 209715200, `HeapCount` 4; the 260 MB L3 puts the minimum at the
  maximum). TS6 `-b src` allocates 1.4 GB in total and runs **4 GCs** (3 of them gen2); `-p src/compiler --noEmit`
  allocates 0.52 GB and runs 2, so its peak RSS is roughly everything it ever allocated. Go collects at twice the live
  heap (GOGC=100), so tsgo's RSS is 1.3-2× its live heap; ours is live + up to ~0.8 GB.
- **Native and runtime memory is small**: `tssharp --version` peaks at 10-14 MB (9.5 MB of it the mapped image), and
  RSS minus GC-committed memory after a final GC is 6-20 MB on the mid-size projects. Thread stacks are only touched
  pages (the main thread reserves 256 MB).
- **Live heap: 1.2-1.4× tsgo's** at the same point (`Memory used`, before this lane, single-threaded): TS6 `--noEmit`
  253 vs 183 MB, emit 278 vs 197 MB, react-hook-form-tests 288 vs 237 MB, `-b src` at the end of `compiler` 262 vs
  184 MB.

### Retained data

- **`-b`: finished projects are dropped, as in tsgo.** The live-heap curve of `-b src` falls when each project ends
  (290 → 60 MB when `compiler` finishes); a gcdump between projects holds no checker, Program or emit objects, only
  what tsgo also keeps for the whole build: the parse cache of `.d.ts`/`.json` SourceFiles (45 MB, upstream outputs and
  libs), the resolved configs, mtimes and build-info entries. The orchestrator drops `task.result.program` before the
  report, as Go does (`buildOrCleanProject`). Per-project `Memory used` in `-b src --singleThreaded` (tsgo 32-34 MB
  for the small late projects) was 67-69 MB, 45-47 MB after this lane.
- **What tsgo does not keep: file-sized buffers in `ArrayPool<T>.Shared`** (fixed below). Hashing a file's text for
  its incremental version, reading it, and writing an output rented a buffer of its size; the shared pool keeps one
  array per size bucket in every thread that returned one, for the life of the process. In the dominator tree that
  was 24 MB single-threaded (a 16 MB array from hashing checker.ts, 4+2+1 MB below it) and 32 MB in parallel `-b`
  (251 arrays); TS6 emit added an 8 MB write buffer. Go allocates per file and the GC reclaims it.
- Kept as in Go: each emitted file's `EmitResult` with its source maps until the emit ends (`emitFilesHandler`, 8 MB on
  TS6 emit), the pooled emit writers' buffers during the emit (Go's `strings.Builder.Reset` drops them, but regrowing
  them per file costs more than the 8 MB they hold until the emit ends), and the parser cached per thread (Go:
  `sync.Pool`), which keeps its last file's text.
- Top retained by type in a TS6 `--noEmit` heap (244 MB, 3.35 M objects): AST nodes 77 MB, checker links 30 MB (the
  link stores, lane 24D), binder (Symbol, symbolData, FlowNode, SymbolTable) 29 MB, strings 32 MB, other checker
  objects 23 MB, node lists 15 MB, dictionaries 10 MB. react-hook-form-tests (215 MB): AST 55, binder 40, checker 55,
  strings 27, node lists 15 MB.

**Structural size differences (not changed).** Most of the 1.2-1.3× live-heap ratio that remains:

| Object | tsgo (bytes) | tssharp (bytes) | why |
|---|---:|---:|---|
| `Identifier` | 56 | 64 | Go nodes come from per-kind arenas (no header, no size-class rounding); every .NET object has a 16-byte header |
| `PropertyAccessExpression` / `CallExpression` / `BinaryExpression` | 72 / 80 / 88 | 88 / 96 / 104 | same |
| `ParameterDeclaration` / `FunctionDeclaration` / `TypeReferenceNode` / `Token` | 96 / 168 / 48 / 32 | 112 / 176 / 64 / 48 | same |
| `Symbol` + data | 88 (one arena slot) | 96 (two objects) | |
| `FlowNode` | 32 (arena) | 48 | |
| `ObjectType` / `UnionType` / `LiteralType` / `Signature` | ~112 / ~208 / 80 / 80 | 112 / 160 / 80 / 80 | comparable |
| `ValueSymbolLinks` | 32 (pooled) + map entry | 48 + 8-byte page slot | comparable |
| source text | UTF-8 | UTF-16 | 2× for ASCII: TS6's texts are ~27 MB in C#, ~14 MB in Go |
| identifier text | a substring of the source (no copy) | a separate interned string | 129 K strings, 7.4 MB on TS6 |

With ~3.3 M objects the headers alone are ~50 MB on TS6. Closing that would take arena-allocated nodes and symbols
(structs in pooled arrays) or UTF-8 source text, both larger changes than this lane.

### Fixes

1. **`BufferPool<T>`** (Core/BufferPool.cs): `ArrayPool<T>.Shared` up to 1 MB per array; larger arrays are allocated
   and dropped, as in Go. Used by `OsVfs.ReadFile`, JSON parsing, the source-map data URL, invalid-UTF-8 decoding and
   `TextBuffer` (the printer's buffer).
2. **No file-sized buffer at all for hashing and writing.** `Xxh3.HashString128` of a string whose UTF-8 exceeds 1 MB
   now encodes and hashes it in 8 K-char chunks (bit-identical to `Hash128` of the whole encoding: same blocks,
   scrambles and last stripe; new unit test over chunk sizes, block/stripe boundaries, multi-byte characters and lone
   surrogates), and `WriteFile` encodes and writes large contents in 16 K-char chunks. A first version that allocated
   one exact-size array per large hash or write cost single-threaded TS6 emit one more gen2 GC; the chunked version
   allocates nothing per file.

Live heap at the peak (forced-GC probe), before → after: TS6 `-b src` 316 → 296 MB (single-threaded 266 → 239),
compiler emit 371 → 341 (311 → 284), `--noEmit` 310 → 282 (253 → 232), react-hook-form-tests unchanged (334 → 336, no
large files). `Memory used` (measured on be757cd against 2cf26d0, before the 24D merge): emit 351 → 300 MB, `-b` per-project floor 91 → 60 MB (parallel), 67 → 45 MB
(single-threaded).

Wall, CPU and peak RSS (`bench_ab.py`, main and new interleaved, medians; RSS min-max in brackets):

| Case, mode | runs | wall before | wall after | CPU before | CPU after | RSS before | RSS after |
|---|---:|---:|---:|---:|---:|---:|---:|
| TS6 `-b src`, parallel | 7 | 4.04 s | 3.95 s | 9.89 s | 9.95 s | 1263 [1041-1284] MB | 1043 [1025-1049] MB |
| TS6 `-b src`, single | 9 | 6.64 s | 6.59 s | 8.02 s | 7.90 s | 785 [780-837] MB | 775 [768-824] MB |
| TS6 compiler emit, parallel | 7 | 3.27 s | 2.90 s | 7.86 s | 7.68 s | 778 [746-803] MB | 773 [738-809] MB |
| TS6 compiler emit, single | 9 | 5.06 s | 5.15 s | 5.60 s | 5.82 s | 687 [667-716] MB | 635 [570-712] MB |
| TS6 `-p src/compiler --noEmit`, parallel | 7 | 1.62 s | 1.67 s | 3.94 s | 3.84 s | 530 MB | 524 MB |
| TS6 `-p src/compiler --noEmit`, single | 9 | 2.86 s | 2.76 s | 3.03 s | 2.97 s | 433 MB | 422 MB |
| react-hook-form-tests `--noEmit`, parallel | 7 | 1.81 s | 1.90 s | 5.98 s | 6.46 s | 714 MB | 717 MB |
| react-hook-form-tests `--noEmit`, single | 9 | 3.57 s | 3.51 s | 3.63 s | 3.56 s | 636 MB | 627 MB |
| ky `--noEmit`, parallel | 9 | 0.14 s | 0.15 s | 0.22 s | 0.22 s | 65 MB | 66 MB |

Wall and CPU are within noise: react-hook-form-tests runs no changed code (no large files, no hashing), and its
parallel series was -3 % in an earlier pair of the same builds. The RSS gain is small next to the live-heap gain
because the peak is set by the gen0 budget, below: removing 20-30 MB of live data mostly moves when the GCs happen.
On `-b src` in parallel, main had a second mode at ~1.28 GB (4 of 7 runs); the new build stayed at 1.03-1.05 GB.

### Gen0 budget: not changed

`scripts/bench_ab.py`, the after build (series marked * on the pre-merge build be757cd, which differs only in lane
24D), variants through the environment on the same binary: **nd** = default, **b128** / **b96** / **b64** =
`DOTNET_GCGen0MaxBudget` 128 / 96 / 64 MB per heap, **cons** = `DOTNET_GCConserveMemory=5`. Wall median (change vs nd)
/ peak RSS median:

| Run [runs] | nd | b128 | b96 | b64 | tsgo |
|---|---:|---:|---:|---:|---:|
| ky parallel [9]* | 0.12 s / 66 | 0.12 (-6 %) / 66 | 0.12 (-6 %) / 66 | | 0.12 / 51 |
| ky single [9]* | 0.14 s / 62 | 0.14 (+4 %) / 62 | 0.13 (-3 %) / 62 | | 0.12 / 47 |
| yjs-ts7 parallel [7]* | 0.56 s / 228 | 0.53 (-6 %) / 227 | 0.55 (-3 %) / 228 | | 0.49 / 131 |
| yjs-ts7 single [5]* | 1.16 s / 233 | 1.18 (+2 %) / 233 | 1.11 (-4 %) / 233 | | 0.82 / 122 |
| TS6 `--noEmit` parallel [7]* | 1.45 s / 520 | 1.48 (+2 %) / 520 | 1.60 (+10 %) / 520 | 1.52 (+4 %) / 520 | 1.35 / 293 |
| TS6 `--noEmit` single [5]* | 3.56 s / 419 | 3.40 (-5 %) / 423 | 3.43 (-4 %) / 421 | | 2.69 / 255 |
| TS6 emit parallel [5]* | 3.07 s / 750 | 3.08 (0 %) / 690 | 2.88 (-6 %) / 756 | | 2.42 / 488 |
| react-hook-form-tests parallel [7]* | 1.76 s / 713 | 1.63 (-7 %) / 570 | 1.47 (-16 %) / 573 | 1.70 (-3 %) / 589 | 1.64 / 386 |
| react-hook-form-tests parallel [9] | 1.63 s / 721 | 1.49 (-8 %) / 584 | 1.44 (-12 %) / 582 | | 1.36 / 392 |
| react-hook-form-tests single [5]* | 4.20 s / 636 | 4.08 (-3 %) / 636 | 4.48 (+6 %) / 529 | | 3.19 / 306 |
| react-hook-form-tests single [7] | 3.38 s / 636 | 3.82 (+13 %) / 636 | 4.00 (+18 %) / 525 | | 3.26 / 306 |
| TS6 `-b src` parallel [5]* (cons: 4.10 s, +3 % / 1141) | 3.98 s / 1043 | 4.10 (+3 %) / 1109 | 4.22 (+6 %) / 871 | 4.13 (+4 %) / 816 | 2.78 / 418 |
| TS6 `-b src` parallel [7] | 4.05 s / 1043 | 4.42 (+9 %) / 1107 | 4.38 (+8 %) / 883 | | 2.87 / 382 |
| TS6 `-b src` single [3]* | 6.96 s / 822 | 6.79 (-2 %) / 1015 | 6.66 (-4 %) / 897 | | 5.30 / 314 |
| TS6 `-b src` single [5] | 6.64 s / 784 | 6.32 (-5 %) / 857 | 7.17 (+8 %) / 909 | 6.38 (-4 %) / 722 | 5.03 / 382 |
| type-fest parallel [3] | 26.28 s / 6662 | 26.23 (0 %) / 6003 | 25.90 (-1 %) / 5931 | | 22.85 / 6128 |
| type-fest single [2] | 47.10 s / 5970 | 47.08 (0 %) / 5471 | 47.38 (+1 %) / 5291 | | 44.86 / 5238 |

- **No cap passes the ±3 % rule on the mid and large projects.** b96 costs 6-8 % on TS6 `-b` in parallel mode and
  6-18 % on react-hook-form-tests single-threaded; b128 costs 3-9 % on `-b` parallel and up to 13 % on
  react-hook-form-tests single-threaded.
- **A smaller gen0 budget does not reliably lower the peak.** It lowers it where the peak is gen0 garbage
  (react-hook-form-tests parallel -20 %, type-fest -10 %, `-b` parallel with b96 -15 %), but more gen0/gen1 GCs promote
  more short-lived data into gen2, which is only reclaimed by the next gen2 GC: b128 *raised* `-b src` to 1.1 GB in
  parallel and 0.86-1.0 GB single-threaded, b96 raised `-b` single-threaded by 9-16 %. On TS6 `--noEmit` and yjs no
  cap changes anything, because those runs allocate barely more than live + budget. GCConserveMemory only changes
  gen2 compaction and did nothing here (as lane 24A expected).
- **Many-core machines.** The budget is per heap and Server GC has one heap per core, so total gen0 is heaps × budget:
  4 × 200 MB here, up to 10-16 × 200 MB = 2-3.2 GB on the dedicated machines. There the minimum budget follows the real
  (16-36 MB) cache, so a heap's budget grows from ~16-60 MB towards 200 MB with its survival rate rather than starting
  at the maximum. Expect up to ~1.5× this VM's RSS on `-b src` (it allocates 1.4 GB, so with 3 GB of budget it would
  rarely collect: peak ≈ everything allocated) and little change on type-fest (live-dominated). A cap would bound that
  (b96: 1.5 GB on 16 cores) but, as above, buys the RSS with wall time and moves some of it into gen2. Not baked in;
  if RSS on a 10-16-core machine is out of line, measure there with `DOTNET_GCGen0MaxBudget=0x6000000` (the published
  binary honours it; checked with the probe's configuration dump) before changing the csproj.

## Lane 24F: parallel `-b`, and no collections in short runs

Started from TS6 `-b src`, the worst parallel case (1.48× tsgo). An earlier version of this document blamed the check
phase, from the `--extendedDiagnostics` times. That was wrong: the flag forces two full collections per project, which
stop the other builders too, so phase sums of a parallel `-b` are not usable. Timelines from `perf` (one lane
per thread) showed the actual causes.

### Causes

1. **Blocked builders took cores away.** Go hands the projects to 4 builder goroutines, and a builder waits until its
   project's upstreams are done. A blocked goroutine frees its processor; a blocked pool thread does not. While three
   builders waited for `compiler`, its 4 checkers had 3 threads, and one checker ran after another one had finished.
2. **Collections in the middle of a build.** A compiler keeps nearly everything until it is done, so these collections
   free little. Of a 0.35-0.4 s blocking gen2 pause, about 20 % is marking and the rest planning, relocating and
   compacting. A `-b` of TS6 spent 0.3-0.75 s in pauses, and gen2 collections in the background slowed the rest.
3. **Page faults and TLB misses.** Zeroing and mapping fresh memory was about 11 % of the CPU, in 4 KB steps.

What is left is the shape of the project graph: `checker.ts` is one 50,000-line file, so its checker finishes alone, and
five projects then follow each other. tsgo has the same tail.

### Changes

- **`Execute/Build/ReadyScheduler.cs`** (replaces Go's `rangeTasks` + `waitOnUpstream` when there are several builders):
  a project starts when its upstreams are done, so no builder ever waits. Among ready projects, the one with the longest
  remaining chain goes first (weight: number of root files). Reports stay in Go's order; each project buffers its output.
- **`Core/WorkGroup.cs`**: a thread that must wait does so on a `Task`, which the .NET pool sees, and it starts a replacement.
- **`Core/BatchHeap.cs`**: the process asks for no collection before it has allocated an eighth of the machine's
  memory, at most 2 GB (`GC.TryStartNoGCRegion`). Past that, collections run as before. Not in watch mode, and
  only in the executable, not for code that hosts the compiler. Up-to-date `-b` runs do not reach it.
- **2 MB pages** for the managed heap on Linux (`madvise(MADV_HUGEPAGE)`): distributions commonly grant them on request only,
  and .NET does not ask. Nothing changes on Windows and macOS.
- **`SymbolTable`** keeps each key's hash in its index: one hash per insert instead of three, none to clone or grow a
  table, and a probe compares hashes before it follows four references to a name. Merging `export *` tables keys
  collisions by position instead of building a string set and a string map of every name. The effect is below this
  machine's noise (CPU, best of 4 single-threaded `-b` runs: 6.50 → 6.30 s).

### Effect of each part (interleaved, medians)

| TS6 `-b src`, parallel, 8 runs | wall | CPU | RSS |
|---|---:|---:|---:|
| before | 4.08 s | 10.61 s | 1,014 MB |
| allowance + 2 MB pages | 3.17 s | 7.74 s | 1,361 MB |
| the same + scheduler and waits | 2.97 s | 8.14 s | 1,354 MB |
| tsgo | 3.15 s | 9.83 s | 387 MB |

| 2 MB pages on top of the allowance, 7 runs | off | on | tsgo |
|---|---:|---:|---:|
| TS6 `-b src` | 3.20 s | 2.78 s | 2.91 s |
| TS6 `src/compiler --noEmit` | 1.43 s | 1.37 s | 1.45 s |
| react-hook-form-tests `--noEmit` | 1.38 s | 1.20 s | 1.64 s |

The scheduler alone, with collections still on, made no measurable difference, and on vscode-languageserver-node's `-b`
(small projects) it makes none now (2.43 against 2.51 s).

### What the allowance costs

- **Memory:** `-b` of TS6 peaks at 1.35 GB instead of 1.0 GB, vscode-languageserver-node at 1.2 GB instead of 0.75 GB. Single
  projects grow by 0-15 %, and type-fest (over 6 GB either way) not at all. On a machine that is already short of
  memory, or has little (below 512 MB), it is off.
- **Start-up:** about 10 ms for 2 GB. It starts only when a compilation starts.
- **An allowance that is too small** still helps (600 MB: vscode `-b` 2.81 → 2.57 s). One attempt with 800 MB on TS6 `-b` had
  a longer pause later (0.7 s) and no gain.

Tried and dropped: `GCLatencyMode.Batch` and `GCgen0size` (within noise), and a larger minimum pool size (superseded by the
scheduler).

### Thread stacks

Only the main thread had a 256 MB stack. Parallel checkers run on pool threads with the platform's default, and
`binderBinaryExpressionStress.ts`, one of TypeScript's own tests, crashed the process at 1.5 MB, the default of a
NativeAOT program on Windows. `System.Threading.DefaultStackSize` in the CLI's project file now gives every thread 256 MB
of address space. Checked on Linux with the default limited to 1 and 1.5 MB; on Windows it has no effect, there `IlcDefaultStackSize` does it (M8.md, 3.3).

## Lane 36: slow answers and memory of the language server

4 cores, `scripts/bench_lsp.py`, all servers taking turns. "Before" is the server on the real project system (lane L9).
Series differ by up to 30 % because of the machine, so compare numbers only within one table.

### Causes

1. **The slowest answers, 0.3-0.6 s, were garbage collections.** In one series of 162 diagnostics, 9 requests contained a
   pause of more than 5 ms, together 1.35 s, up to 360 ms each. Without them there is no answer above 0.2 s. Nothing else
   stood out: no waiting for locks, 1-2 ms in the queue, 1 ms to create a checker, 7-12 ms to update the program.
2. **The collections were slow because dead checkers survived them.** The live heap is about 160 MB and does not grow with
   edits, but short collections (gen0, gen1) promoted 130-370 MB. Some hash tables of a checker (types of string literals,
   relations, links) are larger than 85 KB, so they were in the large object heap, which only a full collection
   frees. Until then, a dead table keeps everything alive that it refers to: the whole old checker and its program.
3. **Large allocations also started background collections**, which take a core or more from the requests that run meanwhile.
4. **Fresh memory costs page faults**: up to 4,900 per answer (19 MB, 5-15 ms). There are almost none if memory is reused.

### Changes

- `System.GC.LOHThreshold` is 1 MB: those tables are ordinary objects.
- `System.GC.Gen0MaxBudget` is 128 MB per core. The default here was 200 MB.
- `Lsp/HeapTrimmer.cs` collects between requests: 10 ms after an answer, if more than 100 MB were allocated since the last
  collection. This takes 20-55 ms. After a project was loaded, it collects the whole heap up to three times
  (80-200 ms each), so that later short collections do not look at the project again. It waits for a gap of 100 ms
  for that, or until another 100 MB have been allocated.

### Result

`src/compiler` only, 5 rounds of 40 edits; p50 / p95 / max in ms:

| Operation | tsgo | before | after |
|---|---:|---:|---:|
| `didOpen` to first hover | 285 / 528 / 528 | 207 / 243 / 243 | 191 / 207 / 207 |
| Edit to hover | 15 / 24 / 64 | 18 / 22 / 27 | 16 / 22 / **148** |
| Edit to completion | 15 / 59 / 72 | 20 / 54 / 103 | 15 / 45 / 130 |
| Edit to diagnostics | 108 / 157 / 190 | 109 / 168 / **423** | 100 / 138 / 152 |
| Edit to hover, then diagnostics | 108 / 157 / 186 | 109 / 184 / **541** | 101 / 134 / 175 |
| References, first | 8 / 10 / 10 | 8 / 10 / 10 | 8 / 9 / 9 |
| Memory after the edits, median | 283 MB | 986 MB | 490 MB |

All of TypeScript 6 with its referenced projects, 4 rounds of 30 edits:

| Operation | tsgo | before | after |
|---|---:|---:|---:|
| `didOpen` to first hover | 208 / 208 / 208 | 174 / 201 / 201 | 127 / 227 / 227 |
| Edit to hover | 12 / 17 / 35 | 15 / 18 / 23 | 15 / **24** / 88 |
| Edit to completion | 14 / 34 / 51 | 18 / 39 / 74 | 15 / **48** / 88 |
| Edit to diagnostics | 85 / 120 / 133 | 98 / 158 / **316** | 93 / 129 / 149 |
| Edit to hover, then diagnostics | 92 / 122 / 150 | 100 / 155 / **412** | 94 / 129 / 140 |
| References, first | 226 / 234 / 234 | 177 / 190 / 190 | 169 / 179 / 179 |
| Memory after the edits, median | 323 MB | 1,002 MB | 470 MB |

**What got worse:** p95 of hover and completion in the larger project, by 6 and 9 ms, to 1.4 times that of tsgo. One or two of the first hovers after a project was loaded take 100-150 ms, because they wait for one of the
collections that follow the load. These are short series, and the script types 50 ms after each answer, from the first moment on. With 150 ms between
answers, p95 of hover in `src/compiler` was 23 ms (tsgo: 21), but the slowest hover still took 128 ms.

The command line, paired runs before/after: TypeScript 6 `-b src` -0.9 % (standard error 1.6, n = 26), react-hook-form-tests
-7.5 % (1.1, n = 36), TypeScript 6 `src/compiler` single-threaded -4.2 % (0.9, n = 9), type-fest -1.7 % (1.3, n = 4).

### Memory against speed

Each block is one series. The first two and the last had a threshold of 3 MB, before 1 MB was chosen.

| Setting | Memory after the edits | Effect on times |
|---|---:|---|
| Collect after 50 / **100** / 200 MB (64 MB budget, `src/compiler`) | 379 / 400 / 485 MB | none measurable: diagnostics p95 104 / 111 / 102 ms |
| Budget 64 / **128** / 200 MB, `src/compiler` | 401 / 503 / 505 MB | diagnostics: none measurable |
| Budget 64 / **128** / 200 MB, all of TypeScript 6 | 464 / 481 / 501 MB | first references 237 / 159 / 174 ms (tsgo 250-330) |
| Threshold 85 KB / 512 KB / **1 MB** / 3 MB, `src/compiler` | 532 / 554 / 482 / 500 MB | diagnostics after a hover, p95 161 / 120 / 107 / 109 ms |
| Budget 32 MB and collect after 50 MB, against 64 and 100 | 320 against 406 MB | first hover 254 against 188 ms; pauses of up to 105 ms in requests are back |

After 30 s without a request, memory is about 195 MB in every configuration (tsgo: 194-258 MB).

### What did not help

- **A threshold of 3 MB** is slightly better for the server (p95 by about 10 ms), but `tsc -b src` took 5.5 % longer (standard
  error 1.6, n = 24), and with 256 KB to 1 MB 3 % less. Three series of 6 to 10 runs had not been enough to notice.
  A likely reason is that the collector's regions are 4 MB, so that arrays of 2-3 MB leave parts of them empty.
- **`System.GC.ConserveMemory` = 5 and collections without a background thread**: no difference in memory or times.
- **No collections at all while a project loads** (400 MB allowance): first hover 142 instead of 165 ms, but 865 MB are
  committed, and p95 does not change. **2 MB pages** without it: only 40 MB become huge, because the collector commits
  memory in small steps.
- **Collecting only after longer pauses**: whoever types without pause never gets one, and is then interrupted.
- **A smaller gen0 budget alone.** The experiments after L8 found no effect partly because `GCgen0MaxBudget` is not a
  setting: the variable is `DOTNET_GCGen0MaxBudget`, and names are case-sensitive on Linux.

An edit followed by diagnostics still allocates 16 MB. No type or place dominates: the largest is the text of the changed file (5 %),
then identifiers, symbol and type arrays, and hash tables that grow.

### Start-up

`tssharp --version` went from 8.2 to 9.7 ms when the language server was added (tsgo: 6.8). NativeAOT
stores its type descriptions without addresses, and fills in all of them at every start: 4.5 MB now, 3.1 MB before. That
is about 1,100 of the 1,550 page faults, and fits the 360 that were added.

| Build | `--version`, p50 | Page faults | File |
|---|---:|---:|---:|
| as it is | 9.7 ms | 1,548 | 22.2 MB |
| `IlcDehydrate=false` | 9.2 ms | 1,590 | 29.0 MB |
| and `PositionIndependentExecutable=false` | **5.3 ms** | 457 | 24.1 MB |

The last one is not adopted, but an open question (docs/M8.md, section 6). The linker then writes the addresses,
and the system loads only the pages that are used. But the program is always at the same address, which makes some attacks
on memory errors easier. tsgo is built like that, as Go does by default. Tested on Linux only. Compile times of whole projects
did not change measurably.
After changing one of these properties, delete `artifacts/bin/TsSharp.Cli/release_linux-x64/native`: the linker is not run again
otherwise.

## Live heap

State, open points and tools: [LIVE-HEAP.md](LIVE-HEAP.md).

What a garbage collector cannot free: the data that is still reachable at the peak. Before = main 7f7f1b8, after = the seven
changes below. Live heap: a JIT build, `--singleThreaded` unless noted, with a forced full compacting collection each time another
20 MB have been allocated; the largest value of one run. It does not depend on the load of the machine.

| Project | before | after | change |
|---|---:|---:|---:|
| TypeScript 6 `-p src/compiler --noEmit` | 235.7 MB | 205.6 MB | -13 % |
| same, parallel (every 40 MB) | 294.9 MB | 247.6 MB | -16 % |
| TypeScript 6 compiler, emit | 298.8 MB | 260.5 MB | -13 % |
| TypeScript 6 `-b src` | 247.7 MB | 219.1 MB | -12 % |
| react-hook-form-tests `--noEmit` | 290.3 MB | 253.2 MB | -13 % |
| same, parallel (every 40 MB) | 336.0 MB | 300.4 MB | -11 % |

tsgo's own number for the first row is 183 MB ("Lane 24E"; its `Memory used`, measured in another way).

### Where the memory was (TypeScript 6 `--noEmit`, 3.53 million objects, 237 MB)

| Data | MB | what a walk over the heap showed |
|---|---:|---|
| AST nodes (1.07 million) | 75.3 | identifiers 26.0; 8 bytes of cached subtree facts, always zero without emit |
| strings | 32.4 | source text 23.8 as UTF-16; 130,322 strings, of which 52,959 distinct |
| symbols and their data, one object each | 15.7 | 60,000 of 206,000 symbols share the data of another |
| node arrays | 10.2 | 212,000 of 282,000 have one element, which takes 32 bytes |
| links of value symbols, nodes, types, signatures | 28.6 | one object per entry, 16 bytes of header for 8 to 32 bytes of data |
| smaller side tables, in dictionaries | about 8 | 24 to 32 bytes of table for each entry besides its object |
| symbol tables: indexes | 5.2 | about 15 % of the slots used |
| flow nodes | 5.7 | two reference fields, never both used |

### Changes

One commit each: links as structs in arenas; symbol tables without a List, with 4-byte slots and clones of the right size; a symbol
and its data as one object, as in Go; one field for the antecedents of a flow node; id and kind of a node in one word, with subtree
facts and token flags in the space this leaves; one string for a name in all files that are parsed at the same time; cache entries
of 24 bytes instead of 32.

Links are references to structs now. `var links = store.Get(node)`, the way Go writes it, would copy the struct and lose what is
written to it; a unit test reads the sources and refuses it.

## Profiling recipes

```
# CPU, NativeAOT (Linux; perf from linux-tools-generic works on other kernels, e.g. /usr/lib/linux-tools/6.8.0-163-generic/perf):
# symbols come from tssharp.dbg. Run in a copy of the project: composite projects write .tsbuildinfo even with --noEmit
perf record -F 1999 -g -o run.data -- OUT/bin/tssharp/tssharp -p . --noEmit --singleThreaded
python3 scripts/perf_summary.py run.data --inclusive --gc-sites      # categories, top methods, GC trigger sites
# tsgo
OUT/bin/tsgo -p . --noEmit --pprofDir prof && go tool pprof -top prof/*cpuprofile.pb.gz
go tool pprof -sample_index=alloc_space -top prof/*memprofile.pb.gz
# GC events and allocation by type: JIT build (dotnet build src/TsSharp.Cli -c Release), with
# System.Diagnostics.Tracing.EventSource.IsSupported set to true in a copy of its runtimeconfig.json
dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x1:5 -o run.nettrace -- <jit>/tssharp -p . --noEmit
dotnet run --project tools/traceana -c Release -- run.nettrace 40   # GC counts/pauses, allocation by type
# allocation by (type, allocating method), e.g. closures only; trace with DOTNET_JitObjectStackAllocation=0 set
dotnet run --project tools/traceana -c Release -- run.nettrace 60 --sites closures
# each collection of the language server, with its cause, its pause and what kept the survivors alive; also works for an AOT
# build with -p:EventSourceSupport=true
DOTNET_EnableEventPipe=1 DOTNET_EventPipeConfig=Microsoft-Windows-DotNETRuntime:0x1:4 DOTNET_EventPipeOutputPath=run.nettrace <server>
dotnet run --project tools/traceana -c Release -- run.nettrace --gcs
dotnet run --project tools/traceana -c Release -- run.nettrace 40 --sites large   # who allocates large objects
# GC variants. The default build is Server GC with DATAS off; DOTNET_gcServer is ignored by NativeAOT, the other
# DOTNET_GC* variables (hex values) override the baked settings. A Workstation build for comparison:
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -o OUT/aot-ws -p:ServerGarbageCollection=false
python3 scripts/bench.py --projects WORKDIR/src --out OUT2 --skip-build --tsgo OUT/bin/tsgo --tssharp OUT/aot-ws/tssharp
python3 scripts/bench_ab.py --projects WORKDIR/src typescript6 compiler-noemit parallel --json ab.json \
    nd=OUT/bin/tssharp/tssharp datas=OUT/bin/tssharp/tssharp:DOTNET_GCDynamicAdaptationMode=1 \
    b64=OUT/bin/tssharp/tssharp:DOTNET_GCGen0MaxBudget=0x4000000 ws=OUT/aot-ws/tssharp tsgo=OUT/bin/tsgo
# Live heap by type and retainer: JIT build as above, then (dotnet tool install -g dotnet-gcdump)
dotnet-gcdump collect -p <pid> -o run.gcdump && dotnet-gcdump report run.gcdump   # types by size; dominators: TraceEvent
# tsgo's heap at every GC (third number of "a->b->c MB" is the marked live heap)
GODEBUG=gctrace=1 OUT/bin/tsgo -p . --noEmit
# GC threads of a running compile (Server GC: one ".NET Server GC" and one ".NET BGC" thread per heap):
cat /proc/$(pgrep -n tssharp)/task/*/comm | sort | uniq -c
```

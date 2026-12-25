# Status

All parts of the plan ([PLAN.md](PLAN.md)) are done: the compiler with `--build` and `--watch`, the language server and the
API. How it got here is in [HISTORY.md](HISTORY.md).

## What was checked

On Linux x64, 2026-12-24. Every comparison is byte for byte, against TypeScript's own reference files or against the
output of tsgo 7.1.2 (TypeScript's compiler, written in Go).

| Check | Result |
|---|---|
| Compiler tests of TypeScript: errors, types, symbols, output, source maps | 55,476 of 55,479 ([SCOREBOARD.md](SCOREBOARD.md)); the other 3 are one test file with invalid UTF-8 |
| Command line, `--build` and `--watch` tests of TypeScript | 775 of 775 |
| Language service tests of TypeScript ("fourslash") | 4,243 of 4,243, in process and through the server |
| API tests of the npm package `typescript` | 1,254 of 1,254, without the 8 about its WebAssembly build |
| Eight open-source projects ([DIFFERENTIAL.md](DIFFERENTIAL.md)) | 57 command lines on 2026-12-22, all identical to tsgo; 42 of them again since, before every merge |
| Speed against tsgo | [BENCHMARKS.md](BENCHMARKS.md) |

Everything that is known to differ from tsgo is in [KNOWN_DIFFS.md](KNOWN_DIFFS.md).

## Open

- **Windows and macOS.** The current version has not been tested there. The code that watches files for changes on these
  systems (`FsWatch/WindowsBackend.cs`, `FSEvents.cs`, `Kqueue.cs`) has never run, and the `fsevents_darwin_*_test` files are
  not ported.
- **VS Code.** The language server passes its tests, but has not been used in a real editor yet. Steps: [M8.md](M8.md), 5.2.
- **Memory.** `--build` needs several times the memory of tsgo, the language server about 1.5 times while typing.
- **Not ported:** profiles (`--pprofDir` and the requests for them) and the WebAssembly build.
- Decisions: [M8.md](M8.md), section 6.

## Continuing the work

1. Read this file from `origin/main`, then [PORTING.md](PORTING.md) and [DESIGN.md](DESIGN.md). Set up the machine as in
   [CONTRIBUTING.md](../CONTRIBUTING.md); on Linux `bash scripts/cloud_setup.sh` does it.
2. Take something from "Open". Before a longer piece of work, add a line under "In progress" with its branch
   (`wip/<name>`), and push that to `main`, so that nobody does it twice.
3. Commit and push small steps to the branch. When the checks of CONTRIBUTING.md pass, merge it into `main` with
   `git merge --no-ff` and update this file.
4. GitHub Actions stay off: no workflow files, and no proposals to add some. The checks run locally, before every push.

### In progress

**Paused on 2026-12-25 by the owner.** All work is pushed; the last commits marked "WIP, paused" were not built or tested.

A garbage collector made for this program, and less work for it. Nothing is merged yet.

| Branch | What | State | Next |
|---|---|---|---|
| `wip/gc` | the collector (`src/TsSharp.Gc`): does not move objects, marks with several threads, fills exact gaps | works; last measured version 39a6be1 | finish the fixes for `docs/GC-FINDINGS.md` (on `wip/gc-tests`); where are the 21 % of time on `-b`; type-fest needs too much memory; when to collect |
| `wip/gc-tests` | `tests/TsSharp.GcStress`, faults on purpose, findings | found five mistakes | a report "reference to a dead object", seen once with 9872fc2: find it or explain it; test the linked-in build |
| `wip/gc-runtime` | the collector linked into the program, without write barriers and object headers | builds and runs | paired timings of the four builds |
| `wip/gc-bench` | `scripts/bench_gc.py`, `docs/GC-BASELINE.md` | first series done | linked-in build on TypeScript 6, type-fest with times |
| `wip/gc-refcount` | would reference counting work? | census and cost in progress | finish the document |
| `wip/gc-design`, `wip/gc-study` | `docs/GC.md`, `docs/GC-HEAP-STUDY.md` | finished | - |
| `wip/live-heap` | 11-13 % less live data, seven commits | unit tests and execute folder `tsc` pass | the other execute folders, differential, scoreboard, timing, then merge |
| `wip/live-heap-ns`, `wip/live-heap-text` | lists of one node without an array; source text in one byte per character | written; a proof | build with tests, after `wip/live-heap` |
| `wip/span-data`, `wip/span-checker` | structures built around spans: front end and printer; checker | prototypes | build, compare output, measure each idea by itself |

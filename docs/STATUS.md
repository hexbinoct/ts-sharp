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

On Windows 11 x64, 2026-12-26, in the same way:

| Check | Result |
|---|---|
| Unit tests | 11,492: none fails, 31 are skipped (other systems, or inputs that have to be made first). The tests of the file watcher run on the real one |
| Compiler tests | 55,476 of 55,479, the same as on Linux |
| Command line, `--build` and `--watch` tests | 775 of 775 |
| Language service tests | 4,243 of 4,243, in process and through the server |
| Open-source projects | all 57 command lines on the eight projects are identical to tsgo ([DIFFERENTIAL.md](DIFFERENTIAL.md)) |
| By hand, side by side with tsgo 7.1.2 | `-w` and `-b -w` while files and folders are changed, renamed and deleted; drive letters in both cases, `\\server\share`, long paths, names that differ only in case, links and junctions; the language server through standard input and output, and its API through a named pipe: all the same |
| VS Code 1.151 with the extension of TypeScript 1.1.0 ([M8.md](M8.md), 5.2) | starts `tssharp` and gets its answers without an error; not used for real work yet |

It found five mistakes, all fixed: threads had stacks of 1.5 MB, so one of TypeScript's own tests crashed the program; the file watcher corrupted
the heap; a watch ended together with the thread that had started it; a named pipe did not exist before the first `Accept`; and, **on all systems, `--build
--watch` missed changes in time zones east of UTC**.

Everything that is known to differ from tsgo is in [KNOWN_DIFFS.md](KNOWN_DIFFS.md).

## Open

- **macOS.** The current version has not been tested there. The code that watches files for changes
  (`FsWatch/FSEvents.cs`, `Kqueue.cs`) has never run, and the `fsevents_darwin_*_test` files are
  not ported.
- **VS Code.** The language server starts and answers in the real editor (Windows), but has not been used for work yet. Steps: [M8.md](M8.md), 5.2.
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

A garbage collector made for this program, and less work for it. The first branch, `wip/live-heap` (8-14 % less peak memory, [LIVE-HEAP.md](LIVE-HEAP.md)), is merged. The branches `wip/live-heap-*` and
`wip/span-checker*` go on on a Mac ([MAC.md](MAC.md)), `wip/span-data` on Windows ([WINDOWS.md](WINDOWS.md)).

| Branch | What | State | Next |
|---|---|---|---|
| `wip/gc` | the collector (`src/TsSharp.Gc`): does not move objects, marks with several threads, fills exact gaps | works; last measured version 39a6be1 | finish the fixes for `docs/GC-FINDINGS.md` (on `wip/gc-tests`); where are the 21 % of time on `-b`; type-fest needs too much memory; when to collect |
| `wip/gc-tests` | `tests/TsSharp.GcStress`, faults on purpose, findings | found five mistakes | a report "reference to a dead object", seen once with 9872fc2: find it or explain it; test the linked-in build |
| `wip/gc-runtime` | the collector linked into the program, without write barriers and object headers | builds and runs | paired timings of the four builds |
| `wip/gc-bench` | `scripts/bench_gc.py`, `docs/GC-BASELINE.md` | first series done | linked-in build on TypeScript 6, type-fest with times |
| `wip/gc-refcount` | would reference counting work? `docs/GC-REFCOUNT.md` | finished: no | - |
| `wip/gc-design`, `wip/gc-study` | `docs/GC.md`, `docs/GC-HEAP-STUDY.md` | finished | - |
| `wip/live-heap-ns`, `wip/live-heap-text` | lists of one node without an array; source text in one byte per character | written; a proof | build with tests |
| `wip/span-data-review` | less work in the front end and printer (continues `wip/span-data`) | on Windows, with `main` merged and the hash changed: scoreboard and command line tests in Debug pass | each idea measured alone (`wip/span-data-switches` has the switches), parallel timing |
| `wip/span-checker-clean` | lookups by span in the checker | unit tests pass | all other checks, parallel timing |

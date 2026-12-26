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

With the garbage collector made for this program, the default on Linux x64 since 2026-12-26: the compiler tests, the 775 command line tests, 78 command lines on eight projects and 85,348 questions to the API
have the same results.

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
- **Memory where the program has .NET's collector** (everywhere but on Linux x64): `--build` needs several times the memory of tsgo, and the language server about 1.5 times while typing. With the
  program's own collector `--build` is level with tsgo. Windows is next.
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

Less work and memory for the program. `wip/live-heap-*` goes on on a Mac ([MAC.md](MAC.md)), the rest is on the Linux machine.

The garbage collector made for this program is the default on Linux x64 (`-p:TsSharpGc=false` for .NET's): start with [GC-SHOWCASE.md](GC-SHOWCASE.md); for the language server, [GC-LSP.md](GC-LSP.md). The branches `wip/gc`,
`wip/gc-tests`, `wip/gc-runtime`, `wip/gc-bench`, `wip/gc-refcount`, `wip/gc-design` and `wip/gc-study` are finished.

| Branch | What | State | Next |
|---|---|---|---|
| `wip/checker-lookups` | tags in `SymbolTable`, and points 7 and 8 of [SPAN-CHECKER.md](SPAN-CHECKER.md), section 6 | written and reviewed | checks and timings, together with the next two in `wip/next-batch` |
| `wip/less-garbage` | objects that nobody keeps ([WINDOWS.md](WINDOWS.md), part 4), and memory of `-b` with .NET's collector | written and reviewed | as above |
| `wip/gc-next` | our collector: allocation from gaps, the peak of `-b`, idle memory in the language server | locks, weak references and the check of a new .NET version are merged; the rest goes on on Linux | |
| `wip/gc-windows` | our collector on Windows x64 (decided 2026-12-26) | written; passes the stress tests as a Windows program under Wine; nothing has run on Windows | **a Windows machine**: the guide in `docs/GC-WINDOWS.md` of that branch |
| `wip/lsp-latency` | hover, completion and errors in the language server: where tsgo answers sooner | written and reviewed | as above, and why the first errors after loading can take twice as long |
| `wip/live-heap-ns`, `wip/live-heap-text` | lists of one node without an array; source text in one byte per character | written; a proof | build with tests |

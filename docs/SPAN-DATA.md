# Data layout and the front end

Research of 2026-12-25 on branch `wip/span-data`, on top of `wip/live-heap` (f9aaa77). The question was which structures built
around `Span<T>` would make scanner, parser, binder, printer and the data between them faster. For each idea this page has its limit
(the share of a run it could save at most, taken from a profile before any code was written), what was built, and what came out.

**State: not merged.** The kept ideas are on this branch, one commit each. It was reviewed ([SPAN-DATA-REVIEW.md](SPAN-DATA-REVIEW.md)), and `main` of 2026-12-26 is merged into it.
All checks passed on Windows, see "Checks". What is left: each idea measured by itself, parallel runs, type-fest. `wip/span-data-switches` has the switches and
`scripts/measure_windows.py` for that.

## Where the time goes

Profiles of the NativeAOT build (`perf`, CPU clock at 2.5 kHz, one run each, single-threaded, main before this work). Milliseconds of
CPU time; a sample counts for the phase of its innermost reading, writing, parsing, binding, printing or transforming frame.

| | TS6 `src/compiler --noEmit` | TS6 `src/compiler`, emit | TS6 `-b src` | vscode-languageserver-node `-b` | react-hook-form-tests, emit | ky, emit |
|---|---:|---:|---:|---:|---:|---:|
| check | 1,929 | 1,911 | 3,892 | 2,749 | 2,375 | 43 |
| scan and parse | 236 | 242 | 461 | 230 | 180 | 35 |
| transform to JavaScript | | 753 | | 174 | 198 | 10 |
| print | | 990 | 150 | 258 | 315 | 14 |
| declaration files (or their errors) | 175 | 188 | 368 | 88 | 68 | 10 |
| bind | 106 | 107 | 212 | 80 | 76 | 15 |
| read files | 14 | 14 | 36 | 23 | 14 | 4 |
| write files | | 45 | 95 | 61 | 76 | 11 |
| the rest | 54 | 64 | 380 | 303 | 75 | 28 |
| **total** | 2,515 | 4,315 | 5,596 | 3,967 | 3,376 | 168 |

Scanning and parsing together are 5 to 9 % of a run (21 % of the small ky), and binding is 2 to 4 % (9 % of ky). Of the parser's
236 ms on TypeScript 6, 93 ms are the parser's own code, spread over many functions; the scanner with its vectorized searches and the
interning of names takes 66 ms, allocation with its page faults 30 ms, write barriers and casts 20 ms. So no data structure of the
front end can save more than 1 or 2 % of such a run. Printing and transforming are the larger part, and there much of the time went
into work that Go does as well, but that is not needed.

## How it was measured

Rounds of all variants in one binary, forward and then backward (A B C C B A), with the base a second time ("base again") to see
what cannot be seen. The figure is the median over the rounds of the ratio to the base, with a 95 % bootstrap interval of 4,000
samples; it was decided on before the first of these series. A round is dropped if other processes used a quarter of a core or more
during one of its runs. All runs are NativeAOT, single-threaded, from a fresh copy of the project.

## Kept

"Without it" is the change of the CPU time when only that idea is switched off, in a build that had all of them (and the table of
identifiers, see below). n is the number of rounds. The base against itself showed between -0.9 and +0.9 % in these series, with
intervals of up to ±3 %.

| Idea (commit) | Limit, from the profile | Case, one thread | Without it | n |
|---|---|---|---:|---:|
| Marks in the node instead of lookups in the seven tables of `EmitContext` (9f432a7) | 9 % (TS6 emit) | TS6 `src/compiler`, emit | +8.1 % [6.6, 9.9] | 8 |
| No walks through files with nothing to collect for the declaration file (4abe8ab) | 3.5 % | TS6 `src/compiler --noEmit` | +5.6 % [2.6, 9.9] | 10 |
| | | TS6 `src/compiler`, emit | +3.7 % [2.0, 4.6] | 8 |
| Module format of a file looked up once (5e2c542), and the faster hash of paths (a77c395) | 5 % | vscode-languageserver-node `-b` | +6.2 % [4.8, 9.6] | 10 |
| The faster hash alone (a77c395) | 5 %, before 5e2c542 | vscode-languageserver-node `-b` | +1.3 % [0.0, 3.3] | 9 |
| Line lookups, direct calls to the writer, names, source map digits, all four (08ae739, d3211dc, 107683d, 83eaa82) | 4 % | TS6 `src/compiler`, emit | +4.4 % [2.8, 6.1] | 8 |
| No comment, by one character; `SkipTrivia` returns at once (4b4f860) | 2 % | TS6 `src/compiler`, emit | +2.0 % [0.3, 5.1] | 8 |
| Library files decoded in place (b3900e9) | 2 % (ky) | ky, emit | +2.1 % [1.4, 3.6] | 34 |

- The walks show more than their limit in `--noEmit`. The profile counts only their own time, and the interval includes the limit.
- **Weak:** the hash of paths touches zero and has not been tried on TS6 `-b src`, where more of the hashing remains. The four ideas of
  the third-last group have no number of their own. Drop what shows nothing when measured alone.
- **Memory:** with the stream, ky's peak RSS of 75 MB is 8 % higher; without the cached module format, that of
  vscode-languageserver-node 3.6 % higher; with the walks, TS6 `--noEmit` 2.5 % higher.
- 08ae739 also has a vectorized search for line starts, which was on in all variants, so it has no number. It was 27 ms of 4,315 ms.

All ideas together, against the base f9aaa77. Two builds, both with the table of identifiers. CPU time, single-threaded. These
series ran before the method above was decided on: base and new took turns, always in this order.

| Case | first build, mean of the paired ratios ± 95 % (n) | second build, fastest third of the runs [95 %] (n) | second build, mean ± 95 % |
|---|---:|---:|---:|
| TS6 `src/compiler`, emit | thrown away, other work ran | -12.1 % [-17.7, -6.3] (11) | -11.7 ± 5.1 % |
| TS6 `-b src` | -9.3 ± 3.6 % (4) | -9.6 % [-13.7, -8.8] (7) | -6.5 ± 12.8 % |
| vscode-languageserver-node `-b` | -9.5 ± 1.4 % (6) | -11.0 % [-15.4, -3.1] (7) | -11.4 ± 13.3 % |
| react-hook-form-tests, emit | -6.1 ± 1.9 % (6) | -8.8 % [-17.2, +0.1] (6) | -2.2 ± 27.7 % |
| yjs, emit | | -4.9 % [-8.3, -0.8] (11) | -7.4 ± 14.9 % |
| ky, emit | -6.6 ± 1.3 % (14) | -6.1 % [-10.6, -1.9] (14) | -4.2 ± 7.7 % |
| TS6 `src/compiler --noEmit` | too few undisturbed rounds | -5.6 % [-14.5, 0.0] (10) | -5.7 ± 13.5 % |

The second series ran while the machine varied by 20 % within a minute, and the fastest third was chosen after that was seen, so
the first build's column and the switches above are the better evidence. Not measured: parallel runs, type-fest, the language server.

### Why the output cannot change

- **The two walks for declaration files** (`DeclarationTransformer.transformSourceFile`). `visitCJSExportAssignments` acts only on
  assignments to `module.exports`, and only if the file has a `CommonJSModuleIndicator`; without one the walk is skipped.
  `visitNestedExpression` acts on `exports.x =` and `Object.defineProperty(exports, ...)` under the same condition, and on expando
  assignments (`f.x = 1`), where `transformExpandoAssignment` returns at once unless the symbol of the assignment has
  `SymbolFlags.Assignment`. Only the binder gives an assignment its symbol, and a symbol of the file that flag, both in
  `addDeclarationToSymbol`, which now sets `SourceFile.HasAssignmentDeclarations` at the same time. When the checker merges symbols of
  several files, it does so in copies. `SourceFile.copyFrom` copies the new field. Otherwise both walks restore the diagnostic
  context that they change and return every node as it is, so `VisitEachChild` creates nothing.
  Tests: `DeclarationWalkTests` (CommonJS exports in nested blocks, nested `module.exports =`, expandos in a block, in a namespace,
  with `["x"]`, on a hidden function, and a file with none; the expected texts are tsgo's). A Debug build still makes the skipped
  walks and fails if they find something, so every test of a Debug build checks it.
- **The marks** (`NodeMark`, `NodeTable`). A mark is set with an atomic operation before the entry is written, never cleared, and
  shared by all `EmitContext`s, so it only means "maybe". A Debug build checks that a node without the mark has no entry.
  `NodeMarkTests` has several threads that mark nodes and assign ids at the same time.
- **The module format** (`Program.getFormatInputs`). Everything it depends on is fixed when the `Program` is complete. A slot is an
  object that is written at once, and is used only if its file is the one that was asked for.
- **The hash of paths.** No order depends on it: `Dictionary` and `HashSet` list entries as they were added. `toFileIdListId` leaves
  out a sort only if all files have an id already, and then the order has no effect.
- **Comments and trivia.** `hasNoCommentAt` answers only if the first character that is no space, tab or line break is ASCII and
  cannot start a comment or a shebang line.

### Where this leaves the structure of the Go sources

The walks and the tables are marked `DIVERGENCE` in the code. If a later version of tsgo lets these visitors act on more, the
conditions have to be checked again; the Debug build finds it if a test covers it. A new map in Go's `EmitContext` belongs here as a
`NodeTable`. The rest is inside of functions that keep their names and callers.

## Built, measured and dropped: a table of identifiers

`Scanner/IdentifierTable.cs` with its test is in the history (eb2095e). It loads 16 characters at once, finds the end of the
identifier with `Vector128`, and uses its up to 15 bytes, in two registers, as hash and key of one table with keywords, tokens and
strings: no loop, no call, no look at the string. Limit: 1 to 2 % (all of the scanner is 66 of 2,515 ms on TS6). Result with the
table switched off: vscode-languageserver-node `-b` +0.4 % [-0.9, 2.2] (n = 10), ky +0.3 % [-2.3, 2.0] (35), TS6 `--noEmit`
+0.6 % [-1.5, 2.8] (10). The base against itself showed as much. Not worth 140 lines. It may be different on another processor, but
the limit is much the same.

## Ideas that were dropped before any code was written

| Idea | Limit | Why |
|---|---|---|
| Node lists, and lists of symbols, as slices of shared pages | 0.5 % of the live heap, under 0.1 % of the time | 211,650 of the 281,838 node arrays in TypeScript 6 (`--noEmit`) have one element, and `wip/live-heap` stores these without an array. The other 70,000 take about 4 MB of 237 MB. A page would save their 24 bytes of header and length, 1.6 MB, and need a start and a length in each list instead. |
| Positions, flags and ids of nodes in arrays of their own | none found | It pays for passes that need nothing else. There is none: binder, checker and printer read the kind and then follow references to children. Nodes would get an index, or lookups an indirection. |
| A buffer of tokens, filled ahead | 0.5 % (TypeScript 6), 0.6 % (react-hook-form-tests) | Scanning ahead does not make the work less, except where the parser looks ahead and scans the same tokens again: all of `lookAhead`, `mark` and `rewind` with everything below them is 13 of 2,912 ms and 26 of 4,501 ms. And `>`, `/`, templates and JSX text can only be scanned when the parser knows what it expects. |
| Source text as UTF-8 or Latin-1 | 0.6 % of the time; memory see `wip/live-heap` | Reading and widening all files takes 14 of 2,515 ms. The memory, one byte for each character, is worth more, and another branch looks at that. |
| Writing UTF-8 without a string for the whole file | 1 % (emit) | `WriteFile` is 45 of 4,315 ms, and nearly all of it is the kernel. The string is also needed for the hash of the output in a build. |
| Binder | 0.2 % for each part | 106 ms, of which no function but `bind` itself (21 ms, a switch over the kind and the access to each node) has more than 5 ms. |
| Skipping the walk that collects all identifiers of a file before a name is generated | 0.9 % (emit) | Possible with a search for the name in the text, but exact only with a second look at escapes in strings. Too much for what it gives. |

Notes for a collector made for this program (`wip/gc`): objects without a header need another source for identity hashes. The marks
make that rarer, since a node without an entry is no longer hashed. Nothing here depends on generations or write barriers.

## In parallel mode, and the merge (2026-12-26)

`main` a0ed8aa against this branch with `main` merged in (a44439e), AOT, Linux x64 with 4 cores, runs of one round compared with each other, mean difference with a 95 % interval. "A/A" is `main` against itself.

| Case | Mode | Rounds | CPU | A/A | Wall | Peak memory |
|---|---|---:|---:|---:|---:|---:|
| TypeScript 6 compiler, emit | parallel | 14 | **-13.8 % ±2.0** | -0.3 ±3.1 | -11.8 % ±2.2 | -0.8 % |
| TypeScript 6 compiler, emit | single | 10 | **-16.0 % ±1.6** | +0.3 ±1.3 | -16.1 % ±1.7 | -1.9 % |
| TypeScript 6 `-b src` | parallel | 12 | **-5.6 % ±2.0** | +0.9 ±2.1 | -5.0 % ±2.8 | -1.2 % |
| TypeScript 6 `-b src` | single | 8 | **-7.1 % ±0.4** | +0.4 ±1.1 | -7.1 % ±0.6 | -1.9 % |
| vscode-languageserver-node `-b` | parallel | 10 | **-6.8 % ±1.0** | +0.4 ±1.4 | -7.3 % ±1.2 | -0.2 % |
| vscode-languageserver-node `-b` | single | 10 | **-8.6 % ±0.9** | -0.1 ±1.1 | -8.8 % ±0.9 | -0.5 % |
| react-hook-form with tests, emit | parallel | 12 | **-5.8 % ±1.8** | -0.9 ±1.4 | -6.7 % ±1.6 | -1.6 % |
| yjs, emit | parallel | 20 | **-5.6 % ±1.4** | -1.3 ±1.5 | -6.0 % ±1.8 | -2.6 % |
| ky, emit | parallel | 30 | **-9.0 % ±2.2** | -3.0 ±1.3 | -7.9 % ±2.4 | -8.7 % |
| TypeScript 6 compiler, `--noEmit` | parallel | 20 | -3.5 % ±3.5 | +0.7 ±3.2 | -2.5 % ±3.5 | -2.0 % |
| type-fest, `--noEmit` | parallel | 4 | +0.6 % ±5.4 | +0.9 ±4.5 | +1.0 % ±7.7 | +2.8 % ±5.2 |

All checks of CONTRIBUTING.md, 42 command lines of the differential test and the comparison of the API pass on that state on Linux, too. The share of each of the four printer changes, and that of the hash of
paths alone, is not known; `wip/span-data-switches` has the switches for it. The language server was not timed.

## Checks

| Check | On which state | Result |
|---|---|---|
| Printed text, exit code and all files of 8 projects against the base (TS6 emit with maps, TS6 `-b src`, react-hook-form-tests, vscode-languageserver-node, yjs, ky, class-validator, zustand) | second build: all kept ideas and the table of identifiers | the same |
| Build in Debug, without warnings; unit tests in Debug | the same with the new tests, and with the checks of walks and marks in Debug | 11,629 tests, none failed (11,612 passed) |
| The branch as it is now | the kept ideas without the table of identifiers | **not compiled**. `Scanner.cs` and `Parser.cs` are those of the base again |
| Each commit by itself | | not compiled |
| Scoreboard, command line tests (`tsc`, `tsbuild`, `tscWatch`, `tsbuildWatch`), differential test, fourslash | | **not run** |

On Windows 11 x64, 2026-12-26, with `main` merged and `HashPath` changed as the review asks:

| Check | Result |
|---|---|
| Debug and Release build | no warnings |
| All unit tests, Debug | 11,510, none fails |
| Scoreboard, complete, in Debug (this makes the skipped walks) and in Release | 55,476 of 55,479 each, the same as `main` |
| Command line tests in Debug, all four folders | 775 of 775 |
| Language service tests, in process and through the server | 4,243 of 4,243 each |
| `tests/fixtures/emit-shortcuts/make.py`, against tsgo | 19,137 outputs, all the same |
| Differential test, against tsgo | all 57 command lines on the eight projects are the same |

`scripts/same_output.py` makes the first check, `scripts/bench_abba.py` the measurements. `scripts/bench.py --fetch` gets the
projects (BENCHMARKS.md, "How to reproduce"). Both scripts were written after the work, from the ones that were used: the first was
tried on ky, the second with one round of ky and by repeating a summary, not in a long series.

## Next steps

1. Build, unit tests (Debug), then the checks of CONTRIBUTING.md. Run the scoreboard in Debug once, at least with
   `--filter "eclarationEmit|declFile|js[A-Z]|commonJS|xpando|typeFrom"`: this is what tests the skipped walks.
2. Merge `wip/live-heap` or `main`, once live-heap is in it. This branch starts from f9aaa77, and expects conflicts in few places:
   `Ast.cs` (the node word) and wherever node lists become `NodeSlice`.
3. Measure alone, with the base a second time: line lookups, direct calls, names, source map digits, comments; and the hash of paths
   on TS6 `-b src`. For that, add a switch for each (an environment variable read into a `static readonly bool`), only for measuring.
   Drop what shows nothing.
4. Parallel runs, type-fest, and the language server while typing.
5. `IdentityMap` with entries in the order in which they are added, and a separate array of 4-byte slots with their indexes. Filling the
   map is still about 2 % of TS6 emit (119 of 5,603 ms in one profile on a disturbed machine), and trees are read in the order in
   which they are made. Written, but never compiled, so it is not on the branch.
6. For whoever works on the checker: `markLinkedReferences` calls `FindManyAncestors` with five delegates for each parent of every
   identifier, 49 of 4,315 ms in TS6 emit.

## On a Mac

- The kept code has no instructions of a certain processor: it uses `SearchValues`, `IndexOf`, `Count` and `Math.BigMul`, for which
  .NET has versions for ARM. `Node.Kind` reads two bytes of a word, which is right on every little-endian processor.
- Two places rely on the order of memory accesses, which ARM guarantees less: the slots of `getFormatInputs` use `Volatile`, the marks are
  atomic. `HasAssignmentDeclarations` is a plain field, written before `isBound` (volatile) and read after binding. None of it has run
  on ARM.
- The project file sets `x86-64-v3` only for x64. `BatchHeap` asks for huge pages only on Linux.
- `perf` does not exist: take profiles with Instruments or `samply`, with the symbols that `dotnet publish` writes. The limits above are
  from an x64 server; caches and branch prediction of an M4 are larger, so what saves cache misses (marks, `IdentityMap`) may give
  less there, and what saves work (walks, module format) about the same.
- `scripts/bench_ab.py` cannot tell on a Mac what other processes use, so no round is dropped: close everything else, and look at what
  "again" shows. Fast and slow cores add noise of their own.
- Publish with `-r osx-arm64`. Compare only with a base that was built on the same machine.

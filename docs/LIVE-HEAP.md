# Live heap: state of the work

The data that is still reachable at the peak of a compilation is what no garbage collector can free. This work makes it smaller.
The document is for whoever continues it. Branches:

| Branch | What | State |
|---|---|---|
| `wip/live-heap` | seven changes, tools, this document | done; the last checks are open (below) |
| `wip/live-heap-ns` (66bd33b) | lists of one node without an array (`NodeSlice`) | compiles without the test projects; no test has run |
| `wip/live-heap-text` (51ae700) | source text in one byte per character | proof, never compiled; not for merging |

## What was done, and what it saved

Live heap in MB: JIT build, `--singleThreaded` unless noted, a forced full compacting collection each time another 20 MB (parallel:
40 MB) have been allocated, the largest value of **one run each**. Before = main 7f7f1b8, after = the seven changes together.

| Project | before | after | change | allocated in total, before / after |
|---|---:|---:|---:|---:|
| TypeScript 6 `-p src/compiler --noEmit` | 235.7 | 205.6 | -13 % | 440 / 400 |
| same, parallel | 294.9 | 247.6 | -16 % | 529 / 471 |
| TypeScript 6 compiler, emit | 298.8 | 260.5 | -13 % | 771 / 725 |
| TypeScript 6 `-b src` | 247.7 | 219.1 | -12 % | 1114 / 1009 |
| react-hook-form-tests `--noEmit` | 290.3 | 253.2 | -13 % | 632 / 579 |
| same, parallel | 336.0 | 300.4 | -11 % | 760 / 694 |

tsgo needs 183 MB for the first row by its own `Memory used` (BENCHMARKS.md, "Lane 24E"), measured in another way. type-fest, whose live heap
is several GB, was not measured.

| Commit | Change | What the old heap held there (TypeScript 6 `--noEmit`) |
|---|---|---|
| 60240ef | The checker's links are structs in arenas, not one object per entry; the smaller side tables are hash tables over such an arena | links 28.6 MB, side tables in dictionaries about 8 MB |
| 6f625a4 | Symbol tables: no `List`, 4-byte index slots, clones with an index of the right size | indexes 5.2 MB, about 15 % of the slots used |
| 7c9f8d5 | A symbol and its data are one object, as in Go | 15.7 MB; 146,000 pairs |
| 09f12a4 | A flow node has one field for its antecedent or its list of antecedents | 5.7 MB |
| 7e7288d | Id and kind of a node in one word, subtree facts and token flags in the space this leaves | 8 bytes in each node that caches facts |
| 750d946 | Files that are parsed at the same time share the strings of names | 130,322 strings, 52,959 distinct; copies 3.8 MB |
| f9aaa77 | Cache entries of 24 bytes instead of 32 | react-hook-form-tests: 10.5 MB of entries |

**The commits were only measured together.** The share of each is not known; the last column says where memory was, not what was saved.

Two things to know when writing code on top of this:

- Links are references to structs: `ref var links = ref store.Get(node);`. Without `ref` it compiles, copies, and loses what you write.
  `LinkStoreUsageTests` reads the sources and refuses that (271 uses, none copies). It does not see `var copy = links;`.
- The id of a node has 48 bits (47 and a bit for block-allocated ids), next to the kind. Write to `Node.idAndKind` only with a
  compare-and-swap once other threads can see the node. The branch for faster data access takes two of these bits as marks.

## Checks that passed

At 3ddfc94 = the seven commits and the test against copied links. Later commits on the branch change only documents, comments and tools.

| Check | Result |
|---|---|
| Debug and Release build of the solution | 0 warnings |
| Unit tests | 11,602 pass, 0 fail, 17 skipped |
| Compiler tests (scoreboard), in six parts that cover each file once | 55,476 pass, 3 fail, 0 crash, as on main |
| Execute: tsc, tsbuild, tscWatch, tsbuildWatch | 367, 301, 42, 65: all |
| Differential test: ky, react-hook-form with and without tests, TypeScript 6, vscode-languageserver-node, yjs | 36 of 36 identical |
| Differential test: type-fest, cases `p` and `declarations` | 2 of 2 identical |

The six parts: `run --no-scoreboard --filter "(^|/)[a-bA-B][^/]*$"`, then `[cC]`, `[d-iD-I]`, `[j-oJ-O]`, `[p-sP-S]`, `[^a-sA-S]` in place of the first class.

## The last checks (2026-12-25, before the merge into main)

At 3ddfc94, too: fourslash 4,243 of 4,243, in process and through the server; the API against tsgo, 85,348 requests, 0 different; the other
four cases of type-fest identical, so all 42 cases of the differential test are.

Time and memory against `main`, AOT, runs of one round compared with each other, mean difference with a 95 % interval. "A/A" is `main` against itself in the same series.

| Project | Mode | Rounds | CPU | A/A | Wall | Peak memory |
|---|---|---:|---:|---:|---:|---:|
| TypeScript 6 `--noEmit` | parallel | 14 | -2.3 % ±4.8 | -1.2 ±5.3 | -6.3 % ±4.8 | 553 -> 495 MB |
| TypeScript 6 `--noEmit` | single | 15 | -0.8 % ±4.2 | | the same | 465 -> 428 MB |
| TypeScript 6 `-b src` | parallel | 10 | -1.5 % ±2.2 | -1.2 ±3.0 | -0.8 % ±3.0 | 1355 -> 1191 MB |
| TypeScript 6 `-b src` | single | 6 | +2.4 % ±18 | +6.5 ±24 | | 1102 -> 997 MB |
| react-hook-form-tests | parallel | 12 | -2.0 % ±3.8 | -0.1 ±6.2 | -0.7 % ±7.9 | 791 -> 722 MB |
| react-hook-form-tests | single | 8 | +10.6 % ±27 | -4.3 ±23 | | 660 -> 607 MB |
| type-fest `--noEmit` | parallel | 4 | **-9.9 % ±5.6** | +0.4 ±8.1 | **-9.8 % ±3.9** | 6491 -> 5611 MB |

A larger series after the merge (old `main` a3e4ca6 against 4c577e9, both twice in each round; output and written files compared in every run) closed the gaps. Change of CPU time
± standard error, as the mean of the paired differences and as the difference of the medians, since single runs were sometimes 30-80 % slower:

| Project | Mode | Rounds | Mean | Medians | Peak memory |
|---|---|---:|---:|---:|---:|
| type-fest `--noEmit` | parallel | 10 | **-10.4 % ±1.5** | | 6666 -> 5722 MB |
| type-fest `--noEmit` | single | 6 | **-4.0 % ±1.2** | -5.9 ±2.2 | 6161 -> 5067 MB |
| TypeScript 6 `--noEmit` | parallel | 20 | -2.0 % ±2.3 | | 555 -> 499 MB |
| TypeScript 6 `--noEmit` | single | 20 | -5.0 % ±1.8 | -0.2 ±0.8 | 469 -> 429 MB |
| TypeScript 6, emit | parallel | 14 | +1.2 % ±2.5 | | 887 -> 827 MB |
| TypeScript 6, emit | single | 10 | -2.3 % ±1.1 | -2.2 ±1.1 | 798 -> 755 MB |
| TypeScript 6 `-b src` | parallel | 16 | -3.1 % ±1.7 | | 1377 -> 1209 MB |
| TypeScript 6 `-b src` | single | 22 | +1.8 % ±2.4 | +1.2 ±1.9 | 1123 -> 1018 MB |
| react-hook-form-tests | parallel | 20 | -0.9 % ±2.8 | | 792 -> 728 MB |
| react-hook-form-tests | single | 20 | +1.9 % ±3.3 | -1.1 ±1.4 | 661 -> 610 MB |
| vscode-languageserver-node `-b` | parallel | 10 | +0.9 % ±1.3 | | 1264 -> 1077 MB |
| vscode-languageserver-node `-b` | single | 8 | -1.5 % ±0.8 | -1.5 ±0.8 | 1106 -> 888 MB |
| yjs | parallel | 20 | -0.7 % ±2.5 | | 252 -> 228 MB |
| yjs | single | 20 | -1.1 % ±1.8 | -0.1 ±0.5 | 229 -> 207 MB |
| ky | parallel | 20 | 0.0 % ±1.4 | | 79 -> 77 MB |
| ky | single | 20 | +2.2 % ±1.2 | +0.8 ±0.4 | 75 -> 75 MB |

Only type-fest is certainly faster. For the others the data say "not slower"; TypeScript 6 `-b` and react-hook-form-tests single-threaded are still too uncertain
to exclude 2 %. The share of each commit is not known.

## Open

### NodeSlice (`wip/live-heap-ns`)

`NodeList.Nodes`, `Symbol.Declarations()` and accessors such as `Arguments()` return a struct of 8 bytes: null, one node, or a `Node[]`. Of the 282,000
node arrays of TypeScript 6, 212,000 have one element and take 32 bytes each: 6.5 MB, and 7.5 MB in react-hook-form-tests (247,000). That is
the expected gain; nothing has been measured.

- State: `src/` compiles with 0 warnings at 9b42032. 66bd33b changes the test projects, adds `NodeSliceTests`, changes a parameter in the node builder and
  a comment, and has **not been compiled**. Then everything in "Checks" and "Time".
- Two slices cannot be compared (`slice == null` can). Go compares slices of nodes by identity in two places, `UpdateSyntaxList` and
  `UpdateJSDocTypeLiteral`. Both fields stay `Node[]`, and so must `sameMapRequiredVisitNode`, which feeds them.
- It is read-only, unlike a Go slice, and need not show a later write to the array it was made from. A test ported from Go checked that; the check is
  replaced and marked `DIVERGENCE`. Go's code writes through a list in one function (tuple type nodes in the node builder); C# builds the array first there.
  A search over 223 places that hand over an array found none that writes to it afterwards in the same method; other methods were not searched.
- `AsSpan()` of a slice with one node points at the variable or field that holds the slice. Do not keep it longer than that.
- One node converted to `Node[]` allocates. About 90 parameters in the checker, binder and printer became `NodeSlice` for this reason; a profile should show whether a hot one was missed.

### Source text in one byte per character (`wip/live-heap-text`)

Text is 24 MB of TypeScript 6's heap, as UTF-16. Hardly anything reads it between binding and emit. The proof replaces the string of a file by Latin-1 bytes after binding
and after its emit, and makes the string again when `Text()` is called. Files with a character above U+00FF keep UTF-16; here that is 8.6 MB, among them the largest file.

- Expected: (23.8 - 8.6) / 2 = about 7.6 MB of live heap on TypeScript 6. Not measured, and the code has never been compiled.
- Cost: the bytes are an extra allocation of the same 7.6 MB, and a file that is read again is allocated again. With today's setting a short run never collects
  (BENCHMARKS.md, "Lane 24F"), so its peak would become **larger**. It pays only if a collection follows, for example with a collector that is told when loading ends.
- To find out first: how many files are read again without errors, and with errors (`SourceText.Expansions` counts it).

## Tried and dropped, or not done

- Pages of structs indexed directly by id, without an arena: a little smaller where the ids are dense, but 42 to 50 % of the slots were empty for types and signatures, and it would be
  worse with parallel checkers, which share nodes. Not built.
- 8 bytes less in every node, by packing flags (29 bits), kind (9) and id into one word: about 8 MB (1.07 million nodes), but it leaves 26 bits for ids. A language server
  would run out of them during a long session and need a table for the rest. Not built.
- A table of all names for the life of the process: it would leak in the language server. The shared table is held by a weak reference instead.
- `CacheHashMap` could ignore a null value instead of throwing: Go's callers read a stored nil as missing, so it would behave the same. No caller passes one.

Not started, by expected size on TypeScript 6: rarely used fields of types in an object of their own (react-hook-form-tests: about 4 MB); links of one reference without the
4-byte index (1 MB); `valueSymbolExtra` as a struct (0.3 MB, react-hook-form-tests 1.3 MB); spare capacity of symbol tables (0.6 MB).

A collector without object headers, which is being tried elsewhere, saves 8 bytes per object by itself. With it, merging objects gains less than here, and shrinking fields as much.

## Tools

- `scripts/live_heap.py curve`: live heap over the run, and its maximum. `dump`: what is on the heap at one moment, by type, by field that keeps it alive, spread of the
  values of each field, fill of collections, duplicate strings and arrays. They use `tools/heapprobe` (the compiler with a watching thread) and `tools/heapwalk`.
  All numbers here come from these programs, on Linux, before they were moved into the repository. **The versions here have not been built yet**, and
  attaching to a process on macOS is untested. `heapwalk` was only used on heaps below 300 MB.
- `scripts/ab_summary.py`: paired differences from `bench_ab.py --json`.

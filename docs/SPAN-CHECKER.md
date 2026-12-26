# The checker's hot code, built around spans

Research on `wip/span-checker`, started from `wip/live-heap` (f9aaa77). The question: does the checker get faster if its hot
structures are built around `Span<T>`? This file has what was measured, each idea with the most it could gain, its result
and the verdict.

**State: finished, checked on Windows and Linux, and in `main` since 2026-12-26** (as `wip/span-checker-final`). The results are in section 5a. Not done: a time for each idea by itself.

| Branch | What is on it |
|---|---|
| `wip/span-checker-review` | `wip/span-checker-clean`, the review ([SPAN-CHECKER-REVIEW.md](SPAN-CHECKER-REVIEW.md)) and its fixes, `main` merged in. Continue here |
| `wip/span-checker-clean` | seven commits, one for each idea, without switches |
| `wip/span-checker-keycheck` | a build that records every cache key and reports two different keys with one hash. Only for checking, never for `main` |
| `wip/span-checker` | the prototype that was measured (34f21c8), the same code with switches: `TSP_OFF=sort,hint,list` in the environment turns ideas off (`Checker/Proto.cs`) |
| `wip/span-checker-tags` | the prototype and the tags in `SymbolTable` (section 6). **Never compiled** |

Result of all ideas together, against f9aaa77, NativeAOT, `--singleThreaded`, builds in turns, alone on the machine (Xeon 2.8 GHz, 4 cores). Mean of the
ratios of the pairs, ± standard error:

| Project, `--noEmit` | Pairs | Wall time | CPU time | Peak memory | Allocated |
|---|---:|---:|---:|---:|---:|
| type-fest | 3 | **0.84 ± 0.04** (medians 38.5 → 32.2 s) | **0.80 ± 0.02** | 1.01 ± 0.01 | 16.83 → 8.85 GB (**-47 %**) |
| react-hook-form-tests | 10 | 0.89 ± 0.04 (3.0 → 2.6 s) | 0.89 ± 0.04 | 0.89 | 721 → 648 MB (-10 %) |
| TypeScript 6 `src/compiler` | 10 | 0.95 ± 0.03: not proven | 0.95 ± 0.03 | 0.89 | 759 → 709 MB (-7 %) |

Allocated bytes are from `--extendedDiagnostics`, with files written in all three projects.

## 1. Where the time goes

NativeAOT, `--singleThreaded`, `perf record -g` (cpu-clock; this VM has no hardware counters, so cache misses are not
counted, only concluded from table sizes). Share of the samples of the thread that compiles, with everything below a function
unless it says "self". In type-fest another 38 % of all samples are in the threads of the garbage collector.

| What | type-fest | react-hook-form-tests | TypeScript 6 | the same in tsgo, type-fest |
|---|---:|---:|---:|---|
| Cache keys (`keyBuilder`, xxh3) | 7.9 % | 3.1 % | 2.5 % | xxh3 about 0.9 % of all samples |
| Caches by such keys (`CacheHashMap`, `clearableMap`) | 8.4 % | 4.5 % | 2.2 % | maps 8.6 % |
| `getUnionTypeEx` | 8.4 % | 5.9 % | 3.6 % | |
| `getIntersectionTypeEx` | 8.8 % | | | |
| `getTemplateLiteralType` | 6.0 % | | | |
| Allocation helpers, zeroing, page faults | 8.7 % | 6.7 % | 5.5 % | |
| Write barriers | 5.7 % | 3.5 % | 3.4 % | only while marking |
| `ArrayTypeMapper.Map` (self) | 3.7 % | 0.1 % | 0 % | 2.1 % of all samples |
| `Dictionary` | 4.4 % | 4.8 % | 4.5 % | |
| `SymbolTable` | 3.5 % | 8.4 % | 4.1 % | 1.8 % |
| `CompareTypes` | 2.9 % | 1.1 % | 0.8 % | 1.5 % |
| `HashSet` | 2.6 % | 0.9 % | 0.9 % | |
| Array store checks | 2.4 % | 1.6 % | 1.0 % | none |

The profile of TypeScript 6 is flat: outside of parsing and binding no function has more than 1.4 % of its own.

### What the structures are used for

Counted in a build with counters, type-fest, one checker:

| Structure | Count | What it shows |
|---|---:|---|
| Conditional type instantiations | 12.4 M | 85 % are in the cache, yet each made an array for its type arguments first |
| Object type instantiations | 2.7 M | 62 % in the cache, the same |
| Type references | 2.1 M | 77 % in the cache, the same |
| Unions looked up | 1.1 M | 72 % in the cache; three arrays each, and a new type copied its list once more |
| Intersections | 13.5 M | only 1.3 M get as far as the cache, the others are `never` or a single type. Half of them used a `HashSet` for two types: a set that was large once kept it for good |
| Template literals | 4.9 M | 97 % give a type that exists; each built its strings in a `StringBuilder` first |
| Cache keys | 32.5 M | 29 bytes on average |
| Caches of active mappers | 34 M lookups | 87 types in 3,125 slots on average, so nearly each lookup is a cache miss. 69 % of the lookups are in caches with at most 8 types |
| `ArrayTypeMapper.Map` | 35 M hits | at index 86 on average: tuples map their type parameters one after the other, each with a search from the start |
| Sorting for a union | 1.0 M | 27 types on average; 76 % are sorted already, 19 % consist of two sorted runs |

## 2. Borrowed lists: why a span cannot go bad

`temporaryTypeSet` (Checker/TemporaryTypeSet.cs) is Go's structure of the same name, but it is used in more places, and
its content is passed on as a span. The classic bug is a span into a buffer that somebody else grows or uses again.

- **No common buffer.** A stack-like buffer that all lists share was the first plan. It was dropped: if an outer list grows
  after an inner one was made, its new place lies above the inner list, and is free again as soon as the inner list is
  released. Here each list has an array of its own, so nothing that others do can move or overwrite it. Borrowing takes a
  list off a chain in the checker, which costs a few instructions.
- **A recursive call while a span is held.** Nearly all of these functions can call themselves. Instantiating a type
  argument builds unions, comparing types for an intersection instantiates others. Each call borrows its own list. A list
  that is borrowed is on no chain, so no other call can get it. Only its owner writes to it, and the owners do not add to
  a list while they hold a span of it: the loops that delete go by index, or leave the loop after the deletion.
- **An exception passes.** Lists that are borrowed at that moment are not given back, since there is no `try`/`finally`. They
  are on no chain, so nobody can get them, and the garbage collector takes them. The checker makes new ones when it needs
  them. The same goes for a `TupleNormalizer`. (Go releases with `defer`, and does not go on after most panics either.)
- **Threads.** The chain is a field of the checker, and a checker belongs to one thread at a time (`Checker` has a lock for that).
  Nothing static is shared.
- **`List<T>`.** Where a finished local `List<Type>` was copied with `ToArray()` only to be passed on, its span is passed now
  (`asSpan`). The candidates of an inference are still copied: they are not local, and building a union can add to them.

Debug builds check all of this. A released list drops its array and fills it with null, so a span that is used too long
reads null. A list must go back once, to the checker and on the thread that borrowed it. `sortTypes` compares its result with
Go's algorithm on `CompareTypes`, and the hint of `ArrayTypeMapper` is compared with a search from the start.

## 3. The sort key gives the order of `CompareTypes`

`CompareTypes` compares two types in steps, and the first step that differs decides. The 64 bits of `typeSortKey` are the first
three steps, in the same order:

| Bits | Step of `CompareTypes` |
|---|---|
| 63-32 | `getSortOrderFlags`. The flags are below 2^31, so the sign of Go's difference is the order of the numbers |
| 31 | types with a name come before types without |
| 30-0 | the start of the name, or of the value of a string literal, in the order of `CompareCodePoints` |

So if two keys differ, `CompareTypes` would have returned at one of these steps with the same sign. If they are equal, `CompareTypes`
is called and decides, by the rest of the name, the structure, and in the end the id. It returns 0 only for the same type.

- **The start of a string** is the first 16-bit unit and 15 bits of the second, with surrogates moved above U+E000-U+FFFF, where
  their code points belong. A shorter string is filled up with zeros. "a" and "a\0" have equal keys, so `CompareTypes` decides.
- **Two types with the same name symbol** are compared by alias arguments next: their keys are equal, so `CompareTypes` does that.
- **Symbol ids** are assigned when `CompareTypes` first asks for one, as a last resort, so the sequence of comparisons could matter.
  The algorithm is still Go's, with the same sequence. Where a key decides, `CompareTypes` would not have asked for an id either.

## 4. The ideas

"Limit" is the most an idea could gain: the share of the compiling thread's time in type-fest that its part of the code had. Below about 1 %
an idea was not begun.

| Commit on the clean branch | Files in `Checker/` | Limit | State and result | Verdict |
|---|---|---:|---|---|
| **Cache keys hashed as they are written**, without a buffer and xxh3 | `Checker.Keys.cs` | 7.9 % | works; not measured by itself | keep, after a time by itself |
| **Lookups by span before an array is made**: unions, intersections, tuples, type references, conditional and object instantiations | `TemporaryTypeSet.cs`, `Checker.UnionIntersection.cs`, `Checker.Instantiation.cs`, `Checker.TypeNodes.cs` | about 8 %, and most of the collector's 38 % | works; allocation not measured by itself | keep |
| **Template literals on the stack**, string literal types found by span | `StringLiteralTypes.cs`, `Checker.TypeOps.cs` | 6 % | works; not measured by itself | keep, after a time by itself |
| **Sort by a 64-bit key** | `TypeOrder.cs` | 3 % | without it: CPU 1.009. Less than two equal builds differ | open |
| **Active mapper caches as a list of ids** | `ActiveMapperCache.cs` | 5 % | without it: CPU 0.988. No gain seen | open, drop if a longer series says the same |
| **Position hint in `ArrayTypeMapper`** | `Mapper.cs` | 3 % | without it: CPU 1.042 ± 0.054. The two rounds disagree (1.10 and 0.99) | open |
| **Smaller tables** for `cachedTypes` and `unionTypes` | `ClearableMap.cs` | 1.3 % | not measured by itself | has to show something, or it goes |

The three "without it" numbers are from one series in type-fest with the same binary. The rule was fixed before the run: CPU time of a variant, divided
by the mean of two identical runs in the same round, over 4 rounds; an idea counts if it is more than two standard errors away from 1 and further
than the identical runs are from each other. **Only 2 of the 4 rounds were run**, and the identical runs differed by 4.4 and 3.0 %. So nothing is decided
about these three, in either direction.

The commits after the third can be dropped one by one, starting with the last.

Judged and not begun:

- **One stack-like buffer for all lists**: see section 2, a trap when an outer list grows.
- **Type lists as slices of large pages**: lists that are kept are a small part (87 % of the `Type[]` bytes in type-fest died at once), so little is
  left after the lookup by span.
- **Ids beside the types in each union, sorted by id, or bit sets**: unions are sorted by `CompareTypes`, by name and structure, not by id. Ids would
  be a second list for each union. `containsType` is called 1.4 M times in type-fest, below 1 % of the time.
- **Relation cache** (2.4 % in type-fest, 1 M entries of 24 bytes): entries of 16 bytes for the simple pairs would save perhaps a fifth of that.
- **A collector that does not move objects** would allow a vectorized search for references, without ids. Without write barriers, stores into borrowed
  lists get cheaper as well: they are 5.7 % of type-fest's time. With one, the lists on the heap have no disadvantage against the stack any more.

Where the code leaves Go's structure: `addTypesToUnion` and the `remove...` functions change a set in place instead of returning a slice;
`getUnionTypeWorker` and `getIntersectionTypeEx` have a small function around them that borrows and releases; `getObjectTypeInstantiation` makes the alias only
if the type is new; the `addType` closure is a method. The order of all steps that create types is Go's.

## 5. Checked, and not checked

On Windows 11 (Intel i7-11800H, 16 threads), `wip/span-checker-review` at fb46741, before the two memory commits:

| Check | State |
|---|---|
| Build | debug and release, without warnings |
| Unit tests | 11,500 pass, 31 skipped (as on `main` on Windows), 0 fail, in debug **and release**. Release runs `CompositeTypeCacheHitAllocations` |
| Compiler tests ("scoreboard") | 55,476 of 55,479 in debug and in release, as `main`: the 3 are the file with invalid UTF-8. The debug build first timed out on 8 configurations of 6 stress tests, because a released set got a new array as large as the old one; fixed in fb46741 (60 s for the 8 in debug, `main` 77 s, the branch in release 29.5 s, `main` 35 s) |
| Execute baselines | `tsc` 367, `tsbuild` 301, `tscWatch` 42, `tsbuildWatch` 65: all pass |
| Language service tests | 4,243 of 4,243, in process and through the server |
| Differential with tsgo | 57 of 57 command lines identical, type-fest included |
| Output of each measuring build against the branch (`scripts/compare_builds.py`, which works on Windows since 9025be5) | the same in all 63 comparisons: 7 builds (main, and the branch at f2c4222 without each of 6 ideas) against the branch, on the 8 command lines of the script and type-fest, every file, exit code and output, and the numbers of types, symbols and instantiations |
| The hash of cache keys | no collision in 8 families of 55 to 134 M keys, nor in the 3.6 M different keys of type-fest and those of 11 other command lines ([SPAN-CHECKER-REVIEW.md](SPAN-CHECKER-REVIEW.md), follow-up) |
| Parallel mode | the differential runs its command lines as people do, with several checkers, type-fest included. Timings: not yet |
| Memory of the language server | not measured. Borrowed lists keep references to types until they are used again, but not longer than the checker lives |

**Allocated** (`--extendedDiagnostics`, single-threaded, from that comparison; one run is exact enough). "Without X" is the branch at f2c4222 with
the source of idea X reverted (`tools/spancheck/variants.py`, `nokeys.py`):

| Build | type-fest | react-hook-form-tests | TypeScript 6 `src/compiler` |
|---|---:|---:|---:|
| `main` (5ae7010) | 16,834 MB | 719 MB | 761 MB |
| the branch, f2c4222 | 8,896 | 647 | 712 |
| without template literals on the stack | 11,310 | 657 | 712 |
| without keys hashed as written | 10,489 | 648 | 726 |
| without the smaller tables | 8,902 | 648 | 712 |
| without the hint | 8,825 | 646 | 711 |
| without the mapper caches as lists | 8,897 | 647 | 712 |
| without the sort key | 8,561 | 646 | 711 |
| **the branch, 1593d50** (both memory commits) | **8,533** | 645 | not run |

The last two rows of ideas cost memory, which the two commits after fb46741 fix:

- d22b59e: the hint was an `int` in `ArrayTypeMapper`, which made each of them 48 bytes instead of 40 (71 MB in type-fest). It is now in the padding beside
  `kind` in `TypeMapper`, and all mappers are 40 bytes (measured with `GC.GetAllocatedBytesForCurrentThread`).
- 1593d50: the sort made an array for the keys of every list of more than 128 types before it knew whether the list was sorted (335 MB in type-fest). The
  keys are compared first, and kept, on the stack or in a pooled array, only for a list that is out of order.

Both passed the checker's unit tests in debug (`TsSharp.Tests.Checking`, 89 tests, among them `ArrayTypeMapperFindsTheFirstPlace` and the debug check
of the sort order against Go's algorithm), and type-fest and react-hook-form-tests give the same output as before.

**Still to run on the final code (1593d50 or later)**, all of them: unit tests in debug and release; the scoreboard in debug and in release; the execute
baselines; the language service tests, both ways; the differential with type-fest; the comparison of the measuring builds, which have to be built again on
the final code first. `tools/spancheck/rerun.sh` does all of this in that order, with the paths of the Windows machine. It was stopped after its first
steps: of the variants only `no-tables` and `no-keys` were published on 1593d50; the others did not report, most likely because the reverts in `variants.py`
for `no-hint` and `no-sort` now include the two new commits and must be checked by hand.

**Tools in `tools/spancheck`** (Python, the paths of the Windows machine at the top of each file):

| File | What it does |
|---|---|
| `variants.py` | worktrees at a revision with the source of some commits reverted, each published with NativeAOT: `base`, `new`, `no-tables`, `no-hint`, `no-list`, `no-sort`, `no-template` |
| `nokeys.py` | the variant `no-keys`: `keyBuilder` writes into a buffer and hashes with xxh3, as `main` does, with the branch's API (the commit of the idea cannot be reverted alone) |
| `measure_checker.py` | the timings: series of rounds (ABBA, the base twice), the rules for keeping an idea decided in its docstring, `--summary`, `--allocated` |
| `compare_all.py` | `scripts/compare_builds.py` for each variant against `new` |
| `keycheck.py` | compiles 12 command lines with the build of `wip/span-checker-keycheck` and collects its reports |
| `debugexp.py` | times the stress tests in debug with one debug check switched off (found the cause of the timeouts) |
| `rerun.sh` | all checks again, in order |

Before, on the Linux machine: the prototype's output equal to its base in 9 projects, type-fest included, with equal numbers of types, symbols and
instantiations in TypeScript 6, react-hook-form-tests and type-fest.

The debug build matters for this branch: it throws the array of a released list away and checks the sort order and the hint (section 2).

## 5a. The final state on Linux (2026-12-26)

536b858: the branch at 5e71730 with the `main` of that day (1261fae and later: less work in the printer, the collector for the language server). Linux x64, 4 cores.

- **All checks pass**: debug and release build without warnings; 11,631 unit tests (21 skipped); execute baselines 367, 301, 42 and 65; the scoreboard in release **and in debug**, 55,476 of 55,479
  each time; 42 command lines equal to tsgo's, type-fest included; the language service tests both ways; 85,348 requests to the API.
- A third reading of the two parts with the most risk, the key hash and the borrowed lists, found nothing.
- **Times**: wall time against `main`, mean difference of the runs of one round ± standard error, and the median peak memory. "`main` again" is the same build a second time: what differs by no more than
  that is noise. "Own collector" is `-p:TsSharpGc=true -p:TsSharpGcHeaders=false`.

Parallel mode:

| Project | Rounds | `main` | `main` again | **this branch** | `main`, own collector | this branch, own collector | tsgo |
|---|---:|---:|---:|---:|---:|---:|---:|
| type-fest | 6 | 19.65 s, 5,751 MB | +1 % ±2, 5,503 MB | **-19 % ±2, 5,724 MB** | -18 % ±1, 5,631 MB | -33 % ±1, 5,161 MB | -7 % ±1, 6,533 MB |
| TypeScript 6 compiler, `--noEmit` | 14 | 0.93 s, 490 MB | +1 % ±3, 491 MB | **+0 % ±5, 438 MB** | -6 % ±3, 358 MB | -10 % ±3, 326 MB | +2 % ±3, 301 MB |
| TypeScript 6 compiler, emit | 10 | 1.56 s, 815 MB | +1 % ±2, 818 MB | **-2 % ±2, 764 MB** | -1 % ±2, 435 MB | -1 % ±2, 442 MB | +15 % ±1, 492 MB |
| TypeScript 6, `-b src` | 12 | 2.06 s, 1,187 MB | -1 % ±2, 1,184 MB | **-2 % ±3, 1,104 MB** | -9 % ±2, 383 MB | -5 % ±2, 426 MB | +2 % ±2, 424 MB |
| react-hook-form with tests | 14 | 0.95 s, 719 MB | +1 % ±4, 719 MB | **-5 % ±3, 639 MB** | -4 % ±3, 392 MB | -13 % ±3, 390 MB | +23 % ±4, 382 MB |
| vscode-languageserver-node, `-b` | 8 | 1.69 s, 1,069 MB | -3 % ±3, 1,071 MB | **-2 % ±3, 1,044 MB** | -5 % ±3, 298 MB | -6 % ±2, 299 MB | -0 % ±3, 240 MB |
| yjs | 12 | 0.31 s, 222 MB | +6 % ±4, 223 MB | **+0 % ±3, 213 MB** | -7 % ±4, 194 MB | -8 % ±3, 186 MB | +13 % ±3, 137 MB |
| ky | 16 | 0.08 s, 70 MB | +0 % ±1, 71 MB | **-1 % ±1, 71 MB** | -15 % ±2, 60 MB | -17 % ±1, 61 MB | -5 % ±2, 52 MB |

Single (`--singleThreaded`):

| Project | Rounds | `main` | `main` again | **this branch** | `main`, own collector | this branch, own collector | tsgo |
|---|---:|---:|---:|---:|---:|---:|---:|
| type-fest | 2 | 35.29 s, 5,223 MB | +9 %, 5,238 MB | **-12 %, 5,029 MB** | +6 %, 5,565 MB | -18 %, 4,525 MB | +10 %, 5,408 MB |
| TypeScript 6 compiler, `--noEmit` | 8 | 1.87 s, 418 MB | -4 % ±4, 417 MB | **-4 % ±7, 372 MB** | -6 % ±6, 320 MB | -6 % ±7, 318 MB | -2 % ±5, 262 MB |
| TypeScript 6, `-b src` | 6 | 4.09 s, 997 MB | -2 % ±1, 997 MB | **-6 % ±1, 920 MB** | -9 % ±1, 352 MB | -13 % ±1, 345 MB | -3 % ±1, 356 MB |
| react-hook-form with tests | 8 | 2.20 s, 602 MB | -1 % ±6, 602 MB | **-6 % ±5, 530 MB** | -2 % ±8, 336 MB | -12 % ±5, 342 MB | +4 % ±5, 307 MB |

How to read it: **type-fest takes a fifth less time**, and is now clearly ahead of tsgo there, where `main` was behind. react-hook-form gains about 5 %. In the other projects the time does not change
measurably (the 6 % single-threaded in TypeScript's build is the exception), but they need up to 12 % less memory. With our own collector the two gains add up on type-fest: a third less time than `main`.
TypeScript's build needs 426 instead of 383 MB with the collector, because less garbage means that its last collection comes later.

## 6. Next steps, in order

1. Done: `main` into the clean branch.
2. Done (section 5): unit tests in debug and release; the scoreboard as a debug and a release build; execute baselines; `scripts/differential.py` with type-fest.
3. Each idea by itself. The branch `wip/span-checker` has switches for three of them, the others need a build of their commit. For the time: the same build twice in the
   series, and enough rounds that these two agree within 1 %. Allocation is exact, one run is enough (`--extendedDiagnostics`).
4. Parallel mode, which is how people run it: type-fest with base, new and tsgo in one series, 3 to 5 rounds, with peak memory.
5. Drop what does not pay for its code. The hint and the smaller tables have to show something.
6. **Tags in `SymbolTable`** (`wip/span-checker-tags`, Ast/Symbol.cs), as a commit by itself:
   - Property lookup is 8.4 % of react-hook-form-tests. 38 % of its 8.2 M lookups go to tables with 7 entries and find nothing, most likely the global type `Object`,
     which is asked when a property is not found elsewhere. Each reads 7 names through two references.
   - 86 % of its 154,000 tables have at most 4 entries, so tables of this size must not grow. They have no tags. Tables with 5 to 16 entries have one byte for each entry, in
     the field of the index, which is null for them today. Larger ones have the index.
   - A tag comes from the length, the first and the last character, and never decides alone. All paths that move an entry keep the tags right. The test
     `SymbolTableEqualsList` compares the table with a plain list over random operations around the borders 4, 5, 16 and 17.
   - It started from the prototype. For the clean branch: `git cherry-pick` of its last commit; only Ast/Symbol.cs and SymbolTests.cs change.
7. `getConditionalFlowTypeOfType` is 3 % of type-fest, nearly all from `getConditionalType`, which asks for the type of the same node each time. The result could be
   kept in `ConditionalRoot`. Not about spans, and it has to be shown that the result cannot change while types are being resolved.
8. `markLinkedReferences` walks the parents of each identifier with 5 delegates, about 1 % when TypeScript 6 is emitted (found on `wip/span-data`). One switch over
   `node.Kind` would do. Check that a node which matches one of the predicates is not tried for the others, as today.

## 7. On a Mac

- **Nothing here needs x64.** The new code uses `Math.BigMul`, which is one multiplication pair on ARM, `Span.LastIndexOf`, which .NET vectorizes for
  both, and in the tags `Vector128`. There is no `Vector256`, `Avx2` or `Bmi2` in the checker. `ExtractMostSignificantBits` takes a few instructions more on ARM than on x64.
  `KeyBuilderCollisions` tests the hash, but has only run on x64; the arithmetic is the same.
- **The numbers will differ.** An M4 has larger caches with lines of 128 bytes, and its memory is faster. The ideas about cache misses (mapper caches, tags, sort
  key) can be worth less there, those about allocation should not. A decision to drop one should also look at x64.
- **`perf` is only for Linux.** On a Mac: `xctrace record --template 'Time Profiler'`, or `sample`. `scripts/perf_summary.py` does not read those. Allocation by type and method
  (`tools/traceana`, recipe in BENCHMARKS.md) uses EventPipe and should work there, but was not tried.
- **2 MB pages** (`Core/BatchHeap.cs`) are only requested on Linux.

**A build with counters**, as for section 1: a static class with a dictionary from a name to a count, a sum and a histogram, printed at `ProcessExit`. Calls to it go where a
cache is asked (found or not, and the length of the list), into `ArrayTypeMapper.Map` (index of the hit), `keyBuilder.hash` (length), `SymbolTable.findPosition` (size of the table,
found or not) and `addTypesToUnion` (length, and how many neighbours are out of order before sorting). One checker and `--singleThreaded`, since it is not thread-safe. A normal
`dotnet build -c Release` is enough: counts do not depend on NativeAOT. It took under a minute for type-fest.

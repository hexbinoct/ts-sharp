# The checker's hot code, built around spans

Research on `wip/span-checker`, started from `wip/live-heap` (f9aaa77). The question: does the checker get faster if its hot
structures are built around `Span<T>`? This file has what was measured, each idea with the most it could gain, its result
and the verdict.

**State on 2026-12-25: the prototype works and pays; the work goes on on a Mac ([MAC.md](https://github.com/hexbinoct/ts-sharp/blob/main/docs/MAC.md)).
Not ready to merge: section 5 has what is not checked.**

| Branch | What is on it |
|---|---|
| `wip/span-checker-clean` | seven commits, one for each idea, without switches. Continue here |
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

| Check | State |
|---|---|
| Build | each of the seven commits builds in debug, without warnings |
| Unit tests, debug | the prototype: 11,596 pass, 17 skipped, 0 fail. The tip of the clean branch builds without warnings; its test run is not finished |
| Output of the prototype against its base, byte for byte (`scripts/compare_builds.py` is made from the script that did it) | equal in 9 projects, with all files written, type-fest included. Equal numbers of types, symbols and instantiations in TypeScript 6, react-hook-form-tests and type-fest |
| Compiler tests ("scoreboard"), debug build of the prototype | **only the first of 6 parts** (names with a and b): all 4,087 results of errors, js, types, symbols and traces are right. The second part was interrupted without a result, the others did not start |
| Execute baselines (`tsc`, `tsbuild`, `tscWatch`, `tsbuildWatch`), language service tests | not run |
| Differential with tsgo | not run |
| Parallel mode | builds with several checkers were compared (`-b`, and the projects without counts), but type-fest and all timings are `--singleThreaded` |
| `CompositeTypeCacheHitAllocations`: a lookup that finds a type allocates nothing | **not run**: this assertion is only in release builds, and the tests only ran in debug |
| Memory of the language server | not measured. Borrowed lists keep references to types until they are used again, but not longer than the checker lives |

The debug build matters for this branch: it throws the array of a released list away and checks the sort order and the hint (section 2).

## 6. Next steps, in order

1. `main` into the clean branch, after `wip/live-heap` is in `main`.
2. Unit tests in debug **and release**; the scoreboard as a debug build
   (`dotnet run --project tests/TsSharp.Baselines -c Debug -- run --no-scoreboard`) and as a release build; execute baselines; `scripts/differential.py` with type-fest.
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

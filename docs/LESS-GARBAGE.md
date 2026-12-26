# Fewer objects that nobody keeps

Branch `wip/less-garbage`, 2026-12-26, on `main` at efbe2f9. Linux x64, 4 cores. The task was part 4 of [WINDOWS.md](WINDOWS.md), and the memory of `--build` with .NET's collector.

## 1. What allocates, counted again

The census in [GC-REFCOUNT.md](GC-REFCOUNT.md), section 4, was older than several merges. This count comes from .NET's own events, one for about every 100 KB that is allocated, with the call stack
(`tools/traceana`, recipe in [BENCHMARKS.md](BENCHMARKS.md), "Profiling recipes"). `--callers N` is new: helpers such as lists are skipped, and the first N functions after them are shown.

```sh
dotnet run --project tools/traceana -c Release -- run.nettrace 100 --sites --callers 2             # everything
dotnet run --project tools/traceana -c Release -- run.nettrace 30 --sites System.String --callers 7   # who wants these texts?
```

What it showed, in percent of all that was allocated:

| | Where | Why |
|---|---|---|
| type-fest, 20 % | `createTupleTargetType` | Each tuple type of n elements makes n type parameters and n symbols, "0", "1" and so on, with their tables. Hardly anybody asks for the symbols |
| type-fest, 9 % | `getIndexTypeForMappedType` | Two mappers for each key, and lists that grow |
| `-b src`, 5 % | `Printer.Write` | A buffer as long as the source text for each .d.ts file, which was never given back |
| `-b src`, 4 % | `RewritesForImport` | Paths for the extension that a content mapper gives an import. There is no content mapper |
| vscode-languageserver-node, 3 % | `recordPotentialCollisionWith...`, `getLinesBetweenNodes` | A closure that also needs `this` is allocated where its function starts, needed or not. The code had copies of the variables in an inner block to avoid that, which does not help |
| all, 1-2 % each | `resolveCall`, flow junctions, stack of type resolutions, `signatureRelatedTo`, JSDoc comments, build information | objects, lists, delegates and texts for one call |

## 2. What changed, and what it brought

One commit for each. Bytes allocated (`--extendedDiagnostics --singleThreaded`), which is exact; the last line of a group is measured after it:

| | TypeScript 6 `src/compiler --noEmit` | the same, emit | TypeScript 6 `-b src` | vscode-languageserver-node `-b` | react-hook-form with tests | ky | type-fest |
|---|---:|---:|---:|---:|---:|---:|---:|
| `main` | 358 MB | 698 | 951 | 872 | 523 | 44.6 | 8,533 |
| Closures for collisions; `resolveCall`; rewrites without a mapper; one object for a mapper with one more mapping; type resolutions as structs; flow junctions | 321 | 659 | 870 | 815 | 505 | 43.8 | |
| Relater's delegates and empty sets; one scanner for single tokens; closures of the printer; buffers of writers and source maps; hashes without a copy; small loops | 314 | 565 | 789 | 717 | 496 | 41.2 | |
| JSDoc tokens; relative paths; build information; **symbols of tuples when they are needed** | 311 | 561 | 752 | 688 | 492 | 41.2 | 6,920 |
| Large files outside of the heap; large buffers for all threads; slices of tuples, inferred texts, `keyof`, properties of unions without copies | 302 | 552 | 739 | 686 | 474 | 40.8 | |
| Smaller type parameters; no copies of lists of signatures and type parameters | 300 | 550 | 735 | 677 | 467 | 40.8 | |
| Tables about nodes are used again for the next file that is emitted | 299 | 522 | 732 | 666 | 467 | 40.5 | not measured yet |

**Symbols of tuples.** `[a, b, c]` is a reference to a generic type `Tuple<T0, T1, T2>`, which `createTupleTargetType` makes, as in Go. Its properties `0`, `1`, `2` are now made one by one, when somebody asks
(`TupleType.getElementProperty`). The layout of a tuple's members no longer has a table of its own for each tuple type: first the elements, then `length`, then the members of `Array`, in one table for all tuples (`MemberLayout`). If a
program gives `Array` a property with a number as its name, each tuple gets a table of its own as before. The type parameters are still all made at once, because their ids decide the order of types. The number of symbols
in `--extendedDiagnostics` counts them as before, so that it is the same as tsgo's.

**Large buffers.** `ArrayPool.Shared` keeps one array of each size for each thread, up to 2 MB together, for the life of the process, and cannot be emptied. Buffers over 16 KB now come from `BufferPool`, where all threads share them:
at most one of each size for each core. It is emptied before a collection at the end of a project (our collector), before `--watch` waits, and when the language server is idle.

**Smaller type parameters.** 96 instead of 112 bytes: two flags are in the padding that each type has, and two fields that few type parameters use are in an object of their own.

**Files over 1 MB** (`checker.ts`) are read into memory outside of the heap, which goes back at once.

## 3. Time and memory

Not measured yet: `main` against this branch, with both collectors. The bytes above do not say what that brings in time.

Checked: the same output, files, exit codes and numbers of types, symbols and instantiations as `main` in the 8 cases of `scripts/compare_builds.py` (type-fest is still to run); 11,632 unit tests on a debug build of the first half of the
commits, and the 1,546 about the code that changed on the whole; debug builds, which check borrowed lists, compile TypeScript 6 and vscode-languageserver-node.

## 4. A collection at the end of each project with .NET's collector: no

At the end of a project of `-b` nearly everything is dead: 45 to 90 MB survive. Tried: a full, blocking, non-compacting collection when the projects that have ended allocated at least 128 or 300 MB together, on all cores. "And allowance" asks for no
collection before another 2 GB afterwards, as at the start. Default collector, times against no collection:

| | rounds | none: wall, peak | again | from 128 MB | from 300 MB | from 128 MB, and allowance |
|---|---:|---:|---:|---:|---:|---:|
| TypeScript 6 `-b src` | 8 | 1.94 s, 907 MB | +1.6 % ± 2.5, 915 MB | +8.8 % ± 1.4, 793 MB | +7.5 % ± 2.4, 803 MB | +13.2 % ± 1.7, 678 MB |
| the same, single-threaded | 4 | 4.39 s, 750 MB | +9.4 % ± 4.7, 751 MB | -1.8 % ± 2.7, 709 MB | +3.1 % ± 10.9, 735 MB | -0.2 % ± 4.6, 685 MB |
| vscode-languageserver-node `-b` | 6 | 1.62 s, 861 MB | +5.1 % ± 1.6, 859 MB | +15.3 % ± 1.0, 657 MB | +8.5 % ± 1.4, 843 MB | +23.4 % ± 3.6, 577 MB |

One collection takes 35 to 65 ms although only 45 to 90 MB are alive, and asking for a new allowance another 30 to 45 ms. A whole build takes 2 s, so 2 % of the time is less than one collection. Our own collector does the same work in a
quarter of the time and has this hint already. So the policy with .NET's collector stays as it is: what is allocated less is what its peak is lower.

## 5. What is left

- **Type parameters of tuples**: 8 % of what type-fest allocates, all of it alive until the end. They could be made late, too, if their ids were set aside: a tuple type would need a mapper of its own that finds a type parameter by its id, and its base type
  `Array<T0 | T1 | ...>` a way to be instantiated without them. The counts of types and instantiations would have to stay.
- **Tables that double**: the results of comparing types are 3 % of type-fest, half of it old tables.
- Everything else is below 1 % each: tokens and nodes, symbols, links and types that live as long as the program.

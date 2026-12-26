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
| Tables about nodes are used again for the next file that is emitted | 299 | 522 | 732 | 666 | 467 | 40.5 | |

**Symbols of tuples.** `[a, b, c]` is a reference to a generic type `Tuple<T0, T1, T2>`, which `createTupleTargetType` makes, as in Go. Its properties `0`, `1`, `2` are now made one by one, when somebody asks
(`TupleType.getElementProperty`). The layout of a tuple's members no longer has a table of its own for each tuple type: first the elements, then `length`, then the members of `Array`, in one table for all tuples (`MemberLayout`). If a
program gives `Array` a property with a number as its name, each tuple gets a table of its own as before. The type parameters are still all made at once, because their ids decide the order of types. The number of symbols
in `--extendedDiagnostics` counts them as before, so that it is the same as tsgo's.

**Large buffers.** `ArrayPool.Shared` keeps one array of each size for each thread, up to 2 MB together, for the life of the process, and cannot be emptied. Buffers over 16 KB now come from `BufferPool`, where all threads share them:
at most one of each size for each core. It is emptied before a collection at the end of a project (our collector), before `--watch` waits, and when the language server is idle.

**Smaller type parameters.** 96 instead of 112 bytes: two flags are in the padding that each type has, and two fields that few type parameters use are in an object of their own.

**Files over 1 MB** (`checker.ts`) are read into memory outside of the heap, which goes back at once.

## 3. Time and memory

This branch together with [CHECKER-LOOKUPS.md](CHECKER-LOOKUPS.md) and [LSP-LATENCY.md](LSP-LATENCY.md), as they went into `main` on 2026-12-26. Wall time against `main` before it, and peak memory; "own collector" is the default on Linux x64.
The machine was less steady than usual: two series of the same program differ by up to 6 %.

| Project | Rounds | `main` | `main` again | **this branch** | `main`, own collector | this branch, own collector | tsgo |
|---|---:|---:|---:|---:|---:|---:|---:|
| type-fest | 6 | 17.66 s, 5,363 MB | -2 % ±2, 5,408 MB | **-21 % ±3, 4,958 MB** | -18 % ±2, 5,178 MB | -34 % ±2, 4,376 MB | +11 % ±3, 6,668 MB |
| TypeScript 6 compiler, `--noEmit` | 14 | 1.04 s, 437 MB | +5 % ±3, 437 MB | **+0 % ±3, 368 MB** | -7 % ±2, 326 MB | -6 % ±3, 320 MB | +1 % ±2, 308 MB |
| TypeScript 6 compiler, emit | 10 | 1.76 s, 765 MB | -6 % ±3, 764 MB | **-8 % ±4, 586 MB** | -3 % ±2, 445 MB | -14 % ±2, 430 MB | +15 % ±5, 499 MB |
| TypeScript 6, `-b src` | 12 | 2.14 s, 1,096 MB | +3 % ±2, 1,103 MB | **-2 % ±2, 852 MB** | +2 % ±2, 425 MB | -6 % ±2, 326 MB | +5 % ±2, 416 MB |
| react-hook-form with tests | 14 | 0.87 s, 639 MB | -5 % ±4, 639 MB | **-1 % ±3, 574 MB** | -9 % ±3, 390 MB | -11 % ±3, 365 MB | +23 % ±4, 385 MB |
| vscode-languageserver-node, `-b` | 8 | 1.81 s, 1,045 MB | -3 % ±2, 1,046 MB | **-8 % ±2, 817 MB** | -2 % ±3, 301 MB | -8 % ±3, 243 MB | +5 % ±3, 240 MB |
| yjs | 12 | 0.32 s, 214 MB | +5 % ±2, 213 MB | **+8 % ±5, 191 MB** | -6 % ±3, 186 MB | -12 % ±3, 172 MB | +10 % ±3, 137 MB |
| ky | 16 | 0.11 s, 69 MB | -4 % ±3, 70 MB | **+5 % ±4, 68 MB** | -11 % ±3, 60 MB | -13 % ±3, 58 MB | -5 % ±4, 52 MB |

With `--singleThreaded`:

| Project | Rounds | `main` | `main` again | **this branch** | `main`, own collector | this branch, own collector | tsgo |
|---|---:|---:|---:|---:|---:|---:|---:|
| type-fest | 1 | 37.33 s, 5,034 MB | -12 %, 5,022 MB | **-16 %, 4,834 MB** | -18 %, 4,521 MB | -31 %, 3,771 MB | +9 %, 5,539 MB |
| TypeScript 6 compiler, `--noEmit` | 8 | 1.91 s, 371 MB | -0 % ±1, 372 MB | **-2 % ±1, 316 MB** | -6 % ±1, 318 MB | -9 % ±2, 284 MB | +1 % ±1, 267 MB |
| TypeScript 6, `-b src` | 6 | 4.23 s, 920 MB | -1 % ±2, 918 MB | **-5 % ±2, 715 MB** | -10 % ±2, 345 MB | -14 % ±2, 300 MB | +1 % ±2, 360 MB |
| react-hook-form with tests | 8 | 2.33 s, 530 MB | +2 % ±4, 531 MB | **-0 % ±4, 479 MB** | +5 % ±6, 342 MB | -10 % ±4, 330 MB | +12 % ±4, 310 MB |

A longer and steadier series for the two smallest, .NET's collector: ky -0.2 % ± 0.8 (60 rounds, again -0.3 % ± 1.1), yjs -1.2 % ± 0.5 (40 rounds, again +0.3 % ± 0.6).

Checked: everything in [CONTRIBUTING.md](../CONTRIBUTING.md), and the same output, files, exit codes and numbers of types, symbols and instantiations as `main` (`scripts/compare_builds.py`) with both collectors.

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

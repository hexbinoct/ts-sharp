# Work that continues on a Mac

Several machines work on ts-sharp; [WINDOWS.md](WINDOWS.md) has the list. The garbage collector (`wip/gc*`) stays on Linux x64, the only system it runs on so far.
Everything that makes ts-sharp itself smaller and faster goes on on a Mac (Apple silicon). This page is for whoever starts there.

**Do not touch `wip/gc*` on the Mac, and the Linux side does not touch the branches below.** `wip/span-data` belongs to the Windows machine ([WINDOWS.md](WINDOWS.md)).
All may merge into `main`: pull first, and run the checks on the merged state.

## Set up

Needed: Xcode's command line tools (`xcode-select --install`), the .NET SDK 11.0.101 or later for arm64, Go 1.22 or later (it fetches
the version that TypeScript asks for), Node with npm, and Python 3. Then:

```sh
git clone https://github.com/hexbinoct/ts-sharp && cd ts-sharp
python3 scripts/fetch_reference.py
dotnet build TsSharp.slnx
python3 scripts/differential.py ~/ts-sharp-work        # builds tsgo and tssharp, fetches the test projects, compares both
```

Keep the machine awake while it works, with its power supply connected: `caffeinate -i` in a terminal.

If several agents work at the same time, each has its own worktree and branch (`git worktree add ../ts-sharp-<name> <branch>`, with symbolic
links to `external` in it), and all heavy commands go through `scripts/turns.py`: `turns.py work` for builds and tests, `turns.py bench` for
measurements, which then run alone. A program that may hang runs with a time limit that kills it.

## First: does main work on a Mac?

Nobody has run the current version on macOS. So before anything else, all checks of [CONTRIBUTING.md](../CONTRIBUTING.md) on `main`. A failure
there is a finding of its own, not one of the branches: fix it on a branch `wip/macos`. Likely places:

- watching files (`src/TsSharp.Compiler/FsWatch/FSEvents.cs`, `Kqueue.cs`) has never run, and the tests `fsevents_darwin_*_test` of tsgo are not ported
- file names: macOS ignores case by default, and may store accents in another form
- code with x64 instructions needs its general or ARM path, and that path has only been tested as far as the unit tests do it

Write the results into [STATUS.md](STATUS.md), "What was checked".

## Then: the branches, in this order

| Branch | What | Details |
|---|---|---|
| `wip/span-checker-clean` | lookups by span in the checker: type-fest -16 % time and -47 % allocated (single-threaded). Compiles, unit tests pass; the other checks are open | `docs/SPAN-CHECKER.md` on that branch, section 6 |
| `wip/live-heap-ns` | lists of one node without an array | `docs/LIVE-HEAP.md` |
| `wip/live-heap-text` | source text in one byte per character. A proof only | `docs/LIVE-HEAP.md` |

`wip/live-heap` is in `main` since 2026-12-25. `wip/span-checker-clean` starts from an early state of it: merge `main` into it first. `wip/span-checker` is the prototype of the same work, with switches for measuring; `wip/span-checker-tags`
is the next idea (tags in SymbolTable), and has never been compiled.

What a change has to show before it is merged:

1. All checks of CONTRIBUTING.md, and `scripts/differential.py` with type-fest. Any changed output is a mistake, not a trade.
2. Numbers from before and after, in turns (ABBA), with the old version twice in the series: what the old version differs from itself is what cannot
   be seen on that day. Decide how to evaluate before the run. No project may need more than 2 % more CPU time, unless the memory is worth it and the text says so.
3. Peak memory, too, in parallel mode as well as with `--singleThreaded`.
4. One commit for each idea, with its number. Where the code leaves the structure of the Go sources, a comment says so, for the next version that is ported.

**`wip/span-checker-clean` was reviewed: read `docs/SPAN-CHECKER-REVIEW.md` on `wip/span-checker-review` first** (the same branch plus the review and `tools/hashcheck`).
Borrowed lists, sort order and the order in which types are created were found right. Before the merge:

- **The hash of cache keys has to change for texts.** Two keys with the same 128 bits are taken for the same type without comparing them, and for template literal types two texts with
  the same key can be computed in seconds. Texts have to go through `Xxh3.Hash128`, with both halves and the length mixed in; ids stay as they are. Add the two pairs of the
  review as a unit test, and one test that compiles them: `${T}A` and `${T}B` must stay different types.
- Run the families of keys in `tools/hashcheck` that have no result yet, and the real keys of all projects.
- The position hint of `ArrayTypeMapper` is wrong if a type stands twice in the sources of a mapper. Show that it cannot, or take the first place as Go does.
- Not reviewed in detail: intersections, tuples, and template texts that are put together on the stack.

Numbers from the two machines cannot be compared. For a comparison with tsgo, measure tsgo on the same machine in the same series.

## Then: allocations that can go

A census of all objects (`docs/GC-REFCOUNT.md` on `wip/gc-refcount`, section 4, with the top 20 types and methods) found that 122 of 525 MB in TypeScript 6
and 1,125 of the first 3,972 MB in type-fest are never stored into the heap. They are candidates for the stack, or for borrowed buffers. It was made with `main` before
the branches above, so look first at what `wip/span-checker` has already removed.

- `keyBuilder.growOverflow`: 13 MB in TypeScript 6, 107 MB in type-fest.
- `CompositeTypeMapper`: 70 MB in type-fest.
- `recordPotentialCollisionWithWeakMapSetInGeneratedCode` and `...WithReflectInGeneratedCode`: a closure for each call, needed or not. 117,000 objects in TypeScript 6.
- `AppendPathWithLeadingDotSegments`: 8.5 MB of strings in TypeScript 6. `resolveCall`: 4.5 MB of `CallState`.
- In `-b`, half of the 70 MB that survive the first project are buffers in pools (`char[]` 23 MB, `byte[]` 12 MB). Give the large ones back when a project ends.

## Later

- The table of [BENCHMARKS.md](BENCHMARKS.md) for a Mac.
- The garbage collector on ARM: the parts in assembly (`src/TsSharp.Gc/link`), the clock, and the linking are for Linux x64. Only when its design has settled.

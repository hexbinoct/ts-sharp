# Work that continues on a Mac

From 2026-12-25, two machines work on ts-sharp. The garbage collector (`wip/gc*`) stays on Linux x64, the only system it runs on so far.
Everything that makes ts-sharp itself smaller and faster goes on on a Mac (Apple silicon). This page is for whoever starts there.

**Do not touch `wip/gc*` on the Mac, and the Linux side does not touch the branches below.** Both sides may merge into `main`: pull
first, and run the checks on the merged state.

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
| `wip/live-heap` | 11-16 % less live data. **The Linux side finishes this one:** all checks have passed, its timing is running, then it goes into `main` | `docs/LIVE-HEAP.md` on that branch |
| `wip/span-checker-clean` | lookups by span in the checker: type-fest -16 % time and -47 % allocated (single-threaded). Compiles, unit tests pass; the other checks are open | `docs/SPAN-CHECKER.md` on that branch, section 6 |
| `wip/span-data` | printer, names, emit: 6-12 % less CPU time when files are written (single-threaded). Compiles, unit tests pass; the other checks are open | `docs/SPAN-DATA.md` on that branch |
| `wip/live-heap-ns` | lists of one node without an array | `docs/LIVE-HEAP.md` |
| `wip/live-heap-text` | source text in one byte per character. A proof only | `docs/LIVE-HEAP.md` |

`wip/span-checker-clean` and `wip/span-data` start from an early state of `wip/live-heap`; both still merge with it without conflicts. So wait until that one is in
`main` (see its log), then merge `main` into them. `wip/span-checker` is the prototype of the same work, with switches for measuring; `wip/span-checker-tags`
is the next idea (tags in SymbolTable), and has never been compiled.

What a change has to show before it is merged:

1. All checks of CONTRIBUTING.md, and `scripts/differential.py` with type-fest. Any changed output is a mistake, not a trade.
2. Numbers from before and after, in turns (ABBA), with the old version twice in the series: what the old version differs from itself is what cannot
   be seen on that day. Decide how to evaluate before the run. No project may need more than 2 % more CPU time, unless the memory is worth it and the text says so.
3. Peak memory, too, in parallel mode as well as with `--singleThreaded`.
4. One commit for each idea, with its number. Where the code leaves the structure of the Go sources, a comment says so, for the next version that is ported.

Points for the review of `wip/span-checker-clean`: the rules for borrowed lists (sections 2 and 3 of its document answer the questions about exceptions, recursion
and sort order), and the new hash for cache keys. The checker takes two keys for the same if their 128 bits are the same, without comparing what they were made of. So a weak
hash gives wrong types without any error: test it for collisions with the real keys of all projects, and with small and regular numbers. For `wip/span-data`: why each skipped walk cannot change
the output, with a test for a CommonJS file and one for an expando.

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

# Work on a Windows machine

From 2026-12-26, up to three machines work on ts-sharp, each on its own branches, so that nobody does anything twice:

| Machine | Work | Guide |
|---|---|---|
| Linux x64 (cloud) | the garbage collector: `wip/gc*` | [STATUS.md](STATUS.md), "In progress" |
| Mac | does `main` work on macOS (`wip/macos`); lists of one node without an array: `wip/live-heap-ns` | [MAC.md](MAC.md) |
| Windows | Next: our garbage collector, `wip/gc-windows`. Done: `main` works on Windows; printer, names and emit; lookups by span in the checker | `docs/GC-WINDOWS.md` on that branch |

All may merge into `main`: pull first, and run the checks on the merged state.

## Set up

Needed: the .NET SDK 11.0.101 or later, "Desktop development with C++" of Visual Studio or its Build Tools (for NativeAOT), Git, Python 3, Go 1.22 or later (it
fetches the version that TypeScript asks for), Node with npm. In PowerShell:

```powershell
git config --global core.longpaths true
git clone https://github.com/hexbinoct/ts-sharp C:\src\ts-sharp
cd C:\src\ts-sharp
python scripts/fetch_reference.py
dotnet build TsSharp.slnx
```

Take a short folder such as `C:\src`: some paths in TypeScript's tests are long. The virus scanner looks at each of the 70,000 files and makes everything slower. If it is
your decision to make on this machine, exclude the folder; on a computer that belongs to a company, ask first.
Switch off sleep while plugged in, if it is to work alone.

## 1. Does main work on Windows?

**Done on 2026-12-26:** yes, after five fixes. Results in [STATUS.md](STATUS.md), "What was checked". Left: using it in VS Code for real work. What
follows is how it was to be done, for the next time. The file watcher's tests need a machine that is not overloaded, and compilers that run at the same time need memory: Docker or
WSL can hold 20 GB of it.

Nobody had run the current version there. Run all checks of [CONTRIBUTING.md](../CONTRIBUTING.md) on `main` with `python` in place of `python3`, and write down every failure
before fixing any: often several have one cause. Fixes go to `wip/windows`, and from there into `main`. Look especially at these:

- **Watching files.** `src/TsSharp.Compiler/FsWatch/WindowsBackend.cs` has never run. Its tests (`tests/TsSharp.Tests/FsWatch`, `FsWatchTestUtil.cs`) are skipped on Linux.
  Afterwards by hand: `tssharp -w` and `tssharp -b -w` in a small project; change, add, rename and delete files and folders.
- **Stack size.** NativeAOT gives Windows programs 1.5 MB for the main thread. The project sets its own size for pool threads, tested on Linux only ([M8.md](M8.md), 3.3). Compile
  `external/TypeScript/tsc/testdata/tests/cases/compiler/binderBinaryExpressionStress.ts` with the published `tssharp.exe`, in parallel mode and with `--singleThreaded`. It must not crash.
- **Paths:** drive letters in both cases, `\\server\share`, long paths, files that differ only in case.
- **The language server** through standard input and output and through a named pipe, and in VS Code ([M8.md](M8.md), 5.2).
- **The differential test** (`python scripts/differential.py C:\src\work`) was written on Linux, and makes some symbolic links, which need the developer mode of Windows. If a part
  of the script does not work on Windows, fix the script.

A test that asserts something about Linux is not a reason to change the product: compare with what tsgo does on Windows (`go -C external/TypeScript/tsc build ./cmd/tsc`).
At the end, a table for Windows in [STATUS.md](STATUS.md), "What was checked", and the row in README.md, "State".

## 2. `wip/span-data`: done

All checks pass on Windows. It is in `main` since 2026-12-26 ([SPAN-DATA.md](SPAN-DATA.md)).

## 3. `wip/span-checker-review`: lookups by span in the checker

**Done on 2026-12-26, and in `main`.** What follows is the task as it was. Results: [SPAN-CHECKER.md](SPAN-CHECKER.md), section 5a. Part 4 is with the Linux machine.

The largest gain that is still open: type-fest -16 % time and -47 % allocated, single-threaded. It compiles and its unit tests pass; the rest is in section 6 of `docs/SPAN-CHECKER.md` on
that branch. Work on `wip/span-checker-review` (it is `wip/span-checker-clean` with the review and `tools/hashcheck`), and merge `main` into it first. `wip/span-checker` is the prototype of the
same work, with switches for measuring; `wip/span-checker-tags` is the next idea (tags in SymbolTable), and has never been compiled.

**`wip/span-checker-clean` was reviewed: read `docs/SPAN-CHECKER-REVIEW.md` on `wip/span-checker-review` first** (the same branch plus the review and `tools/hashcheck`).
Borrowed lists, sort order and the order in which types are created were found right. Before the merge:

- **The hash of cache keys has to change for texts.** Two keys with the same 128 bits are taken for the same type without comparing them, and for template literal types two texts with
  the same key can be computed in seconds. Texts have to go through `Xxh3.Hash128`, with both halves and the length mixed in; ids stay as they are. Add the two pairs of the
  review as a unit test, and one test that compiles them: `${T}A` and `${T}B` must stay different types.
- Run the families of keys in `tools/hashcheck` that have no result yet, and the real keys of all projects.
- The position hint of `ArrayTypeMapper` is wrong if a type stands twice in the sources of a mapper. Show that it cannot, or take the first place as Go does.
- Not reviewed in detail: intersections, tuples, and template texts that are put together on the stack.

What a change has to show is in [MAC.md](MAC.md), "What a change has to show before it is merged". type-fest needs about 7 GB of memory.

## 4. Allocations that can go

**Taken by the Linux machine on 2026-12-26 (`wip/less-garbage`).** Nothing is waiting for the Windows machine now; [STATUS.md](STATUS.md) says what is.

A census of all objects (`docs/GC-REFCOUNT.md` on `wip/gc-refcount`, section 4, with the top 20 types and methods) found that 122 of 525 MB in TypeScript 6
and 1,125 of the first 3,972 MB in type-fest are never stored into the heap. They are candidates for the stack, or for borrowed buffers. It was made with `main` before
the branches above, so look first at what `wip/span-checker` has already removed.

- `keyBuilder.growOverflow`: 13 MB in TypeScript 6, 107 MB in type-fest.
- `CompositeTypeMapper`: 70 MB in type-fest.
- `recordPotentialCollisionWithWeakMapSetInGeneratedCode` and `...WithReflectInGeneratedCode`: a closure for each call, needed or not. 117,000 objects in TypeScript 6.
- `AppendPathWithLeadingDotSegments`: 8.5 MB of strings in TypeScript 6. `resolveCall`: 4.5 MB of `CallState`.
- In `-b`, half of the 70 MB that survive the first project are buffers in pools (`char[]` 23 MB, `byte[]` 12 MB). Give the large ones back when a project ends.

Times on Windows can only be compared with times from the same machine and series. `scripts/turns.py` does not work on Windows, so let only one agent at a time measure.

## With WSL

If WSL 2 is on the machine, it is a full Linux x64, on which everything works, the garbage collector included. It is the better place for the measurements of part 3:
clone into the file system of Linux (`~/ts-sharp`, not `/mnt/c`) and run `bash scripts/cloud_setup.sh`.

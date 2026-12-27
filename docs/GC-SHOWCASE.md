# A garbage collector for one program

ts-sharp is a TypeScript compiler written in C#. Such a program normally runs with the garbage collector of .NET, which has to be good for every program there is: servers, games, spreadsheets. This
one has its own, made for this compiler only. It is about 3,000 lines of C++ and assembly, and takes the place of .NET's when the program is linked. On Linux x64, and on Macs with Apple silicon ([GC-MACOS.md](GC-MACOS.md)), it is the default; on
other systems ts-sharp still has .NET's.

This page says what it does differently, why that is right here, and what it cannot do. The design with all measurements is in [GC.md](GC.md), the changes around the collector in
[GC-RUNTIME.md](GC-RUNTIME.md), the code in [src/TsSharp.Gc](../src/TsSharp.Gc/README.md).

## What it brings

Peak memory, and the difference in wall time to ts-sharp with .NET's collector ("Today": it was the default when this was measured). "Ours" is without object headers, see below. tsgo is Microsoft's TypeScript 7, the Go program that ts-sharp was ported from.

| Project | Rounds | Today | .NET, tuned | **Ours** | Ours, with headers | tsgo |
|---|---:|---:|---:|---:|---:|---:|
| TypeScript 6, `-b src` | 20 | 1.94 s, 1207 MB | +33 % ±1, 529 MB | **-1 % ±1, 385 MB** | +1 % ±1, 415 MB | -0 % ±1, 448 MB |
| TypeScript 6 compiler, emit | 8 | 1.78 s, 826 MB | +24 % ±3, 469 MB | **+2 % ±1, 445 MB** | +10 % ±1, 470 MB | -1 % ±1, 482 MB |
| TypeScript 6 compiler, `--noEmit` | 14 | 0.96 s, 498 MB | +33 % ±2, 383 MB | **+1 % ±1, 360 MB** | +5 % ±1, 375 MB | -1 % ±1, 305 MB |
| react-hook-form with tests | 14 | 0.79 s, 724 MB | +55 % ±2, 403 MB | **+8 % ±1, 390 MB** | +24 % ±2, 435 MB | +26 % ±1, 388 MB |
| vscode-languageserver-node, `-b` | 8 | 1.62 s, 1073 MB | +24 % ±1, 307 MB | **-2 % ±1, 298 MB** | +2 % ±1, 307 MB | -5 % ±1, 240 MB |
| yjs | 16 | 0.30 s, 227 MB | +39 % ±2, 176 MB | **-12 % ±2, 200 MB** | -10 % ±2, 225 MB | +7 % ±2, 138 MB |
| ky | 20 | 0.09 s, 76 MB | +1 % ±3, 67 MB | **-16 % ±3, 67 MB** | -15 % ±2, 71 MB | -13 % ±3, 52 MB |
| type-fest | 6 | 18.77 s, 5536 MB | +1 % ±1, 5123 MB | **-10 % ±2, 5614 MB** | -2 % ±2, 5860 MB | -7 % ±1, 6361 MB |

The same with one thread for the compiler (`--singleThreaded`; the collector still uses all cores):

| Project | Rounds | Today | .NET, tuned | **Ours** | Ours, with headers | tsgo |
|---|---:|---:|---:|---:|---:|---:|
| TypeScript 6, `-b src` | 8 | 4.37 s, 1018 MB | +15 % ±1, 426 MB | **-7 % ±1, 350 MB** | -4 % ±2, 353 MB | -10 % ±1, 353 MB |
| TypeScript 6 compiler, emit | 6 | 3.44 s, 753 MB | +17 % ±1, 384 MB | **-2 % ±2, 401 MB** | +4 % ±1, 413 MB | -5 % ±1, 386 MB |
| TypeScript 6 compiler, `--noEmit` | 10 | 1.98 s, 428 MB | +22 % ±1, 309 MB | **-5 % ±1, 318 MB** | -2 % ±1, 332 MB | -9 % ±1, 261 MB |
| react-hook-form with tests | 8 | 2.22 s, 609 MB | +21 % ±3, 345 MB | **-3 % ±2, 341 MB** | +3 % ±2, 376 MB | +7 % ±2, 309 MB |
| vscode-languageserver-node, `-b` | 6 | 3.10 s, 888 MB | +12 % ±1, 294 MB | **-8 % ±1, 250 MB** | -3 % ±1, 262 MB | -11 % ±1, 201 MB |
| yjs | 10 | 0.58 s, 207 MB | +29 % ±2, 163 MB | **-9 % ±1, 180 MB** | -4 % ±2, 202 MB | -2 % ±2, 120 MB |
| ky | 14 | 0.11 s, 74 MB | +11 % ±6, 64 MB | **-15 % ±3, 64 MB** | -14 % ±3, 67 MB | -14 % ±3, 47 MB |
| type-fest | 2 | 33.23 s, 5233 MB | +5 %, 4488 MB | **+12 %, 5570 MB** | +12 %, 5755 MB | +1 %, 5242 MB |

*How it was measured:* 4 cores of an Intel Xeon at 2.1 GHz, Linux, .NET 11.0.1, 2026-12-26; ts-sharp from commit 4c577e9 of main in all variants, the collector from 272831c. Every round runs all programs one after the other in random order. Memory and today's time are medians,
the differences are means of the paired rounds ± standard error. Today's program against itself differed by up to 1.6 % in the first table, and by up to 5 % in the second (react-hook-form, type-fest), so smaller differences mean nothing. No run failed, and output and written files were always the same.

*".NET, tuned"* is .NET's own collector with the best settings that we found for memory: 16 MB for new objects instead of a budget that grows with the cache and the cores, and no collections in the background.

*Where ours is not the best:*

- type-fest is the largest heap by far. .NET's tuned collector needs 9 % less memory there, in today's time, because it moves objects together. With one thread, ours is 12 % slower than today (only two rounds), and needs more memory than .NET's collector and tsgo.
- yjs needs less memory with .NET's tuned collector (176 against 200 MB), but takes 39 % longer.
- With one thread, .NET's tuned collector also needs 3 to 4 % less for the TypeScript 6 compiler (`--noEmit` and emit), and takes 17 to 22 % longer.
- tsgo needs clearly less for the small and middle projects and for `--noEmit`: it has less data alive. That is a matter of the program, and no collector changes it.
- Where 1 or 2 % matter: with parallel checking, today's program without collections is still as fast on TypeScript 6, and 8 % faster on react-hook-form with tests.

Today's ts-sharp avoids collections: a compilation ends soon, so it takes up to 2 GB before the first one. That is fast, and needs up to three times the memory. The question was whether that memory can be had back without the time.

## What is special about a compiler

We measured before we designed ([GC.md](GC.md), section 1, and the study that it refers to). Three things decided nearly everything:

- **Most of what survives for a moment stays until the end.** Syntax trees, symbols and types are needed until the project is done. The rest dies within a few milliseconds.
- **The dead and the living lie next to each other**, three to five small objects at a time (64 bytes on average), not in separate regions.
- **The process ends.** Only the largest amount of memory that it ever had matters, not what it has given back in between.

## What it does differently

| | .NET's collector | This one | Why |
|---|---|---|---|
| Objects | are moved together, to close the gaps | never move | Most of them live on. Copying them costs time, and memory for the copies |
| Gaps | go away by moving | are filled with new objects, from 64 bytes on | A map with one bit for 16 bytes shows them exactly |
| Work in a collection | young objects often, old ones seldom | everything, on all cores, two to ten times in a run | It is cheap: marking 200 MB takes about 30 ms on 4 cores |
| When | when the budget for young objects is used | after 288 MB, then after 128 MB or a quarter of what is alive, and when a project of a build has ended; but not before the memory that the process has is full again | Early collections cost time and change nothing about the peak |
| Writing a reference into an object | is reported to the collector, with a call each time | is one machine instruction | Who looks at everything need not know what has changed |
| Heaps over 512 MB | the same | then collections begin to look only at what is new, and the collector changes the program's code while it runs, so that these writes are reported from then on | There, looking at everything would cost seconds |
| The 8 bytes before each object | hold a lock and a hash code | are not there (optional) | 1 to 3 % of the objects ever use them (14 % when files are written), and they are a tenth of the heap |

Little of this is new by itself. Marking in place, bitmaps beside the heap, filling gaps ([Immix](https://www.steveblackburn.org/pubs/papers/immix-pldi-2008.pdf), 2008) and "sticky" marks (Demers and others, POPL 1990) are decades old; [GC.md](GC.md), section 11, has the sources. What a general collector cannot do is leave out the rest. Even changing the program's code while it runs is known: Java's ZGC adjusts its barriers that way ([JEP 439](https://openjdk.org/jeps/439)). Here it goes one step further: until the heap is large, there is no barrier at all, not even a test.

## In an editor

A language server lives for hours, and each edit throws away the type checker of the text before. So there the collector works in another way ([GC-LSP.md](GC-LSP.md)): it collects right after an
answer, while nobody waits, looks only at new objects from the start, and takes an object for old only when it has survived two collections. A long collection is given up when the user goes on typing.

| TypeScript 6 open, 80 edits, 2 sessions each (median) | .NET's collector | this one | tsgo |
|---|---:|---:|---:|
| Memory while typing, average | 380 MB | **265 MB** | 248 MB |
| Pause, median / longest | 29 / 117 ms | **3.5 / 36 ms** | 0.1 / 0.3 ms |
| From an edit to its errors | 84 ms | 83 ms | 73 ms |
| First references of a name | 185 ms | 221 ms | 217 ms |
| Memory after 33 s of nothing | 328 MB | 383 MB | 331 MB |

After 1,000 edits it stays at about 520 MB, where .NET's reaches 784 and still grows. At rest it needs more, since it cannot push objects together. These sessions ran with object headers.

## What it cannot do

- **It is for this program.** Another .NET program should work with it, but nobody has tried one besides the stress tests, and it might be slower or need more memory: one whose objects mostly die later than "at once" or whose heap stays the same size for hours has other needs. ts-sharp's language server is such a case. It gets a policy of its own (below).
- **It stops the program.** All threads wait while it marks, about 20 ms each time and at most 38 ms in TypeScript's own build (6 collections, 0.1 s together), but up to 0.44 s in type-fest with its 5 GB (68 collections, 3.3 s together). A compiler does not mind; a program with a window would.
- **Only Linux on x64** so far. The method carries over to Windows and macOS (GC-RUNTIME.md says how), but nobody has written it. On macOS with Apple processors code cannot be changed while it runs, so large heaps would be slower there.
- **Gaps under 64 bytes are lost**, about 6 % of the living heap, and nothing can ever make them good, since nothing moves.
- **It depends on the inside of .NET 11.0.1.** With any other version the program is built with .NET's collector (and the build stops if ours is asked for by name), because a wrong assumption would not always show at once. A new version needs a look at the places that GC-RUNTIME.md lists, and a run of the tests.
- **Without object headers it needs a changed copy of one class of .NET's core library**, which the build makes from the installed SDK. That is allowed by its license and not supported by Microsoft. With headers, the library stays as it is, and the program needs 3 to 13 % more memory, and up to 16 points more time (react-hook-form with tests; 1 to 8 for the others).
- **Without headers, `lock (x)` costs more for an object that is locked for the first time**, about 0.3 µs: locks are in a table, from which each collection takes those of dead objects. A test that locks 4.8 million short-lived objects
  takes 1.3 s in place of 0.5 s. This compiler never has more than 6,400 entries beside millions of objects.
- No profiler, no `dotnet-gcdump`, and `GC.TryStartNoGCRegion` always says no.

## How to build it

Linux x64, the .NET SDK 11.0.1xx, clang and lld.

```sh
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -o out                             # ours, without object headers
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGcHeaders=true -o out    # ours, with object headers
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGc=false -o out          # .NET's
```

There is nothing to set at run time. `TSGC_STATS=1` prints at the end what the collector has done, `TSGC_STATS=2` a line for each collection. All settings, for experiments, are in [src/TsSharp.Gc/README.md](../src/TsSharp.Gc/README.md).

## How we know that it is right

A mistake in a collector shows up later, somewhere else, once in a hundred runs. So the output of the compiler is not enough:

- With `TSGC_VERIFY=1` it checks the whole heap before and after each collection, and overwrites what is free.
- A stress program (`tests/TsSharp.GcStress`) does with objects what a compiler does not, with many threads and random seeds.
- We planted errors on purpose, to see that the tests find them. Some they did not find at first, and the tests got better.
- 1,008 compilations with this version, 528 of them whole builds, were compared with those of .NET's collector: output, exit code, and the declaration files that they wrote. None differed.
- Two reviews, by reading alone, found fifteen errors and gaps that no test had seen, from a possible hang to a missing check of the .NET version.

What was wrong on the way, and how it was found, is in [GC.md](GC.md), "What tests and reviews found". That list may be the most useful part for somebody who wants to write one.

## What we would tell somebody who starts

1. Measure the program first: how long objects live, how large they are, where the dead ones lie. Two of our first ideas (lines of 128 bytes as in Immix, a limit for the heap that is guessed in advance) were wrong for this one.
2. Draw the curve of time against memory, and choose a point on it. One default is not better than another without it.
3. Write the checks inside of the collector before the clever parts, and plant errors to see that they work.
4. Give every run a time limit.

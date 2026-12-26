# A garbage collector for one program

ts-sharp is a TypeScript compiler written in C#. It normally runs with the garbage collector of .NET, which has to be good for every program there is: servers, games, spreadsheets. This
repository also has one of its own, made for this compiler only. It is about 3,000 lines of C++ and assembly, and takes the place of .NET's when the program is linked.

This page says what it does differently, why that is right here, and what it cannot do. The design with all measurements is in [GC.md](GC.md), the changes around the collector in
[GC-RUNTIME.md](GC-RUNTIME.md), the code in [src/TsSharp.Gc](../src/TsSharp.Gc/README.md).

## What it brings

@TABLE: for each project: today's ts-sharp, .NET's collector tuned for memory, ours without and with object headers, tsgo (the original compiler in Go): wall time and peak memory, paired rounds, with the spread. Machine and commit.@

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

## What it cannot do

- **It is for this program.** Another .NET program should work with it, but nobody has tried one besides the stress tests, and it might be slower or need more memory: one whose objects mostly die later than "at once" or whose heap stays the same size for hours has other needs. The language server is such a case, and is worked on separately.
- **It stops the program.** All threads wait while it marks, @N to N ms@ each time. A compiler does not mind; a program with a window would.
- **Only Linux on x64** so far. The method carries over to Windows and macOS (GC-RUNTIME.md says how), but nobody has written it. On macOS with Apple processors code cannot be changed while it runs, so large heaps would be slower there.
- **Gaps under 64 bytes are lost**, about 6 % of the living heap, and nothing can ever make them good, since nothing moves.
- **It depends on the inside of .NET 11.0.1.** The build stops for any other version, because a wrong assumption would not always show at once. A new version needs a look at the places that GC-RUNTIME.md lists, and a run of the tests.
- **Without object headers it needs a changed copy of one class of .NET's core library**, which the build makes from the installed SDK. That is allowed by its license and not supported by Microsoft. With headers, the library stays as it is, and the program needs @N %@ more memory and @N %@ more time.
- No profiler, no `dotnet-gcdump`, and `GC.TryStartNoGCRegion` always says no.

## How to build it

Linux x64, the .NET SDK 11.0.1xx, clang and lld.

```sh
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGc=true -o out                                # with object headers
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGc=true -p:TsSharpGcHeaders=false -o out     # without
```

There is nothing to set at run time. `TSGC_STATS=1` prints at the end what the collector has done, `TSGC_STATS=2` a line for each collection. All settings, for experiments, are in [src/TsSharp.Gc/README.md](../src/TsSharp.Gc/README.md).

## How we know that it is right

A mistake in a collector shows up later, somewhere else, once in a hundred runs. So the output of the compiler is not enough:

- With `TSGC_VERIFY=1` it checks the whole heap before and after each collection, and overwrites what is free.
- A stress program (`tests/TsSharp.GcStress`) does with objects what a compiler does not, with many threads and random seeds.
- We planted errors on purpose, to see that the tests find them. Some they did not find at first, and the tests got better.
- @N@ compilations with this version were compared with those of .NET's collector: output, exit code, and every file written.
- Two reviews, by reading alone, found fifteen errors and gaps that no test had seen, from a possible hang to a missing check of the .NET version.

What was wrong on the way, and how it was found, is in [GC.md](GC.md), "What tests and reviews found". That list may be the most useful part for somebody who wants to write one.

## What we would tell somebody who starts

1. Measure the program first: how long objects live, how large they are, where the dead ones lie. Two of our first ideas (lines of 128 bytes as in Immix, a limit for the heap that is guessed in advance) were wrong for this one.
2. Draw the curve of time against memory, and choose a point on it. One default is not better than another without it.
3. Write the checks inside of the collector before the clever parts, and plant errors to see that they work.
4. Give every run a time limit.

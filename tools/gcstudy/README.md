# gcstudy: what the heap of the compiler looks like

Tools behind [docs/GC-HEAP-STUDY.md](../../docs/GC-HEAP-STUDY.md). Linux x64 only.

- `recorder.cpp`: a garbage collector for NativeAOT programs that never frees memory. Every few MB it stops the program, finds out what
  is still in use, and overwrites the rest (so a mistake would be noticed). At the end it writes a log with every object.
- `analyze.cpp`: sizes, types, lifetimes, headers and handles, from a log.
- `simulate.cpp`: replays a log against different designs of a heap that does not move objects.
- `markbench.cpp`: the shape of the graph of objects, and how long it takes to mark it, from a copy of the heap.

```sh
tools/gcstudy/build.sh RUNTIME OUT      # RUNTIME: a checkout of dotnet/runtime, same version as the program. Needs clang.
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:IlcStandaloneGCSupport=true -o PROGRAM
python3 tools/gcstudy/phases.py PROGRAM/tssharp.dbg > phases.txt

DOTNET_GCPath=$PWD/OUT/gcstudy.so GCSTUDY_OUT=$PWD/run GCSTUDY_PHASES=$PWD/phases.txt PROGRAM/tssharp -p PROJECT --noEmit
OUT/analyze run.log PROGRAM/tssharp.dbg
OUT/simulate run.log
OUT/markbench run.image
```

| Variable | |
|---|---|
| `GCSTUDY_OUT` | where to write: `.log` is added, and `.image` |
| `GCSTUDY_INTERVAL_MB` | MB of allocation from one trace to the next, 8 if not given; 0: no traces |
| `GCSTUDY_IMAGE_MB` | writes a copy of the heap at the first trace after so many MB were allocated |
| `GCSTUDY_PHASES` | the file of `phases.py`; without it, all objects belong to the phase "other" |
| `GCSTUDY_SAMPLE` | keeps the objects of one in so many regions of 1 MB only: for programs that allocate tens of GB |
| `GCSTUDY_FREE` | gives pages without live objects back to the system, and overwrites nothing: also for those |
| `GCSTUDY_BARRIERS` | replaces the write barriers by some that count: offsets of `RhpAssignRef`, `RhpCheckedAssignRef` and `RhBulkMoveWithWriteBarrier` in the program, hexadecimal, with commas (`nm tssharp.dbg`) |
| `GCSTUDY_CARDS` | marks a card for each store of a reference, as a collector with generations would: to measure the cost, with an interval of 0 |
| `GCSTUDY_HUGE` | asks for pages of 2 MB: for measurements of time |
| `GCSTUDY_STICKY` | also simulates a collector that looks only at new objects, and at all of them when the heap has grown by this factor since it last did (1000: never). Needs `GCSTUDY_BARRIERS` |
| `GCSTUDY_STICKY_FROM_MB` | until so much was allocated, it looks at everything |

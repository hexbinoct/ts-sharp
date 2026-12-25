# A garbage collector for ts-sharp

It replaces .NET's own in the NativeAOT build. It is made for one program: a compiler that keeps most of what it allocates, millions of
objects of about 80 bytes, and for which memory matters as much as time. How it compares with the alternatives is in
[docs/GC.md](../../docs/GC.md); this file is about the code.

```sh
python3 scripts/build_gc.py                                                          # Linux x64, needs clang++
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:IlcStandaloneGCSupport=true -o out
DOTNET_GCPath=$PWD/artifacts/gc/libtsgc.so out/tssharp ...
```

## How it works

- **Objects never move.** Threads allocate by adding to a pointer, in blocks of 32 KB. Objects above 16 KB get pages of their own.
- **Nothing is written into objects**, so a collection does not touch more memory than it reads. One bit for every 8 bytes of heap
  says where a live object begins.
- **No table of free memory.** Marking counts the live bytes of each block. A block with enough free memory goes to a thread, which walks
  from one live object to the next: what is between them is a gap, exact to 8 bytes, and the thread fills it. This costs time where the
  thread is going to write anyway, and nothing during the collection.
- **No generations**, so the runtime's write barrier has nothing to do: it compares with an address that no object has, and returns.
- **All threads stop, and all cores mark.** Marking waits for memory most of the time, so everything is touched twice: once to ask
  for it, and some steps later to use it. Idle threads get half of the work of a busy one.
- **When to collect:** see `sweep` in collect.cpp and the settings below.

| File | |
|---|---|
| `runtime.h`, `interface/` | The contract with the runtime. `interface/` is copied from dotnet/runtime |
| `os.h` | Memory, lists, locks, settings. No C++ library |
| `heap.cpp` | Blocks, gaps, large objects, and which object an address is in |
| `mark.cpp` | Marking with several threads |
| `collect.cpp` | A collection: roots, weak references, finalizers, sweep, checks, statistics |
| `handles.cpp` | References that the runtime holds |
| `interface.cpp` | What the runtime calls |

## Which object is an address in?

The stack holds references into the middle of objects (`ref`, `Span<T>`), and some words that only look like references. `Heap::findObject`
goes back to the last bit that is set. There are two kinds of bits: objects that survived the last collection, and the first object of each
run that was given to a thread since. In a run, objects follow each other without gaps, and memory behind the last one is zero, so it can be
walked. Marks are cleared only after all roots were found.

## Settings

Environment variables, for experiments.

| | |
|---|---|
| `TSGC_GROWTH` | Collect after live bytes × this have been allocated |
| `TSGC_LIMIT_MB` | but not before the heap has this size |
| `TSGC_MIN_BUDGET_MB`, `TSGC_FIRST_BUDGET_MB` | and never before this many MB; before the first collection |
| `TSGC_MIN_GAP`, `TSGC_MIN_FREE` | Bytes: smaller gaps, and blocks with less free memory, are not used |
| `TSGC_THREADS` | That mark. All cores by default |
| `TSGC_EPSILON=1` | Never collect |
| `TSGC_VERIFY=1` | Check the whole heap before and after each collection, and overwrite free memory. Slow |
| `TSGC_STATS=1`, `2` | Totals at the end; also a line for each collection |
| `TSGC_REPEAT=n` | Mark n times more in each collection, and print the speed |

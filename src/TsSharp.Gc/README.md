# A garbage collector for ts-sharp

It replaces .NET's own in the NativeAOT build. It is made for one program: a compiler that keeps most of what it allocates, millions of
objects of about 80 bytes, and for which memory matters as much as time. How it compares with the alternatives is in
[docs/GC.md](../../docs/GC.md); this file is about the code.

```sh
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -o out                             # linked into the program, objects without headers
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGcHeaders=true -o out    # and with headers
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGc=false -o out          # .NET's collector instead
```

This is the default on Linux x64, and with headers and .NET's barriers on Apple silicon ([docs/GC-MACOS.md](../../docs/GC-MACOS.md)) (`link/`, [docs/GC-RUNTIME.md](../../docs/GC-RUNTIME.md)). For experiments it can also be a library that .NET loads, about 10 % slower, since .NET's write barriers and allocation helpers stay:

```sh
python3 scripts/build_gc.py                                                          # Linux x64, needs clang++
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:IlcStandaloneGCSupport=true -o out
DOTNET_GCPath=$PWD/artifacts/gc/libtsgc.so out/tssharp ...
```

## How it works

- **Objects never move.** Threads allocate by adding to a pointer, in blocks of 32 KB. Objects above 16 KB get pages of their own.
- **Nothing is written into objects**, so a collection does not touch more memory than it reads. One bit for every 8 bytes of heap
  says where a live object begins, and one for every 16 bytes which memory live objects take.
- **Exact gaps.** Marking also counts the live bytes of each block. A block with enough free memory goes to a thread, which fills the gaps
  between the live objects: rows of zeros in the map of used memory. The memory of a gap is cleared when the thread gets there, not during the collection.
- **Objects above 256 bytes** do not have to fit into the current gap, or small ones would be lost while a thread looks for a larger one. They get a block of
  their own kind, and what is left of that is a gap again.
- **No generations, and no write barriers**, as long as the heap is small: each collection looks at everything. (In the library, .NET's
  barrier compares with an address that no object has, and returns. Linked into the program, a store is a store.)
- **From 512 MB alive on, most collections look only at what is new.** Marks are kept ("sticky mark bits"), and nothing moves. For that, references that are stored into old
  objects have to be recorded from then on: the collector writes calls into the program's code, in place of 43,000 stores (`link/patch.cpp`). An object is new if the map of used
  memory does not have it, so a store into a new object leaves no trace. When the heap has grown to 1.5 times of what the last full collection left, the next one is full.
  This needs a collector that is linked into the program. Where the system does not allow to change code (macOS on ARM, hardened Linux), all collections stay full.
- **In the language server an object is old when it has survived two collections**, and most collections look only at the others. Each edit makes a checker, which is alive when the server collects after its answer, and
  dies with the next edit: so it is found then, in 3 ms, by looking only at what is new. The server says at its start that it is one (`GcHints.StartServer`), and chooses the moments (`HeapTrimmer`). A collection of
  everything is given up if a request arrives while it marks. Measurements: [docs/GC-LSP.md](../../docs/GC-LSP.md).
- **All threads stop, and all cores mark.** Marking waits for memory most of the time, so everything is touched twice: once to ask
  for it, and some steps later to use it. Idle threads get half of the work of a busy one.
- **When to collect:** for the first time after 288 MB have been allocated, then after 128 MB, or a quarter of what is alive if that is more; and when a project of a build has ended
  (`GcHints`). While a compilation runs, no memory goes back to the system, except that of large objects, and none is collected before it is used
  up: the most memory that a process ever had is what counts, so it is free to fill it again.
- **After idling** (language server, and `--watch` between two compilations), all empty blocks go back to the system, and the whole pages inside of gaps.
- **Finalizers:** `SuppressFinalize` puts the object into a hash table, with which the next collection goes over its list. Critical finalizers run last.

| File | |
|---|---|
| `runtime.h`, `interface/` | The contract with the runtime. `interface/` is copied from dotnet/runtime |
| `os.h`, `linux/`, `windows/` | Memory, lists, locks, settings. No C++ library. What is different on Windows is in [docs/GC-WINDOWS.md](../../docs/GC-WINDOWS.md) |
| `heap.cpp` | Blocks, gaps, large objects, and which object an address is in |
| `mark.cpp` | Marking with several threads |
| `collect.cpp` | A collection: roots, weak references, finalizers, sweep, checks, statistics |
| `handles.cpp` | References that the runtime holds |
| `locks.cpp` | Locks of objects without headers |
| `interface.cpp` | What the runtime calls |
| `link/` | What takes the place of parts of the runtime when the collector is linked into the program: the choice of the collector, allocation, write barriers, and the build steps |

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
| `TSGC_ROOT` | Instead: after this × the square root of the live MB |
| `TSGC_LIMIT_MB` | but not before the heap has this size (0) |
| `TSGC_MIN_BUDGET_MB`, `TSGC_FIRST_BUDGET_MB` | and never before this many MB; before the first collection |
| `TSGC_MEMORY_MB` | Collect more often when the heap comes close to this. Three quarters of what the machine or the container has |
| `TSGC_KEEP=0` | A compilation collects as soon as it has allocated that much, also if there is memory left. `2`: every program is a compilation |
| `TSGC_HINTS=0` | Ignore what the program says about the end of a project |
| `TSGC_TINY` | Bytes: larger objects do not go into gaps, if they do not fit into the current one |
| `TSGC_RELEASE_FROM_MB` | Memory of dead large objects is cleared for the next one below this size, and given back to the system above |
| `TSGC_MIN_GAP`, `TSGC_MIN_FREE` | Bytes: smaller gaps, and blocks with less free memory, are not used |
| `TSGC_THREADS` | That mark. All cores by default |
| `TSGC_EPSILON=1` | Never collect |
| `TSGC_VERIFY=1` | Check the whole heap before and after each collection, and overwrite free memory. Slow |
| `TSGC_CHECK_CARDS=1` | Only the part of it that finds a store without a barrier: before a partial collection, each reference from an old object to a new one must have its card |
| `TSGC_STATS=1`, `2` | Totals at the end, and whether the program gave hints; also a line for each collection |
| `TSGC_STICKY=0`, `1` | Whether most collections look only at new objects, once the heap is large. Default: if linked into the program |
| `TSGC_STICKY_FROM_MB` | How large (512) |
| `TSGC_FULL_GROWTH`, `TSGC_PARTIAL_GROWTH`, `TSGC_PARTIAL_BUDGET_MB` | A full collection when the heap has grown by this factor; others after live bytes × this, but at least so many MB |
| `TSGC_AGING=0`, `1` | Not in the language server either; in every program that is no compilation (for tests) |
| `TSGC_SPARE_MB` | Language server: empty blocks that stay with the process (40) |
| `TSGC_MOST_GAPS` | Language server: empty blocks are filled before gaps, unless the gaps are more than this share of what is alive (0.25) |
| `TSSHARP_GC_GAP_MB` | Read by the language server, not by the collector: after an answer, collect if so much was allocated (12) |
| `TSGC_REPEAT=n` | Mark n times more in each collection, and print the speed |

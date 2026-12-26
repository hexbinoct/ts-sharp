# What can be changed around the garbage collector

A collector is given the objects as .NET lays them out, and is called by code that .NET generated for its own collector. This file is
about changing that: what is possible with the .NET SDK as it is, what needs more, and what each step brings for ts-sharp. The collector
itself is in [src/TsSharp.Gc](../src/TsSharp.Gc/README.md). Everything here is for linux-x64, where it is the default for `tssharp`.

| Step | Live heap, TypeScript 6 | Time | Needs |
|---|---|---|---|
| 1. Collector inside the program | | start-up 1 ms less, otherwise nothing | the stock SDK, clang |
| 2. No write barriers | | -3 to -5 % | the stock SDK, clang |
| 3. No object headers | -26.5 MB (-11.5 %) | -2 to -3 % | the stock SDK, and a copy of its CoreLib in which one class is replaced |
| 4. 32-bit type pointers | -9 MB more (-4 %) | not measured | our own build of ILC, its JIT and CoreLib |
| 5. 32-bit references | -49 MB more (-21 %) | not measured | the same, and many more changes |

```sh
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGcHeaders=true    # steps 1 and 2
dotnet publish src/TsSharp.Cli -c Release -r linux-x64                             # and step 3
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGc=false          # .NET's collector
```

`-p:TsSharpGc=epsilon` links a collector that never collects (link/epsilon.cpp): for measuring everything but the collector.
All of it is in `src/TsSharp.Gc/link/TsSharp.Gc.targets`, which adds steps between those of the SDK. No file of the SDK changes.

## 1. One file

.NET can load a collector from a library (`IlcStandaloneGCSupport`, `DOTNET_GCPath`). It decides that in `InitializeGCSelector()`, which is in
a library of its own, `libstandalonegc-disabled.a` or `-enabled.a`. `link/select.cpp` defines the three functions of that library, so ours
can take its place in the list of what is linked. The function hands our collector the same callbacks that one from a library would
get. After that nothing refers to `GC_Initialize` of .NET, and the linker leaves out both of its collectors: no function of `WKS::` or `SVR::` is
in the program.

| | Program | `--version` | Its RSS |
|---|---:|---:|---:|
| .NET's Server GC | 23.37 MB | 7.8 ms | 18 MB |
| ours, with headers | 22.90 MB | 6.5 ms | 18 MB |
| ours, no headers | 22.89 MB | 6.5 ms | 17 MB |

(Medians of 21 runs. Most of the program is the compiler's own code.) Being linked in does not make a compilation faster by itself: see the end of section 2.

- **Windows** (not tried): the same three functions, `standalonegc-disabled.lib` in place of the `.a`, and the MSVC names and calling convention, which
  `clang-cl` or `cl` give. `link.exe` also takes object files before libraries.
- **macOS** (not tried): as on Linux.

**From one build to another.** .NET's build links again only if the object file or a library is newer than the program. A publish with .NET's collector, right after one with ours, has the same object file, and used to
leave the program with our collector in it, without a word. Now our part of the build deletes what it would compare with. To see which collector a program has: with `TSGC_STATS=1`, ours prints lines that begin with `GC:`.

## 2. Write barriers and allocation

Compiled code stores a reference into the heap with a call: `RhpAssignRef` (30,000 places in tssharp) or `RhpCheckedAssignRef` (13,000). For a collector
that looks at the whole heap each time, the store is all there is to do.

**Replacing the functions.** They are in one object file of `libRuntime.*GC.a`. An archive's file is only used if something is missing, so it is enough to
define all of its symbols first: `link/barriers.S`. The allocation helpers share their file with slow paths that we want to keep, so for them
the linker's `--wrap` option redirects the calls (`link/alloc.S`), and .NET's helper is what ours falls back to.

**Without a call.** The JIT inside ILC decides about barriers in one function (`GCInfo::gcIsWriteBarrierCandidate`) that has no switch in release builds. But the
address is always in `rdi`, the reference in `rsi`, and the call takes 5 bytes. `mov ds:[rdi+0], rsi` also takes 5 bytes. So after ILC has
written the object file, a step replaces each call to a barrier with the store itself, and its relocation with one of type "none". 43,040 calls in 0.4 s.
A store to null then faults in compiled code, as other stores do, and becomes a NullReferenceException in the same way.

**What barriers and headers cost by themselves.** With a collector that never collects (epsilon, linked in), so that nothing but these two changes. Single-threaded, median of the
runs, and in brackets the fastest:

| | TypeScript 6 `--noEmit` (12 runs) | Peak RSS | type-fest, a fifth of it (6 runs) | Peak RSS |
|---|---:|---:|---:|---:|
| .NET's Server GC | 2.244 s (2.205) | 469 MB | 7.718 s (7.117) | 2,235 MB |
| epsilon, .NET's barriers | 2.198 (2.144) | 459 | 5.732 (5.431) | 2,984 |
| epsilon, no barriers | 2.116 (2.047) | 459 | 5.828 (5.175) | 2,984 |
| epsilon, .NET's barriers, no headers | 2.131 (2.084) | 407 | 5.679 (5.356) | 2,740 |
| epsilon, neither | 2.057 (1.987) | 407 | 5.431 (5.119) | 2,738 |

So the barriers cost 3-5 %, the headers 1-3 % (3 % on TypeScript, 1-2 % on type-fest), and together 5-8 %. The machine was noisy during the type-fest runs: compare the fastest there. "A fifth": the files `test-d/a*` to
`c*`, 3.1 GB of allocations; all of type-fest allocates more than the machine has. In these runs no card is set, because epsilon says that no object is young: the barrier stores, reads two
globals, and returns.

**With cards.** A collector that collects only new objects says that every object is young, as .NET's does. Then the barrier also marks the card if it is not marked yet (`TSSHARP_CARDS=1` with
epsilon and .NET's barriers). Against the same program without cards, fastest run and median:

| | Cards | No barriers |
|---|---:|---:|
| TypeScript 6, single-threaded (14 runs) | +0.1 %, -0.6 % | -5.5 %, -1.8 % |
| TypeScript 6, parallel (14 runs) | +1.5 %, +14 % | -5.4 %, -2.8 % |
| A fifth of type-fest, single-threaded (8 runs) | -2.2 %, -6.2 % | -10 %, -15 % |

With one thread the cards cost nothing that this can show. In parallel they may cost something (median of the pairs: +4.6 %, half of them between +2 and +17 %), which the machine was too noisy to settle.
This series was noisier than the one above: there, type-fest without barriers was 5 % faster and not 10-15 %.

**From a library to linked in.** One comparison had shown 14 % less wall time on react-hook-form-tests in parallel, much more than barriers can explain. Taken apart, with one change added at a time
(tsgc, and the same program and collector sources for all):

| Median wall time against the library | `--singleThreaded`, epsilon (8 runs) | parallel, tsgc (24 runs) |
|---|---:|---:|
| the library once more (same files) | | -0.3 % |
| linked in | -0.1 % | +3.2 % |
| + our allocation helpers | -0.2 % | |
| + barriers that only store | -1.8 % | |
| + copies without cards | -0.5 % | |
| + stores without a call | -4.6 % | -3.6 % |

There is nothing else to find: linking and the allocation helpers bring nothing that can be measured, and all of the gain is the barriers, most of it the calls. The 14 % did not come back.
In parallel, half of the rounds differ by more than -9 to +1 % between two runs of the *same* files, and in a first series of 12 runs, one step in the middle was at -14 % and the last one,
which does strictly less work, at -8 %. Fewer than about 20 paired rounds cannot show 5 % there.

**Copying arrays.** `RhBulkMoveWithWriteBarrier` (1 % of type-fest, most of it the copying itself) sets cards for the whole destination, without asking what was
copied. It skips that for a destination outside of the heap's bounds, `g_lowest_address` and `g_highest_address`, which the collector announces. **An empty
range is not a way to get rid of it:** `EnumGcRefConservatively` and `EnumGcRefsInRegionConservatively` (GcEnum.cpp) ignore guesses outside of the same
bounds, when they search the parts of the stack that have no map. Objects in use would now and then be freed. `link/bulk.cpp` replaces the function instead, and the collector announces its true bounds.

**With barriers.** `-p:TsSharpGcBarriers=true` keeps all of .NET's barriers as they are, for a collector that needs the cards (one that collects only new
objects). It works with and without headers. In the other build the collector is compiled with `TSSHARP_NO_BARRIERS`, and knows that no card is set. It can turn the stores
into calls again while the program runs (`link/patch.cpp`), when the heap is large enough that looking only at new objects pays.

- **Windows**: same idea with `rcx`/`rdx` (`3E 48 89 51 00`) and COFF relocations. `link.exe` has no `--wrap`: the object file of the allocation helpers has to be
  replaced as a whole, about 100 lines of assembly more. The thread's data is addressed differently.
- **macOS and Linux on arm64**: the call is 4 bytes and so is `stlr x15, [x14]`, the instruction with which .NET's barrier begins there (it has to be `stlr`: other
  cores must not see the reference before the object's fields).

## 3. Objects without a header

Before each object are 8 bytes: 4 unused, 4 for the identity hash code, the thin lock of `Monitor`, or the index of an entry with both. That is
11 % of ts-sharp's heap, since its objects are small (about 70 bytes on average), and few of them are ever locked or asked for a hash code. Our
collector does not move objects, so the address is an identity: it can be the hash code, and the key to a table of locks.

Who uses these bytes in NativeAOT 11:

| | | Without headers |
|---|---|---|
| CoreLib | `System.Threading.ObjectHeader`: `RuntimeHelpers.GetHashCode`, `Monitor`. `SyncTable` only through it | replaced: `tools/corelib/patch/ObjectHeader.cs` |
| Runtime, C++ | `RhpGetNextFinalizableObject`: was `GC.SuppressFinalize` called? | replaced in `select.cpp` (`--wrap`); the collector takes the object off its list instead |
| Runtime, C++ | `GcAllocInternal`: passes the size with header to `IGCHeap::Alloc` | the collector subtracts 8 |
| Runtime, assembly | `RhpNewFast`, `RhpNewArrayFast`, `RhpNewPtrArrayFast`, `RhNewString` | `alloc.S` subtracts 8 |
| ILC | objects that are part of the program (string literals, ...) have a header | they keep it; nobody looks at it |
| ILC | `MethodTable.BaseSize` includes the header | stays. Fields and copies are computed as `BaseSize - 16`, which is still right |
| JIT | nothing | |
| Debugger, SOS | reads it | wrong lock owners in a debugger |

An object of `BaseSize` 32 at `p` now takes the memory from `p` to `p + 24`, and the next one can begin there. The smallest object is 16 bytes instead of 24.
Two things follow for a collector:

- A `ref` to the end of an array has the address of the next object, so it has to keep both alive (`foundRoot` in collect.cpp).
- The size in the type is not the distance to the next object (`Object::size` and `Object::space`).

**A changed CoreLib without building .NET.** ILC compiles `System.Private.CoreLib.dll` of the SDK together with the program, and gets its path on the
command line. `tools/corelib/graft` (100 lines, with Mono.Cecil) copies the methods of a small assembly, `patch`, over the methods of the same name in a copy
of that file, and the build step passes the copy to ILC. This takes 1 s, and works with whatever patch version of the SDK is installed, as long as the class has
the same nine methods: otherwise the build stops and says so. Building CoreLib from .NET's source would also work, but needs the source, its build
system and packages from another feed.

**What it brings.** All bytes of 8 per object:

| | Objects allocated | | Objects alive at the peak | |
|---|---:|---:|---:|---:|
| TypeScript 6 `--noEmit` | 7.9 M | 61 of 524 MB | 4.1 M | 31 of 296 MB |
| TypeScript 6 `-b src` | 17.8 M | 136 of 1,359 MB | 4.1 M | 31 of 308 MB |
| type-fest | 226 M | 1,720 of 18,382 MB | 57.7 M | 440 of 5,581 MB |

(Object counts from the study of the heap, 8 bytes for each.) Time: see the table in section 2. Where the memory is not reused, as with epsilon, peak RSS falls by the first number: 459 to 407 MB for
`--noEmit --singleThreaded`. With a collector it depends on when it collects: the comparison with tsgc in parallel has 41 MB less, and no difference in time. That does not contradict the
3 % here: they are from one thread on a quiet machine, and in parallel two runs of the same files already differ by more. Expect 41 MB, and at most a few percent of the time.

**Tested.** Output, exit code and every written file are the same as with .NET's collector and objects with headers: the three cases of TypeScript 6 and the two of react-hook-form-tests with all four builds, and
vscode-languageserver-node-ts7, yjs-ts7 and ky (six cases) without barriers. The stress program for collectors (118 tests), without headers and with both kinds of barriers, fails in the tests that it also fails with headers (since fixed in the collector), and in
six more: three read the header of a new object, two count allocated bytes and get 8 less for each object, and one found the process 33 MB larger after 5 million weak references, where the limit is 32.
All of this was done before the table of locks was changed. What was done with the present table is below.

### Several threads: what .NET guarantees, and whether we do

The first version had an error of this kind, which one of about 40 parallel compilations hit. So every place was gone through, in the source of v11.0.1, with the question what other threads may do meanwhile.
"Table" is the table of locks by address. The first version was in `ObjectHeader.cs`, and read without a lock, to be fast. That was wrong in two ways. The second had 64 parts, and nothing read or changed a part without
its spin lock. Now the collector has the table (`src/TsSharp.Gc/locks.cpp`), and compiled code calls it like an allocation helper: the thread cannot be stopped in there. So a collection finds the table complete and nobody
in it, takes out the entries of dead objects, and frees older tables. Between collections entries are only added, under a mutex, and a larger table is published when it is complete. That is why reading without a lock is right now: an
entry that a thread needs is in every table that it can see. (There was one mistake left, which `thread.locks-of-the-dead` found at once: a free entry that another thread fills between two looks at it.)

| Place | What .NET guarantees | Without headers |
|---|---|---|
| `Monitor.Exit`, `IsEntered` | Find the lock that this thread holds | **Was wrong.** A look into the table could miss an entry while the table grew. A miss was taken for "not locked": `Exit` threw, or the lock stayed held |
| `Monitor.Enter`, `TryEnter`, `Pulse`, `Wait`: get the lock | All threads get the same lock object for the same object | Right: `Add` looks again before it adds |
| Taking out entries of dead objects | (`DeadEntryCollector` does it) | **Was wrong.** Another thread could be at such an entry, for a new object at the same address. The handle was freed under it, and `GCHandle.Target` then throws. Now every collection does it, before the memory of the object is used again. A lock that is still held does not keep an entry: without the object nobody can release it |
| `Exit` while `Thread.Interrupt` is pending | Does not throw: `SyncTable.s_lock` waits "trivially" | **Was wrong.** The table had an ordinary `Lock`, waiting for which can be interrupted. Now it is a mutex of the system |
| `Exit` when memory is short | Needs no new object | Right |
| Lock of a dead object at a used address | Cannot happen, the lock is in the object | Right: the entry goes with the object, in the same collection. A held lock of a dead object is not seen by the next one |
| Lock on an object that its finalizer brings back | Is kept: the entry has a long weak handle, a thin lock is in the object | Right: entries are taken out after the objects that wait for finalizers were marked. But locks have to be marked before that, too: one that a thread has waited for has an event, and that has a finalizer (`thread.locks-waited-for`) |
| `Monitor.Wait` and `Pulse` | Belong to the lock object | Right: the entry, and so the lock object, stays as long as the object is alive. The queue of waiting threads hangs on the lock object |
| `RuntimeHelpers.GetHashCode`, `Object.GetHashCode`, `Delegate`, `RuntimeType` | One value for the whole life, from any thread; 0 for null only | Stable without any write. **0 was possible** for an object that begins at a multiple of 16 GB, as the first one of a block there does. Now it is not |
| `ConditionalWeakTable`: `TryGetHashCode` = 0 means "never asked, so not in any table" | Never 0 for an object in a table | With the 0 above, a key could be in the table and not be found. Right now. An entry of a dead key with the same address does not match: its handle is null |
| `GC.SuppressFinalize`, `ReRegisterForFinalize` | A bit, set and cleared atomically; `RhpGetNextFinalizableObject` reads it | Since the collector never writes into objects, it is a set of addresses under a lock, with and without headers. **Was wrong:** a collection forgot the calls for objects that are alive, so that suppress, collection, suppress, register lost the finalizer. Now it forgets dead objects only |
| `RhpGetNextFinalizableObject` | Called in cooperative mode: no collection between taking the object and returning it | Right: ours is one call of the collector in the same mode |
| A new object's header is 0 | Not locked, no hash code | Does not apply: these bytes are the end of the object before. `memory.zeroed*` of the stress program, which reads them, fails for that reason |
| `MemberwiseClone` | The copy is not locked and has its own hash code | Right: the header was never copied |
| Allocation helpers | The thread's own data; the type is written before the pointer moves | Same order. A thread inside a helper is not at a safe point, so a collection waits for it |
| Stores without a call | An atomic store of 8 bytes, x64 order, a fault at address 0-64 KB becomes a NullReferenceException | Same store. The fault is now in compiled code, where .NET handles it as for any other field |
| Objects on the stack (escape analysis) | Never locked: passing an object to `Monitor` makes it escape | Same: the JIT does not know about headers |
| Objects that are part of the program, or in the runtime's own frozen heap | Have a header, live forever | Address as identity; a weak handle to them is never cleared |
| COM, `ComWrappers`, Objective-C, Java | Through `ConditionalWeakTable` and handles; nothing reads the header | Not in the program on Linux |
| Heap events (EventPipe), debugger | Report sizes with header, and the lock owner from the header | Sizes 8 too large, lock owners wrong. Nobody writes through these |
| .NET's own `SyncTable` | | Nothing calls it any more. Its two calls into `ObjectHeader` throw |

`tools/corelib/test` checks the rows about hash codes, locks, `Wait`, `Interrupt`, weak tables, finalizers and null from six threads, with collections all the time. Six threads, nine kinds of work. With the first
version of `ObjectHeader.cs` it fails: in 3 of 5 runs of a few seconds with a `SynchronizationLockException` and a thread that waits forever, as in the compiler, and always with locks that are lost when a finalizer
brings the object back. It does not show the freed handle, the interrupted `Exit` and the hash code 0: these were found by reading. The second version passed with both kinds of barriers, and so does the program on .NET's own collector (5 of 5 runs each).
Before the test for a growing table was added, all others together did not find the main error: a test for an error between threads is worth something only after it has failed.

### Cards and objects without headers

With `TsSharpGcBarriers=true` the barrier sets the card (2 KB, `address >> 11`) and the bundle (2 MB, `>> 21`) of the *field that was written*, and copying an array
those of the destination. None of that looks at objects, so it is the same with and without headers. What the collector does with a card is
not. No collector has read cards in this build yet. What has to hold, for an object at `p` (where references point to):

1. **Fields are in `[p + 8, p + size() - 8)`** with and without headers, where `size()` is what the type says, always with 8 for a header. With headers the 8 bytes
   after that belong to the next object. Without, **the next object begins right there**: `p + space()`, and its first word is its type, not a reference.
   A loop that ends at `p + space() - 8` loses the last field, one that ends at `p + size()` reads the type of the next object as a reference.
2. **Objects under a card `[c, c + 2048)`** are those with `p < c + 2048` and `p + size() - 8 > c`. The first can begin before the card. Without headers it can also begin
   exactly at `c`, and does at the start of each block and large object; with headers `p` is never closer than 8 to those.
3. **From object to object with `space()`, never `size()`.** A step of `size()` lands inside the next object, or on its second word. Only the objects that are part of the program have headers
   in both builds, and are stepped through with `size()`.
4. **`findObject(c)` answers for an address inside an object, and is enough to find the first one.** The rule that a `ref` to the end of an array also keeps the
   object before it is for roots: it does not apply to cards. If `findObject(c)` is null (a gap), the walk begins at the next bit.
5. **Smaller objects:** the smallest is 16 bytes, so up to 128 begin in one card (85 with headers). Free gaps can be 8 bytes, which is room for a type but not for a
   length: do not read `length` there.
6. **Arrays, only the part under the card:** elements begin at `p + 16` in both builds. For arrays of structs, count the elements from there: the card can begin in the middle of one.
   A reference is never on two cards, since both are multiples of 8.
7. **Bounds:** the first object can be at the very start of the heap, so `g_lowest_address` must not be above `heap.start`. `g_ephemeral_low` = 1 is right in both.
8. **The type is written before the thread's pointer moves** (`alloc.S`, as .NET does), and the memory behind that pointer is zero. So a run can be walked up to the first word that is zero.

The check that finds a mistake in any of these: before a partial collection, go through all old objects; for each reference to a new one, the card of
the field's address must be set, and the walk over the cards must come to that field. Run it with `TSGC_VERIFY=1` in both builds.

What gets worse: `Monitor` (`lock` on an object that is not a `System.Threading.Lock`) looks into a hash table each time, instead of at the object, and each collection goes through that table.

How large the table gets, counted at every collection with a build made for that (272831c): entries at the most, and how many of them belonged to dead objects.

| | Entries | of dead objects | Objects alive then |
|---|---:|---:|---:|
| TypeScript 6 `-b src` | 6,365 | 4,329 | 1.7 million |
| TypeScript 6 `--noEmit` / emit | 498 / 645 | 89 / 135 | 2.9 / 3.2 million |
| vscode-languageserver-node `-b` | 3,223 | 1,893 | 1.8 million |
| react-hook-form with tests | 763 | 384 | 3.3 million |
| type-fest | 524 | 265 | up to 41 million |

That was with the second version of the table, where an entry, its lock and its handle took about 150 bytes, and entries of dead objects stayed until their part of the table was full. Now it is 32 to 64 bytes and the lock (40), and
they stay until the next collection. Stress tests of 272831c and of the present version, 4 threads, one run each:

| | second version | now | with headers |
|---|---:|---:|---:|
| `thread.locks-of-the-dead`: 4.8 million objects, 4,000 collections | ended after 10 s, with 408 collections | 1.3 s | 0.5 s |
| `thread.locks-need-no-memory`: 10 million objects | 9.0 s, 264 MB | 1.9 to 2.4 s, 191 MB | 0.2 s, 140 MB |
| the same as a server (`TSGC_AGING=1`) | 1,093 MB, fails | 2.8 s, 489 MB | 0.3 s, 399 MB |

So a program that locks many short-lived objects still pays for it, about 0.3 µs of CPU for each, but nothing grows any more.

## With a new .NET version

The build refuses every version of the runtime but the one that was tested. `scripts/check_gc_runtime.py` finds what a new one has changed of all that this file relies on:

```sh
python scripts/check_gc_runtime.py --version 11.0.2                        # what is different?
dotnet publish ... -p:TsSharpGc=true -p:TsSharpGcAnyRuntime=true           # then look at it, change what is needed, and run the tests of GC-TESTS.md
python scripts/check_gc_runtime.py --accept                                # with the new number in TsSharp.Gc.targets: write down the new state
```

| Part | Compares | Finds, for example |
|---|---|---|
| layouts | the debug information in .NET's libraries with that of our collector: 14 types, 113 virtual functions, 4 offsets, 12 constants | a new function in the middle of `IGCHeap`, another place for the thread's allocation pointer |
| code | the instructions of `AllocFast.S` and `WriteBarriers.S` with those that ours were written for | other registers, a new step |
| symbols | functions that `--wrap` and `select.cpp` replace | a name that is gone, for which `--wrap` would do nothing |
| corelib | the class `ObjectHeader`, and who calls it | a new user of object headers |
| sources | 24 files of dotnet/runtime at the tag of the version | everything else, such as the size that `GcAllocInternal` asks for. It says which file, and what to look at in it |

It takes 10 s. Tried with .NET 10.0.1 (23 differences) and with planted ones: two functions of the interface in another order, a new field in `gc_alloc_context`, other values for a flag, a kind of handle and an offset. All were reported.
What it cannot find: another behavior behind the same names, in a file that is not on the list.

## 4. 32-bit pointers: estimates

From the live heap of TypeScript 6 `-p src/compiler --noEmit` near its peak (3.46 million objects, 230 MB), with the fields of each type laid out
again. The same model gives today's size of every type of more than 0.3 MB but two.

| | MB | |
|---|---:|---:|
| Today | 230.3 | |
| No header (done, above) | 203.8 | -11.5 % |
| Header, 32-bit references | 190.7 | -17.2 % |
| No header, 32-bit type pointer | 194.4 | -15.6 % |
| No header, 32-bit references | 164.3 | -28.7 % |
| No header, 32-bit type pointer and references | 145.3 | -36.9 % |

**32-bit type pointer.** The types are part of the program. If that is linked at a fixed address below 4 GB (`PositionIndependentExecutable=false`), 4 bytes
are enough, and reading them is an ordinary 32-bit load. The other 4 bytes can hold a field, or the length of an array. To change: in the JIT, all reads go
through one function (`gtNewMethodTableLookup`, 14 callers), but the offsets of array and string data are constants (20 places); in ILC the field
layout and what it writes for its own objects; in CoreLib the classes that mirror this layout (`MethodTable`, `RawArrayData`, `String`) and 120 places that read
the pointer; 26 in the runtime. That means building ILC and the JIT, for each .NET version, for 4 % of the heap. **Not worth it.**

**32-bit references.** With objects at multiples of 8, 32 bits address 32 GB. The gain is large, because syntax trees and types are mostly references. The cost is
too: in the JIT a reference would have one size in registers and another in memory (about 500 mentions of `TYP_REF`, 470 of the size of a pointer), the
maps for the stack count in units of 8 bytes, a `ref object` can point to a local variable or to a field, which would now differ, and CoreLib
assumes in many places that a reference is as large as `IntPtr` (200 uses of that size). This is a project for the .NET team, not a patch.
The same memory can be had in the program itself, where a class is replaced by a struct in an array, or a reference by an index.

## What this means for a public program

Steps 1 to 3 build with the .NET SDK that anyone can install, and clang, which publishing needs anyway. The first two only use what
linkers are for. The third changes a copy of a file of the SDK during the build: that is allowed by its license, works on the installed version, but is
not something Microsoft supports, and a .NET update can break it. The tests to run after an update are the same as for any change of the
collector: the heap check (`TSGC_VERIFY=1`), and the same output as with .NET's own collector.
Steps 4 and 5 would mean "needs our own .NET".

# Tests for a garbage collector

ts-sharp is a TypeScript compiler written in C#. [src/TsSharp.Gc](../src/TsSharp.Gc/README.md) is a garbage collector made for it, which can take the place of the one in .NET.
An error in a collector shows up as a crash or a wrong answer somewhere else, much later, and not each time. So a collector is trusted only when it passes tests that are known to
fail with a broken one. There are three parts:

| | |
|---|---|
| `tests/TsSharp.GcStress` | `gcstress`: about 140 tests of everything that .NET promises about memory |
| `scripts/test_gc.py` | Runs `gcstress` and ts-sharp itself with a collector, and compares with .NET's own |
| `tests/gcfaults` | Collectors with faults that can be switched on, to prove the tests |

## How to run them

Linux on x64, the .NET SDK that `global.json` names, clang and Python 3. From the root of the repository, for the collector inside the program (docs/GC-RUNTIME.md):

```sh
o="-c Release -r linux-x64"
dotnet publish src/TsSharp.Cli        $o -p:TsSharpGc=false -o normal                                # .NET's collector, to compare with
dotnet publish src/TsSharp.Cli        $o -o inside
dotnet publish tests/TsSharp.GcStress $o -p:TsSharpGc=true -o inside                                 # here it is not the default

inside/gcstress                                                                                      # only the tests of memory
t="python scripts/test_gc.py --gcstress inside/gcstress --tssharp inside/tssharp --reference normal/tssharp"
$t --only stress,exit,limits,projects,lsp,api                                                        # what a change of the collector must pass
$t --only hunt --hunt 270 --setting sticky:TSGC_STICKY=1,TSGC_PARTIAL_BUDGET_MB=1                    # random settings; again with another --hunt-seed
```

| | Time on 4 cores |
|---|---|
| One of the three builds | 1 minute |
| `gcstress` | 40 s with .NET's collector, 1 to 4 minutes with ts-sharp's and a busy machine |
| `limits` | 10 s |
| `hunt` | as long as `--hunt` says; 150 to 375 short runs in 270 s |
| `lsp` | 4 to 5 minutes with TypeScript's own sources, less with the small project that is the default |

A trap: if only the collector changes from one build to the next, .NET may take the program that it linked before, and says nothing. That happened with a normal build after one with
`-p:TsSharpGc=true` (with headers): it still had ts-sharp's collector. Keep to the order above, or delete `artifacts/obj/<project>` in between. A program that has ts-sharp's collector
prints lines that begin with `GC:` when `TSGC_STATS=1` is set.

For a collector in a library, `--lib` takes the place of the programs, and the script publishes what it needs:

```sh
python scripts/build_gc.py --out artifacts/gc
python scripts/test_gc.py --lib artifacts/gc/libtsgc.so
```

Each line that begins with `ok` is a job that passed. At the end there are the failures, each with the command that repeats it, and the exit code is 1 if there are any.
A clean run of `test_gc.py` without `--lib` and programs tests .NET's own collector, that is, the tests.

## What they cannot find

- **Rare meetings of threads.** A run that passes says little about an error that needs two threads at the same instruction. Only many runs help, and they give a rate, not a proof:
  after 1,000 clean runs, an error that hits one run in 300 would have been seen with 96 % probability, one that hits one in 5,000 with 18 %.
- **What nobody has thought of.** The planted faults show that the tests find those faults. Two reviews of the code then found a dozen errors that all of this had
  passed ([GC-FINDINGS.md](GC-FINDINGS.md)). There are tests for most of them now; reading still finds other things than running.
- **Other systems.** All of it has run only on Linux x64. arm64 has a weaker order of memory accesses, which matters in just the places that are hard to test. Windows and macOS: not at all.
- **Long lives.** The longest process so far was a language server of three minutes. `--soak` is for hours, and has not been used for that.
- **Speed and size.** A collector can pass everything and be slow. Only growth without end is noticed (`memory.reuse-*`, `--memory`).
- **Breakpoints.** That the collector does without barriers if a debugger covers one of the stores was tried by hand, with gdb. No test repeats it.

## gcstress

`gcstress --list` prints the tests, `gcstress` runs them all (40 s with .NET's collector). A failure prints the options that repeat it: random
numbers depend only on `--seed`, but threads do not, so a failure with several threads may need a few tries (`--rounds 20`).

- `--collector 5`: another thread collects every 5 ms.
- `--mixed 60`: random tests at the same time in one process, for 60 s. `--soak 3600`: alone and mixed, with random sizes, until the first failure.
- `--region 64`: calls `TryStartNoGCRegion` first, as ts-sharp does. ts-sharp's collector takes that as "a compilation begins".
- `--memory 1500`: a process that gets larger than so many MB ends with "grows without end".
- `--exit return`, `--exit exit`: the end of the process while threads allocate and collect. Only the exit code (7) counts.

| Group | What |
|---|---|
| `graph` | Graphs with a list of their edges next to them. Every kind of pointer map. Lists and trees that overflow a mark stack. 34 ways to store a reference to a new object into an old one; objects that have just become old; neighbours |
| `memory` | New objects are zero, headers too. Sizes around every threshold. Neighbours do not overlap. Memory of dead objects is used again. Gaps of all sizes, filled again and again |
| `interior` | Refs and spans as the only reference, into elements, fields, boxes and strings, and to the *end* of an array. Refs to the stack, native memory and data of the program |
| `handle`, `weak`, `dependent` | GCHandle of all kinds, `fixed`, pinned heap, COM references. Short and long weak references. `ConditionalWeakTable` with cycles, chains in the worst order, tables in a circle, keys that come back |
| `finalizer` | Once each, not too early, with everything they refer to. Resurrection, suppression, registration, critical ones last |
| `root` | Statics, thread statics, frozen objects, types made at run time, deep recursion, registers in loops without calls, exceptions and filters that collect, native code that calls back, references that the runtime guesses |
| `thread` | `Monitor` in all its forms, on millions of objects, alive, dead and brought back. Shared graphs, atomic exchanges, lock-free stacks, threads that start and end or wait in system calls, locks and hash codes (both live in the header), tasks, child processes |
| `api` | The `GC` class: answers that make sense, and `TryStartNoGCRegion` keeps its promise if it returns true |
| `workload` | Small programs like ts-sharp: parse, print, look up, in parallel phases |

A few things that are easy to get wrong when a test is added:

- Whoever checks that an object *dies* must create it in a method that is not inlined, and must not have it in a struct on the stack: the compiler
  reports those until the method returns.
- An array that is on its way through `Unsafe` or `Span` can be kept alive by a register. A test proves nothing until it has failed with a fault.
- .NET's own collector has its bugs. `GC.WaitForFullGCApproach` with a timeout ends a NativeAOT process when any collection happens meanwhile
  (the wait has no transition frame, so the stack cannot be walked), and `TryStartNoGCRegion` within a region, or next to collections of other threads,
  confuses it. The tests stay away from both. Even so, with .NET's own collector `api.no-gc-region-exceeded` and `api.latency-modes` ended with an OutOfMemoryException in 2 of 7 full runs,
  and one shorter run aborted. The same seeds passed when repeated; the cause is not known.

### What .NET promises, as far as it was not obvious

- **Frozen objects.** ILC runs simple static constructors and writes their objects into the program. It does so only if no reference in them is
  ever assigned, by code or by reflection: it looks at the whole program, not at `readonly`. So a frozen object never starts to refer to the heap; only
  delegates have references at all, to other frozen objects. `root.frozen` prints what is frozen and assigns the rest. *Static fields* are not frozen: each class
  has an object on the pinned heap for them.
- Frozen objects always count as alive: weak references to them stay, and so does what a `ConditionalWeakTable` holds for them.
- `Type` objects are made at run time in segments that the runtime registers and lets grow (`RegisterFrozenSegment`, `UpdateFrozenSegment`).
- `GC.GetTotalMemory(true)` divides by what the collector says is in use: 0 is an exception.
- The runtime reports arguments of the first call of an interface method by guessing, and drops guesses outside of the range that the collector has announced.
- `DOTNET_gcConservative=1` guesses for whole stacks. Then a few tests that check that something *dies* fail, with every collector
  (`dependent.chain`, `finalizer.resurrection` and others).

## test_gc.py

| Part | What |
|---|---|
| `stress` | 1, 4 and 16 threads, two seeds, with and without `--collector`, and `--mixed`. After a crash, the tests behind it still run |
| `exit` | 50 processes that end while threads allocate |
| `limits` | A system that refuses something: one of the collector's threads (`tests/gcfaults/nothread.c`), or address space (`ulimit -v`, 100 to 1.5 GB) while the program makes several GB of garbage |
| `projects` | 16 projects with 60 files each from TypeScript's tests, compiled in parallel, with `--singleThreaded` and with `-b`. Output, exit code and all files must be the same as with the built-in collector. `--project DIR` adds real ones |
| `lsp` | An editor that opens 12 files, asks about 20 places in each, types, and compares all answers |
| `api` | `scripts/api_diff.py`, .NET's collector against the one under test |
| `tsc`, `baselines` | The command line tests and the compiler tests, all in one process, published with NativeAOT |
| `hunt` | Not by default: many short runs with ts-sharp's collector and its checks (`TSGC_VERIFY=1`), 3 or 4 marking threads, small budgets, two at a time, for `--hunt` seconds (270). Every new version of the collector goes through it |
| `coreclr` | `gcstress` and the command line tests with the JIT. Not by default, see below |

`--setting NAME:VAR=VALUE,...` repeats everything with environment variables for the collector. Jobs run at the same time, but use no more than `--jobs`
processors.

The language server's answers are compared without regard to the order of completions: two sessions with .NET's own collector already differ in 124 of 1,260 answers, and only in that order.

### A collector inside the program

With the collector inside the program (GC-RUNTIME.md), there is no library. `gcstress` and `tssharp` are published with the collector inside, and compared with a `tssharp` that has .NET's. Run everything a second time with `-p:TsSharpGcHeaders=true`, a second opinion on every change:

```sh
dotnet publish tests/TsSharp.GcStress -c Release -r linux-x64 -p:TsSharpGc=true -o inside
dotnet publish src/TsSharp.Cli        -c Release -r linux-x64 -o inside
python scripts/test_gc.py --gcstress inside/gcstress --tssharp inside/tssharp --reference normal/tssharp --only hunt,stress,projects,lsp,api
```

### Collections that look only at new objects

With `TSGC_STICKY=1`, from a certain size of the heap on, most collections look only at new objects, and rely on the write barrier for references from old to new
ones. A missing one shows up late or never. Three things make a clean result mean something:

- `TSGC_CHECK_CARDS=1` (also part of `TSGC_VERIFY=1`) walks over all old objects before and after marking: each reference to a new object must have a card, and must have
  been followed. So a store without a barrier is found at the next collection, whether or not the program ever uses the object. Without this check, a hunt of 86 runs did not
  notice that every 200th store in the program had no barrier.
- There must have been such collections: `TSGC_STATS=1` prints how many were partial, and how many references were checked. They happen after `TryStartNoGCRegion`
  (`--region`), and when the program calls `GC.Collect(0)` or `(1)`, as the tests do. A language server never calls it, so it never uses barriers, and a session with
  `TSGC_CHECK_CARDS=1` checks nothing; `TSGC_KEEP=2` makes every process count as a compilation.
- `tests/gcfaults/cards.py`: planted errors, below.

The check found one real error: if a program stored into the end of a large array and the beginning of the next one in memory, only the first was looked at.
`graph.large-neighbours` failed in 20 of 20 runs before the fix and in none after it.

### An error that was none

With `TSGC_VERIFY=1`, commit 9872fc2 stopped at its first collection with "reference to a dead object", in every one of 7,000 short runs and always at nearly the same place;
a later build (after 39a6be1) had no failure in 635 runs of the same hunt. So this was the check, which walked along dead objects until 7f167eb, and not the collector; that follows from the
pattern and the history, not from a look at the mark bits of that object, and says nothing about changes made since.

### The JIT and the same library

CoreCLR has the same switch, `DOTNET_GCPath`, and the same interface, and .NET ships one `libclrgc.so` for both. The method tables look the same to a collector
(flags, component size, base size, pointer map in front). A collector made for NativeAOT needs these in addition:

- **Collectible types.** If a method table has the flag `Collectible` (0x00200000), the object keeps its type alive: the collector must also mark
  what `GetLoaderAllocatorObjectForGC` returns for it. Regular expressions, for instance, make such code. `root.collectible-types` tests it.
- **Sync blocks.** The runtime keeps a table of objects with a lock and a hash code. The collector must offer it to the runtime after marking
  (`SyncBlockCacheWeakPtrScan`, with a function that clears dead entries), or entries point to dead objects.
- **More frozen segments,** also later: string literals and statics are in segments that grow, so `UpdateFrozenSegment` matters.
- **The write barrier** is code that `StompWriteBarrier` patches, not a comparison with a variable. The same values work.

The baseline runner has no need for any of this: `dotnet publish -p:PublishAot=true` works for it without a change, and `test_gc.py` does that.

## The faults

`tests/gcfaults/faults.patch` changes .NET 11.0.1's collector (MIT license, copyright .NET Foundation): the variable `GCFAULT` switches on one fault. Without it the
library passes all tests.

```sh
python tests/gcfaults/faults.py build --runtime path/to/dotnet/runtime --out out      # clone of dotnet/runtime at v11.0.1
python tests/gcfaults/faults.py run --lib out/libgcfaults.so --gcstress path/to/gcstress
```

How it ends without a check of the collector's own: a message of a test, or a crash. A fault is not tried with more tests once eight have noticed it.

All 53 faults were noticed (one run each, `--scale 1`):

| Fault | Tests that fail with a message | Tests that crash or hang |
| --- | --- | --- |
| large-not-zeroed | memory.zeroed, memory.large, memory.uninitialized, memory.strings, api.latency-modes, graph.random | memory.large-references, api.collect-modes |
| small-not-zeroed | memory.large | memory.zeroed, memory.zeroed-small, memory.large-references, api.counts, api.allocated-bytes, api.allocated-bytes-of-thread and 1 more |
| long-array-cut | graph.random, graph.old-to-new, graph.wide, memory.large-references, api.collect-modes, api.latency-modes and 1 more | graph.copy-references |
| stack-root-lost | - | interior.array-elements, interior.large-arrays, interior.fields, interior.strings, interior.end-of-small-array, interior.end-of-medium-array and 2 more |
| large-object-too-short | memory.zeroed, memory.uninitialized | memory.sizes, memory.zeroed-small, memory.gaps, memory.large, memory.large-references, memory.reuse-small and 1 more |
| small-object-too-short | - | memory.sizes, memory.zeroed, memory.zeroed-small, memory.gaps, memory.large, memory.large-references and 3 more |
| header-not-cleared | memory.zeroed, memory.zeroed-small, memory.uninitialized | - |
| suppress-ignored | finalizer.suppress, finalizer.suppress-many | - |
| strong-handle-lost | - | handle.strong, handle.pinned, handle.pinned-many, handle.fixed, handle.pinned-heap, handle.churn and 3 more |
| large-never-freed | memory.reuse-pinned | - |
| announced-range-too-small | graph.old-to-new, graph.just-old, api.collect-modes, api.latency-modes | root.guessed, graph.random, graph.handed-over, api.no-gc-region-exceeded |
| thread-static-lost | - | root.thread-statics, root.types, root.recursion, root.registers, root.exceptions, root.exception-filters and 2 more |
| area-of-ended-thread-lost | - | thread.lock-free-stack, thread.start-and-end, thread.all-collect, thread.locks, thread.abandoned-locks, thread.lock-time-limits and 3 more |
| thread-keeps-its-area | - | thread.shared-graph, thread.exchange, thread.lock-free-stack, thread.start-and-end, thread.blocked-in-native-code, thread.short-native-calls and 3 more |
| total-memory-zero | api.sizes | - |
| allocated-bytes-without-large | api.allocated-bytes | - |
| no-collection-counts | api.counts, api.no-gc-region | - |
| no-gc-region-ignored | api.no-gc-region, api.no-gc-region-errors, api.no-gc-region-callback | - |
| taken-for-marked-before | graph.old-to-new, graph.comb | graph.random, graph.just-old, graph.handed-over, graph.stores-through-null, graph.long-list, graph.deep-tree and 1 more |
| finalizer-twice | finalizer.once, finalizer.not-while-reachable, finalizer.contents, finalizer.resurrection, finalizer.suppress, finalizer.register-twice and 2 more | - |
| finalizer-while-alive | finalizer.suppress-many, finalizer.many, weak.short, weak.long, weak.generic, weak.while-collecting | finalizer.not-while-reachable, api.collect-modes |
| finalizer-lost | finalizer.once, finalizer.not-while-reachable, finalizer.contents, finalizer.resurrection, finalizer.suppress, finalizer.register-twice and 2 more | - |
| finalizable-only-itself-kept | weak.long | finalizer.not-while-reachable, finalizer.contents, finalizer.resurrection, finalizer.suppress, finalizer.large, finalizer.many and 1 more |
| finalizable-not-kept | - | finalizer.once, finalizer.not-while-reachable, finalizer.contents, finalizer.resurrection, finalizer.suppress, finalizer.suppress-many and 3 more |
| weak-handle-never-freed | weak.churn, root.thread-statics | - |
| weak-long-never-cleared | weak.short, weak.long, dependent.cycle | - |
| weak-short-cleared-late | weak.long, finalizer.order-of-weak-references, root.thread-statics | - |
| weak-short-never-cleared | weak.short, weak.long, weak.generic, weak.while-collecting, finalizer.order-of-weak-references, api.collect-modes | memory.zeroed, memory.boxes, api.generations |
| weak-long-cleared-early | weak.long, finalizer.order-of-weak-references | - |
| frozen-counts-as-dead | root.thread-statics, root.frozen-as-key, root.types | - |
| interior-root-lost | interior.array-elements, interior.large-arrays, interior.fields, interior.strings, interior.boxes, interior.end-of-small-array and 3 more | - |
| interior-root-of-large-object-lost | - | memory.zeroed, memory.uninitialized, interior.large-arrays, interior.strings, interior.end-of-large-array |
| interior-root-marks-only-the-object | interior.array-elements, interior.fields, interior.strings, interior.boxes, interior.end-of-small-array | interior.large-arrays, interior.end-of-medium-array, interior.empty-end |
| reregistration-lost | finalizer.resurrection, finalizer.suppress, finalizer.register-twice | - |
| ref-counted-always-strong | handle.ref-counted | - |
| ref-counted-lost | handle.ref-counted | - |
| weak-cleared-while-alive | weak.short, weak.long, weak.generic, finalizer.order-of-weak-references, graph.old-to-new, handle.churn and 2 more | - |
| critical-first | finalizer.critical-last | - |
| one-run-of-pointers | - | graph.random, graph.old-to-new, graph.just-old, graph.handed-over, graph.stores-through-null, graph.long-list and 3 more |
| one-run-of-pointers-in-struct-arrays | graph.random, graph.shapes, api.collect-modes, api.no-gc-region-exceeded, api.latency-modes, thread.all-collect | thread.more-than-processors |
| pinned-local-moves | handle.fixed, thread.blocked-in-native-code, thread.many-locks, thread.locks-need-no-memory, thread.child-processes | root.callbacks, root.guessed, thread.locks-of-the-dead |
| collect-does-nothing | api.counts, api.sizes, api.memory-info, api.no-gc-region, api.no-gc-region-errors, api.no-gc-region-exceeded and 3 more | - |
| mark-overflow-ignored | - | graph.comb |
| dependent-not-after-finalization | dependent.resurrected-key | - |
| old-to-new-lost | api.no-gc-region-exceeded, api.latency-modes, graph.just-old | graph.old-to-new, api.collect-modes, graph.random, graph.handed-over, graph.copy-references, memory.zeroed and 1 more |
| card-cleared-too-early | graph.old-to-new, api.no-gc-region-exceeded, graph.random | api.collect-modes, api.latency-modes, graph.just-old, graph.handed-over, memory.zeroed, memory.zeroed-small |
| card-skipped | graph.old-to-new, api.collect-modes, api.no-gc-region-exceeded, api.latency-modes, graph.just-old, memory.zeroed | graph.random, graph.handed-over, graph.copy-references, memory.zeroed-small |
| dependent-value-lost | dependent.table, dependent.cycle, dependent.chain, dependent.tables-in-circle, dependent.handle, dependent.resurrected-key and 2 more | - |
| dependent-value-always-strong | dependent.cycle, dependent.chain, dependent.tables-in-circle, handle.ref-counted | - |
| dependent-never-cleared | - | dependent.table, dependent.cycle, dependent.chain, dependent.tables-in-circle, dependent.handle, dependent.while-collecting and 2 more |
| pinned-handle-lost | handle.pinned, handle.pinned-many, handle.churn | - |
| pinned-handle-moves | handle.pinned, handle.pinned-many | - |
| dependent-scanned-once | dependent.chain, dependent.tables-in-circle | - |

## Faults of ts-sharp's own collector

`tests/gcfaults/cards.py` does the same for partial collections: one fault for each path on which a reference gets into an old object, and for each edge where the search for it
could go wrong.

All 33 are found, by the test that is meant for each (1 to 26 with commits 272831c and c6a9db2, 27 to 31, which need a build without object headers, with c6a9db2, 32 with 8e791f0, 33 and 34 with 266ad20):

| Fault | Test | Runs that fail |
| --- | --- | ---: |
| none | all of these | 0 of 6 |
| 1. plain stores | graph.old-to-new | 6 of 6 |
| 3. compare-exchange | graph.old-to-new | 6 of 6 |
| 4. exchange | graph.old-to-new | 6 of 6 |
| 5. stores into large objects | graph.just-old | 6 of 6 |
| 6. bulk copies | graph.just-old | 6 of 6 |
| 7. the first card of a bulk copy | graph.just-old | 6 of 6 |
| 8. the last card of a bulk copy | graph.just-old | 6 of 6 |
| 9. the whole block of the current run counts as new | graph.just-old | 6 of 6 |
| 10. the map of used memory is read one place too far | graph.just-old | 6 of 6 |
| 11. bundles | graph.just-old | 6 of 6 |
| 12. an object that begins before the first card of a stretch | graph.just-old | 6 of 6 |
| 13. objects that begin in the last card of a stretch | graph.just-old | 6 of 6 |
| 14. the next large object in a stretch | graph.large-neighbours | 6 of 6 |
| 15. large arrays of structs | graph.just-old | 6 of 6 |
| 16. a new large object in an old place counts as old | graph.large-neighbours | 6 of 6 |
| 17. the first object of each run counts as old | graph.just-old | 6 of 6 |
| 18. some cards are cleared without a look | graph.just-old | 6 of 6 |
| 19. stores are patched three collections too late | graph.just-old | 6 of 6 |
| 20. dependent handles in partial collections | graph.old-to-new | 6 of 6 |
| 21. strong handles in partial collections | graph.old-to-new | 6 of 6 |
| 22. cards at the beginning of a block | graph.just-old | 6 of 6 |
| 23. stores to the second half of a page of a large object | graph.just-old | 6 of 6 |
| 24. bulk copies into large objects | graph.just-old | 6 of 6 |
| 25. the first object of each run of a thread that has ended counts as old | thread.objects-of-the-ended | 6 of 6 |
| 26. medium objects that died in a gap keep it | memory.reuse-medium-gaps | 6 of 6 |
| 27. the lock of a living object is forgotten | thread.many-locks | 6 of 6 |
| 28. locks of dead objects stay | thread.abandoned-locks | 6 of 6 |
| 29. locks are marked only after dead objects with finalizers were looked for | thread.locks-waited-for | 6 of 6 |
| 30. handles are given back although one of them is in use | handle.few-of-many | 6 of 6 |
| 31. some places in the table of handles are given twice | handle.few-of-many | 6 of 6 |
| 32. the end of a project does not count right after a collection | memory.end-of-project | 6 of 6 |
| 33. the first collection of a server counts as one on which a partial one can build | graph.random | 6 of 6 |
| 34. the last object of a block ends where the next one begins | interior.beginning | 6 of 6 |

```sh
git worktree add ../faulty && python tests/gcfaults/cards.py plant ../faulty       # changes the collector there
cd ../faulty && dotnet publish tests/TsSharp.GcStress -c Release -r linux-x64 -p:TsSharpGc=true -p:TsSharpGcHeaders=false -o faulty
python tests/gcfaults/cards.py run faulty/gcstress                                 # 5 minutes at most
```

A test for a fault can be too weak: the first version of `memory.reuse-medium-gaps` passed 6 of 6 times with fault 26. So a new test is not done before its fault is there.

Not there: the checked store and the store through a `ref` (the build makes them the same instruction as the plain store), and a thread that stands right before a store when the
barriers are switched on. For that there is `graph.stores-in-loops-without-calls`: run alone, the first collections of the process find all threads in such loops. The build with object
headers uses .NET's barrier; it has no such list.

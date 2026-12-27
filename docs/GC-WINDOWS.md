# Our garbage collector on Windows

ts-sharp has a garbage collector of its own ([GC-SHOWCASE.md](GC-SHOWCASE.md)). It was written for Linux x64. This is its port to Windows x64: branch `wip/gc-windows`.
**It has never run on Windows.** It was written on a Linux machine, where the programs of all four steps below can be linked and pass the stress tests under Wine
(section 3). What a Windows machine has to do is build it with Microsoft's tools, test it, and measure.

## 1. Guide for the session on Windows

Needed: what [WINDOWS.md](WINDOWS.md), "Set up", lists. "Desktop development with C++" has all: `cl.exe`, `ml64.exe`, `link.exe` and the Windows SDK. clang is not needed. PowerShell, from the root of the
repository. Close what else uses much memory (Docker, WSL) before tests, and everything else before measurements. Work on `wip/gc-windows`, in small commits; merge `origin/main` first.

### Step 0: by themselves

```powershell
python tests\gcnative\run.py          # what the collector wants from Windows and from cl.exe. Must print "ok"
```

If this does not compile, start with `src\TsSharp.Gc\windows\msvc.h`: cl.exe has never seen any of this code. If a check fails, it prints the line of `tests\gcnative\os.cpp`.

### Step 1: C++ only

.NET's write barriers, allocation and object headers stay. Nothing is patched, and ILC's object file only gets a new name. All collections look at the whole heap.

```powershell
$o = "-c", "Release", "-r", "win-x64", "-m:4", "-nologo"
dotnet publish src\TsSharp.Cli        @o -p:TsSharpGc=false -o out\normal                                         # .NET's collector, to compare with. First: see "traps"
dotnet publish tests\TsSharp.GcStress @o -p:TsSharpGc=true -p:TsSharpGcBarriers=true -p:TsSharpGcHeaders=true -o out\s1
dotnet publish src\TsSharp.Cli        @o -p:TsSharpGc=true -p:TsSharpGcBarriers=true -p:TsSharpGcHeaders=true -o out\s1

$env:TSGC_STATS = 1; .\out\s1\tssharp.exe --version; Remove-Item Env:TSGC_STATS                                    # must print lines that begin with "GC:"
.\out\s1\gcstress.exe                                                                                              # a few minutes; "0 failed" at the end
```

Then what every step has to pass, here for `s1`:

```powershell
function check($s, $extra = @()) {
  python scripts\test_gc.py --gcstress out\$s\gcstress --tssharp out\$s\tssharp --reference out\normal\tssharp --out artifacts\gc-$s `
    --only stress,exit,limits,projects,lsp,api
  python scripts\test_gc.py --gcstress out\$s\gcstress --tssharp out\$s\tssharp --reference out\normal\tssharp --out artifacts\gc-$s --only hunt --hunt 270 @extra
}
check s1
python scripts\compare_builds.py --projects C:\src\work\src out\normal\tssharp.exe out\s1\tssharp.exe               # see its docstring; the projects are those of the differential test
```

This step is already useful: it should show most of the gain in memory. Measure it (below) and push the results before going on.

### Step 2: stores without a call, our own allocation

```powershell
dotnet publish tests\TsSharp.GcStress @o -p:TsSharpGc=true -p:TsSharpGcHeaders=true -o out\s2
dotnet publish src\TsSharp.Cli        @o -p:TsSharpGc=true -p:TsSharpGcHeaders=true -o out\s2          # prints "Write barriers: N inlined, 0 left as calls"; N was 42,411 with this commit
$env:TSGC_STICKY = 0                                                         # the program does not change its own code yet
check s2
Remove-Item Env:TSGC_STICKY
```

### Step 3: collections that look only at new objects

The same programs, without `TSGC_STICKY=0`. Above 512 MB the collector now writes calls into the program's code. With small heaps that never happens, so the tests say from which size on:

```powershell
$sticky = "--setting", "sticky:TSGC_STICKY=1,TSGC_STICKY_FROM_MB=1,TSGC_PARTIAL_BUDGET_MB=1"
check s2 $sticky                                                             # of "check", only the hunt uses $sticky; so also:
python scripts\test_gc.py --gcstress out\s2\gcstress --tssharp out\s2\tssharp --reference out\normal\tssharp --out artifacts\gc-s2 --only stress,projects,lsp @sticky
```

With `TSGC_STATS=1` there must be a line "write barriers were switched on by collection ...", and "N of them partial" with N > 0. If they are never switched on, `switchBarriersOn` in `windows\patch.cpp` returned
false: either it found another number of stores than the build counted, or `VirtualProtect` failed.

### Step 4: objects without headers

This is what `TsSharpGc=true` means without other options, and what Linux has by default.

```powershell
dotnet publish tests\TsSharp.GcStress @o -p:TsSharpGc=true -o out\s4
dotnet publish src\TsSharp.Cli        @o -p:TsSharpGc=true -o out\s4
check s4
check s4 $sticky
```

### Then

1. The other checks of [CONTRIBUTING.md](../CONTRIBUTING.md) with `s4`: the differential test against tsgo with type-fest (its heap is the only one that reaches step 3 by itself), the command line tests, the language server in VS Code for an hour.
2. Make it the default: `src/TsSharp.Cli/TsSharp.Cli.csproj` has the condition for Linux; add `win-x64`. Not before the owner has seen the numbers.
3. Write into this file, section 3, what ran, and into [WINDOWS.md](WINDOWS.md) and [STATUS.md](STATUS.md) how it stands.

### What to measure, and against what

`scripts\bench_abba.py` works on Windows (wall time, CPU time, peak working set; its docstring has the form). In one series, with the base twice as it does by itself:

- `out\normal` (today), `out\s1`, `out\s2`, `out\s4`, and tsgo.
- Projects: TypeScript 6 `-b src` (peak memory is the reason for all of this), `--noEmit`, react-hook-form with tests, vscode-languageserver-node `-b`, ky (start-up), type-fest (few rounds). In parallel mode and with `--singleThreaded`.
- The language server: `scripts\bench_lsp.py`; idle memory after a minute.
- What each step should bring, from Linux with 4 cores: step 1 a third to a half of today's peak memory, at up to 10 % more time; step 2 takes 3 to 5 % of the time away; step 3 matters for type-fest only (without it, collections there take
  many seconds); step 4 takes another 5 to 10 % off the memory and 1 to 8 % off the time. This machine has 16 threads: today's program takes more memory there, and so may gain more.

Where Windows could be worse than Linux, and what to look at first if the time is not good:

- **Page faults.** On Linux, the heap has pages of 2 MB. Windows gives them only to programs with a special right, so 400 MB of heap are 100,000 faults (`TSGC_STATS=1` prints the number). The remedy is to use memory again
  sooner: a smaller `TSGC_FIRST_BUDGET_MB` (288) and `TSGC_MIN_BUDGET_MB` (128). Try 64 and 128 for both.
- **Commit calls.** One for each 8 MB of new heap, one for each block that comes back after it was given away, one for each object above 16 KB that takes the place of a dead one. All are in `windows/memory.cpp`, but for `Heap::commitBlock`.
- **Waking the marking threads.** `TSGC_THREADS` limits them. 16 is too many for small heaps, perhaps. With `TSGC_STATS=2`, "mark" is the time to look at.
- **cl.exe** may make slower code than clang: it does not see that `Marker::visit` should be in the loop. `-p:TsSharpGcCl=clang-cl.exe` takes clang if it is installed. `TSGC_REPEAT=20 TSGC_STATS=1` measures nothing but the marking.

### When something fails

| What | Where to look |
|---|---|
| cl.exe does not compile | `windows/msvc.h`; clang extensions that are new since `tests/gcwindows/wine.py sources` was last run |
| ml64.exe does not assemble | `windows/*.asm`. Only `llvm-ml` has read them so far. The forms are those of .NET's own `.asm` files |
| "The names are not at the end", "The program calls X, which ..." | `windows/EditObject.cs`: ILC's object file is not as expected |
| Link: X already defined | An object file of .NET's library was taken although ours has the same function: something wants another symbol from that file. `link /VERBOSE:LIB` says which |
| Link: unresolved `tls_CurrentThread`, `__managedcode_a`, `g_pGCHeap` | The runtime is another version. `scripts/check_gc_runtime.py`, [GC-RUNTIME.md](GC-RUNTIME.md) |
| Crash at once | `TSGC_THREADS=1`; then `cdb -g -G program.exe`. "the runtime keeps its data in another place" is a check of ours |
| Access violation in our code, on an address of the heap or its tables | Memory that was not committed: `windows/memory.cpp`. The address minus `heap.start`, or minus the start of the table, says which block |
| Access violation in the compiler, or a wrong answer | `TSGC_VERIFY=1` finds it earlier. `TSGC_STICKY=0`: is it step 3? Program `s1`: is it step 2? |
| Hangs | The runtime could not stop a thread. `cdb -p PID`, `~*k`: a thread in our assembler code that is not in a leaf function needs right unwind data |
| Stack overflow only with this collector | Marking does not recurse. Look for a thread of ours: they have 256 KB |
| Only with a debugger attached: large heaps are slow | As on Linux: a breakpoint over a store keeps the barriers off |

**Traps.** .NET's build links again only if something is newer. To be sure which collector is inside, look for the `GC:` lines with `TSGC_STATS=1`. If in doubt delete `artifacts\obj\TsSharp.Cli`.
The virus scanner looks at each new program for some seconds: run it once before a measurement.

## 2. How it works

### Files

| | |
|---|---|
| `src/TsSharp.Gc/os.h` | The list of what the collector wants from the system. `linux/os.h` and `windows/os.h` have it |
| `windows/os.cpp` | Memory, threads, clocks. The only file that sees `windows.h`, besides `patch.cpp` |
| `windows/memory.cpp` | Which part of the heap and its tables is committed |
| `windows/msvc.h` | clang's built-in functions, for cl.exe |
| `windows/alloc.asm`, `barriers.asm`, `runtime.inc` | As `link/alloc.S` and `barriers.S` |
| `windows/patch.cpp`, `link.cpp` | As `link/patch.cpp`; where the runtime has a thread's data |
| `windows/EditObject.cs`, `TsSharp.Gc.Windows.targets` | The steps of the build |
| `link/select.cpp`, `link/bulk.cpp` and all else | The same for both systems |

### Which compiler

NativeAOT asks for Microsoft's C++ tools and nothing else, and so does this. The collector uses a dozen of clang's built-in functions and two attributes. `msvc.h` defines them under the same names for cl.exe, so the rest of the source stays as it
is, and code that is new on Linux will mostly work by itself. Two places were changed for it: one lambda that has to be inlined is a struct now, and one line of assembler is a function of `linux/os.h`.
The assembler files are for `ml64.exe`, which is in the same folder as `link.exe`.

### Memory

Linux gives out address space, and memory when it is touched. Windows has a step in between: memory has to be *committed*, which is a promise of the system, and the sum of all promises is limited (memory plus page file).

- The heap reserves 512 GB as on Linux, and its tables. Of the heap and of each table, a row of bytes from the start is committed, for 256 blocks (8 MB) at a time. A thread that takes a new block compares its number with `committedBlocks`, and calls the system
  once for these 8 MB. Nothing is asked for on the way of `new`.
- What a collection gives back is decommitted, so that both numbers in the task manager fall. The block is remembered as such (`clean` = 2), and committed again when a thread takes it. Compilations hardly do that: they keep memory until they end.
- Pages in the middle of a block, and large arrays that are cleared by giving them back, are decommitted and committed again at once, because nobody remembers them.
- If the system refuses memory, the heap does what it does at the end of the address space: a full collection, another try, then an `OutOfMemoryException`. `TsSharpGcMoreFlags=/DTSGC_FAULT_COMMIT_EVERY=50` makes a collector to which every 50th request is refused.
- What the process may use is the memory of the machine, or the limit of its job object (containers have one).

### Marking threads

On Linux, they are made in the first collection, while all other threads stand still. That is not safe on Windows: a new thread needs the lock of the system's loader before it gets to our function, and a thread that a collection has stopped, or that begins one, may hold that lock.
Under Wine each thread that ends does, and 2 of 86 runs of the stress program hung. (Windows itself lets .NET's code for the end of a thread run without the lock. But a DLL that calls compiled code from its `DllMain` would do.) So here they are made when the heap reaches 32 MB, by a
thread that does nothing else, and a collection takes those that are ready. It never waits for one. A program with a smaller heap has none, and the thread that collects marks alone. `TSGC_THREADS=n` makes them at the start, for tests.

### Without `--wrap`

On Linux, the linker redirects calls of `RhpNewFast` to ours, and ours can go on to .NET's under the name `__real_RhpNewFast`. Microsoft's linker has no such option. But all of these calls are in one object file, the one that ILC writes, and we have a step that edits it anyway.
So that step gives the name another text there: the program calls `__wrap_RhpNewFast`, and `RhpNewFast` stays .NET's own. The same for `RhNewString`, `RhpNewArrayFast`, `RhpNewPtrArrayFast`, `RhBulkMoveWithWriteBarrier` and `RhpGetNextFinalizableObject`. None of .NET's slow paths had to be copied.
What we replace as a whole (the choice of the collector, the write barriers) works as on Linux: the linker takes our object files first, and does not look into .NET's libraries for what they have.

### Stores without a call

As on Linux, with other registers: `call RhpAssignRef` becomes `mov ds:[rcx+0], rdx` (`3E 48 89 51 00`), also 5 bytes. The relocation is taken out of the list. The object file can have more than 65,535 relocations or sections, which COFF writes in another way; both are handled.
ILC puts all compiled code into one section, not in one for each function, so the linker neither drops nor merges functions, and the number of stores in the program is the number that the build counted.
Our barriers change `rcx`, `r10` and `r11`; the JIT expects all registers that a call may change to be lost, but for the floating point ones (`RBM_CALLEE_TRASH_WRITEBARRIER` in `targetamd64.h`).

`patch.cpp` changes the stores back into calls, with `VirtualProtect`, `FlushInstructionCache` and `FlushProcessWriteBuffers` (every processor that runs one of our threads is interrupted, and so forgets what it has read ahead).
Threads that wait for a lock or a file are not stopped during a collection. They can run code of the runtime on the same pages, so these stay executable while they are written to.
Shadow stacks (CET) do not mind: the new instructions are ordinary calls, and return where they came from. Control Flow Guard checks calls through pointers only. A process with an "arbitrary code guard" cannot change its code: then all collections look at everything.

### Assembler and the stack

- .NET's allocation helper builds a frame from the registers and the return address that it finds. So ours has to *jump* there, with the stack as it was. That cannot be promised in C++, therefore assembler.
- Each function that moves the stack pointer has unwind data (`proc frame`), and ends in a form that Windows knows (`add rsp` and then `ret` or `jmp`). The barriers move nothing, and need none.
- A store to null faults in the first instruction of the barrier, or in compiled code if there is no call. .NET's handler finds both.
- The thread's data is found through `_tls_index` and `gs:[58h]`, in four instructions where Linux has one operand. .NET does it in the same way.

### What is off

- With .NET's barriers (step 1) collections always look at everything: on Windows these barriers do not say which parts of the table of cards have changed (`HasBundles`).
- `TsSharpGc=epsilon` and the collector as a library (`scripts/build_gc.py`) are for Linux only.
- Pages of 2 MB.
- `TSGC_STATS` prints its totals when the program returns from `Main`, not after `Environment.Exit`, which on Windows ends the process without the functions that C programs run at their end.

In C#, nothing had to change: `GcHints`, `HeapTrimmer`, `BatchHeap` (its huge pages are for Linux and say so) and `ObjectHeader.cs` make no use of the system.

## 3. What was checked, and how

Here, on Linux: the machine code of the collector is the same as that of `wip/gc-next` at 1143227, compared function by function in all four variants (with and without headers and barriers), except for
functions that run once in the program or in a collection (start, threads, statistics, size of the memory), and two in which only registers and places on the stack changed. `scripts/test_gc.py` with the collector inside, no headers: `stress` with 4 threads (140 tests), `limits`, `exit`, and `hunt` with partial
collections (262 runs, 71,842 collections, 24,970 of them partial): no failure.

**The Windows programs were made with a stand-in for each of Microsoft's tools** (`tests/gcwindows/wine.py`), because their libraries need a license that only a person can accept:

| On Windows | Here |
|---|---|
| ILC for win-x64, .NET's runtime libraries for win-x64 (both from NuGet) | the same: so the object file, its relocations, and everything that the collector talks to are the real ones |
| `cl.exe` | clang in its MSVC mode, with Microsoft's own `<atomic>` (open source) and MinGW's headers for C and Windows. It uses the same names of functions and the same layout of classes. A search in the preprocessed text finds clang's extensions |
| `ml64.exe` | `llvm-ml`, which does not know two things that we use, `SECTIONREL` and `label proc`. A script replaces them |
| `link.exe` | `lld-link` |
| The static C runtime | 120 lines of our own, `tests/gcwindows/crt.cpp` |
| Windows | Wine 9.0 |

Results, all with Wine on 4 busy cores. "Steps" are those of section 1.

| | |
|---|---|
| `tests/gcnative` | passes, on Linux too |
| All tests of `gcstress`, 140, once each | step 1, step 2, step 4: all pass. Step 4 with every 50th request for memory refused: all pass |
| Short runs with random settings, all checks of the heap, and a thread that collects every 2 ms | step 1: 79 runs; step 3: 94; step 4: 117; step 4 with refused memory: 80. No failure. 95,964 collections, 25,400 of them partial, with barriers that were switched on in 192 runs |
| The same with a planted error: every 40th store stays a store | found: "no card for the reference of an old object to a new one" |
| `tssharp.exe`, step 4 (42,411 stores replaced) | ky, yjs, react-hook-form with and without tests (some with a build from an hour before the last), vscode-languageserver-protocol, TypeScript 6 `--noEmit` and `-b src`: the output of the Linux program. For `-b src` also all files that it writes, but for `.tsbuildinfo`: there, the names of some files are in small letters, since the disk does not tell the cases apart |
| The same for react-hook-form with tests, with a small budget: 25 collections, 20 of them partial | right in 6 of 6 runs, 4 of them with `TSGC_VERIFY=1` |

Failures on the way that were not ours, so that nobody looks for them again:

- One of 16 runs crashed in compiled code, with .NET's collector as well as with ours. The runtime had stopped a thread that Wine was just giving its registers back. `crt.cpp` prevents it now: none of 81 runs with .NET's collector.
- About 1 of 80 runs with .NET's collector hangs: the runtime stops a thread for the first time, asks Windows for the address of a function, and needs the loader's lock for that.
- After `Environment.Exit` with busy threads, 1 to 4 of 100 processes die with a signal. A core dump shows Wine's own end of the process: one thread runs glibc's exit handlers while others are still ending. The exit code was right until then.

### What Wine cannot show

- **How Windows stops threads.** From version 10 on, .NET uses a special kind of APC, and on processors with shadow stacks another way to catch returns. Wine has neither, so the runtime takes its older way, `SuspendThread`. For that, `crt.cpp` has to add a flag that Wine forgets
  (`CONTEXT_EXCEPTION_REPORTING`); without it no thread can be stopped in a loop, with .NET's collector as well as with ours.
- **How memory behaves**: what a commit costs, when memory really falls, what happens at the limit of the page file or of a job, faults from 16 threads at a time.
- **Other processors forgetting old code** after `patch.cpp`: here it is Linux's work.
- **Any speed.**

### Never run at all

- Anything on Windows. `cl.exe`, `ml64.exe` and `link.exe` have never seen this.
- `scripts/test_gc.py` and `tests/gcnative/run.py` on Windows, and `tests/gcfaults/job.py`.
- The language server and `--watch` with this collector on Windows, a debugger, a job object, more than 4 processors.
- `clang-cl` in place of `cl.exe`: the sources have only been compiled as for `cl.exe`.

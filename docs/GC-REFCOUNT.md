# Could objects be freed as soon as nobody refers to them?

The question: *"Can deterministic destruction of an object be tried? As soon as the reference count goes to 0, memory is freed, and there is no GC thread that walks around to see what has
0 references?"* Swift, Python and C++ with `shared_ptr` work this way. This file answers it for ts-sharp with measurements. It is about our own collector
([src/TsSharp.Gc](../src/TsSharp.Gc/README.md)); nothing here is in a normal build. NativeAOT, Linux x64, 4 cores, December 2026.

@SHORT@

## 1. How much could counting free?

A count never gets to 0 for objects that refer to each other in a circle. A syntax tree is one big circle: each node knows its children, and each child its `Parent`. So the first question is how much of the garbage is free of such circles.

**Method.** A build of the collector that never frees (`scripts/build_gc.py --census`) stops the program every 16 to 32 MB, marks what is alive, and notes for each other object when it was first found dead. A dead object cannot be written
to any more, so its fields stay as they were. At the end all objects and references go to a file. `tools/gcrefcount/analyze.cpp` then does what counting would have done: for each dead object, count the references from other dead ones; free those with 0, which lowers the counts of others, and so on. What is left is held by circles.

**Checks.** A small program makes 144,000 dead objects in ten known shapes (lists, pairs, trees with parents, a circle that holds a list, a list that ends in a circle, structs in arrays): all numbers are as expected (`tools/gcrefcount/sample`). The number of objects
and the share that dies early agree with the heap study, which used another recorder: 7.94 and 7.9 M objects for TypeScript 6 `--noEmit`, 12.95 and 13.0 M for react-hook-form-tests, 38 % of the bytes dead at the first look in both.

| | allocated | garbage while it runs | **freed by counting** | alive before the end | **freed by counting of that** |
|---|---:|---:|---:|---:|---:|
| TypeScript 6 `--noEmit` | 527 MB | 223 MB | **92 %** (206 MB) | 297 MB | **1.6 %** (4 of 283 MB) |
| react-hook-form-tests | 742 MB | 395 MB | **91 %** (360 MB) | 341 MB | **2.6 %** (9 of 349 MB) |
| TypeScript 6 `-b src` | 1,333 MB | 1,093 MB | **53 %** (580 MB) | 226 MB | 8 % (15 of 190 MB) |
| Language server, 40 edits | 1,006 MB | 685 MB | **52 %** (354 MB) | 307 MB | 3 % (4 of 149 MB) |

(The last column: what is garbage only once the process ends. 20-160 MB are still held at that moment by `Main` or static fields.)

So there are two kinds of garbage, and counting is good at one of them:

| Dead at which look after its allocation | `--noEmit` | rhf-tests | `-b src` | server |
|---|---:|---:|---:|---:|
| the first (within 16, 24, 32, 16 MB): garbage | 203 MB | 359 MB | 595 MB | 434 MB |
| - freed by counting | 92 % | 90 % | 91 % | 78 % |
| later: garbage | 21 MB | 36 MB | 498 MB | 250 MB |
| - freed by counting | 99 % | 98 % | **7 %** | **7 %** |

- **What dies young is hardly ever in a circle**: arrays of types, strings, lists, scopes, closures.
- **What dies in one stroke is always in one**: the syntax trees, symbols and types of a project that has ended, or of the text before the last edit. (Within one project little dies late, mostly large arrays that were replaced by larger ones.) This is the memory that matters most: it is why a build of several projects or a server grows.

| By the part that allocated it, `--noEmit` | garbage | freed by counting |
|---|---:|---:|
| parse | 9.5 MB | 87 % |
| bind | 11.7 MB | 99 % |
| check | 182.8 MB | 92 % |
| emit (type names for declarations and messages) | 12.4 MB | 83 % |
| other (reading files) | 6.9 MB | 98 % |

### Which circles

**While checking**: 43,000 small ones, 8.6 MB, and 8.7 MB that hang on them. Nearly half are one shape: an `InferenceContext` holds its three `InferenceTypeMapper`s, and each refers back to the context (`n`). With that one field not counted, counting frees 96 % instead of 92 % (react-hook-form-tests 98 instead of 91 %); with the target of closures (`Delegate._target`) as well, 98 and 99 %.

**At the end of a project**: 198 MB in circles, 98 MB held by them. One circle has 1.1 million objects (78 MB: types, signatures, and what is known about each symbol), one has 515,000 (29 MB), then one for each larger source file: 39 with 10,000 to 100,000 objects.

**In the server**: after each edit one circle of 69,000 objects, 5.1 MB: the checker of the text before.

### Would a weak `Parent` open them?

Hardly. "Weak" means here: the reference is there, but is not counted, as `unowned` in Swift.

| `--noEmit`, everything when the process ends (506 MB) | freed by counting |
|---|---:|
| all references are counted | 41.5 % |
| `Node.Parent` is weak | 41.7 % |
| and `FlowNode.Node`, `Symbol` to its declarations | 42.6 % |
| and `Type.checker`, `Type.symbol`, `Signature.declaration` | 42.6 % |
| 48 kinds of fields, found by trying | 100 % |

Taking away `Parent` opens the trees, but their nodes still refer to flow nodes and symbols, which refer back; types refer to types in every direction. 1,042 kinds of fields are part of circles. The smallest list we found has 48, and in it are the arrays of
types and signatures (`Type[]`, `Signature[]`): the main way in which a type is held at all. **Objects would then be freed while they are in use**: after 480 MB, 110 MB in 1.7 million objects are reachable only through those fields. Even the eight "natural" ones would free 4 MB in 130,000 objects that somebody still needs: a node whose tree nobody holds, but whose
parent is asked for. In Swift, such a program would crash there; Go's compiler and ours rely on the collector.

## 2. What would it cost?

### How many stores

Counted by our own barrier (`-p:TsSharpGc=refcount -p:TsSharpRefCount=6`), in millions. The numbers agree with those of the heap study.

| | TypeScript 6 `--noEmit` | `--singleThreaded` | `-b src` | react-hook-form-tests |
|---|---:|---:|---:|---:|
| Objects allocated | 7.9 | 7.0 | 17.8 | 12.9 |
| Single stores of a reference into the heap | 39.6 | 36.0 | 81.1 | 40.8 |
| - over null, of an object of the heap | 21.3 | 18.7 | 45.4 | 28.9 |
| - over null, of null or an object of the program | 7.0 | 6.7 | 13.9 | 3.4 |
| - over another object of the heap | 10.7 | 10.1 | 20.6 | 7.7 |
| - of the same reference that was there | 10.1 | 9.7 | 19.4 | 5.0 |
| References copied with arrays and structs | 7.9 | 6.7 | 17.9 | 9.3 |
| **Changes of a count** | **49.7** | 45.0 | 102.5 | 52.6 |
| - of an object that another thread has allocated | 15.2 (31 %) | 0 | 38.3 (37 %) | 8.1 (15 %) |
| Objects that were never stored into the heap | 2.2 (122 MB) | 2.0 (110 MB) | 5.0 (298 MB) | 5.1 (206 MB) |

- That is **six changes of a count for each object**. Marking the whole heap once looks at 4 million objects and 15 million fields, in 50 ms on four threads. Counting does the work of several such collections in every run, whether memory is short or not.
- 72 % of the stores go over null, mostly into objects that were just made. An eighth to a quarter write what is already there. Clever schemes avoid both.
- 15-37 % of the changes concern objects of another thread: the syntax tree is shared by all checkers. So plain additions are not enough.

### How long it takes

The same program, linked with a collector that never frees, and different barriers in place of .NET's. All variants in turns, medians of the paired differences to the first, with quartiles. Memory is the same (548 MB for `--noEmit`). For the first, 3, 6 and 7, messages and all files of `-b src` were compared: identical.

| CPU time against a plain store | `--noEmit`, 15 rounds | `--singleThreaded`, 9 | react-hook-form-tests, 9 |
|---|---:|---:|---:|
| Plain store, no call | 2.42 s | 2.05 s | 2.71 s |
| 1: a call that only stores | +2.1 % [0.5, 4.3] | +0.3 % [-0.4, 3.1] | +1.7 % [0.2, 3.5] |
| 2: counts, not atomic (**wrong** with threads) | +6.4 % [4.5, 9.4] | +3.4 % [1.6, 7.6] | +5.6 % [5.0, 8.6] |
| 7: atomic counts, plain store | +9.8 % [3.1, 13.9] | +10.0 % [8.2, 11.9] | +10.5 % [8.2, 11.4] |
| 3: atomic counts, atomic store | **+16.6 %** [11.6, 20.0] | **+17.2 %** [15.1, 20.5] | **+15.5 %** [13.2, 18.4] |
| 5: old and new reference into a buffer | +6.4 % [0.7, 8.0] | +5.8 % [4.4, 6.6] | +6.5 % [4.3, 7.8] |
| 4: only asks whether the old value must be kept | +2.7 % [-1.9, 6.4] | +2.4 % [-0.3, 3.6] | +3.4 % [1.1, 4.0] |

Variant 3 is what the question describes, and what Swift does. Variant 7 is right only as long as two threads never store into the same field at once. All these numbers are lower limits: they contain no freeing, no counts for the stack, and in 4 and 5 nobody has yet done the counting that was put off.

For comparison: tsgc spends 5-10 % of a run on its collections, and .NET's barriers, which a collector for new objects needs, cost 2-3 %.

### What is missing besides time

1. **References on the stack are not counted.** Compiled code tells nobody when a local variable takes or drops a reference. So "the count is 0" does not mean "dead", only "perhaps". True counting needs a compiler that puts an addition and a subtraction around each use, as Swift's does; Swift, too, spends much effort on removing them again. That would be a change of .NET's
   JIT and of ILC, and far more than 50 million changes per run.
2. **Some stores are not reported at all.** For `x.f = null` and for clearing arrays the compiler makes no call, since a collector does not care. At the end of a run 9.4 million references (16.3 in `-b`) were still counted for 1.7 million objects, which could never have been freed. No count was too low, so nothing else was missed.
3. **Copying a struct does not say which words are references.** `RhBulkMoveWithWriteBarrier` gets two addresses and a length; the JIT knows the layout of the struct (it is in the map of the type), but does not pass it. Padding between the fields is copied, too, and holds whatever the stack held before: old addresses. Our first version counted those, wrote into the
   middle of other objects, and crashed. It now counts a word only if an object begins there. That is enough to measure the time, but not to free memory: the padding can hold the old address of a real object. Its count then goes up for a reference that does not exist, and can go down for one that was never counted, and an object in use is freed. 2,000 copied words of a run were addresses in the heap where no object begins; how many of the others were old addresses of real objects, nobody can tell.
4. **Where is the count?** Each object has 4 unused bytes in front, so today it is free. But without headers the heap is 26.5 MB (11.5 %) smaller ([GC-RUNTIME.md](GC-RUNTIME.md)), and that build has no place for a count. Counts beside the heap, 2 bits for 16 bytes as in LXR, are possible, but an object's neighbours then share its word, so every change is atomic.
5. **The bitmap and the gaps stay.** Freed memory lies between living objects, as with marking.

### The way out that research has found, and why it is no longer what was asked

- **Deferred counting**: count only stores into the heap. An object whose count is 0 is a *candidate*. Now and then all threads stop, the stacks are looked at, and candidates that no stack refers to are freed. New objects are candidates from the start: 28 % of all objects are never stored anywhere.
- **Coalescing**: of many changes to a field between two stops only the first old value and the last new one matter. The barrier asks one bit for each field (variant 4), and new objects are not counted until the stop.
- **Backup**: circles need a trace of everything, sooner or later.

[LXR](https://arxiv.org/abs/2210.17175) has all of this, and is one of the fastest collectors for Java. But it does stop the threads, it does search, and memory is not freed "as soon as". What it gains is short stops with a large heap that is alive for long.

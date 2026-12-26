# Could objects be freed as soon as nobody refers to them?

The question: *"Can deterministic destruction of an object be tried? As soon as the reference count goes to 0, memory is freed, and there is no GC thread that walks around to see what has
0 references?"* Swift, Python and C++ with `shared_ptr` work this way. This file answers it for ts-sharp with measurements. It is about our own collector
([src/TsSharp.Gc](../src/TsSharp.Gc/README.md)); nothing here is in a normal build. The code and the tools of the experiment are on the branch `wip/gc-refcount`. NativeAOT, Linux x64, 4 cores, December 2026.

## In short

**No.** Counting would free what a collector already finds at little cost, would not free what matters, and would make the compiler 10-17 % slower.

1. **It works for what dies young**: 91-92 % of the garbage that arises while one project is checked is in no circle.
2. **It fails where the memory is**: when a project of a build ends, or the text is edited in the language server, whole syntax trees and checkers die. They are circles, and counting frees 7 % of them. A weak `Parent` changes that from 41.5 to 41.7 % of all garbage.
3. **It costs 16-17 % of the CPU time** with correct atomic counts, at least 10 % with a shortcut, before anything is freed: 50 million changes of a count in a run of one second.
4. **.NET does not tell us enough**: references on the stack, stores of null, and which words of a copied struct are references. True counting needs another compiler.
5. **Freeing at a known moment** (a project has ended) is possible, but the collector is already fast there: it would save at most 83 of 253 ms of pauses in a `-b src`, about 3 % of the run, in exchange for the risk of freeing something in use.
6. **Better than freeing sooner is not allocating**: 122 of the 223 MB of garbage were never stored into the heap at all. Section 4 lists who allocates them.

So no prototype was built. ts-sharp does count by hand in a few places, as tsgo does: snapshots and parsed files in the language server have a count of their users. That is the right size for it: one count for a whole tree, not one for each node.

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
| Language server, 50 edits | 1,006 MB | 685 MB | **52 %** (354 MB) | 307 MB | 3 % (4 of 149 MB) |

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

**While checking**: 43,000 small ones, 8.6 MB, and 8.7 MB that hang on them. Nearly half are one shape: an `InferenceContext` holds its two `InferenceTypeMapper`s, and each refers back to the context (`n`). With that one field not counted, counting frees 96 % instead of 92 % (react-hook-form-tests 98 instead of 91 %); with the target of closures (`Delegate._target`) as well, 98 and 99 %.

**At the end of a project**: 198 MB in circles, 98 MB held by them. One circle has 1.1 million objects (78 MB: types, signatures, and what is known about each symbol), one has 515,000 (29 MB), then one for each larger source file: 39 with 10,000 to 100,000 objects.

**In the server**: about one large circle for each edit, the checker of the text before: 59 circles for 50 edits, 3.4 MB on average, the largest with 69,000 objects (5.1 MB).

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

For comparison: tsgc stops the program for about 250 ms in all in a `-b src` (section 3), and leaves the barrier out. .NET's barriers, which a collector for new objects needs, cost 2-3 % ([GC-RUNTIME.md](GC-RUNTIME.md)).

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

## 3. Freeing at a known moment, without a search

### The end of a project in `-b`

At that moment everything of the project should be garbage. If its memory were a region of its own, it could be freed as a whole.

**What it could save.** The collector now collects when a project has ended, if at least 96 MB were allocated since. Seven runs of TypeScript 6 `-b src`, four threads that mark (wip/gc at 03c8697), median (min-max):

| | collections | pauses |
|---|---:|---:|
| Within projects | 3 | 170 ms (159-193) |
| **When a project has ended** | 5-6 | **83 ms (63-88)**, of it marking 69 ms (50-72) |

So the limit is 83 ms: a third of all pauses, about 3 % of a build that takes 2.5 s. The three collections within the largest projects cost twice as much, and a region does not help there.

**What it would risk.** Not everything dies with the project. With `--builders 1`, so that projects do not overlap:

| Project (by its end) | allocated | still in use afterwards |
|---|---:|---:|
| the first (`compiler` and before) | 576 MB | 70.1 MB in 397,000 objects |
| after 878 MB | 237 MB | 14.9 MB in 9,500 |
| after 990 MB | 91 MB | 12.5 MB in 62,000 |
| after 1,093 MB | 100 MB | 11.5 MB in 84,000 |
| after 1,347 MB | 237 MB | 16.8 MB in 47,000 |

After the project that ended at 878 MB, 2,328 references of 72 kinds lead into it from outside: cached declaration files that the next project needs, build information, file names in dictionaries, buffers in `ArrayPool`, the parser and scanner that each thread keeps, writers in a `ConcurrentBag`, and entries of .NET's own thread pool. Each kind would have to be copied out or allocated elsewhere, and a single one that is
forgotten, or added later, is a reference to memory that belongs to somebody else. A debug build could check for it: mark as usual and stop if anything reaches the region. But that is the collection which the region is meant to save.

**Not worth it**, for at most 3 % of `-b` and nothing elsewhere. The safe form is the one we have: the program says "a good moment", and the collector looks. A wrong hint costs time, never correctness.

**Something else came out of it.** Of the 70 MB that survive the first project, 35 MB are empty buffers in pools: 23.4 MB of `char[]` (112 arrays) and 11.6 MB of `byte[]` (101). They are marked cheaply, but they stay until the end. Letting go of the large ones when a project ends is a change of a few lines in the program.

### The old checker in the language server

An edit makes the checker of the text before garbage, at a moment that the program knows: when the last user of the old snapshot lets go of it, which `Snapshot` counts already. In this session it was 5 MB for each edit, next to 9 MB that died young. It is in circles as a whole, so counting objects cannot free it.

A region for each checker would free it without marking the 160 MB that stay alive. The gain is a pause, not throughput: how long a request waits. But the collector can take that moment as a hint and work when no request is waiting (docs/GC.md on `wip/gc-design`, section 5), which gives the same and cannot go wrong. Every type, signature and
cache entry that a checker makes would have to be allocated in the region, and nothing that outlives it may be: symbols that it merges, declaration nodes that it makes, strings, hash tables of .NET. *Not measured: what refers to a checker from outside while it is alive.* We advise against it as long as collections in idle time are not tried.

### Smaller things: files, tokens, buffers

- The bytes of a file are dead when it has been decoded, old arrays when a list or hash table has grown. In `--noEmit`, 427 arrays above 16 KB hold 22 MB of the garbage, and 15,000 arrays from 1 to 16 KB another 38 MB.
- Each could be given back at once by the code that drops it ("I am the only one who has this array"). `ArrayPool` is that, without a danger for the collector: a mistake gives wrong contents, not a damaged heap.
- Source texts and tokens: a text stays with its tree, and there are no token objects besides the nodes.

## 4. Objects that were never stored into the heap

No field of any object ever referred to them: only local variables did. They are candidates for the stack (`stackalloc`, a struct, a `Span` over the caller's memory) or for a borrowed buffer. Measured with a barrier that sets a bit for each object that is stored, and a note of the allocating function (`-p:TsSharpGc=refcount -p:TsSharpRefCount=8`, `tools/gcrefcount/sites.py`).

How to read it: "allocated in" is the innermost function of ts-sharp on the stack; a small function that the compiler has put into its caller appears as the caller. Such an object may still be passed to other functions or returned. The program is that of `main` at 7f7f1b8. `SymbolWithData` has gone since on `wip/span-checker`, which also works on the keys (`keyBuilder`).

**TypeScript 6 `--noEmit`: 2.22 of 7.94 M objects, 121.7 of 524.9 MB**

| Type | never stored | objects | of all of this type | mostly allocated in |
|---|---:|---:|---:|---|
| `Type[]` | 41.7 MB | 790,290 | 76 % | `narrowTypeByEquality` 20 %, `getCrossProductIntersections` 16 %, `getUnionTypeEx` 15 % |
| `string` | 17.0 MB | 175,860 | 34 % | `TsPathUtil.AppendPathWithLeadingDotSegments` 50 %, `RootedPath.Directory` 29 %, `Parser.parseJSDocCommentWorker` 5 % |
| `byte[]` | 13.2 MB | 6,803 | 100 % | `keyBuilder.growOverflow` 100 % |
| `SymbolWithData` | 5.0 MB | 164,190 | 100 % | `Binder.newSymbol` 72 %, `newSymbol` 18 %, `checkObjectLiteral` 10 % |
| `CallState` | 4.5 MB | 59,566 | 100 % | `resolveCall` 100 % |
| `List<Type>` | 3.6 MB | 117,190 | 77 % | `getTypeAtFlowBranchLabel` 48 %, `CoreUtil.Filter` 20 %, `getTypeAtFlowLoopLabel` 9 % |
| `List<Signature>` | 2.5 MB | 80,771 | 98 % | `reorderCandidates` 74 %, `getSignaturesOfSymbol` 26 % |
| `Node[]` | 2.2 MB | 52,280 | 14 % | `NodeVisitor.liftToBlock` 47 %, `CoreUtil.AppendIfUnique` 44 %, `DeclarationsUtil.nodeOrSyntaxListChildren` 5 % |
| `Signature[]` | 2.0 MB | 63,493 | 23 % | `StructuredType.CallSignatures` 95 % |
| `closure variables` | 1.8 MB | 58,758 | 100 % | `recordPotentialCollisionWithWeakMapSetInGeneratedCode` 100 % |
| `closure variables` | 1.8 MB | 58,758 | 100 % | `recordPotentialCollisionWithReflectInGeneratedCode` 100 % |
| `Set<string>` | 1.4 MB | 59,491 | 100 % | `Relater.structuredTypeRelatedToWorker` 96 % |
| `ErrorReporter` | 1.3 MB | 28,731 | 100 % | `Relater.signatureRelatedTo` 73 %, `Relater.isRelatedToEx` 27 % |
| `List<Node>` | 1.3 MB | 41,716 | 22 % | `EmitContext.EndVariableEnvironment` 56 %, `checkFunctionOrConstructorSymbolWorker` 28 %, `Parser.parseJSDocForNode` 7 % |
| `Visitor` | 1.2 MB | 25,850 | 86 % | `containsArgumentsReference, visit` 69 %, `checkUnionOrIntersectionType` 28 % |
| `Func<RootedFilePath, string>` | 1.1 MB | 24,939 | 100 % | `resolveExternalModule` 100 % |
| `TypeComparer` | 0.9 MB | 20,483 | 98 % | `Relater.signatureRelatedTo` 100 % |
| `List<Symbol>` | 0.9 MB | 29,128 | 26 % | `getSignatureFromDeclaration` 61 %, `getNamedMembers` 22 %, `getLayoutPropertiesOfType` 6 % |
| `Func<Type, bool>` | 0.9 MB | 19,158 | 89 % | `inferFromTypes` 44 %, `narrowTypeByEquality` 21 %, `checkArrayLiteral` 12 % |
| `OrderedSet<Symbol>` | 0.8 MB | 35,732 | 100 % | `createUnionOrIntersectionProperty` 100 % |

| Allocated in | type | never stored | objects | of all of them |
|---|---|---:|---:|---:|
| `keyBuilder.growOverflow` | `byte[]` | 13.2 MB | 6,629 | 100 % |
| `TsPathUtil.AppendPathWithLeadingDotSegments` | `string` | 8.5 MB | 61,503 | 100 % |
| `narrowTypeByEquality` | `Type[]` | 8.5 MB | 5,393 | 100 % |
| `getCrossProductIntersections` | `Type[]` | 6.9 MB | 179,442 | 98 % |
| `getUnionTypeEx` | `Type[]` | 6.1 MB | 137,762 | 100 % |
| `RootedPath.Directory` | `string` | 4.9 MB | 26,512 | 99 % |
| `resolveCall` | `CallState` | 4.5 MB | 59,566 | 100 % |
| `Binder.newSymbol` | `SymbolWithData` | 3.6 MB | 118,694 | 100 % |
| `getOptionalType` | `Type[]` | 2.9 MB | 76,416 | 100 % |
| `getTypeAtFlowNode` | `Type[]` | 2.1 MB | 66,837 | 99 % |
| `StructuredType.CallSignatures` | `Signature[]` | 1.9 MB | 60,695 | 100 % |
| `reorderCandidates` | `List<Signature>` | 1.8 MB | 59,566 | 100 % |
| `recordPotentialCollisionWithWeakMapSetInGeneratedCode` | `closure variables` | 1.8 MB | 58,758 | 100 % |
| `recordPotentialCollisionWithReflectInGeneratedCode` | `closure variables` | 1.8 MB | 58,758 | 100 % |
| `getTypeAtFlowBranchLabel` | `List<Type>` | 1.7 MB | 56,025 | 100 % |
| `getNarrowedTypeWorker, a closure` | `Type[]` | 1.7 MB | 2,179 | 100 % |
| `inferFromTypes` | `Type[]` | 1.3 MB | 40,322 | 48 % |
| `Relater.structuredTypeRelatedToWorker` | `Set<string>` | 1.3 MB | 57,143 | 100 % |
| `CheckerUtil.partE_delete` | `Type[]` | 1.3 MB | 4,860 | 100 % |
| `instantiateList` | `Type[]` | 1.3 MB | 37,250 | 75 % |

**type-fest, the first 4 GB of ~18: 19.1 of 48.1 M objects, 1,125 of 3,972 MB**

| Type | never stored | objects | of all of this type | mostly allocated in |
|---|---:|---:|---:|---|
| `Type[]` | 540.8 MB | 9,307,430 | 57 % | `instantiateList` 14 %, `CheckerUtil.partE_delete` 12 %, `CoreUtil.Map` 11 % |
| `byte[]` | 107.1 MB | 111,964 | 100 % | `keyBuilder.growOverflow` 100 % |
| `TupleElementInfo[]` | 73.0 MB | 88,947 | 23 % | `instantiateTypeWithAlias` 73 %, `sliceTupleType` 13 %, `inferFromObjectTypes` 12 % |
| `CompositeTypeMapper` | 69.8 MB | 1,524,821 | 74 % | `CheckerUtil.newCompositeTypeMapper` 100 % |
| `string` | 61.2 MB | 402,886 | 35 % | `getTemplateLiteralType` 64 %, `inferFromLiteralPartsToTemplateLiteral, addMatch` 13 %, `TsPathUtil.AppendPathWithLeadingDotSegments` 4 % |
| `SymbolWithData` | 56.7 MB | 1,857,065 | 100 % | `createTupleTargetType` 83 %, `newSymbol` 10 %, `Binder.newSymbol` 7 % |
| `List<Type>` | 36.5 MB | 1,197,167 | 83 % | `getTemplateLiteralType, addSpans` 44 %, `CoreUtil.Filter` 28 %, `createUnionOrIntersectionProperty` 7 % |
| `string[]` | 36.2 MB | 992,850 | 52 % | `instantiateTypeWithAlias` 58 %, `inferTypesFromTemplateLiteralType` 40 % |
| `StringBuilder` | 28.5 MB | 622,385 | 95 % | `getTemplateLiteralType` 100 % |
| `List<string>` | 16.1 MB | 526,893 | 100 % | `getTemplateLiteralType, addSpans` 100 % |
| `baseConstraintFrame[]` | 13.0 MB | 169,788 | 100 % | `CheckerUtil.partE_append<baseConstraintFrame>` 100 % |
| `TypeAlias` | 9.0 MB | 296,071 | 48 % | `instantiateTypeAlias` 97 % |
| `OrderedSet<Symbol>` | 6.1 MB | 267,183 | 100 % | `createUnionOrIntersectionProperty` 100 % |
| `iterator of SymbolTable.Values` | 5.7 MB | 107,503 | 100 % | `propagateResolvedDeclaredMembers` 87 %, `createMemberLayout` 9 %, `getLayoutPropertiesOfType` 4 % |
| `ErrorReporter` | 5.3 MB | 116,390 | 100 % | `Relater.signatureRelatedTo` 65 %, `Relater.isRelatedToEx` 35 % |
| `Set<string>` | 4.9 MB | 215,061 | 95 % | `Relater.structuredTypeRelatedToWorker` 87 %, `Relater.structuredTypeRelatedTo` 9 %, `getPropertiesOfUnionOrIntersectionType` 4 % |
| `Func<Node, Type>` | 4.5 MB | 97,222 | 100 % | `getTypeArguments` 31 %, `getTypeArgumentsFromNode` 30 %, `checkTypeArguments` 13 % |
| `MergedTypeMapper` | 4.1 MB | 108,032 | 14 % | `CheckerUtil.newMergedTypeMapper` 100 % |
| `TupleNormalizer` | 3.8 MB | 70,504 | 100 % | `createNormalizedTupleTypeEx` 100 % |
| `TypeComparer` | 3.3 MB | 71,500 | 74 % | `Relater.signatureRelatedTo` 90 %, `Relater.structuredTypeRelatedToWorker` 10 % |

| Allocated in | type | never stored | objects | of all of them |
|---|---|---:|---:|---:|
| `keyBuilder.growOverflow` | `byte[]` | 107.1 MB | 111,790 | 100 % |
| `instantiateList` | `Type[]` | 78.3 MB | 1,490,715 | 77 % |
| `CheckerUtil.newCompositeTypeMapper` | `CompositeTypeMapper` | 69.8 MB | 1,524,821 | 74 % |
| `CheckerUtil.partE_delete` | `Type[]` | 65.0 MB | 351,976 | 100 % |
| `CoreUtil.Map` | `Type[]` | 57.8 MB | 1,781,894 | 70 % |
| `getUnionTypeEx` | `Type[]` | 55.6 MB | 690,091 | 100 % |
| `instantiateTypeWithAlias` | `Type[]` | 54.8 MB | 1,197,463 | 100 % |
| `instantiateTypeWithAlias` | `TupleElementInfo[]` | 53.2 MB | 56,692 | 72 % |
| `createTupleTargetType` | `SymbolWithData` | 47.1 MB | 1,544,804 | 100 % |
| `getTemplateLiteralType` | `string` | 39.3 MB | 83,706 | 81 % |
| `getCrossProductIntersections` | `Type[]` | 37.8 MB | 958,940 | 93 % |
| `InterfaceType.TypeParameters` | `Type[]` | 35.0 MB | 115,687 | 68 % |
| `getTemplateLiteralType` | `StringBuilder` | 28.5 MB | 621,693 | 100 % |
| `instantiateTypeWithAlias` | `string[]` | 21.1 MB | 504,316 | 99 % |
| `RefList.ToArray` | `Type[]` | 20.2 MB | 48,632 | 47 % |
| `getObjectTypeInstantiation` | `Type[]` | 19.7 MB | 564,536 | 66 % |
| `createTupleTargetType` | `Type[]` | 16.3 MB | 9,868 | 84 % |
| `getTemplateLiteralType, addSpans` | `List<Type>` | 16.1 MB | 526,101 | 100 % |
| `getTemplateLiteralType, addSpans` | `List<string>` | 16.1 MB | 526,101 | 100 % |
| `inferTypesFromTemplateLiteralType` | `string[]` | 14.4 MB | 470,263 | 100 % |

What stands out:

- **`keyBuilder.growOverflow`**: 13 MB in TypeScript 6 and 107 MB in type-fest, one buffer after the other for keys that are only compared or hashed. One buffer for each checker would do.
- **Arrays of types** are a third to a half: lists that are built to make or look up a union, an intersection or an instantiation, which mostly exists already. Looking it up by `ReadOnlySpan<Type>`, and making the array only when it is new, removes them.
- **The variables of two closures** (`recordPotentialCollisionWith...`), 117,000 objects, 3.5 MB: never stored, not even into a delegate, so the closure itself is hardly ever made. The source already copies the variable into the inner block, so that the object is only made there. That does not work here: the lambda also needs `this`, and the C# compiler has put both
  into one object that it makes at the start of the function (one per call was counted). Making the lambda in a function of its own would remove them. These are the only two places whose comment says so.
- **`resolveCall`** makes a `CallState`, a list and a reordered copy for each call that it resolves: 60,000 times.

And one circle that is easy to open: **`InferenceTypeMapper.n`**, the reference from a mapper back to its `InferenceContext`:

| | garbage in circles | without this field | |
|---|---:|---:|---|
| TypeScript 6 `--noEmit` | 17.4 MB | 8.5 MB | 20,500 contexts with two mappers each |
| react-hook-form-tests | 35.1 MB | 7.6 MB | |

A collector does not mind circles, so opening it brings nothing by itself. But an `InferenceContext` with its mappers and arrays is about 450 bytes that die with one call: a candidate to be used again.

## How to repeat this

```sh
python3 scripts/build_gc.py --census                                   # artifacts/gc/libtsgc-census.so
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:IlcStandaloneGCSupport=true -o out
python3 tools/gcrefcount/names.py out/tssharp.dbg > names.txt
python3 tools/gcrefcount/phases.py out/tssharp.dbg > phases.txt
clang++ -std=c++20 -O2 tools/gcrefcount/analyze.cpp -o analyze
DOTNET_GCPath=$PWD/artifacts/gc/libtsgc-census.so TSGC_CENSUS_OUT=dump TSGC_CENSUS_PHASES=phases.txt out/tssharp -p PROJECT --noEmit
./analyze dump names.txt [--exit] [--weak Ast_Node.Parent] [--region]    # the options are explained in the source
python3 tools/gcrefcount/sample/check.py WORK artifacts/gc/libtsgc-census.so analyze     # the check with known shapes

dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -p:TsSharpGc=refcount -p:TsSharpRefCount=6 -o counting     # 1 to 8: link/refbarriers.S
TSSHARP_RC_STATS=stores.txt counting/tssharp -p PROJECT --noEmit
```

Not done: section 1 for type-fest (its heap does not fit into memory without freeing), and other systems than Linux x64. For the measurements the object files were linked by hand with the commands of the publish; the publish itself was tried once, with variant 6 and a small project.

# Our garbage collector in the language server

The language server asks for all this at its start (`GcHints.StartServer`); `TSGC_AGING=0` turns it off. Only with our own collector: with .NET's, nothing changes. A compilation never does any of it.

## Question

What does the collector of [docs/GC.md](GC.md) do in `tssharp --lsp`, and which policy suits a server? With .NET's collector (docs/GC-BASELINE.md, section 6): 422 MB on average while
typing against 249 of tsgo, longest pause 127 ms against 3 ms.

## The idea: old is what has survived two collections

- An edit allocates 17-20 MB. A third dies at once. Nearly all of the rest is the checker of that text, and dies with the next edit.
- `HeapTrimmer` collects between two edits, after the answer. At that moment the newest checker is alive. A partial collection with "sticky" marks takes what survived one collection for old, so it is
  always wrong by one checker: the replay of the heap study found that the garbage grows by 13 MB with each.
- So here an object is old only if the last **two** collections found it alive (`ageTables` in `collect.cpp`). The checker of edit N survives the collection after N, is looked at again after N + 1, and is found dead.
- This needs the marks and the map of used memory of one more collection (2.3 % of the heap), and cards that count for two collections (`mark.cpp`, a second table; the barriers stay as they are).

## What else changes

- `HeapTrimmer` asks for a partial collection in each gap of 10 ms after an answer if more than 12 MB were allocated (`TSSHARP_GC_GAP_MB`; 100 MB with .NET's collector), and for a full one after a project was loaded, or
  when 1.25 times as much is alive as after the last full one, in a gap of 100 ms.
- While a request runs, the collector itself collects after 384 MB, or as much as is alive if that is more, or close to the limit of the machine's memory (series 4). Then only what is new, unless the heap has become three times as large.
- The write barriers record stores from the start of the server on, so that already the first collection after loading a project can wait for a moment of idling, and can be given up.
- New objects go into empty blocks first (`emptyFirst`), and into gaps when there are none left, or when the gaps are more than a quarter of what is alive (`TSGC_MOST_GAPS`, series 5). Empty blocks that stay with the process: 40 MB (`TSGC_SPARE_MB`), what two edits need. After 5 or 30 s without a request: none, and the whole pages (4 KB) inside of gaps go back, too, and the marks of the collection before the last one.
- A full collection in idle time is given up while it marks, if a thread wants to go on, that is, if a message has arrived. The tables of the collection before are still there for aging, so they are copied back.
  Handles, finalizers and cards are not touched before marking has ended. Partial collections are not given up.

## Results

### 1. The first series (commit d4fcd66; .NET's barriers and headers)

TypeScript 6, `src/compiler/program.ts` open, 80 edits, 50 ms after each answer, then references of `createProgram`, then 32 s of nothing. 2 sessions each, taken alone on the machine; median / maximum. "As it is": `TSGC_AGING=0`.
In this version, a server kept 64 MB of free memory.

| | .NET's collector (today) | ours, as it is | ours, aging | tsgo |
|---|---:|---:|---:|---:|
| Memory while typing, average, MB | 375 / 398 | 295 / 295 | **265** / 268 | 247 / 251 |
| Memory while typing, peak, MB | 438 / 459 | 313 / 313 | 302 / 311 | 277 / 285 |
| Peak with references, MB | 509 / 511 | 375 / 375 | 393 / 394 | 346 / 349 |
| After 32 s without a request, MB | 324 / 330 | 378 / 379 | 372 / 374 | 348 / 350 |
| Collections, of them partial | 11 | 11, 0 | 51, 46 | 18 |
| Pauses, sum, ms | 622 | 289 | 567 | 3 |
| Each pause, ms | 25 / 104 | 23 / 39 | **7** / 45 | 0.1 / 0.3 |
| Edit to hover, ms | 12.6 / 20.7 | 12.1 / 13.5 | 12.2 / 15.3 | 10.3 / 16.8 |
| Edit to diagnostics, ms | 82 / 127 | 83 / 104 | **101** / 114 | 74 / 95 |
| References, first, ms | 187 / 188 | 280 / 284 | 317 / 321 | 223 / 256 |

- Aging works: after each edit, 17.6 MB are allocated, a collection takes 7 ms (one of everything: 21-30), and 156.6-156.9 MB are alive after each of 60 edits. Without it, that number would grow by 13 MB each time.
- As it is, the collector already saves 80 MB against today and has no pause above 39 ms. All collections but those during the references come in the gaps between edits.
- **Worse: with aging, diagnostics take 17 ms longer** (n = 80 per server). A collection after every edit leaves gaps for nearly all of what the next one allocates, in pieces of 100-500 bytes; and .NET's barrier records every store
  from the first collection on, also those into new objects. See 2.
- References: two or three collections come while the user waits, 30-40 ms each.
- After idling, today's collector is better: it moves objects together. In ours, 45 MB are gaps.

### 2. Gaps or empty blocks (commit after d4fcd66, 24 MB spare, long collections can be given up)

The same sessions, 2 each, median / maximum. "Blocks": gaps only from 1 KB on, in blocks with 8 KB free; "empty": no gaps at all, only blocks in which nothing is alive, 40 MB of them stay (`TSGC_MIN_FREE=32768`).

| | as it is | aging | aging, blocks | aging, empty |
|---|---:|---:|---:|---:|
| Memory while typing, average, MB | 300 / 303 | 274 / 275 | 286 / 292 | **272** / 276 |
| Peak with references, MB | 391 / 396 | 479 / 483 | 478 / 532 | 486 / 493 |
| After 32 s without a request, MB | 395 / 399 | 436 / 440 | 411 / 431 | 452 / 475 |
| Each pause, ms | 22 / 43 | 12 / 59 | 6 / 36 | **3.3** / 35 |
| Edit to diagnostics, ms | 82 / 101 | 94 / 134 | 86 / 101 | **83** / 102 |
| Edit to hover, then diagnostics, ms | 86 / 107 | 99 / 123 | 89 / 100 | **86** / 97 |
| References, first, ms | 293 / 297 | 301 / 307 | 256 / 260 | 256 / 256 |

- **It was the gaps, not the barrier.** What an edit allocates dies together. In blocks of its own, a collection after an edit takes 3.3 ms instead of 7 (cards do not touch old objects between the new ones), diagnostics
  are as fast as with a collection every 105 MB, and the blocks are empty again afterwards.
- But a server that never uses gaps grows when much changes: 452 MB after the references. So: empty blocks first, gaps when the 40 MB are used up (see 3).
- 8-14 collections of everything were given up in each session, though no request had come: 0.5 ms after marking began, a thread of .NET's pool woke up, which the timer of `HeapTrimmer` had caused. That is why memory
  after idling is worse here than in the first series. `HeapTrimmer` now waits 5 ms before a long collection, and after 5 attempts it insists (see 3).

### 3. Empty blocks first, then gaps

The same sessions, 2 each, median / maximum, all four in turn.

| | .NET's collector (today) | ours, as it is | **ours, aging** | tsgo |
|---|---:|---:|---:|---:|
| Memory while typing, average, MB | 388 / 400 | 295 / 296 | **268** / 268 | 249 / 251 |
| Memory while typing, peak, MB | 450 / 469 | 313 / 314 | 302 / 310 | 287 / 288 |
| Peak with references, MB | 502 / 510 | 382 / 390 | 402 / 404 | 351 / 352 |
| After 32 s without a request, MB | **324** / 330 | 387 / 396 | 378 / 378 | 338 / 353 |
| Collections, of them partial | 11 | 11, 0 | 49, 45 | 17 |
| Pauses, sum, ms | 696 | 286 | 376 | 3 |
| Each pause, ms | 43 / 109 | 22 / 43 | **3.4** / 34 | 0.1 / 0.4 |
| Edit to hover, ms | 13.1 / 18.8 | 12.1 / 13.8 | 12.5 / 42.3 | 10.4 / 15.5 |
| Edit to diagnostics, ms | 84 / 140 | 84 / 103 | 82 / 100 | 76 / 114 |
| Edit to hover, then diagnostics, ms | 84 / 94 | 86 / 104 | 85 / 105 | 78 / 124 |
| References, first, ms | **179** / 184 | 286 / 287 | 282 / 289 | 201 / 206 |

- While typing: 31 % less memory than today and 8 % more than tsgo, with answers as fast as today in the median.
- One hover took 42 ms. The likely reason, not traced: the first collection after the project was loaded came during a request; it has to look at everything (34 ms in the log of the second series).
- No collection was given up by mistake any more.
- Worse than today: the first references (three collections while the user waits, 17-27 ms each, and more memory that is touched for the first time), and 54 MB more after idling, since objects cannot be moved together.
- Two sessions each: differences of a few percent mean nothing.
- `TSGC_VERIFY=1`, 32 edits 0.2 s apart and references: 35 collections, 22 partial, 10 given up, 48,891 references from old objects to new ones, no error.

### 4. No collection inside of a request (merged with 272831c)

The sessions of series 3, 2 each, median / maximum. How much may be allocated in one request before the collector steps in:

| | 96 MB | 256 MB | 512 MB |
|---|---:|---:|---:|
| References, first, ms | 271 / 283 | 249 / 272 | **217** / 219 |
| Peak with references, MB | **415** / 426 | 449 / 450 | 456 / 457 |
| After 33 s without a request, MB | **367** / 368 | 391 / 392 | 389 / 390 |
| Memory while typing, average, MB | 269 / 272 | 252 / 252 | 265 / 265 |
| Each pause outside of idle time, ms, 95 % | 31 | 35 | 8 |

- The references allocate 270 MB, and 140 MB of it stay. Without a collection they take 217 ms, against 201 of tsgo and 179 of today in series 3. The peak is still below today's 502 MB. So: 384 MB.
- The price is paid after idling. What stays lies between what died, with more and smaller gaps: 69 MB instead of 41. **Whole pages inside of gaps are only 16 MB of these 69**; that is all there is to give back without moving objects.

### 5. Long sessions

`scripts/lsp_session.py`: three files of one project, edited in turn; a file of a second project is opened, edited and closed again, twice; hovers, completions, diagnostics and references; one question in eight is
cancelled while it is answered. With the same seed, it is the same session for each server. Not alone on the machine, so its times mean little.

TypeScript 6, 1,000 edits, 134 questions cancelled, memory in each tenth of the session, average, MB (one session each):

| | | after 33 s idle | all files closed, 33 s more |
|---|---|---:|---:|
| .NET's collector (today) | 491 570 591 643 716 742 755 777 779 784 | 333 | 323 |
| ours, before the rule for gaps | 479 492 616 691 560 628 618 625 559 624 | 422 | **60** |
| ours, with it (below) | **410 457 537 529 522 520 523 532 500 520** | 431 | 435: the session ended before the server had given it back |

- **Ours levels off.** About 300 MB are alive from the first tenth to the last. .NET's still grew at the end.
- The 1,641 answers of all three are the same (without the cancelled ones; the order of what can be imported depends on threads in both).
- But 145 MB of gaps came with these 300 MB, and in the small repository (vscode-languageserver-node, 1,000 edits) 64 MB with 86 MB: if new objects always go into empty blocks, the few that stay are spread over
  more and more blocks. So gaps come first as soon as they are more than a quarter of what is alive:

| Last third of the session: alive, gaps, MB | empty blocks first | also blocks with less than 4 KB alive | **gaps first above 25 %** | both |
|---|---:|---:|---:|---:|
| TypeScript 6, 300 edits | 337, 123 | 348, 103 | 340, **88** | 344, 94 |
| small repository, 1,000 edits | 86, 64 | 87, 45 | 84, **29** | 86, 30 |

  While one file is typed into (157 MB alive, 32 MB of gaps), nothing changes: that is below a quarter.

- **After idling, ours is 100 MB larger than today's.** 282 MB are alive, 128 MB are gaps, and only 34 MB of those are whole pages.

### 6. The final version against today and tsgo

The sessions of series 3 (80 edits, then references, then 33 s of nothing), 2 each, alone on the machine, median / maximum. No environment variables: the server chooses this by itself.

| | .NET's collector (today) | **ours** | tsgo |
|---|---:|---:|---:|
| Memory while typing, average, MB | 380 / 394 | **265** / 265 | 248 / 248 |
| Memory while typing, peak, MB | 440 / 453 | 294 / 294 | 277 / 278 |
| Peak with references, MB | 510 / 516 | 457 / 458 | 343 / 350 |
| After 33 s without a request, MB | **328** / 334 | 383 / 383 | 331 / 337 |
| Each pause outside of idle time, ms: median, 95 %, maximum | 29, 117, 117 | **3.5, 6, 36** | 0.1, 0.3, 0.3 |
| Edit to hover, ms | 12.9 / 21.4 | **12.3 / 14.2** | 10.4 / 29.3 |
| Edit to diagnostics, ms | 84 / 141 | **83 / 88** | 73 / 118 |
| Edit to hover, then diagnostics, ms | 85 / 130 | **86 / 92** | 77 / 97 |
| Edit to completion, ms | 11 / 105 | 10 / 40 | 9 / 39 |
| References, first, ms | **185** / 192 | 221 / 225 | 217 / 229 |

- **The slowest answers got faster**, since collections hardly ever come while somebody waits: diagnostics never took more than 88 ms, against 141 today.
- References: from 282 ms (series 3) to 221, as fast as tsgo, 36 ms slower than today. No collection is left in them; the rest is memory that is touched for the first time (not measured in detail).

## `--watch`

Aging would be wrong there. It assumes that there is one collection for each edit, and that what is older than two collections stays. A compilation in watch mode allocates hundreds of MB, with several collections, so the
checkers of the last one have survived two or more of them when the next one begins, and would count as old just when they die. But one part of the reasoning holds: the time until the user saves the next file is free. So a
compilation that allocated 96 MB or more is followed by a collection of everything that gives memory back (`GcHints.WaitsForChanges`), after its errors were printed.

| `src/compiler --noEmit --watch`, one session each, MB | first compilation: peak, then | second | after three small ones |
|---|---:|---:|---:|
| .NET's collector (today) | 470, 470 | 532, 532 | 565 |
| ours, without that collection | 364, 364 | 382, 379 | 401 |
| ours | 365, **345** | 393, **355** | 381 |
| tsgo | 295, 295 | 421, 421 | 422 |

It saves 20 MB, no more: what is alive then (the program and its checkers) is most of it. The small compilations check only what depends on the changed file, take 0.15 to 0.19 s everywhere, and are not followed by a collection.

## Compiling

- Output of `-b src` (1,217 files), `--noEmit`, messages and exit codes for TypeScript 6: the same as with 272831c.
- Time against 272831c (no barriers, no headers; the same build twice for comparison): `--noEmit`, 14 rounds: CPU +1.5 % ± 0.6 (the same build against itself: +0.6 % ± 0.9), wall +1.2 % ± 1.2. `-b src`, 8 rounds: CPU +0.8 % ± 4.6. Peak
  memory is the same. So a difference of 1 % in CPU time is possible, and not shown.

## Verification

- `TSGC_VERIFY=1` checks the whole heap before and after each collection, and that every reference from an old object to a new one has its card. Passed: 1,200 edits in the small repository twice (all 1,956 answers as with .NET's collector),
  and in TypeScript 6 sessions of 100 and 150 edits. In these sessions, requests are cancelled, a project is opened and closed, and dozens of collections are given up.
- The same with memory given back every 12th edit (`--collect 12`, 500 edits; TypeScript 6 with 30, 120 edits): a collection that gives back the older tables, then one that is given up, then a partial one. That order came
  11 times, without an error.
- Six planted errors, each in a session of up to 80 edits: no card lives for a second collection; a full collection drops the cards; objects are old after one collection, but large ones after two; what died at the last collection counts
  as old; giving up forgets the runs, or the single objects in gaps. Five are reported by the checks, the fourth crashes the server. The same session without an error passes.
- 13 unit tests of `HeapTrimmer`, two of them for the policy of our collector.

## Next steps

1. **After idling, gaps are what is left** (41 MB after a short session, 128 MB after a long one, of which a quarter is whole pages). Only moving objects would help: in idle time, out of the blocks in which little is alive. The runtime
   would allow it (exact roots, pinned objects are marked), but it is a large step, and impossible where hash codes come from the address.
2. References: what makes the last 36 ms? Candidates: page faults (270 MB are touched for the first time), and .NET's barriers, which are switched on in the server.
3. Not checked: a client that sends the next request within 10 ms, projects of 1 GB and more in the server, the build without .NET's barriers in the server, macOS.

## The start of the server

With our collector, the answer to "initialize" came 27.5 ms after the start of the process, with .NET's after 8 ms. 12 to 16 ms were one system call: to change code, the program has to register for `membarrier`, and with more than one thread the system waits
until every processor has passed through its scheduler. It is made before `main` now, when there is one thread, and takes nothing. 8 ms were switching the barriers on: 43,000 stores in 2,300 pages, each of which gets a copy of its own. This was done by a
collection at the start. Now it is done by the first one there is, after the project was loaded, before it marks. So this one can be given up like the others. (The marks that it finds cannot be used for aging: the runs of before are not known. So the next
one looks at everything, too, as before. A version that forgot this failed at its second collection in 3 of 3 runs.)

12 rounds in turns, alone on the machine, TypeScript 6, median (fastest to slowest), ms:

| | start to "initialize" | start to the first hover |
|---|---:|---:|
| .NET's collector, main of 2026-12-26 | 8.2 (7.8-10.3) | 160 (131-208) |
| ours before, main of 2026-12-26 | 27.5 (25.4-43.5) | 159 (142-180) |
| **ours now**, main of 2026-12-27 | **7.1** (6.9-9.2) | 122 (118-138) |
| the same without aging (`TSGC_AGING=0`) | 6.9 (6.8-7.1) | 120 (114-132) |

The first hover also has a newer checker in the lower two lines.

## What stays after idling

TypeScript 6, 20 edits for each kind of question, references, 38 s of nothing, one session each (2026-12-26, main of that day; not alone on the machine, so only memory was looked at), MB:

| | .NET's collector | ours, no headers | ours, headers | tsgo |
|---|---:|---:|---:|---:|
| Peak with references | 559 | 417 | 450 | 353 |
| After 38 s without a request | 323 | **349** | 372 | 354 |

Of the 349 MB, 270 are alive and 48 are gaps between living objects that are smaller than a page (whole pages in gaps, 16 MB, and 40 MB of empty blocks have gone back). The tables of the collector are 10, the program 17. Only moving objects would help with the gaps.
Tried and dropped: giving back the unused ends of the tables, which are in pages of 2 MB. It should be 2.5 MB, but the system put them back within the time that was measured, probably because it had been asked for large pages there.

## A collection that gives memory back is tried again

Found with sessions on a busy machine: the collection after 5 or 30 s without a request was given up like the others if a thread woke up while it marked, and it was not tried again before the next request. The server then kept all of its
memory: 447 MB in place of about 385 (build with headers, one session). Now `HeapTrimmer` tries again after 5 s, and the fifth attempt in a row is not given up. Test: `ATrimThatWasGivenUpIsRepeated`.

## Tests of the collector in this mode (2026-12-26)

`TSGC_AGING=1` puts every program that is no compilation into the ways of the server, so gcstress and its hunts could run with it, with and without object headers: no error of the collector was found
(six hunts of 270 s in this mode, six with barriers in compilations; limits, projects, sessions of an editor with and without `TSGC_VERIFY=1`: 1,008 and more answers equal). Two tests could not pass in
this mode: `weak.churn`, because the table of handles got very large and each later collection went through all of it, and `thread.locks-need-no-memory` without object headers, because the table of locks kept the entries of
dead objects. Both tables have been changed since ([GC.md](GC.md), 10.1; [GC-RUNTIME.md](GC-RUNTIME.md), 3), and both tests pass.

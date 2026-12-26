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

- **Ours levels off.** About 300 MB are alive from the first tenth to the last. .NET's still grew at the end.
- The 1,641 answers of both are the same (without the cancelled ones; the order of what can be imported depends on threads in both).
- But 145 MB of gaps came with these 300 MB, and in the small repository (vscode-languageserver-node, 1,000 edits) 64 MB with 86 MB: if new objects always go into empty blocks, the few that stay are spread over
  more and more blocks. So gaps come first as soon as they are more than a quarter of what is alive:

| Last third of the session: alive, gaps, MB | empty blocks first | also blocks with less than 4 KB alive | **gaps first above 25 %** | both |
|---|---:|---:|---:|---:|
| TypeScript 6, 300 edits | 337, 123 | 348, 103 | 340, **88** | 344, 94 |
| small repository, 1,000 edits | 86, 64 | 87, 45 | 84, **29** | 86, 30 |

  While one file is typed into (157 MB alive, 32 MB of gaps), nothing changes: that is below a quarter.

## `--watch`

Aging would be wrong there. It assumes that there is one collection for each edit, and that what is older than two collections stays. A compilation in watch mode allocates hundreds of MB, with several collections, so the
checkers of the last one have survived two or more of them when the next one begins, and would count as old just when they die. But one part of the reasoning holds: the time until the user saves the next file is free. So a
compilation that allocated 96 MB or more is followed by a collection of everything that gives memory back (`GcHints.WaitsForChanges`), after its errors were printed.

## Next steps

1. References while the user waits: try `TSGC_PARTIAL_BUDGET_MB=192`. It costs memory only in such a request.
2. After idling: pages of 4 KB inside of gaps can go back to the system (41 MB are in gaps after the references; how much of it is whole pages has not been counted).
3. The first collection after loading a project: only in idle time (a larger budget until then).
4. The 11 unit tests of `HeapTrimmer` pass; they cover the policy for .NET's collector, and there are none for the new one. Not checked: longer sessions, several projects, small projects, a client that sends the next request within 10 ms, own barriers (`TSSHARP_NO_BARRIERS`) with aging, macOS.
5. Turn it on by default for `--lsp`, by a hint of the server instead of an environment variable.

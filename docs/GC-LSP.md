# Our garbage collector in the language server

Everything here is off by default (`TSGC_AGING=1` turns it on), and compiling runs the same code as before.

## Question

What does the collector of [docs/GC.md](GC.md) do in `tssharp --lsp`, and which policy suits a server? With .NET's collector (docs/GC-BASELINE.md, section 6): 422 MB on average while
typing against 249 of tsgo, longest pause 127 ms against 3 ms.

## The idea: old is what has survived two collections

- An edit allocates 17-20 MB. A third dies at once. Nearly all of the rest is the checker of that text, and dies with the next edit.
- `HeapTrimmer` collects between two edits, after the answer. At that moment the newest checker is alive. A partial collection with "sticky" marks takes what survived one collection for old, so it is
  always wrong by one checker: the replay of the heap study found that the garbage grows by 13 MB with each.
- So here an object is old only if the last **two** collections found it alive (`ageTables` in `collect.cpp`). The checker of edit N survives the collection after N, is looked at again after N + 1, and is found dead.
- This needs the marks and the map of used memory of one more collection (2.3 % of the heap), and cards that count for two collections (`mark.cpp`, a second table; the barriers stay as they are).

## What else changes with TSGC_AGING=1

- `HeapTrimmer` asks for a partial collection in each gap of 10 ms after an answer if more than 12 MB were allocated (`TSSHARP_GC_GAP_MB`; 100 MB with .NET's collector), and for a full one after a project was loaded, or
  when 1.25 times as much is alive as after the last full one, in a gap of 100 ms.
- While a request runs, the collector itself collects after 96 MB, and only what is new, unless the heap has become three times as large.
- New objects go into empty blocks first (`emptyFirst`), and into gaps when there are none left. Empty blocks that stay with the process: 40 MB (`TSGC_SPARE_MB`), what two edits need. After 5 or 30 s without a request: none.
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

## Next steps

1. References while the user waits: try `TSGC_PARTIAL_BUDGET_MB=192`. It costs memory only in such a request.
2. After idling: pages of 4 KB inside of gaps can go back to the system (41 MB are in gaps after the references; how much of it is whole pages has not been counted).
3. The first collection after loading a project: only in idle time (a larger budget until then).
4. The 11 unit tests of `HeapTrimmer` pass; they cover the policy for .NET's collector, and there are none for the new one. Not checked: longer sessions, several projects, small projects, a client that sends the next request within 10 ms, own barriers (`TSSHARP_NO_BARRIERS`) with aging, macOS.
5. Turn it on by default for `--lsp`, by a hint of the server instead of an environment variable.

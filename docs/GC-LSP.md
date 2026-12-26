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
- Free memory that stays with the process: 24 MB including gaps (`TSGC_SPARE_MB`). After 5 or 30 s without a request: none.
- A full collection in idle time is given up while it marks, if a thread wants to go on, that is, if a message has arrived. The tables of the collection before are still there for aging, so they are copied back.
  Handles, finalizers and cards are not touched before marking has ended. Partial collections are not given up.

## Results


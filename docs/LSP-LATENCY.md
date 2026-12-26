# Answers of the language server, sooner

Work of 2026-12-26 on `tssharp --lsp`: where the time between an edit and the answer goes, and what was done about it. Linux x64, 4 cores, NativeAOT with .NET's collector.
Measured with `scripts/bench_lsp.py` and with sessions of one kind of question each, all servers in turns, alone on the machine. "Base" is `main` of the same day (efbe2f9).

## Where the time went

An edit of `src/compiler/program.ts` (270 KB) in all of TypeScript 6, then a hover: 14 ms, against 12 of tsgo. Shares from `perf` (200 edits):

| Step | Share of the time to the answer | What it does |
|---|---:|---|
| Parse the file | 43 % | a fifth of it looks up the strings of names |
| Bind it | 22 % | |
| Exports of `_namespaces/ts.ts` | 15 % | a table of some 6,000 names, made again by each new checker |
| New checker | 5 % | mostly the table of global symbols; 14 % in a project with DOM and Node types |
| Everything else | 15 % | the text and its hash, the snapshot, lines, threads, JSON |

- tsgo has nearly the same shares: 27 parts for parsing, 15 for binding, 13 for the exports, 4 for the checker (ours: 31, 15, 10, 4). It was not slower at one thing. So only doing less, or doing it at the same time, could help.
- **Errors after an edit are the checker:** 80 of 94 ms check the file, 9 are the two steps above. Nothing in there is special to the server.
- **Protocol:** writing the answer is 1 % of a hover. Not looked at more closely.
- **Page faults** are 2 to 4 % after an edit. Code that is not in the caches was not measured separately.
- **In a project with 4,000 files,** an edit of a file of 40 lines took as long as one in the 2,000 lines of another project: more than half of it counted, for each file of the program, that one more program uses it and
  that one fewer does.
- **The slow end is the collector.** Without collections, hovers are within 2 ms of each other. One in 30 to 100 takes 40 to 100 ms: a collection of .NET that began 10 ms after the last answer was not finished when the next edit came, 50 ms
  after that answer. Nobody types that fast, but the first edits after loading a project meet the longer ones, too.

## What was done

Each point is one commit.

1. **Several threads parse and bind a large file after an edit** (`Parser/ParseAhead.cs`, `Binder/BindParts.cs`; from 24 KB on, only in the server).
   - The tree of the text before the edit tells where statements and class members probably begin. Up to 7 other threads (one less than the machine has cores) parse runs of 8 KB, from the end of the file on; the parser of the file comes from
     the beginning. When it is at the position where a run began, with the same state and the same token, it takes the nodes of the run. If anything differs, or there was an error in the run, it parses by itself. So the old tree is only a guess, and a
     wrong guess costs time, but no correctness.
   - The inside of a function has its own control flow and symbols. The binder declares the function and leaves its inside to another thread. What binders collect (errors, the chain of containers, some flags) is put together in the order of one binder.
   - No thread waits for one that has not begun: the parser and the binder of the file do what nobody else has started.
2. **Exports of a module with `export *`** go into one table directly, not into one that is then copied into another. The command line has this, too.
3. **The same strings for the same names** when a file is parsed again, so that names in it are still the same objects as in other files, and need no comparison.
4. **A cheaper hash for modules** in lists of completions.
5. **Global symbols are collected once** (`Checker/GlobalSymbols.cs`) and shared by all checkers of a program, and by the next program if the changed file is a module that declares nothing for others. If symbols cannot simply be merged, a checker does
   it one after the other, as before.
6. **No work for each file of the program with each letter:** a file knows its entry in the cache, bound files are not asked again whether they are bound, and the order of the files is only noted for a checker that needs it.

## Results

**Points 5 and 6 are not timed yet, and the final build is not either:** the machine was needed for other work. The tables are of builds with the points that they name.

Edit to hover, ms, median of the medians of each session (smallest to largest), and median of the 95th percentiles; 3 sessions of 44 edits, the base only once in each series:

| File | Base | With points 1 to 4 | tsgo |
|---|---:|---:|---:|
| `client.ts` of vscode-languageserver-node, 110 KB | 9.7 (9.5-9.7), 11.9 | **6.3** (6.2-6.4), 7.1 | 8.1 (7.9-8.1), 11.9 |
| react-hook-form, `createFormControl.ts`, 80 KB | 11.3 (11.0-11.3), 14.5 | **8.6** (8.2-8.7), 11.2 | 9.6 (9.6-10.7), 12.2 |
| TypeScript 6, `signatureHelp.ts`, 41 KB | 8.7 (8.0-9.4), 10.8 | **6.1** (5.5-6.9), 7.3 | 8.0 (7.8-8.0), 10.6 |
| react-hook-form, `useFieldArray.ts`, 20 KB | 6.1 (6.0-6.2), 7.3 | 6.3 (6.3-6.3), 7.5 | 6.2 (6.0-6.3), 7.4 |
| 4,000 small files, one of 40 lines | 7.6 (7.5-7.7), 8.8 | 7.7 (7.6-7.7), 8.9 | 7.7 (7.7-7.7), 10.2 |

The last two (2 sessions each) are why points 5 and 6 were made: in a small file, points 1 to 4 bring nothing.

`program.ts`, step by step, one series with the base twice (4 sessions of 60 edits):

| | Median | 95 % |
|---|---:|---:|
| Base | 14.3 (12.4-15.1) | 18.4 |
| Base again | 14.8 (12.7-16.5) | 18.9 |
| Parsing by several threads | 10.7 (9.9-12.0) | 13.0 |
| and binding, and the exports | **8.3** (7.8-8.8) | 10.6 |

The strings of point 3, in another series (3 sessions): 9.0 ms without, 8.4 and 8.5 with them.

All questions, `program.ts`, 3 rounds of 22 edits, median / 95 % / largest, ms, points 1 to 4:

| | tsgo | Base | With points 1 to 4 |
|---|---:|---:|---:|
| Edit to hover | 11.6 / 16.3 / 33.4 | 14.1 / 19.1 / 92.6 | **7.7 / 9.7** / 12.0 |
| Edit to completion | 11.8 / 53.3 / 62.9 | 14.5 / 36.2 / 57.5 | 11.1 / 32.1 / 94.4 |
| Edit to errors | 83.7 / 104.3 / 130.4 | 89.2 / 110.8 / 118.4 | 85.6 / 127.7 / 157.7 |
| Edit to hover, then errors | 89.6 / 128.2 / 140.8 | 92.3 / 105.8 / 128.5 | 84.2 / 96.9 / 124.8 |
| As VS Code: completion 10 ms after asking for errors | 2.9 / 37.8 / 51.0 | 2.7 / 26.2 / 28.7 | 1.8 / 19.2 / 20.7 |
| As VS Code: errors | 83.0 / 114.8 / 122.9 | 90.4 / 110.1 / 134.5 | 82.9 / 92.1 / 119.5 |
| First errors after loading | 77 / 102 / 102 | 84 / 88 / 88 | **165 / 181 / 181** |
| Memory while typing, average, MB | 260 | 393 | 410 |

- This series had the base only once, so small differences in it mean nothing.
- **The first errors after loading** took twice as long in all three rounds here. In a second series of 7 rounds it happened to each build: once in 7 with the new one, once in 7 with the base (222 ms), and twice with an earlier build. Most likely a
  collection that comes in one build during the load and in the other after it. Not explained, and to be looked at again with the final build.
- Memory is 4 % higher, which one series cannot tell from chance.
- The hash of point 4 is not timed by itself; .NET's hash of strings was 2.2 of the 22.9 % that a list of completions takes in the profile, and is gone from it.

## How it was checked

- `TsSharp.Baselines check-reparse DIRS --edits N --seed N` edits files at random (brackets, quotes, comments, `await`, declarations; also in several places at once), and compares the tree, all errors, JSDoc, comment directives, the numbers of nodes, symbols
  and the complete flow graph with those of one thread, with runs as short as one statement.
- Unit tests: `ParseAheadTests`, `GlobalSymbolsTests` (after each edit, all files must have the errors that they have in a new session).

**Passed:**
- `check-reparse` with points 1 to 3: 14,160 files, 56,640 texts, 58,144 runs taken over, 33,594 functions bound in parts, no difference.
- 1,238 unit tests of the parser, the session, programs and the checker, with all points; `GlobalSymbolsTests`.
- `scripts/lsp_session.py`, 80 edits, 13 questions cancelled: all 135 answers as with the base.

**Not run yet:** all unit tests, the compiler tests, the command line tests, the language service tests in both modes, long sessions, `scripts/compare_builds.py`, and the effect of points 2 and 5 on the command line. Not tried with our own collector.

## Considered, and not done

- **Parsing before a request comes.** An editor asks right after each letter: the client library of VS Code asks for the errors of a document when it is changed, and for completions 10 ms later. So the program is being made already. Where nothing is asked,
  nobody waits, and the work would be for nothing.
- **Reusing parts of the old tree** as TypeScript 6 did. Its nodes know their position, their parent and their symbols, and other requests may still read them. So they would have to be copied, with all positions behind the edit moved, and bound again.
- **Checkers made in advance**, in idle time: saves what is left of making one, but keeps two more of them in memory all the time.
- **Runs of 4 and 16 KB**, parts of 4 and 16 KB: no difference beyond noise. Two helpers instead of three: 9.1 ms (8.5-10.0) instead of 8.5, probably slower.

## What is left

- The collector: see above. Its policy was not touched here.
- Errors: only a faster checker helps.

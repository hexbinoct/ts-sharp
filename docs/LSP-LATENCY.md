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
- **Protocol** (JSON, UTF-8, copies of the text) is about 1 ms of a list of 1,400 completions, and hardly measurable elsewhere.
- **Cold code and page faults** are 2 to 4 % after an edit.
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

RESULTS

## How it was checked

- `TsSharp.Baselines check-reparse DIRS --edits N --seed N` edits files at random (brackets, quotes, comments, `await`, declarations; also in several places at once), and compares the tree, all errors, JSDoc, comment directives, the numbers of nodes, symbols
  and the complete flow graph with those of one thread, with runs as short as one statement.
- Unit tests: `ParseAheadTests`, `GlobalSymbolsTests` (after each edit, all files must have the errors that they have in a new session).

CHECKS

## Considered, and not done

- **Parsing before a request comes.** An editor asks right after each letter: the client library of VS Code asks for the errors of a document when it is changed, and for completions 10 ms later. So the program is being made already. Where nothing is asked,
  nobody waits, and the work would be for nothing.
- **Reusing parts of the old tree** as TypeScript 6 did. Its nodes know their position, their parent and their symbols, and other requests may still read them. So they would have to be copied, with all positions behind the edit moved, and bound again.
- **Checkers made in advance**, in idle time: saves what is left of making one, but keeps two more of them in memory all the time.
- **Runs of 4 and 16 KB**, parts of 4 and 16 KB: no difference beyond noise. Two helpers instead of three: 0.5 ms slower.

## What is left

- The collector: see above. Its policy was not touched here.
- Errors: only a faster checker helps.

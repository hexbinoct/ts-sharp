# Review of `wip/span-data`

An independent look, on 2026-12-26, at the commits f9aaa77..4286ada, with the aim of finding an input for which the output changes.
It covers the reasons in SPAN-DATA.md ("Why the output cannot change"), the code against that of tsgo, and new tests.

**Result: no input was found for which the output changes.** One defect in the new hash costs time, but does not change any result.

## Findings

### 1. Confirmed, small: `StringUtil.HashPath` gives many short names the same hash

The last one to three characters are combined by XOR with the four characters before them, if those were not hashed yet. That happens
when the length modulo 8 is 5, 6 or 7. Changes in both places can then cancel out: `/p/8709`, `/p/6909`, `/p/9609` and `/p/7809` have one hash.

| Names | Number | Names lost to a shared hash | Most names with one hash |
|---|---:|---:|---:|
| `/p/0` to `/p/49999` | 50,000 | 8,214 | 9 |
| the same, with the change below | 50,000 | 0 | 1 |

| Paths of the projects of BENCHMARKS.md (part of them) | Number | Names that share a hash | Most with one hash |
|---|---:|---:|---:|
| files, with extension | 20,046 | 0 | 1 |
| folders | 3,612 | 0 | 1 |
| files without extension | 16,150 | 249 | 11 |

(Computed with a copy of the function in Python.) Every type that uses the hash compares the strings afterwards, with ordinal equality as
before, so case, long paths and different forms of Unicode are as they were. Names with an extension are safe since their last characters
are the same. Module specifiers and `FileNameStem` are what it can hit. The change: hash the four characters by themselves,

```csharp
if (i < words.Length)
{
    hash = Fold(hash ^ words[i], k2);
}
ulong rest = 0; // then the last characters, as now
```

which is one more multiplication for half of the lengths. Then remove `Skip` from `PrinterShortcutTests.HashPathSeparatesShortNames`.
If the hash is dropped because it shows nothing when measured alone (SPAN-DATA.md, step 3), this is settled as well.

### 2. Not a defect, but to know: the walks are guarded only by the condition on which they are skipped

The condition is right for the present sources (see below). A new kind of assignment in Go's `visitNestedExpression`, or one that the
binder declares without `SymbolFlags.Assignment`, would be left out silently in a Release build. The Debug build does find it, but only
if somebody runs the baselines in Debug: CONTRIBUTING.md names only Release. So a port of a new version needs one Debug run.

## What each idea rests on, and what was tried

| Idea (commit) | The claim | Tried, and read | Holds |
|---|---|---|---|
| Marks (9f432a7) | A node with an entry in a table of any `EmitContext` was marked before, by the same thread, and marks are never cleared. | All writes to the seven tables go through the setter of `NodeTable`, which marks first. Nodes are never cloned with `MemberwiseClone`, so a new node has no mark and no entry; a mark left by another emit or context costs one lookup. An entry with the value null and no entry were already the same for all callers, as in Go. `ClearDisplayTypeArguments` drops the table, not the marks. `IdentityMap` keeps removed keys until it grows, and then leaves them out. | yes |
| Marks, threads | The word with id, marks and kind can be changed by several threads. | Marks: `Interlocked.Or`; ids: compare and exchange in a loop that keeps marks set in between. The plain setter of `Kind` is only used in the constructor path. A thread only relies on marks that it has set itself, for which no barrier is needed, on ARM either. An id has 45 bits. | yes |
| Walks (4abe8ab) | Both walks do nothing without a `CommonJSModuleIndicator` and without an assignment whose symbol has `SymbolFlags.Assignment`, and `addDeclarationToSymbol` is the only place that gives an assignment such a symbol. | Go's `visitCJSExportAssignments`, `visitNestedExpression`, `transformExpandoAssignment` line by line; the four places of the binder that use the flag. The checker sets it only on copies and late-bound symbols. The field is copied with a changed file, is written before `BindOnce` releases its lock, and a file that is parsed again is a new object. Expandos in arrow functions, nested blocks and namespaces, on classes, overloads and generators, with computed and escaped names, on globals of another file; 15 kinds of CommonJS files, `.cjs` and `.mjs`, `module.exports` in TypeScript. | yes |
| Module format (5e2c542) | For one file object of one `Program`, name, options and `package.json` data never change. | The loader has its own methods, and nothing asks the `Program` before its data is complete. `ReuseProgram` makes a new `Program`; it asks the old one about the new file, by the same path, before that. The maps for project references are only filled while loading. A slot is published with `Volatile.Write` after its fields are set. `package.json` changed in watch mode between `module`, `commonjs` and none; nested ones; `.mts`, `.cts`, `.tsx`; `moduleDetection` legacy and force; three projects with different options in one `--build`. | yes |
| Hash of paths (a77c395) | Equality is decided by the strings, and no output depends on the order of a hash. | See finding 1. The hash before was different in each process, so an output that depends on it would have changed from run to run. `toFileIdListId` sorts the ids. | yes, but see 1 |
| Lines (08ae739) | No line break between two positions means one line; the cached line is right if the position is inside of it. | Random texts with all line breaks, `\r` before `\r\n`, positions in any order and behind the end; 70,000 lines and columns; gaps of 63 to 66 characters, around the limit of 64. | yes |
| Direct calls (d3211dc) | `textWriter` treats all kinds of text but comments alike. | All its methods; `plainWriter` is set at both places where `writer` is. The class is sealed. | yes |
| Names (107683d) | If the text at the end of the range is the name, all branches of `getTextOfNode` give this text. | Escapes, surrogate pairs, combining characters, a comment or line break before the name, reserved words with escapes, JSDoc names (left out by their flags). | yes |
| Digits (83eaa82) | From -15 to 15, a difference is one digit. | Differences around 15, 16, 511 and 65,535, and up to the largest `int`, in both directions. | yes |
| Comments (4b4f860) | The first character that is no space, tab or line break decides. | Random texts, compared with the loops of Go at each position; 17 kinds of space before 9 kinds of comment, at 30 places of a file each; `#!`, `<!--`, BOM, `/*/`, conflict markers, NUL, files that end in a comment. | yes |
| Library files (b3900e9) | The same bytes decoded by the same rules; neither way removes a BOM. | Read only. | yes |

## Tests

New:

- `tests/TsSharp.Tests/Printer/PrinterShortcutTests.cs`: comments, trivia, lines, source map digits, each against the slow way, on
  4,000 random texts (1,500 for lines). The test for finding 1 is skipped, with the reason in it.
- `tests/fixtures/emit-shortcuts/make.py` writes one project with about 300 files, 10 configurations, a `--build` of three projects, and a
  watch session of 8 steps, runs it with several compilers and compares printed text, exit codes and all files:
  `python3 make.py DIR tsgo=PATH branch=PATH`. It is run by hand; nothing calls it.

| Check, on 4286ada | Result |
|---|---|
| Release and Debug build | no warnings, no errors. SPAN-DATA.md had this as not done |
| The projects of `make.py`, Release, with several threads and with one | 19,137 outputs, all the same as tsgo 7.1.2 (first run, the printed text of the watch session was still compared: one compilation more, as with a build of 2026-12-22, since two files that are written at once can be two changes) |
| The same in a Debug build, which makes the skipped walks and checks the marks | 19,137 outputs, all the same |
| Baselines in Debug, `run`, kinds errors, js, jsmap, sourcemap, filter `eclarationEmit\|declFile\|js[A-Z]\|commonJS\|xpando\|typeFrom\|omment\|ourceMap\|odule\|jsdoc` | 3,337 configurations, 6,051 results, all pass |
| Baselines in Debug, `tsc --subfolder tsc` | 367 of 367 |
| `NodeMarkTests`, `DeclarationWalkTests`, `PrinterShortcutTests` in Debug | 10 pass, 1 skipped |
| The same for `tscWatch`, `tsbuild`, `tsbuildWatch` | 42 of 42, 301 of 301, 65 of 65 |
| Baselines in Debug, `run`, the same kinds, filter `^conformance/(jsdoc\|salsa\|classes\|node\|externalModules\|es6\|jsx\|expressions)` | 3,857 configurations, 6,779 results, all pass |
| All unit tests in Debug | stopped after 110 seconds, by the time limit of the machine, no failure until then. Not a result |

Not done: the rest of the baselines in Debug, all unit tests to the end, fourslash and the language server, `differential.py` on real projects
(only a comparison of an earlier build exists, see SPAN-DATA.md), and anything on ARM: that the threads are safe there comes from reading.
The skipped test for finding 1 was compiled, but not run without `Skip`; its numbers come from the copy in Python.

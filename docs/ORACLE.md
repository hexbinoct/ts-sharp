# Go oracle (`tools/oracle`)

The oracle is a small Go program that runs tsgo's own scanner, parser and binder over the whole test corpus and
writes text dumps that the C# port must reproduce **byte for byte**. It exists because the reference baselines
(`.errors.txt`, `.types`, …) only exercise the scanner/parser/binder indirectly, through the checker; the oracle
lets us verify those layers (milestones M1 and M2) long before a checker exists.

## Building and running

```
python scripts/build_oracle.py          # copies tools/oracle/*.go to <ref>/tsc/cmd/tssharp-oracle and runs
                                        #   go -C <ref>/tsc build -o artifacts/oracle/tssharp-oracle.exe ./cmd/tssharp-oracle
python scripts/run_oracle.py            # full corpus, all modes, into artifacts/oracle (deletes old dumps first)
python scripts/run_oracle.py --filter "^enum" --modes ast,parsediag
python scripts/oracle_diff.py ast artifacts/ours artifacts/oracle --first 5
```

- The oracle must be compiled inside the reference module because it imports `tsc/internal/...`.
  `<ref>/tsc/cmd/tssharp-oracle/` is the only place ts-sharp ever writes inside the reference checkout.
- The reference is `external/TypeScript`, or — in a git worktree, where that git-ignored folder does not exist —
  the main checkout's `external/TypeScript` (found via `git rev-parse --path-format=absolute --git-common-dir`);
  `--reference` overrides both (`scripts/tsref.py`).
- The tsc module requires Go 1.27; with `GOTOOLCHAIN=auto` (the default) the Go 1.26 install downloads it once.
- Direct invocation: `tssharp-oracle.exe -out DIR [-modes tokens,ast,parsediag,bind,parents,program,format] [-suites compiler,conformance]
  [-filter REGEX-on-basename] [-j N] [-libs=false] [-files DIR] [-quiet]`, or `-modes options` (option tables as JSON, used by
  `scripts/gen_harness_options.py`).
- Full corpus: 13,213 test files, 17,445 distinct parsed files + 116 bundled libs, **~22 s** on 16 threads,
  0 crashes, ~621 MB of dumps (ast 352 MB, tokens 161 MB, bind 166 MB of which ~36 MB flow graph, parsediag 18 MB,
  manifest 18 MB).
  Two runs produce identical output (checked with `oracle_diff.py`).

### How test files become parsed files

The oracle runs as subtests of one test under `testing.Main`, so harness helpers that need a `*testing.T` behave
exactly as under `go test`. Per test file it follows `compiler_runner.go` step by step, calling the exported
harness code (`harnessutil.EnumerateFiles`, `testrunner.ParseTestFilesAndSymlinks`,
`harnessutil.GetFileBasedTestConfigurations`, `SetOptionsFromTestConfig`, `SkipUnsupportedCompilerOptions`,
`tsoptions.ParseJsonSourceFileConfigFileContent`, `compiler.NewProgram`, …); the few unexported pieces
(`makeUnitsFromTest`, `newCompilerTest`'s file selection, `CompileFiles` up to program creation, the lib-file cache)
are copied into `tools/oracle/harness.go` with the source function named. For **every configuration** it builds the
same `Program` the runner builds (same VFS: units, symlinks, `/.lib` test libs, bundled libs; same options), without
checking. Then every source file of the program except bundled libs (`bundled:///libs/...`) and content-mapped
files becomes a *parse input*:

| Input | Where it comes from |
|---|---|
| file name | `SourceFile.FileName()` — rooted, e.g. `/.src/a.ts`, `/.src/node_modules/x/index.d.ts`, `/.lib/react.d.ts` |
| text | `SourceFile.Text()` — the test unit's content as split by `ParseTestFilesAndSymlinks` (CRLF → LF; leading blank lines dropped) |
| ScriptKind | `core.GetScriptKindFromFileName` (TS, TSX, JS, JSX, JSON) |
| LanguageVariant | from ScriptKind: JSX for TSX/JSX/JS/JSON, Standard otherwise (`parser.getLanguageVariant`) |
| ExternalModuleIndicatorOptions | `ast.GetExternalModuleIndicatorOptions(fileName, options, metadata)` — `{JSX, Force}`, depends on `moduleDetection`, `module`, `jsx` and the package.json `type` scope; always `{false,false}` for `.d.ts` |
| JSDoc parsing | not an option in tsgo: JS/JSX files parse JSDoc eagerly; TS/TSX files lazily, on first `node.JSDoc(file)` (eagerly only for comments containing `@see`/`@link`) |
| ParseOptions | nothing else: tsgo's parser has no target / language-version / JSDoc-mode inputs |

Inputs are de-duplicated per test file by (file name, ScriptKind, JSX, Force), in order of first appearance, visiting
configurations sorted by name (ordinal) and files in program order. Each input is parsed **afresh**
(`parser.ParseSourceFile(f.ParseOptions(), f.Text(), f.ScriptKind)`) so the dumps never see binder or checker state.

The bundled libs are dumped once, as suite `libs` (`<mode>/libs/lib.es5.d.ts.txt`, file name `bundled:///libs/<name>`,
ScriptKind TS, no module-indicator options).

## Output layout

```
artifacts/oracle/
  tokens/<suite>/<test file name>.txt      e.g. tokens/conformance/enumBasics.ts.txt  (flat, like the baselines)
  ast/<suite>/<test>.txt
  parsediag/<suite>/<test>.txt
  bind/<suite>/<test>.txt
  format/<suite>/<test>.txt                the formatter's edits (only with -modes format; ~400 MB)
  parents/<suite>/<test>.txt               parent-pointer check (small: ~2 MB for the corpus)
  program/<suite>/<test>.txt               the Program of every configuration (M3 gate; see "program" below)
  manifest/<suite>/<test>.txt              the parse inputs (see below)
  configs/<suite>.txt                      every configured test name and tsgo's run/skip/fatal decision
  summary.txt, test-output.log             totals; anything the testing package printed (normally just "PASS")
```

`<suite>` is `compiler`, `conformance` or `libs`, or `files` for the source files below the `-files` directory (named
`/.files/<path>`, dump file name with `~` for `/`). A test file with no parse input (skipped test) has no dump files.

### manifest

One line per parse input, in dump order, tab-separated:

```
<file name>\t<ScriptKind>\t<JSX 0|1>\t<Force 0|1>\t<text length in UTF-16 code units>
```

The C# side reads the manifest to know what to parse; text comes from its own test-file splitting (or from
`tsc/testdata/tests/lib` for `/.lib/...`). `validate-names` checks that every unit's UTF-16 length equals the
manifest's (17,268/17,268 identical).

### configs

`<test file name>\t<configured name>\t<status>` where status is `ok`, `skip: <reason>`, `fatal`, `crash: <msg>`, or
`skipped-test` (in `compiler_runner.go`'s `skippedTests`; configured name is then the base name). A `*` configured
name marks a failure before configurations exist.

## Common conventions (all modes)

- Every dump file is **pure ASCII**, lines end in `\n` (LF), no trailing blank line, no BOM.
- Each parse input starts a section with the header line `==== <file name> <ScriptKind> jsx=<0|1> force=<0|1>`.
- **Positions are UTF-16 code-unit offsets** into the file text. Go positions (UTF-8 byte offsets) are converted with
  a byte → UTF-16 table built with `utf8.DecodeRuneInString`: each invalid UTF-8 byte counts as one unit (it is one
  U+FFFD for tsgo and for our Go-compatible decoder in `GoText`), a valid rune counts one unit, or two above U+FFFF.
  Lengths are `utf16(end) - utf16(start)`. Offsets inside a multi-byte sequence (never produced in practice) map to
  the start of the sequence.
- **Numbers** are decimal. Flag sets (NodeFlags, TokenFlags, SymbolFlags) are printed as their unsigned 32-bit
  numeric value, using tsgo's bit assignments (the generated C# enums must use the same values).
- **Kind names** are the Go `ast.Kind` constant names without the `Kind` prefix (`Identifier`, `SourceFile`,
  `JSDocTypeTag`, `EndOfFile`, …); ScriptKind likewise without `ScriptKind` (`TS`, `TSX`, `JS`, `JSX`, `JSON`).
- **Strings** are quoted `"…"`. Printable ASCII 0x20–0x7E is written as is except `"` → `\"` and `\` → `\\`;
  every other code point is written as `\uXXXX` per UTF-16 code unit (uppercase hex; a supplementary code point gives
  two escapes, a lone surrogate one). In Go, a lone surrogate inside a string value is tsgo's CESU-8 sentinel
  (`stringutil.EncodeJSStringRune`) and is printed as that surrogate; any other byte that is not valid UTF-8 is printed
  as `\xHH`. That includes tsgo's internal symbol-name prefix `"\xFE"` (`ast.InternalSymbolNamePrefix`): **the C#
  side must print its own internal-name marker as `\xFE`**. (Known unavoidable difference: string values that contain
  raw invalid UTF-8 from the source file — only `compiler/regexInvalidUtf8WithUnicodeFlag.ts` — are `\xHH` in Go and
  `\uFFFD` for a UTF-16 port.)
- **Messages** are `Diagnostic.Localize(locale.Default)` (English text with arguments substituted).
- A panic while dumping an input writes `!! crash: "<message>"` in every mode for that input (none on the corpus).

## tokens

The raw `Scanner.Scan()` stream — a fresh scanner, `SetText(text)`, `SetLanguageVariant(variant)`, default state
(`skipTrivia = true`, no JSDoc mode, no rescans: JSX text, template continuations and regex literals are *not*
re-scanned as the parser would). One line per token up to and including `EndOfFile`:

```
<Kind> <fullStart> <start> <end> <TokenFlags>[ "<value>"]
```

`fullStart` = `TokenFullStart()` (includes leading trivia), `start` = `TokenStart()`, `end` = `TokenEnd()`.
The value (`TokenValue()`) is printed only for `Identifier`, `PrivateIdentifier`, keywords
(`FirstKeyword..LastKeyword`) and literal/template tokens (`FirstLiteralToken..LastTemplateToken`). Scanner errors
reported while scanning a token follow its line:

```
  ! <code> <start> <length> "<message>"
```

If the scanner fails to reach `EndOfFile` within 4·len(text)+16 tokens, the line `!! runaway scanner` ends the section.

## format

The edits of the `format` package (`tools/oracle/format.go`, `tests/TsSharp.Baselines/Dump/FormatDump.cs`). Not one of
the default modes. For three sets of options (`default`; `opposite`: tabs, CRLF, braces on new lines, semicolons removed,
every other option inverted; `unset`: block indentation, semicolons inserted, everything else unset) it formats the
document, and then formats and computes indentation at positions sampled over the text. Each request is a line
`<options> <request> <position>`, followed by one line per edit in the order they are recorded:

```
default document 0
  <start> <end> "<new text>"
default enter 57
unset indentation 57 4
```

Requests: `document`, `selection` (from the previous sample, and 100 characters from a `{`), `enter`, `span` (a range that
starts and ends anywhere), `semicolon`, `openbrace`, `closebrace`, `indentation` (`GetIndentation`, twice per position:
without and with assumeNewLineBeforeCloseBrace). A panic is the line `!! panic` (its message goes to stderr).

```
python scripts/run_oracle.py --modes format --files DIR --out OUT/go
dotnet run --project tests/TsSharp.Baselines -c Release -- dump --mode format --files DIR --oracle OUT/go --out OUT/cs
python scripts/oracle_diff.py format OUT/cs OUT/go
```

## ast

Preorder walk from the `SourceFile` node, two spaces of indentation per depth:

```
[jsdoc:]<Kind> <pos> <end> <NodeFlags>[ <attributes>]
```

Children of a node, in order: first its JSDoc nodes (`node.JSDoc(file)`, each line prefixed `jsdoc:`; their subtrees
are walked with `ForEachChild` and are not prefixed), then `node.ForEachChild` order. For TS/TSX files the JSDoc call
**triggers lazy JSDoc parsing**, exactly as the checker would. *Reparsed* nodes (JSDoc types/tags turned into real TS
nodes in JS files, `NodeFlags.Reparsed`) are part of the regular `ForEachChild` tree and appear there as ordinary
children (they also appear inside the `jsdoc:` subtree in their original JSDoc form). Node lists are not shown as
separate entries.

Attributes, in this fixed order, each preceded by one space; boolean attributes are printed (as a bare name) only
when true, kind-valued ones as kind names:

| Node | Attributes |
|---|---|
| Identifier, PrivateIdentifier, JSDocText, JSDocLink, JSDocLinkCode, JSDocLinkPlain | `text="…"` (`node.Text()`) |
| literal-like: StringLiteral, NumericLiteral, BigIntLiteral, RegularExpressionLiteral, NoSubstitutionTemplateLiteral, TemplateHead/Middle/Tail, JsxText | `text="…" tokenFlags=N` |
| template literal-like (NoSubstitutionTemplateLiteral, TemplateHead/Middle/Tail) | then `rawText="…" templateFlags=N` |
| PrefixUnaryExpression, PostfixUnaryExpression, TypeOperator | `operator=<Kind>` |
| HeritageClause | `token=<Kind>` |
| ImportAttributes | `token=<Kind>` `multiLine` |
| MetaProperty | `keywordToken=<Kind>` |
| ModuleDeclaration | `keyword=<Kind>` |
| ImportClause | `phaseModifier=<Kind>` (only when not `Unknown`) |
| Block, ArrayLiteralExpression, ObjectLiteralExpression | `multiLine` |
| ExportAssignment | `isExportEquals` |
| ExportSpecifier, ImportSpecifier, ImportEqualsDeclaration, ExportDeclaration | `isTypeOnly` |
| ImportType | `isTypeOf` |
| JsxText | `containsOnlyTriviaWhiteSpaces` |
| JSDocTypeLiteral | `isArrayType` |
| JSDocParameterTag, JSDocPropertyTag | `isBracketed` `isNameFirst` |

NodeFlags are the flags right after parsing (before binding; the binder's changes are in the bind dump).

Example (`conformance/jsdocTypeTag.ts`, a JS file):

```
==== /.src/a.js JS jsx=0 force=0
SourceFile 0 784 65536
  VariableStatement 0 28 2162688
    jsdoc:JSDoc 0 21 4259840
      JSDocTypeTag 4 19 4259840
        Identifier 5 9 4259840 text="type"
        JSDocTypeExpression 10 18 4259840
          TypeReference 11 17 4259840
            Identifier 11 17 4259840 text="String"
    VariableDeclarationList 0 27 65536
      VariableDeclaration 25 27 65536
        Identifier 25 27 65536 text="S"
        TypeReference 11 17 4259848
          Identifier 11 17 4259840 text="String"
```

## parsediag

Three groups per input, always present, in this order: `parse` (`file.Diagnostics()`), `js`
(`file.JSDiagnostics()`, JS-only grammar errors), `jsdoc` (`file.JSDocDiagnostics()`). Captured right after parsing,
before the AST walk (lazy JSDoc parsing of TS files does not record diagnostics).

```
<group> <count>
  <code> <start> <length> <category>[ file="<name>"] "<message>"
    chain <code> <category> "<message>"
      chain <code> <category> "<message>"                     (a chain's own chain, two spaces deeper)
    related <code> <start> <length> <category>[ file="<name>"] "<message>"
      chain ... / related ...                                 (a related diagnostic's own chain/related, deeper)
```

Message chains come first, then related information; each level is indented two spaces more than its parent line.
`category` is `error`, `warning`, `suggestion` or `message`. Positions are in the diagnostic's own file, which is named
with `file=` only when it is not the file of the section.

## bind

`binder.BindSourceFile` on the fresh parse (after the ast walk, so lazy JSDoc has been parsed). Four parts:

1. **Nodes**, preorder over `ForEachChild` (no JSDoc subtrees — the binder does not bind them; reparsed nodes are in the
   tree). A node gets a block only if it has something to report:

   ```
   node <Kind>@<pos>
     flags <before> -> <after>        NodeFlags changed by the binder
     symbol #<id>                     node.Symbol()
     localSymbol #<id>                node.LocalSymbol()
     locals <count>                   node.Locals() of a locals container, in insertion order
       "<name>" #<id>
   ```

2. **Symbols**, in first-reference order. Ids are assigned `#1, #2, …` the first time a symbol is referenced anywhere
   in the dump (node blocks, tables, parent/exportSymbol links); details follow for every referenced symbol, also
   for symbols first referenced while printing other symbols' details:

   ```
   symbol #<id> "<name>" flags=<SymbolFlags>
     decls [<Kind>@<pos>,…]            declarations, in order
     value <Kind>@<pos>                valueDeclaration (if any)
     parent #<id>                      (if any)
     exportSymbol #<id>                (if any)
     members <count>                   symbol table, insertion order (if non-empty)
       "<name>" #<id>
     exports <count>                   (if non-empty)
       "<name>" #<id>
   ```

   Symbol tables iterate in insertion order in tsgo (`ast.SymbolMap`), so the order is significant and must match.
   A table entry whose key differs from the symbol's name is a tsgo "name proxy"; the dump shows the key and the
   target symbol.

3. `bind <count>` followed by the binder diagnostics in the `parsediag` format.

4. **Flow graph** (`flowDumper` in dump.go, `FlowDumper` in DumpWriter.cs):

   ```
   flow <nodes> <flownodes>
     <Kind>@<pos> <flow>[ end=@<id>][ return=@<id>][ fallthrough=@<id>]
   @<id> <FlowFlags> <node> <antecedent>[ [<antecedents>]]
   ```

   The first lines list, in preorder over `ForEachChild` (no JSDoc subtrees, as in part 1), every node with at least
   one non-nil flow field: `<flow>` is `FlowNodeData().FlowNode` (`@<id>`, or `-` if nil), `end=` is
   `BodyData().EndFlowNode`, `return=` the `ReturnFlowNode` of constructors, function declarations / expressions and
   class static blocks, `fallthrough=` `CaseOrDefaultClauseData().FallthroughFlowNode`; those three are written only
   when non-nil. Then one line per flow node, in id order, for every flow node reachable from those fields:

   | field | content |
   |---|---|
   | `<FlowFlags>` | decimal, including the binder's `Referenced` / `Shared` bits |
   | `<node>` | `FlowNode.Node`: `-` if nil; for `SwitchClause` nodes the synthetic `FlowSwitchClauseData` as `<switch statement Kind>@<pos>/<clauseStart>-<clauseEnd>`; for `ReduceLabel` nodes the `FlowReduceLabelData` as `reduce:@<target>[<antecedents>]`; otherwise `<Kind>@<pos>` |
   | `<antecedent>` | `FlowNode.Antecedent`: `@<id>` or `-` |
   | `[<antecedents>]` | `FlowNode.Antecedents` (labels), `[@a,@b,...]` in list order; only written when non-nil |

   **Ids** `@1, @2, …` are assigned the first time a flow node is referenced, reading the dump left to right: the
   node lines first (fields in the order above), then the detail lines, which append newly referenced flow nodes to
   the end; the detail line of `@k` is the k-th. So the numbering depends only on the tree and the graph, never on
   addresses or map order. The binder's single `unreachableFlow` node gets one id like any other. A flow node that no
   node field reaches (e.g. a label only kept in the binder's state) is not dumped.

   ```
   flow 4 1                    // compiler/breakTarget1.ts: `target:\n  break target;`
     LabeledStatement@0 @1
     Identifier@0 @1
     BreakStatement@7 @1
     Identifier@15 @1
   @1 2050 - -                 // Start|Referenced, no node, no antecedent
   ```

   Corpus (2026-12-21): 1,310,926 node lines (1,112,135 of them identifiers) and 196,457 flow nodes, ~36 MB.
   To compare the rest of the bind dump with an older oracle, drop every line from `flow ` up to the next `==== `.

**Name normalization.** Two kinds of internal symbol names embed process-global ids in tsgo (they depend on everything
else the process allocated, so they differ from run to run). In table keys and symbol names they are rewritten:

| tsgo name | dumped as |
|---|---|
| `\xFE#<symbol id>@<description>` (private names, `binder.GetSymbolNameForPrivateIdentifier`; the id is the containing class's symbol id) | `\xFE##<n>@<description>` where `#<n>` is that class symbol's dump id (`#?` if the class symbol is not in the dump) |
| `\xFE"<module>"pattern@<node id>` (pattern ambient module with import attributes; the id is the attributes node's) | `\xFE"<module>"pattern@<Kind>@<pos>` of that node (`?` if not found) |

## parents

The parent-pointer check of the M1 gate (`tools/oracle/parents.go`; C#: `tests/TsSharp.Baselines/Dump/ParentCheck.cs`,
which documents the rule and how it follows from tsgo's parser). Run on the fresh parse after the ast walk, before
bind. The walk visits every node reachable from the SourceFile: first `node.JSDoc(file)` (lazy JSDoc forced), then
`ForEachChild`; reparsed nodes are ordinary `ForEachChild` children. It requires `c.Parent == n` for every child `c`
of `n` and `j.Parent == n` for every JSDoc `j` of `n`, except that the reparsed `JSTypeAliasDeclaration` of a
`@typedef`/`@callback` shares its comment's JSDoc, whose Parent stays the comment's (non-reparsed) host; that JSDoc is
checked from its host, which the walk must reach. A node reached twice is also reported.

```
parents <nodes> <jsdoc> <reparsed> <shared> <violations>
  <reason> <node> parent=<node> expected=<node>              (the first 20 violations)
```

`<nodes>` counts every node walked once (JSDoc nodes included), `<jsdoc>` the JSDoc nodes reached from their host,
`<reparsed>` the nodes with `NodeFlagsReparsed`, `<shared>` the shared `@typedef`/`@callback` JSDoc accepted by the
exception. `<node>` is `<Kind> <pos> <end> <NodeFlags>` or `nil`; `parent=` is the node's actual Parent and
`expected=` the node that reached it. `<reason>`: `child`, `jsdoc`, `twice`, `root` (the SourceFile has a parent),
`unreached-shared-jsdoc` (a shared JSDoc whose host is not in the tree).

Corpus (2026-12-21): 3,506,898 nodes, 43,465 JSDoc, 4,335 reparsed, 292 shared, **1 violation, in tsgo itself**:
`compiler/jsDocAwaitMemberAccessTopLevel.ts` `/.src/repro.js`, `unreached-shared-jsdoc`. parseSourceFileWorker reparses
the statements around a top-level `await` identifier and then rewinds the parser state, which truncates `jsdocInfos`:
the reparsed VariableStatement keeps `HasJSDoc` but has no JSDoc (the ast dump shows none), while the `@typedef` alias
from the first parse still shares a JSDoc whose Parent is the discarded first-parse statement. C#
`dump --mode parents` is identical to the oracle for 13,273/13,273 files; `TsSharp.Baselines check-parents` runs the
same check with a summary and lists this case as a known tsgo violation.

## program

The M3 gate (`tools/oracle/program.go`; C#: `TsSharp.Baselines program`, `tests/TsSharp.Baselines/Dump/ProgramCommand.cs`
with the harness in `tests/TsSharp.Baselines/Harness/ProgramBuilder.cs`). One section per configuration, in the order
of `configs/<suite>.txt` (configurations sorted by name), for the same Program the other modes take their inputs from:

```
==== "<configured name>"\t"<status>"          status as in configs/<suite>.txt; "*" when configurations failed
roots <n>
  "<root file name>"                            ParsedCommandLine.FileNames()
files <n>
  "<file name>"                                 Program.GetSourceFiles(), in program order (libs first)
explain <n>
  "<line>"                                      Program.ExplainFiles(currentDirectory): every file (and package
                                                redirect) with its include reasons and implied-module-format notes
diagnostics <n>
  <code> <start> <length> <category>[ file="<name>"] "<message>"    (parsediag format)
```

The diagnostics are the config-file parsing diagnostics, `GetProgramDiagnostics()` (options, removed options, global
include-processing diagnostics) and, per file in program order, `GetIncludeProcessorDiagnostics(file)`. Only the
header line is written when building the program failed. `-modes program` alone takes ~7 s for the corpus (106 MB).

`TsSharp.Baselines program [--trace] [--emit] [--oracle DIR]` builds the same programs from C#, writes
`artifacts/ours/program/...` and compares with `<oracle>/program` (default `artifacts/oracle-local`); `--trace` compares
the module-resolution traces (harness `TracerForBaselining`) of configurations with `traceResolution` against the
reference `.trace.json` baselines; `--emit` emits JS for configurations without declaration emit and checks every
output against its `//// [name]` section of the reference `.js` baseline.

## Producing the same dumps in C#

The C# side should: read `manifest/<suite>/<test>.txt`; take each file's text from the runner's test-file splitting
(`TestCaseParser` / `CompilerTestLoader` in `tests/TsSharp.Baselines`, which `validate-names` proves identical to
tsgo) or `tsc/testdata/tests/lib`; parse with the given ScriptKind and `{JSX, Force}`; write the same sections; and diff
with `scripts/oracle_diff.py <mode> <ours> artifacts/oracle`. Keep the exact step order: parse → parsediag → ast
walk (which forces lazy JSDoc) → parents → bind.

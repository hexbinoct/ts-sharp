# How it was built

The work log of the port, from the first commit on 2026-12-21, kept for the numbers and the reasons in it. It is not
maintained. What works now and what is open is in [STATUS.md](STATUS.md).

The work was split into *lanes*: parts that do not touch the same files, each on a branch `wip/<name>` that was merged into
`main` once its checks passed. "Gate" is such a check with a number, defined in [PLAN.md](PLAN.md).

### Lane board

| # | Lane | Branch | Helper branch to merge first | State |
|---|------|--------|------------------------------|-------|
| 1 | Scanner + parser (critical path for M1) | `wip/scanner-parser` | `wip/scanner-parser-jsdoc` | merged (2026-12-21) |
| 2 | tsoptions + json + diagnosticwriter | `wip/tsoptions` | — | merged (2026-12-21) |
| 3 | vfs + packagejson + semver + module | `wip/vfs-module` | `wip/vfs-vfsmatch` | merged (2026-12-21) |
| 4 | Printer + sourcemap | `wip/printer` | `wip/printer-utilities` | merged (2026-12-21) |
| 5 | Binder (wave 3, M2) | `wip/binder` | — | merged (2026-12-21) |
| 6 | M1 gate leftovers: parent-pointer check + scan/parse throughput vs tsgo | `wip/m1-gate` | — | merged (parent check 2026-12-21; throughput measured by lane 24, 2026-12-22) |
| 7 | modulespecifiers + symlinks + outputpaths + glob (M3 part) | `wip/modulespecifiers` | — | merged (2026-12-21) |
| 8 | Flow-graph dump (M2 gate): flow nodes in the Go oracle `bind` mode + ours | `wip/flowdump` | — | merged (2026-12-21) |
| 9 | Transformers: framework + tstransforms + inliners + jsxtransforms (M5 part) | `wip/transformers` | — | merged (2026-12-21) |
| 10 | Transformers: estransforms (M5 part) | `wip/estransforms` | — | merged (2026-12-21) |
| 11 | Transformers: moduletransforms (M5 part) | `wip/moduletransforms` | — | merged (2026-12-21) |
| 12 | Checker foundation (M4 start): types, links, mapper, utilities, evaluator, nodebuilder types, pseudochecker + split plan | `wip/checker` | — | merged (2026-12-21) |
| 13A | Checker part A: checker.go 1346-7562, grammarchecks, jsdoc (~8.3k) | `wip/checker-a` | — | merged (2026-12-21) |
| 13B | Checker part B: checker.go 7563-13399, jsx, flow (~9.5k) | `wip/checker-b` | — | merged (2026-12-21) |
| 13C | Checker part C: checker.go 13400-17448, exports, services, emitresolver, emitsupport, symbolaccessibility, printer, nodebuilder(+hover) (~8.5k) | `wip/checker-c` | — | merged (2026-12-21) |
| 13D | Checker part D: checker.go 17449-24436, inference (~8.0k) | `wip/checker-d` | — | merged (2026-12-21) |
| 13E | Checker part E: checker.go 24437-28796, relater (~8.9k) | `wip/checker-e` | — | merged (2026-12-21) |
| 13F | Checker part F: checker.go 28797-end, nodebuilderimpl, nodebuilderscopes, nodecopy, pseudotypenodebuilder (~9.7k) | `wip/checker-f` | — | merged (2026-12-21) |
| 14 | compiler: program construction, file loading, lib resolution, checker pool, emitter (M3 gate) | `wip/compiler` | — | merged (2026-12-21) |
| 15 | Baseline runner: testrunner + harnessutil; `.symbols` / `.types` / `.errors.txt` / `.js` scoreboard (M4 gates) | `wip/testrunner` | — | merged (2026-12-21) |
| 16 | Transformers: declarations (`.d.ts` emit, M5 part) | `wip/declarations` | — | merged (2026-12-21) |
| 17 | contentmapper (+ the ipc/jsonrpc pieces it needs) and tracing: replace the last shims | `wip/contentmapper` | — | merged (2026-12-22) |
| 18 | CLI part 1 (M6): execute + execute/tsc + execute/incremental (.tsbuildinfo) + tsctests harness; `tsc` execute baselines | `wip/cli` | — | merged (2026-12-22) |
| 19 | CLI part 2 (M6): execute/build (`--build`) + watchmanager + fswatch (`--watch`); `tsbuild` execute baselines | `wip/cli-build` | — | merged (2026-12-22) |
| 20 | Test backlog: Go tests earlier lanes left unported (tsoptions, compiler/contentmapper, …) | `wip/test-backlog` | — | merged (2026-12-22) |
| 21 | Localization: diagnostics/loc_generated.go (13 locales, embedded tables, language matcher) | `wip/localization` | — | merged (2026-12-22) |
| 22 | M6 differential run: tssharp vs tsgo 7.1.2 on ≥ 5 open-source projects (diagnostics + emit) | `wip/differential` | — | merged (2026-12-22) |
| 23 | CLI backlog: fswatch kqueue + fanotify backends; unported execute/fswatch Go tests | `wip/cli-backlog` | — | merged (2026-12-22) |
| 24 | M7 performance, phase 1: benchmarks (BENCHMARKS.md) + profiling toward 1.5× tsgo; also M1's scan/parse throughput comparison | `wip/perf` | — | merged (2026-12-22) |
| 24A | M7 phase 2: GC configuration (Server GC, DATAS, gen0 budget) in src/TsSharp.Cli/TsSharp.Cli.csproj | `wip/perf-gc` | — | merged (2026-12-22) |
| 24B | M7 phase 2: checker closures and delegates (findActiveMapper, capturing lambdas in Instantiation/TypeOps/UnionIntersection/Inference/Calls/Contextual/Flow) | `wip/perf-closures` | — | merged (2026-12-22) |
| 24C | M7 phase 2: node builder / declaration-diagnostics path (NodeCopy TrackedSymbolArgs copies, Ast.Visitor allocations, `-b` .d.ts emit) | `wip/perf-nodebuilder` | — | merged (2026-12-22) |
| 24D | M7 phase 2: core data structures (Mapper loop, CacheHashKey comparer, keyBuilder hash, string hash, array-store checks) | `wip/perf-core` | — | merged (2026-12-22) |
| 24E | M7 follow-up: peak memory (RSS) vs tsgo: GC budget under Server GC, retained data per program/builder, `-b` per-project retention | `wip/perf-memory` | — | merged (2026-12-22) |
| 24F | M7 follow-up: parallel `-b` gap (TS6 -b 1.48×): blocked builders vs the .NET thread pool, blocking gen2 pauses | `wip/perf-build` | — | merged (2026-12-23) |
| 25 | M8 design: study ls/lsp/project/api/fourslash and decide per package what is ported faithfully and what is designed for C# (docs/M8.md), lane split | `wip/m8-design` | — | merged (2026-12-23) |
| 26 | M8: `format` package (formatter + its Go tests, `fmtMain` stub) | `wip/format` | — | merged (2026-12-23) |
| 27 | M8 L1: LSP protocol types and codec (`lsproto`), docs/M8.md 3.2 and 5.1 | `wip/m8-l1-protocol` | — | merged (2026-12-23) |
| 28 | M8 L2: foundation of the language service (`lsconv`, rest of `lsutil`, `change`, `ls` basics), docs/M8.md 5.1 | `wip/m8-l2-foundation` | — | merged (2026-12-23) |
| 29 | M8 L3: editor test harness (fourslash transpiler, single-project session, in-process client), docs/M8.md 4 and 5.1 | `wip/m8-l3-harness` | — | merged (2026-12-23) |
| 30 | M8 L7: auto-imports (`ls/autoimport`, `project/dirty`, `project/logging`), then code fixes and organize imports, docs/M8.md 5.1 | `wip/m8-l7-autoimport` | — | merged (2026-12-23) |
| 31 | M8 L4: hover, signature help, definition, inlay hints, symbols, folding, selection, semantic tokens, linked editing, `editorfirst`, docs/M8.md 5.1 | `wip/m8-l4-info` | — | merged (2026-12-23) |
| 32 | M8 L5: references, implementations, rename, highlights, call hierarchy, code lens, file rename, docs/M8.md 5.1 | `wip/m8-l5-references` | — | merged (2026-12-23) |
| 33 | M8 L8: language server (`lsp`, `lspwatcher`, `runLSP`, request threads, latency script), docs/M8.md 3.3, 5.1, 5.2 | `wip/m8-l8-server` | — | merged (2026-12-23) |
| 34 | M8 L6: completions (`completions`, `string_completions`, `jsdoc_snippet`), docs/M8.md 5.1 | `wip/m8-l6-completions` | — | merged (2026-12-23) |
| 35 | M8 L9: project system (`project`, `ata`, `background`), rest of fourslash, docs/M8.md 3 and 5.1 | `wip/m8-l9-project` | — | merged (2026-12-23) |
| 36 | M8 follow-up: p95 of diagnostics after an edit (1.34× tsgo, goal 1.3×), memory while typing (1 GB vs 280 MB), start-up of the larger binary, Go server tests that nothing blocks | `wip/m8-latency` | — | merged (2026-12-23) |
| 37 | M8 L10: API (`api`, `encoder`, `requestfilesystem`, `runAPI`, API sessions of the server), docs/M8.md 5.1 | `wip/m8-l10-api` | — | merged (2026-12-23) |
| 38 | Prepare for going public: README, license and notices, contributing guide, short STATUS (work log to docs/HISTORY.md), current speed numbers | `wip/release` | — | merged (2026-12-24) |

Several sessions may run at once — each claims a different lane. Local paused agents (on the user's PC) must not be
resumed for a lane that is `claimed` by another session.

## After milestone M7 (2026-12-22)

`main` — milestone **M0 done**; **all wave 2 lanes merged** ("ast utilities + astnav", scanner + parser, tsoptions, printer +
sourcemap, vfs + module); **M1 gate met** (throughput vs tsgo: lane 24);
**M2 done**: binder merged, bind oracle incl. flow graph 13,273/13,273. **Checker fully ported** (lane 13; 14/14
end-to-end smoke programs identical to tsgo). **M3 gate met** (lane 14: program dumps 13,171/13,171, traces 163/163,
JS emit 10,665/10,668); declarations emit merged (.js + .d.ts 1,870/1,873). **Scoreboard** (byte-exact vs reference baselines, after lane 17):
errors 99.8 %, js 100.0 %, types 99.9 %, symbols 99.9 %, trace 100 %, jsmap 100 %, sourcemap 100 %, contentmapper 100 %
→ **M4 and M5 gates met**; the 19 configurations left are triaged in docs/KNOWN_DIFFS.md (18 need the language service,
1 invalid UTF-8). No shims remain. **CLI** (lanes 18–19): `tssharp` = tsc incl. --build/--watch; execute baselines 775/775 (tsc, tsbuild, tscWatch,
tsbuildWatch) → **M6 gate met** (execute baselines + lane 22's differential run: 57/57 command lines identical to tsgo on 8
open-source projects). **Performance** (lanes 24–24E, docs/BENCHMARKS.md headline): after phase 2, a full
e2e run on main 2522792 alone on the cloud VM puts every project and mode within 1.5× of tsgo wall time → **M7 met on
the cloud VM** (confirm on the dedicated machines with `scripts/bench.py --fetch`). Parallel: type-fest 1.05–1.13×,
TS6 1.19× (--noEmit) / 1.29× (emit) / 1.48× (-b src, the closest), react-hook-form-tests 1.14–1.22×, yjs/vscode/ky
1.06–1.31×; single-threaded 1.07–1.44× (phase 1 was 2.1–2.4× parallel). Peak RSS is not a gate but is the gap:
1.0–1.1× on type-fest, 1.3–2.1× mid-size, 2.0–3.0× on `-b` builds, mostly Server-GC headroom (lane 24E); closing the
live-heap gap (1.2–1.3×) would need arena-allocated nodes and UTF-8 source text. Clean build (0 warnings),
10,139 tests (10,124 pass, 15 skipped: 12 OS-guarded fswatch tests (kqueue/Windows/root), and the es/module/declarations
corpus diffs, which need ESCORPUS/MODCORPUS/DTSCORPUS). The only stubs left in src/ are M8's (--lsp, --api, the formatter).

Done on main: core / collections / stringutil / jsnum / tspath / GoSort / interner / pooled builders; generated AST
(`ast.json` → Kind, 193 node classes, factory, visitors) + whole `ast` package incl. utilities.go (425/425 funcs) + astnav;
diagnostics (2247 messages) + locale; baseline runner (`validate-names`: naming matches tsgo for 13,213/13,213 cases),
Go oracle, bundled libs; scanner + parser (incl. JSDoc, reparser, regexp checker);
json, diagnosticwriter, tsoptions (command line + tsconfig parsing); printer + sourcemap;
vfs (+ vfsmatch, vfsmock), semver, packagejson, module resolution; binder;
glob, symlinks, outputpaths, modulespecifiers;
transformers framework, tstransforms, inliners, jsxtransforms, estransforms;
evaluator, pseudochecker, nodebuilder types, the whole checker; moduletransforms; compiler (program + emitter); declarations transformer; jsonrpc, ipc, contentmapper, tracing; execute (tsc, incremental, build, watchmanager), fswatch, the tssharp CLI;
localization (13 locales) and the golang.org/x/text language matcher.

## Wave 2 (all merged) and wave 3 lanes

Each lane is a branch on the remote. Lanes 1–4 (sections 1–4 below) are merged; their sections keep what was ported and
the follow-ups left for later lanes. When resuming a lane: check out its branch, merge its helper branch if listed, `git merge main`, finish the next steps, delete any shims in
`src/TsSharp.Compiler/_Shims/<Lane>/` whose real API is on main, then merge into main.

### 1. Scanner + parser → `wip/scanner-parser` — **merged into main 2026-12-21**
- Done: scanner fully ported (Scanner.cs, ScannerUtil.cs, Utilities.cs, regexp checker, UnicodeProperties); parser.go,
  jsdoc.go, reparser.go, utilities.go, references.go, types.go fully ported in `Parser/` (every Go function has a C#
  counterpart; Go's initializeClosures is replaced by SetParentVisitor, marked PERF). Builds with 0 warnings.
  **Oracle: tokens 13,273/13,273, ast 13,272/13,273, parsediag 13,273/13,273**, 0 crashes over 17,561 inputs (the one ast
  difference is the documented regexInvalidUtf8WithUnicodeFlag \x80-vs-\uFFFD case). Dump tool
  `TsSharp.Baselines dump --mode <tokens|ast|parsediag|all>` (default out `artifacts/ours/`).
  Tests: parser_test.go ported (tests/TsSharp.Tests/Parser/ParserTests.cs, 233 cases incl. FuzzParser fixture seeds and
  regression tests for directives/JSDoc window/parser reuse); AstNav TokensTests and all former `NeedsParser` utilities
  tests enabled and passing. BenchmarkDotNet `ParseBenchmarks` (Parse = Go BenchmarkParse, Scan) over
  fixtures.BenchFixtures; only dry-run so far.
- Fixed: SetText no longer loses comment directives across parseJSDocComment's SetText+Rewind (the list now lives
  in ScannerState, as Go's slice header does); putParser `?.Clear()`s the JSDoc scratch lists; parseJSDocComment uses
  `Scanner.SetText(text, length)` (a text window, no substring copy per comment).
- Known bugs: none open.
- Left for the M1 gate (PLAN.md): a **parent-pointer check** over the corpus (not written yet), and **scanner/parser
  throughput benchmarked against tsgo** on a quiet machine (`TSSHARP_REFERENCE=<ref> TsSharp.Benchmarks --filter
  '*ParseBenchmarks*'`, check `scripts/check_boot.py` first). Small enough to be a lane of its own or done by the binder lane.
- Note: tsgo's parser calls ReScanSlashToken() without reportErrors, so regex diagnostics come from the checker; the
  parsediag oracle has none. No oracle mode dumps comment directives; ParserTests covers them.

### 2. Printer + sourcemap → `wip/printer` (helper `wip/printer-utilities` merged in) — **merged into main 2026-12-21**
- Done: namespace `TsSharp.Printing`; all of tsc/internal/printer/*.go ported (printer.go incl. comments, source-map emit,
  name generation, enter/exit node/token; cached `s_emit*` delegates in Printer.Delegates.cs; lineCharacterCache;
  syntheticfile.go), EmitContext, factory, helpers, writers, EmitResolver/EmitHost; sourcemap package (206 tests).
  No NotImplementedException stubs. Builds with 0 warnings. Scanner/ast/sourcemap shims deleted (real scanner on main).
  Fixed on the way: emitClassStaticBlockDeclaration read `node.Body()` (always null for that kind) → `static { }` printed
  as `static;`; now reads the Body field as Go does.
- Tests (tests/TsSharp.Tests/Printer): UtilitiesTests 283/283; NameGeneratorTests 36/36; printer_test.go 638 ported, 638 pass (PartiallyEmittedExpression un-skipped with the
  tstransforms lane); PrinterSourceMapTests 12/12 Go-oracle cases (text + source-map JSON byte-identical;
  generator in tests/fixtures/sourcemaporacle).
- Shims left (APIs not on main): `_Shims/Printer/EvaluatorShims.cs` (evaluator.Result), `NodeBuilderShims.cs`
  (nodebuilder/types.go) — delete when those lanes land.
- Next: emitter-level source-map baselines come with the compiler lane.

### 3. tsoptions + json + diagnosticwriter → `wip/tsoptions` — **merged into main 2026-12-21**
- Done: json (Go json v2 output rules) + options marshalers; diagnosticwriter (67/67 oracle cases byte-exact);
  `scripts/convert_go_tsoptions.py` → Declarations/Options generated files; hand ports of every tsoptions file incl.
  `TsOptions/TsConfigParsing.cs` (full port of tsconfigparsing.go) and resolveContentMapperManifest
  (`TsOptions/ContentMappers.cs`, on the real module resolver; landed with the vfs/module lane); core.StringifyJson
  implemented on the json port. Builds with 0 warnings. Tests ported: commandlineparser_test.go (all),
  tsconfigparsing_test.go (baseline tables via `scripts/convert_go_tsconfig_tests.py`, typeAcquisition, 8 API tests),
  parsinghelpers_test.go (minus the reflective TestMergeCompilerOptions sweep), wildcarddirectories_test.go,
  TestExtensionSiblingKey, the resolveContentMapperManifest / ParseConfigHost authorization tests of
  contentmappers_test.go. Tests use the real vfstest.FromMap (test-side MapFS removed). 241 tsoptions tests, 0 skipped.
  Baselines: tsoptions/commandLineParsing + removedWatchOptions 70/70 byte-exact; config/tsconfigParsing 95/95
  byte-exact. (These reference baselines are LF, not CRLF; compared as raw bytes.)
- Shims left (unowned packages, not on main): `_Shims/TsOptions/ContentMapper.cs` (now also FilterExtensionRewrites, for
  outputpaths). `Glob.cs` / `OutputPaths.cs` deleted with lane 7; Vfs/VfsMatch/Module shims deleted with the vfs/module lane.
- Next: not yet ported tests: compileroptions_test, the rest of contentmappers_test (mapper registration / output
  extensions / rewrites), decls_test, parsedcommandline_test, parsedoptions_test, rawcompileroptions_test,
  showconfig_test, TestGetFileNamesExtensionPriority, TestCustomConditionsNullOverride, the content-mapper /
  extended-config-cache / ParseSrcCompiler tests of tsconfigparsing_test.go, TestMergeCompilerOptions reflective sweep.

### 4. vfs + packagejson + semver + module → `wip/vfs-module` (helper `wip/vfs-vfsmatch` merged in) — **merged into main 2026-12-21**
- Done: vfs (IFS, io/fs subset, Go-exact text decoding, walkdir, iovfs, vfstest, wrapvfs, trackingvfs, cachedvfs, osvfs +
  nativepath, vfsmatch, vfsmock), Bundled WrapFS, semver (778 tests), packagejson (namespace `TsSharp.PackageJsonParsing`,
  all Go tests ported); module: complete port of types/cache/util/staticresolver/resolver.go (resolutionState in
  `Module/Resolver.State.cs`, entrypoints in `Module/Resolver.Entrypoints.cs`), no stubs. Tests: resolver_test.go,
  resolver_internal_test.go, staticresolver_test.go all ported (96 tests, pass; TestResolverSharedData reimplemented as a
  .NET reflection walk). Module lane's contentmapper shim dropped in favour of main's `TsSharp.ContentMapping` shim.
  Builds with 0 warnings.
- Next (other lanes): replace the ContentMapping / Glob / OutputPaths shims when those packages are ported.

### 5. Binder (wave 3, M2) → `wip/binder` — **merged into main 2026-12-21**
- Done: namespace `TsSharp.Binding`; tsc/internal/binder ported in Go order: binder.go (Binder.cs + Binder.Flow.cs),
  nameresolver.go (NameResolver.cs), referenceresolver.go (ReferenceResolver.cs; `NewReferenceResolver`,
  `ReferenceResolverHooks`). No stubs, no DIVERGENCEs (PERF notes: no sync.Pool/arenas; bind diagnostics collected in a
  list and published once at the end). `_Shims/Printer/BinderShims.cs` deleted (printer uses the real
  ReferenceResolver). Dump tool: `--mode bind` (in `all`), mirroring dump.go's bindDumper incl. the dry-run id
  normalization of private-name / pattern-module names and `\xFE` for the internal prefix.
- Oracle: **bind 13,273/13,273 identical**, 0 crashes over 17,561 inputs; tokens/ast/parsediag unchanged.
- Tests: binder_test.go's BenchmarkBind → bench/TsSharp.Benchmarks/BindBenchmarks.cs (run with `--inProcess`; the
  default BenchmarkDotNet toolchain fails on net11 with "GetRuntimeVersion not implemented"); BinderTests.cs (11);
  the 4 binder-dependent NameGeneratorTests un-skipped and passing.
- **M2 gate met** via lane 8 (flow-graph dump): bind incl. flow graph identical for 13,273/13,273 files.

### 8. Flow-graph dump (M2 gate) → `wip/flowdump` — **merged into main 2026-12-21**
- Done: the oracle's `bind` mode (tools/oracle/dump.go `flowDumper`) and `TsSharp.Baselines dump --mode bind`
  (DumpWriter.cs `FlowDumper`) write a fourth part, the flow graph: every node with a flow field (FlowNode,
  EndFlowNode, ReturnFlowNode, FallthroughFlowNode) in preorder, then every reachable flow node (flags incl.
  Referenced/Shared, AST node or switch-clause / reduce-label data, antecedent, antecedent list), ids in
  first-reference order. Format in ORACLE.md "bind" part 4.
- Oracle (regenerated in the main checkout after the merge): **bind incl. flow 13,273/13,273 identical**, 0 crashes over
  17,561 inputs; tokens 13,273, ast 13,272 (known case), parsediag 13,273, parents 13,273. No binder fixes were needed.
  Corpus: 1,310,926 node lines and 196,457 flow nodes; the oracle is now ~622 MB.
- Tests: FlowGraphTests.cs (10: if/else, while break/continue, for continue, try/finally, try/catch/finally end
  flow, switch clauses + fallthrough, labeled break/continue, `&&`, `??`), expected graphs produced by tsgo's binder.
- **M2 gate met** (symbol tables + flow graph + binder diagnostics identical for 100 % of files).
- Any older oracle checkout must be regenerated (`python scripts/build_oracle.py && python scripts/run_oracle.py`):
  without the flow section every bind file differs.

### 6. M1 gate leftovers → `wip/m1-gate`
- **Parent-pointer check: done, merged 2026-12-21.** `TsSharp.Baselines check-parents` (summary + first violations, exit 1
  on any unknown violation) and `dump --mode parents` (per-input dump in the oracle's format); the same check is the Go
  oracle's new `parents` mode (tools/oracle/parents.go, on by default in run_oracle.py). Rule
  (tests/TsSharp.Baselines/Dump/ParentCheck.cs, docs/ORACLE.md "parents"): every ForEachChild child, reparsed nodes
  included, has the visiting node as Parent; every node.JSDoc(file) entry (lazy JSDoc forced) has its host as Parent,
  except the @typedef/@callback alias's shared JSDoc, which keeps the comment's host; a node reached twice is reported.
  Corpus: 17,561 inputs, 3,506,898 nodes (43,465 JSDoc, 4,335 reparsed, 292 shared), **0 violations of our own**; the
  single violation (compiler/jsDocAwaitMemberAccessTopLevel.ts, unreached-shared-jsdoc: the top-level-await reparse
  drops the statement's JSDoc) is tsgo's own, and `dump --mode parents` equals the oracle for 13,273/13,273 files. No
  parser fixes were needed. Tests: ParentCheckTests (rule cases, 12 corpus cases, all parser fixtures).
- **Still open:** scan/parse throughput of `ParseBenchmarks` vs tsgo's BenchmarkParse on a quiet machine (check
  `scripts/check_boot.py` first). When done, PLAN.md's M1 gate is met.

### 7. modulespecifiers + symlinks + outputpaths + glob (M3 part) → `wip/modulespecifiers` — **merged into main 2026-12-21**
- Done: glob (`Glob/`, namespace `TsSharp.Globbing`), symlinks (`Symlinks/`, `TsSharp.Symlinks`), outputpaths
  (`OutputPaths/`, `TsSharp.OutputPathing`: the package has a type OutputPaths), modulespecifiers (`ModuleSpecifiers/`,
  `TsSharp.ModuleSpecifiers`, all of types/compare/preferences/util/specifiers.go; only the Go interface types
  CheckerShape / ModuleSpecifierGenerationHost / SourceFileForSpecifierGeneration, no checker or program code;
  SourceFile implements SourceFileForSpecifierGeneration via a partial in ModuleSpecifiers/). No stubs. Builds with
  0 warnings. Divergences: glob steps UTF-16 units where Go steps bytes (same on ASCII); IsExcludedByRegex compiles
  with .NET NonBacktracking instead of RE2 (rejects lookaround/backrefs like RE2; \d/\w/$ details differ).
- Tests: glob_test.go (39), knownsymlinks_test.go (18; benchmarks in bench/SymlinksBenchmarks.cs),
  outputpaths_test.go (20), specifiers_test.go (28), all passing; plus SpecifiersOracleTests: 302 Go-oracle cases
  (scenarios over paths/rootDirs/node_modules/exports/imports/typesVersions/symlinks/excludes/nodenext/bundler,
  ProcessEntrypointEnding, processEnding, GetPackageNameFromDirectory), generator in tests/fixtures/modulespecifiersoracle.
- Shims: Glob.cs and OutputPaths.cs deleted (ParsedCommandLine uses the real ports); the ContentMapping shim gained
  FilterExtensionRewrites (outputpaths needs it). contentmapper itself stays a shim.
- Next: none for this lane. Later: the compiler/program lane supplies the real ModuleSpecifierGenerationHost and
  CheckerShape; the checker/declaration emitter are the callers. DESIGN.md's layout table still places these under
  Module/ and Compiler/ (each got its own folder, like vfs/module).

### 9. Transformers: framework + tstransforms + inliners + jsxtransforms → `wip/transformers` — **merged into main 2026-12-21**
- Done: namespaces `TsSharp.Transformers` (root), `TsSharp.Transformers.TsTransforms`, `.Inliners`, `.JsxTransforms`
  (folder src/TsSharp.Compiler/Transformers/). Ported in Go function order: transformer.go (Transformer base class;
  Go's embedded struct → concrete transformers derive from it, NewTransformer returns `this`), chain.go
  (TransformOptions, TransformerFactory delegate, Chain), utilities.go, destructuring.go (Flattener), modifiervisitor.go;
  tstransforms: typeeraser, importelision, runtimesyntax, legacydecorators, metadata, typeserializer, utilities;
  inliners/constenum.go; jsxtransforms/jsx.go. No stubs, no DIVERGENCEs, no shims. 0 warnings.
- Tests (tests/TsSharp.Tests/Transformers): typeeraser_test.go ported (75/75); importelision_test.go ported (20 cases,
  skipped with a hard-coded Assert.Skip: need checker.NewChecker + NewEmitResolver); Go-exact emit tests captured by
  running tsgo in a scratch copy of the reference module with the checker's EmitResolver: JsxTransformsTests 110,
  ConstEnumInliningTests 10 (+4 unit), TsTransformsEmitTests 32 (runtimesyntax enums/namespaces/parameter properties/
  destructuring exports, legacy decorators, decorator metadata). FakeEmitResolver supplies the checker answers
  (constant/enum values, type-reference kinds); Resolver is the binder-only ReferenceResolver.
  PrinterTests.PartiallyEmittedExpression un-skipped and passing.
- Next: when the checker lands, un-skip ImportElisionTests (remove the Assert.Skip, port the fakeProgram from
  importelision_test.go) and re-run the transformer emit tests against the real EmitResolver.

### 10. Transformers: estransforms → `wip/estransforms` — **merged into main 2026-12-21**
- Done: namespace `TsSharp.Transformers.EsTransforms` (src/TsSharp.Compiler/Transformers/EsTransforms/), all 17 Go files
  ported in Go function order (async, classfields, classthis, definitions, esdecorator, exponentiation, forawait,
  logicalassignment, namedevaluation, nullishcoalescing, objectrestspread, optionalcatch, optionalchain, taggedtemplate,
  usestrict, using, utilities; 407/407 funcs). Go's embedded `superAccessState` is an abstract class between Transformer
  and async/forawait transformers; `flattenCommaList`'s iter.Seq is a callback. No stubs, no DIVERGENCEs, no shims.
  0 warnings.
- Tests: EsTransformsEmitTests 234 Go-exact cases (ES2015..ESNext, useDefineForClassFields on/off, legacy decorators),
  expected outputs captured from tsgo; generator in tests/fixtures/estransformsoracle (zz_esoracle_test.go.txt, cases.py,
  tocs.py). Pipeline both sides: TypeEraser -> RuntimeSyntax -> [LegacyDecorators] -> GetESTransformer -> [UseStrict];
  binder-only ReferenceResolver, no EmitResolver needed. EsTransformsCorpusDiffTests (skipped unless ESCORPUS names the
  corpus JSON; see corpus.py): reported 34,479 runs over ~3.8k single-file conformance/compiler tests x 9 target/option
  combos, all identical to tsgo (run by the lane; not re-run at merge).
- Known tsgo bug reproduced on purpose: ESNext + useDefineForClassFields:false + decorated class with a `static accessor`
  fails tsgo's debug assertion "Undeclared private name for property declaration" (the port fails the same assertion).
- Next: when the program/emitter lands, wire GetESTransformer + NewUseStrictTransformer into the emitter's transformer
  list, and rerun the emit tests with the checker's EmitResolver as the Resolver (non-isolatedModules path).

### 11. Transformers: moduletransforms → `wip/moduletransforms` — **merged into main 2026-12-21**
- Done: namespace `TsSharp.Transformers.ModuleTransforms` (src/TsSharp.Compiler/Transformers/ModuleTransforms/), all 5 Go
  files ported in Go function order (commonjsmodule, esmodule, externalmoduleinfo, impliedmodule, utilities; 124/124
  funcs). Factories in `ModuleTransformsUtil`. No stubs, no DIVERGENCEs. Shim: contentmapper.RewritesForImport added to
  _Shims/TsOptions/ContentMapper.cs (the checker's NodeBuilderImpl stopgap copy of it can switch to the shim). 0 warnings.
- Tests: ModuleTransformsEmitTests 280 Go-exact cases (CommonJS imports/exports of all shapes, export =/import =,
  export * / * as, default exports, live export updates, dynamic import under all module kinds, import.meta, node16/
  nodenext implied formats incl. createRequire, JS inputs, rewriteRelativeImportExtensions incl. a content-mapper rewrite,
  importHelpers, interplay with JSX/classfields/using/async/enums); expected outputs captured from tsgo; generator in
  tests/fixtures/moduletransformsoracle. FakeEmitResolver over the binder-only ReferenceResolver, mirrored by the
  oracle's fake. ModuleTransformsCorpusDiffTests (skipped unless MODCORPUS is set; see corpus.py): reported 35,669 runs,
  all identical to tsgo (run by the lane; not re-run at merge).
- Next: when the emitter lands (lane 14), wire getModuleTransformer into the emitter's transformer list and rerun the
  emit tests with the checker's EmitResolver (import elision on, non-isolatedModules path).

### 12. Checker foundation (M4 start) → `wip/checker` — **merged into main 2026-12-21**
- Done: evaluator (Evaluator/, TsSharp.Evaluation), nodebuilder types (NodeBuilder/), pseudochecker (PseudoChecker/,
  TsSharp.PseudoChecking); printer shims EvaluatorShims/NodeBuilderShims deleted. Checker/ (TsSharp.Checking): types.go,
  links.go, mapper.go, clearablemap.go, utilities.go, stringer_generated.go, symboltracker.go, tracer.go, checker.go
  1-1345 (Checker struct, CheckerUtil.NewChecker, intrinsic types, global type resolvers) and 17903-18188 (cache keys),
  all declarations/enums/constants/package variables of every checker file. Core/Xxh3.cs (bit-identical to zeebo/xxh3),
  Core/Arena.cs. Tracing shimmed in _Shims/Checker/Tracing.cs (TsSharp.EventTracing).
- Split plan: docs/CHECKER.md + scripts/checker_split.txt + scripts/checker_manifest.json (3,014 functions with their
  C# declarations, generated by tools/checkerplan); Checker.Stubs.cs (2,554 stubs) regenerated by
  scripts/checker_stubs.py (--status / --check).
- Tests: Xxh3Tests (35), Checker/TypesTests (34 + 10 skipped until part E). 0 warnings.
- Next: none for lane 12; lane 13 parts A-F per docs/CHECKER.md.

### 13. Checker transcription (lane 13) → `wip/checker-<a..f>`
- Six parallel parts per docs/CHECKER.md (rules, contract, file tables). Each part adds only its own files, re-runs
  scripts/checker_stubs.py, builds with 0 warnings, and reaches 0 left in `--status`. Merge order (any compiles):
  E, D, F, A, B, C; resolve Checker.Stubs.cs conflicts by regenerating it. The last part to land un-skips
  ImportElisionTests (20) and the skipped TypesTests. Nothing runs end to end until all six parts are on main.
- Part E merged 2026-12-21 (461/461 functions: Checker.TypeNodes.cs, Checker.UnionIntersection.cs, Relater.Checker.cs,
  Relater.cs, Relater.Checker.Fixups.cs). 3 TypesTests un-skipped; the 7 still skipped name the C/D functions they need.
  Manifest follow-ups in docs/CHECKER.md "Manifest follow-ups".
- Part D merged 2026-12-21 (412/412: Checker.TypeOfSymbol.cs, Checker.Members.cs, Checker.Instantiation.cs, Inference.cs;
  no fixups). 3 more TypesTests un-skipped; the 4 still skipped wait on part C's newSymbol/newSymbolEx. PERF-only
  departures: per-layout base-index lists, signature-list array reuse/copies, span-based isDeeplyNestedType.
- Part F merged 2026-12-21 (377/377: Checker.TypeOps.cs, Checker.Contextual.cs, NodeBuilderImpl.cs, NodeBuilderImpl2.cs,
  NodeBuilderScopes.cs, NodeCopy.cs, PseudoTypeNodeBuilder.cs + two Fixups files: interface declarations,
  CompositeSymbolIdentity value equality, a stopgap port of contentmapper.RewritesForImport). See CHECKER.md follow-ups.
- Part A merged 2026-12-21 (335/335: Checker.Program.cs, Checker.Statements.cs, Checker.Declarations.cs,
  GrammarChecks.cs, JSDoc.cs; no fixups). Go maps iterated in insertion order where Go's order is random and the
  diagnostics are sorted afterwards; `foreach` over possibly-nil Go slices uses `?? []`.
- Part B merged 2026-12-21 (428/428: Checker.Expressions.cs, Checker.Calls.cs, Checker.Expressions2.cs, Flow.cs, Jsx.cs;
  no fixups). Local workarounds: resolveCall re-copies candidatesOutArray after chooseOverload (Go shares the slice);
  null-vs-"" JSX namespace strings tested with IsNullOrEmpty (foundation could initialise them to "").
- Part C merged 2026-12-21 (541/541: Checker.Symbols.cs, Checker.Modules.cs, Exports.cs, EmitSupport.cs, EmitResolver.cs,
  SymbolAccessibility.cs, Printer.cs, NodeBuilder.cs, NodeBuilderHover.cs, Services.cs + Fixups for GetAmbientModules'
  sync.Once and `EmitResolver : TsSharp.Printing.EmitResolver`). **All 3,014 checker functions are ported; Checker.Stubs.cs
  is empty.** ImportElisionTests (20) and all TypesTests (48) run and pass. **First end-to-end run:**
  tests/TsSharp.Tests/Checker/CheckerSmokeTests.cs — 14 programs (incl. one over lib.es5.d.ts: classes, generics,
  narrowing, modules, export *, enums/namespaces, overloads, merging, error chains, mapped/conditional types,
  inference) print every diagnostic and the type/symbol of every identifier; **14/14 identical to tsgo** (expected
  output regenerated from tsgo at merge and byte-identical; harness tests/fixtures/checkersmoke/smoke_scratch_test.go.txt
  via `go test -overlay`). Fixes made while getting there: ~68 loops over possibly-nil Go slices got `?? []`
  (across the parts' files), and a nil-map-key store in visitAndTransformType is skipped.
- Manifest follow-up (part C): `hasVisibleDeclarations` / `IsAnySymbolAccessible` return a nullable pointer in Go; the
  manifest's non-nullable struct loses "no conclusion", so part C calls `_nullable` variants. Fix in the manifest.
  `SymbolAccessibilityResult` string fields are null where Go has "" (the declarations transformer must treat them alike).
- After lane 13: the `compiler` package (program construction; M3 gate: program file lists vs the oracle,
  module-resolution `.trace.json` baselines) and the `.symbols` / `.types` / `.errors.txt` baseline runner (M4 gates).

### 14. compiler → `wip/compiler` — **merged into main 2026-12-21; M3 gate met**
- Done: tsc/internal/compiler ported to `TsSharp.Compiling` (src/TsSharp.Compiler/Compiler/: Host, EmitHost, FileInclude,
  IncludeProcessor, ProcessingDiagnostic, FileLoader, FilesParser, ProjectReference{DtsFakingHost,FileMapper,Parser},
  CheckerPool, Program{,.Verify,.Emit}, Emitter); 369/370 Go funcs (putParseTaskData = sync.Pool, not needed). Emitter
  wires the transformer list as Go (metadata, type eraser, import elision, runtime syntax, legacy decorators, JSX,
  GetESTransformer, use strict, getModuleTransformer, const-enum inlining). spanmap virtual→original lookups + Validate.
  0 warnings.
- Shims: _Shims/Compiler/Declarations.cs (declarations transformer API, names = wip/declarations; delete when lane 16
  lands, then un-skip CheckerPoolTests.TestEmitStopsWritingOnCancellation); _Shims/Compiler/ContentMapperHost.cs
  (contentmapper Project/transform/error types; the process host is not ported; MarshalDeclaredOptions DIVERGENCE:
  only target/jsx/module/moduleResolution, identity hashing only).
- Tests: ProgramTests (program_test.go minus TestProgramSharedData), CheckerPoolTests (checkerpool_test.go, emit
  cancellation, a CommonJS emit case captured from tsgo); 30 tests, 1 skipped.
- **M3 gate** (re-run at merge on the regenerated shared oracle): oracle `program` mode (tools/oracle/program.go;
  docs/ORACLE.md "program"; now in run_oracle.py's default modes) vs `TsSharp.Baselines program --oracle artifacts/oracle`:
  **13,171/13,171 identical** (roots, files, ExplainFiles, program diagnostics). `--trace`: **163/163** configurations'
  module-resolution traces identical to the reference .trace.json. `--emit`: JS emit matches the reference .js baselines
  for **10,665/10,668** configurations without declaration emit (the other 3 are harness artifacts: 2 noEmitOnError
  noCheck sections, 1 checkorder=editorfirst).
- Fixes in the checker found by emit: PackageId.Name null-vs-"" (errorOnImplicitAnyModule, getPackagesMap), nil type
  mapper source lists, nil resolution maps in getPackagesMap. TsOptions ParsedCommandLine implements
  IResolvedProjectReference.
- Next: lane 15 builds on tests/TsSharp.Baselines/Harness/ProgramBuilder.cs. Tracing (Push) is still a shim; the
  contentmapper host is not ported.

### 15. Baseline runner → `wip/testrunner` — **merged into main 2026-12-21**
- Done: tsc/internal/testrunner + testutil/harnessutil + testutil/tsbaseline ported into tests/TsSharp.Baselines:
  Harness/Compilation.cs (CompileFiles/CompileFilesEx/compileFilesWithHost: pre-emit program, emit, post-emit
  program, pre/post count check; check orders default/reverse/isolated/typesfirst; emitInOrder; OutputRecorderFS;
  CompilationResult), Harness/SourceMapRecorder.cs, TsBaseline/ (error, type/symbol, JS emit incl. .d.ts,
  DtsFileErrors and the noCheck re-run diff, source map, source map record, module resolution; patience DiffText).
  `run` uses CompilerBaselineProducer (`--producer null` keeps the old one): per-slot crash isolation, 256 MB-stack
  worker threads, per-file `--timeout` (default 120 s), per-slot outcomes in artifacts/baselines/results.tsv,
  scoreboard "Approx." column and crash-cause table. Full corpus ~3 min on 3 threads.
- **Scoreboard (re-run at merge; pass with reference): errors 99.6 %, js 99.8 %, jsmap 98.7 %, sourcemap 98.8 %,
  types 99.6 %, symbols 99.6 %, trace 100 %, contentmapper 0 %.** Comparison is byte-exact against the reference files.
  Program gate re-run in full after the ProgramBuilder refactor: still 13,171/13,171, traces 163/163.
- **All 64 failing configurations are triaged in docs/KNOWN_DIFFS.md**: 45 content mapper (lane 17), 18
  `checkorder=editorfirst` (needs the language service, M8), 1 invalid UTF-8 (inherent). Nothing else fails.
- Fix found by the runner: printer escapeStringWorker escapes the internal symbol name prefix (U+FFFE, Go's "\xFE")
  as \uFFFD like Go (side effect: a genuine U+FFFE in source also prints as \uFFFD; see KNOWN_DIFFS.md).
- Next: re-run after lane 17 (content mapper) — that should lift jsmap/sourcemap over M5's 99 %.

### 16. Transformers: declarations → `wip/declarations` — **merged into main 2026-12-21**
- Done: namespace `TsSharp.Transformers.Declarations` (src/TsSharp.Compiler/Transformers/Declarations/): all 5 Go files
  ported in Go function order (diagnostics, supplementalreferences, tracker, transform [Transform.cs +
  Transform.TopLevel.cs], util; 188/188 funcs). No stubs, no DIVERGENCEs, no shims. `_Shims/Compiler/Declarations.cs`
  deleted: the emitter calls the real transformer. SymbolAccessibilityResult null strings are treated as Go's "".
- Tests: DeclarationsEmitTests 143 Go-exact cases (real checker + EmitResolver on both sides; .d.ts text, declaration and
  checker diagnostics) across functions, inferred types, classes, interfaces, aliases, enums, namespaces, exports,
  import elision, import types, "cannot be named"/TS4094 diagnostics, JS + JSDoc, isolatedDeclarations, stripInternal,
  triple-slash references, rewriteRelativeImportExtensions; harness in tests/fixtures/dtsoracle (go test -overlay).
  DeclarationsCorpusDiffTests (skipped unless DTSCORPUS): reported 1390/1392 identical + 2 matched tsgo assertion
  failures (not re-run at merge). **`TsSharp.Baselines program --dts` (re-run at merge): .js + .d.ts emit identical to
  the reference .js baselines for 1,865/1,873 configurations with declaration emit** (5 content-mapper tests, 2
  checkorder variants, 1 with no output). CheckerPoolTests.TestEmitStopsWritingOnCancellation un-skipped.
- Fixes found by these tests: nil-slice loops in PseudoTypeNodeBuilder, NodeBuilderImpl2.addPropertyToElementList,
  Checker.Declarations (getSuggestedSymbolForNonexistentClassMember, checkInheritedPropertiesAreIdentical), Mapper;
  Diagnostic.AddRelatedInfo copies a shared related-info list before appending (Go slice-value semantics; fixed
  duplicated related info on overload errors).
- Next: SupplementalReferencesTransformer and the content-mapper tests need the contentmapper package (lane 17).

### 17. contentmapper + tracing → `wip/contentmapper` — **merged into main 2026-12-22; `_Shims/` is gone**
- Done: jsonrpc (JsonRpc/, TsSharp.JsonRpc), ipc (Ipc/, TsSharp.Ipc: SyncConn, AsyncConn, JSONRPCProtocol, timing,
  Unix-socket / named-pipe / stdio transports), contentmapper (ContentMapper/, TsSharp.ContentMapping: contentmapper.go,
  filematcher.go, host.go, hostimpl.go = the mapper process host, transform.go, protocol_generated.go hand-ported), tracing
  (Tracing/, TsSharp.EventTracing). All Go functions ported; no stubs. Shims deleted: _Shims/TsOptions/ContentMapper.cs,
  _Shims/Compiler/ContentMapperHost.cs (MarshalDeclaredOptions DIVERGENCE removed), _Shims/Checker/Tracing.cs, and the
  checker's rewritesForImport stopgap — **no shims and no NotImplementedException remain in src/TsSharp.Compiler**.
  Go helpers: Core/GoErrors.cs, Core/GoIo.cs (io/bufio/net.Pipe, streams, goroutines), Context.WithCancel/WithTimeout/
  AfterFunc, JsonValue + Decoder.ReadValue + typed JSON readers, Xxh3.Hash64. spanmap: tuple (un)marshalling,
  original-to-virtual and ForFeature lookups. Mapper positions (UTF-8 or UTF-16) normalize to our UTF-16 positions.
  Protocol `Diagnostic` is `ProtocolDiagnostic` (name clash with ast.Diagnostic).
- Tests: jsonrpc 7 (new), ipc 19 (the Windows pipe-permission test is not ported), contentmapper 61, tracing 4,
  spanmap_test 50, xxh3 Hash64 25 vectors from Go, contentmappertest TestOutOfProcess (over OS pipes, mapper on a
  thread). testutil/contentmappertest ported to tests/TsSharp.Baselines/TestUtil/ContentMapperTest.
- Runner: CompileFilesEx serves content mappers in-process when runExternalCode is set (as Go's harness);
  DoContentMapperBaseline ported; diagnosticwriter resolve maps content-mapped ranges.
- **Re-run at merge: scoreboard contentmapper 45/45, errors 99.8 %, js 100.0 %, jsmap 100 %, sourcemap 100 %,
  types/symbols 99.9 %, trace 100 % → M5 gate met.** program --dts 1,870/1,873, program dumps 13,171/13,171, traces
  163/163. 19 configurations left (KNOWN_DIFFS.md: 18 editorfirst, 1 invalid UTF-8).
- Next: compiler/contentmapper_test.go and the rest of tsoptions contentmappers_test.go (lane 20); a real process
  spawner for the CLI (cmd/tsc osSys.Spawn) and --generateTrace wiring (execute/tsc.go) for lane 18/19.

### 20. Test backlog → `wip/test-backlog` — **merged into main 2026-12-22**
- Ported (tests/TsSharp.Tests): tsoptions compileroptions_test, decls_test, parsedcommandline_test, parsedoptions_test,
  rawcompileroptions_test, showconfig_test, the rest of contentmappers_test and tsconfigparsing_test,
  TestGetFileNamesExtensionPriority (examples + the 3000-case differential on a port of Go's math/rand/v2 PCG,
  TestUtil/GoRand.cs), TestCustomConditionsNullOverride, the TestMergeCompilerOptions sweep; compiler/contentmapper_test
  (259 cases) and TestProgramSharedData; ast/deepclone_test, checker/checker_test, checker/tracer_test, collections
  WithSizeHint/UnmarshalJSON, core/arena_test, diagnostics TestLocaleFiles (handback format) and
  TestLocaleFilesIgnoreStaleDiagnostics. Go reflection reimplemented in TestUtil/GoReflect.cs; testutil.CheckDataOnly is
  TestUtil/DataOnly.cs. 7680 → 9182 tests (5 skipped, as before).
- Not ported (no C# counterpart): TestArenaBoundsSingleValueRetention (Go chunk retention), checker
  TestCompact{StructuredType,Signature}Layout (unsafe.Sizeof), jsnum Fuzz{String,FromString}JS (fuzz-only, Node.js),
  diagnostics TestGenerateLocalizations / TestLocalize_Localized (need loc_generated.go). Every other *_test.go of the
  ported packages has a C# counterpart.
- Fixes found: JsonUtil.MarshalValue marshals PluginImport; HandleOptionConfigDirTemplateSubstitution accepts a nil
  unresolvedPaths (generator script fixed); FileMatcher methods accept a nil matcher; CoreUtil.OrElse treats "" as the
  zero string; ParsedCommandLine lazy getters no longer allocate per call; vfstest.FromMap accepts a nil map.
- Re-run at merge: scoreboard unchanged (19 known configurations), tsc 258/259, program dumps 13,171/13,171,
  traces 163/163.

### 18. CLI part 1 (M6) → `wip/cli` — **merged into main 2026-12-22**
- Done: tsc/internal/execute (tsc.go; watcher.go stubbed for lane 19), execute/tsc (all 7 files) and
  execute/incremental (all 11 files: .tsbuildinfo read/write with hand-written Go-exact JSON, snapshots, affected
  files, signatures, emit handling) in src/TsSharp.Compiler/Execute/ (namespaces TsSharp.Execute, .Tsc, .Incremental).
  Content mapper host and --generateTrace wired to lane 17's packages. src/TsSharp.Cli = cmd/tsc (`tssharp`: signals,
  256 MB-stack main thread, osSys incl. Spawn/childProcess); NativeAOT publish works. --build/--watch fail clearly
  ("error: not implemented: port: …", exit 5).
- Tests: tsctests harness ported (runner, sys, fs, readablebuildinfo, fsbaselineutil differ) in
  tests/TsSharp.Baselines/Tsc; inputs dumped from tsgo by tests/fixtures/tsccases (go test -overlay; 775 cases incl.
  tsbuild/watch). **`TsSharp.Baselines tsc` (re-run at merge): 258/259 applicable tsc baselines (99.6 %)**; 108
  skipped (they run tsc --build: lane 19); locale.js needs loc_generated.go (KNOWN_DIFFS). Unit tests:
  extendedconfigcache, affectedfileshandler_internal, external_diagnostic, programtosnapshot, buildinfo_path (part).
  CLI smoke vs tsgo (by the lane) identical for --version/--help/--all/--init/--showConfig/--listFiles/--explainFiles/
  --listEmittedFiles/--pretty/--composite/--incremental (x3, same .tsbuildinfo)/--noEmitOnError.
- Fixes: ParallelWorkGroup.RunAndWait runs still-queued work on the waiting thread (thread-pool starvation: tsc
  --incremental 45 s → 0.2 s; scoreboard run 2:55 → 2:28 at merge, results unchanged); diagnostic args and JSON
  strings map U+FFFE (Go's \xFE) to U+FFFD.
- Stubs for lane 19: Execute/Build/Orchestrator.cs (NewOrchestrator, Start), Execute/Watcher.cs (createWatcher, start,
  DoCycle); TscRunner throws on watch results; MockWatchBackend not ported. Also stubbed: fmtMain (format, M8),
  --lsp/--api (M8); --pprofDir is a no-op (DIVERGENCE).
- Next: port tsc/emit_test.go, buildinfo_contentmapper_test, the rest of buildinfo_path_test.

### 19. CLI part 2 (M6) → `wip/cli-build` — **merged into main 2026-12-22**
- Done: execute/build (all 6 files: orchestrator, buildtask, host, compilerHost, parseCache, uptodatestatus) in
  Execute/Build; execute/watchmanager (Execute/WatchManager, namespace TsSharp.Execute.WatchManaging); execute/watcher.go
  (Execute/Watcher.cs); fswatch core (watcher, event, debounce, pathcompare, pathkey, canonicalize, walkdir) plus the
  inotify (Linux), ReadDirectoryChangesW (Windows) and FSEvents (macOS, CoreFoundation/CoreServices P/Invoke) backends in
  FsWatch/. Harness: mock watch backend, watch edit stepping, FSDiffer.ChangedPaths, TestSys file helpers.
- **Execute baselines (re-run at merge): 774/775** — tsc 366/367 (locale.js: fixed by lane 21 → 367/367), tsbuild
  301/301, tscWatch 42/42, tsbuildWatch 65/65 → **M6's execute-baseline gate met**. Unit tests ported: build
  graph/clean/buildtask(+contentmapper), watchmanager_test, watch_shallow_test, watcher_race_test,
  contentmapper_watch_test, the tscbuild cancellation tests, fswatch eventlist_test + a subset of watcher_test.
  Scoreboard unchanged at merge.
- CLI smoke vs tsgo 7.1.2 (by the lane; 2-project solution): --build, --verbose, up-to-date, --dry, edit, --clean,
  --force, type errors, -b -w and -w -p with one edit + SIGINT: identical output, exit codes and files (incl.
  .tsbuildinfo), JIT and NativeAOT. Re-checked at merge: `tssharp -b --verbose` builds core then app, second run up to
  date. **The Windows and macOS watcher backends have not been run** (cloud session is Linux).
- Fixes: incremental collectSemanticDiagnosticsOfAffectedFiles (null file list); CLI restores SIGINT's default
  disposition (Go's signal.Notify re-enables an inherited SIG_IGN); the watch loop flushes the CLI's buffered stdout;
  TestSys env lookup with no env.
- Stubs: fswatch kqueue.go and fanotify_linux.go (Default() never picks them; inotify is tsgo's own fallback).
  Also fmtMain (format) and --lsp/--api (M8). Divergences: KNOWN_DIFFS "File watching".
- Next: run tssharp --watch / -b -w on macOS and Windows; port kqueue/fanotify and the rest of fswatch's
  watcher_test.go.

### 22. M6 differential run → `wip/differential` — **merged into main 2026-12-22; M6 gate met**
- Done: scripts/differential.py reproduces the run from scratch (builds tsgo from external/TypeScript and tssharp
  NativeAOT, clones 8 projects at pinned commits, installs deps with --ignore-scripts, runs both compilers on the same
  commands in identical fresh trees, compares exit code, --pretty false and --pretty output, every file incl.
  .tsbuildinfo byte for byte, --extendedDiagnostics counts; --timing N). Projects: TypeScript v6.0.3 (13 references,
  -b), vscode-languageserver-node (CJS monorepo), ky (strict ESM), zustand (React), react-hook-form (classic JSX, + its
  tests), type-fest (.d.ts-heavy), yjs (JS + checkJs), class-validator (decorators); TS7-removed options run as checked
  in and as minimal "-ts7" tsconfig patches. **57/57 command lines identical → M6's differential gate met.**
  Re-run from scratch at merge for typescript6, ky and zustand: 22/22 identical. Details: docs/DIFFERENTIAL.md.
- Fixes (all UTF-8 vs UTF-16): checker-pool file weights use the UTF-8 length; .tsbuildinfo diagnostic positions and
  signature diagnostic text use UTF-8 offsets (converted via PositionMap); checker trace events record UTF-8 offsets.
  Tests: CheckerPoolTests.TestCheckerAssociationWeighsUtf8Length, Utf8OffsetTests (3). Scoreboard and execute
  baselines (775/775) unchanged at merge.
- **Timings (first M7 data; shared 4-core VM, best of 3 cold runs, NativeAOT): 2.2–2.8× tsgo on projects with real
  checker work** (TypeScript 6 `-b src` 1.96 s vs 5.49 s; type-fest --noEmit 19.6 s vs 51.6 s), parity on tiny ones.
- Not compared: vscode-languageserver-node's parallel -b (tsgo itself is nondeterministic there; --builders 1 used),
  --watch, timings/memory/trace contents.

### 24. M7 performance, phase 1 → `wip/perf` — **merged into main 2026-12-22**
- Done: scripts/bench.py (one command: builds tsgo + tssharp NativeAOT; micro = go test -bench Scan/Parse/Bind
  (scan via -overlay) vs BenchmarkDotNet --inProcess on tsgo's BenchFixtures; end to end = 6 differential projects,
  --noEmit and emit, cold copies, median of 5, parallel and --singleThreaded, wall/CPU/peak RSS + separate
  --extendedDiagnostics phase runs; --fetch, Linux/macOS/Windows), scripts/bench_ab.py, scripts/perf_summary.py,
  tools/traceana. Results, profile and phase-2 plan: docs/BENCHMARKS.md (shared cloud VM numbers).
- **M1 gate met**: scan 0.4-0.6× tsgo's time, parse 0.8-1.2×, bind 0.5-1.3× (checker.ts parse 1.22×, bind 1.28×).
- **M7 gate not met**: 2.1-2.4× tsgo wall in the default parallel mode (type-fest 54.6 s vs 26.0 s, TS6
  -p src/compiler --noEmit 3.55 vs 1.51 s), 1.5-1.9× single-threaded; the gap is in the checker (86-100 % of the
  extra time). GC is ~34 % of CPU and Workstation GC stops all 4 checkers; a Server GC build measures 1.25-1.35× on
  type-fest, react-hook-form-tests and TS6 full emit (TS6 --noEmit / -b still 1.7×; +0.1 s start-up with DATAS).
  Capturing lambdas are 20-31 % of the bytes allocated (findActiveMapper alone 1.68 GB on type-fest).
- Settings: IlcInstructionSet only for x64 (arm64 publish works); OptimizationPreference=Speed within noise, not
  adopted; GC mode left for lane 24A. Tests 10120 pass, baselines 775/775.
- Re-checked at merge: both binaries rebuilt from scratch by bench.py; react-hook-form-tests --noEmit 2.26× parallel /
  1.76× single (agent: 2.39× / 1.66×), ky at parity; `IlcInstructionSet` = x86-64-v3 for linux-x64, empty for osx-arm64.
- Open: in `-b` mode the summed "Total time" of --extendedDiagnostics is much larger for tssharp (9.4 s vs 3.2 s on
  vscode-languageserver-node); reporting only, not investigated.

### 24A–D. M7 phase 2 (see docs/BENCHMARKS.md, "Proposed phase-2 lanes")
- **24A GC configuration** (`wip/perf-gc`, src/TsSharp.Cli/TsSharp.Cli.csproj): Server GC; decide DATAS and the gen0
  budget by measurement (bench.py / bench_ab.py), without regressing small projects' start-up or RSS badly. First:
  B–D measure against its binary. Expect −30 to −45 % parallel wall time.
- **24B checker closures and delegates** (`wip/perf-closures`): Checker.Instantiation.cs (findActiveMapper),
  Checker.TypeOps.cs, Checker.UnionIntersection.cs, Inference.cs, Checker.Calls.cs, Checker.Contextual.cs, Flow.cs,
  allocation-free Core helper overloads. Expect −20–30 % bytes, −10–15 % CPU.
- **24C node builder / declaration diagnostics** (`wip/perf-nodebuilder`): NodeCopy*.cs, NodeBuilder*.cs,
  SymbolTracker.cs, Transformers/Declarations/, Ast/Visitor*.cs. Expect −5–10 % on TS6.
- **24D core data structures** (`wip/perf-core`): Mapper.cs, Checker.Keys.cs, ClearableMap.cs, Relater.Types.cs,
  Ast/Symbol.cs, Core/LinkStore*.cs. Expect −6–10 % CPU on type-fest.
- Every lane keeps output identical: unit tests, execute baselines 775/775, the scoreboard, and spot differential runs.
  Compare CPU time and allocated bytes when two lanes share the machine; wall time only on an idle one.

### 24F. Parallel `-b` → `wip/perf-build` (merged 2026-12-23)
- Result: every project and mode 0.72-1.16× tsgo wall time on the cloud VM (`-b` of TS6 1.48× → 0.92×), at the price of memory
  on `-b` (TS6 1.35 GB, tsgo 0.4 GB). Numbers, causes and what was tried: docs/BENCHMARKS.md, headline and "Lane 24F".
- `ReadyScheduler`: a project starts when its upstreams are done (Go blocks builders; a blocked pool thread costs a core).
- `BatchHeap`: no collection before min(memory / 8, 2 GB) is allocated, 2 MB pages on Linux. CLI only, not in watch mode.
- Pool threads have 256 MB stacks: `binderBinaryExpressionStress.ts` crashed with 1.5 MB, the default on Windows.
- To check on the Mac and the Windows box: `scripts/bench.py`, and that file from TypeScript's tests on Windows.

### 25-26. M8 language service (open)
- Behaviour is gated by tsgo's own tests: ~4,400 fourslash tests, testdata/baselines/reference/{fourslash,lsp,project,api}.
- Design: **docs/M8.md** (lane 25). Lanes L1-L10 are defined there (5.1); L1 = board row 27, L2 next (needs L1 + 26).
- Formatter (`internal/format`, lane 26): `src/TsSharp.Compiler/Format`, the `lsutil` helpers it needs in
  `LanguageService/LsUtil`; `fmtMain` works. Checked against Go with the oracle mode `format` (docs/ORACLE.md; three option
  sets; document, selection, enter, span, semicolon, braces, indentation): 13,982/13,982 files identical. `checker.ts`: about
  0.2 s, Go 0.4 s (single runs, different harnesses). Left for L2: conversion to and from LSP format options.
- L1, LSP protocol (lane 27): `Lsp/LsProto` has all protocol types (403 structures, 47 enumerations, 97 unions, 81 requests,
  23 notifications), generated from the patched meta-model (`scripts/sync_lsp_model.py`, `TsSharp.Generators lsproto`), with
  a reflection-free UTF-8 codec. Compared with Go on 1.07 million samples (`scripts/lsp_codec_diff.py`): same bytes or same
  error message except 25, all of three explained kinds (M8.md 3.2). Completion list of 1,437 items: write 0.23-0.30 ms,
  read 0.92-1.28 ms (Go: 1.5-1.6 and 3.9-4.0).
- L2, foundation (lane 28): `src/TsSharp.Compiler/LanguageService` has lsconv, lsutil, change and the basic files of ls.
  Compared with the Go code: ls helpers and diagnostics on 1,114 test files (327,687 lines),
  about 100,400 change tracker operations, the organize-imports comparers and diacritics: no differences.
- Go's case tables (`GoUnicodeCase.Generated.cs`) are now those of Go 1.27 (Unicode 17), which tsgo 7.1.2 is built with.
- L3, test harness (lane 29): `scripts/gen_fourslash_tests.py` translates upstream's 4,651 fourslash tests to C# (not committed,
  needs Go), and `dotnet run --project tests/TsSharp.Fourslash -c Release` runs them in process, through the JSON codec, with a
  scoreboard per feature. 436 of 4,243 live tests pass, none fails, 3,807 wait for features that are not ported: formatting
  244 of 249, no-crash 46 of 46, diagnostics 121 of 234. A feature adds a file in `src/TsSharp.Compiler/Lsp/Handlers`, and its
  tests turn on (docs/M8.md 4.4).
- L7, imports and fixes (lane 30): `Project/Dirty`, `Project/Logging`, `LanguageService/AutoImport`, code actions, organize
  imports. Fourslash: code fixes 249 of 260, import fixes 151 of 205, organize imports 95 of 96, no failure; the rest needs the
  project system (62) or another feature. On 6 real projects with `node_modules` the 2,950 lines of diagnostics, actions and
  edits are identical to Go's; 16 of 16,126 completion entries differ, where Go's answer changes from run to run.
  How L6 and L9 use it: docs/M8.md 5.1. No speed measurements yet.
- L4, information features (lane 31): hover (with JSDoc and the Visual Studio icons), definition, type and source definition,
  signature help, inlay hints, document and workspace symbols, folding, selection ranges, semantic tokens, linked editing and
  closing tags. Fourslash: hover 450 of 477, definition 336 of 349, signature help 173 of 182, symbols 94 of 102, inlay hints
  70 of 71, linked editing, selection and closing tags 52 of 53, semantic tokens 46 of 46, folding 36 of 41; no failures. The
  rest needs completions, code actions or the project system.
- The `checkorder=editorfirst` configurations run (`tests/TsSharp.Baselines/Harness/EditorRequests.cs`): all 72 slots pass.
  Baselines: 55,476 pass, 0 crash, 3 fail (the accepted invalid UTF-8 file).
- A session must bind a program's files when it makes the program, as Go's project system does. `ILanguageServiceSession`
  has `GetPrograms` for requests about the whole workspace; L9's session implements both.
- L5, references (lane 32): references, implementations, rename, highlights, call hierarchy, code lens, edits for file rename.
  Fourslash: references, implementations and code lens 433 of 477, rename 203 of 222, highlights 151 of 154, call hierarchy 38
  of 40, file rename 13 of 38; no failures. One test left needs completions, all others the project system. With L4, L5 and L7
  together, 2,951 of 4,243 live tests pass. docs/M8.md 4.4 lists what L9 implements for requests over several projects.
- L6, completions (lane 34): `completions`, `string_completions`, `jsdoc_snippet` and `completionItem/resolve`. Fourslash:
  completions 982 of 1,071, JSDoc snippets 24 of 24, no failures; the other 89 need the project system (L9). All features:
  3,956 of 4,243 pass, 287 wait for the project system. Compared with tsgo at about 10,500 positions in seven real projects:
  no difference attributed to the port; what remains is Go's random order and its auto-import cache, which it updates in the
  background. Edit to completion in the TypeScript 6 source file `program.ts`: p50 14 ms in process, 27 ms over stdio with a
  test server (tsgo over stdio in the same session: 30-41 ms; shared machine, so preliminary).
- L8, language server (lane 33): `tssharp --lsp --stdio` serves all ported features for one project at a time, with the
  nearest tsconfig loaded from disk. All 3,957 fourslash tests that pass in process also pass through the server (`--server`).
  Against tsgo on the TypeScript 6 source code's src/compiler (p95): hover and completion after an edit 1.0×, diagnostics 1.34×
  (goal 1.3×, just missed), first hover 0.8×. Memory is about 1 GB while typing and 196 MB when idle (tsgo: 280 and 258 MB).
  `scripts/bench_lsp.py` measures this; docs/M8.md 5.2 says how to try it in VS Code (not yet tried there). The threading rules are in docs/M8.md 3.3. Go tests still to port that nothing blocks:
  `server_completion_test`, `server_completion_internal_test`, `server_semantictokens_test`, `replay_test`,
  `TestInitializeCodeActionKinds`.
- L9, project system (lane 35): `src/TsSharp.Compiler/Project` has sessions, snapshots, configured and inferred projects,
  project references, watches, type acquisition and content mappers, and `tssharp --lsp` runs on it. All 4,243 live fourslash
  tests pass, in process and with `--server`. The Go tests of `project` and `lsp` are ported except for a nil receiver, a
  benchmark, two empty tests and the replay tool. Memory does not grow with edits (60 files: 36.6 MB after 200 edits, 37.1 MB
  after 3,200). Latency against tsgo, p95: hover 0.8-0.9×, completion 0.9×, diagnostics 1.07× (`src/compiler`) and 1.17× (all
  of the TypeScript 6 source code). Open: single slow answers of 0.4-0.6 s (diagnostics right after a hover: p95 3× on all of
  it; lane 36). Differences from Go: docs/M8.md 3.3-3.6. Left for L10: `custom/initializeAPISession`. Not tried yet: Windows,
  macOS, a real VS Code.
- Latency and memory (lane 36): the slowest answers (0.3-0.6 s) were garbage collections. Hash tables of each checker were
  "large objects" and kept dead checkers alive; they are ordinary objects now (`LOHThreshold` 1 MB), a core allocates at most
  128 MB between collections, and the server collects between requests (`HeapTrimmer`). Diagnostics after an edit: slowest
  423 -> 152 ms on `src/compiler`, 316 -> 149 ms on all of TypeScript 6 (p95 0.88x and 1.08x tsgo). Memory while typing
  1,000 -> 470-490 MB, about 195 MB when idle. Worse: on all of TypeScript 6, p95 of hover and completion is 1.4x tsgo, just
  above the goal, and one or two hovers after a load take 90-150 ms. The command line is not slower. `replay_test.go` is
  ported, but has not been tried with a real recording. Open for the owner: a fixed-address Linux executable (`--version`
  9.7 -> 5.3 ms, less hardening), docs/M8.md section 6. Details: docs/BENCHMARKS.md, "Lane 36".
- L10, API (lane 37): `tssharp --api` speaks both protocols of the npm package, and the language server opens API sessions.
  The package's own tests pass, 1,254 of 1,254 as with tsgo; the 8 in `wasm.test.ts` are about Go's WebAssembly build and are
  not counted. `scripts/api_diff.py`: 85,348 answers of 173 kinds, none different from tsgo's. `scripts/encoder_diff.py`: 2 of
  20,433 trees differ (the known invalid UTF-8 case). Between 0.65 and 1.36 times tsgo's time. Not there: profile requests,
  `wasmreactor`. The binary is 1.1 MB larger (23.4 MB). **All lanes of M8 are merged.** Left: a try in a real VS Code, and the
  tests on Windows and macOS (file watchers have never run there), all on the owner's machines.
- 13,914 deliberately damaged source files made a good fuzz corpus (`-files DIR`): it found one scanner bug (fixed);
  tokens and syntax errors are identical to Go's, the rest is in KNOWN_DIFFS.md.
- Rule for M8: what a user can observe follows Go exactly; concurrency, lifetime, protocol/JSON and I/O plumbing are
  designed for .NET (decided per package in docs/M8.md before those packages are ported).

### 24E. Peak memory → `wip/perf-memory` — **merged into main 2026-12-22** (6643b4f)
- RSS is mostly GC slack (4 Server-GC heaps × 200 MB gen0 budget on this VM), not retention: TS6 `-b src` peaks at
  1.04-1.28 GB with a 316 MB live heap; compiler emit 0.75-0.8 GB / 371 MB; rhf 0.71 GB / 334 MB; native ~20 MB.
- `-b` drops finished projects as tsgo does (live 290 → 60 MB when `compiler` ends). The extra retention was
  file-sized buffers in ArrayPool.Shared (24-32 MB): BufferPool<T> pools only up to 1 MB, and file-sized strings are
  now hashed (bit-identical XXH3, unit-tested against the whole-encoding hash) and written in chunks. Live heap
  -20..-30 MB on TS6 (emit 371 → 341, -b 316 → 296); -b parallel RSS 1041-1284 → 1025-1049 MB; wall/CPU unchanged.
- Gen0 cap (128/96/64 MB, ConserveMemory) measured on ky..type-fest: none within ±3 % wall on mid/large, and smaller
  budgets push garbage into gen2 (128 MB raises -b RSS). Default kept; on many-core machines (heap count × budget)
  expect higher RSS and try DOTNET_GCGen0MaxBudget=0x6000000 there before changing the csproj.
- Remaining live-heap gap (1.2-1.3× tsgo) is structural: object headers vs Go arenas (~50 MB on TS6), UTF-16 source
  text (~13 MB more), copied identifier strings (~7 MB). Closing it means arena-allocated nodes/symbols/flow nodes and
  UTF-8 source text: a redesign, not a lane-sized fix. Details: docs/BENCHMARKS.md "Lane 24E: peak memory".
- Verified on main + lane: build 0 warnings, unit 10,124 / 15 skip, execute 775/775, differential 42/42 identical
  (TS6 compiler-js writes >1 MB files and b-rebuild hashes >1 MB sources, so both chunked paths are covered).

### 24D. Core data structures → `wip/perf-core` — **merged into main 2026-12-22** (509007c)
Mapper dispatch/loops (ArrayTypeMapper.Map 5.65 → 2.49 % of type-fest samples; tsgo 2.7 %), relation and never-iterated
CacheHashKey caches on open-addressing clearableMap storage (CacheHashMap; unionTypes stays a Dictionary, it is iterated),
keyBuilder overflow as a Go-shaped byte[] (one allocation per long key, as Go), RefList<T> and span stores so hot Type[]/
TypeMapper[] stores skip StelemRef (4.3 → 1.5 %), findActiveMapper loop, castType inlined, non-randomized SymbolTable hash
with inlined key compare. Single-threaded: type-fest -4 to -5 % CPU, -5 to -8 % wall (1.49× → 1.37× tsgo); rhf, TS6, yjs,
vscode, ky within noise. Bytes: type-fest -1.2 %, others ±1 %. Verified on main + lane: build 0 warnings, unit 10,123
(+3 keyBuilder allocation cases) / 15 skip, execute 775/775, differential 42/42 identical incl. stats (ky, TS6,
vscode-languageserver-node, yjs, react-hook-form, type-fest). Remaining hot spots outside GC (~35 % of type-fest samples):
clearableMap misses on large instantiation/relation tables, write barrier, SymbolTable.Find via getMember,
orderedSet/addTypesToUnion stores (would need RefList in orderedSet/temporaryTypeSet).

### 24A. GC configuration → `wip/perf-gc` — **merged into main 2026-12-22** (bd3bc0a)
- CLI csproj: `ServerGarbageCollection=true`, `GarbageCollectionAdaptationMode=0` (Server GC, DATAS off; concurrent GC
  and one heap per core kept). Picked by interleaved A/B series on an exclusive machine (docs/BENCHMARKS.md, "Lane
  24A: GC configuration").
- Not adopted: DATAS on (+0.04-0.07 s start-up on small projects, 10-20 % slower on mid-size ones); non-concurrent GC
  (mixed, ±10 %); a 64 MB gen0 budget cap (saves RSS, costs 8-20 % in parallel); 2 heaps (20-35 % slower).
- e2e vs tsgo, parallel (Workstation in brackets), measured on 3ad0d03 (before 24B/24C): type-fest 1.25-1.31×
  (2.1-2.2×), react-hook-form-tests 1.05-1.13× (2.4×), TS6 emit 1.29×, TS6 --noEmit / -b src 1.55× (2.4×), yjs 1.25×,
  ky 1.11× (unchanged). Single-threaded 1.1-1.5×. M7 met on type-fest; TS6 just over.
- Peak RSS: type-fest 6.2 GB (tsgo 6.1-6.4). Mid-size projects 1.9-2.8× tsgo (0.7-1.0 GB); re-check on many-core
  machines, `System.GC.Gen0MaxBudget` is the lever.
- NativeAOT: Server GC is publish-time only; DATAS, HeapCount, concurrent GC, Gen0MaxBudget etc. work baked in or via
  DOTNET_GC* (env overrides); GCgen0size works via env only.
- Verified on the AOT binary: GC threads, output identical to Workstation (-b --builders, --singleThreaded, emit),
  watch mode. Baselines 367/301/42/65; dotnet test 10120/15 skip. bench.py / bench_ab.py: per-run "other CPU",
  --quiet-wait; bench_ab --json.

### 24C. Node builder / declaration path → `wip/perf-nodebuilder` — **merged into main 2026-12-22** (2b94a6b)
- Allocated bytes: TS6 compiler-noemit −26.8 %, compiler-emit −22.7 %, `-b src` −15.6 %, react-hook-form-tests emit
  −5.4 %, vscode-languageserver-node `-b` −3.2 %.
- Time, measured alone: TS6 `-b src` −5.2 % wall single / −3.6 % parallel; vscode `-b` −6.8 % wall; TS6 emit −2.6 %
  single, parallel within noise.
- Fixed: NodeCopy recovery boundaries and the serialized-type cache share `trackedSymbols` as Go does (no ToArray + new
  List); `aliasMarkingVisitor`/`markNodeAssignments`/`collectIdentifiersForSourceFile` reuse one `Visitor`;
  `FindManyAncestors` into an inline array; printer line-terminator and `GetReferencedExportContainer` closures no
  longer allocated on entry.
- `-b` "Total time" 9.4 s vs 3.2 s is an `--extendedDiagnostics` artifact: the statistics force two blocking GCs per
  project (as Go does, but Go's GC is concurrent), adding 4–5 s wall and skewing the `-b` phase sums. Without them TS6
  `-b` parallel emit is 0.31 s vs tsgo's 0.38 s. Kept as in Go.
- Gates: build 0 warnings; tests 10120/15 skipped; execute 775/775; scoreboard 0 slot changes (55404/72/3);
  differential 28/28 identical. Re-checked at merge (fresh build of the merge): same, differential 36/36.

### 24B. Checker closures → `wip/perf-closures` — **merged into main 2026-12-22** (8278c5d)
- Capturing lambdas and instance method groups on hot checker paths replaced by static lambdas with explicit state
  (new `<TState>` overloads: Core/Core.State.cs, AstUtil.FindAncestor*, checker mapType/filterType/someType/everyType/
  applyTo*Types/narrowTypeByDiscriminant) or cached delegates (Checker/Checker.Delegates.cs); findActiveMapper first.
- Allocated bytes (single-threaded): type-fest 28.0 → 17.6 GB (−37 %), react-hook-form-tests 0.98 → 0.66 GB (−32 %),
  TS6 compiler 0.83 → 0.64 GB (−23 %); closures/delegates 22–35 % → ~3 % of bytes.
- CPU (single, idle machine): react-hook-form-tests −4.9 %, TS6 −2.7 %, type-fest −13.3 % (wall −14.5 %).
- Also: intersectUnionsOfPrimitiveTypes no longer reallocates per insert (1.3 GB); tuple normalizer lists presized.
- Gates: 0 warnings; 10120/15 tests; execute 775/775; scoreboard 55404/72/3, 0 slots changed; differential ky,
  react-hook-form, typescript6 24/24 identical (+ type-fest 3/3). traceana gained --sites. Details: docs/BENCHMARKS.md.
- Re-checked at merge (merge result built fresh): 0 warnings, 10,120 pass / 15 skip, execute 367/301/42/65,
  differential ky + react-hook-form + typescript6 24/24 identical.
- Machine rule from here on: timing runs only when nothing else runs (a flock wrapper: exclusive for benchmarks,
  shared for builds/tests); lane agents label any number measured on a shared machine.

### 21. Localization → `wip/localization` — **merged into main 2026-12-22**
- Ported diagnostics/loc_generated.go (Diagnostics/LocGenerated.cs + getLocalizedMessages): the 13 `loc/*.json.gz`
  tables embedded byte for byte as `loc/<tag>.json.gz` (scripts/sync_locale_tables.py --check), lazily and thread-safely
  decompressed per locale, looked up by Key with English fallback, cached per locale.
- Ported golang.org/x/text v0.44.0 language parsing and matching (XText/Language, TsSharp.XTextLanguage; credited in
  NOTICE): BCP 47 scanner, canonicalization, likely subtags, compact-tag round trip (incl. the script-ID overflow
  quirk), Matcher. LocaleUtil.Parse now matches x/text (`--locale xx` is rejected with TS6048, as in tsgo). Tables and
  the fixture come from scripts/gen_xtext_language.py (emitters in tools/xtextlang).
- tests/fixtures/localematch/matches.tsv: Go's Parse+Match for 3,323 inputs; the port matches all of them.
  TestLocalize_Localized un-skipped; TestLocaleFiles compares against the runtime tables. The tsc harness sanitizes the
  Czech version line as Go's outputSanitizer does (sys.go sanitizeVersion), so locale.js passes.
- Re-run at merge (fresh Release build): **execute baselines 775/775** (tsc 367/367, tsbuild 301/301, tscWatch 42/42,
  tsbuildWatch 65/65); `tssharp --locale cs --version` → `Verze 7.1.2`; scoreboard unchanged. Size: +1.23 MiB compiler
  DLL, +1.58 MiB NativeAOT binary.

### 23. CLI backlog → `wip/cli-backlog` — **merged into main 2026-12-22**
- Done: fswatch fanotify_linux.go (FsWatch/Fanotify.cs) and kqueue.go (FsWatch/Kqueue.cs; macOS + FreeBSD, 64-bit
  struct kevent/stat layouts via P/Invoke); Stubs.cs deleted. Default() chooses as Go does: fanotify on Linux when
  fanotify_init succeeds with the backend's flags (inotify otherwise, and per directory on unsupported filesystems),
  FSEvents → kqueue on macOS, kqueue on FreeBSD. fanotify runs live in the cloud container (kernel 6.18, FAN_RENAME);
  `tssharp -w` (NativeAOT) uses it and picks up edits, new files and new subdirectories. **kqueue, FSEvents and the
  Windows backend have not been run.**
- Tests: all of fswatch watcher_test.go (live against inotify, fanotify and the forced fanotify-no-rename backend),
  fanotify_linux_test, fallback_test, walkdir_test; kqueue_test and windows_test ported, skipped off their OS. Not
  ported: the macOS fsevents_darwin_*_test files. execute/tsc emit_test.go, incremental buildinfo_contentmapper_test.go
  and the rest of buildinfo_path_test.go. The tests exposed no bugs.
- Re-run at merge: 10,131 tests (10,116 pass, 15 skipped: 12 OS-guarded fswatch tests + 3 corpus diffs); execute
  baselines 775/775; 0 warnings. The only NotImplementedException left in src/ is M8's (runLSP, runAPI, fmtMain).
- Next: run the kqueue, FSEvents and Windows backends (and kqueue_test / windows_test) on macOS and Windows; port the
  fsevents_darwin_*_test files there.

### Live heap → `wip/live-heap` — **merged into main 2026-12-25**
- 11-16 % less live data, 8-14 % less peak memory; type-fest -10 % time in parallel mode. What, how it was checked, and the numbers: [LIVE-HEAP.md](LIVE-HEAP.md).

### A garbage collector for this program → `wip/gc` and others — **merged into main 2026-12-26**
- Linked into the program instead of .NET's: `src/TsSharp.Gc`, with its tests (`tests/TsSharp.GcStress`, `tests/gcfaults`) and tools. TypeScript 6 `--build` at today's speed with 385 instead of
  1,207 MB. What it does and what it cannot do: [GC-SHOWCASE.md](GC-SHOWCASE.md). Design and mistakes: [GC.md](GC.md), [GC-FINDINGS.md](GC-FINDINGS.md). Around it: [GC-RUNTIME.md](GC-RUNTIME.md),
  [GC-TESTS.md](GC-TESTS.md), [GC-BASELINE.md](GC-BASELINE.md), [GC-HEAP-STUDY.md](GC-HEAP-STUDY.md), and why not reference counting: [GC-REFCOUNT.md](GC-REFCOUNT.md).

### Less work in the front end and printer → `wip/span-data*` — **merged into main 2026-12-26**
- Work that tsgo does as well and that nobody needs: 6-16 % less CPU time wherever files are written or projects are built. Meant as a lane about spans, which gave next to nothing here.
  What, why the output cannot change, and all numbers: [SPAN-DATA.md](SPAN-DATA.md), [SPAN-DATA-REVIEW.md](SPAN-DATA-REVIEW.md). Checked on Windows and Linux.

### The collector in the language server → `wip/gc-lsp` — **merged into main 2026-12-26**
- With our own collector, `--lsp` collects between two edits and only what is new; an object is old after two collections. 265 instead of 380 MB on average while typing (tsgo 248), pauses of 3.5 ms.
  Nothing changes with .NET's collector, and compiling takes the same time. [GC-LSP.md](GC-LSP.md).

### Lookups by span in the checker → `wip/span-checker*` — **merged into main 2026-12-26**
- The checker builds its lists of types in memory that it uses again, hashes keys as it writes them, and makes an object only for a type that is new. type-fest allocates 8.5 instead of 16.8 GB and takes
  a fifth less time; elsewhere up to 12 % less memory. The review found a real error on the way (two template literal types with one key), and the Windows machine fixed it.
  [SPAN-CHECKER.md](SPAN-CHECKER.md), [SPAN-CHECKER-REVIEW.md](SPAN-CHECKER-REVIEW.md).

### Our collector is the default on Linux x64 → `wip/gc-default`, `wip/gc-next` — **merged into main 2026-12-26**
- A plain publish for Linux x64 contains the program's own collector, without object headers. With another .NET runtime than the one it was tested with, the build takes .NET's and says so.
- Before that: locks of dead objects go in every collection, handles and weak references cost only what is in use, and `scripts/check_gc_runtime.py` finds what a new version of .NET changes for the collector.
- TypeScript's own tests ran with it for the first time: `tests/TsSharp.Baselines` can be published as a native program. No difference to .NET's collector.

### Less work, fewer objects, sooner answers → `wip/checker-lookups`, `wip/less-garbage`, `wip/lsp-latency` — **merged into main 2026-12-26**
- The checker keeps what it asked for again and again, and passes over names that cannot be there: [CHECKER-LOOKUPS.md](CHECKER-LOOKUPS.md). 11 to 25 % fewer bytes are allocated, most of all for tuples, buffers and closures:
  [LESS-GARBAGE.md](LESS-GARBAGE.md). A large file is parsed and bound by several threads after an edit, and an edit does no work for each file of the program: [LSP-LATENCY.md](LSP-LATENCY.md).
- type-fest takes a fifth less time; TypeScript 6 `--build` peaks at 326 instead of 425 MB (tsgo 416), and at 852 instead of 1,096 MB with .NET's collector; a hover after an edit takes 7 instead of 13 ms (tsgo 11).

### The collector frees projects that have ended in time → `wip/gc-next` — **merged into main 2026-12-27**
- The end of a project was ignored if a collection had just run, and in one run of ten a project that had ended stayed alive as a whole: without object headers, the beginning of an object is also the end of the one before it.
  Both only cost memory. [GC.md](GC.md).

### Nine more projects → `wip/compare-projects` — **merged into main 2026-12-27**
- VS Code, Sentry, Bluesky, Playwright, tldraw, TypeORM, date-fns, tRPC and an RxJS package, as in Microsoft's posts about TypeScript 7: the same output, files and exit codes as tsc 7.1.2 on all of them (Linux).
  tldraw crashed the program first: the value of a discriminant had the type `never`. They are in `scripts/compare_projects.py`.

### Our collector on Apple silicon → `wip/gc-macos`, `wip/gc-mac-default` — **merged into main 2026-12-27**
- Inside the program, with .NET's write barriers and allocation. On an M4 Pro it takes 9 to 73 % off the peak memory of six projects, for 14 % less to 9 % more time. The default there. [GC-MACOS.md](GC-MACOS.md).
  The code for Windows came with it, and is not the default: nothing of it has run on Windows.

## After wave 2

Merge the four lanes (scanner+parser first — the others drop shims against it), enable all `NeedsParser` tests, then
wave 3: binder (gate: oracle `bind` dumps ≥ 99.9 %), program/compiler + the full test harness, then the checker (M4).

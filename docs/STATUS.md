# Status and handoff (paused 2026-12-21)

Read this first when resuming, especially from a fresh/cloud session. The plan is in [PLAN.md](PLAN.md), the design in
[DESIGN.md](DESIGN.md), the rules every port follows in [PORTING.md](PORTING.md), oracle formats in [ORACLE.md](ORACLE.md).

## Setting up a fresh machine

**Linux / cloud session shortcut:** `bash scripts/cloud_setup.sh` (installs the .NET 11 SDK if missing, fetches the
reference, builds); add `--oracle` for the scanner/parser and binder lanes (needs Go; downloads Go 1.27 itself).
Only those lanes need the oracle; every lane needs the reference checkout (Go sources + test corpus).

1. .NET SDK **11.0.101** or later (C# 15; `global.json` pins `latestFeature` roll-forward). Python 3. Go is needed only for the
   oracle (`scripts/build_oracle.py`; the reference module wants Go 1.27, which `GOTOOLCHAIN=auto` downloads).
2. `python scripts/fetch_reference.py` — clones microsoft/TypeScript **v7.1.2** into `external/` (git-ignored, ~70k files).
   On Windows enable long paths (`git config --global core.longpaths true`) or some test files fail to check out.
3. `dotnet build TsSharp.slnx -v:q -nologo -m:4` and `dotnet test --project tests/TsSharp.Tests/TsSharp.Tests.csproj`.
4. Oracle dumps (needed to check scanner/parser/binder work): `python scripts/build_oracle.py && python scripts/run_oracle.py`
   (~10 s, ~585 MB into `artifacts/oracle/`).
5. GitHub Actions are intentionally **not** enabled on this private repo. Run the local gates (build with 0 warnings, tests,
   oracle diffs) before every push.

## Generic "continue the work" protocol (any session, cloud or local)

The user may just say *"Continue the work described in docs/STATUS.md."* Then:

1. `git fetch origin` and read this file **from `origin/main`** (it is the source of truth), plus PLAN/DESIGN/PORTING.
2. Pick the first lane in the board below whose state is `paused` or `open` (priority order = board order).
   Skip lanes marked `claimed`.
3. **Claim it**: on `main`, change that lane's state to `claimed (<cloud|local>, <date>)`, commit, `git push origin main`.
   If the push is rejected, `git pull --rebase`, re-check the board (someone else may have claimed it) and retry.
4. Work on the lane's branch (`git checkout <branch>`; merge its helper branch first if listed; `git merge origin/main`).
   Follow the lane's "Next" steps below and PORTING.md. Commit small and often; `git push origin <branch>` after each
   meaningful step, so a lost session loses little.
5. When the lane meets its gate (builds with 0 warnings, tests pass, oracle numbers where applicable): merge the lane into
   `main`, push, set its state to `merged` and update its section here (numbers, leftovers).
   If you stop before that: set it back to `paused` and rewrite its "Next" steps to say exactly where you stopped.
6. If every wave-2 lane is `merged`, continue with "After wave 2" below: add new lanes to the board first, then claim one.

### Lane board

| # | Lane | Branch | Helper branch to merge first | State |
|---|------|--------|------------------------------|-------|
| 1 | Scanner + parser (critical path for M1) | `wip/scanner-parser` | `wip/scanner-parser-jsdoc` | merged (2026-12-21) |
| 2 | tsoptions + json + diagnosticwriter | `wip/tsoptions` | — | merged (2026-12-21) |
| 3 | vfs + packagejson + semver + module | `wip/vfs-module` | `wip/vfs-vfsmatch` | claimed (cloud, 2026-12-21) |
| 4 | Printer + sourcemap | `wip/printer` | `wip/printer-utilities` | merged (2026-12-21) |
| 5 | Binder (wave 3, M2) | `wip/binder` | — | claimed (cloud, 2026-12-21) |
| 6 | M1 gate leftovers: parent-pointer check + scan/parse throughput vs tsgo | `wip/m1-gate` | — | open (benchmark needs a quiet machine) |

Several sessions may run at once — each claims a different lane. Local paused agents (on the user's PC) must not be
resumed for a lane that is `claimed` by another session.

## Resuming from a Claude Code cloud session

- The Claude GitHub App must have access to `hexbinoct/ts-sharp`. If the App is installed for "selected repositories", a
  new repo is **not** added automatically — add it in GitHub → Settings → Applications → Claude → Repository access.
- A cloud session is a fresh clone at the branch chosen when the session starts. Verified 2026-12-21: a session started
  on `main` lists all remote branches, so the generic protocol above (start on `main`, check out the lane branch) works.
  If a branch ever seems missing, run `git fetch origin`; failing that, start the session on that branch directly
  (branch control next to the repo selector on claude.ai/code).
- Pushes from a session go to the session's own branch; merge into `main` from a session started on `main` (or locally).

## Where things stand

`main` — milestone **M0 done**; wave 2 lanes "ast utilities + astnav", "scanner + parser", "tsoptions" and "printer + sourcemap"
merged (M1 gate met except the parent-pointer check and the tsgo throughput comparison, see lane 1). Clean build
(0 warnings), 4358 tests (4270 pass, 88 skipped: 82 tsoptions tests that reach the vfsmatch shim, 4 name-generator tests
needing the binder, 1 printer test needing the type-eraser transformer, 1 localization needing loc_generated.go).

Done on main: core / collections / stringutil / jsnum / tspath / GoSort / interner / pooled builders; generated AST
(`ast.json` → Kind, 193 node classes, factory, visitors) + whole `ast` package incl. utilities.go (425/425 funcs) + astnav;
diagnostics (2247 messages) + locale; baseline runner (`validate-names`: naming matches tsgo for 13,213/13,213 cases),
Go oracle, bundled libs; scanner + parser (incl. JSDoc, reparser, regexp checker);
json, diagnosticwriter, tsoptions (command line + tsconfig parsing); printer + sourcemap.

## Wave 2 — four lanes paused mid-work

Each lane is a branch on the remote. Every lane's tip is a WIP commit; several **do not compile yet** (noted). When resuming
a lane: check out its branch, merge its helper branch if listed, `git merge main`, finish the next steps, delete any shims in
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
- Tests (tests/TsSharp.Tests/Printer): UtilitiesTests 283/283; NameGeneratorTests 32/36 (4 skip: need
  binder.BindSourceFile locals); printer_test.go 638 ported, 637 pass, 1 skip (PartiallyEmittedExpression needs the
  type-eraser transformer); PrinterSourceMapTests 12/12 Go-oracle cases (text + source-map JSON byte-identical;
  generator in tests/fixtures/sourcemaporacle).
- Shims left (APIs not on main): `_Shims/Printer/BinderShims.cs` (binder.ReferenceResolver), `EvaluatorShims.cs`
  (evaluator.Result), `NodeBuilderShims.cs` (nodebuilder/types.go) — delete when those lanes land.
- Next: when the binder lands, make NameGeneratorTests.bindSourceFile call it and drop the 4 skips; when tstransforms
  lands, un-skip PrinterTests.PartiallyEmittedExpression; emitter-level source-map baselines come with the compiler lane.

### 3. tsoptions + json + diagnosticwriter → `wip/tsoptions` — **merged into main 2026-12-21**
- Done: json (Go json v2 output rules) + options marshalers; diagnosticwriter (67/67 oracle cases byte-exact);
  `scripts/convert_go_tsoptions.py` → Declarations/Options generated files; hand ports of every tsoptions file incl.
  `TsOptions/TsConfigParsing.cs` (full port of tsconfigparsing.go); core.StringifyJson implemented on the json port.
  Builds with 0 warnings. Tests ported: commandlineparser_test.go (all), tsconfigparsing_test.go (baseline tables via
  `scripts/convert_go_tsconfig_tests.py`, typeAcquisition, 8 API tests), parsinghelpers_test.go (minus the reflective
  TestMergeCompilerOptions sweep), wildcarddirectories_test.go, TestExtensionSiblingKey.
  Baselines: tsoptions/commandLineParsing + removedWatchOptions 70/70 byte-exact; config/tsconfigParsing 23/95
  byte-exact, the other 72 skip at run time (they reach the vfsmatch shim) and start running when vfsmatch lands.
  (These reference baselines are LF, not CRLF; compared as raw bytes.)
- Shims left (APIs not on main): `_Shims/TsOptions/Vfs.cs` (+nativepath), `VfsMatch.cs`, `Module.cs` (vfs/module
  lane); `ContentMapper.cs`, `Glob.cs`, `OutputPaths.cs` (unowned packages). Stub: resolveContentMapperManifest
  (needs module resolver + packagejson). Parser/scanner shims dropped after lane 1 merged.
- Next (after the vfs/module lane lands): delete the Vfs/VfsMatch/Module shims, port resolveContentMapperManifest,
  re-run the tsconfigParsing baselines (expect 95/95; 82 tests currently skip at run time). Not yet ported tests:
  compileroptions_test, contentmappers_test, decls_test, parsedcommandline_test, parsedoptions_test,
  rawcompileroptions_test, showconfig_test, TestGetFileNamesExtensionPriority, TestCustomConditionsNullOverride,
  the content-mapper / extended-config-cache / ParseSrcCompiler tests of tsconfigparsing_test.go,
  TestMergeCompilerOptions reflective sweep.

### 4. vfs + packagejson + semver + module → `wip/vfs-module` (helper: `wip/vfs-vfsmatch`)
- Done: vfs (IFS, io/fs subset, Go-exact text decoding, walkdir, iovfs, vfstest, wrapvfs, trackingvfs, cachedvfs, osvfs +
  nativepath), Bundled WrapFS, semver (778 tests), packagejson (namespace `TsSharp.PackageJsonParsing`, 37 tests); module:
  Types, Cache, Util, StaticResolver, Resolver entry points, candidates. Helper (finished, builds, tests pass): vfsmatch,
  vfsmock + tests — `VfsMatchUtil.ReadDirectory<T>(IFS, RootedDirectoryPath, ReadOnlySpan<string> extensions,
  ReadOnlySpan<T> excludes, ReadOnlySpan<T> includes, int depth)`, `UnlimitedDepth = int.MaxValue`.
- **Tip does not compile** (Module/ half-written); the commit before it ("PackageJson: port InfoCache tests") builds.
- Next: merge helper; write `Module/Resolver.State.cs` (resolutionState methods, resolver.go ~650–2350) + entrypoints
  (~2508–2787) + helpers (ParsedPatterns, TryParsePatterns, MatchPatternOrExact, GetConditions, ExtensionIsOk,
  NormalizePathForCJSResolution, MatchesPatternWithTrailer, ReplaceFirst); build; port module tests.

### 5. Binder (wave 3, M2) → `wip/binder`
- Scope: port tsc/internal/binder (binder.go, nameresolver.go, referenceresolver.go, ~3.6k Go lines) plus the ast utilities
  it needs; add a `bind` mode to `TsSharp.Baselines dump` that writes the ORACLE.md "bind" format; port binder_test.go.
- Gate (PLAN.md M2): oracle `bind` dumps (symbol tables, flow graph, binder diagnostics) identical for ≥ 99.9 % of files.
- On landing: delete `_Shims/Printer/BinderShims.cs`, un-skip the 4 binder-dependent NameGeneratorTests.

### 6. M1 gate leftovers → `wip/m1-gate`
- A parent-pointer check over the whole corpus (every node's Parent is the node whose ForEachChild visits it, incl.
  JSDoc and reparsed nodes); scan/parse throughput of `ParseBenchmarks` vs tsgo's BenchmarkParse on a quiet machine
  (check `scripts/check_boot.py` first). When both are done, PLAN.md's M1 gate is met.

## After wave 2

Merge the four lanes (scanner+parser first — the others drop shims against it), enable all `NeedsParser` tests, then
wave 3: binder (gate: oracle `bind` dumps ≥ 99.9 %), program/compiler + the full test harness, then the checker (M4).

## Conventions that bit us (keep)

- Namespaces with a same-named type use "-ing": `TsSharp.Scanning`, `Parsing`, `Binding`, `Checking`, `Printing`.
- Reference baselines are CRLF and stored `-text`; never normalize line endings.
- Commit small and often: an unclean shutdown once zero-filled uncommitted files (scan for NUL bytes + `git fsck` after a
  crash; oracle dumps and build outputs are regenerable).

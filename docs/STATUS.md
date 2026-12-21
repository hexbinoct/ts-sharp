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
| 1 | Scanner + parser (critical path for M1) | `wip/scanner-parser` | `wip/scanner-parser-jsdoc` | claimed (cloud, 2026-12-21) |
| 2 | tsoptions + json + diagnosticwriter | `wip/tsoptions` | — | claimed (cloud, 2026-12-21) |
| 3 | vfs + packagejson + semver + module | `wip/vfs-module` | `wip/vfs-vfsmatch` | paused |
| 4 | Printer + sourcemap | `wip/printer` | `wip/printer-utilities` | paused |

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

`main` — milestone **M0 done**; wave 2 lane "ast utilities + astnav" merged. Clean build (0 warnings), 2607 tests
(2584 pass, 23 skipped: 22 need the parser, 1 localization).

Done on main: core / collections / stringutil / jsnum / tspath / GoSort / interner / pooled builders; generated AST
(`ast.json` → Kind, 193 node classes, factory, visitors) + whole `ast` package incl. utilities.go (425/425 funcs) + astnav;
diagnostics (2247 messages) + locale; baseline runner (`validate-names`: naming matches tsgo for 13,213/13,213 cases),
Go oracle, bundled libs.

## Wave 2 — four lanes paused mid-work

Each lane is a branch on the remote. Every lane's tip is a WIP commit; several **do not compile yet** (noted). When resuming
a lane: check out its branch, merge its helper branch if listed, `git merge main`, finish the next steps, delete any shims in
`src/TsSharp.Compiler/_Shims/<Lane>/` whose real API is on main, then merge into main.

### 1. Scanner + parser → `wip/scanner-parser` (helper: `wip/scanner-parser-jsdoc`)
- Done: scanner fully ported (Scanner.cs, ScannerUtil.cs, Utilities.cs, regexp checker, UnicodeProperties); 57 scanner tests;
  14 tsgo regex `.errors.txt` baselines match; **tokens dump 13,273/13,273 files byte-identical to the oracle**; dump tool
  `TsSharp.Baselines dump --mode <tokens|ast|parsediag|all>`; parser.go fully transcribed into `Parser/Parser*.cs`,
  utilities/types/references ported — **parser not yet compiled**.
- Helper branch: full draft of jsdoc.go in `Parser/JSDoc.cs` (never built). reparser.go **not started**.
- Known bugs to fix (found by the jsdoc helper):
  1. `Scanner.SetText` clears the comment-directive list, so SetText-then-Rewind in parseJSDocComment loses
     `@ts-ignore`/`@ts-expect-error` directives collected so far.
  2. `Parser.putParser` must `?.Clear()` the jsdoc scratch lists.
  3. parseJSDocComment copies a substring per comment (quadratic) — give the scanner a text + end window instead.
- Next: merge helper; fix 1–3; port reparser.go; compile (0 warnings); `dump --mode all` + `scripts/oracle_diff.py` for
  ast and parsediag, iterate to ≥ 99.9 % identical; port parser_test.go; enable `[Trait("NeedsParser")]` and AstNav
  tests; BenchmarkDotNet scan/parse benchmarks (don't trust numbers after a hibernate — `scripts/check_boot.py`).
- Note: tsgo's parser calls ReScanSlashToken() without reportErrors, so regex diagnostics come from the checker; the
  parsediag oracle has none.

### 2. Printer + sourcemap → `wip/printer` (helper: `wip/printer-utilities`)
- Done: namespace `TsSharp.Printing`; EmitContext, factory (extension members on NodeFactory), helpers, text /
  single-line / semicolon / change-tracker writers on a pooled TextBuffer, EmitResolver/EmitHost interfaces; sourcemap
  package (206 tests, no stubs); ~85 % of printer.go. Helper: Printer/Utilities.cs (all but lineCharacterCache) and
  NameGenerator.cs ported; builds clean; tests not written.
- **Printer does not compile yet** (comments + source-map sections missing).
- Next: port printer.go comments section (Go lines ~5303–5830), source-map emit (emitPos, setSourceMapSource,
  lineCharacterCache), name generation, enter/exit node/token; cached `s_emit*` delegates file; comment-range scanner shims
  (or real ones once the scanner is on main); merge helper (expect a conflict in `_Shims/Printer/AstShims.cs`; drop the
  duplicate ComputeLineOfPosition/GetECMALineStarts shims, keep the helper's); write UtilitiesTests.cs (≈200 escape cases
  captured from Go are in `tests/fixtures/goescape/`) and NameGeneratorTests.cs; port printer_test.go (parser-dependent
  tests in a skipped `NeedsParser` class).

### 3. tsoptions + json + diagnosticwriter → `wip/tsoptions`
- Done: json (Go json v2 output rules) + options marshalers; diagnosticwriter (67/67 oracle cases byte-exact);
  `scripts/convert_go_tsoptions.py` → Declarations/Options generated files; hand ports of everything except
  tsconfigparsing.go.
- **Does not compile**: `TsOptions/TsConfigParsing.cs` (port of tsconfigparsing.go) is not written yet and other files
  reference its types.
- Next: write TsConfigParsing.cs; build; port Go tests (commandLineParsing/* and removedWatchOptions/* baselines compare
  byte-exactly; parser/vfs-dependent tests skipped with `NeedsParser`); merge main; drop landed shims.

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

## After wave 2

Merge the four lanes (scanner+parser first — the others drop shims against it), enable all `NeedsParser` tests, then
wave 3: binder (gate: oracle `bind` dumps ≥ 99.9 %), program/compiler + the full test harness, then the checker (M4).

## Conventions that bit us (keep)

- Namespaces with a same-named type use "-ing": `TsSharp.Scanning`, `Parsing`, `Binding`, `Checking`, `Printing`.
- Reference baselines are CRLF and stored `-text`; never normalize line endings.
- Commit small and often: an unclean shutdown once zero-filled uncommitted files (scan for NUL bytes + `git fsck` after a
  crash; oracle dumps and build outputs are regenerable).

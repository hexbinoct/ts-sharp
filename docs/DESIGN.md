# ts-sharp — Design

## Repository layout

```
ts-sharp/
  global.json                      SDK pin (11.0.101, rollForward latestFeature)
  Directory.Build.props            shared settings (net11.0, C# 15, nullable, warnaserror, AOT-compatible)
  TsSharp.slnx
  src/
    TsSharp.Compiler/              the compiler, one assembly; namespaces mirror tsc/internal packages
      Core/        -> core, debug, GoSort, StringInterner, ValueListBuilder   (TsSharp.Core)
      Collections/ -> collections                                             (TsSharp.Collections)
      StringUtil/  -> stringutil (StringUtil, CharUtil classes)               (TsSharp.Core)
      JsNum/       -> jsnum (+ exact ports of Go math/big/float formatting)   (TsSharp.JsNum)
      TsPath/      -> tspath                                                  (TsSharp.TsPath)
      Diagnostics/ -> diagnostics (+ Generated/); class `Diagnostics`         (TsSharp.DiagnosticMessages)
      Locale/      -> locale                                                  (TsSharp.Localization)
      XText/Language/ -> golang.org/x/text/language (Parse, Matcher)         (TsSharp.XTextLanguage)
      SpanMap/     -> spanmap                                                 (TsSharp.SpanMapping)
      Ast/         -> ast (+ Generated/)                                      (TsSharp.Ast)
      Scanner/     -> scanner                                                 (TsSharp.Scanner)
      Parser/      -> parser                                                  (TsSharp.Parser)
      Binder/      -> binder                                                  (TsSharp.Binder)
      Checker/     -> checker, evaluator, nodebuilder, pseudochecker          (TsSharp.Checker)
      Printer/     -> printer, sourcemap                                      (TsSharp.Printer)
      Transformers/-> transformers                                            (TsSharp.Transformers)
      Module/      -> module, modulespecifiers, packagejson, semver           (TsSharp.Module)
      Options/     -> tsoptions (+ Generated/)                                (TsSharp.Options)
      Compiler/    -> compiler (Program), outputpaths                         (TsSharp.Compilation)
      Vfs/         -> vfs                                                     (TsSharp.Vfs)
      JsonRpc/     -> jsonrpc                                                 (TsSharp.JsonRpc)
      Ipc/         -> ipc (JSON-RPC connections, transports)                  (TsSharp.Ipc)
      ContentMapper/-> contentmapper (+ the mapper process host)              (TsSharp.ContentMapping)
      Project/     -> project, ata, background                                (TsSharp.Projects)
      Api/         -> api, api/encoder, api/requestfilesystem (+ Generated/)  (TsSharp.Api)
      Tracing/     -> tracing (--generateTrace events and type dumps)         (TsSharp.EventTracing)
      Bundled/     -> bundled lib .d.ts files as embedded resources           (TsSharp.Bundled)
    TsSharp.Cli/                   `tsc` executable (NativeAOT)
  tools/
    TsSharp.Generators/            console app: ast.json / diagnosticMessages.json / options → C#
    oracle/                        Go program built inside external/TypeScript/tsc (needs internal/)
  tests/
    TsSharp.Tests/                 xUnit v3 unit tests
    TsSharp.Baselines/             console baseline runner + scoreboard (mirrors tsc/internal/testrunner)
  bench/TsSharp.Benchmarks/        BenchmarkDotNet
  scripts/                         python helpers (fetch reference, build oracle, oracle diff, scoreboard)
  external/TypeScript/             reference checkout @ v7.1.2 (git-ignored, read-only)
  docs/
```

One compiler assembly (not one per package) because: the Go packages are mutually entangled through
`ast`; `internal` visibility across packages is needed constantly; `closed` class hierarchies require all
derived types in the declaring assembly; and a single assembly gives the JIT/AOT the most inlining freedom.

## Language/runtime baseline

- `net11.0`, C# 15 (the default; **no** `LangVersion=preview`).
- Features used deliberately: `closed` hierarchies (exhaustive switches over node/type data where we use
  classes), extension members (helpers on spans and nodes), `field` keyword, `params ReadOnlySpan<T>`
  (allocation-free diagnostic arguments), `allows ref struct` generics for writers/visitors, `[InlineArray]`
  small buffers, ref structs for builders/cursors, collection-expression `with(...)` for capacities/comparers,
  labeled `break`/`continue` (direct translation of Go labeled loops).
- Union types (`union`) only where all cases are reference types (they box value cases). Elsewhere a struct with
  `[Union]` that keeps the value beside the reference (the LSP types, M8.md 3.2).
- `InvariantGlobalization=true`; all string operations ordinal. No reflection (AOT clean);
  `System.Text.Json` only with source generation.

## Text and positions

Source text is a `string` (UTF-16). **All positions are UTF-16 code-unit offsets**, as in the original JS
TypeScript. tsgo uses UTF-8 byte offsets internally and converts to UTF-16 at output boundaries; we skip
both the byte offsets and the conversions. Consequences the porting rules cover:
- Go `len(s)` on source text → C# `s.Length` (but they differ for non-ASCII; any tsgo logic that compares
  byte lengths for a *semantic* reason must be checked case by case).
- Go `utf8.DecodeRuneInString` → `Rune.DecodeFromUtf16` / surrogate-pair handling; code points ≥ U+10000
  occupy 2 positions (as in TS 6 JS), and `ComputeLineAndCharacter` needs no UTF-16 conversion.
- The oracle dumps positions converted to UTF-16 so dumps are comparable.

## AST

- Generated from `tools/scripts/tsc/ast.json` (the same schema that generates tsgo's `ast_generated.go`).
- `Kind` is `enum Kind : short`, same ordering and marker values as Go (`FirstToken`, `LastKeyword`, …).
- `Node` is an abstract class carrying `Kind`, `Flags` (NodeFlags), `Pos`, `End`, `Parent`, and a lazily
  assigned `Id` (int, program-wide, thread-safe via `Interlocked`). Each node kind is a sealed subclass with the
  members from the schema. Hot predicates dispatch on `Kind` (switch → jump table), not virtual calls.
- `NodeList` (sealed class: `Pos`, `End`, `Node[] Nodes`, `ReadOnlySpan<Node> Span`) and `ModifierList`
  as in tsgo. Empty lists share a static empty array.
- Factory, `ForEachChild` (with `allows ref struct` visitor-struct overload for zero-closure traversal),
  `VisitEachChild`, `Clone`, `Is*`/`As*` are generated.
- Why classes rather than struct-of-arrays handles: the checker (63k lines) does pointer-heavy graph work over
  nodes, symbols and types; keeping reference semantics keeps the port 1:1 and auditable. We still get the
  data-oriented wins where they matter by putting checker side data in **dense arrays indexed by ids**
  (`NodeLinks`, `SymbolLinks`, type caches) instead of `Dictionary<Node, …>`.

### AST API as built (wave 1)
- Ast files are `#nullable disable` (Go nil semantics; no `!` noise). Optional members are commented `// Optional`.
- `Node`: `Kind Kind {get; internal set;}`, public fields `NodeFlags Flags`, `TextRange Loc`, `Node Parent`; ids are
  `ulong` assigned lazily (`AstUtil.GetNodeId`); `Node`/`Symbol` implement `ILinkId` for `IdLinkStore`.
- Go base structs → C# interfaces of the same name rooted at `NodeBase`; `n.FunctionLikeData()` returns the node as
  that interface. Schema members are properties with Go names (shadowing same-named Node accessors with `new`).
- `NodeList { TextRange Loc; Node[] Nodes; ReadOnlySpan<Node> Span }`, `ModifierList : NodeList` (+ModifierFlags);
  raw lists are `Node[]`. `SymbolTable` is insertion ordered with nil-safe extension methods.
- Traversal: `ForEachChild(delegate)` and allocation-free `ForEachChild<TVisitor>(ref TVisitor)`; `VisitEachChild`,
  `Clone`, `Update*` (identity when unchanged). Package functions in `AstUtil`.
- Internal symbol name prefix is `"\uFFFE"` (Go uses the invalid UTF-8 byte 0xFE); dumps print it as `\xFE`.

## Identifiers and strings

- Per-program `StringInterner` built on `Dictionary<string,string>.GetAlternateLookup<ReadOnlySpan<char>>()`:
  the scanner looks up identifier text by span and only allocates on first sight. Identifier/keyword text is
  therefore reference-shared, and symbol-table lookups hit the fast path of `string.Equals`.
- Keywords: `FrozenDictionary<string, Kind>` with span alternate lookup, built once.
- Escaped symbol names (`__String` in TS) are plain `string` with the same escaping rules.

## Scanner

- `sealed class Scanner` (stored by the parser; needs speculation). State that must be saved/restored for
  lookahead lives in a `struct ScannerState` so `Mark()`/`Rewind()` are plain struct copies.
- Hot loops take `ReadOnlySpan<char> text = _text` locals; ASCII fast paths with `SearchValues<char>` for
  identifier-part runs, whitespace and string-literal bodies; non-ASCII goes through generated Unicode
  ID_Start/ID_Continue tables (ported from `scanner/unicodeproperties.go` / TS's tables so the Unicode version
  matches TS 7 exactly — **not** `Rune.IsLetter`, whose Unicode version is .NET's).
- Token values: string values are interned; numeric literal text is preserved and converted with `jsnum`.

## Diagnostics

- `diagnosticMessages.json` → generated `static class Diagnostics` with `static readonly DiagnosticMessage`
  fields (code, category, key, message text, reportsUnnecessary/Deprecated flags).
- Formatting with `params ReadOnlySpan<object?>` arguments; message chains as in tsgo.
- Output formatting (`.errors.txt`, pretty printer) ported from `diagnosticwriter` and `testutil/tsbaseline`.

## Checker

- Port of `checker/` file by file. `Type`, `Symbol`, `Signature` are classes with dense ids; per-checker side
  tables are chunked arrays indexed by id (`LinkStore<T>`).
- Relation caches keyed by a packed `ulong` (source id, target id) + relation kind → `Dictionary<ulong, RelationComparisonResult>`
  (no tuple/string keys; tsgo uses string keys in places only where TS did — keep the key *semantics* but a
  cheaper representation when observable order is unaffected).
- Determinism: anything that affects output order (union ordering by type id, symbol iteration order) must follow
  tsgo exactly — ids are assigned in the same order, and ordered collections are used where Go uses slices.
- Concurrency as in tsgo: files are distributed across a pool of N checkers (`--checkers`, default 4) each
  with its own caches; diagnostics are merged in file order.

## Memory and performance rules

- No LINQ, no `params T[]`, no capturing lambdas, no `foreach` over interfaces in `src/TsSharp.Compiler` hot
  paths (scanner, parser, binder, checker core, printer). Use `Span<T>`, `for` loops, struct enumerators,
  static lambdas.
- Scratch buffers: `ValueListBuilder<T>` (ref struct, `stackalloc`/`[InlineArray]` first chunk, grows into
  `ArrayPool<T>.Shared`), `PooledList<T>` for longer-lived temporaries, and `StringBuilderCache`.
- Long-lived per-file data (nodes, lists) is plain `new` — Gen0 bump allocation is cheap; we keep object counts
  low (no wrapper objects, shared empty lists, lazily allocated optional data) rather than fight the GC.
- Parse and bind files in parallel (custom work queue over a fixed set of threads, no `Parallel.For`
  allocations per item in the steady state).
- Benchmark protocol: BenchmarkDotNet for micro (scanner tokens/s, parser MB/s); wall-clock end-to-end vs
  tsgo for macro. **Benchmark only after a fresh reboot** — on this machine Windows hibernation degrades
  performance; `scripts/check_boot.py` reports the last boot/resume times to confirm.
- Ship the CLI as NativeAOT with `IlcInstructionSet=x86-64-v3`; also keep a JIT build (Dynamic PGO can win on long
  runs) and decide by measurement. GC mode (Workstation vs Server, DATAS on/off) is decided by measurement in M7.

## Test harness

`tests/TsSharp.Baselines` mirrors `tsc/internal/testrunner` + `testutil/{harnessutil,tsbaseline}`:
- parse `// @option: value` directives (comma lists expand to multiple configurations, named like tsgo:
  `name(target=es5).errors.txt`), `// @filename:` splitting, `@link`, `@symlink`, `@currentDirectory`, libs;
- VFS rooted at `/.src/` with bundled lib files at `/.lib/`, exactly like the Go harness;
- produce `.errors.txt`, `.types`, `.symbols`, `.js`, `.js.map`, `.sourcemap.txt`, `.trace.json` into
  `artifacts/baselines/local/`, compare with `external/TypeScript/tsc/testdata/baselines/reference/`;
- write `docs/SCOREBOARD.md` (+ machine-readable `artifacts/scoreboard.json`) with per-kind pass counts, and
  a list of regressions vs the last committed scoreboard;
- crash isolation: a test that throws is recorded as a crash with the stack top, never stops the run.

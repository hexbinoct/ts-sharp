# Known differences from tsgo

Every baseline slot that does not match the reference, with its cause. Regenerate the numbers with
`dotnet run --project tests/TsSharp.Baselines -c Release -- run` (per-slot outcomes in
`artifacts/baselines/results.tsv`, totals in [SCOREBOARD.md](SCOREBOARD.md)). PLAN.md's M4 gate asks for `.symbols`,
`.types` and `.errors.txt` ≥ 99 % with every remaining failure triaged here.

State of 2026-12-23 (lane 31; 13,213 test files, 15,854 configurations): **one configuration** has non-matching slots
(invalid UTF-8, below). No other configuration fails.

| Cause | Configurations | Slots | Status |
|-------|---------------:|------:|--------|
| Content mapper host not ported | 0 (was 45) | — | Fixed by lane 17: all 45 `.contentmapper` slots and their other kinds pass |
| `checkorder=editorfirst` needs the language service | 0 (was 18) | — | Fixed by lane 31: all 72 slots pass |
| Invalid UTF-8 in the test file | 1 | 3 fail | Inherent to a UTF-16 port; accepted |

## Content mapper host (fixed; was 45 configurations: `compiler/contentMapper*`)

Lane 17 ported `tsc/internal/contentmapper` with the ipc/jsonrpc process host it uses, and the runner serves the
configured mappers in-process with the ported test mappers (`tests/TsSharp.Baselines/TestUtil/ContentMapperTest`, Go's
`testutil/contentmappertest`), as `harnessutil.CompileFilesEx` does. Every `compiler/contentMapper*` slot now matches,
including the `.contentmapper` baselines and the `.js.map` / `.sourcemap.txt` slots they held back.

## `checkorder=editorfirst` (fixed; was 18 configurations)

tsgo's harness (`harnessutil.makeEditorRequests`) asks the language service for signature help, inlay hints and hover
before it collects diagnostics or emits, to test that the order of queries does not change results. Lane 31 ported these
features and the requests (`tests/TsSharp.Baselines/Harness/EditorRequests.cs`). All four slots of each configuration match.

## Invalid UTF-8 (1 configuration: `compiler/regexInvalidUtf8WithUnicodeFlag`)

The test file contains raw invalid UTF-8 bytes. Go keeps them in its byte strings and prints them as `\xHH`; a .NET
string decodes them to U+FFFD. `.js`, `.types` and `.symbols` differ (`.errors.txt` matches); the ast oracle dump has
the same single difference (ORACLE.md), and so does the binary syntax tree of the API. Accepted as inherent.

## Execute baselines (`TsSharp.Baselines tsc --subfolder <name>`, lanes 18 and 19)

The execute baselines (testdata/baselines/reference/{tsc,tsbuild,tscWatch,tsbuildWatch}, inputs dumped by
tests/fixtures/tsccases) match byte-exactly for **775/775** cases: tsc 367/367, tsbuild 301/301, tscWatch 42/42,
tsbuildWatch 65/65 (watch cases run through the ported mock watch backend, as Go's harness does).

## Localization (lane 21)

No known differences. `--locale` values (and LSP locales) are parsed and matched by a port of golang.org/x/text
v0.44.0 (`src/TsSharp.Compiler/XText/Language`: language.Parse with its canonicalization and compact-tag round trip,
and language.Matcher), and the 13 translation tables are tsgo's own `loc/*.json.gz`, embedded byte for byte.
`tests/fixtures/localematch/matches.tsv` records what the Go library returns for 3,323 inputs (all 14 supported tags
in several spellings, every 2-letter language, regional and script variants, `und-*`, 3-letter and deprecated codes,
extensions, malformed and environment-style strings); the port matches every parsed tag, ok flag, matched index and
confidence. Not ported, because tsgo never reads them: the tag Matcher.Match returns (only its index and confidence
are computed), Compose/Builder, display names, and compact IDs other than the exact ones the round trip needs.

## File watching (fswatch, lanes 19 and 23)

Not visible in any baseline (the harness uses the mock backend), but the real `--watch` differs from tsgo here:

- **Backends.** All five are ported: inotify and fanotify (Linux), ReadDirectoryChangesW (Windows), FSEvents and kqueue
  (macOS; kqueue also FreeBSD). `Default()` chooses as tsgo does: fanotify on Linux when `fanotify_init` succeeds with
  the backend's flags (kernel ≥ 5.13, or CAP_SYS_ADMIN), inotify otherwise and per directory on filesystems fanotify
  cannot watch; FSEvents on macOS (kqueue if unavailable); kqueue on FreeBSD. Differences: fanotify is also reported
  unavailable on a CPU architecture whose `statfs` layout the port does not know (only x64, arm64, riscv64,
  loongarch64, ppc64le, s390x and 32-bit x86/arm are known), so `Default()` picks inotify there; kqueue is available
  only on 64-bit macOS and FreeBSD (the `struct kevent` / `struct stat` layouts it reads), and on OpenBSD, NetBSD and
  DragonFly BSD (no .NET runtime) `Default()` returns an unavailable kqueue watcher. **The kqueue and FSEvents
  backends have not been run.** The Windows backend passes all of watcher_test.go live since 2026-12-26; inotify and fanotify (including the forced
  FAN_MOVED_FROM/FAN_MOVED_TO fallback) pass all of watcher_test.go live.
- **Windows: who arms the first read.** Go does it on the goroutine that starts the watch. Windows cancels the pending I/O of a
  thread that ends, and threads end more often here, so the thread of the watch does it, and the caller waits for that.
- **fanotify/inotify dispatch.** An event is dispatched over a snapshot of the subscriptions keyed by its directory;
  Go ranges over the live slice, which the in-place filters of a directory removal may compact under it. Only differs
  if one event both removes and is delivered to subscriptions under the same key.
- **FSEvents threading.** tsgo copies each FSEvents callback payload on the dispatch-queue thread and hands it to a
  goroutine through a pipe (cgo-free FFI); the port runs the same event classification inside the callback.
- **Directory listing.** walkDir and kqueue's directory re-scan use .NET's directory enumeration instead of getdents /
  FindFirstFile / os.ReadDir (same entries, symlinked directories still reported as non-directories and never
  followed); kqueue sorts the re-scan by UTF-16 code unit, where os.ReadDir sorts by UTF-8 bytes (differs only between
  supplementary characters and U+E000–U+FFFF, and only in the order of the update events of one batch).
- **Output buffering.** tsgo's stdout is unbuffered; the CLI buffers it and flushes whenever the watch loop waits.

## Divergences that do not show in the corpus

- **Errors of the system when a file cannot be written** (TS5033, "Could not write file"). On Windows they have the words of tsgo
  ("open PATH: Access is denied."). On Linux and macOS they are still those of .NET ("Access to the path ... is denied").

- **U+FFFE in source text.** Go's internal symbol-name prefix is the invalid byte `\xFE`; the port uses U+FFFE. The
  printer escapes U+FFFE as `\uFFFD` (as Go prints `\xFE`), so a genuine U+FFFE character in a string literal also
  prints as `\uFFFD` where tsgo would print `\uFFFE`. No corpus test has one. For the same reason diagnostic
  message arguments (Go: `strings.ToValidUTF8`) and JSON strings (Go: jsonwire with AllowInvalidUTF8, e.g. in
  `.tsbuildinfo`) replace U+FFFE with U+FFFD, as Go replaces the stray `\xFE` byte; a genuine U+FFFE is replaced too.
- **UTF-16 vs UTF-8 lengths** in a few length limits (type-to-string truncation, template-literal size limit,
  `approximateLength`, the `< 100` node-text cutoff in non-null reporters): marked `// UTF16:`; only non-ASCII names
  near a limit can differ. See CHECKER.md "Manifest follow-ups".

- **Half characters in JSDoc text.** Go's JSDoc parser cuts some comments in the middle of a multi-byte white-space
  character (no-break space, U+2003, U+2028...) and keeps the stray bytes in the comment's text. UTF-16 has no such
  halves, so the text ends before the character. Found on 13 of 13,914 deliberately damaged files, none in the corpus.
- **Indentation after non-ASCII white space.** With block indentation, Go's `getBlockIndent` steps back by the byte size
  of the wrong character, and can fail with index -1. The port steps back one character (`DIVERGENCE` in Format/Indent.cs).

## Real projects (differential run, lane 22)

[DIFFERENTIAL.md](DIFFERENTIAL.md): tssharp vs tsgo 7.1.2 on eight open-source projects, 57 command lines, all
identical (exit code, `--pretty false` and `--pretty` output, every emitted file incl. `.tsbuildinfo`,
`--extendedDiagnostics` counts). The three differences it found were UTF-8 vs UTF-16 lengths or offsets (checker
assignment weights, `.tsbuildinfo` diagnostic positions, trace event positions) and are fixed.

## Language server (`--lsp`, lane L8)

What a client can see. What the project system will change is not listed here (docs/M8.md 5.2).

- **Stack traces.** After an exception in a request, tsgo sends its stack trace as telemetry, without anything that could
  identify the user. Ours has the format of .NET, with the same rule: only frames of our own code keep their name, and no
  frame has arguments or files. So the 3 baselines in `lsp/stackSanitizer` cannot match.
- **Exit.** The exit code is 0 after `shutdown` and `exit`, and 1 after `exit` alone, as the protocol asks for; tsgo always
  ends with 1. `exit` ends the server within a second even while `initialized` waits for an answer of the client; tsgo
  hangs then.
- **Cancellation.** A canceled request that waits behind others is answered at once. tsgo does not know it yet, forgets the
  cancellation, and handles the request in full later. Both are allowed.
- **Exceptions before a request runs.** An exception while the program for a request is made fails that request. In tsgo,
  a panic there ends the server.
- **After `shutdown`,** requests are answered with InvalidRequest, as the protocol asks for; tsgo still handles them.
- **Profiles.** `custom/saveHeapProfile`, the other profiling requests and `--pprofDir` have no counterpart: the requests
  fail, the option is ignored with a message.
- **Memory** is given back to the system when nothing has been asked for 5 seconds after much was allocated, or else after
  30 seconds. tsgo collects garbage after 30 seconds, but keeps the memory.

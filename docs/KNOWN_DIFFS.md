# Known differences from tsgo

Every baseline slot that does not match the reference, with its cause. Regenerate the numbers with
`dotnet run --project tests/TsSharp.Baselines -c Release -- run` (per-slot outcomes in
`artifacts/baselines/results.tsv`, totals in [SCOREBOARD.md](SCOREBOARD.md)). PLAN.md's M4 gate asks for `.symbols`,
`.types` and `.errors.txt` ≥ 99 % with every remaining failure triaged here.

State of 2026-12-21 (main after lane 15; 13,213 test files, 15,854 configurations): **64 configurations** have at least
one non-matching slot, and every one of them has one of the three causes below. No other configuration fails.

| Cause | Configurations | Slots | Status |
|-------|---------------:|------:|--------|
| Content mapper host not ported | 45 | 45 crash (`.contentmapper`), 113 fail, 23 fail-extra | Lane 17 (contentmapper + ipc + jsonrpc) |
| `checkorder=editorfirst` needs the language service | 18 | 72 crash | Open: needs `ls/` (M8) |
| Invalid UTF-8 in the test file | 1 | 3 fail | Inherent to a UTF-16 port; accepted |

## Content mapper host (45 configurations: `compiler/contentMapper*`)

`tsc/internal/contentmapper` (and the ipc/jsonrpc process host it uses) is still a shim
(`_Shims/TsOptions/ContentMapper.cs`, `_Shims/Compiler/ContentMapperHost.cs`), so programs that configure content
mappers crash or emit without the mapped files. This is also every remaining `.js.map` / `.sourcemap.txt` failure
(`contentMapperDeclarationEmit`, `contentMapperOutputExtensions`), which keeps those two kinds just under M5's 99 %.

## `checkorder=editorfirst` (18 configurations)

tsgo's harness (`harnessutil.makeEditorRequests`) queries the checker in editor order (hover, signature help, …)
through the language service before collecting diagnostics, to test order independence. The language service is not
ported (PLAN.md M8), so these configurations throw `NotImplementedException("port: …makeEditorRequests …")` and all
four slots (`.errors.txt`, `.js`, `.types`, `.symbols`) record a crash. The other check orders of the same tests
(default, reverse, isolated, typesfirst) pass.

Affected: circularBaseTypesCheckOrder, circularReturnThroughThisNarrowingCheckOrder, contextualThisAssertionCheckOrder,
exportAssignmentNestedVisibilityQueryOrder, getterReturnTypeQueryOrder, jsElementAccessAssignmentChainCheckOrder,
jsdocLinkImportElisionQueryOrder, jsdocLinkToTypeCheckOrder, methodOfObjectLiteralInGenericCallCheckOrder,
mixinMethodsReferringToAppliedClassCheckOrder, pipeCallbackInferenceCheckOrder, relationCycleNonMonotoneCheckOrder,
signatureHelpForCallInLoopCheckOrder, signatureHelpInNestedCallbackCheckOrder, signatureHelpInferenceQueryOrder,
signatureHelpReverseMappedArgumentCheckOrder, unusedTypeParameterQueryOrder, varianceCycleMeasuredFromAliasCheckOrder.

## Invalid UTF-8 (1 configuration: `compiler/regexInvalidUtf8WithUnicodeFlag`)

The test file contains raw invalid UTF-8 bytes. Go keeps them in its byte strings and prints them as `\xHH`; a .NET
string decodes them to U+FFFD. `.js`, `.types` and `.symbols` differ (`.errors.txt` matches); the ast oracle dump has
the same single difference (ORACLE.md). Accepted as inherent.

## Divergences that do not show in the corpus

- **U+FFFE in source text.** Go's internal symbol-name prefix is the invalid byte `\xFE`; the port uses U+FFFE. The
  printer escapes U+FFFE as `\uFFFD` (as Go prints `\xFE`), so a genuine U+FFFE character in a string literal also
  prints as `\uFFFD` where tsgo would print `\uFFFE`. No corpus test has one.
- **UTF-16 vs UTF-8 lengths** in a few length limits (type-to-string truncation, template-literal size limit,
  `approximateLength`, the `< 100` node-text cutoff in non-null reporters): marked `// UTF16:`; only non-ASCII names
  near a limit can differ. See CHECKER.md "Manifest follow-ups".

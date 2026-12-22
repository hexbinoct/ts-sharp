#!/bin/sh
# Regenerates cases.json (the tsc execute test definitions, for tests/TsSharp.Baselines/Tsc) from tsgo's
# tsc/internal/execute/tsctests. Usage: run.sh [<reference checkout>]
# Nothing is written into the reference checkout: runner.go is replaced with zz_runner.go.txt via `go test -overlay`.
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
REF=$(cd "${1:-$HERE/../../../external/TypeScript}" && pwd)
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
printf '{"Replace":{"%s/tsc/internal/execute/tsctests/runner.go":"%s/zz_runner.go.txt"}}' "$REF" "$HERE" > "$TMP/overlay.json"
cd "$REF/tsc"
TSC_CASES_OUT="$TMP/cases.jsonl" go test -count=1 -overlay "$TMP/overlay.json" ./internal/execute/tsctests/ > "$TMP/test.log" 2>&1 || { tail -50 "$TMP/test.log"; exit 1; }
python3 "$HERE/sortcases.py" "$TMP/cases.jsonl" "$HERE/cases.json"

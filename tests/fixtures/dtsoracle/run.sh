#!/bin/sh
# Regenerates cases.json and expected.txt from tsgo (see zz_dtsoracle_test.go.txt). Usage: run.sh [<reference checkout>]
# Nothing is written into the reference checkout: the harness is supplied with `go test -overlay`.
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
REF=$(cd "${1:-$HERE/../../../external/TypeScript}" && pwd)
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
python3 "$HERE/cases.py" "$REF"
printf '{"Replace":{"%s/tsc/internal/transformers/declarations/zz_dtsoracle_test.go":"%s/zz_dtsoracle_test.go.txt"}}' "$REF" "$HERE" > "$TMP/overlay.json"
cd "$REF/tsc"
DTS_CASES="$HERE/cases.json" DTS_OUT="$HERE/expected.txt" go test -count=1 -overlay "$TMP/overlay.json" -run TestZZDtsOracle ./internal/transformers/declarations/

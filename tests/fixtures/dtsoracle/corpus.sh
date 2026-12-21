#!/bin/sh
# Differential run over the test corpus (see corpus.py). Usage: corpus.sh <out-dir> [<reference checkout>]
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$1"
OUT=$(cd "$1" && pwd)
REF=$(cd "${2:-$HERE/../../../external/TypeScript}" && pwd)
python3 "$HERE/corpus.py" "$OUT" "$REF"
printf '{"Replace":{"%s/tsc/internal/transformers/declarations/zz_dtsoracle_test.go":"%s/zz_dtsoracle_test.go.txt"}}' "$REF" "$HERE" > "$OUT/overlay.json"
(cd "$REF/tsc" && DTS_CASES="$OUT/corpus.json" DTS_OUT="$OUT/corpus_expected.txt" go test -count=1 -overlay "$OUT/overlay.json" -run TestZZDtsOracle ./internal/transformers/declarations/)
cd "$HERE/../../.."
DTSCORPUS="$OUT" dotnet test --project tests/TsSharp.Tests/TsSharp.Tests.csproj --filter-class '*DeclarationsCorpusDiffTests*'

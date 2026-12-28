#!/bin/bash
# All checks of CONTRIBUTING.md and the comparisons with tsgo, for the commit that is checked out here. About 20 minutes on 4 cores. Linux.
#
#     bash scripts/verify_all.sh WORK        # the WORK folder of scripts/differential.py: bin/tsgo, src/<projects>
#
# Everything must pass, but for the files of docs/KNOWN_DIFFS.md. Logs: WORK/verify. Run it in a worktree of its own (with a link to external/ in it), so that
# nobody changes the files meanwhile. If others use the machine, put "python3 scripts/turns.py work" before the commands ("bench" for type-fest, which needs 7 GB).
# For a change of the garbage collector: also docs/GC-TESTS.md, and the compiler tests in a native program (-p:PublishAot=true -p:TsSharpGc=true).
set -o pipefail
W=$(realpath "${1:?WORK is missing}"); L=$W/verify; mkdir -p "$L"; rm -f "$L"/*.log; cd "$(dirname "$0")/.." || exit 1
B="dotnet run --no-build --project tests/TsSharp.Baselines -c Release --"
for c in Debug Release; do dotnet build TsSharp.slnx -v:q -nologo -m:2 -c $c 2>&1 | grep -E "Warn|Error|error" | sort -u | tr '\n' ' '; echo "$c build"; done
( dotnet test --no-build --project tests/TsSharp.Tests/TsSharp.Tests.csproj > "$L/unit.log" 2>&1; echo "unit tests:"; tail -5 "$L/unit.log" ) &
( for f in tsc tsbuild tscWatch tsbuildWatch; do $B tsc --subfolder $f 2>&1 | tail -1; done ) &
( $B run --max-parallel 2 --no-scoreboard > "$L/scoreboard.log" 2>&1; echo "compiler tests:"; tail -9 "$L/scoreboard.log" ) &
wait
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -m:2 -o "$W/bin/tssharp" -v:q -nologo 2>&1 | grep -E "error|warn"
python3 -I scripts/differential.py "$W" --skip-build --skip-fetch > "$L/differential.log" 2>&1; echo "differential: $(tail -1 "$L/differential.log")"
python3 scripts/gen_fourslash_tests.py 2>&1 | tail -1
dotnet build tests/TsSharp.Fourslash -c Release -v:q -nologo 2>&1 | grep -E "error|warn" | head -3
for m in "" "--server"; do echo "fourslash $m: $(dotnet run --no-build --project tests/TsSharp.Fourslash -c Release -- $m 2>&1 | grep 'All tests')"; done
echo "api: $(python3 -I scripts/api_diff.py "$W/bin/tsgo" "$W/bin/tssharp/tssharp" 2>&1 | grep requests)"

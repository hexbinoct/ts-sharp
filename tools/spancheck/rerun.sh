# Everything again on the final code of wip/span-checker-review: variants, then all checks. One step after the other.
R=F:/ru/myprojects/dec/ts-sharp; C=E:/claude-tmp/ts-sharp-windows/checker; W=E:/claude-tmp/ts-sharp-windows
REV=$(git -C $R rev-parse --short HEAD)
step() { echo "== $(date +%H:%M) $*"; }
step variants $REV
python -u $C/variants.py $REV no-tables no-hint no-list no-sort no-template 2>&1 | grep published
K=$C/wt/no-keys; git -C $K checkout -q --detach $REV && git -C $K reset -q --hard && python $C/nokeys.py $K && dotnet publish $K/src/TsSharp.Cli -c Release -r win-x64 -o $C/bin/no-keys -nologo -v:q && echo "no-keys: $REV with main's keyBuilder (nokeys.py)" > $C/bin/no-keys/variant.txt && echo "no-keys: published"
step build
dotnet build $R/TsSharp.slnx -c Release -v:q -nologo 2>&1 | grep -E "Warning\(s\)|Error\(s\)"
dotnet build $R/TsSharp.slnx -c Debug -v:q -nologo 2>&1 | grep -E "Warning\(s\)|Error\(s\)"
step unit tests debug
$R/artifacts/bin/TsSharp.Tests/debug/TsSharp.Tests.exe 2>&1 | grep -E "\[FAIL\]|Total:"
step unit tests release
$R/artifacts/bin/TsSharp.Tests/release/TsSharp.Tests.exe 2>&1 | grep -E "\[FAIL\]|Total:"
step scoreboard debug
dotnet run --project $R/tests/TsSharp.Baselines -c Debug --no-build -- run --no-scoreboard 2>&1 | tail -10
step scoreboard release
dotnet run --project $R/tests/TsSharp.Baselines -c Release --no-build -- run --no-scoreboard 2>&1 | tail -10
step execute
for s in tsc tsbuild tscWatch tsbuildWatch; do dotnet run --project $R/tests/TsSharp.Baselines -c Release --no-build -- tsc --subfolder $s 2>&1 | tail -1; done
step fourslash
dotnet run --project $R/tests/TsSharp.Fourslash -c Release --no-build 2>&1 | grep "All tests"
dotnet run --project $R/tests/TsSharp.Fourslash -c Release --no-build -- --server 2>&1 | grep "All tests"
step differential
bash $W/diff.sh $C/bin/new/tssharp.exe chk2
python -X utf8 $R/scripts/differential.py $W/d --skip-build --skip-fetch --only type-fest --tsgo $R/artifacts/tsgo/tsc.exe --tssharp $C/bin/new/tssharp.exe > $W/tf-chk2.log 2>&1; echo "type-fest: exit $?"; grep -E "^\| type-fest \| [a-z0-9-]+ \| \`" $W/tf-chk2.log | grep -vc identical
step compare variants
rm -f $C/compare2.log $C/compare2-tf.log
python -u $C/compare_all.py $C/compare2.log; grep -cE "^same" $C/compare2.log; grep -E "DIFFERENT|allocated" $C/compare2.log
python -u $C/compare_all.py $C/compare2-tf.log --type-fest; grep -E "DIFFERENT|allocated" $C/compare2-tf.log
step done

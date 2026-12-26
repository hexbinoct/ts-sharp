"""Which Debug-only check of wip/span-checker-review makes the stress tests slow? Builds the Debug test runner in a scratch
worktree with one check switched off at a time and times the 8 configurations that timed out.

python debugexp.py [sort|reset|hint|none ...]
"""
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("F:/ru/myprojects/dec/ts-sharp")
WT = Path("E:/claude-tmp/ts-sharp-windows/checker/wt/debugexp")
FILTER = r"(relationComplexitySharedCheckOrder|instantiationLimitsCheckOrder|instantiationCountSharedCheckOrder|flowLoopDepthCheckOrder|crossProductUnionIntersectionRepeatedPropDeclarationsNoOOM1)\.ts"
EDITS = {
    "sort": ("src/TsSharp.Compiler/Checker/TypeOrder.cs", "#if DEBUG\n        var want = types.ToArray();", "#if false\n        var want = types.ToArray();"),
    "reset": ("src/TsSharp.Compiler/Checker/TemporaryTypeSet.cs", "        Array.Clear(items);\n        items = new Type[items.Length];", "        Array.Clear(items);"),
    "hint": ("src/TsSharp.Compiler/Checker/Mapper.cs", "        System.Diagnostics.Debug.Assert(Array.IndexOf(sources, t) == i);\n", ""),
}

if not WT.exists():
    subprocess.run(["git", "worktree", "add", "-q", "--detach", str(WT), "HEAD"], cwd=REPO, check=True)
for name in sys.argv[1:] or ["none", "sort", "reset", "hint"]:
    subprocess.run(["git", "-C", str(WT), "checkout", "-q", "--", "src"], check=True)
    if name != "none":
        f, old, new = EDITS[name]
        p = WT / f
        s = p.read_text(encoding="utf-8")
        assert s.count(old) == 1, (name, old)
        p.write_text(s.replace(old, new), encoding="utf-8", newline="")
    b = subprocess.run(["dotnet", "build", str(WT / "tests/TsSharp.Baselines"), "-c", "Debug", "-v:q", "-nologo"], capture_output=True, text=True)
    assert "0 Error(s)" in b.stdout, b.stdout[-3000:]
    t = time.time()
    r = subprocess.run(["dotnet", "run", "--project", str(WT / "tests/TsSharp.Baselines"), "-c", "Debug", "--no-build", "--", "run",
                        "--reference", str(REPO / "external/TypeScript"), "--filter", FILTER, "--timeout", "900", "--max-parallel", "6"],
                       capture_output=True, text=True)
    line = next((l for l in r.stdout.splitlines() if "files," in l), r.stdout[-500:])
    print(f"without {name}: {time.time() - t:.0f} s; {line}", flush=True)
subprocess.run(["git", "-C", str(WT), "checkout", "-q", "--", "src"], check=True)

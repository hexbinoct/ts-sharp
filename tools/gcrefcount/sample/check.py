"""Compares what analyze says about the sample with what is known: python3 check.py WORKDIR LIBRARY ANALYZE"""
import pathlib
import re
import subprocess
import sys

here = pathlib.Path(__file__).resolve().parent
work, library, analyze = (pathlib.Path(p).resolve() for p in sys.argv[1:])
subprocess.run(["dotnet", "publish", here, "-c", "Release", "-r", "linux-x64", "-o", work / "out", f"-p:BaseIntermediateOutputPath={work}/obj/", f"-p:BaseOutputPath={work}/b/", "-v", "q"], check=True)
names = subprocess.run([sys.executable, here.parent / "names.py", work / "out/sample.dbg"], check=True, capture_output=True, text=True).stdout
(work / "names.txt").write_text(names)
subprocess.run(["timeout", "-s", "KILL", "20", work / "out/sample"], check=True, env={"DOTNET_GCPath": str(library), "TSGC_CENSUS_OUT": str(work / "dump"), "TSGC_CENSUS_AT": "1", "DOTNET_gcServer": "0"})

# class: objects made, freed by counting, freed if parents are not counted
N = 1000
EXPECTED = {"ListNode": (100, 100, 100), "PairNode": (2, 0, 0), "SelfNode": (1, 0, 0), "TailNode": (10, 0, 0), "TailCycle": (2, 0, 0), "FrontNode": (10, 10, 10),
            "FrontCycle": (2, 0, 0), "TreeNode": (15, 0, 15), "TableOwner": (1, 0, 0), "TableValue": (1, 0, 0), "LiveNode": (0, 0, 0)}
failed = False
for which, field in ((1, None), (2, "sample_TreeNode.Parent")):
    out = subprocess.run([analyze, work / "dump", work / "names.txt", "--exit", "--objects"] + (["--weak", field] if field else []), check=True, capture_output=True, text=True).stdout
    found = {m[1]: (int(m[2]), int(m[3])) for m in re.finditer(r"^= sample_(\w+) (\d+) (\d+)$", out, re.M)}
    for name, expected in EXPECTED.items():
        dead, freed = found.get(name, (0, 0))
        # The last few can still be on the stack.
        ok = abs(dead - expected[0] * N) <= expected[0] and abs(freed - expected[which] * N) <= expected[which]
        failed |= not ok
        print(f"{name:12} dead {dead:7} freed {freed:7} expected {expected[0] * N:7} {expected[which] * N:7} {'ok' if ok else 'WRONG'}")
sys.exit(failed)

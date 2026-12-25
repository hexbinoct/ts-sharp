#!/usr/bin/env python3
"""Live heap of the compiler on one scripts/bench.py project case (docs/LIVE-HEAP.md):

    dotnet build tools/heapprobe -c Release && dotnet build tools/heapwalk -c Release
    python3 scripts/live_heap.py curve --projects WORKDIR/src typescript6 compiler-noemit out.txt [--step 20]
    python3 scripts/live_heap.py dump  --projects WORKDIR/src typescript6 compiler-noemit out.txt --stop 385 [--flat]

curve writes "allocated MB, live MB" after a forced full collection at each step, and the maximum in the first line. dump stops
the process when that many MB have been allocated, and writes what is on the heap (tools/heapwalk). Take the stop from the curve,
a little before the total: a process that has already finished has nothing to show. --parallel: without --singleThreaded.
WORKDIR is the one of scripts/differential.py. The machine's load does not change these numbers.
"""
import argparse
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import bench  # noqa: E402

REPO = Path(__file__).resolve().parent.parent


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("mode", choices=["curve", "dump"])
    ap.add_argument("project")
    ap.add_argument("case")
    ap.add_argument("out", type=Path)
    ap.add_argument("--projects", type=Path, required=True)
    ap.add_argument("--probe", type=Path, default=REPO / "artifacts/bin/heapprobe/release/heapprobe.dll")
    ap.add_argument("--walk", type=Path, default=REPO / "artifacts/bin/heapwalk/release/heapwalk.dll")
    ap.add_argument("--step", type=int, default=20)
    ap.add_argument("--stop", type=int)
    ap.add_argument("--flat", action="store_true")
    ap.add_argument("--parallel", action="store_true")
    a = ap.parse_args()
    if a.mode == "dump" and not a.stop:
        ap.error("dump needs --stop MB")
    c = next(c for p in bench.PROJECTS if p["name"] == a.project for c in p["cases"] if c["id"] == a.case)
    scratch = Path(tempfile.mkdtemp(prefix="live-heap-"))
    try:
        run, ready = scratch / "run", scratch / "ready"
        bench.copy_tree(a.projects.resolve() / a.project, run)
        env = dict(os.environ, DOTNET_GCgen0size="0x4000000")
        if a.mode == "curve":
            env.update(HP_CURVE=str(a.out.resolve()), HP_STEP=str(a.step))
        else:
            env.update(HP_STOP=str(a.stop), HP_READY=str(ready))
        cmd = ["dotnet", str(a.probe.resolve()), *c["args"], *([] if a.parallel else ["--singleThreaded"])]
        p = subprocess.Popen(cmd, cwd=run / c["cwd"], env=env, stdout=subprocess.DEVNULL)
        if a.mode == "dump":
            while not ready.exists() and p.poll() is None:
                time.sleep(0.05)
            if p.poll() is not None:
                print("the compiler finished before the stop: choose a smaller --stop", file=sys.stderr)
                return 1
            time.sleep(0.3)
            subprocess.run(["dotnet", str(a.walk.resolve()), str(p.pid), str(a.out.resolve()), *(["--flat"] if a.flat else [])], check=True)
            p.kill()
        p.wait()
        if a.mode == "curve":
            print(a.out.read_text().splitlines()[0])
        return 0
    finally:
        shutil.rmtree(scratch, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
"""Compares two builds of the compiler on the projects of scripts/bench.py: the text they print, the exit code and every file.

    python3 scripts/same_output.py --projects WORKDIR/src OLD/tssharp NEW/tssharp [--only ky,yjs-ts7]

Both run in a copy at the same path, one after the other. Says "same" or lists the first files that differ. It is a quick check
while working, not a replacement for scripts/differential.py, which compares with tsgo. A build with several projects at a time
can differ from itself in vscode-languageserver-node, which is why its case has --builders 1.
"""

from __future__ import annotations

import argparse
import hashlib
import os
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import bench  # noqa: E402


def run(binary: Path, pristine: Path, scratch: Path, case: dict) -> dict[str, str]:
    """Runs one case in a fresh copy; returns the hash of each file, and of the output."""
    rundir = scratch / "run"
    bench.rmtree(rundir)
    bench.copy_tree(pristine, rundir)
    r = subprocess.run([str(binary), *case["args"], "--pretty", "false"], cwd=rundir / case["cwd"], stdout=subprocess.PIPE,
                       stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
    files = {"(printed text)": hashlib.sha256(r.stdout).hexdigest(), "(exit code)": str(r.returncode)}
    for dirpath, _, names in os.walk(rundir):  # does not follow links to directories
        for name in names:
            path = Path(dirpath) / name
            if path.is_file():
                files[str(path.relative_to(rundir))] = hashlib.sha256(path.read_bytes()).hexdigest()
    bench.rmtree(rundir)
    return files


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--projects", type=Path, required=True)
    ap.add_argument("old", type=Path)
    ap.add_argument("new", type=Path)
    ap.add_argument("--only", help="comma-separated names of projects")
    args = ap.parse_args()
    only = set(args.only.split(",")) if args.only else None
    failed = False
    with tempfile.TemporaryDirectory(prefix="same-output-") as tmp:
        for project in bench.PROJECTS:
            pristine = args.projects.resolve() / project["name"]
            if only and project["name"] not in only or not pristine.exists():
                continue
            for case in project["cases"]:
                old, new = (run(b.resolve(), pristine, Path(tmp), case) for b in (args.old, args.new))
                differ = sorted(k for k in old.keys() | new.keys() if old.get(k) != new.get(k))
                failed |= bool(differ)
                print(f"{'DIFFERENT' if differ else 'same'}  {project['name']} {case['id']} (exit {old['(exit code)']})", flush=True)
                for name in differ[:5]:
                    print(f"    {name}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
"""Compares everything that two builds of tssharp write, byte for byte, on the projects of scripts/differential.py:

    python3 scripts/compare_builds.py --projects WORKDIR/src OLD/tssharp NEW/tssharp [--only ky,ts6] [--type-fest]

Each command runs once per build in a fresh copy of the project, at the same path. Compared are the exit code, the output and
every file afterwards, outside node_modules and .git. Cases with --extendedDiagnostics also compare the numbers of types, symbols and instantiations, and
print the bytes that each build allocated, which hardly differ from run to run. A change to speed or memory has to pass this
before anything else. The comparison with tsgo is scripts/differential.py. type-fest needs 7 GB, so it only runs on request.
"""
import argparse
import hashlib
import re
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import differential as diff  # noqa: E402  (copying and deleting that work on Windows too)

STATS = ["--extendedDiagnostics", "--singleThreaded"]
CASES = [
    ("ts6", "typescript6", ["-p", "src/compiler", "--emitDeclarationOnly", "false", "--outDir", "o", *STATS]),
    ("ts6-build", "typescript6", ["-b", "src"]),
    ("react-hook-form", "react-hook-form-tests", ["-p", ".", "--noEmit", "false", *STATS]),
    ("vscode-languageserver", "vscode-languageserver-node-ts7", ["-b", "tsconfig.json", "--builders", "1"]),
    ("yjs", "yjs-ts7", ["-p", ".", "--noEmit", "false"]),
    ("ky", "ky", ["-p", "tsconfig.dist.json"]),
    ("class-validator", "class-validator-ts7", ["-p", "tsconfig.json", "--outDir", "o"]),
    ("zustand", "zustand", ["-p", "tsconfig.json", "--noEmit", "false", "--declaration", "--outDir", "o"]),
    ("type-fest", "type-fest", ["-p", ".", "--noEmit", "false", "--declaration", "--rootDir", ".", "--outDir", "o", *STATS]),
]
# Times and memory differ from run to run; the column of the numbers depends on the longest one.
VOLATILE = re.compile(rb"^.*(?: time|Memory [a-z]+): .*\n", re.M)
COLUMN = re.compile(rb"^([A-Z][a-z]+): +", re.M)


def run(binary: Path, source: Path, args: list[str], scratch: Path) -> tuple[dict[str, str], str]:
    # Without .git; files in node_modules are hard links, which no compiler writes to. On Windows, git's files are read-only,
    # and a junction such as yjs's link to itself must not be followed.
    if scratch.exists():
        diff.remove_tree(scratch)
    diff.copy_tree(source, scratch)
    p = subprocess.run([str(binary), *args], cwd=scratch, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    allocated = re.search(rb"^Memory allocs: +(\d+)", p.stdout, re.M)
    text = COLUMN.sub(rb"\1: ", VOLATILE.sub(b"", p.stdout)) if "--extendedDiagnostics" in args else p.stdout
    files = {"(exit code)": str(p.returncode), "(output)": hashlib.sha1(text).hexdigest()}
    for rel, f in sorted(diff.tree_files(scratch).items()):  # all but node_modules, .git and links
        files[rel] = hashlib.sha1(f.read_bytes()).hexdigest()
    diff.remove_tree(scratch)
    return files, f"{int(allocated.group(1)) / 1e6:,.0f} MB" if allocated else ""


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--projects", type=Path, required=True)
    ap.add_argument("--only", default="", help="names of cases, separated by commas")
    ap.add_argument("--type-fest", action="store_true")
    ap.add_argument("old", type=Path)
    ap.add_argument("new", type=Path)
    args = ap.parse_args()
    only = set(filter(None, args.only.split(",")))
    different = 0
    with tempfile.TemporaryDirectory(prefix="compare-builds-") as tmp:
        for name, project, command in CASES:
            if only and name not in only or name == "type-fest" and not (args.type_fest or name in only):
                continue
            (a, old), (b, new) = (run(binary.resolve(), args.projects.resolve() / project, command, Path(tmp) / "run")
                                  for binary in (args.old, args.new))
            changed = [f for f in sorted(a.keys() | b.keys()) if a.get(f) != b.get(f)]
            different += bool(changed)
            print(f"{'DIFFERENT' if changed else 'same'}  {name}: exit {b['(exit code)']}, {len(b) - 2} files"
                  + (f", allocated {old} -> {new}" if old else "") + "".join(f"\n    {f}" for f in changed[:10]), flush=True)
    return 1 if different else 0


if __name__ == "__main__":
    sys.exit(main())

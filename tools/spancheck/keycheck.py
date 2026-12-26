"""Compile each project with the KEYCHECK build and collect its report of cache keys.

python keycheck.py EXE OUT.log [names...]
"""
import glob
import os
import subprocess
import sys
import time

ROOT = "E:/claude-tmp/ts-sharp-windows"
CASES = [
    ("ky", ["-p", "tsconfig.dist.json"]),
    ("ky", ["-p", "tsconfig.test.json"]),
    ("zustand", ["-p", "."]),
    ("class-validator-ts7", ["-p", "."]),
    ("yjs-ts7", ["-p", "."]),
    ("react-hook-form", ["-p", "."]),
    ("react-hook-form-tests", ["-p", "."]),
    ("vscode-languageserver-node-ts7", ["-p", "client/src/node/tsconfig.json"]),
    ("vscode-languageserver-node-ts7", ["-p", "server/src/node/tsconfig.json"]),
    ("typescript6", ["-p", "src/compiler"]),
    ("typescript6", ["-p", "src/services"]),
    ("type-fest", ["-p", "."]),
]


def find(name):
    hits = [d for d in glob.glob(f"{ROOT}/[abcd]/src/{name}") if os.path.isdir(d)]
    assert len(hits) == 1, (name, hits)
    return hits[0]


def main():
    exe, out = sys.argv[1], sys.argv[2]
    only = set(sys.argv[3:])
    with open(out, "a", encoding="utf-8") as log:
        for name, args in CASES:
            if only and name not in only:
                continue
            cwd = find(name)
            cmd = [exe, *args, "--noEmit", "--pretty", "false"]
            t = time.time()
            p = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, encoding="utf-8", errors="replace")
            lines = [l for l in p.stderr.splitlines() if l.startswith("KEYCHECK")]
            log.write(f"{name} {' '.join(args)}: exit {p.returncode}, {time.time() - t:.0f} s, "
                      f"{len(p.stdout.splitlines())} lines of diagnostics\n")
            for l in lines:
                log.write("  " + l + "\n")
            if not lines:
                log.write("  no report; stderr: " + p.stderr[-2000:] + "\n")
            log.flush()


main()

"""Regenerate diagnosticwriter-oracle.json.gz from the Go reference implementation.

The oracle imports tsgo's internal/ packages (ast, diagnostics, diagnosticwriter, ...), so main.go.txt is copied to
<reference>/tsc/cmd/tssharp-dworacle/main.go, built inside the reference module (like scripts/build_oracle.py does
with tools/oracle), and the copy is deleted again afterwards, leaving the reference checkout untouched. The cases come
from gen_cases.py; the gzipped file holds both the cases and Go's outputs. DiagnosticWriterOracleTests replays it.

Usage: python regenerate.py
Requires Go (>= 1.26).
"""
import gzip
import json
import os
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", "..", ".."))
CANDIDATES = [
    os.path.join(REPO, "external", "TypeScript", "tsc"),
    # git worktrees live elsewhere; fall back to the main checkout's reference copy.
    "F:/ru/myprojects/dec/ts-sharp/external/TypeScript/tsc",
]


def main() -> None:
    tsc = next((c for c in CANDIDATES if os.path.isdir(os.path.join(c, "internal", "diagnosticwriter"))), None)
    if tsc is None:
        sys.exit("reference checkout not found (external/TypeScript)")
    dest = os.path.join(tsc, "cmd", "tssharp-dworacle")
    work = tempfile.mkdtemp(prefix="dw-oracle-")
    try:
        if os.path.exists(dest):
            shutil.rmtree(dest)
        os.makedirs(dest)
        shutil.copyfile(os.path.join(HERE, "main.go.txt"), os.path.join(dest, "main.go"))
        exe = os.path.join(work, "dworacle.exe" if os.name == "nt" else "dworacle")
        try:
            subprocess.run(["go", "-C", tsc, "build", "-o", exe, "./cmd/tssharp-dworacle"], check=True)
        finally:
            shutil.rmtree(dest, ignore_errors=True)

        cases = os.path.join(work, "cases.json")
        expected = os.path.join(work, "expected.json")
        subprocess.run([sys.executable, os.path.join(HERE, "gen_cases.py"), cases], check=True)
        subprocess.run([exe, cases, expected], check=True)

        with open(cases, encoding="utf-8") as fh:
            data = json.load(fh)
        with open(expected, encoding="utf-8") as fh:
            results = json.load(fh)
        assert len(results["cases"]) == len(data["cases"])
        for case, result in zip(data["cases"], results["cases"]):
            assert case["name"] == result["name"]
            case["expected"] = result["out"]
        for case, result in zip(data["clearScreen"], results["clearScreen"]):
            case["expected"] = result
        data["spaces"] = results["spaces"]
        payload = json.dumps(data, ensure_ascii=False, separators=(",", ":"), sort_keys=True).encode("utf-8")
        with open(os.path.join(HERE, "diagnosticwriter-oracle.json.gz"), "wb") as fh:
            fh.write(gzip.compress(payload, 9, mtime=0))
        print(f"wrote {len(data['cases'])} cases, {len(data['clearScreen'])} clear-screen cases")
    finally:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    main()

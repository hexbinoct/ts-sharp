"""Regenerate tspath-oracle.json.gz from the Go reference implementation.

Copies tsc/internal/{tspath,stringutil} (non-test files) from the reference checkout into a temporary Go module,
builds main.go.txt against it, runs it on the cases produced by gen_cases.py and writes the gzipped results next to
this script. TsPathOracleTests replays the file.

Usage: python regenerate.py [seed nstrings npairs]
Defaults reproduce the committed file (seed 20261221, 260 strings, 1800 pair cases).
Requires Go (>= 1.26). Generic methods (Go 1.27) are stripped from the copy; the oracle does not use them.
"""
import gzip
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", "..", ".."))
CANDIDATES = [
    os.path.join(REPO, "external", "TypeScript", "tsc", "internal"),
    # git worktrees live elsewhere; fall back to the main checkout's reference copy.
    "F:/ru/myprojects/dec/ts-sharp/external/TypeScript/tsc/internal",
]


def main() -> None:
    src = next((c for c in CANDIDATES if os.path.isdir(os.path.join(c, "tspath"))), None)
    if src is None:
        sys.exit("reference checkout not found (external/TypeScript)")
    work = tempfile.mkdtemp(prefix="tspath-oracle-")
    try:
        for pkg in ("tspath", "stringutil"):
            out = os.path.join(work, pkg)
            os.makedirs(out)
            for name in os.listdir(os.path.join(src, pkg)):
                if not name.endswith(".go") or name.endswith("_test.go") or name == "generate.go":
                    continue
                with open(os.path.join(src, pkg, name), encoding="utf-8") as f:
                    text = f.read()
                text = text.replace("github.com/microsoft/TypeScript/tsc/internal/", "oracle/")
                if pkg == "tspath":
                    text = re.sub(r"\nfunc \([a-z]+ [A-Za-z]+\) ForEachAncestorDirectory\[T any\]\(.*?\n}\n", "\n", text, flags=re.S)
                    text = re.sub(r"\nfunc ForEachAncestorDirectoryPathStoppingAtGlobalCache\[T any\]\(.*?\n}\n", "\n", text, flags=re.S)
                with open(os.path.join(out, name), "w", encoding="utf-8", newline="\n") as f:
                    f.write(text)
        with open(os.path.join(work, "go.mod"), "w", newline="\n") as f:
            f.write("module oracle\n\ngo 1.26\n")
        shutil.copyfile(os.path.join(HERE, "main.go.txt"), os.path.join(work, "main.go"))
        exe = os.path.join(work, "oracle.exe" if os.name == "nt" else "oracle")
        subprocess.run(["go", "-C", work, "build", "-o", exe, "."], check=True)

        cases = os.path.join(work, "cases.json")
        expected = os.path.join(work, "expected.json")
        subprocess.run([sys.executable, os.path.join(HERE, "gen_cases.py"), cases, *sys.argv[1:]], check=True)
        subprocess.run([exe, cases, expected], check=True)

        with open(expected, encoding="utf-8") as f:
            data = json.load(f)
        payload = json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        with open(os.path.join(HERE, "tspath-oracle.json.gz"), "wb") as f:
            f.write(gzip.compress(payload, 9, mtime=0))
        print(f"wrote {len(data)} cases")
    finally:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    main()

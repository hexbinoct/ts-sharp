"""Translate TypeScript's fourslash tests from Go to C#, into tests/TsSharp.Fourslash/Generated (not committed).

Run it after fetching a new reference, then build and run tests/TsSharp.Fourslash. The translator is tools/fourslash, in
Go, because it needs Go's type checker; it takes about 5 s. It fails when it meets Go code it does not know:
teach it to emit.go, or translate that function by hand (tools/fourslash/handwritten.txt).

Usage: python scripts/gen_fourslash_tests.py [--reference PATH]
"""
import argparse
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from fetch_reference import DEFAULT_TAG  # noqa: E402
from tsref import REPO, find_reference  # noqa: E402

ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
ap.add_argument("--reference", help="TypeScript checkout (default: external/TypeScript)")
args = ap.parse_args()
sys.exit(subprocess.run(
    ["go", "run", ".",
     "-tsc", str(find_reference(args.reference) / "tsc"),
     "-out", str(REPO / "tests/TsSharp.Fourslash/Generated"),
     "-version", DEFAULT_TAG],
    cwd=REPO / "tools/fourslash").returncode)

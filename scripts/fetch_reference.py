"""Clone the reference TypeScript checkout (Go compiler + test corpus) into external/TypeScript.

Usage: python scripts/fetch_reference.py [--tag v7.1.2]
"""
import argparse
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
DEFAULT_TAG = "v7.1.2"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--tag", default=DEFAULT_TAG)
    args = ap.parse_args()
    dest = ROOT / "external" / "TypeScript"
    if dest.exists():
        tag = subprocess.run(["git", "-C", str(dest), "describe", "--tags", "--exact-match"],
                             capture_output=True, text=True).stdout.strip()
        print(f"{dest} already exists (at {tag or 'unknown tag'}); delete it to re-fetch.")
        return 0 if tag == args.tag else 1
    dest.parent.mkdir(parents=True, exist_ok=True)
    return subprocess.call(["git", "clone", "-c", "core.longpaths=true", "-c", "core.autocrlf=false", "--depth", "1", "--branch", args.tag,
                            "https://github.com/microsoft/TypeScript.git", str(dest)])


if __name__ == "__main__":
    sys.exit(main())

"""Build the Go oracle (tools/oracle) inside the reference checkout.

The oracle imports tsgo's internal/ packages, so it must be compiled as part of the reference
module: tools/oracle/*.go is copied to <reference>/tsc/cmd/tssharp-oracle/ (the only place in
the reference checkout that ts-sharp writes to) and built with
    go -C <reference>/tsc build -o <repo>/artifacts/oracle/tssharp-oracle.exe ./cmd/tssharp-oracle

Usage: python scripts/build_oracle.py [--reference PATH] [--out PATH]
"""
import argparse
import pathlib
import shutil
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from tsref import REPO, find_reference  # noqa: E402


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--reference")
    ap.add_argument("--out", default=str(REPO / "artifacts" / "oracle" / "tssharp-oracle.exe"))
    args = ap.parse_args()

    ref = find_reference(args.reference)
    src = REPO / "tools" / "oracle"
    dest = ref / "tsc" / "cmd" / "tssharp-oracle"
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)
    for f in sorted(src.glob("*.go")):
        shutil.copyfile(f, dest / f.name)

    out = pathlib.Path(args.out).resolve()
    out.parent.mkdir(parents=True, exist_ok=True)
    cmd = ["go", "-C", str(ref / "tsc"), "build", "-o", str(out), "./cmd/tssharp-oracle"]
    print(" ".join(cmd))
    rc = subprocess.call(cmd)
    if rc == 0:
        print(f"built {out}")
    return rc


if __name__ == "__main__":
    sys.exit(main())

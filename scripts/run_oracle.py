"""Run the Go oracle over the test corpus.

Writes <out>/{tokens,ast,parsediag,bind,parents,manifest}/<suite>/<case>.txt, <out>/configs/<suite>.txt,
<out>/summary.txt and <out>/test-output.log (see docs/ORACLE.md). Default out: artifacts/oracle.

Usage: python scripts/run_oracle.py [--modes tokens,ast,parsediag,bind,parents,program] [--suites compiler,conformance]
                                    [--filter REGEX] [-j N] [--no-libs] [--files DIR] [--out DIR] [--build]
Mode "format" (formatter edits, large) runs only if it is named in --modes.
"""
import argparse
import pathlib
import shutil
import subprocess
import sys
import time

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from tsref import REPO  # noqa: E402

ORACLE = REPO / "artifacts" / "oracle" / "tssharp-oracle.exe"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--modes", default="tokens,ast,parsediag,bind,parents,program")
    ap.add_argument("--suites", default="compiler,conformance")
    ap.add_argument("--filter", default="")
    ap.add_argument("-j", type=int, default=0)
    ap.add_argument("--no-libs", action="store_true")
    ap.add_argument("--out", default=str(REPO / "artifacts" / "oracle"))
    ap.add_argument("--files", help="also dump the source files below this directory (suite files)")
    ap.add_argument("--build", action="store_true", help="run scripts/build_oracle.py first")
    ap.add_argument("--keep", action="store_true", help="do not delete previous dumps in --out")
    args = ap.parse_args()

    if args.build or not ORACLE.exists():
        rc = subprocess.call([sys.executable, str(REPO / "scripts" / "build_oracle.py")])
        if rc != 0:
            return rc
    out = pathlib.Path(args.out).resolve()
    if not args.keep:
        for d in ["tokens", "ast", "parsediag", "bind", "parents", "format", "manifest", "configs"]:
            if (out / d).exists():
                shutil.rmtree(out / d)
    cmd = [str(ORACLE), "-out", str(out), "-modes", args.modes, "-suites", args.suites]
    if args.filter:
        cmd += ["-filter", args.filter]
    if args.j:
        cmd += ["-j", str(args.j)]
    if args.files:
        cmd += ["-files", args.files]
    if args.no_libs:
        cmd += ["-libs=false"]
    print(" ".join(cmd), flush=True)
    t0 = time.time()
    rc = subprocess.call(cmd)
    dt = time.time() - t0
    total = sum(f.stat().st_size for f in out.rglob("*.txt") if f.is_file())
    count = sum(1 for _ in out.rglob("*.txt"))
    print(f"oracle exit={rc} wall={dt:.1f}s files={count} size={total / 1e6:.1f} MB")
    return rc


if __name__ == "__main__":
    sys.exit(main())

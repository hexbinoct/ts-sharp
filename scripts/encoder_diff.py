"""Compare the binary syntax trees of the API with Go's, byte for byte (by their hashes).

    dotnet build tests/TsSharp.Baselines -c Release
    python scripts/encoder_diff.py [--out DIR] [PATH...]      # files or folders; default: all of the reference checkout

The Go side is tools/apioracle, built with an overlay, so that nothing is written into the reference checkout.
See EncodeCommand.cs for what is hashed.
"""
import argparse
import json
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from tsref import REPO, find_reference  # noqa: E402

EXTENSIONS = {".ts", ".tsx", ".js", ".jsx", ".mts", ".cts", ".mjs", ".cjs", ".json"}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--reference")
    ap.add_argument("--out", default=str(REPO / "artifacts" / "encoder"))
    ap.add_argument("paths", nargs="*")
    args = ap.parse_args()
    ref = find_reference(args.reference).resolve()  # a link would not match the overlay
    out = pathlib.Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)

    overlay = {str(ref / "tsc" / "cmd" / "tssharp-apioracle" / f.name): str(f) for f in (REPO / "tools" / "apioracle").glob("*.go")}
    (out / "overlay.json").write_text(json.dumps({"Replace": overlay}))
    oracle = out / "tssharp-apioracle"
    if subprocess.call(["go", "-C", str(ref / "tsc"), "build", "-overlay", str(out / "overlay.json"), "-o", str(oracle), "./cmd/tssharp-apioracle"]) != 0:
        return 1

    files = []
    for path in map(pathlib.Path, args.paths or [ref / "tsc" / "testdata" / d for d in ("tests", "fixtures", "baselines/reference/compiler")] + [ref / "tsc" / "internal" / "bundled", ref / "packages", ref / "tools"]):
        files += [path] if path.is_file() else [f for f in path.rglob("*") if f.suffix in EXTENSIONS and f.is_file()]
    names = "\n".join(sorted(f.resolve().as_posix() for f in files)) + "\n"
    ours = REPO / "artifacts" / "bin" / "TsSharp.Baselines" / "release" / "TsSharp.Baselines"
    results = [subprocess.run(command, input=names, capture_output=True, text=True, check=True).stdout.splitlines() for command in ([str(oracle)], [str(ours), "encode"])]
    differences = [(go, cs) for go, cs in zip(*results, strict=True) if go != cs]
    for go, cs in differences[:20]:
        columns = [name for name, a, b in zip(("nodes", "source file", "statements", "decoded"), go.split(" ")[-4:], cs.split(" ")[-4:]) if a != b]
        print(f"{go.split(' ')[0]}: {', '.join(columns)}")
    nodes = sum(int(line.rsplit(" ", 4)[1]) for line in results[0] if line.count(" ") >= 4 and line.rsplit(" ", 4)[1].isdigit())
    failed = sum(line.endswith((" panic", " unreadable")) for line in results[0])
    print(f"{len(files)} files, {nodes} nodes, {len(differences)} differences ({failed} files that Go does not encode)")
    return 1 if differences else 0


if __name__ == "__main__":
    sys.exit(main())

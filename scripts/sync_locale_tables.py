"""Copy the localized diagnostic tables from the reference checkout into src/TsSharp.Compiler/Diagnostics/Loc.

Source: <reference>/tsc/internal/diagnostics/loc/*.json.gz, the gzip-compressed runtime tables that tsgo embeds
(loc_generated.go). They are copied byte for byte and embedded as resources "loc/<name>.json.gz" (see
TsSharp.Compiler.csproj); Diagnostics/LocGenerated.cs is the port of loc_generated.go that reads them. The
*.generated.json handbacks they are built from are not copied: tests read them from the reference checkout.

Usage: python scripts/sync_locale_tables.py [--reference PATH] [--check]
"""
import argparse
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from tsref import REPO, find_reference  # noqa: E402

DEST = REPO / "src" / "TsSharp.Compiler" / "Diagnostics" / "Loc"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--reference")
    ap.add_argument("--check", action="store_true", help="only verify the copy is up to date")
    args = ap.parse_args()

    src = find_reference(args.reference) / "tsc" / "internal" / "diagnostics" / "loc"
    names = sorted(p.name for p in src.iterdir() if p.is_file() and p.name.endswith(".json.gz"))
    if not names:
        raise SystemExit(f"no *.json.gz in {src}")
    have = sorted(p.name for p in DEST.iterdir()) if DEST.is_dir() else []

    if args.check:
        stale = [] if have == names else ["file list"]
        stale += [n for n in names if not (DEST / n).is_file() or (DEST / n).read_bytes() != (src / n).read_bytes()]
        if stale:
            print("out of date: " + ", ".join(stale[:10]))
            return 1
        print(f"locale tables up to date ({len(names)} files)")
        return 0

    DEST.mkdir(parents=True, exist_ok=True)
    for n in have:
        if n not in names:
            (DEST / n).unlink()
    for n in names:
        (DEST / n).write_bytes((src / n).read_bytes())
    print(f"copied {len(names)} locale tables to {DEST.relative_to(REPO)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

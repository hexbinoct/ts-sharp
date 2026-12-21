"""Diff two oracle dump trees (ours vs the Go oracle) for one mode.

Usage: python scripts/oracle_diff.py <mode> <ours-dir> <oracle-dir> [--first N] [--context N]
                                     [--max-lines N] [--filter REGEX] [--list-different FILE]

<ours-dir> / <oracle-dir> may be either the root of a dump (containing <mode>/<suite>/...) or the
<mode> folder itself. Files are compared byte for byte; the summary counts identical, different,
missing (in oracle, not in ours) and extra (in ours, not in oracle) files, per suite, and prints a
unified diff of the first N different files. Exit code 0 only if there are no differences or
missing files.
"""
import argparse
import difflib
import pathlib
import re
import sys
from collections import Counter


def mode_root(d: str, mode: str) -> pathlib.Path:
    p = pathlib.Path(d).resolve()
    if (p / mode).is_dir():
        return p / mode
    if p.name == mode and p.is_dir():
        return p
    raise SystemExit(f"{p} contains no '{mode}' dump folder")


def files_under(root: pathlib.Path) -> dict[str, pathlib.Path]:
    return {f.relative_to(root).as_posix(): f for f in root.rglob("*.txt") if f.is_file()} if root.is_dir() else {}


def first_difference_line(a: list[str], b: list[str]) -> int:
    for i, (x, y) in enumerate(zip(a, b)):
        if x != y:
            return i
    return min(len(a), len(b))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("mode")
    ap.add_argument("ours")
    ap.add_argument("oracle")
    ap.add_argument("--first", type=int, default=5, help="number of differing files to show")
    ap.add_argument("--context", type=int, default=3)
    ap.add_argument("--max-lines", type=int, default=40, help="max diff lines shown per file")
    ap.add_argument("--filter", default="", help="regex on the relative path (suite/case.txt)")
    ap.add_argument("--list-different", help="write the relative paths of all differing files here")
    args = ap.parse_args()

    ours_root = mode_root(args.ours, args.mode)
    oracle_root = mode_root(args.oracle, args.mode)
    ours = files_under(ours_root)
    oracle = files_under(oracle_root)
    rx = re.compile(args.filter) if args.filter else None
    if rx:
        ours = {k: v for k, v in ours.items() if rx.search(k)}
        oracle = {k: v for k, v in oracle.items() if rx.search(k)}

    stats: dict[str, Counter] = {}
    different: list[str] = []
    for rel in sorted(oracle):
        suite = rel.split("/", 1)[0]
        c = stats.setdefault(suite, Counter())
        mine = ours.get(rel)
        if mine is None:
            c["missing"] += 1
        elif mine.read_bytes() == oracle[rel].read_bytes():
            c["identical"] += 1
        else:
            c["different"] += 1
            different.append(rel)
    for rel in sorted(set(ours) - set(oracle)):
        stats.setdefault(rel.split("/", 1)[0], Counter())["extra"] += 1

    print(f"mode {args.mode}: ours={ours_root} oracle={oracle_root}")
    total = Counter()
    for suite in sorted(stats):
        c = stats[suite]
        total.update(c)
        print(f"  {suite:12} identical={c['identical']:6} different={c['different']:6} missing={c['missing']:6} extra={c['extra']:6}")
    print(f"  {'TOTAL':12} identical={total['identical']:6} different={total['different']:6} missing={total['missing']:6} extra={total['extra']:6}")

    if args.list_different:
        pathlib.Path(args.list_different).write_text("\n".join(different) + ("\n" if different else ""), encoding="utf-8")

    for rel in different[: args.first]:
        a = oracle[rel].read_text(encoding="utf-8", errors="replace").splitlines()
        b = ours[rel].read_text(encoding="utf-8", errors="replace").splitlines()
        line = first_difference_line(a, b)
        print(f"\n--- {rel}: first difference at line {line + 1}")
        shown = 0
        for d in difflib.unified_diff(a, b, "oracle/" + rel, "ours/" + rel, n=args.context, lineterm=""):
            print(d)
            shown += 1
            if shown >= args.max_lines:
                print("  ...")
                break
    return 0 if total["different"] == 0 and total["missing"] == 0 else 1


if __name__ == "__main__":
    sys.exit(main())

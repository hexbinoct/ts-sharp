#!/usr/bin/env python3
"""Paired differences between two variants of scripts/bench_ab.py --json files, with a 95 % interval:

    python3 scripts/ab_summary.py main new out/*.json

The runs of one round are compared with each other, so a slow phase of the machine hits both. An interval that includes 0, or
that is wider than the difference you look for, needs more rounds.
"""
import json
import statistics as st
import sys

T95 = {2: 12.71, 3: 4.303, 4: 3.182, 5: 2.776, 6: 2.571, 7: 2.447, 8: 2.365, 9: 2.306, 10: 2.262, 11: 2.228, 12: 2.201, 13: 2.179,
       14: 2.160, 15: 2.145, 20: 2.093, 30: 2.045}


def t95(n: int) -> float:
    return T95[max(k for k in T95 if k <= n)]


def main() -> int:
    if len(sys.argv) < 4:
        print(__doc__, file=sys.stderr)
        return 2
    before, after = sys.argv[1:3]
    for name in sys.argv[3:]:
        with open(name) as f:
            d = json.load(f)
        a, b = d["runs"][before], d["runs"][after]
        cells = [f"{d['project']} {d['case']} {d['mode']} n={len(a)}"]
        if [r["exit"] for r in a] != [r["exit"] for r in b]:
            cells.append("EXIT CODES DIFFER")
        for key, unit, scale in (("cpu", "s", 1), ("wall", "s", 1), ("rss", "MB", 2**20)):
            p = [(y[key] / x[key] - 1) * 100 for x, y in zip(a, b)]
            half = t95(len(p)) * st.stdev(p) / len(p) ** 0.5
            cells.append(f"{key} {st.median(r[key] for r in a) / scale:.2f} -> {st.median(r[key] for r in b) / scale:.2f} {unit}, {st.mean(p):+.1f} % +-{half:.1f}")
        print(" | ".join(cells))
    return 0


if __name__ == "__main__":
    sys.exit(main())

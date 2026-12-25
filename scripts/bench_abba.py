#!/usr/bin/env python3
"""Compares builds, or switches of one build, on a machine that is not quiet:

    python3 scripts/bench_abba.py --projects WORKDIR/src typescript6 compiler-emit single \\
        base=OLD/tssharp new=NEW/tssharp off=NEW/tssharp:SOME_SWITCH=1 --rounds 10 [--json OUT.json]
    python3 scripts/bench_abba.py --summary OUT.json        # the table again, from the raw runs

Runs scripts/bench_ab.py with the variants forward and then backward in each round (A B C C B A), and with the first one, the
base, a second time as "again": what "again" shows is what cannot be seen on this machine today. The figure is the median over the
rounds of variant/base, each the sum of its two runs, with a 95 % bootstrap interval of 4,000 samples. "fast" is a second opinion:
the fastest third of the runs of each, since a disturbance only ever makes a run slower. On Linux, a round is dropped for a variant if
other processes used a quarter of a core or more during one of its four runs; other systems do not tell.
"""

from __future__ import annotations

import json
import random
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path


def low(values: list[float]) -> float:
    return statistics.mean(sorted(values)[:max(1, round(len(values) / 3))])


def summary(data: dict) -> None:
    random.seed(1)
    runs = data["runs"]
    labels = [v for v in runs if not v.startswith("back-")]
    base = labels[0]
    print(data["project"], data["case"], data["mode"], f"base {base}:",
          ", ".join(f"{k} {statistics.median(r[k] for r in runs[base]) / (2**20 if k == 'rss' else 1):.3f}" for k in ("cpu", "wall", "rss")))
    for v in labels[1:]:
        rounds = list(zip(runs[base], runs["back-" + base], runs[v], runs["back-" + v]))
        kept = [q for q in rounds if max((r.get("foreign") or 0) / r["wall"] for r in q) < 0.25]
        line = f"  {v:12} n={len(kept)}/{len(rounds)}"
        if len({r["exit"] for q in rounds for r in q}) > 1:
            line += " EXIT CODES DIFFER"
        if len(kept) < 5:
            print(line, "too few undisturbed rounds")
            continue
        for k in ("cpu", "wall", "rss"):
            p = [((q[2][k] + q[3][k]) / (q[0][k] + q[1][k]) - 1) * 100 for q in kept]
            b = sorted(statistics.median(random.choices(p, k=len(p))) for _ in range(4000))
            line += f" | {k} {statistics.median(p):+.1f} % [{b[100]:+.1f}, {b[3899]:+.1f}]"
            if k == "cpu":
                fast = low([r[k] for q in kept for r in q[2:]]) / low([r[k] for q in kept for r in q[:2]])
                line += f" fast {(fast - 1) * 100:+.1f}"
        print(line)


def main() -> int:
    argv = sys.argv[1:]
    if len(argv) == 2 and argv[0] == "--summary":
        summary(json.loads(Path(argv[1]).read_text()))
        return 0
    if len(argv) < 6 or argv[0] != "--projects":
        print(__doc__)
        return 2
    projects, project, case, mode, rest = argv[1], argv[2], argv[3], argv[4], argv[5:]
    rounds, out = "10", None
    while len(rest) > 2 and rest[-2] in ("--rounds", "--json"):
        if rest[-2] == "--rounds":
            rounds = rest[-1]
        else:
            out = Path(rest[-1])
        rest = rest[:-2]
    forward = [rest[0], "again=" + rest[0].partition("=")[2], *rest[1:]]
    out = out or Path(tempfile.mkstemp(suffix=".json")[1])
    subprocess.run([sys.executable, str(Path(__file__).resolve().parent / "bench_ab.py"), "--projects", projects, project, case, mode,
                    *forward, *("back-" + v for v in reversed(forward)), "--repeat", rounds, "--json", str(out)], check=True)
    summary(json.loads(out.read_text()))
    return 0


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
"""The timings for wip/span-data-review on Windows. Only on wip/span-data-switches, not for main.

    python measure_windows.py WORK SERIES [--rounds N]      # runs until N rounds are saved; can be stopped and continued
    python measure_windows.py WORK --summary                # all tables from the saved runs

WORK has main2.exe (main), span1.exe (the branch) and switch1.exe (the branch, SPAN_OFF=name switches an idea off), and the projects
in ?/src as scripts/differential.py left them. Rounds as in bench_abba.py: all variants forward, then backward, the base twice.
Decided before the first run: the figure is the median of variant/base over the rounds, with a 95 % bootstrap interval. A round counts
for a variant only if other processes used less than a quarter of a core during its runs. An idea stays if switching it off costs
time (its interval is above 0). The branch may be merged if no project needs more than 2 % more CPU time.
"""
import ctypes
import json
import os
import random
import statistics
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import bench  # noqa: E402
import differential as diff  # noqa: E402

ON = "switch1.exe"
SERIES = {
    # what: project, case, mode, base, variants
    "ideas": ("typescript6", "compiler-emit", "single", (ON, ""), {f"no-{x}": (ON, x) for x in ("lines", "calls", "names", "digits", "comments")}),
    "hash": ("typescript6", "build", "single", (ON, ""), {"no-hash": (ON, "hash")}),
    "hash-vscode": ("vscode-languageserver-node-ts7", "build", "single", (ON, ""), {"no-hash": (ON, "hash")}),
}
for _p, _c in (("typescript6", "compiler-emit"), ("typescript6", "build"), ("vscode-languageserver-node-ts7", "build"),
               ("react-hook-form-tests", "emit"), ("yjs-ts7", "emit"), ("ky", "emit"), ("type-fest", "noemit")):
    for _m in ("single", "parallel"):
        SERIES[f"branch-{_p}-{_c}-{_m}"] = (_p, _c, _m, ("main2.exe", ""), {"branch": ("span1.exe", "")})


def busy_cpu_seconds() -> float:
    idle, kernel, user = (ctypes.c_uint64() for _ in range(3))
    ctypes.windll.kernel32.GetSystemTimes(ctypes.byref(idle), ctypes.byref(kernel), ctypes.byref(user))
    return (kernel.value + user.value - idle.value) / 1e7  # kernel time includes idle time


bench.busy_cpu_seconds = busy_cpu_seconds


def series(work: Path, name: str, rounds: int) -> None:
    project, cid, mode, base, variants = SERIES[name]
    c = next(c for p in bench.PROJECTS if p["name"] == project for c in p["cases"] if c["id"] == cid)
    pristine = next(work.glob(f"?/src/{project}")).resolve()
    place = work / "measure" / "run" / project
    out = work / "measure" / f"{name}.json"
    out.parent.mkdir(parents=True, exist_ok=True)
    data = json.loads(out.read_text()) if out.exists() else {"project": project, "case": cid, "mode": mode, "rounds": []}
    store = work / "measure" / "modules" / pristine.name
    if store.exists():
        diff.remove_tree(store)
    forward = [("base", base), ("again", base), *variants.items()]
    first = True
    while len(data["rounds"]) < rounds:
        runs = {}
        order = [(k, v, 0) for k, v in forward] + [(k, v, 1) for k, v in reversed(forward)]
        if first:
            order.insert(0, ("warm-up", base, 0))
            first = False
        for label, (exe, off), back in order:
            if place.exists():
                diff.remove_tree(place)
            diff.make_run_tree(pristine, place, store)
            time.sleep(0.5)  # the disk and the virus scanner finish with the new files
            env = {**os.environ, "SPAN_OFF": off}
            cmd = [str(work / exe), *c["args"], *bench.MODES[mode], "--pretty", "false"]
            r = bench.measure(cmd, place / c["cwd"], work / "measure" / "last.out", env=env)
            diff.keep_modules(pristine, place, store)
            runs.setdefault(label, []).append(r)
        runs.pop("warm-up", None)
        data["rounds"].append(runs)
        out.write_text(json.dumps(data))
        b = sum(r["cpu"] for r in runs["base"])
        print(f"{name} round {len(data['rounds'])}: base {b / 2:.2f} s cpu;",
              ", ".join(f"{k} {(sum(r['cpu'] for r in v) / b - 1) * 100:+.1f} %" for k, v in runs.items() if k != "base"),
              f"; others at most {max(r['foreign'] / r['wall'] for v in runs.values() for r in v):.2f} cores", flush=True)


def summary(work: Path) -> None:
    random.seed(1)
    for name in SERIES:
        f = work / "measure" / f"{name}.json"
        if not f.exists():
            continue
        rounds = json.loads(f.read_text())["rounds"]
        print(f"{name}: base " + ", ".join(f"{k} {statistics.median(r[k] for q in rounds for r in q['base']) / (2**20 if k == 'rss' else 1):.2f}" for k in ("cpu", "wall", "rss")))
        for v in [k for k in rounds[0] if k != "base"]:
            kept = [q for q in rounds if max(r["foreign"] / r["wall"] for r in q["base"] + q[v]) < 0.25]
            line = f"  {v:12} n={len(kept)}/{len(rounds)}"
            if len({r["exit"] for q in rounds for r in q["base"] + q[v]}) > 1:
                line += " EXIT CODES DIFFER"
            if len(kept) < 5:
                print(line, "too few undisturbed rounds")
                continue
            for k in ("cpu", "wall", "rss"):
                p = [(sum(r[k] for r in q[v]) / sum(r[k] for r in q["base"]) - 1) * 100 for q in kept]
                b = sorted(statistics.median(random.choices(p, k=len(p))) for _ in range(4000))
                line += f" | {k} {statistics.median(p):+.1f} % [{b[100]:+.1f}, {b[3899]:+.1f}]"
            print(line)


if __name__ == "__main__":
    if len(sys.argv) < 3:
        sys.exit(__doc__ + "\nSERIES: " + ", ".join(SERIES))
    if sys.argv[2] == "--summary":
        summary(Path(sys.argv[1]))
    else:
        series(Path(sys.argv[1]).resolve(), sys.argv[2], int(sys.argv[sys.argv.index("--rounds") + 1]) if "--rounds" in sys.argv else 10)

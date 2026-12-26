#!/usr/bin/env python3
"""The timings for wip/span-checker-review on Windows (docs/WINDOWS.md, part 3).

    python measure_checker.py SERIES [--rounds N]     # runs until N rounds are saved; can be stopped and continued
    python measure_checker.py --summary               # all tables from the saved runs
    python measure_checker.py --allocated             # bytes allocated, one run of each compiler (exact, no rounds needed)

The compilers are checker/bin/<name>/tssharp.exe (variants.py, nokeys.py): "base" is main at the merge, "new" the branch,
"no-X" the branch without idea X. tsgo is artifacts/tsgo/tsc.exe of the repository. The projects are in ?/src of the work
folder, as scripts/differential.py left them.

Decided before the first run:
- Rounds as in bench_abba.py: all compilers forward, then backward, the base twice ("again"). The figure is the median of
  compiler/base over the rounds, with a 95 % bootstrap interval. A round counts for a compiler only if other processes used less
  than a quarter of a core during its runs and the base's.
- The base against itself ("again") must be within 1 %; if not, more rounds.
- An idea stays if the branch without it needs more CPU time: the interval of "no-X" against "new" is above 0. The hint and the
  smaller tables were told to show something or go; the same rule.
- The branch may be merged if no project needs more than 2 % more CPU time (median of "new" against "base"), unless the memory is
  worth it and the text says so. Peak memory is reported in both modes.
"""
import ctypes
import json
import os
import random
import re
import statistics
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("F:/ru/myprojects/dec/ts-sharp")
WORK = Path("E:/claude-tmp/ts-sharp-windows")
HERE = WORK / "checker"
sys.path.insert(0, str(REPO / "scripts"))
import bench  # noqa: E402
import differential as diff  # noqa: E402


def exe(name: str) -> Path:
    return REPO / "artifacts" / "tsgo" / "tsc.exe" if name == "tsgo" else HERE / "bin" / name / "tssharp.exe"


IDEAS = ["no-tables", "no-hint", "no-list", "no-sort", "no-template", "no-keys"]
SERIES = {
    # name: project, case, mode, base, others
    "ideas-type-fest": ("type-fest", "noemit", "single", "new", IDEAS),
    "ideas-react-hook-form-tests": ("react-hook-form-tests", "noemit", "single", "new", IDEAS),
    "ideas-typescript6": ("typescript6", "compiler-noemit", "single", "new", IDEAS),
}
for _p, _c in (("type-fest", "noemit"), ("react-hook-form-tests", "noemit"), ("typescript6", "compiler-emit"),
               ("typescript6", "build"), ("vscode-languageserver-node-ts7", "build"), ("yjs-ts7", "emit"), ("ky", "emit")):
    for _m in ("single", "parallel"):
        SERIES[f"branch-{_p}-{_c}-{_m}"] = (_p, _c, _m, "base", ["new"] + (["tsgo"] if _p == "type-fest" and _m == "parallel" else []))


def busy_cpu_seconds() -> float:
    idle, kernel, user = (ctypes.c_uint64() for _ in range(3))
    ctypes.windll.kernel32.GetSystemTimes(ctypes.byref(idle), ctypes.byref(kernel), ctypes.byref(user))
    return (kernel.value + user.value - idle.value) / 1e7  # kernel time includes idle time


bench.busy_cpu_seconds = busy_cpu_seconds


def case(project: str, cid: str) -> dict:
    return next(c for p in bench.PROJECTS if p["name"] == project for c in p["cases"] if c["id"] == cid)


def series(name: str, rounds: int) -> None:
    project, cid, mode, base, others = SERIES[name]
    c = case(project, cid)
    pristine = next(WORK.glob(f"?/src/{project}")).resolve()
    place = HERE / "measure" / "run" / project
    out = HERE / "measure" / f"{name}.json"
    out.parent.mkdir(parents=True, exist_ok=True)
    data = json.loads(out.read_text()) if out.exists() else {"project": project, "case": cid, "mode": mode, "rounds": []}
    store = HERE / "measure" / "modules" / pristine.name
    if store.exists():
        diff.remove_tree(store)
    forward = [("base", base), ("again", base), *((o, o) for o in others)]
    first = True
    while len(data["rounds"]) < rounds:
        runs = {}
        order = forward + list(reversed(forward))
        if first:
            order.insert(0, ("warm-up", base))
            first = False
        for label, compiler in order:
            if place.exists():
                diff.remove_tree(place)
            diff.make_run_tree(pristine, place, store)
            time.sleep(0.5)  # the disk and the virus scanner finish with the new files
            cmd = [str(exe(compiler)), *c["args"], *bench.MODES[mode], "--pretty", "false"]
            r = bench.measure(cmd, place / c["cwd"], HERE / "measure" / "last.out", env=dict(os.environ))
            diff.keep_modules(pristine, place, store)
            runs.setdefault(label, []).append(r)
        runs.pop("warm-up", None)
        data["rounds"].append(runs)
        out.write_text(json.dumps(data))
        b = sum(r["cpu"] for r in runs["base"])
        print(f"{name} round {len(data['rounds'])}: base {b / 2:.2f} s cpu;",
              ", ".join(f"{k} {(sum(r['cpu'] for r in v) / b - 1) * 100:+.1f} %" for k, v in runs.items() if k != "base"),
              f"; others at most {max(r['foreign'] / r['wall'] for v in runs.values() for r in v):.2f} cores", flush=True)


def summary() -> None:
    random.seed(1)
    for name in SERIES:
        f = HERE / "measure" / f"{name}.json"
        if not f.exists():
            continue
        rounds = json.loads(f.read_text())["rounds"]
        print(f"{name}: base " + ", ".join(f"{k} {statistics.median(r[k] for q in rounds for r in q['base']) / (2**20 if k == 'rss' else 1):.2f}" for k in ("cpu", "wall", "rss")))
        for v in [k for k in rounds[0] if k != "base"]:
            kept = [q for q in rounds if max(r["foreign"] / r["wall"] for r in q["base"] + q[v]) < 0.25]
            line = f"  {v:12} n={len(kept)}/{len(rounds)}"
            if len({r["exit"] for q in rounds for r in q["base"] + q[v]}) > 1:
                line += " EXIT CODES DIFFER"
            if len(kept) < 3:
                print(line, "too few undisturbed rounds")
                continue
            for k in ("cpu", "wall", "rss"):
                p = [(sum(r[k] for r in q[v]) / sum(r[k] for r in q["base"]) - 1) * 100 for q in kept]
                b = sorted(statistics.median(random.choices(p, k=len(p))) for _ in range(4000))
                line += f" | {k} {statistics.median(p):+.1f} % [{b[100]:+.1f}, {b[3899]:+.1f}]"
            print(line)


def allocated() -> None:
    """--extendedDiagnostics of each compiler once, single-threaded, on the projects of the idea series."""
    for project, cid in (("type-fest", "noemit"), ("react-hook-form-tests", "noemit"), ("typescript6", "compiler-noemit")):
        c = case(project, cid)
        pristine = next(WORK.glob(f"?/src/{project}")).resolve()
        for compiler in ["base", "new", *IDEAS]:
            p = subprocess.run([str(exe(compiler)), *c["args"], "--singleThreaded", "--extendedDiagnostics", "--pretty", "false"],
                               cwd=pristine / c["cwd"], capture_output=True, text=True, encoding="utf-8", errors="replace")
            lines = [l.strip() for l in p.stdout.splitlines() if re.match(r"\s*(Memory|Allocated|Types|Instantiations|Symbols)", l)]
            print(f"{project} {compiler}: exit {p.returncode}; " + "; ".join(lines), flush=True)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__ + "\nSERIES: " + ", ".join(SERIES))
    if sys.argv[1] == "--summary":
        summary()
    elif sys.argv[1] == "--allocated":
        allocated()
    else:
        series(sys.argv[1], int(sys.argv[sys.argv.index("--rounds") + 1]) if "--rounds" in sys.argv else 10)

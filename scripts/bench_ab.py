#!/usr/bin/env python3
"""A/B timing of compiler variants on one scripts/bench.py project case (docs/BENCHMARKS.md, GC experiments):

    python3 scripts/bench_ab.py --projects WORKDIR/src type-fest noemit parallel \\
        ws=OUT/bin/tssharp/tssharp \\
        svr=OUT/aot-svr/tssharp \\
        svr-nodatas=OUT/aot-svr/tssharp:DOTNET_GCDynamicAdaptationMode=0 \\
        tsgo=OUT/bin/tsgo --repeat 5 [--args "--checkers 2"]

Each VARIANT is LABEL=BINARY[:ENV=VALUE,ENV=VALUE...]. Every run starts from a fresh copy of the project (as in
bench.py); one untimed round first, then --repeat rounds with the variants interleaved. Prints the median wall time,
CPU and peak RSS per variant, and per run the CPU-seconds the rest of the machine used meanwhile ("other-cpu");
--json keeps the raw runs and the CPU-busy samples taken before every round, --quiet-wait waits for an idle machine
before every run. NativeAOT reads DOTNET_GC* settings from the environment but not DOTNET_gcServer:
Server GC needs a build published with -p:ServerGarbageCollection=true.
"""

from __future__ import annotations

import argparse
import os
import statistics
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import bench  # noqa: E402


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--projects", type=Path, required=True)
    ap.add_argument("project")
    ap.add_argument("case")
    ap.add_argument("mode", choices=list(bench.MODES))
    ap.add_argument("variants", nargs="+")
    ap.add_argument("--repeat", type=int, default=5)
    ap.add_argument("--args", default="", help="extra compiler arguments")
    ap.add_argument("--scratch", type=Path, help="scratch directory (default: a temporary one)")
    ap.add_argument("--quiet-wait", type=float, default=0, metavar="SECONDS",
                    help="before every run, wait up to SECONDS for the machine to be idle (shared machines)")
    ap.add_argument("--json", type=Path, help="also write the raw runs (and the busy samples) to this file")
    args = ap.parse_args()
    c = next((c for p in bench.PROJECTS if p["name"] == args.project for c in p["cases"] if c["id"] == args.case),
             None)
    if c is None:
        raise SystemExit(f"unknown project/case {args.project}/{args.case} (see bench.PROJECTS)")
    variants = []
    for v in args.variants:
        label, _, spec = v.partition("=")
        binary, _, envs = spec.partition(":")
        env = dict(os.environ)
        for kv in filter(None, envs.split(",")):
            k, _, val = kv.partition("=")
            env[k] = val
        variants.append((label, Path(binary).resolve(), env))
    scratch = args.scratch or Path(tempfile.mkdtemp(prefix="bench-ab-"))
    scratch.mkdir(parents=True, exist_ok=True)
    pristine = args.projects.resolve() / args.project
    busy = [bench.machine_busy()]
    print(f"busy before: {busy[0]}", flush=True)
    results: dict = {label: [] for label, _, _ in variants}
    for i in range(args.repeat + 1):
        if i > 1:  # the machine may be shared: sample again before every timed round
            busy.append(bench.machine_busy())
            print(f"  busy before round {i}: {busy[-1]}", flush=True)
        for label, binary, env in variants:
            rundir = scratch / "run"
            bench.rmtree(rundir)
            bench.copy_tree(pristine, rundir)
            if args.quiet_wait:
                bench.wait_quiet(args.quiet_wait)
            cmd = [str(binary), *c["args"], *bench.MODES[args.mode], *args.args.split(), "--pretty", "false"]
            r = bench.measure(cmd, rundir / c["cwd"], scratch / f"{label}.out", env=env)
            bench.rmtree(rundir)
            if i > 0:
                results[label].append(r)
            print(f"  {'warm-up' if i == 0 else i} {label}: wall {r['wall']:.2f}s cpu {r['cpu'] or 0:.2f}s"
                  f" rss {(r['rss'] or 0) / 2**20:.0f} MB other-cpu {r.get('foreign', 0):.1f}s exit {r['exit']}",
                  flush=True)
    for label, rs in results.items():
        def med(k: str) -> float | None:
            xs = [r[k] for r in rs if r[k] is not None]
            return statistics.median(xs) if xs else None
        cpu, rss = med("cpu"), med("rss")
        print(f"{label:>16}: wall {med('wall'):.2f}s (min {min(r['wall'] for r in rs):.2f})"
              + (f"  cpu {cpu:.2f}s" if cpu is not None else "") + (f"  rss {rss / 2**20:.0f} MB" if rss else ""))
    if args.json:
        import json
        args.json.write_text(json.dumps({"project": args.project, "case": args.case, "mode": args.mode,
                                         "args": args.args, "busy": busy, "runs": results}, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())

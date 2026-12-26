#!/usr/bin/env python3
"""Garbage collector settings compared: peak memory against time (docs/GC-BASELINE.md). Linux only.

    python3 scripts/bench_gc.py run --projects WORKDIR/src --bin svr=OUT/svr/tssharp --bin ws=OUT/ws/tssharp --bin go=OUT/tsgo \\
        --case typescript6:build:parallel --repeat 8 --json build.json  shipped a512 b64 go100 mine=svr:DOTNET_GCgen0size=4000000
    python3 scripts/bench_gc.py report build.json other.json            # the same tables again, and all cases together
    python3 scripts/bench_gc.py live   --projects ... --bin ... --case ... tssharp|tsgo      # the live heap over time
    python3 scripts/bench_gc.py smaps  --projects ... --bin ... --case ... shipped go100     # what the peak consists of

A variant is a name from VARIANTS below, or LABEL=BIN[:ENV=VALUE,ENV=VALUE...], where BIN is the name of a --bin or a path. So any
number of builds and collectors can be compared, for example

    shipped  mine=svr:DOTNET_GCPath=/abs/libtsgc.so  sticky=svr:DOTNET_GCPath=/abs/libtsgc.so,TSGC_STICKY=1  static=OUT/static/tssharp  tsgo=OUT/tsgo

The first variant is the one that the others are compared with. Add "again" to see how large a difference has to be to mean something. The
pseudo variable BENCH_SAMPLE=0 switches the sampling of the memory off for a variant (to measure what sampling costs), and BENCH_FRESH=1
copies the whole project before each of its runs, as bench_ab.py does.

run: every run starts from a copy of the project without anything that an earlier run wrote. One round that does not count comes first, then --repeat
rounds with the variants in random order, every second round in the reverse order of the one before. For each variant: medians and quartiles of wall time, CPU time and peak
RSS; the average RSS over the run (sampled from /proc/PID/statm by this process, every 5 ms); collections and the sum of their
pauses, where known (a tssharp built from this branch writes them at its end; from tsgo, GODEBUG=gctrace=1 prints them in the round
that does not count). Then the mean of the paired differences to the first variant (and "again") with its standard error, and the Pareto front:
"*" if no other variant has a lower or equal median in both wall time and peak RSS (and a lower one in one of them), "~" if there
is one, but not by more than two standard errors in both. tssharp and tsgo have separate fronts. Runs during which other
processes used more than 0.3 cores do not count, and a series does not start on such a machine.
"""

from __future__ import annotations

import argparse
import collections
import hashlib
import json
import math
import os
import random
import re
import signal
import statistics
import sys
import tempfile
import threading
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import bench  # noqa: E402

MB = 1 << 20
PAGE = os.sysconf("SC_PAGE_SIZE") if hasattr(os, "sysconf") else 4096  # others import this file on Windows, too


def _mb(n: int) -> str:
    return format(n * MB, "x")  # DOTNET_ numbers are hexadecimal


def _variants() -> dict[str, str]:
    """name -> BIN:ENV=VALUE,... svr: Server GC, DATAS off, 128 MB of budget, as shipped; ws: Workstation GC."""
    off = "TSSHARP_GC_ALLOWANCE=0"
    v = {
        "shipped": "svr",
        "again": "svr",  # the same once more: what a series calls different although it is not
        "no-thp": "svr:TSSHARP_GC_HUGEPAGES=0",
        "off": f"svr:{off}",  # no allowance: the built-in GC as configured
        "off-no-thp": f"svr:{off},TSSHARP_GC_HUGEPAGES=0",
        "datas": f"svr:{off},DOTNET_GCDynamicAdaptationMode=1",
        "conserve5": f"svr:{off},DOTNET_GCConserveMemory=5",
        "conserve9": f"svr:{off},DOTNET_GCConserveMemory=9",
        "nc": f"svr:{off},DOTNET_gcConcurrent=0",
        "loh85k": f"svr:{off},DOTNET_GCLOHThreshold={85000:x}",
        "loh8m": f"svr:{off},DOTNET_GCLOHThreshold={_mb(8)}",
        "ws": f"ws:{off}",
        "ws-nc": f"ws:{off},DOTNET_gcConcurrent=0",
        "ws-allowance": "ws",
    }
    for mb in (256, 384, 512, 768, 1024):
        v[f"a{mb}"] = f"svr:TSSHARP_GC_ALLOWANCE={mb}"
    for mb in (8, 16, 32, 64, 96, 256):
        v[f"b{mb}"] = f"svr:{off},DOTNET_GCGen0MaxBudget={_mb(mb)}"
        v[f"b{mb}-nc"] = f"svr:{off},DOTNET_gcConcurrent=0,DOTNET_GCGen0MaxBudget={_mb(mb)}"
        v[f"b{mb}-no-thp"] = f"svr:{off},TSSHARP_GC_HUGEPAGES=0,DOTNET_GCGen0MaxBudget={_mb(mb)}"
        v[f"ws-b{mb}"] = f"ws:{off},DOTNET_GCGen0MaxBudget={_mb(mb)}"
        v[f"ws-b{mb}-nc"] = f"ws:{off},DOTNET_gcConcurrent=0,DOTNET_GCGen0MaxBudget={_mb(mb)}"
    # The program says when a collection is worth most: when all is loaded, and when a project of -b ends (docs/GC-BASELINE.md).
    for name in ("nc", "b16-nc", "b32-nc", "datas-nc", "b16-g16-loh32m-nc"):
        rest = {"nc": "", "b16-nc": f",DOTNET_GCGen0MaxBudget={_mb(16)}", "b32-nc": f",DOTNET_GCGen0MaxBudget={_mb(32)}",
                "datas-nc": f",{off},DOTNET_GCDynamicAdaptationMode=1",
                "b16-g16-loh32m-nc": f",DOTNET_GCGen0MaxBudget={_mb(16)},DOTNET_GCGen1MaxBudget={_mb(16)},DOTNET_GCLOHThreshold={_mb(32)}"}[name]
        v[f"hint-{name}"] = f"svr:TSSHARP_GC_HINTS=3,DOTNET_gcConcurrent=0{rest}"  # with the allowance until loading is done
    small = f"svr:DOTNET_GCGen0MaxBudget={_mb(16)}"
    for name, mb, budget in (("a128-b16", 128, 16), ("a256-b16", 256, 16), ("a256-b32", 256, 32), ("a384-b32", 384, 32)):
        v[name] = f"svr:TSSHARP_GC_ALLOWANCE={mb},DOTNET_GCGen0MaxBudget={_mb(budget)}"  # rare at first, then often
    for name, more in (("r1m", f"DOTNET_GCRegionSize={_mb(1)}"), ("loh32m", f"DOTNET_GCLOHThreshold={_mb(32)}"), ("lat0", "DOTNET_GCLatencyLevel=0"),
                       ("g16", f"DOTNET_GCGen1MaxBudget={_mb(16)}"), ("conserve9", "DOTNET_GCConserveMemory=9"),
                       ("g16-loh32m-nc", f"DOTNET_GCGen1MaxBudget={_mb(16)},DOTNET_GCLOHThreshold={_mb(32)},DOTNET_gcConcurrent=0")):
        v[f"b16-{name}"] = f"{small},{off},{more}"
    v["datas-nc"] = v["datas"] + ",DOTNET_gcConcurrent=0"
    v["datas-tcp10"] = v["datas"] + ",DOTNET_GCDTargetTCP=a"
    v["ram2g"] = f"svr:{off},DOTNET_GCTotalPhysicalMemory={_mb(2048)}"
    for name in ("ram2g", "a256-b16", "a128-b16", "b16-lat0"):
        v[name + "-nc"] = v[name] + ",DOTNET_gcConcurrent=0"
    for heaps in (1, 2):
        v[f"h{heaps}"] = f"svr:{off},DOTNET_GCHeapCount={heaps}"
        for mb in (32, 64, 256):
            v[f"h{heaps}-b{mb}"] = f"svr:{off},DOTNET_GCHeapCount={heaps},DOTNET_GCGen0MaxBudget={_mb(mb)}"
    for percent in (25, 50, 75, 100, 200):  # Go's policy with this collector
        v[f"pace{percent}"] = f"svr:{off},DOTNET_GCGen0MaxBudget={_mb(1024)},DOTNET_GCgen0size={_mb(1024)},TSSHARP_GC_PACE={percent}"
        v[f"pace{percent}-no-thp"] = v[f"pace{percent}"] + ",TSSHARP_GC_HUGEPAGES=0"
    for gogc in (10, 25, 50, 100, 200, 400, "off"):
        v[f"go{gogc}"] = f"go:GOGC={gogc}"
    for mb in (250, 300, 400, 500):
        v[f"golimit{mb}"] = f"go:GOGC=off,GOMEMLIMIT={mb}MiB"
    return v


VARIANTS = _variants()


class Sampler:
    """Reads the RSS of a process every few milliseconds until it ends. /proc/PID/statm takes no lock of the process and stops none
    of its threads; the cost is this thread's CPU time, which is recorded."""

    def __init__(self, interval: float = 0.005):
        self.interval = interval
        self.samples: list[tuple[float, int]] = []
        self.cost = 0.0

    def start(self, pid: int) -> None:
        self.t0 = time.perf_counter()
        self.thread = threading.Thread(target=self._loop, args=(pid,), daemon=True)
        self.thread.start()

    def _loop(self, pid: int) -> None:
        cpu0 = time.thread_time()
        try:
            fd = os.open(f"/proc/{pid}/statm", os.O_RDONLY)
        except OSError:
            return
        try:
            while True:
                pages = int(os.pread(fd, 128, 0).split()[1])
                if pages == 0:  # the process has ended
                    break
                self.samples.append((time.perf_counter() - self.t0, pages * PAGE))
                time.sleep(self.interval)
        except (OSError, IndexError):
            pass
        finally:
            os.close(fd)
            self.cost = time.thread_time() - cpu0

    def result(self) -> dict:
        self.thread.join(timeout=1)
        s = self.samples
        if len(s) < 2:
            return {}
        area = sum((s[i + 1][0] - s[i][0]) * (s[i][1] + s[i + 1][1]) / 2 for i in range(len(s) - 1))
        peak = max(s, key=lambda x: x[1])
        return {"rss_avg": area / (s[-1][0] - s[0][0]), "rss_peak_sampled": peak[1], "peak_t": peak[0], "sampler_cpu": self.cost,
                "samples": len(s)}


GCTRACE = re.compile(r"^gc (\d+) @([\d.]+)s \d+%: ([\d.]+)\+([\d.]+)\+([\d.]+) ms clock, .*?, (\d+)->(\d+)->(\d+) MB, (\d+) MB goal, "
                     r"(\d+) MB stacks, (\d+) MB globals", re.M)


def is_go(binary: str, env: dict[str, str]) -> bool:
    return "GOGC" in env or Path(binary).name.startswith("tsgo")


def go_collections(text: str) -> dict:
    found = [tuple(map(float, m.groups())) for m in GCTRACE.finditer(text)]
    return {"gcs": len(found), "pause_ms": sum(g[2] + g[4] for g in found)}


def net_collections(path: Path) -> dict:
    """The last line that TSSHARP_GC_STATS writes."""
    if not path.exists():
        return {}
    d = json.loads(path.read_text().splitlines()[-1])
    return {"gcs": d["gen0"], "gen1": d["gen1"] - d["gen2"], "gen2": d["gen2"], "pause_ms": d["pause_ms"], "allocated": d["allocated"]}


OURS = re.compile(r"^GC: (\d+) collections, (?:\d+ of them partial, )?([\d.]+) ms ", re.M)


def our_collections(text: str) -> dict:
    """What our own collector (src/TsSharp.Gc) prints at the end with TSGC_STATS=1."""
    m = OURS.search(text)
    return {"gcs": int(m[1]), "pause_ms": float(m[2])} if m else {}


def find_case(spec: str) -> tuple[str, dict, str]:
    project, cid, mode = spec.split(":")
    return project, next(c for p in bench.PROJECTS if p["name"] == project for c in p["cases"] if c["id"] == cid), mode


def find_variant(text: str, binaries: dict[str, str]) -> tuple[str, str, dict[str, str]]:
    label, eq, spec = text.partition("=")
    if not eq or ":" in label:
        label, spec = text, VARIANTS[text]
    binary, _, envs = spec.partition(":")
    env = dict(kv.split("=", 1) for kv in envs.split(",") if kv)
    return label, str(Path(binaries.get(binary, binary)).resolve()), env


# So many cores in use by other processes make a run worthless.
TOO_BUSY = 0.3


def wait_for_quiet(seconds: float = 60) -> None:
    """Refuses to measure on a machine that does other things, too."""
    end = time.time() + seconds
    while (busy := bench.machine_busy().get("cpu_busy", 0) * (os.cpu_count() or 1)) > TOO_BUSY:
        if time.time() > end:
            sys.exit(f"other processes use {busy:.1f} cores (more than {TOO_BUSY}): not measured. Something may hang: ps -eo pid,etime,pcpu,args --sort=-pcpu")


def disturbed(run: dict) -> bool:
    return run.get("foreign", 0) > max(TOO_BUSY * run["wall"], 0.15)


def without_disturbed_runs(data: dict) -> tuple[dict, int]:
    """The JSON file still has them. A difference is only taken in rounds in which neither of the two runs was disturbed."""
    mark_failures(data)
    bad = sum(disturbed(r) for rs in data["runs"].values() for r in rs)
    return {**data, "runs": {n: [r for r in rs if not disturbed(r) and "failed" not in r] for n, rs in data["runs"].items()}}, bad


class Runner:
    def __init__(self, args):
        self.timeout = args.timeout
        self.limits: dict[str, float] = {}  # for each case, from its first run
        self.scratch = args.scratch or Path(tempfile.mkdtemp(prefix="bench-gc-"))
        self.scratch.mkdir(parents=True, exist_ok=True)
        self.projects = args.projects.resolve()
        self.project, self.manifest = None, {}

    def _files(self) -> dict[str, tuple]:
        """Every file and directory of the copy outside node_modules, where no compiler writes, with what changes when it is written."""
        found = {}
        for path, dirs, names in os.walk(self.scratch / "run"):
            dirs[:] = [d for d in dirs if d != "node_modules"]
            for n in names:
                st = os.lstat(os.path.join(path, n))
                found[os.path.join(path, n)] = (st.st_mtime_ns, st.st_size, st.st_ino)
            for d in dirs:
                found[os.path.join(path, d)] = ()
        return found

    def fresh(self, project: str) -> Path:
        """A copy of the project as nobody has compiled it. Copying takes longer than most runs, so the copy is made once, and after a
        run everything that the compiler has written there is removed or copied again."""
        rundir = self.scratch / "run"
        if project != self.project:
            bench.rmtree(rundir)
            bench.copy_tree(self.projects / project, rundir)
            self.project, self.manifest = project, self._files()
            return rundir
        now = self._files()
        for path in sorted(now.keys() - self.manifest.keys(), reverse=True):  # files before their directories
            os.rmdir(path) if now[path] == () else os.unlink(path)
        changed = [p for p, st in self.manifest.items() if now.get(p) != st]
        if changed:  # none of the cases overwrites or deletes a file that was there: start again
            self.project = None
            return self.fresh(project)
        return rundir

    def run(self, spec: str, binary: str, env: dict, extra: list[str] = (), sampler=None, name: str = "out") -> tuple[dict, str, Path]:
        project, case, mode = find_case(spec)
        if env.get("BENCH_FRESH") == "1":
            self.project = None
        rundir = self.fresh(project)
        out, stats = self.scratch / f"{name}.out", self.scratch / f"{name}.stats"
        stats.unlink(missing_ok=True)
        cmd = [binary, *case["args"], *bench.MODES[mode], *extra, "--pretty", "false"]
        full = {**os.environ, "TSSHARP_GC_STATS": str(stats), **env}
        timer: list[threading.Timer] = []
        killed: list[bool] = []

        def started(pid: int) -> None:
            def kill() -> None:
                killed.append(True)
                os.kill(pid, signal.SIGKILL)  # .NET can survive SIGTERM
            timer.append(threading.Timer(self.limits.get(spec, self.timeout), kill))
            timer[0].daemon = True
            timer[0].start()
            if sampler:
                sampler.start(pid)
        try:
            r = bench.measure(cmd, rundir / case["cwd"], out, env=full, on_start=started)
        finally:
            timer[0].cancel()
        text = out.read_text(errors="replace")
        if killed:
            r["killed"] = True
        elif spec not in self.limits:  # a program that hangs should not hold the machine for long
            self.limits[spec] = min(self.timeout, max(15.0, 8 * r["wall"]))
        r["output"] = hashlib.sha256("".join(l for l in text.splitlines(True) if not l.startswith(("GC: ", "gc ", "Garbage collector: "))).encode()).hexdigest()[:12]
        r["written"] = self.written()
        return r, text, stats

    def written(self) -> str:
        """What the run wrote into the project: names and contents."""
        found = hashlib.sha256()
        run = self.scratch / "run"
        for path in sorted(p for p, st in self._files().items() if st != () and self.manifest.get(p) != st):
            found.update(os.path.relpath(path, run).encode() + b"\0" + hashlib.sha256(Path(path).read_bytes()).digest())
        return found.hexdigest()[:12]


def quartiles(xs: list[float]) -> tuple[float, float, float]:
    xs = sorted(xs)
    if len(xs) < 3:
        return xs[0], statistics.median(xs), xs[-1]
    q = statistics.quantiles(xs, n=4, method="inclusive")
    return q[0], q[1], q[2]


def paired(runs: list[dict], ref: list[dict], key: str) -> tuple[float, float] | None:
    """The mean difference in % and its standard error, from the logarithms of the ratios of runs in the same round. If the reference
    ran more than once in a round, the mean of these runs counts."""
    by_round: dict[str, list[float]] = {}
    for r in ref:
        by_round.setdefault(r["round"], []).append(math.log(r[key]))
    d = [math.log(r[key]) - statistics.mean(by_round[r["round"]]) for r in runs if r.get(key) and r["round"] in by_round]
    if len(d) < 2:
        return None
    return 100 * (math.exp(statistics.mean(d)) - 1), 100 * statistics.stdev(d) / math.sqrt(len(d))


def fronts(data: dict, x: str) -> dict[str, str]:
    """A front for tssharp, and one for tsgo."""
    marks = {}
    for go in (False, True):
        marks |= front({n: rs for n, rs in data["runs"].items() if is_go(*data["variants"][n]) == go}, x)
    return marks


def front(results: dict[str, list[dict]], x: str = "wall", y: str = "rss") -> dict[str, str]:
    """'*': on the Pareto front by medians; '~': not clearly off it."""
    med = {n: (statistics.median(r[x] for r in rs), statistics.median(r[y] for r in rs)) for n, rs in results.items()}
    marks = {}
    for n, (nx, ny) in med.items():
        better = [m for m, (mx, my) in med.items() if m != n and mx <= nx and my <= ny and (mx < nx or my < ny)]
        clearly = False
        for m in better:
            px, py = paired(results[m], results[n], x), paired(results[m], results[n], y)
            clearly |= bool(px and py and px[0] < -2 * px[1] and py[0] < -2 * py[1])
        marks[n] = "*" if not better else "" if clearly else "~"
    return marks


def table(data: dict) -> str:
    for runs in data["runs"].values():
        for i, r in enumerate(runs):
            r.setdefault("round", str(i))
    failed = collections.Counter(line.split(",")[0].split(": ")[1] for line in failures(data))
    data, dropped = without_disturbed_runs(data)
    results = {n: rs for n, rs in data["runs"].items() if rs}
    if not results:
        return f"\n### {data['case']}: all {dropped} runs were disturbed by other processes\n"
    data["runs"] = results
    ref = next(iter(results))
    n = len(results[ref])
    wall, cpu = fronts(data, "wall"), fronts(data, "cpu")
    lines = [f"\n### {data['case']} ({n} runs of {ref}, which the others are compared with)\n",
             "| Variant | runs | wall, s [quartiles] | CPU, s [quartiles] | of it system | page faults | peak RSS, MB [quartiles] | average RSS | collections (gen 1, 2) | pauses, ms "
             "| wall | CPU | peak RSS | front: wall, CPU |", "|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|"]

    def difference(rs, key):
        p = paired(rs, reference_for(name, results), key)
        return "" if p is None or rs is results[ref] else f"{p[0]:+.1f} % ± {p[1]:.1f}"

    for name, rs in results.items():
        def q(key, digits, unit=1.0):
            a, b, c = (v / unit for v in quartiles([r[key] for r in rs]))
            return f"{b:.{digits}f} [{a:.{digits}f}-{c:.{digits}f}]"

        def middle(key):
            values = [r[key] for r in rs if r.get(key) is not None] or [r[key] for r in data["warm"].get(name, []) if r.get(key) is not None]
            return statistics.median(values) if values else None
        gcs, avg, pause, faults = middle("gcs"), middle("rss_avg"), middle("pause_ms"), middle("faults")
        gens = f" ({middle('gen1'):.0f}, {middle('gen2'):.0f})" if middle("gen1") is not None else ""
        lines.append(f"| {name}{f' (**{failed[name]} failed**)' if failed[name] else ''} | {len(rs)} | {q('wall', 2)} | {q('cpu', 2)} | {middle('sys'):.2f} "
                     f"| {'' if faults is None else f'{faults / 1000:.0f} K'} | {q('rss', 0, MB)} "
                     f"| {avg / MB if avg else 0:.0f} | {'' if gcs is None else f'{gcs:.0f}'}{gens} | {'' if pause is None else f'{pause:.0f}'} "
                     f"| {difference(rs, 'wall')} | {difference(rs, 'cpu')} | {difference(rs, 'rss')} | {wall[name] or '-'} {cpu[name] or '-'} |")
    if dropped:
        lines.append(f"\n{dropped} runs do not count: other processes used more than {TOO_BUSY} cores.")
    return "\n".join(lines)


def mark_failures(data: dict) -> None:
    """Sets r["failed"] to the reason: the run was killed at the time limit, or it ended with another exit code, printed something else, or wrote
    other files than the first variant (the first variant itself, and tsgo: than most of their runs). Failed runs do not count for times and
    memory. The exit code alone says little: 2 stands for type errors and for a crash."""
    everything = [(n, r) for kind in ("warm", "runs") for n, rs in data[kind].items() for r in rs]
    ref = next(iter(data["runs"]))
    for go in (False, True):
        mine = [(n, r) for n, r in everything if is_go(*data["variants"][n]) == go]
        of_ref = [r for n, r in mine if n == ref] or [r for _, r in mine]
        usual = {what: collections.Counter(r[what] for r in of_ref if what in r).most_common(1) for what in ("exit", "output", "written")}
        for _, r in mine:
            if r.get("killed"):
                r["failed"] = "killed at the time limit"
            elif bad := [f"{what} {r[what]} instead of {u[0][0]}" for what, u in usual.items() if u and what in r and r[what] != u[0][0]]:
                r["failed"] = ", ".join(bad)


def failures(data: dict) -> list[str]:
    mark_failures(data)
    return [f"**FAILED**: {n}, round {r.get('round')}: {r['failed']}" for kind in ("warm", "runs") for n, rs in data[kind].items() for r in rs if "failed" in r]


def reference_for(name: str, results: dict[str, list[dict]]) -> list[dict]:
    """The first variant. If it ran a second time, as "again", then both, which halves the share of its own noise in every difference."""
    ref = next(iter(results))
    return results[ref] + (results["again"] if "again" in results and name not in (ref, "again") else [])


def together(files: list[dict]) -> str:
    """The paired differences, averaged over the cases (each counts the same), for the variants that ran in all of them."""
    files = [without_disturbed_runs(f)[0] for f in files]
    names = [n for n in files[0]["runs"] if all(f["runs"].get(n) for f in files)]
    ref = names[0]
    go = {n: is_go(*files[0]["variants"][n]) for n in names}
    rows = {ref: [(1.0, 0.0)] * 3}
    for n in names[1:]:
        rows[n] = []
        for key in ("wall", "cpu", "rss"):
            found = [paired(f["runs"][n], reference_for(n, f["runs"]), key) for f in files]
            if None in found:
                del rows[n]
                break
            rows[n].append((math.exp(statistics.mean(math.log(1 + m / 100) for m, _ in found)),
                            math.sqrt(sum(e * e for _, e in found)) / 100 / len(found)))
    lines = [f"\n### {len(files)} cases together, {ref} = 1 (geometric mean of the paired ratios ± standard error)\n",
             "| Variant | wall | CPU | peak RSS | front |", "|---|---:|---:|---:|---|"]
    for n, row in rows.items():
        w, r = row[0][0], row[2][0]
        on = not any(m != n and go[m] == go[n] and v[0][0] <= w and v[2][0] <= r and (v[0][0] < w or v[2][0] < r) for m, v in rows.items())
        lines.append(f"| {n} | " + " | ".join(f"{m:.2f} ± {e:.2f}" for m, e in row) + f" | {'*' if on else ''} |")
    return "\n".join(lines)


def cmd_run(args) -> None:
    runner = Runner(args)
    binaries = dict(b.split("=", 1) for b in args.bin)
    variants = [find_variant(v, binaries) for v in args.variants]
    rng = random.Random(args.seed)
    files = []
    for spec in args.case:
        data = {"case": spec, "seed": args.seed, "variants": {n: [Path(b).name, e] for n, b, e in variants}, "cpu": bench.cpu_name(), "began": time.strftime("%Y-%m-%d %H:%M:%SZ", time.gmtime()),
                "warm": {n: [] for n, _, _ in variants}, "runs": {n: [] for n, _, _ in variants}}
        began = time.time()
        results_of: dict[bool, tuple] = {}
        wait_for_quiet()
        for i in range(1 if args.no_warm else 0, args.repeat + 1):
            if i == 0:
                order = variants
            else:  # in pairs of rounds, the second one in reverse order: a steady change of the machine's speed then cancels out
                order = order[::-1] if i % 2 == 0 else rng.sample(variants, len(variants))
            for name, binary, env in order:
                sampler = None if env.get("BENCH_SAMPLE") == "0" else Sampler()
                go = is_go(binary, env)
                if (i == 0 or args.no_warm) and go:
                    env = {**env, "GODEBUG": "gctrace=1"}
                r, text, stats = runner.run(spec, binary, env, sampler=sampler, name=re.sub(r"\W", "_", name))
                if sampler:
                    r.update(sampler.result())
                if (i == 0 or args.no_warm) and go:
                    r.update(go_collections(text))
                elif not go:
                    r.update(net_collections(stats) | our_collections(text))
                r["round"] = f"{args.seed}/{i}"
                usual = results_of.setdefault(go, (r["exit"], r["output"], r["written"]))
                if usual != (r["exit"], r["output"], r["written"]):  # keep the evidence
                    (evidence := runner.scratch / "different").mkdir(exist_ok=True)
                    (evidence / f"{re.sub(r'[^A-Za-z0-9]', '_', spec + '_' + name)}-{args.seed}-{i}.out").write_text(text)
                data["runs" if i else "warm"][name].append(r)
                if args.verbose:
                    print(f"  {i} {name}: wall {r['wall']:.2f} cpu {r['cpu']:.2f} rss {r['rss'] / MB:.0f} gcs {r.get('gcs')} exit {r['exit']}"
                          f" other {r.get('foreign')}", flush=True)
        data["seconds"] = round(time.time() - began, 1)
        files.append(data)
        print(table(dict(data)), flush=True)
        print("\n" + "\n".join(failures(data) or ["No run failed: exit code, output and written files were always the same."]), flush=True)
        foreign = [r["foreign"] for rs in data["runs"].values() for r in rs if "foreign" in r]
        cost = [r["sampler_cpu"] / r["wall"] for rs in data["runs"].values() for r in rs if "sampler_cpu" in r]
        print(f"\nseries: {data['began']}, {data['seconds']} s, {data['cpu']}; other processes: median {statistics.median(foreign):.2f} CPU-s per run, most {max(foreign):.2f}; "
              f"sampling: {100 * statistics.median(cost) if cost else 0:.2f} % of one core", flush=True)
        if args.json:
            args.json.write_text(json.dumps(files, indent=1))
    if len(files) > 1:
        print(together(files))


def live_curve(runner: Runner, spec: str, variant: tuple, interval: int, extra: list[str]) -> list[dict]:
    """[{t, allocated, live}], from full collections that stop the program: every `interval` ms in tssharp, after 5 % of growth in
    tsgo. The live heap is what a perfect collector would have to keep at that moment."""
    name, binary, env = variant
    go = is_go(binary, env)
    if go:
        env = {**env, "GOGC": "5", "GODEBUG": "gctrace=1,gcstoptheworld=1"}
    else:
        env = {**env, "TSSHARP_GC_FORCE_MS": str(interval)}
    _, text, stats = runner.run(spec, binary, env, extra)
    if not go:
        return [d for d in map(json.loads, stats.read_text().splitlines()) if "live" in d]
    points, allocated, last = [], 0.0, 0.0
    for m in GCTRACE.finditer(text):
        start, live = float(m.group(6)), float(m.group(8))
        allocated += max(0.0, start - last)
        last = live
        points.append({"t": float(m.group(2)), "allocated": allocated * MB, "live": live * MB})
    return points


def simulate(points: list[dict], factor: float, minimum: int = 32 * MB) -> dict:
    """A collector that frees everything dead and collects when the heap has grown to factor x what survived the last collection
    (at least to survived + minimum), on a measured curve: its peak heap, its collections, and how much it marks."""
    peak = marked = 0.0
    count, base, live = 0, 0.0, 0.0  # allocated and live at the last collection
    for p in points:
        heap = live + p["allocated"] - base
        limit = max(live * factor, live + minimum)
        if heap >= limit:
            peak = max(peak, limit)  # it would have collected exactly there
            count, base, live = count + 1, p["allocated"], p["live"]
            marked += live
        else:
            peak = max(peak, heap)
    return {"peak": peak, "gcs": count, "marked": marked}


def cmd_live(args) -> None:
    runner, binaries, result = Runner(args), dict(b.split("=", 1) for b in args.bin), []
    print("| Case | program | allocated, MB | live at the peak, MB | at the end | " + " | ".join(f"{f}x: peak heap (collections, marked)" for f in args.factors) + " |")
    print("|---|---|---:|---:|---:|" + "---:|" * len(args.factors))
    for spec in args.case:
        for v in args.variants:
            variant = find_variant(v, binaries)
            runs = [live_curve(runner, spec, variant, args.interval, args.extra.split()) for _ in range(args.repeat)]
            result.append({"case": spec, "variant": variant[0], "curves": runs})

            def over(f):
                return statistics.median(f(points) for points in runs)
            peaks = [max(p["live"] for p in points) / MB for points in runs]
            cells = []
            for f in args.factors:
                s = [simulate(points, f) for points in runs]
                cells.append(f"{statistics.median(x['peak'] for x in s) / MB:.0f} ({statistics.median(x['gcs'] for x in s):.0f}, "
                             f"{statistics.median(x['marked'] for x in s) / MB:.0f})")
            print(f"| {spec} | {variant[0]} | {over(lambda ps: ps[-1]['allocated']) / MB:.0f} | {statistics.median(peaks):.0f} "
                  f"[{min(peaks):.0f}-{max(peaks):.0f}] | {over(lambda ps: ps[-1]['live']) / MB:.0f} | " + " | ".join(cells) + " |", flush=True)
            if args.json:
                args.json.write_text(json.dumps(result))


VMA = re.compile(r"^([0-9a-f]+)-([0-9a-f]+) (\S+) \S+ \S+ (\d+)\s*(.*)$")


def read_smaps(pid: int, binary: str, is_go: bool) -> dict:
    """Resident KB by purpose."""
    areas, current = [], None
    for line in Path(f"/proc/{pid}/smaps").read_text().splitlines():
        if m := VMA.match(line):
            start, end = int(m[1], 16), int(m[2], 16)
            current = {"start": start, "end": end, "perms": m[3], "path": m[5], "Rss": 0}
            areas.append(current)
        else:
            key, _, value = line.partition(":")
            if key in ("Rss", "Private_Dirty", "AnonHugePages", "Swap"):
                current[key] = int(value.split()[0])
    # Neighbouring anonymous areas are one reservation, of which parts were made accessible. (They seem to overlap if the program
    # changed one while the file was read.)
    reservations: list[list[dict]] = []
    for a in areas:
        if not a["path"] and reservations and not reservations[-1][-1]["path"] and reservations[-1][-1]["end"] >= a["start"]:
            reservations[-1].append(a)
        else:
            reservations.append([a])
    result: dict[str, int] = {}
    details = []
    program_end = max((a["end"] for a in areas if a["path"] == binary), default=0)
    for r in reservations:
        path, size, rss = r[0]["path"], r[-1]["end"] - r[0]["start"], sum(a["Rss"] for a in r)
        if path.startswith("[anon: Go: "):
            purpose = path[1:-1]
        elif path == binary:
            purpose = "program file"
        elif path.startswith("/"):
            purpose = "libraries"
        elif path in ("[heap]", "[stack]"):
            purpose = path
        elif path:
            purpose = "other"
        elif is_go and size >= 64 * MB and size % (64 * MB) == 0:
            purpose = "Go heap"  # its address is random
        elif not is_go and size >= 4 << 30:
            purpose = "GC heap"
        elif r[0]["start"] == program_end:
            purpose = "program data"  # that the runtime writes at the start, such as the type descriptions of NativeAOT
        elif not is_go and size >= 256 * MB:
            purpose = "stacks"  # 256 MB of address space each
        else:
            purpose = "runtime"
        result[purpose] = result.get(purpose, 0) + rss
        if rss >= 512:
            details.append([purpose, hex(r[0]["start"]), size >> 10, rss, len(r)])
    result["total"] = sum(a["Rss"] for a in areas)
    result["(2 MB pages)"] = sum(a.get("AnonHugePages", 0) for a in areas)
    status = Path(f"/proc/{pid}/status").read_text()
    result["(page tables)"] = int(re.search(r"VmPTE:\s+(\d+)", status)[1])
    result["(threads)"] = int(re.search(r"Threads:\s+(\d+)", status)[1])
    result["details"] = details
    return result


class SmapsSampler:
    """Keeps the smaps of the moment with the largest RSS. Slows the program down: not for timing."""

    def __init__(self, binary: str, is_go: bool):
        self.binary, self.is_go, self.best = binary, is_go, {"total": 0}

    def start(self, pid: int) -> None:
        threading.Thread(target=self._loop, args=(pid,), daemon=True).start()

    def _loop(self, pid: int) -> None:
        try:
            while True:
                pages = int(Path(f"/proc/{pid}/statm").read_text().split()[1]) * PAGE >> 10
                if not pages:
                    return
                if pages > self.best["total"] * 1.005:
                    found = read_smaps(pid, self.binary, self.is_go)
                    if found["total"] > self.best["total"]:
                        self.best = found
                time.sleep(0.003)
        except (OSError, IndexError, TypeError, ValueError):
            pass


def cmd_smaps(args) -> None:
    runner, binaries, result = Runner(args), dict(b.split("=", 1) for b in args.bin), []
    for spec in args.case:
        for v in args.variants:
            name, binary, env = find_variant(v, binaries)
            for _ in range(args.repeat):
                sampler = SmapsSampler(binary, is_go(binary, env))
                r, _, _ = runner.run(spec, binary, env, args.extra.split(), sampler=sampler)
                best = dict(sampler.best)
                details = best.pop("details", [])
                result.append({"case": spec, "variant": name, "peak": r["rss"], "smaps": best, "details": details})
                print(f"{spec} {name}: peak {r['rss'] / MB:.0f} MB; " + ", ".join(
                    f"{k} {x if 'threads' in k else round(x / 1024, 1)}" for k, x in sorted(best.items(), key=lambda kv: -kv[1])), flush=True)
                if args.details:
                    for d in details:
                        print("    ", d)
    if args.json:
        args.json.write_text(json.dumps(result, indent=1))


def cmd_report(args) -> None:
    series = [d for f in args.files for d in json.loads(f.read_text())]
    if args.pool:  # the series of one case together; runs are only compared within a round of a series
        pooled: dict[str, dict] = {}
        for number, d in enumerate(series):
            into = pooled.setdefault(d["case"], {**d, "warm": {}, "runs": {}, "variants": {}})
            into["variants"] |= d["variants"]
            for kind in ("warm", "runs"):
                for n, runs in d[kind].items():
                    into[kind].setdefault(n, []).extend({**r, "round": f"{number}/{i}"} for i, r in enumerate(runs))
        series = list(pooled.values())
    files = series
    if args.only:
        for d in files:
            d["runs"] = {n: r for n, r in d["runs"].items() if n in args.only}
    for d in files:
        print(table(d))
    if len(files) > 1:
        print(together(files))


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="command", required=True)

    def add(name, function):
        p = sub.add_parser(name)
        p.set_defaults(function=function)
        return p

    def common(p):
        p.add_argument("--projects", type=Path, required=True)
        p.add_argument("--bin", action="append", default=[], metavar="NAME=PATH")
        p.add_argument("--case", action="append", required=True, metavar="PROJECT:CASE:MODE", help="see bench.PROJECTS; may be repeated")
        p.add_argument("--scratch", type=Path, help="default: a temporary directory")
        p.add_argument("--json", type=Path)
        p.add_argument("--timeout", type=float, default=300, help="seconds, after which a run is killed; after the first run of a case, 8 times as long as that one, at least 15")
        p.add_argument("variants", nargs="+")
    p = add("run", cmd_run)
    common(p)
    p.add_argument("--repeat", type=int, default=5)
    p.add_argument("--no-warm", action="store_true", help="every round counts (for runs that take long)")
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--verbose", action="store_true")
    p = add("live", cmd_live)
    common(p)
    p.add_argument("--repeat", type=int, default=3)
    p.add_argument("--interval", type=int, default=15, help="ms between two collections of tssharp")
    p.add_argument("--extra", default="", help="more arguments for the compiler")
    p.add_argument("--factors", type=float, nargs="*", default=[1.25, 1.5, 2, 3])
    p = add("smaps", cmd_smaps)
    common(p)
    p.add_argument("--repeat", type=int, default=1)
    p.add_argument("--extra", default="")
    p.add_argument("--details", action="store_true", help="the largest areas")
    p = add("report", cmd_report)
    p.add_argument("files", nargs="+", type=Path)
    p.add_argument("--only", nargs="*", help="only these variants")
    p.add_argument("--pool", action="store_true", help="takes several series of a case together")
    args = ap.parse_args()
    args.function(args)
    return 0


if __name__ == "__main__":
    sys.exit(main())

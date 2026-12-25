#!/usr/bin/env python3
"""Benchmarks: tssharp vs tsgo 7.1.2 (PLAN.md M1 and M7 gates, lane 24). Results go into docs/BENCHMARKS.md.

    python3 scripts/bench.py --projects WORKDIR/src --out OUT          # build both, micro + end to end
    python3 scripts/bench.py --projects WORKDIR/src --out OUT --skip-build --suites e2e --only type-fest --repeat 3
    python3 scripts/bench.py --out OUT --suites micro                  # micro only (needs no projects)

Suites:
  micro  Go `go test -bench` (BenchmarkParse, BenchmarkBind, plus a scan-only benchmark added through `go test
         -overlay`, nothing is written into external/) vs BenchmarkDotNet `--inProcess` (ParseBenchmarks.Parse/Scan,
         BindBenchmarks.Bind) on tsgo's BenchFixtures. ns/op, bytes/op (and Go's allocs/op), ratio tssharp/tsgo.
  e2e    Each project case is run cold (a fresh copy of the pristine tree per run, so no .tsbuildinfo; the OS file
         cache is warm), once untimed as warm-up and then --repeat times per tool, tsgo and tssharp interleaved, in
         two modes: `parallel` (the defaults) and `single` (--singleThreaded). The report gives medians of wall time,
         user+sys CPU and peak RSS, and of the Parse/Bind/Check/Emit phase times from --diag-repeat further runs
         with --extendedDiagnostics (kept apart: that flag adds work after the compile, two full GCs and counts).

The projects are the differential run's (scripts/differential.py): WORKDIR/src/<project> as that script leaves them
(pristine checkout, dependencies installed, -ts7/-tests variants prepared). --fetch runs differential.py's fetch
and variant steps first. Projects are data: nothing from them is executed.

Output: OUT/results.json and OUT/report.md (plus OUT/bin, OUT/micro, OUT/logs). Runs on Linux, macOS and Windows
(peak RSS and CPU come from wait4 on Unix and from GetProcessTimes/GetProcessMemoryInfo on Windows). Before every
timed series the script samples how busy the machine is and records it; benchmark on an otherwise idle machine.
"""

from __future__ import annotations

import argparse
import json
import os
import platform
import re
import shutil
import statistics
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
IS_WINDOWS = os.name == "nt"
EXE = ".exe" if IS_WINDOWS else ""


def case(cid: str, kind: str, args: list[str], cwd: str = ".") -> dict:
    """kind: noemit or emit."""
    return {"id": cid, "kind": kind, "args": args, "cwd": cwd}


# Project cases (directory names under --projects, as scripts/differential.py prepares them).
PROJECTS: list[dict] = [
    {"name": "type-fest", "what": ".d.ts-heavy type-level tests (68 M instantiations)", "cases": [
        case("noemit", "noemit", ["-p", "."]),  # tsconfig.json has noEmit: true
        case("emit", "emit", ["-p", ".", "--noEmit", "false", "--declaration", "--rootDir", ".",
                              "--outDir", "dist-bench"]),
    ]},
    {"name": "typescript6", "what": "TypeScript 6.0.3 sources", "cases": [
        case("compiler-noemit", "noemit", ["-p", "src/compiler", "--noEmit"]),
        case("compiler-emit", "emit", ["-p", "src/compiler", "--emitDeclarationOnly", "false"]),
        case("build", "emit", ["-b", "src"]),  # 13 project references, .d.ts only (as checked in)
    ]},
    {"name": "react-hook-form-tests", "what": "React library + its JSX tests", "cases": [
        case("noemit", "noemit", ["-p", ".", "--noEmit"]),
        case("emit", "emit", ["-p", ".", "--noEmit", "false"]),
    ]},
    {"name": "vscode-languageserver-node-ts7", "what": "CommonJS monorepo, project references", "cases": [
        case("client-noemit", "noemit", ["-p", "client/src/node/tsconfig.json", "--noEmit"]),
        # --builders 1: the references do not declare all dependencies (see DIFFERENTIAL.md).
        case("build", "emit", ["-b", "tsconfig.json", "--builders", "1"]),
    ]},
    {"name": "yjs-ts7", "what": "JavaScript + JSDoc, checkJs", "cases": [
        case("noemit", "noemit", ["-p", ".", "--noEmit"]),
        case("emit", "emit", ["-p", ".", "--noEmit", "false"]),
    ]},
    {"name": "ky", "what": "small strict ESM package (start-up dominated)", "cases": [
        case("noemit", "noemit", ["-p", "tsconfig.dist.json", "--noEmit"]),
        case("emit", "emit", ["-p", "tsconfig.dist.json"]),
    ]},
]

MODES = {"parallel": [], "single": ["--singleThreaded"]}
PHASES = ("Config", "Parse", "Bind", "Check", "Emit", "Total")

# Go has no scan-only benchmark; this one mirrors ParseBenchmarks.Scan and is added with `go test -overlay`.
GO_SCAN_BENCH = '''package scanner_test

import (
	"testing"

	"github.com/microsoft/TypeScript/tsc/internal/ast"
	"github.com/microsoft/TypeScript/tsc/internal/core"
	"github.com/microsoft/TypeScript/tsc/internal/scanner"
	"github.com/microsoft/TypeScript/tsc/internal/testutil/fixtures"
	"github.com/microsoft/TypeScript/tsc/internal/tspath"
)

func BenchmarkScan(b *testing.B) {
	for _, f := range fixtures.BenchFixtures {
		b.Run(f.Name(), func(b *testing.B) {
			f.SkipIfNotExist(b)
			text := f.ReadFile(b)
			variant := core.LanguageVariantStandard
			switch core.GetScriptKindFromFileName(tspath.ToRootedFilePath(f.Path(), "/")) {
			case core.ScriptKindTSX, core.ScriptKindJSX, core.ScriptKindJS, core.ScriptKindJSON:
				variant = core.LanguageVariantJSX
			}
			s := scanner.NewScanner()
			for b.Loop() {
				s.SetText(text)
				s.SetLanguageVariant(variant)
				count := 0
				for s.Scan() != ast.KindEndOfFile {
					count++
				}
				_ = count
			}
		})
	}
}
'''


def log(msg: str) -> None:
    print(msg, flush=True)


def run(cmd: list[str], cwd: Path | None = None, env: dict | None = None, capture: bool = False) -> str:
    log(f"$ {' '.join(str(c) for c in cmd)}" + (f"   (in {cwd})" if cwd else ""))
    if capture:
        p = subprocess.run(cmd, cwd=cwd, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if p.returncode != 0:
            log(p.stdout)
            raise SystemExit(f"command failed with exit code {p.returncode}")
        return p.stdout
    subprocess.run(cmd, cwd=cwd, env=env, check=True)
    return ""


# --- machine -----------------------------------------------------------------------------------------------------

def dotnet_rid() -> str:
    osname = {"Linux": "linux", "Darwin": "osx", "Windows": "win"}.get(platform.system(), "linux")
    arch = platform.machine().lower()
    arch = "arm64" if arch in ("arm64", "aarch64") else "x64"
    return f"{osname}-{arch}"


def cpu_name() -> str:
    try:
        if platform.system() == "Linux":
            for line in Path("/proc/cpuinfo").read_text().splitlines():
                if line.startswith("model name"):
                    return line.split(":", 1)[1].strip()
        if platform.system() == "Darwin":
            return subprocess.run(["sysctl", "-n", "machdep.cpu.brand_string"], stdout=subprocess.PIPE,
                                  text=True).stdout.strip()
    except OSError:
        pass
    return platform.processor() or platform.machine()


def total_memory_gb() -> float | None:
    try:
        if platform.system() == "Linux":
            for line in Path("/proc/meminfo").read_text().splitlines():
                if line.startswith("MemTotal:"):
                    return round(int(line.split()[1]) / 1024 / 1024, 1)
        if platform.system() == "Darwin":
            out = subprocess.run(["sysctl", "-n", "hw.memsize"], stdout=subprocess.PIPE, text=True).stdout
            return round(int(out) / 1024 ** 3, 1)
        if IS_WINDOWS:
            import ctypes

            class MEMORYSTATUSEX(ctypes.Structure):
                _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong),
                            ("ullTotalPhys", ctypes.c_ulonglong), ("ullAvailPhys", ctypes.c_ulonglong),
                            ("ullTotalPageFile", ctypes.c_ulonglong), ("ullAvailPageFile", ctypes.c_ulonglong),
                            ("ullTotalVirtual", ctypes.c_ulonglong), ("ullAvailVirtual", ctypes.c_ulonglong),
                            ("ullAvailExtendedVirtual", ctypes.c_ulonglong)]
            st = MEMORYSTATUSEX()
            st.dwLength = ctypes.sizeof(st)
            ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(st))
            return round(st.ullTotalPhys / 1024 ** 3, 1)
    except (OSError, ValueError):
        pass
    return None


def _proc_stat() -> tuple[int, int] | None:
    try:
        f = Path("/proc/stat").read_text().splitlines()[0].split()[1:]
    except OSError:
        return None
    vals = [int(x) for x in f]
    idle = vals[3] + (vals[4] if len(vals) > 4 else 0)
    return sum(vals), idle


def machine_busy(seconds: float = 1.0) -> dict:
    """How busy the machine is right before a timed series: CPU busy fraction over `seconds` where measurable
    (Linux /proc/stat, or psutil if installed), else the 1-minute load average."""
    a = _proc_stat()
    if a:
        time.sleep(seconds)
        b = _proc_stat()
        total, idle = b[0] - a[0], b[1] - a[1]
        return {"cpu_busy": round(1 - idle / total, 3) if total else 0.0}
    try:
        import psutil  # type: ignore
        return {"cpu_busy": round(psutil.cpu_percent(interval=seconds) / 100, 3)}
    except ImportError:
        pass
    if hasattr(os, "getloadavg"):
        return {"load1": round(os.getloadavg()[0], 2)}
    return {}


def busy_cpu_seconds() -> float | None:
    """CPU-seconds the whole machine has spent busy since boot (Linux /proc/stat), else None."""
    st = _proc_stat()
    return None if st is None else (st[0] - st[1]) / os.sysconf("SC_CLK_TCK")


def wait_quiet(max_wait: float, threshold: float = 0.10) -> dict:
    """Waits (up to max_wait seconds) until the machine's CPU use over one second drops below threshold; for a
    machine shared with other work. Returns the last sample and how long it waited."""
    t0 = time.monotonic()
    while True:
        b = machine_busy()
        if b.get("cpu_busy", 0) < threshold or time.monotonic() - t0 >= max_wait:
            return {**b, "waited": round(time.monotonic() - t0, 1)}


def busy_warning(b: dict) -> str | None:
    if b.get("cpu_busy", 0) > 0.05 or b.get("load1", 0) > 1.0:
        return f"machine busy before series: {b}"
    return None


def environment(tools: dict, reference: Path) -> dict:
    def out(cmd: list[str]) -> str:
        try:
            return subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True).stdout.strip()
        except OSError:
            return ""
    return {
        "os": platform.platform(), "cpu": cpu_name(), "logical_cpus": os.cpu_count(), "memory_gb": total_memory_gb(),
        "python": platform.python_version(), "go": out(["go", "-C", str(reference / "tsc"), "version"]), "dotnet": out(["dotnet", "--version"]),
        "commit": out(["git", "-C", str(REPO), "rev-parse", "--short", "HEAD"]),
        "tsgo_version": out([str(tools["tsgo"]), "-v"]), "tssharp_version": out([str(tools["tssharp"]), "-v"]),
        "date": time.strftime("%Y-%m-%d %H:%M"),
    }


# --- building ----------------------------------------------------------------------------------------------------

def build_tools(out: Path, reference: Path) -> dict:
    bin_dir = out / "bin"
    bin_dir.mkdir(parents=True, exist_ok=True)
    run(["go", "-C", str(reference / "tsc"), "build", "-o", str(bin_dir / f"tsgo{EXE}"), "./cmd/tsc"])
    run(["dotnet", "publish", str(REPO / "src" / "TsSharp.Cli"), "-c", "Release", "-r", dotnet_rid(),
         "-o", str(bin_dir / "tssharp"), "-nologo", "-v:q"])
    run(["dotnet", "build", str(REPO / "bench" / "TsSharp.Benchmarks"), "-c", "Release", "-nologo", "-v:q"])
    # MSBuild nodes and the compiler server would otherwise linger and wake up during the timed runs.
    run(["dotnet", "build-server", "shutdown"])
    return default_tools(out)


def default_tools(out: Path) -> dict:
    return {"tsgo": out / "bin" / f"tsgo{EXE}", "tssharp": out / "bin" / "tssharp" / f"tssharp{EXE}"}


# --- process measurement -----------------------------------------------------------------------------------------

def measure(cmd: list[str], cwd: Path, stdout_path: Path, env: dict | None = None, on_start=None) -> dict:
    """Runs cmd; returns wall (s), cpu (user+sys s), rss (peak resident bytes) where the platform reports them, and
    `foreign`: CPU-seconds the rest of the machine used meanwhile (Linux only; 0 on an otherwise idle machine).
    on_start is called with the process ID."""
    with open(stdout_path, "wb") as fout:
        busy0 = busy_cpu_seconds()
        t0 = time.perf_counter()
        proc = subprocess.Popen(cmd, cwd=cwd, stdout=fout, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL,
                                env=env)
        if on_start:
            on_start(proc.pid)
        res = {"exit": None, "wall": None, "cpu": None, "user": None, "sys": None, "rss": None}
        if hasattr(os, "wait4"):
            _, status, ru = os.wait4(proc.pid, 0)
            res["wall"] = time.perf_counter() - t0
            proc.returncode = os.waitstatus_to_exitcode(status)
            res["user"], res["sys"] = ru.ru_utime, ru.ru_stime
            res["cpu"] = ru.ru_utime + ru.ru_stime
            res["faults"] = ru.ru_minflt
            # ru_maxrss: kilobytes on Linux, bytes on macOS.
            res["rss"] = ru.ru_maxrss if platform.system() == "Darwin" else ru.ru_maxrss * 1024
        else:
            proc.wait()
            res["wall"] = time.perf_counter() - t0
            res.update(_windows_usage(proc))
        res["exit"] = proc.returncode
        busy1 = busy_cpu_seconds()
        if busy0 is not None and busy1 is not None and res["cpu"] is not None:
            res["foreign"] = round(max(0.0, busy1 - busy0 - res["cpu"]), 2)
    return res


def _windows_usage(proc: subprocess.Popen) -> dict:
    try:
        import ctypes
        from ctypes import wintypes

        handle = int(proc._handle)  # type: ignore[attr-defined]
        ft = [wintypes.FILETIME() for _ in range(4)]
        ok = ctypes.windll.kernel32.GetProcessTimes(handle, *[ctypes.byref(f) for f in ft])

        class PMC(ctypes.Structure):
            _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD),
                        ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
                        ("QuotaPeakPagedPoolUsage", ctypes.c_size_t), ("QuotaPagedPoolUsage", ctypes.c_size_t),
                        ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t), ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                        ("PagefileUsage", ctypes.c_size_t), ("PeakPagefileUsage", ctypes.c_size_t)]
        pmc = PMC()
        pmc.cb = ctypes.sizeof(pmc)
        ok2 = ctypes.windll.psapi.GetProcessMemoryInfo(handle, ctypes.byref(pmc), pmc.cb)

        def secs(f) -> float:
            return ((f.dwHighDateTime << 32) | f.dwLowDateTime) / 1e7
        out: dict = {}
        if ok:
            out["user"], out["sys"] = secs(ft[3]), secs(ft[2])
            out["cpu"] = out["user"] + out["sys"]
        if ok2:
            out["rss"] = pmc.PeakWorkingSetSize
        return out
    except (OSError, AttributeError, ImportError):
        return {}


# --- end to end --------------------------------------------------------------------------------------------------

_STALE_WARNED: set = set()
_TRACKED: dict = {}


def _tracked_buildinfo(root: Path) -> set | None:
    """The .tsbuildinfo files a checkout commits (git ls-files), as absolute paths; None for a tree without git
    (the prepared -ts7/-tests variants), where commits cannot be told from leftovers."""
    if root not in _TRACKED:
        _TRACKED[root] = None
        if (root / ".git").exists():
            try:
                out = subprocess.run(["git", "-C", str(root), "ls-files", "-z", "--", "*.tsbuildinfo"],
                                     capture_output=True, check=True).stdout.decode("utf-8", "replace")
                _TRACKED[root] = {root / f for f in out.split("\0") if f}
            except (OSError, subprocess.CalledProcessError):
                pass
    return _TRACKED[root]


def _skip_buildinfo(src: Path, s: Path) -> bool:
    tracked = _tracked_buildinfo(src)
    if tracked is not None and s in tracked:
        return False
    if s not in _STALE_WARNED:
        _STALE_WARNED.add(s)
        what = "not copied" if tracked is not None else "copied (no git here to tell a committed one from a leftover)"
        print(f"warning: pristine tree contains {s}; {what}", file=sys.stderr)
    return tracked is not None


def copy_tree(src: Path, dst: Path) -> None:
    """Copy a checkout; files under node_modules are hard-linked when possible (no compiler writes there).
    A .tsbuildinfo left in the pristine tree by a compiler run there would make every copy an incremental (near
    no-op) build: in a git checkout one it does not commit is skipped; elsewhere it is copied. Either is reported
    once (never run a compiler inside the pristine trees: copy them first)."""
    for dirpath, dirnames, filenames in os.walk(src):
        rel = Path(dirpath).relative_to(src)
        out = dst / rel
        out.mkdir(parents=True, exist_ok=True)
        in_modules = "node_modules" in rel.parts
        if rel == Path(".") and ".git" in dirnames:
            dirnames.remove(".git")
        keep = []
        for d in dirnames:
            s = Path(dirpath) / d
            if s.is_symlink():
                os.symlink(os.readlink(s), out / d, target_is_directory=True)
            else:
                keep.append(d)
        dirnames[:] = keep
        for f in filenames:
            s = Path(dirpath) / f
            if s.is_symlink():
                os.symlink(os.readlink(s), out / f)
            elif f.endswith(".tsbuildinfo") and not in_modules and _skip_buildinfo(src, s):
                pass
            elif in_modules:
                try:
                    os.link(s, out / f)
                except OSError:
                    shutil.copy2(s, out / f)
            else:
                shutil.copy2(s, out / f)


def rmtree(p: Path) -> None:
    if p.exists():
        shutil.rmtree(p, ignore_errors=True)


def parse_diagnostics(text: str) -> dict:
    """--extendedDiagnostics table: times in seconds, Memory used in bytes, Memory allocs as printed (tsgo: heap
    objects allocated; tssharp: bytes allocated, see Statistics.cs). -b prints an Aggregate block: use it."""
    rows: dict = {}
    agg: dict = {}
    for line in text.splitlines():
        m = re.match(r"^(Aggregate )?([A-Z][\w ]*?):\s+(\S+)$", line.strip())
        if not m:
            continue
        key, val = m.group(2), m.group(3)
        target = agg if m.group(1) else rows
        if val.endswith("s") and re.match(r"^[\d.]+s$", val):
            target[key] = float(val[:-1])
        elif val.endswith("K") and val[:-1].isdigit():
            target[key] = int(val[:-1]) * 1024
        elif val.isdigit():
            target[key] = int(val)
    return agg if agg else rows


def run_case(tool: str, binary: Path, pristine: Path, rundir: Path, c: dict, mode: str, logdir: Path,
             tag: str, diag: bool) -> dict:
    rmtree(rundir)
    copy_tree(pristine, rundir)
    args = [*c["args"], *MODES[mode], *(["--extendedDiagnostics"] if diag else []), "--pretty", "false"]
    out_path = logdir / f"{tag}.{tool}{'.diag' if diag else ''}.out"
    r = measure([str(binary), *args], rundir / c["cwd"], out_path)
    if diag:
        r["diag"] = parse_diagnostics(out_path.read_text(encoding="utf-8", errors="replace"))
    rmtree(rundir)
    return r


def median(xs: list) -> float | None:
    xs = [x for x in xs if x is not None]
    return statistics.median(xs) if xs else None


def summarize(runs: list[dict], diag_runs: list[dict]) -> dict:
    s = {k: median([r[k] for r in runs]) for k in ("wall", "cpu", "user", "sys", "rss")}
    s["wall_min"] = min(r["wall"] for r in runs)
    s["wall_max"] = max(r["wall"] for r in runs)
    s["foreign"] = median([r.get("foreign") for r in runs])
    s["exit"] = sorted({r["exit"] for r in runs + diag_runs})
    s["phases"] = {p: median([r["diag"].get(f"{p} time") for r in diag_runs]) for p in PHASES}
    for k in ("Memory used", "Memory allocs", "Files", "Instantiations", "Types"):
        s[k] = median([r["diag"].get(k) for r in diag_runs])
    return s


def e2e(args, tools: dict, out: Path) -> list[dict]:
    projects_dir = args.projects.resolve()
    only = set(args.only.split(",")) if args.only else None
    case_ids = set(args.cases.split(",")) if args.cases else None
    modes = args.modes.split(",")
    results = []
    logdir = out / "logs"
    logdir.mkdir(parents=True, exist_ok=True)
    rundir = out / "run"
    for p in PROJECTS:
        if only and p["name"] not in only:
            continue
        pristine = projects_dir / p["name"]
        if not pristine.is_dir():
            log(f"!!! {pristine} missing: run scripts/differential.py first or pass --fetch; skipped")
            continue
        for c in p["cases"]:
            if case_ids and c["id"] not in case_ids:
                continue
            for mode in modes:
                tag = f"{p['name']}.{c['id']}.{mode}"
                busy = machine_busy()
                warn = busy_warning(busy)
                log(f"--- {tag}: tsc {' '.join(c['args'] + MODES[mode])}   busy={busy}" + (f"   !!! {warn}" if warn
                                                                                            else ""))
                runs: dict = {t: [] for t in tools}
                diag_runs: dict = {t: [] for t in tools}
                for i in range(args.warmup + args.repeat):
                    for tool, binary in tools.items():
                        if args.quiet_wait:
                            wait_quiet(args.quiet_wait)
                        r = run_case(tool, binary, pristine, rundir / p["name"], c, mode, logdir, tag, False)
                        if i >= args.warmup:
                            runs[tool].append(r)
                    if i >= args.warmup:
                        log(f"    run {i - args.warmup + 1}: " + "  ".join(
                            f"{t} {runs[t][-1]['wall']:.2f}s" for t in tools))
                # Phase times come from separate runs: --extendedDiagnostics itself costs time after the compile
                # (both tools collect garbage twice and walk the program for the counts).
                for i in range(args.diag_repeat):
                    for tool, binary in tools.items():
                        diag_runs[tool].append(run_case(tool, binary, pristine, rundir / p["name"], c, mode, logdir,
                                                        tag, True))
                res = {"project": p["name"], "case": c["id"], "kind": c["kind"], "mode": mode,
                       "args": c["args"] + MODES[mode], "busy_before": busy,
                       "runs": runs, "diag_runs": diag_runs,
                       "summary": {t: summarize(runs[t], diag_runs[t]) for t in tools}}
                st, ss = res["summary"]["tsgo"], res["summary"]["tssharp"]
                if st["exit"] != ss["exit"]:
                    log(f"    !!! exit codes differ: tsgo {st['exit']} tssharp {ss['exit']}")
                log(f"    median wall tsgo {st['wall']:.2f}s tssharp {ss['wall']:.2f}s ratio {ss['wall'] / st['wall']:.2f}x")
                results.append(res)
                write_json(out, args, tools)  # keep partial results
    return results


# --- micro -------------------------------------------------------------------------------------------------------

GO_LINE = re.compile(r"^Benchmark(\w+)/(\S+?)(-\d+)?\s+(\d+)\s+([\d.]+) ns/op(?:\s+([\d.]+) B/op)?(?:\s+([\d.]+) allocs/op)?")


def micro_go(args, out: Path, reference: Path) -> list[dict]:
    tsc = reference / "tsc"
    micro = out / "micro"
    micro.mkdir(parents=True, exist_ok=True)
    scan_file = micro / "scan_bench_test.go"
    scan_file.write_text(GO_SCAN_BENCH)
    overlay = micro / "overlay.json"
    overlay.write_text(json.dumps({"Replace": {
        str((tsc / "internal" / "scanner" / "zz_bench_scan_test.go").resolve()): str(scan_file.resolve())}}))
    rows: dict = {}
    # empty.ts is left out (the .NET benchmarks do not have it): BenchmarkBind parses b.N files up front, and for
    # an empty file b.N reaches millions within the bench time.
    fixtures = "/^(checker|dom|Herebyfile|jsx)"
    for pkg, bench, extra in (("./internal/scanner", "Scan", ["-overlay", str(overlay)]),
                              ("./internal/parser", "Parse", []),
                              ("./internal/binder", "Bind", [])):
        text = run(["go", "-C", str(tsc), "test", *extra, "-run", "^$", "-bench", f"^Benchmark{bench}${fixtures}",
                    "-benchmem", "-count", str(args.go_count), "-benchtime", args.go_benchtime, pkg], capture=True)
        (micro / f"go-{bench}.txt").write_text(text)
        for line in text.splitlines():
            m = GO_LINE.match(line)
            if m:
                key = (m.group(1), m.group(2))
                rows.setdefault(key, []).append((float(m.group(5)), float(m.group(6) or 0), float(m.group(7) or 0)))
    return [{"bench": b, "fixture": f, "ns_op": median([v[0] for v in vals]), "bytes_op": median([v[1] for v in vals]),
             "allocs_op": median([v[2] for v in vals]), "samples": len(vals)} for (b, f), vals in rows.items()]


def micro_dotnet(args, out: Path, reference: Path) -> list[dict]:
    micro = out / "micro" / "bdn"
    rmtree(micro)
    dll = REPO / "artifacts" / "bin" / "TsSharp.Benchmarks" / "release" / "TsSharp.Benchmarks.dll"
    if not dll.exists():
        run(["dotnet", "build", str(REPO / "bench" / "TsSharp.Benchmarks"), "-c", "Release", "-nologo", "-v:q"])
    env = dict(os.environ, TSSHARP_REFERENCE=str(reference))
    cmd = ["dotnet", str(dll), "--filter", "*ParseBenchmarks*", "*BindBenchmarks*", "--inProcess",
           "--exporters", "json", "--artifacts", str(micro)]
    if args.bdn_job:
        cmd += ["--job", args.bdn_job]
    else:
        # A fixed iteration count: BDN's default (up to 100 iterations) takes longer than the in-process toolchain
        # allows for BindBenchmarks on checker.ts (it parses 16 files per iteration outside the measurement).
        cmd += ["--warmupCount", "3", "--iterationCount", str(args.bdn_iterations)]
    text = run(cmd, env=env, capture=True)
    (out / "micro" / "bdn.txt").write_text(text)
    rows = []
    for jf in sorted((micro / "results").glob("*-report-full-compressed.json")):
        data = json.loads(jf.read_text())
        for b in data["Benchmarks"]:
            m = re.search(r'Fixture: "([^"]*)"', b["FullName"])
            fixture = (m.group(1) if m else b["Parameters"]).split("/")[-1]
            rows.append({"bench": b["Method"], "fixture": fixture, "ns_op": b["Statistics"]["Median"],
                         "bytes_op": b["Memory"]["BytesAllocatedPerOperation"],
                         "gen0_per_1k": b["Memory"]["Gen0Collections"] * 1000 / max(b["Memory"]["TotalOperations"], 1),
                         "host": data["HostEnvironmentInfo"].get("RuntimeVersion")})
    return rows


# --- report ------------------------------------------------------------------------------------------------------

STATE: dict = {"env": {}, "micro": {}, "e2e": []}


def write_json(out: Path, args, tools: dict) -> None:
    STATE["args"] = {k: str(v) for k, v in vars(args).items()}
    STATE["tools"] = {k: str(v) for k, v in tools.items()}
    (out / "results.json").write_text(json.dumps(STATE, indent=1, default=str))


def fmt_s(x: float | None) -> str:
    return "-" if x is None else f"{x:.2f}"


def fmt_mb(x: float | None) -> str:
    return "-" if x is None else f"{x / 1024 / 1024:.0f}"


def ratio(a: float | None, b: float | None) -> str:
    return "-" if not a or b is None else f"{b / a:.2f}x"


def fmt_ns(x: float | None) -> str:
    if x is None:
        return "-"
    return f"{x / 1e6:.2f} ms" if x >= 1e5 else f"{x / 1e3:.1f} µs"


def fmt_bytes(x: float | None) -> str:
    if x is None:
        return "-"
    return f"{x / 1024 / 1024:.1f} MB" if x >= 1024 * 1024 else f"{x / 1024:.1f} KB"


def report(out: Path) -> str:
    env = STATE["env"]
    lines = [f"# Benchmark report ({env.get('date', '')})", "",
             f"- Machine: {env.get('cpu')}, {env.get('logical_cpus')} logical CPUs, {env.get('memory_gb')} GB, "
             f"{env.get('os')}",
             f"- tsgo: {env.get('tsgo_version')} ({env.get('go')}); tssharp: {env.get('tssharp_version')} "
             f"(NativeAOT, .NET SDK {env.get('dotnet')}), commit {env.get('commit')}", ""]
    micro = STATE["micro"]
    if micro.get("go") or micro.get("dotnet"):
        lines += ["## Micro (M1): per fixture, median ns/op", "",
                  "| Benchmark | Fixture | tsgo | tssharp | ratio | tsgo B/op | tssharp B/op | ratio | tsgo allocs/op |",
                  "|---|---|---:|---:|---:|---:|---:|---:|---:|"]
        go = {(r["bench"], r["fixture"]): r for r in micro.get("go", [])}
        order = ("Scan", "Parse", "Bind")
        for r in sorted(micro.get("dotnet", []), key=lambda r: order.index(r["bench"]) if r["bench"] in order else 9):
            g = go.get((r["bench"], r["fixture"]), {})
            lines.append(f"| {r['bench']} | {r['fixture']} | {fmt_ns(g.get('ns_op'))} | {fmt_ns(r['ns_op'])} | "
                         f"{ratio(g.get('ns_op'), r['ns_op'])} | {fmt_bytes(g.get('bytes_op'))} | "
                         f"{fmt_bytes(r['bytes_op'])} | {ratio(g.get('bytes_op'), r['bytes_op'])} | "
                         f"{g.get('allocs_op', '-')} |")
        lines.append("")
    if STATE["e2e"]:
        lines += ["## End to end (M7): median of the timed runs", "",
                  "Wall and CPU in seconds, peak RSS in MB; ratio = tssharp / tsgo.", "",
                  "| Project | Case | Mode | tsgo wall | tssharp wall | ratio | tsgo CPU | tssharp CPU | ratio | "
                  "tsgo RSS | tssharp RSS | ratio |",
                  "|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|"]
        for r in STATE["e2e"]:
            a, b = r["summary"]["tsgo"], r["summary"]["tssharp"]
            lines.append(f"| {r['project']} | {r['case']} | {r['mode']} | {fmt_s(a['wall'])} | {fmt_s(b['wall'])} | "
                         f"{ratio(a['wall'], b['wall'])} | {fmt_s(a['cpu'])} | {fmt_s(b['cpu'])} | "
                         f"{ratio(a['cpu'], b['cpu'])} | {fmt_mb(a['rss'])} | {fmt_mb(b['rss'])} | "
                         f"{ratio(a['rss'], b['rss'])} |")
        lines += ["", "### Phase times (--extendedDiagnostics, median, seconds: tsgo / tssharp)", "",
                  "| Project | Case | Mode | " + " | ".join(PHASES) + " |", "|---|---|---|" + "---:|" * len(PHASES)]
        for r in STATE["e2e"]:
            a, b = r["summary"]["tsgo"]["phases"], r["summary"]["tssharp"]["phases"]
            lines.append(f"| {r['project']} | {r['case']} | {r['mode']} | " +
                         " | ".join(f"{fmt_s(a[p])} / {fmt_s(b[p])}" for p in PHASES) + " |")
        lines += ["", "### Spread and machine state", "",
                  "Other CPU = CPU-seconds the rest of the machine used during a run (median; 0 when idle).", "",
                  "| Project | Case | Mode | tsgo wall min-max | tssharp wall min-max | exit codes | busy before | "
                  "other CPU tsgo / tssharp |",
                  "|---|---|---|---|---|---|---|---|"]
        for r in STATE["e2e"]:
            a, b = r["summary"]["tsgo"], r["summary"]["tssharp"]
            lines.append(f"| {r['project']} | {r['case']} | {r['mode']} | {a['wall_min']:.2f}-{a['wall_max']:.2f} | "
                         f"{b['wall_min']:.2f}-{b['wall_max']:.2f} | {a['exit']} / {b['exit']} | "
                         f"{r['busy_before']} | {fmt_s(a.get('foreign'))} / {fmt_s(b.get('foreign'))} |")
    text = "\n".join(lines) + "\n"
    (out / "report.md").write_text(text, encoding="utf-8")
    return text


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", type=Path, required=True, help="output directory (results.json, report.md, bin/, ...)")
    ap.add_argument("--projects", type=Path, help="directory with the prepared projects (differential WORKDIR/src)")
    ap.add_argument("--reference", type=Path, default=REPO / "external" / "TypeScript",
                    help="TypeScript 7.1.2 reference checkout (default: external/TypeScript)")
    ap.add_argument("--fetch", action="store_true", help="fetch + prepare the projects into --projects first "
                                                         "(scripts/differential.py's steps; needs git and npm)")
    ap.add_argument("--skip-build", action="store_true", help="reuse OUT/bin (or --tsgo/--tssharp)")
    ap.add_argument("--tsgo", type=Path)
    ap.add_argument("--tssharp", type=Path)
    ap.add_argument("--suites", default="micro,e2e", help="micro (= micro-go,micro-dotnet), e2e")
    ap.add_argument("--only", help="comma-separated project names")
    ap.add_argument("--cases", help="comma-separated case ids")
    ap.add_argument("--modes", default="parallel,single")
    ap.add_argument("--repeat", type=int, default=5, help="timed runs per tool, case and mode (median reported)")
    ap.add_argument("--warmup", type=int, default=1, help="untimed runs first")
    ap.add_argument("--quiet-wait", type=float, default=0, metavar="SECONDS",
                    help="before every run, wait up to SECONDS for the machine to be idle (shared machines)")
    ap.add_argument("--diag-repeat", type=int, default=3,
                    help="extra runs with --extendedDiagnostics per tool, case and mode, for the phase times")
    ap.add_argument("--go-count", type=int, default=5, help="go test -count")
    ap.add_argument("--go-benchtime", default="2s", help="go test -benchtime")
    ap.add_argument("--bdn-job", default="", help="BenchmarkDotNet --job (e.g. short, dry) instead of "
                                                    "3 warm-up + --bdn-iterations iterations")
    ap.add_argument("--bdn-iterations", type=int, default=20)
    args = ap.parse_args()

    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=True)
    reference = args.reference.resolve()
    if args.skip_build or (args.tsgo and args.tssharp):
        tools = default_tools(out)
    else:
        tools = build_tools(out, reference)
    if args.tsgo:
        tools["tsgo"] = args.tsgo.resolve()
    if args.tssharp:
        tools["tssharp"] = args.tssharp.resolve()
    STATE["env"] = environment(tools, reference)
    old = out / "results.json"
    if old.exists():  # keep the other suite's results when re-running one
        prev = json.loads(old.read_text())
        STATE["micro"] = prev.get("micro", {})
        STATE["e2e"] = prev.get("e2e", [])
    suites = set(args.suites.split(","))
    if "micro" in suites:
        suites |= {"micro-go", "micro-dotnet"}
    for suite, fn in (("micro-go", micro_go), ("micro-dotnet", micro_dotnet)):
        if suite in suites:
            log(f"=== {suite}   busy={machine_busy()}")
            STATE["micro"][suite.split("-")[1]] = fn(args, out, reference)
            write_json(out, args, tools)
    if "e2e" in suites:
        if not args.projects:
            raise SystemExit("--projects is required for the e2e suite")
        if args.fetch:
            sys.path.insert(0, str(REPO / "scripts"))
            import differential  # noqa: E402
            work = args.projects.resolve().parent
            want = {p["name"] for p in PROJECTS if not args.only or p["name"] in args.only.split(",")}
            for p in differential.PROJECTS:
                names = {p["name"]} | {f"{p['name']}-{v}" for v in p.get("variants", {})}
                if names & want:
                    differential.fetch_project(work, p)
                    for vname, spec in p.get("variants", {}).items():
                        differential.prepare_variant(work, p, vname, spec)
        done = e2e(args, tools, out)
        keys = {(r["project"], r["case"], r["mode"]) for r in done}
        STATE["e2e"] = [r for r in STATE["e2e"] if (r["project"], r["case"], r["mode"]) not in keys] + done
        order = {k: i for i, k in enumerate((p["name"], c["id"]) for p in PROJECTS for c in p["cases"])}
        STATE["e2e"].sort(key=lambda r: (order.get((r["project"], r["case"]), 99), list(MODES).index(r["mode"])))
    write_json(out, args, tools)
    log(report(out))
    return 0


if __name__ == "__main__":
    sys.exit(main())

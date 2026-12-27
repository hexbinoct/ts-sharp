#!/usr/bin/env python3
"""The public comparison of TypeScript's own compiler (tsc 7, the official program from npm) with tssharp: time and memory, on Linux, macOS and
Windows. How to use it on a machine: docs/MEASURING.md. What came out: docs/COMPARISON.md and the top of README.md, both written by "report".

    python3 scripts/compare.py setup WORK         # downloads tsc, builds tssharp, fetches the projects at fixed commits
    python3 scripts/compare.py run WORK           # everything, 1.5 to 3 hours. Interrupted? The same command goes on where it stopped
    python3 scripts/compare.py run WORK --quick   # few rounds, 15 to 20 minutes: does it all work here?
    python3 scripts/compare.py report             # the two texts, from benchmarks/results/*.json

Rules: each run starts from the same files, with nothing from an earlier run. The compilers take turns in random order, so that a machine that gets
slower affects all. One round that does not count comes first. Every run must print and write exactly the same as the others, or the
report says so. A series has as many rounds as fit into its time, 5 at least. The projects are data: none of their scripts run.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import platform
import random
import re
import shutil
import statistics
import subprocess
import sys
import tarfile
import threading
import time
from pathlib import Path

if sys.version_info < (3, 12):
    sys.exit(f"Python 3.12 or later is needed, and this is {platform.python_version()} (macOS: brew install python, then a new terminal).")
sys.path.insert(0, str(Path(__file__).resolve().parent))
import bench  # noqa: E402
import bench_lsp  # noqa: E402
import differential as diff  # noqa: E402
from process_memory import Sampler  # noqa: E402
try:
    from compare_projects import COMPARE_PROJECTS
except ImportError:
    COMPARE_PROJECTS = []

REPO = Path(__file__).resolve().parent.parent
RESULTS = REPO / "benchmarks" / "results"
VERSION = "7.1.2"
SYSTEM = platform.system()
WINDOWS = SYSTEM == "Windows"
EXE = ".exe" if WINDOWS else ""
MB = 1 << 20

# From bench.py: project -> the cases that count here. The other projects have all of theirs in compare_projects.py.
OWN = {"typescript6": ["compiler-noemit", "compiler-emit", "build"], "react-hook-form-tests": ["noemit"], "vscode-languageserver-node-ts7": ["build"],
       "type-fest": ["noemit"], "yjs-ts7": ["noemit"], "ky": ["emit"]}
TITLES = {"vscode": "VS Code", "sentry": "Sentry", "bluesky": "Bluesky", "playwright": "Playwright", "tldraw": "tldraw", "typeorm": "TypeORM", "trpc": "tRPC", "rxjs": "RxJS observable",
          "typescript6": "TypeScript 6", "react-hook-form-tests": "react-hook-form with tests", "vscode-languageserver-node-ts7": "vscode-languageserver-node", "yjs-ts7": "yjs"}
# Project, file, a name in it to ask about.
EDITOR = [("vscode", "src/vs/editor/browser/widget/codeEditor/codeEditorWidget.ts", "CodeEditorWidget"), ("typescript6", "src/compiler/program.ts", "createProgram"), ("vscode-languageserver-node-ts7", "client/src/common/client.ts", "BaseLanguageClient"),
          ("react-hook-form-tests", "src/logic/createFormControl.ts", "createFormControl")]


def log(text: str) -> None:
    print(text, flush=True)


def cases() -> list[dict]:
    found = []
    for p in COMPARE_PROJECTS + bench.PROJECTS:
        for c in p["cases"]:
            if p["name"] not in OWN or c["id"] in OWN[p["name"]]:
                found.append({**c, "project": p["name"], "title": TITLES.get(p["name"], p.get("title", p["name"]))})
    return found


def output_of(*command: str) -> str:
    try:
        return subprocess.run(command, capture_output=True, text=True, timeout=30).stdout.strip()
    except (OSError, subprocess.TimeoutExpired):
        return ""


# --- setup -------------------------------------------------------------------------------------------------------

def npm_platform() -> str:
    arch = "arm64" if platform.machine().lower() in ("arm64", "aarch64") else "x64"
    return f"{ {'Darwin': 'darwin', 'Windows': 'win32'}.get(SYSTEM, 'linux') }-{arch}"


def setup(work: Path, only: set[str] | None) -> None:
    missing = [t for t in ("git", "npm", "dotnet") if not shutil.which(t)]
    if missing:
        sys.exit(f"not found: {', '.join(missing)}. docs/MEASURING.md says what to install.")
    work.mkdir(parents=True, exist_ok=True)
    if not (work / "tsc" / "package").exists():
        (work / "tsc").mkdir(exist_ok=True)
        diff.run(["npm", "pack", f"@typescript/typescript-{npm_platform()}@{VERSION}"], cwd=work / "tsc")
        with tarfile.open(next((work / "tsc").glob("*.tgz"))) as archive:
            archive.extractall(work / "tsc", filter="data")
    publish = ["dotnet", "publish", str(REPO / "src" / "TsSharp.Cli"), "-c", "Release", "-r", diff.dotnet_rid(), "-nologo", "-v:q"]
    diff.run([*publish, "-o", str(work / "tssharp")])
    if SYSTEM == "Linux" and platform.machine() == "x86_64":
        diff.run([*publish, "-p:TsSharpGc=false", "-o", str(work / "tssharp-net")])
    for p in diff.PROJECTS + COMPARE_PROJECTS:
        wanted = [n for n in {c["project"] for c in cases()} if n == p["name"] or n.startswith(p["name"] + "-") and n[len(p["name"]) + 1:] in p.get("variants", {})]
        if only and not only & set(wanted) or not wanted or all((work / "src" / n / ".ready").exists() for n in wanted):
            continue
        diff.fetch_project(work, p)
        for n in wanted:
            if n != p["name"]:
                diff.prepare_variant(work, p, (v := n[len(p["name"]) + 1:]), p["variants"][v])
            (work / "src" / n / ".ready").touch()
    tree = Tree(work, "ky")
    small = next(c for c in cases() if c["project"] == "ky")
    results = {name: tree.run(exe, small["args"]) for name, exe in tools(work).items()}
    for name, r in results.items():
        log(f"{name}: {output_of(str(tools(work)[name]), '--version')}, exit code {r['exit']}, {r['wall']:.2f} s, {r['rss'] / MB:.0f} MB")
    if len({r["result"] for r in results.values()}) != 1:
        sys.exit("The compilers do not give the same result for a small project. Stop here, and report it.")
    log("Ready. Next: compare.py run")


def tools(work: Path) -> dict[str, Path]:
    found = {"tsc": work / "tsc" / "package" / "lib" / f"tsc{EXE}", "tssharp": work / "tssharp" / f"tssharp{EXE}", "tssharp-net": work / "tssharp-net" / f"tssharp{EXE}"}
    for name in ("tsc", "tssharp"):
        if not found[name].exists():
            sys.exit(f"{found[name]} is missing: run setup first")
    return {n: p for n, p in found.items() if p.exists()}


# --- one run -----------------------------------------------------------------------------------------------------

class Tree:
    """A copy of a project, and everything that a run changes in it is undone before the next one."""

    def __init__(self, work: Path, project: str):
        self.pristine, self.root = work / "src" / project, work / "run"
        self.log = work / "output.txt"
        if self.root.exists():
            diff.remove_tree(self.root)
        diff.copy_tree(self.pristine, self.root)
        self.before = self.files()

    def files(self) -> dict[str, tuple]:
        found = {}
        for folder, names, files in os.walk(self.root):
            names[:] = [n for n in names if n != "node_modules" and not diff.is_link(os.path.join(folder, n))]
            for name in files:
                path = os.path.join(folder, name)
                st = os.lstat(path)
                found[path] = (st.st_mtime_ns, st.st_size)
        return found

    def written(self) -> list[str]:
        return sorted(p for p, st in self.files().items() if self.before.get(p) != st)

    def undo(self) -> None:
        for path in self.written():
            if path in self.before:
                shutil.copy2(self.pristine / os.path.relpath(path, self.root), path)
                st = os.lstat(path)
                self.before[path] = (st.st_mtime_ns, st.st_size)
            else:
                os.unlink(path)
        if set(self.files()) != set(self.before):  # something was deleted
            diff.remove_tree(self.root)
            diff.copy_tree(self.pristine, self.root)
            self.before = self.files()

    def run(self, exe: Path, args: list[str], cwd: str = ".", keep: bool = False) -> dict:
        energy = energy_used()
        r = measure([str(exe), *args, "--pretty", "false"], self.root / cwd, self.log)
        if energy is not None:
            r["joule"] = energy_used() - energy
        text = self.log.read_bytes()
        found = hashlib.sha256(text + b"\0%d" % r["exit"])
        for path in self.written():
            found.update(os.path.relpath(path, self.root).replace("\\", "/").encode() + b"\0" + hashlib.sha256(content(path)).digest())
        r["result"] = found.hexdigest()[:16]
        r["text"] = text.decode("utf-8", "replace")
        if not keep:
            self.undo()
        return r


def content(path: str) -> bytes:
    """What a file says. The lists in a .tsbuildinfo are numbered in the order of the paths of all files, and the libraries of TypeScript are files beside
    tsc, but part of tssharp. So there, the numbers are replaced by the names that they stand for. Everything else is compared as it is."""
    data = Path(path).read_bytes()
    if not path.lower().endswith(".tsbuildinfo"):
        return data
    info = json.loads(data)
    names, lists = info.get("fileNames", []), info.pop("fileIdsList", [])
    if "referencedMap" in info:
        info["referencedMap"] = sorted([names[file - 1], sorted(names[i - 1] for i in lists[which - 1])] for file, which in info["referencedMap"])
    return json.dumps(info).encode()


def measure(command: list[str], cwd: Path, out: Path) -> dict:
    if WINDOWS:
        return bench.measure(command, cwd, out)
    busy = bench.busy_cpu_seconds()
    done = subprocess.run([sys.executable, "-I", "-S", str(REPO / "scripts" / "measure_one.py"), str(out), *command], cwd=cwd, stdout=subprocess.PIPE, check=True)
    r = json.loads(done.stdout)
    if busy is not None:
        r["foreign"] = max(0.0, bench.busy_cpu_seconds() - busy - r["cpu"])
    return r


def energy_used() -> float | None:
    """Joule since some moment, of the whole processor. Linux with Intel or AMD, if the file may be read (docs/MEASURING.md)."""
    try:
        return int(Path("/sys/class/powercap/intel-rapl:0/energy_uj").read_text()) / 1e6
    except (OSError, ValueError):
        return None


def speed() -> float:
    """Milliseconds for a fixed piece of work: shows a machine that got hot, or has something else to do."""
    begin = time.perf_counter()
    x = 0
    for i in range(1_500_000):
        x = (x * 31 + i) & 0xFFFFFFFF
    return round((time.perf_counter() - begin) * 1000, 1)


KEPT = ("wall", "cpu", "user", "sys", "rss", "faults", "foreign", "joule")


def series(tree: Tree, programs: dict[str, Path], args: list[str], cwd: str, budget: float, least: int, most: int, before=None) -> dict:
    """Rounds until the time is used up. before(name): prepares the tree for a run, which then finds what that has left."""
    rng = random.Random(1)
    data = {"args": args, "speed": [speed()], "runs": {n: [] for n in programs}, "results": {}}
    began, rounds = time.monotonic(), 0
    while rounds <= most:
        order = rng.sample(list(programs), len(programs))
        for name in order:
            if before:
                before(name)
            r = tree.run(programs[name], args, cwd)
            seen = data["results"].setdefault(name, [])
            if r["result"] not in seen:
                seen.append(r["result"])
            if rounds:
                data["runs"][name].append({k: round(r[k], 4) for k in KEPT if r.get(k) is not None})
            else:
                data.setdefault("exit", {})[name] = r["exit"]
            time.sleep(0.3)
        rounds += 1
        if rounds == 1:  # A round of minutes: fewer of them, since what disturbs a long run is small beside it.
            one = time.monotonic() - began
            least = min(least, 2 if one > 90 else 3 if one > 30 else least)
        if rounds > least and time.monotonic() - began > budget:
            break
    data["speed"].append(speed())
    data["same"] = len({tuple(sorted(v)) for v in data["results"].values()}) == 1 and all(len(v) == 1 for v in data["results"].values())
    return data


# --- everything --------------------------------------------------------------------------------------------------

class Store:
    def __init__(self, path: Path, quick: bool):
        self.path = path
        self.data = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"quick": quick, "machine": machine(), "series": {}}

    def has(self, key: str) -> bool:
        return key in self.data["series"]

    def put(self, key: str, value: dict) -> None:
        self.data["series"][key] = value
        self.path.write_text(json.dumps(self.data, indent=None, separators=(",", ":")), encoding="utf-8")


def machine() -> dict:
    """Nothing in here names the person or the computer."""
    if SYSTEM == "Linux":
        release = Path("/etc/os-release").read_text() if Path("/etc/os-release").exists() else ""
        name = (re.search(r'^PRETTY_NAME="?([^"\n]+)', release, re.M) or [None, "Linux"])[1] + f", kernel {platform.release()}"
        virtual = output_of("systemd-detect-virt") or "unknown"
        governor = Path("/sys/devices/system/cpu/cpu0/cpufreq/scaling_governor")
        power = (governor.read_text().strip() if governor.exists() else "unknown")
        plugged = [p.read_text().strip() for p in Path("/sys/class/power_supply").glob("A*/online")] if Path("/sys/class/power_supply").exists() else []
        mains = plugged[0] == "1" if plugged else None
    elif SYSTEM == "Darwin":
        name, virtual = f"macOS {platform.mac_ver()[0]}", "none" if output_of("sysctl", "-n", "kern.hv_vmm_present") == "0" else "vm"
        batt = output_of("pmset", "-g", "batt")
        power, mains = "low power mode" if re.search(r"lowpowermode\s+1", output_of("pmset", "-g")) else "normal", "AC Power" in batt
    else:
        import ctypes
        name, virtual = f"Windows {platform.release()} ({platform.version()})", "unknown"
        status = (ctypes.c_ubyte * 12)()
        ctypes.windll.kernel32.GetSystemPowerStatus(ctypes.byref(status))
        power, mains = re.sub(r".*\((.*)\).*", r"\1", output_of("powercfg", "/getactivescheme")) or "unknown", status[0] == 1
    cpu = bench.cpu_name()
    if WINDOWS:
        cpu = output_of("powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Processor).Name") or cpu
    return {"system": name, "cpu": cpu, "threads": os.cpu_count(), "cores": cores(), "memory_gb": bench.total_memory_gb(), "virtual": virtual, "power": power, "mains": mains,
            "date": time.strftime("%Y-%m-%d"), "commit": output_of("git", "-C", str(REPO), "rev-parse", "HEAD"), "source": output_of("git", "-C", str(REPO), "rev-parse", "HEAD:src/TsSharp.Compiler"), "changed": bool(output_of("git", "-C", str(REPO), "status", "--porcelain", "-uno")),
            "dotnet": output_of("dotnet", "--version"), "tsc": VERSION}


def cores() -> int | None:
    if SYSTEM == "Linux":
        found = {(Path(p) / "topology/core_cpus_list").read_text() for p in Path("/sys/devices/system/cpu").glob("cpu[0-9]*") if (Path(p) / "topology/core_cpus_list").exists()}
        return len(found) or None
    text = output_of("sysctl", "-n", "hw.physicalcpu") if SYSTEM == "Darwin" else output_of("powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Processor).NumberOfCores")
    return int(text) if text.isdigit() else None


def run(work: Path, quick: bool, only: str | None, budget_factor: float) -> None:
    programs = tools(work)
    both = {n: programs[n] for n in ("tsc", "tssharp")}
    RESULTS.mkdir(parents=True, exist_ok=True)
    m = machine()
    slug = re.sub(r"[^a-z0-9]+", "-", f"{npm_platform()} {re.sub(r'[(]R[)]|[(]TM[)]|CPU|@.*|[0-9]+th Gen|Core|Intel|Processor', ' ', m['cpu'])}".lower()).strip("-")
    path = work / f"{slug}{'-quick' if quick else ''}.json"
    store = Store(path, quick)
    if store.data["machine"].get("source") != m["source"] and not quick:
        sys.exit(f"{path} was begun with another version of ts-sharp. Go on with that one, or delete the file.")
    if m["mains"] is False:
        sys.exit("The computer runs on its battery. Connect the power supply.")
    busy = bench.machine_busy(3)
    if busy.get("cpu_busy", 0) > 0.05 or busy.get("load1", 0) > 1.5:
        log(f"!!! The computer has other things to do ({busy}). Close other programs, and wait a few minutes after it was started.")
    for key in ("virtual",):
        if m[key] not in ("none", "unknown"):
            log(f"!!! This is a virtual machine ({m[key]}). It will be in the report.")
    budget, least, most = (8, 1, 4) if quick else (75 * budget_factor, 5, 40)
    began = time.monotonic()

    def step(key: str, title: str, work_of) -> None:
        if store.has(key) or only and not re.search(only, key):
            return
        log(f"[{(time.monotonic() - began) / 60:5.1f} min] {title}")
        try:
            value = work_of()
        except Exception as e:  # one part that does not work on some system must not cost the others
            value = {"error": f"{type(e).__name__}: {e}"[:500]}
            log(f"    !!! {value['error']}")
        store.put(key, value)
        if "runs" in value and value["runs"].get("tssharp"):
            t, s = (statistics.median(r["wall"] for r in value["runs"][n]) for n in ("tsc", "tssharp"))
            x, y = (statistics.median(r.get("rss", 0) for r in value["runs"][n]) / MB for n in ("tsc", "tssharp"))
            log(f"    tsc {t:.2f} s, {x:.0f} MB   tssharp {s:.2f} s, {y:.0f} MB   {len(value['runs']['tsc'])} rounds   {'same result' if value.get('same') else '!!! THE RESULTS DIFFER'}")

    trees: dict[str, Tree] = {}

    def tree(project: str) -> Tree:
        if project not in trees:
            trees.clear()
            trees[project] = Tree(work, project)
        return trees[project]

    ready = [c for c in cases() if (work / "src" / c["project"]).exists()]
    for c in ready:
        name = f"{c['project']}/{c['id']}"
        step(f"cli/{name}/default", f"{c['title']}: tsc {' '.join(c['args'])}", lambda: series(tree(c["project"]), programs, c["args"], c["cwd"], budget, least, most))
        step(f"cli/{name}/single", f"{c['title']}, one thread", lambda: series(tree(c["project"]), both, [*c["args"], "--singleThreaded"], c["cwd"], budget / 2, least, most))
        step(f"phases/{name}", f"{c['title']}, what takes how long", lambda: phases(tree(c["project"]), both, c, 1 if quick else 3))
    large = [c for c in ready if c["kind"] == "noemit" and c["project"] in (("typescript6",) if quick else ("typescript6", "vscode", "type-fest"))]
    for c in large:
        for n in [k for k in (1, 2, 4, 8, 16) if k <= max(4, os.cpu_count())]:
            step(f"checkers/{c['project']}/{n}", f"{c['title']}, --checkers {n}", lambda: series(tree(c["project"]), both, [*c["args"], "--checkers", str(n)], c["cwd"], budget / 3, 2 if quick else 3, most))
    if (work / "src" / "typescript6").exists():
        for kind, title in (("nothing", "nothing has changed"), ("inside", "one file has changed, but not its types"), ("exports", "one file exports something new")):
            step(f"rebuild/typescript6/{kind}", f"TypeScript 6 --build again: {title}", lambda: rebuild(tree("typescript6"), both, kind, budget / 3, 2 if quick else 5))
        for name, exe in both.items():
            step(f"watch/typescript6/{name}", f"--watch: from saving a file to the result, {name}", lambda: watch(tree("typescript6"), exe, 3 if quick else 12))
    step("start/version", "start of the program: --version", lambda: series(tree("ky"), both, ["--version"], ".", 5, 10, 40))
    rounds = 1 if quick else 5
    for project, file, name in EDITOR:
        if (work / "src" / project).exists():
            step(f"editor/{project}", f"language server, {project}, {file}", lambda: editor(work / "src" / project, file, name, programs, rounds, 6 if quick else 20))
    step("size", "size of the programs", lambda: {n: {"program": p.stat().st_size, "with_libraries": sum(f.stat().st_size for f in p.parent.rglob("*") if f.is_file() and f.suffix not in (".pdb", ".dbg", ".map"))} for n, p in both.items()})
    shutil.copy2(path, RESULTS / path.name)
    failed = [k for k, v in store.data["series"].items() if "error" in v or v.get("same") is False]
    log(f"\nDone in {(time.monotonic() - began) / 60:.0f} minutes. The result: {RESULTS / path.name}")
    log(f"To look at: {', '.join(failed)}" if failed else "All results of both compilers were the same.")


def phases(tree: Tree, programs: dict, c: dict, rounds: int) -> dict:
    data: dict = {n: [] for n in programs}
    for _ in range(rounds):
        for name, exe in programs.items():
            data[name].append(bench.parse_diagnostics(tree.run(exe, [*c["args"], "--extendedDiagnostics"], c["cwd"])["text"]))
    return {"diagnostics": data}


def rebuild(tree: Tree, programs: dict, kind: str, budget: float, least: int) -> dict:
    file = tree.root / "src" / "compiler" / "core.ts"

    def before(name: str) -> None:
        # The first build is made by the same compiler, and does not count.
        tree.run(programs[name], ["-b", "src"], keep=True)
        if kind != "nothing":
            with open(file, "ab") as f:
                f.write(b"\n// a comment\n" if kind == "inside" else b"\nexport const benchValue = 1;\n")
    return series(tree, programs, ["-b", "src"], ".", budget, least, 15, before)


def watch(tree: Tree, exe: Path, edits: int) -> dict:
    file = tree.root / "src" / "compiler" / "core.ts"
    process = subprocess.Popen([str(exe), "-p", "src/compiler", "--noEmit", "--watch", "--preserveWatchOutput", "--pretty", "false"], cwd=tree.root, stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
    ready: list[float] = []
    changed = threading.Condition()

    def read() -> None:
        for line in process.stdout:
            if b"Watching for file changes" in line:
                with changed:
                    ready.append(time.perf_counter())
                    changed.notify()
    threading.Thread(target=read, daemon=True).start()
    memory = Sampler(0.05)
    memory.start(process.pid)

    def wait(count: int) -> float:
        with changed:
            if not changed.wait_for(lambda: len(ready) >= count, timeout=60):
                raise TimeoutError("no answer after a file was saved" if count > 1 else "the first check did not end")
            return ready[count - 1]
    begin = time.perf_counter()
    try:
        data = {"first": wait(1) - begin, "edits": []}
        for i in range(edits):
            time.sleep(0.7)
            with open(file, "ab") as f:
                f.write(b"\nexport const benchValue%d = 1;\n" % i)
            saved = time.perf_counter()
            data["edits"].append(wait(i + 2) - saved)
        data["memory"] = statistics.median(rss for _, rss in memory.samples[len(memory.samples) // 2:])
        return data
    finally:
        process.kill()
        process.wait()
        tree.undo()


def editor(root: Path, file: str, name: str, programs: dict, rounds: int, edits: int) -> dict:
    args = argparse.Namespace(project=root, file=file, hover=name, references=None, edits=edits, pause=0.05, idle=20 if rounds > 1 else 0, memory=True)
    numbers: dict = {n: {} for n in programs}
    answers = {}
    for i in range(rounds):
        order = list(programs)[i % len(programs):] + list(programs)[:i % len(programs)]
        for program in order:
            def add(operation, value, program=program):
                numbers[program].setdefault(operation, []).append(round(value, 2))
            answers[program] = bench_lsp.comparable(bench_lsp.run(str(programs[program]), args, {}, add))
            add("open to first errors", first_errors(programs[program], root, file))
    first = answers["tsc"]
    return {"numbers": numbers, "same": all(a[q] == first[q] for a in answers.values() for q in a.keys() & first.keys())}


def first_errors(exe: Path, root: Path, file: str) -> float:
    """From opening the file in a new server to its errors, as if somebody had just started the editor."""
    path = root / file
    server = bench_lsp.Server(str(exe), root)
    server.ask("initialize", {"processId": os.getpid(), "rootUri": root.as_uri(), "capabilities": bench_lsp.CAPABILITIES, "workspaceFolders": [{"uri": root.as_uri(), "name": root.name}]})
    server.notify("initialized", {})
    opened = time.perf_counter()
    server.notify("textDocument/didOpen", {"textDocument": {"uri": path.as_uri(), "languageId": "typescript", "version": 1, "text": path.read_text(encoding="utf-8")}})
    took = server.ask("textDocument/diagnostic", {"textDocument": {"uri": path.as_uri()}}, opened)[1]
    server.close()
    return took


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=["setup", "run", "report"])
    parser.add_argument("work", type=Path, nargs="?")
    parser.add_argument("--quick", action="store_true")
    parser.add_argument("--only", help="run: only the parts whose name fits this pattern; setup: projects, with commas")
    parser.add_argument("--time", type=float, default=1, help="more or less time for each series: 2 is twice as much")
    args = parser.parse_args()
    if args.command == "report":
        import compare_report
        return compare_report.write(RESULTS)
    if not args.work:
        parser.error("WORK is missing: a new folder outside of the repository")
    work = args.work.expanduser().resolve()
    if args.command == "setup":
        setup(work, set(args.only.split(",")) if args.only else None)
    else:
        run(work, args.quick, args.only, args.time)


if __name__ == "__main__":
    main()

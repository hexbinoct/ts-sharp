"""Test a garbage collector: a library that a program published with IlcStandaloneGCSupport loads from DOTNET_GCPath.

    python scripts/test_gc.py --lib /path/to/collector.so [--only stress,exit,limits,projects,lsp,api,tsc,baselines]
        [--setting NAME:VAR=VALUE,VAR=VALUE]... [--threads 1,4,16] [--seeds 3] [--soak SECONDS] [--jobs N] [--out DIR]

Publishes gcstress (tests/TsSharp.GcStress), tssharp and the baseline runner once, into DIR (default: artifacts/gc). Then,
once for each setting (environment variables only for the library under test; without --setting, none):

  stress      gcstress with several numbers of threads and seeds, with and without other threads that collect, and mixed.
              A crash is blamed on the test that was running, and the others still run
  exit        the end of a process while threads allocate and collect
  limits      systems that refuse something: a thread, or much address space (ulimit -v). The program must work with less.
              On Windows: a job in which a process may only have so much memory (tests/gcfaults/job.py)
  projects    tssharp on projects made of TypeScript's own test files, and on those given with --project DIR: output, exit
              code and every written file must be the same as with the built-in collector
  lsp         a session of an editor with the language server: the same answers
  api         scripts/api_diff.py: the same answers of tssharp --api
  tsc         TypeScript's command line tests in one process of the baseline runner, compiled with NativeAOT
  baselines   its compiler tests (--baselines-filter REGEX; "" for all), likewise. Both parts write to artifacts/baselines
  hunt        many short runs of gcstress with random settings of ts-sharp's collector and its checks (TSGC_VERIFY=1), for
              --hunt seconds, --jobs / 2 at a time so that threads lose their processor in bad moments. Not by default
  coreclr     gcstress and the command line tests as normal .NET programs (JIT), which load the same library. Not by default:
              a collector for NativeAOT alone need not support it (docs/GC-TESTS.md)

Without --lib, tests the built-in collector, i.e. the tests themselves; or, with --gcstress and --tssharp, programs that have a
collector inside (docs/GC-RUNTIME.md). Then --reference is a normal tssharp to compare with. Prints one line for each job and, at the end, the
failures with the command that repeats each. The exit code is 1 if there are any. Several jobs run at the same time, but not
more threads than --jobs (default: the number of processors).

On Windows there is no library: publish gcstress and tssharp with the collector inside, and use --gcstress, --tssharp and --reference (docs/GC-WINDOWS.md).
"""
import argparse
import concurrent.futures
import hashlib
import json
import os
import re
import shlex
import shutil
import signal
import subprocess
import sys
import threading
import time
from pathlib import Path

from bench_lsp import CAPABILITIES, Server

ROOT = Path(__file__).resolve().parent.parent
CASES = ROOT / "external" / "TypeScript" / "tsc" / "testdata" / "tests" / "cases" / "compiler"
PARTS = ["stress", "exit", "limits", "projects", "lsp", "api", "tsc", "baselines"]
WINDOWS = os.name == "nt"
RID = "linux-x64" if sys.platform == "linux" else "win-x64" if WINDOWS else None

# Compiler options for the generated projects. Each project gets the next ones.
OPTIONS = [
    {"strict": True, "declaration": True, "sourceMap": True, "outDir": "out"},
    {"strict": False, "allowJs": True, "checkJs": True, "outDir": "out", "module": "commonjs"},
    {"composite": True, "strict": True, "outDir": "out", "target": "es2017"},
    {"noEmit": True, "strict": True, "noUnusedLocals": True, "exactOptionalPropertyTypes": True},
]


class Pool:
    """Runs jobs at the same time, as long as the processors they need are free."""

    def __init__(self, processors):
        self.processors = self.free = processors
        self.changed = threading.Condition()
        self.executor = concurrent.futures.ThreadPoolExecutor(64)
        self.jobs = []

    def add(self, name, needs, work):
        self.jobs.append((name, min(needs, self.processors), work))

    def run(self):
        """The failures: (name, what happened)."""
        failures = []

        def one(name, needs, work):
            start = time.monotonic()
            try:
                problem, note = work()
            except Exception as e:  # a bug of this script must not look like success
                problem, note = f"{type(e).__name__}: {e}", ""
            with self.changed:
                self.free += needs
                self.changed.notify_all()
                print(f"{'FAIL' if problem else 'ok  '} {name} ({time.monotonic() - start:.0f} s){' ' + note if note else ''}", flush=True)
                if problem:
                    print("     " + problem.replace("\n", "\n     "), flush=True)
                    failures.append((name, problem))

        running = []
        # The big ones first, so that they do not wait until the end.
        for name, needs, work in sorted(self.jobs, key=lambda job: -job[1]):
            with self.changed:
                self.changed.wait_for(lambda: self.free >= needs)
                self.free -= needs
            running.append(self.executor.submit(one, name, needs, work))
        for job in running:
            job.result()
        self.jobs = []
        return failures


def describe(code):
    if WINDOWS and code >= 1 << 31:
        names = {0xC0000005: "access violation", 0xC0000409: "fail fast", 0xC00000FD: "stack overflow", 0xC0000374: "damaged heap", 0x80000003: "breakpoint", 0xC0000602: "fail fast"}
        return f"crash {code:#x} ({names.get(code, 'NTSTATUS')})"
    return f"killed by {signal.Signals(-code).name}" if code < 0 else f"exit code {code}"


def executable(path):
    path = Path(path).resolve()
    return path.with_name(path.name + ".exe") if WINDOWS and path.suffix != ".exe" else path


def dotnet(*arguments):
    print("dotnet " + shlex.join(map(str, arguments)), flush=True)
    done = subprocess.run(["dotnet", *map(str, arguments)], cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    if done.returncode:
        sys.exit(done.stdout[-4000:])


class Tester:
    def __init__(self, args):
        self.args = args
        self.out = Path(args.out).resolve()
        self.out.mkdir(parents=True, exist_ok=True)
        self.lib = Path(args.lib).resolve() if args.lib else None
        self.pool = Pool(args.jobs)
        self.logs = self.out / "logs"
        self.logs.mkdir(exist_ok=True)

    # Programs

    def program(self, project, name, given, *options):
        """The published program. It is only published if it is not there yet, or --publish was given."""
        if given:
            return str(executable(given))
        path = executable(self.out / "bin" / name / name)
        if self.args.publish or not path.exists():
            runtime = ["-r", RID] if RID else []
            dotnet("publish", project, "-c", "Release", *runtime, "-m:2", "-p:IlcStandaloneGCSupport=true", *options, "-o", path.parent)
        return str(path)

    @property
    def gcstress(self):
        return self.program("tests/TsSharp.GcStress", "gcstress", self.args.gcstress)

    @property
    def tssharp(self):
        return self.program("src/TsSharp.Cli", "tssharp", self.args.tssharp)

    @property
    def reference_program(self):
        return str(executable(self.args.reference)) if self.args.reference else self.tssharp

    @property
    def baselines(self):
        return self.program("tests/TsSharp.Baselines", "TsSharp.Baselines", self.args.baselines, "-p:PublishAot=true", "-p:ServerGarbageCollection=true")

    def environment(self, setting):
        """setting: None for the reference, i.e. the built-in collector as it is."""
        environment = {name: value for name, value in os.environ.items() if not re.match(r"(DOTNET|COMPlus)_gc", name, re.I)}
        if setting is not None:
            if self.lib:
                environment["DOTNET_GCPath"] = str(self.lib)
            environment |= setting
        return environment

    def execute(self, command, setting, timeout, cwd=None, log=None):
        """The exit code (None after a timeout) and the output."""
        process = subprocess.Popen(command, cwd=cwd, env=self.environment(setting), stdout=subprocess.PIPE, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
        try:
            output, _ = process.communicate(timeout=timeout)
            code = process.returncode
        except subprocess.TimeoutExpired:
            process.kill()
            output, _ = process.communicate()
            code = None
        output = output.decode(errors="replace").replace("\r\n", "\n")
        if log:
            (self.logs / f"{re.sub('[^-.=,0-9A-Za-z]+', '_', log)}.log").write_text(output)
        return code, output

    def repeat(self, command, setting):
        variables = ({"DOTNET_GCPath": str(self.lib)} if self.lib else {}) | setting
        if WINDOWS:  # for PowerShell
            quoted = lambda text: "'" + str(text).replace("'", "''") + "'"
            return " ".join([*(f"$env:{name}={quoted(value)};" for name, value in variables.items()), "&", *map(quoted, command)])
        return " ".join([*(f"{name}={shlex.quote(value)}" for name, value in variables.items()), shlex.join(map(str, command))])

    # Stress

    def stress(self, name, setting, arguments, timeout):
        """Runs gcstress. After a crash, goes on behind the test that crashed."""
        program = self.gcstress
        _, listed = self.execute([program, "--list", *arguments], setting, 60)
        left = [line.split()[0] for line in listed.splitlines() if re.match(r"[\w-]+\.[\w-]+( \(alone\))?$", line)]
        problems = [] if left else ["the list of tests is empty:\n" + listed[-1000:]]
        whole = "--mixed" in arguments or "--soak" in arguments
        part = 0
        while left:
            only = [] if part == 0 else ["--only", f"^({'|'.join(map(re.escape, left))})$"]
            # A second --only replaces the first
            command = [program, *arguments, *only]
            code, output = self.execute(command, setting, timeout, log=f"{name}.{part}")
            part += 1
            problems += [f"{failure}\n{self.repeat([program], setting)} {again}" for failure, again in re.findall(r"^FAIL +(.*?)\n +repeat: (.*)$", output, re.M | re.S)]
            if code in (0, 1):
                break
            started = re.findall(r"^start +(\S+)", output, re.M)
            what = "no end after %d s" % timeout if code is None else describe(code)
            tail = "\n".join(line for line in output.splitlines()[-12:] if not line.startswith(("ok ", "start ")))
            culprit = started[-1] if started else "the start"
            problems.append(f"{culprit}: {what}\n{tail}\n{self.repeat(command, setting)}")
            if whole or not started or culprit not in left:
                break
            left = left[left.index(culprit) + 1:]
        last = output.splitlines()[-1] if left and output.strip() else ""
        return "\n".join(problems), last if not problems else f"{len(problems)} problems"

    def add_stress(self, label, setting):
        self.gcstress  # publish it now
        common = ["--scale", str(self.args.scale), "--hang", "600"]
        if self.args.tests:
            common += ["--only", self.args.tests]
        for seed in range(1, self.args.seeds + 1):
            for threads in self.args.threads:
                for collector in (0, 7):
                    arguments = [*common, "--seed", str(seed), "--threads", str(threads), *(["--collector", str(collector)] if collector else [])]
                    name = f"{label}stress threads={threads} seed={seed}{' collector' if collector else ''}"
                    self.pool.add(name, 1 + min(threads, 3) // 2 + (1 if collector else 0), lambda name=name, arguments=arguments: self.stress(name, setting, arguments, 1800))
            arguments = [*common, "--seed", str(seed), "--threads", "6", "--mixed", str(self.args.mixed)]
            name = f"{label}stress mixed seed={seed}"
            self.pool.add(name, 4, lambda name=name, arguments=arguments: self.stress(name, setting, arguments, self.args.mixed * 5 + 300))
        if self.args.soak:
            arguments = [*common, "--seed", str(int(time.time())), "--soak", str(self.args.soak)]
            self.pool.add(f"{label}soak", 4, lambda: self.stress(f"{label}soak", setting, arguments, self.args.soak * 2 + 600))

    def add_exit(self, label, setting):
        program = self.gcstress

        def ends():
            problems = []
            for seed in range(1, 26):
                for mode in ("return", "exit"):
                    command = [program, "--exit", mode, "--seed", str(seed), "--threads", "4"]
                    code, output = self.execute(command, setting, 60)
                    if code != 7:
                        problems.append(f"{'no end after 60 s' if code is None else describe(code)} instead of exit code 7\n{output[-500:]}\n{self.repeat(command, setting)}")
            return "\n".join(problems[:3]) + (f"\nand {len(problems) - 3} more" if len(problems) > 3 else ""), "50 processes"

        self.pool.add(f"{label}exit", 2, ends)

    def add_limits(self, label, setting):
        program = self.gcstress
        if WINDOWS:
            job = [sys.executable, str(ROOT / "tests" / "gcfaults" / "job.py")]
            test = ["--threads", "4", "--scale", "0.5", "--hang", "100"]
            small = {"TSGC_THREADS": "4", "TSGC_FIRST_BUDGET_MB": "16", "TSGC_MIN_BUDGET_MB": "8"}
            cases = {
                "memory of 8 MB": ([program, "--only", "graph|memory.gaps|memory.reuse-small", "--scale", "0.2", "--hang", "50"], {"TSGC_MEMORY_MB": "8"}),
                # The collector sees the limit, and collects more often.
                "job of 600 MB": ([*job, "600", program, *test, "--only", "graph.random|graph.wide|memory.reuse|finalizer.once"], {}),
                # It is told that there is more. So the system refuses memory: it has to collect, and then to say that there is none.
                "job of 600 MB, not known": ([*job, "600", program, *test, "--only", "graph.random|memory.reuse|memory.exhausted"], {**small, "TSGC_MEMORY_MB": "16000", "GCSTRESS_MEMORY_MB": "600"}),
            }
            for name, (command, here) in cases.items():
                def works(command=command, here={**here, **setting}, name=name):
                    code, output = self.execute(command, here, 300, log=f"{label}limits {name}")
                    return "" if code == 0 else f"{'no end after 300 s' if code is None else describe(code)}\n{output[-600:]}\n{self.repeat(command, here)}", ""
                self.pool.add(f"{label}limits: {name}", 2, works)
            return
        library = self.out / "nothread.so"
        subprocess.run(["cc", "-shared", "-fPIC", "-O1", "-o", library, ROOT / "tests" / "gcfaults" / "nothread.c", "-ldl"], check=True)
        test = ["--only", "graph.random|graph.wide|finalizer.once", "--scale", "0.2", "--hang", "30"]
        small = {"TSGC_THREADS": "4", "TSGC_FIRST_BUDGET_MB": "16", "TSGC_MIN_BUDGET_MB": "8"}
        cases = {f"thread {n} refused": ([program, *test], {**small, "LD_PRELOAD": str(library), "NOTHREAD": str(n)}) for n in (1, 2, 3)}
        # More is alive than the collector thinks there is memory for.
        cases["memory of 8 MB"] = ([program, "--only", "graph|memory.gaps|memory.reuse-small", "--scale", "0.2", "--hang", "50"], {"TSGC_MEMORY_MB": "8"})
        # Garbage of several GB, large and small, and objects outside of the heap (Type objects), which may now be close to it.
        test = ["--only", "graph.random|root.types|root.frozen|memory.reuse-(small|large)|memory.exhausted", "--scale", "0.5", "--hang", "50"]
        for size in (100, 20, 3, 1.5):  # GB
            cases[f"address space of {size} GB"] = (["sh", "-c", f'ulimit -v {int(size * 1_000_000)}; exec "$0" "$@"', program, *test], {})
        for name, (command, here) in cases.items():
            def works(command=command, here={**here, **setting}, name=name):
                code, output = self.execute(command, here, 60, log=f"{label}limits {name}")
                return "" if code == 0 else f"{'no end after 60 s' if code is None else describe(code)}\n{output[-600:]}\n{self.repeat(command, here)}", ""
            self.pool.add(f"{label}limits: {name}", 1, works)

    # Beginnings of tests that go together in one short run
    HUNTS = ["graph.random", "graph.random|graph.shapes|memory.zeroed", "graph.old|thread.shared|root.guessed", "memory.gaps|interior.end|handle.churn",
             "thread.start|thread.all|finalizer.con|dependent.while", "graph.random|root.big|thread.hash|thread.many|thread.lock|thread.wait|workload.dict", "graph.copy|memory.large|weak.while",
             "workload.projects|workload.parallel", "graph.stores|graph.old|graph.handed",
             "graph.just-old|graph.large", "graph.handed|graph.just-old"]

    def add_hunt(self, label, setting):
        program = self.gcstress
        end = None
        seeds = iter(range(self.args.hunt_seed, sys.maxsize))
        counts = {"runs": 0, "all": 0, "partial": 0}
        problems = []

        def one():
            while time.monotonic() < end and len(problems) < 5:
                seed = next(seeds)
                command = [program, "--only", self.args.hunt_tests or self.HUNTS[seed % len(self.HUNTS)], "--seed", str(seed), "--scale", "0.15", "--threads", "4", "--collector", "2",
                           "--hang", "30", *(["--region", "64"] if seed // 7 % 2 or "TSGC_STICKY" in setting else [])]  # partial collections only happen in a compilation
                here = {"TSGC_VERIFY": "1", "TSGC_STATS": "1", "TSGC_THREADS": str(3 + seed // 2 % 2)}
                if seed // 3 % 2:
                    here |= {"TSGC_MIN_BUDGET_MB": "1", "TSGC_FIRST_BUDGET_MB": "1"}
                here |= setting
                if "TSGC_STICKY" in setting and "TSGC_STICKY_FROM_MB" not in setting:  # the size at which it begins to look only at new objects
                    here["TSGC_STICKY_FROM_MB"] = str([1, 3, 8, 20][seed // 5 % 4])
                code, output = self.execute(command, here, 60)
                counts["runs"] += 1
                if stats := re.search(r"^GC: (\d+) collections, (\d+) of them partial", output, re.M):
                    counts["all"] += int(stats[1])
                    counts["partial"] += int(stats[2])
                if code != 0:
                    (self.logs / f"hunt-{seed}.log").write_text(output)
                    what = "no end after 60 s" if code is None else describe(code)
                    lines = [line for line in output.splitlines() if not line.startswith(("ok ", "start "))]
                    problems.append(f"seed {seed}: {what}\n" + "\n".join(lines[:4]) + f"\n{self.repeat(command, here)}")

        def hunt():
            nonlocal end
            end = time.monotonic() + self.args.hunt
            threads = [threading.Thread(target=one) for _ in range(max(2, self.args.jobs // 2))]
            for thread in threads:
                thread.start()
            for thread in threads:
                thread.join()
            return "\n".join(problems), f"{counts['runs']} runs from seed {self.args.hunt_seed}, {len(problems)} failed, {counts['all']} collections, {counts['partial']} partial"

        self.pool.add(f"{label}hunt", self.args.jobs, hunt)

    # Projects

    def make_projects(self):
        """Folders with a tsconfig.json, which are not written to."""
        source = self.out / "projects"
        if not source.exists() or self.args.publish:
            shutil.rmtree(source, ignore_errors=True)
            files = [f for f in sorted(CASES.glob("*.ts")) if f.stat().st_size < 60_000]
            size = self.args.files
            # Spread over the alphabet: neighbours test the same.
            for number in range(self.args.projects):
                chosen = files[number::max(1, len(files) // size)][:size]
                folder = source / f"corpus-{number:02}"
                folder.mkdir(parents=True)
                for file in chosen:
                    shutil.copy(file, folder)
                options = {"moduleDetection": "force", "skipLibCheck": True, "target": "es2022", "module": "esnext", **OPTIONS[number % len(OPTIONS)]}
                (folder / "tsconfig.json").write_text(json.dumps({"compilerOptions": options, "include": ["*"]}, indent=1))
            for config in sorted((ROOT / "tests" / "fixtures").rglob("tsconfig.json")):
                shutil.copytree(config.parent, source / ("fixture-" + config.parent.name))
        return [*sorted(p for p in source.iterdir() if p.is_dir()), *map(Path, self.args.project)]

    def compile(self, project, arguments, setting, name):
        """Everything that a compilation leaves behind."""
        folder = self.out / "work" / re.sub(r"\W+", "_", name) / project.name
        shutil.rmtree(folder, ignore_errors=True)
        shutil.copytree(project, folder, symlinks=True)
        before = {f: f.stat().st_mtime_ns for f in folder.rglob("*") if f.is_file()}
        program = self.reference_program if setting is None else self.tssharp
        code, output = self.execute([program, *arguments, "--pretty", "false"], setting, 900, cwd=folder)
        # Messages can contain absolute paths.
        place = str(folder)
        files = {str(f.relative_to(folder)): hashlib.sha256(f.read_bytes().replace(place.encode(), b"PROJECT")).hexdigest() for f in sorted(folder.rglob("*"))
                 if f.is_file() and before.get(f) != f.stat().st_mtime_ns}
        shutil.rmtree(folder.parent, ignore_errors=True)
        return code, output.replace(place, "PROJECT"), files

    def add_projects(self, label, setting):
        self.tssharp
        modes = {"parallel": ["-p", "."], "single": ["-p", ".", "--singleThreaded"], "build": ["-b"]}
        for project in self.make_projects():
            for mode, arguments in modes.items():
                name = f"{label}project {project.name} {mode}"

                def compare(project=project, arguments=arguments, name=name):
                    expected = self.reference(f"{project.name} {arguments}", lambda: self.compile(project, arguments, None, name + " reference"))
                    actual = self.compile(project, arguments, setting, name)
                    if actual == expected:
                        return "", f"{len(expected[1].splitlines())} lines, {len(expected[2])} files"
                    problems = []
                    if actual[0] != expected[0]:
                        problems.append(f"{'no end' if actual[0] is None else describe(actual[0])} instead of {describe(expected[0])}\n{actual[1][-800:]}")
                    elif actual[1] != expected[1]:
                        lines = [f"- {a}\n+ {b}" for a, b in zip(expected[1].splitlines(), actual[1].splitlines()) if a != b]
                        problems.append(f"different output ({len(actual[1].splitlines())} instead of {len(expected[1].splitlines())} lines)\n" + "\n".join(lines[:5]))
                    different = [f for f in expected[2].keys() | actual[2].keys() if expected[2].get(f) != actual[2].get(f)]
                    if different and actual[0] == expected[0]:
                        problems.append(f"{len(different)} different files: {sorted(different)[:5]}")
                    return "\n".join([*problems, f"cd {project} # or a copy\n{self.repeat([self.tssharp, *arguments], setting)}"]), ""

                self.pool.add(name, 1 if mode == "single" else 2, compare)

    references = {}
    reference_locks = {}

    def reference(self, key, make):
        """What the built-in collector gives: made once."""
        lock = self.reference_locks.setdefault(key, threading.Lock())
        with lock:
            if key not in self.references:
                self.references[key] = make()
            return self.references[key]

    # Servers

    def wrapper(self, name, program, setting):
        """A program for scripts that take the path of one, and cannot set variables."""
        path = self.out / "wrappers" / re.sub(r"\W+", "_", name)
        path.parent.mkdir(exist_ok=True)
        mine = self.environment(setting)
        changed = {k: v for k, v in mine.items() if os.environ.get(k) != v}
        unset = [k for k in os.environ if k not in mine]
        if WINDOWS:
            path = path.with_suffix(".cmd")
            path.write_text("@echo off\n" + "".join(f"set {k}=\n" for k in unset) + "".join(f"set {k}={v}\n" for k, v in changed.items()) + f'"{program}" %*\nexit /b %ERRORLEVEL%\n')
            return str(path)
        path.write_text("#!/bin/sh\n" + "".join(f"unset {k}\n" for k in unset) + "".join(f"export {k}={shlex.quote(v)}\n" for k, v in changed.items())
                        + f'exec {shlex.quote(str(program))} "$@"\n')
        path.chmod(0o755)
        return str(path)

    def session(self, program, project, rounds):
        """An editor that opens files, asks and types. Returns the answers in order."""
        server = Server(program, project)
        answers = []

        def ask(method, params):
            answers.append((method, json.dumps(server.ask(method, params)[0], sort_keys=True)))

        server.ask("initialize", {"processId": os.getpid(), "rootUri": project.as_uri(), "capabilities": CAPABILITIES,
                                  "workspaceFolders": [{"uri": project.as_uri(), "name": project.name}]})
        server.notify("initialized", {})
        files = sorted(project.glob("*.ts"), key=lambda f: -f.stat().st_size)[:12]
        if not files:  # a real project
            files = [f for f in sorted(project.rglob("*.ts")) if not f.name.endswith(".d.ts") and not {"node_modules", "tests"} & set(f.parts)]
            files = files[::max(1, len(files) // 10)][:10]
        for number in range(rounds):
            for file in files:
                text = file.read_text(encoding="utf-8-sig", errors="replace").replace("\r\n", "\n")
                document = {"uri": file.as_uri()}
                server.notify("textDocument/didOpen", {"textDocument": {**document, "languageId": "typescript", "version": 1, "text": text}})
                lines = text.split("\n")
                places = [{"line": n, "character": m.start()} for n, line in enumerate(lines) for m in re.finditer(r"\b[A-Za-z_]\w*", line)]
                ask("textDocument/diagnostic", {"textDocument": document})
                ask("textDocument/documentSymbol", {"textDocument": document})
                ask("textDocument/foldingRange", {"textDocument": document})
                ask("textDocument/semanticTokens/full", {"textDocument": document})
                for place in places[number::max(1, len(places) // 20)]:
                    at = {"textDocument": document, "position": place}
                    ask("textDocument/hover", at)
                    ask("textDocument/definition", at)
                    ask("textDocument/references", {**at, "context": {"includeDeclaration": True}})
                    ask("textDocument/completion", at)
                version = 1
                for n in range(0, len(lines), max(1, len(lines) // 8)):
                    version += 1
                    server.notify("textDocument/didChange", {"textDocument": {**document, "version": version}, "contentChanges": [
                        {"range": {"start": {"line": n, "character": 0}, "end": {"line": n, "character": 0}}, "text": f"const added{n} = {{ a: {n}, b: [\"{n}\"] }};\n"}]})
                    ask("textDocument/hover", {"textDocument": document, "position": {"line": n, "character": 8}})
                    ask("textDocument/diagnostic", {"textDocument": document})
                server.notify("textDocument/didClose", {"textDocument": document})
        if self.lib and Path(program).parent.name == "wrappers" and "reference" not in program and sys.platform == "linux":
            if str(self.lib) not in Path(f"/proc/{server.process.pid}/maps").read_text():
                sys.exit(f"{self.tssharp} did not load {self.lib}: was it published with IlcStandaloneGCSupport=true?")
        server.close()
        return answers

    def add_lsp(self, label, setting):
        projects = [p for p in self.make_projects() if p.name.startswith("corpus")][:2] if not self.args.lsp_project else map(Path, self.args.lsp_project)
        for project in projects:
            def compare(project=project):
                def reference():
                    # Twice: what differs then (the order of some completions) says nothing about the collector.
                    program = self.wrapper(f"reference {project.name}", self.reference_program, None)
                    first, second = (self.session(program, project, self.args.lsp_rounds) for _ in range(2))
                    return [a if a == b else (a[0], None) for a, b in zip(first, second)]
                expected = self.reference(f"lsp {project.name}", reference)
                program = self.wrapper(f"{label}lsp {project.name}", self.tssharp, setting)
                try:
                    actual = self.session(program, project, self.args.lsp_rounds)
                except (SystemExit, OSError, KeyError) as e:
                    return f"the language server failed: {e}\n{program} --lsp --stdio", ""
                different = [(n, a, b) for n, (a, b) in enumerate(zip(expected, actual)) if a[1] is not None and a != b]
                stable = sum(a[1] is not None for a in expected)
                if different or len(actual) != len(expected):
                    n, a, b = different[0]
                    return f"{len(different)} of {stable} answers differ, first number {n}, {a[0]}:\n- {a[1][:300]}\n+ {b[1][:300]}\n{program} --lsp --stdio", ""
                return "", f"{stable} equal answers, {len(expected) - stable} not comparable"
            self.pool.add(f"{label}lsp {project.name}", 2, compare)

    def add_api(self, label, setting):
        def compare():
            program = self.wrapper(f"{label}api", self.tssharp, setting)
            reference = self.wrapper("api reference", self.reference_program, None)
            command = [sys.executable, str(ROOT / "scripts" / "api_diff.py"), reference, program]
            code, output = self.execute(command, None, 1800)
            return "" if code == 0 else f"{output[-1500:]}\n{shlex.join(command)}", output.splitlines()[0] if code == 0 else ""
        self.tssharp
        self.pool.add(f"{label}api", 2, compare)

    # Baselines: they write to artifacts/baselines, so one at a time

    def add_baselines(self, label, setting, part):
        jobs = {"baselines": ["run", "--no-scoreboard", *(["--filter", self.args.baselines_filter] if self.args.baselines_filter else [])]}
        if part == "tsc":
            jobs = {folder: ["tsc", "--subfolder", folder] for folder in ("tsc", "tsbuild", "tscWatch", "tsbuildWatch")}
        self.run_baselines(label, setting, jobs, [self.baselines])

    baseline_lock = threading.Lock()

    def run_baselines(self, label, setting, jobs, program):
        def result(arguments, setting, log):
            with self.baseline_lock:
                code, output = self.execute([*program, *arguments], setting, 7200, cwd=ROOT, log=log)
                details = ROOT / "artifacts" / "baselines" / "results.tsv"
                if arguments[0] == "run" and code == 0:
                    output = details.read_text()
                return code, output

        for name, arguments in jobs.items():
            def compare(name=name, arguments=arguments):
                expected = self.reference(f"{program} {name}", lambda: result(arguments, None, name + " reference"))
                code, output = result(arguments, setting, label + name)
                if (code, output) == expected:
                    return "", f"{len(output.splitlines())} equal lines"
                command = self.repeat([*program, *arguments], setting)
                if code != expected[0]:
                    return f"{'no end' if code is None else describe(code)} instead of {describe(expected[0])}\n{output[-1500:]}\n{command}", ""
                lines = sorted(set(output.splitlines()) ^ set(expected[1].splitlines()))
                return f"{len(lines)} lines differ:\n" + "\n".join(line[:300] for line in lines[:10]) + "\n" + command, ""
            self.pool.add(f"{label}{name}", self.args.jobs, compare)

    def add_coreclr(self, label, setting):
        """The same programs with the JIT. Without tiers, so that unused variables do not keep objects alive."""
        folder = self.out / "bin" / "coreclr"
        for project in ("TsSharp.GcStress", "TsSharp.Baselines"):
            if self.args.publish or not (folder / project).exists():
                dotnet("publish", f"tests/{project}", "-c", "Release", "-m:2", "-p:PublishAot=false", "-p:UseAppHost=false", "-o", folder / project)
        setting = {**setting, "DOTNET_TieredCompilation": "0"}
        dll = folder / "TsSharp.GcStress" / "gcstress.dll"

        def stress():
            command = ["dotnet", str(dll), "--threads", "4", *(["--only", self.args.tests] if self.args.tests else [])]
            code, output = self.execute(command, setting, 1800, log=f"{label}coreclr stress")
            bad = [line for line in output.splitlines() if line.startswith("FAIL")]
            if code == 0:
                return "", output.splitlines()[-1]
            started = re.findall(r"^start +(\S+)", output, re.M)[-1:]
            return "\n".join([*bad, *([] if code == 1 else [f"{started}: {'no end' if code is None else describe(code)}\n{output[-800:]}"]), self.repeat(command, setting)]), ""

        self.pool.add(f"{label}coreclr stress", 2, stress)
        jobs = {f"coreclr {folder}": ["tsc", "--subfolder", folder] for folder in ("tsc", "tsbuildWatch")}
        self.run_baselines(label, setting, jobs, ["dotnet", str(folder / "TsSharp.Baselines" / "TsSharp.Baselines.dll")])

    def run(self):
        failures = []
        for text in self.args.setting or [""]:
            name, _, variables = text.rpartition(":")
            setting = dict(v.split("=", 1) for v in variables.split(",") if v)
            label = f"[{name or variables}] " if text else ""
            for part in self.args.only:
                if part in ("tsc", "baselines"):
                    self.add_baselines(label, setting, part)
                else:
                    getattr(self, "add_" + part)(label, setting)
            failures += self.pool.run()
        print(f"\n{len(failures)} jobs failed" + "".join(f"\n\n{name}\n{problem}" for name, problem in failures))
        return 1 if failures else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--lib", help="the collector; the built-in one if not given")
    parser.add_argument("--only", type=lambda s: s.split(","), default=PARTS)
    parser.add_argument("--setting", action="append", help="may be repeated; NAME: is optional")
    parser.add_argument("--out", default=ROOT / "artifacts" / "gc")
    parser.add_argument("--publish", action="store_true", help="again, also if the programs are there")
    parser.add_argument("--gcstress", help="a published program, instead of publishing one")
    parser.add_argument("--tssharp", help="likewise")
    parser.add_argument("--baselines", help="likewise")
    parser.add_argument("--reference", help="a published tssharp that gives the expected results; --tssharp if not given")
    parser.add_argument("--jobs", type=int, default=os.cpu_count())
    parser.add_argument("--tests", help="stress: only tests that match this")
    parser.add_argument("--threads", type=lambda s: [int(n) for n in s.split(",")], default=[1, 4, 16])
    parser.add_argument("--seeds", type=int, default=2)
    parser.add_argument("--scale", type=float, default=1)
    parser.add_argument("--mixed", type=int, default=60, help="seconds")
    parser.add_argument("--soak", type=int, default=0, help="seconds")
    parser.add_argument("--hunt", type=int, default=270, help="seconds")
    parser.add_argument("--hunt-tests", help="only these, instead of all in turn")
    parser.add_argument("--hunt-seed", type=int, default=1, help="the first")
    parser.add_argument("--projects", type=int, default=16)
    parser.add_argument("--files", type=int, default=60, help="in each generated project")
    parser.add_argument("--project", action="append", default=[], help="another folder with a tsconfig.json")
    parser.add_argument("--lsp-project", action="append", help="another folder for the session of the editor, instead of the generated ones")
    parser.add_argument("--lsp-rounds", type=int, default=1)
    parser.add_argument("--baselines-filter", default="^compiler/[a-c]")
    args = parser.parse_args()
    unknown = set(args.only) - {*PARTS, "coreclr", "hunt"}
    if unknown:
        parser.error(f"no such part: {', '.join(unknown)}")
    if args.lib and not Path(args.lib).exists():
        parser.error(f"{args.lib} does not exist")
    return Tester(args).run()


if __name__ == "__main__":
    sys.exit(main())

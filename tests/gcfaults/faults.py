"""Prove that tests/TsSharp.GcStress notices the mistakes a garbage collector can make.

    python tests/gcfaults/faults.py build --runtime DIR --out DIR     # DIR: dotnet/runtime at the tag v11.0.1
    python tests/gcfaults/faults.py run --lib OUT/libgcfaults.so --gcstress PATH [--only REGEX] [--jobs N] [--scale X]

build makes .NET's own collector as a stand-alone library, with the faults of faults.patch in it: the environment variable
GCFAULT switches on one of them, and without it the library is a correct collector. Needs clang, cmake and ninja.

run starts gcstress once for each fault and test, and prints which tests fail with which fault, as a table in Markdown. It first
runs all tests without a fault: they must pass. How long that takes decides when a test hangs. The exit code is 1 if one fails,
or if a fault is not noticed. A fault that eight tests have noticed is not tried with the others, unless --all is given. The
tests that were written for a fault come first (EXPECTED).
"""
import argparse
import concurrent.futures
import json
import os
import re
import resource
import shutil
import signal
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
PATCH = HERE / "faults.patch"
ENOUGH = 8

# Beginnings of the names of the tests that ought to notice a fault with this in its name.
EXPECTED = {
    "zeroed": ["memory.zeroed", "memory.large"], "header": ["memory."], "short": ["memory.sizes", "memory."], "large": ["memory.", "finalizer.large", "interior."],
    "array": ["graph.", "memory."], "pointers": ["graph."], "root": ["interior.", "root."], "range": ["root.guessed", "graph."], "static": ["root."],
    "pinned": ["handle."], "handle": ["handle."], "ref-counted": ["handle."], "weak": ["weak.", "finalizer."], "frozen": ["root."], "dependent": ["dependent."],
    "finali": ["finalizer.", "weak."], "suppress": ["finalizer."], "registration": ["finalizer."], "critical": ["finalizer."], "thread": ["thread.", "root.thread"],
    "old-to-new": ["graph.old"], "card": ["graph.old"], "marked": ["graph."], "mark-overflow": ["graph."], "": ["api."],
}


def build(args):
    source = Path(args.runtime) / "src"
    out = Path(args.out).resolve()
    copy = out / "source"
    shutil.rmtree(copy, ignore_errors=True)
    shutil.copytree(source / "coreclr" / "gc", copy / "coreclr" / "gc")
    shutil.copytree(source / "native" / "minipal", copy / "native" / "minipal")
    (copy / "coreclr" / "inc").mkdir()
    for name in ("gcmsg.inl", "cdacdata.h"):
        shutil.copy(source / "coreclr" / "inc" / name, copy / "coreclr" / "inc")
    subprocess.run(["patch", "-p1", "-s", "-i", PATCH], cwd=copy / "coreclr" / "gc", check=True)
    subprocess.run(["cmake", "-G", "Ninja", "-S", HERE, "-B", out, f"-DGC_SOURCE={copy}", "-DCMAKE_C_COMPILER=clang",
                    "-DCMAKE_CXX_COMPILER=clang++", "-DCMAKE_BUILD_TYPE=None"], check=True, stdout=subprocess.DEVNULL)
    subprocess.run(["ninja", "-C", out, f"-j{args.jobs}"], check=True)
    print(out / "libgcfaults.so")


def run(args):
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    added = "".join(line for line in PATCH.read_text().splitlines() if line.startswith("+"))
    faults = [f for f in dict.fromkeys(re.findall(r'GC_FAULT ?\("([\w-]+)"\)', added)) if re.search(args.only, f)]
    tests = [line.split()[0] for line in subprocess.check_output([args.gcstress, "--list"], text=True).splitlines()]
    environment = {**os.environ, "DOTNET_GCPath": str(Path(args.lib).resolve()), "DOTNET_gcServer": "0", "DOTNET_gcConcurrent": "0",
                   "DOTNET_GCgen0size": "400000"} # hexadecimal: 4 MB, so that there are many collections

    limits = {}

    def one(fault, test):
        """None if the test passes, otherwise how it fails."""
        command = [args.gcstress, "--only", f"^{re.escape(test)}$", "--scale", str(args.scale), "--threads", "3"]
        start = time.monotonic()
        try:
            done = subprocess.run(command, env={**environment, "GCFAULT": fault}, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=limits.get(test, 120))
        except subprocess.TimeoutExpired:
            return "does not end"
        if not fault:
            limits[test] = max(3, 5 * (time.monotonic() - start))
        output = done.stdout.decode(errors="replace")
        if done.returncode == 0:
            return None
        if message := re.search(r"^FAIL +\S+ (.*)", output, re.M):
            return message[1]
        return f"killed by {signal.Signals(-done.returncode).name}" if done.returncode < 0 else f"exit code {done.returncode}"

    def names(some):
        return ", ".join(some[:6]) + (f" and {len(some) - 6} more" if len(some) > 6 else "") or "-"

    broken = missed = 0
    with concurrent.futures.ThreadPoolExecutor(args.jobs) as pool:
        if args.times and Path(args.times).exists():
            limits.update(json.loads(Path(args.times).read_text()))
        else:
            for test, problem in zip(tests, pool.map(lambda t: one("", t), tests)):
                if problem:
                    broken += 1
                    print(f"fails without a fault: {test}: {problem}")
            if args.times and not broken:
                Path(args.times).write_text(json.dumps(limits, indent=1))
        if args.header:
            print("| Fault | Tests that fail with a message | Tests that crash or hang |\n| --- | --- | --- |", flush=True)
        for fault in faults:
            first = [start for part, starts in EXPECTED.items() if part in fault for start in starts]
            order = sorted(tests, key=lambda t: next((i for i, start in enumerate(first) if t.startswith(start)), len(first)))
            results = {}
            for at in range(0, len(order), args.jobs):
                if not args.all and sum(map(bool, results.values())) >= ENOUGH:
                    break
                some = order[at:at + args.jobs]
                results.update(zip(some, pool.map(lambda t: one(fault, t), some)))
            crashed = [t for t, problem in results.items() if problem and re.match("killed|exit code|does not end", problem)]
            noticed = [t for t, problem in results.items() if problem and t not in crashed]
            missed += not (crashed or noticed)
            print(f"| {fault} | {names(noticed)} | {names(crashed)} |", flush=True)
            if args.verbose:
                for test in results:
                    if results[test]:
                        print(f"{fault}: {test}: {results[test]}", file=sys.stderr, flush=True)
    if missed:
        print(f"\n{missed} of {len(faults)} faults are not noticed")
    return 1 if broken or missed else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    b = commands.add_parser("build")
    b.add_argument("--runtime", required=True)
    b.add_argument("--out", required=True)
    b.add_argument("--jobs", type=int, default=2)
    r = commands.add_parser("run")
    r.add_argument("--lib", required=True)
    r.add_argument("--gcstress", required=True)
    r.add_argument("--only", default="")
    r.add_argument("--jobs", type=int, default=3)
    r.add_argument("--scale", type=float, default=0.3)
    r.add_argument("--all", action="store_true", help="all tests for each fault")
    r.add_argument("--times", help="a file for the time limits of the tests: if it is there, they are not measured again")
    r.add_argument("--no-header", dest="header", action="store_false")
    r.add_argument("--verbose", action="store_true")
    args = parser.parse_args()
    return build(args) if args.command == "build" else run(args)


if __name__ == "__main__":
    sys.exit(main())

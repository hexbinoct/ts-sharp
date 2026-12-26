"""Prove that the tests notice what can go wrong when ts-sharp's collector looks only at new objects (TSGC_STICKY=1).

    python tests/gcfaults/cards.py plant TREE               # changes the collector in TREE, another checkout of this repository, with cards.patch
    dotnet publish tests/TsSharp.GcStress -c Release -r linux-x64 -p:TsSharpGc=true -p:TsSharpGcHeaders=false -o OUT       # there
    python tests/gcfaults/cards.py run OUT/gcstress [--seeds 6]

There is one fault for each path on which a reference gets into an old object, and for each edge where the search for it could go wrong;
TSGC_FAULT=number switches one on. "run" runs the test that is meant for each fault with several seeds: all must fail. Without a
fault, all tests must pass. The exit code is 1 otherwise. A fault without a test is a path that no program has had so far: the JIT makes no such
stores, and "run" says so if that changes.
"""
import argparse
import concurrent.futures
import os
import subprocess
import sys
from pathlib import Path

FAULTS = {  # what is left out or wrong, and the test that must notice it
    1: ("plain stores", "graph.old-to-new"),
    2: ("stores as tail calls", None),
    3: ("compare-exchange", "graph.old-to-new"),
    4: ("exchange", "graph.old-to-new"),
    5: ("stores into large objects", "graph.just-old"),
    6: ("bulk copies", "graph.just-old"),
    7: ("the first card of a bulk copy", "graph.just-old"),
    8: ("the last card of a bulk copy", "graph.just-old"),
    9: ("the whole block of the current run counts as new", "graph.just-old"),
    10: ("the map of used memory is read one place too far", "graph.just-old"),
    11: ("bundles", "graph.just-old"),
    12: ("an object that begins before the first card of a stretch", "graph.just-old"),
    13: ("objects that begin in the last card of a stretch", "graph.just-old"),
    14: ("the next large object in a stretch", "graph.large-neighbours"),
    15: ("large arrays of structs", "graph.just-old"),
    16: ("a new large object in an old place counts as old", "graph.large-neighbours"),
    17: ("the first object of each run counts as old", "graph.just-old"),
    18: ("some cards are cleared without a look", "graph.just-old"),
    19: ("stores are patched three collections too late", "graph.just-old"),
    20: ("dependent handles in partial collections", "graph.old-to-new"),
    21: ("strong handles in partial collections", "graph.old-to-new"),
    22: ("cards at the beginning of a block", "graph.just-old"),
    23: ("stores to the second half of a page of a large object", "graph.just-old"),
    24: ("bulk copies into large objects", "graph.just-old"),
    25: ("the first object of each run of a thread that has ended counts as old", "graph.old-to-new"),
}
ENVIRONMENT = {"TSGC_CHECK_CARDS": "1", "TSGC_STATS": "1", "TSGC_THREADS": "2", "TSGC_STICKY": "1", "TSGC_STICKY_FROM_MB": "1", "TSGC_PARTIAL_BUDGET_MB": "1",
               "TSGC_FIRST_BUDGET_MB": "1", "TSGC_MIN_BUDGET_MB": "1"}


def plant(tree):
    return subprocess.run(["git", "apply", "--verbose", Path(__file__).resolve().parent / "cards.patch"], cwd=tree).returncode


def run(program, seeds, jobs):
    def fails(fault, test, seed):
        command = [program, "--region", "64", "--only", f"^({test})$", "--seed", str(seed), "--scale", "0.25", "--threads", "2", "--hang", "50"]
        try:
            return subprocess.run(command, env={**os.environ, **ENVIRONMENT, "TSGC_FAULT": str(fault)}, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60).returncode != 0
        except subprocess.TimeoutExpired:
            return True

    data = Path(program).read_bytes()
    problems = 0
    with concurrent.futures.ThreadPoolExecutor(jobs) as pool:
        def count(fault, test):
            return sum(pool.map(lambda seed: fails(fault, test, seed), range(1, seeds + 1)))
        wrong = count(0, "|".join(sorted({test for _, test in FAULTS.values() if test})))
        problems += wrong != 0
        print(f"| Fault | Test | Runs that fail |\n| --- | --- | ---: |\n| none | all of these | {wrong} of {seeds} |")
        for number, (what, test) in FAULTS.items():
            if test is None:
                there = data.count(bytes([0x3E, 0x48, 0x89, 0x37, 0xC3]))
                problems += there != 0
                print(f"| {number}. {what} | {'the program has ' + str(there) + ': this needs a test' if there else 'the program has none'} | |")
                continue
            found = count(number, test)
            problems += found != seeds
            print(f"| {number}. {what} | {test} | {found} of {seeds} |", flush=True)
    return 1 if problems else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("plant").add_argument("tree")
    r = commands.add_parser("run")
    r.add_argument("gcstress")
    r.add_argument("--seeds", type=int, default=6)
    r.add_argument("--jobs", type=int, default=3)
    args = parser.parse_args()
    return plant(args.tree) if args.command == "plant" else run(str(Path(args.gcstress).resolve()), args.seeds, args.jobs)


if __name__ == "__main__":
    sys.exit(main())

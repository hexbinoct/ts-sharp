"""Prove that the tests notice what can go wrong in ts-sharp's collector, most of all when it looks only at new objects (TSGC_STICKY=1).

    python tests/gcfaults/cards.py plant TREE               # changes the collector in TREE, another checkout of this repository, with cards.patch
    dotnet publish tests/TsSharp.GcStress -c Release -r linux-x64 -p:TsSharpGc=true -p:TsSharpGcHeaders=false -o OUT       # there
    python tests/gcfaults/cards.py run OUT/gcstress [--seeds 6] [--faults 27,28]

There is one fault for each path on which a reference gets into an old object, for each edge where the search for it could go wrong, and for the tables
of handles and locks (27 to 29 and 34 need a build without object headers);
TSGC_FAULT=number switches one on. "run" runs the test that is meant for each fault with several seeds: all must fail. Without a
fault, all tests must pass. The exit code is 1 otherwise.
"""
import argparse
import concurrent.futures
import os
import subprocess
import sys
from pathlib import Path

FAULTS = {  # what is left out or wrong, and the test that must notice it
    1: ("plain stores", "graph.old-to-new"),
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
    25: ("the first object of each run of a thread that has ended counts as old", "thread.objects-of-the-ended"),
    26: ("medium objects that died in a gap keep it", "memory.reuse-medium-gaps"),
    27: ("the lock of a living object is forgotten", "thread.many-locks"),
    28: ("locks of dead objects stay", "thread.abandoned-locks"),
    29: ("locks are marked only after dead objects with finalizers were looked for", "thread.locks-waited-for"),
    30: ("handles are given back although one of them is in use", "handle.few-of-many"),
    31: ("some places in the table of handles are given twice", "handle.few-of-many"),
    32: ("the end of a project does not count right after a collection", "memory.end-of-project"),
    33: ("the first collection of a server counts as one on which a partial one can build", "graph.random"),
    34: ("the last object of a block ends where the next one begins", "interior.beginning"),
}
AS_SERVER = {33}  # with TSGC_AGING=1, and not as a compilation
ENVIRONMENT = {"TSGC_CHECK_CARDS": "1", "TSGC_STATS": "1", "TSGC_THREADS": "2", "TSGC_STICKY": "1", "TSGC_STICKY_FROM_MB": "1", "TSGC_PARTIAL_BUDGET_MB": "1",
               "TSGC_FIRST_BUDGET_MB": "1", "TSGC_MIN_BUDGET_MB": "1"}


def plant(tree):
    return subprocess.run(["git", "apply", "--verbose", Path(__file__).resolve().parent / "cards.patch"], cwd=tree).returncode


def run(program, seeds, jobs, faults):
    def fails(fault, test, seed):
        command = [program, *([] if fault in AS_SERVER else ["--region", "64"]), "--only", f"^({test})$", "--seed", str(seed), "--scale", "0.25", "--threads", "2", "--hang", "50"]
        try:
            return subprocess.run(command, env={**os.environ, **ENVIRONMENT, "TSGC_FAULT": str(fault), "TSGC_AGING": str(int(fault in AS_SERVER))}, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60).returncode != 0
        except subprocess.TimeoutExpired:
            return True

    chosen = {number: fault for number, fault in FAULTS.items() if not faults or number in faults}
    problems = 0
    with concurrent.futures.ThreadPoolExecutor(jobs) as pool:
        def count(fault, test):
            return sum(pool.map(lambda seed: fails(fault, test, seed), range(1, seeds + 1)))
        wrong = count(0, "|".join(sorted({test for _, test in chosen.values()})))
        problems += wrong != 0
        print(f"| Fault | Test | Runs that fail |\n| --- | --- | ---: |\n| none | all of these | {wrong} of {seeds} |")
        for number, (what, test) in chosen.items():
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
    r.add_argument("--faults", type=lambda s: [int(n) for n in s.split(",")], help="only these numbers")
    args = parser.parse_args()
    return plant(args.tree) if args.command == "plant" else run(str(Path(args.gcstress).resolve()), args.seeds, args.jobs, args.faults)


if __name__ == "__main__":
    sys.exit(main())

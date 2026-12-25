"""Objects that were never stored into the heap, and who allocates them (docs/GC-REFCOUNT.md, src/TsSharp.Gc/link/refcount.cpp with RC=8).

    python3 sites.py functions PROGRAM-WITH-SYMBOLS > functions.txt
    TSSHARP_RC_FUNCTIONS=functions.txt TSSHARP_RC_SITES=sites.txt PROGRAM ...
    python3 sites.py report sites.txt PROGRAM-WITH-SYMBOLS [ROWS]
"""
import bisect
import collections
import pathlib
import re
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
SHORT = re.compile("TsSharp_Compiler_TsSharp_|S_P_CoreLib_System_Collections_(?:Generic|Concurrent)_|S_P_CoreLib_System_|S_P_CoreLib_|System_Collections_Immutable_System_Collections_Immutable_")


def symbols(path):
    functions, types = [], {}
    for line in subprocess.run(["nm", "-n", path], capture_output=True, text=True, check=True).stdout.splitlines():
        address, _, rest = line.partition(" ")
        if not address:
            continue
        kind, _, name = rest.partition(" ")
        if kind in "tT":
            functions.append((int(address, 16), name))
        elif match := re.match(r"_ZTV\d+(.*)", name):
            types[int(address, 16)] = SHORT.sub("", match[1]).replace(" ", "_")
    return functions, types


if sys.argv[1] == "functions":
    seen = set()
    for address, name in symbols(sys.argv[2])[0]:
        if address not in seen:
            print(f"{address:x} {int(name.startswith('TsSharp_'))}")
            seen.add(address)
    sys.exit()

functions, types = symbols(sys.argv[3])
rows = int(sys.argv[4]) if len(sys.argv) > 4 else 20
starts = [address for address, _ in functions]


def name_of(address):
    i = bisect.bisect_right(starts, address) - 1
    return SHORT.sub("", functions[i][1]) if address and i >= 0 else "?"


total = [0] * 4
by_type, by_pair, by_function = (collections.defaultdict(lambda: [0] * 4) for _ in range(3))
callers = collections.defaultdict(collections.Counter)
for line in pathlib.Path(sys.argv[2]).read_text().splitlines():
    kind, function, direct, *numbers = line.split()
    kind, function = types.get(int(kind, 16), kind), name_of(int(function, 16))
    numbers = [int(n) for n in numbers]
    for sums in (total, by_type[kind], by_pair[kind, function], by_function[function]):
        for i, n in enumerate(numbers):
            sums[i] += n
    callers[kind][function] += numbers[3]
MB = 1 << 20
print(f"{total[0] / 1e6:.2f} M objects, {total[1] / MB:.1f} MB; never stored into the heap: {total[2] / 1e6:.2f} M objects, {total[3] / MB:.1f} MB\n")
print("| Type | never stored MB | objects | of all of this type | mostly allocated in |\n|---|---:|---:|---:|---|")
for kind, n in sorted(by_type.items(), key=lambda item: -item[1][3])[:rows]:
    where = ", ".join(f"`{f}` {100 * b / n[3]:.0f} %" for f, b in callers[kind].most_common(3))
    print(f"| `{kind}` | {n[3] / MB:.1f} | {n[2]:,} | {100 * n[3] / n[1]:.0f} % | {where} |")
print("\n| Allocated in | type | never stored MB | objects | of all of them |\n|---|---|---:|---:|---:|")
for (kind, function), n in sorted(by_pair.items(), key=lambda item: -item[1][3])[:rows * 2]:
    print(f"| `{function}` | `{kind}` | {n[3] / MB:.1f} | {n[2]:,} | {100 * n[3] / n[1]:.0f} % |")

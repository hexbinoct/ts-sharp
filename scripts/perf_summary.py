#!/usr/bin/env python3
"""Summarize a Linux `perf record -g` profile of the NativeAOT tssharp binary (docs/BENCHMARKS.md, "Where the time
goes"):

    perf record -F 1999 -g -o run.data -- OUT/bin/tssharp/tssharp -p . --noEmit --singleThreaded
    python3 scripts/perf_summary.py run.data [--top 30] [--inclusive] [--gc-sites] [--perf /path/to/perf]

Prints the exclusive share by category (GC, runtime helpers, CoreLib, TsSharp, other), the top exclusive symbols,
optionally the top inclusive TsSharp methods, and with --gc-sites the GC + allocation-helper samples attributed to
the first managed frame on the stack (the allocation site that triggered the collection).
"""

from __future__ import annotations

import argparse
import collections
import re
import subprocess


def report(perf: str, data: str, children: bool) -> list[tuple[float, float | None, str]]:
    args = [perf, "report", "-i", data, "--stdio", "--sort", "symbol", "-g", "none", "--percent-limit", "0.05",
            "--children" if children else "--no-children"]
    out = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True).stdout
    rows = []
    for line in out.splitlines():
        m = re.match(r"^\s+([\d.]+)%\s+(?:([\d.]+)%\s+)?\[[.k]\]\s+(.*?)\s*$", line)
        if m:
            rows.append((float(m.group(1)), float(m.group(2)) if m.group(2) else None, m.group(3)))
    return rows


def is_gc(sym: str) -> bool:
    return bool(re.match(r"(WKS|SVR)::", sym)) or "gc_heap" in sym


def category(sym: str) -> str:
    if is_gc(sym):
        return "GC"
    if sym.startswith("Rh"):
        return "runtime helpers (allocation, write barrier, casts)"
    if sym.startswith("S_P_CoreLib"):
        return "CoreLib"
    if sym.startswith("TsSharp_Compiler"):
        return "TsSharp"
    return "other native (kernel, libc, ...)"


def short(sym: str) -> str:
    sym = re.sub(r"^TsSharp_Compiler_TsSharp_", "", sym)
    return re.sub(r"^S_P_CoreLib_System_", "CoreLib.", sym)[:120]


def gc_sites(perf: str, data: str, top: int) -> None:
    p = subprocess.Popen([perf, "script", "-i", data, "-F", "ip,sym"], stdout=subprocess.PIPE,
                         stderr=subprocess.DEVNULL, text=True)
    total = gc = background = 0
    sites: collections.Counter = collections.Counter()
    stack: list[str] = []

    def flush() -> None:
        nonlocal total, gc, background
        if not stack:
            return
        total += 1
        if is_gc(stack[0]) or stack[0].startswith("RhpNew") or stack[0].startswith("RhpGc"):
            gc += 1
            site = next((s for s in stack if s.startswith("TsSharp_Compiler")), None)
            if site is None:
                background += 1
                site = "(no managed frame: background GC thread)"
            sites[short(site)] += 1

    assert p.stdout is not None
    for line in p.stdout:
        if not line.strip() or line[0] not in " \t":
            flush()
            stack = []
            continue
        parts = line.strip().split(None, 1)
        if len(parts) == 2:
            stack.append(re.sub(r"\+0x[0-9a-f]+$", "", parts[1]))
    flush()
    if not total:
        print("no samples")
        return
    print(f"== GC + allocation helpers: {gc * 100 / total:.1f}% of {total} samples "
          f"(background GC thread {background * 100 / total:.1f}%), by first managed frame:")
    for s, c in sites.most_common(top):
        print(f"  {c * 100 / total:5.2f}%  {s}")


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("data")
    ap.add_argument("--top", type=int, default=30)
    ap.add_argument("--inclusive", action="store_true")
    ap.add_argument("--gc-sites", action="store_true")
    ap.add_argument("--perf", default="perf")
    args = ap.parse_args()
    ex = report(args.perf, args.data, False)
    cats: collections.Counter = collections.Counter()
    for pct, _, sym in ex:
        cats[category(sym)] += pct
    print("== exclusive by category")
    for c, v in cats.most_common():
        print(f"{v:6.2f}%  {c}")
    print("== top exclusive")
    for pct, _, sym in ex[:args.top]:
        print(f"{pct:6.2f}%  {short(sym)}")
    if args.inclusive:
        inc = sorted(report(args.perf, args.data, True), key=lambda r: -r[0])
        print("== top inclusive TsSharp methods")
        for ch, se, sym in [r for r in inc if r[2].startswith("TsSharp_Compiler")][:args.top]:
            print(f"{ch:6.2f}% (self {se or 0:5.2f}%)  {short(sym)}")
    if args.gc_sites:
        gc_sites(args.perf, args.data, args.top)


if __name__ == "__main__":
    main()

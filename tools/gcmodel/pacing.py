#!/usr/bin/env python3
"""When to collect: peak heap against marking work, for curves of the live heap. A model, not a measurement.

A curve is a list of (allocated MB, live MB) corners, linear in between. A collection at x marks live(x) and leaves live(x)
plus the part of the garbage that cannot be reused. `best` is the least marking that keeps the heap below a limit, for a
collector that knows the future: no policy can beat it.
"""
import sys

CURVES = {
    # docs/BENCHMARKS.md, lane 24E: 520 MB allocated, 282 MB live at the end. The corner in the middle is an assumption.
    "TS6 src/compiler --noEmit": ([(0, 0), (200, 170), (520, 282)], 1140),
    # 1.4 GB allocated, 296 MB live at the peak, 60 MB when `compiler` is done. The other corners are assumptions.
    "TS6 -b src": ([(0, 0), (150, 100), (200, 45), (350, 190), (900, 296), (901, 60), (1100, 170), (1101, 60), (1250, 140), (1251, 60), (1400, 120)], 2370),
}
SPEED = 4.0   # MB per ms, 4 threads: an estimate from the 0.35-0.4 s pauses of which 20 % is marking (lane 24F)
PAUSE = 1.5   # ms per collection that does not depend on the heap: an estimate
OLD_MARKED, OLD_DIES = 0.10, 0.05 # for sticky mark bits: assumptions
REUSED = 0.92 # part of the garbage that can be allocated again

def live_at(curve, x):
    for (x0, y0), (x1, y1) in zip(curve, curve[1:]):
        if x <= x1:
            return y0 + (y1 - y0) * (x - x0) / (x1 - x0)
    return curve[-1][1]

def run(curve, trigger, hints=()):
    """trigger(live at the last collection, x) -> MB to allocate until the next; hints: collect there as well."""
    end, x, live, marked, count, peak, lost = curve[-1][0], 0, 0, 0, 0, 0, 0
    hints = sorted(hints)
    while True:
        nxt = x + max(1, trigger(live, x))
        for h in hints:
            if x < h < nxt:
                nxt = h
                break
        if nxt >= end:
            return max(peak, live + lost + end - x), count, marked
        before = live + lost + nxt - x
        peak = max(peak, before)
        x, live = nxt, live_at(curve, nxt)
        lost = (before - live) * (1 - REUSED)
        marked += live
        count += 1

def run_sticky(curve, factor, least, ends):
    """Sticky mark bits: a collection marks only what is new, and OLD_MARKED of the old objects again (dirty cards). Of the
    old objects, OLD_DIES per collection die without being noticed. When a project ends: everything is marked."""
    end, x, live, marked, count, peak, lost = curve[-1][0], 0, 0, 0, 0, 0, 0
    while True:
        full = [h for h in ends if x < h < x + max(least, (live + lost) * factor)]
        nxt = full[0] if full else x + max(least, (live + lost) * factor)
        if nxt >= end:
            return max(peak, live + lost + end - x), count, marked
        before = live + lost + nxt - x
        peak = max(peak, before)
        now = live_at(curve, nxt)
        if full:
            marked += now
            lost = (before - now) * (1 - REUSED)
        else:
            died = live * OLD_DIES
            marked += max(0, now - live + died) + live * OLD_MARKED
            lost += died + max(0, nxt - x - (now - live + died)) * (1 - REUSED)
        x, live = nxt, now
        count += 1

def best(curve, limit, step=5):
    """Least total cost (marking plus fixed) with the heap below limit: shortest path over the points of collection."""
    end = curve[-1][0]
    xs = list(range(0, end, step))
    cost = {0: (0.0, 0, 0.0)}
    for i, x in enumerate(xs):
        if x not in cost:
            continue
        c, n, m = cost[x]
        live = live_at(curve, x)
        for y in xs[i + 1:] + [end]:
            if live + y - x > limit:
                break
            add = 0 if y == end else live_at(curve, y)
            new = (c + (0 if y == end else add / SPEED + PAUSE), n + (y != end), m + add)
            if y not in cost or new < cost[y]:
                cost[y] = new
    return cost.get(end)

def main():
    for name, (curve, wall) in CURVES.items():
        ends = [x0 + 1 for (x0, y0), (x1, y1) in zip(curve, curve[1:]) if x1 - x0 == 1]
        print(f"\n{name}: {curve[-1][0]} MB allocated, {max(y for _, y in curve)} MB live at the peak, {wall} ms\n")
        print("| Policy | Collections | Marked | Time, all stopped | Part of the run | Peak heap |\n|---|---:|---:|---:|---:|---:|")
        def row(label, peak, count, marked):
            ms = marked / SPEED + count * PAUSE
            print(f"| {label} | {count} | {marked:.0f} MB | {ms:.0f} ms | {ms / wall:.1%} | {peak:.0f} MB |")
        row("never", *run(curve, lambda l, x: 1e9))
        for factor in (1.0, 0.7, 0.5, 0.35):
            row(f"live x {1 + factor:g}, at least 4 MB", *run(curve, lambda l, x: max(4, l * factor)))
        for factor in (1.0, 0.7, 0.5, 0.35):
            row(f"live x {1 + factor:g}, at least 64 MB", *run(curve, lambda l, x: max(64, l * factor)))
        if ends:
            for factor in (1.0, 0.5):
                row(f"live x {1 + factor:g}, at least 64 MB, and when a project ends", *run(curve, lambda l, x: max(64, l * factor), ends))
        for factor in (1.0, 0.5, 0.35, 0.25):
            row(f"sticky mark bits, live x {1 + factor:g}, at least 64 MB, everything when a project ends", *run_sticky(curve, factor, 64, ends))
        top = max(y for _, y in curve)
        for part in (1.1, 1.2, 1.3, 1.5):
            found = best(curve, top * part)
            if found:
                row(f"best possible for {part:g} x the largest live heap", top * part, found[1], found[2])

if __name__ == "__main__":
    main()

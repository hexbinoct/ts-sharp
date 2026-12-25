#!/usr/bin/env python3
"""When to collect: peak heap against marking work, for curves of the live heap. A model, not a measurement.

A curve is a list of (allocated MB, live MB) corners, linear in between. A collection at x marks live(x) and leaves live(x)
plus the part of the garbage that cannot be reused. `best` is the least marking that keeps the heap below a limit, for a
collector that knows the future: no policy can beat it.
"""
import sys

# Final live heap (MB, --noEmit --singleThreaded) and what predicts it, measured on 5 projects:
#   project                          final  allocated by loading (--noCheck)  ratio  source text  ratio
#   ky                                31.6   40.3                              0.78    0.20        158
#   yjs-ts7                          114.5   92.0                              1.24    1.12        102
#   vscode-languageserver client      64.0   50.9                              1.26    3.16         20
#   react-hook-form-tests            307.0  214.4                              1.43    6.56         47
#   typescript6 src/compiler         247.5  215.3                              1.15   12.42         20
CURVES = {
    # Measured by the lane that looks at live data (JIT build, --singleThreaded, a full collection every 20 MB).
    # The time is that of the parallel run (docs/BENCHMARKS.md, headline table).
    "TS6 src/compiler --noEmit": ([
        (0, 0), (20, 16), (40, 35), (63, 58), (83, 74), (104, 94), (124, 113), (144, 128), (164, 142), (184, 153), (204,
        164), (224, 170), (244, 177), (264, 184), (284, 191), (304, 198), (324, 205), (344, 211), (364, 217), (384,
        223), (404, 232), (424, 236), (440, 236)], 1140),
    "TS6 src/compiler": ([
        (0, 0), (20, 16), (40, 35), (63, 58), (84, 74), (104, 94), (124, 113), (144, 128), (164, 141), (184, 153), (204,
        163), (224, 169), (245, 177), (265, 183), (285, 191), (305, 198), (325, 205), (345, 211), (365, 217), (385,
        223), (405, 232), (425, 242), (446, 243), (467, 240), (487, 247), (507, 243), (528, 242), (548, 253), (568,
        266), (588, 279), (608, 285), (631, 299), (651, 256), (672, 252), (692, 251), (712, 256), (732, 252), (753,
        256), (771, 256)], 1880),
    "TS6 -b src": ([
        (0, 0), (20, 15), (40, 34), (65, 58), (85, 75), (105, 95), (125, 113), (145, 128), (166, 141), (186, 153), (206,
        163), (226, 169), (246, 178), (266, 183), (286, 191), (306, 198), (326, 205), (346, 211), (366, 217), (386,
        223), (407, 232), (428, 241), (449, 248), (469, 241), (489, 245), (510, 41), (530, 45), (550, 62), (570, 79),
        (590, 89), (610, 96), (630, 105), (650, 113), (670, 120), (691, 127), (711, 135), (731, 48), (753, 60), (773,
        72), (793, 79), (813, 63), (833, 72), (854, 83), (874, 56), (894, 64), (914, 82), (934, 97), (954, 108), (974,
        117), (994, 128), (1014, 135), (1034, 143), (1054, 152), (1075, 62), (1095, 57), (1114, 57)], 2370),
    "react-hook-form-tests --noEmit": ([
        (0, 0), (20, 9), (40, 26), (60, 40), (80, 58), (100, 76), (120, 94), (140, 108), (161, 123), (181, 133), (201,
        137), (221, 143), (241, 151), (261, 155), (281, 161), (301, 169), (321, 177), (341, 185), (361, 193), (381,
        200), (401, 207), (421, 214), (445, 227), (465, 231), (485, 238), (505, 242), (525, 250), (545, 257), (565,
        264), (585, 272), (605, 281), (625, 290), (632, 290)], 780),
}
SPEED = 4.0   # MB per ms, 4 threads: measured 3.9-4.8 with the first version of the collector, 5.1-5.6 with the second (GC.md, 4.2)
PAUSE = 1.5   # ms per collection that does not depend on the heap: an estimate
OLD_MARKED, OLD_DIES = 0.04, 0.01 # for sticky mark bits, per collection: measured 1-3 % and ~1 % (GC.md, 4.4)
STICKY_PAUSE = 2.5                # ms: as PAUSE, plus the cards
REUSED = 0.85 # part of the garbage that can be allocated again: measured, with gaps from 128 bytes (GC.md, 4.1)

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

LOADED = {"TS6 src/compiler --noEmit": 215, "TS6 src/compiler": 215, "react-hook-form-tests --noEmit": 214} # MB allocated with --noCheck: measured

def expected(loaded, part=1.5):
    """The limit is 1.5 x the expected final live heap, which is 1.25 x what loading has allocated. No collection until then.
    When the live heap comes close to the limit, the expectation was too low: take 1.33 x the live heap."""
    state = [1.25 * loaded]
    def trigger(live, x):
        if part * state[0] - live < 0.35 * live:
            state[0] = 1.33 * live
        return max(48, part * state[0] - live)
    return trigger

def run_sticky(curve, first, step, ends):
    """Sticky mark bits: a collection marks only what is new, and OLD_MARKED of the old objects again (dirty cards). Of the
    old objects, OLD_DIES per collection die without being noticed. The first collection comes after `first` MB, because
    binding writes to nearly all old objects. When a project ends, everything is marked, and it begins again."""
    end, x, live, marked, count, peak, lost, fresh = curve[-1][0], 0, 0, 0, 0, 0, 0, True
    while True:
        to = x + (first if fresh else step)
        full = [h for h in ends if x < h < to]
        nxt = full[0] if full else to
        if nxt >= end:
            return max(peak, live + lost + end - x), count, marked
        before = live + lost + nxt - x
        peak = max(peak, before)
        now = live_at(curve, nxt)
        if full or fresh:
            marked += now
            lost = (before - now) * (1 - REUSED)
        else:
            died = live * OLD_DIES
            marked += max(0, now - live + died) + live * OLD_MARKED
            lost += died + max(0, nxt - x - (now - live + died)) * (1 - REUSED)
        fresh = bool(full)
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
        ends = [x1 for (x0, y0), (x1, y1) in zip(curve, curve[1:]) if y0 - y1 > 20]
        print(f"\n{name}: {curve[-1][0]} MB allocated, {max(y for _, y in curve)} MB live at the peak, {wall} ms\n")
        print("| Policy | Collections | Marked | Time, all stopped | Part of the run | Peak heap |\n|---|---:|---:|---:|---:|---:|")
        def row(label, peak, count, marked, pause=PAUSE):
            ms = marked / SPEED + count * pause
            print(f"| {label} | {count} | {marked:.0f} MB | {ms:.0f} ms | {ms / wall:.1%} | {peak:.0f} MB |")
        row("never", *run(curve, lambda l, x: 1e9))
        for factor in (1.0, 0.7, 0.5, 0.35):
            row(f"live x {1 + factor:g}, at least 4 MB", *run(curve, lambda l, x: max(4, l * factor)))
        for factor in (1.0, 0.7, 0.5, 0.35):
            row(f"live x {1 + factor:g}, at least 64 MB", *run(curve, lambda l, x: max(64, l * factor)))
        if ends:
            for factor in (1.0, 0.5):
                row(f"live x {1 + factor:g}, at least 64 MB, and when a project ends", *run(curve, lambda l, x: max(64, l * factor), ends))
        for step in (128, 64, 48, 32, 24):
            peak, count, marked = run_sticky(curve, LOADED.get(name, 128), step, ends)
            row(f"after loading, only what is new, every {step} MB; everything when a project ends", peak, count, marked, STICKY_PAUSE)
        top = max(y for _, y in curve)
        if name in LOADED:
            row("limit from what loading has allocated", *run(curve, expected(LOADED[name])))
            row("the same, 1.3 x", *run(curve, expected(LOADED[name], 1.3)))
        for part, error in ((1.3, 1), (1.3, 0.8), (1.3, 1.25), (1.5, 1)):
            limit = top * part * error
            note = "" if error == 1 else f", guessed {error:g} x too {'low' if error < 1 else 'high'}"
            row(f"fill up to {part:g} x the largest live heap{note}, and when a project ends",
                *run(curve, lambda l, x: max(48, l * 0.35, limit - l), ends))
        for part in (1.1, 1.2, 1.3, 1.5):
            found = best(curve, top * part)
            if found:
                row(f"best possible for {part:g} x the largest live heap", top * part, found[1], found[2])

if __name__ == "__main__":
    main()

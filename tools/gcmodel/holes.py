#!/usr/bin/env python3
"""How much of the garbage can a collector that does not move objects reuse? A model, not a measurement.

Objects of the sizes of a compiler lie side by side in blocks of 32 KB. Dead and live ones alternate in runs whose mean
length (in objects) is a parameter: 1/(1-s) and 1/s are independent lifetimes. Printed: the part of the dead bytes that can be
allocated again, for lines of 128 bytes (Immix), and for exact gaps with a smallest useful size.
"""
import random

SIZES = [(24, 8), (32, 14), (40, 12), (48, 14), (56, 8), (64, 12), (80, 10), (96, 8), (112, 6), (176, 4), (400, 3), (2048, .3)]
BLOCK = 32768

def heap(survival, dead_run, blocks, rng):
    """Yields lists of (start, end, is live) per block."""
    sizes, weights = zip(*SIZES)
    live_run = dead_run * survival / (1 - survival)
    stream = iter(lambda: rng.choices(sizes, weights, k=4096), None)
    buffer, live = [], rng.random() < survival
    for _ in range(blocks):
        at, objects = 0, []
        while True:
            if not buffer:
                buffer = next(stream)
            size = buffer.pop()
            if at + size > BLOCK:
                break
            objects.append((at, at + size, live))
            at += size
            if rng.random() < 1 / max(1.0, live_run if live else dead_run):
                live = not live
        yield objects

def reusable(objects, line, minimum):
    """Bytes in gaps between live objects, when the gaps begin and end at multiples of line."""
    total, at = 0, 0
    for start, end, live in objects + [(BLOCK, BLOCK, True)]:
        if live:
            gap = start // line * line - (at + line - 1) // line * line
            if gap >= max(minimum, line):
                total += gap
            at = end
    return total

if __name__ == "__main__":
    kinds = [("lines 256", 256, 256), ("lines 128", 128, 128), ("lines 64", 64, 128), ("gaps >= 64", 16, 64), ("gaps >= 128", 16, 128), ("gaps >= 256", 16, 256)]
    print("survival  dead run (objects, KB)  " + "  ".join(f"{k[0]:>11}" for k in kinds))
    for survival in (0.3, 0.5, 0.7, 0.9):
        for dead_run in (1 / survival, 4, 16, 64, 256):
            rng = random.Random(1)
            dead, got, dead_objects = 0, [0] * len(kinds), 0
            for objects in heap(survival, dead_run, 400, rng):
                dead += sum(e - s for s, e, live in objects if not live)
                dead_objects += sum(not live for *_, live in objects)
                for i, (_, line, minimum) in enumerate(kinds):
                    got[i] += reusable(objects, line, minimum)
            mean = dead / dead_objects
            print(f"{survival:>8}  {dead_run:>12.1f} {dead_run * mean / 1024:>9.1f}  " + "  ".join(f"{min(1, g / dead):>11.0%}" for g in got))

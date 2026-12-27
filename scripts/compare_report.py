"""Writes docs/COMPARISON.md and the first tables of README.md from benchmarks/results/*.json (scripts/compare.py report). No number is typed by hand."""
from __future__ import annotations

import json
import math
import random
import re
import statistics
from pathlib import Path

import compare

MB = 1 << 20
REPO = compare.REPO
BEGIN, END = "<!-- comparison: written by scripts/compare.py report -->", "<!-- end of comparison -->"
ORDER = ("linux", "win32", "darwin")
NAMES = {"linux": "Linux", "win32": "Windows", "darwin": "macOS"}


def median(runs: list[dict], key: str) -> float:
    return statistics.median(r[key] for r in runs)


def ratio(s: dict, key: str = "wall", a: str = "tsc", b: str = "tssharp") -> tuple[float, float, float] | None:
    """b/a: the median over the rounds, and where it lies with 95 % certainty (bootstrap)."""
    pairs = [y[key] / x[key] for x, y in zip(s["runs"].get(a, []), s["runs"].get(b, [])) if x.get(key) and y.get(key)]
    if not pairs:
        return None
    rng = random.Random(1)
    many = sorted(statistics.median(rng.choices(pairs, k=len(pairs))) for _ in range(2000))
    return statistics.median(pairs), many[50], many[-51]


def difference(r: tuple | None) -> str:
    if r is None:
        return ""
    m, low, high = (100 * (x - 1) for x in r)
    text = f"{m:+.0f} % ({low:+.0f} to {high:+.0f})"
    return f"**{text}**" if high < 0 else text


def seconds(x: float) -> str:
    return f"{x:.2f}" if x < 10 else f"{x:.1f}"


def pair(s: dict, key: str, bold: bool = True) -> str:
    x, y = median(s["runs"]["tsc"], key), median(s["runs"]["tssharp"], key)
    show = seconds if key == "wall" else lambda v: f"{v / MB:,.0f}"
    unit = " s" if key == "wall" else " MB"
    better = show(y) + unit
    return f"{show(x)} → " + (f"**{better}**" if bold and y < x else better)


def geometric(values: list[float]) -> float:
    return math.exp(statistics.mean(map(math.log, values)))


def percent(x: float, less: str, more: str) -> str:
    p = round(100 * (x - 1))
    return f"{-p} % {less}" if p < 0 else f"{p} % {more}" if p > 0 else "the same"


def good(s: dict | None) -> bool:
    return bool(s) and "runs" in s and bool(s["runs"].get("tsc")) and bool(s["runs"].get("tssharp"))


class Machine:
    def __init__(self, path: Path):
        d = json.loads(path.read_text(encoding="utf-8"))
        self.m, self.series, self.quick, self.file = d["machine"], d["series"], d["quick"], path.name
        self.kind = next(k for k in ORDER if path.name.startswith(k))
        self.name = NAMES[self.kind]

    def headline(self) -> dict[str, dict]:
        """One case for each project: the build of all of it if there is one, or else the first."""
        found: dict[str, dict] = {}
        for c in compare.cases():
            s = self.series.get(f"cli/{c['project']}/{c['id']}/default")
            if good(s) and (c["title"] not in found or c["id"] == "build"):
                found[c["title"]] = s
        return found

    def all(self) -> tuple[int, int]:
        same = [s["same"] for s in self.series.values() if "same" in s]
        return sum(same), len(same)

    def describe(self) -> str:
        m = self.m
        cores = f"{m['cores']} cores, " if m.get("cores") else ""
        return f"{m['cpu']}, {cores}{m['threads']} threads, {m['memory_gb']:.0f} GB" + (f", a virtual machine ({m['virtual']})" if m["virtual"] not in ("none", "unknown") else "")


def editor_numbers(m: Machine, project: str, operation: str) -> tuple[float, float] | None:
    s = m.series.get(f"editor/{project}")
    if not s or "numbers" not in s or operation not in s["numbers"].get("tssharp", {}):
        return None
    return tuple(statistics.median(s["numbers"][n][operation]) for n in ("tsc", "tssharp"))


def readme(machines: list[Machine]) -> str:
    lines = [BEGIN, "## tsc 7 and ts-sharp, side by side", "",
             f"Microsoft's own `tsc` {compare.VERSION} (the program from npm, written in Go) against `tssharp`: the same projects, the same options, in turns on the same computer. Less is better; **bold** is where `tssharp` needs less.", "",
             "| | " + " | ".join(m.name for m in machines) + " |", "|---|" + "---|" * len(machines)]
    heads = [m.headline() for m in machines]
    rows = [("Computer", [m.describe() for m in machines]),
            ("Time, all projects together", [f"**{percent(geometric([ratio(s)[0] for s in h.values()]), 'less', 'more')}**" for h in heads]),
            ("Memory, all projects together", [f"**{percent(geometric([ratio(s, 'rss')[0] for s in h.values()]), 'less', 'more')}**" for h in heads]),
            ("Same output and same files", ["{} of {} series".format(*m.all()) for m in machines])]
    for title, operation in (("Editor: hover after an edit", "edit to hover"), ("Editor: open a file until its errors are there", "open to first errors")):
        cells = []
        for m in machines:
            n = editor_numbers(m, "typescript6", operation)
            cells.append("" if n is None else f"{n[0]:.0f} → " + (f"**{n[1]:.0f} ms**" if n[1] < n[0] else f"{n[1]:.0f} ms"))
        rows.append((title, cells))
    lines += [f"| {a} | " + " | ".join(b) + " |" for a, b in rows]
    lines += ["", "`tsc` → `tssharp`, wall time and peak memory:", "", "| Project | " + " | ".join(f"{m.name}: time | memory" for m in machines) + " |", "|---|" + "---:|" * (2 * len(machines))]
    for title in dict.fromkeys(t for h in heads for t in h):
        lines.append(f"| {title} | " + " | ".join(f"{pair(h[title], 'wall')} | {pair(h[title], 'rss')}" if title in h else " | " for h in heads) + " |")
    worse = sorted({t for m, h in zip(machines, heads) for t, s in h.items() if ratio(s)[1] > 1 or ratio(s, "rss")[1] > 1.02})
    lines += ["", ("Where `tsc` is ahead, in time or memory: " + ", ".join(worse) + ". " if worse else "") +
              "Every number, how certain each is, one thread and many, rebuilds, `--watch`, the editor, and how to repeat all of it: **[docs/COMPARISON.md](docs/COMPARISON.md)**.", END]
    return "\n".join(lines)


def table(head: list[str], rows: list[list[str]]) -> list[str]:
    return ["| " + " | ".join(head) + " |", "|---|" + "---:|" * (len(head) - 1), *("| " + " | ".join(r) + " |" for r in rows), ""]


def details(m: Machine) -> list[str]:
    x = m.m
    lines = [f"## {m.name}", "", f"{m.describe()}. {x['system']}. Power: {x['power']}{', mains' if x['mains'] else ''}. {x['date']}, ts-sharp `{x['commit'][:9]}`{' with local changes' if x['changed'] else ''}. "
             f"All numbers: [{m.file}](../benchmarks/results/{m.file}).", ""]
    if m.quick:
        lines += ["**A trial with few rounds. These numbers are not reliable.**", ""]
    third = any("tssharp-net" in s.get("runs", {}) for s in m.series.values())
    for mode, title in (("default", "### Whole projects, as everybody runs them"), ("single", "### The same with one thread (`--singleThreaded`)")):
        rows = []
        for c in compare.cases():
            s = m.series.get(f"cli/{c['project']}/{c['id']}/{mode}")
            if not good(s):
                continue
            row = [f"{c['title']}, `{' '.join(c['args'])}`", str(len(s["runs"]["tsc"])), pair(s, "wall"), difference(ratio(s)), pair(s, "rss"), difference(ratio(s, "rss")),
                   f"{median(s['runs']['tsc'], 'cpu'):.1f} → {median(s['runs']['tssharp'], 'cpu'):.1f} s"]
            if all("joule" in r for n in ("tsc", "tssharp") for r in s["runs"][n]):
                row[-1] += f", {median(s['runs']['tsc'], 'joule'):.0f} → {median(s['runs']['tssharp'], 'joule'):.0f} J"
            if third and mode == "default":
                n = s["runs"].get("tssharp-net")
                row.append(f"{seconds(median(n, 'wall'))} s, {median(n, 'rss') / MB:,.0f} MB" if n else "")
            rows.append(row + ["yes" if s["same"] else "**NO**"])
        if rows:
            lines += [title, "", *table(["Project", "Rounds", "Time", "Difference (95 % certain)", "Peak memory", "Difference", "Processor" + (", energy" if any(" J" in r[6] for r in rows) else "")] +
                                        (["`tssharp` with .NET's collector"] if third and mode == "default" else []) + ["Same result"], rows)]
    rows = []
    for c in compare.cases():
        s = m.series.get(f"phases/{c['project']}/{c['id']}")
        if s and "diagnostics" in s:
            def phase(name: str, key: str) -> float | None:
                values = [d.get(f"{key} time") for d in s["diagnostics"][name] if d.get(f"{key} time") is not None]
                return statistics.median(values) if values else None
            cells = [(phase("tsc", k), phase("tssharp", k)) for k in ("Parse", "Bind", "Check", "Emit")]
            rows.append([f"{c['title']}, {c['id']}"] + ["" if a is None or b is None else f"{a:.2f} → {b:.2f} s" for a, b in cells])
    if rows:
        lines += ["### What takes how long (`--extendedDiagnostics`)", "", "Of a build with several projects, this is the sum over all of them.", "", *table(["Project", "Parse", "Bind", "Check", "Emit"], rows)]
    found: dict[str, dict[int, dict]] = {}
    for key, s in m.series.items():
        if key.startswith("checkers/") and good(s):
            _, project, n = key.split("/")
            found.setdefault(project, {})[int(n)] = s
    if found:
        numbers = sorted({n for f in found.values() for n in f})
        lines += ["### More cores (`--checkers N`)", "", "Time and peak memory.", "", *table(["Project"] + [str(n) for n in numbers],
                  [[compare.TITLES.get(p, p)] + [f"{pair(f[n], 'wall')}, {pair(f[n], 'rss')}" if n in f else "" for n in numbers] for p, f in found.items()])]
    rows = []
    for kind, title in (("nothing", "Nothing has changed"), ("inside", "A comment in one file has changed"), ("exports", "One file, which most others need, exports something new")):
        s = m.series.get(f"rebuild/typescript6/{kind}")
        if good(s):
            rows.append([title, pair(s, "wall"), difference(ratio(s)), pair(s, "rss"), "yes" if s["same"] else "**NO**"])
    if rows:
        lines += ["### Building again: TypeScript 6, `-b src`", "", *table(["", "Time", "Difference", "Peak memory", "Same result"], rows)]
    a, b = (m.series.get(f"watch/typescript6/{n}") for n in ("tsc", "tssharp"))
    if a and b:
        if "edits" in a and "edits" in b:
            ms = lambda v: f"{statistics.median(v) * 1000:,.0f}"
            lines += ["### `--watch`: TypeScript 6 compiler", "", *table(["", "tsc", "tssharp"], [["From saving a file to the result, ms", ms(a["edits"]), ms(b["edits"])],
                      ["The first check, ms", ms([a["first"]]), ms([b["first"]])], ["Memory while waiting, MB", f"{a['memory'] / MB:,.0f}", f"{b['memory'] / MB:,.0f}"]])]
        else:
            lines += ["### `--watch`", "", f"Did not work: {a.get('error') or ''} {b.get('error') or ''}", ""]
    for project, file, _ in compare.EDITOR:
        s = m.series.get(f"editor/{project}")
        if not s:
            continue
        lines += [f"### In an editor: {compare.TITLES.get(project, project)}, `{file}`", ""]
        if "numbers" not in s:
            lines += [f"Did not work: {s.get('error')}", ""]
            continue
        names = [n for n in ("tsc", "tssharp", "tssharp-net") if n in s["numbers"]]
        def cell(name: str, operation: str) -> str:
            v = sorted(s["numbers"][name].get(operation, []))
            return "" if not v else f"{statistics.median(v):,.1f}" + (f" ({v[max(0, math.ceil(len(v) * .95) - 1)]:,.1f})" if len(v) >= 20 else "")
        lines += [f"Milliseconds or MB; in brackets what 1 in 20 is above. {'All answers were the same.' if s['same'] else '**Some answers differ.**'}", "",
                  *table([""] + [{"tssharp-net": "`tssharp` with .NET's collector"}.get(n, f"`{n}`") for n in names], [[o] + [cell(n, o) for n in names] for o in s["numbers"]["tsc"]])]
    s = m.series.get("start/version")
    if good(s):
        lines += [f"**Start** (`--version`): {median(s['runs']['tsc'], 'wall') * 1000:.0f} → {median(s['runs']['tssharp'], 'wall') * 1000:.0f} ms.", ""]
    s = m.series.get("size")
    if s and "tsc" in s:
        lines += [f"**Size** of the program, and of everything that is installed: {s['tsc']['program'] / MB:.0f} and {s['tsc']['with_libraries'] / MB:.0f} MB → {s['tssharp']['program'] / MB:.0f} and {s['tssharp']['with_libraries'] / MB:.0f} MB.", ""]
    failed = [f"`{k}`: {v['error']}" for k, v in m.series.items() if "error" in v]
    if failed:
        lines += ["**Could not be measured:** " + "; ".join(failed) + ".", ""]
    speeds = [v for s in m.series.values() for v in s.get("speed", [])]
    if speeds:
        lines += [f"A fixed piece of work took {min(speeds):.0f} to {max(speeds):.0f} ms before and after each series (median {statistics.median(speeds):.0f}): how steady the computer was.", ""]
    return lines


HOW = """## How this was measured

- **The programs.** `tsc` is what `npm install typescript@{version}` runs: the program in `@typescript/typescript-<system>`, not one that we built. `tssharp` is what the README tells you to build.
- **The projects** are open source, at fixed commits ([compare_projects.py](../scripts/compare_projects.py), [differential.py](../scripts/differential.py)). Where Microsoft has published numbers for a project, it is the same project.
- **Fair turns.** Each run starts from the same files. All programs run once in each round, in random order. The first round does not count. A difference is the median over the rounds, with the range in which it lies with 95 % certainty.
  A difference is **bold** only if that whole range is on our side.
- **Same work.** After each run, the text on the screen, the exit code and every written file are compared. If they were not the same, the table would say **NO**.
  One thing is compared by its meaning: the numbers of lists in `.tsbuildinfo` files depend on where TypeScript's libraries are, and `tsc` has them as files beside it, `tssharp` inside.
- **Memory** is the highest amount of physical memory that the program had at any time, as the system reports it (Windows: peak working set).
- The disk plays no part: all files are in the system's memory by then.

To repeat it on your computer: [MEASURING.md](MEASURING.md). All numbers of all runs are in [benchmarks/results](../benchmarks/results).
"""


def write(results: Path) -> None:
    machines = [Machine(p) for p in sorted(results.glob("*.json"))]
    real = [m for m in machines if not m.quick] or machines
    # The newest of each system.
    newest = {m.kind: m for m in sorted(real, key=lambda m: m.m["date"])}
    machines = [newest[k] for k in ORDER if k in newest]
    text = [f"# tsc {compare.VERSION} and ts-sharp compared", "", "`a → b` is always `tsc` → `tssharp`. Less is better, in all tables. Written by `scripts/compare.py report`; no number is typed by hand.", ""]
    for m in machines:
        text += details(m)
    (REPO / "docs" / "COMPARISON.md").write_bytes(("\n".join(text) + HOW.replace("{version}", compare.VERSION)).encode())
    path = REPO / "README.md"
    page = path.read_bytes().decode()
    block = readme(machines)
    if BEGIN in page:
        page = page[:page.index(BEGIN)] + block + page[page.index(END) + len(END):]
    else:  # behind the first paragraphs, before the first chapter
        at = re.search(r"^## ", page, re.M).start()
        page = page[:at] + block + "\n\n" + page[at:]
    path.write_bytes(page.encode())
    print(f"written: docs/COMPARISON.md, README.md, from {', '.join(m.file for m in machines)}")

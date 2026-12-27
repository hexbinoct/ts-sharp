#!/usr/bin/env python3
"""The projects for which Microsoft has published the speed of TypeScript 7, to compare tsc and tssharp on the same ones.

    python3 scripts/compare_projects.py WORKDIR --fetch [--only date-fns,vscode]              # into WORKDIR/src/<project>
    python3 scripts/compare_projects.py WORKDIR --check TSC TSSHARP [MORE...] [--only ...]    # do they write the same?
    python3 scripts/compare_projects.py WORKDIR --size [--only ...] --check TSC               # files and lines of each project

--fetch needs git and Node, on any system, and no login. Everything is pinned: the commit of the project, the package
manager, and the packages by the project's lock file. No scripts of the projects or of their packages run.
--check runs all cases with each compiler in copies of the projects, with several threads and with --singleThreaded, and
compares the exit code, the output and every written file, byte for byte, with those of the first compiler. A run with
--extendedDiagnostics also compares the numbers of files, types, symbols and instantiations. The wall time and the peak
memory that it prints are of one run each: a hint of the size, not a measurement.

Sources: [7.0] https://devblogs.microsoft.com/typescript/announcing-typescript-7-0/
         [2025] https://devblogs.microsoft.com/typescript/typescript-native-port/
         [bench] https://github.com/microsoft/typescript-benchmarking (f25b43b), Microsoft's own benchmark: it has vscode,
         social-app and sentry, with the commands that are used here. The posts name no commits and no commands.
"""
from __future__ import annotations

import argparse
import hashlib
import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import differential as diff  # noqa: E402
from differential import download, node, npm, pnpm, replace, write, yarn  # noqa: E402,F401


def case(cid: str, kind: str, args: list[str], cwd: str = ".") -> dict:
    """kind: noemit or emit. As in bench.py."""
    return {"id": cid, "kind": kind, "args": args, "cwd": cwd}


TLDRAW = ["packages/" + name for name in (
    "tldraw", "sync", "sync-collaboration", "mermaid", "collaboration", "namespaced-tldraw", "assets", "create-tldraw", "libraries",
    "state-react", "worker-shared", "dotcom-shared")]

BLUESKY_LOCALES = """
an ar ast az bn br ca cs cy da de el en-CA en-GB en eo es eu fi fr-CA fr fy ga gd gl haw hi hu ia id it ja kab
km ko kw lt lv ne nl pl pt-BR pt-PT ro ru sv th tr uk vi zh-CN zh-HK zh-TW
""".split()

# files, lines: what the first case reads of the project itself, without node_modules and the lib files (--size counts them).
# mb: size on disk after --fetch, with node_modules and without .git.
COMPARE_PROJECTS: list[dict] = [
    {
        "name": "vscode",
        "what": "Visual Studio Code: src, with its tests",
        "files": 11983, "lines": 4789776, "mb": 2076,
        "repo": "https://github.com/microsoft/vscode",
        "commit": "11e76cfd8c0e9e065fb055bf7e0cf78bc9087ebd",  # 2026-12-27
        # As in [bench], whose vscode follows the main branch. Only the packages of the root folder: src needs no others.
        "setup": [
            pnpm("12.26.0", "--filter=."),
            # A script of the project downloads it otherwise. Version and hash: package.json and build/checksums/electron.txt.
            download(".build/typings/electron.d.ts", "https://github.com/electron/electron/releases/download/v45.8.2/electron.d.ts",
                     "a5d2e8ee8538632f00bfccca67c7d2454f2da9804352f6ac690e22c9f1db8151"),
        ],
        "cases": [
            case("noemit", "noemit", ["-p", "src", "--noEmit"]),
            case("emit", "emit", ["-p", "src", "--outDir", "out-compare"]),
        ],
    },
    {
        "name": "playwright",
        "what": "Playwright: all packages",
        "files": 768, "lines": 313631, "mb": 430,
        "repo": "https://github.com/microsoft/playwright",
        "commit": "08ed21cb8b9bf5257839baf867acffcb5a1e2ad4",  # 2026-12-26
        "setup": [
            npm(),
            # The project's build makes these: code for the browser, as one long string. Its text makes no difference to the types.
            *(write(f"packages/playwright-core/src/generated/{name}.ts", 'export const source = "";\n') for name in (
                "bidiInsertTextSource", "bindingsControllerSource", "clockSource", "coverageScriptSource", "injectedScriptSource",
                "pollingRecorderSource", "storageScriptSource", "utilityScriptSource", "webAuthnSource", "webMCPSource",
                "webSocketMockSource", "webViewDialogSource", "webViewInputSource")),
        ],
        "cases": [
            case("noemit", "noemit", ["-p", "."]),  # tsconfig.json has noEmit: true
            case("emit", "emit", ["-p", ".", "--noEmit", "false", "--outDir", "out-compare"]),
        ],
    },
    {
        "name": "typeorm",
        "what": "TypeORM: the library and its tests, with decorators",
        "files": 3296, "lines": 289794, "mb": 466,
        "repo": "https://github.com/typeorm/typeorm",
        "commit": "49574856aae9455beb6ba9d3b412262f858d50d6",  # 2026-12-26
        "setup": [pnpm("12.22.0", "--filter=.", "--filter=./packages/typeorm")],
        "cases": [
            case("noemit", "noemit", ["-p", ".", "--noEmit"], "packages/typeorm"),
            case("emit", "emit", ["-p", "."], "packages/typeorm"),
        ],
    },
    {
        "name": "date-fns",
        "what": "date-fns: the library without its tests; the build has the tests and all packages",
        "files": 1231, "lines": 71459, "mb": 516,
        "repo": "https://github.com/date-fns/date-fns",
        "commit": "a9739fb3e5384a810e90d7376446f6d84ecc5029",  # 2026-10-24
        "setup": [pnpm("12.22.0")],
        "cases": [
            case("noemit", "noemit", ["-p", "pkgs/core/tsconfig.dist.json", "--noEmit"]),
            case("build", "emit", ["-b"]),
        ],
    },
    {
        "name": "tldraw",
        "what": "tldraw: its packages, a build with project references and declarations",
        "files": 911, "lines": 177421, "mb": 850,
        "repo": "https://github.com/tldraw/tldraw",
        "commit": "4ef85f2787670b6eaaf5e4f94786dac1bac9bd93",  # 2026-12-11
        "sparse": ["/*", "!/apps/*/public/", "!/apps/docs/content/"],
        "setup": [
            pnpm("12.16.1", "--filter=.", "--filter=./packages/*"),
            # The packages in one program, from their sources: with references, nothing can be checked without output. The tests, and
            # two packages, declare global types or shapes that the others must not see.
            write("tsconfig.compare.json", """{
  "extends": "./internal/config/tsconfig.base.json",
  "include": ["packages/*/src"],
  "exclude": ["packages/*/src/**/*.test.ts", "packages/*/src/**/*.test.tsx", "packages/*/src/test", "packages/mermaid", "packages/worker-shared"],
  "compilerOptions": {
    "composite": false, "incremental": false, "declaration": false, "declarationMap": false, "emitDeclarationOnly": false, "noEmit": true,
    "noImplicitReturns": false, "noImplicitOverride": false,
    "paths": { "@tldraw/*": ["./packages/*/src"], "tldraw": ["./packages/tldraw/src"] }
  }
}
"""),
        ],
        "cases": [
            case("noemit", "noemit", ["-p", "tsconfig.compare.json"]),
            case("build", "emit", ["-b", *TLDRAW]),
        ],
    },
    {
        "name": "bluesky",
        "what": "Bluesky: the app, as for iOS",
        "files": 2630, "lines": 307719, "mb": 1456,
        "repo": "https://github.com/bluesky-social/social-app",
        "commit": "0cda84abe43f1ce60c8da9927f8f46e4aeeed529",  # 2026-10-13, that of [bench], as is the command
        "sparse": ["/*", "!/bskyweb/", "!/bskyembed/", "!/bskylink/", "!/bskyogcard/", "!/docs/"],
        "setup": [
            pnpm("11.28.5", "--no-runtime"),
            # What the project's postinstall generates: the types of the protocol, by a tool among its packages, and the
            # translations, which are JSON in a string, so that the type checker sees the same without their text.
            node("node_modules/@atproto/lex/bin/lex", "build", "--clear", "--index-file", "--import-ext", ""),
            *(write(f"src/locale/locales/{locale}/messages.ts", '/*eslint-disable*/import type{Messages}from"@lingui/core";'
                    'export const messages=JSON.parse("{}")as Messages;') for locale in BLUESKY_LOCALES),
        ],
        "cases": [
            case("noemit", "noemit", ["-p", "tsconfig.check.ios.json", "--incremental", "false"]),
            case("emit", "emit", ["-p", "tsconfig.check.ios.json", "--incremental", "false", "--noEmit", "false",
                                  "--allowImportingTsExtensions", "false", "--outDir", "out-compare"]),
        ],
    },
    {
        "name": "trpc",
        "what": "tRPC: server and client, with their sources only",
        "files": 164, "lines": 28991, "mb": 779,
        "repo": "https://github.com/trpc/trpc",
        "commit": "cc244082da130563811707d8d3bd0bbfef1c99dd",  # 2026-12-18
        "sparse": ["/*", "!/www/docs/", "!/www/versioned_docs/", "!/www/blog/", "!/www/static/"],
        "setup": [
            pnpm("12.4.1", "--filter=.", "--filter=./packages/server", "--filter=./packages/client"),
            # The project's tsconfig.json with the folders of the two packages, and the "lib" of packages/server.
            write("tsconfig.compare.json", """{
  "extends": "./tsconfig.json",
  "include": ["packages/server/src", "packages/client/src"],
  "compilerOptions": { "lib": ["es2023", "DOM", "DOM.Iterable", "DOM.AsyncIterable"] }
}
"""),
        ],
        "cases": [
            case("noemit", "noemit", ["-p", "tsconfig.compare.json"]),  # tsconfig.json has noEmit: true
            case("emit", "emit", ["-p", "tsconfig.compare.json", "--noEmit", "false", "--allowImportingTsExtensions", "false",
                                  "--outDir", "out-compare"]),
        ],
    },
    {
        "name": "rxjs",
        "what": "RxJS: its package observable (hardly more than the start of the compiler and the lib files)",
        "files": 4, "lines": 2144, "mb": 167,
        "repo": "https://github.com/ReactiveX/rxjs",
        "commit": "c15b37f81ba5f5abea8c872b0189a70b150df4cb",  # 2025-02-21, main when [2025] appeared; the package is gone today
        "sparse": ["/*", "!/apps/", "!/packages/*", "/packages/observable/"],
        "setup": [
            replace("package.json", '"packages/*",\n      "apps/rxjs.dev"', '"packages/observable"'),  # the website has 1 GB of packages
            yarn("1.22.21"),
        ],
        "cases": [
            case("noemit", "noemit", ["-p", "packages/observable", "--noEmit"]),
            case("emit", "emit", ["-p", "packages/observable", "--rootDir", "packages/observable/src", "--outDir", "out-compare"]),
        ],
    },
    {
        "name": "sentry",
        "what": "Sentry: the web interface and its tests, a build with project references",
        "files": 9767, "lines": 1578209, "mb": 995,
        "repo": "https://github.com/getsentry/sentry",
        "commit": "b9986f581289d41fdad9b42f9ec8b6c828aa4da6",  # 2026-10-13, that of [bench]
        "sparse": ["/*", "!/src/", "/src/sentry/locale/", "/src/sentry/static/", "!/tests/", "/tests/js/"],
        "setup": [pnpm("12.10.1")],
        "cases": [
            # [bench] builds the referenced packages first, and measures -p alone. This does both; the project itself has noEmit: true.
            # One error with both compilers: TypeScript 7.1.2 no longer needs one of its @ts-expect-error comments.
            case("build", "emit", ["-b", "tsconfig.json"]),
        ],
    },
]


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def run_case(compiler: Path, pristine: Path, rundir: Path, store: Path, c: dict, more: list[str]) -> dict:
    """One run in a fresh copy, always at the same path."""
    if rundir.exists():
        diff.remove_tree(rundir)
    diff.make_run_tree(pristine, rundir, store)
    before = diff.listing(rundir)
    out = rundir.parent / f"{pristine.name}.txt"
    with open(out, "wb") as f:
        t0 = time.perf_counter()
        p = subprocess.Popen([str(compiler), *c["args"], *more], cwd=rundir / c["cwd"], stdout=f, stderr=subprocess.STDOUT,
                             stdin=subprocess.DEVNULL)
        peak = None
        if hasattr(os, "wait4"):
            _, status, usage = os.wait4(p.pid, 0)
            p.returncode = os.waitstatus_to_exitcode(status)
            peak = usage.ru_maxrss / (1 << 20 if sys.platform == "darwin" else 1 << 10)
        p.wait()
        wall = time.perf_counter() - t0
    after = diff.listing(rundir)
    written = {f.replace("\\", "/"): digest((rundir / f[1:]).read_bytes()) if (rundir / f[1:]).is_file() else "link"
               for f, info in after.items() if before.get(f) != info}
    diff.keep_modules(pristine, rundir, store)
    return {"exit": p.returncode, "output": out.read_bytes(), "files": written, "wall": wall, "peak": peak}


def differences(a: dict, b: dict, stats: bool) -> list[str]:
    found = [] if a["exit"] == b["exit"] else [f"exit code {a['exit']} and {b['exit']}"]
    if stats:
        ca, cb = (diff.stats_counts(r["output"].decode("utf-8", "replace")) for r in (a, b))
        found += [f"{k}: {ca.get(k)} and {cb.get(k)}" for k in diff.COUNT_KEYS if ca.get(k) != cb.get(k)]
    elif a["output"] != b["output"]:
        found.append("output")
    return found + [f"file {f}" for f in sorted(a["files"].keys() | b["files"].keys()) if a["files"].get(f) != b["files"].get(f)]


def check(work: Path, p: dict, compilers: list[Path], cases: set[str], modes: list[str]) -> int:
    pristine, rundir, store = work / "src" / p["name"], work / "run" / p["name"], work / "modules" / p["name"]
    if store.exists():
        diff.remove_tree(store)  # of an earlier run of this script
    different = 0
    for c in p["cases"]:
        if cases and c["id"] not in cases:
            continue
        for mode in modes:
            for stats in (False, True) if c["kind"] == "noemit" else (False,):
                more = ["--pretty", "false"] + (["--singleThreaded"] if mode == "single" else []) + (["--extendedDiagnostics"] if stats else [])
                title = f"{p['name']} {c['id']} {mode}{' stats' if stats else ''}"
                first = None
                for i, compiler in enumerate(compilers):
                    r = run_case(compiler, pristine, rundir, store, c, more)
                    size = f"{r['wall']:.2f} s" + (f", {r['peak']:.0f} MB" if r["peak"] else "")
                    if first is None:
                        first = r
                        errors = len(re.findall(rb"\berror TS\d+:", r["output"]))
                        diff.log(f"{title}: exit {r['exit']}, {errors} errors, {len(r['files'])} files written; {size}")
                        if stats:
                            counts = diff.stats_counts(r["output"].decode("utf-8", "replace"))
                            diff.log("    " + ", ".join(f"{k} {counts.get(k)}" for k in diff.COUNT_KEYS))
                        continue
                    found = differences(first, r, stats)
                    different += bool(found)
                    diff.log(f"    {'DIFFERENT' if found else 'same'}: {compiler}; {size}" + "".join(f"\n        {f}" for f in found[:20]))
                    if found:
                        keep = work / "different" / f"{title.replace(' ', '-')}-{i}"
                        keep.mkdir(parents=True, exist_ok=True)
                        (keep / "first.txt").write_bytes(first["output"])
                        (keep / "other.txt").write_bytes(r["output"])
    if rundir.exists():
        diff.remove_tree(rundir)
    if store.exists():
        diff.remove_tree(store)
    return different


def size(work: Path, p: dict, compiler: Path) -> None:
    """The files that belong to the project and that the compiler reads in the first case."""
    src, rundir, store = work / "src" / p["name"], work / "run" / p["name"], work / "modules" / p["name"]
    if store.exists():
        diff.remove_tree(store)
    out = run_case(compiler, src, rundir, store, p["cases"][0], ["--listFiles", "--pretty", "false"])["output"].decode("utf-8", "replace")
    diff.remove_tree(rundir)
    diff.remove_tree(store)
    root = rundir.as_posix() + "/"
    files = {src / line[len(root):] for line in out.splitlines() if line.startswith(root) and "/node_modules/" not in line}
    files = {f for f in files if f.is_file()}  # not the declarations that a build with references writes and reads
    lines = sum(f.read_bytes().count(b"\n") for f in files)
    mb = 0
    for dirpath, dirnames, names in os.walk(src):
        dirnames[:] = [d for d in dirnames if d != ".git" and not diff.is_link(Path(dirpath) / d)]
        mb += sum(os.lstat(os.path.join(dirpath, n)).st_size for n in names)
    diff.log(f"{p['name']}: files {len(files)}, lines {lines}, mb {mb / 1e6:.0f}")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("work", type=Path)
    ap.add_argument("--fetch", action="store_true")
    ap.add_argument("--size", action="store_true")
    ap.add_argument("--check", type=Path, nargs="+", metavar="COMPILER", default=[])
    ap.add_argument("--only", default="", help="names of projects, separated by commas")
    ap.add_argument("--cases", default="", help="ids of cases, separated by commas")
    ap.add_argument("--modes", default="parallel,single")
    args = ap.parse_args()
    only, work, different = set(filter(None, args.only.split(","))), args.work.resolve(), 0
    compilers = [c.resolve() for c in args.check]
    if args.size and not compilers:
        ap.error("--size needs a compiler: --check TSC")
    for p in COMPARE_PROJECTS:
        if only and p["name"] not in only:
            continue
        if args.fetch:
            diff.fetch_project(work, p)
        if args.size:
            size(work, p, compilers[0])
        elif compilers:
            different += check(work, p, compilers, set(filter(None, args.cases.split(","))), args.modes.split(","))
    return 1 if different else 0


if __name__ == "__main__":
    sys.exit(main())

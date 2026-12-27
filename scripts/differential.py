#!/usr/bin/env python3
"""Differential run: tssharp vs tsgo 7.1.2 on real open-source TypeScript projects (PLAN.md M6 gate, lane 22).

Reproduces the whole run from scratch into WORKDIR:

    python3 scripts/differential.py WORKDIR            # build both compilers, fetch + install projects, run, compare
    python3 scripts/differential.py WORKDIR --skip-build --skip-fetch --only ky,yjs
    python3 scripts/differential.py WORKDIR --timing 3 # also time --noEmit and full emit (best of 3)

Layout of WORKDIR: bin/tsgo, bin/tssharp/tssharp, src/<project> (pristine checkout + node_modules), run/<project>
(scratch copy every compiler run starts from, so both compilers see the same absolute paths), results/<project>/<case>
(stdout + exit code per compiler; output trees kept only when they differ), results/summary.json, results/summary.md.

Downloaded projects are data: dependencies are installed with lifecycle scripts disabled, nothing from them is
executed, and every patch applied to them is listed in PROJECTS below. Needs git, Go (for tsgo), the .NET SDK (for
tssharp) and Node/npm (for the dependency installs).
"""

from __future__ import annotations

import argparse
import filecmp
import hashlib
import json
import os
import platform
import re
import shutil
import ssl
import stat
import subprocess
import sys
import time
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
WINDOWS = platform.system() == "Windows"
EXE = ".exe" if WINDOWS else ""

# npm resolves dependencies of projects without a lockfile as the registry stood on this date.
NPM_BEFORE = "2026-12-21"

COUNT_KEYS = ("Files", "Lines", "Identifiers", "Symbols", "Types", "Instantiations")


def npm(cwd: str = ".") -> dict:
    return {"op": "npm", "cwd": cwd}


def link(path: str, target: str) -> dict:
    return {"op": "symlink", "path": path, "target": target}


def replace(path: str, old: str, new: str) -> dict:
    return {"op": "replace", "path": path, "old": old, "new": new}


def pnpm(version: str, *args: str) -> dict:
    """Installs exactly what pnpm-lock.yaml says, with a pinned pnpm, without the scripts of the packages and without the
    project's pnpmfile. args: for example --filter=./packages/a, to install the dependencies of a part of the project."""
    return {"op": "pnpm", "version": version, "args": list(args)}


def yarn(version: str, *args: str) -> dict:
    """The same for a yarn.lock of yarn 1."""
    return {"op": "yarn", "version": version, "args": list(args)}


def node(*args: str) -> dict:
    """Runs a tool out of node_modules (never a script of the project itself): args[0] is its JavaScript file."""
    return {"op": "node", "args": list(args)}


def download(path: str, url: str, sha256: str) -> dict:
    return {"op": "download", "path": path, "url": url, "sha256": sha256}


def write(path: str, text: str) -> dict:
    return {"op": "write", "path": path, "text": text}


def ts_diagnostics() -> dict:
    return {"op": "ts-diagnostics"}


def case(cid: str, args: list[str], cwd: str = ".", kind: str = "emit", then: list[list[str]] | None = None) -> dict:
    """kind: emit (full run, compare stdout + files), noemit (timing row), stats (--extendedDiagnostics counts).
    then: further commands run afterwards in the same tree (incremental / up-to-date runs); their output is appended."""
    return {"id": cid, "args": args, "cwd": cwd, "kind": kind, "then": then or []}


def standard_cases(project: list[str], emit: list[str] | None = None, noemit_ok: bool = True) -> list[dict]:
    """-p with --pretty false and --pretty, plus --noEmit runs for counts and timing."""
    emit = emit if emit is not None else []
    cases = [
        case("p", [*project, *emit, "--pretty", "false"]),
        case("p-pretty", [*project, *emit, "--pretty"]),
    ]
    if noemit_ok:
        cases.append(case("noemit", [*project, "--noEmit", "--pretty", "false"], kind="noemit"))
        cases.append(case("stats", [*project, "--noEmit", "--extendedDiagnostics", "--pretty", "false"], kind="stats"))
    return cases


LSP_SETUP = [npm()] + [npm(d) for d in ("tools", "tsconfig-gen", "textDocument", "types", "jsonrpc", "protocol",
                                         "server", "client", "client-node-tests")]
# build/bin/symlink.js of the project, as plain symlinks (the script itself is not run).
for _d in ("protocol", "server", "client", "client-node-tests"):
    LSP_SETUP += [link(f"{_d}/node_modules/vscode-jsonrpc", "../../jsonrpc"),
                  link(f"{_d}/node_modules/vscode-languageserver-types", "../../types")]
for _d in ("server", "client", "client-node-tests"):
    LSP_SETUP.append(link(f"{_d}/node_modules/vscode-languageserver-protocol", "../../protocol"))
for _d in ("server", "client"):
    LSP_SETUP.append(link(f"{_d}/node_modules/vscode-languageserver-textdocument", "../../textDocument"))
LSP_SETUP += [link("client-node-tests/node_modules/vscode-languageserver", "../../server"),
              link("client-node-tests/node_modules/vscode-languageclient", "../../client"),
              link("node_modules/@vscode/tsconfig-gen", "../../tsconfig-gen")]
# The variant "lsp-ts7" moves the two UMD/ES5 packages (removed in TypeScript 7) to CommonJS/ES2015.
LSP_TS7_PATCHES = []
for _f in ("types/src/tsconfig.json", "types/src/test/tsconfig.json", "textDocument/src/tsconfig.json",
           "textDocument/src/test/tsconfig.json"):
    LSP_TS7_PATCHES += [replace(_f, '"module": "umd"', '"module": "commonjs"'),
                        replace(_f, '"moduleResolution": "node"', '"moduleResolution": "bundler"'),
                        replace(_f, '"target": "es5"', '"target": "es2015"')]

PROJECTS: list[dict] = [
    {
        "name": "typescript6",
        "shape": "large library, 13 project references, --build, isolatedDeclarations, NodeNext",
        "repo": "https://github.com/microsoft/TypeScript",
        "commit": "050880ce59e30b356b686bd3144efe24f875ebc8",  # v6.0.3
        "sparse": ["/*", "!/tests/"],
        # src/compiler/diagnosticInformationMap.generated.ts is a build product (hereby generate-diagnostics).
        "setup": [npm(), ts_diagnostics()],
        "cases": [
            case("b", ["-b", "src", "--pretty", "false"]),
            # Second build: up to date; then --clean.
            case("b-rebuild", ["-b", "src", "--pretty", "false"],
                 then=[["-b", "src", "--verbose", "--pretty", "false"], ["-b", "src", "--clean"]]),
            case("b-verbose", ["-b", "src", "--verbose", "--pretty", "false"]),
            case("b-pretty", ["-b", "src", "--pretty"]),
            case("compiler-js", ["-p", "src/compiler", "--emitDeclarationOnly", "false", "--pretty", "false"]),
            # Downlevel emit of the same sources (classes, optional chaining, ??, spread, generators to ES2015).
            case("compiler-es2015", ["-p", "src/compiler", "--emitDeclarationOnly", "false", "--target", "es2015",
                                     "--outDir", "built/es2015", "--pretty", "false"]),
            case("noemit", ["-p", "src/compiler", "--noEmit", "--pretty", "false"], kind="noemit"),
            case("stats", ["-p", "src/compiler", "--noEmit", "--extendedDiagnostics", "--pretty", "false"],
                 kind="stats"),
            case("services-stats", ["-p", "src/services", "--noEmit", "--extendedDiagnostics", "--pretty", "false"],
                 kind="stats"),
        ],
    },
    {
        "name": "vscode-languageserver-node",
        "shape": "CommonJS Node monorepo (npm packages linked by symlinks), nested project references, --build",
        "repo": "https://github.com/microsoft/vscode-languageserver-node",
        "commit": "8c3cad4a1460f9d874e698b595f8875dc3ebd80c",
        "setup": LSP_SETUP,
        "cases": [
            # As checked in: two packages still use module=UMD/target=ES5 (TypeScript 6), so tsc 7 reports
            # option errors and the dependants fail to resolve them. Every -b here uses --builders 1: the references
            # do not declare every dependency, so in a parallel build which outputs a project sees depends on timing
            # (three tsgo runs gave three different results).
            case("b-as-is", ["-b", "tsconfig.json", "--builders", "1", "--pretty", "false"]),
        ],
        "variants": {
            "ts7": {
                "patches": LSP_TS7_PATCHES,
                "cases": [
                    case("b", ["-b", "tsconfig.json", "--builders", "1", "--pretty", "false"]),
                    case("b-rebuild", ["-b", "tsconfig.json", "--builders", "1", "--pretty", "false"],
                         then=[["-b", "tsconfig.json", "--builders", "1", "--verbose", "--pretty", "false"]]),
                    case("b-pretty", ["-b", "tsconfig.json", "--builders", "1", "--verbose", "--pretty"]),
                    case("p-server", ["-p", "server/src/node/tsconfig.json", "--pretty", "false"]),
                    case("noemit", ["-p", "client/src/node/tsconfig.json", "--noEmit", "--pretty", "false"],
                         kind="noemit"),
                    case("stats", ["-p", "client/src/node/tsconfig.json", "--noEmit", "--extendedDiagnostics",
                                   "--pretty", "false"], kind="stats"),
                ],
            },
        },
    },
    {
        "name": "ky",
        "shape": "strict ESM package (module node20, exactOptionalPropertyTypes), sourcemaps with inlineSources",
        "repo": "https://github.com/sindresorhus/ky",
        "commit": "1feef4d0774c3704a5bf1e36f3c9f4e10367b72a",
        "setup": [npm()],
        "cases": standard_cases(["-p", "tsconfig.dist.json"]) + [
            case("es2017", ["-p", "tsconfig.dist.json", "--target", "es2017", "--outDir", "dist-es2017",
                            "--pretty", "false"]),
            case("test-d", ["-p", "tsconfig.test.json", "--pretty", "false"]),
            case("test-stats", ["-p", "tsconfig.test.json", "--extendedDiagnostics", "--pretty", "false"],
                 kind="stats"),
        ],
    },
    {
        "name": "zustand",
        "shape": "React library + tests (jsx react-jsx, bundler resolution, isolatedDeclarations, paths)",
        "repo": "https://github.com/pmndrs/zustand",
        "commit": "e76346b36c1e29e4de747996748fda3b22cda6d9",
        "setup": [npm()],
        "cases": standard_cases(["-p", "."], ["--noEmit", "false", "--emitDeclarationOnly", "--outDir", "dist-diff"]) + [
            # JS + JSX emit of src/ and tests/ (.tsx), with the .ts import extensions rewritten.
            case("js", ["-p", ".", "--noEmit", "false", "--rewriteRelativeImportExtensions", "--sourceMap",
                        "--declaration", "--declarationMap", "--outDir", "dist-js", "--pretty", "false"]),
            # Incremental: first run writes .tsbuildinfo, the second reads it, the third after an option change.
            case("incremental", ["-p", ".", "--incremental", "--tsBuildInfoFile", "inc.tsbuildinfo", "--pretty", "false"],
                 then=[["-p", ".", "--incremental", "--tsBuildInfoFile", "inc.tsbuildinfo", "--pretty", "false"],
                       ["-p", ".", "--incremental", "--tsBuildInfoFile", "inc.tsbuildinfo", "--strict", "false",
                        "--listEmittedFiles", "--pretty", "false"]]),
        ],
    },
    {
        "name": "react-hook-form",
        "shape": "React library (classic jsx: react, React.createElement emit), ES2018, declaration maps",
        "repo": "https://github.com/react-hook-form/react-hook-form",
        "commit": "371a8c8194ed215d6ba8ecb089c912a0d33bad2b",
        "setup": [npm()],
        "cases": standard_cases(["-p", "."], ["--noEmit", "false"]),
        "variants": {
            "tests": {
                # Also the .test.tsx / __tests__ / __typetest__ files the shipped tsconfig excludes (jest + testing
                # library types, many JSX components).
                "patches": [replace("tsconfig.json", '''"exclude": [
    "**/__typetest__/**/*",
    "**/__tests__",
    "**/*.test.ts",
    "**/*.test.tsx"
  ]''', '"exclude": []')],
                "cases": standard_cases(["-p", "."], ["--noEmit", "false"]),
            },
        },
    },
    {
        "name": "type-fest",
        "shape": ".d.ts-heavy types package (type-level tests, skipLibCheck false)",
        "repo": "https://github.com/sindresorhus/type-fest",
        "commit": "3e079170b4a928a045d02d10af7a1c5c8c044f2c",
        "setup": [npm()],
        "cases": [
            case("p", ["-p", ".", "--pretty", "false"]),
            case("declarations", ["-p", "tsconfig.declarations.json", "--pretty", "false"]),
            case("minimum-lib", ["-p", "tsconfig.minimum-lib.json", "--pretty"]),
            case("test-d-emit", ["-p", ".", "--noEmit", "false", "--declaration", "--rootDir", ".", "--outDir", "dist-diff",
                                 "--pretty", "false"]),
            case("noemit", ["-p", ".", "--pretty", "false"], kind="noemit"),
            case("stats", ["-p", ".", "--extendedDiagnostics", "--pretty", "false"], kind="stats"),
        ],
    },
    {
        "name": "yjs",
        "shape": "JavaScript + JSDoc (allowJs, checkJs, declaration emit from JS, paths)",
        "repo": "https://github.com/yjs/yjs",
        "commit": "6c154e68415d3c8d4bd73f70e9d559c2d3cc11b5",
        "setup": [npm()],
        "cases": [case("p-as-is", ["-p", ".", "--pretty", "false"])],
        "variants": {
            "ts7": {
                # baseUrl was removed in TypeScript 7; its "paths" are relative to the tsconfig either way.
                "patches": [replace("tsconfig.json", '"baseUrl": "./",', "")],
                "cases": standard_cases(["-p", "."], ["--noEmit", "false"]),
            },
        },
    },
    {
        "name": "class-validator",
        "shape": "CommonJS library with experimentalDecorators + emitDecoratorMetadata, inlineSources",
        "repo": "https://github.com/typestack/class-validator",
        "commit": "2e1a5c27dbd65b80e27fe96b49bd6e6641fa3603",
        "setup": [npm()],
        "cases": [case("p-as-is", ["-p", "tsconfig.prod.cjs.json", "--pretty", "false"])],
        "variants": {
            "ts7": {
                # moduleResolution node10 was removed in TypeScript 7.
                "patches": [replace("tsconfig.json", '"moduleResolution": "node"', '"moduleResolution": "bundler"')],
                "cases": standard_cases(["-p", "tsconfig.prod.cjs.json"]) + [
                    case("types", ["-p", "tsconfig.prod.types.json", "--pretty", "false"]),
                    case("es2015", ["-p", "tsconfig.prod.cjs.json", "--target", "es2015", "--outDir", "build/es2015",
                                    "--pretty", "false"]),
                    case("esm2015", ["-p", "tsconfig.prod.esm2015.json", "--pretty", "false"]),
                    case("spec", ["-p", "tsconfig.spec.json", "--noEmit", "--pretty", "false"]),
                ],
            },
        },
    },
]


def log(msg: str) -> None:
    print(msg, flush=True)


def run(cmd: list[str], cwd: Path | None = None, env: dict | None = None) -> None:
    log(f"$ {' '.join(cmd)}" + (f"   (in {cwd})" if cwd else ""))
    if WINDOWS:
        cmd = [shutil.which(cmd[0]) or cmd[0], *cmd[1:]]  # npm is npm.cmd, which is not found by its name
    subprocess.run(cmd, cwd=cwd, env=env, check=True)


# --- tools -------------------------------------------------------------------------------------------------------

def is_link(path) -> bool:
    """A symbolic link, or a junction, which npm makes on Windows and Path.is_symlink does not count."""
    st = os.lstat(path)
    return stat.S_ISLNK(st.st_mode) or getattr(st, "st_reparse_tag", 0) == getattr(stat, "IO_REPARSE_TAG_MOUNT_POINT", -1)


def make_link(target: str, path: Path, directory: bool) -> None:
    # Windows has two kinds of links, and has to be told which. Both need its developer mode.
    os.symlink(target, path, target_is_directory=directory)


def remove_tree(path: Path) -> None:
    def make_writable(function, name, _):
        os.chmod(name, stat.S_IWRITE)  # Windows does not delete read-only files, such as those of git
        function(name)
    if WINDOWS:  # deleting is slow there, one file after the other
        files, folders = [], []
        for dirpath, dirnames, filenames in os.walk(path):
            links = [d for d in dirnames if is_link(os.path.join(dirpath, d))]
            dirnames[:] = [d for d in dirnames if d not in links]
            folders += [os.path.join(dirpath, d) for d in links]
            files += [os.path.join(dirpath, f) for f in filenames]

        def unlink(name):
            try:
                os.unlink(name)
            except PermissionError:
                make_writable(os.unlink, name, None)
        with ThreadPoolExecutor(8) as pool:
            list(pool.map(unlink, files))
        for link in folders:
            os.rmdir(link)
    shutil.rmtree(path, onerror=make_writable if WINDOWS else None)


def move_tree(src: Path, dst: Path) -> None:
    for attempt in range(20):
        try:
            os.rename(src, dst)
            return
        except PermissionError:
            if not WINDOWS or attempt == 19:
                raise
            time.sleep(0.25)  # a virus scanner still has one of the new files open


def dotnet_rid() -> str:
    osname = {"Darwin": "osx", "Windows": "win"}.get(platform.system(), "linux")
    return f"{osname}-{'arm64' if platform.machine().lower() in ('arm64', 'aarch64') else 'x64'}"


def build_tools(work: Path) -> None:
    bin_dir = work / "bin"
    bin_dir.mkdir(parents=True, exist_ok=True)
    ref = REPO / "external" / "TypeScript" / "tsc"
    run(["go", "-C", str(ref), "build", "-o", str(bin_dir / ("tsgo" + EXE)), "./cmd/tsc"])
    run(["dotnet", "publish", str(REPO / "src" / "TsSharp.Cli"), "-c", "Release", "-r", dotnet_rid(),
         "-o", str(bin_dir / "tssharp"), "-nologo", "-v:q"])


# --- projects ----------------------------------------------------------------------------------------------------

def fetch_project(work: Path, p: dict) -> None:
    dest = work / "src" / p["name"]
    if dest.exists():
        remove_tree(dest)
    dest.mkdir(parents=True)
    run(["git", "init", "-q"], cwd=dest)
    run(["git", "config", "core.autocrlf", "false"], cwd=dest)
    run(["git", "config", "core.longpaths", "true"], cwd=dest)
    if p.get("sparse"):
        run(["git", "config", "core.sparseCheckout", "true"], cwd=dest)
        (dest / ".git" / "info" / "sparse-checkout").write_bytes(("\n".join(p["sparse"]) + "\n").encode())
    run(["git", "fetch", "-q", "--depth", "1", p["repo"], p["commit"]], cwd=dest)
    run(["git", "checkout", "-q", "FETCH_HEAD"], cwd=dest)
    for step in p["setup"]:
        apply_step(dest, step)


def certificates() -> ssl.SSLContext:
    """The Python of python.org knows no root certificates on macOS until a script of its own was run. Those of the system are in this file."""
    context = ssl.create_default_context()
    if platform.system() == "Darwin" and not context.get_ca_certs() and "SSL_CERT_FILE" not in os.environ and Path("/etc/ssl/cert.pem").exists():
        context.load_verify_locations("/etc/ssl/cert.pem")
    return context


def apply_step(root: Path, step: dict) -> None:
    op = step["op"]
    if op == "npm":
        cwd = root / step["cwd"]
        if (cwd / "package-lock.json").exists():
            cmd = ["npm", "ci"]
        else:
            cmd = ["npm", "install", f"--before={NPM_BEFORE}"]
        run(cmd + ["--ignore-scripts", "--no-audit", "--no-fund"], cwd=cwd)
    elif op == "symlink":
        path = root / step["path"]
        path.parent.mkdir(parents=True, exist_ok=True)
        if path.is_symlink() or path.is_file():
            path.unlink()
        elif path.exists():
            remove_tree(path)
        make_link(step["target"], path, directory=True)
    elif op == "replace":
        path = root / step["path"]
        text = path.read_bytes().decode("utf-8")
        if step["old"] not in text:
            raise SystemExit(f"patch target not found in {path}: {step['old']!r}")
        path.write_bytes(text.replace(step["old"], step["new"]).encode("utf-8"))
    elif op == "pnpm":
        # From the folder above: npx refuses to run where a package.json asks for another package manager or another Node.
        run(["npx", "--yes", f"pnpm@{step['version']}", "--dir", str(root), "install", "--frozen-lockfile", "--ignore-scripts",
             "--ignore-pnpmfile", "--config.enableGlobalVirtualStore=false", *step["args"]], cwd=root.parent, env={**os.environ, "CI": "true"})
    elif op == "yarn":
        run(["npx", "--yes", f"yarn@{step['version']}", "--cwd", str(root), "install", "--frozen-lockfile", "--ignore-scripts", "--ignore-engines",
             "--non-interactive", *step["args"]], cwd=root.parent)
    elif op == "node":
        run(["node", *step["args"]], cwd=root)
    elif op == "download":
        path = root / step["path"]
        path.parent.mkdir(parents=True, exist_ok=True)
        log(f"download {step['url']}")
        with urllib.request.urlopen(step["url"], context=certificates()) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != step["sha256"]:
            raise SystemExit(f"{step['url']}: its SHA-256 is not {step['sha256']}")
        path.write_bytes(data)
    elif op == "write":
        path = root / step["path"]
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(step["text"].encode("utf-8"))
    elif op == "ts-diagnostics":
        write_ts_diagnostics(root / "src" / "compiler")
    else:
        raise SystemExit(f"unknown setup op {op}")


def write_ts_diagnostics(compiler_dir: Path) -> None:
    """TypeScript 6's scripts/processDiagnosticMessages.mjs (buildInfoFileOutput), re-implemented so that nothing
    from the download runs."""
    table = json.loads((compiler_dir / "diagnosticMessages.json").read_text(encoding="utf-8"))

    def prop_name(orig: str) -> str:
        out = "".join("_Asterisk" if ch == "*" else "_Slash" if ch == "/" else "_Colon" if ch == ":" else
                      ch if re.match(r"\w", ch, re.ASCII) else "_" for ch in orig)
        out = re.sub(r"_+", "_", out)
        out = re.sub(r"^_(\D)", r"\1", out)
        return re.sub(r"_$", "", out)

    def js(v) -> str:
        return "true" if v is True else "false" if v is False else str(v)

    result = [
        "// <auto-generated />",
        "// generated from 'src/compiler/diagnosticMessages.json'",
        "",
        'import { DiagnosticCategory, DiagnosticMessage } from "./types.js";',
        "",
        "function diag(code: number, category: DiagnosticCategory, key: string, message: string, "
        "reportsUnnecessary?: {}, elidedInCompatabilityPyramid?: boolean, reportsDeprecated?: {}): DiagnosticMessage {",
        "    return { code, category, key, message, reportsUnnecessary, elidedInCompatabilityPyramid, reportsDeprecated };",
        "}",
        "",
        "/* eslint-disable @typescript-eslint/no-unnecessary-type-assertion*/",
        "/** @internal */",
        "export const Diagnostics = {",
    ]
    for name, d in table.items():
        prop = prop_name(name)
        ru, el, rd = d.get("reportsUnnecessary"), d.get("elidedInCompatabilityPyramid"), d.get("reportsDeprecated")
        a_ru = f", /*reportsUnnecessary*/ {js(ru)}" if ru else ""
        a_el = (("" if ru else ", /*reportsUnnecessary*/ undefined") +
                f", /*elidedInCompatabilityPyramid*/ {js(el)}") if el else ""
        a_rd = (("" if a_el else ", /*reportsUnnecessary*/ undefined, /*elidedInCompatabilityPyramid*/ undefined") +
                f", /*reportsDeprecated*/ {js(rd)}") if rd else ""
        key = prop[:100] + "_" + str(d["code"])
        result.append(f'    {prop}: diag({d["code"]}, DiagnosticCategory.{d["category"]}, "{key}", '
                      f'{json.dumps(name, ensure_ascii=False)}{a_ru}{a_el}{a_rd}) as DiagnosticMessage,')
    result.append("};")
    (compiler_dir / "diagnosticInformationMap.generated.ts").write_bytes("\r\n".join(result).encode("utf-8"))


def refuse_compiled(src: Path) -> None:
    """A .tsbuildinfo that a compiler has left in a pristine checkout makes each copy an incremental build, which checks and writes
    little: all comparisons would pass without comparing much. Nobody may compile in there. (bench.py leaves such files out.)"""
    if not (src / ".git").exists():
        return  # a prepared copy: what the project commits cannot be told from what was left there
    result = subprocess.run(["git", "-C", str(src), "ls-files", "-z", "--others", "--", "*.tsbuildinfo", ":(exclude,glob)**/node_modules/**"],
                            capture_output=True)
    left = [f for f in result.stdout.decode("utf-8", "replace").split("\0") if f]
    if left:
        sys.exit(f"{src} is not pristine, a compiler ran there: delete {', '.join(left)}")


def copy_tree(src: Path, dst: Path, skip: tuple | list = (), in_node_modules: bool = False) -> None:
    """Copy a checkout; files under node_modules are hard-linked (no compiler writes there), symlinks are kept.
    skip: folders to leave out, relative to src."""
    refuse_compiled(src)
    copies = []  # (function, from, to): done by several threads at the end, since Windows takes long for each file
    for dirpath, dirnames, filenames in os.walk(src):
        rel = Path(dirpath).relative_to(src)
        out = dst / rel
        out.mkdir(parents=True, exist_ok=True)
        in_modules = in_node_modules or "node_modules" in rel.parts
        if ".git" in dirnames and rel == Path("."):
            dirnames.remove(".git")
        keep = []
        for d in dirnames:
            if rel / d in skip:
                continue
            s = Path(dirpath) / d
            if is_link(s):
                target = os.readlink(s)
                if s.is_symlink():
                    make_link(target, out / d, directory=True)
                else:  # a junction has an absolute target; if that is in the tree, the copy has its own
                    make_link(os.path.relpath(os.path.realpath(s), os.path.realpath(dirpath)), out / d, directory=True)
            else:
                keep.append(d)
        dirnames[:] = keep
        for f in filenames:
            s = Path(dirpath) / f
            if s.is_symlink():
                make_link(os.readlink(s), out / f, directory=False)
            else:
                copies.append((os.link if in_modules else shutil.copy2, s, out / f))
    with ThreadPoolExecutor(8) as pool:
        list(pool.map(lambda c: c[0](c[1], c[2]), copies))


def node_modules_of(root: Path) -> list[Path]:
    """The outermost node_modules folders, relative to root."""
    found = []
    for dirpath, dirnames, _ in os.walk(root):
        dirnames[:] = [d for d in dirnames if d != ".git" and not is_link(Path(dirpath) / d)]
        if "node_modules" in dirnames:
            dirnames.remove("node_modules")
            found.append((Path(dirpath) / "node_modules").relative_to(root))
    return found


def listing(root: Path) -> dict:
    """Name, size and time of all files, and the links, to see whether anything has changed."""
    found = {}
    for dirpath, dirnames, _ in os.walk(root):
        dirnames[:] = [d for d in dirnames if not is_link(Path(dirpath) / d)]
        with os.scandir(dirpath) as entries:
            for e in entries:
                if e.name not in dirnames:
                    st = e.stat(follow_symlinks=False)
                    found[e.path[len(str(root)):]] = (st.st_size, st.st_mtime_ns)
    return found


_modules: dict[tuple[Path, Path], dict] = {}  # what is in the store of a node_modules folder


def make_run_tree(pristine: Path, rundir: Path, store: Path) -> None:
    """A fresh copy, but its node_modules folders are those of the run before: copying them takes longer than most runs."""
    modules = node_modules_of(pristine)
    copy_tree(pristine, rundir, skip=modules)
    for i, rel in enumerate(modules):
        if (pristine, rel) in _modules:
            move_tree(store / str(i), rundir / rel)
        else:
            copy_tree(pristine / rel, rundir / rel, in_node_modules=True)
            _modules[pristine, rel] = listing(rundir / rel)


def keep_modules(pristine: Path, rundir: Path, store: Path) -> None:
    """After a run: puts the node_modules folders away for the next one, unless the run has changed something in them."""
    for i, rel in enumerate(node_modules_of(pristine)):
        if (rundir / rel).exists() and listing(rundir / rel) == _modules[pristine, rel]:
            store.mkdir(parents=True, exist_ok=True)
            move_tree(rundir / rel, store / str(i))
        else:
            log(f"    {rel} was changed by the run")
            del _modules[pristine, rel]


def tree_files(root: Path) -> dict[str, Path]:
    files = {}
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in ("node_modules", ".git")
                       and not is_link(Path(dirpath) / d)]
        for f in filenames:
            p = Path(dirpath) / f
            if not p.is_symlink():
                files[p.relative_to(root).as_posix()] = p
    return files


def stats_counts(text: str) -> dict:
    counts = {}
    for line in text.splitlines():
        m = re.match(r"^(\w[\w ]*?):\s+(\S+)$", line.strip())
        if m and m.group(1) in COUNT_KEYS + ("Total time",):
            counts[m.group(1)] = m.group(2)
    return counts


def normalize_clock(out: bytes) -> bytes:
    """--verbose and --watch lines start with the wall-clock time; nothing else is normalized."""
    return re.sub(rb"(?<!\d)\d{1,2}:\d{2}:\d{2} [AP]M\b", b"HH:MM:SS", out)


def run_compiler(binary: Path, pristine: Path, rundir: Path, c: dict) -> dict:
    if rundir.exists():
        remove_tree(rundir)
    store = rundir.parent.parent / "modules" / pristine.name
    if store.exists() and not any(key[0] == pristine for key in _modules):
        remove_tree(store)  # of an earlier run of this script
    make_run_tree(pristine, rundir, store)
    t0 = time.perf_counter()
    proc = subprocess.run([str(binary), *c["args"]], cwd=rundir / c["cwd"], stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
    wall = time.perf_counter() - t0
    stdout, codes = proc.stdout, [proc.returncode]
    for args in c.get("then", []):
        more = subprocess.run([str(binary), *args], cwd=rundir / c["cwd"], stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
        stdout += f"\n=== tsc {' '.join(args)} (exit {more.returncode})\n".encode() + more.stdout
        codes.append(more.returncode)
    keep_modules(pristine, rundir, store)
    return {"exit": codes[0] if len(codes) == 1 else codes, "stdout": stdout, "wall": wall}


def compare_case(work: Path, p: dict, variant: str | None, c: dict, tools: dict, keep: bool) -> dict:
    name = p["name"] + (f"-{variant}" if variant else "")
    pristine = work / "src" / name
    rundir = work / "run" / p["name"]
    resdir = work / "results" / name / c["id"]
    if resdir.exists():
        remove_tree(resdir)
    resdir.mkdir(parents=True)
    log(f"--- {name} / {c['id']}: {' '.join(c['args'])}")
    out = {}
    trees = {}
    for tool, binary in tools.items():
        r = run_compiler(binary, pristine, rundir, c)
        (resdir / f"{tool}.out").write_bytes(r["stdout"])
        out[tool] = r
        tree = resdir / f"{tool}.tree"
        move_tree(rundir, tree)
        trees[tool] = tree
    a, b = out["tsgo"], out["tssharp"]
    res = {"project": name, "case": c["id"], "kind": c["kind"], "args": c["args"],
           "exit": [a["exit"], b["exit"]], "wall": [round(a["wall"], 3), round(b["wall"], 3)]}
    if c["kind"] == "stats":
        sa, sb = stats_counts(a["stdout"].decode()), stats_counts(b["stdout"].decode())
        res["counts"] = {k: [sa.get(k), sb.get(k)] for k in COUNT_KEYS}
        res["total_time"] = [sa.get("Total time"), sb.get("Total time")]
        diffs = [k for k in COUNT_KEYS if sa.get(k) != sb.get(k)]
        # Diagnostics before the statistics block must match too.
        strip = lambda s: "\n".join(l for l in s.decode().splitlines()
                                    if not re.match(r"^[A-Z][\w ]*:\s+\S+$", l.strip()))
        if strip(a["stdout"]) != strip(b["stdout"]):
            diffs.append("diagnostics")
    else:
        diffs = []
        if normalize_clock(a["stdout"]) != normalize_clock(b["stdout"]):
            diffs.append("stdout")
    if a["exit"] != b["exit"]:
        diffs.append("exit")
    fa, fb = tree_files(trees["tsgo"]), tree_files(trees["tssharp"])
    base = tree_files(pristine)
    emitted = sorted(k for k in set(fa) | set(fb) if k not in base or not filecmp.cmp(base[k], fa.get(k, base[k]),
                                                                                       shallow=False))
    file_diffs = []
    for k in sorted(set(fa) | set(fb)):
        if k not in fa or k not in fb:
            file_diffs.append(f"{k} ({'only tssharp' if k not in fa else 'only tsgo'})")
        elif not filecmp.cmp(fa[k], fb[k], shallow=False):
            file_diffs.append(k)
    res["emitted"] = len(emitted)
    res["emitted_kinds"] = sorted({re.sub(r"^.*?((\.d)?\.[a-zA-Z]+(\.map)?)$", r"\1", k.lower()) for k in emitted})
    if file_diffs:
        diffs.append("files")
        res["file_diffs"] = file_diffs
    res["diffs"] = diffs
    res["identical"] = not diffs
    if res["identical"] and not keep:
        for t in trees.values():
            remove_tree(t)
    status = "identical" if res["identical"] else "DIFF " + ",".join(diffs)
    log(f"    exit {a['exit']}/{b['exit']}  wall {a['wall']:.2f}s/{b['wall']:.2f}s  emitted {len(emitted)}  {status}")
    for fd in file_diffs[:10]:
        log(f"      differs: {fd}")
    return res


def timing(work: Path, p: dict, variant: str | None, c: dict, tools: dict, repeat: int) -> dict:
    name = p["name"] + (f"-{variant}" if variant else "")
    pristine = work / "src" / name
    rundir = work / "run" / p["name"]
    best = {}
    for tool, binary in tools.items():
        walls = [run_compiler(binary, pristine, rundir, c)["wall"] for _ in range(repeat)]
        best[tool] = round(min(walls), 3)
    shutil.rmtree(rundir, ignore_errors=True)
    log(f"    timing {name}/{c['id']}: tsgo {best['tsgo']:.2f}s tssharp {best['tssharp']:.2f}s")
    return {"project": name, "case": c["id"], "args": c["args"], "tsgo": best["tsgo"], "tssharp": best["tssharp"]}


def prepare_variant(work: Path, p: dict, variant: str, spec: dict) -> None:
    src = work / "src" / p["name"]
    dst = work / "src" / f"{p['name']}-{variant}"
    if dst.exists():
        remove_tree(dst)
    copy_tree(src, dst)
    for step in spec["patches"]:
        # The copy hard-links node_modules; patches only touch the project's own files (copied, not linked).
        apply_step(dst, step)


def write_summary(work: Path, results: list[dict], timings: list[dict]) -> None:
    resdir = work / "results"
    resdir.mkdir(exist_ok=True)
    (resdir / "summary.json").write_text(json.dumps({"cases": results, "timings": timings}, indent=1), encoding="utf-8")
    lines = ["| project | case | command | exit (tsgo/tssharp) | emitted files | result |", "|---|---|---|---|---|---|"]
    for r in results:
        cmd = "tsc " + " ".join(r["args"])
        lines.append(f"| {r['project']} | {r['case']} | `{cmd}` | {r['exit'][0]}/{r['exit'][1]} | {r['emitted']} | "
                     f"{'identical' if r['identical'] else 'differs: ' + ', '.join(r['diffs'])} |")
    stats = [r for r in results if r["kind"] == "stats"]
    if stats:
        lines += ["", "| project | case | " + " | ".join(COUNT_KEYS) + " | match |",
                  "|---|---|" + "---|" * len(COUNT_KEYS) + "---|"]
        for r in stats:
            vals = [r["counts"][k][0] if r["counts"][k][0] == r["counts"][k][1] else
                    f"{r['counts'][k][0]} vs {r['counts'][k][1]}" for k in COUNT_KEYS]
            lines.append(f"| {r['project']} | {r['case']} | " + " | ".join(str(v) for v in vals) +
                         f" | {'yes' if r['identical'] else 'no'} |")
    if timings:
        lines += ["", "| project | case | command | tsgo (s) | tssharp (s) | ratio |", "|---|---|---|---|---|---|"]
        for t in timings:
            ratio = t["tssharp"] / t["tsgo"] if t["tsgo"] else 0
            lines.append(f"| {t['project']} | {t['case']} | `tsc {' '.join(t['args'])}` | {t['tsgo']:.2f} | "
                         f"{t['tssharp']:.2f} | {ratio:.2f}x |")
    (resdir / "summary.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    log("\n".join(lines))


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("workdir", type=Path)
    ap.add_argument("--skip-build", action="store_true", help="reuse WORKDIR/bin")
    ap.add_argument("--skip-fetch", action="store_true", help="reuse WORKDIR/src")
    ap.add_argument("--only", help="comma-separated project names")
    ap.add_argument("--cases", help="comma-separated case ids (default: all)")
    ap.add_argument("--tsgo", type=Path, help="tsgo binary (default WORKDIR/bin/tsgo)")
    ap.add_argument("--tssharp", type=Path, help="tssharp binary (default WORKDIR/bin/tssharp/tssharp)")
    ap.add_argument("--timing", type=int, default=0, metavar="N",
                    help="also time the noemit and full-emit cases, best of N cold runs each")
    ap.add_argument("--keep", action="store_true", help="keep output trees of identical cases")
    args = ap.parse_args()
    work = args.workdir.resolve()
    work.mkdir(parents=True, exist_ok=True)
    if not args.skip_build and not (args.tsgo and args.tssharp):
        build_tools(work)
    tools = {"tsgo": (args.tsgo or work / "bin" / ("tsgo" + EXE)).resolve(),
             "tssharp": (args.tssharp or work / "bin" / "tssharp" / ("tssharp" + EXE)).resolve()}
    only = set(args.only.split(",")) if args.only else None
    case_ids = set(args.cases.split(",")) if args.cases else None
    projects = [p for p in PROJECTS if not only or p["name"] in only]
    results, timings = [], []
    for p in projects:
        if not args.skip_fetch:
            fetch_project(work, p)
        runs = [(None, p["cases"])]
        for vname, spec in p.get("variants", {}).items():
            if not args.skip_fetch or not (work / "src" / f"{p['name']}-{vname}").exists():
                prepare_variant(work, p, vname, spec)
            runs.append((vname, spec["cases"]))
        for vname, cases in runs:
            for c in cases:
                if case_ids and c["id"] not in case_ids:
                    continue
                results.append(compare_case(work, p, vname, c, tools, args.keep))
                if args.timing and c["kind"] in ("noemit",) or (args.timing and c["id"] in ("p", "b")):
                    timings.append(timing(work, p, vname, c, tools, args.timing))
    # Keep the results of projects this run did not touch (e.g. after re-running one project with --only).
    old_summary = work / "results" / "summary.json"
    if old_summary.exists() and (only or case_ids):
        prev = json.loads(old_summary.read_text())
        done = {(r["project"], r["case"]) for r in results}
        done_t = {(t["project"], t["case"]) for t in timings}
        results = [r for r in prev["cases"] if (r["project"], r["case"]) not in done] + results
        timings = [t for t in prev["timings"] if (t["project"], t["case"]) not in done_t] + timings
        order = {p["name"]: i for i, p in enumerate(PROJECTS)}
        base = lambda name: next((n for n in order if name == n or name.startswith(n + "-")), name)
        results.sort(key=lambda r: order.get(base(r["project"]), 99))
        timings.sort(key=lambda t: order.get(base(t["project"]), 99))
    write_summary(work, results, timings)
    bad = [r for r in results if not r["identical"]]
    log(f"\n{len(results) - len(bad)}/{len(results)} cases identical")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())

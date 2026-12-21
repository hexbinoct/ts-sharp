"""Regenerate src/TsSharp.Compiler/Checker/Checker.Stubs.cs.

The stubs file declares every function of tsc/internal/checker (listed in scripts/checker_manifest.json, with its
C# container and declaration) that no other C# file under src/TsSharp.Compiler/Checker/ declares yet, with the body
    throw new NotImplementedException("port: checker/<file>.go:<func>")
so that main builds while the lane 13 parts of docs/CHECKER.md land one by one. After porting functions, run
    python scripts/checker_stubs.py
to drop their stubs. Options:
    --status     print how many functions each part has left (nothing is written)
    --check      exit 1 if the stubs file is out of date (nothing is written)
    --manifest   first re-run tools/checkerplan to regenerate the manifest (needs Go and the reference checkout;
                 only lane 12 / plan changes need this)
"""
import argparse
import collections
import json
import os
import pathlib
import re
import subprocess
import sys

REPO = pathlib.Path(__file__).resolve().parent.parent
CHECKER = REPO / "src" / "TsSharp.Compiler" / "Checker"
STUBS = CHECKER / "Checker.Stubs.cs"
MANIFEST = REPO / "scripts" / "checker_manifest.json"
SPLIT = REPO / "scripts" / "checker_split.txt"

MODIFIERS = r"(?:public|internal|private|protected|static|new|override|virtual|sealed|unsafe|extern|readonly|partial|async|\s)+"
TYPE_DECL = re.compile(r"\b(?P<mods>(?:(?:public|internal|private|protected|static|sealed|abstract|partial|readonly|ref)\s+)*)"
                       r"(?P<kind>class|struct|interface|record\s+struct|record)\s+(?P<name>[A-Za-z_]\w*)")
METHOD_DECL = re.compile(r"^\s*(?:\[[^\]]*\]\s*)*(?P<mods>" + MODIFIERS + r")(?P<rest>.*)$")


def strip_comments_and_strings(text):
    """Blank out comments, string and char literals (keeping newlines) so braces and names can be scanned."""
    out = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if text.startswith("//", i):
            j = text.find("\n", i)
            j = n if j < 0 else j
            out.append(" " * (j - i))
            i = j
        elif text.startswith("/*", i):
            j = text.find("*/", i + 2)
            j = n if j < 0 else j + 2
            out.append(re.sub(r"[^\n]", " ", text[i:j]))
            i = j
        elif c == '"' or (c == '@' and i + 1 < n and text[i + 1] == '"') or (c == '$' and i + 1 < n and text[i + 1] == '"'):
            start = i
            verbatim = c == '@'
            i += 2 if c in '@$' else 1
            while i < n:
                if not verbatim and text[i] == '\\':
                    i += 2
                    continue
                if text[i] == '"':
                    if verbatim and i + 1 < n and text[i + 1] == '"':
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
            out.append('""' + " " * (i - start - 2))
        elif c == "'":
            start = i
            i += 1
            while i < n and text[i] != "'":
                i += 2 if text[i] == '\\' else 1
            i += 1
            out.append("' '" + " " * max(0, i - start - 3))
        else:
            out.append(c)
            i += 1
    return "".join(out)


def scan_declarations(skip):
    """Return ({container: kind}, {(container, name, this_type)}) declared in Checker/*.cs other than `skip`."""
    containers = {}
    members = set()
    for path in sorted(CHECKER.rglob("*.cs")):
        if path.resolve() == skip.resolve():
            continue
        text = strip_comments_and_strings(path.read_text(encoding="utf-8"))
        stack = []  # (container name or None, depth at which its body opened)
        pending = None
        depth = 0
        for line in text.split("\n"):
            m = TYPE_DECL.search(line)
            if m and not line.strip().startswith(("return", "var ", "new ")):
                pending = m.group("name")
                kind = m.group("kind").replace("record struct", "struct")
                prev = containers.get(pending)
                if prev is None or "partial" not in prev[1]:
                    containers[pending] = (kind, m.group("mods"))
            elif stack and stack[-1][1] == depth and stack[-1][0] is not None:
                mm = METHOD_DECL.match(line)
                if mm:
                    decl = method_name_and_params(mm.group("rest"))
                    if decl:
                        name, params = decl
                        this_type = None
                        tm = re.match(r"\s*this\s+([\w.<>\[\], ]+?)\s+\w+\s*[,)]", params)
                        if tm:
                            this_type = tm.group(1).strip()
                        members.add((stack[-1][0], name.lstrip("@"), this_type))
            for ch in line:
                if ch == "{":
                    depth += 1
                    stack.append((pending, depth))
                    pending = None
                elif ch == "}":
                    depth -= 1
                    if stack:
                        stack.pop()
                elif ch == ";":
                    pending = None
    return containers, members


def method_name_and_params(rest):
    """For `<return type> Name<T>(params...` return (Name, params); None if `rest` is not a method declaration."""
    i = 0
    rest = rest.strip()
    if rest.startswith("("):  # tuple return type
        d = 0
        for i, ch in enumerate(rest):
            d += ch == "("
            d -= ch == ")"
            if d == 0:
                break
        i += 1
    m = re.match(r"[\w.<>\[\],?\s]*?\s*(@?[A-Za-z_]\w*)\s*(<[^()]*>)?\s*\((.*)$", rest[i:])
    if not m:
        return None
    name = m.group(1)
    if name in ("if", "while", "for", "foreach", "switch", "return", "new", "throw", "catch", "using", "lock", "nameof"):
        return None
    head = rest[:i] + rest[i:].split("(")[0]
    if i == 0 and len(head.split()) < 2 and not head.strip().endswith(">"):
        return None  # needs a return type before the name (rules out calls and constructors)
    return name, m.group(3)


def this_type_of(decl):
    m = re.search(r"\(this\s+([\w.<>\[\], ]+?)\s+\w+\s*[,)]", decl)
    return m.group(1).strip() if m else None


def base_name(container):
    return container.split("<")[0]


def load_manifest():
    return json.loads(MANIFEST.read_text(encoding="utf-8"))


def missing_functions(manifest, members):
    out = []
    for f in manifest:
        key = (base_name(f["class"]), f["name"], this_type_of(f["cs"]) if f["kind"] == "static" else None)
        if key not in members:
            out.append(f)
    return out


def render(missing, containers):
    by_container = collections.OrderedDict()
    for f in missing:
        by_container.setdefault(f["class"], []).append(f)
    lines = [
        "// <auto-generated>",
        "// Generated by scripts/checker_stubs.py from scripts/checker_manifest.json: every function of",
        "// tsc/internal/checker that is not ported yet. Do not edit; port the function into the file docs/CHECKER.md",
        "// assigns it to and re-run the script.",
        "// </auto-generated>",
        "#nullable disable",
        "#pragma warning disable CS0108, CS0114, IDE0060",
        "using System;",
        "using System.Collections.Generic;",
        "using System.Runtime.CompilerServices;",
        "using System.Threading;",
        "using TsSharp.Ast;",
        "using TsSharp.Binding;",
        "using TsSharp.Collections;",
        "using TsSharp.Core;",
        "using TsSharp.DiagnosticMessages;",
        "using TsSharp.Evaluation;",
        "using TsSharp.EventTracing;",
        "using TsSharp.JsNum;",
        "using TsSharp.Module;",
        "using TsSharp.ModuleSpecifiers;",
        "using TsSharp.NodeBuilding;",
        "using TsSharp.Printing;",
        "using TsSharp.PseudoChecking;",
        "using TsSharp.TsOptions;",
        "using TsSharp.TsPath;",
        "",
        "namespace TsSharp.Checking;",
    ]
    problems = []
    for container, funcs in by_container.items():
        name = base_name(container)
        info = containers.get(name)
        if info is None:
            problems.append(f"container {container} is not declared (needed by {funcs[0]['go']}:{funcs[0]['name']})")
            continue
        kind, mods = info
        if "partial" not in mods:
            problems.append(f"container {container} is not partial (needed by {funcs[0]['go']}:{funcs[0]['name']})")
            continue
        static = "static " if "static" in mods else ""
        lines.append("")
        lines.append(f"{static}partial {kind} {container}")
        lines.append("{")
        for f in funcs:
            decl = f["cs"]
            if static and " static " not in f" {decl} ":
                decl = decl.replace("public ", "public static ", 1).replace("internal ", "internal static ", 1)
            lines.append(f"    // checker/{f['go']}:{f['line']} (part {f['part']}, {f['file']})")
            lines.append(f"    {decl} => throw new NotImplementedException(\"port: checker/{f['go']}:{f['name']}\");")
        lines.append("}")
    return "\n".join(lines) + "\n", problems


def run_checkerplan():
    ref = REPO / "external" / "TypeScript" / "tsc"
    env = dict(os.environ, GOTOOLCHAIN="auto", GOFLAGS="-mod=readonly")
    import tempfile
    exe = pathlib.Path(tempfile.mkdtemp()) / "checkerplan"
    subprocess.check_call(["go", "build", "-o", str(exe), "."], cwd=REPO / "tools" / "checkerplan", env=env)
    subprocess.check_call([str(exe), "-pkg", str(ref / "internal" / "checker"), "-split", str(SPLIT), "-out", str(MANIFEST)],
                          cwd=ref, env=env)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--status", action="store_true")
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--manifest", action="store_true")
    args = ap.parse_args()
    if args.manifest:
        run_checkerplan()
    manifest = load_manifest()
    containers, members = scan_declarations(STUBS)
    missing = missing_functions(manifest, members)
    if args.status:
        total = collections.Counter(f["part"] for f in manifest)
        left = collections.Counter(f["part"] for f in missing)
        lines_total = collections.Counter()
        lines_left = collections.Counter()
        for f in manifest:
            lines_total[f["part"]] += f["end"] - f["line"] + 1
        for f in missing:
            lines_left[f["part"]] += f["end"] - f["line"] + 1
        print(f"{'part':<12}{'funcs left':>12}{'of':>6}{'Go lines left':>15}{'of':>7}")
        for part in sorted(total):
            print(f"{part:<12}{left[part]:>12}{total[part]:>6}{lines_left[part]:>15}{lines_total[part]:>7}")
        return 0
    text, problems = render(missing, containers)
    for p in problems:
        print("error:", p, file=sys.stderr)
    if problems:
        return 1
    if args.check:
        current = STUBS.read_text(encoding="utf-8") if STUBS.exists() else ""
        if current != text:
            print("Checker.Stubs.cs is out of date: run python scripts/checker_stubs.py", file=sys.stderr)
            return 1
        return 0
    STUBS.write_text(text, encoding="utf-8")
    print(f"{len(missing)} stubs written to {STUBS.relative_to(REPO)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

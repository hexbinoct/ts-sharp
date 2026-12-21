# Differential run of the declaration emitter against tsgo over the compiler/conformance tests that ask for declaration
# emit (@declaration or @isolatedDeclarations). The output is not committed (it is several MB). Steps:
#   python3 corpus.py <out-dir> [<reference checkout>] [--all]   # writes <out-dir>/corpus.json
#   (--all: every test, with declaration emit forced on, not only those asking for it)
#   then in <ref>/tsc, with the overlay of run.sh:
#   DTS_CASES=<out-dir>/corpus.json DTS_OUT=<out-dir>/corpus_expected.txt go test -count=1 -overlay <overlay.json> \
#       -run TestZZDtsOracle ./internal/transformers/declarations/
#   DTSCORPUS=<out-dir> dotnet test --project tests/TsSharp.Tests/TsSharp.Tests.csproj --filter-class '*DeclarationsCorpusDiffTests*'
# (corpus.sh does all three.) Mismatches go to <out-dir>/corpus_report.txt.
#
# Each test becomes one case: its files in test order, its options (the first value of a multi-valued option), and the
# bundled lib files (@lib, or es5 for target es5 and es2015 otherwise; followed through /// <reference lib>, without the
# DOM/webworker/scripthost libs). Tests using options the harnesses do not model (outFile, jsx, paths, symlinks, JSON
# modules, ...) are skipped.
import json, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))
ALL = "--all" in sys.argv
ARGS = [a for a in sys.argv[1:] if a != "--all"]
OUT = ARGS[0] if len(ARGS) > 0 else os.path.join(HERE, "corpus")
REF = ARGS[1] if len(ARGS) > 1 else os.path.join(HERE, "..", "..", "..", "external", "TypeScript")
CASES_ROOT = os.path.join(REF, "tsc", "testdata", "tests", "cases")
LIBS = os.path.join(REF, "tsc", "internal", "bundled", "libs")

BOOL_OPTIONS = {
    "strict": "strict", "strictnullchecks": "strictNullChecks", "noimplicitany": "noImplicitAny",
    "isolateddeclarations": "isolatedDeclarations", "stripinternal": "stripInternal", "allowjs": "allowJs",
    "checkjs": "checkJs", "exactoptionalpropertytypes": "exactOptionalPropertyTypes",
    "experimentaldecorators": "experimentalDecorators", "usedefineforclassfields": "useDefineForClassFields",
    "esmoduleinterop": "esModuleInterop", "allowsyntheticdefaultimports": "allowSyntheticDefaultImports",
    "noimplicitthis": "noImplicitThis", "noimplicitoverride": "noImplicitOverride", "isolatedmodules": "isolatedModules",
    "verbatimmodulesyntax": "verbatimModuleSyntax", "strictpropertyinitialization": "strictPropertyInitialization",
    "strictbuiltiniteratorreturn": "strictBuiltinIteratorReturn", "removecomments": "removeComments",
    "nounusedlocals": "noUnusedLocals", "nounusedparameters": "noUnusedParameters",
    "allowunreachablecode": "allowUnreachableCode", "rewriterelativeimportextensions": "rewriteRelativeImportExtensions",
    "allowimportingtsextensions": "allowImportingTsExtensions",
}
MODULES = {"none", "commonjs", "amd", "umd", "system", "es2015", "es6", "es2020", "es2022", "esnext", "node16", "node18",
           "node20", "nodenext", "preserve"}
TARGETS = {"es5", "es2015", "es6", "es2016", "es2017", "es2018", "es2019", "es2020", "es2021", "es2022", "es2023", "es2024",
           "es2025", "esnext"}
# Options that do not change what the harness can model (or only output paths / other emit outputs).
IGNORED = {"declaration", "emitdeclarationonly", "outdir", "rootdir", "declarationdir", "declarationmap", "sourcemap",
           "inlinesourcemap", "inlinesources", "skiplibcheck", "skipdefaultlibcheck", "notypesandsymbols", "traceresolution",
           "noimplicitreferences", "moduleresolution", "newline", "types", "typeroots", "ts", "capturesuggestions",
           "singlethreaded", "checkorder", "noemithelpers", "importhelpers", "downleveliteration", "noerrortruncation",
           "noemitonerror", "fullemitpaths", "runexternalcode", "tsbuildinfofile", "incremental", "composite", "box",
           "usecasesensitivefilenames", "preserveconstenums", "sourceroot", "maproot", "pretty", "noresolve", "module.resolution",
           "nouncheckedsideeffectimports", "forceconsistentcasinginfilenames", "nouncheckedindexedaccess", "noemit",
           "alwaysstrict", "nofallthroughcasesinswitch", "noimplicitreturns",
           "resolvepackagejsonexports", "resolvepackagejsonimports", "allowarbitraryextensions", "listfiles", "emitbom",
           "emitdecoratormetadata", "keyofstringsonly", "suppressimplicitanyindexerrors", "noimplicituseStrict",
           "nostrictgenericchecks", "noUnusedParameters".lower(), "template", "type", "filename", "nocheck"}
SKIP = {"outfile", "out", "jsx", "jsxfactory", "jsxfragmentfactory", "jsximportsource", "paths", "baseurl", "rootdirs",
        "link", "currentdirectory", "resolvejsonmodule", "nolib", "symlink", "plugins", "customconditions",
        "libreplacement", "erasablesyntaxonly", "maxnodemodulejsdepth", "reactnamespace"}
DROP_LIBS = re.compile(r"^(dom|webworker|scripthost)")


def lib_closure(names):
    seen, order = set(), []

    def visit(name):
        name = name.lower()
        if name in seen or DROP_LIBS.match(name):
            return
        seen.add(name)
        path = os.path.join(LIBS, "lib." + name + ".d.ts")
        if not os.path.exists(path):
            return
        text = open(path, encoding="utf-8").read()
        for ref in re.findall(r'^/// <reference lib="([^"]+)"', text, re.M):
            visit(ref)
        order.append("lib." + name + ".d.ts")

    for n in names:
        visit(n)
    return order


def parse_test(path):
    text = open(path, encoding="utf-8-sig").read()
    options = {}
    files = []
    current_name = None
    current = []
    for line in text.split("\n"):
        m = re.match(r"^\s*//\s*@(\w+)\s*:\s*(.*?)\s*$", line)
        if m:
            key = m.group(1).lower()
            value = m.group(2)
            if key == "filename":
                if current_name is not None or "".join(current).strip():
                    files.append((current_name, "\n".join(current)))
                current_name = value
                current = []
                continue
            if current_name is None:
                options[key] = value
                continue
        current.append(line)
    files.append((current_name, "\n".join(current)))
    return options, files


def to_case(rel, path):
    options, files = parse_test(path)
    if any(k in SKIP for k in options):
        return None
    if not ALL and not any(options.get(k, "").lower().startswith("true") for k in ("declaration", "isolateddeclarations")):
        return None
    out = {}
    for k, v in options.items():
        first = v.split(",")[0].strip()
        if k in BOOL_OPTIONS:
            if first.lower() not in ("true", "false"):
                return None
            out[BOOL_OPTIONS[k]] = first.lower() == "true"
        elif k == "module":
            if first.lower() not in MODULES:
                return None
            out["module"] = first.lower()
        elif k == "target":
            if first.lower() not in TARGETS:
                return None
            out["target"] = first.lower()
        elif k == "lib":
            pass
        elif k in IGNORED:
            pass
        else:
            return None
    allow_js = out.get("allowJs", False)
    names, contents = [], {}
    base = os.path.splitext(os.path.basename(path))[0]
    for name, content in files:
        if name is None:
            name = base + ".ts"
        name = name.replace("\\", "/")
        if not name.startswith("/"):
            name = "/" + name
        name = os.path.normpath(name).replace("\\", "/")
        low = name.lower()
        if low.endswith((".json", ".tsx", ".jsx", ".vue", ".md", ".css", ".html", ".txt", ".map")) or "/__lib/" in low:
            return None
        if low.endswith((".js", ".mjs", ".cjs")) and not allow_js:
            continue
        if not low.endswith((".ts", ".mts", ".cts", ".js", ".mjs", ".cjs")):
            return None
        if name in contents:
            return None
        names.append(name)
        contents[name] = content
    if not names:
        return None
    if "lib" in options:
        libs = lib_closure([l.strip() for l in options["lib"].split(",") if l.strip()])
    else:
        libs = lib_closure(["es5" if out.get("target") == "es5" else "es2015"])
    return {"name": rel, "files": contents, "order": names, "options": out, "libs": libs}


def main():
    os.makedirs(OUT, exist_ok=True)
    cases = []
    skipped = 0
    for top in ("compiler", "conformance"):
        for dp, _, fs in os.walk(os.path.join(CASES_ROOT, top)):
            for f in sorted(fs):
                if not f.endswith((".ts", ".tsx")):
                    continue
                path = os.path.join(dp, f)
                rel = os.path.relpath(path, CASES_ROOT).replace("\\", "/")
                try:
                    c = to_case(rel, path)
                except UnicodeDecodeError:
                    c = None
                if c is None:
                    skipped += 1
                    continue
                cases.append(c)
    cases.sort(key=lambda c: c["name"])
    with open(os.path.join(OUT, "corpus.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(cases, f, ensure_ascii=False)
    print(f"{len(cases)} cases ({skipped} test files not used)")


if __name__ == "__main__":
    main()

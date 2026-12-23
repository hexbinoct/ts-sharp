"""Regenerate tools/TsSharp.Generators/LsProto/lspModel.json, the LSP meta-model that our generator reads.

The official meta-model is patched by the reference checkout's own generator (tools/scripts/lsp/generate.mts:
TypeScript's extensions, flattened inheritance, no notebooks, unions named). This script runs that generator
unmodified in a temporary copy, except that its internals are exported, and saves the resulting model with every
property's Go type. Needs Node 22.18 or later (type stripping) and, unless --meta-model is given, network access:
the version comes from the checkout's package-lock.json, as in tools/scripts/lsp/fetchModel.mts.

Then run:  dotnet run --project tools/TsSharp.Generators -- lsproto

Usage: python scripts/sync_lsp_model.py [--reference PATH] [--meta-model metaModel.json]
"""
import argparse
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile
import urllib.request

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from tsref import REPO, find_reference  # noqa: E402

OUT = REPO / "tools" / "TsSharp.Generators" / "LsProto" / "lspModel.json"
EXPORTS = ["model", "typeInfo", "registrationMethods", "customTypeAliases", "compareStructures", "collectTypeDefinitions",
           "generateCode", "resolveType", "typeCanBeNull", "jsonKindForType", "goFieldName", "titleCase",
           "methodNameIdentifier", "findDiscriminatorField", "findPresenceDiscriminator"]


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--reference")
    ap.add_argument("--meta-model", help="use this metaModel.json instead of downloading it")
    args = ap.parse_args()
    ref = find_reference(args.reference)

    if args.meta_model:
        meta_model = pathlib.Path(args.meta_model).read_bytes()
    else:
        lock = json.loads((ref / "package-lock.json").read_text(encoding="utf-8"))
        version = lock["packages"]["node_modules/vscode-languageclient"]["version"]
        url = ("https://raw.githubusercontent.com/microsoft/vscode-languageserver-node/"
               f"release/client/{version}/protocol/metaModel.json")
        print(f"downloading {url}")
        with urllib.request.urlopen(url) as response:
            meta_model = response.read()

    with tempfile.TemporaryDirectory() as tmp:
        work = pathlib.Path(tmp) / "tools" / "scripts" / "lsp"
        work.mkdir(parents=True)
        (work / "metaModel.json").write_bytes(meta_model)
        source = (ref / "tools" / "scripts" / "lsp" / "generate.mts").read_text(encoding="utf-8")
        (work / "generate.mts").write_text(source + "\nexport { " + ", ".join(EXPORTS) + " };\n", encoding="utf-8")
        shutil.copyfile(REPO / "scripts" / "export_lsp_model.mjs", work / "export.mjs")
        # generate.mts imports tinyexec only to format the Go file it writes; we never get there.
        stub = work / "node_modules" / "tinyexec"
        stub.mkdir(parents=True)
        (stub / "package.json").write_text('{"name":"tinyexec","type":"module","main":"index.js"}', encoding="utf-8")
        (stub / "index.js").write_text("export const x = undefined;\n", encoding="utf-8")
        OUT.parent.mkdir(parents=True, exist_ok=True)
        rc = subprocess.call(["node", "--disable-warning=ExperimentalWarning", str(work / "export.mjs"), str(OUT)])
    if rc == 0:
        print(f"wrote {OUT} ({OUT.stat().st_size} bytes)")
    return rc


if __name__ == "__main__":
    sys.exit(main())

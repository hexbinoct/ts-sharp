"""Compare what the API answers with what tsgo's answers, as text.

    dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -o bin
    python scripts/api_diff.py TSGO bin/tssharp [PROJECT_DIR]     # default: tests/fixtures/apidiff

Both servers get the same requests (over the asynchronous protocol): the whole project, every position and node of its
files, and then every request about a type, symbol or signature with everything seen until then. Ids of nodes, symbols and
files are opaque and differ between two servers, so each is replaced by the order in which it was first seen. The order
of auto-imports among completions is random in Go. What is behind the message of a panic (a stack) is left out.
"""
import base64
import collections
import json
import pathlib
import re
import subprocess
import sys

FIXTURE = pathlib.Path(__file__).resolve().parent.parent / "tests" / "fixtures" / "apidiff"

PROGRAM = """getSourceFileNames getConfigFileNames getSyntacticDiagnostics getBindDiagnostics getSemanticDiagnostics
    getSuggestionDiagnostics getDeclarationDiagnostics getProgramDiagnostics getGlobalDiagnostics
    getConfigFileParsingDiagnostics emitToString getAmbientModules getWellKnownSymbols getWellKnownSignatures getAnyType
    getStringType getNumberType getBigIntType getBooleanType getTrueType getFalseType getVoidType getUndefinedType
    getNullType getUnknownType getNeverType getESSymbolType getNonPrimitiveType getProgramStatistics""".split()
SYMBOL = """getTypeOfSymbol getDeclaredTypeOfSymbol getNonMissingTypeOfSymbol getAliasedSymbol getImmediateAliasedSymbol
    getTargetSymbol getMergedSymbol getRootSymbols getParentOfSymbol getMembersOfSymbol getExportsOfSymbol
    getExportsOfModule getFullyQualifiedName getJsDocTags getDocumentationComment isReadonlySymbol symbolToString
    symbolToEntityName symbolToExpression symbolToParameterDeclaration symbolToTypeParameterDeclarations getSymbolFlags
    getExportSymbolOfSymbol getParentOfSymbolForChecker getExportSymbolOfSymbolForChecker""".split()
TYPE = """getPropertiesOfType getApparentPropertiesOfType getIndexInfosOfType getBaseConstraintOfType getApparentType
    getReducedType getWidenedType getAwaitedType getBaseTypeOfLiteralType getNonNullableType getTypeArguments
    getSymbolOfType getAliasSymbolOfType getAliasTypeArgumentsOfType isArrayType isArrayLikeType typeToString
    typeToTypeNode getBaseTypes getTargetOfType getFreshTypeOfType getRegularTypeOfType getOriginOfType getTypesOfType
    getTypeParametersOfType getOuterTypeParametersOfType getLocalTypeParametersOfType getThisTypeOfType
    getObjectTypeOfType getIndexTypeOfType getCheckTypeOfType getExtendsTypeOfType getBaseTypeOfType getConstraintOfType
    getTypeParameterOfMappedType getConstraintTypeOfMappedType getNameTypeOfMappedType getTemplateTypeOfMappedType
    getRootOfConditionalType getTrueTypeOfConditionalType getFalseTypeOfConditionalType getConstraintOfTypeParameter
    getDefaultFromTypeParameter typeParameterToDeclaration""".split()
SIGNATURE = """getTypeParametersOfSignature getParametersOfSignature getThisParameterOfSignature getTargetOfSignature
    getReturnTypeOfSignature getRestTypeOfSignature getTypePredicateOfSignature signatureToString
    signatureToSignatureDeclaration getTypeArgumentsForResolvedSignature""".split()
NODE = """getSymbolAtLocation getTypeAtLocation getResolvedSignature getContextualType isContextSensitive
    getTypeFromTypeNode getTypeOfAssignmentPattern getShorthandAssignmentValueSymbol
    getPropertySymbolOfDestructuringAssignment getExportSpecifierLocalTargetSymbol getSymbolOfNode
    getSymbolOfDeclarationForChecker getSignatureFromDeclaration getConstantValue getJsxIntrinsicTagNamesAt
    isOptionalParameter isImplementationOfOverload""".split()


class Server:
    def __init__(self, binary, directory):
        self.process = subprocess.Popen([binary, "--api", "--async", "--cwd", directory], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        self.ids = {}

    def ask(self, method, params):
        body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": method, "params": params}).encode()
        self.process.stdin.write(b"Content-Length: %d\r\n\r\n" % len(body) + body)
        self.process.stdin.flush()
        length = 0
        while line := self.process.stdout.readline().strip():
            length = int(line.split(b":")[1])
        if length == 0:
            raise SystemExit(f"{self.process.args[0]} ended at {method} {json.dumps(params)[:300]}")
        return self.process.stdout.read(length).decode()

    def opaque(self, text):
        def tree(match):
            data = bytearray(base64.b64decode(match[1]))
            data[44:60] = bytes(16)  # the id and the lease of a source file
            # The name of a symbol such as [Symbol.iterator] has the id of a symbol in it.
            data = re.sub(rb"@2\d{14}", b"@" + b"0" * 15, bytes(data))
            return f'"data":"{data.hex()}"'

        text = re.sub(r'"data":"([^"]*)"', tree, text)
        text = re.sub(r"(panic: .*?)\\n(goroutine|   at ).*", r'\1"}}', text)
        text = re.sub(r"panic: (runtime error: invalid memory address or nil pointer dereference|Object reference not set to an instance of an object\.)", "panic: nil", text)
        text = text.replace("json: unable to unmarshal", "json: cannot unmarshal")  # Go chooses at random
        text = re.sub(r"\b28147497\d{7}\b", lambda m: self.ids.setdefault(m[0], f"symbol {len(self.ids)}"), text)
        return re.sub(r'(#|"(?:nodeId|file)":")(\d+)', lambda m: m[1] + self.ids.setdefault(m[2], f"file {len(self.ids)}"), text)


class Comparison:
    def __init__(self, binaries, directory):
        self.servers = [Server(b, directory) for b in binaries]
        self.asked, self.different, self.errors = collections.Counter(), collections.Counter(), 0
        # What both have named, with the name that each has for it.
        self.types, self.symbols, self.signatures = {}, {}, {}

    def ask(self, method, params, ours=None):
        """The two results. `ours` are the parameters for the second server, if ids are in them."""
        answers = [s.ask(method, p) for s, p in zip(self.servers, (params, ours or params))]
        results = [json.loads(a).get("result") for a in answers]
        self.asked[method] += 1
        self.errors += '"error":' in answers[0][:40]
        if method == "getCompletionsAtPosition":
            texts = [json.dumps([r and sorted(json.dumps(e) for e in r["entries"])]) for r in results]
        else:
            texts = [s.opaque(a) for s, a in zip(self.servers, answers)]
            self.collect(*results)
        if texts[0] != texts[1]:
            self.different[method] += 1
            if self.different[method] <= 2:
                at = next((i for i, (a, b) in enumerate(zip(*texts)) if a != b), min(map(len, texts)))
                print(f"{method} {json.dumps(params)[:300]}", *(f"  {n:5}{t[max(0, at - 120):at + 160]}" for n, t in zip(("tsgo", "ours"), texts)), sep="\n")
        return results

    def collect(self, a, b):
        if isinstance(a, list) and isinstance(b, list):
            for pair in zip(a, b):
                self.collect(*pair)
        elif isinstance(a, dict) and isinstance(b, dict):
            if "reference" in a and "reference" in b:
                self.symbols.setdefault(json.dumps(a["reference"]), (a["reference"], b["reference"]))
            elif "id" in a and "id" in b and "flags" in a:
                self.types.setdefault(a["id"], (a["id"], b["id"]))
            elif "id" in a and "id" in b and ("parameters" in a or "declaration" in a):
                self.signatures.setdefault(a["id"], (a["id"], b["id"]))
            for key in a.keys() & b.keys():
                self.collect(a[key], b[key])


def main():
    if len(sys.argv) not in (3, 4):
        raise SystemExit(__doc__)
    directory = pathlib.Path(sys.argv[3] if len(sys.argv) == 4 else FIXTURE).resolve()
    config = (directory / "tsconfig.json").as_posix()
    files = {f.as_posix(): f.read_text(encoding="utf-8") for f in sorted(directory.glob("*.ts*")) if f.suffix != ".json"}
    first, text = next(iter(files.items()))
    c = Comparison(sys.argv[1:3], directory.as_posix())
    ask = c.ask

    # Without a snapshot
    ask("initialize", None)
    ask("getDefaultFormatCodeSettings", None)
    ask("parseConfigFile", {"file": config})
    ask("readConfigFile", {"file": config})
    ask("parseCommandLine", {"commandLine": ["--strict", "--lib", "es5,dom", "--nope", "a.ts", "--module"]})
    for json_text in ('{"a":[1,2,{"b":null}],/*c*/"z":1.50,"A":"\\u2028",}', '{"a":'):
        ask("parseConfigFileTextToJson", {"fileName": "/t.json", "jsonText": json_text})
    for content in (
        {"compilerOptions": {"target": "es5", "lib": ["dom", "nope"], "paths": {"z/*": ["a"], "b": ["c"]}}, "files": ["a.ts"], "watchOptions": {"watchFile": "useFsEvents"}},
        {"extends": "./tsconfig.json", "include": ["*"], "references": [{"path": "x"}], "compileOnSave": 1}, [], None):
        ask("parseJsonConfigFileContent", {"json": content, "configDirectory": directory.as_posix()})
    ask("getEffectiveTypeRoots", {"compilerOptions": {}})
    ask("getTsBuildInfoEmitOutputFilePath", {"compilerOptions": {"incremental": True, "configFilePath": config}})
    for method in ("transpileModule", "transpileDeclaration"):
        for source in (*files.values(), 'let x: = 1; "\ud83d\ude00"'):
            ask(method, {"input": source, "options": {"compilerOptions": {"target": 1, "sourceMap": True}, "fileName": "q.tsx", "reportDiagnostics": True}})
    ask("createSourceFile", {"fileName": "/x.ts", "sourceText": text, "options": {"languageVersion": 99}})
    ask("createModuleResolver", {"compilerOptions": {"traceResolution": True}})
    for name in ("./a.js", "./zz", "node:fs", "./b"):
        ask("resolveModuleName", {"resolver": 1, "moduleName": name, "containingDirectory": directory.as_posix()})

    # The project
    snapshot = ask("createSnapshot", {"openProjects": [config]})[0]
    base = {"snapshot": snapshot["snapshot"], "project": snapshot["projects"][0]["handle"]}
    for method in PROGRAM:
        ask(method, base)
    for value in ("x", 'a"\u2028<>&\U0001f600'):
        ask("getStringLiteralType", {**base, "value": value})
    for value in (1, -0.0, 1.5e300, 1e21, 1e-7, "NaN", "-Infinity", 0.1):
        ask("getNumberLiteralType", {**base, "value": value})
    for value in ("0", "123"):
        ask("getBigIntLiteralType", {**base, "base10Value": value, "negative": value != "0"})
    for method in ("getJavaScriptEmit", "getDeclarationEmit"):
        ask(method, {**base, "files": list(files)})

    # Files and positions
    file_ids = {}
    for file, text in files.items():
        in_file = {**base, "file": file}
        ask("getSourceFile", in_file)
        ask("getSourceFileMetadata", in_file)
        ask("getDefaultProjectForFile", {"snapshot": base["snapshot"], "file": file})
        file_ids[file] = [s["reference"]["file"]["nodeId"] for s in ask("getSymbolOfSourceFile", in_file)]
        for method in ("getSyntacticDiagnostics", "getSemanticDiagnostics", "getSuggestionDiagnostics", "getDeclarationDiagnostics"):
            ask(method, in_file)
        for position in range(len(text.encode("utf-16-le")) // 2):
            ask("getSymbolAtPosition", {**in_file, "position": position})
            ask("getTypeAtPosition", {**in_file, "position": position})
            if position % 11 == 0:
                ask("getSymbolsInScope", {**in_file, "position": position, "meaning": 0x7FFFFFF if position % 2 else 788968})
                ask("resolveName", {**in_file, "position": position, "name": "T", "meaning": 0x7FFFFFF})

    # Nodes
    for file, ids in file_ids.items():
        for index in range(700):
            handles = [f"{index}.#{i}" for i in ids]

            def at_node(method, key="location", **more):
                ask(method, *({**base, key: handle, **more} for handle in handles))

            for method in NODE:
                at_node(method)
            at_node("getContextualTypeForArgument", index=0)
            at_node("isValidPropertyAccess", propertyName="q")
            at_node("getResolvedModuleFromModuleSpecifier", "moduleSpecifier")
            at_node("getModeForUsageLocation", "usage", file=file)
            at_node("getReferencedSymbolsForNode", "node", position=0)
            at_node("getSignatureUsages", "signatureDecl")

    # What was found
    def about(key, found, method, **more):
        for pair in list(found.values())[:300]:
            ask(method, *({**base, key: one, **more} for one in pair))

    for _ in range(2):
        for method in SYMBOL:
            about("symbol", c.symbols, method)
        about("symbol", c.symbols, "getReferencesToSymbolInFile", file=first)
        about("symbol", c.symbols, "getMemberInModuleExports", name="A")
        for method in TYPE:
            about("type", c.types, method)
        for kind in (0, 1):
            about("type", c.types, "getSignaturesOfType", kind=kind)
        about("type", c.types, "getNullableType", flags=4)
        about("type", c.types, "getPropertyOfType", name="q")
        about("type", c.types, "getTypeOfPropertyOfType", name="a")
        about("type", c.types, "getIndexInfoOfType", kind=0)
        for method in SIGNATURE:
            about("signature", c.signatures, method)
        about("signature", c.signatures, "getParameterType", index=0)
        about("signature", c.signatures, "getTypeParameterAtPosition", index=0)
    types = list(c.types.values())
    for one, other in zip(types, types[1:]):
        ask("isTypeAssignableTo", *({**base, "source": s, "target": t} for s, t in zip(one, other)))
        ask("indexInfoToIndexSignatureDeclaration", *({**base, "keyType": s, "valueType": t} for s, t in zip(one, other)))

    # Last, because the random order in which Go visits its map for auto-imports gives ids to symbols
    for file, text in files.items():
        for position in range(0, len(text.encode("utf-16-le")) // 2, 7):
            ask("getCompletionsAtPosition", {**base, "file": file, "position": position})
    ask("updateSnapshot", {"snapshot": base["snapshot"], "changes": {"fileNotifications": {"changed": [first]}}})
    ask("release", {"snapshot": base["snapshot"]})
    ask("getSourceFileNames", base)
    for server in c.servers:
        server.process.stdin.close()
        server.process.wait(10)

    print(f"{sum(c.asked.values())} requests of {len(c.asked)} kinds ({c.errors} answered with an error): {sum(c.different.values())} different {dict(c.different) or ''}")
    print(f"{len(c.types)} types, {len(c.symbols)} symbols, {len(c.signatures)} signatures")
    return 1 if c.different else 0


if __name__ == "__main__":
    sys.exit(main())

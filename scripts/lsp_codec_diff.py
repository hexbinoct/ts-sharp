"""Compare the LSP codec with Go's: decode and encode generated JSON with both, and compare the result or the error.

The samples come from the meta-model (tools/TsSharp.Generators/LsProto/lspModel.json): for every structure all optional
properties and none, each one alone, null, missing, repeated and of every wrong kind; for every union all arms; then
odd strings, numbers, URIs and messages; then random damage to all of these.

    python scripts/build_lsp_oracle.py
    dotnet build tools/lspcodec -c Release
    python scripts/lsp_codec_diff.py [--fuzz N] [--seed N] [--show N] [--only TYPE] [--codec PATH]
    python scripts/lsp_codec_diff.py --golden 12 --fuzz 12000      # the samples of the unit tests

Error messages are compared too, with Go's random "cannot"/"unable to" made one.
"""
import argparse
import base64
import collections
import gzip
import json
import pathlib
import random
import re
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from tsref import REPO  # noqa: E402

MODEL = json.loads((REPO / "tools" / "TsSharp.Generators" / "LsProto" / "lspModel.json").read_text(encoding="utf-8"))
STRUCTURES = {s["name"]: s for s in MODEL["structures"]}
UNIONS = {u["name"]: u for u in MODEL["unions"]}
ENUMS = {e["name"]: e for e in MODEL["enumerations"]}
LITERALS = {x["name"]: x["value"] for x in MODEL["literals"]}
ALIASES = {a["name"]: a["go"] for a in MODEL["aliases"]}
OPTIONS = {r["method"]: r["options"] for r in MODEL["registrations"]}
GOLDEN = REPO / "tests" / "TsSharp.Tests" / "Lsp" / "LsProto" / "Oracle" / "lsproto-oracle.json.gz"
WRONG = ['""', '"text"', "0", "-1", "1.5", "1e3", "2147483648", "4294967296", "true", "false", "null", "{}", "[]", '[null]', '{"a":1}', '["x"]', "[[]]", "1e400", "[1e400]"]


class Raw(str):
    """JSON text as it is."""


class Object(list):
    """Pairs of a name and a value, in order; names may repeat."""


def text(value) -> str:
    if isinstance(value, Raw):
        return str(value)
    if isinstance(value, Object):
        return "{" + ",".join((n if isinstance(n, Raw) else json.dumps(n)) + ":" + text(v) for n, v in value) + "}"
    if isinstance(value, list):
        return "[" + ",".join(map(text, value)) + "]"
    return json.dumps(value)


def value(go: str, full: int, rnd: random.Random):
    """A valid value; objects have their optional properties up to a depth of `full`."""
    go = ALIASES.get(go.lstrip("*"), go.lstrip("*"))
    if go.startswith("[]"):
        return [value(go[2:], full, rnd) for _ in range(rnd.randrange(3) if full else 1)]
    if go.startswith("map["):
        key, item = go[4:].split("]", 1)
        return Object([("file:///a.ts" if "Uri" in key else "key", value(item, full, rnd))])
    if go in LITERALS:
        return LITERALS[go]
    if go in ENUMS:
        return rnd.choice(ENUMS[go]["values"])["value"]
    if go in UNIONS:
        union = UNIONS[go]
        if union.get("nullable") and rnd.random() < 0.1 or not union["arms"]:
            return None
        return value(rnd.choice(union["arms"])["go"], full, rnd)
    if go == "Registration":
        method = rnd.choice(sorted(OPTIONS))
        return Object([("id", "1"), ("method", method), ("registerOptions", value(OPTIONS[method], full, rnd))])
    if go in STRUCTURES:
        return structure(STRUCTURES[go], full, rnd, lambda p: full > 0)
    return {
        "string": lambda: rnd.choice(["", "text", "é€😀", 'a"\\\n\u0001<&>\u2028']),
        "bool": lambda: rnd.random() < 0.5,
        "int32": lambda: rnd.choice([0, 1, -5, 2147483647, -2147483648]),
        "uint32": lambda: rnd.choice([0, 1, 7, 4294967295]),
        "float64": lambda: rnd.choice([0, 0.5, 1]),
        "any": lambda: rnd.choice([None, True, 1, 1.5, "x", [], [1, "a"], Object([("k", 1)])]),
        "URI": lambda: "https://example.com/a?b=c#d",
        "DocumentUri": lambda: rnd.choice(["file:///a/b.ts", "untitled:Untitled-1", "file:///c%3A/x%20y.ts"]),
        "[2]uint32": lambda: [1, 2],
        "struct{}": lambda: Object(),
        "Null": lambda: None,
        "LspAnyArray": lambda: [],
        "NoParams": lambda: Object(),
    }[go]()


def structure(s: dict, full: int, rnd: random.Random, wanted) -> Object:
    return Object([(p["name"], value(p["go"], full - 1, rnd)) for p in s["properties"] if is_required(p) or wanted(p)])


def is_required(p: dict) -> bool:
    return not p.get("optional")


def replaced(o: Object, name: str, new) -> Object:
    return Object([(n, new if n == name else v) for n, v in o])


def of_structure(s: dict, rnd: random.Random):
    if s["name"] == "Registration":
        for method in [*OPTIONS, "unknown", ""]:
            options = value(OPTIONS.get(method, "any"), 2, rnd)
            o = Object([("id", "1"), ("method", method), ("registerOptions", options)])
            yield o
            yield Object(reversed(o))
            for i in range(3):
                yield Object(o[:i] + o[i + 1:])
                for wrong in WRONG:
                    yield replaced(o, o[i][0], Raw(wrong))
            if isinstance(options, Object) and options:
                name = options[0][0]
                yield replaced(o, "registerOptions", replaced(options, name, Raw("0.5")))
                yield replaced(o, "registerOptions", Object([*options, options[0]]))
        yield from map(Raw, WRONG)
        return
    minimal = structure(s, 0, rnd, lambda p: False)
    yield minimal
    for depth in (1, 1, 2, 3, 4):
        yield structure(s, depth, rnd, lambda p: True)
    yield structure(s, 3, rnd, lambda p: rnd.random() < 0.5)
    everything = structure(s, 1, rnd, lambda p: True)
    yield Object(reversed(everything))
    yield Object([("unknown", Object([("a", [1, None])])), *everything, ("\u00e9", 1)])
    yield Object([*everything, ("unknown", 1), ("unknown", 2)])
    yield Object([(Raw('"\\u%04x%s"' % (ord(n[0]), n[1:])), v) for n, v in everything])
    yield Object([*everything, *((Raw('"\\u%04x%s"' % (ord(n[0]), n[1:])), v) for n, v in everything[:1])])
    yield Raw(text(everything).replace(",", " , ").replace(":", "\t:\n") + "\r\n")
    yield Raw(text(everything)[:-1] + ",}")
    yield Raw(text(everything)[:-1])
    yield Raw(text(everything) + ",")
    for p in s["properties"]:
        name = p["name"]
        if not is_required(p):
            yield structure(s, 1, rnd, lambda q: q is p)
        yield Object([(n, v) for n, v in everything if n != name])
        yield Object([*everything, (name, value(p["go"], 0, rnd))])
        for wrong in WRONG:
            yield replaced(everything, name, Raw(wrong))
        inner = dict(everything)[name]
        if isinstance(inner, Object):  # an error one level down
            for n, _ in inner:
                yield replaced(everything, name, replaced(inner, n, Raw("null")))
                yield replaced(everything, name, replaced(inner, n, Raw("[1,]")))
                yield replaced(everything, name, Object([(m, v) for m, v in inner if m != n]))
        elif isinstance(inner, list):
            yield replaced(everything, name, [*inner, Raw("1.5"), Raw("null")])
            yield replaced(everything, name, Raw(text(inner)[:-1] + ",]"))
    yield from map(Raw, WRONG)


def of_union(u: dict, rnd: random.Random):
    for arm in u["arms"]:
        for depth in (0, 1, 2, 3):
            v = value(arm["go"], depth, rnd)
            yield v
            if isinstance(v, Object):
                yield Object(reversed(v))
                yield Object([("unknown", Object([("x", 1)])), *v])
                yield Object([("unknown", 1), ("unknown", 1), *v])
                for i, (n, _) in enumerate(v):
                    yield Object(v[:i] + v[i + 1:])
                    yield Object([*v, v[i]])
                    for wrong in WRONG:
                        yield replaced(v, n, Raw(wrong))
                yield Raw(text(v)[:-1] + ",}")
                yield Raw(text(v)[:-1])
                yield [v]
            elif isinstance(v, list):
                yield [*v, None]
                yield [*v, Raw("1.5")]
                yield [*v, *v, *v]
    yield from map(Raw, WRONG)


STRINGS = [
    '"\\u003c\\u0041\\n\\r\\t\\b\\f\\/\\"\\\\"', '"\\ud83d\\ude00"', '"\\ud83d"', '"\\ud83dx"', '"\\ude00"', '"\\ud83d\\u0041"', '"\\u12"', '"\\u12g4"', '"\\x"', '"\\"', '"\\u"',
    '"a\nb"', '"a\tb"', '"\x7f\u0080\u2028\u2029\ufffd\uffff"', '"\\u0000\\u001f"', '"abc', '"', '"' + "x" * 200 + '"', '"0123456789abcdef\\n0123456789abcdef\u00e9"', "'a'", '"a" ', ' "a"', '"a""b"',
    '"\\ud83d\\ud', '"\\ud83d\\u', '"\\ud83d\\', '"\\ud83d\\ude0', '"\\ud83d\\ude0g"', '"\\ud83d\\n"', '"\\u00g',
]
BYTES = [b'"\xff"', b'"a\xc3"', b'"\xed\xa0\x80"', b'"\xf0\x9f\x98"', b'"\xf0\x9f\x98', b"\xff", b'\xef\xbb\xbf"a"', b'{"\xff":1}', b'{"a":"\xff"}', b"\xe2\x82", b"\x00", b'"\x00"']
NUMBERS = [
    "0", "-0", "0.0", "1.0", "-1", "00", "01", "1.", ".5", "+1", "1e", "1e+", "1e5", "1E-5", "1e400", "-1e400", "1e-400", "123456789012345678901234567890", "0.1", "1e21", "1e20", "123456.789e3",
    "4294967295", "4294967296", "18446744073709551616", "2147483647", "2147483648", "-2147483648", "-2147483649", "-", "-a", "1a", "0x1", "NaN", "5e-324", "1.7976931348623157e308", "0.000001", "0.0000001", "1" * 120,
    "100.5", "1 2", "12.5e-3", "9007199254740993",
]
URIS = [
    "file:///a/b.ts", "file:///c:/a.ts", "file:///c%3A/a.ts", "file:///C%3a/a%20b.ts", "file:///a b.ts", "file:///\u00e9.ts", "file:///%C3%A9.ts", "file:///%FF.ts", "file:///%", "file:///%2", "file:///%zz", "file:///a%2Fb",
    "file:////a", "file:///%2Fa", "file://server/share/a.ts", "file://server", "file://", "file:", "file:a", "file:/a", "file:a%20b", "file:a%zz", "file:a?b#c", "file:?x", "/a/b.ts", "a/b.ts", "a:b", ":a", "", "*", "//host/a", "///a",
    "FILE:///a", "FiLe:///A%20", "http://user:pa%20ss@host:80/p?q=1#f%20g", "http://host:8x/", "http://[::1]:80/a", "http://[::1/a", "http://[::1%25en0]/", "http://[1::2::3]/", "http://[::ffff:1.2.3.4]/", "http://[abc]/", "http://a b/",
    "http://a%20b/", "http://h\u00e9/", "untitled:Untitled-1", "untitled:a b", "vscode-notebook-cell:/a/b.ipynb#W0sZmlsZQ%3D%3D", "git:/a/b.ts?%7B%22path%22%3A1%7D", "zip://a/b?c#d", "file:///a?b", "file:///a#b", "file:///a?", "file:///a#",
    "file:///a#%zz", "file:///a?%zz", "file:///a[b]!$&'()*+,;=:@", "file:///a|b", "file:///a\\b", 'file:///a"b', "file:///<a>", "file:///a^`{}", "file:///a%5Bb%5D", "file:///%41", "file:///a\u0001", "file:///a\u007f", "file:///a%00", "file:///./../a",
    "file://user@host/a", "file://user:pw@host/a", "file://a%41/b", "file://a%25/b", "^/^/x", "1a:b", "a+b.c-d:e", "a_b:c", "file://localhost/a", "file://%zz/a", "bundled:///libs/lib.d.ts", "file:///a%252Fb", "file:%2F%2Fa", "file:%2Fa",
    "untitled://auth/a%2Fb?q#f", "untitled://auth", "untitled://auth?q", "untitled:?q", "untitled://ts-nul-authority/x", "x://a//b", "x:a/../b", "x:/a/./b", "x:%2e%2e/a", "x:a~b%7Ec", "x://A%20/B%41?C%41",
]


def others(rnd: random.Random):
    """Samples that are not made for one type of the model."""
    for s in STRINGS:
        for kind in ("any", "SemanticTokenType", "DocumentUri", "StringOrMarkupContent", "Hover", "message", "Command"):
            yield kind, s.encode("utf-8", "surrogatepass")
        for form in ('{"title":%s,"command":""}', '{"title":"","command":"","arguments":[%s]}', '{"title":"","command":"","x":%s}', '{"title":"","command":"",%s:1}', '{"x":{%s:1}}', '{"x":{"y":[1,%s]}}'):
            yield "Command", (form % s).encode("utf-8")
            yield "MarkupContentOrStringOrMarkedStringWithLanguageOrMarkedStrings", (form % s).encode("utf-8")
    for b in BYTES:
        for kind in ("any", "SemanticTokenType", "DocumentUri", "StringOrMarkupContent", "message", "Command", "TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile"):
            yield kind, b
    for n in NUMBERS:
        for form in ("%s", "[%s]", '{"a":%s}'):
            yield "any", (form % n).encode()
        yield "Position", f'{{"line":{n},"character":0}}'.encode()
        yield "Color", f'{{"red":{n},"green":0,"blue":0,"alpha":1}}'.encode()
        yield "IntegerOrString", n.encode()
        yield "Range", f'{{"start":{{"line":0,"character":{n}}},"end":{{"line":1,"character":0}}}}'.encode()
        yield "message", f'{{"id":{n},"method":"a"}}'.encode()
        yield "message", f'{{"id":1,"error":{{"code":{n},"message":""}}}}'.encode()
    for u in URIS:
        yield "DocumentUri", json.dumps(u).encode()
        yield "URI", json.dumps(u, ensure_ascii=False).encode("utf-8", "surrogatepass")
        yield "TextDocumentIdentifier", text(Object([("uri", u)])).encode()
        yield "WorkspaceEdit", text(Object([("changes", Object([(u, [])]))])).encode()
        yield "dynamicUri", json.dumps(u).encode()
        yield "fileName", u.encode("utf-8", "surrogatepass")
    yield "WorkspaceEdit", b'{"changes":{"file:///a":[],"file:///b":[],"file:/a":[]}}'
    yield "WorkspaceEdit", b'{"changes":{"file:///a":[],"file:///a":[]}}'
    for depth in (9, 100, 999):
        yield "any", b"[" * depth + b"]" * depth
        yield "any", b'{"a":' * depth + b"1" + b"}" * depth
        yield "any", b"[" * depth
    for depth in (9998, 9999, 10000, 10001):
        yield "Command", b'{"title":"","command":"","x":' + b"[" * depth + b"]" * depth + b"}"
        yield "Command", b'{"title":"","command":"","x":' + b'{"a":' * depth + b"1" + b"}" * depth + b"}"
    for name in ("a" * 60, "a/b~c", "a\"b", "x" * 130, "\u00e9" * 40):
        yield "any", text(Object([(name, Raw("tru"))])).encode()
        yield "any", text(Object([("p" * 30, Object([(name, Object([("q" * 30, Raw("nul "))]))]))])).encode()
        yield "any", text(Object([("p" * 30, [Object([(name, Object([("q" * 30, [1, 2, Raw(".")])]))])])])).encode()
    messages = [
        '{"jsonrpc":"2.0","id":1,"method":"a","params":{}}', '{"id":1}', '{"id":null,"method":"a","params":null}', '{"id":1.5,"method":"a"}', '{"id":true}', '{"id":[1]}', '{"jsonrpc":"1.0"}', '{"jsonrpc":2.0}', '{"jsonrpc":null}',
        '{"id":"","error":{"code":1,"message":"m","data":{"a":1}}}', '{"id":"x","error":null}', '{"id":1,"error":[]}', '{"id":1,"error":{"code":"x"}}', '{"id":1,"error":{"message":1}}', '{"method":3}', '{"method":null}', '{"id":1,"id":2}',
        '{"id":1,"result":null}', '{"id":1,"result":[1, 2, "\\u0061"]}', '{"params":{"a":1,"a":2}}', '{"x\\u0061":1,"m\\u0065thod":"q"}', "", " ", "{", "{}", "{} x", "[]", "null", '"a"', "1", "true", '{"error":{"code":1,"message":"m","x":2}}',
        '{"method":"a","params":[ 1 , { "b" : "\\/" } ]}', '{"id":"12","method":"a"}', '{"id":1,"error":{"code":1.5}}', '{"id":1,"error":{"data":1e400}}', '{"id":1,"error":{"data":{"b":[1e400]}}}',
    ]
    for m in messages:
        yield "message", m.encode()
    yield "noparams", b""


def damaged(sample: bytes, rnd: random.Random) -> bytes:
    data = bytearray(sample)
    for _ in range(rnd.choice([1, 1, 1, 2, 3])):
        i = rnd.randrange(len(data) + 1)
        action = rnd.randrange(5)
        if action == 0:
            del data[i:i + 1]
        elif action == 1:
            data[i:i] = rnd.choice([b",", b":", b'"', b"{", b"}", b"[", b"]", b" ", b"0", b"-", b"e", b".", b"null", b"\\", b"\\u", b"\xc3", b"/", b"t"])
        elif action == 2:
            data[i:i + 1] = rnd.choice([b",", b":", b'"', b"{", b"}", b"[", b"]", b" ", b"1", b"n", b"\\", b"\x01"])
        elif action == 3:
            del data[i:]
        else:
            j = min(len(data), i + rnd.randrange(12))
            data[j:j] = data[i:j]
    return bytes(data)


def samples(fuzz: int, seed: int):
    rnd = random.Random(seed)
    result = []
    for s in MODEL["structures"]:
        result += [(s["name"], text(v).encode()) for v in of_structure(s, rnd)]
    for u in MODEL["unions"]:
        result += [(u["name"], text(v).encode()) for v in of_union(u, rnd)]
    for m in MODEL["requests"] + MODEL["notifications"]:
        for kind in ("params", "result"):
            if kind in m:
                for depth in (0, 1, 3):
                    result.append((f"{kind}:{m['method']}", text(value(m[kind], depth, rnd)).encode()))
                result += [(f"{kind}:{m['method']}", w.encode()) for w in [*WRONG, "", " {}"]]
    for _ in range(300):
        result.append(("resolved", text(value("ClientCapabilities", rnd.randrange(1, 6), rnd)).encode()))
    result += others(rnd)
    result = list(dict.fromkeys(result))
    result += [(kind, damaged(data, rnd)) for kind, data in (rnd.choice(result) for _ in range(fuzz)) if kind != "noparams"]
    return result


def run(command: list, lines: str) -> list:
    done = subprocess.run(command, input=lines.encode(), stdout=subprocess.PIPE, check=True)
    result = []
    for line in done.stdout.decode().splitlines():
        status, _, payload = line.partition("\t")
        result.append((status, base64.b64decode(payload).decode("utf-8", "replace")))
    return result


def explained(kind: str, data: bytes, go: tuple, cs: tuple) -> str | None:
    """The differences that are meant to be. They are counted on their own."""
    if go == cs:
        return None
    if kind == "dynamicUri" and go[1].startswith("runtime error: slice bounds"):
        return "explained: Go panics on a URI of another scheme without a path, ours is no dynamic file name"
    if go[0] != "ok" or cs[0] != "ok":
        return None
    if kind == "fileName":
        try:
            data.decode()
        except UnicodeDecodeError:
            return "explained: a file name that is not UTF-8, which a C# string cannot hold"
        return None
    try:
        if json.loads(go[1]) == json.loads(cs[1]) and len(go[1]) == len(cs[1]):
            return "explained: order of a map, random in Go (the oracle sorts), that of the input in ours"
    except ValueError:
        pass
    return None


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--fuzz", type=int, default=100000)
    ap.add_argument("--seed", type=int, default=1)
    ap.add_argument("--show", type=int, default=20)
    ap.add_argument("--only")
    ap.add_argument("--codec", default=str(REPO / "artifacts" / "bin" / "lspcodec" / "release" / "lspcodec"), help="another build, such as a NativeAOT one")
    ap.add_argument("--golden", type=int, metavar="N", help="write every Nth sample with Go's answer for the unit tests")
    args = ap.parse_args()
    work = [s for s in samples(args.fuzz, args.seed) if not args.only or s[0] == args.only]
    lines = "".join(f"{kind}\t{base64.b64encode(data).decode()}\n" for kind, data in work)
    go = run([str(REPO / "artifacts" / "oracle" / "tssharp-lsporacle")], lines)
    if args.golden:
        cases = [
            [kind, data.decode("latin-1"), status == "ok", re.sub(r"unable to unmarshal", "cannot unmarshal", answer)]
            for (kind, data), (status, answer) in list(zip(work, go))[::args.golden]
            if len(data) < 5000 and not answer.startswith("runtime error")
        ]
        GOLDEN.parent.mkdir(exist_ok=True)
        GOLDEN.write_bytes(gzip.compress(json.dumps(cases, separators=(",", ":")).encode(), 9, mtime=0))
        print(f"{len(cases)} samples, {GOLDEN.stat().st_size} bytes: {GOLDEN}")
        return 0
    cs = run([args.codec], lines)
    assert len(go) == len(cs) == len(work), (len(go), len(cs), len(work))
    counts = collections.Counter()
    different = []
    for (kind, data), expected, actual in zip(work, go, cs):
        expected = (expected[0], re.sub(r"unable to (un)?marshal", r"cannot \1marshal", expected[1])) if expected[0] == "err" else expected
        same = expected == actual
        outcome = explained(kind, data, expected, actual) or ("same" if same else "accept/reject" if expected[0] != actual[0] else "error text" if expected[0] == "err" else "output")
        same = same or outcome.startswith("explained")
        counts[expected[0], outcome] += 1
        if not same:
            different.append((outcome, kind, data, expected, actual))
    for (status, outcome), n in sorted(counts.items()):
        print(f"{status:4} {outcome:14} {n:8}")
    seen = collections.Counter()
    for outcome, kind, data, expected, actual in sorted(different, key=lambda d: (d[0] == "error text", len(d[2]))):
        shape = (outcome, re.sub(r'"[^"]*"|\d+|\w*lsproto\.\w+', "_", expected[1])[:60])
        seen[shape] += 1
        if seen[shape] <= 2 and args.show > 0:
            args.show -= 1
            print(f"\n[{outcome}] {kind} {data[:300]!r}\n  Go {expected[0]:3} {expected[1][:400]!r}\n  C# {actual[0]:3} {actual[1][:400]!r}")
    return 1 if different else 0


if __name__ == "__main__":
    sys.exit(main())

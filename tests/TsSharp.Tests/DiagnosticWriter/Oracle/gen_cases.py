"""Generate the input cases for the diagnosticwriter oracle (see regenerate.py).

All positions are UTF-16 offsets into the file text (into the original text for external diagnostics); the Go
program converts them to UTF-8 byte offsets so that both sides describe the same characters.

Diagnostic spec ("D"):
  file      index into the case's files, or -1 for no file (pos/end are then used verbatim)
  pos, end  UTF-16 offsets
  category  error | warning | suggestion | message
  code      int
  key+args  a real diagnostic message (NewDiagnosticFromSerialized), or
  text      an ad-hoc message (NewDiagnosticFromText), or
  source    with text: an external diagnostic (NewExternalDiagnostic)
  chain     [D]  message chain (SetMessageChain)
  related   [D]  related information (SetRelatedInfo)
File spec: name, text, optional contentMapper / originalText / canonical (index of an earlier file).

Usage: python gen_cases.py OUT.json
"""
import json
import sys

CANNOT_FIND = ("Cannot_find_name_0_2304", 2304)
NOT_ASSIGNABLE = ("Type_0_is_not_assignable_to_type_1_2322", 2322)
NO_PROP = ("Property_0_does_not_exist_on_type_1_2339", 2339)
DECLARED_HERE = ("_0_is_declared_here_2728", 2728)
BINARY = ("File_appears_to_be_binary_1490", 1490)


def d(file, pos, end, msg=CANNOT_FIND, args=("x",), category="error", chain=None, related=None):
    key, code = msg
    r = {"file": file, "pos": pos, "end": end, "category": category, "code": code, "key": key, "args": list(args)}
    if chain:
        r["chain"] = chain
    if related:
        r["related"] = related
    return r


def adhoc(file, pos, end, text, code=9999, category="error", chain=None, related=None):
    r = {"file": file, "pos": pos, "end": end, "category": category, "code": code, "text": text}
    if chain:
        r["chain"] = chain
    if related:
        r["related"] = related
    return r


def external(file, pos, end, source, text, code=1, category="error"):
    return {"file": file, "pos": pos, "end": end, "category": category, "code": code, "source": source, "text": text}


def chainmsg(msg, args, chain=None):
    return d(-1, -1, -1, msg, args, "message", chain=chain)


def f(name, text, **extra):
    r = {"name": name, "text": text}
    r.update(extra)
    return r


def opts(cwd="/src", case_sensitive=True, nl="\n"):
    return {"cwd": cwd, "caseSensitive": case_sensitive, "newLine": nl}


def numbered(n, prefix="line"):
    return "".join(f"{prefix} {i + 1}: value_{i + 1};\n" for i in range(n))


def pos_of(text, needle, nth=0):
    i = -1
    for _ in range(nth + 1):
        i = text.index(needle, i + 1)
    return i


def utf16_index(text, needle):
    """Index of needle in UTF-16 units (Python indexes code points)."""
    i = text.index(needle)
    return len(text[:i].encode("utf-16-le")) // 2


def utf16_len(s):
    return len(s.encode("utf-16-le")) // 2


def cases():
    out = []

    def add(name, files, diags, o=None):
        out.append({"name": name, "files": files, "diags": diags, "opts": o or opts()})

    simple = "let x: number = 'hello';\nconsole.log(y);\n"
    add("single-line", [f("/src/a.ts", simple)], [d(0, 4, 5)])
    add("single-line-crlf-newline", [f("/src/a.ts", simple)], [d(0, 4, 5)], opts(nl="\r\n"))
    add("second-line", [f("/src/a.ts", simple)], [d(0, pos_of(simple, "y)"), pos_of(simple, "y)") + 1, args=("y",))])
    add("zero-length-middle", [f("/src/a.ts", simple)], [d(0, 7, 7)])
    add("zero-length-at-eof", [f("/src/a.ts", simple)], [d(0, len(simple), len(simple))])
    noeol = "let a = 1;\nlet b = c"
    add("at-eof-no-trailing-newline", [f("/src/a.ts", noeol)], [d(0, len(noeol) - 1, len(noeol), args=("c",)), d(0, len(noeol), len(noeol))])
    add("whole-line-to-eof", [f("/src/a.ts", noeol)], [d(0, 11, len(noeol))])
    add("empty-file", [f("/src/empty.ts", "")], [d(0, 0, 0)])
    add("end-at-next-line-start", [f("/src/a.ts", simple)], [d(0, 4, simple.index("\n") + 1)])

    three = "function f() {\n  return 1 +\n    2;\n}\n"
    add("multi-line-3", [f("/src/a.ts", three)], [d(0, pos_of(three, "return"), pos_of(three, "2;") + 1, NOT_ASSIGNABLE, ("number", "string"))])
    for span in (4, 5, 6, 8, 12):
        text = numbered(span + 3)
        start = pos_of(text, "value_2")
        end = pos_of(text, f"value_{span + 2};") + 3
        add(f"multi-line-span-{span + 1}", [f("/src/m.ts", text)], [d(0, start, end)])
    big = numbered(1010)
    add("gutter-width-3-ellipsis", [f("/src/big.ts", big)], [d(0, pos_of(big, "value_98;"), pos_of(big, "value_104;") + 4)])
    add("gutter-width-4-ellipsis", [f("/src/big.ts", big)], [d(0, pos_of(big, "value_997;"), pos_of(big, "value_1003;") + 4)])
    add("gutter-width-2-to-3", [f("/src/big.ts", big)], [d(0, pos_of(big, "value_99;"), pos_of(big, "value_100;") + 2)])
    add("gutter-width-4-single", [f("/src/big.ts", big)], [d(0, pos_of(big, "value_1005;"), pos_of(big, "value_1005;") + 9)])

    crlf = "let a = 1;\r\nlet b = q;\r\nlet c = 3;\r\n"
    add("crlf-single", [f("/src/c.ts", crlf)], [d(0, pos_of(crlf, "q"), pos_of(crlf, "q") + 1, args=("q",))])
    add("crlf-multi", [f("/src/c.ts", crlf)], [d(0, pos_of(crlf, "b"), pos_of(crlf, "c =") + 1)])
    add("crlf-multi-crlf-newline", [f("/src/c.ts", crlf)], [d(0, pos_of(crlf, "b"), pos_of(crlf, "c =") + 1)], opts(nl="\r\n"))
    cr = "let a = 1;\rlet b = q;\rlet c = 3;"
    add("cr-only", [f("/src/c.ts", cr)], [d(0, pos_of(cr, "q"), pos_of(cr, "q") + 1, args=("q",))])
    lsps = "let a = 1;\u2028let b = q;\u2029let c = 3;"
    add("ls-ps-separators", [f("/src/c.ts", lsps)], [d(0, pos_of(lsps, "q"), pos_of(lsps, "c =") + 1)])

    tabs = "\tif (x) {\n\t\treturn\ty;\n\t}\n"
    add("tabs-single", [f("/src/t.ts", tabs)], [d(0, pos_of(tabs, "y"), pos_of(tabs, "y") + 1, args=("y",))])
    add("tabs-multi", [f("/src/t.ts", tabs)], [d(0, pos_of(tabs, "x"), pos_of(tabs, "}") + 1)])

    trailing = "let a = 1; \t\u00a0\u3000\nlet b = 2;\u2000\u205f \u000b\u000c\nlet c = 3;\u0085\u1680\u202f\nlet d = 4;\u200a\u2001x \u00a0\n"
    add("trailing-whitespace-single", [f("/src/w.ts", trailing)], [d(0, 4, 5)])
    add("trailing-whitespace-multi", [f("/src/w.ts", trailing)], [d(0, 4, pos_of(trailing, "d =") + 1)])
    add("trailing-whitespace-each-line", [f("/src/w.ts", trailing)], [d(0, pos_of(trailing, "b"), pos_of(trailing, "b") + 1), d(0, pos_of(trailing, "c ="), pos_of(trailing, "c =") + 1), d(0, pos_of(trailing, "d ="), pos_of(trailing, "x ") + 1)])
    # Start in trailing whitespace of a multi-line span: Go panics (strings: negative Repeat count).
    add("panic-start-in-trailing-whitespace", [f("/src/w.ts", trailing)], [d(0, pos_of(trailing, "\u3000"), pos_of(trailing, "b =") + 1)])
    add("crlf-start-at-lf-panics", [f("/src/c.ts", crlf)], [d(0, pos_of(crlf, "\n"), pos_of(crlf, "b") + 1)])
    add("crlf-start-at-cr", [f("/src/c.ts", crlf)], [d(0, pos_of(crlf, "\r"), pos_of(crlf, "b") + 1)])

    uni = "const \u00f1 = '\u65e5\u672c\u8a9e'; // \U0001F600 emoji z\nlet \U0001D49C\U0001D49C = \u00e9t\u00e9 + w;\n"
    zpos = utf16_index(uni, "z\n")
    add("non-ascii-bmp", [f("/src/u.ts", uni)], [d(0, utf16_index(uni, "'\u65e5"), utf16_index(uni, "';") + 1, NOT_ASSIGNABLE, ("string", "number"))])
    add("non-ascii-after-surrogate-pair", [f("/src/u.ts", uni)], [d(0, zpos, zpos + 1, args=("z",))])
    add("surrogate-pair-squiggle", [f("/src/u.ts", uni)], [d(0, utf16_index(uni, "\U0001F600"), utf16_index(uni, "\U0001F600") + 2)])
    add("non-ascii-multi-line", [f("/src/u.ts", uni)], [d(0, utf16_index(uni, "\U0001F600"), utf16_index(uni, "w;") + 1)])
    add("non-ascii-file-name", [f("/src/\u00fcber/\u65e5\u672c.ts", simple)], [d(0, 4, 5)])

    chain = [chainmsg(NOT_ASSIGNABLE, ("{ a: number; }", "{ a: string; }"), [
        chainmsg(("Types_of_property_0_are_incompatible_2326", 2326), ("a",), [chainmsg(NOT_ASSIGNABLE, ("number", "string"))]),
        chainmsg(NO_PROP, ("b", "Foo")),
    ])]
    add("message-chain", [f("/src/a.ts", simple)], [d(0, 4, 5, NOT_ASSIGNABLE, ("A", "B"), chain=chain)])
    add("message-chain-crlf", [f("/src/a.ts", simple)], [d(0, 4, 5, NOT_ASSIGNABLE, ("A", "B"), chain=chain)], opts(nl="\r\n"))
    add("message-chain-global", [], [d(-1, -1, -1, NOT_ASSIGNABLE, ("A", "B"), chain=chain)])

    other = "export declare const x: number;\nexport interface Foo {\n  a: number;\n}\n"
    rel = [
        d(1, pos_of(other, "x"), pos_of(other, "x") + 1, DECLARED_HERE, ("x",), "message"),
        d(-1, -1, -1, DECLARED_HERE, ("globalThing",), "message"),
        d(1, pos_of(other, "interface"), pos_of(other, "}") + 1, DECLARED_HERE, ("Foo",), "message"),
        d(0, 0, 3, DECLARED_HERE, ("let",), "message"),
    ]
    add("related-information", [f("/src/a.ts", simple), f("/src/lib/other.ts", other)], [d(0, 4, 5, related=rel)])
    add("related-information-crlf", [f("/src/a.ts", simple), f("/src/lib/other.ts", other)], [d(0, 4, 5, related=rel)], opts(nl="\r\n"))
    add("related-with-chain", [f("/src/a.ts", simple), f("/src/lib/other.ts", other)], [d(0, 4, 5, chain=chain, related=[rel[0]])])

    add("global-diagnostics", [], [
        d(-1, -1, -1, ("Cannot_find_global_type_0_2318", 2318), ("Array",)),
        d(-1, -1, -1, ("Option_0_has_been_removed_Please_remove_it_from_your_configuration_5102", 5102), ("out",), "warning"),
    ])
    add("categories", [f("/src/a.ts", simple)], [
        d(0, 4, 5, category="warning"),
        d(0, 4, 5, category="suggestion"),
        d(0, 4, 5, category="message"),
        d(0, 4, 5, category="error"),
    ])
    add("binary-file", [f("/src/bin.ts", "\u0000\u0001\u0002garbage\n")], [d(0, 0, 0, BINARY, ())])
    add("adhoc-message", [f("/src/a.ts", simple)], [adhoc(0, 4, 5, "An ad-hoc message with {0} braces.", 123456), adhoc(-1, -1, -1, "Global ad-hoc.", -1)])

    files2 = [f("/src/a.ts", simple), f("/src/sub/b.ts", simple), f("/other/c.ts", simple), f("c:/win/d.ts", simple), f("/SRC/E.ts", simple)]
    each = [d(i, 4, 5) for i in range(len(files2))]
    add("relative-paths-case-sensitive", files2, each, opts("/src", True))
    add("relative-paths-case-insensitive", files2, each, opts("/src", False))
    add("relative-paths-cwd-upper-insensitive", files2, each, opts("/SRC", False))
    add("relative-paths-cwd-root", files2, each, opts("/", True))
    add("relative-paths-cwd-windows", files2, each, opts("c:/win", False))

    vue_original = "<template>\n  <div>{{ msg }}</div>\n</template>\n<script>\nlet q = 1\n</script>\n"
    vue_virtual = "let q = 1;\nexport {};\n"
    vue_files = [f("/src/App.vue", vue_virtual, contentMapper="vue", originalText=vue_original)]
    add("external-diagnostic", vue_files, [
        external(0, pos_of(vue_original, "msg"), pos_of(vue_original, "msg") + 3, "vue", "Unknown template variable.", 42),
        external(0, pos_of(vue_original, "<script>"), pos_of(vue_original, "q = 1") + 1, "vue", "Script block.", 7, "warning"),
        d(0, 4, 5, args=("q",)),
    ])

    canon = f("/src/Main.vue", "export {};\n", contentMapper="vue", originalText="<script>export {}</script>\n")
    supp = f("/src/Main.vue.supplemental.ts", "let s = t;\nlet u = v;\n", canonical=0)
    add("renamed-supplemental-file", [canon, supp], [d(1, 8, 9, args=("t",)), d(1, 8, 9, args=("t",), category="warning")])
    add("renamed-file-summary-two-keys", [canon, supp], [d(1, 8, 9, args=("t",)), d(1, 8, 9, args=("t2",))])

    # Error summaries.
    add("summary-one-error-one-file", [f("/src/a.ts", simple)], [d(0, 4, 5)])
    add("summary-one-global-error", [], [d(-1, -1, -1, ("Cannot_find_global_type_0_2318", 2318), ("Array",))])
    add("summary-many-errors-one-file", [f("/src/a.ts", simple)], [d(0, pos_of(simple, "y"), pos_of(simple, "y") + 1), d(0, 4, 5), d(0, 4, 5, category="warning")])
    add("summary-global-and-file", [f("/src/a.ts", simple)], [d(-1, -1, -1, ("Cannot_find_global_type_0_2318", 2318), ("Array",)), d(0, 4, 5)])
    add("summary-many-global-errors", [], [d(-1, -1, -1, ("Cannot_find_global_type_0_2318", 2318), ("Array",)), d(-1, -1, -1, ("Cannot_find_global_type_0_2318", 2318), ("Boolean",))])
    add("summary-no-errors", [f("/src/a.ts", simple)], [d(0, 4, 5, category="warning"), d(0, 4, 5, category="message")])
    many_files = [f(name, simple) for name in ("/src/z.ts", "/src/a.ts", "/src/sub/m.ts", "/lib/\u00e9.ts", "/src/B.ts", "/src/\U0001F600.ts", "/src/\uff21.ts")]
    md = []
    for i in range(len(many_files)):
        for k in range(i * 2 + 1):
            md.append(d(i, pos_of(simple, "y") if k % 2 else 4, (pos_of(simple, "y") if k % 2 else 4) + 1))
    add("summary-tabular", many_files, md)
    add("summary-tabular-crlf", many_files, md, opts(nl="\r\n"))
    add("summary-tabular-small", many_files[:2], [d(0, 4, 5), d(1, 4, 5)])
    add("summary-tabular-with-globals", many_files[:2], [d(-1, -1, -1, ("Cannot_find_global_type_0_2318", 2318), ("Array",)), d(0, 4, 5), d(1, pos_of(simple, "y"), pos_of(simple, "y") + 1)])
    return out


def clear_screen_cases():
    out = []
    for code in (6031, 6032, 2304, 6194):
        for preserve in (None, True, False):
            for diag in (None, True):
                for ext in (None, True):
                    out.append({"code": code, "preserveWatchOutput": preserve, "diagnostics": diag, "extendedDiagnostics": ext})
    return out


def main():
    data = {"cases": cases(), "clearScreen": clear_screen_cases(), "time": "12:34:56 PM"}
    with open(sys.argv[1], "w", encoding="utf-8", newline="\n") as fh:
        json.dump(data, fh, ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()

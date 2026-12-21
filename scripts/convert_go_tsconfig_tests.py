#!/usr/bin/env python3
"""Convert the test tables of tsc/internal/tsoptions/tsconfigparsing_test.go into C#.

Writes tests/TsSharp.Tests/TsOptions/TsConfigParsingTests.Data.cs with
  - ParseConfigFileTextToJsonTests (title + input texts)
  - ParseJsonConfigFileTests (title, includeCompilerOptions, testConfig list)
  - the package-level string variables those tables reference.

Usage: python scripts/convert_go_tsconfig_tests.py
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "external", "TypeScript", "tsc", "internal", "tsoptions", "tsconfigparsing_test.go")
OUT = os.path.join(ROOT, "tests", "TsSharp.Tests", "TsOptions", "TsConfigParsingTests.Data.cs")

TOKEN = re.compile(r'''\s+|//[^\n]*|/\*.*?\*/|`[^`]*`|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|[A-Za-z_][A-Za-z0-9_.]*|\[\]|[0-9]+|[^\s]''', re.S)


def tokenize(text):
    pos = 0
    out = []
    while pos < len(text):
        m = TOKEN.match(text, pos)
        if not m:
            raise SystemExit("cannot tokenize at %r" % text[pos:pos + 40])
        tok = m.group(0)
        pos = m.end()
        if tok.isspace() or tok.startswith("//"):
            continue
        out.append(tok)
    return out


def go_string(tok):
    if tok.startswith("`"):
        return tok[1:-1].replace("\r", "")
    body = tok[1:-1]
    result = []
    i = 0
    while i < len(body):
        c = body[i]
        if c != "\\":
            result.append(c)
            i += 1
            continue
        n = body[i + 1]
        simple = {"n": "\n", "t": "\t", "r": "\r", '"': '"', "\\": "\\", "'": "'"}
        if n in simple:
            result.append(simple[n])
            i += 2
        elif n == "u":
            result.append(chr(int(body[i + 2:i + 6], 16)))
            i += 6
        else:
            raise SystemExit("unsupported escape \\%s" % n)
    return "".join(result)


def cs_string(s):
    out = ['"']
    for ch in s:
        o = ord(ch)
        if ch == "\\":
            out.append("\\\\")
        elif ch == '"':
            out.append('\\"')
        elif ch == "\n":
            out.append("\\n")
        elif ch == "\r":
            out.append("\\r")
        elif ch == "\t":
            out.append("\\t")
        elif 0x20 <= o < 0x7F:
            out.append(ch)
        elif o > 0xFFFF:
            out.append("\\U%08X" % o)
        else:
            out.append("\\u%04X" % o)
    out.append('"')
    return "".join(out)


class Parser:
    def __init__(self, tokens, variables):
        self.t = tokens
        self.i = 0
        self.variables = variables

    def peek(self):
        return self.t[self.i]

    def next(self):
        tok = self.t[self.i]
        self.i += 1
        return tok

    def expect(self, tok):
        got = self.next()
        if got != tok:
            raise SystemExit("expected %r, got %r near %r" % (tok, got, self.t[self.i - 5:self.i + 5]))

    def value(self):
        tok = self.peek()
        if tok.startswith("`") or tok.startswith('"'):
            self.next()
            return go_string(tok)
        if tok in ("true", "false"):
            self.next()
            return tok == "true"
        if tok == "[]":
            self.next()
            self.next()  # element type
            return self.list()
        if tok == "map":
            # map[string]string{
            self.next()
            while self.peek() != "{":
                self.next()
            return self.map()
        if tok == "{":
            return self.struct()
        if re.match(r"[A-Za-z_]", tok):
            self.next()
            return self.variables[tok]
        raise SystemExit("unexpected token %r" % tok)

    def list(self):
        self.expect("{")
        items = []
        while self.peek() != "}":
            items.append(self.value())
            if self.peek() == ",":
                self.next()
        self.next()
        return items

    def map(self):
        self.expect("{")
        items = []
        while self.peek() != "}":
            k = self.value()
            self.expect(":")
            v = self.value()
            items.append((k, v))
            if self.peek() == ",":
                self.next()
        self.next()
        return items

    def struct(self):
        self.expect("{")
        fields = {}
        while self.peek() != "}":
            name = self.next()
            self.expect(":")
            fields[name] = self.value()
            if self.peek() == ",":
                self.next()
        self.next()
        return fields


def main():
    with open(SRC, encoding="utf-8") as f:
        text = f.read()

    variables = {}
    for m in re.finditer(r"^var (\w+) = (`[^`]*`)", text, re.M):
        variables[m.group(1)] = go_string(m.group(2))

    # Slice the table by tokens (backtick strings may contain braces).
    def table_tokens(name):
        m = re.search(r"^var " + name + r" = ", text, re.M)
        toks = tokenize(text[m.end():])
        # skip type: []struct{...}{  or []parseJsonConfigTestCase{
        i = 0
        if toks[0] == "[]" and toks[1] == "struct":
            i = 2
            depth = 0
            while True:
                if toks[i] == "{":
                    depth += 1
                elif toks[i] == "}":
                    depth -= 1
                    if depth == 0:
                        i += 1
                        break
                i += 1
        else:
            i = 2
        depth = 0
        j = i
        while True:
            if toks[j] == "{":
                depth += 1
            elif toks[j] == "}":
                depth -= 1
                if depth == 0:
                    break
            j += 1
        return toks[i:j + 1]

    text_to_json = Parser(table_tokens("parseConfigFileTextToJsonTests"), variables).list()
    json_config = Parser(table_tokens("parseJsonConfigFileTests"), variables).list()

    lines = []
    w = lines.append
    w("// <auto-generated>")
    w("// Generated by scripts/convert_go_tsconfig_tests.py from TypeScript v7.1.2: tsc/internal/tsoptions/tsconfigparsing_test.go")
    w("// (the parseConfigFileTextToJsonTests and parseJsonConfigFileTests tables). Do not edit by hand.")
    w("// </auto-generated>")
    w("// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.")
    w("namespace TsSharp.Tests.TsOptions;")
    w("")
    w("public partial class TsConfigParsingTests")
    w("{")
    for name in sorted(variables):
        w("    internal const string %s = %s;" % (name[0].upper() + name[1:], cs_string(variables[name])))
    w("")
    w("    internal static readonly (string title, string[] input)[] ParseConfigFileTextToJsonTestCases =")
    w("    [")
    for rec in text_to_json:
        w("        (%s, [%s])," % (cs_string(rec["title"]), ", ".join(cs_string(s) for s in rec["input"])))
    w("    ];")
    w("")
    w("    internal static readonly ParseJsonConfigTestCase[] ParseJsonConfigFileTestCases =")
    w("    [")
    for rec in json_config:
        w("        new(%s, %s,"  % (cs_string(rec["title"]), "true" if rec.get("includeCompilerOptions") else "false"))
        w("        [")
        for cfg in rec["input"]:
            w("            new TestConfig")
            w("            {")
            w("                JsonText = %s," % cs_string(cfg.get("jsonText", "")))
            w("                ConfigFileName = %s," % cs_string(cfg.get("configFileName", "")))
            if "basePath" in cfg:
                w("                BasePath = %s," % cs_string(cfg["basePath"]))
            if "allFileList" in cfg:
                w("                AllFileList = new()")
                w("                {")
                for k, v in cfg["allFileList"]:
                    w("                    [%s] = %s," % (cs_string(k), cs_string(v)))
                w("                },")
            for key in cfg:
                if key not in ("jsonText", "configFileName", "basePath", "allFileList"):
                    raise SystemExit("unsupported testConfig field " + key)
            w("            },")
        w("        ]),")
    w("    ];")
    w("}")
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")
    print("wrote %s (%d text-to-json cases, %d json config cases)" % (OUT, len(text_to_json), len(json_config)))


if __name__ == "__main__":
    sys.exit(main())

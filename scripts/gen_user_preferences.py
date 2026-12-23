"""Generate src/TsSharp.Compiler/LanguageService/LsUtil/Generated/UserPreferences.Generated.cs.

The source is tsgo's own: tools/userPreferences.schema.json, from which tools/gen-preferences makes
tsc/internal/ls/lsutil/userpreferences_generated.go. The comment at the top of the schema explains its x- keywords.
Go's generated code repeats the parsing for each preference; here each one is a line that calls PreferenceReader or
PreferenceWriter (UserPreferences.cs), which hold what is the same for all of them.

Usage: python scripts/gen_user_preferences.py [--reference PATH]
"""
import argparse
import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from tsref import REPO, find_reference  # noqa: E402

OUT = REPO / "src/TsSharp.Compiler/LanguageService/LsUtil/Generated/UserPreferences.Generated.cs"
# FormatCodeSettings (with EditorSettings) is written by hand, in FormatCodeOptions.cs, for the formatter.
GROUPS = ["CompletionPreferences", "InlayHintsPreferences", "CodeLensUserPreferences"]
EXTERNAL = {
    "SemicolonPreference": "SemicolonPreference",
    "modulespecifiers.ImportModuleSpecifierPreference": "string",
    "modulespecifiers.ImportModuleSpecifierEndingPreference": "string",
}


def cs(s) -> str:
    return "null" if s is None else json.dumps(s)


def pascal(s: str) -> str:
    return s[0].upper() + s[1:]


def xml(s: str) -> str:
    return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")


class Preference:
    def __init__(self, name: str, schema: dict):
        self.name, self.schema = name, schema
        self.field = pascal(name)
        config = schema.get("x-config")
        self.invert = config is not None and config.endswith(",invert")
        self.paths = f'{cs(name)}, {cs(config)}, {cs(schema.get("x-fallback-config"))}'
        self.write_path = cs((config or "unstable." + name).split(",")[0])
        self.enum = schema.get("enum")
        go_type = schema.get("x-go-type")
        kind = schema["type"]
        if self.enum:
            self.enum_name = go_type.split(".")[-1] if go_type else self.field
            self.table = self.enum_name[0].lower() + self.enum_name[1:]
            self.type = EXTERNAL[go_type] if go_type else self.enum_name
        elif kind == "boolean":
            self.type = go_type or "Tristate"
        else:
            self.type = {"integer": "int", "string": "string", "array": "string[]?"}[kind]

    def declaration(self) -> list[str]:
        lines = []
        if text := self.schema.get("description"):
            lines.append("    /// <summary>")
            lines += [("    /// " + xml(line.replace("\t", "  "))).rstrip() for line in text.split("\n")]
            lines.append("    /// </summary>")
        default = ' = "";' if self.type == "string" else ""
        lines.append(f"    public {self.type} {self.field} {{ get; init; }}{default}")
        return lines

    def read(self) -> str:
        if self.enum:
            call = f"s.Enum({self.paths}, PreferenceEnums.{self.table}, {self.field})"
        else:
            method = {"Tristate": "Tristate", "bool": "Boolean", "int": "Integer", "string": "String", "string[]?": "Strings"}[self.type]
            parser = self.schema.get("x-config-parser")
            if parser:
                method = pascal(parser.removeprefix("parse"))
            call = f"s.{method}({self.paths}, {self.field})"
        return f"{self.field} = {call},"

    def write(self) -> str:
        value = self.field
        if self.enum:
            # Go: an enum with another underlying type than string has no unset value, so it is always written.
            always = ", always: true" if "x-go-underlying" in self.schema else ""
            return f"w.Enum({self.write_path}, PreferenceEnums.{self.table}, {value}{always});"
        method = {"Tristate": "Tristate", "bool": "Boolean", "int": "Integer", "string": "String", "string[]?": "Strings"}[self.type]
        return f"w.{method}({self.write_path}, {value}{', invert: true' if self.invert else ''});"

    def enum_table(self) -> str:
        def value(name: str) -> str:
            constant = "".join(pascal(part) for part in name.split("-"))
            if self.type != "string":
                return f"{self.type}.{constant}"
            return f"ModuleSpecifiers.{self.enum_name}.{constant}"
        rows = ", ".join(f"({cs(e)}, {value(e)})" for e in self.enum)
        default = self.schema.get("default")
        fallback = value(default) if default else '""' if self.type == "string" else "default"
        return f"    public static readonly PreferenceEnum<{self.type}> {self.table} = new([{rows}], {fallback});"


def record(name: str, doc: str | None, preferences: list[Preference], groups: list[str]) -> list[str]:
    out = []
    if doc:
        out.append(f"/// <summary>{xml(doc)}</summary>")
    out += [f"public sealed partial record {name}", "{"]
    for group in groups:
        out.append(f"    public {group} {group} {{ get; init; }} = new();")
    if groups:
        out.append("")
    for preference in preferences:
        out += preference.declaration()
    out += ["", f"    internal {name} read(PreferenceReader s) => this with", "    {"]
    out += [f"        {group} = {group}.read(s)," for group in groups]
    out += ["        " + preference.read() for preference in preferences]
    out += ["    };", "", "    internal void write(PreferenceWriter w)", "    {"]
    out += [f"        {group}.write(w);" for group in groups]
    out += ["        " + preference.write() for preference in preferences]
    out += ["    }", "}", ""]
    return out


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--reference")
    args = ap.parse_args()
    schema = json.loads((find_reference(args.reference) / "tools/userPreferences.schema.json").read_text(encoding="utf-8"))
    defs = {name: [Preference(p, s) for p, s in d["properties"].items()] for name, d in schema["$defs"].items()}

    out = [
        "// <auto-generated>",
        "// Generated by scripts/gen_user_preferences.py from TypeScript v7.1.2: tools/userPreferences.schema.json.",
        "// Do not edit by hand; rerun the script instead.",
        "// </auto-generated>",
        "// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.",
        "#nullable enable",
        "using TsSharp.Core;",
        "",
        "namespace TsSharp.LanguageServices.LsUtil;",
        "",
    ]
    for group in GROUPS:
        out += record(group, schema["$defs"][group].get("description"), defs[group], [])
    out += record("UserPreferences", schema["$defs"]["UserPreferences"]["description"], defs["UserPreferences"], ["FormatCodeSettings", *GROUPS])

    # FormatCodeSettings: only the reading and writing.
    format_settings = defs["EditorSettings"] + defs["FormatCodeSettings"]
    out += ["public sealed partial record FormatCodeSettings", "{", "    internal FormatCodeSettings read(PreferenceReader s) => this with", "    {"]
    out += ["        " + p.read() for p in format_settings]
    out += ["    };", "", "    internal void write(PreferenceWriter w)", "    {"]
    out += ["        " + p.write() for p in format_settings]
    out += ["    }", "}", "", "internal static class PreferenceEnums", "{"]
    out += [p.enum_table() for preferences in defs.values() for p in preferences if p.enum]
    out += ["}", ""]
    OUT.parent.mkdir(exist_ok=True)
    OUT.write_text("\n".join(out), encoding="utf-8", newline="\n")
    print(f"wrote {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

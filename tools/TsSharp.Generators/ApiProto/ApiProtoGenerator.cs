// Generates the messages of the API (src/TsSharp.Compiler/Api/Generated/Proto.Generated.cs) from the structs of
// tsc/internal/api/proto.go and requestfilesystem/requestfilesystem.go, with readers and writers that do what Go's
// encoding/json/v2 does by reflection:
//
// * omitempty leaves out what would be written as null, "", [] or {}, and nothing else: not 0 and not false;
// * omitzero leaves out Go's zero value, so an empty slice is written unless it is nil;
// * a nil slice is written as [];
// * names must match exactly, unknown ones are skipped, repeated ones are errors, and null is the zero value.
//
// A type gets a reader if a request has it (the map of unmarshalers), and a writer unless only requests have it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TsSharp.Generators.ApiProto;

internal static class ApiProtoGenerator
{
    private sealed record Field(string Name, string GoType, string? Json, string[] Options, string Doc);

    private sealed record Struct(string Name, List<Field> Fields, string Doc);

    /// <summary>How a type that is not one of the structs is read and written; {0} is the value.</summary>
    private sealed record Basic(string CSharp, string Read, string Write, string? Default = null, string? IsZero = null);

    private static readonly Dictionary<string, Basic> s_basics = new()
    {
        ["string"] = Text("string"),
        ["Method"] = Text("string"),
        ["ModuleResolutionFallback"] = Text("string"),
        ["ImportAdderActionKind"] = Text("string"),
        ["Kind"] = Text("string"),
        ["bool"] = new("bool", "r.ReadBool()", "w.Bool({0})", null, "!{0}"),
        ["int"] = Number("int", "r.ReadInt32(\"int\")"),
        ["int32"] = Number("int", "r.ReadInt32()"),
        ["int64"] = Number("long", "r.ReadInt64()"),
        ["uint32"] = Number("uint", "r.ReadUInt32()"),
        ["uint64"] = Number("ulong", "r.ReadUInt64()"),
        ["SnapshotID"] = Number("ulong", "r.ReadUInt64(\"api.SnapshotID\")"),
        ["ModuleResolverID"] = Number("ulong", "r.ReadUInt64(\"api.ModuleResolverID\")"),
        ["SourceFileLeaseID"] = Number("ulong", "r.ReadUInt64(\"api.SourceFileLeaseID\")"),
        ["BuildOrchestratorID"] = Number("ulong", "r.ReadUInt64(\"api.BuildOrchestratorID\")"),
        ["SymbolID"] = Number("ulong", "r.ReadUInt64(\"api.SymbolID\")"),
        ["SignatureID"] = Number("ulong", "r.ReadUInt64(\"api.SignatureID\")"),
        ["TypeID"] = Number("uint", "r.ReadUInt32(\"api.TypeID\")"),
        ["project.Handle"] = new("Handle", "new Handle(r.ReadUInt64(\"project.Handle\"))", "w.UInt64({0}.Value)", null, "{0}.Value == 0"),
        ["project.ID"] = new("ID", "new ID(r.ReadString(\"project.ID\"))", "w.String({0}.Value)", null, "{0}.IsEmpty"),
        ["project.SyntheticProjectID"] = new("SyntheticProjectID", "ApiJson.ReadSyntheticProjectID(ref r)", "w.String({0}.ToString())"),
        ["NodeHandle"] = new("NodeHandle", "r.ReadString(\"api.NodeHandle\")", "{0}.Write(w)", null, "{0}.IsEmpty"),
        ["tspath.RootedFilePath"] = PathText("RootedFilePath"),
        ["tspath.RootedDirectoryPath"] = PathText("RootedDirectoryPath"),
        ["tspath.PathKey"] = PathText("PathKey"),
        ["tspath.CaseSensitivity"] = Enum("CaseSensitivity", "uint"),
        ["SymbolOwnerKind"] = Enum("SymbolOwnerKind", "uint"),
        ["ResolutionMode"] = Enum("ModuleKind", "int"),
        ["core.ResolutionMode"] = Enum("ModuleKind", "int"),
        ["core.ScriptKind"] = Enum("ScriptKind", "int"),
        ["core.UTF16Offset"] = Number("int", "r.ReadInt32(\"core.UTF16Offset\")"),
        ["diagnostics.Category"] = Enum("Category", "int"),
        ["checker.ElementFlags"] = Enum("ElementFlags", "uint"),
        ["tsc.ExitStatus"] = Enum("ExitStatus", "int"),
        ["any"] = new("object?", "r.ReadAny()", "w.Any({0})", null, "{0} is null"),
        ["json.Value"] = new("JsonValue", "r.ReadValue()", "w.Json({0}.Utf8.Span)", null, "{0}.IsNil"),
        ["packagejson.JSONValue"] = new("object?", "ApiJson.ReadOrdered(ref r)", ""),
        ["core.CompilerOptions"] = Options("CompilerOptions"),
        ["core.BuildOptions"] = Options("BuildOptions"),
        ["core.TypeAcquisition"] = Options("TypeAcquisition"),
        ["core.ProjectReference"] = new("ProjectReference", "ApiJson.ReadProjectReference(ref r)", "ApiJson.Write(w, {0})", "new()"),
        ["tsoptions.RawCompilerOptions"] = new("RawCompilerOptions", "ApiJson.ReadRawCompilerOptions(ref r)", "", "new()"),
        ["tsc.Statistics"] = new("Statistics", "", "ApiJson.Write(w, {0})"),
        ["checker.RelationCacheSizes"] = new("RelationCacheSizes", "", "ApiJson.Write(w, {0})"),
        ["lsutil.UserPreferences"] = new("UserPreferences", "ApiJson.ReadUserPreferences(ref r)", ""),
    };

    /// <summary>Types that are C# structs: small, and part of many messages.</summary>
    private static readonly HashSet<string> s_structs = ["DocumentIdentifier", "SymbolReference", "CompactSymbolReference", "TextEdit", "PrintOriginalNode", "RequestDirectoryEntries", "RequestSymlink"];

    /// <summary>What is in no response, but written: requests to the client.</summary>
    private static readonly HashSet<string> s_alsoWritten = ["ResolveModuleNameCallbackParams"];

    /// <summary>What is in no request, but read: answers of the client.</summary>
    private static readonly HashSet<string> s_alsoRead = ["StaticModuleResolution"];

    /// <summary>What is written by hand: Api/Proto.cs.</summary>
    private static readonly HashSet<string> s_handWritten = ["BuildOrchestrator", "SourceFileResponse", "BatchRequestsResponse"];

    /// <summary>Lists of requests where an empty one means something else than none.</summary>
    private static readonly HashSet<string> s_nullableLists = ["GetDiagnosticsParams.Files", "SelectedFilesEmitParams.Files", ".OpenFiles", ".CreatePrograms"];

    private static bool IsNullableList(Struct s, Field field) => s_nullableLists.Contains(s.Name + "." + field.Name) || s_nullableLists.Contains("." + field.Name);

    private static Basic Text(string type) => new(type, "r.ReadString()", "w.String({0})", "\"\"", "string.IsNullOrEmpty({0})");

    private static Basic Number(string type, string read) => new(type, read, type is "int" or "uint" or "long" ? "w.Integer({0})" : "w.UInt64({0})", null, "{0} == 0");

    private static Basic PathText(string type) => new(type, $"({type})r.ReadString(\"tspath.{type}\")", "w.String({0}.AsString())", null, "{0}.IsEmpty");

    private static Basic Enum(string type, string number) =>
        new(type, $"({type})r.Read{(number == "int" ? "Int32" : "UInt32")}()", $"w.Integer(({number}){{0}})", null, "{0} == 0");

    private static Basic Options(string type) => new(type, $"OptionsReader.Read{type}(ref r)", "w.Any({0})", "new()");

    private static readonly Dictionary<string, Struct> s_types = [];
    private static readonly HashSet<string> s_custom = [];
    private static readonly HashSet<string> s_embedded = [];
    private static readonly HashSet<string> s_read = [];
    private static readonly HashSet<string> s_written = [];

    public static void Generate(string reference, string outRoot)
    {
        string api = Path.Combine(reference, "tsc", "internal", "api");
        string proto = File.ReadAllText(Path.Combine(api, "proto.go"));
        Parse(proto);
        Parse(File.ReadAllText(Path.Combine(api, "requestfilesystem", "requestfilesystem.go")));
        foreach (Struct s in s_types.Values)
        {
            foreach (Field field in s.Fields)
            {
                if (field.Json is null)
                {
                    s_embedded.Add(field.GoType);
                }
            }
        }
        foreach (Match m in Regex.Matches(proto, @"unmarshallerFor\[(\w+)\]"))
        {
            Reach(m.Groups[1].Value, s_read);
        }
        foreach (string name in s_types.Keys)
        {
            if (!s_read.Contains(name) || s_alsoWritten.Contains(name))
            {
                Reach(name, s_written);
            }
        }
        foreach (string name in s_alsoRead)
        {
            Reach(name, s_read);
        }

        var w = new CodeWriter();
        w.Line("// <auto-generated>");
        w.Line("// Generated by tools/TsSharp.Generators (api) from TypeScript v7.1.2: tsc/internal/api/proto.go,");
        w.Line("// tsc/internal/api/requestfilesystem/requestfilesystem.go. Do not edit by hand.");
        w.Line("// </auto-generated>");
        w.Line("// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.");
        w.Line("#nullable enable");
        foreach (string u in new[] { "System", "System.Collections.Generic", "TsSharp.Checking", "TsSharp.Core", "TsSharp.DiagnosticMessages", "TsSharp.Execute.Tsc", "TsSharp.Json", "TsSharp.LanguageServices.LsUtil", "TsSharp.Lsp.LsProto", "TsSharp.Projects", "TsSharp.TsOptions", "TsSharp.TsPath" })
        {
            w.Line($"using {u};");
        }
        w.Line();
        w.Line("namespace TsSharp.Api;");
        foreach (Struct s in s_types.Values)
        {
            if (!s_custom.Contains(s.Name))
            {
                Emit(w, s);
            }
        }
        CodeWriter.WriteFile(Path.Combine(outRoot, "src", "TsSharp.Compiler", "Api", "Generated", "Proto.Generated.cs"), w.ToString());
    }

    // ---- reading Go ----------------------------------------------------------------------------------------------------

    private static void Parse(string source)
    {
        foreach (Match m in Regex.Matches(source, @"^func \(\w+ \*?(\w+)\) (?:Unm|M)arshalJSON(?:To|From)\(", RegexOptions.Multiline))
        {
            s_custom.Add(m.Groups[1].Value);
        }
        string[] lines = source.Split('\n');
        var doc = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("//", StringComparison.Ordinal))
            {
                doc.Add(lines[i][2..].Trim());
                continue;
            }
            Match type = Regex.Match(lines[i], @"^type (\w+) struct \{$");
            if (type.Success && !char.IsLower(type.Groups[1].Value[0]) && !s_handWritten.Contains(type.Groups[1].Value))
            {
                var s = new Struct(type.Groups[1].Value, [], string.Join(' ', doc));
                var fieldDoc = new List<string>();
                while (lines[++i] != "}")
                {
                    string line = lines[i].Trim();
                    if (line.StartsWith("//", StringComparison.Ordinal))
                    {
                        fieldDoc.Add(line[2..].Trim());
                        continue;
                    }
                    if (line.Length != 0)
                    {
                        s.Fields.Add(ParseField(line, s.Name, string.Join(' ', fieldDoc)));
                    }
                    fieldDoc.Clear();
                }
                s_types.Add(s.Name, s);
            }
            doc.Clear();
        }
    }

    private static Field ParseField(string line, string type, string doc)
    {
        Match m = Regex.Match(line, @"^(?:(?<name>\w+)\s+)?(?<type>[^\s`]+)(?:\s+`(?<tag>[^`]*)`)?(?:\s*//\s*(?<comment>.*))?$");
        if (!m.Success)
        {
            throw new InvalidOperationException($"cannot parse the field of {type}: {line}");
        }
        string goType = m.Groups["type"].Value;
        string name = m.Groups["name"].Value;
        Match json = Regex.Match(m.Groups["tag"].Value, "json:\"([^\"]*)\"");
        string[] parts = json.Success ? json.Groups[1].Value.Split(',') : [];
        return new Field(
            name.Length != 0 ? name : goType[(goType.LastIndexOfAny(['.', '*']) + 1)..],
            goType,
            json.Success ? parts[0] : null,
            json.Success ? parts[1..] : [],
            doc.Length != 0 ? doc : m.Groups["comment"].Value);
    }

    private static string Element(string goType)
    {
        while (true)
        {
            if (goType.StartsWith("[]", StringComparison.Ordinal))
            {
                goType = goType[2..];
            }
            else if (goType[0] == '*')
            {
                goType = goType[1..];
            }
            else if (goType.StartsWith("map[", StringComparison.Ordinal))
            {
                goType = goType[(goType.IndexOf(']') + 1)..];
            }
            else
            {
                return goType[(goType.StartsWith("requestfilesystem.", StringComparison.Ordinal) ? "requestfilesystem.".Length : 0)..];
            }
        }
    }

    private static void Reach(string name, HashSet<string> set)
    {
        if (!s_types.TryGetValue(name, out Struct? s) || !set.Add(name))
        {
            return;
        }
        foreach (Field field in s.Fields)
        {
            if (field.Json != "-")
            {
                Reach(Element(field.GoType), set);
            }
        }
    }

    /// <summary>The fields that are properties of the JSON object: those of an embedded struct are among them.</summary>
    private static List<Field> Properties(Struct s)
    {
        var fields = new List<Field>();
        foreach (Field field in s.Fields)
        {
            if (field.Json is null)
            {
                fields.AddRange(Properties(s_types[field.GoType]));
            }
            else if (field.Json != "-")
            {
                fields.Add(field);
            }
        }
        return fields;
    }

    // ---- writing C# ----------------------------------------------------------------------------------------------------

    private static string CSharpType(string goType, bool read)
    {
        if (goType.StartsWith("[]", StringComparison.Ordinal))
        {
            return CSharpType(goType[2..], read) + "[]";
        }
        if (goType.StartsWith("*[]", StringComparison.Ordinal))
        {
            return CSharpType(goType[1..], read) + "?";
        }
        if (goType[0] == '*')
        {
            return CSharpType(goType[1..], read) + "?";
        }
        if (Regex.Match(goType, @"^map\[([^\]]+)\](.*)$") is { Success: true } map)
        {
            return $"Dictionary<{CSharpType(map.Groups[1].Value, read)}, {CSharpType(map.Groups[2].Value, read)}>";
        }
        goType = Element(goType);
        return goType == "NodeHandle" && read ? "string" : s_basics.TryGetValue(goType, out Basic? basic) ? basic.CSharp : goType;
    }

    private static void Emit(CodeWriter w, Struct s)
    {
        bool reads = s_read.Contains(s.Name);
        bool writes = s_written.Contains(s.Name);
        if (s.Name == "SymbolOwner")
        {
            return; // only ever embedded
        }
        List<Field> fields = Properties(s);
        bool isStruct = s_structs.Contains(s.Name);
        string? baseType = !isStruct && s.Fields.Count != 0 && s.Fields[0].Json is null ? s.Fields[0].GoType : null;
        w.Line();
        Doc(w, s.Doc);
        string bases = reads && writes ? $"ILspValue<{s.Name}>" : reads ? $"ILspReadable<{s.Name}>" : "ILspWritable";
        if (reads && fields.Exists(f => f is { Name: "Snapshot", GoType: "SnapshotID" }) && fields.Exists(f => f is { Name: "Project", GoType: "project.Handle" }))
        {
            bases += ", IProjectParams";
        }
        string kind = isStruct ? "partial record struct" : s_embedded.Contains(s.Name) ? "partial class" : "sealed partial class";
        w.Open($"public {kind} {s.Name} : {(baseType is null ? "" : baseType + ", ")}{bases}");
        if (isStruct)
        {
            w.Line($"public {s.Name}()");
            w.Line("{");
            w.Line("}");
        }
        bool isFirst = !isStruct;
        foreach (Field field in baseType is null ? fields : s.Fields.FindAll(f => f.Json is not (null or "-")))
        {
            string type = CSharpType(field.GoType, reads);
            bool isNullableList = IsNullableList(s, field);
            bool isSlice = field.GoType.StartsWith("[]", StringComparison.Ordinal);
            if ((isSlice && HasOption(field, "omitzero")) || isNullableList || (field.GoType.StartsWith("map[", StringComparison.Ordinal) && field.Options.Length != 0))
            {
                type += "?";
            }
            string init = type.EndsWith('?') ? ""
                : isSlice || field.GoType.StartsWith("map[", StringComparison.Ordinal) ? "[]"
                : type == "string" ? "\"\""
                : s_basics.TryGetValue(Element(field.GoType), out Basic? basic) ? basic.Default ?? ""
                : s_structs.Contains(type) ? ""
                : field.GoType[0] != '*' ? "new()"
                : "";
            if (field.GoType[0] == '*' && !HasOption(field, "omitempty") && !HasOption(field, "omitzero"))
            {
                type = type.TrimEnd('?') + "?";
                init = "";
            }
            if (init.Length == 0 && writes && !reads && !type.EndsWith('?') && !IsValue(field.GoType))
            {
                type = "required " + type;
            }
            if (!isFirst)
            {
                w.Line();
            }
            isFirst = false;
            Doc(w, field.Doc);
            w.Line($"public {type} {field.Name} {{ get; set; }}{(init.Length != 0 ? $" = {init};" : "")}");
        }
        if (reads)
        {
            EmitRead(w, s, fields, baseType is not null);
        }
        if (writes)
        {
            EmitWrite(w, fields, reads);
        }
        w.Close();
    }

    private static bool IsValue(string goType) => s_structs.Contains(goType) || (s_basics.TryGetValue(goType, out Basic? basic) && basic.Default is null && basic.CSharp is not "Statistics");

    private static bool HasOption(Field field, string option) => Array.IndexOf(field.Options, option) >= 0;

    private static void Doc(CodeWriter w, string doc)
    {
        if (doc.Length != 0)
        {
            w.Line("/// <summary>" + doc.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;") + "</summary>");
        }
    }

    private static void EmitRead(CodeWriter w, Struct s, List<Field> fields, bool isDerived)
    {
        var table = new StringBuilder("\\u0001\\u0000"); // a lenient decoder, nothing is required
        foreach (Field field in fields)
        {
            table.Append("\\u0000\\u").Append(field.Json!.Length.ToString("x4")).Append(field.Json);
        }
        string package = s.Name.StartsWith("Request", StringComparison.Ordinal) ? "requestfilesystem." : "api.";
        w.Line();
        string isNew = isDerived ? "new " : "";
        w.Line($"private static ReadOnlySpan<byte> Fields => \"{table}\"u8;");
        w.Line();
        w.Open($"public static {isNew}{s.Name} Read(ref LspReader r)");
        w.Line($"var v = new {s.Name}();");
        w.Open("if (r.TryNull())");
        w.Line("return v;");
        w.Close();
        w.Line($"LspObject o = r.BeginObject(Fields, \"{package}{s.Name}\");");
        w.Open("while (true)");
        w.Open("switch (r.NextField(Fields, ref o))");
        for (int i = 0; i < fields.Count; i++)
        {
            w.Line($"case {i}:");
            w.Push();
            string nullable = IsNullableList(s, fields[i]) ? "r.TryNull() ? null : " : "";
            w.Line($"v.{fields[i].Name} = {nullable}{ReadExpression(fields[i].GoType)};");
            w.Line("break;");
            w.Pop();
        }
        w.Line("default:");
        w.Push();
        w.Line("return v;");
        w.Pop();
        w.Close();
        w.Close();
        w.Close();
    }

    private static string ReadExpression(string goType)
    {
        if (goType[0] == '*')
        {
            return "r.TryNull() ? null : " + ReadExpression(goType[1..]);
        }
        string display = goType.Contains('.') || char.IsLower(Element(goType)[0]) ? goType : goType.Replace(Element(goType), "api." + Element(goType));
        if (goType.StartsWith("[]", StringComparison.Ordinal))
        {
            string item = goType[2..];
            if (item == "*core.ProjectReference")
            {
                return $"r.ReadItems(\"{display}\", static (ref LspReader r) => ApiJson.ReadProjectReference(ref r))";
            }
            if (item[0] == '*')
            {
                return $"r.ReadPointers<{CSharpType(item[1..], read: true)}>(\"{display}\")";
            }
            return item switch
            {
                "string" or "NodeHandle" => "r.ReadStrings()",
                "uint32" => "r.ReadUInt32s()",
                _ when s_basics.TryGetValue(item, out Basic? basic) => $"r.ReadItems(\"{display}\", static (ref LspReader r) => {basic.Read})",
                _ => $"r.ReadArray<{item}>(\"{display}\")",
            };
        }
        if (Regex.Match(goType, @"^map\[([^\]]+)\](.*)$") is { Success: true } map)
        {
            string key = map.Groups[1].Value == "int" ? "Int" : "";
            return $"r.Read{key}Map{(map.Groups[2].Value[0] == '*' ? $"<{CSharpType(map.Groups[2].Value, read: true)}>" : "")}(\"{display}\", static (ref LspReader r) => {ReadExpression(map.Groups[2].Value)})";
        }
        goType = Element(goType);
        return s_basics.TryGetValue(goType, out Basic? b) ? b.Read : $"{goType}.Read(ref r)";
    }

    private static void EmitWrite(CodeWriter w, List<Field> fields, bool reads)
    {
        w.Line();
        w.Open("public void Write(LspWriter w)");
        w.Line("w.BeginObject();");
        foreach (Field field in fields)
        {
            string name = $"w.Name(\"\\\"{field.Json}\\\":\"u8);";
            string goType = field.GoType;
            string value = field.Name;
            bool omitEmpty = HasOption(field, "omitempty");
            string? condition = null;
            bool checkEmpty = false;
            if (goType.StartsWith("[]", StringComparison.Ordinal) && (omitEmpty || HasOption(field, "omitzero")))
            {
                condition = omitEmpty ? $"{value}.Length != 0" : $"{value} is not null";
            }
            else if (goType.StartsWith("map[", StringComparison.Ordinal) && omitEmpty)
            {
                condition = $"{value} is {{ Count: > 0 }}";
            }
            else if (goType[0] == '*' && (omitEmpty || HasOption(field, "omitzero")))
            {
                string element = Element(goType);
                condition = goType.StartsWith("*[]", StringComparison.Ordinal) ? $"{value} is not null" : $"{value} is {{ }} {Local(value)}";
                value = goType.StartsWith("*[]", StringComparison.Ordinal) ? value : Local(value);
                checkEmpty = omitEmpty && (!s_basics.TryGetValue(element, out Basic? pointed) || pointed.Default == "new()" || pointed.Write.StartsWith("w.String", StringComparison.Ordinal));
            }
            else if (goType == "any" && omitEmpty)
            {
                condition = $"{value} is not null";
                checkEmpty = true;
            }
            else if (HasOption(field, "omitzero") || (omitEmpty && s_basics.TryGetValue(goType, out Basic? text) && text.Write.StartsWith("w.String", StringComparison.Ordinal)) || (omitEmpty && goType == "NodeHandle"))
            {
                condition = "!" + Zero(goType, value);
            }
            if (condition is not null)
            {
                w.Open($"if ({Simplify(condition)})");
            }
            if (checkEmpty)
            {
                w.Line("int start = w.Length;");
            }
            w.Line(name);
            EmitValue(w, goType, value, 0);
            if (checkEmpty)
            {
                w.Line("w.RemoveIfEmpty(start);");
            }
            if (condition is not null)
            {
                w.Close();
            }
        }
        w.Line("w.EndObject();");
        w.Close();
    }

    private static string Local(string name) => char.ToLowerInvariant(name[0]) + name[1..] + "Value";

    private static string Zero(string goType, string value) => string.Format(s_basics[goType].IsZero!, value);

    private static string Simplify(string condition) =>
        condition.StartsWith("!!", StringComparison.Ordinal) ? condition[2..]
        : condition.StartsWith('!') && condition.EndsWith(" == 0", StringComparison.Ordinal) ? condition[1..^5] + " != 0"
        : condition.StartsWith('!') && condition.EndsWith(" is null", StringComparison.Ordinal) ? condition[1..^8] + " is not null"
        : condition;

    private static void EmitValue(CodeWriter w, string goType, string value, int depth)
    {
        if (goType.StartsWith("*[]", StringComparison.Ordinal))
        {
            goType = goType[1..];
        }
        if (goType.StartsWith("[]", StringComparison.Ordinal))
        {
            string item = goType[2..];
            switch (item)
            {
                case "string" or "uint32" or "TypeID":
                    w.Line($"w.Array({value});");
                    return;
            }
            w.Line("w.BeginArray();");
            string element = depth == 0 ? "item" : "item" + depth;
            w.Open($"foreach ({CSharpType(item, read: false)} {element} in {value})");
            w.Line("w.Item();");
            EmitValue(w, item, element, depth + 1);
            w.Close();
            w.Line("w.EndArray();");
            return;
        }
        if (Regex.Match(goType, @"^map\[([^\]]+)\](.*)$") is { Success: true } map)
        {
            w.Line("w.BeginObject();");
            w.Open($"foreach (({CSharpType(map.Groups[1].Value, read: false)} key, {CSharpType(map.Groups[2].Value, read: false)} item) in {value})");
            w.Line("w.Key(key.ToString());");
            EmitValue(w, map.Groups[2].Value, "item", depth + 1);
            w.Close();
            w.Line("w.EndObject();");
            return;
        }
        bool isPointer = goType[0] == '*';
        goType = Element(goType);
        if (s_basics.TryGetValue(goType, out Basic? basic))
        {
            w.Line(string.Format(basic.Write, value) + ";");
        }
        else
        {
            w.Line(isPointer && !s_structs.Contains(goType) ? $"w.Value({value});" : $"{value}.Write(w);");
        }
    }
}

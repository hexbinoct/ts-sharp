// The JSON codec of the LSP types: for each Go struct its tags become a table of names plus a switch that reads the
// fields, and a sequence of writes in declaration order.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;

namespace TsSharp.Generators.LsProto;

internal static partial class LsProtoGenerator
{
    private static readonly SortedDictionary<string, string> s_maps = new(StringComparer.Ordinal); // C# name of the helper -> Go type

    /// <summary>The members of the type being emitted, which hide types of the same name.</summary>
    private static HashSet<string> s_members = [];

    private static void EmitCodec(CodeWriter w)
    {
        s_maps.Clear();
        w.Line("using System;");
        w.Line("using System.Collections.Generic;");
        w.Line("using TsSharp.Json;");
        w.Line();
        w.Line("namespace TsSharp.Lsp.LsProto;");
        w.Line();
        w.Line("// Fields: whether the decoder is lenient (Go's default for structs, used where nothing can be missing or wrongly");
        w.Line("// null) and the number of required properties; then per property its flags (1: required, 2: null is an error), the");
        w.Line("// length of its name and the name. NextField answers with the index of a property in this table.");
        foreach (Structure s in s_model.Structures.Where(s => s.Name != "Registration"))
        {
            EmitStructureCodec(w, s);
        }
        foreach (Union u in s_model.Unions.Where(u => u.Name != "LSPAnyOrNull"))
        {
            EmitUnionCodec(w, u);
        }
        foreach (string name in s_model.Enumerations.Where(e => e.IsString).Select(e => e.Name).Append("Method"))
        {
            w.Line();
            w.Open($"public readonly partial struct {name} : ILspValue<{name}>");
            w.Line($"public static {name} Read(ref LspReader r) => new(r.ReadString(\"lsproto.{name}\"));");
            w.Line();
            w.Line("public void Write(LspWriter w) => w.String(_value);");
            w.Close();
        }
        EmitRegisterOptionsReader(w);
        EmitResolvedWriters(w);
        EmitMaps(w);
    }

    private static string Name(Property p) => $"\"\\\"{p.Name}\\\":\"u8";

    private static string Field(Property p, Structure s) => FieldName(s, p);

    private static string FieldTable(Structure s)
    {
        string table = $"\"\\u{(s.IsStrict ? 0 : 1):x4}\\u{s.Properties.Count(p => p.Required):x4}\"u8";
        if (s.Properties.Length == 0)
        {
            return table;
        }
        string entries = string.Join("", s.Properties.Select(p => $"\\u{(p.Required ? 1 : 0) + (p.RejectNull ? 2 : 0):x4}\\u{p.Name.Length:x4}{p.Name}"));
        return table[..^3] + entries + "\"u8";
    }

    private static void EmitStructureCodec(CodeWriter w, Structure s)
    {
        s_members = [.. s.Properties.Select(p => FieldName(s, p))];
        w.Line();
        w.Open($"public {(s.IsValue ? "partial record struct" : "sealed partial class")} {s.Name} : ILspValue<{s.Name}>");
        w.Line($"internal static ReadOnlySpan<byte> Fields => {FieldTable(s)};");
        w.Line();
        w.Open($"public static {s.Name} Read(ref LspReader r)");
        if (!s.IsValue)
        {
            w.Open("if (r.TryNull())");
            w.Line("return null!;");
            w.Close();
        }
        w.Line($"var v = new {s.Name}();");
        w.Line($"LspObject o = r.BeginObject(Fields, \"lsproto.{s.Name}\");");
        if (s.Properties.Length == 0)
        {
            w.Line("r.NextField(Fields, ref o);");
            w.Line("return v;");
            w.Close();
        }
        else
        {
            w.Open("while (true)");
            w.Open("switch (r.NextField(Fields, ref o))");
            for (int i = 0; i < s.Properties.Length; i++)
            {
                Property p = s.Properties[i];
                w.Line($"case {i}:");
                w.Push();
                if (p.Literal is { } literal)
                {
                    w.Line($"r.ReadLiteral(\"\\\"{literal}\\\"\"u8, \"{p.Go}\");");
                }
                else
                {
                    string read = ReadExpression(p.Go);
                    bool orNull = p.Go[0] == '*' && p.Nullable && ShapeOf(p.Go) is not (Shape.Class or Shape.Any);
                    w.Line($"v.{Field(p, s)} = {(orNull ? $"r.TryNull() ? ({CSharp(p.Go)})null : " : "")}{read};");
                }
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
        w.Line();
        w.Open("public void Write(LspWriter w)");
        w.Line("w.BeginObject();");
        foreach (Property p in s.Properties)
        {
            string field = Field(p, s);
            if (p.Literal is { } literal)
            {
                w.Line($"w.Name(\"\\\"{p.Name}\\\":\\\"{literal}\\\"\"u8);");
                continue;
            }
            Shape shape = ShapeOf(p.Go);
            if (p.OmitZero)
            {
                w.Open(shape switch
                {
                    Shape.Bool => $"if ({field})",
                    Shape.String => $"if ({field} is {{ Length: > 0 }})",
                    Shape.StringEnum => $"if ({field} != default)",
                    _ => $"if ({field} != 0)",
                });
                w.Line($"w.Name({Name(p)});");
                w.Line(WriteStatement(p.Go, field));
                w.Close();
            }
            else if (p.Go[0] == '*' && p.Optional)
            {
                if (shape is Shape.String or Shape.Bool or Shape.Int32 or Shape.UInt32 or Shape.Class)
                {
                    w.Line($"w.Optional({Name(p)}, {field});");
                    continue;
                }
                w.Open($"if ({field} is {{ }} {Local(field)})");
                w.Line($"w.Name({Name(p)});");
                w.Line(WriteStatement(p.Go, Local(field)));
                w.Close();
            }
            else
            {
                w.Line($"w.Name({Name(p)});");
                w.Line(WriteStatement(p.Go, field));
            }
        }
        w.Line("w.EndObject();");
        w.Close();
        w.Close();
    }

    private static string Local(string field)
    {
        string name = char.ToLowerInvariant(field[0]) + field[1..];
        return name is "default" or "params" or "w" ? "@" + name : name;
    }

    /// <summary>The call that reads a value of a Go type from the reader variable <paramref name="r"/>.</summary>
    private static string ReadExpression(string go, string r = "r")
    {
        string type = go.TrimStart('*');
        switch (ShapeOf(go))
        {
            case Shape.String: return r + ".ReadString()";
            case Shape.Bool: return r + ".ReadBool()";
            case Shape.Int32: return r + ".ReadInt32()";
            case Shape.UInt32: return r + ".ReadUInt32()";
            case Shape.Double: return r + ".ReadDouble()";
            case Shape.Any: return r + ".ReadAny()";
            case Shape.Tuple: return r + ".ReadTuple()";
            case Shape.NumberEnum: return $"({type}){r}.{(s_model.Enumeration(type)!.Type == "integer" ? "ReadInt32" : "ReadUInt32")}(\"lsproto.{type}\")";
            case Shape.Empty: return $"LsProto.EmptyObject.Read(ref {r})";
            case Shape.Map: return $"LspMaps.Read{MapHelper(type)}(ref {r})";
            case Shape.Array:
                string element = Element(type);
                return ShapeOf(element) switch
                {
                    Shape.String => r + ".ReadStrings()",
                    Shape.UInt32 => r + ".ReadUInt32s()",
                    Shape.Any => r + ".ReadAnys()",
                    Shape.NumberEnum => $"{r}.ReadEnums<{element}>(\"{GoName(type)}\")",
                    _ => $"{r}.ReadArray<{CSharp(element, element: true)}>(\"{GoName(type)}\")",
                };
            default: return $"{(s_members.Contains(type) ? "LsProto." : "")}{type}.Read(ref {r})";
        }
    }

    private static string WriteStatement(string go, string value)
    {
        string type = go.TrimStart('*');
        switch (ShapeOf(go))
        {
            case Shape.String: return $"w.String({value});";
            case Shape.Bool: return $"w.Bool({value});";
            case Shape.Int32 or Shape.UInt32: return $"w.Integer({value});";
            case Shape.NumberEnum: return $"w.Integer((long){value});";
            case Shape.Double: return $"w.Double({value});";
            case Shape.Any: return $"w.Any({value});";
            case Shape.Class: return $"w.Value({value});";
            case Shape.Map: return $"LspMaps.Write{MapHelper(type)}(w, {value});";
            case Shape.Array:
                return ShapeOf(Element(type)) switch
                {
                    Shape.String or Shape.UInt32 or Shape.Any or Shape.Class => $"w.Array({value});",
                    Shape.NumberEnum => $"w.Enums({value});",
                    _ => $"w.Structs({value});",
                };
            default: return $"{value}.Write(w);";
        }
    }

    private static readonly Dictionary<string, string[]> s_kinds = new()
    {
        ["string"] = ["String"], ["number"] = ["Number"], ["boolean"] = ["True", "False"], ["object"] = ["BeginObject"], ["array"] = ["BeginArray"],
    };

    private static void EmitUnionCodec(CodeWriter w, Union u)
    {
        s_members = [.. u.Arms.Select(a => a.Name)];
        w.Line();
        w.Open($"public readonly partial struct {u.Name} : ILspValue<{u.Name}>");
        w.Open($"public static {u.Name} Read(ref LspReader r)");
        if (u.Kinds is null)
        {
            EmitChoice(w, u, u.Value!);
        }
        else
        {
            w.Open("switch (r.PeekKind())");
            if (u.Nullable)
            {
                w.Line("case JsonKind.Null:");
                w.Push();
                w.Line("r.ReadNull();");
                w.Line("return default;");
                w.Pop();
            }
            foreach ((string kind, Choice choice) in u.Kinds)
            {
                foreach (string name in s_kinds[kind])
                {
                    w.Line($"case JsonKind.{name}:");
                }
                w.Push();
                EmitChoice(w, u, choice);
                w.Pop();
            }
            w.Line("default:");
            w.Push();
            w.Line($"throw r.InvalidKind(\"{u.Name}\");");
            w.Pop();
            w.Close();
        }
        w.Close();
        w.Line();
        string write = $"w.Union(_value, \"{u.Name}\", nullable: {(u.Nullable ? "true" : "false")});";
        if (HasNumber(u))
        {
            w.Open("public void Write(LspWriter w)");
            w.Open("if (_value == LspUnion.Number)");
            w.Line("w.Integer(_number);");
            w.Line("return;");
            w.Close();
            w.Line(write);
            w.Close();
        }
        else
        {
            w.Line("public void Write(LspWriter w) => " + write);
        }
        w.Close();
    }

    private static void EmitChoice(CodeWriter w, Union u, Choice c)
    {
        string Go(string arm) => u.Arms.First(a => a.Name == arm).Go;
        string Buffered(string arm) => ReadExpression(Go(arm), "s") + (s_model.Structure(Go(arm).TrimStart('*')) is not { IsValue: false } s ? ""
            : s.IsStrict ? $" ?? throw s.NullValue(\"lsproto.{s.Name}\")" : $" ?? new {s.Name}()");

        if (c.Only is { } only)
        {
            w.Line($"return {ReadExpression(Go(only))};");
            return;
        }
        if (c.Discriminator is { } discriminator)
        {
            string cases = string.Join(", ", c.Cases.Select(x => $"\"{x.Key}\""));
            w.Open($"switch (r.FindDiscriminator(\"{u.Name}\", \"{discriminator}\", \"{string.Concat(c.Cases.Select(x => $"\\u{x.Key.Length + 2:x4}\\\"{x.Key}\\\""))}\"u8, required: {(c.Otherwise is null ? "true" : "false")}))");
            for (int i = 0; i < c.Cases.Length; i++)
            {
                bool last = i == c.Cases.Length - 1 && c.Otherwise is null;
                w.Line(last ? $"default: // {c.Cases[i].Key}" : $"case {i}: // {c.Cases[i].Key}");
                w.Push();
                w.Line($"return {ReadExpression(Go(c.Cases[i].Arm))};");
                w.Pop();
            }
            if (c.Otherwise is { } other)
            {
                w.Line("default:");
                w.Push();
                w.Line($"return {ReadExpression(Go(other))};");
                w.Pop();
            }
            w.Close();
            return;
        }
        w.Line("{");
        w.Push();
        w.Line("LspReader s = r.ReadBuffered();");
        if (c.Cases.Length != 0)
        {
            w.Open($"switch (s.FindKey(\"{string.Concat(c.Cases.Select(x => $"\\u{x.Key.Length:x4}{x.Key}"))}\"u8))");
            for (int i = 0; i < c.Cases.Length; i++)
            {
                w.Line($"case {i}: // {c.Cases[i].Key}");
                w.Push();
                w.Line($"return {Buffered(c.Cases[i].Arm)};");
                w.Pop();
            }
            w.Line("default:");
            w.Push();
            w.Line(c.Otherwise is { } otherwise ? $"return {Buffered(otherwise)};" : $"throw r.InvalidValue(\"{u.Name}\");");
            w.Pop();
            w.Close();
        }
        else
        {
            foreach (string arm in c.Attempt)
            {
                string go = Go(arm);
                bool array = ShapeOf(go) == Shape.Array;
                string type = array ? Element(go).TrimStart('*') : go;
                w.Open($"if (s.Try{(array ? "Array" : "")}<{type}>(LsProto.{type}.Fields, out {CSharp(go)}? {Local(arm)}))");
                w.Line($"return {Local(arm)};");
                w.Close();
            }
            w.Line($"throw r.InvalidValue(\"{u.Name}\");");
        }
        w.Close();
    }

    private static void EmitRegisterOptionsReader(CodeWriter w)
    {
        s_members = [];
        w.Line();
        w.Open("public sealed partial class RegisterOptions");
        w.Line("/// <summary>Reads the options of a method; null for an unknown one.</summary>");
        w.Open("internal static RegisterOptions? Read(ref LspReader r, string method)");
        w.Open("switch (method)");
        foreach (IGrouping<string, Registration> group in s_model.Registrations.GroupBy(r => r.Options))
        {
            foreach (Registration r in group)
            {
                w.Line($"case {Quote(r.Method)}:");
            }
            w.Push();
            w.Line($"return new(new(method), {group.Key}.Read(ref r) ?? {(s_model.Structure(group.Key)!.IsStrict ? $"throw r.NullValue(\"lsproto.{group.Key}\")" : "new()")});");
            w.Pop();
        }
        w.Line("default:");
        w.Push();
        w.Line("return null;");
        w.Pop();
        w.Close();
        w.Close();
        w.Close();
    }

    private static void EmitResolvedWriters(CodeWriter w)
    {
        var done = new HashSet<string>();
        var queue = new Queue<string>(["ClientCapabilities"]);
        while (queue.TryDequeue(out string? name))
        {
            if (!done.Add(name))
            {
                continue;
            }
            Structure s = s_model.Structure(name)!;
            w.Line();
            w.Open($"public readonly partial struct Resolved{name} : ILspWritable");
            var zero = new List<string>();
            var writes = new List<string[]>();
            foreach (Property p in s.Properties)
            {
                (string isZero, string condition, string write) = ShapeOf(p.Go) switch
                {
                    Shape.Class when p.IsReference => ($"{p.Field}.IsZero", $"!{p.Field}.IsZero", $"{p.Field}.Write(w);"),
                    Shape.Bool => ($"!{p.Field}", p.Field, "w.Bool(true);"),
                    Shape.String => ($"{p.Field}.Length == 0", $"{p.Field}.Length != 0", $"w.String({p.Field});"),
                    Shape.StringEnum => ($"{p.Field} == default", $"{p.Field} != default", WriteStatement(p.Go, p.Field)),
                    Shape.Int32 or Shape.UInt32 or Shape.NumberEnum => ($"{p.Field} == 0", $"{p.Field} != 0", WriteStatement(p.Go, p.Field)),
                    Shape.Union => ($"!{p.Field}.HasValue", $"{p.Field}.HasValue", $"{p.Field}.Write(w);"),
                    Shape.Array => ($"_value.{p.Field} is null", $"_value?.{p.Field} is {{ }} {Local(p.Field)}", WriteStatement(p.Go, Local(p.Field))),
                    _ => throw new InvalidOperationException($"{name}.{p.Name}: no resolved form"),
                };
                zero.Add(isZero);
                writes.Add([condition, Name(p), write]);
                if (ShapeOf(p.Go) == Shape.Class)
                {
                    queue.Enqueue(p.Go.TrimStart('*'));
                }
            }
            w.Line("/// <summary>Whether every capability has its zero value; such an object is not written.</summary>");
            w.Line(zero.Count == 0 ? "public bool IsZero => true;" : $"public bool IsZero => _value is null || ({string.Join(" && ", zero)});");
            w.Line();
            w.Open("public void Write(LspWriter w)");
            w.Line("w.BeginObject();");
            foreach (string[] write in writes)
            {
                w.Open($"if ({write[0]})");
                w.Line($"w.Name({write[1]});");
                w.Line(write[2]);
                w.Close();
            }
            w.Line("w.EndObject();");
            w.Close();
            w.Close();
        }
    }

    private static string MapHelper(string go)
    {
        (string key, string value) = Entry(go);
        string name = Title(key) + "To" + (value.StartsWith("[]", StringComparison.Ordinal) ? Element(value).TrimStart('*') + "s" : Title(value.TrimStart('*')));
        s_maps[name] = go;
        return name;
    }

    private static void EmitMaps(CodeWriter w)
    {
        w.Line();
        w.Open("internal static class LspMaps");
        bool first = true;
        foreach ((string name, string go) in s_maps.ToArray())
        {
            (string key, string value) = Entry(go);
            string type = CSharp(go);
            if (!first)
            {
                w.Line();
            }
            first = false;
            w.Open($"public static {type} Read{name}(ref LspReader r)");
            w.Line($"{type} map = [];");
            w.Line($"LspObject o = r.BeginMap(\"{GoName(go)}\");");
            w.Open($"while (r.Next{(key == "string" ? "Key" : "UriKey")}(ref o, out {CSharp(key)}{(key == "string" ? "?" : "")} key))");
            w.Open($"if (!map.TryAdd(key, {(value == "any" ? "null" : "default!")}))");
            w.Line("throw r.DuplicateKey();");
            w.Close();
            w.Line($"map[key] = {ReadExpression(value)};");
            w.Close();
            w.Line("return map;");
            w.Close();
            w.Line();
            w.Open($"public static void Write{name}(LspWriter w, {type} map)");
            w.Line("w.BeginObject();");
            w.Open($"foreach ((var key, var value) in map)");
            w.Line("w.Key(key);");
            w.Line(WriteStatement(value, "value"));
            w.Close();
            w.Line("w.EndObject();");
            w.Close();
        }
        w.Close();
    }
}

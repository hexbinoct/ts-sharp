// The data model of lspModel.json (written by scripts/sync_lsp_model.py).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TsSharp.Generators.LsProto;

/// <summary>A property; <see cref="Go"/> is the type of the Go field.</summary>
internal sealed record Property(string Name, string Field, string Go, bool Optional, bool OmitZero, bool Nullable, bool IsReference, string? Doc)
{
    /// <summary>The value of a property whose type is a string literal: a constant in C#, not a field.</summary>
    public string? Literal { get; set; }

    public bool Required => !Optional && !OmitZero;

    /// <summary>The Go field can be nil, and its unmarshaler refuses a JSON null.</summary>
    public bool RejectNull => !Nullable && (Go[0] == '*' || Go.StartsWith("[]", StringComparison.Ordinal) || Go.StartsWith("map[", StringComparison.Ordinal));
}

/// <summary>An object type. <see cref="IsValue"/>: Go uses it without a pointer.</summary>
internal sealed record Structure(string Name, bool IsValue, string? Doc, Property[] Properties)
{
    /// <summary>Go: the type has the strict decoder of structcodec.go; the others use Go's lenient default.</summary>
    public bool IsStrict => Properties.Any(p => p.Required || (!p.OmitZero && p.RejectNull));
}

internal sealed record EnumValue(string Name, JsonElement Value, string? Doc);

internal sealed record Enumeration(string Name, string Type, string? Doc, EnumValue[] Values)
{
    public bool IsString => Type == "string";
}

internal sealed record Method(string Name, string Id, string Direction, string Params, string? Response, string? Result, string? Doc);

internal sealed record Registration(string Method, string Id, string Options);

internal sealed record Arm(string Name, string Go, string? Kind);

/// <summary>One way to recognize an arm: the key that must be present, or the value of the discriminator.</summary>
internal sealed record Case(string Key, string Arm);

/// <summary>How to choose between arms of the same JSON kind.</summary>
internal sealed record Choice(string? Only, string? Discriminator, Case[] Cases, string? Otherwise, string[] Attempt);

internal sealed record Union(string Name, bool Nullable, Arm[] Arms, Dictionary<string, Choice>? Kinds, Choice? Value);

internal sealed class Model
{
    public Structure[] Structures { get; }
    public Enumeration[] Enumerations { get; }
    public Method[] Requests { get; }
    public Method[] Notifications { get; }
    public Registration[] Registrations { get; }
    public Union[] Unions { get; }
    public (string Name, string Go)[] Aliases { get; }
    public HashSet<string> Compare { get; }

    private readonly Dictionary<string, string> _literals;
    private readonly Dictionary<string, Structure> _structures;
    private readonly Dictionary<string, Enumeration> _enumerations;
    private readonly HashSet<string> _unions;

    public Model(JsonElement root)
    {
        _literals = root.GetProperty("literals").EnumerateArray().ToDictionary(l => Text(l, "name")!, l => Text(l, "value")!);
        Structures = Array(root, "structures", s => new Structure(Text(s, "name")!, Flag(s, "value"), Text(s, "doc"), Array(s, "properties", ReadProperty)));
        Enumerations = Array(root, "enumerations", e => new Enumeration(Text(e, "name")!, Text(e, "type")!, Text(e, "doc"),
            Array(e, "values", v => new EnumValue(Text(v, "name")!, v.GetProperty("value").Clone(), Text(v, "doc")))));
        Requests = Array(root, "requests", ReadMethod);
        Notifications = Array(root, "notifications", ReadMethod);
        Registrations = Array(root, "registrations", r => new Registration(Text(r, "method")!, Text(r, "id")!, Text(r, "options")!));
        Unions = Array(root, "unions", ReadUnion);
        Aliases = Array(root, "aliases", a => (Text(a, "name")!, Text(a, "go")!));
        Compare = [.. root.GetProperty("compare").EnumerateArray().Select(c => c.GetString()!)];
        _structures = Structures.ToDictionary(s => s.Name);
        _enumerations = Enumerations.ToDictionary(e => e.Name);
        _unions = [.. Unions.Select(u => u.Name)];
    }

    public Structure? Structure(string name) => _structures.GetValueOrDefault(name);

    public Enumeration? Enumeration(string name) => _enumerations.GetValueOrDefault(name);

    public bool IsUnion(string name) => _unions.Contains(name);

    private Property ReadProperty(JsonElement p)
    {
        string go = Text(p, "go")!;
        return new Property(Text(p, "name")!, Text(p, "field")!, go, Flag(p, "optional"), Flag(p, "omitzero"), Flag(p, "nullable"),
            p.GetProperty("type").GetProperty("kind").GetString() == "reference", Text(p, "doc"))
        {
            Literal = _literals.GetValueOrDefault(go),
        };
    }

    private static Method ReadMethod(JsonElement m) => new(Text(m, "method")!, Text(m, "id")!, Text(m, "direction")!, Text(m, "params")!, Text(m, "response"),
        Text(m, "result"), Text(m, "doc"));

    private static Union ReadUnion(JsonElement u)
    {
        JsonElement dispatch = u.GetProperty("dispatch");
        return new Union(
            Text(u, "name")!,
            Flag(u, "nullable"),
            Array(u, "arms", a => new Arm(Text(a, "name")!, Text(a, "go")!, Text(a, "kind"))),
            dispatch.TryGetProperty("kinds", out JsonElement kinds) ? kinds.EnumerateObject().ToDictionary(k => k.Name, k => ReadChoice(k.Value)) : null,
            dispatch.TryGetProperty("value", out JsonElement value) ? ReadChoice(value) : null);
    }

    private static Choice ReadChoice(JsonElement c) => new(
        Text(c, "only"),
        Text(c, "discriminator"),
        c.TryGetProperty("cases", out _) ? Array(c, "cases", x => new Case((Text(x, "key") ?? Text(x, "value"))!, Text(x, "arm")!)) : [],
        Text(c, "otherwise"),
        c.TryGetProperty("attempt", out _) ? Array(c, "attempt", x => x.GetString()!) : []);

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) ? v.GetString() : null;

    private static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.GetBoolean();

    private static T[] Array<T>(JsonElement e, string name, Func<JsonElement, T> read) => [.. e.GetProperty(name).EnumerateArray().Select(read)];
}

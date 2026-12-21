// Ported from TypeScript v7.1.2: tsc/internal/packagejson/expected.go, tsc/internal/packagejson/validated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.PackageJsonParsing;

/// <summary>Go: <c>packagejson.TypeValidatedField</c>.</summary>
public interface ITypeValidatedField
{
    bool IsPresent();

    bool IsValid();

    string ExpectedJSONType();

    string ActualJSONType();
}

/// <summary>
/// Go: <c>packagejson.Expected[T]</c> — a package.json field that is expected to have JSON type T, remembering what
/// was actually there. A field that is absent is not present; <c>null</c> sets <see cref="Null"/>; a value of the
/// wrong type is present but not <see cref="Valid"/>.
/// </summary>
public struct Expected<T> : ITypeValidatedField
{
    private string? _actualJSONType;

    public bool Null;

    public bool Valid;

    /// <summary>The decoded value. For <c>string</c> the zero value reads as "" (Go's zero string), never null.</summary>
    public T Value
    {
        readonly get => typeof(T) == typeof(string) && field is null ? (T)(object)"" : field;
        set;
    }

    internal Expected(T value, bool valid, string actualJSONType)
    {
        Value = value;
        Valid = valid;
        Null = false;
        _actualJSONType = actualJSONType;
    }

    /// <summary>Go: <c>Expected.UnmarshalJSON</c>. <paramref name="decode"/> is Go's strict <c>json.Unmarshal(data,
    /// &amp;e.Value)</c> (default options, so duplicate member names are an error); it receives the current value so
    /// struct targets can be decoded in place.</summary>
    internal void Unmarshal(JsonNode node, Func<JsonNode, T, (T value, Exception? err)> decode)
    {
        if (node.Kind == JsonKind.Null)
        {
            this = new Expected<T> { Null = true, _actualJSONType = "null" };
            return;
        }
        (T value, Exception? err) = node.HasDuplicateNames() ? (Value, JsonParser.DuplicateName) : decode(node, Value);
        if (err is null)
        {
            Value = value;
            Valid = true;
        }
        else if (typeof(T) != typeof(string) && typeof(T) != typeof(bool))
        {
            // Go decodes collections and structs in place, so a failed decode leaves them partially populated.
            Value = value;
        }
        _actualJSONType = node.ActualJSONType();
    }

    public readonly bool IsPresent() => !string.IsNullOrEmpty(_actualJSONType);

    public readonly (T value, bool ok) GetValue() => (Value, Valid);

    /// <summary>C# convenience for <see cref="GetValue"/>.</summary>
    public readonly bool TryGetValue(out T value)
    {
        value = Value;
        return Valid;
    }

    public readonly bool IsValid() => Valid;

    /// <summary>Go: uses <c>reflect.TypeFor[T]().Kind()</c>.</summary>
    public readonly string ExpectedJSONType() => ExpectedJSONTypeOf();

    internal static string ExpectedJSONTypeOf()
    {
        Type t = typeof(T);
        if (t == typeof(string)) return "string";
        if (t == typeof(bool)) return "boolean";
        if (t.IsArray || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))) return "array";
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>)) return "object";
        if (t == typeof(int) || t == typeof(sbyte) || t == typeof(short) || t == typeof(long) ||
            t == typeof(uint) || t == typeof(byte) || t == typeof(ushort) || t == typeof(ulong) || t == typeof(nint) || t == typeof(nuint))
        {
            return "number";
        }
        return "unknown";
    }

    public readonly string ActualJSONType() => _actualJSONType ?? "";
}

public static partial class PackageJsonUtil
{
    /// <summary>Go: <c>packagejson.ExpectedOf</c>.</summary>
    public static Expected<T> ExpectedOf<T>(T value) => new(value, valid: true, Expected<T>.ExpectedJSONTypeOf());
}

// Ported from TypeScript v7.1.2: tsc/internal/packagejson/jsonvalue.go, tsc/internal/packagejson/exportsorimports.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;
using TsSharp.Collections;

namespace TsSharp.PackageJsonParsing;

/// <summary>Go: <c>packagejson.JSONValueType</c>.</summary>
public enum JSONValueType : sbyte
{
    NotPresent = 0,
    Null = 1,
    String = 2,
    Number = 3,
    Boolean = 4,
    Array = 5,
    Object = 6,
}

public static class JSONValueTypeExtensions
{
    extension(JSONValueType t)
    {
        /// <summary>Go: <c>JSONValueType.String()</c>.</summary>
        public string String() => t switch
        {
            JSONValueType.Null => "null",
            JSONValueType.String => "string",
            JSONValueType.Number => "number",
            JSONValueType.Boolean => "boolean",
            JSONValueType.Array => "array",
            JSONValueType.Object => "object",
            _ => "unknown(" + ((int)t).ToString(CultureInfo.InvariantCulture) + ")",
        };
    }
}

/// <summary>
/// Go: <c>packagejson.JSONValue</c> — an arbitrary JSON value. <see cref="Value"/> is null (absent or JSON null),
/// a <see cref="string"/>, a boxed <see cref="double"/>, a boxed <see cref="bool"/>, a <see cref="JSONValue"/>[] or
/// an <see cref="OrderedMap{K, V}"/> of <see cref="JSONValue"/>.
/// </summary>
public struct JSONValue
{
    public JSONValueType Type;

    public object? Value;

    public readonly bool IsPresent() => Type != JSONValueType.NotPresent;

    public readonly bool IsFalsy() => Type switch
    {
        JSONValueType.NotPresent or JSONValueType.Null => true,
        JSONValueType.String => (string)Value! == "",
        JSONValueType.Number => (double)Value! == 0,
        JSONValueType.Boolean => !(bool)Value!,
        _ => false,
    };

    public readonly OrderedMap<string, JSONValue> AsObject()
    {
        if (Type != JSONValueType.Object) throw new InvalidOperationException($"expected object, got {Type.String()}");
        return (OrderedMap<string, JSONValue>)Value!;
    }

    public readonly JSONValue[] AsArray()
    {
        if (Type != JSONValueType.Array) throw new InvalidOperationException($"expected array, got {Type.String()}");
        return (JSONValue[])Value!;
    }

    public readonly string AsString()
    {
        if (Type != JSONValueType.String) throw new InvalidOperationException($"expected string, got {Type.String()}");
        return (string)Value!;
    }

    /// <summary>Go: <c>(*JSONValue).UnmarshalJSONFrom</c>.</summary>
    internal static (JSONValue value, Exception? err) Decode(JsonNode node, bool allowDuplicateNames)
    {
        (JSONValueType type, object? value, Exception? err) = DecodeCore(node, allowDuplicateNames, static (n, allow) => Decode(n, allow));
        return (new JSONValue { Type = type, Value = value }, err);
    }

    /// <summary>Go: <c>unmarshalJSONValueFrom[T]</c>, generic over the element type T (JSONValue or ExportsOrImports).</summary>
    internal static (JSONValueType type, object? value, Exception? err) DecodeCore<T>(JsonNode node, bool allowDuplicateNames,
        Func<JsonNode, bool, (T value, Exception? err)> decodeElement)
    {
        switch (node.Kind)
        {
            case JsonKind.Null:
                return (JSONValueType.Null, null, null);
            case JsonKind.String:
                return (JSONValueType.String, node.String!, null);
            case JsonKind.Array:
            {
                var elements = new T[node.Items!.Length];
                for (int i = 0; i < elements.Length; i++)
                {
                    (T element, Exception? err) = decodeElement(node.Items[i], allowDuplicateNames);
                    if (err is not null) return (JSONValueType.NotPresent, null, err);
                    elements[i] = element;
                }
                return (JSONValueType.Array, elements, null);
            }
            case JsonKind.Object:
            {
                // Go: collections.OrderedMap.UnmarshalJSONFrom — Set keeps the first position of a repeated key.
                var obj = new OrderedMap<string, T>(node.Members!.Length);
                bool checkDuplicates = !allowDuplicateNames && node.Members.Length > 1;
                foreach ((string name, JsonNode member) in node.Members)
                {
                    if (checkDuplicates && obj.Has(name)) return (JSONValueType.NotPresent, null, JsonParser.DuplicateName);
                    (T element, Exception? err) = decodeElement(member, allowDuplicateNames);
                    if (err is not null) return (JSONValueType.NotPresent, null, err);
                    obj.Set(name, element);
                }
                return (JSONValueType.Object, obj, null);
            }
            case JsonKind.True:
                return (JSONValueType.Boolean, true, null);
            case JsonKind.False:
                return (JSONValueType.Boolean, false, null);
            default:
                return (JSONValueType.Number, node.Number, null);
        }
    }
}

/// <summary>Go: <c>packagejson.objectKind</c>.</summary>
internal enum ObjectKind : sbyte
{
    Unknown = 0,
    Subpaths = 1,
    Conditions = 2,
    Imports = 3,
    Invalid = 4,
}

/// <summary>
/// Go: <c>packagejson.ExportsOrImports</c> — a JSONValue whose arrays and objects contain ExportsOrImports values.
/// Go embeds JSONValue; its members are forwarded here.
/// </summary>
public struct ExportsOrImports
{
    public JSONValue JSONValue;

    public JSONValueType Type
    {
        readonly get => JSONValue.Type;
        set => JSONValue.Type = value;
    }

    public object? Value
    {
        readonly get => JSONValue.Value;
        set => JSONValue.Value = value;
    }

    public readonly bool IsPresent() => JSONValue.IsPresent();

    public readonly bool IsFalsy() => JSONValue.IsFalsy();

    public readonly string AsString() => JSONValue.AsString();

    /// <summary>Go: <c>(*ExportsOrImports).UnmarshalJSONFrom</c>.</summary>
    internal static (ExportsOrImports value, Exception? err) Decode(JsonNode node, bool allowDuplicateNames)
    {
        (JSONValueType type, object? value, Exception? err) =
            JSONValue.DecodeCore(node, allowDuplicateNames, static (n, allow) => Decode(n, allow));
        return (new ExportsOrImports { JSONValue = new JSONValue { Type = type, Value = value } }, err);
    }

    public readonly OrderedMap<string, ExportsOrImports> AsObject()
    {
        if (Type != JSONValueType.Object) throw new InvalidOperationException("expected object");
        return (OrderedMap<string, ExportsOrImports>)Value!;
    }

    public readonly ExportsOrImports[] AsArray()
    {
        if (Type != JSONValueType.Array) throw new InvalidOperationException("expected array");
        return (ExportsOrImports[])Value!;
    }

    // Go uses value receivers here, so initObjectKind's cached result is discarded after each call; the kind is
    // recomputed every time, as in Go.
    public readonly bool IsSubpaths() => GetObjectKind() == ObjectKind.Subpaths;

    public readonly bool IsImports() => GetObjectKind() == ObjectKind.Imports;

    public readonly bool IsConditions() => GetObjectKind() == ObjectKind.Conditions;

    /// <summary>Go: <c>initObjectKind</c>.</summary>
    private readonly ObjectKind GetObjectKind()
    {
        if (Type != JSONValueType.Object) return ObjectKind.Unknown;
        OrderedMap<string, ExportsOrImports> obj = AsObject();
        if (obj.Size() > 0)
        {
            bool seenDot = false, seenHash = false, seenOther = false;
            foreach (string k in obj.Keys())
            {
                if (k.Length > 0)
                {
                    seenDot = seenDot || k[0] == '.';
                    seenHash = seenHash || k[0] == '#';
                    seenOther = seenOther || (k[0] != '.' && k[0] != '#');
                    if (seenOther && (seenDot || seenHash)) return ObjectKind.Invalid;
                }
            }
            if (seenDot) return ObjectKind.Subpaths;
            if (seenHash) return ObjectKind.Imports;
        }
        return ObjectKind.Conditions;
    }
}

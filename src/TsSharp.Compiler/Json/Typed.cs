// Typed decoding helpers: the encoding/json/v2 unmarshal rules for Go struct fields of basic types, used by the
// hand-written UnmarshalJSONFrom methods that replace Go's reflection (jsonrpc, ipc, contentmapper, tracing).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace TsSharp.Json;

public static partial class JsonUtil
{
    private static JsonError CannotUnmarshal(JsonKind kind, string goType) =>
        new("json: cannot unmarshal JSON " + KindName(kind) + " into Go " + goType);

    /// <summary>
    /// Reads an object, calling <paramref name="member"/> with each name; the callback must consume the value
    /// (unknown members: <see cref="Decoder.SkipValue"/>, as Go's default ignores them). Returns false for JSON null
    /// (Go leaves the struct unchanged).
    /// </summary>
    public static bool ReadObject(Decoder dec, string goType, Action<string> member)
    {
        Token t = dec.ReadToken();
        if (t.Kind() == JsonKind.Null)
        {
            return false;
        }
        if (t.Kind() != JsonKind.BeginObject)
        {
            throw CannotUnmarshal(t.Kind(), goType);
        }
        while (dec.PeekKind() != JsonKind.EndObject)
        {
            string name = dec.ReadToken().String();
            member(name);
        }
        dec.ReadToken();
        return true;
    }

    /// <summary>Reads an array, calling <paramref name="element"/> for each element; returns false for JSON null.</summary>
    public static bool ReadArray(Decoder dec, string goType, Action element)
    {
        Token t = dec.ReadToken();
        if (t.Kind() == JsonKind.Null)
        {
            return false;
        }
        if (t.Kind() != JsonKind.BeginArray)
        {
            throw CannotUnmarshal(t.Kind(), goType);
        }
        while (dec.PeekKind() != JsonKind.EndArray)
        {
            element();
        }
        dec.ReadToken();
        return true;
    }

    /// <summary>Go: unmarshal into a <c>string</c> field (null leaves it unchanged).</summary>
    public static string ReadString(Decoder dec, string current)
    {
        Token t = dec.ReadToken();
        return t.Kind() switch
        {
            JsonKind.String => t.String(),
            JsonKind.Null => current,
            _ => throw CannotUnmarshal(t.Kind(), "string"),
        };
    }

    /// <summary>Go: unmarshal into a <c>bool</c> field (null leaves it unchanged).</summary>
    public static bool ReadBool(Decoder dec, bool current)
    {
        Token t = dec.ReadToken();
        return t.Kind() switch
        {
            JsonKind.True => true,
            JsonKind.False => false,
            JsonKind.Null => current,
            _ => throw CannotUnmarshal(t.Kind(), "bool"),
        };
    }

    /// <summary>Go: unmarshal into a <c>float64</c> field (null leaves it unchanged).</summary>
    public static double ReadFloat64(Decoder dec, double current)
    {
        Token t = dec.ReadToken();
        return t.Kind() switch
        {
            JsonKind.Number => t.Float(),
            JsonKind.Null => current,
            _ => throw CannotUnmarshal(t.Kind(), "float64"),
        };
    }

    /// <summary>
    /// Go: unmarshal into a signed integer field of the given range (Go v2 accepts only integer syntax, and reports
    /// out-of-range values). Null leaves it unchanged.
    /// </summary>
    public static long ReadInt(Decoder dec, long current, long min, long max, string goType)
    {
        Token t = dec.ReadToken();
        switch (t.Kind())
        {
            case JsonKind.Null:
                return current;
            case JsonKind.Number:
                string literal = t.String();
                if (literal.AsSpan().IndexOfAny(".eE") >= 0)
                {
                    throw new JsonError("json: cannot unmarshal JSON number " + literal + " into Go " + goType + ": cannot parse as integer");
                }
                if (!long.TryParse(literal, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value) || value < min || value > max)
                {
                    throw new JsonError("json: cannot unmarshal JSON number " + literal + " into Go " + goType + ": value out of range");
                }
                return value;
            default:
                throw CannotUnmarshal(t.Kind(), goType);
        }
    }

    /// <summary>Go: unmarshal into an <c>int32</c> field.</summary>
    public static int ReadInt32(Decoder dec, int current) => (int)ReadInt(dec, current, int.MinValue, int.MaxValue, "int32");

    /// <summary>Go: unmarshal into an <c>int</c> field (64-bit in Go; values must fit a C# int, which holds positions).</summary>
    public static int ReadIntField(Decoder dec, int current) => (int)ReadInt(dec, current, int.MinValue, int.MaxValue, "int");

    /// <summary>Go: unmarshal into a <c>uint8</c> field.</summary>
    public static byte ReadUint8(Decoder dec, byte current) => (byte)ReadInt(dec, current, 0, byte.MaxValue, "uint8");

    /// <summary>Go: unmarshal into a <c>[]string</c> field; null yields Go's nil slice.</summary>
    public static string[]? ReadStringSlice(Decoder dec)
    {
        var list = new List<string>();
        if (!ReadArray(dec, "[]string", () => list.Add(ReadString(dec, ""))))
        {
            return null;
        }
        return list.ToArray();
    }
}

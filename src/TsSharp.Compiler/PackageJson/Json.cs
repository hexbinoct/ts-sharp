// The subset of Go's encoding/json/v2 behaviour that tsc/internal/packagejson relies on (tsgo calls it through its
// internal/json wrapper): strict RFC 8259 syntax, case-sensitive member matching, unknown members ignored, JSON null
// decodes to the zero value, duplicate member names rejected unless AllowDuplicateNames(true), and every error is
// fatal (decoding stops at the first one, leaving earlier members populated).
//
// The text is tokenized with System.Text.Json's Utf8JsonReader (span based, over a pooled UTF-8 buffer) into a small
// immutable tree that keeps member order and duplicates, and the packagejson types are decoded from that tree.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace TsSharp.PackageJsonParsing;

/// <summary>The kind of a parsed JSON value.</summary>
internal enum JsonKind : byte
{
    Null,
    String,
    Number,
    True,
    False,
    Array,
    Object,
}

/// <summary>A parsed JSON value; members keep document order and duplicates.</summary>
internal sealed class JsonNode
{
    public JsonKind Kind;
    public string? String;
    public double Number;
    public JsonNode[]? Items;
    public (string Name, JsonNode Value)[]? Members;

    public static readonly JsonNode NullNode = new() { Kind = JsonKind.Null };
    public static readonly JsonNode TrueNode = new() { Kind = JsonKind.True };
    public static readonly JsonNode FalseNode = new() { Kind = JsonKind.False };

    /// <summary>Go: the first byte of the raw value, as <c>Expected.UnmarshalJSON</c> inspects it.</summary>
    public string ActualJSONType() => Kind switch
    {
        JsonKind.Null => "null",
        JsonKind.String => "string",
        JsonKind.True or JsonKind.False => "boolean",
        JsonKind.Array => "array",
        JsonKind.Object => "object",
        _ => "number",
    };

    /// <summary>Go v2 rejects duplicate member names (anywhere inside a value) unless AllowDuplicateNames is set.</summary>
    public bool HasDuplicateNames()
    {
        switch (Kind)
        {
            case JsonKind.Array:
                foreach (JsonNode item in Items!)
                {
                    if (item.HasDuplicateNames()) return true;
                }
                return false;
            case JsonKind.Object:
                (string Name, JsonNode Value)[] members = Members!;
                if (members.Length > 1)
                {
                    var seen = new HashSet<string>(members.Length, StringComparer.Ordinal);
                    foreach ((string name, _) in members)
                    {
                        if (!seen.Add(name)) return true;
                    }
                }
                foreach ((_, JsonNode value) in members)
                {
                    if (value.HasDuplicateNames()) return true;
                }
                return false;
            default:
                return false;
        }
    }
}

/// <summary>Errors from the packagejson JSON decoding (Go: jsontext.SyntacticError / json.SemanticError).</summary>
public sealed class JsonError(string message, Exception? inner = null) : Exception(message, inner);

internal static class JsonParser
{
    // Go's jsontext limits nesting to 10000; Utf8JsonReader's default (64) is far too low.
    private const int MaxDepth = 10000;

    /// <summary>Parses a complete JSON text (one value, optional surrounding whitespace).</summary>
    public static (JsonNode? node, Exception? err) Parse(string text)
    {
        // PERF: encode into a pooled buffer and tokenize the UTF-8 span (Go decodes the []byte directly).
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(text.Length));
        try
        {
            int length = Encoding.UTF8.GetBytes(text, buffer);
            return Parse(buffer.AsSpan(0, length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static (JsonNode? node, Exception? err) Parse(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = MaxDepth,
            AllowMultipleValues = false,
        });
        try
        {
            if (!reader.Read()) return (null, new JsonError("unexpected EOF"));
            JsonNode node = ReadValue(ref reader);
            if (reader.Read()) return (null, new JsonError("invalid character after top-level value"));
            return (node, null);
        }
        catch (JsonException e)
        {
            return (null, new JsonError(e.Message, e));
        }
        catch (InvalidOperationException e)
        {
            // e.g. an escaped lone surrogate, which Go rejects as invalid UTF-8.
            return (null, new JsonError(e.Message, e));
        }
    }

    private static JsonNode ReadValue(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return JsonNode.NullNode;
            case JsonTokenType.True:
                return JsonNode.TrueNode;
            case JsonTokenType.False:
                return JsonNode.FalseNode;
            case JsonTokenType.String:
                return new JsonNode { Kind = JsonKind.String, String = reader.GetString() };
            case JsonTokenType.Number:
                // Go: a JSON number decoded into `any` is a float64 (strconv.ParseFloat); overflow is an error.
                if (!reader.TryGetDouble(out double d) || !double.IsFinite(d))
                {
                    throw new JsonException("cannot unmarshal JSON number into Go float64: value out of range");
                }
                return new JsonNode { Kind = JsonKind.Number, Number = d };
            case JsonTokenType.StartArray:
            {
                var items = new List<JsonNode>();
                while (true)
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.EndArray) break;
                    items.Add(ReadValue(ref reader));
                }
                return new JsonNode { Kind = JsonKind.Array, Items = items.ToArray() };
            }
            case JsonTokenType.StartObject:
            {
                var members = new List<(string, JsonNode)>();
                while (true)
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.EndObject) break;
                    string name = reader.GetString()!;
                    reader.Read();
                    members.Add((name, ReadValue(ref reader)));
                }
                return new JsonNode { Kind = JsonKind.Object, Members = members.ToArray() };
            }
            default:
                throw new JsonException("unexpected token " + reader.TokenType);
        }
    }

    // Go's default decoding of a JSON value into concrete Go types.

    /// <summary>Go: unmarshal into <c>string</c>.</summary>
    public static (string value, Exception? err) DecodeString(JsonNode node) => node.Kind switch
    {
        JsonKind.String => (node.String!, null),
        JsonKind.Null => ("", null),
        _ => ("", Mismatch(node, "string")),
    };

    /// <summary>Go: unmarshal into <c>bool</c>.</summary>
    public static (bool value, Exception? err) DecodeBool(JsonNode node) => node.Kind switch
    {
        JsonKind.True => (true, null),
        JsonKind.False or JsonKind.Null => (false, null),
        _ => (false, Mismatch(node, "bool")),
    };

    /// <summary>Go: unmarshal into <c>[]string</c>. Null gives a nil slice; decoding stops at the first bad element.</summary>
    public static (string[]? value, Exception? err) DecodeStringSlice(JsonNode node)
    {
        if (node.Kind == JsonKind.Null) return (null, null);
        if (node.Kind != JsonKind.Array) return (null, Mismatch(node, "[]string"));
        var result = new List<string>(node.Items!.Length);
        foreach (JsonNode item in node.Items)
        {
            (string s, Exception? err) = DecodeString(item);
            if (err is not null) return (result.ToArray(), err);
            result.Add(s);
        }
        return (result.ToArray(), null);
    }

    /// <summary>Go: unmarshal into <c>map[string]string</c>. Null gives a nil map.</summary>
    public static (Dictionary<string, string>? value, Exception? err) DecodeStringMap(JsonNode node)
    {
        if (node.Kind == JsonKind.Null) return (null, null);
        if (node.Kind != JsonKind.Object) return (null, Mismatch(node, "map[string]string"));
        var result = new Dictionary<string, string>(node.Members!.Length, StringComparer.Ordinal);
        foreach ((string name, JsonNode value) in node.Members)
        {
            (string s, Exception? err) = DecodeString(value);
            if (err is not null) return (result, err);
            result[name] = s;
        }
        return (result, null);
    }

    public static Exception Mismatch(JsonNode node, string goType) =>
        new JsonError($"json: cannot unmarshal JSON {node.ActualJSONType()} into Go {goType}");

    public static readonly Exception DuplicateName = new JsonError("jsontext: duplicate object member name");
}

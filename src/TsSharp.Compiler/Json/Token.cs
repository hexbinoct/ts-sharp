// Ported from TypeScript v7.1.2: tsc/internal/json/json.go (the jsontext.Kind / jsontext.Token aliases it re-exports;
// semantics follow Go's encoding/json/jsontext).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;

namespace TsSharp.Json;

/// <summary>
/// Go: <c>json.Kind</c> (= <c>jsontext.Kind</c>), the kind of a JSON token, represented by the first character of its
/// syntax. DIVERGENCE (naming only): called <c>JsonKind</c> so it never clashes with <c>TsSharp.Ast.Kind</c>.
/// </summary>
public enum JsonKind : byte
{
    Invalid = 0,
    Null = (byte)'n',
    False = (byte)'f',
    True = (byte)'t',
    String = (byte)'"',
    Number = (byte)'0',
    BeginObject = (byte)'{',
    EndObject = (byte)'}',
    BeginArray = (byte)'[',
    EndArray = (byte)']',
}

/// <summary>Go: <c>jsontext.Token</c> — a lexical JSON token (a delimiter, literal, string or number).</summary>
public readonly struct Token
{
    private readonly JsonKind _kind;
    // String tokens: the unquoted value. Number tokens: the JSON number literal text.
    private readonly string? _text;

    private Token(JsonKind kind, string? text)
    {
        _kind = kind;
        _text = text;
    }

    public static readonly Token Null = new(JsonKind.Null, null);
    public static readonly Token False = new(JsonKind.False, null);
    public static readonly Token True = new(JsonKind.True, null);
    public static readonly Token BeginObject = new(JsonKind.BeginObject, null);
    public static readonly Token EndObject = new(JsonKind.EndObject, null);
    public static readonly Token BeginArray = new(JsonKind.BeginArray, null);
    public static readonly Token EndArray = new(JsonKind.EndArray, null);

    /// <summary>Go: <c>jsontext.Bool</c>.</summary>
    public static Token Bool(bool b) => b ? True : False;

    /// <summary>Go: <c>jsontext.String</c>.</summary>
    public static Token String(string s) => new(JsonKind.String, s ?? "");

    /// <summary>Go: <c>jsontext.Float</c> — formatted like ES6 number-to-string (see <see cref="JsonUtil.AppendFloat"/>).</summary>
    public static Token Float(double d) => new(JsonKind.Number, JsonUtil.FormatFloat(d));

    /// <summary>Go: <c>jsontext.Int</c>.</summary>
    public static Token Int(long n) => new(JsonKind.Number, n.ToString(CultureInfo.InvariantCulture));

    /// <summary>Go: <c>jsontext.Uint</c>.</summary>
    public static Token Uint(ulong n) => new(JsonKind.Number, n.ToString(CultureInfo.InvariantCulture));

    /// <summary>A number token from already validated JSON number text (used by the decoder).</summary>
    internal static Token RawNumber(string literal) => new(JsonKind.Number, literal);

    /// <summary>Go: <c>Token.Kind</c>.</summary>
    public JsonKind Kind() => _kind;

    /// <summary>Go: <c>Token.Bool</c>.</summary>
    public bool Bool() => _kind switch
    {
        JsonKind.True => true,
        JsonKind.False => false,
        _ => throw new InvalidOperationException("JSON token is not a boolean: " + _kind),
    };

    /// <summary>Go: <c>Token.String</c> — the unquoted string value for string tokens, the raw literal for numbers.</summary>
    public string String() => _kind switch
    {
        JsonKind.String or JsonKind.Number => _text ?? "",
        JsonKind.Null => "null",
        JsonKind.True => "true",
        JsonKind.False => "false",
        JsonKind.Invalid => "<invalid json.Token>",
        _ => ((char)(byte)_kind).ToString(),
    };

    /// <summary>Go: <c>Token.Float</c>.</summary>
    public double Float()
    {
        if (_kind != JsonKind.Number)
        {
            throw new InvalidOperationException("JSON token is not a number: " + _kind);
        }
        // Go strconv.ParseFloat and .NET double.Parse are both correctly rounded for decimal input.
        return double.Parse(_text.AsSpan(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    public override string ToString() => String();
}

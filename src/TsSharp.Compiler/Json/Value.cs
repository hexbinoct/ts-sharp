// Go: jsontext.Value (json.Value in tsgo's json package) — raw, already-encoded JSON text.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.Json;

/// <summary>
/// Go: <c>json.Value</c> (<c>jsontext.Value</c>, a <c>[]byte</c> of raw JSON). <see cref="Text"/> is null for Go's nil
/// value. It marshals verbatim and unmarshals as the raw text of the next value.
/// </summary>
public readonly record struct JsonValue(string? Text) : MarshalerTo
{
    /// <summary>Go: <c>v == nil</c>.</summary>
    public bool IsNil => Text is null;

    /// <summary>Go: <c>len(v)</c>.</summary>
    public int Len() => Text?.Length ?? 0;

    /// <summary>Go: <c>jsontext.Value.Kind</c> — the kind of the first token ('n', 'f', 't', '"', '0', '{', '[', or 0).</summary>
    public char Kind()
    {
        ReadOnlySpan<char> text = (Text ?? "").AsSpan().TrimStart(" \t\r\n");
        if (text.Length == 0)
        {
            return '\0';
        }
        char c = text[0];
        return c switch
        {
            'n' or 'f' or 't' or '"' or '{' or '[' => c,
            '-' or (>= '0' and <= '9') => '0',
            _ => '\0',
        };
    }

    public override string ToString() => Text ?? "";

    public void MarshalJSONTo(Encoder enc)
    {
        if (string.IsNullOrEmpty(Text))
        {
            throw new JsonError("jsontext: unexpected EOF");
        }
        enc.WriteRawValue(Text);
    }

    /// <summary>Go: <c>json.UnmarshalDecode(dec, &amp;v)</c> with <c>v json.Value</c>.</summary>
    public static JsonValue Read(Decoder dec) => new(dec.ReadValue());
}

// Go: jsontext.Value (json.Value in tsgo's json package) — raw, already-encoded JSON text.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;

namespace TsSharp.Json;

/// <summary>
/// Go: <c>json.Value</c> (<c>jsontext.Value</c>, a <c>[]byte</c> of raw JSON), as text or as the UTF-8 bytes it came in.
/// <see cref="Text"/> is null for Go's nil value. It marshals verbatim and unmarshals as the raw text of the next value.
/// </summary>
public readonly struct JsonValue : MarshalerTo
{
    private readonly string? _text;
    private readonly ReadOnlyMemory<byte> _utf8;

    public JsonValue(string? text) => _text = text;

    public JsonValue(ReadOnlyMemory<byte> utf8) => _utf8 = utf8;

    /// <summary>The value as text; decodes the bytes if there are only those.</summary>
    public string? Text => _text ?? (_utf8.Length == 0 ? null : Encoding.UTF8.GetString(_utf8.Span));

    /// <summary>The value as UTF-8; encodes the text if there is only that.</summary>
    public ReadOnlyMemory<byte> Utf8 => _text is null ? _utf8 : Encoding.UTF8.GetBytes(_text);

    /// <summary>Go: <c>v == nil</c>.</summary>
    public bool IsNil => _text is null && _utf8.Length == 0;

    /// <summary>Go: <c>len(v)</c>, in the units it is stored in.</summary>
    public int Len() => _text?.Length ?? _utf8.Length;

    /// <summary>Go: <c>jsontext.Value.Kind</c> — the kind of the first token ('n', 'f', 't', '"', '0', '{', '[', or 0).</summary>
    public char Kind()
    {
        char c = '\0';
        if (_text is not null)
        {
            ReadOnlySpan<char> text = _text.AsSpan().TrimStart(" \t\r\n");
            c = text.Length == 0 ? '\0' : text[0];
        }
        else
        {
            ReadOnlySpan<byte> bytes = _utf8.Span.TrimStart(" \t\r\n"u8);
            c = bytes.Length == 0 ? '\0' : (char)bytes[0];
        }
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
        if (Len() == 0)
        {
            throw new JsonError("jsontext: unexpected EOF");
        }
        enc.WriteRawValue(Text!);
    }

    /// <summary>Go: <c>json.UnmarshalDecode(dec, &amp;v)</c> with <c>v json.Value</c>.</summary>
    public static JsonValue Read(Decoder dec) => new(dec.ReadValue());
}

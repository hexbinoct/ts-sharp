// The encoder behind the generated Write methods. Its output is byte for byte that of Go's encoding/json/v2 with
// AllowInvalidUTF8, as TypeScript v7.1.2's tsc/internal/json sets it up.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using TsSharp.Json;
using TsSharp.JsonRpc;

namespace TsSharp.Lsp.LsProto;

/// <summary>Something that writes itself as JSON.</summary>
public interface ILspWritable
{
    void Write(LspWriter w);
}

/// <summary>
/// Writes compact UTF-8 JSON to a buffer that grows. Commas need no state: one goes before everything but the first
/// thing in an object or array, which is when the last byte is an opening bracket. No complete value ends in one.
/// </summary>
public sealed partial class LspWriter
{
    private byte[] _buffer;
    private int _length;

    public LspWriter(int capacity = 256) => _buffer = new byte[capacity];

    /// <summary>What was written, valid until the next write.</summary>
    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

    /// <summary>Starts over, keeping the buffer.</summary>
    public void Clear() => _length = 0;

    /// <summary>Room for <paramref name="size"/> bytes at the current position.</summary>
    private Span<byte> Reserve(int size)
    {
        if (_buffer.Length - _length < size)
        {
            Grow(size);
        }
        return _buffer.AsSpan(_length);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int size) => System.Array.Resize(ref _buffer, (int)Math.Min(System.Array.MaxLength, Math.Max((long)_buffer.Length * 2, (long)_length + size)));

    private void Byte(byte b)
    {
        Reserve(1)[0] = b;
        _length++;
    }

    /// <summary>Text that is JSON as this writes it.</summary>
    public void Raw(ReadOnlySpan<byte> json)
    {
        json.CopyTo(Reserve(json.Length));
        _length += json.Length;
    }

    /// <summary>
    /// Any valid JSON, without its space and with each string escaped the way this writes it. Nothing is null.
    /// Go: <c>jsontext.Encoder.WriteValue</c>.
    /// </summary>
    public void Json(ReadOnlySpan<byte> json)
    {
        if (json.Length == 0)
        {
            Null();
            return;
        }
        while (json.Length != 0)
        {
            int length = json.IndexOfAny("\" \n\r\t"u8);
            Raw(length < 0 ? json : json[..length]);
            if (length < 0)
            {
                return;
            }
            if (json[length] == '"')
            {
                int start = length++;
                bool isEscaped = false;
                while (json[length] != '"')
                {
                    isEscaped |= json[length] == '\\';
                    length += json[length] == '\\' ? 2 : 1;
                }
                if (isEscaped)
                {
                    String(LspReader.Unescape(json[(start + 1)..length]));
                }
                else
                {
                    Raw(json[start..(length + 1)]);
                }
            }
            json = json[(length + 1)..];
        }
    }

    // ---- structure --------------------------------------------------------------------------------------------

    public void BeginObject() => Byte((byte)'{');

    public void EndObject() => Byte((byte)'}');

    /// <summary>A property name, given as JSON with its quotes and colon.</summary>
    public void Name(ReadOnlySpan<byte> json)
    {
        Span<byte> to = Reserve(json.Length + 1);
        int comma = _buffer[_length - 1] == '{' ? 0 : 1;
        to[0] = (byte)',';
        json.CopyTo(to[comma..]);
        _length += json.Length + comma;
    }

    /// <summary>The beginning of a message.</summary>
    internal void BeginMessage(ID? id, bool isResponse)
    {
        Raw("{\"jsonrpc\":\"2.0\""u8);
        if (id is null && !isResponse)
        {
            return;
        }
        Raw(",\"id\":"u8);
        if (id is null)
        {
            Null();
        }
        else if (ID.TryInt(id) is (int number, true))
        {
            Integer(number);
        }
        else
        {
            String(id.String());
        }
    }

    /// <summary>The key of a map.</summary>
    public void Key(string key)
    {
        Element((byte)'{');
        String(key);
        Byte((byte)':');
    }

    private void Element(byte open)
    {
        if (_buffer[_length - 1] != open)
        {
            Byte((byte)',');
        }
    }

    // ---- scalars -----------------------------------------------------------------------------------------------

    public void Null() => Raw("null"u8);

    public void Bool(bool value) => Raw(value ? "true"u8 : "false"u8);

    public void Integer(long value)
    {
        Utf8Formatter.TryFormat(value, Reserve(20), out int length);
        _length += length;
    }

    public void Double(double value)
    {
        if (!double.IsFinite(value))
        {
            // Go: an error of Marshal; no caller has such a value, so nobody checks for it.
            throw new LspJsonError("json: cannot marshal from Go float64: unsupported value: " + (double.IsNaN(value) ? "NaN" : value > 0 ? "+Inf" : "-Inf"));
        }
        string text = JsonUtil.FormatFloat(value);
        _length += Encoding.ASCII.GetBytes(text, Reserve(text.Length));
    }

    /// <summary>A string; null is the empty one, as Go's zero value.</summary>
    public void String(string? value)
    {
        ReadOnlySpan<char> text = value;
        Span<byte> to = Reserve((text.Length * 3) + 2); // enough without escapes
        to[0] = (byte)'"';
        int i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            // Characters that are their own bytes, eight at a time.
            ref ushort from = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(text));
            ref byte destination = ref to[1];
            while (i <= text.Length - Vector128<ushort>.Count)
            {
                Vector128<ushort> v = Vector128.LoadUnsafe(ref from, (nuint)i);
                Vector128<ushort> special = Vector128.GreaterThan(v - Vector128.Create((ushort)' '), Vector128.Create((ushort)(0x7F - ' ')))
                    | Vector128.Equals(v, Vector128.Create((ushort)'"')) | Vector128.Equals(v, Vector128.Create((ushort)'\\'));
                if (special != Vector128<ushort>.Zero)
                {
                    break;
                }
                Vector128.Narrow(v, v).GetLower().StoreUnsafe(ref destination, (nuint)i);
                i += Vector128<ushort>.Count;
            }
        }
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (c is < ' ' or > '\x7F' or '"' or '\\')
            {
                _length += i + 1;
                Special(text[i..]);
                return;
            }
            to[i + 1] = (byte)c;
        }
        to[i + 1] = (byte)'"';
        _length += i + 2;
    }

    /// <summary>The rest of a string, from its first character that is not written as is.</summary>
    private void Special(ReadOnlySpan<char> text)
    {
        while (text.Length != 0)
        {
            int length = 0;
            while (length < text.Length && text[length] is not (< ' ' or '"' or '\\'))
            {
                length++;
            }
            // Half a surrogate pair becomes U+FFFD, like invalid UTF-8 in Go.
            _length += Encoding.UTF8.GetBytes(text[..length], Reserve((length * 3) + 7));
            if (length == text.Length)
            {
                break;
            }
            char c = text[length];
            Raw(c switch
            {
                '"' => "\\\""u8,
                '\\' => "\\\\"u8,
                '\b' => "\\b"u8,
                '\f' => "\\f"u8,
                '\n' => "\\n"u8,
                '\r' => "\\r"u8,
                '\t' => "\\t"u8,
                _ => [(byte)'\\', (byte)'u', (byte)'0', (byte)'0', (byte)('0' + (c >> 4)), "0123456789abcdef"u8[c & 15]],
            });
            text = text[(length + 1)..];
        }
        Byte((byte)'"');
    }

    // ---- optional properties: nothing if absent ----------------------------------------------------------------

    public void Optional(ReadOnlySpan<byte> name, string? value)
    {
        if (value is not null)
        {
            Name(name);
            String(value);
        }
    }

    public void Optional(ReadOnlySpan<byte> name, bool? value)
    {
        if (value is not null)
        {
            Name(name);
            Bool(value.GetValueOrDefault());
        }
    }

    public void Optional(ReadOnlySpan<byte> name, int? value)
    {
        if (value is not null)
        {
            Name(name);
            Integer(value.GetValueOrDefault());
        }
    }

    public void Optional(ReadOnlySpan<byte> name, uint? value)
    {
        if (value is not null)
        {
            Name(name);
            Integer(value.GetValueOrDefault());
        }
    }

    public void Optional(ReadOnlySpan<byte> name, ILspWritable? value)
    {
        if (value is not null)
        {
            Name(name);
            value.Write(this);
        }
    }

    // ---- values -------------------------------------------------------------------------------------------------

    /// <summary>An object, or null as Go's nil pointer.</summary>
    public void Value(ILspWritable? value)
    {
        if (value is null)
        {
            Null();
            return;
        }
        value.Write(this);
    }

    public void Array(ILspWritable?[]? items)
    {
        Byte((byte)'[');
        foreach (ILspWritable? item in items ?? [])
        {
            Element((byte)'[');
            Value(item);
        }
        Byte((byte)']');
    }

    /// <summary>An array of structs, without boxing them.</summary>
    public void Structs<T>(T[]? items) where T : struct, ILspWritable
    {
        Byte((byte)'[');
        foreach (T item in items ?? [])
        {
            Element((byte)'[');
            item.Write(this);
        }
        Byte((byte)']');
    }

    public void Array(string[]? items)
    {
        Byte((byte)'[');
        foreach (string item in items ?? [])
        {
            Element((byte)'[');
            String(item);
        }
        Byte((byte)']');
    }

    public void Array(uint[]? items)
    {
        Byte((byte)'[');
        foreach (uint item in items ?? [])
        {
            Element((byte)'[');
            Integer(item);
        }
        Byte((byte)']');
    }

    /// <summary>An array of a numeric enumeration, all of which are uint in the protocol.</summary>
    public void Enums<TEnum>(TEnum[]? items) where TEnum : unmanaged, Enum => Array(Unsafe.As<uint[]?>(items));

    public void Array(object?[]? items)
    {
        Byte((byte)'[');
        foreach (object? item in items ?? [])
        {
            Element((byte)'[');
            Any(item);
        }
        Byte((byte)']');
    }

    /// <summary>The value of a union, which Go requires to be set unless null is one of the arms.</summary>
    public void Union(object? value, string name, bool nullable)
    {
        if (value is null && !nullable)
        {
            throw new InvalidOperationException("exactly one element of " + name + " should be set");
        }
        Any(value);
    }

    /// <summary>A value whose type is only known here. Anything that is not of this package goes through <see cref="JsonUtil"/>.</summary>
    public void Any(object? value)
    {
        switch (value)
        {
            case null:
                Null();
                break;
            case string text:
                String(text);
                break;
            case ILspWritable writable:
                writable.Write(this);
                break;
            case bool b:
                Bool(b);
                break;
            case int i:
                Integer(i);
                break;
            case uint u:
                Integer(u);
                break;
            case ulong u:
                UInt64(u);
                break;
            case double d:
                Double(d);
                break;
            case (uint first, uint second):
                Array([first, second]);
                break;
            case ILspWritable?[] items:
                Array(items);
                break;
            case Location[] locations:
                Structs(locations);
                break;
            case string[] strings:
                Array(strings);
                break;
            case object?[] items:
                Array(items);
                break;
            case Dictionary<string, object?> map:
                BeginObject();
                foreach ((string key, object? item) in map)
                {
                    Key(key);
                    Any(item);
                }
                EndObject();
                break;
            case System.Array items:
                Byte((byte)'[');
                foreach (object? item in items)
                {
                    Element((byte)'[');
                    Any(item);
                }
                Byte((byte)']');
                break;
            default:
                (string json, Exception? err) = JsonUtil.Marshal(value);
                if (err is not null)
                {
                    throw err;
                }
                Raw(Encoding.UTF8.GetBytes(json));
                break;
        }
    }
}

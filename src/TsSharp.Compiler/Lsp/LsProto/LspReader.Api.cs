// What the messages of the API need beyond those of the language server.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Core;
using TsSharp.Json;

namespace TsSharp.Lsp.LsProto;

/// <summary>Reads one value.</summary>
public delegate T LspItemReader<out T>(ref LspReader r);

public ref partial struct LspReader
{
    /// <summary>Reads past a value and gives its place in the document. Go: <c>Decoder.ReadValue</c>.</summary>
    public System.Range ReadRange()
    {
        int start = _last = _next;
        _end = Skip(start, buffered: true);
        return start.._end;
    }

    /// <summary>A copy of the next value. Go: unmarshaling into a <c>json.Value</c>.</summary>
    public JsonValue ReadValue() => new(_data[ReadRange()].ToArray());

    /// <summary>An error of the program's own about the value that was read last.</summary>
    public readonly LspJsonError Failure(string goType, string message) => Failure(goType, message, Where.Previous, _last);

    /// <summary>Makes the next value the one that <see cref="Failure(string, string)"/> is about.</summary>
    public void Mark() => _last = _next;

    public long ReadInt64(string goType = "int64")
    {
        if (PeekKind() != JsonKind.Number)
        {
            return TryNull() ? 0L : throw WrongValue(goType);
        }
        int start = _next;
        _end = ScanNumber(start, buffered: true);
        ReadOnlySpan<byte> digits = _data[start.._end];
        if (long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
        {
            return value;
        }
        throw BadNumber(goType, digits[1..].IndexOfAnyExceptInRange((byte)'0', (byte)'9') >= 0 ? "invalid syntax" : "value out of range", start);
    }

    public ulong ReadUInt64(string goType = "uint64")
    {
        if (PeekKind() != JsonKind.Number)
        {
            return TryNull() ? 0ul : throw WrongValue(goType);
        }
        int start = _next;
        _end = ScanNumber(start, buffered: true);
        ReadOnlySpan<byte> digits = _data[start.._end];
        if (ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
        {
            return value;
        }
        throw BadNumber(goType, digits.IndexOfAnyExceptInRange((byte)'0', (byte)'9') >= 0 ? "invalid syntax" : "value out of range", start);
    }

    /// <summary>Go: <c>(*Tristate).UnmarshalJSON</c>, for which anything but true and false is unknown.</summary>
    public Tristate ReadTristate()
    {
        ReadOnlySpan<byte> value = _data[ReadRange()];
        return value.SequenceEqual("true"u8) ? Tristate.TSTrue : value.SequenceEqual("false"u8) ? Tristate.TSFalse : Tristate.TSUnknown;
    }

    public T[] ReadItems<T>(string goType, LspItemReader<T> read)
    {
        if (!BeginArray(goType, out LspObject o))
        {
            return [];
        }
        T[] items = [];
        int count = 0;
        while (NextElement(ref o))
        {
            Reserve(ref items, count);
            items[count++] = read(ref this);
        }
        return Trim(items, count);
    }

    /// <summary>An array of pointers: a null stays one.</summary>
    public T?[] ReadPointers<T>(string goType) where T : class, ILspReadable<T> =>
        ReadItems<T?>(goType, static (ref LspReader r) => r.TryNull() ? null : T.Read(ref r));

    public Dictionary<string, T> ReadMap<T>(string goType, LspItemReader<T> read)
    {
        var map = new Dictionary<string, T>();
        if (TryNull())
        {
            return map;
        }
        LspObject o = BeginMap(goType);
        while (NextKey(ref o, out string? key))
        {
            map[key] = read(ref this);
        }
        return map;
    }

    /// <summary>A map whose keys are numbers, which JSON has as strings.</summary>
    public Dictionary<int, T> ReadIntMap<T>(string goType, LspItemReader<T> read)
    {
        var map = new Dictionary<int, T>();
        if (TryNull())
        {
            return map;
        }
        LspObject o = BeginMap(goType);
        while (NextKey(ref o, out string? text))
        {
            if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int key))
            {
                throw Failure("int", $"cannot parse \"{text}\" as signed integer: invalid syntax", Where.Previous, _last);
            }
            map[key] = read(ref this);
        }
        return map;
    }
}

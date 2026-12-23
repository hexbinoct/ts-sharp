// The decoder behind the generated Read methods. It accepts and refuses exactly what TypeScript v7.1.2 does:
// tsc/internal/lsp/lsproto/structcodec.go on top of Go's encoding/json/v2.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using System.Text.Unicode;
using TsSharp.Json;

namespace TsSharp.Lsp.LsProto;

/// <summary>The progress of <see cref="LspReader.NextField"/> through a JSON object, or of an element loop.</summary>
public struct LspObject
{
    internal string GoType;
    internal ulong Seen; // the properties read so far, by index
    internal int Required; // how many of them are required
    internal int Field, Offset; // where the search for the next name starts: properties mostly come in declaration order
    internal int Names; // the object's first entry in LspNames
    internal int ArmEnd; // of an arm that a discriminator chose: where that ends; else 0
    internal (int Deferred, int ArmEnd, int ArmOuter) Outer; // the reader's, which hold again after this arm
    internal bool Started; // past the opening brace
    internal bool HasEscapedName;
}

/// <summary>
/// The names that must not occur twice in the objects being read. Known properties need none of this (a bit each in
/// <see cref="LspObject.Seen"/>); it holds the names of skipped properties and of maps.
/// </summary>
internal sealed class LspNames
{
    [ThreadStatic]
    private static LspNames? t_instance;

    public static LspNames Instance => t_instance ??= new LspNames();

    public int Count;
    public int[] Hashes = new int[64];
    public (int Start, int End, bool Escaped)[] Spans = new (int, int, bool)[64];

    // The containers SkipValue is inside of: an object's first entry above, or -1 for an array.
    public int Depth;
    public int[] Containers = new int[32];

    public void Grow()
    {
        Array.Resize(ref Hashes, Hashes.Length * 2);
        Array.Resize(ref Spans, Spans.Length * 2);
    }
}

/// <summary>
/// Reads the UTF-8 text of one JSON value. A generated <c>Read</c> is called with the reader before a value and leaves
/// it after the value. Go returns errors; here a failure is a thrown <see cref="LspJsonError"/>, which
/// <see cref="LspJson.Unmarshal"/> returns, so that the code for valid input has no error paths.
/// </summary>
/// <remarks>
/// The reader keeps no trail: where Go's error message names the position (a JSON pointer), <see cref="LspJsonError"/>
/// finds it by reading the document again.
/// </remarks>
public ref partial struct LspReader
{
    private const int MaxDepth = 10000; // Go: maxNestingDepth

    private readonly ReadOnlySpan<byte> _data; // up to the end of the document; positions are relative to its start
    private readonly LspNames _names;
    private readonly int _start; // of this document in _data: not 0 for a buffered value, see ReadBuffered
    private readonly int _outer; // the start of the document around it
    private readonly int _outerAt; // the start of the last token or value of that when Go reads this one
    private int _end; // the end of what was read
    private int _next; // the start of the next value; -1 if a delimiter is wrong or missing
    private int _depth;
    private int _last; // the start of the last key (for DuplicateKey) or buffered value (for InvalidValue)

    // Go reads the properties that precede a union's discriminator after it, which shows in error messages.
    private string? _arm; // from FindDiscriminator to the beginning of the arm: the union
    private int _discriminatorEnd;
    private int _deferred; // inside of such a property: its start
    private int _armEnd; // ... and the end of the discriminator
    private int _armOuter; // ... and the start of the document or property that the union is in

    public LspReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _names = LspNames.Instance;
        _names.Count = 0;
        _names.Depth = 0;
        _next = SkipSpace(0);
    }

    private LspReader(ReadOnlySpan<byte> data, LspNames names, int start, int outer, int outerAt)
    {
        _data = data;
        _names = names;
        _start = _end = _next = start;
        _outer = outer;
        _outerAt = outerAt;
    }

    // ---- tokens ------------------------------------------------------------------------------------------------

    private readonly byte At(int i) => (uint)i < (uint)_data.Length ? _data[i] : (byte)0;

    private readonly int SkipSpace(int i)
    {
        ReadOnlySpan<byte> data = _data;
        while ((uint)i < (uint)data.Length && data[i] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t')
        {
            i++;
        }
        return i;
    }

    /// <summary>Go: <c>Decoder.PeekKind</c>. A wrong delimiter gives Invalid here and an error from the next read.</summary>
    public readonly JsonKind PeekKind()
    {
        if (_next < 0)
        {
            return JsonKind.Invalid;
        }
        byte c = At(_next);
        return c is (byte)'-' or (>= (byte)'0' and <= (byte)'9') ? JsonKind.Number : (JsonKind)c;
    }

    /// <summary>Consumes a null, if that is the next value.</summary>
    public bool TryNull()
    {
        if (_next < 0 || At(_next) != 'n')
        {
            return false;
        }
        ReadNull();
        return true;
    }

    public void ReadNull() => _end = Literal(_next, "null"u8, buffered: false);

    private readonly int Literal(int i, ReadOnlySpan<byte> text, bool buffered)
    {
        if (i < 0 || !_data[i..].StartsWith(text))
        {
            throw Syntax(buffered);
        }
        return i + text.Length;
    }

    /// <summary>The end of the string at <paramref name="i"/>, which Go checks for valid UTF-8 and escapes.</summary>
    private readonly int ScanString(int i, out bool isAscii, out bool isEscaped, bool buffered)
    {
        isEscaped = false;
        ReadOnlySpan<byte> data = _data;
        int start = ++i;
        byte bits = 0; // all bytes or-ed together: the high bit tells whether any was not ASCII
        while (true)
        {
            if (Vector128.IsHardwareAccelerated && i + Vector128<byte>.Count <= data.Length)
            {
                Vector128<byte> v = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(data), (nuint)i);
                Vector128<byte> stop = Vector128.Equals(v, Vector128.Create((byte)'"')) | Vector128.Equals(v, Vector128.Create((byte)'\\')) | Vector128.LessThan(v, Vector128.Create((byte)' '));
                uint mask = stop.ExtractMostSignificantBits();
                uint high = v.ExtractMostSignificantBits();
                if (mask == 0)
                {
                    bits |= high != 0 ? (byte)0x80 : (byte)0;
                    i += Vector128<byte>.Count;
                    continue;
                }
                int n = BitOperations.TrailingZeroCount(mask);
                bits |= (high & ((1u << n) - 1)) != 0 ? (byte)0x80 : (byte)0;
                i += n;
            }
            else
            {
                while ((uint)i < (uint)data.Length && data[i] is not ((byte)'"' or (byte)'\\' or < (byte)' '))
                {
                    bits |= data[i++];
                }
            }
            switch (At(i))
            {
                case (byte)'"':
                    isAscii = bits < 0x80;
                    if (!isAscii && !Utf8.IsValid(data[start..i]))
                    {
                        throw Syntax(buffered);
                    }
                    return i + 1;
                case (byte)'\\':
                    isEscaped = true;
                    int length = EscapeLength(data[i..]);
                    if (length == 0)
                    {
                        throw Syntax(buffered);
                    }
                    i += length;
                    break;
                default:
                    throw Syntax(buffered);
            }
        }
    }

    /// <summary>The length of a valid escape sequence, a surrogate pair being one; otherwise 0.</summary>
    internal static int EscapeLength(ReadOnlySpan<byte> s)
    {
        if (s.Length < 2)
        {
            return 0;
        }
        switch (s[1])
        {
            case (byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or (byte)'n' or (byte)'r' or (byte)'t':
                return 2;
            case (byte)'u':
                int unit = Hex4(s[2..]);
                if (unit < 0 || !char.IsSurrogate((char)unit))
                {
                    return unit < 0 ? 0 : 6;
                }
                return char.IsHighSurrogate((char)unit) && s.Length >= 12 && s[6] == '\\' && s[7] == 'u' && Hex4(s[8..]) is >= 0xDC00 and <= 0xDFFF ? 12 : 0;
            default:
                return 0;
        }
    }

    internal static int Hex4(ReadOnlySpan<byte> s)
    {
        if (s.Length < 4)
        {
            return -1;
        }
        int value = 0;
        for (int i = 0; i < 4; i++)
        {
            int digit = s[i] switch
            {
                >= (byte)'0' and <= (byte)'9' => s[i] - '0',
                >= (byte)'a' and <= (byte)'f' => s[i] - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => s[i] - 'A' + 10,
                _ => -1,
            };
            if (digit < 0)
            {
                return -1;
            }
            value = (value << 4) | digit;
        }
        return value;
    }

    private readonly int ScanNumber(int i, bool buffered)
    {
        if (At(i) == '-')
        {
            i++;
        }
        if (At(i) == '0')
        {
            i++;
        }
        else
        {
            i = Digits(i, buffered);
        }
        if (At(i) == '.')
        {
            i = Digits(i + 1, buffered);
        }
        if (At(i) is (byte)'e' or (byte)'E')
        {
            i++;
            i = Digits(At(i) is (byte)'+' or (byte)'-' ? i + 1 : i, buffered);
        }
        return i;
    }

    private readonly int Digits(int i, bool buffered)
    {
        int start = i;
        while (At(i) is >= (byte)'0' and <= (byte)'9')
        {
            i++;
        }
        return i == start ? throw Syntax(buffered) : i;
    }

    // ---- names -------------------------------------------------------------------------------------------------

    /// <summary>Remembers the name data[start..end] (in quotes) of the object whose names begin at <paramref name="first"/>; false if it has it already.</summary>
    private readonly bool AddName(int first, int start, int end, bool isEscaped)
    {
        ReadOnlySpan<byte> name = Name(start, end, isEscaped);
        int hash = Hash(name);
        LspNames names = _names;
        for (int i = first; i < names.Count; i++)
        {
            int next = names.Hashes.AsSpan(i, names.Count - i).IndexOf(hash);
            if (next < 0)
            {
                break;
            }
            i += next;
            (int otherStart, int otherEnd, bool otherEscaped) = names.Spans[i];
            if (Name(otherStart, otherEnd, otherEscaped).SequenceEqual(name))
            {
                return false;
            }
        }
        if (names.Count == names.Hashes.Length)
        {
            names.Grow();
        }
        names.Hashes[names.Count] = hash;
        names.Spans[names.Count++] = (start, end, isEscaped);
        return true;
    }

    private readonly ReadOnlySpan<byte> Name(int start, int end, bool isEscaped)
    {
        ReadOnlySpan<byte> name = _data[(start + 1)..(end - 1)];
        return isEscaped ? Encoding.UTF8.GetBytes(Unescape(name)) : name;
    }

    private static int Hash(ReadOnlySpan<byte> name)
    {
        uint hash = (uint)name.Length;
        while (name.Length >= 4)
        {
            hash = (BitOperations.RotateLeft(hash, 5) ^ MemoryMarshal.Read<uint>(name)) * 0x9E3779B1;
            name = name[4..];
        }
        foreach (byte b in name)
        {
            hash = (BitOperations.RotateLeft(hash, 5) ^ b) * 0x9E3779B1;
        }
        return (int)hash;
    }

    internal static string Unescape(ReadOnlySpan<byte> s)
    {
        var text = new StringBuilder(s.Length);
        while (true)
        {
            int i = s.IndexOf((byte)'\\');
            text.Append(Encoding.UTF8.GetString(i < 0 ? s : s[..i]));
            if (i < 0)
            {
                return text.ToString();
            }
            byte c = s[i + 1];
            text.Append(c switch
            {
                (byte)'b' => '\b',
                (byte)'f' => '\f',
                (byte)'n' => '\n',
                (byte)'r' => '\r',
                (byte)'t' => '\t',
                (byte)'u' => (char)Hex4(s[(i + 2)..]),
                _ => (char)c,
            });
            s = s[(i + (c == 'u' ? 6 : 2))..];
        }
    }

    // ---- objects and arrays --------------------------------------------------------------------------------------

    /// <summary>Starts an object; <paramref name="fields"/> is described in Codec.Generated.cs.</summary>
    public LspObject BeginObject(ReadOnlySpan<byte> fields, string goType)
    {
        if (PeekKind() != JsonKind.BeginObject)
        {
            throw fields[0] == 0 ? NotObject(goType) : WrongToken(goType);
        }
        LspObject o = Begin(_arm ?? goType);
        if (_arm is not null)
        {
            _arm = null;
            o.ArmEnd = _discriminatorEnd;
            o.Outer = (_deferred, _armEnd, _armOuter);
        }
        return o;
    }

    private LspObject Begin(string goType)
    {
        if (++_depth > MaxDepth)
        {
            throw Syntax(buffered: false);
        }
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new LspJsonError("jsontext: exceeded max depth"); // earlier than Go, whose stacks grow
        }
        _end = _next + 1;
        return new LspObject { GoType = goType, Names = _names.Count, Offset = 2 };
    }

    /// <summary>
    /// Goes to the value of the next property in <paramref name="fields"/> and returns the property's index there. Skips
    /// all others. At the end of the object: -1, provided that all required properties were there.
    /// </summary>
    public int NextField(ReadOnlySpan<byte> fields, scoped ref LspObject o)
    {
        while (NextName(ref o, out int start, out int end, out bool isEscaped))
        {
            ReadOnlySpan<byte> name = _data[(start + 1)..(end - 1)];
            if (isEscaped)
            {
                o.HasEscapedName = true;
                if (fields[0] != 0)
                {
                    name = Name(start, end, isEscaped: true); // Go's strict decoder compares the raw text
                }
            }
            int field = o.Field;
            int offset = o.Offset;
            int first = field;
            if (fields.Length > 2)
            {
                do
                {
                    if (offset == fields.Length)
                    {
                        (field, offset) = (0, 2);
                        if (first == 0)
                        {
                            break;
                        }
                    }
                    int flags = fields[offset];
                    ReadOnlySpan<byte> candidate = fields.Slice(offset + 2, fields[offset + 1]);
                    offset += 2 + candidate.Length;
                    if (candidate.SequenceEqual(name))
                    {
                        if ((o.Seen & (1ul << field)) != 0 || (o.HasEscapedName && !AddName(o.Names, start, end, isEscaped)))
                        {
                            throw Duplicate(start, end);
                        }
                        o.Seen |= 1ul << field;
                        if (o.ArmEnd != 0)
                        {
                            (_deferred, _armEnd, _armOuter) = o.Outer;
                            if (_next >= 0 && _next < o.ArmEnd)
                            {
                                (_deferred, _armEnd, _armOuter) = (_next, o.ArmEnd, IsDeferred ? _deferred : _start);
                            }
                        }
                        o.Required += flags & 1;
                        if ((flags & 2) != 0 && PeekKind() == JsonKind.Null)
                        {
                            throw NullField(o.GoType, name);
                        }
                        o.Field = field + 1;
                        o.Offset = offset;
                        return field;
                    }
                    field++;
                }
                while (field != first);
            }
            if (!AddName(o.Names, start, end, isEscaped) || (isEscaped && IsSeen(fields, o.Seen, Name(start, end, isEscaped: true))))
            {
                throw Duplicate(start, end);
            }
            SkipValue();
        }
        if (o.ArmEnd != 0)
        {
            (_deferred, _armEnd, _armOuter) = o.Outer;
        }
        if (o.Required != fields[1])
        {
            throw Missing(fields, o);
        }
        return -1;
    }

    private static bool IsSeen(ReadOnlySpan<byte> fields, ulong seen, ReadOnlySpan<byte> name)
    {
        int offset = 2;
        for (int field = 0; offset < fields.Length; field++)
        {
            ReadOnlySpan<byte> candidate = fields.Slice(offset + 2, fields[offset + 1]);
            if ((seen & (1ul << field)) != 0 && candidate.SequenceEqual(name))
            {
                return true;
            }
            offset += 2 + candidate.Length;
        }
        return false;
    }

    /// <summary>Reads a name and its colon; false at the end of the object.</summary>
    private bool NextName(scoped ref LspObject o, out int start, out int end, out bool isEscaped, bool buffered = true)
    {
        int i = SkipSpace(_end);
        byte c = At(i);
        if (c == '}')
        {
            _end = i + 1;
            _depth--;
            _names.Count = o.Names;
            start = end = 0;
            isEscaped = false;
            return false;
        }
        if (o.Started)
        {
            if (c != ',')
            {
                throw Syntax(buffered: false);
            }
            i = SkipSpace(i + 1);
            c = At(i);
        }
        if (c != '"')
        {
            if (buffered && c is (byte)'{' or (byte)'[')
            {
                Skip(i, buffered); // Go reads the value, with its own errors, before it asks for a name
            }
            throw Syntax(buffered);
        }
        o.Started = true;
        start = i;
        _end = end = ScanString(i, out _, out isEscaped, buffered);
        i = SkipSpace(end);
        i = At(i) == ':' ? SkipSpace(i + 1) : _data.Length;
        _next = i < _data.Length ? i : -1;
        return true;
    }

    /// <summary>Starts a map.</summary>
    public LspObject BeginMap(string goType) => PeekKind() == JsonKind.BeginObject ? Begin(goType) : throw WrongToken(goType);

    /// <summary>Goes to the value of the map's next entry; false at the end of the map.</summary>
    public bool NextKey(scoped ref LspObject o, [NotNullWhen(true)] out string? key) => NextKey(ref o, out key, buffered: true);

    private bool NextKey(scoped ref LspObject o, [NotNullWhen(true)] out string? key, bool buffered)
    {
        if (!NextName(ref o, out int start, out int end, out bool isEscaped, buffered))
        {
            key = null;
            return false;
        }
        if (!AddName(o.Names, start, end, isEscaped))
        {
            throw Duplicate(start, end);
        }
        ReadOnlySpan<byte> name = _data[(start + 1)..(end - 1)];
        key = isEscaped ? Unescape(name) : Encoding.UTF8.GetString(name);
        _last = start;
        return true;
    }

    /// <summary><see cref="NextKey"/> for keys that are URIs.</summary>
    public bool NextUriKey(scoped ref LspObject o, out DocumentUri key)
    {
        if (!NextKey(ref o, out string? text))
        {
            key = default;
            return false;
        }
        if (!UriCodec.TryNormalize(ref text, out string? error))
        {
            throw Failure("lsproto.DocumentUri", error, Where.Previous, _last);
        }
        key = new DocumentUri(text);
        return true;
    }

    /// <summary>Starts an array of Go type <paramref name="goType"/>; false for a null.</summary>
    private bool BeginArray(string goType, out LspObject o)
    {
        o = default;
        if (PeekKind() != JsonKind.BeginArray)
        {
            return TryNull() ? false : throw WrongToken(goType);
        }
        o = Begin(goType);
        return true;
    }

    /// <summary>Goes to the array's next element; false at the end of the array.</summary>
    private bool NextElement(scoped ref LspObject o)
    {
        int i = SkipSpace(_end);
        byte c = At(i);
        if (c == ']')
        {
            _end = i + 1;
            _depth--;
            return false;
        }
        if (o.Started)
        {
            if (c == ',')
            {
                i = SkipSpace(i + 1);
                c = At(i);
                _next = i < _data.Length && c is not ((byte)']' or (byte)'}') ? i : -1;
            }
            else
            {
                _next = c == '}' ? i : -1; // as in Go, a wrong bracket is an error of the element
            }
            return true;
        }
        o.Started = true;
        _next = i < _data.Length && c is not ((byte)',' or (byte)':') ? i : -1;
        return true;
    }

    /// <summary>Reads past a value, checking its syntax. Go: <c>Decoder.SkipValue</c>.</summary>
    public void SkipValue() => _end = Skip(_next, buffered: _next < 0 || At(_next) is not ((byte)'{' or (byte)'['));

    private readonly int Skip(int i, bool buffered)
    {
        LspNames names = _names;
        int bottom = names.Depth;
        int first = names.Count;
        while (true)
        {
            // A value.
            switch (i < 0 ? 0 : At(i))
            {
                case (byte)'"':
                    i = ScanString(i, out _, out _, buffered);
                    break;
                case (byte)'-' or (>= (byte)'0' and <= (byte)'9'):
                    i = ScanNumber(i, buffered);
                    break;
                case (byte)'t':
                    i = Literal(i, "true"u8, buffered);
                    break;
                case (byte)'f':
                    i = Literal(i, "false"u8, buffered);
                    break;
                case (byte)'n':
                    i = Literal(i, "null"u8, buffered);
                    break;
                case (byte)'{' or (byte)'[':
                    if (_depth + names.Depth - bottom >= MaxDepth)
                    {
                        throw Syntax(buffered);
                    }
                    if (names.Depth == names.Containers.Length)
                    {
                        Array.Resize(ref names.Containers, names.Depth * 2);
                    }
                    bool isObject = _data[i] == '{';
                    names.Containers[names.Depth++] = isObject ? names.Count : -1;
                    i = SkipSpace(i + 1);
                    if (At(i) == (isObject ? '}' : ']'))
                    {
                        break; // the loop below takes it
                    }
                    if (isObject)
                    {
                        i = SkipName(i, buffered);
                    }
                    continue;
                default:
                    throw Syntax(buffered);
            }

            // What follows it: the ends of containers, then the next value.
            while (true)
            {
                if (names.Depth == bottom)
                {
                    names.Count = first;
                    return i;
                }
                i = SkipSpace(i);
                int container = names.Containers[names.Depth - 1];
                byte c = At(i++);
                if (c == ',')
                {
                    i = SkipSpace(i);
                    if (container >= 0)
                    {
                        i = SkipName(i, buffered);
                    }
                    break;
                }
                if (c != (container >= 0 ? '}' : ']'))
                {
                    throw Syntax(buffered);
                }
                names.Depth--;
                if (container >= 0)
                {
                    names.Count = container;
                }
            }
        }
    }

    /// <summary>Reads a name and its colon in <see cref="Skip"/>; returns the start of the value.</summary>
    private readonly int SkipName(int i, bool buffered)
    {
        if (At(i) != '"')
        {
            throw Syntax(buffered);
        }
        int end = ScanString(i, out _, out bool isEscaped, buffered);
        if (!AddName(_names.Containers[_names.Depth - 1], i, end, isEscaped))
        {
            throw Duplicate(i, end);
        }
        i = SkipSpace(end);
        return At(i) == ':' ? SkipSpace(i + 1) : throw Syntax(buffered);
    }

    // ---- scalars -----------------------------------------------------------------------------------------------

    public string ReadString(string goType = "string")
    {
        int i = _next;
        if (i < 0 || At(i) != '"')
        {
            return TryNull() ? "" : throw WrongValue(goType);
        }
        _end = ScanString(i, out bool isAscii, out bool isEscaped, buffered: true);
        ReadOnlySpan<byte> text = _data[(i + 1)..(_end - 1)];
        return isEscaped ? Unescape(text) : isAscii ? Encoding.Latin1.GetString(text) : Encoding.UTF8.GetString(text);
    }

    /// <summary>Go: <c>unmarshalURI</c>.</summary>
    public string ReadUri(string goType)
    {
        int start = _next;
        string value = ReadString();
        return UriCodec.TryNormalize(ref value, out string? error) ? value : throw Failure(goType, error, Where.Previous, start);
    }

    public bool ReadBool()
    {
        switch (PeekKind())
        {
            case JsonKind.True:
                _end = Literal(_next, "true"u8, buffered: false);
                return true;
            case JsonKind.False:
                _end = Literal(_next, "false"u8, buffered: false);
                return false;
            default:
                return TryNull() ? false : throw WrongToken("bool");
        }
    }

    public int ReadInt32(string goType = "int32")
    {
        if (PeekKind() != JsonKind.Number)
        {
            return TryNull() ? 0 : throw WrongValue(goType);
        }
        int start = _next;
        _end = ScanNumber(start, buffered: true);
        bool isNegative = _data[start] == '-';
        ulong value = ParseUInt(_data[(isNegative ? start + 1 : start).._end], goType, start);
        if (value > (isNegative ? 1ul << 31 : int.MaxValue))
        {
            throw BadNumber(goType, "value out of range", start);
        }
        return (int)(isNegative ? -(long)value : (long)value);
    }

    public uint ReadUInt32(string goType = "uint32")
    {
        if (PeekKind() != JsonKind.Number)
        {
            return TryNull() ? 0u : throw WrongValue(goType);
        }
        int start = _next;
        _end = ScanNumber(start, buffered: true);
        ulong value = ParseUInt(_data[start.._end], goType, start);
        return value <= uint.MaxValue ? (uint)value : throw BadNumber(goType, "value out of range", start);
    }

    /// <summary>Go: <c>jsonwire.ParseUint</c>: digits only, so neither 1.0 nor 1e3 is an integer. Saturates.</summary>
    private readonly ulong ParseUInt(ReadOnlySpan<byte> digits, string goType, int start)
    {
        ulong value = 0;
        foreach (byte c in digits)
        {
            if (c is < (byte)'0' or > (byte)'9')
            {
                throw BadNumber(goType, "invalid syntax", start);
            }
            value = value > uint.MaxValue ? value : (value * 10) + (ulong)(c - '0');
        }
        return value;
    }

    public double ReadDouble()
    {
        if (PeekKind() != JsonKind.Number)
        {
            return TryNull() ? 0 : throw WrongValue("float64");
        }
        int start = _next;
        _end = ScanNumber(start, buffered: true);
        double value = double.Parse(_data[start.._end], System.Globalization.CultureInfo.InvariantCulture);
        return double.IsFinite(value) ? value : throw BadNumber("float64", "value out of range", start);
    }

    /// <summary>Reads a value whose type is one string literal; <paramref name="literal"/> has the quotes.</summary>
    public void ReadLiteral(ReadOnlySpan<byte> literal, string goType)
    {
        int start = _next;
        _end = Skip(start, buffered: true);
        if (!_data[start.._end].SequenceEqual(literal))
        {
            throw Failure("lsproto." + goType, $"expected {goType} value {Encoding.UTF8.GetString(literal)}, got {Encoding.UTF8.GetString(_data[start.._end])}", Where.Previous, start);
        }
    }

    /// <summary>Go: unmarshaling into an <c>any</c>. See <see cref="JsonUtil"/> for the C# values.</summary>
    public object? ReadAny()
    {
        switch (PeekKind())
        {
            case JsonKind.Null:
                ReadNull();
                return null;
            case JsonKind.True or JsonKind.False:
                return LspUnion.Box(ReadBool());
            case JsonKind.String:
                return ReadString();
            case JsonKind.Number:
                return ReadDouble();
            case JsonKind.BeginArray:
                return ReadAnys();
            case JsonKind.BeginObject:
                LspObject o = Begin("interface {}");
                var map = new Dictionary<string, object?>();
                while (NextKey(ref o, out string? key, buffered: false))
                {
                    map[key] = ReadAny();
                }
                return map;
            default:
                throw Syntax(buffered: true);
        }
    }

    // ---- arrays ------------------------------------------------------------------------------------------------

    /// <summary>Reads an array whose elements read themselves. A null gives an empty array.</summary>
    public T[] ReadArray<T>(string goType) where T : ILspReadable<T>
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
            items[count++] = T.Read(ref this);
        }
        return Trim(items, count);
    }

    private static void Reserve<T>(ref T[] items, int count)
    {
        if (count == items.Length)
        {
            Array.Resize(ref items, count == 0 ? 4 : count * 2);
        }
    }

    private static T[] Trim<T>(T[] items, int count)
    {
        if (count != items.Length)
        {
            Array.Resize(ref items, count);
        }
        return items;
    }

    public string[] ReadStrings()
    {
        if (!BeginArray("[]string", out LspObject o))
        {
            return [];
        }
        string[] items = [];
        int count = 0;
        while (NextElement(ref o))
        {
            Reserve(ref items, count);
            items[count++] = ReadString();
        }
        return Trim(items, count);
    }

    public uint[] ReadUInt32s()
    {
        if (!BeginArray("[]uint32", out LspObject o))
        {
            return [];
        }
        uint[] items = [];
        int count = 0;
        while (NextElement(ref o))
        {
            Reserve(ref items, count);
            items[count++] = ReadUInt32();
        }
        return Trim(items, count);
    }

    /// <summary>Reads an array of a numeric enumeration, all of which are uint in the protocol.</summary>
    public TEnum[] ReadEnums<TEnum>(string goType) where TEnum : unmanaged, Enum
    {
        if (!BeginArray(goType, out LspObject o))
        {
            return [];
        }
        TEnum[] items = [];
        int count = 0;
        while (NextElement(ref o))
        {
            Reserve(ref items, count);
            items[count++] = Unsafe.BitCast<uint, TEnum>(ReadUInt32(goType[2..]));
        }
        return Trim(items, count);
    }

    public object?[] ReadAnys()
    {
        if (!BeginArray("[]interface {}", out LspObject o))
        {
            return [];
        }
        object?[] items = [];
        int count = 0;
        while (NextElement(ref o))
        {
            Reserve(ref items, count);
            items[count++] = ReadAny();
        }
        return Trim(items, count);
    }

    /// <summary>Go: unmarshaling into a <c>[2]uint32</c>.</summary>
    public (uint, uint) ReadTuple()
    {
        const string GoType = "[2]uint32";
        int start = _next;
        if (!BeginArray(GoType, out LspObject o))
        {
            return default;
        }
        uint first = 0;
        uint second = 0;
        int count = 0;
        while (NextElement(ref o))
        {
            switch (count++)
            {
                case 0: first = ReadUInt32(); break;
                case 1: second = ReadUInt32(); break;
                default: SkipValue(); break;
            }
        }
        return count == 2 ? (first, second) : throw BadTuple(GoType, count < 2 ? "too few array elements" : "too many array elements");
    }

    // ---- unions -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Checks the next value and gives a reader for it alone, so that a union can look at the value before it reads it.
    /// Go calls ReadValue and unmarshals the bytes, so in its messages positions are relative to them.
    /// </summary>
    public LspReader ReadBuffered()
    {
        int start = _last = _next;
        int outer = IsDeferred ? _deferred : start == _start ? _outer : _start;
        _end = Skip(start, buffered: true);
        return new LspReader(_data[.._end], _names, start, outer, start);
    }

    /// <summary>
    /// Go: <c>jsonObjectHasKey</c>. The index in <paramref name="keys"/> (each a length and a name) of the first one the
    /// object has; -1 if it has none or is no object. Does not move the reader.
    /// </summary>
    public readonly int FindKey(ReadOnlySpan<byte> keys)
    {
        LspReader r = this;
        if (r.PeekKind() != JsonKind.BeginObject)
        {
            return -1;
        }
        LspObject o = r.Begin("");
        while (r.NextName(ref o, out int start, out int end, out _))
        {
            int key = IndexOf(keys, _data[(start + 1)..(end - 1)]);
            if (key >= 0)
            {
                return key;
            }
            r.SkipValue();
        }
        return -1;
    }

    private static int IndexOf(ReadOnlySpan<byte> keys, ReadOnlySpan<byte> name)
    {
        for (int i = 0; keys.Length != 0; i++)
        {
            int length = keys[0];
            if (keys.Slice(1, length).SequenceEqual(name))
            {
                return i;
            }
            keys = keys[(1 + length)..];
        }
        return -1;
    }

    /// <summary>
    /// Go: <c>scanDiscriminatedStruct</c>. The index in <paramref name="values"/> (each a length and a JSON value) of the
    /// object's discriminator; -1 for another value or none, which is an error if <paramref name="required"/>. Does not
    /// move the reader: Go keeps the properties before the discriminator and replays them, here they are read twice.
    /// </summary>
    public int FindDiscriminator(string union, string discriminator, ReadOnlySpan<byte> values, bool required)
    {
        LspReader r = this;
        if (r.PeekKind() != JsonKind.BeginObject)
        {
            throw NotObject("lsproto." + union);
        }
        LspObject o = r.Begin("");
        Span<byte> name = stackalloc byte[discriminator.Length];
        Encoding.UTF8.GetBytes(discriminator, name);
        while (r.NextName(ref o, out int start, out int end, out bool isEscaped))
        {
            bool found = _data[(start + 1)..(end - 1)].SequenceEqual(name);
            if (!r.AddName(o.Names, start, end, isEscaped))
            {
                throw r.Duplicate(start, end);
            }
            int value = r._next;
            r._end = r.Skip(value, buffered: true);
            if (!found)
            {
                continue;
            }
            int index = IndexOf(values, _data[value..r._end]);
            r._names.Count = o.Names;
            (_arm, _discriminatorEnd) = ("lsproto." + union, r._end);
            if (index < 0 && required)
            {
                throw r.Failure("lsproto." + union, $"invalid {union} discriminator \"{discriminator}\": {Encoding.UTF8.GetString(_data[value..r._end])}", Where.Container, value);
            }
            return index;
        }
        (_arm, _discriminatorEnd) = ("lsproto." + union, r._end);
        return required ? throw r.Failure("lsproto." + union, $"invalid {union}: missing discriminator \"{discriminator}\"", Where.Previous, r._end - 1) : -1;
    }

    /// <summary>Reads a union arm if the value is one. Go unmarshals speculatively and ignores the error.</summary>
    public readonly bool Try<T>(ReadOnlySpan<byte> fields, [NotNullWhen(true)] out T? value) where T : class, ILspValue<T>
    {
        value = null;
        LspReader r = this;
        (int count, int depth) = (_names.Count, _names.Depth);
        if (!r.HasRequired(fields)) // saves the exception for nearly all values of another arm
        {
            return false;
        }
        try
        {
            value = T.Read(ref r);
            return value is not null;
        }
        catch (LspJsonError)
        {
            return false;
        }
        finally
        {
            (_names.Count, _names.Depth) = (count, depth);
        }
    }

    /// <summary><see cref="Try"/> for an array of <typeparamref name="T"/>.</summary>
    public readonly bool TryArray<T>(ReadOnlySpan<byte> fields, [NotNullWhen(true)] out T[]? value) where T : ILspValue<T>
    {
        value = null;
        LspReader r = this;
        (int count, int depth) = (_names.Count, _names.Depth);
        int first = SkipSpace(_next + 1);
        if (At(_next) == '[' && At(first) == '{')
        {
            LspReader element = this;
            element._next = first;
            if (!element.HasRequired(fields))
            {
                return false;
            }
        }
        try
        {
            value = r.ReadArray<T>("");
            return true;
        }
        catch (LspJsonError)
        {
            return false;
        }
        finally
        {
            (_names.Count, _names.Depth) = (count, depth);
        }
    }

    /// <summary>Whether the next value is an object with all the required properties. Does not move the reader.</summary>
    private readonly bool HasRequired(ReadOnlySpan<byte> fields)
    {
        LspReader r = this;
        if (r.PeekKind() != JsonKind.BeginObject)
        {
            return false;
        }
        LspObject o = r.Begin("");
        int required = 0;
        while (r.NextName(ref o, out int start, out int end, out _))
        {
            ReadOnlySpan<byte> name = _data[(start + 1)..(end - 1)];
            for (int offset = 2; offset < fields.Length; offset += 2 + fields[offset + 1])
            {
                if ((fields[offset] & 1) != 0 && fields.Slice(offset + 2, fields[offset + 1]).SequenceEqual(name))
                {
                    required++;
                    break;
                }
            }
            r.SkipValue();
        }
        return required == fields[1];
    }

    /// <summary>Checks that nothing but space follows. Go: <c>CheckEOF</c>.</summary>
    public readonly void ReadEnd()
    {
        if (SkipSpace(_end) != _data.Length)
        {
            throw Trailing();
        }
    }
}

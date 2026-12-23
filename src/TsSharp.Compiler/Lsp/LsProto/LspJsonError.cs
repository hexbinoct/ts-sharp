// The errors of the decoder, with the text of Go's encoding/json/v2 (errors.go, jsontext/errors.go, jsontext/decode.go,
// jsontext/state.go) and of TypeScript v7.1.2: tsc/internal/lsp/lsproto/{lsp.go,structcodec.go}.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Json;
using TsSharp.Semver;

namespace TsSharp.Lsp.LsProto;

/// <summary>
/// A JSON text that is not valid (Go: <c>jsontext.SyntacticError</c>) or not a value of the wanted type (Go:
/// <c>json.SemanticError</c>).
/// </summary>
public sealed class LspJsonError(string message) : Exception(message);

public ref partial struct LspReader
{
    /// <summary>What an error's JSON pointer points to. Go: the <c>where</c> of <c>AppendStackPointer</c>.</summary>
    private enum Where
    {
        Previous = -1, // the value or name that was just read
        Container = 0, // the object or array around it; or the value of the name that was just read
        Next = 1, // the value about to be read
    }

    // All of these are for the caller to throw, which tells the compiler (and the reader) that nothing follows.

    /// <summary>
    /// The syntax error at the next token or value. <paramref name="buffered"/>: Go reads the next value whole, not
    /// token by token, which gives other messages for some errors inside of it.
    /// </summary>
    private readonly LspJsonError Syntax(bool buffered)
    {
        LspTokens tokens = LspTokens.At(_data, _start, _end);
        LspJsonError? err = null;
        if (buffered)
        {
            err = tokens.ReadValue();
        }
        while (err is null && tokens.Position < _data.Length)
        {
            err = tokens.ReadToken();
        }
        return err ?? tokens.ReadToken() ?? new LspJsonError("jsontext: unexpected EOF");
    }

    private readonly LspJsonError Trailing()
    {
        int i = SkipSpace(_end);
        return LspTokens.At(_data, _start, _end).Error(LspTokens.InvalidCharacter(_data[i..], "after top-level value"), i, Where.Container);
    }

    private readonly LspJsonError Duplicate(int start, int end)
    {
        string text = "jsontext: duplicate object member name " + SemverUtil.GoQuote(Unescape(_data[(start + 1)..(end - 1)]));
        string pointer = LspTokens.At(_data, _start, start).Pointer(Where.Next);
        return new LspJsonError(pointer.Length == 0 ? text : text + " within " + QuotePointer(pointer));
    }

    /// <summary>The last key that <see cref="NextUriKey"/> gave is, once normalized, already in the map.</summary>
    public readonly LspJsonError DuplicateKey()
    {
        int end = ScanString(_last, out _, out _, buffered: true);
        return Duplicate(_last, end);
    }

    private readonly LspJsonError NotObject(string goType) =>
        Failure(goType, "expected object start, but encountered " + KindText(PeekKind()), Where.Next, -1);

    public readonly LspJsonError InvalidKind(string union) => Failure("lsproto." + union, $"invalid {union}: got {KindText(PeekKind())}", Where.Next, -1);

    /// <summary>The last value read by <see cref="ReadBuffered"/> is no arm of the union.</summary>
    public readonly LspJsonError InvalidValue(string union) =>
        Failure("lsproto." + union, $"invalid {union}: {Encoding.UTF8.GetString(_data[_last.._end])}", Where.Previous, _last);

    private readonly LspJsonError NullField(string goType, ReadOnlySpan<byte> name) =>
        Failure(goType, $"null value is not allowed for field {SemverUtil.GoQuote(Encoding.UTF8.GetString(name))}", Where.Container, -1);

    private readonly LspJsonError Missing(ReadOnlySpan<byte> fields, in LspObject o)
    {
        var missing = new StringBuilder();
        int offset = 2;
        for (int field = 0; offset < fields.Length; field++)
        {
            int length = fields[offset + 1];
            if ((fields[offset] & 1) != 0 && (o.Seen & (1ul << field)) == 0)
            {
                missing.Append(missing.Length == 0 ? "" : ", ").Append(Encoding.UTF8.GetString(fields.Slice(offset + 2, length)));
            }
            offset += 2 + length;
        }
        return Failure(o.GoType, "missing required properties: " + missing, Where.Previous, -1);
    }

    private readonly LspJsonError BadNumber(string goType, string err, int start)
    {
        string text = Encoding.UTF8.GetString(_data[start.._end]);
        return Semantic(" JSON number" + (text.Length < 100 ? " " + text : ""), goType, err, Where.Previous, start);
    }

    private readonly LspJsonError BadTuple(string goType, string err) => Semantic("", goType, err, Where.Previous, _end);

    /// <summary>The next value, which Go reads whole before it finds out, is of the wrong kind.</summary>
    private LspJsonError WrongValue(string goType)
    {
        int start = _next;
        _end = Skip(start, buffered: true);
        return Semantic(JsonKindText(_data[start]), goType, null, Where.Previous, start);
    }

    /// <summary>The next token, which Go reads before it finds out, is of the wrong kind.</summary>
    private LspJsonError WrongToken(string goType)
    {
        int start = _next;
        JsonKind kind = PeekKind();
        if (kind is JsonKind.BeginObject or JsonKind.BeginArray)
        {
            if (_depth >= MaxDepth)
            {
                return Syntax(buffered: false);
            }
            _end = start + 1;
            return Semantic(JsonKindText(_data[start]), goType, null, Where.Previous, start);
        }
        _end = Skip(start, buffered: false);
        // Go does not keep the text of a literal, so it knows neither its kind nor where it began.
        return kind is JsonKind.String or JsonKind.Number
            ? Semantic(JsonKindText(_data[start]), goType, null, Where.Previous, start)
            : Semantic("", goType, null, Where.Previous, _end);
    }

    /// <summary>An error that Go's own unmarshal methods return, to which the caller adds type and position.</summary>
    /// <param name="offset">Where the error is, if there is no pointer to it; -1 for the next token.</param>
    private readonly LspJsonError Failure(string goType, string err, Where where, int offset)
    {
        if (offset < 0)
        {
            offset = _end;
            while (At(offset) is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or (byte)',' or (byte)':')
            {
                offset++;
            }
        }
        return Semantic("", goType, err, where, offset);
    }

    private readonly LspJsonError Semantic(string what, string goType, string? err, Where where, int offset)
    {
        string pointer = LspTokens.At(_data, _start, _end).Pointer(where);
        offset -= _start;
        if (pointer.Length == 0 && _start > 0)
        {
            // The value is a whole buffered one: then the document around it knows the position.
            pointer = LspTokens.At(_data, _outer, _data.Length).Pointer(Where.Previous);
            if (offset == 0)
            {
                offset = _start - _outer;
            }
        }
        string text = $"json: cannot unmarshal{what} into Go {goType}";
        if (pointer.Length != 0)
        {
            text += " within " + QuotePointer(pointer);
        }
        else if (offset > 0)
        {
            text += " after offset " + offset.ToString(CultureInfo.InvariantCulture);
        }
        return new LspJsonError(err is null ? text : text + ": " + err);
    }

    internal static string JsonKindText(byte c) => c switch
    {
        (byte)'n' => " JSON null",
        (byte)'t' or (byte)'f' => " JSON boolean",
        (byte)'"' => " JSON string",
        (byte)'{' => " JSON object",
        (byte)'[' => " JSON array",
        _ => " JSON number",
    };

    /// <summary>Go: <c>jsontext.Kind.String</c>.</summary>
    internal static string KindText(JsonKind kind) => kind switch
    {
        JsonKind.Invalid => "invalid",
        JsonKind.Null => "null",
        JsonKind.False => "false",
        JsonKind.True => "true",
        JsonKind.String => "string",
        JsonKind.Number => "number",
        JsonKind.BeginObject or JsonKind.EndObject or JsonKind.BeginArray or JsonKind.EndArray => ((char)kind).ToString(),
        _ => "<invalid jsontext.Kind: " + LspTokens.QuoteRune([(byte)kind]) + ">",
    };

    /// <summary>Go: <c>strconv.Quote(jsonwire.TruncatePointer(pointer, 100))</c>.</summary>
    private static string QuotePointer(string pointer)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(pointer);
        if (bytes.Length <= 100)
        {
            return SemverUtil.GoQuote(pointer);
        }
        int i = 50;
        int j = bytes.Length - 50;
        int slash = bytes.AsSpan(0, i).LastIndexOf((byte)'/');
        if (slash > 0)
        {
            i = slash;
        }
        slash = bytes.AsSpan(j).IndexOf((byte)'/');
        if (slash >= 0)
        {
            j += slash + 1;
        }
        while (i > 0 && Rune.DecodeLastFromUtf8(bytes.AsSpan(0, i), out _, out _) != OperationStatus.Done)
        {
            i--;
        }
        while (j < bytes.Length && Rune.DecodeFromUtf8(bytes.AsSpan(j), out _, out _) != OperationStatus.Done)
        {
            j++;
        }
        ReadOnlySpan<byte> middle = bytes.AsSpan(i, j - i);
        string text = middle.Count((byte)'/') switch
        {
            0 => "…",
            1 => "…/…",
            _ => "…/…/…",
        };
        if (middle.StartsWith("/"u8) && text != "…")
        {
            text = text[1..];
        }
        if (middle.EndsWith("/"u8) && text != "…")
        {
            text = text[..^1];
        }
        return SemverUtil.GoQuote(Encoding.UTF8.GetString(bytes.AsSpan(0, i)) + text + Encoding.UTF8.GetString(bytes.AsSpan(j)));
    }

    /// <summary>Go's token decoder with its stack, used only to describe an error.</summary>
    private ref struct LspTokens
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly int _start;
        private readonly List<Level> _stack = [];

        public int Position;

        private struct Level
        {
            public bool IsObject;
            public long Length; // names and values
            public string Name; // the last name
            public bool IsInside; // ReadValue: an error at this point is one of the current element

            public readonly bool NeedsValue => IsObject && (Length & 1) != 0;

            public readonly bool NeedsName => IsObject && (Length & 1) == 0;
        }

        private LspTokens(ReadOnlySpan<byte> data, int start)
        {
            _data = data;
            Position = _start = start;
        }

        /// <summary>The state after reading the document up to <paramref name="end"/>.</summary>
        public static LspTokens At(ReadOnlySpan<byte> data, int start, int end)
        {
            var tokens = new LspTokens(data, start);
            while (tokens.Position < end && tokens.ReadToken() is null)
            {
            }
            return tokens;
        }

        /// <summary>Go: <c>AppendStackPointer</c>.</summary>
        public readonly string Pointer(Where where)
        {
            var text = new StringBuilder();
            for (int i = 0; i < _stack.Count; i++)
            {
                Level level = _stack[i];
                long index = level.Length - 1;
                if (i == _stack.Count - 1)
                {
                    if (where switch { Where.Previous => level.Length == 0, Where.Container => !level.NeedsValue, _ => level.NeedsName })
                    {
                        break;
                    }
                    if (where == Where.Next && !level.IsObject)
                    {
                        index++;
                    }
                }
                Append(text, level.IsObject, level.Name, index);
            }
            return text.ToString();
        }

        private static void Append(StringBuilder text, bool isObject, string name, long index)
        {
            text.Append('/');
            if (isObject)
            {
                text.Append(name.Replace("~", "~0").Replace("/", "~1"));
            }
            else
            {
                text.Append(index);
            }
        }

        public readonly LspJsonError Error(string err, int position, Where where) => Error(err, position, Pointer(where));

        private readonly LspJsonError Error(string err, int position, string pointer)
        {
            string text = "jsontext: " + err;
            if (pointer.Length != 0)
            {
                text += " within " + QuotePointer(pointer);
            }
            position -= _start;
            return new LspJsonError(position > 0 ? text + " after offset " + position.ToString(CultureInfo.InvariantCulture) : text);
        }

        private readonly int SkipSpace(int i)
        {
            while (i < _data.Length && _data[i] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t')
            {
                i++;
            }
            return i;
        }

        private Level Last
        {
            readonly get => _stack.Count == 0 ? default : _stack[^1];
            set => _stack[^1] = value;
        }

        private void Count(string? name = null)
        {
            if (_stack.Count != 0)
            {
                Level last = Last;
                last.Length++;
                last.Name = name ?? last.Name;
                Last = last;
            }
        }

        /// <summary>Go: the common beginning of <c>ReadToken</c> and <c>ReadValue</c>: space and delimiter.</summary>
        private readonly LspJsonError? FindNext(out int i)
        {
            i = SkipSpace(Position);
            if (i == _data.Length)
            {
                return Error("unexpected EOF", i, Where.Container);
            }
            int first = i;
            byte delimiter = 0;
            if (_data[i] is (byte)':' or (byte)',')
            {
                delimiter = _data[i];
                i = SkipSpace(i + 1);
            }
            bool atEnd = i == _data.Length;
            byte next = atEnd ? (byte)'"' : _data[i];
            Level last = Last;
            byte needed = last.NeedsValue ? (byte)':' : _stack.Count != 0 && last.Length > 0 && next is not ((byte)'}' or (byte)']') ? (byte)',' : (byte)0;
            if (needed != delimiter)
            {
                string where = needed == 0 ? "at start of value"
                    : needed == ':' ? "after object name (expecting ':')"
                    : last.IsObject ? "after object value (expecting ',' or '}')"
                    : "after array element (expecting ',' or ']')";
                return Error(InvalidCharacter(_data[first..], where), first, Where.Container);
            }
            return atEnd ? Error("unexpected EOF", i, Where.Container) : null;
        }

        /// <summary>Go: <c>decoderState.ReadToken</c>.</summary>
        public LspJsonError? ReadToken()
        {
            if (FindNext(out int i) is { } early)
            {
                return early;
            }
            int start = i;
            byte c = _data[i];
            Level last = Last;
            switch (c)
            {
                case (byte)'{' or (byte)'[':
                    if (last.NeedsName)
                    {
                        return Error("object member name must be a string", i, Where.Next);
                    }
                    if (_stack.Count == MaxDepth)
                    {
                        return Error("exceeded max depth", i, Where.Next);
                    }
                    Count();
                    _stack.Add(new Level { IsObject = c == '{', Name = "" });
                    Position = i + 1;
                    return null;
                case (byte)'}' or (byte)']':
                    if (_stack.Count == 0 || last.IsObject != (c == '}'))
                    {
                        return Mismatch(i);
                    }
                    if (last.NeedsValue)
                    {
                        return Error("missing value after object name", i, Where.Next);
                    }
                    _stack.RemoveAt(_stack.Count - 1);
                    Position = i + 1;
                    return null;
            }
            if (Scalar(ref i) is { } err)
            {
                return Error(err, i, Where.Next);
            }
            return Advance(start, i);
        }

        /// <summary>Counts the scalar at start..end.</summary>
        private LspJsonError? Advance(int start, int end)
        {
            if (Last.NeedsName)
            {
                if (_data[start] != '"')
                {
                    return Error("object member name must be a string", start, Where.Next);
                }
                Count(Unescape(_data[(start + 1)..(end - 1)]));
            }
            else
            {
                Count();
            }
            Position = end;
            return null;
        }

        private readonly LspJsonError Mismatch(int i)
        {
            string pointer = Pointer(Where.Next);
            string where = "at start of value";
            if (_stack.Count != 0 && Last.Length > 0)
            {
                where = Last.IsObject ? "after object value (expecting ',' or '}')" : "after array element (expecting ',' or ']')";
                pointer = pointer[..Math.Max(0, pointer.LastIndexOf('/'))];
            }
            return Error(InvalidCharacter(_data[i..], where), i, pointer);
        }

        /// <summary>Go: <c>decoderState.ReadValue</c>, with <c>consumeValue</c>, <c>consumeObject</c> and <c>consumeArray</c> as one loop.</summary>
        public LspJsonError? ReadValue()
        {
            if (FindNext(out int i) is { } early)
            {
                return early;
            }
            if (_data[i] is not ((byte)'{' or (byte)'['))
            {
                return _data[i] is (byte)'}' or (byte)']' ? _stack.Count != 0 && Last.IsObject != (_data[i] == '}') ? Mismatch(i) : Error(InvalidCharacter(_data[i..], "at start of value"), i, Where.Next) : ReadToken();
            }
            string prefix = Pointer(Where.Next);
            int start = i;
            var levels = new List<Level>();
            string? err = Consume(ref i, levels);
            if (err is not null)
            {
                var pointer = new StringBuilder(prefix);
                foreach (Level level in levels)
                {
                    if (level.IsInside)
                    {
                        Append(pointer, level.IsObject, level.Name, level.Length);
                    }
                }
                return Error(err, i, pointer.ToString());
            }
            if (Last.NeedsName)
            {
                return Error("object member name must be a string", start, Where.Next);
            }
            Count();
            Position = i;
            return null;
        }

        private readonly string? Consume(ref int i, List<Level> levels)
        {
            while (true)
            {
                byte c = _data[i];
                if (c is (byte)'{' or (byte)'[')
                {
                    if (_stack.Count + levels.Count == MaxDepth)
                    {
                        return "exceeded max depth";
                    }
                    levels.Add(new Level { IsObject = c == '{', Name = "" });
                    i = SkipSpace(i + 1);
                    if (i == _data.Length)
                    {
                        return "unexpected EOF";
                    }
                    if (_data[i] != (c == '{' ? '}' : ']'))
                    {
                        if (Before(ref i, levels) is { } e)
                        {
                            return e;
                        }
                        continue;
                    }
                    levels.RemoveAt(levels.Count - 1);
                    i++;
                }
                else if (c is (byte)'}' or (byte)']')
                {
                    // Go compares with the container around the whole value, not the one inside of it.
                    return InvalidCharacter(_data[i..], "at start of value");
                }
                else if (Scalar(ref i) is { } e)
                {
                    return e;
                }
                while (true)
                {
                    if (levels.Count == 0)
                    {
                        return null;
                    }
                    Level level = levels[^1];
                    level.IsInside = false;
                    levels[^1] = level;
                    i = SkipSpace(i);
                    if (i == _data.Length)
                    {
                        return "unexpected EOF";
                    }
                    if (_data[i] == ',')
                    {
                        i = SkipSpace(i + 1);
                        level.Length++;
                        levels[^1] = level;
                        if (Before(ref i, levels) is { } e)
                        {
                            return e;
                        }
                        break;
                    }
                    if (_data[i] != (level.IsObject ? '}' : ']'))
                    {
                        return InvalidCharacter(_data[i..], level.IsObject ? "after object value (expecting ',' or '}')" : "after array element (expecting ',' or ']')");
                    }
                    levels.RemoveAt(levels.Count - 1);
                    i++;
                }
            }
        }

        /// <summary>What precedes an element: for an object, its name and colon.</summary>
        private readonly string? Before(ref int i, List<Level> levels)
        {
            if (i == _data.Length)
            {
                return "unexpected EOF";
            }
            Level level = levels[^1];
            if (level.IsObject)
            {
                int start = i;
                if (_data[i] != '"')
                {
                    return InvalidCharacter(_data[i..], "at start of string (expecting '\"')");
                }
                if (String(ref i) is { } err)
                {
                    return err;
                }
                level.Name = Unescape(_data[(start + 1)..(i - 1)]);
                level.IsInside = true;
                levels[^1] = level;
                i = SkipSpace(i);
                if (i == _data.Length)
                {
                    return "unexpected EOF";
                }
                if (_data[i] != ':')
                {
                    return InvalidCharacter(_data[i..], "after object name (expecting ':')");
                }
                i = SkipSpace(i + 1);
                return i == _data.Length ? "unexpected EOF" : null;
            }
            level.IsInside = true;
            levels[^1] = level;
            return null;
        }

        private readonly string? Scalar(ref int i) => _data[i] switch
        {
            (byte)'"' => String(ref i),
            (byte)'n' => Literal(ref i, "null"),
            (byte)'t' => Literal(ref i, "true"),
            (byte)'f' => Literal(ref i, "false"),
            (byte)'-' or (>= (byte)'0' and <= (byte)'9') => Number(ref i),
            _ => InvalidCharacter(_data[i..], "at start of value"),
        };

        private readonly string? Literal(ref int i, string literal)
        {
            foreach (char c in literal)
            {
                if (i == _data.Length)
                {
                    return "unexpected EOF";
                }
                if (_data[i] != c)
                {
                    return InvalidCharacter(_data[i..], $"in literal {literal} (expecting '{c}')");
                }
                i++;
            }
            return null;
        }

        private readonly string? Number(ref int i)
        {
            int resume = i;
            if (_data[i] == '-')
            {
                i++;
            }
            if (i < _data.Length && _data[i] == '0')
            {
                i++;
            }
            else if (Digits(ref i, resume) is { } err)
            {
                return err;
            }
            if (i < _data.Length && _data[i] == '.')
            {
                resume = i++;
                if (Digits(ref i, resume) is { } err)
                {
                    return err;
                }
            }
            if (i < _data.Length && _data[i] is (byte)'e' or (byte)'E')
            {
                resume = i++;
                if (i < _data.Length && _data[i] is (byte)'+' or (byte)'-')
                {
                    i++;
                }
                if (Digits(ref i, resume) is { } err)
                {
                    return err;
                }
            }
            return null;
        }

        private readonly string? Digits(ref int i, int resume)
        {
            if (i == _data.Length)
            {
                i = resume; // Go would continue there with more input
                return "unexpected EOF";
            }
            if (!char.IsAsciiDigit((char)_data[i]))
            {
                return InvalidCharacter(_data[i..], "in number (expecting digit)");
            }
            while (i < _data.Length && char.IsAsciiDigit((char)_data[i]))
            {
                i++;
            }
            return null;
        }

        private readonly string? String(ref int i)
        {
            i++;
            while (i < _data.Length)
            {
                byte c = _data[i];
                if (c == '"')
                {
                    i++;
                    return null;
                }
                if (c < ' ')
                {
                    return InvalidCharacter(_data[i..], "in string (expecting non-control character)");
                }
                if (c == '\\')
                {
                    int length = EscapeLength(_data[i..]);
                    if (length == 0)
                    {
                        return Escape(_data[i..]);
                    }
                    i += length;
                    continue;
                }
                OperationStatus status = Rune.DecodeFromUtf8(_data[i..], out _, out int consumed);
                if (status != OperationStatus.Done)
                {
                    return status == OperationStatus.NeedMoreData ? "unexpected EOF" : "invalid UTF-8";
                }
                i += consumed;
            }
            return "unexpected EOF";
        }

        /// <summary>Describes an escape sequence that is not valid.</summary>
        private static string Escape(ReadOnlySpan<byte> s)
        {
            if (s.Length < 2)
            {
                return "unexpected EOF";
            }
            if (s[1] != 'u')
            {
                return InvalidText("escape sequence", s[..2]);
            }
            if (s.Length < 6)
            {
                return IsHexPrefix(s[2..]) ? "unexpected EOF" : InvalidText("escape sequence", s);
            }
            if (Hex4(s[2..]) < 0)
            {
                return InvalidText("escape sequence", s[..6]);
            }
            // Half of a surrogate pair.
            if (s.Length < 12)
            {
                ReadOnlySpan<byte> rest = s[6..];
                bool isPrefix = (rest.Length < 1 || rest[0] == '\\')
                    && (rest.Length < 2 || rest[1] == 'u')
                    && (rest.Length < 3 || rest[2] is (byte)'d' or (byte)'D')
                    && (rest.Length < 4 || rest[3] is (>= (byte)'c' and <= (byte)'f') or (>= (byte)'C' and <= (byte)'F'))
                    && (rest.Length < 5 || IsHexPrefix(rest[4..]));
                return isPrefix ? "unexpected EOF" : InvalidText(s.Length > 6 ? "surrogate pair" : "escape sequence", s);
            }
            return InvalidText("surrogate pair", s[..12]);
        }

        private static bool IsHexPrefix(ReadOnlySpan<byte> s)
        {
            foreach (byte c in s)
            {
                if (!char.IsAsciiHexDigit((char)c))
                {
                    return false;
                }
            }
            return true;
        }

        public static string InvalidCharacter(ReadOnlySpan<byte> text, string where)
        {
            Rune.DecodeFromUtf8(text, out Rune rune, out int length);
            return "invalid character " + QuoteRune(rune == Rune.ReplacementChar && length != 3 ? text[..1] : text[..length]) + " " + where;
        }

        /// <summary>Go: <c>jsonwire.InvalidTextError</c> for text in a string.</summary>
        private static string InvalidText(string label, ReadOnlySpan<byte> what)
        {
            string text = Encoding.UTF8.GetString(what);
            bool needsEscape = false;
            foreach (Rune r in text.EnumerateRunes())
            {
                needsEscape |= r.Value is '`' or 0xFFFD || Rune.IsWhiteSpace(r) || Rune.IsControl(r);
            }
            return $"invalid {label} {(needsEscape ? QuoteBytes(what) : "`" + text + "`")} in string";
        }

        /// <summary>Go: <c>strconv.Quote</c>, where the text may not be valid UTF-8.</summary>
        private static string QuoteBytes(ReadOnlySpan<byte> s)
        {
            var text = new StringBuilder("\"");
            while (s.Length != 0)
            {
                if (Rune.DecodeFromUtf8(s, out Rune rune, out int length) == OperationStatus.Done)
                {
                    text.Append(SemverUtil.GoQuote(rune.ToString()).AsSpan()[1..^1]);
                }
                else
                {
                    length = 1;
                    text.Append("\\x").Append(s[0].ToString("x2", CultureInfo.InvariantCulture));
                }
                s = s[length..];
            }
            return text.Append('"').ToString();
        }

        /// <summary>Go: <c>jsonwire.QuoteRune</c>.</summary>
        public static string QuoteRune(ReadOnlySpan<byte> s)
        {
            if (Rune.DecodeFromUtf8(s, out Rune rune, out _) != OperationStatus.Done)
            {
                return "'\\x" + s[0].ToString("x", CultureInfo.InvariantCulture) + "'";
            }
            return rune.Value switch
            {
                '\'' => "'\\''",
                '"' => "'\"'",
                _ => "'" + SemverUtil.GoQuote(rune.ToString())[1..^1] + "'",
            };
        }
    }
}

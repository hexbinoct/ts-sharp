// Ported from TypeScript v7.1.2: tsc/internal/json/json.go (json.Encoder = jsontext.Encoder). The token-level output
// rules (delimiters, multiline indentation, string escaping, number formatting) reproduce Go's
// encoding/json/jsontext (encode.go, state.go) and encoding/json/internal/jsonwire (encode.go).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;

namespace TsSharp.Json;

/// <summary>
/// Go: <c>jsontext.Encoder</c> — a streaming JSON token writer. It always behaves as with
/// <c>AllowInvalidUTF8(true)</c> (the default of tsgo's json wrapper): unpaired surrogates (the UTF-16 analogue of
/// invalid UTF-8) are written as U+FFFD. Output goes to an internal buffer; see <see cref="ToString"/>.
/// </summary>
public sealed class Encoder
{
    private readonly StringBuilder _buf;
    private readonly bool _multiline;
    private readonly string _indent;
    private readonly string _indentPrefix;
    private readonly bool _omitTopLevelNewline;

    // Go: stateMachine. One entry per open object/array; the implicit top-level "array" is depth 1.
    private readonly List<Frame> _stack = new(8);
    private int _topLevelCount;

    private struct Frame
    {
        public bool IsObject;
        public int Length; // number of names+values written (objects) or values (arrays)
        public HashSet<string>? Names; // duplicate-name detection when !AllowDuplicateNames
    }

    private readonly bool _allowDuplicateNames;

    internal Encoder(StringBuilder buffer, in JsonOptions options, bool omitTopLevelNewline)
    {
        _buf = buffer;
        _indent = options.Indent ?? "";
        _indentPrefix = options.IndentPrefix ?? "";
        _multiline = options.Indent is not null || options.IndentPrefix is not null;
        if (_multiline && options.Indent is null)
        {
            _indent = "\t"; // jsontext default when only a prefix is given
        }
        _allowDuplicateNames = options.AllowDuplicateNames;
        _omitTopLevelNewline = omitTopLevelNewline;
    }

    /// <summary>Creates an encoder writing to a fresh buffer (Go: <c>jsontext.NewEncoder</c>).</summary>
    public static Encoder New(params ReadOnlySpan<JsonOption> opts) =>
        new(new StringBuilder(), JsonOptions.From(opts), omitTopLevelNewline: false);

    /// <summary>The text written so far.</summary>
    public override string ToString() => _buf.ToString();

    internal StringBuilder Buffer => _buf;

    /// <summary>Go: <c>Encoder.StackDepth</c>.</summary>
    public int StackDepth() => _stack.Count;

    private int Depth => _stack.Count + 1;

    private bool LastNeedsImplicitColon()
    {
        if (_stack.Count == 0)
        {
            return false;
        }
        Frame f = _stack[^1];
        return f.IsObject && (f.Length & 1) == 1;
    }

    private bool LastNeedsImplicitComma(JsonKind next)
    {
        if (_stack.Count == 0)
        {
            return _topLevelCount > 0 && next != JsonKind.EndObject && next != JsonKind.EndArray;
        }
        Frame f = _stack[^1];
        if (next == JsonKind.EndObject || next == JsonKind.EndArray)
        {
            return false;
        }
        return f.IsObject ? f.Length > 0 && (f.Length & 1) == 0 : f.Length > 0;
    }

    private int LastLength => _stack.Count == 0 ? _topLevelCount : _stack[^1].Length;

    /// <summary>Go: <c>stateMachine.NeedIndent</c>.</summary>
    private int NeedIndent(JsonKind next)
    {
        bool willEnd = next == JsonKind.EndObject || next == JsonKind.EndArray;
        if (Depth == 1)
        {
            return 0; // top-level values are never indented
        }
        if (LastLength == 0 && willEnd)
        {
            return 0; // an empty object or array is never indented
        }
        if (LastLength == 0 || LastNeedsImplicitComma(next))
        {
            return Depth;
        }
        if (willEnd)
        {
            return Depth - 1;
        }
        return 0;
    }

    /// <summary>Go: <c>encoderState.appendWhitespace</c> preceded by <c>MayAppendDelim</c>.</summary>
    private void AppendDelimAndWhitespace(JsonKind next)
    {
        if (LastNeedsImplicitColon())
        {
            _buf.Append(':');
            if (_multiline)
            {
                _buf.Append(' '); // SpaceAfterColon is implied by Multiline
            }
            return;
        }
        if (LastNeedsImplicitComma(next) && _stack.Count != 0)
        {
            _buf.Append(',');
        }
        if (_multiline)
        {
            int n = NeedIndent(next);
            if (n > 0)
            {
                _buf.Append('\n');
                _buf.Append(_indentPrefix);
                for (; n > 1; n--)
                {
                    _buf.Append(_indent);
                }
            }
        }
    }

    /// <summary>Go: <c>Encoder.WriteToken</c>.</summary>
    public void WriteToken(Token token)
    {
        JsonKind kind = token.Kind();
        bool isName = _stack.Count != 0 && _stack[^1].IsObject && (_stack[^1].Length & 1) == 0;
        switch (kind)
        {
            case JsonKind.EndObject:
                if (_stack.Count == 0 || !_stack[^1].IsObject || (_stack[^1].Length & 1) == 1)
                {
                    throw new JsonError("jsontext: mismatching object end");
                }
                AppendDelimAndWhitespace(kind);
                _buf.Append('}');
                _stack.RemoveAt(_stack.Count - 1);
                EndValue();
                return;
            case JsonKind.EndArray:
                if (_stack.Count == 0 || _stack[^1].IsObject)
                {
                    throw new JsonError("jsontext: mismatching array end");
                }
                AppendDelimAndWhitespace(kind);
                _buf.Append(']');
                _stack.RemoveAt(_stack.Count - 1);
                EndValue();
                return;
        }
        if (isName && kind != JsonKind.String)
        {
            throw new JsonError("jsontext: missing string for object name");
        }
        AppendDelimAndWhitespace(kind);
        switch (kind)
        {
            case JsonKind.BeginObject:
                _buf.Append('{');
                _stack.Add(new Frame { IsObject = true });
                return;
            case JsonKind.BeginArray:
                _buf.Append('[');
                _stack.Add(new Frame { IsObject = false });
                return;
            case JsonKind.Null:
                _buf.Append("null");
                break;
            case JsonKind.True:
                _buf.Append("true");
                break;
            case JsonKind.False:
                _buf.Append("false");
                break;
            case JsonKind.Number:
                _buf.Append(token.String());
                break;
            case JsonKind.String:
                string s = token.String();
                if (isName && !_allowDuplicateNames)
                {
                    Frame f = _stack[^1];
                    f.Names ??= new HashSet<string>(StringComparer.Ordinal);
                    if (!f.Names.Add(s))
                    {
                        throw new JsonError("jsontext: duplicate object member name " + QuoteForMessage(s));
                    }
                    _stack[^1] = f;
                }
                JsonUtil.AppendQuote(_buf, s);
                break;
            default:
                throw new JsonError("jsontext: invalid token");
        }
        EndValue();
    }

    /// <summary>Writes pre-encoded, valid JSON value text verbatim (Go: <c>Encoder.WriteValue</c> without reformatting).</summary>
    public void WriteRawValue(ReadOnlySpan<char> value)
    {
        JsonKind kind = value.Length == 0 ? JsonKind.Invalid : KindOfFirst(value[0]);
        AppendDelimAndWhitespace(kind);
        _buf.Append(value);
        EndValue();
    }

    private static JsonKind KindOfFirst(char c) => c switch
    {
        'n' => JsonKind.Null,
        't' => JsonKind.True,
        'f' => JsonKind.False,
        '"' => JsonKind.String,
        '{' => JsonKind.BeginObject,
        '[' => JsonKind.BeginArray,
        _ => JsonKind.Number,
    };

    private void EndValue()
    {
        if (_stack.Count == 0)
        {
            _topLevelCount++;
            if (!_omitTopLevelNewline)
            {
                _buf.Append('\n'); // jsontext terminates every top-level value with a newline
            }
            return;
        }
        Frame f = _stack[^1];
        f.Length++;
        _stack[^1] = f;
    }

    private static string QuoteForMessage(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        JsonUtil.AppendQuote(sb, s);
        return sb.ToString();
    }
}

/// <summary>Errors raised by the JSON encoder/decoder (Go returns them as <c>error</c> values).</summary>
public sealed class JsonError(string message) : Exception(message);

// Ported from TypeScript v7.1.2: tsc/internal/json/json.go (json.Decoder = jsontext.Decoder). The grammar and the
// validation rules (strict RFC 8259 syntax, no duplicate names, escapes, surrogates) follow Go's
// encoding/json/jsontext + encoding/json/internal/jsonwire (decode.go).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;

namespace TsSharp.Json;

/// <summary>
/// Go: <c>jsontext.Decoder</c> — a streaming JSON token reader over in-memory text. Delimiters (<c>,</c> and
/// <c>:</c>) are consumed implicitly, as in jsontext. Errors are thrown as <see cref="JsonError"/>.
/// </summary>
public sealed class Decoder
{
    private readonly string _text;
    private int _pos;
    private readonly bool _allowDuplicateNames;
    private readonly List<Frame> _stack = new(8);
    private int _topLevelCount;

    private struct Frame
    {
        public bool IsObject;
        public int Length;
        public HashSet<string>? Names;
    }

    internal Decoder(string text, in JsonOptions options)
    {
        _text = text ?? "";
        _allowDuplicateNames = options.AllowDuplicateNames;
    }

    /// <summary>Go: <c>jsontext.NewDecoder</c> (over text instead of an io.Reader).</summary>
    public static Decoder New(string text, params ReadOnlySpan<JsonOption> opts) => new(text, JsonOptions.From(opts));

    /// <summary>Go: <c>Decoder.InputOffset</c>.</summary>
    public int InputOffset() => _pos;

    /// <summary>Go: <c>Decoder.StackDepth</c>.</summary>
    public int StackDepth() => _stack.Count;

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\n' or '\r';

    private void SkipWhitespace()
    {
        ReadOnlySpan<char> text = _text;
        int pos = _pos;
        while (pos < text.Length && IsWhitespace(text[pos]))
        {
            pos++;
        }
        _pos = pos;
    }

    private bool NeedsColon() => _stack.Count != 0 && _stack[^1].IsObject && (_stack[^1].Length & 1) == 1;

    private bool NeedsComma() => _stack.Count != 0 && _stack[^1].Length > 0 && !NeedsColon();

    /// <summary>Consumes whitespace and the implicit delimiter before the next token; returns the next char or -1.</summary>
    private int Prepare(bool forPeek)
    {
        SkipWhitespace();
        if (_pos >= _text.Length)
        {
            return -1;
        }
        char c = _text[_pos];
        if (c == '}' || c == ']')
        {
            return c;
        }
        if (NeedsColon())
        {
            if (c != ':')
            {
                if (forPeek)
                {
                    return -2;
                }
                throw Error("missing character ':' after object name");
            }
            _pos++;
            SkipWhitespace();
        }
        else if (NeedsComma())
        {
            if (c != ',')
            {
                if (forPeek)
                {
                    return -2;
                }
                throw Error("missing character ',' after object or array value");
            }
            _pos++;
            SkipWhitespace();
            if (_pos < _text.Length && (_text[_pos] == '}' || _text[_pos] == ']'))
            {
                if (forPeek)
                {
                    return -2;
                }
                throw Error("invalid character '" + _text[_pos] + "' after ','");
            }
        }
        return _pos < _text.Length ? _text[_pos] : -1;
    }

    /// <summary>Go: <c>Decoder.PeekKind</c> — the kind of the next token, or <see cref="JsonKind.Invalid"/>.</summary>
    public JsonKind PeekKind()
    {
        int save = _pos;
        int c = Prepare(forPeek: true);
        _pos = save;
        return c switch
        {
            'n' => JsonKind.Null,
            't' => JsonKind.True,
            'f' => JsonKind.False,
            '"' => JsonKind.String,
            '{' => JsonKind.BeginObject,
            '}' => JsonKind.EndObject,
            '[' => JsonKind.BeginArray,
            ']' => JsonKind.EndArray,
            '-' or (>= '0' and <= '9') => JsonKind.Number,
            _ => JsonKind.Invalid,
        };
    }

    /// <summary>Go: <c>Decoder.ReadToken</c>.</summary>
    public Token ReadToken()
    {
        int c = Prepare(forPeek: false);
        if (c < 0)
        {
            throw Error("unexpected EOF");
        }
        bool isName = _stack.Count != 0 && _stack[^1].IsObject && (_stack[^1].Length & 1) == 0;
        switch (c)
        {
            case '}':
                if (_stack.Count == 0 || !_stack[^1].IsObject || NeedsColon())
                {
                    throw Error("invalid character '}'");
                }
                _pos++;
                _stack.RemoveAt(_stack.Count - 1);
                EndValue();
                return Token.EndObject;
            case ']':
                if (_stack.Count == 0 || _stack[^1].IsObject)
                {
                    throw Error("invalid character ']'");
                }
                _pos++;
                _stack.RemoveAt(_stack.Count - 1);
                EndValue();
                return Token.EndArray;
        }
        if (isName && c != '"')
        {
            throw Error("invalid character '" + (char)c + "' at start of object name");
        }
        switch (c)
        {
            case '{':
                _pos++;
                _stack.Add(new Frame { IsObject = true });
                return Token.BeginObject;
            case '[':
                _pos++;
                _stack.Add(new Frame { IsObject = false });
                return Token.BeginArray;
            case 'n':
                ConsumeLiteral("null");
                EndValue();
                return Token.Null;
            case 't':
                ConsumeLiteral("true");
                EndValue();
                return Token.True;
            case 'f':
                ConsumeLiteral("false");
                EndValue();
                return Token.False;
            case '"':
                string s = ConsumeString();
                if (isName && !_allowDuplicateNames)
                {
                    Frame f = _stack[^1];
                    f.Names ??= new HashSet<string>(StringComparer.Ordinal);
                    if (!f.Names.Add(s))
                    {
                        throw Error("duplicate object member name \"" + s + "\"");
                    }
                    _stack[^1] = f;
                }
                EndValue();
                return Token.String(s);
            default:
                if (c == '-' || (c >= '0' && c <= '9'))
                {
                    string literal = ConsumeNumber();
                    EndValue();
                    return Token.RawNumber(literal);
                }
                throw Error("invalid character '" + (char)c + "' at start of value");
        }
    }

    /// <summary>Go: <c>Decoder.SkipValue</c>.</summary>
    public void SkipValue()
    {
        int depth = _stack.Count;
        do
        {
            ReadToken();
        }
        while (_stack.Count > depth);
    }

    /// <summary>Go: <c>Decoder.ReadValue</c> — the raw text of the next complete value (as written in the input).</summary>
    public string ReadValue()
    {
        int save = _pos;
        int c = Prepare(forPeek: false);
        if (c < 0)
        {
            throw Error("unexpected EOF");
        }
        int start = _pos;
        _pos = save;
        if (c == '}' || c == ']')
        {
            ReadToken(); // reports the misplaced delimiter
        }
        SkipValue();
        return _text[start.._pos];
    }

    /// <summary>Checks that only whitespace remains (Go's Unmarshal rejects trailing data).</summary>
    internal void CheckEOF()
    {
        SkipWhitespace();
        if (_pos < _text.Length)
        {
            throw Error("invalid character '" + _text[_pos] + "' after top-level value");
        }
    }

    private void EndValue()
    {
        if (_stack.Count == 0)
        {
            _topLevelCount++;
            return;
        }
        Frame f = _stack[^1];
        f.Length++;
        _stack[^1] = f;
    }

    private void ConsumeLiteral(string literal)
    {
        ReadOnlySpan<char> rest = _text.AsSpan(_pos);
        if (!rest.StartsWith(literal, StringComparison.Ordinal))
        {
            throw Error("invalid literal, expected " + literal);
        }
        _pos += literal.Length;
    }

    private string ConsumeNumber()
    {
        ReadOnlySpan<char> text = _text;
        int start = _pos;
        int pos = _pos;
        if (pos < text.Length && text[pos] == '-')
        {
            pos++;
        }
        if (pos >= text.Length || !char.IsAsciiDigit(text[pos]))
        {
            throw Error("invalid number");
        }
        if (text[pos] == '0')
        {
            pos++;
        }
        else
        {
            while (pos < text.Length && char.IsAsciiDigit(text[pos]))
            {
                pos++;
            }
        }
        if (pos < text.Length && text[pos] == '.')
        {
            pos++;
            if (pos >= text.Length || !char.IsAsciiDigit(text[pos]))
            {
                throw Error("invalid number: missing digits after decimal point");
            }
            while (pos < text.Length && char.IsAsciiDigit(text[pos]))
            {
                pos++;
            }
        }
        if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
        {
            pos++;
            if (pos < text.Length && (text[pos] == '+' || text[pos] == '-'))
            {
                pos++;
            }
            if (pos >= text.Length || !char.IsAsciiDigit(text[pos]))
            {
                throw Error("invalid number: missing digits in exponent");
            }
            while (pos < text.Length && char.IsAsciiDigit(text[pos]))
            {
                pos++;
            }
        }
        _pos = pos;
        return _text.Substring(start, pos - start);
    }

    private string ConsumeString()
    {
        ReadOnlySpan<char> text = _text;
        int pos = _pos + 1; // opening quote
        int runStart = pos;
        // Fast path: no escapes and no invalid characters.
        while (pos < text.Length)
        {
            char c = text[pos];
            if (c == '"')
            {
                _pos = pos + 1;
                return _text.Substring(runStart, pos - runStart);
            }
            if (c == '\\' || c < 0x20 || char.IsSurrogate(c))
            {
                break;
            }
            pos++;
        }
        var sb = new StringBuilder();
        sb.Append(text[runStart..pos]);
        while (true)
        {
            if (pos >= text.Length)
            {
                throw Error("unexpected EOF within string");
            }
            char c = text[pos];
            if (c == '"')
            {
                _pos = pos + 1;
                return sb.ToString();
            }
            if (c < 0x20)
            {
                throw Error("invalid control character within string");
            }
            if (char.IsHighSurrogate(c) && pos + 1 < text.Length && char.IsLowSurrogate(text[pos + 1]))
            {
                sb.Append(c).Append(text[pos + 1]);
                pos += 2;
                continue;
            }
            if (char.IsSurrogate(c))
            {
                // UTF-16 analogue of invalid UTF-8, which Go's decoder rejects by default.
                throw Error("invalid UTF-8 within string");
            }
            if (c != '\\')
            {
                sb.Append(c);
                pos++;
                continue;
            }
            if (pos + 1 >= text.Length)
            {
                throw Error("unexpected EOF within string");
            }
            char e = text[pos + 1];
            pos += 2;
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    int r = ParseHex4(text, pos);
                    pos += 4;
                    if (char.IsHighSurrogate((char)r) && pos + 6 <= text.Length && text[pos] == '\\' && text[pos + 1] == 'u')
                    {
                        int r2 = ParseHex4(text, pos + 2);
                        if (char.IsLowSurrogate((char)r2))
                        {
                            sb.Append((char)r).Append((char)r2);
                            pos += 6;
                            break;
                        }
                    }
                    if (char.IsSurrogate((char)r))
                    {
                        // Go (jsonwire.AppendUnquote) replaces an unpaired surrogate escape with U+FFFD.
                        sb.Append('\uFFFD');
                    }
                    else
                    {
                        sb.Append((char)r);
                    }
                    break;
                default:
                    throw Error("invalid escape sequence within string");
            }
        }
    }

    private int ParseHex4(ReadOnlySpan<char> text, int pos)
    {
        if (pos + 4 > text.Length)
        {
            throw Error("unexpected EOF within string");
        }
        int value = 0;
        for (int i = 0; i < 4; i++)
        {
            int d = HexValue(text[pos + i]);
            if (d < 0)
            {
                throw Error("invalid escape sequence within string");
            }
            value = (value << 4) | d;
        }
        return value;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    private JsonError Error(string message) => new("jsontext: " + message + " (at offset " + _pos + ")");
}

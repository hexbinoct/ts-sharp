// Ported from TypeScript v7.1.2: tsc/internal/sourcemap (json.Marshal / json.Unmarshal of the source map structs)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// The escaping and validation rules follow Go's encoding/json/v2 + encoding/json/jsontext (internal/jsonwire),
// as configured by tsc/internal/json: Marshal uses AllowInvalidUTF8(true); Unmarshal uses the v2 defaults.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace TsSharp.SourceMap;

/// <summary>
/// Hand-written JSON (de)serialization of the sourcemap structs, byte-identical to tsgo's
/// <c>json.Marshal(gen.RawSourceMap())</c> and with the same acceptance rules as tsgo's <c>json.Unmarshal</c> into
/// them.
/// </summary>
// DIVERGENCE: hand-written json.Marshal/json.Unmarshal for RawSourceMap; replace with TsSharp json when it lands.
public static class SourceMapJson
{
    // Go jsonwire.escapeASCII without the EscapeForHTML entries ('<', '>', '&' are not escaped by default in v2),
    // plus every UTF-16 surrogate (to validate pairs; Go validates UTF-8 at the same point).
    private static readonly SearchValues<char> s_needsEscape = SearchValues.Create(BuildNeedsEscape());

    private static string BuildNeedsEscape()
    {
        char[] chars = new char[0x20 + 2 + 0x800];
        int n = 0;
        for (int c = 0; c < 0x20; c++)
        {
            chars[n++] = (char)c;
        }
        chars[n++] = '"';
        chars[n++] = '\\';
        for (int c = 0xD800; c <= 0xDFFF; c++)
        {
            chars[n++] = (char)c;
        }
        return new string(chars, 0, n);
    }

    /// <summary>Go: <c>json.Marshal(rawSourceMap)</c> (struct field order, <c>omitzero</c> tags, nil slices as <c>[]</c>).</summary>
    public static string Marshal(RawSourceMap sourceMap)
    {
        int estimate = 96 + sourceMap.File.Length + sourceMap.SourceRoot.Length + sourceMap.Mappings.Length;
        CharBuffer buffer = new(estimate + EstimateLength(sourceMap.Sources) + EstimateLength(sourceMap.Names) + EstimateLength(sourceMap.SourcesContent));
        buffer.Append("{\"version\":");
        AppendInt(ref buffer, sourceMap.Version);
        buffer.Append(",\"file\":");
        AppendQuote(ref buffer, sourceMap.File);
        if (sourceMap.SourceRoot.Length != 0)
        {
            buffer.Append(",\"sourceRoot\":");
            AppendQuote(ref buffer, sourceMap.SourceRoot);
        }
        buffer.Append(",\"sources\":");
        AppendStringArray(ref buffer, sourceMap.Sources);
        buffer.Append(",\"names\":");
        AppendStringArray(ref buffer, sourceMap.Names);
        buffer.Append(",\"mappings\":");
        AppendQuote(ref buffer, sourceMap.Mappings);
        if (sourceMap.SourcesContent is not null)
        {
            buffer.Append(",\"sourcesContent\":");
            AppendStringPointerArray(ref buffer, sourceMap.SourcesContent);
        }
        buffer.Append('}');
        return buffer.ToStringAndRelease();
    }

    /// <summary>Go: <c>json.Marshal(values)</c> for a <c>[]*string</c> (nil slice → <c>[]</c>, nil element → <c>null</c>).</summary>
    public static string MarshalStringPointers(string?[]? values)
    {
        CharBuffer buffer = new(16 + EstimateLength(values));
        AppendStringPointerArray(ref buffer, values);
        return buffer.ToStringAndRelease();
    }

    /// <summary>Go: <c>json.Marshal(s)</c> for a string.</summary>
    public static string MarshalString(string value)
    {
        CharBuffer buffer = new(value.Length + 2);
        AppendQuote(ref buffer, value);
        return buffer.ToStringAndRelease();
    }

    private static int EstimateLength(string?[]? values)
    {
        if (values is null)
        {
            return 2;
        }
        int length = 2;
        foreach (string? value in values)
        {
            length += (value?.Length ?? 4) + 3;
        }
        return length;
    }

    private static void AppendInt(ref CharBuffer buffer, int value)
    {
        Span<char> span = buffer.GetSpan(11);
        bool ok = value.TryFormat(span, out int written, default, CultureInfo.InvariantCulture);
        TsSharp.Core.Debug.Assert(ok);
        buffer.Advance(written);
    }

    private static void AppendStringArray(ref CharBuffer buffer, string[]? values)
    {
        buffer.Append('[');
        if (values is not null)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                {
                    buffer.Append(',');
                }
                // A Go string is never nil; treat a null element as "".
                AppendQuote(ref buffer, values[i] ?? "");
            }
        }
        buffer.Append(']');
    }

    private static void AppendStringPointerArray(ref CharBuffer buffer, string?[]? values)
    {
        buffer.Append('[');
        if (values is not null)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                {
                    buffer.Append(',');
                }
                string? value = values[i];
                if (value is null)
                {
                    buffer.Append("null");
                }
                else
                {
                    AppendQuote(ref buffer, value);
                }
            }
        }
        buffer.Append(']');
    }

    /// <summary>
    /// Go: <c>jsonwire.AppendQuote</c> with no escape flags: escapes only <c>"</c>, <c>\</c> and control characters
    /// (short forms <c>\b \f \n \r \t</c>, otherwise lowercase <c>\u00xx</c>); everything else is copied verbatim.
    /// </summary>
    internal static void AppendQuote(ref CharBuffer buffer, scoped ReadOnlySpan<char> s)
    {
        buffer.Append('"');
        while (true)
        {
            int i = s.IndexOfAny(s_needsEscape);
            if (i < 0)
            {
                buffer.Append(s);
                break;
            }
            buffer.Append(s[..i]);
            char c = s[i];
            if (char.IsSurrogate(c))
            {
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    buffer.Append(c);
                    buffer.Append(s[i + 1]);
                    s = s[(i + 2)..];
                    continue;
                }
                // UTF16: Go replaces invalid UTF-8 with U+FFFD (AllowInvalidUTF8 only suppresses the error); the UTF-16
                // analogue of invalid UTF-8 is a lone surrogate.
                buffer.Append('\uFFFD');
                s = s[(i + 1)..];
                continue;
            }
            AppendEscapedASCII(ref buffer, c);
            s = s[(i + 1)..];
        }
        buffer.Append('"');
    }

    private static void AppendEscapedASCII(ref CharBuffer buffer, char c)
    {
        switch (c)
        {
            case '"':
            case '\\':
                buffer.Append('\\');
                buffer.Append(c);
                break;
            case '\b':
                buffer.Append("\\b");
                break;
            case '\f':
                buffer.Append("\\f");
                break;
            case '\n':
                buffer.Append("\\n");
                break;
            case '\r':
                buffer.Append("\\r");
                break;
            case '\t':
                buffer.Append("\\t");
                break;
            default:
                AppendEscapedUTF16(ref buffer, c);
                break;
        }
    }

    private static void AppendEscapedUTF16(ref CharBuffer buffer, char x)
    {
        const string hex = "0123456789abcdef";
        Span<char> span = buffer.GetSpan(6);
        span[0] = '\\';
        span[1] = 'u';
        span[2] = hex[(x >> 12) & 0xf];
        span[3] = hex[(x >> 8) & 0xf];
        span[4] = hex[(x >> 4) & 0xf];
        span[5] = hex[x & 0xf];
        buffer.Advance(6);
    }

    /// <summary>
    /// Go: <c>json.Unmarshal([]byte(contents), &amp;rawSourceMap)</c> into a <see cref="RawSourceMap"/> (v2 default
    /// options). Returns false where Go returns an error.
    /// </summary>
    public static bool TryUnmarshal(string contents, [NotNullWhen(true)] out RawSourceMap? result)
    {
        ParsedSourceMapJson? parsed = Parse(contents);
        if (parsed is null)
        {
            result = null;
            return false;
        }
        string[]? sources = null;
        if (parsed.Sources is not null)
        {
            sources = new string[parsed.Sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                sources[i] = parsed.Sources[i] ?? ""; // JSON null into a Go string is the zero value.
            }
        }
        result = new RawSourceMap
        {
            // Go int is 64-bit; a version outside the int range cannot be a valid source map version anyway.
            Version = unchecked((int)parsed.Version),
            File = parsed.File,
            SourceRoot = parsed.SourceRoot ?? "",
            Sources = sources,
            Names = parsed.Names,
            Mappings = parsed.Mappings,
            SourcesContent = parsed.SourcesContent,
        };
        return true;
    }

    /// <summary>
    /// The members of a source map object as Go's v2 unmarshaler sees them. <c>null</c> for an array means Go's nil slice
    /// (absent or JSON <c>null</c>); a <c>null</c> element is a JSON <c>null</c> element (a nil <c>*string</c>).
    /// </summary>
    internal sealed class ParsedSourceMapJson
    {
        public long Version;
        public string File = "";
        public string? SourceRoot;
        public string?[]? Sources;
        public string[]? Names;
        public string Mappings = "";
        public string?[]? SourcesContent;
    }

    // Field bits for duplicate-name detection of the known members.
    private const int VersionBit = 1 << 0;
    private const int FileBit = 1 << 1;
    private const int SourceRootBit = 1 << 2;
    private const int SourcesBit = 1 << 3;
    private const int NamesBit = 1 << 4;
    private const int MappingsBit = 1 << 5;
    private const int SourcesContentBit = 1 << 6;

    /// <summary>
    /// Parses <paramref name="contents"/> with the acceptance rules of Go's <c>json.Unmarshal</c> (encoding/json/v2,
    /// default options) into the source map member set. Returns null where Go reports an error.
    /// </summary>
    internal static ParsedSourceMapJson? Parse(string contents)
    {
        JsonReader reader = new(contents);
        ParsedSourceMapJson result = new();
        reader.SkipWhitespace();
        if (reader.TryReadLiteral("null"))
        {
            // Unmarshaling null into a struct leaves it at its zero value.
            reader.SkipWhitespace();
            return reader.AtEnd ? result : null;
        }
        if (!reader.TryConsume('{'))
        {
            return null;
        }
        int seen = 0;
        HashSet<string>? otherNames = null;
        reader.SkipWhitespace();
        if (!reader.TryConsume('}'))
        {
            while (true)
            {
                reader.SkipWhitespace();
                if (!reader.TryReadString(out string? name))
                {
                    return null;
                }
                reader.SkipWhitespace();
                if (!reader.TryConsume(':'))
                {
                    return null;
                }
                reader.SkipWhitespace();
                int bit = name switch
                {
                    "version" => VersionBit,
                    "file" => FileBit,
                    "sourceRoot" => SourceRootBit,
                    "sources" => SourcesBit,
                    "names" => NamesBit,
                    "mappings" => MappingsBit,
                    "sourcesContent" => SourcesContentBit,
                    _ => 0,
                };
                if (bit != 0)
                {
                    // jsontext rejects duplicate member names by default (AllowDuplicateNames(false)).
                    if ((seen & bit) != 0)
                    {
                        return null;
                    }
                    seen |= bit;
                }
                else
                {
                    otherNames ??= new HashSet<string>(StringComparer.Ordinal);
                    if (!otherNames.Add(name))
                    {
                        return null;
                    }
                }
                bool ok = bit switch
                {
                    VersionBit => reader.TryReadInt(out result.Version),
                    FileBit => reader.TryReadStringOrNull(out string? file) && Assign(out result.File, file ?? ""),
                    SourceRootBit => reader.TryReadStringOrNull(out result.SourceRoot),
                    SourcesBit => reader.TryReadStringArray(out result.Sources),
                    NamesBit => reader.TryReadStringArray(out string?[]? names) && Assign(out result.Names, NonNullStrings(names)),
                    MappingsBit => reader.TryReadStringOrNull(out string? mappings) && Assign(out result.Mappings, mappings ?? ""),
                    SourcesContentBit => reader.TryReadStringArray(out result.SourcesContent),
                    _ => reader.TrySkipValue(1),
                };
                if (!ok)
                {
                    return null;
                }
                reader.SkipWhitespace();
                if (reader.TryConsume(','))
                {
                    continue;
                }
                if (reader.TryConsume('}'))
                {
                    break;
                }
                return null;
            }
        }
        reader.SkipWhitespace();
        return reader.AtEnd ? result : null;
    }

    private static bool Assign<T>(out T field, T value)
    {
        field = value;
        return true;
    }

    // JSON null elements unmarshal into a Go []string as "".
    private static string[]? NonNullStrings(string?[]? values)
    {
        if (values is null)
        {
            return null;
        }
        string[] result = new string[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            result[i] = values[i] ?? "";
        }
        return result;
    }

    /// <summary>A strict RFC 8259 reader over UTF-16 text with jsontext's default validation rules.</summary>
    private ref struct JsonReader
    {
        // jsontext: maxNestingDepth.
        private const int MaxNestingDepth = 10000;

        private readonly ReadOnlySpan<char> _s;
        private int _pos;

        public JsonReader(string s)
        {
            _s = s;
            _pos = 0;
        }

        public readonly bool AtEnd => _pos >= _s.Length;

        public void SkipWhitespace()
        {
            while (_pos < _s.Length && _s[_pos] is ' ' or '\t' or '\n' or '\r')
            {
                _pos++;
            }
        }

        public bool TryConsume(char c)
        {
            if (_pos < _s.Length && _s[_pos] == c)
            {
                _pos++;
                return true;
            }
            return false;
        }

        private readonly char Peek() => _pos < _s.Length ? _s[_pos] : '\0';

        public bool TryReadLiteral(string literal)
        {
            if (_s[_pos..].StartsWith(literal, StringComparison.Ordinal))
            {
                _pos += literal.Length;
                return true;
            }
            return false;
        }

        // Go: unmarshal of a JSON value into a Go int (64-bit): null → 0; an integer literal in range; anything else is
        // an error (including fractions and exponents).
        public bool TryReadInt(out long value)
        {
            value = 0;
            if (TryReadLiteral("null"))
            {
                return true;
            }
            if (!TryReadNumber(out int start, out int end))
            {
                return false;
            }
            ReadOnlySpan<char> literal = _s[start..end];
            bool negative = literal[0] == '-';
            ReadOnlySpan<char> digits = negative ? literal[1..] : literal;
            ulong n = 0;
            foreach (char c in digits)
            {
                if (c is < '0' or > '9')
                {
                    return false; // strconv.ErrSyntax
                }
                ulong next = n * 10 + (ulong)(c - '0');
                if (n > ulong.MaxValue / 10 || next < n * 10)
                {
                    return false; // overflow
                }
                n = next;
            }
            const ulong maxInt = 1UL << 63;
            if (negative ? n > maxInt : n > maxInt - 1)
            {
                return false; // strconv.ErrRange
            }
            value = negative ? unchecked(-(long)n) : (long)n;
            return true;
        }

        public bool TryReadStringOrNull(out string? value)
        {
            if (TryReadLiteral("null"))
            {
                value = null;
                return true;
            }
            return TryReadString(out value);
        }

        // Go: unmarshal into []string / []*string: null → nil slice; otherwise an array of strings or nulls.
        public bool TryReadStringArray(out string?[]? values)
        {
            values = null;
            if (TryReadLiteral("null"))
            {
                return true;
            }
            if (!TryConsume('['))
            {
                return false;
            }
            List<string?> list = [];
            SkipWhitespace();
            if (!TryConsume(']'))
            {
                while (true)
                {
                    SkipWhitespace();
                    if (!TryReadStringOrNull(out string? element))
                    {
                        return false;
                    }
                    list.Add(element);
                    SkipWhitespace();
                    if (TryConsume(','))
                    {
                        continue;
                    }
                    if (TryConsume(']'))
                    {
                        break;
                    }
                    return false;
                }
            }
            values = list.ToArray();
            return true;
        }

        // jsonwire.ConsumeNumber: -?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?
        private bool TryReadNumber(out int start, out int end)
        {
            start = _pos;
            end = _pos;
            int p = _pos;
            if (p < _s.Length && _s[p] == '-')
            {
                p++;
            }
            if (p >= _s.Length)
            {
                return false;
            }
            if (_s[p] == '0')
            {
                p++;
            }
            else if (_s[p] is >= '1' and <= '9')
            {
                p++;
                while (p < _s.Length && _s[p] is >= '0' and <= '9')
                {
                    p++;
                }
            }
            else
            {
                return false;
            }
            if (p < _s.Length && _s[p] == '.')
            {
                p++;
                if (p >= _s.Length || _s[p] is < '0' or > '9')
                {
                    return false;
                }
                while (p < _s.Length && _s[p] is >= '0' and <= '9')
                {
                    p++;
                }
            }
            if (p < _s.Length && _s[p] is 'e' or 'E')
            {
                p++;
                if (p < _s.Length && _s[p] is '+' or '-')
                {
                    p++;
                }
                if (p >= _s.Length || _s[p] is < '0' or > '9')
                {
                    return false;
                }
                while (p < _s.Length && _s[p] is >= '0' and <= '9')
                {
                    p++;
                }
            }
            end = p;
            _pos = p;
            return true;
        }

        /// <summary>
        /// jsonwire.ConsumeString + AppendUnquote with UTF-8 validation: raw control characters, invalid escapes,
        /// lone surrogates (raw or escaped; the UTF-16 analogue of invalid UTF-8) are errors.
        /// </summary>
        public bool TryReadString([NotNullWhen(true)] out string? value)
        {
            value = null;
            if (!TryConsume('"'))
            {
                return false;
            }
            int start = _pos;
            // Fast path: no escapes, no surrogates.
            while (_pos < _s.Length)
            {
                char c = _s[_pos];
                if (c == '"')
                {
                    value = new string(_s[start.._pos]);
                    _pos++;
                    return true;
                }
                if (c == '\\' || c < 0x20 || char.IsSurrogate(c))
                {
                    break;
                }
                _pos++;
            }
            CharBuffer buffer = new(_pos - start + 16);
            buffer.Append(_s[start.._pos]);
            while (_pos < _s.Length)
            {
                char c = _s[_pos];
                if (c == '"')
                {
                    _pos++;
                    value = buffer.ToString();
                    return true;
                }
                if (c < 0x20)
                {
                    return false;
                }
                if (char.IsHighSurrogate(c))
                {
                    if (_pos + 1 < _s.Length && char.IsLowSurrogate(_s[_pos + 1]))
                    {
                        buffer.Append(c);
                        buffer.Append(_s[_pos + 1]);
                        _pos += 2;
                        continue;
                    }
                    return false;
                }
                if (char.IsLowSurrogate(c))
                {
                    return false;
                }
                if (c != '\\')
                {
                    buffer.Append(c);
                    _pos++;
                    continue;
                }
                if (_pos + 1 >= _s.Length)
                {
                    return false;
                }
                switch (_s[_pos + 1])
                {
                    case '"':
                    case '\\':
                    case '/':
                        buffer.Append(_s[_pos + 1]);
                        _pos += 2;
                        break;
                    case 'b':
                        buffer.Append('\b');
                        _pos += 2;
                        break;
                    case 'f':
                        buffer.Append('\f');
                        _pos += 2;
                        break;
                    case 'n':
                        buffer.Append('\n');
                        _pos += 2;
                        break;
                    case 'r':
                        buffer.Append('\r');
                        _pos += 2;
                        break;
                    case 't':
                        buffer.Append('\t');
                        _pos += 2;
                        break;
                    case 'u':
                        if (!TryParseHex4(_pos + 2, out char v1))
                        {
                            return false;
                        }
                        _pos += 6;
                        if (char.IsSurrogate(v1))
                        {
                            if (_pos + 1 >= _s.Length || _s[_pos] != '\\' || _s[_pos + 1] != 'u' ||
                                !TryParseHex4(_pos + 2, out char v2) ||
                                !char.IsHighSurrogate(v1) || !char.IsLowSurrogate(v2))
                            {
                                return false;
                            }
                            buffer.Append(v1);
                            buffer.Append(v2);
                            _pos += 6;
                        }
                        else
                        {
                            buffer.Append(v1);
                        }
                        break;
                    default:
                        return false;
                }
            }
            return false;
        }

        private readonly bool TryParseHex4(int p, out char value)
        {
            value = '\0';
            if (p + 4 > _s.Length)
            {
                return false;
            }
            int v = 0;
            for (int i = p; i < p + 4; i++)
            {
                char c = _s[i];
                int d = c switch
                {
                    >= '0' and <= '9' => c - '0',
                    >= 'a' and <= 'f' => c - 'a' + 10,
                    >= 'A' and <= 'F' => c - 'A' + 10,
                    _ => -1,
                };
                if (d < 0)
                {
                    return false;
                }
                v = (v << 4) | d;
            }
            value = (char)v;
            return true;
        }

        /// <summary>
        /// Skips (and fully validates) one JSON value, iteratively. <paramref name="depth"/> is the nesting depth of the
        /// container the value is in. Nested objects are checked for duplicate member names, as jsontext does.
        /// </summary>
        public bool TrySkipValue(int depth)
        {
            // One frame per open container: a name set for objects, null for arrays.
            List<HashSet<string>?>? stack = null;
            int stackCount = 0;
            bool expectName = false;
            while (true)
            {
                SkipWhitespace();
                if (expectName)
                {
                    expectName = false;
                    if (!TryReadString(out string? name))
                    {
                        return false;
                    }
                    if (!stack![stackCount - 1]!.Add(name))
                    {
                        return false;
                    }
                    SkipWhitespace();
                    if (!TryConsume(':'))
                    {
                        return false;
                    }
                    continue;
                }

                // A value.
                char c = Peek();
                if (c is '{' or '[')
                {
                    _pos++;
                    if (depth + stackCount + 1 > MaxNestingDepth)
                    {
                        return false;
                    }
                    stack ??= [];
                    HashSet<string>? frame = c == '{' ? new HashSet<string>(StringComparer.Ordinal) : null;
                    if (stackCount < stack.Count)
                    {
                        stack[stackCount] = frame;
                    }
                    else
                    {
                        stack.Add(frame);
                    }
                    stackCount++;
                    SkipWhitespace();
                    if (TryConsume(c == '{' ? '}' : ']'))
                    {
                        stackCount--;
                    }
                    else
                    {
                        expectName = c == '{';
                        continue;
                    }
                }
                else if (c == '"')
                {
                    if (!TryReadString(out _))
                    {
                        return false;
                    }
                }
                else if (c is 't' or 'f' or 'n')
                {
                    if (!TryReadLiteral("true") && !TryReadLiteral("false") && !TryReadLiteral("null"))
                    {
                        return false;
                    }
                }
                else if (c == '-' || c is >= '0' and <= '9')
                {
                    if (!TryReadNumber(out _, out _))
                    {
                        return false;
                    }
                }
                else
                {
                    return false;
                }

                // After a value: close containers or move to the next element/member.
                while (true)
                {
                    if (stackCount == 0)
                    {
                        return true;
                    }
                    SkipWhitespace();
                    bool isObject = stack![stackCount - 1] is not null;
                    if (TryConsume(','))
                    {
                        expectName = isObject;
                        break;
                    }
                    if (TryConsume(isObject ? '}' : ']'))
                    {
                        stackCount--;
                        continue;
                    }
                    return false;
                }
            }
        }
    }
}

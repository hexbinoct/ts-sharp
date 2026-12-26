// Ported from TypeScript v7.1.2: tsc/internal/stringutil/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace TsSharp.Core;

public static partial class StringUtil
{
    /// <summary>
    /// C#-only: a hash for file names and paths. The default one of .NET is made to withstand names that were chosen to collide, at
    /// several times the cost, and a compilation looks up paths of 100 characters millions of times.
    /// </summary>
    public static int HashPath(string path)
    {
        if (MeasureSwitch.NoHash)
        {
            return path.GetHashCode();
        }
        const ulong k1 = 0x9E3779B97F4A7C15, k2 = 0xE7037ED1A0B428DB;
        var words = MemoryMarshal.Cast<char, ulong>(path.AsSpan());
        ulong hash = (ulong)path.Length * k1;
        int i = 0;
        for (; i + 1 < words.Length; i += 2)
        {
            hash = Fold(hash ^ words[i], words[i + 1] ^ k2);
        }
        if (i < words.Length)
        {
            // By themselves: combined with the last characters, changes in both could cancel out.
            hash = Fold(hash ^ words[i], k2);
        }
        ulong rest = 0;
        foreach (char c in path.AsSpan(words.Length * 4)) // at most 3
        {
            rest = (rest << 16 | rest >> 48) ^ c;
        }
        hash = Fold(hash ^ rest ^ k1, k2);
        return (int)(hash ^ hash >> 32);

        static ulong Fold(ulong a, ulong b)
        {
            ulong high = Math.BigMul(a, b, out ulong low);
            return high ^ low;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsWhiteSpaceLike(int ch) => IsWhiteSpaceSingleLine(ch) || IsLineBreak(ch);

    public static bool IsWhiteSpaceSingleLine(int ch)
    {
        // Note: nextLine is in the Zs space, and should be considered to be a whitespace.
        // It is explicitly not a line-break as it isn't in the exact set specified by EcmaScript.
        switch (ch)
        {
            case ' ': // space
            case '\t': // tab
            case '\v': // verticalTab
            case '\f': // formFeed
            case 0x0085: // nextLine
            case 0x00A0: // nonBreakingSpace
            case 0x1680: // ogham
            case 0x2000: // enQuad
            case 0x2001: // emQuad
            case 0x2002: // enSpace
            case 0x2003: // emSpace
            case 0x2004: // threePerEmSpace
            case 0x2005: // fourPerEmSpace
            case 0x2006: // sixPerEmSpace
            case 0x2007: // figureSpace
            case 0x2008: // punctuationEmSpace
            case 0x2009: // thinSpace
            case 0x200A: // hairSpace
            case 0x200B: // zeroWidthSpace
            case 0x202F: // narrowNoBreakSpace
            case 0x205F: // mathematicalSpace
            case 0x3000: // ideographicSpace
            case 0xFEFF: // byteOrderMark
                return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLineBreak(int ch)
    {
        // ES5 7.3: only LF, CR, LS (U+2028) and PS (U+2029) are line terminators.
        return ch is '\n' or '\r' or 0x2028 or 0x2029;
    }

    public static bool ContainsLineBreak(string s)
    {
        // Line-break characters are all in the BMP, so a per-code-unit scan is equivalent to Go's IndexFunc.
        return s.AsSpan().IndexOfAny(LineBreaks) >= 0;
    }

    /// <summary>C#-only: the characters for which <see cref="IsLineBreak"/> is true.</summary>
    internal static readonly SearchValues<char> LineBreaks = SearchValues.Create("\n\r\u2028\u2029");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsDigit(int ch) => ch is >= '0' and <= '9';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsOctalDigit(int ch) => ch is >= '0' and <= '7';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsHexDigit(int ch) => ch is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsASCIILetter(int ch) => ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    public static string[] SplitLines(string text)
    {
        var lines = new List<string>(text.AsSpan().Count('\n') + 1); // preallocate
        int start = 0;
        int pos = 0;
        while (pos < text.Length)
        {
            switch (text[pos])
            {
                case '\r':
                    if (pos + 1 < text.Length && text[pos + 1] == '\n')
                    {
                        lines.Add(text[start..pos]);
                        pos += 2;
                        start = pos;
                        continue;
                    }
                    goto case '\n';
                case '\n':
                    lines.Add(text[start..pos]);
                    pos++;
                    start = pos;
                    continue;
            }
            pos++;
        }
        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }
        return lines.ToArray();
    }

    /// <summary>UTF16: the result counts UTF-16 units (Go: bytes); callers slice the same strings with it.</summary>
    public static int GuessIndentation(ReadOnlySpan<string> lines)
    {
        const int MAX_SMI_X86 = 0x3fff_ffff;
        int indentation = MAX_SMI_X86;
        foreach (string line in lines)
        {
            if (line.Length == 0)
            {
                continue;
            }
            int i = 0;
            while (i < line.Length && i < indentation)
            {
                int ch = CharUtil.CodePointAt(line, i, out int size);
                if (!IsWhiteSpaceLike(ch))
                {
                    break;
                }
                i += size;
            }
            if (i < indentation)
            {
                indentation = i;
            }
            if (indentation == 0)
            {
                return 0;
            }
        }
        if (indentation == MAX_SMI_X86)
        {
            return 0;
        }
        return indentation;
    }

    /// <summary>
    /// https://tc39.es/ecma262/multipage/global-object.html#sec-encodeuri-uri. Go percent-encodes every UTF-8 byte
    /// that is not in the unreserved/reserved set; we encode each code point's UTF-8 bytes. A lone surrogate is
    /// encoded as the WTF-8 sentinel bytes tsgo would hold for it (ED xx xx).
    /// </summary>
    public static string EncodeURI(string s)
    {
        var builder = new StringBuilder(s.Length);
        Span<byte> buf = stackalloc byte[4];
        for (int i = 0; i < s.Length;)
        {
            char c = s[i];
            if (c < 0x80)
            {
                if (!ShouldEscapeForEncodeURI((byte)c))
                {
                    builder.Append(c);
                }
                else
                {
                    AppendPercentByte(builder, (byte)c);
                }
                i++;
                continue;
            }
            int r = CharUtil.CodePointAt(s, i, out int size);
            i += size;
            int n = EncodeWtf8(r, buf);
            for (int k = 0; k < n; k++)
            {
                AppendPercentByte(builder, buf[k]);
            }
        }
        return builder.ToString();
    }

    private const string upperhex = "0123456789ABCDEF";

    private static void AppendPercentByte(StringBuilder builder, byte b)
    {
        builder.Append('%');
        builder.Append(upperhex[b >> 4]);
        builder.Append(upperhex[b & 0x0f]);
    }

    /// <summary>UTF-8 encoding, except lone surrogates are encoded as their 3-byte (WTF-8) form, like tsgo.</summary>
    internal static int EncodeWtf8(int r, Span<byte> buf)
    {
        if (r < 0x80)
        {
            buf[0] = (byte)r;
            return 1;
        }
        if (r < 0x800)
        {
            buf[0] = (byte)(0xC0 | (r >> 6));
            buf[1] = (byte)(0x80 | (r & 0x3F));
            return 2;
        }
        if (r < 0x10000)
        {
            buf[0] = (byte)(0xE0 | (r >> 12));
            buf[1] = (byte)(0x80 | ((r >> 6) & 0x3F));
            buf[2] = (byte)(0x80 | (r & 0x3F));
            return 3;
        }
        buf[0] = (byte)(0xF0 | (r >> 18));
        buf[1] = (byte)(0x80 | ((r >> 12) & 0x3F));
        buf[2] = (byte)(0x80 | ((r >> 6) & 0x3F));
        buf[3] = (byte)(0x80 | (r & 0x3F));
        return 4;
    }

    internal static bool ShouldEscapeForEncodeURI(byte b)
    {
        switch (b)
        {
            case >= (byte)'A' and <= (byte)'Z':
                return false;
            case >= (byte)'a' and <= (byte)'z':
                return false;
            case >= (byte)'0' and <= (byte)'9':
                return false;
        }

        switch ((char)b)
        {
            case ';' or '/' or '?' or ':' or '@' or '&' or '=' or '+' or '$' or ',' or '#' or '-' or '_' or '.' or '!' or '~' or '*' or '\'' or '(' or ')':
                return false;
            default:
                return true;
        }
    }

    /// <summary>
    /// UTF16: Go inspects the raw bytes for UTF-16BE/LE and UTF-8 byte order marks. Our text is already decoded,
    /// so the only possible mark is the single character U+FEFF.
    /// </summary>
    internal static int GetByteOrderMarkLength(string text)
    {
        return text.Length >= 1 && text[0] == '\uFEFF' ? 1 : 0;
    }

    public static string RemoveByteOrderMark(string text)
    {
        int length = GetByteOrderMarkLength(text);
        if (length > 0)
        {
            return text[length..];
        }
        return text;
    }

    /// <summary>UTF16: prepends U+FEFF (encoded as EF BB BF when the text is written as UTF-8).</summary>
    public static string AddUTF8ByteOrderMark(string text)
    {
        if (GetByteOrderMarkLength(text) == 0)
        {
            return "\uFEFF" + text;
        }
        return text;
    }

    public static string StripQuotes(string name)
    {
        if (name.Length < 2)
        {
            return name;
        }
        int firstChar = CharUtil.CodePointAt(name, 0, out _);
        int lastChar = CharUtil.CodePointBefore(name, name.Length, out _);
        if (firstChar == lastChar && (firstChar == '\'' || firstChar == '"' || firstChar == '`'))
        {
            return name[1..^1];
        }
        return name;
    }

    public static string UnquoteString(string str)
    {
        // strconv.Unquote is insufficient as that only handles a single character inside single quotes.
        string inner = StripQuotes(str);
        // In strada we do str.replace(/\\./g, s => s.substring(1)) - which is to say, replace all backslash-something
        // with just something. Go: regexp `\\.` (`.` matches any code point except '\n').
        int idx = inner.IndexOf('\\');
        if (idx < 0)
        {
            return inner;
        }
        var sb = new StringBuilder(inner.Length);
        sb.Append(inner, 0, idx);
        int i = idx;
        while (i < inner.Length)
        {
            char c = inner[i];
            if (c == '\\' && i + 1 < inner.Length && inner[i + 1] != '\n')
            {
                // Drop the backslash; the following code point is copied by the next iterations.
                i++;
                CharUtil.CodePointAt(inner, i, out int size);
                sb.Append(inner, i, size);
                i += size;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    public static string LowerFirstChar(string str)
    {
        int ch = CharUtil.CodePointAt(str, 0, out int size);
        if (size > 0)
        {
            return CharUtil.FromCodePoint(CharUtil.ToLower(ch)) + str[size..];
        }
        return str;
    }

    /// <summary>Truncates to at most <paramref name="maxLength"/> code points.</summary>
    public static string TruncateByRunes(string str, int maxLength)
    {
        // UTF16: Go compares the byte length first; a UTF-16 length below maxLength also implies fewer code points.
        if (str.Length < maxLength)
        {
            return str;
        }
        if (maxLength <= 0)
        {
            return "";
        }
        int runeCount = 0;
        for (int i = 0; i < str.Length;)
        {
            runeCount++;
            if (runeCount > maxLength)
            {
                return str[..i];
            }
            CharUtil.CodePointAt(str, i, out int size);
            i += size;
        }
        return str;
    }

    /// <summary>The boundary between the high and low halves of the UTF-16 surrogate range.</summary>
    public const int SurrogateLowStart = 0xDC00;

    public static bool IsHighSurrogate(int ch) => IsSurrogate(ch) && ch < SurrogateLowStart;

    public static bool IsLowSurrogate(int ch) => IsSurrogate(ch) && ch >= SurrogateLowStart;

    /// <summary>Go: <c>utf16.IsSurrogate</c>.</summary>
    public static bool IsSurrogate(int ch) => ch is >= 0xD800 and < 0xE000;

    /// <summary>Go: <c>utf16.DecodeRune</c> (returns U+FFFD for an invalid pair).</summary>
    public static int SurrogatePairToCodePoint(int high, int low)
    {
        if (high is >= 0xD800 and < 0xDC00 && low is >= 0xDC00 and < 0xE000)
        {
            return ((high - 0xD800) << 10 | (low - 0xDC00)) + 0x10000;
        }
        return CharUtil.RuneError;
    }

    /// <summary>Go: <c>utf16.EncodeRune</c> (returns U+FFFD, U+FFFD for code points that need no pair).</summary>
    public static (int high, int low) CodePointToSurrogatePair(int ch)
    {
        if (ch < 0x10000 || ch > CharUtil.MaxRune)
        {
            return (CharUtil.RuneError, CharUtil.RuneError);
        }
        ch -= 0x10000;
        return (0xD800 + ((ch >> 10) & 0x3FF), 0xDC00 + (ch & 0x3FF));
    }

    /// <summary>
    /// Go stores a lone surrogate as a WTF-8 sentinel; UTF-16 strings hold it natively, so this is plain
    /// <c>string(ch)</c> that keeps lone surrogates.
    /// </summary>
    public static string EncodeJSStringRune(int ch) => CharUtil.FromCodePoint(ch);

    /// <summary>Go decodes the WTF-8 sentinel; for UTF-16 this is <see cref="CharUtil.CodePointAt(string, int, out int)"/>.</summary>
    public static (int ch, int size) DecodeJSStringRune(string s, int pos = 0)
    {
        int ch = CharUtil.CodePointAt(s, pos, out int size);
        return (ch, size);
    }

    /// <summary>
    /// Go merges adjacent high+low surrogate sentinels produced by concatenation. In UTF-16, concatenating a lone
    /// high and a lone low surrogate already forms the pair, so this is the identity.
    /// </summary>
    public static string CombineSurrogatePairs(string s) => s;
}

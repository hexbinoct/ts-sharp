// C#-only: conversions between our strings and the bytes Go holds for the same text (no Go counterpart: its strings are
// these bytes).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Unicode;

namespace TsSharp.Core;

public static partial class StringUtil
{
    /// <summary>The most bytes a string of a length can take.</summary>
    internal static int MaxWtf8Length(int length) => checked(length * 3);

    /// <summary>
    /// UTF-8, but half a surrogate pair is written as three bytes of its own (WTF-8), as in Go's strings. Returns the
    /// number of bytes; <paramref name="to"/> must have room for them.
    /// </summary>
    internal static int EncodeWtf8(ReadOnlySpan<char> text, Span<byte> to)
    {
        int length = 0;
        while (true)
        {
            OperationStatus status = Utf8.FromUtf16(text, to[length..], out int read, out int written, replaceInvalidSequences: false);
            length += written;
            if (status == OperationStatus.Done)
            {
                return length;
            }
            Debug.Assert(status is OperationStatus.InvalidData or OperationStatus.NeedMoreData);
            length += EncodeWtf8(text[read], to[length..]);
            text = text[(read + 1)..];
        }
    }

    internal static int Wtf8Length(ReadOnlySpan<char> text)
    {
        // Half a pair counts as three bytes here as well: the length of U+FFFD, which replaces it.
        return Encoding.UTF8.GetByteCount(text);
    }

    /// <summary>The inverse of <see cref="EncodeWtf8(ReadOnlySpan{char}, Span{byte})"/>; anything else that is not UTF-8 becomes U+FFFD.</summary>
    internal static string DecodeWtf8(ReadOnlySpan<byte> bytes)
    {
        const byte surrogateLead = 0xED;
        if (bytes.IndexOf(surrogateLead) < 0)
        {
            return Encoding.UTF8.GetString(bytes);
        }
        var result = new StringBuilder(bytes.Length);
        while (true)
        {
            int length = 0;
            // U+D000 to U+D7FF have the same first byte, but a second one below 0xA0.
            while (true)
            {
                int next = bytes[length..].IndexOf(surrogateLead);
                if (next < 0)
                {
                    result.Append(Encoding.UTF8.GetString(bytes));
                    return result.ToString();
                }
                length += next;
                if (length + 2 < bytes.Length && bytes[length + 1] is >= 0xA0 and <= 0xBF && bytes[length + 2] is >= 0x80 and <= 0xBF)
                {
                    break;
                }
                length++;
            }
            result.Append(Encoding.UTF8.GetString(bytes[..length]));
            result.Append((char)(0xD000 | ((bytes[length + 1] & 0x3F) << 6) | (bytes[length + 2] & 0x3F)));
            bytes = bytes[(length + 3)..];
        }
    }
}

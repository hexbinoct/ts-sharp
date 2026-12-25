// C#-only performance primitive (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using TsSharp.Ast;

namespace TsSharp.Scanning;

/// <summary>
/// The identifiers and keywords of up to <see cref="MaxLength"/> ASCII characters in the file that is scanned: almost all of them.
/// The characters, one byte each, are the key: 16 bytes in two registers, which are loaded, classified, hashed and compared
/// without a loop, and without reading the string of the entry. So one probe finds the end of an identifier, whether it is a
/// keyword, and its string.
/// </summary>
internal sealed class IdentifierTable
{
    internal const int MaxLength = 15;

    private struct Entry
    {
        internal ulong low, high; // the characters, then zeros
        internal string text; // null: free
        internal Kind token;
    }

    // Open addressing in the first _size entries. The array is as large as the largest file so far has needed, and only the part
    // that is used is cleared: most files are small.
    private Entry[] _entries = [];
    private int _size; // a power of two
    private int _count;

    /// <summary>Forgets all identifiers, and prepares for a text of this length.</summary>
    internal void Reset(int textLength)
    {
        Array.Clear(_entries, 0, _size);
        // The compiler's files have one distinct name in 50 to 200 characters.
        _size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(textLength / 64, 256, 1 << 15));
        if (_entries.Length < _size)
        {
            _entries = new Entry[_size];
        }
        AddKeywords();
    }

    internal void Clear()
    {
        Array.Clear(_entries, 0, _size);
        _size = _count = 0;
    }

    private void AddKeywords()
    {
        _count = 0;
        Span<char> chars = stackalloc char[16];
        foreach (var (text, kind) in ScannerUtil.s_textToKeywordEntries)
        {
            chars.Clear();
            text.CopyTo(chars);
            Match(chars, out var low, out var high);
            Find(low, high, out var slot);
            Add(slot, low, high, text, kind);
        }
    }

    /// <summary>
    /// The length of the run of ASCII letters, digits, _ and $ at the start of <paramref name="text"/> (at least 16 characters),
    /// and its bytes; 16 if it does not end before that.
    /// </summary>
    internal static int Match(ReadOnlySpan<char> text, out ulong low, out ulong high)
    {
        var units = MemoryMarshal.Cast<char, ushort>(text);
        // Saturated: a character above 0xFF becomes 0xFF, which is not part of an identifier.
        var bytes = Vector128.NarrowWithSaturation(Vector128.Create(units[..8]), Vector128.Create(units.Slice(8, 8)));
        var letters = Vector128.LessThanOrEqual((bytes | Vector128.Create((byte)0x20)) - Vector128.Create((byte)'a'), Vector128.Create((byte)25));
        var digits = Vector128.LessThanOrEqual(bytes - Vector128.Create((byte)'0'), Vector128.Create((byte)9));
        var others = Vector128.Equals(bytes, Vector128.Create((byte)'_')) | Vector128.Equals(bytes, Vector128.Create((byte)'$'));
        var length = BitOperations.TrailingZeroCount(~(letters | digits | others).ExtractMostSignificantBits() | 1u << 16);
        bytes &= Vector128.LessThan(Vector128<byte>.Indices, Vector128.Create((byte)length));
        low = bytes.AsUInt64()[0];
        high = bytes.AsUInt64()[1];
        return length;
    }

    /// <summary>The string and the token of the identifier with these bytes. If the string is null, it belongs into the slot.</summary>
    internal (string text, Kind token) Find(ulong low, ulong high, out int slot)
    {
        var entries = _entries.AsSpan(0, _size);
        for (slot = Hash(low, high) & (entries.Length - 1); ; slot = (slot + 1) & (entries.Length - 1))
        {
            ref var entry = ref entries[slot];
            if (entry.low == low && entry.high == high && entry.text != null)
            {
                return (entry.text, entry.token);
            }
            if (entry.text == null)
            {
                return default;
            }
        }
    }

    internal void Add(int slot, ulong low, ulong high, string text, Kind token)
    {
        _entries[slot] = new Entry { low = low, high = high, text = text, token = token };
        _count++;
        if (_count * 2 > _size)
        {
            Grow();
        }
    }

    private void Grow()
    {
        var old = _entries.AsSpan(0, _size).ToArray();
        _size *= 2;
        if (_entries.Length < _size)
        {
            _entries = new Entry[_size];
        }
        else
        {
            Array.Clear(_entries, 0, _size);
        }
        foreach (ref var entry in old.AsSpan())
        {
            if (entry.text != null)
            {
                Find(entry.low, entry.high, out var slot);
                _entries[slot] = entry;
            }
        }
    }

    private static int Hash(ulong low, ulong high)
    {
        var product = Math.BigMul(low ^ 0x9E3779B97F4A7C15, high ^ 0xE7037ED1A0B428DB, out var lowProduct);
        product ^= lowProduct;
        return (int)(product ^ product >> 32);
    }
}

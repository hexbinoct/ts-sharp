// C#-only: a growing buffer from the array pool, with the MessagePack of TypeScript v7.1.2:
// tsc/internal/api/encoder/encoder.go (msgpackWrite*).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using TsSharp.Core;

namespace TsSharp.Api;

/// <summary>Bytes written one after the other. Return the buffer with <see cref="Free"/>.</summary>
internal struct ByteBuffer
{
    private byte[] _bytes;

    public int Length { get; private set; }

    public readonly Span<byte> Written => _bytes.AsSpan(0, Length);

    public void Free()
    {
        if (_bytes != null)
        {
            BufferPool<byte>.Return(_bytes);
        }
        this = default;
    }

    /// <summary>Room for <paramref name="size"/> bytes; <see cref="Advance"/> says how many were used.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<byte> Reserve(int size)
    {
        if (_bytes == null || _bytes.Length - Length < size)
        {
            Grow(size);
        }
        return _bytes.AsSpan(Length);
    }

    public void Advance(int count) => Length += count;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int size)
    {
        byte[] bytes = BufferPool<byte>.Rent((int)Math.Min(Array.MaxLength, Math.Max(256, Math.Max(Length * 2L, (long)Length + size))));
        Written.CopyTo(bytes);
        if (_bytes != null)
        {
            BufferPool<byte>.Return(_bytes);
        }
        _bytes = bytes;
    }

    public void Byte(byte value)
    {
        Reserve(1)[0] = value;
        Length++;
    }

    public void Bytes(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(Reserve(bytes.Length));
        Length += bytes.Length;
    }

    public void UInt32(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(Reserve(4), value);
        Length += 4;
    }

    /// <summary>A string as Go holds it, see <see cref="StringUtil.EncodeWtf8(ReadOnlySpan{char}, Span{byte})"/>. Returns its length.</summary>
    public int Text(ReadOnlySpan<char> text)
    {
        int length = StringUtil.EncodeWtf8(text, Reserve(StringUtil.MaxWtf8Length(text.Length)));
        Length += length;
        return length;
    }

    // ---- MessagePack --------------------------------------------------------------------------------------------

    /// <summary>A lead byte and a big-endian number of the size it stands for.</summary>
    private void Lead(byte lead, uint value, int size)
    {
        Span<byte> to = Reserve(5);
        to[0] = lead;
        BinaryPrimitives.WriteUInt32BigEndian(to[1..], value << (32 - (size * 8)));
        Length += size + 1;
    }

    public void PackArray(int length)
    {
        if (length <= 0x0f)
        {
            Byte((byte)(0x90 | length));
        }
        else if (length <= 0xffff)
        {
            Lead(0xdc, (uint)length, 2);
        }
        else
        {
            Lead(0xdd, (uint)length, 4);
        }
    }

    public void PackUInt(uint value)
    {
        if (value <= 0x7f)
        {
            Byte((byte)value);
        }
        else if (value <= 0xff)
        {
            Lead(0xcc, value, 1);
        }
        else if (value <= 0xffff)
        {
            Lead(0xcd, value, 2);
        }
        else
        {
            Lead(0xce, value, 4);
        }
    }

    public void PackString(string text)
    {
        int length = StringUtil.Wtf8Length(text);
        if (length <= 0x1f)
        {
            Byte((byte)(0xa0 | length));
        }
        else if (length <= 0xff)
        {
            Lead(0xd9, (uint)length, 1);
        }
        else if (length <= 0xffff)
        {
            Lead(0xda, (uint)length, 2);
        }
        else
        {
            Lead(0xdb, (uint)length, 4);
        }
        Text(text);
    }

    public void PackBool(bool value) => Byte(value ? (byte)0xc3 : (byte)0xc2);
}

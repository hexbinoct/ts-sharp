// Ported from github.com/zeebo/xxh3 v1.1.0 (hash128.go, utils.go, consts.go, accum_generic.go: Hash128 /
// HashString128 with the default secret; the scalar accumulator loops are rolled up). tsgo uses it for its
// 128-bit cache keys (checker.CacheHashKey).
// Copyright (c) 2019, Jeff Wendling. BSD 2-Clause License.
using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace TsSharp.Core;

/// <summary>Go: <c>xxh3.Uint128</c>.</summary>
public readonly record struct Uint128(ulong Hi, ulong Lo);

/// <summary>XXH3 128-bit hash (seed 0, default secret), bit-identical to zeebo/xxh3's Hash128.</summary>
public static class Xxh3
{
    private const int stripe = 64;
    private const int block = 1024;

    private const ulong prime32_1 = 2654435761;
    private const ulong prime32_2 = 2246822519;
    private const ulong prime32_3 = 3266489917;

    private const ulong prime64_1 = 11400714785074694791;
    private const ulong prime64_2 = 14029467366897019727;
    private const ulong prime64_3 = 1609587929392839161;
    private const ulong prime64_4 = 9650029242287828579;
    private const ulong prime64_5 = 2870177450012600261;

    private static ReadOnlySpan<byte> key =>
    [
        0xb8, 0xfe, 0x6c, 0x39, 0x23, 0xa4, 0x4b, 0xbe, 0x7c, 0x01, 0x81, 0x2c, 0xf7, 0x21, 0xad, 0x1c,
        0xde, 0xd4, 0x6d, 0xe9, 0x83, 0x90, 0x97, 0xdb, 0x72, 0x40, 0xa4, 0xa4, 0xb7, 0xb3, 0x67, 0x1f,
        0xcb, 0x79, 0xe6, 0x4e, 0xcc, 0xc0, 0xe5, 0x78, 0x82, 0x5a, 0xd0, 0x7d, 0xcc, 0xff, 0x72, 0x21,
        0xb8, 0x08, 0x46, 0x74, 0xf7, 0x43, 0x24, 0x8e, 0xe0, 0x35, 0x90, 0xe6, 0x81, 0x3a, 0x26, 0x4c,
        0x3c, 0x28, 0x52, 0xbb, 0x91, 0xc3, 0x00, 0xcb, 0x88, 0xd0, 0x65, 0x8b, 0x1b, 0x53, 0x2e, 0xa3,
        0x71, 0x64, 0x48, 0x97, 0xa2, 0x0d, 0xf9, 0x4e, 0x38, 0x19, 0xef, 0x46, 0xa9, 0xde, 0xac, 0xd8,
        0xa8, 0xfa, 0x76, 0x3f, 0xe3, 0x9c, 0x34, 0x3f, 0xf9, 0xdc, 0xbb, 0xc7, 0xc7, 0x0b, 0x4f, 0x1d,
        0x8a, 0x51, 0xe0, 0x4b, 0xcd, 0xb4, 0x59, 0x31, 0xc8, 0x9f, 0x7e, 0xc9, 0xd9, 0x78, 0x73, 0x64,
        0xea, 0xc5, 0xac, 0x83, 0x34, 0xd3, 0xeb, 0xc3, 0xc5, 0x81, 0xa0, 0xff, 0xfa, 0x13, 0x63, 0xeb,
        0x17, 0x0d, 0xdd, 0x51, 0xb7, 0xf0, 0xda, 0x49, 0xd3, 0x16, 0x55, 0x26, 0x29, 0xd4, 0x68, 0x9e,
        0x2b, 0x16, 0xbe, 0x58, 0x7d, 0x47, 0xa1, 0xfc, 0x8f, 0xf8, 0xb8, 0xd1, 0x7a, 0xd0, 0x31, 0xce,
        0x45, 0xcb, 0x3a, 0x8f, 0x95, 0x16, 0x04, 0x28, 0xaf, 0xd7, 0xfb, 0xca, 0xbb, 0x4b, 0x40, 0x7e,
    ];

    private static ulong K(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(key[offset..]);

    private static ulong U64(ReadOnlySpan<byte> p, int o) => BinaryPrimitives.ReadUInt64LittleEndian(p[o..]);

    private static uint U32(ReadOnlySpan<byte> p, int o) => BinaryPrimitives.ReadUInt32LittleEndian(p[o..]);

    private static ulong Mul64(ulong x, ulong y, out ulong lo) => Math.BigMul(x, y, out lo);

    private static ulong MulFold64(ulong x, ulong y)
    {
        var hi = Math.BigMul(x, y, out var lo);
        return hi ^ lo;
    }

    private static ulong Xxh64AvalancheSmall(ulong x)
    {
        x *= prime64_2;
        x ^= x >> 29;
        x *= prime64_3;
        x ^= x >> 32;
        return x;
    }

    private static ulong Xxh3Avalanche(ulong x)
    {
        x ^= x >> 37;
        x *= 0x165667919e3779f9;
        x ^= x >> 32;
        return x;
    }

    private static ulong XxhAvalancheSmall(ulong x)
    {
        x ^= x >> 33;
        x *= prime64_2;
        x ^= x >> 29;
        x *= prime64_3;
        x ^= x >> 32;
        return x;
    }

    private static ulong Rrmxmx(ulong h64, ulong len)
    {
        h64 ^= BitOperations.RotateLeft(h64, 49) ^ BitOperations.RotateLeft(h64, 24);
        h64 *= 0x9fb21c651e98df25;
        h64 ^= (h64 >> 35) + len;
        h64 *= 0x9fb21c651e98df25;
        h64 ^= h64 >> 28;
        return h64;
    }

    /// <summary>
    /// Go: <c>xxh3.Hash(b)</c> (hash64.go) — the 64-bit XXH3 hash. zeebo's streaming <c>Hasher.Sum64</c> yields the same
    /// value for the concatenated input.
    /// </summary>
    public static ulong Hash64(ReadOnlySpan<byte> p)
    {
        int l = p.Length;
        ulong acc;
        if (l <= 16)
        {
            if (l > 8)
            {
                ulong inputlo = U64(p, 0) ^ (K(24) ^ K(32));
                ulong inputhi = U64(p, l - 8) ^ (K(40) ^ K(48));
                ulong folded = MulFold64(inputlo, inputhi);
                return Xxh3Avalanche((ulong)l + BinaryPrimitives.ReverseEndianness(inputlo) + inputhi + folded);
            }
            if (l > 3)
            {
                ulong input1 = U32(p, 0);
                ulong input2 = U32(p, l - 4);
                ulong input64 = input2 + (input1 << 32);
                ulong keyed = input64 ^ (K(8) ^ K(16));
                return Rrmxmx(keyed, (ulong)l);
            }
            if (l == 3)
            {
                ulong c12 = BinaryPrimitives.ReadUInt16LittleEndian(p);
                ulong c3 = p[2];
                acc = (c12 << 16) + c3 + (3 << 8);
            }
            else if (l > 1)
            {
                ulong c12 = BinaryPrimitives.ReadUInt16LittleEndian(p);
                acc = c12 * ((1 << 24) + 1) >> 8;
                acc += 2 << 8;
            }
            else if (l == 1)
            {
                ulong c1 = p[0];
                acc = c1 * ((1 << 24) + (1 << 16) + 1) + (1 << 8);
            }
            else
            {
                return 0x2d06800538d394c2; // xxh_avalanche(key64_056 ^ key64_064)
            }
            acc ^= (ulong)(BinaryPrimitives.ReadUInt32LittleEndian(key) ^ BinaryPrimitives.ReadUInt32LittleEndian(key[4..]));
            return XxhAvalancheSmall(acc);
        }
        if (l <= 128)
        {
            acc = (ulong)l * prime64_1;
            if (l > 32)
            {
                if (l > 64)
                {
                    if (l > 96)
                    {
                        acc += MulFold64(U64(p, 6 * 8) ^ K(96), U64(p, 7 * 8) ^ K(104));
                        acc += MulFold64(U64(p, l - 8 * 8) ^ K(112), U64(p, l - 7 * 8) ^ K(120));
                    }
                    acc += MulFold64(U64(p, 4 * 8) ^ K(64), U64(p, 5 * 8) ^ K(72));
                    acc += MulFold64(U64(p, l - 6 * 8) ^ K(80), U64(p, l - 5 * 8) ^ K(88));
                }
                acc += MulFold64(U64(p, 2 * 8) ^ K(32), U64(p, 3 * 8) ^ K(40));
                acc += MulFold64(U64(p, l - 4 * 8) ^ K(48), U64(p, l - 3 * 8) ^ K(56));
            }
            acc += MulFold64(U64(p, 0) ^ K(0), U64(p, 8) ^ K(8));
            acc += MulFold64(U64(p, l - 2 * 8) ^ K(16), U64(p, l - 8) ^ K(24));
            return Xxh3Avalanche(acc);
        }
        if (l <= 240)
        {
            acc = (ulong)l * prime64_1;
            for (int i = 0; i < 8; i++)
            {
                acc += MulFold64(U64(p, i * 16) ^ K(i * 16), U64(p, i * 16 + 8) ^ K(i * 16 + 8));
            }
            acc = Xxh3Avalanche(acc);
            int top = l & ~15;
            for (int i = 8 * 16; i < top; i += 16)
            {
                acc += MulFold64(U64(p, i) ^ K(i - 125), U64(p, i + 8) ^ K(i - 117));
            }
            acc += MulFold64(U64(p, l - 16) ^ K(119), U64(p, l - 8) ^ K(127));
            return Xxh3Avalanche(acc);
        }
        acc = (ulong)l * prime64_1;
        Span<ulong> accs = [prime32_3, prime64_1, prime64_2, prime64_3, prime64_4, prime32_2, prime64_5, prime32_1];
        AccumScalar(accs, p);
        acc += MulFold64(accs[0] ^ K(11), accs[1] ^ K(19));
        acc += MulFold64(accs[2] ^ K(27), accs[3] ^ K(35));
        acc += MulFold64(accs[4] ^ K(43), accs[5] ^ K(51));
        acc += MulFold64(accs[6] ^ K(59), accs[7] ^ K(67));
        return Xxh3Avalanche(acc);
    }

    /// <summary>Go: <c>xxh3.HashString128(s)</c> — hashes the UTF-8 bytes of <paramref name="s"/>.</summary>
    public static Uint128 HashString128(ReadOnlySpan<char> s)
    {
        var max = System.Text.Encoding.UTF8.GetMaxByteCount(s.Length);
        if (max <= 256)
        {
            Span<byte> buffer = stackalloc byte[256];
            var n = System.Text.Encoding.UTF8.GetBytes(s, buffer);
            return Hash128(buffer[..n]);
        }
        if (max > BufferPool<byte>.MaxPooledLength)
        {
            // File texts (incremental versions). Go hashes the string's bytes in place; encoding a whole file into one
            // buffer would mean a file-sized allocation per hash (or a file-sized array kept in the shared pool), so
            // the UTF-8 bytes are hashed as they are encoded, in chunks (docs/BENCHMARKS.md, "Lane 24E").
            return hashString128Chunked(s, charsPerChunk: 8192);
        }
        byte[] rented = BufferPool.RentUtf8(s, out var length);
        try
        {
            return Hash128(rented.AsSpan(0, length));
        }
        finally
        {
            BufferPool<byte>.Return(rented);
        }
    }

    /// <summary>
    /// <see cref="Hash128"/> of the UTF-8 bytes of <paramref name="s"/> (lone surrogates as U+FFFD, as
    /// <c>Encoding.UTF8</c> encodes them), encoding <paramref name="charsPerChunk"/> chars at a time. The input must
    /// encode to more than 240 bytes (the long-input path), which any string over 240 chars does.
    /// </summary>
    internal static Uint128 hashString128Chunked(ReadOnlySpan<char> s, int charsPerChunk)
    {
        TsSharp.Core.Debug.Assert(s.Length > 240);
        // buf[0..stripe) holds the 64 bytes before the pending ones (the last stripe of a short tail reaches back into
        // them); pending bytes start at buf[stripe]. Blocks are consumed only while more than a block is pending, as in
        // AccumScalar, so the final 1..1024 bytes go through the same tail step.
        byte[] buf = BufferPool<byte>.Rent(stripe + block + 3 * charsPerChunk + 3);
        try
        {
            Span<ulong> accs = [prime32_3, prime64_1, prime64_2, prime64_3, prime64_4, prime32_2, prime64_5, prime32_1];
            ReadOnlySpan<char> rest = s;
            int pending = 0;
            long total = 0;
            while (true)
            {
                bool last = rest.Length <= charsPerChunk;
                var chunk = last ? rest : rest[..charsPerChunk];
                var status = System.Text.Unicode.Utf8.FromUtf16(chunk, buf.AsSpan(stripe + pending), out int read, out int written,
                    replaceInvalidSequences: true, isFinalBlock: last);
                TsSharp.Core.Debug.Assert(status == System.Buffers.OperationStatus.Done || status == System.Buffers.OperationStatus.NeedMoreData && !last);
                rest = rest[read..];
                pending += written;
                total += written;
                int po = stripe;
                while (pending > block)
                {
                    accumBlock(accs, buf, po);
                    po += block;
                    pending -= block;
                }
                if (po != stripe)
                {
                    buf.AsSpan(po - stripe, stripe + pending).CopyTo(buf);
                }
                if (rest.IsEmpty)
                {
                    break;
                }
            }
            accumTail(accs, buf, stripe, pending);
            var l = (ulong)total;
            ulong lo = l * prime64_1;
            ulong hi = ~(l * prime64_2);
            for (var i = 0; i < 4; i++)
            {
                lo += MulFold64(accs[2 * i] ^ K(11 + 16 * i), accs[2 * i + 1] ^ K(19 + 16 * i));
                hi += MulFold64(accs[2 * i] ^ K(117 + 16 * i), accs[2 * i + 1] ^ K(125 + 16 * i));
            }
            return new Uint128(Xxh3Avalanche(hi), Xxh3Avalanche(lo));
        }
        finally
        {
            BufferPool<byte>.Return(buf);
        }
    }

    /// <summary>Go: <c>xxh3.Hash128(b)</c>.</summary>
    public static Uint128 Hash128(ReadOnlySpan<byte> p)
    {
        var l = p.Length;
        ulong hi, lo;
        if (l <= 16)
        {
            if (l > 8)
            {
                const ulong bitflipl = 0x78e5c0cc4ee679cb ^ 0x2172ffcc7dd05a82; // key64_032 ^ key64_040
                const ulong bitfliph = 0x8e2443f7744608b8 ^ 0x4c263a81e69035e0; // key64_048 ^ key64_056
                var input_lo = U64(p, 0);
                var input_hi = U64(p, l - 8);
                var m128_h = Mul64(input_lo ^ input_hi ^ bitflipl, prime64_1, out var m128_l);
                m128_l += (ulong)(l - 1) << 54;
                input_hi ^= bitfliph;
                m128_h += input_hi + (ulong)(uint)input_hi * (prime32_2 - 1);
                m128_l ^= BinaryPrimitives.ReverseEndianness(m128_h);
                hi = Mul64(m128_l, prime64_2, out lo);
                hi += m128_h * prime64_2;
                return new Uint128(Xxh3Avalanche(hi), Xxh3Avalanche(lo));
            }
            if (l > 3)
            {
                const ulong bitflip = 0xdb979083e96dd4de ^ 0x1f67b3b7a4a44072; // key64_016 ^ key64_024
                var input_lo = U32(p, 0);
                var input_hi = U32(p, l - 4);
                var input_64 = input_lo + ((ulong)input_hi << 32);
                var keyed = input_64 ^ bitflip;
                hi = Mul64(keyed, prime64_1 + ((ulong)l << 2), out lo);
                hi += lo << 1;
                lo ^= hi >> 3;
                lo ^= lo >> 35;
                lo *= 0x9fb21c651e98df25;
                lo ^= lo >> 28;
                hi = Xxh3Avalanche(hi);
                return new Uint128(hi, lo);
            }
            if (l == 3)
            {
                ulong c12 = (ulong)(p[0] | p[1] << 8);
                ulong c3 = p[2];
                lo = (c12 << 16) + c3 + (3 << 8);
            }
            else if (l > 1)
            {
                ulong c12 = (ulong)(p[0] | p[1] << 8);
                lo = (c12 * ((1 << 24) + 1) >> 8) + (2 << 8);
            }
            else if (l == 1)
            {
                ulong c1 = p[0];
                lo = c1 * ((1 << 24) + (1 << 16) + 1) + (1 << 8);
            }
            else
            {
                return new Uint128(0x99aa06d3014798d8, 0x6001c324468d497f);
            }
            hi = BitOperations.RotateLeft(BinaryPrimitives.ReverseEndianness((uint)lo), 13);
            lo ^= 0xbe4ba423u ^ 0x396cfeb8u; // key32_000 ^ key32_004
            hi ^= 0x1cad21f7u ^ 0x2c81017cu; // key32_008 ^ key32_012
            return new Uint128(Xxh64AvalancheSmall(hi), Xxh64AvalancheSmall(lo));
        }

        if (l <= 128)
        {
            lo = (ulong)l * prime64_1;
            hi = 0;
            if (l > 32)
            {
                if (l > 64)
                {
                    if (l > 96)
                    {
                        Mix32(p, ref hi, ref lo, 6 * 8, l - 8 * 8, 96);
                    }
                    Mix32(p, ref hi, ref lo, 4 * 8, l - 6 * 8, 64);
                }
                Mix32(p, ref hi, ref lo, 2 * 8, l - 4 * 8, 32);
            }
            Mix32(p, ref hi, ref lo, 0, l - 2 * 8, 0);
            return Finish(hi, lo, l);
        }

        if (l <= 240)
        {
            lo = (ulong)l * prime64_1;
            hi = 0;
            for (var i = 0; i < 4; i++)
            {
                var o = 32 * i;
                ulong i0 = U64(p, o), i1 = U64(p, o + 8), i2 = U64(p, o + 16), i3 = U64(p, o + 24);
                hi += MulFold64(i2 ^ K(o + 16), i3 ^ K(o + 24));
                hi ^= i0 + i1;
                lo += MulFold64(i0 ^ K(o), i1 ^ K(o + 8));
                lo ^= i2 + i3;
            }
            hi = Xxh3Avalanche(hi);
            lo = Xxh3Avalanche(lo);
            var top = l & ~31;
            for (var i = 4 * 32; i < top; i += 32)
            {
                ulong i0 = U64(p, i), i1 = U64(p, i + 8), i2 = U64(p, i + 16), i3 = U64(p, i + 24);
                ulong k0 = K(i - 125), k1 = K(i - 117), k2 = K(i - 109), k3 = K(i - 101);
                hi += MulFold64(i2 ^ k2, i3 ^ k3);
                hi ^= i0 + i1;
                lo += MulFold64(i0 ^ k0, i1 ^ k1);
                lo ^= i2 + i3;
            }
            {
                ulong i0 = U64(p, l - 32), i1 = U64(p, l - 24), i2 = U64(p, l - 16), i3 = U64(p, l - 8);
                hi += MulFold64(i0 ^ K(119), i1 ^ K(127));
                hi ^= i2 + i3;
                lo += MulFold64(i2 ^ K(103), i3 ^ K(111));
                lo ^= i0 + i1;
            }
            return Finish(hi, lo, l);
        }

        lo = (ulong)l * prime64_1;
        hi = ~((ulong)l * prime64_2);
        Span<ulong> accs = [prime32_3, prime64_1, prime64_2, prime64_3, prime64_4, prime32_2, prime64_5, prime32_1];
        AccumScalar(accs, p);
        for (var i = 0; i < 4; i++)
        {
            lo += MulFold64(accs[2 * i] ^ K(11 + 16 * i), accs[2 * i + 1] ^ K(19 + 16 * i));
            hi += MulFold64(accs[2 * i] ^ K(117 + 16 * i), accs[2 * i + 1] ^ K(125 + 16 * i));
        }
        return new Uint128(Xxh3Avalanche(hi), Xxh3Avalanche(lo));
    }

    // One step of the 17-128 byte mix: bytes [front, front+16) and [back, back+16) with key offset keyOff.
    private static void Mix32(ReadOnlySpan<byte> p, ref ulong hi, ref ulong lo, int front, int back, int keyOff)
    {
        ulong inA = U64(p, back), inB = U64(p, back + 8);
        ulong iA = U64(p, front), iB = U64(p, front + 8);
        hi += MulFold64(inA ^ K(keyOff + 16), inB ^ K(keyOff + 24));
        hi ^= iA + iB;
        lo += MulFold64(iA ^ K(keyOff), iB ^ K(keyOff + 8));
        lo ^= inA + inB;
    }

    private static Uint128 Finish(ulong hi, ulong lo, int l)
    {
        var newHi = lo * prime64_1 + hi * prime64_4 + (ulong)l * prime64_2;
        var newLo = hi + lo;
        return new Uint128(unchecked(0 - Xxh3Avalanche(newHi)), Xxh3Avalanche(newLo));
    }

    private static void AccumStripe(Span<ulong> accs, ReadOnlySpan<byte> p, int po, int ko)
    {
        for (var j = 0; j < 8; j++)
        {
            var dv = U64(p, po + 8 * j);
            var dk = dv ^ K(ko + 8 * j);
            accs[j ^ 1] += dv;
            accs[j] += (ulong)(uint)dk * (dk >> 32);
        }
    }

    private static void AccumScalar(Span<ulong> accs, ReadOnlySpan<byte> p)
    {
        var l = p.Length;
        var po = 0;
        while (l > block)
        {
            accumBlock(accs, p, po);
            po += block;
            l -= block;
        }
        if (l > 0)
        {
            accumTail(accs, p, po, l);
        }
    }

    // A full block of 16 stripes at po, then the accumulator scramble.
    private static void accumBlock(Span<ulong> accs, ReadOnlySpan<byte> p, int po)
    {
        for (var i = 0; i < 16; i++)
        {
            AccumStripe(accs, p, po + stripe * i, 8 * i);
        }
        // scramble accs
        for (var j = 0; j < 8; j++)
        {
            accs[j] ^= accs[j] >> 47;
            accs[j] ^= K(128 + 8 * j);
            accs[j] *= prime32_1;
        }
    }

    // The last 1..1024 bytes [po, po+l): their full stripes but the last, then the final 64 bytes of the input (which
    // may start before po).
    private static void accumTail(Span<ulong> accs, ReadOnlySpan<byte> p, int po, int l)
    {
        var t = (l - 1) / stripe;
        for (var i = 0; i < t; i++)
        {
            AccumStripe(accs, p, po + stripe * i, 8 * i);
        }
        // last stripe: the final 64 bytes of the input
        AccumStripe(accs, p, po + l - stripe, 121);
    }
}

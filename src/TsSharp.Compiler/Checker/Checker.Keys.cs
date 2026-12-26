// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 17903-18188: CacheHashKey, keyBuilder and the
// cache key functions)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Checking;

/// <summary>Go: <c>type CacheHashKey xxh3.Uint128</c>.</summary>
public readonly record struct CacheHashKey(ulong Hi, ulong Lo)
{
    public static explicit operator CacheHashKey(Uint128 u) => new(u.Hi, u.Lo);

    public bool IsZero() => Hi == 0 && Lo == 0;

    // Hand-written instead of the record's EqualityComparer<ulong>-based members (a multiply-and-add over both
    // halves): the keys are xxh3 hashes or packed ids, so folding the halves is already a good hash code.
    public bool Equals(CacheHashKey other) => Lo == other.Lo && Hi == other.Hi;

    public override int GetHashCode() => (Lo ^ Hi).GetHashCode();
}

[InlineArray(8)]
internal struct typeInlineBuffer8
{
    private Type _element0;
}

/// <summary>
/// Go: <c>keyBuilder</c> — a value type (callers use a local `var b keyBuilder`); a Go <c>*keyBuilder</c> parameter is
/// a <c>ref keyBuilder</c>.
/// </summary>
/// <remarks>
/// Go writes the key into a buffer and hashes that with xxh3 in the end. A key is a few type ids most of the time, and
/// nothing outside of the checker ever sees the hash, so here there is no buffer: each write goes into the hash at once.
/// The hash is two independent chains of 64 bits. A step multiplies to 128 bits and folds the halves, as wyhash does.
/// Keys with the same hash are the same key to the caches (as in Go), so both chains matter: see KeyBuilderCollisions in
/// TypesTests.
/// </remarks>
internal struct keyBuilder
{
    // Bytes and uint32s get a tag, so writeByte(1) is not writeUint32(1) is not writeUint64(1). Go tells them apart by
    // the number of bytes. The uint64s are ids and lengths, far below the tags.
    private const ulong byteTag = 1UL << 62;
    private const ulong uint32Tag = 1UL << 61;

    private ulong hi;
    private ulong lo;
    // KEYCHECK: the words of the key, with the characters of strings instead of their digest.
    private System.Collections.Generic.List<ulong> words;
    private bool inString;

    internal readonly CacheHashKey hash()
    {
        var key = new CacheHashKey(hi, lo);
        KeyCheck.Record(key, words);
        return key;
    }

    // The constants are wyhash's. One chain takes the word with xor, the other with add, so that no word is lost in
    // both if it happens to make a factor zero.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void mix(ulong word)
    {
        if (!inString)
        {
            (words ??= new()).Add(word);
        }
        hi = fold(hi ^ word ^ 0xa0761d6478bd642fUL, 0xe7037ed1a0b428dbUL);
        lo = fold(lo + word + 0x8ebc6af09c88c6e3UL, 0x589965cc75374cc3UL);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong fold(ulong x, ulong y)
    {
        var high = Math.BigMul(x, y, out var low);
        return high ^ low;
    }

    internal void writeByte(byte c) => mix(byteTag | c);

    // A string is the only part of a key whose words the source can choose freely (`\uXXXX` gives any 16 bits). Mixed in
    // directly, two texts with the same key can be computed in seconds: the two chains take the same word, with xor and
    // with add, so a pair of words that cancels both differences is solved for, not searched (docs/SPAN-CHECKER-REVIEW.md,
    // finding 1). So the characters go through xxh3 first, and its digest cannot be chosen. Ids, lengths and tags stay
    // below 2^34 and cannot do this. Two chains of 64 bits are still open to multicollisions at about 2^37 work, so for a
    // key made by an adversary this is less than 128 bits, as it is for any such design.
    internal void writeString(ReadOnlySpan<char> s)
    {
        var digest = Xxh3.Hash128(MemoryMarshal.AsBytes(s));
        writeInt(s.Length);
        words.Add(0xFFFF_0000_0000_0000UL);
        foreach (var ch in s)
        {
            words.Add(0xFFFE_0000_0000_0000UL | ch);
        }
        inString = true;
        mix(digest.Hi);
        mix(digest.Lo);
        inString = false;
    }

    internal void writeUint32(uint v) => mix(uint32Tag | v);

    internal void writeUint64(ulong v) => mix(v);

    internal void writeInt(int value) => writeUint64((ulong)(long)value);

    internal void writeSymbol(Symbol s) => writeUint64(AstUtil.GetSymbolId(s));

    internal void writeType(Type t) => writeUint32(t.id);

    internal void writeTypes(ReadOnlySpan<Type> types)
    {
        writeInt(types.Length);
        var i = 0;
        for (; i + 1 < types.Length; i += 2)
        {
            mix(types[i].id | (ulong)types[i + 1].id << 32); // the length tells pairs from a single id
        }
        if (i < types.Length)
        {
            mix(types[i].id);
        }
    }

    internal void writeAlias(TypeAlias alias) => writeAlias(alias != null, alias.Symbol(), alias.TypeArguments());

    internal void writeAlias(bool exists, Symbol symbol, ReadOnlySpan<Type> typeArguments)
    {
        if (exists)
        {
            writeByte(1);
            writeSymbol(symbol);
            writeTypes(typeArguments);
        }
        else
        {
            writeByte(0);
        }
    }

    internal bool writeGenericTypeReferences(Type source, Type target, bool ignoreConstraints)
    {
        var constrained = false;
        // Go: make([]*Type, 0, 8); here an inline buffer on the stack, growing into a pooled array.
        var buffer = new typeInlineBuffer8();
        var typeParameters = new ValueListBuilder<Type>(buffer);
        writeTypeReference(ref this, source, 0, ref typeParameters, ignoreConstraints, ref constrained);
        writeByte((byte)',');
        writeTypeReference(ref this, target, 0, ref typeParameters, ignoreConstraints, ref constrained);
        typeParameters.Dispose();
        return constrained;

        // Go: a recursive closure capturing typeParameters and constrained.
        static void writeTypeReference(ref keyBuilder b, Type @ref, int depth, ref ValueListBuilder<Type> typeParameters, bool ignoreConstraints, ref bool constrained)
        {
            b.writeType(@ref.Target());
            foreach (var t in @ref.AsTypeReference().resolvedTypeArguments ?? [])
            {
                if ((t.flags & TypeFlags.TypeParameter) != 0)
                {
                    if (ignoreConstraints || t.checker.getConstraintOfTypeParameter(t) == null)
                    {
                        var index = indexOfType(typeParameters.AsSpan(), t);
                        if (index < 0)
                        {
                            index = typeParameters.Length;
                            typeParameters.Append(t);
                        }
                        b.writeByte((byte)'=');
                        b.writeInt(index);
                        continue;
                    }
                    constrained = true;
                }
                else if (depth < 4 && CheckerUtil.isTypeReferenceWithGenericArguments(t))
                {
                    b.writeByte((byte)'<');
                    writeTypeReference(ref b, t, depth + 1, ref typeParameters, ignoreConstraints, ref constrained);
                    b.writeByte((byte)'>');
                    continue;
                }
                b.writeByte((byte)'-');
                b.writeType(t);
            }
        }

        // Go: slices.Index (pointer equality).
        static int indexOfType(ReadOnlySpan<Type> types, Type t)
        {
            for (var i = 0; i < types.Length; i++)
            {
                if (types[i] == t)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    internal void writeNodeId(NodeId id) => writeUint64(id);

    internal void writeNode(Node node)
    {
        if (node != null)
        {
            writeNodeId(AstUtil.GetNodeId(node));
        }
    }
}

public static partial class CheckerUtil
{
    internal static CacheHashKey getTypeListKey(ReadOnlySpan<Type> types)
    {
        var b = new keyBuilder();
        b.writeTypes(types);
        return b.hash();
    }

    internal static CacheHashKey getAliasKey(TypeAlias alias)
    {
        var b = new keyBuilder();
        b.writeAlias(alias);
        return b.hash();
    }

    internal static CacheHashKey getUnionKey(ReadOnlySpan<Type> types, Type origin, TypeAlias alias)
    {
        var b = new keyBuilder();
        if (origin == null)
        {
            b.writeTypes(types);
        }
        else if ((origin.flags & TypeFlags.Union) != 0)
        {
            b.writeByte((byte)'|');
            b.writeTypes(origin.Types());
        }
        else if ((origin.flags & TypeFlags.Intersection) != 0)
        {
            b.writeByte((byte)'&');
            b.writeTypes(origin.Types());
        }
        else if ((origin.flags & TypeFlags.Index) != 0)
        {
            // origin type id alone is insufficient, as `keyof x` may resolve to multiple WIP values while `x` is still resolving
            b.writeByte((byte)'#');
            b.writeType(origin);
            b.writeByte((byte)'|');
            b.writeTypes(types);
        }
        else
        {
            throw new InvalidOperationException("Unhandled case in getUnionKey");
        }
        b.writeAlias(alias);
        return b.hash();
    }

    internal static CacheHashKey getIntersectionKey(ReadOnlySpan<Type> types, IntersectionFlags flags, TypeAlias alias)
    {
        var b = new keyBuilder();
        b.writeTypes(types);
        if ((flags & IntersectionFlags.NoConstraintReduction) == 0)
        {
            b.writeAlias(alias);
        }
        else
        {
            b.writeByte((byte)'*');
        }
        return b.hash();
    }

    internal static CacheHashKey getTupleKey(ReadOnlySpan<TupleElementInfo> elementInfos, bool @readonly)
    {
        var b = new keyBuilder();
        foreach (var e in elementInfos)
        {
            if ((e.flags & ElementFlags.Required) != 0)
            {
                b.writeByte((byte)'#');
            }
            else if ((e.flags & ElementFlags.Optional) != 0)
            {
                b.writeByte((byte)'?');
            }
            else if ((e.flags & ElementFlags.Rest) != 0)
            {
                b.writeByte((byte)'.');
            }
            else
            {
                b.writeByte((byte)'*');
            }
            if (e.labeledDeclaration != null)
            {
                b.writeNode(e.labeledDeclaration);
            }
        }
        if (@readonly)
        {
            b.writeByte((byte)'!');
        }
        return b.hash();
    }

    internal static CacheHashKey getTypeAliasInstantiationKey(ReadOnlySpan<Type> typeArguments, TypeAlias alias) =>
        getTypeInstantiationKey(typeArguments, alias, false);

    internal static CacheHashKey getTypeInstantiationKey(ReadOnlySpan<Type> typeArguments, TypeAlias alias, bool singleSignature) =>
        getTypeInstantiationKey(typeArguments, alias != null, alias.Symbol(), alias.TypeArguments(), singleSignature);

    internal static CacheHashKey getTypeInstantiationKey(ReadOnlySpan<Type> typeArguments, bool hasAlias, Symbol aliasSymbol, ReadOnlySpan<Type> aliasTypeArguments, bool singleSignature)
    {
        var b = new keyBuilder();
        b.writeTypes(typeArguments);
        b.writeAlias(hasAlias, aliasSymbol, aliasTypeArguments);
        if (singleSignature)
        {
            b.writeByte((byte)'!');
        }
        return b.hash();
    }

    internal static CacheHashKey getIndexedAccessKey(Type objectType, Type indexType, AccessFlags accessFlags, TypeAlias alias)
    {
        var b = new keyBuilder();
        b.writeType(objectType);
        b.writeType(indexType);
        b.writeUint32((uint)accessFlags);
        b.writeAlias(alias);
        return b.hash();
    }

    internal static CacheHashKey getTemplateTypeKey(scoped templateTexts texts, ReadOnlySpan<Type> types)
    {
        var b = new keyBuilder();
        b.writeTypes(types);
        for (var i = 0; i < texts.Count; i++)
        {
            b.writeString(texts[i]); // Go writes all lengths first, then all strings; here a string starts with its length
        }
        return b.hash();
    }

    internal static CacheHashKey getConditionalTypeKey(ReadOnlySpan<Type> typeArguments, TypeAlias alias, bool forConstraint)
    {
        var b = new keyBuilder();
        b.writeTypes(typeArguments);
        b.writeAlias(alias);
        if (forConstraint)
        {
            b.writeByte((byte)'!');
        }
        return b.hash();
    }

    internal static (CacheHashKey, bool) getRelationKey(Type source, Type target, IntersectionState intersectionState, bool isIdentity, bool ignoreConstraints)
    {
        if (isIdentity && source.id > target.id)
        {
            (source, target) = (target, source);
        }
        if (!(isTypeReferenceWithGenericArguments(source) && isTypeReferenceWithGenericArguments(target)))
        {
            // Two ids and a few flags fit into a key as they are. The upper half of a hash is never as small as the flags,
            // or with a probability of about 2^-60.
            return (new CacheHashKey((ulong)intersectionState, source.id | (ulong)target.id << 32), false);
        }
        var b = new keyBuilder();
        var constrained = b.writeGenericTypeReferences(source, target, ignoreConstraints);
        b.writeUint32((uint)intersectionState);
        return (b.hash(), constrained);
    }

    internal static CacheHashKey getNodeListKey(Node[] nodes)
    {
        var b = new keyBuilder();
        b.writeInt(nodes == null ? 0 : nodes.Length);
        foreach (var n in nodes ?? [])
        {
            b.writeNode(n);
        }
        return b.hash();
    }
}

// KEYCHECK: all keys that were hashed, by their hash; two different keys with one hash are reported.
internal static class KeyCheck
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<CacheHashKey, ulong[]> keys = new();
    private static long records, collisions;

    static KeyCheck()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Report();
    }

    internal static void Record(CacheHashKey key, System.Collections.Generic.List<ulong> words)
    {
        System.Threading.Interlocked.Increment(ref records);
        var w = words == null ? [] : words.ToArray();
        var old = keys.GetOrAdd(key, w);
        if (!ReferenceEquals(old, w) && !old.AsSpan().SequenceEqual(w))
        {
            if (System.Threading.Interlocked.Increment(ref collisions) <= 10)
            {
                Console.Error.WriteLine($"KEYCHECK collision {key.Hi:x16} {key.Lo:x16}: [{string.Join(",", old)}] [{string.Join(",", w)}]");
            }
        }
    }

    private static void Report()
    {
        var n = keys.Count;
        var hi = new ulong[n];
        var lo = new ulong[n];
        var slot = new ulong[n];
        var i = 0;
        foreach (var k in keys.Keys)
        {
            if (i == n) break;
            hi[i] = k.Hi;
            lo[i] = k.Lo;
            slot[i] = (ulong)(uint)k.GetHashCode();
            i++;
        }
        static long dups(ulong[] a, int n)
        {
            Array.Sort(a, 0, n);
            long c = 0;
            for (var j = 1; j < n; j++) c += a[j] == a[j - 1] ? 1 : 0;
            return c;
        }
        Console.Error.WriteLine($"KEYCHECK records={records} unique={i} collisions128={collisions} hi64dups={dups(hi, i)} lo64dups={dups(lo, i)} hashcode32dups={dups(slot, i)}");
    }
}

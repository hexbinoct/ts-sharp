// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 17903-18188: CacheHashKey, keyBuilder and the
// cache key functions)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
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

[InlineArray(192)]
internal struct keyBuilderInlineBuffer
{
    private byte _element0;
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
internal struct keyBuilder
{
    internal int inlineLength;
    // Go: overflowBuffer []byte, nil until the inline buffer overflows; overflowLength is its len and the array's
    // Length its cap, so hash() appends the inline bytes into the room reserve() left, as Go's append does.
    internal byte[] overflowBuffer;
    internal int overflowLength;
    internal keyBuilderInlineBuffer inlineBuffer;

    internal CacheHashKey hash()
    {
        ReadOnlySpan<byte> inline = ((ReadOnlySpan<byte>)inlineBuffer)[..inlineLength];
        if (overflowBuffer == null)
        {
            return (CacheHashKey)Xxh3.Hash128(inline);
        }
        // Go: append(b.overflowBuffer, b.inlineBuffer[:b.inlineLength]...), leaving b's length unchanged
        growOverflow(overflowLength + inlineLength);
        inline.CopyTo(overflowBuffer.AsSpan(overflowLength));
        return (CacheHashKey)Xxh3.Hash128(overflowBuffer.AsSpan(0, overflowLength + inlineLength));
    }

    // growOverflow makes the capacity of overflowBuffer at least capacity (Go: slices.Grow, append's growth).
    private void growOverflow(int capacity)
    {
        if (overflowBuffer != null && overflowBuffer.Length >= capacity)
        {
            return;
        }
        var grown = new byte[Math.Max(capacity, overflowBuffer == null ? 0 : overflowBuffer.Length * 2)];
        overflowBuffer?.AsSpan(0, overflowLength).CopyTo(grown);
        overflowBuffer = grown;
    }

    // spill moves the buffered bytes onto the end of overflowBuffer, so the key's byte
    // stream stays overflowBuffer followed by inlineBuffer.
    internal void spill()
    {
        growOverflow(overflowLength + inlineLength);
        ((ReadOnlySpan<byte>)inlineBuffer)[..inlineLength].CopyTo(overflowBuffer.AsSpan(overflowLength));
        overflowLength += inlineLength;
        inlineLength = 0;
    }

    internal void reserve(int size)
    {
        if (overflowBuffer != null || inlineLength + size > 192)
        {
            growOverflow(overflowLength + inlineLength + size);
        }
    }

    internal void writeByte(byte c)
    {
        if (inlineLength == 192)
        {
            spill();
        }
        inlineBuffer[inlineLength] = c;
        inlineLength++;
    }

    // UTF16: Go writes the string's UTF-8 bytes; so do we, so keys (and hashes) match Go's.
    internal void writeString(string s)
    {
        var byteCount = Encoding.UTF8.GetByteCount(s);
        if (inlineLength + byteCount > 192)
        {
            spill();
            if (byteCount > 192)
            {
                growOverflow(overflowLength + byteCount);
                overflowLength += Encoding.UTF8.GetBytes(s, overflowBuffer.AsSpan(overflowLength));
                return;
            }
        }
        inlineLength += Encoding.UTF8.GetBytes(s, ((Span<byte>)inlineBuffer)[inlineLength..]);
    }

    internal void writeUint32(uint v)
    {
        if (inlineLength + 4 > 192)
        {
            spill();
        }
        BinaryPrimitives.WriteUInt32LittleEndian(((Span<byte>)inlineBuffer)[inlineLength..], v);
        inlineLength += 4;
    }

    internal void writeUint64(ulong v)
    {
        if (inlineLength + 8 > 192)
        {
            spill();
        }
        BinaryPrimitives.WriteUInt64LittleEndian(((Span<byte>)inlineBuffer)[inlineLength..], v);
        inlineLength += 8;
    }

    internal void writeInt(int value) => writeUint64((ulong)(long)value);

    internal void writeSymbol(Symbol s) => writeUint64(AstUtil.GetSymbolId(s));

    internal void writeType(Type t) => writeUint32(t.id);

    internal void writeTypes(ReadOnlySpan<Type> types)
    {
        reserve(8 + 4 * types.Length);
        writeInt(types.Length);
        foreach (var t in types)
        {
            writeType(t);
        }
    }

    internal void writeAlias(TypeAlias alias)
    {
        if (alias != null)
        {
            writeByte(1);
            writeSymbol(alias.symbol);
            writeTypes(alias.typeArguments);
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
    internal static CacheHashKey getTypeListKey(Type[] types)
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

    internal static CacheHashKey getUnionKey(Type[] types, Type origin, TypeAlias alias)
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

    internal static CacheHashKey getIntersectionKey(Type[] types, IntersectionFlags flags, TypeAlias alias)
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

    internal static CacheHashKey getTupleKey(TupleElementInfo[] elementInfos, bool @readonly)
    {
        var b = new keyBuilder();
        foreach (var e in elementInfos ?? [])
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

    internal static CacheHashKey getTypeAliasInstantiationKey(Type[] typeArguments, TypeAlias alias) =>
        getTypeInstantiationKey(typeArguments, alias, false);

    internal static CacheHashKey getTypeInstantiationKey(Type[] typeArguments, TypeAlias alias, bool singleSignature)
    {
        var b = new keyBuilder();
        b.writeTypes(typeArguments);
        b.writeAlias(alias);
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

    internal static CacheHashKey getTemplateTypeKey(string[] texts, Type[] types)
    {
        var b = new keyBuilder();
        b.writeTypes(types);
        b.writeByte((byte)'|');
        foreach (var s in texts)
        {
            b.writeInt(Encoding.UTF8.GetByteCount(s)); // UTF16: Go writes len(s), the UTF-8 length
        }
        b.writeByte((byte)'|');
        foreach (var s in texts)
        {
            b.writeString(s);
        }
        return b.hash();
    }

    internal static CacheHashKey getConditionalTypeKey(Type[] typeArguments, TypeAlias alias, bool forConstraint)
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
        var b = new keyBuilder();
        bool constrained;
        if (isTypeReferenceWithGenericArguments(source) && isTypeReferenceWithGenericArguments(target))
        {
            b.writeByte((byte)'g');
            constrained = b.writeGenericTypeReferences(source, target, ignoreConstraints);
        }
        else
        {
            b.writeByte((byte)'s');
            b.writeType(source);
            b.writeType(target);
            constrained = false;
        }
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

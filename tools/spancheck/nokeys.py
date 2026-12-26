"""In a worktree of wip/span-checker-review: keyBuilder writes into a buffer and hashes it with xxh3, as main (and Go) do,
with the API of the branch. Only for measuring the idea "cache keys hashed as they are written" by itself.

python nokeys.py WORKTREE
"""
import sys
from pathlib import Path

p = Path(sys.argv[1]) / "src/TsSharp.Compiler/Checker/Checker.Keys.cs"
s = p.read_text(encoding="utf-8")
start = s.index("internal struct keyBuilder\n{")
end = s.index("    internal void writeAlias(TypeAlias alias)")
new = '''[InlineArray(192)]
internal struct keyBuilderInlineBuffer
{
    private byte _element0;
}

internal struct keyBuilder
{
    internal int inlineLength;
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
        growOverflow(overflowLength + inlineLength);
        inline.CopyTo(overflowBuffer.AsSpan(overflowLength));
        return (CacheHashKey)Xxh3.Hash128(overflowBuffer.AsSpan(0, overflowLength + inlineLength));
    }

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

    internal void writeString(ReadOnlySpan<char> s)
    {
        var byteCount = System.Text.Encoding.UTF8.GetByteCount(s);
        writeInt(byteCount);
        if (inlineLength + byteCount > 192)
        {
            spill();
            if (byteCount > 192)
            {
                growOverflow(overflowLength + byteCount);
                overflowLength += System.Text.Encoding.UTF8.GetBytes(s, overflowBuffer.AsSpan(overflowLength));
                return;
            }
        }
        inlineLength += System.Text.Encoding.UTF8.GetBytes(s, ((Span<byte>)inlineBuffer)[inlineLength..]);
    }

    internal void writeUint32(uint v)
    {
        if (inlineLength + 4 > 192)
        {
            spill();
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(((Span<byte>)inlineBuffer)[inlineLength..], v);
        inlineLength += 4;
    }

    internal void writeUint64(ulong v)
    {
        if (inlineLength + 8 > 192)
        {
            spill();
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(((Span<byte>)inlineBuffer)[inlineLength..], v);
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

'''
s = s[:start] + new + s[end:]
p.write_text(s, encoding="utf-8", newline="")
print("keyBuilder replaced")

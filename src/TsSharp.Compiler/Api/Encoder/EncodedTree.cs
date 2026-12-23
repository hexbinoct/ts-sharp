// C#-only: what TypeScript v7.1.2's tsc/internal/api/encoder returns as one slice.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using TsSharp.Core;

namespace TsSharp.Api.Encoder;

/// <summary>
/// A tree in its binary form, in the pieces it was made in. It is several times the size of the source text, so it is
/// written to where it is going from pooled buffers rather than put together first. Dispose it when it is written.
/// </summary>
public sealed class EncodedTree : IDisposable
{
    internal const int ChunkBits = 15;

    /// <summary>The nodes of a chunk. That many records are below the largest array the pool takes back.</summary>
    internal const int ChunkSize = 1 << ChunkBits;

    internal string FileText = "";
    internal int FileTextLength; // in bytes
    internal ByteBuffer StringOffsets;
    internal ByteBuffer OtherStrings;
    internal ByteBuffer ExtendedData;
    internal ByteBuffer StructuredData;
    internal readonly List<NodeRecord[]> Nodes = [];
    internal int NodeCount;
    internal UInt128 Hash;
    internal uint ParseOptions;

    /// <summary>The nodes by their index.</summary>
    public NodeIndexTable Table { get; internal set; }

    /// <summary>The source file node ID used to validate remote references. Go: <c>SetSourceFileID</c>.</summary>
    public ulong SourceFileID { get; set; }

    /// <summary>The session-scoped lease ID. Go: <c>SetSourceFileLease</c>.</summary>
    public ulong SourceFileLease { get; set; }

    /// <summary>The number of bytes.</summary>
    public long Length => NodesOffset + ((long)NodeCount * Format.NodeSize);

    private long NodesOffset =>
        (long)Format.HeaderSize + StringOffsets.Length + FileTextLength + OtherStrings.Length + ExtendedData.Length + StructuredData.Length;

    public void Dispose()
    {
        StringOffsets.Free();
        OtherStrings.Free();
        ExtendedData.Free();
        StructuredData.Free();
        foreach (NodeRecord[] chunk in Nodes)
        {
            BufferPool<NodeRecord>.Return(chunk);
        }
        Nodes.Clear();
    }

    /// <summary>All bytes in one array.</summary>
    public byte[] ToArray()
    {
        byte[] bytes = GC.AllocateUninitializedArray<byte>(checked((int)Length));
        var stream = new MemoryStream(bytes);
        WriteTo(stream);
        return bytes;
    }

    public void WriteTo(Stream stream)
    {
        Span<byte> header = stackalloc byte[Format.HeaderSize];
        header.Clear();
        header[Format.HeaderOffsetMetadata + 3] = Format.ProtocolVersion;
        BinaryPrimitives.WriteUInt128LittleEndian(header[Format.HeaderOffsetHashLo0..], Hash);
        BinaryPrimitives.WriteUInt32LittleEndian(header[Format.HeaderOffsetParseOptions..], ParseOptions);
        uint offset = Format.HeaderSize;
        BinaryPrimitives.WriteUInt32LittleEndian(header[Format.HeaderOffsetStringOffsets..], offset);
        offset += (uint)StringOffsets.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(header[Format.HeaderOffsetStringData..], offset);
        offset += (uint)(FileTextLength + OtherStrings.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[Format.HeaderOffsetExtendedData..], offset);
        offset += (uint)ExtendedData.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(header[Format.HeaderOffsetStructuredData..], offset);
        offset += (uint)StructuredData.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(header[Format.HeaderOffsetNodes..], offset);
        BinaryPrimitives.WriteUInt64LittleEndian(header[Format.HeaderOffsetSourceFileID..], SourceFileID);
        BinaryPrimitives.WriteUInt64LittleEndian(header[Format.HeaderOffsetSourceFileLease..], SourceFileLease);
        stream.Write(header);

        stream.Write(StringOffsets.Written);
        WriteFileText(stream);
        stream.Write(OtherStrings.Written);
        stream.Write(ExtendedData.Written);
        stream.Write(StructuredData.Written);
        for (int i = 0; i < NodeCount; i += ChunkSize)
        {
            stream.Write(MemoryMarshal.AsBytes(Nodes[i >> ChunkBits].AsSpan(0, Math.Min(ChunkSize, NodeCount - i))));
        }
    }

    private void WriteFileText(Stream stream)
    {
        const int charsPerWrite = 16384;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(StringUtil.MaxWtf8Length(Math.Min(FileText.Length, charsPerWrite)));
        for (ReadOnlySpan<char> rest = FileText; rest.Length != 0;)
        {
            int length = Math.Min(rest.Length, charsPerWrite);
            if (length < rest.Length && char.IsHighSurrogate(rest[length - 1]))
            {
                length--;
            }
            stream.Write(buffer, 0, StringUtil.EncodeWtf8(rest[..length], buffer));
            rest = rest[length..];
        }
        ArrayPool<byte>.Shared.Return(buffer);
    }
}

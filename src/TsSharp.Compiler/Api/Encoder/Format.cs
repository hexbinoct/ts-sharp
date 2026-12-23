// Ported from TypeScript v7.1.2: tsc/internal/api/encoder/encoder.go (the constants; the format is described there)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Runtime.InteropServices;

namespace TsSharp.Api.Encoder;

/// <summary>
/// The binary form of a syntax tree: a header, pairs of offsets into the strings, the strings (the text of the file, then
/// those that aren't part of it) as UTF-8, extended data, structured data (MessagePack) and the nodes, in the order of a
/// walk of the tree. Everything is little-endian. Positions are UTF-16 offsets, offsets into the strings are bytes.
/// </summary>
public static class Format
{
    public const byte ProtocolVersion = 10;

    public const int NodeOffsetKind = 0;
    public const int NodeOffsetPos = 4;
    public const int NodeOffsetEnd = 8;
    public const int NodeOffsetNext = 12;
    public const int NodeOffsetParent = 16;
    public const int NodeOffsetData = 20;
    public const int NodeOffsetFlags = 24;
    /// <summary>The number of bytes of a node.</summary>
    public const int NodeSize = 28;

    public const uint NodeDataTypeChildren = 0;
    public const uint NodeDataTypeString = 1u << 30;
    public const uint NodeDataTypeExtendedData = 2u << 30;

    public const uint NodeDataTypeMask = 0xc0_00_00_00;
    public const uint NodeDataChildMask = 0x00_00_00_ff;
    public const uint NodeDataStringIndexMask = 0x00_ff_ff_ff;

    /// <summary>The kind of a list of nodes, which has a record of its own.</summary>
    public const uint SyntaxKindNodeList = uint.MaxValue;

    public const int HeaderOffsetMetadata = 0;
    public const int HeaderOffsetHashLo0 = 4;
    public const int HeaderOffsetHashLo1 = 8;
    public const int HeaderOffsetHashHi0 = 12;
    public const int HeaderOffsetHashHi1 = 16;
    public const int HeaderOffsetParseOptions = 20;
    public const int HeaderOffsetStringOffsets = 24;
    public const int HeaderOffsetStringData = 28;
    public const int HeaderOffsetExtendedData = 32;
    public const int HeaderOffsetStructuredData = 36;
    public const int HeaderOffsetNodes = 40;
    public const int HeaderOffsetSourceFileID = 44;
    public const int HeaderOffsetSourceFileLease = 52;
    public const int HeaderOffsetBinderData = 60;
    public const int HeaderSize = 64;

    /// <summary>In place of an offset into the structured data, or of the index of a string: there is none.</summary>
    internal const uint NoStructuredData = uint.MaxValue;
}

/// <summary>A node as it is written. All platforms of .NET 11 are little-endian.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = Format.NodeSize)]
internal struct NodeRecord
{
    public uint Kind;
    public uint Pos;
    public uint End;
    public uint Next;
    public uint Parent;
    public uint Data;
    public uint Flags;
}

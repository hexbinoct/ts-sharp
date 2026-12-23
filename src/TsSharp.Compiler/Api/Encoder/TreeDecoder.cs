// Ported from TypeScript v7.1.2: tsc/internal/api/encoder/decoder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Semver;
using TsSharp.TsPath;

namespace TsSharp.Api.Encoder;

public static class DecoderUtil
{
    /// <summary>DecodeSourceFile decodes binary-encoded data into a <see cref="SourceFile"/>.</summary>
    public static (SourceFile, Exception) DecodeSourceFile(ReadOnlyMemory<byte> data)
    {
        (Node node, Exception err) = DecodeNodes(data);
        if (err != null)
        {
            return (null, err);
        }
        return node.Kind == Kind.SourceFile ? (node.AsSourceFile(), null) : (null, GoErrors.New("expected SourceFile root, got " + node.Kind.String()));
    }

    /// <summary>
    /// DecodeNodes decodes binary-encoded AST data into a tree of nodes. <paramref name="onNodeDecoded"/> gets each of them
    /// with its index, the last one first.
    /// </summary>
    public static (Node, Exception) DecodeNodes(ReadOnlyMemory<byte> data, Action<Node, int> onNodeDecoded = null) => new TreeDecoder(data).Decode(onNodeDecoded);
}

/// <summary>Makes nodes from their binary form, the last one first, so that what is below a node is there before it.</summary>
internal sealed partial class TreeDecoder
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly NodeFactory _factory = AstUtil.NewNodeFactory(default);
    private int _strings; // where the offsets of the strings are
    private int _stringData;
    private int _extendedData;
    private int _nodesOffset;
    private int _nodeCount;
    // By index: what has been made. A list is in the second one.
    private Node[] _nodes;
    private NodeList[] _lists;
    // The children of the node that is being made, and the next one for an argument of its factory method.
    private readonly List<int> _children = [];
    private int _nextChild;

    public TreeDecoder(ReadOnlyMemory<byte> data) => _data = data;

    public (Node, Exception) Decode(Action<Node, int> onNodeDecoded)
    {
        Exception err = ReadHeader();
        if (err != null)
        {
            return (null, err);
        }
        if (_nodeCount < 2)
        {
            return (null, GoErrors.New("no nodes to decode"));
        }
        if (Field(1, Format.NodeOffsetKind) == (uint)Kind.SourceFile)
        {
            // Go: rootPositionMap. UTF16: the positions are those of our texts, so nothing needs a map.
            (_, err) = String(ReadUInt32(_extendedData + (int)(Field(1, Format.NodeOffsetData) & Format.NodeDataStringIndexMask)));
            if (err != null)
            {
                return (null, err);
            }
        }

        _nodes = new Node[_nodeCount];
        _lists = new NodeList[_nodeCount];
        for (int i = _nodeCount - 1; i >= 1; i--)
        {
            uint kind = Field(i, Format.NodeOffsetKind);
            uint data = Field(i, Format.NodeOffsetData);
            var loc = new TextRange((int)Field(i, Format.NodeOffsetPos), (int)Field(i, Format.NodeOffsetEnd));
            CollectChildren(i);

            if (kind == Format.SyntaxKindNodeList)
            {
                NodeList list = _factory.NewNodeList(AllNodes());
                list.Loc = loc;
                _lists[i] = list;
                continue;
            }
            (Node node, err) = CreateNode((Kind)kind, data);
            if (err != null)
            {
                return (null, GoErrors.Errorf($"at node {i} (kind {((Kind)kind).String()}): " + err.Message, err));
            }
            node.Loc = loc;
            node.Flags = (NodeFlags)Field(i, Format.NodeOffsetFlags);
            if (node.Kind == Kind.SourceFile)
            {
                node.AsSourceFile().IsDeclarationFile = (node.Flags & NodeFlags.Ambient) != 0;
            }
            onNodeDecoded?.Invoke(node, i);
            _nodes[i] = node;
        }
        return (_nodes[1], null);
    }

    private Exception ReadHeader()
    {
        uint length = (uint)_data.Length;
        if (length < Format.HeaderSize)
        {
            return GoErrors.New($"data too short for header: {length} bytes");
        }
        byte version = _data.Span[Format.HeaderOffsetMetadata + 3];
        if (version != Format.ProtocolVersion)
        {
            return GoErrors.New($"unsupported protocol version {version} (expected {Format.ProtocolVersion})");
        }
        uint strings = ReadUInt32(Format.HeaderOffsetStringOffsets);
        uint stringData = ReadUInt32(Format.HeaderOffsetStringData);
        uint extendedData = ReadUInt32(Format.HeaderOffsetExtendedData);
        uint nodes = ReadUInt32(Format.HeaderOffsetNodes);
        if (strings > length || stringData > length || extendedData > length || nodes > length)
        {
            return GoErrors.New($"invalid AST header offsets: offsets exceed data length ({length})");
        }
        if (!(strings <= stringData && stringData <= extendedData && extendedData <= nodes))
        {
            return GoErrors.New($"invalid AST header offsets: expected strTable <= strData <= extData <= nodeOff (got {strings}, {stringData}, {extendedData}, {nodes})");
        }
        (_strings, _stringData, _extendedData, _nodesOffset) = ((int)strings, (int)stringData, (int)extendedData, (int)nodes);
        _nodeCount = (_data.Length - _nodesOffset) / Format.NodeSize;
        return null;
    }

    /// <summary>A number of the data, or 0 beyond its end.</summary>
    private uint ReadUInt32(int offset) => offset < 0 || offset + 4 > _data.Length ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(_data.Span[offset..]);

    private uint Field(int node, int field) => ReadUInt32(_nodesOffset + (node * Format.NodeSize) + field);

    private (string, Exception) String(uint index)
    {
        long offsets = _strings + ((long)index * 4);
        if (offsets + 8 > _stringData)
        {
            return (null, GoErrors.New($"invalid string index {index}: offset pair exceeds string offsets section"));
        }
        uint start = ReadUInt32((int)offsets);
        uint end = ReadUInt32((int)offsets + 4);
        ReadOnlySpan<byte> strings = _data.Span[_stringData.._extendedData];
        if (start > end || end > strings.Length)
        {
            return (null, GoErrors.New($"invalid string offsets for index {index}: [{start}:{end}] exceeds string data length {strings.Length}"));
        }
        return (StringUtil.DecodeWtf8(strings[(int)start..(int)end]), null);
    }

    // ---- children -----------------------------------------------------------------------------------------------

    private void CollectChildren(int node)
    {
        _children.Clear();
        _nextChild = 0;
        int child = node + 1;
        if (child >= _nodeCount || Field(child, Format.NodeOffsetParent) != node)
        {
            return;
        }
        do
        {
            // DIVERGENCE: the next node is always a later one. Go would not come back from data that says otherwise, or panic
            // on one that isn't there.
            int previous = child;
            _children.Add(child);
            child = (int)Field(child, Format.NodeOffsetNext);
            if (child != 0 && (child <= previous || child >= _nodeCount))
            {
                throw new InvalidOperationException($"invalid next node {child} of node {previous}");
            }
        }
        while (child != 0);
    }

    /// <summary>The next child if the bit is set, or 0.</summary>
    private int Next(uint mask, int bit) => (mask & (1u << bit)) == 0 || _nextChild >= _children.Count ? 0 : _children[_nextChild++];

    // There is nothing at 0.
    private Node NextNode(uint mask, int bit) => _nodes[Next(mask, bit)];

    private NodeList NextList(uint mask, int bit) => _lists[Next(mask, bit)];

    private ModifierList NextModifiers(uint mask, int bit) => Modifiers(_lists[Next(mask, bit)]);

    // A node with one child has no use for the mask.
    private Node SingleNode() => _children.Count == 0 ? null : _nodes[_children[0]];

    private NodeList SingleList() => _children.Count == 0 ? null : _lists[_children[0]];

    private ModifierList SingleModifiers() => _children.Count == 0 ? null : Modifiers(_lists[_children[0]]);

    private Node[] AllNodes()
    {
        int count = 0;
        foreach (int child in _children)
        {
            count += _nodes[child] == null ? 0 : 1;
        }
        if (count == 0)
        {
            return [];
        }
        var nodes = new Node[count];
        count = 0;
        foreach (int child in _children)
        {
            if (_nodes[child] is { } node)
            {
                nodes[count++] = node;
            }
        }
        return nodes;
    }

    private ModifierList Modifiers(NodeList list)
    {
        if (list == null)
        {
            return null;
        }
        ModifierList modifiers = _factory.NewModifierList(list.Nodes);
        modifiers.Loc = list.Loc;
        return modifiers;
    }

    // ---- nodes --------------------------------------------------------------------------------------------------

    private (Node, Exception) CreateNode(Kind kind, uint data)
    {
        uint common = (data >> 24) & 0x3f;
        switch (data & Format.NodeDataTypeMask)
        {
            case Format.NodeDataTypeString:
                (string text, Exception err) = String(data & Format.NodeDataStringIndexMask);
                return err != null ? (null, err) : StringNode(kind, text, common);
            case Format.NodeDataTypeExtendedData:
                return ExtendedNode(kind, _extendedData + (int)(data & Format.NodeDataStringIndexMask));
            default:
                return ChildrenNode(kind, data & Format.NodeDataChildMask, common);
        }
    }

    private static Exception UnknownKind(string message, Kind kind) => GoErrors.New(message + kind.String());

    private Exception UnhandledKind(Kind kind) => GoErrors.New($"unhandled node kind {kind.String()} with {_children.Count} children");

    private (Node, Exception) DecodeSourceFile(int offset)
    {
        (string text, Exception err) = String(ReadUInt32(offset));
        if (err != null)
        {
            return (null, err);
        }
        (string fileName, err) = String(ReadUInt32(offset + 4));
        if (err != null)
        {
            return (null, err);
        }
        (string pathText, err) = String(ReadUInt32(offset + 8));
        if (err != null)
        {
            return (null, err);
        }
        (PathKey path, bool ok) = TsPathUtil.TryPathKeyFromCanonical(pathText);
        if (!ok)
        {
            return (null, GoErrors.New("invalid source file path " + SemverUtil.GoQuote(pathText)));
        }
        (RootedFilePath typedFileName, ok) = TsPathUtil.TryRootedFilePathFromNormalized(fileName);
        if (!ok)
        {
            return (null, GoErrors.New("invalid source file name " + SemverUtil.GoQuote(fileName)));
        }

        uint parseOptions = ReadUInt32(Format.HeaderOffsetParseOptions);
        var options = new SourceFileParseOptions
        {
            FileName = typedFileName,
            PathKey = path,
            ExternalModuleIndicatorOptions = new ExternalModuleIndicatorOptions { JSX = (parseOptions & 1) != 0, Force = (parseOptions & 2) != 0 },
        };

        NodeList statements = null;
        Node endOfFile = null;
        foreach (int child in _children)
        {
            if (Field(child, Format.NodeOffsetKind) == Format.SyntaxKindNodeList)
            {
                statements = _lists[child];
            }
            else if (_nodes[child] is { Kind: Kind.EndOfFile } node)
            {
                endOfFile = node;
            }
        }
        endOfFile ??= _factory.NewToken(Kind.EndOfFile);
        SourceFile file = _factory.NewSourceFile(options, text, statements, endOfFile).AsSourceFile();
        file.LanguageVariant = (LanguageVariant)ReadUInt32(offset + 12);
        file.ScriptKind = (ScriptKind)ReadUInt32(offset + 16);
        return (file, null);
    }

    private (Node, Exception) Literal(int offset, Func<NodeFactory, string, TokenFlags, Node> create)
    {
        (string text, Exception err) = String(ReadUInt32(offset));
        return err != null ? (null, err) : (create(_factory, text, (TokenFlags)ReadUInt32(offset + 4)), null);
    }

    private (Node, Exception) DecodeStringLiteral(int offset) => Literal(offset, static (f, text, flags) => f.NewStringLiteral(text, flags));

    private (Node, Exception) DecodeNumericLiteral(int offset) => Literal(offset, static (f, text, flags) => f.NewNumericLiteral(text, flags));

    private (Node, Exception) DecodeBigIntLiteral(int offset) => Literal(offset, static (f, text, flags) => f.NewBigIntLiteral(text, flags));

    private (Node, Exception) DecodeRegularExpressionLiteral(int offset) => Literal(offset, static (f, text, flags) => f.NewRegularExpressionLiteral(text, flags));

    private (Node, Exception) DecodeNoSubstitutionTemplateLiteral(int offset) =>
        Literal(offset, static (f, text, flags) => f.NewNoSubstitutionTemplateLiteral(text, flags));

    private (Node, Exception) Template(int offset, Func<NodeFactory, string, string, TokenFlags, Node> create)
    {
        (string text, Exception err) = String(ReadUInt32(offset));
        if (err != null)
        {
            return (null, err);
        }
        (string rawText, err) = String(ReadUInt32(offset + 4));
        return err != null ? (null, err) : (create(_factory, text, rawText, (TokenFlags)ReadUInt32(offset + 8)), null);
    }

    private (Node, Exception) DecodeTemplateHead(int offset) => Template(offset, static (f, text, rawText, flags) => f.NewTemplateHead(text, rawText, flags));

    private (Node, Exception) DecodeTemplateMiddle(int offset) => Template(offset, static (f, text, rawText, flags) => f.NewTemplateMiddle(text, rawText, flags));

    private (Node, Exception) DecodeTemplateTail(int offset) => Template(offset, static (f, text, rawText, flags) => f.NewTemplateTail(text, rawText, flags));
}

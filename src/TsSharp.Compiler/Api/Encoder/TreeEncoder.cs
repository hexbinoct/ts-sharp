// Ported from TypeScript v7.1.2: tsc/internal/api/encoder/encoder.go and stringtable.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.SpanMapping;
using Kind = TsSharp.Ast.Kind;

namespace TsSharp.Api.Encoder;

public static class EncoderUtil
{
    /// <summary>The nodes of a source file by their index in its binary form, without making that form.</summary>
    public static NodeIndexTable BuildNodeIndexTable(SourceFile sourceFile) => new TreeEncoder(sourceFile, sourceFile, indexOnly: true).Run().Table;

    public static NodeIndexTable GetNodeIndexTable(SourceFile sourceFile) => sourceFile.GetOrComputeData(NodeIndexTable.Key, BuildNodeIndexTable);

    /// <summary>A source file in its binary form.</summary>
    public static EncodedTree EncodeSourceFile(SourceFile sourceFile)
    {
        bool hasTable = sourceFile.TryGetData(NodeIndexTable.Key, out NodeIndexTable table);
        EncodedTree tree = new TreeEncoder(sourceFile, sourceFile, table).Run();
        if (!hasTable)
        {
            table = tree.Table;
            tree.Table = sourceFile.GetOrComputeData(NodeIndexTable.Key, _ => table);
        }
        return tree;
    }

    /// <summary>
    /// Any node and what is below it in the binary form. The source file is where the JSDoc of the nodes is; without one,
    /// there is none.
    /// </summary>
    public static EncodedTree EncodeNode(Node node, SourceFile sourceFile) => new TreeEncoder(node, sourceFile).Run();

    /// <summary>SourceFileHash returns the 128-bit content hash for a source file as a hex string.</summary>
    public static string SourceFileHash(SourceFile sourceFile) => sourceFile.Hash.ToString("x32");
}

/// <summary>
/// One walk of a tree. PERF: Go asks four generated functions about each node (the type of its data, its bits, its mask,
/// its strings) and then lets VisitEachChild call back through a visitor. Here one generated method per kind of node
/// (<see cref="Contents"/>) does all of it. The records go into chunks from the pool, which don't move when more are needed.
/// </summary>
internal sealed partial class TreeEncoder
{
    private const uint StringData = Format.NodeDataTypeString;
    private const uint ExtendedData = Format.NodeDataTypeExtendedData;

    private readonly Node _root;
    private readonly SourceFile _sourceFile; // may be null
    private readonly bool _isIndexOnly;
    private readonly EncodedTree _tree = new();
    private readonly string _text = ""; // empty unless the root is a source file
    private readonly PositionMap _positionMap;
    private NodeRecord[] _chunk; // the one that is being filled
    private Node[] _table; // null if the caller has it
    private int _tableCount;
    private int _count; // of nodes and lists so far, that is also the index of the last one, after the empty record 0
    private uint _parent;
    private int _previous;
    // The nodes that the metadata of a source file refers to, and their kinds: most nodes need no look into the table.
    private Dictionary<Node, uint> _referenced;
    private readonly bool[] _referencedKinds = new bool[(int)Kind.Count];

    public TreeEncoder(Node root, SourceFile sourceFile, NodeIndexTable table = null, bool indexOnly = false)
    {
        _root = root;
        _sourceFile = sourceFile;
        _isIndexOnly = indexOnly;
        _tree.Table = table;
        if (table == null)
        {
            _table = new Node[Math.Max(sourceFile?.NodeCount + 1 ?? 0, 16)];
        }
        if (root.Kind == Kind.SourceFile && !indexOnly)
        {
            _text = _tree.FileText = sourceFile.Text();
            _positionMap = sourceFile.GetPositionMap();
            _tree.FileTextLength = _positionMap.UTF16ToUTF8(_text.Length);
            _tree.Hash = sourceFile.Hash;
            ExternalModuleIndicatorOptions options = sourceFile.ParseOptions().ExternalModuleIndicatorOptions;
            _tree.ParseOptions = (options.JSX ? 1u : 0) | (options.Force ? 2u : 0);
        }
    }

    public EncodedTree Run()
    {
        try
        {
            if (_root.Kind == Kind.SourceFile && !_isIndexOnly)
            {
                CollectReferenced(Unsafe.As<SourceFile>(_root));
            }
            _count = -1;
            Append(null, 0, 0, 0, 0);
            Visit(_root);
            if (_root.Kind == Kind.SourceFile && !_isIndexOnly)
            {
                AddReferences(Unsafe.As<SourceFile>(_root));
            }
        }
        catch
        {
            _tree.Dispose();
            throw;
        }
        _tree.NodeCount = _count + 1;
        _tree.Table ??= new NodeIndexTable(_table, _tableCount);
        return _tree;
    }

    // ---- records ------------------------------------------------------------------------------------------------

    private ref NodeRecord Record(int index) => ref _tree.Nodes[index >> EncodedTree.ChunkBits][index & (EncodedTree.ChunkSize - 1)];

    /// <summary>Adds a node or a list as the next child of the current parent.</summary>
    private int Append(Node node, uint kind, int pos, int end, uint flags, uint data = 0)
    {
        int index = ++_count;
        if (_table != null)
        {
            if (_tableCount == _table.Length)
            {
                Array.Resize(ref _table, (int)Math.Min(Array.MaxLength, _table.Length * 3L / 2));
            }
            _table[_tableCount++] = node;
        }
        if (_isIndexOnly)
        {
            return index;
        }
        int inChunk = index & (EncodedTree.ChunkSize - 1);
        if (inChunk == 0 || inChunk == _chunk.Length)
        {
            NextChunk(inChunk);
        }
        if (_previous != 0)
        {
            Record(_previous).Next = (uint)index;
        }
        ref NodeRecord record = ref _chunk[inChunk];
        record.Kind = kind;
        record.Pos = (uint)pos;
        record.End = (uint)end;
        record.Next = 0;
        record.Parent = _parent;
        record.Data = data;
        record.Flags = flags;
        return index;
    }

    /// <summary>The first chunk grows, so that a small tree takes a small one.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void NextChunk(int used)
    {
        if (used != 0)
        {
            NodeRecord[] larger = BufferPool<NodeRecord>.Rent(Math.Min(used * 4, EncodedTree.ChunkSize));
            _chunk.AsSpan(0, used).CopyTo(larger);
            BufferPool<NodeRecord>.Return(_chunk);
            _tree.Nodes[^1] = _chunk = larger;
            return;
        }
        int size = EncodedTree.ChunkSize;
        if (_count == 0)
        {
            size = Math.Clamp((_sourceFile != null && _root.Kind == Kind.SourceFile ? _sourceFile.NodeCount : 0) + 2, 64, size);
        }
        _chunk = BufferPool<NodeRecord>.Rent(size);
        _tree.Nodes.Add(_chunk);
    }

    private void Child(Node node) => Visit(node);

    private void Visit(Node node)
    {
        int index = Append(node, (uint)node.Kind, node.Pos(), node.End(), (uint)node.Flags);
        if (_referenced != null && _referencedKinds[(int)node.Kind] && _referenced.ContainsKey(node))
        {
            _referenced[node] = (uint)index;
        }
        uint parent = _parent;
        _parent = (uint)index;
        _previous = 0;
        uint data = Contents(node);
        if (_sourceFile != null && (node.Flags & NodeFlags.HasJSDoc) != 0)
        {
            Nodes(node.JSDoc(_sourceFile));
        }
        if (!_isIndexOnly)
        {
            Record(index).Data = data;
        }
        _parent = parent;
        _previous = index;
    }

    private void List(NodeList list)
    {
        int index = Append(null, Format.SyntaxKindNodeList, list.Pos(), list.End(), list.HasTrailingComma() ? 1u : 0u, (uint)(list.Nodes?.Length ?? 0));
        uint parent = _parent;
        _parent = (uint)index;
        _previous = 0;
        Nodes(list.Nodes);
        _parent = parent;
        _previous = index;
    }

    private void Nodes(Node[] nodes)
    {
        foreach (Node node in nodes ?? [])
        {
            Visit(node);
        }
    }

    // ---- strings ------------------------------------------------------------------------------------------------

    /// <summary>Adds the text of a node and returns its index.</summary>
    private uint AddString(string text, Node node)
    {
        if (_isIndexOnly)
        {
            return 0;
        }
        int end = node.End();
        if (end > node.Pos() && end <= _text.Length)
        {
            // Trivia comes before a node, so the text of one that is written as it is ends where the node does, but for
            // the quote.
            end -= node.Kind is Kind.StringLiteral or Kind.TemplateTail or Kind.NoSubstitutionTemplateLiteral ? 1 : 0;
            int start = end - text.Length;
            // DIVERGENCE: Go panics on a text that is longer than what is in front of its end, which only a changed tree has.
            if (start >= 0 && _text.AsSpan(start, text.Length).SequenceEqual(text))
            {
                // UTF16: offsets into the strings are bytes.
                return AddOffsets(_positionMap.UTF16ToUTF8(start), _positionMap.UTF16ToUTF8(end));
            }
        }
        if (node.Kind == Kind.Identifier && text.StartsWith(AstUtil.InternalSymbolNamePrefixChar))
        {
            // UTF16: the name of an internal symbol, as declarations made of one have it. Go's prefix is this one byte.
            int prefix = _tree.FileTextLength + _tree.OtherStrings.Length;
            _tree.OtherStrings.Reserve(1)[0] = 0xFE;
            _tree.OtherStrings.Advance(1);
            return AddOffsets(prefix, prefix + 1 + _tree.OtherStrings.Text(text.AsSpan(1)));
        }
        return AddString(text);
    }

    /// <summary>Adds a text that isn't in the file.</summary>
    private uint AddString(string text)
    {
        int start = _tree.FileTextLength + _tree.OtherStrings.Length;
        return AddOffsets(start, start + _tree.OtherStrings.Text(text));
    }

    /// <summary>The index of a string is that of its first offset, not of the pair.</summary>
    private uint AddOffsets(int start, int end)
    {
        uint index = (uint)_tree.StringOffsets.Length / 4;
        Span<byte> to = _tree.StringOffsets.Reserve(8);
        BinaryPrimitives.WriteUInt32LittleEndian(to, (uint)start);
        BinaryPrimitives.WriteUInt32LittleEndian(to[4..], (uint)end);
        _tree.StringOffsets.Advance(8);
        return index;
    }

    // ---- extended data ------------------------------------------------------------------------------------------

    private uint AddStringLiteralData(StringLiteral n) => AddLiteral(n, n.Text, (uint)n.TokenFlags);

    private uint AddNumericLiteralData(NumericLiteral n) => AddLiteral(n, n.Text, (uint)n.TokenFlags);

    private uint AddBigIntLiteralData(BigIntLiteral n) => AddLiteral(n, n.Text, (uint)n.TokenFlags);

    private uint AddRegularExpressionLiteralData(RegularExpressionLiteral n) => AddLiteral(n, n.Text, (uint)n.TokenFlags);

    private uint AddNoSubstitutionTemplateLiteralData(NoSubstitutionTemplateLiteral n) => AddLiteral(n, n.Text, (uint)n.TemplateFlags);

    private uint AddTemplateHeadData(TemplateHead n) => AddTemplate(n, n.Text, n.RawText, (uint)n.TemplateFlags);

    private uint AddTemplateMiddleData(TemplateMiddle n) => AddTemplate(n, n.Text, n.RawText, (uint)n.TemplateFlags);

    private uint AddTemplateTailData(TemplateTail n) => AddTemplate(n, n.Text, n.RawText, (uint)n.TemplateFlags);

    private uint AddLiteral(Node node, string text, uint flags)
    {
        uint offset = (uint)_tree.ExtendedData.Length;
        if (!_isIndexOnly)
        {
            _tree.ExtendedData.UInt32(AddString(text, node));
            _tree.ExtendedData.UInt32(flags);
        }
        return offset;
    }

    private uint AddTemplate(Node node, string text, string rawText, uint flags)
    {
        uint offset = (uint)_tree.ExtendedData.Length;
        if (!_isIndexOnly)
        {
            _tree.ExtendedData.UInt32(AddString(text, node));
            _tree.ExtendedData.UInt32(AddString(rawText, node));
            _tree.ExtendedData.UInt32(flags);
        }
        return offset;
    }

    private static uint AddSyntheticExpressionData(SyntheticExpression _) =>
        // SyntheticExpression is an internal compiler node that is never part of a parsed AST.
        // It should never be encoded.
        throw new InvalidOperationException("SyntheticExpression should never be encoded");

    /// <summary>The offsets of what refers to nodes; they are filled in after the walk.</summary>
    private const int ReferencesOffset = 32;

    private uint AddSourceFileData(SourceFile file)
    {
        if (_isIndexOnly)
        {
            return 0;
        }
        // The text itself. Go: strs.add with the kind of a source file.
        uint text = AddOffsets(0, _tree.FileTextLength);
        uint originalText = file.OriginalText() == file.Text() ? text : AddString(file.OriginalText());
        uint fileName = AddString(file.FileName().AsString());
        uint path = AddString((string)file.PathKey());
        uint referencedFiles = AddFileReferences(file.ReferencedFiles);
        uint typeReferences = AddFileReferences(file.TypeReferenceDirectives);
        uint libReferences = AddFileReferences(file.LibReferenceDirectives);
        uint spanMap = AddSpanMap(file.SpanMap());
        uint supplementalNames = AddStrings(file.SupplementalSourceFiles()?.Select(f => f.FileName().AsString()).ToArray());
        uint canonicalName = file.CanonicalSourceFile() is { } canonical ? AddString(canonical.FileName().AsString()) : Format.NoStructuredData;
        uint contentMapper = file.ContentMapper() is { Length: > 0 } mapper ? AddString(mapper) : Format.NoStructuredData;
        uint virtualName = file.VirtualFileName().AsString() is { Length: > 0 } name ? AddString(name) : Format.NoStructuredData;
        uint directives = AddDiagnosticDirectives(file.DiagnosticDirectives());

        foreach (uint value in (ReadOnlySpan<uint>)[
            text, fileName, path, (uint)file.LanguageVariant, (uint)file.ScriptKind, referencedFiles, typeReferences, libReferences,
            Format.NoStructuredData, Format.NoStructuredData, Format.NoStructuredData, 0, 0, // see AddReferences
            originalText, spanMap, supplementalNames, canonicalName, contentMapper, virtualName, directives])
        {
            _tree.ExtendedData.UInt32(value);
        }
        return 0;
    }

    private void CollectReferenced(SourceFile file)
    {
        void Add(Node node)
        {
            if (node != null && node != _root)
            {
                (_referenced ??= [])[node] = 0;
                _referencedKinds[(int)node.Kind] = true;
            }
        }

        foreach (Node import in file.Imports() ?? [])
        {
            Add(import);
        }
        foreach (Node augmentation in file.ModuleAugmentations ?? [])
        {
            Add(augmentation);
        }
        Add(file.ExternalModuleIndicator);
        Add(file.CommonJSModuleIndicator);
    }

    private void AddReferences(SourceFile file)
    {
        uint Index(Node node) => node == null || node == _root ? 0 : _referenced[node];

        uint AddIndices(IReadOnlyCollection<Node> nodes)
        {
            if (nodes is null or { Count: 0 })
            {
                return Format.NoStructuredData;
            }
            uint offset = (uint)_tree.StructuredData.Length;
            _tree.StructuredData.PackArray(nodes.Count);
            foreach (Node node in nodes)
            {
                _tree.StructuredData.PackUInt(Index(node));
            }
            return offset;
        }

        // The extended data of the file is the first.
        Span<byte> data = _tree.ExtendedData.Written[ReferencesOffset..];
        BinaryPrimitives.WriteUInt32LittleEndian(data, AddIndices(file.Imports()));
        BinaryPrimitives.WriteUInt32LittleEndian(data[4..], AddIndices(file.ModuleAugmentations));
        BinaryPrimitives.WriteUInt32LittleEndian(data[8..], AddStrings(file.AmbientModuleNames));
        BinaryPrimitives.WriteUInt32LittleEndian(data[12..], file.ExternalModuleIndicator == _root ? 1 : Index(file.ExternalModuleIndicator));
        BinaryPrimitives.WriteUInt32LittleEndian(data[16..], Index(file.CommonJSModuleIndicator));
    }

    // ---- structured data ----------------------------------------------------------------------------------------

    private uint AddFileReferences(List<FileReference> references)
    {
        if (references is null or { Count: 0 })
        {
            return Format.NoStructuredData;
        }
        ref ByteBuffer to = ref _tree.StructuredData;
        uint offset = (uint)to.Length;
        to.PackArray(references.Count);
        foreach (FileReference reference in references)
        {
            to.PackArray(5);
            to.PackUInt((uint)reference.Pos());
            to.PackUInt((uint)reference.End());
            to.PackString(reference.FileName);
            to.PackUInt((uint)reference.ResolutionMode);
            to.PackBool(reference.Preserve);
        }
        return offset;
    }

    private uint AddStrings(IReadOnlyCollection<string> strings)
    {
        if (strings is null or { Count: 0 })
        {
            return Format.NoStructuredData;
        }
        uint offset = (uint)_tree.StructuredData.Length;
        _tree.StructuredData.PackArray(strings.Count);
        foreach (string text in strings)
        {
            _tree.StructuredData.PackString(text);
        }
        return offset;
    }

    private uint AddSpanMap(SpanMap map)
    {
        if (map == null)
        {
            return Format.NoStructuredData;
        }
        ref ByteBuffer to = ref _tree.StructuredData;
        uint offset = (uint)to.Length;
        to.PackArray(map.segments.Length);
        foreach (Segment segment in map.segments)
        {
            to.PackArray(segment.Features == Feature.All ? 5 : 6);
            to.PackUInt((uint)segment.VirtualStart);
            to.PackUInt((uint)(segment.VirtualEnd - segment.VirtualStart));
            to.PackUInt((uint)segment.OriginalStart);
            to.PackUInt((uint)(segment.OriginalEnd - segment.OriginalStart));
            to.PackUInt((uint)segment.Kind);
            if (segment.Features != Feature.All)
            {
                to.PackUInt((uint)segment.Features);
            }
        }
        return offset;
    }

    private uint AddDiagnosticDirectives(MappedDiagnosticDirective[] directives)
    {
        if (directives is null or { Length: 0 })
        {
            return Format.NoStructuredData;
        }
        ref ByteBuffer to = ref _tree.StructuredData;
        uint offset = (uint)to.Length;
        to.PackArray(directives.Length);
        foreach (MappedDiagnosticDirective directive in directives)
        {
            to.PackArray(6);
            to.PackUInt((uint)directive.OriginalRange.Pos);
            to.PackUInt((uint)directive.OriginalRange.Len);
            to.PackUInt((uint)directive.VirtualRange.Pos);
            to.PackUInt((uint)directive.VirtualRange.Len);
            to.PackUInt((uint)directive.Policy);
            to.PackUInt((uint)directive.UnusedCode);
        }
        return offset;
    }
}

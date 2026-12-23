// Ported from TypeScript v7.1.2: tsc/internal/api/encoder/encoder_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Baselines.Infrastructure;
using TsSharp.Core;
using TsSharp.Tests.Parsing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Api.Encoder;

using Format = TsSharp.Api.Encoder.Format;

public sealed class EncoderTests
{
    private const string Code = "import { bar } from \"bar\";\nexport function foo<T, U>(a: string, b: string): any {}\nfoo();";

    internal static SourceFile Parse(string text, string fileName = "/test.ts") => ParseTestUtil.Parse(fileName, text);

    internal static byte[] Encode(SourceFile file)
    {
        using EncodedTree tree = EncoderUtil.EncodeSourceFile(file);
        byte[] bytes = tree.ToArray();
        Assert.Equal(tree.Length, bytes.Length);
        return bytes;
    }

    internal static byte[] Encode(Node node, SourceFile file)
    {
        using EncodedTree tree = EncoderUtil.EncodeNode(node, file);
        return tree.ToArray();
    }

    internal static uint ReadUint32(byte[] bytes, long offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)offset));

    private static string EncodedString(byte[] bytes, uint index)
    {
        uint offsets = ReadUint32(bytes, Format.HeaderOffsetStringOffsets) + (index * 4);
        uint strings = ReadUint32(bytes, Format.HeaderOffsetStringData);
        return Encoding.UTF8.GetString(bytes[(int)(strings + ReadUint32(bytes, offsets))..(int)(strings + ReadUint32(bytes, offsets + 4))]);
    }

    [Fact]
    public void TestEncodeSourceFile()
    {
        Assert.Equal(64, Format.HeaderSize);
        Assert.Equal(28, Format.NodeSize);
        CheckBaseline("encodeSourceFile.txt", Code);
    }

    [Fact]
    public void TestEncodeSourceFileWithUnicodeEscapes() =>
        CheckBaseline("encodeSourceFileWithUnicodeEscapes.txt", """let a = "😃"; let b = "\ud83d\ude03"; let c = "\udc00\ud83d\ude03"; let d = "\ud83d\ud83d\ude03" """.TrimEnd());

    private static void CheckBaseline(string name, string code)
    {
        string root = ReferenceLocator.FindReference(ReferenceLocator.FindRepoRoot(), null);
        string expected = File.ReadAllText(Path.Combine(root, "tsc", "testdata", "baselines", "reference", "api", name));
        Assert.Equal(expected, FormatEncodedSourceFile(Encode(Parse(code))));
    }

    [Fact]
    public void TestEncodeContentMapperSourceFileMetadata()
    {
        Assert.Equal(10, Format.ProtocolVersion);
        // Go gives this file, whose name has no extension of ours, the kind of a TypeScript file.
        SourceFile sourceFile = TsSharp.Parsing.ParserUtil.ParseSourceFile(ParseTestUtil.Options("/component.vue"), "😀virtual", ScriptKind.TS);
        sourceFile.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            OriginalText = "😀original",
            ContentMapper = "mapper@1.0.0",
            VirtualFileName = TsPathUtil.RootedFilePathFromNormalized("/component.vue.ts"),
            DiagnosticDirectives =
            [
                new MappedDiagnosticDirective
                {
                    // UTF16: Go's are 4 to 5 and 4 to 11, in bytes.
                    OriginalRange = new TextRange(2, 3),
                    VirtualRange = new TextRange(2, 9),
                    Policy = MappedDiagnosticDirectivePolicy.Expect,
                    UnusedCode = 2578,
                    UnusedMessageText = "Unused framework directive.",
                    Source = "mapper",
                },
            ],
        });

        byte[] bytes = Encode(sourceFile);
        uint rootData = ReadUint32(bytes, ReadUint32(bytes, Format.HeaderOffsetNodes) + Format.NodeSize + Format.NodeOffsetData);
        uint extended = ReadUint32(bytes, Format.HeaderOffsetExtendedData) + (rootData & Format.NodeDataStringIndexMask);
        Assert.Equal("mapper@1.0.0", EncodedString(bytes, ReadUint32(bytes, extended + 68)));
        Assert.Equal("/component.vue.ts", EncodedString(bytes, ReadUint32(bytes, extended + 72)));
        uint directives = ReadUint32(bytes, Format.HeaderOffsetStructuredData) + ReadUint32(bytes, extended + 76);
        Assert.Equal(
            [
                0x91, // one directive
                0x96, // six-element tuple
                2, 1, // original range [2, 3) in UTF-16
                2, 7, // virtual range [2, 9) in UTF-16
                1, // expect policy
                0xcd, 10, 18, // unused diagnostic code 2578
            ],
            bytes[(int)directives..(int)(directives + 10)]);
    }

    [Fact]
    public void TestBuildNodeIndexTableMatchesEncode()
    {
        SourceFile sourceFile = Parse(Code);
        using EncodedTree tree = EncoderUtil.EncodeSourceFile(sourceFile);
        NodeIndexTable encodeTable = tree.Table;
        NodeIndexTable buildTable = EncoderUtil.BuildNodeIndexTable(sourceFile);
        Assert.NotSame(encodeTable, buildTable);
        Assert.Same(encodeTable, EncoderUtil.GetNodeIndexTable(sourceFile));

        // Both tables should have the same nodes at the same index, and find them again.
        Assert.Equal(encodeTable.Nodes.ToArray(), buildTable.Nodes.ToArray());
        for (int i = 0; i < encodeTable.Nodes.Length; i++)
        {
            if (encodeTable.Nodes[i] is { } node)
            {
                Assert.Equal((uint)i, encodeTable.GetIndex(node));
                Assert.Equal((uint)i, buildTable.GetIndex(node));
            }
        }
        Assert.Equal(0u, buildTable.GetIndex(Parse("x").AsNode()));
    }

    // ---- not in Go ----------------------------------------------------------------------------------------------

    /// <summary>More nodes than a chunk has, and than the first guess, with the same result each time from pooled buffers.</summary>
    [Fact]
    public void TestLargeTree()
    {
        string code = string.Concat(Enumerable.Range(0, 20000).Select(i => $"let ä{i} = [{i}, 'ö{i}'];\n"));
        SourceFile file = Parse(code);
        byte[] first = Encode(file);
        Assert.Equal(first, Encode(file));
        (SourceFile decoded, Exception err) = DecoderUtil.DecodeSourceFile(first);
        Assert.Null(err);
        Assert.Equal(code, decoded.Text());
        Assert.Equal(20000, decoded.Statements.Nodes.Length);
    }

    /// <summary>Half a surrogate pair takes three bytes in Go's strings and comes back as it was.</summary>
    [Fact]
    public void TestWtf8()
    {
        // (No theory: the arguments of an attribute are UTF-8, which has no half pairs.)
        Test("a", "61");
        Test("\uD83D", "ED A0 BD");
        Test("x\uDE03\uD83Dy", "78 ED B8 83 ED A0 BD 79");
        Test("\uD83D\uDE03\uD7FF", "F0 9F 98 83 ED 9F BF");
        Test("", "");

        static void Test(string text, string expected)
        {
            byte[] bytes = new byte[StringUtil.MaxWtf8Length(text.Length)];
            int length = StringUtil.EncodeWtf8(text, bytes);
            Assert.Equal(expected, string.Join(' ', bytes.Take(length).Select(b => b.ToString("X2"))));
            Assert.Equal(length, StringUtil.Wtf8Length(text));
            Assert.Equal(text, StringUtil.DecodeWtf8(bytes.AsSpan(0, length)));
        }
    }

    [Fact]
    public void InternalSymbolNamesHaveGosPrefix()
    {
        // What symbolToParameterDeclaration makes of a symbol that is not a parameter.
        Node name = new NodeFactory().NewIdentifier(AstUtil.InternalSymbolNameGlobal);
        using EncodedTree tree = EncoderUtil.EncodeNode(name, null);
        byte[] encoded = tree.ToArray();
        int start = (int)ReadUint32(encoded, Format.HeaderOffsetStringData);
        Assert.Equal("\u00FEglobal", Encoding.Latin1.GetString(encoded, start, 7));
    }

    private static string FormatEncodedSourceFile(byte[] encoded)
    {
        var result = new StringBuilder();
        uint nodes = ReadUint32(encoded, Format.HeaderOffsetNodes);
        uint Field(long node, int field) => ReadUint32(encoded, nodes + (node * Format.NodeSize) + field);
        for (int i = 1; nodes + (i * Format.NodeSize) < encoded.Length; i++)
        {
            uint parent = Field(i, Format.NodeOffsetParent);
            for (uint p = parent; p != 0; p = Field(p, Format.NodeOffsetParent))
            {
                result.Append("  ");
            }
            uint kind = Field(i, Format.NodeOffsetKind);
            uint data = Field(i, Format.NodeOffsetData);
            result.Append(kind == Format.SyntaxKindNodeList ? "NodeList" : ((Kind)kind).String());
            if (kind == (uint)Kind.Identifier || (data & Format.NodeDataTypeMask) == Format.NodeDataTypeString)
            {
                result.Append($" \"{EncodedString(encoded, data & Format.NodeDataStringIndexMask)}\"");
            }
            // Go prints one byte of the next node.
            result.Append($" [{Field(i, Format.NodeOffsetPos)}, {Field(i, Format.NodeOffsetEnd)}), i={i}, next={(byte)Field(i, Format.NodeOffsetNext)}\n");
        }
        return result.ToString();
    }
}

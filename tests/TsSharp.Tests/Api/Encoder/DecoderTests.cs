// Ported from TypeScript v7.1.2: tsc/internal/api/encoder/decoder_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Tests.Parsing;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.Tests.Api.Encoder.EncoderTests;

namespace TsSharp.Tests.Api.Encoder;

using Format = TsSharp.Api.Encoder.Format;

public sealed class DecoderTests
{
    private static SourceFile RoundTrip(string code, string fileName = "/test.ts") => Decode(Encode(Parse(code, fileName)));

    private static SourceFile Decode(byte[] bytes)
    {
        (SourceFile decoded, Exception err) = DecoderUtil.DecodeSourceFile(bytes);
        Assert.Null(err);
        return decoded;
    }

    private static Node DecodeNodes(byte[] bytes)
    {
        (Node decoded, Exception err) = DecoderUtil.DecodeNodes(bytes);
        Assert.Null(err);
        return decoded;
    }

    private static NodeFactory Factory() => AstUtil.NewNodeFactory(default);

    [Fact]
    public void TestDecodeSourceFile_Basic()
    {
        SourceFile decoded = RoundTrip("let x = 1;");
        Assert.Equal(Kind.SourceFile, decoded.Kind);
        Assert.Equal("/test.ts", decoded.FileName().AsString());
        Assert.Equal("let x = 1;", decoded.Text());
        Assert.NotNull(decoded.Statements);
        Assert.NotNull(decoded.EndOfFileToken);
    }

    [Fact]
    public void TestDecodeSourceFile_SynthesizedRanges()
    {
        byte[] bytes = Encode(Parse("foo();"));
        for (int offset = (int)ReadUint32(bytes, Format.HeaderOffsetNodes) + Format.NodeSize; offset < bytes.Length; offset += Format.NodeSize)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + Format.NodeOffsetPos), -1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + Format.NodeOffsetEnd), -1);
        }
        SourceFile decoded = Decode(bytes);
        var synthesized = new TextRange(-1, -1);
        Assert.Equal(synthesized, decoded.Loc);
        Assert.Equal(synthesized, decoded.Statements.Loc);
        Assert.Equal(synthesized, decoded.Statements.Nodes[0].Loc);
        Assert.Equal(synthesized, decoded.EndOfFileToken.Loc);
    }

    [Theory]
    [InlineData("/test.json", """{"x": 1}""")]
    [InlineData("/test.jsx", "const x = <div />;")]
    [InlineData("/test.d.ts", "declare const x: number;")]
    public void TestDecodeSourceFile_Metadata(string fileName, string code)
    {
        SourceFile sourceFile = Parse(code, fileName);
        SourceFile decoded = Decode(Encode(sourceFile));
        Assert.Equal(sourceFile.ScriptKind, decoded.ScriptKind);
        Assert.Equal(sourceFile.LanguageVariant, decoded.LanguageVariant);
        Assert.Equal(sourceFile.IsDeclarationFile, decoded.IsDeclarationFile);
    }

    [Fact]
    public void TestDecodeSourceFileRejectsInvalidFileName()
    {
        var name = TsPathUtil.RootedFilePathFromNormalized("/Test.ts");
        var options = new SourceFileParseOptions { FileName = name, PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseInsensitive, (RootedPath)name) };
        byte[] bytes = Encode(TsSharp.Parsing.ParserUtil.ParseSourceFile(options, "", ScriptKind.TS));
        int index = bytes.AsSpan().IndexOf("/Test.ts"u8);
        Assert.True(index >= 0);
        "Test/.ts"u8.CopyTo(bytes.AsSpan(index));
        (_, Exception err) = DecoderUtil.DecodeSourceFile(bytes);
        Assert.Contains("invalid source file name \"Test/.ts\"", err.Message);
    }

    [Theory]
    [InlineData(1u, 0u)] // reversed
    [InlineData(0u, 2u)] // past string data
    [InlineData(0u, uint.MaxValue)] // past buffer
    [InlineData(uint.MaxValue, uint.MaxValue)] // start past buffer
    public void TestDecodeNodesRejectsInvalidStringOffsets(uint start, uint end)
    {
        byte[] bytes = Encode(Factory().NewIdentifier("x"), null);
        int offset = (int)ReadUint32(bytes, Format.HeaderOffsetStringOffsets);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), start);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 4), end);
        (_, Exception err) = DecoderUtil.DecodeNodes(bytes);
        Assert.Contains("invalid string offsets", err.Message);
    }

    [Fact]
    public void TestDecodeNodesRejectsInvalidStringIndices()
    {
        NodeFactory factory = Factory();
        SourceFile sourceFile = Parse("");
        foreach ((Node node, int strings) in ((Node, int)[])[
            (factory.NewIdentifier("x"), 1),
            (factory.NewStringLiteral("x", 0), 1),
            (factory.NewNumericLiteral("1", 0), 1),
            (factory.NewBigIntLiteral("1n", 0), 1),
            (factory.NewRegularExpressionLiteral("/x/", 0), 1),
            (factory.NewNoSubstitutionTemplateLiteral("x", 0), 1),
            (factory.NewTemplateHead("x", "x", 0), 2),
            (factory.NewTemplateMiddle("x", "x", 0), 2),
            (factory.NewTemplateTail("x", "x", 0), 2),
            (sourceFile, 3)])
        {
            for (int i = 0; i < strings; i++)
            {
                byte[] bytes = Encode(node, sourceFile);
                int dataOffset = (int)ReadUint32(bytes, Format.HeaderOffsetNodes) + Format.NodeSize + Format.NodeOffsetData;
                uint data = ReadUint32(bytes, dataOffset);
                if ((data & Format.NodeDataTypeMask) == Format.NodeDataTypeString)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dataOffset), data | Format.NodeDataStringIndexMask);
                }
                else
                {
                    int extended = (int)(ReadUint32(bytes, Format.HeaderOffsetExtendedData) + (data & Format.NodeDataStringIndexMask));
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(extended + (i * 4)), uint.MaxValue);
                }
                (_, Exception err) = DecoderUtil.DecodeNodes(bytes);
                Assert.Contains("invalid string index", err.Message);
            }
        }
    }

    [Fact]
    public void TestDecodeSourceFile_Statements()
    {
        SourceFile decoded = RoundTrip("let a = 1;\nlet b = 2;\nlet c = 3;");
        Assert.Equal([Kind.VariableStatement, Kind.VariableStatement, Kind.VariableStatement], decoded.Statements.Nodes.ToArray().Select(s => s.Kind));
    }

    private static VariableDeclaration FirstDeclaration(SourceFile file) =>
        file.Statements.Nodes[0].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0].AsVariableDeclaration();

    [Fact]
    public void TestDecodeSourceFile_VariableDeclaration()
    {
        SourceFile decoded = RoundTrip("let x = 1;");
        Assert.Single(decoded.Statements.Nodes[0].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes.ToArray());
        VariableDeclaration declaration = FirstDeclaration(decoded);
        Assert.Equal(Kind.Identifier, declaration.Name().Kind);
        Assert.Equal("x", declaration.Name().AsIdentifier().Text);
        Assert.Equal(Kind.NumericLiteral, declaration.Initializer.Kind);
        Assert.Equal("1", declaration.Initializer.AsNumericLiteral().Text);
    }

    [Theory]
    [InlineData("const x = 1;", NodeFlags.Const)]
    [InlineData("let x = 1;", NodeFlags.Let)]
    [InlineData("var x = 1;", NodeFlags.None)]
    public void TestDecodeSourceFile_VariableDeclarationListFlags(string code, NodeFlags expected)
    {
        Node list = RoundTrip(code).Statements.Nodes[0].AsVariableStatement().DeclarationList;
        Assert.Equal(expected, list.Flags & (NodeFlags.Let | NodeFlags.Const));
    }

    [Fact]
    public void TestDecodeSourceFile_FunctionDeclaration()
    {
        FunctionDeclaration function = RoundTrip("function add(a: number, b: number): number { return a + b; }").Statements.Nodes[0].AsFunctionDeclaration();
        Assert.Equal("add", function.Name().AsIdentifier().Text);
        Assert.Equal(2, function.Parameters.Nodes.Length);
        Assert.NotNull(function.Type);
        Assert.NotNull(function.Body);
        ParameterDeclaration parameter = function.Parameters.Nodes[0].AsParameterDeclaration();
        Assert.Equal("a", parameter.Name().AsIdentifier().Text);
        Assert.NotNull(parameter.Type);
    }

    [Fact]
    public void TestDecodeSourceFile_ImportDeclaration()
    {
        ImportDeclaration import = RoundTrip("""import { bar } from "bar";""").Statements.Nodes[0].AsImportDeclaration();
        Assert.Equal("bar", import.ModuleSpecifier.AsStringLiteral().Text);
        NamedImports namedImports = import.ImportClause.AsImportClause().NamedBindings.AsNamedImports();
        Assert.Single(namedImports.Elements.Nodes.ToArray());
        Assert.Equal("bar", namedImports.Elements.Nodes[0].AsImportSpecifier().Name().AsIdentifier().Text);
    }

    [Fact]
    public void TestDecodeSourceFile_SourcePhaseImport()
    {
        ImportClause clause = RoundTrip("""import source a from "./a.wasm";""").Statements.Nodes[0].AsImportDeclaration().ImportClause.AsImportClause();
        Assert.Equal(Kind.SourceKeyword, clause.PhaseModifier);
        Assert.Equal("a", clause.Name().Text());
    }

    [Fact]
    public void TestDecodeSourceFile_IfStatement()
    {
        IfStatement statement = RoundTrip("if (true) { } else { }").Statements.Nodes[0].AsIfStatement();
        Assert.NotNull(statement.Expression);
        Assert.Equal(Kind.Block, statement.ThenStatement.Kind);
        Assert.Equal(Kind.Block, statement.ElseStatement.Kind);
    }

    [Fact]
    public void TestDecodeSourceFile_TemplateExpression()
    {
        TemplateExpression template = FirstDeclaration(RoundTrip("let x = `hello ${name} world`;")).Initializer.AsTemplateExpression();
        Assert.Equal("hello ", template.Head.AsTemplateHead().Text);
        Assert.Single(template.TemplateSpans.Nodes.ToArray());
        TemplateSpan span = template.TemplateSpans.Nodes[0].AsTemplateSpan();
        Assert.Equal(Kind.Identifier, span.Expression.Kind);
        Assert.Equal(" world", span.Literal.AsTemplateTail().Text);
    }

    [Fact]
    public void TestDecodeSourceFile_ExportModifier()
    {
        ModifierList modifiers = RoundTrip("export function foo() {}").Statements.Nodes[0].AsFunctionDeclaration().Modifiers();
        Assert.Equal([Kind.ExportKeyword], modifiers.Nodes.ToArray().Select(m => m.Kind));
    }

    [Fact]
    public void TestDecodeSourceFile_Positions()
    {
        SourceFile decoded = RoundTrip("let x = 1;");
        Assert.Equal((0, 10), (decoded.Pos(), decoded.End()));
    }

    [Theory]
    [MemberData(nameof(KindsAndCounts))]
    public void TestDecodeNodes_RawNodeLists(Kind kind, int count)
    {
        NodeFactory factory = Factory();
        Node[] children = Enumerable.Range(0, count).Select(i =>
        {
            Node name = factory.NewIdentifier(((char)('a' + i)).ToString());
            return kind == Kind.JSDocTypeLiteral
                ? factory.NewJSDocParameterOrPropertyTag(Kind.JSDocPropertyTag, factory.NewIdentifier("property"), name, false, null, true, null)
                : name;
        }).ToArray();
        byte[] bytes = Encode(kind == Kind.SyntaxList ? factory.NewSyntaxList(children) : factory.NewJSDocTypeLiteral(children, true), null);
        Node decoded = DecodeNodes(bytes);
        Node[] decodedChildren;
        if (kind == Kind.SyntaxList)
        {
            decodedChildren = decoded.AsSyntaxList().Children;
        }
        else
        {
            decodedChildren = decoded.AsJSDocTypeLiteral().JSDocPropertyTags;
            Assert.True(decoded.AsJSDocTypeLiteral().IsArrayType);
        }
        Assert.Equal(children.Select(Name), decodedChildren.Select(Name));
        Assert.Equal(bytes, Encode(decoded, null));

        string Name(Node child) => (kind == Kind.JSDocTypeLiteral ? child.Name() : child).Text();
    }

    public static TheoryData<Kind, int> KindsAndCounts() => new()
    {
        { Kind.SyntaxList, 0 }, { Kind.SyntaxList, 1 }, { Kind.SyntaxList, 2 },
        { Kind.JSDocTypeLiteral, 0 }, { Kind.JSDocTypeLiteral, 1 }, { Kind.JSDocTypeLiteral, 2 },
    };

    [Fact]
    public void TestDecodeSourceFile_ClassDeclaration()
    {
        ClassDeclaration declaration = RoundTrip("class Foo { bar(): void {} }").Statements.Nodes[0].AsClassDeclaration();
        Assert.Equal("Foo", declaration.Name().AsIdentifier().Text);
        Assert.Equal([Kind.MethodDeclaration], declaration.Members.Nodes.ToArray().Select(m => m.Kind));
    }

    [Fact]
    public void TestDecodeNodes_SubtreeRoundTrip()
    {
        SourceFile file = Parse("function greet(name: string) { return `Hello, ${name}!`; }");
        Node decoded = DecodeNodes(Encode(file.Statements.Nodes[0], file));
        Assert.Equal(Kind.FunctionDeclaration, decoded.Kind);
        FunctionDeclaration function = decoded.AsFunctionDeclaration();
        Assert.Equal("greet", function.Name().AsIdentifier().Text);
        Assert.Single(function.Parameters.Nodes.ToArray());
        Assert.NotNull(function.Body);
    }

    [Fact]
    public void TestDecodeSourceFile_BinaryExpression()
    {
        BinaryExpression binary = FirstDeclaration(RoundTrip("let x = 1 + 2;")).Initializer.AsBinaryExpression();
        Assert.NotNull(binary.OperatorToken);
        Assert.Equal(Kind.NumericLiteral, binary.Left.Kind);
        Assert.Equal(Kind.NumericLiteral, binary.Right.Kind);
    }

    [Fact]
    public void TestDecodeSourceFile_KeywordExpressions()
    {
        // "this" must decode as KeywordExpression, not Token, or the printer panics
        Node expression = FirstDeclaration(RoundTrip("const x = this;")).Initializer;
        Assert.Equal(Kind.ThisKeyword, expression.Kind);
        Assert.IsType<KeywordExpression>(expression);
    }

    [Fact]
    public void TestDecodeSourceFile_EmptyModuleBlock()
    {
        ModuleBlock block = RoundTrip("namespace N { }").Statements.Nodes[0].AsModuleDeclaration().Body.AsModuleBlock();
        // Statements must be non-nil even when empty, otherwise the printer panics
        Assert.Empty(block.Statements.Nodes.ToArray());
    }

    [Fact]
    public void TestDecodeSourceFile_EmptyBlockAndParams()
    {
        FunctionDeclaration function = RoundTrip("function foo() {}").Statements.Nodes[0].AsFunctionDeclaration();
        Assert.Empty(function.Parameters.Nodes.ToArray());
        Assert.Empty(function.Body.AsBlock().Statements.Nodes.ToArray());
    }

    [Fact]
    public void TestDecodeSourceFile_ArrowFunctionEmptyParams()
    {
        ArrowFunction arrow = FirstDeclaration(RoundTrip("const f = () => {};")).Initializer.AsArrowFunction();
        Assert.Empty(arrow.Parameters.Nodes.ToArray());
        Assert.Empty(arrow.Body.AsBlock().Statements.Nodes.ToArray());
    }

    [Fact]
    public void TestDecodeSourceFile_FunctionExpressionEmptyParams() =>
        Assert.Empty(FirstDeclaration(RoundTrip("const f = function() {};")).Initializer.AsFunctionExpression().Parameters.Nodes.ToArray());

    private static Node SecondExpression(string code) => RoundTrip(code).Statements.Nodes[1].AsExpressionStatement().Expression;

    [Theory]
    [InlineData("let i = 0; i++;", Kind.PlusPlusToken)]
    [InlineData("let n = 5; n--;", Kind.MinusMinusToken)]
    public void TestDecodeSourceFile_PostfixUnaryOperator(string code, Kind expected)
    {
        PostfixUnaryExpression postfix = SecondExpression(code).AsPostfixUnaryExpression();
        Assert.Equal(expected, postfix.Operator);
        Assert.Equal(Kind.Identifier, postfix.Operand.Kind);
    }

    [Fact]
    public void TestDecodeSourceFile_PrefixUnaryOperator()
    {
        PrefixUnaryExpression prefix = SecondExpression("let x = true; !x;").AsPrefixUnaryExpression();
        Assert.Equal(Kind.ExclamationToken, prefix.Operator);
        Assert.Equal(Kind.Identifier, prefix.Operand.Kind);
    }

    [Fact]
    public void TestDecodeNodes_JSDocParameterTag()
    {
        SourceFile file = Parse("/**\n * @param {string} a\n * @param b {number}\n */\nfunction f(a, b) {}");
        Node[] tags = file.Statements.Nodes[0].JSDoc(file)[0].AsJSDoc().Tags.Nodes;
        Assert.Equal(2, tags.Length);
        for (int i = 0; i < tags.Length; i++)
        {
            var original = tags[i].AsJSDocParameterOrPropertyTag();
            var decoded = DecodeNodes(Encode(tags[i], file)).AsJSDocParameterOrPropertyTag();
            Assert.Equal(i == 1, decoded.IsNameFirst);
            Assert.Equal("param", decoded.TagName.Text());
            Assert.Equal(original.Name().Text(), decoded.Name().Text());
            Assert.Equal(Kind.JSDocTypeExpression, decoded.TypeExpression.Kind);
            Assert.Equal(original.TypeExpression.Type().Kind, decoded.TypeExpression.Type().Kind);
        }
    }
}

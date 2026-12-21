// Ported from TypeScript v7.1.2: tsc/internal/printer/printer_test.go (table-driven factory tests, name generation,
// transforms, synthetic comments, OmitTrailingSemicolon)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Tests.Parsing;
using TsSharp.Transformers;
using TsSharp.Transformers.TsTransforms;
using Xunit;

namespace TsSharp.Tests.Printing;

public partial class PrinterTests
{
    private static bool isBinaryOperator(Kind token)
    {
        switch (token)
        {
            case Kind.CommaToken:
            case Kind.LessThanToken:
            case Kind.GreaterThanToken:
            case Kind.LessThanEqualsToken:
            case Kind.GreaterThanEqualsToken:
            case Kind.EqualsEqualsToken:
            case Kind.EqualsEqualsEqualsToken:
            case Kind.ExclamationEqualsToken:
            case Kind.ExclamationEqualsEqualsToken:
            case Kind.PlusToken:
            case Kind.MinusToken:
            case Kind.AsteriskToken:
            case Kind.AsteriskAsteriskToken:
            case Kind.SlashToken:
            case Kind.PercentToken:
            case Kind.LessThanLessThanToken:
            case Kind.GreaterThanGreaterThanToken:
            case Kind.GreaterThanGreaterThanGreaterThanToken:
            case Kind.AmpersandToken:
            case Kind.BarToken:
            case Kind.CaretToken:
            case Kind.AmpersandAmpersandToken:
            case Kind.BarBarToken:
            case Kind.QuestionQuestionToken:
            case Kind.EqualsToken:
            case Kind.PlusEqualsToken:
            case Kind.MinusEqualsToken:
            case Kind.AsteriskEqualsToken:
            case Kind.AsteriskAsteriskEqualsToken:
            case Kind.SlashEqualsToken:
            case Kind.PercentEqualsToken:
            case Kind.LessThanLessThanEqualsToken:
            case Kind.GreaterThanGreaterThanEqualsToken:
            case Kind.GreaterThanGreaterThanGreaterThanEqualsToken:
            case Kind.AmpersandEqualsToken:
            case Kind.BarEqualsToken:
            case Kind.BarBarEqualsToken:
            case Kind.AmpersandAmpersandEqualsToken:
            case Kind.QuestionQuestionEqualsToken:
            case Kind.CaretEqualsToken:
            case Kind.InKeyword:
            case Kind.InstanceOfKeyword:
                return true;
        }
        return false;
    }

    private static Node makeSide(string label, Kind kind, NodeFactory factory)
    {
        if (kind == Kind.Identifier || kind == Kind.Unknown)
        {
            return factory.NewIdentifier(label);
        }
        if (kind == Kind.ArrowFunction)
        {
            return factory.NewArrowFunction(
                null, /*modifiers*/
                null, /*typeParameters*/
                factory.NewNodeList([]),
                null, /*returnType*/
                null, /*fullSignature*/
                factory.NewToken(Kind.EqualsGreaterThanToken),
                factory.NewBlock(factory.NewNodeList([]), false /*multiLine*/));
        }
        if (isBinaryOperator(kind))
        {
            return factory.NewBinaryExpression(
                null, /*modifiers*/
                factory.NewIdentifier(label + "l"),
                null, /*typeNode*/
                factory.NewToken(kind),
                factory.NewIdentifier(label + "r"));
        }
        throw new InvalidOperationException("unsupported kind");
    }

    // Go fields: left, operator, right, output (zero Kind = KindUnknown).
    public static TheoryData<Kind, Kind, Kind, string> ParenthesizeBinaryCases => new()
    {
        { Kind.Unknown, Kind.CommaToken, Kind.Unknown, "l, r" },
        { Kind.PlusToken, Kind.CommaToken, Kind.Unknown, "ll + lr, r" },
        { Kind.PlusToken, Kind.AsteriskToken, Kind.Unknown, "(ll + lr) * r" },
        { Kind.Unknown, Kind.AsteriskToken, Kind.PlusToken, "l * (rl + rr)" },
        { Kind.AsteriskToken, Kind.PlusToken, Kind.Unknown, "ll * lr + r" },
        { Kind.Unknown, Kind.PlusToken, Kind.AsteriskToken, "l + rl * rr" },
        { Kind.AsteriskToken, Kind.SlashToken, Kind.Unknown, "ll * lr / r" },
        { Kind.AsteriskAsteriskToken, Kind.SlashToken, Kind.Unknown, "ll ** lr / r" },
        { Kind.AsteriskToken, Kind.AsteriskAsteriskToken, Kind.Unknown, "(ll * lr) ** r" },
        { Kind.AsteriskAsteriskToken, Kind.AsteriskAsteriskToken, Kind.Unknown, "(ll ** lr) ** r" },
        { Kind.Unknown, Kind.AsteriskToken, Kind.AsteriskToken, "l * rl * rr" },
        { Kind.Unknown, Kind.BarToken, Kind.BarToken, "l | rl | rr" },
        { Kind.Unknown, Kind.AmpersandToken, Kind.AmpersandToken, "l & rl & rr" },
        { Kind.Unknown, Kind.CaretToken, Kind.CaretToken, "l ^ rl ^ rr" },
        { Kind.Unknown, Kind.AmpersandAmpersandToken, Kind.ArrowFunction, "l && (() => { })" },
    };

    [Theory]
    [MemberData(nameof(ParenthesizeBinaryCases))]
    public void ParenthesizeBinary(Kind left, Kind @operator, Kind right, string output)
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewBinaryExpression(
                        null, /*modifiers*/
                        makeSide("l", left, factory),
                        null, /*typeNode*/
                        factory.NewToken(@operator),
                        makeSide("r", right, factory))),
            ]), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), output + ";");
    }

    [Fact]
    public void NameGeneration()
    {
        var ec = PrinterUtil.NewEmitContext();
        var file = ec.Factory.NewSourceFile(fileParseOptions("/file.ts"), "", ec.Factory.NewNodeList([
            ec.Factory.NewVariableStatement(null, ec.Factory.NewVariableDeclarationList(
                ec.Factory.NewNodeList([
                    ec.Factory.NewVariableDeclaration(ec.Factory.NewTempVariable(), null, null, null),
                ]),
                NodeFlags.None)),
            ec.Factory.NewFunctionDeclaration(
                null,
                null,
                ec.Factory.NewIdentifier("f"),
                null,
                ec.Factory.NewNodeList([]),
                null,
                null,
                ec.Factory.NewBlock(ec.Factory.NewNodeList([
                    ec.Factory.NewVariableStatement(null, ec.Factory.NewVariableDeclarationList(
                        ec.Factory.NewNodeList([
                            ec.Factory.NewVariableDeclaration(ec.Factory.NewTempVariable(), null, null, null),
                        ]),
                        NodeFlags.None)),
                ]), true)),
        ]), ec.Factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(ec, file.AsSourceFile(), "var _a;\nfunction f() {\n    var _a;\n}");
    }

    private static SourceFile stripNonNullExpressions(EmitContext emitContext, SourceFile file)
    {
        NodeVisitor visitor = null;
        visitor = emitContext.NewNodeVisitor(node =>
        {
            switch (node.Kind)
            {
                case Kind.NonNullExpression:
                    node = node.Expression();
                    break;
                default:
                    node = node.VisitEachChild(visitor);
                    break;
            }
            return node;
        });
        return visitor.VisitSourceFile(file);
    }

    [Fact]
    public void NoTrailingCommaAfterTransform()
    {
        var file = ParseTestUtil.ParseTypeScript("[a!]", false /*jsx*/);
        var emitContext = PrinterUtil.NewEmitContext();

        file = stripNonNullExpressions(emitContext, file);

        EmitTestUtil.CheckEmit(emitContext, file.AsSourceFile(), "[a];");
    }

    [Fact]
    public void TrailingCommaAfterTransform()
    {
        var file = ParseTestUtil.ParseTypeScript("[a!,]", false /*jsx*/);
        var emitContext = PrinterUtil.NewEmitContext();

        file = stripNonNullExpressions(emitContext, file);

        EmitTestUtil.CheckEmit(emitContext, file.AsSourceFile(), "[a,];");
    }

    [Fact]
    public void PartiallyEmittedExpression()
    {
        var compilerOptions = new CompilerOptions();

        var file = ParseTestUtil.ParseTypeScript(@"return ((container.parent
    .left as PropertyAccessExpression)
    .expression as PropertyAccessExpression)
    .expression;".ReplaceLineEndings("\n"), false /*jsx*/);

        var emitContext = PrinterUtil.NewEmitContext();
        file = TsTransformsUtil.NewTypeEraserTransformer(new TransformOptions { CompilerOptions = compilerOptions, Context = emitContext }).TransformSourceFile(file);
        EmitTestUtil.CheckEmit(emitContext, file.AsSourceFile(), "return container.parent\n    .left\n    .expression\n    .expression;");
    }

    private static readonly List<(string name, SynthesizedComment comment, string operand)> s_syntheticLeadingCommentsTests = buildSyntheticLeadingCommentsTests();

    private static List<(string name, SynthesizedComment comment, string operand)> buildSyntheticLeadingCommentsTests()
    {
        var tests = new List<(string name, SynthesizedComment comment, string operand)>
        {
            ("inline", new SynthesizedComment { Kind = Kind.MultiLineCommentTrivia, Text = " comment " }, "/* comment */ x"),
            ("leading newline", new SynthesizedComment { Kind = Kind.MultiLineCommentTrivia, Text = " comment ", HasLeadingNewLine = true }, "(\n/* comment */ x)"),
            ("trailing newline", new SynthesizedComment { Kind = Kind.MultiLineCommentTrivia, Text = " comment ", HasTrailingNewLine = true }, "(/* comment */\nx)"),
            ("single line", new SynthesizedComment { Kind = Kind.SingleLineCommentTrivia, Text = " comment" }, "(\n// comment\nx)"),
        };
        foreach (var (name, text) in new[] { ("LF", "\n"), ("CR", "\r"), ("CRLF", "\r\n"), ("LS", "\u2028"), ("PS", "\u2029") })
        {
            tests.Add((name, new SynthesizedComment { Kind = Kind.MultiLineCommentTrivia, Text = " first" + text + "second " }, "(/* first\nsecond */ x)"));
        }
        return tests;
    }

    public static TheoryData<string, string> SyntheticLeadingCommentsCases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var keyword in new[] { "return", "throw" })
            {
                foreach (var test in s_syntheticLeadingCommentsTests)
                {
                    data.Add(keyword, test.name);
                }
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(SyntheticLeadingCommentsCases))]
    public void SyntheticLeadingCommentsIntroducingNewLine(string keyword, string testName)
    {
        var test = s_syntheticLeadingCommentsTests.Find(t => t.name == testName);

        var emitContext = PrinterUtil.NewEmitContext();
        var operand = emitContext.Factory.NewIdentifier("x");
        emitContext.SetSyntheticLeadingComments(operand, [test.comment]);
        Node statement;
        if (keyword == "throw")
        {
            statement = emitContext.Factory.NewThrowStatement(operand);
        }
        else
        {
            statement = emitContext.Factory.NewReturnStatement(operand);
        }
        var p = PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF }, default(PrintHandlers), emitContext);
        Assert.Equal(keyword + " " + test.operand + ";", p.Emit(statement, null));
    }

    public static TheoryData<string, Kind, Kind, string, string> NullishCoalescingCases => new()
    {
        // inner ?? on left side of || or &&
        { "BarBarWithLeftQuestionQuestion", Kind.QuestionQuestionToken, Kind.BarBarToken, "left", "(a ?? b) || c;" },
        { "AmpersandAmpersandWithLeftQuestionQuestion", Kind.QuestionQuestionToken, Kind.AmpersandAmpersandToken, "left", "(a ?? b) && c;" },
        // inner ?? on right side of || or &&
        { "BarBarWithRightQuestionQuestion", Kind.QuestionQuestionToken, Kind.BarBarToken, "right", "a || (b ?? c);" },
        { "AmpersandAmpersandWithRightQuestionQuestion", Kind.QuestionQuestionToken, Kind.AmpersandAmpersandToken, "right", "a && (b ?? c);" },
        // inner || or && on left side of ??
        { "QuestionQuestionWithLeftBarBar", Kind.BarBarToken, Kind.QuestionQuestionToken, "left", "(a || b) ?? c;" },
        { "QuestionQuestionWithLeftAmpersandAmpersand", Kind.AmpersandAmpersandToken, Kind.QuestionQuestionToken, "left", "(a && b) ?? c;" },
        // inner || or && on right side of ??
        { "QuestionQuestionWithRightBarBar", Kind.BarBarToken, Kind.QuestionQuestionToken, "right", "a ?? (b || c);" },
        { "QuestionQuestionWithRightAmpersandAmpersand", Kind.AmpersandAmpersandToken, Kind.QuestionQuestionToken, "right", "a ?? (b && c);" },
    };

    [Theory]
    [MemberData(nameof(NullishCoalescingCases))]
    public void ParenthesizeBinaryExpressionMixingNullishCoalescing(string title, Kind innerOp, Kind outerOp, string side, string output)
    {
        _ = title;
        var factory = AstUtil.NewNodeFactory(default);
        var innerExpr = factory.NewBinaryExpression(
            null, /*modifiers*/
            factory.NewIdentifier("a"),
            null, /*typeNode*/
            factory.NewToken(innerOp),
            factory.NewIdentifier("b"));
        Node outerExpr;
        if (side == "left")
        {
            outerExpr = factory.NewBinaryExpression(
                null, /*modifiers*/
                innerExpr, /*left: (a innerOp b)*/
                null, /*typeNode*/
                factory.NewToken(outerOp),
                factory.NewIdentifier("c"));
        }
        else
        {
            outerExpr = factory.NewBinaryExpression(
                null, /*modifiers*/
                factory.NewIdentifier("a"),
                null, /*typeNode*/
                factory.NewToken(outerOp),
                innerExpr /*right: (b innerOp c)*/);
            // adjust identifiers for right side
            innerExpr.AsBinaryExpression().Left = factory.NewIdentifier("b");
            innerExpr.AsBinaryExpression().Right = factory.NewIdentifier("c");
        }
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(outerExpr),
            ]), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), output);
    }

    [Fact]
    public void OmitTrailingSemicolon()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var methodSignature = factory.NewMethodSignatureDeclaration(
            null, /*modifiers*/
            factory.NewIdentifier("m"),
            null, /*postfixToken*/
            null, /*typeParameters*/
            factory.NewNodeList(null),
            factory.NewKeywordTypeNode(Kind.VoidKeyword));
        var file = ParseTestUtil.ParseTypeScript("interface I {}", false);

        var defaultPrinter = PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF }, default(PrintHandlers), null);
        Assert.Equal("m(): void;", defaultPrinter.Emit(methodSignature, file));

        var omitPrinter = PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF, OmitTrailingSemicolon = true }, default(PrintHandlers), null);
        Assert.Equal("m(): void", omitPrinter.Emit(methodSignature, file));

        var forFile = ParseTestUtil.ParseTypeScript("for (;;) {}", false);
        var got = omitPrinter.EmitSourceFile(forFile);
        if (got.EndsWith('\n'))
        {
            got = got[..^1]; // Go: strings.TrimSuffix(..., "\n")
        }
        Assert.Equal("for (;;) { }", got);
    }
}

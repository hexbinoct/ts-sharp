// Ported from TypeScript v7.1.2: tsc/internal/printer/printer_test.go (tests that build synthesized trees with the
// factory: TestParenthesize*, TestEmitTrailingArrayHoles, ...)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Tests.Parsing;
using Xunit;

namespace TsSharp.Tests.Printing;

public partial class PrinterTests
{
    // Go: ast.SourceFileParseOptions{FileName: "/file.ts", PathKey: "/file.ts"}
    private static SourceFileParseOptions fileParseOptions(string fileName) => ParseTestUtil.Options(fileName);

    [Fact]
    public void ParenthesizeDecorator()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewClassDeclaration(
                    factory.NewModifierList(
                        [
                            factory.NewDecorator(
                                factory.NewBinaryExpression(
                                    null, /*modifiers*/
                                    factory.NewIdentifier("a"),
                                    null, /*typeNode*/
                                    factory.NewToken(Kind.PlusToken),
                                    factory.NewIdentifier("b")
                                )
                            ),
                        ]
                    ),
                    factory.NewIdentifier("C"),
                    null,
                    null,
                    factory.NewNodeList([])
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "@(a + b)\nclass C {\n}");
    }

    [Fact]
    public void ParenthesizeComputedPropertyName()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewClassDeclaration(
                    null, /*modifiers*/
                    factory.NewIdentifier("C"),
                    null, /*typeParameters*/
                    null, /*heritageClauses*/
                    factory.NewNodeList([
                        factory.NewPropertyDeclaration(
                            null, /*modifiers*/
                            factory.NewComputedPropertyName(
                                // will be parenthesized on emit:
                                factory.NewBinaryExpression(
                                    null, /*modifiers*/
                                    factory.NewIdentifier("a"),
                                    null, /*typeNode*/
                                    factory.NewToken(Kind.CommaToken),
                                    factory.NewIdentifier("b")
                                )
                            ),
                            null, /*postfixToken*/
                            null, /*typeNode*/
                            null /*initializer*/
                        ),
                    ])
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "class C {\n    [(a, b)];\n}");
    }

    [Fact]
    public void ParenthesizeArrayLiteral()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewArrayLiteralExpression(
                        factory.NewNodeList(
                            [
                                // will be parenthesized on emit:
                                factory.NewBinaryExpression(
                                    null, /*modifiers*/
                                    factory.NewIdentifier("a"),
                                    null, /*typeNode*/
                                    factory.NewToken(Kind.CommaToken),
                                    factory.NewIdentifier("b")
                                ),
                            ]
                        ),
                        false /*multiLine*/
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "[(a, b)];");
    }

    [Fact]
    public void ParenthesizePropertyAccess1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewPropertyAccessExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        null, /*questionDotToken*/
                        factory.NewIdentifier("c"),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b).c;");
    }

    [Fact]
    public void ParenthesizePropertyAccess2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewPropertyAccessExpression(
                        // will be parenthesized on emit:
                        factory.NewPropertyAccessExpression(
                            factory.NewIdentifier("a"),
                            factory.NewToken(Kind.QuestionDotToken),
                            factory.NewIdentifier("b"),
                            NodeFlags.OptionalChain
                        ),
                        null, /*questionDotToken*/
                        factory.NewIdentifier("c"),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a?.b).c;");
    }

    [Fact]
    public void ParenthesizePropertyAccess3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewPropertyAccessExpression(
                        // will be parenthesized on emit:
                        factory.NewNewExpression(
                            factory.NewIdentifier("a"),
                            null, /*typeArguments*/
                            null /*arguments*/
                        ),
                        null, /*questionDotToken*/
                        factory.NewIdentifier("b"),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(new a).b;");
    }

    [Fact]
    public void ParenthesizeElementAccess1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewElementAccessExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        null, /*questionDotToken*/
                        factory.NewIdentifier("c"),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b)[c];");
    }

    [Fact]
    public void ParenthesizeElementAccess2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewElementAccessExpression(
                        // will be parenthesized on emit:
                        factory.NewPropertyAccessExpression(
                            factory.NewIdentifier("a"),
                            factory.NewToken(Kind.QuestionDotToken),
                            factory.NewIdentifier("b"),
                            NodeFlags.OptionalChain
                        ),
                        null, /*questionDotToken*/
                        factory.NewIdentifier("c"),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a?.b)[c];");
    }

    [Fact]
    public void ParenthesizeElementAccess3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewElementAccessExpression(
                        // will be parenthesized on emit:
                        factory.NewNewExpression(
                            factory.NewIdentifier("a"),
                            null, /*typeArguments*/
                            null /*arguments*/
                        ),
                        null, /*questionDotToken*/
                        factory.NewIdentifier("b"),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(new a)[b];");
    }

    [Fact]
    public void ParenthesizeCall1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewCallExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        null, /*questionDotToken*/
                        null, /*typeArguments*/
                        factory.NewNodeList([]),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b)();");
    }

    [Fact]
    public void ParenthesizeCall2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewCallExpression(
                        // will be parenthesized on emit:
                        factory.NewPropertyAccessExpression(
                            factory.NewIdentifier("a"),
                            factory.NewToken(Kind.QuestionDotToken),
                            factory.NewIdentifier("b"),
                            NodeFlags.OptionalChain
                        ),
                        null, /*questionDotToken*/
                        null, /*typeArguments*/
                        factory.NewNodeList([]),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a?.b)();");
    }

    [Fact]
    public void ParenthesizeCall3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewCallExpression(
                        // will be parenthesized on emit:
                        factory.NewNewExpression(
                            factory.NewIdentifier("C"),
                            null, /*typeArguments*/
                            null /*arguments*/
                        ),
                        null, /*questionDotToken*/
                        null, /*typeArguments*/
                        factory.NewNodeList([]),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(new C)();");
    }

    [Fact]
    public void ParenthesizeCall4()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewCallExpression(
                        factory.NewIdentifier("a"),
                        null, /*questionDotToken*/
                        null, /*typeArguments*/
                        factory.NewNodeList([
                            factory.NewBinaryExpression(
                                null, /*modifiers*/
                                factory.NewIdentifier("b"),
                                null, /*typeNode*/
                                factory.NewToken(Kind.CommaToken),
                                factory.NewIdentifier("c")
                            ),
                        ]),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "a((b, c));");
    }

    [Fact]
    public void ParenthesizeNew1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewNewExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        null, /*typeArguments*/
                        factory.NewNodeList([])
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "new (a, b)();");
    }

    [Fact]
    public void ParenthesizeNew2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewNewExpression(
                        // will be parenthesized on emit:
                        factory.NewCallExpression(
                            factory.NewIdentifier("C"),
                            null, /*questionDotToken*/
                            null, /*typeArguments*/
                            factory.NewNodeList([]),
                            NodeFlags.None
                        ),
                        null, /*typeArguments*/
                        null /*arguments*/
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "new (C());");
    }

    [Fact]
    public void ParenthesizeNew3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewNewExpression(
                        factory.NewIdentifier("C"),
                        null, /*typeArguments*/
                        factory.NewNodeList([
                            factory.NewBinaryExpression(
                                null, /*modifiers*/
                                factory.NewIdentifier("a"),
                                null, /*typeNode*/
                                factory.NewToken(Kind.CommaToken),
                                factory.NewIdentifier("b")
                            ),
                        ])
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "new C((a, b));");
    }

    [Fact]
    public void ParenthesizeTaggedTemplate1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewTaggedTemplateExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        null, /*questionDotToken*/
                        null, /*typeArguments*/
                        factory.NewNoSubstitutionTemplateLiteral("", TokenFlags.None),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b) ``;");
    }

    [Fact]
    public void ParenthesizeTaggedTemplate2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewTaggedTemplateExpression(
                        // will be parenthesized on emit:
                        factory.NewPropertyAccessExpression(
                            factory.NewIdentifier("a"),
                            factory.NewToken(Kind.QuestionDotToken),
                            factory.NewIdentifier("b"),
                            NodeFlags.OptionalChain
                        ),
                        null, /*questionDotToken*/
                        null, /*typeArguments*/
                        factory.NewNoSubstitutionTemplateLiteral("", TokenFlags.None),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a?.b) ``;");
    }

    [Fact]
    public void ParenthesizeTypeAssertion1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewTypeAssertion(
                        factory.NewTypeReferenceNode(
                            factory.NewIdentifier("T"),
                            null /*typeArguments*/
                        ),
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.PlusToken),
                            factory.NewIdentifier("b")
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "<T>(a + b);");
    }

    [Fact]
    public void ParenthesizeArrowFunction1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewArrowFunction(
                        null, /*modifiers*/
                        null, /*typeParameters*/
                        factory.NewNodeList([]),
                        null, /*returnType*/
                        null, /*fullSignature*/
                        null, /*equalsGreaterThanToken*/
                        // will be parenthesized on emit:
                        factory.NewObjectLiteralExpression(
                            factory.NewNodeList([]),
                            false /*multiLine*/
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "() => ({});");
    }

    [Fact]
    public void ParenthesizeArrowFunction2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewArrowFunction(
                        null, /*modifiers*/
                        null, /*typeParameters*/
                        factory.NewNodeList([]),
                        null, /*returnType*/
                        null, /*fullSignature*/
                        factory.NewToken(Kind.EqualsGreaterThanToken),
                        // will be parenthesized on emit:
                        factory.NewPropertyAccessExpression(
                            factory.NewObjectLiteralExpression(
                                factory.NewNodeList([]),
                                false /*multiLine*/
                            ),
                            null, /*questionDotToken*/
                            factory.NewIdentifier("a"),
                            NodeFlags.None
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "() => ({}.a);");
    }

    [Fact]
    public void ParenthesizeDelete()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewDeleteExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.PlusToken),
                            factory.NewIdentifier("b")
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "delete (a + b);");
    }

    [Fact]
    public void ParenthesizeVoid()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewVoidExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.PlusToken),
                            factory.NewIdentifier("b")
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "void (a + b);");
    }

    [Fact]
    public void ParenthesizeTypeOf()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewTypeOfExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.PlusToken),
                            factory.NewIdentifier("b")
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "typeof (a + b);");
    }

    [Fact]
    public void ParenthesizeAwait()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewAwaitExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.PlusToken),
                            factory.NewIdentifier("b")
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "await (a + b);");
    }

    [Fact]
    public void ParenthesizeConditional1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewConditionalExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        factory.NewToken(Kind.QuestionToken),
                        factory.NewIdentifier("c"),
                        factory.NewToken(Kind.ColonToken),
                        factory.NewIdentifier("d")
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b) ? c : d;");
    }

    [Fact]
    public void ParenthesizeConditional2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewConditionalExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.EqualsToken),
                            factory.NewIdentifier("b")
                        ),
                        factory.NewToken(Kind.QuestionToken),
                        factory.NewIdentifier("c"),
                        factory.NewToken(Kind.ColonToken),
                        factory.NewIdentifier("d")
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a = b) ? c : d;");
    }

    [Fact]
    public void ParenthesizeConditional3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewConditionalExpression(
                        // will be parenthesized on emit:
                        factory.NewArrowFunction(
                            null, /*modifiers*/
                            null, /*typeParameters*/
                            factory.NewNodeList([]),
                            null, /*returnType*/
                            null, /*fullSignature*/
                            factory.NewToken(Kind.EqualsGreaterThanToken),
                            factory.NewBlock(
                                factory.NewNodeList([]),
                                false /*multiLine*/
                            )
                        ),
                        factory.NewToken(Kind.QuestionToken),
                        factory.NewIdentifier("a"),
                        factory.NewToken(Kind.ColonToken),
                        factory.NewIdentifier("b")
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(() => { }) ? a : b;");
    }

    [Fact]
    public void ParenthesizeConditional4()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewConditionalExpression(
                        // will be parenthesized on emit:
                        factory.NewYieldExpression(null, null),
                        factory.NewToken(Kind.QuestionToken),
                        factory.NewIdentifier("a"),
                        factory.NewToken(Kind.ColonToken),
                        factory.NewIdentifier("b")
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(yield) ? a : b;");
    }

    [Fact]
    public void ParenthesizeConditional5()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewConditionalExpression(
                        factory.NewIdentifier("a"),
                        factory.NewToken(Kind.QuestionToken),
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("b"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("c")
                        ),
                        factory.NewToken(Kind.ColonToken),
                        factory.NewIdentifier("d")
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "a ? (b, c) : d;");
    }

    [Fact]
    public void ParenthesizeConditional6()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewConditionalExpression(
                        factory.NewIdentifier("a"),
                        factory.NewToken(Kind.QuestionToken),
                        factory.NewIdentifier("b"),
                        factory.NewToken(Kind.ColonToken),
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("c"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("d")
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "a ? b : (c, d);");
    }

    [Fact]
    public void ParenthesizeYield1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewYieldExpression(
                        null, /*asteriskToken*/
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "yield (a, b);");
    }

    [Fact]
    public void ParenthesizeSpreadElement1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewArrayLiteralExpression(
                        factory.NewNodeList(
                            [
                                factory.NewSpreadElement(
                                    // will be parenthesized on emit:
                                    factory.NewBinaryExpression(
                                        null, /*modifiers*/
                                        factory.NewIdentifier("a"),
                                        null, /*typeNode*/
                                        factory.NewToken(Kind.CommaToken),
                                        factory.NewIdentifier("b")
                                    )
                                ),
                            ]
                        ),
                        false /*multiLine*/
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "[...(a, b)];");
    }

    [Fact]
    public void EmitTrailingArrayHoles()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewArrayLiteralExpression(
                        factory.NewNodeList([
                            factory.NewNumericLiteral("1", TokenFlags.None),
                            factory.NewOmittedExpression(),
                        ]),
                        false /*multiLine*/
                    )
                ),
                factory.NewVariableStatement(null, factory.NewVariableDeclarationList(
                    factory.NewNodeList([
                        factory.NewVariableDeclaration(
                            factory.NewBindingPattern(Kind.ArrayBindingPattern, factory.NewNodeList([
                                factory.NewBindingElement(null, null, factory.NewIdentifier("a"), null),
                                factory.NewBindingElement(null, null, null, null),
                            ])),
                            null, /*exclamationToken*/
                            null, /*typeNode*/
                            factory.NewIdentifier("b")
                        ),
                    ]),
                    NodeFlags.Const
                )),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "[1, ,];\nconst [a, ,] = b;");
    }

    [Fact]
    public void ParenthesizeSpreadElement2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewCallExpression(
                        factory.NewIdentifier("a"),
                        null, /*questionDotToken*/
                        null, /*typeArguments*/
                        factory.NewNodeList(
                            [
                                factory.NewSpreadElement(
                                    // will be parenthesized on emit:
                                    factory.NewBinaryExpression(
                                        null, /*modifiers*/
                                        factory.NewIdentifier("b"),
                                        null, /*typeNode*/
                                        factory.NewToken(Kind.CommaToken),
                                        factory.NewIdentifier("c")
                                    )
                                ),
                            ]
                        ),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "a(...(b, c));");
    }

    [Fact]
    public void ParenthesizeSpreadElement3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewNewExpression(
                        factory.NewIdentifier("a"),
                        null, /*typeArguments*/
                        factory.NewNodeList(
                            [
                                factory.NewSpreadElement(
                                    // will be parenthesized on emit:
                                    factory.NewBinaryExpression(
                                        null, /*modifiers*/
                                        factory.NewIdentifier("b"),
                                        null, /*typeNode*/
                                        factory.NewToken(Kind.CommaToken),
                                        factory.NewIdentifier("c")
                                    )
                                ),
                            ]
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "new a(...(b, c));");
    }

    [Fact]
    public void ParenthesizeExpressionWithTypeArguments()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewExpressionWithTypeArguments(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        factory.NewNodeList(
                            [
                                factory.NewTypeReferenceNode(
                                    factory.NewIdentifier("c"),
                                    null
                                ),
                            ]
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b)<c>;");
    }

    [Fact]
    public void ParenthesizeAsExpression()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewAsExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        factory.NewTypeReferenceNode(
                            factory.NewIdentifier("c"),
                            null
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b) as c;");
    }

    [Fact]
    public void ParenthesizeSatisfiesExpression()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewSatisfiesExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        factory.NewTypeReferenceNode(
                            factory.NewIdentifier("c"),
                            null
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b) satisfies c;");
    }

    [Fact]
    public void ParenthesizeNonNullExpression()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewNonNullExpression(
                        // will be parenthesized on emit:
                        factory.NewBinaryExpression(
                            null, /*modifiers*/
                            factory.NewIdentifier("a"),
                            null, /*typeNode*/
                            factory.NewToken(Kind.CommaToken),
                            factory.NewIdentifier("b")
                        ),
                        NodeFlags.None
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(a, b)!;");
    }

    [Fact]
    public void ParenthesizeExpressionStatement1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewObjectLiteralExpression(
                        factory.NewNodeList(
                            []
                        ),
                        false /*multiLine*/
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "({});");
    }

    [Fact]
    public void ParenthesizeExpressionStatement2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewFunctionExpression(
                        null, /*modifiers*/
                        null, /*asteriskToken*/
                        null, /*name*/
                        null, /*typeParameters*/
                        factory.NewNodeList(
                            []
                        ),
                        null, /*returnType*/
                        null, /*fullSignature*/
                        factory.NewBlock(
                            factory.NewNodeList([]),
                            false /*multiLine*/
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "(function () { });");
    }

    [Fact]
    public void ParenthesizeExpressionStatement3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExpressionStatement(
                    factory.NewClassExpression(
                        null, /*modifiers*/
                        null, /*name*/
                        null, /*typeParameters*/
                        null, /*heritageClauses*/
                        factory.NewNodeList(
                            []
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "class {\n};");
    }

    [Fact]
    public void ParenthesizeExpressionDefault1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExportAssignment(
                    null,   /*modifiers*/
                    false, /*isExportEquals*/
                    null,   /*typeNode*/
                    // will be parenthesized on emit:
                    factory.NewClassExpression(
                        null, /*modifiers*/
                        null, /*name*/
                        null, /*typeParameters*/
                        null, /*heritageClauses*/
                        factory.NewNodeList(
                            []
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "export default (class {\n});");
    }

    [Fact]
    public void ParenthesizeExpressionDefault2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExportAssignment(
                    null,   /*modifiers*/
                    false, /*isExportEquals*/
                    null,   /*typeNode*/
                    // will be parenthesized on emit:
                    factory.NewFunctionExpression(
                        null, /*modifiers*/
                        null, /*asteriskToken*/
                        null, /*name*/
                        null, /*typeParameters*/
                        factory.NewNodeList(
                            []
                        ),
                        null, /*returnType*/
                        null, /*fullSignature*/
                        factory.NewBlock(
                            factory.NewNodeList(
                                []
                            ),
                            false /*multiLine*/
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "export default (function () { });");
    }

    [Fact]
    public void ParenthesizeExpressionDefault3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewExportAssignment(
                    null,   /*modifiers*/
                    false, /*isExportEquals*/
                    null,   /*typeNode*/
                    // will be parenthesized on emit:
                    factory.NewBinaryExpression(
                        null, /*modifiers*/
                        factory.NewIdentifier("a"),
                        null, /*typeNode*/
                        factory.NewToken(Kind.CommaToken),
                        factory.NewIdentifier("b")
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "export default (a, b);");
    }

    [Fact]
    public void ParenthesizeArrayType()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewArrayTypeNode(
                        // will be parenthesized on emit:
                        factory.NewUnionTypeNode(
                            factory.NewNodeList(
                                [
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                                ]
                            )
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = (a | b)[];");
    }

    [Fact]
    public void ParenthesizeOptionalType()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewTupleTypeNode(
                        factory.NewNodeList(
                            [
                                factory.NewOptionalTypeNode(
                                    // will be parenthesized on emit:
                                    factory.NewUnionTypeNode(
                                        factory.NewNodeList(
                                            [
                                                factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                                                factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                                            ]
                                        )
                                    )
                                ),
                            ]
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = [\n    (a | b)?\n];");
    }

    [Fact]
    public void ParenthesizeUnionType1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewUnionTypeNode(
                        factory.NewNodeList(
                            [
                                factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                                // will be parenthesized on emit:
                                factory.NewFunctionTypeNode(
                                    null, /*typeParameters*/
                                    factory.NewNodeList(
                                        []
                                    ),
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/)
                                ),
                            ]
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = a | (() => b);");
    }

    [Fact]
    public void ParenthesizeUnionType2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewUnionTypeNode(
                        factory.NewNodeList(
                            [
                                // will be parenthesized on emit:
                                factory.NewInferTypeNode(
                                    factory.NewTypeParameterDeclaration(
                                        null,
                                        factory.NewIdentifier("a"),
                                        factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                                        null, /*expression*/
                                        null /*defaultType*/
                                    )
                                ),
                                factory.NewTypeReferenceNode(factory.NewIdentifier("c"), null /*typeArguments*/),
                            ]
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = (infer a extends b) | c;");
    }

    [Fact]
    public void ParenthesizeIntersectionType()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewIntersectionTypeNode(
                        factory.NewNodeList(
                            [
                                factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                                // will be parenthesized on emit:
                                factory.NewUnionTypeNode(
                                    factory.NewNodeList(
                                        [
                                            factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                                            factory.NewTypeReferenceNode(factory.NewIdentifier("c"), null /*typeArguments*/),
                                        ]
                                    )
                                ),
                            ]
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = a & (b | c);");
    }

    [Fact]
    public void ParenthesizeReadonlyTypeOperator1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewTypeOperatorNode(
                        Kind.ReadonlyKeyword,
                        // will be parenthesized on emit:
                        factory.NewUnionTypeNode(
                            factory.NewNodeList(
                                [
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                                ]
                            )
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = readonly (a | b);");
    }

    [Fact]
    public void ParenthesizeReadonlyTypeOperator2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewTypeOperatorNode(
                        Kind.ReadonlyKeyword,
                        // will be parenthesized on emit:
                        factory.NewTypeOperatorNode(
                            Kind.KeyOfKeyword,
                            factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/)
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = readonly (keyof a);");
    }

    [Fact]
    public void ParenthesizeKeyofTypeOperator()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewTypeOperatorNode(
                        Kind.KeyOfKeyword,
                        // will be parenthesized on emit:
                        factory.NewUnionTypeNode(
                            factory.NewNodeList(
                                [
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                                ]
                            )
                        )
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = keyof (a | b);");
    }

    [Fact]
    public void ParenthesizeIndexedAccessType()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewIndexedAccessTypeNode(
                        // will be parenthesized on emit:
                        factory.NewUnionTypeNode(
                            factory.NewNodeList(
                                [
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                                ]
                            )
                        ),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("c"), null /*typeArguments*/)
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = (a | b)[c];");
    }

    [Fact]
    public void ParenthesizeConditionalType1()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewConditionalTypeNode(
                        // will be parenthesized on emit:
                        factory.NewFunctionTypeNode(
                            null, /*typeParameters*/
                            factory.NewNodeList(
                                []
                            ),
                            factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/)
                        ),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("c"), null /*typeArguments*/),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("d"), null /*typeArguments*/)
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = (() => a) extends b ? c : d;");
    }

    [Fact]
    public void ParenthesizeConditionalType2()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewConditionalTypeNode(
                        factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                        // will be parenthesized on emit:
                        factory.NewConditionalTypeNode(
                            factory.NewTypeReferenceNode(factory.NewIdentifier("b"), null /*typeArguments*/),
                            factory.NewTypeReferenceNode(factory.NewIdentifier("c"), null /*typeArguments*/),
                            factory.NewTypeReferenceNode(factory.NewIdentifier("d"), null /*typeArguments*/),
                            factory.NewTypeReferenceNode(factory.NewIdentifier("e"), null /*typeArguments*/)
                        ),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("f"), null /*typeArguments*/),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("g"), null /*typeArguments*/)
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = a extends (b extends c ? d : e) ? f : g;");
    }

    [Fact]
    public void ParenthesizeConditionalType3()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList(
            [
                factory.NewTypeAliasDeclaration(
                    null,                        /*modifiers*/
                    factory.NewIdentifier("_"), /*name*/
                    null,                        /*typeParameters*/
                    factory.NewConditionalTypeNode(
                        factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                        factory.NewFunctionTypeNode(
                            null, /*typeParameters*/
                            factory.NewNodeList(
                                []
                            ),
                            // will be parenthesized on emit:
                            factory.NewInferTypeNode(
                                factory.NewTypeParameterDeclaration(
                                    null,
                                    factory.NewIdentifier("b"),
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("c"), null /*typeArguments*/),
                                    null, /*expression*/
                                    null /*defaultType*/
                                )
                            )
                        ),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("d"), null /*typeArguments*/),
                        factory.NewTypeReferenceNode(factory.NewIdentifier("e"), null /*typeArguments*/)
                    )
                ),
            ]
        ), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = a extends () => (infer b extends c) ? d : e;");
    }

    [Fact]
    public void ParenthesizeConditionalType4()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var file = factory.NewSourceFile(fileParseOptions("/file.ts"), "", factory.NewNodeList([
            factory.NewTypeAliasDeclaration(
                null,                        /*modifiers*/
                factory.NewIdentifier("_"), /*name*/
                null,                        /*typeParameters*/
                factory.NewConditionalTypeNode(
                    factory.NewTypeReferenceNode(factory.NewIdentifier("a"), null /*typeArguments*/),
                    factory.NewFunctionTypeNode(
                        null, /*typeParameters*/
                        factory.NewNodeList(
                            []
                        ),
                        // will be parenthesized on emit:
                        factory.NewUnionTypeNode(
                            factory.NewNodeList(
                                [
                                    factory.NewInferTypeNode(
                                        factory.NewTypeParameterDeclaration(
                                            null,
                                            factory.NewIdentifier("b"),
                                            factory.NewTypeReferenceNode(factory.NewIdentifier("c"), null /*typeArguments*/),
                                            null, /*expression*/
                                            null /*defaultType*/
                                        )
                                    ),
                                    factory.NewTypeReferenceNode(factory.NewIdentifier("d"), null /*typeArguments*/),
                                ]
                            )
                        )
                    ),
                    factory.NewTypeReferenceNode(factory.NewIdentifier("e"), null /*typeArguments*/),
                    factory.NewTypeReferenceNode(factory.NewIdentifier("f"), null /*typeArguments*/)
                )
            ),
        ]), factory.NewToken(Kind.EndOfFile));

        EmitTestUtil.MarkSyntheticRecursive(file);
        EmitTestUtil.CheckEmit(null, file.AsSourceFile(), "type _ = a extends () => (infer b extends c) | d ? e : f;");
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/format/api_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.IO;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Printing;
using Xunit;

namespace TsSharp.Tests.Format;

public class ApiTests
{
    [Fact]
    public void TestFormat_Checker()
    {
        var root = ReferencePaths.TypeScriptRoot();
        var path = root is null ? null : Path.Combine(root, "tsc", "testdata", "fixtures", "compiler", "checker.ts");
        if (path is null || !File.Exists(path))
        {
            Assert.Skip("reference fixture tsc/testdata/fixtures/compiler/checker.ts not found");
        }
        var text = File.ReadAllText(path);
        var newText = FormatTestUtil.FormatDocument(
            text,
            FormatTestUtil.BaseSettings with { BaseIndentSize = 4, InsertSpaceBeforeTypeAnnotation = Tristate.TSTrue },
            "/checker.ts");
        Assert.NotEqual("", newText);
        Assert.NotEqual(text, newText);
    }

    [Theory]
    [InlineData("class C { method(x:number){return x;} }", Kind.MethodDeclaration, "method(x: number) { return x; }", SemicolonPreference.Ignore)]
    [InlineData("switch (x) { case 1: break; }", Kind.CaseClause, "case 1: break;", SemicolonPreference.Ignore)]
    [InlineData("type T = {x:number};", Kind.TypeLiteral, "{\n    x: number;\n}", SemicolonPreference.Ignore)]
    [InlineData("import {x as y} from \"m\";", Kind.ImportSpecifier, "x as y", SemicolonPreference.Ignore)]
    [InlineData("import { x } from \"m\"; // comment", Kind.ImportDeclaration, "import { x } from \"m\" // comment", SemicolonPreference.Remove)]
    [InlineData("import { x } from \"m\"; /* comment */", Kind.ImportDeclaration, "import { x } from \"m\" /* comment */", SemicolonPreference.Remove)]
    [InlineData(
        "function f() {\nif (a)\none();\nelse if (b)\ntwo();\nelse // comment\nthree();\n}",
        Kind.FunctionDeclaration,
        "function f() {\n    if (a) one();\n    else if (b) two();\n    else // comment\n        three();\n}",
        SemicolonPreference.Ignore)]
    [InlineData(
        "class C { method() {\nif (a) {\none();\n} else /* comment */ {\ntwo();\n}\n} }",
        Kind.MethodDeclaration,
        "method() {\n    if (a) {\n        one();\n    } else /* comment */ {\n        two();\n    }\n}",
        SemicolonPreference.Ignore)]
    public void TestFormatPrintedFragment(string sourceText, Kind kind, string want, SemicolonPreference semicolons)
    {
        var source = FormatTestUtil.Parse(sourceText, "/main.ts");
        Assert.Empty(source.Diagnostics());
        Node? fragment = null;
        bool visit(Node node)
        {
            if (node.Kind == kind)
            {
                fragment = node;
                return true;
            }
            return node.ForEachChild(visit);
        }
        source.AsNode().ForEachChild(visit);
        Assert.NotNull(fragment);
        var factory = AstUtil.NewNodeFactory(default);
        var (text, positioned) = PrinterUtil.PrintAndPositionNode(factory, fragment, source, "\n", 4, null);
        var file = PrinterUtil.CreateSyntheticSourceFile(factory, text, source.ParseOptions());
        // A source-file context must remain a valid AST for ordinary consumers.
        file.AsNode().ForEachChild(child =>
        {
            Assert.True(AstUtil.IsStatement(child) || child.Kind == Kind.EndOfFile, "invalid source-file child: " + child.Kind);
            return false;
        });
        var ctx = FormatTestUtil.WithSettings(LsUtilities.GetDefaultFormatCodeSettings() with { Semicolons = semicolons });
        var edits = FormatUtil.FormatNodeGivenIndentation(ctx, positioned, file, LanguageVariant.Standard, 0, 0);
        Assert.Equal(want, FormatTestUtil.Apply(text, edits));
    }
}

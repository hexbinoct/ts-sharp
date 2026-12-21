// Ported from TypeScript v7.1.2: tsc/internal/printer/namegenerator_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Printing;
using TsSharp.Tests.Parsing;
using Xunit;

namespace TsSharp.Tests.Printing;

public class NameGeneratorTests
{
    // Go: GetTextOfNode: (*ast.Node).Text
    private static readonly Func<Node, string> s_getText = static n => n.Text();

    // Go: binder.BindSourceFile(file). The binder is not on main yet. Binding only matters to the name generator through
    // the locals tables (isUniqueLocalName), so the tests whose expected names depend on locals skip themselves; the
    // others give the Go result without binding. Replace the body with the real call when the binder lands.
    private static void bindSourceFile(SourceFile file, bool expectationNeedsLocals = false)
    {
        _ = file;
        if (expectationNeedsLocals)
        {
            Assert.Skip("needs a cross-lane API that is not on main yet: port: binder/binder.go:BindSourceFile (expected names depend on the binder's locals)");
        }
    }

    [Fact]
    public void TempVariable1()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewTempVariable();
        var name2 = ec.Factory.NewTempVariable();

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("_a", text1);
        Assert.Equal("_b", text2);
    }

    [Fact]
    public void TempVariable2()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewTempVariableEx(new AutoGenerateOptions
        {
            Prefix = "A",
            Suffix = "B",
        });
        var name2 = ec.Factory.NewTempVariableEx(new AutoGenerateOptions
        {
            Prefix = "A",
            Suffix = "B",
        });

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("A_aB", text1);
        Assert.Equal("A_bB", text2);
    }

    [Fact]
    public void TempVariable3()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewTempVariable();

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name1);

        Assert.Equal("_a", text1);
        Assert.Equal("_a", text2);
    }

    [Fact]
    public void TempVariableScoped()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewTempVariable();
        var name2 = ec.Factory.NewTempVariable();

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        g.PushScope(false);
        var text2 = g.GenerateName(name2);
        g.PopScope(false);

        Assert.Equal("_a", text1);
        Assert.Equal("_a", text2);
    }

    [Fact]
    public void TempVariableScopedReserved()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewTempVariableEx(new AutoGenerateOptions {Flags = GeneratedIdentifierFlags.ReservedInNestedScopes});
        var name2 = ec.Factory.NewTempVariable();

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        g.PushScope(false);
        var text2 = g.GenerateName(name2);
        g.PopScope(false);

        Assert.Equal("_a", text1);
        Assert.Equal("_b", text2);
    }

    [Fact]
    public void LoopVariable1()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewLoopVariable();
        var name2 = ec.Factory.NewLoopVariable();

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("_i", text1);
        Assert.Equal("_a", text2);
    }

    [Fact]
    public void LoopVariable2()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewLoopVariableEx(new AutoGenerateOptions
        {
            Prefix = "A",
            Suffix = "B",
        });
        var name2 = ec.Factory.NewLoopVariableEx(new AutoGenerateOptions
        {
            Prefix = "A",
            Suffix = "B",
        });

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("A_iB", text1);
        Assert.Equal("A_aB", text2);
    }

    [Fact]
    public void LoopVariable3()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewLoopVariable();

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name1);

        Assert.Equal("_i", text1);
        Assert.Equal("_i", text2);
    }

    [Fact]
    public void LoopVariableScoped()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewLoopVariable();
        var name2 = ec.Factory.NewLoopVariable();

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        g.PushScope(false);
        var text2 = g.GenerateName(name2);
        g.PopScope(false);

        Assert.Equal("_i", text1);
        Assert.Equal("_i", text2);
    }

    [Fact]
    public void UniqueName1()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewUniqueName("foo");
        var name2 = ec.Factory.NewUniqueName("foo");

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("foo_1", text1);
        Assert.Equal("foo_2", text2);
    }

    [Fact]
    public void UniqueName2()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewUniqueName("foo");

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name1);

        Assert.Equal("foo_1", text1);
        // Expected to be same because GenerateName goes off object identity
        Assert.Equal("foo_1", text2);
    }

    [Fact]
    public void UniqueNameScoped()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewUniqueName("foo");
        var name2 = ec.Factory.NewUniqueName("foo");

        var g = new NameGenerator { Context = ec };
        Assert.Equal("foo_1", g.GenerateName(name1));

        g.PushScope(false);
        Assert.Equal("foo_2", g.GenerateName(name2)); // Matches Strada, but is incorrect
        // Assert.Equal("foo_1", g.GenerateName(name2)) // TODO: Fix after Strada port is complete.
        g.PopScope(false);
    }

    [Fact]
    public void UniquePrivateName1()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewUniquePrivateName("#foo");
        var name2 = ec.Factory.NewUniquePrivateName("#foo");

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("#foo_1", text1);
        Assert.Equal("#foo_2", text2);
    }

    [Fact]
    public void UniquePrivateName2()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewUniquePrivateName("#foo");

        var g = new NameGenerator { Context = ec };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name1);

        Assert.Equal("#foo_1", text1);
        Assert.Equal("#foo_1", text2);
    }

    [Fact]
    public void UniquePrivateNameScoped()
    {
        var ec = PrinterUtil.NewEmitContext();
        var name1 = ec.Factory.NewUniquePrivateName("#foo");
        var name2 = ec.Factory.NewUniquePrivateName("#foo");

        var g = new NameGenerator { Context = ec };
        Assert.Equal("#foo_1", g.GenerateName(name1));

        g.PushScope(false); // private names are always reserved in nested scopes
        Assert.Equal("#foo_2", g.GenerateName(name2));
        g.PopScope(false);
    }

    [Fact]
    public void GeneratedNameForIdentifier1()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("function f() {}", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Name();
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("f_1", text1);
    }

    [Fact]
    public void GeneratedNameForIdentifier2()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("function f() {}", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Name();
        var name1 = ec.Factory.NewGeneratedNameForNodeEx(n, new AutoGenerateOptions
        {
            Prefix = "a",
            Suffix = "b",
        });

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("afb", text1);
    }

    [Fact]
    public void GeneratedNameForIdentifier3()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("function f() {}", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Name();
        var name1 = ec.Factory.NewGeneratedNameForNodeEx(n, new AutoGenerateOptions
        {
            Prefix = "a",
            Suffix = "b",
        });
        var name2 = ec.Factory.NewGeneratedNameForNode(name1);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name2);

        Assert.Equal("afb_1", text1);
    }

    // namespace reuses name if it does not collide with locals
    [Fact]
    public void GeneratedNameForNamespace1()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("namespace foo { }", false /*jsx*/);
        bindSourceFile(file);

        var ns1 = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(ns1);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("foo", text1);
    }

    // namespace uses generated name if it collides with locals
    [Fact]
    public void GeneratedNameForNamespace2()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("namespace foo { var foo; }", false /*jsx*/);
        bindSourceFile(file, expectationNeedsLocals: true);

        var ns1 = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(ns1);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("foo_1", text1);
    }

    // avoids collisions when unscoped
    [Fact]
    public void GeneratedNameForNamespace3()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("namespace ns1 { namespace foo { var foo; } } namespace ns2 { namespace foo { var foo; } }", false /*jsx*/);
        bindSourceFile(file, expectationNeedsLocals: true);

        var ns1 = file.Statements.Nodes[0].Body().Statements()[0];
        var ns2 = file.Statements.Nodes[1].Body().Statements()[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(ns1);
        var name2 = ec.Factory.NewGeneratedNameForNode(ns2);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("foo_1", text1);
        Assert.Equal("foo_2", text2);
    }

    // reuse name when scoped
    [Fact]
    public void GeneratedNameForNamespace4()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("namespace ns1 { namespace foo { var foo; } } namespace ns2 { namespace foo { var foo; } }", false /*jsx*/);
        bindSourceFile(file, expectationNeedsLocals: true);

        var ns1 = file.Statements.Nodes[0].Body().Statements()[0];
        var ns2 = file.Statements.Nodes[1].Body().Statements()[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(ns1);
        var name2 = ec.Factory.NewGeneratedNameForNode(ns2);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        g.PushScope(false);
        var text1 = g.GenerateName(name1);
        g.PopScope(false);

        g.PushScope(false);
        var text2 = g.GenerateName(name2);
        g.PopScope(false);

        Assert.Equal("foo_1", text1);
        Assert.Equal("foo_2", text2); // Matches Strada, but is incorrect
        // Assert.Equal("foo_1", text2) // TODO: Fix after Strada port is complete.
    }

    [Fact]
    public void GeneratedNameForNodeCached()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("namespace foo { var foo; }", false /*jsx*/);
        bindSourceFile(file, expectationNeedsLocals: true);

        var ns1 = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(ns1);
        var name2 = ec.Factory.NewGeneratedNameForNode(ns1);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);
        var text2 = g.GenerateName(name2);

        Assert.Equal("foo_1", text1);
        Assert.Equal("foo_1", text2);
    }

    [Fact]
    public void GeneratedNameForImport()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("import * as foo from 'foo'", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("foo_1", text1);
    }

    [Fact]
    public void GeneratedNameForExport()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("export * as foo from 'foo'", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("foo_1", text1);
    }

    [Fact]
    public void GeneratedNameForFunctionDeclaration1()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("export function f() {}", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("f_1", text1);
    }

    [Fact]
    public void GeneratedNameForFunctionDeclaration2()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("export default function () {}", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("default_1", text1);
    }

    [Fact]
    public void GeneratedNameForClassDeclaration1()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("export class C {}", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("C_1", text1);
    }

    [Fact]
    public void GeneratedNameForClassDeclaration2()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("export default class {}", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("default_1", text1);
    }

    [Fact]
    public void GeneratedNameForExportAssignment()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("export default 0", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("default_1", text1);
    }

    [Fact]
    public void GeneratedNameForClassExpression()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("(class {})", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Expression().Expression();
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("class_1", text1);
    }

    [Fact]
    public void GeneratedNameForMethod1()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("class C { m() {} }", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Members()[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("m_1", text1);
    }

    [Fact]
    public void GeneratedNameForMethod2()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("class C { 0() {} }", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Members()[0];
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("_a", text1);
    }

    [Fact]
    public void GeneratedPrivateNameForMethod()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("class C { m() {} }", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Members()[0];
        var name1 = ec.Factory.NewGeneratedPrivateNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("#m_1", text1);
    }

    [Fact]
    public void GeneratedNameForComputedPropertyName()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("class C { [x] }", false /*jsx*/);
        bindSourceFile(file);

        var n = file.Statements.Nodes[0].Members()[0].Name();
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("_a", text1);
    }

    [Fact]
    public void GeneratedNameForOther()
    {
        var ec = PrinterUtil.NewEmitContext();

        var file = ParseTestUtil.ParseTypeScript("class C { [x] }", false /*jsx*/);
        bindSourceFile(file);

        var n = ec.Factory.NewObjectLiteralExpression(
            ec.Factory.NewNodeList([]),
            false /*multiLine*/);
        var name1 = ec.Factory.NewGeneratedNameForNode(n);

        var g = new NameGenerator { Context = ec, GetTextOfNode = s_getText };
        var text1 = g.GenerateName(name1);

        Assert.Equal("_a", text1);
    }
}

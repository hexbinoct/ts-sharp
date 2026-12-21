// Ported from TypeScript v7.1.2: tsc/internal/binder/binder_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// binder_test.go holds only BenchmarkBind, which lives in the benchmarks project (BindBenchmarks). Here its fixtures
// are bound once as a smoke test, plus a few C#-only unit tests of the binder, the name resolver and the reference
// resolver. The binder's full behaviour is verified by `TsSharp.Baselines dump --mode bind`, diffed against the Go
// oracle (docs/ORACLE.md "bind").
#nullable disable
using System.IO;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Tests.Parsing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Binding;

public class BinderTests
{
    // Go: fixtures.BenchFixtures, as used by BenchmarkBind.
    public static TheoryData<string> BenchFixtures => new()
    {
        "compiler/checker.ts",
        "lib/dom.generated.d.ts",
        "typescript/Herebyfile.mjs",
        "testcases/compiler/jsxComplexSignatureHasApplicabilityError.tsx",
    };

    /// <summary>Go: BenchmarkBind, run once per fixture (skips if the fixture is not checked out, like f.SkipIfNotExist).</summary>
    [Theory]
    [MemberData(nameof(BenchFixtures))]
    public void BindBenchFixture(string fixture)
    {
        var root = ReferencePaths.TypeScriptRoot();
        var path = root is null ? null : Path.Combine(root, "tsc", "testdata", "fixtures", fixture);
        if (path is null || !File.Exists(path))
        {
            Assert.Skip("fixture not found: " + fixture);
        }
        var file = ParseTestUtil.Parse("/" + fixture, File.ReadAllText(path));
        BinderUtil.BindSourceFile(file);
        Assert.True(file.IsBound());
        Assert.True(file.SymbolCount > 0);
        // Binding is idempotent.
        var count = file.SymbolCount;
        BinderUtil.BindSourceFile(file);
        Assert.Equal(count, file.SymbolCount);
    }

    [Fact]
    public void GlobalScriptLocals()
    {
        var file = ParseTestUtil.ParseTypeScript("var a; function f(x) { let y; } class C { m() {} static s; }", false);
        BinderUtil.BindSourceFile(file);
        var locals = file.Locals;
        Assert.Equal(3, locals.Len());
        // Function declarations are bound first.
        Assert.Equal("f", locals.KeyAt(0));
        Assert.Equal("a", locals.KeyAt(1));
        Assert.Equal("C", locals.KeyAt(2));
        var c = locals.Get("C");
        Assert.Equal(SymbolFlags.Class, c.Flags());
        Assert.NotNull(c.Members().Get("m"));
        Assert.NotNull(c.Exports().Get("s"));
        Assert.NotNull(c.Exports().Get("prototype"));
        var f = file.Statements.Nodes[1];
        Assert.Equal(Kind.FunctionDeclaration, f.Kind);
        // The body block of a function is not a block-scoped container, so `let y` goes to the function's locals.
        Assert.Equal(2, f.Locals().Len());
        Assert.Equal("x", f.Locals().KeyAt(0));
        Assert.Equal("y", f.Locals().KeyAt(1));
        var body = f.Body();
        Assert.Null(body.Locals());
        Assert.Null(file.BindDiagnostics());
    }

    [Fact]
    public void ModuleExportsGetLocalAndExportSymbols()
    {
        var file = ParseTestUtil.ParseTypeScript("export const a = 1; export default function () {}", false);
        BinderUtil.BindSourceFile(file);
        var module = file.Symbol;
        Assert.Equal("\"/main\"", module.Name());
        Assert.Equal(SymbolFlags.ValueModule, module.Flags());
        var a = module.Exports().Get("a");
        Assert.Equal(SymbolFlags.BlockScopedVariable, a.Flags());
        var local = file.Locals.Get("a");
        Assert.Equal(SymbolFlags.ExportValue, local.Flags());
        Assert.Same(a, local.ExportSymbol());
        Assert.NotNull(module.Exports().Get(AstUtil.InternalSymbolNameDefault));
    }

    [Fact]
    public void DuplicateDeclarationsReportDiagnostics()
    {
        var file = ParseTestUtil.ParseTypeScript("let x; let x; enum E {} var E;", false);
        BinderUtil.BindSourceFile(file);
        var diags = file.BindDiagnostics();
        Assert.Equal(4, diags.Length);
        Assert.Equal(2451, diags[0].Code()); // Cannot redeclare block-scoped variable 'x'.
        Assert.Equal(2451, diags[1].Code());
        Assert.Equal(2567, diags[2].Code()); // Enum declarations can only merge with namespace or other enum declarations.
        Assert.Equal(2567, diags[3].Code());
    }

    [Fact]
    public void ControlFlowMarksUnreachableCodeAndImplicitReturn()
    {
        var file = ParseTestUtil.ParseTypeScript("function f() { return; x; } function g() { if (a) return 1; }", false);
        BinderUtil.BindSourceFile(file);
        var f = file.Statements.Nodes[0];
        var unreachable = f.Body().Statements()[1];
        Assert.True((unreachable.Flags & NodeFlags.Unreachable) != 0);
        Assert.True((f.Flags & NodeFlags.HasImplicitReturn) == 0);
        var g = file.Statements.Nodes[1];
        Assert.True((g.Flags & NodeFlags.HasImplicitReturn) != 0);
        Assert.True((g.Flags & NodeFlags.HasExplicitReturn) != 0);
        Assert.NotNull(g.BodyData().EndFlowNode);
    }

    [Fact]
    public void NameResolverFindsLocalsParametersAndGlobals()
    {
        var file = ParseTestUtil.ParseTypeScript("var g; function f<T>(p: T) { let l; l; p; g; }", false);
        BinderUtil.BindSourceFile(file);
        var f = file.Statements.Nodes[1];
        var statements = f.Body().Statements();
        var resolver = new NameResolver { CompilerOptions = new CompilerOptions(), Globals = file.Locals };
        Node Use(int i) => statements[i].Expression();
        Assert.Same(statements[0].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0].Symbol(),
            resolver.Resolve(Use(1), "l", SymbolFlags.Value, null, false, false));
        Assert.Same(f.Parameters()[0].Symbol(), resolver.Resolve(Use(2), "p", SymbolFlags.Value, null, false, false));
        Assert.Same(file.Locals.Get("g"), resolver.Resolve(Use(3), "g", SymbolFlags.Value, null, false, false));
        Assert.Null(resolver.Resolve(Use(3), "g", SymbolFlags.Value, null, false, true /*excludeGlobals*/));
        // Type parameters are visible from the parameter's type annotation.
        var typeRef = f.Parameters()[0].Type();
        Assert.Same(f.TypeParameters()[0].Symbol(), resolver.Resolve(typeRef, "T", SymbolFlags.Type, null, false, false));
        // `arguments` inside a function declaration.
        Assert.Equal("arguments", resolver.Resolve(Use(1), "arguments", SymbolFlags.Value, null, false, false).Name());
    }

    [Fact]
    public void ReferenceResolverFindsExportContainerAndValueDeclarations()
    {
        var file = ParseTestUtil.ParseTypeScript("namespace N { export var v; v; } function h() { var w; w; }", false);
        BinderUtil.BindSourceFile(file);
        var resolver = BinderUtil.NewReferenceResolver(new CompilerOptions(), default);
        var ns = file.Statements.Nodes[0];
        var useV = ns.Body().Statements()[1].Expression();
        Assert.Same(ns, resolver.GetReferencedExportContainer(useV, false));
        var vDecl = ns.Body().Statements()[0].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0];
        Assert.Same(vDecl, resolver.GetReferencedValueDeclaration(useV));
        var useW = file.Statements.Nodes[1].Body().Statements()[1].Expression();
        Assert.Null(resolver.GetReferencedExportContainer(useW, false));
        var decls = resolver.GetReferencedValueDeclarations(useW);
        Assert.Single(decls);
        Assert.Equal(Kind.VariableDeclaration, decls[0].Kind);
        Assert.Null(resolver.GetReferencedImportDeclaration(useW));
        // Locals of a global script are not in scope for the resolver (they are merged into the globals).
        var global = ParseTestUtil.ParseTypeScript("var x; x;", false);
        BinderUtil.BindSourceFile(global);
        Assert.Null(resolver.GetReferencedValueDeclarations(global.Statements.Nodes[1].Expression()));
    }

    [Fact]
    public void PrivateNamesUseTheClassSymbolId()
    {
        var file = ParseTestUtil.ParseTypeScript("class C { #p; }", false);
        BinderUtil.BindSourceFile(file);
        var c = file.Locals.Get("C");
        var expected = BinderUtil.GetSymbolNameForPrivateIdentifier(c, "#p");
        Assert.StartsWith(AstUtil.InternalSymbolNamePrefix + "#", expected);
        Assert.NotNull(c.Members().Get(expected));
    }
}

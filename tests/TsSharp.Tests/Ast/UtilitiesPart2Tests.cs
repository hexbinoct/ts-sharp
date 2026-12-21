// Unit tests for the port of tsc/internal/ast/utilities.go lines 1572-3121 (Ast/Utilities.Part2.cs).
// Go has no direct tests for most of these helpers; the cases below exercise the branches on hand-built ASTs.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Tests.Parsing;
using Xunit;

namespace TsSharp.Tests.Ast;

public class UtilitiesPart2Tests
{
    private static readonly NodeFactory F = AstUtil.NewNodeFactory(default);

    /// <summary>
    /// Runs a test body that may reach a helper from another utilities.go part that is still a
    /// <c>port:</c> stub; such a test is skipped (not failed) until that part is merged.
    /// </summary>
    private static void RunPorted(Action body)
    {
        try
        {
            body();
        }
        catch (NotImplementedException e) when (e.Message.StartsWith("port:", StringComparison.Ordinal))
        {
            Assert.Skip("depends on unported " + e.Message);
        }
    }

    private static NodeList List(params Node[] nodes) => F.NewNodeList(nodes);

    private static Node Id(string text) => F.NewIdentifier(text);

    private static Node Str(string text) => F.NewStringLiteral(text, default);

    private static Node Num(string text) => F.NewNumericLiteral(text, default);

    private static Node Namespace(string name, params Node[] statements) =>
        F.NewModuleDeclaration(null, Kind.NamespaceKeyword, Id(name), null, F.NewModuleBlock(List(statements)));

    private static Node Interface(string name) => F.NewInterfaceDeclaration(null, Id(name), null, null, List());

    private static Node Const(string name, Node initializer) =>
        F.NewVariableStatement(null, F.NewVariableDeclarationList(List(F.NewVariableDeclaration(Id(name), null, null, initializer)), NodeFlags.Const));

    private static Node ExportNames(params string[] names)
    {
        var specifiers = new Node[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            specifiers[i] = F.NewExportSpecifier(false, null, Id(names[i]));
        }
        return F.NewExportDeclaration(null, false, F.NewNamedExports(List(specifiers)), null, null);
    }

    // findImportOrRequire

    [Theory]
    [InlineData("", 0, -1, 0)]
    [InlineData("import x", 0, 0, 6)]
    [InlineData("const a = require('b')", 0, 10, 7)]
    [InlineData("if (r) { impor; requir; } import", 0, 26, 6)]
    [InlineData("import import", 1, 7, 6)]
    [InlineData("import", -5, 0, 6)]
    [InlineData("requir", 0, -1, 0)]
    [InlineData("xximpor", 0, -1, 0)]
    public void FindImportOrRequire(string text, int start, int expectedIndex, int expectedSize)
    {
        var (index, size) = AstUtil.findImportOrRequire(text, start);
        Assert.Equal(expectedIndex, index);
        Assert.Equal(expectedSize, size);
    }

    // TryGetAmbientModuleNameFromSymbolName

    [Theory]
    [InlineData("\"fs\"", "fs", true)]
    [InlineData("\"\"", "", true)]
    [InlineData("fs", "", false)]
    [InlineData("\uFFFE\"foo/*\"pattern@12", "foo/*", true)]
    [InlineData("\uFFFE\"\"pattern@12", "", false)] // marker at index 0 is rejected (markerIndex < 1)
    [InlineData("\uFFFE\"foo", "", false)]
    public void TryGetAmbientModuleNameFromSymbolName(string s, string expectedName, bool expectedOk)
    {
        var (name, ok) = AstUtil.TryGetAmbientModuleNameFromSymbolName(s);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedName, name);
        Assert.Equal(expectedOk, AstUtil.IsAmbientModuleSymbolName(s));
    }

    // AncestorSlice / pushAncestor / popAncestor (Go append aliasing)

    [Fact]
    public void AncestorSliceFollowsGoAppendSemantics()
    {
        var a = Id("a");
        var b = Id("b");
        var c = Id("c");
        var d = Id("d");
        var s1 = AstUtil.pushAncestor(default, a);   // cap 1
        var s2 = AstUtil.pushAncestor(s1, b);        // cap 2 (new array)
        var s3 = AstUtil.pushAncestor(s2, c);        // cap 4 (new array)
        Assert.Equal(3, s3.Length);
        Assert.Same(a, s3[0]);
        Assert.Same(c, s3[2]);
        Assert.Equal(1, s1.Length); // s1 is untouched by growth

        var (popped, parent) = AstUtil.popAncestor(s3, d);
        Assert.Same(c, parent);
        Assert.Equal(2, popped.Length);

        // Appending to the popped slice writes in place into the shared backing array, like Go.
        var s3b = AstUtil.pushAncestor(popped, d);
        Assert.Same(d, s3b[2]);
        Assert.Same(d, s3[2]);
    }

    [Fact]
    public void PopAncestorFallsBackToParent()
    {
        var parent = Id("p");
        var child = Id("c");
        child.Parent = parent;
        var (rest, p) = AstUtil.popAncestor(default, child);
        Assert.Equal(0, rest.Length);
        Assert.Same(parent, p);
    }

    // GetModuleInstanceState

    [Fact]
    public void ModuleInstanceStateOfTypeOnlyNamespace()
    {
        // No parent pointers are set: GetModuleInstanceState must work from the virtual ancestor stack.
        var ns = Namespace("N", Interface("I"), F.NewTypeAliasDeclaration(null, Id("T"), null, F.NewKeywordTypeNode(Kind.StringKeyword)));
        Assert.Equal(ModuleInstanceState.NonInstantiated, AstUtil.GetModuleInstanceState(ns));
        Assert.False(AstUtil.IsInstantiatedModule(ns, false));
        Assert.Equal(SemanticMeaning.Namespace, AstUtil.GetMeaningFromDeclaration(ns));
    }

    [Fact]
    public void ModuleInstanceStateOfValueNamespace()
    {
        var ns = Namespace("N", Interface("I"), Const("x", Num("1")));
        Assert.Equal(ModuleInstanceState.Instantiated, AstUtil.GetModuleInstanceState(ns));
        Assert.True(AstUtil.IsInstantiatedModule(ns, false));
        Assert.Equal(SemanticMeaning.Namespace | SemanticMeaning.Value, AstUtil.GetMeaningFromDeclaration(ns));
    }

    [Fact]
    public void ModuleInstanceStateOfBodilessAndNestedNamespaces()
    {
        var bodiless = F.NewModuleDeclaration(null, Kind.NamespaceKeyword, Id("A"), null, null);
        Assert.Equal(ModuleInstanceState.Instantiated, AstUtil.GetModuleInstanceState(bodiless));

        var nested = Namespace("Outer", Namespace("Inner", Interface("I")));
        Assert.Equal(ModuleInstanceState.NonInstantiated, AstUtil.GetModuleInstanceState(nested));

        var nestedValue = Namespace("Outer", Namespace("Inner", Const("x", Num("1"))));
        Assert.Equal(ModuleInstanceState.Instantiated, AstUtil.GetModuleInstanceState(nestedValue));
    }

    [Fact]
    public void ModuleInstanceStateOfLocalExportSpecifiers()
    {
        // namespace N { interface I {} export { I } } -> the export resolves to a type only.
        var typeOnly = Namespace("N", Interface("I"), ExportNames("I"));
        Assert.Equal(ModuleInstanceState.NonInstantiated, AstUtil.GetModuleInstanceState(typeOnly));

        // namespace N { export { Missing } } -> could not locate, assume a value.
        var missing = Namespace("N", ExportNames("Missing"));
        Assert.Equal(ModuleInstanceState.Instantiated, AstUtil.GetModuleInstanceState(missing));

        // namespace N { namespace M { interface I {} } export { M } } -> resolves to an uninstantiated namespace.
        var nsAlias = Namespace("N", Namespace("M", Interface("I")), ExportNames("M"));
        Assert.Equal(ModuleInstanceState.NonInstantiated, AstUtil.GetModuleInstanceState(nsAlias));

        // namespace N { export { "x" } } -> invalid syntax, treated as instantiated.
        var stringName = Namespace("N", F.NewExportDeclaration(null, false, F.NewNamedExports(List(F.NewExportSpecifier(false, null, Str("x")))), null, null));
        Assert.Equal(ModuleInstanceState.Instantiated, AstUtil.GetModuleInstanceState(stringName));
    }

    [Fact]
    public void ModuleInstanceStateOfExportSpecifierFoundInOuterBlock()
    {
        // namespace Outer { interface I {} namespace N { export { I } } }: the specifier walks up past N's block
        // (the virtual stack) into Outer's block.
        var ns = Namespace("Outer", Interface("I"), Namespace("N", ExportNames("I")));
        Assert.Equal(ModuleInstanceState.NonInstantiated, AstUtil.GetModuleInstanceState(ns));
    }

    [Fact]
    public void ModuleInstanceStateOfConstEnum()
    {
        RunPorted(() =>
        {
            var constEnum = F.NewEnumDeclaration(F.NewModifierList([F.NewModifier(Kind.ConstKeyword)]), Id("E"), List());
            AstUtil.SetParentInChildren(constEnum);
            var ns = Namespace("N", constEnum);
            Assert.Equal(ModuleInstanceState.ConstEnumOnly, AstUtil.GetModuleInstanceState(ns));
            Assert.False(AstUtil.IsInstantiatedModule(ns, false));
            Assert.True(AstUtil.IsInstantiatedModule(ns, true));
        });
    }

    // NodeHasName

    [Fact]
    public void NodeHasNameLooksThroughVariableStatements()
    {
        var statement = F.NewVariableStatement(null, F.NewVariableDeclarationList(
            List(F.NewVariableDeclaration(Id("a"), null, null, null), F.NewVariableDeclaration(Id("b"), null, null, null)), NodeFlags.Let));
        Assert.True(AstUtil.NodeHasName(statement, Id("b")));
        Assert.False(AstUtil.NodeHasName(statement, Id("c")));
        Assert.True(AstUtil.NodeHasName(Interface("I"), Id("I")));
        Assert.False(AstUtil.NodeHasName(F.NewExpressionStatement(Id("I")), Id("I")));
    }

    // GetThisContainer / GetSuperContainer / IsInTopLevelContext

    private static (Node fn, Node arrow, Node x) FunctionWithArrow()
    {
        // function f() { () => x; }
        var x = Id("x");
        var arrow = F.NewArrowFunction(null, null, List(), null, null, F.NewToken(Kind.EqualsGreaterThanToken), x);
        var fn = F.NewFunctionDeclaration(null, null, Id("f"), null, List(), null, null, F.NewBlock(List(F.NewExpressionStatement(arrow)), true));
        AstUtil.SetParentInChildren(fn);
        return (fn, arrow, x);
    }

    [Fact]
    public void GetThisContainerSkipsOrStopsAtArrowFunctions()
    {
        var (fn, arrow, x) = FunctionWithArrow();
        Assert.Same(arrow, AstUtil.GetThisContainer(x, true, false));
        Assert.Same(fn, AstUtil.GetThisContainer(x, false, false));
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetThisContainer(Id("orphan"), false, false));
    }

    [Fact]
    public void GetSuperContainerHonoursStopOnFunctions()
    {
        var (fn, arrow, x) = FunctionWithArrow();
        Assert.Same(arrow, AstUtil.GetSuperContainer(x, true));
        Assert.Null(AstUtil.GetSuperContainer(x, false));
        _ = fn;
    }

    [Fact]
    public void GetNewTargetContainerFindsFunction()
    {
        var (fn, _, x) = FunctionWithArrow();
        Assert.Same(fn, AstUtil.GetNewTargetContainer(x));
    }

    [Fact]
    public void GetImmediatelyInvokedFunctionExpressionSkipsParentheses()
    {
        RunPorted(() =>
        {
            // (() => 1)()
            var arrow = F.NewArrowFunction(null, null, List(), null, null, F.NewToken(Kind.EqualsGreaterThanToken), Num("1"));
            var call = F.NewCallExpression(F.NewParenthesizedExpression(arrow), null, null, List(), NodeFlags.None);
            AstUtil.SetParentInChildren(call);
            Assert.Same(call, AstUtil.GetImmediatelyInvokedFunctionExpression(arrow));
        });
    }

    // IsPartOfTypeNode / IsPartOfTypeQuery / IsExpressionNode

    [Fact]
    public void IsPartOfTypeNodeOnQualifiedName()
    {
        // let v: A.B.C;  Only C and A.B.C are type nodes.
        var a = Id("A");
        var b = Id("B");
        var c = Id("C");
        var inner = F.NewQualifiedName(a, b);
        var outer = F.NewQualifiedName(inner, c);
        var typeRef = F.NewTypeReferenceNode(outer, null);
        var decl = F.NewVariableDeclaration(Id("v"), null, typeRef, null);
        AstUtil.SetParentInChildren(decl);
        Assert.True(AstUtil.IsPartOfTypeNode(typeRef));
        Assert.True(AstUtil.IsPartOfTypeNode(c));
        Assert.True(AstUtil.IsPartOfTypeNode(outer));
        Assert.False(AstUtil.IsPartOfTypeNode(b));
        Assert.False(AstUtil.IsPartOfTypeNode(inner));
        Assert.False(AstUtil.IsPartOfTypeNode(a));
    }

    [Fact]
    public void IsPartOfTypeNodeInTypeArgumentsAndTypeQuery()
    {
        // f<T>(); typeof q.r
        var typeArg = F.NewTypeReferenceNode(Id("T"), null);
        var call = F.NewCallExpression(Id("f"), null, List(typeArg), List(), NodeFlags.None);
        AstUtil.SetParentInChildren(call);
        Assert.True(AstUtil.IsPartOfTypeNode(typeArg.AsTypeReferenceNode().TypeName));

        var r = Id("r");
        var query = F.NewTypeQueryNode(F.NewQualifiedName(Id("q"), r), null);
        AstUtil.SetParentInChildren(query);
        Assert.False(AstUtil.IsPartOfTypeNode(r));
        Assert.True(AstUtil.IsPartOfTypeQuery(r));
        Assert.False(AstUtil.IsPartOfTypeQuery(typeArg.AsTypeReferenceNode().TypeName));
    }

    [Fact]
    public void IsPartOfTypeNodeOnVoid()
    {
        var voidType = F.NewKeywordTypeNode(Kind.VoidKeyword);
        var decl = F.NewVariableDeclaration(Id("v"), null, voidType, null);
        AstUtil.SetParentInChildren(decl);
        Assert.True(AstUtil.IsPartOfTypeNode(voidType));
    }

    [Fact]
    public void IsExpressionNodeOfIdentifiers()
    {
        RunPorted(() =>
        {
            // const v = init;
            var name = Id("v");
            var init = Id("init");
            var decl = F.NewVariableDeclaration(name, null, null, init);
            AstUtil.SetParentInChildren(decl);
            Assert.True(AstUtil.IsExpressionNode(init));
            Assert.False(AstUtil.IsExpressionNode(name));
        });
    }

    [Fact]
    public void IsInExpressionContextOfStatements()
    {
        // return e; for (i; c; n) ;
        var e = Id("e");
        var ret = F.NewReturnStatement(e);
        AstUtil.SetParentInChildren(ret);
        Assert.True(AstUtil.IsInExpressionContext(e));

        var i = Id("i");
        var c = Id("c");
        var n = Id("n");
        var forStatement = F.NewForStatement(i, c, n, F.NewEmptyStatement());
        AstUtil.SetParentInChildren(forStatement);
        Assert.True(AstUtil.IsInExpressionContext(i));
        Assert.True(AstUtil.IsInExpressionContext(c));
        Assert.True(AstUtil.IsInExpressionContext(n));
    }

    [Fact]
    public void PrivateIdentifierInExpression()
    {
        var priv = F.NewPrivateIdentifier("#x");
        var bin = F.NewBinaryExpression(null, priv, null, F.NewToken(Kind.InKeyword), Id("o"));
        AstUtil.SetParentInChildren(bin);
        Assert.True(AstUtil.IsExpressionNode(priv));
        Assert.True(AstUtil.IsExpressionNode(bin));
    }

    // Property names

    [Fact]
    public void TryGetTextOfPropertyName()
    {
        Assert.Equal(("a", true), AstUtil.TryGetTextOfPropertyName(Id("a")));
        Assert.Equal(("s", true), AstUtil.TryGetTextOfPropertyName(Str("s")));
        Assert.Equal(("1", true), AstUtil.TryGetTextOfPropertyName(F.NewComputedPropertyName(Num("1"))));
        Assert.Equal(("", false), AstUtil.TryGetTextOfPropertyName(F.NewComputedPropertyName(Id("k"))));
        Assert.Equal(("ns:n", true), AstUtil.TryGetTextOfPropertyName(F.NewJsxNamespacedName(Id("ns"), Id("n"))));
        Assert.Equal("", AstUtil.GetTextOfPropertyName(F.NewComputedPropertyName(Id("k"))));
    }

    [Fact]
    public void IsDynamicName()
    {
        Assert.False(AstUtil.IsDynamicName(F.NewComputedPropertyName(Str("s"))));
        Assert.False(AstUtil.IsDynamicName(Id("a")));
        Assert.True(AstUtil.IsComputedNonLiteralName(F.NewComputedPropertyName(Id("k"))));
        Assert.False(AstUtil.IsComputedNonLiteralName(F.NewComputedPropertyName(Str("k"))));
        RunPorted(() =>
        {
            Assert.True(AstUtil.IsDynamicName(F.NewComputedPropertyName(Id("k"))));
            Assert.False(AstUtil.IsDynamicName(F.NewComputedPropertyName(F.NewPrefixUnaryExpression(Kind.MinusToken, Num("1")))));
        });
    }

    [Fact]
    public void EntityNameToString()
    {
        RunPorted(() =>
        {
            var name = F.NewQualifiedName(F.NewQualifiedName(Id("a"), Id("b")), Id("c"));
            Assert.Equal("a.b.c", AstUtil.EntityNameToString(name, null));
            var access = F.NewPropertyAccessExpression(F.NewKeywordExpression(Kind.ThisKeyword), null, Id("p"), NodeFlags.None);
            Assert.Equal("this.p", AstUtil.EntityNameToString(access, null));
            Assert.Equal("ns:n", AstUtil.EntityNameToString(F.NewJsxNamespacedName(Id("ns"), Id("n")), null));
        });
        Assert.Throws<InvalidOperationException>(() => AstUtil.EntityNameToString(Str("s"), null));
    }

    [Fact]
    public void EntityNameExpressions()
    {
        var dotted = F.NewPropertyAccessExpression(F.NewPropertyAccessExpression(Id("a"), null, Id("b"), NodeFlags.None), null, Id("c"), NodeFlags.None);
        Assert.True(AstUtil.IsEntityNameExpression(dotted));
        Assert.True(AstUtil.IsDottedName(dotted));
        Assert.Same(dotted.AsPropertyAccessExpression().Expression.AsPropertyAccessExpression().Expression, AstUtil.GetFirstIdentifier(dotted));

        var thisAccess = F.NewPropertyAccessExpression(F.NewKeywordExpression(Kind.ThisKeyword), null, Id("p"), NodeFlags.None);
        Assert.False(AstUtil.IsEntityNameExpression(thisAccess));
        Assert.True(AstUtil.IsEntityNameExpressionEx(thisAccess, true));
        Assert.True(AstUtil.IsDottedName(thisAccess));

        var element = F.NewElementAccessExpression(Id("a"), null, Str("k"), NodeFlags.None);
        Assert.False(AstUtil.IsEntityNameExpression(element));
        Assert.True(AstUtil.IsEntityNameExpressionEx(element, true));
        Assert.False(AstUtil.IsEntityNameExpressionEx(F.NewElementAccessExpression(Id("a"), null, Id("k"), NodeFlags.None), true));
        Assert.Same(element.AsElementAccessExpression().Expression, AstUtil.GetLeftmostAccessExpression(element));
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetFirstIdentifier(Str("s")));
    }

    // Heritage clauses

    [Fact]
    public void HeritageClauses()
    {
        var baseExpr = F.NewExpressionWithTypeArguments(Id("Base"), null);
        var iface = F.NewExpressionWithTypeArguments(Id("I"), null);
        var cls = F.NewClassDeclaration(null, Id("C"), null,
            List(F.NewHeritageClause(Kind.ExtendsKeyword, List(baseExpr)), F.NewHeritageClause(Kind.ImplementsKeyword, List(iface))), List());
        AstUtil.SetParentInChildren(cls);
        Assert.Equal([baseExpr], AstUtil.GetExtendsHeritageClauseElements(cls));
        Assert.Equal([iface], AstUtil.GetImplementsHeritageClauseElements(cls));
        Assert.Same(baseExpr.AsExpressionWithTypeArguments().Expression, AstUtil.GetHeritageClauseElementName(baseExpr));
        Assert.Null(AstUtil.GetHeritageElements(Interface("J"), Kind.ExtendsKeyword));
        Assert.Null(AstUtil.GetHeritageClause(Id("x"), Kind.ExtendsKeyword));
        RunPorted(() =>
        {
            Assert.False(AstUtil.IsPartOfTypeNode(baseExpr)); // class extends: an expression
            Assert.True(AstUtil.IsPartOfTypeNode(iface));     // class implements: a type
        });
    }

    // Labels

    [Fact]
    public void LabelNames()
    {
        var label = Id("l");
        var labeled = F.NewLabeledStatement(label, F.NewEmptyStatement());
        AstUtil.SetParentInChildren(labeled);
        Assert.True(AstUtil.IsLabelOfLabeledStatement(label));
        Assert.False(AstUtil.IsLabelOfLabeledStatement(labeled)); // not an identifier
        var other = Id("x");
        AstUtil.SetParentInChildren(F.NewExpressionStatement(other));
        Assert.False(AstUtil.IsLabelOfLabeledStatement(other));
        RunPorted(() =>
        {
            var target = Id("l");
            var brk = F.NewBreakStatement(target);
            AstUtil.SetParentInChildren(brk);
            Assert.True(AstUtil.IsJumpStatementTarget(target));
            Assert.True(AstUtil.IsLabelName(target));
            Assert.True(AstUtil.IsLabelName(label));
        });
    }

    // Const assertions

    [Fact]
    public void ConstAssertions()
    {
        var asConst = F.NewAsExpression(Id("x"), F.NewTypeReferenceNode(Id("const"), null));
        Assert.True(AstUtil.IsConstAssertion(asConst));
        Assert.False(AstUtil.IsConstAssertion(F.NewAsExpression(Id("x"), F.NewTypeReferenceNode(Id("T"), null))));
        Assert.False(AstUtil.IsConstTypeReference(F.NewTypeReferenceNode(Id("const"), List(F.NewKeywordTypeNode(Kind.StringKeyword)))));
        Assert.True(AstUtil.IsConstTypeReference(F.NewTypeReferenceNode(Id("const"), List())));
    }

    // Imports / exports / require

    [Fact]
    public void ExternalModuleNameAndAttributes()
    {
        var spec = Str("m");
        var import = F.NewImportDeclaration(null, F.NewImportClause(Kind.Unknown, Id("d"), null), spec, null);
        Assert.Same(spec, AstUtil.GetExternalModuleName(import));
        Assert.True(AstUtil.HasImportAttributes(import));
        Assert.Null(AstUtil.GetImportAttributes(import));
        Assert.True(AstUtil.IsDefaultImport(import));
        Assert.Null(AstUtil.GetNamespaceDeclarationNode(import));

        var ns = F.NewNamespaceImport(Id("ns"));
        var nsImport = F.NewImportDeclaration(null, F.NewImportClause(Kind.Unknown, null, ns), Str("m"), null);
        Assert.Same(ns, AstUtil.GetNamespaceDeclarationNode(nsImport));
        Assert.False(AstUtil.IsDefaultImport(nsImport));

        var arg = Str("m");
        var call = F.NewCallExpression(F.NewKeywordExpression(Kind.ImportKeyword), null, null, List(arg), NodeFlags.None);
        Assert.Same(arg, AstUtil.GetExternalModuleName(call));
        Assert.Null(AstUtil.GetExternalModuleName(F.NewCallExpression(F.NewKeywordExpression(Kind.ImportKeyword), null, null, List(), NodeFlags.None)));
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetExternalModuleName(Id("x")));
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetImportAttributes(Id("x")));
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetNamespaceDeclarationNode(Id("x")));

        var ambient = F.NewModuleDeclaration(null, Kind.ModuleKeyword, Str("mod"), null, null);
        Assert.Same(ambient.Name(), AstUtil.GetExternalModuleName(ambient));
        Assert.True(AstUtil.IsAmbientModule(ambient));
        Assert.True(AstUtil.IsModuleWithStringLiteralName(ambient));
        Assert.Equal(SemanticMeaning.Namespace | SemanticMeaning.Value, AstUtil.GetMeaningFromDeclaration(ambient));
        var global = F.NewModuleDeclaration(null, Kind.GlobalKeyword, Id("global"), null, null);
        Assert.True(AstUtil.IsGlobalScopeAugmentation(global));
        Assert.True(AstUtil.IsAmbientModule(global));
        Assert.Null(AstUtil.GetExternalModuleName(global));
    }

    [Fact]
    public void ImportCallsAndPhases()
    {
        var importCall = F.NewCallExpression(F.NewKeywordExpression(Kind.ImportKeyword), null, null, List(Str("m")), NodeFlags.None);
        Assert.True(AstUtil.IsImportCall(importCall));
        Assert.False(AstUtil.IsSourcePhaseImport(importCall));

        var source = F.NewMetaProperty(Kind.ImportKeyword, Id("source"));
        var sourceCall = F.NewCallExpression(source, null, null, List(Str("m")), NodeFlags.None);
        AstUtil.SetParentInChildren(sourceCall);
        Assert.True(AstUtil.IsImportCall(sourceCall));
        Assert.True(AstUtil.IsSourcePhaseImportCall(sourceCall));
        Assert.True(AstUtil.IsSourcePhaseImport(sourceCall));
        Assert.False(AstUtil.IsExpressionNode(source)); // `import.source` in `import.source(...)` is not an expression

        var sourceImport = F.NewImportDeclaration(null, F.NewImportClause(Kind.SourceKeyword, Id("x"), null), Str("m"), null);
        Assert.True(AstUtil.IsSourcePhaseImport(sourceImport));

        var superCall = F.NewCallExpression(F.NewKeywordExpression(Kind.SuperKeyword), null, null, List(), NodeFlags.None);
        Assert.True(AstUtil.IsSuperCall(superCall));
    }

    [Fact]
    public void RequireCalls()
    {
        var require = F.NewCallExpression(Id("require"), null, null, List(Str("m")), NodeFlags.None);
        Assert.True(AstUtil.IsRequireCall(require, true));
        Assert.False(AstUtil.IsRequireCall(F.NewCallExpression(Id("require"), null, null, List(Id("m")), NodeFlags.None), true));
        Assert.True(AstUtil.IsRequireCall(F.NewCallExpression(Id("require"), null, null, List(Id("m")), NodeFlags.None), false));
        Assert.False(AstUtil.IsRequireCall(F.NewCallExpression(Id("require"), null, null, List(Str("a"), Str("b")), NodeFlags.None), false));
        Assert.False(AstUtil.IsRequireCall(F.NewCallExpression(Id("load"), null, null, List(Str("m")), NodeFlags.None), false));
        Assert.False(AstUtil.IsRequireCall(Id("require"), false));
    }

    [Fact]
    public void TypeOnlyImportsAndExports()
    {
        var typeClause = F.NewImportClause(Kind.TypeKeyword, Id("T"), null);
        var typeImport = F.NewImportDeclaration(null, typeClause, Str("m"), null);
        AstUtil.SetParentInChildren(typeImport);
        Assert.True(AstUtil.IsTypeOnlyImportDeclaration(typeClause));
        Assert.True(AstUtil.IsTypeOnlyImportOrExportDeclaration(typeClause));
        Assert.True(AstUtil.IsExclusivelyTypeOnlyImportOrExport(typeImport));

        // export type * from "m" (no clause) / export type { x } (clause)
        var starExport = F.NewExportDeclaration(null, true, null, Str("m"), null);
        Assert.True(AstUtil.IsTypeOnlyImportOrExportDeclaration(starExport));
        Assert.True(AstUtil.IsExclusivelyTypeOnlyImportOrExport(starExport));
        var spec = F.NewExportSpecifier(false, null, Id("x"));
        var namedExport = F.NewExportDeclaration(null, true, F.NewNamedExports(List(spec)), null, null);
        AstUtil.SetParentInChildren(namedExport);
        Assert.False(AstUtil.IsTypeOnlyImportOrExportDeclaration(namedExport));
        Assert.True(AstUtil.IsTypeOnlyImportOrExportDeclaration(spec)); // via parent.parent
    }

    // Symbols

    [Fact]
    public void SymbolHelpers()
    {
        Assert.False(AstUtil.IsNonLocalAlias(null, SymbolFlags.None));
        var alias = AstUtil.NewSymbol();
        alias.SetFlags(SymbolFlags.Alias);
        Assert.True(AstUtil.IsNonLocalAlias(alias, SymbolFlags.Value));
        alias.SetFlags(SymbolFlags.Alias | SymbolFlags.Variable);
        Assert.False(AstUtil.IsNonLocalAlias(alias, SymbolFlags.Variable));
        alias.SetFlags(SymbolFlags.Alias | SymbolFlags.Assignment | SymbolFlags.Variable);
        Assert.True(AstUtil.IsNonLocalAlias(alias, SymbolFlags.Variable));

        var sym = AstUtil.NewSymbol();
        var iface = Interface("I");
        var ns = Namespace("I");
        sym.SetDeclarations([iface, ns]);
        Assert.Same(ns, AstUtil.GetDeclarationOfKind(sym, Kind.ModuleDeclaration));
        Assert.Null(AstUtil.GetDeclarationOfKind(sym, Kind.ClassDeclaration));
    }

    // Module format

    [Theory]
    [InlineData("/a/b.mts", "", ModuleKind.ESNext)]
    [InlineData("/a/b.d.mts", "commonjs", ModuleKind.ESNext)]
    [InlineData("/a/b.cjs", "module", ModuleKind.CommonJS)]
    [InlineData("/a/b.ts", "module", ModuleKind.ESNext)]
    [InlineData("/a/b.tsx", "", ModuleKind.CommonJS)]
    [InlineData("/a/b.json", "module", ModuleKind.None)]
    public void ImpliedNodeFormatForFile(string fileName, string packageJsonType, ModuleKind expected)
    {
        Assert.Equal(expected, AstUtil.GetImpliedNodeFormatForFile(TsPathUtil.RootedFilePathFromAbsolute(fileName), packageJsonType));
    }

    [Fact]
    public void EmitModuleFormatOfFile()
    {
        var options = new CompilerOptions { Module = ModuleKind.ESNext };
        var cjs = new SourceFileMetaData { ImpliedNodeFormat = ModuleKind.CommonJS, PackageJsonType = "" };
        Assert.Equal(ModuleKind.CommonJS, AstUtil.GetEmitModuleFormatOfFileWorker(TsPathUtil.RootedFilePathFromAbsolute("/a.cts"), options, cjs));
        Assert.Equal(ModuleKind.ESNext, AstUtil.GetEmitModuleFormatOfFileWorker(TsPathUtil.RootedFilePathFromAbsolute("/a.ts"), options, cjs));
    }

    // Pragmas / JSX implicit import

    private static SourceFile FileWithPragmas(params (string name, string factory)[] pragmas)
    {
        var file = F.NewSourceFile(new SourceFileParseOptions { FileName = TsPathUtil.RootedFilePathFromAbsolute("/a.tsx") }, "", List(), F.NewToken(Kind.EndOfFile)).AsSourceFile();
        file.Pragmas = [];
        foreach (var (name, factory) in pragmas)
        {
            file.Pragmas.Add(new Pragma { Name = name, Args = new Dictionary<string, PragmaArgument> { ["factory"] = new PragmaArgument { Name = "factory", Value = factory } } });
        }
        return file;
    }

    [Fact]
    public void PragmasLastOneWins()
    {
        var file = FileWithPragmas(("jsx", "h"), ("jsx", "jsx2"));
        var pragma = AstUtil.GetPragmaFromSourceFile(file, "jsx");
        Assert.NotNull(pragma);
        Assert.Equal("jsx2", AstUtil.GetPragmaArgument(pragma, "factory"));
        Assert.Equal("", AstUtil.GetPragmaArgument(pragma, "other"));
        Assert.Null(AstUtil.GetPragmaFromSourceFile(file, "jsxfrag"));
        Assert.Null(AstUtil.GetPragmaFromSourceFile(null, "jsx"));
        Assert.Equal("", AstUtil.GetPragmaArgument(null, "factory"));
        Assert.Equal("", AstUtil.GetPragmaArgument(new Pragma { Name = "x" }, "factory")); // nil Args map
    }

    [Fact]
    public void JsxImplicitImportBase()
    {
        var none = FileWithPragmas();
        Assert.Equal("", AstUtil.GetJSXImplicitImportBase(new CompilerOptions(), none));
        Assert.Equal("react", AstUtil.GetJSXImplicitImportBase(new CompilerOptions { Jsx = JsxEmit.ReactJSX }, none));
        Assert.Equal("solid-js", AstUtil.GetJSXImplicitImportBase(new CompilerOptions { JsxImportSource = "solid-js" }, none));
        Assert.Equal("preact", AstUtil.GetJSXImplicitImportBase(new CompilerOptions { JsxImportSource = "solid-js" }, FileWithPragmas(("jsximportsource", "preact"))));
        Assert.Equal("", AstUtil.GetJSXImplicitImportBase(new CompilerOptions { Jsx = JsxEmit.ReactJSX }, FileWithPragmas(("jsxruntime", "classic"))));
        Assert.Equal("react", AstUtil.GetJSXImplicitImportBase(new CompilerOptions(), FileWithPragmas(("jsxruntime", "automatic"))));

        Assert.Equal("", AstUtil.GetJSXRuntimeImport("", new CompilerOptions()));
        Assert.Equal("react/jsx-runtime", AstUtil.GetJSXRuntimeImport("react", new CompilerOptions { Jsx = JsxEmit.ReactJSX }));
        Assert.Equal("react/jsx-dev-runtime", AstUtil.GetJSXRuntimeImport("react", new CompilerOptions { Jsx = JsxEmit.ReactJSXDev }));
    }

    [Fact]
    public void CheckJsAndPlainJs()
    {
        var file = FileWithPragmas();
        file.ScriptKind = ScriptKind.JS;
        Assert.True(AstUtil.IsPlainJSFile(file, Tristate.TSUnknown));
        Assert.False(AstUtil.IsPlainJSFile(file, Tristate.TSFalse));
        Assert.False(AstUtil.IsCheckJSEnabledForFile(file, new CompilerOptions()));
        Assert.True(AstUtil.IsCheckJSEnabledForFile(file, new CompilerOptions { CheckJs = Tristate.TSTrue }));
        file.CheckJsDirective = new CheckJsDirective { Enabled = false };
        Assert.False(AstUtil.IsPlainJSFile(file, Tristate.TSUnknown));
        Assert.False(AstUtil.IsCheckJSEnabledForFile(file, new CompilerOptions { CheckJs = Tristate.TSTrue }));
        Assert.False(AstUtil.IsPlainJSFile(null, Tristate.TSUnknown));
    }

    // GetNodeAtPosition / ForEachDynamicImportOrRequireCall

    private static Node At(Node node, int pos, int end)
    {
        node.Loc = new TextRange(pos, end);
        return node;
    }

    [Fact]
    public void GetNodeAtPositionDescendsToInnermostNonTokenNode()
    {
        // "a; f(b);"
        var a = At(Id("a"), 0, 1);
        var s1 = At(F.NewExpressionStatement(a), 0, 2);
        var b = At(Id("b"), 5, 6);
        var call = At(F.NewCallExpression(At(Id("f"), 2, 4), null, null, List(b), NodeFlags.None), 2, 7);
        var s2 = At(F.NewExpressionStatement(call), 2, 8);
        var eof = At(F.NewToken(Kind.EndOfFile), 8, 8);
        var file = F.NewSourceFile(new SourceFileParseOptions { FileName = TsPathUtil.RootedFilePathFromAbsolute("/a.ts") }, "a; f(b);", List(s1, s2), eof).AsSourceFile();
        At(file, 0, 8);
        AstUtil.SetParentInChildren(file);

        Assert.Same(s1, AstUtil.GetNodeAtPosition(file, 0, false)); // identifiers are tokens: not descended into
        Assert.Same(call, AstUtil.GetNodeAtPosition(file, 2, false));
        Assert.Same(call, AstUtil.GetNodeAtPosition(file, 5, true));
        Assert.Same(s2, AstUtil.GetNodeAtPosition(file, 7, false));
        Assert.Same(file, AstUtil.GetNodeAtPosition(file, 8, false)); // EndOfFile is a token kind
        Assert.True(AstUtil.nodeContainsPosition(s2, 2));
        Assert.False(AstUtil.nodeContainsPosition(s2, 8));
        Assert.False(AstUtil.nodeContainsPosition(eof, 8));
    }

    [Fact]
    public void ForEachDynamicImportCall()
    {
        RunPorted(() =>
        {
            // "import('m'); x;"
            var arg = At(Str("m"), 7, 10);
            var call = At(F.NewCallExpression(At(F.NewKeywordExpression(Kind.ImportKeyword), 0, 6), null, null, List(arg), NodeFlags.None), 0, 11);
            var s1 = At(F.NewExpressionStatement(call), 0, 12);
            var s2 = At(F.NewExpressionStatement(At(Id("x"), 12, 14)), 12, 15);
            var file = F.NewSourceFile(new SourceFileParseOptions { FileName = TsPathUtil.RootedFilePathFromAbsolute("/a.ts") }, "import('m'); x;", List(s1, s2), At(F.NewToken(Kind.EndOfFile), 15, 15)).AsSourceFile();
            At(file, 0, 15);
            AstUtil.SetParentInChildren(file);
            var seen = new List<(Node, Node)>();
            Assert.False(AstUtil.ForEachDynamicImportOrRequireCall(file, false, true, (n, a) =>
            {
                seen.Add((n, a));
                return false;
            }));
            Assert.Equal([(call, arg)], seen);
            Assert.True(AstUtil.ForEachDynamicImportOrRequireCall(file, false, true, static (_, _) => true));
        });
    }

    // Small predicates

    [Fact]
    public void KindPredicates()
    {
        Assert.True(AstUtil.IsContextualKeyword(Kind.AbstractKeyword));
        Assert.True(AstUtil.IsContextualKeyword(Kind.SourceKeyword));
        Assert.False(AstUtil.IsContextualKeyword(Kind.ClassKeyword));
        Assert.True(AstUtil.IsParameterPropertyModifier(Kind.PublicKeyword));
        Assert.True(AstUtil.IsParameterPropertyModifier(Kind.ReadonlyKeyword));
        Assert.False(AstUtil.IsParameterPropertyModifier(Kind.StaticKeyword));
        Assert.True(AstUtil.IsClassMemberModifier(Kind.StaticKeyword));
        Assert.True(AstUtil.IsClassMemberModifier(Kind.AccessorKeyword));
        Assert.False(AstUtil.IsClassMemberModifier(Kind.AsyncKeyword));
        Assert.True(AstUtil.NodeHasKind(Id("x"), Kind.Identifier));
        Assert.False(AstUtil.NodeHasKind(null, Kind.Identifier));
        Assert.True(AstUtil.IsQuestionToken(F.NewToken(Kind.QuestionToken)));
        Assert.False(AstUtil.IsQuestionToken(null));
        Assert.True(AstUtil.IsPropertyAccessOrQualifiedName(F.NewQualifiedName(Id("a"), Id("b"))));
        Assert.True(AstUtil.IsParameterLike(F.NewTypeParameterDeclaration(null, Id("T"), null, null, null)));
        Assert.True(AstUtil.IsInstanceOfExpression(F.NewBinaryExpression(null, Id("a"), null, F.NewToken(Kind.InstanceOfKeyword), Id("B"))));
        Assert.True(AstUtil.IsCallLikeExpression(F.NewBinaryExpression(null, Id("a"), null, F.NewToken(Kind.InstanceOfKeyword), Id("B"))));
        Assert.False(AstUtil.IsJsxCallLike(Id("a")));
        Assert.True(AstUtil.IsWhitespaceOnlyJsxText(F.NewJsxText("  ", true)));
        Assert.False(AstUtil.IsNonWhitespaceToken(F.NewJsxText("  ", true)));
        Assert.True(AstUtil.IsNonWhitespaceToken(F.NewJsxText("a", false)));
    }

    [Fact]
    public void MeaningFromDeclaration()
    {
        Assert.Equal(SemanticMeaning.Value, AstUtil.GetMeaningFromDeclaration(F.NewVariableDeclaration(Id("v"), null, null, null)));
        Assert.Equal(SemanticMeaning.Type, AstUtil.GetMeaningFromDeclaration(Interface("I")));
        Assert.Equal(SemanticMeaning.Value | SemanticMeaning.Type, AstUtil.GetMeaningFromDeclaration(F.NewClassDeclaration(null, Id("C"), null, null, List())));
        Assert.Equal(SemanticMeaning.All, AstUtil.GetMeaningFromDeclaration(F.NewEnumDeclaration(null, Id("E"), List())));
        Assert.Equal(SemanticMeaning.All, AstUtil.GetMeaningFromDeclaration(Id("x")));
    }

    [Fact]
    public void BlockScopes()
    {
        Assert.True(AstUtil.IsBlockScope(F.NewForStatement(null, null, null, F.NewEmptyStatement()), null));
        Assert.False(AstUtil.IsBlockScope(Id("x"), null));
        RunPorted(() =>
        {
            var (fn, _, x) = FunctionWithArrow();
            // The function body block is not a block scope; the arrow function is.
            Assert.False(AstUtil.IsBlockScope(fn.Body(), fn));
            Assert.Same(x.Parent, AstUtil.GetEnclosingBlockScopeContainer(x));
        });
    }

    [Fact]
    public void ModuleKindsAndSourceFiles()
    {
        Assert.True(AstUtil.isCommonJSContainingModuleKind(ModuleKind.CommonJS));
        Assert.True(AstUtil.isCommonJSContainingModuleKind(ModuleKind.Node16));
        Assert.True(AstUtil.isCommonJSContainingModuleKind(ModuleKind.NodeNext));
        Assert.False(AstUtil.isCommonJSContainingModuleKind(ModuleKind.ESNext));

        var file = FileWithPragmas();
        Assert.False(AstUtil.IsExternalModule(file));
        Assert.True(AstUtil.IsGlobalSourceFile(file));
        file.CommonJSModuleIndicator = file.AsNode();
        Assert.True(AstUtil.IsExternalOrCommonJSModule(file));
        Assert.False(AstUtil.IsGlobalSourceFile(file));
        Assert.True(AstUtil.IsEffectiveExternalModule(file, new CompilerOptions { Module = ModuleKind.CommonJS }));
        Assert.False(AstUtil.IsEffectiveExternalModule(file, new CompilerOptions { Module = ModuleKind.ESNext }));
        file.ScriptKind = ScriptKind.JSON;
        Assert.True(AstUtil.IsJsonSourceFile(file));
    }
}

/// <summary>Cases that need real source text (parsed with the ported parser).</summary>
public class UtilitiesPart2ParserTests
{
    private static Node[] Statements(SourceFile file) => file.Statements.Nodes;

    [Fact]
    public void AssignmentDeclarationKindsInJS()
    {
        var file = ParseTestUtil.Parse("/a.js", string.Join("\n",
            "module.exports = x;",
            "exports.a = x;",
            "module.exports.a = x;",
            "this.a = x;",
            "F.a = x;",
            "F[\"a\"] = x;",
            "Object.defineProperty(exports, \"a\", {});",
            "Object.defineProperty(o, \"a\", {});",
            "x = 1;"));
        JSDeclarationKind[] expected =
        [
            JSDeclarationKind.ModuleExports,
            JSDeclarationKind.ExportsProperty,
            JSDeclarationKind.ExportsProperty,
            JSDeclarationKind.ThisProperty,
            JSDeclarationKind.Property,
            JSDeclarationKind.Property,
            JSDeclarationKind.ObjectDefinePropertyExports,
            JSDeclarationKind.ObjectDefinePropertyValue,
            JSDeclarationKind.None,
        ];
        Assert.Equal(expected.Length, Statements(file).Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], AstUtil.GetAssignmentDeclarationKind(Statements(file)[i].Expression()));
        }

        // In a TS file only the F.a / F["a"] forms are assignment declarations.
        var ts = ParseTestUtil.Parse("/a.ts", "module.exports = x;\nF.a = x;\nObject.defineProperty(exports, \"a\", {});");
        Assert.Equal(JSDeclarationKind.Property, AstUtil.GetAssignmentDeclarationKind(Statements(ts)[0].Expression()));
        Assert.Equal(JSDeclarationKind.Property, AstUtil.GetAssignmentDeclarationKind(Statements(ts)[1].Expression()));
        Assert.Equal(JSDeclarationKind.None, AstUtil.GetAssignmentDeclarationKind(Statements(ts)[2].Expression()));
    }

    private static Node FirstDeclaration(Node statement) =>
        statement.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0];

    [Fact]
    public void RequireDeclarationsInJS()
    {
        var file = ParseTestUtil.Parse("/a.js", string.Join("\n",
            "const x = require(\"x\");",
            "const { a } = require(\"x\");",
            "const y = require(\"x\").y;",
            "const z = 1;",
            "const w = require(x);",
            "const v = require(\"x\"), u = require(\"y\");"));
        var s = Statements(file);

        Assert.True(AstUtil.IsRequireVariableStatement(s[0]));
        Assert.True(AstUtil.IsRequireVariableStatement(s[1]));
        Assert.False(AstUtil.IsRequireVariableStatement(s[2]));
        Assert.False(AstUtil.IsRequireVariableStatement(s[3]));
        Assert.False(AstUtil.IsRequireVariableStatement(s[4]));
        Assert.True(AstUtil.IsRequireVariableStatement(s[5]));

        var x = FirstDeclaration(s[0]);
        Assert.True(AstUtil.IsVariableDeclarationInitializedToRequire(x));
        Assert.True(AstUtil.IsVariableDeclarationInitializedToBareOrAccessedRequire(x));
        Assert.Equal("x", AstUtil.GetModuleSpecifierOfBareOrAccessedRequire(x).Text());
        Assert.True(AstUtil.IsAliasSymbolDeclaration(x));

        // A binding element of a destructured require resolves to its variable declaration.
        var bindingElement = ParseTestUtil.Find(s[1], AstUtil.IsBindingElement);
        Assert.True(AstUtil.IsVariableDeclarationInitializedToRequire(bindingElement));
        Assert.True(AstUtil.IsAliasSymbolDeclaration(bindingElement));

        var y = FirstDeclaration(s[2]);
        Assert.False(AstUtil.IsVariableDeclarationInitializedToRequire(y));
        Assert.True(AstUtil.IsVariableDeclarationInitializedToBareOrAccessedRequire(y));
        Assert.Equal("x", AstUtil.GetModuleSpecifierOfBareOrAccessedRequire(y).Text());
        Assert.False(AstUtil.IsAliasSymbolDeclaration(y));

        var z = FirstDeclaration(s[3]);
        Assert.False(AstUtil.IsVariableDeclarationInitializedToBareOrAccessedRequire(z));
        Assert.Null(AstUtil.GetModuleSpecifierOfBareOrAccessedRequire(z));

        // Not JS: never a require declaration.
        var ts = ParseTestUtil.Parse("/a.ts", "const x = require(\"x\");");
        Assert.False(AstUtil.IsRequireVariableStatement(Statements(ts)[0]));
        Assert.False(AstUtil.IsVariableDeclarationInitializedToRequire(FirstDeclaration(Statements(ts)[0])));
    }

    private static List<string> DynamicImportsOrRequires(SourceFile file, bool includeTypeSpaceImports)
    {
        var result = new List<string>();
        AstUtil.ForEachDynamicImportOrRequireCall(file, includeTypeSpaceImports, true /*requireStringLiteralLikeArgument*/, (node, argument) =>
        {
            result.Add((node.Kind == Kind.ImportType ? "ImportType" : node.Kind == Kind.CallExpression ? "CallExpression" : "other") + ":" + argument.Text());
            return false;
        });
        return result;
    }

    [Fact]
    public void ForEachDynamicImportOrRequireCallOnRealFiles()
    {
        var js = ParseTestUtil.Parse("/a.js", string.Join("\n",
            "const a = require(\"a\");",
            "import(\"b\");",
            "/** @type {import(\"c\").T} */",
            "let t;",
            "require(x);"));
        Assert.Equal(["CallExpression:a", "CallExpression:b"], DynamicImportsOrRequires(js, false));
        Assert.Equal(["CallExpression:a", "CallExpression:b", "ImportType:c"], DynamicImportsOrRequires(js, true));

        // TS: require calls are not reported; type-space imports only when asked.
        var ts = ParseTestUtil.Parse("/a.ts", "const a = require(\"a\");\nimport(\"b\");\ntype T = import(\"d\").X;");
        Assert.Equal(["CallExpression:b"], DynamicImportsOrRequires(ts, false));
        Assert.Equal(["CallExpression:b", "ImportType:d"], DynamicImportsOrRequires(ts, true));
    }

    [Fact]
    public void ThisAndSuperContainersWithDecoratorsAndComputedNames()
    {
        var file = ParseTestUtil.Parse("/a.ts", string.Join("\n",
            "function outer() {",
            "  class C extends B {",
            "    @dec(this, super.x) m() { this; super.y; }",
            "    [this.x]() {}",
            "    constructor(@dec(this, super.z) p) { super(); }",
            "  }",
            "}"));
        var outer = Statements(file)[0];
        var thisNodes = ParseTestUtil.FindAll(file, n => n.Kind == Kind.ThisKeyword);
        Assert.Equal(4, thisNodes.Count);
        var cls = ParseTestUtil.Find(file, AstUtil.IsClassDeclaration);
        var method = cls.Members()[0];
        var computed = cls.Members()[1];

        // Decorator on a class element: resolved from the class's container.
        Assert.Same(outer, AstUtil.GetThisContainer(thisNodes[0], false, false));
        // Inside the method body.
        Assert.Same(method, AstUtil.GetThisContainer(thisNodes[1], false, false));
        // Class computed property name: the class's container, unless asked for the name itself.
        Assert.Same(outer, AstUtil.GetThisContainer(thisNodes[2], false, false));
        Assert.Same(computed.Name(), AstUtil.GetThisContainer(thisNodes[2], false, true));
        // Decorator on a constructor parameter.
        Assert.Same(outer, AstUtil.GetThisContainer(thisNodes[3], false, false));

        var superNodes = ParseTestUtil.FindAll(file, n => n.Kind == Kind.SuperKeyword);
        Assert.Equal(4, superNodes.Count);
        Assert.Same(outer, AstUtil.GetSuperContainer(superNodes[0], true));
        Assert.Null(AstUtil.GetSuperContainer(superNodes[0], false));
        Assert.Same(method, AstUtil.GetSuperContainer(superNodes[1], true));
        Assert.Same(outer, AstUtil.GetSuperContainer(superNodes[2], true));
        Assert.Same(cls.Members()[2], AstUtil.GetSuperContainer(superNodes[3], true));
    }
}

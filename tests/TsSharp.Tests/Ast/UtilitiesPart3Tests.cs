// Unit tests for the port of tsc/internal/ast/utilities.go lines 3122-end (Ast/Utilities.Part3.cs).
// Go has no unit tests for these helpers; the expectations below follow the Go source.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Tests.Parsing;
using Xunit;

namespace TsSharp.Tests.Ast;

public class UtilitiesPart3Tests
{
    private static readonly NodeFactory f = AstUtil.NewNodeFactory(default);

    /// <summary>
    /// Runs <paramref name="body"/>; if it reaches a not-yet-ported function of another utilities.go part (a
    /// "port: ..." stub, filled in by a concurrent lane), the test is skipped at run time instead of failing.
    /// </summary>
    private static void RunOrSkipOnStub(Action body)
    {
        try
        {
            body();
        }
        catch (NotImplementedException e) when (e.Message.StartsWith("port: ", StringComparison.Ordinal))
        {
            Assert.Skip("depends on unported stub: " + e.Message);
        }
    }

    private static Node Ident(string text) => f.NewIdentifier(text);

    private static Node WithLoc(Node node, int pos, int end)
    {
        node.Loc = new TextRange(pos, end);
        return node;
    }

    private static ModifierList Mods(params Kind[] kinds)
    {
        var nodes = new Node[kinds.Length];
        for (int i = 0; i < kinds.Length; i++)
        {
            nodes[i] = f.NewModifier(kinds[i]);
        }
        return f.NewModifierList(nodes);
    }

    // ---- CreateModifiersFromModifierFlags ----

    [Fact]
    public void CreateModifiersFromModifierFlags_NoFlags_ReturnsNil()
    {
        int calls = 0;
        var result = AstUtil.CreateModifiersFromModifierFlags(ModifierFlags.None, k => { calls++; return f.NewModifier(k); });
        Assert.Null(result);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void CreateModifiersFromModifierFlags_UsesGoOrder()
    {
        var flags = ModifierFlags.Async | ModifierFlags.Readonly | ModifierFlags.Export | ModifierFlags.Static;
        var result = AstUtil.CreateModifiersFromModifierFlags(flags, f.NewModifier);
        Assert.Equal([Kind.ExportKeyword, Kind.StaticKeyword, Kind.ReadonlyKeyword, Kind.AsyncKeyword], KindsOf(result));
    }

    [Fact]
    public void CreateModifiersFromModifierFlags_AllFlags_SkipsNonKeywordFlags()
    {
        var calls = new System.Collections.Generic.List<Kind>();
        var result = AstUtil.CreateModifiersFromModifierFlags(ModifierFlags.All, k => { calls.Add(k); return f.NewModifier(k); });
        Kind[] expected =
        [
            Kind.ExportKeyword, Kind.DeclareKeyword, Kind.DefaultKeyword, Kind.ConstKeyword, Kind.PublicKeyword,
            Kind.PrivateKeyword, Kind.ProtectedKeyword, Kind.AbstractKeyword, Kind.StaticKeyword, Kind.OverrideKeyword,
            Kind.ReadonlyKeyword, Kind.AccessorKeyword, Kind.AsyncKeyword, Kind.InKeyword, Kind.OutKeyword,
        ];
        Assert.Equal(expected, KindsOf(result));
        Assert.Equal(expected, calls.ToArray()); // createModifier is called once per flag, in order
    }

    private static Kind[] KindsOf(Node[] nodes)
    {
        var kinds = new Kind[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            kinds[i] = nodes[i].Kind;
        }
        return kinds;
    }

    // ---- ReplaceModifiers ----

    [Fact]
    public void ReplaceModifiers_PropertyDeclaration_KeepsOtherChildren()
    {
        var name = Ident("p");
        var init = f.NewNumericLiteral("1", TokenFlags.None);
        var prop = f.NewPropertyDeclaration(null, name, null, null, init);
        var mods = Mods(Kind.PrivateKeyword, Kind.StaticKeyword);

        var updated = AstUtil.ReplaceModifiers(f, prop, mods);

        Assert.NotSame(prop, updated);
        Assert.Equal(Kind.PropertyDeclaration, updated.Kind);
        Assert.Same(mods, updated.Modifiers());
        Assert.Same(name, updated.Name());
        Assert.Same(init, updated.Initializer());
        Assert.Equal(ModifierFlags.Private | ModifierFlags.Static, updated.ModifierFlags());
    }

    [Fact]
    public void ReplaceModifiers_SameModifiers_ReturnsOriginal()
    {
        var mods = Mods(Kind.ExportKeyword);
        var decl = f.NewClassDeclaration(mods, Ident("C"), null, null, f.NewNodeList([]));
        Assert.Same(decl, AstUtil.ReplaceModifiers(f, decl, mods));
    }

    [Fact]
    public void ReplaceModifiers_VariousDeclarationKinds()
    {
        var mods = Mods(Kind.ExportKeyword, Kind.DeclareKeyword);
        Node[] nodes =
        [
            f.NewParameterDeclaration(null, null, Ident("a"), null, null, null),
            f.NewClassDeclaration(null, Ident("C"), null, null, f.NewNodeList([])),
            f.NewFunctionDeclaration(null, null, Ident("fn"), null, f.NewNodeList([]), null, null, null),
            f.NewGetAccessorDeclaration(null, Ident("g"), null, f.NewNodeList([]), null, null, null),
            f.NewSetAccessorDeclaration(null, Ident("s"), null, f.NewNodeList([]), null, null, null),
            f.NewConstructorDeclaration(null, null, f.NewNodeList([]), null, null, null),
        ];
        foreach (var node in nodes)
        {
            var updated = AstUtil.ReplaceModifiers(f, node, mods);
            Assert.Equal(node.Kind, updated.Kind);
            Assert.Same(mods, updated.Modifiers());
            if (node.Kind != Kind.Constructor)
            {
                Assert.Same(node.Name(), updated.Name());
            }
        }
    }

    [Fact]
    public void ReplaceModifiers_NodeWithoutModifiers_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => AstUtil.ReplaceModifiers(f, Ident("x"), Mods()));
        Assert.Contains("Node that does not have modifiers tried to have modifier replaced: " + (short)Kind.Identifier, ex.Message);
    }

    // ---- GetTargetOfBindingOrAssignmentElement / TryGetPropertyNameOfBindingOrAssignmentElement ----

    [Fact]
    public void GetTargetOfBindingOrAssignmentElement_DeclarationBindingElements_ReturnName()
    {
        var name = Ident("a");
        Assert.Same(name, AstUtil.GetTargetOfBindingOrAssignmentElement(f.NewVariableDeclaration(name, null, null, null)));
        var pname = Ident("b");
        Assert.Same(pname, AstUtil.GetTargetOfBindingOrAssignmentElement(f.NewParameterDeclaration(null, null, pname, null, null, null)));
        var bname = Ident("c");
        Assert.Same(bname, AstUtil.GetTargetOfBindingOrAssignmentElement(f.NewBindingElement(null, Ident("p"), bname, null)));
    }

    [Fact]
    public void GetTargetOfBindingOrAssignmentElement_AssignmentForms() => RunOrSkipOnStub(() =>
    {
        // `b` in `({ a: b = 1 } = ...)`
        var b = Ident("b");
        var assign = f.NewBinaryExpression(null, b, null, f.NewToken(Kind.EqualsToken), f.NewNumericLiteral("1", TokenFlags.None));
        var pa = f.NewPropertyAssignment(null, Ident("a"), null, null, assign);
        Assert.Same(b, AstUtil.GetTargetOfBindingOrAssignmentElement(pa));

        // `a` in `({ a } = ...)`
        var shorthandName = Ident("a");
        var shorthand = f.NewShorthandPropertyAssignment(null, shorthandName, null, null, null, null);
        Assert.Same(shorthandName, AstUtil.GetTargetOfBindingOrAssignmentElement(shorthand));

        // `a` in `({ ...a } = ...)`
        var spreadTarget = Ident("a");
        Assert.Same(spreadTarget, AstUtil.GetTargetOfBindingOrAssignmentElement(f.NewSpreadAssignment(spreadTarget)));

        // `a` in `[...a] = ...`
        var restTarget = Ident("a");
        Assert.Same(restTarget, AstUtil.GetTargetOfBindingOrAssignmentElement(f.NewSpreadElement(restTarget)));

        // `a.b` in `[a.b] = ...`
        var access = f.NewPropertyAccessExpression(Ident("a"), null, Ident("b"), NodeFlags.None);
        Assert.Same(access, AstUtil.GetTargetOfBindingOrAssignmentElement(access));

        // compound assignment is not a binding target: `a += 1` is returned as-is
        var compound = f.NewBinaryExpression(null, Ident("a"), null, f.NewToken(Kind.PlusEqualsToken), f.NewNumericLiteral("1", TokenFlags.None));
        Assert.Same(compound, AstUtil.GetTargetOfBindingOrAssignmentElement(compound));
    });

    [Fact]
    public void TryGetPropertyNameOfBindingOrAssignmentElement_BindingElement()
    {
        var literal = f.NewStringLiteral("a", TokenFlags.None);
        var computed = f.NewBindingElement(null, f.NewComputedPropertyName(literal), Ident("b"), null);
        Assert.Same(literal, AstUtil.TryGetPropertyNameOfBindingOrAssignmentElement(computed));

        var propName = Ident("a");
        var plain = f.NewBindingElement(null, propName, Ident("b"), null);
        Assert.Same(propName, AstUtil.TryGetPropertyNameOfBindingOrAssignmentElement(plain));

        // no property name: falls back to the target (`a` in `let { a } = ...`), which is a property name
        var target = Ident("a");
        var noProp = f.NewBindingElement(null, null, target, null);
        Assert.Same(target, AstUtil.TryGetPropertyNameOfBindingOrAssignmentElement(noProp));
    }

    [Fact]
    public void GetRestIndicatorOfBindingOrAssignmentElement_Cases()
    {
        var dots = f.NewToken(Kind.DotDotDotToken);
        Assert.Same(dots, AstUtil.GetRestIndicatorOfBindingOrAssignmentElement(f.NewParameterDeclaration(null, dots, Ident("a"), null, null, null)));
        var dots2 = f.NewToken(Kind.DotDotDotToken);
        Assert.Same(dots2, AstUtil.GetRestIndicatorOfBindingOrAssignmentElement(f.NewBindingElement(dots2, null, Ident("a"), null)));
        var spread = f.NewSpreadElement(Ident("a"));
        Assert.Same(spread, AstUtil.GetRestIndicatorOfBindingOrAssignmentElement(spread));
        Assert.Null(AstUtil.GetRestIndicatorOfBindingOrAssignmentElement(f.NewVariableDeclaration(Ident("a"), null, null, null)));
    }

    [Fact]
    public void GetElementsOfBindingOrAssignmentPattern_Cases()
    {
        var x = Ident("x");
        var array = f.NewArrayLiteralExpression(f.NewNodeList([x]), false);
        Assert.Equal([x], AstUtil.GetElementsOfBindingOrAssignmentPattern(array));
        var prop = f.NewShorthandPropertyAssignment(null, Ident("y"), null, null, null, null);
        var obj = f.NewObjectLiteralExpression(f.NewNodeList([prop]), false);
        Assert.Equal([prop], AstUtil.GetElementsOfBindingOrAssignmentPattern(obj));
        Assert.Null(AstUtil.GetElementsOfBindingOrAssignmentPattern(Ident("z")));
    }

    [Fact]
    public void ContainsObjectRestOrSpread_DirectSpread()
    {
        var obj = f.NewObjectLiteralExpression(f.NewNodeList([f.NewSpreadAssignment(Ident("a"))]), false);
        Assert.True(AstUtil.ContainsObjectRestOrSpread(obj));
        var plain = f.NewObjectLiteralExpression(f.NewNodeList([f.NewShorthandPropertyAssignment(null, Ident("a"), null, null, null, null)]), false);
        Assert.False(AstUtil.ContainsObjectRestOrSpread(plain));
    }

    [Fact]
    public void ContainsObjectRestOrSpread_NestedSpread() => RunOrSkipOnStub(() =>
    {
        // `[{ ...a }]`: the object literal clears the non-ES marker on propagation, so the walk must find it.
        var inner = f.NewObjectLiteralExpression(f.NewNodeList([f.NewSpreadAssignment(Ident("a"))]), false);
        var array = f.NewArrayLiteralExpression(f.NewNodeList([inner]), false);
        Assert.True(AstUtil.ContainsObjectRestOrSpread(array));
    });

    // ---- TagNamesAreEquivalent ----

    [Fact]
    public void TagNamesAreEquivalent_Identifiers()
    {
        Assert.True(AstUtil.TagNamesAreEquivalent(Ident("div"), Ident("div")));
        Assert.False(AstUtil.TagNamesAreEquivalent(Ident("div"), Ident("span")));
        Assert.True(AstUtil.TagNamesAreEquivalent(f.NewKeywordExpression(Kind.ThisKeyword), f.NewKeywordExpression(Kind.ThisKeyword)));
        Assert.False(AstUtil.TagNamesAreEquivalent(Ident("this"), f.NewKeywordExpression(Kind.ThisKeyword)));
    }

    [Fact]
    public void TagNamesAreEquivalent_NamespacedAndPropertyAccess()
    {
        Assert.True(AstUtil.TagNamesAreEquivalent(f.NewJsxNamespacedName(Ident("svg"), Ident("rect")), f.NewJsxNamespacedName(Ident("svg"), Ident("rect"))));
        Assert.False(AstUtil.TagNamesAreEquivalent(f.NewJsxNamespacedName(Ident("svg"), Ident("rect")), f.NewJsxNamespacedName(Ident("svg"), Ident("circle"))));
        Assert.False(AstUtil.TagNamesAreEquivalent(f.NewJsxNamespacedName(Ident("a"), Ident("rect")), f.NewJsxNamespacedName(Ident("svg"), Ident("rect"))));

        Node Access(Node expr, string name) => f.NewPropertyAccessExpression(expr, null, Ident(name), NodeFlags.None);
        Assert.True(AstUtil.TagNamesAreEquivalent(Access(Access(Ident("a"), "b"), "c"), Access(Access(Ident("a"), "b"), "c")));
        Assert.False(AstUtil.TagNamesAreEquivalent(Access(Access(Ident("a"), "b"), "c"), Access(Access(Ident("x"), "b"), "c")));
        Assert.True(AstUtil.TagNamesAreEquivalent(Access(f.NewKeywordExpression(Kind.ThisKeyword), "c"), Access(f.NewKeywordExpression(Kind.ThisKeyword), "c")));
    }

    [Fact]
    public void TagNamesAreEquivalent_UnhandledKind_Throws()
    {
        var s = f.NewStringLiteral("a", TokenFlags.None);
        Assert.Throws<InvalidOperationException>(() => AstUtil.TagNamesAreEquivalent(s, f.NewStringLiteral("a", TokenFlags.None)));
    }

    // ---- Small predicates ----

    [Theory]
    [InlineData("Infinity", true)]
    [InlineData("-Infinity", true)]
    [InlineData("NaN", true)]
    [InlineData("nan", false)]
    [InlineData("+Infinity", false)]
    [InlineData("", false)]
    [InlineData("Infinity ", false)]
    public void IsInfinityOrNaNString_Cases(string name, bool expected)
    {
        Assert.Equal(expected, AstUtil.IsInfinityOrNaNString(name));
        Assert.Equal(expected, AstUtil.IsInfinityOrNaNString(name.AsSpan()));
    }

    [Fact]
    public void KindRangePredicates()
    {
        Assert.True(AstUtil.IsKeyword(Kind.BreakKeyword));
        Assert.True(AstUtil.IsKeyword(Kind.SourceKeyword));
        Assert.False(AstUtil.IsKeyword(Kind.Identifier));
        Assert.True(AstUtil.IsTrivia(Kind.SingleLineCommentTrivia));
        Assert.True(AstUtil.IsTrivia(Kind.ConflictMarkerTrivia));
        Assert.False(AstUtil.IsTrivia(Kind.Identifier));
        Assert.True(AstUtil.IsTemplateLiteralKind(Kind.NoSubstitutionTemplateLiteral));
        Assert.True(AstUtil.IsTemplateLiteralKind(Kind.TemplateTail));
        Assert.False(AstUtil.IsTemplateLiteralKind(Kind.StringLiteral));
    }

    [Fact]
    public void IsPrimitiveLiteralValue_Cases()
    {
        Node Neg(Node operand) => f.NewPrefixUnaryExpression(Kind.MinusToken, operand);
        Node Pos(Node operand) => f.NewPrefixUnaryExpression(Kind.PlusToken, operand);
        Node Num() => f.NewNumericLiteral("1", TokenFlags.None);
        Node Big() => f.NewBigIntLiteral("1n", TokenFlags.None);

        Assert.True(AstUtil.IsPrimitiveLiteralValue(Num(), false));
        Assert.True(AstUtil.IsPrimitiveLiteralValue(f.NewKeywordExpression(Kind.TrueKeyword), false));
        Assert.False(AstUtil.IsPrimitiveLiteralValue(Big(), false));
        Assert.True(AstUtil.IsPrimitiveLiteralValue(Big(), true));
        Assert.True(AstUtil.IsPrimitiveLiteralValue(Neg(Num()), false));
        Assert.False(AstUtil.IsPrimitiveLiteralValue(Neg(Big()), false));
        Assert.True(AstUtil.IsPrimitiveLiteralValue(Neg(Big()), true));
        Assert.True(AstUtil.IsPrimitiveLiteralValue(Pos(Num()), false));
        Assert.False(AstUtil.IsPrimitiveLiteralValue(Pos(Big()), true));
        Assert.False(AstUtil.IsPrimitiveLiteralValue(Ident("x"), true));
    }

    [Fact]
    public void IsNamedEvaluationSource_Cases()
    {
        Node Fn() => f.NewNumericLiteral("1", TokenFlags.None);
        Assert.True(AstUtil.IsNamedEvaluationSource(f.NewVariableDeclaration(Ident("x"), null, null, Fn())));
        Assert.False(AstUtil.IsNamedEvaluationSource(f.NewVariableDeclaration(Ident("x"), null, null, null)));
        Assert.True(AstUtil.IsNamedEvaluationSource(f.NewPropertyAssignment(null, Ident("x"), null, null, Fn())));
        Assert.False(AstUtil.IsNamedEvaluationSource(f.NewPropertyAssignment(null, Ident("__proto__"), null, null, Fn())));
        Assert.False(AstUtil.IsNamedEvaluationSource(f.NewPropertyAssignment(null, f.NewStringLiteral("__proto__", TokenFlags.None), null, null, Fn())));
        Assert.True(AstUtil.IsNamedEvaluationSource(f.NewBinaryExpression(null, Ident("x"), null, f.NewToken(Kind.BarBarEqualsToken), Fn())));
        Assert.False(AstUtil.IsNamedEvaluationSource(f.NewBinaryExpression(null, Ident("x"), null, f.NewToken(Kind.PlusEqualsToken), Fn())));
        Assert.False(AstUtil.IsNamedEvaluationSource(f.NewParameterDeclaration(null, f.NewToken(Kind.DotDotDotToken), Ident("x"), null, null, Fn())));
    }

    [Fact]
    public void GetPropertyNameForPropertyNameNode_Cases()
    {
        Assert.Equal("a", AstUtil.GetPropertyNameForPropertyNameNode(Ident("a")));
        Assert.Equal("s", AstUtil.GetPropertyNameForPropertyNameNode(f.NewComputedPropertyName(f.NewStringLiteral("s", TokenFlags.None))));
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetPropertyNameForPropertyNameNode(f.NewKeywordExpression(Kind.ThisKeyword)));
    }

    [Fact]
    public void GetPropertyNameForPropertyNameNode_SignedNumericAndMissing() => RunOrSkipOnStub(() =>
    {
        var neg = f.NewComputedPropertyName(f.NewPrefixUnaryExpression(Kind.MinusToken, f.NewNumericLiteral("1", TokenFlags.None)));
        Assert.Equal("-1", AstUtil.GetPropertyNameForPropertyNameNode(neg));
        var pos = f.NewComputedPropertyName(f.NewPrefixUnaryExpression(Kind.PlusToken, f.NewNumericLiteral("1", TokenFlags.None)));
        Assert.Equal("1", AstUtil.GetPropertyNameForPropertyNameNode(pos));
        Assert.Equal(AstUtil.InternalSymbolNameMissing, AstUtil.GetPropertyNameForPropertyNameNode(f.NewComputedPropertyName(Ident("x"))));
    });

    [Fact]
    public void IsUnterminatedLiteral_Cases()
    {
        Assert.True(AstUtil.IsUnterminatedLiteral(f.NewStringLiteral("a", TokenFlags.Unterminated)));
        Assert.False(AstUtil.IsUnterminatedLiteral(f.NewStringLiteral("a", TokenFlags.None)));
        Assert.False(AstUtil.IsUnterminatedLiteral(Ident("a")));
    }

    [Fact]
    public void GetSemanticJsxChildren_FiltersEmptyExpressionsAndWhitespace()
    {
        var text = f.NewJsxText("hi", false);
        var ws = f.NewJsxText("  ", true);
        var empty = f.NewJsxExpression(null, null);
        var expr = f.NewJsxExpression(null, Ident("x"));
        Assert.Equal([text, expr], AstUtil.GetSemanticJsxChildren([text, ws, empty, expr]));
        Assert.Null(AstUtil.GetSemanticJsxChildren(null));
    }

    [Fact]
    public void NewHasFileName_ReturnsValues()
    {
        var h = AstUtil.NewHasFileName((RootedFilePath)"/a/b.ts", (PathKey)"/a/b.ts");
        Assert.Equal((RootedFilePath)"/a/b.ts", h.FileName());
        Assert.Equal((PathKey)"/a/b.ts", h.PathKey());
    }

    [Fact]
    public void IsAsyncFunction_Cases()
    {
        var body = f.NewBlock(f.NewNodeList([]), false);
        var asyncFn = f.NewFunctionDeclaration(Mods(Kind.AsyncKeyword), null, Ident("a"), null, f.NewNodeList([]), null, null, body);
        Assert.True(AstUtil.IsAsyncFunction(asyncFn));
        var asyncGen = f.NewFunctionDeclaration(Mods(Kind.AsyncKeyword), f.NewToken(Kind.AsteriskToken), Ident("a"), null, f.NewNodeList([]), null, null, f.NewBlock(f.NewNodeList([]), false));
        Assert.False(AstUtil.IsAsyncFunction(asyncGen));
        var noBody = f.NewFunctionDeclaration(Mods(Kind.AsyncKeyword), null, Ident("a"), null, f.NewNodeList([]), null, null, null);
        Assert.False(AstUtil.IsAsyncFunction(noBody));
        var sync = f.NewFunctionDeclaration(null, null, Ident("a"), null, f.NewNodeList([]), null, null, f.NewBlock(f.NewNodeList([]), false));
        Assert.False(AstUtil.IsAsyncFunction(sync));
    }

    // ---- IndexOfNode / CompareNodePositions ----

    [Fact]
    public void IndexOfNode_BinarySearchesByPosition()
    {
        var a = WithLoc(Ident("a"), 0, 1);
        var b = WithLoc(Ident("b"), 2, 3);
        var c = WithLoc(Ident("c"), 4, 5);
        Node[] nodes = [a, b, c];
        Assert.Equal(0, AstUtil.IndexOfNode(nodes, a));
        Assert.Equal(1, AstUtil.IndexOfNode(nodes, b));
        Assert.Equal(2, AstUtil.IndexOfNode(nodes, c));
        Assert.Equal(-1, AstUtil.IndexOfNode(nodes, WithLoc(Ident("x"), 2, 4)));
        Assert.Equal(-1, AstUtil.IndexOfNode([], a));
        // A different node at the same range is "found" (Go compares positions only).
        Assert.Equal(1, AstUtil.IndexOfNode(nodes, WithLoc(Ident("y"), 2, 3)));
    }

    [Fact]
    public void CompareNodePositions_OrdersByPosThenEnd()
    {
        Assert.True(AstUtil.CompareNodePositions(WithLoc(Ident("a"), 0, 5), WithLoc(Ident("b"), 1, 2)) < 0);
        Assert.True(AstUtil.CompareNodePositions(WithLoc(Ident("a"), 1, 5), WithLoc(Ident("b"), 1, 2)) > 0);
        Assert.Equal(0, AstUtil.CompareNodePositions(WithLoc(Ident("a"), 1, 2), WithLoc(Ident("b"), 1, 2)));
    }

    // ---- GetAllAccessorDeclarationsForDeclaration ----

    [Fact]
    public void GetAllAccessorDeclarationsForDeclaration_OrdersByPosition()
    {
        var setter = WithLoc(f.NewSetAccessorDeclaration(null, Ident("x"), null, f.NewNodeList([]), null, null, null), 0, 10);
        var getter = WithLoc(f.NewGetAccessorDeclaration(null, Ident("x"), null, f.NewNodeList([]), null, null, null), 20, 30);

        var fromGetter = AstUtil.GetAllAccessorDeclarationsForDeclaration(getter, [getter, setter]);
        Assert.Same(setter, fromGetter.FirstAccessor);
        Assert.Same(getter, fromGetter.SecondAccessor);
        Assert.Same(setter, fromGetter.SetAccessor);
        Assert.Same(getter, fromGetter.GetAccessor);

        var fromSetter = AstUtil.GetAllAccessorDeclarationsForDeclaration(setter, [setter, getter]);
        Assert.Same(setter, fromSetter.FirstAccessor);
        Assert.Same(getter, fromSetter.SecondAccessor);

        var alone = AstUtil.GetAllAccessorDeclarationsForDeclaration(getter, [getter]);
        Assert.Same(getter, alone.FirstAccessor);
        Assert.Null(alone.SecondAccessor);
        Assert.Null(alone.SetAccessor);
        Assert.Same(getter, alone.GetAccessor);
    }

    [Fact]
    public void GetAllAccessorDeclarationsForDeclaration_NonAccessor_Throws()
    {
        var prop = f.NewPropertyDeclaration(null, Ident("x"), null, null, null);
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetAllAccessorDeclarationsForDeclaration(prop, []));
    }

    // ---- findCloneInNode (used by GetReparsedNodeForNode) ----

    [Fact]
    public void FindCloneInNode_DescendsIntoContainingChild()
    {
        var left = WithLoc(Ident("a"), 0, 1);
        var right = WithLoc(Ident("b"), 4, 5);
        var op = WithLoc(f.NewToken(Kind.EqualsToken), 1, 3);
        var bin = WithLoc(f.NewBinaryExpression(null, left, null, op, right), 0, 5);
        var original = WithLoc(Ident("b"), 4, 5);
        Assert.Same(right, AstUtil.findCloneInNode(bin, original));
        Assert.Same(bin, AstUtil.findCloneInNode(bin, WithLoc(f.NewBinaryExpression(null, Ident("x"), null, f.NewToken(Kind.EqualsToken), Ident("y")), 0, 5)));
        Assert.Null(AstUtil.findCloneInNode(bin, WithLoc(f.NewStringLiteral("q", TokenFlags.None), 4, 5)));
    }

    // ---- Parent-dependent predicates ----

    [Fact]
    public void ParentPredicates()
    {
        var obj = Ident("a");
        var name = Ident("b");
        var access = f.NewPropertyAccessExpression(obj, null, name, NodeFlags.None);
        var call = f.NewCallExpression(access, null, null, f.NewNodeList([]), NodeFlags.None);
        AstUtil.SetParentInChildren(call);

        Assert.True(AstUtil.IsRightSideOfPropertyAccess(name));
        Assert.False(AstUtil.IsRightSideOfPropertyAccess(obj));
        Assert.Same(access, AstUtil.ClimbPastPropertyAccess(name));
        Assert.Same(obj, AstUtil.ClimbPastPropertyAccess(obj));
        Assert.True(AstUtil.IsRightSideOfQualifiedNameOrPropertyAccess(name));
        Assert.Same(access, AstUtil.GetInvokedExpression(call));
        Assert.True(AstUtil.IsCallExpressionTarget(name, false, false));
        Assert.False(AstUtil.IsNewExpressionTarget(name, false, false));
        Assert.True(AstUtil.IsCallOrNewExpressionTarget(access, false, false));

        var arg = f.NewStringLiteral("k", TokenFlags.None);
        var elem = f.NewElementAccessExpression(Ident("o"), null, arg, NodeFlags.None);
        AstUtil.SetParentInChildren(elem);
        Assert.True(AstUtil.IsArgumentExpressionOfElementAccess(arg));
        Assert.True(AstUtil.isArgumentOfElementAccessExpression(arg));
    }

    [Fact]
    public void GetNextJSDocCommentLocation_Cases()
    {
        var d1 = f.NewVariableDeclaration(Ident("a"), null, null, null);
        var d2 = f.NewVariableDeclaration(Ident("b"), null, null, null);
        var list = f.NewVariableDeclarationList(f.NewNodeList([d1, d2]), NodeFlags.Let);
        AstUtil.SetParentInChildren(list);
        Assert.Same(list, AstUtil.GetNextJSDocCommentLocation(d1));
        Assert.Null(AstUtil.GetNextJSDocCommentLocation(d2));
        Assert.Same(d1, AstUtil.GetNextJSDocCommentLocation(d1.Name()));
        Assert.Null(AstUtil.GetNextJSDocCommentLocation(list));
    }

    [Fact]
    public void HasContextSensitiveParameters_UntypedParameter()
    {
        var param = f.NewParameterDeclaration(null, null, Ident("x"), null, null, null);
        var fn = f.NewFunctionDeclaration(null, null, Ident("fn"), null, f.NewNodeList([param]), null, null, null);
        Assert.True(AstUtil.HasContextSensitiveParameters(fn));
    }
}

/// <summary>Cases that need real parsed source (JSDoc, reparsed clones), parsed with the ported parser.</summary>
public class UtilitiesPart3ParserTests
{
    private static Node[] Statements(SourceFile file) => file.Statements.Nodes;

    [Fact]
    public void ForEachChildAndJSDoc_VisitsJSDocFirst()
    {
        var file = ParseTestUtil.Parse("/a.js", "/** @type {number} */\nvar x = 1;");
        var statement = Statements(file)[0];
        var visited = new List<Node>();
        AstUtil.ForEachChildAndJSDoc(statement, file, n =>
        {
            visited.Add(n);
            return false;
        });
        Assert.Equal(2, visited.Count);
        Assert.Equal(Kind.JSDoc, visited[0].Kind);
        Assert.Equal(Kind.VariableDeclarationList, visited[1].Kind);

        // Stops at the first visitor that returns true.
        var count = 0;
        Assert.True(AstUtil.ForEachChildAndJSDoc(statement, file, n => ++count == 1));
        Assert.Equal(1, count);
    }

    [Fact]
    public void IsJSDocSingleCommentNode_OnParsedJSDoc()
    {
        var file = ParseTestUtil.Parse("/a.js", "/** hello */\nfunction f() {}\n/** hello {@link f} world */\nfunction g() {}\n/** @param x one */\nfunction h(x) {}");
        var single = Statements(file)[0].JSDoc(file)[0];
        Assert.True(AstUtil.IsJSDocSingleCommentNode(single));
        Assert.True(AstUtil.IsJSDocSingleCommentNodeList(single.CommentList()));
        Assert.True(AstUtil.IsJSDocSingleCommentNodeComment(single.CommentList().Nodes[0]));

        var multi = Statements(file)[1].JSDoc(file)[0];
        Assert.Equal(3, multi.CommentList().Nodes.Length);
        Assert.False(AstUtil.IsJSDocSingleCommentNode(multi));
        Assert.False(AstUtil.IsJSDocSingleCommentNodeList(multi.CommentList()));

        var paramTag = Statements(file)[2].JSDoc(file)[0].AsJSDoc().Tags.Nodes[0];
        Assert.True(AstUtil.IsJSDocSingleCommentNode(paramTag));
        Assert.False(AstUtil.IsJSDocSingleCommentNode(Statements(file)[2]));
    }

    [Fact]
    public void GetReparsedNodeForNode_FindsCloneInReparsedTypedef()
    {
        var file = ParseTestUtil.Parse("/a.js", "/** @typedef {string} T */\nvar x = 1;");
        Node typeAlias = null;
        foreach (var statement in Statements(file))
        {
            if (AstUtil.IsJSTypeAliasDeclaration(statement))
            {
                typeAlias = statement;
            }
        }
        Assert.NotNull(typeAlias);
        var tag = Statements(file)[0].JSDoc(file)[0].AsJSDoc().Tags.Nodes[0];
        Assert.True(AstUtil.IsJSDocTypedefTag(tag));
        var original = tag.TypeExpression().Type();
        Assert.Equal(Kind.StringKeyword, original.Kind);
        var reparsed = AstUtil.GetReparsedNodeForNode(original);
        Assert.NotSame(original, reparsed);
        Assert.Same(typeAlias.Type(), reparsed);
        Assert.True((reparsed.Flags & NodeFlags.Reparsed) != 0);
        // The alias name is a clone of the typedef's name.
        Assert.Same(typeAlias.Name(), AstUtil.GetReparsedNodeForNode(tag.Name()));
        // A node with no clone maps to itself.
        Assert.Same(Statements(file)[0], AstUtil.GetReparsedNodeForNode(Statements(file)[0]));
    }

    [Fact]
    public void IsValidTypeOnlyAliasUseSite_HeritageAndTypeQuery()
    {
        var file = ParseTestUtil.Parse("/a.ts", "class C extends E implements I {}\ninterface J extends K {}\nlet v: typeof T;\nlet w = U;\nlet o = { S };\nlet t: Q;");
        Assert.True(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindIdentifier(file, "I")));
        Assert.True(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindIdentifier(file, "K")));
        Assert.False(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindIdentifier(file, "E")));
        Assert.True(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindIdentifier(file, "T")));
        Assert.False(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindIdentifier(file, "U")));
        Assert.False(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindIdentifier(file, "S")));
        Assert.True(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindIdentifier(file, "Q")));

        var ambient = ParseTestUtil.Parse("/a.d.ts", "declare let w: typeof U;\ndeclare const z = U;");
        Assert.True(AstUtil.IsValidTypeOnlyAliasUseSite(ParseTestUtil.FindAll(ambient, n => n.Kind == Kind.Identifier && n.Text() == "U")[1]));
    }

    [Fact]
    public void GetAllAccessorDeclarations_MatchesByNameAndStaticness()
    {
        var file = ParseTestUtil.Parse("/a.ts", "class C { get a() { return 1; } set a(v) {} static get a() { return 2; } get b() { return 3; } }");
        var members = Statements(file)[0].Members();
        Node getA = members[0], setA = members[1], staticGetA = members[2], getB = members[3];

        var decls = AstUtil.GetAllAccessorDeclarations(members, setA);
        Assert.Same(getA, decls.FirstAccessor);
        Assert.Same(setA, decls.SecondAccessor);
        Assert.Same(getA, decls.GetAccessor);
        Assert.Same(setA, decls.SetAccessor);

        decls = AstUtil.GetAllAccessorDeclarations(members, getA);
        Assert.Same(getA, decls.FirstAccessor);
        Assert.Same(setA, decls.SecondAccessor);

        decls = AstUtil.GetAllAccessorDeclarations(members, staticGetA);
        Assert.Same(staticGetA, decls.FirstAccessor);
        Assert.Null(decls.SecondAccessor);
        Assert.Null(decls.SetAccessor);

        decls = AstUtil.GetAllAccessorDeclarations(members, getB);
        Assert.Same(getB, decls.FirstAccessor);
        Assert.Null(decls.SecondAccessor);
    }

    [Fact]
    public void ClassOrConstructorParameterIsDecorated_LegacyAndES()
    {
        var file = ParseTestUtil.Parse("/a.ts", "@dec class A {}\nclass B { constructor(@dec p) {} }\nclass C { @dec m() {} }\nclass D { constructor(p) {} }");
        var s = Statements(file);
        Assert.True(AstUtil.ClassOrConstructorParameterIsDecorated(true, s[0]));
        Assert.True(AstUtil.ClassOrConstructorParameterIsDecorated(false, s[0]));
        Assert.True(AstUtil.ClassOrConstructorParameterIsDecorated(true, s[1]));
        Assert.False(AstUtil.ClassOrConstructorParameterIsDecorated(false, s[1]));
        Assert.False(AstUtil.ClassOrConstructorParameterIsDecorated(true, s[2]));
        Assert.False(AstUtil.ClassOrConstructorParameterIsDecorated(false, s[2]));
        Assert.False(AstUtil.ClassOrConstructorParameterIsDecorated(true, s[3]));
    }

    [Fact]
    public void TryGetImportFromModuleSpecifier_AllHosts()
    {
        var file = ParseTestUtil.Parse("/a.ts", string.Join("\n",
            "import a from \"a\";",
            "export * from \"b\";",
            "import c = require(\"c\");",
            "const d = import(\"d\");",
            "type E = import(\"e\");",
            "const f = require(\"f\");",
            "const g = foo(\"g\");",
            "type H = \"h\";"));
        Node Literal(string text) => ParseTestUtil.Find(file, n => AstUtil.IsStringLiteral(n) && n.Text() == text);
        var s = Statements(file);
        Assert.Same(s[0], AstUtil.TryGetImportFromModuleSpecifier(Literal("a")));
        Assert.Same(s[1], AstUtil.TryGetImportFromModuleSpecifier(Literal("b")));
        Assert.Same(s[2], AstUtil.TryGetImportFromModuleSpecifier(Literal("c")));
        Assert.Same(Literal("d").Parent, AstUtil.TryGetImportFromModuleSpecifier(Literal("d")));
        Assert.True(AstUtil.IsImportTypeNode(AstUtil.TryGetImportFromModuleSpecifier(Literal("e"))));
        Assert.Same(Literal("f").Parent, AstUtil.TryGetImportFromModuleSpecifier(Literal("f")));
        Assert.Null(AstUtil.TryGetImportFromModuleSpecifier(Literal("g")));
        Assert.Null(AstUtil.TryGetImportFromModuleSpecifier(Literal("h")));

        // JSDoc @import becomes a reparsed JSImportDeclaration in JS files.
        var js = ParseTestUtil.Parse("/a.js", "/** @import { T } from \"t\" */\nlet x;");
        var jsImport = ParseTestUtil.Find(js, n => n.Kind == Kind.JSImportDeclaration);
        Assert.Same(jsImport, AstUtil.TryGetImportFromModuleSpecifier(jsImport.AsImportDeclaration().ModuleSpecifier));
    }

    [Fact]
    public void IsPotentiallyExecutableNode_VariableStatements()
    {
        var file = ParseTestUtil.Parse("/a.ts", "var a;\nvar b = 1;\nlet c;\nfunction f() {}\nclass C {}\nenum E {}\nnamespace N {}\ninterface I {}\ntype T = 1;\nx;\nvar d, e = 2;");
        bool[] expected = [false, true, true, false, true, true, true, false, false, true, true];
        var s = Statements(file);
        Assert.Equal(expected.Length, s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            Assert.True(expected[i] == AstUtil.IsPotentiallyExecutableNode(s[i]), $"statement {i}: {ScannerTextOf(s[i])}");
        }
    }

    private static string ScannerTextOf(Node node) => TsSharp.Scanning.ScannerUtil.GetTextOfNode(node);
}

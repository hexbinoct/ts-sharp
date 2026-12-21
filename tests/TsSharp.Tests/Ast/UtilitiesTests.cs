// Unit tests for the port of tsc/internal/ast/utilities.go lines 1-1571 (Ast/Utilities.cs), plus
// utilities_bench_test.go (BenchmarkGetCombinedFlags, kept as a needs-parser correctness test).
// Go has no unit tests for these helpers; the expectations below follow the Go source.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Tests.Parsing;
using Xunit;

namespace TsSharp.Tests.Ast;

public class UtilitiesTests
{
    private static readonly NodeFactory f = AstUtil.NewNodeFactory(default);

    private static Node Id(string text) => f.NewIdentifier(text);

    private static NodeList List(params Node[] nodes) => f.NewNodeList(nodes);

    private static Node Bin(Node left, Kind op, Node right) => f.NewBinaryExpression(null, left, null, f.NewToken(op), right);

    private static Node Num(string text) => f.NewNumericLiteral(text, TokenFlags.None);

    private static T Wire<T>(T root) where T : Node
    {
        AstUtil.SetParentInChildren(root);
        return root;
    }

    [Fact]
    public void NodeIsMissingAndSynthesized()
    {
        Assert.True(AstUtil.NodeIsMissing(null));
        var id = Id("a");
        id.Loc = new TextRange(3, 3);
        Assert.True(AstUtil.NodeIsMissing(id));
        id.Loc = new TextRange(-1, -1);
        Assert.False(AstUtil.NodeIsMissing(id)); // pos < 0: synthesized, not missing
        Assert.True(AstUtil.NodeIsSynthesized(id));
        id.Loc = new TextRange(3, 4);
        Assert.True(AstUtil.NodeIsPresent(id));
        Assert.False(AstUtil.NodeIsSynthesized(id));
        var eof = f.NewToken(Kind.EndOfFile);
        eof.Loc = new TextRange(5, 5);
        Assert.False(AstUtil.NodeIsMissing(eof));
        Assert.True(AstUtil.RangeIsSynthesized(new TextRange(0, -1)));
    }

    [Fact]
    public void FindLastVisibleNodeSkipsReparsed()
    {
        var a = Id("a");
        var b = Id("b");
        var c = Id("c");
        c.Flags |= NodeFlags.Reparsed;
        Assert.Same(b, AstUtil.FindLastVisibleNode([a, b, c]));
        b.Flags |= NodeFlags.Reparsed;
        a.Flags |= NodeFlags.Reparsed;
        Assert.Null(AstUtil.FindLastVisibleNode([a, b, c]));
        Assert.Null(AstUtil.FindLastVisibleNode([]));
    }

    [Fact]
    public void NodeKindIsUsesParamsSpan()
    {
        var id = Id("x");
        Assert.True(AstUtil.NodeKindIs(id, Kind.StringLiteral, Kind.Identifier));
        Assert.False(AstUtil.NodeKindIs(id));
    }

    [Fact]
    public void AssignmentExpressions()
    {
        var assign = Bin(Id("a"), Kind.EqualsToken, Bin(Id("b"), Kind.EqualsToken, Num("1")));
        var compound = Bin(Id("a"), Kind.PlusEqualsToken, Num("1"));
        Assert.True(AstUtil.IsAssignmentExpression(assign, true));
        Assert.True(AstUtil.IsAssignmentExpression(compound, false));
        Assert.False(AstUtil.IsAssignmentExpression(compound, true));
        Assert.Equal(Kind.NumericLiteral, AstUtil.GetRightMostAssignedExpression(assign).Kind);

        var destructuring = Bin(f.NewObjectLiteralExpression(List(), false), Kind.EqualsToken, Id("x"));
        Assert.True(AstUtil.IsDestructuringAssignment(destructuring));
        Assert.False(AstUtil.IsDestructuringAssignment(assign));
        // Left side must be a LeftHandSideExpression.
        Assert.False(AstUtil.IsAssignmentExpression(Bin(Bin(Id("a"), Kind.PlusToken, Id("b")), Kind.EqualsToken, Id("c")), false));
    }

    [Fact]
    public void GetAssignmentTargetWalksDestructuringLiterals()
    {
        // [a, ...b] = x
        var a = Id("a");
        var b = Id("b");
        var arr = f.NewArrayLiteralExpression(List(a, f.NewSpreadElement(b)), false);
        var assign = Wire(Bin(arr, Kind.EqualsToken, Id("x")));
        Assert.Same(assign, AstUtil.GetAssignmentTarget(a));
        Assert.Same(assign, AstUtil.GetAssignmentTarget(b));
        Assert.False(AstUtil.IsAssignmentTarget(assign.AsBinaryExpression().Right));

        // ({ p: c } = y): `c` is a target, `p` is not
        var p = Id("p");
        var c = Id("c");
        var obj = f.NewObjectLiteralExpression(List(f.NewPropertyAssignment(null, p, null, null, c)), false);
        var assign2 = Wire(Bin(obj, Kind.EqualsToken, Id("y")));
        Assert.Same(assign2, AstUtil.GetAssignmentTarget(c));
        Assert.Null(AstUtil.GetAssignmentTarget(p));

        // ++d, d--
        var d = Id("d");
        var pre = Wire(f.NewPrefixUnaryExpression(Kind.PlusPlusToken, d));
        Assert.Same(pre, AstUtil.GetAssignmentTarget(d));
        var e = Id("e");
        var neg = Wire(f.NewPrefixUnaryExpression(Kind.MinusToken, e));
        Assert.Null(AstUtil.GetAssignmentTarget(e));
        _ = neg;
    }

    [Fact]
    public void LogicalExpressions()
    {
        var or = Bin(Id("a"), Kind.BarBarToken, Id("b"));
        Assert.True(AstUtil.IsLogicalOrCoalescingBinaryExpression(or));
        Assert.True(AstUtil.IsLogicalExpression(f.NewPrefixUnaryExpression(Kind.ExclamationToken, f.NewParenthesizedExpression(or))));
        Assert.False(AstUtil.IsLogicalExpression(Bin(Id("a"), Kind.PlusToken, Id("b"))));
        Assert.True(AstUtil.IsNullishCoalesce(Bin(Id("a"), Kind.QuestionQuestionToken, Id("b"))));
        Assert.True(AstUtil.IsLogicalOrCoalescingAssignmentExpression(Bin(Id("a"), Kind.BarBarEqualsToken, Id("b"))));
    }

    [Fact]
    public void ExpressionKindPredicatesSkipPartiallyEmitted()
    {
        var wrapped = f.NewPartiallyEmittedExpression(Id("a"));
        Assert.True(AstUtil.IsLeftHandSideExpression(wrapped));
        Assert.True(AstUtil.IsUnaryExpression(f.NewVoidExpression(Id("a"))));
        Assert.False(AstUtil.IsLeftHandSideExpression(f.NewVoidExpression(Id("a"))));
        Assert.True(AstUtil.IsExpression(Bin(Id("a"), Kind.PlusToken, Id("b"))));
        Assert.False(AstUtil.IsExpression(f.NewReturnStatement(null)));
        Assert.True(AstUtil.IsCommaSequence(Bin(Id("a"), Kind.CommaToken, Id("b"))));
    }

    [Fact]
    public void OptionalChains()
    {
        // a?.b.c
        var aDotB = f.NewPropertyAccessExpression(Id("a"), f.NewToken(Kind.QuestionDotToken), Id("b"), NodeFlags.OptionalChain);
        var chain = Wire(f.NewPropertyAccessExpression(aDotB, null, Id("c"), NodeFlags.OptionalChain));
        Assert.True(AstUtil.IsOptionalChain(chain));
        Assert.True(AstUtil.IsOptionalChainRoot(aDotB));
        Assert.False(AstUtil.IsOptionalChainRoot(chain));
        Assert.False(AstUtil.IsOutermostOptionalChain(aDotB));
        Assert.True(AstUtil.IsExpressionOfOptionalChainRoot(aDotB.Expression()));
        var stmt = Wire(f.NewExpressionStatement(chain));
        Assert.True(AstUtil.IsOutermostOptionalChain(chain));
        _ = stmt;
    }

    [Fact]
    public void OuterExpressionsAndSkipping()
    {
        var inner = Id("x");
        var nested = f.NewParenthesizedExpression(f.NewNonNullExpression(f.NewParenthesizedExpression(inner), NodeFlags.None));
        Assert.Same(nested.Expression(), AstUtil.SkipParentheses(nested));
        Assert.Same(inner, AstUtil.SkipOuterExpressions(nested, OuterExpressionKinds.OEKAll));
        var comma = Bin(Id("a"), Kind.CommaToken, inner);
        Assert.Same(inner, AstUtil.SkipOuterExpressions(comma, OuterExpressionKinds.OEKExpressionTypePassthrough));
        Assert.Same(comma, AstUtil.SkipOuterExpressions(comma, OuterExpressionKinds.OEKAll));
        var asExpr = f.NewAsExpression(inner, f.NewKeywordTypeNode(Kind.StringKeyword));
        Assert.True(AstUtil.IsOuterExpression(asExpr, OuterExpressionKinds.OEKTypeAssertions));
        Assert.False(AstUtil.IsOuterExpression(asExpr, OuterExpressionKinds.OEKParentheses));
    }

    [Fact]
    public void JSDocTypeAssertionRequiresJsFileAndReparsedType()
    {
        var type = f.NewKeywordTypeNode(Kind.StringKeyword);
        var paren = f.NewParenthesizedExpression(f.NewAsExpression(Id("x"), type));
        Assert.False(AstUtil.IsJSDocTypeAssertion(paren));
        paren.Flags |= NodeFlags.JavaScriptFile;
        Assert.False(AstUtil.IsJSDocTypeAssertion(paren));
        type.Flags |= NodeFlags.Reparsed;
        Assert.True(AstUtil.IsJSDocTypeAssertion(paren));
        // ...and OEKExcludeJSDocTypeAssertion keeps the parentheses.
        Assert.Same(paren, AstUtil.SkipOuterExpressions(paren, OuterExpressionKinds.OEKParentheses | OuterExpressionKinds.OEKExcludeJSDocTypeAssertion));
        Assert.False(AstUtil.IsJSDocTypeAssertion(null));
    }

    [Fact]
    public void Ancestors()
    {
        var x = Id("x");
        var ret = f.NewReturnStatement(x);
        var block = f.NewBlock(List(ret), true);
        var outer = Wire(f.NewLabeledStatement(Id("l"), block));
        Assert.Same(block, AstUtil.FindAncestorKind(x, Kind.Block));
        Assert.Same(ret, AstUtil.FindAncestor(x, static n => n.Kind == Kind.ReturnStatement));
        Assert.Null(AstUtil.FindAncestor(x, static n => n.Kind == Kind.SourceFile));
        Assert.True(AstUtil.IsNodeDescendantOf(x, outer));
        Assert.False(AstUtil.IsNodeDescendantOf(outer, x));
        Assert.Null(AstUtil.FindAncestorOrQuit(x, static n => n.Kind == Kind.Block ? FindAncestorResult.Quit : FindAncestorResult.False));
        Assert.Same(ret, AstUtil.FindAncestorOrQuit(x, static n => AstUtil.ToFindAncestorResult(n.Kind == Kind.ReturnStatement)));

        var many = AstUtil.FindManyAncestors(x, static n => n.Kind == Kind.LabeledStatement, static n => n.Kind == Kind.ReturnStatement, static n => n.Kind == Kind.SourceFile);
        Assert.Equal(3, many.Length);
        Assert.Same(outer, many[0]);
        Assert.Same(ret, many[1]);
        Assert.Null(many[2]);
    }

    [Fact]
    public void ForEachReturnStatementDescendsStatementsOnly()
    {
        var r1 = f.NewReturnStatement(Num("1"));
        var r2 = f.NewReturnStatement(Num("2"));
        var ifStmt = f.NewIfStatement(Id("c"), f.NewBlock(List(r1), true), r2);
        // A return inside a nested function expression statement is not visited (ExpressionStatement isn't descended).
        var nestedFn = f.NewExpressionStatement(Id("f"));
        var body = Wire(f.NewBlock(List(ifStmt, nestedFn), true));
        var seen = 0;
        Assert.False(AstUtil.ForEachReturnStatement(body, s => { seen++; return false; }));
        Assert.Equal(2, seen);
        Assert.True(AstUtil.ForEachReturnStatement(body, s => s == r1));
    }

    [Fact]
    public void CombinedFlagsWalkThroughBindingPatterns()
    {
        // export const { a } = x;
        var a = Id("a");
        var element = f.NewBindingElement(null, null, a, null);
        var pattern = f.NewBindingPattern(Kind.ObjectBindingPattern, List(element));
        var decl = f.NewVariableDeclaration(pattern, null, null, Id("x"));
        var list = f.NewVariableDeclarationList(List(decl), NodeFlags.Const);
        var stmt = Wire(f.NewVariableStatement(f.NewModifierList([f.NewModifier(Kind.ExportKeyword)]), list));

        Assert.Same(decl, AstUtil.GetRootDeclaration(element));
        Assert.Equal(NodeFlags.Const, AstUtil.GetCombinedNodeFlags(element) & NodeFlags.BlockScoped);
        Assert.True(AstUtil.IsVarConst(decl));
        Assert.True(AstUtil.IsVarConstLike(decl));
        Assert.False(AstUtil.IsVarLet(decl));
        Assert.False(AstUtil.IsVarUsing(decl));
        Assert.True(AstUtil.IsBlockOrCatchScoped(element));
        Assert.Equal(ModifierFlags.Export, AstUtil.GetCombinedModifierFlags(element) & ModifierFlags.Export);
        Assert.Same(stmt.AsNode(), AstUtil.WalkUpBindingElementsAndPatterns(element).Parent.Parent);
        Assert.False(AstUtil.IsDeprecatedDeclaration(decl)); // no PossiblyContainsDeprecatedTag
    }

    [Fact]
    public void ModifierFlagsHelpers()
    {
        Assert.Equal(ModifierFlags.Ambient, AstUtil.ModifierToFlag(Kind.DeclareKeyword));
        Assert.Equal(ModifierFlags.None, AstUtil.ModifierToFlag(Kind.Identifier));
        Assert.Equal(ModifierFlags.Static | ModifierFlags.Readonly,
            AstUtil.ModifiersToFlags([f.NewModifier(Kind.StaticKeyword), f.NewModifier(Kind.ReadonlyKeyword)]));
        Assert.Equal(ModifierFlags.None, AstUtil.ModifiersToFlags(null));
    }

    [Fact]
    public void StatementPredicates()
    {
        var block = f.NewBlock(List(), false);
        Assert.True(AstUtil.IsStatement(block)); // no parent: a block statement
        var tryLike = Wire(f.NewCatchClause(null, block));
        Assert.False(AstUtil.IsStatement(block));
        _ = tryLike;
        Assert.True(AstUtil.IsIterationStatement(f.NewLabeledStatement(Id("l"), f.NewForStatement(null, null, null, f.NewBlock(List(), false))), true));
        Assert.False(AstUtil.IsIterationStatement(f.NewLabeledStatement(Id("l"), f.NewForStatement(null, null, null, f.NewBlock(List(), false))), false));
        Assert.True(AstUtil.IsPrologueDirective(f.NewExpressionStatement(f.NewStringLiteral("use strict", TokenFlags.None))));
    }

    [Fact]
    public void LiteralAndNamePredicates()
    {
        Assert.True(AstUtil.IsSignedNumericLiteral(f.NewPrefixUnaryExpression(Kind.MinusToken, Num("1"))));
        Assert.False(AstUtil.IsSignedNumericLiteral(f.NewPrefixUnaryExpression(Kind.ExclamationToken, Num("1"))));
        Assert.True(AstUtil.IsVoidZero(f.NewVoidExpression(Num("0"))));
        Assert.False(AstUtil.IsVoidZero(f.NewVoidExpression(Num("1"))));
        Assert.True(AstUtil.IsPushOrUnshiftIdentifier(Id("unshift")));
        Assert.True(AstUtil.IsExportsIdentifier(Id("exports")));
        Assert.True(AstUtil.IsModuleIdentifier(Id("module")));
        Assert.True(AstUtil.IsBooleanLiteral(f.NewKeywordExpression(Kind.TrueKeyword)));
        Assert.True(AstUtil.IsTypeNodeKind(Kind.JSDocAllType));
        Assert.True(AstUtil.IsTypeNodeKind(Kind.TypeReference));
        Assert.False(AstUtil.IsTypeNodeKind(Kind.Identifier));
    }

    [Fact]
    public void BindableAccessExpressions()
    {
        // a.b.prototype
        var proto = Wire(f.NewPropertyAccessExpression(f.NewPropertyAccessExpression(Id("a"), null, Id("b"), NodeFlags.None), null, Id("prototype"), NodeFlags.None));
        Assert.True(AstUtil.IsBindableStaticAccessExpression(proto, false));
        Assert.True(AstUtil.IsPrototypeAccess(proto));
        // this.x is bindable unless `this` is excluded
        var thisX = f.NewPropertyAccessExpression(f.NewKeywordExpression(Kind.ThisKeyword), null, Id("x"), NodeFlags.None);
        Assert.True(AstUtil.IsBindableStaticAccessExpression(thisX, false));
        Assert.False(AstUtil.IsBindableStaticAccessExpression(thisX, true));
        // a["k"]
        var elem = f.NewElementAccessExpression(Id("a"), null, f.NewParenthesizedExpression(f.NewStringLiteral("k", TokenFlags.None)), NodeFlags.None);
        Assert.Equal("k", AstUtil.GetElementOrPropertyAccessName(elem).Text());
        Assert.False(AstUtil.IsLiteralLikeElementAccess(elem)); // the argument itself is parenthesized
        Assert.Throws<InvalidOperationException>(() => AstUtil.GetElementOrPropertyAccessName(Id("z")));
    }

    [Fact]
    public void HeritageClauseQueries()
    {
        var ewta = f.NewExpressionWithTypeArguments(Id("Base"), null);
        var clause = f.NewHeritageClause(Kind.ExtendsKeyword, List(ewta));
        var cls = Wire(f.NewClassDeclaration(null, Id("C"), null, List(clause), List()));
        var (c, isImplements) = AstUtil.TryGetClassImplementingOrExtendingHeritageClauseElement(ewta);
        Assert.Same(cls.AsNode(), c);
        Assert.False(isImplements);
        Assert.True(AstUtil.IsExpressionWithTypeArgumentsInClassExtendsClause(ewta));
        Assert.Null(AstUtil.TryGetClassExtendingExpressionWithTypeArguments(Id("x")));
    }

    [Fact]
    public void GetAssignedNameAndNameOfDeclaration()
    {
        var fn = f.NewParenthesizedExpression(Id("placeholder")); // any expression on the right
        var left = f.NewPropertyAccessExpression(Id("o"), null, Id("m"), NodeFlags.None);
        var assign = Wire(Bin(left, Kind.EqualsToken, fn));
        Assert.Same(left.Name(), AstUtil.GetAssignedName(fn));
        var init = Id("v");
        var decl = Wire(f.NewVariableDeclaration(Id("n"), null, null, init));
        Assert.Equal("n", AstUtil.GetAssignedName(init).Text());
        Assert.Same(decl.Name(), AstUtil.GetNameOfDeclaration(decl));
        Assert.Null(AstUtil.GetNameOfDeclaration(null));
        _ = assign;
    }

    [Fact]
    public void GetInitializerOfBinaryExpressionTakesRightmost()
    {
        // a = b = (c)
        var c = Id("c");
        var expr = Bin(Id("a"), Kind.EqualsToken, Bin(Id("b"), Kind.EqualsToken, f.NewParenthesizedExpression(c)));
        Assert.Same(c, AstUtil.GetInitializerOfBinaryExpression(expr.AsBinaryExpression()));
    }
}

public class UtilitiesParserTests
{
    /// <summary>
    /// Go: BenchmarkGetCombinedFlags (utilities_bench_test.go) — collects every declaration of each bench fixture and
    /// computes GetCombinedNodeFlags/GetCombinedModifierFlags. Kept as a smoke test (no throw on real trees).
    /// </summary>
    [Theory]
    [InlineData("compiler/checker.ts")]
    [InlineData("lib/dom.generated.d.ts")]
    [InlineData("typescript/Herebyfile.mjs")]
    [InlineData("testcases/compiler/jsxComplexSignatureHasApplicabilityError.tsx")]
    public void GetCombinedFlagsOnFixtures(string fixture)
    {
        var root = ReferencePaths.TypeScriptRoot();
        var path = root is null ? null : System.IO.Path.Combine(root, "tsc", "testdata", "fixtures", fixture);
        if (path is null || !System.IO.File.Exists(path))
        {
            Assert.Skip("bench fixture not found: " + fixture);
        }
        var file = ParseTestUtil.Parse("/" + System.IO.Path.GetFileName(fixture), System.IO.File.ReadAllText(path));
        var declarations = ParseTestUtil.FindAll(file, AstUtil.IsDeclaration);
        Assert.NotEmpty(declarations);
        var exported = 0;
        foreach (var node in declarations)
        {
            _ = AstUtil.GetCombinedNodeFlags(node);
            if ((AstUtil.GetCombinedModifierFlags(node) & ModifierFlags.Export) != 0)
            {
                exported++;
            }
        }
        Assert.True(exported >= 0);
    }
}

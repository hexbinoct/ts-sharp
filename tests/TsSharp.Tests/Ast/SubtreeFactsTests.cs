// Subtree facts: generated computeSubtreeFacts, hand-written overrides, Go method selection through bases, caching.
using TsSharp.Ast;
using Xunit;

namespace TsSharp.Tests.Ast;

public class SubtreeFactsTests
{
    private static readonly NodeFactory F = new();

    [Fact]
    public void LeafFacts()
    {
        Assert.Equal(SubtreeFacts.SubtreeContainsIdentifier, F.NewIdentifier("x").SubtreeFacts());
        Assert.Equal(SubtreeFacts.SubtreeContainsClassFields, F.NewPrivateIdentifier("#x").SubtreeFacts());
        Assert.Equal(SubtreeFacts.SubtreeContainsTypeScript, F.NewToken(Kind.PublicKeyword).SubtreeFacts());
        Assert.Equal(SubtreeFacts.SubtreeContainsLexicalThis, F.NewToken(Kind.ThisKeyword).SubtreeFacts()); // KeywordExpression
        Assert.Equal(SubtreeFacts.SubtreeContainsTypeScript, F.NewToken(Kind.AnyKeyword).SubtreeFacts()); // KeywordTypeNode: TypeSyntaxBase
        Assert.Equal(SubtreeFacts.None, F.NewToken(Kind.SemicolonToken).SubtreeFacts());
    }

    [Fact]
    public void CompositeFactsPropagateAndCache()
    {
        var call = F.NewCallExpression(F.NewIdentifier("f"), F.NewToken(Kind.QuestionDotToken), null, F.NewNodeList([F.NewIdentifier("a")]), NodeFlags.None);
        var facts = call.SubtreeFacts();
        Assert.Equal(SubtreeFacts.SubtreeContainsIdentifier | SubtreeFacts.SubtreeContainsOptionalChaining, facts);
        Assert.Equal(facts, call.SubtreeFacts()); // cached (CompositeBase)

        // Type annotations are eraseable syntax: a typed parameter marks TypeScript.
        var parameter = F.NewParameterDeclaration(null, null, F.NewIdentifier("p"), null, F.NewKeywordTypeNode(Kind.StringKeyword), null);
        Assert.True((parameter.SubtreeFacts() & SubtreeFacts.SubtreeContainsTypeScript) != 0);

        // A type node contributes TypeScript through TypeSyntaxBase.propagateSubtreeFacts.
        var typeRef = F.NewTypeReferenceNode(F.NewIdentifier("T"), null);
        Assert.Equal(SubtreeFacts.SubtreeContainsTypeScript, typeRef.SubtreeFacts());
    }

    [Fact]
    public void ExclusionsStopAtFunctionBoundaries()
    {
        var thisExpr = F.NewToken(Kind.ThisKeyword);
        var body = F.NewBlock(F.NewNodeList([F.NewExpressionStatement(thisExpr)]), false);
        var fn = F.NewFunctionExpression(null, null, null, null, F.NewNodeList([]), null, null, body);
        Assert.True((fn.SubtreeFacts() & SubtreeFacts.SubtreeContainsLexicalThis) != 0);
        var outer = F.NewExpressionStatement(fn);
        // FunctionExpression.propagateSubtreeFacts excludes lexical this.
        Assert.Equal(SubtreeFacts.None, outer.SubtreeFacts() & SubtreeFacts.SubtreeContainsLexicalThis);
        var arrow = F.NewArrowFunction(null, null, F.NewNodeList([]), null, null, null, body);
        // Arrow functions do not capture `this`, so it propagates.
        Assert.True((F.NewExpressionStatement(arrow).SubtreeFacts() & SubtreeFacts.SubtreeContainsLexicalThis) != 0);
    }

    [Fact]
    public void ClassLikeAndAccessorBasesAreSelected()
    {
        var getter = F.NewGetAccessorDeclaration(null, F.NewIdentifier("g"), null, F.NewNodeList([]), null, null, null);
        Assert.Equal(SubtreeFacts.SubtreeContainsTypeScript, getter.SubtreeFacts()); // no body
        var cls = F.NewClassDeclaration(F.NewModifierList([F.NewToken(Kind.DeclareKeyword)]), F.NewIdentifier("C"), null, null, F.NewNodeList([]));
        Assert.Equal(SubtreeFacts.SubtreeContainsTypeScript, cls.SubtreeFacts()); // ambient
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/ast/nodeaccessors_test.go
// (TestNodeHeaderLayout and TestNodeHeaderKeepsPayloadAlive test Go memory layout/unsafe casts and have no C#
// counterpart: C# nodes are ordinary objects.)
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using Xunit;

namespace TsSharp.Tests.Ast;

public class NodeAccessorsTests
{
    public static TheoryData<string, Kind[]> FactoryKindCases() => new()
    {
        { "ForInOrOfStatement", [Kind.ForInStatement, Kind.ForOfStatement] },
        { "BindingPattern", [Kind.ArrayBindingPattern, Kind.ObjectBindingPattern] },
        { "KeywordExpression", [Kind.FalseKeyword, Kind.ImportKeyword, Kind.NullKeyword, Kind.SuperKeyword, Kind.ThisKeyword, Kind.TrueKeyword] },
        { "KeywordTypeNode", [Kind.VoidKeyword, Kind.AnyKeyword, Kind.BooleanKeyword, Kind.IntrinsicKeyword, Kind.NeverKeyword, Kind.NumberKeyword, Kind.ObjectKeyword, Kind.StringKeyword, Kind.SymbolKeyword, Kind.UndefinedKeyword, Kind.UnknownKeyword, Kind.BigIntKeyword] },
        { "JSDocParameterOrPropertyTag", [Kind.JSDocParameterTag, Kind.JSDocPropertyTag] },
    };

    [Theory]
    [MemberData(nameof(FactoryKindCases))]
    public void NodeFactoryKinds(string name, Kind[] kinds)
    {
        var factory = AstUtil.NewNodeFactory(default);
        var constructor = typeof(NodeFactory).GetMethod("New" + name)!;
        var ps = constructor.GetParameters();
        var args = new object?[ps.Length];
        for (var i = 0; i < args.Length; i++)
        {
            args[i] = ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null;
        }
        for (var kind = (Kind)(-1); kind <= Kind.Count + 2; kind++)
        {
            args[0] = kind;
            Node? node = null;
            bool threw;
            try
            {
                node = (Node)constructor.Invoke(factory, args)!;
                threw = false;
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is InvalidOperationException)
            {
                threw = true;
            }
            var valid = Array.IndexOf(kinds, kind) >= 0;
            Assert.True(threw != valid, $"New{name}({kind.String()}): valid={valid}, threw={threw}");
            if (valid)
            {
                Assert.Equal(kind, node!.Kind);
                Assert.NotNull(typeof(Node).GetMethod("As" + name)!.Invoke(node, null));
            }
        }
    }

    [Fact]
    public void NodeAccessors()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var name = factory.NewIdentifier("f");
        var modifiers = factory.NewModifierList([factory.NewToken(Kind.ExportKeyword)]);
        var node = factory.NewFunctionDeclaration(modifiers, null, name, null, null, null, null, null);
        var data = node.AsFunctionDeclaration();

        Assert.Same(name, node.Name());
        Assert.Same(modifiers, node.Modifiers());
        Assert.Equal(ModifierFlags.Export, node.ModifierFlags());
        Assert.Same(data, node.DeclarationData());
        Assert.Same(data, node.ExportableData());
        Assert.Same(data, node.FlowNodeData());
        Assert.Same(data, node.LocalsContainerData());
        Assert.Same(data, node.FunctionLikeData());
        Assert.Same(data, node.BodyData());
        Assert.Null(node.LiteralLikeData());

        var literal = factory.NewStringLiteral("text", TokenFlags.None);
        Assert.Same(literal, literal.LiteralLikeData());
        Assert.Equal("text", literal.LiteralLikeData().Text);
    }

    [Fact]
    public void ArrowFunctionToken()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var parameters = factory.NewNodeList(null);
        var body = factory.NewBlock(factory.NewNodeList(null), false);
        var arrow = factory.NewArrowFunction(null, null, parameters, null, null, null, body);
        var token = arrow.AsArrowFunction().EqualsGreaterThanToken;
        Assert.NotNull(token);
        Assert.Equal(Kind.EqualsGreaterThanToken, token.Kind);
        Assert.Same(token, arrow.Clone(factory).AsArrowFunction().EqualsGreaterThanToken);

        var explicitToken = factory.NewToken(Kind.EqualsGreaterThanToken);
        var @explicit = factory.NewArrowFunction(null, null, parameters, null, null, explicitToken, body);
        Assert.Same(explicitToken, @explicit.AsArrowFunction().EqualsGreaterThanToken);
        var updated = factory.UpdateArrowFunction(@explicit.AsArrowFunction(), null, null, parameters, null, null, null, body);
        Assert.NotNull(updated.AsArrowFunction().EqualsGreaterThanToken);
        Assert.Equal(Kind.EqualsGreaterThanToken, updated.AsArrowFunction().EqualsGreaterThanToken.Kind);
    }

    [Fact]
    public void ClauseNodeAccessors()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var expression = factory.NewIdentifier("value");
        var statements = factory.NewNodeList([factory.NewBreakStatement(null)]);
        var caseClause = factory.NewCaseClause(expression, statements);
        var defaultClause = factory.NewDefaultClause(statements);

        Assert.Same(expression, caseClause.Expression());
        foreach (var clause in new[] { caseClause, defaultClause })
        {
            Assert.Same(statements, clause.StatementList());
            Assert.Same(statements, clause.CaseOrDefaultClauseData().Statements);
            var children = new List<Node>();
            clause.ForEachChild(child =>
            {
                children.Add(child);
                return false;
            });
            if (clause.Kind == Kind.CaseClause)
            {
                Assert.Equal([expression, statements.Nodes[0]], children);
            }
            else
            {
                Assert.Equal(statements.Nodes.ToArray(), children);
            }
            var clone = clause.Clone(factory);
            Assert.Equal(clause.Kind, clone.Kind);
            if (clause.Kind == Kind.CaseClause)
            {
                Assert.Same(expression, clone.Expression());
            }
            Assert.Same(statements, clone.StatementList());
        }
    }

    [Fact]
    public void NodeAccessorsSharedKinds()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var name = factory.NewIdentifier("T");
        var modifiers = factory.NewModifierList([factory.NewToken(Kind.ExportKeyword)]);
        foreach (var node in new[]
        {
            factory.NewTypeAliasDeclaration(modifiers, name, null, null),
            factory.NewJSTypeAliasDeclaration(modifiers, name, null, null),
        })
        {
            var data = node.AsTypeAliasDeclaration();
            Assert.Same(name, node.Name());
            Assert.Same(modifiers, node.Modifiers());
            Assert.Same(data, node.DeclarationData());
            Assert.Same(data, node.ExportableData());
            Assert.Same(data, node.FlowNodeData());
        }
    }

    [Fact]
    public void NodeAccessorsMissing()
    {
        var factory = AstUtil.NewNodeFactory(default);
        Node[] nodes =
        [
            factory.NewToken(Kind.Unknown),
            factory.NewToken(Kind.EndOfFile),
            factory.NewToken(Kind.PlusToken),
            AstUtil.NewFlowSwitchClauseData(null, 0, 0),
            AstUtil.NewFlowReduceLabelData(null, null),
        ];
        foreach (var node in nodes)
        {
            Assert.Null(node.Name());
            Assert.Null(node.Modifiers());
            Assert.Null(node.DeclarationData());
            Assert.Null(node.ExportableData());
            Assert.Null(node.FlowNodeData());
            Assert.Null(node.LocalsContainerData());
            Assert.Null(node.FunctionLikeData());
            Assert.Null(node.BodyData());
            Assert.Null(node.LiteralLikeData());
            if (node is FlowSwitchClauseData or FlowReduceLabelData)
            {
                Assert.Null(node.Clone(factory)); // Go: Clone dispatch returns nil for flow data
            }
        }
    }

    [Fact]
    public void NodeCastRejectsWrongKind()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var identifier = factory.NewIdentifier("name");
        Assert.Equal("Invalid node cast to StringLiteral", Assert.Throws<InvalidOperationException>(() => identifier.AsStringLiteral()).Message);
        var literal = factory.NewStringLiteral("name", TokenFlags.None);
        Assert.Equal("Invalid node cast to Identifier", Assert.Throws<InvalidOperationException>(() => literal.AsIdentifier()).Message);
        Assert.Equal("Invalid node cast to FlowSwitchClauseData", Assert.Throws<InvalidOperationException>(() => factory.NewToken(Kind.PlusToken).AsFlowSwitchClauseData()).Message);
        foreach (var kind in new[] { Kind.Identifier, Kind.StringLiteral, Kind.TrueKeyword, Kind.AnyKeyword })
        {
            Assert.Equal("Invalid node cast to Token", Assert.Throws<InvalidOperationException>(() => factory.NewToken(kind).AsToken()).Message);
        }
        Assert.Equal(Kind.PlusToken, factory.NewToken(Kind.PlusToken).AsToken().Kind);
        Assert.Equal("Invalid token kind", Assert.Throws<InvalidOperationException>(() => factory.NewToken(Kind.FunctionDeclaration)).Message);
    }

    [Fact]
    public void TextAccessor()
    {
        var factory = AstUtil.NewNodeFactory(default);
        Assert.Equal("a", factory.NewIdentifier("a").Text());
        Assert.Equal("ns:n", factory.NewJsxNamespacedName(factory.NewIdentifier("ns"), factory.NewIdentifier("n")).Text());
        Assert.Equal("ab", factory.NewJSDocText(["a", "b"]).Text());
        Assert.Equal("meta", factory.NewMetaProperty(Kind.ImportKeyword, factory.NewIdentifier("meta")).Text());
        Assert.Throws<InvalidOperationException>(() => factory.NewBlock(null, false).Text());
    }

    [Fact]
    public void SetParentInChildrenAndContains()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var a = factory.NewIdentifier("a");
        var b = factory.NewIdentifier("b");
        var binary = factory.NewBinaryExpression(null, a, null, factory.NewToken(Kind.PlusToken), b);
        var statement = factory.NewExpressionStatement(binary);
        AstUtil.SetParentInChildren(statement);
        Assert.Same(binary, a.Parent);
        Assert.Same(binary, b.Parent);
        Assert.Same(statement, binary.Parent);
        Assert.Null(statement.Parent);
        Assert.Same(binary, binary.AsBinaryExpression().OperatorToken.Parent);
        Assert.True(statement.Contains(a));
        Assert.True(binary.Contains(b));
        // Walking up from a descendant reaches the unparented root; Go panics unless that root is a SourceFile.
        Assert.Equal("descendant is not parented", Assert.Throws<InvalidOperationException>(() => binary.Contains(statement)).Message);
        Assert.Equal("descendant is not parented", Assert.Throws<InvalidOperationException>(() => a.Contains(statement)).Message);
    }

    [Fact]
    public void NodeIdsAreLazyAndStable()
    {
        var factory = AstUtil.NewNodeFactory(default);
        var a = factory.NewIdentifier("a");
        var b = factory.NewIdentifier("b");
        var ida = AstUtil.GetNodeId(a);
        Assert.NotEqual(0UL, ida);
        Assert.Equal(ida, AstUtil.GetNodeId(a));
        Assert.True(AstUtil.GetNodeId(b) > ida);
        var generator = new NodeIdGenerator();
        var c = factory.NewIdentifier("c");
        var idc = generator.GetNodeId(c);
        Assert.True(idc >= AstUtil.BlockIdOffset);
        Assert.Equal(idc + 1, generator.GetNodeId(factory.NewIdentifier("d")));
        Assert.Equal(ida, generator.GetNodeId(a)); // already assigned
        Assert.Equal(idc, AstUtil.GetNodeId(c));
        Assert.Equal(Kind.Identifier, c.Kind); // shares a word with the id
    }
}

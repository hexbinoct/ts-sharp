// Structural tests over every generated node type, driven by reflection over NodeFactory.New* and by
// tools/scripts/tsc/ast.json (read at test time): factory parameter order = schema member order, ForEachChild
// visits children in schema order (delegate and struct visitor), Update returns the same instance when nothing
// changed, Clone/VisitEachChild semantics, and the kind-indexed accessor tables agree with the class interfaces.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using TsSharp.Ast;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.Ast;

public class GeneratedNodeTests
{
    private static readonly string[] s_excludedFactoryMethods =
        ["NewSourceFile", "NewModifier", "NewNodeList", "NewModifierList", "NewCommentRange"];

    public static TheoryData<string> FactoryMethods()
    {
        var data = new TheoryData<string>();
        foreach (var m in typeof(NodeFactory).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (m.Name.StartsWith("New", StringComparison.Ordinal) && m.ReturnType == typeof(Node) &&
                Array.IndexOf(s_excludedFactoryMethods, m.Name) < 0)
            {
                data.Add(m.Name);
            }
        }
        return data;
    }

    private static JsonObject? s_schema;

    private static JsonObject Definitions()
    {
        if (s_schema == null)
        {
            var root = ReferencePaths.TypeScriptRoot();
            var path = root is null ? null : Path.Combine(root, "tools", "scripts", "tsc", "ast.json");
            if (path is null || !File.Exists(path)) Assert.Skip("tools/scripts/tsc/ast.json not found");
            s_schema = (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;
        }
        return (JsonObject)s_schema["nodes"]!["definitions"]!;
    }

    private static JsonArray MembersOf(string className) =>
        ((JsonObject)Definitions()[className]!)["members"] as JsonArray ?? [];

    private static string GoParamName(string name)
    {
        var n = name.StartsWith("JSDoc", StringComparison.Ordinal) ? "jsdoc" + name[5..] : char.ToLowerInvariant(name[0]) + name[1..];
        return n switch { "type" => "typeNode", "default" => "defaultNode", "case" => "caseNode", _ => n };
    }

    private sealed class Built
    {
        public required Node Node;
        public required object?[] Args;
        public required List<Node> Children;
    }

    private static Built Build(MethodInfo method, NodeFactory f, Kind kind, bool isNameFirst)
    {
        var ps = method.GetParameters();
        var args = new object?[ps.Length];
        var children = new List<Node>();
        Node? name = null, typeExpression = null;
        var counter = 0;
        Node Ident() => f.NewIdentifier("c" + counter++);
        for (var i = 0; i < ps.Length; i++)
        {
            var p = ps[i];
            var t = p.ParameterType;
            if (t == typeof(Kind))
            {
                args[i] = p.Name == "kind" ? kind : Kind.Unknown;
            }
            else if (t == typeof(Node))
            {
                var n = Ident();
                args[i] = n;
                if (p.Name == "name") name = n;
                if (p.Name == "typeExpression") typeExpression = n;
                children.Add(n);
            }
            else if (t == typeof(ModifierList))
            {
                var nodes = new[] { Ident(), Ident() };
                args[i] = f.NewModifierList(nodes);
                children.AddRange(nodes);
            }
            else if (t == typeof(NodeList))
            {
                var nodes = new[] { Ident(), Ident() };
                args[i] = f.NewNodeList(nodes);
                children.AddRange(nodes);
            }
            else if (t == typeof(Node[]))
            {
                var nodes = new[] { Ident(), Ident() };
                args[i] = nodes;
                children.AddRange(nodes);
            }
            else if (t == typeof(string))
            {
                args[i] = "s";
            }
            else if (t == typeof(string[]))
            {
                args[i] = new[] { "t" };
            }
            else if (t == typeof(bool))
            {
                args[i] = p.Name == "isNameFirst" && isNameFirst;
            }
            else if (t == typeof(object))
            {
                args[i] = new object();
            }
            else if (t.IsEnum || t == typeof(int))
            {
                args[i] = Activator.CreateInstance(t);
            }
            else
            {
                throw new InvalidOperationException($"{method.Name}: unhandled parameter type {t}");
            }
        }
        var node = (Node)method.Invoke(f, args)!;
        if (node is JSDocParameterOrPropertyTag && !isNameFirst)
        {
            // Hand-written visitor order: TagName, TypeExpression, name, Comment.
            var ni = children.IndexOf(name!);
            var ti = children.IndexOf(typeExpression!);
            (children[ni], children[ti]) = (children[ti], children[ni]);
        }
        return new Built { Node = node, Args = args, Children = children };
    }

    private static Kind FindValidKind(MethodInfo method)
    {
        if (!method.GetParameters().Any(p => p.Name == "kind" && p.ParameterType == typeof(Kind))) return Kind.Unknown;
        for (var k = 0; k < (int)Kind.Count; k++)
        {
            try
            {
                Build(method, new NodeFactory(), (Kind)k, true);
                return (Kind)k;
            }
            catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException)
            {
            }
        }
        throw new InvalidOperationException($"{method.Name}: no kind accepted");
    }

    private static List<Node> Children(Node node)
    {
        var list = new List<Node>();
        node.ForEachChild(child =>
        {
            list.Add(child);
            return false;
        });
        return list;
    }

    private struct CollectingVisitor : INodeVisitor
    {
        public List<Node> Nodes;

        public bool Visit(Node node)
        {
            Nodes.Add(node);
            return false;
        }
    }

    private struct StopVisitor : INodeVisitor
    {
        public int Count;

        public bool Visit(Node node)
        {
            Count++;
            return true;
        }
    }

    [Theory]
    [MemberData(nameof(FactoryMethods))]
    public void FactoryParametersFollowSchemaOrder(string methodName)
    {
        var method = typeof(NodeFactory).GetMethod(methodName)!;
        var built = Build(method, new NodeFactory(), FindValidKind(method), true);
        var expected = new List<string>();
        foreach (var m in MembersOf(built.Node.GetType().Name))
        {
            if ((bool?)m!["noFactory"] == true || (bool?)m["goOnly"] == true) continue;
            expected.Add(GoParamName((string)m["name"]!));
        }
        Assert.Equal(expected, method.GetParameters().Select(p => p.Name!).ToList());
    }

    [Theory]
    [MemberData(nameof(FactoryMethods))]
    public void ForEachChildVisitsChildrenInSchemaOrder(string methodName)
    {
        var method = typeof(NodeFactory).GetMethod(methodName)!;
        var kind = FindValidKind(method);
        foreach (var isNameFirst in (bool[])[true, false])
        {
            var built = Build(method, new NodeFactory(), kind, isNameFirst);
            var node = built.Node;
            Assert.Equal(built.Children, Children(node));

            var visitor = new CollectingVisitor { Nodes = [] };
            Assert.False(node.ForEachChild(ref visitor));
            Assert.Equal(built.Children, visitor.Nodes);

            // A visitor returning true stops at the first child.
            var stop = new StopVisitor();
            Assert.Equal(built.Children.Count > 0, node.ForEachChild(ref stop));
            Assert.Equal(Math.Min(1, built.Children.Count), stop.Count);
            var delegateCount = 0;
            Assert.Equal(built.Children.Count > 0, node.ForEachChild(_ =>
            {
                delegateCount++;
                return true;
            }));
            Assert.Equal(Math.Min(1, built.Children.Count), delegateCount);
        }
    }

    [Theory]
    [MemberData(nameof(FactoryMethods))]
    public void UpdateReturnsSameInstanceWhenUnchanged(string methodName)
    {
        var method = typeof(NodeFactory).GetMethod(methodName)!;
        var f = new NodeFactory();
        var built = Build(method, f, FindValidKind(method), true);
        var node = built.Node;
        var update = typeof(NodeFactory).GetMethod("Update" + node.GetType().Name);
        if (update == null)
        {
            // Go generates no Update for leaf nodes (no child members).
            Assert.Empty(built.Children);
            return;
        }
        var ps = method.GetParameters();
        var updateArgs = new List<object?> { node };
        for (var i = 0; i < ps.Length; i++)
        {
            if (ps[i].Name == "kind" && ps[i].ParameterType == typeof(Kind)) continue;
            updateArgs.Add(built.Args[i]);
        }
        Assert.Same(node, update.Invoke(f, updateArgs.ToArray()));

        // Change the first child argument: a new node of the same kind, carrying the original Flags and Loc.
        node.Loc = CoreUtil.NewTextRange(3, 7);
        node.Flags |= NodeFlags.Synthesized;
        var changed = updateArgs.ToArray();
        for (var i = 1; i < changed.Length; i++)
        {
            var replaced = changed[i] switch
            {
                Node => (object)f.NewIdentifier("changed"),
                ModifierList => f.NewModifierList([]),
                NodeList => f.NewNodeList([]),
                Node[] => Array.Empty<Node>(),
                _ => null,
            };
            if (replaced != null)
            {
                changed[i] = replaced;
                break;
            }
        }
        var updated = (Node)update.Invoke(f, changed)!;
        Assert.NotSame(node, updated);
        Assert.Equal(node.Kind, updated.Kind);
        Assert.Equal(node.Flags, updated.Flags);
        Assert.Equal(node.Loc, updated.Loc);
    }

    [Theory]
    [MemberData(nameof(FactoryMethods))]
    public void CloneAndVisitEachChild(string methodName)
    {
        var method = typeof(NodeFactory).GetMethod(methodName)!;
        var f = new NodeFactory();
        var built = Build(method, f, FindValidKind(method), true);
        var node = built.Node;
        node.Loc = CoreUtil.NewTextRange(1, 2);

        var clone = node.Clone(f);
        Assert.NotSame(node, clone);
        Assert.Equal(node.Kind, clone.Kind);
        Assert.Equal(node.GetType(), clone.GetType());
        Assert.Equal(node.Loc, clone.Loc);
        Assert.Equal(built.Children, Children(clone));

        var identity = NodeVisitor.NewNodeVisitor(n => n, f, default);
        Assert.Same(node, identity.VisitEachChild(node));

        var replacing = NodeVisitor.NewNodeVisitor(n => f.NewIdentifier(n.Text() + "'"), f, default);
        var visited = replacing.VisitEachChild(node);
        if (built.Children.Count == 0)
        {
            Assert.Same(node, visited);
        }
        else
        {
            Assert.NotSame(node, visited);
            Assert.Equal(node.Kind, visited.Kind);
            Assert.Equal(built.Children.Select(c => c.Text() + "'"), Children(visited).Select(c => c.Text()));
        }
    }

    private static readonly (string Method, Type Interface)[] s_accessors =
    [
        ("CaseOrDefaultClauseData", typeof(CaseOrDefaultClauseBase)),
        ("FlowNodeData", typeof(FlowNodeBase)),
        ("DeclarationData", typeof(DeclarationBase)),
        ("ExportableData", typeof(ExportableBase)),
        ("LocalsContainerData", typeof(LocalsContainerBase)),
        ("FunctionLikeData", typeof(FunctionLikeBase)),
        ("ClassLikeData", typeof(ClassLikeBase)),
        ("BodyData", typeof(BodyBase)),
        ("LiteralLikeData", typeof(LiteralLikeNodeBase)),
        ("TemplateLiteralLikeData", typeof(TemplateLiteralLikeNodeBase)),
    ];

    [Theory]
    [MemberData(nameof(FactoryMethods))]
    public void AccessorTablesMatchClassInterfaces(string methodName)
    {
        var method = typeof(NodeFactory).GetMethod(methodName)!;
        var built = Build(method, new NodeFactory(), FindValidKind(method), true);
        var node = built.Node;
        var type = node.GetType();
        foreach (var (accessor, iface) in s_accessors)
        {
            var result = typeof(Node).GetMethod(accessor)!.Invoke(node, null);
            if (iface.IsAssignableFrom(type)) Assert.Same(node, result);
            else Assert.Null(result);
        }

        // As<Class>() accepts the node; Name() dispatches to the class field.
        Assert.Same(node, typeof(Node).GetMethod("As" + type.Name)!.Invoke(node, null));
        var nameField = type.GetField("name", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.Same(nameField?.GetValue(node), node.Name());

        var modifiersField = type.GetField("modifiers", BindingFlags.Instance | BindingFlags.NonPublic);
        if (modifiersField != null)
        {
            // Go dispatches Modifiers()/SetModifiers only for nodes with a schema `modifiers` member; nodes that merely
            // inherit ModifiersBase storage (e.g. EnumMember, FunctionTypeNode) return nil and ignore SetModifiers.
            var hasMember = MembersOf(type.Name).Any(m => (string)m!["name"]! == "modifiers");
            var probe = new NodeFactory().NewModifierList([]);
            modifiersField.SetValue(node, probe);
            Assert.Same(hasMember ? probe : null, node.Modifiers());
            var replacement = new NodeFactory().NewModifierList([]);
            node.AsMutable().SetModifiers(replacement);
            Assert.Same(hasMember ? replacement : probe, modifiersField.GetValue(node));
        }
        else
        {
            Assert.Null(node.Modifiers());
        }
    }

    [Fact]
    public void NewTokenAllocatesTheCanonicalClass()
    {
        var f = new NodeFactory();
        for (var k = (int)Kind.FirstToken; k <= (int)Kind.LastToken; k++)
        {
            var kind = (Kind)k;
            var token = f.NewToken(kind);
            Assert.Equal(kind, token.Kind);
            Assert.Equal(CoreUtil.UndefinedTextRange(), token.Loc);
            var expected = kind switch
            {
                Kind.Identifier => typeof(Identifier),
                Kind.PrivateIdentifier => typeof(PrivateIdentifier),
                Kind.NumericLiteral => typeof(NumericLiteral),
                Kind.BigIntLiteral => typeof(BigIntLiteral),
                Kind.StringLiteral => typeof(StringLiteral),
                Kind.JsxText => typeof(JsxText),
                Kind.RegularExpressionLiteral => typeof(RegularExpressionLiteral),
                Kind.NoSubstitutionTemplateLiteral => typeof(NoSubstitutionTemplateLiteral),
                Kind.TemplateHead => typeof(TemplateHead),
                Kind.TemplateMiddle => typeof(TemplateMiddle),
                Kind.TemplateTail => typeof(TemplateTail),
                _ when AstUtil.IsKeywordExpressionKind(kind) => typeof(KeywordExpression),
                _ when AstUtil.IsKeywordTypeKind(kind) => typeof(KeywordTypeNode),
                _ => typeof(Token),
            };
            Assert.Equal(expected, token.GetType());
        }
        Assert.Equal("Invalid token kind", Assert.Throws<InvalidOperationException>(() => f.NewToken(Kind.FunctionDeclaration)).Message);
        Assert.Equal((int)Kind.LastToken + 1, f.NodeCount());
    }

    [Fact]
    public void FactoryCountsAndHooks()
    {
        var created = new List<Node>();
        var updatedPairs = new List<(Node, Node)>();
        var clonedPairs = new List<(Node, Node)>();
        var f = AstUtil.NewNodeFactory(new NodeFactoryHooks
        {
            OnCreate = created.Add,
            OnUpdate = (n, o) => updatedPairs.Add((n, o)),
            OnClone = (n, o) => clonedPairs.Add((n, o)),
        });
        var id = f.NewIdentifier("x");
        Assert.Equal(1, f.TextCount());
        var expr = f.NewExpressionStatement(id);
        Assert.Equal(2, f.NodeCount());
        Assert.Equal([id, expr], created);
        var updated = f.UpdateExpressionStatement(expr.AsExpressionStatement(), f.NewIdentifier("y"));
        Assert.Equal([(updated, expr)], updatedPairs);
        var clone = expr.Clone(f);
        Assert.Equal([(clone, expr)], clonedPairs);
        Assert.Equal(2, updatedPairs.Count); // cloneNode calls updateNode first
    }

    [Fact]
    public void SubtreeFactsResolutionHasCSharpOverrides()
    {
        // Every Go method selection that names the node itself must be declared on the C# class (hand-written or
        // generated); NodeDefault selections must not be overridden; base selections are generated forwarders.
        var asm = typeof(Node).Assembly;
        var table = (Array)asm.GetType("TsSharp.Ast.SubtreeFactsResolution")!.GetField("Table", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.True(table.Length > 150);
        foreach (var entry in table)
        {
            var tuple = ((string Node, string Compute, string Propagate))entry!;
            var type = asm.GetType("TsSharp.Ast." + tuple.Node)!;
            foreach (var (method, resolved) in new[] { ("computeSubtreeFacts", tuple.Compute), ("propagateSubtreeFacts", tuple.Propagate) })
            {
                var declared = type.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) != null;
                Assert.True(declared == (resolved != "NodeDefault"), $"{tuple.Node}.{method} (Go selects {resolved}) declared={declared}");
            }
        }
    }
}

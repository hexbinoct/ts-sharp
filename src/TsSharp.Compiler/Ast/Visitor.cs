// Ported from TypeScript v7.1.2: tsc/internal/ast/visitor.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;

namespace TsSharp.Ast;

// NodeVisitor

public sealed class NodeVisitor
{
    public Func<Node, Node> Visit; // Required. The callback used to visit a node
    public NodeFactory Factory; // Required. The NodeFactory used to produce new nodes when passed to VisitEachChild
    public NodeVisitorHooks Hooks; // Hooks to be invoked when visiting a node

    public static NodeVisitor NewNodeVisitor(Func<Node, Node> visit, NodeFactory factory, NodeVisitorHooks hooks)
    {
        factory ??= new NodeFactory();
        return new NodeVisitor { Visit = visit, Factory = factory, Hooks = hooks };
    }

    public SourceFile VisitSourceFile(SourceFile node) => VisitNode(node).AsSourceFile();

    /// <summary>
    /// Visits a Node, possibly returning a new Node in its place.
    ///   - If the input node is null, then the output is null.
    ///   - If v.Visit is null, then the output is the input.
    ///   - If v.Visit returns null, then the output is null.
    ///   - If v.Visit returns a SyntaxList Node, then the output is the only child of the SyntaxList Node.
    /// </summary>
    public Node VisitNode(Node node)
    {
        if (node == null || Visit == null)
        {
            return node;
        }

        if (Visit != null)
        {
            var visited = Visit(node);
            if (visited != null && visited.Kind == Kind.SyntaxList)
            {
                var nodes = visited.AsSyntaxList().Children;
                if (nodes == null || nodes.Length != 1)
                {
                    throw new InvalidOperationException("Expected only a single node to be written to output");
                }
                visited = nodes[0];
                if (visited != null && visited.Kind == Kind.SyntaxList)
                {
                    throw new InvalidOperationException("The result of visiting and lifting a Node may not be SyntaxList");
                }
            }
            return visited;
        }

        return node;
    }

    /// <summary>
    /// Visits an embedded Statement (i.e., the single statement body of a loop, `if..else` branch, etc.), possibly
    /// returning a new Statement in its place.
    ///   - If the input node is null, then the output is null.
    ///   - If v.Visit is null, then the output is the input.
    ///   - If v.Visit returns null, then the output is null.
    ///   - If v.Visit returns a SyntaxList Node, then the output is either the only child of the SyntaxList Node, or a
    ///     Block containing the nodes in the list.
    /// </summary>
    public Node VisitEmbeddedStatement(Node node)
    {
        if (node == null || Visit == null)
        {
            return node;
        }

        var visited = Visit(node);
        if (visited == null)
        {
            return null;
        }
        return liftToBlock(visited);
    }

    /// <summary>
    /// Visits a NodeList, possibly returning a new NodeList in its place.
    ///   - If the input NodeList is null, the output is null.
    ///   - If v.Visit is null, then the output is the input.
    ///   - If v.Visit returns null, the visited Node will be absent in the output.
    ///   - If v.Visit returns a different Node than the input, a new NodeList will be generated and returned.
    ///   - If v.Visit returns a SyntaxList Node, then the children of that node will be merged into the output and a
    ///     new NodeList will be returned.
    ///   - If this method returns a new NodeList for any reason, it will have the same Loc as the input NodeList.
    /// </summary>
    public NodeList VisitNodes(NodeList nodes)
    {
        if (nodes == null || Visit == null)
        {
            return nodes;
        }

        var (result, changed) = VisitSlice(nodes.Nodes);
        if (changed)
        {
            var list = Factory.NewNodeList(result);
            list.Loc = nodes.Loc;
            return list;
        }

        return nodes;
    }

    /// <summary>Visits a ModifierList, possibly returning a new ModifierList in its place (same rules as VisitNodes).</summary>
    public ModifierList VisitModifiers(ModifierList nodes)
    {
        if (nodes == null || Visit == null)
        {
            return nodes;
        }

        var (result, changed) = VisitSlice(nodes.Nodes);
        if (changed)
        {
            var list = Factory.NewModifierList(result);
            list.Loc = nodes.Loc;
            return list;
        }

        return nodes;
    }

    /// <summary>
    /// Visits a slice of Nodes, returning the resulting slice and a value indicating whether the slice was changed.
    ///   - If the input slice is null, the output is null.
    ///   - If v.Visit is null, then the output is the input.
    ///   - If v.Visit returns null, the visited Node will be absent in the output.
    ///   - If v.Visit returns a different Node than the input, a new slice will be generated and returned.
    ///   - If v.Visit returns a SyntaxList Node, then the children of that node will be merged into the output and a
    ///     new slice will be returned.
    /// </summary>
    public (NodeSlice result, bool changed) VisitSlice(NodeSlice nodes)
    {
        if (nodes == null || Visit == null)
        {
            return (nodes, false);
        }

        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (Visit == null)
            {
                break;
            }

            var visited = Visit(node);
            if (visited == null || visited != node)
            {
                var updated = new List<Node>(nodes.Length);
                for (var k = 0; k < i; k++) updated.Add(nodes[k]);

                while (true)
                {
                    // finish prior loop
                    if (visited == null)
                    {
                        // do nothing
                    }
                    else if (visited.Kind == Kind.SyntaxList)
                    {
                        var children = visited.AsSyntaxList().Children;
                        if (children != null) updated.AddRange(children);
                    }
                    else
                    {
                        updated.Add(visited);
                    }

                    i++;

                    // loop over remaining elements
                    if (i >= nodes.Length)
                    {
                        break;
                    }

                    if (Visit != null)
                    {
                        node = nodes[i];
                        visited = Visit(node);
                    }
                    else
                    {
                        for (var k = i; k < nodes.Length; k++) updated.Add(nodes[k]);
                        break;
                    }
                }

                return (updated.ToArray(), true);
            }
        }

        return (nodes, false);
    }

    /// <summary>
    /// Visits each child of a Node, possibly returning a new Node of the same kind in its place.
    /// Panics if visiting a non-null required child returns null.
    /// </summary>
    public Node VisitEachChild(Node node)
    {
        if (node == null || Visit == null)
        {
            return node;
        }

        return node.VisitEachChild(this);
    }

    internal Node visitNode(Node node)
    {
        if (Hooks.VisitNode != null)
        {
            return Hooks.VisitNode(node, this);
        }
        return VisitNode(node);
    }

    internal Node visitEmbeddedStatement(Node node)
    {
        if (Hooks.VisitEmbeddedStatement != null)
        {
            return Hooks.VisitEmbeddedStatement(node, this);
        }
        if (Hooks.VisitNode != null)
        {
            return liftToBlock(Hooks.VisitNode(node, this));
        }
        return VisitEmbeddedStatement(node);
    }

    internal Node visitIterationBody(Node node)
    {
        if (Hooks.VisitIterationBody != null)
        {
            return Hooks.VisitIterationBody(node, this);
        }
        return visitEmbeddedStatement(node);
    }

    internal Node visitFunctionBody(Node node)
    {
        if (Hooks.VisitFunctionBody != null)
        {
            return Hooks.VisitFunctionBody(node, this);
        }
        return visitNode(node);
    }

    internal Node visitToken(Node node)
    {
        if (Hooks.VisitToken != null)
        {
            return Hooks.VisitToken(node, this);
        }
        return VisitNode(node);
    }

    internal NodeList visitNodes(NodeList nodes)
    {
        if (Hooks.VisitNodes != null)
        {
            return Hooks.VisitNodes(nodes, this);
        }
        return VisitNodes(nodes);
    }

    internal ModifierList visitModifiers(ModifierList nodes)
    {
        if (Hooks.VisitModifiers != null)
        {
            return Hooks.VisitModifiers(nodes, this);
        }
        return VisitModifiers(nodes);
    }

    internal NodeList visitParameters(NodeList nodes)
    {
        if (Hooks.VisitParameters != null)
        {
            return Hooks.VisitParameters(nodes, this);
        }
        return visitNodes(nodes);
    }

    internal NodeList visitTopLevelStatements(NodeList nodes)
    {
        if (Hooks.VisitTopLevelStatements != null)
        {
            return Hooks.VisitTopLevelStatements(nodes, this);
        }
        return visitNodes(nodes);
    }

    internal Node liftToBlock(Node node)
    {
        Node[] nodes = null;
        if (node != null)
        {
            if (node.Kind == Kind.SyntaxList)
            {
                nodes = node.AsSyntaxList().Children;
            }
            else
            {
                nodes = [node];
            }
        }
        if (nodes != null && nodes.Length == 1)
        {
            node = nodes[0];
        }
        else
        {
            node = Factory.NewBlock(Factory.NewNodeList(nodes), true /*multiLine*/);
        }
        if (node.Kind == Kind.SyntaxList)
        {
            throw new InvalidOperationException("The result of visiting and lifting a Node may not be SyntaxList");
        }
        return node;
    }
}

/// <summary>These hooks are used to intercept the default behavior of the visitor.</summary>
public struct NodeVisitorHooks
{
    public Func<Node, NodeVisitor, Node> VisitNode; // Overrides visiting a Node. Only invoked by the VisitEachChild method on a given Node subtype.
    public Func<Node, NodeVisitor, Node> VisitToken; // Overrides visiting a TokenNode. Only invoked by the VisitEachChild method on a given Node subtype.
    public Func<NodeList, NodeVisitor, NodeList> VisitNodes; // Overrides visiting a NodeList. Only invoked by the VisitEachChild method on a given Node subtype.
    public Func<ModifierList, NodeVisitor, ModifierList> VisitModifiers; // Overrides visiting a ModifierList. Only invoked by the VisitEachChild method on a given Node subtype.
    public Func<Node, NodeVisitor, Node> VisitEmbeddedStatement; // Overrides visiting a Node when it is the embedded statement body of an iteration statement, `if` statement, or `with` statement.
    public Func<Node, NodeVisitor, Node> VisitIterationBody; // Overrides visiting a Node when it is the embedded statement body of an iteration statement.
    public Func<NodeList, NodeVisitor, NodeList> VisitParameters; // Overrides visiting a ParameterList.
    public Func<Node, NodeVisitor, Node> VisitFunctionBody; // Overrides visiting a function body.
    public Func<NodeList, NodeVisitor, NodeList> VisitTopLevelStatements; // Overrides visiting a variable environment.
}

public static partial class AstUtil
{
    public static NodeVisitor NewNodeVisitor(Func<Node, Node> visit, NodeFactory factory, NodeVisitorHooks hooks) =>
        NodeVisitor.NewNodeVisitor(visit, factory, hooks);

    internal static T requiredChild<T>(T original, T child) where T : class
    {
        if (original != null && child == null)
        {
            throw new InvalidOperationException("Visitor returned nil for a required child");
        }
        return child;
    }
}

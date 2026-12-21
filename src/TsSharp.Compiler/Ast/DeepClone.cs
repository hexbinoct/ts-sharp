// Ported from TypeScript v7.1.2: tsc/internal/ast/deepclone.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Core;

namespace TsSharp.Ast;

public sealed partial class NodeFactory
{
    // Ideally, this would get cached on the node factory so there's only ever one set of closures made per factory
    private static NodeVisitor getDeepCloneVisitor(NodeFactory f, bool syntheticLocation)
    {
        NodeVisitor visitor = null;
        visitor = AstUtil.NewNodeVisitor(
            node =>
            {
                var visited = visitor.VisitEachChild(node);
                if (visited != node)
                {
                    if (syntheticLocation)
                    {
                        visited.Loc = CoreUtil.NewTextRange(-1, -1);
                    }
                    return visited;
                }
                var c = node.Clone(f); // forcibly clone leaf nodes, which will then cascade new nodes/arrays upwards via `update` calls
                // In strada, `factory.cloneNode` was dynamic and did _not_ clone positions for any "special cases", meanwhile
                // Node.Clone in corsa reliably uses `Update` calls for all nodes and so copies locations by default.
                // Deep clones are done to copy a node across files, so here, we explicitly make the location range synthetic on all cloned nodes
                if (syntheticLocation)
                {
                    c.Loc = CoreUtil.NewTextRange(-1, -1);
                }
                return c;
            },
            f,
            new NodeVisitorHooks
            {
                VisitNodes = (nodes, v) =>
                {
                    if (nodes == null)
                    {
                        return null;
                    }
                    var visited = v.VisitNodes(nodes);
                    NodeList newList;
                    if (visited != nodes)
                    {
                        newList = visited;
                    }
                    else
                    {
                        newList = nodes.Clone(v.Factory);
                    }
                    if (syntheticLocation)
                    {
                        newList.Loc = CoreUtil.NewTextRange(-1, -1);
                        if (nodes.HasTrailingComma())
                        {
                            newList.Nodes[^1].Loc = CoreUtil.NewTextRange(-2, -2);
                        }
                    }
                    return newList;
                },
                VisitModifiers = (nodes, v) =>
                {
                    if (nodes == null)
                    {
                        return null;
                    }
                    var visited = v.VisitModifiers(nodes);
                    ModifierList newList;
                    if (visited != nodes)
                    {
                        newList = visited;
                    }
                    else
                    {
                        newList = nodes.Clone(v.Factory);
                    }
                    if (syntheticLocation)
                    {
                        newList.Loc = CoreUtil.NewTextRange(-1, -1);
                        if (nodes.HasTrailingComma())
                        {
                            newList.Nodes[^1].Loc = CoreUtil.NewTextRange(-2, -2);
                        }
                    }
                    return newList;
                },
            });
        return visitor;
    }

    public Node DeepCloneNode(Node node) => getDeepCloneVisitor(this, true /*syntheticLocation*/).VisitNode(node);

    public Node DeepCloneReparse(Node node)
    {
        if (node != null)
        {
            node = getDeepCloneVisitor(this, false /*syntheticLocation*/).VisitNode(node);
            AstUtil.SetParentInChildren(node);
            node.Flags |= NodeFlags.Reparsed;
        }
        return node;
    }

    public ModifierList DeepCloneReparseModifiers(ModifierList modifiers) =>
        getDeepCloneVisitor(this, false /*syntheticLocation*/).VisitModifiers(modifiers);
}

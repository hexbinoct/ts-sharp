// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/classthis.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Printing;

namespace TsSharp.Transformers.EsTransforms;

public static partial class EsTransformsUtil
{
    /// <summary>
    /// Gets whether a node is a `static {}` block containing only a single assignment of the static `this` to the `_classThis`
    /// (or similar) variable stored in the `classthis` property of the block's `EmitNode`.
    /// </summary>
    internal static bool isClassThisAssignmentBlock(EmitContext emitContext, Node node)
    {
        if (AstUtil.IsClassStaticBlockDeclaration(node))
        {
            var n = node.AsClassStaticBlockDeclaration();
            var body = n.Body.AsBlock();
            if (body.Statements.Nodes.Length == 1)
            {
                var statement = body.Statements.Nodes[0];
                if (AstUtil.IsExpressionStatement(statement))
                {
                    var expression = statement.Expression();
                    if (AstUtil.IsAssignmentExpression(expression, true /*excludeCompoundAssignment*/))
                    {
                        var binary = expression.AsBinaryExpression();
                        return AstUtil.IsIdentifier(binary.Left) &&
                            emitContext.ClassThis(node) == binary.Left &&
                            binary.Right.Kind == Kind.ThisKeyword;
                    }
                }
            }
        }
        return false;
    }
}

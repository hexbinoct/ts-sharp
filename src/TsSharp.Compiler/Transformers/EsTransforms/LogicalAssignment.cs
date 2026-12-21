// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/logicalassignment.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;

namespace TsSharp.Transformers.EsTransforms;

internal sealed class logicalAssignmentTransformer : Transformer
{
    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsLogicalAssignments) == 0)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.BinaryExpression:
                return visitBinaryExpression(node.AsBinaryExpression());
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal Node visitBinaryExpression(BinaryExpression node)
    {
        Kind nonAssignmentOperator;
        switch (node.OperatorToken.Kind)
        {
            case Kind.BarBarEqualsToken:
                nonAssignmentOperator = Kind.BarBarToken;
                break;
            case Kind.AmpersandAmpersandEqualsToken:
                nonAssignmentOperator = Kind.AmpersandAmpersandToken;
                break;
            case Kind.QuestionQuestionEqualsToken:
                nonAssignmentOperator = Kind.QuestionQuestionToken;
                break;
            default:
                return Visitor().VisitEachChild(node.AsNode());
        }

        var left = AstUtil.SkipOuterExpressions(Visitor().VisitNode(node.Left), OuterExpressionKinds.OEKParentheses | OuterExpressionKinds.OEKPartiallyEmittedExpressions);
        var assignmentTarget = left;
        var right = AstUtil.SkipParentheses(Visitor().VisitNode(node.Right));

        if (AstUtil.IsAccessExpression(left))
        {
            var propertyAccessTargetSimpleCopiable = TransformersUtil.IsSimpleCopiableExpression(left.Expression());
            var propertyAccessTarget = left.Expression();
            var propertyAccessTargetAssignment = left.Expression();
            if (!propertyAccessTargetSimpleCopiable)
            {
                propertyAccessTarget = Factory().NewTempVariable();
                EmitContext().AddVariableDeclaration(propertyAccessTarget);
                propertyAccessTargetAssignment = Factory().NewAssignmentExpression(
                    propertyAccessTarget,
                    left.Expression());
            }

            if (AstUtil.IsPropertyAccessExpression(left))
            {
                assignmentTarget = Factory().NewPropertyAccessExpression(
                    propertyAccessTarget,
                    null,
                    left.Name(),
                    NodeFlags.None);
                left = Factory().NewPropertyAccessExpression(
                    propertyAccessTargetAssignment,
                    null,
                    left.Name(),
                    NodeFlags.None);
            }
            else
            {
                var elementAccessArgumentSimpleCopiable = TransformersUtil.IsSimpleCopiableExpression(left.AsElementAccessExpression().ArgumentExpression);
                var elementAccessArgument = left.AsElementAccessExpression().ArgumentExpression;
                var argumentExpr = elementAccessArgument;
                if (!elementAccessArgumentSimpleCopiable)
                {
                    elementAccessArgument = Factory().NewTempVariable();
                    EmitContext().AddVariableDeclaration(elementAccessArgument);
                    argumentExpr = Factory().NewAssignmentExpression(
                        elementAccessArgument,
                        left.AsElementAccessExpression().ArgumentExpression);
                }

                assignmentTarget = Factory().NewElementAccessExpression(
                    propertyAccessTarget,
                    null,
                    elementAccessArgument,
                    NodeFlags.None);
                left = Factory().NewElementAccessExpression(
                    propertyAccessTargetAssignment,
                    null,
                    argumentExpr,
                    NodeFlags.None);
            }

        }

        return Factory().NewBinaryExpression(
            null,
            left,
            null,
            Factory().NewToken(nonAssignmentOperator),
            Factory().NewParenthesizedExpression(
                Factory().NewAssignmentExpression(
                    assignmentTarget,
                    right)));
    }
}

public static partial class EsTransformsUtil
{
    internal static Transformer newLogicalAssignmentTransformer(TransformOptions opts)
    {
        var tx = new logicalAssignmentTransformer();
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

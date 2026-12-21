// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/exponentiation.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;

namespace TsSharp.Transformers.EsTransforms;

internal sealed class exponentiationTransformer : Transformer
{
    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsExponentiationOperator) == 0)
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
        switch (node.OperatorToken.Kind)
        {
            case Kind.AsteriskAsteriskEqualsToken:
                return visitExponentiationAssignmentExpression(node);
            case Kind.AsteriskAsteriskToken:
                return visitExponentiationExpression(node);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitExponentiationAssignmentExpression(BinaryExpression node)
    {
        Node target;
        Node value;
        var left = AstUtil.SkipOuterExpressions(Visitor().VisitNode(node.Left), OuterExpressionKinds.OEKParentheses | OuterExpressionKinds.OEKPartiallyEmittedExpressions);
        var right = Visitor().VisitNode(node.Right);
        Node expressionTemp = null;
        Node objExpr = null;
        if (AstUtil.IsAccessExpression(left))
        {
            expressionTemp = left.Expression();
            objExpr = expressionTemp;
            if (expressionTemp.Kind != Kind.SuperKeyword)
            {
                expressionTemp = Factory().NewTempVariable();
                EmitContext().AddVariableDeclaration(expressionTemp);
                objExpr = Factory().NewAssignmentExpression(expressionTemp, left.Expression());
                objExpr.Loc = left.Expression().Loc;
            }
        }
        if (AstUtil.IsElementAccessExpression(left))
        {
            // Transforms `a[x] **= b` into `(_a = a)[_x = x] = Math.pow(_a[_x], b)`
            var argumentExpressionTemp = Factory().NewTempVariable();
            EmitContext().AddVariableDeclaration(argumentExpressionTemp);

            var accessExpr = Factory().NewAssignmentExpression(argumentExpressionTemp, left.AsElementAccessExpression().ArgumentExpression);
            accessExpr.Loc = left.AsElementAccessExpression().ArgumentExpression.Loc;

            target = Factory().NewElementAccessExpression(objExpr, null, accessExpr, NodeFlags.None);

            value = Factory().NewElementAccessExpression(expressionTemp, null, argumentExpressionTemp, NodeFlags.None);
            value.Loc = left.Loc;
        }
        else if (AstUtil.IsPropertyAccessExpression(left))
        {
            // Transforms `a.x **= b` into `(_a = a).x = Math.pow(_a.x, b)`
            target = Factory().NewPropertyAccessExpression(objExpr, null, left.Name(), NodeFlags.None);
            target.Loc = left.Loc;

            value = Factory().NewPropertyAccessExpression(expressionTemp, null, left.Name(), NodeFlags.None);
            value.Loc = left.Loc;
        }
        else
        {
            // Transforms `a **= b` into `a = Math.pow(a, b)`
            target = left;
            value = left;
        }

        var rhs = Factory().NewGlobalMethodCall("Math", "pow", [value, right]);
        rhs.Loc = node.Loc;
        var result = Factory().NewAssignmentExpression(target, rhs);
        result.Loc = node.Loc;
        return result;
    }

    internal Node visitExponentiationExpression(BinaryExpression node)
    {
        var left = Visitor().VisitNode(node.Left);
        var right = Visitor().VisitNode(node.Right);
        var result = Factory().NewGlobalMethodCall("Math", "pow", [left, right]);
        result.Loc = node.Loc;
        return result;
    }
}

public static partial class EsTransformsUtil
{
    internal static Transformer newExponentiationTransformer(TransformOptions opts)
    {
        var tx = new exponentiationTransformer();
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/nullishcoalescing.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;

namespace TsSharp.Transformers.EsTransforms;

internal sealed class nullishCoalescingTransformer : Transformer
{
    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsNullishCoalescing) == 0)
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
            case Kind.QuestionQuestionToken:
                var left = Visitor().VisitNode(node.Left);
                var right = left;
                if (!TransformersUtil.IsSimpleCopiableExpression(left))
                {
                    right = Factory().NewTempVariable();
                    EmitContext().AddVariableDeclaration(right);
                    left = Factory().NewAssignmentExpression(right, left);
                }
                return Factory().NewConditionalExpression(
                    createNotNullCondition(EmitContext(), left, right, false),
                    Factory().NewToken(Kind.QuestionToken),
                    right,
                    Factory().NewToken(Kind.ColonToken),
                    Visitor().VisitNode(node.Right));
            default:
                return Visitor().VisitEachChild(node.AsNode());
        }
    }
}

public static partial class EsTransformsUtil
{
    internal static Transformer newNullishCoalescingTransformer(TransformOptions opts)
    {
        var tx = new nullishCoalescingTransformer();
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

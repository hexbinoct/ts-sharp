// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/optionalchain.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;
using Debug = TsSharp.Core.Debug;

namespace TsSharp.Transformers.EsTransforms;

internal sealed partial class optionalChainTransformer : Transformer
{
    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsOptionalChaining) == 0)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.CallExpression:
                return visitCallExpression(node.AsCallExpression(), false);
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                if ((node.Flags & NodeFlags.OptionalChain) != 0)
                {
                    return visitOptionalExpression(node, false, false);
                }
                return Visitor().VisitEachChild(node);
            case Kind.DeleteExpression:
                return visitDeleteExpression(node.AsDeleteExpression());
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal Node visitCallExpression(CallExpression node, bool captureThisArg)
    {
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            // If `node` is an optional chain, then it is the outermost chain of an optional expression.
            return visitOptionalExpression(node.AsNode(), captureThisArg, false);
        }
        if (AstUtil.IsParenthesizedExpression(node.Expression))
        {
            var unwrapped = AstUtil.SkipParentheses(node.Expression);
            if ((unwrapped.Flags & NodeFlags.OptionalChain) != 0)
            {
                // capture thisArg for calls of parenthesized optional chains like `(foo?.bar)()`
                var expression = visitParenthesizedExpression(node.Expression.AsParenthesizedExpression(), true, false);
                var args = Visitor().VisitNodes(node.Arguments);
                if (AstUtil.IsSyntheticReferenceExpression(expression))
                {
                    var res = Factory().NewFunctionCallCall(expression.AsSyntheticReferenceExpression().Expression, expression.AsSyntheticReferenceExpression().ThisArg, args.Nodes);
                    res.Loc = node.Loc;
                    EmitContext().SetOriginal(res, node.AsNode());
                    return res;
                }
                return Factory().UpdateCallExpression(node, expression, null /*questionDotToken*/, null /*typeArguments*/, args, node.Flags);
            }
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitParenthesizedExpression(ParenthesizedExpression node, bool captureThisArg, bool isDelete)
    {
        var expr = visitNonOptionalExpression(node.Expression, captureThisArg, isDelete);
        if (AstUtil.IsSyntheticReferenceExpression(expr))
        {
            // `(a.b)` -> { expression `((_a = a).b)`, thisArg: `_a` }
            // `(a[b])` -> { expression `((_a = a)[b])`, thisArg: `_a` }
            var synth = expr.AsSyntheticReferenceExpression();
            var res = Factory().NewSyntheticReferenceExpression(Factory().UpdateParenthesizedExpression(node, synth.Expression), synth.ThisArg);
            EmitContext().SetOriginal(res, node.AsNode());
            return res;
        }
        return Factory().UpdateParenthesizedExpression(node, expr);
    }

    internal Node visitPropertyOrElementAccessExpression(Node node, bool captureThisArg, bool isDelete)
    {
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            // If `node` is an optional chain, then it is the outermost chain of an optional expression.
            return visitOptionalExpression(node.AsNode(), captureThisArg, isDelete);
        }
        var expression = Visitor().VisitNode(node.Expression());
        Debug.Assert(expression == null || !AstUtil.IsSyntheticReferenceExpression(expression));

        Node thisArg = null;
        if (captureThisArg)
        {
            if (!TransformersUtil.IsSimpleCopiableExpression(expression))
            {
                thisArg = Factory().NewTempVariable();
                EmitContext().AddVariableDeclaration(thisArg);
                expression = Factory().NewAssignmentExpression(thisArg, expression);
            }
            else
            {
                thisArg = expression;
            }
        }

        if (node.Kind == Kind.PropertyAccessExpression)
        {
            var p = node.AsPropertyAccessExpression();
            expression = Factory().UpdatePropertyAccessExpression(p, expression, null /*questionDotToken*/, Visitor().VisitNode(p.Name()), p.Flags);
        }
        else
        {
            var p = node.AsElementAccessExpression();
            expression = Factory().UpdateElementAccessExpression(p, expression, null, Visitor().VisitNode(p.AsElementAccessExpression().ArgumentExpression), p.Flags);
        }

        if (thisArg != null)
        {
            var res = Factory().NewSyntheticReferenceExpression(expression, thisArg);
            EmitContext().SetOriginal(res, node.AsNode());
            return res;
        }
        return expression;
    }

    internal Node visitDeleteExpression(DeleteExpression node)
    {
        var unwrapped = AstUtil.SkipParentheses(node.Expression);
        if ((unwrapped.Flags & NodeFlags.OptionalChain) != 0)
        {
            return visitNonOptionalExpression(node.Expression, false, true);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitNonOptionalExpression(Node node, bool captureThisArg, bool isDelete)
    {
        switch (node.Kind)
        {
            case Kind.ParenthesizedExpression:
                return visitParenthesizedExpression(node.AsParenthesizedExpression(), captureThisArg, isDelete);
            case Kind.ElementAccessExpression:
            case Kind.PropertyAccessExpression:
                return visitPropertyOrElementAccessExpression(node, captureThisArg, isDelete);
            case Kind.CallExpression:
                return visitCallExpression(node.AsCallExpression(), captureThisArg);
            default:
                return Visitor().VisitNode(node.AsNode());
        }
    }
}

internal struct flattenResult
{
    internal Node expression;
    internal Node[] chain;

    internal flattenResult(Node expression, NodeSlice chain)
    {
        this.expression = expression;
        this.chain = chain;
    }
}

public static partial class EsTransformsUtil
{
    internal static bool isNonNullChain(Node node) =>
        AstUtil.IsNonNullExpression(node) && (node.Flags & NodeFlags.OptionalChain) != 0;

    internal static flattenResult flattenChain(Node chain)
    {
        Debug.Assert(!isNonNullChain(chain));
        var links = new List<Node> { chain };
        while (!AstUtil.IsTaggedTemplateExpression(chain) && chain.QuestionDotToken() == null)
        {
            chain = AstUtil.SkipPartiallyEmittedExpressions(chain.Expression());
            Debug.Assert(!isNonNullChain(chain));
            links.Insert(0, chain);
        }
        return new flattenResult(chain.Expression(), links.ToArray());
    }

    internal static bool isCallChain(Node node) =>
        AstUtil.IsCallExpression(node) && (node.Flags & NodeFlags.OptionalChain) != 0;
}

internal sealed partial class optionalChainTransformer
{
    internal Node visitOptionalExpression(Node node, bool captureThisArg, bool isDelete)
    {
        var r = flattenChain(node);
        var expression = r.expression;
        var chain = r.chain;
        var left = visitNonOptionalExpression(AstUtil.SkipPartiallyEmittedExpressions(expression), isCallChain(chain[0]), false);
        Node leftThisArg = null;
        var capturedLeft = left;
        if (AstUtil.IsSyntheticReferenceExpression(left))
        {
            leftThisArg = left.AsSyntheticReferenceExpression().ThisArg;
            capturedLeft = left.AsSyntheticReferenceExpression().Expression;
        }
        var leftExpression = Factory().RestoreOuterExpressions(expression, capturedLeft, OuterExpressionKinds.OEKPartiallyEmittedExpressions);
        if (!TransformersUtil.IsSimpleCopiableExpression(capturedLeft))
        {
            capturedLeft = Factory().NewTempVariable();
            EmitContext().AddVariableDeclaration(capturedLeft);
            leftExpression = Factory().NewAssignmentExpression(capturedLeft, leftExpression);
        }
        var rightExpression = capturedLeft;
        Node thisArg = null;

        for (var i = 0; i < chain.Length; i++)
        {
            var segment = chain[i];
            switch (segment.Kind)
            {
                case Kind.ElementAccessExpression:
                case Kind.PropertyAccessExpression:
                    if (i == chain.Length - 1 && captureThisArg)
                    {
                        if (!TransformersUtil.IsSimpleCopiableExpression(rightExpression))
                        {
                            thisArg = Factory().NewTempVariable();
                            EmitContext().AddVariableDeclaration(thisArg);
                            rightExpression = Factory().NewAssignmentExpression(thisArg, rightExpression);
                        }
                        else
                        {
                            thisArg = rightExpression;
                        }
                    }
                    if (segment.Kind == Kind.ElementAccessExpression)
                    {
                        rightExpression = Factory().NewElementAccessExpression(rightExpression, null, Visitor().VisitNode(segment.AsElementAccessExpression().ArgumentExpression), NodeFlags.None);
                    }
                    else
                    {
                        rightExpression = Factory().NewPropertyAccessExpression(rightExpression, null, Visitor().VisitNode(segment.AsPropertyAccessExpression().Name()), NodeFlags.None);
                    }
                    break;
                case Kind.CallExpression:
                    if (i == 0 && leftThisArg != null)
                    {
                        if (!EmitContext().HasAutoGenerateInfo(leftThisArg))
                        {
                            leftThisArg = leftThisArg.Clone(Factory());
                            EmitContext().AddEmitFlags(leftThisArg, EmitFlags.EFNoComments);
                        }
                        var callThisArg = leftThisArg;
                        if (leftThisArg.Kind == Kind.SuperKeyword)
                        {
                            callThisArg = Factory().NewThisExpression();
                        }
                        rightExpression = Factory().NewFunctionCallCall(rightExpression, callThisArg, Visitor().VisitNodes(segment.ArgumentList()).Nodes);
                    }
                    else
                    {
                        rightExpression = Factory().NewCallExpression(
                            rightExpression,
                            null,
                            null,
                            Visitor().VisitNodes(segment.ArgumentList()),
                            NodeFlags.None);
                    }
                    break;
            }
            EmitContext().SetOriginal(rightExpression, segment);
        }

        Node target;
        if (isDelete)
        {
            target = Factory().NewConditionalExpression(
                createNotNullCondition(EmitContext(), leftExpression, capturedLeft, true),
                Factory().NewToken(Kind.QuestionToken),
                Factory().NewTrueExpression(),
                Factory().NewToken(Kind.ColonToken),
                Factory().NewDeleteExpression(rightExpression));
        }
        else
        {
            target = Factory().NewConditionalExpression(
                createNotNullCondition(EmitContext(), leftExpression, capturedLeft, true),
                Factory().NewToken(Kind.QuestionToken),
                Factory().NewVoidZeroExpression(),
                Factory().NewToken(Kind.ColonToken),
                rightExpression);
        }
        target.Loc = node.Loc;
        if (thisArg != null)
        {
            target = Factory().NewSyntheticReferenceExpression(target, thisArg);
        }
        EmitContext().SetOriginal(target, node.AsNode());
        return target;
    }
}

public static partial class EsTransformsUtil
{
    internal static Transformer newOptionalChainTransformer(TransformOptions opts)
    {
        var tx = new optionalChainTransformer();
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

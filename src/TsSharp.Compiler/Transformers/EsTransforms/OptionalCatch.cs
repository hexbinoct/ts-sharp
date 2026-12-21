// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/optionalcatch.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;

namespace TsSharp.Transformers.EsTransforms;

internal sealed class optionalCatchTransformer : Transformer
{
    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsMissingCatchClauseVariable) == 0)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.CatchClause:
                return visitCatchClause(node.AsCatchClause());
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal Node visitCatchClause(CatchClause node)
    {
        if (node.VariableDeclaration == null)
        {
            return Factory().NewCatchClause(
                Factory().NewVariableDeclaration(Factory().NewTempVariable(), null, null, null),
                Visitor().Visit(node.Block));
        }
        return Visitor().VisitEachChild(node.AsNode());
    }
}

public static partial class EsTransformsUtil
{
    internal static Transformer newOptionalCatchTransformer(TransformOptions opts)
    {
        var tx = new optionalCatchTransformer();
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

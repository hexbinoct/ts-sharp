// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/usestrict.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Printing;
using TsSharp.Core;

namespace TsSharp.Transformers.EsTransforms;

public static partial class EsTransformsUtil
{
    public static Transformer NewUseStrictTransformer(TransformOptions opts)
    {
        var tx = new useStrictTransformer
        {
            compilerOptions = opts.CompilerOptions,
            getEmitModuleFormatOfFile = opts.GetEmitModuleFormatOfFile,
        };
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

internal sealed class useStrictTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal Func<HasFileName, ModuleKind> getEmitModuleFormatOfFile;

    internal Node visit(Node node)
    {
        if (node.Kind != Kind.SourceFile)
        {
            return node;
        }
        return visitSourceFile(node.AsSourceFile());
    }

    internal Node visitSourceFile(SourceFile node)
    {
        if (node.ScriptKind == ScriptKind.JSON)
        {
            return node.AsNode();
        }

        var isExternalModule = AstUtil.IsExternalModule(node);
        var moduleKind = compilerOptions.GetEmitModuleKind();
        var format = getEmitModuleFormatOfFile(node);

        // ESM is always strict. If the file is ESM, and CJS emit
        // has not been requested, then skip adding "use strict".
        if (isExternalModule && moduleKind >= ModuleKind.ES2015 &&
            (moduleKind == ModuleKind.Preserve || format >= ModuleKind.ES2015))
        {
            return node.AsNode();
        }

        var statements = Factory().EnsureUseStrict(node.Statements.Nodes);
        var statementList = Factory().NewNodeList(statements);
        statementList.Loc = node.Statements.Loc;
        return Factory().UpdateSourceFile(node, statementList, node.EndOfFileToken).AsSourceFile().AsNode();
    }
}

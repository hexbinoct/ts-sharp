// Ported from TypeScript v7.1.2: tsc/internal/transformers/moduletransforms/impliedmodule.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;

namespace TsSharp.Transformers.ModuleTransforms;

public sealed partial class ImpliedModuleTransformer : Transformer
{
    internal TransformOptions opts;
    internal ReferenceResolver resolver;
    internal Func<HasFileName, ModuleKind> getEmitModuleFormatOfFile;
    internal Transformer cjsTransformer;
    internal Transformer esmTransformer;
}

public static partial class ModuleTransformsUtil
{
    public static Transformer NewImpliedModuleTransformer(TransformOptions opts)
    {
        var tx = new ImpliedModuleTransformer { opts = opts, resolver = opts.Resolver, getEmitModuleFormatOfFile = opts.GetEmitModuleFormatOfFile };
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

public sealed partial class ImpliedModuleTransformer
{
    internal Node visit(Node node)
    {
        switch (node.Kind)
        {
            case Kind.SourceFile:
                node = visitSourceFile(node.AsSourceFile());
                break;
        }
        return node;
    }

    internal Node visitSourceFile(SourceFile node)
    {
        if (node.IsDeclarationFile)
        {
            return node.AsNode();
        }

        var format = getEmitModuleFormatOfFile(node);

        Transformer transformer;
        if (format >= ModuleKind.ES2015)
        {
            if (esmTransformer == null)
            {
                esmTransformer = ModuleTransformsUtil.NewESModuleTransformer(opts);
            }
            transformer = esmTransformer;
        }
        else
        {
            if (cjsTransformer == null)
            {
                cjsTransformer = ModuleTransformsUtil.NewCommonJSModuleTransformer(opts);
            }
            transformer = cjsTransformer;
        }

        return transformer.TransformSourceFile(node).AsNode();
    }
}

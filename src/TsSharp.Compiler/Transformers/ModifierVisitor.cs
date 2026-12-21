// Ported from TypeScript v7.1.2: tsc/internal/transformers/modifiervisitor.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Printing;

namespace TsSharp.Transformers;

internal sealed class modifierVisitor : Transformer
{
    internal ModifierFlags AllowedModifiers;

    internal Node visit(Node node)
    {
        var flags = AstUtil.ModifierToFlag(node.Kind);
        if (flags != ModifierFlags.None && (flags & AllowedModifiers) == 0)
        {
            return null;
        }
        return node;
    }
}

public static partial class TransformersUtil
{
    public static ModifierList ExtractModifiers(EmitContext emitContext, ModifierList modifiers, ModifierFlags allowed)
    {
        if (modifiers == null)
        {
            return null;
        }
        var tx = new modifierVisitor { AllowedModifiers = allowed };
        tx.NewTransformer(tx.visit, emitContext);
        return tx.visitor.VisitModifiers(modifiers);
    }
}

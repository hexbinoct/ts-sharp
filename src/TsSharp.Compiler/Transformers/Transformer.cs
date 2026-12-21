// Ported from TypeScript v7.1.2: tsc/internal/transformers/transformer.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go embeds `Transformer` by value into each concrete transformer struct (`type TypeEraserTransformer struct {
// transformers.Transformer; ... }`) and `NewTransformer` returns a pointer to that embedded struct. In C# the concrete
// transformers derive from this class and `NewTransformer` returns `this`; `&tx.Transformer` is `tx` itself.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Printing;

namespace TsSharp.Transformers;

public class Transformer
{
    internal EmitContext emitContext;
    internal NodeFactory factory;
    internal NodeVisitor visitor;

    public Transformer NewTransformer(Func<Node, Node> visit, EmitContext emitContext)
    {
        if (this.emitContext != null)
        {
            throw new InvalidOperationException("Transformer already initialized");
        }
        if (emitContext == null)
        {
            emitContext = PrinterUtil.NewEmitContext();
        }
        this.emitContext = emitContext;
        factory = emitContext.Factory;
        visitor = emitContext.NewNodeVisitor(visit);
        return this;
    }

    public EmitContext EmitContext() => emitContext;

    public NodeVisitor Visitor() => visitor;

    public NodeFactory Factory() => factory;

    public SourceFile TransformSourceFile(SourceFile file) => visitor.VisitSourceFile(file);
}

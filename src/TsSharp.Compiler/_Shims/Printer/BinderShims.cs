// SHIM (printer lane): binder.ReferenceResolver interface (tsc/internal/binder/referenceresolver.go), needed by
// printer/emitresolver.go. Owner: the binder lane — delete when binder/referenceresolver.go is ported.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;

namespace TsSharp.Binding;

public interface ReferenceResolver
{
    Node GetReferencedExportContainer(Node node, bool prefixLocals);
    Node GetReferencedImportDeclaration(Node node);
    Node GetReferencedValueDeclaration(Node node);
    Node[] GetReferencedValueDeclarations(Node node);
    string GetElementAccessExpressionName(ElementAccessExpression expression);
    Node GetReferencedMemberValueDeclaration(Node node);
}

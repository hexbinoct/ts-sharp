// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (method expressions `(*Printer).emitX` passed to
// emitList / emitListRange).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    // PERF: Go passes method expressions such as `(*Printer).emitStatement`, which never allocate. A C# method group
    // converted to a delegate allocates on every conversion, so each one is cached once in a static field.
    internal static readonly Action<Printer, Node> s_emitArgument = static (p, node) => p.emitArgument(node);
    internal static readonly Action<Printer, Node> s_emitArrayLiteralExpressionElement = static (p, node) => p.emitArrayLiteralExpressionElement(node);
    internal static readonly Action<Printer, Node> s_emitBindingElementNode = static (p, node) => p.emitBindingElementNode(node);
    internal static readonly Action<Printer, Node> s_emitCaseOrDefaultClauseNode = static (p, node) => p.emitCaseOrDefaultClauseNode(node);
    internal static readonly Action<Printer, Node> s_emitClassElement = static (p, node) => p.emitClassElement(node);
    internal static readonly Action<Printer, Node> s_emitDisplayTypeArgument = static (p, node) => p.emitDisplayTypeArgument(node);
    internal static readonly Action<Printer, Node> s_emitEnumMemberNode = static (p, node) => p.emitEnumMemberNode(node);
    internal static readonly Action<Printer, Node> s_emitExportSpecifierNode = static (p, node) => p.emitExportSpecifierNode(node);
    internal static readonly Action<Printer, Node> s_emitHeritageClauseElement = static (p, node) => p.emitHeritageClauseElement(node);
    internal static readonly Action<Printer, Node> s_emitHeritageClauseNode = static (p, node) => p.emitHeritageClauseNode(node);
    internal static readonly Action<Printer, Node> s_emitImportAttributeNode = static (p, node) => p.emitImportAttributeNode(node);
    internal static readonly Action<Printer, Node> s_emitImportSpecifierNode = static (p, node) => p.emitImportSpecifierNode(node);
    internal static readonly Action<Printer, Node> s_emitIntersectionTypeConstituent = static (p, node) => p.emitIntersectionTypeConstituent(node);
    internal static readonly Action<Printer, Node> s_emitJsxAttributeLike = static (p, node) => p.emitJsxAttributeLike(node);
    internal static readonly Action<Printer, Node> s_emitJsxChild = static (p, node) => p.emitJsxChild(node);
    internal static readonly Action<Printer, Node> s_emitKeywordNode = static (p, node) => p.emitKeywordNode(node);
    internal static readonly Action<Printer, Node> s_emitModifierLike = static (p, node) => p.emitModifierLike(node);
    internal static readonly Action<Printer, Node> s_emitObjectLiteralElement = static (p, node) => p.emitObjectLiteralElement(node);
    internal static readonly Action<Printer, Node> s_emitParameterDeclarationNode = static (p, node) => p.emitParameterDeclarationNode(node);
    internal static readonly Action<Printer, Node> s_emitStatement = static (p, node) => p.emitStatement(node);
    internal static readonly Action<Printer, Node> s_emitTemplateSpanNode = static (p, node) => p.emitTemplateSpanNode(node);
    internal static readonly Action<Printer, Node> s_emitTemplateTypeSpanNode = static (p, node) => p.emitTemplateTypeSpanNode(node);
    internal static readonly Action<Printer, Node> s_emitTupleElementType = static (p, node) => p.emitTupleElementType(node);
    internal static readonly Action<Printer, Node> s_emitTypeArgument = static (p, node) => p.emitTypeArgument(node);
    internal static readonly Action<Printer, Node> s_emitTypeElement = static (p, node) => p.emitTypeElement(node);
    internal static readonly Action<Printer, Node> s_emitTypeParameterDeclarationNode = static (p, node) => p.emitTypeParameterDeclarationNode(node);
    internal static readonly Action<Printer, Node> s_emitUnionTypeConstituent = static (p, node) => p.emitUnionTypeConstituent(node);
    internal static readonly Action<Printer, Node> s_emitVariableDeclarationNode = static (p, node) => p.emitVariableDeclarationNode(node);
}

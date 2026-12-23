// Ported from TypeScript v7.1.2: tsc/internal/ls/findallreferences.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.LanguageServices;

/// <summary>The file that a reference comment, or a module specifier, refers to.</summary>
internal sealed class refInfo
{
    public SourceFile file;
    public RootedFilePath fileName;
    public FileReference? reference;
    public bool unverified;
}

public static partial class LanguageServiceUtil
{
    /// <summary>The declaration or statement that an editor shows around a reference to <paramref name="node"/>.</summary>
    internal static Node getContextNode(Node node)
    {
        switch (node?.Kind)
        {
            case null:
                return null;

            case Kind.VariableDeclaration:
                if (!IsVariableDeclarationList(node.Parent) || node.Parent.AsVariableDeclarationList().Declarations.Nodes.Length != 1)
                {
                    return node;
                }
                if (IsVariableStatement(node.Parent.Parent))
                {
                    return node.Parent.Parent;
                }
                if (IsForInOrOfStatement(node.Parent.Parent))
                {
                    return getContextNode(node.Parent.Parent);
                }
                return node.Parent;

            case Kind.BindingElement:
                return getContextNode(node.Parent.Parent);

            case Kind.ImportSpecifier:
                return node.Parent.Parent.Parent;

            case Kind.ExportSpecifier:
            case Kind.NamespaceImport:
                return node.Parent.Parent;

            case Kind.ImportClause:
            case Kind.NamespaceExport:
                return node.Parent;

            case Kind.BinaryExpression:
                return node.Parent.Kind == Kind.ExpressionStatement ? node.Parent : node;

            case Kind.ForOfStatement:
            case Kind.ForInStatement:
                // !!! not implemented
                return null;

            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
                return IsArrayLiteralOrObjectLiteralDestructuringPattern(node.Parent)
                    ? getContextNode(FindAncestor(node.Parent, static node => node.Kind == Kind.BinaryExpression || IsForInOrOfStatement(node)))
                    : node;

            case Kind.SwitchStatement:
                // !!! not implemented
                return null;

            default:
                return node;
        }
    }

    internal static TextRange getRangeOfNode(Node node, SourceFile sourceFile, Node endNode)
    {
        sourceFile ??= GetSourceFileOfNode(node);
        int start = ScannerUtil.GetTokenPosOfNode(node, sourceFile, false /*includeJsDoc*/);
        int end = (endNode ?? node).End();
        if (IsStringLiteralLike(node) && end - start > 2)
        {
            if (endNode != null)
            {
                throw new InvalidOperationException("endNode is not nil for stringLiteralLike");
            }
            start += 1;
            end -= 1;
        }
        if (endNode != null && endNode.Kind == Kind.CaseBlock)
        {
            end = endNode.Pos();
        }
        return new TextRange(start, end);
    }

    internal static (SourceFile file, int startPos) getFileAndStartPosFromDeclaration(Node declaration)
    {
        var file = GetSourceFileOfNode(declaration);
        var name = GetNameOfDeclaration(declaration) ?? declaration;
        return (file, getRangeOfNode(name, file, null /*endNode*/).Pos);
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/asi.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Scanning;

namespace TsSharp.LanguageServices.LsUtil;

public static partial class LsUtilities
{
    public static bool PositionIsASICandidate(int pos, Node context, SourceFile file)
    {
        // Go: ast.FindAncestorOrQuit with a closure over pos.
        var ancestor = context;
        while (ancestor != null && ancestor.End() == pos)
        {
            if (SyntaxMayBeASICandidate(ancestor.Kind))
            {
                return NodeIsASICandidate(ancestor, file);
            }
            ancestor = ancestor.Parent;
        }
        return false;
    }

    public static bool SyntaxMayBeASICandidate(Kind kind) =>
        SyntaxRequiresTrailingCommaOrSemicolonOrASI(kind) ||
        SyntaxRequiresTrailingFunctionBlockOrSemicolonOrASI(kind) ||
        SyntaxRequiresTrailingModuleBlockOrSemicolonOrASI(kind) ||
        SyntaxRequiresTrailingSemicolonOrASI(kind);

    public static bool SyntaxRequiresTrailingCommaOrSemicolonOrASI(Kind kind) =>
        kind is Kind.CallSignature
            or Kind.ConstructSignature
            or Kind.IndexSignature
            or Kind.PropertySignature
            or Kind.MethodSignature;

    public static bool SyntaxRequiresTrailingFunctionBlockOrSemicolonOrASI(Kind kind) =>
        kind is Kind.FunctionDeclaration
            or Kind.Constructor
            or Kind.MethodDeclaration
            or Kind.GetAccessor
            or Kind.SetAccessor;

    public static bool SyntaxRequiresTrailingModuleBlockOrSemicolonOrASI(Kind kind) => kind == Kind.ModuleDeclaration;

    public static bool SyntaxRequiresTrailingSemicolonOrASI(Kind kind) =>
        kind is Kind.VariableStatement
            or Kind.ExpressionStatement
            or Kind.DoStatement
            or Kind.ContinueStatement
            or Kind.BreakStatement
            or Kind.ReturnStatement
            or Kind.ThrowStatement
            or Kind.DebuggerStatement
            or Kind.PropertyDeclaration
            or Kind.TypeAliasDeclaration
            or Kind.ImportDeclaration
            or Kind.ImportEqualsDeclaration
            or Kind.ExportDeclaration
            or Kind.NamespaceExportDeclaration
            or Kind.ExportAssignment;

    public static bool NodeIsASICandidate(Node node, SourceFile file)
    {
        var lastToken = GetLastToken(node, file);
        if (lastToken != null && lastToken.Kind == Kind.SemicolonToken)
        {
            return false;
        }

        if (SyntaxRequiresTrailingCommaOrSemicolonOrASI(node.Kind))
        {
            if (lastToken != null && lastToken.Kind == Kind.CommaToken)
            {
                return false;
            }
        }
        else if (SyntaxRequiresTrailingModuleBlockOrSemicolonOrASI(node.Kind))
        {
            var lastChild = GetLastChild(node, file);
            if (lastChild != null && AstUtil.IsModuleBlock(lastChild))
            {
                return false;
            }
        }
        else if (SyntaxRequiresTrailingFunctionBlockOrSemicolonOrASI(node.Kind))
        {
            var lastChild = GetLastChild(node, file);
            if (lastChild != null && AstUtil.IsFunctionBlock(lastChild))
            {
                return false;
            }
        }
        else if (!SyntaxRequiresTrailingSemicolonOrASI(node.Kind))
        {
            return false;
        }

        // See comment in parser's `parseDoStatement`
        if (node.Kind == Kind.DoStatement)
        {
            return true;
        }

        var topNode = AstUtil.FindAncestor(node, static ancestor => ancestor.Parent == null);
        var nextToken = AstNavUtil.FindNextToken(node, topNode, file);
        if (nextToken == null || nextToken.Kind == Kind.CloseBraceToken)
        {
            return true;
        }

        var startLine = ScannerUtil.GetECMALineOfPosition(file, node.End());
        var endLine = ScannerUtil.GetECMALineOfPosition(file, AstNavUtil.GetStartOfNode(nextToken, file, false /*includeJSDoc*/));
        return startLine != endLine;
    }
}

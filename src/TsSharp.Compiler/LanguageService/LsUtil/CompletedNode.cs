// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/completednode.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Scanning;

namespace TsSharp.LanguageServices.LsUtil;

public static partial class LsUtilities
{
    /// <summary>
    /// PositionBelongsToNode returns true if the position belongs to the node.
    /// Assumes `candidate.Pos() &lt;= position` holds.
    /// </summary>
    public static bool PositionBelongsToNode(Node candidate, int position, SourceFile file)
    {
        if (candidate.Pos() > position)
        {
            throw new InvalidOperationException("Expected candidate.pos <= position");
        }
        return position < candidate.End() || !IsCompletedNode(candidate, file);
    }

    public static bool IsCompletedNode(Node n, SourceFile sourceFile)
    {
        if (n == null || AstUtil.NodeIsMissing(n))
        {
            return false;
        }

        switch (n.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.EnumDeclaration:
            case Kind.ObjectLiteralExpression:
            case Kind.ObjectBindingPattern:
            case Kind.TypeLiteral:
            case Kind.Block:
            case Kind.ModuleBlock:
            case Kind.CaseBlock:
            case Kind.NamedImports:
            case Kind.NamedExports:
                return nodeEndsWith(n, Kind.CloseBraceToken, sourceFile);

            case Kind.CatchClause:
                return IsCompletedNode(n.AsCatchClause().Block, sourceFile);

            case Kind.NewExpression:
                if (n.ArgumentList() == null)
                {
                    return true;
                }
                goto case Kind.CallExpression;

            case Kind.CallExpression:
            case Kind.ParenthesizedExpression:
            case Kind.ParenthesizedType:
                return nodeEndsWith(n, Kind.CloseParenToken, sourceFile);

            case Kind.FunctionType:
            case Kind.ConstructorType:
                return IsCompletedNode(n.Type(), sourceFile);

            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.ConstructSignature:
            case Kind.CallSignature:
            case Kind.ArrowFunction:
                if (n.Body() != null)
                {
                    return IsCompletedNode(n.Body(), sourceFile);
                }
                if (n.Type() != null)
                {
                    return IsCompletedNode(n.Type(), sourceFile);
                }
                // Even though type parameters can be unclosed, we can get away with
                // having at least a closing paren.
                return hasChildOfKind(n, Kind.CloseParenToken, sourceFile);

            case Kind.ModuleDeclaration:
                return n.Body() != null && IsCompletedNode(n.Body(), sourceFile);

            case Kind.IfStatement:
                if (n.AsIfStatement().ElseStatement != null)
                {
                    return IsCompletedNode(n.AsIfStatement().ElseStatement, sourceFile);
                }
                return IsCompletedNode(n.AsIfStatement().ThenStatement, sourceFile);

            case Kind.ExpressionStatement:
                return IsCompletedNode(n.Expression(), sourceFile) ||
                    hasChildOfKind(n, Kind.SemicolonToken, sourceFile);

            case Kind.ArrayLiteralExpression:
            case Kind.ArrayBindingPattern:
            case Kind.ElementAccessExpression:
            case Kind.ComputedPropertyName:
            case Kind.TupleType:
                return nodeEndsWith(n, Kind.CloseBracketToken, sourceFile);

            case Kind.IndexSignature:
                if (n.AsIndexSignatureDeclaration().Type != null)
                {
                    return IsCompletedNode(n.AsIndexSignatureDeclaration().Type, sourceFile);
                }
                return hasChildOfKind(n, Kind.CloseBracketToken, sourceFile);

            case Kind.CaseClause:
            case Kind.DefaultClause:
                // there is no such thing as terminator token for CaseClause/DefaultClause so for simplicity always consider them non-completed
                return false;

            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.WhileStatement:
                return IsCompletedNode(n.Statement(), sourceFile);
            case Kind.DoStatement:
                // rough approximation: if DoStatement has While keyword - then if node is completed is checking the presence of ')';
                if (hasChildOfKind(n, Kind.WhileKeyword, sourceFile))
                {
                    return nodeEndsWith(n, Kind.CloseParenToken, sourceFile);
                }
                return IsCompletedNode(n.Statement(), sourceFile);

            case Kind.TypeQuery:
                return IsCompletedNode(n.AsTypeQueryNode().ExprName, sourceFile);

            case Kind.TypeOfExpression:
            case Kind.DeleteExpression:
            case Kind.VoidExpression:
            case Kind.YieldExpression:
            case Kind.SpreadElement:
                return IsCompletedNode(n.Expression(), sourceFile);

            case Kind.TaggedTemplateExpression:
                return IsCompletedNode(n.AsTaggedTemplateExpression().Template, sourceFile);

            case Kind.TemplateExpression:
            {
                var spans = n.AsTemplateExpression().TemplateSpans;
                if (spans == null)
                {
                    return false;
                }
                return IsCompletedNode(spans.Nodes.Length > 0 ? spans.Nodes[^1] : null, sourceFile);
            }

            case Kind.TemplateSpan:
                return AstUtil.NodeIsPresent(n.AsTemplateSpan().Literal);

            case Kind.ExportDeclaration:
            case Kind.ImportDeclaration:
                return AstUtil.NodeIsPresent(n.ModuleSpecifier());

            case Kind.PrefixUnaryExpression:
                return IsCompletedNode(n.AsPrefixUnaryExpression().Operand, sourceFile);

            case Kind.BinaryExpression:
                return IsCompletedNode(n.AsBinaryExpression().Right, sourceFile);

            case Kind.ConditionalExpression:
                return IsCompletedNode(n.AsConditionalExpression().WhenFalse, sourceFile);

            default:
                return true;
        }
    }

    /// <summary>
    /// Checks if node ends with 'expectedLastToken'.
    /// If child at position 'length - 1' is 'SemicolonToken' it is skipped and 'expectedLastToken' is compared with
    /// child at position 'length - 2'.
    /// </summary>
    internal static bool nodeEndsWith(Node n, Kind expectedLastToken, SourceFile sourceFile)
    {
        // Go collects the last child and the tokens after it in a slice; only the kinds of the last two are read.
        var lastChildNode = GetLastVisitedChild(n, sourceFile);
        var last = Kind.Unknown;
        var count = 0;
        var tokenStartPos = n.Pos();
        if (lastChildNode != null)
        {
            last = lastChildNode.Kind;
            count = 1;
            tokenStartPos = lastChildNode.End();
        }
        var beforeLast = Kind.Unknown;
        var scanner = ScannerUtil.GetScannerForSourceFile(sourceFile, tokenStartPos);
        for (var startPos = tokenStartPos; startPos < n.End();)
        {
            beforeLast = last;
            last = scanner.Token();
            count++;
            startPos = scanner.TokenEnd();
            scanner.Scan();
        }
        if (count == 0)
        {
            return false;
        }
        if (last == expectedLastToken)
        {
            return true;
        }
        return last == Kind.SemicolonToken && count > 1 && beforeLast == expectedLastToken;
    }

    internal static bool hasChildOfKind(Node containingNode, Kind kind, SourceFile sourceFile) =>
        AstNavUtil.FindChildOfKind(containingNode, kind, sourceFile) != null;
}

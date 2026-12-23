// Ported from TypeScript v7.1.2: tsc/internal/format/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.Scanning;

namespace TsSharp.Formatting;

public static partial class FormatUtil
{
    internal static bool rangeIsOnOneLine(TextRange node, SourceFile file)
    {
        // Go looks up the lines of both ends. One lookup is enough: End is on the line of Pos if it is before the next line.
        var lineStarts = ScannerUtil.GetECMALineStarts(file);
        var line = ScannerUtil.ComputeLineOfPosition(lineStarts, node.Pos);
        return node.End >= lineStarts[line] && (line + 1 == lineStarts.Length || node.End < lineStarts[line + 1]);
    }

    internal static Kind getOpenTokenForList(Node node, NodeList list)
    {
        switch (node.Kind)
        {
            case Kind.Constructor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.ArrowFunction:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                if (node.TypeParameterList() == list)
                {
                    return Kind.LessThanToken;
                }
                else if (node.ParameterList() == list)
                {
                    return Kind.OpenParenToken;
                }
                break;
            case Kind.CallExpression:
            case Kind.NewExpression:
                if (node.TypeArgumentList() == list)
                {
                    return Kind.LessThanToken;
                }
                else if (node.ArgumentList() == list)
                {
                    return Kind.OpenParenToken;
                }
                break;
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
                if (node.TypeParameterList() == list)
                {
                    return Kind.LessThanToken;
                }
                break;
            case Kind.TypeReference:
            case Kind.TaggedTemplateExpression:
            case Kind.TypeQuery:
            case Kind.ExpressionWithTypeArguments:
            case Kind.ImportType:
                if (node.TypeArgumentList() == list)
                {
                    return Kind.LessThanToken;
                }
                break;
            case Kind.TypeLiteral:
                return Kind.OpenBraceToken;
        }

        return Kind.Unknown;
    }

    internal static Kind getCloseTokenForOpenToken(Kind kind)
    {
        // TODO: matches strada - seems like it could handle more pairs of braces, though? [] notably missing
        switch (kind)
        {
            case Kind.OpenParenToken:
                return Kind.CloseParenToken;
            case Kind.LessThanToken:
                return Kind.GreaterThanToken;
            case Kind.OpenBraceToken:
                return Kind.CloseBraceToken;
        }
        return Kind.Unknown;
    }

    public static int GetLineStartPositionForPosition(int position, SourceFile sourceFile)
    {
        var lineStarts = ScannerUtil.GetECMALineStarts(sourceFile);
        return lineStarts[ScannerUtil.ComputeLineOfPosition(lineStarts, position)];
    }

    /// <summary>
    /// Validating `expectedTokenKind` ensures the token was typed in the context we expect (eg: not a comment).
    /// </summary>
    /// <param name="end">The position right after the token.</param>
    /// <param name="expectedTokenKind">The kind of the last token constituting the desired parent node.</param>
    /// <param name="sourceFile">The file.</param>
    internal static Node findImmediatelyPrecedingTokenOfKind(int end, Kind expectedTokenKind, SourceFile sourceFile)
    {
        var precedingToken = AstNavUtil.FindPrecedingToken(sourceFile, end);
        if (precedingToken == null || precedingToken.Kind != expectedTokenKind || precedingToken.End() != end)
        {
            return null;
        }
        return precedingToken;
    }

    /// <summary>
    /// Finds the highest node enclosing `node` at the same list level as `node`
    /// and whose end does not exceed `node.end`.
    ///
    /// Consider typing the following
    /// ```
    /// let x = 1;
    /// while (true) {
    /// }
    /// ```
    /// Upon typing the closing curly, we want to format the entire `while`-statement, but not the preceding
    /// variable declaration.
    /// </summary>
    internal static Node findOutermostNodeWithinListLevel(Node node)
    {
        var current = node;
        while (current != null &&
            current.Parent != null &&
            current.Parent.End() == node.End() &&
            !isListElement(current.Parent, current))
        {
            current = current.Parent;
        }

        return current;
    }

    // Returns true if node is a element in some list in parent
    // i.e. parent is class declaration with the list of members and node is one of members.
    internal static bool isListElement(Node parent, Node node)
    {
        switch (parent.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
                return node.Loc.ContainedBy(parent.MemberList().Loc);
            case Kind.ModuleDeclaration:
                var body = parent.Body();
                return body != null && body.Kind == Kind.ModuleBlock && node.Loc.ContainedBy(body.StatementList().Loc);
            case Kind.SourceFile:
            case Kind.Block:
            case Kind.ModuleBlock:
                return node.Loc.ContainedBy(parent.StatementList().Loc);
            case Kind.CatchClause:
                return node.Loc.ContainedBy(parent.AsCatchClause().Block.StatementList().Loc);
        }

        return false;
    }

    internal static bool isMemberListElement(Node parent, Node node)
    {
        switch (parent.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.EnumDeclaration:
            case Kind.TypeLiteral:
            case Kind.MappedType:
                return node.Loc.ContainedBy(parent.MemberList().Loc);
        }
        return false;
    }
}

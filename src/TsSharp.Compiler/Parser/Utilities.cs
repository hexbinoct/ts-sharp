// Ported from TypeScript v7.1.2: tsc/internal/parser/utilities.go, types.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;

namespace TsSharp.Parsing;

/// <summary>Go: <c>type ParseFlags uint32</c> (types.go).</summary>
[Flags]
public enum ParseFlags : uint
{
    None = 0,
    Yield = 1 << 0,
    Await = 1 << 1,
    Type = 1 << 2,
    IgnoreMissingOpenBrace = 1 << 4,
    JSDoc = 1 << 5,
}

public static partial class ParserUtil
{
    internal static LanguageVariant getLanguageVariant(ScriptKind scriptKind)
    {
        switch (scriptKind)
        {
            case ScriptKind.TSX:
            case ScriptKind.JSX:
            case ScriptKind.JS:
            case ScriptKind.JSON:
                // .tsx and .jsx files are treated as jsx language variant.
                return LanguageVariant.JSX;
        }
        return LanguageVariant.Standard;
    }

    internal static bool tokenIsIdentifierOrKeyword(Kind token) => token >= Kind.Identifier;

    internal static bool tokenIsIdentifierOrKeywordOrGreaterThan(Kind token) => token == Kind.GreaterThanToken || tokenIsIdentifierOrKeyword(token);

    public static List<CommentRange> GetJSDocCommentRanges(NodeFactory f, List<CommentRange> commentRanges, Node node, string text)
    {
        commentRanges ??= new List<CommentRange>();
        switch (node.Kind)
        {
            case Kind.Parameter:
            case Kind.TypeParameter:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.ParenthesizedExpression:
            case Kind.VariableDeclaration:
            case Kind.ExportSpecifier:
                foreach (var commentRange in ScannerUtil.GetTrailingCommentRanges(f, text, node.Pos()))
                {
                    commentRanges.Add(commentRange);
                }
                foreach (var commentRange in ScannerUtil.GetLeadingCommentRanges(f, text, node.Pos()))
                {
                    commentRanges.Add(commentRange);
                }
                break;
            default:
                foreach (var commentRange in ScannerUtil.GetLeadingCommentRanges(f, text, node.Pos()))
                {
                    commentRanges.Add(commentRange);
                }
                break;
        }
        // Keep if the comment starts with '/**' but not if it is '/**/'
        // Go: slices.DeleteFunc (in place, order preserved).
        var nodeEnd = node.End();
        commentRanges.RemoveAll(comment =>
        {
            var commentStart = comment.Pos();
            var commentLen = comment.End() - commentStart;
            return comment.End() > nodeEnd || commentLen < 4 || text[commentStart + 1] != '*' || text[commentStart + 2] != '*' || text[commentStart + 3] == '/';
        });
        return commentRanges;
    }

    internal static bool isKeywordOrPunctuation(Kind token) => AstUtil.IsKeywordKind(token) || AstUtil.IsPunctuationKind(token);

    internal static bool isJSDocLikeText(ReadOnlySpan<char> text) => text.Length >= 4 && text[1] == '*' && text[2] == '*' && text[3] != '/';
}

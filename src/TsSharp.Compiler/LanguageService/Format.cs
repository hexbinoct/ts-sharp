// Ported from TypeScript v7.1.2: tsc/internal/ls/format.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Only what utilities.go uses. The rest is lane M8 L4's.
#nullable disable
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Scanning;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// Unlike the TS implementation, this function *will not* compute default values for
    /// `precedingToken` and `tokenAtPosition`.
    /// It is the caller's responsibility to call `astnav.GetTokenAtPosition` to compute a default `tokenAtPosition`,
    /// or `astnav.FindPrecedingToken` to compute a default `precedingToken`.
    /// </summary>
    internal static CommentRange? getRangeOfEnclosingComment(SourceFile file, int position, Node precedingToken, Node tokenAtPosition)
    {
        for (var n = tokenAtPosition; n != null; n = n.Parent)
        {
            if (n.IsJSDoc())
            {
                tokenAtPosition = n.Parent;
                break;
            }
        }
        int tokenStart = AstNavUtil.GetStartOfNode(tokenAtPosition, file, false /*includeJSDoc*/);
        if (tokenStart <= position && position < tokenAtPosition.End())
        {
            return null;
        }

        // Between two consecutive tokens, all comments are either trailing on the former
        // or leading on the latter (and none are in both lists).
        if (precedingToken != null)
        {
            foreach (var commentRange in ScannerUtil.GetTrailingCommentRanges(null, file.Text(), precedingToken.End()))
            {
                if (isInCommentRange(commentRange, position, file))
                {
                    return commentRange;
                }
            }
        }
        foreach (var commentRange in getLeadingCommentRangesOfNode(tokenAtPosition, file))
        {
            if (isInCommentRange(commentRange, position, file))
            {
                return commentRange;
            }
        }
        return null;
    }

    // The end marker of a single-line comment does not include the newline character.
    // In the following case where the cursor is at `^`, we are inside a comment:
    //
    //    // asdf   ^\n
    //
    // But for closed multi-line comments, we don't want to be inside the comment in the following case:
    //
    //    /* asdf */^
    //
    // Internally, we represent the end of the comment prior to the newline and at the '/', respectively.
    //
    // However, unterminated multi-line comments lack a `/`, end at the end of the file, and *do* contain their end.
    //
    private static bool isInCommentRange(in CommentRange commentRange, int position, SourceFile file) =>
        commentRange.TextRange.ContainsExclusive(position) ||
        position == commentRange.End() &&
            (commentRange.Kind == Kind.SingleLineCommentTrivia || position == file.Text().Length);
}

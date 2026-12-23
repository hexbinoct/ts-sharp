// Ported from TypeScript v7.1.2: tsc/internal/ls/folding.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    public (FoldingRangeResponse, Exception) ProvideFoldingRange(Context ctx, DocumentUri documentURI)
    {
        var (_, sourceFile) = getProgramAndFile(documentURI);
        var res = new List<FoldingRange>();
        foreach (var projection in (ReadOnlySpan<SourceFile>)[sourceFile, .. sourceFile.SupplementalSourceFiles() ?? []])
        {
            int start = res.Count;
            var collector = new foldingRangeCollector(this, ctx, projection, res);
            collector.addNodeOutliningSpans();
            collector.addRegionOutliningSpans();
            if (LsProtoUtil.GetClientCapabilities(ctx).TextDocument.FoldingRange.LineFoldingOnly)
            {
                for (int i = start; i < res.Count; i++)
                {
                    adjustFoldingEnd(res[i], projection);
                }
            }
        }
        GoSort.SortStableFunc(res, static (a, b) =>
        {
            int c = a.StartLine.CompareTo(b.StartLine);
            if (c != 0) return c;
            c = a.StartCharacter.Value.CompareTo(b.StartCharacter.Value);
            if (c != 0) return c;
            c = a.EndLine.CompareTo(b.EndLine);
            return c != 0 ? c : a.EndCharacter.Value.CompareTo(b.EndCharacter.Value);
        });
        var seen = new HashSet<(uint, uint?, uint, uint?, FoldingRangeKind?, string)>();
        res.RemoveAll(r => !seen.Add((r.StartLine, r.StartCharacter, r.EndLine, r.EndCharacter, r.Kind, r.CollapsedText)));
        return (res.ToArray(), null);
    }

    /// <summary>
    /// adjustFoldingEnd adjusts the end line of folding ranges when the client signals lineFoldingOnly.
    /// This mirrors the behavior of VS Code's built-in TypeScript extension (workaround for vscode#47240).
    /// When lineFoldingOnly is true, we hide lines from startLine+1 to endLine. And to keep closing
    /// brackets/braces visible, we subtract 1 from endLine when the range ends with a closing pair character.
    /// </summary>
    private void adjustFoldingEnd(FoldingRange r, SourceFile sourceFile)
    {
        if (r.EndCharacter is not > 0 || r.EndLine <= r.StartLine)
        {
            return;
        }
        string sourceText = sourceFile.Text();
        var end = new Position(r.EndLine, r.EndCharacter.Value);
        int endOffset = -1;
        foreach (var position in converters.FromLSPPositionForSourceFile(sourceFile, end, Feature.FoldingRanges))
        {
            if (position.Script == sourceFile && !position.Fidelity.IsNone())
            {
                endOffset = position.Position;
                break;
            }
        }
        if (endOffset <= 0 || endOffset > sourceText.Length || sourceText[endOffset - 1] is not ('}' or ']' or ')' or '`' or '>'))
        {
            return;
        }

        bool adjustLine;
        // Decide whether to adjust the end line based on the original content following the folding range
        if (sourceFile.IsContentMapped())
        {
            int offset = converters.FromLSPRangeToOriginal(sourceFile, new Range(end, end)).End;
            adjustLine = hasTextOnSameLine(sourceFile.OriginalText().AsSpan(offset));
        }
        else
        {
            // Decide based on the TS content
            var tokenAfterFold = AstNavUtil.GetTokenAtPosition(sourceFile, endOffset);
            int jsxStart = AstNavUtil.GetStartOfNode(tokenAfterFold, sourceFile, false /*includeJSDoc*/);
            // Keep JSX text visible on same line
            adjustLine = IsJsxText(tokenAfterFold) && jsxStart >= endOffset && !sourceText.AsSpan(endOffset, jsxStart - endOffset).ContainsAny('\r', '\n')
                || hasTextOnSameLine(sourceText.AsSpan(endOffset));
        }
        if (adjustLine)
        {
            r.EndLine--;
        }
    }

    /// <summary>Whether something other than white space comes before the next line break.</summary>
    private static bool hasTextOnSameLine(ReadOnlySpan<char> text)
    {
        foreach (char ch in text)
        {
            if (!StringUtil.IsWhiteSpaceLike(ch))
            {
                return true;
            }
            if (ch is '\r' or '\n')
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>Go returns slices from each function, and appends them; here they all add to one list, in the same order.</summary>
    private struct foldingRangeCollector(LanguageService l, Context ctx, SourceFile sourceFile, List<FoldingRange> foldingRange) : INodeVisitor
    {
        private int depthRemaining = 40;

        public void addNodeOutliningSpans()
        {
            int current = 0;
            var statements = sourceFile.Statements.Nodes;
            int n = statements.Length;
            while (current < n)
            {
                while (current < n && !IsAnyImportSyntax(statements[current]))
                {
                    visitNode(statements[current]);
                    current++;
                }
                if (current == n)
                {
                    break;
                }
                int firstImport = current;
                while (current < n && IsAnyImportSyntax(statements[current]))
                {
                    visitNode(statements[current]);
                    current++;
                }
                int lastImport = current - 1;
                if (lastImport != firstImport)
                {
                    addFromBounds(
                        AstNavUtil.GetStartOfNode(AstNavUtil.FindChildOfKind(statements[firstImport], Kind.ImportKeyword, sourceFile), sourceFile, false /*includeJSDoc*/),
                        statements[lastImport].End(),
                        FoldingRangeKind.Imports);
                }
            }

            // Visit the EOF Token so that comments which aren't attached to statements are included.
            visitNode(sourceFile.EndOfFileToken);
        }

        public readonly void addRegionOutliningSpans()
        {
            var regions = new System.Collections.Generic.Stack<(int position, string collapsedText)>();
            string text = sourceFile.Text();
            foreach (int currentLineStart in sourceFile.ECMALineMap())
            {
                int lineEnd = getLineEndOfPosition(sourceFile, currentLineStart);
                var lineText = text.AsSpan(currentLineStart, lineEnd - currentLineStart);
                if (!parseRegionDelimiter(lineText, out bool isStart, out var name)
                    || isInComment(sourceFile, currentLineStart, AstNavUtil.GetTokenAtPosition(sourceFile, currentLineStart)) != null)
                {
                    continue;
                }

                if (isStart)
                {
                    string collapsedText = !supportsCollapsedText() ? null : name.IsEmpty ? "#region" : name.ToString();
                    regions.Push((lineText.IndexOf("//") + currentLineStart, collapsedText));
                }
                else if (regions.TryPop(out var region))
                {
                    if (addFromBounds(region.position, lineEnd, FoldingRangeKind.Region) is { } range)
                    {
                        range.CollapsedText = region.collapsedText;
                    }
                }
            }
        }

        bool INodeVisitor.Visit(Node node)
        {
            visitNode(node);
            return false;
        }

        private void visitNode(Node n)
        {
            if (n == null || (n.Flags & NodeFlags.Reparsed) != 0 || depthRemaining == 0 || ctx.Err() != null)
            {
                return;
            }
            if (!IsBinaryExpression(n) && IsDeclaration(n) || IsVariableStatement(n) || IsReturnStatement(n) || IsCallOrNewExpression(n) || n.Kind == Kind.EndOfFile)
            {
                addOutliningForLeadingCommentsForNode(n);
            }
            if (IsFunctionLike(n) && n.Parent != null && IsBinaryExpression(n.Parent) && n.Parent.AsBinaryExpression().Left is { } left && IsPropertyAccessExpression(left))
            {
                addOutliningForLeadingCommentsForNode(left);
            }
            var list = n.Kind switch
            {
                Kind.Block => n.AsBlock().Statements,
                Kind.ModuleBlock => n.AsModuleBlock().Statements,
                Kind.ClassDeclaration => n.AsClassDeclaration().Members,
                Kind.ClassExpression => n.AsClassExpression().Members,
                Kind.InterfaceDeclaration => n.AsInterfaceDeclaration().Members,
                _ => null,
            };
            if (list != null)
            {
                addOutliningForLeadingCommentsForPos(list.End());
            }

            addOutliningSpanForNode(n);

            if (IsCallExpression(n))
            {
                visitNode(n.Expression());
                depthRemaining--;
                foreach (var arg in n.Arguments() ?? [])
                {
                    visitNode(arg);
                }
                foreach (var typeArg in n.TypeArguments() ?? [])
                {
                    visitNode(typeArg);
                }
                depthRemaining++;
            }
            else if (IsIfStatement(n) && n.AsIfStatement() is { ElseStatement: { } elseStatement } ifStatement && IsIfStatement(elseStatement))
            {
                // Consider an 'else if' to be on the same depth as the 'if'.
                depthRemaining--;
                visitNode(n.Expression());
                visitNode(ifStatement.ThenStatement);
                depthRemaining++;
                visitNode(elseStatement);
            }
            else
            {
                depthRemaining--;
                n.ForEachChild(ref this);
                depthRemaining++;
            }
        }

        private readonly void addOutliningForLeadingCommentsForNode(Node n)
        {
            if (!IsJsxText(n))
            {
                addOutliningForLeadingCommentsForPos(n.Pos());
            }
        }

        private readonly void addOutliningForLeadingCommentsForPos(int pos)
        {
            int firstSingleLineCommentStart = -1;
            int lastSingleLineCommentEnd = -1;
            int singleLineCommentCount = 0;

            string sourceText = sourceFile.Text();
            foreach (var comment in ScannerUtil.GetLeadingCommentRanges(null, sourceText, pos))
            {
                int commentPos = comment.Pos();
                int commentEnd = comment.End();

                switch (comment.Kind)
                {
                    case Kind.SingleLineCommentTrivia:
                        // never fold region delimiters into single-line comment regions
                        if (parseRegionDelimiter(sourceText.AsSpan(commentPos, commentEnd - commentPos), out _, out _))
                        {
                            combineAndAddMultipleSingleLineComments(singleLineCommentCount, firstSingleLineCommentStart, lastSingleLineCommentEnd);
                            singleLineCommentCount = 0;
                            break;
                        }

                        // For single line comments, combine consecutive ones (2 or more) into
                        // a single span from the start of the first till the end of the last
                        if (singleLineCommentCount == 0)
                        {
                            firstSingleLineCommentStart = commentPos;
                        }
                        lastSingleLineCommentEnd = commentEnd;
                        singleLineCommentCount++;
                        break;
                    case Kind.MultiLineCommentTrivia:
                        combineAndAddMultipleSingleLineComments(singleLineCommentCount, firstSingleLineCommentStart, lastSingleLineCommentEnd);
                        addFromBounds(commentPos, commentEnd, FoldingRangeKind.Comment);
                        singleLineCommentCount = 0;
                        break;
                    default:
                        Debug.AssertNever(comment.Kind);
                        break;
                }
            }
            combineAndAddMultipleSingleLineComments(singleLineCommentCount, firstSingleLineCommentStart, lastSingleLineCommentEnd);
        }

        private readonly void combineAndAddMultipleSingleLineComments(int count, int start, int end)
        {
            // Only outline spans of two or more consecutive single line comments
            if (count > 1)
            {
                addFromBounds(start, end, FoldingRangeKind.Comment);
            }
        }

        private readonly void addOutliningSpanForNode(Node n)
        {
            switch (n.Kind)
            {
                case Kind.Block:
                    if (IsFunctionLike(n.Parent))
                    {
                        addFunctionSpan(n.Parent, n);
                        break;
                    }
                    // Check if the block is standalone, or 'attached' to some parent statement.
                    // If the latter, we want to collapse the block, but consider its hint span
                    // to be the entire span of the parent.
                    switch (n.Parent.Kind)
                    {
                        case Kind.DoStatement:
                        case Kind.ForInStatement:
                        case Kind.ForOfStatement:
                        case Kind.ForStatement:
                        case Kind.IfStatement:
                        case Kind.WhileStatement:
                        case Kind.WithStatement:
                        case Kind.CatchClause:
                            addSpanForNode(n, Kind.OpenBraceToken, true /*useFullStart*/);
                            break;
                        case Kind.TryStatement:
                            // Could be the try-block, or the finally-block.
                            if (addSpanForNode(n, Kind.OpenBraceToken, true /*useFullStart*/) || n.Parent.AsTryStatement().TryBlock == n)
                            {
                                break;
                            }
                            goto default;
                        default:
                            // Block was a standalone block.  In this case we want to only collapse
                            // the span of the block, independent of any parent span.
                            var (textRange, fidelity) = l.createLspRangeFromNodeForFeature(n, sourceFile, Feature.FoldingRanges);
                            if (!fidelity.IsNone())
                            {
                                foldingRange.Add(createFoldingRange(textRange, null));
                            }
                            break;
                    }
                    break;
                case Kind.ModuleBlock:
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                case Kind.InterfaceDeclaration:
                case Kind.EnumDeclaration:
                case Kind.CaseBlock:
                case Kind.TypeLiteral:
                case Kind.ObjectBindingPattern:
                    addSpanForNode(n, Kind.OpenBraceToken, true /*useFullStart*/);
                    break;
                case Kind.TupleType:
                    addSpanForNode(n, Kind.OpenBracketToken, !IsTupleTypeNode(n.Parent) /*useFullStart*/);
                    break;
                case Kind.CaseClause:
                case Kind.DefaultClause:
                    if (n.StatementList() is { Nodes.Length: > 0 } statements)
                    {
                        addFromBounds(statements.Pos(), statements.End());
                    }
                    break;
                case Kind.ObjectLiteralExpression:
                    addSpanForNode(n, Kind.OpenBraceToken, !IsArrayLiteralExpression(n.Parent) && !IsCallExpression(n.Parent) /*useFullStart*/);
                    break;
                case Kind.ArrayLiteralExpression:
                    addSpanForNode(n, Kind.OpenBracketToken, !IsArrayLiteralExpression(n.Parent) && !IsCallExpression(n.Parent) /*useFullStart*/);
                    break;
                case Kind.JsxElement:
                {
                    var jsxElement = n.AsJsxElement();
                    if (addFromBounds(startOf(jsxElement.OpeningElement), jsxElement.ClosingElement.End()) is { } range && supportsCollapsedText())
                    {
                        string tagName = ScannerUtil.GetTextOfNode(jsxElement.OpeningElement.TagName());
                        range.CollapsedText = "<" + tagName + ">...</" + tagName + ">";
                    }
                    break;
                }
                case Kind.JsxFragment:
                {
                    var jsxFragment = n.AsJsxFragment();
                    if (addFromBounds(startOf(jsxFragment.OpeningFragment), jsxFragment.ClosingFragment.End()) is { } range && supportsCollapsedText())
                    {
                        range.CollapsedText = "<>...</>";
                    }
                    break;
                }
                case Kind.JsxSelfClosingElement:
                case Kind.JsxOpeningElement:
                    if (n.Attributes().Properties() is { Length: > 0 })
                    {
                        addFromBounds(startOf(n), n.End());
                    }
                    break;
                case Kind.TemplateExpression:
                case Kind.NoSubstitutionTemplateLiteral:
                    if (n.Kind != Kind.NoSubstitutionTemplateLiteral || n.Text().Length != 0)
                    {
                        addFromBounds(startOf(n), n.End());
                    }
                    break;
                case Kind.ArrayBindingPattern:
                    addSpanForNode(n, Kind.OpenBracketToken, !IsBindingElement(n.Parent) /*useFullStart*/);
                    break;
                case Kind.ArrowFunction:
                {
                    var body = n.AsArrowFunction().Body;
                    if (!IsBlock(body) && !IsParenthesizedExpression(body) && !onSameLine(body.Pos(), body.End()))
                    {
                        addFromBounds(body.Pos(), body.End());
                    }
                    break;
                }
                case Kind.CallExpression:
                    if (n.Arguments() is { Length: > 0 })
                    {
                        addMultiLineRangeBetween(n, Kind.OpenParenToken, Kind.CloseParenToken, true /*useFullStart*/);
                    }
                    break;
                case Kind.ParenthesizedExpression:
                    if (!onSameLine(startOf(n), n.End()))
                    {
                        addFromBounds(startOf(n), n.End());
                    }
                    break;
                case Kind.NamedImports:
                case Kind.NamedExports:
                case Kind.ImportAttributes:
                    var elements = n.Kind switch
                    {
                        Kind.NamedImports => n.AsNamedImports().Elements,
                        Kind.NamedExports => n.AsNamedExports().Elements,
                        _ => n.AsImportAttributes().Attributes,
                    };
                    if (elements is { Nodes.Length: > 0 })
                    {
                        addMultiLineRangeBetween(n, Kind.OpenBraceToken, Kind.CloseBraceToken, false /*useFullStart*/);
                    }
                    break;
            }
        }

        private readonly int startOf(Node node) => AstNavUtil.GetStartOfNode(node, sourceFile, false /*includeJSDoc*/);

        private readonly bool onSameLine(int pos1, int pos2) => PrinterUtil.PositionsAreOnSameLine(pos1, pos2, sourceFile);

        private readonly void addMultiLineRangeBetween(Node node, Kind open, Kind close, bool useFullStart)
        {
            var openToken = AstNavUtil.FindChildOfKind(node, open, sourceFile);
            var closeToken = AstNavUtil.FindChildOfKind(node, close, sourceFile);
            if (openToken != null && closeToken != null && !onSameLine(openToken.Pos(), closeToken.Pos()))
            {
                addRangeBetweenTokens(openToken, closeToken, useFullStart);
            }
        }

        private readonly bool addSpanForNode(Node node, Kind open, bool useFullStart)
        {
            var openToken = AstNavUtil.FindChildOfKind(node, open, sourceFile);
            var closeToken = AstNavUtil.FindChildOfKind(node, open == Kind.OpenBraceToken ? Kind.CloseBraceToken : Kind.CloseBracketToken, sourceFile);
            return openToken != null && closeToken != null && addRangeBetweenTokens(openToken, closeToken, useFullStart);
        }

        private readonly void addFunctionSpan(Node node, Node body)
        {
            var openToken = tryGetFunctionOpenToken(node, body);
            var closeToken = AstNavUtil.FindChildOfKind(body, Kind.CloseBraceToken, sourceFile);
            if (openToken != null && closeToken != null)
            {
                addRangeBetweenTokens(openToken, closeToken, true /*useFullStart*/);
            }
        }

        private readonly Node tryGetFunctionOpenToken(Node node, Node body)
        {
            // Is the list of the parameters on more than one line?
            if (node.Parameters() is { Length: > 0 } parameters && !onSameLine(parameters[0].Pos(), parameters[^1].End())
                && AstNavUtil.FindChildOfKind(node, Kind.OpenParenToken, sourceFile) is { } openParenToken)
            {
                return openParenToken;
            }
            return AstNavUtil.FindChildOfKind(body, Kind.OpenBraceToken, sourceFile);
        }

        private readonly bool addRangeBetweenTokens(Node openToken, Node closeToken, bool useFullStart) =>
            addFromBounds(useFullStart ? openToken.Pos() : startOf(openToken), closeToken.End()) != null;

        /// <summary>Go: <c>createFoldingRangeFromBounds</c>. Null if the range has no place in the original text.</summary>
        private readonly FoldingRange addFromBounds(int pos, int end, FoldingRangeKind? kind = null)
        {
            var (textRange, fidelity) = l.converters.ToLSPRangeForFeature(sourceFile, new TextRange(pos, end), Feature.FoldingRanges);
            if (fidelity.IsNone())
            {
                return null;
            }
            var result = createFoldingRange(textRange, kind);
            foldingRange.Add(result);
            return result;
        }

        private readonly bool supportsCollapsedText() => LsProtoUtil.GetClientCapabilities(ctx).TextDocument.FoldingRange.FoldingRange.CollapsedText;

        private static FoldingRange createFoldingRange(Range textRange, FoldingRangeKind? kind) => new()
        {
            StartLine = textRange.Start.Line,
            StartCharacter = textRange.Start.Character,
            EndLine = textRange.End.Line,
            EndCharacter = textRange.End.Character,
            Kind = kind,
        };
    }

    /// <summary>Whether the line is <c>//#region name</c> or <c>//#endregion name</c>.</summary>
    private static bool parseRegionDelimiter(ReadOnlySpan<char> lineText, out bool isStart, out ReadOnlySpan<char> name)
    {
        isStart = true;
        name = default;
        // We trim the leading whitespace and // without the regex since the
        // multiple potential whitespace matches can make for some gnarly backtracking behavior
        lineText = lineText.TrimStart();
        if (!lineText.StartsWith("//"))
        {
            return false;
        }
        lineText = lineText[2..].Trim();
        if (!lineText.StartsWith('#'))
        {
            return false;
        }
        lineText = lineText[1..];
        if (lineText.StartsWith("end"))
        {
            isStart = false;
            lineText = lineText[3..];
        }
        if (!lineText.StartsWith("region"))
        {
            return false;
        }
        name = lineText[6..].Trim();
        return true;
    }
}

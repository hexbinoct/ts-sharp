// Ported from TypeScript v7.1.2: tsc/internal/parser/jsdoc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// WIP (paused): complete first draft of every jsdoc.go function, not yet compiled.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Parsing.ParserUtil;

namespace TsSharp.Parsing;

/// <summary>Go: <c>type jsdocState int32</c>.</summary>
internal enum JsdocState
{
    BeginningOfLine = 0,
    SawAsterisk = 1,
    SavingComments = 2,
    SavingBackticks = 3,
}

/// <summary>Go: <c>type propertyLikeParse int32</c>.</summary>
[Flags]
internal enum PropertyLikeParse
{
    Property = 1 << 0,
    Parameter = 1 << 1,
    CallbackParameter = 1 << 2,
}

public sealed partial class Parser
{
    // C#-only scratch buffer for skipWhitespaceOrAsterisk (Go: a fresh `make([]string, 0, 4)` joined at the end).
    private StringBuilder jsdocIndentsBuilder;

    /// <summary>Go: <c>func init() { ast.SetParseJSDocForNode(parseJSDocForNode) }</c>.</summary>
#pragma warning disable CA2255 // ModuleInitializer in a library: this is the direct equivalent of Go's package init().
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void registerParseJSDocForNode()
    {
        SetParseJSDocForNode(parseJSDocForNode);
    }

    /// <summary>
    /// parseJSDocForNode lazily parses JSDoc for a node in a TS file.
    /// Called on first access to Node.JSDoc() for non-JS source files.
    /// </summary>
    internal static Node[] parseJSDocForNode(SourceFile sourceFile, Node node)
    {
        var p = getParser();
        try
        {
            p.initializeState(sourceFile.ParseOptions(), sourceFile.Text(), sourceFile.ScriptKind);
            var ranges = GetJSDocCommentRanges(p.factory, null, node, sourceFile.Text());
            if (ranges.Count == 0)
            {
                return null;
            }
            var jsdoc = new List<Node>(ranges.Count);
            var pos = node.Pos();
            foreach (var comment in ranges)
            {
                var parsed = p.parseJSDocComment(node, comment.Pos(), comment.End(), pos);
                if (parsed != null)
                {
                    parsed.Parent = node;
                    jsdoc.Add(parsed);
                    pos = parsed.End();
                }
            }
            return jsdoc.ToArray();
        }
        finally
        {
            putParser(p);
        }
    }

    internal Node[] withJSDoc(Node node, JsdocScannerInfo info)
    {
        if ((info & JsdocScannerInfo.HasJSDoc) == 0)
        {
            return null;
        }

        // For TS/TSX files, defer JSDoc parsing to first access, unless the comment
        // contains @see/@link (needed for unused-identifier checks).
        // @deprecated is detected via cheap text scan to set PossiblyContainsDeprecatedTag;
        // callers must confirm via JSDoc lookup.
        if (!isJavaScript())
        {
            node.Flags |= NodeFlags.HasJSDoc;
            if ((info & JsdocScannerInfo.HasDeprecated) != 0)
            {
                node.Flags |= NodeFlags.PossiblyContainsDeprecatedTag;
            }
            if ((info & JsdocScannerInfo.HasSeeOrLink) == 0)
            {
                return null;
            }
            // Fall through to eager parse for @see/@link
        }

        // Go: ranges := GetJSDocCommentRanges(&p.factory, p.jsdocCommentRangesSpace, ...); p.jsdocCommentRangesSpace = ranges[:0]
        // C#: the scratch list is reused as is and cleared after the loop (Go likewise assumes no nested use).
        var ranges = GetJSDocCommentRanges(factory, jsdocCommentRangesSpace, node, sourceText);
        jsdocCommentRangesSpace = ranges;

        // Should only be called once per node
        hasDeprecatedTag = false;
        var jsdoc = ranges.Count == 0 ? [] : new Node[ranges.Count];
        var count = 0;
        var pos = node.Pos();
        for (var i = 0; i < ranges.Count; i++)
        {
            var comment = ranges[i];
            var parsed = parseJSDocComment(node, comment.Pos(), comment.End(), pos);
            if (parsed != null)
            {
                parsed.Parent = node;
                jsdoc[count++] = parsed;
                pos = parsed.End();
            }
        }
        ranges.Clear();
        if (count != 0)
        {
            if (count != jsdoc.Length)
            {
                Array.Resize(ref jsdoc, count);
            }
            if ((node.Flags & NodeFlags.HasJSDoc) == 0)
            {
                node.Flags |= NodeFlags.HasJSDoc;
            }
            if (hasDeprecatedTag)
            {
                hasDeprecatedTag = false;
                node.Flags |= NodeFlags.PossiblyContainsDeprecatedTag;
            }
            if (isJavaScript())
            {
                reparseTags(node, jsdoc);
            }
            jsdocInfos.Add(new JSDocInfo { parent = node, jsDocs = jsdoc });
            return jsdoc;
        }
        return null;
    }

    internal Node parseJSDocTypeExpression(bool mayOmitBraces)
    {
        var pos = nodePos();
        bool hasBrace;
        if (mayOmitBraces)
        {
            hasBrace = parseOptional(Kind.OpenBraceToken);
        }
        else
        {
            hasBrace = parseExpected(Kind.OpenBraceToken);
        }
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.JSDoc, true);
        var t = parseJSDocType();
        contextFlags = saveContextFlags;
        if (hasBrace)
        {
            parseExpectedJSDoc(Kind.CloseBraceToken);
        }

        return finishNode(factory.NewJSDocTypeExpression(t), pos);
    }

    internal Node parseJSDocNameReference()
    {
        var pos = nodePos();
        var hasBrace = parseOptional(Kind.OpenBraceToken);
        var entityName = parseJSDocLinkName();
        if (hasBrace)
        {
            parseExpectedJSDoc(Kind.CloseBraceToken);
        }
        scanner.ResetPos(scanner.TokenFullStart());
        nextTokenJSDoc();
        return finishNode(factory.NewJSDocNameReference(entityName), pos);
    }

    /// <summary>Pass end=-1 to parse the text to the end</summary>
    internal Node parseJSDocComment(Node parent, int start, int end, int fullStart)
    {
        if (end == -1)
        {
            end = sourceText.Length;
        }
        // Check for /** (JSDoc opening part)
        if (!isJSDocLikeText(sourceText.AsSpan(start)))
        {
            // TODO: This should be a panic, unless parseSingleJSDocComment is calling this (not ported yet)
            return null;
        }

        var saveSourceText = sourceText;
        var saveToken = token;
        var saveContextFlags = contextFlags;
        var saveParsingContexts = parsingContexts;
        var saveScannerState = scanner.Mark();
        var saveDiagnosticsLength = diagnostics.Count;
        var saveHasParseError = hasParseError;
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;

        // initial indent is start+4 to account for leading `/** `
        // + 1 because \n is one character before the first character in the line and,
        // if there is no \n before start, -1 is one index before the first character in the string
        // UTF16: Go measures the indent in UTF-8 bytes; indent/margin arithmetic in this file is kept in Go byte units
        // (see goLen) so JSDoc comment text is split exactly as in tsgo when the line holds non-ASCII text.
        var lineStart = sourceText.AsSpan(0, start).LastIndexOf('\n') + 1;
        var initialIndent = 4 + goLen(sourceText.AsSpan(lineStart, start - lineStart));
        // -2 for trailing `*/`
        // PERF: Go: p.sourceText = p.sourceText[:end-2]; p.scanner.SetText(p.sourceText). Slicing is O(1) in Go; C#
        // keeps the full string and gives the scanner a window of end-2 units instead (no copy per comment). The
        // parser's own reads of sourceText while parsing the comment stay inside the comment, except
        // parseSeeTag's lookahead, which reads through scanner.Window().
        scanner.SetText(sourceText, end - 2);
        // +3 for leading `/**`
        scanner.ResetPos(start + 3);
        setContextFlags(NodeFlags.JSDoc, true);
        parsingContexts |= 1 << (int)ParsingContext.JSDocComment;

        var comment = parseJSDocCommentWorker(start, end, fullStart, initialIndent);
        // move jsdoc diagnostics to jsdocDiagnostics -- for JS files only
        if ((contextFlags & NodeFlags.JavaScriptFile) != 0)
        {
            for (var i = saveDiagnosticsLength; i < diagnostics.Count; i++)
            {
                jsdocDiagnostics.Add(diagnostics[i]);
            }
        }
        truncate(diagnostics, saveDiagnosticsLength);

        sourceText = saveSourceText;
        scanner.SetText(sourceText);
        parsingContexts = saveParsingContexts;
        contextFlags = saveContextFlags;
        scanner.Rewind(saveScannerState);
        token = saveToken;
        hasParseError = saveHasParseError;
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;

        return comment;
    }

    /// <summary>
    /// @param offset - the offset in the containing file
    /// @param indent - the number of spaces to consider as the margin (applies to non-first lines only)
    /// </summary>
    internal Node parseJSDocCommentWorker(int start, int end, int fullStart, int indent)
    {
        // Initially we can parse out a tag.  We also have seen a starting asterisk.
        // This is so that /** * @type */ doesn't parse.
        var tags = rentNodeList();
        var tagsPos = -1;
        var tagsEnd = -1;
        var state = JsdocState.SawAsterisk;
        var backtickCount = 0;
        var inFencedCodeBlock = false;
        var commentParts = rentNodeList();
        var comments = jsdocCommentsSpace;
        var commentsPos = -1;
        var linkEnd = start;
        var margin = -1;
        void pushComment(string text)
        {
            if (margin == -1)
            {
                margin = indent;
            }
            comments.Add(text);
            indent += goLen(text); // UTF16: Go byte length (see goLen)
        }

        nextTokenJSDoc();
        while (parseOptionalJsdoc(Kind.WhitespaceTrivia))
        {
        }
        if (parseOptionalJsdoc(Kind.NewLineTrivia))
        {
            state = JsdocState.BeginningOfLine;
            indent = 0;
        }
        while (true)
        {
            // Detect fenced code blocks by counting consecutive backtick tokens.
            // Three or more consecutive backticks toggle the fenced code block state.
            if (token != Kind.BacktickToken && backtickCount > 0)
            {
                if (backtickCount >= 3)
                {
                    inFencedCodeBlock = !inFencedCodeBlock;
                }
                backtickCount = 0;
            }
            switch (token)
            {
                case Kind.AtToken:
                    if (inFencedCodeBlock || !scanner.CanFollowJSDocAt())
                    {
                        if (inFencedCodeBlock)
                        {
                            state = JsdocState.SavingBackticks;
                        }
                        else
                        {
                            state = JsdocState.SavingComments;
                        }
                        pushComment(scanner.TokenText());
                        break;
                    }
                    removeTrailingWhitespace(comments);
                    if (commentsPos == -1)
                    {
                        commentsPos = nodePos();
                    }
                    var tag = parseTag(tags, indent);
                    if (tagsPos == -1)
                    {
                        tagsPos = tag.Pos();
                    }
                    tags.Add(tag);
                    tagsEnd = tag.End();
                    // NOTE: According to usejsdoc.org, a tag goes to end of line, except the last tag.
                    // Real-world comments may break this rule, so "BeginningOfLine" will not be a real line beginning
                    // for malformed examples like `/** @param {string} x @returns {number} the length */`
                    state = JsdocState.BeginningOfLine;
                    margin = -1;
                    break;
                case Kind.NewLineTrivia:
                    comments.Add(scanner.TokenText());
                    state = JsdocState.BeginningOfLine;
                    indent = 0;
                    break;
                case Kind.AsteriskToken:
                    var asterisk = scanner.TokenText();
                    if (state == JsdocState.SawAsterisk)
                    {
                        // If we've already seen an asterisk, then we can no longer parse a tag on this line
                        state = JsdocState.SavingComments;
                        pushComment(asterisk);
                    }
                    else
                    {
                        if (state != JsdocState.BeginningOfLine)
                        {
                            throw new InvalidOperationException("state must be BeginningOfLine");
                        }
                        // Ignore the first asterisk on a line
                        state = JsdocState.SawAsterisk;
                        indent += goLen(asterisk);
                    }
                    break;
                case Kind.WhitespaceTrivia:
                    if (state == JsdocState.SavingComments || state == JsdocState.SavingBackticks)
                    {
                        throw new InvalidOperationException("whitespace shouldn't come from the scanner while saving top-level comment text");
                    }
                    // only collect whitespace if we're already saving comments or have just crossed the comment indent margin
                    var whitespace = scanner.TokenText();
                    var whitespaceLen = goLen(whitespace); // UTF16: Go byte length
                    if (margin > -1 && indent + whitespaceLen > margin)
                    {
                        var existingIndent = margin - indent;
                        if (existingIndent < 0)
                        {
                            existingIndent += whitespaceLen;
                        }
                        if (existingIndent < 0)
                        {
                            existingIndent = 0;
                        }
                        comments.Add(goSliceFrom(whitespace, existingIndent));
                    }
                    indent += whitespaceLen;
                    break;
                case Kind.EndOfFile:
                    goto loopEnd;
                case Kind.JSDocCommentTextToken:
                    if (state != JsdocState.SavingBackticks)
                    {
                        if (inFencedCodeBlock)
                        {
                            state = JsdocState.SavingBackticks;
                        }
                        else
                        {
                            state = JsdocState.SavingComments;
                        }
                    }
                    pushComment(scanner.TokenValue());
                    break;
                case Kind.BacktickToken:
                    backtickCount++;
                    if (state == JsdocState.SavingBackticks)
                    {
                        state = JsdocState.SavingComments;
                    }
                    else
                    {
                        state = JsdocState.SavingBackticks;
                    }
                    pushComment(scanner.TokenText());
                    break;
                case Kind.OpenBraceToken:
                    if (inFencedCodeBlock)
                    {
                        state = JsdocState.SavingBackticks;
                        pushComment(scanner.TokenText());
                        break;
                    }
                    state = JsdocState.SavingComments;
                    var commentEnd = scanner.TokenFullStart();
                    var linkStart = scanner.TokenEnd() - 1;
                    var link = parseJSDocLink(linkStart);
                    if (link != null)
                    {
                        if (linkEnd == start)
                        {
                            removeLeadingNewlines(comments);
                        }
                        var jsdocText = finishNodeWithEnd(factory.NewJSDocText(comments.ToArray()), linkEnd, commentEnd);
                        commentParts.Add(jsdocText);
                        commentParts.Add(link);
                        comments.Clear();
                        linkEnd = scanner.TokenEnd();
                        break;
                    }
                    goto default;
                default:
                    // Anything else is doc comment text. We just save it. Because it
                    // wasn't a tag, we can no longer parse a tag on this line until we hit the next
                    // line break.
                    if (state != JsdocState.SavingBackticks)
                    {
                        if (inFencedCodeBlock)
                        {
                            state = JsdocState.SavingBackticks;
                        }
                        else
                        {
                            state = JsdocState.SavingComments;
                        }
                    }
                    pushComment(scanner.TokenText());
                    break;
            }
            if (state == JsdocState.SavingComments || state == JsdocState.SavingBackticks)
            {
                nextJSDocCommentTextToken(state == JsdocState.SavingBackticks);
            }
            else
            {
                nextTokenJSDoc();
            }
        }
    loopEnd:

        if (commentsPos == -1)
        {
            commentsPos = scanner.TokenFullStart();
        }

        if (comments.Count > 0)
        {
            comments[^1] = trimRightSpace(comments[^1]);
            var jsdocText = finishNodeWithEnd(factory.NewJSDocText(comments.ToArray()), linkEnd, commentsPos);
            commentParts.Add(jsdocText);
        }
        comments.Clear();
        jsdocCommentsSpace = comments; // Reuse this list for further parses

        if (commentParts.Count > 0 && tags.Count > 0 && commentsPos == -1)
        {
            throw new InvalidOperationException("having parsed tags implies that the end of the comment span should be set");
        }

        NodeList tagsNodeList = null;
        if (tagsPos != -1)
        {
            tagsNodeList = newNodeList(CoreUtil.NewTextRange(tagsPos, tagsEnd), toArrayAndReturn(tags));
        }
        else
        {
            returnNodeList(tags);
        }

        var jsdocComment = factory.NewJSDoc(
            newNodeList(CoreUtil.NewTextRange(start, commentsPos), toArrayAndReturn(commentParts)),
            tagsNodeList);
        return finishNodeWithEnd(jsdocComment, fullStart, end);
    }

    /// <summary>Go returns <c>comments[i:]</c>; C# removes the leading entries in place.</summary>
    internal static void removeLeadingNewlines(List<string> comments)
    {
        var i = 0;
        while (i < comments.Count && !comments[i].AsSpan().ContainsAnyExcept('\r', '\n'))
        {
            i++;
        }
        if (i > 0)
        {
            comments.RemoveRange(0, i);
        }
    }

    internal static string trimEnd(string s)
    {
        // Go: strings.TrimRightFunc(s, stringutil.IsWhiteSpaceLike). No white-space-like character is astral, so a
        // surrogate never matches.
        var i = s.Length;
        while (i > 0 && !char.IsSurrogate(s[i - 1]) && StringUtil.IsWhiteSpaceLike(s[i - 1]))
        {
            i--;
        }
        return i == s.Length ? s : s.Substring(0, i);
    }

    /// <summary>Go: <c>strings.TrimRightFunc(s, unicode.IsSpace)</c>.</summary>
    internal static string trimRightSpace(string s)
    {
        // No unicode.IsSpace character is astral, so a surrogate never matches.
        var i = s.Length;
        while (i > 0 && !char.IsSurrogate(s[i - 1]) && CharUtil.IsSpace(s[i - 1]))
        {
            i--;
        }
        return i == s.Length ? s : s.Substring(0, i);
    }

    /// <summary>Go returns <c>comments[:end]</c> after trimming in place; C# truncates the list in place.</summary>
    internal static void removeTrailingWhitespace(List<string> comments)
    {
        var end = comments.Count;
        for (var i = comments.Count - 1; i >= 0; i--)
        {
            var trimmed = trimEnd(comments[i]);
            if (trimmed.Length == 0)
            {
                end = i;
            }
            else
            {
                comments[i] = trimmed;
                break;
            }
        }
        truncate(comments, end);
    }

    /// <summary>
    /// UTF16: Go's <c>len(s)</c> (UTF-8 bytes) for indent/margin arithmetic, so comment text splits as in tsgo.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int goLen(ReadOnlySpan<char> s) =>
        System.Text.Ascii.IsValid(s) ? s.Length : Encoding.UTF8.GetByteCount(s);

    /// <summary>
    /// UTF16: Go's <c>s[byteOffset:]</c>. The offset is in UTF-8 bytes (see <see cref="goLen"/>); an offset inside a
    /// multi-byte character starts at the next whole character.
    /// DIVERGENCE: Go would keep the trailing bytes of that character (invalid UTF-8); we drop them.
    /// </summary>
    internal static string goSliceFrom(string s, int byteOffset)
    {
        if (byteOffset <= 0)
        {
            return s;
        }
        if (System.Text.Ascii.IsValid(s))
        {
            return s.Substring(Math.Min(byteOffset, s.Length));
        }
        var bytes = 0;
        var i = 0;
        while (i < s.Length && bytes < byteOffset)
        {
            var cp = CharUtil.CodePointAt(s, i, out var size);
            bytes += cp < 0x80 ? 1 : cp < 0x800 ? 2 : cp < 0x10000 ? 3 : 4;
            i += size;
        }
        return s.Substring(i);
    }

    internal bool isNextNonwhitespaceTokenEndOfFile()
    {
        // We must use infinite lookahead, as there could be any number of newlines :(
        while (true)
        {
            nextTokenJSDoc();
            if (token == Kind.EndOfFile)
            {
                return true;
            }
            if (!(token == Kind.WhitespaceTrivia || token == Kind.NewLineTrivia))
            {
                return false;
            }
        }
    }

    internal void skipWhitespace()
    {
        if (token == Kind.WhitespaceTrivia || token == Kind.NewLineTrivia)
        {
            if (lookAhead(static p => p.isNextNonwhitespaceTokenEndOfFile()))
            {
                return;
                // Don't skip whitespace prior to EoF (or end of comment) - that shouldn't be included in any node's range
            }
        }
        while (token == Kind.WhitespaceTrivia || token == Kind.NewLineTrivia)
        {
            nextTokenJSDoc();
        }
    }

    internal string skipWhitespaceOrAsterisk()
    {
        if (token == Kind.WhitespaceTrivia || token == Kind.NewLineTrivia)
        {
            if (lookAhead(static p => p.isNextNonwhitespaceTokenEndOfFile()))
            {
                return "";
                // Don't skip whitespace prior to EoF (or end of comment) - that shouldn't be included in any node's range
            }
        }

        var precedingLineBreak = scanner.HasPrecedingLineBreak();
        var seenLineBreak = false;
        // PERF: Go collects the token texts in a []string and joins them; C# appends to a reused builder.
        var indents = jsdocIndentsBuilder ??= new StringBuilder();
        indents.Clear();
        while ((precedingLineBreak && token == Kind.AsteriskToken) || token == Kind.WhitespaceTrivia || token == Kind.NewLineTrivia)
        {
            indents.Append(scanner.TokenTextSpan());
            if (token == Kind.NewLineTrivia)
            {
                precedingLineBreak = true;
                seenLineBreak = true;
                indents.Clear();
            }
            else if (token == Kind.AsteriskToken)
            {
                precedingLineBreak = false;
            }
            nextTokenJSDoc();
        }
        if (seenLineBreak)
        {
            return indents.ToString();
        }
        else
        {
            return "";
        }
    }

    internal Node parseTag(List<Node> tags, int margin)
    {
        if (token != Kind.AtToken)
        {
            throw new InvalidOperationException("should be called only at the start of a tag");
        }
        var start = scanner.TokenStart();
        nextTokenJSDoc();

        var tagName = parseJSDocIdentifierName(Diagnostics.Identifier_expected);
        var indentText = skipWhitespaceOrAsterisk();

        Node tag;
        switch (tagName.Text())
        {
            case "implements":
                tag = parseImplementsTag(start, tagName, margin, indentText);
                break;
            case "augments":
            case "extends":
                tag = parseAugmentsTag(start, tagName, margin, indentText);
                break;
            case "public":
                tag = parseSimpleTag(start, static (p, tagName, comments) => p.factory.NewJSDocPublicTag(tagName, comments), tagName, margin, indentText);
                break;
            case "private":
                tag = parseSimpleTag(start, static (p, tagName, comments) => p.factory.NewJSDocPrivateTag(tagName, comments), tagName, margin, indentText);
                break;
            case "protected":
                tag = parseSimpleTag(start, static (p, tagName, comments) => p.factory.NewJSDocProtectedTag(tagName, comments), tagName, margin, indentText);
                break;
            case "readonly":
                tag = parseSimpleTag(start, static (p, tagName, comments) => p.factory.NewJSDocReadonlyTag(tagName, comments), tagName, margin, indentText);
                break;
            case "override":
                tag = parseSimpleTag(start, static (p, tagName, comments) => p.factory.NewJSDocOverrideTag(tagName, comments), tagName, margin, indentText);
                break;
            case "deprecated":
                hasDeprecatedTag = true;
                tag = parseSimpleTag(start, static (p, tagName, comments) => p.factory.NewJSDocDeprecatedTag(tagName, comments), tagName, margin, indentText);
                break;
            case "this":
                tag = parseThisTag(start, tagName, margin, indentText);
                break;
            case "arg":
            case "argument":
            case "param":
                tag = parseParameterOrPropertyTag(start, tagName, PropertyLikeParse.Parameter, margin);
                break;
            case "return":
            case "returns":
                tag = parseReturnTag(tags, start, tagName, margin, indentText);
                break;
            case "template":
                tag = parseTemplateTag(start, tagName, margin, indentText);
                break;
            case "type":
                tag = parseTypeTag(tags, start, tagName, margin, indentText);
                break;
            case "typedef":
                tag = parseTypedefTag(start, tagName, margin, indentText);
                break;
            case "callback":
                tag = parseCallbackTag(start, tagName, margin, indentText);
                break;
            case "overload":
                tag = parseOverloadTag(start, tagName, margin, indentText);
                break;
            case "satisfies":
                tag = parseSatisfiesTag(start, tagName, margin, indentText);
                break;
            case "see":
                tag = parseSeeTag(start, tagName, margin, indentText);
                break;
            case "exception":
            case "throws":
                tag = parseThrowsTag(start, tagName, margin, indentText);
                break;
            case "import":
                tag = parseImportTag(start, tagName, margin, indentText);
                break;
            default:
                tag = parseUnknownTag(start, tagName, margin, indentText);
                break;
        }
        if (tag == null)
        {
            throw new InvalidOperationException("tag should not be nil");
        }
        return tag;
    }

    internal NodeList parseTrailingTagComments(int pos, int end, int margin, string indentText)
    {
        // UTF16: margin is in Go byte units (see goLen), so the tag text length and the indent text are measured in
        // UTF-8 bytes too.
        var indentTextLen = goLen(indentText);
        // some tags, like typedef and callback, have already parsed their comments earlier
        if (indentTextLen == 0)
        {
            margin += end > pos ? goLen(sourceText.AsSpan(pos, end - pos)) : end - pos;
        }
        var initialMargin = "";
        if (margin < indentTextLen)
        {
            initialMargin = goSliceFrom(indentText, margin);
        }
        return parseTagComments(margin, initialMargin);
    }

    /// <summary>Go: <c>initialMargin *string</c>; C# null means nil.</summary>
    internal NodeList parseTagComments(int indent, string initialMargin)
    {
        var commentsPos = nodePos();
        var comments = jsdocTagCommentsSpace ?? new List<string>();
        jsdocTagCommentsSpace = null; // !!! can parseTagComments call itself?
        var parts = jsdocTagCommentsPartsSpace ?? new List<Node>();
        jsdocTagCommentsPartsSpace = null;
        var linkEnd = -1;
        var state = JsdocState.BeginningOfLine;
        var backtickCount = 0;
        var inFencedCodeBlock = false;
        if (indent < 0)
        {
            throw new InvalidOperationException("indent must be a natural number");
        }
        var margin = -1;
        void pushComment(string text)
        {
            if (margin == -1)
            {
                margin = indent;
            }
            comments.Add(text);
            indent += goLen(text); // UTF16: Go byte length (see goLen)
        }

        if (initialMargin != null)
        {
            // jump straight to saving comments if there is some initial indentation
            if (initialMargin != "")
            {
                pushComment(initialMargin);
            }
            state = JsdocState.SawAsterisk;
        }
        var tok = token;
        while (true)
        {
            // Detect fenced code blocks by counting consecutive backtick tokens.
            // Three or more consecutive backticks toggle the fenced code block state.
            if (tok != Kind.BacktickToken && backtickCount > 0)
            {
                if (backtickCount >= 3)
                {
                    inFencedCodeBlock = !inFencedCodeBlock;
                }
                backtickCount = 0;
            }
            switch (tok)
            {
                case Kind.NewLineTrivia:
                    state = JsdocState.BeginningOfLine;
                    // don't use pushComment here because we want to keep the margin unchanged
                    comments.Add(scanner.TokenText());
                    indent = 0;
                    break;
                case Kind.AtToken:
                    if (!inFencedCodeBlock && scanner.CanFollowJSDocAt())
                    {
                        scanner.ResetPos(scanner.TokenEnd() - 1);
                        goto loopEnd;
                    }
                    if (inFencedCodeBlock)
                    {
                        state = JsdocState.SavingBackticks;
                    }
                    else
                    {
                        state = JsdocState.SavingComments;
                    }
                    pushComment(scanner.TokenText());
                    break;
                case Kind.EndOfFile:
                    // Done
                    goto loopEnd;
                case Kind.WhitespaceTrivia:
                    if (state == JsdocState.SavingComments || state == JsdocState.SavingBackticks)
                    {
                        throw new InvalidOperationException("whitespace shouldn't come from the scanner while saving comment text");
                    }
                    var whitespace = scanner.TokenText();
                    var whitespaceLen = goLen(whitespace); // UTF16: Go byte length
                    // if the whitespace crosses the margin, take only the whitespace that passes the margin
                    if (margin > -1 && indent + whitespaceLen > margin)
                    {
                        comments.Add(goSliceFrom(whitespace, Math.Max(margin - indent, 0)));
                        if (inFencedCodeBlock)
                        {
                            state = JsdocState.SavingBackticks;
                        }
                        else
                        {
                            state = JsdocState.SavingComments;
                        }
                    }
                    indent += whitespaceLen;
                    break;
                case Kind.OpenBraceToken:
                    if (inFencedCodeBlock)
                    {
                        state = JsdocState.SavingBackticks;
                        pushComment(scanner.TokenText());
                        break;
                    }
                    state = JsdocState.SavingComments;
                    var commentEnd = scanner.TokenFullStart();
                    var linkStart = scanner.TokenEnd() - 1;
                    var link = parseJSDocLink(linkStart);
                    if (link != null)
                    {
                        int commentStart;
                        if (linkEnd > -1)
                        {
                            commentStart = linkEnd;
                        }
                        else
                        {
                            commentStart = commentsPos;
                        }
                        var text = finishNodeWithEnd(factory.NewJSDocText(comments.ToArray()), commentStart, commentEnd);
                        parts.Add(text);
                        parts.Add(link);
                        comments.Clear();
                        linkEnd = scanner.TokenEnd();
                    }
                    else
                    {
                        pushComment(scanner.TokenText());
                    }
                    break;
                case Kind.BacktickToken:
                    backtickCount++;
                    if (state == JsdocState.SavingBackticks)
                    {
                        state = JsdocState.SavingComments;
                    }
                    else
                    {
                        state = JsdocState.SavingBackticks;
                    }
                    pushComment(scanner.TokenText());
                    break;
                case Kind.JSDocCommentTextToken:
                    if (state != JsdocState.SavingBackticks)
                    {
                        if (inFencedCodeBlock)
                        {
                            state = JsdocState.SavingBackticks;
                        }
                        else
                        {
                            state = JsdocState.SavingComments;
                        }
                        // leading identifiers start recording as well
                    }
                    pushComment(scanner.TokenValue());
                    break;
                case Kind.AsteriskToken:
                    if (state == JsdocState.BeginningOfLine)
                    {
                        // leading asterisks start recording on the *next* (non-whitespace) token
                        state = JsdocState.SawAsterisk;
                        indent += 1;
                        break;
                    }
                    // record the * as a comment
                    goto default;
                default:
                    if (state != JsdocState.SavingBackticks)
                    {
                        if (inFencedCodeBlock)
                        {
                            state = JsdocState.SavingBackticks;
                        }
                        else
                        {
                            state = JsdocState.SavingComments;
                        }
                        // leading identifiers start recording as well
                    }
                    pushComment(scanner.TokenText());
                    break;
            }
            if (state == JsdocState.SavingComments || state == JsdocState.SavingBackticks)
            {
                tok = nextJSDocCommentTextToken(state == JsdocState.SavingBackticks);
            }
            else
            {
                tok = nextTokenJSDoc();
            }
        }
    loopEnd:

        // Go: p.jsdocTagCommentsSpace = comments[:0] happens here; C# clears the list after its last use below
        // (nothing in between parses).
        removeLeadingNewlines(comments);
        removeTrailingWhitespace(comments);
        if (comments.Count > 0)
        {
            int commentStart;
            if (linkEnd > -1)
            {
                commentStart = linkEnd;
            }
            else
            {
                commentStart = commentsPos;
            }
            var text = finishNode(factory.NewJSDocText(comments.ToArray()), commentStart);
            parts.Add(text);
        }
        comments.Clear();
        jsdocTagCommentsSpace = comments;

        NodeList result = null;
        if (parts.Count > 0)
        {
            result = newNodeList(CoreUtil.NewTextRange(commentsPos, scanner.TokenEnd()), parts.ToArray());
        }
        parts.Clear();
        jsdocTagCommentsPartsSpace = parts;
        return result;
    }

    internal Node parseJSDocLink(int start)
    {
        var state = mark();
        var (linkType, ok) = parseJSDocLinkPrefix();
        if (!ok)
        {
            rewind(state);
            return null;
        }
        nextTokenJSDoc();
        // start at token after link, then skip any whitespace
        skipWhitespace();
        var name = parseJSDocLinkName();
        List<string> text = null;
        while (token != Kind.CloseBraceToken && token != Kind.NewLineTrivia && token != Kind.EndOfFile)
        {
            text ??= new List<string>();
            text.Add(scanner.TokenText());
            nextTokenJSDoc(); // Couldn't this be nextTokenCommentJSDoc?
        }
        // Go passes a nil slice when there is no text; C# uses an empty array (same len/range semantics).
        string[] textArray = text == null ? [] : text.ToArray();
        Node create;
        switch (linkType)
        {
            case "link":
                create = factory.NewJSDocLink(name, textArray);
                break;
            case "linkcode":
                create = factory.NewJSDocLinkCode(name, textArray);
                break;
            default:
                create = factory.NewJSDocLinkPlain(name, textArray);
                break;
        }
        return finishNodeWithEnd(create, start, scanner.TokenEnd());
    }

    internal Node parseJSDocLinkName()
    {
        if (tokenIsIdentifierOrKeyword(token))
        {
            var pos = nodePos();
            var name = parseIdentifierName();
            while (parseOptional(Kind.DotToken))
            {
                Node right;
                if (token == Kind.PrivateIdentifier)
                {
                    right = createMissingIdentifier();
                }
                else
                {
                    right = parseIdentifierName();
                }
                name = finishNode(factory.NewQualifiedName(name, right), pos);
            }
            while (token == Kind.PrivateIdentifier)
            {
                scanner.ReScanHashToken();
                nextTokenJSDoc();
                name = finishNode(factory.NewQualifiedName(name, parseIdentifier()), pos);
            }
            return name;
        }
        return null;
    }

    internal (string kind, bool ok) parseJSDocLinkPrefix()
    {
        skipWhitespaceOrAsterisk();
        if (token == Kind.OpenBraceToken && nextTokenJSDoc() == Kind.AtToken && tokenIsIdentifierOrKeyword(nextTokenJSDoc()))
        {
            var kind = scanner.TokenValue();
            if (isJSDocLinkTag(kind))
            {
                return (kind, true);
            }
        }
        return ("NONE", false);
    }

    internal static bool isJSDocLinkTag(string kind) => kind == "link" || kind == "linkcode" || kind == "linkplain";

    internal Node parseUnknownTag(int start, Node tagName, int indent, string indentText) =>
        finishNode(factory.NewJSDocUnknownTag(tagName, parseTrailingTagComments(start, nodePos(), indent, indentText)), start);

    internal Node tryParseTypeExpression()
    {
        skipWhitespaceOrAsterisk();
        // An inline link starts the tag's description, not a type annotation.
        if (token == Kind.OpenBraceToken && lookAhead(static p => !p.parseJSDocLinkPrefix().ok))
        {
            return parseJSDocTypeExpression(false /*mayOmitBraces*/);
        }
        else
        {
            return null;
        }
    }

    internal (Node name, bool isBracketed) parseBracketNameInPropertyAndParamTag(PropertyLikeParse target)
    {
        // Looking for something like '[foo]', 'foo', '[foo.bar]' or 'foo.bar'
        var isBracketed = parseOptionalJsdoc(Kind.OpenBracketToken);
        if (isBracketed)
        {
            skipWhitespace();
        }
        // a markdown-quoted name: `arg` is not legal jsdoc, but occurs in the wild
        var isBackquoted = parseOptionalJsdoc(Kind.BacktickToken);
        var name = parseJSDocEntityName(target == PropertyLikeParse.Parameter ? null : Diagnostics.Identifier_expected);
        if (isBackquoted)
        {
            parseExpectedTokenJSDoc(Kind.BacktickToken);
        }
        if (isBracketed)
        {
            skipWhitespace();
            // May have an optional default, e.g. '[foo = 42]'
            if (parseOptionalToken(Kind.EqualsToken) != null)
            {
                parseExpression();
            }

            parseExpected(Kind.CloseBracketToken);
        }

        return (name, isBracketed);
    }

    internal static bool isObjectOrObjectArrayTypeReference(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ObjectKeyword:
                return true;
            case Kind.ArrayType:
                return isObjectOrObjectArrayTypeReference(node.AsArrayTypeNode().ElementType);
            default:
                if (IsTypeReferenceNode(node))
                {
                    var @ref = node.AsTypeReferenceNode();
                    return IsIdentifier(@ref.TypeName) && @ref.TypeName.Text() == "Object" && @ref.TypeArguments == null;
                }
                return false;
        }
    }

    internal Node parseParameterOrPropertyTag(int start, Node tagName, PropertyLikeParse target, int indent)
    {
        var typeExpression = tryParseTypeExpression();
        var isNameFirst = typeExpression == null;
        skipWhitespaceOrAsterisk();

        var (name, isBracketed) = parseBracketNameInPropertyAndParamTag(target);
        var indentText = skipWhitespaceOrAsterisk();

        if (isNameFirst)
        {
            typeExpression = tryParseTypeExpression();
        }

        var comment = parseTrailingTagComments(start, nodePos(), indent, indentText);

        var nestedTypeLiteral = parseNestedTypeLiteral(typeExpression, name, target, indent);
        if (nestedTypeLiteral != null)
        {
            typeExpression = nestedTypeLiteral;
            isNameFirst = true;
        }
        Node result; /* JSDocPropertyTag | JSDocParameterTag */
        var kind = target == PropertyLikeParse.Property ? Kind.JSDocPropertyTag : Kind.JSDocParameterTag;
        result = factory.NewJSDocParameterOrPropertyTag(kind, tagName, name, isBracketed, typeExpression, isNameFirst, comment);
        return finishNode(result, start);
    }

    internal Node parseNestedTypeLiteral(Node typeExpression, Node name, PropertyLikeParse target, int indent)
    {
        if (typeExpression != null && isObjectOrObjectArrayTypeReference(typeExpression.Type()))
        {
            var pos = nodePos();
            List<Node> children = null;
            while (true)
            {
                var state = mark();
                var child = parseChildParameterOrPropertyTag(target, indent, name);
                if (child == null)
                {
                    rewind(state);
                    break;
                }
                switch (child.Kind)
                {
                    case Kind.JSDocParameterTag:
                    case Kind.JSDocPropertyTag:
                        children ??= new List<Node>();
                        children.Add(child);
                        break;
                    case Kind.JSDocTemplateTag:
                        parseErrorAtRange(child.TagName().Loc, Diagnostics.A_JSDoc_template_tag_may_not_follow_a_typedef_callback_or_overload_tag);
                        break;
                }
            }
            if (children != null)
            {
                var literal = finishNode(factory.NewJSDocTypeLiteral(children.ToArray(), typeExpression.Type().Kind == Kind.ArrayType), pos);
                return finishNode(factory.NewJSDocTypeExpression(literal), pos);
            }
        }
        return null;
    }

    internal Node parseReturnTag(List<Node> previousTags, int start, Node tagName, int indent, string indentText)
    {
        if (someTag(previousTags, Kind.JSDocReturnTag))
        {
            parseErrorAt(tagName.Pos(), scanner.TokenStart(), Diagnostics.X_0_tag_already_specified, tagName.Text());
        }

        var typeExpression = tryParseTypeExpression();
        return finishNode(factory.NewJSDocReturnTag(tagName, typeExpression, parseTrailingTagComments(start, nodePos(), indent, indentText)), start);
    }

    /// <summary>Go: <c>core.Some(previousTags, ast.IsJSDocReturnTag)</c> / <c>ast.IsJSDocTypeTag</c>.</summary>
    private static bool someTag(List<Node> tags, Kind kind)
    {
        if (tags == null)
        {
            return false;
        }
        foreach (var tag in tags)
        {
            if (tag.Kind == kind)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>pass indent=-1 to skip parsing trailing comments (as when a type tag is nested in a typedef)</summary>
    internal Node parseTypeTag(List<Node> previousTags, int start, Node tagName, int indent, string indentText)
    {
        if (someTag(previousTags, Kind.JSDocTypeTag))
        {
            parseErrorAt(tagName.Pos(), scanner.TokenStart(), Diagnostics.X_0_tag_already_specified, tagName.Text());
        }

        var typeExpression = parseJSDocTypeExpression(true);
        NodeList comments = null;
        if (indent != -1)
        {
            comments = parseTrailingTagComments(start, nodePos(), indent, indentText);
        }
        return finishNode(factory.NewJSDocTypeTag(tagName, typeExpression, comments), start);
    }

    internal Node parseSeeTag(int start, Node tagName, int indent, string indentText)
    {
        var hasNameReference = isIdentifier() && !scanner.Window()[scanner.TokenEnd()..].StartsWith("://", StringComparison.Ordinal) ||
            token == Kind.OpenBraceToken && lookAhead(static p => p.nextTokenIsIdentifierOrKeyword());
        Node nameExpression = null;
        if (hasNameReference)
        {
            nameExpression = parseJSDocNameReference();
        }
        var comments = parseTrailingTagComments(start, nodePos(), indent, indentText);
        return finishNode(factory.NewJSDocSeeTag(tagName, nameExpression, comments), start);
    }

    internal Node parseImplementsTag(int start, Node tagName, int margin, string indentText)
    {
        var className = parseJSDocHeritageTypeReference();
        return finishNode(factory.NewJSDocImplementsTag(tagName, className, parseTrailingTagComments(start, nodePos(), margin, indentText)), start);
    }

    internal Node parseAugmentsTag(int start, Node tagName, int margin, string indentText)
    {
        var className = parseJSDocHeritageTypeReference();
        return finishNode(factory.NewJSDocAugmentsTag(tagName, className, parseTrailingTagComments(start, nodePos(), margin, indentText)), start);
    }

    internal Node parseSatisfiesTag(int start, Node tagName, int margin, string indentText)
    {
        var typeExpression = parseJSDocTypeExpression(false);
        var comments = parseTrailingTagComments(start, nodePos(), margin, indentText);
        return finishNode(factory.NewJSDocSatisfiesTag(tagName, typeExpression, comments), start);
    }

    internal Node parseThrowsTag(int start, Node tagName, int margin, string indentText)
    {
        var typeExpression = tryParseTypeExpression();
        var comment = parseTrailingTagComments(start, nodePos(), margin, indentText);
        return finishNode(factory.NewJSDocThrowsTag(tagName, typeExpression, comment), start);
    }

    internal Node parseImportTag(int start, Node tagName, int margin, string indentText)
    {
        var afterImportTagPos = scanner.TokenFullStart();

        Node identifier = null;
        if (isIdentifier())
        {
            identifier = parseIdentifier();
        }

        var importClause = tryParseImportClause(identifier, afterImportTagPos, Kind.TypeKeyword, true /*skipJSDocLeadingAsterisks*/);
        var moduleSpecifier = parseModuleSpecifier();
        var attributes = tryParseImportAttributes();

        var comments = parseTrailingTagComments(start, nodePos(), margin, indentText);
        return finishNode(factory.NewJSDocImportTag(tagName, importClause, moduleSpecifier, attributes, comments), start);
    }

    internal Node parseJSDocHeritageTypeReference()
    {
        var usedBrace = parseOptional(Kind.OpenBraceToken);
        var pos = nodePos();
        var typeName = parseJSDocIdentifierName(Diagnostics.Identifier_expected);
        while (parseOptional(Kind.DotToken))
        {
            var name = parseJSDocIdentifierName(Diagnostics.Identifier_expected);
            typeName = finishNode(factory.NewQualifiedName(typeName, name), pos);
        }
        scanner.SetSkipJSDocLeadingAsterisks(true);
        var typeArguments = parseTypeArguments();
        scanner.SetSkipJSDocLeadingAsterisks(false);
        var node = finishNode(factory.NewTypeReferenceNode(typeName, typeArguments), pos);
        if (usedBrace)
        {
            skipWhitespace();
            parseExpected(Kind.CloseBraceToken);
        }
        return node;
    }

    internal Node parseSimpleTag(int start, Func<Parser, Node, NodeList, Node> createTag, Node tagName, int margin, string indentText) =>
        finishNode(createTag(this, tagName, parseTrailingTagComments(start, nodePos(), margin, indentText)), start);

    internal Node parseThisTag(int start, Node tagName, int margin, string indentText)
    {
        var typeExpression = parseJSDocTypeExpression(true);
        skipWhitespace();
        var result = factory.NewJSDocThisTag(tagName, typeExpression, parseTrailingTagComments(start, nodePos(), margin, indentText));
        return finishNode(result, start);
    }

    internal Node parseJSDocTypeNameWithNamespace(bool nested)
    {
        var start = scanner.TokenStart();
        if (!tokenIsIdentifierOrKeyword(token))
        {
            return null;
        }
        var typeNameOrNamespaceName = parseJSDocIdentifierName(null);
        if (parseOptionalJsdoc(Kind.DotToken))
        {
            var body = parseJSDocTypeNameWithNamespace(true /*nested*/);
            var jsDocNamespaceNode = factory.NewModuleDeclaration(
                null, /*modifiers*/
                Kind.NamespaceKeyword, /*keyword*/
                typeNameOrNamespaceName,
                null, /*attributes*/
                body);
            if (nested)
            {
                jsDocNamespaceNode.Flags |= NodeFlags.NestedNamespace;
            }
            return finishNode(jsDocNamespaceNode, start);
        }
        if (nested)
        {
            typeNameOrNamespaceName.Flags |= NodeFlags.IdentifierIsInJSDocNamespace;
        }
        return typeNameOrNamespaceName;
    }

    internal Node parseTypedefTag(int start, Node tagName, int indent, string indentText)
    {
        var typeExpression = tryParseTypeExpression();
        skipWhitespaceOrAsterisk();
        var fullName = parseJSDocTypeNameWithNamespace(false /*nested*/);
        if (fullName == null)
        {
            fullName = parseJSDocIdentifierName(Diagnostics.Identifier_expected);
        }
        skipWhitespace();
        var comment = parseTagComments(indent, null);

        var end = -1;
        var hasChildren = false;
        if (typeExpression == null || isObjectOrObjectArrayTypeReference(typeExpression.Type()))
        {
            Node child;
            JSDocTypeTag childTypeTag = null;
            List<Node> jsdocPropertyTags = null;
            while (true)
            {
                var state = mark();
                child = parseChildPropertyTag(indent);
                if (child == null)
                {
                    rewind(state);
                    break;
                }
                hasChildren = true;
                switch (child.Kind)
                {
                    case Kind.JSDocTemplateTag:
                        parseErrorAtRange(child.TagName().Loc, Diagnostics.A_JSDoc_template_tag_may_not_follow_a_typedef_callback_or_overload_tag);
                        break;
                    case Kind.JSDocTypeTag:
                        if (childTypeTag == null)
                        {
                            childTypeTag = child.AsJSDocTypeTag();
                        }
                        else
                        {
                            var lastError = parseErrorAtCurrentToken(Diagnostics.A_JSDoc_typedef_comment_may_not_contain_multiple_type_tags);
                            if (lastError != null)
                            {
                                var related = NewDiagnostic(null, CoreUtil.NewTextRange(0, 0), Diagnostics.The_tag_was_first_specified_here);
                                lastError.AddRelatedInfo(related);
                            }
                        }
                        break;
                    default:
                        jsdocPropertyTags ??= new List<Node>();
                        jsdocPropertyTags.Add(child);
                        break;
                }
            }
            if (hasChildren)
            {
                var isArrayType = typeExpression != null && typeExpression.Type().Kind == Kind.ArrayType;
                var jsdocTypeLiteral = factory.NewJSDocTypeLiteral(jsdocPropertyTags?.ToArray(), isArrayType);
                if (childTypeTag != null && childTypeTag.TypeExpression != null && !isObjectOrObjectArrayTypeReference(childTypeTag.TypeExpression.Type()))
                {
                    typeExpression = childTypeTag.TypeExpression;
                }
                else
                {
                    // !!! This differs from Strada but prevents a crash
                    var pos = start;
                    if (jsdocPropertyTags != null && jsdocPropertyTags.Count > 0)
                    {
                        pos = jsdocPropertyTags[0].Pos();
                    }
                    typeExpression = finishNode(jsdocTypeLiteral, pos);
                }
                end = typeExpression.End();
            }
        }

        // Only include the characters between the name end and the next token if a comment was actually parsed out - otherwise it's just whitespace
        if (end == -1)
        {
            if (hasChildren && typeExpression != null)
            {
                end = typeExpression.End();
            }
            else if (comment != null)
            {
                end = nodePos();
            }
            else if (fullName != null)
            {
                end = fullName.End();
            }
            else if (typeExpression != null)
            {
                end = typeExpression.End();
            }
            else
            {
                end = tagName.End();
            }
        }

        if (comment == null)
        {
            comment = parseTrailingTagComments(start, end, indent, indentText);
        }

        var typedefTag = finishNodeWithEnd(factory.NewJSDocTypedefTag(tagName, typeExpression, fullName, comment), start, end);
        if (typeExpression != null)
        {
            typeExpression.Parent = typedefTag; // forcibly overwrite parent potentially set by inner type expression parse
        }
        return typedefTag;
    }

    internal NodeList parseCallbackTagParameters(int indent)
    {
        Node child;
        List<Node> parameters = null;
        var pos = nodePos();
        while (true)
        {
            var state = mark();
            child = parseChildParameterOrPropertyTag(PropertyLikeParse.CallbackParameter, indent, null);
            if (child == null)
            {
                rewind(state);
                break;
            }
            if (child.Kind == Kind.JSDocTemplateTag)
            {
                parseErrorAtRange(child.TagName().Loc, Diagnostics.A_JSDoc_template_tag_may_not_follow_a_typedef_callback_or_overload_tag);
            }
            else
            {
                parameters ??= new List<Node>();
                parameters.Add(child);
            }
        }
        return newNodeList(CoreUtil.NewTextRange(pos, nodePos()), parameters?.ToArray());
    }

    internal Node parseJSDocSignature(int start, int indent)
    {
        var parameters = parseCallbackTagParameters(indent);
        Node returnTag = null;
        var state = mark();
        if (parseOptionalJsdoc(Kind.AtToken))
        {
            var tag = parseTag(null, indent);
            if (tag.Kind == Kind.JSDocReturnTag)
            {
                returnTag = tag;
            }
        }
        if (returnTag == null)
        {
            rewind(state);
        }
        return finishNode(factory.NewJSDocSignature(null, parameters, returnTag), start);
    }

    internal Node parseCallbackTag(int start, Node tagName, int indent, string indentText)
    {
        var fullName = parseJSDocTypeNameWithNamespace(false /*nested*/);
        if (fullName == null)
        {
            fullName = parseJSDocIdentifierName(Diagnostics.Identifier_expected);
        }
        skipWhitespace();
        var comment = parseTagComments(indent, null);
        var typeExpression = parseJSDocSignature(nodePos(), indent);
        if (comment == null)
        {
            comment = parseTrailingTagComments(start, nodePos(), indent, indentText);
        }
        int end;
        if (comment != null)
        {
            end = nodePos();
        }
        else
        {
            end = typeExpression.End();
        }
        return finishNodeWithEnd(factory.NewJSDocCallbackTag(tagName, typeExpression, fullName, comment), start, end);
    }

    internal Node parseOverloadTag(int start, Node tagName, int indent, string indentText)
    {
        skipWhitespace();
        var comment = parseTagComments(indent, null);
        var typeExpression = parseJSDocSignature(start, indent);
        if (comment == null)
        {
            comment = parseTrailingTagComments(start, nodePos(), indent, indentText);
        }
        int end;
        if (comment != null)
        {
            end = nodePos();
        }
        else
        {
            end = typeExpression.End();
        }
        return finishNodeWithEnd(factory.NewJSDocOverloadTag(tagName, typeExpression, comment), start, end);
    }

    internal static bool textsEqual(Node a, Node b)
    {
        while (!IsIdentifier(a) || !IsIdentifier(b))
        {
            if (!IsIdentifier(a) && !IsIdentifier(b) && a.AsQualifiedName().Right.Text() == b.AsQualifiedName().Right.Text())
            {
                a = a.AsQualifiedName().Left;
                b = b.AsQualifiedName().Left;
            }
            else
            {
                return false;
            }
        }
        return a.Text() == b.Text();
    }

    internal Node parseChildPropertyTag(int indent) => parseChildParameterOrPropertyTag(PropertyLikeParse.Property, indent, null);

    internal Node parseChildParameterOrPropertyTag(PropertyLikeParse target, int indent, Node name)
    {
        var canParseTag = true;
        var seenAsterisk = false;
        while (true)
        {
            switch (nextTokenJSDoc())
            {
                case Kind.AtToken:
                    if (canParseTag && scanner.CanFollowJSDocAt())
                    {
                        var child = tryParseChildTag(target, indent);
                        if (child != null && name != null &&
                            (child.Kind == Kind.JSDocParameterTag || child.Kind == Kind.JSDocPropertyTag) &&
                            !NodeIsMissing(child.Name()) &&
                            (IsIdentifier(child.Name()) || !textsEqual(name, child.Name().AsQualifiedName().Left)))
                        {
                            return null;
                        }
                        return child;
                    }
                    seenAsterisk = false;
                    break;
                case Kind.NewLineTrivia:
                    canParseTag = true;
                    seenAsterisk = false;
                    break;
                case Kind.AsteriskToken:
                    if (seenAsterisk)
                    {
                        canParseTag = false;
                    }
                    seenAsterisk = true;
                    break;
                case Kind.Identifier:
                    canParseTag = false;
                    break;
                case Kind.EndOfFile:
                    return null;
            }
        }
    }

    internal Node tryParseChildTag(PropertyLikeParse target, int indent)
    {
        if (token != Kind.AtToken)
        {
            throw new InvalidOperationException("should only be called when at @");
        }
        var start = scanner.TokenFullStart();
        nextTokenJSDoc();

        var tagName = parseJSDocIdentifierName(Diagnostics.Identifier_expected);
        var indentText = skipWhitespaceOrAsterisk();
        PropertyLikeParse t = 0;
        switch (tagName.Text())
        {
            case "type":
                if (target == PropertyLikeParse.Property)
                {
                    return parseTypeTag(null, start, tagName, -1, "");
                }
                break;
            case "prop":
            case "property":
                t = PropertyLikeParse.Property;
                break;
            case "arg":
            case "argument":
            case "param":
                t = PropertyLikeParse.Parameter | PropertyLikeParse.CallbackParameter;
                break;
            case "template":
                return parseTemplateTag(start, tagName, indent, indentText);
            case "this":
                return parseThisTag(start, tagName, indent, indentText);
            default:
                return null;
        }
        if ((target & t) == 0)
        {
            return null;
        }
        return parseParameterOrPropertyTag(start, tagName, target, indent);
    }

    internal Node parseTemplateTagTypeParameter()
    {
        var typeParameterPos = nodePos();
        var isBracketed = parseOptionalJsdoc(Kind.OpenBracketToken);
        if (isBracketed)
        {
            skipWhitespace();
        }

        var modifiers = parseModifiersEx(false, true /*permitConstAsModifier*/, false);
        var name = parseJSDocIdentifierName(Diagnostics.Unexpected_token_A_type_parameter_name_was_expected_without_curly_braces);
        Node defaultType = null;
        if (isBracketed)
        {
            skipWhitespace();
            parseExpected(Kind.EqualsToken);
            var saveContextFlags = contextFlags;
            setContextFlags(NodeFlags.JSDoc, true);
            defaultType = parseJSDocType();
            contextFlags = saveContextFlags;
            parseExpected(Kind.CloseBracketToken);
        }

        if (NodeIsMissing(name))
        {
            return null;
        }
        return finishNode(factory.NewTypeParameterDeclaration(modifiers, name, null /*constraint*/, null /*expression*/, defaultType), typeParameterPos);
    }

    internal NodeList parseTemplateTagTypeParameters()
    {
        // Go: typeParameters := ast.TypeParameterList{} (zero Loc; Nodes appended).
        var nodes = rentNodeList();
        do
        {
            skipWhitespace();
            var node = parseTemplateTagTypeParameter();
            if (node != null)
            {
                nodes.Add(node);
            }
            skipWhitespaceOrAsterisk();
        } while (parseOptionalJsdoc(Kind.CommaToken)); // do-while loop
        var typeParameters = new NodeList();
        typeParameters.Nodes = toArrayAndReturn(nodes);
        return typeParameters;
    }

    internal Node parseTemplateTag(int start, Node tagName, int indent, string indentText)
    {
        // The template tag looks like one of the following:
        //   @template T,U,V
        //   @template {Constraint} T
        //
        // According to the [closure docs](https://github.com/google/closure-compiler/wiki/Generic-Types#multiple-bounded-template-types):
        //   > Multiple bounded generics cannot be declared on the same line. For the sake of clarity, if multiple templates share the same
        //   > type bound they must be declared on separate lines.
        //
        // TODO: Determine whether we should enforce this in the checker.
        // TODO: Consider moving the `constraint` to the first type parameter as we could then remove `getEffectiveConstraintOfTypeParameter`.
        // TODO: Consider only parsing a single type parameter if there is a constraint.
        Node constraint = null;
        if (token == Kind.OpenBraceToken)
        {
            constraint = parseJSDocTypeExpression(false);
        }
        var typeParameters = parseTemplateTagTypeParameters();
        var result = factory.NewJSDocTemplateTag(tagName, constraint, typeParameters, parseTrailingTagComments(start, nodePos(), indent, indentText));
        return finishNode(result, start);
    }

    internal bool parseOptionalJsdoc(Kind t)
    {
        if (token == t)
        {
            nextTokenJSDoc();
            return true;
        }
        return false;
    }

    internal Node parseJSDocEntityName(Message diagnosticMessage)
    {
        var entity = parseJSDocIdentifierName(diagnosticMessage);
        if (parseOptional(Kind.OpenBracketToken))
        {
            parseExpected(Kind.CloseBracketToken);
            // Note that y[] is accepted as an entity name, but the postfix brackets are not saved for checking.
            // Technically usejsdoc.org requires them for specifying a property of a type equivalent to Array<{ x: ...}>
            // but it's not worth it to enforce that restriction.
        }
        while (parseOptional(Kind.DotToken))
        {
            var name = parseJSDocIdentifierName(Diagnostics.Identifier_expected);
            if (parseOptional(Kind.OpenBracketToken))
            {
                parseExpected(Kind.CloseBracketToken);
            }
            var pos = entity.Pos();
            entity = finishNode(factory.NewQualifiedName(entity, name), pos);
        }
        return entity;
    }

    internal Node parseJSDocIdentifierName(Message diagnosticMessage)
    {
        if (!tokenIsIdentifierOrKeyword(token))
        {
            if (diagnosticMessage != null)
            {
                parseErrorAtCurrentToken(diagnosticMessage);
            }
            else if (isReservedWord(token))
            {
                parseErrorAtCurrentToken(Diagnostics.Identifier_expected_0_is_a_reserved_word_that_cannot_be_used_here, scanner.TokenText());
            }
            return finishNode(newIdentifier(""), nodePos());
        }
        var pos = scanner.TokenStart();
        var end = scanner.TokenEnd();
        var text = scanner.TokenValue();
        nextTokenJSDoc();
        return finishNodeWithEnd(newIdentifier(text), pos, end);
    }
}

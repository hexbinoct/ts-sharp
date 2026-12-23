// Ported from TypeScript v7.1.2: tsc/internal/ls/jsdoc_snippet.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Formatting;
using TsSharp.JsNum;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Flags = TsSharp.NodeBuilding.Flags;
using Kind = TsSharp.Ast.Kind;
using LspCompletionItem = TsSharp.Lsp.LsProto.CompletionItem;
using LspCompletionList = TsSharp.Lsp.LsProto.CompletionList;
using NodeFactory = TsSharp.Ast.NodeFactory;
using Range = TsSharp.Lsp.LsProto.Range;
using Signature = TsSharp.Checking.Signature;
using SignatureKind = TsSharp.Checking.SignatureKind;
using SymbolTable = TsSharp.Ast.SymbolTable;
using Type = TsSharp.Checking.Type;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.LanguageServices;

// UTF16: every white space character is one UTF-16 code unit, so these functions step by char where Go decodes runes.

internal sealed class commentOwnerInfo(Node commentOwner, Node[] parameters = null, bool hasReturn = false)
{
    public readonly Node commentOwner = commentOwner;
    public readonly Node[] parameters = parameters ?? [];
    public readonly bool hasReturn = hasReturn;
}

public sealed partial class LanguageService
{
    private CompletionList getJSDocSnippetCompletion(Context ctx, SourceFile file, int position)
    {
        if (UserPreferences().CompleteJSDocs.IsFalse())
        {
            return null;
        }
        if (!isPotentiallyValidJSDocSnippetCompletionPosition(file, position))
        {
            return null;
        }
        string newLine = FormatOptions().NewLineCharacter;
        if (string.IsNullOrEmpty(newLine))
        {
            newLine = "\n";
        }
        // Go: docCommentTemplate, a struct with only newText.
        string insertText = getDocCommentTemplateAtPosition(file, position, UserPreferences().GenerateReturnInDocTemplate.IsTrue(), newLine);
        if (insertText == null)
        {
            return null;
        }

        InsertTextFormat? insertTextFormat = null;
        if (clientSupportsItemSnippet(ctx))
        {
            insertText = templateToSnippet(insertText, newLine);
            insertTextFormat = InsertTextFormat.Snippet;
        }

        var item = new LspCompletionItem
        {
            Label = "/** */",
            Kind = CompletionItemKind.Text,
            Detail = Diagnostics.JSDoc_comment.Localize(LocaleUtil.FromContext(ctx)),
            SortText = "\0",
            InsertTextFormat = insertTextFormat,
            TextEdit = getJSDocSnippetCompletionRange(ctx, file, position, insertText),
            CommitCharacters = clientSupportsItemCommitCharacters(ctx) ? emptyCommitCharacters : null,
        };
        return new CompletionList
        {
            IsIncomplete = false,
            Items = [new CompletionItem(item)],
        };
    }

    private TextEditOrInsertReplaceEdit? getJSDocSnippetCompletionRange(Context ctx, SourceFile file, int position, string newText)
    {
        string text = file.Text();
        int lineStart = FormatUtil.GetLineStartPositionForPosition(position, file);
        int start = position;
        int prefixStart = getJSDocSnippetPrefixStart(text.AsSpan(lineStart, position - lineStart));
        if (prefixStart >= 0)
        {
            start = lineStart + prefixStart;
        }

        int lineEnd = getLineEndOfPosition(file, position);
        int end = position;
        int suffixEnd = getJSDocSnippetSuffixEnd(text.AsSpan(position, lineEnd - position));
        if (suffixEnd >= 0)
        {
            end += suffixEnd;
        }

        var (replacementRange, fidelity) = createLspRangeFromBounds(start, end, file);
        if (!fidelity.IsExact())
        {
            return null;
        }
        if (clientSupportsItemInsertReplace(ctx))
        {
            return new InsertReplaceEdit
            {
                NewText = newText,
                Insert = replacementRange,
                Replace = replacementRange,
            };
        }
        return new TextEdit
        {
            NewText = newText,
            Range = replacementRange,
        };
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isPotentiallyValidJSDocSnippetCompletionPosition(SourceFile file, int position)
    {
        ReadOnlySpan<char> text = file.Text();
        int lineStart = FormatUtil.GetLineStartPositionForPosition(position, file);
        if (!isJSDocSnippetPrefix(text[lineStart..position]))
        {
            return false;
        }

        int lineEnd = getLineEndOfPosition(file, position);
        return isJSDocSnippetSuffix(text[position..lineEnd]);
    }

    internal static string getDocCommentTemplateAtPosition(SourceFile sourceFile, int position, bool generateReturnInDocTemplate, string newLine)
    {
        var tokenAtPos = AstNavUtil.GetTokenAtPosition(sourceFile, position);
        if (tokenAtPos == null)
        {
            return null;
        }

        var existingDocComment = FindAncestor(tokenAtPos, IsJSDoc);
        var (docCommentEnd, hasDocCommentAtPosition, hasClosingDocCommentAtPosition) = getDocCommentEndAtPosition(sourceFile, position);
        bool isInEmptyDocComment = existingDocComment != null || hasDocCommentAtPosition;
        if (isNonEmptyJSDoc(existingDocComment) && hasDocCommentAtPosition && !hasClosingDocCommentAtPosition)
        {
            string reparseText = string.Concat(sourceFile.Text().AsSpan(0, position), " */", sourceFile.Text().AsSpan(position));
            var reparse = Parsing.ParserUtil.ParseSourceFile(sourceFile.ParseOptions(), reparseText, sourceFile.ScriptKind);
            return getDocCommentTemplateAtPosition(reparse, position, generateReturnInDocTemplate, newLine);
        }
        if (isNonEmptyJSDoc(existingDocComment))
        {
            return null;
        }
        if (existingDocComment == null && hasDocCommentAtPosition)
        {
            tokenAtPos = AstNavUtil.GetTokenAtPosition(sourceFile, skipWhitespace(sourceFile.Text(), docCommentEnd));
            if (tokenAtPos == null)
            {
                return null;
            }
        }
        int tokenStart = AstNavUtil.GetStartOfNode(tokenAtPos, sourceFile, false /*includeJSDoc*/);
        if (!isInEmptyDocComment && tokenStart < position)
        {
            return null;
        }

        var commentOwnerInfo = getCommentOwnerInfo(tokenAtPos, generateReturnInDocTemplate);
        if (commentOwnerInfo == null)
        {
            return null;
        }

        var commentOwner = commentOwnerInfo.commentOwner;
        var jsDocs = commentOwner.JSDoc(sourceFile) ?? [];
        var lastJSDoc = jsDocs.Length > 0 ? jsDocs[^1] : null;
        int commentOwnerStart = AstNavUtil.GetStartOfNode(commentOwner, sourceFile, false /*includeJSDoc*/);
        if (commentOwnerStart < position ||
            lastJSDoc != null && existingDocComment != null && lastJSDoc != existingDocComment)
        {
            return null;
        }

        string indentation = getIndentationStringAtPosition(sourceFile, position);
        string tags = parameterDocComments(commentOwnerInfo.parameters, IsSourceFileJS(sourceFile), indentation, newLine);
        if (commentOwnerInfo.hasReturn)
        {
            tags += returnsDocComment(indentation, newLine);
        }

        if (tags != "" && !hasJSDocTags(commentOwner, sourceFile))
        {
            string preamble = "/**" + newLine + indentation + " * ";
            string endLine = "";
            if (tokenStart == position)
            {
                endLine = newLine + indentation;
            }
            return preamble + newLine + tags + indentation + " */" + endLine;
        }
        return "/** */";
    }

    internal static (int end, bool ok, bool hasClosing) getDocCommentEndAtPosition(SourceFile file, int position)
    {
        ReadOnlySpan<char> text = file.Text();
        int lineStart = FormatUtil.GetLineStartPositionForPosition(position, file);
        int lineEnd = getLineEndOfPosition(file, position);
        if (!trimRightSingleLineWhitespace(text[lineStart..position]).EndsWith("/**"))
        {
            return (0, false, false);
        }
        int suffixEnd = getJSDocSnippetSuffixEnd(text[position..lineEnd]);
        return (position + Math.Max(suffixEnd, 0), true, suffixEnd >= 0);
    }

    internal static int skipWhitespace(ReadOnlySpan<char> text, int position)
    {
        while (position < text.Length && StringUtil.IsWhiteSpaceLike(text[position]))
        {
            position++;
        }
        return position;
    }

    internal static commentOwnerInfo getCommentOwnerInfo(Node tokenAtPos, bool generateReturnInDocTemplate)
    {
        for (var node = tokenAtPos; node != null; node = node.Parent)
        {
            var (info, quit) = getCommentOwnerInfoWorker(node, generateReturnInDocTemplate);
            if (info != null || quit)
            {
                return info;
            }
        }
        return null;
    }

    internal static (commentOwnerInfo info, bool quit) getCommentOwnerInfoWorker(Node commentOwner, bool generateReturnInDocTemplate)
    {
        if (commentOwner == null)
        {
            return (null, false);
        }
        switch (commentOwner.Kind)
        {
            case Kind.FunctionDeclaration or Kind.FunctionExpression or Kind.MethodDeclaration or Kind.Constructor or Kind.MethodSignature or Kind.ArrowFunction:
                return (new commentOwnerInfo(commentOwner, commentOwner.Parameters(), hasReturn(commentOwner, generateReturnInDocTemplate)), false);
            case Kind.PropertyAssignment:
                return getCommentOwnerInfoWorker(commentOwner.AsPropertyAssignment().Initializer, generateReturnInDocTemplate);
            case Kind.ClassDeclaration or Kind.InterfaceDeclaration or Kind.EnumDeclaration or Kind.EnumMember or Kind.TypeAliasDeclaration:
                return (new commentOwnerInfo(commentOwner), false);
            case Kind.PropertySignature:
                if (commentOwner.AsPropertySignatureDeclaration().Type is { } typeNode && IsFunctionTypeNode(typeNode))
                {
                    return (new commentOwnerInfo(commentOwner, typeNode.Parameters(), hasReturn(typeNode, generateReturnInDocTemplate)), false);
                }
                return (new commentOwnerInfo(commentOwner), false);
            case Kind.VariableStatement:
            {
                var declarations = commentOwner.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes;
                if (declarations.Length == 1)
                {
                    if (getRightHandSideOfAssignment(declarations[0].AsVariableDeclaration().Initializer) is { } host)
                    {
                        return (new commentOwnerInfo(commentOwner, host.Parameters(), hasReturn(host, generateReturnInDocTemplate)), false);
                    }
                }
                return (new commentOwnerInfo(commentOwner), false);
            }
            case Kind.SourceFile:
                return (null, true);
            case Kind.ModuleDeclaration:
                if (commentOwner.Parent.Kind == Kind.ModuleDeclaration)
                {
                    return (null, false);
                }
                return (new commentOwnerInfo(commentOwner), false);
            case Kind.ExpressionStatement:
                return getCommentOwnerInfoWorker(commentOwner.AsExpressionStatement().Expression, generateReturnInDocTemplate);
            case Kind.BinaryExpression:
                var right = commentOwner.AsBinaryExpression().Right;
                if (GetAssignmentDeclarationKind(commentOwner) == JSDeclarationKind.None)
                {
                    return (null, true);
                }
                if (IsFunctionLike(right))
                {
                    return (new commentOwnerInfo(commentOwner, right.Parameters(), hasReturn(right, generateReturnInDocTemplate)), false);
                }
                return (new commentOwnerInfo(commentOwner), false);
            case Kind.PropertyDeclaration:
                if (commentOwner.AsPropertyDeclaration().Initializer is { } initializer && IsFunctionExpressionOrArrowFunction(initializer))
                {
                    return (new commentOwnerInfo(commentOwner, initializer.Parameters(), hasReturn(initializer, generateReturnInDocTemplate)), false);
                }
                break;
        }
        return (null, false);
    }

    internal static bool hasReturn(Node node, bool generateReturnInDocTemplate)
    {
        if (!generateReturnInDocTemplate)
        {
            return false;
        }
        if (IsFunctionTypeNode(node))
        {
            return true;
        }
        if (IsArrowFunction(node))
        {
            if (node.Body() is { } body && IsExpression(body))
            {
                return true;
            }
        }
        return IsFunctionLikeDeclaration(node) && node.Body() != null && IsBlock(node.Body()) && ForEachReturnStatement(node.Body(), static _ => true);
    }

    internal static Node getRightHandSideOfAssignment(Node rightHandSide)
    {
        if (rightHandSide == null)
        {
            return null;
        }
        while (rightHandSide.Kind == Kind.ParenthesizedExpression)
        {
            rightHandSide = rightHandSide.AsParenthesizedExpression().Expression;
        }
        switch (rightHandSide.Kind)
        {
            case Kind.FunctionExpression or Kind.ArrowFunction:
                return rightHandSide;
            case Kind.ClassExpression:
                foreach (var member in rightHandSide.Members() ?? [])
                {
                    if (IsConstructorDeclaration(member))
                    {
                        return member;
                    }
                }
                return null;
            default:
                return null;
        }
    }

    internal static string parameterDocComments(Node[] parameters, bool isJavaScriptFile, string indentation, string newLine)
    {
        if (parameters.Length == 0)
        {
            return "";
        }
        var b = new StringBuilder();
        for (int i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            string paramType = "";
            if (isJavaScriptFile)
            {
                paramType = parameter.AsParameterDeclaration().DotDotDotToken != null ? "{...any} " : "{any} ";
            }
            b.Append(indentation).Append(" * @param ").Append(paramType);
            if (IsIdentifier(parameter.Name()))
            {
                b.Append(parameter.Name().Text());
            }
            else
            {
                b.Append("param").Append(i);
            }
            b.Append(newLine);
        }
        return b.ToString();
    }

    internal static string returnsDocComment(string indentation, string newLine) => indentation + " * @returns" + newLine;

    internal static string getIndentationStringAtPosition(SourceFile sourceFile, int position)
    {
        string text = sourceFile.Text();
        int lineStart = FormatUtil.GetLineStartPositionForPosition(position, sourceFile);
        int pos = lineStart;
        while (pos < position && StringUtil.IsWhiteSpaceSingleLine(text[pos]))
        {
            pos++;
        }
        return text[lineStart..pos];
    }

    internal static bool isNonEmptyJSDoc(Node jsdoc)
    {
        if (jsdoc == null)
        {
            return false;
        }
        var data = jsdoc.AsJSDoc();
        return data.Comment is { Nodes.Length: > 0 } || data.Tags is { Nodes.Length: > 0 };
    }

    internal static bool hasJSDocTags(Node node, SourceFile file) =>
        node.JSDoc(file) is { Length: > 0 } jsdocs && jsdocs[^1].AsJSDoc().Tags is { Nodes.Length: > 0 };

    internal static string templateToSnippet(string template, string newLine)
    {
        if (template == "/** */")
        {
            return "/**" + newLine + " * $0" + newLine + " */";
        }

        int snippetIndex = 1;
        var lines = escapeSnippetText(template).Split(newLine);
        stripJSDocTemplateIndentation(lines);
        transformJSDocTemplateLines(lines, ref snippetIndex);
        return string.Join(newLine, lines);
    }

    // PERF: Go joins and splits the lines again between these two.
    internal static void stripJSDocTemplateIndentation(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart(' ', '\t');
            if (trimmed.StartsWith('/'))
            {
                lines[i] = trimmed;
            }
            else if (trimmed.StartsWith('*'))
            {
                lines[i] = " " + trimmed;
            }
        }
    }

    internal static void transformJSDocTemplateLines(string[] lines, ref int snippetIndex)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (i > 0 && lines[i - 1].StartsWith("/**", StringComparison.Ordinal) && lineHasOnlyJSDocAsterisk(line))
            {
                lines[i] = line + "$0";
                continue;
            }
            lines[i] = transformJSDocParamLine(line, ref snippetIndex) ?? transformJSDocReturnsLine(line, ref snippetIndex) ?? line;
        }
    }

    internal static bool lineHasOnlyJSDocAsterisk(ReadOnlySpan<char> line)
    {
        line = line.TrimStart(" \t");
        return line.StartsWith('*') && isOnlySpacesOrTabs(line[1..]);
    }

    internal static string transformJSDocParamLine(string line, ref int snippetIndex)
    {
        string prefix = "";
        ReadOnlySpan<char> rest = line;
        if (rest.StartsWith(' '))
        {
            prefix = " ";
            rest = rest[1..];
        }
        if (!rest.StartsWith("* @param"))
        {
            return null;
        }
        rest = rest["* @param".Length..];
        if (!startsWithSingleLineWhitespace(rest))
        {
            return null;
        }
        rest = rest.TrimStart(" \t");

        ReadOnlySpan<char> typeText = default;
        if (rest.StartsWith('{'))
        {
            int closeBrace = rest.IndexOf('}');
            if (closeBrace < 0)
            {
                return null;
            }
            typeText = rest[..(closeBrace + 1)];
            rest = rest[(closeBrace + 1)..];
            if (!startsWithSingleLineWhitespace(rest))
            {
                return null;
            }
            rest = rest.TrimStart(" \t");
        }

        // Go: scanNonWhitespace
        int end = 0;
        while (end < rest.Length && !StringUtil.IsWhiteSpaceLike(rest[end]))
        {
            end++;
        }
        if (end == 0 || !isOnlySpacesOrTabs(rest[end..]))
        {
            return null;
        }
        var paramName = rest[..end];

        string type = "";
        if (typeText is "{any}" or "{*}")
        {
            type = $"{{${{{snippetIndex}:*}}}} ";
            snippetIndex++;
        }
        else if (typeText.Length != 0)
        {
            type = $" {typeText} ";
        }
        string result = $"{prefix}* @param {type}{paramName} ${{{snippetIndex}}}";
        snippetIndex++;
        return result;
    }

    internal static string transformJSDocReturnsLine(string line, ref int snippetIndex)
    {
        string prefix = "";
        ReadOnlySpan<char> rest = line;
        if (rest.StartsWith(' '))
        {
            prefix = " ";
            rest = rest[1..];
        }
        if (!rest.StartsWith("* @returns") || !isOnlySpacesOrTabs(rest["* @returns".Length..]))
        {
            return null;
        }
        string text = $"{prefix}* @returns ${{{snippetIndex}}}";
        snippetIndex++;
        return text;
    }

    internal static bool isJSDocSnippetPrefix(ReadOnlySpan<char> prefix)
    {
        var trimmed = trimRightSingleLineWhitespace(prefix);
        if (trimmed.EndsWith("/**"))
        {
            return true;
        }
        int start = skipSingleLineWhitespace(prefix, 0);
        if (start >= trimmed.Length || trimmed[start] != '/')
        {
            return false;
        }
        if (start + 3 > trimmed.Length)
        {
            return false;
        }
        return !trimmed[(start + 1)..].ContainsAnyExcept('*');
    }

    /// <summary>Returns -1 where Go returns false.</summary>
    internal static int getJSDocSnippetPrefixStart(ReadOnlySpan<char> prefix)
    {
        var trimmed = trimRightSingleLineWhitespace(prefix);
        for (int i = trimmed.Length - 1; i >= 0 && trimmed[i] == '*'; i--)
        {
            if (i > 0 && trimmed[i - 1] == '/')
            {
                return i - 1;
            }
        }
        if (trimmed.EndsWith('/'))
        {
            return trimmed.Length - 1;
        }
        return -1;
    }

    internal static bool isJSDocSnippetSuffix(ReadOnlySpan<char> suffix)
    {
        var trimmed = trimRightSingleLineWhitespace(suffix[skipSingleLineWhitespace(suffix, 0)..]);
        if (trimmed.IsEmpty)
        {
            return true;
        }
        if (!trimmed.EndsWith('/'))
        {
            return false;
        }
        return !trimmed[..^1].ContainsAnyExcept('*');
    }

    /// <summary>Returns -1 where Go returns false.</summary>
    internal static int getJSDocSnippetSuffixEnd(ReadOnlySpan<char> suffix)
    {
        int pos = skipSingleLineWhitespace(suffix, 0);
        while (pos < suffix.Length && suffix[pos] == '*')
        {
            pos++;
        }
        if (pos < suffix.Length && suffix[pos] == '/')
        {
            return pos + 1;
        }
        return -1;
    }

    internal static ReadOnlySpan<char> trimRightSingleLineWhitespace(ReadOnlySpan<char> text)
    {
        int end = text.Length;
        while (end > 0 && StringUtil.IsWhiteSpaceSingleLine(text[end - 1]))
        {
            end--;
        }
        return text[..end];
    }

    internal static int skipSingleLineWhitespace(ReadOnlySpan<char> text, int pos)
    {
        while (pos < text.Length && StringUtil.IsWhiteSpaceSingleLine(text[pos]))
        {
            pos++;
        }
        return pos;
    }

    internal static bool startsWithSingleLineWhitespace(ReadOnlySpan<char> text) =>
        text.Length > 0 && StringUtil.IsWhiteSpaceSingleLine(text[0]);

    internal static bool isOnlySpacesOrTabs(ReadOnlySpan<char> text) => !text.ContainsAnyExcept(' ', '\t');
}

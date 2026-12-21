// Ported from TypeScript v7.1.2: tsc/internal/scanner/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Scanning;

public static partial class ScannerUtil
{
    internal static bool tokenIsIdentifierOrKeyword(Kind token) => token >= Kind.Identifier;

    public static Kind IdentifierToKeywordKind(Identifier node) => lookupKeyword(node.Text);

    public static string GetSourceTextOfNodeFromSourceFile(SourceFile sourceFile, Node node, bool includeTrivia) =>
        GetTextOfNodeFromSourceText(sourceFile.Text(), node, includeTrivia);

    internal static bool isJSDocTypeExpressionOrChild(Node node)
    {
        if (AstUtil.IsJSDocTypeExpression(node))
        {
            return true;
        }
        if ((node.Flags & (NodeFlags.JSDoc | NodeFlags.Reparsed)) == 0)
        {
            return false;
        }
        for (var current = node; current != null; current = current.Parent)
        {
            if (AstUtil.IsTypeNode(current))
            {
                return true;
            }
        }
        return false;
    }

    internal static string normalizeJSDocTypeSourceText(string text)
    {
        var lineStarts = CoreUtil.ComputeECMALineStarts(text);
        if (lineStarts.Length == 1)
        {
            return stripLeadingJSDocComment(text);
        }

        var result = new StringBuilder(text.Length);
        var newLine = NewLineKind.LF.GetNewLineCharacter();
        for (var i = 0; i < lineStarts.Length; i++)
        {
            var lineStart = lineStarts[i];
            if (i > 0)
            {
                result.Append(newLine);
            }
            var lineEnd = text.Length;
            if (i + 1 < lineStarts.Length)
            {
                lineEnd = lineStarts[i + 1];
            }
            var line = trimRightLineBreaks(text.AsSpan(lineStart, lineEnd - lineStart));
            result.Append(stripLeadingJSDocComment(line));
        }
        return result.ToString();
    }

    private static ReadOnlySpan<char> trimRightLineBreaks(ReadOnlySpan<char> s)
    {
        // Go: strings.TrimRightFunc(s, stringutil.IsLineBreak) — line breaks are all BMP units.
        var end = s.Length;
        while (end > 0 && StringUtil.IsLineBreak(s[end - 1]))
        {
            end--;
        }
        return s[..end];
    }

    private static ReadOnlySpan<char> trimLeftWhiteSpaceLike(ReadOnlySpan<char> s)
    {
        // Go: strings.TrimLeftFunc(s, stringutil.IsWhiteSpaceLike) — all such characters are BMP units.
        var i = 0;
        while (i < s.Length && StringUtil.IsWhiteSpaceLike(s[i]))
        {
            i++;
        }
        return s[i..];
    }

    internal static string stripLeadingJSDocComment(ReadOnlySpan<char> line)
    {
        line = trimLeftWhiteSpaceLike(line);
        if (line.Length > 0 && line[0] == '*')
        {
            line = line[1..];
        }
        return trimLeftWhiteSpaceLike(line).ToString();
    }

    public static string GetTextOfNodeFromSourceText(string sourceText, Node node, bool includeTrivia)
    {
        if (AstUtil.NodeIsMissing(node))
        {
            return "";
        }
        var pos = node.Pos();
        if (!includeTrivia)
        {
            pos = SkipTrivia(sourceText, pos);
        }
        var text = sourceText[pos..node.End()];
        if (isJSDocTypeExpressionOrChild(node))
        {
            text = normalizeJSDocTypeSourceText(text);
        }
        if ((node.Flags & NodeFlags.ReparserTransformedLiteral) != 0)
        {
            // This is similar to `getLiteralTextOfNode` in the printer, but without the context of an `emitContext` to provide overrides
            if (AstUtil.IsStringLiteral(node))
            {
                if ((node.AsStringLiteral().TokenFlags & TokenFlags.SingleQuote) != 0)
                {
                    return "'" + text + "'";
                }
                return "\"" + text + "\"";
            }
            else if (AstUtil.IsIdentifier(node))
            {
                return node.Text();
            }
            // Only the above node kinds are currently transformed into one another by the reparser, requiring the textual remapping.
            // (Any reamppings done by emit transforms are handled by `getLiteralTextOfNode` in the printer)
            // Fail on any other kinds.
            Debug.Fail("Unexpected reparser-transformed node kind\nNode " + node.KindString() + " was unexpected."); // Go: debug.FailBadSyntaxKind
        }
        return text;
    }

    public static string GetTextOfNode(Node node) =>
        GetSourceTextOfNodeFromSourceFile(AstUtil.GetSourceFileOfNode(node), node, false /*includeTrivia*/);

    public static string GetTextOfJSDocComment(NodeList comment)
    {
        if (comment == null)
        {
            return "";
        }
        var b = new StringBuilder();
        foreach (var n in comment.Nodes)
        {
            switch (n.Kind)
            {
                case Kind.JSDocText:
                    b.Append(n.Text());
                    break;
                case Kind.JSDocLink:
                case Kind.JSDocLinkCode:
                case Kind.JSDocLinkPlain:
                    b.Append(GetTextOfNode(n));
                    break;
            }
        }
        // Go: strings.TrimRightFunc(b.String(), unicode.IsSpace)
        var end = b.Length;
        while (end > 0)
        {
            var c = b[end - 1];
            if (char.IsLowSurrogate(c) && end >= 2 && char.IsHighSurrogate(b[end - 2]))
            {
                if (!CharUtil.IsSpace(char.ConvertToUtf32(b[end - 2], c)))
                {
                    break;
                }
                end -= 2;
                continue;
            }
            if (!CharUtil.IsSpace(c))
            {
                break;
            }
            end--;
        }
        return b.ToString(0, end);
    }

    public static string DeclarationNameToString(Node name)
    {
        if (name == null || name.Pos() == name.End())
        {
            return "(Missing)";
        }
        return GetTextOfNode(name);
    }

    public static bool IsIdentifierText(string name, LanguageVariant languageVariant)
    {
        var ch = CharUtil.CodePointAt(name, 0, out var size);
        if (!IsIdentifierStart(ch))
        {
            return false;
        }
        for (var i = size; i < name.Length;)
        {
            ch = CharUtil.CodePointAt(name, i, out size);
            if (!IsIdentifierPartEx(ch, languageVariant))
            {
                return false;
            }
            i += size;
        }
        return true;
    }

    public static bool IsIntrinsicJsxName(string name) =>
        name.Length != 0 && (name[0] >= 'a' && name[0] <= 'z' || name.Contains('-'));
}

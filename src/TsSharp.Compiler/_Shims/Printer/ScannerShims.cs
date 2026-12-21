// SHIM (printer lane): faithful ports of the scanner functions the printer needs, from
// tsc/internal/scanner/scanner.go (TypeScript v7.1.2). Owner: the scanner+parser lane — delete each member once the
// real ScannerUtil member lands on main.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Scanning;

public struct SkipTriviaOptions
{
    public bool StopAfterLineBreak;
    public bool StopAtComments;
    public bool InJSDoc;
}

public static partial class ScannerUtil
{
    internal const int mergeConflictMarkerLength = 7; // Go: len("<<<<<<<")
    internal const int maxAsciiCharacter = 0x7F;

    public static int SkipTrivia(string text, int pos) => SkipTriviaEx(text, pos, null);

    public static int SkipTriviaEx(string text, int pos, SkipTriviaOptions? optionsOpt)
    {
        if (AstUtil.PositionIsSynthesized(pos))
        {
            return pos;
        }
        var options = optionsOpt ?? default;

        var textLen = text.Length;
        var canConsumeStar = false;
        // Keep in sync with couldStartTrivia
        while (true)
        {
            if (pos >= textLen)
            {
                return pos;
            }
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            switch (ch)
            {
                case '\r':
                    if (pos + 1 < textLen && text[pos + 1] == '\n')
                    {
                        pos++;
                    }
                    goto case '\n';
                case '\n':
                    pos++;
                    if (options.StopAfterLineBreak)
                    {
                        return pos;
                    }
                    canConsumeStar = options.InJSDoc;
                    continue;
                case '\t':
                case '\v':
                case '\f':
                case ' ':
                    pos++;
                    continue;
                case '/':
                    if (options.StopAtComments)
                    {
                        break;
                    }
                    if (pos + 1 < textLen)
                    {
                        if (text[pos + 1] == '/')
                        {
                            pos += 2;
                            while (pos < textLen)
                            {
                                var c = CharUtil.CodePointAt(text, pos, out var s);
                                if (StringUtil.IsLineBreak(c))
                                {
                                    break;
                                }
                                pos += s;
                            }
                            canConsumeStar = false;
                            continue;
                        }
                        if (text[pos + 1] == '*')
                        {
                            pos += 2;
                            while (pos < textLen)
                            {
                                if (text[pos] == '*' && (pos + 1 < textLen) && text[pos + 1] == '/')
                                {
                                    pos += 2;
                                    break;
                                }
                                CharUtil.CodePointAt(text, pos, out var s);
                                pos += s;
                            }
                            canConsumeStar = false;
                            continue;
                        }
                    }
                    break;
                case '<':
                case '|':
                case '=':
                case '>':
                    if (isConflictMarkerTrivia(text, pos))
                    {
                        pos = scanConflictMarkerTrivia(text, pos);
                        canConsumeStar = false;
                        continue;
                    }
                    break;
                case '#':
                    if (pos == 0 && isShebangTrivia(text, pos))
                    {
                        pos = scanShebangTrivia(text, pos);
                        canConsumeStar = false;
                        continue;
                    }
                    break;
                case '*':
                    if (canConsumeStar)
                    {
                        pos++;
                        canConsumeStar = false;
                        continue;
                    }
                    break;
                default:
                    if (ch > maxAsciiCharacter && StringUtil.IsWhiteSpaceLike(ch))
                    {
                        pos += size;
                        continue;
                    }
                    break;
            }
            return pos;
        }
    }

    internal static bool isConflictMarkerTrivia(string text, int pos)
    {
        if (pos < 0)
        {
            throw new InvalidOperationException("pos < 0");
        }

        // Fast reject: a conflict marker is the same byte repeated seven times. If the
        // second byte differs (the overwhelmingly common case for `<`, `>`, `=`, `|`
        // tokens), it cannot be a marker, so skip the line-start check entirely.
        if (pos + 1 >= text.Length || text[pos + 1] != text[pos])
        {
            return false;
        }

        // Conflict markers must be at the start of a line.
        // UTF16: line breaks are BMP characters, so checking the previous code unit is the Go rune check.
        var atLineStart = pos == 0 || StringUtil.IsLineBreak(text[pos - 1]);
        if (atLineStart)
        {
            var ch = text[pos];

            if ((pos + mergeConflictMarkerLength) < text.Length)
            {
                for (var i = 0; i < mergeConflictMarkerLength; i++)
                {
                    if (text[pos + i] != ch)
                    {
                        return false;
                    }
                }

                return ch == '=' || text[pos + mergeConflictMarkerLength] == ' ';
            }
        }

        return false;
    }

    internal static int scanConflictMarkerTrivia(string text, int pos)
    {
        var ch = CharUtil.CodePointAt(text, pos, out var size);
        var length = text.Length;

        if (ch == '<' || ch == '>')
        {
            while (pos < length && !StringUtil.IsLineBreak(ch))
            {
                pos += size;
                ch = pos < length ? CharUtil.CodePointAt(text, pos, out size) : -1;
            }
        }
        else
        {
            if (ch != '|' && ch != '=')
            {
                throw new InvalidOperationException("Assertion failed: ch must be either '|' or '='");
            }
            // Consume everything from the start of a ||||||| or ======= marker to the start
            // of the next ======= or >>>>>>> marker.
            while (pos < length)
            {
                var currentChar = text[pos];
                if ((currentChar == '=' || currentChar == '>') && currentChar != ch && isConflictMarkerTrivia(text, pos))
                {
                    break;
                }

                pos++;
            }
        }

        return pos;
    }

    internal static bool isShebangTrivia(string text, int pos)
    {
        if (text.Length < 2)
        {
            return false;
        }
        if (pos != 0)
        {
            throw new InvalidOperationException("Shebangs check must only be done at the start of the file");
        }
        return text[0] == '#' && text[1] == '!';
    }

    internal static int scanShebangTrivia(string text, int pos)
    {
        pos += 2;
        while (pos < text.Length)
        {
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            if (StringUtil.IsLineBreak(ch))
            {
                break;
            }
            pos += size;
        }
        return pos;
    }

    public static string GetShebang(string text)
    {
        if (!isShebangTrivia(text, 0))
        {
            return "";
        }

        var end = scanShebangTrivia(text, 0);
        return text[..end];
    }

    // tsc/internal/scanner/utilities.go

    public static string GetSourceTextOfNodeFromSourceFile(SourceFile sourceFile, Node node, bool includeTrivia)
    {
        return GetTextOfNodeFromSourceText(sourceFile.Text(), node, includeTrivia);
    }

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

        var result = new System.Text.StringBuilder(text.Length);
        var newLine = "\n"; // Go: core.NewLineKindLF.GetNewLineCharacter()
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
            var line = text.AsSpan(lineStart, lineEnd - lineStart);
            var e = line.Length;
            while (e > 0 && StringUtil.IsLineBreak(line[e - 1]))
            {
                e--;
            }
            result.Append(stripLeadingJSDocComment(line[..e].ToString()));
        }
        return result.ToString();
    }

    internal static string stripLeadingJSDocComment(string line)
    {
        var s = 0;
        while (s < line.Length && StringUtil.IsWhiteSpaceLike(line[s]))
        {
            s++;
        }
        if (s < line.Length && line[s] == '*')
        {
            s++;
        }
        while (s < line.Length && StringUtil.IsWhiteSpaceLike(line[s]))
        {
            s++;
        }
        return line[s..];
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
            throw new InvalidOperationException("Unexpected reparser-transformed node kind: " + node.Kind.String());
        }
        return text;
    }

    public static string GetTextOfNode(Node node)
    {
        return GetSourceTextOfNodeFromSourceFile(AstUtil.GetSourceFileOfNode(node), node, false /*includeTrivia*/);
    }

    // tsc/internal/scanner/scanner.go (line maps)

    public static int ComputeLineOfPosition(ReadOnlySpan<int> lineStarts, int pos)
    {
        var low = 0;
        var high = lineStarts.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) >> 1);
            var value = lineStarts[middle];
            if (value < pos)
            {
                low = middle + 1;
            }
            else if (value > pos)
            {
                high = middle - 1;
            }
            else
            {
                return middle;
            }
        }
        return low - 1;
    }

    public static int[] GetECMALineStarts(SourceFileLike sourceFile) => sourceFile.ECMALineMap();

    public static int GetECMALineOfPosition(SourceFileLike sourceFile, int pos)
    {
        var lineMap = GetECMALineStarts(sourceFile);
        return ComputeLineOfPosition(lineMap, pos);
    }

    /// <summary>UTF16: positions are UTF-16 already, so the character is pos - lineStart.</summary>
    public static (int line, int character) GetECMALineAndUTF16CharacterOfPosition(SourceFileLike sourceFile, int pos)
    {
        var lineMap = GetECMALineStarts(sourceFile);
        var line = ComputeLineOfPosition(lineMap, pos);
        return (line, pos - lineMap[line]);
    }
}

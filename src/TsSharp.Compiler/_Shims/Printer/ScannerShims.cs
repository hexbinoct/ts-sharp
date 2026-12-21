// SHIM (printer lane): faithful ports of the scanner functions the printer needs, from
// tsc/internal/scanner/scanner.go (TypeScript v7.1.2). Owner: the scanner+parser lane — delete each member once the
// real ScannerUtil member lands on main.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Scanner;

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
}

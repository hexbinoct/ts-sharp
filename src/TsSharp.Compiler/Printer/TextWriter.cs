// Ported from TypeScript v7.1.2: tsc/internal/printer/textwriter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Printing;

internal sealed class textWriter : EmitTextWriter, IGrowableWriter
{
    internal string newLine;
    internal int indentSize;
    internal readonly TextBuffer builder = new();
    // PERF: Go keeps `lastWritten string` only to decode its last rune in HasTrailingWhitespace; we keep that char
    // (-1 when nothing was written, as for Go's empty lastWritten).
    internal int lastWrittenLastChar = -1;
    internal int indent;
    internal bool lineStart;
    internal int lineCount;
    internal int linePos;
    internal bool hasTrailingCommentState;

    public void Clear()
    {
        // Go: *w = textWriter{newLine: w.newLine, indentSize: w.indentSize, lineStart: true}
        builder.Clear();
        lastWrittenLastChar = -1;
        indent = 0;
        lineStart = true;
        lineCount = 0;
        linePos = 0;
        hasTrailingCommentState = false;
    }

    public void Grow(int n)
    {
        builder.EnsureCapacity(n);
    }

    public void Release() => builder.Dispose();

    public void DecreaseIndent()
    {
        indent--;
    }

    /// <summary>GetColumn returns the column position measured in UTF-16 code units for source map compatibility.</summary>
    public int GetColumn()
    {
        if (lineStart)
        {
            return indent * indentSize;
        }
        // UTF16: Go counts UTF-16 code units from the last line start; our buffer is UTF-16 already.
        return builder.Length - linePos;
    }

    public int GetIndent() => indent;

    public int GetLine() => lineCount;

    public string String() => builder.ToString();

    public override string ToString() => builder.ToString();

    public int GetTextPos() => builder.Length;

    public bool HasTrailingComment() => hasTrailingCommentState;

    public bool HasTrailingWhitespace()
    {
        if (builder.Length == 0)
        {
            return false;
        }
        var ch = lastWrittenLastChar;
        if (ch < 0)
        {
            return false;
        }
        return StringUtil.IsWhiteSpaceLike(ch);
    }

    public void IncreaseIndent()
    {
        indent++;
    }

    public bool IsAtStartOfLine() => lineStart;

    public void RawWrite(ReadOnlySpan<char> s)
    {
        if (!s.IsEmpty)
        {
            builder.Append(s);
            lastWrittenLastChar = s[^1];
            hasTrailingCommentState = false;
        }
        updateLineCountAndPosFor(s);
    }

    internal void updateLineCountAndPosFor(ReadOnlySpan<char> s)
    {
        // PERF: Go ranges over core.ComputeECMALineStartsSeq(s); this is the same scan without materializing the
        // line starts (count = number of line starts, lastLineStart = the last one).
        var count = 1;
        var lastLineStart = 0;
        var textLen = s.Length;
        var pos = 0;
        while (pos < textLen)
        {
            var b = s[pos];
            pos++;
            if (b < CharUtil.RuneSelf)
            {
                if (b == '\r')
                {
                    if (pos < textLen && s[pos] == '\n')
                    {
                        pos++;
                    }
                    count++;
                    lastLineStart = pos;
                }
                else if (b == '\n')
                {
                    count++;
                    lastLineStart = pos;
                }
            }
            else if (StringUtil.IsLineBreak(b))
            {
                count++;
                lastLineStart = pos;
            }
        }

        if (count > 1)
        {
            lineCount += count - 1;
            var curLen = builder.Length;
            linePos = curLen - s.Length + lastLineStart;
            lineStart = (linePos - curLen) == 0;
            return;
        }
        lineStart = false;
    }

    internal void writeText(ReadOnlySpan<char> s)
    {
        if (!s.IsEmpty)
        {
            if (lineStart)
            {
                // PERF: Go writes getIndentString(indent, indentSize) (strings.Repeat).
                builder.Append(' ', indent * indentSize);
                lineStart = false;
            }
            builder.Append(s);
            lastWrittenLastChar = s[^1];
            updateLineCountAndPosFor(s);
        }
    }

    public void Write(ReadOnlySpan<char> s)
    {
        if (!s.IsEmpty)
        {
            hasTrailingCommentState = false;
        }
        writeText(s);
    }

    public void WriteComment(ReadOnlySpan<char> text)
    {
        if (!text.IsEmpty)
        {
            hasTrailingCommentState = true;
        }
        writeText(text);
    }

    public void WriteKeyword(ReadOnlySpan<char> text) => Write(text);

    internal void writeLineRaw()
    {
        builder.Append(newLine);
        lastWrittenLastChar = newLine.Length == 0 ? -1 : newLine[^1];
        lineCount++;
        linePos = builder.Length;
        lineStart = true;
        hasTrailingCommentState = false;
    }

    public void WriteLine()
    {
        if (!lineStart)
        {
            writeLineRaw();
        }
    }

    public void WriteLineForce(bool force)
    {
        if (!lineStart || force)
        {
            writeLineRaw();
        }
    }

    public void WriteLiteral(ReadOnlySpan<char> s) => Write(s);

    public void WriteOperator(ReadOnlySpan<char> text) => Write(text);

    public void WriteParameter(ReadOnlySpan<char> text) => Write(text);

    public void WriteProperty(ReadOnlySpan<char> text) => Write(text);

    public void WritePunctuation(ReadOnlySpan<char> text) => Write(text);

    public void WriteSpace(ReadOnlySpan<char> text) => Write(text);

    public void WriteStringLiteral(ReadOnlySpan<char> text) => Write(text);

    public void WriteSymbol(ReadOnlySpan<char> text, Symbol symbol) => Write(text);

    public void WriteTrailingSemicolon(ReadOnlySpan<char> text) => Write(text);
}

public static partial class PrinterUtil
{
    internal const int defaultIndentSize = 4;

    /// <summary>GetDefaultIndentSize returns the default indent size (4 spaces) used when no specific indent size is configured.</summary>
    public static int GetDefaultIndentSize() => defaultIndentSize;

    internal static string getIndentString(int indent, int indentSize)
    {
        if (indent == 0)
        {
            return "";
        }
        // TODO: This is cached in tsc - should it be cached here?
        return new string(' ', indent * indentSize);
    }

    public static EmitTextWriter NewTextWriter(string newLine, int indentSize)
    {
        if (indentSize <= 0)
        {
            indentSize = 4;
        }
        var w = new textWriter();
        w.newLine = newLine;
        w.indentSize = indentSize;
        w.Clear();
        return w;
    }
}

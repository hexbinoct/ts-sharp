// Ported from TypeScript v7.1.2: tsc/internal/printer/semicolon_writer.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.Printing;

internal sealed class trailingSemicolonDeferringWriter : EmitTextWriter
{
    internal EmitTextWriter inner;
    internal bool hasPendingSemicolon;

    internal void commitSemicolon()
    {
        if (hasPendingSemicolon)
        {
            inner.WriteTrailingSemicolon(";");
            hasPendingSemicolon = false;
        }
    }

    public void Write(ReadOnlySpan<char> s)
    {
        commitSemicolon();
        inner.Write(s);
    }

    public void WriteTrailingSemicolon(ReadOnlySpan<char> _)
    {
        hasPendingSemicolon = true;
    }

    public void WriteComment(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WriteComment(text);
    }

    public void WriteKeyword(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WriteKeyword(text);
    }

    public void WriteOperator(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WriteOperator(text);
    }

    public void WritePunctuation(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WritePunctuation(text);
    }

    public void WriteSpace(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WriteSpace(text);
    }

    public void WriteStringLiteral(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WriteStringLiteral(text);
    }

    public void WriteParameter(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WriteParameter(text);
    }

    public void WriteProperty(ReadOnlySpan<char> text)
    {
        commitSemicolon();
        inner.WriteProperty(text);
    }

    public void WriteSymbol(ReadOnlySpan<char> text, Symbol symbol)
    {
        commitSemicolon();
        inner.WriteSymbol(text, symbol);
    }

    public void WriteLine()
    {
        commitSemicolon();
        inner.WriteLine();
    }

    public void WriteLineForce(bool force)
    {
        commitSemicolon();
        inner.WriteLineForce(force);
    }

    public void IncreaseIndent()
    {
        commitSemicolon();
        inner.IncreaseIndent();
    }

    public void DecreaseIndent()
    {
        commitSemicolon();
        inner.DecreaseIndent();
    }

    public void Clear()
    {
        inner.Clear();
        hasPendingSemicolon = false;
    }

    public string String() => inner.String();

    public override string ToString() => inner.String();

    public void RawWrite(ReadOnlySpan<char> s)
    {
        commitSemicolon();
        inner.RawWrite(s);
    }

    public void WriteLiteral(ReadOnlySpan<char> s)
    {
        commitSemicolon();
        inner.WriteLiteral(s);
    }

    public int GetTextPos() => inner.GetTextPos();

    public int GetLine() => inner.GetLine();

    public int GetColumn() => inner.GetColumn();

    public int GetIndent() => inner.GetIndent();

    public bool IsAtStartOfLine() => inner.IsAtStartOfLine();

    public bool HasTrailingComment() => inner.HasTrailingComment();

    public bool HasTrailingWhitespace() => inner.HasTrailingWhitespace();
}

public static partial class PrinterUtil
{
    internal static EmitTextWriter getTrailingSemicolonDeferringWriter(EmitTextWriter writer)
    {
        return new trailingSemicolonDeferringWriter { inner = writer };
    }
}

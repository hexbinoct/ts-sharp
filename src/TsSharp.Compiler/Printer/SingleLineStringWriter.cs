// Ported from TypeScript v7.1.2: tsc/internal/printer/singlelinestringwriter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Printing;

internal sealed class singleLineStringWriter : EmitTextWriter
{
    internal readonly TextBuffer builder = new();
    // PERF: Go keeps `lastWritten string`; only its last rune is ever inspected (-1 for "").
    internal int lastWrittenLastChar = -1;

    public void Clear()
    {
        lastWrittenLastChar = -1;
        builder.Clear();
    }

    public void DecreaseIndent()
    {
        // Do Nothing
    }

    public int GetColumn() => 0;

    public int GetIndent() => 0;

    public int GetLine() => 0;

    public string String() => builder.ToString();

    public override string ToString() => builder.ToString();

    public int GetTextPos() => builder.Length;

    public bool HasTrailingComment() => false;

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
        // Do Nothing
    }

    public bool IsAtStartOfLine() => false;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void append(ReadOnlySpan<char> s)
    {
        // Go: w.lastWritten = s (even when s is empty); w.builder.WriteString(s)
        lastWrittenLastChar = s.IsEmpty ? -1 : s[^1];
        builder.Append(s);
    }

    public void RawWrite(ReadOnlySpan<char> s) => append(s);

    public void Write(ReadOnlySpan<char> s) => append(s);

    public void WriteComment(ReadOnlySpan<char> text) => append(text);

    public void WriteKeyword(ReadOnlySpan<char> text) => append(text);

    public void WriteLine() => append(" ");

    public void WriteLineForce(bool force) => append(" ");

    public void WriteLiteral(ReadOnlySpan<char> s) => append(s);

    public void WriteOperator(ReadOnlySpan<char> text) => append(text);

    public void WriteParameter(ReadOnlySpan<char> text) => append(text);

    public void WriteProperty(ReadOnlySpan<char> text) => append(text);

    public void WritePunctuation(ReadOnlySpan<char> text) => append(text);

    public void WriteSpace(ReadOnlySpan<char> text) => append(text);

    public void WriteStringLiteral(ReadOnlySpan<char> text) => append(text);

    public void WriteSymbol(ReadOnlySpan<char> text, Symbol symbol) => append(text);

    public void WriteTrailingSemicolon(ReadOnlySpan<char> text) => append(text);
}

/// <summary>Returns a pooled single-line writer to the pool when disposed (Go: the release func).</summary>
public readonly struct SingleLineStringWriterLease : IDisposable
{
    private readonly singleLineStringWriter _writer;

    internal SingleLineStringWriterLease(singleLineStringWriter writer) => _writer = writer;

    public void Dispose()
    {
        if (_writer != null)
        {
            PrinterUtil.singleLineStringWriterPool.Add(_writer);
        }
    }
}

public static partial class PrinterUtil
{
    // Go: sync.Pool.
    internal static readonly ConcurrentBag<singleLineStringWriter> singleLineStringWriterPool = new();

    /// <summary>
    /// Go: <c>GetSingleLineStringWriter() (EmitTextWriter, func())</c>. The second value returns the writer to the pool;
    /// use <c>var (w, release) = ...; using (release) { ... }</c> or call <c>release.Dispose()</c>.
    /// </summary>
    public static (EmitTextWriter writer, SingleLineStringWriterLease release) GetSingleLineStringWriter()
    {
        if (!singleLineStringWriterPool.TryTake(out var w))
        {
            w = new singleLineStringWriter();
        }
        w.Clear();
        return (w, new SingleLineStringWriterLease(w));
    }
}

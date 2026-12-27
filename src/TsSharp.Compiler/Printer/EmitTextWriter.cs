// Ported from TypeScript v7.1.2: tsc/internal/printer/emittextwriter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.Printing;

/// <summary>
/// Externally opaque interface for printing text.
/// PERF: Go passes <c>string</c>; text parameters are <see cref="ReadOnlySpan{T}"/> here so the printer can write
/// slices of the source text (Go substrings are free, C# substrings allocate) and pooled scratch buffers directly.
/// <see cref="string"/> converts implicitly, so call sites read the same as in Go.
/// </summary>
public interface EmitTextWriter
{
    void Write(ReadOnlySpan<char> s);
    void WriteTrailingSemicolon(ReadOnlySpan<char> text);
    void WriteComment(ReadOnlySpan<char> text);
    void WriteKeyword(ReadOnlySpan<char> text);
    void WriteOperator(ReadOnlySpan<char> text);
    void WritePunctuation(ReadOnlySpan<char> text);
    void WriteSpace(ReadOnlySpan<char> text);
    void WriteStringLiteral(ReadOnlySpan<char> text);
    void WriteParameter(ReadOnlySpan<char> text);
    void WriteProperty(ReadOnlySpan<char> text);
    void WriteSymbol(ReadOnlySpan<char> text, Symbol symbol);
    void WriteLine();
    void WriteLineForce(bool force);
    void IncreaseIndent();
    void DecreaseIndent();
    void Clear();
    string String();
    void RawWrite(ReadOnlySpan<char> s);
    void WriteLiteral(ReadOnlySpan<char> s);
    int GetTextPos();
    int GetLine();
    int GetColumn(); // Go: core.UTF16Offset
    int GetIndent();
    bool IsAtStartOfLine();
    bool HasTrailingComment();
    bool HasTrailingWhitespace();
}

/// <summary>Go: the anonymous <c>interface{ Grow(n int) }</c> the printer probes writers for.</summary>
internal interface IGrowableWriter
{
    void Grow(int n);

    /// <summary>C#-only: gives the buffer back to the pool, if there is one. The writer must not be used afterwards.</summary>
    void Release()
    {
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/core/textchange.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;

namespace TsSharp.Core;

/// <summary>Go: <c>core.TextChange</c> (embeds <see cref="Core.TextRange"/>).</summary>
public readonly record struct TextChange(TextRange TextRange, string NewText)
{
    public int Pos => TextRange.Pos;

    public int End => TextRange.End;

    public string ApplyTo(string text) => string.Concat(text.AsSpan(0, Pos), NewText, text.AsSpan(End));
}

public static partial class CoreUtil
{
    public static string ApplyBulkEdits(string text, ReadOnlySpan<TextChange> edits)
    {
        var b = new StringBuilder(text.Length);
        int lastEnd = 0;
        foreach (TextChange e in edits)
        {
            int start = e.TextRange.Pos;
            if (start != lastEnd)
            {
                b.Append(text, lastEnd, e.TextRange.Pos - lastEnd);
            }
            b.Append(e.NewText);

            lastEnd = e.TextRange.End;
        }
        b.Append(text, lastEnd, text.Length - lastEnd);

        return b.ToString();
    }
}

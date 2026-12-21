// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/lineinfo.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.SourceMap;

public sealed class ECMALineInfo
{
    internal readonly string text;
    internal readonly int[] lineStarts; // Go: core.ECMALineStarts ([]TextPos; UTF-16 offsets here)

    internal ECMALineInfo(string text, int[] lineStarts)
    {
        this.text = text;
        this.lineStarts = lineStarts;
    }

    public int LineCount()
    {
        return lineStarts.Length;
    }

    public string LineText(int line)
    {
        return new string(LineTextSpan(line));
    }

    // PERF: span form of LineText (Go substrings are free; C# Substring allocates).
    internal ReadOnlySpan<char> LineTextSpan(int line)
    {
        int pos = lineStarts[line];
        int end;
        if (line + 1 < lineStarts.Length)
        {
            end = lineStarts[line + 1];
        }
        else
        {
            end = text.Length;
        }
        return text.AsSpan(pos, end - pos);
    }
}

public static partial class SourceMapUtil
{
    /// <summary>Go: <c>sourcemap.CreateECMALineInfo</c>.</summary>
    public static ECMALineInfo CreateECMALineInfo(string text, int[] lineStarts) => new(text, lineStarts);
}

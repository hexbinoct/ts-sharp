// SHIM (printer lane, utilities.go): faithful ports of the tsc/internal/scanner/scanner.go line-map functions that
// printer/utilities.go needs (TypeScript v7.1.2). Owner: the scanner+parser lane — delete each member once the real
// ScannerUtil member lands on main.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.Scanning;

public static partial class ScannerUtil
{
    /// <summary>Go: <c>ComputeLineOfPosition(lineStarts []core.TextPos, pos int) int</c> (positions are UTF-16 offsets).</summary>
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

    /// <summary>Go: <c>GetECMALineStarts(sourceFile ast.SourceFileLike) []core.TextPos</c>.</summary>
    public static int[] GetECMALineStarts(SourceFileLike sourceFile)
    {
        return sourceFile.ECMALineMap();
    }
}

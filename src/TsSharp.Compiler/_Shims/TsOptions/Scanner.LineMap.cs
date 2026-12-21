// SHIM (lane tsoptions): stands for scanner lane's ScannerUtil; delete when the real one lands on main.
// Ported from TypeScript v7.1.2: tsc/internal/scanner/scanner.go (line map helpers only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Ast;

namespace TsSharp.Scanning;

public static partial class ScannerUtil
{
    public static int ComputeLineOfPosition(ReadOnlySpan<int> lineStarts, int pos)
    {
        int low = 0;
        int high = lineStarts.Length - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            int value = lineStarts[middle];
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
        int[] lineMap = GetECMALineStarts(sourceFile);
        return ComputeLineOfPosition(lineMap, pos);
    }

    /// <summary>
    /// GetECMALineAndUTF16CharacterOfPosition returns the 0-based line number and the UTF-16 code unit offset from the
    /// start of that line for the given position. Uses ECMAScript line separators (LF, CR, CRLF, LS, PS).
    /// UTF16: positions are UTF-16 offsets already, so Go's UTF16Len(text[lineStart:pos]) is just pos - lineStart.
    /// </summary>
    public static (int line, int character) GetECMALineAndUTF16CharacterOfPosition(SourceFileLike sourceFile, int pos)
    {
        int[] lineMap = GetECMALineStarts(sourceFile);
        int line = ComputeLineOfPosition(lineMap, pos);
        // Go slices text[lineMap[line]:pos], which panics when out of range; keep the bounds check.
        int character = sourceFile.Text().AsSpan(lineMap[line], pos - lineMap[line]).Length;
        return (line, character);
    }

    /// <summary>
    /// GetECMAPositionOfLineAndByteOffset converts a 0-based line number and offset from line start back to an absolute
    /// position in the source text. UTF16: Go's byte offset is a UTF-16 offset for us.
    /// </summary>
    public static int GetECMAPositionOfLineAndByteOffset(SourceFileLike sourceFile, int line, int byteOffset) =>
        ComputePositionOfLineAndByteOffset(GetECMALineStarts(sourceFile), line, byteOffset);

    /// <summary>
    /// ComputePositionOfLineAndByteOffset computes a position from a line and offset from the line start. This is a
    /// simple addition with validation.
    /// </summary>
    public static int ComputePositionOfLineAndByteOffset(ReadOnlySpan<int> lineStarts, int line, int byteOffset)
    {
        if (line < 0 || line >= lineStarts.Length)
        {
            throw new InvalidOperationException("Bad line number. Line: " + line.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                ", lineStarts.length: " + lineStarts.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }
        return lineStarts[line] + byteOffset;
    }
}

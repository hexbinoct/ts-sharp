// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/decoder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using NameIndex = int;
using SourceIndex = int;

namespace TsSharp.SourceMap;

/// <summary>Go: <c>type Mapping struct</c> (used through <c>*Mapping</c>, so a class).</summary>
public sealed class Mapping
{
    public int GeneratedLine;
    public int GeneratedCharacter;
    public int SourceIndex; // Go: SourceIndex
    public int SourceLine;
    public int SourceCharacter;
    public int NameIndex; // Go: NameIndex

    public bool Equals(Mapping other)
    {
        return ReferenceEquals(this, other) || GeneratedLine == other.GeneratedLine &&
            GeneratedCharacter == other.GeneratedCharacter &&
            SourceIndex == other.SourceIndex &&
            SourceLine == other.SourceLine &&
            SourceCharacter == other.SourceCharacter &&
            NameIndex == other.NameIndex;
    }

    public bool IsSourceMapping()
    {
        return SourceIndex != SourceMapUtil.MissingSource &&
            SourceLine != SourceMapUtil.MissingLineOrColumn &&
            SourceCharacter != SourceMapUtil.MissingUTF16Column;
    }
}

public static partial class SourceMapUtil
{
    public const SourceIndex MissingSource = -1;
    public const NameIndex MissingName = -1;
    public const int MissingLineOrColumn = -1;
    public const int MissingUTF16Column = -1;

    /// <summary>Go: <c>sourcemap.DecodeMappings</c>.</summary>
    public static MappingsDecoder DecodeMappings(string mappings) => new(mappings);

    internal static int Base64FormatDecode(char ch)
    {
        switch (ch)
        {
            case >= 'A' and <= 'Z':
                return ch - 'A';
            case >= 'a' and <= 'z':
                return ch - 'a' + 26;
            case >= '0' and <= '9':
                return ch - '0' + 52;
            case '+':
                return 62;
            case '/':
                return 63;
            default:
                return -1;
        }
    }
}

public sealed class MappingsDecoder
{
    private readonly string mappings;
    private bool done;
    private int pos;
    private int generatedLine;
    private int generatedCharacter;
    private SourceIndex sourceIndex;
    private int sourceLine;
    private int sourceCharacter;
    private NameIndex nameIndex;
    private Exception? error;
    // Go: mappingArena core.Arena[Mapping] — each captured mapping is a fresh object here.

    internal MappingsDecoder(string mappings) => this.mappings = mappings;

    public string MappingsString() => mappings;

    public int Pos() => pos;

    public Exception? Error() => error;

    public Mapping State() => CaptureMapping(true /*hasSource*/, true /*hasName*/);

    /// <summary>Go: <c>Values() iter.Seq[*Mapping]</c> — an allocation-free struct enumerable over <see cref="Next"/>.</summary>
    public ValuesEnumerable Values() => new(this);

    public (Mapping? value, bool done) Next()
    {
        // UTF16: Go indexes the mappings bytes; mappings are ASCII, and any non-ASCII char is an invalid VLQ character in
        // both (only Pos() after such an error can differ).
        string text = mappings;
        while (!done && pos < text.Length)
        {
            char ch = text[pos];
            if (ch == ';')
            {
                // new line
                generatedLine++;
                generatedCharacter = 0;
                pos++;
                continue;
            }

            if (ch == ',')
            {
                // Next entry is on same line - no action needed
                pos++;
                continue;
            }

            bool hasSource = false;
            bool hasName = false;
            generatedCharacter += Base64VLQFormatDecode();
            if (HasReportedError())
            {
                return StopIterating();
            }
            if (generatedCharacter < 0)
            {
                return SetErrorAndStopIterating("Invalid generatedCharacter found");
            }

            if (!IsSourceMappingSegmentEnd())
            {
                hasSource = true;

                sourceIndex += Base64VLQFormatDecode();
                if (HasReportedError())
                {
                    return StopIterating();
                }
                if (sourceIndex < 0)
                {
                    return SetErrorAndStopIterating("Invalid sourceIndex found");
                }
                if (IsSourceMappingSegmentEnd())
                {
                    return SetErrorAndStopIterating("Unsupported Format: No entries after sourceIndex");
                }

                sourceLine += Base64VLQFormatDecode();
                if (HasReportedError())
                {
                    return StopIterating();
                }
                if (sourceLine < 0)
                {
                    return SetErrorAndStopIterating("Invalid sourceLine found");
                }
                if (IsSourceMappingSegmentEnd())
                {
                    return SetErrorAndStopIterating("Unsupported Format: No entries after sourceLine");
                }

                sourceCharacter += Base64VLQFormatDecode();
                if (HasReportedError())
                {
                    return StopIterating();
                }
                if (sourceCharacter < 0)
                {
                    return SetErrorAndStopIterating("Invalid sourceCharacter found");
                }

                if (!IsSourceMappingSegmentEnd())
                {
                    hasName = true;
                    nameIndex += Base64VLQFormatDecode();
                    if (HasReportedError())
                    {
                        return StopIterating();
                    }
                    if (nameIndex < 0)
                    {
                        return SetErrorAndStopIterating("Invalid nameIndex found");
                    }

                    if (!IsSourceMappingSegmentEnd())
                    {
                        return SetErrorAndStopIterating("Unsupported Error Format: Entries after nameIndex");
                    }
                }
            }

            return (CaptureMapping(hasSource, hasName), false);
        }

        return StopIterating();
    }

    private Mapping CaptureMapping(bool hasSource, bool hasName)
    {
        return new Mapping
        {
            GeneratedLine = generatedLine,
            GeneratedCharacter = generatedCharacter,
            SourceIndex = hasSource ? sourceIndex : SourceMapUtil.MissingSource,
            SourceLine = hasSource ? sourceLine : SourceMapUtil.MissingLineOrColumn,
            SourceCharacter = hasSource ? sourceCharacter : SourceMapUtil.MissingUTF16Column,
            NameIndex = hasName ? nameIndex : SourceMapUtil.MissingName,
        };
    }

    private (Mapping? value, bool done) StopIterating()
    {
        done = true;
        return (null, true);
    }

    private void SetError(string err)
    {
        error = new FormatException(err);
    }

    private (Mapping? value, bool done) SetErrorAndStopIterating(string err)
    {
        SetError(err);
        return StopIterating();
    }

    private bool HasReportedError()
    {
        return error is not null;
    }

    private bool IsSourceMappingSegmentEnd()
    {
        return pos == mappings.Length || mappings[pos] == ',' || mappings[pos] == ';';
    }

    private int Base64VLQFormatDecode()
    {
        // Go `int` is 64-bit: accumulate in long (Go shifts >= 64 yield 0; C# masks the count, so guard it).
        string text = mappings;
        bool moreDigits = true;
        int shiftCount = 0;
        long value = 0;
        for (; moreDigits; pos++)
        {
            if (pos >= text.Length)
            {
                SetError("Error in decoding base64VLQFormatDecode, past the mapping string");
                return -1;
            }

            // 6 digit number
            int currentByte = SourceMapUtil.Base64FormatDecode(text[pos]);
            if (currentByte == -1)
            {
                SetError("Invalid character in VLQ");
                return -1;
            }

            // If msb is set, we still have more bits to continue
            moreDigits = (currentByte & 32) != 0;

            // least significant 5 bits are the next msbs in the final value.
            value = value | (shiftCount < 64 ? (long)(currentByte & 31) << shiftCount : 0);
            shiftCount += 5;
        }

        // Least significant bit if 1 represents negative and rest of the msb is actual absolute value
        if ((value & 1) == 0)
        {
            // + number
            value = value >> 1;
        }
        else
        {
            // - number
            value = value >> 1;
            value = -value;
        }

        // Positions and indices fit in an int (PORTING.md); out-of-range values wrap as a Go int conversion would.
        return unchecked((int)value);
    }

    /// <summary>Struct enumerable for <c>foreach (Mapping m in decoder.Values())</c>.</summary>
    public readonly struct ValuesEnumerable(MappingsDecoder decoder)
    {
        public ValuesEnumerator GetEnumerator() => new(decoder);
    }

    public struct ValuesEnumerator(MappingsDecoder decoder)
    {
        private Mapping? _current;

        public readonly Mapping Current => _current!;

        public bool MoveNext()
        {
            (Mapping? value, bool done) = decoder.Next();
            _current = value;
            return !done;
        }
    }
}

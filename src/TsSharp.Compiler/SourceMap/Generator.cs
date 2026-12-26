// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/generator.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.TsPath;
using NameIndex = int;
using SourceIndex = int;

namespace TsSharp.SourceMap;

// Go: `type SourceIndex int` and `type NameIndex int` are plain ints here (file-local aliases keep the Go names
// readable). Go `core.UTF16Offset` is a plain int too (positions are UTF-16 already).

public static partial class SourceMapUtil
{
    internal const SourceIndex SourceIndexNotSet = -1;
    internal const NameIndex NameIndexNotSet = -1;
    internal const int NotSet = -1;
    internal const int NotSetUTF16 = -1;

    /// <summary>Go: <c>sourcemap.NewGenerator</c>.</summary>
    public static Generator NewGenerator(string file, string sourceRoot, RootedDirectoryPath sourcesDirectoryPath, CaseSensitivity caseSensitivity) =>
        new(file, sourceRoot, sourcesDirectoryPath, caseSensitivity);
}

public sealed class Generator
{
    private readonly CaseSensitivity caseSensitivity;
    private readonly string file;
    private readonly string sourceRoot;
    private readonly RootedDirectoryPath sourcesDirectoryPath;
    private List<string>? rawSources;
    private List<string>? sources;
    private Dictionary<string, SourceIndex>? sourceToSourceIndexMap;
    private List<string?>? sourcesContent;
    private List<string>? names;
    private Dictionary<string, NameIndex>? nameToNameIndexMap;
    private CharBuffer mappings;
    private int lastGeneratedLine;
    private int lastGeneratedCharacter;
    private SourceIndex lastSourceIndex;
    private int lastSourceLine;
    private int lastSourceCharacter;
    private NameIndex lastNameIndex;
    private bool hasLast;
    private int pendingGeneratedLine;
    private int pendingGeneratedCharacter;
    private SourceIndex pendingSourceIndex;
    private int pendingSourceLine;
    private int pendingSourceCharacter;
    private NameIndex pendingNameIndex;
    private bool hasPending;
    private bool hasPendingSource;
    private bool hasPendingName;

    internal Generator(string file, string sourceRoot, RootedDirectoryPath sourcesDirectoryPath, CaseSensitivity caseSensitivity)
    {
        this.file = file;
        this.sourceRoot = sourceRoot;
        this.sourcesDirectoryPath = sourcesDirectoryPath;
        this.caseSensitivity = caseSensitivity;
    }

    /// <summary>Go returns the backing <c>rawSources</c> slice (nil when empty); this returns a copy (empty when none).</summary>
    public string[] Sources() => rawSources is null ? [] : rawSources.ToArray();

    // Adds a source to the source map
    public SourceIndex AddSource(RootedFilePath fileName)
    {
        string source = TsPathUtil.GetRelativePathToDirectoryOrUrl(
            sourcesDirectoryPath.AsString(),
            fileName.AsString(),
            true,
            caseSensitivity);

        SourceIndex sourceIndex;
        if (sourceToSourceIndexMap is null || !sourceToSourceIndexMap.TryGetValue(source, out sourceIndex))
        {
            sources ??= [];
            rawSources ??= [];
            sourceIndex = sources.Count;
            sources.Add(source);
            rawSources.Add(fileName.AsString());
            sourceToSourceIndexMap ??= [];
            sourceToSourceIndexMap[source] = sourceIndex;
        }

        return sourceIndex;
    }

    // Sets the content for a source
    public Exception? SetSourceContent(SourceIndex sourceIndex, string content)
    {
        if (sourceIndex < 0 || sourceIndex >= SourcesCount)
        {
            return new ArgumentOutOfRangeException(null, "sourceIndex is out of range");
        }
        sourcesContent ??= [];
        while (sourcesContent.Count <= sourceIndex)
        {
            sourcesContent.Add(null);
        }
        sourcesContent[sourceIndex] = content;
        return null;
    }

    // Declares a name in the source map, returning the index of the name
    public NameIndex AddName(string name)
    {
        NameIndex nameIndex;
        if (nameToNameIndexMap is null || !nameToNameIndexMap.TryGetValue(name, out nameIndex))
        {
            names ??= [];
            nameIndex = names.Count;
            names.Add(name);
            nameToNameIndexMap ??= [];
            nameToNameIndexMap[name] = nameIndex;
        }
        return nameIndex;
    }

    private int SourcesCount => sources?.Count ?? 0;

    private int NamesCount => names?.Count ?? 0;

    private bool IsNewGeneratedPosition(int generatedLine, int generatedCharacter)
    {
        return !hasPending ||
            pendingGeneratedLine != generatedLine ||
            pendingGeneratedCharacter != generatedCharacter;
    }

    private bool IsBacktrackingSourcePosition(SourceIndex sourceIndex, int sourceLine, int sourceCharacter)
    {
        return sourceIndex != SourceMapUtil.SourceIndexNotSet &&
            sourceLine != SourceMapUtil.NotSet &&
            sourceCharacter != SourceMapUtil.NotSetUTF16 &&
            pendingSourceIndex == sourceIndex &&
            (pendingSourceLine > sourceLine ||
                pendingSourceLine == sourceLine && pendingSourceCharacter > sourceCharacter);
    }

    private bool ShouldCommitMapping()
    {
        return hasPending && (!hasLast ||
            lastGeneratedLine != pendingGeneratedLine ||
            lastGeneratedCharacter != pendingGeneratedCharacter ||
            lastSourceIndex != pendingSourceIndex ||
            lastSourceLine != pendingSourceLine ||
            lastSourceCharacter != pendingSourceCharacter ||
            lastNameIndex != pendingNameIndex);
    }

    private void AppendMappingCharCode(char charCode)
    {
        mappings.Append(charCode);
    }

    private void AppendBase64VLQ(int inValue)
    {
        // PERF: most differences are small.
        if (inValue is > -16 and < 16)
        {
            mappings.Append(SourceMapUtil.Base64FormatEncode(inValue < 0 ? (-inValue << 1) + 1 : inValue << 1));
            return;
        }

        // Go `int` is 64-bit: do the shifted arithmetic in long so int.MinValue/MaxValue encode as in Go.
        long value = inValue;

        // Add a new least significant bit that has the sign of the value.
        // if negative number the least significant bit that gets added to the number has value 1
        // else least significant bit value that gets added is 0
        // eg. -1 changes to binary : 01 [1] => 3
        //     +1 changes to binary : 01 [0] => 2
        if (value < 0)
        {
            value = ((-value) << 1) + 1;
        }
        else
        {
            value = value << 1;
        }

        // PERF: the digits are written straight into the mappings buffer (Go: one WriteRune per digit).
        // A 33-bit value needs at most 7 base64 digits.
        Span<char> dst = mappings.GetSpan(7);
        int n = 0;

        // Encode 5 bits at a time starting from least significant bits
        while (true)
        {
            int currentDigit = (int)(value & 31); // 11111
            value = value >> 5;
            if (value > 0)
            {
                // There are still more digits to decode, set the msb (6th bit)
                currentDigit = currentDigit | 32;
            }
            dst[n++] = SourceMapUtil.Base64FormatEncode(currentDigit);
            if (value <= 0)
            {
                break;
            }
        }
        mappings.Advance(n);
    }

    private void CommitPendingMapping()
    {
        if (!ShouldCommitMapping())
        {
            return;
        }

        // Line/Comma delimiters
        if (lastGeneratedLine < pendingGeneratedLine)
        {
            // Emit line delimiters
            while (true)
            {
                AppendMappingCharCode(';');
                lastGeneratedLine++;
                if (lastGeneratedLine >= pendingGeneratedLine)
                {
                    break;
                }
            }
            // Only need to set this once
            lastGeneratedCharacter = 0;
        }
        else
        {
            if (lastGeneratedLine != pendingGeneratedLine)
            {
                // panic rather than error as an invariant has been violated
                throw new InvalidOperationException("generatedLine cannot backtrack");
            }
            // Emit comma to separate the entry
            if (hasLast)
            {
                AppendMappingCharCode(',');
            }
        }

        // 1. Relative generated character
        AppendBase64VLQ(pendingGeneratedCharacter - lastGeneratedCharacter);
        lastGeneratedCharacter = pendingGeneratedCharacter;

        if (hasPendingSource)
        {
            // 2. Relative sourceIndex
            AppendBase64VLQ(pendingSourceIndex - lastSourceIndex);
            lastSourceIndex = pendingSourceIndex;

            // 3. Relative source line
            AppendBase64VLQ(pendingSourceLine - lastSourceLine);
            lastSourceLine = pendingSourceLine;

            // 4. Relative source character
            AppendBase64VLQ(pendingSourceCharacter - lastSourceCharacter);
            lastSourceCharacter = pendingSourceCharacter;

            if (hasPendingName)
            {
                // 5. Relative nameIndex
                AppendBase64VLQ(pendingNameIndex - lastNameIndex);
                lastNameIndex = pendingNameIndex;
            }
        }

        hasLast = true;
    }

    private void AddMapping(int generatedLine, int generatedCharacter, SourceIndex sourceIndex, int sourceLine, int sourceCharacter, NameIndex nameIndex)
    {
        if (IsNewGeneratedPosition(generatedLine, generatedCharacter) ||
            IsBacktrackingSourcePosition(sourceIndex, sourceLine, sourceCharacter))
        {
            CommitPendingMapping();
            pendingGeneratedLine = generatedLine;
            pendingGeneratedCharacter = generatedCharacter;
            hasPendingSource = false;
            hasPendingName = false;
            hasPending = true;
        }

        if (sourceIndex != SourceMapUtil.SourceIndexNotSet && sourceLine != SourceMapUtil.NotSet && sourceCharacter != SourceMapUtil.NotSetUTF16)
        {
            pendingSourceIndex = sourceIndex;
            pendingSourceLine = sourceLine;
            pendingSourceCharacter = sourceCharacter;
            hasPendingSource = true;
            if (nameIndex != SourceMapUtil.NameIndexNotSet)
            {
                pendingNameIndex = nameIndex;
                hasPendingName = true;
            }
        }
    }

    // Adds a mapping without source information
    public Exception? AddGeneratedMapping(int generatedLine, int generatedCharacter)
    {
        if (generatedLine < pendingGeneratedLine)
        {
            return new ArgumentException("generatedLine cannot backtrack");
        }
        if (generatedCharacter < 0)
        {
            return new ArgumentException("generatedCharacter cannot be negative");
        }
        AddMapping(generatedLine, generatedCharacter, SourceMapUtil.SourceIndexNotSet, SourceMapUtil.NotSet /*sourceLine*/, SourceMapUtil.NotSetUTF16 /*sourceCharacter*/, SourceMapUtil.NameIndexNotSet);
        hasPendingSource = false;
        hasPendingName = false;
        return null;
    }

    // Adds a mapping with source information
    public Exception? AddSourceMapping(int generatedLine, int generatedCharacter, SourceIndex sourceIndex, int sourceLine, int sourceCharacter)
    {
        if (generatedLine < pendingGeneratedLine)
        {
            return new ArgumentException("generatedLine cannot backtrack");
        }
        if (generatedCharacter < 0)
        {
            return new ArgumentException("generatedCharacter cannot be negative");
        }
        if (sourceIndex < 0 || sourceIndex >= SourcesCount)
        {
            return new ArgumentOutOfRangeException(null, "sourceIndex is out of range");
        }
        if (sourceLine < 0)
        {
            return new ArgumentException("sourceLine cannot be negative");
        }
        if (sourceCharacter < 0)
        {
            return new ArgumentException("sourceCharacter cannot be negative");
        }
        if (hasPending && !IsNewGeneratedPosition(generatedLine, generatedCharacter) && !hasPendingSource)
        {
            return null;
        }
        AddMapping(generatedLine, generatedCharacter, sourceIndex, sourceLine, sourceCharacter, SourceMapUtil.NameIndexNotSet);
        return null;
    }

    // Adds a mapping with source and name information
    public Exception? AddNamedSourceMapping(int generatedLine, int generatedCharacter, SourceIndex sourceIndex, int sourceLine, int sourceCharacter, NameIndex nameIndex)
    {
        if (generatedLine < pendingGeneratedLine)
        {
            return new ArgumentException("generatedLine cannot backtrack");
        }
        if (generatedCharacter < 0)
        {
            return new ArgumentException("generatedCharacter cannot be negative");
        }
        if (sourceIndex < 0 || sourceIndex >= SourcesCount)
        {
            return new ArgumentOutOfRangeException(null, "sourceIndex is out of range");
        }
        if (sourceLine < 0)
        {
            return new ArgumentException("sourceLine cannot be negative");
        }
        if (sourceCharacter < 0)
        {
            return new ArgumentException("sourceCharacter cannot be negative");
        }
        if (nameIndex < 0 || nameIndex >= NamesCount)
        {
            return new ArgumentOutOfRangeException(null, "nameIndex is out of range");
        }
        if (hasPending && !IsNewGeneratedPosition(generatedLine, generatedCharacter) && !hasPendingSource)
        {
            return null;
        }
        AddMapping(generatedLine, generatedCharacter, sourceIndex, sourceLine, sourceCharacter, nameIndex);
        return null;
    }

    // Gets the source map as a `RawSourceMap` object
    public RawSourceMap RawSourceMap()
    {
        CommitPendingMapping();
        string[] sources = this.sources is null ? [] : this.sources.ToArray();
        string[] names = this.names is null ? [] : this.names.ToArray();
        return new RawSourceMap
        {
            Version = 3,
            File = file,
            SourceRoot = sourceRoot,
            Sources = sources,
            Names = names,
            Mappings = mappings.ToString(),
            SourcesContent = sourcesContent?.ToArray(),
        };
    }

    // Go: bytes() returns json.Marshal(gen.RawSourceMap()); here the JSON text is produced as chars (see SourceMapJson).
    private string Bytes()
    {
        return SourceMapJson.Marshal(RawSourceMap());
    }

    // Gets the string representation of the source map
    public override string ToString() => String();

    // Gets the string representation of the source map
    public string String()
    {
        return Bytes();
    }

    /// <summary>C#-only: gives the buffer of the mappings back to the pool. The generator must not be used afterwards.</summary>
    internal void Release() => mappings.Release();

    public string Base64DataURL()
    {
        const string prefix = "data:application/json;base64,";
        string data = Bytes();
        // Go base64-encodes the UTF-8 bytes of the JSON. SourceMapJson replaces lone surrogates with U+FFFD (as Go's
        // encoder replaces invalid UTF-8), so the UTF-8 encoding here is exact.
        int byteCount = Encoding.UTF8.GetByteCount(data);
        byte[] bytes = TsSharp.Core.BufferPool<byte>.Rent(Math.Max(byteCount, 1));
        try
        {
            int written = Encoding.UTF8.GetBytes(data, bytes);
            int encodedLength = ((written + 2) / 3) * 4;
            return string.Create(prefix.Length + encodedLength, (bytes, written), static (span, state) =>
            {
                prefix.AsSpan().CopyTo(span);
                bool ok = Convert.TryToBase64Chars(state.bytes.AsSpan(0, state.written), span[prefix.Length..], out int charsWritten);
                TsSharp.Core.Debug.Assert(ok && charsWritten == span.Length - prefix.Length);
            });
        }
        finally
        {
            TsSharp.Core.BufferPool<byte>.Return(bytes);
        }
    }
}

public static partial class SourceMapUtil
{
    // PERF: a table where Go has a switch.
    internal static char Base64FormatEncode(int value) =>
        (char)"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"u8[value];
}

/// <summary>Go: <c>type RawSourceMap struct</c> (JSON field order and tags as in Go; see <see cref="SourceMapJson"/>).</summary>
public sealed class RawSourceMap
{
    /// <summary><c>json:"version"</c></summary>
    public int Version { get; set; }

    /// <summary><c>json:"file"</c></summary>
    public string File { get; set; } = "";

    /// <summary><c>json:"sourceRoot,omitzero"</c></summary>
    public string SourceRoot { get; set; } = "";

    /// <summary><c>json:"sources"</c> (null = Go nil slice; marshals as <c>[]</c>).</summary>
    public string[]? Sources { get; set; }

    /// <summary><c>json:"names"</c> (null = Go nil slice; marshals as <c>[]</c>).</summary>
    public string[]? Names { get; set; }

    /// <summary><c>json:"mappings"</c></summary>
    public string Mappings { get; set; } = "";

    /// <summary><c>json:"sourcesContent,omitzero"</c> (Go <c>[]*string</c>: null array = nil slice, omitted; null element = nil pointer).</summary>
    public string?[]? SourcesContent { get; set; }
}

// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/source_mapper.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using TsSharp.Core;
using TsSharp.Scanning;
using TsSharp.TsPath;
using NameIndex = int;
using SourceIndex = int;
using SourceMappedPosition = TsSharp.SourceMap.MappedPosition;

namespace TsSharp.SourceMap;

public interface Host
{
    CaseSensitivity CaseSensitivity();

    ECMALineInfo? GetECMALineInfo(RootedFilePath fileName);

    (string text, bool ok) ReadFile(RootedFilePath fileName);
}

/// <summary>
/// Similar to `Mapping`, but position-based. (Go stores <c>*MappedPosition</c>; the values are never mutated after
/// creation, so a struct gives identical sort/dedupe results without an allocation per mapping.)
/// </summary>
public readonly struct MappedPosition
{
    internal readonly int generatedPosition;
    internal readonly int sourcePosition;
    internal readonly SourceIndex sourceIndex;
    internal readonly NameIndex nameIndex;

    internal MappedPosition(int generatedPosition, int sourcePosition, SourceIndex sourceIndex, NameIndex nameIndex)
    {
        this.generatedPosition = generatedPosition;
        this.sourcePosition = sourcePosition;
        this.sourceIndex = sourceIndex;
        this.nameIndex = nameIndex;
    }

    internal bool IsSourceMappedPosition()
    {
        return sourceIndex != SourceMapUtil.MissingSource && sourcePosition != SourceMapUtil.MissingPosition;
    }
}

/// <summary>Go: <c>type DocumentPosition struct</c> (returned as <c>*DocumentPosition</c>; nil → a null <c>DocumentPosition?</c>).</summary>
public readonly record struct DocumentPosition(RootedFilePath FileName, int Pos);

// Maps source positions to generated positions and vice versa.
public sealed class DocumentPositionMapper
{
    private readonly CaseSensitivity caseSensitivity;
    private readonly RootedFilePath[] sourceFileAbsolutePaths;
    private readonly Dictionary<PathKey, SourceMappedPosition[]> sourceMappingsByPath;
    private readonly RootedFilePath generatedAbsoluteFilePath;

    private readonly MappedPosition[] generatedMappings;
    private readonly Dictionary<SourceIndex, SourceMappedPosition[]> sourceMappings;

    internal DocumentPositionMapper(
        CaseSensitivity caseSensitivity,
        RootedFilePath[] sourceFileAbsolutePaths,
        Dictionary<PathKey, SourceMappedPosition[]> sourceMappingsByPath,
        RootedFilePath generatedAbsoluteFilePath,
        MappedPosition[] generatedMappings,
        Dictionary<SourceIndex, SourceMappedPosition[]> sourceMappings)
    {
        this.caseSensitivity = caseSensitivity;
        this.sourceFileAbsolutePaths = sourceFileAbsolutePaths;
        this.sourceMappingsByPath = sourceMappingsByPath;
        this.generatedAbsoluteFilePath = generatedAbsoluteFilePath;
        this.generatedMappings = generatedMappings;
        this.sourceMappings = sourceMappings;
    }

    // Go methods accept a nil receiver (`if d == nil { return nil }`); C# callers use `mapper?.GetSourcePosition(...)`.
    public DocumentPosition? GetSourcePosition(DocumentPosition loc)
    {
        if (generatedMappings.Length == 0)
        {
            return null;
        }

        // slices.BinarySearchFunc(d.generatedMappings, loc.Pos, func(m, pos) int { return m.generatedPosition - pos })
        ReadOnlySpan<MappedPosition> mappings = generatedMappings;
        int lo = 0, hi = mappings.Length;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (mappings[h].generatedPosition - loc.Pos < 0)
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        int targetIndex = lo;

        if (targetIndex < 0 || targetIndex >= mappings.Length)
        {
            return null;
        }

        MappedPosition mapping = mappings[targetIndex];
        if (!mapping.IsSourceMappedPosition())
        {
            return null;
        }

        // Closest position
        return new DocumentPosition(sourceFileAbsolutePaths[mapping.sourceIndex], mapping.sourcePosition);
    }

    public DocumentPosition? GetGeneratedPosition(DocumentPosition loc)
    {
        if (!sourceMappingsByPath.TryGetValue(caseSensitivity.PathKey((RootedPath)loc.FileName), out SourceMappedPosition[]? sourceMappingsForPath))
        {
            return null;
        }
        if (sourceMappingsForPath.Length == 0)
        {
            return null;
        }
        // slices.BinarySearchFunc(sourceMappings, loc.Pos, func(m, pos) int { return m.sourcePosition - pos })
        ReadOnlySpan<SourceMappedPosition> mappings = sourceMappingsForPath;
        int lo = 0, hi = mappings.Length;
        while (lo < hi)
        {
            int h = (int)((uint)(lo + hi) >> 1);
            if (mappings[h].sourcePosition - loc.Pos < 0)
            {
                lo = h + 1;
            }
            else
            {
                hi = h;
            }
        }
        int targetIndex = lo;

        if (targetIndex < 0 || targetIndex >= mappings.Length)
        {
            return null;
        }

        SourceMappedPosition mapping = mappings[targetIndex];
        // Closest position
        return new DocumentPosition(generatedAbsoluteFilePath, mapping.generatedPosition);
    }

    // Go: sourceMappings is kept on the struct but not read by the package; exposed for parity/debugging.
    internal Dictionary<SourceIndex, SourceMappedPosition[]> SourceMappings => sourceMappings;
}

public static partial class SourceMapUtil
{
    internal const int MissingPosition = -1;

    internal static int CompareSourcePositions(SourceMappedPosition left, SourceMappedPosition right)
    {
        return left.sourcePosition.CompareTo(right.sourcePosition);
    }

    internal static DocumentPositionMapper? CreateDocumentPositionMapper(Host host, RawSourceMap sourceMap, string? sourceRootField, bool[] nullSources, RootedFilePath mapPath)
    {
        RootedDirectoryPath mapDirectory = mapPath.Directory();
        string sourceURLPrefix = "";
        // ECMA-426 prefixes an explicit empty sourceRoot with "/", but TypeScript and
        // established consumers treat it as absent. Preserve that compatibility.
        if (sourceRootField is not null && sourceRootField != "")
        {
            sourceURLPrefix = sourceRootField;
            if (!sourceURLPrefix.EndsWith('/'))
            {
                sourceURLPrefix += "/";
            }
        }
        (RootedFilePath generatedAbsoluteFilePath, bool ok) = TryResolveSourceMapPath(sourceMap.File, mapDirectory);
        if (!ok)
        {
            return null;
        }
        string[] mapSources = sourceMap.Sources ?? [];
        bool[] unmappedSources = new bool[mapSources.Length];
        nullSources.AsSpan(0, Math.Min(nullSources.Length, unmappedSources.Length)).CopyTo(unmappedSources);
        RootedFilePath[] sourceFileAbsolutePaths = new RootedFilePath[mapSources.Length];
        for (int i = 0; i < mapSources.Length; i++)
        {
            string source = mapSources[i];
            if (unmappedSources[i])
            {
                continue;
            }
            string sourceWithPrefix = sourceURLPrefix + source;
            RootedFilePath resolved;
            if (sourceWithPrefix == "")
            {
                resolved = mapPath;
            }
            else
            {
                (resolved, ok) = TryResolveSourceMapPath(sourceWithPrefix, mapDirectory);
                if (!ok)
                {
                    unmappedSources[i] = true;
                    continue;
                }
            }
            sourceFileAbsolutePaths[i] = resolved;
        }
        CaseSensitivity caseSensitivity = host.CaseSensitivity();
        Dictionary<PathKey, List<SourceIndex>> sourceToSourceIndexMap = new(sourceFileAbsolutePaths.Length);
        for (int i = 0; i < sourceFileAbsolutePaths.Length; i++)
        {
            RootedFilePath source = sourceFileAbsolutePaths[i];
            if (unmappedSources[i])
            {
                continue;
            }
            PathKey key = caseSensitivity.PathKey((RootedPath)source);
            ref List<SourceIndex>? indices = ref CollectionsMarshal.GetValueRefOrAddDefault(sourceToSourceIndexMap, key, out _);
            (indices ??= []).Add(i);
        }

        List<MappedPosition>? decodedMappings = null;
        MappedPosition[] generatedMappings;
        Dictionary<SourceIndex, List<SourceMappedPosition>> sourceMappingLists = [];

        // getDecodedMappings()
        MappingsDecoder decoder = DecodeMappings(sourceMap.Mappings);
        foreach (Mapping mapping in decoder.Values())
        {
            // processMapping()
            int generatedPosition = -1;
            ECMALineInfo? lineInfo = host.GetECMALineInfo(generatedAbsoluteFilePath);
            if (lineInfo is not null)
            {
                generatedPosition = ScannerUtil.ComputePositionOfLineAndUTF16Character(
                    lineInfo.lineStarts,
                    mapping.GeneratedLine,
                    mapping.GeneratedCharacter,
                    lineInfo.text,
                    true /*allowEdits*/);
            }

            int sourcePosition = -1;
            if (mapping.IsSourceMapping())
            {
                int sourceIndex = mapping.SourceIndex;
                if (sourceIndex >= 0 &&
                    sourceIndex < sourceFileAbsolutePaths.Length &&
                    !unmappedSources[sourceIndex])
                {
                    ECMALineInfo? sourceLineInfo = host.GetECMALineInfo(sourceFileAbsolutePaths[sourceIndex]);
                    if (sourceLineInfo is not null)
                    {
                        int pos = ScannerUtil.ComputePositionOfLineAndUTF16Character(
                            sourceLineInfo.lineStarts,
                            mapping.SourceLine,
                            mapping.SourceCharacter,
                            sourceLineInfo.text,
                            true /*allowEdits*/);
                        sourcePosition = pos;
                    }
                }
            }

            (decodedMappings ??= []).Add(new MappedPosition(
                generatedPosition: generatedPosition,
                sourcePosition: sourcePosition,
                sourceIndex: mapping.SourceIndex,
                nameIndex: mapping.NameIndex));
        }
        if (decoder.Error() is not null)
        {
            decodedMappings = null;
        }

        // getSourceMappings()
        if (decodedMappings is not null)
        {
            foreach (MappedPosition mapping in CollectionsMarshal.AsSpan(decodedMappings))
            {
                if (!mapping.IsSourceMappedPosition())
                {
                    continue;
                }
                SourceIndex sourceIndex = mapping.sourceIndex;
                ref List<SourceMappedPosition>? list = ref CollectionsMarshal.GetValueRefOrAddDefault(sourceMappingLists, sourceIndex, out _);
                (list ??= []).Add(new SourceMappedPosition(
                    generatedPosition: mapping.generatedPosition,
                    sourcePosition: mapping.sourcePosition,
                    sourceIndex: sourceIndex,
                    nameIndex: mapping.nameIndex));
            }
        }
        Dictionary<SourceIndex, SourceMappedPosition[]> sourceMappings = new(sourceMappingLists.Count);
        foreach ((SourceIndex i, List<SourceMappedPosition> list) in sourceMappingLists)
        {
            GoSort.SortFunc(CollectionsMarshal.AsSpan(list), static (a, b) =>
            {
                Debug.Assert(a.sourceIndex == b.sourceIndex, "All source mappings should have the same source index");
                return CompareSourcePositions(a, b);
            });
            sourceMappings[i] = CoreUtil.DeduplicateSorted(list.ToArray(), static (a, b) =>
                a.generatedPosition == b.generatedPosition &&
                a.sourceIndex == b.sourceIndex &&
                a.sourcePosition == b.sourcePosition)!;
        }
        Dictionary<PathKey, SourceMappedPosition[]> sourceMappingsByPath = new(sourceToSourceIndexMap.Count);
        foreach ((PathKey path, List<SourceIndex> sourceIndices) in sourceToSourceIndexMap)
        {
            List<SourceMappedPosition>? mappings = null;
            foreach (SourceIndex sourceIndex in CollectionsMarshal.AsSpan(sourceIndices))
            {
                if (sourceMappings.TryGetValue(sourceIndex, out SourceMappedPosition[]? forIndex))
                {
                    (mappings ??= []).AddRange(forIndex);
                }
            }
            if (mappings is not null)
            {
                GoSort.SortFunc(CollectionsMarshal.AsSpan(mappings), CompareSourcePositions);
            }
            sourceMappingsByPath[path] = mappings is null ? [] : mappings.ToArray();
        }

        // getGeneratedMappings()
        generatedMappings = decodedMappings is null ? [] : decodedMappings.ToArray();
        GoSort.SortFunc(generatedMappings.AsSpan(), static (a, b) => a.generatedPosition - b.generatedPosition);
        generatedMappings = CoreUtil.DeduplicateSorted(generatedMappings, static (a, b) =>
            a.generatedPosition == b.generatedPosition &&
            a.sourceIndex == b.sourceIndex &&
            a.sourcePosition == b.sourcePosition)!;

        return new DocumentPositionMapper(
            caseSensitivity: caseSensitivity,
            sourceFileAbsolutePaths: sourceFileAbsolutePaths,
            sourceMappingsByPath: sourceMappingsByPath,
            generatedAbsoluteFilePath: generatedAbsoluteFilePath,
            generatedMappings: generatedMappings,
            sourceMappings: sourceMappings);
    }

    internal static (RootedFilePath path, bool ok) TryResolveSourceMapPath(string path, RootedDirectoryPath directory)
    {
        if (path == "")
        {
            return (default, false);
        }
        if (TsPathUtil.PathIsAbsolute(path))
        {
            return TsPathUtil.TryRootedFilePathFromAbsolute(path);
        }
        return TsPathUtil.TryRootedFilePathFromAbsolute(TsPathUtil.CombinePaths(directory.AsString(), path));
    }

    /// <summary>Go: <c>sourcemap.GetDocumentPositionMapper</c>.</summary>
    public static DocumentPositionMapper? GetDocumentPositionMapper(Host host, RootedFilePath generatedFileName)
    {
        string mapFileName = TryGetSourceMappingURLInternal(host, generatedFileName);
        if (mapFileName != "")
        {
            (string base64Object, bool matched) = TryParseBase64Url(mapFileName);
            if (matched)
            {
                if (base64Object != "")
                {
                    (string? decoded, bool ok) = DecodeBase64StdString(base64Object);
                    if (ok)
                    {
                        return ConvertDocumentToSourceMapper(host, decoded!, generatedFileName);
                    }
                }
                // Not a data URL we can parse, skip it
                mapFileName = "";
            }
        }

        List<string> possibleMapLocations = new(2);
        if (mapFileName != "")
        {
            possibleMapLocations.Add(mapFileName);
        }
        possibleMapLocations.Add(generatedFileName.AppendSuffix(".map").AsString());
        foreach (string location in possibleMapLocations)
        {
            (RootedFilePath resolvedMapFileName, bool ok) = TryResolveSourceMapPath(location, generatedFileName.Directory());
            if (!ok)
            {
                continue;
            }
            (string mapFileContents, bool found) = host.ReadFile(resolvedMapFileName);
            if (found)
            {
                return ConvertDocumentToSourceMapper(host, mapFileContents, resolvedMapFileName);
            }
        }
        return null;
    }

    /// <summary>
    /// Go: <c>base64.StdEncoding.DecodeString(s)</c> followed by <c>string(decoded)</c>. The decoded bytes become the
    /// UTF-16 text the JSON parser reads; bytes that are not valid UTF-8 are returned as a null string with ok = true
    /// so the caller fails exactly where Go's json.Unmarshal would (it rejects invalid UTF-8).
    /// </summary>
    private static (string? text, bool ok) DecodeBase64StdString(string s)
    {
        // Go's decoder (padding required, non-strict: trailing bits ignored, '\r'/'\n' skipped).
        byte[] output = new byte[(s.Length / 4 + 1) * 3];
        int written = 0;
        int i = 0;
        int n = s.Length;
        Span<int> quantum = stackalloc int[4];
        while (true)
        {
            int j = 0;
            bool padded = false;
            for (; j < 4; j++)
            {
                while (i < n && s[i] is '\r' or '\n')
                {
                    i++;
                }
                if (i == n)
                {
                    if (j == 0)
                    {
                        goto done;
                    }
                    return (null, false); // incomplete quantum (padding required)
                }
                char c = s[i++];
                if (c == '=')
                {
                    if (j < 2)
                    {
                        return (null, false);
                    }
                    if (j == 2)
                    {
                        while (i < n && s[i] is '\r' or '\n')
                        {
                            i++;
                        }
                        if (i == n || s[i] != '=')
                        {
                            return (null, false);
                        }
                        i++;
                    }
                    while (i < n && s[i] is '\r' or '\n')
                    {
                        i++;
                    }
                    if (i < n)
                    {
                        return (null, false); // trailing garbage after padding
                    }
                    padded = true;
                    break;
                }
                int v = DecodeStdBase64Char(c);
                if (v < 0)
                {
                    return (null, false);
                }
                quantum[j] = v;
            }
            int bits = (quantum[0] << 18) | (quantum[1] << 12) | (j > 2 ? quantum[2] << 6 : 0) | (j > 3 ? quantum[3] : 0);
            output[written++] = (byte)(bits >> 16);
            if (j > 2)
            {
                output[written++] = (byte)(bits >> 8);
            }
            if (j > 3)
            {
                output[written++] = (byte)bits;
            }
            if (padded)
            {
                break;
            }
        }
    done:
        ReadOnlySpan<byte> bytes = output.AsSpan(0, written);
        if (!Utf8.IsValid(bytes))
        {
            return (null, true);
        }
        return (Encoding.UTF8.GetString(bytes), true);
    }

    private static int DecodeStdBase64Char(char c) => c switch
    {
        >= 'A' and <= 'Z' => c - 'A',
        >= 'a' and <= 'z' => c - 'a' + 26,
        >= '0' and <= '9' => c - '0' + 52,
        '+' => 62,
        '/' => 63,
        _ => -1,
    };

    internal static DocumentPositionMapper? ConvertDocumentToSourceMapper(Host host, string? contents, RootedFilePath mapFileName)
    {
        ParsedRawSourceMap? parsed = contents is null ? null : TryParseRawSourceMap(contents);
        if (parsed is null || (parsed.sourceMap.Sources?.Length ?? 0) == 0 || parsed.sourceMap.File == "" || parsed.sourceMap.Mappings == "")
        {
            // invalid map
            return null;
        }

        // Don't support source maps that contain inlined sources
        if (CoreUtil.Some<string?>(parsed.sourceMap.SourcesContent, static s => s is not null))
        {
            return null;
        }

        return CreateDocumentPositionMapper(host, parsed.sourceMap, parsed.sourceRoot, parsed.nullSources, mapFileName);
    }

    internal sealed class ParsedRawSourceMap
    {
        internal required RawSourceMap sourceMap;
        internal required string? sourceRoot;
        internal required bool[] nullSources;
    }

    internal static ParsedRawSourceMap? TryParseRawSourceMap(string contents)
    {
        // Go: json.Unmarshal into rawSourceMapJSON { Version int; File string; SourceRoot *string; Sources []*string;
        // Names []string; Mappings string; SourcesContent []*string }.
        SourceMapJson.ParsedSourceMapJson? encoded = SourceMapJson.Parse(contents);
        if (encoded is null)
        {
            return null;
        }
        if (encoded.Version != 3)
        {
            return null;
        }
        int count = encoded.Sources?.Length ?? 0;
        string[] sources = new string[count];
        bool[] nullSources = new bool[count];
        for (int i = 0; i < count; i++)
        {
            string? source = encoded.Sources![i];
            if (source is null)
            {
                nullSources[i] = true;
                sources[i] = "";
                continue;
            }
            sources[i] = source;
        }
        return new ParsedRawSourceMap
        {
            sourceMap = new RawSourceMap
            {
                Version = (int)encoded.Version,
                File = encoded.File,
                Sources = sources,
                Names = encoded.Names,
                Mappings = encoded.Mappings,
                SourcesContent = encoded.SourcesContent,
            },
            sourceRoot = encoded.SourceRoot,
            nullSources = nullSources,
        };
    }

    internal static string TryGetSourceMappingURLInternal(Host host, RootedFilePath fileName)
    {
        ECMALineInfo? lineInfo = host.GetECMALineInfo(fileName);
        return TryGetSourceMappingURL(lineInfo);
    }

    // Equivalent to /^data:(?:application\/json;(?:charset=[uU][tT][fF]-8;)?base64,([A-Za-z0-9+/=]+)$)?/
    internal static (string parseableUrl, bool isBase64Url) TryParseBase64Url(string url)
    {
        ReadOnlySpan<char> rest = url;
        if (!rest.StartsWith("data:", StringComparison.Ordinal))
        {
            return ("", false);
        }
        rest = rest["data:".Length..];
        if (!rest.StartsWith("application/json;", StringComparison.Ordinal))
        {
            return ("", true);
        }
        rest = rest["application/json;".Length..];
        if (rest.StartsWith("charset=", StringComparison.Ordinal))
        {
            rest = rest["charset=".Length..];
            const string utf8Charset = "utf-8;";
            // UTF16: strings.EqualFold on "utf-8;" only folds ASCII letters here (none of u, t, f has a non-ASCII fold).
            if (rest.Length < utf8Charset.Length || !rest[..utf8Charset.Length].Equals(utf8Charset, StringComparison.OrdinalIgnoreCase))
            {
                return ("", true);
            }
            rest = rest[utf8Charset.Length..];
        }
        if (!rest.StartsWith("base64,", StringComparison.Ordinal))
        {
            return ("", true);
        }
        rest = rest["base64,".Length..];
        foreach (char r in rest)
        {
            if (!(StringUtil.IsASCIILetter(r) || StringUtil.IsDigit(r) || r == '+' || r == '/' || r == '='))
            {
                return ("", true);
            }
        }
        return (new string(rest), true);
    }
}

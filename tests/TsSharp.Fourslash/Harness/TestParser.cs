// Ported from TypeScript v7.1.2: tsc/internal/fourslash/test_parser.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Baselines.Harness;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Fourslash;

/// <summary>
/// Inserted in source files by surrounding desired text in a range with <c>[|</c> and <c>|]</c>. For example,
/// <c>[|text in range|]</c> is a range with <c>text in range</c> "selected".
/// </summary>
internal sealed class RangeMarker : MarkerOrRange
{
    internal RootedFilePath fileName;
    public TextRange Range;
    public Range LSRange;
    public Marker? Marker;

    public Position LSPos() => LSRange.Start;

    public RootedFilePath FileName() => fileName;

    public string? GetName() => Marker?.Name;

    public Location LSLocation() => new(LsConvUtil.FileNameToDocumentURI(fileName), LSRange);
}

internal sealed class Marker : MarkerOrRange
{
    internal RootedFilePath fileName;
    public int Position;
    public Position LSPosition;

    /// <summary>null for anonymous markers such as <c>{| "foo": "bar" |}</c>.</summary>
    public string? Name;

    /// <summary>Go: <c>map[string]any</c>.</summary>
    public MarkerData? Data;

    public Position LSPos() => LSPosition;

    public RootedFilePath FileName() => fileName;

    public string? GetName() => Name;

    public Marker MakerWithSymlink(RootedFilePath fileName) => new()
    {
        fileName = fileName,
        Position = Position,
        LSPosition = LSPosition,
        Name = Name,
        Data = Data,
    };
}

internal interface MarkerOrRange
{
    RootedFilePath FileName();
    Position LSPos();
    string? GetName();
}

/// <summary>The object of a marker <c>{| name: value |}</c>. As in a Go map, a name that is not there has the value null.</summary>
internal sealed class MarkerData(Dictionary<string, object?> values)
{
    public object? this[string name] => values.GetValueOrDefault(name);

    internal Dictionary<string, object?> Values => values;
}

internal sealed class TestData
{
    public required List<TestFileInfo> Files;
    public required Dictionary<string, Marker> MarkerPositions;
    public required Marker[] Markers;
    public required Dictionary<string, string> Symlinks;
    public required Dictionary<string, string> GlobalOptions;
    public required RangeMarker[] Ranges;

    internal bool isStateBaseliningEnabled() => TestParser.isStateBaseliningEnabled(GlobalOptions);
}

/// <summary>A file of a test without the markers.</summary>
internal sealed class TestFileInfo : Script
{
    internal RootedFilePath fileName;

    /// <summary>The contents of the file (with markers, etc stripped out).</summary>
    public string Content = "";

    internal bool emit;
    internal bool open;

    public RootedFilePath FileName() => fileName;

    public RootedFilePath OriginalFileName() => fileName;

    public string Text() => Content;

    public string OriginalText() => Content;

    public SpanMap? SpanMap() => null;
}

/// <summary>Go: <c>fourslashError</c>.</summary>
internal sealed class FourslashError(string message) : Exception(message);

internal static class TestParser
{
    private const string emitThisFileOption = "emitthisfile";
    private const string noOpenFileOption = "noopen";

    private sealed record testFileWithMarkers(TestFileInfo file, List<Marker> markers, List<RangeMarker> ranges);

    internal static bool isStateBaseliningEnabled(Dictionary<string, string> globalOptions) =>
        globalOptions.GetValueOrDefault("statebaseline") == "true";

    public static TestData ParseTestData(T t, string contents, string fileName)
    {
        // List of all the subfiles we've parsed out
        var files = new List<TestFileInfo>();

        var markerPositions = new Dictionary<string, Marker>();
        var markers = new List<Marker>();
        var ranges = new List<RangeMarker>();

        ParsedTestFiles parsed = TestCaseParser.ParseTestFilesAndSymlinks(contents, fileName, allowImplicitFirstFile: true);
        bool hasTSConfig = false;
        foreach (TestUnit unit in parsed.Units)
        {
            testFileWithMarkers file;
            try
            {
                file = parseFileContent(TsPathUtil.ToRootedFilePath(unit.Name, FourslashTest.rootDir), unit.Content, unit.FileOptions);
            }
            catch (FourslashError e)
            {
                t.Fatal($"Error parsing fourslash data: {e.Message}");
                throw;
            }
            files.Add(file.file);
            hasTSConfig = hasTSConfig || isConfigFile(file.file.fileName.AsString());

            markers.AddRange(file.markers);
            ranges.AddRange(file.ranges);
            foreach (Marker marker in file.markers)
            {
                if (marker.Name is null)
                {
                    // An anonymous object marker does not need a name. Markers are only set into markerPositions if they have a name.
                    if (marker.Data is not null) continue;
                    t.Fatal($"Marker at position {marker.Position} is unnamed");
                }
                if (!markerPositions.TryAdd(marker.Name, marker))
                {
                    t.Fatal($"Duplicate marker name: \"{marker.Name}\" at {marker.Position} and {markerPositions[marker.Name].Position}");
                }
            }
        }

        if (hasTSConfig && hasUnsupportedGlobalOptionsWithConfig(parsed.GlobalOptions) && !isStateBaseliningEnabled(parsed.GlobalOptions))
        {
            t.Fatal("It is not allowed to use global options along with config files.");
        }

        return new TestData
        {
            Files = files,
            MarkerPositions = markerPositions,
            Markers = [.. markers],
            Symlinks = parsed.Symlinks,
            GlobalOptions = parsed.GlobalOptions,
            Ranges = [.. ranges],
        };
    }

    private static bool hasUnsupportedGlobalOptionsWithConfig(Dictionary<string, string> globalOptions)
    {
        foreach (string option in globalOptions.Keys)
        {
            if (option.ToLowerInvariant() is not ("symlink" or "link" or "usecasesensitivefilenames")) return true;
        }
        return false;
    }

    internal static bool isConfigFile(string fileName) =>
        fileName.EndsWith("tsconfig.json", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith("jsconfig.json", StringComparison.OrdinalIgnoreCase);

    private sealed record locationInformation(int position, int sourcePosition, int sourceLine, int sourceColumn)
    {
        internal Marker? marker;
    }

    private enum parserState
    {
        stateNone,
        stateInSlashStarMarker,
        stateInObjectMarker,
    }

    // UTF16: positions count UTF-16 units (Go: bytes). A column counts characters in both, but only error messages use it.
    private static testFileWithMarkers parseFileContent(RootedFilePath fileName, string content, IReadOnlyDictionary<string, string> fileOptions)
    {
        content = chompLeadingSpace(content);

        // The file content (minus metacharacters) so far
        var output = new StringBuilder();

        var markers = new List<Marker>();

        // A stack of the open range markers that are still unclosed
        var openRanges = new List<locationInformation>();
        // A list of closed ranges we've collected so far
        var rangeMarkers = new List<RangeMarker>();

        // The total number of metacharacters removed from the file (so far)
        int difference = 0;

        // One-based current position data
        int line = 1;
        int column = 1;

        // The current marker (or maybe multi-line comment?) we're parsing, possibly
        locationInformation? openMarker = null;

        // The latest position of the start of an unflushed plain text area
        int lastNormalCharPosition = 0;

        void flush(int lastSafeCharIndex) =>
            output.Append(content, lastNormalCharPosition, (lastSafeCharIndex != -1 ? lastSafeCharIndex : content.Length) - lastNormalCharPosition);

        parserState state = parserState.stateNone;
        char previousCharacter = content.Length > 0 ? content[0] : '\uFFFD';
        for (int i = 1; i < content.Length; i++)
        {
            char currentCharacter = content[i];
            switch (state)
            {
                case parserState.stateNone:
                    if (previousCharacter == '[' && currentCharacter == '|')
                    {
                        // found a range start
                        openRanges.Add(new locationInformation(i - 1 - difference, i - 1, line, column));
                        // copy all text up to marker position
                        flush(i - 1);
                        lastNormalCharPosition = i + 1;
                        difference += 2;
                    }
                    else if (previousCharacter == '|' && currentCharacter == ']')
                    {
                        // found a range end
                        if (openRanges.Count == 0) throw reportError(fileName, line, column, "Found range end with no matching start.");
                        locationInformation rangeStart = openRanges[^1];
                        openRanges.RemoveAt(openRanges.Count - 1);

                        rangeMarkers.Add(new RangeMarker
                        {
                            fileName = fileName,
                            Range = new TextRange(rangeStart.position, i - 1 - difference),
                            Marker = rangeStart.marker,
                        });

                        // copy all text up to range marker position
                        flush(i - 1);
                        lastNormalCharPosition = i + 1;
                        difference += 2;
                    }
                    else if (previousCharacter == '/' && currentCharacter == '*' && (i + 1 >= content.Length || content[i + 1] != '/'))
                    {
                        // found a possible marker start
                        state = parserState.stateInSlashStarMarker;
                        openMarker = new locationInformation(i - 1 - difference, i - 1, line, column - 1);
                    }
                    else if (previousCharacter == '{' && currentCharacter == '|')
                    {
                        // found an object marker start
                        state = parserState.stateInObjectMarker;
                        openMarker = new locationInformation(i - 1 - difference, i - 1, line, column);
                        flush(i - 1);
                    }
                    break;
                case parserState.stateInObjectMarker:
                    // Object markers are only ever terminated by |} and have no content restrictions
                    if (previousCharacter == '|' && currentCharacter == '}')
                    {
                        string objectMarkerData = content[(openMarker!.sourcePosition + 2)..(i - 1)].Trim();
                        addMarker(getObjectMarker(fileName, openMarker, objectMarkerData));

                        // Set the current start to point to the end of the current marker to ignore its text
                        lastNormalCharPosition = i + 1;
                        difference += i + 1 - openMarker.sourcePosition;

                        // Reset the state
                        openMarker = null;
                        state = parserState.stateNone;
                    }
                    break;
                case parserState.stateInSlashStarMarker:
                    if (previousCharacter == '*' && currentCharacter == '/')
                    {
                        // Record the marker
                        // start + 2 to ignore the */, -1 on the end to ignore the * (/ is next)
                        addMarker(new Marker
                        {
                            fileName = fileName,
                            Position = openMarker!.position,
                            Name = content[(openMarker.sourcePosition + 2)..(i - 1)].Trim(),
                        });

                        // Set the current start to point to the end of the current marker to ignore its text
                        flush(openMarker.sourcePosition);
                        lastNormalCharPosition = i + 1;
                        difference += i + 1 - openMarker.sourcePosition;

                        // Reset the state
                        openMarker = null;
                        state = parserState.stateNone;
                    }
                    else if (!(char.IsAsciiLetterOrDigit(currentCharacter) || currentCharacter is '$' or '_'))
                    {
                        // Invalid marker character
                        if (currentCharacter == '*' && i < content.Length - 1 && content[i + 1] == '/')
                        {
                            // The marker is about to be closed, ignore the 'invalid' char
                        }
                        else
                        {
                            // We've hit a non-valid marker character, so we were actually in a block comment
                            // Bail out the text we've gathered so far back into the output
                            flush(i);
                            lastNormalCharPosition = i;
                            openMarker = null;
                            state = parserState.stateNone;
                        }
                    }
                    break;
            }
            if (currentCharacter == '\n' && previousCharacter == '\r')
            {
                // Ignore trailing \n after \r
                continue;
            }
            else if (currentCharacter is '\n' or '\r')
            {
                line++;
                column = 1;
                continue;
            }
            column++;
            // reset to avoid accidentally reusing marker delimiters as part of other markers
            previousCharacter = i >= lastNormalCharPosition ? currentCharacter : '\uFFFD';
        }

        void addMarker(Marker marker)
        {
            if (openRanges.Count > 0) openRanges[^1].marker = marker;
            markers.Add(marker);
        }

        // Add the remaining text
        flush(-1);

        if (openRanges.Count > 0) throw reportError(fileName, openRanges[0].sourceLine, openRanges[0].sourceColumn, "Unterminated range.");
        if (openMarker is not null) throw reportError(fileName, openMarker.sourceLine, openMarker.sourceColumn, "Unterminated marker.");

        string outputString = output.ToString();
        // Set LS positions for markers
        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(outputString);
        var converters = new testConverters(_ => lineMap);

        var testFileInfo = new TestFileInfo
        {
            fileName = fileName,
            Content = outputString,
            emit = fileOptions.GetValueOrDefault(emitThisFileOption) == "true",
            open = fileOptions.GetValueOrDefault(noOpenFileOption) != "true",
        };

        GoSort.SortStableFunc(rangeMarkers, (a, b) =>
        {
            if (a.Range.Pos != b.Range.Pos) return a.Range.Pos - b.Range.Pos;
            return b.Range.End - a.Range.End;
        });

        foreach (Marker marker in markers)
        {
            marker.LSPosition = converters.PositionToLineAndCharacter(testFileInfo, marker.Position);
        }
        foreach (RangeMarker rangeMarker in rangeMarkers)
        {
            rangeMarker.LSRange = new Range(
                converters.PositionToLineAndCharacter(testFileInfo, rangeMarker.Range.Pos),
                converters.PositionToLineAndCharacter(testFileInfo, rangeMarker.Range.End));
        }

        return new testFileWithMarkers(testFileInfo, markers, rangeMarkers);
    }

    private static Marker getObjectMarker(RootedFilePath fileName, locationInformation location, string text)
    {
        // Attempt to parse the marker value as JSON
        Exception? e = JsonUtil.Unmarshal("{ " + text + " }", out object? v);
        if (e is not null)
        {
            throw reportError(fileName, location.sourceLine, location.sourceColumn, "Unable to parse marker text " + text);
        }
        if (v is not Dictionary<string, object?> { Count: > 0 } markerValue)
        {
            throw reportError(fileName, location.sourceLine, location.sourceColumn, "Object markers can not be empty");
        }

        return new Marker
        {
            fileName = fileName,
            Position = location.position,
            Data = new MarkerData(markerValue),
            // Object markers can be anonymous
            Name = markerValue.GetValueOrDefault("name") is string { Length: > 0 } name ? name : null,
        };
    }

    private static FourslashError reportError(RootedFilePath fileName, int line, int col, string message) =>
        new($"{fileName.AsString()} ({line},{col}): {message}");

    private static string chompLeadingSpace(string content)
    {
        string[] lines = content.Split('\n');
        foreach (string line in lines)
        {
            if (line.Length > 0 && line[0] != ' ') return content;
        }
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length > 0) lines[i] = lines[i][1..];
        }
        return string.Join('\n', lines);
    }
}

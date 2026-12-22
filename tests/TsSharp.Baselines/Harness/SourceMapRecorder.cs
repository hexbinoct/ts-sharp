// Ported from TypeScript v7.1.2: tsc/internal/testutil/harnessutil/sourcemap_recorder.go and
//   harnessutil.go (CompilationResult.GetSourceMapRecord)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Scanning;
using TsSharp.SourceMap;
using TsSharp.TsPath;

namespace TsSharp.Baselines.Harness;

/// <summary>sourcemap_recorder.go: writerAggregator.</summary>
internal sealed class WriterAggregator
{
    private readonly StringBuilder _sb = new();

    public void WriteString(string s) => _sb.Append(s);

    public void WriteLine(string s) => _sb.Append(s).Append("\r\n");

    public override string ToString() => _sb.ToString();
}

internal sealed class SourceMapSpanWithDecodeErrors
{
    public Mapping SourceMapSpan;
    public List<string> DecodeErrors;
}

internal sealed class SourceMapDecoder
{
    private readonly string _sourceMapMappings;
    private readonly MappingsDecoder _mappings;

    public SourceMapDecoder(RawSourceMap sourceMap)
    {
        _sourceMapMappings = sourceMap.Mappings;
        _mappings = SourceMapUtil.DecodeMappings(sourceMap.Mappings);
    }

    public (Mapping span, Exception error) DecodeNextEncodedSourceMapSpan()
    {
        var (value, done) = _mappings.Next();
        if (done)
        {
            var error = _mappings.Error() ?? new Exception("No encoded entry found");
            return (_mappings.State(), error);
        }
        return (value, null);
    }

    public bool HasCompletedDecoding() => _mappings.Pos() == _sourceMapMappings.Length;

    public string GetRemainingDecodeString() => _sourceMapMappings[_mappings.Pos()..];
}

internal sealed class SourceMapSpanWriter
{
    internal readonly WriterAggregator sourceMapRecorder;
    private readonly string[] sourceMapSources;
    private readonly string[] sourceMapNames;
    internal readonly TestFile jsFile;
    internal readonly int[] jsLineMap;
    internal string tsCode = "";
    internal int[] tsLineMap = [];
    internal List<SourceMapSpanWithDecodeErrors> spansOnSingleLine = [];
    internal int prevWrittenSourcePos;
    internal int nextJsLineToWrite;
    internal bool spanMarkerContinues;
    private readonly SourceMapDecoder sourceMapDecoder;

    public SourceMapSpanWriter(WriterAggregator sourceMapRecorder, RawSourceMap sourceMap, TestFile jsFile)
    {
        this.sourceMapRecorder = sourceMapRecorder;
        sourceMapSources = sourceMap.Sources ?? [];
        sourceMapNames = sourceMap.Names ?? [];
        this.jsFile = jsFile;
        jsLineMap = CoreUtil.ComputeECMALineStarts(jsFile.Content);
        sourceMapDecoder = new SourceMapDecoder(sourceMap);

        sourceMapRecorder.WriteLine("===================================================================");
        sourceMapRecorder.WriteLine("JsFile: " + sourceMap.File);
        sourceMapRecorder.WriteLine("mapUrl: " + SourceMapUtil.TryGetSourceMappingURL(SourceMapUtil.CreateECMALineInfo(jsFile.Content, jsLineMap)));
        sourceMapRecorder.WriteLine("sourceRoot: " + sourceMap.SourceRoot);
        sourceMapRecorder.WriteLine("sources: " + string.Join(",", sourceMapSources));
        if (sourceMap.SourcesContent is { Length: > 0 })
        {
            sourceMapRecorder.WriteLine("sourcesContent: " + SourceMapJson.MarshalStringPointers(sourceMap.SourcesContent));
        }
        sourceMapRecorder.WriteLine("===================================================================");
    }

    internal string GetSourceMapSpanString(Mapping mapEntry, bool getAbsentNameIndex)
    {
        var mapString = new StringBuilder();
        mapString.Append(CultureInfo.InvariantCulture, $"Emitted({mapEntry.GeneratedLine + 1}, {mapEntry.GeneratedCharacter + 1})");
        if (mapEntry.IsSourceMapping())
        {
            mapString.Append(CultureInfo.InvariantCulture, $" Source({mapEntry.SourceLine + 1}, {mapEntry.SourceCharacter + 1}) + SourceIndex({mapEntry.SourceIndex})");
            if (mapEntry.NameIndex >= 0 && mapEntry.NameIndex < sourceMapNames.Length)
            {
                mapString.Append(" name (").Append(sourceMapNames[mapEntry.NameIndex]).Append(')');
            }
            else
            {
                if (mapEntry.NameIndex != SourceMapUtil.MissingName || getAbsentNameIndex)
                {
                    mapString.Append(CultureInfo.InvariantCulture, $" nameIndex ({mapEntry.NameIndex})");
                }
            }
        }
        return mapString.ToString();
    }

    public void RecordSourceMapSpan(Mapping sourceMapSpan)
    {
        // verify the decoded span is same as the new span
        var (decodedSpan, decodeError) = sourceMapDecoder.DecodeNextEncodedSourceMapSpan();
        List<string> decodeErrors = null;
        if (decodeError != null || !decodedSpan.Equals(sourceMapSpan))
        {
            if (decodeError != null)
            {
                decodeErrors = ["!!^^ !!^^ There was decoding error in the sourcemap at this location: " + decodeError.Message];
            }
            else
            {
                decodeErrors = ["!!^^ !!^^ The decoded span from sourcemap's mapping entry does not match what was encoded for this span:"];
            }
            decodeErrors.Add(
                "!!^^ !!^^ Decoded span from sourcemap's mappings entry: " +
                GetSourceMapSpanString(decodedSpan, true) +
                " Span encoded by the emitter:" +
                GetSourceMapSpanString(sourceMapSpan, true));
        }

        if (spansOnSingleLine.Count > 0 && spansOnSingleLine[0].SourceMapSpan.GeneratedLine != sourceMapSpan.GeneratedLine)
        {
            // On different line from the one that we have been recording till now,
            WriteRecordedSpans();
            spansOnSingleLine = [];
        }
        spansOnSingleLine.Add(new SourceMapSpanWithDecodeErrors { SourceMapSpan = sourceMapSpan, DecodeErrors = decodeErrors });
    }

    public void RecordNewSourceFileSpan(Mapping sourceMapSpan, string newSourceFileCode)
    {
        bool continuesLine = false;
        if (spansOnSingleLine.Count > 0 && spansOnSingleLine[0].SourceMapSpan.GeneratedCharacter == sourceMapSpan.GeneratedLine) // !!! char == line seems like a bug in Strada?
        {
            WriteRecordedSpans();
            spansOnSingleLine = [];
            nextJsLineToWrite--; // walk back one line to reprint the line
            continuesLine = true;
        }

        RecordSourceMapSpan(sourceMapSpan);

        if (spansOnSingleLine.Count != 1)
        {
            throw new InvalidOperationException("expected a single span");
        }

        sourceMapRecorder.WriteLine("-------------------------------------------------------------------");
        if (continuesLine)
        {
            sourceMapRecorder.WriteLine(string.Create(CultureInfo.InvariantCulture, $"emittedFile:{jsFile.UnitName} ({sourceMapSpan.GeneratedLine + 1}, {sourceMapSpan.GeneratedCharacter + 1})"));
        }
        else
        {
            sourceMapRecorder.WriteLine("emittedFile:" + jsFile.UnitName);
        }
        sourceMapRecorder.WriteLine("sourceFile:" + sourceMapSources[spansOnSingleLine[0].SourceMapSpan.SourceIndex]);
        sourceMapRecorder.WriteLine("-------------------------------------------------------------------");

        tsLineMap = CoreUtil.ComputeECMALineStarts(newSourceFileCode);
        tsCode = newSourceFileCode;
        prevWrittenSourcePos = 0;
    }

    public void Close()
    {
        // Write the lines pending on the single line
        WriteRecordedSpans();

        if (!sourceMapDecoder.HasCompletedDecoding())
        {
            sourceMapRecorder.WriteLine("!!!! **** There are more source map entries in the sourceMap's mapping than what was encoded");
            sourceMapRecorder.WriteLine("!!!! **** Remaining decoded string: " + sourceMapDecoder.GetRemainingDecodeString());
        }

        // write remaining js lines
        WriteJsFileLines(jsLineMap.Length);
    }

    internal static string GetTextOfLine(int line, int[] lineMap, string code)
    {
        int startPos = lineMap[line];
        int endPos = line + 1 < lineMap.Length ? lineMap[line + 1] : code.Length;
        string text = code[startPos..endPos];
        if (line == 0)
        {
            return StringUtil.RemoveByteOrderMark(text);
        }
        return text;
    }

    internal void WriteJsFileLines(int endJsLine)
    {
        for (; nextJsLineToWrite < endJsLine; nextJsLineToWrite++)
        {
            sourceMapRecorder.WriteString(">>>" + GetTextOfLine(nextJsLineToWrite, jsLineMap, jsFile.Content));
        }
    }

    private void WriteRecordedSpans() => new RecordedSpanWriter(this).WriteRecordedSpans();
}

internal sealed class RecordedSpanWriter(SourceMapSpanWriter w)
{
    private readonly List<string> markerIds = [];
    private int prevEmittedCol;

    private string GetMarkerId(int markerIndex)
    {
        string markerId;
        if (w.spanMarkerContinues)
        {
            if (markerIndex != 0)
            {
                throw new InvalidOperationException("expected markerIndex to be 0");
            }
            markerId = "1->";
        }
        else
        {
            markerId = (markerIndex + 1).ToString(CultureInfo.InvariantCulture);
            if (markerId.Length < 2)
            {
                markerId += " ";
            }
            markerId += ">";
        }
        return markerId;
    }

    private void IterateSpans(Action<SourceMapSpanWithDecodeErrors, int> fn)
    {
        prevEmittedCol = 0;
        for (int i = 0; i < w.spansOnSingleLine.Count; i++)
        {
            fn(w.spansOnSingleLine[i], i);
            prevEmittedCol = w.spansOnSingleLine[i].SourceMapSpan.GeneratedCharacter;
        }
    }

    private void WriteSourceMapIndent(int indentLength, string indentPrefix)
    {
        w.sourceMapRecorder.WriteString(indentPrefix);
        for (int i = 0; i < indentLength; i++)
        {
            w.sourceMapRecorder.WriteString(" ");
        }
    }

    private void WriteSourceMapMarker(SourceMapSpanWithDecodeErrors currentSpan, int index) =>
        WriteSourceMapMarkerEx(currentSpan, index, currentSpan.SourceMapSpan.GeneratedCharacter, false);

    private void WriteSourceMapMarkerEx(SourceMapSpanWithDecodeErrors currentSpan, int index, int endColumn, bool endContinues)
    {
        string markerId = GetMarkerId(index);
        markerIds.Add(markerId);
        WriteSourceMapIndent(prevEmittedCol, markerId);
        for (int i = prevEmittedCol; i < endColumn; i++)
        {
            w.sourceMapRecorder.WriteString("^");
        }
        if (endContinues)
        {
            w.sourceMapRecorder.WriteString("->");
        }
        w.sourceMapRecorder.WriteLine("");
        w.spanMarkerContinues = endContinues;
    }

    private void WriteSourceMapSourceText(SourceMapSpanWithDecodeErrors currentSpan, int index)
    {
        // Convert UTF-16 character offset from the source map to a byte position.
        int sourcePos = ScannerUtil.ComputePositionOfLineAndUTF16Character(
            w.tsLineMap,
            currentSpan.SourceMapSpan.SourceLine,
            currentSpan.SourceMapSpan.SourceCharacter,
            w.tsCode,
            true /*allowEdits*/);
        string sourceText = "";
        if (w.prevWrittenSourcePos < sourcePos)
        {
            // Position that goes forward, get text
            sourceText = w.tsCode[w.prevWrittenSourcePos..sourcePos];
        }

        // If there are decode errors, write
        foreach (string decodeError in currentSpan.DecodeErrors ?? [])
        {
            WriteSourceMapIndent(prevEmittedCol, markerIds[index]);
            w.sourceMapRecorder.WriteLine(decodeError);
        }

        int[] tsCodeLineMap = CoreUtil.ComputeECMALineStarts(sourceText);
        for (int i = 0; i < tsCodeLineMap.Length; i++)
        {
            if (i == 0)
            {
                WriteSourceMapIndent(prevEmittedCol, markerIds[index]);
            }
            else
            {
                WriteSourceMapIndent(prevEmittedCol, "  >");
            }
            w.sourceMapRecorder.WriteString(SourceMapSpanWriter.GetTextOfLine(i, tsCodeLineMap, sourceText));
            if (i == tsCodeLineMap.Length - 1)
            {
                w.sourceMapRecorder.WriteLine("");
            }
        }

        w.prevWrittenSourcePos = sourcePos;
    }

    private void WriteSpanDetails(SourceMapSpanWithDecodeErrors currentSpan, int index) =>
        w.sourceMapRecorder.WriteLine(markerIds[index] + w.GetSourceMapSpanString(currentSpan.SourceMapSpan, false));

    public void WriteRecordedSpans()
    {
        if (w.spansOnSingleLine.Count > 0)
        {
            int currentJsLine = w.spansOnSingleLine[0].SourceMapSpan.GeneratedLine;

            // Write js line
            w.WriteJsFileLines(currentJsLine + 1);

            // Emit markers
            IterateSpans(WriteSourceMapMarker);

            string jsFileText = SourceMapSpanWriter.GetTextOfLine(currentJsLine + 1, w.jsLineMap, w.jsFile.Content); // TODO: Strada is wrong here, we should be looking at `currentJsLine`, not `currentJsLine+1`
            // UTF16: Go's len(jsFileText) is the line's UTF-8 byte length.
            int jsFileTextLength = TsSharp.Baselines.TsBaseline.TsBaselineUtil.Utf8Length(jsFileText);
            if (prevEmittedCol < jsFileTextLength - 1)
            {
                // There is remaining text on this line that will be part of next source span so write marker that continues
                WriteSourceMapMarkerEx(null, w.spansOnSingleLine.Count, jsFileTextLength - 1, true);
            }

            // Emit Source text
            IterateSpans(WriteSourceMapSourceText);

            // Emit column number etc
            IterateSpans(WriteSpanDetails);

            w.sourceMapRecorder.WriteLine("---");
        }
    }
}

public static class SourceMapRecord
{
    /// <summary>harnessutil.go: CompilationResult.GetSourceMapRecord.</summary>
    public static string GetSourceMapRecord(CompilationResult c)
    {
        if (c.Result == null || c.Result.SourceMaps is not { Count: > 0 })
        {
            return "";
        }
        var sourceMapRecorder = new WriterAggregator();
        foreach (var sourceMapData in c.Result.SourceMaps)
        {
            SourceFile prevSourceFile = null;
            TestFile currentFile;
            if (TsPathUtil.IsDeclarationFileName(sourceMapData.GeneratedFile))
            {
                currentFile = c.DTS.GetOrZero(TsPathUtil.ToRootedFilePath(sourceMapData.GeneratedFile, c.CurrentDirectory()));
            }
            else
            {
                currentFile = c.JS.GetOrZero(TsPathUtil.ToRootedFilePath(sourceMapData.GeneratedFile, c.CurrentDirectory()));
            }

            var sourceMapSpanWriter = new SourceMapSpanWriter(sourceMapRecorder, sourceMapData.SourceMap, currentFile);
            var mapper = SourceMapUtil.DecodeMappings(sourceMapData.SourceMap.Mappings);
            foreach (Mapping decodedSourceMapping in mapper.Values())
            {
                if (!decodedSourceMapping.IsSourceMapping())
                {
                    sourceMapSpanWriter.RecordSourceMapSpan(decodedSourceMapping);
                    continue;
                }
                var currentSourceFile = c.Program.GetSourceFile(TsPathUtil.ToRootedFilePath(
                    sourceMapData.InputSourceFileNames[decodedSourceMapping.SourceIndex],
                    c.CurrentDirectory()));
                if (currentSourceFile != prevSourceFile)
                {
                    if (currentSourceFile != null)
                    {
                        sourceMapSpanWriter.RecordNewSourceFileSpan(decodedSourceMapping, currentSourceFile.OriginalText());
                    }
                    prevSourceFile = currentSourceFile;
                }
                else
                {
                    sourceMapSpanWriter.RecordSourceMapSpan(decodedSourceMapping);
                }
            }
            sourceMapSpanWriter.Close();
        }
        return sourceMapRecorder.ToString();
    }
}

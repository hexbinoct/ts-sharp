// Ported from TypeScript v7.1.2: tsc/internal/ls/source_map.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.OutputPathing;
using TsSharp.SourceMap;
using TsSharp.SpanMapping;
using TsSharp.TsPath;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    /// <summary>
    /// sourceFileRangeToLSPLocation maps a range from an arbitrary program SourceFile to an LSP location,
    /// composing content-mapper span maps and declaration source maps as needed. LS features should use this
    /// for cross-file results instead of calling getMappedLocation or lsconv.ToLSPLocation directly.
    /// This unfiltered form is appropriate for diagnostics and text edits.
    /// </summary>
    internal (Location location, Fidelity fidelity) sourceFileRangeToLSPLocation(SourceFile file, TextRange fileRange) =>
        file.ContentMapper() != ""
            ? converters.ToLSPLocation(file, fileRange)
            : getMappedLocation(file.FileName(), fileRange);

    /// <summary>
    /// sourceFileRangeToLSPLocationForFeature is the preferred conversion for visible LS results that may
    /// come from another file. It applies content-mapper feature filtering and follows declaration source maps.
    /// Do not use it for diagnostics or text edits.
    /// </summary>
    internal (Location location, Fidelity fidelity) sourceFileRangeToLSPLocationForFeature(SourceFile file, TextRange fileRange, Feature feature) =>
        file.ContentMapper() != ""
            ? converters.ToLSPLocationForFeature(file, fileRange, feature)
            : getMappedLocation(file.FileName(), fileRange);

    /// <summary>
    /// getMappedLocation follows declaration source maps from a .d.ts range to its source location.
    /// It is an implementation detail of sourceFileRangeToLSPLocation; LS features should not call it directly,
    /// because it does not preserve a content-mapper projection or apply span-map feature filtering.
    /// </summary>
    internal (Location location, Fidelity fidelity) getMappedLocation(RootedFilePath fileName, TextRange fileRange)
    {
        if (tryGetSourcePosition(fileName, fileRange.Pos) is { } startPos)
        {
            int end = tryGetSourcePosition(fileName, fileRange.End) is { } endPos && endPos.FileName == startPos.FileName && endPos.Pos >= startPos.Pos
                ? endPos.Pos
                // When end doesn't map, maps to a different source file (e.g. in a .d.ts with a
                // multi-source source map from --outFile compilation), or maps to a position before
                // start (non-monotonic source map mappings), approximate the end position.
                : startPos.Pos + fileRange.Len;
            fileName = startPos.FileName;
            fileRange = new TextRange(startPos.Pos, end);
        }
        var (lspRange, fidelity) = createLspRangeFromRange(fileRange, getScript(fileName));
        return (new Location { Uri = LsConvUtil.FileNameToDocumentURI(fileName), Range = lspRange }, fidelity);
    }

    /// <summary>The text of a file that need not be in the program. Null if there is no such file.</summary>
    internal Script getScript(RootedFilePath fileName)
    {
        var (text, ok) = host.ReadFile(fileName);
        return ok ? new Converters.originalTextScript(fileName, text) : null;
    }

    internal DocumentPosition? tryGetSourcePosition(RootedFilePath fileName, int position)
    {
        var newPos = tryGetSourcePositionWorker(fileName, position);
        if (newPos != null && !ReadFile(newPos.Value.FileName).ok) // File doesn't exist
        {
            return null;
        }
        return newPos;
    }

    internal DocumentPosition? tryGetSourcePositionWorker(RootedFilePath fileName, int position)
    {
        if (!fileName.IsDeclarationFile())
        {
            return null;
        }

        var positionMapper = GetDocumentPositionMapper(fileName);
        if (positionMapper?.GetSourcePosition(new DocumentPosition(fileName, position)) is not { } documentPos)
        {
            return null;
        }
        return tryGetSourcePositionWorker(documentPos.FileName, documentPos.Pos) ?? documentPos;
    }

    internal DocumentPosition? tryGetGeneratedPosition(RootedFilePath fileName, int position)
    {
        var newPos = tryGetGeneratedPositionWorker(fileName, position);
        if (newPos != null && !ReadFile(newPos.Value.FileName).ok) // File doesn't exist
        {
            return null;
        }
        return newPos;
    }

    internal DocumentPosition? tryGetGeneratedPositionWorker(RootedFilePath fileName, int position)
    {
        if (fileName.IsDeclarationFile())
        {
            return null;
        }

        if (program == null || program.GetSourceFile(fileName) == null)
        {
            return null;
        }

        // If this is source file of project reference source (instead of redirect) there is no generated position
        if (program.IsSourceFromProjectReference(program.PathKeyForFileName(fileName)))
        {
            return null;
        }

        var declarationFileName = OutputPathsUtil.GetOutputDeclarationFileNameWorker(fileName, program.Options(), program);
        var positionMapper = GetDocumentPositionMapper(declarationFileName);
        if (positionMapper?.GetGeneratedPosition(new DocumentPosition(fileName, position)) is not { } documentPos)
        {
            return null;
        }
        return tryGetGeneratedPositionWorker(documentPos.FileName, documentPos.Pos) ?? documentPos;
    }
}

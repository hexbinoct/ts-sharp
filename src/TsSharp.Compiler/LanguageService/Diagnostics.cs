// Ported from TypeScript v7.1.2: tsc/internal/ls/diagnostics.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.SpanMapping;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// getAllDiagnostics collects all diagnostics for a file: syntactic, semantic,
    /// suggestion, and (when declarations are emitted) declaration diagnostics.
    /// </summary>
    internal static List<Diagnostic> getAllDiagnostics(Context ctx, Program program, SourceFile file)
    {
        var diags = new List<Diagnostic>();
        foreach (var sourceFile in (ReadOnlySpan<SourceFile>)[file, .. file.SupplementalSourceFiles() ?? []])
        {
            diags.AddRange(program.GetSyntacticDiagnostics(ctx, sourceFile) ?? []);
            diags.AddRange(program.GetSemanticDiagnostics(ctx, sourceFile) ?? []);
            diags.AddRange(program.GetSuggestionDiagnostics(ctx, sourceFile) ?? []);
            if (program.Options().GetEmitDeclarations())
            {
                diags.AddRange(program.GetDeclarationDiagnostics(ctx, sourceFile) ?? []);
            }
        }
        return diags;
    }

    /// <summary>
    /// isSynthesizedContentMappedDiagnostic reports whether diag is a compiler diagnostic on a content-mapped
    /// file whose location lies entirely in synthesized virtual code with no counterpart in the original
    /// file, and so has no meaningful position to report against the original file.
    /// </summary>
    internal static bool isSynthesizedContentMappedDiagnostic(Diagnostic diag)
    {
        var spanMap = diag.File()?.SpanMap();
        return spanMap != null && diag.Source() == "" && spanMap.VirtualToOriginalSpan(diag.Loc()).fidelity == Fidelity.None;
    }

    /// <summary>
    /// aggregateSynthesizedDiagnostics builds a single diagnostic at the top of a content-mapped file standing
    /// in for compiler diagnostics located in synthesized code with no original location. The originals are
    /// attached as related information so their messages are surfaced rather than silently dropped. (A later
    /// change will point the related locations at a read-only view of the file's virtual TypeScript.)
    /// </summary>
    internal static Diagnostic aggregateSynthesizedDiagnostics(SourceFile file, List<Diagnostic> diags)
    {
        var aggregate = AstUtil.NewDiagnostic(
            file,
            new TextRange(0, 0),
            Diagnostics.Virtual_code_produced_by_the_content_mapper_0_has_problems_with_no_corresponding_location_in_this_file,
            file.ContentMapper());
        aggregate.SetRelatedInfo(diags);
        aggregate.SetCategory(worstCategory(diags));
        return aggregate;
    }

    internal static Category worstCategory(List<Diagnostic> diags)
    {
        var worst = diags[0].Category();
        foreach (var diag in diags)
        {
            switch (diag.Category())
            {
                case Category.Error:
                    return Category.Error;
                case Category.Warning:
                    worst = Category.Warning;
                    break;
            }
        }
        return worst;
    }
}

public sealed partial class LanguageService
{
    public (DocumentDiagnosticResponse response, Exception err) ProvideDiagnostics(Context ctx, DocumentUri uri)
    {
        var (program, file) = getProgramAndFile(uri);

        LspDiagnostic[] items = UserPreferences().ValidateEnabled.IsFalse()
            ? []
            : toLSPDiagnostics(ctx, LanguageServiceUtil.getAllDiagnostics(ctx, program, file));
        return (new RelatedFullDocumentDiagnosticReport { Items = items }, null);
    }

    internal LspDiagnostic[] toLSPDiagnostics(Context ctx, List<Diagnostic> diagnostics)
    {
        bool reportStyleChecksAsWarnings = UserPreferences().ReportStyleChecksAsWarnings.IsTrue();
        var lspDiagnostics = new List<LspDiagnostic>(diagnostics.Count);
        // Compiler diagnostics located entirely in a content-mapped file's synthesized code have no location
        // in the original file. Collect them per file and surface them through a single aggregate at the top
        // of the file (with the real messages as related information) rather than dropping them or scattering
        // them at position 0.
        OrderedDictionary<SourceFile, List<Diagnostic>> synthesizedByFile = null;
        foreach (var diag in diagnostics)
        {
            if (LanguageServiceUtil.isSynthesizedContentMappedDiagnostic(diag))
            {
                synthesizedByFile ??= [];
                if (!synthesizedByFile.TryGetValue(diag.File(), out var ofFile))
                {
                    synthesizedByFile.Add(diag.File(), ofFile = []);
                }
                ofFile.Add(diag);
                continue;
            }
            lspDiagnostics.Add(LsConvUtil.DiagnosticToLSPPull(ctx, converters, diag, reportStyleChecksAsWarnings));
        }
        foreach (var (file, diags) in synthesizedByFile ?? [])
        {
            var aggregate = LanguageServiceUtil.aggregateSynthesizedDiagnostics(file, diags);
            lspDiagnostics.Add(LsConvUtil.DiagnosticToLSPPull(ctx, converters, aggregate, reportStyleChecksAsWarnings));
        }
        return lspDiagnostics.ToArray();
    }
}

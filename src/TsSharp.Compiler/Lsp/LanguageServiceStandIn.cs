// Ported from TypeScript v7.1.2: tsc/internal/ls/languageservice.go, diagnostics.go (what diagnostics and formatting need)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;

namespace TsSharp.LanguageServices;

/// <summary>
/// TODO(port): a stand-in for the class of docs/M8.md lane L2, with its names. Delete this file when that one arrives, and
/// give it a Host in <see cref="Lsp.SingleProjectSession"/>.
/// </summary>
public sealed partial class LanguageService(Program program, Converters converters, UserPreferences preferences)
{
    internal readonly Converters converters = converters;

    public Program GetProgram() => program;

    public UserPreferences UserPreferences() => preferences;

    public FormatCodeSettings FormatOptions() => preferences.FormatCodeSettings;

    internal (Program program, SourceFile file) getProgramAndFile(DocumentUri documentURI) =>
        (program, program.GetSourceFile(documentURI.FileName()) ?? throw new InvalidOperationException("file not found: " + documentURI.FileName().AsString()));

    public (DocumentDiagnosticResponse, Exception?) ProvideDiagnostics(Context ctx, DocumentUri uri)
    {
        (Program program, SourceFile file) = getProgramAndFile(uri);
        var result = new List<Lsp.LsProto.Diagnostic>();
        if (!UserPreferences().ValidateEnabled.IsFalse())
        {
            bool reportStyleChecksAsWarnings = UserPreferences().ReportStyleChecksAsWarnings.IsTrue();
            void add(IEnumerable<Ast.Diagnostic>? diagnostics)
            {
                foreach (Ast.Diagnostic diagnostic in diagnostics ?? []) result.Add(LsConvUtil.DiagnosticToLSPPull(ctx, converters, diagnostic, reportStyleChecksAsWarnings));
            }
            add(program.GetSyntacticDiagnostics(ctx, file));
            add(program.GetSemanticDiagnostics(ctx, file));
            add(program.GetSuggestionDiagnostics(ctx, file));
            if (program.Options().GetEmitDeclarations()) add(program.GetDeclarationDiagnostics(ctx, file));
        }
        return (new RelatedFullDocumentDiagnosticReport { Items = [.. result] }, null);
    }
}

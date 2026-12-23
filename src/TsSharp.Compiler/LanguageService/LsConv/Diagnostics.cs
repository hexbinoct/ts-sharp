// Ported from TypeScript v7.1.2: tsc/internal/ls/lsconv/converters.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.DiagnosticWriter;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.SpanMapping;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices.LsConv;

public static partial class LsConvUtil
{
    private readonly record struct diagnosticOptions(
        bool ReportStyleChecksAsWarnings,
        bool RelatedInformation,
        DiagnosticTag[] TagValueSet,
        bool VisualStudio);

    /// <summary>DiagnosticToLSPPull converts a diagnostic for pull diagnostics (textDocument/diagnostic)</summary>
    public static LspDiagnostic DiagnosticToLSPPull(Context ctx, Converters converters, Diagnostic diagnostic, bool reportStyleChecksAsWarnings)
    {
        ResolvedClientCapabilities clientCaps = LsProtoUtil.GetClientCapabilities(ctx);
        ResolvedDiagnosticClientCapabilities clientDiagnosticCaps = clientCaps.TextDocument.Diagnostic;
        return diagnosticToLSP(ctx, converters, diagnostic, new diagnosticOptions(
            reportStyleChecksAsWarnings, // !!! get through context UserPreferences
            clientDiagnosticCaps.RelatedInformation,
            clientDiagnosticCaps.TagSupport.ValueSet,
            clientCaps.VSSupportsVisualStudioExtensions));
    }

    /// <summary>DiagnosticToLSPPush converts a diagnostic for push diagnostics (textDocument/publishDiagnostics)</summary>
    public static LspDiagnostic DiagnosticToLSPPush(Context ctx, Converters converters, Diagnostic diagnostic)
    {
        ResolvedClientCapabilities clientCaps = LsProtoUtil.GetClientCapabilities(ctx);
        ResolvedPublishDiagnosticsClientCapabilities clientDiagnosticCaps = clientCaps.TextDocument.PublishDiagnostics;
        return diagnosticToLSP(ctx, converters, diagnostic, new diagnosticOptions(
            false,
            clientDiagnosticCaps.RelatedInformation,
            clientDiagnosticCaps.TagSupport.ValueSet,
            clientCaps.VSSupportsVisualStudioExtensions));
    }

    // https://github.com/microsoft/vscode/blob/93e08afe0469712706ca4e268f778cfadf1a43ef/extensions/typescript-language-features/src/typeScriptServiceClientHost.ts#L40C7-L40C29
    private static readonly HashSet<int> styleCheckDiagnostics =
    [
        Diagnostics.X_0_is_declared_but_never_used.Code(),
        Diagnostics.X_0_is_declared_but_its_value_is_never_read.Code(),
        Diagnostics.Property_0_is_declared_but_its_value_is_never_read.Code(),
        Diagnostics.All_imports_in_import_declaration_are_unused.Code(),
        Diagnostics.Unreachable_code_detected.Code(),
        Diagnostics.Unused_label.Code(),
        Diagnostics.Fallthrough_case_in_switch.Code(),
        Diagnostics.Not_all_code_paths_return_a_value.Code(),
    ];

    private static LspDiagnostic diagnosticToLSP(Context ctx, Converters converters, Diagnostic diagnostic, diagnosticOptions opts)
    {
        Locale locale = LocaleUtil.FromContext(ctx);
        DiagnosticSeverity severity = diagnosticSeverity(diagnostic.Category());

        if (opts.ReportStyleChecksAsWarnings && severity == DiagnosticSeverity.Error && styleCheckDiagnostics.Contains(diagnostic.Code()))
        {
            severity = DiagnosticSeverity.Warning;
        }

        List<DiagnosticRelatedInformation>? relatedInformation = null;
        if (opts.RelatedInformation && diagnostic.RelatedInformation() is { Count: > 0 } relatedDiagnostics)
        {
            relatedInformation = new(relatedDiagnostics.Count);
            foreach (Diagnostic related in relatedDiagnostics)
            {
                relatedInformation.Add(new DiagnosticRelatedInformation
                {
                    Location = new Location(
                        FileNameToDocumentURI(related.File().OriginalFileName()),
                        // Related diagnostic information cannot omit its location. Use an explicit file-level
                        // location instead of presenting the synthesized span's insertion point as related source.
                        diagnosticRange(converters, related)),
                    Message = related.Localize(locale),
                });
            }
        }

        List<DiagnosticTag>? tags = null;
        if (diagnostic.ReportsUnnecessary() && opts.TagValueSet.Contains(DiagnosticTag.Unnecessary))
        {
            (tags ??= []).Add(DiagnosticTag.Unnecessary);
        }
        if (diagnostic.ReportsDeprecated() && opts.TagValueSet.Contains(DiagnosticTag.Deprecated))
        {
            (tags ??= []).Add(DiagnosticTag.Deprecated);
        }

        return new LspDiagnostic
        {
            // For diagnostics without a file (e.g., program diagnostics), use a zero range.
            // Diagnostics must carry a range. A zero range honestly means "this file" when the
            // diagnostic arose entirely in synthesized code and has no original source span.
            Range = diagnostic.File() is null ? default : diagnosticRange(converters, diagnostic),
            Code = opts.VisualStudio
                ? new IntegerOrString(string.Create(CultureInfo.InvariantCulture, $"TS{diagnostic.Code()}"))
                : new IntegerOrString(diagnostic.Code()),
            Severity = severity,
            Message = new StringOrMarkupContent(messageChainToString(diagnostic, locale)),
            Source = diagnostic.Source() is { Length: > 0 } source ? source : "ts",
            RelatedInformation = relatedInformation?.ToArray(),
            Tags = tags?.ToArray(),
        };
    }

    private static Range diagnosticRange(Converters converters, Diagnostic diagnostic)
    {
        (Script script, TextRange loc) = diagnosticScriptAndRange(diagnostic.File(), diagnostic.Loc(), diagnostic.Source());
        (Range range, Fidelity fidelity) = converters.ToLSPRange(script, loc);
        return fidelity == Fidelity.None ? default : range;
    }

    /// <summary>
    /// diagnosticScriptAndRange resolves the text basis and range to report a diagnostic against. For a
    /// content-mapped file it maps the diagnostic's virtual range back to the original text so
    /// the range lines up with what the editor shows; the original text's line map is already what
    /// getLineMap returns for the file. A range in synthesized code has no original counterpart, so it is
    /// surfaced at the top of the file. Non-mapped files are returned unchanged.
    /// </summary>
    private static (Script script, TextRange loc) diagnosticScriptAndRange(SourceFile file, TextRange loc, string source)
    {
        if (file.SpanMap() is not { } spans)
        {
            return (file, loc);
        }
        var original = new Converters.originalTextScript(file.OriginalFileName(), file.OriginalText());
        if (!string.IsNullOrEmpty(source))
        {
            // A content mapper's own diagnostics already carry original-text ranges.
            return (original, loc);
        }
        (TextRange mapped, Fidelity fidelity) = spans.VirtualToOriginalSpan(loc);
        // Entirely synthesized code has no original location; surface it at the top of the file.
        return (original, fidelity == Fidelity.None ? new TextRange(0, 0) : mapped);
    }

    /// <summary>diagnosticSeverity maps a diagnostic category to its LSP severity.</summary>
    private static DiagnosticSeverity diagnosticSeverity(Category category) => category switch
    {
        Category.Suggestion => DiagnosticSeverity.Hint,
        Category.Message => DiagnosticSeverity.Information,
        Category.Warning => DiagnosticSeverity.Warning,
        _ => DiagnosticSeverity.Error,
    };

    private static string messageChainToString(Diagnostic diagnostic, Locale locale)
    {
        if (diagnostic.MessageChain() is not { Count: > 0 })
        {
            return diagnostic.Localize(locale);
        }
        using var b = new StringWriter(CultureInfo.InvariantCulture);
        DiagnosticWriterUtil.WriteFlattenedASTDiagnosticMessage(b, diagnostic, "\n", locale);
        return b.ToString();
    }
}

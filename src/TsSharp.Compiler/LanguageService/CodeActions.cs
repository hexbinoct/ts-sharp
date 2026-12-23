// Ported from TypeScript v7.1.2: tsc/internal/ls/codeactions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.SpanMapping;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.LanguageServices;

/// <summary>CodeFixProvider represents a provider for a specific type of code fix</summary>
internal sealed class CodeFixProvider
{
    public int[] ErrorCodes;
    public Func<Context, CodeFixContext, (List<LsCodeAction> actions, Exception err)> GetCodeActions;
    public string[] FixIds;
    public Func<Context, CodeFixContext, (CombinedCodeActions actions, Exception err)> GetAllCodeActions;
}

/// <summary>CodeFixContext contains the context needed to generate code fixes</summary>
internal sealed class CodeFixContext
{
    public SourceFile SourceFile;
    public TextRange Span;
    public int ErrorCode;
    public Program Program;
    public LanguageService LS;
    public LspDiagnostic Diagnostic;
    public CodeActionParams Params;
}

/// <summary>Go: <c>ls.CodeAction</c>: a single code action fix, not yet the <see cref="CodeAction"/> of the protocol.</summary>
internal sealed class LsCodeAction
{
    public string Description = "";
    public TextEdit[] Changes;
    public string FixID = "";
    public string FixAllDescription = "";

    /// <summary>Compare defines a total ordering for CodeAction values, comparing description then text edits lexicographically.</summary>
    public int Compare(LsCodeAction b)
    {
        int c = StringUtil.CompareCodePoints(Description, b.Description);
        if (c != 0)
        {
            return c;
        }
        c = Changes.Length.CompareTo(b.Changes.Length);
        if (c != 0)
        {
            return c;
        }
        for (int i = 0; i < Changes.Length; i++)
        {
            c = Changes[i].Compare(b.Changes[i]);
            if (c != 0)
            {
                return c;
            }
        }
        return 0;
    }
}

/// <summary>CombinedCodeActions represents combined code actions for fix-all scenarios</summary>
internal sealed record CombinedCodeActions(string Description, TextEdit[] Changes);

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// codeFixProviders is the list of all registered code fix providers. In a class of its own, because the static fields
    /// of a partial class are initialized in no defined order across files.
    /// </summary>
    internal static class codeFixProviders
    {
        internal static readonly CodeFixProvider[] All =
        [
            ImportFixProvider,
            IsolatedDeclarationsFixProvider,
            FixClassIncorrectlyImplementsInterfaceProvider,
            // Add more code fix providers here as they are implemented
        ];
    }

    /// <summary>
    /// hasMultipleFixableDiagnostics returns true if the file has at least 2 diagnostics
    /// matching the given error codes. Checks all diagnostic sources (semantic,
    /// syntactic, suggestion, declaration) to match ProvideDiagnostics.
    /// </summary>
    internal static bool hasMultipleFixableDiagnostics(Context ctx, Program program, SourceFile file, int[] errorCodes)
    {
        int count = 0;
        foreach (var d in getAllDiagnostics(ctx, program, file))
        {
            if (isFixableDiagnostic(d, errorCodes))
            {
                count++;
                if (count >= 2)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static bool codeFixProviderMatchesLSPDiagnostic(CodeFixProvider provider, LspDiagnostic diagnostic)
    {
        if (diagnostic.Source != null && diagnostic.Source != "ts")
        {
            return false;
        }
        return diagnostic.Code?.Integer is { } code && containsErrorCode(provider.ErrorCodes, code);
    }

    internal static bool isFixableDiagnostic(Diagnostic diagnostic, int[] errorCodes) =>
        string.IsNullOrEmpty(diagnostic.Source()) && containsErrorCode(errorCodes, diagnostic.Code());

    /// <summary>isFixAllKind returns true if the requested kind matches source.fixAll</summary>
    internal static bool isFixAllKind(CodeActionKind kind) => kind.Contains(CodeActionKind.SourceFixAllTs);

    /// <summary>
    /// wantsQuickFixes returns true if the Only filter is nil/empty (meaning all kinds are wanted)
    /// or explicitly includes the quickfix kind.
    /// </summary>
    internal static bool wantsQuickFixes(CodeActionKind[] only)
    {
        if (only == null || only.Length == 0)
        {
            return true;
        }
        foreach (var kind in only)
        {
            if (kind.Contains(CodeActionKind.QuickFix))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>getOrganizeImportsActionTitle returns the appropriate title for the given organize imports kind</summary>
    internal static string getOrganizeImportsActionTitle(Context ctx, CodeActionKind kind)
    {
        var loc = LocaleUtil.FromContext(ctx);
        return kind == CodeActionKind.SourceRemoveUnusedImportsTs ? Diagnostics.Remove_Unused_Imports.Localize(loc)
            : kind == CodeActionKind.SourceSortImportsTs ? Diagnostics.Sort_Imports.Localize(loc)
            : Diagnostics.Organize_Imports.Localize(loc);
    }

    /// <summary>
    /// getOrganizeImportsActionsForKind returns the organize imports code action kinds that should be
    /// returned for the given requested kind.
    /// </summary>
    internal static List<CodeActionKind> getOrganizeImportsActionsForKind(CodeActionKind requestedKind)
    {
        List<CodeActionKind> result = [];
        foreach (var organizeKind in (ReadOnlySpan<CodeActionKind>)
            [CodeActionKind.SourceOrganizeImportsTs, CodeActionKind.SourceRemoveUnusedImportsTs, CodeActionKind.SourceSortImportsTs])
        {
            if (requestedKind.Contains(organizeKind))
            {
                result.Add(organizeKind);
            }
        }
        return result.Contains(requestedKind) ? [requestedKind] : result;
    }

    /// <summary>containsErrorCode checks if the error code is in the list</summary>
    internal static bool containsErrorCode(int[] codes, int code) => Array.IndexOf(codes, code) >= 0;

    /// <summary>convertToLSPCodeAction converts an internal CodeAction to an LSP CodeAction</summary>
    internal static CodeAction convertToLSPCodeAction(LsCodeAction action, LspDiagnostic diag, DocumentUri uri) => new()
    {
        Title = action.Description,
        Kind = CodeActionKind.QuickFix,
        Edit = new WorkspaceEdit { Changes = new() { [uri] = action.Changes } },
        Diagnostics = [diag],
    };
}

public sealed partial class LanguageService
{
    /// <summary>ProvideCodeActions returns code actions for the given range and context</summary>
    public (CommandOrCodeActionArrayOrNull response, Exception err) ProvideCodeActions(Context ctx, CodeActionParams @params)
    {
        var (program, file) = getProgramAndFile(@params.TextDocument.Uri);

        List<CommandOrCodeAction> actions = [];

        foreach (var kind in @params.Context?.Only ?? [])
        {
            foreach (var matchingKind in LanguageServiceUtil.getOrganizeImportsActionsForKind(kind))
            {
                actions.Add(createOrganizeImportsAction(ctx, program, file, matchingKind));
            }

            if (LanguageServiceUtil.isFixAllKind(kind))
            {
                var (fixAllAction, err) = createFixAllAction(ctx, program, file, @params.TextDocument.Uri);
                if (err != null)
                {
                    return (default, err);
                }
                if (fixAllAction != null)
                {
                    actions.Add(fixAllAction);
                }
            }
        }

        if (@params.Context?.Diagnostics != null && LanguageServiceUtil.wantsQuickFixes(@params.Context.Only))
        {
            // DIVERGENCE: Go collects a map from fix ID to provider and offers "fix all" in the random order of that map.
            // Here the order is that of the first fix of each provider.
            List<CodeFixProvider> providersSeen = [];

            // sorted for binary search dedup, dedup across all diagnostics and providers so if multiple diags produce the
            // same codefix, only one is returned
            List<LsCodeAction> seen = [];

            foreach (var diag in @params.Context.Diagnostics)
            {
                if (diag.Code?.Integer is not { } errorCode)
                {
                    continue;
                }

                foreach (var provider in LanguageServiceUtil.codeFixProviders.All)
                {
                    if (!LanguageServiceUtil.codeFixProviderMatchesLSPDiagnostic(provider, diag))
                    {
                        continue;
                    }

                    foreach (var mapped in converters.FromLSPRangeForSourceFile(file, diag.Range, Feature.CodeActions))
                    {
                        var (providerActions, err) = provider.GetCodeActions(ctx, new CodeFixContext
                        {
                            SourceFile = mapped.Script,
                            Span = mapped.Span,
                            ErrorCode = errorCode,
                            Program = program,
                            LS = this,
                            Diagnostic = diag,
                            Params = @params,
                        });
                        if (err != null)
                        {
                            return (default, err);
                        }
                        foreach (var action in providerActions ?? [])
                        {
                            int i = seen.BinarySearch(action, Comparer<LsCodeAction>.Create(static (a, b) => a.Compare(b)));
                            if (i >= 0)
                            {
                                continue;
                            }
                            seen.Insert(~i, action);
                            actions.Add(LanguageServiceUtil.convertToLSPCodeAction(action, diag, @params.TextDocument.Uri));
                            if (action.FixID != "" && !providersSeen.Contains(provider))
                            {
                                providersSeen.Add(provider);
                            }
                        }
                    }
                }
            }

            var fixAllErr = addFixAllQuickFixes(ctx, program, file, @params.TextDocument.Uri, providersSeen, actions);
            if (fixAllErr != null)
            {
                return (default, fixAllErr);
            }
        }

        return (new CommandOrCodeActionArrayOrNull(actions.ToArray()), null);
    }

    /// <summary>
    /// Go: <c>getFixAllQuickFixes</c>: adds per-provider "Fix all in file" quickfix entries for providers
    /// that matched at least 2 diagnostics in the full file.
    /// </summary>
    private Exception addFixAllQuickFixes(Context ctx, Program program, SourceFile file, DocumentUri uri, List<CodeFixProvider> providersSeen, List<CommandOrCodeAction> actions)
    {
        foreach (var provider in providersSeen)
        {
            if (provider.GetAllCodeActions == null || !LanguageServiceUtil.hasMultipleFixableDiagnostics(ctx, program, file, provider.ErrorCodes))
            {
                continue;
            }

            var (combined, err) = provider.GetAllCodeActions(ctx, new CodeFixContext { SourceFile = file, Program = program, LS = this });
            if (err != null)
            {
                return err;
            }
            if (combined != null && combined.Changes.Length > 0)
            {
                actions.Add(new CodeAction
                {
                    Title = combined.Description,
                    Kind = CodeActionKind.QuickFix,
                    Edit = new WorkspaceEdit { Changes = new() { [uri] = combined.Changes } },
                });
            }
        }
        return null;
    }

    /// <summary>
    /// createFixAllAction creates a source.fixAll code action that applies all auto-fixable
    /// code fixes across the file.
    /// </summary>
    private (CodeAction action, Exception err) createFixAllAction(Context ctx, Program program, SourceFile file, DocumentUri uri)
    {
        List<TextEdit> changes = [];
        foreach (var provider in LanguageServiceUtil.codeFixProviders.All)
        {
            if (provider.GetAllCodeActions == null)
            {
                continue;
            }

            var (combined, err) = provider.GetAllCodeActions(ctx, new CodeFixContext { SourceFile = file, Program = program, LS = this });
            if (err != null)
            {
                return (null, err);
            }
            if (combined != null)
            {
                changes.AddRange(combined.Changes);
            }
        }

        if (changes.Count == 0)
        {
            return (null, null);
        }

        return (new CodeAction
        {
            Title = Diagnostics.Fix_All.Localize(LocaleUtil.FromContext(ctx)),
            Kind = CodeActionKind.SourceFixAllTs,
            Edit = new WorkspaceEdit { Changes = new() { [uri] = changes.ToArray() } },
        }, null);
    }

    /// <summary>createOrganizeImportsAction creates the organize imports code action</summary>
    private CodeAction createOrganizeImportsAction(Context ctx, Program program, SourceFile file, CodeActionKind kind)
    {
        var lspChanges = new Dictionary<DocumentUri, TextEdit[]>();
        foreach (var (fileName, edits) in OrganizeImports(ctx, file, program, kind))
        {
            lspChanges[LsConvUtil.FileNameToDocumentURI(fileName)] = edits;
        }
        return new CodeAction
        {
            Title = LanguageServiceUtil.getOrganizeImportsActionTitle(ctx, kind),
            Kind = kind,
            Edit = new WorkspaceEdit { Changes = lspChanges },
        };
    }
}

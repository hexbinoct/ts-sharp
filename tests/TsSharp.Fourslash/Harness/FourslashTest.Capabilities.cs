// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (client capabilities)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;

namespace TsSharp.Fourslash;

internal sealed class ClientCapabilitiesOptions
{
    public ClientCompletionItemOptions? CompletionItem;
}

internal sealed partial class FourslashTest
{
    private static string[] defaultSemanticTokenTypes() =>
    [
        SemanticTokenType.Namespace.ToString(),
        SemanticTokenType.Class.ToString(),
        SemanticTokenType.Enum.ToString(),
        SemanticTokenType.Interface.ToString(),
        SemanticTokenType.Struct.ToString(),
        SemanticTokenType.TypeParameter.ToString(),
        SemanticTokenType.Type.ToString(),
        SemanticTokenType.Parameter.ToString(),
        SemanticTokenType.Variable.ToString(),
        SemanticTokenType.Property.ToString(),
        SemanticTokenType.EnumMember.ToString(),
        SemanticTokenType.Decorator.ToString(),
        SemanticTokenType.Event.ToString(),
        SemanticTokenType.Function.ToString(),
        SemanticTokenType.Method.ToString(),
        SemanticTokenType.Macro.ToString(),
        SemanticTokenType.Label.ToString(),
        SemanticTokenType.Comment.ToString(),
        SemanticTokenType.String.ToString(),
        SemanticTokenType.Keyword.ToString(),
        SemanticTokenType.Number.ToString(),
        SemanticTokenType.Regexp.ToString(),
        SemanticTokenType.Operator.ToString(),
    ];

    private static string[] defaultSemanticTokenModifiers() =>
    [
        SemanticTokenModifier.Declaration.ToString(),
        SemanticTokenModifier.Definition.ToString(),
        SemanticTokenModifier.Readonly.ToString(),
        SemanticTokenModifier.Static.ToString(),
        SemanticTokenModifier.Deprecated.ToString(),
        SemanticTokenModifier.Abstract.ToString(),
        SemanticTokenModifier.Async.ToString(),
        SemanticTokenModifier.Modification.ToString(),
        SemanticTokenModifier.Documentation.ToString(),
        SemanticTokenModifier.DefaultLibrary.ToString(),
        "local",
    ];

    // Go has each of these twice: as a variable for getCapabilitiesWithDefaults and written out in GetDefaultCapabilities.
    // Every call makes new objects, because tests change them.

    private static MarkupKind[] markupKinds() => [MarkupKind.Markdown, MarkupKind.PlainText];

    private static CompletionClientCapabilities defaultCompletionCapabilities() => new()
    {
        CompletionItem = new ClientCompletionItemOptions
        {
            SnippetSupport = false,
            CommitCharactersSupport = true,
            PreselectSupport = true,
            LabelDetailsSupport = false,
            InsertReplaceSupport = true,
            DocumentationFormat = markupKinds(),
        },
        CompletionList = new CompletionListCapabilities { ItemDefaults = ["commitCharacters", "editRange"] },
    };

    private static DefinitionClientCapabilities defaultDefinitionCapabilities() => new() { LinkSupport = true };

    private static TypeDefinitionClientCapabilities defaultTypeDefinitionCapabilities() => new() { LinkSupport = true };

    private static ImplementationClientCapabilities defaultImplementationCapabilities() => new() { LinkSupport = true };

    private static HoverClientCapabilities defaultHoverCapabilities() => new() { ContentFormat = markupKinds() };

    private static ExperimentalClientCapabilities defaultExperimentalCapabilities() => new() { HoverVerbosityLevel = true };

    private static SignatureHelpClientCapabilities defaultSignatureHelpCapabilities() => new()
    {
        SignatureInformation = new ClientSignatureInformationOptions
        {
            DocumentationFormat = markupKinds(),
            ParameterInformation = new ClientSignatureParameterInformationOptions { LabelOffsetSupport = true },
            ActiveParameterSupport = true,
        },
        ContextSupport = true,
    };

    private static DocumentSymbolClientCapabilities defaultDocumentSymbolCapabilities() => new() { HierarchicalDocumentSymbolSupport = true };

    private static FoldingRangeClientCapabilities defaultFoldingRangeCapabilities() => new()
    {
        RangeLimit = 5000,
        FoldingRangeKind = new ClientFoldingRangeKindOptions
        {
            ValueSet = [FoldingRangeKind.Comment, FoldingRangeKind.Imports, FoldingRangeKind.Region],
        },
        FoldingRange = new ClientFoldingRangeOptions
        {
            CollapsedText = true, // Unused by our testing, but set to exercise the code.
        },
    };

    private static ClientDiagnosticsTagOptions diagnosticTags() => new() { ValueSet = [DiagnosticTag.Unnecessary, DiagnosticTag.Deprecated] };

    private static DiagnosticClientCapabilities defaultDiagnosticCapabilities() => new() { RelatedInformation = true, TagSupport = diagnosticTags() };

    private static PublishDiagnosticsClientCapabilities defaultPublishDiagnosticCapabilities() => new() { RelatedInformation = true, TagSupport = diagnosticTags() };

    private static WorkspaceEditClientCapabilities defaultWorkspaceEditCapabilities() => new()
    {
        DocumentChanges = true,
        ResourceOperations = [ResourceOperationKind.Rename],
    };

    public static ClientCapabilities GetDefaultCapabilities() => new()
    {
        General = new GeneralClientCapabilities { PositionEncodings = [PositionEncodingKind.UTF8] },
        Experimental = defaultExperimentalCapabilities(),
        TextDocument = new TextDocumentClientCapabilities
        {
            Completion = defaultCompletionCapabilities(),
            Diagnostic = defaultDiagnosticCapabilities(),
            PublishDiagnostics = defaultPublishDiagnosticCapabilities(),
            Definition = defaultDefinitionCapabilities(),
            TypeDefinition = defaultTypeDefinitionCapabilities(),
            Implementation = defaultImplementationCapabilities(),
            Hover = defaultHoverCapabilities(),
            SignatureHelp = defaultSignatureHelpCapabilities(),
            DocumentSymbol = defaultDocumentSymbolCapabilities(),
            FoldingRange = defaultFoldingRangeCapabilities(),
        },
        Workspace = new WorkspaceClientCapabilities
        {
            Configuration = true,
            FileOperations = new FileOperationClientCapabilities { WillRename = true },
            WorkspaceEdit = defaultWorkspaceEditCapabilities(),
        },
    };

    public static ClientCapabilities GetDefaultCapabilitiesWithOptions(ClientCapabilitiesOptions? options)
    {
        ClientCapabilities capabilities = GetDefaultCapabilities();
        if (options?.CompletionItem is not { } completionItemOptions) return capabilities;
        ClientCompletionItemOptions target = capabilities.TextDocument!.Completion!.CompletionItem!;
        target.SnippetSupport = completionItemOptions.SnippetSupport ?? target.SnippetSupport;
        target.CommitCharactersSupport = completionItemOptions.CommitCharactersSupport ?? target.CommitCharactersSupport;
        target.DocumentationFormat = completionItemOptions.DocumentationFormat ?? target.DocumentationFormat;
        target.DeprecatedSupport = completionItemOptions.DeprecatedSupport ?? target.DeprecatedSupport;
        target.PreselectSupport = completionItemOptions.PreselectSupport ?? target.PreselectSupport;
        target.TagSupport = completionItemOptions.TagSupport ?? target.TagSupport;
        target.InsertReplaceSupport = completionItemOptions.InsertReplaceSupport ?? target.InsertReplaceSupport;
        target.ResolveSupport = completionItemOptions.ResolveSupport ?? target.ResolveSupport;
        target.InsertTextModeSupport = completionItemOptions.InsertTextModeSupport ?? target.InsertTextModeSupport;
        target.LabelDetailsSupport = completionItemOptions.LabelDetailsSupport ?? target.LabelDetailsSupport;
        return capabilities;
    }

    // DIVERGENCE: Go changes a copy of ClientCapabilities, but the TextDocument and Workspace in it are the caller's own;
    // here all changes are made to the caller's object. Every test makes its own.
    private static ClientCapabilities getCapabilitiesWithDefaults(ClientCapabilities? capabilities)
    {
        capabilities ??= new ClientCapabilities();
        capabilities.General = new GeneralClientCapabilities { PositionEncodings = [PositionEncodingKind.UTF8] };
        capabilities.Experimental ??= defaultExperimentalCapabilities();
        TextDocumentClientCapabilities textDocument = capabilities.TextDocument ??= new TextDocumentClientCapabilities();
        textDocument.Completion ??= defaultCompletionCapabilities();
        textDocument.Diagnostic ??= defaultDiagnosticCapabilities();
        textDocument.PublishDiagnostics ??= defaultPublishDiagnosticCapabilities();
        textDocument.SemanticTokens ??= new SemanticTokensClientCapabilities
        {
            Requests = new ClientSemanticTokensRequestOptions { Full = new BooleanOrClientSemanticTokensRequestFullDelta(true) },
            TokenTypes = defaultSemanticTokenTypes(),
            TokenModifiers = defaultSemanticTokenModifiers(),
            Formats = [TokenFormat.Relative],
        };
        WorkspaceClientCapabilities workspace = capabilities.Workspace ??= new WorkspaceClientCapabilities();
        workspace.FileOperations ??= new FileOperationClientCapabilities { WillRename = true };
        workspace.WorkspaceEdit ??= defaultWorkspaceEditCapabilities();
        workspace.Configuration ??= true;
        textDocument.Definition ??= defaultDefinitionCapabilities();
        textDocument.TypeDefinition ??= defaultTypeDefinitionCapabilities();
        textDocument.Implementation ??= defaultImplementationCapabilities();
        textDocument.Hover ??= defaultHoverCapabilities();
        textDocument.SignatureHelp ??= defaultSignatureHelpCapabilities();
        textDocument.DocumentSymbol ??= defaultDocumentSymbolCapabilities();
        textDocument.FoldingRange ??= defaultFoldingRangeCapabilities();
        return capabilities;
    }
}

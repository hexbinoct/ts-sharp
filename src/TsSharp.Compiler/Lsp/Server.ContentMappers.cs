// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (RegisterContentMapperSelectors, handleSetContentMapperContributions, contentMapperFallbackResponse)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Manifest = TsSharp.ContentMapping.Manifest;

namespace TsSharp.Lsp;

public sealed partial class Server
{
    private readonly Lock _contentMapperRegistrationLock = new();

    /// <summary>What was registered for the files of content mappers, to take it back.</summary>
    private Unregistration[] _contentMapperRegistrations = [];

    /// <summary>Everything that the client should ask or tell about the files that <paramref name="selector"/> selects.</summary>
    /// <param name="fileRenameFilters">The same files, as operations on files need them.</param>
    internal static List<Registration> ContentMapperRegistrations(ResolvedClientCapabilities client, DocumentSelectorOrNull selector, FileOperationFilter[] fileRenameFilters)
    {
        var registrations = new List<Registration>();
        ResolvedTextDocumentClientCapabilities document = client.TextDocument;
        bool sync = document.Synchronization.DynamicRegistration;
        Add(sync, "did-open", RegisterOptions.TextDocumentDidOpen(new TextDocumentRegistrationOptions { DocumentSelector = selector }));
        Add(sync, "did-change", RegisterOptions.TextDocumentDidChange(new TextDocumentChangeRegistrationOptions { DocumentSelector = selector, SyncKind = TextDocumentSyncKind.Incremental }));
        Add(sync, "did-close", RegisterOptions.TextDocumentDidClose(new TextDocumentRegistrationOptions { DocumentSelector = selector }));
        Add(document.Diagnostic.DynamicRegistration, "diagnostic", RegisterOptions.TextDocumentDiagnostic(new DiagnosticRegistrationOptions
        {
            DocumentSelector = selector,
            Identifier = "typescript",
            InterFileDependencies = true,
        }));
        Add(document.Hover.DynamicRegistration, "hover", RegisterOptions.TextDocumentHover(new HoverRegistrationOptions { DocumentSelector = selector }));
        Add(document.SignatureHelp.DynamicRegistration, "signature-help", RegisterOptions.TextDocumentSignatureHelp(new SignatureHelpRegistrationOptions
        {
            DocumentSelector = selector,
            TriggerCharacters = [.. LanguageService.SignatureHelpTriggerCharacters],
            RetriggerCharacters = [.. LanguageService.SignatureHelpRetriggerCharacters],
        }));
        Add(document.Definition.DynamicRegistration, "definition", RegisterOptions.TextDocumentDefinition(new DefinitionRegistrationOptions { DocumentSelector = selector }));
        Add(document.TypeDefinition.DynamicRegistration, "type-definition", RegisterOptions.TextDocumentTypeDefinition(new TypeDefinitionRegistrationOptions { DocumentSelector = selector }));
        Add(document.Implementation.DynamicRegistration, "implementation", RegisterOptions.TextDocumentImplementation(new ImplementationRegistrationOptions { DocumentSelector = selector }));
        Add(document.References.DynamicRegistration, "references", RegisterOptions.TextDocumentReferences(new ReferenceRegistrationOptions { DocumentSelector = selector }));
        Add(document.DocumentHighlight.DynamicRegistration, "document-highlight", RegisterOptions.TextDocumentDocumentHighlight(new DocumentHighlightRegistrationOptions { DocumentSelector = selector }));
        Add(document.Completion.DynamicRegistration, "completion", RegisterOptions.TextDocumentCompletion(new CompletionRegistrationOptions
        {
            DocumentSelector = selector,
            TriggerCharacters = [.. LanguageServiceUtil.CompletionTriggerCharacters],
            ResolveProvider = true,
            CompletionItem = new ServerCompletionItemOptions { LabelDetailsSupport = true },
        }));
        Add(document.Rename.DynamicRegistration, "rename", RegisterOptions.TextDocumentRename(new RenameRegistrationOptions { DocumentSelector = selector, PrepareProvider = true }));
        Add(document.SemanticTokens.DynamicRegistration, "semantic-tokens", RegisterOptions.TextDocumentSemanticTokens(new SemanticTokensRegistrationOptions
        {
            DocumentSelector = selector,
            Legend = LanguageServiceUtil.SemanticTokensLegend(document.SemanticTokens),
            Full = new BooleanOrSemanticTokensFullDelta(true),
            Range = new BooleanOrEmptyObject(true),
        }));
        Add(document.DocumentSymbol.DynamicRegistration, "document-symbol", RegisterOptions.TextDocumentDocumentSymbol(new DocumentSymbolRegistrationOptions { DocumentSelector = selector }));
        Add(document.FoldingRange.DynamicRegistration, "folding-range", RegisterOptions.TextDocumentFoldingRange(new FoldingRangeRegistrationOptions { DocumentSelector = selector }));
        Add(document.SelectionRange.DynamicRegistration, "selection-range", RegisterOptions.TextDocumentSelectionRange(new SelectionRangeRegistrationOptions { DocumentSelector = selector }));
        Add(document.InlayHint.DynamicRegistration, "inlay-hint", RegisterOptions.TextDocumentInlayHint(new InlayHintRegistrationOptions { DocumentSelector = selector }));
        Add(document.CodeLens.DynamicRegistration, "code-lens", RegisterOptions.TextDocumentCodeLens(new CodeLensRegistrationOptions { DocumentSelector = selector, ResolveProvider = true }));
        Add(document.CodeAction.DynamicRegistration, "code-action", RegisterOptions.TextDocumentCodeAction(new CodeActionRegistrationOptions
        {
            DocumentSelector = selector,
            CodeActionKinds =
            [
                CodeActionKind.QuickFix, CodeActionKind.SourceOrganizeImportsTs, CodeActionKind.SourceRemoveUnusedImportsTs,
                CodeActionKind.SourceSortImportsTs, CodeActionKind.SourceFixAllTs,
            ],
        }));
        Add(document.Formatting.DynamicRegistration, "formatting", RegisterOptions.TextDocumentFormatting(new DocumentFormattingRegistrationOptions { DocumentSelector = selector }));
        Add(document.RangeFormatting.DynamicRegistration, "range-formatting", RegisterOptions.TextDocumentRangeFormatting(new DocumentRangeFormattingRegistrationOptions { DocumentSelector = selector }));
        Add(document.OnTypeFormatting.DynamicRegistration, "on-type-formatting", RegisterOptions.TextDocumentOnTypeFormatting(new DocumentOnTypeFormattingRegistrationOptions
        {
            DocumentSelector = selector,
            FirstTriggerCharacter = "{",
            MoreTriggerCharacter = ["}", ";", "\n"],
        }));
        Add(document.LinkedEditingRange.DynamicRegistration, "linked-editing", RegisterOptions.TextDocumentLinkedEditingRange(new LinkedEditingRangeRegistrationOptions { DocumentSelector = selector }));
        Add(document.CallHierarchy.DynamicRegistration, "call-hierarchy", RegisterOptions.TextDocumentPrepareCallHierarchy(new CallHierarchyRegistrationOptions { DocumentSelector = selector }));
        Add(client.Workspace.FileOperations.DynamicRegistration && client.Workspace.FileOperations.WillRename, "will-rename-files",
            RegisterOptions.WorkspaceWillRenameFiles(new FileOperationRegistrationOptions { Filters = fileRenameFilters }));
        return registrations;

        void Add(bool isSupported, string id, RegisterOptions options)
        {
            if (isSupported) registrations.Add(new Registration { Id = "content-mapper-" + id, RegisterOptions = options });
        }
    }

    /// <summary>Starts the processes with the "node" that the client wants. Null if the server cannot start any.</summary>
    internal static Spawner? ContentMapperSpawner(Spawner? spawner, InitializationOptions options) => spawner is null ? null : new SpawnerFunc((command, directory, stderr) =>
    {
        if (options.NodeExecutablePath is { Length: > 0 } node && command[0] == "node") command = [node, .. command[1..]];
        return spawner.Spawn(command, directory, stderr);
    });

    internal void LogContentMapper(string message)
    {
        if (_logger.IsTracing()) _logger.Info(message);
    }

    public Exception? RegisterContentMapperSelectors(Context ctx, ContentMapperSelector[] selectors)
    {
        if (!_clientCapabilities.TextDocument.Synchronization.DynamicRegistration) return null;
        lock (_contentMapperRegistrationLock)
        {
            if (_contentMapperRegistrations.Length > 0)
            {
                (_, Exception? unregisterError) = SendClientRequest(ctx, Methods.ClientUnregisterCapabilityInfo, new UnregistrationParams { Unregisterations = _contentMapperRegistrations });
                if (unregisterError is not null) return GoErrors.Errorf("failed to unregister content mapper text document sync: " + unregisterError.Message, unregisterError);
                _contentMapperRegistrations = [];
            }
            if (selectors.Length == 0) return null;

            var filters = new TextDocumentFilterLanguageOrSchemeOrPattern[selectors.Length];
            var fileRenameFilters = new List<FileOperationFilter>();
            var seenExtensions = new HashSet<string>();
            for (int i = 0; i < selectors.Length; i++)
            {
                filters[i] = new TextDocumentFilterPattern { Pattern = ContentMapperDocumentPattern(selectors[i], _clientCapabilities.TextDocument.Filters.RelativePatternSupport) };
                if (!seenExtensions.Add(selectors[i].Extension)) continue;
                fileRenameFilters.Add(new FileOperationFilter
                {
                    Scheme = "file",
                    Pattern = new FileOperationPattern { Glob = ContentMapperSelector.ExtensionPattern(selectors[i].Extension) },
                });
            }
            List<Registration> registrations = ContentMapperRegistrations(_clientCapabilities, filters, [.. fileRenameFilters]);
            (_, Exception? err) = SendClientRequest(ctx, Methods.ClientRegisterCapabilityInfo, new RegistrationParams { Registrations = [.. registrations] });
            if (err is not null) return GoErrors.Errorf("failed to register content mapper text document sync: " + err.Message, err);
            _contentMapperRegistrations = [.. registrations.ConvertAll(static registration => new Unregistration { Id = registration.Id, Method = registration.RegisterOptions!.Method.ToString() })];
            return null;
        }
    }

    internal static PatternOrRelativePattern ContentMapperDocumentPattern(ContentMapperSelector selector, bool relativePatternSupport)
    {
        if (selector.Base.IsEmpty) return selector.Pattern;
        if (!relativePatternSupport) return TsPathUtil.CombinePaths(selector.Base.AsString(), selector.Pattern);
        var baseUri = new URI(LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromPath(selector.Base.AsPath())).ToString());
        return new RelativePattern { BaseUri = baseUri, Pattern = selector.Pattern };
    }

    /// <summary>Go: <c>parseContentMapperContributions</c>.</summary>
    internal static (ContentMapperContributions contributions, Exception? err) ParseContentMapperContributions(ContentMapperContribution?[] values)
    {
        var mappers = new List<Mapper>();
        var allExtensions = new List<string>();
        var claimedExtensions = new HashSet<string>();
        for (int index = 0; index < values.Length; index++)
        {
            if (values[index] is not { ContributorId: not "" } value) return Fail("content mapper contribution requires a contributorId");
            string identity = $"{value.ContributorId}[{index}]";
            string[] extensions = value.Extensions is { Length: > 0 } own ? own : value.InferredProjectContribution?.Manifest?.Extensions ?? [];
            foreach (string extension in extensions)
            {
                if (!ContentMapperUtil.IsValidExtension(extension) || ContentMapperUtil.HasReservedSourceExtension(extension))
                {
                    return Fail($"content mapper contribution \"{identity}\" has invalid extension \"{extension}\"");
                }
            }
            if (value.InferredProjectContribution is not { } inferredProject) continue;
            if (inferredProject.Manifest is not { Name: not "", Exec.Length: > 0 } manifest) return Fail($"content mapper contribution \"{identity}\" requires a manifest name and exec");
            foreach (string option in manifest.CompilerOptions ?? [])
            {
                if (TsOptionsUtil.CommandLineCompilerOptionsMap.Get(option) is null) return Fail($"content mapper contribution \"{identity}\" requests unknown compiler option \"{option}\"");
            }
            foreach ((string source, string output) in manifest.OutputExtensions ?? [])
            {
                if (!ContentMapperUtil.IsValidExtension(source) || !ContentMapperUtil.IsValidExtension(output))
                {
                    return Fail($"content mapper contribution \"{identity}\" has invalid output extension mapping from \"{source}\" to \"{output}\"");
                }
            }
            foreach (string extension in extensions)
            {
                if (!claimedExtensions.Add(extension.ToLowerInvariant())) return Fail($"content mapper contributions both claim extension \"{extension}\"");
                allExtensions.Add(extension);
            }
            // (The writer has no method for a single value of any type.)
            string options = inferredProject.Options is null ? "{}" : Encoding.UTF8.GetString(LspJson.Marshal(new LspAnyArray([inferredProject.Options])))[1..^1];
            var mapper = new Mapper
            {
                Definition = new ContentMapping.Definition { OutputExtensions = manifest.OutputExtensions is null ? null : new(manifest.OutputExtensions) },
                Manifest = new Manifest { DefaultOutputExtensions = manifest.OutputExtensions, DefaultExtensions = manifest.Extensions },
                Package = identity,
                Extensions = extensions,
                Options = options,
                Name = manifest.Name,
                Version = manifest.Version ?? "",
                Exec = manifest.Exec,
                CompilerOptions = manifest.CompilerOptions,
                DynamicConfig = manifest.DynamicConfig ?? false,
                ContributionID = identity,
            };
            if (manifest.Cwd is { } cwd)
            {
                if (!TsPathUtil.PathIsAbsolute(cwd)) return Fail($"content mapper contribution \"{identity}\" has non-absolute cwd");
                mapper.PackageDirectory = TsPathUtil.RootedDirectoryPathFromAbsolute(cwd);
            }
            mappers.Add(mapper);
        }
        GoSort.SortFunc(allExtensions, StringUtil.CompareCodePoints);
        return (new ContentMapperContributions([.. mappers], [.. allExtensions]), null);

        static (ContentMapperContributions, Exception?) Fail(string message) => (new ContentMapperContributions([], []), GoErrors.New(message));
    }

    /// <summary>
    /// contentMapperFallbackResponse returns an empty response for requests made for
    /// unknown file types not handled by any content mapper. This typically serves a
    /// short window in time between when the server has unregistered content mapper
    /// extensions and when the client has stopped sending requests for those file types.
    /// </summary>
    internal static ResponseMessage? ContentMapperFallbackResponse(RequestMessage request, NoProjectException err)
    {
        if (!err.IsUnknownScriptKind) return null;
        Method method = request.Method;
        if (method == Method.TextDocumentDiagnostic)
        {
            return ResponseMessage.Success<DocumentDiagnosticResponse>(request.ID, new RelatedFullDocumentDiagnosticReport { Items = [] });
        }
        if (method == Method.CompletionItemResolve)
        {
            return request.UnmarshalParams<LsProto.CompletionItem>() is (var item, null) ? ResponseMessage.Success(request.ID, item) : null;
        }
        return s_contentMapperFallbackMethods.Contains(method) ? ResponseMessage.Success(request.ID, default(Null)) : null;
    }

    private static readonly HashSet<Method> s_contentMapperFallbackMethods =
    [
        Method.TextDocumentHover, Method.TextDocumentSignatureHelp, Method.TextDocumentDefinition, Method.TextDocumentTypeDefinition,
        Method.TextDocumentImplementation, Method.TextDocumentReferences, Method.TextDocumentDocumentHighlight, Method.TextDocumentCompletion,
        Method.TextDocumentRename, Method.TextDocumentCodeAction, Method.TextDocumentSemanticTokensFull, Method.TextDocumentSemanticTokensRange,
        Method.TextDocumentDocumentSymbol, Method.TextDocumentFoldingRange, Method.TextDocumentSelectionRange, Method.TextDocumentInlayHint,
        Method.TextDocumentCodeLens, Method.TextDocumentFormatting, Method.TextDocumentRangeFormatting, Method.TextDocumentOnTypeFormatting,
        Method.TextDocumentLinkedEditingRange, Method.TextDocumentPrepareCallHierarchy, Method.TextDocumentPrepareRename,
        Method.CallHierarchyIncomingCalls, Method.CallHierarchyOutgoingCalls,
    ];
}

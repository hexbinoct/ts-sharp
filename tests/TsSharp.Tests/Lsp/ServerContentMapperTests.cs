// Ported from TypeScript v7.1.2: tsc/internal/lsp/server_contentmapper_test.go, server_contentmapper_internal_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.JsonRpc;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TestUtil;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using CompletionItem = TsSharp.Lsp.LsProto.CompletionItem;
using InitializeParams = TsSharp.Lsp.LsProto.InitializeParams;
using LogVerbosityLevel = TsSharp.Lsp.LsProto.LogVerbosity;
using Range = TsSharp.Lsp.LsProto.Range;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;

namespace TsSharp.Tests.Lsp;

public sealed class ServerContentMapperTests
{
    private static ResponseMessage answer(RequestMessage request)
    {
        if (request.Method == Method.WorkspaceConfiguration) return ResponseMessage.Success<LspAnyArray>(request.ID, new object[4]);
        if (request.Method == Method.ClientRegisterCapability || request.Method == Method.ClientUnregisterCapability) return ResponseMessage.Success(request.ID, default(Null));
        return null;
    }


    [Fact]
    public void SetContentMapperContributionsBeforeDidOpen()
    {
        const string component = """
        <component name="ProfileCard">
        <template><h1>{{ title }}</h1></template>
        <script lang="ts">
        export const title = "Profile";
        </script>
        """;
        var files = new Dictionary<string, string>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": true },
                "contentMappers": [ { "package": "mapper", "extensions": [".vue"], "include": ["*.vue"] } ]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.ComponentMapper),
            ["/home/project/ProfileCard.vue"] = component,
        };

        var registrations = new ConcurrentQueue<Registration>();
        var unregistrations = new ConcurrentQueue<Unregistration>();
        using var isUnregistered = new System.Threading.ManualResetEventSlim();
        ResponseMessage onServerRequest(RequestMessage request)
        {
            if (request.Method == Method.ClientRegisterCapability)
            {
                foreach (Registration registration in request.UnmarshalParams<RegistrationParams>().value.Registrations) registrations.Enqueue(registration);
            }
            else if (request.Method == Method.ClientUnregisterCapability)
            {
                foreach (Unregistration unregistration in request.UnmarshalParams<UnregistrationParams>().value.Unregisterations) unregistrations.Enqueue(unregistration);
                isUnregistered.Set();
            }
            return answer(request);
        }

        var fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive));
        using var client = new LspClient(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = (RootedDirectoryPath)"/home/project",
            FS = fs,
            Spawner = ContentMapperTestUtil.NewSpawner(),
        }, onServerRequest);

        var caps = new ClientCapabilities
        {
            Workspace = new WorkspaceClientCapabilities
            {
                FileOperations = new FileOperationClientCapabilities
                {
                    DynamicRegistration = true,
                    WillRename = true,
                },
            },
            TextDocument = new TextDocumentClientCapabilities
            {
                Filters = new TextDocumentFilterClientCapabilities { RelativePatternSupport = true },
                Synchronization = new TextDocumentSyncClientCapabilities { DynamicRegistration = true },
                DocumentSymbol = new DocumentSymbolClientCapabilities { DynamicRegistration = true },
                FoldingRange = new FoldingRangeClientCapabilities { DynamicRegistration = true },
                SelectionRange = new SelectionRangeClientCapabilities { DynamicRegistration = true },
                InlayHint = new InlayHintClientCapabilities { DynamicRegistration = true },
                CodeLens = new CodeLensClientCapabilities { DynamicRegistration = true },
                CodeAction = new CodeActionClientCapabilities { DynamicRegistration = true },
                Formatting = new DocumentFormattingClientCapabilities { DynamicRegistration = true },
                RangeFormatting = new DocumentRangeFormattingClientCapabilities { DynamicRegistration = true },
                OnTypeFormatting = new DocumentOnTypeFormattingClientCapabilities
                {
                    DynamicRegistration = true,
                },
                LinkedEditingRange = new LinkedEditingRangeClientCapabilities { DynamicRegistration = true },
                CallHierarchy = new CallHierarchyClientCapabilities { DynamicRegistration = true },
                SemanticTokens = new SemanticTokensClientCapabilities
                {
                    DynamicRegistration = true,
                    Requests = new ClientSemanticTokensRequestOptions(),
                    TokenTypes = [],
                    TokenModifiers = [],
                    Formats = new TokenFormat[] { TokenFormat.Relative },
                },
            },
        };
        var (_, initMsg) = client.SendRequest(Methods.InitializeInfo, new InitializeParams
        {
            Capabilities = caps,
            RootUri = (DocumentUri)"file:///home/project",
            InitializationOptions = new InitializationOptionsOrNull(new InitializationOptions
            {
                RunExternalCode = true,
            }),
        });
        Assert.Null(initMsg);
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        LspClient.Wait(client.Server.InitComplete);

        var uri = (DocumentUri)"file:///home/project/ProfileCard.vue";
        (_, var msg) = client.SendRequest(Methods.CustomSetContentMapperContributionsInfo, new SetContentMapperContributionsParams
        {
            OpenDocuments = new TextDocumentIdentifier[] { new TextDocumentIdentifier { Uri = uri } },
            Contributions = new ContentMapperContribution[] { new ContentMapperContribution
            {
                ContributorId = "test",
                Extensions = [".vue", ".svelte"],
            } },
        });
        Assert.Null(msg);

        Registration[] registered = [.. registrations];
        Assert.True(registered.Length > 0, "expected dynamic registrations");
        var expectedMapperRegistrations = new Dictionary<string, bool>
        {
            ["content-mapper-did-open"] = false,
            ["content-mapper-did-change"] = false,
            ["content-mapper-did-close"] = false,
            ["content-mapper-semantic-tokens"] = false,
            ["content-mapper-document-symbol"] = false,
            ["content-mapper-folding-range"] = false,
            ["content-mapper-selection-range"] = false,
            ["content-mapper-inlay-hint"] = false,
            ["content-mapper-code-lens"] = false,
            ["content-mapper-code-action"] = false,
            ["content-mapper-formatting"] = false,
            ["content-mapper-range-formatting"] = false,
            ["content-mapper-on-type-formatting"] = false,
            ["content-mapper-linked-editing"] = false,
            ["content-mapper-call-hierarchy"] = false,
            ["content-mapper-will-rename-files"] = false,
        };
        foreach (var registration in registered)
        {
            if (!expectedMapperRegistrations.ContainsKey(registration.Id))
            {
                Assert.False(registration.Id.StartsWith("content-mapper-", StringComparison.Ordinal), $"unexpected unsupported content mapper registration \"{registration.Id}\"");
            }
            else
            {
                expectedMapperRegistrations[registration.Id] = true;
            }
            if (registration.Id == "content-mapper-did-open")
            {
                var selector = ((TextDocumentRegistrationOptions)registration.RegisterOptions.Options).DocumentSelector.DocumentSelector;
                Assert.True(selector != null && (selector).Length == 1);
                var pattern = (selector)[0].Pattern.Pattern.RelativePattern;
                Assert.NotNull(pattern);
                Assert.Equal("file:///home/project", (string)(pattern.BaseUri.URI));
                Assert.Equal("*.vue", pattern.Pattern);
            }
            if (registration.Id == "content-mapper-semantic-tokens")
            {
                var selector = ((SemanticTokensRegistrationOptions)registration.RegisterOptions.Options).DocumentSelector.DocumentSelector;
                Assert.True(selector != null && (selector).Length == 1);
                var pattern = (selector)[0].Pattern.Pattern.RelativePattern;
                Assert.NotNull(pattern);
                Assert.Equal("file:///home/project", (string)(pattern.BaseUri.URI));
                Assert.Equal("*.vue", pattern.Pattern);
            }
            if (registration.Id == "content-mapper-code-action")
            {
                Assert.Equal((CodeActionKind[])[CodeActionKind.QuickFix, (CodeActionKind)"source.organizeImports.ts", (CodeActionKind)"source.removeUnusedImports.ts", (CodeActionKind)"source.sortImports.ts", (CodeActionKind)"source.fixAll.ts"], ((CodeActionRegistrationOptions)registration.RegisterOptions.Options).CodeActionKinds);
            }
            if (registration.Id == "content-mapper-will-rename-files")
            {
                // Rename filters deliberately cover the whole extension, even for narrowed selectors.
                var filters = ((FileOperationRegistrationOptions)registration.RegisterOptions.Options).Filters;
                Assert.Single(filters);
                Assert.Equal("**/*.vue", filters[0].Pattern.Glob);
            }
        }
        foreach (var (id, found) in expectedMapperRegistrations)
        {
            Assert.True(found, $"expected {id} registration for .vue");
        }

        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = uri, LanguageId = (LanguageKind)"vue", Version = 1, Text = component },
        });
        var (hover, hoverMsg) = client.SendRequest(Methods.TextDocumentHoverInfo, new HoverParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = new Position { Line = 3, Character = 15 },
        });
        Assert.Null(hoverMsg);
        Assert.NotNull(hover.Hover);

        Assert.Null(fs.WriteFile((RootedFilePath)"/home/project/tsconfig.json", """
        {
            "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": true }
        }
        """));
        client.SendNotification(Methods.WorkspaceDidChangeWatchedFilesInfo, new DidChangeWatchedFilesParams
        {
            Changes = new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///home/project/tsconfig.json", Type = FileChangeType.Changed } },
        });
        (hover, hoverMsg) = client.SendRequest(Methods.TextDocumentHoverInfo, new HoverParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = new Position { Line = 3, Character = 15 },
        });
        Assert.Null(hoverMsg);
        Assert.Null(hover.Hover);
        var (diagnostics, diagnosticMsg) = client.SendRequest(Methods.TextDocumentDiagnosticInfo, new DocumentDiagnosticParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
        });
        Assert.Null(diagnosticMsg);
        Assert.NotNull(diagnostics.FullDocumentDiagnosticReport);
        Assert.Empty(diagnostics.FullDocumentDiagnosticReport.Items);
        var (completion, completionMsg) = client.SendRequest(Methods.TextDocumentCompletionInfo, new CompletionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = new Position { Line = 3, Character = 15 },
        });
        Assert.Null(completionMsg);
        Assert.True(completion.Items == null && completion.List == null);
        var (references, referencesMsg) = client.SendRequest(Methods.TextDocumentReferencesInfo, new ReferenceParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = new Position { Line = 3, Character = 15 },
            Context = new ReferenceContext { IncludeDeclaration = true },
        });
        Assert.Null(referencesMsg);
        Assert.Null(references.Locations);
        var (rename, renameMsg) = client.SendRequest(Methods.TextDocumentRenameInfo, new RenameParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = new Position { Line = 3, Character = 15 },
            NewName = "renamed",
        });
        Assert.Null(renameMsg);
        Assert.Null(rename.WorkspaceEdit);
        var textDocument = new TextDocumentIdentifier { Uri = uri };
        var position = new Position { Line = 3, Character = 15 };
        var range_ = new Range { Start = position, End = position };
        var options = new FormattingOptions { TabSize = 4, InsertSpaces = true };
        var item = new CallHierarchyItem
        {
            Name = "stale",
            Kind = SymbolKind.Function,
            Uri = uri,
            Range = range_,
            SelectionRange = range_,
        };
        expectNull(Methods.TextDocumentSignatureHelpInfo, new SignatureHelpParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.TextDocumentDefinitionInfo, new DefinitionParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.TextDocumentTypeDefinitionInfo, new TypeDefinitionParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.TextDocumentImplementationInfo, new ImplementationParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.TextDocumentDocumentHighlightInfo, new DocumentHighlightParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.TextDocumentCodeActionInfo, new CodeActionParams
        {
            TextDocument = textDocument,
            Range = range_,
            Context = new CodeActionContext { Diagnostics = new Diagnostic[0] },
        });
        expectNull(Methods.TextDocumentSemanticTokensFullInfo, new SemanticTokensParams { TextDocument = textDocument });
        expectNull(Methods.TextDocumentSemanticTokensRangeInfo, new SemanticTokensRangeParams { TextDocument = textDocument, Range = range_ });
        expectNull(Methods.TextDocumentDocumentSymbolInfo, new DocumentSymbolParams { TextDocument = textDocument });
        expectNull(Methods.TextDocumentFoldingRangeInfo, new FoldingRangeParams { TextDocument = textDocument });
        expectNull(Methods.TextDocumentSelectionRangeInfo, new SelectionRangeParams { TextDocument = textDocument, Positions = new Position[] { position } });
        expectNull(Methods.TextDocumentInlayHintInfo, new InlayHintParams { TextDocument = textDocument, Range = range_ });
        expectNull(Methods.TextDocumentCodeLensInfo, new CodeLensParams { TextDocument = textDocument });
        expectNull(Methods.TextDocumentFormattingInfo, new DocumentFormattingParams { TextDocument = textDocument, Options = options });
        expectNull(Methods.TextDocumentRangeFormattingInfo, new DocumentRangeFormattingParams { TextDocument = textDocument, Range = range_, Options = options });
        expectNull(Methods.TextDocumentOnTypeFormattingInfo, new DocumentOnTypeFormattingParams { TextDocument = textDocument, Position = position, Ch = ";", Options = options });
        expectNull(Methods.TextDocumentLinkedEditingRangeInfo, new LinkedEditingRangeParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.TextDocumentPrepareCallHierarchyInfo, new CallHierarchyPrepareParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.TextDocumentPrepareRenameInfo, new PrepareRenameParams { TextDocument = textDocument, Position = position });
        expectNull(Methods.CallHierarchyIncomingCallsInfo, new CallHierarchyIncomingCallsParams { Item = item });
        expectNull(Methods.CallHierarchyOutgoingCallsInfo, new CallHierarchyOutgoingCallsParams { Item = item });
        expectNull(Methods.WorkspaceWillRenameFilesInfo, new RenameFilesParams
        {
            Files = new FileRename[] { new FileRename { OldUri = uri, NewUri = (DocumentUri)"file:///home/project/Renamed.vue" } },
        });
        void expectNull<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params) where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
        {
            ResponseMessage response = LspClient.Wait(client.Start(info, @params).response);
            Assert.Null(response.Error);
            Assert.Equal("null", ((RawJson)response.Result).ToString());
        }
        var staleCompletionItem = new CompletionItem
        {
            Label = "stale",
            Data = new CompletionItemData { FileName = "/home/project/ProfileCard.vue", Position = 0, Name = "stale" },
        };
        var (completionItem, completionResolveMsg) = client.SendRequest(Methods.CompletionItemResolveInfo, staleCompletionItem);
        Assert.Null(completionResolveMsg);
        Assert.Equal(LspJson.Marshal(staleCompletionItem), LspJson.Marshal(completionItem));
        var (_, codeLensMsg) = client.SendRequest(Methods.CodeLensResolveInfo, new CodeLens
        {
            Range = range_,
            Data = new CodeLensData { Uri = uri, Kind = (CodeLensKind)"references", Position = 0 },
        });
        Assert.NotNull(codeLensMsg);
        Assert.Equal((int)ErrorCode.ContentModified, codeLensMsg.Code);
        Assert.True(isUnregistered.Wait(LspClient.Patience, TestContext.Current.CancellationToken));
        Unregistration[] unregistered = [.. unregistrations];
        Assert.True(unregistered.Length > 0, "expected dynamic unregistration");
        var expectedUnregistrations = new Dictionary<string, bool>();
        foreach (var id in expectedMapperRegistrations.Keys)
        {
            expectedUnregistrations[id] = false;
        }
        foreach (var unregistration in unregistered)
        {
            if (!expectedUnregistrations.ContainsKey(unregistration.Id))
            {
                Assert.False(unregistration.Id.StartsWith("content-mapper-", StringComparison.Ordinal), $"unexpected unsupported content mapper unregistration \"{unregistration.Id}\"");
            }
            else
            {
                expectedUnregistrations[unregistration.Id] = true;
            }
        }
        foreach (var (id, found) in expectedUnregistrations)
        {
            Assert.True(found, $"expected {id} unregistration");
        }

        client.SendNotification(Methods.TextDocumentDidCloseInfo, new DidCloseTextDocumentParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
        });
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, true)]
    [InlineData(true, "/VS Code/Code", true)]
    [InlineData(false, "/VS Code/Code", false)]
    public void ContentMapperNodeExecutablePathInitializationOption(bool runExternalCode, string nodeExecutablePath, bool expectContentMappings)
    {
        var files = new Dictionary<string, string>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": true },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/project/app.box"] = "export const version = #{target};\n",
            ["/home/project/main.ts"] = "import { version } from \"./app.box\";\nexport const twice: number = version * 2;\n",
        };

                Spawner spawner = ContentMapperTestUtil.NewSpawner();
        if (nodeExecutablePath != null)
        {
            const string manifestPath = "/home/project/node_modules/mapper/package.json";
            files[manifestPath] = files[manifestPath].Replace(ContentMapperTestUtil.TransformingMapper, "node", StringComparison.Ordinal);
            Spawner mapperSpawner = spawner;
            spawner = new SpawnerFunc((command, dir, stderr) =>
                command[0] == nodeExecutablePath ? mapperSpawner.Spawn([ContentMapperTestUtil.TransformingMapper], dir, stderr) : (null, new InvalidOperationException("wrong command " + command[0])));
        }
        using var client = new LspClient(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = (RootedDirectoryPath)"/home/project",
            FS = BundledUtil.WrapFS(VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive)),
            Spawner = spawner,
        }, answer);

        var (_, initMsg) = client.SendRequest(Methods.InitializeInfo, new InitializeParams
        {
            Capabilities = new ClientCapabilities(),
            RootUri = (DocumentUri)"file:///home/project",
            InitializationOptions = new InitializationOptionsOrNull(new InitializationOptions
            {
                RunExternalCode = runExternalCode,
                NodeExecutablePath = nodeExecutablePath,
            }),
        });
        Assert.Null(initMsg);
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        LspClient.Wait(client.Server.InitComplete);

        var uri = (DocumentUri)"file:///home/project/main.ts";
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = uri, LanguageId = LanguageKind.TypeScript, Version = 1, Text = files["/home/project/main.ts"] },
        });
        // A request round trip ensures the didOpen notification has been processed.
        (_, var hoverMsg) = client.SendRequest(Methods.TextDocumentHoverInfo, new HoverParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = new Position { Line = 1, Character = 13 },
        });
        Assert.Null(hoverMsg);

        var languageService = client.Server.Session.GetLanguageService(Context.Background, uri);
        var boxFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
        if (expectContentMappings)
        {
            Assert.NotNull(boxFile);
            Assert.True(boxFile.Text().Contains("export const version = 7;", StringComparison.Ordinal), $"app.box was not transformed: \"{boxFile.Text()}\"");
        }
        else
        {
            Assert.NotNull(boxFile);
            Assert.Equal("", boxFile.Text());
        }
    }
}

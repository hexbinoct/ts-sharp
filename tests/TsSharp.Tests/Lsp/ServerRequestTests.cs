// Ported from TypeScript v7.1.2: tsc/internal/lsp/{server_projectreference_updates_test.go, server_completion_test.go, server_completion_internal_test.go}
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

public sealed class ServerRequestTests
{
    internal static ResponseMessage answer(RequestMessage request)
    {
        if (request.Method == Method.WorkspaceConfiguration) return ResponseMessage.Success<LspAnyArray>(request.ID, new object[4]);
        if (request.Method == Method.ClientRegisterCapability || request.Method == Method.ClientUnregisterCapability) return ResponseMessage.Success(request.ID, default(Null));
        return null;
    }

    private static LspClient initClient(IFS fs, string cwd, UserPreferences prefs)
    {
        var client = new LspClient(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = TsPathUtil.RootedDirectoryPathFromNormalized(cwd),
            FS = BundledUtil.WrapFS(fs),
        }, answer);
        var (_, initError) = client.SendRequest(Methods.InitializeInfo, new InitializeParams { Capabilities = new ClientCapabilities() });
        Assert.Null(initError);
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        LspClient.Wait(client.Server.InitComplete);
        client.SendNotification(Methods.WorkspaceDidChangeConfigurationInfo, new DidChangeConfigurationParams
        {
            Settings = new Dictionary<string, object> { ["typescript"] = prefs.ToConfig() },
        });
        return client;
    }

    // ---- server_projectreference_updates_test.go ----------------------------------------------------------------------

    [Fact]
    public void ReferencesAfterAncestorProjectConfigDeletion1()
    {
        IFsWithSys fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/root/tsconfig.json"] = """
            {
                "files": [],
                "references": [{ "path": "./project" }]
            }
            """,
            ["/root/project/tsconfig.json"] = """
            {
                "compilerOptions": { "composite": true },
                "include": ["src/**/*.ts"]
            }
            """,
            ["/root/project/src/main.ts"] = "export function helloWorld() {}\nhelloWorld()\n",
        }, CaseSensitivity.CaseInsensitive);
        using LspClient client = initClient(fs, "/root", UserPreferences.Default);

        var mainURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/root/project/src/main.ts");
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = mainURI, LanguageId = LanguageKind.TypeScript, Text = "export function helloWorld() {}\nhelloWorld()\n" },
        });

        // Prime the child project so opening a file creates the ancestor configured-project placeholder.
        var (_, msg) = client.SendRequest(Methods.TextDocumentDocumentSymbolInfo, new DocumentSymbolParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = mainURI },
        });
        Assert.Null(msg);

        Assert.Null(fs.Remove((RootedPath)"/root/tsconfig.json"));
        client.SendNotification(Methods.WorkspaceDidChangeWatchedFilesInfo, new DidChangeWatchedFilesParams
        {
            Changes = new FileEvent[] { new FileEvent
            {
                Uri = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/root/tsconfig.json"),
                Type = FileChangeType.Deleted,
            } },
        });

        (var resp, msg) = client.SendRequest(Methods.TextDocumentReferencesInfo, new ReferenceParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = mainURI },
            Position = new Position { Line = 1, Character = 3 },
            Context = new ReferenceContext { IncludeDeclaration = true },
        });
        Assert.Null(msg);
        Assert.NotNull(resp.Locations);
        Assert.Equal(2, (resp.Locations).Length);
        Assert.Equal(resp.Locations, new Location[]
        {
            new Location
            {
                Uri = mainURI,
                Range = new Range
                {
                    Start = new Position { Line = 0, Character = 16 },
                    End = new Position { Line = 0, Character = 26 },
                },
            },
            new Location
            {
                Uri = mainURI,
                Range = new Range
                {
                    Start = new Position { Line = 1, Character = 0 },
                    End = new Position { Line = 1, Character = 10 },
                },
            },
        });
    }

    // ---- server_completion_test.go -------------------------------------------------------------------------------------

    private static CompletionItem[] completionItems(CompletionResponse resp)
    {
        if (resp.List != null)
        {
            return resp.List.Items;
        }
        if (resp.Items != null)
        {
            return resp.Items;
        }
        return null;
    }

    private static CompletionItem findCompletionItem(CompletionItem[] items, string label)
    {
        foreach (var item in items)
        {
            if (item.Label == label)
            {
                return item;
            }
        }
        return null;
    }

    // Verifies that completion succeeds on a file that was already closed
    // by the time the server processes the completion request.
    [Fact]
    public void CompletionAfterFileClose()
    {
        var prefs = UserPreferences.Default with { CompletionPreferences = UserPreferences.Default.CompletionPreferences with {
            IncludeCompletionsForModuleExports = Tristate.TSTrue,
            IncludeCompletionsForImportStatements = Tristate.TSTrue,
        } };
        using LspClient client = initClient(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/home/projects/tsconfig.json"] = """{"compilerOptions": {"module": "esnext", "target": "esnext"}}""",
            ["/home/projects/a.ts"] = "export const someVar = 10;",
            ["/home/projects/b.ts"] = "s",
        }, CaseSensitivity.CaseInsensitive), "/home/projects", prefs);

        var aURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/a.ts");
        var bURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/b.ts");
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = aURI, LanguageId = LanguageKind.TypeScript, Text = "export const someVar = 10;" },
        });
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = bURI, LanguageId = LanguageKind.TypeScript, Text = "s" },
        });

        client.SendNotification(Methods.TextDocumentDidCloseInfo, new DidCloseTextDocumentParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = bURI },
        });

        var (resp, msg) = client.SendRequest(Methods.TextDocumentCompletionInfo, new CompletionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = bURI },
            Position = new Position { Line = 0, Character = 1 },
            Context = new CompletionContext(),
        });
        Assert.Null(msg);
        var item = findCompletionItem(completionItems(resp), "someVar");
        Assert.NotNull(item);
        Assert.True(item.Data != null && item.Data.AutoImport != null);
        Assert.Equal("./a", item.Data.AutoImport.ModuleSpecifier);
    }

    // Completion request is enqueued first, then a close notification is sent.
    // This guarantees the completion enters the input channel before the close.
    [Fact]
    public void CompletionWithConcurrentFileClose()
    {
        var prefs = UserPreferences.Default with { CompletionPreferences = UserPreferences.Default.CompletionPreferences with {
            IncludeCompletionsForModuleExports = Tristate.TSTrue,
            IncludeCompletionsForImportStatements = Tristate.TSTrue,
        } };
        using LspClient client = initClient(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/home/projects/tsconfig.json"] = """{"compilerOptions": {"module": "esnext", "target": "esnext"}}""",
            ["/home/projects/a.ts"] = "export const someVar = 10;",
            ["/home/projects/b.ts"] = "s",
        }, CaseSensitivity.CaseInsensitive), "/home/projects", prefs);

        var aURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/a.ts");
        var bURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/b.ts");
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = aURI, LanguageId = LanguageKind.TypeScript, Text = "export const someVar = 10;" },
        });
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = bURI, LanguageId = LanguageKind.TypeScript, Text = "s" },
        });

        var waitForCompletion = client.Start(Methods.TextDocumentCompletionInfo, new CompletionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = bURI },
            Position = new Position { Line = 0, Character = 1 },
            Context = new CompletionContext(),
        });

        client.SendNotification(Methods.TextDocumentDidCloseInfo, new DidCloseTextDocumentParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = bURI },
        });

        ResponseMessage response = LspClient.Wait(waitForCompletion.response);
        Assert.Null(response.Error);
        CompletionResponse resp = Methods.TextDocumentCompletionInfo.UnmarshalResult(response.Result).Item1;
        var item = findCompletionItem(completionItems(resp), "someVar");
        Assert.NotNull(item);
        Assert.True(item.Data != null && item.Data.AutoImport != null);
        Assert.Equal("./a", item.Data.AutoImport.ModuleSpecifier);
    }

    [Fact]
    public void CompletionForUnopenedFile()
    {
        var prefs = UserPreferences.Default;
        using LspClient client = initClient(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/home/projects/tsconfig.json"] = """{"compilerOptions": {"module": "esnext", "target": "esnext"}}""",
            ["/home/projects/c.ts"] = "let xyz = 1;\nxy",
        }, CaseSensitivity.CaseInsensitive), "/home/projects", prefs);

        var cURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/c.ts");
        var (resp, msg) = client.SendRequest(Methods.TextDocumentCompletionInfo, new CompletionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = cURI },
            Position = new Position { Line = 1, Character = 2 },
            Context = new CompletionContext(),
        });
        Assert.Null(msg);
        Assert.NotNull(findCompletionItem(completionItems(resp), "xyz"));
    }

    [Fact]
    public void AutoImportCompletionForUnopenedFile()
    {
        var prefs = UserPreferences.Default with { CompletionPreferences = UserPreferences.Default.CompletionPreferences with {
            IncludeCompletionsForModuleExports = Tristate.TSTrue,
            IncludeCompletionsForImportStatements = Tristate.TSTrue,
        } };
        using LspClient client = initClient(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/home/projects/tsconfig.json"] = """{"compilerOptions": {"module": "esnext", "target": "esnext"}}""",
            ["/home/projects/a.ts"] = "export const someVar = 10;",
            ["/home/projects/c.ts"] = "s",
        }, CaseSensitivity.CaseInsensitive), "/home/projects", prefs);

        var cURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/c.ts");
        var (resp, msg) = client.SendRequest(Methods.TextDocumentCompletionInfo, new CompletionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = cURI },
            Position = new Position { Line = 0, Character = 1 },
            Context = new CompletionContext(),
        });
        Assert.Null(msg);
        var item = findCompletionItem(completionItems(resp), "someVar");
        Assert.NotNull(item);
        Assert.True(item.Data != null && item.Data.AutoImport != null);
        Assert.Equal("./a", item.Data.AutoImport.ModuleSpecifier);
    }

    // TestCompletionSnapshotFreezing verifies that the auto-import retry uses the
    // snapshot captured in the sync phase, not a newer one that includes a
    // concurrent DidChange. Without snapshot freezing the retry would flush the
    // pending change, making position/prefix inconsistent with the request.
    [Fact]
    public void CompletionSnapshotFreezing()
    {
        var prefs = UserPreferences.Default with { CompletionPreferences = UserPreferences.Default.CompletionPreferences with {
            IncludeCompletionsForModuleExports = Tristate.TSTrue,
            IncludeCompletionsForImportStatements = Tristate.TSTrue,
        } };
        using LspClient client = initClient(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/home/projects/tsconfig.json"] = """{"compilerOptions": {"module": "esnext", "target": "esnext"}}""",
            ["/home/projects/a.ts"] = "export const someVar = 10;",
            ["/home/projects/b.ts"] = "someV",
        }, CaseSensitivity.CaseInsensitive), "/home/projects", prefs);

        var aURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/a.ts");
        var bURI = LsConvUtil.FileNameToDocumentURI((RootedFilePath)"/home/projects/b.ts");
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = aURI, LanguageId = LanguageKind.TypeScript, Text = "export const someVar = 10;" },
        });
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = bURI, LanguageId = LanguageKind.TypeScript, Text = "someV" },
        });

        var waitForCompletion = client.Start(Methods.TextDocumentCompletionInfo, new CompletionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = bURI },
            Position = new Position { Line = 0, Character = 5 },
            Context = new CompletionContext(),
        });

        client.SendNotification(Methods.TextDocumentDidChangeInfo, new DidChangeTextDocumentParams
        {
            TextDocument = new VersionedTextDocumentIdentifier { Uri = bURI, Version = 2 },
            ContentChanges = new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangeWholeDocument { Text = "notMatching" },
            },
        });

        ResponseMessage response = LspClient.Wait(waitForCompletion.response);
        Assert.Null(response.Error);
        CompletionResponse resp = Methods.TextDocumentCompletionInfo.UnmarshalResult(response.Result).Item1;
        var item = findCompletionItem(completionItems(resp), "someVar");
        Assert.NotNull(item);
        Assert.True(item.Data != null && item.Data.AutoImport != null);
        Assert.Equal("./a", item.Data.AutoImport.ModuleSpecifier);
    }

    [Theory]
    [InlineData("relative.ts", "completion item data fileName must be absolute")]
    [InlineData("^/invalid", "completion item data fileName must be a valid dynamic path")]
    [InlineData("^/~ts-uri~/scheme/authority/~ts-uri-escape~zz~", "completion item data fileName must be a valid dynamic path")]
    public void CompletionItemResolveRejectsFileName(string fileName, string expected)
    {
        using LspClient client = initClient(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive), "/", UserPreferences.Default);
        var (_, err) = client.SendRequest(Methods.CompletionItemResolveInfo, new CompletionItem { Label = "x", Data = new CompletionItemData { FileName = fileName } });
        Assert.Contains(expected, err!.Message);
    }
}

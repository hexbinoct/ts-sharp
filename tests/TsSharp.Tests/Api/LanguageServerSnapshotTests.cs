// Ported from TypeScript v7.1.2: tsc/internal/api/session_apistate_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TsSharp.Api;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using Xunit;
using Program = TsSharp.Compiling.Program;
using static TsSharp.Tests.Projects.GoTest;

namespace TsSharp.Tests.Api;

public sealed class LanguageServerSnapshotTests
{
    private const string Method = "getCurrentLanguageServerSnapshot";
    private const string Config = "/home/projects/p/tsconfig.json";
    private const string Index = "/home/projects/p/index.ts";

    private static object CreateProgram(string file) => new { rootFiles = new[] { file }, compilerOptions = new { noLib = true } };

    private static JsonNode Ask(ApiClient client, object? changes = null, JsonNode? baseSnapshot = null) =>
        client.Call(Method, new { baseSnapshot = (baseSnapshot is null ? 0 : (ulong)baseSnapshot["snapshot"]!), changes = changes ?? new { } });

    private static Project? ConfiguredProject(TsSharp.Projects.Session session, string name = Config) =>
        session.Snapshot().ProjectCollection.ConfiguredProject(TsPathUtil.PathKeyFromCanonical(name));

    private static int SyntheticProjects(TsSharp.Projects.Session session) => session.Snapshot().ProjectCollection.SyntheticProjects().Count();

    private static void Change(TsSharp.Projects.Session session, SessionUtils utils, string fileName, string content)
    {
        Assert.Null(utils.FS().WriteFile((RootedFilePath)fileName, content));
        session.DidChangeWatchedFiles([new FileEvent { Uri = Uri(fileName), Type = FileChangeType.Changed }]);
    }

    private static DocumentUri Uri(string fileName) => new DocumentIdentifier(fileName).ToURI((RootedDirectoryPath)"/");

    private static string[] OpenedFiles(JsonNode response) =>
        [.. response["operation"]!["openedFiles"]!.AsArray().Select(static file => (string)file!["project"]!)];

    [Fact]
    public void GetCurrentLanguageServerSnapshotAdoptsChanges()
    {
        const string fileName = "/home/projects/p/src/index.ts";
        var (projectSession, utils) = ProjectTestUtil.Setup(new()
        {
            [Config] = """{ "compilerOptions": { "strict": true } }""",
            [fileName] = "export const x = 1;",
        });
        using var close = defer(projectSession.Close);
        ApiClient client = ApiClient.Of(projectSession);
        OpenState Open() => client.Session.languageServerOpenState;

        JsonNode response = Ask(client, new { openProjects = new[] { Config } });
        Assert.Single(Open().Projects);
        Assert.Equal(projectSession.Snapshot().ID(), (ulong)response["snapshot"]!);
        Handle project = response.Project();
        Assert.NotEqual(0UL, project.Value);
        Assert.NotNull(ConfiguredProject(projectSession));

        Change(projectSession, utils, fileName, "export const x = 2;");
        JsonNode dirty = Ask(client, null, response);
        Assert.True(ConfiguredProject(projectSession)!.IsDirty());

        JsonNode unchanged = Ask(client, new { openProjects = new[] { Config } }, dirty);
        Assert.False((bool)unchanged["projects"]![0]!["dirty"]!);
        Assert.Equal(project, unchanged.Project());
        Assert.Single(Open().Projects);

        JsonNode removed = Ask(client, new { closeProjects = new[] { Config } }, unchanged);
        Assert.Empty(removed["projects"]!.AsArray());
        Assert.Equal([Config], removed["changes"]!["removedProjects"]!.AsArray().Select(static id => (string)id!));
        Assert.Empty(Open().Projects);
        Assert.Contains("not found", Assert.Throws<RequestException>(() => client.Data(removed).GetProject(project)).Message);
        client.Data(response).GetProject(project);

        client.Dispose();
        Assert.Empty(Open().Projects);
        Assert.Null(ConfiguredProject(projectSession));
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotRejectsStandaloneSession()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Assert.Contains("requires an LSP-connected API session", client.Fail(Method, new { }));
    }

    [Fact]
    public void OpenProjectRejectsReservedProjectID()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Assert.Contains("invalid configured project ID", client.Fail("createSnapshot", new { openProjects = new[] { "/dev/null/inferred" } }));
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotCloseAndReopenProject()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Config] = "{}" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        string[] project = [Config];
        Ask(client, new { openProjects = project });
        Ask(client, new { closeProjects = project, openProjects = project });
        Assert.Single(client.Session.languageServerOpenState.Projects);
        Assert.NotNull(ConfiguredProject(projectSession));
        Ask(client, new { closeProjects = project });
        Assert.Empty(client.Session.languageServerOpenState.Projects);
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotCloseAndReopenFile()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Config] = "{}", [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        string[] file = [Index];
        Ask(client, new { openFiles = file });
        Ask(client, new { closeFiles = file, openFiles = file });
        Assert.Single(client.Session.languageServerOpenState.Files);
        Assert.NotNull(projectSession.Snapshot().GetDefaultProject(Uri(Index)));
        Ask(client, new { closeFiles = file });
        Assert.Empty(client.Session.languageServerOpenState.Files);
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotFlushesPendingLSPChanges()
    {
        const string changed = "export const value: string = \"ok\";";
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Index] = "export const value: string = 1;" });
        using var close = defer(projectSession.Close);
        projectSession.DidOpenFile(Context.Background, Uri(Index), 1, changed, LanguageKind.TypeScript);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode response = client.Call(Method, new { });
        Assert.Equal(projectSession.Snapshot().ID(), (ulong)response["snapshot"]!);
        Assert.Equal(changed, client.Data(response).Snapshot.GetFile((RootedFilePath)Index)!.Content());
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotReportsOpenedFilesInRequestOrder()
    {
        const string inferredFile = "/home/projects/loose.ts";
        var (projectSession, utils) = ProjectTestUtil.Setup(new()
        {
            [Config] = "{}",
            [Index] = "export const configured = 1;",
            [inferredFile] = "export const inferred = 1;",
        });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        var changes = new { openFiles = new[] { inferredFile, Index } };
        JsonNode first = Ask(client, changes);
        Assert.Equal(["/dev/null/inferred", Config], OpenedFiles(first));
        Change(projectSession, utils, Index, "export const configured = 2;");
        JsonNode dirty = Ask(client, null, first);
        Assert.True(ConfiguredProject(projectSession)!.IsDirty());

        JsonNode reopened = Ask(client, changes, dirty);
        Assert.Equal(OpenedFiles(first), OpenedFiles(reopened));
        Assert.False(ConfiguredProject(projectSession)!.IsDirty());
        Assert.Equal(2, client.Session.languageServerOpenState.Files.Count);
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotCreatesAndRemovesPrograms()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode created = Ask(client, new { createPrograms = new[] { CreateProgram(Index) } });
        Assert.Single(created["projects"]!.AsArray());
        Assert.Equal(1, SyntheticProjects(projectSession));

        string id = created.ProjectID();
        JsonNode removed = Ask(client, new { removePrograms = new[] { id, id } });
        Assert.Empty(removed["projects"]!.AsArray());
        Assert.Equal(0, SyntheticProjects(projectSession));
    }

    [Fact]
    public void OpenFilePreservesWindowsDriveLetterCase()
    {
        const string fileName = "D:/repo/index.ts";
        var (init, _) = ApiClient.Init(new() { ["D:/repo/tsconfig.json"] = "{}", [fileName] = "export const value = 1;" }, "D:/repo");
        var projectSession = new TsSharp.Projects.Session(init);
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode response = Ask(client, new { openFiles = new[] { fileName } });
        Assert.Equal(fileName, client.Program(response).GetSourceFile((RootedFilePath)fileName)!.FileName().AsString());
    }

    [Fact]
    public void ClosingAPISessionRemovesCreatedLanguageServerPrograms()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        ApiClient client = ApiClient.Of(projectSession);
        Ask(client, new { createPrograms = new[] { CreateProgram(Index) } });
        Assert.Equal(1, SyntheticProjects(projectSession));
        client.Dispose();
        Assert.Equal(0, SyntheticProjects(projectSession));
    }

    [Fact]
    public void LanguageServerProgramOwnershipIsIsolatedByAPISession()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        ApiClient owner = ApiClient.Of(projectSession);
        JsonNode created = Ask(owner, new { createPrograms = new[] { CreateProgram(Index) } });

        ApiClient other = ApiClient.Of(projectSession);
        Ask(other, new { removePrograms = new[] { created.ProjectID() } });
        Assert.Equal(1, SyntheticProjects(projectSession));
        other.Dispose();
        Assert.Equal(1, SyntheticProjects(projectSession));
        owner.Dispose();
        Assert.Equal(0, SyntheticProjects(projectSession));
    }

    [Fact]
    public void LanguageServerProgramReconfigurationIsIsolatedByAPISession()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        using ApiClient owner = ApiClient.Of(projectSession);
        JsonNode created = Ask(owner, new { createPrograms = new[] { CreateProgram(Index) } });
        using ApiClient other = ApiClient.Of(projectSession);
        Assert.Contains("not owned by this API session", other.Fail(Method, new
        {
            changes = new { reconfigurePrograms = new[] { new { id = created.ProjectID(), rootFiles = new[] { Index }, compilerOptions = new { noLib = true, strict = true } } } },
        }));
    }

    [Fact]
    public void OpeningProjectOwnedByAnotherAPISessionEnsuresProgram()
    {
        var (projectSession, utils) = ProjectTestUtil.Setup(new() { [Config] = "{}", [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        var openProject = new { openProjects = new[] { Config } };
        ApiClient owner = ApiClient.Of(projectSession);
        Ask(owner, openProject);
        Change(projectSession, utils, Index, "export const value = 2;");
        Ask(owner);
        Assert.True(ConfiguredProject(projectSession)!.IsDirty());

        ApiClient other = ApiClient.Of(projectSession);
        JsonNode opened = Ask(other, openProject);
        Assert.False((bool)opened["projects"]![0]!["dirty"]!);
        Assert.Single(other.Session.languageServerOpenState.Projects);
        other.Dispose();
        Assert.NotNull(ConfiguredProject(projectSession));
        owner.Dispose();
        Assert.Null(ConfiguredProject(projectSession));
    }

    [Fact]
    public void FailedLanguageServerSnapshotOpenIsNotAdopted()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { ["/notes.txt"] = "text" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        Snapshot before = projectSession.Snapshot();
        Assert.Contains("no project found for opened file", client.Fail(Method, new { changes = new { openFiles = new[] { "/notes.txt" } } }));
        Assert.Same(before, projectSession.Snapshot());
        Assert.Empty(client.Session.languageServerOpenState.Files);
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotOpeningLSPFileEnsuresConfiguredProgram()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Config] = "{}", [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        projectSession.DidOpenFile(Context.Background, Uri(Index), 1, "export const value = 1;", LanguageKind.TypeScript);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode initial = client.Call(Method, new { });
        Assert.False((bool)initial["projects"]![0]!["dirty"]!);

        projectSession.DidChangeFile(Uri(Index), 2, [new TextDocumentContentChangePartialOrWholeDocument
        {
            WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "export const value = 2;" },
        }]);
        JsonNode dirty = Ask(client, null, initial);
        Assert.True((bool)dirty["projects"]![0]!["dirty"]!);
        JsonNode ensured = Ask(client, new { openFiles = new[] { Index } }, dirty);
        Assert.False((bool)ensured["projects"]![0]!["dirty"]!);
        Assert.Equal(initial.ProjectID(), OpenedFiles(ensured)[0]);
    }

    [Fact]
    public void OpenProjectsWithCircularExtendsReportCircularity()
    {
        const string first = "/home/projects/p1/tsconfig.json", second = "/home/projects/p2/tsconfig.json";
        var (projectSession, _) = ProjectTestUtil.Setup(new()
        {
            [first] = """{ "extends": "../shared/base.json" }""",
            [second] = """{ "extends": "../shared/base.json" }""",
            ["/home/projects/shared/base.json"] = """{ "extends": "../p2/tsconfig.json" }""",
            ["/home/projects/p1/a.ts"] = "export const a = 1;",
            ["/home/projects/p2/b.ts"] = "export const b = 1;",
        });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        client.Call("createSnapshot", new { openProjects = new[] { first } });
        JsonNode response = client.Call("createSnapshot", new { openProjects = new[] { second } });
        int project = response["projects"]!.AsArray().ToList().FindIndex(static project => (string)project!["id"]! == second);
        JsonNode diagnostics = client.Call("getConfigFileParsingDiagnostics", ApiClient.In(response, project));
        Assert.Equal([18000], diagnostics.AsArray().Select(static diagnostic => (int)diagnostic!["code"]!));
    }

    [Fact]
    public void GetCurrentLanguageServerSnapshotCloseProjectRetainsProjectForOpenFile()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Config] = "{}", [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        Ask(client, new { openProjects = new[] { Config }, openFiles = new[] { Index } });
        Ask(client, new { closeProjects = new[] { Config } });
        Assert.NotNull(ConfiguredProject(projectSession));
    }
}

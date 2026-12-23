// Ported from TypeScript v7.1.2: tsc/internal/api/session_createprogram_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TsSharp.Api;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.Tests.Projects.GoTest;

namespace TsSharp.Tests.Api;

public sealed class CreateProgramTests
{
    private const string A = "/home/projects/p/a.ts";
    private const string B = "/home/projects/p/b.ts";
    private static readonly object s_noLib = new { noLib = true };

    private static JsonNode Created(JsonNode response) => response["operation"]!["createdPrograms"]!;

    [Fact]
    public void CreateSnapshotIsIndependentOfPriorAPISnapshots()
    {
        const string fileName = "/home/projects/p/src/index.ts";
        using ApiClient client = ApiClient.Standalone(new() { [fileName] = "export const x = 1;" });
        JsonNode first = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { fileName }, compilerOptions = s_noLib } } });
        Assert.Equal(1UL, (ulong)first["snapshot"]!);
        Assert.Single(first["projects"]!.AsArray());
        JsonNode second = client.Call("createSnapshot", new { });
        Assert.Equal(2UL, (ulong)second["snapshot"]!);
        Assert.Empty(second["projects"]!.AsArray());
    }

    [Fact]
    public void CreateSnapshotCreatesPrograms()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [A] = "export const a = 1;", [B] = "export const b = 1;" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode response = client.Call("createSnapshot", new
        {
            createPrograms = new object[]
            {
                new { rootFiles = new[] { A, B }, compilerOptions = new { noLib = true, strict = true } },
                new { rootFiles = new[] { B }, compilerOptions = s_noLib },
            },
        });
        Assert.Equal("""["/dev/null/synthetic/1","/dev/null/synthetic/2"]""", Created(response).ToJsonString());
        JsonArray projects = response["projects"]!.AsArray();
        Assert.Equal(2, projects.Count);
        Assert.All(projects, static project => Assert.False(project!.AsObject().ContainsKey("configFileName")));
        Assert.Equal($"""["{A}","{B}"]""", projects[0]!["parsedCommandLine"]!["fileNames"]!.ToJsonString());
        Assert.True((bool)projects[0]!["parsedCommandLine"]!["options"]!["strict"]!);
        Assert.Equal($"""["{B}"]""", projects[1]!["parsedCommandLine"]!["fileNames"]!.ToJsonString());

        Snapshot snapshot = client.Data(response).Snapshot;
        Assert.Equal(2, snapshot.CreatedPrograms().Count());
        Assert.NotNull(snapshot.ProjectCollection.GetProject(new TsSharp.Projects.ID(response.ProjectID())));
        Assert.NotNull(snapshot.ProjectCollection.GetProject(new TsSharp.Projects.ID(response.ProjectID(1))));
    }

    [Fact]
    public void CreateSnapshotPreservesWindowsRootDriveLetterCase()
    {
        const string fileName = "D:/repo/index.ts";
        using ApiClient client = ApiClient.Standalone(new() { [fileName] = "export const value = 1;" }, "D:/repo");
        JsonNode response = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { new { uri = "file:///D%3A/repo/index.ts" } }, compilerOptions = s_noLib } } });
        Assert.Equal(fileName, client.Program(response).GetSourceFile((RootedFilePath)fileName)!.FileName().AsString());
    }

    [Fact]
    public void SnapshotOperationResponseOmitsUnrequestedFields()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Assert.Equal("{}", client.Call("createSnapshot", new { })["operation"]!.ToJsonString());
        Assert.Equal(
            """{"createdPrograms":[],"openedFiles":[]}""",
            client.Call("createSnapshot", """{"createPrograms":[],"reconfigurePrograms":[],"openFiles":[]}""")["operation"]!.ToJsonString());
    }

    [Fact]
    public void UpdateSnapshotReconfiguresSyntheticProgram()
    {
        using ApiClient client = ApiClient.Standalone(new() { [A] = "export const a = 1;", [B] = "export const b = 2;" });
        JsonNode created = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { A }, compilerOptions = s_noLib } } });
        string id = (string)Created(created)[0]!;
        JsonNode reconfigured = client.Call("updateSnapshot", new
        {
            snapshot = (ulong)created["snapshot"]!,
            changes = new { reconfigurePrograms = new[] { new { id, rootFiles = new[] { B }, compilerOptions = new { noLib = true, strict = true } } } },
        });
        Assert.Equal(id, reconfigured.ProjectID());
        JsonNode commandLine = reconfigured["projects"]![0]!["parsedCommandLine"]!;
        Assert.Equal($"""["{B}"]""", commandLine["fileNames"]!.ToJsonString());
        Assert.True((bool)commandLine["options"]!["strict"]!);
    }

    [Theory]
    [InlineData("reconfigurePrograms[0] must not be null", """{"reconfigurePrograms":[null]}""")]
    [InlineData("invalid synthetic project ID: /tsconfig.json", """{"reconfigurePrograms":[{"id":"/tsconfig.json","rootFiles":[],"compilerOptions":{}}]}""")]
    [InlineData("reconfigured more than once", """{"reconfigurePrograms":[{"id":"/dev/null/synthetic/1","rootFiles":[],"compilerOptions":{}},{"id":"/dev/null/synthetic/1","rootFiles":[],"compilerOptions":{}}]}""")]
    [InlineData("cannot be reconfigured and removed", """{"reconfigurePrograms":[{"id":"/dev/null/synthetic/1","rootFiles":[],"compilerOptions":{}}],"removePrograms":["/dev/null/synthetic/1"]}""")]
    [InlineData("not found for reconfiguration", """{"createPrograms":[{"rootFiles":[],"compilerOptions":{}}],"reconfigurePrograms":[{"id":"/dev/null/synthetic/1","rootFiles":[],"compilerOptions":{}}]}""")]
    [InlineData("createPrograms[0] must not be null", """{"createPrograms":[null]}""")]
    [InlineData("synthetic program not found for removal: /dev/null/synthetic/1", """{"removePrograms":["/dev/null/synthetic/1"]}""")]
    public void SyntheticProgramValidation(string expected, string changes)
    {
        using ApiClient client = ApiClient.Standalone([]);
        Assert.Contains(expected, client.Fail("createSnapshot", changes));
    }

    [Fact]
    public void UpdateSnapshotEnsuresSyntheticProgram()
    {
        using ApiClient client = ApiClient.Standalone(new() { [A] = "export const value = 1;" }, out SessionUtils utils);
        JsonNode created = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { A }, compilerOptions = s_noLib } } });
        Assert.False((bool)created["projects"]![0]!["dirty"]!);
        Assert.Null(utils.FS().WriteFile((RootedFilePath)A, "export const value = 2;"));
        JsonNode dirty = client.Call("updateSnapshot", new { snapshot = (ulong)created["snapshot"]!, changes = new { fileNotifications = new { changed = new[] { A } } } });
        Assert.True((bool)dirty["projects"]![0]!["dirty"]!);
        JsonNode ensured = client.Call("updateSnapshot", new { snapshot = (ulong)dirty["snapshot"]!, changes = new { ensurePrograms = new[] { created.ProjectID() } } });
        Assert.False((bool)ensured["projects"]![0]!["dirty"]!);
    }

    [Fact]
    public void CreateProgramReportsNonCompositeProjectReference()
    {
        const string root = "/home/projects/p/src/index.ts", referenced = "/home/projects/p/lib/tsconfig.json";
        using ApiClient client = ApiClient.Standalone(new()
        {
            [root] = "export const x = 1;",
            [referenced] = """{ "compilerOptions": { "strict": true } }""",
            ["/home/projects/p/lib/a.ts"] = "export const a = 1;",
        });
        JsonNode response = client.Call("createSnapshot", new
        {
            createPrograms = new[] { new { rootFiles = new[] { root }, compilerOptions = s_noLib, options = new { projectReferences = new[] { new { path = referenced, originalPath = "../lib" } } } } },
        });
        JsonNode diagnostics = client.Call("getProgramDiagnostics", ApiClient.In(response));
        Assert.Equal([6306], diagnostics.AsArray().Select(static diagnostic => (int)diagnostic!["code"]!));
    }

    /// <summary>The options of a response are parameters of another request.</summary>
    [Fact]
    public void CreateSnapshotResolvesPathsRelativeToParsedConfigDirectory()
    {
        const string main = "/project/main.ts", lib = "/project/types/lib.d.ts";
        using ApiClient client = ApiClient.Standalone(new()
        {
            [main] = "import { x } from \"lib\"; export const y: number = x;",
            [lib] = "export declare const x: number;",
        }, "/somewhere-else");
        JsonNode parsed = client.Call("parseJsonConfigFileContent", """
            {
                "json": {
                    "compilerOptions": {
                        "module": "esnext",
                        "moduleResolution": "bundler",
                        "noLib": true,
                        "types": [],
                        "paths": { "lib": ["./types/lib.d.ts"] }
                    }
                },
                "configDirectory": "/project"
            }
            """);
        JsonNode response = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { main }, compilerOptions = parsed["options"] } } });
        Assert.NotNull(client.Program(response).GetSourceFile((RootedFilePath)lib));
    }
}

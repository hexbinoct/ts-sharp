// Ported from TypeScript v7.1.2: tsc/internal/api/session_completion_test.go, session_program_test.go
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
using TsSharp.LanguageServices.AutoImport;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.TsPath;
using Xunit;
using Program = TsSharp.Compiling.Program;
using static TsSharp.Tests.Projects.GoTest;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;
using SessionOptions = TsSharp.Projects.SessionOptions;

namespace TsSharp.Tests.Api;

public sealed class CompletionTests
{
    private const string Config = "/home/projects/p/tsconfig.json";
    private const string Index = "/home/projects/p/src/index.ts";
    private const string ArrayMembers = "declare const people: string[];\npeople.";
    private const string EsNext = """{ "compilerOptions": { "module": "esnext", "target": "esnext" } }""";

    private static Dictionary<string, object> AutoImportFiles => new()
    {
        [Config] = EsNext,
        ["/home/projects/p/src/export.ts"] = "export const someValue = 1;",
        [Index] = "someV",
    };

    /// <summary>What there is at the end of the file, in its default project.</summary>
    private static JsonNode? Complete(ApiClient client, JsonNode snapshot, string fileName, int position, bool includeSymbol) =>
        client.Call("getCompletionsAtPosition", CompletionParams(client, snapshot, fileName, position, includeSymbol));

    private static object CompletionParams(ApiClient client, JsonNode snapshot, string fileName, int position, bool includeSymbol)
    {
        JsonNode project = client.Call("getDefaultProjectForFile", new { snapshot = (ulong)snapshot["snapshot"]!, file = fileName });
        return new { snapshot = (ulong)snapshot["snapshot"]!, project = (ulong)project["handle"]!, file = fileName, position, includeSymbol };
    }

    private static string[] Names(JsonNode? completions) => [.. completions!["entries"]!.AsArray().Select(static entry => (string)entry!["name"]!)];

    /// <summary>The symbols of completions are for the checker of the API, which is asked about them afterwards.</summary>
    [Fact]
    public void CompletionSymbolTypeIsResolvable()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Config] = """{ "compilerOptions": { "strict": true } }""", [Index] = ArrayMembers });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode snapshot = client.Call("createSnapshot", new { openFiles = new[] { Index } });
        JsonNode completions = Complete(client, snapshot, Index, ArrayMembers.Length, includeSymbol: true)!;
        var resolved = new List<string>();
        foreach (JsonNode? entry in completions["entries"]!.AsArray())
        {
            if (entry!["symbol"] is { } symbol)
            {
                Assert.NotNull(client.Call("getTypeOfSymbol", ApiClient.In(snapshot, 0, new { symbol = symbol["reference"] ?? symbol })));
                resolved.Add((string)entry["name"]!);
            }
        }
        Assert.Contains("push", resolved);
    }

    [Fact]
    public void CompletionOnInferredProject()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Index] = ArrayMembers });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode snapshot = client.Call("createSnapshot", new { openFiles = new[] { Index } });
        Assert.Contains("push", Names(Complete(client, snapshot, Index, ArrayMembers.Length, includeSymbol: false)));
    }

    [Fact]
    public void CompletionRetriesWithAutoImports()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(AutoImportFiles);
        using var close = defer(projectSession.Close);
        projectSession.Configure(new UserPreferences { CompletionPreferences = new() { IncludeCompletionsForModuleExports = Tristate.TSTrue, IncludeCompletionsForImportStatements = Tristate.TSTrue } });
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode snapshot = client.Call("createSnapshot", new { openFiles = new[] { Index } });
        Assert.Contains("someValue", Names(Complete(client, snapshot, Index, 5, includeSymbol: false)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void CompletionWithSymbolsUsesPreferencesAndPreparedAutoImportsOfSnapshot(bool wantsAutoImports, bool isPrepared)
    {
        var (projectSession, _) = ProjectTestUtil.Setup(AutoImportFiles);
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode snapshot = client.Call("createSnapshot", new
        {
            openFiles = new[] { Index },
            prepareAutoImports = isPrepared ? Index : null,
            userPreferences = new { includeCompletionsForModuleExports = wantsAutoImports },
        });
        if (wantsAutoImports && !isPrepared)
        {
            Assert.Contains("snapshot is not prepared for auto-imports", client.Fail("getCompletionsAtPosition", CompletionParams(client, snapshot, Index, 5, includeSymbol: true)));
            return;
        }
        Assert.Equal(wantsAutoImports, Names(Complete(client, snapshot, Index, 5, includeSymbol: true)).Contains("someValue"));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("snapshot filesystem")]
    public void SnapshotCreatesProgramsAndPreparesAutoImportsInOneClone(string operation)
    {
        const string fileName = "/home/projects/p/index.ts";
        var (projectSession, _) = ProjectTestUtil.Setup(new()
        {
            [Config] = "{}",
            [fileName] = "someV",
            ["/home/projects/p/export.ts"] = "export const someValue = 1;",
            ["/home/projects/synthetic.ts"] = "export const x = 1;",
        });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        ulong before = operation == "create" ? 0 : (ulong)client.Call("createSnapshot", new { })["snapshot"]!;
        var changes = new
        {
            openProjects = new[] { Config },
            prepareAutoImports = fileName,
            createPrograms = new[] { new { rootFiles = new[] { "/home/projects/synthetic.ts" }, compilerOptions = new { noLib = true } } },
            fileSystem = operation == "snapshot filesystem" ? new { kind = "snapshot", snapshot = before } : null,
        };
        JsonNode response = operation == "create" ? client.Call("createSnapshot", changes) : client.Call("updateSnapshot", new { snapshot = before, changes });
        Assert.Equal(before + 1, (ulong)response["snapshot"]!);
        Assert.Single(response["operation"]!["createdPrograms"]!.AsArray());
        Snapshot snapshot = client.Data(response).Snapshot;
        Project project = snapshot.GetDefaultProject((DocumentUri)("file://" + fileName))!;
        Assert.True(snapshot.AutoImportRegistry()!.IsPreparedForImportingFile((RootedFilePath)fileName, project.ID(), snapshot.UserPreferences()));
    }

    [Fact]
    public void SnapshotFileSystemRejectsUnpreparedAutoImports()
    {
        var (projectSession, _) = ProjectTestUtil.Setup([]);
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        ulong snapshot = (ulong)client.Call("createSnapshot", new { })["snapshot"]!;
        Assert.Contains("could not prepare auto-imports", client.Fail("updateSnapshot", new
        {
            snapshot,
            changes = new { prepareAutoImports = "/missing.ts", fileSystem = new { kind = "snapshot", snapshot } },
        }));
        Assert.Equal(1, client.Session.GetSnapshot(snapshot).RefCount);
        Assert.Contains("not found", client.Fail("release", new { snapshot = snapshot + 1 }));
    }

    private static Dictionary<string, object> DependencyFiles(string directory, string index) => new()
    {
        [directory + "/tsconfig.json"] = "{}",
        [directory + "/index.ts"] = index,
        [directory + "/package.json"] = """{"dependencies":{"my-pkg":"1.0.0"}}""",
        [directory + "/node_modules/my-pkg/package.json"] = """{"name":"my-pkg","version":"1.0.0","types":"index.d.ts"}""",
        [directory + "/node_modules/my-pkg/index.d.ts"] = "export declare const packageValue: number;",
    };

    [Fact]
    public void PreparedIndependentSnapshotPreservesLSPOverlays()
    {
        const string fileName = "/home/projects/p/index.ts";
        var (projectSession, _) = ProjectTestUtil.Setup(DependencyFiles("/home/projects/p", "diskOnly"));
        using var close = defer(projectSession.Close);
        projectSession.DidOpenFile(Context.Background, (DocumentUri)("file://" + fileName), 1, "packageV", LanguageKind.TypeScript);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode current = client.Call("getCurrentLanguageServerSnapshot", new { });
        JsonNode prepared = client.Call("updateSnapshot", new { snapshot = (ulong)current["snapshot"]!, changes = new { prepareAutoImports = fileName } });
        Snapshot snapshot = client.Data(prepared).Snapshot;
        Assert.Equal(("packageV", true), snapshot.ReadFile((RootedFilePath)fileName));
        Assert.Equal("packageV", snapshot.GetDefaultProject((DocumentUri)("file://" + fileName))!.GetProgram()!.GetSourceFile((RootedFilePath)fileName)!.Text());
        Assert.Contains("packageValue", Names(Complete(client, prepared, fileName, 8, includeSymbol: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FreshSnapshotIncludesDependencyAutoImports(bool isPrepared)
    {
        const string directory = "/home/projects/MixedCase", fileName = directory + "/index.ts";
        var (projectSession, _) = ProjectTestUtil.Setup(DependencyFiles(directory, "packageV"));
        using var close = defer(projectSession.Close);
        projectSession.DidOpenFile(Context.Background, (DocumentUri)("file://" + fileName), 1, "editorOnly", LanguageKind.TypeScript);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode response = client.Call("createSnapshot", new { openProjects = new[] { directory + "/tsconfig.json" }, prepareAutoImports = isPrepared ? fileName : null });
        Assert.Equal(("packageV", true), client.Data(response).Snapshot.ReadFile((RootedFilePath)fileName));
        Assert.Contains("packageValue", Names(Complete(client, response, fileName, 8, includeSymbol: isPrepared)));
    }

    /// <summary>
    /// The completion holds the only checker of the API, and to rank the imports the types are asked for because of the
    /// import that there is.
    /// </summary>
    [Fact]
    public void CompletionWithSymbolsAndExistingImportDoesNotDeadlock() => wait(go(() =>
    {
        const string content = "import { otherValue } from \"./export\";\nsomeV";
        var (projectSession, _) = ProjectTestUtil.Setup(new()
        {
            [Config] = EsNext,
            ["/home/projects/p/src/export.ts"] = "export const otherValue = 0; export const someValue = 1;",
            [Index] = content,
        });
        using var close = defer(projectSession.Close);
        projectSession.Configure(new UserPreferences { CompletionPreferences = new() { IncludeCompletionsForModuleExports = Tristate.TSTrue, IncludeCompletionsForImportStatements = Tristate.TSTrue } });
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode snapshot = client.Call("createSnapshot", new { openFiles = new[] { Index }, prepareAutoImports = Index });
        Assert.Contains("someValue", Names(Complete(client, snapshot, Index, content.Length, includeSymbol: true)));
    }));

    // ---- session_program_test.go -------------------------------------------------------------------------------------

    [Fact]
    public void ProgramSourceFileIncludesSupplementalFile()
    {
        const string main = "/home/project/main.ts", supplemental = "/home/project/app.box.0.ts";
        var (init, _) = ProjectTestUtil.GetSessionInitOptions(new()
        {
            ["/home/project/tsconfig.json"] = """{"compilerOptions":{"noLib":true},"files":["app.box","main.ts","missing.ts"],"contentMappers":[{"package":"mapper","extensions":[".box"]}]}""",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.SupplementalMapper),
            ["/home/project/app.box"] = "declare const supplementalValue: number;",
            [main] = "const value: number = supplementalValue;",
        }, new SessionOptions { CurrentDirectory = (RootedDirectoryPath)"/home/project", RunExternalCode = true }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var projectSession = new TsSharp.Projects.Session(init);
        using var close = defer(projectSession.Close);
        projectSession.DidOpenFile(Context.Background, (DocumentUri)("file://" + main), 1, "const value: number = supplementalValue;", LanguageKind.TypeScript);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode response = client.Call("getCurrentLanguageServerSnapshot", new { });
        Assert.Null(client.Data(response).Snapshot.GetFile((RootedFilePath)supplemental));
        Assert.NotNull(client.Call("getSourceFile", ApiClient.In(response, 0, new { file = supplemental })));
    }

    [Fact]
    public void ProgramStatisticsUseAPIChecker()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [Index] = "export const value = 1;" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode response = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { Index }, compilerOptions = new { noLib = true } } } });
        Program program = client.Program(response);
        TsSharp.Ast.SourceFile file = program.GetSourceFile((RootedFilePath)Index)!;
        (TsSharp.Checking.Checker checker, Action done) = program.GetTypeChecker(CoreUtil.WithCheckerLifetime(Context.Background, CheckerLifetime.API));
        checker.GetTypeAtLocation(file.Statements.Nodes[0]);
        done();
        JsonNode actual = client.Call("getProgramStatistics", ApiClient.In(response));
        Assert.Equal(
            (file.NodeCount, file.IdentifierCount, file.SymbolCount + (int)checker.SymbolCount, (int)checker.TypeCount, (int)checker.TotalInstantiationCount),
            ((int)actual["nodeCount"]!, (int)actual["identifierCount"]!, (int)actual["symbolCount"]!, (int)actual["typeCount"]!, (int)actual["instantiationCount"]!));
        Assert.Equal((int)checker.GetRelationCacheSizes().Assignable, (int)actual["relationCacheSizes"]!["assignable"]!);
        Assert.Contains("not found", client.Fail("getProgramStatistics", new { snapshot = (ulong)response["snapshot"]!, project = 999999 }));
    }
}

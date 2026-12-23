// Ported from TypeScript v7.1.2: tsc/internal/api/session_requestfilesystem_test.go, session_snapshot_filesystem_test.go,
// session_snapshot_filesystem_changes_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Api;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using Program = TsSharp.Compiling.Program;
using static TsSharp.Tests.Projects.GoTest;

namespace TsSharp.Tests.Api;

public sealed class SnapshotFileSystemTests
{
    private const string Config = "/tsconfig.json";
    private const string IndexOnly = """{ "compilerOptions": { "noLib": true }, "files": ["index.ts"] }""";

    /// <summary>A language server with a client of the API.</summary>
    private sealed class Host : IDisposable
    {
        public readonly TsSharp.Projects.Session Project;
        public readonly ApiClient Client;

        public Host(Dictionary<string, object>? files = null)
        {
            (Project, _) = ProjectTestUtil.Setup(files ?? []);
            Client = ApiClient.Of(Project);
        }

        public void Dispose()
        {
            Client.Dispose();
            Project.Close();
        }

        public Snap Create(object? changes = null) => Of(Client.Call("createSnapshot", changes ?? new { }));

        public Snap Update(Snap snapshot, object? changes = null) => Of(Client.Call("updateSnapshot", new { snapshot = snapshot.Handle, changes = changes ?? new { } }));

        public Snap Current(object? changes = null) => Of(Client.Call("getCurrentLanguageServerSnapshot", new { changes = changes ?? new { } }));

        /// <summary>The snapshot of the language server, and with a file system and all programs on top.</summary>
        public Snap CurrentWith(object? fileSystem, params string[] openProjects) =>
            Update(Current(new { openProjects }), new { openProjects, ensurePrograms = true, fileSystem });

        public void Release(Snap snapshot) => Client.Call("release", new { snapshot = snapshot.Handle });

        public void Open(string fileName, string text) => Project.DidOpenFile(Context.Background, Uri(fileName), 1, text, LanguageKind.TypeScript);

        public void Edit(string fileName, string text) => Project.DidChangeFile(Uri(fileName), 2, [new TextDocumentContentChangePartialOrWholeDocument
        {
            WholeDocument = new TextDocumentContentChangeWholeDocument { Text = text },
        }]);

        private Snap Of(JsonNode response) => new(response, Client.Data(response));
    }

    private sealed record Snap(JsonNode Response, SnapshotData Data)
    {
        public ulong Handle => Data.Handle;
        public Snapshot Snapshot => Data.Snapshot;
        public Project? Project(string config = Config) => Snapshot.ProjectCollection.GetProject(new TsSharp.Projects.ID(config));
        public Program Program(string config = Config) => Project(config)!.GetProgram()!;
        public SourceFile? SourceFile(string fileName, string config = Config) => Program(config).GetSourceFile((RootedFilePath)fileName);
        /// <summary>Null if there is no such file.</summary>
        public string? Read(string fileName) => Snapshot.ReadFile((RootedFilePath)fileName) is (var text, true) ? text : null;
        public object? File(string fileName) => Snapshot.GetFile((RootedFilePath)fileName);
        public TsSharp.Projects.Project? DefaultProject(string fileName) => Snapshot.GetDefaultProject(Uri(fileName));
        public bool IsFull => RequestFS.IsFull(Data.FileSystem!);
    }

    private static DocumentUri Uri(string fileName) => (DocumentUri)("file://" + fileName);

    private static object FileSystem(
        string kind, Dictionary<string, string>? files = null, string[]? removedPaths = null, object? symlinks = null, object? directories = null, Snap? snapshot = null, object? fileSystem = null)
    {
        var result = new Dictionary<string, object> { ["kind"] = kind };
        if (kind != "snapshot" || files is not null) result["files"] = files ?? [];
        if (removedPaths is not null) result["removedPaths"] = removedPaths;
        if (symlinks is not null) result["symlinks"] = symlinks;
        if (directories is not null) result["directories"] = directories;
        if (snapshot is not null) result["snapshot"] = snapshot.Handle;
        if (fileSystem is not null) result["fileSystem"] = fileSystem;
        return result;
    }

    private static object Layer(string fileName, string text) => FileSystem("layer", new() { [fileName] = text });

    private static object Of(Snap snapshot, object? fileSystem = null) => FileSystem("snapshot", snapshot: snapshot, fileSystem: fileSystem);

    private static Dictionary<string, object> Link(string from, string target, bool host = false) => new() { [from] = new { target, host } };

    private static object NewProgram(string file) => new { rootFiles = new[] { file }, compilerOptions = new { noLib = true } };

    // ---- session_requestfilesystem_test.go ---------------------------------------------------------------------------

    [Fact]
    public void EditorChangeInvalidatesRequestSymlinkAlias()
    {
        using var host = new Host(new() { [Config] = """{ "compilerOptions": { "noLib": true }, "files": ["alias.ts"] }""" });
        host.Open("/target.ts", "old");
        object fileSystem = FileSystem("layer", symlinks: Link("/alias.ts", "/target.ts"));
        Assert.Equal("old", host.CurrentWith(fileSystem, Config).SourceFile("/alias.ts")!.Text());
        host.Edit("/target.ts", "new");
        Assert.Equal("new", host.CurrentWith(fileSystem, Config).SourceFile("/alias.ts")!.Text());
    }

    [Fact]
    public void LargeRequestLayerUpdateRetainsChanges()
    {
        var before = new Dictionary<string, string>();
        var after = new Dictionary<string, string> { ["/index.ts"] = "new" };
        for (int i = 0; i < 1000; i++)
        {
            before[$"/unused/file{i}.ts"] = "old";
            after[$"/unused/file{i}.ts"] = "new";
        }
        using var host = new Host(new() { [Config] = IndexOnly });
        host.Open("/index.ts", "old");
        Snap first = host.CurrentWith(FileSystem("layer", before), Config);
        Snap updated = host.Update(first, new { ensurePrograms = true, fileSystem = FileSystem("layer", after) });
        Assert.Equal("new", updated.Read("/index.ts"));
        Assert.Equal("new", updated.SourceFile("/index.ts")!.Text());
    }

    [Fact]
    public void AutoImportCloneRetainsRequestFileSystem()
    {
        using var host = new Host();
        Snap snapshot = host.CurrentWith(FileSystem("full", new() { ["/index.ts"] = "request" }));
        Snapshot clone = host.Project.CloneSnapshotWithAutoImports(Context.Background, snapshot.Snapshot, Uri("/index.ts"), null);
        Assert.Equal(("request", true), clone.ReadFile((RootedFilePath)"/index.ts"));
        clone.Deref();
    }

    [Fact]
    public void UnmaskedOverlayContinuesUpdating()
    {
        using var host = new Host(new() { [Config] = IndexOnly, ["/index.ts"] = "host" });
        host.Open("/index.ts", "overlay1");
        Assert.Equal("request", host.CurrentWith(Layer("/index.ts", "request"), Config).SourceFile("/index.ts")!.Text());
        Assert.Equal("overlay1", host.CurrentWith(null, Config).SourceFile("/index.ts")!.Text());
        host.Edit("/index.ts", "overlay2");
        Assert.Equal("overlay2", host.CurrentWith(null, Config).SourceFile("/index.ts")!.Text());
    }

    [Theory]
    [InlineData("full")]
    [InlineData("layer")]
    public void RequestHostMountReadsEditorOverlays(string kind)
    {
        using var host = new Host(new() { ["/host/index.ts"] = "host" });
        host.Open("/host/index.ts", "overlay");
        host.Open("/host/new.ts", "new overlay");
        Snap snapshot = host.CurrentWith(FileSystem(
            kind, new() { ["/host/index.ts"] = "request", ["/host/new.ts"] = "request" }, symlinks: Link("/mounted", "/host", host: true)));
        Assert.Equal("overlay", snapshot.Read("/mounted/index.ts"));
        Assert.Equal("new overlay", snapshot.Read("/mounted/new.ts"));
    }

    [Fact]
    public void CreateSnapshotUsesFullFileSystem()
    {
        using var host = new Host(new() { ["/host.ts"] = "host" });
        Snap first = host.Create(new
        {
            openProjects = new[] { Config },
            fileSystem = FileSystem("full", new()
            {
                [Config] = """{ "compilerOptions": { "noLib": true }, "files": ["src/index.ts"] }""",
                ["/src/index.ts"] = "export const value = \"memory\";",
                ["/src/other.ts"] = "export const other = true;",
            }),
        });
        Assert.Equal(Config, (string)Assert.Single(first.Response["projects"]!.AsArray())!["configFileName"]!);
        Assert.Equal("export const value = \"memory\";", first.Read("/src/index.ts"));
        Assert.Null(first.Read("/host.ts"));

        // Nothing has changed, so neither has the program.
        Snap unchanged = host.Update(first);
        Assert.Same(first.Program(), unchanged.Program());

        // Another file system replaces what the snapshot knows about files, though no change is announced.
        Snap replaced = host.Update(unchanged, new
        {
            ensurePrograms = true,
            fileSystem = FileSystem("full", new()
            {
                [Config] = """{ "compilerOptions": { "noLib": true }, "files": ["src/index.ts", "src/other.ts"] }""",
                ["/src/index.ts"] = "export const value = \"updated\";",
                ["/src/other.ts"] = "export const other = true;",
            }),
        });
        Assert.Equal("export const value = \"updated\";", replaced.Read("/src/index.ts"));

        // A layer has the one of the snapshot below.
        Snap temporary = host.Update(replaced, new { fileSystem = Layer("/src/index.ts", "export const value = \"temporary\";") });
        Assert.Equal("export const value = \"temporary\";", temporary.Read("/src/index.ts"));
        Assert.Equal("export const other = true;", temporary.Read("/src/other.ts"));
    }

    /// <summary>A file of a request, or its removal, counts more than what an editor has.</summary>
    [Fact]
    public void RequestOverridesOpenOverlay()
    {
        foreach (bool isOnDisk in new[] { true, false })
        {
            using var host = new Host(isOnDisk ? new() { ["/index.ts"] = "host" } : []);
            host.Open("/index.ts", "overlay");
            Assert.Equal("request", host.Create(new { fileSystem = Layer("/index.ts", "request") }).Read("/index.ts"));
            Snap removed = host.Create(new { fileSystem = FileSystem("layer", removedPaths: ["/index.ts"]) });
            Assert.Null(removed.Read("/index.ts"));
            Assert.Null(removed.DefaultProject("/index.ts"));
        }
    }

    [Fact]
    public void UpdateSnapshotRequestFileMasksHostlessOpenOverlayDirectory()
    {
        using var host = new Host();
        host.Open("/src/index.ts", "overlay");
        Snap snapshot = host.Create(new { fileSystem = Layer("/src", "request") });
        Assert.Equal("request", snapshot.Read("/src"));
        Assert.Null(snapshot.Read("/src/index.ts"));
        Assert.Null(snapshot.DefaultProject("/src/index.ts"));
    }

    [Fact]
    public void UpdateSnapshotRequestMaskUpdatesOpenConfiguredProjects()
    {
        using var host = new Host(new() { [Config] = IndexOnly, ["/index.ts"] = "host" });
        host.Open("/index.ts", "overlay");
        var openProject = new { openProjects = new[] { Config } };
        Snap first = host.Current(openProject);
        Assert.True(IsOpen(first));
        Assert.False(IsOpen(host.Update(first, new { fileSystem = Layer("/index.ts", "request") })));
        Assert.True(IsOpen(host.Current(openProject)));

        static bool IsOpen(Snap snapshot) => snapshot.Snapshot.ProjectCollection.GetOpenConfiguredProjects().Any(static project => project.ToString() == Config);
    }

    [Fact]
    public void UpdateSnapshotConfigChangeSkipsMaskedOpenOverlay()
    {
        using var host = new Host(new() { ["/index.ts"] = "host" });
        host.Open("/index.ts", "overlay");
        Snap updated = host.Update(host.Create(), new { fileSystem = FileSystem("layer", new() { [Config] = IndexOnly }, removedPaths: ["/index.ts"]) });
        Assert.Null(updated.Read("/index.ts"));
    }

    [Fact]
    public void CreateProgramRetainsFullFileSystem()
    {
        using var host = new Host();
        Snap first = host.Create(new
        {
            openFiles = new[] { "/old.ts" },
            fileSystem = FileSystem("full", new() { ["/old.ts"] = "export const oldValue = 1;", ["/new.ts"] = "export const newValue = 2;" }),
        });
        Assert.Single(first.Response["projects"]!.AsArray());
        Snap created = host.Update(first, new { createPrograms = new[] { NewProgram("/new.ts") } });
        Assert.NotNull(created.SourceFile("/new.ts", (string)created.Response["operation"]!["createdPrograms"]![0]!));
    }

    [Fact]
    public void SnapshotUpdateFullFileSystemIsTotal()
    {
        using var host = new Host(new() { ["/host.ts"] = "host" });
        Snap replaced = host.Update(host.Create(), new { fileSystem = FileSystem("full", new() { ["/memory.ts"] = "memory" }) });
        Assert.Equal("memory", replaced.Read("/memory.ts"));
        Assert.Null(replaced.Read("/host.ts"));
    }

    [Fact]
    public void SnapshotUpdateCarriesHostFileSystemWithoutOverride()
    {
        using var host = new Host(new() { [Config] = IndexOnly, ["/index.ts"] = "export const value = true;" });
        Snap first = host.Create(new { openProjects = new[] { Config } });
        Assert.Same(first.Program(), host.Update(first).Program());
    }

    [Theory]
    [InlineData("update", "host")]
    [InlineData("update", "layer")]
    [InlineData("update", "full")]
    [InlineData("snapshot filesystem", "host")]
    [InlineData("snapshot filesystem", "layer")]
    [InlineData("snapshot filesystem", "full")]
    public void SnapshotFileSystemLayersPreserveIncrementalState(string operation, string baseKind)
    {
        const string a = "/a/tsconfig.json", b = "/b/tsconfig.json";
        var files = new Dictionary<string, string>
        {
            [a] = """{ "compilerOptions": { "noLib": true }, "include": ["**/*.ts"] }""",
            ["/a/index.ts"] = "export const value = 1;",
            ["/a/removed/nested.ts"] = "export const nested = true;",
            ["/a/removed/deep/file.ts"] = "export const deep = true;",
            [b] = IndexOnly,
            ["/b/index.ts"] = "export const unrelated = true;",
        };
        using var host = new Host(files.ToDictionary(static file => file.Key, static file => (object)file.Value));
        Snap Update(Snap snapshot, object layer) =>
            host.Update(snapshot, new { ensurePrograms = true, fileSystem = operation == "update" ? layer : Of(snapshot, layer) });

        string[] openProjects = [a, b];
        Snap first = host.Create(new { openProjects, fileSystem = baseKind == "host" ? null : FileSystem(baseKind, files) });
        Program unrelated = first.Program(b);

        Snap unchanged = Update(first, Layer("/a/index.ts", files["/a/index.ts"]));
        Assert.Same(first.Program(a), unchanged.Program(a));
        OthersAreTheSame(unchanged);

        const string updatedText = "export const value = 2;";
        Snap updated = Update(unchanged, Layer("/a/index.ts", updatedText));
        Assert.NotSame(first.Program(a), updated.Program(a));
        Assert.Equal(ProgramUpdateKind.Cloned, updated.Project(a)!.ProgramUpdateKind);
        Assert.Equal(updatedText, updated.SourceFile("/a/index.ts", a)!.Text());
        OthersAreTheSame(updated);

        Snap removed = Update(updated, FileSystem("layer", removedPaths: ["/a/removed"]));
        foreach (string fileName in new[] { "/a/removed/nested.ts", "/a/removed/deep/file.ts" })
        {
            Assert.Null(removed.SourceFile(fileName, a));
            Assert.Null(removed.File(fileName));
            Assert.NotNull(first.SourceFile(fileName, a));
        }
        OthersAreTheSame(removed);

        // Without a snapshot to start from it is the host again.
        Snap restored = host.Create(new { openProjects });
        Assert.False(restored.Snapshot.HasFileSystemOverride());
        Assert.Equal(files["/a/index.ts"], restored.SourceFile("/a/index.ts", a)!.Text());
        Assert.NotNull(restored.SourceFile("/a/removed/deep/file.ts", a));

        void OthersAreTheSame(Snap snapshot)
        {
            Assert.Same(unrelated, snapshot.Program(b));
            Assert.Same(first.File("/b/index.ts"), snapshot.File("/b/index.ts"));
        }
    }

    [Fact]
    public void SnapshotFileSystemLayerWithoutBaseUpdatesHostState()
    {
        using var host = new Host(new() { [Config] = IndexOnly, ["/index.ts"] = "export const value = 1;" });
        host.Create(new { openProjects = new[] { Config } });
        Snap updated = host.Create(new { openProjects = new[] { Config }, fileSystem = Layer("/index.ts", "export const value = 2;") });
        Assert.Equal("export const value = 2;", updated.SourceFile("/index.ts")!.Text());
        Assert.Equal(ProgramUpdateKind.NewFiles, updated.Project()!.ProgramUpdateKind);
    }

    [Fact]
    public void EmitFromLayerOverFullFileSystemReturnsFileContents()
    {
        using var host = new Host();
        Snap first = host.Create(new
        {
            openProjects = new[] { Config },
            fileSystem = FileSystem("full", new()
            {
                [Config] = """{ "compilerOptions": { "noLib": true, "outDir": "/out" }, "files": ["src/main.ts"] }""",
                ["/src/main.ts"] = "export const value: number = 1;",
            }),
        });
        Snap layered = host.Update(first, new { fileSystem = FileSystem("layer") });
        Assert.Empty(layered.Response["projects"]!.AsArray());
        Emits();
        host.Release(first);
        Emits();

        void Emits()
        {
            JsonNode emitted = host.Client.Call("emit", new { snapshot = layered.Handle, project = first.Response.Project().Value });
            Assert.Equal("""["/out/src/main.js"]""", emitted["emittedFiles"]!.ToJsonString());
            Assert.Equal("export const value = 1;\n", (string)Assert.Single(emitted["emittedFilesContents"]!.AsArray())!);
        }
    }

    [Fact]
    public void ReleaseSnapshotCompactsSoleLayeredFileSystem()
    {
        using var host = new Host(new() { ["/host.ts"] = "host" });
        Snap first = host.Create(new { fileSystem = FileSystem("full", new() { ["/inherited.ts"] = "inherited", ["/changed.ts"] = "old", ["/removed.ts"] = "removed" }) });
        Snap layered = host.Update(first, new { fileSystem = FileSystem("layer", new() { ["/changed.ts"] = "new", ["/added.ts"] = "added" }, removedPaths: ["/removed.ts"]) });
        Assert.Equal(1, first.Data.RefCount);
        host.Release(first);
        Assert.Contains("not found", host.Client.Fail("release", new { snapshot = first.Handle }));
        Assert.Equal(
            ("inherited", "new", "added", null, null),
            (layered.Read("/inherited.ts"), layered.Read("/changed.ts"), layered.Read("/added.ts"), layered.Read("/removed.ts"), layered.Read("/host.ts")));
        Assert.True(layered.IsFull);
    }

    [Fact]
    public void EagerSnapshotReleaseDoesNotRetainFileSystemHistory()
    {
        using var host = new Host();
        Snap current = host.Create(new { fileSystem = FileSystem("full", new() { ["/pkg/index.ts"] = "" }) });
        const string text = "export const x = 1";
        for (int length = 1; length <= text.Length; length++)
        {
            Snap previous = current;
            current = host.Update(previous, new { fileSystem = Layer("/pkg/index.ts", text[..length]) });
            host.Release(previous);
            Assert.Equal(1, current.Data.RefCount);
            Assert.True(current.IsFull);
            Assert.Equal(text[..length], current.Read("/pkg/index.ts"));
        }
    }

    [Fact]
    public void SnapshotReleaseCompactsChainedFileSystems()
    {
        using var host = new Host();
        var snapshots = new List<Snap> { host.Create(new { fileSystem = FileSystem("full", new() { ["/pkg/index.ts"] = "0" }) }) };
        for (int i = 1; i < 4; i++)
        {
            snapshots.Add(host.Update(snapshots[^1], new { fileSystem = Layer("/pkg/index.ts", i.ToString(CultureInfo.InvariantCulture)) }));
        }
        host.Release(snapshots[0]);
        for (int i = 1; i < snapshots.Count; i++)
        {
            Assert.Equal(1, snapshots[i].Data.RefCount);
            Assert.True(snapshots[i].IsFull);
            Assert.Equal(i.ToString(CultureInfo.InvariantCulture), snapshots[i].Read("/pkg/index.ts"));
        }
    }

    [Fact]
    public void TemporarySnapshotRetainsLayeredFileSystemHistory()
    {
        using var host = new Host();
        Snap first = host.Create(new { fileSystem = FileSystem("full", new() { ["/pkg/index.ts"] = "base" }) });
        Snap layered = host.Update(first, new { fileSystem = Layer("/pkg/index.ts", "layered") });
        Snap temporary = host.Update(layered, new { fileSystem = Layer("/pkg/index.ts", "temporary") });
        host.Release(layered);
        host.Release(first);
        Assert.True(temporary.IsFull);
        Assert.Equal("temporary", temporary.Read("/pkg/index.ts"));
    }

    [Fact]
    public void SnapshotReleaseCompactionSupportsConcurrentReaders()
    {
        var files = new Dictionary<string, string>();
        for (int i = 0; i < 1024; i++)
        {
            files[$"/pkg/file{i}.ts"] = i.ToString(CultureInfo.InvariantCulture);
        }
        using var host = new Host();
        Snap first = host.Create(new { fileSystem = FileSystem("full", files) });
        IFS fileSystem = host.Update(first, new { fileSystem = Layer("/pkg/file0.ts", "updated") }).Data.FileSystem!;
        using var started = new ManualResetEventSlim();
        bool isDone = false;
        Task reader = go(() =>
        {
            while (!Volatile.Read(ref isDone))
            {
                Assert.Equal(("updated", true), fileSystem.ReadFile((RootedFilePath)"/pkg/file0.ts"));
                Assert.True(fileSystem.FileExists((RootedFilePath)"/pkg/file1023.ts"));
                started.Set();
            }
        });
        waitUntil(() => started.IsSet);
        host.Release(first);
        Volatile.Write(ref isDone, true);
        wait(reader);
    }

    // ---- session_snapshot_filesystem_test.go -------------------------------------------------------------------------

    /// <summary>What a client added to one snapshot goes on top of another, with what that one has of the editor.</summary>
    [Fact]
    public void SnapshotFileSystemRebasesEntries()
    {
        using var host = new Host(new()
        {
            [Config] = """{ "compilerOptions": { "noLib": true }, "files": ["index.ts", "extra.ts"] }""",
            ["/index.ts"] = "export const value = 1;",
        });
        host.Open("/index.ts", "export const value = 1;");
        Snap original = host.Current(new { openProjects = new[] { Config } });
        Snap extras = host.Update(original, new
        {
            fileSystem = FileSystem("layer", new() { ["/extra.ts"] = "export const extra = true;" }, removedPaths: ["/removed"], symlinks: Link("/alias.ts", "/index.ts")),
        });
        extras = host.Update(extras, new { fileSystem = Layer("/second.ts", "second") });
        host.Edit("/index.ts", "export const value = 2;");
        Snap target = host.Update(host.Current(), new
        {
            fileSystem = FileSystem("layer", new() { ["/extra.ts"] = "target extra", ["/target.ts"] = "target", ["/removed/nested.ts"] = "removed" }),
        });
        Snap rebased = host.Update(target, new { fileSystem = Of(extras), ensurePrograms = true });
        Assert.True(rebased.Handle != extras.Handle && rebased.Handle != target.Handle);
        Assert.Equal("export const extra = true;", rebased.Read("/extra.ts"));
        Assert.Equal("second", rebased.Read("/second.ts"));
        Assert.Equal("target", rebased.Read("/target.ts"));
        Assert.Equal("export const value = 2;", rebased.Read("/index.ts"));
        Assert.Equal("export const value = 2;", rebased.Read("/alias.ts"));
        Assert.Null(rebased.Read("/removed/nested.ts"));
        Assert.Equal("export const extra = true;", rebased.SourceFile("/extra.ts")!.Text());
        Assert.Equal("export const value = 2;", rebased.SourceFile("/index.ts")!.Text());
        Assert.Equal("export const value = 1;", extras.Read("/index.ts"));
        Assert.Equal("target extra", target.Read("/extra.ts"));
    }

    [Theory]
    [InlineData("host", "host")]
    [InlineData("host", "layer")]
    [InlineData("host", "full")]
    [InlineData("layer", "host")]
    [InlineData("layer", "layer")]
    [InlineData("layer", "full")]
    [InlineData("full", "host")]
    [InlineData("full", "layer")]
    [InlineData("full", "full")]
    public void SnapshotFileSystemKinds(string sourceKind, string targetKind)
    {
        using var host = new Host(new() { ["/host.ts"] = "host" });
        Snap source = Create("source", sourceKind), target = Create("target", targetKind);
        Snap rebased = host.Update(target, new { fileSystem = Of(source) });
        Assert.True(rebased.Handle != source.Handle && rebased.Handle != target.Handle);
        host.Release(source);
        host.Release(target);
        Assert.Equal(sourceKind != "host" ? "source" : null, rebased.Read("/source.ts"));
        Assert.Equal(sourceKind != "full" && targetKind != "host" ? "target" : null, rebased.Read("/target.ts"));
        Assert.Equal(sourceKind != "full" && targetKind != "full" ? "host" : null, rebased.Read("/host.ts"));
        Assert.Equal(sourceKind != "host" ? "source" : targetKind != "host" ? "target" : null, rebased.Read("/shared.ts"));

        Snap Create(string name, string kind) =>
            host.Create(new { fileSystem = kind == "host" ? null : FileSystem(kind, new() { [$"/{name}.ts"] = name, ["/shared.ts"] = name }) });
    }

    [Fact]
    public void SnapshotFileSystemRejectsInactiveSnapshots()
    {
        using var host = new Host();
        Snap snapshot = host.Create();
        Fails(snapshot.Handle, 999);
        Fails(999, snapshot.Handle);
        Assert.Equal(1, snapshot.Data.RefCount);
        Snap rebased = host.Update(snapshot, new { fileSystem = Of(snapshot) });
        Assert.NotEqual(snapshot.Handle, rebased.Handle);
        Assert.Equal(1, snapshot.Data.RefCount);
        host.Release(snapshot);
        Fails(rebased.Handle, snapshot.Handle);
        Fails(snapshot.Handle, rebased.Handle);

        void Fails(ulong target, ulong source) =>
            host.Client.Fail("updateSnapshot", new { snapshot = target, changes = new { fileSystem = new { kind = "snapshot", snapshot = source } } });
    }

    [Theory]
    [InlineData("layer")]
    [InlineData("full")]
    public void CreateSnapshotWithSnapshotFileSystem(string kind)
    {
        using var host = new Host(new() { ["/host.ts"] = "host" });
        Snap source = host.Create(new { fileSystem = FileSystem("layer", new() { ["/source.ts"] = "source", ["/shared.ts"] = "source", ["/removed/nested.ts"] = "removed" }) });
        Assert.Equal("source", host.Create(new { fileSystem = Of(source) }).Read("/source.ts"));
        Snap created = host.Create(new
        {
            fileSystem = Of(source, FileSystem(
                kind,
                new() { ["/extra.ts"] = "extra", ["/shared.ts"] = "extra" },
                removedPaths: ["/removed"],
                symlinks: Link("/alias.ts", "/shared.ts"),
                directories: new Dictionary<string, object> { ["/listed"] = new { files = new[] { "entry.ts" }, directories = Array.Empty<string>() } })),
        });
        host.Release(source);
        Assert.Equal(("extra", "extra", "extra"), (created.Read("/extra.ts"), created.Read("/shared.ts"), created.Read("/alias.ts")));
        Assert.Equal(kind == "layer" ? "source" : null, created.Read("/source.ts"));
        Assert.Equal(kind == "layer" ? "host" : null, created.Read("/host.ts"));
        Assert.Null(created.Read("/removed/nested.ts"));
        Assert.True(created.Snapshot.FileSystem().DirectoryExists((RootedDirectoryPath)"/listed"));
    }

    [Fact]
    public void SnapshotFileSystemRejectsInvalidDescriptors()
    {
        using var host = new Host();
        Snap source = host.Create(), released = host.Create();
        host.Release(released);
        foreach (object fileSystem in new[]
        {
            FileSystem("invalid"),
            FileSystem("snapshot"),
            new { kind = "snapshot", snapshot = 999 },
            Of(released),
            FileSystem("layer", snapshot: source),
            FileSystem("full", fileSystem: FileSystem("layer")),
            Of(source, Of(source)),
            Of(source, FileSystem("invalid")),
            FileSystem("snapshot", new() { ["/extra.ts"] = "extra" }, snapshot: source),
        })
        {
            host.Client.Fail("createSnapshot", new { fileSystem });
            host.Client.Fail("updateSnapshot", new { snapshot = source.Handle, changes = new { fileSystem } });
            Assert.Equal(1, source.Data.RefCount);
        }
    }

    // ---- session_snapshot_filesystem_changes_test.go -----------------------------------------------------------------

    [Theory]
    [InlineData("layer")]
    [InlineData("full")]
    public void SnapshotFileSystemRemovesExplicitTombstoneDescendants(string kind)
    {
        using var host = new Host();
        Snap source = host.Create(new { fileSystem = FileSystem("layer", removedPaths: ["/removed"]) });
        Snap target = host.Create(new
        {
            openProjects = new[] { Config },
            fileSystem = FileSystem(kind, new()
            {
                [Config] = """{"compilerOptions":{"noLib":true},"include":["**/*.ts"]}""",
                ["/index.ts"] = "export {};",
                ["/removed/keep.ts"] = "export const keep = true;",
                ["/removed/nested/keep.ts"] = "export const nested = true;",
            }, removedPaths: ["/removed"]),
        });
        Assert.NotNull(target.SourceFile("/removed/keep.ts"));
        Assert.Same(target.Program(), host.Update(target, new { fileSystem = Of(target), ensurePrograms = true }).Program());

        Snap rebased = host.Update(target, new { fileSystem = Of(source), ensurePrograms = true });
        foreach (string fileName in new[] { "/removed/keep.ts", "/removed/nested/keep.ts" })
        {
            Assert.False(rebased.Snapshot.FileSystem().FileExists((RootedFilePath)fileName));
            Assert.Null(rebased.File(fileName));
            Assert.Null(rebased.SourceFile(fileName));
            Assert.NotNull(target.SourceFile(fileName));
        }
    }

    private static Dictionary<string, object> Listing(params string[] files) => new() { ["/"] = new { files, directories = Array.Empty<string>() } };

    [Fact]
    public void SnapshotFullFileSystemRemovesUnlistedFiles()
    {
        const string config = """{"compilerOptions":{"noLib":true},"files":["index.ts","hidden.ts"]}""";
        using var host = new Host();
        Snap source = host.Create(new { fileSystem = FileSystem("full", new() { [Config] = config, ["/index.ts"] = "export {};" }) });
        Snap target = host.Create(new
        {
            openProjects = new[] { Config },
            fileSystem = FileSystem(
                "full", new() { [Config] = config, ["/index.ts"] = "export {};", ["/hidden.ts"] = "export const hidden = true;" }, directories: Listing("index.ts", "tsconfig.json")),
        });
        Assert.NotNull(target.File("/hidden.ts"));
        Snap rebased = host.Update(target, new { fileSystem = Of(source), ensurePrograms = true });
        Assert.False(rebased.Snapshot.FileSystem().FileExists((RootedFilePath)"/hidden.ts"));
        Assert.Null(rebased.File("/hidden.ts"));
        Assert.Null(rebased.SourceFile("/hidden.ts"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SnapshotFileSystemComparesTargetSnapshotContents(bool editor, bool layeredTarget)
    {
        const string oldText = "export const value = 1;", newText = "export const value = 2;";
        using var host = new Host(new() { [Config] = """{"compilerOptions":{"noLib":true},"files":["index.ts"]}""", ["/index.ts"] = oldText });
        string expected = newText;
        if (editor)
        {
            expected = oldText;
            host.Open("/index.ts", newText);
        }
        Snap target = host.Current(new { openProjects = new[] { Config } });
        if (layeredTarget)
        {
            target = host.Update(target, new { fileSystem = FileSystem("layer"), ensurePrograms = true });
        }
        Assert.NotEqual(expected, target.SourceFile("/index.ts")!.Text());
        if (!editor)
        {
            Assert.Null(host.Client.Session.FS().WriteFile((RootedFilePath)"/index.ts", newText));
        }
        Snap source = host.Create(new { fileSystem = Layer("/index.ts", expected) });
        Snap rebased = host.Update(target, new { fileSystem = Of(source), ensurePrograms = true });
        Assert.Equal(expected, rebased.Read("/index.ts"));
        Assert.Equal(expected, rebased.SourceFile("/index.ts")!.Text());
        Assert.Equal(ProgramUpdateKind.Cloned, rebased.Project()!.ProgramUpdateKind);
    }

    [Fact]
    public void SnapshotFileSystemUnchangedListingPreservesIncrementalState()
    {
        using var host = new Host();
        Snap target = host.Create(new
        {
            openProjects = new[] { Config },
            fileSystem = FileSystem("full", new()
            {
                [Config] = """{"compilerOptions":{"noLib":true},"files":["index.ts","hidden.ts"]}""",
                ["/index.ts"] = "export const value = 1;",
                ["/hidden.ts"] = "export const hidden = true;",
            }, directories: Listing("index.ts", "tsconfig.json")),
        });
        Snap source = host.Create(new { fileSystem = FileSystem("layer", new() { ["/index.ts"] = "export const value = 2;" }, directories: Listing("index.ts", "tsconfig.json")) });
        Snap rebased = host.Update(target, new { fileSystem = Of(source), ensurePrograms = true });
        Assert.Equal(ProgramUpdateKind.Cloned, rebased.Project()!.ProgramUpdateKind);
        Assert.Equal("export const value = 2;", rebased.SourceFile("/index.ts")!.Text());
        Assert.Same(target.SourceFile("/hidden.ts"), rebased.SourceFile("/hidden.ts"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SnapshotFileSystemGeneratedFilesAreRelativeToTarget(bool targetHasGeneratedFiles)
    {
        const string other = "/other/tsconfig.json";
        const int count = 200;
        using var host = new Host(new()
        {
            [Config] = """{"compilerOptions":{"noLib":true},"include":["*.ts"]}""",
            ["/index.ts"] = "export const value = 1;",
            [other] = """{"compilerOptions":{"noLib":true},"files":["index.ts"]}""",
            ["/other/index.ts"] = "export {};",
        });
        host.Open("/index.ts", "export const value = 1;");
        Snap first = host.Current(new { openProjects = new[] { Config, other } });
        var generated = new { fileSystem = FileSystem("layer", Enumerable.Range(0, count).ToDictionary(static i => $"/file{i}.ngtypecheck.ts", static _ => "export {};")), ensurePrograms = true };
        Snap source = host.Update(first, generated);
        host.Edit("/index.ts", "export const value = 2;");
        Snap target = host.Current();
        if (targetHasGeneratedFiles)
        {
            target = host.Update(target, generated);
        }
        Snap rebased = host.Update(target, new { fileSystem = Of(source, Layer("/index.ts", "export const value = 3;")), ensurePrograms = true });
        Assert.Equal(targetHasGeneratedFiles ? ProgramUpdateKind.Cloned : ProgramUpdateKind.NewFiles, rebased.Project()!.ProgramUpdateKind);
        Assert.Equal(count + 1, rebased.Program().GetSourceFiles().Count());
        Assert.Equal("export const value = 3;", rebased.SourceFile("/index.ts")!.Text());
        Assert.Same(target.Program(other), rebased.Program(other));
        Assert.Equal("""{"changedProjects":{"/tsconfig.json":{"changedFiles":["/index.ts"]}}}""", rebased.Response["changes"]!.ToJsonString());
    }

    [Fact]
    public void SnapshotFileSystemPreservesFullInvalidation()
    {
        using var host = new Host(new() { ["/index.ts"] = "export const value = 1;" });
        Snap first = host.Create(new { createPrograms = new[] { NewProgram("/index.ts") } });
        Snap target = host.Update(first);
        Assert.Null(host.Client.Session.FS().WriteFile((RootedFilePath)"/index.ts", "export const value = 2;"));
        var fileNotifications = new { invalidateAll = true };
        IsUpdated(host.Update(first, new { fileNotifications, ensurePrograms = true }));
        IsUpdated(host.Update(first, new { fileNotifications, ensurePrograms = true, fileSystem = Of(first) }));
        IsUpdated(host.Update(target, new { fileNotifications, ensurePrograms = true, fileSystem = Of(first) }));

        static void IsUpdated(Snap snapshot) => Assert.Equal("export const value = 2;", snapshot.SourceFile("/index.ts", snapshot.Response.ProjectID())!.Text());
    }

    [Fact]
    public void SnapshotFileSystemRefreshesDependencyAutoImports()
    {
        const string fileName = "/home/project/index.ts", dependency = "/home/project/node_modules/my-pkg/index.d.ts";
        using var host = new Host(new()
        {
            ["/home/project/tsconfig.json"] = """{ "compilerOptions": { "noLib": true } }""",
            [fileName] = "package",
            ["/home/project/package.json"] = """{"dependencies":{"my-pkg":"1.0.0"}}""",
            ["/home/project/node_modules/my-pkg/package.json"] = """{"name":"my-pkg","version":"1.0.0","types":"index.d.ts"}""",
            [dependency] = "export declare const packageOld: number;",
        });
        Snap target = host.Create(new { openProjects = new[] { "/home/project/tsconfig.json" }, prepareAutoImports = fileName });
        Assert.Contains("packageOld", Completions(target));
        Snap source = host.Update(target, new { fileSystem = Layer(dependency, "export declare const packageNew: number;"), prepareAutoImports = fileName });
        Assert.Contains("packageNew", Completions(source));
        string[] rebased = Completions(host.Update(target, new { fileSystem = Of(source), prepareAutoImports = fileName }));
        Assert.Contains("packageNew", rebased);
        Assert.DoesNotContain("packageOld", rebased);

        string[] Completions(Snap snapshot)
        {
            JsonNode completions = host.Client.Call("getCompletionsAtPosition", new
            {
                snapshot = snapshot.Handle,
                project = snapshot.DefaultProject(fileName)!.Handle().Value,
                file = fileName,
                position = 7,
                includeSymbol = true,
            });
            return [.. completions["entries"]!.AsArray().Select(static entry => (string)entry!["name"]!)];
        }
    }

    /// <summary>With the file system of the snapshot that is updated, the outcome is the one of an update without.</summary>
    [Theory]
    [InlineData("host")]
    [InlineData("layer")]
    [InlineData("full")]
    public void SelfSnapshotFileSystemMatchesUpdateProgramState(string baseKind)
    {
        using var host = new Host(new() { ["/index.ts"] = "export const value = 1;", ["/other.ts"] = "export const other = true;" });
        Snap first = host.Create(new
        {
            createPrograms = new[] { NewProgram("/index.ts") },
            fileSystem = baseKind == "host" ? null : FileSystem(
                baseKind,
                new() { ["/index.ts"] = "export const value = 1;", ["/other.ts"] = "export const other = true;", ["/masked/keep.ts"] = "export const keep = true;" },
                removedPaths: ["/masked"],
                symlinks: Link("/alias.ts", "/index.ts"),
                directories: new Dictionary<string, object> { ["/"] = new { files = new[] { "index.ts", "other.ts" }, directories = new[] { "masked" } } }),
        });
        string id = first.Response.ProjectID();
        object updatedIndex = Layer("/index.ts", "export const value = 2;");
        foreach ((object? fileSystem, object changes) in new (object?, object)[]
        {
            (null, new { }),
            (updatedIndex, new { }),
            (updatedIndex, new { ensurePrograms = true }),
            (FileSystem("full", new() { ["/index.ts"] = "export const value = 3;" }), new { ensurePrograms = true }),
            (FileSystem("layer", directories: Listing("index.ts"), symlinks: Link("/alias.ts", "/other.ts")), new { }),
            (null, new { createPrograms = new[] { NewProgram("/other.ts") }, openFiles = new[] { "/index.ts" } }),
            (null, new { reconfigurePrograms = new[] { new { id, rootFiles = new[] { "/other.ts" }, compilerOptions = new { noLib = true, strict = true } } } }),
            (null, new { removePrograms = new[] { id } }),
        })
        {
            Assert.Equal(Update(fileSystem), Update(Of(first, fileSystem)));
            Assert.Equal(1, first.Data.RefCount);

            // The programs that are created have handles of their own.
            string Update(object? fileSystem)
            {
                JsonNode given = JsonNode.Parse(ApiClient.ToJson(changes))!;
                given["fileSystem"] = JsonNode.Parse(ApiClient.ToJson(fileSystem));
                JsonNode response = host.Update(first, given).Response;
                response.AsObject().Remove("snapshot");
                foreach (JsonNode? project in response["projects"]!.AsArray())
                {
                    project!.AsObject().Remove("handle");
                }
                return response.ToJsonString();
            }
        }
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/project/snapshot_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.DiagnosticMessages;
using TsSharp.Vfs.IoVfs;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Localization;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Dirty = TsSharp.Projects.Dirty;
using static TsSharp.Tests.Projects.GoTest;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using Program = TsSharp.Compiling.Program;
using Project = TsSharp.Projects.Project;
using SessionInit = TsSharp.Projects.SessionInit;
using Snapshot = TsSharp.Projects.Snapshot;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Tests.Projects;

public sealed class SnapshotTests
{
    private static Session setup(Dictionary<string, object> files)
    {
        var fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive));
        var session = new Session(new SessionInit
        {
            BackgroundCtx = Context.Background,
            Options = new SessionOptions
            {
                CurrentDirectory = (RootedDirectoryPath)"/",
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                TypingsLocation = (RootedDirectoryPath)"/home/src/Library/Caches/typescript",
                PositionEncoding = PositionEncodingKind.UTF8,
                WatchEnabled = false,
                LoggingEnabled = false,
            },
            FS = fs,
        });
        return session;
    }

    [Fact]
    public void CreatesAndRemovesSyntheticPrograms()
    {
        var session = setup(new Dictionary<string, object>
        {
            ["/a.ts"] = "export const a = 1;",
            ["/b.ts"] = "export const b = 1;",
        });
        using var defer1 = defer(session.Close);

        var ctx = Context.Background;
        var options = new CompilerOptions { NoLib = Tristate.TSTrue };
        var createRequest = new APISnapshotRequest { CreatePrograms = new APICreateProgramRequest[]
        {
            new APICreateProgramRequest
            {
                RootFileNames = new RootedFilePath[] { (RootedFilePath)"/a.ts" },
                CompilerOptions = options,
            },
            new APICreateProgramRequest
            {
                RootFileNames = new RootedFilePath[] { (RootedFilePath)"/b.ts" },
                CompilerOptions = options,
            },
        } };
        var (createdSnapshot, err) = session.CloneSnapshot(
            ctx,
            session.Snapshot(),
            new FileChangeSummary(),
            createRequest);
        Assert.Null(err);
        using var defer2 = defer(createdSnapshot.Deref);
        var createdPrograms = createdSnapshot.CreatedPrograms();
        Assert.Equal(2, createdPrograms.Length);
        var firstProject = createdPrograms[0];
        var secondProject = createdPrograms[1];
        Assert.Equal((PathKey)"", firstProject.configFilePath);
        Assert.Equal((PathKey)"", secondProject.configFilePath);

        var (firstProgramID, ok) = firstProject.ID().Synthetic();
        Assert.True(ok);
        Assert.Equal("/dev/null/synthetic/1", firstProgramID.ToString());
        var removeRequest = new APISnapshotRequest { RemovePrograms = CollectionsUtil.NewSetFromItems(firstProgramID) };
        (var removedSnapshot, err) = session.CloneSnapshot(
            ctx,
            createdSnapshot,
            new FileChangeSummary(),
            removeRequest);
        Assert.Null(err);
        using var defer3 = defer(removedSnapshot.Deref);

        Assert.NotNull(firstProject);
        Assert.NotNull(secondProject);
        Assert.True(firstProject.ID() != secondProject.ID());
        Assert.Equal(new RootedFilePath[] { (RootedFilePath)"/a.ts" }, firstProject.CommandLine.FileNames());
        Assert.Equal(new RootedFilePath[] { (RootedFilePath)"/b.ts" }, secondProject.CommandLine.FileNames());
        Assert.Null(createdSnapshot.ProjectCollection.InferredProject());
        Assert.Equal(2, createdSnapshot.ProjectCollection.SyntheticProjects().Length);
        Assert.Empty(createdSnapshot.ProjectCollection.LanguageServiceProjects());
        Assert.Empty(createdSnapshot.GetLanguageServiceProjectsContainingFile((DocumentUri)"file:///a.ts"));
        Assert.Null(createdSnapshot.ProjectCollection.GetDefaultProject(TsPathUtil.PathKeyFromCanonical("/a.ts")));
        Assert.Same(firstProject, createdSnapshot.ProjectCollection.GetProject(firstProject.ID()));

        (var openedSnapshot, err) = session.CloneSnapshot(
            ctx,
            createdSnapshot,
            new FileChangeSummary(),
            new APISnapshotRequest { OpenFiles = new Dictionary<PathKey, RootedFilePath>
            {
                [TsPathUtil.PathKeyFromCanonical("/a.ts")] = (RootedFilePath)"/a.ts",
            } });
        Assert.Null(err);
        using var defer4 = defer(openedSnapshot.Deref);
        var inferredProject = openedSnapshot.ProjectCollection.InferredProject();
        Assert.NotNull(inferredProject);
        ok = inferredProject.ID().IsInferred();
        Assert.True(ok);
        Assert.Equal((PathKey)"", inferredProject.configFilePath);
        Assert.Single(openedSnapshot.ProjectCollection.LanguageServiceProjects());
        Assert.Single(openedSnapshot.GetLanguageServiceProjectsContainingFile((DocumentUri)"file:///a.ts"));
        Assert.Same(openedSnapshot.ProjectCollection.InferredProject(), openedSnapshot.ProjectCollection.GetDefaultProject(TsPathUtil.PathKeyFromCanonical("/a.ts")));
        Assert.Same(firstProject, openedSnapshot.ProjectCollection.GetProject(firstProject.ID()));

        Assert.Null(removedSnapshot.ProjectCollection.GetProject(firstProject.ID()));
        Assert.Same(secondProject, removedSnapshot.ProjectCollection.GetProject(secondProject.ID()));
        Assert.Single(removedSnapshot.ProjectCollection.SyntheticProjects());
    }

    [Fact]
    public void FailedAPIUpdateIsNotAdopted()
    {
        var session = setup(new Dictionary<string, object>
        {
            ["/a.ts"] = "export const a = 1;",
        });
        using var defer5 = defer(session.Close);

        var baseSnapshot = session.Snapshot();
        var (failedSnapshot, err) = session.CloneSnapshot(
            Context.Background,
            baseSnapshot,
            new FileChangeSummary(),
            new APISnapshotRequest { RemovePrograms = CollectionsUtil.NewSetFromItems(new SyntheticProjectID(1)) });
        using var defer6 = defer(failedSnapshot.Deref);

        Assert.Contains("synthetic program not found for removal", err!.Message);
        Assert.Same(baseSnapshot, session.Snapshot());
        Assert.Throws<InvalidOperationException>(() => session.CloneSnapshot(Context.Background, failedSnapshot, new FileChangeSummary(), null));
    }

    [Fact]
    public void FailedAPIUpdatePreservesFlushedHostChanges()
    {
        var session = setup(new Dictionary<string, object>
        {
            ["/a.ts"] = "export const a = 1;",
        });
        using var defer8 = defer(session.Close);

        var baseSnapshot = session.Snapshot();
        session.pendingFileChangesMu.Enter();
        session.pendingFileChanges = [.. session.pendingFileChanges, new FileChange
        {
            Kind = FileChangeKind.WatchChange,
            URI = (DocumentUri)"file:///a.ts",
        }];
        session.pendingFileChangesMu.Exit();
        var (failedSnapshot, err) = session.APIUpdate(
            Context.Background,
            new FileChangeSummary(),
            new APISnapshotRequest { RemovePrograms = CollectionsUtil.NewSetFromItems(new SyntheticProjectID(1)) });

        Assert.Contains("synthetic program not found for removal", err!.Message);
        Assert.Null(failedSnapshot);
        Assert.NotSame(baseSnapshot, session.Snapshot());
    }

    [Fact]
    public void CompilerHostGetsFrozenWithSnapshotsFSOnlyOnce()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = "{}",
            ["/home/projects/TS/p1/index.ts"] = "console.log('Hello, world!');",
        };
        var session = setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts", 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
        var snapshotBefore = session.Snapshot();

        session.DidChangeFile((DocumentUri)"file:///home/projects/TS/p1/index.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
        {
            new TextDocumentContentChangePartialOrWholeDocument
            {
                Partial = new TextDocumentContentChangePartial
                {
                    Text = "\n",
                    Range = new Range
                    {
                        Start = new Position { Line = 0, Character = 24 },
                        End = new Position { Line = 0, Character = 24 },
                    },
                },
            },
        });
        session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts");
        var snapshotAfter = session.Snapshot();

        // Configured project was updated by a clone
        Assert.Equal(ProgramUpdateKind.Cloned, snapshotAfter.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json").ProgramUpdateKind);
        // Inferred project wasn't updated last snapshot change, so its program update kind is still NewFiles
        Assert.Same(snapshotAfter.ProjectCollection.InferredProject(), snapshotBefore.ProjectCollection.InferredProject());
        Assert.Equal(ProgramUpdateKind.NewFiles, snapshotAfter.ProjectCollection.InferredProject().ProgramUpdateKind);
        // host for inferred project should not change
        Assert.Equal(snapshotBefore.fs, snapshotAfter.ProjectCollection.InferredProject().host.sourceFS.source);
    }

    [Fact]
    public void CachedDiskFilesAreCleanedUp()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = "{}",
            ["/home/projects/TS/p1/index.ts"] = "import { a } from './a'; console.log(a);",
            ["/home/projects/TS/p1/a.ts"] = "export const a = 1;",
            ["/home/projects/TS/p2/tsconfig.json"] = "{}",
            ["/home/projects/TS/p2/index.ts"] = "import { b } from './b'; console.log(b);",
            ["/home/projects/TS/p2/b.ts"] = "export const b = 2;",
        };
        var session = setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts", 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p2/index.ts", 1, (string)files["/home/projects/TS/p2/index.ts"], LanguageKind.TypeScript);
        var snapshotBefore = session.Snapshot();

        // a.ts and b.ts are cached
        Assert.NotNull(snapshotBefore.fs.cacheFiles[(PathKey)"/home/projects/ts/p1/a.ts"]);
        Assert.NotNull(snapshotBefore.fs.cacheFiles[(PathKey)"/home/projects/ts/p2/b.ts"]);

        // Close p1's only open file
        session.DidCloseFile((DocumentUri)"file:///home/projects/TS/p1/index.ts");
        // Next open file is unrelated to p1, triggers p1 closing and file cache cleanup
        session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
        var snapshotAfter = session.Snapshot();

        // a.ts is cleaned up, b.ts is still cached
        Assert.False(snapshotAfter.fs.cacheFiles.ContainsKey((PathKey)"/home/projects/ts/p1/a.ts"));
        Assert.NotNull(snapshotAfter.fs.cacheFiles[(PathKey)"/home/projects/ts/p2/b.ts"]);
    }

    [Fact]
    public void IdleCleanupReleasesUnusedConfiguredProjects()
    {
        var files = new Dictionary<string, object>
        {
            ["/p1/tsconfig.json"] = """{"extends":"./base.json","files":["index.ts"]}""",
            ["/p1/base.json"] = """{"compilerOptions":{"noLib":true}}""",
            ["/p1/index.ts"] = "export const a = 1;",
            ["/p2/tsconfig.json"] = """{"compilerOptions":{"noLib":true},"files":["index.ts"]}""",
            ["/p2/index.ts"] = "export const b = 2;",
        };
        var session = setup(files);
        using var cleanup = defer(session.Close);
        var ctx = Context.Background;
        var uri1 = (DocumentUri)"file:///p1/index.ts";
        var uri2 = (DocumentUri)"file:///p2/index.ts";
        session.DidOpenFile(ctx, uri1, 1, (string)files[(string)uri1.FileName()], LanguageKind.TypeScript);
        session.DidOpenFile(ctx, uri2, 1, (string)files[(string)uri2.FileName()], LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        var snapshot = session.Snapshot();
        var project1 = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/p1/tsconfig.json");
        var project2 = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/p2/tsconfig.json");
        Assert.NotNull(project1);
        Assert.NotNull(project2);
        var file1 = project1.Program.GetSourceFile(uri1.FileName());
        var key1 = ParseCacheKey.ForFile(file1);
        Assert.True(session.parseCache.Has(key1));

        session.DidCloseFile(uri1);
        session.WaitForBackgroundTasks();
        var closedProject1 = session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/p1/tsconfig.json");
        Assert.NotNull(closedProject1);
        Assert.Same(project1.Program, closedProject1.Program);

        // Reopening during the grace period should reuse the program.
        session.DidOpenFile(ctx, uri1, 1, (string)files[(string)uri1.FileName()], LanguageKind.TypeScript);
        var reopenedProject1 = session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/p1/tsconfig.json");
        Assert.NotNull(reopenedProject1);
        Assert.Same(project1.Program, reopenedProject1.Program);
        session.DidCloseFile(uri1);
        session.WaitForBackgroundTasks();

        var retainedSnapshot = session.Snapshot();
        SnapshotHost.RetainSnapshot(retainedSnapshot);
        session.cleanIdleCache();
        session.WaitForBackgroundTasks();
        snapshot = session.Snapshot();
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/p1/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/p1/tsconfig.json"));
        Assert.False(snapshot.fs.cacheFiles.ContainsKey((PathKey)"/p1/index.ts"));
        var retainedProject2 = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/p2/tsconfig.json");
        Assert.NotNull(retainedProject2);
        Assert.Same(project2.Program, retainedProject2.Program);
        Assert.True(session.parseCache.Has(key1), "an in-flight snapshot must keep its source files alive");
        retainedSnapshot.Deref();
        Assert.False(session.parseCache.Has(key1));
        var (_, hasExtendedConfig) = session.extendedConfigCache.entries.Load(TsPathUtil.PathKeyFromCanonical("/p1/base.json"));
        Assert.False(hasExtendedConfig);
        Assert.Equal(1, session.programCounter.Len());

        session.DidCloseFile(uri2);
        session.cleanIdleCache();
        session.WaitForBackgroundTasks();
        Assert.Empty(session.Snapshot().ProjectCollection.Projects());
        Assert.Null(session.Snapshot().ConfigFileRegistry.GetConfig((PathKey)"/p2/tsconfig.json"));
        Assert.Empty(session.Snapshot().fs.cacheFiles);
        Assert.Equal(0, session.programCounter.Len());

        session.DidOpenFile(ctx, uri1, 2, (string)files[(string)uri1.FileName()], LanguageKind.TypeScript);
        Assert.NotNull(session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/p1/tsconfig.json"));
    }

    [Fact]
    public void IdleCleanupRetainsAPIProjectsAndFiles()
    {
        foreach (var openProject in new bool[] { false, true })
        {
            // fmt.Sprintf("openProject=%v", openProject)
            {
                var session = setup(new Dictionary<string, object>
                {
                    ["/p1/tsconfig.json"] = """{"compilerOptions":{"noLib":true},"files":["index.ts"]}""",
                    ["/p1/index.ts"] = "export const a = 1;",
                });
                using var cleanup = defer(session.Close);
                var request = new APISnapshotRequest();
                if (openProject)
                {
                    request = new APISnapshotRequest { OpenProjects = CollectionsUtil.NewSetFromItems((RootedFilePath)"/p1/tsconfig.json") };
                }
                else
                {
                    request = new APISnapshotRequest { OpenFiles = new() { [TsPathUtil.PathKeyFromCanonical("/p1/index.ts")] = (RootedFilePath)"/p1/index.ts" } };
                }
                var (snapshot, err) = session.APIUpdate(Context.Background, new FileChangeSummary(), request);
                Assert.Null(err);
                snapshot.Deref();
                session.WaitForBackgroundTasks();
                var project = session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/p1/tsconfig.json");
                Assert.NotNull(project);
                session.updateSnapshot(Context.Background, session.Snapshot().overlays(), new SnapshotChange
                {
                    Reason = UpdateReason.IdleCleanDiskCache,
                    CleanFileCache = true,
                });
                Assert.Same(project, session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/p1/tsconfig.json"));
            }
        }
    }

    [Fact]
    public void IdleCleanupRetainsReferencedProjects()
    {
        var files = new Dictionary<string, object>
        {
            ["/app/tsconfig.json"] = """{"compilerOptions":{"noLib":true},"files":["index.ts"],"references":[{"path":"../lib"}]}""",
            ["/app/index.ts"] = """import { value } from "../lib"; export { value };""",
            ["/lib/tsconfig.json"] = """{"compilerOptions":{"noLib":true,"composite":true},"files":["index.ts"]}""",
            ["/lib/index.ts"] = "export const value = 1;",
        };
        var session = setup(files);
        using var cleanup = defer(session.Close);
        var ctx = Context.Background;
        var appURI = (DocumentUri)"file:///app/index.ts";
        var libURI = (DocumentUri)"file:///lib/index.ts";
        session.DidOpenFile(ctx, libURI, 1, (string)files[(string)libURI.FileName()], LanguageKind.TypeScript);
        session.DidOpenFile(ctx, appURI, 1, (string)files[(string)appURI.FileName()], LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        var appProject = session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/app/tsconfig.json");
        var libProject = session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/lib/tsconfig.json");
        Assert.NotNull(appProject);
        Assert.NotNull(libProject);
        session.DidCloseFile(libURI);
        session.WaitForBackgroundTasks();
        session.updateSnapshot(ctx, session.Snapshot().overlays(), new SnapshotChange
        {
            Reason = UpdateReason.IdleCleanDiskCache,
            CleanFileCache = true,
        });
        Assert.Same(appProject, session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/app/tsconfig.json"));
        Assert.Same(libProject, session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/lib/tsconfig.json"));
        Assert.NotNull(session.Snapshot().ConfigFileRegistry.GetConfig((PathKey)"/lib/tsconfig.json"));
    }

    [Fact]
    public void GetFileReturnsNilForNonExistentFiles()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = "{}",
            ["/home/projects/TS/p1/index.ts"] = "console.log('Hello, world!');",
        };
        var session = setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts", 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);
        var snapshot = session.Snapshot();

        var handle = snapshot.GetFile((RootedFilePath)"/home/projects/TS/p1/nonexistent.ts");
        Assert.Null(handle);

        // Test that ReadFile returns false for non-existent file
        var (_, ok) = snapshot.ReadFile((RootedFilePath)"/home/projects/TS/p1/nonexistent.ts");
        Assert.False(ok, "ReadFile should return false for non-existent file");
    }

    [Fact]
    public void ProgramChangeLoadsNodeModulesDependencyAndAutoImportsIncludesIt()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/otherproject/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "module": "commonjs"
                }
            }
            """,
            ["/home/projects/otherproject/index.ts"] = "",
            ["/home/projects/node_modules/foo/package.json"] = """
            {
                "types": "index.d.ts",
                "typesVersions": {
                    "*": {
                        "bar/*": ["dist/*"],
                        "exact-match": ["dist/index.d.ts"],
                        "foo/*": ["dist/*"],
                        "*": ["dist/*"]
                    }
                }
            }
            """,
            ["/home/projects/node_modules/foo/nope.d.ts"] = "export const nope = 0;",
            ["/home/projects/node_modules/foo/dist/index.d.ts"] = "export const index = 0;",
            ["/home/projects/node_modules/foo/dist/blah.d.ts"] = "export const blah = 0;",
            ["/home/projects/node_modules/foo/dist/foo/onlyInFooFolder.d.ts"] = "export const foo = 0;",
            ["/home/projects/node_modules/foo/dist/subfolder/one.d.ts"] = "export const one = 0;",
        };
        var session = setup(files);
        using var cleanup = defer(session.Close);
        var ctx = Context.Background;
        var otherIndexURI = (DocumentUri)"file:///home/projects/otherproject/index.ts";

        // Open the file
        session.DidOpenFile(ctx, otherIndexURI, 1, (string)files["/home/projects/otherproject/index.ts"], LanguageKind.TypeScript);

        // Insert import statement:
        // This will trigger both a program rebuild which will include the node_modules files,
        // and an auto-import collection which should find the exports from those files.
        session.DidChangeFile(otherIndexURI, 2, new TextDocumentContentChangePartialOrWholeDocument[]
        {
            new TextDocumentContentChangePartialOrWholeDocument
            {
                Partial = new TextDocumentContentChangePartial
                {
                    Text = """import {} from "foo/foo/subfolder/one";""",
                    Range = new Range
                    {
                        Start = new Position { Line = 0, Character = 0 },
                        End = new Position { Line = 0, Character = 0 },
                    },
                },
            },
        });

        // Now trigger snapshot clone with both program update and auto-imports registry building.
        session.GetCurrentLanguageServiceWithAutoImports(ctx, otherIndexURI);
    }

    [Fact]
    public void FallbackRebuildWithRecomputedParseOptionsIsSafeForLaterClone()
    {
        var testFiles = new Dictionary<string, object>
        {
            ["/project/node_modules/pkg/index.ts"] = "export const pkg = 0;",
            ["/project/src/other.ts"] = "export const other = 1;",
        };
        var session = setup(testFiles);
        var pkgURI = (DocumentUri)"file:///project/node_modules/pkg/index.ts";
        var otherURI = (DocumentUri)"file:///project/src/other.ts";

        session.DidOpenFile(Context.Background, pkgURI, 1, (string)testFiles["/project/node_modules/pkg/index.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, otherURI, 1, (string)testFiles["/project/src/other.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, pkgURI);

        var err = session.fs.WriteFile((RootedFilePath)"/project/node_modules/pkg/package.json", """{ "type": "module" }""");
        Assert.Null(err);
        session.DidChangeFile(pkgURI, 2, new TextDocumentContentChangePartialOrWholeDocument[]
        {
            new TextDocumentContentChangePartialOrWholeDocument
            {
                WholeDocument = new TextDocumentContentChangeWholeDocument
                {
                    Text = """import "./missing"; export const pkg = 1;""",
                },
            },
        });
        session.GetLanguageService(Context.Background, pkgURI);

        session.DidChangeFile(otherURI, 2, new TextDocumentContentChangePartialOrWholeDocument[]
        {
            new TextDocumentContentChangePartialOrWholeDocument
            {
                WholeDocument = new TextDocumentContentChangeWholeDocument
                {
                    Text = "export const other = 2;",
                },
            },
        });
        session.GetLanguageService(Context.Background, otherURI);
    }

    [Fact]
    public void AutoImportSnapshotIsAdoptedWhenSessionSnapshotIsUnchanged()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = "{}",
            ["/home/projects/TS/p1/index.ts"] = "const value = foo;",
            ["/home/projects/TS/p1/foo.ts"] = "export const foo = 1;",
        };
        var session = setup(files);
        using var cleanup = defer(session.Close);
        var ctx = Context.Background;
        var uri = (DocumentUri)"file:///home/projects/TS/p1/index.ts";

        session.DidOpenFile(ctx, uri, 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, uri);

        var baseSnapshot = session.Snapshot();
        var preparedSnapshot = session.CloneSnapshotWithAutoImports(ctx, baseSnapshot, uri, null);
        session.TryAdoptSnapshotInBackground(baseSnapshot, preparedSnapshot);
        using var defer10 = defer(preparedSnapshot.Deref);

        session.WaitForBackgroundTasks();
        Assert.Same(preparedSnapshot, session.Snapshot());
    }

    [Fact]
    public void NoOpWatchChangeDoesNotRebuildProgram()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = "{}",
            ["/home/projects/TS/p1/index.ts"] = "import { a } from './a'; console.log(a);",
            ["/home/projects/TS/p1/a.ts"] = "export const a = 1;",
        };
        var session = setup(files);
        using var cleanup = defer(session.Close);
        var ctx = Context.Background;
        var uri = (DocumentUri)"file:///home/projects/TS/p1/index.ts";
        var configPath = (PathKey)"/home/projects/ts/p1/tsconfig.json";

        session.DidOpenFile(ctx, uri, 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, uri);

        var programBefore = session.Snapshot().ProjectCollection.ConfiguredProject(configPath).Program;

        // Send a watch change event for a project file whose content on disk is unchanged.
        // This should not invalidate the program or trigger a recheck.
        session.pendingFileChangesMu.Enter();
        session.pendingFileChanges = [.. session.pendingFileChanges, new FileChange
        {
            Kind = FileChangeKind.WatchChange,
            URI = (DocumentUri)"file:///home/projects/TS/p1/a.ts",
        }];
        session.pendingFileChangesMu.Exit();
        session.GetLanguageService(ctx, uri);

        var programAfter = session.Snapshot().ProjectCollection.ConfiguredProject(configPath).Program;
        Assert.Same(programAfter, programBefore);

        // A watch change that reflects an actual content change on disk must still
        // rebuild the program.
        var err = session.fs.WriteFile((RootedFilePath)"/home/projects/TS/p1/a.ts", "export const a = 2;");
        Assert.Null(err);
        session.pendingFileChangesMu.Enter();
        session.pendingFileChanges = [.. session.pendingFileChanges, new FileChange
        {
            Kind = FileChangeKind.WatchChange,
            URI = (DocumentUri)"file:///home/projects/TS/p1/a.ts",
        }];
        session.pendingFileChangesMu.Exit();
        session.GetLanguageService(ctx, uri);

        var programChanged = session.Snapshot().ProjectCollection.ConfiguredProject(configPath).Program;
        Assert.NotSame(programChanged, programBefore);
    }

    [Fact]
    public void ProjectIDNarrowing()
    {
        var configured = new ID("/project/tsconfig.json");
        var (configuredID, ok) = configured.Configured();
        Assert.True(ok);
        Assert.Equal(TsPathUtil.PathKeyFromCanonical("/project/tsconfig.json"), configuredID.PathKey());
        ok = configured.IsInferred();
        Assert.False(ok);
        (_, ok) = configured.Synthetic();
        Assert.False(ok);

        var inferred = ID.InferredProject;
        Assert.True(inferred.IsInferred());
        (_, ok) = inferred.Configured();
        Assert.False(ok);

        var synthetic = new SyntheticProjectID(1).AsID();
        (var syntheticID, ok) = synthetic.Synthetic();
        Assert.True(ok);
        Assert.Equal(new SyntheticProjectID(1), syntheticID);
        (_, ok) = synthetic.Configured();
        Assert.False(ok);

        (var canonicalSyntheticID, ok) = (new ID("/dev/null/synthetic/01")).Synthetic();
        Assert.True(ok);
        Assert.Equal(new SyntheticProjectID(1), canonicalSyntheticID);

        (_, ok) = (new ID("/dev/null/synthetic/invalid")).Configured();
        Assert.True(ok);

        (_, ok) = ConfiguredProjectID.Parse(TsPathUtil.PathKeyFromCanonical(ID.InferredProjectName));
        Assert.False(ok);
        (_, ok) = ConfiguredProjectID.Parse(TsPathUtil.PathKeyFromCanonical(new SyntheticProjectID(1).AsID().String()));
        Assert.False(ok);
    }
}

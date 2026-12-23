// Ported from TypeScript v7.1.2: tsc/internal/project/projectlifetime_test.go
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

public sealed class ProjectLifetimeTests
{
    [Fact]
    public void ConfiguredProject()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true
                },
                "include": ["src"]
            }
            """,
            ["/home/projects/TS/p1/src/index.ts"] = """import { x } from "./x";""",
            ["/home/projects/TS/p1/src/x.ts"] = "export const x = 1;",
            ["/home/projects/TS/p1/config.ts"] = "let x = 1, y = 2;",
            ["/home/projects/TS/p2/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true
                },
                "include": ["src"]
            }
            """,
            ["/home/projects/TS/p2/src/index.ts"] = """import { x } from "./x";""",
            ["/home/projects/TS/p2/src/x.ts"] = "export const x = 1;",
            ["/home/projects/TS/p2/config.ts"] = "let x = 1, y = 2;",
            ["/home/projects/TS/p3/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true
                },
                "include": ["src"]
            }
            """,
            ["/home/projects/TS/p3/src/index.ts"] = """import { x } from "./x";""",
            ["/home/projects/TS/p3/src/x.ts"] = "export const x = 1;",
            ["/home/projects/TS/p3/config.ts"] = "let x = 1, y = 2;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        // Open files in two projects
        var uri1 = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts";
        var uri2 = (DocumentUri)"file:///home/projects/TS/p2/src/index.ts";
        session.DidOpenFile(Context.Background, uri1, 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, uri2, 1, (string)files["/home/projects/TS/p2/src/index.ts"], LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        snapshot = session.Snapshot();
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p2/tsconfig.json"));
        Assert.Single(utils.Client().WatchFilesCalls());
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p1/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p2/tsconfig.json"));

        // Close p1 file and open p3 file
        session.DidCloseFile(uri1);
        var uri3 = (DocumentUri)"file:///home/projects/TS/p3/src/index.ts";
        session.DidOpenFile(Context.Background, uri3, 1, (string)files["/home/projects/TS/p3/src/index.ts"], LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        // Should still have two projects, but p1 replaced by p3
        snapshot = session.Snapshot();
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p2/tsconfig.json"));
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p3/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p1/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p2/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p3/tsconfig.json"));
        Assert.Single(utils.Client().WatchFilesCalls());
        Assert.Empty(utils.Client().UnwatchFilesCalls());

        // Close p2 and p3 files, open p1 file again
        session.DidCloseFile(uri2);
        session.DidCloseFile(uri3);
        session.DidOpenFile(Context.Background, uri1, 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        // Should have one project (p1)
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p1/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p2/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p3/tsconfig.json"));
        Assert.Single(utils.Client().WatchFilesCalls());
        Assert.Empty(utils.Client().UnwatchFilesCalls());
    }

    [Fact]
    public void UnrootedInferredProjects()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/src/index.ts"] = """import { x } from "./x";""",
            ["/home/projects/TS/p1/src/x.ts"] = "export const x = 1;",
            ["/home/projects/TS/p1/config.ts"] = "let x = 1, y = 2;",
            ["/home/projects/TS/p2/src/index.ts"] = """import { x } from "./x";""",
            ["/home/projects/TS/p2/src/x.ts"] = "export const x = 1;",
            ["/home/projects/TS/p2/config.ts"] = "let x = 1, y = 2;",
            ["/home/projects/TS/p3/src/index.ts"] = """import { x } from "./x";""",
            ["/home/projects/TS/p3/src/x.ts"] = "export const x = 1;",
            ["/home/projects/TS/p3/config.ts"] = "let x = 1, y = 2;",
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        // Open files without workspace roots (empty string) - should create single inferred project
        var uri1 = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts";
        var uri2 = (DocumentUri)"file:///home/projects/TS/p2/src/index.ts";
        session.DidOpenFile(Context.Background, uri1, 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, uri2, 1, (string)files["/home/projects/TS/p2/src/index.ts"], LanguageKind.TypeScript);

        // Should have one inferred project
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Close p1 file and open p3 file
        session.DidCloseFile(uri1);
        var uri3 = (DocumentUri)"file:///home/projects/TS/p3/src/index.ts";
        session.DidOpenFile(Context.Background, uri3, 1, (string)files["/home/projects/TS/p3/src/index.ts"], LanguageKind.TypeScript);

        // Should still have one inferred project
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Close p2 and p3 files, open p1 file again
        session.DidCloseFile(uri2);
        session.DidCloseFile(uri3);
        session.DidOpenFile(Context.Background, uri1, 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

        // Should still have one inferred project
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());
    }

    [Fact]
    public void FileMovesFromInferredToConfiguredProject()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/ts/foo.ts"] = "export const foo = 1;",
            ["/home/projects/ts/p1/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true
                },
                "include": ["main.ts"]
            }
            """,
            ["/home/projects/ts/p1/main.ts"] = """import { foo } from "../foo"; console.log(foo);""",
        };
        var (session, _) = ProjectTestUtil.Setup(files);

        // Open foo.ts first - should create inferred project since no tsconfig found initially
        var fooUri = (DocumentUri)"file:///home/projects/ts/foo.ts";
        session.DidOpenFile(Context.Background, fooUri, 1, (string)files["/home/projects/ts/foo.ts"], LanguageKind.TypeScript);

        // Should have one inferred project
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));

        // Now open main.ts - should trigger discovery of tsconfig.json and move foo.ts to configured project
        var mainUri = (DocumentUri)"file:///home/projects/ts/p1/main.ts";
        session.DidOpenFile(Context.Background, mainUri, 1, (string)files["/home/projects/ts/p1/main.ts"], LanguageKind.TypeScript);

        // Should now have one configured project and no inferred project
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.Null(snapshot.ProjectCollection.InferredProject());
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));

        // Config file should be present
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p1/tsconfig.json"));

        // Close main.ts - configured project should remain because foo.ts is still open
        session.DidCloseFile(mainUri);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));

        // Close foo.ts - configured project should be retained until next file open
        session.DidCloseFile(fooUri);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/projects/ts/p1/tsconfig.json"));
    }

    [Fact]
    public void FileMoveFromInferredToConfiguredViaDidOpenDidCloseSequence()
    {
        // Start with tsconfig.json that includes "src" but file is at root level
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true
                },
                "include": ["src"]
            }
            """,
            ["/home/projects/TS/p1/index.ts"] = "export const x = 1;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);

        // Open index.ts at root level - should create inferred project since it's not under src/
        // Creates config file registry entry, but has no files
        var indexUri = (DocumentUri)"file:///home/projects/TS/p1/index.ts";
        session.DidOpenFile(Context.Background, indexUri, 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);

        // Should have one inferred project only (file is not included by tsconfig)
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));

        // Simulate file move: create src/index.ts on disk
        var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts", (string)files["/home/projects/TS/p1/index.ts"]);
        Assert.Null(err);
        err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/index.ts");
        Assert.Null(err);

        // Simulate file move sequence as it would happen in an editor:
        // 1. didOpen src/index.ts (new location)
        // Open comes in before file create event, so the config file is not marked as needing a file name reload,
        // so it's not turned into a configured project yet. This is probably not ideal, but it should sort itself
        // out momentarily after the file watcher events are processed. When we try the config file, we mark it
        // as "retained by src/index.ts" so the config entry doesn't get deleted before src/index.ts is closed.
        // Even though we currently think src/index.ts doesn't belong to the config, the config is in its directory
        // path, so we'll always see it as a candidate for containing src/index.ts.
        var srcIndexUri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts";
        session.DidOpenFile(Context.Background, srcIndexUri, 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);

        // 2. didClose index.ts (old location)
        session.DidCloseFile(indexUri);

        // 3. didChangeWatchedFiles: create src/index.ts and delete index.ts
        // The creation event for src/index.ts now hits the config file registry, and we should notice we
        // got a creation event for a file that retained the config, triggering a filename reload.
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = srcIndexUri,
                Type = FileChangeType.Created,
            },
            new FileEvent
            {
                Uri = indexUri,
                Type = FileChangeType.Deleted,
            },
        });

        // Should now have one configured project only (file is now under src/)
        session.GetLanguageService(Context.Background, srcIndexUri);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.Null(snapshot.ProjectCollection.InferredProject());
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));
    }

    // Regression test for https://github.com/microsoft/TypeScript/tsc/issues/3733
    //
    // "./"-prefixed include specs combined with a dot-directory exclude ("**/.*/")
    // used to drop all wildcard directories for the config, so a newly created file
    // never triggered a root file reload. The stale nested config never claimed the
    // file, and default-project resolution assigned it to the ancestor project
    // (parsed fresh from disk, so it did contain the file) — or the inferred project
    // when no ancestor config matched — until the session was restarted. The file
    // then had the wrong compiler options (e.g. no Temporal from lib ESNext).
    // The failure was independent of the order in which didOpen and the create
    // watch event arrived, so both orderings are covered.
    private static void runNewFileScenario(bool openBeforeCreateEvent)
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/monorepo/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "target": "ES2015",
                    "lib": ["DOM"]
                },
                "include": ["apps"]
            }
            """,
            ["/home/projects/TS/monorepo/apps/web/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "target": "ESNext",
                    "lib": ["ESNext"]
                },
                "include": ["./app/**/*.ts"],
                "exclude": ["**/.*/"]
            }
            """,
            ["/home/projects/TS/monorepo/apps/web/app/existing.ts"] = "export const existing = 1;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);

        // Open an existing file so the nested configured project loads.
        var existingUri = (DocumentUri)"file:///home/projects/TS/monorepo/apps/web/app/existing.ts";
        session.DidOpenFile(Context.Background, existingUri, 1, (string)files["/home/projects/TS/monorepo/apps/web/app/existing.ts"], LanguageKind.TypeScript);
        var ls = session.GetLanguageService(Context.Background, existingUri);
        Assert.Equal(ScriptTarget.ESNext, ls.GetProgram().Options().Target);

        // Create a new file on disk in a directory matched by the nested config's
        // wildcard include, then simulate the editor events in the given order.
        var newFileContent = "export const newFile = 1;";
        var newFileUri = (DocumentUri)"file:///home/projects/TS/monorepo/apps/web/app/subdir/new.ts";
        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/monorepo/apps/web/app/subdir/new.ts", newFileContent));
        Action openNewFile = () => session.DidOpenFile(Context.Background, newFileUri, 1, newFileContent, LanguageKind.TypeScript);
        Action sendCreateEvent = () => session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent { Uri = newFileUri, Type = FileChangeType.Created },
        });
        if (openBeforeCreateEvent)
        {
            openNewFile();
            sendCreateEvent();
        }
        else
        {
            sendCreateEvent();
            openNewFile();
        }

        // The new file should be served by the nested configured project, not the
        // root project (ES2015 target) or an inferred project.
        ls = session.GetLanguageService(Context.Background, newFileUri);
        Assert.Equal(ScriptTarget.ESNext, ls.GetProgram().Options().Target);
        Assert.Null(session.Snapshot().ProjectCollection.InferredProject());
    }

    [Fact]
    public void NewlyCreatedFileJoinsConfiguredProjectWithPrefixedIncludesDidOpenBeforeCreateEvent()
    {
        runNewFileScenario(true);
    }

    [Fact]
    public void NewlyCreatedFileJoinsConfiguredProjectWithPrefixedIncludesCreateEventBeforeDidOpen()
    {
        runNewFileScenario(false);
    }

    [Fact]
    public void TsconfigMoveFromSubdirectoryToParentViaDidChangeWatchedFiles()
    {
        // Start with tsconfig.json in src/ that includes "src" - file won't be included initially
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/src/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true
                },
                "include": ["src"]
            }
            """,
            ["/home/projects/TS/p1/src/index.ts"] = "export const x = 1;",
            ["/home/projects/TS/p1/src/other.ts"] = "export const y = 2;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);

        // Open src/index.ts - should create inferred project since tsconfig.json includes "src"
        // relative to its location (src/src/ which doesn't exist)
        var indexUri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts";
        session.DidOpenFile(Context.Background, indexUri, 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

        // Should have one inferred project only (file is not included by tsconfig at src/tsconfig.json)
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/src/tsconfig.json"));

        // Simulate tsconfig.json move: create tsconfig.json at parent level, delete from src/
        var tsconfigContent = (string)files["/home/projects/TS/p1/src/tsconfig.json"];
        var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/tsconfig.json", tsconfigContent);
        Assert.Null(err);
        err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/tsconfig.json");
        Assert.Null(err);

        // Simulate file move via didChangeWatchedFiles
        var newTsconfigUri = (DocumentUri)"file:///home/projects/TS/p1/tsconfig.json";
        var oldTsconfigUri = (DocumentUri)"file:///home/projects/TS/p1/src/tsconfig.json";
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = newTsconfigUri,
                Type = FileChangeType.Created,
            },
            new FileEvent
            {
                Uri = oldTsconfigUri,
                Type = FileChangeType.Deleted,
            },
        });
        session.WaitForBackgroundTasks();

        // The background update should route index.ts to the new configured project,
        // but project cleanup is deferred until the next file open.
        session.GetLanguageService(Context.Background, indexUri);
        snapshot = session.Snapshot();
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());
        Assert.Equal("/home/projects/TS/p1/tsconfig.json", snapshot.GetDefaultProject(indexUri).ConfigFileName().AsString());

        var otherUri = (DocumentUri)"file:///home/projects/TS/p1/src/other.ts";
        session.DidOpenFile(Context.Background, otherUri, 1, (string)files["/home/projects/TS/p1/src/other.ts"], LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.Null(snapshot.ProjectCollection.InferredProject());
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json"));
    }

    [Fact]
    public void DeletedOpenFileRemainsInProjectUntilClosed()
    {
        // Scenario:
        // 1. Start with two files included by a tsconfig, both open
        // 2. In a single batch change, delete one of the files but leave it open, and create a new file included by the tsconfig
        // 3. Request a LS for the deleted but open file
        // 4. Project should include both the new file and the deleted open file
        // 5. Close the deleted file
        // 6. On next LS request, the project should exclude the deleted file
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true
                },
                "include": ["src"]
            }
            """,
            ["/home/projects/TS/p1/src/index.ts"] = "",
            ["/home/projects/TS/p1/src/x.ts"] = "export const x = 1;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);

        // Step 1: Open both files
        var indexUri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts";
        var xUri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts";
        session.DidOpenFile(Context.Background, indexUri, 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, xUri, 1, (string)files["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);

        // Verify initial state - both files should be in the project
        var ls = session.GetLanguageService(Context.Background, indexUri);
        var program = ls.GetProgram();
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));

        // Step 2: In a single batch change:
        // - Delete x.ts from disk (but leave it open)
        // - Create a new file y.ts on disk
        var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/x.ts");
        Assert.Null(err);
        err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/y.ts", "export const y = 2;");
        Assert.Null(err);

        // Send both events in a single batch
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = xUri,
                Type = FileChangeType.Deleted,
            },
            new FileEvent
            {
                Uri = (DocumentUri)"file:///home/projects/TS/p1/src/y.ts",
                Type = FileChangeType.Created,
            },
        });

        // Step 3 & 4: Request LS for the deleted but still open file
        // Project should include: index.ts, x.ts (open overlay), y.ts (new disk file)
        ls = session.GetLanguageService(Context.Background, xUri);
        program = ls.GetProgram();
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/y.ts"));

        // Step 5: Close the deleted file
        session.DidCloseFile(xUri);

        // Step 6: On next LS request, x.ts should be excluded
        ls = session.GetLanguageService(Context.Background, indexUri);
        program = ls.GetProgram();
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
        Assert.Null(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/y.ts"));
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/project/projectcollectionbuilder_test.go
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

public sealed class ProjectCollectionBuilderTests
{
    [Fact]
    public void DoesNotRebuildLaterReferencesAfterLoadingTheDefaultProject()
    {
        var files = new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = """{"files": [], "references": [{"path": "./tsconfig.app.json"}, {"path": "./tsconfig.node.json"}, {"path": "./tsconfig.tools.json"}]}""",
            ["/project/tsconfig.app.json"] = """{"include": ["src"]}""",
            ["/project/tsconfig.node.json"] = """{"files": ["vite.config.ts"]}""",
            ["/project/vite.config.ts"] = "export default {};",
            ["/project/tsconfig.tools.json"] = """{"files": ["tools.ts"]}""",
            ["/project/tools.ts"] = "export {};",
            ["/project/src/a.ts"] = "export const a = 1;",
            ["/project/src/b.ts"] = "export const b = 2;",
            ["/project/src/c.ts"] = "export const c = 3;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);
        using var defer1 = defer(session.Close);
        for (int i = 0; i < new string[] { "a", "b", "c" }.Length; i++)
        {
            var name = new string[] { "a", "b", "c" }[i];
            session.WaitForBackgroundTasks();
            var logStart = utils.Logs().Length;
            var fileName = "/project/src/" + name + ".ts";
            var uri = (DocumentUri)("file://" + fileName);
            session.DidOpenFile(Context.Background, uri, 1, (string)files[fileName], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, uri);
            var defaultProject = session.Snapshot().GetDefaultProject(uri);
            Assert.NotNull(defaultProject);
            Assert.Equal((RootedFilePath)"/project/tsconfig.app.json", defaultProject.ConfigFileName());
            session.WaitForBackgroundTasks();
            if (i > 0)
            {
                var openLogs = utils.Logs()[logStart..];
                Assert.DoesNotContain("Program update for /project/tsconfig.node.json completed", openLogs);
                Assert.DoesNotContain("Program update for /project/tsconfig.tools.json completed", openLogs);
            }
            session.DidCloseFile(uri);
        }
    }

    [Fact]
    public void PreservesReferenceOrderAndBreadthFirstProjectSelection()
    {
        foreach (var test in new (string name, string firstConfig, RootedFilePath want)[]
        {
            ("first direct match", """{"files": ["src/main.ts"]}""", (RootedFilePath)"/project/first.json"),
            ("first match through import", """{"files": ["entry.ts"]}""", (RootedFilePath)"/project/first.json"),
            ("later direct match before deeper reference", """{"files": [], "references": [{"path": "./deep.json"}]}""", (RootedFilePath)"/project/second.json"),
        })
        {
            // test.name
            {
                var files = new Dictionary<string, object>
                {
                    ["/project/tsconfig.json"] = """{"files": [], "references": [{"path": "./first.json"}, {"path": "./second.json"}]}""",
                    ["/project/first.json"] = test.firstConfig,
                    ["/project/second.json"] = """{"files": ["src/main.ts"]}""",
                    ["/project/deep.json"] = """{"files": ["src/main.ts"]}""",
                    ["/project/entry.ts"] = """import "./src/main";""",
                    ["/project/src/main.ts"] = "export const value = 1;",
                };
                var (session, _) = ProjectTestUtil.Setup(files);
                using var defer2 = defer(session.Close);
                var uri = (DocumentUri)"file:///project/src/main.ts";
                session.DidOpenFile(Context.Background, uri, 1, (string)files["/project/src/main.ts"], LanguageKind.TypeScript);
                var defaultProject = session.Snapshot().GetDefaultProject(uri);
                Assert.NotNull(defaultProject);
                Assert.Equal(test.want, defaultProject.ConfigFileName());
            }
        }
    }

    [Fact]
    public void CachedMatchesDoNotChangeProjectSelection()
    {
        foreach (var test in new (string name, string firstConfig, string warmFile, RootedFilePath changedFile, string newContent, RootedFilePath want)[]
        {
            (name: "earlier candidate wins over cached later match", firstConfig: """{"files": ["main.ts"]}""", warmFile: "anchor.ts", changedFile: default, newContent: "", want: (RootedFilePath)"/project/first.json"),
            (
                name: "config change invalidates cached match",
                firstConfig: """{"files": ["entry.ts", "main.ts"]}""",
                warmFile: "entry.ts",
                changedFile: (RootedFilePath)"/project/first.json",
                newContent: """{"files": ["other.ts"]}""",
                want: (RootedFilePath)"/project/second.json"
            ),
            (
                name: "source change invalidates cached match",
                firstConfig: """{"files": ["entry.ts"]}""",
                warmFile: "entry.ts",
                changedFile: (RootedFilePath)"/project/entry.ts",
                newContent: "export {};",
                want: (RootedFilePath)"/project/second.json"
            ),
        })
        {
            // test.name
            {
                var files = new Dictionary<string, object>
                {
                    ["/project/tsconfig.json"] = """{"files": [], "references": [{"path": "./first.json"}, {"path": "./second.json"}]}""",
                    ["/project/first.json"] = test.firstConfig,
                    ["/project/second.json"] = """{"files": ["main.ts", "anchor.ts"]}""",
                    ["/project/main.ts"] = "export const value = 1;",
                    ["/project/entry.ts"] = """import "./main";""",
                    ["/project/anchor.ts"] = "export {};",
                    ["/project/other.ts"] = "export {};",
                };
                var (session, utils) = ProjectTestUtil.Setup(files);
                using var defer3 = defer(session.Close);
                var warmURI = (DocumentUri)("file:///project/" + test.warmFile);
                session.DidOpenFile(Context.Background, warmURI, 1, (string)files["/project/" + test.warmFile], LanguageKind.TypeScript);
                session.DidCloseFile(warmURI);
                if (test.changedFile != (RootedFilePath)"")
                {
                    Assert.Null(utils.FS().WriteFile(test.changedFile, test.newContent));
                    session.DidChangeWatchedFiles(new FileEvent[]
                    {
                        new FileEvent { Type = FileChangeType.Changed, Uri = LsConvUtil.FileNameToDocumentURI(test.changedFile) },
                    });
                }
                var uri = (DocumentUri)"file:///project/main.ts";
                session.DidOpenFile(Context.Background, uri, 1, (string)files["/project/main.ts"], LanguageKind.TypeScript);
                var defaultProject = session.Snapshot().GetDefaultProject(uri);
                Assert.NotNull(defaultProject);
                Assert.Equal(test.want, defaultProject.ConfigFileName());
            }
        }
    }

    [Fact]
    public void MixedFindAndCreateRequestsPreserveProjectSelection()
    {
        foreach (var test in new (string name, bool loaded, string updatedBConfig, RootedFilePath want)[]
        {
            ("loaded project keeps its earlier find position", true, "", (RootedFilePath)"/project/b.json"),
            ("unloaded project can still be created", false, "", (RootedFilePath)"/project/b.json"),
            ("dirty project keeps its earlier position after refresh", true, """{"files": ["b.ts", "main.ts", "a.ts"]}""", (RootedFilePath)"/project/b.json"),
            ("dirty project loses stale match", true, """{"files": ["b.ts"]}""", (RootedFilePath)"/project/c.json"),
        })
        {
            // test.name
            {
                var files = new Dictionary<string, object>
                {
                    ["/project/tsconfig.json"] = """{"files": [], "references": [{"path": "./find.json"}, {"path": "./create.json"}]}""",
                    ["/project/find.json"] = """{"compilerOptions": {"disableReferencedProjectLoad": true}, "files": [], "references": [{"path": "./a.json"}, {"path": "./b.json"}]}""",
                    ["/project/create.json"] = """{"files": [], "references": [{"path": "./c.json"}, {"path": "./a.json"}, {"path": "./b.json"}]}""",
                    ["/project/a.json"] = """{"files": ["a.ts"]}""",
                    ["/project/b.json"] = """{"files": ["main.ts", "b.ts"]}""",
                    ["/project/c.json"] = """{"files": ["c.ts"]}""",
                    ["/project/a.ts"] = "export {};",
                    ["/project/b.ts"] = "export {};",
                    ["/project/c.ts"] = "export {};",
                    ["/project/main.ts"] = "export {};",
                };
                if (test.loaded)
                {
                    files["/project/c.json"] = """{"files": ["main.ts", "c.ts"]}""";
                }

                var (session, utils) = ProjectTestUtil.Setup(files);
                using var defer4 = defer(session.Close);
                var ctx = Context.Background;
                if (test.loaded)
                {
                    foreach (var fileName in new string[] { "/project/b.ts", "/project/c.ts" })
                    {
                        session.DidOpenFile(ctx, (DocumentUri)("file://" + fileName), 1, (string)files[fileName], LanguageKind.TypeScript);
                    }
                    var projects = session.Snapshot().ProjectCollection;
                    foreach (var configPath in new string[] { "/project/b.json", "/project/c.json" })
                    {
                        var project = projects.ConfiguredProject(utils.PathKey(configPath));
                        Assert.NotNull(project);
                        Assert.False(project.IsDirty());
                        Assert.True(project.HasFile((RootedFilePath)"/project/main.ts"));
                    }
                }
                else
                {
                    Assert.Null(session.Snapshot().ProjectCollection.ConfiguredProject(utils.PathKey("/project/b.json")));
                }

                if (test.updatedBConfig != "")
                {
                    Assert.Null(utils.FS().WriteFile((RootedFilePath)"/project/b.json", test.updatedBConfig));
                    session.DidChangeWatchedFiles(new FileEvent[]
                    {
                        new FileEvent { Type = FileChangeType.Changed, Uri = (DocumentUri)"file:///project/b.json" },
                    });
                }
                var uri = (DocumentUri)"file:///project/main.ts";
                session.DidOpenFile(ctx, uri, 1, (string)files["/project/main.ts"], LanguageKind.TypeScript);
                var defaultProject = session.Snapshot().GetDefaultProject(uri);
                Assert.NotNull(defaultProject);
                Assert.Equal(test.want, defaultProject.ConfigFileName());
            }
        }
    }

    [Fact]
    public void RegisteredButUnbuiltProjectWaitsForItsCreatePosition()
    {
        var files = new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = """{"files": [], "references": [{"path": "./find.json"}, {"path": "./create.json"}]}""",
            ["/project/find.json"] = """{"compilerOptions": {"disableReferencedProjectLoad": true}, "files": [], "references": [{"path": "./b"}]}""",
            ["/project/create.json"] = """{"files": [], "references": [{"path": "./c.json"}, {"path": "./b"}]}""",
            ["/project/c.json"] = """{"files": ["main.ts"]}""",
            ["/project/b/tsconfig.json"] = """{"files": ["../main.ts"], "references": [{"path": "./child"}]}""",
            ["/project/b/child/tsconfig.json"] = """{"compilerOptions": {"composite": true}, "files": ["child.ts"]}""",
            ["/project/b/child/child.ts"] = "export {};",
            ["/project/main.ts"] = "export {};",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);
        using var defer5 = defer(session.Close);
        var ctx = Context.Background;
        session.DidOpenFile(ctx, (DocumentUri)"file:///project/b/child/child.ts", 1, (string)files["/project/b/child/child.ts"], LanguageKind.TypeScript);
        var registeredProject = session.Snapshot().ProjectCollection.ConfiguredProject(utils.PathKey("/project/b/tsconfig.json"));
        Assert.NotNull(registeredProject);
        Assert.Null(registeredProject.Program);

        var uri = (DocumentUri)"file:///project/main.ts";
        session.DidOpenFile(ctx, uri, 1, (string)files["/project/main.ts"], LanguageKind.TypeScript);
        var defaultProject = session.Snapshot().GetDefaultProject(uri);
        Assert.NotNull(defaultProject);
        Assert.Equal((RootedFilePath)"/project/c.json", defaultProject.ConfigFileName());
    }

    [Fact]
    public void CachedSourceRedirectDoesNotPruneALaterDirectMatch()
    {
        var files = new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = """{"files": [], "references": [{"path": "./first.json"}, {"path": "./second.json"}]}""",
            ["/project/first.json"] = """{"files": ["entry.ts"], "references": [{"path": "./redirect.json"}]}""",
            ["/project/second.json"] = """{"files": ["main.ts"]}""",
            ["/project/redirect.json"] = """{"compilerOptions": {"composite": true}, "files": ["main.ts"]}""",
            ["/project/entry.ts"] = """import "./main";""",
            ["/project/main.ts"] = "export const value = 1;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);
        using var defer6 = defer(session.Close);
        var ctx = Context.Background;

        var entryURI = (DocumentUri)"file:///project/entry.ts";
        session.DidOpenFile(ctx, entryURI, 1, (string)files["/project/entry.ts"], LanguageKind.TypeScript);
        var first = session.Snapshot().GetDefaultProject(entryURI);
        Assert.NotNull(first);
        Assert.Equal((RootedFilePath)"/project/first.json", first.ConfigFileName());
        Assert.False(first.IsDirty());
        Assert.NotNull(first.Program.GetSourceFile((RootedFilePath)"/project/main.ts"));
        Assert.True(first.IsSourceFromProjectReference(utils.PathKey("/project/main.ts")));

        var uri = (DocumentUri)"file:///project/main.ts";
        session.DidOpenFile(ctx, uri, 1, (string)files["/project/main.ts"], LanguageKind.TypeScript);
        var defaultProject = session.Snapshot().GetDefaultProject(uri);
        Assert.NotNull(defaultProject);
        Assert.Equal((RootedFilePath)"/project/second.json", defaultProject.ConfigFileName());
    }

    [Fact]
    public void WhenProjectFoundIsSolutionReferencingDefaultProjectDirectly()
    {
        var files = filesForSolutionConfigFile(new string[] { "./tsconfig-src.json" }, "", null);
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
        var content = (string)files["/user/username/projects/myproject/src/main.ts"];

        // Ensure configured project is found for open file
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Ensure request can use existing snapshot
        session.GetLanguageService(Context.Background, uri);
        var requestSnapshot = session.Snapshot();
        Assert.Same(snapshot, requestSnapshot);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Close the file and open one in an inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should have been released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));
    }

    [Fact]
    public void WhenProjectFoundIsSolutionReferencingDefaultProjectIndirectly()
    {
        var files = filesForSolutionConfigFile(new string[] { "./tsconfig-indirect1.json", "./tsconfig-indirect2.json" }, "", null);
        applyIndirectProjectFiles(files, 1, "");
        applyIndirectProjectFiles(files, 2, "");
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
        var content = (string)files["/user/username/projects/myproject/src/main.ts"];

        // Ensure configured project is found for open file
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var srcProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/tsconfig-src.json");
        Assert.NotNull(srcProject);

        // Verify the default project is the source project
        var defaultProject = snapshot.GetDefaultProject(uri);
        Assert.Same(srcProject, defaultProject);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect1.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Close the file and open one in an inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should be released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect1.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect2.json"));
    }

    [Fact]
    public void WhenProjectFoundIsSolutionWithDisableReferencedProjectLoadReferencingDefaultProjectDirectly()
    {
        var files = filesForSolutionConfigFile(new string[] { "./tsconfig-src.json" }, "\"disableReferencedProjectLoad\": true", null);
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
        var content = (string)files["/user/username/projects/myproject/src/main.ts"];

        // Ensure no configured project is created due to disableReferencedProjectLoad
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Should use inferred project instead
        var defaultProject = snapshot.GetDefaultProject(uri);
        Assert.NotNull(defaultProject);
        Assert.Equal(ProjectKind.Inferred, defaultProject.Kind);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Close the file and open another one in the inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should be released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));
    }

    [Fact]
    public void WhenProjectFoundIsSolutionReferencingDefaultProjectIndirectlyThroughDisableReferencedProjectLoad()
    {
        var files = filesForSolutionConfigFile(new string[] { "./tsconfig-indirect1.json" }, "", null);
        applyIndirectProjectFiles(files, 1, "\"disableReferencedProjectLoad\": true");
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
        var content = (string)files["/user/username/projects/myproject/src/main.ts"];

        // Ensure no configured project is created due to disableReferencedProjectLoad in indirect project
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Should use inferred project instead
        var defaultProject = snapshot.GetDefaultProject(uri);
        Assert.NotNull(defaultProject);
        Assert.Equal(ProjectKind.Inferred, defaultProject.Kind);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect1.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Close the file and open another one in the inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should be released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect1.json"));
    }

    [Fact]
    public void WhenProjectFoundIsSolutionReferencingDefaultProjectIndirectlyThroughDisableReferencedProjectLoadInOneButWithoutItInAnother()
    {
        var files = filesForSolutionConfigFile(new string[] { "./tsconfig-indirect1.json", "./tsconfig-indirect2.json" }, "", null);
        applyIndirectProjectFiles(files, 1, "\"disableReferencedProjectLoad\": true");
        applyIndirectProjectFiles(files, 2, "");
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
        var content = (string)files["/user/username/projects/myproject/src/main.ts"];

        // Ensure configured project is found through the indirect project without disableReferencedProjectLoad
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var srcProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/tsconfig-src.json");
        Assert.NotNull(srcProject);

        // Verify the default project is the source project (found through indirect2, not indirect1)
        var defaultProject = snapshot.GetDefaultProject(uri);
        Assert.Same(srcProject, defaultProject);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect1.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect2.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Close the file and open another one in the inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should be released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect1.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-indirect2.json"));
    }

    [Fact]
    public void WhenProjectFoundIsProjectWithOwnFilesReferencingTheFileFromReferencedProject()
    {
        var files = filesForSolutionConfigFile(new string[] { "./tsconfig-src.json" }, "", new string[] { "\"./own/main.ts\"" });
        files["/user/username/projects/myproject/own/main.ts"] = """

            import { foo } from '../src/main';
            foo;
            export function bar() {}

        """;
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
        var content = (string)files["/user/username/projects/myproject/src/main.ts"];

        // Ensure configured project is found for open file - should load both projects
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        var srcProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/tsconfig-src.json");
        Assert.NotNull(srcProject);
        var ancestorProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/tsconfig.json");
        Assert.NotNull(ancestorProject);

        // Verify the default project is the source project
        var defaultProject = snapshot.GetDefaultProject(uri);
        Assert.Same(srcProject, defaultProject);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));

        // Close the file and open another one in the inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should be released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig-src.json"));
    }

    [Fact]
    public void WhenFileIsNotPartOfFirstConfigTreeFoundLooksIntoAncestorFolderAndItsReferencesToFindDefaultProject()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/src/projects/project/app/Component-demos.ts"] = """

                import * as helpers from 'demos/helpers';
                export const demo = () => {
                    helpers;
                }

            """,
            ["/home/src/projects/project/app/Component.ts"] = "export const Component = () => {}",
            ["/home/src/projects/project/app/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "composite": true,
                    "outDir": "../app-dist/",
                },
                "include": ["**/*"],
                "exclude": ["**/*-demos.*"],
            }
            """,
            ["/home/src/projects/project/demos/helpers.ts"] = "export const foo = 1;",
            ["/home/src/projects/project/demos/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "composite": true,
                    "rootDir": "../",
                    "outDir": "../demos-dist/",
                    "paths": {
                        "demos/*": ["./*"],
                    },
                },
                "include": [
                    "**/*",
                    "../app/**/*-demos.*",
                ],
            }
            """,
            ["/home/src/projects/project/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "outDir": "./dist/",
                },
                "references": [
                    { "path": "./demos/tsconfig.json" },
                    { "path": "./app/tsconfig.json" },
                ],
                "files": []
            }
            """,
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///home/src/projects/project/app/Component-demos.ts";
        var content = (string)files["/home/src/projects/project/app/Component-demos.ts"];

        // Ensure configured project is found for open file
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        var demoProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/src/projects/project/demos/tsconfig.json");
        Assert.NotNull(demoProject);
        var solutionProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/src/projects/project/tsconfig.json");
        Assert.NotNull(solutionProject);

        // Verify the default project is the demos project (not the app project that excludes demos files)
        var defaultProject = snapshot.GetDefaultProject(uri);
        Assert.Same(demoProject, defaultProject);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/app/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/demos/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/tsconfig.json"));

        // Close the file and open another one in the inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should be released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/app/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/demos/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/tsconfig.json"));
    }

    [Fact]
    public void WhenDtsFileIsNextToTsFileAndIncludedAsRootInReferencedProject()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/src/projects/project/src/index.d.ts"] = """

                 declare global {
                    interface Window {
                        electron: ElectronAPI
                        api: unknown
                    }
                }

            """,
            ["/home/src/projects/project/src/index.ts"] = "const api = {}",
            ["/home/src/projects/project/tsconfig.json"] = """
            {
                "include": [
                    "src/*.d.ts",
                ],
                "references": [{ "path": "./tsconfig.node.json" }],
            }
            """,
            ["/home/src/projects/project/tsconfig.node.json"] = """
            {
                "include": ["src/**/*"],
                "compilerOptions": {
                    "composite": true,
                },
            }
            """,
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///home/src/projects/project/src/index.d.ts";
        var content = (string)files["/home/src/projects/project/src/index.d.ts"];

        // Ensure configured projects are found for open file
        session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        var rootProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/src/projects/project/tsconfig.json");
        Assert.NotNull(rootProject);

        // Verify the default project is inferred
        var defaultProject = snapshot.GetDefaultProject(uri);
        Assert.NotNull(defaultProject);
        Assert.Equal(ProjectKind.Inferred, defaultProject.Kind);

        // Searched configs should be present while file is open
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/tsconfig.json"));
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/tsconfig.node.json"));

        // Close the file and open another one in the inferred project
        session.DidCloseFile(uri);
        var dummyUri = (DocumentUri)"file:///user/username/workspaces/dummy/dummy.ts";
        session.DidOpenFile(Context.Background, dummyUri, 1, "const x = 1;", LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Config files should be released
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/tsconfig.json"));
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/src/projects/project/tsconfig.node.json"));
    }

    [Fact]
    public void _1630()
    {
        var files = new Dictionary<string, object>
        {
            ["/project/lib/tsconfig.json"] = """
            {
                "files": ["a.ts"]
            }
            """,
            ["/project/lib/a.ts"] = "export const a = 1;",
            ["/project/lib/b.ts"] = "export const b = 1;",
            ["/project/tsconfig.json"] = """
            {
                "files": [],
                "references": [{ "path": "./lib" }],
                "compilerOptions": {
                    "disableReferencedProjectLoad": true
                }
            }
            """,
            ["/project/index.ts"] = "",
        };

        var (session, _) = ProjectTestUtil.Setup(files);

        // opening b.ts puts /project/lib/tsconfig.json in the config file registry and creates the project,
        // but the project is ultimately not a match
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/lib/b.ts", 1, (string)files["/project/lib/b.ts"], LanguageKind.TypeScript);
        // opening an unrelated file triggers cleanup of /project/lib/tsconfig.json since no open file is part of that project,
        // but will keep the config file in the registry since lib/b.ts is still open
        session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
        // Opening index.ts searches /project/tsconfig.json and then checks /project/lib/tsconfig.json without opening it.
        // No early return on config file existence means we try to find an already open project, which returns nil,
        // triggering a crash.
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/index.ts", 1, (string)files["/project/index.ts"], LanguageKind.TypeScript);
    }

    [Fact]
    public void InferredProjectRootFilesAreInStableOrder()
    {
        var files = new Dictionary<string, object>
        {
            ["/project/a.ts"] = "export const a = 1;",
            ["/project/b.ts"] = "export const b = 1;",
            ["/project/c.ts"] = "export const c = 1;",
        };

        var (session, _) = ProjectTestUtil.Setup(files);

        // b, c, a
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/b.ts", 1, (string)files["/project/b.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/c.ts", 1, (string)files["/project/c.ts"], LanguageKind.TypeScript);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/a.ts", 1, (string)files["/project/a.ts"], LanguageKind.TypeScript);

        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var inferredProject = snapshot.ProjectCollection.InferredProject();
        Assert.NotNull(inferredProject);
        // It's more bookkeeping to maintain order of opening, since any file can move into or out of
        // the inferred project due to changes in other projects. Order shouldn't matter for correctness,
        // we just want it to be consistent, in case there are observable type ordering issues.
        Assert.Equal(new RootedFilePath[]
        {
            (RootedFilePath)"/project/a.ts",
            (RootedFilePath)"/project/b.ts",
            (RootedFilePath)"/project/c.ts",
        }, inferredProject.Program.CommandLine().FileNames());
    }

    [Fact]
    public void ProjectLookupTerminates()
    {
        var files = new Dictionary<string, object>
        {
            ["/tsconfig.json"] = """
            {
                "files": [],
                "references": [
                    {
                        "path": "./packages/pkg1"
                    },
                    {
                        "path": "./packages/pkg2"
                    },
                ]
            }
            """,
            ["/packages/pkg1/tsconfig.json"] = """
            {
                "include": ["src/**/*.ts"],
                "compilerOptions": {
                    "composite": true,
                },
                "references": [
                    {
                        "path": "../pkg2"
                    },
                ]
            }
            """,
            ["/packages/pkg2/tsconfig.json"] = """
            {
                "include": ["src/**/*.ts"],
                "compilerOptions": {
                    "composite": true,
                },
                "references": [
                    {
                        "path": "../pkg1"
                    },
                ]
            }
            """,
            ["/script.ts"] = "export const a = 1;",
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///script.ts", 1, (string)files["/script.ts"], LanguageKind.TypeScript);
        // Test should terminate
    }

    [Fact]
    public void FileMovesToInferredProjectAfterImportIsDeleted()
    {
        // This test verifies that when a node_modules dependency file is open and its import
        // is deleted from the project root, requesting language service for the dependency
        // correctly moves it to an inferred project.
        var files = new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = """{"compilerOptions": {"strict": true}}""",
            ["/project/index.ts"] = """import { helper } from "./node_modules/dep/index";""",
            ["/project/node_modules/dep/index.d.ts"] = "export declare function helper(): void;",
        };
        var (session, _) = ProjectTestUtil.Setup(files);

        // Step 1: Open the project root file
        var rootUri = (DocumentUri)"file:///project/index.ts";
        session.DidOpenFile(Context.Background, rootUri, 1, (string)files["/project/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, rootUri);

        // Step 2: Open the node_modules dependency file - should be in the configured project
        var depUri = (DocumentUri)"file:///project/node_modules/dep/index.d.ts";
        session.DidOpenFile(Context.Background, depUri, 1, (string)files["/project/node_modules/dep/index.d.ts"], LanguageKind.TypeScript);

        var snapshot = session.Snapshot();
        var configuredProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/project/tsconfig.json");
        Assert.NotNull(configuredProject);
        var defaultProject = snapshot.GetDefaultProject(depUri);
        Assert.Same(configuredProject, defaultProject);

        // Step 3: Delete the import from the root file
        session.DidChangeFile(rootUri, 2, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
        {
            WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "// import removed" },
        } });

        // Step 4: Request language service for the dependency - it should now be in an inferred project
        var ls = session.GetLanguageService(Context.Background, depUri);
        Assert.NotNull(ls);

        snapshot = session.Snapshot();
        defaultProject = snapshot.GetDefaultProject(depUri);
        Assert.NotNull(defaultProject);
        Assert.Equal(ProjectKind.Inferred, defaultProject.Kind);
    }

    [Fact]
    public void ShouldUpdateProjectOnPackageJsonChange()
    {
        // Set up a project with package.json "imports" that affect module resolution.
        // The package.json is not a program file, but it IS an affecting location.
        // When it changes, the project should be marked dirty and the program should be rebuilt.
        var packageJsonFiles = new Dictionary<string, object>
        {
            ["/home/projects/myproject/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "module": "nodenext",
                    "moduleResolution": "nodenext",
                    "noLib": true,
                    "noEmit": true
                }
            }
            """,
            ["/home/projects/myproject/package.json"] = """
            {
                "name": "myproject",
                "type": "module",
                "imports": {
                    "#utils": "./src/utils.ts"
                }
            }
            """,
            ["/home/projects/myproject/src/index.ts"] = """import { add } from "#utils";""",
            ["/home/projects/myproject/src/utils.ts"] = "export function add(a: number, b: number) { return a + b; }",
        };

        var (session, utils) = ProjectTestUtil.Setup(packageJsonFiles);
        var indexUri = (DocumentUri)"file:///home/projects/myproject/src/index.ts";
        session.DidOpenFile(Context.Background, indexUri, 1, (string)packageJsonFiles["/home/projects/myproject/src/index.ts"], LanguageKind.TypeScript);

        // Verify initial state: #utils resolves to utils.ts, so utils.ts is in the program
        var ls = session.GetLanguageService(Context.Background, indexUri);
        var program = ls.GetProgram();
        Assert.Empty(program.GetSemanticDiagnostics(Context.Background, null));

        // Now change the package.json to point #utils at a non-existent file
        var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/myproject/package.json", """
        {
            "name": "myproject",
            "type": "module",
            "imports": {
                "#utils": "./src/nonexistent.ts"
            }
        }
        """);
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///home/projects/myproject/package.json",
                Type = FileChangeType.Changed,
            },
        });

        ls = session.GetLanguageService(Context.Background, indexUri);
        var updatedProgram = ls.GetProgram();
        Assert.Single(updatedProgram.GetSemanticDiagnostics(Context.Background, null));
    }

    private static Dictionary<string, object> filesForSolutionConfigFile(string[] solutionRefs, string compilerOptions, string[] ownFiles)
    {
        string compilerOptionsStr = "";
        if (compilerOptions != "")
        {
            compilerOptionsStr = $$"""
            "compilerOptions": {
                {{compilerOptions}}
            },
            """;
        }
        string ownFilesStr = "";
        if (ownFiles is { Length: > 0 })
        {
            ownFilesStr = string.Join(",", ownFiles);
        }
        var files = new Dictionary<string, object>
        {
            ["/user/username/projects/myproject/tsconfig.json"] = $$"""
            {
                {{compilerOptionsStr}}
                "files": [{{ownFilesStr}}],
                "references": [
                    {{(string.Join(",", CoreUtil.Map(solutionRefs, (string @ref) => $"{{ \"path\": \"{@ref}\" }}")))}}
                ]
            }
            """,
            ["/user/username/projects/myproject/tsconfig-src.json"] = """
            {
                "compilerOptions": {
                    "composite": true,
                    "outDir": "./target",
                },
                "include": ["./src/**/*"]
            }
            """,
            ["/user/username/projects/myproject/src/main.ts"] = """

            import { foo } from './helpers/functions';
            export { foo };
            """,
            ["/user/username/projects/myproject/src/helpers/functions.ts"] = "export const foo = 1;",
        };
        return files;
    }

    private static void applyIndirectProjectFiles(Dictionary<string, object> files, int projectIndex, string compilerOptions)
    {
        foreach (var (name, content) in filesForIndirectProject(projectIndex, compilerOptions)) files[name] = content;
    }

    private static Dictionary<string, object> filesForIndirectProject(int projectIndex, string compilerOptions)
    {
        var files = new Dictionary<string, object>
        {
            [$"/user/username/projects/myproject/tsconfig-indirect{projectIndex}.json"] = $$"""
            {
                "compilerOptions": {
                    "composite": true,
                    "outDir": "./target/",
                    {{compilerOptions}}
                },
                "files": [
                    "./indirect{{projectIndex}}/main.ts"
                ],
                "references": [
                    {
                    "path": "./tsconfig-src.json"
                    }
                ]
            }
            """,
            [$"/user/username/projects/myproject/indirect{projectIndex}/main.ts"] = "export const indirect = 1;",
        };
        return files;
    }
}

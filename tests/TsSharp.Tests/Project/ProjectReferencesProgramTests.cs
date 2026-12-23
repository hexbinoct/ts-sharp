// Ported from TypeScript v7.1.2: tsc/internal/project/projectreferencesprogram_test.go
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

public sealed class ProjectReferencesProgramTests
{
    [Fact]
    public void ProgramForReferencedProject()
    {
        var files = filesForReferencedProjectProgram(false);
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = (DocumentUri)"file:///user/username/projects/myproject/main/main.ts";
        session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/myproject/main/main.ts"], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var file = p.Program.GetSourceFileByPath((PathKey)"/user/username/projects/myproject/dependency/fns.ts");
        Assert.NotNull(file);
        var dtsFile = p.Program.GetSourceFileByPath((PathKey)"/user/username/projects/myproject/decls/fns.d.ts");
        Assert.Null(dtsFile);
    }

    [Fact]
    public void ProgramWithDisableSourceOfProjectReferenceRedirect()
    {
        var files = filesForReferencedProjectProgram(true);
        files["/user/username/projects/myproject/decls/fns.d.ts"] = """

            export declare function fn1(): void;
            export declare function fn2(): void;
            export declare function fn3(): void;
            export declare function fn4(): void;
            export declare function fn5(): void;

        """;
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = (DocumentUri)"file:///user/username/projects/myproject/main/main.ts";
        session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/myproject/main/main.ts"], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var file = p.Program.GetSourceFileByPath((PathKey)"/user/username/projects/myproject/dependency/fns.ts");
        Assert.Null(file);
        var dtsFile = p.Program.GetSourceFileByPath((PathKey)"/user/username/projects/myproject/decls/fns.d.ts");
        Assert.NotNull(dtsFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkWithIndexAndTypings()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferences(false, "");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkWithIndexAndTypingsWithPreserveSymlinks()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferences(true, "");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkWithIndexAndTypingsScopedPackage()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferences(false, "@issue/");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkWithIndexAndTypingsWithScopedPackagePreserveSymlinks()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferences(true, "@issue/");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkReferencingFromSubFolder()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferencesInSubfolder(false, "");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkReferencingFromSubFolderWithPreserveSymlinks()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferencesInSubfolder(true, "");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkReferencingFromSubFolderScopedPackage()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferencesInSubfolder(false, "@issue/");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkReferencingFromSubFolderWithScopedPackagePreserveSymlinks()
    {
        var (files, aTest, bFoo, bBar) = filesForSymlinkReferencesInSubfolder(true, "@issue/");
        var (session, _) = ProjectTestUtil.Setup(files);
        var snapshot = session.Snapshot();
        Assert.Empty(snapshot.ProjectCollection.Projects());

        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aTest));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aTest], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var projects = snapshot.ProjectCollection.Projects();
        var p = projects[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        var fooFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFoo));
        Assert.NotNull(fooFile);
        var barFile = p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bBar));
        Assert.NotNull(barFile);
    }

    [Fact]
    public void ReferencesThroughSymlinkWithDirectoryIndexSubpathIssue4373()
    {
        var (files, aIndex, bFile) = filesForDirectorySubpathSymlinkReferences("");
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aIndex));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aIndex], LanguageKind.TypeScript);

        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var p = snapshot.ProjectCollection.Projects()[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        // The import must redirect to source, so the source file is part of the program...
        Assert.NotNull(p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFile)));
        // ...and there must be no `TS2307: Cannot find module 'b/lib/File'` diagnostic.
        var diagnostics = p.Program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(aIndex)));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReferencesThroughSymlinkWithDirectoryIndexSubpathScopedPackage()
    {
        var (files, aIndex, bFile) = filesForDirectorySubpathSymlinkReferences("@issue/");
        var (session, _) = ProjectTestUtil.Setup(files);
        var uri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(aIndex));
        session.DidOpenFile(Context.Background, uri, 1, (string)files[aIndex], LanguageKind.TypeScript);

        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var p = snapshot.ProjectCollection.Projects()[0];
        Assert.Equal(ProjectKind.Configured, p.Kind);

        Assert.NotNull(p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(bFile)));
        var diagnostics = p.Program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), p.Program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(aIndex)));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void WhenNewFileIsAddedToReferencedProject()
    {
        var files = filesForReferencedProjectProgram(false);
        var (session, utils) = ProjectTestUtil.Setup(files);
        var uri = (DocumentUri)"file:///user/username/projects/myproject/main/main.ts";
        session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/myproject/main/main.ts"], LanguageKind.TypeScript);
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        var programBefore = snapshot.ProjectCollection.Projects()[0].Program;

        var err = utils.FS().WriteFile((RootedFilePath)"/user/username/projects/myproject/dependency/fns2.ts", "export const x = 2;");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Type = FileChangeType.Created,
                Uri = (DocumentUri)"file:///user/username/projects/myproject/dependency/fns2.ts",
            },
        });

        session.GetLanguageService(Context.Background, uri);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotSame(programBefore, snapshot.ProjectCollection.Projects()[0].Program);
    }

    [Fact]
    public void DroppedProjectReferenceDoesNotCrashOnLaterChangeToTheDroppedConfig()
    {
        // Regression test for https://github.com/microsoft/TypeScript/tsc/issues/3942.
        // A project reference dropped from a tsconfig used to leave a stale entry in
        // the referenced config's retainingProjects. When the referencing project was
        // later deleted and the referenced config subsequently changed, the stale entry
        // named a project that no longer existed, crashing markProjectsAffectedByConfigChanges.
        var files = new Dictionary<string, object>
        {
            ["/user/username/projects/myproject/main/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "composite": true
                },
                "references": [{ "path": "../dependency" }]
            }
            """,
            ["/user/username/projects/myproject/main/main.ts"] = """

                import { fn1 } from '../dependency/fns'
                fn1();

            """,
            ["/user/username/projects/myproject/dependency/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "composite": true
                }
            }
            """,
            ["/user/username/projects/myproject/dependency/fns.ts"] = """

                export function fn1() { }

            """,
            ["/user/username/projects/myproject/other/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "composite": true
                }
            }
            """,
            ["/user/username/projects/myproject/other/other.ts"] = "export const y = 1;",
        };

        var (session, utils) = ProjectTestUtil.Setup(files);

        var mainURI = (DocumentUri)"file:///user/username/projects/myproject/main/main.ts";
        var mainContent = (string)files["/user/username/projects/myproject/main/main.ts"];
        var otherURI = (DocumentUri)"file:///user/username/projects/myproject/other/other.ts";
        var otherContent = (string)files["/user/username/projects/myproject/other/other.ts"];

        // 1. Open main.ts. The main project's program resolves the `../dependency`
        //    project reference, so the dependency config's retainingProjects gains
        //    the main project path.
        session.DidOpenFile(Context.Background, mainURI, 1, mainContent, LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        var snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/dependency/tsconfig.json"));

        // 2. Remove the project reference from main/tsconfig.json and rebuild.
        //    The new program no longer references dependency.
        var err = utils.FS().WriteFile((RootedFilePath)"/user/username/projects/myproject/main/tsconfig.json", """
        {
            "compilerOptions": {
                "composite": true
            }
        }
        """);
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Type = FileChangeType.Changed,
                Uri = (DocumentUri)"file:///user/username/projects/myproject/main/tsconfig.json",
            },
        });
        session.GetLanguageService(Context.Background, mainURI);

        // 3. Close main.ts and open an unrelated file. Opening triggers cleanup of
        //    orphaned configured projects, deleting the main project.
        session.DidCloseFile(mainURI);
        session.DidOpenFile(Context.Background, otherURI, 1, otherContent, LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        snapshot = session.Snapshot();
        Assert.Null(snapshot.ProjectCollection.ConfiguredProject((PathKey)"/user/username/projects/myproject/main/tsconfig.json"));
        // Dropping the reference releases main from dependency's retainingProjects,
        // so the now-unreferenced dependency config is cleaned up and no stale entry
        // survives to crash a later config change.
        Assert.Null(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/dependency/tsconfig.json"));

        // 4. Change dependency/tsconfig.json and flush. This used to copy the stale
        //    retainingProjects into affectedProjects and crash
        //    markProjectsAffectedByConfigChanges loading the deleted main project.
        err = utils.FS().WriteFile((RootedFilePath)"/user/username/projects/myproject/dependency/tsconfig.json", """
        {
            "compilerOptions": {
                "composite": true,
                "strict": true
            }
        }
        """);
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Type = FileChangeType.Changed,
                Uri = (DocumentUri)"file:///user/username/projects/myproject/dependency/tsconfig.json",
            },
        });
        session.GetLanguageService(Context.Background, otherURI);
        session.WaitForBackgroundTasks();
    }

    private static Dictionary<string, object> filesForReferencedProjectProgram(bool disableSourceOfProjectReferenceRedirect)
    {
        return new Dictionary<string, object>
        {
            ["/user/username/projects/myproject/main/tsconfig.json"] = $$"""
            {
                "compilerOptions": {
                    "composite": true{{(ifElse(disableSourceOfProjectReferenceRedirect, """, "disableSourceOfProjectReferenceRedirect": true""", ""))}}
                },
                "references": [{ "path": "../dependency" }]
            }
            """,
            ["/user/username/projects/myproject/main/main.ts"] = """

                import {
                    fn1,
                    fn2,
                    fn3,
                    fn4,
                    fn5
                } from '../decls/fns'
                fn1();
                fn2();
                fn3();
                fn4();
                fn5();

            """,
            ["/user/username/projects/myproject/dependency/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "composite": true,
                    "declarationDir": "../decls"
                },
            }
            """,
            ["/user/username/projects/myproject/dependency/fns.ts"] = """

                export function fn1() { }
                export function fn2() { }
                export function fn3() { }
                export function fn4() { }
                export function fn5() { }

            """,
        };
    }

    private static (Dictionary<string, object> files, string aTest, string bFoo, string bBar) filesForSymlinkReferences(bool preserveSymlinks, string scope)
    {
        Dictionary<string, object> files = null;
        string aTest = "";
        string bFoo = "";
        string bBar = "";
        aTest = "/user/username/projects/myproject/packages/A/src/index.ts";
        bFoo = "/user/username/projects/myproject/packages/B/src/index.ts";
        bBar = "/user/username/projects/myproject/packages/B/src/bar.ts";
        files = new Dictionary<string, object>
        {
            ["/user/username/projects/myproject/packages/B/package.json"] = """
            {
                "main": "lib/index.js",
                "types": "lib/index.d.ts"
            }
            """,
            [aTest] = $$"""

                import { foo } from '{{scope}}b';
                import { bar } from '{{scope}}b/lib/bar';
                foo();
                bar();

            """,
            [bFoo] = "export function foo() { }",
            [bBar] = "export function bar() { }",
            [$"/user/username/projects/myproject/node_modules/{scope}b"] = MapFS.Symlink("/user/username/projects/myproject/packages/B"),
        };
        addConfigForPackage(files, "A", preserveSymlinks, new string[] { "../B" });
        addConfigForPackage(files, "B", preserveSymlinks, null);
        return (files, aTest, bFoo, bBar);
    }

    private static (Dictionary<string, object> files, string aTest, string bFoo, string bBar) filesForSymlinkReferencesInSubfolder(bool preserveSymlinks, string scope)
    {
        Dictionary<string, object> files = null;
        string aTest = "";
        string bFoo = "";
        string bBar = "";
        aTest = "/user/username/projects/myproject/packages/A/src/test.ts";
        bFoo = "/user/username/projects/myproject/packages/B/src/foo.ts";
        bBar = "/user/username/projects/myproject/packages/B/src/bar/foo.ts";
        files = new Dictionary<string, object>
        {
            ["/user/username/projects/myproject/packages/B/package.json"] = "{}",
            ["/user/username/projects/myproject/packages/A/src/test.ts"] = $$"""

                import { foo } from '{{scope}}b/lib/foo';
                import { bar } from '{{scope}}b/lib/bar/foo';
                foo();
                bar();

            """,
            [bFoo] = "export function foo() { }",
            [bBar] = "export function bar() { }",
            [$"/user/username/projects/myproject/node_modules/{scope}b"] = MapFS.Symlink("/user/username/projects/myproject/packages/B"),
        };
        addConfigForPackage(files, "A", preserveSymlinks, new string[] { "../B" });
        addConfigForPackage(files, "B", preserveSymlinks, null);
        return (files, aTest, bFoo, bBar);
    }

    private static (Dictionary<string, object> files, string aIndex, string bFile) filesForDirectorySubpathSymlinkReferences(string scope)
    {
        Dictionary<string, object> files = null;
        string aIndex = "";
        string bFile = "";
        aIndex = "/user/username/projects/myproject/packages/a/src/index.ts";
        bFile = "/user/username/projects/myproject/packages/b/src/File/index.ts";
        files = new Dictionary<string, object>
        {
            ["/user/username/projects/myproject/packages/b/package.json"] = """
            {
                "main": "lib/index.js",
                "types": "lib/index.d.ts"
            }
            """,
            [aIndex] = $$"""

                import { helper } from "{{scope}}b/lib/File";
                export const result: number = helper();

            """,
            [bFile] = "export function helper(): number { return 1; }",
            [$"/user/username/projects/myproject/node_modules/{scope}b"] = MapFS.Symlink("/user/username/projects/myproject/packages/b"),
        };
        addConfigForPackage(files, "a", false, new string[] { "../b" });
        addConfigForPackage(files, "b", false, null);
        return (files, aIndex, bFile);
    }

    private static void addConfigForPackage(Dictionary<string, object> files, string packageName, bool preserveSymlinks, string[] references)
    {
        var compilerOptions = new Dictionary<string, object>
        {
            ["outDir"] = "lib",
            ["rootDir"] = "src",
            ["composite"] = true,
        };
        if (preserveSymlinks)
        {
            compilerOptions["preserveSymlinks"] = true;
        }
        Dictionary<string, object>[] referencesToAdd = [];
        foreach (var @ref in references ?? [])
        {
            referencesToAdd = [.. referencesToAdd, new Dictionary<string, object>
            {
                ["path"] = @ref,
            }];
        }
        files[$"/user/username/projects/myproject/packages/{packageName}/tsconfig.json"] = CoreUtil.StringifyJson(new Dictionary<string, object>
        {
            ["compilerOptions"] = compilerOptions,
            ["include"] = new string[] { "src" },
            ["references"] = referencesToAdd,
        }, "    ", "  ").Item1;
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/project/project_test.go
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

public sealed class ProjectTests
{
    // filterDiagnosticsByURI returns all PublishDiagnostics calls matching the given URI,
    // starting from the given index.
    private static (Context Ctx, PublishDiagnosticsParams Params)[] filterDiagnosticsByURI((Context Ctx, PublishDiagnosticsParams Params)[] calls, DocumentUri uri, int from)
    {
        (Context Ctx, PublishDiagnosticsParams Params)[] result = [];
        for (int i = from; i < calls.Length; i++)
        {
            if (calls[i].Params.Uri == uri)
            {
                result = [.. result, calls[i]];
            }
        }
        return result;
    }

    // These tests explicitly verify ProgramUpdateKind using subtests with shared helpers.
    public sealed class ProjectProgramUpdateKindTests
    {
        // Use the default session setup for tests.
        [Fact]
        public void NewFilesOnInitialBuild()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = "{}",
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            var snapshot = session.Snapshot();
            var configured = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal(ProgramUpdateKind.NewFiles, configured.ProgramUpdateKind);
        }

        [Fact]
        public void ClonedOnSingleFileChange()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = "{}",
                ["/src/index.ts"] = "console.log('Hello');",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.DidChangeFile((DocumentUri)"file:///src/index.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
            {
                Partial = new TextDocumentContentChangePartial { Text = "\n", Range = new Range { Start = new Position { Line = 0, Character = 20 }, End = new Position { Line = 0, Character = 20 } } },
            } });
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            var snapshot = session.Snapshot();
            var configured = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal(ProgramUpdateKind.Cloned, configured.ProgramUpdateKind);
        }

        [Fact]
        public void ClonedOnChangeToFileWithUnchangedSyntheticImports()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """{"compilerOptions": {"module": "esnext", "moduleResolution": "bundler", "jsx": "react-jsx", "importHelpers": true, "noEmit": true}}""",
                ["/src/index.tsx"] = "export const a = <div />;",
                ["/src/node_modules/react/package.json"] = """{"name": "react", "version": "1.0.0"}""",
                ["/src/node_modules/react/jsx-runtime.d.ts"] = "export declare function jsx(...args: any[]): any;\ndeclare global { namespace JSX { interface IntrinsicElements { [name: string]: any } } }",
                ["/src/node_modules/tslib/package.json"] = """{"name": "tslib", "version": "1.0.0", "types": "tslib.d.ts"}""",
                ["/src/node_modules/tslib/tslib.d.ts"] = "export {};",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            var uri = (DocumentUri)"file:///src/index.tsx";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.tsx"], LanguageKind.TypeScriptReact);
            session.GetLanguageService(Context.Background, uri);

            Func<int, string, Program> change = (int version, string text) =>
            {
                session.DidChangeFile(uri, version, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
                {
                    WholeDocument = new TextDocumentContentChangeWholeDocument { Text = text },
                } });
                var ls = session.GetLanguageService(Context.Background, uri);
                return ls.GetProgram();
            };
            Func<ProgramUpdateKind> updateKind = () => session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json").ProgramUpdateKind;

            var program = change(2, "export const a = <span />;");
            Assert.Equal(ProgramUpdateKind.Cloned, updateKind());
            var file = program.GetSourceFile((RootedFilePath)"/src/index.tsx");
            var (_, jsxSpecifier) = program.GetJSXRuntimeImportSpecifier(file.PathKey());
            Assert.Same(file, AstUtil.GetSourceFileOfNode(jsxSpecifier));
            Assert.Same(file, AstUtil.GetSourceFileOfNode(program.GetImportHelpersImportSpecifier(file.PathKey())));
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), file));

            change(3, "/** @jsxImportSource preact */\nexport const a = <span />;");
            Assert.True(updateKind() != ProgramUpdateKind.Cloned);
        }

        [Fact]
        public void CompilerOptionsUpdateInferredProject()
        {
            const string fileName = "/src/index.ts";
            var (session, _) = ProjectTestUtil.Setup(new Dictionary<string, object>
            {
                [fileName] = "export const x = 1;",
            });
            var uri = (DocumentUri)((DocumentUri)("file://" + fileName));
            session.DidOpenFile(Context.Background, uri, 1, "export const x = 1;", LanguageKind.TypeScript);
            var oldProject = session.Snapshot().ProjectCollection.InferredProject();
            Assert.NotNull(oldProject);
            var oldProgram = oldProject.Program;
            Assert.Equal(Tristate.TSUnknown, oldProgram.Options().Strict);

            session.DidChangeCompilerOptionsForInferredProjects(Context.Background, new CompilerOptions
            {
                NoLib = Tristate.TSTrue,
                Strict = Tristate.TSTrue,
            });
            session.GetLanguageService(Context.Background, uri);

            var updatedProject = session.Snapshot().ProjectCollection.InferredProject();
            Assert.NotNull(updatedProject);
            Assert.Equal(Tristate.TSTrue, updatedProject.CommandLine.CompilerOptions().Strict);
            Assert.NotSame(oldProgram, updatedProject.Program);
            Assert.Equal(Tristate.TSTrue, updatedProject.Program.Options().Strict);
            Assert.Equal(Tristate.TSUnknown, oldProgram.Options().Strict);
        }

        [Fact]
        public void NewFilesWhenImportResolutionModeChanges()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """
                {
                    "compilerOptions":{"module":"preserve","moduleResolution":"bundler","noEmit":true},
                    "files":["index.ts"]
                }
                """,
                ["/src/index.ts"] = """
                import type { Value } from "pkg" with { "resolution-mode": "require" };
                const value: Value = { mode: "require" };
                """,
                ["/src/node_modules/pkg/package.json"] = """
                {
                    "name": "pkg",
                    "version": "1.0.0",
                    "exports": {
                        ".": {
                            "import": "./index.mjs",
                            "require": "./index.js"
                        }
                    }
                }
                """,
                ["/src/node_modules/pkg/index.d.mts"] = """export interface Value { mode: "import" }""",
                ["/src/node_modules/pkg/index.d.ts"] = """export interface Value { mode: "require" }""",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            var uri = (DocumentUri)"file:///src/index.ts";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/src/index.ts")));

            session.DidChangeFile(uri, 2, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
            {
                WholeDocument = new TextDocumentContentChangeWholeDocument
                {
                    Text = """
                    import type { Value } from "pkg" with { "resolution-mode": "import" };
                    const value: Value = { mode: "require" };
                    """,
                },
            } });
            ls = session.GetLanguageService(Context.Background, uri);
            program = ls.GetProgram();
            var diags = program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/src/index.ts"));
            Assert.Single(diags);
            Assert.Equal(Diagnostics.Type_0_is_not_assignable_to_type_1.Code(), diags[0].Code());

            var configured = session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal(ProgramUpdateKind.NewFiles, configured.ProgramUpdateKind);
        }

        [Fact]
        public void SameFileNamesOnConfigChangeWithoutRootChanges()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """{"compilerOptions": {"strict": true}}""",
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            var err = utils.FS().WriteFile((RootedFilePath)"/src/tsconfig.json", """{"compilerOptions": {"strict": false}}""");
            Assert.Null(err);
            session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///src/tsconfig.json", Type = FileChangeType.Changed } });
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            var snapshot = session.Snapshot();
            var configured = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal(ProgramUpdateKind.SameFileNames, configured.ProgramUpdateKind);
        }

        [Fact]
        public void NewFilesOnRootAddition()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = "{}",
                ["/src/index.ts"] = "export {}",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            var content = "export const y = 2;";
            var err = utils.FS().WriteFile((RootedFilePath)"/src/newfile.ts", content);
            Assert.Null(err);
            session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///src/newfile.ts", Type = FileChangeType.Created } });
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/newfile.ts", 1, content, LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/newfile.ts");
            var snapshot = session.Snapshot();
            var configured = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal(ProgramUpdateKind.NewFiles, configured.ProgramUpdateKind);
        }

        [Fact]
        public void SameFileNamesWhenAddingAnUnresolvableImportWithMultiFileChange()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = "{}",
                ["/src/index.ts"] = "export const x = 1;",
                ["/src/other.ts"] = "export const z = 3;",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            // Change index.ts to add an unresolvable import
            session.DidChangeFile((DocumentUri)"file:///src/index.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
            {
                Partial = new TextDocumentContentChangePartial { Text = "\nimport \"./does-not-exist\";\n", Range = new Range { Start = new Position { Line = 0, Character = 0 }, End = new Position { Line = 0, Character = 0 } } },
            } });
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            var snapshot = session.Snapshot();
            var configured = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal(ProgramUpdateKind.SameFileNames, configured.ProgramUpdateKind);
        }
    }

    [Fact]
    public void CommandLineWithTypingsFilesIsResetOnCommandLineChange()
    {
        var files = new Dictionary<string, object>
        {
            ["/user/username/projects/project1/app.js"] = "",
            ["/user/username/projects/project1/package.json"] = """{"name":"p1","dependencies":{"jquery":"^3.1.0"}}""",
            ["/user/username/projects/project2/app.js"] = "",
        };

        var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
        {
            PackageToFile = new Dictionary<string, string>
            {
                // Provide typings content to be installed for jquery so ATA actually installs something
                ["jquery"] = "declare const $: { x: number }",
            },
        });

        // 1) Open an inferred project file that triggers ATA
        var uri1 = (DocumentUri)"file:///user/username/projects/project1/app.js";
        session.DidOpenFile(Context.Background, uri1, 1, (string)files["/user/username/projects/project1/app.js"], LanguageKind.JavaScript);

        // 2) Wait for ATA/background tasks to finish, then get a language service for the first file
        session.WaitForBackgroundTasks();
        // Sanity check: ensure ATA performed at least one install
        var npmCalls = utils.NpmExecutor().NpmInstallCalls();
        Assert.True(npmCalls.Length > 0, "expected at least one npm install call from ATA");
        session.GetLanguageService(Context.Background, uri1);

        // 3) Open another inferred project file
        var uri2 = (DocumentUri)"file:///user/username/projects/project2/app.js";
        session.DidOpenFile(Context.Background, uri2, 1, "", LanguageKind.JavaScript);

        // 4) Get a language service for the second file
        //    If commandLineWithTypingsFiles was not reset, the new program command line
        //    won't include the newly opened file and this will fail.
        session.GetLanguageService(Context.Background, uri2);
    }

    [Fact]
    public void InferredProjectRebuiltTwiceInOneSnapshotAfterTypingsInstallDoesNotCrash()
    {
        // Reproduces the nil-command-line crash in (*Program).SingleThreaded (issue #3873).
        //
        // `getCommandLineWithTypingsFiles` memoizes `commandLineWithTypingsFiles` behind a
        // `sync.Once`. When `CommandLine` (or the inferred roots) change, the cached value is
        // reset to nil but the `Once` is NOT reset. `Project.Clone()` produces a fresh `Once`,
        // so the first mutation of a project within a snapshot normally clears the staleness.
        // But if the *same* in-snapshot clone has its program built, then its roots change, then
        // its program is built again, the second build hits a consumed `Once` and reads the nil
        // cached value, passing a nil command line to `compiler.NewProgram`.
        //
        // This sequence is produced within a single snapshot by `DidRequestFile`'s
        // build -> cleanupInferredProject -> build path, when:
        //   1. the inferred project has installed typings (so the `Once` path is taken), and
        //   2. a pending content change marks the inferred project dirty (forcing build #1), and
        //   3. a pending tsconfig creation moves another open file out of the inferred project,
        //      so `cleanupInferredProject` changes the inferred roots between the two builds.
        var files = new Dictionary<string, object>
        {
            ["/user/username/projects/project1/a.js"] = "",
            ["/user/username/projects/project1/package.json"] = """{"name":"p1","dependencies":{"jquery":"^3.1.0"}}""",
            ["/user/username/projects/project1/b.ts"] = "export const y = 1;",
        };

        var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
        {
            PackageToFile = new Dictionary<string, string>
            {
                ["jquery"] = "declare const $: { x: number }",
            },
        });

        var aURI = (DocumentUri)"file:///user/username/projects/project1/a.js";
        var bURI = (DocumentUri)"file:///user/username/projects/project1/b.ts";

        // 1) Open the file that triggers ATA, plus another file that joins the inferred project.
        session.DidOpenFile(Context.Background, aURI, 1, "", LanguageKind.JavaScript);
        session.DidOpenFile(Context.Background, bURI, 1, (string)files["/user/username/projects/project1/b.ts"], LanguageKind.TypeScript);

        // 2) Let ATA install jquery typings, then build the inferred program so its
        //    typings files are populated.
        session.WaitForBackgroundTasks();
        var npmCalls = utils.NpmExecutor().NpmInstallCalls();
        Assert.True(npmCalls.Length > 0, "expected at least one npm install call from ATA");
        session.GetLanguageService(Context.Background, aURI);

        // 3) Queue two pending changes that will be flushed together in the next snapshot:
        //    - a content change to a.js (marks the inferred project dirty -> first program build)
        //    - creation of a tsconfig.json that captures b.ts (moves it out of the inferred
        //      project, so cleanupInferredProject shrinks the inferred roots between builds).
        session.DidChangeFile(aURI, 2, new TextDocumentContentChangePartialOrWholeDocument[]
        {
            new TextDocumentContentChangePartialOrWholeDocument { WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "// changed" } },
        });
        var err = utils.FS().WriteFile((RootedFilePath)"/user/username/projects/project1/tsconfig.json", """{"compilerOptions":{},"files":["b.ts"]}""");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Type = FileChangeType.Created,
                Uri = (DocumentUri)"file:///user/username/projects/project1/tsconfig.json",
            },
        });

        // 4) Flush the pending changes and the request in a single snapshot. With the bug,
        //    the inferred project's program is built, its roots change, and it is rebuilt with
        //    a nil command line, panicking in (*Program).SingleThreaded.
        session.GetLanguageService(Context.Background, aURI);
    }

    public sealed class PushDiagnosticsTests
    {
        [Fact]
        public void PublishesProgramDiagnosticsOnInitialProgramCreation()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """{"compilerOptions": {"baseUrl": "."}}""",
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");

            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            Assert.True(calls.Length > 0, "expected at least one PublishDiagnostics call");

            // Find the call for tsconfig.json
            (Context Ctx, PublishDiagnosticsParams Params) tsconfigCall = default;
            for (int i = 0; i < calls.Length; i++)
            {
                if (calls[i].Params.Uri == (DocumentUri)"file:///src/tsconfig.json")
                {
                    tsconfigCall = calls[i];
                    break;
                }
            }
            Assert.NotNull(tsconfigCall.Params);
            Assert.True(tsconfigCall.Params.Diagnostics.Length > 0, "expected at least one diagnostic");
        }

        [Fact]
        public void PublishesConfigParsingDiagnosticsOnInitialProgramCreation()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "target": "nope"
                    }
                }
                """,
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");

            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            var tsconfigCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", 0);
            Assert.True(tsconfigCalls.Length > 0, "expected PublishDiagnostics call for tsconfig.json");
            var lastTsconfigCall = tsconfigCalls[tsconfigCalls.Length - 1];

            var expectedMessage = "Argument for '--target' option must be:";
            Assert.True(Array.Exists(lastTsconfigCall.Params.Diagnostics, diag => diag.Message.AsString().Contains(expectedMessage, StringComparison.Ordinal)), $"expected invalid target diagnostic on tsconfig.json, got: {lastTsconfigCall.Params.Diagnostics}");
        }

        [Fact]
        public void ClearsDiagnosticsWhenProjectIsRemoved()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """{"compilerOptions": {"baseUrl": "."}}""",
                ["/src/index.ts"] = "export const x = 1;",
                ["/src2/tsconfig.json"] = """{"compilerOptions": {}}""",
                ["/src2/index.ts"] = "export const y = 2;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            // Open a file in a different project to trigger cleanup of the first
            session.DidCloseFile((DocumentUri)"file:///src/index.ts");
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src2/index.ts", 1, (string)files["/src2/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src2/index.ts");
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            // Should have at least one call for the first project with diagnostics,
            // and one clearing it after switching projects
            (Context Ctx, PublishDiagnosticsParams Params)[] firstProjectCalls = [];
            for (int i = 0; i < calls.Length; i++)
            {
                if (calls[i].Params.Uri == (DocumentUri)"file:///src/tsconfig.json")
                {
                    firstProjectCalls = [.. firstProjectCalls, calls[i]];
                }
            }
            Assert.True(firstProjectCalls.Length >= 2, "expected at least 2 PublishDiagnostics calls for first project");
            // Last call should clear diagnostics
            var lastCall = firstProjectCalls[firstProjectCalls.Length - 1];
            Assert.Empty(lastCall.Params.Diagnostics);
        }

        [Fact]
        public void UpdatesDiagnosticsWhenProgramChanges()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """{"compilerOptions": {"baseUrl": "."}}""",
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            var initialCallCount = utils.Client().PublishDiagnosticsCalls().Length;

            // Change the tsconfig to remove baseUrl
            var err = utils.FS().WriteFile((RootedFilePath)"/src/tsconfig.json", """{"compilerOptions": {}}""");
            Assert.Null(err);
            session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///src/tsconfig.json", Type = FileChangeType.Changed } });
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            Assert.True(calls.Length > initialCallCount, "expected additional PublishDiagnostics call after change");

            // Find the last call for tsconfig.json
            (Context Ctx, PublishDiagnosticsParams Params) lastTsconfigCall = default;
            for (int i = calls.Length - 1; i >= 0; i--)
            {
                if (calls[i].Params.Uri == (DocumentUri)"file:///src/tsconfig.json")
                {
                    lastTsconfigCall = calls[i];
                    break;
                }
            }
            Assert.NotNull(lastTsconfigCall.Params);
            // After fixing the error, there should be no program diagnostics
            Assert.Empty(lastTsconfigCall.Params.Diagnostics);
        }

        [Fact]
        public void UpdatesDiagnosticsWhenAConfigFileChangesOnDiskWithNoFollowUpRequest()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """{"compilerOptions": {}}""",
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            var callsBeforeChange = utils.Client().PublishDiagnosticsCalls().Length;

            // Editors do not attach the language server to JSON documents, so a config file
            // edit only reaches the session through the file watcher. Config file diagnostics
            // are pushed, so they must be republished without waiting for a client request.
            Assert.Null(utils.FS().WriteFile((RootedFilePath)"/src/tsconfig.json", """{"compilerOptions": {"target": "nope"}}"""));
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Uri = (DocumentUri)"file:///src/tsconfig.json", Type = FileChangeType.Changed },
            });
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            var tsconfigCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", callsBeforeChange);
            Assert.True(tsconfigCalls.Length > 0, "expected PublishDiagnostics call for tsconfig.json after watched file change");
            var lastTsconfigCall = tsconfigCalls[tsconfigCalls.Length - 1];

            var expectedMessage = "Argument for '--target' option must be:";
            Assert.True(Array.Exists(lastTsconfigCall.Params.Diagnostics, diag => diag.Message.AsString().Contains(expectedMessage, StringComparison.Ordinal)), $"expected invalid target diagnostic on tsconfig.json, got: {lastTsconfigCall.Params.Diagnostics}");
        }

        [Fact]
        public void DoesNotPublishForInferredProjects()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/index.ts"] = "let x: number = 'not a number';",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            // Should not have any calls since inferred projects don't have tsconfig.json
            Assert.Empty(calls);
        }

        [Fact]
        public void DoesNotPublishWhenValidationIsDisabled()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "target": "nope"
                    }
                }
                """,
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            var prefs = UserPreferences.Default;
            prefs = prefs with { ValidateEnabled = Tristate.TSFalse };
            session.Configure(prefs);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            foreach (var call in calls)
            {
                Assert.Empty(call.Params.Diagnostics);
            }
        }

        [Fact]
        public void ClearsDiagnosticsWhenValidationIsDisabled()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "target": "nope"
                    }
                }
                """,
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            var tsconfigCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", 0);
            Assert.True(tsconfigCalls.Length > 0, "expected initial PublishDiagnostics call for tsconfig.json");
            Assert.True(tsconfigCalls[tsconfigCalls.Length - 1].Params.Diagnostics.Length > 0, "expected initial diagnostics");

            var prefs = UserPreferences.Default;
            prefs = prefs with { ValidateEnabled = Tristate.TSFalse };
            session.Configure(prefs);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
            session.WaitForBackgroundTasks();

            calls = utils.Client().PublishDiagnosticsCalls();
            tsconfigCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", calls.Length - 1);
            if (tsconfigCalls.Length == 0)
            {
                tsconfigCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", 0);
            }
            var lastTsconfigCall = tsconfigCalls[tsconfigCalls.Length - 1];
            Assert.Empty(lastTsconfigCall.Params.Diagnostics);
        }

        [Fact]
        public void PublishesGlobalDiagnosticsAfterChecking()
        {
            // Use a target/lib that does not include Disposable, then write code that needs it.
            // This triggers a deferred "Cannot find global type 'Disposable'" global diagnostic
            // during checking, which should be accumulated and published on the tsconfig URI.
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "target": "es2020"
                    }
                }
                """,
                ["/src/index.ts"] = """
                export function f() {
                    using x = { [Symbol.dispose]() {} };
                }
                """,
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            // Request semantic diagnostics to trigger checking, which triggers the global type resolvers.
            var ls = session.GetLanguageService(ProjectTestUtil.WithRequestID(Context.Background), (DocumentUri)"file:///src/index.ts");
            // Drain background tasks from DidOpenFile (publishProgramDiagnostics, etc.)
            // before triggering global diagnostics, to avoid racing with publishGlobalDiagnostics.
            session.WaitForBackgroundTasks();

            for (int i = 0; i < 2; i++)
            {
                var program = ls.GetProgram();
                var file = program.GetSourceFile((RootedFilePath)"/src/index.ts");
                var diags = program.GetSemanticDiagnostics(CoreUtil.WithCheckerLifetime(ProjectTestUtil.WithRequestID(Context.Background), CheckerLifetime.Diagnostics), file);
                Assert.True(diags.Length > 0);
                foreach (var diag in diags)
                {
                    Assert.Same(file, diag.File());
                }

                var (report, err) = ls.ProvideDiagnostics(CoreUtil.WithCheckerLifetime(ProjectTestUtil.WithRequestID(Context.Background), CheckerLifetime.Diagnostics), (DocumentUri)"file:///src/index.ts");
                Assert.Null(err);
                Assert.NotNull(report.FullDocumentDiagnosticReport);
                var hasSourceDiag = false;
                foreach (var diag in report.FullDocumentDiagnosticReport.Items)
                {
                    Assert.False(diag.Message.AsString().Contains("Cannot find global", StringComparison.Ordinal), "global diagnostic should only be published on tsconfig.json");
                    if (diag.Code?.Integer == 2550)
                    {
                        hasSourceDiag = true;
                    }
                }
                Assert.True(hasSourceDiag, "expected the source diagnostic about Symbol.dispose");
            }
            // Enqueue global diagnostics publishing (normally done by the LSP server after each request).
            session.EnqueuePublishGlobalDiagnostics();
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            // Find the last call for tsconfig.json
            (Context Ctx, PublishDiagnosticsParams Params) lastTsconfigCall = default;
            for (int i = calls.Length - 1; i >= 0; i--)
            {
                if (calls[i].Params.Uri == (DocumentUri)"file:///src/tsconfig.json")
                {
                    lastTsconfigCall = calls[i];
                    break;
                }
            }
            Assert.NotNull(lastTsconfigCall.Params);
            // Should have global diagnostics (e.g., Cannot find global type 'Disposable')
            var hasGlobalDiag = false;
            foreach (var diag in lastTsconfigCall.Params.Diagnostics)
            {
                if (diag.Message.AsString().Contains("Cannot find global", StringComparison.Ordinal))
                {
                    hasGlobalDiag = true;
                    break;
                }
            }
            Assert.True(hasGlobalDiag, $"expected a 'Cannot find global' diagnostic on tsconfig.json, got: {lastTsconfigCall.Params.Diagnostics}");
        }

        /* SETUP
        foreach (var checkFirst in new bool[] { false, true })
        {
            var name = ifElse(checkFirst, "query globals after semantic checking", "query globals before semantic checking");
            // name
            {
                DocumentUri uri = (DocumentUri)"file:///src/repro.ts";
                const string source = """
                type Json = string | Json[];
                type Parsed<T> = T extends object ? { [K in keyof T]: Parsed<T[K]> } : T;
                declare function wrap<T>(value: T): Parsed<T>;
                export const value = wrap({ items: [] as Json[] });
                """;
                var files = new Dictionary<string, object>
                {
                    ["/src/tsconfig.json"] = """{"compilerOptions":{"strict":true,"noEmit":true}}""",
                    ["/src/repro.ts"] = source,
                };
                var ctx = Context.Background;
                var (session, utils) = ProjectTestUtil.Setup(files);
                session.DidOpenFile(ctx, uri, 1, source, LanguageKind.TypeScript);
                var service = session.GetLanguageService(ProjectTestUtil.WithRequestID(ctx), uri);
                session.WaitForBackgroundTasks();

                Builder output = new();
                Action<string, object> record = (string caption, object value) =>
                {
                    var (data, marshalErr) = json.MarshalIndent(value, "", "  ");
                    Assert.Null(marshalErr);
                    fmt.Fprintf(output, "// %s\n%s\n\n", caption, data);
                };
                Action check = () =>
                {
                    var (report, diagnosticsErr) = service.ProvideDiagnostics(CoreUtil.WithCheckerLifetime(ProjectTestUtil.WithRequestID(ctx), CheckerLifetime.Diagnostics), uri);
                    Assert.Null(diagnosticsErr);
                    record("Document diagnostics", report.FullDocumentDiagnosticReport);
                };
                if (checkFirst)
                {
                    check();
                }
                for (int i = 0; i < 2; i++)
                {
                    var before = utils.Client().PublishDiagnosticsCalls().Length;
                    var (hover, err) = service.ProvideHover(ProjectTestUtil.WithRequestID(ctx), new HoverParams
                    {
                        TextDocument = new TextDocumentIdentifier { Uri = uri },
                        Position = new Position { Line = 3, Character = 14 },
                    });
                    Assert.Null(err);
                    record("Hover on value", hover.Hover);
                    session.EnqueuePublishGlobalDiagnostics();
                    session.WaitForBackgroundTasks();
                    var published = new PublishDiagnosticsParams[0];
                    foreach (var call in utils.Client().PublishDiagnosticsCalls()[before..])
                    {
                        published = [.. published, call.Params];
                    }
                    record("Published after hover", published);
                }
                check();
                baseline.Run(name.Replace(" ", "-", StringComparison.Ordinal) + ".jsonc", output.String(), new Options { Subfolder = "project" });
            }
        }
        */
        [Fact]
        public void CleansTsconfigDiagnosticsAfterTSFilesCloseAndRestoresThemAfterTSFileIsReopened()
        {
            var files = new Dictionary<string, object>
            {
                ["/src/tsconfig.json"] = """{"compilerOptions": {"baseUrl": "."}}""",
                ["/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            var uri = (DocumentUri)"file:///src/index.ts";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, uri);
            session.WaitForBackgroundTasks();

            var calls = utils.Client().PublishDiagnosticsCalls();
            var tsconfigCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", 0);
            Assert.True(tsconfigCalls.Length > 0, "expected PublishDiagnostics call for tsconfig.json after opening file");
            Assert.Single(tsconfigCalls[0].Params.Diagnostics);

            var callsBeforeClose = calls.Length;

            session.DidCloseFile(uri);
            session.WaitForBackgroundTasks();

            // Cleans up diagnostics after close
            calls = utils.Client().PublishDiagnosticsCalls();
            var clearCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", callsBeforeClose);
            Assert.True(clearCalls.Length > 0, "expected PublishDiagnostics call for tsconfig.json after project close");
            var lastClearCall = clearCalls[clearCalls.Length - 1];
            Assert.Empty(lastClearCall.Params.Diagnostics);

            var callsBeforeReopen = calls.Length;

            session.DidOpenFile(Context.Background, uri, 2, (string)files["/src/index.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, uri);
            session.WaitForBackgroundTasks();

            // Restores diagnostics after reopen
            calls = utils.Client().PublishDiagnosticsCalls();
            var reopenedCalls = filterDiagnosticsByURI(calls, (DocumentUri)"file:///src/tsconfig.json", callsBeforeReopen);
            Assert.True(reopenedCalls.Length > 0, "expected PublishDiagnostics call for tsconfig.json after reopening file");
            var lastReopenedCall = reopenedCalls[reopenedCalls.Length - 1];
            Assert.Single(lastReopenedCall.Params.Diagnostics);
        }
    }

    public sealed class DisplayNameTests
    {
        [Fact]
        public void ConfiguredProjectReturnsRelativeConfigPath()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/tsconfig.json"] = "{}",
                ["/home/projects/index.ts"] = "export const x = 1;",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/index.ts", 1, "export const x = 1;", LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/index.ts");

            var snapshot = session.Snapshot();
            var configured = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal("tsconfig.json", configured.DisplayName((RootedDirectoryPath)"/home/projects"));
        }

        [Fact]
        public void ConfiguredProjectWithNestedConfig()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/sub/tsconfig.json"] = "{}",
                ["/home/projects/sub/index.ts"] = "export const x = 1;",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/sub/index.ts", 1, "export const x = 1;", LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/sub/index.ts");

            var snapshot = session.Snapshot();
            var configured = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/sub/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal("sub/tsconfig.json", configured.DisplayName((RootedDirectoryPath)"/home/projects"));
        }

        [Fact]
        public void ConfiguredProjectPreservesConfigPathCasing()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/Project/tsconfig.json"] = "{}",
                ["/home/projects/Project/index.ts"] = "export const x = 1;",
            };
            var (session, _) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/Project/index.ts", 1, "export const x = 1;", LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/Project/index.ts");

            var configured = session.Snapshot().ProjectCollection.ConfiguredProject((PathKey)"/home/projects/project/tsconfig.json");
            Assert.NotNull(configured);
            Assert.Equal("Project/tsconfig.json", configured.DisplayName((RootedDirectoryPath)"/home/projects"));
        }

        [Fact]
        public void InferredProjectReturnsDirectoryBaseName()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/index.ts"] = "export const x = 1;",
            };
            var (session, _) = ProjectTestUtil.SetupWithOptions(files, new SessionOptions
            {
                CurrentDirectory = (RootedDirectoryPath)"/home/projects",
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                PositionEncoding = PositionEncodingKind.UTF8,
                WatchEnabled = true,
                LoggingEnabled = true,
                PushDiagnosticsEnabled = true,
            });
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/index.ts", 1, "export const x = 1;", LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/index.ts");

            var snapshot = session.Snapshot();
            var inferred = snapshot.ProjectCollection.InferredProject();
            Assert.NotNull(inferred);
            var name = inferred.DisplayName((RootedDirectoryPath)"/home");
            Assert.Equal("projects", name);
        }
    }

    public sealed class ProgressNotificationsTests
    {
        [Fact]
        public void EmitsProgressForConfiguredProjectLoading()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/tsconfig.json"] = "{}",
                ["/home/projects/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/index.ts", 1, "export const x = 1;", LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/index.ts");

            var startCalls = utils.Client().ProgressStartCalls();
            var finishCalls = utils.Client().ProgressFinishCalls();

            Assert.True(startCalls.Length > 0, "expected at least one ProgressStart call");
            Assert.True(finishCalls.Length > 0, "expected at least one ProgressFinish call");

            var foundProjectStart = false;
            foreach (var call in startCalls)
            {
                if (call.Message == Diagnostics.Project_0)
                {
                    foundProjectStart = true;
                    break;
                }
            }
            Assert.True(foundProjectStart, "expected ProgressStart with Project_0 message");

            var foundProjectFinish = false;
            foreach (var call in finishCalls)
            {
                if (call.Message == Diagnostics.Project_0)
                {
                    foundProjectFinish = true;
                    break;
                }
            }
            Assert.True(foundProjectFinish, "expected ProgressFinish with Project_0 message");
        }

        [Fact]
        public void EmitsProgressForInferredProjectLoading()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/index.ts", 1, "export const x = 1;", LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/index.ts");

            var startCalls = utils.Client().ProgressStartCalls();
            var finishCalls = utils.Client().ProgressFinishCalls();

            Assert.True(startCalls.Length > 0, "expected at least one ProgressStart call");
            Assert.True(finishCalls.Length > 0, "expected at least one ProgressFinish call");

            var foundProjectStart = false;
            foreach (var call in startCalls)
            {
                if (call.Message == Diagnostics.Project_0)
                {
                    foundProjectStart = true;
                    break;
                }
            }
            Assert.True(foundProjectStart, "expected ProgressStart with Project_0 message");
        }

        [Fact]
        public void EachStartHasAMatchingFinish()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/tsconfig.json"] = "{}",
                ["/home/projects/a.ts"] = "export const a = 1;",
                ["/home/projects/b.ts"] = "export const b = 2;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/a.ts", 1, "export const a = 1;", LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/a.ts");

            var startCalls = utils.Client().ProgressStartCalls();
            var finishCalls = utils.Client().ProgressFinishCalls();

            var starts = 0;
            var finishes = 0;
            foreach (var call in startCalls)
            {
                if (call.Message == Diagnostics.Project_0)
                {
                    starts++;
                }
            }
            foreach (var call in finishCalls)
            {
                if (call.Message == Diagnostics.Project_0)
                {
                    finishes++;
                }
            }
            Assert.Equal(finishes, starts);
        }
    }
}

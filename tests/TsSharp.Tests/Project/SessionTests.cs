// Ported from TypeScript v7.1.2: tsc/internal/project/session_test.go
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

public sealed class SessionTests
{
    private static Dictionary<string, object> defaultFiles => new Dictionary<string, object>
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
    };

    public sealed class DidOpenFileTests
    {
        [Fact]
        public void CreateConfiguredProject()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);
            var snapshot = session.Snapshot();
            Assert.Empty(snapshot.ProjectCollection.Projects());

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            snapshot = session.Snapshot();
            Assert.Single(snapshot.ProjectCollection.Projects());

            var configuredProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json");
            Assert.NotNull(configuredProject);

            // Get language service to access the program
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
            Assert.Equal("export const x = 1;", program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts").Text());
        }

        [Fact]
        public void CreateInferredProject()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/config.ts", 1, (string)defaultFiles["/home/projects/TS/p1/config.ts"], LanguageKind.TypeScript);

            // Find tsconfig, load, notice config.ts is not included, create inferred project
            var snapshot = session.Snapshot();
            Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);

            // Should have both configured project (for tsconfig.json) and inferred project
            var configuredProject = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/home/projects/ts/p1/tsconfig.json");
            var inferredProject = snapshot.ProjectCollection.InferredProject();
            Assert.NotNull(configuredProject);
            Assert.NotNull(inferredProject);
        }

        [Fact]
        public void InferredProjectForInMemoryFiles()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/config.ts", 1, (string)defaultFiles["/home/projects/TS/p1/config.ts"], LanguageKind.TypeScript);
            session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "x", LanguageKind.TypeScript);
            session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-2", 1, "y", LanguageKind.TypeScript);

            var snapshot = session.Snapshot();

            Assert.Single(snapshot.ProjectCollection.Projects());
            Assert.NotNull(snapshot.ProjectCollection.InferredProject());
        }

        [Fact]
        public void InferredProjectJSFile()
        {
            var jsFiles = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/index.js"] = """import { x } from "./x";""",
            };
            var (session, _) = ProjectTestUtil.Setup(jsFiles);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.js", 1, (string)jsFiles["/home/projects/TS/p1/index.js"], LanguageKind.JavaScript);

            var snapshot = session.Snapshot();
            Assert.Single(snapshot.ProjectCollection.Projects());

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.js");
            var program = ls.GetProgram();
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/index.js"));
        }

        [Fact]
        public void InferredProjectExtensionlessFile()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/script"] = "const x = 1;",
            };
            var (session, _) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/script", 1, (string)files["/home/projects/TS/p1/script"], (LanguageKind)"plaintext");

            var snapshot = session.Snapshot();
            Assert.Single(snapshot.ProjectCollection.Projects());
            Assert.NotNull(snapshot.ProjectCollection.InferredProject());

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/script");
            var program = ls.GetProgram();
            var file = program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/script");
            Assert.NotNull(file);
            Assert.Equal(ScriptKind.TS, file.ScriptKind);
        }
    }

    [Fact]
    public void WatchChangeAndDidOpenInSameBatchRebuildsProgram()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "strict": true
                }
            }
            """,
            ["/home/projects/TS/p1/src/a.ts"] = "export const a = 1;\n",
            ["/home/projects/TS/p1/src/b.ts"] = "export const b = 1;\n",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);
        var oldContent = (string)files["/home/projects/TS/p1/src/a.ts"];

        // Open b.ts to create the project; a.ts is included via tsconfig.
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/b.ts", 1, (string)files["/home/projects/TS/p1/src/b.ts"], LanguageKind.TypeScript);

        // Verify a.ts is in the program with the original content.
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/b.ts");
        Assert.Equal(oldContent, ls.GetProgram().GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/a.ts").Text());

        // Modify a.ts on disk (simulate a build tool or git checkout).
        var newContent = "export const a = 2;\nexport const extra = true;\n";
        var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/a.ts", newContent);
        Assert.Null(err);

        // Queue a watch event for the disk change (not flushed yet).
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent { Type = FileChangeType.Changed, Uri = (DocumentUri)"file:///home/projects/TS/p1/src/a.ts" },
        });

        // Open a.ts in the editor—flushes both watch event and didOpen together.
        // Before the fix, processChanges would discard the watch event,
        // leaving the project with a stale SourceFile and a mismatched line map.
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/a.ts", 1, newContent, LanguageKind.TypeScript);

        // The program's SourceFile must reflect the overlay (new) content.
        ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/a.ts");
        Assert.Equal(newContent, ls.GetProgram().GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/a.ts").Text());
    }

    public sealed class DidChangeFileTests
    {
        [Fact]
        public void UpdateFileAndProgram()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
            var programBefore = lsBefore.GetProgram();

            session.DidChangeFile((DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument
                {
                    Partial = new TextDocumentContentChangePartial
                    {
                        Range = new Range
                        {
                            Start = new Position
                            {
                                Line = 0,
                                Character = 17,
                            },
                            End = new Position
                            {
                                Line = 0,
                                Character = 18,
                            },
                        },
                        Text = "2",
                    },
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
            var programAfter = lsAfter.GetProgram();

            // Program should change due to the file content change
            Assert.NotSame(programBefore, programAfter);
            Assert.Equal("export const x = 2;", programAfter.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts").Text());
        }

        [Fact]
        public void UpdateUntitledFile()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);

            session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "let x = 1;", LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"untitled:Untitled-1");
            var programBefore = lsBefore.GetProgram();
            var untitledFileName = ((DocumentUri)"untitled:Untitled-1").FileName();
            Assert.Equal("let x = 1;", programBefore.GetSourceFile(untitledFileName).Text());

            session.DidChangeFile((DocumentUri)"untitled:Untitled-1", 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument
                {
                    Partial = new TextDocumentContentChangePartial
                    {
                        Range = new Range
                        {
                            Start = new Position
                            {
                                Line = 0,
                                Character = 8,
                            },
                            End = new Position
                            {
                                Line = 0,
                                Character = 9,
                            },
                        },
                        Text = "2",
                    },
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"untitled:Untitled-1");
            var programAfter = lsAfter.GetProgram();

            Assert.NotSame(programBefore, programAfter);
            Assert.Equal("let x = 2;", programAfter.GetSourceFile(untitledFileName).Text());
        }

        [Fact]
        public void UnchangedSourceFilesAreReused()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
            var programBefore = lsBefore.GetProgram();
            var indexFileBefore = programBefore.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts");

            session.DidChangeFile((DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument
                {
                    Partial = new TextDocumentContentChangePartial
                    {
                        Range = new Range
                        {
                            Start = new Position
                            {
                                Line = 0,
                                Character = 0,
                            },
                            End = new Position
                            {
                                Line = 0,
                                Character = 0,
                            },
                        },
                        Text = ";",
                    },
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
            var programAfter = lsAfter.GetProgram();

            // Unchanged file should be reused
            Assert.Same(indexFileBefore, programAfter.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
        }

        [Fact]
        public void ChangeCanPullInNewFiles()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            files["/home/projects/TS/p1/y.ts"] = "export const y = 2;";
            var (session, _) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            // Verify y.ts is not initially in the program
            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programBefore = lsBefore.GetProgram();
            Assert.Null(programBefore.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/y.ts"));

            session.DidChangeFile((DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument
                {
                    Partial = new TextDocumentContentChangePartial
                    {
                        Range = new Range
                        {
                            Start = new Position
                            {
                                Line = 0,
                                Character = 0,
                            },
                            End = new Position
                            {
                                Line = 0,
                                Character = 0,
                            },
                        },
                        Text = "import { y } from \"../y\";\\n",
                    },
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programAfter = lsAfter.GetProgram();

            // y.ts should now be included in the program
            Assert.NotNull(programAfter.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/y.ts"));
        }

        [Fact]
        public void SingleFileChangeFollowedByConfigChangeReloadsProgram()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            files["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true
                },
                "include": ["src/index.ts"]
            }
            """;
            var (session, utils) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programBefore = lsBefore.GetProgram();
            Assert.Equal(2, programBefore.GetSourceFiles().Length);

            session.DidChangeFile((DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument
                {
                    Partial = new TextDocumentContentChangePartial
                    {
                        Range = new Range
                        {
                            Start = new Position
                            {
                                Line = 0,
                                Character = 0,
                            },
                            End = new Position
                            {
                                Line = 0,
                                Character = 0,
                            },
                        },
                        Text = "\n",
                    },
                },
            });

            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/tsconfig.json", """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true
                },
                "include": ["./**/*"]
            }
            """);
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Changed,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/tsconfig.json",
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programAfter = lsAfter.GetProgram();
            Assert.Equal(3, programAfter.GetSourceFiles().Length);
        }
    }

    public sealed class DidCloseFileTests
    {
        public sealed class ConfiguredProjectsTests
        {
            [Fact]
            public void DeleteAFileCloseItRecreateIt()
            {
                var files = new Dictionary<string, object>(defaultFiles);
                var (session, utils) = ProjectTestUtil.Setup(files);

                session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)files["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

                Assert.Null(utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/x.ts"));

                session.DidCloseFile((DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
                var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
                var program = ls.GetProgram();
                Assert.Null(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));

                var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts", "");
                Assert.Null(err);

                session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, "", LanguageKind.TypeScript);

                ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
                program = ls.GetProgram();
                Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
                Assert.Equal("", program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts").Text());
            }
        }

        public sealed class InferredProjectsTests
        {
            [Fact]
            public void DeleteAFileCloseItRecreateIt()
            {
                var files = new Dictionary<string, object>(defaultFiles);
                files.Remove("/home/projects/TS/p1/tsconfig.json");
                var (session, utils) = ProjectTestUtil.Setup(files);

                session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)files["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

                var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/x.ts");
                Assert.Null(err);

                session.DidCloseFile((DocumentUri)"file:///home/projects/TS/p1/src/x.ts");

                var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
                var program = ls.GetProgram();
                Assert.Null(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));

                err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts", "");
                Assert.Null(err);

                session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, "", LanguageKind.TypeScript);

                ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
                program = ls.GetProgram();
                Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
                Assert.Equal("", program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts").Text());
            }

            [Fact]
            public void CloseUntitledFile()
            {
                var (session, _) = ProjectTestUtil.Setup(defaultFiles);

                session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "let x = 1;", LanguageKind.TypeScript);
                session.DidCloseFile((DocumentUri)"untitled:Untitled-1");
                session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-2", 1, "", LanguageKind.TypeScript);
            }
        }
    }

    public sealed class DidSaveFileTests
    {
        [Fact]
        public void SaveEventFirst()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var snapshot = session.Snapshot();
            Assert.Equal((ulong)1, snapshot.ID());

            session.DidSaveFile((DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Changed,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts",
                },
            });

            session.WaitForBackgroundTasks();
            snapshot = session.Snapshot();
            // We didn't need a snapshot change, but the session overlays should be updated.
            Assert.Equal((ulong)1, snapshot.ID());

            // Open another file to force a snapshot update so we can see the changes.
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);
            snapshot = session.Snapshot();
            Assert.True(snapshot.GetFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts").MatchesDiskText());
        }

        [Fact]
        public void WatchEventFirst()
        {
            var (session, _) = ProjectTestUtil.Setup(defaultFiles);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var snapshot = session.Snapshot();
            Assert.Equal((ulong)1, snapshot.ID());

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Changed,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts",
                },
            });
            session.DidSaveFile((DocumentUri)"file:///home/projects/TS/p1/src/index.ts");

            session.WaitForBackgroundTasks();
            snapshot = session.Snapshot();
            // We didn't need a snapshot change, but the session overlays should be updated.
            Assert.Equal((ulong)1, snapshot.ID());

            // Open another file to force a snapshot update so we can see the changes.
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);
            snapshot = session.Snapshot();
            Assert.True(snapshot.GetFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts").MatchesDiskText());
        }

        [Fact]
        public void CreatedWatchEventComparesOverlayWithDiskInEitherOrder()
        {
            foreach (var saveFirst in new bool[] { true, false })
            {
                
                if (saveFirst)
                {
                }
                // name
                {
                    var (session, utils) = ProjectTestUtil.Setup(defaultFiles);
                    DocumentUri uri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts";
                    var overlayContent = (string)defaultFiles["/home/projects/TS/p1/src/index.ts"];
                    session.DidOpenFile(Context.Background, uri, 1, overlayContent, LanguageKind.TypeScript);
                    Assert.Null(utils.FS().WriteFile(uri.FileName(), "const disk = true;"));

                    Action watch = () => session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Type = FileChangeType.Created, Uri = uri } });
                    if (saveFirst)
                    {
                        session.DidSaveFile(uri);
                        watch();
                    }
                    else
                    {
                        watch();
                        session.DidSaveFile(uri);
                    }

                    session.WaitForBackgroundTasks();
                    session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)defaultFiles["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);
                    var file = session.Snapshot().GetFile(uri.FileName());
                    Assert.Equal(overlayContent, file.Content());
                    Assert.False(file.MatchesDiskText());
                }
            }
        }
    }

    public sealed class SourceFileSharingTests
    {
        [Fact]
        public void ProjectsWithSimilarOptionsShareSourceFiles()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            files["/home/projects/TS/p2/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true,
                    "noCheck": true
                }
            }
            """;
            files["/home/projects/TS/p2/src/index.ts"] = """import { x } from "../../p1/src/x";""";
            var (session, _) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p2/src/index.ts", 1, (string)files["/home/projects/TS/p2/src/index.ts"], LanguageKind.TypeScript);

            var snapshot = session.Snapshot();
            Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);

            var ls1 = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program1 = ls1.GetProgram();

            var ls2 = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p2/src/index.ts");
            var program2 = ls2.GetProgram();

            Assert.Same(program2.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"), program1.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
        }

        [Fact]
        public void ProjectsWithDifferentOptionsDoNotShareSourceFiles()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            files["/home/projects/TS/p2/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "module": "nodenext",
                    "strict": true,
                    "moduleDetection": "auto"
                },
                "include": ["src"]
            }
            """;
            files["/home/projects/TS/p2/src/index.ts"] = """import { x } from "../../p1/src/x";""";
            var (session, _) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p2/src/index.ts", 1, (string)files["/home/projects/TS/p2/src/index.ts"], LanguageKind.TypeScript);

            var snapshot = session.Snapshot();
            Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);

            var ls1 = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program1 = ls1.GetProgram();

            var ls2 = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p2/src/index.ts");
            var program2 = ls2.GetProgram();

            var x1 = program1.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts");
            var x2 = program2.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts");
            Assert.True(x1 != null && x2 != null);
            Assert.NotSame(x2, x1);
        }
    }

    public sealed class DidChangeWatchedFilesTests
    {
        [Fact]
        public void ChangeOpenFile()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            var (session, utils) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)files["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programBefore = lsBefore.GetProgram();

            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts", "export const x = 2;");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Changed,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts",
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            // Program should remain the same since the file is open and changes are handled through DidChangeTextDocument
            Assert.Same(lsAfter.GetProgram(), programBefore);
        }

        [Fact]
        public void ChangeClosedProgramFile()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            var (session, utils) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programBefore = lsBefore.GetProgram();

            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts", "export const x = 2;");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Changed,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts",
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            Assert.NotSame(programBefore, lsAfter.GetProgram());
        }

        [Fact]
        public void CreateClosedProgramFileReloadsContentAtomicSave()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            var (session, utils) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programBefore = lsBefore.GetProgram();

            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts", "export const x = 2;");
            Assert.Null(err);

            // Simulate atomic save / rename where watcher reports Created (type 1)
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts",
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            Assert.NotSame(programBefore, lsAfter.GetProgram());
            var srcX = lsAfter.GetProgram().GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts");
            Assert.NotNull(srcX);
            Assert.Equal("export const x = 2;", srcX.Text());
        }

        [Fact]
        public void AtomicSaveSequenceWithTempFileReloadsContent()
        {
            var files = new Dictionary<string, object>(defaultFiles);
            var (session, utils) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var programBefore = lsBefore.GetProgram();

            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts", "export const x = 42;");
            Assert.Null(err);

            // Sequence sent by editors like VS Code on atomic save: tmp create -> target create -> tmp delete
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts.tmp",
                },
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts",
                },
                new FileEvent
                {
                    Type = FileChangeType.Deleted,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts.tmp",
                },
            });

            var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            Assert.NotSame(programBefore, lsAfter.GetProgram());
            var srcX = lsAfter.GetProgram().GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts");
            Assert.NotNull(srcX);
            Assert.Equal("export const x = 42;", srcX.Text());
        }

        [Fact]
        public void ChangeProgramFileNotInTsconfigRootFiles()
        {
            foreach (var workspaceDir in new string[] { "/", "/home/projects/TS/p1", "/somewhere/else/entirely" })
            {
                // "workspaceDir="+strings.ReplaceAll(workspaceDir, "/", "_")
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
                            "files": ["src/index.ts"]
                        }
                        """,
                        ["/home/projects/TS/p1/src/index.ts"] = """import { x } from "../../x";""",
                        ["/home/projects/TS/x.ts"] = "export const x = 1;",
                    };

                    var (session, utils) = ProjectTestUtil.SetupWithOptions(files, new SessionOptions
                    {
                        CurrentDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(workspaceDir),
                        DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                        TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
                        PositionEncoding = PositionEncodingKind.UTF8,
                        WatchEnabled = true,
                        LoggingEnabled = true,
                    });
                    session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
                    var lsBefore = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
                    var programBefore = lsBefore.GetProgram();
                    session.WaitForBackgroundTasks();

                    Assert.True(utils.WatchesFile("/home/projects/TS/x.ts"));

                    var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/x.ts", "export const x = 2;");
                    Assert.Null(err);

                    session.DidChangeWatchedFiles(new FileEvent[]
                    {
                        new FileEvent
                        {
                            Type = FileChangeType.Changed,
                            Uri = (DocumentUri)"file:///home/projects/TS/x.ts",
                        },
                    });

                    var lsAfter = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
                    Assert.NotSame(programBefore, lsAfter.GetProgram());
                }
            }
        }

        [Fact]
        public void ChangeConfigFile()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true,
                        "strict": false
                    }
                }
                """,
                ["/home/projects/TS/p1/src/x.ts"] = "export declare const x: number | undefined;",
                ["/home/projects/TS/p1/src/index.ts"] = """

                import { x } from "./x";
                let y: number = x;
                """,
            };

            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/tsconfig.json", """
            {
                "compilerOptions": {
                    "noLib": false,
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
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/tsconfig.json",
                },
            });

            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
        }

        [Fact]
        public void DeleteExplicitlyIncludedFile()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true
                    },
                    "files": ["src/index.ts", "src/x.ts"]
                }
                """,
                ["/home/projects/TS/p1/src/x.ts"] = "export declare const x: number | undefined;",
                ["/home/projects/TS/p1/src/index.ts"] = """import { x } from "./x";""",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/x.ts");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Deleted,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/x.ts",
                },
            });

            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            // File name is still in the command line, was explicitly included
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
            Assert.Null(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));

            // Open file to trigger cleanup
            session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
            var snapshot = session.Snapshot();
            Assert.Null(snapshot.GetFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts"));
        }

        [Fact]
        public void DeleteWildcardIncludedFile()
        {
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
                ["/home/projects/TS/p1/src/index.ts"] = "let x = 2;",
                ["/home/projects/TS/p1/src/x.ts"] = "let y = x;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts", 1, (string)files["/home/projects/TS/p1/src/x.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
            var program = ls.GetProgram();
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts")));

            var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/index.ts");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Deleted,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts",
                },
            });

            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/x.ts");
            program = ls.GetProgram();
            // File name is gone from the command line, was originally included via wildcard
            Assert.False(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/x.ts")));

            // Open file to trigger cleanup
            session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
            var snapshot = session.Snapshot();
            Assert.Null(snapshot.GetFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
        }

        [Fact]
        public void DeleteDirectoryWithWildcardIncludedFiles()
        {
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
                ["/home/projects/TS/p1/src/index.ts"] = """import { x } from "./sub/x";""",
                ["/home/projects/TS/p1/src/sub/x.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/sub/x.ts"));
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            // Delete the entire subdirectory from the file system.
            var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/sub");
            Assert.Null(err);

            // When a directory is deleted, the client typically sends a single deletion
            // event for the directory itself. Because the registered glob pattern includes
            // file extensions (e.g. **/*.{ts,...}), the directory path does not match
            // and the event is filtered out, so the server is never notified.
            // Simulate this by sending a delete event for the directory URI.
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Deleted,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/sub",
                },
            });

            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            // The directory was deleted, so the file should no longer be in the program.
            Assert.False(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/sub/x.ts"));
            // The import should now be an error since the module is missing.
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
        }

        [Fact]
        public void DeleteDirectoryWithProgramOnlyFiles()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true
                    },
                    "files": ["src/index.ts"]
                }
                """,
                ["/home/projects/TS/p1/src/index.ts"] = """import { x } from "./sub/x";""",
                ["/home/projects/TS/p1/src/sub/x.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
            // x.ts is not in "files" but is pulled in via the import.
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/sub/x.ts"));
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            // Delete the entire subdirectory from the file system.
            var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/src/sub");
            Assert.Null(err);

            // Send a delete event for the directory URI.
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Deleted,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/sub",
                },
            });

            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            // The directory was deleted, so the file should no longer be resolvable.
            Assert.Null(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/sub/x.ts"));
            // The import should now be an error since the module is missing.
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
        }

        [Fact]
        public void DeleteSiblingFolderSchedulesDiagnosticsRefresh()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true
                    },
                    "files": ["index.ts"]
                }
                """,
                ["/home/projects/TS/p1/index.ts"] = """
                import { content } from "./f/content";

                export const value = content;
                """,
                ["/home/projects/TS/p1/f/content.ts"] = "export const content = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            var contentURI = (DocumentUri)"file:///home/projects/TS/p1/f/content.ts";
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts", 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);
            session.DidOpenFile(Context.Background, contentURI, 1, (string)files["/home/projects/TS/p1/f/content.ts"], LanguageKind.TypeScript);

            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts");
            session.WaitForBackgroundTasks();

            var baselineRefreshCount = utils.Client().RefreshDiagnosticsCalls().Length;

            var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/f");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Deleted,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/f",
                },
            });
            session.DidCloseFile(contentURI);
            session.WaitForBackgroundTasks();

            var refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.True(refreshCount > baselineRefreshCount, $"expected RefreshDiagnostics to be called after deleting /home/projects/TS/p1/f, got {refreshCount} calls (baseline {baselineRefreshCount})");
        }

        [Fact]
        public void DeleteSiblingFolderSchedulesDiagnosticsRefreshAfterOpeningThirdFile()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true
                    },
                    "files": ["index.ts", "third.ts"]
                }
                """,
                ["/home/projects/TS/p1/index.ts"] = """
                import { content } from "./f/content";

                export const value = content;
                """,
                ["/home/projects/TS/p1/f/content.ts"] = "export const content = 1;",
                ["/home/projects/TS/p1/third.ts"] = "export const third = 3;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            var contentURI = (DocumentUri)"file:///home/projects/TS/p1/f/content.ts";
            var thirdURI = (DocumentUri)"file:///home/projects/TS/p1/third.ts";
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts", 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);
            session.DidOpenFile(Context.Background, contentURI, 1, (string)files["/home/projects/TS/p1/f/content.ts"], LanguageKind.TypeScript);

            session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts");
            session.WaitForBackgroundTasks();

            var baselineRefreshCount = utils.Client().RefreshDiagnosticsCalls().Length;

            var err = utils.FS().Remove((RootedPath)"/home/projects/TS/p1/f");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Deleted,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/f",
                },
            });
            session.DidOpenFile(Context.Background, thirdURI, 1, (string)files["/home/projects/TS/p1/third.ts"], LanguageKind.TypeScript);
            session.WaitForBackgroundTasks();

            var refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.True(refreshCount > baselineRefreshCount, $"expected RefreshDiagnostics to be called after deleting /home/projects/TS/p1/f and opening /home/projects/TS/p1/third.ts, got {refreshCount} calls (baseline {baselineRefreshCount})");
        }

        [Fact]
        public void CreateExplicitlyIncludedFile()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true
                    },
                    "files": ["src/index.ts", "src/y.ts"]
                }
                """,
                ["/home/projects/TS/p1/src/index.ts"] = """import { y } from "./y";""",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();

            // Initially should have an error because y.ts is missing
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            // Add the missing file
            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/y.ts", "export const y = 1;");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/y.ts",
                },
            });

            // Error should be resolved
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/y.ts"));
        }

        [Fact]
        public void CreateFailedLookupLocation()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true
                    },
                    "files": ["src/index.ts"]
                }
                """,
                ["/home/projects/TS/p1/src/index.ts"] = """import { z } from "./z";""",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();

            // Initially should have an error because z.ts is missing
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            // Add a new file through failed lookup watch
            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/z.ts", "export const z = 1;");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/z.ts",
                },
            });

            // Error should be resolved and the new file should be included in the program
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/z.ts"));
        }

        [Fact]
        public void CreateWildcardIncludedFile()
        {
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
                ["/home/projects/TS/p1/src/index.ts"] = "a;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();

            // Initially should have an error because declaration for 'a' is missing
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            // Add a new file through wildcard watch
            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/a.ts", "const a = 1;");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/a.ts",
                },
            });

            // Error should be resolved and the new file should be included in the program
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/a.ts"));
        }

        [Fact]
        public void IrrelevantExtensionChangesAreFilteredOut()
        {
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
                ["/home/projects/TS/p1/src/index.ts"] = "export const x = 1;",
                ["/home/projects/TS/p1/src/data.txt"] = "some text",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
            var oldProgram = program;

            // Modify an irrelevant file and send change/create events for files with
            // extensions that are not relevant to TypeScript compilation.
            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/data.txt", "updated text");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Changed,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/data.txt",
                },
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/styles.css",
                },
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/image.png",
                },
            });

            // The program should not have been rebuilt since all events had irrelevant extensions.
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            Assert.Same(oldProgram, program);
        }

        [Fact]
        public void PnpmInstallLinksLocalPackage()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/pnpm/pnpm-workspace.yaml"] = """
                packages:
                - 'packages/*'
                """,
                ["/home/projects/pnpm/packages/alpha/package.json"] = """{ "name": "@repo/alpha", "main": "index.ts" }""",
                ["/home/projects/pnpm/packages/alpha/tsconfig.json"] = """
                {
                    "compilerOptions": { "noLib": true, "composite": true }
                }
                """,
                ["/home/projects/pnpm/packages/alpha/index.ts"] = "export const alpha = 1;",
                ["/home/projects/pnpm/packages/beta/package.json"] = """{ "name": "@repo/beta" }""",
                ["/home/projects/pnpm/packages/beta/tsconfig.json"] = """
                {
                    "compilerOptions": { "noLib": true }
                }
                """,
                ["/home/projects/pnpm/packages/beta/index.ts"] = """import { alpha } from "@repo/alpha";""",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/pnpm/packages/beta/index.ts", 1, (string)files["/home/projects/pnpm/packages/beta/index.ts"], LanguageKind.TypeScript);

            // Before pnpm install: the import is unresolved because node_modules/@repo/alpha doesn't exist.
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/pnpm/packages/beta/index.ts");
            var program = ls.GetProgram();
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/pnpm/packages/beta/index.ts")));

            // Simulate pnpm install: create a symlink from beta's node_modules/@repo/alpha to packages/alpha.
            var mapFS = (MapFS)utils.FsFromFileMap().FSys();
            var err = mapFS.MkdirAll("home/projects/pnpm/packages/beta/node_modules/@repo", FileMode.ModePerm);
            Assert.Null(err);
            mapFS.AddSymlink("home/projects/pnpm/packages/beta/node_modules/@repo/alpha", "home/projects/pnpm/packages/alpha");

            // Fire watch events mimicking what VS Code sends for a pnpm install.
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/pnpm/packages/beta/node_modules" },
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/pnpm/packages/beta/node_modules/%40repo" },
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/pnpm/packages/beta/node_modules/%40repo/alpha" },
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/pnpm/pnpm-lock.yaml" },
                new FileEvent { Type = FileChangeType.Changed, Uri = (DocumentUri)"file:///home/projects/pnpm/packages/beta/node_modules/.bin/tsc" },
                new FileEvent { Type = FileChangeType.Changed, Uri = (DocumentUri)"file:///home/projects/pnpm/packages/beta/node_modules/.bin/tsserver" },
            });

            // After pnpm install: the import should resolve.
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/pnpm/packages/beta/index.ts");
            program = ls.GetProgram();
            var diags = program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/pnpm/packages/beta/index.ts"));
            foreach (var d in diags)
            {
                log($"diagnostic: {d}");
            }
            Assert.Empty(diags);
        }

        [Fact]
        public void SymlinkedNodeModulesPackageJsonChangeInvalidatesResolution()
        {
            // Set up a project that imports a symlinked node_modules package.
            // The package resolves via "main" in package.json to dist/index.js.
            var files = new Dictionary<string, object>
            {
                ["/home/projects/myproject/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true,
                        "module": "nodenext",
                        "moduleResolution": "nodenext"
                    },
                    "files": ["src/index.ts"]
                }
                """,
                ["/home/projects/myproject/src/index.ts"] = """import { foo } from "mylib";""",
                // The real package lives as a sibling directory
                ["/home/projects/mylib/package.json"] = """
                {
                    "name": "mylib",
                    "main": "dist/index.js"
                }
                """,
                ["/home/projects/mylib/dist/index.js"] = "exports.foo = function() { return 1; };",
                ["/home/projects/mylib/dist/index.d.ts"] = "export declare function foo(): number;",
                // node_modules/mylib is a symlink to the sibling
                ["/home/projects/myproject/node_modules/mylib"] = MapFS.Symlink("/home/projects/mylib"),
            };

            var (session, utils) = ProjectTestUtil.SetupWithOptions(files, new SessionOptions
            {
                CurrentDirectory = (RootedDirectoryPath)"/home/projects/myproject",
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
                PositionEncoding = PositionEncodingKind.UTF8,
                WatchEnabled = true,
                LoggingEnabled = true,
            });
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/myproject/src/index.ts", 1, (string)files["/home/projects/myproject/src/index.ts"], LanguageKind.TypeScript);

            // Initial state: import resolves successfully via package.json main -> dist/index.d.ts
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/myproject/src/index.ts");
            var program = ls.GetProgram();
            session.WaitForBackgroundTasks();
            var diags = program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/myproject/src/index.ts"));
            foreach (var d in diags)
            {
                log($"initial diagnostic: {d}");
            }
            Assert.Empty(diags);

            // Assert: watched file globs cover the realpath of package.json and dist/index.d.ts.
            // With a workspace dir set, watchers use RelativePattern with a base URI.
            Assert.True(utils.WatchesFile("/home/projects/mylib/package.json"), "realpath of package.json should be watched");
            Assert.True(utils.WatchesFile("/home/projects/mylib/dist/index.d.ts"), "realpath of dist/index.d.ts should be watched");

            // Edit package.json to remove "main" field
            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/mylib/package.json", """
            {
                "name": "mylib"
            }
            """);
            Assert.Null(err);

            // Fire watch event for the realpath of the changed package.json.
            // A real editor would fire this for the realpath since it watches realpaths.
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Changed,
                    Uri = (DocumentUri)"file:///home/projects/mylib/package.json",
                },
            });

            // After removing "main" from package.json, the import should no longer resolve.
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/myproject/src/index.ts");
            program = ls.GetProgram();
            diags = program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/myproject/src/index.ts"));
            Assert.True(diags.Length > 0, "import should fail after removing main from package.json");
        }

        [Fact]
        public void CreateFileInNonExistentDirectory()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true
                    },
                    "files": ["src/index.ts"]
                }
                """,
                ["/home/projects/TS/p1/src/index.ts"] = """import { helper } from "./lib/helper";""",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            // Initially should have an error because lib/helper.ts doesn't exist
            // and src/lib/ directory doesn't exist either.
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();
            Assert.Single(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));

            // Create the directory and file.
            var err = utils.FS().WriteFile((RootedFilePath)"/home/projects/TS/p1/src/lib/helper.ts", "export const helper = 1;");
            Assert.Null(err);

            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/lib/helper.ts",
                },
            });

            // Error should be resolved.
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            Assert.Empty(program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts")));
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/lib/helper.ts"));
        }

        [Fact]
        public void CreateSymlinkDirectoryMatchingIncludePattern()
        {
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
                ["/home/projects/TS/p1/src/index.ts"] = "export const x = 1;",
                ["/home/projects/TS/shared/utils.ts"] = """export const util = "hello";""",
                ["/home/projects/TS/shared/helpers.ts"] = "export const helper = 42;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            var program = ls.GetProgram();

            // Initially, project only has the one file in src/.
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
            Assert.False(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/linked/utils.ts"));
            Assert.False(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/linked/helpers.ts"));

            // Create a symlink directory inside src/ that points to the shared directory.
            var mapFS = (MapFS)utils.FsFromFileMap().FSys();
            mapFS.AddSymlink("home/projects/TS/p1/src/linked", "home/projects/TS/shared");

            // Send directory creation event (what VS Code sends when a symlink directory appears).
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent
                {
                    Type = FileChangeType.Created,
                    Uri = (DocumentUri)"file:///home/projects/TS/p1/src/linked",
                },
            });

            // After the symlink directory is created, the files inside it should be
            // picked up by the wildcard include pattern.
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            program = ls.GetProgram();
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/index.ts"));
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/linked/utils.ts"));
            Assert.True(program.CommandLine().ParsedConfig.FileNames.Contains((RootedFilePath)"/home/projects/TS/p1/src/linked/helpers.ts"));
        }

        [Fact]
        public void SkipsIrrelevantExtensions()
        {
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {},
                    "include": ["src"]
                }
                """,
                ["/home/projects/TS/p1/src/index.ts"] = "export const x = 1;",
            };
            var (session, utils) = ProjectTestUtil.Setup(files);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);
            session.WaitForBackgroundTasks();

            var baselineRefreshCount = utils.Client().RefreshDiagnosticsCalls().Length;

            // Scenario A: irrelevant .svg
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/icon.svg" },
            });
            session.WaitForBackgroundTasks();
            var refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.Equal(baselineRefreshCount, refreshCount);

            // Scenario B: relevant .ts
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/src/new.ts" },
            });
            session.WaitForBackgroundTasks();
            refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.True(refreshCount > baselineRefreshCount, "relevant .ts should trigger refresh");
            baselineRefreshCount = refreshCount;

            // Scenario C: tsconfig.json
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Type = FileChangeType.Changed, Uri = (DocumentUri)"file:///home/projects/TS/p1/tsconfig.json" },
            });
            session.WaitForBackgroundTasks();
            refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.True(refreshCount > baselineRefreshCount, "tsconfig.json should trigger refresh");
            baselineRefreshCount = refreshCount;

            // Scenario D: directory creation (no extension)
            var mapFS = (MapFS)utils.FsFromFileMap().FSys();
            Assert.Null(mapFS.MkdirAll("home/projects/TS/p1/node_modules/@types", FileMode.ModePerm));
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/node_modules/@types" },
            });
            session.WaitForBackgroundTasks();
            refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.True(refreshCount > baselineRefreshCount, "directory change should trigger refresh");
            baselineRefreshCount = refreshCount;

            // Scenario E: mixed batch
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/icon.png" },
                new FileEvent { Type = FileChangeType.Changed, Uri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts" },
            });
            session.WaitForBackgroundTasks();
            refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.True(refreshCount > baselineRefreshCount, "mixed batch with relevant file should trigger refresh");
            baselineRefreshCount = refreshCount;

            // Scenario F: package install noise
            session.DidChangeWatchedFiles(new FileEvent[]
            {
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/node_modules/pkg/LICENSE" },
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/README.md" },
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/LICENSE.txt" },
                new FileEvent { Type = FileChangeType.Created, Uri = (DocumentUri)"file:///home/projects/TS/p1/style.css" },
            });
            session.WaitForBackgroundTasks();
            refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.Equal(baselineRefreshCount, refreshCount);
        }
    }

    [Fact]
    public void RefreshesCodeLensesAndInlayHintsWhenRelevantUserPreferencesChange()
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = "{}",
            ["/src/index.ts"] = "export const x = 1;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");

        session.Configure(UserPreferences.Default);
        // Change user preferences for code lens and inlay hints.
        var newPrefs = session.Config();
        newPrefs = newPrefs with { CodeLensUserPreferences = newPrefs.CodeLensUserPreferences with { ReferencesCodeLensEnabled = Tristate.TSTrue } };
        newPrefs = newPrefs with { InlayHintsPreferences = newPrefs.InlayHintsPreferences with { IncludeInlayFunctionLikeReturnTypeHints = Tristate.TSTrue } };

        session.Configure(newPrefs);

        var codeLensRefreshCalls = utils.Client().RefreshCodeLensCalls();
        var inlayHintsRefreshCalls = utils.Client().RefreshInlayHintsCalls();
        Assert.Single(codeLensRefreshCalls);
        Assert.Single(inlayHintsRefreshCalls);
    }

    [Fact]
    public void SetsLocaleWhenConfigured()
    {
        var (session, utils) = ProjectTestUtil.Setup(new Dictionary<string, object>());
        var prefs = UserPreferences.Default;
        prefs = prefs with { Locale = "fr" };

        session.Configure(prefs);

        var setLocaleCalls = utils.Client().SetLocaleCalls();
        Assert.Single(setLocaleCalls);
        Assert.Equal("fr", setLocaleCalls[0]);
    }

    [Fact]
    public void LocaleChangeInvalidatesPrograms()
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = "{}",
            ["/src/index.ts"] = "export const x = 1;",
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        using var defer1 = defer(session.Close);
        var ctx = Context.Background;
        var uri = (DocumentUri)"file:///src/index.ts";
        var configPath = (PathKey)"/src/tsconfig.json";
        session.DidOpenFile(ctx, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, uri);
        var initialProgram = session.Snapshot().ProjectCollection.ConfiguredProject(configPath).Program;

        var preferences = session.Config();
        preferences = preferences with { CodeLensUserPreferences = preferences.CodeLensUserPreferences with { ReferencesCodeLensEnabled = Tristate.TSTrue } };
        session.Configure(preferences);
        session.GetLanguageService(ctx, uri);
        var programAfterCodeLensChange = session.Snapshot().ProjectCollection.ConfiguredProject(configPath).Program;
        Assert.Same(initialProgram, programAfterCodeLensChange);

        preferences = preferences with { Locale = "fr" };
        session.Configure(preferences);
        session.GetLanguageService(ctx, uri);
        var programAfterLocaleChange = session.Snapshot().ProjectCollection.ConfiguredProject(configPath).Program;
        Assert.NotSame(initialProgram, programAfterLocaleChange);
    }

    [Fact]
    public void AddsLocaleToBackgroundContexts()
    {
        var (session, utils) = ProjectTestUtil.Setup(new Dictionary<string, object>());
        var (fr, ok) = LocaleUtil.Parse("fr");
        Assert.True(ok);
        utils.Client().GetLocaleFunc = () => fr;
        utils.Client().RefreshCodeLensFunc = (Context ctx) =>
        {
            Assert.Equal(fr, LocaleUtil.FromContext(ctx));
            return null;
        };
        var prefs = UserPreferences.Default;
        prefs = prefs with { CodeLensUserPreferences = prefs.CodeLensUserPreferences with { ReferencesCodeLensEnabled = Tristate.TSTrue } };

        session.Configure(prefs);

        Assert.Single(utils.Client().RefreshCodeLensCalls());
    }

    [Fact]
    public void SchedulesDiagnosticsRefreshWhenReportStyleChecksAsWarningsChanges()
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = "{}",
            ["/src/index.ts"] = "export const x = 1;",
        };
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        session.WaitForBackgroundTasks();

        // Record the baseline count of RefreshDiagnostics calls.
        var baselineRefreshCount = utils.Client().RefreshDiagnosticsCalls().Length;

        // Toggle reportStyleChecksAsWarnings (default is true, so set it to false).
        var prefs = UserPreferences.Default;
        prefs = prefs with { ReportStyleChecksAsWarnings = Tristate.TSFalse };
        session.Configure(prefs);
        session.WaitForBackgroundTasks();

        var refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
        Assert.True(refreshCount > baselineRefreshCount, $"expected RefreshDiagnostics to be called after reportStyleChecksAsWarnings change, got {refreshCount} calls (baseline {baselineRefreshCount})");
    }

    [Fact]
    public void ConfigParsing()
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = "{}",
            ["/src/index.ts"] = "export const x = 1;",
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");

        var configMap1 = new Dictionary<string, object>
        {
            ["preferences"] = new Dictionary<string, object>
            {
                ["useAliasesForRenames"] = true,
                ["quoteStyle"] = "single",
            },
            ["unstable"] = new Dictionary<string, object>
            {
                ["organizeImportsSort"] = "ordinalIgnoreCase",
            },
        };
        session.Configure(UserPreferences.ParseUserPreferences(new Dictionary<string, object> { ["js/ts"] = configMap1 }));
        var actualConfig1 = session.Config();
        var expectedPrefs1 = UserPreferences.Default;
        expectedPrefs1 = expectedPrefs1 with { ProvidePrefixAndSuffixTextForRename = Tristate.TSTrue };
        expectedPrefs1 = expectedPrefs1 with { QuotePreference = QuotePreference.Single };
        expectedPrefs1 = expectedPrefs1 with { OrganizeImportsSort = OrganizeImportsSort.OrdinalIgnoreCase };

        Assert.Equal(expectedPrefs1, actualConfig1);

        var configMap2 = new Dictionary<string, object>
        {
            ["preferences"] = new Dictionary<string, object>
            {
                ["useAliasesForRenames"] = false,
                ["quoteStyle"] = "double",
            },
            ["unstable"] = new Dictionary<string, object>
            {
                ["organizeImportsSort"] = "ordinal",
            },
        };
        session.Configure(UserPreferences.ParseUserPreferences(new Dictionary<string, object> { ["js/ts"] = configMap2 }));
        var actualConfig2 = session.Config();
        var expectedPrefs2 = UserPreferences.Default;
        expectedPrefs2 = expectedPrefs2 with { ProvidePrefixAndSuffixTextForRename = Tristate.TSFalse };
        expectedPrefs2 = expectedPrefs2 with { QuotePreference = QuotePreference.Double };
        expectedPrefs2 = expectedPrefs2 with { OrganizeImportsSort = OrganizeImportsSort.Ordinal };

        Assert.Equal(expectedPrefs2, actualConfig2);
    }

    public sealed class LanguageServiceForClosedFilesTests
    {
        [Fact]
        public void ClosedFileInConfiguredProjectNotYetOpened()
        {
            // Set up a project where a tsconfig exists but no files have been opened.
            // Requesting language service for a file covered by that tsconfig should
            // work even though the file was never opened via didOpen.
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/p1/tsconfig.json"] = """
                {
                    "compilerOptions": {
                        "noLib": true,
                        "strict": true
                    },
                    "include": ["src"]
                }
                """,
                ["/home/projects/TS/p1/src/index.ts"] = "export const x: number = 1;",
            };
            var (session, _) = ProjectTestUtil.Setup(files);

            // Do NOT open any file. Directly request language service for a closed file
            // that belongs to the configured project.
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts");
            Assert.NotNull(ls);
            var program = ls.GetProgram();
            Assert.NotNull(program);
            var sourceFile = program.GetSourceFile((RootedFilePath)"/home/projects/TS/p1/src/index.ts");
            Assert.NotNull(sourceFile);
            Assert.Equal("export const x: number = 1;", sourceFile.Text());
        }

        [Fact]
        public void ClosedFileWithNoConfiguredProjectCreatesInferredProject()
        {
            // Set up a file that has no tsconfig. Requesting language service for it
            // should create an inferred project even though the file was never opened.
            var files = new Dictionary<string, object>
            {
                ["/home/projects/TS/loose/index.ts"] = """const greeting: string = "hello";""",
            };
            var (session, _) = ProjectTestUtil.Setup(files);

            // Do NOT open any file. Directly request language service for a closed file
            // that has no configured project.
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/projects/TS/loose/index.ts");
            Assert.NotNull(ls);
            var program = ls.GetProgram();
            Assert.NotNull(program);
            var sourceFile = program.GetSourceFile((RootedFilePath)"/home/projects/TS/loose/index.ts");
            Assert.NotNull(sourceFile);
            Assert.Equal("""const greeting: string = "hello";""", sourceFile.Text());
        }
    }

    [Fact]
    public void JsconfigJsonUsedForJSFilesWhenTsconfigJsonExistsInSameDirectory()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "strict": true
                }
            }
            """,
            ["/home/projects/TS/p1/jsconfig.json"] = """
            {
                "compilerOptions": {
                    "noLib": true,
                    "checkJs": true
                }
            }
            """,
            ["/home/projects/TS/p1/index.ts"] = "export const x: number = 1;",
            ["/home/projects/TS/p1/app.js"] = """/** @type {number} */ var y = "not a number";""",
        };
        var (session, _) = ProjectTestUtil.Setup(files);

        // Open the JS file - it should be assigned to the jsconfig.json project, not tsconfig.json
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/app.js", 1, (string)files["/home/projects/TS/p1/app.js"], LanguageKind.JavaScript);

        var snapshot = session.Snapshot();
        var jsURI = (DocumentUri)"file:///home/projects/TS/p1/app.js";
        var defaultProject = snapshot.GetDefaultProject(jsURI);
        Assert.NotNull(defaultProject);
        Assert.Equal("/home/projects/TS/p1/jsconfig.json", defaultProject.ConfigFileName().AsString());

        // Open the TS file - it should be assigned to tsconfig.json project
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/index.ts", 1, (string)files["/home/projects/TS/p1/index.ts"], LanguageKind.TypeScript);

        snapshot = session.Snapshot();
        var tsURI = (DocumentUri)"file:///home/projects/TS/p1/index.ts";
        var defaultTSProject = snapshot.GetDefaultProject(tsURI);
        Assert.NotNull(defaultTSProject);
        Assert.Equal("/home/projects/TS/p1/tsconfig.json", defaultTSProject.ConfigFileName().AsString());
    }

    // TestSessionCloseDoesNotBlockOnIdleCacheCleanTimer guards against a
    // regression where the idle disk cache clean timer was never stored on the
    // session, so Close could never find and cancel it, and would instead block
    // until the timer's full delay elapsed.
    [Fact]
    public void SessionCloseDoesNotBlockOnIdleCacheCleanTimer()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": { "noLib": true }
            }
            """,
            ["/home/projects/TS/p1/src/index.ts"] = "export const x = 1;",
        };

        var (session, _) = ProjectTestUtil.Setup(files);

        // DidOpenFile schedules the idle cache clean timer.
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/projects/TS/p1/src/index.ts", 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        session.Close();
        // Close must return without needing the fake clock to advance past
        // the idle cache clean delay; if it does, the timer leaked.
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
        Assert.True(elapsed < TimeSpan.FromSeconds(5), $"Close took {elapsed}, want well under the idle cache clean delay");
    }
}

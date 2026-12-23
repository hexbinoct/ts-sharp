// Ported from TypeScript v7.1.2: tsc/internal/project/contentmapper_test.go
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
using TsSharp.Lsp;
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
using TsSharp.Ipc;
using TsSharp.Vfs.VfsTest;
using TsSharp.TestUtil.ContentMapperTest;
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

public sealed class ContentMapperTests
{
    private sealed class recordingContentMapperSpawner : Spawner
    {
        public Spawner inner;
        public readonly AtomicInt spawns = new();
        public readonly AtomicInt closes = new();

        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr)
        {
            var (process, err) = inner.Spawn(command, dir, stderr);
            if (err != null)
            {
                return (null, err);
            }
            spawns.Add(1);
            return (new recordingContentMapperProcess(process, closes), null);
        }
    }

    private sealed class recordingContentMapperProcess(IGoReadWriteCloser process, AtomicInt closes) : IGoReadWriteCloser
    {
        private int closed;

        public (int n, Exception err) Read(Span<byte> p) => process.Read(p);

        public (int n, Exception err) Write(ReadOnlySpan<byte> p) => process.Write(p);

        public Exception Close()
        {
            if (Interlocked.Exchange(ref closed, 1) == 0) closes.Add(1);
            return process.Close();
        }
    }

    [Fact]
    public void ContentMapperProjectWithoutMappedFiles()
    {
        foreach (var hasMapper in new bool[] { false, true })
        {
            // fmt.Sprintf("hasMapper=%t", hasMapper)
            {
                var config = """{"compilerOptions": {"noLib": true}}""";
                if (hasMapper)
                {
                    config = """
                    {
                        "compilerOptions": { "noLib": true },
                        "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
                    }
                    """;
                }
                var files = new Dictionary<string, object>
                {
                    ["/home/project/tsconfig.json"] = config,
                    ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
                    ["/home/project/main.ts"] = "export {};",
                };
                var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
                {
                    CurrentDirectory = (RootedDirectoryPath)"/home/project",
                    DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                    PositionEncoding = PositionEncodingKind.UTF8,
                    RunExternalCode = true,
                }, null);
                var spawner = new recordingContentMapperSpawner { inner = ContentMapperTestUtil.NewSpawner() };
                init.Spawner = spawner;
                var session = new Session(init);
                using var defer1 = defer(session.Close);

                var ctx = Context.Background;
                session.DidOpenFile(ctx, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
                var languageService = session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");
                // Access after freezing must not try to initialize using the cleared builder.
                var program = languageService.GetProgram();
                var mapperProject = program.ContentMapperProject();
                Assert.Equal(hasMapper, mapperProject != null);
                Assert.Equal(mapperProject, program.ContentMapperProject());
                Assert.Equal((int)0, spawner.spawns.Load());
            }
        }
    }

    [Fact]
    public void ContentMapperRegistryOnlyWatchRefresh()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "files": ["main.ts"], "references": [{"path": "./lib"}]
            }
            """,
            ["/home/project/main.ts"] = "export {};",
            ["/home/project/lib/tsconfig.json"] = """
            {
                "compilerOptions": {"composite": true},
                "contentMappers": [{"package": "mapper", "extensions": [".box"], "include": ["src"]}]
            }
            """,
            ["/home/project/lib/src/index.ts"] = "export {};",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
            LoggingEnabled = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer2 = defer(session.Close);
        var ctx = Context.Background;
        session.DidOpenFile(ctx, (DocumentUri)"file:///home/project/main.ts", 1, "export {};", LanguageKind.TypeScript);
        session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");
        session.WaitForBackgroundTasks();
        var snapshot = session.Snapshot();
        Assert.NotNull(snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/project/lib/tsconfig.json"));
        Assert.Equal(new string[] { ".box" }, snapshot.ConfigFileRegistry.GetConfig((PathKey)"/home/project/lib/tsconfig.json").ContentMapperExtensions());
        Assert.Equal(new string[] { ".box" }, snapshot.ContentMapperExtensions());
        Assert.Null(snapshot.ProjectCollection.GetProject(new ID("/home/project/lib/tsconfig.json")));
        var before = utils.Client().RefreshDiagnosticsCalls().Length;
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/lib/src/new.box",
            Type = FileChangeType.Created,
        } });
        session.WaitForBackgroundTasks();
        Assert.True(utils.Client().RefreshDiagnosticsCalls().Length > before);
    }

    [Fact]
    public void ContentMapperProjectReferenceSupplemental()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "composite": true, "emitDeclarationOnly": true, "outDir": "dist", "module": "esnext", "moduleResolution": "bundler", "strict": true, "types": [] },
                "files": ["test.ts"],
                "references": [{ "path": "./lib" }]
            }
            """,
            ["/home/project/lib/tsconfig.json"] = """
            {
                "compilerOptions": { "composite": true, "emitDeclarationOnly": true, "outDir": "dist", "module": "esnext", "moduleResolution": "bundler", "strict": true, "types": [] },
                "contentMappers": [{ "package": "mapper", "extensions": [".foo"] }],
                "include": ["*.foo"]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.SupplementalMapper),
            ["/home/project/lib/greet.foo"] = "import './dependency.foo'; export {};",
            ["/home/project/lib/dependency.foo"] = "export {};",
            ["/home/project/test.ts"] = """import "./lib/greet.foo"; export {};""",
        };
        var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer3 = defer(session.Close);

        var uri = (DocumentUri)"file:///home/project/test.ts";
        session.DidOpenFile(Context.Background, uri, 1, (string)files["/home/project/test.ts"], LanguageKind.TypeScript);
        var languageService = session.GetLanguageService(Context.Background, uri);
        var program = languageService.GetProgram();
        var file = program.GetSourceFile((RootedFilePath)"/home/project/lib/greet.foo");
        Assert.NotNull(file);
        Assert.Single(file.SupplementalSourceFiles());
        Assert.NotNull(program.GetSourceFile((RootedFilePath)"/home/project/lib/dependency.foo"));
        Assert.Empty(program.GetOptionsDiagnostics());
        Assert.False(program.SourceFileMayBeEmitted(file, false));
        Assert.False(program.SourceFileMayBeEmitted(file.SupplementalSourceFiles()[0], false));
        Assert.True(program.SourceFileMayBeEmitted(program.GetSourceFile((RootedFilePath)"/home/project/test.ts"), false));
    }

    [Fact]
    public void ContentMapperProjectReferenceConfiguration()
    {
        foreach (var (name, mappers) in new Dictionary<string, string>
        {
            ["none"] = "[]",
            ["excluded"] = """[{"package": "root-mapper", "extensions": [".foo"], "include": ["src"]}]""",
            ["unrelated"] = """[{"package": "root-mapper", "extensions": [".bar"]}]""",
            ["same"] = """[{"package": "mapper", "extensions": [".foo"]}]""",
            ["different"] = """[{"package": "root-mapper", "extensions": [".foo"]}]""",
        })
        {
            // name
            {
                var files = new Dictionary<string, object>
                {
                    ["/home/project/tsconfig.json"] = """
                    {
                    "compilerOptions": {"target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": true, "types": []},
                    "contentMappers": 
                    """ + mappers + """
                    ,
                        "files": ["main.ts"],
                        "references": [{"path": "./lib"}]
                    }
                    """,
                    ["/home/project/lib/tsconfig.json"] = """
                    {
                        "compilerOptions": {"target": "es2022", "composite": true, "outDir": "dist", "module": "esnext", "moduleResolution": "bundler", "strict": true, "types": []},
                        "contentMappers": [{"package": "mapper", "extensions": [".foo"], "include": ["*.foo"]}],
                        "include": ["*.foo", "*.ts"]
                    }
                    """,
                    ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
                    ["/home/project/node_modules/root-mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.VerbatimMapper),
                    ["/home/project/main.ts"] = """import { version } from "./lib/greet.foo"; export const result: number = version;""",
                    ["/home/project/lib/greet.foo"] = "import './ignored/hidden.foo';\nexport { version } from './helper.foo';\n",
                    ["/home/project/lib/helper.foo"] = "export const version = #{target};\n",
                    ["/home/project/lib/ignored/hidden.foo"] = "export {};",
                };
                var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
                {
                    CurrentDirectory = (RootedDirectoryPath)"/home/project",
                    DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                    PositionEncoding = PositionEncodingKind.UTF8,
                    RunExternalCode = true,
                }, null);
                init.Spawner = ContentMapperTestUtil.NewSpawner();
                var session = new Session(init);
                using var defer4 = defer(session.Close);
                var ctx = Context.Background;
                var uri = (DocumentUri)"file:///home/project/main.ts";
                session.DidOpenFile(ctx, uri, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
                Action<bool> verify = (bool edited) =>
                {
                    var languageService = session.GetLanguageService(ctx, uri);
                    var program = languageService.GetProgram();
                    var file = program.GetSourceFile((RootedFilePath)"/home/project/lib/helper.foo");
                    Assert.NotNull(file);
                    // The lib mapper adds a preamble and replaces #{target} with es2022 (9).
                    Assert.True(file.Text().Contains("export const version = 9;", StringComparison.Ordinal), $"wrong mapper configuration: \"{file.Text()}\"");
                    Assert.Equal(edited, file.Text().Contains("export const edited = true;", StringComparison.Ordinal));
                    var mapper = program.GetContentMapper(file);
                    Assert.NotNull(mapper);
                    Assert.Equal("mapper", mapper.Package);
                    Assert.Equal(".foo", program.ContentMapperExtensionForFileName(file.FileName()));
                    Assert.Null(program.GetSourceFile((RootedFilePath)"/home/project/lib/ignored/hidden.foo"));
                    Assert.Empty(program.GetProgramDiagnostics());
                    Assert.Empty(program.GetSemanticDiagnostics(ctx, program.GetSourceFile((RootedFilePath)"/home/project/main.ts")));
                };
                verify(false);
                var helperURI = (DocumentUri)"file:///home/project/lib/helper.foo";
                session.DidOpenFile(ctx, helperURI, 1, (string)files["/home/project/lib/helper.foo"], (LanguageKind)"foo");
                session.DidChangeFile(helperURI, 2, new TextDocumentContentChangePartialOrWholeDocument[]
                {
                    new TextDocumentContentChangePartialOrWholeDocument { WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "export const version = #{target};\nexport const edited = true;\n" } },
                });
                verify(true);
            }
        }
    }

    [Fact]
    public void DynamicContentMapperProjectReference()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": {"module": "esnext", "moduleResolution": "bundler", "types": []},
                "files": ["main.ts"], "references": [{"path": "./broken"}, {"path": "./lib"}]
            }
            """,
            ["/home/project/broken/tsconfig.json"] = """
            {
                "compilerOptions": {"composite": true},
                "contentMappers": [{"package": "broken-mapper", "extensions": [".foo"]}],
                "files": ["empty.foo"]
            }
            """,
            ["/home/project/lib/tsconfig.json"] = """
            {
                "compilerOptions": {"composite": true, "outDir": "dist", "module": "esnext", "moduleResolution": "bundler", "types": []},
                "contentMappers": [{"package": "mapper", "extensions": [".foo"], "options": {"plugins": [{"name": 1}]}}],
                "include": ["*.foo"]
            }
            """,
            ["/home/project/node_modules/broken-mapper/package.json"] = """
            {
                "name": "broken-mapper",
                "typescript": {"contentMapper": {"dynamicConfig": true, "exec": ["unknown-test-mapper"]}}
            }
            """,
            ["/home/project/broken/empty.foo"] = "export {};",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
            ["/home/project/lib/mapper.config.json"] = "{}",
            ["/home/project/lib/greet.foo"] = "export const value = 1;",
            ["/home/project/main.ts"] = """import { value } from "./lib/greet.foo"; value;""",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        var lifecycle = new ProjectLifecycle();
        init.Spawner = ContentMapperTestUtil.NewSpawnerWithProjectLifecycle(lifecycle);
        var session = new Session(init);
        using var defer5 = defer(session.Close);
        var ctx = Context.Background;
        var uri = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(ctx, uri, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        var languageService = session.GetLanguageService(ctx, uri);
        var program = languageService.GetProgram();
        Assert.True(Array.Exists(program.GetProgramDiagnostics(), (Diagnostic d) => d.Code() == 123 && d.File() != null && d.File().FileName() == (RootedFilePath)"/home/project/lib/tsconfig.json"), "expected the mapper option diagnostic on the referenced config");
        var (watchedFiles, err) = program.ContentMapperProject().WatchedFiles();
        Assert.NotNull(err);
        Assert.Equal(new RootedFilePath[]
        {
            (RootedFilePath)"/home/project/lib/mapper.config.json",
            (RootedFilePath)"/home/project/node_modules/broken-mapper/package.json",
            (RootedFilePath)"/home/project/node_modules/mapper/package.json",
        }, watchedFiles);
        var (opens, closes) = (lifecycle.Opens, lifecycle.Closes);
        Assert.True(opens > 0);
        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/lib/mapper.config.json", """{"version": 2}"""));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/lib/mapper.config.json",
            Type = FileChangeType.Changed,
        } });
        languageService = session.GetLanguageService(ctx, uri);
        Assert.NotSame(program, languageService.GetProgram());
        Assert.True(lifecycle.Opens > opens);
        Assert.True(lifecycle.Closes > closes);
    }

    [Fact]
    public void ContentMapperParallelFileLoading()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "noLib": true },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/project/main.ts"] = "export {};",
        };
        // Parallel parsing reads the mapper project identity while another file initializes it.
        const int fileCount = 32;
        for (int i = 0; i < fileCount; i++)
        {
            files[$"/home/project/file{i}.box"] = "export const version = #{target};\n";
        }
        var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer6 = defer(session.Close);

        var ctx = Context.Background;
        session.DidOpenFile(ctx, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        var languageService = session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");
        var mapperProject = languageService.GetProgram().ContentMapperProject();
        Assert.NotNull(mapperProject);
        Assert.Equal(mapperProject, languageService.GetProgram().ContentMapperProject());
        for (int i = 0; i < fileCount; i++)
        {
            var fileName = $"/home/project/file{i}.box";
            var file = languageService.GetProgram().GetSourceFile(TsPathUtil.RootedFilePathFromAbsolute(fileName));
            Assert.NotNull(file);
            Assert.Equal("const __VERSION = \"1.0.0\";\nexport const version = 7;\n", file.Text());
        }
    }

    public sealed class ContentMapperInProjectTests
    {
        private static Dictionary<string, object> files => new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": true },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/project/app.box"] = "export const version = #{target};\n",
            ["/home/project/main.ts"] = "import { version } from \"./app.box\";\nexport const twice: number = version * 2;\n",
        };

        private static (Session, SessionUtils) newSession(bool trusted)
        {
            var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
            {
                CurrentDirectory = (RootedDirectoryPath)"/home/project",
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
                PositionEncoding = PositionEncodingKind.UTF8,
                LoggingEnabled = true,
                RunExternalCode = trusted,
            }, null);
            init.Spawner = ContentMapperTestUtil.NewSpawner();
            return (new Session(init), utils);
        }

        [Fact]
        public void TrustedWorkspaceTransformsTheContentMappedFile()
        {
            var (session, utils) = newSession(true);
            using var defer7 = defer(session.Close);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/project/main.ts");

            var boxFile = ls.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
            Assert.NotNull(boxFile);
            // The #{target} token was substituted with the es2020 target value (7) by the content mapper.
            Assert.True(boxFile.Text().Contains("export const version = 7;", StringComparison.Ordinal), $"app.box was not transformed: \"{boxFile.Text()}\"");

            // The config's .box mapper should have been registered for text document synchronization.
            session.WaitForBackgroundTasks();
            var calls = utils.Client().RegisterContentMapperSelectorsCalls();
            Assert.True(calls.Length > 0, "expected RegisterContentMapperSelectors to be called");
            Assert.Equal(new ContentMapperSelector[] { new ContentMapperSelector { Pattern = "**/*.box", Extension = ".box" } }, calls[calls.Length - 1].Selectors);
        }

        [Fact]
        public void UntrustedWorkspaceDoesNotRunTheContentMapper()
        {
            var (session, utils) = newSession(false);
            using var defer8 = defer(session.Close);

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/project/main.ts");

            // Without workspace trust, app.box is still part of the project, but its mapper is not run.
            var program = ls.GetProgram();
            var boxFile = program.GetSourceFile((RootedFilePath)"/home/project/app.box");
            Assert.NotNull(boxFile);
            Assert.Equal("", boxFile.Text());
            var expectedCode = Diagnostics.Content_mappers_require_the_runExternalCode_command_line_flag_to_be_enabled.Code();
            Assert.True(Array.Exists(program.GetProgramDiagnostics(), (Diagnostic d) => d.Code() == expectedCode && d.File() != null && d.File().FileName() == (RootedFilePath)"/home/project/tsconfig.json"), $"expected diagnostic {expectedCode} in tsconfig.json");

            // No content mapper extensions should be registered without trust.
            session.WaitForBackgroundTasks();
            foreach (var call in utils.Client().RegisterContentMapperSelectorsCalls())
            {
                Assert.Empty(call.Selectors);
            }
        }

        [Fact]
        public void EditingAnOpenContentMappedFileReparsesItThroughTheMapper()
        {
            var (session, _) = newSession(true);
            using var defer9 = defer(session.Close);

            var ctx = Context.Background;
            session.DidOpenFile(ctx, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
            // Open the .box with its content-mapped language id so its overlay script kind is Unknown, matching how an
            // editor opens a content-mapped file. This is what made the incremental reparse panic.
            session.DidOpenFile(ctx, (DocumentUri)"file:///home/project/app.box", 1, (string)files["/home/project/app.box"], (LanguageKind)"box");
            session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");

            // Editing the open .box file drives the single-file incremental reparse path
            // (Program.UpdateProgram), which must re-run the content mapper transform rather than parse the
            // raw source text.
            session.DidChangeFile((DocumentUri)"file:///home/project/app.box", 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument { WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "export const version = #{target};\nexport const extra = 1;\n" } },
            });
            var ls = session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");

            var boxFile = ls.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
            Assert.NotNull(boxFile);
            Assert.True(boxFile.Text().Contains("export const version = 7;", StringComparison.Ordinal), $"reparsed app.box was not transformed: \"{boxFile.Text()}\"");
            Assert.True(boxFile.Text().Contains("export const extra = 1;", StringComparison.Ordinal), $"reparsed app.box missing the edit: \"{boxFile.Text()}\"");
        }

        [Fact]
        public void WatchChangeToAContentMappedFileUpdatesTheProgram()
        {
            var (session, utils) = newSession(true);
            using var defer10 = defer(session.Close);

            var ctx = Context.Background;
            var mainURI = (DocumentUri)"file:///home/project/main.ts";
            session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
            var languageService = session.GetLanguageService(ctx, mainURI);
            var original = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
            Assert.NotNull(original);

            // Wait until the configured extension set has been published; watch filtering uses the set captured
            // when the snapshot change is created.
            session.WaitForBackgroundTasks();
            var updatedContent = "export const version = #{target};\nexport const watched = true;\n";
            Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/app.box", updatedContent));
            session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
            {
                Uri = (DocumentUri)"file:///home/project/app.box",
                Type = FileChangeType.Changed,
            } });

            languageService = session.GetLanguageService(ctx, mainURI);
            var updatedSnapshot = session.Snapshot();
            var configuredProject = updatedSnapshot.GetDefaultProject(mainURI);
            Assert.NotNull(configuredProject);
            Assert.Equal(ProgramUpdateKind.Cloned, configuredProject.ProgramUpdateKind);
            Assert.Equal(updatedSnapshot.ID(), configuredProject.ProgramLastUpdate);
            var updated = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
            Assert.NotNull(updated);
            Assert.NotSame(original, updated);
            Assert.True(updated.Text().Contains("export const version = 7;", StringComparison.Ordinal), $"updated app.box was not transformed: \"{updated.Text()}\"");
            Assert.True(updated.Text().Contains("export const watched = true;", StringComparison.Ordinal), $"updated app.box missing watched change: \"{updated.Text()}\"");
        }

        [Fact]
        public void UnchangedContentMappedFileIsReusedFromTheCacheAcrossAFullRebuild()
        {
            var (session, utils) = newSession(true);
            using var defer11 = defer(session.Close);

            var ctx = Context.Background;
            session.DidOpenFile(ctx, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
            var ls = session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");
            var boxFile = ls.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
            Assert.NotNull(boxFile);
            Assert.True(boxFile.Text().Contains("export const version = 7;", StringComparison.Ordinal), $"app.box was not transformed: \"{boxFile.Text()}\"");

            // Changing a compiler option the mapper does not depend on (strict) forces a full program
            // rebuild while leaving app.box's content and the mapper's transform identity unchanged, so the
            // transformed file must be served from the parse cache rather than re-transformed.
            var err = utils.FS().WriteFile((RootedFilePath)"/home/project/tsconfig.json", """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": false },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """);
            Assert.Null(err);
            session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///home/project/tsconfig.json", Type = FileChangeType.Changed } });

            ls = session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");
            var rebuiltBox = ls.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
            Assert.Same(boxFile, rebuiltBox);
        }
    }

    [Fact]
    public void ContentMapperPackageMustBeInWorkspace()
    {
        var tests = new (string name, string projectDirectory, string[] workspaceRoots, string mapperPackage, string mapperPath, string mapperTarget, bool allowed)[]
        {
            (name: "trusted workspace", projectDirectory: "/home/trusted", workspaceRoots: new string[] { "/home/trusted" }, mapperPackage: "", mapperPath: "/home/trusted/node_modules/mapper/package.json", mapperTarget: "", allowed: true),
            (name: "directory mapper in workspace", projectDirectory: "/home/trusted", workspaceRoots: new string[] { "/home/trusted" }, mapperPackage: "./mapper", mapperPath: "/home/trusted/mapper/package.json", mapperTarget: "", allowed: true),
            (
                name: "workspace directory mapper symlinked outside",
                projectDirectory: "/home/trusted",
                workspaceRoots: new string[] { "/home/trusted" },
                mapperPackage: "./mapper",
                mapperPath: "/home/trusted/mapper",
                mapperTarget: "/home/outside/mapper",
                allowed: true
            ),
            (name: "directory mapper outside workspace", projectDirectory: "/home/untrusted", workspaceRoots: new string[] { "/home/trusted" }, mapperPackage: "./mapper", mapperPath: "/home/untrusted/mapper/package.json", mapperTarget: "", allowed: false),
            (name: "loose file outside workspace", projectDirectory: "/home/untrusted", workspaceRoots: new string[] { "/home/trusted" }, mapperPackage: "", mapperPath: "/home/untrusted/node_modules/mapper/package.json", mapperTarget: "", allowed: false),
            (name: "no workspace", projectDirectory: "/home/project", workspaceRoots: new string[0], mapperPackage: "", mapperPath: "/home/project/node_modules/mapper/package.json", mapperTarget: "", allowed: false),
            (name: "second multi-root workspace", projectDirectory: "/home/second", workspaceRoots: new string[] { "/home/first", "/home/second" }, mapperPackage: "", mapperPath: "/home/second/node_modules/mapper/package.json", mapperTarget: "", allowed: true),
            (name: "trusted node_modules symlinked outside", projectDirectory: "/home/trusted", workspaceRoots: new string[] { "/home/trusted" }, mapperPackage: "", mapperPath: "/home/trusted/node_modules/mapper", mapperTarget: "/home/outside/mapper", allowed: true),
            (name: "untrusted node_modules symlinked inside", projectDirectory: "/home/untrusted", workspaceRoots: new string[] { "/home/trusted" }, mapperPackage: "", mapperPath: "/home/untrusted/node_modules/mapper", mapperTarget: "/home/trusted/mapper", allowed: false),
        };

        foreach (var test in tests)
        {
            // test.name
            {
                var configPath = test.projectDirectory + "/tsconfig.json";
                var mainPath = test.projectDirectory + "/main.ts";
                var boxPath = test.projectDirectory + "/app.box";
                var mapperPackage = test.mapperPackage;
                if (mapperPackage == "")
                {
                    mapperPackage = "mapper";
                }
                var files = new Dictionary<string, object>
                {
                    [configPath] = """
                    {
                    "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
                    "contentMappers": [ { "package": "
                    """ + mapperPackage + """
                    ", "extensions": [".box"] } ]
                    }
                    """,
                    [mainPath] = "import { version } from \"./app.box\";\nexport { version };\n",
                    [boxPath] = "export const version = #{target};\n",
                };
                if (test.mapperTarget == "")
                {
                    files[test.mapperPath] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper);
                }
                else
                {
                    files[test.mapperPath] = MapFS.Symlink(test.mapperTarget);
                    files[test.mapperTarget + "/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper);
                }

                var workspaceRoots = new RootedDirectoryPath[test.workspaceRoots.Length];
                for (int i = 0; i < test.workspaceRoots.Length; i++)
                {
                    var root = test.workspaceRoots[i];
                    workspaceRoots[i] = TsPathUtil.RootedDirectoryPathFromAbsolute(root);
                }
                var currentDirectory = TsPathUtil.RootedDirectoryPathFromAbsolute(test.projectDirectory);
                var boxFilePath = TsPathUtil.RootedFilePathFromAbsolute(boxPath);
                var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
                {
                    CurrentDirectory = currentDirectory,
                    DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                    TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
                    PositionEncoding = PositionEncodingKind.UTF8,
                    RunExternalCode = true,
                    InitialWorkspaceRoots = workspaceRoots,
                }, null);
                var spawner = new recordingContentMapperSpawner { inner = ContentMapperTestUtil.NewSpawner() };
                init.Spawner = spawner;
                var session = new Session(init);
                using var defer12 = defer(session.Close);

                var ctx = Context.Background;
                var mainURI = (DocumentUri)("file://" + mainPath);
                session.DidOpenFile(ctx, mainURI, 1, (string)files[mainPath], LanguageKind.TypeScript);
                var languageService = session.GetLanguageService(ctx, mainURI);

                var configuredProject = session.Snapshot().GetDefaultProject(mainURI);
                Assert.NotNull(configuredProject);
                var expectedMapperCount = 0;
                if (test.allowed)
                {
                    expectedMapperCount = 1;
                }
                Assert.Equal(expectedMapperCount, configuredProject.CommandLine.ContentMappers().Length);
                if (test.allowed)
                {
                    var boxFile = languageService.GetProgram().GetSourceFile(boxFilePath);
                    Assert.NotNull(boxFile);
                    Assert.True(boxFile.Text().Contains("export const version = 7;", StringComparison.Ordinal));
                    Assert.Equal((int)1, spawner.spawns.Load());
                }
                else
                {
                    Assert.Null(languageService.GetProgram().GetSourceFile(boxFilePath));
                    Assert.Equal((int)0, spawner.spawns.Load());
                    Assert.True(Array.Exists(configuredProject.CommandLine.GetConfigFileParsingDiagnostics(), (Diagnostic diagnostic) => diagnostic.Code() == Diagnostics.The_content_mapper_package_0_is_outside_the_open_workspace_and_will_not_be_loaded.Code()));
                }
            }
        }
    }

    [Fact]
    public void ContentMapperPackageManifestChangeReloadsConfig()
    {
        const string packageJsonPath = "/home/mapper/package.json";
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
                "contentMappers": [{ "package": "mapper", "extensions": [".box"] }]
            }
            """,
            ["/home/project/node_modules/mapper"] = MapFS.Symlink("/home/mapper"),
            [packageJsonPath] = """
            {
                "name": "mapper",
                "version": "1.0.0",
                "typescript": { "contentMapper": { "exec": ["compiler-test-mapper"] } }
            }
            """,
            ["/home/project/app.box"] = "export const version = #{target};\n",
            ["/home/project/main.ts"] = "import { version } from \"./app.box\";\n",
        };
        var caps = new ClientCapabilities
        {
            Workspace = new WorkspaceClientCapabilities { DidChangeWatchedFiles = new DidChangeWatchedFilesClientCapabilities { RelativePatternSupport = true } },
        }.Resolve();
        var ctx = LsProtoUtil.WithClientCapabilities(Context.Background, caps);
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
            WatchEnabled = true,
        }, null);
        init.BackgroundCtx = ctx;
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer13 = defer(session.Close);

        var mainURI = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, mainURI);
        var configuredProject = session.Snapshot().GetDefaultProject(mainURI);
        Assert.NotNull(configuredProject);
        var mappers = configuredProject.CommandLine.ContentMappers();
        Assert.Single(mappers);
        Assert.Equal((RootedDirectoryPath)"/home/mapper", mappers[0].PackageDirectory);
        session.WaitForBackgroundTasks();
        Assert.True(utils.WatchesFile(packageJsonPath), "expected the invalid mapper package manifest to be watched");
        Assert.True(Array.Exists(utils.Client().WatchFilesCalls(), call => Array.Exists(call.Watchers, (FileSystemWatcher watcher) =>
        {
            var relative = watcher.GlobPattern.RelativePattern;
            return relative != null && relative.BaseUri.URI != null && (string)(relative.BaseUri.URI) == "file:///home/mapper" && relative.Pattern == "**/*";
        })), "expected an external relative-pattern watcher for the mapper package");

        var fixedManifest = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper).Replace("\"version\": \"1.0.0\"", "\"version\": \"2.0.0\"");
        Assert.True(fixedManifest.Contains("\"version\": \"2.0.0\"", StringComparison.Ordinal));
        Assert.Null(utils.FS().WriteFile((RootedFilePath)packageJsonPath, fixedManifest));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)((DocumentUri)("file://" + packageJsonPath)),
            Type = FileChangeType.Changed,
        } });

        var languageService = session.GetLanguageService(ctx, mainURI);
        var boxFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
        Assert.NotNull(boxFile);
        Assert.True(boxFile.Text().Contains("export const version = 7;", StringComparison.Ordinal), $"expected fixed mapper manifest to be reloaded: \"{boxFile.Text()}\"");
    }

    [Fact]
    public void RelativeSymlinkedContentMapperPackageManifestChangeReloadsConfig()
    {
        const string packageJsonPath = "/home/mapper/package.json";
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
                "contentMappers": [{ "package": "./mapper", "extensions": [".box"] }]
            }
            """,
            ["/home/project/mapper"] = MapFS.Symlink("/home/mapper"),
            [packageJsonPath] = """
            {
                "name": "mapper",
                "version": "1.0.0",
                "typescript": { "contentMapper": { "exec": ["compiler-test-mapper"] } }
            }
            """,
            ["/home/project/app.box"] = "export const version = #{target};\n",
            ["/home/project/main.ts"] = "import { version } from \"./app.box\";\n",
        };
        var caps = new ClientCapabilities
        {
            Workspace = new WorkspaceClientCapabilities { DidChangeWatchedFiles = new DidChangeWatchedFilesClientCapabilities { RelativePatternSupport = true } },
        }.Resolve();
        var ctx = LsProtoUtil.WithClientCapabilities(Context.Background, caps);
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
            WatchEnabled = true,
        }, null);
        init.BackgroundCtx = ctx;
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer14 = defer(session.Close);

        var mainURI = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, mainURI);
        var configuredProject = session.Snapshot().GetDefaultProject(mainURI);
        Assert.NotNull(configuredProject);
        var mappers = configuredProject.CommandLine.ContentMappers();
        Assert.Single(mappers);
        Assert.Equal((RootedDirectoryPath)"/home/mapper", mappers[0].PackageDirectory);
        session.WaitForBackgroundTasks();
        Assert.True(utils.WatchesFile(packageJsonPath), "expected the mapper package manifest to be watched");

        var fixedManifest = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper);
        Assert.Null(utils.FS().WriteFile((RootedFilePath)packageJsonPath, fixedManifest));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)((DocumentUri)("file://" + packageJsonPath)),
            Type = FileChangeType.Changed,
        } });

        var languageService = session.GetLanguageService(ctx, mainURI);
        var boxFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
        Assert.NotNull(boxFile);
        Assert.True(boxFile.Text().Contains("export const version = 7;", StringComparison.Ordinal), $"expected fixed mapper manifest to be reloaded: \"{boxFile.Text()}\"");
    }

    [Fact]
    public void ContentMapperSupplementalFileClonedOnEdit()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """{ "compilerOptions": { "strict": true }, "contentMappers": [{ "package": "mapper", "extensions": [".box"] }] }""",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.SupplementalMapper),
            ["/home/project/app.box"] = "declare const supplementalValue: number;\n",
            ["/home/project/extra.d.ts"] = "interface Extra {}\n",
            ["/home/project/main.ts"] = "const value: number = supplementalValue;\n",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer15 = defer(session.Close);

        var ctx = Context.Background;
        var mainURI = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        var languageService = session.GetLanguageService(ctx, mainURI);
        var oldProgram = languageService.GetProgram();
        var oldCanonical = oldProgram.GetSourceFile((RootedFilePath)"/home/project/app.box");
        var oldSupplemental = oldCanonical.SupplementalSourceFiles();
        Assert.Single(oldSupplemental);
        Assert.Equal("/home/project/app.box.0.ts", oldSupplemental[0].FileName().AsString());
        Assert.Equal((PathKey)"/home/project/app.box.0.ts", oldSupplemental[0].PathKey());
        Assert.Equal(oldCanonical.Hash, oldSupplemental[0].Hash);
        Assert.Same(oldSupplemental[0], oldProgram.GetSourceFileByPath(oldSupplemental[0].PathKey()));
        Assert.Same(oldSupplemental[0], oldProgram.FilesByPath()[oldSupplemental[0].PathKey()]);

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/app.box", "declare const supplementalValue: string;\n"));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/app.box",
            Type = FileChangeType.Changed,
        } });
        languageService = session.GetLanguageService(ctx, mainURI);
        var updatedSnapshot = session.Snapshot();
        var configuredProject = updatedSnapshot.GetDefaultProject(mainURI);
        Assert.Equal(ProgramUpdateKind.Cloned, configuredProject.ProgramUpdateKind);

        var newProgram = languageService.GetProgram();
        var newCanonical = newProgram.GetSourceFile((RootedFilePath)"/home/project/app.box");
        var newSupplemental = newCanonical.SupplementalSourceFiles();
        Assert.Single(newSupplemental);
        Assert.Equal(oldSupplemental[0].PathKey(), newSupplemental[0].PathKey());
        Assert.NotSame(oldCanonical, newCanonical);
        Assert.NotSame(oldSupplemental[0], newSupplemental[0]);
        Assert.Equal(newCanonical.Hash, newSupplemental[0].Hash);
        Assert.True(newSupplemental[0].Hash != oldSupplemental[0].Hash);
        Assert.Same(newSupplemental[0], newProgram.FilesByPath()[newSupplemental[0].PathKey()]);
        Assert.True(newSupplemental[0].Text().Contains("supplementalValue: string", StringComparison.Ordinal));
        var mainFile = newProgram.GetSourceFile((RootedFilePath)"/home/project/main.ts");
        var diagnostics = newProgram.GetSemanticDiagnostics(ctx, mainFile);
        Assert.True(Array.Exists(diagnostics, (Diagnostic diagnostic) => diagnostic.Code() == 2322));

        // Changing the supplemental file's reference graph must fall back from cloning to a full rebuild.
        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/app.box", "/// <reference path=\"./extra.d.ts\" />\ndeclare const supplementalValue: string;\n"));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/app.box",
            Type = FileChangeType.Changed,
        } });
        session.GetLanguageService(ctx, mainURI);
        configuredProject = session.Snapshot().GetDefaultProject(mainURI);
        Assert.Equal(ProgramUpdateKind.SameFileNames, configuredProject.ProgramUpdateKind);
    }

    [Fact]
    public void ContentMapperModuleExtensionClonedOnUnrelatedEdit()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """{ "compilerOptions": { "rewriteRelativeImportExtensions": true }, "contentMappers": [{ "package": "mapper", "extensions": [".box"], "outputExtensions": { ".box": ".mjs" } }] }""",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.ModuleVerbatimMapper),
            ["/home/project/app.box"] = "export const value = 1;\n",
            ["/home/project/main.ts"] = """import { value } from "./app.box"; value;""",
        };
        var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer16 = defer(session.Close);

        var ctx = Context.Background;
        var mainURI = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        var languageService = session.GetLanguageService(ctx, mainURI);
        var mappedFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
        Assert.NotNull(mappedFile);
        Assert.Equal("/home/project/app.box.mts", mappedFile.VirtualFileName().AsString());
        Assert.True(mappedFile.ParseOptions().ExternalModuleIndicatorOptions.Force);

        session.DidChangeFile(mainURI, 2, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
        {
            WholeDocument = new TextDocumentContentChangeWholeDocument { Text = """import { value } from "./app.box"; value + 1;""" },
        } });
        languageService = session.GetLanguageService(ctx, mainURI);
        var configuredProject = session.Snapshot().GetDefaultProject(mainURI);
        Assert.Equal(ProgramUpdateKind.Cloned, configuredProject.ProgramUpdateKind);
        Assert.Same(mappedFile, languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box"));
    }

    [Fact]
    public void ContentMapperModuleFormatChangeRebuilds()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """{ "compilerOptions": { "module": "nodenext", "importHelpers": true, "noEmit": true, "rewriteRelativeImportExtensions": true }, "contentMappers": [{ "package": "mapper", "extensions": [".box"], "outputExtensions": { ".box": ".cjs" } }] }""",
            ["/home/project/package.json"] = """{ "name": "project" }""",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.FormatVerbatimMapper),
            ["/home/project/node_modules/tslib/package.json"] = """{ "name": "tslib", "version": "1.0.0", "exports": { ".": { "import": "./tslib.d.mts", "require": "./tslib.d.ts" } } }""",
            ["/home/project/node_modules/tslib/tslib.d.mts"] = "export {};\n",
            ["/home/project/node_modules/tslib/tslib.d.ts"] = "export {};\n",
            ["/home/project/app.box"] = "// cjs\nexport const value = 1;\n",
            ["/home/project/main.ts"] = "export {};\n",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer17 = defer(session.Close);

        var ctx = Context.Background;
        var mainURI = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, mainURI);

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/app.box", "// esm\nexport const value = 1;\n"));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/app.box",
            Type = FileChangeType.Changed,
        } });
        var languageService = session.GetLanguageService(ctx, mainURI);
        Assert.True(session.Snapshot().GetDefaultProject(mainURI).ProgramUpdateKind != ProgramUpdateKind.Cloned);
        var program = languageService.GetProgram();
        var mappedFile = program.GetSourceFile((RootedFilePath)"/home/project/app.box");
        Assert.Equal("// esm\nexport const value = 1;\n", mappedFile.Text());
        var fileDiagnostics = program.GetSyntacticDiagnostics(ctx, mappedFile);
        Assert.Single(fileDiagnostics);
        Assert.Equal(Diagnostics.The_content_mapper_0_returned_virtual_extension_1_whose_module_format_does_not_match_declaration_output_2.Code(), fileDiagnostics[0].Code());

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/tsconfig.json", ((string)files["/home/project/tsconfig.json"]).Replace(".cjs", ".mjs", StringComparison.Ordinal)));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/tsconfig.json",
            Type = FileChangeType.Changed,
        } });
        languageService = session.GetLanguageService(ctx, mainURI);
        program = languageService.GetProgram();
        mappedFile = program.GetSourceFile((RootedFilePath)"/home/project/app.box");
        Assert.Equal("/home/project/app.box.mts", mappedFile.VirtualFileName().AsString());
        Assert.Equal(ModuleKind.ESNext, program.GetSourceFileMetaData(mappedFile.PathKey()).ImpliedNodeFormat);
        var tslib = program.GetResolvedModuleFromModuleSpecifier(mappedFile, program.GetImportHelpersImportSpecifier(mappedFile.PathKey()));
        Assert.Equal("/home/project/node_modules/tslib/tslib.d.mts", tslib.ResolvedFileName.AsString());
    }

    [Fact]
    public void ContentMapperModuleFormatDiagnosticsSurviveEdits()
    {
        foreach (var mapper in new string[] { ContentMapperTestUtil.VerbatimMapper, ContentMapperTestUtil.SupplementalMapper })
        {
            // mapper
            {
                var files = new Dictionary<string, object>
                {
                    ["/home/project/tsconfig.json"] = """{ "compilerOptions": { "module": "nodenext", "moduleDetection": "force", "rewriteRelativeImportExtensions": true }, "contentMappers": [{ "package": "mapper", "extensions": [".box"], "outputExtensions": { ".box": ".mjs" } }] }""",
                    ["/home/project/package.json"] = """{"type":"commonjs"}""",
                    ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(mapper),
                    ["/home/project/app.box"] = "export const value = 1;",
                    ["/home/project/main.ts"] = "export {};",
                };
                var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
                {
                    CurrentDirectory = (RootedDirectoryPath)"/home/project",
                    DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                    PositionEncoding = PositionEncodingKind.UTF8,
                    RunExternalCode = true,
                }, null);
                init.Spawner = ContentMapperTestUtil.NewSpawner();
                var cache = new ContentMappedParseCache(new RefCountCacheOptions());
                init.ContentMappedParseCache = cache;
                var session = new Session(init);
                ContentMappedParseCacheKey[] keys = [];
                using var defer18 = defer(() =>
                {
                    session.Close();
                    foreach (var key in keys)
                    {
                        Assert.False(cache.Has(key), "transform bundle remains cached after session disposal");
                    }
                });

                var ctx = Context.Background;
                var mainURI = (DocumentUri)"file:///home/project/main.ts";
                session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
                for (int i = 0; i < 3; i++)
                {
                    if (i != 0)
                    {
                        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/app.box", $"export const value = {i + 1};"));
                        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
                        {
                            Uri = (DocumentUri)"file:///home/project/app.box",
                            Type = FileChangeType.Changed,
                        } });
                    }
                    var languageService = session.GetLanguageService(ctx, mainURI);
                    var program = languageService.GetProgram();
                    var file = program.GetSourceFile((RootedFilePath)"/home/project/app.box");
                    Assert.NotNull(file);
                    var fileDiagnostics = program.GetSyntacticDiagnostics(ctx, file);
                    Assert.Single(fileDiagnostics);
                    Assert.Equal(Diagnostics.The_content_mapper_0_returned_virtual_extension_1_whose_module_format_does_not_match_declaration_output_2.Code(), fileDiagnostics[0].Code());
                    if (i != 0)
                    {
                        Assert.Equal(ProgramUpdateKind.Cloned, session.Snapshot().GetDefaultProject(mainURI).ProgramUpdateKind);
                    }
                    keys = [.. keys, ContentMappedParseCacheKey.ForFile(file)];
                }
                Assert.True(cache.Has(keys[keys.Length - 1]), "the program must retain its acquired transform bundle");
                if (mapper == ContentMapperTestUtil.SupplementalMapper)
                {
                    var languageService = session.GetLanguageService(ctx, mainURI);
                    Assert.Single(languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box").SupplementalSourceFiles());
                }
            }
        }
    }

    [Fact]
    public void ContentMapperLocaleChange()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """{ "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ] }""",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.VerbatimMapper),
            ["/home/project/app.box"] = "export const value = 1;\n",
            ["/home/project/main.ts"] = """import { value } from "./app.box"; value;""",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        var spawner = new recordingContentMapperSpawner { inner = ContentMapperTestUtil.NewSpawner() };
        init.Spawner = spawner;

        Lock localeMu = new();
        var currentLocale = Locale.Default;
        utils.Client().GetLocaleFunc = () =>
        {
            localeMu.Enter();
            using var defer19 = defer(localeMu.Exit);
            return currentLocale;
        };
        utils.Client().SetLocaleFunc = (string value) =>
        {
            var (updated, ok) = LocaleUtil.Parse(value);
            Assert.True(ok);
            localeMu.Enter();
            currentLocale = updated;
            localeMu.Exit();
        };

        var session = new Session(init);
        using var defer20 = defer(session.Close);
        var ctx = LocaleUtil.WithLocale(Context.Background, Locale.Default);
        var localeReads = utils.Client().GetLocaleCalls().Length;
        session.DidOpenFile(ctx, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, (DocumentUri)"file:///home/project/main.ts");
        // Snapshot adoption reads the current locale for its background work; project construction should not.
        Assert.Equal(localeReads + 1, utils.Client().GetLocaleCalls().Length);
        Assert.Equal((int)1, spawner.spawns.Load());

        var preferences = session.Config();
        preferences = preferences with { Locale = "fr" };
        session.Configure(preferences);
        Assert.Equal((int)1, spawner.closes.Load());

        session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/project/main.ts");
        Assert.Equal((int)2, spawner.spawns.Load());
    }

    [Fact]
    public void DynamicContentMapperInProject()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """{ "contentMappers": [ { "package": "mapper", "extensions": [".box"], "options": { "mode": "project" } } ] }""",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
            ["/home/project/mapper.config.json"] = """{ "version": 1 }""",
            ["/home/project/app.box"] = "export const value = 1;\n",
            ["/home/project/main.ts"] = """import { value } from "./app.box"; value;""",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer21 = defer(session.Close);

        session.DidOpenFile(Context.Background, (DocumentUri)"file:///home/project/main.ts", 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        var languageService = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/project/main.ts");
        var mappedFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
        Assert.NotNull(mappedFile);
        Assert.False(mappedFile.IsContentMapperFailureStub());

        var program = languageService.GetProgram();
        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/mapper.config.json", """{ "version": 2 }"""));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/mapper.config.json",
            Type = FileChangeType.Changed,
        } });
        languageService = session.GetLanguageService(Context.Background, (DocumentUri)"file:///home/project/main.ts");
        Assert.NotSame(program, languageService.GetProgram());
        mappedFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box");
        Assert.NotNull(mappedFile);
        Assert.False(mappedFile.IsContentMapperFailureStub());
    }

    [Fact]
    public void DynamicContentMapperRefreshesForSavedOverlay()
    {
        foreach (var test in new (string name, bool save, bool watch, bool editAfterSave, bool openAfterWatch, bool closeAfterSave)[]
        {
            (name: "save", save: true, watch: false, editAfterSave: false, openAfterWatch: false, closeAfterSave: false),
            (name: "watch", save: false, watch: true, editAfterSave: false, openAfterWatch: false, closeAfterSave: false),
            (name: "save and watch", save: true, watch: true, editAfterSave: false, openAfterWatch: false, closeAfterSave: false),
            (name: "save then edit", save: true, watch: false, editAfterSave: true, openAfterWatch: false, closeAfterSave: false),
            (name: "watch then open", save: false, watch: true, editAfterSave: false, openAfterWatch: true, closeAfterSave: false),
            (name: "save then close", save: true, watch: false, editAfterSave: false, openAfterWatch: false, closeAfterSave: true),
        })
        {
            // test.name
            {
                var files = new Dictionary<string, object>
                {
                    ["/home/project/tsconfig.json"] = """{ "contentMappers": [{ "package": "mapper", "extensions": [".box"] }] }""",
                    ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
                    ["/home/project/mapper.config.json"] = """{ "version": 1 }""",
                    ["/home/project/app.box"] = "export const value = 1;\n",
                    ["/home/project/main.ts"] = """import { value } from "./app.box"; value;""",
                };
                var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
                {
                    CurrentDirectory = (RootedDirectoryPath)"/home/project",
                    DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                    TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
                    PositionEncoding = PositionEncodingKind.UTF8,
                    RunExternalCode = true,
                }, null);
                var lifecycle = new ProjectLifecycle();
                init.Spawner = ContentMapperTestUtil.NewSpawnerWithProjectLifecycle(lifecycle);
                var session = new Session(init);
                using var defer22 = defer(session.Close);

                var ctx = Context.Background;
                var mainURI = (DocumentUri)"file:///home/project/main.ts";
                var configURI = (DocumentUri)"file:///home/project/mapper.config.json";
                session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
                if (!test.openAfterWatch)
                {
                    session.DidOpenFile(ctx, configURI, 1, (string)files["/home/project/mapper.config.json"], LanguageKind.JSON);
                }
                var languageService = session.GetLanguageService(ctx, mainURI);
                var opens = lifecycle.Opens;
                var closes = lifecycle.Closes;
                Assert.True(opens > 0);

                const string savedContent = """{ "version": 2 }""";
                if (!test.openAfterWatch)
                {
                    session.DidChangeFile(configURI, 2, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
                    {
                        WholeDocument = new TextDocumentContentChangeWholeDocument { Text = savedContent },
                    } });
                    // Flush the edit before saving; the mapper cannot observe unsaved overlay content.
                    languageService = session.GetLanguageService(ctx, mainURI);
                }
                Assert.Equal(opens, lifecycle.Opens);
                Assert.Equal(closes, lifecycle.Closes);
                var program = languageService.GetProgram();

                Assert.Null(utils.FS().WriteFile(configURI.FileName(), savedContent));
                if (test.save)
                {
                    session.DidSaveFile(configURI);
                }
                if (test.watch)
                {
                    session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = configURI, Type = FileChangeType.Changed } });
                }
                if (test.editAfterSave)
                {
                    session.DidChangeFile(configURI, 3, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
                    {
                        WholeDocument = new TextDocumentContentChangeWholeDocument { Text = """{ "version": 3 }""" },
                    } });
                }
                if (test.openAfterWatch)
                {
                    session.DidOpenFile(ctx, configURI, 1, savedContent, LanguageKind.JSON);
                }
                if (test.closeAfterSave)
                {
                    session.DidCloseFile(configURI);
                }
                session.WaitForBackgroundTasks();
                languageService = session.GetLanguageService(ctx, mainURI);
                Assert.Equal(closes + 1, lifecycle.Closes);
                Assert.Equal(opens + 1, lifecycle.Opens);
                Assert.NotSame(program, languageService.GetProgram());

                session.DidSaveFile(mainURI);
                session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = mainURI, Type = FileChangeType.Changed } });
                session.WaitForBackgroundTasks();
                session.GetLanguageService(ctx, mainURI);
                Assert.Equal(opens + 1, lifecycle.Opens);
            }
        }
    }

    [Fact]
    public void DynamicContentMapperRefreshesForWatchedOverlayAlias()
    {
        const string projectDirectory = "/home/project/node_modules/pkg";
        const string configContent = """{ "version": 1 }""";
        const string mainContent = """import { value } from "./app.box"; value;""";
        var files = new Dictionary<string, object>
        {
            [projectDirectory] = MapFS.Symlink("/packages/pkg"),
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
            ["/packages/pkg/tsconfig.json"] = """{ "compilerOptions": { "resolveJsonModule": true }, "files": ["main.ts", "mapper.config.json"], "contentMappers": [{ "package": "mapper", "extensions": [".box"] }] }""",
            ["/packages/pkg/mapper.config.json"] = configContent,
            ["/packages/pkg/app.box"] = "export const value = 1;\n",
            ["/packages/pkg/main.ts"] = mainContent,
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)projectDirectory,
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        var lifecycle = new ProjectLifecycle();
        init.Spawner = ContentMapperTestUtil.NewSpawnerWithProjectLifecycle(lifecycle);
        var session = new Session(init);
        using var defer23 = defer(session.Close);

        var ctx = Context.Background;
        var mainURI = (DocumentUri)((DocumentUri)("file://" + projectDirectory + "/main.ts"));
        var configURI = (DocumentUri)((DocumentUri)("file://" + projectDirectory + "/mapper.config.json"));
        session.DidOpenFile(ctx, mainURI, 1, mainContent, LanguageKind.TypeScript);
        session.GetLanguageService(ctx, mainURI);
        session.DidOpenFile(ctx, configURI, 1, configContent, LanguageKind.JSON);
        session.GetLanguageService(ctx, mainURI);
        var opens = lifecycle.Opens;
        var closes = lifecycle.Closes;
        Assert.True(opens > 0);

        session.DidChangeFile(configURI, 2, new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
        {
            WholeDocument = new TextDocumentContentChangeWholeDocument { Text = """{ "version": 3 }""" },
        } });
        session.GetLanguageService(ctx, mainURI);
        Assert.Equal(opens, lifecycle.Opens);
        Assert.Equal(closes, lifecycle.Closes);

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/packages/pkg/mapper.config.json", """{ "version": 2 }"""));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///packages/pkg/mapper.config.json",
            Type = FileChangeType.Changed,
        } });
        session.WaitForBackgroundTasks();
        session.GetLanguageService(ctx, mainURI);
        Assert.Equal(opens + 1, lifecycle.Opens);
        Assert.Equal(closes + 1, lifecycle.Closes);
        var (content, ok) = session.Snapshot().ReadFile(configURI.FileName());
        Assert.True(ok);
        Assert.Equal("""{ "version": 3 }""", content);
    }

    [Fact]
    public void DynamicContentMapperRefreshesForMixedWatchBatches()
    {
        foreach (var test in new (string name, Func<FileEvent[]> events)[]
        {
            (
                name: "excessive events",
                events: () =>
                {
                    var events = new FileEvent[1001];
                    for (int i = 0; i < events.Length; i++)
                    {
                        events[i] = new FileEvent { Uri = (DocumentUri)$"file:///home/project/noise-{i}.ts", Type = FileChangeType.Changed };
                    }
                    events[0] = new FileEvent { Uri = (DocumentUri)"file:///home/project/mapper.config.json", Type = FileChangeType.Changed };
                    events[1] = new FileEvent { Uri = (DocumentUri)"file:///home/project/main.ts", Type = FileChangeType.Changed };
                    return events;
                }
            ),
            (
                name: "changed files make project fully dirty before mapper deletion",
                events: () => new FileEvent[]
                {
                    new FileEvent { Uri = (DocumentUri)"file:///home/project/main.ts", Type = FileChangeType.Changed },
                    new FileEvent { Uri = (DocumentUri)"file:///home/project/app.box", Type = FileChangeType.Changed },
                    new FileEvent { Uri = (DocumentUri)"file:///home/project/mapper.config.json", Type = FileChangeType.Deleted },
                }
            ),
            (
                name: "changed files make project fully dirty before mapper creation",
                events: () => new FileEvent[]
                {
                    new FileEvent { Uri = (DocumentUri)"file:///home/project/main.ts", Type = FileChangeType.Changed },
                    new FileEvent { Uri = (DocumentUri)"file:///home/project/app.box", Type = FileChangeType.Changed },
                    new FileEvent { Uri = (DocumentUri)"file:///home/project/mapper.config.json", Type = FileChangeType.Created },
                }
            ),
        })
        {
            // test.name
            {
                var files = new Dictionary<string, object>
                {
                    ["/home/project/tsconfig.json"] = """{ "contentMappers": [{ "package": "mapper", "extensions": [".box"] }] }""",
                    ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
                    ["/home/project/mapper.config.json"] = """{ "version": 1 }""",
                    ["/home/project/app.box"] = "export const value = 1;\n",
                    ["/home/project/main.ts"] = """import { value } from "./app.box"; value;""",
                };
                var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
                {
                    CurrentDirectory = (RootedDirectoryPath)"/home/project",
                    DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                    TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
                    PositionEncoding = PositionEncodingKind.UTF8,
                    RunExternalCode = true,
                }, null);
                var lifecycle = new ProjectLifecycle();
                init.Spawner = ContentMapperTestUtil.NewSpawnerWithProjectLifecycle(lifecycle);
                var session = new Session(init);
                using var defer24 = defer(session.Close);

                var ctx = Context.Background;
                var mainURI = (DocumentUri)"file:///home/project/main.ts";
                session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
                session.GetLanguageService(ctx, mainURI);
                Assert.Equal((int)1, lifecycle.Opens);
                Assert.Equal((int)0, lifecycle.Closes);

                session.DidChangeWatchedFiles(test.events());
                session.WaitForBackgroundTasks();
                session.GetLanguageService(ctx, mainURI);
                Assert.Equal((int)1, lifecycle.Closes);
                Assert.Equal((int)2, lifecycle.Opens);
            }
        }
    }

    [Fact]
    public void UnusedDynamicContentMapperIsNotOpened()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """{ "contentMappers": [{ "package": "mapper", "extensions": [".box"] }] }""",
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
            ["/home/project/main.ts"] = "export const value = 1;",
        };
        var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        var lifecycle = new ProjectLifecycle();
        init.Spawner = ContentMapperTestUtil.NewSpawnerWithProjectLifecycle(lifecycle);
        var session = new Session(init);
        using var defer25 = defer(session.Close);

        var uri = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(Context.Background, uri, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, uri);
        Assert.Equal((int)0, lifecycle.Opens);
    }

    [Fact]
    public void ContentMappersInParallelProjectReferences()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "files": ["src/index.d.ts"],
                "references": [{ "path": "./a" }, { "path": "./b" }]
            }
            """,
            ["/home/project/src/index.d.ts"] = "export {};",
            ["/home/project/a/tsconfig.json"] = """
            {
                "compilerOptions": { "composite": true },
                "files": ["../src/index.d.ts"],
                "contentMappers": [{ "package": "mapper", "extensions": [".vue"] }]
            }
            """,
            ["/home/project/b/tsconfig.json"] = """
            {
                "compilerOptions": { "composite": true },
                "files": ["../src/index.d.ts"],
                "contentMappers": [{ "package": "mapper", "extensions": [".svelte"] }]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer26 = defer(session.Close);

        var uri = (DocumentUri)"file:///home/project/src/index.d.ts";
        session.DidOpenFile(Context.Background, uri, 1, (string)files["/home/project/src/index.d.ts"], LanguageKind.TypeScript);
        session.WaitForBackgroundTasks();
        var calls = utils.Client().RegisterContentMapperSelectorsCalls();
        Assert.True(calls.Length > 0);
        Assert.Equal(new ContentMapperSelector[]
        {
            new ContentMapperSelector { Pattern = "**/*.svelte", Extension = ".svelte" },
            new ContentMapperSelector { Pattern = "**/*.vue", Extension = ".vue" },
        }, calls[calls.Length - 1].Selectors);
    }

    [Fact]
    public void ContentMapperOpenFileExcludedByConfigChange()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": true },
                "include": ["src"],
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/project/src/app.box"] = "export const version = #{target};\n",
            ["/home/project/src/main.ts"] = "export const main = true;\n",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer27 = defer(session.Close);

        var ctx = Context.Background;
        var boxURI = (DocumentUri)"file:///home/project/src/app.box";
        session.SetContentMapperContributions(ctx, new ContentMapperContributions(new Mapper[] { new Mapper
            {
                Package = "test.extension",
                Extensions = new string[] { ".box" },
                Name = "mapper",
                Version = "1.0.0",
                Exec = new string[] { ContentMapperTestUtil.TransformingMapper },
                CompilerOptions = ContentMapperTestUtil.DeclaredOptions,
                PackageDirectory = (RootedDirectoryPath)"/home/project",
                ContributionID = "test.extension[0]",
            } }, new string[] { ".box" }), null);
        session.DidOpenFile(ctx, boxURI, 1, (string)files["/home/project/src/app.box"], (LanguageKind)"box");
        var languageService = session.GetLanguageService(ctx, boxURI);
        Assert.NotNull(languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/src/app.box"));

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/tsconfig.json", """
        {
            "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler", "strict": true },
            "include": ["src/**/*.ts"],
            "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
        }
        """));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/tsconfig.json",
            Type = FileChangeType.Changed,
        } });
        session.WaitForBackgroundTasks();

        // The background update removes app.box from the configured project, but inferred
        // project cleanup is deferred until the next file open.
        Assert.Null(session.Snapshot().GetDefaultProject(boxURI));
        var mainURI = (DocumentUri)"file:///home/project/src/main.ts";
        session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/src/main.ts"], LanguageKind.TypeScript);

        languageService = session.GetLanguageService(ctx, boxURI);
        var defaultProject = session.Snapshot().GetDefaultProject(boxURI);
        Assert.NotNull(defaultProject);
        Assert.Equal(ProjectKind.Inferred, defaultProject.Kind);
        var boxFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/src/app.box");
        Assert.NotNull(boxFile);
        Assert.True(boxFile.ContentMapper() != "", "expected app.box to retain its content mapper");
        Assert.False(boxFile.Text().Contains("#{target}", StringComparison.Ordinal), $"expected app.box to be transformed: \"{boxFile.Text()}\"");
    }

    [Fact]
    public void ContentMapperRemovalWithOpenFile()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/project/app.box"] = "export const version = #{target};\n",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        var spawner = new recordingContentMapperSpawner { inner = ContentMapperTestUtil.NewSpawner() };
        init.Spawner = spawner;
        var session = new Session(init);
        using var defer28 = defer(session.Close);

        var ctx = Context.Background;
        var boxURI = (DocumentUri)"file:///home/project/app.box";
        session.DidOpenFile(ctx, boxURI, 1, (string)files["/home/project/app.box"], (LanguageKind)"box");
        var languageService = session.GetLanguageService(ctx, boxURI);
        Assert.True(languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/app.box").ContentMapper() != "");
        Assert.Equal((int)1, spawner.spawns.Load());
        Assert.Equal((int)0, spawner.closes.Load());
        for (int version = (int)2; version <= 4; version++)
        {
            session.DidChangeFile(boxURI, version, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument { WholeDocument = new TextDocumentContentChangeWholeDocument { Text = $$"""
                export const version = {{version}};

                """ } },
            });
            session.GetLanguageService(ctx, boxURI);
            Assert.Equal((int)1, spawner.spawns.Load());
            Assert.Equal((int)0, spawner.closes.Load());
        }
        var oldSnapshot = session.AcquireSnapshotForDocument(ctx, boxURI);

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/tsconfig.json", """
        {
            "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" }
        }
        """));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
        {
            Uri = (DocumentUri)"file:///home/project/tsconfig.json",
            Type = FileChangeType.Changed,
        } });

        Assert.Contains("no project found", Assert.Throws<NoProjectException>(() => session.GetLanguageService(ctx, boxURI)).Message);
        Assert.NotNull(session.Snapshot().GetFile((RootedFilePath)"/home/project/app.box"));
        Assert.Null(session.Snapshot().GetDefaultProject(boxURI));

        session.WaitForBackgroundTasks();
        Assert.Equal((int)0, spawner.closes.Load());
        oldSnapshot.Deref();
        Assert.Equal((int)1, spawner.closes.Load());
        var calls = utils.Client().RegisterContentMapperSelectorsCalls();
        Assert.True(calls.Length > 0, "expected content mapper registration updates");
        Assert.Empty(calls[calls.Length - 1].Selectors);

        session.DidCloseFile(boxURI);
        Assert.Contains("no project found", Assert.Throws<NoProjectException>(() => session.GetLanguageService(ctx, boxURI)).Message);
    }

    [Fact]
    public void ContentMapperProcessSharedAcrossProjects()
    {
        Func<string, string> config = (string extension) => $$"""
        {
            "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
            "contentMappers": [ { "package": "mapper", "extensions": ["{{extension}}"] } ]
        }
        """;
        var files = new Dictionary<string, object>
        {
            ["/home/a/tsconfig.json"] = config(".box"),
            ["/home/a/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/a/app.box"] = "export const a = 1;\n",
            ["/home/b/tsconfig.json"] = config(".panel"),
            ["/home/b/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/b/app.panel"] = "export const b = 1;\n",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        var spawner = new recordingContentMapperSpawner { inner = ContentMapperTestUtil.NewSpawner() };
        init.Spawner = spawner;
        var session = new Session(init);
        using var defer29 = defer(session.Close);

        var ctx = Context.Background;
        var aURI = (DocumentUri)"file:///home/a/app.box";
        var bURI = (DocumentUri)"file:///home/b/app.panel";
        session.DidOpenFile(ctx, aURI, 1, (string)files["/home/a/app.box"], (LanguageKind)"box");
        session.GetLanguageService(ctx, aURI);
        session.DidOpenFile(ctx, bURI, 1, (string)files["/home/b/app.panel"], (LanguageKind)"panel");
        session.GetLanguageService(ctx, bURI);
        Assert.Equal((int)1, spawner.spawns.Load());

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/a/tsconfig.json", "{}"));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///home/a/tsconfig.json", Type = FileChangeType.Changed } });
        Assert.Contains("no project found", Assert.Throws<NoProjectException>(() => session.GetLanguageService(ctx, aURI)).Message);
        Assert.Equal((int)0, spawner.closes.Load());

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/b/tsconfig.json", "{}"));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///home/b/tsconfig.json", Type = FileChangeType.Changed } });
        Assert.Contains("no project found", Assert.Throws<NoProjectException>(() => session.GetLanguageService(ctx, bURI)).Message);
        Assert.Equal((int)1, spawner.closes.Load());
    }

    [Fact]
    public void ContentMapperInferredProjectUsesExtensionContributions()
    {
        var files = new Dictionary<string, object>
        {
            ["/home/configured/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/configured/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/configured/main.ts"] = "export const main = true;\n",
            ["/home/loose/app.box"] = "export const version = #{target};\n",
        };
        var (init, _) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer30 = defer(session.Close);

        var ctx = Context.Background;
        var configuredURI = (DocumentUri)"file:///home/configured/main.ts";
        session.DidOpenFile(ctx, configuredURI, 1, (string)files["/home/configured/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, configuredURI);

        var boxURI = (DocumentUri)"file:///home/loose/app.box";
        session.DidOpenFile(ctx, boxURI, 1, (string)files["/home/loose/app.box"], (LanguageKind)"box");
        Assert.Contains("no project found", Assert.Throws<NoProjectException>(() => session.GetLanguageService(ctx, boxURI)).Message);
        session.SetContentMapperContributions(ctx, new ContentMapperContributions(new Mapper[] { new Mapper
            {
                Package = "test.extension",
                Extensions = new string[] { ".box" },
                Name = "mapper",
                Version = "1.0.0",
                Exec = new string[] { ContentMapperTestUtil.TransformingMapper },
                CompilerOptions = ContentMapperTestUtil.DeclaredOptions,
                PackageDirectory = (RootedDirectoryPath)"/home",
                ContributionID = "test.extension[0]",
            } }, new string[] { ".box" }), new DocumentUri[] { boxURI });
        var languageService = session.GetLanguageService(ctx, boxURI);
        var defaultProject = session.Snapshot().GetDefaultProject(boxURI);
        Assert.NotNull(defaultProject);
        Assert.Equal(ProjectKind.Inferred, defaultProject.Kind);
        var boxFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/loose/app.box");
        Assert.NotNull(boxFile);
        Assert.True(boxFile.ContentMapper() != "", "expected loose app.box to use the extension contribution");
        Assert.False(boxFile.Text().Contains("#{target}", StringComparison.Ordinal), $"expected loose app.box to be transformed: \"{boxFile.Text()}\"");
    }

    [Fact]
    public void ContentMapperInferredProjectSurvivesTypingsInstall()
    {
        // A loose content-mapped file lands in the inferred project with an extension content mapper.
        // When ATA finishes installing typings, the inferred program rebuilds with the
        // typings-augmented command line; if that command line drops the content mappers, the
        // otherwise unsupported root file is parsed as plain TypeScript with an unknown script kind and the
        // server panics.
        var files = new Dictionary<string, object>
        {
            ["/home/configured/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/configured/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/configured/main.ts"] = "export const main = true;\n",
            ["/home/loose/app.box"] = "export const version = #{target};\n",
            ["/home/package.json"] = """{"name":"loose","dependencies":{"jquery":"^3.1.0"}}""",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            LoggingEnabled = true,
            RunExternalCode = true,
        }, new TypingsInstallerSetup
        {
            PackageToFile = new Dictionary<string, string>
            {
                ["jquery"] = "declare const $: { x: number }",
            },
        });
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer31 = defer(session.Close);

        var ctx = Context.Background;
        session.SetContentMapperContributions(ctx, new ContentMapperContributions(new Mapper[] { new Mapper
            {
                Package = "test.extension",
                Extensions = new string[] { ".box" },
                Name = "mapper",
                Version = "1.0.0",
                Exec = new string[] { ContentMapperTestUtil.TransformingMapper },
                CompilerOptions = ContentMapperTestUtil.DeclaredOptions,
                PackageDirectory = (RootedDirectoryPath)"/home",
                ContributionID = "test.extension[0]",
            } }, new string[] { ".box" }), null);
        var configuredURI = (DocumentUri)"file:///home/configured/main.ts";
        session.DidOpenFile(ctx, configuredURI, 1, (string)files["/home/configured/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, configuredURI);

        var boxURI = (DocumentUri)"file:///home/loose/app.box";
        session.DidOpenFile(ctx, boxURI, 1, (string)files["/home/loose/app.box"], (LanguageKind)"box");
        session.GetLanguageService(ctx, boxURI);
        Assert.Equal(ProjectKind.Inferred, session.Snapshot().GetDefaultProject(boxURI).Kind);

        // Let ATA install the typings in the background.
        session.WaitForBackgroundTasks();
        Assert.True(utils.NpmExecutor().NpmInstallCalls().Length > 0, "expected ATA to install typings");

        // Applying the typings change rebuilds the inferred program with the typings-augmented
        // command line. The content mappers must survive that rebuild.
        var languageService = session.GetLanguageService(ctx, boxURI);
        var boxFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/loose/app.box");
        Assert.NotNull(boxFile);
        Assert.True(boxFile.ContentMapper() != "", "expected loose app.box to keep its content mapper after typings install");
        Assert.False(boxFile.Text().Contains("#{target}", StringComparison.Ordinal), $"expected loose app.box to be transformed after typings install: \"{boxFile.Text()}\"");
        SourceFile typingsFile = null;
        foreach (var file in languageService.GetProgram().SourceFiles())
        {
            if (file.FileName().AsString().EndsWith("@types/jquery/index.d.ts", StringComparison.Ordinal))
            {
                typingsFile = file;
                break;
            }
        }
        Assert.NotNull(typingsFile);
    }

    [Fact]
    public void ContentMapperCreatedFileAdoptedByConfiguredProject()
    {
        // A content-mapped file created while the server is running must be adopted by the
        // configured project: the created-file root matching has to account for the content
        // mapper extensions, otherwise the file falls into the inferred project until a full
        // project reload.
        var files = new Dictionary<string, object>
        {
            ["/home/project/tsconfig.json"] = """
            {
                "compilerOptions": { "target": "es2020", "module": "esnext", "moduleResolution": "bundler" },
                "contentMappers": [ { "package": "mapper", "extensions": [".box"] } ]
            }
            """,
            ["/home/project/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.TransformingMapper),
            ["/home/project/main.ts"] = "export const main = true;\n",
        };
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/home/project",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            RunExternalCode = true,
        }, null);
        init.Spawner = ContentMapperTestUtil.NewSpawner();
        var session = new Session(init);
        using var defer32 = defer(session.Close);

        var ctx = Context.Background;
        var mainURI = (DocumentUri)"file:///home/project/main.ts";
        session.DidOpenFile(ctx, mainURI, 1, (string)files["/home/project/main.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(ctx, mainURI);

        Assert.Null(utils.FS().WriteFile((RootedFilePath)"/home/project/new.box", "export const version = #{target};\n"));
        session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent { Uri = (DocumentUri)"file:///home/project/new.box", Type = FileChangeType.Created } });
        var boxURI = (DocumentUri)"file:///home/project/new.box";
        session.DidOpenFile(ctx, boxURI, 1, "export const version = #{target};\n", (LanguageKind)"box");
        var languageService = session.GetLanguageService(ctx, boxURI);
        var defaultProject = session.Snapshot().GetDefaultProject(boxURI);
        Assert.NotNull(defaultProject);
        Assert.Equal(ProjectKind.Configured, defaultProject.Kind);
        var boxFile = languageService.GetProgram().GetSourceFile((RootedFilePath)"/home/project/new.box");
        Assert.NotNull(boxFile);
        Assert.False(boxFile.Text().Contains("#{target}", StringComparison.Ordinal), $"expected new.box to be transformed: \"{boxFile.Text()}\"");
    }
}

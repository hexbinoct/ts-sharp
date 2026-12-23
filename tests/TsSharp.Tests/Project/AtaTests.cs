// Ported from TypeScript v7.1.2: tsc/internal/project/ata/ata_test.go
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

public sealed class AtaTests
{
    public sealed class ATATests
    {
        [Fact]
        public void NoTypingsCacheDisablesAcquisition()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = """const $ = require("jquery");""",
                ["/user/username/projects/project/jsconfig.json"] = """
                {
                    "typeAcquisition": { "enable": true }
                }
                """,
            };
            var (session, utils) = ProjectTestUtil.SetupWithOptionsAndTypingsInstaller(files, new SessionOptions
            {
                CurrentDirectory = TsPathUtil.RootedDirectoryPathFromNormalized("/"),
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                WatchEnabled = true,
            }, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "export const x: number;",
                },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            var ls = session.GetLanguageService(Context.Background, uri);
            Assert.NotNull(ls.GetProgram().GetSourceFile((RootedFilePath)"/user/username/projects/project/app.js"));
            Assert.Empty(utils.NpmExecutor().NpmInstallCalls());
            Assert.False(session.FS().FileExists(ProjectTestUtil.TestTypingsDirectory.ResolveFile("package.json")));
        }

        [Fact]
        public void LocalModuleShouldNotBePickedUp()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "const c = require('./config');",
                ["/user/username/projects/project/config.js"] = "export let x = 1",
                ["/user/username/projects/project/jsconfig.json"] = """
                {
                        "compilerOptions": { "moduleResolution": "commonjs" },
                        "typeAcquisition": { "enable": true }
                }
                """,
            };

            var testOptions = new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "config" },
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, testOptions);
            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            var content = (string)files["/user/username/projects/project/app.js"];

            // Open the file
            session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();
            var ls = session.GetLanguageService(Context.Background, uri);
            // Verify the local config.js file is included in the program
            var program = ls.GetProgram();
            Assert.NotNull(program);
            var configFile = program.GetSourceFile((RootedFilePath)"/user/username/projects/project/config.js");
            Assert.NotNull(configFile);

            // Verify that only types-registry was installed (no @types/config since it's a local module)
            var npmCalls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Single(npmCalls);
            Assert.Equal("types-registry@latest", npmCalls[0].NpmInstallArgs[2]);
        }

        [Fact]
        public void ConfiguredProjects()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/tsconfig.json"] = """
                {
                    "compilerOptions": { "allowJs": true },
                    "typeAcquisition": { "enable": true },
                }
                """,
                ["/user/username/projects/project/package.json"] = """
                {
                    "name": "test",
                    "dependencies": {
                        "jquery": "^3.1.0"
                    }
                }
                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const $: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();
            var npmCalls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, npmCalls.Length);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, npmCalls[0].Cwd);
            Assert.Equal("types-registry@latest", npmCalls[0].NpmInstallArgs[2]);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, npmCalls[1].Cwd);
            Assert.True(npmCalls[1].NpmInstallArgs.Contains("@types/jquery@latest"));
            Assert.Single(utils.Client().RefreshDiagnosticsCalls());
        }

        [Fact]
        public void InferredProjects()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """
                {
                    "name": "test",
                    "dependencies": {
                        "jquery": "^3.1.0"
                    }
                }
                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const $: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();
            // Check that npm install was called twice
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[0].Cwd);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[1].Cwd);
            Assert.Equal("@types/jquery@latest", calls[1].NpmInstallArgs[2]);

            // Verify the types file was installed
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js");
            var program = ls.GetProgram();
            var jqueryTypesFile = program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts"));
            Assert.NotNull(jqueryTypesFile);
        }

        [Fact]
        public void TypeAcquisitionWithDisableFilenameBasedTypeAcquisitionTrue()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/jquery.js"] = "",
                ["/user/username/projects/project/tsconfig.json"] = """
                {
                    "compilerOptions": { "allowJs": true },
                    "typeAcquisition": { "enable": true, "disableFilenameBasedTypeAcquisition": true }
                }
                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "jquery" },
            });

            // Should only get types-registry install, no jquery install since filename-based acquisition is disabled
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/jquery.js", 1, (string)files["/user/username/projects/project/jquery.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Check that npm install was called once (only types-registry)
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Single(calls);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[0].Cwd);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
        }

        [Fact]
        public void DiscoverFromNodeModules()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """
                {
                    "dependencies": {
                        "jquery": "1.0.0"
                    }
                }
                """,
                ["/user/username/projects/project/jsconfig.json"] = "{}",
                ["/user/username/projects/project/node_modules/commander/index.js"] = "",
                ["/user/username/projects/project/node_modules/commander/package.json"] = """{ "name": "commander" }""",
                ["/user/username/projects/project/node_modules/jquery/index.js"] = "",
                ["/user/username/projects/project/node_modules/jquery/package.json"] = """{ "name": "jquery" }""",
                ["/user/username/projects/project/node_modules/jquery/nested/package.json"] = """{ "name": "nested" }""",
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "nested", "commander" },
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const jquery: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Check that npm install was called twice
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[0].Cwd);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[1].Cwd);
            Assert.Equal("@types/jquery@latest", calls[1].NpmInstallArgs[2]);
        }

        [Fact]
        public void DiscoverFromNodeModulesEmptyTypes()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """{"dependencies": {"jquery": "1.0.0"}}""",
                ["/user/username/projects/project/jsconfig.json"] = """{"compilerOptions": {"types": []}}""",
                ["/user/username/projects/project/node_modules/commander/index.js"] = "",
                ["/user/username/projects/project/node_modules/commander/package.json"] = """{ "name": "commander" }""",
                ["/user/username/projects/project/node_modules/jquery/index.js"] = "",
                ["/user/username/projects/project/node_modules/jquery/package.json"] = """{ "name": "jquery" }""",
                ["/user/username/projects/project/node_modules/jquery/nested/package.json"] = """{ "name": "nested" }""",
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "nested", "commander" },
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const jquery: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Only types-registry should be installed
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Single(calls);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
        }

        [Fact]
        public void DiscoverFromNodeModulesExplicitTypes()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """{"dependencies": {"jquery": "1.0.0"}}""",
                ["/user/username/projects/project/jsconfig.json"] = """{"compilerOptions": {"types": ["jquery"]}}""",
                ["/user/username/projects/project/node_modules/commander/index.js"] = "",
                ["/user/username/projects/project/node_modules/commander/package.json"] = """{ "name": "commander" }""",
                ["/user/username/projects/project/node_modules/jquery/index.js"] = "",
                ["/user/username/projects/project/node_modules/jquery/package.json"] = """{ "name": "jquery" }""",
                ["/user/username/projects/project/node_modules/jquery/nested/package.json"] = """{ "name": "nested" }""",
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "nested", "commander" },
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const jquery: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Only types-registry should be installed
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Single(calls);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
        }

        [Fact]
        public void DiscoverFromNodeModulesEmptyTypesHasImport()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = """import "jquery";""",
                ["/user/username/projects/project/package.json"] = """{"dependencies": {"jquery": "1.0.0"}}""",
                ["/user/username/projects/project/jsconfig.json"] = """{"compilerOptions": {"types": []}}""",
                ["/user/username/projects/project/node_modules/commander/index.js"] = "",
                ["/user/username/projects/project/node_modules/commander/package.json"] = """{ "name": "commander" }""",
                ["/user/username/projects/project/node_modules/jquery/index.js"] = "",
                ["/user/username/projects/project/node_modules/jquery/package.json"] = """{ "name": "jquery" }""",
                ["/user/username/projects/project/node_modules/jquery/nested/package.json"] = """{ "name": "nested" }""",
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "nested", "commander" },
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const jquery: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // types-registry + jquery types
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
            Assert.True(calls[1].NpmInstallArgs.Contains("@types/jquery@latest"));
        }

        [Fact]
        public void DiscoverFromBowerComponents()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/jsconfig.json"] = "{}",
                ["/user/username/projects/project/bower_components/jquery/index.js"] = "",
                ["/user/username/projects/project/bower_components/jquery/bower.json"] = """{ "name": "jquery" }""",
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const jquery: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Check that npm install was called twice
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[0].Cwd);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[1].Cwd);
            Assert.Equal("@types/jquery@latest", calls[1].NpmInstallArgs[2]);

            // Verify the types file was installed
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js");
            var jqueryTypesFile = ls.GetProgram().GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts"));
            Assert.NotNull(jqueryTypesFile);
        }

        [Fact]
        public void DiscoverFromBowerJson()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/jsconfig.json"] = "{}",
                ["/user/username/projects/project/bower.json"] = """
                {
                    "dependencies": {
                        "jquery": "^3.1.0"
                    }
                }
                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const jquery: { x: number }",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Check that npm install was called twice
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[0].Cwd);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[1].Cwd);
            Assert.Equal("@types/jquery@latest", calls[1].NpmInstallArgs[2]);

            // Verify the types file was installed
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js");
            var jqueryTypesFile = ls.GetProgram().GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts"));
            Assert.NotNull(jqueryTypesFile);
        }

        [Fact]
        public void MalformedPackageJsonShouldBeWatched()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """{"dependencies": { "co } }""",
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["commander"] = "export let x: number",
                },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Initially only types-registry update attempted
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Single(calls);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);

            // Fix package.json and notify watcher
            Assert.Null(utils.FS().WriteFile(
                (RootedFilePath)"/user/username/projects/project/package.json",
                """{ "dependencies": { "commander": "0.0.2" } }"""));
            session.DidChangeWatchedFiles(new FileEvent[] { new FileEvent
            {
                Type = FileChangeType.Changed,
                Uri = (DocumentUri)"file:///user/username/projects/project/package.json",
            } });
            // diagnostics refresh triggered - simulate by getting the language service
            session.GetLanguageService(Context.Background, uri);
            session.WaitForBackgroundTasks();

            calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.True(calls[1].NpmInstallArgs.Contains("@types/commander@latest"));

            // Verify types file present
            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            Assert.NotNull(program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/commander/index.d.ts")));
        }

        [Fact]
        public void ShouldRedoResolutionThatResolvedToJsFileAfterTypingsAreInstalled()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "\\n                import * as commander from \"commander\";\\n            ",
                ["/user/username/projects/node_modules/commander/index.js"] = "module.exports = 0",
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["commander"] = "export let commander: number",
                },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.True(calls[1].NpmInstallArgs.Contains("@types/commander@latest"));

            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            // Types file present
            Assert.NotNull(program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/commander/index.d.ts")));
            // JS resolution should be dropped
            Assert.Null(program.GetSourceFile((RootedFilePath)"/user/username/projects/node_modules/commander/index.js"));
        }

        [Fact]
        public void ExpiredCacheEntryInferredProjectShouldInstallTypings()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """{"name":"test","dependencies":{"jquery":"^3.1.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts"] = "export const x = 10;",
                [ProjectTestUtil.TestTypingsLocation + "/package.json"] = """{"dependencies":{"types-registry":"^0.1.317"},"devDependencies":{"@types/jquery":"^1.0.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/package-lock.json"] = """{"dependencies":{"@types/jquery":{"version":"1.0.0"}}}""",
            };

            var (session, _) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "export const y = 10",
                },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            // Expect updated content from installed typings
            Assert.Equal("export const y = 10", program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts")).Text());
        }

        [Fact]
        public void NonExpiredCacheEntryInferredProjectShouldNotInstallTypings()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """{"name":"test","dependencies":{"jquery":"^3.1.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts"] = "export const x = 10;",
                [ProjectTestUtil.TestTypingsLocation + "/package.json"] = """{"dependencies":{"types-registry":"^0.1.317"},"devDependencies":{"@types/jquery":"^1.3.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/package-lock.json"] = """{"dependencies":{"@types/jquery":{"version":"1.3.0"}}}""",
            };

            var (session, _) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "jquery" },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            // Expect existing content unchanged
            Assert.Equal("export const x = 10;", program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts")).Text());
        }

        [Fact(Skip = "Go skips it: \"Todo - implement removing local @types from include list\"")]
        public void DeduplicateFromLocalTypesPackages()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/node_modules/@types/node/index.d.ts"] = "declare var node;",
                ["/user/username/projects/project/jsconfig.json"] = """
                {
                    "typeAcquisition": { "include": ["node"] }
                }
                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "node" },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Only the types-registry should be installed; @types/node should NOT be installed since it exists locally
            var npmCalls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Single(npmCalls);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, npmCalls[0].Cwd);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, npmCalls[0].NpmInstallArgs);

            // And the program should include the local @types/node declaration file
            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            Assert.NotNull(program.GetSourceFile((RootedFilePath)"/user/username/projects/project/node_modules/@types/node/index.d.ts"));
        }

        [Fact]
        public void ExpiredCacheEntryInferredProjectShouldInstallTypingsLockfile3()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """{"name":"test","dependencies":{"jquery":"^3.1.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts"] = "export const x = 10;",
                [ProjectTestUtil.TestTypingsLocation + "/package.json"] = """{"dependencies":{"types-registry":"^0.1.317"},"devDependencies":{"@types/jquery":"^1.0.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/package-lock.json"] = """{"packages":{"node_modules/@types/jquery":{"version":"1.0.0"}}}""",
            };

            var (session, _) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "export const y = 10",
                },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            // Expect updated content from installed typings
            Assert.Equal("export const y = 10", program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts")).Text());
        }

        [Fact]
        public void NonExpiredCacheEntryInferredProjectShouldNotInstallTypingsLockfile3()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """{"name":"test","dependencies":{"jquery":"^3.1.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts"] = "export const x = 10;",
                [ProjectTestUtil.TestTypingsLocation + "/package.json"] = """{"dependencies":{"types-registry":"^0.1.317"},"devDependencies":{"@types/jquery":"^1.3.0"}}""",
                [ProjectTestUtil.TestTypingsLocation + "/package-lock.json"] = """{"packages":{"node_modules/@types/jquery":{"version":"1.3.0"}}}""",
            };

            var (session, _) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                TypesRegistry = new string[] { "jquery" },
            });

            var uri = (DocumentUri)"file:///user/username/projects/project/app.js";
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            var ls = session.GetLanguageService(Context.Background, uri);
            var program = ls.GetProgram();
            // Expect existing content unchanged
            Assert.Equal("export const x = 10;", program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/jquery/index.d.ts")).Text());
        }

        [Fact]
        public void ShouldInstallTypingsForUnresolvedImports()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = """

                    import * as fs from "fs";
                    import * as commander from "commander";
                    import * as component from "@ember/component";

                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["node"] = "export let node: number",
                    ["commander"] = "export let commander: number",
                    ["ember__component"] = "export let ember__component: number",
                },
            });

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // Check that npm install was called twice
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[0].Cwd);
            Assert.Equal(new string[] { "install", "--ignore-scripts", "types-registry@latest" }, calls[0].NpmInstallArgs);

            // The second call should install all three packages at once
            Assert.Equal(ProjectTestUtil.TestTypingsDirectory, calls[1].Cwd);
            Assert.Equal("install", calls[1].NpmInstallArgs[0]);
            Assert.Equal("--ignore-scripts", calls[1].NpmInstallArgs[1]);
            // Check that all three packages are in the install command
            var installArgs = calls[1].NpmInstallArgs;
            Assert.True(installArgs.Contains("@types/ember__component@latest"));
            Assert.True(installArgs.Contains("@types/commander@latest"));
            Assert.True(installArgs.Contains("@types/node@latest"));

            // Verify the types files were installed
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js");
            var program = ls.GetProgram();
            var nodeTypesFile = program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/node/index.d.ts"));
            Assert.NotNull(nodeTypesFile);
            var commanderTypesFile = program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/commander/index.d.ts"));
            Assert.NotNull(commanderTypesFile);
            var emberComponentTypesFile = program.GetSourceFile((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/ember__component/index.d.ts"));
            Assert.NotNull(emberComponentTypesFile);
        }

        // Test that ATA works correctly when `WatchEnabled` is false but `TypingsLocation` is set.
        // Previously if `WatchEnabled` was false but `TypingsLocation` was set, ATA would run but
        // crash when cloning file-watcher data for a new snapshot.
        [Fact]
        public void ATAWithWatchEnabledFalseShouldNotPanic()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """
                {
                    "name": "test",
                    "dependencies": {
                        "jquery": "^3.1.0"
                    }
                }
                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithOptionsAndTypingsInstaller(files, new SessionOptions
            {
                CurrentDirectory = (RootedDirectoryPath)"/",
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
                PositionEncoding = PositionEncodingKind.UTF8,
                WatchEnabled = false,
                LoggingEnabled = true,
            }, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const $: { x: number }",
                },
            });

            // Open a file to trigger project creation and ATA.
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            // ATA should have run
            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Equal(2, calls.Length);

            // Getting the language service should not panic after
            // applying ATA changes and grabbing the latest snapshot.
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js");
            Assert.NotNull(ls);
        }

        private static (string name, Dictionary<string, object> config)[] ataDisabledCases => new (string name, Dictionary<string, object> config)[]
        {
            (
                name: "unified setting",
                config: new Dictionary<string, object>
                {
                    ["js/ts"] = new Dictionary<string, object>
                    {
                        ["tsserver"] = new Dictionary<string, object>
                        {
                            ["automaticTypeAcquisition"] = new Dictionary<string, object>
                            {
                                ["enabled"] = false,
                            },
                        },
                    },
                }
            ),
            (
                name: "deprecated setting",
                config: new Dictionary<string, object>
                {
                    ["typescript"] = new Dictionary<string, object>
                    {
                        ["disableAutomaticTypeAcquisition"] = true,
                    },
                }
            ),
        };

        /* SETUP
        foreach (var tc in ataDisabledCases)
        {
            // "ATA disabled via "+tc.name
            {
                var files = new Dictionary<string, object>
                {
                    ["/user/username/projects/project/app.js"] = "",
                    ["/user/username/projects/project/package.json"] = """
                    {
                        "name": "test",
                        "dependencies": {
                            "jquery": "^3.1.0"
                        }
                    }
                    """,
                };

                var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
                {
                    PackageToFile = new Dictionary<string, string>
                    {
                        ["jquery"] = "declare const $: { x: number }",
                    },
                });

                session.Configure(UserPreferences.ParseUserPreferences(tc.config));
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
                session.WaitForBackgroundTasks();

                var calls = utils.NpmExecutor().NpmInstallCalls();
                Assert.Empty(calls);
            }
        }
        */
        [Fact]
        public void ATAReEnabledAfterBeingDisabledTriggersDiagnosticsRefresh()
        {
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/project/app.js"] = "",
                ["/user/username/projects/project/package.json"] = """
                {
                    "name": "test",
                    "dependencies": {
                        "jquery": "^3.1.0"
                    }
                }
                """,
            };

            var (session, utils) = ProjectTestUtil.SetupWithTypingsInstaller(files, new TypingsInstallerSetup
            {
                PackageToFile = new Dictionary<string, string>
                {
                    ["jquery"] = "declare const $: { x: number }",
                },
            });

            // Disable ATA
            session.Configure(UserPreferences.ParseUserPreferences(new Dictionary<string, object>
            {
                ["js/ts"] = new Dictionary<string, object>
                {
                    ["tsserver"] = new Dictionary<string, object>
                    {
                        ["automaticTypeAcquisition"] = new Dictionary<string, object>
                        {
                            ["enabled"] = false,
                        },
                    },
                },
            }));

            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/project/app.js", 1, (string)files["/user/username/projects/project/app.js"], LanguageKind.JavaScript);
            session.WaitForBackgroundTasks();

            var calls = utils.NpmExecutor().NpmInstallCalls();
            Assert.Empty(calls);

            var baselineRefreshCount = utils.Client().RefreshDiagnosticsCalls().Length;

            // Re-enable ATA
            session.Configure(UserPreferences.ParseUserPreferences(new Dictionary<string, object>()));
            session.WaitForBackgroundTasks();

            var refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
            Assert.True(refreshCount > baselineRefreshCount, "Expected RefreshDiagnostics call after ATA re-enabled");
        }

    }

}

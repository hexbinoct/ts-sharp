// Ported from TypeScript v7.1.2: tsc/internal/project/bulkcache_test.go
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

public sealed class BulkCacheTests
{
    public sealed class BulkCacheInvalidationTests
    {
        // Base file structure for testing
        private static Dictionary<string, object> baseFiles => new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "strict": true,
                    "target": "es2015",
                    "types": ["node"]
                },
                "include": ["src/**/*"]
            }
            """,
            ["/project/src/index.ts"] = """import { helper } from "./helper"; console.log(helper);""",
            ["/project/src/helper.ts"] = """export const helper = "test";""",
            ["/project/src/utils/lib.ts"] = """export function util() { return "util"; }""",
            ["/project/node_modules/@types/node/index.d.ts"] = """import "./fs"; import "./console";""",
            ["/project/node_modules/@types/node/fs.d.ts"] = "",
            ["/project/node_modules/@types/node/console.d.ts"] = "",
        };

        public sealed class LargeNumberOfNodeModulesChangesInvalidatesOnlyNodeModulesCacheTests
        {
            private static void test(FileEvent[] fileEvents, bool expectNodeModulesInvalidation)
            {
                var (session, utils) = ProjectTestUtil.Setup(baseFiles);

                // Open a file to create the project
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/index.ts", 1, (string)baseFiles["/project/src/index.ts"], LanguageKind.TypeScript);

                // Get initial snapshot and verify config
                var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");
                Assert.Equal(ScriptTarget.ES2015, ls.GetProgram().Options().Target);

                var snapshotBefore = session.Snapshot();
                var configBefore = snapshotBefore.ConfigFileRegistry;

                // Update tsconfig.json on disk to test that configs don't get reloaded
                var err = utils.FS().WriteFile((RootedFilePath)"/project/tsconfig.json", """
                {
                    "compilerOptions": {
                        "strict": true,
                        "target": "esnext",
                        "types": ["node"]
                    },
                    "include": ["src/**/*"]
                }
                """);
                Assert.Null(err);
                // Update fs.d.ts in node_modules
                err = utils.FS().WriteFile((RootedFilePath)"/project/node_modules/@types/node/fs.d.ts", "new text");
                Assert.Null(err);

                // Process the excessive node_modules changes
                session.DidChangeWatchedFiles(fileEvents);

                // Get language service again to trigger snapshot update
                ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");

                var snapshotAfter = session.Snapshot();
                var configAfter = snapshotAfter.ConfigFileRegistry;

                // Config should NOT have been reloaded (target should remain ES2015, not esnext)
                Assert.Equal(ScriptTarget.ES2015, ls.GetProgram().Options().Target);

                // Config registry should be the same instance (no configs reloaded)
                Assert.Same(configAfter, configBefore);

                var fsDtsText = snapshotAfter.GetFile((RootedFilePath)"/project/node_modules/@types/node/fs.d.ts").Content();
                if (expectNodeModulesInvalidation)
                {
                    Assert.Equal("new text", fsDtsText);
                }
                else
                {
                    Assert.Equal("", fsDtsText);
                }
            }

            [Fact]
            public void WithFileExistingInCache()
            {
                var fileEvents = generateFileEvents(1001, "file:///project/node_modules/generated/file%d.js", FileChangeType.Created);
                // Include two files in the program to trigger a full program creation.
                // Exclude fs.d.ts to show that its content still gets invalidated.
                fileEvents = [.. fileEvents, new FileEvent
                {
                    Uri = (DocumentUri)"file:///project/node_modules/@types/node/index.d.ts",
                    Type = FileChangeType.Changed,
                }, new FileEvent
                {
                    Uri = (DocumentUri)"file:///project/node_modules/@types/node/console.d.ts",
                    Type = FileChangeType.Changed,
                }];

                test(fileEvents, true);
            }

            [Fact]
            public void WithoutFileExistingInCache()
            {
                var fileEvents = generateFileEvents(1001, "file:///project/node_modules/generated/file%d.js", FileChangeType.Created);
                test(fileEvents, false);
            }
        }

        [Fact]
        public void LargeAllCreatedBatchReloadsCachedFile()
        {
            foreach (var test in new (string name, int eventCount, DocumentUri eventURI)[]
            {
                (name: "single parent directory", eventCount: 0, eventURI: (DocumentUri)"file:///project/src"),
                (name: "excessive exact file", eventCount: 1001, eventURI: (DocumentUri)"file:///project/src/helper.ts"),
                (name: "excessive parent directory", eventCount: 1001, eventURI: (DocumentUri)"file:///project/src"),
            })
            {
                // test.name
                {
                    var (session, utils) = ProjectTestUtil.Setup(baseFiles);

                    session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/index.ts", 1, (string)baseFiles["/project/src/index.ts"], LanguageKind.TypeScript);
                    var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");
                    Assert.Equal("""export const helper = "test";""", ls.GetProgram().GetSourceFile((RootedFilePath)"/project/src/helper.ts").Text());

                    var err = utils.FS().WriteFile((RootedFilePath)"/project/src/helper.ts", """export const helper = "updated";""");
                    Assert.Null(err);

                    var fileEvents = generateFileEvents(test.eventCount, "file:///project/generated/file%d.ts", FileChangeType.Created);
                    fileEvents = [.. fileEvents, new FileEvent
                    {
                        Uri = test.eventURI,
                        Type = FileChangeType.Created,
                    }];
                    session.DidChangeWatchedFiles(fileEvents);

                    ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");
                    Assert.Equal("""export const helper = "updated";""", ls.GetProgram().GetSourceFile((RootedFilePath)"/project/src/helper.ts").Text());
                }
            }
        }

        public sealed class LargeNumberOfChangesOutsideNodeModulesTests
        {
            private static void test(FileEvent[] fileEvents, bool expectConfigReload)
            {
                var (session, utils) = ProjectTestUtil.Setup(baseFiles);

                // Open a file to create the project
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/index.ts", 1, (string)baseFiles["/project/src/index.ts"], LanguageKind.TypeScript);

                // Get initial state
                var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");
                Assert.Equal(ScriptTarget.ES2015, ls.GetProgram().Options().Target);

                // Update tsconfig.json on disk
                var err = utils.FS().WriteFile((RootedFilePath)"/project/tsconfig.json", """
                {
                    "compilerOptions": {
                        "strict": true,
                        "target": "esnext",
                        "types": ["node"]
                    },
                    "include": ["src/**/*"]
                }
                """);
                Assert.Null(err);
                // Add root file
                err = utils.FS().WriteFile((RootedFilePath)"/project/src/rootFile.ts", """console.log("root file")""");
                Assert.Null(err);

                session.DidChangeWatchedFiles(fileEvents);
                ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");

                if (expectConfigReload)
                {
                    Assert.Equal(ScriptTarget.ESNext, ls.GetProgram().Options().Target);
                    Assert.NotNull(ls.GetProgram().GetSourceFile((RootedFilePath)"/project/src/rootFile.ts"));
                }
                else
                {
                    Assert.Equal(ScriptTarget.ES2015, ls.GetProgram().Options().Target);
                    Assert.Null(ls.GetProgram().GetSourceFile((RootedFilePath)"/project/src/rootFile.ts"));
                }
            }

            [Fact]
            public void WithEventMatchingIncludeGlob()
            {
                var fileEvents = generateFileEvents(1001, "file:///project/generated/file%d.ts", FileChangeType.Created);
                fileEvents = [.. fileEvents, new FileEvent
                {
                    Uri = (DocumentUri)"file:///project/src/rootFile.ts",
                    Type = FileChangeType.Created,
                }];
                test(fileEvents, true);
            }

            [Fact]
            public void WithoutEventMatchingIncludeGlob()
            {
                var fileEvents = generateFileEvents(1001, "file:///project/generated/file%d.ts", FileChangeType.Created);
                test(fileEvents, false);
            }
        }

        [Fact]
        public void LargeNumberOfChangesOutsideNodeModulesCausesProjectReevaluation()
        {
            var (session, utils) = ProjectTestUtil.Setup(baseFiles);

            // Open a file that will initially use the root tsconfig
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/utils/lib.ts", 1, (string)baseFiles["/project/src/utils/lib.ts"], LanguageKind.TypeScript);

            // Initially, the file should use the root project (strict mode)
            var snapshot = session.Snapshot();
            var initialProject = snapshot.GetDefaultProject((DocumentUri)"file:///project/src/utils/lib.ts");
            Assert.Equal("/project/tsconfig.json", initialProject.ConfigFileName().AsString());

            // Get language service to verify initial strict mode
            var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/utils/lib.ts");
            Assert.Equal(Tristate.TSTrue, ls.GetProgram().Options().Strict);

            // Now create the nested tsconfig (this would normally be detected, but we'll simulate a missed event)
            var err = utils.FS().WriteFile((RootedFilePath)"/project/src/utils/tsconfig.json", """
            {
                "compilerOptions": {
                    "strict": false,
                    "target": "esnext"
                }
            }
            """);
            Assert.Null(err);

            // Create excessive changes to trigger bulk invalidation
            var fileEvents = generateFileEvents(1001, "file:///project/src/generated/file%d.ts", FileChangeType.Created);

            // Process the excessive changes - this should trigger project reevaluation
            session.DidChangeWatchedFiles(fileEvents);

            // Get language service - this should now find the nested config and switch projects
            ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/utils/lib.ts");

            snapshot = session.Snapshot();
            var newProject = snapshot.GetDefaultProject((DocumentUri)"file:///project/src/utils/lib.ts");

            // The file should now use the nested tsconfig
            Assert.Equal("/project/src/utils/tsconfig.json", newProject.ConfigFileName().AsString());
            Assert.Equal(Tristate.TSFalse, ls.GetProgram().Options().Strict);
            Assert.Equal(ScriptTarget.ESNext, ls.GetProgram().Options().Target);
        }

        public sealed class ConfigFileNamesCacheTests
        {
            private static void test(FileEvent[] fileEvents, bool expectConfigDiscovery, string testName)
            {
                var files = new Dictionary<string, object>
                {
                    ["/project/src/index.ts"] = """console.log("test");""", // No tsconfig initially
                };
                var (session, utils) = ProjectTestUtil.Setup(files);

                // Open file without tsconfig - should create inferred project
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/index.ts", 1, (string)files["/project/src/index.ts"], LanguageKind.TypeScript);

                var snapshot = session.Snapshot();
                Assert.NotNull(snapshot.ProjectCollection.InferredProject());
                Assert.Equal(ProjectKind.Inferred, snapshot.GetDefaultProject((DocumentUri)"file:///project/src/index.ts").Kind);

                // Create a tsconfig that would affect this file (simulating a missed creation event)
                var err = utils.FS().WriteFile((RootedFilePath)"/project/tsconfig.json", """
                {
                    "compilerOptions": {
                        "strict": true
                    },
                    "include": ["src/**/*"]
                }
                """);
                Assert.Null(err);

                // Process the changes
                session.DidChangeWatchedFiles(fileEvents);

                // Get language service to trigger config discovery
                session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");

                snapshot = session.Snapshot();
                var newProject = snapshot.GetDefaultProject((DocumentUri)"file:///project/src/index.ts");

                // Check expected behavior
                if (expectConfigDiscovery)
                {
                    // Should now use configured project instead of inferred
                    Assert.Equal(ProjectKind.Configured, newProject.Kind);
                    Assert.Equal("/project/tsconfig.json", newProject.ConfigFileName().AsString());
                }
                else
                {
                    // Should still use inferred project (config file names cache not cleared)
                    Assert.Same(snapshot.ProjectCollection.InferredProject(), newProject);
                }
            }

            [Fact]
            public void ExcessiveChangesOnlyInNodeModulesDoesNotAffectConfigFileNamesCache()
            {
                var fileEvents = generateFileEvents(1001, "file:///project/node_modules/generated/file%d.js", FileChangeType.Created);
                test(fileEvents, false, "node_modules changes should not clear config cache");
            }

            [Fact]
            public void ExcessiveChangesOutsideNodeModulesClearsConfigFileNamesCache()
            {
                var fileEvents = generateFileEvents(1001, "file:///project/src/generated/file%d.ts", FileChangeType.Created);
                // Presence of any tsconfig.json file event triggers rediscovery for config for all open files
                fileEvents = [.. fileEvents, new FileEvent
                {
                    Uri = (DocumentUri)"file:///project/src/generated/tsconfig.json",
                    Type = FileChangeType.Created,
                }];
                test(fileEvents, true, "non-node_modules changes should clear config cache");
            }
        }

        // Simulate external build tool changing files in dist/ (not included by any project)
        [Fact]
        public void ExcessiveChangesInDistFolderDoNotInvalidate()
        {
            var files = new Dictionary<string, object>
            {
                ["/project/src/index.ts"] = """console.log("test");""", // No tsconfig initially
            };
            var (session, utils) = ProjectTestUtil.Setup(files);

            // Open file without tsconfig - should create inferred project
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/index.ts", 1, (string)files["/project/src/index.ts"], LanguageKind.TypeScript);

            var snapshot = session.Snapshot();
            Assert.Equal(ProjectKind.Inferred, snapshot.GetDefaultProject((DocumentUri)"file:///project/src/index.ts").Kind);

            // Create a tsconfig that would affect this file (simulating a missed creation event)
            // This should NOT be discovered after dist-folder changes
            var err = utils.FS().WriteFile((RootedFilePath)"/project/tsconfig.json", """
            {
                "compilerOptions": {
                    "strict": true
                },
                "include": ["src/**/*"]
            }
            """);
            Assert.Null(err);

            // Create excessive changes in dist folder only
            var fileEvents = generateFileEvents(1001, "file:///project/dist/generated/file%d.js", FileChangeType.Created);
            session.DidChangeWatchedFiles(fileEvents);

            // File should still use inferred project (config file names cache NOT cleared for dist changes)
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/src/index.ts");

            snapshot = session.Snapshot();
            var newProject = snapshot.GetDefaultProject((DocumentUri)"file:///project/src/index.ts");
            Assert.Equal(ProjectKind.Inferred, newProject.Kind);
            // This assertion will fail until we implement logic to ignore dist folder changes
        }

        // Regression test for https://github.com/microsoft/TypeScript/tsc/issues/4545
        //
        // A config file entry can be retained (here, by an open file whose default
        // project search fanned out to a referenced config) while its commandLine is
        // nil, because the referenced config file does not exist. A bulk cache
        // invalidation triggered by an excessive number of watch events ranges over
        // all config entries and used to dereference entry.commandLine.ConfigFile
        // without a nil check, crashing.
        //
        // The nil-check-avoiding short circuit `!ok || text != entry.commandLine...`
        // only protects the case where the file cannot be read, so the config file
        // must exist on disk (readable) while the entry's commandLine is still nil to
        // reach the crash.
        [Fact]
        public void BulkInvalidationWithRetainedConfigWhoseCommandLineIsNil()
        {
            var appConfig = """
            {
                "compilerOptions": { "composite": true, "target": "esnext" },
                "include": ["**/*"]
            }
            """;
            var files = new Dictionary<string, object>
            {
                // Solution config references ./app, but app/tsconfig.json does not exist.
                ["/project/tsconfig.json"] = """
                {
                    "compilerOptions": { "composite": true },
                    "files": [],
                    "references": [{ "path": "./app" }]
                }
                """,
                ["/project/app/main.ts"] = "export const main = 1;",
            };

            var (session, utils) = ProjectTestUtil.Setup(files);

            // Open a file in the (non-existent) referenced project. The default project
            // search fans out to app/tsconfig.json, creating a retained config entry
            // with commandLine == nil and pendingReload == None.
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/app/main.ts", 1, (string)files["/project/app/main.ts"], LanguageKind.TypeScript);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/app/main.ts");

            // Create the referenced config on disk WITHOUT notifying, so the
            // nil-commandLine entry is not reloaded (pendingReload stays None) but the
            // file becomes readable.
            var err = utils.FS().WriteFile((RootedFilePath)"/project/app/tsconfig.json", appConfig);
            Assert.Null(err);

            // Trigger a bulk cache invalidation with an excessive number of watch events.
            // The creation of a config file drives the excessive-change path into
            // invalidateCache, which ranges over all config entries -- including the one
            // whose commandLine is nil -- and used to crash.
            var fileEvents = generateFileEvents(1001, "file:///project/app/generated/file%d.ts", FileChangeType.Created);
            fileEvents = [.. fileEvents, new FileEvent
            {
                Uri = (DocumentUri)"file:///project/newdir/tsconfig.json",
                Type = FileChangeType.Created,
            }];
            session.DidChangeWatchedFiles(fileEvents);
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///project/app/main.ts");
        }
    }

    // Helper function to generate excessive file change events
    private static FileEvent[] generateFileEvents(int count, string pathTemplate, FileChangeType changeType)
    {
        FileEvent[] events = [];
        for (int i = 0; i < count; i++)
        {
            events = [.. events, new FileEvent
            {
                Uri = (DocumentUri)pathTemplate.Replace("%d", i.ToString()),
                Type = changeType,
            }];
        }
        return events;
    }
}

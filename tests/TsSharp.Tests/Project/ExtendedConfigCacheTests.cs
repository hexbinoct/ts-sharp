// Ported from TypeScript v7.1.2: tsc/internal/project/extendedconfigcache_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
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
using TsSharp.TsOptions;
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
using Message = TsSharp.DiagnosticMessages.Message;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Tests.Projects;

public sealed class ExtendedConfigCacheTests
{
    private sealed class noopClient : Client
    {

        public Exception WatchFiles(Context ctx, WatcherID id, FileSystemWatcher[] watchers)
        {
            return null;
        }

        public Exception UnwatchFiles(Context ctx, WatcherID id)
        {
            return null;
        }

        public Exception RegisterContentMapperSelectors(Context ctx, ContentMapperSelector[] selectors)
        {
            return null;
        }

        public Exception RefreshDiagnostics(Context ctx)
        {
            return null;
        }

        public Exception PublishDiagnostics(Context ctx, PublishDiagnosticsParams @params)
        {
            return null;
        }

        public Exception RefreshInlayHints(Context ctx)
        {
            return null;
        }

        public Exception RefreshCodeLens(Context ctx)
        {
            return null;
        }

        public void ProgressStart(Message message, params object[] args)
        {
        }

        public void ProgressFinish(Message message, params object[] args)
        {
        }

        public Exception SendTelemetry(Context ctx, TelemetryEvent telemetry)
        {
            return null;
        }

        public bool IsActive()
        {
            return true;
        }

        public Locale GetLocale()
        {
            return Locale.Default;
        }

        public void SetLocale(string locale)
        {
        }
    }

    // TestExtendedConfigCacheOwnership tests the invariant that each ExtendedSourceFile
    // of a config in the ConfigFileRegistry is owned exactly once per snapshot that
    // references it, and released exactly once when that snapshot is removed.
    public sealed class ExtendedConfigCacheOwnershipTests
    {
        private static Session setup(Dictionary<string, object> files)
        {
            var fsFromMap = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
            /*caseSensitivity*/
            var fs = BundledUtil.WrapFS(fsFromMap);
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
                Client = new noopClient(),
                Logger = LoggingUtil.NewTestLogger(),
                NpmExecutor = null,
            });
            return session;
        }

        private static int untitledSeq;

        private static void openUntitled(Session session)
        {
            var uri = (DocumentUri)$"untitled:Untitled-{Interlocked.Increment(ref untitledSeq)}";
            session.DidOpenFile(Context.Background, uri, 1, "", LanguageKind.TypeScript);
        }

        // flushCloseProject is the canonical way to ensure project close work is applied.
        // Close the file, then open an unrelated file.
        private static void flushCloseProject(Session session, DocumentUri fileURI)
        {
            session.DidCloseFile(fileURI);
            openUntitled(session);
        }

        private static int ownerCount(Session session, PathKey path)
        {
            var (entry, ok) = session.extendedConfigCache.entries.Load(path);
            if (!ok)
            {
                return 0;
            }
            return entry.owners.Count;
        }

        private static void assertNoEntry(Session session, string fileName)
        {
            var path = session.fs.CaseSensitivity().PathKey((RootedPath)TsPathUtil.RootedFilePathFromNormalized(fileName));
            var (_, ok) = session.extendedConfigCache.entries.Load(path);
            Assert.False(ok);
        }

        private static Dictionary<PathKey, int> expectedExtendedOwnerCounts(Session session, Snapshot snapshot)
        {
            var result = new Dictionary<PathKey, int>();
            foreach (var cfg in snapshot.ConfigFileRegistry.configs.Values)
            {
                if (cfg.commandLine == null || cfg.commandLine.ConfigFile == null)
                {
                    continue;
                }
                foreach (var file in cfg.commandLine.ExtendedSourceFiles())
                {
                    CollectionsMarshal.GetValueRefOrAddDefault(result, session.fs.CaseSensitivity().PathKey((RootedPath)file), out _)++;
                }
            }
            return result;
        }

        private static void assertExtendedOwnerCountsMatchRegistry(Session session, Snapshot snapshot)
        {
            var expected = expectedExtendedOwnerCounts(session, snapshot);
            foreach (var (path, want) in expected)
            {
                var got = ownerCount(session, path);
                Assert.Equal(want, got);
            }
        }

        [Fact]
        public void MultiExtendsSharedAncestorCountedOnce()
        {
            // One config extends *two* configs; both extend a shared root.
            // Expected behavior: ExtendedSourceFiles() is deduped, so the shared root should only
            // be ref'd once for this config.
            var files = new Dictionary<string, object>
            {
                ["/project/tsconfig.json"] = """
                {
                    "extends": ["./tsconfig.base1.json", "./tsconfig.base2.json"]
                }
                """,
                ["/project/tsconfig.base1.json"] = """
                {
                    "extends": "./tsconfig.root.json",
                    "compilerOptions": {"strict": true}
                }
                """,
                ["/project/tsconfig.base2.json"] = """
                {
                    "extends": "./tsconfig.root.json",
                    "compilerOptions": {"noImplicitAny": true}
                }
                """,
                ["/project/tsconfig.root.json"] = """
                {
                    "compilerOptions": {"target": "ES2020"}
                }
                """,
                ["/project/src/main.ts"] = "export const x = 1;",
            };

            var session = setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/main.ts", 1, (string)files["/project/src/main.ts"], LanguageKind.TypeScript);
            var snapshot = session.Snapshot();

            var config = snapshot.ConfigFileRegistry.GetConfig((PathKey)"/project/tsconfig.json");
            Assert.NotNull(config);
            // Shared root should only appear once in the flattened list.
            int rootCount = 0;
            foreach (var f in config.ExtendedSourceFiles())
            {
                if (f == (RootedFilePath)"/project/tsconfig.root.json")
                {
                    rootCount++;
                }
            }
            Assert.Equal(1, rootCount);

            // And the cache owner counts should match the registry's deduped list.
            assertExtendedOwnerCountsMatchRegistry(session, snapshot);

            flushCloseProject(session, (DocumentUri)"file:///project/src/main.ts");
            assertNoEntry(session, "/project/tsconfig.base1.json");
            assertNoEntry(session, "/project/tsconfig.base2.json");
            assertNoEntry(session, "/project/tsconfig.root.json");
        }

        [Fact]
        public void ExtendedSourceFilesCanContainSamePathTwiceCaseInsensitive()
        {
            // This test is descriptive, not prescriptive. This seems bad and unintentional,
            // but is here to show that while the problem exists in the underlying config parsing
            // API, it doesn't disrupt cache ownership.
            var files = new Dictionary<string, object>
            {
                ["/project/tsconfig.json"] = """
                {
                    "extends": ["./Shared.json", "./shared.json"]
                }
                """,
                ["/project/shared.json"] = """
                {
                    "compilerOptions": {"strict": true}
                }
                """,
            };

            // This test intentionally bypasses the project system's ExtendedConfigCache so we can
            // observe how ExtendedSourceFiles behaves when the same underlying file is referenced
            // with different casing on a case-insensitive FS.
            var fsFromMap = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
            /*caseSensitivity*/
            var fs = BundledUtil.WrapFS(fsFromMap);

            var (cmd, diags) = TsOptionsUtil.GetParsedCommandLineOfConfigFile((RootedFilePath)"/project/tsconfig.json", null, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), null);
            Assert.Empty(diags ?? []);
            Assert.NotNull(cmd);

            var extended = cmd.ExtendedSourceFiles();
            Assert.Equal(2, extended.Length);
            Assert.Equal((RootedFilePath)"/project/Shared.json", extended[0]);
            Assert.Equal((RootedFilePath)"/project/shared.json", extended[1]);
        }

        [Fact]
        public void ProjectSystemDedupesCaseOnlyExtendsViaCache()
        {
            var files = new Dictionary<string, object>
            {
                ["/project/tsconfig.json"] = """
                {
                    "extends": ["./Shared.json", "./shared.json"]
                }
                """,
                ["/project/shared.json"] = """
                {
                    "compilerOptions": {"strict": true}
                }
                """,
                ["/project/src/main.ts"] = "export const x = 1;",
            };

            var session = setup(files);
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///project/src/main.ts", 1, (string)files["/project/src/main.ts"], LanguageKind.TypeScript);
            var snapshot = session.Snapshot();

            var config = snapshot.ConfigFileRegistry.GetConfig((PathKey)"/project/tsconfig.json");
            Assert.NotNull(config);
            var extended = config.ExtendedSourceFiles();
            Assert.Single(extended);
            Assert.Equal(session.fs.CaseSensitivity().PathKey((RootedPath)((RootedFilePath)"/project/shared.json")), session.fs.CaseSensitivity().PathKey((RootedPath)extended[0]));
        }

        [Fact]
        public void TransitiveExtendedConfigOwnershipWithNewProject()
        {
            // Scenario: transitive extends chain where a new project reuses a cached
            // extended config without reparsing it, which should still acquire the transitive deps.
            //
            // projectA/tsconfig.json extends shared/tsconfig.base.json extends shared/tsconfig.common.json
            // projectB/tsconfig.json extends shared/tsconfig.base.json extends shared/tsconfig.common.json
            //
            // When projectB is opened AFTER projectA, tsconfig.base.json is retrieved from cache
            // (not reparsed), so tsconfig.common.json still needs projectB's snapshot ownership.
            var files = new Dictionary<string, object>
            {
                ["/user/username/projects/shared/tsconfig.common.json"] = """
                {
                    "compilerOptions": { "strict": true }
                }
                """,
                ["/user/username/projects/shared/tsconfig.base.json"] = """
                {
                    "extends": "./tsconfig.common.json",
                    "compilerOptions": { "target": "ES2020" }
                }
                """,
                ["/user/username/projects/projectA/tsconfig.json"] = """
                {
                    "extends": "../shared/tsconfig.base.json"
                }
                """,
                ["/user/username/projects/projectA/src/main.ts"] = "const a = 1;",
                ["/user/username/projects/projectB/tsconfig.json"] = """
                {
                    "extends": "../shared/tsconfig.base.json"
                }
                """,
                ["/user/username/projects/projectB/src/main.ts"] = "const b = 2;",
                ["/user/username/projects/other/src/main.ts"] = "const other = 3;",
            };

            var session = setup(files);

            // Step 1: Open file in projectA - this parses the full extends chain
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/projectA/src/main.ts", 1, (string)files["/user/username/projects/projectA/src/main.ts"], LanguageKind.TypeScript);

            // Verify extended configs are in cache with correct owner counts
            var (baseEntry, baseOk) = session.extendedConfigCache.entries.Load((PathKey)"/user/username/projects/shared/tsconfig.base.json");
            var (commonEntry, commonOk) = session.extendedConfigCache.entries.Load((PathKey)"/user/username/projects/shared/tsconfig.common.json");
            Assert.True(baseOk, "tsconfig.base.json should be in cache");
            Assert.True(commonOk, "tsconfig.common.json should be in cache");
            Assert.Single(baseEntry.owners);
            Assert.Single(commonEntry.owners);

            // Step 2: Open file in projectB - this should acquire tsconfig.base.json from cache
            // (not reparse it), and should also acquire tsconfig.common.json.
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/projectB/src/main.ts", 1, (string)files["/user/username/projects/projectB/src/main.ts"], LanguageKind.TypeScript);

            // Step 3: Close projectA file and open an unrelated file to force projectA cleanup
            session.DidCloseFile((DocumentUri)"file:///user/username/projects/projectA/src/main.ts");
            // Opening another file triggers cleanup of closed projects
            session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/other/src/main.ts", 1, (string)files["/user/username/projects/other/src/main.ts"], LanguageKind.TypeScript);

            // Close the other file too so only projectB remains
            session.DidCloseFile((DocumentUri)"file:///user/username/projects/other/src/main.ts");

            // Step 4: Trigger another snapshot clone for projectB
            session.DidChangeFile((DocumentUri)"file:///user/username/projects/projectB/src/main.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument
                {
                    Partial = new TextDocumentContentChangePartial
                    {
                        Range = new Range
                        {
                            Start = new Position { Line = 0, Character = 0 },
                            End = new Position { Line = 0, Character = 12 },
                        },
                        Text = "const b = 3;",
                    },
                },
            });
            // This call triggered the panic
            session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/projectB/src/main.ts");
        }
    }
}

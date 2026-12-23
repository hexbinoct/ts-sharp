// Ported from TypeScript v7.1.2: tsc/internal/project/watchtimeout_test.go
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

public sealed class WatchTimeoutTests
{
    public sealed class UpdateWatchTimeoutAndRollbackTests
    {
        private static Dictionary<string, object> files => new Dictionary<string, object>
        {
            ["/home/projects/TS/p1/tsconfig.json"] = """
            {
                "compilerOptions": { "noLib": true, "strict": true }
            }
            """,
            ["/home/projects/TS/p1/src/index.ts"] = "export const x = 1;",
        };

        [Fact]
        public void WatchRetriesOnNextSnapshotUpdateAfterTimeoutWithSameWatcherIdentity()
        {
            var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, null, new TypingsInstallerSetup());

            // Track WatchFiles calls: record which watcher IDs were attempted
            // and which succeeded.
            Lock mu = new();
            WatcherID[] attemptedIDs = [];
            WatcherID[] successfulIDs = [];
            bool firstBatchDone = false;
            utils.Client().WatchFilesFunc = (Context ctx, WatcherID id, FileSystemWatcher[] watchers) =>
            {
                mu.Enter();
                attemptedIDs = [.. attemptedIDs, id];
                mu.Exit();
                if (!Volatile.Read(ref firstBatchDone))
                {
                    // Block until the context times out to simulate a slow client.
                    ctx.CancellationToken.WaitHandle.WaitOne();
                    return ctx.Err();
                }
                // After the first batch, succeed immediately.
                mu.Enter();
                successfulIDs = [.. successfulIDs, id];
                mu.Exit();
                return null;
            };

            var session = new Session(init);
            using var defer1 = defer(session.Close);

            var uri = (DocumentUri)"file:///home/projects/TS/p1/src/index.ts";

            // Step 1: Open the file. This creates the project and triggers
            // updateWatches. All WatchFiles calls block and time out because
            // the client is slow, so the registry is rolled back and the
            // watchers are marked as pending.
            session.DidOpenFile(Context.Background, uri, 1, (string)files["/home/projects/TS/p1/src/index.ts"], LanguageKind.TypeScript);

            // Let the background task block on WatchFiles, longer than the 1s watchRequestTimeout.
            session.WaitForBackgroundTasks();

            mu.Enter();
            var firstAttemptIDs = attemptedIDs;
            mu.Exit();
            Assert.True(firstAttemptIDs.Length >= 1, $"expected at least one WatchFiles call during initial open, got {firstAttemptIDs.Length}");

            // No watcher IDs should have succeeded.
            mu.Enter();
            Assert.Empty(successfulIDs);
            mu.Exit();

            // Step 2: Allow subsequent WatchFiles calls to succeed.
            Volatile.Write(ref firstBatchDone, true);

            // Step 3: Make a single character change to the open file. This
            // doesn't change any watcher identities — the program files remain
            // the same, so the programFilesWatch ID is unchanged. The pending
            // tracking ensures updateWatches retries the failed registrations.
            session.DidChangeFile(uri, 2, new TextDocumentContentChangePartialOrWholeDocument[]
            {
                new TextDocumentContentChangePartialOrWholeDocument
                {
                    Partial = new TextDocumentContentChangePartial
                    {
                        Range = new Range
                        {
                            Start = new Position { Line = 0, Character = 18 },
                            End = new Position { Line = 0, Character = 19 },
                        },
                        Text = "2",
                    },
                },
            });

            // Step 4: Flush the pending change by requesting the language service.
            // This triggers getSnapshot → updateSnapshot → updateWatches.
            session.GetLanguageService(Context.Background, uri);

            // Let the background task run updateWatches.
            session.WaitForBackgroundTasks();

            // Verify: WatchFiles was called again with the same watcher IDs,
            // and this time the calls succeeded.
            mu.Enter();
            var retryIDs = attemptedIDs[firstAttemptIDs.Length..];
            Assert.True(retryIDs.Length >= 1, $"expected WatchFiles to be retried after character change, got {retryIDs.Length} new calls (total {attemptedIDs.Length}, first batch {firstAttemptIDs.Length})");

            // Verify that the retry used the same watcher IDs as the first attempt.
            var firstAttemptSet = new HashSet<WatcherID>();
            foreach (var id in firstAttemptIDs)
            {
                firstAttemptSet.Add(id);
            }
            var retrySet = new HashSet<WatcherID>();
            foreach (var id in retryIDs)
            {
                retrySet.Add(id);
            }
            foreach (var id in retrySet)
            {
                var ok = firstAttemptSet.Contains(id);
                Assert.True(ok, $"retry watcher ID {id} was not in the first attempt; first attempt IDs={firstAttemptIDs} retry IDs={retryIDs}");
            }

            // Verify at least one retried watcher succeeded.
            var successfulRetriedCount = 0;
            foreach (var id in successfulIDs)
            {
                if (retrySet.Contains(id))
                {
                    successfulRetriedCount++;
                }
            }
            Assert.True(successfulRetriedCount >= 1, $"expected at least one retried watcher to succeed, got {successfulRetriedCount} (successful IDs={successfulIDs}, retry IDs={retryIDs})");
            mu.Exit();
        }
    }
}

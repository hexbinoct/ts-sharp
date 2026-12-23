// Ported from TypeScript v7.1.2: tsc/internal/project/checkerpool_test.go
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
using TsSharp.Checking;
using TsSharp.Tests.Lsp;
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

public sealed class CheckerPoolTests
{
    private static (Session, ProjectCheckerPool) setupCheckerPoolSession(CheckerPoolOptions opts)
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = """{ "compilerOptions": { "noLib": true } }""",
            ["/src/index.ts"] = "export const x: number = 1;",
        };
        var fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive));
        var session = new Session(new SessionInit
        {
            BackgroundCtx = Context.Background,
            Options = new SessionOptions
            {
                CurrentDirectory = (RootedDirectoryPath)"/",
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                PositionEncoding = PositionEncodingKind.UTF8,
                WatchEnabled = false,
                LoggingEnabled = true,
                CheckerPoolOptions = opts,
            },
            FS = fs,
            Logger = LoggingUtil.NewTestLogger(),
        });
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, "export const x: number = 1;", LanguageKind.TypeScript);

        var snapshot = session.Snapshot();
        var project = snapshot.ProjectCollection.ConfiguredProject((PathKey)"/src/tsconfig.json");
        Assert.NotNull(project);
        Assert.NotNull(project.checkerPool);
        return (session, project.checkerPool);
    }

    /// <summary>
    /// Asks from a thread of its own, like a request. Go's tests ask for several checkers in one goroutine, but here one
    /// thread gets the same one again.
    /// </summary>
    private static (Checker, Action) getChecker(ProjectCheckerPool pool, Context ctx, SourceFile file)
    {
        (Checker, Action) result = default;
        wait(go(() => result = pool.GetChecker(ctx, file)));
        return result;
    }

    /// <summary>Lets others get as far as they can, if that is not to where the test expects them.</summary>
    private static void settle() => Thread.Sleep(50);

    [Fact]
    public void CheckerPoolDiagnosticsRouting()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });

        // Diagnostics requests should get checker at index 0.
        var ctx = CoreUtil.WithRequestID(Context.Background, "diag-req-1");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        Assert.Same(c, pool.checkers[0]);
        release();
    }

    [Fact]
    public void CheckerPoolQueryRouting()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });

        // Query requests should get a checker at index > 0.
        var ctx = CoreUtil.WithRequestID(Context.Background, "query-req-1");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);

        // Verify it's not the diagnostics checker slot.
        Assert.NotSame(c, pool.checkers[0]);
        release();
    }

    [Fact]
    public void CheckerPoolRequestAffinity()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });

        var (ctx, cancel) = Context.WithCancel(Context.Background);
        using var defer1 = defer(cancel);
        ctx = CoreUtil.WithRequestID(ctx, "req-affinity");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);

        // First call acquires.
        var (c1, release1) = getChecker(pool, ctx, null);

        release1();

        // After release, same request should still get the same checker (cross-release affinity).
        var (c2, release2) = getChecker(pool, ctx, null);
        release2();

        Assert.Same(c2, c1);
    }

    [Fact]
    public void CheckerPoolSameRequestContention()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2 });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        foreach (var test in new (string name, CheckerLifetime lifetime)[]
        {
            ("diagnostics", CheckerLifetime.Diagnostics),
            ("query", CheckerLifetime.Temporary),
            ("api", CheckerLifetime.API),
        })
        {
            // test.name
            {
                var time = new ManualTime();
                var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 2, Time = time }, ls.GetProgram());
                var (ctx, cancel) = Context.WithCancel(Context.Background);
                using var defer2 = defer(cancel);
                ctx = CoreUtil.WithRequestID(ctx, "same-request");
                ctx = CoreUtil.WithCheckerLifetime(ctx, test.lifetime);

                var (c1, release1) = getChecker(pool, ctx, null);
                using var defer3 = defer(release1);
                bool acquired = false;
                go(() =>
                {
                    var (c2, release2) = getChecker(pool, ctx, null);
                    using var defer4 = defer(release2);
                    Assert.Same(c2, c1);
                    Volatile.Write(ref acquired, true);
                });

                settle();
                Assert.False(Volatile.Read(ref acquired), "the request ID must not bypass exclusive acquisition");
                release1();
                waitUntil(() => Volatile.Read(ref acquired));
            }
        }
    }

    [Fact]
    public void CheckerPoolSameRequestConcurrentQueries()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 3 });
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        using var defer5 = defer(cancel);
        ctx = CoreUtil.WithRequestID(ctx, "same-request");

        var (c1, release1) = getChecker(pool, ctx, null);
        using var defer6 = defer(release1);
        var (c2, release2) = getChecker(pool, ctx, null);
        using var defer7 = defer(release2);
        Assert.NotSame(c2, c1);
        Assert.Equal(0, pool.querySem.CurrentCount);
    }

    /// <summary>
    /// Outgoing calls ask for a second checker while they hold one. In Go, as many such requests at once as there are query
    /// checkers wait for each other forever.
    /// </summary>
    [Fact]
    public void CheckerPoolNestedRequestsAtOnce()
    {
        const int requests = 3; // As many as there are query checkers.
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = requests + 1 });
        using var allHoldOne = new Barrier(requests);
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = new Thread[requests];
        for (int i = 0; i < threads.Length; i++)
        {
            string name = "nested-" + i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    for (int round = 0; round < 50; round++)
                    {
                        var ctx = CoreUtil.WithRequestID(Context.Background, name + "-" + round);
                        var (outer, releaseOuter) = pool.GetChecker(ctx, null);
                        Assert.True(allHoldOne.SignalAndWait(10_000), "the other requests did not get a checker");
                        var (inner, releaseInner) = pool.GetChecker(ctx, null);
                        Assert.Same(outer, inner);
                        releaseInner();
                        // The end of the inner use must not give the checker to another request.
                        Assert.Equal(0, pool.querySem.CurrentCount);
                        allHoldOne.SignalAndWait();
                        releaseOuter();
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                    allHoldOne.RemoveParticipant();
                }
            });
            threads[i].Start();
        }
        foreach (Thread thread in threads) Assert.True(thread.Join(60_000), "requests wait for each other");
        Assert.Empty(errors);
        Assert.Equal(requests, pool.querySem.CurrentCount);
    }

    [Fact]
    public void CheckerPoolIdleCleanup()
    {
        // Get a real program to use for checker creation, then test the pool
        // with fake time via synctest.
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(5), Time = time }, program);

        // Create a checker via a diagnostics request.
        var ctx = CoreUtil.WithRequestID(Context.Background, "diag-cleanup");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        release();
        settle();

        // Create a query checker as well.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "query-cleanup");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.NotNull(c2);
        release2();
        settle();

        // Both checkers should exist.
        pool.mu.Enter();
        Assert.NotNull(pool.checkers[0]);
        int queryIdx = 0;
        for (int i = 1; i < pool.checkers.Length; i++)
        {
            if (pool.checkers[i] != null)
            {
                queryIdx = i;
                break;
            }
        }
        Assert.True(queryIdx > 0, "query checker should exist");
        pool.mu.Exit();

        // Advance past idle timeout.
        time.Advance(TimeSpan.FromSeconds(5));

        // After cleanup, both checkers should be disposed.
        pool.mu.Enter();
        Assert.Null(pool.checkers[0]);
        Assert.Null(pool.checkers[queryIdx]);
        pool.mu.Exit();
    }

    [Fact]
    public void CheckerPoolFileAssociationCleanup()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();
        var sourceFile = program.GetSourceFile((RootedFilePath)"/src/index.ts");
        Assert.NotNull(sourceFile);

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(5), Time = time }, program);

        // Create a query checker with file affinity.
        var ctx = CoreUtil.WithRequestID(Context.Background, "file-assoc-req");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, sourceFile);
        Assert.NotNull(c);
        release();
        settle();

        // File association should exist.
        pool.mu.Enter();
        var hasAssoc = pool.fileAssociations.ContainsKey(sourceFile);
        pool.mu.Exit();
        Assert.True(hasAssoc, "file should have a checker association");

        // Advance past idle timeout.
        time.Advance(TimeSpan.FromSeconds(5));

        // File association should be cleared.
        pool.mu.Enter();
        hasAssoc = pool.fileAssociations.ContainsKey(sourceFile);
        pool.mu.Exit();
        Assert.False(hasAssoc, "file association should be cleared after checker disposal");
    }

    [Fact]
    public void CheckerPoolMinCheckers()
    {
        // Requesting maxCheckers=1 should be clamped to 2.
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 1, IdleTimeout = TimeSpan.FromSeconds(10) });
        Assert.Equal(2, pool.maxCheckers);
        Assert.Equal(2, pool.checkers.Length);
    }

    [Fact]
    public void CheckerPoolDefaultIdleTimeout()
    {
        // Zero idle timeout should default to 30s.
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4 });
        Assert.Equal(TimeSpan.FromSeconds(30), pool.idleTimeout);
    }

    [Fact]
    public void CheckerPoolQueryContention()
    {
        // maxCheckers=2 means 1 diagnostics + 1 query checker slot.
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Acquire the only query checker slot.
        var ctx1 = CoreUtil.WithRequestID(Context.Background, "query-hold");
        ctx1 = CoreUtil.WithCheckerLifetime(ctx1, CheckerLifetime.Temporary);
        var (c1, release1) = getChecker(pool, ctx1, null);
        Assert.NotNull(c1);

        // A second query request from a different request ID should block.
        bool c2Got = false;
        go(() =>
        {
            var ctx2 = CoreUtil.WithRequestID(Context.Background, "query-wait");
            ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
            var (c2, release2) = getChecker(pool, ctx2, null);
            _ = c2;
            // verified via c2Got flag
            Volatile.Write(ref c2Got, c2 != null);
            release2();
        });

        // Wait for goroutine to reach the semaphore send.
        settle();
        Assert.False(Volatile.Read(ref c2Got), "second query should be blocked while first holds the checker");

        // Release the first checker — second should unblock.
        release1();
        waitUntil(() => Volatile.Read(ref c2Got));
    }

    [Fact]
    public void CheckerPoolDiagnosticsContention()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Acquire the diagnostics checker.
        var ctx1 = CoreUtil.WithRequestID(Context.Background, "diag-hold");
        ctx1 = CoreUtil.WithCheckerLifetime(ctx1, CheckerLifetime.Diagnostics);
        var (c1, release1) = getChecker(pool, ctx1, null);
        Assert.NotNull(c1);

        // A second diagnostics request should block since there's only one diag checker.
        bool c2Got = false;
        go(() =>
        {
            var ctx2 = CoreUtil.WithRequestID(Context.Background, "diag-wait");
            ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Diagnostics);
            var (c2, release2) = getChecker(pool, ctx2, null);
            _ = c2;
            // verified via c2Got flag
            Volatile.Write(ref c2Got, c2 != null);
            release2();
        });

        settle();
        Assert.False(Volatile.Read(ref c2Got), "second diagnostics request should be blocked");

        // A query request should NOT be blocked (separate slot).
        var ctx3 = CoreUtil.WithRequestID(Context.Background, "query-concurrent");
        ctx3 = CoreUtil.WithCheckerLifetime(ctx3, CheckerLifetime.Temporary);
        var (c3, release3) = getChecker(pool, ctx3, null);
        Assert.NotNull(c3);
        Assert.NotSame(c1, c3);
        release3();

        // Release the diagnostics checker — second diag request should unblock.
        release1();
        waitUntil(() => Volatile.Read(ref c2Got));
    }

    [Fact]
    public void CheckerPoolCanceledCheckerDisposal()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();
        var sourceFile = program.GetSourceFile((RootedFilePath)"/src/index.ts");
        Assert.NotNull(sourceFile);

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Acquire a query checker and cancel it.
        var ctx = CoreUtil.WithRequestID(Context.Background, "cancel-test");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);

        var (canceledCtx, cancel) = Context.WithCancel(Context.Background);
        cancel();
        c.GetDiagnostics(canceledCtx.CancellationToken, sourceFile);
        Assert.True(c.WasCanceled());

        // Release should dispose the canceled checker.
        release();
        settle();

        // Next request should get a fresh checker.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "after-cancel");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.NotSame(c, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolRequestAssociationCleanupOnDisposal()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(5), Time = time }, program);

        // Create a query checker with a request association.
        var (reqCtx, reqCancel) = Context.WithCancel(Context.Background);
        using var defer8 = defer(reqCancel);
        var ctx = CoreUtil.WithRequestID(reqCtx, "assoc-cleanup-req");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);

        // Cancel the checker to trigger disposal on release.
        var (canceledCtx, cancel) = Context.WithCancel(Context.Background);
        cancel();
        var sourceFile = program.GetSourceFile((RootedFilePath)"/src/index.ts");
        c.GetDiagnostics(canceledCtx.CancellationToken, sourceFile);
        Assert.True(c.WasCanceled());

        release();
        settle();

        // Request association should be cleared after checker disposal.
        pool.mu.Enter();
        var hasReqAssoc = pool.requestAssociations.ContainsKey("assoc-cleanup-req");
        pool.mu.Exit();
        Assert.False(hasReqAssoc, "request association should be cleared after checker disposal");
    }

    [Fact]
    public void CheckerPoolRequestAssociationCleanupOnContextDone()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Create a cancellable context to simulate request lifecycle.
        var (reqCtx, reqCancel) = Context.WithCancel(Context.Background);
        var ctx = CoreUtil.WithRequestID(reqCtx, "ctx-cleanup-req");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);

        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        release();
        settle();

        // Association should still exist after release.
        pool.mu.Enter();
        var hasAssoc = pool.requestAssociations.ContainsKey("ctx-cleanup-req");
        pool.mu.Exit();
        Assert.True(hasAssoc, "request association should persist after release");

        // Cancel the request context — association should be cleaned up.
        reqCancel();
        waitUntil(() =>
        {
            lock (pool.mu) return !pool.requestAssociations.ContainsKey("ctx-cleanup-req");
        });
    }

    [Fact]
    public void CheckerPoolDiagnosticsRecreatedAfterIdleDisposal()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(5), Time = time }, program);

        // Create and release diagnostics checker.
        var ctx = CoreUtil.WithRequestID(Context.Background, "diag-recreate-1");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        var (c1, release1) = getChecker(pool, ctx, null);
        Assert.NotNull(c1);
        release1();
        settle();

        // Advance past idle timeout — diagnostics checker should be disposed.
        time.Advance(TimeSpan.FromSeconds(5));

        pool.mu.Enter();
        Assert.Null(pool.checkers[0]);
        pool.mu.Exit();

        // Request diagnostics checker again — should get a fresh one.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "diag-recreate-2");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Diagnostics);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.NotNull(c2);
        Assert.NotSame(c1, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolCrossReleaseAffinityWithContention()
    {
        // maxCheckers=2: 1 diagnostics + 1 query slot.
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var (reqCtx, reqCancel) = Context.WithCancel(Context.Background);
        using var defer9 = defer(reqCancel);

        // Request A acquires the only query slot.
        var ctxA = CoreUtil.WithRequestID(reqCtx, "req-A");
        ctxA = CoreUtil.WithCheckerLifetime(ctxA, CheckerLifetime.Temporary);
        var (cA, releaseA) = getChecker(pool, ctxA, null);
        Assert.NotNull(cA);
        releaseA();
        settle();

        // Request B takes the query slot while A is released.
        var ctxB = CoreUtil.WithRequestID(Context.Background, "req-B");
        ctxB = CoreUtil.WithCheckerLifetime(ctxB, CheckerLifetime.Temporary);
        var (cB, releaseB) = getChecker(pool, ctxB, null);
        Assert.NotNull(cB);

        // Request A reacquires — should block because B holds the slot.
        bool reacquired = false;
        Checker cA2 = null;
        go(() =>
        {
            var (c, release) = getChecker(pool, ctxA, null);
            cA2 = c;
            Volatile.Write(ref reacquired, true);
            release();
        });

        settle();
        Assert.False(Volatile.Read(ref reacquired), "request A should block while B holds the slot");

        // Release B — A should unblock and get the same checker.
        releaseB();
        waitUntil(() => Volatile.Read(ref reacquired));
        Assert.Same(cA, cA2);
    }

    [Fact]
    public void CheckerPoolLifetimeMismatchIgnoresAssociation()
    {
        // Verify that if a request first uses a diagnostics checker, then switches
        // to a temporary lifetime (or vice versa), the stale association is ignored
        // rather than returning a checker from the wrong category.
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var (reqCtx, reqCancel) = Context.WithCancel(Context.Background);
        using var defer10 = defer(reqCancel);

        // Acquire a diagnostics checker with request ID "mixed".
        var ctxDiag = CoreUtil.WithRequestID(reqCtx, "mixed");
        ctxDiag = CoreUtil.WithCheckerLifetime(ctxDiag, CheckerLifetime.Diagnostics);
        var (cDiag, releaseDiag) = getChecker(pool, ctxDiag, null);
        Assert.NotNull(cDiag);
        Assert.Same(cDiag, pool.checkers[0]);
        releaseDiag();
        settle();

        // Now use the same request ID but with query purpose.
        // The old association points to index 0 (diagnostics), which should
        // be rejected — the returned checker must be a query checker (index > 0).
        var ctxQuery = CoreUtil.WithRequestID(reqCtx, "mixed");
        ctxQuery = CoreUtil.WithCheckerLifetime(ctxQuery, CheckerLifetime.Temporary);
        var (cQuery, releaseQuery) = getChecker(pool, ctxQuery, null);
        Assert.NotNull(cQuery);
        Assert.NotSame(cDiag, cQuery);

        pool.mu.Enter();
        Assert.NotSame(cQuery, pool.checkers[0]);
        pool.mu.Exit();
        releaseQuery();
    }

    [Fact]
    public void CheckerPoolNoRequestID()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });

        // Calls without a request ID should still work (e.g., callhierarchy uses context.Background()).
        var ctx = Context.Background;

        var (c1, release1) = getChecker(pool, ctx, null);
        Assert.NotNull(c1);
        release1();

        var (c2, release2) = getChecker(pool, ctx, null);
        Assert.NotNull(c2);
        release2();
        // Without request ID, no affinity guarantee — just verify it doesn't crash.
    }

    [Fact]
    public void CheckerPoolDiagnosticsCrossReleaseAffinity()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var (reqCtx, reqCancel) = Context.WithCancel(Context.Background);
        using var defer11 = defer(reqCancel);
        var ctx = CoreUtil.WithRequestID(reqCtx, "diag-affinity");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);

        var (c1, release1) = getChecker(pool, ctx, null);
        Assert.NotNull(c1);
        Assert.Same(c1, pool.checkers[0]);
        release1();
        settle();

        // Same request reacquiring diagnostics should get the same checker.
        var (c2, release2) = getChecker(pool, ctx, null);
        Assert.Same(c1, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolDiscardKeepsIdleCheckers()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Create both a diagnostics and a query checker.
        var ctx1 = CoreUtil.WithRequestID(Context.Background, "obs-diag");
        ctx1 = CoreUtil.WithCheckerLifetime(ctx1, CheckerLifetime.Diagnostics);
        var (c1, release1) = getChecker(pool, ctx1, null);
        Assert.NotNull(c1);
        release1();
        settle();

        var ctx2 = CoreUtil.WithRequestID(Context.Background, "obs-query");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.NotNull(c2);
        release2();
        settle();

        // Both checkers should exist before Discard.
        pool.mu.Enter();
        Assert.NotNull(pool.checkers[0]);
        pool.mu.Exit();

        // Discard should keep idle checkers alive (they may be referenced by
        // API type handles) and just stop the cleanup timer.
        pool.Discard();

        pool.mu.Enter();
        Assert.Same(c1, pool.checkers[0]);
        var hasQuery = false;
        for (int i = 1; i < pool.checkers.Length; i++)
        {
            if (pool.checkers[i] == c2)
            {
                hasQuery = true;
                break;
            }
        }
        Assert.True(hasQuery, "query checker should survive Discard");
        Assert.Null(pool.cleanupTimer);
        pool.mu.Exit();

        // Even after a long wait, checkers should not be disposed (no timer running).
        time.Advance(TimeSpan.FromSeconds(60));

        pool.mu.Enter();
        Assert.Same(c1, pool.checkers[0]);
        pool.mu.Exit();
    }

    [Fact]
    public void CheckerPoolDiscardHeldCheckerSurvivesRelease()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Acquire a checker and hold it.
        var ctx = CoreUtil.WithRequestID(Context.Background, "held-obs");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);

        // Find which slot it's in.
        pool.mu.Enter();
        int heldIndex = 0;
        for (int i = 1; i < pool.checkers.Length; i++)
        {
            if (pool.checkers[i] == c)
            {
                heldIndex = i;
                break;
            }
        }
        pool.mu.Exit();
        Assert.True(heldIndex > 0, "should find the held checker");

        // Discard while checker is held — should NOT dispose it.
        pool.Discard();

        pool.mu.Enter();
        Assert.Same(c, pool.checkers[heldIndex]);
        pool.mu.Exit();

        // Release — checker should remain alive on a discarded pool.
        release();
        settle();

        pool.mu.Enter();
        Assert.Same(c, pool.checkers[heldIndex]);
        pool.mu.Exit();

        // Even after a long wait, checker persists (no cleanup timer running).
        time.Advance(TimeSpan.FromSeconds(60));

        pool.mu.Enter();
        Assert.Same(c, pool.checkers[heldIndex]);
        pool.mu.Exit();
    }

    [Fact]
    public void CheckerPoolDiscardStillFunctional()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);
        pool.Discard();

        // Pool should still work — GetChecker should create a fresh checker.
        var ctx = CoreUtil.WithRequestID(Context.Background, "post-obs");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);

        // Find the slot.
        pool.mu.Enter();
        int idx = 0;
        for (int i = 1; i < pool.checkers.Length; i++)
        {
            if (pool.checkers[i] == c)
            {
                idx = i;
                break;
            }
        }
        pool.mu.Exit();
        Assert.True(idx > 0, "checker should be in a query slot");

        // Release — checker should persist on discarded pool (no cleanup timer).
        release();
        settle();

        pool.mu.Enter();
        Assert.Same(c, pool.checkers[idx]);
        pool.mu.Exit();

        // Re-acquire — should get the same checker back.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "post-obs-2");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.Same(c, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolDiagnosticsCheckerStableIdentity()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Acquire the diagnostics checker.
        var ctx = CoreUtil.WithRequestID(Context.Background, "diag-stable-1");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        var (c1, release1) = getChecker(pool, ctx, null);
        Assert.NotNull(c1);
        release1();
        settle();

        // Re-acquire before idle timeout — should be the same instance.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "diag-stable-2");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Diagnostics);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.Same(c1, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolDiagnosticsCheckerSurvivesDiscard()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Create the diagnostics checker.
        var ctx = CoreUtil.WithRequestID(Context.Background, "diag-discard");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        release();
        settle();

        pool.Discard();

        // Diagnostics checker should survive Discard.
        pool.mu.Enter();
        Assert.Same(c, pool.checkers[0]);
        pool.mu.Exit();

        // Should still be acquirable and be the same instance.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "diag-discard-2");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Diagnostics);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.Same(c, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolDiagnosticsCheckerIndependentFromQuery()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Acquire diagnostics and query checkers.
        var diagCtx = CoreUtil.WithRequestID(Context.Background, "diag-indep");
        diagCtx = CoreUtil.WithCheckerLifetime(diagCtx, CheckerLifetime.Diagnostics);
        var queryCtx = CoreUtil.WithRequestID(Context.Background, "query-indep");
        queryCtx = CoreUtil.WithCheckerLifetime(queryCtx, CheckerLifetime.Temporary);

        var (diagC, diagRelease) = getChecker(pool, diagCtx, null);
        var (queryC, queryRelease) = getChecker(pool, queryCtx, null);

        // They should be different checker instances.
        Assert.NotSame(queryC, diagC);

        diagRelease();
        queryRelease();
    }

    [Fact]
    public void CheckerPoolAPICheckerStableIdentity()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var ctx = CoreUtil.WithCheckerLifetime(Context.Background, CheckerLifetime.API);
        var (c1, release1) = getChecker(pool, ctx, null);
        Assert.NotNull(c1);
        release1();

        var (c2, release2) = getChecker(pool, ctx, null);
        Assert.Same(c1, c2);
        release2();

        // Should survive idle timeout.
        time.Advance(TimeSpan.FromSeconds(60));

        var (c3, release3) = getChecker(pool, ctx, null);
        Assert.Same(c1, c3);
        release3();
    }

    [Fact]
    public void CheckerPoolAPICheckerSurvivesDiscard()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var ctx = CoreUtil.WithCheckerLifetime(Context.Background, CheckerLifetime.API);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        release();

        pool.Discard();

        pool.mu.Enter();
        Assert.Same(c, pool.persistentChecker);
        pool.mu.Exit();

        var (c2, release2) = getChecker(pool, ctx, null);
        Assert.Same(c, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolAllThreeIndependent()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var dedCtx = CoreUtil.WithRequestID(Context.Background, "ded-req");
        dedCtx = CoreUtil.WithCheckerLifetime(dedCtx, CheckerLifetime.Diagnostics);
        var tmpCtx = CoreUtil.WithRequestID(Context.Background, "tmp-req");
        tmpCtx = CoreUtil.WithCheckerLifetime(tmpCtx, CheckerLifetime.Temporary);
        var perCtx = CoreUtil.WithCheckerLifetime(Context.Background, CheckerLifetime.API);

        var (dedC, dedRelease) = getChecker(pool, dedCtx, null);
        var (tmpC, tmpRelease) = getChecker(pool, tmpCtx, null);
        var (perC, perRelease) = getChecker(pool, perCtx, null);

        Assert.NotSame(tmpC, dedC);
        Assert.NotSame(perC, dedC);
        Assert.NotSame(perC, tmpC);

        dedRelease();
        tmpRelease();
        perRelease();
    }

    [Fact]
    public void CheckerPoolFileAffinity()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();
        var sourceFile = program.GetSourceFile((RootedFilePath)"/src/index.ts");
        Assert.NotNull(sourceFile);

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // First query with a file should create a checker and associate it.
        var ctx1 = CoreUtil.WithRequestID(Context.Background, "file-aff-1");
        ctx1 = CoreUtil.WithCheckerLifetime(ctx1, CheckerLifetime.Temporary);
        var (c1, release1) = getChecker(pool, ctx1, sourceFile);
        Assert.NotNull(c1);
        release1();
        settle();

        // Second query with the same file (different request) should get the same checker via file affinity.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "file-aff-2");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, sourceFile);
        Assert.NotNull(c2);
        Assert.Same(c1, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolMultipleConcurrentQueryCheckers()
    {
        // maxCheckers=4: 1 diagnostics + 3 query slots.
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Acquire 3 query checkers concurrently (all slots).
        var ctx1 = CoreUtil.WithRequestID(Context.Background, "multi-q-1");
        ctx1 = CoreUtil.WithCheckerLifetime(ctx1, CheckerLifetime.Temporary);
        var (c1, release1) = getChecker(pool, ctx1, null);
        Assert.NotNull(c1);

        var ctx2 = CoreUtil.WithRequestID(Context.Background, "multi-q-2");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.NotNull(c2);

        var ctx3 = CoreUtil.WithRequestID(Context.Background, "multi-q-3");
        ctx3 = CoreUtil.WithCheckerLifetime(ctx3, CheckerLifetime.Temporary);
        var (c3, release3) = getChecker(pool, ctx3, null);
        Assert.NotNull(c3);

        // All three should be distinct checkers.
        Assert.NotSame(c2, c1);
        Assert.NotSame(c3, c1);
        Assert.NotSame(c3, c2);

        // None should be the diagnostics checker at index 0.
        pool.mu.Enter();
        Assert.True(pool.checkers[0] != c1 && pool.checkers[0] != c2 && pool.checkers[0] != c3, "query checkers should not occupy the diagnostics slot");
        pool.mu.Exit();

        // A 4th query request should block since all 3 slots are full.
        bool c4Got = false;
        go(() =>
        {
            var ctx4 = CoreUtil.WithRequestID(Context.Background, "multi-q-4");
            ctx4 = CoreUtil.WithCheckerLifetime(ctx4, CheckerLifetime.Temporary);
            var (c4, release4) = getChecker(pool, ctx4, null);
            _ = c4;
            // verified via c4Got flag
            Volatile.Write(ref c4Got, c4 != null);
            release4();
        });

        settle();
        Assert.False(Volatile.Read(ref c4Got), "4th query should block when all 3 query slots are held");

        release1();
        waitUntil(() => Volatile.Read(ref c4Got));

        release2();
        release3();
    }

    [Fact]
    public void CheckerPoolDoubleReleaseSafe()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });

        var ctx = CoreUtil.WithRequestID(Context.Background, "double-release");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);

        // First release should work normally.
        release();
        // Second release should be a no-op (sync.OnceFunc).
        release();

        // Pool should still be functional after double release.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "after-double");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.NotNull(c2);
        release2();
    }

    [Fact]
    public void CheckerPoolDefaultMaxCheckers()
    {
        // Zero MaxCheckers should default to 4.
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 0, IdleTimeout = TimeSpan.FromSeconds(10) });
        Assert.Equal(4, pool.maxCheckers);
        Assert.Equal(4, pool.checkers.Length);
        Assert.Equal(3, pool.querySem.CurrentCount);
    }

    [Fact]
    public void CheckerPoolStaggeredIdleCleanup()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10), Time = time }, program);

        // Acquire checker A and hold it.
        var ctxA = CoreUtil.WithRequestID(Context.Background, "stagger-A");
        ctxA = CoreUtil.WithCheckerLifetime(ctxA, CheckerLifetime.Temporary);
        var (cA, releaseA) = getChecker(pool, ctxA, null);
        Assert.NotNull(cA);

        // While A is held, acquire a second checker B.
        var ctxB = CoreUtil.WithRequestID(Context.Background, "stagger-B");
        ctxB = CoreUtil.WithCheckerLifetime(ctxB, CheckerLifetime.Temporary);
        var (cB, releaseB) = getChecker(pool, ctxB, null);
        Assert.NotNull(cB);
        Assert.NotSame(cA, cB);

        // Find their indices.
        pool.mu.Enter();
        int idxA = 0;
        int idxB = 0;
        for (int i = 1; i < pool.checkers.Length; i++)
        {
            if (pool.checkers[i] == cA)
            {
                idxA = i;
            }
            if (pool.checkers[i] == cB)
            {
                idxB = i;
            }
        }
        pool.mu.Exit();
        Assert.True(idxA > 0);
        Assert.True(idxB > 0);

        // Release A first. Timer is set for t=10.
        releaseA();
        settle();

        // Release B 6 seconds later. Timer is reset for t=16.
        time.Advance(TimeSpan.FromSeconds(6));
        releaseB();
        settle();

        // At t < 16, both should still exist (timer hasn't fired).
        pool.mu.Enter();
        Assert.NotNull(pool.checkers[idxA]);
        Assert.NotNull(pool.checkers[idxB]);
        pool.mu.Exit();

        // Advance past t=16 (when the timer fires). Both should be disposed
        // because A has been idle 16s and B has been idle 10s.
        time.Advance(TimeSpan.FromSeconds(11));

        pool.mu.Enter();
        Assert.Null(pool.checkers[idxA]);
        Assert.Null(pool.checkers[idxB]);
        pool.mu.Exit();
    }

    [Fact]
    public void CheckerPoolDiscardIdempotent()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 2, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // Create a checker so there's something to discard.
        var ctx = CoreUtil.WithRequestID(Context.Background, "idem-q");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        release();
        settle();

        // First discard should keep idle checkers alive.
        pool.Discard();
        pool.mu.Enter();
        var hasChecker = false;
        foreach (var checker in pool.checkers)
        {
            if (checker != null)
            {
                hasChecker = true;
                break;
            }
        }
        pool.mu.Exit();
        Assert.True(hasChecker, "first Discard should keep idle checkers alive");

        // Second discard should be a no-op (no panic, no state corruption).
        pool.Discard();

        // Pool should still be functional after double Discard.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "post-idem");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Temporary);
        var (c2, release2) = getChecker(pool, ctx2, null);
        Assert.NotNull(c2);
        release2();
    }

    [Fact]
    public void CheckerPoolGetGlobalDiagnosticsEmpty()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });

        // Before any checker is used, global diagnostics should be empty.
        var diags = pool.GetGlobalDiagnostics();
        Assert.Empty(diags);
    }

    [Fact]
    public void CheckerPoolTakeNewGlobalDiagnostics()
    {
        var (_, pool) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });

        // Initially, no new globals.
        Assert.False(pool.TakeNewGlobalDiagnostics(), "should report no new globals initially");

        // Use a checker and trigger diagnostics, then release to run the merge.
        var ctx = CoreUtil.WithRequestID(Context.Background, "global-diag-req");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        var sourceFile = pool.program.GetSourceFile((RootedFilePath)"/src/index.ts");
        var (c, release) = getChecker(pool, ctx, sourceFile);
        Assert.NotNull(c);
        c.GetDiagnostics(ctx.CancellationToken, sourceFile);
        release();

        Assert.True(pool.TakeNewGlobalDiagnostics(), "diagnostics checker should publish missing-lib globals");

        // After taking, a second call should always return false (flag is reset).
        Assert.False(pool.TakeNewGlobalDiagnostics(), "TakeNewGlobalDiagnostics should reset after first call");

        // Releasing the same checker again with the same state should not set the flag.
        var ctx2 = CoreUtil.WithRequestID(Context.Background, "global-diag-req-2");
        ctx2 = CoreUtil.WithCheckerLifetime(ctx2, CheckerLifetime.Diagnostics);
        var (c2, release2) = getChecker(pool, ctx2, sourceFile);
        Assert.NotNull(c2);
        c2.GetDiagnostics(ctx2.CancellationToken, sourceFile);
        release2();

        Assert.False(pool.TakeNewGlobalDiagnostics(), "should not report new globals when checker state is unchanged");
    }

    [Fact]
    public void CheckerPoolAPICheckerDisposedOnCancel()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();
        var sourceFile = program.GetSourceFile((RootedFilePath)"/src/index.ts");
        Assert.NotNull(sourceFile);

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var ctx = CoreUtil.WithCheckerLifetime(Context.Background, CheckerLifetime.API);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);

        // Cancel the API checker.
        var (canceledCtx, cancel) = Context.WithCancel(Context.Background);
        cancel();
        c.GetDiagnostics(canceledCtx.CancellationToken, sourceFile);
        Assert.True(c.WasCanceled());

        // Releasing a canceled API checker must drop it so it isn't reused.
        release();
        settle();

        pool.mu.Enter();
        Assert.Null(pool.persistentChecker);
        pool.mu.Exit();

        // Next API acquisition gets a fresh, usable checker rather than panicking.
        var (c2, release2) = getChecker(pool, ctx, null);
        Assert.NotSame(c, c2);
        release2();
    }

    [Fact]
    public void CheckerPoolNonCancelableContextNoAffinity()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        // A context that carries a request ID but can never be canceled
        // (ctx.Done() == nil) must not register a request association, since
        // there would be no way to clean it up.
        var ctx = CoreUtil.WithRequestID(Context.Background, "uncancelable-req");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        Assert.False(ctx.CancellationToken.CanBeCanceled);

        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        release();
        settle();

        pool.mu.Enter();
        Assert.Empty(pool.requestAssociations);
        pool.mu.Exit();
    }

    [Fact]
    public void CheckerPoolCleanupAfterDiscardIsNoop()
    {
        var (session, _) = setupCheckerPoolSession(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(10) });
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var program = ls.GetProgram();

        var time = new ManualTime();
        var pool = new ProjectCheckerPool(new CheckerPoolOptions { MaxCheckers = 4, IdleTimeout = TimeSpan.FromSeconds(30), Time = time }, program);

        var ctx = CoreUtil.WithRequestID(Context.Background, "discard-cleanup");
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Temporary);
        var (c, release) = getChecker(pool, ctx, null);
        Assert.NotNull(c);
        release();
        settle();

        pool.Discard();

        // Simulate the timer callback firing after Discard() (Stop() does not
        // guarantee the callback won't run). It must be a no-op and must not
        // re-arm the cleanup timer, which would keep the discarded pool alive.
        pool.cleanupIdleCheckers();

        pool.mu.Enter();
        Assert.Null(pool.cleanupTimer);
        var hasChecker = false;
        foreach (var cc in pool.checkers)
        {
            if (cc != null)
            {
                hasChecker = true;
            }
        }
        Assert.True(hasChecker, "idle checkers must survive cleanup on a discarded pool");
        pool.mu.Exit();
    }
}

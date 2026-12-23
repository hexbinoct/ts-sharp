// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Projects;

/// <summary>What is not as in Go. (Go's tests of the pool are checkerpool_test.go.)</summary>
public sealed class CheckerPoolThreadsTests
{
    private static ProjectCheckerPool NewPool()
    {
        var files = new Dictionary<string, MapFile> { ["/a.ts"] = new MapFile { Data = Encoding.UTF8.GetBytes("let a = 1;") } };
        using var session = ProjectTestUtil.NewSession(VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive), inferredOptions: new CompilerOptions { NoLib = Tristate.TSTrue });
        var uri = (DocumentUri)"file:///a.ts";
        session.DidOpenFile(Context.Background, uri, 1, "let a = 1;", LanguageKind.TypeScript);
        return new ProjectCheckerPool(null, session.GetLanguageService(Context.Background, uri).GetProgram());
    }

    /// <summary>As many threads as there are query checkers, each of which takes a second one. In Go, they wait forever.</summary>
    [Fact]
    public void AThreadThatHoldsACheckerGetsItAgain()
    {
        const int Threads = 3;
        ProjectCheckerPool pool = NewPool();
        using var allHoldOne = new Barrier(Threads);
        using var done = new CountdownEvent(Threads);
        var checkers = new HashSet<Checker>();
        for (int i = 0; i < Threads; i++)
        {
            new Thread(() =>
            {
                (Checker outer, Action releaseOuter) = pool.GetChecker(Context.Background, null);
                allHoldOne.SignalAndWait();
                (Checker inner, Action releaseInner) = pool.GetChecker(Context.Background, null);
                releaseInner();
                // The inner release does not give away what the outer call still uses.
                (Checker again, _) = pool.GetChecker(Context.Background, null);
                lock (checkers)
                {
                    if (ReferenceEquals(outer, inner) && ReferenceEquals(outer, again)) checkers.Add(outer);
                }
                allHoldOne.SignalAndWait();
                releaseOuter();
                done.Signal();
            }) { IsBackground = true }.Start();
        }
        Assert.True(done.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        Assert.Equal(Threads, checkers.Count);
    }

    [Fact]
    public void WaitingEndsWithTheRequest()
    {
        ProjectCheckerPool pool = NewPool();
        using var isHeld = new CountdownEvent(3);
        using var release = new ManualResetEventSlim();
        for (int i = 0; i < 3; i++)
        {
            new Thread(() =>
            {
                (_, Action done) = pool.GetChecker(Context.Background, null);
                isHeld.Signal();
                release.Wait();
                done();
            }) { IsBackground = true }.Start();
        }
        Assert.True(isHeld.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        (Context ctx, Action cancel) = Context.WithCancel(Context.Background);
        using var timer = new Timer(_ => cancel(), null, 50, Timeout.Infinite);
        Assert.Throws<ContextError>(() => pool.GetChecker(ctx, null));
        release.Set();
        (_, Action free) = pool.GetChecker(Context.Background, null);
        free();
    }
}

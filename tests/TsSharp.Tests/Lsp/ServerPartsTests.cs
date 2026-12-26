// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading;
using TsSharp.Lsp;
using Xunit;

namespace TsSharp.Tests.Lsp;

/// <summary>dynamic_queue_test.go: the queue is another one here, but what it promises is the same.</summary>
public sealed class ServerQueueTests
{
    [Fact]
    public void Fifo()
    {
        var queue = new ServerQueue<int>();
        for (int i = 0; i < 1000; i++) Assert.True(queue.Put(i));
        for (int i = 0; i < 1000; i++)
        {
            Assert.True(queue.Get(out int item));
            Assert.Equal(i, item);
        }
    }

    [Fact]
    public void ManyThreadsPutOneGets()
    {
        const int Threads = 4, Items = 20_000;
        var queue = new ServerQueue<(int thread, int item)>();
        for (int t = 0; t < Threads; t++)
        {
            int thread = t;
            new Thread(() =>
            {
                for (int i = 0; i < Items; i++) queue.Put((thread, i));
            }).Start();
        }
        var next = new int[Threads];
        for (int i = 0; i < Threads * Items; i++)
        {
            Assert.True(queue.Get(out var item));
            Assert.Equal(next[item.thread]++, item.item);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosingWakesTheReader(bool dropsItems)
    {
        var queue = new ServerQueue<int>();
        var got = new BlockingCollection<int>();
        var reader = new Thread(() =>
        {
            while (queue.Get(out int item)) got.Add(item);
            got.CompleteAdding();
        });
        reader.Start();
        queue.Put(1);
        Assert.Equal(1, got.Take(TestContext.Current.CancellationToken));
        queue.Close(dropsItems);
        Assert.True(reader.Join(TimeSpan.FromSeconds(60)));
        Assert.False(queue.Put(2));
        Assert.False(queue.Get(out _));
    }

    [Fact]
    public void WhatIsInAClosedQueueCanBeKept()
    {
        var kept = new ServerQueue<int>();
        kept.Put(1);
        kept.Close(dropsItems: false);
        Assert.True(kept.Get(out _));
        Assert.False(kept.Get(out _));
        var dropped = new ServerQueue<int>();
        dropped.Put(1);
        dropped.Close(dropsItems: true);
        Assert.False(dropped.Get(out _));
    }
}

public sealed class RequestThreadsTests
{
    /// <summary>However many wait for each other, the one that they all wait for runs.</summary>
    [Fact]
    public void WorkNeverWaitsForAThread()
    {
        var threads = new RequestThreads(TimeSpan.FromMinutes(1));
        using var last = new ManualResetEventSlim();
        using var done = new CountdownEvent(100);
        for (int i = 0; i < 99; i++)
        {
            threads.Run(() =>
            {
                last.Wait();
                done.Signal();
            });
        }
        threads.Run(() =>
        {
            last.Set();
            done.Signal();
        });
        Assert.True(done.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        threads.Close();
    }

    [Fact]
    public void ThreadsAreUsedAgain()
    {
        var threads = new RequestThreads(TimeSpan.FromMinutes(1));
        var ids = new ConcurrentDictionary<int, bool>();
        for (int i = 0; i < 50; i++)
        {
            threads.Run(() => ids[Environment.CurrentManagedThreadId] = true);
            Assert.True(SpinWait.SpinUntil(() => threads.BusyCount == 0, TimeSpan.FromSeconds(60)));
        }
        Assert.Single(ids);
        Assert.Equal(1, threads.ThreadCount);
        threads.Close();
        Assert.Equal(0, threads.ThreadCount);
    }

    [Fact]
    public void IdleThreadsEnd()
    {
        var threads = new RequestThreads(TimeSpan.FromMilliseconds(1));
        for (int round = 0; round < 200; round++)
        {
            // Some of the work comes just when a thread gives up waiting for it.
            using var done = new CountdownEvent(3);
            for (int i = 0; i < 3; i++) threads.Run(() => done.Signal());
            Assert.True(done.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
            Thread.Sleep(round % 3);
        }
        Assert.True(SpinWait.SpinUntil(() => threads.ThreadCount == 0, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void ClosingLetsWorkFinish()
    {
        var threads = new RequestThreads(TimeSpan.FromMinutes(1));
        using var release = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        threads.Run(() =>
        {
            release.Wait();
            done.Set();
        });
        threads.Close();
        release.Set();
        Assert.True(done.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        Assert.True(SpinWait.SpinUntil(() => threads.ThreadCount == 0, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void StacksAreLarge()
    {
        var threads = new RequestThreads(TimeSpan.FromMinutes(1));
        int depth = 0;
        using var done = new ManualResetEventSlim();
        threads.Run(() =>
        {
            depth = Recurse(200_000);
            done.Set();
        });
        Assert.True(done.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        Assert.Equal(200_000, depth);
        threads.Close();

        static int Recurse(int n)
        {
            Span<byte> frame = stackalloc byte[256];
            frame[n % 256] = 1;
            return n == 0 ? 0 : Recurse(n - 1) + frame[n % 256];
        }
    }
}

public sealed class HeapTrimmerTests
{
    /// <summary>Each collection leaves <see cref="Survivors"/>.</summary>
    private sealed class TestHeap : HeapTrimmer.Heap
    {
        internal long Memory, New, Survivors;
        internal int Trims;
        internal readonly List<int> Generations = [];
        internal int Own;

        /// <summary>As with our own collector.</summary>
        internal bool Ages, GivesUp;
        internal int Attempts;

        internal override long MuchGarbage => Ages ? 12L << 20 : base.MuchGarbage;

        internal override int ProjectIsYoung => Ages ? 1 : base.ProjectIsYoung;

        internal override long Used => Memory;

        internal override long Allocated => New;

        internal override int Collections => Generations.Count + Own + Trims;

        internal override long Collect(int generation)
        {
            Attempts++;
            if (GivesUp) return HeapTrimmer.GivenUp;
            Generations.Add(generation);
            return Survivors;
        }

        internal Action? DuringTrim;

        internal override bool Trim()
        {
            Attempts++;
            if (GivesUp) return false;
            Trims++;
            DuringTrim?.Invoke();
            Memory = 100L << 20;
            return true;
        }
    }

    private readonly ManualTime _time = new();
    private readonly TestHeap _heap = new();

    private HeapTrimmer New() => new(_time, _heap);

    private void Work(HeapTrimmer trimmer, int megabytes)
    {
        trimmer.Begin();
        _heap.Memory += (long)megabytes << 20;
        trimmer.End();
    }

    private void Edit(HeapTrimmer trimmer, int megabytes)
    {
        trimmer.Begin();
        _heap.New += (long)megabytes << 20;
        trimmer.End();
    }

    /// <summary>After the collections that follow the load of a project.</summary>
    private HeapTrimmer NewWithProject()
    {
        HeapTrimmer trimmer = New();
        Edit(trimmer, 150);
        _time.Advance(TimeSpan.FromSeconds(1));
        Edit(trimmer, 100);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([2, 2, 2], _heap.Generations);
        _heap.Generations.Clear();
        _heap.Own = 3;
        return trimmer;
    }

    [Fact]
    public void GarbageIsCollectedBetweenEdits()
    {
        using HeapTrimmer trimmer = NewWithProject();
        for (int i = 0; i < 4; i++)
        {
            Edit(trimmer, 20);
            _time.Advance(TimeSpan.FromMilliseconds(50));
        }
        Assert.Empty(_heap.Generations);
        Edit(trimmer, 20);
        _time.Advance(TimeSpan.FromMilliseconds(9));
        Assert.Empty(_heap.Generations); // The answer may not be written yet.
        _time.Advance(TimeSpan.FromMilliseconds(2));
        Assert.Equal([1], _heap.Generations);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1], _heap.Generations);
        Assert.Equal(0, _heap.Trims);
    }

    [Fact]
    public void ARequestDuringATrimIsFollowedByAnotherTrim()
    {
        using HeapTrimmer trimmer = NewWithProject();
        _heap.DuringTrim = () =>
        {
            _heap.DuringTrim = null;
            Edit(trimmer, 150);
            _time.Advance(TimeSpan.FromSeconds(6)); // The timer fires, and the trim is not finished.
        };
        Edit(trimmer, 20);
        _time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(1, _heap.Trims);
        _time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(2, _heap.Trims);
        _time.Advance(TimeSpan.FromSeconds(100));
        Assert.Equal(2, _heap.Trims); // Without a request, not again.
    }

    [Fact]
    public void NoCollectionIfThereWasOne()
    {
        using HeapTrimmer trimmer = NewWithProject();
        Edit(trimmer, 90);
        _heap.Own++;
        Edit(trimmer, 90);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(_heap.Generations);
    }

    [Fact]
    public void NoCollectionWhileARequestRuns()
    {
        using HeapTrimmer trimmer = NewWithProject();
        trimmer.Begin();
        Edit(trimmer, 150);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(_heap.Generations);
        trimmer.End();
        _time.Advance(TimeSpan.FromMilliseconds(11));
        Assert.Equal([1], _heap.Generations);
    }

    [Fact]
    public void AfterAProjectWasLoadedALongerGapIsWaitedFor()
    {
        using HeapTrimmer trimmer = New();
        Edit(trimmer, 150);
        _time.Advance(TimeSpan.FromMilliseconds(50));
        Edit(trimmer, 60);
        _time.Advance(TimeSpan.FromMilliseconds(50));
        Assert.Empty(_heap.Generations);
        // But not forever.
        Edit(trimmer, 60);
        _time.Advance(TimeSpan.FromMilliseconds(11));
        Assert.Equal([2], _heap.Generations);
        _time.Advance(TimeSpan.FromMilliseconds(102));
        Assert.Equal([2, 2], _heap.Generations);
    }

    [Fact]
    public void AProjectThatIsLoadedLaterIsNoticed()
    {
        using HeapTrimmer trimmer = NewWithProject();
        _heap.Survivors = 200L << 20;
        Edit(trimmer, 300);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1, 2], _heap.Generations);
        Edit(trimmer, 100);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1, 2, 2], _heap.Generations);
    }

    [Fact]
    public void ALittleMemoryIsGivenBackAfterALongPause()
    {
        using HeapTrimmer trimmer = New();
        Work(trimmer, 100);
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(0, _heap.Trims);
        _time.Advance(TimeSpan.FromSeconds(1.01));
        Assert.Equal(1, _heap.Trims);
        // Once is enough.
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _heap.Trims);
    }

    [Fact]
    public void MuchMemoryIsGivenBackAfterAShortPause()
    {
        using HeapTrimmer trimmer = New();
        Work(trimmer, 500);
        _time.Advance(TimeSpan.FromSeconds(4));
        Work(trimmer, 0);
        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(0, _heap.Trims);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _heap.Trims);
        // What counts is the growth since then.
        Work(trimmer, 200);
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _heap.Trims);
        Work(trimmer, 200);
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(2, _heap.Trims);
    }

    /// <summary>The trimmer once waited forever then.</summary>
    [Theory]
    [InlineData(500, 5)]
    [InlineData(100, 30)]
    public void ATimerMayBeTooEarly(int megabytes, int seconds)
    {
        _time.Early = TimeSpan.FromMilliseconds(0.5);
        using HeapTrimmer trimmer = New();
        Work(trimmer, megabytes);
        _time.Advance(TimeSpan.FromSeconds(seconds - 0.01));
        Assert.Equal(0, _heap.Trims);
        _time.Advance(TimeSpan.FromSeconds(0.02));
        Assert.Equal(1, _heap.Trims);
    }

    [Fact]
    public void NothingIsDoneWhileARequestRuns()
    {
        using HeapTrimmer trimmer = New();
        trimmer.Begin();
        Work(trimmer, 1000);
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, _heap.Trims);
        trimmer.End();
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _heap.Trims);
    }

    [Fact]
    public void WithAgingEachEditIsFollowedByACollection()
    {
        _heap.Ages = true;
        using HeapTrimmer trimmer = New();
        Edit(trimmer, 150);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([2, 2], _heap.Generations);
        _heap.Generations.Clear();
        _heap.Own = 2;
        for (int i = 0; i < 3; i++)
        {
            Edit(trimmer, 17);
            _time.Advance(TimeSpan.FromMilliseconds(20));
        }
        Assert.Equal([1, 1, 1], _heap.Generations);
        // Too little is not worth it.
        Edit(trimmer, 5);
        _time.Advance(TimeSpan.FromMilliseconds(200));
        Assert.Equal(3, _heap.Attempts - 2);
    }

    [Fact]
    public void ATrimThatWasGivenUpIsRepeated()
    {
        using HeapTrimmer trimmer = New();
        _heap.GivesUp = true;
        Work(trimmer, 1000);
        _time.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal((1, 0), (_heap.Attempts, _heap.Trims));
        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(1, _heap.Attempts);
        _heap.GivesUp = false;
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal((2, 1), (_heap.Attempts, _heap.Trims));
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(1, _heap.Trims);
    }

    [Fact]
    public void ACollectionThatWasGivenUpIsRepeatedInTheNextGap()
    {
        _heap.Ages = _heap.GivesUp = true;
        using HeapTrimmer trimmer = New();
        Edit(trimmer, 150);
        _time.Advance(TimeSpan.FromMilliseconds(105));
        Assert.Equal(1, _heap.Attempts);
        // Now so much was allocated since the first attempt that a short gap is enough.
        Edit(trimmer, 110);
        _heap.GivesUp = false;
        _time.Advance(TimeSpan.FromMilliseconds(15));
        Assert.Equal(2, _heap.Attempts);
        Assert.Equal([2], _heap.Generations);
    }
}

/// <summary>stack_sanitizer_test.go, for the stack traces of .NET.</summary>
public sealed class StackSanitizerTests
{
    [Fact]
    public void OnlyOurFramesAreLeft()
    {
        const string Stack = """
               at System.ThrowHelper.ThrowArgumentOutOfRange_IndexMustBeLessException() + 0x22
               at TsSharp.LanguageServices.LanguageService.getCompletionData(Context ctx, String secretName) in /home/someone/secret-project/Completions.cs:line 1303
               at TsSharp.LanguageServices.LanguageService.<>c__DisplayClass5_0.<ProvideCompletion>b__0(Int32 i) + 0x1c
            --- End of stack trace from previous location ---
               at Someone.Else.Method(String s)
            """;
        Assert.Equal("""
               (REDACTED FRAME)
               at TsSharp.LanguageServices.LanguageService.getCompletionData()
               at TsSharp.LanguageServices.LanguageService.<>c__DisplayClass5_0.<ProvideCompletion>b__0()
               (REDACTED FRAME)
               (REDACTED FRAME)
            """.ReplaceLineEndings("\n"), StackSanitizer.Sanitize(Stack));
        Assert.Equal("", StackSanitizer.Sanitize(null));
    }

    [Fact]
    public void ARealStackTraceHasOurFrames()
    {
        Exception thrown = Assert.ThrowsAny<Exception>(() => TsSharp.TsPath.TsPathUtil.RootedPathFromAbsolute("relative"));
        Assert.Contains("at TsSharp.TsPath.TsPathUtil.RootedPathFromAbsolute()", StackSanitizer.Sanitize(thrown.StackTrace));
    }

    /// <summary>Go: <c>TestSanitizedStackTraceDefeatsVSCodeGenericSecretRegex</c>.</summary>
    [Fact]
    public void VSCodesGenericSecretRegexDoesNotMatch()
    {
        var secret = new Regex("(key|token|sig|secret|signature|password|passwd|pwd|android:value)[^a-zA-Z0-9]", RegexOptions.IgnoreCase);
        string sanitized = StackSanitizer.Sanitize("   at TsSharp.A.nextToken(Int32 i)\n   at TsSharp.A.getEffectiveSignature()\n   at TsSharp.A.Key.Sig(X x)");
        Assert.DoesNotMatch(secret, sanitized);
        Assert.Equal("   at TsSharp.A.nextToken()\n   at TsSharp.A.getEffectiveSignature()\n   at TsSharp.A.Key.Sig()", sanitized.Replace("X_X", ""));
    }
}

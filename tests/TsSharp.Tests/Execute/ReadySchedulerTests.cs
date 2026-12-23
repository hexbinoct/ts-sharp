// C#-only tests: Execute/Build/ReadyScheduler.cs has no Go counterpart.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TsSharp.Execute.Build;
using Xunit;

namespace TsSharp.Tests.ExecuteTests;

public class ReadySchedulerTests
{
    private static List<int> RunOrder(int[][] upstream, long[] weights, int workers)
    {
        var started = new List<int>();
        ReadyScheduler.Run(upstream, weights, workers, i => { lock (started) { started.Add(i); } });
        return started;
    }

    [Fact]
    public void Empty() => Assert.Empty(RunOrder([], [], 4));

    [Fact]
    public void OneWorkerTakesTheHeaviestRemainingChainFirst()
    {
        // 0 (light) stands alone; 1 leads to 3 and the heavy 4; 2 is heavier than 1 itself but leads nowhere.
        int[][] upstream = [[], [], [], [1], [3]];
        Assert.Equal([1, 3, 4, 2, 0], RunOrder(upstream, [1, 1, 5, 1, 9], 1));
    }

    [Fact]
    public void EqualChainsKeepTheirOrder() => Assert.Equal([0, 1, 2, 3], RunOrder([[], [], [], []], [1, 1, 1, 1], 1));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(16)]
    public void RandomGraphs(int workers)
    {
        var random = new Random(workers);
        for (int round = 0; round < 200; round++)
        {
            int n = random.Next(1, 40);
            var upstream = new int[n][];
            var weights = new long[n];
            for (int i = 0; i < n; i++)
            {
                upstream[i] = [.. Enumerable.Range(0, i).Where(_ => random.Next(4) == 0)];
                weights[i] = random.Next(100);
            }
            var runs = new int[n];
            var done = new bool[n];
            int running = 0;
            int tooMany = 0;
            int tooEarly = 0;
            ReadyScheduler.Run(upstream, weights, workers, i =>
            {
                if (Interlocked.Increment(ref running) > workers)
                {
                    Interlocked.Increment(ref tooMany);
                }
                if (upstream[i].Any(u => !Volatile.Read(ref done[u])))
                {
                    Interlocked.Increment(ref tooEarly);
                }
                Interlocked.Increment(ref runs[i]);
                Thread.SpinWait(random.Next(50));
                Volatile.Write(ref done[i], true);
                Interlocked.Decrement(ref running);
            });
            Assert.All(runs, r => Assert.Equal(1, r));
            Assert.Equal((0, 0), (tooMany, tooEarly));
        }
    }

    [Fact]
    public void IndependentItemsRunAtTheSameTime()
    {
        // Each of the three waits for the others: this only finishes if finishing item 0 starts all of them.
        using var barrier = new Barrier(3);
        int met = 0;
        ReadyScheduler.Run((int[][])[[], [0], [0], [0]], [1, 1, 1, 1], 4, i =>
        {
            if (i != 0 && barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
            {
                Interlocked.Increment(ref met);
            }
        });
        Assert.Equal(3, met);
    }

    [Fact]
    public void AFailureStillRunsTheDependentsAndIsRethrown()
    {
        var ran = new List<int>();
        var e = Assert.Throws<InvalidOperationException>(() => ReadyScheduler.Run((int[][])[[], [0], [1]], [1, 1, 1], 2, i =>
        {
            lock (ran)
            {
                ran.Add(i);
            }
            if (i == 0)
            {
                throw new InvalidOperationException("first");
            }
        }));
        Assert.Equal("first", e.Message);
        Assert.Equal([0, 1, 2], ran);
    }

    [Fact]
    public void AnItemBeforeItsUpstreamIsRejected() =>
        Assert.Throws<ArgumentException>(() => ReadyScheduler.Run((int[][])[[1], []], [1, 1], 2, _ => { }));
}

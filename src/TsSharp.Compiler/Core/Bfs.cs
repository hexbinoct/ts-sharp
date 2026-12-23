// Ported from TypeScript v7.1.2: tsc/internal/core/bfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Collections;

namespace TsSharp.Core;

/// <summary>Go: <c>core.BreadthFirstSearchResult[N]</c>.</summary>
public readonly record struct BreadthFirstSearchResult<N>(bool Stopped, List<N>? Path);

internal sealed class BreadthFirstSearchJob<N>(N node, BreadthFirstSearchJob<N>? parent)
{
    public readonly N Node = node;
    public readonly BreadthFirstSearchJob<N>? Parent = parent;
}

/// <summary>Go: <c>core.BreadthFirstSearchLevel[K, N]</c>.</summary>
public sealed class BreadthFirstSearchLevel<K, N> where K : notnull
{
    internal readonly OrderedMap<K, BreadthFirstSearchJob<N>> Jobs;

    internal BreadthFirstSearchLevel(OrderedMap<K, BreadthFirstSearchJob<N>> jobs)
    {
        Jobs = jobs;
    }

    public bool Has(K key) => Jobs.Has(key);

    public void Delete(K key) => Jobs.Delete(key);

    public void Range(Func<K, N, bool> f)
    {
        foreach (var (key, job) in Jobs.Entries())
        {
            if (!f(key, job.Node))
            {
                return;
            }
        }
    }
}

/// <summary>Go: <c>core.BreadthFirstSearchOptions[K, N]</c>.</summary>
public sealed class BreadthFirstSearchOptions<K, N> where K : notnull
{
    /// <summary>A set of nodes that have already been visited. If null, a new set will be created.</summary>
    public SyncSet<K>? Visited;

    /// <summary>If provided, called before each level, giving the caller an opportunity to remove nodes.</summary>
    public Action<BreadthFirstSearchLevel<K, N>>? PreprocessLevel;
}

public static partial class CoreUtil
{
    /// <summary>
    /// Performs a breadth-first search starting from <paramref name="start"/>. Nodes are processed in parallel; the
    /// result is the path from the first node (in level order) that satisfies <paramref name="visit"/> back to the start.
    /// </summary>
    public static BreadthFirstSearchResult<N> BreadthFirstSearchParallel<N>(N start, Func<N, N[]?> neighbors,
        Func<N, (bool isResult, bool stop)> visit) where N : notnull
    {
        return BreadthFirstSearchParallelEx(start, neighbors, visit, new BreadthFirstSearchOptions<N, N>(), static n => n);
    }

    /// <summary>
    /// Like <see cref="BreadthFirstSearchParallel{N}"/>, but allows a pre-seeded visited set and a preprocessing
    /// function that can remove nodes from each level before parallel processing.
    /// </summary>
    public static BreadthFirstSearchResult<N> BreadthFirstSearchParallelEx<K, N>(N start, Func<N, N[]?> neighbors,
        Func<N, (bool isResult, bool stop)> visit, BreadthFirstSearchOptions<K, N> options, Func<N, K> getKey) where K : notnull
    {
        SyncSet<K> visited = options.Visited ?? new SyncSet<K>();

        BreadthFirstSearchJob<N>? fallback = null;

        // processLevel processes each node at the current level in parallel. It produces either a list of jobs to be
        // processed in the next level, or a result if the visit function returns true for any node.
        (bool stop, BreadthFirstSearchJob<N>? job, OrderedMap<K, BreadthFirstSearchJob<N>>? next) ProcessLevel(
            int index, OrderedMap<K, BreadthFirstSearchJob<N>> jobs)
        {
            long lowestFallback = long.MaxValue;
            long lowestGoal = long.MaxValue;
            long nextJobCount = 0;
            options.PreprocessLevel?.Invoke(new BreadthFirstSearchLevel<K, N>(jobs));
            var next = new BreadthFirstSearchJob<N>[jobs.Size()][];
            var levelJobs = new BreadthFirstSearchJob<N>[jobs.Size()];
            int n = 0;
            foreach (BreadthFirstSearchJob<N> j in jobs.Values())
            {
                levelJobs[n++] = j;
            }
            void Process(int i)
            {
                BreadthFirstSearchJob<N> j = levelJobs[i];
                if (i >= Interlocked.Read(ref lowestGoal))
                {
                    return; // Stop processing if we already found a lower result
                }

                // If we have already visited this node, skip it. (We deduplicated jobs before queuing the level, so a
                // visited node was visited at a previous level, where `visit` must have returned false.)
                if (!visited.AddIfAbsent(getKey(j.Node)))
                {
                    return;
                }

                var (isResult, stop) = visit(j.Node);
                if (isResult)
                {
                    // We found a result, so we will stop at this level, but an earlier job may still find a true
                    // result at a lower index.
                    if (stop)
                    {
                        UpdateMin(ref lowestGoal, i);
                        return;
                    }
                    if (Volatile.Read(ref fallback) is null)
                    {
                        UpdateMin(ref lowestFallback, i);
                    }
                }

                if (i >= Interlocked.Read(ref lowestGoal))
                {
                    return;
                }
                // Add the next level jobs
                N[]? neighborNodes = neighbors(j.Node);
                if (neighborNodes is { Length: > 0 })
                {
                    Interlocked.Add(ref nextJobCount, neighborNodes.Length);
                    var mapped = new BreadthFirstSearchJob<N>[neighborNodes.Length];
                    for (int k = 0; k < neighborNodes.Length; k++)
                    {
                        mapped[k] = new BreadthFirstSearchJob<N>(neighborNodes[k], j);
                    }
                    next[i] = mapped;
                }
            }
            if (n == 1)
            {
                Process(0);
            }
            else
            {
                // Not Parallel.For: a visit can hold a lock that another one waits for while it waits for a work group of
                // its own (the project system makes programs here). See ParallelWorkGroup.
                IWorkGroup wg = NewWorkGroup(0);
                for (int i = 0; i < n; i++)
                {
                    int job = i;
                    wg.Queue(() => Process(job));
                }
                wg.RunAndWait();
            }
            long goal = Interlocked.Read(ref lowestGoal);
            if (goal != long.MaxValue)
            {
                // If we found a result, return it immediately.
                var (_, job, _) = jobs.EntryAt((int)goal);
                return (true, job, null);
            }
            if (fallback is null)
            {
                long fb = Interlocked.Read(ref lowestFallback);
                if (fb != long.MaxValue)
                {
                    (_, fallback, _) = jobs.EntryAt((int)fb);
                }
            }
            var nextJobs = CollectionsUtil.NewOrderedMapWithSizeHint<K, BreadthFirstSearchJob<N>>((int)Interlocked.Read(ref nextJobCount));
            foreach (BreadthFirstSearchJob<N>[]? js in next)
            {
                if (js is null)
                {
                    continue;
                }
                foreach (BreadthFirstSearchJob<N> j in js)
                {
                    K key = getKey(j.Node);
                    if (!nextJobs.Has(key))
                    {
                        // Deduplicate synchronously to avoid messy locks.
                        nextJobs.Set(key, j);
                    }
                }
            }
            return (false, null, nextJobs);
        }

        static List<N>? CreatePath(BreadthFirstSearchJob<N>? job)
        {
            List<N>? path = null;
            while (job is not null)
            {
                (path ??= []).Add(job.Node);
                job = job.Parent;
            }
            return path;
        }

        int levelIndex = 0;
        OrderedMap<K, BreadthFirstSearchJob<N>>? level = CollectionsUtil.NewOrderedMapFromList<K, BreadthFirstSearchJob<N>>(
            [new MapEntry<K, BreadthFirstSearchJob<N>>(getKey(start), new BreadthFirstSearchJob<N>(start, null))]);
        while (level.Size() > 0)
        {
            var result = ProcessLevel(levelIndex, level!);
            if (result.stop)
            {
                return new BreadthFirstSearchResult<N>(true, CreatePath(result.job));
            }
            else if (result.job is not null && fallback is null)
            {
                fallback = result.job;
            }
            level = result.next;
            levelIndex++;
        }
        return new BreadthFirstSearchResult<N>(false, CreatePath(fallback));
    }

    /// <summary>Updates <paramref name="a"/> to <paramref name="candidate"/> if it is less than the current value.</summary>
    private static bool UpdateMin(ref long a, long candidate)
    {
        while (true)
        {
            long current = Interlocked.Read(ref a);
            if (current < candidate)
            {
                return false;
            }
            if (Interlocked.CompareExchange(ref a, candidate, current) == current)
            {
                return true;
            }
        }
    }
}

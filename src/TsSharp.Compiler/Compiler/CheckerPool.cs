// Ported from TypeScript v7.1.2: tsc/internal/compiler/checkerpool.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.EventTracing;
using TsSharp.Module;
using Tracer = TsSharp.Checking.Tracer;

namespace TsSharp.Compiling;

/// <summary>
/// Go: <c>compiler.CheckerPool</c> — implemented by the project system to provide checkers with request-scoped
/// lifetime and reclamation. It returns a checker and a release function that must be called when the caller is done
/// with the checker. The returned checker must not be accessed concurrently; each acquisition is exclusive.
/// Acquisitions are not reentrant, even when they share a request ID. Callers must pass an already acquired checker to
/// nested operations instead of acquiring again. If file is non-null, the pool may use it as an affinity hint to return
/// the same checker for the same file across calls.
/// </summary>
public interface CheckerPool
{
    (Checker checker, Action done) GetChecker(Context ctx, SourceFile file);
}

/// <summary>Go: <c>compiler.checkerAssociationPolicy</c>.</summary>
internal struct checkerAssociationPolicy
{
    internal bool prioritizeSourceFiles;
    internal int sourceFileWeightMultiplier;
    internal int balancePenaltyMultiplier;
}

/// <summary>Go: <c>compiler.checkerPool</c>.</summary>
internal sealed class checkerPool : CheckerPool
{
    internal Program program;
    internal Tracing tracing;

    private readonly Lock createCheckersOnce = new();
    private bool createCheckersDone;
    internal Checker[] checkers;
    internal Lock[] locks;
    internal Dictionary<SourceFile, Checker> fileAssociations;
    internal int[] associations; // from ProgramFactories.AssignCheckers, if set

    /*
    Checker association is a balanced graph-partitioning problem:

      - A vertex is a source file.
      - An undirected edge connects two files for each resolved, in-program import
        entry between them. Multiple entries may connect the same pair and therefore
        strengthen their affinity. Self-imports and unresolved or external targets do
        not create edges.
      - A partition is a checker with its own symbol, type, and instantiation caches.

    Putting related files on the same checker reduces duplicated cache construction,
    but concentrating too many roots on one checker increases the parallel critical
    path. We use weighted FENNEL to trade off those objectives:

      affinity(partition) - alpha * incrementalLoadPenalty(partition)

    See Tsourakakis et al., "FENNEL: Streaming Graph Partitioning for Massive Scale
    Graphs", WSDM 2014: https://doi.org/10.1145/2556195.2556213.

    FENNEL is sensitive to stream order (see the Go source for the calibration notes);
    stream order is part of the policy below, rather than an incidental implementation detail.
    */

    /// <summary>
    /// Go: <c>(*checkerPool).GetChecker</c> — implements CheckerPool. When file is non-null, returns the checker
    /// associated with that file; otherwise returns the first checker.
    /// </summary>
    public (Checker checker, Action done) GetChecker(Context ctx, SourceFile file)
    {
        if (file != null)
        {
            return getCheckerForFileExclusive(ctx, file);
        }
        createCheckers();
        var c = checkers[0];
        locks[0].Enter();
        return (c, CompilerUtil.onceFunc(locks[0].Exit));
    }

    /// <summary>
    /// Go: <c>(*checkerPool).getCheckerForFileNonExclusive</c> — returns the checker for the given file without
    /// locking. This is only safe when the caller guarantees no concurrent access to the same checker, e.g. for
    /// read-only operations like obtaining an emit resolver.
    /// </summary>
    internal (Checker checker, Action done) getCheckerForFileNonExclusive(SourceFile file)
    {
        createCheckers();
        return (fileAssociations[file], CompilerUtil.noop);
    }

    /// <summary>Go: <c>(*checkerPool).getCheckerForFileExclusive</c>.</summary>
    internal (Checker checker, Action done) getCheckerForFileExclusive(Context ctx, SourceFile file)
    {
        createCheckers();
        var c = fileAssociations[file];
        int idx = Array.IndexOf(checkers, c);
        locks[idx].Enter();
        return (c, CompilerUtil.onceFunc(locks[idx].Exit));
    }

    /// <summary>Go: <c>(*checkerPool).getCheckerNonExclusive</c> — returns the first checker without locking.</summary>
    internal (Checker checker, Action done) getCheckerNonExclusive()
    {
        createCheckers();
        return (checkers[0], CompilerUtil.noop);
    }

    /// <summary>Go: <c>(*checkerPool).createCheckers</c>.</summary>
    internal void createCheckers()
    {
        if (Volatile.Read(ref createCheckersDone))
        {
            return;
        }
        lock (createCheckersOnce)
        {
            if (createCheckersDone)
            {
                return;
            }
            int checkerCount = checkers.Length;
            var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(program.SingleThreaded()));
            for (int i = 0; i < checkerCount; i++)
            {
                int index = i;
                wg.Queue(() =>
                {
                    Tracer tracer = null;
                    if (tracing != null)
                    {
                        tracer = CheckerUtil.NewTracer(tracing, index);
                    }
                    (checkers[index], locks[index]) = CheckerUtil.NewChecker(program, tracer);
                });
            }

            wg.RunAndWait();

            var files = program.files;
            var assoc = associations ?? new int[files.Length];
            if (checkerCount > 1 && associations == null)
            {
                var baseWeights = new int[files.Length];
                var importCounts = new int[files.Length];
                var isDeclarationFile = new bool[files.Length];
                int totalBaseWeight = 0;
                int declarationBaseWeight = 0;
                for (int i = 0; i < files.Length; i++)
                {
                    var file = files[i];
                    // Go's len(file.Text()) is the UTF-8 byte length; it decides which checker gets which file, and
                    // that shows in type ids (union order in messages) and in --extendedDiagnostics counts.
                    int baseWeight = CompilerUtil.getCheckerAssociationBaseWeight(file.NodeCount, Encoding.UTF8.GetByteCount(file.Text()));
                    totalBaseWeight += baseWeight;
                    if (file.IsDeclarationFile)
                    {
                        declarationBaseWeight += baseWeight;
                    }
                    baseWeights[i] = baseWeight;
                    importCounts[i] = file.Imports()?.Length ?? 0;
                    isDeclarationFile[i] = file.IsDeclarationFile;
                }
                var policy = CompilerUtil.getCheckerAssociationPolicy(totalBaseWeight, declarationBaseWeight, checkerCount);
                if (policy.sourceFileWeightMultiplier != 1)
                {
                    // Apply this before import normalization. The policy intentionally
                    // increases both source-file work and the normalized import unit.
                    for (int i = 0; i < isDeclarationFile.Length; i++)
                    {
                        if (!isDeclarationFile[i])
                        {
                            baseWeights[i] *= policy.sourceFileWeightMultiplier;
                        }
                    }
                }
                var fileWeights = CompilerUtil.getCheckerAssociationWeights(baseWeights, importCounts);
                var adjacentFiles = getImportAdjacency();
                var fileOrder = CompilerUtil.getCheckerAssociationOrder(fileWeights, isDeclarationFile, policy.prioritizeSourceFiles);
                assoc = CompilerUtil.getCheckerAssociationsInOrder(fileWeights, adjacentFiles, fileOrder, checkerCount, policy.balancePenaltyMultiplier);
            }
            fileAssociations = new Dictionary<SourceFile, Checker>(files.Length, ReferenceEqualityComparer.Instance);
            for (int i = 0; i < files.Length; i++)
            {
                fileAssociations[files[i]] = checkers[assoc[i]];
            }
            Volatile.Write(ref createCheckersDone, true);
        }
    }

    /// <summary>
    /// Go: <c>(*checkerPool).getImportAdjacency</c> — an undirected import graph represented by file index. A directed
    /// import from A to B makes both files adjacent because either file can benefit from sharing checker caches with the other.
    /// </summary>
    internal List<int>[] getImportAdjacency()
    {
        var files = program.files;
        var fileIndices = new Dictionary<SourceFile, int>(files.Length, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < files.Length; i++)
        {
            fileIndices[files[i]] = i;
        }
        var adjacentFiles = new List<int>[files.Length];
        for (int fileIndex = 0; fileIndex < files.Length; fileIndex++)
        {
            var file = files[fileIndex];
            if (!program.resolvedModules.TryGetValue(file.PathKey(), out var resolvedModules) || resolvedModules == null)
            {
                continue;
            }
            foreach (var resolved in resolvedModules.Values)
            {
                if (resolved == null || !resolved.IsResolved())
                {
                    continue;
                }
                var importedFile = program.GetSourceFileForResolvedModule(resolved);
                if (importedFile == null || !fileIndices.TryGetValue(importedFile, out int importedIndex) || importedIndex == fileIndex)
                {
                    continue;
                }
                (adjacentFiles[fileIndex] ??= []).Add(importedIndex);
                (adjacentFiles[importedIndex] ??= []).Add(fileIndex);
            }
        }
        return adjacentFiles;
    }

    /// <summary>
    /// Go: <c>(*checkerPool).forEachCheckerParallel</c> — runs cb for each checker in the pool concurrently, locking
    /// and unlocking checker mutexes as it goes, making it safe to call from many threads simultaneously.
    /// </summary>
    internal void forEachCheckerParallel(Action<int, Checker> cb)
    {
        createCheckers();
        var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(program.SingleThreaded()));
        for (int idx = 0; idx < checkers.Length; idx++)
        {
            int index = idx;
            var checker = checkers[idx];
            wg.Queue(() =>
            {
                lock (locks[index])
                {
                    cb(index, checker);
                }
            });
        }
        wg.RunAndWait();
    }

    /// <summary>Go: <c>(*checkerPool).GetGlobalDiagnostics</c>.</summary>
    internal Diagnostic[] GetGlobalDiagnostics()
    {
        createCheckers();
        var globalDiagnostics = new Diagnostic[checkers.Length][];
        forEachCheckerParallel((idx, checker) =>
        {
            globalDiagnostics[idx] = checker.GetGlobalDiagnostics();
        });
        var all = new List<Diagnostic>();
        foreach (var diags in globalDiagnostics)
        {
            if (diags != null) all.AddRange(diags);
        }
        return CompilerUtil.SortAndDeduplicateDiagnostics(all.ToArray());
    }

    /// <summary>
    /// Go: <c>(*checkerPool).forEachCheckerGroupDo</c> — runs one task per checker in parallel. Each task iterates the
    /// provided files, processing only those assigned to its checker. Within each checker's set, files are visited in
    /// their original order.
    /// </summary>
    internal void forEachCheckerGroupDo(Context ctx, SourceFile[] files, bool singleThreaded, Action<Checker, int, SourceFile> cb)
    {
        if (ctx.Err() != null)
        {
            return;
        }
        program.bindSourceFiles(ctx);
        if (ctx.Err() != null)
        {
            return;
        }
        createCheckers();

        int checkerCount = checkers.Length;
        var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(singleThreaded));
        for (int checkerIdx = 0; checkerIdx < checkerCount; checkerIdx++)
        {
            int index = checkerIdx;
            wg.Queue(() =>
            {
                lock (locks[index])
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        if (ctx.Err() != null)
                        {
                            return;
                        }
                        var file = files[i];
                        var checker = checkers[index];
                        if (checker == fileAssociations[file])
                        {
                            cb(checker, i, file);
                        }
                    }
                }
            });
        }
        wg.RunAndWait();
    }

    /// <summary>
    /// Go: <c>(*checkerPool).groupFilesByChecker</c> — the indices of files grouped by the checker each file is
    /// associated with. Files keep their order within each group.
    /// </summary>
    internal List<int>[] groupFilesByChecker(SourceFile[] files)
    {
        createCheckers();
        var groups = new List<int>[checkers.Length];
        for (int i = 0; i < files.Length; i++)
        {
            int idx = Array.IndexOf(checkers, fileAssociations[files[i]]);
            (groups[idx] ??= []).Add(i);
        }
        return groups;
    }
}

public static partial class CompilerUtil
{
    // The constants below are empirical safety factors for a work proxy that cannot observe future semantic cache
    // construction (see the Go source for how they were calibrated). Rebenchmark before changing them.
    internal const int checkerAssociationTextWeightDivisor = 100;
    internal const int checkerAssociationSourceFileWeightMultiplier = 4;
    internal const int checkerAssociationBalancePenaltyMultiplier = 16;
    internal const int checkerAssociationPrioritizedSourcePenalty = 12;
    internal const int checkerAssociationStrongBalanceMinCheckerCount = 4;

    internal static readonly Action noop = static () => { };

    /// <summary>Go: <c>sync.OnceFunc(f)</c>.</summary>
    internal static Action onceFunc(Action f)
    {
        int called = 0;
        return () =>
        {
            if (Interlocked.Exchange(ref called, 1) == 0)
            {
                f();
            }
        };
    }

    /// <summary>
    /// Go: <c>compiler.getCheckerAssociationPolicy</c> — selects one of three calibrated regimes: source-dominated (any
    /// checker count); declaration-heavy with at least checkerAssociationStrongBalanceMinCheckerCount checkers;
    /// declaration-heavy with fewer checkers.
    /// </summary>
    internal static checkerAssociationPolicy getCheckerAssociationPolicy(int totalWeight, int declarationWeight, int checkerCount)
    {
        if (shouldPrioritizeSourceFiles(totalWeight, declarationWeight, checkerCount))
        {
            return new checkerAssociationPolicy
            {
                prioritizeSourceFiles = true,
                sourceFileWeightMultiplier = 1,
                balancePenaltyMultiplier = checkerAssociationPrioritizedSourcePenalty,
            };
        }
        if (checkerCount >= checkerAssociationStrongBalanceMinCheckerCount)
        {
            return new checkerAssociationPolicy
            {
                sourceFileWeightMultiplier = checkerAssociationSourceFileWeightMultiplier,
                balancePenaltyMultiplier = checkerAssociationBalancePenaltyMultiplier,
            };
        }
        return new checkerAssociationPolicy
        {
            sourceFileWeightMultiplier = 1,
            balancePenaltyMultiplier = 1,
        };
    }

    /// <summary>
    /// Go: <c>compiler.getCheckerAssociationsInOrder</c> — partitions the import graph using a weighted adaptation of
    /// FENNEL's streaming graph-partitioning objective with gamma = 3/2. A null order means stable program order.
    /// </summary>
    internal static int[] getCheckerAssociationsInOrder(int[] fileWeights, List<int>[] adjacentFiles, int[] fileOrder, int checkerCount, int penaltyMultiplier)
    {
        if (fileWeights.Length == 0)
        {
            return null;
        }

        int totalWeight = 0;
        int maxFileWeight = 0;
        int edgeCount = 0;
        for (int i = 0; i < fileWeights.Length; i++)
        {
            int weight = fileWeights[i];
            totalWeight += weight;
            maxFileWeight = Math.Max(maxFileWeight, weight);
            edgeCount += adjacentFiles[i]?.Count ?? 0;
        }

        var associations = new int[fileWeights.Length];
        for (int i = 0; i < associations.Length; i++)
        {
            associations[i] = -1;
        }
        var checkerWeights = new int[checkerCount];
        int averageCheckerWeight = (totalWeight + checkerCount - 1) / checkerCount;
        int maxCheckerWeight = Math.Max(maxFileWeight, averageCheckerWeight + averageCheckerWeight / 100);
        double totalWeightFloat = totalWeight;
        double alpha = (double)penaltyMultiplier * (double)(edgeCount / 2) * Math.Sqrt(checkerCount) / (totalWeightFloat * Math.Sqrt(totalWeightFloat));
        var neighborCounts = new int[checkerCount];

        for (int position = 0; position < fileWeights.Length; position++)
        {
            int fileIndex = position;
            if (fileOrder != null)
            {
                fileIndex = fileOrder[position];
            }

            Array.Clear(neighborCounts);
            foreach (int adjacentFile in adjacentFiles[fileIndex] ?? [])
            {
                int checkerIndex = associations[adjacentFile];
                if (checkerIndex >= 0)
                {
                    neighborCounts[checkerIndex]++;
                }
            }

            int bestChecker = -1;
            double bestScore = double.NegativeInfinity;
            for (int checkerIndex = 0; checkerIndex < checkerWeights.Length; checkerIndex++)
            {
                int checkerWeight = checkerWeights[checkerIndex];
                if (checkerWeight + fileWeights[fileIndex] > maxCheckerWeight)
                {
                    continue;
                }
                double oldWeight = checkerWeight;
                double newWeight = checkerWeight + fileWeights[fileIndex];
                double newPenalty = newWeight * Math.Sqrt(newWeight);
                double oldPenalty = oldWeight * Math.Sqrt(oldWeight);
                double penalty = alpha * (newPenalty - oldPenalty);
                double score = neighborCounts[checkerIndex] - penalty;
                if (score > bestScore || score == bestScore && (bestChecker < 0 || checkerWeight < checkerWeights[bestChecker]))
                {
                    bestChecker = checkerIndex;
                    bestScore = score;
                }
            }
            if (bestChecker < 0)
            {
                bestChecker = 0;
                for (int checkerIndex = 1; checkerIndex < checkerWeights.Length; checkerIndex++)
                {
                    if (checkerWeights[checkerIndex] < checkerWeights[bestChecker])
                    {
                        bestChecker = checkerIndex;
                    }
                }
            }
            associations[fileIndex] = bestChecker;
            checkerWeights[bestChecker] += fileWeights[fileIndex];
        }
        return associations;
    }

    /// <summary>
    /// Go: <c>compiler.getCheckerAssociationOrder</c> — places source files before declarations and orders each group by
    /// descending estimated work. Returning null preserves program order.
    /// </summary>
    internal static int[] getCheckerAssociationOrder(int[] fileWeights, bool[] isDeclarationFile, bool prioritizeSourceFiles)
    {
        if (!prioritizeSourceFiles)
        {
            return null;
        }
        var fileOrder = new int[fileWeights.Length];
        for (int i = 0; i < fileOrder.Length; i++)
        {
            fileOrder[i] = i;
        }
        // Go: sort.Slice with a total order (ties broken by index), so the algorithm does not affect the result.
        GoSort.SortFunc<int>(fileOrder, (left, right) =>
        {
            if (isDeclarationFile[left] != isDeclarationFile[right])
            {
                return !isDeclarationFile[left] ? -1 : 1;
            }
            if (fileWeights[left] != fileWeights[right])
            {
                return fileWeights[left] > fileWeights[right] ? -1 : 1;
            }
            return left.CompareTo(right);
        });
        return fileOrder;
    }

    /// <summary>Go: <c>compiler.getCheckerAssociationBaseWeight</c>.</summary>
    internal static int getCheckerAssociationBaseWeight(int nodeCount, int textLength) =>
        Math.Max(nodeCount + textLength / checkerAssociationTextWeightDivisor, 1);

    /// <summary>
    /// Go: <c>compiler.shouldPrioritizeSourceFiles</c> — whether all declaration-file base work is at most half of one
    /// average checker load: declarationWeight &lt;= totalWeight / (2 * checkerCount).
    /// </summary>
    internal static bool shouldPrioritizeSourceFiles(int totalWeight, int declarationWeight, int checkerCount) =>
        declarationWeight * checkerCount * 2 <= totalWeight;

    /// <summary>
    /// Go: <c>compiler.getCheckerAssociationWeights</c> — combines local syntax work with syntactic import fanout. One
    /// import unit is totalBaseWeight / totalImports, so imports collectively contribute approximately the same vertex
    /// weight as syntax.
    /// </summary>
    internal static int[] getCheckerAssociationWeights(int[] baseWeights, int[] importCounts)
    {
        int totalBaseWeight = 0;
        int totalImports = 0;
        for (int i = 0; i < baseWeights.Length; i++)
        {
            totalBaseWeight += baseWeights[i];
            totalImports += importCounts[i];
        }
        int importWeight = 0;
        if (totalImports > 0)
        {
            importWeight = Math.Max(totalBaseWeight / totalImports, 1);
        }
        var fileWeights = new int[baseWeights.Length];
        for (int i = 0; i < baseWeights.Length; i++)
        {
            fileWeights[i] = baseWeights[i] + importCounts[i] * importWeight;
        }
        return fileWeights;
    }

    /// <summary>Go: <c>compiler.newCheckerPool</c>.</summary>
    internal static checkerPool newCheckerPool(Program program) => newCheckerPoolWithTracing(program, null);

    /// <summary>Go: <c>compiler.newCheckerPoolWithTracing</c>.</summary>
    internal static checkerPool newCheckerPoolWithTracing(Program program, Tracing tr) => newCheckerPoolWithAssignment(program, tr, null);

    /// <summary>
    /// Go: <c>compiler.newCheckerPoolWithAssignment</c> — newCheckerPoolWithTracing with the checker of each file given
    /// by assign, if set; see ProgramFactories.AssignCheckers.
    /// </summary>
    internal static checkerPool newCheckerPoolWithAssignment(Program program, Tracing tr, Func<SourceFile[], int[]> assign)
    {
        int[] associations = null;
        int checkerCount = 4;
        if (assign != null)
        {
            associations = assign(program.files);
            checkerCount = 1;
            if (associations is { Length: > 0 })
            {
                int max = associations[0];
                foreach (int a in associations)
                {
                    max = Math.Max(max, a);
                }
                checkerCount = max + 1;
            }
        }
        else
        {
            if (program.SingleThreaded())
            {
                checkerCount = 1;
            }
            else if (program.Options().Checkers is { } c)
            {
                checkerCount = c;
            }
            checkerCount = Math.Max(Math.Min(Math.Min(checkerCount, program.files.Length), 256), 1);
        }

        return new checkerPool
        {
            program = program,
            checkers = new Checker[checkerCount],
            locks = new Lock[checkerCount],
            tracing = tr,
            associations = associations,
        };
    }
}

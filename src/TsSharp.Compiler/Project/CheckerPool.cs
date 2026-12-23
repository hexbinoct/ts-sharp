// Ported from TypeScript v7.1.2: tsc/internal/project/checkerpool.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Compiling;
using TsSharp.Core;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Projects;

public sealed class CheckerPoolOptions
{
    /// <summary>
    /// MaxCheckers controls the total number of checker slots per project
    /// (1 dedicated diagnostics checker + N-1 query checkers). Minimum 2.
    /// Zero uses the default (4).
    /// </summary>
    public int MaxCheckers { get; init; }

    /// <summary>
    /// IdleTimeout controls how long an idle checker is kept
    /// before being disposed. Zero uses the default (30s).
    /// </summary>
    public TimeSpan IdleTimeout { get; init; }
}

/// <summary>
/// checkerPool manages three categories of type checkers for a project:
///
///   - Diagnostics (index 0): A single checker for LSP diagnostics, providing
///     consistent walk order. Idle-cleaned.
///   - Temporary (indices 1+): Ephemeral query checkers for LSP operations.
///     Idle-cleaned after a configurable timeout.
///   - API: A single checker for API operations, providing stable
///     instance identity for reference equality on type/symbol handles.
///     Never idle-cleaned.
/// </summary>
/// <remarks>
/// DIVERGENCE: whoever waits for a checker stops waiting when its request is canceled, with an exception. Go waits on: a
/// blocked goroutine is cheap, a blocked thread is not. Also, no lock is held while a checker is made (that binds nothing
/// here, but takes milliseconds): the slot is already reserved then.
///
/// DIVERGENCE: a thread that holds a checker and asks for one of the same kind gets the same one again. In Go it gets another,
/// so that as many requests at once as there are query checkers can wait for each other forever (the outgoing calls of the call
/// hierarchy do this). What the outer call does with its checker waits for the inner one, so they do not disturb each other.
/// </remarks>
internal sealed class ProjectCheckerPool : CheckerPool
{
    /// <summary>
    /// checkerHeldAnonymous is a sentinel stored in heldBy when a checker is held
    /// by a caller that has no request ID (e.g., context.Background()). This
    /// distinguishes "held without ID" from "not held" (empty string).
    /// </summary>
    private const string checkerHeldAnonymous = "<anonymous>";

    private const int diagIndex = 0;

    private readonly int maxCheckers;
    private readonly TimeSpan idleTimeout;
    private readonly Program program;
    private readonly Action<string>? log;
    private readonly Lock mu = new();

    /// <summary>
    /// discarded is set when the pool's program has been replaced. The pool
    /// remains fully functional but stops its idle-cleanup timer so that
    /// query checkers are not disposed until the pool is GC'd.
    /// </summary>
    private bool discarded;

    // checkers[0] is the diagnostics checker.
    // checkers[1:] are ephemeral query checkers.
    // All are idle-cleaned.
    private readonly Checker?[] checkers;

    /// <summary>heldBy[i] is the requestID holding checker i, checkerHeldAnonymous, or "" if not held.</summary>
    private readonly string[] heldBy;

    /// <summary>The thread that holds checker i, or 0.</summary>
    private readonly int[] holders;
    private readonly Dictionary<SourceFile, int> fileAssociations = []; // file → query checker index (1+)
    private readonly Dictionary<string, int> requestAssociations = []; // requestID → checker index

    /// <summary>When each checker was last released (<see cref="Environment.TickCount64"/>), or 0.</summary>
    private readonly long[] lastReleased;

    /// <summary>When it fires, idle checkers are disposed.</summary>
    private Timer? cleanupTimer;

    /// <summary>
    /// persistentChecker is the API checker. It is never idle-cleaned,
    /// providing stable instance identity for API clients.
    /// </summary>
    private Checker? persistentChecker;

    private readonly SemaphoreSlim diagSem = new(1);
    private readonly SemaphoreSlim querySem;
    private readonly SemaphoreSlim persistentSem = new(1);

    private Diagnostic[] globalDiagAccumulated = [];
    private bool globalDiagChanged;
    private readonly int[] globalDiagCheckerCount; // per-checker count of globals last seen

    public ProjectCheckerPool(CheckerPoolOptions? opts, Program program, Action<string>? log = null)
    {
        maxCheckers = opts is null || opts.MaxCheckers <= 0 ? 4 : Math.Max(2, opts.MaxCheckers); // at least 1 diagnostics + 1 query checker
        idleTimeout = opts is null || opts.IdleTimeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : opts.IdleTimeout;
        this.program = program;
        this.log = log;
        checkers = new Checker?[maxCheckers];
        heldBy = new string[maxCheckers];
        Array.Fill(heldBy, "");
        holders = new int[maxCheckers];
        lastReleased = new long[maxCheckers];
        globalDiagCheckerCount = new int[maxCheckers];
        querySem = new SemaphoreSlim(maxCheckers - 1);
    }

    /// <summary>holdTag returns the value to store in heldBy for the given request ID.</summary>
    private static string holdTag(string requestID) => requestID == "" ? checkerHeldAnonymous : requestID;

    public (Checker checker, Action done) GetChecker(Context ctx, SourceFile? file)
    {
        string requestID = CoreUtil.GetRequestID(ctx);

        // Request affinity is cleaned up via context.AfterFunc when the request
        // context is done. If the context can never be canceled (ctx.Done() == nil,
        // e.g. context.Background()), that cleanup would never run and
        // requestAssociations would grow unboundedly, so disable affinity entirely.
        if (!ctx.CancellationToken.CanBeCanceled) requestID = "";

        return CoreUtil.GetCheckerLifetime(ctx) switch
        {
            CheckerLifetime.Diagnostics => Acquire(ctx, requestID, diagSem, null, isDiag: true),
            CheckerLifetime.API => getPersistentChecker(ctx),
            _ => Acquire(ctx, requestID, querySem, file, isDiag: false),
        };
    }

    private static void Wait(Context ctx, SemaphoreSlim sem)
    {
        try
        {
            sem.Wait(ctx.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new ContextError("context canceled");
        }
    }

    /// <summary>
    /// Go: <c>tryReacquireForRequest</c>, <c>getDiagnosticsChecker</c> and <c>getQueryChecker</c>. Uses request affinity, then file
    /// affinity, then finds or creates a checker.
    ///
    /// Request affinity is only a preference for an idle checker, not permission to
    /// reuse a held checker: concurrent acquisitions can share the same request ID.
    /// </summary>
    private (Checker checker, Action done) Acquire(Context ctx, string requestID, SemaphoreSlim sem, SourceFile? file, bool isDiag)
    {
        int thread = Environment.CurrentManagedThreadId;
        int index;
        Checker? c;
        lock (mu)
        {
            index = Array.IndexOf(holders, thread, isDiag ? diagIndex : diagIndex + 1, isDiag ? 1 : maxCheckers - 1);
            if (index >= 0 && checkers[index] is { } held)
            {
                // The outer call gives it back.
                return held.WasCanceled() ? throw new ContextError("context canceled") : (held, static () => { });
            }
        }
        Wait(ctx, sem);
        lock (mu)
        {
            index = FindSlotLocked(requestID, file, isDiag);
            holders[index] = thread;
            c = checkers[index];
            heldBy[index] = holdTag(requestID);
            if (requestID != "" && requestAssociations.TryAdd(requestID, index)) registerRequestCleanup(ctx, requestID);
            if (file is not null) fileAssociations[file] = index;
        }
        if (c is null)
        {
            log?.Invoke(isDiag ? "checkerpool: Creating diagnostics checker" : $"checkerpool: Creating query checker {index}");
            try
            {
                (c, _) = CheckerUtil.NewChecker(program, null);
            }
            catch
            {
                lock (mu)
                {
                    heldBy[index] = "";
                    holders[index] = 0;
                }
                sem.Release();
                throw;
            }
            lock (mu) checkers[index] = c;
        }
        return (c, createRelease(requestID, index, c));
    }

    /// <summary>
    /// The semaphore guarantees that at least one slot is not held.
    /// Must be called with p.mu held.
    /// </summary>
    private int FindSlotLocked(string requestID, SourceFile? file, bool isDiag)
    {
        if (requestID != "" && requestAssociations.TryGetValue(requestID, out int index))
        {
            // Validate that the associated index matches the expected category.
            // Index 0 is for diagnostics; indices 1+ are for queries.
            if (isDiag != (index == diagIndex) || checkers[index] is null && heldBy[index] == "") requestAssociations.Remove(requestID);
            else if (heldBy[index] == "") return index;
        }
        if (isDiag) return diagIndex;

        // Try file affinity.
        if (file is not null && fileAssociations.TryGetValue(file, out index) && checkers[index] is not null && heldBy[index] == "") return index;

        // Prefer an existing idle checker.
        for (int i = 1; i < checkers.Length; i++)
        {
            if (checkers[i] is not null && heldBy[i] == "") return i;
        }
        // Create in the first empty slot.
        for (int i = 1; i < checkers.Length; i++)
        {
            if (checkers[i] is null && heldBy[i] == "") return i;
        }
        throw new InvalidOperationException("checkerpool: no available query slot despite holding semaphore token");
    }

    private (Checker checker, Action done) getPersistentChecker(Context ctx)
    {
        Wait(ctx, persistentSem);
        Checker c;
        try
        {
            c = persistentChecker ??= CheckerUtil.NewChecker(program, null).Item1;
        }
        catch
        {
            persistentSem.Release();
            throw;
        }
        int released = 0;
        return (c, () =>
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            // A canceled checker panics on reuse, so drop it; the next API
            // acquisition will create a fresh persistent checker.
            if (c.WasCanceled()) persistentChecker = null;
            persistentSem.Release();
        });
    }

    private Action createRelease(string requestID, int index, Checker c)
    {
        int released = 0;
        return () =>
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            lock (mu)
            {
                holders[index] = 0;
                if (c.WasCanceled())
                {
                    // Canceled checkers must be disposed.
                    log?.Invoke($"checkerpool: Checker {index} for request {holdTag(requestID)} was canceled, disposing");
                    disposeCheckerLocked(index, c);
                }
                else
                {
                    // Query checkers can produce incidental errors while serializing types.
                    if (index == diagIndex) mergeGlobalDiagnosticsFromCheckerLocked(index, c);
                    heldBy[index] = "";
                    lastReleased[index] = Math.Max(1, Environment.TickCount64);
                    // If discarded, skip scheduling cleanup — checkers stay alive
                    // until the pool is garbage collected so that API clients can
                    // continue resolving type/symbol handles.
                    if (!discarded) scheduleCleanupLocked();
                }
            }

            // Unlock before releasing the semaphore slot: a woken thread could immediately try to acquire p.mu.
            (index == diagIndex ? diagSem : querySem).Release();
        };
    }

    /// <summary>
    /// registerRequestCleanup uses context.AfterFunc to delete the request
    /// association when the request context is done. This prevents the map
    /// from growing unboundedly with completed request IDs.
    /// </summary>
    private void registerRequestCleanup(Context ctx, string requestID) => Context.AfterFunc(ctx, () =>
    {
        lock (mu) requestAssociations.Remove(requestID);
    });

    /// <summary>
    /// scheduleCleanupLocked resets (or starts) the cleanup timer so it fires at
    /// the earliest pending checker-expiration deadline among all currently idle,
    /// unheld checkers.
    /// Must be called with p.mu held. Must NOT be called on discarded pools.
    /// </summary>
    private void scheduleCleanupLocked()
    {
        long earliest = long.MaxValue;
        for (int i = 0; i < checkers.Length; i++)
        {
            if (checkers[i] is not null && heldBy[i] == "" && lastReleased[i] != 0) earliest = Math.Min(earliest, lastReleased[i]);
        }
        if (earliest == long.MaxValue)
        {
            // No idle checkers remain — stop the timer if it exists.
            cleanupTimer?.Dispose();
            cleanupTimer = null;
            return;
        }
        long delay = Math.Max(1, earliest + (long)idleTimeout.TotalMilliseconds - Environment.TickCount64);
        cleanupTimer ??= new Timer(static pool => ((ProjectCheckerPool)pool!).cleanupIdleCheckers(), this, Timeout.Infinite, Timeout.Infinite);
        cleanupTimer.Change(delay, Timeout.Infinite);
    }

    /// <summary>
    /// cleanupIdleCheckers disposes checkers that have been idle for longer than
    /// the idle timeout. The API checker is separate and never idle-cleaned.
    /// </summary>
    private void cleanupIdleCheckers()
    {
        lock (mu)
        {
            // The timer callback may already have been in flight when Discard() stopped the timer.
            if (discarded) return;
            long now = Environment.TickCount64;
            for (int i = 0; i < checkers.Length; i++)
            {
                if (checkers[i] is not { } c || heldBy[i] != "" || lastReleased[i] == 0) continue;
                long idle = now - lastReleased[i];
                if (idle < (long)idleTimeout.TotalMilliseconds) continue;
                log?.Invoke($"checkerpool: Disposing idle checker {i} (idle {idle}ms)");
                disposeCheckerLocked(i, c);
            }
            // Reschedule for any remaining idle-but-not-yet-expired checkers.
            scheduleCleanupLocked();
        }
    }

    /// <summary>
    /// disposeCheckerLocked removes a checker from the pool and clears all associations
    /// (file and request) that reference it. Must be called with p.mu held.
    /// </summary>
    private void disposeCheckerLocked(int index, Checker c)
    {
        Debug.Assert(ReferenceEquals(checkers[index], c));
        checkers[index] = null;
        heldBy[index] = "";
        globalDiagCheckerCount[index] = 0;
        lastReleased[index] = 0;
        // (An entry can be removed during the enumeration.)
        foreach ((SourceFile file, int i) in fileAssociations)
        {
            if (i == index) fileAssociations.Remove(file);
        }
        foreach ((string request, int i) in requestAssociations)
        {
            if (i == index) requestAssociations.Remove(request);
        }
    }

    /// <summary>
    /// mergeGlobalDiagnosticsFromCheckerLocked checks if the given checker has produced new global
    /// diagnostics since the last time we looked, and if so merges them into the accumulated set.
    /// Must be called with p.mu held.
    /// </summary>
    private void mergeGlobalDiagnosticsFromCheckerLocked(int index, Checker c)
    {
        Diagnostic[]? globals = c.GetGlobalDiagnostics();
        int count = globals?.Length ?? 0;
        if (count == globalDiagCheckerCount[index]) return;
        globalDiagCheckerCount[index] = count;
        int before = globalDiagAccumulated.Length;
        globalDiagAccumulated = CompilerUtil.SortAndDeduplicateDiagnostics([.. globalDiagAccumulated, .. globals!]);
        if (globalDiagAccumulated.Length != before) globalDiagChanged = true;
    }

    /// <summary>
    /// GetGlobalDiagnostics returns the global diagnostics accumulated from the dedicated
    /// diagnostics checker across its instances during this pool's lifetime.
    /// </summary>
    public Diagnostic[] GetGlobalDiagnostics()
    {
        lock (mu) return [.. globalDiagAccumulated];
    }

    /// <summary>
    /// TakeNewGlobalDiagnostics reports whether new global diagnostics have been
    /// accumulated since the last call, and resets the flag.
    /// </summary>
    public bool TakeNewGlobalDiagnostics()
    {
        lock (mu)
        {
            bool changed = globalDiagChanged;
            globalDiagChanged = false;
            return changed;
        }
    }

    /// <summary>
    /// Discard signals that this pool's program has been replaced. The pool
    /// remains functional but stops its idle-cleanup timer so that checkers
    /// are not disposed until the pool is GC'd. The API checker is unaffected
    /// since it is never idle-cleaned.
    /// </summary>
    public void Discard()
    {
        lock (mu)
        {
            if (discarded) return;
            log?.Invoke("checkerpool: Discarding pool, stopping idle cleanup");
            discarded = true;
            cleanupTimer?.Dispose();
            cleanupTimer = null;
        }
    }
}

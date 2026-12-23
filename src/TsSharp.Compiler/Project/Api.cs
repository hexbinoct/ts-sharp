// Ported from TypeScript v7.1.2: tsc/internal/project/api.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;

namespace TsSharp.Projects;

public sealed partial class Session
{
    /// <summary>
    /// APIUpdate creates a new snapshot incorporating the given file changes and the
    /// supplied API open/close request. The apiRequest may open or close projects and
    /// files; opens are tracked in the snapshot (ref-counted) so they persist across
    /// future updates, and closes release a previously taken ref. Programs are updated
    /// only when explicitly requested by an open or ensure operation.
    /// On success, returns a ref'd snapshot which the caller must Deref when done.
    /// On failure, releases the rejected snapshot and returns null and the error.
    /// A snapshot with an API error is never adopted as canonical session state;
    /// host changes flushed alongside it are adopted separately.
    /// </summary>
    public (Snapshot? snapshot, Exception? err) APIUpdate(Context ctx, FileChangeSummary apiFileChanges, APISnapshotRequest? apiRequest)
    {
        lock (snapshotUpdateMu)
        {
            cancelScheduledSnapshotUpdate();
            // DIVERGENCE: Go drops new preferences that are pending here.
            PendingChanges pending = flushChanges();
            FileChangeSummary fileChanges = pending.FileChanges.Clone();
            fileChanges.Merge(apiFileChanges);
            Snapshot newSnapshot = updateSnapshot(ctx, pending.Overlays, new SnapshotChange
            {
                ApiRequest = apiRequest,
                FS = apiRequest?.FileSystem,
                FileSystemOverride = apiRequest?.FileSystem is not null,
                ReplaceFileSystem = apiRequest is { ReplaceFileSystem: true },
                FileChanges = fileChanges,
                AtaChanges = pending.AtaChanges,
                NewConfig = pending.NewConfig,
            });
            if (newSnapshot.apiError is not { } apiError)
            {
                newSnapshot.Ref();
                return (newSnapshot, null);
            }
            newSnapshot.Deref();
            if (!pending.IsEmpty)
            {
                // The API request is rejected as a unit, but host changes were already
                // flushed and must still advance the canonical session snapshot.
                updateSnapshot(ctx, pending.Overlays, new SnapshotChange { FileChanges = pending.FileChanges, AtaChanges = pending.AtaChanges, NewConfig = pending.NewConfig });
            }
            return (null, apiError);
        }
    }

    /// <summary>
    /// TryAdoptSnapshotInBackground retains a derived snapshot and attempts to adopt it
    /// as the session's current snapshot without blocking the caller.
    /// </summary>
    public void TryAdoptSnapshotInBackground(Snapshot baseSnapshot, Snapshot newSnapshot)
    {
        RetainSnapshot(newSnapshot);
        tryAdoptSnapshotChangeInBackground(baseSnapshot, newSnapshot);
    }
}

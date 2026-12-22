// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/referencemap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.TsPath;

namespace TsSharp.Execute.Incremental;

/// <summary>Go: <c>incremental.referenceMap</c>.</summary>
internal sealed class referenceMap
{
    private readonly SyncMap<PathKey, Set<PathKey>> references = new();
    private Dictionary<PathKey, Set<PathKey>> referencedBy;
    private bool _referenceByDone;
    private readonly Lock _referenceByLock = new();

    internal void storeReferences(PathKey path, Set<PathKey> refs) => references.Store(path, refs);

    internal (Set<PathKey> refs, bool ok) getReferences(PathKey path) => references.Load(path);

    internal List<PathKey> getPathsWithReferences() => [.. references.Keys()];

    internal IEnumerable<PathKey> getReferencedBy(PathKey path)
    {
        if (!Volatile.Read(ref _referenceByDone))
        {
            lock (_referenceByLock)
            {
                if (!_referenceByDone)
                {
                    var map = new Dictionary<PathKey, Set<PathKey>>();
                    references.Range((key, value) =>
                    {
                        foreach (var @ref in value.Keys() ?? [])
                        {
                            if (!map.TryGetValue(@ref, out var set))
                            {
                                set = new Set<PathKey>();
                                map[@ref] = set;
                            }
                            set.Add(key);
                        }
                        return true;
                    });
                    referencedBy = map;
                    Volatile.Write(ref _referenceByDone, true);
                }
            }
        }
        if (referencedBy.TryGetValue(path, out var refs))
        {
            return refs.Keys() ?? [];
        }
        return [];
    }
}

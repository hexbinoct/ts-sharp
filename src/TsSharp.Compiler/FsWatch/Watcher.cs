// Ported from TypeScript v7.1.2: tsc/internal/fswatch/watcher.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;

namespace TsSharp.FsWatch;

public static partial class FsWatchUtil
{
    /// <summary>Default returns the recommended watcher for the current OS.</summary>
    public static Watcher Default() => throw new NotImplementedException("port: fswatch/watcher.go:Default");
}

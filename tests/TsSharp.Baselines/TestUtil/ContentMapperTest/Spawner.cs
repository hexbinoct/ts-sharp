// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/spawner.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Ipc;

namespace TsSharp.TestUtil.ContentMapperTest;

public static partial class ContentMapperTestUtil
{
    /// <summary>Serve drives the transforming mapper over the connection until it closes or ctx is cancelled.</summary>
    public static Exception Serve(Context ctx, IGoReadWriteCloser rwc) =>
        IpcUtil.NewAsyncConn(rwc, new staticProjectHandler(new TransformingHandler())).Run(ctx);

    /// <summary>NewSpawner returns an in-process spawner for the test mapper implementations.</summary>
    public static Spawner NewSpawner() => new inProcessSpawner(null);

    /// <summary>NewSpawnerWithProjectLifecycle returns an in-process spawner that records project protocol calls.</summary>
    public static Spawner NewSpawnerWithProjectLifecycle(ProjectLifecycle lifecycle) => new inProcessSpawner(lifecycle);

    /// <summary>Go: <c>spawner</c>.</summary>
    private sealed class inProcessSpawner(ProjectLifecycle lifecycle) : Spawner
    {
        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr)
        {
            var (handler, err) = handlerForMapper(command, lifecycle);
            if (err != null)
            {
                return (null, err);
            }
            if (command[0] != DynamicVerbatimMapper)
            {
                handler = new staticProjectHandler(handler);
            }
            var (client, server) = GoNet.Pipe();
            Handler h = handler;
            GoRoutine.Go(() => _ = IpcUtil.NewAsyncConn(server, h).Run(Context.Background));
            return (client, null);
        }
    }
}

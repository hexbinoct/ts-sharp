// Ported from TypeScript v7.1.2: tsc/internal/ipc/conn_sync.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go's sync.Mutex + sync.Cond pair (mu, turn) is a Monitor on `mu`: Monitor.Wait / PulseAll are the condition
// variable. Every Lock/Unlock pair below runs on one thread, as Monitor requires.
using System;
using System.Threading;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.JsonRpc;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Ipc;

/// <summary>
/// SyncConn manages bidirectional communication with synchronous request handling. Requests are handled one at a time
/// inline, and outgoing calls are serialized.
/// </summary>
public sealed class SyncConn : Conn
{
    private readonly IGoReadWriteCloser? rwc;
    private readonly Protocol protocol;
    private readonly Handler handler;

    // timing, when non-null, accumulates the wall-clock time spent handling each request. Clients retrieve the
    // collected data via a getServerTiming request.
    private timingCollector? timing;

    // mu serializes all protocol operations (reads and writes). This ensures that concurrent calls from handler
    // goroutines (e.g., project code spawning goroutines that invoke filesystem callbacks) don't corrupt the stream.
    private readonly object mu = new();

    private int calls;
    private bool reading;

    internal SyncConn(IGoReadWriteCloser? rwc, Protocol protocol, Handler handler)
    {
        this.rwc = rwc;
        this.protocol = protocol;
        this.handler = handler;
    }

    /// <summary>
    /// SetCollectTiming enables or disables per-request server processing-time measurement. When enabled, the
    /// connection accumulates timing that clients can retrieve via a getServerTiming request.
    /// </summary>
    public void SetCollectTiming(bool enabled)
    {
        timing = enabled ? IpcUtil.newTimingCollector() : null;
    }

    /// <summary>Run starts processing messages on the connection. It blocks until the context is cancelled or an error occurs.</summary>
    public Exception? Run(Context ctx)
    {
        while (true)
        {
            if (ctx.Err() is { } ctxErr)
            {
                return ctxErr;
            }

            Message? msg;
            Exception? err;
            lock (mu)
            {
                (msg, err) = protocol.ReadMessage();
            }

            if (err is not null)
            {
                if (GoErrors.Is(err, GoIo.EOF))
                {
                    return null;
                }
                return err;
            }

            if (msg!.IsRequest())
            {
                Exception? requestErr = handleRequest(ctx, msg, 0);
                if (requestErr is not null)
                {
                    return requestErr;
                }
            }
            else if (msg.IsNotification())
            {
                handleNotification(ctx, msg);
            }
            else
            {
                // Responses are not expected in the main loop - they are read inline by Call().
                return GoErrors.New("ipc: unexpected response message in sync connection");
            }
        }
    }

    private void lockTurn(int depth)
    {
        Monitor.Enter(mu);
        while (calls != depth)
        {
            Monitor.Wait(mu);
        }
        reading = depth > 0;
    }

    /// <summary>handleRequest processes an incoming request.</summary>
    private Exception? handleRequest(Context ctx, Message msg, int depth)
    {
        // Intercept the meta-requests for collected server timing before dispatching
        // to the handler, so they are answered directly and not themselves recorded.
        switch (msg.Method)
        {
            case IpcUtil.MethodGetServerTiming:
            {
                lockTurn(depth);
                Exception? writeErr;
                try
                {
                    writeErr = protocol.WriteResponse(msg.ID, IpcUtil.serverTimingSnapshot(timing));
                }
                finally
                {
                    Monitor.Exit(mu);
                }
                if (writeErr is not null)
                {
                    return GoErrors.Errorf("ipc: failed to write server timing response: " + writeErr.Message, writeErr);
                }
                return null;
            }
            case IpcUtil.MethodResetServerTiming:
            {
                timing?.reset();
                lockTurn(depth);
                Exception? writeErr;
                try
                {
                    writeErr = protocol.WriteResponse(msg.ID, null);
                }
                finally
                {
                    Monitor.Exit(mu);
                }
                if (writeErr is not null)
                {
                    return GoErrors.Errorf("ipc: failed to write reset server timing response: " + writeErr.Message, writeErr);
                }
                return null;
            }
        }

        long start = 0;
        if (timing is not null)
        {
            start = IpcUtil.Now();
        }

        // Recover from panics and convert to error response with stack trace
        try
        {
            var (result, err) = handler.HandleRequest(ctx, msg.Method, msg.Params);

            timing?.record(msg.Method, IpcUtil.Since(start));

            lockTurn(depth);
            Exception? writeErr;
            try
            {
                if (err is not null)
                {
                    writeErr = protocol.WriteError(msg.ID, new ResponseError
                    {
                        Code = JsonRpcUtil.CodeInternalError,
                        Message = err.Message,
                    });
                }
                else
                {
                    writeErr = protocol.WriteResponse(msg.ID, result);
                }
            }
            finally
            {
                Monitor.Exit(mu);
            }

            if (writeErr is not null)
            {
                return GoErrors.Errorf("ipc: failed to write response: " + writeErr.Message, writeErr);
            }
            return null;
        }
        catch (Exception r)
        {
            string stack = Environment.StackTrace;
            Exception err = GoErrors.Errorf("panic: " + r.Message + "\n" + stack);

            lockTurn(depth);
            Exception? writeErr;
            try
            {
                writeErr = protocol.WriteError(msg.ID, new ResponseError
                {
                    Code = JsonRpcUtil.CodeInternalError,
                    Message = err.Message,
                });
            }
            finally
            {
                Monitor.Exit(mu);
            }

            if (writeErr is not null)
            {
                return GoErrors.Errorf("ipc: failed to write panic error response: " + writeErr.Message + " (original panic: " + r.Message + ")", writeErr);
            }
            return null;
        }
    }

    /// <summary>handleNotification processes an incoming notification.</summary>
    private void handleNotification(Context ctx, Message msg)
    {
        _ = handler.HandleNotification(ctx, msg.Method, msg.Params);
    }

    /// <summary>Call sends a request to the client and waits for a response. Safe to call from multiple threads - calls are serialized.</summary>
    public (JsonValue result, Exception? err) Call(Context ctx, string method, object? @params)
    {
        // Serialize all Call operations. This is critical because:
        // 1. The msgpack protocol uses method names as response IDs
        // 2. The handler code (project internals) may spawn goroutines that call
        //    filesystem callbacks concurrently
        // 3. We need to ensure write/read pairs are atomic
        Monitor.Enter(mu);
        try
        {
            while (reading)
            {
                Monitor.Wait(mu);
            }
            calls++;
            reading = true;
            int depth = calls;
            try
            {
                ID id = JsonRpcUtil.NewIDString(method);

                Exception? err = protocol.WriteRequest(id, method, @params);
                if (err is not null)
                {
                    return (default, err);
                }

                if (ctx.Err() is { } ctxErr)
                {
                    return (default, ctxErr);
                }

                while (true)
                {
                    // Read the response inline.
                    var (msg, readErr) = protocol.ReadMessage();
                    if (readErr is not null)
                    {
                        return (default, readErr);
                    }

                    if (msg!.IsResponse() && msg.ID is not null && msg.ID.String() == method)
                    {
                        if (msg.Error is not null)
                        {
                            return (default, GoErrors.Errorf("ipc: remote error [" + msg.Error.Code.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]: " + msg.Error.Message));
                        }
                        return (msg.Result, null);
                    }
                    if (msg.IsRequest())
                    {
                        // A synchronous client callback may make a nested API request. Release
                        // the protocol lock while handling it so nested callbacks can proceed.
                        reading = false;
                        Monitor.PulseAll(mu);
                        Monitor.Exit(mu);
                        Exception? requestErr;
                        try
                        {
                            requestErr = handleRequest(ctx, msg, depth);
                        }
                        finally
                        {
                            Monitor.Enter(mu);
                        }
                        if (requestErr is not null)
                        {
                            return (default, requestErr);
                        }
                        continue;
                    }
                    if (msg.IsNotification())
                    {
                        reading = false;
                        Monitor.PulseAll(mu);
                        Monitor.Exit(mu);
                        try
                        {
                            handleNotification(ctx, msg);
                        }
                        finally
                        {
                            lockTurn(depth);
                        }
                        continue;
                    }
                    return (default, GoErrors.Errorf("ipc: unexpected message while waiting for " + Semver.SemverUtil.GoQuote(method) + " response"));
                }
            }
            finally
            {
                calls--;
                reading = false;
                Monitor.PulseAll(mu);
            }
        }
        finally
        {
            Monitor.Exit(mu);
        }
    }

    /// <summary>Notify sends a notification to the client (no response expected).</summary>
    public Exception? Notify(Context ctx, string method, object? @params)
    {
        lock (mu)
        {
            return protocol.WriteNotification(method, @params);
        }
    }

    internal IGoReadWriteCloser? Rwc => rwc;
}

public static partial class IpcUtil
{
    /// <summary>NewSyncConn creates a new sync connection with the given transport and handler.</summary>
    public static SyncConn NewSyncConn(IGoReadWriteCloser? rwc, Protocol protocol, Handler handler) => new(rwc, protocol, handler);
}

// Ported from TypeScript v7.1.2: tsc/internal/api/server.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Threading;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.JsonRpc;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.OsVfs;
using ID = TsSharp.JsonRpc.ID;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Api;

/// <summary>Configures the STDIO-based API server.</summary>
public sealed class StdioServerOptions
{
    public IGoReadCloser? In { get; init; }
    public IGoWriteCloser? Out { get; init; }
    public required RootedDirectoryPath Cwd { get; init; }
    public RootedDirectoryPath DefaultLibraryPath { get; init; }

    /// <summary>
    /// If set, the named pipe path on Windows. On Unix, it must not exist and is created as a private directory containing
    /// "socket".
    /// </summary>
    public string PipePath { get; init; } = "";

    /// <summary>Which filesystem operations should be delegated to the client (e.g., "readFile", "fileExists").</summary>
    public string[] Callbacks { get; init; } = [];

    /// <summary>Overrides the base filesystem's case sensitivity.</summary>
    public bool? UseCaseSensitiveFileNames { get; init; }

    /// <summary>
    /// JSON-RPC, and requests are handled at the same time. When false (default), MessagePack and one request after the
    /// other.
    /// </summary>
    public bool Async { get; init; }

    /// <summary>
    /// Adds up each request's processing time, which the client asks for with getServerTiming and resetServerTiming.
    /// Response messages are left unchanged.
    /// </summary>
    public bool CollectTiming { get; init; }

    /// <summary>Allows configured content mappers to execute.</summary>
    public bool RunExternalCode { get; init; }
    public Spawner? ContentMapperSpawner { get; init; }

    /// <summary>Replaces the operating system's file system, which callbacks fall back to.</summary>
    public IFS? FS { get; init; }

    /// <summary>If set, carries synchronous protocol messages directly instead of In, Out, or PipePath.</summary>
    public TupleTransport? Tuples { get; init; }

    /// <summary>See <see cref="SessionInit.ReleaseMemory"/>.</summary>
    public Action? ReleaseMemory { get; init; }
}

/// <summary>Runs an API session over STDIO, a pipe or a transport of the host: what <c>--api</c> does.</summary>
public sealed class StdioServer
{
    private readonly StdioServerOptions options;

    public StdioServer(StdioServerOptions options)
    {
        if (options.Cwd.IsEmpty)
        {
            throw new InvalidOperationException("StdioServerOptions.Cwd is required");
        }
        this.options = options;
    }

    /// <summary>Starts the server and blocks until the connection closes or <paramref name="ctx"/> is cancelled.</summary>
    public Exception? Run(Context ctx)
    {
        (ctx, Action cancel) = Context.WithCancel(ctx);
        Transport? transport = null;
        IGoReadWriteCloser? rwc = null;
        try
        {
            if (options.Tuples is not null)
            {
                if (options.Async)
                {
                    throw new InvalidOperationException("StdioServerOptions.Tuples requires the synchronous protocol");
                }
            }
            else
            {
                if (options.PipePath != "")
                {
                    (transport, Exception? err) = IpcUtil.NewPipeTransport(options.PipePath);
                    if (err is not null)
                    {
                        return GoErrors.Errorf("failed to create pipe transport: " + err.Message, err);
                    }
                }
                else
                {
                    transport = IpcUtil.NewStdioTransport(options.In!, options.Out!);
                }
                Func<bool> stopAccept = Context.AfterFunc(ctx, () => transport!.Close());
                (rwc, Exception? acceptErr) = transport!.Accept();
                stopAccept();
                if (acceptErr is not null)
                {
                    return ServerRunError(ctx, GoErrors.Errorf("failed to accept connection: " + acceptErr.Message, acceptErr));
                }
            }
            return Serve(ctx, rwc);
        }
        finally
        {
            cancel();
            rwc?.Close();
            transport?.Close();
        }
    }

    private Exception? Serve(Context ctx, IGoReadWriteCloser? rwc)
    {
        IFS fs = BundledUtil.WrapFS(options.FS ?? OsVfsUtil.FS());
        CallbackFS? callbackFS = null;
        if (options.Callbacks.Length > 0 || options.UseCaseSensitiveFileNames is not null)
        {
            fs = callbackFS = new CallbackFS(fs, options.Callbacks, options.UseCaseSensitiveFileNames);
        }

        Session session = Session.NewStandaloneSession(
            new SessionInit
            {
                BackgroundCtx = ctx,
                FS = fs,
                Options = new Projects.SessionOptions
                {
                    CurrentDirectory = options.Cwd,
                    DefaultLibraryPath = options.DefaultLibraryPath,
                    PositionEncoding = PositionEncodingKind.UTF16, // UTF16: Go has UTF-8 here, which is what its texts are
                    RunExternalCode = options.RunExternalCode,
                },
                Spawner = options.ContentMapperSpawner,
                ReleaseMemory = options.ReleaseMemory,
            },
            new SessionOptions { UseBinaryResponses = !options.Async });

        // A read of the standard input goes on even when that is closed. Go has a goroutine for the reads. Here, the
        // asynchronous connection has a thread for them; the synchronous one, where a message must not wait for another
        // thread to wake up, is left behind with its read if it has to end in one.
        var threads = new RequestThreads(TimeSpan.FromSeconds(5));
        Conn conn;
        AbandonableProtocol? abandonable = null;
        if (options.Async)
        {
            var protocol = new CancellableProtocol(ctx, IpcUtil.NewJSONRPCProtocol(rwc!));
            AsyncConn asyncConn = IpcUtil.NewAsyncConnWithProtocol(rwc, protocol, session, threads.Run);
            asyncConn.SetCollectTiming(options.CollectTiming);
            conn = asyncConn;
        }
        else
        {
            abandonable = new AbandonableProtocol(ctx, options.Tuples is not null ? new TupleProtocol(options.Tuples) : TupleProtocol.MessagePack(rwc!), session);
            SyncConn syncConn = IpcUtil.NewSyncConn(rwc, abandonable, abandonable);
            syncConn.SetCollectTiming(options.CollectTiming);
            conn = syncConn;
        }
        callbackFS?.SetConnection(ctx, conn);
        session.SetConnection(conn);

        Func<bool> stopConnection = Context.AfterFunc(ctx, () => rwc?.Close());
        bool isLeftInRequest = false;
        try
        {
            Exception? err;
            if (abandonable is null)
            {
                err = conn.Run(ctx);
            }
            else
            {
                (err, isLeftInRequest) = abandonable.Run(conn, threads);
            }
            return ServerRunError(ctx, err);
        }
        finally
        {
            stopConnection();
            if (!isLeftInRequest)
            {
                session.Close();
            }
            threads.Close();
        }
    }

    internal static Exception? ServerRunError(Context ctx, Exception? err) => ctx.Err() is not null ? null : err;
}

/// <summary>Reads on a thread of its own, so that a cancellation ends <see cref="ReadMessage"/> even if nothing ends the read.</summary>
internal sealed class CancellableProtocol : Protocol
{
    private readonly Context ctx;
    private readonly Protocol protocol;
    // Reads are demand-driven because synchronous callbacks also read responses.
    private readonly SemaphoreSlim requests = new(0);
    private readonly SemaphoreSlim results = new(0);
    private (Message? msg, Exception? err) result;

    public CancellableProtocol(Context ctx, Protocol protocol)
    {
        this.ctx = ctx;
        this.protocol = protocol;
        new Thread(ReadLoop) { IsBackground = true, Name = "read" }.Start();
    }

    private void ReadLoop()
    {
        try
        {
            while (true)
            {
                requests.Wait(ctx.CancellationToken);
                try
                {
                    result = protocol.ReadMessage();
                }
                catch (Exception e)
                {
                    result = (null, e);
                }
                results.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public (Message? msg, Exception? err) ReadMessage()
    {
        if (ctx.Err() is not { } err)
        {
            requests.Release();
            try
            {
                results.Wait(ctx.CancellationToken);
                return result;
            }
            catch (OperationCanceledException)
            {
                err = ctx.Err()!;
            }
        }
        return (null, err);
    }

    public Exception? WriteRequest(ID? id, string method, object? @params) => protocol.WriteRequest(id, method, @params);

    public Exception? WriteNotification(string method, object? @params) => protocol.WriteNotification(method, @params);

    public Exception? WriteResponse(ID? id, object? result) => protocol.WriteResponse(id, result);

    public Exception? WriteError(ID? id, ResponseError? err) => protocol.WriteError(id, err);
}

/// <summary>
/// Reads on the thread of the connection, which <see cref="Run"/> leaves behind if a cancellation finds it in a read. The
/// handler of the requests is here, too, to know whether there is one.
/// </summary>
internal sealed class AbandonableProtocol(Context ctx, Protocol protocol, Handler handler) : Protocol, Handler
{
    private readonly object gate = new();
    private bool isReading;
    private bool isDone;
    private int requests;
    private Exception? result;

    /// <returns>The error of the connection, and whether it was left while a request waited for the client.</returns>
    public (Exception? err, bool isLeftInRequest) Run(Conn conn, RequestThreads threads)
    {
        threads.Run(() =>
        {
            Exception? err;
            try
            {
                err = conn.Run(ctx);
            }
            catch (Exception e)
            {
                err = e;
            }
            lock (gate)
            {
                result = err;
                isDone = true;
                Monitor.PulseAll(gate);
            }
        });
        Func<bool> stop = Context.AfterFunc(ctx, () =>
        {
            lock (gate) Monitor.PulseAll(gate);
        });
        lock (gate)
        {
            while (!isDone && !(isReading && ctx.Err() is not null))
            {
                Monitor.Wait(gate);
            }
            stop();
            return isDone ? (result, false) : (ctx.Err(), requests != 0);
        }
    }

    public (Message? msg, Exception? err) ReadMessage()
    {
        lock (gate)
        {
            if (ctx.Err() is { } err)
            {
                return (null, err);
            }
            isReading = true;
        }
        (Message? msg, Exception? err) read = protocol.ReadMessage();
        lock (gate)
        {
            isReading = false;
            return ctx.Err() is { } err ? (null, err) : read;
        }
    }

    public (object? result, Exception? err) HandleRequest(Context ctx, string method, Json.JsonValue @params)
    {
        Interlocked.Increment(ref requests);
        try
        {
            return handler.HandleRequest(ctx, method, @params);
        }
        finally
        {
            Interlocked.Decrement(ref requests);
        }
    }

    public Exception? HandleNotification(Context ctx, string method, Json.JsonValue @params) => handler.HandleNotification(ctx, method, @params);

    public Exception? WriteRequest(ID? id, string method, object? @params) => protocol.WriteRequest(id, method, @params);

    public Exception? WriteNotification(string method, object? @params) => protocol.WriteNotification(method, @params);

    public Exception? WriteResponse(ID? id, object? result) => protocol.WriteResponse(id, result);

    public Exception? WriteError(ID? id, ResponseError? err) => protocol.WriteError(id, err);
}

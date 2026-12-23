// Ported from TypeScript v7.1.2: tsc/internal/ipc/conn_async.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Goroutines are background threads (GoWaitGroup.Go); a pending call's buffered response channel is a
// TaskCompletionSource whose null result means "closed without a value".
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.JsonRpc;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Ipc;

/// <summary>
/// AsyncConn manages bidirectional JSON-RPC communication with async request handling. Each incoming request is
/// handled in its own goroutine, allowing concurrent processing. This is the standard implementation for LSP-style
/// JSON-RPC protocols.
/// </summary>
public sealed class AsyncConn : Conn
{
    private readonly IGoReadWriteCloser? rwc;
    private readonly Protocol protocol;
    private readonly Handler handler;
    private readonly Action<Action>? dispatch;

    // timing, when non-null, accumulates the wall-clock time spent handling each request. Clients retrieve the
    // collected data via a getServerTiming request.
    private timingCollector? timing;

    // For server→client requests
    private long seq;
    private readonly Dictionary<ID, responseChannel> pending = new();
    private readonly Lock pendingMu = new();
    private Exception? terminal;
    private bool hasCause;
    private readonly Lock writeMu = new();
    private readonly GoWaitGroup handlers = new();

    /// <summary>Go: <c>chan *Message</c> with a buffer of one, sent to and closed once.</summary>
    private sealed class responseChannel
    {
        public readonly TaskCompletionSource<Message?> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Send(Message msg) => Tcs.TrySetResult(msg);

        public void Close() => Tcs.TrySetResult(null);
    }

    internal AsyncConn(IGoReadWriteCloser? rwc, Protocol protocol, Handler handler, Action<Action>? dispatch)
    {
        this.dispatch = dispatch;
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
        var (handlerCtx, cancelHandlers) = Context.WithCancel(ctx);
        // Go: requestErrors := make(chan error, 1) — at most one request error is ever recorded.
        Exception? requestError = null;
        Exception? err;
        try
        {
            err = readLoop(ctx, handlerCtx, requestErr => requestError = requestErr);
        }
        catch
        {
            closePendingCalls(null);
            cancelHandlers();
            handlers.Wait();
            throw;
        }
        closePendingCalls(err);
        cancelHandlers();
        handlers.Wait();
        if (requestError is not null)
        {
            // Go: select { case requestErr := <-requestErrors: err = errors.Join(err, requestErr) }
            err = GoErrors.Join(err, requestError);
        }
        return err;
    }

    private Exception? readLoop(Context ctx, Context handlerCtx, Action<Exception> recordRequestErrorValue)
    {
        while (true)
        {
            if (ctx.Err() is { } ctxErr)
            {
                return ctxErr;
            }

            var (msg, err) = protocol.ReadMessage();
            if (err is not null)
            {
                if (GoErrors.Is(err, GoIo.EOF))
                {
                    return null;
                }
                return err;
            }

            if (msg!.IsResponse())
            {
                handleResponse(msg);
            }
            else if (msg.IsRequest())
            {
                Start(() =>
                {
                    Exception? requestErr = handleRequest(handlerCtx, msg);
                    if (requestErr is not null)
                    {
                        if (recordRequestError(requestErr, recordRequestErrorValue))
                        {
                            _ = rwc?.Close();
                        }
                    }
                });
            }
            else if (msg.IsNotification())
            {
                Start(() => handleNotification(handlerCtx, msg));
            }
        }
    }

    private void Start(Action work)
    {
        if (dispatch is null)
        {
            handlers.Go(work);
            return;
        }
        handlers.Add(1);
        dispatch(() =>
        {
            try
            {
                work();
            }
            finally
            {
                handlers.Done();
            }
        });
    }

    /// <summary>closePendingCalls records that the read loop has exited and unblocks requests waiting for a response.</summary>
    private void closePendingCalls(Exception? runErr)
    {
        lock (pendingMu)
        {
            recordTerminalErrorLocked(runErr);
            closePendingCallsLocked();
        }
    }

    private bool recordRequestError(Exception requestErr, Action<Exception> requestErrors)
    {
        lock (pendingMu)
        {
            if (!recordTerminalErrorLocked(requestErr))
            {
                return false;
            }
            requestErrors(requestErr);
            closePendingCallsLocked();
            return true;
        }
    }

    private bool recordTerminalErrorLocked(Exception? terminalErr)
    {
        if (terminal is null)
        {
            terminal = IpcUtil.ErrConnClosed;
            if (terminalErr is not null)
            {
                terminal = GoErrors.Join(terminal, terminalErr);
                hasCause = true;
                return true;
            }
        }
        else if (!hasCause && terminalErr is not null)
        {
            terminal = GoErrors.Join(terminal, terminalErr);
            hasCause = true;
            return true;
        }
        return false;
    }

    private void closePendingCallsLocked()
    {
        foreach (responseChannel ch in pending.Values)
        {
            ch.Close();
        }
        pending.Clear();
    }

    /// <summary>handleResponse matches a response to a pending request.</summary>
    private void handleResponse(Message msg)
    {
        responseChannel? ch;
        bool ok;
        lock (pendingMu)
        {
            ok = pending.Remove(msg.ID!, out ch);
        }

        if (ok)
        {
            ch!.Send(msg);
            ch.Close();
        }
    }

    /// <summary>handleRequest processes an incoming request.</summary>
    private Exception? handleRequest(Context ctx, Message msg)
    {
        // Intercept the meta-requests for collected server timing before dispatching
        // to the handler, so they are answered directly and not themselves recorded.
        switch (msg.Method)
        {
            case IpcUtil.MethodGetServerTiming:
            {
                Exception? writeErr;
                lock (writeMu)
                {
                    writeErr = protocol.WriteResponse(msg.ID, IpcUtil.serverTimingSnapshot(timing));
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
                Exception? writeErr;
                lock (writeMu)
                {
                    writeErr = protocol.WriteResponse(msg.ID, null);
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

            Exception? writeErr;
            lock (writeMu)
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

            Exception? writeErr;
            lock (writeMu)
            {
                writeErr = protocol.WriteError(msg.ID, new ResponseError
                {
                    Code = JsonRpcUtil.CodeInternalError,
                    Message = err.Message,
                });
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

    /// <summary>Call sends a request to the client and waits for a response.</summary>
    public (JsonValue result, Exception? err) Call(Context ctx, string method, object? @params)
    {
        // Create unique request ID
        ID id = JsonRpcUtil.NewIDString("api" + Interlocked.Increment(ref seq).ToString(CultureInfo.InvariantCulture));

        // Register response channel BEFORE sending request to avoid race
        var responseChan = new responseChannel();
        lock (pendingMu)
        {
            if (terminal is not null)
            {
                return (default, terminal);
            }
            pending[id] = responseChan;
        }

        try
        {
            // Send the request
            Exception? err;
            lock (writeMu)
            {
                err = protocol.WriteRequest(id, method, @params);
            }

            if (err is not null)
            {
                return (default, err);
            }

            // Go: select { case <-ctx.Done(): …; case resp, ok := <-responseChan: … }
            Message? resp;
            try
            {
                resp = responseChan.Tcs.Task.Wait(Timeout.Infinite, ctx.CancellationToken) ? responseChan.Tcs.Task.Result : null;
            }
            catch (OperationCanceledException)
            {
                return (default, ctx.Err());
            }
            if (resp is null)
            {
                lock (pendingMu)
                {
                    return (default, terminal);
                }
            }
            if (resp.Error is not null)
            {
                return (default, GoErrors.Errorf("ipc: remote error [" + resp.Error.Code.ToString(CultureInfo.InvariantCulture) + "]: " + resp.Error.Message));
            }
            return (resp.Result, null);
        }
        finally
        {
            lock (pendingMu)
            {
                if (pending.Remove(id, out responseChannel? ch))
                {
                    ch.Close();
                }
            }
        }
    }

    /// <summary>Notify sends a notification to the client (no response expected).</summary>
    public Exception? Notify(Context ctx, string method, object? @params)
    {
        lock (pendingMu)
        {
            if (terminal is not null)
            {
                return terminal;
            }
        }
        lock (writeMu)
        {
            return protocol.WriteNotification(method, @params);
        }
    }
}

public static partial class IpcUtil
{
    /// <summary>
    /// NewAsyncConn creates a new async connection with the given transport and handler. It uses JSONRPCProtocol
    /// (LSP-style Content-Length framing) by default.
    /// </summary>
    public static AsyncConn NewAsyncConn(IGoReadWriteCloser rwc, Handler handler) =>
        NewAsyncConnWithProtocol(rwc, NewJSONRPCProtocol(rwc), handler);

    /// <summary>NewAsyncConnWithProtocol creates a new async connection with a custom protocol.</summary>
    /// <param name="dispatch">
    /// Go: the <c>go</c> statement. Runs an action on a thread that needs no other thread to be free. By default, that is
    /// a new one with a stack of the usual size.
    /// </param>
    public static AsyncConn NewAsyncConnWithProtocol(IGoReadWriteCloser? rwc, Protocol protocol, Handler handler, Action<Action>? dispatch = null) =>
        new(rwc, protocol, handler, dispatch);
}

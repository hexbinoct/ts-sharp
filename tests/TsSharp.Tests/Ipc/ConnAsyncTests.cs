// Ported from TypeScript v7.1.2: tsc/internal/ipc/conn_async_test.go
// Go's testing/synctest bubbles have no .NET equivalent: where a test waited for "every goroutine is durably
// blocked", it waits for the specific state (a handler started, a read returned) or uses a bounded wait.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.JsonRpc;
using Xunit;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Tests.Ipc;

public sealed class ConnAsyncTests
{
    internal sealed class noOpHandler : Handler
    {
        public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params) => (null, null);

        public Exception? HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    private sealed class queuedProtocol : Protocol
    {
        public List<Message> messages = new();
        public Exception? responseErr;

        public (Message? msg, Exception? err) ReadMessage()
        {
            if (messages.Count == 0)
            {
                return (null, GoIo.EOF);
            }
            Message message = messages[0];
            messages.RemoveAt(0);
            return (message, null);
        }

        public Exception? WriteRequest(ID? id, string method, object? @params) => null;

        public Exception? WriteNotification(string method, object? @params) => null;

        public Exception? WriteResponse(ID? id, object? result) => responseErr;

        public Exception? WriteError(ID? id, ResponseError? err) => responseErr;
    }

    private sealed class blockingHandler : Handler
    {
        public readonly SemaphoreSlim started = new(0);
        public readonly ManualResetEventSlim release = new();

        public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params)
        {
            started.Release();
            release.Wait(TestContext.Current.CancellationToken);
            return (null, null);
        }

        public Exception? HandleNotification(Context ctx, string method, JsonValue @params)
        {
            started.Release();
            release.Wait(TestContext.Current.CancellationToken);
            return null;
        }
    }

    private sealed class contextHandler : Handler
    {
        public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params)
        {
            ctx.CancellationToken.WaitHandle.WaitOne();
            return (null, ctx.Err());
        }

        public Exception? HandleNotification(Context ctx, string method, JsonValue @params)
        {
            ctx.CancellationToken.WaitHandle.WaitOne();
            return ctx.Err();
        }
    }

    /// <summary>A goroutine's result (Go: a buffered <c>chan error</c>).</summary>
    internal sealed class Result
    {
        private readonly ManualResetEventSlim done = new();
        private Exception? value;

        public bool IsCompleted => done.IsSet;

        public Exception? Value => value;

        public void Set(Exception? err)
        {
            value = err;
            done.Set();
        }

        public bool Wait(TimeSpan timeout) => done.Wait(timeout, TestContext.Current.CancellationToken);
    }

    internal static Result Go(Func<Exception?> f)
    {
        var result = new Result();
        GoRoutine.Go(() => result.Set(f()));
        return result;
    }

    internal static bool Wait(SemaphoreSlim s, TimeSpan timeout) => s.Wait(timeout, TestContext.Current.CancellationToken);

    internal static bool Wait(ManualResetEventSlim s, TimeSpan timeout) => s.Wait(timeout, TestContext.Current.CancellationToken);

    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    [Fact]
    public void TestAsyncConnRunWaitsForHandlers()
    {
        ID id = JsonRpcUtil.NewIDString("1");
        var protocol = new queuedProtocol
        {
            messages =
            [
                new Message { ID = id, Method = "request" },
                new Message { Method = "notification" },
            ],
        };
        var handler = new blockingHandler();
        AsyncConn conn = IpcUtil.NewAsyncConnWithProtocol(null, protocol, handler);

        Result runDone = Go(() => conn.Run(Context.Background));

        Assert.True(Wait(handler.started, s_wait));
        Assert.True(Wait(handler.started, s_wait));
        Assert.False(runDone.IsCompleted, "Run returned while handlers were active");

        handler.release.Set();
        Assert.True(runDone.Wait(s_wait));
        Assert.Null(runDone.Value);
    }

    [Fact]
    public void TestAsyncConnRunCancelsHandlersOnEOF()
    {
        ID id = JsonRpcUtil.NewIDString("1");
        var protocol = new queuedProtocol { messages = [new Message { ID = id, Method = "request" }] };
        AsyncConn conn = IpcUtil.NewAsyncConnWithProtocol(null, protocol, new contextHandler());

        Assert.Null(conn.Run(Context.Background));
    }

    [Fact]
    public void TestAsyncConnResponseWriteFailureWithNilTransport()
    {
        Exception responseErr = GoErrors.New("response write failed");
        ID id = JsonRpcUtil.NewIDString("1");
        var protocol = new queuedProtocol
        {
            messages = [new Message { ID = id, Method = "request" }],
            responseErr = responseErr,
        };
        AsyncConn conn = IpcUtil.NewAsyncConnWithProtocol(null, protocol, new noOpHandler());

        Exception? err = conn.Run(Context.Background);
        Assert.True(GoErrors.Is(err, responseErr), "expected response write error, got " + GoErrors.Error(err));
    }

    private sealed class closeSignal : IGoReadWriteCloser
    {
        public readonly ManualResetEventSlim closed = new();

        public (int n, Exception? err) Read(Span<byte> p) => (0, GoIo.EOF);

        public (int n, Exception? err) Write(ReadOnlySpan<byte> p) => (p.Length, null);

        public Exception? Close()
        {
            closed.Set();
            return null;
        }
    }

    private sealed class failingResponseProtocol : Protocol
    {
        public ManualResetEventSlim closed = null!;
        public bool requestRead;
        public Exception? responseErr;

        public (Message? msg, Exception? err) ReadMessage()
        {
            if (!requestRead)
            {
                requestRead = true;
                return (new Message { ID = JsonRpcUtil.NewIDInt(1), Method = "transform" }, null);
            }
            closed.Wait(TestContext.Current.CancellationToken);
            return (null, GoIo.ErrClosedPipe);
        }

        public Exception? WriteRequest(ID? id, string method, object? @params) => null;

        public Exception? WriteNotification(string method, object? @params) => null;

        public Exception? WriteResponse(ID? id, object? result) => responseErr;

        public Exception? WriteError(ID? id, ResponseError? err) => responseErr;
    }

    [Fact]
    public void TestAsyncConnCallReturnsWhenPeerCloses()
    {
        var (client, server) = GoNet.Pipe();
        AsyncConn conn = IpcUtil.NewAsyncConn(client, new noOpHandler());
        Result runDone = Go(() => conn.Run(Context.Background));

        Result callDone = Go(() =>
        {
            var (_, err) = conn.Call(Context.Background, "transform", null);
            return err;
        });

        byte[] buffer = new byte[1024];
        var (_, readErr) = server.Read(buffer);
        Assert.Null(readErr);
        Assert.Null(server.Close());
        Assert.True(runDone.Wait(s_wait));
        Assert.Null(runDone.Value);
        Assert.True(callDone.Wait(s_wait));
        Assert.True(GoErrors.Is(callDone.Value, IpcUtil.ErrConnClosed));
        Assert.Null(client.Close());
    }

    [Fact]
    public void TestAsyncConnCallAfterReadLoopFailureReturnsImmediately()
    {
        var (client, server) = GoNet.Pipe();
        try
        {
            AsyncConn conn = IpcUtil.NewAsyncConn(client, new noOpHandler());
            Result runDone = Go(() => conn.Run(Context.Background));

            var (_, err) = server.Write("oops\n"u8);
            Assert.Null(err);
            Assert.True(runDone.Wait(s_wait));
            Assert.Contains("invalid header", runDone.Value!.Message, StringComparison.Ordinal);
            GoRoutine.Go(() => GoIo.Copy(GoIo.Discard, server));

            var (ctx, cancel) = Context.WithTimeout(Context.Background, TimeSpan.FromSeconds(1));
            try
            {
                (_, err) = conn.Call(ctx, "transform", null);
                Assert.True(GoErrors.Is(err, IpcUtil.ErrConnClosed), "expected ErrConnClosed, got " + GoErrors.Error(err));
                Assert.False(GoErrors.Is(err, Context.DeadlineExceeded), "call waited for its context deadline: " + GoErrors.Error(err));
                err = conn.Notify(ctx, "changed", null);
                Assert.True(GoErrors.Is(err, IpcUtil.ErrConnClosed), "expected ErrConnClosed, got " + GoErrors.Error(err));
            }
            finally
            {
                cancel();
            }
        }
        finally
        {
            server.Close();
            client.Close();
        }
    }

    [Fact]
    public void TestAsyncConnTerminalErrorIncludesResponseWriteFailure()
    {
        Exception responseErr = GoErrors.New("response write failed");
        var rwc = new closeSignal();
        var protocol = new failingResponseProtocol
        {
            closed = rwc.closed,
            responseErr = responseErr,
        };
        AsyncConn conn = IpcUtil.NewAsyncConnWithProtocol(rwc, protocol, new noOpHandler());

        Exception? err = conn.Run(Context.Background);
        Assert.True(GoErrors.Is(err, responseErr), "expected response write error, got " + GoErrors.Error(err));
        (_, err) = conn.Call(Context.Background, "transform", null);
        Assert.True(GoErrors.Is(err, responseErr), "expected terminal response write error, got " + GoErrors.Error(err));
        Assert.Equal(1, CountOccurrences(err!.Message, responseErr.Message));
    }

    private static int CountOccurrences(string s, string sub)
    {
        int count = 0;
        for (int i = s.IndexOf(sub, StringComparison.Ordinal); i >= 0; i = s.IndexOf(sub, i + sub.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    [Fact]
    public void TestAsyncConnRunWaitsForRequestAfterPeerCloses()
    {
        var (client, server) = GoNet.Pipe();
        var handler = new blockingHandler();
        try
        {
            AsyncConn conn = IpcUtil.NewAsyncConn(server, handler);
            Result runDone = Go(() => conn.Run(Context.Background));

            JSONRPCProtocol clientProtocol = IpcUtil.NewJSONRPCProtocol(client);
            Assert.Null(clientProtocol.WriteRequest(JsonRpcUtil.NewIDInt(1), "transform", null));
            Assert.True(Wait(handler.started, s_wait));
            Assert.Null(client.Close());

            // Go: synctest.Wait() — the read loop has seen EOF and Run is blocked waiting for the handler.
            Assert.False(runDone.Wait(TimeSpan.FromMilliseconds(200)), "connection stopped while request handler was blocked");
            handler.release.Set();

            Assert.True(runDone.Wait(s_wait));
            Exception? err = runDone.Value;
            Assert.Contains("ipc: failed to write response", GoErrors.Error(err), StringComparison.Ordinal);
            (_, err) = conn.Call(Context.Background, "transform", null);
            Assert.Contains("ipc: failed to write response", GoErrors.Error(err), StringComparison.Ordinal);
            err = conn.Notify(Context.Background, "changed", null);
            Assert.Contains("ipc: failed to write response", GoErrors.Error(err), StringComparison.Ordinal);
        }
        finally
        {
            handler.release.Set();
            client.Close();
            server.Close();
        }
    }
}

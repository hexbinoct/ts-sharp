// Ported from TypeScript v7.1.2: tsc/internal/ipc/conn_sync_test.go
// Go's testing/synctest bubbles (synctest.Wait: "every goroutine is durably blocked") have no .NET equivalent; the
// handlers here signal when they have started so the test can wait for the same states explicitly.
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

public sealed class ConnSyncTests
{
    private sealed class syncFailingResponseProtocol : Protocol
    {
        public Message? message;
        public Exception? responseErr;

        public (Message? msg, Exception? err) ReadMessage()
        {
            if (message is null)
            {
                return (null, GoIo.EOF);
            }
            Message m = message;
            message = null;
            return (m, null);
        }

        public Exception? WriteRequest(ID? id, string method, object? @params) => null;

        public Exception? WriteNotification(string method, object? @params) => null;

        public Exception? WriteResponse(ID? id, object? result) => responseErr;

        public Exception? WriteError(ID? id, ResponseError? err) => responseErr;
    }

    internal sealed class panicHandler : Handler
    {
        public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params) =>
            throw new InvalidOperationException("handler panic");

        public Exception? HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    [Fact]
    public void TestSyncConnRunReturnsResponseWriteFailure()
    {
        Exception responseErr = GoErrors.New("response write failed");
        var protocol = new syncFailingResponseProtocol
        {
            message = new Message { ID = JsonRpcUtil.NewIDInt(1), Method = "transform" },
            responseErr = responseErr,
        };
        SyncConn conn = IpcUtil.NewSyncConn(null, protocol, new ConnAsyncTests.noOpHandler());

        Exception? err = conn.Run(Context.Background);
        Assert.True(GoErrors.Is(err, responseErr), "expected response write error, got " + GoErrors.Error(err));
    }

    [Fact]
    public void TestSyncConnRunReturnsPanicResponseWriteFailure()
    {
        Exception responseErr = GoErrors.New("response write failed");
        var protocol = new syncFailingResponseProtocol
        {
            message = new Message { ID = JsonRpcUtil.NewIDInt(1), Method = "transform" },
            responseErr = responseErr,
        };
        SyncConn conn = IpcUtil.NewSyncConn(null, protocol, new panicHandler());

        Exception? err = conn.Run(Context.Background);
        Assert.True(GoErrors.Is(err, responseErr), "expected panic response write error, got " + GoErrors.Error(err));
        Assert.Contains("original panic: handler panic", err!.Message, StringComparison.Ordinal);
    }

    private sealed class gatedHandler : Handler
    {
        public readonly Dictionary<string, ManualResetEventSlim> gates = new();
        public readonly Dictionary<string, ManualResetEventSlim> started = new();

        public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params)
        {
            started[@params.Text!].Set();
            gates[@params.Text!].Wait(TestContext.Current.CancellationToken);
            return (@params, null);
        }

        public Exception? HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    [Fact]
    public void TestSyncConnAnswersNestedRequestsInStackOrder()
    {
        var (server, client) = GoNet.Pipe();
        var handler = new gatedHandler();
        foreach (string key in new[] { "\"a\"", "\"b\"" })
        {
            handler.gates[key] = new ManualResetEventSlim();
            handler.started[key] = new ManualResetEventSlim();
        }
        SyncConn conn = IpcUtil.NewSyncConn(server, IpcUtil.NewJSONRPCProtocol(server), handler);
        JSONRPCProtocol peer = IpcUtil.NewJSONRPCProtocol(client);
        var answers = new Dictionary<string, string>();
        Func<JsonValue> serve = null!;
        serve = () =>
        {
            while (true)
            {
                var (msg, err) = peer.ReadMessage();
                if (err is not null)
                {
                    return default;
                }
                if (msg!.IsResponse())
                {
                    return msg.Result;
                }
                _ = peer.WriteRequest(JsonRpcUtil.NewIDString("resolve"), "resolve", msg.Params);
                lock (answers)
                {
                    answers[msg.Params.Text!] = serve().Text!;
                }
                _ = peer.WriteResponse(msg.ID, msg.Params);
            }
        };
        GoRoutine.Go(() => serve());

        var wg = new GoWaitGroup();
        JsonValue a = default, b = default;
        wg.Go(() => (a, _) = conn.Call(Context.Background, "callback", new JsonValue("\"a\"")));
        Assert.True(ConnAsyncTests.Wait(handler.started["\"a\""], TimeSpan.FromSeconds(10)));
        wg.Go(() => (b, _) = conn.Call(Context.Background, "callback", new JsonValue("\"b\"")));
        Assert.True(ConnAsyncTests.Wait(handler.started["\"b\""], TimeSpan.FromSeconds(10)));
        handler.gates["\"a\""].Set();
        Thread.Sleep(20);
        handler.gates["\"b\""].Set();
        wg.Wait();
        Assert.Null(client.Close());

        Assert.Equal(new Dictionary<string, string> { ["\"a\""] = "\"a\"", ["\"b\""] = "\"b\"" }, answers);
        Assert.Equal("\"a\"", a.Text);
        Assert.Equal("\"b\"", b.Text);
    }

    private sealed class callingNotificationHandler : Handler
    {
        public SyncConn conn = null!;

        public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params) => (null, null);

        public Exception? HandleNotification(Context ctx, string method, JsonValue @params)
        {
            var (_, err) = conn.Call(ctx, "inner", null);
            return err;
        }
    }

    [Fact]
    public void TestSyncConnNotificationHandlerCanCall()
    {
        var (server, client) = GoNet.Pipe();
        var handler = new callingNotificationHandler();
        SyncConn conn = IpcUtil.NewSyncConn(server, IpcUtil.NewJSONRPCProtocol(server), handler);
        handler.conn = conn;
        JSONRPCProtocol peer = IpcUtil.NewJSONRPCProtocol(client);
        GoRoutine.Go(() =>
        {
            var (outer, _) = peer.ReadMessage();
            _ = peer.WriteNotification("notify", null);
            var (inner, _) = peer.ReadMessage();
            _ = peer.WriteResponse(inner!.ID, inner.Method);
            _ = peer.WriteResponse(outer!.ID, outer.Method);
        });

        var (result, err) = conn.Call(Context.Background, "outer", null);
        Assert.Null(err);
        Assert.Equal("\"outer\"", result.Text);
    }
}

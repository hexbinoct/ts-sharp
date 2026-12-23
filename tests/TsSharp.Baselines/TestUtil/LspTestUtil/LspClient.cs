// Ported from TypeScript v7.1.2: tsc/internal/testutil/lsptestutil/lspclient.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Core;
using TsSharp.JsonRpc;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using Message = TsSharp.Lsp.LsProto.Message;
using MessageKind = TsSharp.JsonRpc.MessageKind;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;

namespace TsSharp.TestUtil;

/// <summary>
/// Runs a server in this process and talks to it as an editor does: with framed JSON over byte pipes, so that every
/// protocol type is written and read on both sides.
/// </summary>
internal sealed class LspClient : IDisposable
{
    /// <summary>Longer than anything takes: a server that does not answer must fail the test, not stop the run.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(120);

    private readonly IGoReadWriteCloser _connection;
    private readonly Reader _reader;
    private readonly Writer _writer;
    private readonly Func<RequestMessage, ResponseMessage?>? _onServerRequest;
    private readonly Action<RequestMessage>? _onServerNotification;
    private readonly ConcurrentDictionary<ID, TaskCompletionSource<ResponseMessage>> _pending = new();
    private readonly CancellationTokenSource _cancel = new();
    private int _id;

    /// <param name="makeOptions">Gives the options for a server that uses this pipe.</param>
    /// <param name="onServerRequest">Answers requests of the server. By default (or for null), that the method is unknown.</param>
    /// <param name="onServerNotification">Runs on the thread that reads from the server.</param>
    internal LspClient(Func<IGoReadWriteCloser, ServerOptions> makeOptions, Func<RequestMessage, ResponseMessage?>? onServerRequest = null, Action<RequestMessage>? onServerNotification = null)
    {
        (_connection, IGoReadWriteCloser serverEnd) = GoNet.Pipe();
        _reader = LsProtoUtil.NewBaseReader(_connection);
        _writer = LsProtoUtil.NewBaseWriter(_connection);
        _onServerRequest = onServerRequest;
        _onServerNotification = onServerNotification;
        Server = new Server(makeOptions(serverEnd));

        var result = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ServerResult = result.Task;
        new Thread(() =>
        {
            Exception? err;
            try
            {
                err = Server.Run(Context.WithCancellation(Context.Background, _cancel.Token));
            }
            catch (Exception ex)
            {
                err = ex;
            }
            _ = serverEnd.Close();
            result.SetResult(err);
        }) { IsBackground = true, Name = "server" }.Start();
        new Thread(RouteMessages) { IsBackground = true, Name = "client" }.Start();
    }

    internal Server Server { get; }

    /// <summary>What <see cref="Server.Run"/> returns.</summary>
    internal Task<Exception?> ServerResult { get; }

    /// <summary>Go: <c>MessageRouter</c>.</summary>
    private void RouteMessages()
    {
        Exception? err;
        while (true)
        {
            (byte[]? data, err) = _reader.Read();
            if (err is not null) break;
            (Message? message, err) = Message.Unmarshal(data);
            if (err is not null) break;
            switch (message!.Kind)
            {
                case MessageKind.Response:
                    ResponseMessage response = message.AsResponse();
                    if (response.ID is not null && _pending.TryRemove(response.ID, out TaskCompletionSource<ResponseMessage>? waiting)) waiting.TrySetResult(response);
                    break;
                case MessageKind.Request:
                    RequestMessage request = message.AsRequest();
                    Write((_onServerRequest?.Invoke(request) ?? new ResponseMessage
                    {
                        ID = request.ID,
                        Error = new JsonRpc.ResponseError { Code = (int)ErrorCode.MethodNotFound, Message = "Unknown method: " + request.Method },
                    }).Message());
                    break;
                default:
                    _onServerNotification?.Invoke(message.AsRequest());
                    break;
            }
        }
        // Whoever still waits would do so for ever.
        while (!_pending.IsEmpty)
        {
            foreach (ID id in _pending.Keys)
            {
                if (_pending.TryRemove(id, out TaskCompletionSource<ResponseMessage>? waiting)) waiting.TrySetException(new InvalidOperationException("the server has closed the connection: " + err.Message, err));
            }
        }
    }

    /// <summary>Thread-safe. An error means that the server is gone.</summary>
    internal Exception? Write(Message message) => WriteRaw(LspJson.Marshal(message));

    internal Exception? WriteRaw(ReadOnlySpan<byte> json)
    {
        lock (_writer) return _writer.Write(json);
    }

    /// <summary>Sends bytes that need not be a message.</summary>
    internal void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        lock (_writer) _connection.Write(bytes);
    }

    /// <summary>Closes the client's end of the connection, as if the client had died.</summary>
    internal void Disconnect() => _connection.Close();

    internal ID NextID() => JsonRpcUtil.NewIDInt(Interlocked.Increment(ref _id));

    /// <summary>Sends a request, and does not wait. Go: <c>SendRequestAsync</c>.</summary>
    internal (ID id, Task<ResponseMessage> response) Start<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
    {
        ID id = NextID();
        return (id, Start(info.NewRequestMessage(id, @params)));
    }

    /// <summary>The request has an ID from <see cref="NextID"/>. Go: <c>SendRequestWorker</c>.</summary>
    internal Task<ResponseMessage> Start(RequestMessage request)
    {
        var waiting = new TaskCompletionSource<ResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[request.ID!] = waiting;
        if (Write(request.Message()) is { } err && _pending.TryRemove(request.ID!, out _)) waiting.TrySetException(err);
        return waiting.Task;
    }

    internal static void Wait(Task task) => task.WaitAsync(Patience).GetAwaiter().GetResult();

    internal static T Wait<T>(Task<T> task) => task.WaitAsync(Patience).GetAwaiter().GetResult();

    internal (TResult result, JsonRpc.ResponseError? error) SendRequest<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
    {
        ResponseMessage response = Wait(Start(info, @params).response);
        if (response.Error is not null) return (default!, response.Error);
        (TResult result, Exception? err) = info.UnmarshalResult(response.Result);
        return err is null ? (result, null) : throw new InvalidOperationException($"cannot decode the result of {info.Method}: {err.Message}", err);
    }

    internal void SendNotification<TParams>(NotificationInfo<TParams> info, TParams @params) where TParams : ILspValue<TParams> =>
        Write(info.NewNotificationMessage(@params).Message());

    /// <summary>Ends the server as an editor does. The result is that of the server.</summary>
    internal Exception? ShutDown()
    {
        SendRequest(Methods.ShutdownInfo, default);
        SendNotification(Methods.ExitInfo, default);
        return Wait(ServerResult);
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _ = _connection.Close();
        Wait(ServerResult);
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (what the client can observe; threads and queues are redesigned)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.JsonRpc;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Projects.Ata;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using ID = TsSharp.JsonRpc.ID;
using Message = TsSharp.Lsp.LsProto.Message;
using MessageKind = TsSharp.JsonRpc.MessageKind;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;

namespace TsSharp.Lsp;

public sealed class ServerOptions
{
    public required IGoReader In { get; init; }

    public required IGoWriter Out { get; init; }

    public required TextWriter Err { get; init; }

    public required RootedDirectoryPath Cwd { get; init; }

    public required IFS FS { get; init; }

    /// <summary>Delay before showing progress UI; 0 means no delay.</summary>
    public TimeSpan ProgressDelay { get; init; }

    public Action<int>? SetParentProcessID { get; init; }

    /// <summary>Where the types are installed that JavaScript projects use. Empty: nowhere.</summary>
    public RootedDirectoryPath TypingsLocation { get; init; }

    public NpmExecutor? NpmExecutor { get; init; }

    /// <summary>Starts the processes of content mappers.</summary>
    public Spawner? Spawner { get; init; }

    /// <summary>To share parsed files with other servers in the process, as tests do.</summary>
    public ParseCache? ParseCache { get; init; }

    /// <summary>For the timers.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>
    /// Whether memory is given back while the client does nothing. A collection stops the whole process, which is not wanted
    /// where many servers share one, as in tests.
    /// </summary>
    public bool TrimsHeap { get; init; }
}

/// <summary>
/// The language server. Its threads:
/// <list type="bullet">
/// <item>One reads. It answers <c>initialize</c>, hands responses to who waits for them, and cancels requests.</item>
/// <item>One handles everything else, in the order in which it was read: it changes the session, and takes the snapshot that a
/// request works with. So a request sees every notification that was sent before it, and none that was sent after it.</item>
/// <item>The rest of a request runs on a thread of <see cref="RequestThreads"/>, at the same time as others.</item>
/// <item>One writes.</item>
/// </list>
/// All of them may wait, for each other or for the client, and so none belongs to the thread pool. That only parses and checks
/// in parallel for them, and runs timers, which never wait.
/// </summary>
public sealed partial class Server : Client
{
    /// <summary>How long the last messages may take, to a client that may not read them any more.</summary>
    private static readonly TimeSpan s_exitTimeout = TimeSpan.FromSeconds(1);

    private readonly ServerOptions _options;
    private readonly Reader _reader;
    private readonly Writer _writer;
    private readonly ServerLogger _logger;
    private readonly HeapTrimmer? _heapTrimmer;
    private readonly RequestThreads _requestThreads = new(TimeSpan.FromSeconds(30));

    /// <summary>What was read but not handled yet: a request, a notification, or something that the server itself has to do in that order.</summary>
    private readonly ServerQueue<(PendingRequest? request, Action? action)> _queue = new();
    private readonly ServerQueue<Message> _outgoing = new();

    /// <summary>The requests of the client, from when they are read until they are answered.</summary>
    private readonly ConcurrentDictionary<ID, PendingRequest> _pendingClientRequests = new();
    private readonly ConcurrentDictionary<ID, TaskCompletionSource<ResponseMessage>> _pendingServerRequests = new();
    private int _clientSeq;
    private long _lastRequestTime;

    /// <summary>Canceled when the server ends.</summary>
    private Context _background = Context.Background;

    /// <summary>The first thing that ends the server decides how it ends.</summary>
    private readonly TaskCompletionSource<Exception?> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Server(ServerOptions options)
    {
        _options = options;
        _reader = LsProtoUtil.NewBaseReader(options.In);
        _writer = LsProtoUtil.NewBaseWriter(options.Out);
        _logger = new ServerLogger(this);
        _heapTrimmer = options.TrimsHeap ? new HeapTrimmer(options.Time) : null;
    }

    /// <summary>The threads that ran requests, for tests.</summary>
    internal RequestThreads RequestThreads => _requestThreads;

    internal ServerLogger Logger => _logger;

    internal int PendingRequestCount => _pendingClientRequests.Count;

    /// <summary>Runs something at its place among the messages, on the thread that handles them.</summary>
    internal void Enqueue(Action action) => _queue.Put((null, action));

    internal void WriteToStderr(string message)
    {
        lock (_options.Err) _options.Err.WriteLine(message);
    }

    /// <summary>
    /// Runs until the client says <c>exit</c> or closes its end, or until <paramref name="ctx"/> is canceled. The result is
    /// null if the server ended as it should. Requests that are still running are not waited for: their threads end with the process.
    /// </summary>
    public Exception? Run(Context ctx)
    {
        (_background, Action stop) = Context.WithCancel(ctx);
        Func<bool> stopWatching = Context.AfterFunc(ctx, () => End(ctx.Err()));
        Start("read", Read);
        Start("dispatch", Dispatch);
        Thread writer = Start("write", Write);

        Exception? err = _ended.Task.GetAwaiter().GetResult();
        stopWatching();
        stop();
        _queue.Close(dropsItems: true);
        _outgoing.Close(dropsItems: false);
        writer.Join(s_exitTimeout);
        CloseApiConnections(waits: false);
        _requestThreads.Close();
        _builtinWatcher?.Close();
        _progress?.Dispose();
        _heapTrimmer?.Dispose();
        return err;
    }

    private Thread Start(string name, Func<Exception?> loop)
    {
        var thread = new Thread(() =>
        {
            Exception? err;
            try
            {
                err = loop();
            }
            catch (Exception ex)
            {
                WriteToStderr($"panic in the {name} thread: {ex}");
                err = ex;
            }
            // The loops that take from a queue end without an error only because the server has ended.
            End(err);
        }, RequestThreads.StackSize) { IsBackground = true, Name = name };
        thread.Start();
        return thread;
    }

    private void End(Exception? err) => _ended.TrySetResult(err);

    // ---- reading -----------------------------------------------------------------------------------------------

    private Exception? Read()
    {
        while (true)
        {
            (byte[]? data, Exception? err) = _reader.Read();
            // The client is gone, perhaps without saying so.
            if (err is not null) return GoErrors.Is(err, GoIo.EOF) ? null : err;
            (Message? message, err) = Message.Unmarshal(data);
            if (err is not null)
            {
                SendError(null, LspErrorCode.InvalidRequest.Wrap(err.Message, err));
                continue;
            }
            if (message!.Kind == MessageKind.Response)
            {
                ResponseMessage response = message.AsResponse();
                if (_pendingServerRequests.TryRemove(response.ID!, out TaskCompletionSource<ResponseMessage>? waiting)) waiting.TrySetResult(response);
                continue;
            }

            RequestMessage request = message.AsRequest();
            if (request.Method == Method.Exit) return Exit();
            if (request.Method == Method.CancelRequest)
            {
                if (request.UnmarshalParams<CancelParams>() is ({ } cancel, null)) CancelRequest(LsProtoUtil.NewID(cancel.Id));
                continue;
            }
            if (!IsInitializeReceived)
            {
                // Notifications are ignored until then.
                if (request.Method == Method.Initialize) Initialize(request);
                else SendError(request.ID, LspErrorCode.ServerNotInitialized);
                continue;
            }

            Volatile.Write(ref _lastRequestTime, _options.Time.GetTimestamp());
            var pending = new PendingRequest(request, _background);
            if (request.ID is { } id) _pendingClientRequests[id] = pending;
            _queue.Put((pending, null));
        }
    }

    /// <summary>
    /// DIVERGENCE: Go handles this like any other message, in order. It never gets there while <c>initialized</c> waits for an
    /// answer of the client. Here it does not take longer than a moment. The result is what the protocol asks for, too: success
    /// only after <c>shutdown</c>. (Go ends with "context canceled" and exit code 1 in both cases.)
    /// </summary>
    private Exception? Exit()
    {
        using var isHandled = new ManualResetEventSlim();
        _queue.Put((null, isHandled.Set));
        isHandled.Wait(s_exitTimeout);
        return _isShutDown ? null : GoErrors.New("exit without shutdown");
    }

    /// <summary>
    /// A request that nobody has started to handle is answered at once.
    /// DIVERGENCE: Go does not know a request before it handles it, and forgets that it was canceled.
    /// </summary>
    private void CancelRequest(ID id)
    {
        if (!_pendingClientRequests.TryGetValue(id, out PendingRequest? pending)) return;
        if (pending.Request.Method != Method.Shutdown && pending.TryTake())
        {
            SendError(id, LspErrorCode.RequestCancelled);
            Remove(pending);
        }
        else pending.Cancel();
    }

    private void Remove(PendingRequest pending)
    {
        // A client that uses an id twice gets two answers, but the second request stays known.
        if (pending.Request.ID is { } id) _pendingClientRequests.TryRemove(new KeyValuePair<ID, PendingRequest>(id, pending));
        pending.Cancel(); // Gives back what the context needs.
    }

    /// <summary>A request or notification.</summary>
    private sealed class PendingRequest
    {
        private int _isTaken;

        internal PendingRequest(RequestMessage request, Context background)
        {
            Request = request;
            (Context, Cancel) = request.ID is null ? (background, static () => { }) : Context.WithCancel(background);
        }

        internal RequestMessage Request { get; }

        internal Context Context { get; }

        internal Action Cancel { get; }

        /// <summary>True for the first caller, who has to answer the request.</summary>
        internal bool TryTake() => Interlocked.Exchange(ref _isTaken, 1) == 0;
    }

    // ---- handling ----------------------------------------------------------------------------------------------

    private Exception? Dispatch()
    {
        while (_queue.Get(out var next))
        {
            if (next.action is { } action) action();
            else if (next.request!.TryTake())
            {
                _heapTrimmer?.Begin();
                Handle(next.request);
            }
        }
        _session?.Dispose();
        return null;
    }

    private void Handle(PendingRequest pending)
    {
        long start = Stopwatch.GetTimestamp();
        RequestMessage request = pending.Request;
        Context ctx = WithClient(pending.Context);
        if (request.ID is not { } id)
        {
            Notify(ctx, request, start);
            _heapTrimmer?.End();
            return;
        }

        ctx = CoreUtil.WithRequestID(ctx, id.String());
        Func<ResponseMessage> work;
        try
        {
            work = StartRequest(ctx, request);
        }
        catch (Exception ex)
        {
            // DIVERGENCE: Go does not recover here: it crashes.
            Finish(Panicked(request, ex));
            return;
        }
        _requestThreads.Run(() =>
        {
            ResponseMessage response;
            try
            {
                response = work();
            }
            catch (Exception ex)
            {
                response = Panicked(request, ex);
            }
            Finish(response);
        });

        void Finish(ResponseMessage response)
        {
            if (ctx.Err() is not null) response = RequestHandlers.Failure(request, LspErrorCode.RequestCancelled);
            bool isError = response.Error is { } error && error.Code != (int)LspErrorCode.RequestFailed.Code;
            if (isError) _logger.Info($"error handling method '{request.Method}' ({id}) in {Elapsed(start)}");
            else if (!_logger.IsTracing()) _logger.Info($"handled method '{request.Method}' ({id}) in {Elapsed(start)}");
            // Removed first: the client may use the id again as soon as it has the answer.
            Remove(pending);
            Send(response.Message());
            _heapTrimmer?.End();
        }
    }

    private static string Elapsed(long start) => LoggingUtil.FormatDuration(Stopwatch.GetElapsedTime(start));

    private void Notify(Context ctx, RequestMessage request, long start)
    {
        Exception? err;
        try
        {
            err = HandleNotification(ctx, request);
        }
        catch (Exception ex)
        {
            if (_background.Err() is not null) return;
            ReportPanic(request, ex);
            // The server must not go on with another text than the client has.
            if (request.Method == Method.TextDocumentDidOpen || request.Method == Method.TextDocumentDidChange || request.Method == Method.TextDocumentDidClose) throw;
            return;
        }
        if (err is not null) _logger.Error($"error handling method '{request.Method}': {err.Message}");
        else if (!_logger.IsTracing()) _logger.Info($"handled method '{request.Method}' in {Elapsed(start)}");
    }

    /// <summary>The response to a request whose handler has thrown.</summary>
    private ResponseMessage Panicked(RequestMessage request, Exception ex)
    {
        switch (ex)
        {
            case OperationCanceledException:
                return RequestHandlers.Failure(request, LspErrorCode.RequestCancelled);
            case NoProjectException:
                _logger.Error($"error handling method '{request.Method}' ({request.ID}): {ex.Message}");
                return RequestHandlers.Failure(request, ex);
        }
        ReportPanic(request, ex);
        return RequestHandlers.Failure(request, LspErrorCode.InternalError.Wrap($"panic handling request {request.Method}: {ex.Message}"));
    }

    private void ReportPanic(RequestMessage request, Exception ex)
    {
        _logger.Error($"panic handling request {request.Method}: {ex}");
        if (_isTelemetryEnabled) SendFailureTelemetry(request.Method.ToString().Replace('/', '.'), StackSanitizer.Sanitize(ex.StackTrace));
    }

    private void SendFailureTelemetry(string method, string stack) => SendNotification(Methods.TelemetryEventInfo, new RequestFailureTelemetryEvent
    {
        Properties = new RequestFailureTelemetryProperties { ErrorCode = LspErrorCode.InternalError.Message, RequestMethod = method, Stack = stack },
    });

    // ---- writing -----------------------------------------------------------------------------------------------

    private Exception? Write()
    {
        var json = new LspWriter();
        while (_outgoing.Get(out Message? message))
        {
            // The buffer is used again: a completion list can have more than 1 MB, and comes with each letter. But one message
            // that is larger still must not keep its memory for ever.
            if (json.Written.Length > 8 << 20) json = new LspWriter();
            else json.Clear();
            try
            {
                message.Write(json);
            }
            catch (Exception ex) when (message.Kind == MessageKind.Response && message.AsResponse() is { Error: null, ID: { } id })
            {
                Exception err = LspErrorCode.InternalError.Wrap("failed to marshal message: " + ex.Message, ex);
                _logger.Error($"failed to marshal response for request {id}: {ex}");
                SendError(id, err);
                continue;
            }
            if (_writer.Write(json.Written) is { } writeErr) return GoErrors.Errorf("failed to write message: " + writeErr.Message, writeErr);
        }
        return null;
    }

    /// <summary>Never waits. False if the server is ending.</summary>
    internal bool Send(Message message) => _outgoing.Put(message);

    /// <param name="id">Null for a message that could not be read, so that nobody knows whether it was a request.</param>
    private void SendError(ID? id, Exception err)
    {
        // Do not send error response for notifications,
        // except for parse errors which may occur before determining if the message is a request or notification.
        if (id is null && !GoErrors.Is(err, LspErrorCode.InvalidRequest)) _logger.Error("error handling notification: " + err.Message);
        else Send(RequestHandlers.Failure(new RequestMessage { ID = id }, err).Message());
    }

    internal bool SendNotification<TParams>(NotificationInfo<TParams> info, TParams @params) where TParams : ILspValue<TParams> =>
        Send(info.NewNotificationMessage(@params).Message());

    /// <summary>
    /// Sends a request to the client without waiting for a response.
    /// The response, if any, will be silently ignored by the read loop.
    /// This means any error returned by the client will not be observed. Use only for requests where the
    /// response value is not needed (e.g., the client always returns null).
    /// </summary>
    private void SendClientRequestFireAndForget<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult> =>
        Send(info.NewRequestMessage(NextID(), @params).Message());

    /// <summary>Sends a request to the client and waits for the response. Everything that the client sends meanwhile has to wait, too, but for cancellations.</summary>
    private (TResult result, Exception? err) SendClientRequest<TParams, TResult>(Context ctx, RequestInfo<TParams, TResult> info, TParams @params)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
    {
        ID id = NextID();
        var waiting = new TaskCompletionSource<ResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingServerRequests[id] = waiting;
        try
        {
            Send(info.NewRequestMessage(id, @params).Message());
            waiting.Task.Wait(ctx.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            return (default!, ctx.Err());
        }
        finally
        {
            _pendingServerRequests.TryRemove(id, out _);
        }
        ResponseMessage response = waiting.Task.Result;
        return response.Error is null ? info.UnmarshalResult(response.Result) : (default!, GoErrors.New("request failed: " + response.Error.Error()));
    }

    private ID NextID() => JsonRpcUtil.NewIDString("ts" + Interlocked.Increment(ref _clientSeq));
}

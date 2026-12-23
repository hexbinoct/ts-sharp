// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using TsSharp.Vfs;
using ResponseError = TsSharp.JsonRpc.ResponseError;

namespace TsSharp.Fourslash;

/// <summary>Go: <c>lsptestutil.LSPClient</c>, as far as the fourslash harness uses it.</summary>
internal interface IFourslashClient : IDisposable
{
    (TResult result, ResponseError? error) SendRequest<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>;

    void SendNotification<TParams>(NotificationInfo<TParams> info, TParams @params) where TParams : ILspValue<TParams>;

    Projects.Session Session { get; }
}

/// <summary>
/// Runs the handlers of <see cref="RequestHandlers"/> on the calling thread. All params and results go through JSON, as
/// they do with the real server, so the tests cover the codec, too.
/// </summary>
internal sealed class InProcessClient(RootedDirectoryPath rootDir, IFS vfs, CompilerOptions compilerOptions, ContentMapping.Spawner? contentMapperSpawner) : IFourslashClient, ISessionClient
{
    /// <summary>All tests share the files that they have in common, above all the libraries.</summary>
    private static readonly Projects.ParseCache s_parseCache = new(new Projects.RefCountCacheOptions { DisableDeletion = true });

    private Projects.ServerSession? _session;
    private Context _context = Context.Background;
    private int _lastID;

    /// <summary>The methods that this process has no handler for, although a test asked for them.</summary>
    internal static string NotPorted(Method method) => "no handler for " + method;

    public (TResult result, ResponseError? error) SendRequest<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
    {
        RequestMessage sent = info.NewRequestMessage(JsonRpc.JsonRpcUtil.NewIDInt(++_lastID), @params);
        ResponseMessage response = Receive(Answer(Receive(sent.Message()).AsRequest()).Message()).AsResponse();
        if (response.Error is not null) return (default!, response.Error);
        (TResult result, Exception? err) = info.UnmarshalResult(response.Result);
        return err is null ? (result, null) : throw new InvalidOperationException($"cannot decode the result of {info.Method}: {err.Message}", err);
    }

    public void SendNotification<TParams>(NotificationInfo<TParams> info, TParams @params) where TParams : ILspValue<TParams> =>
        Notify(Receive(info.NewNotificationMessage(@params).Message()).AsRequest());

    private static Message Receive(Message sent)
    {
        (Message? received, Exception? err) = Message.Unmarshal(LspJson.Marshal(sent));
        return err is null ? received! : throw new InvalidOperationException("cannot decode a message: " + err.Message, err);
    }

    private ResponseMessage Answer(RequestMessage request)
    {
        if (request.Method == Method.Initialize) return Initialize(request);
        RequestHandler handler = RequestHandlers.Find(request.Method) ?? throw new NotImplementedException(NotPorted(request.Method));
        try
        {
            return handler(_session!, _context, request);
        }
        catch (Exception e) when (e is not NotImplementedException)
        {
            // Go: (*Server).recover. The error goes to the client, with the stack for whoever debugs the test.
            return RequestHandlers.Failure(request, LspErrorCode.InternalError.Wrap($"panic handling request {request.Method}: {e}"));
        }
    }

    /// <summary>Go: <c>handleInitialize</c>.</summary>
    private ResponseMessage Initialize(RequestMessage request)
    {
        (InitializeParams @params, Exception? err) = request.UnmarshalParams<InitializeParams>();
        if (err is not null) return RequestHandlers.Failure(request, err);
        ResolvedClientCapabilities capabilities = @params.Capabilities.Resolve();
        _context = LsProtoUtil.WithClientCapabilities(Context.Background, capabilities);
        _context = RequestHandlers.WithCodeLensShowLocationsCommandName(_context, @params.InitializationOptions?.InitializationOptions?.CodeLensShowLocationsCommandName);
        PositionEncodingKind encoding = Array.IndexOf(capabilities.General.PositionEncodings ?? [], PositionEncodingKind.UTF8) >= 0
            ? PositionEncodingKind.UTF8
            : PositionEncodingKind.UTF16;
        LanguageServices.WorkspaceFolder[] folders = workspaceFolders(@params);
        _session = NewSession(new SessionInit
        {
            CurrentDirectory = rootDir,
            FS = vfs,
            PositionEncoding = encoding,
            WorkspaceFolders = folders,
            WorkspaceRoots = Array.ConvertAll(folders, static folder => folder.Path),
            InferredOptions = compilerOptions,
            RunExternalCode = @params.InitializationOptions?.InitializationOptions?.RunExternalCode ?? false,
            Client = this,
            Logger = Projects.Logging.LoggingUtil.NewNopLogger(),
            Background = _context,
        }, contentMapperSpawner);
        _session.Configure(UserPreferences.Default);
        return ResponseMessage.Success(request.ID, new InitializeResult { Capabilities = new ServerCapabilities { PositionEncoding = encoding } });
    }

    /// <summary>Go: <c>handleInitialized</c> and <c>getInitialWorkspaceRoots</c>.</summary>
    private static LanguageServices.WorkspaceFolder[] workspaceFolders(InitializeParams @params)
    {
        if (@params.WorkspaceFolders?.WorkspaceFolders is { } folders)
        {
            return Array.ConvertAll(folders, static folder =>
                new LanguageServices.WorkspaceFolder(TsPathUtil.RootedDirectoryPathFromPath(new DocumentUri(folder.Uri.ToString()).Path()), folder.Name));
        }
        if (@params.RootUri.DocumentUri is not { } uri || !uri.ToString().StartsWith("file://", StringComparison.Ordinal)) return [];
        RootedDirectoryPath root = TsPathUtil.RootedDirectoryPathFromPath(uri.Path());
        return [new LanguageServices.WorkspaceFolder(root, root.BaseName())];
    }

    internal static Projects.ServerSession NewSession(SessionInit init, ContentMapping.Spawner? contentMapperSpawner) =>
        new(init, new Projects.SessionHost { ParseCache = s_parseCache, Spawner = contentMapperSpawner });

    public Projects.Session Session => _session!.Session;

    private void Notify(RequestMessage message)
    {
        if (message.Method == Method.Initialized) return;
        if (message.Method == Method.TextDocumentDidOpen) _session!.DidOpen(ParamsOf<DidOpenTextDocumentParams>(message));
        else if (message.Method == Method.TextDocumentDidChange) _session!.DidChange(ParamsOf<DidChangeTextDocumentParams>(message));
        else if (message.Method == Method.TextDocumentDidClose) _session!.DidClose(ParamsOf<DidCloseTextDocumentParams>(message));
        else if (message.Method == Method.WorkspaceDidChangeWatchedFiles) _session!.DidChangeWatchedFiles(ParamsOf<DidChangeWatchedFilesParams>(message));
        else if (message.Method == Method.WorkspaceDidChangeConfiguration)
        {
            if (ParamsOf<DidChangeConfigurationParams>(message).Settings is Dictionary<string, object?> settings)
            {
                _session!.Configure(UserPreferences.ParseUserPreferences(settings));
            }
        }
        else throw new NotImplementedException(NotPorted(message.Method));
    }

    private static T ParamsOf<T>(RequestMessage message) where T : ILspValue<T>
    {
        (T @params, Exception? err) = message.UnmarshalParams<T>();
        return err is null ? @params : throw new InvalidOperationException($"cannot decode the params of {message.Method}: {err.Message}", err);
    }

    public void Dispose() => _session?.Dispose();

    // ---- what the session asks of the client: nothing that a test sees ------------------------------------------

    void ISessionClient.Run(Action work) => work();

    bool ISessionClient.CanWatchFiles => false;

    Exception? ISessionClient.WatchFiles(Context ctx, string id, FileSystemWatcher[] watchers) => null;

    Exception? ISessionClient.UnwatchFiles(Context ctx, string id) => null;

    void ISessionClient.RefreshDiagnostics()
    {
    }

    void ISessionClient.PublishDiagnostics(PublishDiagnosticsParams @params)
    {
    }

    void ISessionClient.ProgressStart(DiagnosticMessages.Message message, params object[] args)
    {
    }

    void ISessionClient.ProgressFinish(DiagnosticMessages.Message message, params object[] args)
    {
    }

    bool ISessionClient.IsActive => true;

    Localization.Locale ISessionClient.Locale => default;

    bool ISessionClient.IsTelemetryEnabled => false;

    void ISessionClient.SendTelemetry(TelemetryEvent telemetry)
    {
    }
}

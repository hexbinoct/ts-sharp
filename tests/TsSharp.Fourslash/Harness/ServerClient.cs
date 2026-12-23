// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using TsSharp.Core;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TestUtil;
using TsSharp.TsPath;
using TsSharp.Vfs;
using ResponseError = TsSharp.JsonRpc.ResponseError;

namespace TsSharp.Fourslash;

/// <summary>Runs a test through a real server, as Go does. Finds what <see cref="InProcessClient"/> cannot: mistakes in threads and order.</summary>
internal sealed class ServerClient : IFourslashClient
{
    private readonly LspClient _client;
    private readonly StringWriter _stderr = new();
    private bool _isDisposed;

    internal ServerClient(RootedDirectoryPath rootDir, IFS vfs, CompilerOptions compilerOptions, ContentMapping.Spawner? contentMapperSpawner)
    {
        if (contentMapperSpawner is not null) throw new NotImplementedException("port: project (content mappers)");
        _client = new LspClient(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = _stderr,
            Cwd = rootDir,
            FS = vfs,
            NewSession = static init => new SingleProjectSession(init) { ThrowsWithoutProjectSystem = true },
        }, AnswerServer);
        _client.Server.SetCompilerOptionsForInferredProjects(compilerOptions);
    }

    /// <summary>Go: <c>(*FourslashTest).handleServerRequest</c>. The preferences are the defaults until a test changes them.</summary>
    private static ResponseMessage? AnswerServer(RequestMessage request)
    {
        if (request.Method == Method.WorkspaceConfiguration) return ResponseMessage.Success<LspAnyArray>(request.ID, new object?[4]);
        if (request.Method == Method.ClientRegisterCapability || request.Method == Method.ClientUnregisterCapability) return ResponseMessage.Success(request.ID, default(Null));
        return null;
    }

    public (TResult result, ResponseError? error) SendRequest<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
    {
        if (info.Method != Method.Initialize && !RequestHandlers.Has(info.Method)) throw new NotImplementedException(InProcessClient.NotPorted(info.Method));
        (TResult result, ResponseError? error) = _client.SendRequest(info, @params);
        // A NotImplementedException in the server.
        if (error is not null && error.Message.IndexOf(": port: ", StringComparison.Ordinal) is >= 0 and var port) throw new NotImplementedException(error.Message[(port + 2)..]);
        return (result, error);
    }

    public void SendNotification<TParams>(NotificationInfo<TParams> info, TParams @params) where TParams : ILspValue<TParams>
    {
        _client.SendNotification(info, @params);
        if (info.Method == Method.Initialized) _client.Server.InitComplete.WaitAsync(LspClient.Patience).GetAwaiter().GetResult();
    }

    /// <summary>Tests with several sessions end each of them, and then all are disposed once more.</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        if (_client.ServerResult.IsCompleted) throw new InvalidOperationException($"the server ended before the test did: {_client.ServerResult.Result}\n{_stderr}");
        if (_client.ShutDown() is { } err) throw new InvalidOperationException($"the server ended with an error: {err}\n{_stderr}");
        _client.Dispose();
    }
}

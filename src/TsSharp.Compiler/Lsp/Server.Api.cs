// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.JsonRpc;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

public sealed partial class Server
{
    /// <summary>The clients of the API that share this server's project system, by the ids of their sessions.</summary>
    private readonly ConcurrentDictionary<string, ApiConnection> _apiConnections = new();

    /// <summary>
    /// Offers a session of the API at a pipe or socket, to one client. It works with the snapshots of this server, and lasts
    /// until its client goes, or the server shuts down.
    /// </summary>
    private (InitializeAPISessionResult? result, Exception? err) InitializeApiSession(Projects.Session session, InitializeAPISessionParams @params)
    {
        // The name matters on Windows only: elsewhere, the socket is in a new directory.
        (PipeTransport? transport, Exception? err) = @params.Pipe is { Length: > 0 } pipe
            ? IpcUtil.NewPipeTransport(pipe)
            : IpcUtil.NewPrivatePipeTransport($"typescript-api-{DateTime.UtcNow.Ticks:x}-{BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)):x}");
        if (err is not null) return (null, GoErrors.Errorf("failed to create API transport: " + err.Message, err));

        var connection = new ApiConnection(this, Api.Session.NewLSPSession(session, null), transport!);
        _apiConnections[connection.ID] = connection;
        connection.Start();
        return (new InitializeAPISessionResult { SessionId = connection.ID, Pipe = transport!.Path() }, null);
    }

    /// <param name="waits">Whether to wait until requests that are running have ended.</param>
    private void CloseApiConnections(bool waits)
    {
        foreach (ApiConnection connection in _apiConnections.Values) connection.Stop();
        if (!waits) return;
        foreach (ApiConnection connection in _apiConnections.Values) connection.Join();
    }

    private sealed class ApiConnection
    {
        private readonly Server _server;
        private readonly Api.Session _session;
        private readonly PipeTransport _transport;
        private readonly Context _context;
        private readonly Action _cancel;
        private readonly Thread _thread;
        private readonly Lock _lock = new();
        private IGoReadWriteCloser? _stream;
        private bool _isStopped;

        public ApiConnection(Server server, Api.Session session, PipeTransport transport)
        {
            _server = server;
            _session = session;
            _transport = transport;
            (_context, _cancel) = Context.WithCancel(server._background);
            _thread = new Thread(Run) { IsBackground = true, Name = "api" };
        }

        public string ID => _session.ID();

        public void Start() => _thread.Start();

        public void Join() => _thread.Join();

        public void Stop()
        {
            lock (_lock)
            {
                if (_isStopped) return;
                _isStopped = true;
                _cancel();
                _transport.Close();
                _stream?.Close();
            }
        }

        private void Run()
        {
            try
            {
                Exception? err = Serve();
                if (err is not null) _server._logger.Error($"API session {ID}: {err.Message}");
            }
            catch (Exception ex)
            {
                _server._logger.Error($"API session {ID}: panic: {ex}");
            }
            finally
            {
                _cancel();
                _stream?.Close();
                _session.Close();
                _server._apiConnections.TryRemove(ID, out _);
            }
        }

        private Exception? Serve()
        {
            (IGoReadWriteCloser? stream, Exception? err) = _transport.Accept();
            _transport.Close();
            if (err is not null) return GoErrors.Errorf("failed to accept connection: " + err.Message, err);
            lock (_lock)
            {
                if (_isStopped)
                {
                    stream!.Close();
                    return null;
                }
                _stream = stream;
            }
            AsyncConn conn = IpcUtil.NewAsyncConnWithProtocol(stream, IpcUtil.NewJSONRPCProtocol(stream!), _session, Dispatch);
            _session.SetConnection(conn);
            return conn.Run(_context);
        }

        /// <summary>
        /// A request of the API may check a whole program, like one of an editor, and the server is as little idle meanwhile.
        /// </summary>
        private void Dispatch(Action request)
        {
            HeapTrimmer? trimmer = _server._heapTrimmer;
            if (trimmer is null)
            {
                _server._requestThreads.Run(request);
                return;
            }
            trimmer.Begin();
            try
            {
                _server._requestThreads.Run(() =>
                {
                    try
                    {
                        request();
                    }
                    finally
                    {
                        trimmer.End();
                    }
                });
            }
            catch
            {
                trimmer.End(); // It did not start.
                throw;
            }
        }
    }
}

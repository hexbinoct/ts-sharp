// Ported from TypeScript v7.1.2: tsc/internal/lsp/logger.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;

namespace TsSharp.Lsp;

/// <summary>Logs with <c>window/logMessage</c>, or to stderr before the client has introduced itself.</summary>
internal sealed class ServerLogger(Server server) : Logger
{
    private volatile int _verbosity = (int)LogVerbosity.Info;

    private LogVerbosity Verbosity => (LogVerbosity)_verbosity;

    /// <summary>
    /// maxVerbosityForMessageType returns the least-verbose log level at which
    /// messages of the given LSP MessageType should still be sent.
    /// </summary>
    private static LogVerbosity maxVerbosityForMessageType(MessageType type) => type switch
    {
        MessageType.Error => LogVerbosity.Error,
        MessageType.Warning => LogVerbosity.Warning,
        MessageType.Debug => LogVerbosity.Debug,
        _ => LogVerbosity.Info,
    };

    /// <summary>isValidLogVerbosity reports whether v is one of the defined LogVerbosity values.</summary>
    internal static bool isValidLogVerbosity(LogVerbosity v) => v is >= LogVerbosity.Off and <= LogVerbosity.Error;

    private void Send(MessageType type, string message)
    {
        // Don't send messages that the client will filter out anyway.
        if (server.IsInitializeReceived && (Verbosity == LogVerbosity.Off || Verbosity > maxVerbosityForMessageType(type))) return;
        if (!server.IsInitializeReceived || !server.SendNotification(Methods.WindowLogMessageInfo, new LogMessageParams { Type = type, Message = message }))
        {
            server.WriteToStderr(message);
        }
    }

    public void Error(string msg) => Send(MessageType.Error, msg);

    public void Warn(string msg) => Send(MessageType.Warning, msg);

    public void Info(string msg) => Send(MessageType.Info, msg);

    public void Log(string msg) => Send(MessageType.Info, msg);

    public Logger? Verbose() => IsVerbose() ? this : null;

    public bool IsVerbose() => Verbosity is >= LogVerbosity.Trace and <= LogVerbosity.Debug;

    public void SetVerbose(bool verbose) => SetVerbosity(verbose ? LogVerbosity.Debug : LogVerbosity.Info);

    public bool IsTracing() => Verbosity == LogVerbosity.Trace;

    public void SetVerbosity(LogVerbosity verbosity) => _verbosity = (int)verbosity;
}

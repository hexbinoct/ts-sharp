// Ported from TypeScript v7.1.2: tsc/internal/ipc/conn.go, protocol.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.JsonRpc;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Ipc;

/// <summary>Handler processes incoming API requests and notifications.</summary>
public interface Handler
{
    /// <summary>HandleRequest handles an incoming request and returns a result or error.</summary>
    (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params);

    /// <summary>HandleNotification handles an incoming notification.</summary>
    Exception? HandleNotification(Context ctx, string method, JsonValue @params);
}

/// <summary>Conn represents a bidirectional connection for API communication.</summary>
public interface Conn
{
    /// <summary>Run starts processing messages on the connection. It blocks until the context is cancelled or an error occurs.</summary>
    Exception? Run(Context ctx);

    /// <summary>Call sends a request to the client and waits for a response.</summary>
    (JsonValue result, Exception? err) Call(Context ctx, string method, object? @params);

    /// <summary>Notify sends a notification to the client (no response expected).</summary>
    Exception? Notify(Context ctx, string method, object? @params);
}

/// <summary>Protocol defines the interface for reading and writing API messages.</summary>
public interface Protocol
{
    /// <summary>ReadMessage reads the next message from the connection.</summary>
    (Message? msg, Exception? err) ReadMessage();

    /// <summary>WriteRequest writes a request message.</summary>
    Exception? WriteRequest(ID? id, string method, object? @params);

    /// <summary>WriteNotification writes a notification message (no ID).</summary>
    Exception? WriteNotification(string method, object? @params);

    /// <summary>WriteResponse writes a successful response.</summary>
    Exception? WriteResponse(ID? id, object? result);

    /// <summary>WriteError writes an error response.</summary>
    Exception? WriteError(ID? id, ResponseError? err);
}

public static partial class IpcUtil
{
    /// <summary>Go: <c>ipc.ErrConnClosed</c>.</summary>
    public static readonly Exception ErrConnClosed = GoErrors.New("ipc: connection closed");

    /// <summary>Go: <c>ipc.ErrRequestTimeout</c>.</summary>
    public static readonly Exception ErrRequestTimeout = GoErrors.New("ipc: request timeout");

    /// <summary>UnmarshalParams is a helper to unmarshal params into a typed struct (null when params is empty).</summary>
    public static (T? value, Exception? err) UnmarshalParams<T>(JsonValue @params) where T : class, UnmarshalerFrom, new()
    {
        if (@params.Len() == 0)
        {
            return (null, null);
        }
        var v = new T();
        Exception? err = JsonUtil.Unmarshal(@params.Text!, v);
        if (err is not null)
        {
            return (null, err);
        }
        return (v, null);
    }
}

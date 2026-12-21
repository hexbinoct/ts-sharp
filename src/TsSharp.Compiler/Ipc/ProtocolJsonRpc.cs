// Ported from TypeScript v7.1.2: tsc/internal/ipc/protocol_jsonrpc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.JsonRpc;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Ipc;

/// <summary>
/// JSONRPCProtocol implements the Protocol interface using JSON-RPC 2.0 with the LSP base protocol framing
/// (Content-Length headers).
/// </summary>
public sealed class JSONRPCProtocol : Protocol
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Reader reader;
    private readonly Writer writer;

    internal JSONRPCProtocol(Reader reader, Writer writer)
    {
        this.reader = reader;
        this.writer = writer;
    }

    /// <summary>ReadMessage implements Protocol.</summary>
    public (Message? msg, Exception? err) ReadMessage()
    {
        var (data, err) = reader.Read();
        if (err is not null)
        {
            return (null, err);
        }

        string text;
        try
        {
            text = s_strictUtf8.GetString(data!);
        }
        catch (ArgumentException)
        {
            return (null, GoErrors.New("jsontext: invalid UTF-8"));
        }
        var msg = new Message();
        err = JsonUtil.Unmarshal(text, msg);
        if (err is not null)
        {
            return (null, err);
        }

        return (msg, null);
    }

    private Exception? Write(object msg)
    {
        var (data, err) = JsonUtil.Marshal(msg);
        if (err is not null)
        {
            return err;
        }
        return writer.Write(Encoding.UTF8.GetBytes(data));
    }

    /// <summary>WriteRequest implements Protocol.</summary>
    public Exception? WriteRequest(ID? id, string method, object? @params) =>
        Write(new RequestMessage { ID = id, Method = method, Params = @params });

    /// <summary>WriteNotification implements Protocol.</summary>
    public Exception? WriteNotification(string method, object? @params) =>
        Write(new RequestMessage { Method = method, Params = @params });

    /// <summary>WriteResponse implements Protocol.</summary>
    public Exception? WriteResponse(ID? id, object? result)
    {
        result ??= new JsonValue("null");
        return Write(new ResponseMessage { ID = id, Result = result });
    }

    /// <summary>WriteError implements Protocol.</summary>
    public Exception? WriteError(ID? id, ResponseError? respErr) =>
        Write(new ResponseMessage { ID = id, Error = respErr });
}

public static partial class IpcUtil
{
    /// <summary>NewJSONRPCProtocol creates a new JSON-RPC protocol handler.</summary>
    public static JSONRPCProtocol NewJSONRPCProtocol(IGoReadWriter rw) =>
        new(JsonRpcUtil.NewReader(rw), JsonRpcUtil.NewWriter(rw));
}

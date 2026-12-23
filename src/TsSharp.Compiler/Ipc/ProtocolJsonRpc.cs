// Ported from TypeScript v7.1.2: tsc/internal/ipc/protocol_jsonrpc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.JsonRpc;
using TsSharp.Lsp.LsProto;
using ID = TsSharp.JsonRpc.ID;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Ipc;

/// <summary>
/// JSONRPCProtocol implements the Protocol interface using JSON-RPC 2.0 with the LSP base protocol framing
/// (Content-Length headers).
/// </summary>
public sealed class JSONRPCProtocol : Protocol
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>A buffer that grew beyond this is not kept for the next message.</summary>
    private const int LargestKeptBuffer = 1 << 20;

    private readonly Reader reader;
    private readonly Writer writer;
    private LspWriter _json = new(4096);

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

        // Almost every message is well-formed, and read in place. The others are read again for the error.
        if (ReadInPlace(data!) is { } read)
        {
            return (read, null);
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

    private static ReadOnlySpan<byte> Fields =>
        "\u0001\u0000\u0000\u0007jsonrpc\u0000\u0006method\u0000\u0002id\u0000\u0006params\u0000\u0006result\u0000\u0005error"u8;

    /// <summary>The message, with params or a result that share the memory of <paramref name="json"/>. Null if there is anything wrong or unusual.</summary>
    private static Message? ReadInPlace(ReadOnlyMemory<byte> json)
    {
        var r = new LspReader(json.Span);
        if (r.PeekKind() != JsonKind.BeginObject)
        {
            return null;
        }
        var msg = new Message();
        try
        {
            LspObject o = r.BeginObject(Fields, "jsonrpc.Message");
            while (r.NextField(Fields, ref o) is >= 0 and var field)
            {
                switch (field)
                {
                    case 0:
                        r.ReadVersion();
                        break;
                    case 1:
                        msg.Method = r.ReadString();
                        break;
                    case 2:
                        msg.ID = r.TryNull() ? null : r.PeekKind() == JsonKind.String ? JsonRpcUtil.NewIDString(r.ReadString()) : JsonRpcUtil.NewIDInt(r.ReadInt32());
                        break;
                    case 3:
                        msg.Params = new JsonValue(json[r.SkipBuffered()]);
                        break;
                    case 4:
                        msg.Result = new JsonValue(json[r.SkipBuffered()]);
                        break;
                    default:
                        return null;
                }
            }
            r.ReadEnd();
            return msg;
        }
        catch (LspJsonError)
        {
            return null;
        }
    }

    /// <summary>Go: <c>json.Marshal</c> of a <c>RequestMessage</c> or a <c>ResponseMessage</c>, then <c>Write</c>.</summary>
    private Exception? Write(ID? id, string? method, ReadOnlySpan<byte> name, object? value)
    {
        LspWriter w = _json;
        w.Clear();
        try
        {
            w.BeginMessage(id, isResponse: false);
            if (method is not null)
            {
                w.Name("\"method\":"u8);
                w.String(method);
            }
            if (value is not null)
            {
                w.Name(name);
                w.Any(value);
            }
            w.EndObject();
        }
        catch (Exception e) when (e is JsonError or LspJsonError)
        {
            return e;
        }
        Exception? err = writer.Write(w.Written);
        if (w.Length > LargestKeptBuffer)
        {
            _json = new LspWriter(4096);
        }
        return err;
    }

    /// <summary>WriteRequest implements Protocol.</summary>
    public Exception? WriteRequest(ID? id, string method, object? @params) =>
        Write(id, method, "\"params\":"u8, @params);

    /// <summary>WriteNotification implements Protocol.</summary>
    public Exception? WriteNotification(string method, object? @params) =>
        Write(null, method, "\"params\":"u8, @params);

    /// <summary>WriteResponse implements Protocol.</summary>
    public Exception? WriteResponse(ID? id, object? result) => Write(id, null, "\"result\":"u8, result ?? new JsonValue("null"));

    /// <summary>WriteError implements Protocol.</summary>
    public Exception? WriteError(ID? id, ResponseError? respErr) =>
        Write(id, null, "\"error\":"u8, respErr);
}

public static partial class IpcUtil
{
    /// <summary>NewJSONRPCProtocol creates a new JSON-RPC protocol handler.</summary>
    public static JSONRPCProtocol NewJSONRPCProtocol(IGoReadWriter rw) =>
        new(JsonRpcUtil.NewReader(rw), JsonRpcUtil.NewWriter(rw));
}

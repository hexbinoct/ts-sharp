// Ported from TypeScript v7.1.2: tsc/internal/lsp/lsproto/jsonrpc.go, and UnmarshalParams of lsp.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.JsonRpc;

namespace TsSharp.Lsp.LsProto;

/// <summary>A JSON-RPC message of the protocol. An incoming one keeps its params or result as <see cref="RawJson"/>.</summary>
public sealed class Message : ILspWritable
{
    private readonly ILspWritable _message;

    public MessageKind Kind { get; }

    internal Message(MessageKind kind, ILspWritable message) => (Kind, _message) = (kind, message);

    public RequestMessage AsRequest() => (RequestMessage)_message;

    public ResponseMessage AsResponse() => (ResponseMessage)_message;

    public void Write(LspWriter w) => _message.Write(w);

    /// <summary>
    /// Reads a message whose params and result, not decoded yet, share the memory of <paramref name="json"/>: which
    /// type they have depends on the method, or on the request.
    /// </summary>
    public static (Message? message, Exception? err) Unmarshal(ReadOnlyMemory<byte> json)
    {
        (Envelope e, Exception? err) = Envelope.Unmarshal(json, "lsproto.Message");
        if (err is not null)
        {
            return (null, err);
        }
        return (e.ID is not null && e.Method == default
            ? new Message(MessageKind.Response, new ResponseMessage { ID = e.ID, Result = e.Result, Error = e.Error })
            : new RequestMessage { ID = e.ID, Method = e.Method, Params = e.Params.IsEmpty ? null : e.Params }.Message(), null);
    }

    /// <summary>The union of all kinds of messages.</summary>
    internal struct Envelope
    {
        public ID? ID;
        public Method Method;
        public RawJson Params;
        public RawJson Result;
        public ResponseError? Error;

        private static ReadOnlySpan<byte> Fields =>
            "\u0001\u0000\u0000\u0007jsonrpc\u0000\u0006method\u0000\u0002id\u0000\u0006params\u0000\u0006result\u0000\u0005error"u8;

        private static ReadOnlySpan<byte> ErrorFields => "\u0001\u0000\u0000\u0004code\u0000\u0007message\u0000\u0004data"u8;

        public static (Envelope e, Exception? err) Unmarshal(ReadOnlyMemory<byte> json, string goType)
        {
            var r = new LspReader(json.Span);
            int start = json.Span.IndexOfAnyExcept(" \n\r\t"u8);
            try
            {
                Envelope e = Read(start > 0 ? json[start..] : json, out int end);
                r.SkipTo(Math.Max(start, 0) + end);
                r.ReadEnd();
                return (e, null);
            }
            catch (LspJsonError err)
            {
                return (default, Describe(json.Span, err, start, goType));
            }
        }

        /// <summary>
        /// Go checks the syntax of the whole message before it calls UnmarshalJSON, so a syntax error is one of the text
        /// and only the others make an invalid request.
        /// </summary>
        private static Exception Describe(ReadOnlySpan<byte> json, LspJsonError err, int start, string goType)
        {
            try
            {
                var r = new LspReader(json);
                r.SkipBuffered();
                if (err.IsTrailing)
                {
                    return err;
                }
            }
            catch (LspJsonError syntax)
            {
                return syntax;
            }
            string text = $"json: cannot unmarshal{LspReader.JsonKindText(json[start])} into Go {goType}{(start > 0 ? " after offset " + start : "")}: {LspErrorCode.InvalidRequest.Message}: {err.Message}";
            return GoErrors.Errorf(text, LspErrorCode.InvalidRequest, err);
        }

        private static Envelope Read(ReadOnlyMemory<byte> json, out int end)
        {
            var e = new Envelope();
            var r = new LspReader(json.Span);
            if (!r.TryNull())
            {
                LspObject o = r.BeginObject(Fields, "struct");
                while (r.NextField(Fields, ref o) is >= 0 and var field)
                {
                    switch (field)
                    {
                        case 0:
                            r.ReadVersion();
                            break;
                        case 1:
                            e.Method = Method.Read(ref r);
                            break;
                        case 2:
                            e.ID = r.TryNull() ? null : ReadID(ref r);
                            break;
                        case 3:
                            e.Params = new RawJson(json[r.SkipBuffered()]);
                            break;
                        case 4:
                            e.Result = new RawJson(json[r.SkipBuffered()]);
                            break;
                        case 5:
                            e.Error = r.TryNull() ? null : ReadError(ref r);
                            break;
                    }
                }
            }
            end = r.Position;
            return e;
        }

        private static ID ReadID(ref LspReader r)
        {
            LspReader s = r.ReadBuffered();
            return s.PeekKind() == JsonKind.String ? JsonRpcUtil.NewIDString(s.ReadString()) : JsonRpcUtil.NewIDInt(s.ReadInt32());
        }

        private static ResponseError ReadError(ref LspReader r)
        {
            var error = new ResponseError();
            LspObject o = r.BeginObject(ErrorFields, "jsonrpc.ResponseError");
            while (r.NextField(ErrorFields, ref o) is >= 0 and var field)
            {
                switch (field)
                {
                    case 0:
                        error.Code = r.ReadInt32();
                        break;
                    case 1:
                        error.Message = r.ReadString();
                        break;
                    case 2:
                        error.Data = r.ReadAny();
                        break;
                }
            }
            return error;
        }
    }
}

/// <summary>A request, or without an <see cref="ID"/> a notification.</summary>
public sealed class RequestMessage : ILspWritable
{
    public ID? ID;
    public Method Method;

    /// <summary>The params to send, or the <see cref="RawJson"/> that was received; null if there are none.</summary>
    public ILspWritable? Params;

    public Message Message() => new(ID is null ? MessageKind.Notification : MessageKind.Request, this);

    public static (RequestMessage? message, Exception? err) Unmarshal(ReadOnlyMemory<byte> json)
    {
        (Message.Envelope e, Exception? err) = LsProto.Message.Envelope.Unmarshal(json, "lsproto.RequestMessage");
        return err is null ? (new RequestMessage { ID = e.ID, Method = e.Method, Params = e.Params.IsEmpty ? null : e.Params }, null) : (null, err);
    }

    public void Write(LspWriter w)
    {
        w.BeginMessage(ID, isResponse: false);
        w.Name("\"method\":"u8);
        Method.Write(w);
        w.Optional("\"params\":"u8, Params);
        w.EndObject();
    }

    /// <summary>
    /// UnmarshalParams decodes the params of an inbound request or notification message into the requested type. Inbound
    /// messages store their params as <see cref="RawJson"/> (see <see cref="Message.Unmarshal"/>); decoding is deferred
    /// to the point of dispatch so that param types for methods the server never handles are not forced into the binary.
    ///
    /// A <see cref="NoParams"/> method must be given no params; every other method must be given params as an object or
    /// array. A violation returns <see cref="LspErrorCode.InvalidParams"/>.
    /// </summary>
    public (T value, Exception? err) UnmarshalParams<T>() where T : ILspValue<T>
    {
        RawJson raw = default;
        if (Params is not null)
        {
            if (Params is not RawJson received)
            {
                return (default!, LspErrorCode.InvalidParams.Wrap("unexpected params type " + Params.GetType().Name));
            }
            raw = received;
        }
        if (typeof(T) == typeof(NoParams))
        {
            return (default!, raw.IsEmpty ? null : LspErrorCode.InvalidParams.Wrap("expected no params, got " + raw));
        }
        // The base protocol defines params as `array | object`; reject anything else (absent, null, or a scalar).
        if (new LspReader(raw.Json.Span).PeekKind() is not (JsonKind.BeginObject or JsonKind.BeginArray))
        {
            return (default!, LspErrorCode.InvalidParams.Wrap("params must be an object or array"));
        }
        (T value, Exception? err) = LspJson.Unmarshal<T>(raw.Json.Span);
        return err is null ? (value, null) : (default!, LspErrorCode.InvalidParams.Wrap(err.Message, err));
    }
}

/// <summary>The answer to a request.</summary>
public sealed class ResponseMessage : ILspWritable
{
    public ID? ID;

    /// <summary>
    /// The result to send, or the <see cref="RawJson"/> that was received. Null leaves it out, so a result that is the
    /// JSON null, such as a class that is null, has to be <see cref="Null"/>: <see cref="Success"/> does that.
    /// </summary>
    public ILspWritable? Result;

    public ResponseError? Error;

    /// <summary>The response to a request that did not fail.</summary>
    public static ResponseMessage Success<T>(ID? id, T result) where T : ILspValue<T> => new() { ID = id, Result = result is null ? default(Null) : result };

    public Message Message() => new(MessageKind.Response, this);

    public void Write(LspWriter w)
    {
        w.BeginMessage(ID, isResponse: true);
        w.Optional("\"result\":"u8, Result);
        if (Error is not null)
        {
            w.Name("\"error\":"u8);
            w.BeginObject();
            w.Name("\"code\":"u8);
            w.Integer(Error.Code);
            w.Name("\"message\":"u8);
            w.String(Error.Message);
            if (Error.Data is not null)
            {
                w.Name("\"data\":"u8);
                w.Any(Error.Data);
            }
            w.EndObject();
        }
        w.EndObject();
    }
}

public static partial class LsProtoUtil
{
    /// <summary>
    /// NewID creates an ID from an IntegerOrString value. This wrapper exists because lsproto has its own
    /// IntegerOrString type.
    /// </summary>
    public static ID NewID(IntegerOrString rawValue) =>
        rawValue.String is { } text ? JsonRpcUtil.NewIDString(text) : JsonRpcUtil.NewIDInt(rawValue.Integer!.Value);
}

public ref partial struct LspReader
{
    internal readonly int Position => _end;

    internal void SkipTo(int position) => _end = position;

    /// <summary>Reads past the next value, which Go keeps as <c>json.Value</c>, and says where it is.</summary>
    internal System.Range SkipBuffered()
    {
        int start = _next;
        _end = Skip(start, buffered: true);
        return start.._end;
    }

    /// <summary>Go: <c>JSONRPCVersion.UnmarshalJSON</c>.</summary>
    internal void ReadVersion()
    {
        int start = _next;
        if (!_data[SkipBuffered()].SequenceEqual("\"2.0\""u8))
        {
            throw Semantic(JsonKindText(_data[start]), "jsonrpc.JSONRPCVersion", JsonRpcUtil.ErrInvalidJSONRPCVersion.Message, Where.Previous, start);
        }
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/api/protocol_msgpack.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using TsSharp.Api.Encoder;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.JsonRpc;
using TsSharp.Lsp.LsProto;
using ID = TsSharp.JsonRpc.ID;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Api;

/// <summary>MessageType represents the type of message in the msgpack protocol.</summary>
public enum MessageType : byte
{
    Unknown,
    Request,
    CallResponse,
    CallError,
    Response,
    Error,
    Call,
}

/// <summary>TupleTransport carries [MessageType, method, payload] tuples between the server and a client.</summary>
public interface TupleTransport
{
    (MessageType msgType, string method, byte[] payload, Exception? err) ReadTuple();

    Exception? WriteTuple(MessageType msgType, string method, ReadOnlySpan<byte> payload);

    /// <summary>A tuple whose payload is a syntax tree. A transport that takes pieces need not bring them together first.</summary>
    Exception? WriteTuple(MessageType msgType, string method, EncodedTree payload) => WriteTuple(msgType, method, payload.ToArray());
}

/// <summary>Bytes as the result of a request: as they are, or in base64 where only JSON goes. Go: <c>RawBinary</c>.</summary>
public sealed class RawBinary(ReadOnlyMemory<byte> bytes) : ILspWritable
{
    public ReadOnlyMemory<byte> Bytes => bytes;

    public void Write(LspWriter w)
    {
        w.Raw("\""u8);
        w.Base64(bytes.Span);
        w.Raw("\""u8);
    }
}

/// <summary>
/// TupleProtocol implements the Protocol interface over [MessageType, method, payload] tuples. Requests and responses are
/// matched by method name. The connection reads and writes one message at a time.
/// </summary>
public sealed class TupleProtocol(TupleTransport transport) : Protocol
{
    private const int LargestKeptBuffer = 1 << 20;

    private LspWriter _writer = new(4096);

    /// <summary>Go: <c>NewMessagePackProtocol</c>.</summary>
    public static TupleProtocol MessagePack(IGoReadWriter rw) => new(new MessagePackTransport(rw));

    public (Message? msg, Exception? err) ReadMessage()
    {
        (MessageType type, string method, byte[] payload, Exception? err) = transport.ReadTuple();
        if (err is not null)
        {
            return (null, err);
        }
        // The method stands for the ID that this protocol has not. A response must have no method, to be one.
        ID id = JsonRpcUtil.NewIDString(method);
        return type switch
        {
            MessageType.Request => (new Message { ID = id, Method = method, Params = new JsonValue(payload) }, null),
            MessageType.CallResponse => (new Message { ID = id, Result = new JsonValue(payload) }, null),
            MessageType.CallError => (new Message { ID = id, Error = new ResponseError { Code = JsonRpcUtil.CodeInternalError, Message = Encoding.UTF8.GetString(payload) } }, null),
            _ => (null, GoErrors.New($"unexpected message type: {(int)type}")),
        };
    }

    public Exception? WriteRequest(ID? id, string method, object? @params) => WriteJson(MessageType.Call, method, @params);

    /// <summary>The protocol doesn't distinguish notifications from calls.</summary>
    public Exception? WriteNotification(string method, object? @params) => WriteJson(MessageType.Call, method, @params);

    public Exception? WriteResponse(ID? id, object? result)
    {
        string method = id?.String() ?? "";
        switch (result)
        {
            case RawBinary raw:
                return transport.WriteTuple(MessageType.Response, method, raw.Bytes.Span);
            case SourceFileResponse { Tree: null }:
                return transport.WriteTuple(MessageType.Response, method, []);
            case SourceFileResponse { Tree: { } tree }:
                using (tree)
                {
                    return transport.WriteTuple(MessageType.Response, method, tree);
                }
            default:
                return WriteJson(MessageType.Response, method, result);
        }
    }

    public Exception? WriteError(ID? id, ResponseError? err) => transport.WriteTuple(MessageType.Error, id?.String() ?? "", Encoding.UTF8.GetBytes(err!.Message));

    private Exception? WriteJson(MessageType type, string method, object? value)
    {
        LspWriter w = _writer;
        w.Clear();
        try
        {
            w.Any(value);
        }
        catch (Exception e) when (e is JsonError or LspJsonError)
        {
            return e;
        }
        Exception? err = transport.WriteTuple(type, method, w.Written);
        if (w.Length > LargestKeptBuffer)
        {
            _writer = new LspWriter(4096);
        }
        return err;
    }
}

/// <summary>Frames tuples as fixed three-element MessagePack arrays.</summary>
internal sealed class MessagePackTransport(IGoReadWriter rw) : TupleTransport
{
    private const byte FixedArray3 = 0x93;
    private const byte Bin8 = 0xC4;
    private const byte Bin16 = 0xC5;
    private const byte Bin32 = 0xC6;
    private const byte U8 = 0xCC;

    private readonly BufioReader _reader = new(rw);
    private readonly BufioWriter _writer = new(rw);

    public (MessageType msgType, string method, byte[] payload, Exception? err) ReadTuple()
    {
        (byte b, Exception? err) = ReadByte();
        if (err is null && b != FixedArray3)
        {
            err = Invalid($"expected fixed 3-element array (0x93), received: 0x{b:x2}");
        }
        if (err is not null)
        {
            return Failed(err);
        }

        // The type is a positive fixint (0x00-0x7F) or a uint8 (0xCC and the value).
        (b, err) = ReadByte();
        if (err is null && b == U8)
        {
            (b, err) = ReadByte();
        }
        else if (err is null && b > 0x7F)
        {
            err = Invalid($"expected positive fixint or uint8 marker, received: 0x{b:x2}");
        }
        if (err is null && b is < (byte)MessageType.Request or > (byte)MessageType.Call)
        {
            err = Invalid($"unknown message type: {b}");
        }
        if (err is not null)
        {
            return Failed(err);
        }

        (byte[] method, err) = ReadBin();
        if (err is not null)
        {
            return Failed(err);
        }
        (byte[] payload, err) = ReadBin();
        return err is not null ? Failed(err) : ((MessageType)b, Encoding.UTF8.GetString(method), payload, null);
    }

    private static (MessageType, string, byte[], Exception?) Failed(Exception err) => (MessageType.Unknown, "", [], err);

    private static Exception Invalid(string message) => GoErrors.Errorf(Session.ErrInvalidRequest.Message + ": " + message, Session.ErrInvalidRequest);

    private (byte value, Exception? err) ReadByte()
    {
        byte b = 0;
        (_, Exception? err) = GoIo.ReadFull(_reader, new Span<byte>(ref b));
        return (b, err);
    }

    private (byte[] bytes, Exception? err) ReadBin()
    {
        (byte marker, Exception? err) = ReadByte();
        if (err is not null)
        {
            return ([], err);
        }
        int width = marker switch { Bin8 => 1, Bin16 => 2, Bin32 => 4, _ => 0 };
        if (width == 0)
        {
            return ([], Invalid($"expected binary data (0xc4-0xc6), received: 0x{marker:x2}"));
        }
        Span<byte> size = stackalloc byte[4];
        size.Clear();
        (_, err) = GoIo.ReadFull(_reader, size[(4 - width)..]);
        if (err is not null)
        {
            return ([], err);
        }
        uint length = BinaryPrimitives.ReadUInt32BigEndian(size);
        if (length > Array.MaxLength)
        {
            return ([], GoIo.ErrUnexpectedEOF);
        }
        byte[] bytes = length == 0 ? [] : GC.AllocateUninitializedArray<byte>((int)length);
        (_, err) = GoIo.ReadFull(_reader, bytes);
        return (bytes, err);
    }

    public Exception? WriteTuple(MessageType msgType, string method, ReadOnlySpan<byte> payload)
    {
        WriteHead(msgType, method, payload.Length);
        _writer.Write(payload);
        return _writer.Flush();
    }

    public Exception? WriteTuple(MessageType msgType, string method, EncodedTree payload)
    {
        WriteHead(msgType, method, payload.Length);
        payload.WriteTo(new WriterStream(_writer));
        return _writer.Flush();
    }

    /// <summary>What goes before the bytes of the payload. (The buffered writer keeps an error for the end.)</summary>
    private void WriteHead(MessageType msgType, string method, long payload)
    {
        _writer.Write([FixedArray3, (byte)msgType]);
        byte[] name = Encoding.UTF8.GetBytes(method);
        WriteBinHead(name.Length);
        _writer.Write(name);
        WriteBinHead(payload);
    }

    private void WriteBinHead(long length)
    {
        Span<byte> head = stackalloc byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(head[1..], checked((uint)length));
        int width = length < 256 ? 1 : length < 1 << 16 ? 2 : 4;
        head = head[(4 - width)..];
        head[0] = width switch { 1 => Bin8, 2 => Bin16, _ => Bin32 };
        _writer.Write(head);
    }

    private sealed class WriterStream(BufioWriter writer) : Stream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => writer.Write(buffer);

        public override void Write(byte[] buffer, int offset, int count) => writer.Write(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

// Tests for the port of tsc/internal/jsonrpc (the Go package has no tests of its own; these check the framing and
// the JSON shapes Go's reflection produces for its structs).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.JsonRpc;
using Xunit;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.Tests.JsonRpc;

public sealed class JsonRpcTests
{
    private sealed class bytesReader(byte[] data) : IGoReader
    {
        private int pos;

        public (int n, Exception? err) Read(Span<byte> p)
        {
            if (pos >= data.Length)
            {
                return (0, GoIo.EOF);
            }
            int n = Math.Min(p.Length, data.Length - pos);
            data.AsSpan(pos, n).CopyTo(p);
            pos += n;
            return (n, null);
        }
    }

    private sealed class bytesWriter : IGoWriter
    {
        public readonly StringBuilder sb = new();

        public (int n, Exception? err) Write(ReadOnlySpan<byte> p)
        {
            sb.Append(Encoding.UTF8.GetString(p));
            return (p.Length, null);
        }
    }

    private static Reader R(string s) => JsonRpcUtil.NewReader(new bytesReader(Encoding.UTF8.GetBytes(s)));

    [Fact]
    public void ReadsFramedMessages()
    {
        Reader r = R("Content-Length: 2\r\nOther: x\r\n\r\n{}Content-Length: 3\r\n\r\n[1]");
        var (data, err) = r.Read();
        Assert.Null(err);
        Assert.Equal("{}", Encoding.UTF8.GetString(data!));
        (data, err) = r.Read();
        Assert.Null(err);
        Assert.Equal("[1]", Encoding.UTF8.GetString(data!));
        (_, err) = r.Read();
        Assert.Same(GoIo.EOF, err);
    }

    [Fact]
    public void RejectsBadHeaders()
    {
        var (_, err) = R("oops\n").Read();
        Assert.True(GoErrors.Is(err, JsonRpcUtil.ErrInvalidHeader));
        Assert.Equal("jsonrpc: invalid header: \"oops\\n\"", err!.Message);

        (_, err) = R("Content-Length: x\r\n\r\n").Read();
        Assert.True(GoErrors.Is(err, JsonRpcUtil.ErrInvalidContentLength));
        Assert.Equal("jsonrpc: invalid content length: parse error: strconv.ParseInt: parsing \"x\": invalid syntax", err!.Message);

        (_, err) = R("Content-Length: -1\r\n\r\n").Read();
        Assert.Equal("jsonrpc: invalid content length: negative value -1", err!.Message);

        (_, err) = R("\r\n").Read();
        Assert.Same(JsonRpcUtil.ErrNoContentLength, err);

        (_, err) = R("Content-Length: 5\r\n\r\nab").Read();
        Assert.True(GoErrors.Is(err, GoIo.ErrUnexpectedEOF));
        Assert.Equal("jsonrpc: read content: unexpected EOF", err!.Message);
    }

    [Fact]
    public void WritesContentLengthFraming()
    {
        var w = new bytesWriter();
        Writer writer = JsonRpcUtil.NewWriter(w);
        Assert.Null(writer.Write(Encoding.UTF8.GetBytes("{\"a\":\"é\"}")));
        Assert.Equal("Content-Length: 10\r\n\r\n{\"a\":\"é\"}", w.sb.ToString());
    }

    [Fact]
    public void MarshalsMessages()
    {
        var (s, err) = JsonUtil.Marshal(new RequestMessage { ID = JsonRpcUtil.NewIDInt(3), Method = "m", Params = new JsonValue("[1]") });
        Assert.Null(err);
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"m\",\"params\":[1]}", s);

        (s, err) = JsonUtil.Marshal(new RequestMessage { Method = "n" });
        Assert.Null(err);
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"method\":\"n\"}", s);

        (s, err) = JsonUtil.Marshal(new ResponseMessage { ID = JsonRpcUtil.NewIDString("x"), Error = new ResponseError { Code = -32603, Message = "boom" } });
        Assert.Null(err);
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":\"x\",\"error\":{\"code\":-32603,\"message\":\"boom\"}}", s);
    }

    [Fact]
    public void UnmarshalsMessages()
    {
        var msg = new Message();
        Assert.Null(JsonUtil.Unmarshal("{\"jsonrpc\":\"2.0\",\"id\":\"api1\",\"result\":{\"a\": 1},\"extra\":true}", msg));
        Assert.True(msg.IsResponse());
        Assert.Equal(MessageKind.Response, msg.Kind());
        Assert.Equal("api1", msg.ID!.String());
        Assert.Equal("{\"a\": 1}", msg.Result.Text);

        msg = new Message();
        Assert.Null(JsonUtil.Unmarshal("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"transform\",\"params\":null}", msg));
        Assert.True(msg.IsRequest());
        Assert.Equal((7, true), ID.TryInt(msg.ID));
        Assert.Equal(JsonRpcUtil.NewIDInt(7), msg.ID);

        msg = new Message();
        Assert.Null(JsonUtil.Unmarshal("{\"method\":\"note\",\"id\":null}", msg));
        Assert.True(msg.IsNotification());

        Assert.NotNull(JsonUtil.Unmarshal("{\"jsonrpc\":\"1.0\"}", new Message()));
        Assert.NotNull(JsonUtil.Unmarshal("{\"id\":1.5}", new Message()));
    }

    [Fact]
    public void ResponseErrorString()
    {
        Assert.Equal("", ResponseError.String(null));
        Assert.Equal("[1]: m", new ResponseError { Code = 1, Message = "m" }.Error());
        Assert.Equal("[1]: m\n\"d\"", new ResponseError { Code = 1, Message = "m", Data = "d" }.Error());
    }

    [Fact]
    public void ProtocolRoundTrip()
    {
        var (a, b) = GoNet.Pipe();
        JSONRPCProtocol pa = IpcUtil.NewJSONRPCProtocol(a);
        JSONRPCProtocol pb = IpcUtil.NewJSONRPCProtocol(b);
        GoRoutine.Go(() => pa.WriteResponse(JsonRpcUtil.NewIDString("x"), null));
        var (msg, err) = pb.ReadMessage();
        Assert.Null(err);
        Assert.Equal("null", msg!.Result.Text);
        Assert.Equal("x", msg.ID!.String());
        a.Close();
        (_, err) = pb.ReadMessage();
        Assert.Same(GoIo.EOF, err);
    }
}

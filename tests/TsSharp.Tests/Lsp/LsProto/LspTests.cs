// Ported from TypeScript v7.1.2: tsc/internal/lsp/lsproto/{lsp_test.go,jsonrpc_test.go,baseproto_test.go}
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TsSharp.Core;
using TsSharp.JsonRpc;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using Xunit;
using Message = TsSharp.Lsp.LsProto.Message;
using Range = TsSharp.Lsp.LsProto.Range;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;

namespace TsSharp.Tests.Lsp.LsProto;

public sealed class LspTests
{
    [Fact]
    public void UnmarshalCompletionItem()
    {
        (CompletionItem item, Exception? err) = LspJson.Unmarshal<CompletionItem>("""
            {
                "label": "pageXOffset",
                "insertTextFormat": 1,
                "textEdit": {
                    "newText": "pageXOffset",
                    "insert": {"start": {"line": 4, "character": 0}, "end": {"line": 4, "character": 4}},
                    "replace": {"start": {"line": 4, "character": 0}, "end": {"line": 4, "character": 4}}
                },
                "kind": 6,
                "sortText": "15",
                "commitCharacters": [
                    ".",
                    ",",
                    ";"
                ]
            }
            """u8);
        Assert.Null(err);
        var range = new Range(new(4, 0), new(4, 4));
        var expected = new CompletionItem
        {
            Label = "pageXOffset",
            InsertTextFormat = InsertTextFormat.PlainText,
            TextEdit = new InsertReplaceEdit { NewText = "pageXOffset", Insert = range, Replace = range },
            Kind = CompletionItemKind.Variable,
            SortText = "15",
            CommitCharacters = [".", ",", ";"],
        };
        Assert.Equal(range, item.TextEdit!.Value.InsertReplaceEdit!.Insert);
        Assert.Equal(LspJson.MarshalIndent(expected, "  "), LspJson.MarshalIndent(item, "  "));
    }

    [Fact]
    public void TryDynamicFileNameToDocumentUri()
    {
        var uri = (DocumentUri)"untitled://wsl+ubuntu/home/user/file.ts?version=1";
        Assert.Equal((uri, true), LsProtoUtil.TryDynamicFileNameToDocumentUri(uri.Path()));

        foreach (string malformed in (string[])
        [
            "^/invalid",
            "^/~ts-uri~//authority/path",
            "^/~ts-uri~/scheme/~ts-uri-escape~zz~/path",
            "^/~ts-uri~/scheme/authority/~ts-uri-escape~zz~",
            "^/~ts-uri~/scheme/authority/~ts-uri-no-path~zz~",
        ])
        {
            Assert.False(LsProtoUtil.TryDynamicFileNameToDocumentUri((RootedPath)malformed).ok, malformed);
        }
    }

    // ---- jsonrpc_test.go -----------------------------------------------------------------------------------------

    /// <summary>Go: TestMarshalMessage, whose invalid UTF-8 is half a surrogate pair here.</summary>
    [Fact]
    public void MarshalMessage()
    {
        const string Text = "invalid \ud800 utf8 <b>&amp; \"quoted\"";
        const string Json = "invalid \ufffd utf8 <b>&amp; \\\"quoted\\\"";
        Check(
            ResponseMessage.Success<HoverResponse>(JsonRpcUtil.NewIDInt(1), new Hover { Contents = new MarkupContent { Kind = MarkupKind.Markdown, Value = Text } }).Message(),
            $$$$"""{"jsonrpc":"2.0","id":1,"result":{"contents":{"kind":"markdown","value":"{{{{Json}}}}"}}}""");
        Check(new ResponseMessage { ID = JsonRpcUtil.NewIDString("a") }.Message(), """{"jsonrpc":"2.0","id":"a"}""");
        Check(ResponseMessage.Success<CompletionItem>(JsonRpcUtil.NewIDString("a"), null!).Message(), """{"jsonrpc":"2.0","id":"a","result":null}""");
        Check(
            new ResponseMessage { ID = JsonRpcUtil.NewIDInt(2), Error = new ResponseError { Code = -32601, Message = Text } }.Message(),
            $$$$"""{"jsonrpc":"2.0","id":2,"error":{"code":-32601,"message":"{{{{Json}}}}"}}""");
        Check(
            Methods.WorkspaceConfigurationInfo.NewRequestMessage(JsonRpcUtil.NewIDString("ts1"), new ConfigurationParams()).Message(),
            """{"jsonrpc":"2.0","id":"ts1","method":"workspace/configuration","params":{"items":[]}}""");
        Check(
            Methods.WindowLogMessageInfo.NewNotificationMessage(new LogMessageParams { Type = MessageType.Info, Message = Text }).Message(),
            $$$$"""{"jsonrpc":"2.0","method":"window/logMessage","params":{"type":3,"message":"{{{{Json}}}}"}}""");

        static void Check(Message message, string expected) => Assert.Equal(expected, Encoding.UTF8.GetString(LspJson.Marshal(message)));
    }

    [Fact]
    public void UnmarshalMessage()
    {
        (Message? m, Exception? err) = Message.Unmarshal("""{"jsonrpc":"2.0","id":1,"method":"textDocument/hover","params":{"textDocument":{"uri":"file:///a.ts"},"position":{"line":1,"character":2}}}"""u8.ToArray());
        Assert.Null(err);
        Assert.Equal(MessageKind.Request, m!.Kind);
        Assert.Equal(Method.TextDocumentHover, m.AsRequest().Method);
        (HoverParams hover, err) = m.AsRequest().UnmarshalParams<HoverParams>();
        Assert.Null(err);
        Assert.Equal(new Position(1, 2), hover.Position);

        (m, _) = Message.Unmarshal("""{"jsonrpc":"2.0","id":"x","result":[{"a":1}]}"""u8.ToArray());
        Assert.Equal(MessageKind.Response, m!.Kind);
        (ConfigurationResponse settings, err) = Methods.WorkspaceConfigurationInfo.UnmarshalResult(m.AsResponse().Result);
        Assert.Null(err);
        Assert.Single(settings.Items);

        (_, err) = Message.Unmarshal("""{"jsonrpc":"1.0"}"""u8.ToArray());
        Assert.True(GoErrors.Is(err, LspErrorCode.InvalidRequest));
        (_, err) = Message.Unmarshal("{"u8.ToArray());
        Assert.Equal("jsontext: unexpected EOF after offset 1", err!.Message);
    }

    [Fact]
    public void ResponseErrorString()
    {
        Assert.Equal(
            "[-32602]: invalid params\n" + """{"details":["expected \"name\"","line\nbreak"]}""",
            ResponseError.String(new ResponseError
            {
                Code = JsonRpcUtil.CodeInvalidParams,
                Message = "invalid params",
                Data = new Dictionary<string, object?> { ["details"] = new object?[] { "expected \"name\"", "line\nbreak" } },
            }));
        Assert.Equal("", ResponseError.String(null));
        Assert.Equal("[-32603]: failed", new ResponseError { Code = JsonRpcUtil.CodeInternalError, Message = "failed" }.Error());
        Assert.Equal("[-32603]: failed", new ResponseError { Code = JsonRpcUtil.CodeInternalError, Message = "failed", Data = new Action(() => { }) }.Error());
    }

    // ---- baseproto_test.go ---------------------------------------------------------------------------------------

    private sealed class BytesReader(byte[] data) : IGoReader
    {
        private readonly MemoryStream _data = new(data);

        public (int n, Exception? err) Read(Span<byte> p) => _data.Read(p) is > 0 and int n ? (n, null) : (0, GoIo.EOF);
    }

    private sealed class BytesWriter(Exception? err = null) : IGoWriter
    {
        public readonly MemoryStream Data = new();

        public (int n, Exception? err) Write(ReadOnlySpan<byte> p)
        {
            Data.Write(p);
            return err is null ? (p.Length, null) : (0, err);
        }
    }

    [Theory]
    [InlineData("Content-Length: 0\r\n\r\n", null, "jsonrpc: no content length")]
    [InlineData("oops", null, "EOF")]
    [InlineData("Content-Length: -1\r\n\r\n", null, "jsonrpc: invalid content length: negative value -1")]
    [InlineData("Content-Length: 1\r\n\r\n{", "{", null)]
    [InlineData("Content-Length: 2\r\n\r\n{}", "{}", null)]
    [InlineData("Content-Length: 2\r\nExtra: 1\r\n\r\n{}", "{}", null)]
    [InlineData("Content-Length: 100\r\n\r\n{}", null, "jsonrpc: read content: unexpected EOF")]
    [InlineData("Content-Length: \r\n\r\n{}", null, "jsonrpc: invalid content length: parse error: strconv.ParseInt: parsing \"\": invalid syntax")]
    [InlineData("Nope\r\n\r\n{}", null, "jsonrpc: invalid header: \"Nope\\r\\n\"")]
    public void BaseReader(string input, string? value, string? message)
    {
        (byte[]? data, Exception? err) = LsProtoUtil.NewBaseReader(new BytesReader(Encoding.UTF8.GetBytes(input))).Read();
        Assert.Equal(message, err?.Message);
        Assert.Equal(value, data is null ? null : Encoding.UTF8.GetString(data));
    }

    [Fact]
    public void BaseReaderMultipleReads()
    {
        Reader r = LsProtoUtil.NewBaseReader(new BytesReader("Content-Length: 4\r\n\r\n1234Content-Length: 2\r\n\r\n{}"u8.ToArray()));
        Assert.Equal("1234"u8.ToArray(), r.Read().Item1);
        Assert.Equal("{}"u8.ToArray(), r.Read().Item1);
        Assert.Equal("EOF", r.Read().Item2!.Message);
    }

    [Theory]
    [InlineData("{}", "Content-Length: 2\r\n\r\n{}")]
    [InlineData("{\"key\":\"value\"}", "Content-Length: 15\r\n\r\n{\"key\":\"value\"}")]
    public void BaseWriter(string value, string expected)
    {
        var output = new BytesWriter();
        Assert.Null(LsProtoUtil.NewBaseWriter(output).Write(Encoding.UTF8.GetBytes(value)));
        Assert.Equal(expected, Encoding.UTF8.GetString(output.Data.ToArray()));
    }

    [Fact]
    public void BaseWriterWriteError() =>
        Assert.Equal("test error", LsProtoUtil.NewBaseWriter(new BytesWriter(GoErrors.New("test error"))).Write("{}"u8)!.Message);

    // ---- C# only ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ReadsAndWritesEscapes()
    {
        (Command value, Exception? err) = LspJson.Unmarshal<Command>("""{"title":"\u0041\ud83d\ude00\n\/\u2028<","command":""}"""u8);
        Assert.Null(err);
        Assert.Equal("A\ud83d\ude00\n/\u2028<", value.Title);
        Assert.Equal("{\"title\":\"A\ud83d\ude00\\n/\u2028<\",\"command\":\"\"}", Encoding.UTF8.GetString(LspJson.Marshal(value)));
    }

    [Fact]
    public void ErrorsNameThePosition()
    {
        Assert.Equal(
            "json: cannot unmarshal JSON string into Go uint32 within \"/range/end/line\"",
            Fail<TextEdit>("""{"newText":"","range":{"start":{"line":0,"character":0},"end":{"line":"x","character":0}}}"""));
        Assert.Equal(
            "jsontext: duplicate object member name \"line\"",
            Fail<Position>("""{"line":0,"character":0,"line":1}"""));
        Assert.Equal(
            "jsontext: invalid character ',' at start of value within \"/x\" after offset 11",
            Fail<Position>("""{"x":{"a":1,},"line":0,"character":0}"""));

        static string Fail<T>(string json) where T : ILspValue<T> => LspJson.Unmarshal<T>(Encoding.UTF8.GetBytes(json)).err!.Message;
    }

    [Fact]
    public void ResolvedCapabilities()
    {
        var none = LsProtoUtil.GetClientCapabilities(Context.Background);
        Assert.False(none.TextDocument.Completion.CompletionItem.SnippetSupport);
        Assert.Equal("{}", Encoding.UTF8.GetString(LspJson.Marshal(none)));

        var caps = new ClientCapabilities { TextDocument = new() { Completion = new() { CompletionItem = new() { SnippetSupport = true } } } };
        ResolvedClientCapabilities some = LsProtoUtil.GetClientCapabilities(LsProtoUtil.WithClientCapabilities(Context.Background, caps.Resolve()));
        Assert.True(some.TextDocument.Completion.CompletionItem.SnippetSupport);
        Assert.Equal("""{"textDocument":{"completion":{"completionItem":{"snippetSupport":true}}}}""", Encoding.UTF8.GetString(LspJson.Marshal(some)));
    }

    [Fact]
    public void CodeActionKindContains()
    {
        Assert.True(CodeActionKind.SourceFixAll.Contains(CodeActionKind.SourceFixAllTs));
        Assert.True(CodeActionKind.Empty.Contains(CodeActionKind.QuickFix));
        Assert.False(CodeActionKind.SourceFixAllTs.Contains(CodeActionKind.SourceFixAll));
        Assert.False(CodeActionKind.Refactor.Contains((CodeActionKind)"refactoring"));
    }
}

// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TsSharp.Bundled;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.JsonRpc;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TestUtil;
using TsSharp.Tests.Api;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using JsonValue = TsSharp.Json.JsonValue;
using InitializeParams = TsSharp.Lsp.LsProto.InitializeParams;
using static TsSharp.Tests.Projects.GoTest;

namespace TsSharp.Tests.Lsp;

/// <summary><c>custom/initializeAPISession</c>. Go has no tests of it.</summary>
public sealed class ServerApiTests
{
    private const string FileName = "/project/index.ts";

    private static LspClient Start()
    {
        var client = new LspClient(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = (RootedDirectoryPath)"/project",
            FS = BundledUtil.WrapFS(VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/project/tsconfig.json"] = "{}",
                [FileName] = "export const onDisk = 1;",
            }, CaseSensitivity.CaseSensitive)),
        }, ServerRequestTests.answer);
        Assert.Null(client.SendRequest(Methods.InitializeInfo, new InitializeParams { Capabilities = new ClientCapabilities() }).Item2);
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        LspClient.Wait(client.Server.InitComplete);
        client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem { Uri = (DocumentUri)("file://" + FileName), LanguageId = LanguageKind.TypeScript, Text = "export const inEditor = 1;" },
        });
        return client;
    }

    /// <summary>The client of an API session, which asks and is not asked.</summary>
    private sealed class Connection : Handler, IDisposable
    {
        private readonly Stream _stream;
        private readonly AsyncConn _conn;
        private readonly Task _run;

        public Connection(string pipe)
        {
            if (OperatingSystem.IsWindows())
            {
                var stream = new NamedPipeClientStream(".", pipe[(pipe.LastIndexOf('\\') + 1)..], PipeDirection.InOut, PipeOptions.Asynchronous);
                stream.Connect();
                _stream = stream;
            }
            else
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.Connect(new UnixDomainSocketEndPoint(pipe));
                _stream = new NetworkStream(socket, ownsSocket: true);
            }
            _conn = IpcUtil.NewAsyncConn(new StreamReadWriteCloser(_stream, _stream), this);
            _run = go(() => _conn.Run(Context.Background));
        }

        public JsonNode Call(string method, string @params)
        {
            (JsonValue result, Exception? err) = _conn.Call(Context.Background, method, new JsonValue(@params));
            Assert.Null(err);
            return JsonNode.Parse(result.ToString())!;
        }

        /// <summary>Until the server closes the connection.</summary>
        public void WaitForEnd() => wait(_run);

        public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params) => throw new NotSupportedException();

        public Exception? HandleNotification(Context ctx, string method, JsonValue @params) => throw new NotSupportedException();

        public void Dispose()
        {
            _stream.Dispose();
            wait(_run);
        }
    }

    private static InitializeAPISessionResult Offer(LspClient client, string? pipe = null)
    {
        (InitializeAPISessionResult result, ResponseError? err) = client.SendRequest(Methods.CustomInitializeAPISessionInfo, new InitializeAPISessionParams { Pipe = pipe });
        Assert.Null(err);
        return result;
    }

    [Fact]
    public void SharesTheProjectsOfTheEditor()
    {
        using LspClient client = Start();
        InitializeAPISessionResult first = Offer(client), second = Offer(client);
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.NotEqual(first.Pipe, second.Pipe);
        using var a = new Connection(first.Pipe);
        using var b = new Connection(second.Pipe);
        foreach (Connection connection in new[] { a, b })
        {
            JsonNode snapshot = connection.Call("getCurrentLanguageServerSnapshot", "{}");
            Assert.Equal("/project/tsconfig.json", (string)Assert.Single(snapshot["projects"]!.AsArray())!["configFileName"]!);
            JsonNode sourceFile = connection.Call("getSourceFile", $$"""{"snapshot":{{snapshot["snapshot"]}},"project":{{snapshot["projects"]![0]!["handle"]!.ToJsonString()}},"file":"{{FileName}}"}""");
            Assert.Contains("inEditor", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String((string)sourceFile["data"]!)));
        }
    }

    [Fact]
    public void ShutdownEndsSessions()
    {
        using LspClient client = Start();
        string unused = Offer(client).Pipe;
        using var connection = new Connection(Offer(client).Pipe);
        connection.Call("ping", "null");
        Assert.Null(client.SendRequest(Methods.ShutdownInfo, default).Item2);
        connection.WaitForEnd();
        if (!OperatingSystem.IsWindows()) Assert.False(Path.Exists(Path.GetDirectoryName(unused)));
    }

    [Fact]
    public void ClientChoosesThePipe()
    {
        using LspClient client = Start();
        string pipe = OperatingSystem.IsWindows() ? @"\\.\pipe\tssharp-test-" + Guid.NewGuid() : Path.Combine(Path.GetTempPath(), "tssharp-test-" + Guid.NewGuid());
        string actual = Offer(client, pipe).Pipe;
        Assert.Equal(OperatingSystem.IsWindows() ? pipe : pipe + "/socket", actual);
        (_, ResponseError? err) = client.SendRequest(Methods.CustomInitializeAPISessionInfo, new InitializeAPISessionParams { Pipe = pipe });
        Assert.Contains("failed to create API transport", err?.Message);
        using var connection = new Connection(actual);
        connection.Call("ping", "null");
    }
}

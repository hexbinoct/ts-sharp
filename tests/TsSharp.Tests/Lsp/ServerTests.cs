// Ported from TypeScript v7.1.2: tsc/internal/lsp/server_test.go, server_projectinfo_test.go, server_progress_test.go,
// server_documenthighlight_test.go, server_flakydiagnostics_test.go; the rest is about what is not as in Go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Bundled;
using TsSharp.Core;
using TsSharp.JsonRpc;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TestUtil;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using FileSystemWatcher = TsSharp.Lsp.LsProto.FileSystemWatcher;
using LogVerbosityLevel = TsSharp.Lsp.LsProto.LogVerbosity;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;
using ResponseError = TsSharp.JsonRpc.ResponseError;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;

namespace TsSharp.Tests.Lsp;

public sealed class ServerTests
{
    private static readonly DocumentUri s_index = (DocumentUri)"file:///home/projects/index.ts";

    /// <summary>Enough work that requests are still running when the next message comes.</summary>
    private static readonly string s_slowText = SlowText();

    private static string SlowText()
    {
        var text = new StringBuilder("type Deep<T, N extends number, A extends unknown[] = []> = A['length'] extends N ? T : { x: Deep<T, N, [...A, T]> };\n");
        for (int i = 0; i < 60; i++) text.Append($"declare const a{i}: Deep<{i}, 40>; declare const b{i}: Deep<{i} | string, 40>; export const c{i}: typeof b{i} = a{i}; c{i} = b{i};\n");
        return text.ToString();
    }

    private static IFS FilesOf(params (string name, string text)[] files)
    {
        var map = new Dictionary<string, string>();
        foreach ((string name, string text) in files) map[name] = text;
        return BundledUtil.WrapFS(VfsTestUtil.FromMap(map, CaseSensitivity.CaseInsensitive));
    }

    private static ResponseMessage? AcceptAll(RequestMessage request) =>
        request.Method == Method.ClientRegisterCapability || request.Method == Method.ClientUnregisterCapability || request.Method == Method.WindowWorkDoneProgressCreate
            ? ResponseMessage.Success(request.ID, default(Null))
            : null;

    private static LspClient NewClient(IFS fs, string cwd = "/home/projects", Func<RequestMessage, ResponseMessage?>? onRequest = null, Action<RequestMessage>? onNotification = null) =>
        new(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = TsPathUtil.RootedDirectoryPathFromNormalized(cwd),
            FS = fs,
        }, onRequest ?? AcceptAll, onNotification);

    private static InitializeResult Initialize(LspClient client, ClientCapabilities? capabilities = null, InitializationOptions? options = null)
    {
        (InitializeResult result, ResponseError? error) = client.SendRequest(Methods.InitializeInfo, new InitializeParams
        {
            Capabilities = capabilities ?? new ClientCapabilities(),
            InitializationOptions = options is null ? null : new InitializationOptionsOrNull(options),
        });
        Assert.Null(error);
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        return result;
    }

    private static LspClient NewReadyClient(params (string name, string text)[] files)
    {
        LspClient client = NewClient(FilesOf(files));
        Initialize(client);
        Wait(client.Server.InitComplete);
        return client;
    }

    private static void Wait(Task task) => task.WaitAsync(LspClient.Patience).GetAwaiter().GetResult();

    private static void Open(LspClient client, DocumentUri uri, string text) => client.SendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
    {
        TextDocument = new TextDocumentItem { Uri = uri, LanguageId = LanguageKind.TypeScript, Version = 1, Text = text },
    });

    private static void Change(LspClient client, DocumentUri uri, int version, string text) => client.SendNotification(Methods.TextDocumentDidChangeInfo, new DidChangeTextDocumentParams
    {
        TextDocument = new VersionedTextDocumentIdentifier { Uri = uri, Version = version },
        ContentChanges = [new TextDocumentContentChangeWholeDocument { Text = text }],
    });

    private static (ID id, Task<ResponseMessage> response) StartHover(LspClient client, DocumentUri uri, uint line = 0, uint character = 0) =>
        client.Start(Methods.TextDocumentHoverInfo, new HoverParams { TextDocument = new() { Uri = uri }, Position = new Position { Line = line, Character = character } });

    private static (ID id, Task<ResponseMessage> response) StartDiagnostics(LspClient client, DocumentUri uri) =>
        client.Start(Methods.TextDocumentDiagnosticInfo, new DocumentDiagnosticParams { TextDocument = new() { Uri = uri } });

    private static string TextOf(ResponseMessage hover)
    {
        Assert.Null(hover.Error);
        return ((RawJson)hover.Result!).ToString();
    }

    private static void Cancel(LspClient client, ID id)
    {
        (int number, _) = ID.TryInt(id);
        client.SendNotification(Methods.CancelRequestInfo, new CancelParams { Id = number });
    }

    private static string ConfigOf(LspClient client, DocumentUri uri)
    {
        (ProjectInfoResult result, ResponseError? error) = client.SendRequest(Methods.CustomProjectInfoInfo, new ProjectInfoParams { TextDocument = new() { Uri = uri } });
        Assert.Null(error);
        return result.ConfigFilePath;
    }

    // ---- Go's tests ----------------------------------------------------------------------------------------------

    [Fact]
    public void ProjectInfoConfiguredProject()
    {
        using LspClient client = NewReadyClient(("/home/projects/tsconfig.json", "{}"), ("/home/projects/index.ts", "export const x = 1;"));
        Open(client, s_index, "export const x = 1;");
        Assert.Equal("/home/projects/tsconfig.json", ConfigOf(client, s_index));
        Assert.Null(client.ShutDown());
    }

    [Fact]
    public void ProjectInfoInferredProject()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", "export const x = 1;"));
        Open(client, s_index, "export const x = 1;");
        Assert.Equal("", ConfigOf(client, s_index));
    }

    [Fact]
    public void EmptyFileURIDoesNotStopServer()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", "export const x = 1;"));
        Open(client, (DocumentUri)"file://", "export const root = true;");
        Open(client, s_index, "export const x = 1;");
        Assert.Equal("", ConfigOf(client, s_index));
    }

    [Fact]
    public void ProgressNotificationsEndToEnd()
    {
        var progress = new List<ProgressParams>();
        using var end = new ManualResetEventSlim();
        using LspClient client = NewClient(FilesOf(("/home/projects/tsconfig.json", "{}"), ("/home/projects/index.ts", "export const x = 1;")), onNotification: message =>
        {
            if (message.Method != Method.Progress) return;
            (ProgressParams @params, Exception? err) = message.UnmarshalParams<ProgressParams>();
            Assert.Null(err);
            progress.Add(@params);
            if (@params.Value.End is not null) end.Set();
        });
        Initialize(client, new ClientCapabilities { Window = new WindowClientCapabilities { WorkDoneProgress = true } });
        Open(client, s_index, "export const x = 1;");
        // Send a request to ensure the server has processed the didOpen and loaded the project.
        Assert.Equal("/home/projects/tsconfig.json", ConfigOf(client, s_index));
        Assert.True(end.Wait(LspClient.Patience, TestContext.Current.CancellationToken));

        Assert.True(progress.Count >= 2);
        Assert.Equal("Loading", progress[0].Value.Begin!.Title);
        Assert.Equal("Project 'tsconfig.json'", progress[0].Value.Begin!.Message);
        Assert.NotNull(progress[^1].Value.End);
        // All notifications should share the same token.
        Assert.All(progress, p => Assert.Equal(progress[0].Token.String, p.Token.String));
        Assert.NotEqual("", progress[0].Token.String);
    }

    [Theory]
    [InlineData("c:/Project", "file:///C:/Project/main.ts", CaseSensitivity.CaseInsensitive)]
    [InlineData("/Project", "file:///Project/%6Dain.ts", CaseSensitivity.CaseSensitive)]
    [InlineData("/tmp/a@b/proj", "file:///tmp/a@b/proj/main.ts", CaseSensitivity.CaseSensitive)]
    public void DocumentHighlightsWithEquivalentFileURIs(string root, string file, CaseSensitivity caseSensitivity)
    {
        const string Contents = "import { greet } from './library';\ngreet('Ada');\ngreet('Lin');\n";
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            [root + "/tsconfig.json"] = """{"compilerOptions":{"noLib":true}}""",
            [root + "/library.ts"] = "export function greet(name: string) { return name; }",
            [root + "/main.ts"] = Contents,
        }, caseSensitivity);
        using LspClient client = NewClient(fs, root);
        Initialize(client);
        var uri = (DocumentUri)file;
        Open(client, uri, Contents);
        (DocumentHighlightsOrNull result, ResponseError? error) = client.SendRequest(Methods.TextDocumentDocumentHighlightInfo, new DocumentHighlightParams
        {
            TextDocument = new() { Uri = uri },
            Position = new Position { Line = 1, Character = 2 },
        });
        Assert.Null(error);
        var ranges = new List<string>();
        foreach (DocumentHighlight highlight in result.DocumentHighlights!) ranges.Add($"{highlight.Range.Start.Line}:{highlight.Range.Start.Character}-{highlight.Range.End.Character}");
        ranges.Sort(StringComparer.Ordinal);
        Assert.Equal(["0:9-14", "1:0-5", "2:0-5"], ranges);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void FlakyDiagnosticTrackingParallelEmit(string noEmitOnError)
    {
        const string A = "export function box<T>(value: T) { return { value }; }";
        using LspClient client = NewClient(FilesOf(
            ("/src/tsconfig.json", $$"""{ "compilerOptions": { "strict": true, "declaration": true, "noEmitOnError": {{noEmitOnError}}, "outDir": "out" } }"""),
            ("/src/a.ts", A),
            ("/src/b.ts", """import { box } from "./a"; export const b = box("b");"""),
            ("/src/c.ts", """import { box } from "./a"; export const c = box(1);""")), "/src");
        Initialize(client, options: new InitializationOptions { TrackFlakyDiagnostics = DiagnosticFlakeLogLevel.Panic });
        var uri = (DocumentUri)"file:///src/a.ts";
        Open(client, uri, A);
        ResponseMessage response = LspClient.Wait(StartDiagnostics(client, uri).response);
        Assert.Null(response.Error);
        Assert.Contains("\"items\":[]", ((RawJson)response.Result!).ToString());
    }

    /// <summary>Go: <c>TestWriteLoopRecoversFromUnserializableResponse</c>.</summary>
    [Fact]
    public void AResultThatCannotBeWrittenFailsOnlyItsRequest()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        (ID id, Task<ResponseMessage> response) = client.Start(Methods.CustomRunGCInfo, default);
        // (The request may be answered first: an id that the client does not know is ignored.)
        client.Server.Send(new ResponseMessage { ID = id, Result = new BadResult() }.Message());
        Assert.True(LspClient.Wait(response) is { Error: null } or { Error.Code: (int)ErrorCode.InternalError });
        Open(client, s_index, "let x;");
        Assert.Equal("", ConfigOf(client, s_index));
    }

    private sealed class BadResult : ILspWritable
    {
        public void Write(LspWriter w)
        {
            w.BeginObject();
            throw new InvalidOperationException("bad result");
        }
    }

    /// <summary>A file that is nested deeper than the usual stack of a thread allows.</summary>
    [Fact]
    public void ADeepFile()
    {
        const int Depth = 12_000;
        string text = new string('(', Depth) + "1" + new string(')', Depth);
        using LspClient client = NewReadyClient(("/home/projects/index.ts", text));
        Open(client, s_index, text);
        Assert.Null(LspClient.Wait(StartDiagnostics(client, s_index).response).Error);
    }

    // ---- order ---------------------------------------------------------------------------------------------------

    /// <summary>A request sees every change before it, and none after it, although all are sent without waiting.</summary>
    [Fact]
    public void ARequestSeesTheTextOfItsPlace()
    {
        using LspClient client = NewReadyClient(("/home/projects/tsconfig.json", "{}"), ("/home/projects/index.ts", ""));
        Open(client, s_index, "let version0 = 0;");
        var hovers = new List<Task<ResponseMessage>>();
        for (int i = 1; i <= 150; i++)
        {
            Change(client, s_index, i, $"let version{i} = {i};");
            for (int j = 0; j < 2; j++) hovers.Add(StartHover(client, s_index, 0, 5).response);
        }
        for (int i = 0; i < hovers.Count; i++) Assert.Contains($"let version{i / 2 + 1}: number", TextOf(LspClient.Wait(hovers[i])));
        Assert.Null(client.ShutDown());
    }

    /// <summary>The same if the first requests are still running when the text changes.</summary>
    [Fact]
    public void ASlowRequestKeepsItsText()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Open(client, s_index, "let first: string = 1;\n" + s_slowText);
        Task<ResponseMessage> slow = StartDiagnostics(client, s_index).response;
        Change(client, s_index, 2, "let second = 1;");
        Assert.Contains("let second: number", TextOf(LspClient.Wait(StartHover(client, s_index, 0, 5).response)));
        Assert.Contains("Type 'number' is not assignable to type 'string'", ((RawJson)LspClient.Wait(slow).Result!).ToString());
    }

    [Fact]
    public void RequestsBeforeInitializedWaitTheirTurn()
    {
        using LspClient client = NewClient(FilesOf(("/home/projects/index.ts", "")));
        Assert.Equal((int)ErrorCode.ServerNotInitialized, LspClient.Wait(StartHover(client, s_index).response).Error!.Code);
        client.SendRequest(Methods.InitializeInfo, new InitializeParams { Capabilities = new ClientCapabilities() });
        Assert.Equal((int)ErrorCode.ServerNotInitialized, LspClient.Wait(StartHover(client, s_index).response).Error!.Code);
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        Open(client, s_index, "let x = 1;");
        Assert.Contains("let x: number", TextOf(LspClient.Wait(StartHover(client, s_index, 0, 4).response)));
        Assert.Equal((int)ErrorCode.InvalidRequest, client.SendRequest(Methods.InitializeInfo, new InitializeParams { Capabilities = new ClientCapabilities() }).error!.Code);
    }

    // ---- cancellation ----------------------------------------------------------------------------------------------

    /// <summary>The server waits for the client's answer in <c>initialized</c>, so it cannot handle anything.</summary>
    [Fact]
    public void ACanceledRequestInTheQueueIsAnsweredAtOnce()
    {
        using var isAsked = new ManualResetEventSlim();
        using var mayAnswer = new ManualResetEventSlim();
        ResponseMessage? late = null;
        using LspClient client = NewClient(FilesOf(("/home/projects/index.ts", "")), onRequest: request =>
        {
            isAsked.Set();
            return AcceptAll(request);
        });
        // Hold back the answer without blocking the thread that reads.
        client.SendRequest(Methods.InitializeInfo, new InitializeParams { Capabilities = new ClientCapabilities() });
        client.Server.Enqueue(() => mayAnswer.Wait(LspClient.Patience));
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        Open(client, s_index, "let x = 1;");
        (ID canceled, Task<ResponseMessage> canceledResponse) = StartHover(client, s_index, 0, 4);
        (_, Task<ResponseMessage> response) = StartHover(client, s_index, 0, 4);
        Cancel(client, canceled);
        late = LspClient.Wait(canceledResponse);
        Assert.Equal((int)ErrorCode.RequestCancelled, late.Error!.Code);
        Assert.False(isAsked.IsSet);
        Assert.False(response.IsCompleted);
        mayAnswer.Set();
        Assert.Contains("let x: number", TextOf(LspClient.Wait(response)));
    }

    [Fact]
    public void ARunningRequestCanBeCanceled()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Open(client, s_index, s_slowText);
        for (int i = 0; i < 20; i++)
        {
            Change(client, s_index, i + 2, s_slowText + $"let x{i};");
            (ID id, Task<ResponseMessage> response) = StartDiagnostics(client, s_index);
            Thread.Sleep(i);
            Cancel(client, id);
            Cancel(client, id);
            Assert.True(LspClient.Wait(response) is { Error: null } or { Error.Code: (int)ErrorCode.RequestCancelled });
        }
        // Nothing is left that a later request would run into.
        Assert.Null(LspClient.Wait(StartDiagnostics(client, s_index).response).Error);
        Assert.Equal(0, client.Server.PendingRequestCount);
    }

    [Fact]
    public void CancelingWhatIsNotThereDoesNothing()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Cancel(client, JsonRpcUtil.NewIDInt(12345));
        client.WriteRaw("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":"x"}}"""u8);
        client.WriteRaw("""{"jsonrpc":"2.0","method":"$/cancelRequest"}"""u8);
        Open(client, s_index, "let x = 1;");
        (ID id, Task<ResponseMessage> response) = StartHover(client, s_index, 0, 4);
        LspClient.Wait(response);
        Cancel(client, id);
        Assert.Contains("let x: number", TextOf(LspClient.Wait(StartHover(client, s_index, 0, 4).response)));
    }

    // ---- threads ---------------------------------------------------------------------------------------------------

    [Fact]
    public void RequestsShareThreads()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Open(client, s_index, "let x = 1;");
        for (int i = 0; i < 50; i++) TextOf(LspClient.Wait(StartHover(client, s_index, 0, 4).response));
        // Usually one. A thread may not be idle again yet when the answer has arrived and the next request comes.
        Assert.InRange(client.Server.RequestThreads.ThreadCount, 1, 4);
    }

    /// <summary>More requests than checkers and pool threads, over a pool that is busy with other things.</summary>
    [Fact]
    public void ManyRequestsAtTheSameTime()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Open(client, s_index, s_slowText);
        var responses = new List<Task<ResponseMessage>>();
        for (int i = 0; i < 100; i++) responses.Add((i % 5 == 0 ? StartDiagnostics(client, s_index) : StartHover(client, s_index, 1, 15)).response);
        foreach (Task<ResponseMessage> response in responses) Assert.Null(LspClient.Wait(response).Error);
        Assert.Null(client.ShutDown());
    }

    /// <summary>
    /// A request for outgoing calls asks for a checker while it holds one. More of them at once than there are checkers must
    /// not wait for each other forever.
    /// </summary>
    [Fact]
    public void RequestsThatNeedTwoCheckers()
    {
        var text = new StringBuilder("function f0() {}\n");
        for (int i = 1; i <= 30; i++) text.Append($"function f{i}() {{ f{i - 1}(); f{i / 2}(); [1].map(() => f0()); }}\n");
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Open(client, s_index, text.ToString());
        for (int round = 0; round < 5; round++)
        {
            Change(client, s_index, round + 2, text.ToString() + round + ";"); // New checkers.
            var responses = new List<Task<ResponseMessage>>();
            for (int i = 1; i <= 30; i++)
            {
                var name = new TsSharp.Lsp.LsProto.Range { Start = new Position { Line = (uint)i, Character = 9 }, End = new Position { Line = (uint)i, Character = 11 } };
                responses.Add(client.Start(Methods.CallHierarchyOutgoingCallsInfo, new CallHierarchyOutgoingCallsParams
                {
                    Item = new CallHierarchyItem { Name = "f" + i, Kind = SymbolKind.Function, Uri = s_index, Range = name, SelectionRange = name },
                }).response);
            }
            foreach (Task<ResponseMessage> response in responses) Assert.Contains("\"name\":\"f0\"", TextOf(LspClient.Wait(response)));
        }
    }

    // ---- the end ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ShutdownInTheMiddleOfRequests()
    {
        for (int i = 0; i < 10; i++)
        {
            using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
            Open(client, s_index, s_slowText);
            var responses = new List<Task<ResponseMessage>>();
            for (int j = 0; j < 6; j++) responses.Add((j % 2 == 0 ? StartDiagnostics(client, s_index) : StartHover(client, s_index, 1, 15)).response);
            Thread.Sleep(i * 3);
            Assert.Null(client.ShutDown());
            // Each was answered, or not any more.
            foreach (Task<ResponseMessage> response in responses)
            {
                try
                {
                    LspClient.Wait(response);
                }
                catch (InvalidOperationException e)
                {
                    Assert.Contains("the server has closed the connection", e.Message);
                }
            }
            Assert.True(SpinWait.SpinUntil(() => client.Server.RequestThreads.ThreadCount == 0, LspClient.Patience));
        }
    }

    [Fact]
    public void NothingIsHandledAfterShutdown()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Open(client, s_index, "let x = 1;");
        Assert.Null(client.SendRequest(Methods.ShutdownInfo, default).error);
        Change(client, s_index, 2, "");
        Assert.Equal((int)ErrorCode.InvalidRequest, LspClient.Wait(StartHover(client, s_index, 0, 4).response).Error!.Code);
        client.SendNotification(Methods.ExitInfo, default);
        Assert.Null(LspClient.Wait(client.ServerResult));
    }

    [Fact]
    public void ExitWithoutShutdownIsAnError()
    {
        using LspClient client = NewReadyClient();
        client.SendNotification(Methods.ExitInfo, default);
        Assert.Equal("exit without shutdown", LspClient.Wait(client.ServerResult)!.Message);
    }

    /// <summary>Go hangs here.</summary>
    [Fact]
    public void ExitWhileTheServerWaitsForTheClient()
    {
        using var isAsked = new ManualResetEventSlim();
        using var mayAnswer = new ManualResetEventSlim();
        using LspClient client = NewClient(FilesOf(), onRequest: request =>
        {
            isAsked.Set();
            mayAnswer.Wait(LspClient.Patience);
            return null;
        });
        Initialize(client);
        Assert.True(isAsked.Wait(LspClient.Patience, TestContext.Current.CancellationToken));
        client.SendNotification(Methods.ExitInfo, default);
        Assert.NotNull(LspClient.Wait(client.ServerResult));
        mayAnswer.Set();
    }

    [Fact]
    public void AClientThatDisconnects()
    {
        for (int i = 0; i < 10; i++)
        {
            using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
            Open(client, s_index, s_slowText);
            for (int j = 0; j < 4; j++) StartDiagnostics(client, s_index);
            Thread.Sleep(i * 3);
            client.Disconnect();
            // How it ends depends on whether it was reading or writing.
            LspClient.Wait(client.ServerResult);
            Assert.True(SpinWait.SpinUntil(() => client.Server.RequestThreads.ThreadCount == 0, LspClient.Patience));
        }
    }

    /// <summary>A pipe without a buffer: the first message blocks the writer.</summary>
    [Fact]
    public void AClientThatDoesNotRead()
    {
        (IGoReadWriteCloser connection, IGoReadWriteCloser serverEnd) = GoNet.Pipe();
        var server = new Server(new ServerOptions { In = serverEnd, Out = serverEnd, Err = TextWriter.Null, Cwd = TsPathUtil.RootedDirectoryPathFromNormalized("/"), FS = FilesOf() });
        Task<Exception?> result = Task.Factory.StartNew(() => server.Run(Context.Background), TaskCreationOptions.LongRunning);
        Writer writer = LsProtoUtil.NewBaseWriter(connection);
        Assert.Null(writer.Write("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"processId":null,"rootUri":null,"capabilities":{}}}"""u8));
        for (int i = 0; i < 1000; i++) Assert.Null(writer.Write(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":{{i + 2}},"method":"unknown"}""")));
        Assert.Null(writer.Write("""{"jsonrpc":"2.0","method":"exit"}"""u8));
        Assert.NotNull(LspClient.Wait(result));
        connection.Close();
    }

    [Fact]
    public void CancelingTheServerEndsIt()
    {
        LspClient client = NewReadyClient();
        client.Dispose(); // This also closes the connection: either may be first.
        Assert.True(client.ServerResult.IsCompletedSuccessfully);
    }

    // ---- messages ----------------------------------------------------------------------------------------------------

    [Fact]
    public void AMessageInSmallParts()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", "let x = 1;"));
        byte[] body = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"file:///home/projects/index.ts","languageId":"typescript","version":1,"text":"let é = '😀';"}}}""");
        byte[] message = [.. Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), .. body];
        foreach (byte b in message) client.WriteBytes([b]);
        Assert.Contains("let é: string", TextOf(LspClient.Wait(StartHover(client, s_index, 0, 4).response)));
    }

    [Fact]
    public void AVeryLargeMessage()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        string text = "let x = 1;\n/* " + new string('é', 20_000_000) + " */\nlet y = '';";
        Open(client, s_index, text);
        Assert.Contains("let y: string", TextOf(LspClient.Wait(StartHover(client, s_index, 2, 4).response)));
    }

    [Theory]
    [InlineData("{a}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"jsonrpc\":\"1.0\",\"id\":1,\"method\":\"shutdown\"}")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":[],\"method\":\"shutdown\"}")]
    public void ABadMessageDoesNotStopTheServer(string json)
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        client.WriteRaw(Encoding.UTF8.GetBytes(json));
        Open(client, s_index, "let x = 1;");
        Assert.Equal("", ConfigOf(client, s_index));
    }

    [Theory]
    [InlineData("Content-Length: 100\r\n\r\n{\"json")]
    [InlineData("Content-Length: 0\r\n\r\n")]
    [InlineData("Nonsense\r\n")]
    [InlineData("Content-Length: -5\r\n\r\n")]
    public void AStreamThatCannotBeReadEndsTheServer(string bytes)
    {
        using LspClient client = NewReadyClient();
        client.WriteBytes(Encoding.UTF8.GetBytes(bytes));
        client.Disconnect();
        Assert.NotNull(LspClient.Wait(client.ServerResult));
    }

    // ---- errors ------------------------------------------------------------------------------------------------------

    [Fact]
    public void AnExceptionIsAnsweredLoggedAndReported()
    {
        var logs = new BlockingCollection<string>();
        var telemetry = new BlockingCollection<string>();
        using LspClient client = NewClient(FilesOf(("/home/projects/index.ts", "")), onNotification: message =>
        {
            string json = ((RawJson)message.Params!).ToString();
            if (message.Method == Method.WindowLogMessage && json.Contains("panic")) logs.Add(json);
            if (message.Method == Method.TelemetryEvent) telemetry.Add(json);
        });
        Initialize(client, options: new InitializationOptions { EnableTelemetry = true });
        Open(client, s_index, "let x = 1;");
        // No editor sends such a position.
        ResponseMessage response = LspClient.Wait(StartHover(client, s_index, 1000, 1000).response);
        if (response.Error is null) return; // The converter was forgiving.
        Assert.Equal((int)ErrorCode.InternalError, response.Error.Code);
        Assert.StartsWith("InternalError: panic handling request textDocument/hover: ", response.Error.Message);
        Assert.True(logs.TryTake(out _, LspClient.Patience));
        Assert.True(telemetry.TryTake(out string? sent, LspClient.Patience));
        Assert.Contains("textDocument.hover", sent);
        Assert.Contains("at TsSharp.", sent);
    }

    /// <summary>The session would go on with a text that the editor does not have.</summary>
    [Fact]
    public void AChangeThatCannotBeMadeEndsTheServer()
    {
        using LspClient client = NewReadyClient(("/home/projects/index.ts", ""));
        Change(client, s_index, 1, "never opened");
        Assert.Contains("overlay not found", LspClient.Wait(client.ServerResult)!.Message);
    }

    [Fact]
    public void LogVerbosity()
    {
        var logs = new ConcurrentQueue<string>();
        using LspClient client = NewClient(FilesOf(("/home/projects/index.ts", "")), onNotification: message =>
        {
            if (message.Method == Method.WindowLogMessage) logs.Enqueue(((RawJson)message.Params!).ToString());
        });
        Initialize(client, options: new InitializationOptions { LogVerbosity = LogVerbosityLevel.Error });
        ConfigOf(client, OpenIndex());
        Assert.Empty(logs);
        client.SendNotification(Methods.CustomSetLogVerbosityInfo, new SetLogVerbosityParams { Verbosity = (LogVerbosityLevel)17 });
        client.SendNotification(Methods.CustomSetLogVerbosityInfo, new SetLogVerbosityParams { Verbosity = LogVerbosityLevel.Info });
        ConfigOf(client, s_index);
        ConfigOf(client, s_index);
        Assert.Contains(logs, static log => log.Contains("InvalidParams: invalid log verbosity 17"));
        Assert.Contains(logs, static log => log.Contains("handled method 'custom/projectInfo' ("));

        DocumentUri OpenIndex()
        {
            Open(client, s_index, "");
            return s_index;
        }
    }

    // ---- configuration and files ---------------------------------------------------------------------------------------

    [Fact]
    public void ConfigurationAndWatchersAreAskedFor()
    {
        IFS fs = FilesOf(("/home/projects/tsconfig.json", "{}"), ("/home/projects/index.ts", "import { x } from './other'; x.length;"), ("/home/projects/other.ts", "export const x = 1;"));
        var asked = new ConcurrentQueue<string>();
        using var isRefreshed = new ManualResetEventSlim();
        using LspClient client = NewClient(fs, onRequest: request =>
        {
            if (request.Method == Method.WorkspaceDiagnosticRefresh) isRefreshed.Set();
            else asked.Enqueue($"{request.Method} {request.Params}");
            return request.Method == Method.WorkspaceConfiguration ? ResponseMessage.Success<LspAnyArray>(request.ID, new object?[4]) : ResponseMessage.Success(request.ID, default(Null));
        });
        client.SendRequest(Methods.InitializeInfo, new InitializeParams
        {
            Capabilities = new ClientCapabilities
            {
                Workspace = new WorkspaceClientCapabilities
                {
                    Configuration = true,
                    WorkspaceFolders = true,
                    DidChangeWatchedFiles = new DidChangeWatchedFilesClientCapabilities { DynamicRegistration = true },
                    Diagnostics = new DiagnosticWorkspaceClientCapabilities { RefreshSupport = true },
                },
            },
            WorkspaceFolders = new WorkspaceFoldersOrNull([new TsSharp.Lsp.LsProto.WorkspaceFolder { Uri = new URI("file:///home/projects"), Name = "projects" }]),
        });
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        Wait(client.Server.InitComplete);
        string[] requests = [.. asked];
        Assert.Equal(3, requests.Length);
        Assert.StartsWith("workspace/configuration ", requests[0]);
        Assert.Contains("\"globPattern\":\"/home/projects/**/*\"", requests[1]);
        Assert.Contains("workspace/didChangeConfiguration", requests[2]);

        Open(client, s_index, "import { x } from './other'; x.length;");
        Assert.Contains("2339", ((RawJson)LspClient.Wait(StartDiagnostics(client, s_index).response).Result!).ToString());
        Assert.Null(fs.WriteFile(TsPathUtil.RootedFilePathFromNormalized("/home/projects/other.ts"), "export const x = '';"));
        client.SendNotification(Methods.WorkspaceDidChangeWatchedFilesInfo, new DidChangeWatchedFilesParams
        {
            Changes = [new FileEvent { Uri = (DocumentUri)"file:///home/projects/other.ts", Type = FileChangeType.Changed }],
        });
        Assert.Contains("\"items\":[]", ((RawJson)LspClient.Wait(StartDiagnostics(client, s_index).response).Result!).ToString());
        Assert.True(isRefreshed.Wait(LspClient.Patience, TestContext.Current.CancellationToken));
    }

    private sealed class LocaleSession(SessionInit init, ConcurrentQueue<string> locales) : IServerSession
    {
        public void Configure(UserPreferences preferences) => locales.Enqueue($"{preferences.Locale}: {init.Client.Locale}");

        public void DidOpen(DidOpenTextDocumentParams @params) => throw new NotSupportedException();

        public void DidChange(DidChangeTextDocumentParams @params) => throw new NotSupportedException();

        public void DidClose(DidCloseTextDocumentParams @params) => throw new NotSupportedException();

        public void DidChangeWatchedFiles(DidChangeWatchedFilesParams @params) => throw new NotSupportedException();

        public void SetInferredOptions(CompilerOptions options) => throw new NotSupportedException();

        public ILanguageServiceSession GetSnapshot(DocumentUri? uri) => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }

    /// <summary>A session may make messages while it is configured.</summary>
    [Fact]
    public void TheLocaleIsSetBeforeTheSessionIsConfigured()
    {
        var locales = new ConcurrentQueue<string>();
        using var client = new LspClient(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = TsPathUtil.RootedDirectoryPathFromNormalized("/"),
            FS = FilesOf(),
            NewSession = init => new LocaleSession(init, locales),
        }, AcceptAll);
        client.SendRequest(Methods.InitializeInfo, new InitializeParams
        {
            Capabilities = new ClientCapabilities(),
            Locale = "fr",
            InitializationOptions = new InitializationOptionsOrNull(new InitializationOptions { UserPreferences = new Dictionary<string, object?> { ["locale"] = "de" } }),
        });
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
        Wait(client.Server.InitComplete);
        Assert.Equal(["de: de"], locales);
        Assert.Null(client.ShutDown());
    }

    /// <summary>What a session can ask of the server, from its own work.</summary>
    [Fact]
    public void ASessionCanUseTheClient()
    {
        ISessionClient? sessionClient = null;
        var messages = new BlockingCollection<string>();
        using var client = new LspClient(connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = TsPathUtil.RootedDirectoryPathFromNormalized("/"),
            FS = FilesOf(),
            NewSession = init =>
            {
                sessionClient = init.Client;
                return new SingleProjectSession(init);
            },
        }, request =>
        {
            messages.Add($"{request.Method} {request.Params}");
            return ResponseMessage.Success(request.ID, default(Null));
        }, notification =>
        {
            if (notification.Method != Method.WindowLogMessage || notification.Params!.ToString()!.Contains("background")) messages.Add($"{notification.Method} {notification.Params}");
        });
        Initialize(client, new ClientCapabilities
        {
            Workspace = new WorkspaceClientCapabilities
            {
                DidChangeWatchedFiles = new DidChangeWatchedFilesClientCapabilities { DynamicRegistration = true },
                Diagnostics = new DiagnosticWorkspaceClientCapabilities { RefreshSupport = true },
            },
        });
        Wait(client.Server.InitComplete);
        Assert.Contains("didChangeConfiguration", Next());

        Assert.True(sessionClient!.CanWatchFiles);
        sessionClient.Run(() =>
        {
            Assert.False(Thread.CurrentThread.IsThreadPoolThread);
            Assert.Null(sessionClient.WatchFiles(Context.Background, "id1", [new FileSystemWatcher { GlobPattern = "/x/*" }]));
            Assert.Null(sessionClient.UnwatchFiles(Context.Background, "id1"));
            sessionClient.PublishDiagnostics(new PublishDiagnosticsParams { Uri = s_index, Diagnostics = [] });
            for (int i = 0; i < 3; i++) sessionClient.RefreshDiagnostics();
            throw new InvalidOperationException("from the work");
        });
        Assert.Contains("\"globPattern\":\"/x/*\"", Next());
        Assert.StartsWith("client/unregisterCapability ", Next());
        Assert.StartsWith("textDocument/publishDiagnostics ", Next());
        Assert.Contains("panic in the background: System.InvalidOperationException: from the work", Next());
        Assert.StartsWith("workspace/diagnostic/refresh", Next());
        Assert.Null(client.ShutDown());
        Assert.Empty(messages);

        string Next() => messages.TryTake(out string? message, LspClient.Patience) ? message : throw new TimeoutException();
    }

    /// <summary>Random messages without waiting for the answers: every request gets exactly one.</summary>
    [Fact]
    public void EveryRequestIsAnswered()
    {
        var random = new Random(8);
        for (int round = 0; round < 3; round++)
        {
            using LspClient client = NewReadyClient(("/home/projects/tsconfig.json", "{}"), ("/home/projects/index.ts", ""), ("/home/projects/other.ts", "export const x = 1;"));
            Open(client, s_index, "import { x } from './other';\nx;");
            var started = new List<(ID id, Task<ResponseMessage> response)>();
            for (int i = 0; i < 300; i++)
            {
                switch (random.Next(5))
                {
                    case 0:
                        Change(client, s_index, i, $"import {{ x }} from './other';\nx; let x{i} = {i};" + (random.Next(10) == 0 ? s_slowText : ""));
                        break;
                    case 1:
                        started.Add(StartDiagnostics(client, s_index));
                        break;
                    case 2:
                        if (started.Count > 0) Cancel(client, started[random.Next(started.Count)].id);
                        break;
                    default:
                        started.Add(StartHover(client, s_index, 1, 0));
                        break;
                }
            }
            foreach ((_, Task<ResponseMessage> response) in started)
            {
                Assert.True(LspClient.Wait(response) is { Error: null } or { Error.Code: (int)ErrorCode.RequestCancelled });
            }
            Assert.Null(client.ShutDown());
            Assert.Equal(0, client.Server.PendingRequestCount);
        }
    }
}

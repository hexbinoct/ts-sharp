// Ported from TypeScript v7.1.2: tsc/internal/api/server_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Api;
using TsSharp.Bundled;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.JsonRpc;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.Tests.Projects.GoTest;

namespace TsSharp.Tests.Api;

public sealed class ServerTests
{
    /// <summary>Does not come back from reading before it is told to.</summary>
    private sealed class BlockingRead : TupleTransport, Protocol, IDisposable
    {
        public readonly ManualResetEventSlim Started = new();
        public readonly ManualResetEventSlim Release = new();

        public (Message? msg, Exception? err) ReadMessage()
        {
            Started.Set();
            Release.Wait();
            return (null, GoErrors.New("read released"));
        }

        public (MessageType msgType, string method, byte[] payload, Exception? err) ReadTuple()
        {
            Started.Set();
            Release.Wait();
            return (MessageType.Unknown, "", [], GoIo.EOF);
        }

        public Exception? WriteTuple(MessageType msgType, string method, ReadOnlySpan<byte> payload) => throw new NotSupportedException();
        public Exception? WriteRequest(ID? id, string method, object? @params) => throw new NotSupportedException();
        public Exception? WriteNotification(string method, object? @params) => throw new NotSupportedException();
        public Exception? WriteResponse(ID? id, object? result) => throw new NotSupportedException();
        public Exception? WriteError(ID? id, ResponseError? err) => throw new NotSupportedException();
        public void Dispose() => Release.Set();
    }

    [Fact]
    public void CancellableProtocol()
    {
        (Context ctx, Action cancel) = Context.WithCancel(Context.Background);
        using var underlying = new BlockingRead();
        var protocol = new CancellableProtocol(ctx, underlying);
        Exception? err = null;
        Task done = go(() => err = protocol.ReadMessage().err);
        waitUntil(() => underlying.Started.IsSet);
        cancel();
        wait(done);
        Assert.True(GoErrors.Is(err, Context.Canceled));
    }

    [Fact]
    public void TupleServerCancellation()
    {
        (Context ctx, Action cancel) = Context.WithCancel(Context.Background);
        using var transport = new BlockingRead();
        var server = new StdioServer(new StdioServerOptions
        {
            Cwd = (RootedDirectoryPath)"/",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            Tuples = transport,
        });
        Exception? err = GoErrors.New("did not end");
        Task done = go(() => err = server.Run(ctx));
        waitUntil(() => transport.Started.IsSet);
        cancel();
        wait(done);
        Assert.Null(err);
    }

    [Fact]
    public void ServerRunError()
    {
        (Context cancelled, Action cancel) = Context.WithCancel(Context.Background);
        cancel();
        Assert.Null(StdioServer.ServerRunError(Context.Background, null)); // EOF
        Assert.Null(StdioServer.ServerRunError(cancelled, Context.Canceled));
        Assert.Same(Context.Canceled, StdioServer.ServerRunError(Context.Background, Context.Canceled)); // of something else
        Assert.Null(StdioServer.ServerRunError(cancelled, GoErrors.New("server failed")));
    }

    /// <summary>What Go's server answers, as text; its own tests do not look at it.</summary>
    [Fact]
    public void DefaultFormatCodeSettings()
    {
        using ApiClient client = ApiClient.Standalone([]);
        (object? result, Exception? err) = client.Session.HandleRequest(Context.Background, "getDefaultFormatCodeSettings", new Json.JsonValue("null"));
        Assert.Null(err);
        Assert.Equal("""
            {
            "baseIndentSize":0,"convertTabsToSpaces":true,"indentSize":4,"indentStyle":"smart","newLineCharacter":"\n","tabSize":4,
            "trimTrailingWhitespace":true,"indentSwitchCase":true,"insertSpaceAfterCommaDelimiter":true,
            "insertSpaceAfterConstructor":false,"insertSpaceAfterFunctionKeywordForAnonymousFunctions":false,
            "insertSpaceAfterKeywordsInControlFlowStatements":true,
            "insertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces":false,
            "insertSpaceAfterOpeningAndBeforeClosingNonemptyBraces":true,
            "insertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets":false,
            "insertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis":false,
            "insertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces":false,"insertSpaceAfterSemicolonInForStatements":true,
            "insertSpaceBeforeAndAfterBinaryOperators":true,"insertSpaceBeforeFunctionParenthesis":false,
            "placeOpenBraceOnNewLineForControlBlocks":false,"placeOpenBraceOnNewLineForFunctions":false,"semicolons":"ignore"
            }
            """.ReplaceLineEndings(""), ApiClient.Write(result));
    }
}

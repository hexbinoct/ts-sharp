// Ported from TypeScript v7.1.2: tsc/internal/lsp/replay_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using TsSharp.Bundled;
using TsSharp.JsonRpc;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TestUtil;
using TsSharp.TsPath;
using TsSharp.Vfs.OsVfs;
using Xunit;
using Message = TsSharp.Lsp.LsProto.Message;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;

namespace TsSharp.Tests.Lsp;

/// <summary>
/// Sends a recorded session to the server, which must answer every request without an error. The flags of the Go test are
/// environment variables: TSSHARP_REPLAY (the recording), TSSHARP_REPLAY_DIR (the project), and TSSHARP_REPLAY_MODE
/// (simple: only opening, changing and closing of files, and the final request; superSimple: only the last opening and
/// the final request). Unlike in Go, nothing is installed with npm.
/// </summary>
public sealed class ReplayTests
{
    /// <param name="Params">JSON, or null.</param>
    private sealed record RawMessage(string Kind, string Method, string? Params)
    {
        internal bool IsInitialization => Method is "initialize" or "initialized";

        internal bool IsExit => Method is "exit" or "shutdown";

        internal bool IsFileEvent => Method is "textDocument/didOpen" or "textDocument/didChange" or "textDocument/didClose";
    }

    [Fact]
    public void Replay()
    {
        string? replay = Environment.GetEnvironmentVariable("TSSHARP_REPLAY");
        Assert.SkipWhen(string.IsNullOrEmpty(replay), "no replay file specified");
        string? testDir = Environment.GetEnvironmentVariable("TSSHARP_REPLAY_DIR");
        Assert.False(string.IsNullOrEmpty(testDir), "TSSHARP_REPLAY_DIR must be specified");
        List<RawMessage> messages = Read(File.ReadAllLines(replay!), testDir!);
        Run(Select(messages, Environment.GetEnvironmentVariable("TSSHARP_REPLAY_MODE")));
    }

    /// <summary>Not in Go: a recording of a few lines, so that the test above is known to work.</summary>
    [Theory]
    [InlineData(null, "initialize initialized didOpen hover didChange didOpen hover hover shutdown exit")]
    [InlineData("simple", "initialize initialized didOpen didChange didOpen hover shutdown exit")]
    [InlineData("superSimple", "initialize initialized didOpen hover shutdown exit")]
    public void ReplayOfAShortRecording(string? mode, string expected)
    {
        string dir = Directory.CreateTempSubdirectory("tssharp-replay").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "tsconfig.json"), "{}");
            const string Hover = """{"kind":"request","method":"textDocument/hover","params":{"textDocument":{"uri":"$URI/a.ts"},"position":{"line":0,"character":6}}}""";
            const string Open = """{"kind":"notification","method":"textDocument/didOpen","params":{"textDocument":{"uri":"$URI/a.ts","languageId":"typescript","version":1,"text":"const x = 1;"}}}""";
            string[] lines =
            [
                """{"rootDirPlaceholder":"$DIR","rootDirUriPlaceholder":"$URI"}""",
                """{"kind":"request","method":"initialize","params":{"processId":null,"rootUri":"$URI","capabilities":{}}}""",
                """{"kind":"notification","method":"initialized","params":{}}""",
                Open.Replace("a.ts", "b.ts"),
                Hover.Replace("a.ts", "b.ts"),
                """{"kind":"notification","method":"textDocument/didChange","params":{"textDocument":{"uri":"$URI/b.ts","version":2},"contentChanges":[{"text":"let y = 2;"}]}}""",
                Open,
                Hover,
                Hover,
                """{"kind":"request","method":"shutdown"}""",
                """{"kind":"notification","method":"exit"}""",
            ];
            List<RawMessage> messages = Select(Read(lines, dir), mode);
            Assert.Equal(expected, string.Join(" ", messages.ConvertAll(static m => m.Method[(m.Method.LastIndexOf('/') + 1)..])));
            Run(messages);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static List<RawMessage> Read(string[] lines, string testDir)
    {
        Assert.True(lines.Length > 0, "replay file is empty");
        string rootDirPlaceholder = "@PROJECT_ROOT@";
        string rootDirUriPlaceholder = "@PROJECT_ROOT_URI@";
        using (JsonDocument first = JsonDocument.Parse(lines[0]))
        {
            if (Text(first, "rootDirPlaceholder") is { Length: > 0 } dir) rootDirPlaceholder = dir;
            if (Text(first, "rootDirUriPlaceholder") is { Length: > 0 } uri) rootDirUriPlaceholder = uri;
        }
        string testDirUri = LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute(testDir)).ToString();
        var messages = new List<RawMessage>();
        foreach (string line in lines.AsSpan(1))
        {
            using JsonDocument message = JsonDocument.Parse(line.Replace(rootDirPlaceholder, testDir).Replace(rootDirUriPlaceholder, testDirUri));
            messages.Add(new RawMessage(Text(message, "kind") ?? "", Text(message, "method") ?? "",
                message.RootElement.TryGetProperty("params", out JsonElement value) ? value.GetRawText() : null));
        }
        return messages;
    }

    private static string? Text(JsonDocument json, string name) =>
        json.RootElement.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;

    private static List<RawMessage> Select(List<RawMessage> messages, string? mode)
    {
        if (mode is not ("simple" or "superSimple")) return messages;
        int first = messages.FindIndex(static m => !m.IsInitialization);
        int last = messages.FindLastIndex(static m => !m.IsExit);
        if (first < 0 || last < first) return messages;
        List<RawMessage> selected = messages.GetRange(0, first);
        int rest;
        if (mode == "simple")
        {
            // The final request may be one of these messages: it is sent once, and not twice as in Go.
            selected.AddRange(messages.GetRange(first, last - first).FindAll(static m => m.IsFileEvent));
            rest = last;
        }
        else
        {
            // We assume here the final request will be for the file that was opened last.
            int open = messages.FindLastIndex(last, last - first + 1, static m => m.Method == "textDocument/didOpen");
            if (open >= 0) selected.Add(messages[open]);
            rest = Math.Max(open + 1, last);
        }
        selected.AddRange(messages.GetRange(rest, messages.Count - rest));
        return selected;
    }

    private static void Run(List<RawMessage> messages)
    {
        using var client = new LspClient(static connection => new ServerOptions
        {
            In = connection,
            Out = connection,
            Err = TextWriter.Null,
            Cwd = TsPathUtil.RootedDirectoryPathFromAbsolute(Environment.CurrentDirectory),
            FS = BundledUtil.WrapFS(OsVfsUtil.FS()),
            TypingsLocation = OsVfsUtil.GetGlobalTypingsCacheLocation(),
        });
        foreach (RawMessage raw in messages)
        {
            Assert.True(raw.Kind is "request" or "notification", "unknown message kind: " + raw.Kind);
            string json = $$"""{"jsonrpc":"2.0","method":{{JsonSerializer.Serialize(raw.Method)}}{{(raw.Params is null ? "" : ",\"params\":" + raw.Params)}}}""";
            (Message? message, Exception? err) = Message.Unmarshal(Encoding.UTF8.GetBytes(json));
            Assert.Null(err);
            RequestMessage request = message!.AsRequest();
            if (raw.Kind == "notification")
            {
                Assert.Null(client.Write(message));
                continue;
            }
            ResponseMessage response = LspClient.Wait(client.Start(new RequestMessage { ID = client.NextID(), Method = request.Method, Params = request.Params }));
            Assert.True(response.Error is null, $"server returned error for method {raw.Method} params {raw.Params}: {response.Error?.Message}");
        }
    }
}

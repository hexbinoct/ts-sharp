// Ported from TypeScript v7.1.2: tsc/internal/api/session_batch_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TsSharp.Api;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using Xunit;
using Program = TsSharp.Compiling.Program;
using static TsSharp.Tests.Projects.GoTest;

namespace TsSharp.Tests.Api;

public sealed class BatchTests
{
    private const string Method = "batchRequests";
    private static readonly object s_ping = new { method = "ping", @params = new { } };

    private static JsonArray Responses(JsonNode page) => page["responses"]!.AsArray();

    [Fact]
    public void HandleBatchRequests()
    {
        using ApiClient client = ApiClient.Standalone([]);
        JsonNode page = client.Call(Method, new { requests = new[] { s_ping, new { method = "unknown", @params = new { } } } });
        Assert.Equal(
            """[{"method":"ping","result":"pong"},{"method":"unknown","result":null,"error":"api: invalid request: unknown API method \"unknown\""}]""",
            ApiClient.ToJson(Responses(page)));
    }

    /// <summary>Go has no session here. We have one that fails while it answers.</summary>
    [Fact]
    public void HandleBatchRequestsRecoversPerRequestPanics()
    {
        var (init, _) = ApiClient.Init([]);
        init.FS = new CallbackFS(init.FS, ["readFile:error"], null);
        using var client = new ApiClient(TsSharp.Api.Session.NewStandaloneSession(init, null));
        JsonArray responses = Responses(client.Call(Method, new { requests = new[] { s_ping, new { method = "createSourceFileFromFile", @params = new { fileName = "/a.ts" } }, s_ping } }));
        Assert.Equal("pong", (string)responses[0]!["result"]!);
        Assert.StartsWith("panic:", (string)responses[1]!["error"]!);
        Assert.Equal("pong", (string)responses[2]!["result"]!);
    }

    [Fact]
    public void BatchResponseEncodesEmptyResult()
    {
        using ApiClient client = ApiClient.Standalone(new() { ["/a.ts"] = "interface A {}" });
        JsonNode snapshot = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { "/a.ts" }, compilerOptions = new { noLib = true } } } });
        JsonNode any = client.Call("getAnyType", ApiClient.In(snapshot));
        JsonNode page = client.Call(Method, new
        {
            requests = new[] { new { method = "getSignaturesOfType", @params = ApiClient.In(snapshot, 0, new { type = (uint)any["id"]!, kind = 0 }) } },
        });
        Assert.Equal("""[{"method":"getSignaturesOfType","result":[]}]""", Responses(page).ToJsonString());
    }

    [Fact]
    public void HandleBatchRequestsPaginatesResponses()
    {
        const int maxResponseBytesPerPage = 150;
        using ApiClient client = ApiClient.Standalone([]);
        JsonNode page = client.Call(Method, new { requests = Enumerable.Repeat(s_ping, 10), maxResponseBytesPerPage });
        var responses = new List<JsonNode?>();
        int pages = 1;
        for (; ; pages++)
        {
            Assert.InRange(page.ToJsonString().Length, 1, maxResponseBytesPerPage);
            responses.AddRange(Responses(page));
            if (page["continuationToken"] is not { } token)
            {
                break;
            }
            page = client.Call(Method, new { continuationToken = (string)token!, maxResponseBytesPerPage });
        }
        Assert.InRange(pages, 2, 10);
        Assert.Equal(10, responses.Count);
        Assert.All(responses, static response => Assert.Equal("pong", (string)response!["result"]!));
    }

    [Fact]
    public void HandleBatchRequestsAllowsOversizedSingleResponse()
    {
        using ApiClient client = ApiClient.Standalone([]);
        JsonNode page = client.Call(Method, new { requests = new[] { s_ping }, maxResponseBytesPerPage = 1 });
        Assert.Single(Responses(page));
        Assert.Null(page["continuationToken"]);
    }

    [Fact]
    public void HandleBatchRequestsPageLimitIsRequestScoped()
    {
        using ApiClient client = ApiClient.Standalone([]);
        JsonNode limited = client.Call(Method, new { requests = new[] { s_ping, s_ping }, maxResponseBytesPerPage = 1 });
        Assert.Single(Responses(limited));
        Assert.NotNull(limited["continuationToken"]);
        JsonNode unlimited = client.Call(Method, new { requests = new[] { s_ping, s_ping } });
        Assert.Equal(2, Responses(unlimited).Count);
        Assert.Null(unlimited["continuationToken"]);
    }

    [Fact]
    public void HandleBatchRequestsRejectsInvalidContinuationToken()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Assert.Contains("invalid batch continuation token", client.Fail(Method, new { continuationToken = "invalid" }));
    }

    [Fact]
    public void HandleBatchRequestsRejectsNestedBatch()
    {
        using ApiClient client = ApiClient.Standalone([]);
        JsonNode page = client.Call(Method, new { requests = new[] { new { method = Method, @params = new { requests = Array.Empty<object>() } } } });
        Assert.Contains("batchRequests cannot be nested", (string)Assert.Single(Responses(page))!["error"]!);
    }
}

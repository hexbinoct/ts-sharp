// What the ported tests of tsc/internal/api call a session with.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TsSharp.Api;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using Xunit;
using ApiSession = TsSharp.Api.Session;
using Program = TsSharp.Compiling.Program;
using SessionInit = TsSharp.Projects.SessionInit;
using JsonValue = TsSharp.Json.JsonValue;
using SessionOptions = TsSharp.Projects.SessionOptions;

namespace TsSharp.Tests.Api;

/// <summary>
/// A session as its clients see it: parameters and results are JSON. Go's tests call the handlers with the parameters as
/// Go has them, and so test less.
/// </summary>
internal sealed class ApiClient(ApiSession session) : IDisposable
{
    private static readonly JsonSerializerOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public ApiSession Session => session;

    public void Dispose() => session.Close();

    /// <summary>A session of its own, and what the test needs of the file system.</summary>
    public static ApiClient Standalone(Dictionary<string, object> files, out SessionUtils utils, string currentDirectory = "/")
    {
        (SessionInit init, utils) = Init(files, currentDirectory);
        return new ApiClient(ApiSession.NewStandaloneSession(init, null));
    }

    public static ApiClient Standalone(Dictionary<string, object> files, string currentDirectory = "/") => Standalone(files, out _, currentDirectory);

    public static ApiClient Of(TsSharp.Projects.Session projectSession) => new(ApiSession.NewLSPSession(projectSession, null));

    public static (SessionInit init, SessionUtils utils) Init(Dictionary<string, object> files, string currentDirectory = "/")
    {
        SessionOptions options = ProjectTestUtil.DefaultOptions();
        return ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(currentDirectory),
            DefaultLibraryPath = options.DefaultLibraryPath,
            TypingsLocation = options.TypingsLocation,
            PositionEncoding = PositionEncodingKind.UTF16,
            WatchEnabled = options.WatchEnabled,
            LoggingEnabled = options.LoggingEnabled,
            PushDiagnosticsEnabled = options.PushDiagnosticsEnabled,
        }, new TypingsInstallerSetup());
    }

    public static string ToJson(object? value) => value is string text && text.StartsWith('{') ? text : JsonSerializer.Serialize(value, s_json);

    public (JsonNode? result, Exception? err) Try(string method, object? @params = null, Context? ctx = null)
    {
        (object? result, Exception? err) = session.HandleRequest(ctx ?? Context.Background, method, new JsonValue(ToJson(@params)));
        return err is null ? (ToNode(result), null) : (null, err);
    }

    public static JsonNode? ToNode(object? result) => JsonNode.Parse(Write(result));

    public static string Write(object? result)
    {
        var w = new LspWriter(256);
        w.Any(result);
        return System.Text.Encoding.UTF8.GetString(w.Written);
    }

    /// <summary>The result of a request that has to succeed. Parameters that are a text are JSON if they are an object.</summary>
    public JsonNode Call(string method, object? @params = null, Context? ctx = null)
    {
        (JsonNode? result, Exception? err) = Try(method, @params, ctx);
        Assert.True(err is null, err?.ToString());
        return result!;
    }

    /// <summary>The error of a request that has to fail, for which the client is to blame.</summary>
    public string Fail(string method, object? @params = null, Context? ctx = null)
    {
        (JsonNode? result, Exception? err) = Try(method, @params, ctx);
        Assert.True(err is not null, result?.ToJsonString());
        Assert.True(GoErrors.Is(err, ApiSession.ErrClientError) || GoErrors.Is(err, ApiSession.ErrInvalidRequest), err.ToString());
        return err.Message;
    }

    public SnapshotData Data(JsonNode response) => session.GetSnapshot((ulong)response["snapshot"]!);

    /// <summary>The program of a project of a response about a snapshot.</summary>
    public Program Program(JsonNode response, int project = 0) => Data(response).GetProgram(response.Project(project));

    /// <summary>The parameters that all requests about a program have.</summary>
    public static JsonObject In(JsonNode response, int project = 0, object? more = null)
    {
        JsonObject result = more is null ? [] : JsonNode.Parse(ToJson(more))!.AsObject();
        result["snapshot"] = (ulong)response["snapshot"]!;
        result["project"] = response.Project(project).Value;
        return result;
    }
}

internal static class ApiResponseExtensions
{
    public static Handle Project(this JsonNode response, int i = 0) => new((ulong)response["projects"]![i]!["handle"]!);

    public static string ProjectID(this JsonNode response, int i = 0) => (string)response["projects"]![i]!["id"]!;
}

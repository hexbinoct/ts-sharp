// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/protocol.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Package contentmappertest provides realistic content mapper implementations used by tests.
//
// UTF16: the Go mappers index Go strings, so their offsets are UTF-8 bytes and they announce PositionEncodingUTF8.
// These mappers index C# strings, so they announce PositionEncodingUTF16; the host normalizes either encoding to the
// same compiler positions, and the encoding is not otherwise observable.
#nullable disable
using System;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.SpanMapping;

namespace TsSharp.TestUtil.ContentMapperTest;

internal abstract class noNotifications : Handler
{
    public abstract (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params);

    public Exception HandleNotification(Context ctx, string method, JsonValue @params) => null;
}

/// <summary>Go: <c>projectLifecycleHandler</c>.</summary>
internal interface projectLifecycleHandler
{
    Exception OpenProject(OpenProjectParams @params);

    void CloseProject(CloseProjectParams @params);
}

internal sealed class staticProjectHandler(Handler handler) : Handler
{
    internal Handler Handler => handler;

    public (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodOpenProject:
            {
                var (p, err) = ContentMapperTestUtil.Decode<OpenProjectParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                if (handler is projectLifecycleHandler lifecycle)
                {
                    err = lifecycle.OpenProject(p);
                    if (err != null)
                    {
                        return (null, err);
                    }
                }
                OptionDiagnosticResult[] diagnostics = null;
                if (p.Options == "{\"plugins\":[{\"name\":1}]}")
                {
                    diagnostics =
                    [
                        new OptionDiagnosticResult
                        {
                            Path = [new JsonValue("\"plugins\""), new JsonValue("0"), new JsonValue("\"name\"")],
                            MessageText = "Option 'name' requires a string.",
                            Code = 123,
                        },
                    ];
                }
                return (new OpenProjectResult { OptionDiagnostics = diagnostics }, null);
            }
            case ContentMapperUtil.MethodCloseProject:
            {
                var (p, err) = ContentMapperTestUtil.Decode<CloseProjectParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                if (handler is projectLifecycleHandler lifecycle)
                {
                    lifecycle.CloseProject(p);
                }
                return (null, null);
            }
            default:
                return handler.HandleRequest(ctx, method, @params);
        }
    }

    public Exception HandleNotification(Context ctx, string method, JsonValue @params) => handler.HandleNotification(ctx, method, @params);
}

public static partial class ContentMapperTestUtil
{
    internal static InitializeResult initializeResult(string source) => new()
    {
        // UTF16: see the file header (Go: PositionEncodingUTF8).
        PositionEncoding = ContentMapperUtil.PositionEncodingUTF16,
        DiagnosticSource = source,
    };

    internal static (MappedOutput output, Exception err) identityMappedOutput(string content)
    {
        int[][] mappings = SpanMapUtil.New(
        [
            new Segment
            {
                VirtualEnd = content.Length,
                OriginalEnd = content.Length,
                Kind = Kind.Verbatim,
                Features = Feature.All,
            },
        ]).Tuples();
        return (new MappedOutput { Text = content, Extension = ".ts", Mappings = mappings }, null);
    }

    /// <summary>Go: <c>json.Unmarshal(params, &amp;p)</c> into a protocol struct.</summary>
    internal static (T value, Exception err) Decode<T>(JsonValue raw) where T : struct, UnmarshalerFrom
    {
        UnmarshalerFrom box = new T();
        Exception err = JsonUtil.Unmarshal(raw.Text ?? "", box);
        return ((T)box, err);
    }

    internal static Exception unexpectedMethod(string method) =>
        GoErrors.New("contentmappertest: unexpected method " + Semver.SemverUtil.GoQuote(method));
}

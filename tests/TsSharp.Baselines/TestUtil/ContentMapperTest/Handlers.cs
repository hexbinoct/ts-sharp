// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/verbatim.go, synthesizing.go, failing.go,
// lisp.go, diagnostic_code_collision.go, dynamic_verbatim.go, duplicate_projection.go, supplemental.go,
// supplemental_diagnostics.go, supplemental_globals.go, supplemental_module.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Threading;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Json;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.TestUtil.ContentMapperTest.ContentMapperTestUtil;

namespace TsSharp.TestUtil.ContentMapperTest;

// ---- verbatim.go ---------------------------------------------------------------------------------------------------

internal class verbatimHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                var (mappedOutput, mapErr) = identityMappedOutput(p.Content ?? "");
                if (mapErr != null)
                {
                    return (null, mapErr);
                }
                return (new TransformResult { MappedOutput = mappedOutput }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

internal sealed class moduleVerbatimHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                var (mappedOutput, mapErr) = identityMappedOutput(p.Content ?? "");
                if (mapErr != null)
                {
                    return (null, mapErr);
                }
                mappedOutput.Extension = ".mts";
                return (new TransformResult { MappedOutput = mappedOutput }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

/// <summary>formatVerbatimHandler maps content to a .cts file when it contains "cjs", and to a .mts file otherwise.</summary>
internal sealed class formatVerbatimHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                var (mappedOutput, mapErr) = identityMappedOutput(p.Content ?? "");
                if (mapErr != null)
                {
                    return (null, mapErr);
                }
                mappedOutput.Extension = (p.Content ?? "").Contains("cjs", StringComparison.Ordinal) ? ".cts" : ".mts";
                return (new TransformResult { MappedOutput = mappedOutput }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- synthesizing.go -----------------------------------------------------------------------------------------------

internal sealed class synthesizingHandler : noNotifications
{
    private const string synthesizedOutput = "export const el = jsxRuntime(Widget);\n";

    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (_, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                int[][] mappings = SpanMapUtil.New(null).Tuples();
                return (new TransformResult { Text = synthesizedOutput, Extension = ".ts", Mappings = mappings }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- failing.go ----------------------------------------------------------------------------------------------------

internal sealed class failingHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params) => method switch
    {
        ContentMapperUtil.MethodInitialize => (initializeResult("mapper"), null),
        ContentMapperUtil.MethodTransform => (null, GoErrors.New("content mapper failed to transform the file")),
        _ => (null, unexpectedMethod(method)),
    };
}

// ---- lisp.go -------------------------------------------------------------------------------------------------------

internal sealed class lispHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("lisp"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                string content = p.Content ?? "";
                string trimmed = content.EndsWith('\n') ? content[..^1] : content;
                if (trimmed != "(+ 1 2 \"oops\")")
                {
                    return (null, GoErrors.New("contentmappertest: unsupported Lisp expression " + Semver.SemverUtil.GoQuote(content)));
                }
                int[][] mappings = SpanMapUtil.New(
                [
                    new Segment { VirtualStart = 0, VirtualEnd = 3, OriginalStart = 1, OriginalEnd = 2, Kind = Kind.Alias, Features = Feature.All },
                    new Segment { VirtualStart = 4, VirtualEnd = 5, OriginalStart = 3, OriginalEnd = 4, Kind = Kind.Verbatim, Features = Feature.All },
                    new Segment { VirtualStart = 7, VirtualEnd = 8, OriginalStart = 5, OriginalEnd = 6, Kind = Kind.Verbatim, Features = Feature.All },
                    new Segment { VirtualStart = 10, VirtualEnd = 16, OriginalStart = 7, OriginalEnd = 13, Kind = Kind.Verbatim, Features = Feature.All },
                ]).Tuples();
                return (new TransformResult { Text = "add(1, 2, \"oops\");", Extension = ".ts", Mappings = mappings }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- diagnostic_code_collision.go ----------------------------------------------------------------------------------

internal sealed class diagnosticCodeCollisionHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                string content = p.Content ?? "";
                var (mappedOutput, mapErr) = identityMappedOutput(content);
                if (mapErr != null)
                {
                    return (null, mapErr);
                }
                int start = content.IndexOf("foo", StringComparison.Ordinal);
                return (new TransformResult
                {
                    MappedOutput = mappedOutput,
                    Diagnostics =
                    [
                        new ProtocolDiagnostic
                        {
                            MessageText = "Mapper diagnostic with a colliding code.",
                            Start = start,
                            Length = "foo".Length,
                            Code = Diagnostics.Function_must_have_an_explicit_return_type_annotation_with_isolatedDeclarations.Code(),
                        },
                    ],
                }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- dynamic_verbatim.go -------------------------------------------------------------------------------------------

/// <summary>ProjectLifecycle records mapper project protocol calls.</summary>
public sealed class ProjectLifecycle
{
    private int opens;
    private int closes;

    public int Opens => Volatile.Read(ref opens);

    public int Closes => Volatile.Read(ref closes);

    internal void AddOpen() => Interlocked.Increment(ref opens);

    internal void AddClose() => Interlocked.Increment(ref closes);
}

internal sealed class dynamicVerbatimHandler(ProjectLifecycle lifecycle) : verbatimHandler
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodOpenProject:
            {
                lifecycle?.AddOpen();
                var (p, err) = Decode<OpenProjectParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                string identity = (p.ConfigFileName ?? "") + ":" + (p.Options ?? "");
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
                string watchDirectory = TsPathUtil.GetDirectoryPath(p.ConfigFileName ?? "");
                if (watchDirectory == "")
                {
                    watchDirectory = "/";
                }
                return (new OpenProjectResult
                {
                    ConfigIdentity = identity,
                    WatchedFiles = [TsPathUtil.CombinePaths(watchDirectory, "mapper.config.json")],
                    OptionDiagnostics = diagnostics,
                }, null);
            }
            case ContentMapperUtil.MethodCloseProject:
                lifecycle?.AddClose();
                return (null, null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                if (string.IsNullOrEmpty(p.ProjectHandle))
                {
                    return (null, GoErrors.New("content mapper transform requires a project handle"));
                }
                break;
            }
        }
        return base.HandleRequest(ctx, method, @params);
    }
}

// ---- duplicate_projection.go ---------------------------------------------------------------------------------------

/// <summary>
/// duplicateProjectionHandler emits the original content as both the canonical output and a supplemental one, so a
/// single original span has an identical counterpart in two distinct virtual source files that share an
/// OriginalFileName. An edit to that span is therefore recorded once per projection.
/// </summary>
internal sealed class duplicateProjectionHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                var (canonical, canonicalErr) = identityMappedOutput(p.Content ?? "");
                if (canonicalErr != null)
                {
                    return (null, canonicalErr);
                }
                var (supplemental, supplementalErr) = identityMappedOutput(p.Content ?? "");
                if (supplementalErr != null)
                {
                    return (null, supplementalErr);
                }
                return (new TransformResult { MappedOutput = canonical, Supplemental = [new SupplementalOutput { MappedOutput = supplemental }] }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- supplemental.go -----------------------------------------------------------------------------------------------

internal sealed class supplementalHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                var (mappedOutput, mapErr) = identityMappedOutput(p.Content ?? "");
                if (mapErr != null)
                {
                    return (null, mapErr);
                }
                return (new TransformResult
                {
                    Text = "export {};",
                    Extension = ".ts",
                    Supplemental = [new SupplementalOutput { MappedOutput = mappedOutput }],
                }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- supplemental_diagnostics.go -----------------------------------------------------------------------------------

internal sealed class supplementalDiagnosticsHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                const string prefix = "missingSupplementalGlobal;\n";
                string content = p.Content ?? "";
                int[][] mappings = SpanMapUtil.New(
                [
                    new Segment
                    {
                        VirtualStart = prefix.Length,
                        VirtualEnd = prefix.Length + content.Length,
                        OriginalEnd = content.Length,
                        Kind = Kind.Verbatim,
                        Features = Feature.All,
                    },
                ]).Tuples();
                return (new TransformResult
                {
                    Text = "export {};",
                    Extension = ".ts",
                    Supplemental = [new SupplementalOutput { Text = prefix + content, Extension = ".ts", Mappings = mappings }],
                }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- supplemental_globals.go ---------------------------------------------------------------------------------------

internal sealed class supplementalGlobalsHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                string fileName = p.FileName ?? "";
                string supplemental;
                if (fileName.EndsWith("/a.vue", StringComparison.Ordinal))
                {
                    supplemental = "/// <reference path=\"./extra.d.ts\" />\ninterface Shared extends Extra { value: string }";
                }
                else if (fileName.EndsWith("/b.vue", StringComparison.Ordinal))
                {
                    supplemental = "declare const shared: Shared;";
                }
                else
                {
                    return (null, GoErrors.New("contentmappertest: unexpected supplemental global input " + Semver.SemverUtil.GoQuote(fileName)));
                }
                return (new TransformResult
                {
                    Text = "export default shared.value;",
                    Extension = ".ts",
                    Supplemental = [new SupplementalOutput { Text = supplemental, Extension = ".ts" }],
                }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- supplemental_module.go ----------------------------------------------------------------------------------------

internal sealed class supplementalModuleHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (_, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                return (new TransformResult
                {
                    Text = "export default 1;",
                    Extension = ".ts",
                    Supplemental = [new SupplementalOutput { Text = "export const privateValue: number = \"wrong\";", Extension = ".ts" }],
                }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

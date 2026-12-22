// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/host_test.go
// The mappers are served in-process over GoNet.Pipe, as in Go (no external process is needed).
// Go's testing/synctest bubbles have no .NET equivalent: where a test waited for every goroutine to block, it waits for
// the specific event with a timeout; the initialize timeout test runs the real 5 second timeout.
// UTF16: TestRunnerPositionEncodings expects UTF-16 offsets where Go expects UTF-8 byte offsets (our AST positions).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.JsonRpc;
using TsSharp.Localization;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Xunit;
using AstMappedDiagnosticDirectivePolicy = TsSharp.Ast.MappedDiagnosticDirectivePolicy;
using Locale = TsSharp.Localization.Locale;
using Mapper = TsSharp.ContentMapping.Mapper;

namespace TsSharp.Tests.ContentMapping;

public sealed class HostTests
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    private static RootedFilePath F(string s) => TsPathUtil.RootedFilePathFromNormalized(s);

    private static Request Req(string fileName, string content) => new() { FileName = F(fileName), Content = content };

    private static (T value, Exception err) Decode<T>(JsonValue raw) where T : struct, UnmarshalerFrom
    {
        UnmarshalerFrom box = new T();
        Exception err = JsonUtil.Unmarshal(raw.Text ?? "", box);
        return ((T)box, err);
    }

    private static bool Wait(ManualResetEventSlim e, TimeSpan timeout) => e.Wait(timeout, TestContext.Current.CancellationToken);

    [Fact]
    public void TestMappedOutputMappingsJSON()
    {
        var output = new MappedOutput
        {
            Text = "abcde",
            Extension = ".ts",
            Mappings =
            [
                [0, 3, 10, 3, (int)Kind.Verbatim],
                [3, 2, 20, 2, (int)Kind.Alias, (int)Feature.None],
            ],
        };
        var (data, err) = JsonUtil.Marshal(output);
        Assert.Null(err);
        Assert.Equal("{\"text\":\"abcde\",\"extension\":\".ts\",\"mappings\":[[0,3,10,3,0],[3,2,20,2,2,0]]}", data);
        var (decoded, decodeErr) = Decode<MappedOutput>(new JsonValue(data));
        Assert.Null(decodeErr);
        Assert.Equal(output.Text, decoded.Text);
        Assert.Equal(output.Extension, decoded.Extension);
        Assert.Equal(output.Mappings, decoded.Mappings);
        Assert.Null(decoded.DiagnosticDirectives);

        foreach (string text in new[]
        {
            "{\"text\":\"\",\"extension\":\".ts\"}",
            "{\"text\":\"\",\"extension\":\".ts\",\"mappings\":null}",
            "{\"text\":\"\",\"extension\":\".ts\",\"mappings\":[]}",
        })
        {
            var (empty, emptyErr) = Decode<MappedOutput>(new JsonValue(text));
            Assert.Null(emptyErr);
            Assert.Equal(0, empty.Mappings?.Length ?? 0);
        }
        foreach (string text in new[]
        {
            "{\"mappings\":[[0,1,0,1,\"verbatim\"]]}",
            "{\"mappings\":[[0,2147483648,0,1,0]]}",
        })
        {
            var (_, invalidErr) = Decode<MappedOutput>(new JsonValue(text));
            Assert.NotNull(invalidErr);
        }
    }

    [Fact]
    public void TestEmptyOutputExtensionsOverrideSurvivesSerialization()
    {
        var definition = new Definition { Package = "mapper", Extensions = [".vue"], OutputExtensions = new Dictionary<string, string>() };
        var (data, err) = JsonUtil.Marshal(definition);
        Assert.Null(err);
        var (parsed, parseErr) = Decode<Definition>(new JsonValue(data));
        Assert.Null(parseErr);
        Assert.NotNull(parsed.OutputExtensions);
        var mapper = new Mapper { Definition = parsed };
        mapper.Manifest.DefaultOutputExtensions = new Dictionary<string, string> { [".vue"] = ".js" };
        Assert.Empty(mapper.Definition.OutputExtensions);
    }

    // fakeMapper is an in-process mapper that transforms content verbatim and reports one diagnostic.
    private sealed class fakeMapper : Handler
    {
        public (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
        {
            switch (method)
            {
                case ContentMapperUtil.MethodInitialize:
                    return (new InitializeResult { PositionEncoding = ContentMapperUtil.PositionEncodingUTF8, DiagnosticSource = "vue" }, null);
                case ContentMapperUtil.MethodTransform:
                    var (p, err) = Decode<TransformParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    int[][] mappings = SpanMapUtil.New([new Segment { VirtualEnd = p.Content.Length, OriginalEnd = p.Content.Length, Kind = Kind.Verbatim }]).Tuples();
                    return (new TransformResult
                    {
                        Text = p.Content,
                        Extension = ".ts",
                        Mappings = mappings,
                        Diagnostics = [new ProtocolDiagnostic { MessageText = "boom", Start = 0, Length = Math.Min(3, p.Content.Length), Code = 9999 }],
                    }, null);
                default:
                    return (null, GoErrors.New("unexpected method " + method));
            }
        }

        public Exception HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    private sealed class responseMapper(Func<TransformParams, object> response) : Handler
    {
        public (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
        {
            switch (method)
            {
                case ContentMapperUtil.MethodInitialize:
                    return (new InitializeResult { PositionEncoding = ContentMapperUtil.PositionEncodingUTF8, DiagnosticSource = "mapper" }, null);
                case ContentMapperUtil.MethodTransform:
                    var (p, err) = Decode<TransformParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    return (response(p), null);
                default:
                    return (null, GoErrors.New("unexpected method " + method));
            }
        }

        public Exception HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    private static DiagnosticDirectives protocolDiagnosticDirectives(MappedDiagnosticDirective[] directives, params UnusedExpectDirectiveDiagnostic[] unused) => new()
    {
        UnusedExpectDirectiveDiagnostics = unused.Length == 0 ? null : unused,
        Directives = directives,
    };

    private sealed class unicodeMapper(string encoding, string source = null) : Handler
    {
        public (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
        {
            switch (method)
            {
                case ContentMapperUtil.MethodInitialize:
                {
                    var (p, err) = Decode<InitializeParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    bool offered = Array.IndexOf(p.PositionEncodings ?? [], encoding) >= 0;
                    if (!offered && (encoding == ContentMapperUtil.PositionEncodingUTF8 || encoding == ContentMapperUtil.PositionEncodingUTF16))
                    {
                        return (null, GoErrors.New("position encoding \"" + encoding + "\" was not offered"));
                    }
                    return (new InitializeResult { PositionEncoding = encoding, DiagnosticSource = source ?? "mapper" }, null);
                }
                case ContentMapperUtil.MethodTransform:
                {
                    var (p, err) = Decode<TransformParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    int emojiLength, textLength;
                    switch (encoding)
                    {
                        case ContentMapperUtil.PositionEncodingUTF8:
                            (emojiLength, textLength) = (2, 3);
                            break;
                        case ContentMapperUtil.PositionEncodingUTF16:
                            (emojiLength, textLength) = (1, 2);
                            break;
                        default:
                            return (new TransformResult { Text = p.Content, Extension = ".ts" }, null);
                    }
                    int[][] mappings =
                    [
                        [0, emojiLength, 0, emojiLength, (int)Kind.Verbatim],
                        [emojiLength, textLength - emojiLength, emojiLength, textLength - emojiLength, (int)Kind.Verbatim],
                    ];
                    return (new TransformResult
                    {
                        Text = p.Content,
                        Extension = ".ts",
                        Mappings = mappings,
                        DiagnosticDirectives = protocolDiagnosticDirectives(
                        [
                            new MappedDiagnosticDirective
                            {
                                OriginalStart = emojiLength,
                                OriginalLength = textLength - emojiLength,
                                VirtualStart = emojiLength,
                                VirtualEnd = textLength,
                                Policy = DiagnosticDirectivePolicy.Ignore,
                            },
                        ]),
                        Diagnostics = [new ProtocolDiagnostic { MessageText = "after non-ASCII character", Start = emojiLength, Length = textLength - emojiLength, Code = 1001 }],
                    }, null);
                }
                default:
                    return (null, GoErrors.New("unexpected method " + method));
            }
        }

        public Exception HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    private sealed class invalidDiagnosticMapper(string encoding) : Handler
    {
        public (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params) => method switch
        {
            ContentMapperUtil.MethodInitialize => (new InitializeResult { PositionEncoding = encoding, DiagnosticSource = "mapper" }, null),
            ContentMapperUtil.MethodTransform => (new TransformResult
            {
                Extension = ".ts",
                Diagnostics = [new ProtocolDiagnostic { MessageText = "invalid boundary", Start = 1, Code = 1002 }],
            }, null),
            _ => (null, GoErrors.New("unexpected method " + method)),
        };

        public Exception HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    /// <summary>Go: the handlesProjects() marker method.</summary>
    private interface handlesProjects;

    private sealed class noOpProjectMapper(Handler handler) : Handler
    {
        public (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params) => method switch
        {
            ContentMapperUtil.MethodOpenProject => (new OpenProjectResult(), null),
            ContentMapperUtil.MethodCloseProject => (null, null),
            _ => handler.HandleRequest(ctx, method, @params),
        };

        public Exception HandleNotification(Context ctx, string method, JsonValue @params) => handler.HandleNotification(ctx, method, @params);
    }

    // fakeSpawner serves each spawn request with an in-process mapper over a net.Pipe, counting spawns so
    // tests can assert process consolidation. When handler is nil it serves a fakeMapper.
    private sealed class fakeSpawner : Spawner
    {
        public int spawns;
        public int closes;
        public Handler handler;

        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr)
        {
            Interlocked.Increment(ref spawns);
            Handler h = handler ?? new fakeMapper();
            if (h is not handlesProjects)
            {
                h = new noOpProjectMapper(h);
            }
            var (client, server) = GoNet.Pipe();
            GoRoutine.Go(() => _ = IpcUtil.NewAsyncConn(server, h).Run(Context.Background));
            return (new countingReadWriteCloser(client, this), null);
        }

        public int Spawns => Volatile.Read(ref spawns);

        public int Closes => Volatile.Read(ref closes);
    }

    private sealed class countingReadWriteCloser(IGoReadWriteCloser inner, fakeSpawner owner) : IGoReadWriteCloser
    {
        private int once;

        public (int n, Exception err) Read(Span<byte> p) => inner.Read(p);

        public (int n, Exception err) Write(ReadOnlySpan<byte> p) => inner.Write(p);

        public Exception Close()
        {
            if (Interlocked.Exchange(ref once, 1) == 0)
            {
                Interlocked.Increment(ref owner.closes);
            }
            return inner.Close();
        }
    }

    [Fact]
    public void TestRunnerTransform()
    {
        Host r = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner(), Locale.Default);
        try
        {
            var mapper = new Mapper { Extensions = [".vue"], Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"] };
            var (result, err) = r.Transform(mapper, Req("/a.vue", "export const x = 1;"));
            Assert.Null(err);
            Assert.Equal("export const x = 1;", result.Text);
            Assert.Equal(".ts", result.VirtualExtension);
            Assert.NotNull(result.Mappings);
            Assert.Single(result.Diagnostics);
            Assert.Equal(9999, result.Diagnostics[0].Code());
            Assert.Equal("vue", result.Diagnostics[0].Source());
        }
        finally
        {
            r.Close();
        }
    }

    [Fact]
    public void TestHostLogging()
    {
        var logs = new List<string>();
        void logger(string message)
        {
            lock (logs)
            {
                logs.Add(message);
            }
        }
        var spawner = new SpawnerFunc((command, dir, stderr) =>
        {
            _ = stderr.Write("mapper diagnostic\n"u8);
            return new fakeSpawner().Spawn(command, dir, stderr);
        });
        Host host = ContentMapperUtil.NewHostWithOptions(Context.Background, spawner, Locale.Default, new HostOptions { Logger = logger });
        try
        {
            var mapper = new Mapper { Package = "configured", Extensions = [".vue"], Name = "resolved", Version = "1.0.0", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/a.vue", "export const x = 1;"));
            Assert.Null(err);
        }
        finally
        {
            host.Close();
        }

        string joined;
        lock (logs)
        {
            joined = string.Join("\n", logs);
        }
        Assert.Contains("[content mapper: resolved] send: {\"jsonrpc\":\"2.0\",\"id\":\"api1\",\"method\":\"initialize\"", joined, StringComparison.Ordinal);
        Assert.Contains("[content mapper: resolved] receive: {\"jsonrpc\":\"2.0\",\"id\":\"api1\",\"result\":", joined, StringComparison.Ordinal);
        Assert.Contains("[content mapper: resolved] stderr: mapper diagnostic", joined, StringComparison.Ordinal);
    }

    [Fact]
    public void TestHostDiscardsStderrWithoutLogging()
    {
        var spawner = new SpawnerFunc((command, dir, stderr) =>
        {
            Assert.Same(GoIo.Discard, stderr);
            return new fakeSpawner().Spawn(command, dir, stderr);
        });
        Host host = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var mapper = new Mapper { Package = "configured", Extensions = [".vue"], Name = "resolved", Version = "1.0.0", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/a.vue", "export const x = 1;"));
            Assert.Null(err);
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestMapperDiagnosticName()
    {
        Assert.Equal("resolved", new Mapper { Package = "configured", Name = "resolved", ContributionID = "contributed" }.DiagnosticName());
        Assert.Equal("configured", new Mapper { Package = "configured", ContributionID = "contributed" }.DiagnosticName());
        Assert.Equal("contributed", new Mapper { ContributionID = "contributed" }.DiagnosticName());
    }

    [Fact]
    public void TestRunnerTransformResponseValidation_MalformedResultFailsTheRequest()
    {
        Request request = Req("/a.vue", "a");
        var mapper = new Mapper { Extensions = [".vue"], Name = "mapper", Exec = ["mapper"] };
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner
        {
            handler = new responseMapper(p => new Dictionary<string, object> { ["text"] = 1 }),
        }, Locale.Default);
        try
        {
            var (_, err) = host.Transform(mapper, request);
            Assert.NotNull(err);
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestHostClosesProcessWhenReadLoopFails()
    {
        var closed = new ManualResetEventSlim();
        var spawner = new SpawnerFunc((command, dir, stderr) =>
        {
            var (client, server) = GoNet.Pipe();
            GoRoutine.Go(() =>
            {
                try
                {
                    JSONRPCProtocol protocol = IpcUtil.NewJSONRPCProtocol(server);
                    var (message, err) = protocol.ReadMessage();
                    if (err == null && message.Method == ContentMapperUtil.MethodInitialize)
                    {
                        _ = protocol.WriteResponse(message.ID, new InitializeResult { PositionEncoding = ContentMapperUtil.PositionEncodingUTF8, DiagnosticSource = "mapper" });
                        _ = server.Write("oops\n"u8);
                    }
                }
                finally
                {
                    server.Close();
                }
            });
            return (new closeSignalReadWriteCloser(client, closed), null);
        });
        Host host = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = "mapper", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/a.vue", ""));
            Assert.NotNull(err);
            Assert.True(Wait(closed, s_wait));
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestHostReportsInitializationTimeoutBeforeClosingProcess()
    {
        var testDone = new ManualResetEventSlim();
        var spawner = new SpawnerFunc((command, dir, stderr) =>
        {
            var (client, server) = GoNet.Pipe();
            GoRoutine.Go(() =>
            {
                try
                {
                    _ = IpcUtil.NewJSONRPCProtocol(server).ReadMessage();
                    testDone.Wait();
                }
                finally
                {
                    server.Close();
                }
            });
            return (new exitOnCloseReadWriteCloser(client), null);
        });
        Host host = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = "mapper", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/a.vue", ""));
            var (initializeError, ok) = GoErrors.AsType<InitializeError>(err);
            Assert.True(ok, "expected InitializeError, got " + GoErrors.Error(err));
            Assert.Equal(InitializeErrorKind.NoResponse, initializeError.Kind);
        }
        finally
        {
            testDone.Set();
            host.Close();
        }
    }

    [Fact]
    public void TestHostReportsProcessExitBeforeInitialization()
    {
        var spawner = new SpawnerFunc((command, dir, stderr) =>
        {
            var (client, server) = GoNet.Pipe();
            Assert.Null(server.Close());
            return (new exitedReadWriteCloser(client, 42), null);
        });
        Host host = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = "mapper", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/a.vue", ""));
            var (initializeError, ok) = GoErrors.AsType<InitializeError>(err);
            Assert.True(ok, "expected InitializeError, got " + GoErrors.Error(err));
            Assert.Equal(InitializeErrorKind.ProcessExit, initializeError.Kind);
            Assert.Equal(42, initializeError.ExitCode);
        }
        finally
        {
            host.Close();
        }
    }

    private sealed class exitedReadWriteCloser(IGoReadWriteCloser inner, int exitCode) : IGoReadWriteCloser, processExitState
    {
        public (int n, Exception err) Read(Span<byte> p) => inner.Read(p);

        public (int n, Exception err) Write(ReadOnlySpan<byte> p) => inner.Write(p);

        public Exception Close() => inner.Close();

        public (int code, bool exited) ExitCode() => (exitCode, true);
    }

    private sealed class exitOnCloseReadWriteCloser(IGoReadWriteCloser inner) : IGoReadWriteCloser, processExitState
    {
        private int exited;

        public (int n, Exception err) Read(Span<byte> p) => inner.Read(p);

        public (int n, Exception err) Write(ReadOnlySpan<byte> p) => inner.Write(p);

        public Exception Close()
        {
            Volatile.Write(ref exited, 1);
            return inner.Close();
        }

        public (int code, bool exited) ExitCode() => (1, Volatile.Read(ref exited) != 0);
    }

    private sealed class closeSignalReadWriteCloser(IGoReadWriteCloser inner, ManualResetEventSlim closed) : IGoReadWriteCloser
    {
        public (int n, Exception err) Read(Span<byte> p) => inner.Read(p);

        public (int n, Exception err) Write(ReadOnlySpan<byte> p) => inner.Write(p);

        public Exception Close()
        {
            Exception err = inner.Close();
            closed.Set();
            return err;
        }
    }

    private static (Result result, Exception err) transformWithOutput(MappedOutput output)
    {
        Request request = Req("/a.vue", "directive\nsource");
        var mapper = new Mapper { Extensions = [".vue"], Name = "mapper", Exec = ["mapper"] };
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner
        {
            handler = new responseMapper(p => new TransformResult { MappedOutput = output }),
        }, Locale.Default);
        try
        {
            return host.Transform(mapper, request);
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestRunnerTransformDiagnosticDirectives()
    {
        var (result, err) = transformWithOutput(new MappedOutput
        {
            Text = "virtual source",
            Extension = ".ts",
            DiagnosticDirectives = protocolDiagnosticDirectives(
            [
                new MappedDiagnosticDirective { OriginalStart = 0, OriginalLength = 9, VirtualStart = 8, VirtualEnd = 14, Policy = DiagnosticDirectivePolicy.Expect },
            ], new UnusedExpectDirectiveDiagnostic { Code = 2578, MessageText = "Unused framework directive." }),
        });
        Assert.Null(err);
        Assert.Single(result.DiagnosticDirectives);
        var directive = result.DiagnosticDirectives[0];
        Assert.Equal(0, directive.OriginalRange.Pos);
        Assert.Equal(9, directive.OriginalRange.End);
        Assert.Equal(8, directive.VirtualRange.Pos);
        Assert.Equal(14, directive.VirtualRange.End);
        Assert.Equal(AstMappedDiagnosticDirectivePolicy.Expect, directive.Policy);
        Assert.Equal(2578, directive.UnusedCode);
        Assert.Equal("Unused framework directive.", directive.UnusedMessageText);
        Assert.Equal("mapper", directive.Source);

        (result, err) = transformWithOutput(new MappedOutput
        {
            Text = "virtual source",
            Extension = ".ts",
            DiagnosticDirectives = protocolDiagnosticDirectives(
            [
                new MappedDiagnosticDirective { OriginalLength = 9, VirtualStart = 8, VirtualEnd = 14, Policy = DiagnosticDirectivePolicy.Expect, UnusedExpectDirectiveIndex = 1 },
            ],
            new UnusedExpectDirectiveDiagnostic { Code = 1, MessageText = "first" },
            new UnusedExpectDirectiveDiagnostic { Code = 2, MessageText = "second" }),
        });
        Assert.Null(err);
        Assert.Equal(2, result.DiagnosticDirectives[0].UnusedCode);
        Assert.Equal("second", result.DiagnosticDirectives[0].UnusedMessageText);

        (_, err) = transformWithOutput(new MappedOutput
        {
            Text = "x",
            Extension = ".ts",
            DiagnosticDirectives = protocolDiagnosticDirectives(
                [new MappedDiagnosticDirective { OriginalStart = -1, Policy = DiagnosticDirectivePolicy.Ignore }],
                new UnusedExpectDirectiveDiagnostic()),
        });
        Assert.Null(err);
    }

    public static TheoryData<string, string> InvalidDirectiveCases => new()
    {
        { "invalid range", "x" },
        { "unknown policy", "x" },
        { "expect requires unused diagnostic", "x" },
        { "multiple unused diagnostics require index", "x" },
        { "original range out of bounds", "x" },
        { "virtual range out of bounds", "x" },
        { "overlap", "abc" },
    };

    [Theory]
    [MemberData(nameof(InvalidDirectiveCases))]
    public void TestRunnerTransformDiagnosticDirectives_Invalid(string name, string text)
    {
        (MappedDiagnosticDirective[] directives, DiagnosticDirectiveErrorKind kind) = name switch
        {
            "invalid range" => (new[] { new MappedDiagnosticDirective { VirtualStart = -1, Policy = DiagnosticDirectivePolicy.Ignore } }, DiagnosticDirectiveErrorKind.InvalidRange),
            "unknown policy" => (new[] { new MappedDiagnosticDirective { Policy = (DiagnosticDirectivePolicy)2 } }, DiagnosticDirectiveErrorKind.InvalidPolicy),
            "expect requires unused diagnostic" => (new[] { new MappedDiagnosticDirective { Policy = DiagnosticDirectivePolicy.Expect } }, DiagnosticDirectiveErrorKind.ExpectMissingUnusedDiagnostic),
            "multiple unused diagnostics require index" => (new[] { new MappedDiagnosticDirective { Policy = DiagnosticDirectivePolicy.Expect } }, DiagnosticDirectiveErrorKind.ExpectMissingUnusedDiagnostic),
            "original range out of bounds" => (new[] { new MappedDiagnosticDirective { OriginalStart = 99, Policy = DiagnosticDirectivePolicy.Expect } }, DiagnosticDirectiveErrorKind.InvalidRange),
            "virtual range out of bounds" => (new[] { new MappedDiagnosticDirective { VirtualStart = 99, Policy = DiagnosticDirectivePolicy.Ignore } }, DiagnosticDirectiveErrorKind.InvalidRange),
            _ => (new[]
            {
                new MappedDiagnosticDirective { VirtualEnd = 2, Policy = DiagnosticDirectivePolicy.Ignore },
                new MappedDiagnosticDirective { VirtualStart = 1, VirtualEnd = 3, Policy = DiagnosticDirectivePolicy.Ignore },
            }, DiagnosticDirectiveErrorKind.Overlap),
        };
        DiagnosticDirectives diagnosticDirectives = protocolDiagnosticDirectives(directives);
        if (name == "original range out of bounds")
        {
            diagnosticDirectives.UnusedExpectDirectiveDiagnostics = [new UnusedExpectDirectiveDiagnostic()];
        }
        else if (name == "multiple unused diagnostics require index")
        {
            diagnosticDirectives.UnusedExpectDirectiveDiagnostics = [new UnusedExpectDirectiveDiagnostic(), new UnusedExpectDirectiveDiagnostic()];
        }
        var (_, transformErr) = transformWithOutput(new MappedOutput { Text = text, Extension = ".ts", DiagnosticDirectives = diagnosticDirectives });
        var (directiveError, ok) = GoErrors.AsType<DiagnosticDirectiveError>(transformErr);
        Assert.True(ok, GoErrors.Error(transformErr));
        Assert.Equal(kind, directiveError.Kind);
    }

    [Fact]
    public void TestMappedDiagnosticDirectiveJSON()
    {
        foreach (var (directive, want) in new[]
        {
            (new MappedDiagnosticDirective { VirtualStart = 8, VirtualEnd = 14, OriginalStart = 0, OriginalLength = 9, Policy = DiagnosticDirectivePolicy.Ignore }, "[0,9,8,14,0]"),
            (new MappedDiagnosticDirective { VirtualStart = 8, VirtualEnd = 14, OriginalStart = 0, OriginalLength = 9, Policy = DiagnosticDirectivePolicy.Expect }, "[0,9,8,14,1]"),
        })
        {
            var (data, err) = JsonUtil.Marshal(directive);
            Assert.Null(err);
            Assert.Equal(want, data);
            var (decoded, decodeErr) = Decode<MappedDiagnosticDirective>(new JsonValue(data));
            Assert.Null(decodeErr);
            Assert.Equal(directive, decoded);
        }

        foreach (string data in new[] { "[0,0,0,0]", "[0,0,0,0,0,1,2]" })
        {
            var (_, err) = Decode<MappedDiagnosticDirective>(new JsonValue(data));
            Assert.NotNull(err);
            Assert.Contains("diagnostic directive tuple", err.Message, StringComparison.Ordinal);
        }

        var diagnosticDirectives = new DiagnosticDirectives
        {
            UnusedExpectDirectiveDiagnostics =
            [
                new UnusedExpectDirectiveDiagnostic { Code = 1, MessageText = "first" },
                new UnusedExpectDirectiveDiagnostic { Code = 2, MessageText = "second" },
            ],
            Directives =
            [
                new MappedDiagnosticDirective { OriginalStart = 2, OriginalLength = 3, VirtualStart = 5, VirtualEnd = 9, Policy = DiagnosticDirectivePolicy.Expect, UnusedExpectDirectiveIndex = 1 },
            ],
        };
        var (json, marshalErr) = JsonUtil.Marshal(diagnosticDirectives);
        Assert.Null(marshalErr);
        Assert.Equal("{\"unusedExpectDirectiveDiagnostics\":[{\"code\":1,\"messageText\":\"first\"},{\"code\":2,\"messageText\":\"second\"}],\"directives\":[[2,3,5,9,1,1]]}", json);
        var decodedDirectives = new DiagnosticDirectives();
        Assert.Null(JsonUtil.Unmarshal(json, decodedDirectives));
        Assert.Equal(diagnosticDirectives.UnusedExpectDirectiveDiagnostics, decodedDirectives.UnusedExpectDirectiveDiagnostics);
        Assert.Equal(diagnosticDirectives.Directives, decodedDirectives.Directives);
    }

    [Fact]
    public void TestRunnerTransformSupplementalOutputs()
    {
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner
        {
            handler = new responseMapper(p => new TransformResult
            {
                Text = "export default 1;",
                Extension = ".ts",
                Supplemental =
                [
                    new SupplementalOutput
                    {
                        Text = "declare const first: string;",
                        Extension = ".ts",
                        DiagnosticDirectives = protocolDiagnosticDirectives([new MappedDiagnosticDirective { VirtualEnd = 7, Policy = DiagnosticDirectivePolicy.Ignore }]),
                    },
                    new SupplementalOutput { Text = "declare const second: number;", Extension = ".mjs" },
                ],
            }),
        }, Locale.Default);
        try
        {
            var mapper = new Mapper { Extensions = [".vue"], Name = "mapper", Exec = ["mapper"] };
            var (result, err) = host.Transform(mapper, Req("/component.vue", "component"));
            Assert.Null(err);
            Assert.Equal(2, result.Supplemental.Length);
            Assert.Equal("declare const first: string;", result.Supplemental[0].Text);
            Assert.Equal(".ts", result.Supplemental[0].VirtualExtension);
            Assert.NotNull(result.Supplemental[0].Mappings);
            Assert.Single(result.Supplemental[0].DiagnosticDirectives);
            Assert.Equal(7, result.Supplemental[0].DiagnosticDirectives[0].VirtualRange.End);
            Assert.Equal(".mjs", result.Supplemental[1].VirtualExtension);
            Assert.NotNull(result.Supplemental[1].Mappings);
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestRunnerTransformInvalidSupplementalDiagnosticDirective()
    {
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner
        {
            handler = new responseMapper(p => new TransformResult
            {
                Text = "export {};",
                Extension = ".ts",
                Supplemental =
                [
                    new SupplementalOutput { Text = "export {};", Extension = ".ts" },
                    new SupplementalOutput
                    {
                        Text = "export {};",
                        Extension = ".ts",
                        DiagnosticDirectives = protocolDiagnosticDirectives([new MappedDiagnosticDirective { Policy = DiagnosticDirectivePolicy.Expect }]),
                    },
                ],
            }),
        }, Locale.Default);
        try
        {
            var mapper = new Mapper { Extensions = [".vue"], Name = "mapper", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/component.vue", "component"));
            var (directiveError, ok) = GoErrors.AsType<DiagnosticDirectiveError>(err);
            Assert.True(ok);
            Assert.Equal(DiagnosticDirectiveErrorKind.ExpectMissingUnusedDiagnostic, directiveError.Kind);
            Assert.Equal(0, directiveError.Index);
            Assert.Equal(1, directiveError.SupplementalIndex);
        }
        finally
        {
            host.Close();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestRunnerTransformSpanMapTuples(bool supplemental)
    {
        var output = new MappedOutput { Text = "abcde", Extension = ".ts", Mappings = [[0, 1, 0, 1]] };
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner
        {
            handler = new responseMapper(p =>
            {
                var canonical = new MappedOutput { Text = "abcde", Extension = ".ts" };
                if (supplemental)
                {
                    return new TransformResult { MappedOutput = canonical, Supplemental = [new SupplementalOutput { MappedOutput = output }] };
                }
                return new TransformResult { MappedOutput = output };
            }),
        }, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = "mapper", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/a.vue", "abcde"));
            Assert.Contains("span map segment 0: expected 5 or 6 values, got 4", GoErrors.Error(err), StringComparison.Ordinal);
        }
        finally
        {
            host.Close();
        }
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, ".coffee")]
    [InlineData(true, "")]
    [InlineData(true, ".coffee")]
    public void TestRunnerRejectsInvalidVirtualExtension(bool supplemental, string extension)
    {
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner
        {
            handler = new responseMapper(p =>
            {
                string canonicalExtension = extension;
                SupplementalOutput[] supplementalOutputs = null;
                if (supplemental)
                {
                    canonicalExtension = ".ts";
                    supplementalOutputs = [new SupplementalOutput { Text = "export {};", Extension = extension }];
                }
                return new TransformResult { Text = "export {};", Extension = canonicalExtension, Supplemental = supplementalOutputs };
            }),
        }, Locale.Default);
        try
        {
            var mapper = new Mapper { Extensions = [".vue"], Name = "mapper", Exec = ["mapper"] };
            var (_, err) = host.Transform(mapper, Req("/component.vue", "component"));
            Assert.Contains("invalid virtual extension", GoErrors.Error(err), StringComparison.Ordinal);
        }
        finally
        {
            host.Close();
        }
    }

    [Theory]
    [InlineData(ContentMapperUtil.PositionEncodingUTF8)]
    [InlineData(ContentMapperUtil.PositionEncodingUTF16)]
    public void TestRunnerPositionEncodings(string encoding)
    {
        Host r = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = new unicodeMapper(encoding) }, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = encoding, Exec = ["mapper"] };
            var (result, err) = r.Transform(mapper, Req("/a.vue", "éx"));
            Assert.Null(err);
            // UTF16: Go expects the UTF-8 byte offset 2 (after "é"); our positions are UTF-16 code units, so 1.
            const int afterE = 1;
            Segment[] segments = result.Mappings.Segments();
            Assert.Equal(2, segments.Length);
            Assert.Equal(afterE, segments[0].VirtualEnd);
            Assert.Equal(afterE, segments[0].OriginalEnd);
            Assert.Equal(afterE, segments[1].VirtualStart);
            Assert.Equal(afterE, segments[1].OriginalStart);
            Assert.Equal("éx", result.Text);
            MappingError problem = result.Mappings.Validate(result.Text, "éx");
            Assert.True(problem == null, problem?.Message);
            var (mapped, fidelity) = result.Mappings.VirtualToOriginalPosition(afterE);
            Assert.Equal(afterE, mapped);
            Assert.Equal(Fidelity.Exact, fidelity);
            Assert.Equal(afterE, result.Diagnostics[0].Pos());
            Assert.Equal(afterE + 1, result.Diagnostics[0].End());
            Assert.Equal(afterE, result.DiagnosticDirectives[0].OriginalRange.Pos);
            Assert.Equal(afterE + 1, result.DiagnosticDirectives[0].OriginalRange.End);
            Assert.Equal(afterE, result.DiagnosticDirectives[0].VirtualRange.Pos);
            Assert.Equal(afterE + 1, result.DiagnosticDirectives[0].VirtualRange.End);
        }
        finally
        {
            r.Close();
        }
    }

    [Fact]
    public void TestRunnerRejectsUnsupportedPositionEncoding()
    {
        Host r = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = new unicodeMapper("utf-32") }, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = "invalid", Exec = ["mapper"] };
            var (_, err) = r.Transform(mapper, Req("/a.vue", "x"));
            Assert.Contains("unsupported position encoding", GoErrors.Error(err), StringComparison.Ordinal);
        }
        finally
        {
            r.Close();
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("ts")]
    [InlineData("TS")]
    [InlineData("d.ts")]
    [InlineData("json")]
    [InlineData("typescript")]
    [InlineData("TypeScript")]
    [InlineData("tsc")]
    [InlineData("TSC")]
    public void TestRunnerRejectsInvalidDiagnosticSource(string source)
    {
        Host r = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = new unicodeMapper(ContentMapperUtil.PositionEncodingUTF8, source) }, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = "invalid", Exec = ["mapper"] };
            var (_, err) = r.Transform(mapper, Req("/a.vue", "x"));
            if (source.Trim() == "")
            {
                Assert.Contains("diagnostic source must not be empty", GoErrors.Error(err), StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("is reserved by TypeScript", GoErrors.Error(err), StringComparison.Ordinal);
            }
        }
        finally
        {
            r.Close();
        }
    }

    [Theory]
    [InlineData(ContentMapperUtil.PositionEncodingUTF8, "é")]
    [InlineData(ContentMapperUtil.PositionEncodingUTF16, "😀")]
    public void TestRunnerRejectsPositionsInsideUnicodeCharacters(string encoding, string content)
    {
        Host r = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = new invalidDiagnosticMapper(encoding) }, Locale.Default);
        try
        {
            var mapper = new Mapper { Name = encoding, Exec = ["mapper"] };
            var (_, err) = r.Transform(mapper, Req("/a.vue", content));
            Assert.Contains("splits a Unicode code point", GoErrors.Error(err), StringComparison.Ordinal);
        }
        finally
        {
            r.Close();
        }
    }

    [Fact]
    public void TestRunnerConsolidatesByIdentity()
    {
        var spawner = new fakeSpawner();
        Host r = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            // Two logically-separate mappers with the same identity share one process.
            var vueA = new Mapper { Package = "a", Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"] };
            var vueB = new Mapper { Package = "b", Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"] };
            var svelte = new Mapper { Name = "svelte", Version = "2.0.0", Exec = ["svelte-mapper"] };
            Project project = r.Project(new ProjectSpec { Mappers = [vueA, vueB, svelte], CompilerOptions = new CompilerOptions() });
            try
            {
                foreach (Mapper m in new[] { vueA, vueB, vueA, svelte })
                {
                    var (_, err) = project.Transform(m, Req("/x", "y"));
                    Assert.Null(err);
                }
                Assert.Equal(2, spawner.Spawns);
            }
            finally
            {
                project.Close();
            }
        }
        finally
        {
            r.Close();
        }
    }

    [Fact]
    public void TestRunnerLeaseLifecycle()
    {
        var spawner = new fakeSpawner();
        Host r = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var vueA = new Mapper { Package = "a", Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"] };
            var vueB = new Mapper { Package = "b", Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"] };
            var svelte = new Mapper { Name = "svelte", Version = "2.0.0", Exec = ["svelte-mapper"] };

            Action releaseVueA = r.Acquire([vueA, vueA]);
            Action releaseVueB = r.Acquire([vueB]);
            Action releaseSvelte = r.Acquire([svelte]);
            foreach (Mapper mapper in new[] { vueA, svelte })
            {
                var (_, err) = r.Transform(mapper, Req("/x", "y"));
                Assert.Null(err);
            }
            Assert.Equal(2, spawner.Spawns);

            releaseVueA();
            Assert.True(spawner.Closes == 0, "shared vue process should remain owned");
            releaseSvelte();
            Assert.True(spawner.Closes == 1, "final release should close the process");
            releaseVueB();
            releaseVueB();
            Assert.True(spawner.Closes == 2, "final vue owner should close once");

            Action releaseNew = r.Acquire([vueA]);
            var (_, err2) = r.Transform(vueA, Req("/x", "y"));
            Assert.Null(err2);
            Assert.True(spawner.Spawns == 3, "reacquiring should spawn a fresh process lazily");
            releaseNew();
            Assert.Equal(3, spawner.Closes);
        }
        finally
        {
            r.Close();
        }
    }

    // recordingMapper captures project configuration and lifecycle requests for host protocol tests.
    private class recordingMapper : Handler, handlesProjects
    {
        public readonly Lock mu = new();
        public string received;
        public string receivedOptions;
        public string receivedLocale;
        public List<string> projectHandles = [];
        public List<string> closedHandles = [];
        public string transformHandle;
        public string transformParams;
        public string[] watchedFiles;
        public string configIdentity; // Go: *string (null when unset)
        public bool dynamicConfig;
        public OptionDiagnosticResult[] optionDiagnostics;

        public virtual (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
        {
            switch (method)
            {
                case ContentMapperUtil.MethodInitialize:
                {
                    var (p, err) = Decode<InitializeParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    lock (mu)
                    {
                        receivedLocale = p.Locale ?? "";
                    }
                    return (new InitializeResult { PositionEncoding = ContentMapperUtil.PositionEncodingUTF8, DiagnosticSource = "mapper" }, null);
                }
                case ContentMapperUtil.MethodOpenProject:
                {
                    var (p, err) = Decode<OpenProjectParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    var (raw, marshalErr) = JsonUtil.Marshal(new JsonValue(p.CompilerOptions));
                    if (marshalErr != null)
                    {
                        return (null, marshalErr);
                    }
                    string[] watched;
                    bool dynamic;
                    string configIdentityOverride;
                    OptionDiagnosticResult[] diagnostics;
                    lock (mu)
                    {
                        projectHandles.Add(p.ProjectHandle);
                        received = raw;
                        receivedOptions = p.Options ?? "";
                        watched = watchedFiles;
                        dynamic = dynamicConfig;
                        configIdentityOverride = configIdentity;
                        diagnostics = optionDiagnostics;
                    }
                    if (!dynamic && watched == null && configIdentityOverride == null && (diagnostics?.Length ?? 0) == 0)
                    {
                        return (new OpenProjectResult(), null);
                    }
                    if (dynamic && watched == null)
                    {
                        watched = [TsPathUtil.CombinePaths(TsPathUtil.GetDirectoryPath(p.ConfigFileName ?? ""), "mapper.config.js")];
                    }
                    string identity = "";
                    if (dynamic)
                    {
                        identity = "config:" + (p.Options ?? "");
                    }
                    if (configIdentityOverride != null)
                    {
                        identity = configIdentityOverride;
                    }
                    return (new OpenProjectResult { ConfigIdentity = identity, WatchedFiles = watched, OptionDiagnostics = diagnostics }, null);
                }
                case ContentMapperUtil.MethodCloseProject:
                {
                    var (p, err) = Decode<CloseProjectParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    lock (mu)
                    {
                        closedHandles.Add(p.ProjectHandle);
                    }
                    return (null, null);
                }
                case ContentMapperUtil.MethodTransform:
                {
                    var (p, err) = Decode<TransformParams>(@params);
                    if (err != null)
                    {
                        return (null, err);
                    }
                    lock (mu)
                    {
                        transformHandle = p.ProjectHandle;
                        transformParams = @params.Text;
                    }
                    return (new TransformResult { Text = p.Content, Extension = ".ts" }, null);
                }
                default:
                    return (null, GoErrors.New("unexpected method " + method));
            }
        }

        public Exception HandleNotification(Context ctx, string method, JsonValue @params) => null;
    }

    private sealed class blockingMapper(string method) : recordingMapper
    {
        public readonly ManualResetEventSlim started = new();
        public readonly ManualResetEventSlim proceed = new();

        public override (object result, Exception err) HandleRequest(Context ctx, string m, JsonValue @params)
        {
            if (m == method)
            {
                started.Set();
                proceed.Wait();
            }
            return base.HandleRequest(ctx, m, @params);
        }
    }

    [Fact]
    public void TestProjectLifecycle()
    {
        var mapperProcess = new recordingMapper { dynamicConfig = true };
        var spawner = new fakeSpawner { handler = mapperProcess };
        Host host = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var staticMapper = new Mapper { Options = "{\"mode\":\"static\"}", Name = "static", Version = "1.0.0", Exec = ["mapper"] };
            Project staticProject = host.Project(new ProjectSpec { ConfigFileName = F("/repo/tsconfig.json"), Mappers = [staticMapper], CompilerOptions = new CompilerOptions() });
            Assert.True(spawner.Spawns == 0, "static identity should not spawn the mapper");
            var (staticIdentities, err) = staticProject.Identities();
            Assert.Null(err);
            Assert.Single(staticIdentities);
            Assert.Null(staticProject.Close());

            var dynamicA = new Mapper { Options = "{\"mode\":\"a\"}", Name = "dynamic", Version = "1.0.0", Exec = ["mapper"], CompilerOptions = ["jsx"], DynamicConfig = true };
            var dynamicB = new Mapper { Options = "{\"mode\":\"b\"}", Name = "dynamic", Version = "1.0.0", Exec = ["mapper"], DynamicConfig = true };
            var dynamicAOptions = new CompilerOptions();
            Project projectA = host.Project(new ProjectSpec { ConfigFileName = F("/repo/a/tsconfig.json"), Mappers = [dynamicA, dynamicB], CompilerOptions = dynamicAOptions });
            Project projectAReversed = host.Project(new ProjectSpec { ConfigFileName = F("/repo/reversed/tsconfig.json"), Mappers = [dynamicB, dynamicA], CompilerOptions = dynamicAOptions });
            Project projectDifferentOptions = host.Project(new ProjectSpec { ConfigFileName = F("/repo/options/tsconfig.json"), Mappers = [dynamicA], CompilerOptions = new CompilerOptions { Jsx = JsxEmit.React } });
            Project projectB = host.Project(new ProjectSpec { ConfigFileName = F("/repo/b/tsconfig.json"), Mappers = [dynamicA], CompilerOptions = new CompilerOptions() });
            Project projectAAgain = host.Project(new ProjectSpec { ConfigFileName = F("/repo/a/tsconfig.json"), Mappers = [dynamicA, dynamicB], CompilerOptions = dynamicAOptions });
            Assert.True(spawner.Spawns == 0, "getting dynamic projects should not start the mapper");
            var (projectAIdentities, errA) = projectA.Identities();
            Assert.Null(errA);
            var (projectAReversedIdentities, errReversed) = projectAReversed.Identities();
            Assert.Null(errReversed);
            var (projectDifferentOptionIdentities, errOptions) = projectDifferentOptions.Identities();
            Assert.Null(errOptions);
            var (projectBIdentities, errB) = projectB.Identities();
            Assert.Null(errB);
            Assert.Equal(2, projectAIdentities.Length);
            Assert.Equal(2, projectAReversedIdentities.Length);
            Assert.Equal(projectAIdentities[0], projectAReversedIdentities[1]);
            Assert.Equal(projectAIdentities[1], projectAReversedIdentities[0]);
            Assert.NotEqual(projectAIdentities[0], projectDifferentOptionIdentities[0]);
            Assert.Single(projectBIdentities);
            Assert.True(spawner.Spawns == 1, "dynamic projects should share one mapper process");
            var (projectAWatchedFiles, errWatchA) = projectA.WatchedFiles();
            Assert.Null(errWatchA);
            var (projectBWatchedFiles, errWatchB) = projectB.WatchedFiles();
            Assert.Null(errWatchB);
            Assert.Single(projectAWatchedFiles);
            Assert.Single(projectBWatchedFiles);
            Assert.Equal("/repo/a/mapper.config.js", projectAWatchedFiles[0].AsString());
            Assert.Equal("/repo/b/mapper.config.js", projectBWatchedFiles[0].AsString());

            var (_, transformErr) = projectA.Transform(dynamicB, Req("/repo/a/file.ext", "x"));
            Assert.Null(transformErr);
            lock (mapperProcess.mu)
            {
                Assert.Contains(mapperProcess.transformHandle, mapperProcess.projectHandles.GetRange(0, 2));
            }

            Assert.Null(projectAAgain.Close());
            Assert.Null(projectA.Close());
            Assert.Null(projectAReversed.Close());
            Assert.Null(projectDifferentOptions.Close());
            Assert.Null(projectB.Close());
            Timings timings = host.Timings();
            MapperTimings dynamicTimings = timings.Mappers[dynamicA.Identity()];
            Assert.Equal(1UL, dynamicTimings.Spawn.Count);
            Assert.Equal(1UL, dynamicTimings.Initialize.Count);
            Assert.Equal(6UL, dynamicTimings.OpenProject.Count);
            Assert.Equal(1UL, dynamicTimings.Transform.Count);
            Assert.Equal(6UL, dynamicTimings.CloseProject.Count);
            lock (mapperProcess.mu)
            {
                Assert.Equal(6, mapperProcess.projectHandles.Count);
                Assert.Equal(6, mapperProcess.closedHandles.Count);
            }
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestProjectMethodsAfterHostClose()
    {
        var mapperProcess = new recordingMapper { dynamicConfig = true };
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = mapperProcess }, Locale.Default);
        var mapper = new Mapper { Name = "dynamic", Version = "1.0.0", Exec = ["mapper"], DynamicConfig = true };
        Project project = host.Project(new ProjectSpec { ConfigFileName = F("/repo/tsconfig.json"), Mappers = [mapper], CompilerOptions = new CompilerOptions() });
        try
        {
            var (_, err) = project.Transform(mapper, Req("/repo/file.ext", "x"));
            Assert.Null(err);
            var (identity, identityErr) = project.Identity(new Mapper());
            Assert.Null(identityErr);
            Assert.Equal("", identity);
            Assert.Null(host.Close());

            Assert.Null(project.Refresh());
            var (identities, identitiesErr) = project.Identities();
            Assert.Null(identitiesErr);
            Assert.Equal(0, identities?.Length ?? 0);
            (identity, identityErr) = project.Identity(mapper);
            Assert.Null(identityErr);
            Assert.Equal("", identity);
            (identity, identityErr) = project.Identity(new Mapper());
            Assert.Null(identityErr);
            Assert.Equal("", identity);
            var (watchedFiles, watchedErr) = project.WatchedFiles();
            Assert.Null(watchedErr);
            Assert.Equal(0, watchedFiles?.Length ?? 0);
            Assert.Equal(0, project.Diagnostics()?.Length ?? 0);
            (_, err) = project.Transform(mapper, Req("/repo/file.ext", "x"));
            Assert.Contains("content mapper project is closed", GoErrors.Error(err), StringComparison.Ordinal);
        }
        finally
        {
            project.Close();
        }
    }

    [Theory]
    [InlineData(ContentMapperUtil.MethodInitialize)]
    [InlineData(ContentMapperUtil.MethodOpenProject)]
    [InlineData(ContentMapperUtil.MethodTransform)]
    [InlineData(ContentMapperUtil.MethodCloseProject)]
    public void TestHostCloseCancelsPendingRequests(string method)
    {
        var mapper = new blockingMapper(method);
        var spawner = new fakeSpawner { handler = mapper };
        Host host = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var definition = new Mapper { Name = "mapper", Exec = ["mapper"] };
            var transformDone = new ManualResetEventSlim();
            Exception transformErr = null;
            GoRoutine.Go(() =>
            {
                (_, transformErr) = host.Transform(definition, Req("/a.vue", "x"));
                transformDone.Set();
            });
            Assert.True(Wait(mapper.started, s_wait));

            var closeDone = new ManualResetEventSlim();
            Exception closeErr = null;
            GoRoutine.Go(() =>
            {
                closeErr = host.Close();
                closeDone.Set();
            });
            Assert.True(Wait(closeDone, s_wait), "Close blocked waiting for a pending mapper request");
            Assert.Null(closeErr);
            Assert.True(Wait(transformDone, s_wait));
            if (method == ContentMapperUtil.MethodCloseProject)
            {
                Assert.Null(transformErr);
            }
            else
            {
                Assert.NotNull(transformErr);
            }
            Assert.Equal(1, spawner.Closes);
        }
        finally
        {
            mapper.proceed.Set();
            host.Close();
        }
    }

    private static void assertProjectError(Exception err, ProjectErrorKind kind)
    {
        var (transformError, ok) = GoErrors.AsType<TransformError>(err);
        Assert.True(ok, GoErrors.Error(err));
        var (projectError, ok2) = GoErrors.AsType<ProjectError>(transformError);
        Assert.True(ok2, GoErrors.Error(err));
        Assert.Equal(kind, projectError.Kind);
    }

    [Fact]
    public void TestProjectRejectsRelativeWatchedFiles()
    {
        var mapperProcess = new recordingMapper { watchedFiles = ["mapper.config.js"], dynamicConfig = true };
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = mapperProcess }, Locale.Default);
        try
        {
            var projectMapper = new Mapper { Package = "dynamic", Name = "dynamic", Version = "1.0.0", Exec = ["mapper"], DynamicConfig = true };
            Project project = host.Project(new ProjectSpec { ConfigFileName = F("/repo/tsconfig.json"), Mappers = [projectMapper], CompilerOptions = new CompilerOptions() });
            var (_, err) = project.Transform(projectMapper, Req("/repo/file.ext", "x"));
            assertProjectError(err, ProjectErrorKind.NonAbsoluteWatchedFile);
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestDynamicProjectRequiresConfigIdentity()
    {
        var mapperProcess = new recordingMapper { configIdentity = "", dynamicConfig = true };
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = mapperProcess }, Locale.Default);
        try
        {
            var projectMapper = new Mapper { Package = "dynamic", Name = "dynamic", Version = "1.0.0", Exec = ["mapper"], DynamicConfig = true };
            Project project = host.Project(new ProjectSpec { ConfigFileName = F("/repo/tsconfig.json"), Mappers = [projectMapper], CompilerOptions = new CompilerOptions() });
            var (_, err) = project.Transform(projectMapper, Req("/repo/file.ext", "x"));
            assertProjectError(err, ProjectErrorKind.MissingConfigIdentity);
        }
        finally
        {
            host.Close();
        }
    }

    [Theory]
    [InlineData("config identity")]
    [InlineData("watched files")]
    public void TestStaticMapperRejectsDynamicProjectResponseFields(string name)
    {
        (recordingMapper mapper, ProjectErrorKind kind) = name == "config identity"
            ? (new recordingMapper { configIdentity = "dynamic" }, ProjectErrorKind.UnexpectedConfigIdentity)
            : (new recordingMapper { watchedFiles = ["/repo/mapper.config.js"] }, ProjectErrorKind.UnexpectedWatchedFiles);
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = mapper }, Locale.Default);
        try
        {
            var projectMapper = new Mapper { Name = "static", Version = "1.0.0", Exec = ["mapper"] };
            Project project = host.Project(new ProjectSpec { ConfigFileName = F("/repo/tsconfig.json"), Mappers = [projectMapper], CompilerOptions = new CompilerOptions() });
            try
            {
                var (_, err) = project.Transform(projectMapper, Req("/repo/file.ext", "x"));
                assertProjectError(err, kind);
            }
            finally
            {
                project.Close();
            }
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestProjectRejectsInvalidOptionDiagnosticPath()
    {
        var mapperProcess = new recordingMapper
        {
            optionDiagnostics = [new OptionDiagnosticResult { Path = [new JsonValue("null")], MessageText = "Invalid option.", Code = 123 }],
        };
        Host host = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = mapperProcess }, Locale.Default);
        try
        {
            var projectMapper = new Mapper { Name = "mapper", Version = "1.0.0", Exec = ["mapper"] };
            Project project = host.Project(new ProjectSpec { Mappers = [projectMapper], CompilerOptions = new CompilerOptions() });
            try
            {
                var (_, err) = project.Transform(projectMapper, Req("/repo/file.ext", "x"));
                assertProjectError(err, ProjectErrorKind.MalformedResponse);
            }
            finally
            {
                project.Close();
            }
        }
        finally
        {
            host.Close();
        }
    }

    [Fact]
    public void TestRunnerForwardsProjectOptions()
    {
        var mapper = new recordingMapper();
        var (diagnosticLocale, ok) = LocaleUtil.Parse("cs-CZ");
        Assert.True(ok);
        Host r = ContentMapperUtil.NewHost(Context.Background, new fakeSpawner { handler = mapper }, diagnosticLocale);
        try
        {
            var mapperDefinition = new Mapper { Options = "{\"strictTemplates\":true}", Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"], CompilerOptions = ["target", "jsx"] };
            var compilerOptions = new CompilerOptions { Target = ScriptTarget.ES2020, Strict = Tristate.TSTrue };
            Project project = r.Project(new ProjectSpec { Mappers = [mapperDefinition], CompilerOptions = compilerOptions });
            try
            {
                var (_, err) = project.Transform(mapperDefinition, Req("/a.vue", "x"));
                Assert.Null(err);

                var (want, marshalErr) = JsonUtil.Marshal(compilerOptions);
                Assert.Null(marshalErr);
                lock (mapper.mu)
                {
                    Assert.Equal(want, mapper.received);
                    Assert.Equal("{\"strictTemplates\":true}", mapper.receivedOptions);
                    Assert.Equal("cs-CZ", mapper.receivedLocale);
                    Assert.DoesNotContain("\"options\"", mapper.transformParams, StringComparison.Ordinal);
                    Assert.DoesNotContain("\"compilerOptions\"", mapper.transformParams, StringComparison.Ordinal);
                }
            }
            finally
            {
                project.Close();
            }
        }
        finally
        {
            r.Close();
        }
    }

    [Fact]
    public void TestHostSetLocaleRestartsMapper()
    {
        var mapper = new recordingMapper();
        var spawner = new fakeSpawner { handler = mapper };
        Host r = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var definition = new Mapper { Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"] };
            Action release = r.Acquire([definition]);
            try
            {
                var (_, err) = r.Transform(definition, Req("/a.vue", "x"));
                Assert.Null(err);
                Assert.Equal(1, spawner.Spawns);

                var (french, ok) = LocaleUtil.Parse("fr");
                Assert.True(ok);
                r.SetLocale(french);
                Assert.Equal(1, spawner.Closes);

                (_, err) = r.Transform(definition, Req("/a.vue", "x"));
                Assert.Null(err);
                Assert.Equal(2, spawner.Spawns);
                lock (mapper.mu)
                {
                    Assert.Equal("fr", mapper.receivedLocale);
                }
            }
            finally
            {
                release();
            }
        }
        finally
        {
            r.Close();
        }
    }

    [Fact]
    public void TestHostSetLocaleWaitsForTransform()
    {
        var mapper = new blockingMapper(ContentMapperUtil.MethodTransform);
        var spawner = new fakeSpawner { handler = mapper };
        Host r = ContentMapperUtil.NewHost(Context.Background, spawner, Locale.Default);
        try
        {
            var definition = new Mapper { Name = "vue", Version = "1.0.0", Exec = ["vue-mapper"] };

            var transformDone = new ManualResetEventSlim();
            Exception transformErr = null;
            GoRoutine.Go(() =>
            {
                (_, transformErr) = r.Transform(definition, Req("/a.vue", "x"));
                transformDone.Set();
            });
            Assert.True(Wait(mapper.started, s_wait));

            var (french, ok) = LocaleUtil.Parse("fr");
            Assert.True(ok);
            var setStarted = new ManualResetEventSlim();
            var setDone = new ManualResetEventSlim();
            GoRoutine.Go(() =>
            {
                setStarted.Set();
                r.SetLocale(french);
                setDone.Set();
            });
            Assert.True(Wait(setStarted, s_wait));
            Assert.False(Wait(setDone, TimeSpan.FromMilliseconds(100)), "SetLocale completed while a transform was in flight");

            mapper.proceed.Set();
            Assert.True(Wait(transformDone, s_wait));
            Assert.Null(transformErr);
            Assert.True(Wait(setDone, s_wait));
            Assert.Equal(1, spawner.Closes);
        }
        finally
        {
            mapper.proceed.Set();
            r.Close();
        }
    }
}

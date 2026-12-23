// Ported from TypeScript v7.1.2: tsc/internal/api/session_module_resolution_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TsSharp.Api;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.Tests.Projects.GoTest;

using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.Module;
using JsonValue = TsSharp.Json.JsonValue;
using SessionOptions = TsSharp.Projects.SessionOptions;

namespace TsSharp.Tests.Api;

public sealed class ModuleResolutionTests
{
    private const int CommonJS = 1, ESNext = 99, NodeNext = 199;
    private static readonly object s_nodeNext = new { noLib = true, module = NodeNext, moduleResolution = 99 };

    private sealed class TestConn(Func<Context, string, (string? result, Exception? err)> answer) : Conn
    {
        public readonly List<Context> Calls = [];

        public Exception? Run(Context ctx) => null;

        public (JsonValue result, Exception? err) Call(Context ctx, string method, object? @params)
        {
            Calls.Add(ctx);
            if (ctx.Err() is { } cancelled)
            {
                return (default, cancelled);
            }
            var (result, err) = answer(ctx, method);
            return (new JsonValue(result), err);
        }

        public Exception? Notify(Context ctx, string method, object? @params) => null;
    }

    private static TestConn FailingConn() => new(static (_, _) => (null, GoErrors.New("callback error")));

    private static ulong CreateResolver(ApiClient client, object @params) => (ulong)client.Call("createModuleResolver", @params);

    private static object Entry(string moduleName, string? directory, int? mode, string fileName)
    {
        var entry = new Dictionary<string, object> { ["moduleName"] = moduleName, ["result"] = new { resolvedFileName = fileName } };
        if (directory is not null) entry["containingDirectory"] = directory;
        if (mode is { } resolutionMode) entry["resolutionMode"] = resolutionMode;
        return entry;
    }

    [Fact]
    public void ModuleResolverUsesSnapshotFileSystem()
    {
        using ApiClient client = ApiClient.Standalone(new()
        {
            ["/home/projects/p/node_modules/pkg/package.json"] = """{"name":"pkg","version":"1.0.0","exports":{".":{"types":"./index.d.ts","default":"./index.js"}}}""",
            ["/home/projects/p/node_modules/pkg/index.d.ts"] = "export declare const value: string;",
            ["/home/projects/p/node_modules/pkg/index.js"] = "exports.value = \"value\";",
        });
        JsonNode snapshot = client.Call("createSnapshot", new { });
        ulong resolver = CreateResolver(client, new { compilerOptions = new { module = NodeNext, moduleResolution = 99, traceResolution = true } });
        JsonNode result = client.Call("resolveModuleName", new { snapshot = (ulong)snapshot["snapshot"]!, resolver, moduleName = "pkg", containingDirectory = "/home/projects/p/src" });
        Assert.Equal("/home/projects/p/node_modules/pkg/index.d.ts", (string)result["resolvedModule"]!["resolvedFileName"]!);
        Assert.Equal("pkg", (string)result["resolvedModule"]!["packageId"]!["name"]!);
        Assert.NotEmpty(result["trace"]!.AsArray());
    }

    [Theory]
    [InlineData("typeReferenceDirectiveName is empty", "typeReferenceDirectiveName", "\"\"")]
    [InlineData("containingFile is empty", "containingFile", null)]
    [InlineData("invalid resolutionMode", "resolutionMode", "2")]
    [InlineData("module resolver", "resolver", "2")]
    [InlineData("snapshot", "snapshot", "999")]
    [InlineData("in-progress snapshot", "inProgressSnapshot", "999")]
    [InlineData("mutually exclusive", "snapshot", "999", "inProgressSnapshot")]
    public void ResolveTypeReferenceDirectiveRejectsInvalidRequests(string expected, string field, string? value, string? otherField = null)
    {
        using ApiClient client = ApiClient.Standalone([]);
        JsonNode @params = JsonNode.Parse("""{"typeReferenceDirectiveName":"pkg","containingFile":"/src/index.ts"}""")!;
        @params["resolver"] = CreateResolver(client, new { compilerOptions = new { } });
        @params[field] = value is null ? null : JsonNode.Parse(value);
        if (value is null)
        {
            @params.AsObject().Remove(field);
        }
        if (otherField is not null)
        {
            @params[otherField] = JsonNode.Parse(value!);
        }
        Assert.Contains(expected, client.Fail("resolveTypeReferenceDirective", @params));
    }

    [Fact]
    public void ContentMapperModuleResolverProjectContext()
    {
        var (init, _) = ProjectTestUtil.GetSessionInitOptions(new()
        {
            ["/a/tsconfig.json"] = """
                {
                    "files": ["a.ts"], "compilerOptions": {"noLib": true},
                    "contentMappers": [{"package": "mapper", "extensions": [".blob.toml"], "include": ["../b"]}]
                }
                """,
            ["/b/tsconfig.json"] = """
                {
                    "files": ["b.ts"], "compilerOptions": {"noLib": true},
                    "contentMappers": [{"package": "mapper", "extensions": [".toml"]}]
                }
                """,
            ["/a/a.ts"] = "export {};",
            ["/b/b.ts"] = "export {};",
            ["/b/x.blob.toml"] = "",
            ["/c/x.blob.toml"] = "",
            ["/c/x.d.blob.toml.ts"] = "export {};",
            ["/node_modules/mapper/package.json"] = """{ "name": "mapper", "typescript": {"contentMapper": {"exec": ["run"]}} }""",
        }, new SessionOptions { CurrentDirectory = (RootedDirectoryPath)"/", DefaultLibraryPath = Bundled.BundledUtil.LibDirectoryPath(), RunExternalCode = true }, null);
        using var client = new ApiClient(TsSharp.Api.Session.NewStandaloneSession(init, null));
        JsonNode snapshot = client.Call("createSnapshot", new { openProjects = new[] { "/a/tsconfig.json", "/b/tsconfig.json" } });
        foreach ((string configFilePath, string directory, string extension, string expected) in new[]
        {
            ("/a/tsconfig.json", "/b", ".blob.toml", "/b/x.blob.toml"),
            ("/a/tsconfig.json", "/c", ".d.blob.toml.ts", "/c/x.d.blob.toml.ts"),
            ("/b/tsconfig.json", "/b", ".toml", "/b/x.blob.toml"),
            ("", "/c", ".blob.toml", "/c/x.blob.toml"),
        })
        {
            object options = configFilePath == "" ? new { module = 200, moduleResolution = 100 } : new { configFilePath, module = 200, moduleResolution = 100 };
            ulong resolver = CreateResolver(client, new { compilerOptions = options });
            JsonNode? result = client.Call("resolveModuleName", new { snapshot = (ulong)snapshot["snapshot"]!, resolver, moduleName = "./x.blob.toml", containingDirectory = directory })["resolvedModule"];
            Assert.Equal((extension, expected), ((string)result!["extension"]!, (string)result["resolvedFileName"]!));
        }
    }

    [Fact]
    public void StaticModuleResolutionSpecificityAndLifetime()
    {
        const string p = "/home/projects/p";
        using ApiClient client = ApiClient.Standalone([]);
        ulong snapshot = (ulong)client.Call("createSnapshot", new { })["snapshot"]!;
        ulong resolver = CreateResolver(client, new
        {
            compilerOptions = new { moduleResolution = 99 },
            moduleResolutions = new
            {
                fallback = "unresolved",
                entries = new[]
                {
                    Entry("pkg", null, null, p + "/global.d.ts"),
                    Entry("pkg", null, ESNext, p + "/mode.d.ts"),
                    Entry("pkg", p + "/src", null, p + "/dir.d.ts"),
                    Entry("pkg", p + "/src", ESNext, p + "/exact.d.ts"),
                },
            },
        });
        Resolves("src", ESNext, "exact");
        Resolves("src", CommonJS, "dir");
        Resolves("other", ESNext, "mode");
        Resolves("other", CommonJS, "global");
        Assert.Null(client.Call("resolveModuleName", new { snapshot, resolver, moduleName = "other", containingDirectory = p + "/src" })["resolvedModule"]);
        Resolves("src", ESNext, "exact");

        void Resolves(string directory, int resolutionMode, string expected)
        {
            JsonNode result = client.Call("resolveModuleName", new { snapshot, resolver, moduleName = "pkg", containingDirectory = $"{p}/{directory}", resolutionMode });
            Assert.Equal($"{p}/{expected}.d.ts", (string)result["resolvedModule"]!["resolvedFileName"]!);
            Assert.Null(result["trace"]);
        }
    }

    [Fact]
    public void CreateProgramUsesStaticModuleResolutions()
    {
        const string root = "/home/projects/p/src/index.ts", provided = "/home/projects/p/provided.d.ts";
        using ApiClient client = ApiClient.Standalone(new()
        {
            [root] = "import { value } from \"pkg\"; export { value };",
            [provided] = "export declare const value: string;",
        });
        ulong moduleResolver = CreateResolver(client, new { compilerOptions = s_nodeNext, moduleResolutions = new { fallback = "unresolved", entries = new[] { Entry("pkg", null, null, provided) } } });
        JsonNode response = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { root }, compilerOptions = s_nodeNext, options = new { moduleResolver } } } });
        Assert.Equal($"""["{provided}","{root}"]""", client.Call("getSourceFileNames", ApiClient.In(response)).ToJsonString());
    }

    [Fact]
    public void CustomModuleResolutionsSkipUnsafeRewriteDiagnostic()
    {
        const string root = "/home/projects/p/src/a.ts", staticTarget = "/home/projects/p/src/b.ts", callbackTarget = "/home/projects/p/src/c.ts";
        using ApiClient client = ApiClient.Standalone(new()
        {
            [root] = "import { b } from \"./b.ts\"; import { c } from \"./c.ts\"; export const a = b + c;",
            [staticTarget] = "export const b = 1;",
            [callbackTarget] = "export const c = 2;",
        });
        client.Session.SetConnection(new TestConn((_, method) => (method == "resolveModuleName/1" ? $$"""{"resolvedFileName":"{{callbackTarget}}"}""" : null, null)));
        var compilerOptions = new { noLib = true, module = NodeNext, moduleResolution = 99, rewriteRelativeImportExtensions = true, outDir = "/home/projects/p/out" };
        ulong moduleResolver = CreateResolver(client, new
        {
            compilerOptions,
            moduleResolutions = new { fallback = "resolve", entries = new[] { Entry("./b.ts", null, null, staticTarget) } },
            resolveModuleNameCallback = "resolveModuleName/1",
        });
        JsonNode response = client.Call("createSnapshot", new
        {
            createPrograms = new[] { new { rootFiles = new[] { root, staticTarget, callbackTarget }, compilerOptions, options = new { moduleResolver } } },
        });
        Assert.Equal("[]", client.Call("getSemanticDiagnostics", ApiClient.In(response, 0, new { files = new[] { root } })).ToJsonString());
    }

    [Fact]
    public void StaticModuleResolutionPreservesStaticIdentity()
    {
        using ApiClient client = ApiClient.Standalone([]);
        ulong resolver = CreateResolver(client, new
        {
            compilerOptions = new { moduleResolution = 99 },
            moduleResolutions = new
            {
                fallback = "unresolved",
                entries = new[]
                {
                    new
                    {
                        moduleName = "pkg",
                        result = new
                        {
                            resolvedFileName = "/store/pkg/index.d.ts",
                            originalPath = "/node_modules/pkg/index.d.ts",
                            packageId = new { name = "pkg", subModuleName = "", version = "1.2.3" },
                        },
                    },
                },
            },
        });
        ulong snapshot = (ulong)client.Call("createSnapshot", new { })["snapshot"]!;
        JsonNode module = client.Call("resolveModuleName", new { snapshot, resolver, moduleName = "pkg", containingDirectory = "/src" })["resolvedModule"]!;
        Assert.Equal("/node_modules/pkg/index.d.ts", (string)module["originalPath"]!);
        Assert.Equal(("pkg", "1.2.3"), ((string)module["packageId"]!["name"]!, (string)module["packageId"]!["version"]!));
        Assert.True((bool)module["isExternalLibraryImport"]!);
    }

    private static readonly TsSharp.Api.Session.ModuleResolverRegistration s_callback = new(1, new CompilerOptions(), null, "resolveModuleName/1");

    private static ResolverOptions ResolverOptionsOf(ApiClient client)
    {
        JsonNode snapshot = client.Call("createSnapshot", new { });
        return new ResolverOptions { Host = client.Data(snapshot).Snapshot, CompilerOptions = new CompilerOptions() };
    }

    [Fact]
    public void ModuleResolutionCallbackErrorsAreReturned()
    {
        using ApiClient client = ApiClient.Standalone([]);
        TestConn conn = FailingConn();
        client.Session.SetConnection(conn);
        var factory = new TsSharp.Api.Session.ClientModuleResolverFactory(client.Session, s_callback);
        var (resolver, cleanup) = factory.NewResolver(Context.Background, ResolverOptionsOf(client));
        for (int i = 0; i < 2; i++)
        {
            Assert.Contains("callback error", resolver.ResolveModuleNameFromDirectory("pkg", (RootedDirectoryPath)"/src", ModuleKind.ESNext).err!.Message);
        }
        Assert.Equal(2, conn.Calls.Count);
        Assert.Single(client.Session.programResolutionContexts);
        cleanup();
        Assert.Empty(client.Session.programResolutionContexts);
    }

    [Fact]
    public void ModuleResolutionFactoryUsesCurrentContext()
    {
        using ApiClient client = ApiClient.Standalone([]);
        TestConn conn = FailingConn();
        client.Session.SetConnection(conn);
        var factory = new TsSharp.Api.Session.ClientModuleResolverFactory(client.Session, s_callback);
        ResolverOptions options = ResolverOptionsOf(client);
        (Context first, Action cancel) = Context.WithCancel(Context.Background);
        foreach (Context ctx in new[] { first, Context.Background })
        {
            var (resolver, cleanup) = factory.NewResolver(ctx, options);
            Assert.Contains("callback error", resolver.ResolveModuleNameFromDirectory("pkg", (RootedDirectoryPath)"/src", ModuleKind.ESNext).err!.Message);
            Assert.Same(ctx, conn.Calls[^1]);
            cleanup();
            cancel();
        }
        Assert.Empty(client.Session.programResolutionContexts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModuleResolutionCallbackErrorRejectsLanguageServerUpdate(bool isCancelled)
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new() { ["/src/index.ts"] = "import \"pkg\";" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        TestConn conn = FailingConn();
        client.Session.SetConnection(conn);
        ulong moduleResolver = CreateResolver(client, new { compilerOptions = s_nodeNext, resolveModuleNameCallback = "resolveModuleName/1" });
        Snapshot before = projectSession.Snapshot();
        (Context ctx, Action cancel) = Context.WithCancel(Context.Background);
        if (isCancelled)
        {
            cancel();
        }
        Exception? err = client.Try("getCurrentLanguageServerSnapshot", new
        {
            changes = new { createPrograms = new[] { new { rootFiles = new[] { "/src/index.ts" }, compilerOptions = s_nodeNext, options = new { moduleResolver } } } },
        }, ctx).err;
        Assert.NotNull(err);
        Assert.True(isCancelled ? GoErrors.Is(err, Context.Canceled) : err.Message.Contains("callback error", StringComparison.Ordinal), err.ToString());
        Assert.Single(conn.Calls);
        Assert.Empty(client.Session.programResolutionContexts);
        Assert.Same(before, projectSession.Snapshot());
        Assert.Empty(projectSession.Snapshot().ProjectCollection.SyntheticProjects());
        cancel();
    }
}

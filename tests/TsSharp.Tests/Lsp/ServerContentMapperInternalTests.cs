// Ported from TypeScript v7.1.2: tsc/internal/lsp/server_contentmapper_internal_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.JsonRpc;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TestUtil;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using CompletionItem = TsSharp.Lsp.LsProto.CompletionItem;
using InitializeParams = TsSharp.Lsp.LsProto.InitializeParams;
using LogVerbosityLevel = TsSharp.Lsp.LsProto.LogVerbosity;
using Range = TsSharp.Lsp.LsProto.Range;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;

namespace TsSharp.Tests.Lsp;

public sealed class ServerContentMapperInternalTests
{
    [Fact]
    public void ContentMapperNodeExecutablePath()
    {
        foreach (var test in new (string name, string options, string[] command, string[] want)[]
        {
            ("default", "{}", new string[] { "node", "mapper.js" }, new string[] { "node", "mapper.js" }),
            ("empty path", """{"nodeExecutablePath":""}""", new string[] { "node", "mapper.js" }, new string[] { "node", "mapper.js" }),
            ("override", """{"nodeExecutablePath":"/VS Code/Code"}""", new string[] { "node", "--no-warnings", "mapper.js" }, new string[] { "/VS Code/Code", "--no-warnings", "mapper.js" }),
            ("explicit path", """{"nodeExecutablePath":"/VS Code/Code"}""", new string[] { "/custom/node", "mapper.js" }, new string[] { "/custom/node", "mapper.js" }),
            ("other command", """{"nodeExecutablePath":"/VS Code/Code"}""", new string[] { "mapper", "serve" }, new string[] { "mapper", "serve" }),
        })
        {
            // test.name
            {
                InitializationOptions options = LspJson.Unmarshal<InitializationOptions>(Encoding.UTF8.GetBytes(test.options)).value;
                var called = false;
                var stderr = new BufferWriter();
                Spawner spawner = Server.ContentMapperSpawner(new SpawnerFunc((command, dir, writer) =>
                {
                    called = true;
                    Assert.Equal(test.want, command);
                    Assert.Equal("/project", dir);
                    Assert.Same(stderr, writer);
                    return (null, new EndOfStreamException());
                }), options);
                var original = (string[])test.command.Clone();
                var (_, err) = spawner.Spawn(test.command, "/project", stderr);
                Assert.True(called);
                Assert.IsType<EndOfStreamException>(err);
                Assert.Equal(original, test.command);
            }
        }
    }

    [Fact]
    public void ContentMapperDocumentPattern()
    {
        foreach (var test in new (RootedDirectoryPath @base, string baseURI, string pattern)[]
        {
            ((RootedDirectoryPath)"/project/local", "file:///project/local", "**/*.toml"),
            ((RootedDirectoryPath)"c:/shared/src", "file:///c%3A/shared/src", "**/*.toml"),
            ((RootedDirectoryPath)"/project", "file:///project", "file.toml"),
            ((RootedDirectoryPath)"/", "file:///", "**/*.toml"),
        })
        {
            var selector = new ContentMapperSelector(test.@base, test.pattern, "");
            var got = Server.ContentMapperDocumentPattern(selector, true);
            Assert.Null(got.Pattern);
            Assert.Equal(test.baseURI, (string)(got.RelativePattern.BaseUri.URI));
            Assert.Equal(test.pattern, got.RelativePattern.Pattern);
            got = Server.ContentMapperDocumentPattern(selector, false);
            Assert.Null(got.RelativePattern);
            Assert.Equal(TsPathUtil.CombinePaths(test.@base.AsString(), test.pattern), got.Pattern);
        }
        foreach (var supported in new bool[] { false, true })
        {
            var got = Server.ContentMapperDocumentPattern(new ContentMapperSelector(default, "**/*.toml", ""), supported);
            Assert.Equal("**/*.toml", got.Pattern);
            Assert.Null(got.RelativePattern);
        }
    }

    [Fact]
    public void ContentMapperLoggerRequiresTrace()
    {
        var output = new StringWriter();
        var server = new Server(new ServerOptions { In = null, Out = null, Err = output, Cwd = (RootedDirectoryPath)"/", FS = null });
        server.LogContentMapper("hidden");
        Assert.Equal("", output.ToString());
        server.Logger.SetVerbosity(LogVerbosityLevel.Trace);
        server.LogContentMapper("visible");
        Assert.Contains("visible", output.ToString());
    }

    [Fact]
    public void ParseContentMapperContributions()
    {
        var version = "2.3.4";
        var cwd = "/workspace/mapper";
        var compilerOptions = new string[] { "strict" };
        var outputExtensions = new Dictionary<string, string> { [".vue"] = ".js" };
        var options = new Dictionary<string, object> { ["mode"] = "embedded" };
        var (contributions, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[]
        {
            new ContentMapperContribution
            {
                ContributorId = "publisher.extension",
                Extensions = [".vue"],
                InferredProjectContribution = new InferredProjectContentMapperContribution
                {
                    Options = options,
                    Manifest = new ContentMapperManifest
                    {
                        Name = "Vue mapper",
                        Version = version,
                        Exec = new string[] { "node", "mapper.js" },
                        Cwd = cwd,
                        CompilerOptions = compilerOptions,
                        Extensions = [".toml"],
                        OutputExtensions = outputExtensions,
                    },
                },
            },
            new ContentMapperContribution
            {
                ContributorId = "publisher.extension",
                Extensions = [".svelte"],
            },
        });
        Assert.Null(err);
        Assert.Single(contributions.Mappers);
        Assert.Equal(new string[] { ".vue" }, contributions.Extensions);
        var mapper = contributions.Mappers[0];
        Assert.Equal("publisher.extension[0] (Vue mapper@2.3.4)", mapper.Identity());
        Assert.Equal(cwd, mapper.PackageDirectory.AsString());
        Assert.Equal(new string[] { ".toml" }, mapper.Manifest.DefaultExtensions);
        Assert.Equal(new string[] { ".vue" }, mapper.Definition.Extensions);
        Assert.Equal(new Dictionary<string, string> { [".vue"] = ".js" }, mapper.Manifest.DefaultOutputExtensions);
        Assert.Equal(new Dictionary<string, string> { [".vue"] = ".js" }, mapper.Definition.OutputExtensions);
        outputExtensions[".vue"] = ".mjs";
        Assert.Equal(".js", mapper.Definition.OutputExtensions[".vue"]);
        mapper.Manifest.DefaultOutputExtensions[".vue"] = ".cjs";
        Assert.Equal(".js", mapper.Definition.OutputExtensions[".vue"]);
        Assert.Equal("""{"mode":"embedded"}""", (string)mapper.Definition.Options);
    }

    [Fact]
    public void ParseContentMapperContributionsRejectsConflictingInlineMappers()
    {
        Func<string, InferredProjectContentMapperContribution> inferredProjectContribution = (string name) => new InferredProjectContentMapperContribution { Manifest = new ContentMapperManifest { Name = name, Exec = new string[] { name } } };
        var (_, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[]
        {
            new ContentMapperContribution { ContributorId = "first", Extensions = [".vue"], InferredProjectContribution = inferredProjectContribution("first") },
            new ContentMapperContribution { ContributorId = "second", Extensions = [".vue"], InferredProjectContribution = inferredProjectContribution("second") },
        });
        Assert.Contains("both claim extension \".vue\"", err!.Message);
    }

    [Fact]
    public void ParseContentMapperContributionsUsesCaseInsensitiveExtensions()
    {
        Func<string, InferredProjectContentMapperContribution> inferredProjectContribution = (string name) => new InferredProjectContentMapperContribution { Manifest = new ContentMapperManifest { Name = name, Exec = new string[] { name } } };
        var (_, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[]
        {
            new ContentMapperContribution { ContributorId = "first", Extensions = [".vue"], InferredProjectContribution = inferredProjectContribution("first") },
            new ContentMapperContribution { ContributorId = "second", Extensions = [".VUE"], InferredProjectContribution = inferredProjectContribution("second") },
        });
        Assert.Contains("both claim extension \".VUE\"", err!.Message);

        (_, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
        {
            ContributorId = "built-in",
            Extensions = [".TS"],
        } });
        Assert.Contains("invalid extension \".TS\"", err!.Message);
    }

    [Fact]
    public void ParseContentMapperContributionsDefaultsOptionsToObject()
    {
        var (contributions, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
        {
            ContributorId = "publisher.extension",
            Extensions = [".vue"],
            InferredProjectContribution = new InferredProjectContentMapperContribution
            {
                Manifest = new ContentMapperManifest { Name = "mapper", Exec = new string[] { "mapper" } },
            },
        } });
        Assert.Null(err);
        Assert.Equal("{}", (string)contributions.Mappers[0].Definition.Options);
    }

    [Fact]
    public void ParseContentMapperContributionsUsesManifestExtensions()
    {
        var (contributions, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
        {
            ContributorId = "mapper",
            InferredProjectContribution = new InferredProjectContentMapperContribution
            {
                Manifest = new ContentMapperManifest
                {
                    Name = "mapper",
                    Exec = new string[] { "mapper" },
                    Extensions = [".toml"],
                },
            },
        } });
        Assert.Null(err);
        Assert.Equal(new string[] { ".toml" }, contributions.Extensions);
        Assert.Equal(new string[] { ".toml" }, contributions.Mappers[0].Definition.Extensions);
        Assert.Equal(new string[] { ".toml" }, contributions.Mappers[0].Manifest.DefaultExtensions);
    }

    [Fact]
    public void ParseContentMapperContributionsCompoundExtensions()
    {
        foreach (var extension in new string[] { ".y.z", ".component.tsx.vue" })
        {
            var (contributions, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
            {
                ContributorId = "mapper",
                Extensions = [extension],
                InferredProjectContribution = new InferredProjectContentMapperContribution
                {
                    Manifest = new ContentMapperManifest { Name = "mapper", Exec = new string[] { "mapper" } },
                },
            } });
            Assert.Null(err);
            Assert.Equal(new string[] { extension }, contributions.Extensions);
        }
        foreach (var nativeExtension in CoreUtil.Flatten(TsPathUtil.AllSupportedExtensionsWithJson))
        {
            foreach (var extension in new string[] { ".component" + nativeExtension, ".component" + nativeExtension.ToUpperInvariant() })
            {
                var (_, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
                {
                    ContributorId = "mapper",
                    Extensions = [extension],
                } });
                Assert.Contains("invalid extension", err!.Message);
            }
        }
    }

    [Fact]
    public void ParseContentMapperContributionsRejectsInvalidOutputExtensions()
    {
        foreach (var compilerOptions in new string[][] { null, [], new string[] { "strict" } })
        {
            var outputExtensions = new Dictionary<string, string> { [".vue"] = "js" };
            var (_, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
            {
                ContributorId = "publisher.extension",
                Extensions = [".vue"],
                InferredProjectContribution = new InferredProjectContentMapperContribution
                {
                    Manifest = new ContentMapperManifest
                    {
                        Name = "mapper",
                        Exec = new string[] { "mapper" },
                        CompilerOptions = compilerOptions,
                        OutputExtensions = outputExtensions,
                    },
                },
            } });
            Assert.Contains("invalid output extension mapping", err!.Message);
        }
    }

    [Fact]
    public void ParseContentMapperContributionsRejectsExtensionPaths()
    {
        foreach (var extension in new string[] { ".vue/foo", ".vue\\foo" })
        {
            var (_, err) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
            {
                ContributorId = "mapper",
                Extensions = [extension],
            } });
            Assert.Contains("invalid extension", err!.Message);
            foreach (var outputExtensions in new Dictionary<string, string>[] { new Dictionary<string, string> { [extension] = ".js" }, new Dictionary<string, string> { [".vue"] = extension } })
            {
                var (_, err2) = Server.ParseContentMapperContributions(new ContentMapperContribution[] { new ContentMapperContribution
                {
                    ContributorId = "mapper",
                    Extensions = [".vue"],
                    InferredProjectContribution = new InferredProjectContentMapperContribution
                    {
                        Manifest = new ContentMapperManifest { Name = "mapper", Exec = new string[] { "mapper" }, OutputExtensions = outputExtensions },
                    },
                } });
                Assert.Contains("invalid output extension mapping", err2!.Message);
            }
        }
    }

    private sealed class BufferWriter : IGoWriter
    {
        public (int n, Exception err) Write(ReadOnlySpan<byte> b) => (b.Length, null);
    }
}

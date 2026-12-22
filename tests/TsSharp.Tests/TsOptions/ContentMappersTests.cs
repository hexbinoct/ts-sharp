// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/contentmappers_test.go — mapper selection, include filters,
// manifest/extension validation, output extensions and extension rewrites. (The resolveContentMapperManifest and
// ParseConfigHost authorization tests are in ContentMapperManifestTests.cs.)
// testing.AllocsPerRun becomes a GC.GetAllocatedBytesForCurrentThread delta.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Localization;
using TsSharp.Tests.TestUtil;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Tests.TsOptions;

public class ContentMappersTests
{
    private static Mapper NewMapper(string[]? extensions, string[]? include = null, Dictionary<string, string>? outputExtensions = null, string package = "") =>
        new()
        {
            Definition = new Definition { Package = package, Extensions = extensions, Include = include, OutputExtensions = outputExtensions },
        };

    private static ParsedCommandLine ParseConfig(IFS fs, CompilerOptions options)
    {
        (ParsedCommandLine? config, List<Diagnostic>? errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(
            (RootedFilePath)"/project/tsconfig.json", options, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), null);
        Assert.Equal(0, errors?.Count ?? 0);
        return config!;
    }

    [Fact]
    public void TestGetContentMapperForFileNameUsesLongestExtension()
    {
        Mapper zMapper = NewMapper([".z"], package: "z");
        Mapper yzMapper = NewMapper([".y.z"], package: "yz");
        var commandLine = new ParsedCommandLine { ParsedConfig = new ParsedOptions { ContentMappers = [zMapper, yzMapper] } };

        Assert.Same(yzMapper, commandLine.GetContentMapperForFileName((RootedFilePath)"/src/Component.y.z"));
        Assert.Same(zMapper, commandLine.GetContentMapperForFileName((RootedFilePath)"/src/Component.z"));
    }

    [Fact]
    public void TestGetContentMapperForFileNameUsesHostCaseSensitivity()
    {
        Mapper mapper = NewMapper([".vue"]);
        var insensitive = new ParsedCommandLine
        {
            ParsedConfig = new ParsedOptions { ContentMappers = [mapper] },
            CaseSensitivityField = CaseSensitivity.CaseInsensitive,
        };
        var sensitive = new ParsedCommandLine
        {
            ParsedConfig = new ParsedOptions { ContentMappers = [mapper] },
            CaseSensitivityField = CaseSensitivity.CaseSensitive,
        };
        Assert.Same(mapper, insensitive.GetContentMapperForFileName((RootedFilePath)"/src/Component.VUE"));
        Assert.Null(sensitive.GetContentMapperForFileName((RootedFilePath)"/src/Component.VUE"));
    }

    [Fact]
    public void TestContentMapperIncludeInheritance()
    {
        // Inherited src is rebased; ${configDir} still refers to the extending config.
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/shared/base.json"] = """
                {
                			"contentMappers": [{"package": "mapper", "include": ["src", "${configDir}/local"]}]
                		}
                """,
            ["/project/tsconfig.json"] = """
                {
                			"extends": "../shared/base.json",
                			"compilerOptions": {"noLib": true},
                			"include": ["../shared/src", "local", "other"]
                		}
                """,
            ["/shared/node_modules/mapper/package.json"] = """
                {
                			"name": "mapper", "typescript": {"contentMapper": {"exec": ["run"], "extensions": [".toml"]}}
                		}
                """,
            ["/shared/src/a.toml"] = "",
            ["/project/local/b.toml"] = "",
            ["/project/other/c.toml"] = "",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = ParseConfig(fs, new CompilerOptions { RunExternalCode = Tristate.TSTrue });
        Assert.Empty(config.Errors);
        Assert.Equal([(RootedFilePath)"/shared/src/a.toml", (RootedFilePath)"/project/local/b.toml"], config.FileNames());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"toml\"")]
    [InlineData("[1]")]
    [InlineData("[\"toml\"]")]
    [InlineData("[\".ts\"]")]
    [InlineData("[\".foo.ts\"]")]
    [InlineData("[\".a/b\"]")]
    public void TestContentMapperManifestExtensionValidation(string extensions)
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/tsconfig.json"] = """{"contentMappers": [{"package": "mapper"}]}""",
            ["/project/index.ts"] = "",
            ["/project/node_modules/mapper/package.json"] = """
                {
                				"name": "mapper", "typescript": {"contentMapper": {"exec": ["run"], "extensions":
                """ + extensions + """
                }}
                			}
                """,
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = ParseConfig(fs, new CompilerOptions { RunExternalCode = Tristate.TSTrue });
        Assert.Single(config.Errors);
        Assert.NotNull(config.Errors[0].File());
        Assert.Empty(config.ContentMapperExtensions());
    }

    [Theory]
    [InlineData("""{"package": "mapper", "include": ["src"]}""")]
    [InlineData("""{"package": "mapper", "include": ["src"], "extensions": [".toml", ".toml"]}""")]
    public void TestContentMapperFilteredDuplicateExtensions(string definition)
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/tsconfig.json"] = """{"contentMappers": [""" + definition + "]}",
            ["/project/index.ts"] = "",
            ["/project/node_modules/mapper/package.json"] = """
                {
                				"name": "mapper", "typescript": {"contentMapper": {"exec": ["run"], "extensions": [".toml", ".toml"]}}
                			}
                """,
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = ParseConfig(fs, new CompilerOptions { RunExternalCode = Tristate.TSTrue });
        Assert.Single(config.Errors);
        Assert.Single(config.ContentMapperExtensions());
    }

    private static readonly (string name, string definitions, bool conflict, string conflictingExtension)[] s_outputConsistencyTests =
    [
        ("same extension agrees", """
            [
            				{"package": "mapper", "include": ["src"], "outputExtensions": {".vue": ".js"}},
            				{"package": "mapper", "outputExtensions": {".vue": ".js"}}
            			]
            """, false, ""),
        ("same extension conflicts", """
            [
            				{"package": "mapper", "include": ["src"], "outputExtensions": {".vue": ".js"}},
            				{"package": "mapper", "outputExtensions": {".vue": ".mjs"}}
            			]
            """, true, ""),
        ("implicit identity conflicts", """
            [
            				{"package": "mapper"},
            				{"package": "mapper", "include": ["src"], "outputExtensions": {".vue": ".js"}}
            			]
            """, true, ""),
        ("suffix overlap produces the same name", """
            [
            				{"package": "mapper", "extensions": [".part.vue"], "include": ["src"], "outputExtensions": {".part.vue": ".part.js"}},
            				{"package": "mapper", "outputExtensions": {".vue": ".js"}}
            			]
            """, false, ""),
        ("suffix overlap produces different names", """
            [
            				{"package": "mapper", "extensions": [".part.vue"], "include": ["src"], "outputExtensions": {".part.vue": ".js"}},
            				{"package": "mapper", "outputExtensions": {".vue": ".js"}}
            			]
            """, true, ".part.vue"),
        ("unfiltered overlap preserves legacy behavior", """
            [
            				{"package": "mapper", "extensions": [".part.vue"], "outputExtensions": {".part.vue": ".js"}},
            				{"package": "mapper", "outputExtensions": {".vue": ".js"}}
            			]
            """, false, ""),
        ("filtered overlap within one registration", """
            [
            				{"package": "mapper", "extensions": [".vue", ".part.vue"], "include": ["src"], "outputExtensions": {".vue": ".js", ".part.vue": ".mjs"}}
            			]
            """, false, ""),
    ];

    public static TheoryData<string> OutputConsistencyNames()
    {
        var data = new TheoryData<string>();
        foreach (var test in s_outputConsistencyTests)
        {
            data.Add(test.name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(OutputConsistencyNames))]
    public void TestContentMapperOutputExtensionConsistency(string name)
    {
        var test = Array.Find(s_outputConsistencyTests, t => t.name == name);
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/tsconfig.json"] = """{"contentMappers": """ + test.definitions + "}",
            ["/project/index.ts"] = "",
            ["/project/node_modules/mapper/package.json"] = """
                {
                				"name": "mapper", "typescript": {"contentMapper": {"exec": ["run"], "extensions": [".vue"]}}
                			}
                """,
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = ParseConfig(fs, new CompilerOptions { RunExternalCode = Tristate.TSTrue, RewriteRelativeImportExtensions = Tristate.TSTrue });
        if (test.conflict)
        {
            Assert.Single(config.Errors);
            Assert.Contains("'outputExtensions'", config.Errors[0].Localize(Locale.Default), StringComparison.Ordinal);
            Assert.Equal(["mapper", CoreUtil.OrElse(test.conflictingExtension, ".vue")], config.Errors[0].MessageArgs());
            Assert.Single(config.Errors[0].RelatedInformation());
        }
        else
        {
            Assert.Empty(config.Errors);
        }
    }

    private sealed record OutputConflictCase(
        string Name,
        string First = "",
        string Second = "",
        string Manifest = "",
        string SecondPackage = "",
        string SecondManifest = "",
        bool Extended = false,
        bool Unresolved = false,
        bool NoMapping = false,
        bool InheritedOutput = false);

    private static readonly OutputConflictCase[] s_outputConflictTests =
    [
        new("same package with disjoint includes", First: "\"outputExtensions\": {\".vue\": \".js\"},", Second: "\"outputExtensions\": {\".vue\": \".mjs\"},"),
        new("manifest default overridden in tsconfig", Manifest: ", \"outputExtensions\": {\".vue\": \".js\"}", Second: "\"outputExtensions\": {\".vue\": \".mjs\"},", InheritedOutput: true),
        new("tsconfig overridden by manifest default", Manifest: ", \"outputExtensions\": {\".vue\": \".mjs\"}", First: "\"outputExtensions\": {\".vue\": \".js\"},"),
        new("implicit identity", Second: "\"outputExtensions\": {\".vue\": \".mjs\"},", NoMapping: true),
        new("implicit identity on second registration", First: "\"outputExtensions\": {\".vue\": \".js\"},"),
        new("inherited registrations", First: "\"outputExtensions\": {\".vue\": \".js\"},", Second: "\"outputExtensions\": {\".vue\": \".mjs\"},", Extended: true),
        new("different package manifests", Manifest: ", \"outputExtensions\": {\".vue\": \".js\"}", SecondPackage: "other-mapper", SecondManifest: ", \"outputExtensions\": {\".vue\": \".mjs\"}", InheritedOutput: true),
        new("unresolved registration before conflict", First: "\"outputExtensions\": {\".vue\": \".js\"},", Second: "\"outputExtensions\": {\".vue\": \".mjs\"},", Unresolved: true),
    ];

    public static TheoryData<string> OutputConflictNames()
    {
        var data = new TheoryData<string>();
        foreach (OutputConflictCase test in s_outputConflictTests)
        {
            data.Add(test.Name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(OutputConflictNames))]
    public void TestContentMapperOutputConflictLocations(string name)
    {
        OutputConflictCase test = Array.Find(s_outputConflictTests, t => t.Name == name)!;
        string secondPackage = CoreUtil.OrElse(test.SecondPackage, "mapper");
        string firstRegistration = "{\"package\": \"mapper\", " + test.First + " \"include\": [\"src\"]}";
        string secondRegistration = "{\"package\": \"" + secondPackage + "\", " + test.Second + " \"include\": [\"other\"]}";
        string configText = """{"contentMappers": [""" + firstRegistration + "," + secondRegistration + "]}";
        if (test.Unresolved)
        {
            int index = configText.IndexOf("\"contentMappers\": [", StringComparison.Ordinal);
            configText = configText[..index] + "\"contentMappers\": [{\"package\": \"missing\", \"extensions\": [\".test\"]}," + configText[(index + "\"contentMappers\": [".Length)..];
        }
        var files = new Dictionary<string, string>
        {
            ["/project/tsconfig.json"] = configText,
            ["/project/index.ts"] = "",
            ["/project/node_modules/mapper/package.json"] = "{\n\t\t\t\t\t\"name\": \"mapper\", \"typescript\": {\"contentMapper\": {\"exec\": [\"run\"], \"extensions\": [\".vue\"]" + test.Manifest + "}}\n\t\t\t\t}",
        };
        if (test.SecondPackage != "")
        {
            files["/project/node_modules/" + secondPackage + "/package.json"] = "{\n\t\t\t\t\t\"name\": \"" + secondPackage + "\", \"typescript\": {\"contentMapper\": {\"exec\": [\"run\"], \"extensions\": [\".vue\"]" + test.SecondManifest + "}}\n\t\t\t\t}";
        }
        var configPath = (RootedFilePath)"/project/tsconfig.json";
        if (test.Extended)
        {
            files["/shared/base.json"] = configText;
            files["/shared/node_modules/mapper/package.json"] = files["/project/node_modules/mapper/package.json"];
            files[configPath.AsString()] = """{"extends": "../shared/base.json"}""";
            configPath = (RootedFilePath)"/shared/base.json";
        }
        IFS fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = ParseConfig(fs, new CompilerOptions { RunExternalCode = Tristate.TSTrue, RewriteRelativeImportExtensions = Tristate.TSTrue });
        Assert.Equal(test.Unresolved ? 2 : 1, config.Errors.Count);
        Diagnostic diagnostic = config.Errors[^1];
        Assert.Equal(["mapper", ".vue"], diagnostic.MessageArgs());
        string mappingDescription = test.NoMapping ? "no 'outputExtensions' mapping" : "a conflicting 'outputExtensions' mapping";
        Assert.Equal("Content mapper 'mapper' is also registered for the extension '.vue', but has " + mappingDescription + ". Each registration for this extension must produce the same output file name.", diagnostic.Localize(Locale.Default));
        Assert.Single(diagnostic.RelatedInformation());
        Diagnostic related = diagnostic.RelatedInformation()[0];
        Assert.Empty(related.MessageArgs() ?? []);
        string relatedText = "The conflicting mapper registration is declared here.";
        if (test.InheritedOutput)
        {
            relatedText += " Its 'outputExtensions' setting is inherited from the mapper's package.json.";
        }
        Assert.Equal(relatedText, related.Localize(Locale.Default));
        foreach ((Diagnostic location, string text) in new[] { (diagnostic, secondRegistration), (related, firstRegistration) })
        {
            Assert.NotNull(location.File());
            Assert.Equal(configPath, location.File()!.FileName());
            Assert.Equal(text, location.File()!.Text()[location.Pos()..location.End()]);
        }
    }

    [Fact]
    public void TestContentMapperIncludeAndManifestExtensions()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/tsconfig.json"] = """
                {
                				"compilerOptions": { "noLib": true },
                				"contentMappers": [
                					{ "package": "mapper", "include": ["src", "**/blob.toml"] }
                				]
                			}
                """,
            ["/project/node_modules/mapper/package.json"] = """
                {
                				"name": "mapper",
                				"typescript": { "contentMapper": { "exec": ["run"], "extensions": [".toml"] } }
                			}
                """,
            ["/project/src/config.toml"] = "",
            ["/project/src/.hidden/config.toml"] = "",
            ["/project/blob.toml"] = "",
            ["/project/other.toml"] = "",
            ["/project/index.ts"] = "",
            ["/project/node_modules/pkg/blob.toml"] = "",
            ["/project/node_modules/pkg/other.toml"] = "",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine commandLine = ParseConfig(fs, new CompilerOptions { RunExternalCode = Tristate.TSTrue });
        Assert.Empty(commandLine.GetConfigFileParsingDiagnostics());
        Assert.Equal([".toml"], commandLine.ContentMapperExtensions());
        Assert.Equal([(RootedFilePath)"/project/blob.toml", (RootedFilePath)"/project/index.ts", (RootedFilePath)"/project/src/config.toml"], commandLine.FileNames());
        foreach (string file in new[] { "/project/src/config.toml", "/project/src/.hidden/config.toml", "/project/blob.toml", "/project/node_modules/pkg/blob.toml" })
        {
            Assert.True(commandLine.GetContentMapperForFileName((RootedFilePath)file) is not null, file);
        }
        foreach (string file in new[] { "/project/other.toml", "/project/node_modules/pkg/other.toml", "/project/src/file.ts" })
        {
            Assert.True(commandLine.GetContentMapperForFileName((RootedFilePath)file) is null, file);
        }
    }

    [Fact]
    public void TestContentMapperIncludePrecedence()
    {
        Mapper fallback = NewMapper([".toml"]);
        Mapper first = NewMapper([".config.toml"], ["src"]);
        Mapper second = NewMapper([".toml"], ["**/blob.config.toml"]);
        ParsedCommandLine commandLine = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions(), null, null, (RootedDirectoryPath)"/project", CaseSensitivity.CaseSensitive);
        commandLine.ParsedConfig.ContentMappers = [fallback, first, second];
        Assert.Same(first, commandLine.GetContentMapperForFileName((RootedFilePath)"/project/src/blob.config.toml"));
        Assert.Same(second, commandLine.GetContentMapperForFileName((RootedFilePath)"/project/blob.config.toml"));
        Assert.Same(fallback, commandLine.GetContentMapperForFileName((RootedFilePath)"/project/other.toml"));
    }

    [Theory]
    [InlineData("""["src"]""")]
    [InlineData("[]")]
    public void TestContentMapperIncludeReloadAndEmptyFilter(string include)
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/tsconfig.json"] = """
                {
                						"compilerOptions": {"noLib": true},
                						"contentMappers": [{"package": "mapper", "extensions": [".toml"], "include":
                """ + include + """
                }]
                					}
                """,
            ["/project/index.ts"] = "",
            ["/project/src/a.toml"] = "",
            ["/project/other.toml"] = "",
            ["/project/node_modules/mapper/package.json"] = """
                {
                						"name": "mapper", "typescript": {"contentMapper": {"exec": ["run"], "extensions": [".vue"]}}
                					}
                """,
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = ParseConfig(fs, new CompilerOptions { RunExternalCode = Tristate.TSTrue });
        Assert.Empty(config.Errors);
        Assert.Equal([".toml"], config.ContentMapperExtensions());
        Assert.Equal(config.FileNames(), config.ReloadFileNamesOfParsedCommandLine(fs).FileNames());
        Assert.DoesNotContain((RootedFilePath)"/project/other.toml", config.FileNames());
        Assert.Equal(include != "[]", Array.IndexOf(config.FileNames(), (RootedFilePath)"/project/src/a.toml") >= 0);
    }

    [Fact]
    public void TestGetOutputFileNamesExcludesMapperOwnedOutputs()
    {
        Mapper mapper = NewMapper([".vue"]);
        var currentDirectory = (RootedDirectoryPath)"/";
        ParsedCommandLine commandLine = TsOptionsUtil.NewParsedCommandLine(
            new CompilerOptions
            {
                OutDir = (RootedDirectoryPath)"/dist",
                Declaration = Tristate.TSTrue,
                DeclarationMap = Tristate.TSTrue,
                SourceMap = Tristate.TSTrue,
            },
            [TsPathUtil.ToRootedFilePath("/src/Component.vue", currentDirectory)],
            null,
            currentDirectory,
            CaseSensitivity.CaseSensitive);
        commandLine.ParsedConfig.ContentMappers = [mapper];

        Assert.Equal([(RootedFilePath)"/dist/Component.d.vue.ts"], new List<RootedFilePath>(commandLine.GetOutputFileNames()));
    }

    [Fact]
    public void TestContentMapperOutputPathsUseWinningMapper()
    {
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(
            new CompilerOptions { Declaration = Tristate.TSTrue, OutDir = (RootedDirectoryPath)"/dist" },
            [(RootedFilePath)"/project/src/a.config.toml", (RootedFilePath)"/project/other/b.config.toml"],
            null, (RootedDirectoryPath)"/project", CaseSensitivity.CaseSensitive);
        config.ParsedConfig.ContentMappers =
        [
            NewMapper([".toml"], outputExtensions: new() { [".toml"] = ".js" }),
            NewMapper([".config.toml"], ["src"]),
        ];
        Assert.Equal(".config.toml", config.ContentMapperExtensionForFileName((RootedFilePath)"/project/src/a.config.toml"));
        Assert.Equal(".toml", config.ContentMapperExtensionForFileName((RootedFilePath)"/project/other/b.config.toml"));
        Assert.Equal([(RootedFilePath)"/dist/src/a.d.config.toml.ts", (RootedFilePath)"/dist/other/b.config.d.ts"], new List<RootedFilePath>(config.GetOutputFileNames()));
    }

    [Fact]
    public void TestContentMapperExtensionRewritesPreserveLongestExtension()
    {
        Mapper mapper = NewMapper(
            [".z", ".y.z", ".identity.y.z", ".unmapped.y.z"],
            outputExtensions: new() { [".z"] = ".js", [".y.z"] = ".mjs", [".identity.y.z"] = ".identity.y.z" });
        ParsedCommandLine commandLine = TsOptionsUtil.NewParsedCommandLine(
            new CompilerOptions { Declaration = Tristate.TSTrue, OutDir = (RootedDirectoryPath)"/dist" },
            [(RootedFilePath)"/src/Widget.y.z", (RootedFilePath)"/src/Widget.identity.y.z", (RootedFilePath)"/src/Widget.unmapped.y.z"],
            null,
            (RootedDirectoryPath)"/",
            CaseSensitivity.CaseSensitive);
        commandLine.ParsedConfig.ContentMappers = [mapper];
        ExtensionRewrite[] rewrites = commandLine.ContentMapperExtensionRewrites()!;
        for (int i = 1; i < rewrites.Length; i++)
        {
            Assert.True(rewrites[i].Source.Length - rewrites[i - 1].Source.Length <= 0, "rewrites must be sorted longest source first");
        }
        foreach (string file in new[] { "./Widget.identity.y.z", "./Widget.unmapped.y.z" })
        {
            (ModuleSpecifier rewritten, bool ok) = TsPathUtil.ToModuleSpecifier(file).RewriteExtension(rewrites, CaseSensitivity.CaseSensitive);
            Assert.False(ok);
            Assert.Equal(file, rewritten.AsString());
        }
        Assert.Equal(
            [(RootedFilePath)"/dist/Widget.d.mts", (RootedFilePath)"/dist/Widget.d.identity.y.z.ts", (RootedFilePath)"/dist/Widget.d.unmapped.y.z.ts"],
            new List<RootedFilePath>(commandLine.GetOutputFileNames()));
    }

    [Theory]
    [InlineData("unfiltered", null, false, new[] { true })]
    [InlineData("filtered", new[] { "src" }, false, new[] { false })]
    [InlineData("empty include", new string[0], false, new[] { false })]
    [InlineData("unfiltered fallback", new[] { "src" }, true, new[] { false, true })]
    public void TestContentMapperExtensionRewriteRuntimeFlags(string name, string[]? include, bool fallback, bool[] wantRuntime)
    {
        _ = name;
        ParsedCommandLine commandLine = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions(), null, null, (RootedDirectoryPath)"/", CaseSensitivity.CaseSensitive);
        var mappers = new List<Mapper> { NewMapper([".toml"], include, new() { [".toml"] = ".js" }) };
        if (fallback)
        {
            mappers.Add(NewMapper([".toml"], outputExtensions: new() { [".toml"] = ".js" }));
        }
        commandLine.ParsedConfig.ContentMappers = mappers.ToArray();
        ExtensionRewrite[] rewrites = commandLine.ContentMapperExtensionRewrites() ?? [];
        Assert.Equal(wantRuntime.Length, rewrites.Length);
        for (int i = 0; i < rewrites.Length; i++)
        {
            Assert.Equal(".toml", rewrites[i].Source);
            Assert.Equal(".js", rewrites[i].Target);
            Assert.Equal(wantRuntime[i], rewrites[i].Runtime);
        }
    }

    [Fact]
    public void TestContentMapperExtensionRewritesAreCached()
    {
        Mapper mapper = NewMapper([".astro", ".y.z"], outputExtensions: new() { [".astro"] = ".js", [".y.z"] = ".mjs" });
        ParsedCommandLine commandLine = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions(), null, null, (RootedDirectoryPath)"/", CaseSensitivity.CaseSensitive);
        commandLine.ParsedConfig.ContentMappers = [mapper];
        ExtensionRewrite[] rewrites = commandLine.ContentMapperExtensionRewrites()!;
        for (int i = 0; i < 10; i++)
        {
            Assert.Same(rewrites, commandLine.ContentMapperExtensionRewrites());
        }
        // Go: testing.AllocsPerRun(100, ...) == 0.
        commandLine.ContentMapperExtensionRewrites();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            commandLine.ContentMapperExtensionRewrites();
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        ParsedCommandLine withFileNames = commandLine.WithFileNames([(RootedFilePath)"/src/Card.astro"]);
        Parallel.For(0, 10, _ =>
        {
            Assert.Same(rewrites, commandLine.ContentMapperExtensionRewrites());
            Assert.True(GoReflect.DeepEqual(withFileNames.ContentMapperExtensionRewrites(), rewrites));
        });
    }
}

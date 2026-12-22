// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/tsconfigparsing_test.go — the diagnostics-location, content
// mapper, ParseSrcCompiler, extended-config-cache and single-threaded directory reading tests.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Parsing;
using TsSharp.Scanning;
using TsSharp.Tests.TestUtil;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.OsVfs;
using TsSharp.Vfs.WrapVfs;
using Xunit;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Tests.TsOptions;

public partial class TsConfigParsingTests
{
    private static Func<TestConfig, IFS, RootedDirectoryPath, ParsedCommandLine> GetParsedFor(string api) =>
        api == "json api" ? GetParsedWithJsonApi : GetParsedWithJsonSourceFileApi;

    public static TheoryData<string> Apis() => ["json api", "jsonSourceFile api"];

    private static Dictionary<string, string> With(Dictionary<string, string>? files, string name, string text) =>
        new(files ?? new(), StringComparer.Ordinal) { [name] = text };

    [Fact]
    public void TestParseJsonSourceFileConfigFileContentDoesNotDuplicateUnquotedKeyDiagnostics()
    {
        ParsedCommandLine parsed = TsOptionsTestUtil.GetParsedCommandLine("""
            {
              compilerOptions: {
                strict: true
              }
            }
            """, new() { ["/main.ts"] = "export const x = 1;" }, (RootedDirectoryPath)"/", CaseSensitivity.CaseSensitive);

        Diagnostic[] diags = parsed.GetConfigFileParsingDiagnostics();
        Assert.Equal(2, diags.Length);
        (int line, int character)[] expectedLocations = [(1, 2), (2, 4)];
        for (int index = 0; index < diags.Length; index++)
        {
            Diagnostic diagnostic = diags[index];
            Assert.Equal(Diagnostics.String_literal_with_double_quotes_expected.Code(), diagnostic.Code());
            (int line, int character) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(diagnostic.File()!, diagnostic.Pos());
            Assert.Equal(expectedLocations[index].line, line);
            Assert.Equal(expectedLocations[index].character, character);
        }
    }

    [Fact]
    public void TestParseJsonSourceFileConfigFileContentReportsQuestionTokenDiagnostics()
    {
        ParsedCommandLine parsed = TsOptionsTestUtil.GetParsedCommandLine("""
            {
              compilerOptions?: {
                strict?: true
              }
            }
            """, new() { ["/main.ts"] = "export const x = 1;" }, (RootedDirectoryPath)"/", CaseSensitivity.CaseSensitive);

        var questionTokenDiagnostics = new List<Diagnostic>();
        foreach (Diagnostic diagnostic in parsed.GetConfigFileParsingDiagnostics())
        {
            if (diagnostic.Code() == Diagnostics.The_0_modifier_can_only_be_used_in_TypeScript_files.Code())
            {
                questionTokenDiagnostics.Add(diagnostic);
            }
        }
        Assert.Equal(2, questionTokenDiagnostics.Count);
        (int line, int character)[] expectedLocations = [(1, 17), (2, 10)];
        for (int index = 0; index < questionTokenDiagnostics.Count; index++)
        {
            (int line, int character) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(questionTokenDiagnostics[index].File()!, questionTokenDiagnostics[index].Pos());
            Assert.Equal(expectedLocations[index].line, line);
            Assert.Equal(expectedLocations[index].character, character);
        }
    }

    public static TheoryData<string, string> OutputExtensionsResets()
    {
        var data = new TheoryData<string, string>();
        foreach (string name in new[] { "omitted", "null", "empty object", "replacement" })
        {
            data.Add(name, "json api");
            data.Add(name, "jsonSourceFile api");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(OutputExtensionsResets))]
    public void TestContentMapperOutputExtensionsReset(string name, string api)
    {
        (string @override, bool rewrite, string declaration, Dictionary<string, string>? outputExtensions) = name switch
        {
            "omitted" => ("", true, "/dist/Card.d.ts", new Dictionary<string, string> { [".astro"] = ".js" }),
            "null" => (""", "outputExtensions": null""", false, "/dist/Card.d.astro.ts", null),
            "empty object" => (""", "outputExtensions": {}""", false, "/dist/Card.d.astro.ts", new Dictionary<string, string>()),
            _ => (""", "outputExtensions": {".astro": ".mjs"}""", true, "/dist/Card.d.mts", new Dictionary<string, string> { [".astro"] = ".mjs" }),
        };
        var config = new TestConfig
        {
            JsonText = $$"""
                {
                						"compilerOptions": {
                							"declaration": true, "rootDir": "/src", "outDir": "/dist",
                							"rewriteRelativeImportExtensions": {{(rewrite ? "true" : "false")}}
                						},
                						"contentMappers": [{ "package": "mapper", "extensions": [".astro"]{{@override}} }],
                						"files": ["/src/Card.astro"]
                					}
                """,
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        var files = new Dictionary<string, string>
        {
            ["/tsconfig.json"] = config.JsonText,
            ["/src/Card.astro"] = "export {};",
            ["/node_modules/mapper/package.json"] = """
                {
                						"name": "mapper",
                						"typescript": { "contentMapper": {
                							"exec": ["mapper"], "outputExtensions": {".astro": ".js"}
                						} }
                					}
                """,
        };
        config.AllFileList = files;
        ParsedCommandLine parsed = GetParsedFor(api)(config, TsOptionsTestUtil.NewVFS(files, CaseSensitivity.CaseSensitive), (RootedDirectoryPath)config.BasePath);
        Assert.Empty(parsed.Errors);
        Assert.Single(parsed.ContentMappers()!);
        Mapper mapper = parsed.ContentMappers()![0];
        Assert.True(GoReflect.DeepEqual(mapper.Definition.OutputExtensions, outputExtensions));
        Assert.Equal(rewrite, (parsed.ContentMapperExtensionRewrites()?.Length ?? 0) > 0);
        Assert.Equal([(RootedFilePath)declaration], new List<RootedFilePath>(parsed.GetOutputFileNames()));
        mapper.Manifest.DefaultOutputExtensions![".astro"] = ".cjs";
        Assert.True(GoReflect.DeepEqual(mapper.Definition.OutputExtensions, outputExtensions));
    }

    [Theory]
    [MemberData(nameof(Apis))]
    public void TestContentMappers(string api)
    {
        var config = new TestConfig
        {
            JsonText = """
                {
                			"contentMappers": [
                				{ "package": "vue-mapper", "extensions": [".vue"], "options": { "strictTemplates": true } }
                			],
                			"include": ["src"]
                		}
                """,
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = new()
            {
                ["/src/app.ts"] = "export {}",
                ["/src/Component.vue"] = "<template></template>",
                ["/node_modules/vue-mapper/package.json"] = """{ "name": "vue-mapper", "version": "1.2.3", "typescript": { "contentMapper": { "exec": ["node", "./mapper.js"], "dynamicConfig": true } } }""",
            },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        IFS fs = TsOptionsTestUtil.NewVFS(With(config.AllFileList, "/tsconfig.json", config.JsonText), CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedFor(api)(config, fs, (RootedDirectoryPath)config.BasePath);

        Assert.Empty(parsed.Errors);

        Mapper[] mappers = parsed.ContentMappers()!;
        Assert.Single(mappers);
        Assert.Equal("vue-mapper", mappers[0].Package);
        Assert.Equal([".vue"], mappers[0].Definition.Extensions!);
        Assert.Equal("""{"strictTemplates":true}""", mappers[0].Options);
        Assert.Equal([".vue"], parsed.ContentMapperExtensions());

        // The package.json is resolved during parsing, populating name, version, and exec.
        Assert.Equal("vue-mapper", mappers[0].Name);
        Assert.Equal("1.2.3", mappers[0].Version);
        Assert.Equal(["node", "./mapper.js"], mappers[0].Exec!);
        Assert.True(mappers[0].DynamicConfig);
        Assert.Equal((RootedDirectoryPath)"/node_modules/vue-mapper", mappers[0].PackageDirectory);

        // The .vue file is picked up by the include glob because its extension is registered.
        Assert.Contains((RootedFilePath)"/src/Component.vue", parsed.FileNames());
        Assert.Contains((RootedFilePath)"/src/app.ts", parsed.FileNames());
    }

    private static readonly OptionPathSegment[] s_pluginsNamePath =
    [
        new() { Property = "plugins" },
        new() { Index = 0, IsIndex = true },
        new() { Property = "name" },
    ];

    private const string MapperPackageJson = """{ "name": "mapper", "version": "1.0.0", "typescript": { "contentMapper": { "exec": ["mapper"] } } }""";

    [Fact]
    public void TestContentMapperOptionDiagnosticLocation()
    {
        var config = new TestConfig
        {
            JsonText = """
                {
                			"contentMappers": [{
                				"package": "mapper",
                				"extensions": [".vue"],
                				"options": { "plugins": [{ "name": 1 }] }
                			}]
                		}
                """,
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = new()
            {
                ["/index.ts"] = "export {};",
                ["/node_modules/mapper/package.json"] = MapperPackageJson,
            },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        IFS fs = TsOptionsTestUtil.NewVFS(config.AllFileList, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedWithJsonSourceFileApi(config, fs, (RootedDirectoryPath)config.BasePath);
        (SourceFile? file, TextRange loc) = TsOptionsUtil.GetContentMapperOptionDiagnosticLocation(parsed, parsed.ContentMappers()![0], s_pluginsNamePath);
        Assert.Equal("1", file!.Text()[loc.Pos..loc.End]);
    }

    public static TheoryData<string> InheritedLocationCases() => ["nested option", "array element", "options object", "unknown mapper"];

    [Theory]
    [MemberData(nameof(InheritedLocationCases))]
    public void TestContentMapperOptionDiagnosticLocationInheritedFromExtendedConfig(string name)
    {
        var config = new TestConfig
        {
            JsonText = """{ "extends": "../base/tsconfig.base.json" }""",
            ConfigFileName = "tsconfig.json",
            BasePath = "/project",
            AllFileList = new()
            {
                ["/base/tsconfig.base.json"] = """
                    {
                    				"contentMappers": [{
                    					"package": "mapper",
                    					"extensions": [".vue"],
                    					"options": { "plugins": [{ "name": 1 }] }
                    				}]
                    			}
                    """,
                ["/project/index.ts"] = "export {};",
                ["/node_modules/mapper/package.json"] = MapperPackageJson,
            },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        IFS fs = TsOptionsTestUtil.NewVFS(config.AllFileList, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedWithJsonSourceFileApi(config, fs, (RootedDirectoryPath)config.BasePath);
        Assert.Empty(parsed.Errors);
        Assert.Single(parsed.ContentMappers()!);

        // The project's own config file has no "contentMappers" syntax, so the diagnostic has no location,
        // like other program-time config errors from an extended config.
        (Mapper mapper, OptionPathSegment[]? path) = name switch
        {
            "nested option" => (parsed.ContentMappers()![0], s_pluginsNamePath),
            "array element" => (parsed.ContentMappers()![0], new OptionPathSegment[] { new() { Property = "plugins" }, new() { Index = 0, IsIndex = true } }),
            "options object" => (parsed.ContentMappers()![0], null),
            _ => (new Mapper(), new OptionPathSegment[] { new() { Property = "plugins" } }),
        };
        (SourceFile? file, TextRange loc) = TsOptionsUtil.GetContentMapperOptionDiagnosticLocation(parsed, mapper, path);
        Assert.Null(file);
        Assert.Equal(TextRange.UndefinedTextRange(), loc);
    }

    private static string ContentMappersWithPluginName(string name) =>
        "\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"], \"options\": { \"plugins\": [{ \"name\": \"" + name + "\" }] } }]";

    public static TheoryData<string> WithExtendsCases() => ["two levels of extends", "earlier entry of an extends list", "overridden in the child"];

    [Theory]
    [MemberData(nameof(WithExtendsCases))]
    public void TestContentMapperOptionDiagnosticLocationWithExtends(string name)
    {
        (string jsonText, Dictionary<string, string> files, string wantFile, string want) = name switch
        {
            "two levels of extends" => (
                """{ "extends": "../config/middle.json" }""",
                new Dictionary<string, string>
                {
                    ["/config/middle.json"] = """{ "extends": "./base.json" }""",
                    ["/config/base.json"] = "{ " + ContentMappersWithPluginName("base") + " }",
                },
                "",
                ""),
            "earlier entry of an extends list" => (
                """{ "extends": ["../config/base.json", "../config/other.json"] }""",
                new Dictionary<string, string>
                {
                    ["/config/base.json"] = "{ " + ContentMappersWithPluginName("base") + " }",
                    ["/config/other.json"] = """{ "compilerOptions": { "strict": true } }""",
                },
                "",
                ""),
            _ => (
                """{ "extends": "../config/base.json", """ + ContentMappersWithPluginName("child") + " }",
                new Dictionary<string, string>
                {
                    ["/config/base.json"] = "{ " + ContentMappersWithPluginName("base") + " }",
                },
                "/project/tsconfig.json",
                "\"child\""),
        };
        var config = new TestConfig
        {
            JsonText = jsonText,
            ConfigFileName = "tsconfig.json",
            BasePath = "/project",
            AllFileList = new()
            {
                ["/project/index.ts"] = "export {};",
                ["/node_modules/mapper/package.json"] = MapperPackageJson,
            },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        foreach (KeyValuePair<string, string> entry in files)
        {
            config.AllFileList[entry.Key] = entry.Value;
        }
        IFS fs = TsOptionsTestUtil.NewVFS(config.AllFileList, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedWithJsonSourceFileApi(config, fs, (RootedDirectoryPath)config.BasePath);
        Assert.Empty(parsed.Errors);
        Assert.Single(parsed.ContentMappers()!);
        (SourceFile? file, TextRange loc) = TsOptionsUtil.GetContentMapperOptionDiagnosticLocation(parsed, parsed.ContentMappers()![0], s_pluginsNamePath);
        if (wantFile == "")
        {
            Assert.Null(file);
            Assert.Equal(TextRange.UndefinedTextRange(), loc);
            return;
        }
        Assert.NotNull(file);
        Assert.Equal((RootedFilePath)wantFile, file.FileName());
        Assert.Equal(want, file.Text()[loc.Pos..loc.End]);
    }

    [Theory]
    [InlineData("property")]
    [InlineData("index")]
    public void TestContentMapperOptionDiagnosticLocationWithoutContentMappersSyntax(string name)
    {
        var config = new TestConfig
        {
            JsonText = "{}",
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = new() { ["/index.ts"] = "export {};" },
        };
        IFS fs = TsOptionsTestUtil.NewVFS(config.AllFileList, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedWithJsonSourceFileApi(config, fs, (RootedDirectoryPath)config.BasePath);
        var mapper = new Mapper();
        parsed.ParsedConfig.ContentMappers = [mapper];
        OptionPathSegment[] path = name == "property" ? [new() { Property = "plugins" }] : [new() { Index = 0, IsIndex = true }];
        (SourceFile? file, TextRange loc) = TsOptionsUtil.GetContentMapperOptionDiagnosticLocation(parsed, mapper, path);
        Assert.Null(file);
        Assert.Equal(TextRange.UndefinedTextRange(), loc);
    }

    [Theory]
    [MemberData(nameof(Apis))]
    public void TestContentMappersAreInheritedFromExtendedConfig(string api)
    {
        var config = new TestConfig
        {
            JsonText = """{ "extends": "./base.json" }""",
            ConfigFileName = "tsconfig.json",
            BasePath = "/project",
            AllFileList = new()
            {
                ["/project/base.json"] = """{ "contentMappers": [{ "package": "vue-mapper", "extensions": [".vue"] }], "include": ["src"] }""",
                ["/project/src/index.ts"] = "export {};",
                ["/project/src/component.vue"] = "<template></template>",
                ["/project/node_modules/vue-mapper/package.json"] = """{ "name": "vue-mapper", "version": "1.2.3", "typescript": { "contentMapper": { "exec": ["node", "./mapper.js"] } } }""",
            },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        IFS fs = TsOptionsTestUtil.NewVFS(config.AllFileList, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedFor(api)(config, fs, (RootedDirectoryPath)config.BasePath);
        Assert.Empty(parsed.Errors);
        Assert.Single(parsed.ContentMappers()!);
        Assert.Equal("vue-mapper", parsed.ContentMappers()![0].Package);
        Assert.Equal([".vue"], parsed.ContentMapperExtensions());
        Assert.Contains((RootedFilePath)"/project/src/component.vue", parsed.FileNames());
    }

    [Theory]
    [MemberData(nameof(Apis))]
    public void TestInheritedContentMapperPackagePathIsResolvedFromDeclaringConfig(string api)
    {
        var config = new TestConfig
        {
            JsonText = """{ "extends": "../config/middle.json" }""",
            ConfigFileName = "tsconfig.json",
            BasePath = "/repo/app",
            AllFileList = new()
            {
                ["/repo/config/middle.json"] = """{ "extends": "./base.json" }""",
                ["/repo/config/base.json"] = """
                    { "contentMappers": [
                    				{ "package": "./mapper", "extensions": [".vue"] },
                    				{ "package": "named-mapper", "extensions": [".view"] }
                    			] }
                    """,
                ["/repo/config/mapper/package.json"] = """
                    {
                    				"name": "config-mapper",
                    				"typescript": { "contentMapper": { "exec": ["run"] } }
                    			}
                    """,
                ["/repo/config/node_modules/named-mapper/package.json"] = """
                    {
                    				"name": "config-named-mapper",
                    				"typescript": { "contentMapper": { "exec": ["run"] } }
                    			}
                    """,
                ["/repo/app/mapper/package.json"] = """
                    {
                    				"name": "app-mapper",
                    				"typescript": { "contentMapper": { "exec": ["run"] } }
                    			}
                    """,
                ["/repo/app/node_modules/named-mapper/package.json"] = """
                    {
                    				"name": "app-named-mapper",
                    				"typescript": { "contentMapper": { "exec": ["run"] } }
                    			}
                    """,
                ["/repo/app/index.ts"] = "",
            },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        IFS fs = TsOptionsTestUtil.NewVFS(config.AllFileList, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedFor(api)(config, fs, (RootedDirectoryPath)config.BasePath);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, parsed.ContentMappers()!.Length);
        Assert.Equal((RootedDirectoryPath)"/repo/config/mapper", parsed.ContentMappers()![0].PackageDirectory);
        Assert.Equal("config-mapper", parsed.ContentMappers()![0].Manifest.Name);
        Assert.Equal("named-mapper", parsed.ContentMappers()![1].Package);
        Assert.Equal((RootedDirectoryPath)"/repo/config/node_modules/named-mapper", parsed.ContentMappers()![1].PackageDirectory);
        Assert.Equal("config-named-mapper", parsed.ContentMappers()![1].Manifest.Name);
    }

    [Theory]
    [MemberData(nameof(Apis))]
    public void TestContentMappersRegisterWithoutRunExternalCode(string api)
    {
        var config = new TestConfig
        {
            JsonText = """{ "contentMappers": [{ "package": "vue-mapper", "extensions": [".vue"] }] }""",
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = new()
            {
                ["/app.ts"] = "export {}",
                ["/App.vue"] = "<template />",
                ["/node_modules/vue-mapper/package.json"] = """
                    {
                    				"name": "vue-mapper",
                    				"typescript": { "contentMapper": { "exec": ["run"] } }
                    			}
                    """,
            },
            // ExistingOptions omitted: --runExternalCode is not set.
        };
        IFS fs = TsOptionsTestUtil.NewVFS(With(config.AllFileList, "/tsconfig.json", config.JsonText), CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedFor(api)(config, fs, (RootedDirectoryPath)config.BasePath);
        Assert.Empty(parsed.Errors);
        Assert.Single(parsed.ContentMappers()!);
        Assert.Equal([".vue"], parsed.ContentMapperExtensions());
        Assert.Contains((RootedFilePath)"/App.vue", parsed.FileNames());
    }

    [Theory]
    [MemberData(nameof(Apis))]
    public void TestUnresolvedContentMapperDoesNotRegisterExtensions(string api)
    {
        var config = new TestConfig
        {
            JsonText = """{ "contentMappers": [{ "package": "missing-mapper", "extensions": [".vue"] }], "include": ["src"] }""",
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = new() { ["/src/app.ts"] = "export {}", ["/src/Component.vue"] = "<template />" },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        IFS fs = TsOptionsTestUtil.NewVFS(config.AllFileList, CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedFor(api)(config, fs, (RootedDirectoryPath)config.BasePath);

        Assert.Empty(parsed.ContentMappers() ?? []);
        Assert.Empty(parsed.ContentMapperExtensions());
        Assert.DoesNotContain((RootedFilePath)"/src/Component.vue", parsed.FileNames());
        Assert.Contains((RootedFilePath)"/src/app.ts", parsed.FileNames());
    }

    private static readonly (string name, string contentMappers, int expectedCode)[] s_contentMapperValidationTests =
    [
        ("extension without leading dot", """[{ "package": "vue-mapper", "extensions": ["vue"] }]""", Diagnostics.Content_mapper_file_extension_0_must_begin_with_a.Code()),
        ("source extension contains slash", """[{ "package": "x", "extensions": [".vue/foo"] }]""", Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators.Code()),
        ("source extension contains backslash", """[{ "package": "x", "extensions": [".vue\\foo"] }]""", Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators.Code()),
        ("output extension key contains slash", """[{ "package": "x", "extensions": [".vue"], "outputExtensions": {".vue/foo": ".js"} }]""", Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators.Code()),
        ("output extension key contains backslash", """[{ "package": "x", "extensions": [".vue"], "outputExtensions": {".vue\\foo": ".js"} }]""", Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators.Code()),
        ("output extension value contains slash", """[{ "package": "x", "extensions": [".vue"], "outputExtensions": {".vue": ".js/foo"} }]""", Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators.Code()),
        ("output extension value contains backslash", """[{ "package": "x", "extensions": [".vue"], "outputExtensions": {".vue": ".js\\foo"} }]""", Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators.Code()),
        ("built-in extension", """[{ "package": "x", "extensions": [".ts"] }]""", Diagnostics.Content_mapper_file_extension_0_cannot_be_registered_because_it_ends_in_a_built_in_extension.Code()),
        ("missing extensions", """[{ "package": "x" }]""", Diagnostics.Content_mapper_0_must_specify_extensions_in_tsconfig_or_its_package_manifest.Code()),
        ("duplicate extension across mappers", """[{ "package": "a", "extensions": [".vue"] }, { "package": "b", "extensions": [".vue"] }]""", Diagnostics.Content_mapper_file_extension_0_is_registered_by_more_than_one_content_mapper.Code()),
        ("extensions is not an array", """[{ "package": "x", "extensions": ".vue" }]""", Diagnostics.Compiler_option_0_requires_a_value_of_type_1.Code()),
        ("extensions contains a non-string", """[{ "package": "x", "extensions": [".vue", 1] }]""", Diagnostics.Compiler_option_0_requires_a_value_of_type_1.Code()),
        ("package is not a string", """[{ "package": ["x"], "extensions": [".vue"] }]""", Diagnostics.Compiler_option_0_requires_a_value_of_type_1.Code()),
        ("missing package", """[{ "extensions": [".vue"] }]""", Diagnostics.Compiler_option_0_requires_a_value_of_type_1.Code()),
        ("options is not an object", """[{ "package": "x", "extensions": [".vue"], "options": ["strict"] }]""", Diagnostics.Compiler_option_0_requires_a_value_of_type_1.Code()),
        ("include is not an array", """[{ "package": "x", "extensions": [".vue"], "include": "src" }]""", Diagnostics.Compiler_option_0_requires_a_value_of_type_1.Code()),
        ("include contains a non-string", """[{ "package": "x", "extensions": [".vue"], "include": [1] }]""", Diagnostics.Compiler_option_0_requires_a_value_of_type_1.Code()),
        ("include ends in recursion", """[{ "package": "x", "extensions": [".vue"], "include": ["src/**"] }]""", Diagnostics.File_specification_cannot_end_in_a_recursive_directory_wildcard_Asterisk_Asterisk_Colon_0.Code()),
        ("incompatible output extensions", """
            [
            				{ "package": "a", "extensions": [".vue"], "outputExtensions": {".vue": ".js"}, "include": ["src"] },
            				{ "package": "b", "extensions": [".vue"] }
            			]
            """, Diagnostics.Content_mapper_0_is_also_registered_for_the_extension_1_but_has_a_conflicting_outputExtensions_mapping_Each_registration_for_this_extension_must_produce_the_same_output_file_name.Code()),
    ];

    public static TheoryData<string, string> ContentMapperValidationCases()
    {
        var data = new TheoryData<string, string>();
        foreach ((string name, _, _) in s_contentMapperValidationTests)
        {
            data.Add(name, "json api");
            data.Add(name, "jsonSourceFile api");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ContentMapperValidationCases))]
    public void TestContentMappersValidation(string name, string apiName)
    {
        (_, string contentMappers, int expectedCode) = Array.Find(s_contentMapperValidationTests, t => t.name == name);
        var config = new TestConfig
        {
            JsonText = """{ "contentMappers": """ + contentMappers + " }",
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = new() { ["/app.ts"] = "export {}" },
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        if (name is "duplicate extension across mappers" or "incompatible output extensions")
        {
            config.AllFileList["/node_modules/a/package.json"] = """{ "name": "a", "version": "1.0.0", "typescript": { "contentMapper": { "exec": ["a"] } } }""";
            config.AllFileList["/node_modules/b/package.json"] = """{ "name": "b", "version": "1.0.0", "typescript": { "contentMapper": { "exec": ["b"] } } }""";
        }
        if (name == "missing extensions")
        {
            config.AllFileList["/node_modules/x/package.json"] = """{ "name": "x", "typescript": { "contentMapper": { "exec": ["x"] } } }""";
        }
        IFS fs = TsOptionsTestUtil.NewVFS(With(config.AllFileList, "/tsconfig.json", config.JsonText), CaseSensitivity.CaseSensitive);
        ParsedCommandLine parsed = GetParsedFor(apiName)(config, fs, (RootedDirectoryPath)config.BasePath);
        Diagnostic? diagnostic = parsed.Errors.Find(d => d.Code() == expectedCode);
        Assert.True(diagnostic is not null, $"expected diagnostic {expectedCode}, got errors: {string.Join(", ", parsed.Errors.ConvertAll(d => d.Code()))}");
        switch (name)
        {
            case "built-in extension":
                Assert.Empty(parsed.ContentMappers() ?? []);
                Assert.Empty(parsed.ContentMapperExtensions());
                break;
            case "duplicate extension across mappers":
                Assert.Equal(2, parsed.ContentMappers()!.Length);
                Assert.Equal([".vue"], parsed.ContentMappers()![0].Definition.Extensions!);
                Assert.Empty(parsed.ContentMappers()![1].Definition.Extensions ?? []);
                Assert.Equal([".vue"], parsed.ContentMapperExtensions());
                break;
            case "missing extensions" or "extensions is not an array" or "extensions contains a non-string" or "package is not a string" or "missing package" or "options is not an object":
                Assert.Empty(parsed.ContentMappers() ?? []);
                break;
        }

        // With the jsonSourceFile API the diagnostic is located at the offending tsconfig syntax.
        if (apiName == "jsonSourceFile api")
        {
            Assert.True(diagnostic.File() is not null, $"expected diagnostic {expectedCode} to have a source file");
            Assert.True(diagnostic.Len() > 0, $"expected diagnostic {expectedCode} to have a non-empty location");
        }
    }

    [Theory]
    [InlineData("built-in extension on case-insensitive host", false, """[{ "package": "mapper", "extensions": [".TS"] }]""")]
    [InlineData("duplicate extension on case-insensitive host", false, """[{ "package": "a", "extensions": [".vue"] }, { "package": "b", "extensions": [".VUE"] }]""")]
    [InlineData("built-in extension on case-sensitive host", true, """[{ "package": "mapper", "extensions": [".TS"] }]""")]
    [InlineData("mapper extension casing is distinct on case-sensitive host", true, """[{ "package": "a", "extensions": [".vue"] }, { "package": "b", "extensions": [".VUE"] }]""")]
    public void TestContentMapperExtensionValidationUsesHostCaseSensitivity(string name, bool caseSensitive, string contentMappers)
    {
        int expectedCode = name switch
        {
            "built-in extension on case-insensitive host" or "built-in extension on case-sensitive host" =>
                Diagnostics.Content_mapper_file_extension_0_cannot_be_registered_because_it_ends_in_a_built_in_extension.Code(),
            "duplicate extension on case-insensitive host" => Diagnostics.Content_mapper_file_extension_0_is_registered_by_more_than_one_content_mapper.Code(),
            _ => 0,
        };
        CaseSensitivity caseSensitivity = caseSensitive ? CaseSensitivity.CaseSensitive : CaseSensitivity.CaseInsensitive;
        var files = new Dictionary<string, string>
        {
            ["/tsconfig.json"] = """{ "contentMappers": """ + contentMappers + " }",
            ["/app.ts"] = "export {};",
            ["/node_modules/mapper/package.json"] = MapperPackageJson,
            ["/node_modules/a/package.json"] = """{ "name": "a", "version": "1.0.0", "typescript": { "contentMapper": { "exec": ["a"] } } }""",
            ["/node_modules/b/package.json"] = """{ "name": "b", "version": "1.0.0", "typescript": { "contentMapper": { "exec": ["b"] } } }""",
        };
        IFS fs = TsOptionsTestUtil.NewVFS(files, caseSensitivity);
        var config = new TestConfig
        {
            JsonText = files["/tsconfig.json"],
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = files,
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        ParsedCommandLine parsed = GetParsedWithJsonSourceFileApi(config, fs, (RootedDirectoryPath)config.BasePath);
        if (expectedCode == 0)
        {
            Assert.Empty(parsed.Errors);
        }
        else
        {
            Assert.True(parsed.Errors.Exists(d => d.Code() == expectedCode), $"expected diagnostic {expectedCode}");
        }
    }

    public static TheoryData<string, bool> CompoundExtensions()
    {
        var data = new TheoryData<string, bool>();
        foreach (bool caseSensitive in new[] { false, true })
        {
            var extensions = new List<string> { ".y.z", ".component.tsx.vue" };
            foreach (string extension in CoreUtil.Flatten<string>(TsPathUtil.AllSupportedExtensionsWithJson)!)
            {
                extensions.Add(".component" + extension);
                extensions.Add(".component" + extension.ToUpperInvariant());
            }
            foreach (string extension in extensions)
            {
                data.Add(extension, caseSensitive);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CompoundExtensions))]
    public void TestContentMapperCompoundExtensionValidation(string extension, bool caseSensitive)
    {
        CaseSensitivity caseSensitivity = caseSensitive ? CaseSensitivity.CaseSensitive : CaseSensitivity.CaseInsensitive;
        var files = new Dictionary<string, string>
        {
            // Go: fmt.Sprintf("%q", extension) — the extensions here are plain ASCII.
            ["/tsconfig.json"] = "{ \"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\"" + extension + "\"] }] }",
            ["/app.ts"] = "export {};",
            ["/node_modules/mapper/package.json"] = """
                {
                						"name": "mapper",
                						"typescript": { "contentMapper": { "exec": ["mapper"] } }
                					}
                """,
        };
        IFS fs = TsOptionsTestUtil.NewVFS(files, caseSensitivity);
        var config = new TestConfig
        {
            JsonText = files["/tsconfig.json"],
            ConfigFileName = "tsconfig.json",
            BasePath = "/",
            AllFileList = files,
            ExistingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue },
        };
        ParsedCommandLine parsed = GetParsedWithJsonSourceFileApi(config, fs, (RootedDirectoryPath)config.BasePath);
        if (extension is ".y.z" or ".component.tsx.vue")
        {
            Assert.Empty(parsed.Errors);
            Assert.Equal([extension], parsed.ContentMapperExtensions());
        }
        else
        {
            Assert.Single(parsed.Errors);
            Assert.Equal(Diagnostics.Content_mapper_file_extension_0_cannot_be_registered_because_it_ends_in_a_built_in_extension.Code(), parsed.Errors[0].Code());
            Assert.Empty(parsed.ContentMapperExtensions());
        }
    }

    /// <summary>Go: <c>parseSrcCompiler</c>.</summary>
    private static ParsedCommandLine ParseSrcCompiler()
    {
        RootedDirectoryPath compilerDir = TsPathUtil.RootedDirectoryPathFromAbsolute(Path.Combine(TsOptionsTestUtil.TestDataPath(), "fixtures", "compiler").Replace('\\', '/'));
        RootedFilePath tsconfigFileName = compilerDir.ResolveFile("tsconfig.json");
        IFS fs = OsVfsUtil.FS();
        (string jsonText, bool ok) = fs.ReadFile(tsconfigFileName);
        Assert.True(ok);
        TsConfigSourceFile configFile = TsOptionsUtil.NewTsconfigSourceFileFromFilePath(
            tsconfigFileName,
            fs.CaseSensitivity().PathKey((RootedPath)tsconfigFileName),
            jsonText);
        ParsedCommandLine parsed = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            configFile,
            TsOptionsUtil.NewDefaultParseConfigHost(fs),
            compilerDir,
            null,
            null,
            null,
            null);
        Assert.True(parsed.Errors.Count == 0, "Expected no errors in parsed command line");
        return parsed;
    }

    [Fact]
    public void TestParseSrcCompiler()
    {
        ParsedCommandLine parsed = ParseSrcCompiler();
        CompilerOptions opts = parsed.CompilerOptions()!;
        Assert.True(GoReflect.DeepEqual(opts.Types, Array.Empty<string>()));
        Assert.Equal(ModuleKind.NodeNext, opts.Module);
        Assert.Equal(ModuleResolutionKind.NodeNext, opts.ModuleResolution);
        Assert.Equal(ScriptTarget.ES2020, opts.Target);
        Assert.Equal(79, parsed.FileNames().Length);
        RootedDirectoryPath configDirectory = opts.ConfigFilePath.Directory();
        foreach (string file in new[] { "checker.ts", "diagnosticInformationMap.generated.ts", "node.d.ts", "program.ts" })
        {
            Assert.Contains(configDirectory.ResolveFile(file), parsed.FileNames());
        }
    }

    /// <summary>
    /// memoCache is a minimal memoizing ExtendedConfigCache used by tests to simulate cache hits across multiple parses
    /// of configs that extend a common base.
    /// </summary>
    private sealed class MemoCache : ExtendedConfigCache
    {
        private Dictionary<PathKey, ExtendedConfigCacheEntry>? _m;

        public ExtendedConfigCacheEntry GetExtendedConfig(RootedFilePath fileName, PathKey path, PathKey[]? resolutionStack, IFS fs)
        {
            _m ??= new Dictionary<PathKey, ExtendedConfigCacheEntry>();
            if (_m.TryGetValue(path, out ExtendedConfigCacheEntry? e))
            {
                return e;
            }
            e = TsOptionsUtil.ParseExtendedConfig(fileName, path, resolutionStack, fs, this);
            _m[path] = e;
            return e;
        }
    }

    private static ParsedCommandLine ParseConfigWithCache(IFS fs, RootedFilePath configFileName, ExtendedConfigCache cache)
    {
        PathKey cfgPath = fs.CaseSensitivity().PathKey((RootedPath)configFileName);
        (string jsonText, bool ok) = fs.ReadFile(configFileName);
        Assert.True(ok, $"missing {configFileName} in test fs");
        var tsConfigSourceFile = new TsConfigSourceFile
        {
            SourceFile = ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = configFileName, PathKey = cfgPath }, jsonText, ScriptKind.JSON),
        };
        return TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            tsConfigSourceFile,
            TsOptionsUtil.NewDefaultParseConfigHost(fs),
            (RootedDirectoryPath)"/",
            null,
            null,
            null,
            cache);
    }

    /// <summary>
    /// TestExtendedConfigErrorsAppearOnCacheHit verifies that diagnostics produced while parsing an extended config are
    /// still reported when the extended config comes from the cache.
    /// </summary>
    [Fact]
    public void TestExtendedConfigErrorsAppearOnCacheHit_SingleConfigParsedTwice()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new()
        {
            ["/tsconfig.json"] = """
                {
                  "extends": "./base.json"
                }
                """,
            // 'excludes' instead of 'exclude' triggers diagnostic
            ["/base.json"] = """
                {
                  "excludes": ["**/*.ts"]
                }
                """,
            ["/app.ts"] = "export {}",
        }, CaseSensitivity.CaseSensitive);

        var cache = new MemoCache();
        ParsedCommandLine first = ParseConfigWithCache(fs, (RootedFilePath)"/tsconfig.json", cache);
        Assert.True(first.Errors.Count > 0, "expected diagnostics on first parse, got 0");
        ParsedCommandLine second = ParseConfigWithCache(fs, (RootedFilePath)"/tsconfig.json", cache);
        Assert.True(second.Errors.Count > 0, "expected diagnostics on second parse (cache hit), got 0");
    }

    [Fact]
    public void TestExtendedConfigErrorsAppearOnCacheHit_TwoConfigsShareSameBase()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new()
        {
            ["/base.json"] = """
                {
                  "excludes": ["**/*.ts"]
                }
                """,
            ["/projA/tsconfig.json"] = """
                {
                  "extends": "../base.json"
                }
                """,
            ["/projB/tsconfig.json"] = """
                {
                  "extends": "../base.json"
                }
                """,
            ["/projA/app.ts"] = "export {}",
            ["/projB/app.ts"] = "export {}",
        }, CaseSensitivity.CaseSensitive);

        var cache = new MemoCache();
        ParsedCommandLine first = ParseConfigWithCache(fs, (RootedFilePath)"/projA/tsconfig.json", cache);
        Assert.True(first.Errors.Count > 0, "expected diagnostics for projA parse, got 0");
        ParsedCommandLine second = ParseConfigWithCache(fs, (RootedFilePath)"/projB/tsconfig.json", cache);
        Assert.True(second.Errors.Count > 0, "expected diagnostics for projB parse (cache hit on base), got 0");
    }

    [Fact]
    public void TestExtendedConfigConfigDirPathsAreNotCached()
    {
        IFS fs = TsOptionsTestUtil.NewVFS(new()
        {
            ["/tsconfig.base.json"] = """
                {
                  "compilerOptions": {
                    "paths": {
                      "@pkg/*": ["${configDir}/src/*"]
                    }
                  }
                }
                """,
            ["/packages/a/tsconfig.json"] = """
                {
                  "extends": "../../tsconfig.base.json"
                }
                """,
            ["/packages/b/tsconfig.json"] = """
                {
                  "extends": "../../tsconfig.base.json"
                }
                """,
            ["/packages/a/index.ts"] = "export {}",
            ["/packages/b/index.ts"] = "export {}",
        }, CaseSensitivity.CaseSensitive);
        var cache = new MemoCache();

        ParsedCommandLine ParseConfig(string configFileName)
        {
            (ParsedCommandLine? parsed, List<Diagnostic>? errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile((RootedFilePath)configFileName, null, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), cache);
            Assert.True((errors?.Count ?? 0) == 0, $"unexpected errors parsing {configFileName}");
            return parsed!;
        }

        ParseConfig("/packages/a/tsconfig.json");
        var paths = ParseConfig("/packages/b/tsconfig.json").CompilerOptions()!.Paths;
        Assert.Equal(["/packages/b/src/*"], paths!.GetOrZero("@pkg/*")!);
    }

    [Fact]
    public void TestParseJsonConfigFileContentSingleThreadedReadsDirectoriesSerially()
    {
        var files = new Dictionary<string, string>();
        for (int i = 0; i < 16; i++)
        {
            files[$"/project/dir{i}/index.ts"] = "";
        }
        IFS @base = TsOptionsTestUtil.NewVFS(files, CaseSensitivity.CaseSensitive);
        int inFlight = 0, maxInFlight = 0;
        IFS fs = WrapVfsUtil.Wrap(@base, new Replacements
        {
            GetAccessibleEntries = path =>
            {
                int n = Interlocked.Increment(ref inFlight);
                while (true)
                {
                    int current = Volatile.Read(ref maxInFlight);
                    if (n <= current || Interlocked.CompareExchange(ref maxInFlight, n, current) == current)
                    {
                        break;
                    }
                }
                try
                {
                    // Give concurrent readers time to overlap.
                    Thread.Sleep(1);
                    return @base.GetAccessibleEntries(path);
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                }
            },
        });

        ParsedCommandLine parsed = TsOptionsUtil.ParseJsonConfigFileContent(
            new Dictionary<string, object?>(), // Go: map[string]any{}
            TsOptionsUtil.NewDefaultParseConfigHost(fs),
            (RootedDirectoryPath)"/project",
            new CompilerOptions { SingleThreaded = Tristate.TSTrue },
            (RootedFilePath)"/project/tsconfig.json",
            null, /*resolutionStack*/
            null /*extendedConfigCache*/);

        Assert.Equal(16, parsed.FileNames().Length);
        Assert.Equal(1, Volatile.Read(ref maxInFlight));
    }
}

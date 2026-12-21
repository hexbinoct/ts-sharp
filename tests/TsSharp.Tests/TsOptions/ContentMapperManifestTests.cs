// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/contentmappers_test.go (contentMapperTestParseConfigHost,
// TestParseConfigHostContentMapperAuthorization, TestResolveContentMapperManifest*)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Tests.TsOptions;

public class ContentMapperManifestTests
{
    /// <summary>Go: <c>contentMapperTestParseConfigHost</c>.</summary>
    private sealed class ContentMapperTestParseConfigHost(ParseConfigHost inner, bool allowed) : ParseConfigHost
    {
        public RootedDirectoryPath PackageDirectory;

        public IFS FS() => inner.FS();

        public bool IsContentMapperPackageAllowed(RootedDirectoryPath packageDirectory)
        {
            PackageDirectory = packageDirectory;
            return allowed;
        }
    }

    private static IFS FromMap(Dictionary<string, string> files) => VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestParseConfigHostContentMapperAuthorization(bool allowed)
    {
        IFS fs = FromMap(new()
        {
            ["/project/tsconfig.json"] = """
                {
                					"compilerOptions": { "noLib": true },
                					"contentMappers": [{ "package": "mapper", "extensions": [".vue"] }]
                				}
                """,
            ["/project/index.ts"] = "",
            ["/project/node_modules/mapper/package.json"] = """
                {
                					"name": "mapper",
                					"typescript": { "contentMapper": { "exec": ["run"] } }
                				}
                """,
        });
        var host = new ContentMapperTestParseConfigHost(TsOptionsUtil.NewDefaultParseConfigHost(fs), allowed);
        (ParsedCommandLine? commandLine, List<Diagnostic>? errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(
            (RootedFilePath)"/project/tsconfig.json",
            new CompilerOptions { RunExternalCode = Tristate.TSTrue },
            null,
            host,
            null);
        Assert.Equal(0, errors?.Count ?? 0);
        Assert.Equal((RootedDirectoryPath)"/project/node_modules/mapper", host.PackageDirectory);
        if (allowed)
        {
            Assert.Single(commandLine!.ContentMappers() ?? []);
            Assert.Equal([".vue"], commandLine.ContentMapperExtensions());
            Assert.Empty(commandLine.GetConfigFileParsingDiagnostics());
        }
        else
        {
            Assert.Empty(commandLine!.ContentMappers() ?? []);
            Assert.Empty(commandLine.ContentMapperExtensions());
            Diagnostic[] diagnosticsFound = commandLine.GetConfigFileParsingDiagnostics();
            Assert.Single(diagnosticsFound);
            Assert.Equal(Diagnostics.The_content_mapper_package_0_is_outside_the_open_workspace_and_will_not_be_loaded.Code(), diagnosticsFound[0].Code());
        }
    }

    [Theory]
    [InlineData("\"invalid\"")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\".vue\": 1}")]
    [InlineData("{\".vue\": null}")]
    [InlineData("{\".vue/foo\": \".js\"}")]
    [InlineData("{\".vue\\\\foo\": \".js\"}")]
    [InlineData("{\".vue\": \".js/foo\"}")]
    [InlineData("{\".vue\": \".js\\\\foo\"}")]
    public void TestResolveContentMapperManifestRejectsMalformedOutputExtensions(string value)
    {
        IFS fs = FromMap(new()
        {
            ["/home/project/node_modules/mapper/package.json"] = "{\n\t\t\t\t\t\"name\": \"mapper\",\n\t\t\t\t\t\"typescript\": { \"contentMapper\": { \"exec\": [\"run\"], \"outputExtensions\": " + value + " } }\n\t\t\t\t}",
        });
        (_, _, Diagnostic? diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), (RootedFilePath)"/home/project/tsconfig.json", "mapper");
        Assert.True(diagnostic is not null, "expected malformed outputExtensions to be rejected");
    }

    [Fact]
    public void TestResolveContentMapperManifest()
    {
        IFS fs = FromMap(new()
        {
            ["/home/project/node_modules/vue-ts-mapper/package.json"] = """
                {
                	"name": "vue-ts-mapper",
                	"version": "1.2.3",
                	"typescript": { "contentMapper": { "exec": ["node", "./dist/mapper.js"], "compilerOptions": ["target", "jsx"], "outputExtensions": { ".vue": ".js" } } }
                }
                """,
            ["/home/node_modules/@scope/noversion/package.json"] = """
                {
                	"name": "@scope/noversion",
                	"typescript": { "contentMapper": { "exec": ["run"] } }
                }
                """,
            ["/home/project/node_modules/no-name/package.json"] = """
                {
                	"version": "1.0.0"
                }
                """,
            ["/home/project/node_modules/no-manifest/package.json"] = """
                {
                	"name": "no-manifest"
                }
                """,
            ["/home/project/node_modules/no-exec/package.json"] = """
                {
                	"name": "no-exec",
                	"typescript": { "contentMapper": {} }
                }
                """,
            ["/home/project/node_modules/bad-exec/package.json"] = """
                {
                	"name": "bad-exec",
                	"typescript": { "contentMapper": { "exec": "node ./mapper.js" } }
                }
                """,
            ["/home/project/node_modules/bad-output-extension/package.json"] = """
                {
                	"name": "bad-output-extension",
                	"typescript": { "contentMapper": { "exec": ["run"], "outputExtensions": { ".vue": "js" } } }
                }
                """,
        });
        var configFile = (RootedFilePath)"/home/project/tsconfig.json";

        // Name, version, and the verbatim exec argv are preserved.
        (Manifest manifest, RootedDirectoryPath packageDirectory, Diagnostic? diagnostic) =
            TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), configFile, "vue-ts-mapper");
        Assert.Null(diagnostic);
        Assert.Equal("vue-ts-mapper", manifest.Name);
        Assert.Equal("1.2.3", manifest.Version);
        Assert.Equal((RootedDirectoryPath)"/home/project/node_modules/vue-ts-mapper", packageDirectory);
        Assert.Equal(["node", "./dist/mapper.js"], manifest.Exec!);
        Assert.Equal(["target", "jsx"], manifest.CompilerOptions!);
        Assert.Equal(new Dictionary<string, string> { [".vue"] = ".js" }, manifest.DefaultOutputExtensions);

        // Resolution walks up node_modules; a package with no version resolves to a name and empty version.
        (manifest, _, diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), (RootedFilePath)"/home/project/src/tsconfig.json", "@scope/noversion");
        Assert.Null(diagnostic);
        Assert.Equal("@scope/noversion", manifest.Name);
        Assert.Equal("", manifest.Version);

        // A package that is not installed reports a resolution diagnostic.
        (_, _, diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), configFile, "missing-mapper");
        Assert.NotNull(diagnostic);
        Assert.Equal(Diagnostics.The_content_mapper_package_0_could_not_be_resolved.Code(), diagnostic.Code());

        // A package whose package.json has no name reports a diagnostic.
        (_, packageDirectory, diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), configFile, "no-name");
        Assert.NotNull(diagnostic);
        Assert.Equal((RootedDirectoryPath)"/home/project/node_modules/no-name", packageDirectory);
        Assert.Equal(Diagnostics.The_package_json_of_the_content_mapper_package_0_does_not_specify_a_name.Code(), diagnostic.Code());

        // A package that does not declare a "typescript.contentMapper" object reports a diagnostic.
        (_, _, diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), configFile, "no-manifest");
        Assert.NotNull(diagnostic);
        Assert.Equal(Diagnostics.The_package_json_of_the_content_mapper_package_0_does_not_declare_a_typescript_contentMapper_object.Code(), diagnostic.Code());

        // A "typescript.contentMapper" with no "exec", or an "exec" of the wrong type, reports a diagnostic.
        foreach (string pkg in (string[])["no-exec", "bad-exec"])
        {
            (_, _, diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), configFile, pkg);
            Assert.True(diagnostic is not null, "expected a diagnostic for " + pkg);
            Assert.Equal(Diagnostics.The_typescript_contentMapper_exec_of_the_content_mapper_package_0_must_be_a_non_empty_array_of_strings.Code(), diagnostic.Code());
        }

        (_, _, diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), configFile, "bad-output-extension");
        Assert.Equal(
            Diagnostics.The_typescript_contentMapper_outputExtensions_of_the_content_mapper_package_0_contains_an_invalid_mapping_from_1_to_2_Extensions_must_be_non_empty_and_begin_with_a.Code(),
            diagnostic!.Code());
    }

    [Theory]
    [InlineData(".", "/home/project")]
    [InlineData("..", "/home")]
    [InlineData("./mapper", "/home/project/mapper")]
    [InlineData("../mapper", "/home/mapper")]
    [InlineData(".\\mapper", "/home/project/mapper")]
    [InlineData("..\\mapper", "/home/mapper")]
    [InlineData("/home/mapper", "/home/mapper")]
    [InlineData("C:\\mapper", "C:/mapper")]
    public void TestResolveContentMapperManifestPaths(string packageName, string expectedPackageDirectory)
    {
        var expected = (RootedDirectoryPath)expectedPackageDirectory;
        const string mapperPackageJson = "{\n\t\t\t\t\"name\": \"mapper\",\n\t\t\t\t\"typescript\": { \"contentMapper\": { \"exec\": [\"run\"] } }\n\t\t\t}";
        var files = new Dictionary<string, string>
        {
            ["/home/node_modules/unrelated/package.json"] = "{\n\t\t\t\t\t\"name\": \"unrelated\",\n\t\t\t\t\t\"typescript\": { \"contentMapper\": { \"exec\": [\"run\"] } }\n\t\t\t\t}",
            ["/home/package.json"] = "{\"name\": \"unrelated\"}",
        };
        files[expected.ResolveFile("package.json").AsString()] = mapperPackageJson;
        var containingFile = (RootedFilePath)"/home/project/tsconfig.json";
        if (packageName == "C:\\mapper")
        {
            files = new Dictionary<string, string>
            {
                ["C:/mapper/package.json"] = files["C:/mapper/package.json"],
            };
            containingFile = (RootedFilePath)"C:/project/tsconfig.json";
        }
        IFS fs = FromMap(files);
        foreach (bool allowed in (bool[])[false, true])
        {
            var host = new ContentMapperTestParseConfigHost(TsOptionsUtil.NewDefaultParseConfigHost(fs), allowed);
            (Manifest manifest, RootedDirectoryPath packageDirectory, Diagnostic? diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(host, containingFile, packageName);
            Assert.Equal(expected, host.PackageDirectory);
            if (allowed)
            {
                Assert.Null(diagnostic);
                Assert.Equal(expected, packageDirectory);
                Assert.Equal("mapper", manifest.Name);
                Assert.Equal(["run"], manifest.Exec!);
            }
            else
            {
                Assert.NotNull(diagnostic);
                Assert.Equal(Diagnostics.The_content_mapper_package_0_is_outside_the_open_workspace_and_will_not_be_loaded.Code(), diagnostic.Code());
            }
        }
    }

    [Theory]
    [InlineData("./does-not-exist")]
    [InlineData("../does-not-exist")]
    [InlineData("/does-not-exist")]
    [InlineData("C:\\does-not-exist")]
    [InlineData("../no-manifest")]
    [InlineData("../file")]
    public void TestResolveContentMapperManifestMissingPaths(string packageName)
    {
        IFS fs = FromMap(new()
        {
            ["/home/package.json"] = "{\"name\": \"unrelated\"}",
            ["/home/node_modules/unrelated/package.json"] = "{\"name\": \"unrelated\"}",
            ["/home/no-manifest/index.js"] = "",
            ["/home/file"] = "",
        });
        (_, _, Diagnostic? diagnostic) = TsOptionsUtil.ResolveContentMapperManifest(TsOptionsUtil.NewDefaultParseConfigHost(fs), (RootedFilePath)"/home/project/tsconfig.json", packageName);
        Assert.NotNull(diagnostic);
        Assert.Equal(Diagnostics.The_content_mapper_package_0_could_not_be_resolved.Code(), diagnostic.Code());
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/compiler/contentmapper_test.go (and test_helpers_test.go's testFileNames)
// Go's subtest tables are xunit theories; each theory row is one Go subtest.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Bundled;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.OutputPathing;
using TsSharp.SpanMapping;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Program = TsSharp.Compiling.Program;
using Project = TsSharp.ContentMapping.Project;

namespace TsSharp.Tests.Compiling;

/// <summary>Go: <c>fakeContentMapperHost</c>.</summary>
internal sealed class FakeContentMapperHost(Func<string, string, (Result result, Exception err)> transform) : Project
{
    public Exception Refresh() => null;

    public (string[] identities, Exception err) Identities() => (null, null);

    public (string identity, Exception err) Identity(Mapper mapper) => ("test", null);

    public (RootedFilePath[] files, Exception err) WatchedFiles() => (null, null);

    public OptionDiagnostic[] Diagnostics() => null;

    public Exception Close() => null;

    public (Result result, Exception err) Transform(Mapper mapper, Request request) => transform(request.FileName.AsString(), request.Content);
}

/// <summary>Go: <c>missingContentMappedCompilerHost</c> — embeds a CompilerHost and returns no content-mapped files.</summary>
internal sealed class MissingContentMappedCompilerHost(CompilerHost inner) : CompilerHost
{
    public IFS FS() => inner.FS();

    public RootedDirectoryPath DefaultLibraryPath() => inner.DefaultLibraryPath();

    public void Trace(Message msg, params object[] args) => inner.Trace(msg, args);

    public SourceFile GetSourceFile(SourceFileParseOptions options) => inner.GetSourceFile(options);

    public (SourceFiles files, Exception err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper) => (default, null);

    public Project ContentMapperProject() => inner.ContentMapperProject();

    public ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path) => inner.GetResolvedProjectReference(fileName, path);
}

public sealed class ContentMapperTests
{
    private static RootedFilePath F(string s) => TsPathUtil.RootedFilePathFromNormalized(s);

    private static RootedDirectoryPath D(string s) => TsPathUtil.RootedDirectoryPathFromNormalized(s);

    /// <summary>Go: <c>testFileNames</c>.</summary>
    private static RootedFilePath[] TestFileNames(params string[] fileNames) => CoreUtil.Map(fileNames, TsPathUtil.RootedFilePathFromNormalized);

    private static Mapper NewMapper(string package, string[] extensions, string[] include = null, Dictionary<string, string> outputExtensions = null, string name = "", string version = "") =>
        new()
        {
            Definition = new Definition { Package = package, Extensions = extensions, Include = include, OutputExtensions = outputExtensions },
            Manifest = new Manifest { Name = name, Version = version },
        };

    private static FakeContentMapperHost Returning(string text, string virtualExtension) =>
        new((fileName, content) => (new Result { Text = text, VirtualExtension = virtualExtension, Mappings = SpanMapUtil.New(null) }, null));

    private static FakeContentMapperHost Echo(string virtualExtension) =>
        new((fileName, content) => (new Result { Text = content, VirtualExtension = virtualExtension, Mappings = SpanMapUtil.New(null) }, null));

    private static Program NewProgram(ParsedCommandLine config, CompilerHost host, bool singleThreaded = true)
    {
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = config,
            Host = host,
            SingleThreaded = singleThreaded ? Tristate.TSTrue : Tristate.TSUnknown,
        });
        Assert.Null(err);
        return program;
    }

    /// <summary>Go: <c>newContentMapperProgram</c>.</summary>
    private static Program NewContentMapperProgram(Project contentMapperProject, Dictionary<string, string> files, string[] rootFiles) =>
        NewContentMapperProgramWithOptions(contentMapperProject, files, rootFiles, new CompilerOptions
        {
            SkipLibCheck = Tristate.TSTrue,
            Module = ModuleKind.ESNext,
            ModuleResolution = ModuleResolutionKind.Bundler,
        });

    /// <summary>Go: <c>newContentMapperProgramWithOptions</c>.</summary>
    private static Program NewContentMapperProgramWithOptions(Project contentMapperProject, Dictionary<string, string> files, string[] rootFiles, CompilerOptions options) =>
        NewContentMapperProgramWithOutputExtensions(contentMapperProject, files, rootFiles, options, null);

    /// <summary>Go: <c>newContentMapperProgramWithOutputExtensions</c>.</summary>
    private static Program NewContentMapperProgramWithOutputExtensions(Project contentMapperProject, Dictionary<string, string> files, string[] rootFiles, CompilerOptions options, Dictionary<string, string> outputExtensions)
    {
        IFS fs = VfsTestUtil.FromMap<object>(null, CaseSensitivity.CaseInsensitive);
        fs = BundledUtil.WrapFS(fs);
        foreach (var (name, content) in files)
        {
            _ = fs.WriteFile(F(name), content);
        }

        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(options, TestFileNames(rootFiles), null, D("/"), fs.CaseSensitivity());
        config.ParsedConfig.ContentMappers = [NewMapper("vue", [".vue"], outputExtensions: outputExtensions, name: "vue-mapper", version: "1.0.0")];
        // Load files on the calling thread for deterministic diagnostics ordering.
        return NewProgram(config, CompilerUtil.NewCompilerHost(fs, D(BundledUtil.LibPath), null, null, contentMapperProject));
    }

    public static TheoryData<string, string[], bool, bool, bool> SymlinkedPackageCases() => new()
    {
        { "logical include", ["node_modules/@scope/lib"], false, false, false },
        { "unchanged association", null, false, false, false },
        { "realpath mapper", ["packages/lib"], true, false, false },
        { "sole realpath mapper", ["packages/lib"], true, false, true },
        { "logical then real include", ["node_modules/@scope/lib", "packages/lib"], true, false, false },
        { "real then logical include", ["packages/lib", "node_modules/@scope/lib"], true, false, false },
        { "preserved logical include", ["node_modules/@scope/lib"], true, true, false },
        { "sole preserved logical include", ["node_modules/@scope/lib"], true, true, true },
        { "preserved real include", ["packages/lib"], false, true, false },
    };

    [Theory]
    [MemberData(nameof(SymlinkedPackageCases))]
    public void TestContentMapperSymlinkedPackage(string name, string[] include, bool wantFiltered, bool preserveSymlinks, bool noFallback)
    {
        _ = name;
        // A root and both package and relative imports must share the same loaded path.
        RootedFilePath dataPath = F("/project/packages/lib/data.vue");
        string directImport = "./packages/lib/data.vue";
        if (preserveSymlinks)
        {
            dataPath = F("/project/node_modules/@scope/lib/data.vue");
            directImport = "./node_modules/@scope/lib/data.vue";
        }
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/project/main.ts"] = "import { value } from \"@scope/lib/data.vue\"; import { value as direct } from \"" + directImport + "\"; export { value, direct };",
            ["/project/node_modules/@scope/lib"] = MapFS.Symlink("/project/packages/lib"),
            ["/project/packages/lib/package.json"] = """{"name": "@scope/lib", "version": "1.0.0"}""",
            ["/project/packages/lib/data.vue"] = "<template />",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, Module = ModuleKind.Preserve, ModuleResolution = ModuleResolutionKind.Bundler,
            PreserveSymlinks = CoreUtil.BoolToTristate(preserveSymlinks),
        }, [F("/project/main.ts"), dataPath], null, D("/project"), fs.CaseSensitivity());
        Mapper fallback = NewMapper("fallback", [".vue"], name: "fallback");
        var mappers = new List<Mapper>();
        if (!noFallback)
        {
            mappers.Add(fallback);
        }
        Mapper expectedMapper = fallback;
        if (include != null)
        {
            Mapper filtered = NewMapper("filtered", [".vue"], include, name: "filtered");
            mappers.Add(filtered);
            if (wantFiltered)
            {
                expectedMapper = filtered;
            }
        }
        config.ParsedConfig.ContentMappers = mappers.Count == 0 ? null : mappers.ToArray();
        Program program = NewProgram(config, CompilerUtil.NewCompilerHost(fs, D("/"), null, null, Returning("export const value = 1;", ".ts")));
        Assert.Equal(2, program.SourceFiles().Length);
        Assert.Empty(program.DuplicateSourceFiles() ?? []);
        SourceFile file = program.GetSourceFile(dataPath);
        Assert.NotNull(file);
        Assert.Equal("export const value = 1;", file.Text());
        Assert.Same(expectedMapper, program.GetContentMapper(file));
        Assert.Equal(".vue", program.ContentMapperExtensionForFileName(file.FileName()));
        Assert.Empty(program.GetSemanticDiagnostics(Context.Background, program.GetSourceFile(F("/project/main.ts"))));
    }

    [Fact]
    public void TestContentMapperSymlinkedPackageDeclarationFallback()
    {
        // The include matches only the symlink path, but the package import loads the realpath,
        // so resolution must fall back to the declaration file.
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/project/main.ts"] = """import { value } from "@scope/lib/data.vue"; export const n: number = value;""",
            ["/project/node_modules/@scope/lib"] = MapFS.Symlink("/project/packages/lib"),
            ["/project/packages/lib/package.json"] = """{"name": "@scope/lib", "version": "1.0.0"}""",
            ["/project/packages/lib/data.vue"] = "<template />",
            ["/project/packages/lib/data.d.vue.ts"] = "export declare const value: number;",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, Module = ModuleKind.Preserve, ModuleResolution = ModuleResolutionKind.Bundler,
            AllowArbitraryExtensions = Tristate.TSTrue,
        }, [F("/project/main.ts")], null, D("/project"), fs.CaseSensitivity());
        config.ParsedConfig.ContentMappers = [NewMapper("filtered", [".vue"], ["node_modules/@scope/lib"], name: "filtered")];
        Program program = NewProgram(config, CompilerUtil.NewCompilerHost(fs, D("/"), null, null,
            new FakeContentMapperHost((fileName, content) => (default, new Exception("unexpected transform of " + fileName)))));
        Assert.NotNull(program.GetSourceFile(F("/project/packages/lib/data.d.vue.ts")));
        Assert.Null(program.GetSourceFile(F("/project/packages/lib/data.vue")));
        Assert.Empty(program.GetProgramDiagnostics());
        Assert.Empty(program.GetSemanticDiagnostics(Context.Background, program.GetSourceFile(F("/project/main.ts"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestContentMapperRelativeSymlinkedDirectory(bool filtered)
    {
        // Root discovery and the relative import must both retain src/linked rather than its realpath.
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/project/tsconfig.json"] = """
                {
                					"compilerOptions": {"noLib": true, "module": "preserve", "moduleResolution": "bundler"},
                					"include": ["src"],
                					"contentMappers": [{"package": "mapper", "extensions": [".vue"]
                """ + (filtered ? """, "include": ["src"]""" : "") + """
                }]
                				}
                """,
            ["/project/node_modules/mapper/package.json"] = """
                {
                					"name": "mapper", "typescript": {"contentMapper": {"exec": ["run"]}}
                				}
                """,
            ["/project/src/main.ts"] = """import { value } from "./linked/data.vue"; export { value };""",
            ["/project/src/linked"] = MapFS.Symlink("/project/shared"),
            ["/project/shared/data.vue"] = "<template />",
        }, CaseSensitivity.CaseSensitive);
        var (config, errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(
            F("/project/tsconfig.json"), new CompilerOptions { RunExternalCode = Tristate.TSTrue }, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), null);
        Assert.Empty(errors ?? []);
        Assert.Empty(config.Errors);
        Assert.Contains(F("/project/src/linked/data.vue"), config.FileNames());
        Program program = NewProgram(config, CompilerUtil.NewCompilerHost(fs, D("/"), null, null, Returning("export const value = 1;", ".ts")));
        Assert.Equal(2, program.SourceFiles().Length);
        Assert.Empty(program.DuplicateSourceFiles() ?? []);
        Assert.Null(program.GetSourceFile(F("/project/shared/data.vue")));
        SourceFile file = program.GetSourceFile(F("/project/src/linked/data.vue"));
        Assert.NotNull(file);
        Assert.Equal("export const value = 1;", file.Text());
        Assert.Same(config.ContentMappers()[0], program.GetContentMapper(file));
        Assert.Empty(program.GetSemanticDiagnostics(Context.Background, program.GetSourceFile(F("/project/src/main.ts"))));
    }

    public static TheoryData<string, string[], string, bool, bool, int> DynamicRewriteCases() => new()
    {
        { "filtered", ["**/*.toml"], ".js", false, true, 2 },
        { "empty include", [], ".js", false, true, 2 },
        { "disabled", ["**/*.toml"], ".js", true, true, 0 },
        { "identity", ["**/*.toml"], ".toml", false, true, 0 },
        { "unmapped", ["**/*.toml"], "", false, true, 0 },
        { "unfiltered", null, ".js", false, true, 0 },
        { "rewriting off", ["**/*.toml"], ".js", false, false, 0 },
    };

    [Theory]
    [MemberData(nameof(DynamicRewriteCases))]
    public void TestContentMapperDynamicRewriteValidation(string name, string[] include, string output, bool disabled, bool rewrite, int wantErrors)
    {
        _ = name;
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/main.ts"] = "declare const path: string; export const load = import(path);",
            ["/project/require.js"] = "/** @param {string} path */ export function load(path) { return require(path); }",
            ["/project/globals.d.ts"] = "interface Promise<T> {} declare const Promise: any; declare function require(path: string): unknown;",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, AllowJs = Tristate.TSTrue, CheckJs = Tristate.TSTrue,
            Module = ModuleKind.Preserve, Target = ScriptTarget.ESNext, OutDir = D("/dist"),
            RewriteRelativeImportExtensions = CoreUtil.BoolToTristate(rewrite),
            DisableDynamicImportExtensionRewriting = CoreUtil.BoolToTristate(disabled),
        }, [F("/project/main.ts"), F("/project/require.js"), F("/project/globals.d.ts")], null, D("/project"), fs.CaseSensitivity());
        Mapper mapper = NewMapper("mapper", [".toml"], include, name: "mapper");
        if (output != "")
        {
            mapper.Definition.OutputExtensions = new Dictionary<string, string> { [".toml"] = output };
        }
        config.ParsedConfig.ContentMappers = [mapper];
        Program program = NewProgram(config, CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null));
        var diags = new List<Diagnostic>();
        foreach (string fileName in new[] { "/project/main.ts", "/project/require.js" })
        {
            diags.AddRange(program.GetSemanticDiagnostics(Context.Background, program.GetSourceFile(F(fileName))));
        }
        Assert.Equal(wantErrors, diags.Count);
        foreach (Diagnostic diag in diags)
        {
            Assert.Equal(Diagnostics.Non_literal_import_paths_cannot_be_rewritten_when_a_content_mapper_uses_both_include_and_an_outputExtensions_mapping_Set_disableDynamicImportExtensionRewriting_to_disable_rewriting_of_non_literal_import_paths.Code(), diag.Code());
        }
    }

    public static TheoryData<ModuleKind, bool> RuntimeRewriteCases()
    {
        var data = new TheoryData<ModuleKind, bool>();
        foreach (ModuleKind moduleKind in new[] { ModuleKind.Preserve, ModuleKind.ESNext, ModuleKind.CommonJS })
        {
            data.Add(moduleKind, false);
            data.Add(moduleKind, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(RuntimeRewriteCases))]
    public void TestContentMapperRuntimeRewrites(ModuleKind moduleKind, bool fallback)
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/main.ts"] = """

                						export { value } from "./claimed.toml";
                						export { other } from "./unclaimed.toml";
                						export const load = (path: string) => import(path);
                						export const loadClaimed = () => import("./claimed.toml");

                """,
            ["/project/claimed.toml"] = "export const value = 1;",
            ["/project/unclaimed.toml"] = "export const other = 2;",
            ["/project/unclaimed.d.toml.ts"] = "export declare const other: 2;",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, Declaration = Tristate.TSTrue, RewriteRelativeImportExtensions = Tristate.TSTrue,
            Module = moduleKind, ModuleResolution = ModuleResolutionKind.Bundler, OutDir = D("/dist"),
            AllowArbitraryExtensions = Tristate.TSTrue,
        }, [F("/project/main.ts")], null, D("/project"), fs.CaseSensitivity());
        var mappers = new List<Mapper> { NewMapper("filtered", [".toml"], ["claimed.toml"], new() { [".toml"] = ".js" }, "filtered") };
        if (fallback)
        {
            mappers.Add(NewMapper("fallback", [".toml"], outputExtensions: new() { [".toml"] = ".js" }, name: "fallback"));
        }
        config.ParsedConfig.ContentMappers = mappers.ToArray();
        Program program = NewProgram(config, CompilerUtil.NewCompilerHost(fs, D("/"), null, null, Echo(".ts")));
        program.Emit(Context.Background, new EmitOptions());
        var (js, ok) = fs.ReadFile(F("/dist/main.js"));
        Assert.True(ok);
        Assert.Contains("\"./claimed.js\"", js, StringComparison.Ordinal);
        Assert.Contains(fallback ? "\"./unclaimed.js\"" : "\"./unclaimed.toml\"", js, StringComparison.Ordinal);
        Assert.Contains("__rewriteRelativeImportExtension(path", js, StringComparison.Ordinal);
        Assert.Equal(fallback, js.Contains("\".toml\"", StringComparison.Ordinal));
        var (dts, dtsOk) = fs.ReadFile(F("/dist/main.d.ts"));
        Assert.True(dtsOk);
        Assert.Contains("\"./claimed.js\"", dts, StringComparison.Ordinal);
        Assert.True(fs.FileExists(F("/dist/claimed.d.ts")));
    }

    [Fact]
    public void TestContentMapperOverlappingExtensionDeclarationRoundTrip()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/special/widget.part.toml"] = "export const special = 1;",
            ["/project/other/widget.part.toml"] = "export const other = 2;",
        }, CaseSensitivity.CaseSensitive);
        Mapper[] mappers =
        [
            NewMapper("compound", [".part.toml"], ["special"], name: "compound"),
            NewMapper("fallback", [".toml"], name: "fallback"),
        ];
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, Declaration = Tristate.TSTrue, EmitDeclarationOnly = Tristate.TSTrue,
            Module = ModuleKind.Preserve, ModuleResolution = ModuleResolutionKind.Bundler,
            RootDir = D("/project"), OutDir = D("/dist"),
        }, [F("/project/special/widget.part.toml"), F("/project/other/widget.part.toml")], null, D("/project"), fs.CaseSensitivity());
        config.ParsedConfig.ContentMappers = mappers;
        CompilerHost host = CompilerUtil.NewCompilerHost(fs, D("/"), null, null, Echo(".ts"));
        Program program = NewProgram(config, host);
        program.Emit(Context.Background, new EmitOptions());
        Assert.True(fs.FileExists(F("/dist/special/widget.d.part.toml.ts")));
        Assert.True(fs.FileExists(F("/dist/other/widget.part.d.toml.ts")));

        Assert.Null(fs.WriteFile(F("/dist/main.ts"), """

            		import { special } from "./special/widget.part.toml";
            		import { other } from "./other/widget.part.toml";
            		export const values = { special, other };

            """));
        ParsedCommandLine consumerConfig = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, AllowArbitraryExtensions = Tristate.TSTrue,
            Module = ModuleKind.Preserve, ModuleResolution = ModuleResolutionKind.Bundler,
        }, [F("/dist/main.ts")], null, D("/dist"), fs.CaseSensitivity());
        consumerConfig.ParsedConfig.ContentMappers = mappers;
        Program consumer = NewProgram(consumerConfig, host);
        SourceFile main = consumer.GetSourceFile(F("/dist/main.ts"));
        string[] paths = ["/dist/special/widget.d.part.toml.ts", "/dist/other/widget.part.d.toml.ts"];
        for (int i = 0; i < paths.Length; i++)
        {
            var resolved = consumer.GetResolvedModuleFromModuleSpecifier(main, main.Imports()[i]);
            Assert.NotNull(resolved);
            Assert.Equal(F(paths[i]), resolved.ResolvedFileName);
        }
        Assert.Empty(consumer.GetSemanticDiagnostics(Context.Background, main));
    }

    public static TheoryData<string, string, string[], string[], string[], bool> ExcludedResolutionCases() => new()
    {
        { "excluded file allows declaration fallback", "/project/src/blob.d.vue.ts", ["elsewhere"], null, null, false },
        { "empty include", "/project/src/blob.d.vue.ts", [], null, null, false },
        { "excluded suffix allows included file", "/project/src/blob.vue", ["**/blob.vue"], null, [".native", ""], true },
        { "excluded root allows included root", "/project/generated/blob.vue", ["generated"], ["/project/src", "/project/generated"], null, true },
    };

    [Theory]
    [MemberData(nameof(ExcludedResolutionCases))]
    public void TestContentMapperExcludedResolution(string name, string target, string[] include, string[] rootDirs, string[] suffixes, bool mapped)
    {
        _ = name;
        var files = new Dictionary<string, string>
        {
            ["/project/src/main.ts"] = """import "./blob.vue";""",
            ["/project/src/blob.vue"] = "<template />",
            ["/project/src/blob.native.vue"] = "<template />",
            ["/project/src/blob.d.vue.ts"] = "export {};",
            ["/project/generated/blob.vue"] = "<template />",
        };
        if (rootDirs != null)
        {
            files.Remove("/project/src/blob.d.vue.ts");
        }
        IFS fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, Module = ModuleKind.Preserve, ModuleResolution = ModuleResolutionKind.Bundler,
            RootDirs = rootDirs == null ? null : CoreUtil.Map(rootDirs, D), ModuleSuffixes = suffixes, OutDir = D("/dist"), AllowArbitraryExtensions = Tristate.TSTrue,
        }, [F("/project/src/main.ts")], null, D("/project"), fs.CaseSensitivity());
        config.ParsedConfig.ContentMappers = [NewMapper("mapper", [".vue"], include)];
        var transformErrors = new List<string>();
        Program program = NewProgram(config, CompilerUtil.NewCompilerHost(fs, D("/"), null, null, new FakeContentMapperHost((fileName, content) =>
        {
            if (!mapped || fileName != target)
            {
                transformErrors.Add(fileName);
            }
            return (new Result { Text = "export {};", VirtualExtension = ".ts", Mappings = SpanMapUtil.New(null) }, null);
        })));
        SourceFile main = program.GetSourceFile(F("/project/src/main.ts"));
        var resolved = program.GetResolvedModuleFromModuleSpecifier(main, main.Imports()[0]);
        Assert.NotNull(resolved);
        Assert.Equal(TsPathUtil.RootedFilePathFromAbsolute(target), resolved.ResolvedFileName);
        Assert.Equal(mapped, resolved.ResolvedUsingExtraExtensions);
        Assert.Empty(program.GetIncludeProcessorDiagnostics(main) ?? []);
        Assert.NotNull(program.GetSourceFile(resolved.ResolvedFileName));
        Assert.Empty(program.GetSyntacticDiagnostics(Context.Background, null));
        program.Emit(Context.Background, new EmitOptions());
        Assert.False(fs.FileExists(F("/dist/blob.js")));
        Assert.Empty(transformErrors);
    }

    private sealed record LiteralRewriteCase(string Name, string Target, string Output, string[] Include, string[] RootDirs, string[] ModuleSuffixes, bool Conflict, bool Rewrite);

    private static readonly LiteralRewriteCase[] s_literalRewriteTests =
    [
        new("rootDirs/conflict", "/project/generated/blob.toml", ".js", ["generated"], ["/project/src", "/project/generated"], null, true, false),
        new("both/conflict", "/project/generated/blob.native.toml", ".js", ["generated"], ["/project/src", "/project/generated"], [".native", ""], true, false),
        new("rootDirs/matching", "/project/generated/blob.toml", ".js", ["src", "generated"], ["/project/src", "/project/generated"], null, false, true),
        new("rootDirs/identity", "/project/generated/blob.toml", ".toml", ["generated"], ["/project/src", "/project/generated"], null, false, false),
        new("moduleSuffixes/conflict", "/project/src/blob.native.toml", ".js", ["**/*.native.toml"], null, [".native", ""], true, false),
        new("moduleSuffixes/matching", "/project/src/blob.native.toml", ".js", ["**/*.toml"], null, [".native", ""], false, true),
        new("moduleSuffixes/identity", "/project/src/blob.native.toml", ".toml", ["**/*.native.toml"], null, [".native", ""], false, false),
    ];

    public static TheoryData<string, ModuleKind, bool> LiteralRewriteCases()
    {
        var data = new TheoryData<string, ModuleKind, bool>();
        foreach (LiteralRewriteCase test in s_literalRewriteTests)
        {
            foreach (ModuleKind moduleKind in new[] { ModuleKind.Preserve, ModuleKind.ESNext, ModuleKind.CommonJS })
            {
                data.Add(test.Name, moduleKind, false);
                data.Add(test.Name, moduleKind, true);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(LiteralRewriteCases))]
    public void TestContentMapperLiteralRewriteValidation(string name, ModuleKind moduleKind, bool declarationOn)
    {
        LiteralRewriteCase test = Array.Find(s_literalRewriteTests, t => t.Name == name);
        Tristate declaration = CoreUtil.BoolToTristate(declarationOn);
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/src/main.ts"] = """

                						import { make } from "./blob.toml";
                						import type { TypeOnly } from "./blob.toml";
                						export { value } from "./blob.toml";
                						export type { TypeOnly as ExportedType } from "./blob.toml";
                						export const box = make();
                						export type BoxType = import("./blob.toml").Box;
                						export type DirectType = TypeOnly;

                """,
            [test.Target] = "export const value = 1; export class Box {} export interface TypeOnly {} export function make() { return new Box(); }",
        }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue, Declaration = declaration, RewriteRelativeImportExtensions = Tristate.TSTrue,
            Module = moduleKind, ModuleResolution = ModuleResolutionKind.Bundler, OutDir = D("/dist"), RootDir = D("/project"),
            RootDirs = test.RootDirs == null ? null : CoreUtil.Map(test.RootDirs, D), ModuleSuffixes = test.ModuleSuffixes,
        }, [F("/project/src/main.ts")], null, D("/project"), fs.CaseSensitivity());
        config.ParsedConfig.ContentMappers = [NewMapper("mapper", [".toml"], test.Include, new() { [".toml"] = test.Output }, "mapper")];
        Program program = NewProgram(config, CompilerUtil.NewCompilerHost(fs, D("/"), null, null, Echo(".ts")));
        Diagnostic[] diags = program.GetSemanticDiagnostics(Context.Background, program.GetSourceFile(F("/project/src/main.ts")));
        if (test.Conflict)
        {
            int expected = 4;
            if (declaration.IsTrue())
            {
                expected++;
            }
            Assert.Equal(expected, diags.Length);
            Message message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_not_to_match_the_content_mapper_s_include_but_does_after_resolution_with_moduleSuffixes;
            if ((test.RootDirs?.Length ?? 0) > 0)
            {
                message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_not_to_match_the_content_mapper_s_include_but_does_after_resolution_with_rootDirs;
                if ((test.ModuleSuffixes?.Length ?? 0) > 0)
                {
                    message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_not_to_match_the_content_mapper_s_include_but_does_after_resolution_with_rootDirs_and_moduleSuffixes;
                }
            }
            foreach (Diagnostic diag in diags)
            {
                Assert.Equal(message.Code(), diag.Code());
                Assert.Empty(diag.MessageArgs() ?? []);
            }
        }
        else
        {
            Assert.Empty(diags);
        }
        program.Emit(Context.Background, new EmitOptions());
        string specifier = test.Rewrite ? "\"./blob.js\"" : "\"./blob.toml\"";
        var outputs = new List<string> { "/dist/src/main.js" };
        if (declaration.IsTrue())
        {
            outputs.Add("/dist/src/main.d.ts");
        }
        foreach (string output in outputs)
        {
            var (text, ok) = fs.ReadFile(F(output));
            Assert.True(ok);
            Assert.True(text.Contains(specifier, StringComparison.Ordinal), text);
        }
    }

    [Fact]
    public void TestContentMapperVirtualExtensionSetsImpliedNodeFormat()
    {
        Program program = NewContentMapperProgramWithOutputExtensions(
            Returning("export {};", ".mts"),
            new() { ["/src/Component.vue"] = "<template />" },
            ["/src/Component.vue"],
            new CompilerOptions
            {
                SkipLibCheck = Tristate.TSTrue,
                Module = ModuleKind.NodeNext,
                ModuleResolution = ModuleResolutionKind.NodeNext,
            },
            new() { [".vue"] = ".mjs" });

        SourceFile file = program.GetSourceFile(F("/src/Component.vue"));
        Assert.NotNull(file);
        Assert.Equal(ModuleKind.ESNext, program.GetSourceFileMetaData(file.PathKey()).ImpliedNodeFormat);
    }

    public static TheoryData<string> VirtualExtensionFormatCases() => ["cts", "mts"];

    [Theory]
    [MemberData(nameof(VirtualExtensionFormatCases))]
    public void TestContentMapperVirtualExtensionDeterminesModuleFormat(string name)
    {
        (string virtualExtension, string text, ModuleKind module, ModuleResolutionKind moduleResolution, ModuleKind expectedFormat, int expectedDiagnostic) = name == "cts"
            ? (".cts", """import type { Foo } from "./dep"; declare const styles: { foo: string }; export = styles;""", ModuleKind.ESNext, ModuleResolutionKind.Node10, ModuleKind.CommonJS,
                Diagnostics.Export_assignment_cannot_be_used_when_targeting_ECMAScript_modules_Consider_using_export_default_or_another_module_format_instead.Code())
            : (".mts", """import type { Foo } from "./dep"; export const value = 1;""", ModuleKind.CommonJS, ModuleResolutionKind.Node10, ModuleKind.ESNext,
                Diagnostics.A_top_level_export_modifier_cannot_be_used_on_value_declarations_in_a_CommonJS_module_when_verbatimModuleSyntax_is_enabled.Code());
        string physicalFileName = "/src/physical" + virtualExtension;
        Program program = NewContentMapperProgramWithOutputExtensions(
            Echo(virtualExtension),
            new()
            {
                ["/src/Component.vue"] = text,
                [physicalFileName] = text,
                ["/src/dep.ts"] = "export type Foo = {};",
            },
            ["/src/Component.vue", physicalFileName],
            new CompilerOptions
            {
                SkipLibCheck = Tristate.TSTrue,
                Module = module,
                ModuleResolution = moduleResolution,
                ResolvePackageJsonExports = Tristate.TSTrue,
                VerbatimModuleSyntax = Tristate.TSTrue,
            },
            new() { [".vue"] = virtualExtension });

        SourceFile mappedFile = program.GetSourceFile(F("/src/Component.vue"));
        Assert.NotNull(mappedFile);
        Assert.Equal(F("/src/Component.vue" + virtualExtension), mappedFile.VirtualFileName());
        Assert.Equal(expectedFormat, program.GetImpliedNodeFormatForEmit(mappedFile));
        Assert.Equal(expectedFormat, program.GetEmitModuleFormatOfFile(mappedFile));
        Assert.Equal(expectedFormat, program.GetDefaultResolutionModeForFile(mappedFile));

        Node[] imports = mappedFile.Imports();
        Assert.Single(imports);
        Assert.Equal(expectedFormat, program.GetModeForUsageLocation(mappedFile, imports[0]));
        Assert.Equal(expectedFormat, program.GetEmitSyntaxForUsageLocation(mappedFile, imports[0]));

        int[] mappedDiagnosticCodes = CoreUtil.Map(program.GetSemanticDiagnostics(Context.Background, mappedFile), static d => d.Code()) ?? [];
        Assert.DoesNotContain(expectedDiagnostic, mappedDiagnosticCodes);

        SourceFile physicalFile = program.GetSourceFile(F(physicalFileName));
        Assert.NotNull(physicalFile);
        int[] physicalDiagnosticCodes = CoreUtil.Map(program.GetSemanticDiagnostics(Context.Background, physicalFile), static d => d.Code()) ?? [];
        Assert.DoesNotContain(expectedDiagnostic, physicalDiagnosticCodes);
    }

    private static readonly (string outputExtension, string declarationName, bool differentPackageScope)[] s_declarationModuleFormatTests =
    [
        (".cjs", "Component.d.cts", false),
        (".cts", "Component.d.cts", false),
        (".mjs", "Component.d.mts", false),
        (".mts", "Component.d.mts", false),
        (".custom.mjs", "Component.custom.d.mts", false),
        (".custom.cts", "Component.custom.d.cts", false),
        (".js", "Component.d.ts", false),
        ("", "Component.d.vue.ts", false),
        (".js", "Component.d.ts", true),
        ("", "Component.d.vue.ts", true),
    ];

    public static TheoryData<int, string, string> DeclarationModuleFormatCases()
    {
        var data = new TheoryData<int, string, string>();
        for (int i = 0; i < s_declarationModuleFormatTests.Length; i++)
        {
            foreach (string packageType in new[] { "module", "commonjs" })
            {
                foreach (string virtualExtension in new[] { ".cts", ".cjs", ".mts", ".mjs", ".ts", ".tsx", ".js", ".jsx" })
                {
                    data.Add(i, packageType, virtualExtension);
                }
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(DeclarationModuleFormatCases))]
    public void TestContentMapperDeclarationModuleFormat(int testIndex, string packageType, string virtualExtension)
    {
        var test = s_declarationModuleFormatTests[testIndex];
        string outputPackageType = packageType;
        if (test.differentPackageScope)
        {
            outputPackageType = packageType == "module" ? "commonjs" : "module";
        }
        var outputExtensions = new Dictionary<string, string>();
        if (test.outputExtension != "")
        {
            outputExtensions[".vue"] = test.outputExtension;
        }
        Program program = NewContentMapperProgramWithOutputExtensions(Returning("export const value = 1;", virtualExtension), new()
        {
            ["/src/package.json"] = "{\"type\":\"" + packageType + "\"}",
            ["/dist/package.json"] = "{\"type\":\"" + outputPackageType + "\"}",
            ["/src/Component.vue"] = "<template />",
        }, ["/src/Component.vue"], new CompilerOptions
        {
            SkipLibCheck = Tristate.TSTrue,
            Module = ModuleKind.NodeNext,
            ModuleResolution = ModuleResolutionKind.NodeNext,
            Declaration = Tristate.TSTrue,
            OutDir = D("/dist"),
            RewriteRelativeImportExtensions = Tristate.TSTrue,
        }, outputExtensions);
        SourceFile file = program.GetSourceFile(F("/src/Component.vue"));
        Assert.NotNull(file);
        RootedFilePath declarationPath = F("/dist/" + test.declarationName);
        ModuleKind expectedMode = AstUtil.GetImpliedNodeFormatForFile(declarationPath, outputPackageType);
        ModuleKind virtualMode = AstUtil.GetImpliedNodeFormatForFile(F("/src/Component.vue" + virtualExtension), packageType);
        Diagnostic[] fileDiagnostics = program.GetSyntacticDiagnostics(Context.Background, file);
        if (virtualMode != expectedMode)
        {
            Assert.Single(fileDiagnostics);
            Assert.Equal(Diagnostics.The_content_mapper_0_returned_virtual_extension_1_whose_module_format_does_not_match_declaration_output_2.Code(), fileDiagnostics[0].Code());
            Assert.Equal("export const value = 1;", file.Text());
        }
        else
        {
            Assert.Empty(fileDiagnostics);
            Assert.Equal(expectedMode, program.GetSourceFileMetaData(file.PathKey()).ImpliedNodeFormat);
            var paths = OutputPathsUtil.GetOutputPathsFor(file, program.Options(), program, new ForceEmitPaths { Dts = true });
            Assert.Equal(declarationPath, paths.DeclarationFilePath());
            Assert.Equal(declarationPath, OutputPathsUtil.GetOutputDeclarationFileNameWorker(file.FileName(), program.Options(), program));
        }
    }

    [Theory]
    [InlineData("module")]
    [InlineData("commonjs")]
    public void TestContentMapperDeclarationModuleFormatSkipsJSON(string packageType)
    {
        Program program = NewContentMapperProgramWithOptions(Returning("""{"value":1}""", ".json"), new()
        {
            ["/src/package.json"] = "{\"type\":\"" + packageType + "\"}",
            ["/src/Component.vue"] = "<template />",
        }, ["/src/Component.vue"], new CompilerOptions
        {
            Module = ModuleKind.NodeNext,
            ModuleResolution = ModuleResolutionKind.NodeNext,
            ResolveJsonModule = Tristate.TSTrue,
            Declaration = Tristate.TSTrue,
            OutDir = D("/dist"),
        });
        SourceFile file = program.GetSourceFile(F("/src/Component.vue"));
        Assert.NotNull(file);
        Assert.True(AstUtil.IsJsonSourceFile(file));
        Assert.Empty(program.GetSyntacticDiagnostics(Context.Background, file));
        var paths = OutputPathsUtil.GetOutputPathsFor(file, program.Options(), program, new ForceEmitPaths());
        Assert.Equal((RootedFilePath)"", paths.DeclarationFilePath());
    }

    public static TheoryData<ModuleResolutionKind, string> WithoutNodeResolutionCases()
    {
        var data = new TheoryData<ModuleResolutionKind, string>();
        foreach (ModuleResolutionKind moduleResolution in new[] { ModuleResolutionKind.Bundler, ModuleResolutionKind.Node10 })
        {
            foreach (string virtualExtension in new[] { ".ts", ".mts", ".cts" })
            {
                data.Add(moduleResolution, virtualExtension);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(WithoutNodeResolutionCases))]
    public void TestContentMapperDeclarationModuleFormatWithoutNodeResolution(ModuleResolutionKind moduleResolution, string virtualExtension)
    {
        Program program = NewContentMapperProgramWithOptions(Returning("export const value = 1;", virtualExtension), new()
        {
            ["/src/package.json"] = """{"type":"module"}""",
            ["/dist/package.json"] = """{"type":"module"}""",
            ["/src/Component.vue"] = "<template />",
        }, ["/src/Component.vue"], new CompilerOptions
        {
            Module = ModuleKind.ESNext,
            ModuleResolution = moduleResolution,
            OutDir = D("/dist"),
        });
        SourceFile file = program.GetSourceFile(F("/src/Component.vue"));
        Assert.NotNull(file);
        Diagnostic[] fileDiagnostics = program.GetSyntacticDiagnostics(Context.Background, file);
        if (virtualExtension == ".cts")
        {
            Assert.Single(fileDiagnostics);
            Assert.Equal(Diagnostics.The_content_mapper_0_returned_virtual_extension_1_whose_module_format_does_not_match_declaration_output_2.Code(), fileDiagnostics[0].Code());
        }
        else
        {
            Assert.Empty(fileDiagnostics);
            Assert.Equal("export const value = 1;", file.Text());
        }
    }

    [Fact]
    public void TestContentMapperMissingSourceFile()
    {
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object> { ["/src/Component.vue"] = "export {};" }, CaseSensitivity.CaseSensitive);
        ParsedCommandLine config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions { NoLib = Tristate.TSTrue }, TestFileNames("/src/Component.vue"), null, D("/"), fs.CaseSensitivity());
        config.ParsedConfig.ContentMappers = [NewMapper("vue", [".vue"], name: "vue-mapper", version: "1.0.0")];
        Program program = NewProgram(config, new MissingContentMappedCompilerHost(CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null)), singleThreaded: false);
        Assert.Null(program.GetSourceFile(F("/src/Component.vue")));
    }

    public static TheoryData<string, string> EmitRootCases()
    {
        var data = new TheoryData<string, string>();
        foreach (string virtualExtension in new[] { ".ts", ".mts" })
        {
            foreach (string outputPackageType in new[] { "module", "commonjs" })
            {
                data.Add(virtualExtension, outputPackageType);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(EmitRootCases))]
    public void TestContentMapperDeclarationModuleFormatUsesEmitRoot(string virtualExtension, string outputPackageType)
    {
        Program program = NewContentMapperProgramWithOptions(Returning("export const value = 1;", virtualExtension), new()
        {
            ["/src/main.ts"] = """import "../shared/Component.vue";""",
            ["/shared/Component.vue"] = "<template />",
            ["/shared/package.json"] = """{"type":"commonjs"}""",
            ["/dist/shared/package.json"] = "{\"type\":\"" + outputPackageType + "\"}",
        }, ["/src/main.ts"], new CompilerOptions
        {
            SkipLibCheck = Tristate.TSTrue,
            Module = ModuleKind.NodeNext,
            ModuleResolution = ModuleResolutionKind.NodeNext,
            Declaration = Tristate.TSTrue,
            OutDir = D("/dist"),
        });
        SourceFile file = program.GetSourceFile(F("/shared/Component.vue"));
        Assert.NotNull(file);
        var paths = OutputPathsUtil.GetOutputPathsFor(file, program.Options(), program, new ForceEmitPaths { Dts = true });
        Assert.Equal(F("/dist/shared/Component.d.vue.ts"), paths.DeclarationFilePath());
        Diagnostic[] fileDiagnostics = program.GetSyntacticDiagnostics(Context.Background, file);
        bool expectMismatch = (virtualExtension == ".mts") != (outputPackageType == "module");
        Assert.Equal(expectMismatch ? 1 : 0, fileDiagnostics.Length);
        if (expectMismatch)
        {
            Assert.Equal(Diagnostics.The_content_mapper_0_returned_virtual_extension_1_whose_module_format_does_not_match_declaration_output_2.Code(), fileDiagnostics[0].Code());
        }
    }

    [Theory]
    [InlineData(MappedDiagnosticDirectivePolicy.Ignore)]
    [InlineData(MappedDiagnosticDirectivePolicy.Expect)]
    public void TestContentMapperDirectivesPreserveIncrementalGlobals(MappedDiagnosticDirectivePolicy policy)
    {
        const string text = "export function values() { function* generator() { yield 1; } }";
        Program program = NewContentMapperProgramWithOptions(new FakeContentMapperHost((fileName, content) =>
            // The virtual source is unchanged; the directive covers the entire file, including offset zero.
            (new Result
            {
                Text = content,
                VirtualExtension = ".ts",
                Mappings = SpanMapUtil.New([new Segment
                {
                    OriginalEnd = content.Length,
                    VirtualEnd = content.Length,
                    Kind = TsSharp.SpanMapping.Kind.Verbatim,
                    Features = Feature.All,
                }]),
                DiagnosticDirectives = [new TsSharp.Ast.MappedDiagnosticDirective
                {
                    VirtualRange = TextRange.NewTextRange(0, content.Length),
                    OriginalRange = TextRange.NewTextRange(0, content.Length),
                    Policy = policy,
                    Source = "vue",
                    UnusedCode = 2578,
                    UnusedMessageText = "Unused mapped expect directive.",
                }],
            }, null)), new() { ["/src/Component.vue"] = text }, ["/src/Component.vue"], new CompilerOptions
        {
            Lib = ["lib.es5.d.ts"],
            SkipLibCheck = Tristate.TSTrue,
            Module = ModuleKind.ESNext,
            ModuleResolution = ModuleResolutionKind.Bundler,
        });
        Assert.Empty(program.GetGlobalDiagnostics(Context.Background));
        SourceFile file = program.GetSourceFile(F("/src/Component.vue"));
        Diagnostic[] diags = program.GetSemanticDiagnosticsForIncremental(Context.Background, [file])[file];
        int globals = 0, unused = 0;
        foreach (Diagnostic diag in diags)
        {
            if (diag.File() == null)
            {
                Assert.Equal(Diagnostics.Cannot_find_global_type_0.Code(), diag.Code());
                Assert.Equal("IterableIterator", diag.MessageArgs()[0]);
                globals++;
            }
            else
            {
                Assert.Same(file, diag.File());
                Assert.Equal("vue", diag.Source());
                Assert.Equal(2578, diag.Code());
                unused++;
            }
        }
        Assert.Equal(1, globals);
        Assert.Equal(policy == MappedDiagnosticDirectivePolicy.Expect ? 1 : 0, unused);
    }

    private static FakeContentMapperHost SupplementalHost() => new((fileName, content) => (new Result
    {
        Text = "export {};",
        VirtualExtension = ".ts",
        Mappings = SpanMapUtil.New(null),
        Supplemental = [new MappedResult { Text = "export {};", VirtualExtension = ".mts", Mappings = SpanMapUtil.New(null) }],
    }, null));

    private static CompilerOptions CompositeOptions() => new()
    {
        Composite = Tristate.TSTrue,
        SkipLibCheck = Tristate.TSTrue,
        Module = ModuleKind.ESNext,
        ModuleResolution = ModuleResolutionKind.Bundler,
    };

    [Fact]
    public void TestCompositeProjectContentMapperSupplementalRoots_ListedCanonicalRoot()
    {
        Program program = NewContentMapperProgramWithOptions(SupplementalHost(), new() { ["/src/Component.vue"] = "<template />" }, ["/src/Component.vue"], CompositeOptions());
        List<Diagnostic> programDiagnostics = CollectContentMapperDiagnostics(program);
        bool hasUnlistedFileDiagnostic = programDiagnostics.Exists(d => d.Code() == Diagnostics.File_0_is_not_listed_within_the_file_list_of_project_1_Projects_must_list_all_files_or_use_an_include_pattern.Code());
        Assert.False(hasUnlistedFileDiagnostic, "supplemental output should be covered by its listed canonical root");
    }

    [Fact]
    public void TestCompositeProjectContentMapperSupplementalRoots_ImportedCanonicalFile()
    {
        Program program = NewContentMapperProgramWithOptions(SupplementalHost(), new()
        {
            ["/src/index.ts"] = """import "./Component.vue";""",
            ["/src/Component.vue"] = "<template />",
        }, ["/src/index.ts"], CompositeOptions());
        int unlistedFileDiagnosticCount = 0;
        foreach (Diagnostic diagnostic in CollectContentMapperDiagnostics(program))
        {
            if (diagnostic.Code() == Diagnostics.File_0_is_not_listed_within_the_file_list_of_project_1_Projects_must_list_all_files_or_use_an_include_pattern.Code())
            {
                unlistedFileDiagnosticCount++;
            }
        }
        Assert.Equal(2, unlistedFileDiagnosticCount);
    }

    /// <summary>Go: <c>collectContentMapperDiagnostics</c>.</summary>
    private static List<Diagnostic> CollectContentMapperDiagnostics(Program program)
    {
        Context ctx = Context.Background;
        var result = new List<Diagnostic>();
        result.AddRange(program.GetSyntacticDiagnostics(ctx, null));
        result.AddRange(program.GetSemanticDiagnostics(ctx, null));
        result.AddRange(program.GetProgramDiagnostics());
        return result;
    }

    [Fact]
    public void TestContentMapperInvalidMappings()
    {
        const string transformed = "export const x = 1;\n";
        const string original = "<template>x</template>\n";
        SpanMap mappings = SpanMapUtil.New([
            new Segment { VirtualStart = 0, VirtualEnd = 10, OriginalStart = 0, OriginalEnd = 0, Kind = TsSharp.SpanMapping.Kind.Atom },
            new Segment { VirtualStart = 5, VirtualEnd = transformed.Length, OriginalStart = 0, OriginalEnd = 0, Kind = TsSharp.SpanMapping.Kind.Atom },
        ]);
        var files = new Dictionary<string, string>
        {
            ["/src/app.ts"] = """import "./Component.vue";""",
            ["/src/Component.vue"] = original,
        };
        var contentMapperHost = new FakeContentMapperHost((fileName, content) => (new Result { Text = transformed, VirtualExtension = ".ts", Mappings = mappings }, null));
        Program program = NewContentMapperProgram(contentMapperHost, files, ["/src/app.ts"]);
        List<Diagnostic> programDiagnostics = CollectContentMapperDiagnostics(program);
        bool found = programDiagnostics.Exists(d => d.Code() == Diagnostics.The_content_mapper_0_produced_overlapping_or_out_of_order_position_mappings_near_virtual_offset_1.Code());
        Assert.True(found, "expected an invalid mapping diagnostic");
    }

    [Fact]
    public void TestContentMapperSourceFileState_SuccessfulSynthesizedEmptyFile()
    {
        Program program = NewContentMapperProgram(Returning("export {};", ".ts"), new() { ["/src/empty.vue"] = "" }, ["/src/empty.vue"]);
        SourceFile file = program.GetSourceFile(F("/src/empty.vue"));
        Assert.NotNull(file);
        Assert.Equal("", file.OriginalText());
        Assert.Equal("vue-mapper@1.0.0", file.ContentMapper());
        Assert.False(file.IsContentMapperFailureStub());
    }

    [Fact]
    public void TestContentMapperSourceFileState_FailedTransform()
    {
        Program program = NewContentMapperProgram(new FakeContentMapperHost((fileName, content) => (default, new Exception("failed"))),
            new() { ["/src/fail.vue"] = "original" }, ["/src/fail.vue"]);
        SourceFile file = program.GetSourceFile(F("/src/fail.vue"));
        Assert.NotNull(file);
        Assert.Equal("original", file.OriginalText());
        Assert.Equal("vue-mapper@1.0.0", file.ContentMapper());
        Assert.True(file.IsContentMapperFailureStub());
    }

    [Fact]
    public void TestContentMapperSourceFileState_ProjectErrorIsLocalized()
    {
        Program program = NewContentMapperProgram(new FakeContentMapperHost((fileName, content) =>
            (default, ContentMapperUtil.NewTransformError(TransformErrorKind.Project, new ProjectError(ProjectErrorKind.MalformedResponse)))),
            new() { ["/src/fail.vue"] = "original" }, ["/src/fail.vue"]);
        List<Diagnostic> programDiagnostics = CollectContentMapperDiagnostics(program);
        bool found = programDiagnostics.Exists(diagnostic =>
            (diagnostic.MessageChain() ?? []).Exists(message => message.Code() == Diagnostics.The_content_mapper_returned_a_project_response_that_could_not_be_decoded.Code()));
        Assert.True(found, "expected a localized project response diagnostic");
    }

    [Theory]
    [InlineData(ProjectErrorKind.MissingConfigIdentity, "The content mapper did not return 'configIdentity', which is required when the content mapper has '\"dynamicConfig\": true' in its package.json.")]
    [InlineData(ProjectErrorKind.UnexpectedConfigIdentity, "The content mapper returned 'configIdentity', which is only allowed when it declares '\"dynamicConfig\": true' in its package.json.")]
    [InlineData(ProjectErrorKind.UnexpectedWatchedFiles, "The content mapper returned 'watchedFiles', which is only allowed when it declares '\"dynamicConfig\": true' in its package.json.")]
    public void TestContentMapperProjectErrorDiagnostics(ProjectErrorKind kind, string expectedMessage)
    {
        int code = kind switch
        {
            ProjectErrorKind.MissingConfigIdentity => Diagnostics.The_content_mapper_did_not_return_configIdentity_which_is_required_when_the_content_mapper_has_dynamicConfig_Colon_true_in_its_package_json.Code(),
            ProjectErrorKind.UnexpectedConfigIdentity => Diagnostics.The_content_mapper_returned_configIdentity_which_is_only_allowed_when_it_declares_dynamicConfig_Colon_true_in_its_package_json.Code(),
            _ => Diagnostics.The_content_mapper_returned_watchedFiles_which_is_only_allowed_when_it_declares_dynamicConfig_Colon_true_in_its_package_json.Code(),
        };
        Message message = CompilerUtil.ContentMapperProjectErrorDiagnostic(new ProjectError(kind));
        Assert.Equal(code, message.Code());
        Assert.Equal(expectedMessage, DiagnosticsUtil.Localize(Locale.Default, message, message.Key()));
    }
}

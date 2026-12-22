// Ported from TypeScript v7.1.2: tsc/internal/compiler/program_test.go (TestProgramLoadingStopsOnCancellation,
//   TestContentMapperConfigForSourceDoesNotDependOnProjectReferenceMode, TestIncludeReasonDiagnosticsAreProgramLocal,
//   TestProgramHostsAndFactories, TestClonedProgramProjectReferenceResolution, TestProgram, TestImportSourceProgram,
//   TestIncludeProcessorDiagnosticsWithMissingFileCasing, TestUpdateProgramCommonJSFile, TestProgramSharedData — the
//   reflection over Go struct fields walks the C# fields with TestUtil.DataOnly.CheckDataOnly).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Bundled;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.TsOptions;
using TsSharp.Tests.TestUtil;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Tests.Compiling;

/// <summary>Go: <c>cancellingCompilerHost</c>.</summary>
internal sealed class CancellingCompilerHost(CompilerHost inner, CancellationTokenSource cancel) : CompilerHost
{
    public int Reads;

    public IFS FS() => inner.FS();

    public RootedDirectoryPath DefaultLibraryPath() => inner.DefaultLibraryPath();

    public void Trace(TsSharp.DiagnosticMessages.Message msg, params object[] args) => inner.Trace(msg, args);

    public SourceFile GetSourceFile(SourceFileParseOptions options)
    {
        Reads++;
        var file = inner.GetSourceFile(options);
        cancel.Cancel();
        return file;
    }

    public (TsSharp.ContentMapping.SourceFiles files, Exception err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, TsSharp.ContentMapping.Mapper mapper) =>
        inner.GetContentMappedSourceFiles(parseOptions, mapper);

    public TsSharp.ContentMapping.Project ContentMapperProject() => inner.ContentMapperProject();

    public ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path) => inner.GetResolvedProjectReference(fileName, path);
}

public sealed class ProgramTests
{
    private static RootedFilePath F(string s) => TsPathUtil.RootedFilePathFromNormalized(s);

    private static RootedDirectoryPath D(string s) => TsPathUtil.RootedDirectoryPathFromNormalized(s);

    private static PathKey K(string s) => (PathKey)s;

    private static IFS FromMap(Dictionary<string, object> files, CaseSensitivity caseSensitivity) => VfsTestUtil.FromMap(files, caseSensitivity);

    private static ParsedCommandLine ParseConfig(IFS fs, string path, CompilerOptions options = null)
    {
        var (config, diagnostics) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(F(path), options, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), null);
        Assert.Empty(diagnostics ?? []);
        return config;
    }

    private static Program NewProgram(ProgramOptions options)
    {
        var (program, err) = CompilerUtil.NewProgram(Context.Background, options);
        Assert.Null(err);
        return program;
    }

    [Fact]
    public void TestProgramSharedData()
    {
        // These types use tagged or JSON payloads.
        Type[] leaves =
        [
            typeof(Node),
            typeof(SourceFile),
            typeof(Diagnostic),
            typeof(ParsedCommandLine),
            typeof(TsSharp.PackageJsonParsing.PackageJson),
        ];
        foreach (Type typ in new[]
        {
            typeof(ProgramConfig),
            typeof(ResolutionData),
            typeof(processedFiles),
            typeof(lazyValue<Set<string>>),
            typeof(lazyValue<TsSharp.Symlinks.KnownSymlinks>),
            typeof(lazyValue<packageNamesInfo>),
        })
        {
            Assert.Null(DataOnly.CheckDataOnly(typ, leaves));
        }
        foreach (Type typ in new[]
        {
            typeof(ProgramOptions),
            typeof(ProgramHosts),
            typeof(ProgramFactories),
            typeof(DefaultResolver),
            typeof(fileLoader),
            typeof(projectReferenceFileMapperBuilder),
            typeof(Action),
            typeof(object),
            typeof(System.Threading.Channels.Channel<int>),
            typeof(SyncMap<string, Action>),
            typeof(Dictionary<string, OwnerHolder[]>),
        })
        {
            Assert.True((DataOnly.CheckDataOnly(typ, leaves) ?? "").Contains("shared data must not retain hosts", StringComparison.Ordinal), typ.ToString());
        }
        // Retained state may contain these runtime dependencies, but not factories.
        Type[] retainedLeaves =
        [
            .. leaves,
            typeof(CompilerHost),
            typeof(TsSharp.EventTracing.Tracing),
            typeof(CheckerPool),
            typeof(checkerPool),
            typeof(Exception),
        ];
        Assert.Null(DataOnly.CheckDataOnly(typeof(Program), retainedLeaves));
        Assert.Contains("shared data must not retain hosts", DataOnly.CheckDataOnly(typeof(ProgramOptions), retainedLeaves) ?? "");
        Assert.Contains("shared data must not retain hosts", DataOnly.CheckDataOnly(typeof(ProgramFactories), retainedLeaves) ?? "");
        foreach (System.Reflection.FieldInfo field in GoReflect.Fields(typeof(ProgramFactories)))
        {
            Assert.True(typeof(Delegate).IsAssignableFrom(field.FieldType), $"factory field {field.Name} must not hold retained hosts");
        }
    }

    /// <summary>Go: <c>struct{ owner any }</c>.</summary>
    private struct OwnerHolder
    {
#pragma warning disable CS0649 // only inspected by reflection
        public object owner;
#pragma warning restore CS0649
    }

    [Fact]
    public void TestProgramLoadingStopsOnCancellation()
    {
        var fs = FromMap(new()
        {
            ["/src/a.ts"] = "export const a = 1;",
            ["/src/b.ts"] = "export const b = 2;",
        }, TsPathUtil.CaseSensitive);
        var config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions { NoLib = Tristate.TSTrue }, [F("/src/a.ts"), F("/src/b.ts")], null, D("/src"), TsPathUtil.CaseSensitive);
        using var cts = new CancellationTokenSource();
        var ctx = Context.WithCancellation(Context.Background, cts.Token);
        var host = new CancellingCompilerHost(CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null), cts);
        var (program, err) = CompilerUtil.NewProgram(ctx, new ProgramOptions
        {
            Config = config,
            SingleThreaded = Tristate.TSTrue,
            Host = host,
        });
        Assert.IsAssignableFrom<OperationCanceledException>(err);
        Assert.Null(program);
        Assert.Equal(1, host.Reads);

        (program, err) = CompilerUtil.NewProgram(ctx, new ProgramOptions
        {
            Config = config,
            Host = host,
        });
        Assert.IsAssignableFrom<OperationCanceledException>(err);
        Assert.Null(program);
        Assert.Equal(1, host.Reads);
    }

    [Fact]
    public void TestContentMapperConfigForSourceDoesNotDependOnProjectReferenceMode()
    {
        var rootConfig = new ParsedCommandLine();
        var referencedConfig = new ParsedCommandLine();
        var sourcePath = K("/project/lib/source.foo");
        var outputPath = K("/project/lib/dist/source.d.ts");

        foreach (bool useSourceOfProjectReference in new[] { false, true })
        {
            var mapper = new projectReferenceFileMapper
            {
                config = rootConfig,
                useSourceOfProjectReference = useSourceOfProjectReference,
                sourceToProjectReference = new Dictionary<PathKey, SourceOutputAndProjectReference>
                {
                    [sourcePath] = new SourceOutputAndProjectReference { Resolved = referencedConfig },
                },
            };

            Assert.Same(referencedConfig, mapper.getContentMapperConfigForSource(sourcePath));
            Assert.Same(rootConfig, mapper.getContentMapperConfigForSource(outputPath));
        }
    }

    [Fact]
    public void TestIncludeReasonDiagnosticsAreProgramLocal()
    {
        var opts = new ProgramConfig { Config = new ParsedCommandLine() };
        var oldProgram = new Program { opts = opts };
        var newProgram = new Program { opts = opts };
        var reason = new FileIncludeReason { kind = fileIncludeKind.RootFile };
        foreach (bool relative in new[] { false, true })
        {
            var oldDiagnostic = reason.toDiagnostic(oldProgram, relative, default);
            var newDiagnostic = reason.toDiagnostic(newProgram, relative, default);
            Assert.Same(oldDiagnostic, reason.toDiagnostic(oldProgram, relative, default));
            Assert.Same(newDiagnostic, reason.toDiagnostic(newProgram, relative, default));
            Assert.NotSame(oldDiagnostic, newDiagnostic);
        }
    }

    /// <summary>
    /// Go: TestProgramHostsAndFactories. DIVERGENCE (test only): Go passes a non-nil *tracing.Tracing and checks it is
    /// carried through; tracing is shimmed here (its Push is not ported), so the program is built without one and
    /// only the null-tracing assertions remain.
    /// </summary>
    [Fact]
    public void TestProgramHostsAndFactories()
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = """{"compilerOptions":{"noLib":true,"module":"nodenext"},"files":["index.ts"]}""",
            ["/src/index.ts"] = "/// <reference types=\"dep\" />\nimport { value } from \"./dep.js\"; export const result = value;",
            ["/src/dep.ts"] = "export const value = 1;",
            ["/src/node_modules/@types/dep/index.d.ts"] = "export {};",
        };
        var fs = FromMap(files, TsPathUtil.CaseSensitive);
        var host = CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null);
        var config = ParseConfig(fs, "/src/tsconfig.json");
        int pools = 0, resolvers = 0;
        var p = NewProgram(new ProgramOptions
        {
            Config = config,
            Host = host,
            CreateCheckerPool = p =>
            {
                pools++;
                return CompilerUtil.newCheckerPoolWithTracing(p, p.Tracing());
            },
            CreateModuleResolver = options =>
            {
                resolvers++;
                var resolverFiles = new Dictionary<string, object>(files)
                {
                    ["/factory-only/package.json"] = """{"name":"factory-host"}""",
                };
                options.Host = new compilerResolutionHost
                {
                    host = CompilerUtil.NewCompilerHost(FromMap(resolverFiles, TsPathUtil.CaseSensitive), D("/"), null, null, null),
                    baseDirectory = D("/"),
                };
                return ModuleUtil.NewResolver(options);
            },
        });
        Assert.Equal(1, pools);
        Assert.Equal(1, resolvers);
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var (cancelled, acquired, reused0, err0) = p.UpdateProgram(Context.WithCancellation(Context.Background, cts.Token), K("/src/index.ts"), host, null, null);
            Assert.IsAssignableFrom<OperationCanceledException>(err0);
            Assert.Null(cancelled);
            Assert.Null(acquired);
            Assert.False(reused0);
        }
        Assert.Null(p.GetPackageJsonInfo(F("/factory-only/package.json"))); // lazy lookups must not retain the factory's host
        var oldFile = p.GetSourceFile(F("/src/index.ts"));
        var resolved = p.GetResolvedModuleFromModuleSpecifier(oldFile, oldFile.Imports()[0]);
        Assert.True(resolved.IsResolved());
        var resolvedTypeRef = p.GetResolvedTypeReferenceDirectiveFromTypeReferenceDirective(oldFile.TypeReferenceDirectives[0], oldFile);
        Assert.True(resolvedTypeRef.IsResolved());

        var newFiles = new Dictionary<string, object>(files)
        {
            ["/src/index.ts"] = "\n" + (string)files["/src/index.ts"],
            ["/probe/package.json"] = """{"name":"new-host"}""",
        };
        var newHost = CompilerUtil.NewCompilerHost(FromMap(newFiles, TsPathUtil.CaseSensitive), D("/"), null, null, null);
        var (cloned, changed, reused) = p.ReuseProgram(K("/src/index.ts"), newHost,
            p =>
            {
                pools++;
                Assert.Same(newHost, p.Host());
                Assert.Null(p.Tracing());
                Assert.Equal((string)newFiles["/src/index.ts"], p.GetSourceFile(F("/src/index.ts")).Text());
                return CompilerUtil.newCheckerPoolWithTracing(p, p.Tracing());
            },
            _ => throw new InvalidOperationException("cloning must reuse resolution data without invoking construction callbacks"));
        Assert.True(reused);
        Assert.Null(cloned.Tracing());
        Assert.Same(changed, cloned.GetSourceFile(F("/src/index.ts")));
        Assert.Same(resolved, cloned.GetResolvedModuleFromModuleSpecifier(changed, changed.Imports()[0]));
        Assert.Same(resolvedTypeRef, cloned.GetResolvedTypeReferenceDirectiveFromTypeReferenceDirective(changed.TypeReferenceDirectives[0], changed));
        Assert.NotSame(p.resolutionData, cloned.resolutionData);
        Assert.NotSame(p.GetCheckerPool(), cloned.GetCheckerPool());
        Assert.NotNull(cloned.GetPackageJsonInfo(F("/probe/package.json")));
        Assert.Null(p.GetPackageJsonInfo(F("/probe/package.json"))); // new lazy lookups must not populate the old generation's cache
        Assert.Equal(2, pools);
        Assert.Equal(1, resolvers);

        var (defaults, _, reused2) = cloned.ReuseProgram(K("/src/index.ts"), newHost, null, null);
        Assert.True(reused2);
        Assert.NotNull(defaults.compilerCheckerPool);
        Assert.Null(defaults.Tracing());
        Assert.Null(defaults.compilerCheckerPool.tracing);
        Assert.Equal(2, pools);

        newFiles["/src/index.ts"] = "import \"./other.js\";";
        newFiles["/src/other.ts"] = "export {};";
        var rebuildHost = CompilerUtil.NewCompilerHost(FromMap(newFiles, TsPathUtil.CaseSensitive), D("/"), null, null, null);
        var (rebuilt, _, reused3, err) = p.UpdateProgram(Context.Background, K("/src/index.ts"), rebuildHost, null, null);
        Assert.Null(err);
        Assert.False(reused3);
        Assert.NotNull(rebuilt.compilerCheckerPool);
        Assert.Same(rebuildHost, rebuilt.Host());
        Assert.Null(rebuilt.Tracing());
        Assert.Null(rebuilt.compilerCheckerPool.tracing);
        Assert.NotNull(rebuilt.GetSourceFile(F("/src/other.ts")));
        Assert.Equal(2, pools);
        Assert.Equal(1, resolvers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestClonedProgramProjectReferenceResolution(bool preserveSymlinks)
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = """{"compilerOptions":{"noLib":true,"module":"nodenext"},"files":["index.ts"],"references":[{"path":"../reference"}]}""",
            ["/src/index.ts"] = """import { value } from "reference"; export const result = value;""",
            ["/src/node_modules/reference"] = MapFS.Symlink("/reference"),
            ["/reference/tsconfig.json"] = """{"compilerOptions":{"composite":true,"outDir":"dist"},"files":["index.ts"]}""",
            ["/reference/package.json"] = """{"name":"reference","version":"1.0.0","types":"dist/index.d.ts"}""",
            ["/reference/index.ts"] = "export const value = 1;",
        };
        var fs = FromMap(files, TsPathUtil.CaseSensitive);
        var host = CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null);
        var config = ParseConfig(fs, "/src/tsconfig.json", new CompilerOptions { PreserveSymlinks = CoreUtil.BoolToTristate(preserveSymlinks) });
        var p = NewProgram(new ProgramOptions { Config = config, Host = host, UseSourceOfProjectReference = true });
        Assert.NotNull(p.GetSourceFile(F("/reference/index.ts")));
        Assert.False(host.FS().FileExists(F("/reference/dist/index.d.ts")));
        var newFiles = new Dictionary<string, object>(files)
        {
            ["/src/index.ts"] = "\n" + (string)files["/src/index.ts"],
            ["/probe/package.json"] = """{"name":"new-host"}""",
        };
        var newHost = CompilerUtil.NewCompilerHost(FromMap(newFiles, TsPathUtil.CaseSensitive), D("/"), null, null, null);
        var (cloned, _, reused) = p.ReuseProgram(K("/src/index.ts"), newHost, null, null);
        Assert.True(reused);
        Assert.Same(p.projectReferenceFileMapper, cloned.projectReferenceFileMapper);
        Assert.NotNull(cloned.GetSourceFile(F("/reference/index.ts")));
        Assert.NotNull(cloned.GetPackageJsonInfo(F("/probe/package.json")));
        // Resolve again to exercise the new .d.ts-faking host.
        var (resolvedModule, _, err) = cloned.newResolver().ResolveModuleName("reference", F("/src/nested/probe.ts"), ModuleKind.CommonJS, null);
        Assert.Null(err);
        Assert.True(resolvedModule.IsResolved());
        Assert.EndsWith("/dist/index.d.ts", resolvedModule.ResolvedFileName.AsString(), StringComparison.Ordinal);
    }

    private static readonly string[] s_esnextLibs = ["lib.es5.d.ts", "lib.es2015.d.ts", "lib.es2016.d.ts", "lib.es2017.d.ts", "lib.es2018.d.ts", "lib.es2019.d.ts", "lib.es2020.d.ts", "lib.es2021.d.ts", "lib.es2022.d.ts", "lib.es2023.d.ts", "lib.es2024.d.ts", "lib.es2025.d.ts", "lib.es2026.d.ts", "lib.esnext.d.ts", "lib.dom.d.ts", "lib.dom.iterable.d.ts", "lib.dom.asynciterable.d.ts", "lib.webworker.importscripts.d.ts", "lib.scripthost.d.ts", "lib.es2015.core.d.ts", "lib.es2015.collection.d.ts", "lib.es2015.generator.d.ts", "lib.es2015.iterable.d.ts", "lib.es2015.promise.d.ts", "lib.es2015.proxy.d.ts", "lib.es2015.reflect.d.ts", "lib.es2015.symbol.d.ts", "lib.es2015.symbol.wellknown.d.ts", "lib.es2016.array.include.d.ts", "lib.es2016.intl.d.ts", "lib.es2017.arraybuffer.d.ts", "lib.es2017.date.d.ts", "lib.es2017.object.d.ts", "lib.es2017.sharedmemory.d.ts", "lib.es2017.string.d.ts", "lib.es2017.intl.d.ts", "lib.es2017.typedarrays.d.ts", "lib.es2018.asyncgenerator.d.ts", "lib.es2018.asynciterable.d.ts", "lib.es2018.intl.d.ts", "lib.es2018.promise.d.ts", "lib.es2018.regexp.d.ts", "lib.es2019.array.d.ts", "lib.es2019.object.d.ts", "lib.es2019.string.d.ts", "lib.es2019.symbol.d.ts", "lib.es2019.intl.d.ts", "lib.es2020.bigint.d.ts", "lib.es2020.date.d.ts", "lib.es2020.promise.d.ts", "lib.es2020.sharedmemory.d.ts", "lib.es2020.string.d.ts", "lib.es2020.symbol.wellknown.d.ts", "lib.es2020.intl.d.ts", "lib.es2020.number.d.ts", "lib.es2021.promise.d.ts", "lib.es2021.string.d.ts", "lib.es2021.weakref.d.ts", "lib.es2021.intl.d.ts", "lib.es2022.array.d.ts", "lib.es2022.error.d.ts", "lib.es2022.intl.d.ts", "lib.es2022.object.d.ts", "lib.es2022.string.d.ts", "lib.es2022.regexp.d.ts", "lib.es2023.array.d.ts", "lib.es2023.collection.d.ts", "lib.es2023.intl.d.ts", "lib.es2024.arraybuffer.d.ts", "lib.es2024.collection.d.ts", "lib.es2024.object.d.ts", "lib.es2024.promise.d.ts", "lib.es2024.regexp.d.ts", "lib.es2024.sharedmemory.d.ts", "lib.es2024.string.d.ts", "lib.es2025.collection.d.ts", "lib.es2025.float16.d.ts", "lib.es2025.intl.d.ts", "lib.es2025.iterator.d.ts", "lib.es2025.promise.d.ts", "lib.es2025.regexp.d.ts", "lib.es2026.array.d.ts", "lib.es2026.collection.d.ts", "lib.es2026.error.d.ts", "lib.es2026.iterator.d.ts", "lib.es2026.json.d.ts", "lib.es2026.math.d.ts", "lib.es2026.typedarrays.d.ts", "lib.esnext.iterator.d.ts", "lib.esnext.promise.d.ts", "lib.esnext.date.d.ts", "lib.esnext.decorators.d.ts", "lib.esnext.disposable.d.ts", "lib.esnext.intl.d.ts", "lib.esnext.modulesource.d.ts", "lib.esnext.sharedmemory.d.ts", "lib.esnext.temporal.d.ts", "lib.decorators.d.ts", "lib.decorators.legacy.d.ts", "lib.esnext.full.d.ts"];

    public static TheoryData<string> ProgramTestCaseNames => new("BasicFileOrdering", "FileOrderingImports", "FileOrderingCycles");

    private static readonly Dictionary<string, (string FileName, string Contents)[]> s_programTestFiles = new()
    {
        ["BasicFileOrdering"] =
        [
            ("c:/dev/src/index.ts", "/// <reference path='c:/dev/src2/a/5.ts' />\n/// <reference path='c:/dev/src2/a/10.ts' />"),
            ("c:/dev/src2/a/5.ts", "/// <reference path='4.ts' />"),
            ("c:/dev/src2/a/4.ts", "/// <reference path='b/3.ts' />"),
            ("c:/dev/src2/a/b/3.ts", "/// <reference path='2.ts' />"),
            ("c:/dev/src2/a/b/2.ts", "/// <reference path='c/1.ts' />"),
            ("c:/dev/src2/a/b/c/1.ts", "console.log('hello');"),
            ("c:/dev/src2/a/10.ts", "/// <reference path='b/c/d/9.ts' />"),
            ("c:/dev/src2/a/b/c/d/9.ts", "/// <reference path='e/8.ts' />"),
            ("c:/dev/src2/a/b/c/d/e/8.ts", "/// <reference path='7.ts' />"),
            ("c:/dev/src2/a/b/c/d/e/7.ts", "/// <reference path='f/6.ts' />"),
            ("c:/dev/src2/a/b/c/d/e/f/6.ts", "console.log('world!');"),
        ],
        ["FileOrderingImports"] =
        [
            ("c:/dev/src/index.ts", "import * as five from '../src2/a/5.ts';\nimport * as ten from '../src2/a/10.ts';"),
            ("c:/dev/src2/a/5.ts", "import * as four from './4.ts';"),
            ("c:/dev/src2/a/4.ts", "import * as three from './b/3.ts';"),
            ("c:/dev/src2/a/b/3.ts", "import * as two from './2.ts';"),
            ("c:/dev/src2/a/b/2.ts", "import * as one from './c/1.ts';"),
            ("c:/dev/src2/a/b/c/1.ts", "console.log('hello');"),
            ("c:/dev/src2/a/10.ts", "import * as nine from './b/c/d/9.ts';"),
            ("c:/dev/src2/a/b/c/d/9.ts", "import * as eight from './e/8.ts';"),
            ("c:/dev/src2/a/b/c/d/e/8.ts", "import * as seven from './7.ts';"),
            ("c:/dev/src2/a/b/c/d/e/7.ts", "import * as six from './f/6.ts';"),
            ("c:/dev/src2/a/b/c/d/e/f/6.ts", "console.log('world!');"),
        ],
        ["FileOrderingCycles"] =
        [
            ("c:/dev/src/index.ts", "import * as five from '../src2/a/5.ts';\nimport * as ten from '../src2/a/10.ts';"),
            ("c:/dev/src2/a/5.ts", "import * as four from './4.ts';"),
            ("c:/dev/src2/a/4.ts", "import * as three from './b/3.ts';"),
            ("c:/dev/src2/a/b/3.ts", "import * as two from './2.ts';\nimport * as cycle from 'c:/dev/src/index.ts'; "),
            ("c:/dev/src2/a/b/2.ts", "import * as one from './c/1.ts';"),
            ("c:/dev/src2/a/b/c/1.ts", "console.log('hello');"),
            ("c:/dev/src2/a/10.ts", "import * as nine from './b/c/d/9.ts';"),
            ("c:/dev/src2/a/b/c/d/9.ts", "import * as eight from './e/8.ts';\nimport * as cycle from 'c:/dev/src/index.ts';"),
            ("c:/dev/src2/a/b/c/d/e/8.ts", "import * as seven from './7.ts';"),
            ("c:/dev/src2/a/b/c/d/e/7.ts", "import * as six from './f/6.ts';"),
            ("c:/dev/src2/a/b/c/d/e/f/6.ts", "console.log('world!');"),
        ],
    };

    private static readonly Dictionary<string, string[]> s_programExpectedFiles = new()
    {
        ["BasicFileOrdering"] = ["c:/dev/src2/a/b/c/1.ts", "c:/dev/src2/a/b/2.ts", "c:/dev/src2/a/b/3.ts", "c:/dev/src2/a/4.ts", "c:/dev/src2/a/5.ts", "c:/dev/src2/a/b/c/d/e/f/6.ts", "c:/dev/src2/a/b/c/d/e/7.ts", "c:/dev/src2/a/b/c/d/e/8.ts", "c:/dev/src2/a/b/c/d/9.ts", "c:/dev/src2/a/10.ts", "c:/dev/src/index.ts"],
        ["FileOrderingImports"] = ["c:/dev/src2/a/b/c/1.ts", "c:/dev/src2/a/b/2.ts", "c:/dev/src2/a/b/3.ts", "c:/dev/src2/a/4.ts", "c:/dev/src2/a/5.ts", "c:/dev/src2/a/b/c/d/e/f/6.ts", "c:/dev/src2/a/b/c/d/e/7.ts", "c:/dev/src2/a/b/c/d/e/8.ts", "c:/dev/src2/a/b/c/d/9.ts", "c:/dev/src2/a/10.ts", "c:/dev/src/index.ts"],
        ["FileOrderingCycles"] = ["c:/dev/src2/a/b/c/1.ts", "c:/dev/src2/a/b/2.ts", "c:/dev/src2/a/b/3.ts", "c:/dev/src2/a/4.ts", "c:/dev/src2/a/5.ts", "c:/dev/src2/a/b/c/d/e/f/6.ts", "c:/dev/src2/a/b/c/d/e/7.ts", "c:/dev/src2/a/b/c/d/e/8.ts", "c:/dev/src2/a/b/c/d/9.ts", "c:/dev/src2/a/10.ts", "c:/dev/src/index.ts"],
    };

    [Theory]
    [MemberData(nameof(ProgramTestCaseNames))]
    public void TestProgram(string testName)
    {
        string libPrefix = BundledUtil.LibPath + "/";
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>(), TsPathUtil.CaseInsensitive);
        fs = BundledUtil.WrapFS(fs);

        foreach (var (fileName, contents) in s_programTestFiles[testName])
        {
            _ = fs.WriteFile(F(fileName), contents);
        }

        var opts = new CompilerOptions { Target = ScriptTarget.ESNext };

        var program = NewProgram(new ProgramOptions
        {
            Config = TsOptionsUtil.NewParsedCommandLine(opts, [F("c:/dev/src/index.ts")], null, D("c:/dev/src"), fs.CaseSensitivity()),
            Host = CompilerUtil.NewCompilerHost(fs, D(BundledUtil.LibPath), null, null, null),
        });

        var actualFiles = new List<string>();
        foreach (var file in program.GetSourceFiles())
        {
            string name = file.FileName().AsString();
            actualFiles.Add(name.StartsWith(libPrefix, StringComparison.Ordinal) ? name[libPrefix.Length..] : name);
        }

        Assert.Equal([.. s_esnextLibs, .. s_programExpectedFiles[testName]], actualFiles);
    }

    [Theory]
    [InlineData("static", "import source a from \"./a.js\";", "import { a as value } from \"./a.js\";")]
    [InlineData("dynamic", "import.source(\"./a.js\");", "import(\"./a.js\");")]
    public void TestImportSourceProgram(string name, string source, string evaluation)
    {
        _ = name;
        string content = source + "import source b from \"missing\"; import.source(\"other\");";
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = """{"compilerOptions":{"module":"esnext","noLib":true},"files":["index.ts"]}""",
            ["/src/index.ts"] = content,
            ["/src/a.ts"] = "export const a = 1;",
        };
        var fs = FromMap(files, TsPathUtil.CaseSensitive);
        var host = CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null);
        var config = ParseConfig(fs, "/src/tsconfig.json");
        var program = NewProgram(new ProgramOptions { Config = config, Host = host });
        var file = program.GetSourceFile(F("/src/index.ts"));
        Assert.Null(program.GetSourceFile(F("/src/a.ts")));
        Assert.Empty(program.GetResolvedModules()[fs.CaseSensitivity().PathKey(file.FileName().AsPath())] ?? []);
        Assert.Equal(0, program.GetUnresolvedImports().Len());
        Assert.Equal(0, program.collectPackageNames().unresolved.Len());

        files["/src/index.ts"] = evaluation + content[source.Length..];
        host = CompilerUtil.NewCompilerHost(FromMap(files, TsPathUtil.CaseSensitive), D("/"), null, null, null);
        var (updated, newFile, reused, err) = program.UpdateProgram(Context.Background, K("/src/index.ts"), host, null, null);
        Assert.Null(err);
        Assert.False(reused);
        program = updated;
        file = newFile;
        Assert.NotNull(program.GetSourceFile(F("/src/a.ts")));
        foreach (var specifier in file.Imports())
        {
            var resolved = program.GetResolvedModuleFromModuleSpecifier(file, specifier);
            Assert.Equal(!AstUtil.IsSourcePhaseImport(specifier.Parent), resolved.IsResolved());
        }

        files["/src/index.ts"] = content;
        host = CompilerUtil.NewCompilerHost(FromMap(files, TsPathUtil.CaseSensitive), D("/"), null, null, null);
        (program, _, reused, err) = program.UpdateProgram(Context.Background, K("/src/index.ts"), host, null, null);
        Assert.Null(err);
        Assert.False(reused);
        Assert.Null(program.GetSourceFile(F("/src/a.ts")));

        files["/src/index.ts"] = evaluation + content;
        host = CompilerUtil.NewCompilerHost(FromMap(files, TsPathUtil.CaseSensitive), D("/"), null, null, null);
        program = NewProgram(new ProgramOptions { Config = config, Host = host });
        file = program.GetSourceFile(F("/src/index.ts"));
        foreach (var specifier in file.Imports())
        {
            var resolved = program.GetResolvedModuleFromModuleSpecifier(file, specifier);
            Assert.Equal(!AstUtil.IsSourcePhaseImport(specifier.Parent), resolved.IsResolved());
        }
    }

    [Fact]
    public void TestIncludeProcessorDiagnosticsWithMissingFileCasing()
    {
        // Use case-sensitive file names so that /src/MyFile.ts and /src/myFile.ts
        // have different canonical paths but the same lower-case path, triggering
        // file casing diagnostics in the include processor.
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>(), TsPathUtil.CaseSensitive);
        fs = BundledUtil.WrapFS(fs);

        // Only create the lowercase version; /src/MyFile.ts does not exist.
        _ = fs.WriteFile(F("/src/myFile.ts"), "export const y = 2;");

        var opts = new CompilerOptions { SkipDefaultLibCheck = Tristate.TSTrue };

        // List both casings as root files. The first one (/src/MyFile.ts) will fail
        // to load because it does not exist on the case-sensitive filesystem.
        var program = NewProgram(new ProgramOptions
        {
            Config = TsOptionsUtil.NewParsedCommandLine(opts, [F("/src/MyFile.ts"), F("/src/myFile.ts")], null, D("/"), fs.CaseSensitivity()),
            Host = CompilerUtil.NewCompilerHost(fs, D(BundledUtil.LibPath), null, null, null),
        });

        // GetProgramDiagnostics triggers getDiagnostics which processes all include processor diagnostics including
        // the casing diagnostic whose file path points to the missing /src/MyFile.ts.
        _ = program.GetProgramDiagnostics();
    }

    [Fact]
    public void TestUpdateProgramCommonJSFile()
    {
        var files = new Dictionary<string, object>
        {
            ["/src/tsconfig.json"] = """{"compilerOptions":{"allowJs":true,"noLib":true},"files":["index.js"]}""",
            ["/src/index.js"] = "exports.a = 1;",
        };
        var fs = FromMap(files, TsPathUtil.CaseSensitive);
        var config = ParseConfig(fs, "/src/tsconfig.json");
        var program = NewProgram(new ProgramOptions { Config = config, Host = CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null) });
        program.BindSourceFiles();

        bool update(string content)
        {
            files["/src/index.js"] = content;
            var host = CompilerUtil.NewCompilerHost(FromMap(files, TsPathUtil.CaseSensitive), D("/"), null, null, null);
            var (updated, _, reused, err) = program.UpdateProgram(Context.Background, K("/src/index.js"), host, null, null);
            Assert.Null(err);
            program = updated;
            program.BindSourceFiles();
            return reused;
        }

        Assert.True(update("exports.a = 2;"), "editing a CommonJS file should reuse the program");
        Assert.False(update("var a = 2;"), "a CommonJS file becoming a script should not reuse the program");
        Assert.False(update("exports.a = 2;"), "a script becoming a CommonJS file should not reuse the program");
    }
}

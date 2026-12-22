// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/buildinfo_contentmapper_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Execute.Incremental;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Execute;

public sealed class BuildInfoContentMapperTests
{
    private static ParsedCommandLine configWithMappers(params Mapper[] mappers)
    {
        var config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions(), null, null, TsPathUtil.RootedDirectoryPathFromNormalized("/"), CaseSensitivity.CaseSensitive);
        config.ParsedConfig.ContentMappers = mappers;
        return config;
    }

    private static Mapper mapper(string package = "", string name = "", string version = "") => new()
    {
        Package = package,
        Name = name,
        Version = version,
    };

    [Fact]
    public void TestStaticContentMapperTransformIdentity()
    {
        Assert.Equal("vue@2.0.0", mapper(name: "vue", version: "2.0.0").Identity());
        Assert.Equal("", mapper(package: "anon").Identity());

        var jsxMapper = mapper("jsx", "jsx", "1.0.0");
        jsxMapper.CompilerOptions = ["jsx"];
        var jsxPreserveIdentity = jsxMapper.TransformIdentity(new CompilerOptions { Jsx = JsxEmit.Preserve });
        var jsxReactIdentity = jsxMapper.TransformIdentity(new CompilerOptions { Jsx = JsxEmit.React });
        Assert.NotEqual(jsxPreserveIdentity, jsxReactIdentity);

        var optionsA = mapper("vue", "vue", "1.0.0");
        optionsA.Options = """{"mode":"a"}""";
        var optionsB = mapper("vue", "vue", "1.0.0");
        optionsB.Options = """{"mode":"b"}""";
        Assert.NotEqual(optionsA.TransformIdentity(new CompilerOptions()), optionsB.TransformIdentity(new CompilerOptions()));
    }

    [Fact]
    public void TestContentMapperOutputExtensionsAffectIdentity()
    {
        var m = mapper(name: "mapper", version: "1.0.0");
        m.Extensions = [".astro"];
        var identityMapping = m.TransformIdentity(new CompilerOptions());
        m.Manifest.DefaultOutputExtensions = new Dictionary<string, string> { [".astro"] = ".js" };
        Assert.Equal(identityMapping, m.TransformIdentity(new CompilerOptions()));
        m.Definition.OutputExtensions = new Dictionary<string, string> { [".astro"] = ".js" };
        var jsIdentity = m.TransformIdentity(new CompilerOptions());
        m.Definition.OutputExtensions[".astro"] = ".jsx";
        var jsxIdentity = m.TransformIdentity(new CompilerOptions());
        Assert.NotEqual(jsIdentity, jsxIdentity);
        m.Definition.OutputExtensions = new Dictionary<string, string> { [".astro"] = ".js" };
        Assert.Equal(jsIdentity, m.TransformIdentity(new CompilerOptions()));
        m.Definition.OutputExtensions[".astro"] = ".jsx";
        Assert.Equal(jsxIdentity, m.TransformIdentity(new CompilerOptions()));
        m.Definition.OutputExtensions = null;
        Assert.Equal(identityMapping, m.TransformIdentity(new CompilerOptions()));
        m.Definition.OutputExtensions = new Dictionary<string, string> { [".astro"] = ".js", [".vue"] = ".mjs", [".svelte"] = ".cjs" };
        var identity = m.TransformIdentity(new CompilerOptions());
        for (int i = 0; i < 100; i++)
        {
            Assert.Equal(identity, m.TransformIdentity(new CompilerOptions()));
        }
    }

    [Fact]
    public void TestContentMapperIncludeAffectsIdentity()
    {
        var m = mapper(name: "mapper", version: "1.0.0");
        m.Extensions = [".toml"];
        m.Definition.OutputExtensions = new Dictionary<string, string> { [".toml"] = ".js" };
        var options = new CompilerOptions();
        var unfiltered = m.TransformIdentity(options);
        m.Include = [];
        var empty = m.TransformIdentity(options);
        Assert.NotEqual(unfiltered, empty);
        m.Include = ["**/*.toml"];
        var all = m.TransformIdentity(options);
        Assert.NotEqual(unfiltered, all);
        Assert.NotEqual(empty, all);
        m.Include = ["src/**/*.toml"];
        Assert.NotEqual(all, m.TransformIdentity(options));
        m.Include = ["**/*.toml"];
        Assert.Equal(all, m.TransformIdentity(options));
        m.Include = null;
        Assert.Equal(unfiltered, m.TransformIdentity(options));
    }

    /// <summary>Go: <c>fakeBuildInfoReader</c>.</summary>
    private sealed class fakeBuildInfoReader(BuildInfo buildInfo) : BuildInfoReader
    {
        public BuildInfo ReadBuildInfo(ParsedCommandLine config) => buildInfo;
    }

    /// <summary>Go: <c>fakeContentMapperProject</c>.</summary>
    private sealed class fakeContentMapperProject(string[] identities, Exception err) : Project
    {
        internal readonly string[] identities = identities;

        public Exception Refresh() => null;

        public (string[] identities, Exception err) Identities() => (identities, err);

        public (string identity, Exception err) Identity(Mapper mapper) => ("", null);

        public (RootedFilePath[] files, Exception err) WatchedFiles() => (null, null);

        public OptionDiagnostic[] Diagnostics() => null;

        public (Result result, Exception err) Transform(Mapper mapper, Request request) => (default, null);

        public Exception Close() => null;
    }

    private static CompilerHost hostWith(Project project) =>
        CompilerUtil.NewCompilerHost(VfsTestUtil.FromMap<object>(null, CaseSensitivity.CaseSensitive), default, null, null, project);

    [Fact]
    public void TestDynamicContentMapperIdentities()
    {
        var dynamicMapper = mapper("dynamic", "dynamic", "1.0.0");
        dynamicMapper.DynamicConfig = true;
        var config = configWithMappers(dynamicMapper);
        var project = new fakeContentMapperProject(["dynamic@1.0.0:opaque"], null);
        var (identities, err) = IncrementalUtil.ContentMapperIdentities(project);
        Assert.Null(err);
        Assert.Equal(project.identities, identities);

        var buildInfo = new BuildInfo
        {
            Version = CoreUtil.Version(),
            FileNames = ["/src/a.ts"],
            ContentMapperIdentities = ["dynamic@1.0.0:old"],
        };
        var program = IncrementalUtil.ReadBuildInfoProgram(config, new fakeBuildInfoReader(buildInfo), hostWith(project));
        Assert.True(program == null, "expected opaque mapper identity changes to discard the old program");
    }

    [Fact]
    public void TestContentMapperIdentityError()
    {
        var want = GoErrors.New("identity failed");
        var (identities, err) = IncrementalUtil.ContentMapperIdentities(new fakeContentMapperProject(null, want));
        Assert.Null(identities);
        Assert.True(GoErrors.Is(err, want));
    }

    [Fact]
    public void TestReadBuildInfoProgramContentMapperIdentityMismatch()
    {
        // An otherwise-valid, incremental build info whose recorded mapper identity differs from the current
        // project cannot be reused: the old program is discarded (nil) so the project is rebuilt.
        var buildInfo = new BuildInfo
        {
            Version = CoreUtil.Version(),
            FileNames = ["/src/a.ts"],
            ContentMapperIdentities = ["vue@1.0.0"],
        };
        var vue = mapper("vue", "vue", "2.0.0");
        vue.Extensions = [".vue"];
        var config = configWithMappers(vue);
        var project = new fakeContentMapperProject(["vue@2.0.0:current"], null);

        var program = IncrementalUtil.ReadBuildInfoProgram(config, new fakeBuildInfoReader(buildInfo), hostWith(project));
        Assert.True(program == null, "expected the old program to be discarded when the mapper identity changed");
    }
}

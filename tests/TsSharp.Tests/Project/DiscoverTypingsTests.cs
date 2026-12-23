// Ported from TypeScript v7.1.2: tsc/internal/project/ata/discovertypings_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Projects.Ata;
using TsSharp.Projects.Logging;
using TsSharp.Semver;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Localization;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Dirty = TsSharp.Projects.Dirty;
using static TsSharp.Tests.Projects.GoTest;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using Program = TsSharp.Compiling.Program;
using Project = TsSharp.Projects.Project;
using SessionInit = TsSharp.Projects.SessionInit;
using Snapshot = TsSharp.Projects.Snapshot;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Tests.Projects;

public sealed class DiscoverTypingsTests
{
    [Fact]
    public void ShouldUseMappingsFromSafeList()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
            ["/home/src/projects/project/jquery.js"] = "",
            ["/home/src/projects/project/chroma.min.js"] = "",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js", (RootedFilePath)"/home/src/projects/project/jquery.js", (RootedFilePath)"/home/src/projects/project/chroma.min.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            new SyncMap<string, CachedTyping>(),
            new Dictionary<string, Dictionary<string, string>>());
        Assert.Empty(cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "jquery", "chroma-js" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void ShouldReturnNodeForCoreModules()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var unresolvedImports = CollectionsUtil.NewSetFromItems("assert", "somename");
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
                UnresolvedImports = unresolvedImports,
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            new SyncMap<string, CachedTyping>(),
            new Dictionary<string, Dictionary<string, string>>());
        Assert.Empty(cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "node", "somename" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void ShouldUseCachedLocations()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
            ["/home/src/projects/project/node.d.ts"] = "",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var cache = new SyncMap<string, CachedTyping>();
        var version = SemverUtil.MustParse("1.3.0");
        cache.Store("node", new CachedTyping((RootedFilePath)"/home/src/projects/project/node.d.ts", version));
        var unresolvedImports = CollectionsUtil.NewSetFromItems("fs", "bar");
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
                UnresolvedImports = unresolvedImports,
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            cache,
            new Dictionary<string, Dictionary<string, string>>
            {
                ["node"] = ProjectTestUtil.TypesRegistryConfig,
            });
        Assert.Equal(new RootedFilePath[]
        {
            (RootedFilePath)"/home/src/projects/project/node.d.ts",
        }, cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "bar" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void ShouldGracefullyHandlePackagesThatHaveBeenRemovedFromTheTypesRegistry()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
            ["/home/src/projects/project/node.d.ts"] = "",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var cache = new SyncMap<string, CachedTyping>();
        var version = SemverUtil.MustParse("1.3.0");
        cache.Store("node", new CachedTyping((RootedFilePath)"/home/src/projects/project/node.d.ts", version));
        var unresolvedImports = CollectionsUtil.NewSetFromItems("fs", "bar");
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
                UnresolvedImports = unresolvedImports,
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            cache,
            new Dictionary<string, Dictionary<string, string>>());
        Assert.Empty(cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "node", "bar" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void ShouldSearchOnly2LevelsDeep()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
            ["/home/src/projects/project/node_modules/a/package.json"] = """{ "name": "a" }""",
            ["/home/src/projects/project/node_modules/a/b/package.json"] = """{ "name": "b" }""",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            new SyncMap<string, CachedTyping>(),
            new Dictionary<string, Dictionary<string, string>>());
        Assert.Empty(cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "a" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void ShouldSupportScopedPackages()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
            ["/home/src/projects/project/node_modules/@a/b/package.json"] = """{ "name": "@a/b" }""",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            new SyncMap<string, CachedTyping>(),
            new Dictionary<string, Dictionary<string, string>>());
        Assert.Empty(cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "@a/b" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void ShouldInstallExpiredTypings()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var cache = new SyncMap<string, CachedTyping>();
        var nodeVersion = SemverUtil.MustParse("1.3.0");
        var commanderVersion = SemverUtil.MustParse("1.0.0");
        cache.Store("node", new CachedTyping((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/node/index.d.ts"), nodeVersion));
        cache.Store("commander", new CachedTyping((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/commander/index.d.ts"), commanderVersion));
        var unresolvedImports = CollectionsUtil.NewSetFromItems("http", "commander");
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
                UnresolvedImports = unresolvedImports,
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            cache,
            new Dictionary<string, Dictionary<string, string>>
            {
                ["node"] = ProjectTestUtil.TypesRegistryConfig,
                ["commander"] = ProjectTestUtil.TypesRegistryConfig,
            });
        Assert.Equal(new RootedFilePath[]
        {
            (RootedFilePath)"/home/src/Library/Caches/typescript/node_modules/@types/node/index.d.ts",
        }, cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "commander" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void ShouldInstallExpiredTypingsWithPrereleaseVersionOfTsserver()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var cache = new SyncMap<string, CachedTyping>();
        var nodeVersion = SemverUtil.MustParse("1.0.0");
        cache.Store("node", new CachedTyping((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/node/index.d.ts"), nodeVersion));
        var config = new Dictionary<string, string>(ProjectTestUtil.TypesRegistryConfig);
        config.Remove("ts" + CoreUtil.VersionMajorMinor());

        var unresolvedImports = CollectionsUtil.NewSetFromItems("http");
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
                UnresolvedImports = unresolvedImports,
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            cache,
            new Dictionary<string, Dictionary<string, string>>
            {
                ["node"] = config,
            });
        Assert.Empty(cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "node" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

    [Fact]
    public void PrereleaseTypingsAreProperlyHandled()
    {
        var logger = new LogTree("DiscoverTypings");
        var files = new Dictionary<string, string>
        {
            ["/home/src/projects/project/app.js"] = "",
        };
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        var cache = new SyncMap<string, CachedTyping>();
        var nodeVersion = SemverUtil.MustParse("1.3.0-next.0");
        var commanderVersion = SemverUtil.MustParse("1.3.0-next.0");
        cache.Store("node", new CachedTyping((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/node/index.d.ts"), nodeVersion));
        cache.Store("commander", new CachedTyping((RootedFilePath)(ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/commander/index.d.ts"), commanderVersion));
        var config = new Dictionary<string, string>(ProjectTestUtil.TypesRegistryConfig);
        config["ts" + CoreUtil.VersionMajorMinor()] = "1.3.0-next.1";
        var unresolvedImports = CollectionsUtil.NewSetFromItems("http", "commander");
        var (cachedTypingPaths, newTypingNames, filesToWatch) = AtaUtil.DiscoverTypings(
            fs,
            logger,
            new TypingsInfo
            {
                CompilerOptions = new CompilerOptions(),
                TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue },
                UnresolvedImports = unresolvedImports,
            },
            new RootedFilePath[] { (RootedFilePath)"/home/src/projects/project/app.js" },
            (RootedDirectoryPath)"/home/src/projects/project",
            cache,
            new Dictionary<string, Dictionary<string, string>>
            {
                ["node"] = config,
                ["commander"] = ProjectTestUtil.TypesRegistryConfig,
            });
        Assert.Empty(cachedTypingPaths);
        Assert.Equal(new HashSet<string> { "node", "commander" }, newTypingNames.ToHashSet());
        Assert.Equal(new RootedPath[]
        {
            (RootedPath)"/home/src/projects/project/bower_components",
            (RootedPath)"/home/src/projects/project/node_modules",
        }, filesToWatch);
    }

}

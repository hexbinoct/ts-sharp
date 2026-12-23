// Ported from TypeScript v7.1.2: tsc/internal/project/watch_test.go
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
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.DiagnosticMessages;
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

public sealed class WatchTests
{
    [Fact]
    public void GetPathComponentsForWatching()
    {
        Assert.Equal(new string[] { "/", "project" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("/project", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "C:/", "project" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("C:\\project", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "//server/share", "project", "tsconfig.json" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("//server/share/project/tsconfig.json", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "//server/share", "project", "tsconfig.json" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("\\\\server\\share\\project\\tsconfig.json", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "C:/Users" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("C:\\Users", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "C:/Users/andrew", "project" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("C:\\Users\\andrew\\project", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "/home" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("/home", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "/home/andrew", "project" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("/home/andrew/project", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "/Users" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("/Users", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "/Users/andrew" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("/Users/andrew", (RootedDirectoryPath)"")));
        Assert.Equal(new string[] { "/Users/andrew", "project" }, WatchUtil.GetPathComponentsForWatching(TsPathUtil.ToRootedDirectoryPath("/Users/andrew/project", (RootedDirectoryPath)"")));
    }

    [Fact]
    public void ResolutionLookupWatcherOmitsMacOSHomeDirectories()
    {
        foreach (var caseSensitivity in new CaseSensitivity[] { CaseSensitivity.CaseSensitive, CaseSensitivity.CaseInsensitive })
        {
            var usersDirectory = "/Users";
            if (caseSensitivity == CaseSensitivity.CaseInsensitive)
            {
                usersDirectory = "/users";
            }

            SyncMap<PathKey, RootedFilePath> files = new();
            foreach (var fileName in new RootedFilePath[]
            {
                TsPathUtil.ToRootedFilePath(usersDirectory + "/package.json", (RootedDirectoryPath)""),
                TsPathUtil.ToRootedFilePath(usersDirectory + "/andrew/package.json", (RootedDirectoryPath)""),
                TsPathUtil.ToRootedFilePath(usersDirectory + "/andrew/project/package.json", (RootedDirectoryPath)""),
                TsPathUtil.ToRootedFilePath(usersDirectory + "/andrew/other/package.json", (RootedDirectoryPath)""),
            })
            {
                files.Store(caseSensitivity.PathKey((RootedPath)fileName), fileName);
            }

            var result = WatchUtil.CreateResolutionLookupGlobMapper(
                TsPathUtil.ToRootedDirectoryPath(usersDirectory + "/andrew/project", (RootedDirectoryPath)""),
                (RootedDirectoryPath)"/lib",
                (RootedDirectoryPath)"/dev/null",
                caseSensitivity)(files);

            Assert.Equal(new string[] { usersDirectory + "/andrew/project/**/*" }, result.patternsInsideWorkspace);
            Assert.Equal(new RootedDirectoryPath[] { TsPathUtil.ToRootedDirectoryPath(usersDirectory + "/andrew/other", (RootedDirectoryPath)"") }, result.directoriesOutsideWorkspace);
            Assert.Equal(new HashSet<RootedDirectoryPath>
            {
                TsPathUtil.ToRootedDirectoryPath(usersDirectory, (RootedDirectoryPath)""),
                TsPathUtil.ToRootedDirectoryPath(usersDirectory + "/andrew", (RootedDirectoryPath)""),
            }, result.ignored);
            var watcher = WatchUtil.NewRecursiveDirectoryWatcher(result.directoriesOutsideWorkspace[0], WatchKind.Create, true);
            Assert.Equal("file://" + usersDirectory + "/andrew/other", (string)(watcher.GlobPattern.RelativePattern.BaseUri.URI));
        }
    }

    [Fact]
    public void WatchedFilesOmitsNetworkPaths()
    {
        var files = new RootedFilePath[]
        {
            (RootedFilePath)"/workspace/a.ts",
            (RootedFilePath)"/external/b.ts",
            (RootedFilePath)"//server/share/c.ts",
            (RootedFilePath)"/??/UNC/server/share/d.ts",
        };
        foreach (var test in new (RootedDirectoryPath workspace, string[] expected)[]
        {
            ((RootedDirectoryPath)"/workspace", new string[] { "/workspace/a.ts", "file:///external/**/*" }),
            ((RootedDirectoryPath)"//server/share", new string[] { "file:///external/**/*", "file:///workspace/**/*" }),
        })
        {
            var w = WatchUtil.NewWatchedFilesForPaths("test", WatchKind.Create, true, test.workspace, CaseSensitivity.CaseSensitive).Clone(files);
            var watchers = w.Watchers();
            var globs = Array.ConvertAll<FileSystemWatcher, string>([.. watchers.WorkspaceWatchers, .. watchers.OutsideWorkspaceWatchers], WatchUtil.GlobString);
            Assert.Equal(test.expected, globs);
        }
    }

    [Fact]
    public void ResolutionLookupWatcherPreservesDirectorySpelling()
    {
        var caseSensitivity = CaseSensitivity.CaseInsensitive;
        var fileName = (RootedFilePath)"/External/Dir/file.ts";
        SyncMap<PathKey, RootedFilePath> files = new();
        files.Store(caseSensitivity.PathKey((RootedPath)fileName), fileName);

        var result = WatchUtil.CreateResolutionLookupGlobMapper(
            (RootedDirectoryPath)"/workspace",
            (RootedDirectoryPath)"/lib",
            (RootedDirectoryPath)"/current",
            caseSensitivity)(files);

        Assert.Equal(new RootedDirectoryPath[]
        {
            (RootedDirectoryPath)"/External/Dir",
        }, result.directoriesOutsideWorkspace);
        var watcher = WatchUtil.NewRecursiveDirectoryWatcher(result.directoriesOutsideWorkspace[0], WatchKind.Create, true);
        Assert.Equal("file:///External/Dir", (string)(watcher.GlobPattern.RelativePattern.BaseUri.URI));
    }

    [Fact]
    public void ResolutionLookupWatcherPreservesNodeModulesSpelling()
    {
        var caseSensitivity = CaseSensitivity.CaseInsensitive;
        var fileName = (RootedFilePath)"/External/Node_Modules/pkg/index.d.ts";
        SyncMap<PathKey, RootedFilePath> files = new();
        files.Store(caseSensitivity.PathKey((RootedPath)fileName), fileName);

        var result = WatchUtil.CreateResolutionLookupGlobMapper(
            (RootedDirectoryPath)"/workspace",
            (RootedDirectoryPath)"/lib",
            (RootedDirectoryPath)"/current",
            caseSensitivity)(files);

        Assert.Equal(new string[] { "/External/Node_Modules/**/*" }, result.patternsInsideWorkspace);
    }

    [Fact]
    public void ResolutionLookupWatcherPreservesIncludedDirectorySpelling()
    {
        var caseSensitivity = CaseSensitivity.CaseInsensitive;
        SyncMap<PathKey, RootedFilePath> files = new();
        foreach (var fileName in new RootedFilePath[]
        {
            (RootedFilePath)"/Workspace/src/index.ts",
            (RootedFilePath)"/Project/src/index.ts",
            (RootedFilePath)"/Lib/lib.d.ts",
        })
        {
            files.Store(caseSensitivity.PathKey((RootedPath)fileName), fileName);
        }

        var result = WatchUtil.CreateResolutionLookupGlobMapper(
            (RootedDirectoryPath)"/Workspace",
            (RootedDirectoryPath)"/Lib",
            (RootedDirectoryPath)"/Project",
            caseSensitivity)(files);

        Assert.Equal(new string[]
        {
            "/Workspace/**/*",
            "/Project/**/*",
            "/Lib/**/*",
        }, result.patternsInsideWorkspace);
    }

    [Fact]
    public void ResolutionLookupWatcherAggregatesUsingHostCaseSensitivity()
    {
        foreach (var test in new (string name, CaseSensitivity caseSensitivity)[]
        {
            ("case sensitive", CaseSensitivity.CaseSensitive),
            ("case insensitive", CaseSensitivity.CaseInsensitive),
        })
        {
            // test.name
            {
                SyncMap<PathKey, RootedFilePath> files = new();
                foreach (var fileName in new RootedFilePath[]
                {
                    (RootedFilePath)"/External/Lib/src/a.ts",
                    (RootedFilePath)"/external/LIB/test/b.ts",
                })
                {
                    files.Store(test.caseSensitivity.PathKey((RootedPath)fileName), fileName);
                }

                var result = WatchUtil.CreateResolutionLookupGlobMapper(
                    (RootedDirectoryPath)"/Workspace",
                    (RootedDirectoryPath)"/Lib",
                    (RootedDirectoryPath)"/Project",
                    test.caseSensitivity)(files);

                if (test.caseSensitivity == CaseSensitivity.CaseSensitive)
                {
                    Assert.Equal(new RootedDirectoryPath[]
                    {
                        (RootedDirectoryPath)"/External/Lib/src",
                        (RootedDirectoryPath)"/external/LIB/test",
                    }, result.directoriesOutsideWorkspace);
                }
                else
                {
                    Assert.Single(result.directoriesOutsideWorkspace);
                    var directory = result.directoriesOutsideWorkspace[0];
                    Assert.True(directory == (RootedDirectoryPath)"/External/Lib" || directory == (RootedDirectoryPath)"/external/LIB");
                }
            }
        }
    }
}

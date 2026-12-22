// Ported from TypeScript v7.1.2: tsc/internal/execute/watchmanager/watchmanager_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using TsSharp.Core;
using TsSharp.Execute.WatchManaging;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Execute;

public sealed class WatchManagerTests
{
    private static RootedDirectoryPath d(string path) => TsPathUtil.RootedDirectoryPathFromNormalized(path);

    private static Dictionary<RootedDirectoryPath, bool> dirs(params (string path, bool recursive)[] entries)
    {
        var result = new Dictionary<RootedDirectoryPath, bool>();
        foreach (var (path, recursive) in entries)
        {
            result[d(path)] = recursive;
        }
        return result;
    }

    /// <summary>
    /// TestDirWatchSetCoverage checks the core coverage rules: a recursive watch covers itself and all descendants,
    /// while a non-recursive watch covers only itself. Ancestors and unrelated paths are never covered.
    /// </summary>
    [Fact]
    public void TestDirWatchSetCoverage()
    {
        var set = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseSensitive);
        set.Set(d("/repo/src"), true); // recursive
        set.Set(d("/repo/config"), false); // non-recursive
        set.Set(d("/repo/node_modules/a"), false); // non-recursive

        Assert.True(set.Covered(d("/repo/src"))); // exact recursive
        Assert.True(set.Covered(d("/repo/src/nested"))); // descendant of recursive
        Assert.True(set.Covered(d("/repo/src/nested/deep"))); // deep descendant of recursive
        Assert.True(set.Covered(d("/repo/config"))); // exact non-recursive
        Assert.False(set.Covered(d("/repo/config/nested"))); // descendant of non-recursive: NOT covered
        Assert.True(set.Covered(d("/repo/node_modules/a"))); // exact non-recursive
        Assert.False(set.Covered(d("/repo/node_modules/b"))); // sibling, absent
        Assert.False(set.Covered(d("/repo"))); // ancestor of watched dirs: NOT covered
        Assert.False(set.Covered(d("/other"))); // unrelated
    }

    [Fact]
    public void TestDirWatchSetCaseSensitive()
    {
        var set = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseSensitive);
        set.Set(d("/repo/node_modules/a"), false);
        set.Set(d("/repo/Src"), true);

        Assert.True(set.Covered(d("/repo/node_modules/a")));
        Assert.False(set.Covered(d("/repo/node_modules/A")), "case-sensitive FS must not cover differently-cased dir");
        Assert.True(set.Covered(d("/repo/Src/nested")), "recursive descendant with matching case is covered");
        Assert.False(set.Covered(d("/repo/src/nested")), "case-sensitive FS must not cover differently-cased descendant");
    }

    [Fact]
    public void TestDirWatchSetCaseInsensitive()
    {
        var set = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseInsensitive);
        set.Set(d("/repo/node_modules/a"), false);
        set.Set(d("/repo/Src"), true);

        Assert.True(set.Covered(d("/repo/node_modules/A")), "exact match should be case-insensitive");
        Assert.True(set.Covered(d("/REPO/NODE_MODULES/a")), "exact match should be case-insensitive across components");
        Assert.True(set.Covered(d("/repo/src/nested/deep")), "recursive containment should be case-insensitive");
    }

    [Fact]
    public void TestDirWatchSetCanonicalDedup()
    {
        var insensitive = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseInsensitive);
        insensitive.Set(d("/repo/Node_Modules/PkgName"), false);
        insensitive.Set(d("/repo/node_modules/pkgname"), false); // same dir, different casing

        var result = insensitive.Dirs();
        Assert.Single(result);
        Assert.True(result.ContainsKey(d("/repo/Node_Modules/PkgName")), "Dirs must retain the first requested spelling");

        var sensitive = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseSensitive);
        sensitive.Set(d("/repo/Node_Modules/PkgName"), false);
        sensitive.Set(d("/repo/node_modules/pkgname"), false); // distinct dirs when case-sensitive
        Assert.Equal(2, sensitive.Dirs().Count);
    }

    [Fact]
    public void TestDirWatchSetUpgradeToRecursive()
    {
        var set = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseSensitive);
        set.Set(d("/repo/src"), false);
        Assert.True(set.Covered(d("/repo/src")));
        Assert.False(set.Covered(d("/repo/src/nested")), "descendant not covered while non-recursive");

        set.Set(d("/repo/src"), true);
        Assert.True(set.Covered(d("/repo/src/nested")), "descendant covered after upgrade to recursive");
        Assert.True(set.Dirs()[d("/repo/src")]);
    }

    [Fact]
    public void TestDirWatchSetNeverDowngrades()
    {
        var set = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseSensitive);
        set.Set(d("/repo/src"), true);
        set.Set(d("/repo/src"), false);

        Assert.True(set.Dirs()[d("/repo/src")]);
        Assert.True(set.Covered(d("/repo/src/nested")), "recursive coverage retained after non-recursive Set");
    }

    [Fact]
    public void TestDirWatchSetDirs()
    {
        var set = WatchManagerUtil.NewDirWatchSet(CaseSensitivity.CaseSensitive);
        set.Set(d("/repo/a"), false);
        set.Set(d("/repo/b"), true);
        set.Set(d("/repo/a"), false); // duplicate non-recursive add is idempotent

        var result = set.Dirs();
        Assert.Equal(2, result.Count);
        Assert.False(result[d("/repo/a")]);
        Assert.True(result[d("/repo/b")]);
    }

    [Fact]
    public void TestResolveDesiredDirsShallowProject()
    {
        var existing = new HashSet<string>(StringComparer.Ordinal) { "/", "/app", "/app/src", "/srv", "/srv/app", "/home", "/home/user", "/home/user/project" };
        var wm = WatchManagerUtil.NewWatchManager(TextWriter.Null, dir => existing.Contains(dir.AsString()), CaseSensitivity.CaseSensitive);

        var resolved = wm.ResolveDesiredDirs(dirs(("/app", true), ("/app/src", false), ("/srv/app", true), ("/home/user/project", true)));

        Assert.Equal(dirs(("/app", true), ("/app/src", false), ("/srv/app", true), ("/home/user/project", true)), resolved);
    }

    [Fact]
    public void TestResolveDesiredDirsAncestorFallback()
    {
        var existing = new HashSet<string>(StringComparer.Ordinal) { "/", "/app", "/home", "/home/user", "/repo", "/repo/a", "/repo/a/b", "/repo/a/b/c" };
        var wm = WatchManagerUtil.NewWatchManager(TextWriter.Null, dir => existing.Contains(dir.AsString()), CaseSensitivity.CaseSensitive);

        var resolved = wm.ResolveDesiredDirs(dirs(
            ("/app/missing", true), // ancestor /app is too shallow
            ("/home/user/missing", true), // ancestor /home/user is too shallow
            ("/repo/a/b/c/missing/deep", true), // ancestor /repo/a/b/c is deep enough, and is never recursive
            ("/nothing/exists/anywhere", true))); // no existing ancestor except /

        Assert.Equal(dirs(("/repo/a/b/c", false)), resolved);
    }

    [Fact]
    public void TestResolveDesiredDirsSkipsNonDiskPaths()
    {
        var wm = WatchManagerUtil.NewWatchManager(TextWriter.Null, static _ => true, CaseSensitivity.CaseSensitive);

        var resolved = wm.ResolveDesiredDirs(dirs(("bundled:///libs", false), ("/app", true)));

        Assert.Equal(dirs(("/app", true)), resolved);
    }

    [Fact]
    public void TestResolveDesiredDirsDeduplicatesCaseInsensitiveAncestors()
    {
        var manager = WatchManagerUtil.NewWatchManager(TextWriter.Null, dir => StringUtil.EqualFold(dir.AsString(), "/home/repo/project/src"), CaseSensitivity.CaseInsensitive);
        var resolved = manager.ResolveDesiredDirs(dirs(("/home/Repo/Project/Src/missing/a", false), ("/home/repo/project/src/missing/b", true)));

        Assert.Single(resolved);
        foreach (var (dir, recursive) in resolved)
        {
            Assert.True(StringUtil.EqualFold(dir.AsString(), "/home/repo/project/src"));
            Assert.False(recursive);
        }
    }

    private sealed class recordingWatchBackend : WatchBackend
    {
        internal readonly List<WatchDirectoryRequest> requests = [];

        public (IGoCloser[] closers, Exception err) WatchDirectories(WatchDirectoryRequest[] requests)
        {
            this.requests.AddRange(requests);
            var closers = new IGoCloser[requests.Length];
            for (int i = 0; i < closers.Length; i++)
            {
                closers[i] = new nopCloser();
            }
            return (closers, null);
        }
    }

    private sealed class nopCloser : IGoCloser
    {
        public Exception Close() => null;
    }

    [Fact]
    public void TestReconcileWatchesIgnoresCaseOnlySpellingChanges()
    {
        var manager = WatchManagerUtil.NewWatchManager(TextWriter.Null, static _ => true, CaseSensitivity.CaseInsensitive);
        var backend = new recordingWatchBackend();
        manager.SetBackend(backend);

        Assert.Null(manager.ReconcileWatches(dirs(("/Repo", false))));
        Assert.Null(manager.ReconcileWatches(dirs(("/repo", false))));

        Assert.Single(backend.requests);
        Assert.Equal("/Repo", backend.requests[0].Dir.AsString());
    }
}

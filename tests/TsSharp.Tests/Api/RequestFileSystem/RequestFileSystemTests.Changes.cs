// Ported from TypeScript v7.1.2: tsc/internal/api/requestfilesystem/filechanges_test.go, rebase_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using TsSharp.Api;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.TrackingVfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Api;

public sealed partial class RequestFileSystemTests
{
    [Fact]
    public void RebaseFileChangesMatchLayerUpdate()
    {
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/removed/nested/file.ts"] = "removed",
                ["/replaced.ts"] = "old",
                ["/dir/old.ts"] = "old listing",
                ["/target/old.ts"] = "old target",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/alias"] = new RequestSymlink { Target = "/removed" },
                ["/link"] = new RequestSymlink { Target = "/target/old.ts" },
            },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        RequestFileSystem[] updates =
        [
            // files and tombstones
            new()
            {
                Kind = RequestFileSystem.KindLayer,
                Files = new Dictionary<string, string> { ["/replaced.ts"] = "new", ["/created.ts"] = "created" },
                RemovedPaths = ["/removed", "/missing", "/replaced.ts"],
            },
            // listings and symlinks
            new()
            {
                Kind = RequestFileSystem.KindLayer,
                Directories = new Dictionary<string, RequestDirectoryEntries> { ["/dir"] = new RequestDirectoryEntries() },
                Symlinks = new Dictionary<string, RequestSymlink> { ["/link"] = new RequestSymlink { Target = "/elsewhere" }, ["/new"] = new RequestSymlink { Target = "/host", Host = true } },
            },
        ];
        foreach (RequestFileSystem @params in updates)
        {
            RequestFS source = newRequestFileSystem(@params, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
            FileChangeSummary expected = default, actual = default;
            NewForUpdate(@params, @base, "/", ref expected);
            Rebase(source, @base, @base, ref actual);
            Assert.Equal(Changes(expected), Changes(actual));
        }
    }

    [Fact]
    public void RebaseFileChangesPreserveTombstoneCasing()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string> { ["C:/Repo/Removed/index.ts"] = "old" }, CaseSensitivity.CaseInsensitive);
        RequestFS source = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["C:/Repo/Removed"],
        }, host, "C:/Repo");
        var summary = new FileChangeSummary();
        Rebase(source, host, host, ref summary);
        Assert.True(summary.Deleted.Has((DocumentUri)"file:///c%3A/Repo/Removed"));
        Assert.Equal(1, summary.Deleted.Len());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RebaseFileChangesUnderMatchingTombstones(int preserved)
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/removed/keep.ts"] = "keep",
                ["/removed/extra/file.ts"] = "extra",
            },
            RemovedPaths = ["/removed"],
            Symlinks = new Dictionary<string, RequestSymlink> { ["/alias"] = new RequestSymlink { Target = "/removed" } },
        }, host, "/");
        var files = new Dictionary<string, string>();
        if (preserved >= 1)
        {
            files["/removed/keep.ts"] = "keep";
        }
        if (preserved == 2)
        {
            files["/removed/extra/file.ts"] = "extra";
        }
        RequestFS source = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = files,
            RemovedPaths = ["/removed"],
        }, host, "/");
        var summary = new FileChangeSummary();
        Rebase(source, @base, @base, ref summary);
        var expected = new FileChangeSummary();
        switch (preserved)
        {
            case 0:
                FileChangeSummary.Add(ref expected.Deleted, (DocumentUri)"file:///removed");
                FileChangeSummary.Add(ref expected.Deleted, (DocumentUri)"file:///alias");
                break;
            case 1:
                FileChangeSummary.Add(ref expected.Deleted, (DocumentUri)"file:///removed/extra");
                FileChangeSummary.Add(ref expected.Deleted, (DocumentUri)"file:///alias/extra");
                break;
        }
        expected.IncludesWatchChangeOutsideNodeModules = preserved != 2;
        Assert.Equal(Changes(expected), Changes(summary));
    }

    [Fact]
    public void FileChangesIncludeDirectoryTombstones()
    {
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/removed/nested/file.ts"] = "removed",
                ["/replaced.ts"] = "old",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/alias"] = new RequestSymlink { Target = "/removed" },
            },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");

        var summary = new FileChangeSummary();
        _ = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/replaced.ts"] = "new" },
            RemovedPaths = ["removed", "/missing", "/replaced.ts"],
        }, @base, "/", ref summary);
        Assert.False(summary.InvalidateAll);
        Assert.True(summary.IncludesWatchChangeOutsideNodeModules);
        Assert.Equal(2, summary.Deleted.Len());
        Assert.True(summary.Deleted.Has((DocumentUri)"file:///removed"));
        Assert.True(summary.Deleted.Has((DocumentUri)"file:///alias"));
        Assert.Equal(1, summary.Changed.Len());
        Assert.True(summary.Changed.Has((DocumentUri)"file:///replaced.ts"));
    }

    [Fact]
    public void FileChangesIncludeListingsAndSymlinks()
    {
        var @base = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/dir/old.ts"] = "old listing",
            ["/link/old.ts"] = "old target",
        }, CaseSensitivity.CaseSensitive);

        var summary = new FileChangeSummary();
        _ = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = new RequestDirectoryEntries(),
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
                ["/new"] = new RequestSymlink { Target = "/host", Host = true },
            },
        }, @base, "/", ref summary);
        Assert.False(summary.InvalidateAll);
        Assert.Equal(2, summary.Deleted.Len());
        Assert.True(summary.Deleted.Has((DocumentUri)"file:///dir"));
        Assert.True(summary.Deleted.Has((DocumentUri)"file:///link"));
        Assert.Equal(3, summary.Created.Len());
        Assert.True(summary.Created.Has((DocumentUri)"file:///dir"));
        Assert.True(summary.Created.Has((DocumentUri)"file:///link"));
        Assert.True(summary.Created.Has((DocumentUri)"file:///new"));
    }

    [Fact]
    public void FileChangesIncludeRecursiveSymlinkAliases()
    {
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/dir/file.ts"] = "old" },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/dir/link"] = new RequestSymlink { Target = "/dir" },
            },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");

        var summary = new FileChangeSummary();
        _ = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/dir/file.ts"] = "new" },
        }, @base, "/", ref summary);
        Assert.Equal(2, summary.Changed.Len());
        Assert.True(summary.Changed.Has((DocumentUri)"file:///dir/file.ts"));
        Assert.True(summary.Changed.Has((DocumentUri)"file:///dir/link/file.ts"));
        Assert.Equal(0, summary.Created.Len());
    }

    [Fact]
    public void FileChangesIncludeRootSymlinkAliases()
    {
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/file.ts"] = "old" },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/" },
            },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        (string content, bool ok) = @base.ReadFile((RootedFilePath)"/link/file.ts");
        Assert.True(ok);
        Assert.Equal("old", content);

        var summary = new FileChangeSummary();
        _ = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/file.ts"] = "new" },
        }, @base, "/", ref summary);
        Assert.Equal(2, summary.Changed.Len());
        Assert.True(summary.Changed.Has((DocumentUri)"file:///file.ts"));
        Assert.True(summary.Changed.Has((DocumentUri)"file:///link/file.ts"));
        Assert.Equal(0, summary.Created.Len());
    }


    [Theory]
    [InlineData(RequestFileSystem.KindLayer, "host")]
    [InlineData(RequestFileSystem.KindLayer, RequestFileSystem.KindLayer)]
    [InlineData(RequestFileSystem.KindLayer, RequestFileSystem.KindFull)]
    [InlineData(RequestFileSystem.KindFull, "host")]
    [InlineData(RequestFileSystem.KindFull, RequestFileSystem.KindLayer)]
    [InlineData(RequestFileSystem.KindFull, RequestFileSystem.KindFull)]
    public void RebaseDoesNotMutateInputs(string sourceKind, string targetKind)
    {
        var sourceHost = VfsTestUtil.FromMap(new Dictionary<string, string> { ["/host.ts"] = "old host" }, CaseSensitivity.CaseSensitive);
        var targetHost = VfsTestUtil.FromMap(new Dictionary<string, string> { ["/host.ts"] = "new host" }, CaseSensitivity.CaseSensitive);
        var sourceParams = new RequestFileSystem
        {
            Kind = sourceKind,
            Files = new Dictionary<string, string>
            {
                ["/dir/source.ts"] = "source",
                ["/dir/shared.ts"] = "source shared",
            },
            Symlinks = new Dictionary<string, RequestSymlink> { ["/alias.ts"] = new RequestSymlink { Target = "/dir/shared.ts" } },
            RemovedPaths = ["/dir/removed"],
        };
        RequestFS source = newRequestFileSystem(sourceParams, sourceHost, "/");
        RequestFS expectedSource = newRequestFileSystem(sourceParams, sourceHost, "/");
        IFS target = targetHost;
        IFS expectedTarget = targetHost;
        if (targetKind != "host")
        {
            var targetParams = new RequestFileSystem
            {
                Kind = targetKind,
                Files = new Dictionary<string, string>
                {
                    ["/dir/target.ts"] = "target",
                    ["/dir/shared.ts"] = "target shared",
                    ["/dir/removed/nested.ts"] = "removed",
                },
                Directories = new Dictionary<string, RequestDirectoryEntries>
                {
                    ["/dir"] = new RequestDirectoryEntries { Files = ["target.ts", "shared.ts"], Directories = ["removed"] },
                },
            };
            target = newRequestFileSystem(targetParams, targetHost, "/");
            expectedTarget = newRequestFileSystem(targetParams, targetHost, "/");
        }
        var fileChanges = new FileChangeSummary();
        var rebased = Rebase(source, target, target, ref fileChanges);
        Assert.NotSame(source, rebased);
        Assert.NotSame(target, rebased);
        (string content, bool ok) = rebased.ReadFile((RootedFilePath)"/alias.ts");
        Assert.True(ok);
        Assert.Equal("source shared", content);
        (_, ok) = rebased.ReadFile((RootedFilePath)"/dir/removed/nested.ts");
        Assert.False(ok);
        Assert.True(rebased.FileExists((RootedFilePath)"/dir/source.ts"));
        Assert.Equal(sourceKind == RequestFileSystem.KindLayer && targetKind != "host", rebased.FileExists((RootedFilePath)"/dir/target.ts"));
        _ = rebased.GetAccessibleEntries((RootedDirectoryPath)"/dir");
        var second = Rebase(source, source, source, ref fileChanges);
        Assert.NotSame(source, second);
        _ = second.GetAccessibleEntries((RootedDirectoryPath)"/dir");
        Assert.Equal(Dump(expectedSource), Dump(source));
        Assert.Equal(Dump(expectedTarget), Dump(target));
    }

    private static IFS Rebase(IFS source, IFS target, IFS targetContents, ref FileChangeSummary summary) => RequestFS.Rebase(source, target, targetContents, ref summary);

    private static string Changes(FileChangeSummary s)
    {
        return $"changed {Set(s.Changed)} created {Set(s.Created)} deleted {Set(s.Deleted)} disk {Set(s.DiskChanged)} all {s.InvalidateAll} outside {s.IncludesWatchChangeOutsideNodeModules}";
        static string Set(Set<DocumentUri>? set) => set.Len() == 0 ? "[]" : "[" + string.Join(", ", set.Keys()!.Select(u => (string)u).Order(StringComparer.Ordinal)) + "]";
    }

    private static string Dump(IFS fs)
    {
        if (fs is not RequestFS request) return "";
        return request.isFull + Node(request.paths);
        static string Node(RequestPathNode node) =>
            $"\n{node.Path} {node.Fallback} {node.FallbackPath} {node.HasSymlinks} {Entry(node.Entry)}" + string.Concat(node.Children.Select(Node).Order(StringComparer.Ordinal));
        static string Entry(RequestEntry? entry) => entry switch
        {
            RequestFile file => $"file {file.FileName} {file.Content}",
            RequestLink link => $"link {link.LinkName} {link.Target} {link.Host}",
            RequestDirectory directory => $"directory {directory.DirectoryName}" + (directory.Listing is { } l ? $" [{string.Join(' ', l.Files)}] [{string.Join(' ', l.Directories)}]" : ""),
            _ => "",
        };
    }
}

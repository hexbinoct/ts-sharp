// Ported from TypeScript v7.1.2: tsc/internal/api/requestfilesystem/pathtree_test.go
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
    public void RequestPathTreeChildOverridesInheritedMissing()
    {
        var @base = new RequestPathNode("");
        @base.Ensure((PathKey)"/dir").Fallback = RequestFallback.Missing;
        var layer = new RequestPathNode("");
        layer.Ensure((PathKey)"/dir/pkg").Entry = new RequestLink((RootedPath)"/dir/pkg", (RootedPath)"/target", host: false);
        var compacted = RequestPathNode.Compose(@base, layer, RequestFallback.Allowed, CaseSensitivity.CaseSensitive)!;
        (_, RequestFallback fallback) = compacted.Lookup((PathKey)"/dir/pkg/file.ts");
        Assert.Equal(RequestFallback.Allowed, fallback);
        (_, fallback) = compacted.Lookup((PathKey)"/dir/other.ts");
        Assert.Equal(RequestFallback.Missing, fallback);
        (_, fallback) = @base.Lookup((PathKey)"/dir/pkg/file.ts");
        Assert.Equal(RequestFallback.Missing, fallback);
    }

    [Fact]
    public void RequestPathTreeSameLayerMissingBlocksSymlink()
    {
        var layer = new RequestPathNode("");
        layer.Ensure((PathKey)"/dir").Fallback = RequestFallback.Missing;
        layer.Ensure((PathKey)"/dir/pkg").Entry = new RequestLink((RootedPath)"/dir/pkg", (RootedPath)"/target", host: false);
        var compacted = RequestPathNode.Compose(new RequestPathNode(""), layer, RequestFallback.Allowed, CaseSensitivity.CaseSensitive)!;
        (_, RequestFallback fallback) = compacted.Lookup((PathKey)"/dir/pkg/file.ts");
        Assert.Equal(RequestFallback.Missing, fallback);
    }

    [Fact]
    public void RequestPathTreeDirectoryPreservesInheritedMissing()
    {
        var @base = new RequestPathNode("");
        @base.Ensure((PathKey)"/dir").Fallback = RequestFallback.Missing;
        var layer = new RequestPathNode("");
        layer.Ensure((PathKey)"/dir/new").Entry = new RequestDirectory((RootedDirectoryPath)"/dir/new");
        var compacted = RequestPathNode.Compose(@base, layer, RequestFallback.Allowed, CaseSensitivity.CaseSensitive)!;
        (RequestPathNode? node, RequestFallback fallback) = compacted.Lookup((PathKey)"/dir/new");
        RequestDirectory directory = Assert.IsType<RequestDirectory>(node!.Entry);
        Assert.Equal("/dir/new", directory.DirectoryName.AsString());
        Assert.Equal(RequestFallback.Missing, fallback);
        (_, fallback) = compacted.Lookup((PathKey)"/dir/new/old.ts");
        Assert.Equal(RequestFallback.Missing, fallback);
    }

    [Fact]
    public void RequestPathTreeFileReplacesSubtree()
    {
        var @base = new RequestPathNode("");
        @base.Ensure((PathKey)"/dir").Entry = new RequestDirectory((RootedDirectoryPath)"/dir", new Entries { Files = ["old.ts"] });
        @base.Ensure((PathKey)"/dir/old.ts").Entry = new RequestFile((RootedFilePath)"/dir/old.ts", "old");
        var layer = new RequestPathNode("");
        layer.Ensure((PathKey)"/dir").Entry = new RequestFile((RootedFilePath)"/dir", "new");
        var compacted = RequestPathNode.Compose(@base, layer, RequestFallback.Allowed, CaseSensitivity.CaseSensitive)!;
        (RequestPathNode? node, _) = compacted.Lookup((PathKey)"/dir");
        RequestFile file = Assert.IsType<RequestFile>(node!.Entry);
        Assert.Equal("new", file.Content);
        Assert.Empty(node!.Children);
        Assert.True(compacted.ContainsFileAncestor((PathKey)"/dir/old.ts"));
        (RequestPathNode? previous, _) = @base.Lookup((PathKey)"/dir/old.ts");
        RequestFile previousFile = Assert.IsType<RequestFile>(previous!.Entry);
        Assert.Equal("old", previousFile.Content);
    }

    [Fact]
    public void RequestPathTreeListingReplacementDoesNotRemoveFiles()
    {
        var host = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive));
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/dir/retained.ts"] = "retained" },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = new RequestDirectoryEntries { Files = ["retained.ts"] },
            },
        }, host, "/");
        RequestFS compacted = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = new RequestDirectoryEntries { Files = [], Directories = [] },
            },
        }, @base, "/");
        (string content, bool ok) = compacted.ReadFile((RootedFilePath)"/dir/retained.ts");
        Assert.True(ok);
        Assert.Equal("retained", content);
        Assert.Equal([], compacted.GetAccessibleEntries((RootedDirectoryPath)"/dir").Files);
        Assert.Equal(["retained.ts"], @base.GetAccessibleEntries((RootedDirectoryPath)"/dir").Files);
        verifyCompactionWithoutHostReads(compacted, host, ["/dir", "/dir/retained.ts"]);
    }

    [Fact]
    public void RequestPathTreeCompositionPreservesListingSnapshots()
    {
        var @base = new RequestPathNode("");
        @base.Ensure((PathKey)"/dir").Entry = new RequestDirectory((RootedDirectoryPath)"/dir", new Entries { Files = ["OLD.ts"] });
        @base.Ensure((PathKey)"/dir/old.ts").Entry = new RequestFile((RootedFilePath)"/dir/OLD.ts", "");
        var layer = new RequestPathNode("");
        layer.Ensure((PathKey)"/dir/old.ts").Fallback = RequestFallback.Missing;
        layer.Ensure((PathKey)"/dir/new.ts").Entry = new RequestFile((RootedFilePath)"/dir/new.ts", "");
        var compacted = RequestPathNode.Compose(@base, layer, RequestFallback.Allowed, CaseSensitivity.CaseInsensitive)!;
        (RequestPathNode? node, _) = compacted.Lookup((PathKey)"/dir");
        RequestDirectory directory = Assert.IsType<RequestDirectory>(node!.Entry);
        Assert.Equal(["new.ts"], directory.Listing!.Value.Files);
        (RequestPathNode? previous, _) = @base.Lookup((PathKey)"/dir");
        RequestDirectory previousDirectory = Assert.IsType<RequestDirectory>(previous!.Entry);
        Assert.Equal(["OLD.ts"], previousDirectory.Listing!.Value.Files);
        var next = RequestPathNode.Compose(compacted, new RequestPathNode(""), RequestFallback.Allowed, CaseSensitivity.CaseInsensitive)!;
        (RequestPathNode? nextNode, _) = next.Lookup((PathKey)"/dir");
        Assert.Same(node, nextNode);
    }

    [Fact]
    public void RequestPathTreeFileTakesPrecedenceOverSameLayerSymlink()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/item"] = "file",
                ["/target/file.ts"] = "target",
            },
            Symlinks = new Dictionary<string, RequestSymlink> { ["/item"] = new RequestSymlink { Target = "/target" } },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        (string content, bool ok) = fileSystem.ReadFile((RootedFilePath)"/item");
        Assert.True(ok);
        Assert.Equal("file", content);
        Assert.False(fileSystem.DirectoryExists((RootedDirectoryPath)"/item"));
        Assert.Equal("/item", fileSystem.Realpath((RootedPath)"/item").AsString());
        (RequestPathNode? node, _) = fileSystem.paths.Lookup((PathKey)"/item");
        Assert.IsType<RequestFile>(node!.Entry);
        Assert.False(fileSystem.paths.HasSymlinks);
        Assert.Equal(["item"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/").Files);
    }

    [Fact]
    public void RequestPathTreeDirectoryTakesPrecedenceOverSameLayerSymlink()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/item/child.ts"] = "child",
                ["/target.ts"] = "target",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries> { ["/item"] = new RequestDirectoryEntries { Files = ["child.ts"] } },
            Symlinks = new Dictionary<string, RequestSymlink> { ["/item"] = new RequestSymlink { Target = "/target.ts" } },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        Assert.True(fileSystem.DirectoryExists((RootedDirectoryPath)"/item"));
        Assert.False(fileSystem.FileExists((RootedFilePath)"/item"));
        Assert.Equal("/item", fileSystem.Realpath((RootedPath)"/item").AsString());
        (string content, bool ok) = fileSystem.ReadFile((RootedFilePath)"/item/child.ts");
        Assert.True(ok);
        Assert.Equal("child", content);
        (RequestPathNode? node, _) = fileSystem.paths.Lookup((PathKey)"/item");
        Assert.IsType<RequestDirectory>(node!.Entry);
        Assert.False(fileSystem.paths.HasSymlinks);
        Assert.Equal(["child.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/item").Files);
    }

    [Fact]
    public void RequestPathTreeSymlinkTakesPrecedenceOverListingHint()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/target/file.ts"] = "target" },
            Directories = new Dictionary<string, RequestDirectoryEntries> { ["/links"] = new RequestDirectoryEntries { Directories = ["pkg"] } },
            Symlinks = new Dictionary<string, RequestSymlink> { ["/links/pkg"] = new RequestSymlink { Target = "/target" } },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        (RequestPathNode? node, _) = fileSystem.paths.Lookup((PathKey)"/links/pkg");
        Assert.IsType<RequestLink>(node!.Entry);
        Assert.True(fileSystem.paths.HasSymlinks);
        (string content, bool ok) = fileSystem.ReadFile((RootedFilePath)"/links/pkg/file.ts");
        Assert.True(ok);
        Assert.Equal("target", content);
        Assert.Equal("/target", fileSystem.Realpath((RootedPath)"/links/pkg").AsString());
        Entries links = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/links");
        Assert.Empty(links.Files);
        Assert.Equal(["pkg"], links.Directories);
        Assert.Equal(["pkg"], links.Symlinks!);
    }

    [Fact]
    public void RequestPathTreeFileTakesPrecedenceOverSameLayerDirectory()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/item"] = "file" },
            Directories = new Dictionary<string, RequestDirectoryEntries> { ["/item"] = new RequestDirectoryEntries { Files = ["listed.ts"] } },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        (RequestPathNode? node, _) = fileSystem.paths.Lookup((PathKey)"/item");
        Assert.IsType<RequestFile>(node!.Entry);
        (string content, bool ok) = fileSystem.ReadFile((RootedFilePath)"/item");
        Assert.True(ok);
        Assert.Equal("file", content);
        Assert.False(fileSystem.DirectoryExists((RootedDirectoryPath)"/item"));
        Assert.Empty(fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/item").Files);
    }

    [Fact]
    public void RequestPathTreeFileProvidesStatAndDirEntry()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/dir/file.ts"] = "file content" },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        (RequestPathNode? node, _) = fileSystem.paths.Lookup((PathKey)"/dir/file.ts");
        var info = fileSystem.Stat((RootedPath)"/dir/file.ts");
        Assert.NotNull(info);
        Assert.Equal("file.ts", info.Name);
        Assert.Equal("file content".Length, info.Size);
        Assert.Equal((FileMode)0b100_100_100, info.Mode);
        Assert.False(info.IsDir);
        Assert.Equal(default, info.ModTime);
        Assert.Null(info.Sys);
        Assert.Same(node!.Entry, info);
    }

    [Fact]
    public void RequestPathTreeDirectoryProvidesStatAndDirEntry()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Directories = new Dictionary<string, RequestDirectoryEntries> { ["/dir"] = new RequestDirectoryEntries() },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        (RequestPathNode? node, _) = fileSystem.paths.Lookup((PathKey)"/dir");
        var info = fileSystem.Stat((RootedPath)"/dir");
        Assert.NotNull(info);
        Assert.Equal("dir", info.Name);
        Assert.Equal(0, info.Size);
        Assert.Equal(FileMode.ModeDir | (FileMode)0b101_101_101, info.Mode);
        Assert.True(info.IsDir);
        Assert.Equal(default, info.ModTime);
        Assert.Null(info.Sys);
        Assert.Same(node!.Entry, info);
    }

    [Fact]
    public void RequestPathTreeSymlinkReportsTargetMetadata()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/target/file.ts"] = "target content" },
            Symlinks = new Dictionary<string, RequestSymlink> { ["/link.ts"] = new RequestSymlink { Target = "/target/file.ts" } },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");
        var info = fileSystem.Stat((RootedPath)"/target/file.ts");
        Assert.Same(info, fileSystem.Stat((RootedPath)"/link.ts"));
    }

    [Fact]
    public void RequestPathTreeStatPreservesHostMetadata()
    {
        var hostFS = VfsTestUtil.FromMap(new Dictionary<string, string> { ["/host.ts"] = "host content" }, CaseSensitivity.CaseSensitive);
        var modified = new DateTime(2026, 9, 9, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(hostFS.Chtimes((RootedPath)"/host.ts", modified, modified));
        var info = hostFS.Stat((RootedPath)"/host.ts");
        var host = new HostWithMetadata(hostFS, info);
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
        }, host, "/");
        Assert.Same(info, fileSystem.Stat((RootedPath)"/host.ts"));
        var entryInfo = fileSystem.Stat((RootedPath)"/host.ts");
        Assert.Equal(modified, entryInfo!.ModTime);
        Assert.Equal("host content".Length, entryInfo.Size);
    }

    [Fact]
    public void RequestPathTreeStatSupportsExistenceOnlyHost()
    {
        var host = new HostWithMetadata(VfsTestUtil.FromMap(new Dictionary<string, string> { ["/dir/file.ts"] = "host content" }, CaseSensitivity.CaseSensitive), null);
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, host, "/");
        var fileInfo = fileSystem.Stat((RootedPath)"/dir/file.ts");
        Assert.NotNull(fileInfo);
        Assert.Equal("file.ts", fileInfo.Name);
        Assert.Equal(0, fileInfo.Size);
        Assert.Equal((FileMode)0b100_100_100, fileInfo.Mode);
        Assert.False(fileInfo.IsDir);
        var directoryInfo = fileSystem.Stat((RootedPath)"/dir");
        Assert.NotNull(directoryInfo);
        Assert.Equal("dir", directoryInfo.Name);
        Assert.Equal(FileMode.ModeDir | (FileMode)0b101_101_101, directoryInfo.Mode);
        Assert.True(directoryInfo.IsDir);
        Assert.Null(fileSystem.Stat((RootedPath)"/missing"));
    }

    private sealed class HostWithMetadata(IFS inner, IFileInfo? info) : IFS
    {
        public IFileInfo? Stat(RootedPath path) => info;
        public CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();
        public bool FileExists(RootedFilePath path) => inner.FileExists(path);
        public (string contents, bool ok) ReadFile(RootedFilePath path) => inner.ReadFile(path);
        public Exception? WriteFile(RootedFilePath path, string data) => inner.WriteFile(path, data);
        public Exception? AppendFile(RootedFilePath path, string data) => inner.AppendFile(path, data);
        public Exception? Remove(RootedPath path) => inner.Remove(path);
        public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => inner.Chtimes(path, aTime, mTime);
        public bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);
        public Entries GetAccessibleEntries(RootedDirectoryPath path) => inner.GetAccessibleEntries(path);
        public RootedPath Realpath(RootedPath path) => inner.Realpath(path);
    }
}

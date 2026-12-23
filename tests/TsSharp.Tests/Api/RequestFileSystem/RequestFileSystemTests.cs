// Ported from TypeScript v7.1.2: tsc/internal/api/requestfilesystem/requestfilesystem_test.go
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
    public void RequestFileSystemExpandDiskChangedAliases()
    {
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/packages/pkg/package.json"] = "{\"name\":\"pkg\"}",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/project/node_modules/pkg"] = new RequestSymlink { Target = "../../../packages/pkg" },
            },
        }, VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive), "/");

        var change = new FileChangeSummary();
        FileChangeSummary.Add(ref change.DiskChanged, (DocumentUri)"file:///packages/pkg/package.json");
        var expanded = fileSystem.ExpandFileChanges(change);

        Assert.True(expanded.DiskChanged.Has((DocumentUri)"file:///packages/pkg/package.json"));
        Assert.True(expanded.DiskChanged.Has((DocumentUri)"file:///project/node_modules/pkg/package.json"));
    }

    [Fact]
    public void InitializeForUpdate_filesystem_layers_eagerly_compact_a_request_filesystem_base()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        var fileChanges = new FileChangeSummary();
        IFS @base = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/base.ts"] = "base" },
        }, host, "/", ref fileChanges);

        IFS layered = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/layered.ts"] = "layered" },
        }, @base, "/", ref fileChanges);
        var requestFileSystem = Assert.IsType<RequestFS>(layered);
        Assert.Same(host, requestFileSystem.BaseFileSystem());
        Assert.True(requestFileSystem.isFull);
        Assert.True(layered.FileExists((RootedFilePath)"/base.ts"));
        Assert.True(layered.FileExists((RootedFilePath)"/layered.ts"));
    }

    [Fact]
    public void InitializeForUpdate_filesystem_layers_over_a_host_backed_snapshot()
    {
        var host = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/dir/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive));
        var fileChanges = new FileChangeSummary();
        IFS fileSystem = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/dir/cached.ts"] = "cached" },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = new RequestDirectoryEntries { Files = ["cached.ts"], Directories = [] },
            },
        }, host, "/", ref fileChanges);
        // Change generation may inspect the old directory; reading the supplied
        // complete listing itself must not fall back to the host.
        host.SeenFiles.Delete((RootedPath)"/dir");
        Assert.Equal(["cached.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/dir").Files);
        Assert.False(host.SeenFiles.Has((RootedPath)"/dir"));
    }

    [Fact]
    public void InitializeForUpdate_memory_starts_a_new_chain()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive);

        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/base.ts"] = "base" },
        }, host, "/");

        var fileChanges = new FileChangeSummary();
        IFS fileSystem = NewForUpdate(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string> { ["/replacement.ts"] = "replacement" },
        }, @base, "/", ref fileChanges);
        var requestFileSystem = Assert.IsType<RequestFS>(fileSystem);
        Assert.Same(host, requestFileSystem.BaseFileSystem());
        Assert.IsNotType<RequestFS>(requestFileSystem.BaseFileSystem());
    }

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsFullExplicitReplacement() => testCompleteDirectoryListing(RequestFileSystem.KindFull, true, new RequestDirectoryEntries { Files = ["replacement.ts"], Directories = ["replacement-dir"] });

    [Fact]
    public void RequestFileSystemPreservesExplicitDirectoryOrder()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/src/index.ts"] = "",
                ["/src/foo.ts"] = "",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/src"] = new RequestDirectoryEntries { Files = ["index.ts", "foo.ts"] },
            },
        }, host, "/");
        Assert.Equal(["index.ts", "foo.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/src").Files);
    }

    [Fact]
    public void RequestFileSystemDerivesDirectoryListingsWithHostCaseSensitivity()
    {
        var @params = new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["C:/Repo/upper.ts"] = "upper",
                ["c:/repo/lower.ts"] = "lower",
            },
        };

        var caseInsensitive = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive);
        RequestFS fileSystem = newRequestFileSystem(@params, caseInsensitive, "C:/Workspace");
        Assert.Equal(["lower.ts", "upper.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"C:/REPO").Files);
        Assert.Equal(["Repo", "Workspace"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"C:/").Directories);

        var caseSensitive = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        fileSystem = newRequestFileSystem(@params, caseSensitive, "C:/Workspace");
        Assert.Equal(["upper.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"C:/Repo").Files);
        Assert.Equal(["lower.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"c:/repo").Files);
    }

    [Fact]
    public void RequestFileSystemOverlaysDoesNotReadFileHandles()
    {
        (TsSharp.Projects.Session session, _) = ProjectTestUtil.Setup(new Dictionary<string, object> { ["/index.ts"] = "host" });
        using var _s = GoTest.defer(session.Close);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///index.ts", 1, "overlay", LanguageKind.TypeScript);

        var @base = new CountingLayeredFileSystem((LayeredFileSystem)session.FS());
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/index.ts"],
        }, @base, "/");
        @base.GetFileCalls = 0;

        Assert.Empty(fileSystem.Overlays());
        Assert.Equal(0, @base.GetFileCalls);
    }

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsFullExplicitEmpty() => testCompleteDirectoryListing(RequestFileSystem.KindFull, true, new RequestDirectoryEntries { Files = [], Directories = [] });

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsFullDerivedReplacement() => testCompleteDirectoryListing(RequestFileSystem.KindFull, false, new RequestDirectoryEntries { Files = ["replacement.ts"], Directories = ["replacement-dir"] });

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsFullDerivedEmpty() => testCompleteDirectoryListing(RequestFileSystem.KindFull, false, new RequestDirectoryEntries { Files = [], Directories = [] });

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsLayerExplicitReplacement() => testCompleteDirectoryListing(RequestFileSystem.KindLayer, true, new RequestDirectoryEntries { Files = ["replacement.ts"], Directories = ["replacement-dir"] });

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsLayerExplicitEmpty() => testCompleteDirectoryListing(RequestFileSystem.KindLayer, true, new RequestDirectoryEntries { Files = [], Directories = [] });

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsLayerDerivedReplacement() => testCompleteDirectoryListing(RequestFileSystem.KindLayer, false, new RequestDirectoryEntries { Files = ["replacement.ts"], Directories = ["replacement-dir"] });

    [Fact]
    public void RequestFileSystemCompleteDirectoryListingsLayerDerivedEmpty() => testCompleteDirectoryListing(RequestFileSystem.KindLayer, false, new RequestDirectoryEntries { Files = [], Directories = [] });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullRequestSealedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, caseSensitive = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullRequestSealedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, caseSensitive = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullRequestSealedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, caseSensitive = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullRequestRemovedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, caseSensitive = true, remove = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullRequestRemovedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, caseSensitive = true, remove = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullRequestRemovedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, caseSensitive = true, remove = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullHostSealedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, hostTarget = true, caseSensitive = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullHostSealedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, hostTarget = true, caseSensitive = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullHostSealedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, hostTarget = true, caseSensitive = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullHostRemovedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, hostTarget = true, caseSensitive = true, remove = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullHostRemovedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, hostTarget = true, caseSensitive = true, remove = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryFullHostRemovedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindFull, hostTarget = true, caseSensitive = true, remove = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerFallbackSealedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, caseSensitive = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerFallbackSealedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, caseSensitive = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerFallbackSealedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, caseSensitive = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerFallbackRemovedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, caseSensitive = true, remove = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerFallbackRemovedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, caseSensitive = true, remove = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerFallbackRemovedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, caseSensitive = true, remove = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerHostInsensitiveSealedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, hostTarget = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerHostInsensitiveSealedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, hostTarget = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerHostInsensitiveSealedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, hostTarget = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerHostInsensitiveRemovedSame() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, hostTarget = true, remove = true, linkPath = "/dir/removed" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerHostInsensitiveRemovedParent() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, hostTarget = true, remove = true, linkPath = "/dir" });

    [Fact]
    public void RequestFileSystemSymlinkReplacesDirectoryLayerHostInsensitiveRemovedChild() => testSymlinkReplacesDirectory(new symlinkReplacementOptions { kind = RequestFileSystem.KindLayer, hostTarget = true, remove = true, linkPath = "/dir/removed/child" });

    [Fact]
    public void RequestFileSystemFileOverridesParentTombstone() => testObjectOverridesTombstone("file", false, "/dir");

    [Fact]
    public void RequestFileSystemFileOverridesSameTombstone() => testObjectOverridesTombstone("file", false, "/dir/removed");

    [Fact]
    public void RequestFileSystemFileOverridesChildTombstone() => testObjectOverridesTombstone("file", false, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemFileOverridesParentTombstoneInheritedLink() => testObjectOverridesTombstone("file", true, "/dir");

    [Fact]
    public void RequestFileSystemFileOverridesSameTombstoneInheritedLink() => testObjectOverridesTombstone("file", true, "/dir/removed");

    [Fact]
    public void RequestFileSystemFileOverridesChildTombstoneInheritedLink() => testObjectOverridesTombstone("file", true, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemDirectoryOverridesParentTombstone() => testObjectOverridesTombstone("directory", false, "/dir");

    [Fact]
    public void RequestFileSystemDirectoryOverridesSameTombstone() => testObjectOverridesTombstone("directory", false, "/dir/removed");

    [Fact]
    public void RequestFileSystemDirectoryOverridesChildTombstone() => testObjectOverridesTombstone("directory", false, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemDirectoryOverridesParentTombstoneInheritedLink() => testObjectOverridesTombstone("directory", true, "/dir");

    [Fact]
    public void RequestFileSystemDirectoryOverridesSameTombstoneInheritedLink() => testObjectOverridesTombstone("directory", true, "/dir/removed");

    [Fact]
    public void RequestFileSystemDirectoryOverridesChildTombstoneInheritedLink() => testObjectOverridesTombstone("directory", true, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemSymlinkOverridesParentTombstone() => testObjectOverridesTombstone("symlink", false, "/dir");

    [Fact]
    public void RequestFileSystemSymlinkOverridesSameTombstone() => testObjectOverridesTombstone("symlink", false, "/dir/removed");

    [Fact]
    public void RequestFileSystemSymlinkOverridesChildTombstone() => testObjectOverridesTombstone("symlink", false, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemSymlinkOverridesParentTombstoneInheritedLink() => testObjectOverridesTombstone("symlink", true, "/dir");

    [Fact]
    public void RequestFileSystemSymlinkOverridesSameTombstoneInheritedLink() => testObjectOverridesTombstone("symlink", true, "/dir/removed");

    [Fact]
    public void RequestFileSystemSymlinkOverridesChildTombstoneInheritedLink() => testObjectOverridesTombstone("symlink", true, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemFileSymlinkOverridesParentTombstone() => testObjectOverridesTombstone("file-symlink", false, "/dir");

    [Fact]
    public void RequestFileSystemFileSymlinkOverridesSameTombstone() => testObjectOverridesTombstone("file-symlink", false, "/dir/removed");

    [Fact]
    public void RequestFileSystemFileSymlinkOverridesChildTombstone() => testObjectOverridesTombstone("file-symlink", false, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemFileSymlinkOverridesParentTombstoneInheritedLink() => testObjectOverridesTombstone("file-symlink", true, "/dir");

    [Fact]
    public void RequestFileSystemFileSymlinkOverridesSameTombstoneInheritedLink() => testObjectOverridesTombstone("file-symlink", true, "/dir/removed");

    [Fact]
    public void RequestFileSystemFileSymlinkOverridesChildTombstoneInheritedLink() => testObjectOverridesTombstone("file-symlink", true, "/dir/removed/child");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentFullAliasDirectoryRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindFull, "/dir/blocked");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentFullAliasFileRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindFull, "/dir/blocked/gone.ts");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentFullTargetDirectoryRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindFull, "/target/blocked");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentFullTargetFileRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindFull, "/target/blocked/gone.ts");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentLayerAliasDirectoryRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindLayer, "/dir/blocked");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentLayerAliasFileRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindLayer, "/dir/blocked/gone.ts");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentLayerTargetDirectoryRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindLayer, "/target/blocked");

    [Fact]
    public void RequestFileSystemReplacementPreservesCurrentLayerTargetFileRemoval() => testReplacementPreservesCurrentRemoval(RequestFileSystem.KindLayer, "/target/blocked/gone.ts");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestAncestorStandalone() => testSameLayerRemoval(false, "/links", "standalone");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestAncestorLayered() => testSameLayerRemoval(false, "/links", "layered");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestAncestorCompacted() => testSameLayerRemoval(false, "/links", "compacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestAncestorRecompacted() => testSameLayerRemoval(false, "/links", "recompacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestAncestorCompactedInput() => testSameLayerRemoval(false, "/links", "compacted-input");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestLinkStandalone() => testSameLayerRemoval(false, "/links/pkg", "standalone");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestLinkLayered() => testSameLayerRemoval(false, "/links/pkg", "layered");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestLinkCompacted() => testSameLayerRemoval(false, "/links/pkg", "compacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestLinkRecompacted() => testSameLayerRemoval(false, "/links/pkg", "recompacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestLinkCompactedInput() => testSameLayerRemoval(false, "/links/pkg", "compacted-input");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestDescendantStandalone() => testSameLayerRemoval(false, "/links/pkg/file.ts", "standalone");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestDescendantLayered() => testSameLayerRemoval(false, "/links/pkg/file.ts", "layered");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestDescendantCompacted() => testSameLayerRemoval(false, "/links/pkg/file.ts", "compacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestDescendantRecompacted() => testSameLayerRemoval(false, "/links/pkg/file.ts", "recompacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalRequestDescendantCompactedInput() => testSameLayerRemoval(false, "/links/pkg/file.ts", "compacted-input");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostAncestorStandalone() => testSameLayerRemoval(true, "/links", "standalone");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostAncestorLayered() => testSameLayerRemoval(true, "/links", "layered");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostAncestorCompacted() => testSameLayerRemoval(true, "/links", "compacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostAncestorRecompacted() => testSameLayerRemoval(true, "/links", "recompacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostAncestorCompactedInput() => testSameLayerRemoval(true, "/links", "compacted-input");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostLinkStandalone() => testSameLayerRemoval(true, "/links/pkg", "standalone");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostLinkLayered() => testSameLayerRemoval(true, "/links/pkg", "layered");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostLinkCompacted() => testSameLayerRemoval(true, "/links/pkg", "compacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostLinkRecompacted() => testSameLayerRemoval(true, "/links/pkg", "recompacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostLinkCompactedInput() => testSameLayerRemoval(true, "/links/pkg", "compacted-input");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostDescendantStandalone() => testSameLayerRemoval(true, "/links/pkg/file.ts", "standalone");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostDescendantLayered() => testSameLayerRemoval(true, "/links/pkg/file.ts", "layered");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostDescendantCompacted() => testSameLayerRemoval(true, "/links/pkg/file.ts", "compacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostDescendantRecompacted() => testSameLayerRemoval(true, "/links/pkg/file.ts", "recompacted");

    [Fact]
    public void RequestFileSystemSameLayerRemovalHostDescendantCompactedInput() => testSameLayerRemoval(true, "/links/pkg/file.ts", "compacted-input");

    [Fact]
    public void RequestFileSystemRemovalExceptionsRequest() => testRemovalExceptions(false, false);

    [Fact]
    public void RequestFileSystemRemovalExceptionsRequestRemovedAgain() => testRemovalExceptions(false, true);

    [Fact]
    public void RequestFileSystemRemovalExceptionsHost() => testRemovalExceptions(true, false);

    [Fact]
    public void RequestFileSystemRemovalExceptionsHostRemovedAgain() => testRemovalExceptions(true, true);

    [Fact]
    public void RequestFileSystem_compaction_preserves_host_fallback()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive);

        RequestFS baseFS = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
        }, host, "/");
        var @base = baseFS;
        Assert.NotNull(@base);
        Assert.Same(host, @base.BaseFileSystem());
        Assert.False(@base.FileExists((RootedFilePath)"/created-after-base.ts"));
        Assert.Null(host.WriteFile((RootedFilePath)"/created-after-base.ts", "created"));

        RequestFS layeredFS = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/layered.ts"] = "layered" },
        }, baseFS, "/");
        var layered = layeredFS;
        Assert.NotNull(layered);
        Assert.Same(host, layered.BaseFileSystem());
        Assert.True(layered.FileExists((RootedFilePath)"/created-after-base.ts"));
        Assert.Null(host.Remove((RootedPath)"/created-after-base.ts"));

        Assert.Same(host, layered.BaseFileSystem());
        Assert.False(layered.FileExists((RootedFilePath)"/created-after-base.ts"));
        (string contents, bool ok) = layered.ReadFile((RootedFilePath)"/host.ts");
        Assert.True(ok);
        Assert.Equal("host", contents);
    }

    [Fact]
    public void RequestFileSystem_memory_is_total_and_never_falls_back()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/src/index.ts"] = "memory",
            },
        }, @base, "/");

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"/src/index.ts");
        Assert.True(ok);
        Assert.Equal("memory", contents);
        Assert.True(fileSystem.FileExists((RootedFilePath)"/src/index.ts"));
        Assert.True(fileSystem.DirectoryExists((RootedDirectoryPath)"/src"));
        Assert.Equal(["index.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/src").Files);

        (_, ok) = fileSystem.ReadFile((RootedFilePath)"/host.ts");
        Assert.False(ok);
        Assert.False(fileSystem.FileExists((RootedFilePath)"/host.ts"));
        Assert.False(@base.SeenFiles.Has((RootedPath)"/host.ts"));
    }

    [Fact]
    public void RequestFileSystem_cache_hits_bypass_the_host_and_misses_fall_back()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/fallback.ts"] = "fallback",
        }, CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/cached/index.ts"] = "cached",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/cached"] = new RequestDirectoryEntries { Files = ["index.ts"], Directories = [] },
            },
        }, @base, "/");
        foreach (var seen in @base.SeenFiles.Keys())
        {
            @base.SeenFiles.Delete(seen);
        }

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"/cached/index.ts");
        Assert.True(ok);
        Assert.Equal("cached", contents);
        Assert.True(fileSystem.FileExists((RootedFilePath)"/cached/index.ts"));
        Assert.True(fileSystem.DirectoryExists((RootedDirectoryPath)"/cached"));
        Assert.Equal(["index.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/cached").Files);
        Assert.False(@base.SeenFiles.Has((RootedPath)"/cached/index.ts"));
        Assert.False(@base.SeenFiles.Has((RootedPath)"/cached"));

        (contents, ok) = fileSystem.ReadFile((RootedFilePath)"/fallback.ts");
        Assert.True(ok);
        Assert.Equal("fallback", contents);
        Assert.True(@base.SeenFiles.Has((RootedPath)"/fallback.ts"));
    }

    [Fact]
    public void RequestFileSystem_layered_memory_is_a_total_replacement()
    {
        RequestFS fileSystem = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/memory.ts"] = "memory",
            },
        }, VfsTestUtil.FromMap(new Dictionary<string, string> { ["/host.ts"] = "host" }, CaseSensitivity.CaseSensitive), "/");
        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"/memory.ts");
        Assert.True(ok);
        Assert.Equal("memory", contents);
        (_, ok) = fileSystem.ReadFile((RootedFilePath)"/host.ts");
        Assert.False(ok);
    }

    [Fact]
    public void RequestFileSystem_memory_resolves_internal_file_and_directory_symlinks()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/packages/pkg/index.d.ts"] = "export declare const value: number;",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/project/node_modules/pkg"] = new RequestSymlink { Target = "../../../packages/pkg" },
                ["/project/pkg.d.ts"] = new RequestSymlink { Target = "../packages/pkg/index.d.ts" },
            },
        }, @base, "/");

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"/project/node_modules/pkg/index.d.ts");
        Assert.True(ok);
        Assert.Equal("export declare const value: number;", contents);
        (contents, ok) = fileSystem.ReadFile((RootedFilePath)"/project/pkg.d.ts");
        Assert.True(ok);
        Assert.Equal("export declare const value: number;", contents);
        Assert.Equal("/packages/pkg/index.d.ts", fileSystem.Realpath((RootedPath)"/project/node_modules/pkg/index.d.ts").AsString());

        var entries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/project/node_modules");
        Assert.Equal(["pkg"], entries.Directories);
        Assert.Contains("pkg", entries.Symlinks!);
        entries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/project");
        Assert.Equal(["pkg.d.ts"], entries.Files);
        Assert.Contains("pkg.d.ts", entries.Symlinks!);
        Assert.True(@base.SeenFiles.IsEmpty());
    }

    [Fact]
    public void RequestFileSystem_cache_resolves_internal_symlinks_before_the_host()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/packages/pkg/index.d.ts"] = "host content",
        }, CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/packages/pkg/index.d.ts"] = "cached content",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/project/node_modules"] = new RequestDirectoryEntries { Files = [], Directories = [] },
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/project/node_modules/pkg"] = new RequestSymlink { Target = "/packages/pkg" },
            },
        }, @base, "/");
        foreach (var seen in @base.SeenFiles.Keys())
        {
            @base.SeenFiles.Delete(seen);
        }

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"/project/node_modules/pkg/index.d.ts");
        Assert.True(ok);
        Assert.Equal("cached content", contents);
        Assert.Equal("/packages/pkg/index.d.ts", fileSystem.Realpath((RootedPath)"/project/node_modules/pkg/index.d.ts").AsString());
        var entries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/project/node_modules");
        Assert.Equal(["pkg"], entries.Directories);
        Assert.Contains("pkg", entries.Symlinks!);
        Assert.True(@base.SeenFiles.IsEmpty());
    }

    [Fact]
    public void RequestFileSystem_cache_file_shadows_underlying_symlink_realpath()
    {
        var @base = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/project/node_modules/pkg"] = MapFS.Symlink("/host/pkg"),
            ["/host/pkg/index.d.ts"] = "host content",
        }, CaseSensitivity.CaseSensitive);

        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/project/node_modules/pkg/index.d.ts"] = "cached content",
            },
        }, @base, "/");

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"/project/node_modules/pkg/index.d.ts");
        Assert.True(ok);
        Assert.Equal("cached content", contents);
        Assert.Equal("/project/node_modules/pkg/index.d.ts", fileSystem.Realpath((RootedPath)"/project/node_modules/pkg/index.d.ts").AsString());
    }

    [Fact]
    public void RequestFileSystem_layered_cache_adds_changes_and_blocks_removed_entries()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/keep.ts"] = "keep",
                ["/change.ts"] = "old",
                ["/remove.ts"] = "remove",
                ["/removed-dir/gone.ts"] = "gone",
                ["/becomes-file/child.ts"] = "child",
                ["/becomes-directory.ts"] = "file",
            },
        }, host, "/");

        RequestFS layered = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/change.ts"] = "new",
                ["/added.ts"] = "added",
                ["/remove.ts"] = "replacement",
                ["/removed-dir/replacement.ts"] = "replacement",
                ["/becomes-file"] = "file",
                ["/becomes-directory.ts/child.ts"] = "child",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/"] = new RequestDirectoryEntries { Files = ["added.ts", "becomes-file", "change.ts", "remove.ts"], Directories = ["becomes-directory.ts", "removed-dir"] },
            },
            RemovedPaths = ["/remove.ts", "/removed-dir"],
        }, @base, "/");

        foreach (var (path, expected) in new Dictionary<string, string>
        {
            ["/keep.ts"] = "keep",
            ["/change.ts"] = "new",
            ["/added.ts"] = "added",
            ["/remove.ts"] = "replacement",
            ["/removed-dir/replacement.ts"] = "replacement",
            ["/becomes-file"] = "file",
            ["/becomes-directory.ts/child.ts"] = "child",
        })
        {
            (string contents, bool ok) = layered.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(path));
            Assert.True(ok);
            Assert.Equal(expected, contents);
        }
        Assert.True(layered.FileExists((RootedFilePath)"/remove.ts"));
        Assert.True(layered.DirectoryExists((RootedDirectoryPath)"/removed-dir"));
        Assert.False(layered.FileExists((RootedFilePath)"/removed-dir/gone.ts"));
        Assert.NotNull(layered.Stat((RootedPath)"/remove.ts"));
        Assert.NotNull(layered.Stat((RootedPath)"/removed-dir/replacement.ts"));
        Assert.Equal("/removed-dir/replacement.ts", layered.Realpath((RootedPath)"/removed-dir/replacement.ts").AsString());
        Assert.True(layered.FileExists((RootedFilePath)"/becomes-file"));
        Assert.False(layered.DirectoryExists((RootedDirectoryPath)"/becomes-file"));
        Assert.False(layered.FileExists((RootedFilePath)"/becomes-directory.ts"));
        Assert.True(layered.DirectoryExists((RootedDirectoryPath)"/becomes-directory.ts"));
        Assert.Equal(["added.ts", "becomes-file", "change.ts", "remove.ts"], layered.GetAccessibleEntries((RootedDirectoryPath)"/").Files);
        Assert.Equal(["becomes-directory.ts", "removed-dir"], layered.GetAccessibleEntries((RootedDirectoryPath)"/").Directories);
    }

    [Fact]
    public void RequestFileSystem_new_layers_override_targets_of_inherited_symlinks()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/change.ts"] = "old",
                ["/target/keep.ts"] = "keep",
                ["/target/remove.ts"] = "remove",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");

        RequestFS layered = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/target/change.ts"] = "new",
                ["/target/added.ts"] = "added",
            },
            RemovedPaths = ["/target/remove.ts"],
        }, @base, "/");

        (string contents, bool ok) = layered.ReadFile((RootedFilePath)"/link/change.ts");
        Assert.True(ok);
        Assert.Equal("new", contents);
        (contents, ok) = layered.ReadFile((RootedFilePath)"/link/added.ts");
        Assert.True(ok);
        Assert.Equal("added", contents);
        (_, ok) = layered.ReadFile((RootedFilePath)"/link/remove.ts");
        Assert.False(ok);
        Assert.Equal(["added.ts", "change.ts", "keep.ts"], layered.GetAccessibleEntries((RootedDirectoryPath)"/link").Files);
    }

    [Fact]
    public void RequestFileSystem_alias_tombstones_take_precedence_over_inherited_symlink_targets()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/file.ts"] = "old",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");

        RequestFS layered = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/target/file.ts"] = "new",
            },
            RemovedPaths = ["/link"],
        }, @base, "/");

        (_, bool ok) = layered.ReadFile((RootedFilePath)"/link/file.ts");
        Assert.False(ok);
        Assert.False(layered.FileExists((RootedFilePath)"/link/file.ts"));
        Assert.False(layered.DirectoryExists((RootedDirectoryPath)"/link"));
        Assert.Null(layered.Stat((RootedPath)"/link/file.ts"));
        Assert.Empty(layered.GetAccessibleEntries((RootedDirectoryPath)"/link").Files);
    }

    [Fact]
    public void RequestFileSystem_alias_tombstones_take_precedence_over_same_layer_symlink_targets()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host-target/file.ts"] = "host",
        }, CaseSensitivity.CaseSensitive);

        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/file.ts"] = "memory",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
                ["/host-link"] = new RequestSymlink { Target = "/host-target", Host = true },
            },
            RemovedPaths = ["/link/file.ts", "/host-link/file.ts"],
        }, host, "/");

        foreach (var path in (string[])["/link/file.ts", "/host-link/file.ts"])
        {
            var rootedPath = TsPathUtil.RootedFilePathFromAbsolute(path);
            (_, bool ok) = fileSystem.ReadFile(rootedPath);
            Assert.False(ok);
            Assert.False(fileSystem.FileExists(rootedPath));
            Assert.Null(fileSystem.Stat(rootedPath.AsPath()));
        }
        Assert.Empty(fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/link").Files);
        Assert.Empty(fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/host-link").Files);
    }

    [Fact]
    public void RequestFileSystem_compaction_preserves_overlays_addressed_through_inherited_symlinks()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS baseFS = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/remove.ts"] = "remove",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");

        RequestFS layeredFS = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
            RemovedPaths = ["/link/remove.ts"],
        }, baseFS, "/");
        var layered = layeredFS;

        (_, bool ok) = layered.ReadFile((RootedFilePath)"/link/remove.ts");
        Assert.False(ok);
    }

    [Fact]
    public void RequestFileSystem_compaction_removes_tombstones_from_explicit_listings()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS baseFS = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/dir/remove.ts"] = "remove",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = new RequestDirectoryEntries { Files = ["remove.ts"], Directories = [] },
            },
        }, host, "/");

        RequestFS layeredFS = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
            RemovedPaths = ["/dir/remove.ts"],
        }, baseFS, "/");
        var layered = layeredFS;
        Assert.Empty(layered.GetAccessibleEntries((RootedDirectoryPath)"/dir").Files);
    }

    [Fact]
    public void RequestFileSystem_compaction_allows_recreating_a_path_removed_through_an_inherited_symlink()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS baseFS = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/recreated.ts"] = "base",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");

        RequestFS removedFS = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/link/recreated.ts"],
        }, baseFS, "/");

        RequestFS recreatedFS = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/link/recreated.ts"] = "recreated",
            },
        }, removedFS, "/");
        var recreated = recreatedFS;
        (string contents, bool ok) = recreated.ReadFile((RootedFilePath)"/link/recreated.ts");
        Assert.True(ok);
        Assert.Equal("recreated", contents);
    }

    [Fact]
    public void RequestFileSystem_compaction_allows_recreating_a_descendant_of_a_path_removed_through_an_inherited_symlink()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/dir/existing.ts"] = "existing",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");

        RequestFS removed = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/link/dir"],
        }, @base, "/");

        RequestFS recreated = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/link/dir/recreated.ts"] = "recreated",
            },
        }, removed, "/");
        (string contents, bool ok) = recreated.ReadFile((RootedFilePath)"/link/dir/recreated.ts");
        Assert.True(ok);
        Assert.Equal("recreated", contents);
        Assert.False(recreated.FileExists((RootedFilePath)"/link/dir/existing.ts"));
        Assert.Equal(["recreated.ts"], recreated.GetAccessibleEntries((RootedDirectoryPath)"/link/dir").Files);
        Assert.Equal(["dir"], recreated.GetAccessibleEntries((RootedDirectoryPath)"/link").Directories);
    }

    [Fact]
    public void RequestFileSystem_files_replacing_inherited_symlink_target_directories_have_empty_listings()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/item/child.ts"] = "child",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");

        RequestFS layered = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/target/item"] = "file",
            },
        }, @base, "/");

        Assert.True(layered.FileExists((RootedFilePath)"/link/item"));
        Assert.False(layered.DirectoryExists((RootedDirectoryPath)"/link/item"));
        Assert.Empty(layered.GetAccessibleEntries((RootedDirectoryPath)"/link/item").Files);
        Assert.Empty(layered.GetAccessibleEntries((RootedDirectoryPath)"/link/item").Directories);
    }

    [Fact]
    public void RequestFileSystem_cache_tombstones_block_host_hits()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/remove.ts"] = "host",
            ["/removed-dir/gone.ts"] = "host",
        }, CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
            RemovedPaths = ["/remove.ts", "/removed-dir"],
        }, @base, "/");
        foreach (var seen in @base.SeenFiles.Keys())
        {
            @base.SeenFiles.Delete(seen);
        }

        Assert.False(fileSystem.FileExists((RootedFilePath)"/remove.ts"));
        Assert.False(fileSystem.DirectoryExists((RootedDirectoryPath)"/removed-dir"));
        Assert.False(fileSystem.FileExists((RootedFilePath)"/removed-dir/gone.ts"));
        Assert.True(@base.SeenFiles.IsEmpty());
    }

    [Fact]
    public void RequestFileSystem_compacted_filesystem_layers_retain_host_fallback()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
            ["/removed.ts"] = "host removed",
            ["/sealed/host.ts"] = "hidden from listing",
            ["/open/host.ts"] = "host listing",
            ["/open/layer-listed.ts"] = "host listed",
        }, CaseSensitivity.CaseSensitive);

        RequestFS baseFS = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/inherited.ts"] = "inherited",
                ["/sealed/inherited.ts"] = "sealed inherited",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/sealed"] = new RequestDirectoryEntries { Files = ["inherited.ts"], Directories = [] },
            },
            RemovedPaths = ["/removed.ts"],
        }, host, "/");

        RequestFS layeredFS = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/added.ts"] = "added",
                ["/sealed/added.ts"] = "sealed added",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/open"] = new RequestDirectoryEntries { Files = ["layer-listed.ts"], Directories = [] },
            },
        }, baseFS, "/");
        var layered = layeredFS;
        Assert.Same(host, layered.BaseFileSystem());
        Assert.False(layered.isFull);

        foreach (var (path, expected) in new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
            ["/inherited.ts"] = "inherited",
            ["/added.ts"] = "added",
        })
        {
            (string contents, bool isRead) = layered.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(path));
            Assert.True(isRead);
            Assert.Equal(expected, contents);
        }
        (_, bool ok) = layered.ReadFile((RootedFilePath)"/removed.ts");
        Assert.False(ok);
        Assert.Equal(["added.ts", "inherited.ts"], layered.GetAccessibleEntries((RootedDirectoryPath)"/sealed").Files);
        Assert.Equal(["layer-listed.ts"], layered.GetAccessibleEntries((RootedDirectoryPath)"/open").Files);
    }

    [Fact]
    public void RequestFileSystem_compacting_a_filesystem_layer_over_a_full_filesystem_produces_a_full_filesystem()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive);

        RequestFS baseFS = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/target/inherited.ts"] = "inherited",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/target"] = new RequestDirectoryEntries { Files = ["inherited.ts"], Directories = [] },
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");

        RequestFS layeredFS = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/target/added.ts"] = "added",
            },
        }, baseFS, "/");
        var layered = layeredFS;
        Assert.True(layered.isFull);
        Assert.Same(host, layered.BaseFileSystem());

        foreach (var (path, expected) in new Dictionary<string, string>
        {
            ["/link/inherited.ts"] = "inherited",
            ["/link/added.ts"] = "added",
        })
        {
            (string contents, bool isRead) = layered.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(path));
            Assert.True(isRead);
            Assert.Equal(expected, contents);
        }
        (_, bool ok) = layered.ReadFile((RootedFilePath)"/host.ts");
        Assert.False(ok);
    }

    [Fact]
    public void RequestFileSystem_memory_routes_explicit_host_symlinks_to_the_host_only_through_the_link()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host/node_modules/pkg/index.d.ts"] = "export declare const hostValue: string;",
            ["/host/outside.ts"] = "outside",
        }, CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/project/index.ts"] = "import { hostValue } from \"pkg\";",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/project/node_modules"] = new RequestSymlink { Target = "/host/node_modules", Host = true },
            },
        }, @base, "/");

        (_, bool ok) = fileSystem.ReadFile((RootedFilePath)"/host/outside.ts");
        Assert.False(ok);
        Assert.False(@base.SeenFiles.Has((RootedPath)"/host/outside.ts"));

        (string contents, ok) = fileSystem.ReadFile((RootedFilePath)"/project/node_modules/pkg/index.d.ts");
        Assert.True(ok);
        Assert.Equal("export declare const hostValue: string;", contents);
        Assert.True(@base.SeenFiles.Has((RootedPath)"/host/node_modules/pkg/index.d.ts"));
        Assert.Equal("/host/node_modules/pkg/index.d.ts", fileSystem.Realpath((RootedPath)"/project/node_modules/pkg/index.d.ts").AsString());

        var entries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/project");
        Assert.Equal(["node_modules"], entries.Directories);
        Assert.Contains("node_modules", entries.Symlinks!);
    }

    [Fact]
    public void RequestFileSystem_layered_host_symlinks_bypass_snapshot_bases()
    {
        var host = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host/pkg/index.d.ts"] = "host",
        }, CaseSensitivity.CaseSensitive));
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/memory.ts"] = "memory",
            },
        }, host, "/");

        RequestFS layered = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/project/pkg"] = new RequestSymlink { Target = "/host/pkg", Host = true },
            },
        }, @base, "/");

        (string contents, bool ok) = layered.ReadFile((RootedFilePath)"/project/pkg/index.d.ts");
        Assert.True(ok);
        Assert.Equal("host", contents);
        Assert.True(layered.FileExists((RootedFilePath)"/project/pkg/index.d.ts"));
        Assert.True(layered.DirectoryExists((RootedDirectoryPath)"/project/pkg"));
        Assert.Equal(["index.d.ts"], layered.GetAccessibleEntries((RootedDirectoryPath)"/project/pkg").Files);
        Assert.Equal("/host/pkg/index.d.ts", layered.Realpath((RootedPath)"/project/pkg/index.d.ts").AsString());
        var info = layered.Stat((RootedPath)"/project/pkg/index.d.ts");
        Assert.NotNull(info);
        Assert.Equal("index.d.ts", info.Name);
        Assert.True(host.SeenFiles.Has((RootedPath)"/host/pkg/index.d.ts"));
    }

    [Fact]
    public void RequestFileSystem_inherited_host_symlinks_bypass_newer_cache_entries_at_the_target()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host/pkg/host.ts"] = "host",
            ["/host/pkg/removed.ts"] = "removed",
        }, CaseSensitivity.CaseSensitive);

        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>(),
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/host/pkg", Host = true },
            },
        }, host, "/");

        RequestFS layered = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/link/removed.ts"],
            Files = new Dictionary<string, string>
            {
                ["/host/pkg/host.ts"] = "cache",
                ["/host/pkg/cache-only.ts"] = "cache only",
            },
        }, @base, "/");

        (string contents, bool ok) = layered.ReadFile((RootedFilePath)"/link/host.ts");
        Assert.True(ok);
        Assert.Equal("host", contents);
        Assert.False(layered.FileExists((RootedFilePath)"/link/cache-only.ts"));
        Assert.False(layered.FileExists((RootedFilePath)"/link/removed.ts"));
        Assert.Equal("host".Length, layered.Stat((RootedPath)"/link/host.ts")!.Size);
        Assert.Equal(["host.ts"], layered.GetAccessibleEntries((RootedDirectoryPath)"/link").Files);
    }

    [Fact]
    public void RequestFileSystem_canonical_path_collisions_are_rejected()
    {
        var @base = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive);

        Exception? err = tryNewRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                [@"C:\Repo\file.ts"] = "first",
                ["c:/repo/file.ts"] = "second",
            },
        }, @base, @"C:\Workspace");
        Assert.Contains("duplicate request filesystem file path", err!.Message);

        err = tryNewRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>(),
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                [@"C:\Repo"] = new RequestDirectoryEntries(),
                ["c:/repo/."] = new RequestDirectoryEntries(),
            },
        }, @base, @"C:\Workspace");
        Assert.Contains("duplicate request filesystem directory path", err!.Message);

        err = tryNewRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>(),
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                [@"C:\Repo\link"] = new RequestSymlink { Target = @"C:\Target" },
                ["c:/repo/link"] = new RequestSymlink { Target = @"C:\Other" },
            },
        }, @base, @"C:\Workspace");
        Assert.Contains("duplicate request filesystem symlink path", err!.Message);
    }

    [Fact]
    public void RequestFileSystem_symlink_cycles_are_treated_as_missing()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>(),
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/a"] = new RequestSymlink { Target = "/b" },
                ["/b"] = new RequestSymlink { Target = "/a" },
            },
        }, @base, "/");

        (_, bool ok) = fileSystem.ReadFile((RootedFilePath)"/a/file.ts");
        Assert.False(ok);
        Assert.False(fileSystem.DirectoryExists((RootedDirectoryPath)"/a"));
        Assert.Equal("/a", fileSystem.Realpath((RootedPath)"/a").AsString());
        Assert.True(@base.SeenFiles.IsEmpty());
    }

    [Fact]
    public void RequestFileSystem_posix_relative_symlink_targets_resolve_from_the_link_directory()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/packages/pkg/index.d.ts"] = "export declare const value: number;",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/project/pkg"] = new RequestSymlink { Target = "../packages/pkg" },
            },
        }, @base, @"C:\Workspace");

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"/project/pkg/index.d.ts");
        Assert.True(ok);
        Assert.Equal("export declare const value: number;", contents);
        Assert.Equal("/packages/pkg/index.d.ts", fileSystem.Realpath((RootedPath)"/project/pkg/index.d.ts").AsString());
        Assert.True(@base.SeenFiles.IsEmpty());
    }

    [Fact]
    public void RequestFileSystem_vscode_document_URI_paths_support_listings_symlinks_and_tombstones()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["vscode-remote://ssh-remote+host/workspace/src/index.ts"] = "index",
                ["vscode-remote://ssh-remote+host/workspace/packages/pkg/a.ts"] = "package",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["vscode-remote://ssh-remote+host/workspace/src/pkg"] = new RequestSymlink { Target = "../packages/pkg" },
            },
            RemovedPaths = ["vscode-remote://ssh-remote+host/workspace/packages/pkg/removed.ts"],
        }, @base, "/");

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"vscode-remote://ssh-remote+host/workspace/src/index.ts");
        Assert.True(ok);
        Assert.Equal("index", contents);
        (contents, ok) = fileSystem.ReadFile((RootedFilePath)"vscode-remote://ssh-remote+host/workspace/src/pkg/a.ts");
        Assert.True(ok);
        Assert.Equal("package", contents);
        Assert.Equal("vscode-remote://ssh-remote+host/workspace/packages/pkg/a.ts", fileSystem.Realpath((RootedPath)"vscode-remote://ssh-remote+host/workspace/src/pkg/a.ts").AsString());

        Assert.Equal(["index.ts"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"vscode-remote://ssh-remote+host/workspace/src").Files);
        Assert.Equal(["pkg"], fileSystem.GetAccessibleEntries((RootedDirectoryPath)"vscode-remote://ssh-remote+host/workspace/src").Directories);
        Assert.False(fileSystem.FileExists((RootedFilePath)"vscode-remote://ssh-remote+host/workspace/src/pkg/removed.ts"));
        Assert.True(@base.SeenFiles.IsEmpty());
    }

    [Fact]
    public void RequestFileSystem_windows_paths_resolve_symlinks_case_insensitively()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["C:/Host/outside.ts"] = "outside",
        }, CaseSensitivity.CaseInsensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                [@"C:\Repo\Packages\Pkg\Index.d.ts"] = "export declare const windowsValue: number;",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                [@"C:\Repo\Project\node_modules"] = new RequestDirectoryEntries { Files = [], Directories = ["pkg"] },
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                [@"C:\Repo\Project\node_modules\PKG"] = new RequestSymlink { Target = @"..\..\Packages\Pkg" },
                [@"C:\Repo\Project\Current.d.ts"] = new RequestSymlink { Target = @"..\Packages\Pkg\Index.d.ts" },
            },
        }, @base, @"C:\Workspace");

        (string contents, bool ok) = fileSystem.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(@"c:\repo\project\NODE_MODULES\pkg\INDEX.D.TS"));
        Assert.True(ok);
        Assert.Equal("export declare const windowsValue: number;", contents);
        (contents, ok) = fileSystem.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(@"C:\REPO\PROJECT\current.d.ts"));
        Assert.True(ok);
        Assert.Equal("export declare const windowsValue: number;", contents);
        Assert.Equal("C:/Repo/Packages/Pkg/index.d.ts", fileSystem.Realpath(TsPathUtil.RootedPathFromAbsolute(@"c:\repo\project\node_modules\pkg\index.d.ts")).AsString());

        var entries = fileSystem.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromAbsolute(@"c:\REPO\project\NODE_MODULES"));
        Assert.Equal(["PKG"], entries.Directories);
        Assert.Contains("PKG", entries.Symlinks!);
        Assert.True(@base.SeenFiles.IsEmpty());
    }

    [Fact]
    public void RequestFileSystem_case_insensitive_symlink_matching_handles_unicode_byte_length_changes()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["C:/Repo/target.ts"] = "target",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["C:/Repo/K"] = new RequestSymlink { Target = "C:/Repo/target.ts" },
            },
        }, @base, "C:/Repo");

        (string contents, bool ok) = fileSystem.ReadFile((RootedFilePath)"c:/repo/k");
        Assert.True(ok);
        Assert.Equal("target", contents);
    }

    [Fact]
    public void RequestFileSystem_full_request_filesystems_are_immutable_after_eager_compaction()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/host.ts"] = "host",
        }, CaseSensitivity.CaseSensitive);

        RequestFS memory = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                ["/src/a.ts"] = "a",
            },
        }, host, "/");
        Assert.True(GoErrors.Is(memory.WriteFile((RootedFilePath)"/src/b.ts", "b"), GoFsUtil.ErrInvalid));
        Assert.True(GoErrors.Is(memory.AppendFile((RootedFilePath)"/src/a.ts", "b"), GoFsUtil.ErrInvalid));
        Assert.True(GoErrors.Is(memory.Remove((RootedPath)"/src"), GoFsUtil.ErrInvalid));
        (string contents, bool ok) = memory.ReadFile((RootedFilePath)"/src/a.ts");
        Assert.True(ok);
        Assert.Equal("a", contents);

        RequestFS cache = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
        }, memory, "/");
        Assert.True(cache.isFull);
        Assert.True(GoErrors.Is(cache.WriteFile((RootedFilePath)"/written.ts", "written"), GoFsUtil.ErrInvalid));
    }

    [Fact]
    public void RequestFileSystem_layer_request_filesystems_write_through_after_eager_compaction()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive);
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
        }, host, "/");
        RequestFS cache = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
        }, @base, "/");
        Assert.False(cache.isFull);
        Assert.Null(cache.WriteFile((RootedFilePath)"/written.ts", "written"));
        Assert.Null(cache.AppendFile((RootedFilePath)"/written.ts", " appended"));
        (string contents, bool ok) = host.ReadFile((RootedFilePath)"/written.ts");
        Assert.True(ok);
        Assert.Equal("written appended", contents);
        Assert.Null(cache.Remove((RootedPath)"/written.ts"));
        Assert.False(host.FileExists((RootedFilePath)"/written.ts"));
    }

    [Fact]
    public void RequestFileSystem_cache_mutations_follow_inherited_request_symlinks()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/target/write.ts"] = "target",
            ["/target/append.ts"] = "target",
            ["/target/remove.ts"] = "target",
            ["/target/times.ts"] = "target",
            ["/link/write.ts"] = "alias",
            ["/link/append.ts"] = "alias",
            ["/link/remove.ts"] = "alias",
            ["/link/times.ts"] = "alias",
        }, CaseSensitivity.CaseSensitive);

        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>(),
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/link"] = new RequestSymlink { Target = "/target" },
            },
        }, host, "/");
        RequestFS cache = newLayeredRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, @base, "/");

        Assert.Null(cache.WriteFile((RootedFilePath)"/link/write.ts", "written"));
        (string contents, bool ok) = host.ReadFile((RootedFilePath)"/target/write.ts");
        Assert.True(ok);
        Assert.Equal("written", contents);

        Assert.Null(cache.AppendFile((RootedFilePath)"/link/append.ts", " appended"));
        (contents, ok) = host.ReadFile((RootedFilePath)"/target/append.ts");
        Assert.True(ok);
        Assert.Equal("target appended", contents);

        Assert.Null(cache.Remove((RootedPath)"/link/remove.ts"));
        Assert.False(host.FileExists((RootedFilePath)"/target/remove.ts"));

        var modified = DateTime.UnixEpoch.AddSeconds(123);
        Assert.Null(cache.Chtimes((RootedPath)"/link/times.ts", modified, modified));
        Assert.Equal(modified, host.Stat((RootedPath)"/target/times.ts")!.ModTime);
    }

    [Fact]
    public void RequestFileSystem_mixed_windows_and_posix_roots_support_cross_root_and_relative_symlinks()
    {
        var @base = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["C:/Host/node_modules/host-pkg/index.d.ts"] = "export declare const hostValue: boolean;",
        }, CaseSensitivity.CaseInsensitive));
        RequestFS fileSystem = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
            Files = new Dictionary<string, string>
            {
                [@"C:\Repo\Packages\windows-pkg\index.d.ts"] = "export declare const windowsValue: number;",
                ["/repo/packages/posix-pkg/index.d.ts"] = "export declare const posixValue: string;",
            },
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                // Cross between drive-letter and POSIX roots in both directions.
                [@"C:\Repo\Project\node_modules\posix-pkg"] = new RequestSymlink { Target = "/repo/packages/posix-pkg" },
                ["/repo/project/node_modules/windows-pkg"] = new RequestSymlink { Target = @"C:\Repo\Packages\windows-pkg" },
                // Windows symlink targets read from disk may be relative to the link's directory.
                [@"C:\Repo\Project\windows-pkg.d.ts"] = new RequestSymlink { Target = @"..\Packages\windows-pkg\index.d.ts" },
                [@"C:\Repo\Project\node_modules\host-pkg"] = new RequestSymlink
                {
                    Target = @"..\..\..\Host\node_modules\host-pkg",
                    Host = true,
                },
            },
        }, @base, @"C:\Workspace");

        (string contents, bool ok) = fileSystem.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(@"c:\REPO\project\NODE_MODULES\POSIX-PKG\INDEX.D.TS"));
        Assert.True(ok);
        Assert.Equal("export declare const posixValue: string;", contents);
        (contents, ok) = fileSystem.ReadFile((RootedFilePath)"/REPO/PROJECT/NODE_MODULES/WINDOWS-PKG/INDEX.D.TS");
        Assert.True(ok);
        Assert.Equal("export declare const windowsValue: number;", contents);
        (contents, ok) = fileSystem.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(@"c:\repo\project\WINDOWS-PKG.D.TS"));
        Assert.True(ok);
        Assert.Equal("export declare const windowsValue: number;", contents);
        (contents, ok) = fileSystem.ReadFile(TsPathUtil.RootedFilePathFromAbsolute(@"C:\Repo\Project\node_modules\HOST-PKG\index.d.ts"));
        Assert.True(ok);
        Assert.Equal("export declare const hostValue: boolean;", contents);

        Assert.Equal("/repo/packages/posix-pkg/index.d.ts", fileSystem.Realpath(TsPathUtil.RootedPathFromAbsolute(@"c:\repo\project\node_modules\posix-pkg\index.d.ts")).AsString());

        Assert.Equal("C:/Repo/Packages/windows-pkg/index.d.ts", fileSystem.Realpath((RootedPath)"/repo/project/node_modules/windows-pkg/index.d.ts").AsString());

        Assert.True(@base.SeenFiles.Has((RootedPath)"C:/Host/node_modules/host-pkg/index.d.ts"));
    }

    private static void testCompleteDirectoryListing(string kind, bool isExplicit, RequestDirectoryEntries replacement)
    {
        var host = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/dir/host.ts"] = "host",
            ["/dir/host-dir/index.ts"] = "host child",
        }, CaseSensitivity.CaseSensitive));
        var @params = new RequestFileSystem
        {
            Kind = kind,
            Files = new Dictionary<string, string>
            {
                ["/dir/base.ts"] = "base",
                ["/dir/base-dir/index.ts"] = "base child",
            },
        };
        if (isExplicit)
        {
            @params.Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = new RequestDirectoryEntries { Files = ["base.ts"], Directories = ["base-dir"] },
            };
        }
        RequestFS @base = newRequestFileSystem(@params, host, "/");
        RequestFS layered = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = replacement,
            },
        }, @base, "/");

        // Omitting a listing in a later update still merges its derived
        // entries with the complete listing, without reopening host fallback.
        RequestFS next = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string>
            {
                ["/dir/added.ts"] = "added",
                ["/dir/added-dir/index.ts"] = "added child",
            },
        }, layered, "/");
        foreach (var path in host.SeenFiles.Keys())
        {
            host.SeenFiles.Delete(path);
        }

        var verify = () =>
        {
            var entries = layered.GetAccessibleEntries((RootedDirectoryPath)"/dir");
            Assert.True(host.SeenFiles.IsEmpty());
            Assert.Equal(replacement.Files, entries.Files);
            Assert.Equal(replacement.Directories, entries.Directories);
            entries = next.GetAccessibleEntries((RootedDirectoryPath)"/dir");
            Assert.True(host.SeenFiles.IsEmpty());
            Assert.Equal((string[])["added.ts", .. replacement.Files], entries.Files);
            Assert.Equal((string[])["added-dir", .. replacement.Directories], entries.Directories);
        };
        verify();
        Assert.Same(host, layered.BaseFileSystem());
        Assert.Same(host, next.BaseFileSystem());
        verify();
    }

    private static void testSymlinkReplacesDirectory(symlinkReplacementOptions options)
    {
        var linkPath = options.linkPath;
        var remove = options.remove;
        var caseSensitivity = CaseSensitivity.CaseInsensitive;
        if (options.caseSensitive)
        {
            caseSensitivity = CaseSensitivity.CaseSensitive;
        }
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/dir/removed/old.ts"] = "old host",
            ["/dir/removed/child/old.ts"] = "old host child",
            ["/dir/removed/sibling.ts"] = "old sibling",
            ["/dir/removed-other/old.ts"] = "unrelated",
            ["/target/new.ts"] = "host target",
            ["/target/removed/new.ts"] = "host target",
        }, caseSensitivity);
        var @params = new RequestFileSystem
        {
            Kind = options.kind,
            Files = new Dictionary<string, string>
            {
                ["/dir/removed/cached.ts"] = "cached",
                ["/dir/removed/child/cached.ts"] = "cached child",
                ["/dir/removed-other/old.ts"] = "unrelated",
            },
            Directories = new Dictionary<string, RequestDirectoryEntries>
            {
                ["/dir"] = new RequestDirectoryEntries { Directories = ["removed", "removed-other"] },
                ["/dir/removed"] = new RequestDirectoryEntries { Files = ["cached.ts"], Directories = ["child"] },
                ["/dir/removed/child"] = new RequestDirectoryEntries { Files = ["cached.ts"] },
            },
        };
        var expectedContent = "host target";
        if (options.kind == RequestFileSystem.KindFull)
        {
            @params.Files["/target/new.ts"] = "request target";
            @params.Files["/target/removed/new.ts"] = "request target";
            if (!options.hostTarget)
            {
                expectedContent = "request target";
            }
        }
        RequestFS @base = newRequestFileSystem(@params, host, "/");
        var previous = @base;
        if (remove)
        {
            var removedPath = "/dir/removed";
            if (!options.caseSensitive)
            {
                removedPath = removedPath.ToUpperInvariant();
            }
            previous = newLayeredRequestFileSystem(new RequestFileSystem
            {
                Kind = RequestFileSystem.KindLayer,
                RemovedPaths = [removedPath],
            }, @base, "/");
        }
        var verifyPrevious = () =>
        {
            Assert.Equal(!remove, previous.DirectoryExists((RootedDirectoryPath)"/dir/removed"));
            Assert.Equal(!remove, previous.FileExists((RootedFilePath)"/dir/removed/cached.ts"));
            if (remove)
            {
                Assert.False(previous.FileExists((RootedFilePath)"/dir/removed/old.ts"));
                Assert.Empty(previous.GetAccessibleEntries((RootedDirectoryPath)"/dir/removed").Files);
                Assert.Empty(previous.GetAccessibleEntries((RootedDirectoryPath)"/dir/removed").Directories);
            }
            else
            {
                Assert.Equal(["cached.ts"], previous.GetAccessibleEntries((RootedDirectoryPath)"/dir/removed").Files);
                Assert.Equal(["child"], previous.GetAccessibleEntries((RootedDirectoryPath)"/dir/removed").Directories);
            }
        };
        verifyPrevious();
        RequestFS linked = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                [linkPath] = new RequestSymlink { Target = "/target", Host = options.hostTarget },
            },
        }, previous, "/");
        var verifyLinked = (RequestFS fileSystem) =>
        {
            Assert.Same(host, fileSystem.BaseFileSystem());
            Assert.Equal(options.kind == RequestFileSystem.KindFull, fileSystem.isFull);
            var rootedLinkPath = TsPathUtil.RootedPathFromAbsolute(linkPath);
            Assert.True(fileSystem.DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(rootedLinkPath)));
            Assert.False(fileSystem.FileExists(TsPathUtil.RootedFilePathFromPath(rootedLinkPath)));
            foreach (var suffix in (string[])["/new.ts", "/removed/new.ts"])
            {
                var fileName = linkPath + suffix;
                var rootedFileName = TsPathUtil.RootedFilePathFromAbsolute(fileName);
                Assert.True(fileSystem.FileExists(rootedFileName));
                (string content, bool ok) = fileSystem.ReadFile(rootedFileName);
                Assert.True(ok);
                Assert.Equal(expectedContent, content);
                IFileInfo? fileInfo = fileSystem.Stat(rootedFileName.AsPath());
                Assert.NotNull(fileInfo);
                Assert.False(fileInfo.IsDir);
                Assert.Equal(expectedContent.Length, fileInfo.Size);
                Assert.Equal("/target" + suffix, fileSystem.Realpath(rootedFileName.AsPath()).AsString());
            }
            var info = fileSystem.Stat(rootedLinkPath);
            Assert.NotNull(info);
            Assert.True(info.IsDir);
            Assert.Equal("/target", fileSystem.Realpath(rootedLinkPath).AsString());
            Assert.Equal(["new.ts"], fileSystem.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromPath(rootedLinkPath)).Files);
            Assert.Equal(["removed"], fileSystem.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromPath(rootedLinkPath)).Directories);
            var parentEntries = fileSystem.GetAccessibleEntries(rootedLinkPath.Directory());
            var linkName = TsPathUtil.GetBaseFileName(linkPath);
            Assert.Contains(linkName, parentEntries.Directories);
            Assert.Contains(linkName, parentEntries.Symlinks!);
            Assert.False(fileSystem.FileExists(TsPathUtil.RootedFilePathFromAbsolute(linkPath + "/old.ts")));
            Assert.False(fileSystem.FileExists(TsPathUtil.RootedFilePathFromAbsolute(linkPath + "/cached.ts")));
            if (linkPath != "/dir")
            {
                Assert.True(fileSystem.FileExists((RootedFilePath)"/dir/removed-other/old.ts"));
            }
            if (remove)
            {
                Assert.False(fileSystem.FileExists((RootedFilePath)"/dir/removed/sibling.ts"));
            }
            Assert.Equal(["new.ts"], fileSystem.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromAbsolute(linkPath + "/removed")).Files);
        };
        verifyLinked(linked);
        RequestFS next = newLayeredRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, linked, "/");
        verifyLinked(next);
        RequestFS deleted = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = [linkPath + "/new.ts"],
        }, next, "/");
        Assert.False(deleted.FileExists(TsPathUtil.RootedFilePathFromAbsolute(linkPath + "/new.ts")));
        Assert.True(deleted.FileExists(TsPathUtil.RootedFilePathFromAbsolute(linkPath + "/removed/new.ts")));
        Assert.Empty(deleted.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromAbsolute(linkPath)).Files);
        verifyLinked(linked);
        Assert.True(@base.FileExists((RootedFilePath)"/dir/removed/cached.ts"));
        verifyPrevious();
    }

    private static void testObjectOverridesTombstone(string kindOfEntry, bool inheritedLink, string path)
    {
        var host = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/dir/removed/old.ts"] = "old",
            ["/dir/removed/child.ts"] = "old child",
            ["/old/removed/old.ts"] = "old target",
            ["/target/file.ts"] = "target",
        }, CaseSensitivity.CaseSensitive));
        var baseParams = new RequestFileSystem { Kind = RequestFileSystem.KindLayer };
        if (inheritedLink)
        {
            baseParams.Symlinks = new Dictionary<string, RequestSymlink> { ["/dir"] = new RequestSymlink { Target = "/old" } };
        }
        RequestFS @base = newRequestFileSystem(baseParams, host, "/");
        RequestFS removed = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/dir/removed"],
        }, @base, "/");
        var @params = new RequestFileSystem { Kind = RequestFileSystem.KindLayer };
        switch (kindOfEntry)
        {
        case "file":
            @params.Files = new Dictionary<string, string> { [path] = "new" };
            break;
        case "directory":
            @params.Directories = new Dictionary<string, RequestDirectoryEntries> { [path] = new RequestDirectoryEntries() };
            break;
        case "symlink":
            @params.Symlinks = new Dictionary<string, RequestSymlink> { [path] = new RequestSymlink { Target = "/target" } };
            break;
        case "file-symlink":
            @params.Symlinks = new Dictionary<string, RequestSymlink> { [path] = new RequestSymlink { Target = "/target/file.ts" } };
            break;
        }
        RequestFS replaced = newLayeredRequestFileSystem(@params, removed, "/");
        var isFile = kindOfEntry == "file" || kindOfEntry == "file-symlink";
        var rootedPath = TsPathUtil.RootedPathFromAbsolute(path);
        Assert.Equal(isFile, replaced.FileExists(TsPathUtil.RootedFilePathFromPath(rootedPath)));
        Assert.Equal(!isFile, replaced.DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(rootedPath)));
        Assert.NotNull(replaced.Stat(rootedPath));
        var entries = replaced.GetAccessibleEntries(rootedPath.Directory());
        var entryName = TsPathUtil.GetBaseFileName(path);
        Assert.Equal(isFile, entries.Files.Contains(entryName));
        Assert.Equal(!isFile, entries.Directories.Contains(entryName));
        var isSymlink = entries.Symlinks!.Contains(entryName);
        Assert.Equal(kindOfEntry == "symlink" || kindOfEntry == "file-symlink", isSymlink);
        Assert.False(replaced.FileExists((RootedFilePath)"/dir/removed/old.ts"));
        (_, bool ok) = replaced.ReadFile((RootedFilePath)"/dir/removed/old.ts");
        Assert.False(ok);
        Assert.Null(replaced.Stat((RootedPath)"/dir/removed/old.ts"));
        if (isFile)
        {
            Assert.Empty(replaced.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromAbsolute(path + "/removed")).Files);
            Assert.Empty(replaced.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromPath(rootedPath)).Directories);
        }
        Assert.False(removed.DirectoryExists((RootedDirectoryPath)"/dir/removed"));
        verifyCompactionWithoutHostReads(replaced, host, [path, path + "/file.ts", "/dir", "/dir/removed", "/dir/removed/old.ts", "/target/file.ts"]);
    }

    private static void testReplacementPreservesCurrentRemoval(string kind, string removedPath)
    {
        var files = new Dictionary<string, string>
        {
            ["/dir/old.ts"] = "old host",
            ["/target/keep.ts"] = "keep",
            ["/target/blocked/gone.ts"] = "gone",
        };
        var host = VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);
        var @params = new RequestFileSystem { Kind = kind };
        if (kind == RequestFileSystem.KindFull)
        {
            @params.Files = files;
        }
        RequestFS @base = newRequestFileSystem(@params, host, "/");
        RequestFS removed = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/dir", "/dir/blocked"],
        }, @base, "/");
        RequestFS linked = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Symlinks = new Dictionary<string, RequestSymlink> { ["/dir"] = new RequestSymlink { Target = "/target", Host = kind == RequestFileSystem.KindLayer } },
            RemovedPaths = [removedPath],
        }, removed, "/");
        Assert.True(linked.FileExists((RootedFilePath)"/dir/keep.ts"));
        Assert.False(linked.FileExists((RootedFilePath)"/dir/old.ts"));
        Assert.False(linked.FileExists((RootedFilePath)"/dir/blocked/gone.ts"));
        (_, bool ok) = linked.ReadFile((RootedFilePath)"/dir/blocked/gone.ts");
        Assert.False(ok);
        Assert.Null(linked.Stat((RootedPath)"/dir/blocked/gone.ts"));
        Assert.Empty(linked.GetAccessibleEntries((RootedDirectoryPath)"/dir/blocked").Files);
        RequestFS deleted = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/dir"],
        }, linked, "/");
        Assert.False(deleted.DirectoryExists((RootedDirectoryPath)"/dir"));
        Assert.False(deleted.FileExists((RootedFilePath)"/dir/keep.ts"));
        Assert.Empty(deleted.GetAccessibleEntries((RootedDirectoryPath)"/dir").Files);
        Assert.True(deleted.FileExists((RootedFilePath)"/target/keep.ts"));
        Assert.True(linked.FileExists((RootedFilePath)"/dir/keep.ts"));
    }

    private static void testSameLayerRemoval(bool hostTarget, string removedPath, string form)
    {
        var host = new TrackingFS(VfsTestUtil.FromMap(new Dictionary<string, string> { ["/target/file.ts"] = "host" }, CaseSensitivity.CaseSensitive));
        RequestFS @base = newRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindFull,
        }, host, "/");
        var @params = new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Files = new Dictionary<string, string> { ["/target/file.ts"] = "request" },
            Symlinks = new Dictionary<string, RequestSymlink> { ["/links/pkg"] = new RequestSymlink { Target = "/target", Host = hostTarget } },
            RemovedPaths = [removedPath],
        };
        RequestFS fileSystem;
        switch (form)
        {
        case "standalone":
            fileSystem = newRequestFileSystem(@params, host, "/");
            break;
        case "layered":
            fileSystem = newRequestFileSystem(@params, @base, "/");
            break;
        default:
            fileSystem = newLayeredRequestFileSystem(@params, @base, "/");
            if (form == "recompacted")
            {
                fileSystem = newLayeredRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, fileSystem, "/");
            }
            else if (form == "compacted-input")
            {
                fileSystem = newRequestFileSystem(@params, fileSystem, "/");
            }
            break;
        }
        Assert.False(fileSystem.FileExists((RootedFilePath)"/links/pkg/file.ts"));
        (_, bool ok) = fileSystem.ReadFile((RootedFilePath)"/links/pkg/file.ts");
        Assert.False(ok);
        Assert.Null(fileSystem.Stat((RootedPath)"/links/pkg/file.ts"));
        Assert.Equal("/links/pkg/file.ts", fileSystem.Realpath((RootedPath)"/links/pkg/file.ts").AsString());
        Assert.Empty(fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/links/pkg").Files);
        var linkExists = removedPath == "/links/pkg/file.ts";
        Assert.Equal(linkExists, fileSystem.DirectoryExists((RootedDirectoryPath)"/links/pkg"));
        var entries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/links");
        Assert.Equal(linkExists, entries.Directories.Contains("pkg"));
        var isSymlink = entries.Symlinks!.Contains("pkg");
        Assert.Equal(linkExists, isSymlink);
        Assert.True(fileSystem.FileExists((RootedFilePath)"/target/file.ts"));
        verifyCompactionWithoutHostReads(fileSystem, host, ["/", "/links", "/links/pkg", "/links/pkg/file.ts", "/target", "/target/file.ts", "/missing"]);
    }

    private static void testRemovalExceptions(bool hostTarget, bool removeAgain)
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/dir/old.ts"] = "old",
            ["/target/a.ts"] = "a",
            ["/target/b.ts"] = "b",
            ["/target/sub/c.ts"] = "c",
        }, CaseSensitivity.CaseSensitive);

        RequestFS @base = newRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, host, "/");
        RequestFS removed = newLayeredRequestFileSystem(new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            RemovedPaths = ["/dir"],
        }, @base, "/");
        var @params = new RequestFileSystem
        {
            Kind = RequestFileSystem.KindLayer,
            Symlinks = new Dictionary<string, RequestSymlink>
            {
                ["/dir/pkg"] = new RequestSymlink { Target = "/target", Host = hostTarget },
            },
            RemovedPaths = ["/dir/pkg/b.ts"],
        };
        RequestFS layered = newRequestFileSystem(@params, removed, "/");
        RequestFS compacted = newRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, layered, "/");
        RequestFS input = newRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, compacted, "/");
        var verify = (RequestFS fileSystem) =>
        {
            if (removeAgain)
            {
                fileSystem = newLayeredRequestFileSystem(new RequestFileSystem
                {
                    Kind = RequestFileSystem.KindLayer,
                    RemovedPaths = ["/dir"],
                }, fileSystem, "/");
            }
            Assert.Equal(!removeAgain, fileSystem.FileExists((RootedFilePath)"/dir/pkg/a.ts"));
            Assert.False(fileSystem.FileExists((RootedFilePath)"/dir/pkg/b.ts"));
            Assert.False(fileSystem.FileExists((RootedFilePath)"/dir/old.ts"));
            var entries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/dir/pkg");
            if (removeAgain)
            {
                Assert.Empty(entries.Files);
                Assert.Empty(entries.Directories);
            }
            else
            {
                Assert.Equal(["a.ts"], entries.Files);
                Assert.Equal(["sub"], entries.Directories);
            }
        };
        verify(layered);
        verify(compacted);
        verify(input);
        Assert.False(removed.DirectoryExists((RootedDirectoryPath)"/dir/pkg"));
        Assert.True(compacted.FileExists((RootedFilePath)"/dir/pkg/a.ts"));
    }


    private readonly record struct symlinkReplacementOptions
    {
        public required string kind { get; init; }
        public bool hostTarget { get; init; }
        public bool caseSensitive { get; init; }
        public bool remove { get; init; }
        public required string linkPath { get; init; }
    }

    private sealed class CountingLayeredFileSystem(LayeredFileSystem inner) : LayeredFileSystem
    {
        public int GetFileCalls;

        public FileHandle? GetFile(RootedFilePath fileName)
        {
            GetFileCalls++;
            return inner.GetFile(fileName);
        }

        public FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path)
        {
            GetFileCalls++;
            return inner.GetFileByPath(fileName, path);
        }

        public Dictionary<PathKey, Overlay> Overlays() => inner.Overlays();
        public CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();
        public bool FileExists(RootedFilePath path) => inner.FileExists(path);
        public (string contents, bool ok) ReadFile(RootedFilePath path) => inner.ReadFile(path);
        public Exception? WriteFile(RootedFilePath path, string data) => inner.WriteFile(path, data);
        public Exception? AppendFile(RootedFilePath path, string data) => inner.AppendFile(path, data);
        public Exception? Remove(RootedPath path) => inner.Remove(path);
        public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => inner.Chtimes(path, aTime, mTime);
        public bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);
        public Entries GetAccessibleEntries(RootedDirectoryPath path) => inner.GetAccessibleEntries(path);
        public IFileInfo? Stat(RootedPath path) => inner.Stat(path);
        public RootedPath Realpath(RootedPath path) => inner.Realpath(path);
    }

    private static Exception? tryNewRequestFileSystem(RequestFileSystem @params, IFS @base, string currentDirectory)
    {
        FileChangeSummary fileChanges = default;
        return RequestFS.NewForUpdate(@params, @base, TsPathUtil.RootedDirectoryPathFromAbsolute(currentDirectory), ref fileChanges).err;
    }

    private static IFS NewForUpdate(RequestFileSystem @params, IFS @base, string currentDirectory, ref FileChangeSummary fileChanges)
    {
        (IFS? fileSystem, Exception? err) = RequestFS.NewForUpdate(@params, @base, TsPathUtil.RootedDirectoryPathFromAbsolute(currentDirectory), ref fileChanges);
        Assert.Null(err);
        return fileSystem!;
    }

    private static RequestFS newRequestFileSystem(RequestFileSystem @params, IFS @base, string currentDirectory) => newLayeredRequestFileSystem(@params, @base, currentDirectory);

    private static RequestFS newLayeredRequestFileSystem(RequestFileSystem @params, IFS @base, string currentDirectory)
    {
        FileChangeSummary fileChanges = default;
        return Assert.IsType<RequestFS>(NewForUpdate(@params, @base, currentDirectory, ref fileChanges));
    }

    private static void verifyCompactionWithoutHostReads(RequestFS layer, TrackingFS host, string[] paths)
    {
        RequestFS compacted = newRequestFileSystem(new RequestFileSystem { Kind = RequestFileSystem.KindLayer }, layer, layer.currentDirectory.AsString());
        verify("FileExists", (fileSystem, path) => fileSystem.FileExists((RootedFilePath)path).ToString());
        verify("DirectoryExists", (fileSystem, path) => fileSystem.DirectoryExists((RootedDirectoryPath)path).ToString());
        verify("ReadFile", (fileSystem, path) => fileSystem.ReadFile((RootedFilePath)path).ToString());
        verify("Realpath", (fileSystem, path) => fileSystem.Realpath((RootedPath)path).AsString());
        verify("GetAccessibleEntries", (fileSystem, path) =>
        {
            Entries entries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)path);
            return $"{string.Join(' ', entries.Files)} | {string.Join(' ', entries.Directories)} | {string.Join(' ', (entries.Symlinks ?? []).Order(StringComparer.Ordinal))}";
        });
        verify("Stat", (fileSystem, path) => fileSystem.Stat((RootedPath)path) is { } info ? $"{info.Name} {info.Size} {info.Mode} {info.ModTime.Ticks} {info.IsDir} {info.Sys}" : "");

        void verify(string name, Func<IFS, string, string> run)
        {
            foreach (string path in paths)
            {
                foreach (RootedPath seen in host.SeenFiles.Keys()) host.SeenFiles.Delete(seen);
                string expected = run(layer, path);
                if (!host.SeenFiles.IsEmpty()) continue;
                string actual = run(compacted, path);
                Assert.True(host.SeenFiles.IsEmpty(), $"{name}({path})");
                Assert.Equal(expected, actual);
            }
        }
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/project/snapshotfs_test.go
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

public sealed class SnapshotFSTests
{
    private static SnapshotFSBuilder newSnapshotFSBuilder(IFS fs, Dictionary<PathKey, Overlay> previousOverlays, Dictionary<PathKey, Overlay> overlays, Dictionary<PathKey, CachedFile> cacheFiles, Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>> cacheDirectories, Dictionary<PathKey, RealpathAliasSet> nodeModulesRealpathAliases, PositionEncodingKind positionEncoding)
    {
        _ = previousOverlays;
        var layeredFS = OverlayFS.Layer(fs, overlays ?? [], positionEncoding);
        return new SnapshotFSBuilder(layeredFS, cacheFiles, cacheDirectories, nodeModulesRealpathAliases);
    }

    private static LayeredFileSystem newTestLayeredFileSystem(IFS fs)
    {
        return new OverlayFS(fs, [], PositionEncodingKind.UTF16);
    }

    private static Snapshot newSnapshot(SnapshotFS fs) =>
        new(new SnapshotHost(new SessionInit { Options = new SessionOptions { CurrentDirectory = (RootedDirectoryPath)"/" }, FS = VfsTestUtil.FromMap(new Dictionary<string, string>(), fs.fs.CaseSensitivity()) }), 1, fs)
        {
            ProjectCollection = new ProjectCollection(fs.fs.CaseSensitivity(), []),
            ConfigFileRegistry = new ConfigFileRegistry(),
        };

    private sealed class countingHandleFileSystem(LayeredFileSystem fs, string text) : LayeredFileSystem
    {
        public int getFileByPathCalls;
        public int readFileCalls;

        public string content => text;

        public FileHandle GetFile(RootedFilePath fileName) => GetFileByPath(fileName, CaseSensitivity().PathKey(fileName.AsPath()));

        public FileHandle GetFileByPath(RootedFilePath fileName, PathKey path)
        {
            getFileByPathCalls++;
            return new CachedFile(fileName, content);
        }

        public (string contents, bool ok) ReadFile(RootedFilePath path)
        {
            readFileCalls++;
            return (content, true);
        }

        public Dictionary<PathKey, Overlay> Overlays() => fs.Overlays();

        public CaseSensitivity CaseSensitivity() => fs.CaseSensitivity();

        public bool FileExists(RootedFilePath path) => fs.FileExists(path);

        public Exception WriteFile(RootedFilePath path, string data) => fs.WriteFile(path, data);

        public Exception AppendFile(RootedFilePath path, string data) => fs.AppendFile(path, data);

        public Exception Remove(RootedPath path) => fs.Remove(path);

        public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => fs.Chtimes(path, aTime, mTime);

        public bool DirectoryExists(RootedDirectoryPath path) => fs.DirectoryExists(path);

        public Entries GetAccessibleEntries(RootedDirectoryPath path) => fs.GetAccessibleEntries(path);

        public IFileInfo Stat(RootedPath path) => fs.Stat(path);

        public RootedPath Realpath(RootedPath path) => fs.Realpath(path);
    }

    [Fact]
    public void SnapshotFSBuilderCachesReturnedSourceHandle()
    {
        var fileSystem = new countingHandleFileSystem(
            newTestLayeredFileSystem(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive)), "export const value = 1;");
        var builder = new SnapshotFSBuilder(fileSystem, null, null, null);

        var file = builder.GetFile((RootedFilePath)"/src/index.ts");
        Assert.NotNull(file);
        Assert.Equal(fileSystem.content, file.Content());
        Assert.True(builder.GetFile((RootedFilePath)"/src/index.ts") == file);
        Assert.Equal(1, fileSystem.getFileByPathCalls);
        Assert.Equal(0, fileSystem.readFileCalls);
    }

    public sealed class SnapshotFSBuilderTests
    {
        [Fact]
        public void BuildsDirectoryTreeOnFileAdd()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "const foo = 1;",
            }, CaseSensitivity.CaseInsensitive);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // overlays
            // nodeModulesRealpathAliases

            // Read the file to add it to the cacheFiles
            var fh = builder.GetFile((RootedFilePath)"/src/foo.ts");
            Assert.NotNull(fh);
            Assert.Equal("const foo = 1;", fh.Content());

            // Finalize and check directories
            var (snapshot, changed) = builder.Finalize();
            Assert.True(changed, "should have changed");

            // Check that directory structure was built
            // /src should contain /src/foo.ts
            var ok = snapshot.cacheDirectories.TryGetValue((PathKey)"/src", out var srcDir);
            Assert.True(ok, "/src directory should exist");
            var hasFoo = srcDir.ContainsKey((PathKey)"/src/foo.ts");
            Assert.True(hasFoo, "/src should contain /src/foo.ts");

            // / should contain /src
            ok = snapshot.cacheDirectories.TryGetValue((PathKey)"/", out var rootDir);
            Assert.True(ok, "/ directory should exist");
            var hasSrc = rootDir.ContainsKey((PathKey)"/src");
            Assert.True(hasSrc, "/ should contain /src");
        }

        [Fact]
        public void BuildsNestedDirectoryTree()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/nested/deep/file.ts"] = "export const x = 1;",
            }, CaseSensitivity.CaseInsensitive);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // overlays
            // nodeModulesRealpathAliases

            // Read the file to add it to the cacheFiles
            var fh = builder.GetFile((RootedFilePath)"/src/nested/deep/file.ts");
            Assert.NotNull(fh);

            var (snapshot, changed) = builder.Finalize();
            Assert.True(changed, "should have changed");

            // Check the complete directory tree
            var hasFile = snapshot.cacheDirectories[(PathKey)"/src/nested/deep"].ContainsKey((PathKey)"/src/nested/deep/file.ts");
            Assert.True(hasFile);
            var hasDeep = snapshot.cacheDirectories[(PathKey)"/src/nested"].ContainsKey((PathKey)"/src/nested/deep");
            Assert.True(hasDeep);
            var hasNested = snapshot.cacheDirectories[(PathKey)"/src"].ContainsKey((PathKey)"/src/nested");
            Assert.True(hasNested);
            var hasSrc = snapshot.cacheDirectories[(PathKey)"/"].ContainsKey((PathKey)"/src");
            Assert.True(hasSrc);
        }

        [Fact]
        public void RemovesDirectoryEntriesOnFileDelete()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "const foo = 1;",
            }, CaseSensitivity.CaseInsensitive);

            // Start with existing cacheFiles and directories
            var existingCacheFiles = new Dictionary<PathKey, CachedFile>
            {
                [(PathKey)"/src/foo.ts"] = new CachedFile((RootedFilePath)"/src/foo.ts", "const foo = 1;"),
            };
            var existingDirs = new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
            {
                [(PathKey)"/"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src"] = "src",
                },
                [(PathKey)"/src"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src/foo.ts"] = "foo.ts",
                },
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                existingCacheFiles,
                existingDirs,
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // overlays
            // nodeModulesRealpathAliases

            // Mark the file for deletion by loading and deleting
            var (entry, ok) = builder.cacheFiles.Load((PathKey)"/src/foo.ts");
            if (ok)
            {
                entry.Delete();
            }

            var (snapshot, changed) = builder.Finalize();
            Assert.True(changed, "should have changed");

            // File should be deleted
            var hasFile = snapshot.cacheFiles.ContainsKey((PathKey)"/src/foo.ts");
            Assert.False(hasFile, "file should be deleted");

            // Directory tree should be cleaned up
            var hasSrcDir = snapshot.cacheDirectories.ContainsKey((PathKey)"/src");
            Assert.False(hasSrcDir, "/src directory should be removed");

            var hasRootDir = snapshot.cacheDirectories.ContainsKey((PathKey)"/");
            Assert.False(hasRootDir, "root directory should be removed");
        }

        [Fact]
        public void RemovesOnlyEmptyDirectoriesOnFileDelete()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "const foo = 1;",
                ["/src/bar.ts"] = "const bar = 2;",
            }, CaseSensitivity.CaseInsensitive);

            // Start with existing cacheFiles and directories
            var existingCacheFiles = new Dictionary<PathKey, CachedFile>
            {
                [(PathKey)"/src/foo.ts"] = new CachedFile((RootedFilePath)"/src/foo.ts", "const foo = 1;"),
                [(PathKey)"/src/bar.ts"] = new CachedFile((RootedFilePath)"/src/bar.ts", "const bar = 2;"),
            };
            var existingDirs = new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
            {
                [(PathKey)"/"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src"] = "src",
                },
                [(PathKey)"/src"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src/foo.ts"] = "foo.ts",
                    [(PathKey)"/src/bar.ts"] = "bar.ts",
                },
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                existingCacheFiles,
                existingDirs,
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // overlays
            // nodeModulesRealpathAliases

            // Delete only foo.ts
            var (entry, ok) = builder.cacheFiles.Load((PathKey)"/src/foo.ts");
            if (ok)
            {
                entry.Delete();
            }

            var (snapshot, changed) = builder.Finalize();
            Assert.True(changed, "should have changed");

            // foo.ts should be deleted
            var hasFile = snapshot.cacheFiles.ContainsKey((PathKey)"/src/foo.ts");
            Assert.False(hasFile, "foo.ts should be deleted");

            // bar.ts should still exist
            var hasBar = snapshot.cacheFiles.ContainsKey((PathKey)"/src/bar.ts");
            Assert.True(hasBar, "bar.ts should still exist");

            // /src directory should still exist with bar.ts
            var hasSrcDir = snapshot.cacheDirectories.TryGetValue((PathKey)"/src", out var srcDir);
            Assert.True(hasSrcDir, "/src directory should still exist");
            var hasFoo = srcDir.ContainsKey((PathKey)"/src/foo.ts");
            Assert.False(hasFoo, "/src should not contain foo.ts");
            var hasBarInDir = srcDir.ContainsKey((PathKey)"/src/bar.ts");
            Assert.True(hasBarInDir, "/src should contain bar.ts");

            // root should still contain /src
            var hasRootDir = snapshot.cacheDirectories.TryGetValue((PathKey)"/", out var rootDir);
            Assert.True(hasRootDir, "root directory should still exist");
            var hasSrc = rootDir.ContainsKey((PathKey)"/src");
            Assert.True(hasSrc, "root should contain /src");
        }

        [Fact]
        public void AddsFileToExistingDirectory()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "const foo = 1;",
                ["/src/bar.ts"] = "const bar = 2;",
            }, CaseSensitivity.CaseInsensitive);

            // Start with existing file and directories
            var existingCacheFiles = new Dictionary<PathKey, CachedFile>
            {
                [(PathKey)"/src/foo.ts"] = new CachedFile((RootedFilePath)"/src/foo.ts", "const foo = 1;"),
            };
            var existingDirs = new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
            {
                [(PathKey)"/"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src"] = "src",
                },
                [(PathKey)"/src"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src/foo.ts"] = "foo.ts",
                },
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                existingCacheFiles,
                existingDirs,
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // overlays
            // nodeModulesRealpathAliases

            // Read bar.ts to add it
            var fh = builder.GetFile((RootedFilePath)"/src/bar.ts");
            Assert.NotNull(fh);

            var (snapshot, changed) = builder.Finalize();
            Assert.True(changed, "should have changed");

            // /src should contain both files
            var srcDir = snapshot.cacheDirectories[(PathKey)"/src"];
            var hasFoo = srcDir.ContainsKey((PathKey)"/src/foo.ts");
            Assert.True(hasFoo, "/src should contain foo.ts");
            var hasBar = srcDir.ContainsKey((PathKey)"/src/bar.ts");
            Assert.True(hasBar, "/src should contain bar.ts");
        }

        [Fact]
        public void NoChangeWhenNoFilesAddedOrDeleted()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "const foo = 1;",
            }, CaseSensitivity.CaseInsensitive);

            var existingCacheFiles = new Dictionary<PathKey, CachedFile>
            {
                [(PathKey)"/src/foo.ts"] = new CachedFile((RootedFilePath)"/src/foo.ts", "const foo = 1;"),
            };
            var existingDirs = new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
            {
                [(PathKey)"/"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src"] = "src",
                },
                [(PathKey)"/src"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src/foo.ts"] = "foo.ts",
                },
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                existingCacheFiles,
                existingDirs,
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // overlays
            // nodeModulesRealpathAliases

            // Don't add or delete any files
            var (snapshot, changed) = builder.Finalize();
            Assert.False(changed, "should not have changed");

            // Directories should remain the same
            var srcDir = snapshot.cacheDirectories[(PathKey)"/src"];
            var hasFoo = srcDir.ContainsKey((PathKey)"/src/foo.ts");
            Assert.True(hasFoo);
        }

        [Fact]
        public void OverlayFilesAreReturnedOverDiskFiles()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "const foo = 1;",
            }, CaseSensitivity.CaseInsensitive);

            var overlays = new Dictionary<PathKey, Overlay>
            {
                [(PathKey)"/src/foo.ts"] = new Overlay((RootedFilePath)"/src/foo.ts", "const foo = 999;", 0, ScriptKind.TS),
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                overlays,
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // nodeModulesRealpathAliases

            // Should return overlay content
            var fh = builder.GetFile((RootedFilePath)"/src/foo.ts");
            Assert.NotNull(fh);
            Assert.Equal("const foo = 999;", fh.Content());
        }

        [Fact]
        public void MultipleFilesAddedAndDeletedInSingleCycle()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/a.ts"] = "const a = 1;",
                ["/src/b.ts"] = "const b = 2;",
                ["/lib/utils.ts"] = "export const util = 1;",
                ["/lib/helpers.ts"] = "export const helper = 1;",
                ["/other/single.ts"] = "const single = 1;",
            }, CaseSensitivity.CaseInsensitive);

            // Start with some existing files
            var existingCacheFiles = new Dictionary<PathKey, CachedFile>
            {
                [(PathKey)"/src/a.ts"] = new CachedFile((RootedFilePath)"/src/a.ts", "const a = 1;"),
                [(PathKey)"/other/single.ts"] = new CachedFile((RootedFilePath)"/other/single.ts", "const single = 1;"),
            };
            var existingDirs = new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
            {
                [(PathKey)"/"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src"] = "src",
                    [(PathKey)"/other"] = "other",
                },
                [(PathKey)"/src"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/src/a.ts"] = "a.ts",
                },
                [(PathKey)"/other"] = new Dirty.CloneableMap<PathKey, string>
                {
                    [(PathKey)"/other/single.ts"] = "single.ts",
                },
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                existingCacheFiles,
                existingDirs,
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // overlays
            // nodeModulesRealpathAliases

            // Add new files
            var fh = builder.GetFile((RootedFilePath)"/src/b.ts");
            Assert.NotNull(fh);
            fh = builder.GetFile((RootedFilePath)"/lib/utils.ts");
            Assert.NotNull(fh);
            fh = builder.GetFile((RootedFilePath)"/lib/helpers.ts");
            Assert.NotNull(fh);

            // Delete existing files
            var (entry, ok) = builder.cacheFiles.Load((PathKey)"/src/a.ts");
            if (ok)
            {
                entry.Delete();
            }
            (entry, ok) = builder.cacheFiles.Load((PathKey)"/other/single.ts");
            if (ok)
            {
                entry.Delete();
            }

            var (snapshot, changed) = builder.Finalize();
            Assert.True(changed, "should have changed");

            // Verify deleted files are gone
            var hasA = snapshot.cacheFiles.ContainsKey((PathKey)"/src/a.ts");
            Assert.False(hasA, "/src/a.ts should be deleted");
            var hasSingle = snapshot.cacheFiles.ContainsKey((PathKey)"/other/single.ts");
            Assert.False(hasSingle, "/other/single.ts should be deleted");

            // Verify added files exist
            var hasB = snapshot.cacheFiles.ContainsKey((PathKey)"/src/b.ts");
            Assert.True(hasB, "/src/b.ts should exist");
            var hasUtils = snapshot.cacheFiles.ContainsKey((PathKey)"/lib/utils.ts");
            Assert.True(hasUtils, "/lib/utils.ts should exist");
            var hasHelpers = snapshot.cacheFiles.ContainsKey((PathKey)"/lib/helpers.ts");
            Assert.True(hasHelpers, "/lib/helpers.ts should exist");

            // Verify /other directory is cleaned up (was only entry deleted)
            var hasOther = snapshot.cacheDirectories.ContainsKey((PathKey)"/other");
            Assert.False(hasOther, "/other directory should be removed");

            // Verify /src still exists with b.ts (a.ts deleted, b.ts added)
            var hasSrc = snapshot.cacheDirectories.TryGetValue((PathKey)"/src", out var srcDir);
            Assert.True(hasSrc, "/src directory should exist");
            var hasAInDir = srcDir.ContainsKey((PathKey)"/src/a.ts");
            Assert.False(hasAInDir, "/src should not contain a.ts");
            var hasBInDir = srcDir.ContainsKey((PathKey)"/src/b.ts");
            Assert.True(hasBInDir, "/src should contain b.ts");

            // Verify /lib was created with both files
            var hasLib = snapshot.cacheDirectories.TryGetValue((PathKey)"/lib", out var libDir);
            Assert.True(hasLib, "/lib directory should exist");
            var hasUtilsInDir = libDir.ContainsKey((PathKey)"/lib/utils.ts");
            Assert.True(hasUtilsInDir, "/lib should contain utils.ts");
            var hasHelpersInDir = libDir.ContainsKey((PathKey)"/lib/helpers.ts");
            Assert.True(hasHelpersInDir, "/lib should contain helpers.ts");

            // Verify root contains /src and /lib but not /other
            var rootDir = snapshot.cacheDirectories[(PathKey)"/"];
            var hasSrcInRoot = rootDir.ContainsKey((PathKey)"/src");
            Assert.True(hasSrcInRoot, "root should contain /src");
            var hasLibInRoot = rootDir.ContainsKey((PathKey)"/lib");
            Assert.True(hasLibInRoot, "root should contain /lib");
            var hasOtherInRoot = rootDir.ContainsKey((PathKey)"/other");
            Assert.False(hasOtherInRoot, "root should not contain /other");
        }

        [Fact]
        public void OverlayDirectoriesAreComputedFromOverlays()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive);

            var overlays = new Dictionary<PathKey, Overlay>
            {
                [(PathKey)"/src/overlay.ts"] = new Overlay((RootedFilePath)"/src/overlay.ts", "const x = 1;", 0, ScriptKind.TS),
                [(PathKey)"/src/nested/deep.ts"] = new Overlay((RootedFilePath)"/src/nested/deep.ts", "const y = 2;", 0, ScriptKind.TS),
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                overlays,
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // nodeModulesRealpathAliases

            var srcEntries = builder.GetAccessibleEntries((RootedDirectoryPath)"/src");
            Assert.True(srcEntries.Files.Contains("overlay.ts"), "/src should contain overlay.ts");
            Assert.True(srcEntries.Directories.Contains("nested"), "/src should contain nested/");

            var nestedEntries = builder.GetAccessibleEntries((RootedDirectoryPath)"/src/nested");
            Assert.True(nestedEntries.Files.Contains("deep.ts"), "/src/nested should contain deep.ts");

            var rootEntries = builder.GetAccessibleEntries((RootedDirectoryPath)"/");
            Assert.True(rootEntries.Directories.Contains("src"), "/ should contain /src");
        }

        [Fact]
        public void GetAccessibleEntriesCombinesDiskAndOverlay()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/disk.ts"] = "const disk = 1;",
            }, CaseSensitivity.CaseInsensitive);

            var overlays = new Dictionary<PathKey, Overlay>
            {
                [(PathKey)"/src/overlay.ts"] = new Overlay((RootedFilePath)"/src/overlay.ts", "const overlay = 1;", 0, ScriptKind.TS),
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                overlays,
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // nodeModulesRealpathAliases

            var entries = builder.GetAccessibleEntries((RootedDirectoryPath)"/src");

            // Should contain both disk file and overlay file (both as basenames)
            Assert.True(entries.Files.Contains("disk.ts"), "should contain disk.ts");
            Assert.True(entries.Files.Contains("overlay.ts"), "should contain overlay.ts");
        }

        [Fact]
        public void GetAccessibleEntriesIsSafeUnderConcurrentCalls()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/a.ts"] = "",
                ["/src/b.ts"] = "",
                ["/src/c.ts"] = "",
                ["/src/d.ts"] = "",
                ["/src/e.ts"] = "",
            }, CaseSensitivity.CaseInsensitive);

            var overlays = new Dictionary<PathKey, Overlay>
            {
                [(PathKey)"/src/overlay.ts"] = new Overlay((RootedFilePath)"/src/overlay.ts", "", 0, ScriptKind.TS),
            };

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                overlays,
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            // prevOverlays
            // nodeModulesRealpathAliases

            _ = builder.fs.GetAccessibleEntries((RootedDirectoryPath)"/src");

            Parallel.For(0, 50, _ => builder.GetAccessibleEntries((RootedDirectoryPath)"/src"));

            // Sanity: the overlay is still reported after all the concurrent calls.
            var entries = builder.GetAccessibleEntries((RootedDirectoryPath)"/src");
            Assert.True(entries.Files.Contains("overlay.ts"), "should contain overlay.ts");
        }
    }

    [Fact]
    public void GetFileReturnsOverlayFile()
    {
        var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/src/foo.ts"] = "disk content",
        }, CaseSensitivity.CaseInsensitive);

        var overlays = new Dictionary<PathKey, Overlay>
        {
            [(PathKey)"/src/foo.ts"] = new Overlay((RootedFilePath)"/src/foo.ts", "overlay content", 0, ScriptKind.TS),
        };
        var overlayFS = new OverlayFS(testFS, overlays, PositionEncodingKind.UTF16);

        var snapshot = new SnapshotFS(overlayFS, new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

        var fh = snapshot.GetFile((RootedFilePath)"/src/foo.ts");
        Assert.NotNull(fh);
        Assert.Equal("overlay content", fh.Content());
    }

    [Fact]
    public void GetFileReturnsDiskFileWhenNotInOverlay()
    {
        var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/src/foo.ts"] = "disk content",
        }, CaseSensitivity.CaseInsensitive);

        var cacheFiles = new Dictionary<PathKey, CachedFile>
        {
            [(PathKey)"/src/foo.ts"] = new CachedFile((RootedFilePath)"/src/foo.ts", "disk content"),
        };

        var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), cacheFiles, new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

        var fh = snapshot.GetFile((RootedFilePath)"/src/foo.ts");
        Assert.NotNull(fh);
        Assert.Equal("disk content", fh.Content());
    }

    [Fact]
    public void GetFileReadsFromFsWhenNotCached()
    {
        var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/src/foo.ts"] = "fs content",
        }, CaseSensitivity.CaseInsensitive);

        var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

        var fh = snapshot.GetFile((RootedFilePath)"/src/foo.ts");
        Assert.NotNull(fh);
        Assert.Equal("fs content", fh.Content());
    }

    [Fact]
    public void GetFileReturnsNilForNonExistentFile()
    {
        var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive);

        var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

        var fh = snapshot.GetFile((RootedFilePath)"/src/nonexistent.ts");
        Assert.Null(fh);
    }

    [Fact]
    public void IsOpenFileReturnsTrueForOverlays()
    {
        var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive);

        var overlays = new Dictionary<PathKey, Overlay>
        {
            [(PathKey)"/src/foo.ts"] = new Overlay((RootedFilePath)"/src/foo.ts", "overlay content", 0, ScriptKind.TS),
        };

        var overlayFS = new OverlayFS(testFS, overlays, PositionEncodingKind.UTF16);
        Assert.True(overlayFS.GetFile((RootedFilePath)"/src/foo.ts").IsOverlay(), "overlay file should be open");
        Assert.Null(overlayFS.GetFile((RootedFilePath)"/src/bar.ts"));
    }

    [Fact]
    public void GetFileByPathUsesProvidedPath()
    {
        var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/src/foo.ts"] = "disk content",
        }, CaseSensitivity.CaseInsensitive);

        var overlays = new Dictionary<PathKey, Overlay>
        {
            [(PathKey)"/src/foo.ts"] = new Overlay((RootedFilePath)"/src/foo.ts", "overlay content", 0, ScriptKind.TS),
        };
        var overlayFS = new OverlayFS(testFS, overlays, PositionEncodingKind.UTF16);

        var snapshot = new SnapshotFS(overlayFS, new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

        // GetFileByPath should use the provided path directly
        var fh = snapshot.GetFileByPath((RootedFilePath)"/src/foo.ts", (PathKey)"/src/foo.ts");
        Assert.NotNull(fh);
        Assert.Equal("overlay content", fh.Content());
    }

    [Fact]
    public void GetAccessibleEntriesCombinesDiskAndOverlayDirectories()
    {
        var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive);

        var overlays = new Dictionary<PathKey, Overlay>
        {
            [(PathKey)"/src/overlay.ts"] = new Overlay((RootedFilePath)"/src/overlay.ts", "overlay content", 0, ScriptKind.TS),
        };
        var overlayFS = new OverlayFS(testFS, overlays, PositionEncodingKind.UTF16);
        var cacheFiles = new Dictionary<PathKey, CachedFile>
        {
            [(PathKey)"/src/disk.ts"] = new CachedFile((RootedFilePath)"/src/disk.ts", "disk content"),
        };
        var cacheDirectories = new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
        {
            [(PathKey)"/"] = new Dirty.CloneableMap<PathKey, string>
            {
                [(PathKey)"/src"] = "src",
            },
            [(PathKey)"/src"] = new Dirty.CloneableMap<PathKey, string>
            {
                [(PathKey)"/src/disk.ts"] = "disk.ts",
            },
        };

        var snapshot = new SnapshotFS(overlayFS, cacheFiles, cacheDirectories, null);

        var entries = snapshot.GetAccessibleEntries((RootedDirectoryPath)"/src");

        // Should contain both disk file and overlay file (both as basenames)
        Assert.True(entries.Files.Contains("disk.ts"), "should contain disk.ts");
        Assert.True(entries.Files.Contains("overlay.ts"), "should contain overlay.ts");
    }

    public sealed class SourceFSTests
    {
        [Fact]
        public void TracksFilesWhenTrackingEnabled()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "content",
            }, CaseSensitivity.CaseInsensitive);

            var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

            var sourceFS = new SourceFS(true, snapshot);
            /* tracking */

            // File should not be seen yet
            Assert.False(sourceFS.SeenFile((PathKey)"/src/foo.ts"));

            // Read the file
            var fh = sourceFS.GetFile((RootedFilePath)"/src/foo.ts");
            Assert.NotNull(fh);

            // Now it should be seen
            Assert.True(sourceFS.SeenFile((PathKey)"/src/foo.ts"));
        }

        [Fact]
        public void DoesNotTrackFilesWhenTrackingDisabled()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "content",
            }, CaseSensitivity.CaseInsensitive);

            var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

            var sourceFS = new SourceFS(false, snapshot);
            /* tracking */

            // Read the file
            var fh = sourceFS.GetFile((RootedFilePath)"/src/foo.ts");
            Assert.NotNull(fh);

            // Should not be seen since tracking is disabled
            Assert.False(sourceFS.SeenFile((PathKey)"/src/foo.ts"));
        }

        [Fact]
        public void DisableTrackingStopsTracking()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "content",
                ["/src/bar.ts"] = "content",
            }, CaseSensitivity.CaseInsensitive);

            var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

            var sourceFS = new SourceFS(true, snapshot);
            /* tracking */

            // Read foo while tracking
            sourceFS.GetFile((RootedFilePath)"/src/foo.ts");
            Assert.True(sourceFS.SeenFile((PathKey)"/src/foo.ts"));

            // Disable tracking
            sourceFS.DisableTracking();

            // Read bar after tracking disabled
            sourceFS.GetFile((RootedFilePath)"/src/bar.ts");
            Assert.False(sourceFS.SeenFile((PathKey)"/src/bar.ts"));
        }

        [Fact]
        public void FileExistsReturnsTrueForFilesInSource()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "content",
            }, CaseSensitivity.CaseInsensitive);

            var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

            var sourceFS = new SourceFS(false, snapshot);
            /* tracking */

            Assert.True(sourceFS.FileExists((RootedFilePath)"/src/foo.ts"));
            Assert.False(sourceFS.FileExists((RootedFilePath)"/src/nonexistent.ts"));
        }

        [Fact]
        public void ReadFileReturnsContentForFilesInSource()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/src/foo.ts"] = "file content",
            }, CaseSensitivity.CaseInsensitive);

            var snapshot = new SnapshotFS(newTestLayeredFileSystem(testFS), new Dictionary<PathKey, CachedFile>(), new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(), null);

            var sourceFS = new SourceFS(false, snapshot);
            /* tracking */

            var (content, ok) = sourceFS.ReadFile((RootedFilePath)"/src/foo.ts");
            Assert.True(ok);
            Assert.Equal("file content", content);

            (_, ok) = sourceFS.ReadFile((RootedFilePath)"/src/nonexistent.ts");
            Assert.False(ok);
        }
    }

    public sealed class AutoImportBuilderFSTests
    {
        // This test demonstrates that autoImportBuilderFS stores files in untrackedFiles keyed
        // by the path derived from the filename. When module resolution reads a file via its
        // symlink path, the file is cached at the symlink path key. If the file is subsequently
        // requested by its realpath (which is the typical case after module resolution resolves
        // the symlink), the cache is bypassed. If the file was deleted from disk between those
        // two operations, the realpath read fails and returns nil. This is the mechanism behind
        // the nil source file crash in aliasResolver.GetSourceFile.
        [Fact]
        public void SymlinkCacheMismatchFileCachedAtSymlinkPathMissedAtRealpathAfterDeletion()
        {
            // Create a VFS with a real file and a symlinked directory pointing to it.
            // /real/pkg/index.d.ts is the real file.
            // /project/node_modules/pkg is a symlink to /real/pkg.
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/real/pkg/index.d.ts"] = "export declare const x: number;",
                ["/project/node_modules/pkg"] = MapFS.Symlink("/real/pkg"),
            }, CaseSensitivity.CaseSensitive);

            // Verify symlink works as expected
            var symlinkPath = (RootedFilePath)"/project/node_modules/pkg/index.d.ts";
            var realpathPath = TsPathUtil.RootedFilePathFromPath(testFS.Realpath(symlinkPath.AsPath()));
            Assert.Equal((RootedFilePath)"/real/pkg/index.d.ts", realpathPath);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            // nodeModulesRealpathAliases

            var autoImportFS = new AutoImportBuilderFS(builder);

            // Step 1: Read the file via its symlink path (simulating what module resolution does
            // during FileExists). This caches the file in untrackedFiles at the symlink path key.
            var fh = autoImportFS.GetFile(symlinkPath);
            Assert.NotNull(fh);
            Assert.Equal("export declare const x: number;", fh.Content());

            // Step 2: Simulate a file deletion from disk (e.g., npm install running concurrently).
            // This deletes both the real file and effectively breaks the symlink.
            var err = testFS.Remove((RootedPath)"/real/pkg/index.d.ts");
            Assert.Null(err);

            // Step 3: Request the file by its realpath (simulating what GetSourceFile does after
            // the checker resolves the module). This bypasses the symlink-path cache entry in
            // untrackedFiles because the realpath has a different key.
            var fh2 = autoImportFS.GetFile(realpathPath);
            // The file was cached at the symlink path, but the realpath lookup misses the cache
            // and goes to disk where the file is now deleted. This returns nil.
            Assert.Null(fh2);
        }
    }

    public sealed class RealpathAliasLifecycleTests
    {
        [Fact]
        public void AliasRecordedWhenReadingSymlinkedNodeModulesFile()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib", "main": "index.js"}""",
                ["/packages/mylib/index.d.ts"] = "export declare const x: number;",
                ["/project/node_modules/nolink/package.json"] = """{"name": "nolink"}""",
            }, CaseSensitivity.CaseInsensitive);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);

            // Read a file through the symlink — should record an alias.
            var fh = builder.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            Assert.NotNull(fh);
            Assert.Equal("""{"name": "mylib", "main": "index.js"}""", fh.Content());

            // Read a non-symlinked node_modules file — should NOT record an alias.
            var fh2 = builder.GetFile((RootedFilePath)"/project/node_modules/nolink/package.json");
            Assert.NotNull(fh2);

            var (snapshot, _) = builder.Finalize();

            // Alias exists for the symlinked file.
            var ok = snapshot.nodeModulesRealpathAliases.TryGetValue((PathKey)"/packages/mylib/package.json", out var aliases);
            Assert.True(ok, "alias should exist for realpath of symlinked file");
            Assert.True(aliases.paths.ContainsKey((PathKey)"/project/node_modules/mylib/package.json"));

            // No alias for the non-symlinked file.
            ok = snapshot.nodeModulesRealpathAliases.ContainsKey((PathKey)"/project/node_modules/nolink/package.json");
            Assert.False(ok, "no alias should exist for non-symlinked file");
        }

        [Fact]
        public void NoAliasRecordedForFilesOutsideNodeModules()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/link"] = MapFS.Symlink("/elsewhere"),
                ["/elsewhere/index.ts"] = "export const x = 1;",
            }, CaseSensitivity.CaseInsensitive);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);

            var fh = builder.GetFile((RootedFilePath)"/project/link/index.ts");
            Assert.NotNull(fh);

            var (snapshot, _) = builder.Finalize();
            Assert.Empty(snapshot.nodeModulesRealpathAliases);
        }

        [Fact]
        public void AliasesCarriedOverAcrossSnapshots()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
            }, CaseSensitivity.CaseInsensitive);

            // Build first snapshot.
            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            var (snapshot1, _) = builder1.Finalize();

            // Build second snapshot from the first, without reading the file again.
            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);
            var (snapshot2, _) = builder2.Finalize();

            // Alias should still be present.
            var ok = snapshot2.nodeModulesRealpathAliases.TryGetValue((PathKey)"/packages/mylib/package.json", out var aliases);
            Assert.True(ok, "alias should survive across snapshots");
            Assert.True(aliases.paths.ContainsKey((PathKey)"/project/node_modules/mylib/package.json"));
        }

        [Fact]
        public void AliasPrunedWhenSymlinkedFileIsDeleted()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
                ["/packages/mylib/index.d.ts"] = "export declare const x: number;",
            }, CaseSensitivity.CaseInsensitive);

            // Build first snapshot — read both files.
            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/index.d.ts");
            var (snapshot1, _) = builder1.Finalize();

            // Both should be aliased under the same realpath directory but separate files.
            var ok = snapshot1.nodeModulesRealpathAliases.ContainsKey((PathKey)"/packages/mylib/package.json");
            Assert.True(ok);
            ok = snapshot1.nodeModulesRealpathAliases.ContainsKey((PathKey)"/packages/mylib/index.d.ts");
            Assert.True(ok);

            // Build second snapshot — delete one file via markDirtyFiles.
            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);

            // Simulate deletion of index.d.ts from the disk file cache.
            Dirty.SyncMapEntry<PathKey, CachedFile> entry = null;
            (entry, ok) = builder2.cacheFiles.Load((PathKey)"/project/node_modules/mylib/index.d.ts");
            if (ok)
            {
                entry.Delete();
            }

            var (snapshot2, _) = builder2.Finalize();

            // package.json alias should remain.
            ok = snapshot2.nodeModulesRealpathAliases.TryGetValue((PathKey)"/packages/mylib/package.json", out var aliases);
            Assert.True(ok, "package.json alias should survive");
            Assert.True(aliases.paths.ContainsKey((PathKey)"/project/node_modules/mylib/package.json"));

            // index.d.ts alias should be fully pruned (empty set → removed from map).
            ok = snapshot2.nodeModulesRealpathAliases.ContainsKey((PathKey)"/packages/mylib/index.d.ts");
            Assert.False(ok, "index.d.ts alias should be pruned after deletion");
        }

        [Fact]
        public void MultipleSymlinksToSameRealpath()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/project/node_modules/alias"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
            }, CaseSensitivity.CaseInsensitive);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);

            // Read via both symlinks.
            var fh1 = builder.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            Assert.NotNull(fh1);
            var fh2 = builder.GetFile((RootedFilePath)"/project/node_modules/alias/package.json");
            Assert.NotNull(fh2);

            var (snapshot, _) = builder.Finalize();

            var ok = snapshot.nodeModulesRealpathAliases.TryGetValue((PathKey)"/packages/mylib/package.json", out var aliases);
            Assert.True(ok, "alias should exist");
            Assert.True(aliases.paths.ContainsKey((PathKey)"/project/node_modules/mylib/package.json"));
            Assert.True(aliases.paths.ContainsKey((PathKey)"/project/node_modules/alias/package.json"));
        }

        [Fact]
        public void MultipleSymlinksPrunedIndividually()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/project/node_modules/alias"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
            }, CaseSensitivity.CaseInsensitive);

            // Build first snapshot – read via both symlinks.
            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            builder1.GetFile((RootedFilePath)"/project/node_modules/alias/package.json");
            var (snapshot1, _) = builder1.Finalize();

            // Build second snapshot – delete ONE of the symlink disk entries.
            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);
            var (entry, ok) = builder2.cacheFiles.Load((PathKey)"/project/node_modules/alias/package.json");
            if (ok)
            {
                entry.Delete();
            }
            var (snapshot2, _) = builder2.Finalize();

            // The realpath alias set should still exist, but only contain the surviving symlink.
            ok = snapshot2.nodeModulesRealpathAliases.TryGetValue((PathKey)"/packages/mylib/package.json", out var aliases);
            Assert.True(ok, "alias set should still exist");
            Assert.True(aliases.paths.ContainsKey((PathKey)"/project/node_modules/mylib/package.json"), "surviving symlink should remain");
            Assert.False(aliases.paths.ContainsKey((PathKey)"/project/node_modules/alias/package.json"), "deleted symlink should be pruned");
        }

        [Fact]
        public void ExpandRealpathAliasesExpandsChangeEvents()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
            }, CaseSensitivity.CaseInsensitive);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            builder.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            var (snapshot, _) = builder.Finalize();

            // Simulate a watch event on the REALPATH.
            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Changed, (DocumentUri)"file:///packages/mylib/package.json");
            FileChangeSummary.Add(ref change.DiskChanged, (DocumentUri)"file:///packages/mylib/package.json");

            var expanded = snapshot.ExpandRealpathAliases(change);

            // Should now also contain the symlink path.
            Assert.True(expanded.Changed.Has((DocumentUri)"file:///packages/mylib/package.json"), "original event should remain");
            Assert.True(expanded.Changed.Has((DocumentUri)"file:///project/node_modules/mylib/package.json"), "symlink event should be added");
            Assert.True(expanded.DiskChanged.Has((DocumentUri)"file:///packages/mylib/package.json"), "original disk event should remain");
            Assert.True(expanded.DiskChanged.Has((DocumentUri)"file:///project/node_modules/mylib/package.json"), "symlink disk event should be added");
        }

        [Fact]
        public void ExpandRealpathAliasesExpandsDeleteEvents()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
            }, CaseSensitivity.CaseInsensitive);

            var builder = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            builder.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            var (snapshot, _) = builder.Finalize();

            // Simulate a delete watch event on the REALPATH.
            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Deleted, (DocumentUri)"file:///packages/mylib/package.json");

            var expanded = snapshot.ExpandRealpathAliases(change);

            Assert.True(expanded.Deleted.Has((DocumentUri)"file:///project/node_modules/mylib/package.json"), "symlink deletion should be added");
        }

        [Fact]
        public void DirectoryDeleteInvalidatesCachedRealpathAndAlias()
        {
            var realpath = (PathKey)"/packages/mylib/package.json";
            var aliasPath = (PathKey)"/project/node_modules/mylib/package.json";
            var aliasSet = new RealpathAliasSet();
            aliasSet.Add(aliasPath, (RootedFilePath)"/project/node_modules/mylib/package.json");
            var aliases = new Dictionary<PathKey, RealpathAliasSet> { [realpath] = aliasSet };
            var snapshotFS = new SnapshotFS(
                newTestLayeredFileSystem(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive)),
                new Dictionary<PathKey, CachedFile>
                {
                    [realpath] = new CachedFile((RootedFilePath)"/packages/mylib/package.json", """{"name":"mylib"}"""),
                    [aliasPath] = new CachedFile((RootedFilePath)"/project/node_modules/mylib/package.json", """{"name":"mylib"}"""),
                },
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
                {
                    [(PathKey)"/packages/mylib"] = new Dirty.CloneableMap<PathKey, string> { [realpath] = "package.json" },
                },
                aliases);
            var builder = newSnapshotFSBuilder(
                VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshotFS.cacheFiles,
                snapshotFS.cacheDirectories,
                aliases,
                PositionEncodingKind.UTF16);
            var snapshot = newSnapshot(snapshotFS);
            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Deleted, (DocumentUri)"file:///packages/mylib");

            change = snapshot.processFileChanges(builder, change, null, null, [], []);

            Assert.True(change.Deleted.Has((DocumentUri)"file:///packages/mylib/package.json"));
            Assert.True(change.Deleted.Has((DocumentUri)"file:///project/node_modules/mylib/package.json"));
            var (_, realpathCached) = builder.cacheFiles.Load(realpath);
            var (_, aliasCached) = builder.cacheFiles.Load(aliasPath);
            Assert.False(realpathCached);
            Assert.False(aliasCached);
        }

        [Fact]
        public void ExpandRealpathAliasesIsANoOpWithNoAliases()
        {
            var snapshot = new SnapshotFS(newTestLayeredFileSystem(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseInsensitive)), [], [], null);

            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Changed, (DocumentUri)"file:///some/file.ts");

            var expanded = snapshot.ExpandRealpathAliases(change);
            Assert.Equal(1, expanded.Changed.Len());
            Assert.True(expanded.Changed.Has((DocumentUri)"file:///some/file.ts"));
        }

        [Fact]
        public void CreatedCacheExpansionDoesNotChangeExcessiveEventClassification()
        {
            var files = new Dictionary<string, object>
            {
                ["/project/node_modules/pkg"] = MapFS.Symlink("/packages/pkg"),
                ["/project/src/index.ts"] = "export {}",
            };
            for (int i = 0; i < 1001; i++)
            {
                files["/packages/pkg/file" + i.ToString() + ".ts"] = "export {}";
            }
            var testFS = VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);
            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            for (int i = 0; i < 1001; i++)
            {
                Assert.NotNull(builder1.GetFile(TsPathUtil.RootedFilePathFromAbsolute("/project/node_modules/pkg/file" + i.ToString() + ".ts")));
            }
            Assert.NotNull(builder1.GetFile((RootedFilePath)"/project/src/index.ts"));
            var (snapshot1, _) = builder1.Finalize();

            Assert.Null(testFS.Remove((RootedPath)"/packages/pkg"));
            Assert.Null(testFS.WriteFile((RootedFilePath)"/packages/pkg", "replacement file"));
            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);
            var snapshot = newSnapshot(snapshot1);
            var change = new FileChangeSummary { IncludesWatchChangeOutsideNodeModules = true };
            FileChangeSummary.Add(ref change.Created, (DocumentUri)"file:///packages/pkg");

            change = snapshot.processFileChanges(builder2, change, null, null, [], []);

            Assert.True(change.HasExcessiveWatchEvents());
            var (_, unrelatedCached) = builder2.cacheFiles.Load((PathKey)"/project/src/index.ts");
            Assert.True(unrelatedCached, "the original event batch should use the normal path");
        }

        [Fact]
        public void MarkDirtyFilesInvalidatesSymlinkedFileViaRealpathEvent()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib", "main": "index.js"}""",
            }, CaseSensitivity.CaseInsensitive);

            // Build first snapshot — read the symlinked file.
            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            var fh = builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            Assert.NotNull(fh);
            Assert.Equal("""{"name": "mylib", "main": "index.js"}""", fh.Content());
            var (snapshot1, _) = builder1.Finalize();

            // Modify the real file on disk.
            var err = testFS.WriteFile((RootedFilePath)"/packages/mylib/package.json", """{"name": "mylib"}""");
            Assert.Null(err);

            // Build second snapshot — simulate realpath change event, expanded via aliases.
            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);

            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Changed, (DocumentUri)"file:///packages/mylib/package.json");

            // Expand the realpath event to include the symlink path.
            change = snapshot1.ExpandRealpathAliases(change);
            // Now mark dirty — should find the file under the symlink key.
            builder2.MarkDirtyFiles(change);

            // Trigger reload by reading the file (simulates program construction).
            fh = builder2.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            Assert.NotNull(fh);
            Assert.Equal("""{"name": "mylib"}""", fh.Content());

            var (snapshot2, _) = builder2.Finalize();

            // The file should have been reloaded with new content.
            var ok = snapshot2.cacheFiles.TryGetValue((PathKey)"/project/node_modules/mylib/package.json", out var file);
            Assert.True(ok, "file should still be in cacheFiles");
            Assert.Equal("""{"name": "mylib"}""", file.Content());
        }

        [Fact]
        public void CreatedRealpathEventsReloadCachedSymlinkAlias()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib", "main": "index.js"}""",
            }, CaseSensitivity.CaseInsensitive);

            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            var fh = builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            Assert.NotNull(fh);
            var (snapshot1, _) = builder1.Finalize();

            var err = testFS.WriteFile((RootedFilePath)"/packages/mylib/package.json", """{"name": "mylib"}""");
            Assert.Null(err);

            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);
            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Created, (DocumentUri)"file:///packages/mylib");

            change = snapshot1.ExpandRealpathAliases(change);
            Assert.True(change.Created.Has((DocumentUri)"file:///project/node_modules/mylib/package.json"));
            change = builder2.MarkDirtyFiles(change);
            Assert.True(change.Created.Has((DocumentUri)"file:///project/node_modules/mylib/package.json"));

            fh = builder2.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            Assert.NotNull(fh);
            Assert.Equal("""{"name": "mylib"}""", fh.Content());

            var (snapshot2, _) = builder2.Finalize();
            err = testFS.WriteFile((RootedFilePath)"/packages/mylib/package.json", """{"name": "updated"}""");
            Assert.Null(err);

            var builder3 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot2.cacheFiles,
                snapshot2.cacheDirectories,
                snapshot2.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);
            var excessiveChange = new FileChangeSummary { IncludesWatchChangeOutsideNodeModules = true };
            for (int i = 0; i < 1001; i++)
            {
                FileChangeSummary.Add(ref excessiveChange.Created, (DocumentUri)("file:///generated/file" + i.ToString() + ".ts"));
            }
            FileChangeSummary.Add(ref excessiveChange.Created, (DocumentUri)"file:///packages/mylib");
            Assert.True(excessiveChange.HasExcessiveWatchEvents());
            excessiveChange = snapshot2.ExpandRealpathAliases(excessiveChange);
            Assert.True(excessiveChange.Created.Has((DocumentUri)"file:///project/node_modules/mylib/package.json"));
            Assert.True(builder3.WatchChangesOverlapCache(excessiveChange, [], []));

            builder3.InvalidateCache();
            fh = builder3.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            Assert.NotNull(fh);
            Assert.Equal("""{"name": "updated"}""", fh.Content());
        }

        [Fact]
        public void MarkDirtyFilesInvalidatesExistingCachedFileOnCreatedEvent()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/project/src/helper.ts"] = "export const other = 1;",
            }, CaseSensitivity.CaseSensitive);

            // Build first snapshot — read the file.
            var builder1 = newSnapshotFSBuilder(
                testFS,
                null,
                null,
                null,
                null,
                null,
                PositionEncodingKind.UTF16);
            var fh = builder1.GetFile((RootedFilePath)"/project/src/helper.ts");
            Assert.NotNull(fh);
            Assert.Equal("export const other = 1;", fh.Content());
            var (snapshot1, _) = builder1.Finalize();

            // Modify the file on disk (e.g. via atomic save rename).
            var err = testFS.WriteFile((RootedFilePath)"/project/src/helper.ts", "export const thing = 1;");
            Assert.Null(err);

            // Build second snapshot — simulate Created event.
            var builder2 = newSnapshotFSBuilder(
                testFS,
                null,
                null,
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);

            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Created, (DocumentUri)"file:///project/src/helper.ts");

            change = builder2.MarkDirtyFiles(change);
            Assert.True(change.Created.Has((DocumentUri)"file:///project/src/helper.ts"));

            // Reading the file should return the updated content.
            fh = builder2.GetFile((RootedFilePath)"/project/src/helper.ts");
            Assert.NotNull(fh);
            Assert.Equal("export const thing = 1;", fh.Content());

            var (snapshot2, _) = builder2.Finalize();
            var ok = snapshot2.cacheFiles.TryGetValue((PathKey)"/project/src/helper.ts", out var file);
            Assert.True(ok);
            Assert.Equal("export const thing = 1;", file.Content());
        }

        [Fact]
        public void AliasCloneIsolationBetweenSnapshots()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/project/node_modules/other"] = MapFS.Symlink("/packages/other"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
                ["/packages/other/package.json"] = """{"name": "other"}""",
            }, CaseSensitivity.CaseInsensitive);

            // Build first snapshot — read only mylib.
            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            var (snapshot1, _) = builder1.Finalize();

            // Build second snapshot — also read other.
            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);
            builder2.GetFile((RootedFilePath)"/project/node_modules/other/package.json");
            var (snapshot2, _) = builder2.Finalize();

            // snapshot1 should only have mylib alias.
            var ok = snapshot1.nodeModulesRealpathAliases.ContainsKey((PathKey)"/packages/mylib/package.json");
            Assert.True(ok, "snapshot1 should have mylib alias");
            ok = snapshot1.nodeModulesRealpathAliases.ContainsKey((PathKey)"/packages/other/package.json");
            Assert.False(ok, "snapshot1 should NOT have other alias — it was added in a later snapshot");

            // snapshot2 should have both.
            ok = snapshot2.nodeModulesRealpathAliases.ContainsKey((PathKey)"/packages/mylib/package.json");
            Assert.True(ok, "snapshot2 should have mylib alias");
            ok = snapshot2.nodeModulesRealpathAliases.ContainsKey((PathKey)"/packages/other/package.json");
            Assert.True(ok, "snapshot2 should have other alias");
        }

        [Fact]
        public void AddingSymlinkToInheritedRealpathKeyDoesNotMutatePreviousSnapshot()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, object>
            {
                ["/project/node_modules/mylib"] = MapFS.Symlink("/packages/mylib"),
                ["/project/node_modules/alias"] = MapFS.Symlink("/packages/mylib"),
                ["/packages/mylib/package.json"] = """{"name": "mylib"}""",
            }, CaseSensitivity.CaseInsensitive);

            // Snapshot 1: read via one symlink only.
            var builder1 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
            builder1.GetFile((RootedFilePath)"/project/node_modules/mylib/package.json");
            var (snapshot1, _) = builder1.Finalize();

            // Verify snapshot1 has exactly one alias for the realpath.
            var ok = snapshot1.nodeModulesRealpathAliases.TryGetValue((PathKey)"/packages/mylib/package.json", out var aliases1);
            Assert.True(ok);
            Assert.Single(aliases1.paths);
            Assert.True(aliases1.paths.ContainsKey((PathKey)"/project/node_modules/mylib/package.json"));

            // Snapshot 2: read via the SECOND symlink, which maps to the same realpath.
            // This exercises the case where LoadOrStore finds the key in the base map
            // and must clone-on-write rather than mutating the shared set.
            var builder2 = newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                snapshot1.cacheFiles,
                snapshot1.cacheDirectories,
                snapshot1.nodeModulesRealpathAliases,
                PositionEncodingKind.UTF16);
            builder2.GetFile((RootedFilePath)"/project/node_modules/alias/package.json");
            var (snapshot2, _) = builder2.Finalize();

            // Snapshot 2 should have both symlinks.
            ok = snapshot2.nodeModulesRealpathAliases.TryGetValue((PathKey)"/packages/mylib/package.json", out var aliases2);
            Assert.True(ok);
            Assert.Equal(2, aliases2.paths.Count);
            Assert.True(aliases2.paths.ContainsKey((PathKey)"/project/node_modules/mylib/package.json"));
            Assert.True(aliases2.paths.ContainsKey((PathKey)"/project/node_modules/alias/package.json"));

            // Snapshot 1 must NOT have been mutated — it should still have only one alias.
            Assert.Single(aliases1.paths);
            Assert.False(aliases1.paths.ContainsKey((PathKey)"/project/node_modules/alias/package.json"), "snapshot1 must not contain alias added in snapshot2");
        }
    }

    public sealed class ExpandAndFilterWatchEventsTests
    {
        private static SnapshotFSBuilder newBuilder(IFS testFS)
        {
            return newSnapshotFSBuilder(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, CachedFile>(),
                new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>(),
                null,
                PositionEncodingKind.UTF16);
        }

        [Fact]
        public void PreservesNodeModulesDirectoryDeletionEvenWhenUntracked()
        {
            // node_modules package files are read transiently and never tracked in
            // cacheDirectories, so a node_modules directory deletion can neither be
            // expanded nor matched by extension. It must still be preserved.
            var builder = newBuilder(VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/project/index.ts"] = "export const x = 1;",
            }, CaseSensitivity.CaseInsensitive));

            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Deleted, (DocumentUri)"file:///project/node_modules");

            var expanded = builder.ExpandAndFilterWatchEvents(change, null, null, [], []);
            Assert.True(expanded.Deleted.Has((DocumentUri)"file:///project/node_modules"), "bare node_modules directory deletion should be preserved");
        }

        [Fact]
        public void PreservesDeletionOfAPackageDirectoryInsideNodeModules()
        {
            var builder = newBuilder(VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/project/index.ts"] = "export const x = 1;",
            }, CaseSensitivity.CaseInsensitive));

            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Deleted, (DocumentUri)"file:///project/node_modules/@scope/pkg");

            var expanded = builder.ExpandAndFilterWatchEvents(change, null, null, [], []);
            Assert.True(expanded.Deleted.Has((DocumentUri)"file:///project/node_modules/@scope/pkg"), "package directory deletion inside node_modules should be preserved");
        }

        [Fact]
        public void DropsIrrelevantUntrackedDeletionOutsideNodeModules()
        {
            var builder = newBuilder(VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/project/index.ts"] = "export const x = 1;",
            }, CaseSensitivity.CaseInsensitive));

            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Deleted, (DocumentUri)"file:///project/build");

            var expanded = builder.ExpandAndFilterWatchEvents(change, null, null, [], []);
            Assert.Equal(0, expanded.Deleted.Len());
        }

        [Fact]
        public void PreservesExactContentMapperDependencies()
        {
            var builder = newBuilder(VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/project/index.ts"] = "export const x = 1;",
            }, CaseSensitivity.CaseInsensitive));
            var watched = CollectionsUtil.NewSetFromItems((PathKey)"/project/mapper.config");
            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Changed, (DocumentUri)"file:///project/mapper.config");
            FileChangeSummary.Add(ref change.Deleted, (DocumentUri)"file:///project/mapper.config");

            var expanded = builder.ExpandAndFilterWatchEvents(change, null, watched, [], []);
            Assert.True(expanded.Changed.Has((DocumentUri)"file:///project/mapper.config"));
            Assert.True(expanded.Deleted.Has((DocumentUri)"file:///project/mapper.config"));
        }

        [Fact]
        public void ExpandsTrackedDirectoryDeletionIntoFileDeletions()
        {
            var existingCacheFiles = new Dictionary<PathKey, CachedFile>
            {
                [(PathKey)"/src/foo.ts"] = new CachedFile((RootedFilePath)"/src/foo.ts", "const foo = 1;"),
            };
            var existingDirs = new Dictionary<PathKey, Dirty.CloneableMap<PathKey, string>>
            {
                [(PathKey)"/"] = new Dirty.CloneableMap<PathKey, string> { [(PathKey)"/src"] = "src" },
                [(PathKey)"/src"] = new Dirty.CloneableMap<PathKey, string> { [(PathKey)"/src/foo.ts"] = "foo.ts" },
            };
            var builder = newSnapshotFSBuilder(
                VfsTestUtil.FromMap(new Dictionary<string, string> { ["/src/foo.ts"] = "const foo = 1;" }, CaseSensitivity.CaseInsensitive),
                new Dictionary<PathKey, Overlay>(),
                new Dictionary<PathKey, Overlay>(),
                existingCacheFiles,
                existingDirs,
                null,
                PositionEncodingKind.UTF16);

            var change = new FileChangeSummary();
            FileChangeSummary.Add(ref change.Deleted, (DocumentUri)"file:///src");

            var expanded = builder.ExpandAndFilterWatchEvents(change, null, null, [], []);
            Assert.True(expanded.Deleted.Has((DocumentUri)"file:///src/foo.ts"), "tracked directory deletion should expand to contained file deletions");
            Assert.False(expanded.Deleted.Has((DocumentUri)"file:///src"), "the directory URI itself should be replaced by its files");
        }
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/symlinks/knownsymlinks_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Threading.Tasks;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.Symlinks;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Symlinks;

public class KnownSymlinksTests
{
    [Fact]
    public void NewKnownSymlink()
    {
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);
        Assert.NotNull(cache);
        Assert.Equal(CaseSensitivity.CaseSensitive, cache.CaseSensitivity);
    }

    [Fact]
    public void SetDirectory()
    {
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);
        PathKey symlinkPath = CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/test/symlink");
        var realDirectory = new KnownDirectoryLink
        {
            Real = (RootedDirectoryPath)"/real/path",
            RealPath = CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/real/path"),
        };

        cache.SetDirectory((RootedDirectoryPath)"/test/symlink", symlinkPath, realDirectory);

        // Check that directory was stored
        (KnownDirectoryLink? stored, bool ok) = cache.Directories().Load(symlinkPath);
        Assert.True(ok, "Expected directory to be stored");
        Assert.Equal(realDirectory.Real, stored!.Real);
        Assert.Equal(realDirectory.RealPath, stored.RealPath);
        Assert.Equal((RootedDirectoryPath)"/test/symlink", stored.Symlink);

        // Check that realpath mapping was created
        (SyncSet<RootedDirectoryPath> set, ok) = cache.DirectoriesByRealpath().Load(realDirectory.RealPath);
        Assert.True(ok && set.Size() != 0, "Expected realpath mapping to be created");
        Assert.True(set.Has((RootedDirectoryPath)"/test/symlink"), "Expected symlink '/test/symlink' to be in set");
    }

    [Fact]
    public void KnownDirectoryLinkPreservesChildSpelling()
    {
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseInsensitive);
        var symlink = (RootedDirectoryPath)"/Project/Node_Modules/pkg";
        PathKey symlinkPath = CaseSensitivity.CaseInsensitive.PathKey(symlink.AsPath());
        cache.SetDirectory(symlink, symlinkPath, new KnownDirectoryLink
        {
            Real = (RootedDirectoryPath)"/Real/Package",
            RealPath = (PathKey)"/real/package",
        });

        (KnownDirectoryLink? link, bool ok) = cache.Directories().Load(symlinkPath);
        Assert.True(ok, "Expected directory link");
        (RootedFilePath resolved, ok) = link!.ResolveFilePath(
            (RootedFilePath)"/PROJECT/node_modules/pkg/Src/File.ts",
            CaseSensitivity.CaseInsensitive);
        Assert.True(ok, "Expected child path to resolve through directory link");
        Assert.Equal((RootedFilePath)"/Real/Package/Src/File.ts", resolved);
    }

    [Fact]
    public void SetFile()
    {
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);
        var symlink = (RootedFilePath)"/test/symlink/file.ts";
        PathKey symlinkPath = CaseSensitivity.CaseSensitive.PathKey((RootedPath)symlink);
        var realpath = (RootedFilePath)"/real/path/file.ts";

        cache.SetFile(symlink, symlinkPath, realpath);

        (RootedFilePath stored, bool ok) = cache.Files().Load(symlinkPath);
        Assert.True(ok, "Expected file to be stored");
        Assert.Equal(realpath, stored);
    }

    [Fact]
    public void ProcessResolution()
    {
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);

        // Test with empty paths
        cache.ProcessResolution(default, default);
        cache.ProcessResolution((RootedFilePath)"/original", default);
        cache.ProcessResolution(default, (RootedFilePath)"/resolved");

        // Test with valid paths
        var originalPath = (RootedFilePath)"/test/original/file.ts";
        var resolvedPath = (RootedFilePath)"/test/resolved/file.ts";
        cache.ProcessResolution(originalPath, resolvedPath);

        // Check that file was stored
        PathKey symlinkPath = CaseSensitivity.CaseSensitive.PathKey((RootedPath)originalPath);
        (RootedFilePath stored, bool ok) = cache.Files().Load(symlinkPath);
        Assert.True(ok, "Expected file to be stored");
        Assert.Equal(resolvedPath, stored);
    }

    [Theory]
    [InlineData("identical paths", "/test/path/file.ts", "/test/path/file.ts", "/test/dir", "/", "/")]
    [InlineData("different files same directory", "/test/path/file1.ts", "/test/path/file2.ts", "/test/dir", "", "")]
    [InlineData("different directories", "/test/path1/file.ts", "/test/path2/file.ts", "/test/dir", "/test/path1", "/test/path2")]
    [InlineData("node_modules paths", "/test/node_modules/pkg/file.ts", "/test/node_modules/pkg/file.ts", "/test/dir", "/test/node_modules/pkg", "/test/node_modules/pkg")]
    [InlineData("scoped package paths", "/test/node_modules/@scope/pkg/file.ts", "/test/node_modules/@scope/pkg/file.ts", "/test/dir", "/test/node_modules/@scope/pkg", "/test/node_modules/@scope/pkg")]
    public void GuessDirectorySymlink(string name, string a, string b, string cwd, string expectedResolved, string expectedOriginal)
    {
        _ = name;
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);
        RootedDirectoryPath currentDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(cwd);
        (RootedDirectoryPath commonResolved, RootedDirectoryPath commonOriginal) = cache.GuessDirectorySymlinkFromFilePaths(
            TsPathUtil.ToRootedFilePath(a, currentDirectory),
            TsPathUtil.ToRootedFilePath(b, currentDirectory));
        Assert.Equal(expectedResolved, commonResolved.AsString());
        Assert.Equal(expectedOriginal, commonOriginal.AsString());
    }

    [Theory]
    [InlineData("node_modules", "node_modules", true)]
    [InlineData("scoped package", "@scope", true)]
    [InlineData("regular directory", "src", false)]
    [InlineData("empty string", "", false)]
    [InlineData("case insensitive node_modules", "NODE_MODULES", false)] // The function is case sensitive
    [InlineData("case insensitive scoped", "@SCOPE", true)]
    public void IsNodeModulesOrScopedPackageDirectory(string name, string dir, bool expected)
    {
        _ = name;
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);
        Assert.Equal(expected, cache.IsNodeModulesOrScopedPackageDirectory(dir));
    }

    [Fact]
    public void SetSymlinksFromResolutions()
    {
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);

        // Mock resolution data
        (string originalPath, string resolvedPath, string moduleName, ModuleKind mode, PathKey filePath)[] resolvedModules =
        [
            ("/test/original/file1.ts", "/test/resolved/file1.ts", "module1", ResolutionMode.None,
                CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/test/source.ts")),
            ("/test/original/file2.ts", "/test/resolved/file2.ts", "module2", ResolutionMode.None,
                CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/test/source.ts")),
        ];

        // Mock callbacks
        void ForEachResolvedModule(ResolvedModuleCallback callback, SourceFile? file)
        {
            foreach (var res in resolvedModules)
            {
                var resolution = new ResolvedModule
                {
                    OriginalPath = TsPathUtil.RootedFilePathFromAbsolute(res.originalPath),
                    ResolvedFileName = TsPathUtil.RootedFilePathFromAbsolute(res.resolvedPath),
                };
                callback(resolution, res.moduleName, res.mode, res.filePath);
            }
        }

        void ForEachResolvedTypeReferenceDirective(ResolvedTypeReferenceDirectiveCallback callback, SourceFile? file)
        {
            // No type reference directives for this test
        }

        cache.SetSymlinksFromResolutions(ForEachResolvedModule, ForEachResolvedTypeReferenceDirective);

        // Check that files were stored
        foreach (var res in resolvedModules)
        {
            PathKey symlinkPath = CaseSensitivity.CaseSensitive.PathKey(TsPathUtil.RootedPathFromNormalized(res.originalPath));
            (RootedFilePath stored, bool ok) = cache.Files().Load(symlinkPath);
            Assert.True(ok, $"Expected file '{res.originalPath}' to be stored");
            Assert.Equal(res.resolvedPath, stored.AsString());
        }
    }

    [Fact]
    public async Task KnownSymlinksThreadSafety()
    {
        KnownSymlinks cache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);

        // Test concurrent access
        var tasks = new Task[10];
        for (int i = 0; i < 10; i++)
        {
            int id = i;
            tasks[i] = Task.Run(() =>
            {
                string suffix = CharUtil.FromCodePoint(id); // Go: string(rune(id))
                PathKey symlinkPath = CaseSensitivity.CaseSensitive.PathKey(TsPathUtil.RootedPathFromNormalized("/test/symlink" + suffix));
                var realDirectory = new KnownDirectoryLink
                {
                    Real = TsPathUtil.RootedDirectoryPathFromAbsolute("/real/path" + suffix),
                    RealPath = CaseSensitivity.CaseSensitive.PathKey(TsPathUtil.RootedPathFromNormalized("/real/path" + suffix)),
                };

                cache.SetDirectory(TsPathUtil.RootedDirectoryPathFromNormalized("/test/symlink" + suffix), symlinkPath, realDirectory);

                // Read back
                (KnownDirectoryLink? stored, bool ok) = cache.Directories().Load(symlinkPath);
                Assert.True(ok, $"Goroutine {id}: Expected directory to be stored");
                Assert.Equal(realDirectory.Real, stored!.Real);
            }, TestContext.Current.CancellationToken);
        }

        // Wait for all goroutines to complete
        await Task.WhenAll(tasks);

        // Verify all directories were stored
        Assert.Equal(10, cache.Directories().Size());
    }
}

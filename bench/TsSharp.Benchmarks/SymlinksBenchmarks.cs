// Ported from TypeScript v7.1.2: tsc/internal/symlinks/knownsymlinks_bench_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using TsSharp.Symlinks;
using TsSharp.TsPath;

namespace TsSharp.Benchmarks;

[MemoryDiagnoser]
public class SymlinksBenchmarks
{
    private (RootedFilePath orig, RootedFilePath resolved)[] deps = [];

    [GlobalSetup]
    public void Setup()
    {
        deps = new (RootedFilePath, RootedFilePath)[50];
        for (int i = 0; i < 50; i++)
        {
            string suffix = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            deps[i].orig = TsPathUtil.RootedFilePathFromNormalized("/project/node_modules/pkg" + suffix + "/index.js");
            deps[i].resolved = TsPathUtil.RootedFilePathFromNormalized("/real/pkg" + suffix + "/index.js");
        }
    }

    // Go: BenchmarkPopulateSymlinksFromResolutions (the cache lives across b.Loop iterations).
    private readonly KnownSymlinks populateCache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);

    [Benchmark]
    public void PopulateSymlinksFromResolutions()
    {
        foreach (var dep in deps)
        {
            populateCache.ProcessResolution(dep.orig, dep.resolved);
        }
    }

    private readonly KnownSymlinks setFileCache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);
    private static readonly PathKey s_setFilePath = CaseSensitivity.CaseSensitive.PathKey(TsPathUtil.RootedPathFromNormalized("/project/file.ts"));

    [Benchmark]
    public void SetFile() =>
        setFileCache.SetFile(TsPathUtil.RootedFilePathFromNormalized("/project/file.ts"), s_setFilePath, (RootedFilePath)"/real/file.ts");

    private readonly KnownSymlinks setDirectoryCache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);
    private static readonly PathKey s_symlinkPath = CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/project/symlink");
    private static readonly KnownDirectoryLink s_realDir = new()
    {
        Real = (RootedDirectoryPath)"/real/path",
        RealPath = CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/real/path"),
    };

    [Benchmark]
    public void SetDirectory() => setDirectoryCache.SetDirectory((RootedDirectoryPath)"/project/symlink", s_symlinkPath, s_realDir);

    private readonly KnownSymlinks guessCache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);

    [Benchmark]
    public void GuessDirectorySymlink()
    {
        var currentDirectory = (RootedDirectoryPath)"/project";
        guessCache.GuessDirectorySymlinkFromFilePaths(
            TsPathUtil.ToRootedFilePath("/real/node_modules/package/dist/index.js", currentDirectory),
            TsPathUtil.ToRootedFilePath("/project/symlink/package/dist/index.js", currentDirectory));
    }

    private readonly KnownSymlinks concurrentCache = SymlinksUtil.NewKnownSymlinks(CaseSensitivity.CaseSensitive);

    // Go: BenchmarkConcurrentAccess (b.RunParallel); here a fixed fan-out of 26 operations per invocation.
    [Benchmark]
    public void ConcurrentAccess()
    {
        Parallel.For(0, 26, i =>
        {
            string symlink = "/project/file" + (char)('A' + (i % 26)) + ".ts";
            PathKey path = CaseSensitivity.CaseSensitive.PathKey(TsPathUtil.RootedPathFromNormalized(symlink));
            concurrentCache.SetFile(TsPathUtil.RootedFilePathFromNormalized(symlink), path, (RootedFilePath)"/real/file.ts");
            concurrentCache.Files().Load(path);
        });
    }
}

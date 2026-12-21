// Ported from TypeScript v7.1.2: tsc/internal/symlinks/knownsymlinks.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.TsPath;

namespace TsSharp.Symlinks;

/// <summary>Go: <c>symlinks.KnownDirectoryLink</c>.</summary>
public sealed class KnownDirectoryLink
{
    /// <summary>
    /// Matches the spelling used to reach the symlink. Used to preserve the
    /// spelling of child paths when substituting the real directory.
    /// </summary>
    public RootedDirectoryPath Symlink;
    /// <summary>Matches the casing returned by `realpath`. Used to compute the `realpath` of children.</summary>
    public RootedDirectoryPath Real;
    /// <summary>Canonical key for Real, stored to avoid repeated recomputation.</summary>
    public PathKey RealPath;

    /// <summary>Go: <c>(*KnownDirectoryLink).ResolveFilePath</c>.</summary>
    public (RootedFilePath path, bool ok) ResolveFilePath(RootedFilePath fileName, CaseSensitivity caseSensitivity)
    {
        (RelativePath relative, bool ok) = caseSensitivity.RelativeFilePathFromDirectory(Symlink, fileName);
        if (!ok)
        {
            return (default, false);
        }
        return (Real.ResolveRelativeFile(relative), true);
    }
}

/// <summary>Go: the callback passed to the <c>forEachResolvedModule</c> argument of SetSymlinksFromResolutions.</summary>
public delegate void ResolvedModuleCallback(ResolvedModule resolution, string moduleName, ModuleKind mode, PathKey filePath);

/// <summary>Go: the callback passed to the <c>forEachResolvedTypeReferenceDirective</c> argument of SetSymlinksFromResolutions.</summary>
public delegate void ResolvedTypeReferenceDirectiveCallback(ResolvedTypeReferenceDirective resolution, string moduleName, ModuleKind mode, PathKey filePath);

/// <summary>Go: <c>symlinks.KnownSymlinks</c>.</summary>
public sealed class KnownSymlinks
{
    private readonly SyncMap<PathKey, KnownDirectoryLink?> _directories = new();
    private readonly SyncMap<PathKey, SyncSet<RootedDirectoryPath>> _directoriesByRealpath = new();
    private readonly SyncMap<PathKey, RootedFilePath> _files = new();
    private readonly SyncMap<PathKey, SyncSet<RootedFilePath>> _filesByRealpath = new();
    internal readonly CaseSensitivity CaseSensitivity;

    internal KnownSymlinks(CaseSensitivity caseSensitivity) => CaseSensitivity = caseSensitivity;

    /// <summary>Go: <c>(*KnownSymlinks).HasDirectory</c>.</summary>
    public bool HasDirectory(PathKey symlinkPath)
    {
        (_, bool ok) = _directories.Load(symlinkPath);
        return ok;
    }

    /// <summary>Go: <c>(*KnownSymlinks).Directories</c> — gets a map from symlink to realpath.</summary>
    public SyncMap<PathKey, KnownDirectoryLink?> Directories() => _directories;

    /// <summary>Go: <c>(*KnownSymlinks).DirectoriesByRealpath</c>.</summary>
    public SyncMap<PathKey, SyncSet<RootedDirectoryPath>> DirectoriesByRealpath() => _directoriesByRealpath;

    /// <summary>Go: <c>(*KnownSymlinks).Files</c> — gets a map from symlink to realpath.</summary>
    public SyncMap<PathKey, RootedFilePath> Files() => _files;

    /// <summary>Go: <c>(*KnownSymlinks).FilesByRealpath</c> — gets a map from realpath to symlinks.</summary>
    public SyncMap<PathKey, SyncSet<RootedFilePath>> FilesByRealpath() => _filesByRealpath;

    /// <summary>Go: <c>(*KnownSymlinks).SetDirectory</c>.</summary>
    public void SetDirectory(RootedDirectoryPath symlink, PathKey symlinkPath, KnownDirectoryLink? realDirectory)
    {
        if (realDirectory is not null)
        {
            var link = new KnownDirectoryLink { Symlink = symlink, Real = realDirectory.Real, RealPath = realDirectory.RealPath };
            realDirectory = link;
            if (!_directories.Load(symlinkPath).ok)
            {
                (SyncSet<RootedDirectoryPath> set, _) = _directoriesByRealpath.LoadOrStore(realDirectory.RealPath, new SyncSet<RootedDirectoryPath>());
                set.Add(symlink);
            }
        }
        _directories.Store(symlinkPath, realDirectory);
    }

    /// <summary>Go: <c>(*KnownSymlinks).SetFile</c>.</summary>
    public void SetFile(RootedFilePath symlink, PathKey symlinkPath, RootedFilePath realpath)
    {
        if (!_files.Load(symlinkPath).ok)
        {
            PathKey realpathPath = CaseSensitivity.PathKey((RootedPath)realpath);
            (SyncSet<RootedFilePath> set, _) = _filesByRealpath.LoadOrStore(realpathPath, new SyncSet<RootedFilePath>());
            set.Add(symlink);
        }
        _files.Store(symlinkPath, realpath);
    }

    /// <summary>Go: <c>(*KnownSymlinks).SetSymlinksFromResolutions</c>.</summary>
    public void SetSymlinksFromResolutions(
        Action<ResolvedModuleCallback, SourceFile?> forEachResolvedModule,
        Action<ResolvedTypeReferenceDirectiveCallback, SourceFile?> forEachResolvedTypeReferenceDirective)
    {
        forEachResolvedModule((resolution, moduleName, mode, filePath) =>
        {
            ProcessResolution(resolution.OriginalPath, resolution.ResolvedFileName);
        }, null);
        forEachResolvedTypeReferenceDirective((resolution, moduleName, mode, filePath) =>
        {
            ProcessResolution(resolution.OriginalPath, resolution.ResolvedFileName);
        }, null);
    }

    /// <summary>Go: <c>(*KnownSymlinks).ProcessResolution</c>.</summary>
    public void ProcessResolution(RootedFilePath originalFileName, RootedFilePath resolvedFileName)
    {
        if (originalFileName.IsEmpty || resolvedFileName.IsEmpty)
        {
            return;
        }
        SetFile(originalFileName, CaseSensitivity.PathKey((RootedPath)originalFileName), resolvedFileName);
        (RootedDirectoryPath commonResolved, RootedDirectoryPath commonOriginal) = GuessDirectorySymlinkFromFilePaths(resolvedFileName, originalFileName);
        if (!commonResolved.IsEmpty && !commonOriginal.IsEmpty)
        {
            PathKey symlinkPath = CaseSensitivity.PathKey(commonOriginal.AsPath());
            if (!TsPathUtil.ContainsIgnoredPathKey(symlinkPath))
            {
                SetDirectory(
                    commonOriginal,
                    symlinkPath,
                    new KnownDirectoryLink
                    {
                        Real = commonResolved,
                        RealPath = CaseSensitivity.PathKey(commonResolved.AsPath()),
                    });
            }
        }
    }

    /// <summary>Go: <c>(*KnownSymlinks).guessDirectorySymlinkFromFilePaths</c>.</summary>
    internal (RootedDirectoryPath commonResolved, RootedDirectoryPath commonOriginal) GuessDirectorySymlinkFromFilePaths(RootedFilePath a, RootedFilePath b)
    {
        bool isDirectory = false;
        while (true)
        {
            RootedDirectoryPath aParent = a.Directory();
            RootedDirectoryPath bParent = b.Directory();
            if (aParent.AsPath() == a.AsPath() || bParent.AsPath() == b.AsPath() ||
                IsNodeModulesOrScopedPackageDirectory(aParent.AsPath().BaseName()) ||
                IsNodeModulesOrScopedPackageDirectory(bParent.AsPath().BaseName()) ||
                CaseSensitivity.Canonicalize(a.BaseName()) != CaseSensitivity.Canonicalize(b.BaseName()))
            {
                break;
            }
            a = TsPathUtil.RootedFilePathFromPath(aParent.AsPath());
            b = TsPathUtil.RootedFilePathFromPath(bParent.AsPath());
            isDirectory = true;
        }
        if (isDirectory)
        {
            return (TsPathUtil.RootedDirectoryPathFromPath((RootedPath)a), TsPathUtil.RootedDirectoryPathFromPath((RootedPath)b));
        }
        return (default, default);
    }

    /// <summary>Go: <c>(*KnownSymlinks).isNodeModulesOrScopedPackageDirectory</c>.</summary>
    internal bool IsNodeModulesOrScopedPackageDirectory(string s) =>
        s != "" && (CaseSensitivity.Canonicalize(s) == "node_modules" || s.StartsWith('@'));
}

public static class SymlinksUtil
{
    /// <summary>Go: <c>symlinks.NewKnownSymlinks</c>.</summary>
    public static KnownSymlinks NewKnownSymlinks(CaseSensitivity caseSensitivity) => new(caseSensitivity);
}

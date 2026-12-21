// Ported from TypeScript v7.1.2: tsc/internal/compiler/projectreferencedtsfakinghost.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.Symlinks;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.CachedVfs;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.projectReferenceDtsFakingHost</c>.</summary>
internal sealed class projectReferenceDtsFakingHost : IResolutionHost
{
    internal RootedDirectoryPath currentDirectory;
    internal CachedFS fs;

    /// <summary>FS implements module.ResolutionHost.</summary>
    public IFS FS() => fs;

    /// <summary>GetCurrentDirectory implements module.ResolutionHost.</summary>
    public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;
}

/// <summary>Go: <c>compiler.projectReferenceDtsFakingVfs</c>.</summary>
internal sealed class projectReferenceDtsFakingVfs : IFS
{
    internal IResolutionHost host;
    internal projectReferenceFileMapper projectReferenceFileMapper;
    internal KnownSymlinks knownSymlinks;

    /// <summary>CaseSensitivity implements vfs.FS.</summary>
    public CaseSensitivity CaseSensitivity() => host.FS().CaseSensitivity();

    /// <summary>FileExists implements vfs.FS.</summary>
    public bool FileExists(RootedFilePath path)
    {
        if (host.FS().FileExists(path))
        {
            return true;
        }
        if (!path.IsDeclarationFile())
        {
            return false;
        }
        // Project references go to source file instead of .d.ts file
        return fileExistsUsingSource(path);
    }

    /// <summary>ReadFile implements vfs.FS.</summary>
    public (string contents, bool ok) ReadFile(RootedFilePath path)
    {
        // Dont need to override as we cannot mimick read file
        return host.FS().ReadFile(path);
    }

    public Exception WriteFile(RootedFilePath path, string data) => throw new InvalidOperationException("should not be called by resolver");

    public Exception AppendFile(RootedFilePath path, string data) => throw new InvalidOperationException("should not be called by resolver");

    public Exception Remove(RootedPath path) => throw new InvalidOperationException("should not be called by resolver");

    public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => throw new InvalidOperationException("should not be called by resolver");

    /// <summary>DirectoryExists implements vfs.FS.</summary>
    public bool DirectoryExists(RootedDirectoryPath path)
    {
        if (host.FS().DirectoryExists(path))
        {
            handleDirectoryCouldBeSymlink(path);
            return true;
        }
        return directoryExistsUsingSource(path);
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => throw new InvalidOperationException("should not be called by resolver");

    public IFileInfo Stat(RootedPath path) => throw new InvalidOperationException("should not be called by resolver");

    /// <summary>Realpath implements vfs.FS.</summary>
    public RootedPath Realpath(RootedPath path)
    {
        var (result, ok) = knownSymlinks.Files().Load(pathKey(path));
        if (ok)
        {
            return result.AsPath();
        }
        return host.FS().Realpath(path);
    }

    private PathKey pathKey(RootedPath path) => CaseSensitivity().PathKey(path);

    /// <summary>Go: <c>(*projectReferenceDtsFakingVfs).handleDirectoryCouldBeSymlink</c>.</summary>
    internal void handleDirectoryCouldBeSymlink(RootedDirectoryPath directory)
    {
        if (TsPathUtil.ContainsIgnoredDirectory(directory))
        {
            return;
        }

        // Because we already watch node_modules, handle symlinks in there
        if (!directory.ContainsLowercaseDirectorySequence("/node_modules/"))
        {
            return;
        }

        var directoryPath = pathKey(directory.AsPath());
        var (_, ok) = knownSymlinks.Directories().Load(directoryPath);
        if (ok)
        {
            return;
        }

        var realDirectory = TsPathUtil.RootedDirectoryPathFromPath(Realpath(directory.AsPath()));
        if (realDirectory == directory)
        {
            // not symlinked
            return;
        }
        var realPath = pathKey(realDirectory.AsPath());
        if (realPath == directoryPath)
        {
            // not symlinked
            return;
        }
        knownSymlinks.SetDirectory(directory, directoryPath, new KnownDirectoryLink
        {
            Real = realDirectory,
            RealPath = realPath,
        });
    }

    /// <summary>Go: <c>(*projectReferenceDtsFakingVfs).fileExistsUsingSource</c>.</summary>
    internal bool fileExistsUsingSource(RootedFilePath file)
    {
        var fileOrDirectory = file.AsPath();
        var filePath = pathKey(file.AsPath());
        return fileOrDirectoryExistsUsingSource(
            fileOrDirectory,
            path => fileExistsIfProjectReferenceDts(TsPathUtil.RootedFilePathFromPath(path)),
            ModuleUtil.NodeModulePackageRootForFile(file),
            realFile => knownSymlinks.SetFile(file, filePath, realFile));
    }

    /// <summary>Go: <c>(*projectReferenceDtsFakingVfs).directoryExistsUsingSource</c>.</summary>
    internal bool directoryExistsUsingSource(RootedDirectoryPath directory) =>
        fileOrDirectoryExistsUsingSource(
            directory.AsPath(),
            path => directoryExistsIfProjectReferenceDeclDir(TsPathUtil.RootedDirectoryPathFromPath(path)),
            ModuleUtil.NodeModulePackageRootForDirectory(directory),
            null);

    /// <summary>Go: <c>(*projectReferenceDtsFakingVfs).fileOrDirectoryExistsUsingSource</c>.</summary>
    internal bool fileOrDirectoryExistsUsingSource(
        RootedPath fileOrDirectory,
        Func<RootedPath, Tristate> existsUsingSource,
        RootedDirectoryPath packageRoot,
        Action<RootedFilePath> onFileExists)
    {
        // Check current directory or file
        var result = existsUsingSource(fileOrDirectory);
        if (result != Tristate.TSUnknown)
        {
            return result == Tristate.TSTrue;
        }

        var fileOrDirectoryPath = pathKey(fileOrDirectory);
        if (!fileOrDirectoryPath.ContainsLowercaseDirectorySequence("/node_modules/"))
        {
            return false;
        }
        // Check if the directory or file is a symlinked package
        if (!packageRoot.IsEmpty)
        {
            handleDirectoryCouldBeSymlink(packageRoot);
        }
        var knownDirectoryLinks = knownSymlinks.Directories();
        if (knownDirectoryLinks.Size() == 0)
        {
            return false;
        }
        if (onFileExists != null)
        {
            var (_, ok) = knownSymlinks.Files().Load(fileOrDirectoryPath);
            if (ok)
            {
                return true;
            }
        }

        // If it contains node_modules check if its one of the symlinked path we know of
        bool exists = false;
        knownDirectoryLinks.Range((directoryPath, knownDirectoryLink) =>
        {
            if (directoryPath == fileOrDirectoryPath || !directoryPath.ContainsPath(fileOrDirectoryPath))
            {
                return true;
            }
            var (realFileOrDirectory, rok) = knownDirectoryLink.ResolveFilePath(TsPathUtil.RootedFilePathFromPath(fileOrDirectory), CaseSensitivity());
            if (!rok)
            {
                throw new InvalidOperationException("canonical symlink path did not match its presentation path");
            }
            exists = existsUsingSource(realFileOrDirectory.AsPath()).IsTrue();
            if (exists)
            {
                onFileExists?.Invoke(realFileOrDirectory);
                return false;
            }
            return true;
        });
        return exists;
    }

    /// <summary>Go: <c>(*projectReferenceDtsFakingVfs).fileExistsIfProjectReferenceDts</c>.</summary>
    internal Tristate fileExistsIfProjectReferenceDts(RootedFilePath file)
    {
        var source = projectReferenceFileMapper.getProjectReferenceFromOutputDts(pathKey(file.AsPath()));
        if (source != null)
        {
            return host.FS().FileExists(source.Source) ? Tristate.TSTrue : Tristate.TSFalse;
        }
        return Tristate.TSUnknown;
    }

    /// <summary>Go: <c>(*projectReferenceDtsFakingVfs).directoryExistsIfProjectReferenceDeclDir</c>.</summary>
    internal Tristate directoryExistsIfProjectReferenceDeclDir(RootedDirectoryPath dir)
    {
        var dirPath = pathKey(dir.AsPath());
        foreach (var declDirPath in projectReferenceFileMapper.dtsDirectories.Keys() ?? [])
        {
            if (dirPath.ContainsPath(declDirPath) || declDirPath.ContainsPath(dirPath))
            {
                return Tristate.TSTrue;
            }
        }
        return Tristate.TSUnknown;
    }
}

public static partial class CompilerUtil
{
    /// <summary>Go: <c>compiler.newProjectReferenceDtsFakingHost</c>.</summary>
    internal static IResolutionHost newProjectReferenceDtsFakingHost(IResolutionHost host, projectReferenceFileMapper references)
    {
        // Create a new host that will fake the dts files
        return new projectReferenceDtsFakingHost
        {
            currentDirectory = host.GetCurrentDirectory(),
            fs = CachedFS.From(new projectReferenceDtsFakingVfs
            {
                host = host,
                projectReferenceFileMapper = references,
                knownSymlinks = new KnownSymlinks(default),
            }),
        };
    }
}

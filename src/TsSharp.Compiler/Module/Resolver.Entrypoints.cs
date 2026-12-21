// Ported from TypeScript v7.1.2: tsc/internal/module/resolver.go (Ending .. createResolvedEntrypointHandlingSymlink)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;

namespace TsSharp.Module;

/// <summary>Go: <c>module.Ending</c>.</summary>
public enum Ending : int
{
    /// <summary>EndingFixed indicates that the module specifier cannot be changed without changing its resolution.</summary>
    Fixed = 0,

    /// <summary>EndingExtensionChangeable indicates that the module specifier's extension portion was inferred from a
    /// file on disk, so an interchangeable one could be used instead (e.g. replacing .d.ts with .js).</summary>
    ExtensionChangeable = 1,

    /// <summary>EndingChangeable indicates that the module specifier's file name and extension portion were inferred
    /// from a file on disk without being matched as part of an 'exports' pattern, so can be changed according
    /// to the importer's module resolution rules (e.g. an /index.d.ts may be dropped entirely in CommonJS settings).</summary>
    Changeable = 2,
}

/// <summary>Go: <c>module.ResolvedEntrypoint</c>.</summary>
public sealed class ResolvedEntrypoint
{
    /// <summary>OriginalFileName is the symlink path if the entrypoint was discovered at a symlink. Empty otherwise.</summary>
    public RootedFilePath OriginalFileName;

    /// <summary>ResolvedFileName is the real path to the entrypoint file.</summary>
    public RootedFilePath ResolvedFileName;

    public PathKey ResolvedPath;

    public ModuleSpecifier ModuleSpecifier;

    /// <summary>Ending indicates whether the file name and extension portion of ModuleSpecifier is fixed or can be changed.</summary>
    public Ending Ending;

    /// <summary>IncludeConditions are the conditions that a resolver must have to reach this entrypoint.</summary>
    public Set<string>? IncludeConditions;

    /// <summary>ExcludeConditions are the conditions that a resolver must not have to reach this entrypoint.</summary>
    public Set<string>? ExcludeConditions;

    public RootedFilePath SymlinkOrRealpath()
    {
        if (!OriginalFileName.IsEmpty)
        {
            return OriginalFileName;
        }
        return ResolvedFileName;
    }
}

public sealed partial class DefaultResolver
{
    public ResolvedEntrypoint[]? GetEntrypointsFromPackageJsonInfo(InfoCacheEntry packageJson, string packageName, bool enableDirectorySearch)
    {
        Extensions extensions = Extensions.TypeScript | Extensions.Declaration;
        NodeResolutionFeatures features = NodeResolutionFeatures.All;
        ResolutionState state = ResolutionState.ForEntrypoints(this, extensions, features);
        bool dynamicPackage = TsPathUtil.IsEncodedDynamicFileName(packageJson.PackageDirectory.ToString());
        string sourcePackageName = packageName;
        if (dynamicPackage)
        {
            sourcePackageName = TsPathUtil.DynamicURIPathToModuleSpecifier(packageName);
        }
        if (packageJson.Exists() && packageJson.Contents!.Exports.IsPresent())
        {
            List<ResolvedEntrypoint>? entrypoints = state.LoadEntrypointsFromExportMap(packageJson, sourcePackageName, packageJson.Contents.Exports);
            return entrypoints?.ToArray();
        }

        List<ResolvedEntrypoint>? result = null;
        Resolved? mainResolution = state.LoadNodeModuleFromDirectoryWorker(
            extensions,
            packageJson.PackageDirectory.AsDirectoryPath(),
            packageJson);

        if (mainResolution.IsResolved())
        {
            (result ??= []).Add(CreateResolvedEntrypointHandlingSymlink(
                mainResolution!.Path,
                TsPathUtil.ToModuleSpecifier(sourcePackageName),
                null,
                null,
                Ending.Fixed));
        }

        if (enableDirectorySearch)
        {
            RootedFilePath[] otherFiles = VfsMatchUtil.ReadDirectory<string>(
                Fs,
                packageJson.PackageDirectory.AsDirectoryPath(),
                extensions.Array(),
                ["node_modules"],
                ["**/*"],
                VfsMatchUtil.UnlimitedDepth);

            CaseSensitivity caseSensitivity = Fs.CaseSensitivity();
            foreach (RootedFilePath file in otherFiles)
            {
                if (mainResolution.IsResolved() && caseSensitivity.CompareFilePaths(file, mainResolution!.Path) == 0)
                {
                    continue;
                }

                (RelativePath relative, _) = caseSensitivity.RelativeFilePathFromDirectory(packageJson.PackageDirectory.AsDirectoryPath(), file);
                string relativeSpecifier = relative.AsString();
                if (dynamicPackage)
                {
                    relativeSpecifier = TsPathUtil.DynamicURIPathToModuleSpecifier(relativeSpecifier);
                }
                (result ??= []).Add(CreateResolvedEntrypointHandlingSymlink(
                    file,
                    TsPathUtil.ToModuleSpecifier(sourcePackageName + "/" + relativeSpecifier),
                    null,
                    null,
                    Ending.Changeable));
            }
        }

        if (result is { Count: > 0 })
        {
            return result.ToArray();
        }
        return null;
    }

    internal ResolvedEntrypoint CreateResolvedEntrypointHandlingSymlink(RootedFilePath fileName, ModuleSpecifier moduleSpecifier,
        Set<string>? includeConditions, Set<string>? excludeConditions, Ending ending)
    {
        RootedFilePath originalFileName = default;
        RootedFilePath resolvedFileName = fileName;
        RootedPath realPath = Fs.Realpath(fileName.AsPath());
        if (realPath != fileName.AsPath())
        {
            originalFileName = fileName;
            resolvedFileName = TsPathUtil.RootedFilePathFromPath(realPath);
        }
        return new ResolvedEntrypoint
        {
            OriginalFileName = originalFileName,
            ResolvedFileName = resolvedFileName,
            ResolvedPath = Fs.CaseSensitivity().PathKey(resolvedFileName.AsPath()),
            ModuleSpecifier = moduleSpecifier,
            IncludeConditions = includeConditions,
            ExcludeConditions = excludeConditions,
            Ending = ending,
        };
    }
}

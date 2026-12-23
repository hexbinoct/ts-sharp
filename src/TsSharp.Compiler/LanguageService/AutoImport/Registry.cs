// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/registry.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.Projects.Dirty;
using TsSharp.Projects.Logging;
using TsSharp.Symlinks;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using Program = TsSharp.Compiling.Program;
using SpecifierCache = TsSharp.Collections.SyncMap<TsSharp.TsPath.PathKey, TsSharp.TsPath.ModuleSpecifier>;

namespace TsSharp.LanguageServices.AutoImport;

/// <summary>Identifies a project; a key of dictionaries, so implementations need value equality. Go: <c>interface { fmt.Stringer }</c>.</summary>
public interface ProjectID
{
    string String();
}

internal enum newProgramStructure
{
    False,
    SameFileNames,
    DifferentFileNames,
}

/// <summary>
/// bucketBuildPreferences holds user preferences that affect how a bucket is
/// built. When any of these change between builds, the bucket must be rebuilt.
/// Adding a new preference here automatically integrates it into the rebuild
/// checks via Equal.
/// </summary>
internal readonly struct bucketBuildPreferences(UserPreferences prefs)
{
    private readonly string[] fileExcludePatterns = prefs.AutoImportFileExcludePatterns;
    private readonly Tristate autoImportEntrypointDirectorySearch = prefs.AutoImportEntrypointDirectorySearch;

    public bool Equal(bucketBuildPreferences other) =>
        CoreUtil.UnorderedEqual<string>(fileExcludePatterns, other.fileExcludePatterns) &&
        autoImportEntrypointDirectorySearch == other.autoImportEntrypointDirectorySearch;
}

/// <summary>
/// BucketState represents the dirty state of a bucket.
/// In general, a bucket can be used for an auto-imports request if it is clean
/// or if the only edited file is the one that was requested for auto-imports.
/// Most edits within a file will not change the imports available to that file.
/// However, one exception causes the bucket to be rebuilt after a change to a
/// single file: local files are newly added to the project by a manual import.
/// This can only happen after a full (non-clone) program update. When this
/// happens, the `newProgramStructure` flag is set until the next time the bucket
/// is rebuilt, when this condition will be checked.
/// </summary>
public struct BucketState
{
    /// <summary>
    /// dirtyFile is the file that was edited last, if any. It does not necessarily
    /// indicate that no other files have been edited, so it should be ignored if
    /// `multipleFilesDirty` is set. It should not be used for node_modules buckets,
    /// which rely on `dirtyPackages` instead.
    /// </summary>
    internal PathKey dirtyFile;
    internal bool multipleFilesDirty;
    internal newProgramStructure newProgramStructure;

    /// <summary>
    /// buildPreferences holds the user preferences that were in effect when
    /// the bucket was built. If changed, the bucket should be rebuilt.
    /// </summary>
    internal bucketBuildPreferences buildPreferences;

    /// <summary>
    /// dirtyPackages is the set of package names that need to be re-indexed.
    /// This is used for granular updates: when a file in a local workspace package
    /// changes, only that package needs to be re-extracted rather than rebuilding
    /// the entire node_modules bucket.
    /// If null, no granular updates are pending.
    /// If set but multipleFilesDirty is true, the entire bucket needs to be rebuilt.
    /// </summary>
    internal Set<string> dirtyPackages;

    /// <summary>
    /// recursiveSearchPackages tracks which packages were recursively directory-searched
    /// when the bucket was built. null means all non-exports packages were searched
    /// (e.g. when the autoImportEntrypointDirectorySearch preference is enabled).
    /// A non-null set lists only the specific packages that were searched.
    /// Used for rebuild detection: a rebuild is triggered when target packages are
    /// not a subset of the currently searched packages.
    /// </summary>
    internal Set<string> recursiveSearchPackages;

    public readonly BucketState Clone() => this with
    {
        dirtyPackages = dirtyPackages.Clone(),
        recursiveSearchPackages = recursiveSearchPackages.Clone(),
    };

    public readonly bool Dirty() => multipleFilesDirty || !dirtyFile.IsEmpty || newProgramStructure > 0 || dirtyPackages.Len() > 0;

    public readonly PathKey DirtyFile() => multipleFilesDirty ? default : dirtyFile;

    public readonly Set<string> DirtyPackages() => multipleFilesDirty ? null : dirtyPackages;

    public readonly Set<string> RecursiveSearchPackages() => recursiveSearchPackages;

    internal readonly bool possiblyNeedsRebuildForFile(PathKey file, UserPreferences preferences) =>
        newProgramStructure > 0 ||
        hasDirtyFileBesides(file) ||
        !buildPreferences.Equal(new bucketBuildPreferences(preferences)) ||
        dirtyPackages.Len() > 0;

    internal readonly bool hasDirtyFileBesides(PathKey file) => multipleFilesDirty || !dirtyFile.IsEmpty && dirtyFile != file;
}

public sealed class RegistryBucket : Cloneable<RegistryBucket>
{
    internal BucketState state;

    /// <summary>
    /// Paths maps file paths to package names. For project buckets, the package name
    /// is always empty string. For node_modules buckets, this enables reverse lookup
    /// from path to package for granular updates. Only paths for local workspace
    /// packages (symlinked and within the workspace root) have entries here, since
    /// their realpaths are outside node_modules and need reverse lookup for dirty
    /// detection.
    ///
    /// Paths is considered immutable after the bucket is finalized.
    /// It should be fully replaced rather than mutated while changing a bucket.
    /// </summary>
    public Dictionary<PathKey, string> Paths = [];

    /// <summary>
    /// PackageFiles maps package names to their file paths and file names.
    /// All package directory names in node_modules are keys; indexed packages have
    /// non-null maps with path→fileName entries, unindexed packages have null maps.
    /// This enables efficient removal of a package's files during granular updates
    /// without iterating through all entries. Only defined for node_modules buckets.
    ///
    /// PackageFiles is considered immutable after the bucket is finalized.
    /// It should be fully replaced rather than mutated while changing a bucket.
    /// </summary>
    public Dictionary<string, Dictionary<PathKey, RootedFilePath>> PackageFiles;

    /// <summary>
    /// ResolvedPackageNames is only defined for project buckets. It is the set of
    /// package names that were resolved from imports in the project's program files.
    /// This is passed to node_modules buckets so they include packages that are
    /// directly imported even if not listed in package.json dependencies.
    ///
    /// ResolvedPackageNames is considered immutable after the bucket is finalized.
    /// It should be fully replaced rather than mutated while changing a bucket.
    /// </summary>
    public Set<string> ResolvedPackageNames;

    /// <summary>
    /// DependencyNames is only defined for node_modules buckets. It is the set of
    /// package names that will be included in the bucket if present in the directory,
    /// computed from package.json dependencies plus resolved package names from
    /// active programs. If null, all packages are included because at least one open
    /// file has access to this node_modules directory without being filtered by a
    /// package.json.
    ///
    /// DependencyNames is considered immutable after the bucket is finalized.
    /// It should be fully replaced rather than mutated while changing a bucket.
    /// </summary>
    public Set<string> DependencyNames;

    /// <summary>
    /// AmbientModuleNames is only defined for node_modules buckets. It is the set of
    /// ambient module names found while extracting exports in the bucket.
    ///
    /// AmbientModuleNames is considered immutable after the bucket is finalized.
    /// It should be fully replaced rather than mutated while changing a bucket.
    /// </summary>
    public Dictionary<string, List<RootedFilePath>> AmbientModuleNames = [];

    /// <summary>
    /// Index is considered immutable after the bucket is finalized.
    /// It should be cloned and replaced rather than mutated while changing a bucket.
    /// Null until the bucket is built.
    /// </summary>
    public Index<Export> Index;

    /// <summary>Go: <c>newRegistryBucket</c>, a bucket that has to be built.</summary>
    internal static RegistryBucket New() => new()
    {
        state = new BucketState
        {
            multipleFilesDirty = true,
            newProgramStructure = newProgramStructure.DifferentFileNames,
        },
    };

    public RegistryBucket Clone() => new()
    {
        state = state.Clone(),
        Paths = Paths,
        PackageFiles = PackageFiles,
        ResolvedPackageNames = ResolvedPackageNames,
        DependencyNames = DependencyNames,
        AmbientModuleNames = AmbientModuleNames,
        Index = Index,
    };

    /// <summary>
    /// markProjectFileDirty should only be called within a Change call on the dirty map.
    /// Buckets are considered immutable once in a finalized registry. Should only
    /// be used for project buckets.
    /// </summary>
    internal void markProjectFileDirty(PathKey file)
    {
        if (state.hasDirtyFileBesides(file))
        {
            state.multipleFilesDirty = true;
        }
        else
        {
            state.dirtyFile = file;
        }
    }

    /// <summary>
    /// markNodeModulesDirty should only be called within a Change call on the dirty map.
    /// Buckets are considered immutable once in a finalized registry. If packageName is
    /// non-empty, that package is marked for granular update. Otherwise, the entire bucket
    /// is marked dirty.
    /// </summary>
    internal void markNodeModulesDirty(string packageName)
    {
        if (state.multipleFilesDirty)
        {
            return;
        }
        if (packageName == "")
        {
            state.multipleFilesDirty = true;
            return;
        }
        // Track the package for granular updates
        (state.dirtyPackages ??= new Set<string>()).Add(packageName);
    }
}

internal sealed class registryDirectory : Cloneable<registryDirectory>
{
    public RootedDirectoryPath name;
    public InfoCacheEntry packageJson;
    public bool hasNodeModules;

    public registryDirectory Clone() => new() { name = name, packageJson = packageJson, hasNodeModules = hasNodeModules };
}

public sealed class BucketStats
{
    public string Name;
    public int ExportCount;
    public int FileCount;
    public BucketState State;
    public Set<string> DependencyNames;
    public Set<string> PackageNames;
}

public sealed class CacheStats
{
    public List<BucketStats> ProjectBuckets = [];
    public List<BucketStats> NodeModulesBuckets = [];
    public int UniquePackageCount;
}

/// <summary>
/// What is known about the exports of the files of open projects, and of the packages they can import: immutable, but for
/// the cache of specifiers, which is concurrent. <see cref="Clone"/> makes a new one after a change.
/// </summary>
public sealed class Registry(CaseSensitivity caseSensitivity, UserPreferences preferences)
{
    internal readonly CaseSensitivity caseSensitivity = caseSensitivity;
    internal UserPreferences userPreferences = preferences;

    internal Dictionary<PathKey, registryDirectory> directories = [];

    internal Dictionary<PathKey, RegistryBucket> nodeModules;
    internal Dictionary<ProjectID, RegistryBucket> projects;
    internal int uniquePackageCount;

    /// <summary>entrypoints maps from file path to the resolved entrypoints for that file, shared across all node_modules buckets.</summary>
    internal Dictionary<PathKey, List<ResolvedEntrypoint>> entrypoints;

    /// <summary>specifierCache maps from importing file to target file to specifier.</summary>
    internal Dictionary<PathKey, SpecifierCache> specifierCache;

    public Dictionary<PathKey, RootedDirectoryPath> NodeModulesDirectories()
    {
        Dictionary<PathKey, RootedDirectoryPath> dirs = [];
        foreach (var (dirPath, dir) in directories)
        {
            if (dir.hasNodeModules)
            {
                dirs[dirPath.AppendCanonicalComponent("node_modules")] = dir.name.ResolveDirectory("node_modules");
            }
        }
        return dirs;
    }

    /// <summary>
    /// The error is always null, as in Go. If <paramref name="ctx"/> is done, buckets that are not built yet stay as they were.
    /// </summary>
    public (Registry registry, Exception err) Clone(Context ctx, RegistryChange change, RegistryCloneHost host, RootedDirectoryPath currentDirectory, LogTree logger)
    {
        long start = Stopwatch.GetTimestamp();
        logger = logger?.Fork("Building autoimport registry");
        var builder = new registryBuilder(this, host, currentDirectory);
        if (change.UserPreferences != null)
        {
            builder.userPreferences = change.UserPreferences;
            if (!CoreUtil.UnorderedEqual<string>(builder.userPreferences.AutoImportSpecifierExcludeRegexes, userPreferences.AutoImportSpecifierExcludeRegexes))
            {
                builder.specifierCache.Clear();
            }
        }
        builder.updateBucketAndDirectoryExistence(change, logger);
        builder.markBucketsDirty(change);
        if (!change.RequestedFile.IsEmpty)
        {
            builder.updateIndexes(ctx, change, logger);
        }
        logger?.Log($"Built autoimport registry in {AutoImportUtil.since(start)}");
        return (builder.Build(), null);
    }

    public CacheStats GetCacheStats()
    {
        var stats = new CacheStats { UniquePackageCount = uniquePackageCount };

        foreach (var (projectID, bucket) in projects ?? [])
        {
            stats.ProjectBuckets.Add(new BucketStats
            {
                Name = projectID.String(),
                ExportCount = bucket.Index?.entries.Count ?? 0,
                FileCount = bucket.Paths.Count,
                State = bucket.state,
                DependencyNames = bucket.DependencyNames,
            });
        }

        foreach (var (path, bucket) in nodeModules ?? [])
        {
            // Derive PackageNames from PackageFiles keys
            Set<string> packageNames = null;
            int fileCount = 0;
            if (bucket.PackageFiles != null)
            {
                packageNames = new Set<string>(bucket.PackageFiles.Count);
                foreach (var (name, paths) in bucket.PackageFiles)
                {
                    packageNames.Add(name);
                    fileCount += paths?.Count ?? 0;
                }
            }
            stats.NodeModulesBuckets.Add(new BucketStats
            {
                Name = path.AsString(),
                ExportCount = bucket.Index?.entries.Count ?? 0,
                FileCount = fileCount,
                State = bucket.state,
                DependencyNames = bucket.DependencyNames,
                PackageNames = packageNames,
            });
        }

        static int compareNames(BucketStats a, BucketStats b) => StringUtil.CompareCodePoints(a.Name, b.Name);
        GoSort.SortFunc(CollectionsMarshal.AsSpan(stats.ProjectBuckets), compareNames);
        GoSort.SortFunc(CollectionsMarshal.AsSpan(stats.NodeModulesBuckets), compareNames);
        return stats;
    }
}

public sealed class RegistryChange
{
    /// <summary>Empty if no file needs auto-imports now: then only the state of the buckets is updated.</summary>
    public PathKey RequestedFile;
    public RootedFilePath RequestedFileName;
    public Dictionary<PathKey, RootedFilePath> OpenFiles = [];
    public Set<DocumentUri> Changed = new();
    public Set<DocumentUri> Created = new();
    public Set<DocumentUri> Deleted = new();

    /// <summary>
    /// RebuiltPrograms maps from project ID to:
    ///   - true: the program was rebuilt with a different set of file names
    ///   - false: the program was rebuilt but the set of file names is unchanged
    /// </summary>
    public Dictionary<ProjectID, bool> RebuiltPrograms = [];
    public UserPreferences UserPreferences;
}

/// <summary>Used by many threads at once.</summary>
public interface RegistryCloneHost
{
    IFS FS();
    (ProjectID projectID, Program program) GetDefaultProject(PathKey path);
    Program GetProgramForProject(ProjectID projectID);
    InfoCacheEntry GetPackageJson(RootedFilePath fileName);
    SourceFile GetSourceFile(RootedFilePath fileName, PathKey path);
    void Dispose();
}

internal sealed class failedAmbientModuleLookupSource
{
    public RootedFilePath fileName;
    public string packageName = "";
}

internal sealed class bucketBuildResult
{
    public Action<RegistryBucket> replaceBucket;
    public PathKey resolutionPath;
    public Exception err;

    public RegistryBucket bucket;

    /// <summary>
    /// entrypoints are the resolved entrypoints from this bucket's packages,
    /// to be merged into the registry-level entrypoints map.
    /// </summary>
    public Dictionary<PathKey, List<ResolvedEntrypoint>> entrypoints = [];

    /// <summary>
    /// removedEntrypointPaths lists paths whose entrypoints should be removed from
    /// the registry-level map before merging new entrypoints. Used for granular updates.
    /// </summary>
    public List<PathKey> removedEntrypointPaths = [];

    /// <summary>File path to filename and package name</summary>
    public Dictionary<PathKey, failedAmbientModuleLookupSource> possibleFailedAmbientModuleLookupSources = [];

    /// <summary>Likely ambient module name</summary>
    public Set<string> possibleFailedAmbientModuleLookupTargets;
}

/// <summary>
/// discoveredPackage represents a package found during the discovery phase.
/// It holds the resolved package.json and realpath for deduplication.
/// When both a real package and a corresponding @types package exist (e.g., react + @types/react),
/// both are stored so extraction can fall back to the @types package if the real package has no
/// TypeScript entrypoints.
/// </summary>
internal sealed class discoveredPackage
{
    public string packageName;
    public InfoCacheEntry packageJson;
    public RootedDirectoryPath realpath;
    public InfoCacheEntry typesPackageJson;
    public RootedDirectoryPath typesRealpath;
    public bool isLocal; // true if realpath is within the workspace root
}

/// <summary>
/// perPackageExtractionResult holds the extraction output for one physical package.
/// Produced once per unique realpath during the extraction phase, then installed
/// into every bucket that needs it during the bucket-building phase.
/// </summary>
internal sealed class perPackageExtractionResult
{
    public readonly Dictionary<PathKey, RootedFilePath> packageFiles = [];
    public List<ResolvedEntrypoint> entrypoints;
    public readonly Dictionary<PathKey, List<Export>> exports = [];
    public readonly Dictionary<string, List<RootedFilePath>> ambientModules = [];
    public int statsExports;
    public int statsUsedChecker;
    public int skippedEntrypoints;
    public bool isSymlinked;
    public readonly Dictionary<PathKey, failedAmbientModuleLookupSource> failedAmbientModuleLookupSources = [];
    public readonly HashSet<string> failedAmbientModuleLookupTargets = [];
}

/// <summary>The place for the result of one extraction. It stays null if there is nothing to extract.</summary>
internal sealed class ExtractionSlot
{
    public perPackageExtractionResult Value;
}

/// <summary>packageExtractionResult holds the results of extracting exports from a set of packages.</summary>
internal sealed class packageExtractionResult
{
    public readonly Dictionary<PathKey, List<Export>> exports = [];
    public readonly Dictionary<string, Dictionary<PathKey, RootedFilePath>> packageFiles = [];
    public readonly Dictionary<string, List<RootedFilePath>> ambientModuleNames = [];
    public readonly Dictionary<PathKey, List<ResolvedEntrypoint>> entrypoints = [];
    public readonly HashSet<string> workspacePackages = [];
    public readonly Dictionary<PathKey, failedAmbientModuleLookupSource> possibleFailedAmbientModuleLookupSources = [];
    public readonly Set<string> possibleFailedAmbientModuleLookupTargets = new();
    public int statsExports;
    public int statsUsedChecker;
    public int skippedEntrypointsCount;
}

internal sealed class nodeModulesBucketTask
{
    public Projects.Dirty.MapEntry<PathKey, RegistryBucket> entry;
    public Set<string> dependencyNames;
    public RootedDirectoryPath dirName;
    public PathKey dirPath;

    // For granular updates.
    public bool isUpdate;
    public RegistryBucket existingBucket;
    public Set<string> dirtyPackages;

    // Filled by discovery.
    public Set<string> directoryPackageNames;
    public List<discoveredPackage> discovered;
}

/// <summary>
/// The phases of <see cref="updateIndexes"/> run in parallel. Go writes their results into locked maps; here each function
/// has its own place for the result, and the maps are filled after the phase, in the order of the inputs. With Go's
/// random order of maps gone too, equal inputs give equal indexes, in the same order.
/// </summary>
internal sealed class registryBuilder(Registry registry, RegistryCloneHost host, RootedDirectoryPath currentDirectory)
{
    private readonly Registry @base = registry;

    internal UserPreferences userPreferences = registry.userPreferences;
    private readonly Map<PathKey, registryDirectory> directories = new(registry.directories);
    private readonly Map<PathKey, RegistryBucket> nodeModules = new(registry.nodeModules);
    private readonly Map<ProjectID, RegistryBucket> projects = new(registry.projects);
    internal readonly MapBuilder<PathKey, SpecifierCache, SpecifierCache> specifierCache = new(registry.specifierCache, static x => x, static x => x);

    private int uniquePackageCount = registry.uniquePackageCount;
    private readonly MapBuilder<PathKey, List<ResolvedEntrypoint>, List<ResolvedEntrypoint>> entrypoints = new(registry.entrypoints, static x => x, static x => x);

    public Registry Build() => new(@base.caseSensitivity, userPreferences)
    {
        directories = directories.Finalize().result,
        nodeModules = nodeModules.Finalize().result,
        projects = projects.Finalize().result,
        specifierCache = specifierCache.Build(),
        uniquePackageCount = uniquePackageCount,
        entrypoints = entrypoints.Build(),
    };

    internal void updateBucketAndDirectoryExistence(RegistryChange change, LogTree logger)
    {
        long start = Stopwatch.GetTimestamp();
        Dictionary<ProjectID, bool> neededProjects = [];
        Dictionary<PathKey, RootedDirectoryPath> neededDirectories = [];
        void addNeeded(PathKey path, RootedFilePath fileName)
        {
            if (host.GetDefaultProject(path).projectID is { } projectID)
            {
                neededProjects[projectID] = true;
            }
            if (!specifierCache.Has(path))
            {
                specifierCache.Set(path, new SpecifierCache());
            }
            if (fileName.IsDynamic())
            {
                return;
            }
            var dir = fileName.Directory();
            var dirPath = path.Parent();
            while (neededDirectories.TryAdd(dirPath, dir))
            {
                var parentPath = dirPath.Parent();
                var parentDir = dir.AsPath().Directory();
                if (parentPath == dirPath || parentDir == dir)
                {
                    break;
                }
                dirPath = parentPath;
                dir = parentDir;
            }
        }
        foreach (var (path, fileName) in change.OpenFiles)
        {
            addNeeded(path, fileName);
        }
        if (!change.RequestedFile.IsEmpty)
        {
            addNeeded(change.RequestedFile, change.RequestedFileName);
        }

        foreach (var path in (@base.specifierCache ?? []).Keys)
        {
            if (!change.OpenFiles.ContainsKey(path) && path != change.RequestedFile)
            {
                specifierCache.Delete(path);
            }
        }

        CoreUtil.DiffMapsFunc(
            @base.projects,
            neededProjects,
            null,
            (projectID, _) =>
            {
                // Need and don't have
                projects.Add(projectID, RegistryBucket.New());
                logger?.Log($"Added project: {projectID.String()}");
            },
            (projectID, _) =>
            {
                // Have and don't need
                projects.Delete(projectID);
                logger?.Log($"Removed project: {projectID.String()}");
            },
            null);

        void updateDirectory(PathKey dirPath, RootedDirectoryPath dirName, bool packageJsonChanged)
        {
            var packageJsonFileName = dirName.ResolveFile("package.json");
            bool hasNodeModules = host.FS().DirectoryExists(dirName.ResolveDirectory("node_modules"));
            if (directories.Get(dirPath) is (var entry, true))
            {
                entry.ChangeIf(
                    dir => packageJsonChanged || dir.hasNodeModules != hasNodeModules,
                    dir =>
                    {
                        dir.packageJson = host.GetPackageJson(packageJsonFileName);
                        dir.hasNodeModules = hasNodeModules;
                    });
            }
            else
            {
                directories.Add(dirPath, new registryDirectory
                {
                    name = dirName,
                    packageJson = host.GetPackageJson(packageJsonFileName),
                    hasNodeModules = hasNodeModules,
                });
            }

            if (!hasNodeModules)
            {
                nodeModules.TryDelete(dirPath);
            }
            else if (!nodeModules.Get(dirPath).ok)
            {
                nodeModules.Add(dirPath, RegistryBucket.New());
            }
        }

        List<PathKey> addedNodeModulesDirs = [], removedNodeModulesDirs = [];
        bool packageJsonChanged(RootedDirectoryPath dirName)
        {
            var uri = LsConvUtil.FileNameToDocumentURI(dirName.ResolveFile("package.json"));
            return change.Changed.Has(uri) || change.Deleted.Has(uri) || change.Created.Has(uri);
        }
        bool hadNodeModules(PathKey dirPath) => @base.nodeModules != null && @base.nodeModules.ContainsKey(dirPath);
        CoreUtil.DiffMapsFunc(
            @base.directories,
            neededDirectories,
            (dir, dirName) => !packageJsonChanged(dirName) && dir.hasNodeModules == host.FS().DirectoryExists(dirName.ResolveDirectory("node_modules")),
            (dirPath, dirName) =>
            {
                // Need and don't have
                updateDirectory(dirPath, dirName, false);
                logger?.Log($"Added directory: {dirPath.AsString()}");
                if (nodeModules.Get(dirPath).ok && !hadNodeModules(dirPath))
                {
                    addedNodeModulesDirs.Add(dirPath);
                }
            },
            (dirPath, _) =>
            {
                // Have and don't need
                directories.Delete(dirPath);
                nodeModules.TryDelete(dirPath);
                logger?.Log($"Removed directory: {dirPath.AsString()}");
                if (hadNodeModules(dirPath))
                {
                    removedNodeModulesDirs.Add(dirPath);
                }
            },
            (dirPath, _, dirName) =>
            {
                updateDirectory(dirPath, dirName, packageJsonChanged(dirName));
                logger?.Log($"Changed directory: {dirPath.AsString()}");
            });

        if (logger != null)
        {
            foreach (var dirPath in addedNodeModulesDirs)
            {
                logger.Log($"Added node_modules bucket: {dirPath.AsString()}");
            }
            foreach (var dirPath in removedNodeModulesDirs)
            {
                logger.Log($"Removed node_modules bucket: {dirPath.AsString()}");
            }
            logger.Log($"Updated buckets and directories in {AutoImportUtil.since(start)}");
        }
    }

    internal void markBucketsDirty(RegistryChange change)
    {
        // Mark new program structures
        foreach (var (projectID, newFileNames) in change.RebuiltPrograms)
        {
            if (projects.Get(projectID) is (var bucket, true))
            {
                bucket.Change(bucket => bucket.state.newProgramStructure = newFileNames ? newProgramStructure.DifferentFileNames : newProgramStructure.SameFileNames);
            }
        }

        // Mark files dirty, bailing out if all buckets already have multiple files dirty
        HashSet<PathKey> cleanNodeModulesBuckets = [];
        HashSet<ProjectID> cleanProjectBuckets = [];
        nodeModules.Range(entry =>
        {
            if (!entry.Value().state.multipleFilesDirty)
            {
                cleanNodeModulesBuckets.Add(entry.Key());
            }
            return true;
        });
        projects.Range(entry =>
        {
            if (!entry.Value().state.multipleFilesDirty)
            {
                cleanProjectBuckets.Add(entry.Key());
            }
            return true;
        });

        void markNodeModulesDirty(PathKey dirPath, string packageName)
        {
            var entry = nodeModules.Get(dirPath).entry;
            entry.Change(bucket => bucket.markNodeModulesDirty(packageName));
            if (entry.Value().state.multipleFilesDirty)
            {
                cleanNodeModulesBuckets.Remove(dirPath); // .NET allows this in a foreach
            }
        }

        void markFilesDirty(Set<DocumentUri> uris)
        {
            foreach (var uri in uris.Keys() ?? [])
            {
                if (cleanNodeModulesBuckets.Count == 0 && cleanProjectBuckets.Count == 0)
                {
                    return;
                }
                var path = @base.caseSensitivity.PathKey(uri.FileName().AsPath());
                // For node_modules, mark the bucket dirty if anything changes in the directory.
                // The path could be either a symlink path (containing /node_modules/) or a realpath
                // (for symlinked project references). Both are recorded in Paths for granular updates.
                if (path.SplitAtCanonicalComponent("node_modules") is (var dirPath, _, true))
                {
                    if (cleanNodeModulesBuckets.Contains(dirPath))
                    {
                        // Look up the package name for granular updates
                        markNodeModulesDirty(dirPath, nodeModules.Get(dirPath).entry.Value().Paths.GetValueOrDefault(path, ""));
                    }
                }
                else
                {
                    // Check if this path (possibly a realpath of a workspace package) is in any bucket's Paths.
                    // This handles local workspace packages where the realpath doesn't contain /node_modules/.
                    foreach (var bucketDirPath in cleanNodeModulesBuckets)
                    {
                        if (nodeModules.Get(bucketDirPath).entry.Value().Paths.TryGetValue(path, out string packageName))
                        {
                            // Use the package name for granular updates
                            markNodeModulesDirty(bucketDirPath, packageName);
                        }
                    }
                }

                // For projects, mark the bucket dirty if the bucket contains the file directly.
                // Any other significant change, like a created failed lookup location, is
                // handled by newProgramStructure.
                foreach (var projectID in cleanProjectBuckets)
                {
                    var entry = projects.Get(projectID).entry;
                    if (entry.Value().Paths.ContainsKey(path))
                    {
                        // Project buckets don't use package-based granular updates
                        entry.Change(bucket => bucket.markProjectFileDirty(path));
                        if (entry.Value().state.multipleFilesDirty)
                        {
                            cleanProjectBuckets.Remove(projectID);
                        }
                    }
                }
            }
        }

        markFilesDirty(change.Created);
        markFilesDirty(change.Deleted);
        markFilesDirty(change.Changed);
    }

    internal void updateIndexes(Context ctx, RegistryChange change, LogTree logger)
    {
        if (host.GetDefaultProject(change.RequestedFile).projectID is not { } projectID)
        {
            return;
        }

        // Compute resolved package names and project reference output mappings for all projects upfront.
        // Resolved package names are needed to compute node_modules dependencies so packages that are
        // directly imported by programs are included even if not listed in package.json.
        // Project reference output mappings are needed to redirect extraction from output .d.ts files
        // to source files for packages that are project references.
        // We need all projects because a node_modules directory can be used by multiple projects.
        Dictionary<ProjectID, Set<string>> allResolvedPackageNames = [];
        Dictionary<PathKey, RootedFilePath> projectReferenceOutputs = [];
        // Compute which packages have implicit deep imports (subpath imports in packages
        // without exports). These packages need recursive directory search to discover
        // all auto-importable files, even when the preference is disabled.
        var allDeepImportPackages = new Set<string>();
        projects.Range(entry =>
        {
            var program = host.GetProgramForProject(entry.Key());
            if (program != null)
            {
                allResolvedPackageNames[entry.Key()] = AutoImportUtil.getResolvedPackageNames(ctx, program);
                AutoImportUtil.addProjectReferenceOutputMappings(program, projectReferenceOutputs);
                foreach (string name in program.DeepImportPackageNames().Keys() ?? [])
                {
                    allDeepImportPackages.Add(name);
                }
            }
            return true;
        });

        var fileExcludePatterns = userPreferences.ParsedAutoImportFileExcludePatterns(host.FS().CaseSensitivity());

        // Determine which packages need recursive directory search for this build.
        // null means all packages (preference is enabled for all).
        var targetRecursivePackages = userPreferences.AutoImportEntrypointDirectorySearch.IsTrue() ? null : allDeepImportPackages;

        // --- Collect node_modules tasks ---
        List<nodeModulesBucketTask> nodeModulesTasks = [];
        change.RequestedFile.ForEachAncestorDirectory(dirPath =>
        {
            if (nodeModules.Get(dirPath) is (var nodeModulesBucket, true))
            {
                var dirName = directories.Get(dirPath).entry.Value().name;
                var dependencies = computeDependenciesForNodeModulesDirectory(change, allResolvedPackageNames, dirPath);
                var bucket = nodeModulesBucket.Value();
                // !!! Optimization: handle different dependency set via granular updates
                bool needsFullRebuild = bucket.state.multipleFilesDirty ||
                    !bucket.DependencyNames.SetEquals(dependencies) ||
                    !bucket.state.buildPreferences.Equal(new bucketBuildPreferences(userPreferences)) ||
                    !AutoImportUtil.recursiveSearchSubset(targetRecursivePackages, bucket.state.recursiveSearchPackages);
                var dirtyPackages = bucket.state.DirtyPackages();
                if (needsFullRebuild || dirtyPackages.Len() > 0)
                {
                    nodeModulesTasks.Add(new nodeModulesBucketTask
                    {
                        entry = nodeModulesBucket,
                        dependencyNames = dependencies,
                        dirName = dirName,
                        dirPath = dirPath,
                        isUpdate = !needsFullRebuild,
                        existingBucket = needsFullRebuild ? null : bucket,
                        dirtyPackages = needsFullRebuild ? null : dirtyPackages,
                    });
                }
            }
            return (false, false);
        });

        var nodeModulesLogger = nodeModulesTasks.Count > 0 ? logger?.Fork("Building node_modules indexes") : null;

        // --- Phase 1: Discovery (parallel per bucket) ---
        // Resolve package.json and realpath for each package in each bucket.
        long discoveryStart = Stopwatch.GetTimestamp();
        var wg = CoreUtil.NewWorkGroup(0);
        foreach (var task in nodeModulesTasks)
        {
            wg.Queue(() =>
            {
                Set<string> packageNames;
                if (task.isUpdate)
                {
                    packageNames = task.dirtyPackages;
                }
                else
                {
                    task.directoryPackageNames = AutoImportUtil.getPackageNamesInNodeModules(task.dirName.ResolveDirectory("node_modules"), host.FS());
                    packageNames = task.dependencyNames ?? task.directoryPackageNames;
                }
                task.discovered = discoverBucketPackages(packageNames, task.dirName);
            });
        }
        wg.RunAndWait();
        nodeModulesLogger?.Log($"Discovered packages: {AutoImportUtil.since(discoveryStart)}");

        // --- Phase 2: Extraction (parallel per unique realpath) ---
        // Extract from main packages first. If a main package has no TypeScript entrypoints,
        // we fall back to extracting from @types in a second pass. Packages with no main
        // package extract directly from @types in the primary pass.
        long extractionStart = Stopwatch.GetTimestamp();
        Dictionary<RootedDirectoryPath, ExtractionSlot> extractions = [];
        void extract(RootedDirectoryPath realpath, InfoCacheEntry packageJson, string packageName, bool enableDirectorySearch)
        {
            var result = new ExtractionSlot();
            extractions.Add(realpath, result);
            wg.Queue(() =>
            {
                if (ctx.Err() == null)
                {
                    result.Value = extractPackage(ctx, packageJson, packageName, projectReferenceOutputs, fileExcludePatterns, enableDirectorySearch);
                }
            });
        }
        // Collect all packages that have an @types fallback. After the primary pass, we
        // filter to only those whose main extraction failed, then deduplicate by typesRealpath.
        List<discoveredPackage> typesFallbackCandidates = [];
        wg = CoreUtil.NewWorkGroup(0);
        foreach (var task in nodeModulesTasks)
        {
            foreach (var pkg in task.discovered)
            {
                if (!pkg.realpath.IsEmpty)
                {
                    if (!extractions.ContainsKey(pkg.realpath))
                    {
                        bool enableDirSearch = targetRecursivePackages == null ||
                            targetRecursivePackages.Has(pkg.packageName) ||
                            AutoImportUtil.knownRecursiveSearchPackages.Contains(pkg.packageName);
                        // Record actual directory-searched packages so the stored set
                        // reflects reality for rebuild detection and stats.
                        if (enableDirSearch)
                        {
                            targetRecursivePackages?.Add(pkg.packageName);
                        }
                        extract(pkg.realpath, pkg.packageJson, pkg.packageName, enableDirSearch);
                    }
                    if (!pkg.typesRealpath.IsEmpty)
                    {
                        typesFallbackCandidates.Add(pkg);
                    }
                }
                else if (!pkg.typesRealpath.IsEmpty && !extractions.ContainsKey(pkg.typesRealpath))
                {
                    // @types packages always get directory search
                    targetRecursivePackages?.Add(pkg.packageName);
                    extract(pkg.typesRealpath, pkg.typesPackageJson, pkg.packageName, enableDirectorySearch: true);
                }
            }
        }
        wg.RunAndWait();

        // For packages whose main extraction yielded nothing, fall back to @types.
        wg = CoreUtil.NewWorkGroup(0);
        foreach (var pkg in typesFallbackCandidates)
        {
            if (extractions[pkg.realpath].Value == null && !extractions.ContainsKey(pkg.typesRealpath))
            {
                // @types fallback packages always get directory search
                targetRecursivePackages?.Add(pkg.packageName);
                extract(pkg.typesRealpath, pkg.typesPackageJson, pkg.packageName, enableDirectorySearch: true);
            }
        }
        wg.RunAndWait();
        nodeModulesLogger?.Log($"Extracted exports: {AutoImportUtil.since(extractionStart)} ({extractions.Count} packages)");
        uniquePackageCount = extractions.Count;

        // --- Phase 3: Bucket building (parallel per bucket) ---
        // Each bucket installs the shared extraction results and builds its index.
        List<bucketBuildResult> allResults = [];

        wg = CoreUtil.NewWorkGroup(0);
        foreach (var task in nodeModulesTasks)
        {
            var br = new bucketBuildResult { replaceBucket = task.entry.Replace, resolutionPath = task.entry.Key() };
            allResults.Add(br);
            wg.Queue(() =>
            {
                var bucketLogger = nodeModulesLogger?.Fork(task.dirName.AsString());
                if (task.isUpdate)
                {
                    updateNodeModulesBucket(ctx, br, task.existingBucket, task.dirtyPackages, task.discovered, extractions, targetRecursivePackages, bucketLogger);
                }
                else
                {
                    buildNodeModulesBucket(ctx, br, task.dependencyNames, task.dirPath, task.discovered, task.directoryPackageNames, extractions, targetRecursivePackages, bucketLogger);
                }
            });
        }

        // Project bucket (not part of the three-phase pipeline — no cross-bucket dedup needed).
        if (projects.Get(projectID) is (var project, true))
        {
            var program = host.GetProgramForProject(projectID);
            var resolvedPackageNames = allResolvedPackageNames.GetValueOrDefault(projectID);
            bool shouldRebuild = project.Value().state.hasDirtyFileBesides(change.RequestedFile) ||
                !project.Value().state.buildPreferences.Equal(new bucketBuildPreferences(userPreferences));
            if (!shouldRebuild && project.Value().state.newProgramStructure > 0)
            {
                if (!project.Value().ResolvedPackageNames.SetEquals(resolvedPackageNames) || AutoImportUtil.hasNewNonNodeModulesFiles(program, project.Value()))
                {
                    shouldRebuild = true;
                }
                else
                {
                    project.Change(static b => b.state.newProgramStructure = newProgramStructure.False);
                }
            }
            if (shouldRebuild)
            {
                var br = new bucketBuildResult
                {
                    replaceBucket = project.Replace,
                    resolutionPath = @base.caseSensitivity.PathKey(program.BaseDirectory().AsPath()),
                };
                allResults.Add(br);
                wg.Queue(() => buildProjectBucket(ctx, br, program, resolvedPackageNames, fileExcludePatterns, logger?.Fork("Building project bucket " + projectID.String())));
            }
        }

        wg.RunAndWait();

        foreach (var br in allResults)
        {
            if (br.err != null)
            {
                continue;
            }
            foreach (var path in br.removedEntrypointPaths)
            {
                entrypoints.Delete(path);
            }
            foreach (var (path, entries) in br.entrypoints)
            {
                entrypoints.Set(path, entries);
            }
            br.replaceBucket(br.bucket);
        }

        // If we failed to resolve any alias exports by ending up at a non-relative module specifier
        // that didn't resolve to another package, it's probably an ambient module declared in another package.
        // We recorded these failures, along with the name of every ambient module declared elsewhere, so we
        // can do a second pass on the failed files, this time including the ambient modules declarations that
        // were missing the first time. Example: node_modules/fs-extra/index.d.ts is simply `export * from "fs"`,
        // but when trying to resolve the `export *`, we don't know where "fs" is declared. The aliasResolver
        // tries to find packages named "fs" on the file system, but after failing, records "fs" as a failure
        // for fs-extra/index.d.ts. Meanwhile, if we also processed node_modules/@types/node/fs.d.ts, we
        // recorded that file as declaring the ambient module "fs". In the second pass, we combine those two
        // files and reprocess fs-extra/index.d.ts, this time finding "fs" declared in @types/node.
        long secondPassStart = Stopwatch.GetTimestamp();
        int secondPassFileCount = 0;
        foreach (var br in allResults)
        {
            if (br.err != null)
            {
                continue;
            }
            HashSet<RootedFilePath> rootFileNames = [];
            List<SourceFile> rootFiles = [];
            foreach (string target in br.possibleFailedAmbientModuleLookupTargets.Keys() ?? [])
            {
                foreach (var fileName in resolveAmbientModuleName(target, br.resolutionPath) ?? [])
                {
                    if (!rootFileNames.Add(fileName))
                    {
                        continue;
                    }
                    secondPassFileCount++;
                    // DIVERGENCE: a file that is gone by now is left out. Go gives its checker a nil file.
                    if (host.GetSourceFile(fileName, @base.caseSensitivity.PathKey(fileName.AsPath())) is { } file)
                    {
                        rootFiles.Add(file);
                    }
                }
            }
            if (rootFiles.Count > 0)
            {
                var moduleResolver = AutoImportUtil.getModuleResolver(host, currentDirectory, null);
                var resolver = new aliasResolver([.. rootFiles], null, host, moduleResolver, static (_, _) => { });
                var (ch, _) = CheckerUtil.NewChecker(resolver, null);
                foreach (var (path, source) in br.possibleFailedAmbientModuleLookupSources)
                {
                    if (resolver.getSourceFile(source.fileName, path) is not { } sourceFile)
                    {
                        continue; // DIVERGENCE: as above
                    }
                    var extractor = new exportExtractor(source.packageName, ch, @base.caseSensitivity, moduleResolver,
                        fileName => TsPathUtil.RootedFilePathFromPath(host.FS().Realpath(fileName.AsPath())));
                    foreach (var exp in extractor.extractFromFile(sourceFile))
                    {
                        br.bucket.Index.insertAsWords(exp);
                    }
                }
            }
        }

        if (nodeModulesLogger != null)
        {
            if (secondPassFileCount > 0)
            {
                nodeModulesLogger.Log($"{secondPassFileCount} files required second pass, took {AutoImportUtil.since(secondPassStart)}");
            }
            nodeModulesLogger.Log($"Total: {AutoImportUtil.since(discoveryStart)}");
        }
    }

    private void buildProjectBucket(Context ctx, bucketBuildResult result, Program program, Set<string> resolvedPackageNames, SpecMatcher fileExcludePatterns, LogTree logger)
    {
        if (ctx.Err() is { } err)
        {
            result.err = err;
            return;
        }

        long start = Stopwatch.GetTimestamp();
        var moduleResolver = AutoImportUtil.getModuleResolver(host, currentDirectory, null);
        var projectRootPath = @base.caseSensitivity.PathKey(program.BaseDirectory().AsPath());
        var symlinkCache = program.GetSymlinkCache();
        var checkerPool = new CheckerPool(program);
        int skippedFileCount = 0;

        List<SourceFile> files = [];
        foreach (var file in program.GetSourceFiles())
        {
            if (file.IsContentMapperSupplemental() || AutoImportUtil.isIgnoredFile(program, file))
            {
                continue;
            }
            if (fileExcludePatterns != null && fileExcludePatterns.MatchFileName(file.FileName()))
            {
                skippedFileCount++;
                continue;
            }
            // Ordinary node_modules files are owned by node_modules buckets. Content-mapped files are not
            // discovered by those buckets, but files already transformed in the Program can be indexed here.
            if (file.ContentMapper() == "" &&
                (file.FileName().ContainsLowercaseDirectorySequence("/node_modules/") ||
                    AutoImportUtil.hasSymlinkToNodeModules(file.PathKey(), projectRootPath, symlinkCache)))
            {
                continue;
            }
            files.Add(file);
        }

        var exports = new (List<Export> exports, int count, int usedChecker)[files.Count];
        var wg = CoreUtil.NewWorkGroup(CheckerPool.MaxSize);
        for (int i = 0; i < exports.Length; i++)
        {
            int index = i;
            wg.Queue(() =>
            {
                if (ctx.Err() == null)
                {
                    var checker = checkerPool.Get();
                    var extractor = new exportExtractor("", checker, @base.caseSensitivity, moduleResolver, null);
                    var fileExports = extractor.extractFromFile(files[index]);
                    exports[index] = (fileExports, extractor.exports, extractor.usedChecker);
                    checkerPool.Return(checker);
                }
            });
        }
        wg.RunAndWait();

        long indexStart = Stopwatch.GetTimestamp();
        var idx = new Index<Export>();
        var paths = new Dictionary<PathKey, string>(files.Count);
        int exportCount = 0, usedChecker = 0;
        for (int i = 0; i < exports.Length; i++)
        {
            var (fileExports, count, used) = exports[i];
            if (fileExports == null)
            {
                continue; // canceled
            }
            paths[files[i].PathKey()] = ""; // Empty string for project buckets
            foreach (var exp in fileExports)
            {
                idx.insertAsWords(exp);
            }
            exportCount += count;
            usedChecker += used;
        }

        result.bucket = new RegistryBucket
        {
            Paths = paths,
            Index = idx,
            ResolvedPackageNames = resolvedPackageNames,
            state = new BucketState { buildPreferences = new bucketBuildPreferences(userPreferences) },
        };

        if (logger != null)
        {
            logger.Log($"Extracted exports: {LoggingUtil.FormatDuration(Stopwatch.GetElapsedTime(start, indexStart))} ({exportCount} exports, {usedChecker} used checker, {checkerPool.CreatedCount()} created checkers)");
            if (skippedFileCount > 0)
            {
                logger.Log($"Skipped {skippedFileCount} files due to exclude patterns");
            }
            logger.Log($"Built index: {AutoImportUtil.since(indexStart)}");
            logger.Log($"Bucket total: {AutoImportUtil.since(start)}");
        }

        // DIVERGENCE: Go does not report this here, so the bucket without the skipped files would count as up to date.
        result.err = ctx.Err();
    }

    private Set<string> computeDependenciesForNodeModulesDirectory(RegistryChange change, Dictionary<ProjectID, Set<string>> allResolvedPackageNames, PathKey dirPath)
    {
        // If any open files are in scope of this directory but not in scope of any package.json,
        // we need to add all packages in this node_modules directory.
        foreach (var path in change.OpenFiles.Keys)
        {
            if (dirPath.ContainsPath(path) && getNearestAncestorDirectoryWithPackageJson(path) == null)
            {
                return null;
            }
        }

        // Get all package.jsons that have this node_modules directory in their spine
        var dependencies = new Set<string>();
        directories.Range(entry =>
        {
            if (entry.Value().packageJson.Exists() && dirPath.ContainsPath(entry.Key()))
            {
                AutoImportUtil.addPackageJsonDependencies(entry.Value().packageJson.Contents, dependencies);
            }
            return true;
        });

        // Add packages that are directly imported by programs but not listed in package.json.
        // This ensures node_modules files are always in node_modules buckets.
        // Include packages from all projects that have this node_modules directory in their spine.
        foreach (var resolvedPackageNames in allResolvedPackageNames.Values)
        {
            foreach (string name in resolvedPackageNames.Keys() ?? [])
            {
                dependencies.Add(name);
            }
        }

        return dependencies;
    }

    /// <summary>
    /// discoverBucketPackages resolves the package.json and realpath for each package name
    /// in a node_modules directory. This is the discovery phase of the three-phase extraction pipeline.
    /// </summary>
    private List<discoveredPackage> discoverBucketPackages(Set<string> packageNames, RootedDirectoryPath dirName)
    {
        var result = new List<discoveredPackage>(packageNames.Len());
        var caseSensitivity = host.FS().CaseSensitivity();
        var currentDirectoryPath = caseSensitivity.PathKey(currentDirectory.AsPath());
        foreach (string packageName in packageNames.Keys() ?? [])
        {
            string typesPackageName = ModuleUtil.GetTypesPackageName(packageName);
            var packageJson = host.GetPackageJson(dirName.ResolveFile(TsPathUtil.CombinePaths("node_modules", packageName, "package.json")));
            InfoCacheEntry typesPackageJson = null;
            if (packageName != typesPackageName)
            {
                var typesJson = host.GetPackageJson(dirName.ResolveFile(TsPathUtil.CombinePaths("node_modules", typesPackageName, "package.json")));
                if (typesJson.DirectoryExists)
                {
                    typesPackageJson = typesJson;
                }
            }
            RootedDirectoryPath realpathOf(InfoCacheEntry packageJson) =>
                TsPathUtil.RootedDirectoryPathFromPath(host.FS().Realpath(packageJson.PackageDirectory.AsDirectoryPath().AsPath()));
            var realpath = packageJson.DirectoryExists ? realpathOf(packageJson) : default;
            result.Add(new discoveredPackage
            {
                packageName = packageName,
                packageJson = packageJson,
                realpath = realpath,
                typesPackageJson = typesPackageJson,
                typesRealpath = typesPackageJson != null ? realpathOf(typesPackageJson) : default,
                isLocal = !realpath.IsEmpty &&
                    !realpath.ContainsLowercaseDirectorySequence("/node_modules/") &&
                    currentDirectoryPath.ContainsPath(caseSensitivity.PathKey(realpath.AsPath())),
            });
        }
        return result;
    }

    /// <summary>
    /// extractPackage extracts exports from a single package.json.
    /// This runs once per unique realpath during the extraction phase.
    /// Returns null if the package has no extractable entrypoints.
    /// </summary>
    private perPackageExtractionResult extractPackage(
        Context ctx,
        InfoCacheEntry packageJson,
        string packageName,
        Dictionary<PathKey, RootedFilePath> projectReferenceOutputs,
        SpecMatcher fileExcludePatterns,
        bool enableDirectorySearch)
    {
        if (packageJson == null || !packageJson.DirectoryExists)
        {
            return null;
        }
        var (toRealpath, toSymlink) = AutoImportUtil.getPackageRealpathFuncs(host.FS(), packageJson.PackageDirectory.AsDirectoryPath());
        var resolver = AutoImportUtil.getModuleResolver(host, currentDirectory, toRealpath);
        var allEntrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, packageName, enableDirectorySearch);
        if (allEntrypoints == null)
        {
            return null;
        }

        List<ResolvedEntrypoint> packageEntrypoints = [.. allEntrypoints];
        int skippedEntrypoints = fileExcludePatterns == null ? 0 : packageEntrypoints.RemoveAll(entrypoint => fileExcludePatterns.MatchFileName(entrypoint.ResolvedFileName));
        if (packageEntrypoints.Count == 0)
        {
            return null;
        }

        var result = new perPackageExtractionResult { entrypoints = packageEntrypoints, skippedEntrypoints = skippedEntrypoints };

        // Resolve entrypoint source files and build the alias resolver.
        var seenFiles = new HashSet<PathKey>(packageEntrypoints.Count);
        var rootFiles = new SourceFile[packageEntrypoints.Count];
        Dictionary<PathKey, pathAndFileName> symlinks = [];
        var wg = CoreUtil.NewWorkGroup(0);
        for (int i = 0; i < rootFiles.Length; i++)
        {
            int index = i;
            var entrypoint = packageEntrypoints[i];
            var fileName = entrypoint.SymlinkOrRealpath();
            var realpathFileName = entrypoint.ResolvedFileName;
            var realpathPath = @base.caseSensitivity.PathKey(realpathFileName.AsPath());

            if (projectReferenceOutputs.TryGetValue(realpathPath, out var inputFileName))
            {
                fileName = toSymlink(inputFileName);
                realpathFileName = inputFileName;
                realpathPath = @base.caseSensitivity.PathKey(realpathFileName.AsPath());
            }

            if (!seenFiles.Add(realpathPath))
            {
                continue;
            }
            if (fileName != realpathFileName)
            {
                symlinks[realpathPath] = new pathAndFileName(@base.caseSensitivity.PathKey(fileName.AsPath()), fileName);
                result.isSymlinked = true;
            }
            wg.Queue(() =>
            {
                var file = host.GetSourceFile(realpathFileName, realpathPath);
                if (file != null)
                {
                    BinderUtil.BindSourceFile(file);
                }
                rootFiles[index] = file;
            });
        }
        wg.RunAndWait();
        rootFiles = Array.FindAll(rootFiles, static f => f != null);

        var sources = result.failedAmbientModuleLookupSources;
        var aliasResolver = new aliasResolver(rootFiles, symlinks, host, resolver, (source, moduleName) =>
        {
            result.failedAmbientModuleLookupTargets.Add(moduleName);
            if (!sources.ContainsKey(source.PathKey()))
            {
                sources.Add(source.PathKey(), new failedAmbientModuleLookupSource { fileName = source.FileName() });
            }
        });

        var (ch, _) = CheckerUtil.NewChecker(aliasResolver, null);
        var extractor = new exportExtractor(packageName, ch, @base.caseSensitivity, resolver, toRealpath);

        HashSet<PathKey> nonModuleFiles = [];
        foreach (var entrypoint in rootFiles)
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            var fileExports = extractor.extractFromFile(entrypoint);
            foreach (string name in entrypoint.AmbientModuleNames ?? [])
            {
                AutoImportUtil.append(result.ambientModules, name, entrypoint.FileName());
            }
            result.packageFiles[entrypoint.PathKey()] = entrypoint.FileName();
            bool hasSymlink = symlinks.TryGetValue(entrypoint.PathKey(), out var symlink);
            if (hasSymlink)
            {
                result.packageFiles[symlink.path] = symlink.fileName;
            }

            bool hasExports = entrypoint.ExternalModuleIndicator != null;
            if (sources.TryGetValue(entrypoint.PathKey(), out var source))
            {
                source.packageName = packageName;
            }
            else
            {
                result.exports[entrypoint.PathKey()] = fileExports;
                hasExports &= fileExports.Count > 0;
            }

            if (!hasExports)
            {
                nonModuleFiles.Add(entrypoint.PathKey());
                if (hasSymlink)
                {
                    nonModuleFiles.Add(symlink.path);
                }
            }
        }

        // Discard entrypoints for non-module files and empty modules.
        result.entrypoints.RemoveAll(ep => nonModuleFiles.Contains(ep.ResolvedPath));

        result.statsExports = extractor.exports;
        result.statsUsedChecker = extractor.usedChecker;
        return result;
    }

    private void buildNodeModulesBucket(
        Context ctx,
        bucketBuildResult result,
        Set<string> dependencies,
        PathKey dirPath,
        List<discoveredPackage> discovered,
        Set<string> directoryPackageNames,
        Dictionary<RootedDirectoryPath, ExtractionSlot> extractions,
        Set<string> recursiveSearchPackages,
        LogTree logger)
    {
        if (ctx.Err() is { } err)
        {
            result.err = err;
            return;
        }

        var extraction = AutoImportUtil.installExtractions(discovered, extractions);

        long indexStart = Stopwatch.GetTimestamp();
        // Build PackageFiles with all directory package names; indexed packages have
        // non-null maps, unindexed packages have null maps.
        var allPackageFiles = new Dictionary<string, Dictionary<PathKey, RootedFilePath>>(directoryPackageNames.Len());
        foreach (string pkgName in directoryPackageNames.Keys() ?? [])
        {
            allPackageFiles[pkgName] = extraction.packageFiles.GetValueOrDefault(pkgName);
        }

        var index = new Index<Export>();
        // Build Paths as reverse mapping from path to package name.
        // Only include paths for local workspace packages (eligible for granular updates).
        Dictionary<PathKey, string> paths = [];
        AutoImportUtil.addExtraction(extraction, index, paths);

        result.bucket = new RegistryBucket
        {
            Index = index,
            DependencyNames = dependencies,
            PackageFiles = allPackageFiles,
            AmbientModuleNames = extraction.ambientModuleNames,
            Paths = paths,
            state = new BucketState
            {
                buildPreferences = new bucketBuildPreferences(userPreferences),
                recursiveSearchPackages = recursiveSearchPackages.Clone(),
            },
        };
        result.entrypoints = extraction.entrypoints;
        result.possibleFailedAmbientModuleLookupSources = extraction.possibleFailedAmbientModuleLookupSources;
        result.possibleFailedAmbientModuleLookupTargets = extraction.possibleFailedAmbientModuleLookupTargets;

        // Compute old entrypoint paths to remove from the registry-level map.
        // For a full rebuild, all entrypoints belonging to the old bucket's packages must be removed.
        if (@base.entrypoints != null && nodeModules.Get(dirPath) is (var oldEntry, true))
        {
            foreach (var files in (oldEntry.Value().PackageFiles ?? []).Values)
            {
                foreach (var path in (files ?? []).Keys)
                {
                    if (@base.entrypoints.ContainsKey(path))
                    {
                        result.removedEntrypointPaths.Add(path);
                    }
                }
            }
        }

        if (logger != null)
        {
            logger.Log($"Installed {extraction.statsExports} exports ({extraction.statsUsedChecker} used checker)");
            if (extraction.skippedEntrypointsCount > 0)
            {
                logger.Log($"Skipped {extraction.skippedEntrypointsCount} entrypoints due to exclude patterns");
            }
            logger.Log($"Built index: {AutoImportUtil.since(indexStart)}");
        }

        result.err = ctx.Err();
    }

    /// <summary>
    /// updateNodeModulesBucket performs a granular update of the node_modules bucket,
    /// re-extracting only the dirty packages and merging with the existing bucket.
    /// </summary>
    private void updateNodeModulesBucket(
        Context ctx,
        bucketBuildResult result,
        RegistryBucket existingBucket,
        Set<string> dirtyPackages,
        List<discoveredPackage> discovered,
        Dictionary<RootedDirectoryPath, ExtractionSlot> extractions,
        Set<string> recursiveSearchPackages,
        LogTree logger)
    {
        if (ctx.Err() is { } err)
        {
            result.err = err;
            return;
        }

        long start = Stopwatch.GetTimestamp();
        var extraction = AutoImportUtil.installExtractions(discovered, extractions);

        long indexStart = Stopwatch.GetTimestamp();

        // Clone the existing index, excluding exports from dirty packages
        var newIndex = existingBucket.Index.Clone(exp => !dirtyPackages.Has(exp.PackageName));

        // Clone PackageFiles, removing dirty packages
        var newPackageFiles = new Dictionary<string, Dictionary<PathKey, RootedFilePath>>(existingBucket.PackageFiles);
        foreach (string pkgName in dirtyPackages.Keys() ?? [])
        {
            newPackageFiles.Remove(pkgName);
        }
        // Add newly extracted package files
        foreach (var (pkgName, files) in extraction.packageFiles)
        {
            newPackageFiles[pkgName] = files;
        }

        // Clone Paths, removing dirty package paths
        var newPaths = new Dictionary<PathKey, string>(existingBucket.Paths.Count);
        foreach (var (path, pkgName) in existingBucket.Paths)
        {
            if (!dirtyPackages.Has(pkgName))
            {
                newPaths[path] = pkgName;
            }
        }

        bool isInDirtyPackage(PathKey path) => existingBucket.Paths.TryGetValue(path, out string pkgName) && dirtyPackages.Has(pkgName);

        // Clone AmbientModuleNames, removing dirty package entries
        var newAmbientModuleNames = new Dictionary<string, List<RootedFilePath>>(existingBucket.AmbientModuleNames.Count);
        foreach (var (moduleName, fileNames) in existingBucket.AmbientModuleNames)
        {
            // Filter out files from dirty packages
            foreach (var fileName in fileNames)
            {
                if (!isInDirtyPackage(@base.caseSensitivity.PathKey(fileName.AsPath())))
                {
                    AutoImportUtil.append(newAmbientModuleNames, moduleName, fileName);
                }
            }
        }
        // Add newly extracted ambient module names
        foreach (var (moduleName, fileNames) in extraction.ambientModuleNames)
        {
            foreach (var fileName in fileNames)
            {
                AutoImportUtil.append(newAmbientModuleNames, moduleName, fileName);
            }
        }

        // Collect entrypoint paths that need to be removed from the registry-level map
        // (paths belonging to dirty packages)
        foreach (var path in (@base.entrypoints ?? []).Keys)
        {
            if (isInDirtyPackage(path))
            {
                result.removedEntrypointPaths.Add(path);
            }
        }

        // Insert newly extracted exports into the index, and paths for newly extracted workspace packages
        AutoImportUtil.addExtraction(extraction, newIndex, newPaths);

        result.bucket = new RegistryBucket
        {
            Index = newIndex,
            DependencyNames = existingBucket.DependencyNames,
            PackageFiles = newPackageFiles,
            AmbientModuleNames = newAmbientModuleNames,
            Paths = newPaths,
            state = new BucketState
            {
                buildPreferences = new bucketBuildPreferences(userPreferences),
                recursiveSearchPackages = recursiveSearchPackages.Clone(),
            },
        };
        result.entrypoints = extraction.entrypoints;
        result.possibleFailedAmbientModuleLookupSources = extraction.possibleFailedAmbientModuleLookupSources;
        result.possibleFailedAmbientModuleLookupTargets = extraction.possibleFailedAmbientModuleLookupTargets;

        if (logger != null)
        {
            logger.Log($"Granular update of {dirtyPackages.Len()} packages: {LoggingUtil.FormatDuration(Stopwatch.GetElapsedTime(start, indexStart))} ({extraction.statsExports} exports)");
            logger.Log($"Built index: {AutoImportUtil.since(indexStart)}");
        }

        result.err = ctx.Err();
    }

    private registryDirectory getNearestAncestorDirectoryWithPackageJson(PathKey filePath) =>
        filePath.Parent().ForEachAncestorDirectory<registryDirectory>(dirPath =>
            directories.Get(dirPath) is (var dirEntry, true) && dirEntry.Value().packageJson.Exists() ? (dirEntry.Value(), true) : default).result;

    private List<RootedFilePath> resolveAmbientModuleName(string moduleName, PathKey fromPath) =>
        fromPath.ForEachAncestorDirectory<List<RootedFilePath>>(dirPath =>
            nodeModules.Get(dirPath) is (var bucket, true) && bucket.Value().AmbientModuleNames.TryGetValue(moduleName, out var fileNames) ? (fileNames, true) : default).result;
}

public static partial class AutoImportUtil
{
    internal static readonly HashSet<string> knownRecursiveSearchPackages =
    [
        "@material-ui/core",
        "@material-ui/icons",
        "@sap/cds",
        "@testing-library/react-native",
        "ajv",
        "asap",
        "async",
        "aws-sdk",
        "braintree-web",
        "core-js",
        "core-js-pure",
        "crypto-js",
        "cypress-mochawesome-reporter",
        "dd-trace",
        "dumi",
        "dva",
        "egg-mock",
        "electron-log",
        "es-abstract",
        "es6-promise",
        "eslint-config-taro",
        "expo",
        "expo-router",
        "flow-remove-types",
        "gatsby",
        "glamor",
        "gluegun",
        "graphology-indices",
        "graphology-traversal",
        "graphology-utils",
        "jest-expo",
        "lodash",
        "lodash-es",
        "moment",
        "mz",
        "next",
        "pdfjs-dist",
        "protobufjs",
        "react-app-polyfill",
        "react-dev-utils",
        "react-devtools-inline",
        "recast",
        "semver",
        "stylelint-config-html",
        "umi",
        "web3-provider-engine",
        "webpack",
    ];

    internal static string since(long start) => LoggingUtil.FormatDuration(Stopwatch.GetElapsedTime(start));

    internal static void append<K, V>(Dictionary<K, List<V>> lists, K key, V value) where K : notnull
    {
        ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(lists, key, out _);
        (list ??= []).Add(value);
    }

    /// <summary>
    /// recursiveSearchSubset reports whether target is a subset of current.
    /// null represents "all packages" — a superset of every concrete set.
    /// Returns true if the current set already covers everything the target needs,
    /// meaning no rebuild is required for recursive search purposes.
    /// </summary>
    internal static bool recursiveSearchSubset(Set<string> target, Set<string> current)
    {
        if (target == null)
        {
            // Target wants all packages searched — only satisfied if current is also all.
            return current == null;
        }
        // If current searched all packages, any concrete target is satisfied.
        return current == null || target.IsSubsetOf(current);
    }

    /// <summary>Go: a method of <c>*Registry</c>, which may be nil.</summary>
    public static bool IsPreparedForImportingFile(this Registry r, RootedFilePath fileName, ProjectID projectID, UserPreferences preferences)
    {
        if (r?.projects == null || !r.projects.TryGetValue(projectID, out var projectBucket))
        {
            return false;
        }
        var path = r.caseSensitivity.PathKey(fileName.AsPath());
        if (projectBucket.state.possiblyNeedsRebuildForFile(path, preferences))
        {
            return false;
        }

        var dirPath = path.Parent();
        while (true)
        {
            if (r.nodeModules != null && r.nodeModules.TryGetValue(dirPath, out var dirBucket) &&
                dirBucket.state.possiblyNeedsRebuildForFile(path, preferences))
            {
                return false;
            }
            var parent = dirPath.Parent();
            if (parent == dirPath)
            {
                return true;
            }
            dirPath = parent;
        }
    }

    internal static bool hasNewNonNodeModulesFiles(Program program, RegistryBucket bucket)
    {
        if (bucket.state.newProgramStructure != newProgramStructure.DifferentFileNames)
        {
            return false;
        }
        foreach (var file in program.GetSourceFiles())
        {
            if (!file.IsContentMapperSupplemental() &&
                !file.FileName().ContainsLowercaseDirectorySequence("/node_modules/") &&
                !isIgnoredFile(program, file) &&
                !bucket.Paths.ContainsKey(file.PathKey()))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool isIgnoredFile(Program program, SourceFile file) =>
        program.IsSourceFileDefaultLibrary(file.PathKey()) || program.IsGlobalTypingsFile(file.FileName());

    /// <summary>
    /// hasSymlinkToNodeModules checks if a file's realpath has a symlink that points
    /// to a node_modules directory. This is used to skip files in the project bucket
    /// that would be duplicated by the node_modules bucket via their symlink.
    /// </summary>
    internal static bool hasSymlinkToNodeModules(PathKey filePath, PathKey projectRootPath, KnownSymlinks symlinkCache)
    {
        // Keep files inside this project indexed in project buckets even if they are
        // reachable through a node_modules symlink from elsewhere.
        if (symlinkCache == null || projectRootPath.ContainsPath(filePath))
        {
            return false;
        }

        bool found = false;
        // First check if the file itself has a symlink to node_modules
        if (symlinkCache.FilesByRealpath() is { } filesByRealpath && filesByRealpath.TryLoad(filePath, out var fileSymlinks))
        {
            fileSymlinks.Range(symlinkPath =>
            {
                found = symlinkPath.ContainsLowercaseDirectorySequence("/node_modules/");
                return !found;
            });
            if (found)
            {
                return true;
            }
        }

        // Fall back to checking ancestor directories
        if (symlinkCache.DirectoriesByRealpath() is not { } directoriesByRealpath || directoriesByRealpath.IsEmpty())
        {
            return false;
        }
        filePath.ForEachAncestorDirectory(dirPath =>
        {
            if (directoriesByRealpath.TryLoad(dirPath, out var symlinkPaths))
            {
                // Check if any of the symlinks point to a node_modules directory
                symlinkPaths.Range(symlinkPath =>
                {
                    found = symlinkPath.ContainsLowercaseDirectorySequence("/node_modules/");
                    return !found;
                });
            }
            return (false, found); // stop if we found a match
        });
        return found;
    }

    /// <summary>
    /// installExtractions aggregates pre-extracted per-package results into a single
    /// packageExtractionResult for one bucket. This is the install phase of the three-phase pipeline.
    /// </summary>
    internal static packageExtractionResult installExtractions(
        List<discoveredPackage> discovered,
        Dictionary<RootedDirectoryPath, ExtractionSlot> extractions)
    {
        var result = new packageExtractionResult();

        foreach (var pkg in discovered)
        {
            var extraction = extractions.GetValueOrDefault(pkg.realpath)?.Value ?? extractions.GetValueOrDefault(pkg.typesRealpath)?.Value;
            if (extraction == null)
            {
                continue;
            }
            foreach (var (path, exports) in extraction.exports)
            {
                result.exports[path] = exports;
            }
            ref var packageFiles = ref CollectionsMarshal.GetValueRefOrAddDefault(result.packageFiles, pkg.packageName, out _);
            packageFiles ??= new Dictionary<PathKey, RootedFilePath>(extraction.packageFiles.Count);
            foreach (var (path, fileName) in extraction.packageFiles)
            {
                packageFiles[path] = fileName;
            }
            foreach (var (name, fileNames) in extraction.ambientModules)
            {
                foreach (var fileName in fileNames)
                {
                    append(result.ambientModuleNames, name, fileName);
                }
            }
            foreach (var entrypoint in extraction.entrypoints)
            {
                append(result.entrypoints, entrypoint.ResolvedPath, entrypoint);
            }
            foreach (var (path, source) in extraction.failedAmbientModuleLookupSources)
            {
                result.possibleFailedAmbientModuleLookupSources.TryAdd(path, source);
            }
            foreach (string target in extraction.failedAmbientModuleLookupTargets)
            {
                result.possibleFailedAmbientModuleLookupTargets.Add(target);
            }
            if (extraction.isSymlinked && pkg.isLocal)
            {
                result.workspacePackages.Add(pkg.packageName);
            }
            result.statsExports += extraction.statsExports;
            result.statsUsedChecker += extraction.statsUsedChecker;
            result.skippedEntrypointsCount += extraction.skippedEntrypoints;
        }

        return result;
    }

    /// <summary>Adds the exports to the index of a bucket, and the files of the workspace packages to its paths.</summary>
    internal static void addExtraction(packageExtractionResult extraction, Index<Export> index, Dictionary<PathKey, string> paths)
    {
        foreach (string pkgName in extraction.workspacePackages)
        {
            if (extraction.packageFiles.TryGetValue(pkgName, out var files))
            {
                foreach (var path in files.Keys)
                {
                    paths[path] = pkgName;
                }
            }
        }
        foreach (var fileExports in extraction.exports.Values)
        {
            foreach (var exp in fileExports)
            {
                index.insertAsWords(exp);
            }
        }
    }
}

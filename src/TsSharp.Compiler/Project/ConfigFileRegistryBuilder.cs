// Ported from TypeScript v7.1.2: tsc/internal/project/configfileregistrybuilder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using ConfigEntry = TsSharp.Projects.Dirty.SyncMapEntry<TsSharp.TsPath.PathKey, TsSharp.Projects.ConfigFileEntry>;
using Mapper = TsSharp.ContentMapping.Mapper;

namespace TsSharp.Projects;

internal readonly record struct ChangeFileResult(HashSet<ID>? AffectedProjects, HashSet<PathKey>? AffectedFiles)
{
    public bool IsEmpty() => AffectedProjects is not { Count: > 0 } && AffectedFiles is not { Count: > 0 };
}

/// <summary>
/// configFileRegistryBuilder tracks changes made on top of a previous
/// configFileRegistry, producing a new clone with `finalize()` after
/// all changes have been made.
/// </summary>
internal sealed class ConfigFileRegistryBuilder : ParseConfigHost, TsOptions.ExtendedConfigCache
{
    private readonly bool hasRelativePatternCapability;
    internal readonly SourceFS fs;
    private readonly CaseSensitivity caseSensitivity;
    private readonly Func<PathKey, bool> isOpenFile;
    private readonly SharedExtendedConfigCache extendedConfigCache;
    private readonly ulong snapshotID;
    private readonly SessionOptions sessionOptions;
    private readonly string customConfigFileName;

    private readonly ConfigFileRegistry @base;
    internal readonly Dirty.SyncMap<PathKey, ConfigFileEntry> configs;
    internal readonly Dirty.Map<PathKey, ConfigFileNames> configFileNames;
    private readonly bool customConfigFileNameChanged;
    private readonly Lock contentMappersMu = new();
    private ConfiguredContentMappers? allConfiguredContentMappers;

    internal ConfigFileRegistryBuilder(
        bool hasRelativePatternCapability,
        SnapshotFSBuilder fs,
        Func<PathKey, bool> isOpenFile,
        ConfigFileRegistry oldConfigFileRegistry,
        SharedExtendedConfigCache extendedConfigCache,
        ulong snapshotID,
        SessionOptions sessionOptions,
        string customConfigFileName)
    {
        this.hasRelativePatternCapability = hasRelativePatternCapability;
        this.fs = new SourceFS(tracking: false, fs);
        caseSensitivity = this.fs.CaseSensitivity();
        this.isOpenFile = isOpenFile;
        @base = oldConfigFileRegistry;
        this.sessionOptions = sessionOptions;
        this.extendedConfigCache = extendedConfigCache;
        this.snapshotID = snapshotID;
        this.customConfigFileName = customConfigFileName;
        customConfigFileNameChanged = customConfigFileName != oldConfigFileRegistry.customConfigFileName;
        allConfiguredContentMappers = oldConfigFileRegistry.ContentMappers();
        configs = new Dirty.SyncMap<PathKey, ConfigFileEntry>(oldConfigFileRegistry.configs);
        configFileNames = new Dirty.Map<PathKey, ConfigFileNames>(oldConfigFileRegistry.configFileNames);
    }

    private PathKey KeyOf(RootedFilePath fileName) => caseSensitivity.PathKey(fileName.AsPath());

    /// <summary>
    /// Finalize creates a new configFileRegistry based on the changes made in the builder.
    /// If no changes were made, it returns the original base registry.
    /// </summary>
    internal ConfigFileRegistry Finalize()
    {
        (Dictionary<PathKey, ConfigFileEntry>? newConfigs, bool changedConfigs) = configs.Finalize();
        (Dictionary<PathKey, ConfigFileNames>? newNames, bool changedNames) = configFileNames.Finalize();
        if (!changedConfigs && !changedNames && !customConfigFileNameChanged) return @base;
        return new ConfigFileRegistry(newConfigs ?? [], newNames ?? [], customConfigFileName, changedConfigs ? ContentMappers() : @base.ContentMappers());
    }

    internal ConfiguredContentMappers ContentMappers()
    {
        lock (contentMappersMu)
        {
            if (allConfiguredContentMappers is null)
            {
                var commandLines = new List<ParsedCommandLine>();
                configs.Range(entry =>
                {
                    if (entry.Value()?.commandLine is { } commandLine) commandLines.Add(commandLine);
                    return true;
                });
                allConfiguredContentMappers = ConfiguredContentMappers.Collect(commandLines);
            }
            return allConfiguredContentMappers;
        }
    }

    private void InvalidateContentMappers()
    {
        lock (contentMappersMu) allConfiguredContentMappers = null;
    }

    internal ParsedCommandLine? FindOrAcquireConfigForFile(RootedFilePath configFileName, PathKey configFilePath, PathKey filePath, ProjectLoadKind loadKind, LogTree? logger) =>
        loadKind switch
        {
            ProjectLoadKind.Find => configs.Load(configFilePath) is ({ } entry, true) ? entry.Value()!.commandLine : null,
            ProjectLoadKind.Create => AcquireConfigForFile(configFileName, configFilePath, filePath, logger),
            _ => throw new InvalidOperationException("unknown project load kind: " + loadKind),
        };

    /// <summary>
    /// reloadIfNeeded updates the command line of the config file entry based on its
    /// pending reload state. This function should only be called from within the
    /// Change() method of a dirty map entry.
    /// </summary>
    private bool ReloadIfNeeded(ConfigFileEntry entry, RootedFilePath fileName, PathKey path, LogTree? logger)
    {
        ParsedCommandLine? oldCommandLine = entry.commandLine;
        switch (entry.pendingReload)
        {
            case PendingReload.FileNames:
                logger?.Log("Reloading file names for config: " + fileName.AsString());
                entry.commandLine = entry.commandLine!.ReloadFileNamesOfParsedCommandLine(fs);
                break;
            case PendingReload.Full:
                logger?.Log("Loading config file: " + fileName.AsString());
                (entry.commandLine, _) = TsOptionsUtil.GetParsedCommandLineOfConfigFilePath(fileName, path, null /*existingOptions*/, null /*optionsRaw*/, this, this);
                UpdateExtendingConfigs(path, entry.commandLine, oldCommandLine);
                UpdateRootFilesWatch(fileName, entry);
                logger?.Log("Finished loading config file");
                break;
            default:
                return false;
        }
        entry.pendingReload = PendingReload.None;
        return oldCommandLine != entry.commandLine;
    }

    private void UpdateExtendingConfigs(PathKey extendingConfigPath, ParsedCommandLine? newCommandLine, ParsedCommandLine? oldCommandLine)
    {
        var newExtendedConfigPaths = new HashSet<PathKey>();
        foreach (RootedFilePath extendedConfig in newCommandLine?.ExtendedSourceFiles() ?? [])
        {
            PathKey extendedConfigPath = KeyOf(extendedConfig);
            newExtendedConfigPaths.Add(extendedConfigPath);
            (ConfigEntry? entry, bool loaded) = configs.LoadOrStore(extendedConfigPath, ConfigFileEntry.Extended(extendedConfig, extendingConfigPath));
            if (loaded)
            {
                entry!.ChangeIf(
                    config => config.retainingConfigs is null || !config.retainingConfigs.Contains(extendingConfigPath),
                    config => (config.retainingConfigs ??= []).Add(extendingConfigPath));
            }
        }
        foreach (RootedFilePath extendedConfig in oldCommandLine?.ExtendedSourceFiles() ?? [])
        {
            PathKey extendedConfigPath = KeyOf(extendedConfig);
            if (newExtendedConfigPaths.Contains(extendedConfigPath) || configs.Load(extendedConfigPath) is not ({ } entry, true)) continue;
            entry.ChangeIf(
                config => config.retainingConfigs is not null && config.retainingConfigs.Contains(extendingConfigPath),
                config => config.retainingConfigs!.Remove(extendingConfigPath));
        }
    }

    private void UpdateRootFilesWatch(RootedFilePath fileName, ConfigFileEntry entry)
    {
        if (entry.rootFilesWatch is null) return;

        HashSet<RootedDirectoryPath>? ignored = null;
        var globs = new List<string>();
        var externalDirectories = new List<RootedDirectoryPath>();
        bool includeWorkspace = false;
        bool includeTsconfigDir = false;
        ParsedCommandLine? commandLine = entry.commandLine;

        RootedDirectoryPath workspaceDirectory = sessionOptions.CurrentDirectory;
        RootedDirectoryPath tsconfigDirectory = fileName.Directory();
        foreach (RootedDirectoryPath dir in ParsedCommandLine.WildcardDirectoriesOf(commandLine)?.Keys ?? (ICollection<RootedDirectoryPath>)[])
        {
            if (caseSensitivity.ContainsPath(workspaceDirectory, dir.AsPath())) includeWorkspace = true;
            else if (caseSensitivity.ContainsPath(tsconfigDirectory, dir.AsPath())) includeTsconfigDir = true;
            else externalDirectories.Add(dir);
        }
        foreach (RootedFilePath literalFileName in commandLine?.LiteralFileNames() ?? [])
        {
            if (caseSensitivity.ContainsFilePath(workspaceDirectory, literalFileName)) includeWorkspace = true;
            else if (caseSensitivity.ContainsFilePath(tsconfigDirectory, literalFileName)) includeTsconfigDir = true;
            else externalDirectories.Add(literalFileName.Directory());
        }

        if (includeWorkspace) globs.Add(WatchUtil.GetRecursiveGlobPattern(workspaceDirectory));
        if (includeTsconfigDir) globs.Add(WatchUtil.GetRecursiveGlobPattern(tsconfigDirectory));
        foreach (RootedFilePath extendedSourceFile in commandLine?.ExtendedSourceFiles() ?? [])
        {
            if (includeWorkspace && caseSensitivity.ContainsFilePath(workspaceDirectory, extendedSourceFile)) continue;
            globs.Add(extendedSourceFile.AsString());
        }
        if (externalDirectories.Count > 0)
        {
            (List<RootedDirectoryPath>? commonParents, ignored) = WatchUtil.CommonParents(externalDirectories, caseSensitivity);
            foreach (RootedDirectoryPath parent in commonParents ?? []) globs.Add(WatchUtil.GetRecursiveGlobPattern(parent));
        }

        globs.Sort(StringUtil.CompareCodePoints);
        entry.rootFilesWatch = entry.rootFilesWatch.Clone(new PatternsAndIgnored { patternsInsideWorkspace = globs, ignored = ignored });
    }

    /// <summary>
    /// acquireConfigForProject loads a config file entry from the cache, or parses it if not already
    /// cached, then adds the project (if provided) to `retainingProjects` to keep it alive
    /// in the cache. Each `acquireConfigForProject` call that passes a `project` should be accompanied
    /// by an eventual `releaseConfigForProject` call with the same project.
    /// </summary>
    internal ParsedCommandLine? AcquireConfigForProject(RootedFilePath fileName, PathKey path, ID project, LogTree? logger)
    {
        ConfigEntry entry = LoadOrStore(fileName, path);
        bool needsRetainProject = false;
        bool contentMappersChanged = false;
        entry.ChangeIf(
            config =>
            {
                needsRetainProject = config.retainingProjects is null || !config.retainingProjects.Contains(project);
                return needsRetainProject || config.pendingReload != PendingReload.None;
            },
            config =>
            {
                if (needsRetainProject) (config.retainingProjects ??= []).Add(project);
                contentMappersChanged = ReloadIfNeeded(config, fileName, path, logger);
            });
        if (contentMappersChanged) InvalidateContentMappers();
        return entry.Value()!.commandLine;
    }

    private ConfigEntry LoadOrStore(RootedFilePath fileName, PathKey path)
    {
        // PERF: Go makes the new entry first.
        (ConfigEntry? entry, bool ok) = configs.Load(path);
        if (!ok) (entry, _) = configs.LoadOrStore(path, new ConfigFileEntry(hasRelativePatternCapability, fileName));
        return entry!;
    }

    /// <summary>
    /// acquireConfigForFile loads a config file entry from the cache, or parses it if not already
    /// cached, then adds the open file to `retainingOpenFiles` to keep it alive in the cache.
    /// Each `acquireConfigForFile` call that passes an `openFilePath`
    /// should be accompanied by an eventual `releaseConfigForOpenFile` call with the same open file.
    /// </summary>
    private ParsedCommandLine? AcquireConfigForFile(RootedFilePath configFileName, PathKey configFilePath, PathKey filePath, LogTree? logger)
    {
        ConfigEntry entry = LoadOrStore(configFileName, configFilePath);
        bool needsRetainOpenFile = false;
        bool contentMappersChanged = false;
        entry.ChangeIf(
            config =>
            {
                needsRetainOpenFile = isOpenFile(filePath) && (config.retainingOpenFiles is null || !config.retainingOpenFiles.Contains(filePath));
                return needsRetainOpenFile || config.pendingReload != PendingReload.None;
            },
            config =>
            {
                if (needsRetainOpenFile) (config.retainingOpenFiles ??= []).Add(filePath);
                contentMappersChanged = ReloadIfNeeded(config, configFileName, configFilePath, logger);
            });
        if (contentMappersChanged) InvalidateContentMappers();
        return entry.Value()!.commandLine;
    }

    /// <summary>
    /// releaseConfigForProject removes the project from the config entry. Once no projects
    /// or files are associated with the config entry, it will be removed on the next call to `cleanup`.
    /// </summary>
    internal void ReleaseConfigForProject(PathKey configFilePath, ID projectID)
    {
        if (configs.Load(configFilePath) is not ({ } entry, true)) return;
        entry.ChangeIf(
            config => config.retainingProjects is not null && config.retainingProjects.Contains(projectID),
            config => config.retainingProjects!.Remove(projectID));
    }

    internal void RetainConfigForProject(PathKey configFilePath, ID projectID)
    {
        if (configs.Load(configFilePath) is not ({ } entry, true)) return;
        entry.ChangeIf(
            config => config.retainingProjects is null || !config.retainingProjects.Contains(projectID),
            config => (config.retainingProjects ??= []).Add(projectID));
    }

    /// <summary>
    /// didCloseFile removes the open file from the config entry. Once no projects
    /// or files are associated with the config entry, it will be removed on the next call to `cleanup`.
    /// </summary>
    internal void DidCloseFile(PathKey path)
    {
        if (path.IsDynamic()) return;
        configFileNames.TryDelete(path);
        configs.Range(entry =>
        {
            entry.ChangeIf(
                config => config.retainingOpenFiles is not null && config.retainingOpenFiles.Contains(path),
                config => config.retainingOpenFiles!.Remove(path));
            return true;
        });
    }

    internal bool DidChangeCustomConfigFileName()
    {
        if (!customConfigFileNameChanged) return false;
        configFileNames.Clear();
        return true;
    }

    private static void AddAll<T>(ref HashSet<T>? dst, HashSet<T>? src)
    {
        if (src is { Count: > 0 }) (dst ??= []).UnionWith(src);
    }

    private ChangeFileResult InvalidateCache(LogTree? logger)
    {
        HashSet<ID>? affectedProjects = null;
        HashSet<PathKey>? affectedFiles = null;

        logger?.Log("Too many files changed; marking all configs for reload");
        configFileNames.Range(entry =>
        {
            (affectedFiles ??= []).Add(entry.Key());
            return true;
        });
        configFileNames.Clear();

        configs.Range(e =>
        {
            e.Change(entry =>
            {
                AddAll(ref affectedProjects, entry.retainingProjects);
                if (entry.pendingReload == PendingReload.Full) return;
                (string text, bool ok) = fs.ReadFile(entry.fileName);
                entry.pendingReload = !ok || entry.commandLine is null || text != entry.commandLine.ConfigFile!.SourceFile.Text() ? PendingReload.Full : PendingReload.FileNames;
            });
            return true;
        });
        return new ChangeFileResult(affectedProjects, affectedFiles);
    }

    private bool IsConfigBaseName(string baseName) =>
        baseName is "tsconfig.json" or "jsconfig.json" || customConfigFileName != "" && baseName == customConfigFileName;

    internal ChangeFileResult DidChangeFiles(FileChangeSummary summary, LogTree? logger)
    {
        if (summary.InvalidateAll) return InvalidateCache(logger);
        HashSet<ID>? affectedProjects = null;
        HashSet<PathKey>? affectedFiles = null;
        bool shouldInvalidateCache = false;

        logger?.Log("Summarizing file changes");
        bool hasExcessiveChanges = summary.HasExcessiveWatchEvents() && summary.IncludesWatchChangeOutsideNodeModules;
        var createdFiles = new Dictionary<PathKey, RootedPath>();
        var deletedFiles = new Dictionary<PathKey, RootedPath>();
        var createdOrDeletedConfigFiles = new HashSet<PathKey>();
        var createdOrChangedOrDeletedFiles = new HashSet<PathKey>(summary.Changed.Len() + summary.Created.Len() + summary.Deleted.Len());
        Collect(summary.Changed, null);
        Collect(summary.Deleted, deletedFiles);
        Collect(summary.Created, createdFiles);

        // Handle closed files - this ranges over config entries and could be combined
        // with the file change handling, but a separate loop is simpler and a snapshot
        // change with both closing and watch changes seems rare.
        if (summary.Closed.Len() != 0)
        {
            foreach (DocumentUri uri in summary.Closed.Keys()!) DidCloseFile(KeyOf(uri.FileName()));
        }

        // Handle changes to stored config files and their content mapper package manifests.
        logger?.Log("Checking if any changed files are configuration files");
        foreach (PathKey path in createdOrChangedOrDeletedFiles)
        {
            if (configs.Load(path) is ({ } entry, true))
            {
                if (hasExcessiveChanges) return InvalidateCache(logger);
                AddAll(ref affectedProjects, HandleConfigChange(entry, logger));
                foreach (PathKey extendingConfigPath in entry.Value()!.retainingConfigs ?? [])
                {
                    if (configs.Load(extendingConfigPath) is ({ } extendingConfigEntry, true)) AddAll(ref affectedProjects, HandleConfigChange(extendingConfigEntry, logger));
                }
                // This was a config file, so assume it's not also a root file
                createdFiles.Remove(path);
            }
            else if (path.BaseName() == "package.json")
            {
                bool manifestChanged = false;
                configs.Range(entry =>
                {
                    if (IsContentMapperManifestPath(entry.Value()?.commandLine, path))
                    {
                        AddAll(ref affectedProjects, HandleConfigChange(entry, logger));
                        manifestChanged = true;
                    }
                    return true;
                });
                if (manifestChanged) InvalidateContentMappers();
            }
        }

        // Handle created/deleted files named "tsconfig.json" or "jsconfig.json"
        foreach (PathKey path in createdOrDeletedConfigFiles)
        {
            if (hasExcessiveChanges) return InvalidateCache(logger);
            PathKey directoryPath = path.Parent();
            configFileNames.Range(entry =>
            {
                if (directoryPath.ContainsPath(entry.Key()))
                {
                    (affectedFiles ??= []).Add(entry.Key());
                    entry.Delete();
                }
                return true;
            });
        }

        // Handle deletions of wildcard-included root files
        foreach ((PathKey path, RootedPath filePath) in deletedFiles)
        {
            configs.Range(entry =>
            {
                // If the file is included in FileNames() but not matched by literal "files", it must be
                // included via wildcard, which means a reload of filenames will remove it from the list.
                // (Files explicitly specified in "files" are always included in the ParsedCommandLine,
                // triggering a missing root file error during program construction.)
                entry.ChangeIf(
                    config => config.pendingReload == PendingReload.None && config.commandLine is not null && config.commandLine.FilePaths().Has(path)
                        && config.commandLine.GetMatchedFileSpec(TsPathUtil.RootedFilePathFromPath(filePath)) == "",
                    config => RootFilesChanged(entry, config));
                return !shouldInvalidateCache;
            });
            if (shouldInvalidateCache) return InvalidateCache(logger);
        }

        // Handle possible root file creation
        if (createdFiles.Count > 0)
        {
            configs.Range(entry =>
            {
                entry.ChangeIf(
                    config =>
                    {
                        if (config.commandLine is null || config.rootFilesWatch is null || config.pendingReload != PendingReload.None) return false;
                        logger?.Log($"Checking if any of {createdFiles.Count} created files match root files for config {entry.Key()}");
                        foreach ((PathKey path, RootedPath filePath) in createdFiles)
                        {
                            if (config.commandLine.PossiblyMatchesFileName(TsPathUtil.RootedFilePathFromPath(filePath))) return true;
                            if (config.commandLine.PossiblyMatchesDirectoryName(path) && fs.DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(filePath)))
                            {
                                // If we got a creation event for a directory, it's probably a symlink. We don't need to
                                // test realpath here; this is enough confidence to trigger a filename reload.
                                return true;
                            }
                        }
                        return false;
                    },
                    config => RootFilesChanged(entry, config));
                return !shouldInvalidateCache;
            });
            if (shouldInvalidateCache) return InvalidateCache(logger);
        }

        return new ChangeFileResult(affectedProjects, affectedFiles);

        void Collect(Set<DocumentUri>? uris, Dictionary<PathKey, RootedPath>? files)
        {
            if (uris.Len() == 0) return;
            foreach (DocumentUri uri in uris.Keys()!)
            {
                RootedPath filePath = uri.Path();
                if (TsPathUtil.ContainsIgnoredPath(filePath)) continue;
                PathKey path = caseSensitivity.PathKey(filePath);
                files?.Add(path, filePath);
                if (IsConfigBaseName(path.BaseName())) createdOrDeletedConfigFiles.Add(path);
                createdOrChangedOrDeletedFiles.Add(path);
            }
        }

        void RootFilesChanged(ConfigEntry entry, ConfigFileEntry config)
        {
            config.pendingReload = PendingReload.FileNames;
            AddAll(ref affectedProjects, config.retainingProjects);
            logger?.Log($"Root files for config {entry.Key()} changed");
            shouldInvalidateCache = hasExcessiveChanges;
        }
    }

    private static HashSet<ID>? HandleConfigChange(ConfigEntry entry, LogTree? logger)
    {
        bool changed = entry.ChangeIf(static config => config.pendingReload != PendingReload.Full, static config => config.pendingReload = PendingReload.Full);
        if (!changed) return null;
        logger?.Log($"Config file {entry.Key()} changed");
        return entry.Value()!.retainingProjects;
    }

    private static bool IsContentMapperManifestPath(ParsedCommandLine? commandLine, PathKey path)
    {
        foreach (Mapper mapper in commandLine?.ContentMappers() ?? [])
        {
            if (mapper.Package != "" && mapper.ContributionID == "" && !mapper.PackageDirectory.IsEmpty
                && commandLine!.CaseSensitivity().PathKey(mapper.PackageDirectory.ResolveFile("package.json").AsPath()) == path)
            {
                return true;
            }
        }
        return false;
    }

    private RootedFilePath ComputeConfigFileName(RootedFilePath fileName, bool skipSearchInDirectoryOfFile, LogTree? logger)
    {
        RootedDirectoryPath searchDirectory = fileName.Directory();
        // Prefer custom config file if provided; search ancestors with correct skip behavior.
        if (customConfigFileName != "")
        {
            bool skip = skipSearchInDirectoryOfFile;
            (RootedFilePath custom, _) = searchDirectory.ForEachAncestorDirectory<RootedFilePath>(directory =>
            {
                if (!skip)
                {
                    RootedFilePath customPath = directory.ResolveFile(customConfigFileName);
                    if (fs.FileExists(customPath)) return (customPath, true);
                }
                if (directory.BaseName() == "node_modules") return (default, true);
                skip = false;
                return (default, false);
            });
            if (!custom.IsEmpty)
            {
                logger?.Log($"computeConfigFileName:: File: {fileName}:: Result: {custom}");
                return custom;
            }
        }

        // When searching for ancestor of a config file, determine which config types to skip
        // in the starting directory. This matches TSServer's forEachConfigFileLocation behavior:
        // - For ancestor of tsconfig.json: skip tsconfig.json but still check jsconfig.json
        // - For ancestor of jsconfig.json: skip both tsconfig.json and jsconfig.json
        bool skipTsconfig = skipSearchInDirectoryOfFile;
        bool skipJsconfig = skipSearchInDirectoryOfFile && fileName.BaseName() != "tsconfig.json";
        (RootedFilePath result, _) = searchDirectory.ForEachAncestorDirectory<RootedFilePath>(directory =>
        {
            if (!skipTsconfig)
            {
                RootedFilePath tsconfigPath = directory.ResolveFile("tsconfig.json");
                if (fs.FileExists(tsconfigPath)) return (tsconfigPath, true);
            }
            if (!skipJsconfig)
            {
                RootedFilePath jsconfigPath = directory.ResolveFile("jsconfig.json");
                if (fs.FileExists(jsconfigPath)) return (jsconfigPath, true);
            }
            if (directory.BaseName() == "node_modules") return (default, true);
            skipTsconfig = false;
            skipJsconfig = false;
            return (default, false);
        });
        logger?.Log($"computeConfigFileName:: File: {fileName}:: Result: {result}");
        return result;
    }

    internal RootedFilePath GetConfigFileNameForFile(RootedFilePath fileName, PathKey path, LogTree? logger)
    {
        if (fileName.IsDynamic()) return default;
        if (configFileNames.Get(path) is ({ } entry, true)) return entry.Value()!.nearestConfigFileName;
        RootedFilePath configName = ComputeConfigFileName(fileName, false, logger);
        if (isOpenFile(path)) configFileNames.Add(path, new ConfigFileNames { nearestConfigFileName = configName });
        return configName;
    }

    internal void ForEachConfigFileNameFor(PathKey path, Action<RootedFilePath> cb)
    {
        if (path.IsDynamic() || configFileNames.Get(path) is not ({ } entry, true)) return;
        ConfigFileNames names = entry.Value()!;
        RootedFilePath configFileName = names.nearestConfigFileName;
        while (!configFileName.IsEmpty)
        {
            cb(configFileName);
            if (names.ancestors is null || !names.ancestors.TryGetValue(configFileName, out configFileName)) return;
        }
    }

    internal RootedFilePath GetAncestorConfigFileName(RootedFilePath fileName, PathKey path, RootedFilePath configFileName, LogTree? logger)
    {
        if (fileName.IsDynamic() || configFileNames.Get(path) is not ({ } entry, true)) return default;
        if (entry.Value()!.ancestors is { } ancestors && ancestors.TryGetValue(configFileName, out RootedFilePath ancestorConfigName)) return ancestorConfigName;

        // Look for config in parent folders of config file
        RootedFilePath result = ComputeConfigFileName(configFileName, true, logger);
        if (isOpenFile(path)) entry.Change(value => (value.ancestors ??= [])[configFileName] = result);
        return result;
    }

    public IFS FS() => fs;

    public bool IsContentMapperPackageAllowed(RootedDirectoryPath packageDirectory)
    {
        if (sessionOptions.InitialWorkspaceRoots is not { } roots) return true;
        foreach (RootedDirectoryPath root in roots)
        {
            if (IsInRoot(root)) return true;
        }
        return false;

        bool IsInRoot(RootedDirectoryPath root)
        {
            RootedPath path = packageDirectory.AsPath();
            if (TsPathUtil.CaseSensitive.ContainsPath(root, path)) return true;
            // If some ancestor of the package directory matches the root only when
            // ignoring case (e.g. /a/root for root /a/Root), the two may be different
            // directories on a case-sensitive file system. Allow the package only if
            // that ancestor and the root have the same realpath.
            //
            // We compare the ancestor rather than the package directory itself so
            // that a mapper symlinked from inside the workspace to outside it is
            // still allowed.
            //
            // Realpath doesn't correct casing on every platform (e.g. macOS), so
            // this can reject a differently-cased path to the same directory.
            RootedPath ancestor = path;
            while (true)
            {
                if (caseSensitivity.ComparePaths(ancestor, root.AsPath()) == 0) return fs.Realpath(root.AsPath()) == fs.Realpath(ancestor);
                RootedPath parent = ancestor.Directory().AsPath();
                if (parent == ancestor) return false;
                ancestor = parent;
            }
        }
    }

    /// <summary>GetExtendedConfig implements tsoptions.ExtendedConfigCache.</summary>
    public ExtendedConfigCacheEntry GetExtendedConfig(RootedFilePath fileName, PathKey path, PathKey[]? resolutionStack, IFS configFS) =>
        extendedConfigCache.LoadAndAcquire(path, snapshotID, new ExtendedConfigParseArgs
        {
            FileName = fileName,
            ContentHash = fs.GetFileByPath(fileName, path)?.Hash() ?? HashExtensions.HashText(""),
            FS = fs.source,
            ResolutionStack = resolutionStack,
            ConfigFS = configFS,
            Cache = this,
        }).Entry;

    internal void Cleanup()
    {
        bool changed = false;
        configs.Range(entry =>
        {
            entry.DeleteIf(value =>
            {
                bool shouldDelete = value.retainingProjects is not { Count: > 0 } && value.retainingOpenFiles is not { Count: > 0 } && value.retainingConfigs is not { Count: > 0 };
                changed |= shouldDelete;
                return shouldDelete;
            });
            return true;
        });
        if (changed) InvalidateContentMappers();
    }
}

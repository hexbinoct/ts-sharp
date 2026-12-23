// Ported from TypeScript v7.1.2: tsc/internal/project/projectcollectionbuilder.go (which project a file belongs to)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Projects.Logging;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using ProjectEntry = TsSharp.Projects.Dirty.SyncMapEntry<TsSharp.Projects.ConfiguredProjectID, TsSharp.Projects.Project>;
using ProjectValue = TsSharp.Projects.Dirty.Value<TsSharp.Projects.Project>;

namespace TsSharp.Projects;

internal readonly record struct SearchNodeKey(RootedFilePath ConfigFileName, ProjectLoadKind LoadKind);

internal readonly record struct SearchNode(RootedFilePath ConfigFileName, ProjectLoadKind LoadKind, LogTree? Logger);

internal sealed partial class ProjectCollectionBuilder
{
    /// <param name="Project">Null if none has the file.</param>
    /// <param name="Retain">The projects on the way to it. They stay loaded.</param>
    private readonly record struct SearchResult(ProjectEntry? Project, HashSet<PathKey> Retain);

    private ProjectValue? findDefaultProject(RootedFilePath fileName, PathKey path)
    {
        if (findDefaultConfiguredProject(fileName, path) is { } configuredProject) return configuredProject;
        if (fileDefaultProjects is not null && fileDefaultProjects.TryGetValue(path, out ID key) && key.IsInferred()) return inferredProject;
        if (inferredProject.Value() is { } inferred && inferred.ContainsFile(path))
        {
            (fileDefaultProjects ??= [])[path] = ID.InferredProject;
            return inferredProject;
        }
        return null;
    }

    private ProjectEntry? findDefaultConfiguredProject(RootedFilePath fileName, PathKey path)
    {
        if (fileDefaultProjects is not null && fileDefaultProjects.TryGetValue(path, out ID key) &&
            key.Configured() is (var configuredID, true) && configuredProjects.Load(configuredID) is ({ } known, true))
        {
            return known;
        }

        // Sort configured projects so we can use a deterministic "first" as a last resort.
        var entries = new List<ProjectEntry>();
        configuredProjects.Range(entry =>
        {
            entries.Add(entry);
            return true;
        });
        if (entries.Count == 0) return null;
        entries.Sort(static (a, b) => StringUtil.CompareCodePoints(a.Key().PathKey().AsString(), b.Key().PathKey().AsString()));
        var projects = new Project[entries.Count];
        for (int i = 0; i < projects.Length; i++) projects[i] = entries[i].Value()!;

        (int index, bool multipleCandidates) = ProjectCollection.FindDefaultConfiguredProjectFromProgramInclusion(path, projects);
        if (multipleCandidates && findOrCreateDefaultConfiguredProjectForFile(fileName, path, ProjectLoadKind.Find, null).Project is { } best) return best;
        return index < 0 ? null : entries[index];
    }

    private SearchResult ensureConfiguredProjectAndAncestorsForFile(RootedFilePath fileName, PathKey path, LogTree? logger)
    {
        SearchResult result = findOrCreateDefaultConfiguredProjectForFile(fileName, path, ProjectLoadKind.Create, logger);
        if (result.Project is not null && isOpenFile(path)) createAncestorTree(fileName, path, result, logger);
        return result;
    }

    private void createAncestorTree(RootedFilePath fileName, PathKey path, SearchResult openResult, LogTree? logger)
    {
        Project project = openResult.Project!.Value()!;
        while (true)
        {
            // Skip if project is not composite and we are only looking for solution
            if (project.CommandLine?.CompilerOptions() is { } options && (!options.Composite.IsTrue() || options.DisableSolutionSearching.IsTrue())) return;

            // Get config file name
            RootedFilePath ancestorConfigName = configFileRegistryBuilder.GetAncestorConfigFileName(fileName, path, project.ConfigFileName(), logger);
            if (ancestorConfigName.IsEmpty) return;

            // find or delay load the project
            PathKey ancestorPath = toPathKey(ancestorConfigName);
            ProjectEntry ancestor = findOrCreateProject(ancestorConfigName, ancestorPath, logger);
            openResult.Retain.Add(ancestorPath);

            // If this ancestor is new and was not updated because we are just creating it for future loading
            // eg when invoking find all references or rename that could span multiple projects
            // we would make the current project as its potential project reference
            if (ancestor.Value()!.CommandLine is null && (project.CommandLine is null || project.CommandLine.CompilerOptions()!.Composite.IsTrue()))
            {
                PathKey configFilePath = project.configFilePath;
                ancestor.Change(ancestorProject => ancestorProject.SetPotentialProjectReference(configFilePath));
            }
            project = ancestor.Value()!;
        }
    }

    internal static void RemoveRedundantFindRequests(BreadthFirstSearchLevel<SearchNodeKey, SearchNode> level, Func<SearchNode, bool> keepFind)
    {
        List<SearchNodeKey>? redundantKeys = null;
        level.Range((key, node) =>
        {
            // Built projects can match at their earlier Find position.
            if (key.LoadKind == ProjectLoadKind.Find && level.Has(key with { LoadKind = ProjectLoadKind.Create }) && !keepFind(node)) (redundantKeys ??= []).Add(key);
            return true;
        });
        if (redundantKeys is null) return;
        foreach (SearchNodeKey key in redundantKeys) level.Delete(key);
    }

    /// <summary>Keep earlier candidates in the parallel search so they can still win.</summary>
    internal static void PruneAfterCachedMatch(BreadthFirstSearchLevel<SearchNodeKey, SearchNode> level, Func<SearchNodeKey, bool> isCachedMatch)
    {
        bool foundMatch = false;
        List<SearchNodeKey>? trailingKeys = null;
        level.Range((key, _) =>
        {
            if (foundMatch) (trailingKeys ??= []).Add(key);
            else foundMatch = isCachedMatch(key);
            return true;
        });
        // Collect before deleting to avoid skipping entries. Tail deletion keeps pruning linear.
        for (int i = (trailingKeys?.Count ?? 0) - 1; i >= 0; i--) level.Delete(trailingKeys![i]);
    }

    private SearchResult findOrCreateDefaultConfiguredProjectWorker(
        RootedFilePath fileName,
        PathKey path,
        RootedFilePath configFileName,
        ProjectLoadKind loadKind,
        SyncSet<SearchNodeKey> visited,
        SearchResult? fallback,
        LogTree? logger)
    {
        var configs = new SyncMap<PathKey, ParsedCommandLine>();

        // A null LogTree suppresses logging during cached-match checks.
        bool configMayContainFile(ParsedCommandLine config, LogTree? logger)
        {
            if (config.FileNames().Length == 0)
            {
                // A solution config can still lead to a match through its references.
                logger?.Log("Project does not contain file (no root files)");
                return false;
            }
            // !!! what about declaration files in node_modules? wouldn't it be better to
            //     check project inclusion if the project is already loaded?
            if (config.CompilerOptions()!.Composite.IsTrue() && !config.FilePaths().Has(path))
            {
                logger?.Log("Project does not contain file (by composite config inclusion)");
                return false;
            }
            return true;
        }

        (bool included, bool direct) fileInclusion(Project project, LogTree? logger)
        {
            if (!project.ContainsFile(path))
            {
                logger?.Log("Project does not contain file");
                return (false, false);
            }
            bool direct = !project.IsSourceFromProjectReference(path);
            logger?.Log($"Project contains file {(direct ? "directly" : "as a source of a referenced project")}");
            return (true, direct);
        }

        (bool included, bool direct) visit(SearchNode node)
        {
            PathKey configFilePath = toPathKey(node.ConfigFileName);
            ParsedCommandLine? config = configFileRegistryBuilder.FindOrAcquireConfigForFile(
                node.ConfigFileName, configFilePath, path, node.LoadKind, node.Logger?.Fork("Acquiring config for open file"));
            if (config is null)
            {
                node.Logger?.Log("Config file for project does not already exist");
                return (false, false);
            }
            configs.Store(configFilePath, config);
            if (!configMayContainFile(config, node.Logger)) return (false, false);
            ProjectEntry? project = node.LoadKind == ProjectLoadKind.Find ? findProject(configFilePath) : findOrCreateProject(node.ConfigFileName, configFilePath, node.Logger);
            if (project is null)
            {
                node.Logger?.Log("Project does not already exist");
                return (false, false);
            }
            // Ensure project is up to date before checking for file inclusion
            if (node.LoadKind == ProjectLoadKind.Create) updateProgram(project, node.Logger);
            // DIVERGENCE: the update deletes a project whose config file is gone; Go would then crash here.
            return project.Value() is { } value ? fileInclusion(value, node.Logger) : (false, false);
        }

        // PreprocessLevel sets up the shared visits before the workers for each level start.
        var mixedVisits = new Dictionary<RootedFilePath, Lazy<(bool, bool)>>();

        var search = CoreUtil.BreadthFirstSearchParallelEx(
            new SearchNode(configFileName, loadKind, logger),
            node =>
            {
                if (!configs.TryLoad(toPathKey(node.ConfigFileName), out ParsedCommandLine? config) || config.ResolvedProjectReferencePaths() is not { Length: > 0 } references) return null;
                ProjectLoadKind referenceLoadKind = config.CompilerOptions()!.DisableReferencedProjectLoad.IsTrue() ? ProjectLoadKind.Find : node.LoadKind;
                LogTree? refLogger = node.Logger?.Fork($"Searching {references.Length} project references of {node.ConfigFileName}");
                return Array.ConvertAll(references, reference =>
                    new SearchNode(reference, referenceLoadKind, refLogger?.Fork("Searching project reference " + reference.AsString())));
            },
            node => mixedVisits.TryGetValue(node.ConfigFileName, out var shared) ? shared.Value : visit(node),
            new BreadthFirstSearchOptions<SearchNodeKey, SearchNode>
            {
                Visited = visited,
                PreprocessLevel = level =>
                {
                    mixedVisits.Clear();
                    RemoveRedundantFindRequests(level, node =>
                    {
                        if (findProject(toPathKey(node.ConfigFileName))?.Value()?.Program is null) return false;
                        if (!visited.Has(new SearchNodeKey(node.ConfigFileName, ProjectLoadKind.Create)))
                        {
                            // Share the refresh while preserving each job's position and reference load kind.
                            SearchNode create = node with { LoadKind = ProjectLoadKind.Create };
                            mixedVisits[node.ConfigFileName] = new Lazy<(bool, bool)>(() => visit(create));
                        }
                        return true;
                    });
                    PruneAfterCachedMatch(level, key =>
                    {
                        if (visited.Has(key)) return false;
                        PathKey configPath = toPathKey(key.ConfigFileName);
                        if (findProject(configPath)?.Value() is not { } project || project.IsDirty()) return false;
                        if (configFileRegistryBuilder.configs.Load(configPath) is not ({ } configEntry, true)) return false;
                        if (configEntry.Value() is not { pendingReload: PendingReload.None, commandLine: { } config } || project.CommandLine != config) return false;
                        return configMayContainFile(config, null) && fileInclusion(project, null).direct;
                    });
                },
            },
            static node => new SearchNodeKey(node.ConfigFileName, node.LoadKind));

        var retain = new HashSet<PathKey>();
        ProjectEntry? project = null;
        if (search.Path is { Count: > 0 } found)
        {
            project = findProject(toPathKey(found[0].ConfigFileName));
            // If we found a project, we retain each project along the BFS path.
            // We don't want to retain everything we visited since BFS can terminate
            // early, and we don't want to retain nondeterministically.
            foreach (SearchNode node in found) retain.Add(toPathKey(node.ConfigFileName));
        }

        // Found a project that directly contains the file.
        if (search.Stopped) return new SearchResult(project, retain);

        // If we found a project that contains the file, but it is a source from
        // a project reference, record it as a fallback.
        if (project is not null) fallback = new SearchResult(project, retain);

        // Look for tsconfig.json files higher up the directory tree and do the same. This handles
        // the common case where a higher-level "solution" tsconfig.json contains all projects in a
        // workspace.
        if (fallback is { } last && configs.TryLoad(toPathKey(configFileName), out ParsedCommandLine? first) && first.CompilerOptions()!.DisableSolutionSearching.IsTrue()) return last;
        RootedFilePath ancestorConfigName = configFileRegistryBuilder.GetAncestorConfigFileName(fileName, path, configFileName, logger);
        if (!ancestorConfigName.IsEmpty)
        {
            return findOrCreateDefaultConfiguredProjectWorker(
                fileName, path, ancestorConfigName, loadKind, visited, fallback, logger?.Fork("Searching ancestor config file at " + ancestorConfigName.AsString()));
        }
        if (fallback is { } result) return result;

        // If we didn't find anything, we can retain everything we visited,
        // since the whole graph must have been traversed (i.e., the set of
        // retained projects is guaranteed to be deterministic).
        visited.Range(node =>
        {
            retain.Add(toPathKey(node.ConfigFileName));
            return true;
        });
        return new SearchResult(null, retain);
    }

    private SearchResult findOrCreateDefaultConfiguredProjectForFile(RootedFilePath fileName, PathKey path, ProjectLoadKind loadKind, LogTree? logger)
    {
        if (fileDefaultProjects is not null && fileDefaultProjects.TryGetValue(path, out ID key))
        {
            // The file belongs to the inferred project, or to a configured one.
            return new SearchResult(key.Configured() is (var configuredID, true) ? configuredProjects.Load(configuredID).entry : null, []);
        }
        RootedFilePath configFileName = configFileRegistryBuilder.GetConfigFileNameForFile(fileName, path, logger);
        if (configFileName.IsEmpty) return new SearchResult(null, []);

        long startTime = Stopwatch.GetTimestamp();
        SearchResult result = findOrCreateDefaultConfiguredProjectWorker(
            fileName, path, configFileName, loadKind, new SyncSet<SearchNodeKey>(), null, logger?.Fork("Searching for default configured project for " + fileName.AsString()));
        if (result.Project is not null) (fileDefaultProjects ??= [])[path] = result.Project.Key().AsID();
        logger?.Log(result.Project is not null
            ? $"Found default configured project for {fileName}: {result.Project.Key()} (in {since(startTime)})"
            : $"No default configured project found for {fileName} (searched in {since(startTime)})");
        return result;
    }

    private ProjectEntry? findProject(PathKey configFilePath) => configuredProjects.Load(ConfiguredProjectID.FromPathKey(configFilePath)).entry;

    private ProjectEntry findOrCreateProject(RootedFilePath configFileName, PathKey configFilePath, LogTree? logger)
    {
        // (Go makes a project and drops it if there is one.)
        var id = ConfiguredProjectID.FromPathKey(configFilePath);
        return configuredProjects.Load(id).entry ?? configuredProjects.LoadOrStore(id, Project.NewConfiguredProject(configFileName, configFilePath, this, logger)).entry!;
    }
}

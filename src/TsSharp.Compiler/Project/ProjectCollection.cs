// Ported from TypeScript v7.1.2: tsc/internal/project/projectcollection.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Projects;

/// <summary>apiOpenedFile tracks a file kept open by API clients along with its ref count.</summary>
internal readonly record struct APIOpenedFile(RootedFilePath FileName, int RefCount);

/// <summary>
/// APIState tracks the projects and files that API clients have explicitly opened.
/// Opens and closes are ref-counted so multiple API clients don't clobber each
/// other, and it is carried across snapshots so API-opened resources stay loaded.
/// </summary>
internal sealed class APIState
{
    /// <summary>
    /// openProjects is the ref-counted set of projects to keep open for API
    /// clients, keyed by config file path. The value is the number of outstanding
    /// API opens.
    /// </summary>
    internal readonly Dictionary<PathKey, int> OpenProjects;

    /// <summary>
    /// openFiles is the ref-counted set of files to keep open for API clients,
    /// keyed by file path. Files with no configured project are loaded into the
    /// inferred project.
    /// </summary>
    internal readonly Dictionary<PathKey, APIOpenedFile> OpenFiles;

    internal APIState() => (OpenProjects, OpenFiles) = ([], []);

    private APIState(APIState other) => (OpenProjects, OpenFiles) = (new(other.OpenProjects), new(other.OpenFiles));

    internal APIState Clone() => new(this);

    internal bool Equals(APIState other) => MapUtil.Equal(OpenProjects, other.OpenProjects) && MapUtil.Equal(OpenFiles, other.OpenFiles);
}

internal static class MapUtil
{
    /// <summary>Go: <c>maps.Equal</c>. Null is empty.</summary>
    internal static bool Equal<K, V>(Dictionary<K, V>? a, Dictionary<K, V>? b) where K : notnull where V : IEquatable<V>
    {
        if (ReferenceEquals(a, b)) return true;
        if ((a?.Count ?? 0) != (b?.Count ?? 0)) return false;
        if (a is null || b is null) return true;
        foreach ((K key, V value) in a)
        {
            if (!b.TryGetValue(key, out V? other) || !value.Equals(other)) return false;
        }
        return true;
    }
}

/// <summary>The projects of one snapshot. Does not change, except that some answers are kept when first asked for.</summary>
public sealed class ProjectCollection
{
    private readonly CaseSensitivity caseSensitivity;
    internal readonly ConfigFileRegistry? configFileRegistry;

    /// <summary>
    /// fileDefaultProjects is a map of file paths to the ID of the default project
    /// for that file. This map
    /// contains quick lookups for only the associations discovered during the latest
    /// snapshot update.
    /// </summary>
    internal readonly Dictionary<PathKey, ID>? fileDefaultProjects;

    /// <summary>
    /// configuredProjects is the set of loaded projects associated with a tsconfig
    /// file, keyed by the config file path.
    /// </summary>
    internal readonly Dictionary<ConfiguredProjectID, Project>? configuredProjects;

    /// <summary>syntheticProjects contains synthetic projects created explicitly through the API.</summary>
    internal readonly Dictionary<SyntheticProjectID, Project>? syntheticProjects;

    /// <summary>
    /// openFiles is the set of open file paths associated with the snapshot that owns
    /// this project collection.
    /// </summary>
    internal readonly HashSet<PathKey> openFiles;

    /// <summary>
    /// inferredProject is a fallback project that is used when no configured
    /// project can be found for an open file.
    /// </summary>
    internal readonly Project? inferredProject;

    /// <summary>
    /// apiState tracks the projects and files that API clients have explicitly
    /// opened so they are kept loaded across snapshots.
    /// </summary>
    internal readonly APIState apiState;

    // All of these are made at most a few times by threads that race, with the same result.
    private Project[]? sortedConfiguredProjects;
    private HashSet<ConfiguredProjectID>? openConfiguredProjects;
    private Dictionary<Handle, Project>? projectsByHandle;

    internal ProjectCollection(
        CaseSensitivity caseSensitivity, ConfigFileRegistry? configFileRegistry, Dictionary<PathKey, ID>? fileDefaultProjects,
        Dictionary<ConfiguredProjectID, Project>? configuredProjects, Dictionary<SyntheticProjectID, Project>? syntheticProjects,
        HashSet<PathKey> openFiles, Project? inferredProject, APIState apiState)
    {
        this.caseSensitivity = caseSensitivity;
        this.configFileRegistry = configFileRegistry;
        this.fileDefaultProjects = fileDefaultProjects;
        this.configuredProjects = configuredProjects;
        this.syntheticProjects = syntheticProjects;
        this.openFiles = openFiles;
        this.inferredProject = inferredProject;
        this.apiState = apiState;
    }

    internal ProjectCollection(CaseSensitivity caseSensitivity, HashSet<PathKey> openFiles) : this(caseSensitivity, null, null, null, null, openFiles, null, new APIState())
    {
    }

    internal static HashSet<PathKey> OpenFilePaths(Dictionary<PathKey, Overlay> overlays) => [.. overlays.Keys];

    internal CaseSensitivity CaseSensitivity => caseSensitivity;

    public ConfigFileRegistry? ConfigFileRegistry() => configFileRegistry;

    public Project? ConfiguredProject(PathKey path) => configuredProjects?.GetValueOrDefault(ConfiguredProjectID.FromPathKey(path));

    public Project? GetProject(ID id)
    {
        if (id.IsInferred()) return inferredProject;
        if (id.Synthetic() is (var syntheticID, true)) return syntheticProjects?.GetValueOrDefault(syntheticID);
        if (id.Configured() is (var configuredID, true)) return configuredProjects?.GetValueOrDefault(configuredID);
        return null;
    }

    /// <summary>GetProjectByHandle resolves a project identity only within this snapshot's collection.</summary>
    public Project? GetProjectByHandle(Handle handle)
    {
        if (Volatile.Read(ref projectsByHandle) is not { } projects)
        {
            projects = [];
            foreach (Project project in Projects()) projects[project.Handle()] = project;
            Volatile.Write(ref projectsByHandle, projects);
        }
        return projects.GetValueOrDefault(handle);
    }

    /// <summary>ConfiguredProjects returns all configured projects in a stable order.</summary>
    public ReadOnlySpan<Project> ConfiguredProjects()
    {
        if (Volatile.Read(ref sortedConfiguredProjects) is not { } projects)
        {
            projects = sorted(configuredProjects?.Values);
            Volatile.Write(ref sortedConfiguredProjects, projects);
        }
        return projects;
    }

    private static Project[] sorted(ICollection<Project>? projects)
    {
        if (projects is not { Count: > 0 }) return [];
        Project[] result = [.. projects];
        Array.Sort(result, static (a, b) => StringUtil.CompareCodePoints(a.Id(), b.Id()));
        return result;
    }

    /// <summary>SyntheticProjects returns all synthetic projects in a stable order.</summary>
    public Project[] SyntheticProjects() => sorted(syntheticProjects?.Values);

    /// <summary>Projects returns all configured, synthetic, and inferred projects in a stable order.</summary>
    public Project[] Projects() => inferredProject is null
        ? [.. ConfiguredProjects(), .. SyntheticProjects()]
        : [.. ConfiguredProjects(), .. SyntheticProjects(), inferredProject];

    /// <summary>
    /// LanguageServiceProjects returns configured and inferred projects in stable order.
    /// Synthetic projects are accessed explicitly through the API and do not participate
    /// in cross-project language service operations.
    /// </summary>
    public Project[] LanguageServiceProjects() => inferredProject is null ? [.. ConfiguredProjects()] : [.. ConfiguredProjects(), inferredProject];

    public Project? InferredProject() => inferredProject;

    /// <summary>
    /// GetLanguageServiceProjectsContainingFile does not consider synthetic projects
    /// (ones created by API via createProgram)
    /// </summary>
    public Project[] GetLanguageServiceProjectsContainingFile(PathKey path) => Array.FindAll(LanguageServiceProjects(), project => project.ContainsFile(path));

    /// <summary>GetOpenConfiguredProjects returns configured projects containing at least one open file.</summary>
    public IReadOnlySet<ConfiguredProjectID> GetOpenConfiguredProjects()
    {
        if (Volatile.Read(ref openConfiguredProjects) is { } known) return known;
        var openProjects = new HashSet<ConfiguredProjectID>();
        foreach (PathKey path in openFiles)
        {
            if (fileDefaultProjects is not null && fileDefaultProjects.TryGetValue(path, out ID projectID) &&
                projectID.Configured() is (var configuredID, true) && configuredProjects?.ContainsKey(configuredID) == true)
            {
                openProjects.Add(configuredID);
                continue;
            }
            foreach (Project project in ConfiguredProjects())
            {
                if (project.ContainsFile(path)) openProjects.Add(project.ID().Configured().id);
            }
        }
        Volatile.Write(ref openConfiguredProjects, openProjects);
        return openProjects;
    }

    // !!! result could be cached
    public Project? GetDefaultProject(PathKey path)
    {
        if (fileDefaultProjects is not null && fileDefaultProjects.TryGetValue(path, out ID result))
        {
            return result.IsInferred() ? inferredProject : configuredProjects?.GetValueOrDefault(result.Configured().id);
        }

        ReadOnlySpan<Project> projects = ConfiguredProjects();
        (int index, bool multipleCandidates) = FindDefaultConfiguredProjectFromProgramInclusion(path, projects);
        if (index < 0) return inferredProject is not null && inferredProject.ContainsFile(path) ? inferredProject : null;

        // Multiple projects include the file directly.
        if (multipleCandidates && findDefaultConfiguredProject(path) is { } defaultProject) return defaultProject;
        return projects[index];
    }

    private Project? findDefaultConfiguredProject(PathKey path)
    {
        if (configFileRegistry is null) return null;
        RootedFilePath configFileName = configFileRegistry.GetConfigFileName(path);
        return configFileName.IsEmpty ? null : findDefaultConfiguredProjectWorker(path, configFileName, new SyncSet<Project>(), null);
    }

    private Project? findDefaultConfiguredProjectWorker(PathKey path, RootedFilePath configFileName, SyncSet<Project> visited, Project? fallback)
    {
        if (findConfiguredProject(configFileName) is not { } project) return null;

        // Look in the config's project and its references recursively.
        var search = CoreUtil.BreadthFirstSearchParallelEx(
            project,
            project =>
            {
                if (project.CommandLine?.ResolvedProjectReferencePaths() is not { Length: > 0 } references) return null;
                // A referenced project may not be loaded if `disableReferencedProjectLoad` is true.
                var loaded = new List<Project>(references.Length);
                foreach (RootedFilePath reference in references)
                {
                    if (findConfiguredProject(reference) is { } referenced) loaded.Add(referenced);
                }
                return [.. loaded];
            },
            project => project.ContainsFile(path) ? (true, !project.IsSourceFromProjectReference(path)) : (false, false),
            new BreadthFirstSearchOptions<Project, Project> { Visited = visited },
            static project => project);

        // If we found a project that directly contains the file, return it.
        if (search.Stopped) return search.Path![0];
        // If we found a project that contains the file, but it is a source from
        // a project reference, record it as a fallback.
        if (search.Path is { Count: > 0 }) fallback ??= search.Path[0];

        // Look for tsconfig.json files higher up the directory tree and do the same. This handles
        // the common case where a higher-level "solution" tsconfig.json contains all projects in a
        // workspace.
        if (configFileRegistry!.GetConfig(path) is { } config && config.CompilerOptions()!.DisableSolutionSearching.IsTrue()) return fallback;
        RootedFilePath ancestorConfigName = configFileRegistry.GetAncestorConfigFileName(path, configFileName);
        return ancestorConfigName.IsEmpty ? fallback : findDefaultConfiguredProjectWorker(path, ancestorConfigName, visited, fallback);
    }

    private Project? findConfiguredProject(RootedFilePath configFileName) =>
        configuredProjects?.GetValueOrDefault(ConfiguredProjectID.FromPathKey(caseSensitivity.PathKey(configFileName.AsPath())));

    /// <summary>
    /// finds the default configured project for a file
    /// based on the file's inclusion in existing projects. The projects should be sorted, as ties will
    /// be broken by order. They should have an up-to-date program.
    /// Along with the resulting project, a boolean is returned indicating whether there were multiple
    /// direct inclusions of the file in different projects, indicating that the caller may want to perform
    /// additional logic to determine the best project.
    /// </summary>
    /// <returns>The index of the project, or -1 if none contains the file.</returns>
    internal static (int result, bool multipleCandidates) FindDefaultConfiguredProjectFromProgramInclusion(PathKey path, ReadOnlySpan<Project> projects)
    {
        int firstConfiguredProject = -1;
        int firstNonSourceOfProjectReferenceRedirect = -1;
        for (int i = 0; i < projects.Length; i++)
        {
            Project p = projects[i];
            if (!p.ContainsFile(path)) continue;
            if (firstConfiguredProject < 0) firstConfiguredProject = i;
            if (!p.IsSourceFromProjectReference(path))
            {
                // Multiple projects include the file directly.
                if (firstNonSourceOfProjectReferenceRedirect >= 0) return (firstConfiguredProject, true);
                firstNonSourceOfProjectReferenceRedirect = i;
            }
        }
        // Multiple projects may include the file, but only one is a direct inclusion.
        // Or none are direct inclusions.
        return (firstNonSourceOfProjectReferenceRedirect >= 0 ? firstNonSourceOfProjectReferenceRedirect : firstConfiguredProject, false);
    }
}

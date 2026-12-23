// Ported from TypeScript v7.1.2: tsc/internal/project/projectcollectionbuilder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using ProjectEntry = TsSharp.Projects.Dirty.SyncMapEntry<TsSharp.Projects.ConfiguredProjectID, TsSharp.Projects.Project>;
using ProjectValue = TsSharp.Projects.Dirty.Value<TsSharp.Projects.Project>;

namespace TsSharp.Projects;

internal enum ProjectLoadKind
{
    /// <summary>Project is not created or updated, only looked up in cache</summary>
    Find,

    /// <summary>Project is created and then its graph is updated</summary>
    Create,
}

/// <summary>
/// Makes the projects of a new snapshot out of the old ones and what changed since. One thread drives it, but the search
/// for the project of a file, and the loading of project trees, work on several projects at a time: each has a lock that is
/// held while its program is made.
/// </summary>
internal sealed partial class ProjectCollectionBuilder
{
    internal readonly SessionOptions sessionOptions;
    internal readonly ProgramFiles programFiles;
    internal readonly Host? contentMapperHost;

    internal readonly Context ctx;
    internal readonly bool relativePatternSupport;
    internal readonly SnapshotFSBuilder fs;
    private readonly Dictionary<PathKey, Overlay> overlays;
    private readonly ProjectCollection @base;
    private readonly CompilerOptions? compilerOptionsForInferredProjects;
    private readonly Mapper[] inferredContentMappers;
    private readonly string[] inferredContentMapperExtensions;
    internal readonly ConfigFileRegistryBuilder configFileRegistryBuilder;

    /// <summary>optional; used for project loading notifications</summary>
    private readonly Client? client;

    private readonly ulong newSnapshotID;
    private bool programStructureChanged;
    private bool defaultProjectsInvalidated;
    private bool openFilesChanged;

    private Dictionary<PathKey, ID>? fileDefaultProjects;
    private readonly Dirty.SyncMap<ConfiguredProjectID, Project> configuredProjects;
    private readonly Dirty.SyncMap<SyntheticProjectID, Project> syntheticProjects;
    internal readonly Dirty.Box<Project> inferredProject;
    internal Project[] createdPrograms = [];

    private APIState apiState;

    /// <param name="snapshot">The old snapshot.</param>
    internal ProjectCollectionBuilder(
        Context ctx,
        ulong newSnapshotID,
        SnapshotFSBuilder fs,
        Dictionary<PathKey, Overlay> overlays,
        Snapshot snapshot,
        CompilerOptions? compilerOptionsForInferredProjects,
        Mapper[] inferredContentMappers,
        string[] inferredContentMapperExtensions,
        string customConfigFileName,
        SnapshotHost store,
        Client? client)
    {
        this.ctx = ctx;
        this.newSnapshotID = newSnapshotID;
        this.fs = fs;
        this.overlays = overlays;
        @base = snapshot.ProjectCollection;
        this.compilerOptionsForInferredProjects = compilerOptionsForInferredProjects;
        this.inferredContentMappers = inferredContentMappers;
        this.inferredContentMapperExtensions = inferredContentMapperExtensions;
        sessionOptions = store.options;
        programFiles = store.programFiles;
        contentMapperHost = store.contentMapperHost;
        this.client = client;
        relativePatternSupport = LsProtoUtil.GetClientCapabilities(ctx).Workspace.DidChangeWatchedFiles.RelativePatternSupport;
        configFileRegistryBuilder = new ConfigFileRegistryBuilder(
            relativePatternSupport, fs, overlays.ContainsKey, snapshot.ConfigFileRegistry, store.extendedConfigCache, newSnapshotID, sessionOptions, customConfigFileName);
        openFilesChanged = !@base.openFiles.SetEquals(overlays.Keys);
        configuredProjects = new(@base.configuredProjects);
        syntheticProjects = new(@base.syntheticProjects);
        inferredProject = new(@base.inferredProject);
        apiState = @base.apiState;
    }

    private bool isOpenFile(PathKey path) => overlays.ContainsKey(path);

    private PathKey toPathKey(RootedFilePath fileName) => @base.CaseSensitivity.PathKey(fileName.AsPath());

    internal (ProjectCollection, ConfigFileRegistry) Finalize()
    {
        (Dictionary<ConfiguredProjectID, Project>? configured, bool configuredProjectsChanged) = configuredProjects.Finalize();
        (Dictionary<SyntheticProjectID, Project>? synthetic, bool syntheticProjectsChanged) = syntheticProjects.Finalize();
        bool fileDefaultProjectsChanged = !MapUtil.Equal(fileDefaultProjects, @base.fileDefaultProjects);
        (Project? inferred, bool inferredProjectChanged) = inferredProject.Finalize();
        ConfigFileRegistry configFileRegistry = configFileRegistryBuilder.Finalize();
        bool apiStateChanged = !apiState.Equals(@base.apiState);

        if (!configuredProjectsChanged && !syntheticProjectsChanged && !openFilesChanged && !fileDefaultProjectsChanged && !inferredProjectChanged &&
            configFileRegistry == @base.configFileRegistry && !apiStateChanged)
        {
            return (@base, configFileRegistry);
        }
        return (new ProjectCollection(
            @base.CaseSensitivity,
            configFileRegistry,
            fileDefaultProjectsChanged ? fileDefaultProjects : @base.fileDefaultProjects,
            configuredProjectsChanged ? configured : @base.configuredProjects,
            syntheticProjectsChanged ? synthetic : @base.syntheticProjects,
            openFilesChanged ? ProjectCollection.OpenFilePaths(overlays) : @base.openFiles,
            inferred,
            apiStateChanged ? apiState : @base.apiState), configFileRegistry);
    }

    private void forEachProject(Func<ProjectValue, bool> fn)
    {
        bool keepGoing = true;
        configuredProjects.Range(entry => keepGoing = fn(entry));
        if (keepGoing) syntheticProjects.Range(entry => keepGoing = fn(entry));
        if (keepGoing && inferredProject.Value() is not null) fn(inferredProject);
    }

    // ---- the API -----------------------------------------------------------------------------------------------------

    internal Exception? HandleAPIRequest(APISnapshotRequest apiRequest, LogTree? logger)
    {
        APIState previousAPIState = apiState;
        apiState = apiState.Clone();
        Exception? err = handleAPIRequest(apiRequest, logger);
        if (err is not null) apiState = previousAPIState;
        return err;
    }

    private Exception? handleAPIRequest(APISnapshotRequest apiRequest, LogTree? logger)
    {
        var projectsToClose = new HashSet<PathKey>();
        foreach (PathKey projectPath in apiRequest.CloseProjects.Keys() ?? [])
        {
            int count = apiState.OpenProjects.GetValueOrDefault(projectPath);
            if (count > 1)
            {
                apiState.OpenProjects[projectPath] = count - 1;
            }
            else if (count == 1)
            {
                apiState.OpenProjects.Remove(projectPath);
                projectsToClose.Add(projectPath);
            }
        }

        foreach (RootedFilePath configFileName in apiRequest.OpenProjects.Keys() ?? [])
        {
            PathKey configPath = toPathKey(configFileName);
            // Go returns an error if there is no project now, but Create always makes one.
            findOrCreateProject(configFileName, configPath, logger);
            apiState.OpenProjects[configPath] = apiState.OpenProjects.GetValueOrDefault(configPath) + 1;
            // A project re-opened in the same request shouldn't be closed.
            projectsToClose.Remove(configPath);
        }

        foreach (PathKey path in apiRequest.CloseFiles.Keys() ?? [])
        {
            if (!apiState.OpenFiles.TryGetValue(path, out APIOpenedFile entry)) continue;
            if (entry.RefCount > 1) apiState.OpenFiles[path] = entry with { RefCount = entry.RefCount - 1 };
            else apiState.OpenFiles.Remove(path);
        }

        foreach ((PathKey path, RootedFilePath fileName) in apiRequest.OpenFiles ?? [])
        {
            apiState.OpenFiles[path] = new APIOpenedFile(fileName, apiState.OpenFiles.GetValueOrDefault(path).RefCount + 1);
        }

        // (The searches also note the default projects of the files, so they run even if there is nothing to close.)
        foreach ((PathKey path, Overlay overlay) in overlays)
        {
            if (findDefaultConfiguredProject(overlay.FileName(), path)?.Value() is { } project) projectsToClose.Remove(project.configFilePath);
        }
        // Projects that are still the default for API-opened files must be retained.
        foreach ((PathKey path, APIOpenedFile file) in apiState.OpenFiles)
        {
            if (findDefaultConfiguredProject(file.FileName, path)?.Value() is { } project) projectsToClose.Remove(project.configFilePath);
        }
        foreach (PathKey projectPath in projectsToClose)
        {
            if (findProject(projectPath) is { } entry) deleteProject(entry, logger);
        }

        // Place newly API-opened files like LSP's textDocument/didOpen, ensuring only
        // their target projects. Existing API-opened files are retained by cleanup below
        // without implicitly updating their programs.
        if (apiRequest.OpenFiles is not null)
        {
            var retain = new HashSet<PathKey>();
            bool ensureInferredProject = false;
            foreach ((PathKey path, RootedFilePath fileName) in apiRequest.OpenFiles)
            {
                if (isOpenFile(path))
                {
                    if (findDefaultConfiguredProject(fileName, path) is null && !isSupportedInInferredProject(fileName)) return noProjectFound(fileName);
                    continue;
                }
                SearchResult result = ensureConfiguredProjectAndAncestorsForFile(fileName, path, logger);
                retain.UnionWith(result.Retain);
                if (result.Project is null)
                {
                    if (!isSupportedInInferredProject(fileName)) return noProjectFound(fileName);
                    ensureInferredProject = true;
                }
            }
            CleanupConfiguredProjects(retain, logger);
            if (ensureInferredProject) updateInferredProgram(logger);
        }
        else if (apiRequest.CloseFiles is not null)
        {
            CleanupConfiguredProjects(null, logger);
        }

        var seenReconfiguredPrograms = new HashSet<SyntheticProjectID>();
        foreach (APIReconfigureProgramRequest request in apiRequest.ReconfigurePrograms ?? [])
        {
            if (!seenReconfiguredPrograms.Add(request.ProgramID)) return GoErrors.New($"synthetic program reconfigured more than once: {request.ProgramID}");
            if (apiRequest.RemovePrograms.Has(request.ProgramID)) return GoErrors.New($"synthetic program cannot be reconfigured and removed: {request.ProgramID}");
            if (!syntheticProjects.Load(request.ProgramID).ok) return GoErrors.New($"synthetic program not found for reconfiguration: {request.ProgramID}");
        }
        foreach (SyntheticProjectID programID in apiRequest.RemovePrograms.Keys() ?? [])
        {
            (var project, bool ok) = syntheticProjects.Load(programID);
            if (!ok) return GoErrors.New($"synthetic program not found for removal: {programID}");
            deleteProject(project!, logger);
        }

        var entries = new List<ProjectValue>();
        foreach (APICreateProgramRequest request in apiRequest.CreatePrograms ?? []) entries.Add(updateOrCreateSyntheticProject(nextSyntheticProjectID(), request, logger));
        int createdCount = entries.Count;
        foreach (APIReconfigureProgramRequest request in apiRequest.ReconfigurePrograms ?? []) entries.Add(updateOrCreateSyntheticProject(request.ProgramID, request, logger));
        IWorkGroup wg = CoreUtil.NewWorkGroup(0);
        foreach (ProjectValue entry in entries)
        {
            wg.Queue(() =>
            {
                if (entry.Value()!.dirty) updateProgram(entry, logger);
            });
        }
        wg.RunAndWait();
        createdPrograms = new Project[createdCount];
        for (int i = 0; i < createdCount; i++) createdPrograms[i] = entries[i].Value()!;

        foreach ((PathKey path, RootedFilePath fileName) in apiRequest.EnsureFiles ?? [])
        {
            didRequestFile(fileName, path, configuredProjectsOnly: false, logger);
            if (findDefaultProject(fileName, path) is null) return noProjectFound(fileName);
        }
        foreach (ID projectID in apiRequest.EnsurePrograms.Keys() ?? []) DidRequestProject(projectID, logger);
        if (apiRequest.EnsureAllPrograms)
        {
            forEachProject(entry =>
            {
                updateProgram(entry, logger);
                return true;
            });
        }
        Exception? moduleResolutionError = null;
        forEachProject(entry =>
        {
            moduleResolutionError = entry.Value()?.Program?.ModuleResolutionError();
            return moduleResolutionError is null;
        });
        return moduleResolutionError;

        static Exception noProjectFound(RootedFilePath fileName) => GoErrors.New($"no project found for opened file: {fileName}");
    }

    private SyntheticProjectID nextSyntheticProjectID()
    {
        for (int id = 1; ; id++)
        {
            var projectID = new SyntheticProjectID(id);
            if (!syntheticProjects.Load(projectID).ok) return projectID;
        }
    }

    // ---- changes -----------------------------------------------------------------------------------------------------

    internal void DidChangeFiles(FileChangeSummary summary, LogTree? logger)
    {
        openFilesChanged = openFilesChanged || !summary.Opened.IsEmpty() || summary.Closed.Len() > 0;

        List<PathKey> toPaths(Set<DocumentUri>? uris)
        {
            var paths = new List<PathKey>(uris.Len());
            foreach (DocumentUri uri in (IEnumerable<DocumentUri>?)uris.Keys() ?? []) paths.Add(uri.PathKey(@base.CaseSensitivity));
            return paths;
        }

        List<PathKey> changedFiles = toPaths(summary.Changed);
        List<PathKey> deletedFiles = toPaths(summary.Deleted);
        List<PathKey> createdFiles = toPaths(summary.Created);

        if (contentMapperHost is not null)
        {
            // Mapper processes read from disk, so overlay-only changes cannot affect their configuration.
            List<PathKey> allWatchChanges = toPaths(summary.DiskChanged);
            foreach (DocumentUri uri in (IEnumerable<DocumentUri>?)summary.Changed.Keys() ?? [])
            {
                PathKey path = uri.PathKey(@base.CaseSensitivity);
                if (!overlays.ContainsKey(path) && !summary.DiskChanged.Has(uri)) allWatchChanges.Add(path);
            }
            allWatchChanges.AddRange(deletedFiles);
            bool refreshAll = summary.InvalidateAll || allWatchChanges.Count > FileChangeSummary.excessiveChangeThreshold;
            allWatchChanges.AddRange(createdFiles);
            forEachProject(entry =>
            {
                refreshContentMapperProjectForChanges(entry, allWatchChanges, refreshAll, logger);
                return true;
            });
        }

        LogTree? configChangeLogger = logger?.Fork("Checking for changes affecting config files");
        ChangeFileResult configChangeResult = configFileRegistryBuilder.DidChangeFiles(summary, configChangeLogger);
        logChangeFileResult(configChangeResult, configChangeLogger);
        programStructureChanged = markProjectsAffectedByConfigChanges(configChangeResult, logger);

        forEachProject(entry =>
        {
            // Only consider change/delete; creates are handled by the config file registry
            if (summary.HasExcessiveNonCreateWatchEvents())
            {
                entry.Change(p =>
                {
                    markDirty(p);
                    logger?.Log($"Marking project as dirty due to excessive watch changes: {p.ID()}");
                });
                return true;
            }

            // Handle closed and changed files
            markFilesChanged(entry, changedFiles, FileChangeType.Changed, logger);
            if (summary.Closed.Len() > 0 && entry.Value() is { Kind: ProjectKind.Inferred } inferred)
            {
                Set<PathKey> rootFilePaths = inferred.CommandLine!.FilePaths();
                var newRootFiles = new List<RootedFilePath>(inferred.CommandLine.FileNames());
                foreach (DocumentUri uri in summary.Closed.Keys()!)
                {
                    RootedFilePath fileName = uri.FileName();
                    if (rootFilePaths.Has(toPathKey(fileName))) newRootFiles.Remove(fileName);
                }
                updateInferredProjectRoots(newRootFiles, logger);
            }

            // Handle deleted files
            if (deletedFiles.Count > 0) markFilesChanged(entry, deletedFiles, FileChangeType.Deleted, logger);

            // Handle created files
            if (createdFiles.Count > 0) markFilesChanged(entry, createdFiles, FileChangeType.Created, logger);
            return true;
        });

        // Handle opened file
        if (!summary.Opened.IsEmpty() || !summary.Reopened.IsEmpty())
        {
            RootedFilePath fileName = (summary.Opened.IsEmpty() ? summary.Reopened : summary.Opened).FileName();
            SearchResult openFileResult = ensureConfiguredProjectAndAncestorsForFile(fileName, toPathKey(fileName), logger);
            CleanupConfiguredProjects(openFileResult.Retain, logger);
        }
    }

    /// <summary>The program must be made from scratch.</summary>
    private static void markDirty(Project project)
    {
        project.dirty = true;
        project.dirtyFilePath = default;
    }

    private static void refreshContentMapperProjectForChanges(ProjectValue entry, List<PathKey> paths, bool refreshAll, LogTree? logger)
    {
        if (entry.Value() is not { Program: { } program, contentMapperWatchedFiles: { } watchedFiles }) return;
        if (!refreshAll && !paths.Exists(path => watchedFiles.Has(path))) return;
        program.ContentMapperProject()?.Refresh();
        entry.Change(project =>
        {
            markDirty(project);
            logger?.Log($"Marking project as dirty due to content mapper configuration changes: {project.ID()}");
        });
    }

    /// <summary>
    /// cleanupConfiguredProjects sweeps the loaded configured projects and unloads those
    /// that are no longer needed. Starting from the set of all configured projects, it
    /// retains any project that is the default project (along with its references and
    /// ancestor configs) of an open overlay file or an API-opened file, any project
    /// explicitly opened through the API, and any project in retain (e.g. the ancestor
    /// solution tree built for a freshly opened overlay file). Every other configured
    /// project is deleted, the inferred project roots are recomputed, and the config file
    /// registry is cleaned up. This is the shared mechanism that keeps the set of loaded
    /// projects minimal for LSP file opens, idle cleanup, and API file opens/closes.
    /// </summary>
    internal void CleanupConfiguredProjects(HashSet<PathKey>? retain, LogTree? logger)
    {
        var toRemoveProjects = new HashSet<PathKey>();
        configuredProjects.Range(entry => toRemoveProjects.Add(entry.Key().PathKey()) || true);

        void retainConfiguredProjectAndReferences(Project project)
        {
            // Retain project
            toRemoveProjects.Remove(project.ConfigFilePath());
            project.Program?.RangeResolvedProjectReference((referencePath, _, _, _) =>
            {
                toRemoveProjects.Remove(referencePath);
                return true;
            });
        }

        void retainDefaultConfiguredProject(PathKey openFilePath, Project project)
        {
            // Retain project and its references
            retainConfiguredProjectAndReferences(project);

            // Retain all the ancestor projects
            configFileRegistryBuilder.ForEachConfigFileNameFor(openFilePath, configFileName =>
            {
                if (findProject(toPathKey(configFileName))?.Value() is { } ancestor) retainConfiguredProjectAndReferences(ancestor);
            });
        }

        var inferredProjectFiles = new List<RootedFilePath>();
        void retainProjectOf(RootedFilePath fileName, PathKey path)
        {
            if (findDefaultConfiguredProject(fileName, path)?.Value() is { } project) retainDefaultConfiguredProject(path, project);
            else inferredProjectFiles.Add(fileName);
        }

        foreach ((PathKey path, Overlay overlay) in overlays) retainProjectOf(overlay.FileName(), path);

        // Treat API-opened files like open files: retain their configured project (so
        // an LSP-driven open doesn't close it), or keep them as inferred project roots.
        foreach ((PathKey path, APIOpenedFile file) in apiState.OpenFiles)
        {
            if (!isOpenFile(path)) retainProjectOf(file.FileName, path);
        }

        foreach (PathKey projectPath in toRemoveProjects)
        {
            if (retain?.Contains(projectPath) == true || apiState.OpenProjects.ContainsKey(projectPath)) continue;
            if (findProject(projectPath) is { } project) deleteProject(project, logger);
        }
        updateInferredProjectRoots(inferredProjectFiles, logger);
        configFileRegistryBuilder.Cleanup();
    }

    private static void logChangeFileResult(ChangeFileResult result, LogTree? logger)
    {
        if (logger is null) return;
        if (result.AffectedProjects is { Count: > 0 }) logger.Log($"Config file change affected projects: [{string.Join(' ', result.AffectedProjects)}]");
        if (result.AffectedFiles is { Count: > 0 }) logger.Log($"Config file change affected config file lookups for {result.AffectedFiles.Count} files");
    }

    /// <summary>
    /// The open files without a configured project, and the API-opened files that aren't open in an
    /// overlay and have no configured project, so they're kept as inferred project
    /// roots and persist across snapshots.
    /// </summary>
    private List<RootedFilePath> collectInferredProjectRoots()
    {
        var inferredProjectFiles = new List<RootedFilePath>();
        foreach ((PathKey path, Overlay overlay) in overlays)
        {
            if (findDefaultConfiguredProject(overlay.FileName(), path) is null) inferredProjectFiles.Add(overlay.FileName());
        }
        foreach ((PathKey path, APIOpenedFile file) in apiState.OpenFiles)
        {
            if (!isOpenFile(path) && findDefaultConfiguredProject(file.FileName, path) is null) inferredProjectFiles.Add(file.FileName);
        }
        return inferredProjectFiles;
    }

    private void cleanupInferredProject(LogTree? logger) => updateInferredProjectRoots(collectInferredProjectRoots(), logger);

    internal void DidChangeContentMapperContributions(LogTree? logger)
    {
        cleanupInferredProject(logger);
        updateInferredProgram(logger);
    }

    internal void DidChangeCompilerOptionsForInferredProjects(CompilerOptions options, LogTree? logger)
    {
        if (inferredProject.Value()?.CommandLine is not { } commandLine) return;
        updateInferredProject([.. commandLine.FileNames()], options, commandLine.ProjectReferences(), commandLine.Errors, commandLine.ContentMappers(), logger);
    }

    private void ensureInferredProjectIncludesClosedFile(RootedFilePath fileName, LogTree? logger)
    {
        // Collect existing inferred project roots (open files not in configured projects)
        // plus this closed file.
        updateInferredProjectRoots([.. collectInferredProjectRoots(), fileName], logger);
        updateInferredProgram(logger);
    }

    // ---- requests ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// DidRequestFile ensures projects are loaded for the given URI.
    /// If configuredProjectsOnly is true, only configured projects are loaded; no inferred project is created
    /// and it is not guaranteed that there will be any project containing the file in the resulting snapshot.
    /// </summary>
    internal void DidRequestFile(DocumentUri uri, bool configuredProjectsOnly, LogTree? logger)
    {
        RootedFilePath fileName = uri.FileName();
        didRequestFile(fileName, toPathKey(fileName), configuredProjectsOnly, logger);
    }

    private void didRequestFile(RootedFilePath fileName, PathKey path, bool configuredProjectsOnly, LogTree? logger)
    {
        long startTime = Stopwatch.GetTimestamp();
        if (defaultProjectsInvalidated)
        {
            ensureConfiguredProjectAndAncestorsForFile(fileName, path, logger);
            if (!isOpenFile(path)) return;
        }

        if (isOpenFile(path))
        {
            bool hasChanges = programStructureChanged;

            // See if we can find a default project without updating a bunch of stuff.
            if (findDefaultProject(fileName, path) is { } result)
            {
                hasChanges = updateProgram(result, logger) || hasChanges;
                if (result.Value() is { } project && project.ContainsFile(path))
                {
                    if (hasChanges)
                    {
                        cleanupInferredProject(logger);
                        updateInferredProgram(logger);
                    }
                    return;
                }
            }

            // Make sure all projects we know about are up to date...
            configuredProjects.Range(entry =>
            {
                hasChanges = updateProgram(entry, logger) || hasChanges;
                return true;
            });
            if (hasChanges)
            {
                // If the structure of other projects changed, we might need to move files
                // in/out of the inferred project.
                cleanupInferredProject(logger);
            }

            updateInferredProgram(logger);

            // At this point we should be able to find the default project for the file without
            // creating anything else. Initially, I verified that and panicked if nothing was found,
            // but that panic was getting triggered by fourslash infrastructure when it told us to
            // open a package.json file. This is something the VS Code client would never do, but
            // it seems possible that another client would. There's no point in panicking; we don't
            // really even have an error condition until it tries to ask us language questions about
            // a non-TS-handleable file.
        }
        else
        {
            SearchResult result = ensureConfiguredProjectAndAncestorsForFile(fileName, path, logger);
            if (result.Project is null && !configuredProjectsOnly)
            {
                // No configured project found for this closed file.
                // Add it to the inferred project so language service requests can be served.
                ensureInferredProjectIncludesClosedFile(fileName, logger);
            }
        }

        logger?.Log($"Completed file request for {fileName} in {since(startTime)}");
    }

    private static string since(long startTime) => LoggingUtil.FormatDuration(Stopwatch.GetElapsedTime(startTime));

    internal void DidRequestProject(ID projectID, LogTree? logger)
    {
        long startTime = Stopwatch.GetTimestamp();
        if (load(projectID) is { } project && project.Value() is not null) updateProgram(project, logger);
        logger?.Log($"Completed project update request for {projectID} in {since(startTime)}");
    }

    /// <summary>Null if there is no project with this name. The inferred project may have a null value.</summary>
    private ProjectValue? load(ID projectID)
    {
        if (projectID.IsInferred()) return inferredProject;
        if (projectID.Synthetic() is (var syntheticID, true)) return syntheticProjects.Load(syntheticID).entry;
        if (projectID.Configured() is (var configuredID, true)) return configuredProjects.Load(configuredID).entry;
        return null;
    }

    internal void DidRequestProjectTrees(ProjectTreeRequest projectTreeRequest, LogTree? logger)
    {
        long startTime = Stopwatch.GetTimestamp();

        var currentProjects = new List<ProjectEntry>();
        configuredProjects.Range(entry =>
        {
            currentProjects.Add(entry);
            return true;
        });

        var seenProjects = new SyncSet<ConfiguredProjectID>();
        IWorkGroup wg = CoreUtil.NewWorkGroup(0);
        foreach (ProjectEntry entry in currentProjects)
        {
            wg.Queue(() =>
            {
                // If this project has potential project reference for any of the project we are loading ancestor tree for
                // load this project first
                if (entry.Value() is { } project && (projectTreeRequest.IsAllProjects() || project.HasPotentialProjectReference(projectTreeRequest, @base.CaseSensitivity)))
                {
                    updateProgram(entry, logger);
                }
                ensureProjectTree(wg, entry, projectTreeRequest, seenProjects, logger);
            });
        }
        wg.RunAndWait();

        // Updated configured projects may have moved open files in or out of the inferred project.
        // Callers iterate over all language service projects, so the inferred one needs a program too.
        cleanupInferredProject(logger);
        updateInferredProgram(logger);

        logger?.Log($"Completed project tree request for [{string.Join(' ', projectTreeRequest.Projects())}] in {since(startTime)}");
    }

    private void ensureProjectTree(IWorkGroup wg, ProjectEntry entry, ProjectTreeRequest projectTreeRequest, SyncSet<ConfiguredProjectID> seenProjects, LogTree? logger)
    {
        if (!seenProjects.AddIfAbsent(entry.Key())) return;
        if (entry.Value()?.Program is not { } program) return;

        // If this project disables child load ignore it
        if (program.CommandLine().CompilerOptions()!.DisableReferencedProjectLoad.IsTrue()) return;

        foreach (ParsedCommandLine? childConfig in program.GetResolvedProjectReferences() ?? [])
        {
            if (childConfig is null) continue;
            wg.Queue(() =>
            {
                if (!projectTreeRequest.IsAllProjects() && program.RangeResolvedProjectReferenceInChildConfig(
                    childConfig, (referencePath, _, _, _) => !projectTreeRequest.IsProjectReferenced(referencePath)))
                {
                    return;
                }

                // Load this child project since this is referenced
                ProjectEntry childProjectEntry = findOrCreateProject(childConfig.ConfigName(), childConfig.ConfigFile!.SourceFile.PathKey(), logger);
                updateProgram(childProjectEntry, logger);

                // Ensure children for this project
                ensureProjectTree(wg, childProjectEntry, projectTreeRequest, seenProjects, logger);
            });
        }
    }

    internal void DidUpdateATAState(Dictionary<ID, ATAStateChange> ataChanges, LogTree? logger)
    {
        foreach ((ID projectID, ATAStateChange ataChange) in ataChanges)
        {
            if (ataChange.Logs is not null) logger?.Embed(ataChange.Logs);
            load(projectID)?.ChangeIf(
                // Consistency check: the ATA demands (project options, unresolved imports) of this project
                // has not changed since the time the ATA request was dispatched; the change can still be
                // applied to this project in its current state.
                p => p is not null && ataChange.TypingsInfo.Equals(p.ComputeTypingsInfo()),
                p =>
                {
                    // We checked before triggering this change (in Session.triggerATAForUpdatedProjects) that
                    // the set of typings files is actually different.
                    p.installedTypingsInfo = ataChange.TypingsInfo;
                    p.SetTypingsFiles(ataChange.TypingsFiles);
                    p.typingsWatch = p.typingsWatch?.Clone(WatchUtil.GetTypingsLocationsGlobs(
                        ataChange.TypingsFilesToWatch, sessionOptions.TypingsLocation, sessionOptions.CurrentDirectory, @base.CaseSensitivity));
                });
            logger?.Log($"Updated ATA state for project {projectID}");
        }
    }

    /// <summary>if customConfigFileName changes, invalidate default projects.</summary>
    internal void DidChangeCustomConfigFileName()
    {
        if (!configFileRegistryBuilder.DidChangeCustomConfigFileName()) return;
        fileDefaultProjects = null;
        defaultProjectsInvalidated = true;
        programStructureChanged = true;
    }

    internal void DidChangeUserPreferences(UserPreferences oldPreferences, UserPreferences newPreferences, LogTree? logger)
    {
        if (oldPreferences.Locale == newPreferences.Locale) return;
        forEachProject(entry =>
        {
            entry.Change(project =>
            {
                markDirty(project);
                logger?.Log($"Marking project as dirty due to locale change: {project.ID()}");
            });
            return true;
        });
    }

    private bool markProjectsAffectedByConfigChanges(ChangeFileResult configChangeResult, LogTree? logger)
    {
        foreach (ID projectID in configChangeResult.AffectedProjects ?? [])
        {
            if (load(projectID) is not { } project || project.Value() is null) throw new InvalidOperationException($"project {projectID} affected by config change not found");
            project.ChangeIf(
                static p => !p.dirty || !p.dirtyFilePath.IsEmpty,
                p =>
                {
                    markDirty(p);
                    logger?.Log($"Marking project {projectID} as dirty due to change affecting config");
                });
        }

        // Recompute default projects for open files that now have different config file presence.
        bool hasChanges = false;
        foreach (PathKey path in configChangeResult.AffectedFiles ?? [])
        {
            if (!overlays.TryGetValue(path, out Overlay? overlay)) continue;
            ensureConfiguredProjectAndAncestorsForFile(overlay.FileName(), path, logger);
            hasChanges = true;
        }
        return hasChanges;
    }
}

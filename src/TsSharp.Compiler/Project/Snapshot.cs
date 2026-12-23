// Ported from TypeScript v7.1.2: tsc/internal/project/snapshot.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;
using TsSharp.SourceMap;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using Logger = TsSharp.Projects.Logging.Logger;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Projects;

/// <summary>
/// The state of all projects at one moment: immutable, and used by any number of requests at a time.
/// <para>
/// What counts references is not the life of the objects, which the garbage collector sees to, but how long the caches
/// of the session keep parsed files and extended configs, and content mappers their processes. A snapshot whose count is zero
/// can still answer questions; but no other snapshot can be made from it.
/// </para>
/// </summary>
public sealed class Snapshot : LanguageServices.Host
{
    private readonly SnapshotHost host;
    private readonly ulong id;
    internal ulong parentId;
    private int refCount = 1;
    private readonly Converters converters;

    // Immutable state, cloned between snapshots
    internal readonly SnapshotFS fs;
    public required ProjectCollection ProjectCollection { get; init; }
    public required ConfigFileRegistry ConfigFileRegistry { get; init; }

    /// <summary>Null only in the first snapshot.</summary>
    public Registry? AutoImports { get; init; }
    internal WatchedFiles<Dictionary<PathKey, RootedDirectoryPath>> autoImportsWatch = null!;
    internal CompilerOptions? compilerOptionsForInferredProjects;
    internal Mapper[] inferredProjectContentMappers = [];
    internal string[] inferredProjectContentMapperExtensions = [];
    internal UserPreferences userPreferences = null!;
    private Tuple<string[], Set<PathKey>>? contentMapperState;

    internal LogTree? builderLogs;
    internal Exception? apiError;

    /// <summary>
    /// fileSystemOverride indicates that this snapshot was built from a filesystem
    /// supplied by an API update rather than the session host filesystem.
    /// </summary>
    internal bool fileSystemOverride;
    internal Project[] createdPrograms = [];

    internal Snapshot(SnapshotHost host, ulong id, SnapshotFS fs)
    {
        this.host = host;
        this.id = id;
        this.fs = fs;
        converters = new Converters(host.options.PositionEncoding, fileName => LSPLineMap(fileName)!);
    }

#if DEBUG
    /// <summary>Snapshots that nobody can reach any more, but that still hold on to parsed files, for tests.</summary>
    internal static int Leaked;

    ~Snapshot()
    {
        if (refCount > 0) Interlocked.Increment(ref Leaked);
    }
#endif

    /// <summary>The extensions that content mappers read, and the files that decide what they do.</summary>
    internal (string[] extensions, Set<PathKey> watchedFiles) contentMapperWatchState()
    {
        // (Threads that race get the same.)
        if (Volatile.Read(ref contentMapperState) is not { } state)
        {
            List<string> extensions = [.. ConfigFileRegistry.ContentMappers().extensions, .. inferredProjectContentMapperExtensions];
            WatchUtil.SortAndCompact(extensions, StringUtil.CompareCodePoints);
            var watchedFiles = new Set<PathKey>();
            foreach (Project project in ProjectCollection.Projects())
            {
                foreach (PathKey path in project.contentMapperWatchedFiles.Keys() ?? []) watchedFiles.Add(path);
            }
            Volatile.Write(ref contentMapperState, state = Tuple.Create<string[], Set<PathKey>>([.. extensions], watchedFiles));
        }
        return (state.Item1, state.Item2);
    }

    internal Dictionary<PathKey, Overlay> overlays() => fs.fs.Overlays();

    public Project[] CreatedPrograms() => createdPrograms;

    /// <summary>Go: <c>resourceRequestForDocument</c>, with AutoImports.</summary>
    internal ResourceRequest autoImportsRequest(DocumentUri uri)
    {
        PathKey path = uri.PathKey(CaseSensitivity());
        var projects = new List<ID>();
        foreach (Project project in ProjectCollection.SyntheticProjects())
        {
            if (project.ContainsFile(path) || project.host is not null && project.host.sourceFS.SeenFileOrMissingParentDirectory(path)) projects.Add(project.ID());
        }
        return new ResourceRequest { Documents = [uri], Projects = [.. projects], AutoImports = uri };
    }

    internal FileChangeSummary processFileChanges(
        SnapshotFSBuilder fs, FileChangeSummary fileChanges, LogTree? logger, ContentMapperContributions? contentMapperContributions,
        Dictionary<PathKey, Overlay> previousOverlays, Dictionary<PathKey, Overlay> overlays)
    {
        if (fs.fs is FileChangeExpander expander) fileChanges = expander.ExpandFileChanges(fileChanges);
        Dictionary<PathKey, FileHandle> previousOpenFiles = overlayFileHandles(previousOverlays);
        Dictionary<PathKey, FileHandle> openFiles = overlayFileHandles(overlays);
        if (fileChanges.HasExcessiveWatchEvents())
        {
            fileChanges = fs.ExpandCreatedCacheEntries(fileChanges);
            fileChanges = this.fs.ExpandRealpathAliases(fileChanges);
            long invalidateStart = Stopwatch.GetTimestamp();
            if (fileChanges.InvalidateAll)
            {
                fs.InvalidateCache();
                logger?.Log($"InvalidateAll: invalidated file cache in {since(invalidateStart)}");
            }
            else if (!fs.WatchChangesOverlapCache(fileChanges, previousOpenFiles, openFiles))
            {
                // All watch changes/deletes are files we haven't seen; should be irrelevant to us (probably an external tool's build or something)
                fileChanges.Changed = null;
                fileChanges.Deleted = null;
            }
            else if (fileChanges.IncludesWatchChangeOutsideNodeModules)
            {
                fs.InvalidateCache();
                logger?.Log($"Excessive watch changes detected, invalidated file cache in {since(invalidateStart)}");
            }
            else
            {
                fs.InvalidateNodeModulesCache();
                logger?.Log($"npm install detected, invalidated node_modules cache in {since(invalidateStart)}");
            }
        }
        else
        {
            (string[] contentMapperExtensions, Set<PathKey> contentMapperWatchedFiles) = contentMapperWatchState();
            if (contentMapperContributions is not null)
            {
                contentMapperExtensions = [.. ConfigFileRegistry.ContentMappers().extensions, .. contentMapperContributions.Extensions];
            }
            fileChanges = fs.ExpandAndFilterWatchEvents(fileChanges, contentMapperExtensions, contentMapperWatchedFiles, previousOpenFiles, openFiles);
            fileChanges = fs.ExpandCreatedCacheEntries(fileChanges);
            fileChanges = this.fs.ExpandRealpathAliases(fileChanges);
            fileChanges = fs.MarkDirtyFiles(fileChanges);
            fileChanges = fs.ConvertOpenAndCloseToChanges(fileChanges, previousOpenFiles, openFiles);
        }
        foreach (PathKey path in openFiles.Keys)
        {
            if (fs.cacheFiles.Load(path) is ({ } entry, true)) fs.DeleteCacheEntry(entry);
        }
        return fileChanges;
    }

    private static Dictionary<PathKey, FileHandle> overlayFileHandles(Dictionary<PathKey, Overlay> overlays)
    {
        var files = new Dictionary<PathKey, FileHandle>(overlays.Count);
        foreach ((PathKey path, Overlay overlay) in overlays) files.Add(path, overlay);
        return files;
    }

    private static string since(long startTime) => LoggingUtil.FormatDuration(Stopwatch.GetElapsedTime(startTime));

    public Project? GetDefaultProject(DocumentUri uri) => ProjectCollection.GetDefaultProject(uri.PathKey(CaseSensitivity()));

    /// <summary>
    /// GetLanguageServiceProjectsContainingFile does not consider synthetic projects
    /// (ones created by API via createProgram).
    /// </summary>
    // TODO!! sheetal may be change this to handle symlinks!!
    public Project[] GetLanguageServiceProjectsContainingFile(DocumentUri uri) => ProjectCollection.GetLanguageServiceProjectsContainingFile(uri.PathKey(CaseSensitivity()));

    public FileHandle? GetFile(RootedFilePath fileName) => fs.GetFile(fileName);

    public LSPLineMap? LSPLineMap(RootedFilePath fileName) => fs.GetFile(fileName)?.LSPLineMap();

    public ECMALineInfo? GetECMALineInfo(RootedFilePath fileName) => fs.GetFile(fileName)?.ECMALineInfo();

    public UserPreferences GetPreferences(string activeFile) => userPreferences;

    public WorkspaceFolder[] GetWorkspaceFolders() => host.options.InitialWorkspaceFolders;

    public UserPreferences UserPreferences() => userPreferences;

    public Converters Converters() => converters;

    public Registry? AutoImportRegistry() => AutoImports;

    public ulong ID() => id;

    public CaseSensitivity CaseSensitivity() => fs.fs.CaseSensitivity();

    internal bool isOpenFile(RootedFilePath fileName) => overlays().ContainsKey(CaseSensitivity().PathKey(fileName.AsPath()));

    internal bool hasOverlayWithin(PathKey path)
    {
        foreach (PathKey overlayPath in overlays().Keys)
        {
            if (path.ContainsPath(overlayPath)) return true;
        }
        return false;
    }

    /// <summary>FileSystem returns the filesystem backing this snapshot.</summary>
    public IFS FileSystem() => fs.fs;

    /// <summary>
    /// HasFileSystemOverride reports whether this snapshot uses an API-supplied
    /// filesystem instead of the session host filesystem.
    /// </summary>
    public bool HasFileSystemOverride() => fileSystemOverride;

    public (string contents, bool ok) ReadFile(RootedFilePath fileName) => GetFile(fileName) is { } handle ? (handle.Content(), true) : ("", false);

    public bool DirectoryExists(RootedDirectoryPath path) => fs.fs.DirectoryExists(path);

    public bool FileExists(RootedFilePath path) => fs.fs.FileExists(path);

    public string[] GetDirectories(RootedDirectoryPath path) => fs.fs.GetAccessibleEntries(path).Directories;

    public RootedFilePath[] ReadDirectory(RootedDirectoryPath path, string[]? extensions, string[]? excludes, string[]? includes, int depth) =>
        VfsMatchUtil.ReadDirectory<string>(fs.fs, path, extensions, excludes, includes, depth);

    /// <summary>The files as this snapshot has them.</summary>
    public IFS FS() => new SourceFS(false, fs);

    public RootedDirectoryPath GetCurrentDirectory() => host.GetCurrentDirectory();

    public string[] ContentMapperExtensions() => contentMapperWatchState().extensions;

    private LogTree? startLog(SnapshotChange change)
    {
        var logger = new LogTree($"Cloning snapshot {id}");
        ResourceRequest request = change.Request;
        string details = "";
        if (request.Documents.Length != 0) details += $" Documents: [{string.Join(' ', request.Documents)}]";
        if (request.ConfiguredProjectDocuments.Length != 0) details += $" ConfiguredProjectDocuments: [{string.Join(' ', request.ConfiguredProjectDocuments)}]";
        if (request.Projects.Length != 0) details += $" Projects: [{string.Join(' ', request.Projects)}]";
        if (request.ProjectTree is not null) details += $" ProjectTree: [{string.Join(' ', request.ProjectTree.Projects())}]";
        string? reason = change.Reason switch
        {
            UpdateReason.DidOpenFile => $"DidOpenFile - {change.FileChanges.Opened}",
            UpdateReason.DidCloseFile => $"DidCloseFile - [{string.Join(' ', change.FileChanges.Closed.Keys() ?? [])}]",
            UpdateReason.DidChangeCompilerOptionsForInferredProjects => "DidChangeCompilerOptionsForInferredProjects",
            UpdateReason.RequestedLanguageServicePendingChanges => "RequestedLanguageService (pending file changes) - " + details,
            UpdateReason.RequestedLanguageServiceProjectNotLoaded => "RequestedLanguageService (project not loaded) - " + details,
            UpdateReason.RequestedLanguageServiceForFileNotOpen => "RequestedLanguageService (file not open) - " + details,
            UpdateReason.RequestedLanguageServiceProjectDirty => "RequestedLanguageService (project dirty) - " + details,
            UpdateReason.RequestedLoadProjectTree => "RequestedLoadProjectTree - " + details,
            UpdateReason.IdleCleanDiskCache => "IdleCleanDiskCache",
            UpdateReason.DidChangeConfigFile => "DidChangeConfigFile - " + details,
            UpdateReason.DidChangeContentMapperContributions => "DidChangeContentMapperContributions - " + details,
            _ => null,
        };
        if (reason is not null) logger.Log("Reason: " + reason);
        return logger;
    }

    /// <summary>
    /// Makes the next snapshot. The caller has a reference to this one, and gets one to the new one.
    /// </summary>
    internal Snapshot Clone(Context ctx, SnapshotChange change, Dictionary<PathKey, Overlay> overlays, Logger? sessionLogger, Client? client)
    {
        if (apiError is not null) throw new InvalidOperationException($"cannot clone snapshot with API error: {apiError}");
        LogTree? logger = host.options.LoggingEnabled && sessionLogger is not null ? startLog(change) : null;
        try
        {
            return clone(ctx, change, overlays, logger, client);
        }
        catch when (logPartial(logger, sessionLogger))
        {
            throw;
        }

        // Print in-progress logs immediately if cloning fails
        static bool logPartial(LogTree? logger, Logger? sessionLogger)
        {
            if (logger is not null) sessionLogger!.Log(logger.String());
            return false;
        }
    }

    private Snapshot clone(Context ctx, SnapshotChange change, Dictionary<PathKey, Overlay> overlays, LogTree? logger, Client? client)
    {
        long start = Stopwatch.GetTimestamp();
        Mapper[] inferredContentMappers = change.ContentMapperContributions?.Mappers ?? inferredProjectContentMappers;
        string[] inferredContentMapperExtensions = change.ContentMapperContributions?.Extensions ?? inferredProjectContentMapperExtensions;

        // Total replacements and returning to the session host must not retain files
        // from the previous filesystem. Layers invalidate only their per-path changes,
        // including the first layer over a host-backed snapshot.
        FileChangeSummary fileChanges = change.FileChanges;
        if (change.ReplaceFileSystem || fileSystemOverride && !change.FileSystemOverride) fileChanges.InvalidateAll = true;

        LayeredFileSystem layeredFS = OverlayFS.Layer(change.FS ?? host.hostFS, overlays, host.options.PositionEncoding);
        overlays = layeredFS.Overlays();
        var fs = new SnapshotFSBuilder(layeredFS, this.fs.cacheFiles, this.fs.cacheDirectories, this.fs.nodeModulesRealpathAliases);
        fileChanges = processFileChanges(fs, fileChanges, logger, change.ContentMapperContributions, this.overlays(), overlays);

        CompilerOptions? compilerOptionsForInferredProjects = change.CompilerOptionsForInferredProjects ?? this.compilerOptionsForInferredProjects;
        ulong newSnapshotID = host.nextSnapshotID();
        var builder = new ProjectCollectionBuilder(
            ctx,
            newSnapshotID,
            fs,
            overlays,
            this,
            compilerOptionsForInferredProjects,
            inferredContentMappers,
            inferredContentMapperExtensions,
            change.NewConfig is not null ? change.NewConfig.CustomConfigFileName : ConfigFileRegistry.customConfigFileName,
            host,
            client);

        if (change.AtaChanges is { Count: > 0 }) builder.DidUpdateATAState(change.AtaChanges, logger?.Fork("DidUpdateATAState"));
        builder.DidChangeCustomConfigFileName();
        if (change.CompilerOptionsForInferredProjects is not null)
        {
            builder.DidChangeCompilerOptionsForInferredProjects(change.CompilerOptionsForInferredProjects, logger?.Fork("DidChangeCompilerOptionsForInferredProjects"));
        }
        if (change.ContentMapperContributions is not null) builder.DidChangeContentMapperContributions(logger?.Fork("DidChangeContentMapperContributions"));
        if (change.NewConfig is not null) builder.DidChangeUserPreferences(userPreferences, change.NewConfig, logger?.Fork("DidChangeUserPreferences"));
        if (!fileChanges.IsEmpty()) builder.DidChangeFiles(fileChanges, logger?.Fork("DidChangeFiles"));

        Exception? apiError = change.ApiRequest is not null ? builder.HandleAPIRequest(change.ApiRequest, logger?.Fork("HandleAPIRequest")) : null;
        if (change.Reason == UpdateReason.IdleCleanDiskCache) builder.CleanupConfiguredProjects(null, logger?.Fork("cleanupConfiguredProjects"));

        ResourceRequest request = change.Request;
        foreach (DocumentUri uri in request.Documents) builder.DidRequestFile(uri, configuredProjectsOnly: false, logger?.Fork("DidRequestFile"));
        foreach (DocumentUri uri in request.ConfiguredProjectDocuments) builder.DidRequestFile(uri, configuredProjectsOnly: true, logger?.Fork("DidRequestFile (optional)"));
        foreach (ID projectId in request.Projects) builder.DidRequestProject(projectId, logger?.Fork("DidRequestProject"));
        if (request.ProjectTree is not null) builder.DidRequestProjectTrees(request.ProjectTree, logger?.Fork("DidRequestProjectTrees"));

        (ProjectCollection projectCollection, ConfigFileRegistry configFileRegistry) = builder.Finalize();
        Project[] projects = projectCollection.Projects();

        var projectsWithNewProgramStructure = new Dictionary<ProjectID, bool>();
        foreach (Project project in projects)
        {
            if (project.ProgramLastUpdate == newSnapshotID && project.ProgramUpdateKind != ProgramUpdateKind.Cloned)
            {
                projectsWithNewProgramStructure[project.ID()] = project.ProgramUpdateKind == ProgramUpdateKind.NewFiles;
            }
        }

        // Clean cached files not touched by any open project on file open, close, delete,
        // or when explicitly requested (e.g. by an idle timer).
        // The set of seen files can change only if a program was constructed (not cloned) during this snapshot.
        // When cleanFileCache is explicitly set, always attempt cleaning.
        if (change.CleanFileCache || projectsWithNewProgramStructure.Count > 0 &&
            (!fileChanges.Opened.IsEmpty() || !fileChanges.Reopened.IsEmpty() || fileChanges.Closed.Len() > 0 || fileChanges.Deleted.Len() > 0))
        {
            long cleanFilesStart = Stopwatch.GetTimestamp();
            int removedFiles = 0;
            fs.cacheFiles.Range(entry =>
            {
                foreach (Project project in projects)
                {
                    if (project.host is not null && project.host.sourceFS.SeenFile(entry.Key())) return true;
                }
                entry.Delete();
                removedFiles++;
                return true;
            });
            logger?.Log($"Removed {removedFiles} cached file(s) in {since(cleanFilesStart)}");
        }

        var autoImportHost = new SnapshotAutoImportHost(projectCollection, host.parseCache, fs);
        var openFiles = new Dictionary<PathKey, RootedFilePath>(overlays.Count);
        foreach ((PathKey path, Overlay overlay) in overlays) openFiles.Add(path, overlay.FileName());
        (Registry autoImports, Exception? err) = (AutoImports ?? new Registry(host.caseSensitivity, userPreferences)).Clone(
            ctx,
            new RegistryChange
            {
                RequestedFile = request.AutoImports.IsEmpty() ? default : request.AutoImports.PathKey(CaseSensitivity()),
                RequestedFileName = request.AutoImports.IsEmpty() ? default : request.AutoImports.FileName(),
                OpenFiles = openFiles,
                Changed = fileChanges.Changed ?? new Set<DocumentUri>(),
                Created = fileChanges.Created ?? new Set<DocumentUri>(),
                Deleted = fileChanges.Deleted ?? new Set<DocumentUri>(),
                RebuiltPrograms = projectsWithNewProgramStructure,
                UserPreferences = change.NewConfig,
            },
            autoImportHost,
            host.options.CurrentDirectory,
            logger?.Fork("UpdateAutoImports"));

        SnapshotFS snapshotFS = fs.Finalize().fs;
        var newSnapshot = new Snapshot(host, newSnapshotID, snapshotFS)
        {
            parentId = id,
            ProjectCollection = projectCollection,
            ConfigFileRegistry = configFileRegistry,
            compilerOptionsForInferredProjects = compilerOptionsForInferredProjects,
            userPreferences = change.NewConfig ?? userPreferences,
            AutoImports = autoImports,
            autoImportsWatch = err is null ? autoImportsWatch.Clone(autoImports.NodeModulesDirectories()) : autoImportsWatch,
            inferredProjectContentMappers = inferredContentMappers,
            inferredProjectContentMapperExtensions = inferredContentMapperExtensions,
            builderLogs = logger,
            apiError = apiError,
            fileSystemOverride = change.FileSystemOverride,
            createdPrograms = builder.createdPrograms,
        };

        foreach (Project project in projects)
        {
            if (project.Program is null) continue;
            host.programCounter.Ref(project.Program);

            // If the program was updated during this clone, the project and its host are new
            // and still retain references to the builder. Freezing clears the builder reference
            // so it's GC'd and to ensure the project can't access any data not already in the
            // snapshot during use. This is pretty kludgy, but it's an artifact of Program design:
            // Program has a single host, which is expected to implement a full vfs.FS, among
            // other things. That host is *mostly* only used during program *construction*, but a
            // few methods may get exercised during program *use*. So, our compiler host is allowed
            // to access caches and perform mutating effects (like acquire referenced project
            // config files) during snapshot building, and then we call `freeze` to ensure those
            // mutations don't happen afterwards. In the future, we might improve things by
            // separating what it takes to build a program from what it takes to use a program,
            // and only pass the former into NewProgram instead of retaining it indefinitely.
            if (project.ProgramLastUpdate == newSnapshotID) project.host!.Freeze(snapshotFS, configFileRegistry);
        }
        newSnapshot.forEachExtendedConfig(path => host.extendedConfigCache.AddOwner(path, newSnapshotID));

        autoImportHost.Dispose();
        logger?.Log($"Finished cloning snapshot {id} into snapshot {newSnapshotID} in {since(start)}");
        return newSnapshot;
    }

    private void forEachExtendedConfig(Action<PathKey> action)
    {
        foreach (ConfigFileEntry config in ConfigFileRegistry.configs.Values)
        {
            foreach (RootedFilePath file in config.commandLine?.ExtendedSourceFiles() ?? []) action(host.caseSensitivity.PathKey(file.AsPath()));
        }
    }

    // ---- references --------------------------------------------------------------------------------------------------

    /// <summary>
    /// ref increments the snapshot's reference count, preventing it from being
    /// disposed until a corresponding Deref is called. The snapshot must still
    /// be alive (refCount > 0) when ref is called.
    /// </summary>
    internal void Ref()
    {
        if (Interlocked.Increment(ref refCount) <= 1) throw new InvalidOperationException($"snapshot {id}: ref on disposed snapshot, parentId={parentId}");
    }

    /// <summary>
    /// tryRef attempts to increment the snapshot's reference count. If the
    /// snapshot is already disposed (refCount == 0), it returns false without
    /// modifying the count. On success the caller must eventually call Deref.
    /// </summary>
    internal bool TryRef()
    {
        int count = Volatile.Read(ref refCount);
        while (count > 0)
        {
            int seen = Interlocked.CompareExchange(ref refCount, count + 1, count);
            if (seen == count) return true;
            count = seen;
        }
        return false;
    }

    /// <summary>For tests.</summary>
    internal int RefCount => Volatile.Read(ref refCount);

    /// <summary>
    /// Deref decrements the snapshot's reference count. When the count reaches
    /// zero, the snapshot is disposed and its store-owned resources are released.
    /// </summary>
    public void Deref()
    {
        int count = Interlocked.Decrement(ref refCount);
        if (count < 0) throw new InvalidOperationException($"snapshot {id}: ref count below zero, parentId={parentId}");
        if (count == 0) dispose();
    }

    private void dispose()
    {
        foreach (Project project in ProjectCollection.Projects())
        {
            if (project.Program is not { } program || !host.programCounter.Deref(program)) continue;
            program.ContentMapperProject()?.Close();

            // This program is no longer referenced by any snapshot.
            // Mark its checker pool as discarded so its idle-cleanup timer stops
            // keeping the pool alive, allowing the pool and any idle checkers it
            // still references to be reclaimed when the pool is garbage-collected.
            project.checkerPool?.Discard();
            foreach (Ast.SourceFile file in program.SourceFiles()) host.programFiles.Deref(file);
            foreach (Compiling.DuplicateSourceFile file in program.DuplicateSourceFiles() ?? []) host.programFiles.Deref(file);
        }
        forEachExtendedConfig(path => host.extendedConfigCache.Release(path, id));
#if DEBUG
        GC.SuppressFinalize(this);
#endif
    }
}

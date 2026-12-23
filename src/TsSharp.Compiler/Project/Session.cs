// Ported from TypeScript v7.1.2: tsc/internal/project/session.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Ata;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Logger = TsSharp.Projects.Logging.Logger;
using LoggingUtil = TsSharp.Projects.Logging.LoggingUtil;

namespace TsSharp.Projects;

/// <summary>
/// Session manages the state of an LSP session. It receives textDocument
/// events and requests for LanguageService objects from the LPS server
/// and processes them into immutable snapshots as the data source for
/// LanguageServices. When Session transitions from one snapshot to the
/// next, it diffs them and updates file watchers and Automatic Type
/// Acquisition (ATA) state accordingly.
/// <para>
/// All methods may be called from any thread. One at a time makes a new snapshot, under <see cref="snapshotUpdateMu"/>; all
/// others go on with the current one, which they get without a lock (Go has a second lock for that, <c>snapshotMu</c>).
/// Whoever makes another snapshot from one, or needs its files to stay in the caches, holds a reference:
/// <see cref="AcquireSnapshot"/>.
/// </para>
/// </summary>
public sealed partial class Session : SnapshotHost, IDisposable, NpmExecutor
{
    /// <summary>
    /// watchRequestTimeout is the maximum time to wait for the client to respond to
    /// a WatchFiles or UnwatchFiles request.
    /// </summary>
    internal static readonly TimeSpan watchRequestTimeout = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan idleCacheCleanDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan performanceTelemetryInterval = TimeSpan.FromMinutes(5);

    private readonly Logger logger;
    private readonly Context backgroundCtx;
    private readonly Action backgroundCancel;
    private readonly Client? client;
    private readonly TimeProvider time;
    private readonly long startTime;
    private readonly NpmExecutor? npmExecutor;
    internal readonly OverlayFS fs;

    /// <summary>contentMapperTimings is the cumulative host snapshot at the most recent session snapshot adoption.</summary>
    private Timings contentMapperTimings;

    /// <summary>
    /// registeredContentMapperSnapshotID is the ID of the newest snapshot whose registration has been
    /// applied. Registration runs from background tasks that may finish out of order, so
    /// contentMapperRegistrationMu serializes updates and the snapshot ID keeps a stale task from
    /// overwriting a newer snapshot's registration.
    /// </summary>
    private ContentMapperSelector[] registeredContentMapperSelectors = [];
    private ulong registeredContentMapperSnapshotID;
    private readonly Lock contentMapperRegistrationMu = new();

    /// <summary>current preferences</summary>
    private UserPreferences workspaceUserPreferences = LanguageServices.LsUtil.UserPreferences.Default;
    private bool pendingUserConfigChanges;
    private readonly Lock configureMu = new();
    private readonly Lock userConfigMu = new();

    private readonly TypingsInstaller? typingsInstaller;
    internal readonly BackgroundQueue backgroundQueue;

    /// <summary>
    /// snapshot is the current immutable state of all projects. Written under <see cref="snapshotUpdateMu"/>, read by
    /// anyone. The session has a reference to it. Null after Close.
    /// </summary>
    private Snapshot? snapshot;
    internal readonly Lock snapshotUpdateMu = new();

    /// <summary>
    /// pendingFileChanges are accumulated from textDocument/* events delivered
    /// by the LSP server through DidOpenFile(), DidChangeFile(), etc. They are
    /// applied to the next snapshot update.
    /// </summary>
    internal List<FileChange> pendingFileChanges = [];
    internal readonly Lock pendingFileChangesMu = new();

    /// <summary>
    /// pendingATAChanges are produced by Automatic Type Acquisition (ATA)
    /// installations and applied to the next snapshot update.
    /// </summary>
    private Dictionary<ID, ATAStateChange> pendingATAChanges = [];
    private readonly Lock pendingATAChangesMu = new();

    /// <summary>Snapshot updates are scheduled and debounced after file closes.</summary>
    private readonly DebouncedTask scheduledSnapshotUpdate;
    private UpdateReason scheduledSnapshotUpdateReason;

    /// <summary>Diagnostics refreshes are scheduled and debounced after file watch changes and ATA updates.</summary>
    private readonly DebouncedTask scheduledDiagnosticsRefresh;

    /// <summary>
    /// Unloads unused projects and cleans the file cache. The time starts again on any file event (open,
    /// close, change, save, watch); it fires after 30 seconds of inactivity.
    /// </summary>
    private readonly DebouncedTask scheduledIdleCacheClean;
    private readonly Action? releaseMemory;

    /// <summary>
    /// warmAutoImportCancel is the cancelation function for a running
    /// auto-import cache warming task. It is cancelled on file opens,
    /// closes, changes, watched-file changes, new auto-import warming
    /// requests, and when the session closes.
    /// </summary>
    private Action? warmAutoImportCancel;
    private readonly Lock warmAutoImportMu = new();

    private ITimer? performanceTelemetryTimer;

    /// <summary>seenProjects tracks projects that have already had telemetry sent.</summary>
    private readonly SyncSet<ID> seenProjects = new();

    /// <summary>
    /// watches tracks the current watch globs and how many individual WatchedFiles
    /// are using each glob.
    /// </summary>
    internal readonly WatchRegistry watches = new();

    /// <summary>
    /// globalDiagPublishPending is set to true when a global diagnostics publish
    /// task should be enqueued. It is reset when the task runs, coalescing multiple
    /// requests into a single background task.
    /// </summary>
    private bool globalDiagPublishPending;

    public Session(SessionInit init) : base(init)
    {
        (backgroundCtx, backgroundCancel) = Context.WithCancel(init.BackgroundCtx);
        logger = init.Logger ?? LoggingUtil.NewNopLogger();
        client = init.Client;
        npmExecutor = init.NpmExecutor;
        time = init.Time;
        releaseMemory = init.ReleaseMemory;
        startTime = time.GetTimestamp();
        fs = new OverlayFS(hostFS, [], options.PositionEncoding);
        backgroundQueue = new BackgroundQueue(ex => logger.Log("Background task failed: " + ex));
        snapshot = newRootSnapshot(0, LsProtoUtil.GetClientCapabilities(init.BackgroundCtx).Workspace.DidChangeWatchedFiles.RelativePatternSupport);
        if (!options.TypingsLocation.IsEmpty && npmExecutor is not null)
        {
            typingsInstaller = new TypingsInstaller(new TypingsInstallerOptions(options.TypingsLocation, 5), fs, this);
        }
        if (contentMapperHost is not null) contentMapperTimings = contentMapperHost.Timings();
        scheduledSnapshotUpdate = new DebouncedTask(backgroundQueue, time, runScheduledSnapshotUpdate);
        scheduledDiagnosticsRefresh = new DebouncedTask(backgroundQueue, time, runScheduledDiagnosticsRefresh);
        scheduledIdleCacheClean = new DebouncedTask(backgroundQueue, time, cleanIdleCache);
    }

    /// <summary>The files of the disk and of the editor, with changes that no snapshot has yet.</summary>
    public IFS FS() => fs;

    internal Logger Logger => logger;

    /// <summary>Gets copy of current configuration</summary>
    public UserPreferences Config()
    {
        lock (userConfigMu) return workspaceUserPreferences;
    }

    internal Context backgroundContext() => WithCurrentLocale(backgroundCtx);

    public Context WithCurrentLocale(Context ctx) => client is null ? ctx : LocaleUtil.WithLocale(ctx, client.GetLocale());

    private void log(string message)
    {
        if (options.LoggingEnabled) logger.Log(message);
    }

    // ---- what the editor tells ---------------------------------------------------------------------------------------

    public void Configure(UserPreferences config)
    {
        lock (configureMu)
        {
            UserPreferences oldConfig;
            lock (userConfigMu)
            {
                pendingUserConfigChanges = true;
                oldConfig = workspaceUserPreferences;
                workspaceUserPreferences = config;
            }
            if (client is null) return;
            if (config.Locale != "")
            {
                Locale oldLocale = client.GetLocale();
                client.SetLocale(config.Locale);
                Locale newLocale = client.GetLocale();
                if (oldLocale != newLocale) contentMapperHost?.SetLocale(newLocale);
            }

            // Tell the client to re-request certain commands depending on user preference changes.
            if (oldConfig.InlayHintsPreferences != config.InlayHintsPreferences && client.RefreshInlayHints(backgroundContext()) is { } inlayHintsError)
            {
                log($"Error refreshing inlay hints: {inlayHintsError.Message}");
            }
            if (oldConfig.CodeLensUserPreferences != config.CodeLensUserPreferences && client.RefreshCodeLens(backgroundContext()) is { } codeLensError)
            {
                log($"Error refreshing code lens: {codeLensError.Message}");
            }
            if (oldConfig.CustomConfigFileName != config.CustomConfigFileName ||
                oldConfig.ReportStyleChecksAsWarnings != config.ReportStyleChecksAsWarnings ||
                oldConfig.ValidateEnabled != config.ValidateEnabled)
            {
                ScheduleDiagnosticsRefresh();
            }
            if (oldConfig.IsATADisabled() && !config.IsATADisabled())
            {
                // ATA was re-enabled; schedule a diagnostics refresh so the next snapshot update
                // re-triggers ATA for existing projects with the new setting.
                ScheduleDiagnosticsRefresh();
            }
        }
    }

    private void addPendingFileChange(FileChange change)
    {
        lock (pendingFileChangesMu) pendingFileChanges.Add(change);
    }

    public void DidOpenFile(Context ctx, DocumentUri uri, int version, string content, LanguageKind languageKind)
    {
        cancelWarmAutoImportCache();
        scheduleIdleCacheClean();
        cancelScheduledSnapshotUpdate();
        lock (snapshotUpdateMu)
        {
            FileChangeSummary changes;
            Dictionary<PathKey, Overlay> overlays;
            lock (pendingFileChangesMu)
            {
                pendingFileChanges.Add(new FileChange { Kind = FileChangeKind.Open, URI = uri, Version = version, Content = content, LanguageKind = languageKind });
                (changes, overlays) = flushFileChangesLocked();
            }
            updateSnapshot(ctx, overlays, new SnapshotChange
            {
                Reason = UpdateReason.DidOpenFile,
                FileChanges = changes,
                Request = new ResourceRequest { Documents = [uri] },
            });
        }
    }

    /// <summary>
    /// SetContentMapperContributions atomically replaces extension-provided inferred-project mappers and
    /// discovers configured projects for matching open documents. Configured projects never consume these mappers.
    /// </summary>
    public void SetContentMapperContributions(Context ctx, ContentMapperContributions contributions, DocumentUri[]? documentURIs)
    {
        if (!options.RunExternalCode) return;
        cancelScheduledSnapshotUpdate();
        lock (snapshotUpdateMu)
        {
            FileChangeSummary changes;
            Dictionary<PathKey, Overlay> overlays;
            lock (pendingFileChangesMu) (changes, overlays) = flushFileChangesLocked();
            updateSnapshot(ctx, overlays, new SnapshotChange
            {
                Reason = UpdateReason.DidChangeContentMapperContributions,
                FileChanges = changes,
                ContentMapperContributions = contributions,
                Request = new ResourceRequest { ConfiguredProjectDocuments = documentURIs ?? [] },
            });
            updateContentMapperRegistrations(ctx, snapshot!);
        }
    }

    public void DidCloseFile(DocumentUri uri)
    {
        cancelWarmAutoImportCache();
        scheduleIdleCacheClean();
        addPendingFileChange(new FileChange { Kind = FileChangeKind.Close, URI = uri });
        ScheduleSnapshotUpdate(UpdateReason.DidCloseFile);
    }

    public void DidChangeFile(DocumentUri uri, int version, TextDocumentContentChangePartialOrWholeDocument[] changes)
    {
        cancelWarmAutoImportCache();
        scheduleIdleCacheClean();
        addPendingFileChange(new FileChange { Kind = FileChangeKind.Change, URI = uri, Version = version, Changes = changes });

        // Editing a content-mapped file changes the program like any source edit, but the client's
        // pull-diagnostics machinery won't re-request diagnostics for dependent files: the content-mapped file is not
        // in the diagnostic provider's document selector, so a change to it never triggers the client's
        // inter-file re-pull. Prompt a workspace refresh so dependents update. We skip the debounce here so the
        // edit doesn't feel sluggish (normal source edits are pulled per-keystroke client-side); the refresh is
        // still coalesced. Ordinary source files are handled entirely client-side, so we cancel any pending
        // refresh for them as before.
        if (isContentMapperFile(uri)) scheduleDiagnosticsRefresh(TimeSpan.Zero);
        else if (scheduledDiagnosticsRefresh.Cancel()) logger.Log("Canceled scheduled diagnostics refresh");
    }

    /// <summary>
    /// isContentMapperFile reports whether uri is a content-mapped file handled by a configured content mapper, based
    /// on the extensions currently registered with the client for text document synchronization.
    /// </summary>
    private bool isContentMapperFile(DocumentUri uri)
    {
        string[] extensions = Snapshot().ContentMapperExtensions();
        return extensions.Length > 0 && uri.FileName().ExtensionIsOneOf(extensions);
    }

    public void DidSaveFile(DocumentUri uri)
    {
        scheduleIdleCacheClean();
        addPendingFileChange(new FileChange { Kind = FileChangeKind.Save, URI = uri });
    }

    public void DidChangeWatchedFiles(FileEvent[] changes)
    {
        var fileChanges = new List<FileChange>(changes.Length);
        bool hasRelevantChange = false;
        bool hasConfigChange = false;
        Snapshot snapshot = Snapshot();
        (string[] contentMapperExtensions, Set<PathKey> contentMapperWatchedFiles) = snapshot.contentMapperWatchState();
        foreach (FileEvent change in changes)
        {
            FileChangeKind kind;
            if (change.Type == FileChangeType.Created) kind = FileChangeKind.WatchCreate;
            else if (change.Type == FileChangeType.Changed) kind = FileChangeKind.WatchChange;
            else if (change.Type == FileChangeType.Deleted) kind = FileChangeKind.WatchDelete;
            else continue; // Ignore unknown change types.
            fileChanges.Add(new FileChange { Kind = kind, URI = change.Uri });

            hasConfigChange = hasConfigChange || snapshot.ConfigFileRegistry.IsTracked(change.Uri.PathKey(caseSensitivity));
            hasRelevantChange = hasRelevantChange || isRelevant(change.Uri.Path(), kind);
        }
        lock (pendingFileChangesMu) pendingFileChanges.AddRange(fileChanges);

        // Schedule a debounced diagnostics refresh only for paths
        // that can affect the TypeScript program (relevant extensions or directories).
        if (hasRelevantChange) ScheduleDiagnosticsRefresh();

        // Config file diagnostics are pushed on snapshot updates rather than pulled,
        // so they must not depend on the client re-pulling diagnostics in response to
        // the refresh request above.
        if (hasConfigChange) ScheduleSnapshotUpdate(UpdateReason.DidChangeConfigFile);
        cancelWarmAutoImportCache();
        scheduleIdleCacheClean();

        bool isRelevant(RootedPath filePath, FileChangeKind kind)
        {
            PathKey path = caseSensitivity.PathKey(filePath).RemoveTrailingDirectorySeparator();
            if (contentMapperWatchedFiles.Has(path)) return true;
            if (contentMapperExtensions.Length > 0 && TsPathUtil.RootedFilePathFromPath(filePath).LongestExtension(contentMapperExtensions, caseSensitivity) != "") return true;
            string extension = path.Extension();
            if (extension != "") return SnapshotFSBuilder.IsRelevantExtension(extension);

            // Extensionless paths might be directories.
            // For creations/changes, we can check the file system.
            // For deletions, consult the current snapshot cache to avoid treating extensionless file deletions as relevant.
            if (kind != FileChangeKind.WatchDelete) return fs.DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(filePath));
            return snapshot.fs.cacheDirectories.ContainsKey(path) || snapshot.hasOverlayWithin(path) || SnapshotFSBuilder.IsNodeModulesPath(path);
        }
    }

    public void DidChangeCompilerOptionsForInferredProjects(Context ctx, CompilerOptions options)
    {
        lock (snapshotUpdateMu)
        {
            // (Pending changes are not flushed, so the overlays are those of the current snapshot.)
            updateSnapshot(ctx, fs.Overlays(), new SnapshotChange
            {
                Reason = UpdateReason.DidChangeCompilerOptionsForInferredProjects,
                CompilerOptionsForInferredProjects = options,
            });
        }
    }

    // ---- scheduled work ----------------------------------------------------------------------------------------------

    public void ScheduleDiagnosticsRefresh() => scheduleDiagnosticsRefresh(options.DebounceDelay);

    /// <summary>
    /// scheduleDiagnosticsRefresh schedules a coalesced workspace diagnostics refresh after delay. A delay of
    /// 0 refreshes as soon as the background queue runs the task; it is used for interactive edits (e.g. a
    /// content-mapped file) where the debounce would make dependent-file diagnostics feel sluggish.
    /// </summary>
    private void scheduleDiagnosticsRefresh(TimeSpan delay) =>
        logger.Log(scheduledDiagnosticsRefresh.Schedule(delay) ? "Delaying scheduled diagnostics refresh..." : "Scheduling new diagnostics refresh...");

    private void runScheduledDiagnosticsRefresh()
    {
        if (backgroundCtx.Err() is not null) return;
        log("Running scheduled diagnostics refresh");
        if (client?.RefreshDiagnostics(backgroundContext()) is { } err) log($"Error refreshing diagnostics: {err.Message}");
    }

    public void ScheduleSnapshotUpdate(UpdateReason reason)
    {
        scheduledSnapshotUpdateReason = reason;
        log(scheduledSnapshotUpdate.Schedule(options.DebounceDelay) ? "Delaying scheduled snapshot update..." : "Scheduling new snapshot update...");
    }

    private void runScheduledSnapshotUpdate()
    {
        if (backgroundCtx.Err() is not null) return;
        log("Running scheduled snapshot update");
        lock (snapshotUpdateMu)
        {
            if (snapshot is null) return;
            PendingChanges pending = flushChanges();
            if (pending.IsEmpty) return;
            updateSnapshot(backgroundContext(), pending.Overlays, new SnapshotChange
            {
                Reason = scheduledSnapshotUpdateReason,
                FileChanges = pending.FileChanges,
                AtaChanges = pending.AtaChanges,
                NewConfig = pending.NewConfig,
            });
        }
    }

    private void cancelScheduledSnapshotUpdate()
    {
        if (scheduledSnapshotUpdate.Cancel()) log("Canceled scheduled snapshot update");
    }

    private void cancelWarmAutoImportCache()
    {
        lock (warmAutoImportMu)
        {
            warmAutoImportCancel?.Invoke();
            warmAutoImportCancel = null;
        }
    }

    private void scheduleIdleCacheClean() => scheduledIdleCacheClean.Schedule(idleCacheCleanDelay);

    internal void cleanIdleCache()
    {
        lock (snapshotUpdateMu)
        {
            if (snapshot is null) return;
            cancelScheduledSnapshotUpdate();
            PendingChanges pending = flushChanges();
            updateSnapshot(backgroundContext(), pending.Overlays, new SnapshotChange
            {
                Reason = UpdateReason.IdleCleanDiskCache,
                FileChanges = pending.FileChanges,
                AtaChanges = pending.AtaChanges,
                NewConfig = pending.NewConfig,
                CleanFileCache = true,
            });
        }
        releaseMemory?.Invoke();
    }

    // ---- snapshots ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The current snapshot. It may be replaced at any time, and then lose its files in the caches; that does not matter to
    /// those who only ask it questions. See <see cref="AcquireSnapshot"/>.
    /// </summary>
    public Snapshot Snapshot() => Volatile.Read(ref snapshot) ?? throw new ObjectDisposedException(nameof(Session));

    /// <summary>The current snapshot, with a reference that the caller gives back with <see cref="Projects.Snapshot.Deref"/>.</summary>
    public Snapshot AcquireSnapshot()
    {
        while (true)
        {
            // It may lose its last reference between the two calls. Then there is a newer one.
            Snapshot current = Snapshot();
            if (current.TryRef()) return current;
        }
    }

    /// <summary>What the session was told since the last snapshot.</summary>
    private readonly record struct PendingChanges(
        FileChangeSummary FileChanges, Dictionary<PathKey, Overlay> Overlays, Dictionary<ID, ATAStateChange> AtaChanges, UserPreferences? NewConfig)
    {
        public bool IsEmpty => FileChanges.IsEmpty() && AtaChanges.Count == 0 && NewConfig is null;
    }

    private PendingChanges flushChanges()
    {
        lock (pendingFileChangesMu)
        {
            Dictionary<ID, ATAStateChange> ataChanges;
            lock (pendingATAChangesMu)
            {
                ataChanges = pendingATAChanges;
                pendingATAChanges = [];
            }
            (FileChangeSummary fileChanges, Dictionary<PathKey, Overlay> overlays) = flushFileChangesLocked();
            lock (userConfigMu)
            {
                UserPreferences? newConfig = pendingUserConfigChanges ? workspaceUserPreferences : null;
                pendingUserConfigChanges = false;
                return new PendingChanges(fileChanges, overlays, ataChanges, newConfig);
            }
        }
    }

    /// <summary>flushChangesLocked should only be called with s.pendingFileChangesMu held.</summary>
    private (FileChangeSummary, Dictionary<PathKey, Overlay>) flushFileChangesLocked()
    {
        if (pendingFileChanges.Count == 0) return (default, fs.Overlays());
        long start = time.GetTimestamp();
        List<FileChange> pending = pendingFileChanges;
        pendingFileChanges = [];
        var result = fs.ProcessChanges(pending);
        if (options.LoggingEnabled) logger.Log($"Processed {pending.Count} file changes in {LoggingUtil.FormatDuration(time.GetElapsedTime(start))}");
        return result;
    }

    /// <summary>
    /// getSnapshot flushes pending changes and updates the session's snapshot
    /// if needed for the given request.
    /// </summary>
    /// <param name="callerRef">Whether the snapshot gets a reference for the caller.</param>
    private Snapshot getSnapshot(Context ctx, ResourceRequest request, bool callerRef)
    {
        lock (snapshotUpdateMu)
        {
            Snapshot current = Snapshot();
            cancelScheduledSnapshotUpdate();
            PendingChanges pending = flushChanges();
            UpdateReason reason = pending.IsEmpty ? updateReasonOf(current, request) : UpdateReason.RequestedLanguageServicePendingChanges;
            if (reason != UpdateReason.Unknown)
            {
                // If there are pending file changes, we need to update the snapshot.
                // Sending the requested URI ensures that the project for this URI is loaded.
                current = updateSnapshot(ctx, pending.Overlays, new SnapshotChange
                {
                    Reason = reason,
                    FileChanges = pending.FileChanges,
                    AtaChanges = pending.AtaChanges,
                    NewConfig = pending.NewConfig,
                    Request = request,
                });
            }
            if (callerRef) current.Ref();
            return current;
        }
    }

    /// <summary>Unknown if the snapshot has what is requested.</summary>
    private static UpdateReason updateReasonOf(Snapshot snapshot, ResourceRequest request)
    {
        if (request.Projects.Length > 0) return UpdateReason.RequestedLanguageServiceProjectDirty;
        if (request.ProjectTree is not null) return UpdateReason.RequestedLoadProjectTree;
        if (!request.AutoImports.IsEmpty()) return UpdateReason.RequestedLanguageServiceWithAutoImports;

        var reason = UpdateReason.Unknown;
        foreach (DocumentUri document in request.Documents) reason = reasonFor(document, reason);
        if (reason != UpdateReason.Unknown) return reason;
        foreach (DocumentUri document in request.ConfiguredProjectDocuments)
        {
            reason = snapshot.isOpenFile(document.FileName()) ? reasonFor(document, reason) : UpdateReason.RequestedLanguageServiceForFileNotOpen;
        }
        return reason;

        UpdateReason reasonFor(DocumentUri document, UpdateReason reason)
        {
            if (snapshot.GetDefaultProject(document) is not { } project) return UpdateReason.RequestedLanguageServiceProjectNotLoaded;
            return project.dirty ? UpdateReason.RequestedLanguageServiceProjectDirty : reason;
        }
    }

    private (Snapshot, Project, LanguageService) getSnapshotAndDefaultProject(Context ctx, DocumentUri uri, bool callerRef)
    {
        Snapshot snapshot = getSnapshot(ctx, new ResourceRequest { Documents = [uri] }, callerRef);
        try
        {
            (Project project, LanguageService languageService) = LanguageServiceOf(snapshot, uri);
            return (snapshot, project, languageService);
        }
        catch when (callerRef)
        {
            snapshot.Deref();
            throw;
        }
    }

    /// <summary>For the default project of the file. Throws <see cref="NoProjectException"/> if there is none.</summary>
    internal static (Project project, LanguageService languageService) LanguageServiceOf(Snapshot snapshot, DocumentUri uri)
    {
        if (snapshot.GetDefaultProject(uri) is not { } project)
        {
            throw new NoProjectException(uri, snapshot.GetFile(uri.FileName()) is { } file && file.Kind() == ScriptKind.Unknown);
        }
        return (project, new LanguageService(project.ID(), project.GetProgram(), snapshot, uri.FileName().AsString()));
    }

    /// <summary>Throws <see cref="NoProjectException"/> if no project has the file.</summary>
    public LanguageService GetLanguageService(Context ctx, DocumentUri uri) => getSnapshotAndDefaultProject(ctx, uri, callerRef: false).Item3;

    // !!! TODO: sheetal:  Get other projects that contain the file with symlink
    public (Project project, LanguageService defaultLs, Project[] allProjects) GetLanguageServiceAndProjectsForFile(Context ctx, DocumentUri uri)
    {
        (Snapshot snapshot, Project project, LanguageService defaultLs) = getSnapshotAndDefaultProject(ctx, uri, callerRef: false);
        return (project, defaultLs, snapshot.GetLanguageServiceProjectsContainingFile(uri));
    }

    // !!! TODO: sheetal:  Get other projects that contain the file with symlink
    public Project[] GetProjectsForFile(Context ctx, DocumentUri uri) =>
        getSnapshot(ctx, new ResourceRequest { ConfiguredProjectDocuments = [uri] }, callerRef: false).GetLanguageServiceProjectsContainingFile(uri);

    /// <summary>
    /// GetLanguageServicesForDocumentsLoadingProjectTree returns language services for
    /// every project in the snapshot, loading all project trees first so that projects
    /// that were never opened but reference the given documents are included. Loading the
    /// trees is expensive, so this should only be used by operations that need to touch
    /// every project in a solution, like file rename.
    /// </summary>
    public LanguageService[] GetLanguageServicesForDocumentsLoadingProjectTree(Context ctx, DocumentUri[] uris)
    {
        Snapshot snapshot = getSnapshot(ctx, new ResourceRequest { Documents = uris, ProjectTree = new ProjectTreeRequest() }, callerRef: false);
        string activeFile = uris.Length > 0 ? uris[0].FileName().AsString() : "";
        var services = new List<LanguageService>();
        foreach (Project project in snapshot.ProjectCollection.LanguageServiceProjects())
        {
            if (project.Program is { } program) services.Add(new LanguageService(project.ID(), program, snapshot, activeFile));
        }
        return [.. services];
    }

    /// <summary>Null if the project is gone, or does not have the file any more.</summary>
    public LanguageService? GetLanguageServiceForProjectWithFile(Context ctx, ID projectID, DocumentUri uri)
    {
        Snapshot snapshot = getSnapshot(ctx, new ResourceRequest { Projects = [projectID] }, callerRef: false);
        // Ensure we have updated project
        if (snapshot.ProjectCollection.GetProject(projectID) is not { } project || !project.HasFile(uri.FileName())) return null;
        return new LanguageService(project.ID(), project.GetProgram(), snapshot, uri.FileName().AsString());
    }

    /// <summary>
    /// Acquires a ref'd snapshot with the requested project trees loaded. The caller derefs it.
    /// Go: <c>WithSnapshotLoadingProjectTree</c>.
    /// </summary>
    /// <param name="requestedProjectTrees">Null for all.</param>
    public Snapshot AcquireSnapshotLoadingProjectTree(Context ctx, IReadOnlySet<PathKey>? requestedProjectTrees) =>
        getSnapshot(ctx, new ResourceRequest { ProjectTree = new ProjectTreeRequest(requestedProjectTrees) }, callerRef: true);

    /// <summary>
    /// Acquires a ref'd snapshot in which the project of the document is up to date. The caller derefs it.
    /// Go: <c>WithSnapshotForDocument</c>, and for requests <c>WithLanguageServiceAndSnapshot</c>.
    /// </summary>
    public Snapshot AcquireSnapshotForDocument(Context ctx, DocumentUri uri) => getSnapshot(ctx, new ResourceRequest { Documents = [uri] }, callerRef: true);

    /// <summary>Acquires a ref'd snapshot with all changes so far; projects may be out of date. The caller derefs it.</summary>
    public Snapshot AcquireUpdatedSnapshot(Context ctx) => getSnapshot(ctx, new ResourceRequest(), callerRef: true);

    /// <summary>
    /// GetCurrentLanguageServiceWithAutoImports flushes pending file changes, clones the
    /// current snapshot with auto-import preparation for the given URI, then returns a
    /// LanguageService for the default project. Use this only outside of request handling
    /// (e.g. cache warming). For request handlers, use GetLanguageServiceWithAutoImports
    /// with the request-level snapshot instead.
    /// </summary>
    public LanguageService GetCurrentLanguageServiceWithAutoImports(Context ctx, DocumentUri uri) =>
        LanguageServiceOf(getSnapshot(ctx, new ResourceRequest { Documents = [uri], AutoImports = uri }, callerRef: false), uri).languageService;

    /// <summary>
    /// GetLanguageServiceWithAutoImports clones the given snapshot with auto-import
    /// preparation for the given URI, without flushing pending file changes.
    /// The cloned snapshot will be adopted as the session's current snapshot in the background
    /// if other changes haven't been adopted in the meantime.
    /// </summary>
    /// <param name="baseSnapshot">The caller has a reference to it.</param>
    public LanguageService GetLanguageServiceWithAutoImports(Context ctx, Snapshot baseSnapshot, DocumentUri uri)
    {
        Snapshot newSnapshot = CloneSnapshotWithAutoImports(ctx, baseSnapshot, uri, logger);
        LanguageService languageService;
        try
        {
            // DIVERGENCE: the registry lacks files if the request was canceled meanwhile. Go adopts it all the same.
            if (ctx.Err() is { } err) throw err;
            languageService = LanguageServiceOf(newSnapshot, uri).languageService;
        }
        catch
        {
            // Clone's initial ref (1) is released since we won't use this snapshot.
            newSnapshot.Deref();
            throw;
        }
        tryAdoptSnapshotChangeInBackground(baseSnapshot, newSnapshot);
        return languageService;
    }

    /// <summary>
    /// The clone's initial ref (1) is transferred to adoptSnapshotChange,
    /// which will either promote it as the session's current snapshot or
    /// release it if the session has moved on.
    /// </summary>
    private void tryAdoptSnapshotChangeInBackground(Snapshot baseSnapshot, Snapshot newSnapshot)
    {
        // DIVERGENCE: Go loses the reference if the queue is closed.
        if (!backgroundQueue.Hold())
        {
            newSnapshot.Deref();
            return;
        }
        backgroundQueue.Enqueue(Context.Background, _ => adoptSnapshotChange(baseSnapshot, newSnapshot));
        backgroundQueue.Drop();
    }

    /// <summary>
    /// adoptSnapshotChange promotes a cloned snapshot as the session's current
    /// snapshot so future requests benefit from the work already done. If the
    /// session has moved on, the snapshot is discarded; the next request needing
    /// auto-imports will redo the work on the latest snapshot.
    /// </summary>
    private void adoptSnapshotChange(Snapshot baseSnapshot, Snapshot newSnapshot)
    {
        Snapshot? oldSnapshot;
        Timings timings = default;
        lock (snapshotUpdateMu)
        {
            oldSnapshot = snapshot;
            if (oldSnapshot == baseSnapshot)
            {
                // Session hasn't moved on; adopt the new snapshot. The clone's initial
                // ref is transferred to become the session's ref for its current snapshot.
                Volatile.Write(ref snapshot, newSnapshot);
                oldSnapshot.Deref();
                timings = takeContentMapperTimingDelta();
            }
        }
        if (oldSnapshot == baseSnapshot)
        {
            if (!options.LoggingEnabled) return;
            logger.Log($"Adopted snapshot {newSnapshot.ID()} (parent {newSnapshot.parentId}) as current session snapshot (replacing {oldSnapshot.ID()})");
            if (newSnapshot.builderLogs is not null) logger.Log(newSnapshot.builderLogs.String());
            logContentMapperTimings(timings);
            return;
        }

        // Session has moved on to a newer snapshot; discard this one.
        // Release the clone's initial ref. If a handler is still using
        // the snapshot, its own ref keeps it alive.
        if (options.LoggingEnabled)
        {
            logger.Log($"Discarded snapshot {newSnapshot.ID()} (parent {newSnapshot.parentId}); session has moved on to snapshot {oldSnapshot?.ID()}");
            if (newSnapshot.builderLogs?.String() is { Length: > 0 } logs)
            {
                logger.Log($"--- Discarded snapshot {newSnapshot.ID()} builder logs (NOT adopted) ---");
                logger.Log(logs);
                logger.Log($"--- End discarded snapshot {newSnapshot.ID()} builder logs ---");
            }
        }
        newSnapshot.Deref();
    }

    /// <summary>
    /// Makes and publishes the next snapshot. The caller has <see cref="snapshotUpdateMu"/>, and gets no reference. If an API
    /// request fails, its snapshot is not published; the caller derefs it.
    /// </summary>
    internal Snapshot updateSnapshot(Context ctx, Dictionary<PathKey, Overlay> overlays, SnapshotChange change)
    {
        Snapshot oldSnapshot = Snapshot();
        if (!LocaleUtil.HasLocale(ctx)) ctx = WithCurrentLocale(ctx);
        // DIVERGENCE: a canceled request must not leave the session with a program that lacks files, so this is not canceled.
        // (Go passes the context on, but neither program nor binder looks at it.) A callback of an API client does look at it;
        // if it fails, so does the request, and its snapshot is not kept.
        if (change.ApiRequest is null) ctx = Context.WithCancellation(ctx, CancellationToken.None);
        Snapshot newSnapshot = oldSnapshot.Clone(ctx, change, overlays, logger, client);
        // A failed API request may have mutated only a prefix of its clone. Such a
        // snapshot is returned to the caller for inspection and cleanup, but must
        // never become canonical session state or trigger adoption side effects.
        if (newSnapshot.apiError is not null) return newSnapshot;

        // Release the session's reference to the old snapshot. The new snapshot's
        // clone ref (1) is transferred to become the session's ref for its current
        // snapshot. Other holders (e.g. active handlers) keep the old snapshot alive
        // via their own refs until they complete.
        Volatile.Write(ref snapshot, newSnapshot);
        oldSnapshot.Deref();
        Timings timings = takeContentMapperTimingDelta();

        // Enqueue ATA updates if needed
        if (typingsInstaller is not null && !Config().IsATADisabled()) triggerATAForUpdatedProjects(newSnapshot);

        // Enqueue logging, watch updates, and diagnostic refresh tasks
        // !!! userPreferences/configuration updates
        // DIVERGENCE: in Go these tasks run at the same time. If one overtakes the one before it, it takes back watches that the
        // other has yet to add, and they stay forever.
        backgroundQueue.EnqueueInOrder(backgroundContext(), ctx =>
        {
            if (options.LoggingEnabled)
            {
                logger.Log($"Adopted snapshot {newSnapshot.ID()} (parent {newSnapshot.parentId}) as current session snapshot (replacing {oldSnapshot.ID()})");
                if (newSnapshot.builderLogs is not null) logger.Log(newSnapshot.builderLogs.String());
                logProjectChanges(oldSnapshot, newSnapshot);
                logContentMapperTimings(timings);
                logger.Log("");
            }
            if (options.WatchEnabled) updateWatches(ctx, oldSnapshot, newSnapshot);
            updateContentMapperRegistrations(ctx, newSnapshot);
            publishProgramDiagnostics(ctx, oldSnapshot, newSnapshot);
            sendProjectInfoTelemetryForNewProjects(ctx, oldSnapshot, newSnapshot);
        });
        if (change.FileChanges.Changed.Len() == 1) backgroundQueue.Enqueue(backgroundContext(), ctx => warmAutoImportCache(ctx, change, newSnapshot));
        return newSnapshot;
    }

    /// <summary>
    /// WaitForBackgroundTasks waits for all background tasks to complete.
    /// This is intended to be used only for testing purposes.
    /// </summary>
    public void WaitForBackgroundTasks()
    {
        scheduledIdleCacheClean.Cancel();
        backgroundQueue.Wait();
    }

    /// <summary>Waits for work in the background, so it must not be called from there.</summary>
    public void Close()
    {
        if (backgroundCtx.Err() is not null) return;
        // Cancel any pending scheduled snapshot update
        cancelScheduledSnapshotUpdate();
        // Cancel any pending auto-import cache warming
        cancelWarmAutoImportCache();
        // Cancel periodic performance telemetry
        performanceTelemetryTimer?.Dispose();
        backgroundCancel();
        scheduledSnapshotUpdate.Dispose();
        scheduledDiagnosticsRefresh.Dispose();
        scheduledIdleCacheClean.Dispose();
        backgroundQueue.Close();
        lock (snapshotUpdateMu)
        {
            Snapshot? last = snapshot;
            Volatile.Write(ref snapshot, null);
            last?.Deref();
        }
        CloseHost();
    }

    public void Dispose() => Close();

    // ---- type acquisition --------------------------------------------------------------------------------------------

    public Task<(string output, Exception? err)> NpmInstall(Context ctx, RootedDirectoryPath cwd, string[] npmInstallArgs) => npmExecutor!.NpmInstall(ctx, cwd, npmInstallArgs);

    private void triggerATAForUpdatedProjects(Snapshot newSnapshot)
    {
        foreach (Project project in newSnapshot.ProjectCollection.Projects())
        {
            if (project.ShouldTriggerATA(newSnapshot.ID())) backgroundQueue.EnqueueAsync(backgroundContext(), ctx => installTypings(ctx, project));
        }
    }

    private async Task installTypings(Context ctx, Project project)
    {
        Logging.LogTree? logTree = options.LoggingEnabled ? new Logging.LogTree($"Triggering ATA for project {project.ID()}") : null;
        TypingsInfo typingsInfo = project.ComputeTypingsInfo();
        var request = new TypingsInstallRequest
        {
            ProjectID = project.ID(),
            TypingsInfo = typingsInfo,
            FileNames = Array.ConvertAll(project.Program!.SourceFiles(), static file => file.FileName()),
            ProjectRootPath = project.projectDirectory,
            FS = fs,
            Logger = logTree,
        };
        string projectDisplayName = project.DisplayName(options.CurrentDirectory);
        client?.ProgressStart(DiagnosticMessages.Diagnostics.Installing_types_for_0, projectDisplayName);
        TypingsInstallResult? result;
        Exception? err;
        try
        {
            (result, err) = await typingsInstaller!.InstallTypings(ctx, request).ConfigureAwait(false);
        }
        finally
        {
            client?.ProgressFinish(DiagnosticMessages.Diagnostics.Installing_types_for_0, projectDisplayName);
        }
        if (err is not null)
        {
            if (logTree is null) return;
            logger.Log($"ATA installation failed for project {project.ID()}: {err.Message}");
            logger.Log(logTree.String());
            return;
        }
        if (result!.TypingsFiles.AsSpan().SequenceEqual(project.typingsFiles)) return;
        lock (pendingATAChangesMu) pendingATAChanges[project.ID()] = new ATAStateChange(typingsInfo, result.TypingsFiles, result.FilesToWatch, logTree);
        ScheduleDiagnosticsRefresh();
    }

    // ---- auto-imports ------------------------------------------------------------------------------------------------

    /// <summary>Reads what an edited file can import before a completion asks for it.</summary>
    private void warmAutoImportCache(Context ctx, SnapshotChange change, Snapshot newSnapshot)
    {
        DocumentUri changedFile = default;
        foreach (DocumentUri uri in change.FileChanges.Changed.Keys()!) changedFile = uri;
        if (!newSnapshot.isOpenFile(changedFile.FileName())) return;
        UserPreferences preferences = newSnapshot.UserPreferences();
        if (preferences.CompletionPreferences.IncludeCompletionsForModuleExports.IsFalse()) return;
        if (newSnapshot.GetDefaultProject(changedFile) is not { } project) return;
        if (newSnapshot.AutoImports!.IsPreparedForImportingFile(changedFile.FileName(), project.ID(), preferences)) return;

        // Cancel any previous auto-import warming and create a new cancellable context.
        (Context warmCtx, Action cancel) = Context.WithCancel(ctx);
        Action cancelAndLog = () =>
        {
            if (warmCtx.Err() is not null) return;
            logger.Log($"Cancelling auto-import warming for file {changedFile.FileName()}");
            cancel();
        };
        lock (warmAutoImportMu)
        {
            warmAutoImportCancel?.Invoke();
            warmAutoImportCancel = cancelAndLog;
        }
        try
        {
            // DIVERGENCE: an edit after this snapshot has nothing to cancel if it came before the lines above; Go then
            // makes a snapshot that nobody can use.
            if (Volatile.Read(ref snapshot) != newSnapshot || !newSnapshot.TryRef()) return;
            try
            {
                // Clone the snapshot with auto-imports using warmCtx so the expensive
                // extraction work is cancelled if a file change arrives.
                Snapshot clonedSnapshot = newSnapshot.Clone(warmCtx, new SnapshotChange
                {
                    Reason = UpdateReason.RequestedLanguageServiceWithAutoImports,
                    Request = new ResourceRequest { Documents = [changedFile], AutoImports = changedFile },
                }, newSnapshot.overlays(), logger, client);

                // If cancelled during clone, discard the incomplete result.
                if (warmCtx.Err() is not null)
                {
                    clonedSnapshot.Deref();
                    return;
                }
                // Conditionally adopt: if the session hasn't moved past newSnapshot,
                // promote the clone so future requests benefit from the warmed cache.
                adoptSnapshotChange(newSnapshot, clonedSnapshot);
            }
            finally
            {
                newSnapshot.Deref();
            }
        }
        finally
        {
            lock (warmAutoImportMu)
            {
                if (warmAutoImportCancel == cancelAndLog) warmAutoImportCancel = null;
            }
            cancel();
        }
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/project/session.go (what follows a new snapshot: watches, diagnostics of config
// files, content mappers, telemetry, logs)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;

namespace TsSharp.Projects;

public sealed partial class Session
{
    // ---- watches -----------------------------------------------------------------------------------------------------

    /// <returns>Whether all went well.</returns>
    private bool updateWatch<T>(Context ctx, WatchedFiles<T>? oldWatcher, WatchedFiles<T>? newWatcher)
    {
        bool ok = true;
        if (newWatcher is not null)
        {
            Watchers w = newWatcher.Watchers();
            FileSystemWatcher[] watchers = [.. w.WorkspaceWatchers, .. w.OutsideWorkspaceWatchers];
            if (watchers.Length > 0)
            {
                var newWatchers = new List<(WatcherID id, FileSystemWatcher watcher)>();
                for (int i = 0; i < watchers.Length; i++)
                {
                    var globId = new WatcherID($"{w.WatcherID}.{i}");
                    if (watches.Acquire(watchers[i], globId)) newWatchers.Add((globId, watchers[i]));
                }
                bool failed = false;
                foreach ((WatcherID id, FileSystemWatcher watcher) in newWatchers)
                {
                    // Create a fresh timeout per client call so earlier calls
                    // don't consume the deadline for later ones.
                    (Context callCtx, Action callCancel) = Context.WithTimeout(ctx, watchRequestTimeout);
                    Exception? err = client!.WatchFiles(callCtx, id, [watcher]);
                    callCancel();
                    if (err is not null)
                    {
                        log($"Error adding watch {id}: {err.Message}");
                        failed = true;
                        continue;
                    }
                    logger.Log($"{(oldWatcher is null ? "Added new" : "Updated")} watch: {id}");
                    logger.Log("\t" + WatchUtil.GlobString(watcher));
                    logger.Log("");
                }
                if (failed)
                {
                    // Roll back ALL newly-acquired watchers on any failure to keep
                    // refcounts clean. On retry, Acquire will see them as new again.
                    // Re-registering an already-registered watcher with the client
                    // is harmless (registerCapability with the same ID replaces it).
                    foreach ((_, FileSystemWatcher watcher) in newWatchers) watches.Release(watcher);
                    watches.MarkPending(w.WatcherID);
                    ok = false;
                }
                else
                {
                    watches.ClearPending(w.WatcherID);
                }
                if (w.IgnoredPaths is { Count: > 0 } ignored)
                {
                    logger.Log($"{ignored.Count} paths ineligible for watching");
                    if (logger.IsVerbose())
                    {
                        foreach (RootedDirectoryPath path in ignored) logger.Log("\t" + path.AsString());
                    }
                }
            }
        }
        if (oldWatcher is not null)
        {
            Watchers w = oldWatcher.Watchers();
            var removedIDs = new List<WatcherID>();
            foreach (FileSystemWatcher watcher in (FileSystemWatcher[])[.. w.WorkspaceWatchers, .. w.OutsideWorkspaceWatchers])
            {
                if (watches.Release(watcher) is (var id, true)) removedIDs.Add(id);
            }
            foreach (WatcherID id in removedIDs)
            {
                (Context callCtx, Action callCancel) = Context.WithTimeout(ctx, watchRequestTimeout);
                Exception? err = client!.UnwatchFiles(callCtx, id);
                callCancel();
                if (err is not null)
                {
                    log($"Error removing watch {id}: {err.Message}");
                    ok = false;
                }
                else if (newWatcher is null) logger.Log($"Removed watch: {id}");
            }
        }
        return ok;
    }

    /// <summary>For something that both snapshots have. Also tries again if the last registration failed.</summary>
    private bool updateWatchIfChanged<T>(Context ctx, WatchedFiles<T> oldWatcher, WatchedFiles<T> newWatcher)
    {
        if (oldWatcher.ID() != newWatcher.ID()) return updateWatch(ctx, oldWatcher, newWatcher);
        return !watches.IsPending(newWatcher.ID()) || updateWatch(ctx, null, newWatcher);
    }

    private void updateWatches(Context ctx, Snapshot oldSnapshot, Snapshot newSnapshot)
    {
        long start = time.GetTimestamp();
        bool ok = true;
        Dictionary<PathKey, ConfigFileEntry> oldConfigs = oldSnapshot.ConfigFileRegistry.configs;
        Dictionary<PathKey, ConfigFileEntry> newConfigs = newSnapshot.ConfigFileRegistry.configs;
        foreach ((PathKey path, ConfigFileEntry newEntry) in newConfigs)
        {
            // An extended config that no project loads has no watch of its own. (Go: a nil watch, which has an empty id.)
            WatchedFiles<PatternsAndIgnored>? oldWatch = oldConfigs.GetValueOrDefault(path)?.rootFilesWatch;
            if (oldWatch is not null && newEntry.rootFilesWatch is not null) ok &= updateWatchIfChanged(ctx, oldWatch, newEntry.rootFilesWatch);
            else ok &= updateWatch(ctx, oldWatch, newEntry.rootFilesWatch);
        }
        foreach ((PathKey path, ConfigFileEntry oldEntry) in oldConfigs)
        {
            if (!newConfigs.ContainsKey(path)) ok &= updateWatch(ctx, oldEntry.rootFilesWatch, null);
        }

        diffProjects(
            oldSnapshot,
            newSnapshot,
            added => ok &= updateWatch(ctx, null, added.programFilesWatch) & updateWatch(ctx, null, added.typingsWatch) & updateWatch(ctx, null, added.contentMapperWatch),
            removed => ok &= updateWatch(ctx, removed.programFilesWatch, null) & updateWatch(ctx, removed.typingsWatch, null) & updateWatch(ctx, removed.contentMapperWatch, null),
            (oldProject, newProject) =>
            {
                ok &= updateWatchIfChanged(ctx, oldProject.programFilesWatch, newProject.programFilesWatch);
                if (oldProject.typingsWatch is not null && newProject.typingsWatch is not null) ok &= updateWatchIfChanged(ctx, oldProject.typingsWatch, newProject.typingsWatch);
                ok &= updateWatchIfChanged(ctx, oldProject.contentMapperWatch, newProject.contentMapperWatch);
            });
        ok &= updateWatchIfChanged(ctx, oldSnapshot.autoImportsWatch, newSnapshot.autoImportsWatch);
        if (ok && options.LoggingEnabled) logger.Log($"Updated watches in {LoggingUtil.FormatDuration(time.GetElapsedTime(start))}");
    }

    /// <summary>Go: <c>collections.DiffOrderedMaps</c> of <c>ProjectsByID</c>. In the order of the projects of each snapshot.</summary>
    private static void diffProjects(Snapshot oldSnapshot, Snapshot newSnapshot, Action<Project> onAdded, Action<Project>? onRemoved, Action<Project, Project>? onModified)
    {
        foreach (Project project in newSnapshot.ProjectCollection.Projects())
        {
            if (oldSnapshot.ProjectCollection.GetProject(project.ID()) is null) onAdded(project);
        }
        foreach (Project project in oldSnapshot.ProjectCollection.Projects())
        {
            if (newSnapshot.ProjectCollection.GetProject(project.ID()) is not { } newProject) onRemoved?.Invoke(project);
            else if (newProject != project) onModified?.Invoke(project, newProject);
        }
    }

    // ---- content mappers ---------------------------------------------------------------------------------------------

    /// <summary>updateContentMapperRegistrations synchronizes selectors from loaded configs and inferred projects.</summary>
    private void updateContentMapperRegistrations(Context ctx, Snapshot snapshot)
    {
        if (client is null) return;
        var selectors = new List<ContentMapperSelector>();
        // Documents are only synchronized for content mappers that can run.
        if (options.RunExternalCode)
        {
            foreach (string extension in snapshot.inferredProjectContentMapperExtensions)
            {
                selectors.Add(new ContentMapperSelector(default, ContentMapperSelector.ExtensionPattern(extension), extension));
            }
            selectors.AddRange(snapshot.ConfigFileRegistry.ContentMappers().selectors);
            WatchUtil.SortAndCompact(selectors, static (a, b) => a.CompareTo(b));
        }
        lock (contentMapperRegistrationMu)
        {
            // Background tasks may finish out of order; never let an older snapshot's task overwrite the
            // registration derived from a newer one.
            if (snapshot.ID() <= registeredContentMapperSnapshotID) return;
            ContentMapperSelector[] newSelectors = [.. selectors];
            if (!newSelectors.AsSpan().SequenceEqual(registeredContentMapperSelectors))
            {
                // Registration replaces the previous set; leave state unchanged on failure so the next update retries.
                if (client.RegisterContentMapperSelectors(ctx, newSelectors) is { } err)
                {
                    log(err.Message);
                    return;
                }
                registeredContentMapperSelectors = newSelectors;
            }
            registeredContentMapperSnapshotID = snapshot.ID();
        }
    }

    /// <summary>The caller has <see cref="snapshotUpdateMu"/>.</summary>
    private Timings takeContentMapperTimingDelta()
    {
        if (contentMapperHost is null) return default;
        Timings current = contentMapperHost.Timings();
        Timings delta = current.Since(contentMapperTimings);
        contentMapperTimings = current;
        return delta;
    }

    private void logContentMapperTimings(Timings timings)
    {
        static bool hasOperations(MapperTimings timing) =>
            timing.Spawn.Count != 0 || timing.OpenProject.Count != 0 || timing.CloseProject.Count != 0 || timing.Transform.Count != 0;
        static string duration(long nanoseconds) => LoggingUtil.FormatDuration(TimeSpan.FromTicks(nanoseconds / 100));

        var identities = new List<string>();
        foreach ((string identity, MapperTimings timing) in timings.Mappers ?? [])
        {
            if (hasOperations(timing)) identities.Add(identity);
        }
        if (timings.RequestWait == 0 && identities.Count == 0) return;

        logger.Log("Content mapper timings since previous snapshot adoption:");
        if (timings.RequestWait != 0) logger.Log($"  Request wait time: {duration(timings.RequestWait)}");
        identities.Sort(StringUtil.CompareCodePoints);
        foreach (string identity in identities)
        {
            MapperTimings mapper = timings.Mappers![identity];
            logger.Log($"  {identity}:");
            if (mapper.Spawn.Count != 0) logger.Log($"    Initializations: {mapper.Spawn.Count} ({duration(mapper.Spawn.Duration + mapper.Initialize.Duration)})");
            if (mapper.OpenProject.Count != 0) logger.Log($"    openProject requests: {mapper.OpenProject.Count} ({duration(mapper.OpenProject.Duration)})");
            if (mapper.CloseProject.Count != 0) logger.Log($"    closeProject requests: {mapper.CloseProject.Count} ({duration(mapper.CloseProject.Duration)})");
            if (mapper.Transform.Count != 0) logger.Log($"    Transforms: {mapper.Transform.Count} ({duration(mapper.Transform.Duration)})");
        }
    }

    // ---- diagnostics of config files ---------------------------------------------------------------------------------

    private void publishProgramDiagnostics(Context ctx, Snapshot oldSnapshot, Snapshot newSnapshot)
    {
        if (!options.PushDiagnosticsEnabled || client is null) return;
        ProjectCollection oldCollection = oldSnapshot.ProjectCollection;
        ProjectCollection newCollection = newSnapshot.ProjectCollection;
        IReadOnlySet<ConfiguredProjectID> oldOpenProjects = oldCollection.GetOpenConfiguredProjects();
        if (newSnapshot.UserPreferences().ValidateEnabled.IsFalse())
        {
            if (oldSnapshot.UserPreferences().ValidateEnabled.IsFalse()) return;
            foreach (Project oldProject in oldCollection.ConfiguredProjects())
            {
                if (isOpen(oldProject, oldOpenProjects)) publishProjectDiagnostics(ctx, oldProject.ConfigFileName(), [], oldSnapshot.Converters());
            }
            return;
        }

        IReadOnlySet<ConfiguredProjectID> newOpenProjects = newCollection.GetOpenConfiguredProjects();
        foreach (Project oldProject in oldCollection.ConfiguredProjects())
        {
            if (newCollection.GetProject(oldProject.ID()) is null) publishProjectDiagnostics(ctx, oldProject.ConfigFileName(), [], oldSnapshot.Converters());
        }
        foreach (Project newProject in newCollection.ConfiguredProjects())
        {
            var oldProject = oldCollection.GetProject(newProject.ID());
            bool isUpdated = newProject != oldProject && newProject.Program is not null && newProject.ProgramLastUpdate == newSnapshot.ID() &&
                newProject.ProgramUpdateKind > ProgramUpdateKind.Cloned;
            bool isNewOpen = isOpen(newProject, newOpenProjects);
            bool isOldOpen = oldProject is not null && isOpen(newProject, oldOpenProjects);
            // (Or: project reopened without a program update)
            if (isNewOpen && (isUpdated || oldProject is not null && !isOldOpen))
            {
                publishProjectDiagnostics(ctx, newProject.ConfigFileName(), newProject.GetProjectDiagnostics(), newSnapshot.Converters());
            }
            else if (!isNewOpen && isOldOpen)
            {
                // Project closed
                publishProjectDiagnostics(ctx, newProject.ConfigFileName(), [], newSnapshot.Converters());
            }
        }

        static bool isOpen(Project project, IReadOnlySet<ConfiguredProjectID> openProjects) =>
            project.ID().Configured() is (var configuredID, true) && openProjects.Contains(configuredID);
    }

    private void publishProjectDiagnostics(Context ctx, RootedFilePath configFileName, Diagnostic[] diagnostics, Converters converters)
    {
        if (Config().ValidateEnabled.IsFalse()) diagnostics = [];
        ctx = WithCurrentLocale(ctx);
        LspDiagnostic[] lspDiagnostics = Array.ConvertAll(diagnostics, diagnostic => LsConvUtil.DiagnosticToLSPPush(ctx, converters, diagnostic));
        if (client!.PublishDiagnostics(ctx, new PublishDiagnosticsParams { Uri = LsConvUtil.FileNameToDocumentURI(configFileName), Diagnostics = lspDiagnostics }) is { } err)
        {
            log($"Error publishing diagnostics: {err.Message}");
        }
    }

    /// <summary>
    /// EnqueuePublishGlobalDiagnostics schedules a background check for new accumulated
    /// global diagnostics from checker pools, re-publishing tsconfig diagnostics if changed.
    /// Multiple calls are coalesced into a single background task.
    /// </summary>
    public void EnqueuePublishGlobalDiagnostics()
    {
        if (!options.PushDiagnosticsEnabled || client is null || Config().ValidateEnabled.IsFalse()) return;
        if (!Interlocked.Exchange(ref globalDiagPublishPending, true)) backgroundQueue.Enqueue(backgroundContext(), publishGlobalDiagnostics);
    }

    private void publishGlobalDiagnostics(Context ctx)
    {
        // DIVERGENCE: Go resets this at the end, and misses what a checker finds while the loop runs.
        Interlocked.Exchange(ref globalDiagPublishPending, false);
        Snapshot snapshot = AcquireSnapshot();
        try
        {
            foreach (Project project in snapshot.ProjectCollection.ConfiguredProjects())
            {
                if (project.checkerPool?.TakeNewGlobalDiagnostics() == true)
                {
                    publishProjectDiagnostics(ctx, project.ConfigFileName(), project.GetProjectDiagnostics(), snapshot.Converters());
                }
            }
        }
        finally
        {
            snapshot.Deref();
        }
    }

    // ---- telemetry ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// StartPerformanceTelemetry begins periodic collection and sending of performance
    /// telemetry. It should be called once after the session is initialized.
    /// </summary>
    public void StartPerformanceTelemetry()
    {
        if (!options.TelemetryEnabled || client is null) return;
        performanceTelemetryTimer = time.CreateTimer(_ => backgroundQueue.Enqueue(backgroundContext(), ctx =>
        {
            if (client.IsActive()) sendPerformanceTelemetry(ctx);
        }), null, performanceTelemetryInterval, performanceTelemetryInterval);
    }

    internal void sendPerformanceTelemetry(Context ctx)
    {
        if (client is null || !options.TelemetryEnabled) return;
        Snapshot snapshot = Snapshot();
        GCMemoryInfo memory = GC.GetGCMemoryInfo();
        var measurements = new PerformanceStatsTelemetryMeasurements
        {
            OpenFileCount = snapshot.overlays().Count,
            UptimeSeconds = time.GetElapsedTime(startTime).TotalSeconds,
            ProjectCount = snapshot.ProjectCollection.Projects().Length,
            ConfigCount = snapshot.ConfigFileRegistry.configs.Count,
            CachedDiskFileCount = snapshot.fs.cacheFiles.Count,

            // DIVERGENCE: the closest that .NET has to the metrics of Go's runtime. What it does not have (the limit and
            // percentage that Go's collector is set to, the number of objects, the stacks, the bytes to scan) stays 0.
            MemoryUsedBytes = memory.TotalCommittedBytes,
            HeapGoalBytes = memory.HeapSizeBytes,
            HeapLiveBytes = GC.GetTotalMemory(forceFullCollection: false),
            HeapFreeBytes = memory.FragmentedBytes,
            GoMaxProcs = Environment.ProcessorCount,
            GoroutineCount = ThreadPool.ThreadCount,
            GcCyclesTotal = GC.CollectionCount(0),
            GcCPUSeconds = GC.GetTotalPauseDuration().TotalSeconds,
            UserCPUSeconds = Environment.CpuUsage.UserTime.TotalSeconds,
            SystemMemTotal = memory.TotalAvailableMemoryBytes,
            SystemMemUsed = memory.MemoryLoadBytes,
        };

        // Read auto-import registry stats
        if (snapshot.AutoImportRegistry() is { } registry)
        {
            CacheStats autoImportStats = registry.GetCacheStats();
            measurements.AutoImportProjectBucketCount = autoImportStats.ProjectBuckets.Count;
            measurements.AutoImportNodeModulesBucketCount = autoImportStats.NodeModulesBuckets.Count;
            measurements.AutoImportUniquePackageCount = autoImportStats.UniquePackageCount;
            foreach (BucketStats bucket in autoImportStats.ProjectBuckets)
            {
                measurements.AutoImportProjectExportCount += bucket.ExportCount;
                measurements.AutoImportProjectFileCount += bucket.FileCount;
            }
            foreach (BucketStats bucket in autoImportStats.NodeModulesBuckets)
            {
                measurements.AutoImportNodeModulesExportCount += bucket.ExportCount;
                measurements.AutoImportNodeModulesFileCount += bucket.FileCount;
                if (bucket.DependencyNames is null) measurements.AutoImportNodeModulesUnfilteredBucketCount++;
            }
        }
        if (client.SendTelemetry(ctx, new PerformanceStatsTelemetryEvent { Measurements = measurements }) is { } err)
        {
            log($"Error sending performance telemetry: {err.Message}");
        }
    }

    private void sendProjectInfoTelemetryForNewProjects(Context ctx, Snapshot oldSnapshot, Snapshot newSnapshot)
    {
        if (options.TelemetryEnabled) diffProjects(oldSnapshot, newSnapshot, added => sendProjectInfoTelemetry(ctx, added), null, null);
    }

    internal void sendProjectInfoTelemetry(Context ctx, Project project)
    {
        if (client is null || !options.TelemetryEnabled || seenProjects.Has(project.ID())) return;
        if (project.Program is null || project.CommandLine is null) return;
        if (client.SendTelemetry(ctx, collectProjectInfoTelemetry(project)) is { } err)
        {
            log($"Error sending project info telemetry: {err.Message}");
            return;
        }
        seenProjects.Add(project.ID());
    }

    internal static ProjectInfoTelemetryEvent collectProjectInfoTelemetry(Project project)
    {
        CompilerOptions opts = project.CommandLine!.CompilerOptions() ?? new CompilerOptions();
        string configFileName = "other";
        if (project.Kind == ProjectKind.Configured && project.ConfigFileName().BaseName() is ("tsconfig.json" or "jsconfig.json") and var baseName) configFileName = baseName;
        var props = new Dictionary<string, string>
        {
            ["configFileName"] = configFileName,
            ["projectType"] = project.Kind == ProjectKind.Configured ? "configured" : "inferred",
            ["version"] = CoreUtil.Version(),
        };

        // Compiler options — same approach as Strada's convertCompilerOptionsForTelemetry:
        // booleans and enum string names, no paths.
        var compilerOptions = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void setTristate(string key, Tristate value)
        {
            if (value != Tristate.TSUnknown) compilerOptions[key] = boolTelemetry(value == Tristate.TSTrue);
        }
        setTristate("strict", opts.Strict);
        setTristate("noImplicitAny", opts.NoImplicitAny);
        setTristate("noImplicitThis", opts.NoImplicitThis);
        setTristate("strictNullChecks", opts.StrictNullChecks);
        setTristate("strictFunctionTypes", opts.StrictFunctionTypes);
        setTristate("strictBindCallApply", opts.StrictBindCallApply);
        setTristate("strictPropertyInitialization", opts.StrictPropertyInitialization);
        setTristate("strictBuiltinIteratorReturn", opts.StrictBuiltinIteratorReturn);
        setTristate("useUnknownInCatchVariables", opts.UseUnknownInCatchVariables);
        setTristate("exactOptionalPropertyTypes", opts.ExactOptionalPropertyTypes);
        setTristate("allowJs", opts.AllowJs);
        setTristate("checkJs", opts.CheckJs);
        setTristate("noEmit", opts.NoEmit);
        setTristate("declaration", opts.Declaration);
        setTristate("composite", opts.Composite);
        setTristate("isolatedModules", opts.IsolatedModules);
        setTristate("skipLibCheck", opts.SkipLibCheck);
        setTristate("incremental", opts.Incremental);
        if (opts.Target != ScriptTarget.None) compilerOptions["target"] = $"\"{opts.Target.String()}\"";
        if (opts.Module != ModuleKind.None) compilerOptions["module"] = $"\"{opts.Module.String()}\"";
        if (opts.ModuleResolution != ModuleResolutionKind.Unknown) compilerOptions["moduleResolution"] = $"\"{opts.ModuleResolution.String()}\"";
        if (opts.Jsx != JsxEmit.None) compilerOptions["jsx"] = $"\"{opts.Jsx.String()}\"";
        var json = new StringBuilder("{");
        foreach ((string key, string value) in compilerOptions) json.Append(json.Length == 1 ? "\"" : ",\"").Append(key).Append("\":").Append(value);
        props["compilerOptions"] = json.Append('}').ToString();

        // Config file shape
        if (project.CommandLine.Raw is OrderedMap<string, object?> raw)
        {
            foreach (string name in (string[])["extends", "files", "include", "exclude"]) props[name] = boolTelemetry(raw.Has(name));
        }
        return new ProjectInfoTelemetryEvent { Properties = props, Measurements = countFileStats(project.Program!.SourceFiles()) };

        static string boolTelemetry(bool value) => value ? "true" : "false";
    }

    private static ProjectInfoTelemetryMeasurements countFileStats(SourceFile[] sourceFiles)
    {
        var stats = new ProjectInfoTelemetryMeasurements();
        foreach (SourceFile file in sourceFiles)
        {
            // UTF16: Go counts bytes.
            double size = file.End();
            switch (file.ScriptKind)
            {
                case ScriptKind.JS:
                    stats.JsFileCount++;
                    stats.JsFileSize += size;
                    break;
                case ScriptKind.JSX:
                    stats.JsxFileCount++;
                    stats.JsxFileSize += size;
                    break;
                case ScriptKind.TS when file.FileName().IsDeclarationFile():
                    stats.DtsFileCount++;
                    stats.DtsFileSize += size;
                    break;
                case ScriptKind.TS:
                    stats.TsFileCount++;
                    stats.TsFileSize += size;
                    break;
                case ScriptKind.TSX:
                    stats.TsxFileCount++;
                    stats.TsxFileSize += size;
                    break;
            }
        }
        return stats;
    }

    // ---- logs --------------------------------------------------------------------------------------------------------

    /// <summary>logProjectChanges logs information about projects that have changed between snapshots</summary>
    private void logProjectChanges(Snapshot oldSnapshot, Snapshot newSnapshot)
    {
        bool loggedProjectChanges = false;
        void logProject(Project project)
        {
            var builder = new StringBuilder();
            project.Print(logger.IsVerbose(), builder);
            logger.Log(builder.ToString());
            loggedProjectChanges = true;
        }
        diffProjects(
            oldSnapshot,
            newSnapshot,
            logProject,
            removed => logger.Log($"\nProject '{removed.ID()}' removed\n{Project.hr}"),
            (_, updated) =>
            {
                if (updated.ProgramUpdateKind == ProgramUpdateKind.NewFiles) logProject(updated);
            });
        if (loggedProjectChanges || logger.IsVerbose()) logCacheStats(newSnapshot);
    }

    private void logCacheStats(Snapshot snapshot)
    {
        logger.Log("\n======== Cache Statistics ========");
        logger.Log($"Open file count:   {snapshot.overlays().Count,6}");
        logger.Log($"Cached disk files: {snapshot.fs.cacheFiles.Count,6}");
        logger.Log($"Realpath aliases:  {snapshot.fs.nodeModulesRealpathAliases.Count,6}");
        logger.Log($"Project count:     {snapshot.ProjectCollection.Projects().Length,6}");
        logger.Log($"Config count:      {snapshot.ConfigFileRegistry.configs.Count,6}");
        if (!logger.IsVerbose()) return;
        logger.Log($"Parse cache size:           {parseCache.Size,6}");
        logger.Log($"Program count:              {programCounter.Len(),6}");
        logger.Log($"Extended config cache size: {extendedConfigCache.Size,6}");
        logger.Log("Auto Imports:");
        CacheStats stats = snapshot.AutoImportRegistry()!.GetCacheStats();
        logger.Log($"\tUnique packages (by realpath): {stats.UniquePackageCount}");
        if (stats.ProjectBuckets.Count > 0)
        {
            logger.Log("\tProject buckets:");
            foreach (BucketStats bucket in stats.ProjectBuckets)
            {
                logger.Log($"\t\t{bucket.Name}{(bucket.State.Dirty() ? " (dirty)" : "")}:");
                logger.Log($"\t\t\tFiles: {bucket.FileCount}");
                logger.Log($"\t\t\tExports: {bucket.ExportCount}");
            }
        }
        if (stats.NodeModulesBuckets.Count > 0)
        {
            logger.Log("\tnode_modules buckets:");
            foreach (BucketStats bucket in stats.NodeModulesBuckets)
            {
                logger.Log($"\t\t{bucket.Name}{(bucket.State.Dirty() ? " (dirty)" : "")}:");
                foreach (string packageName in bucket.State.DirtyPackages().Keys() ?? []) logger.Log($"\t\t\tNeeds granular update: {packageName}");
                logger.Log("\t\t\tCollected packages: " + (bucket.DependencyNames is null ? "all, due to no package.json!" : bucket.DependencyNames.Len().ToString()));
                logger.Log($"\t\t\tTotal packages: {bucket.PackageNames.Len()}");
                logger.Log($"\t\t\tFiles: {bucket.FileCount}");
                logger.Log($"\t\t\tExports: {bucket.ExportCount}");
                Set<string>? recursive = bucket.State.RecursiveSearchPackages();
                logger.Log("\t\t\tRecursive search: " + (recursive is null ? "all" : recursive.Len() > 0 ? $"{recursive.Len()} packages" : "none"));
            }
        }
    }
}

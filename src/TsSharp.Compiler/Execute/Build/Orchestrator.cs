// Ported from TypeScript v7.1.2: tsc/internal/execute/build/orchestrator.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Incremental;
using TsSharp.Execute.Tsc;
using TsSharp.Execute.WatchManaging;
using TsSharp.FsWatch;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs.CachedVfs;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Execute.Build;

/// <summary>Go: <c>build.Options</c>.</summary>
public sealed class Options
{
    public ISystem Sys;
    public ParsedBuildCommandLine Command;
    public ICommandLineTesting Testing;
}

/// <summary>Go: <c>build.OrchestratorResult</c>.</summary>
public sealed class OrchestratorResult
{
    public CommandLineResult Result;
    public List<Diagnostic> Errors;
    public Statistics Statistics = new();
    public List<RootedFilePath> FilesToDelete;

    internal void report(Orchestrator o) => reportWithFilesToDelete(o, true);

    internal void reportWithFilesToDelete(Orchestrator o, bool reportFilesToDelete)
    {
        if (o.opts.Command.CompilerOptions.Watch.IsTrue())
        {
            int count = Errors?.Count ?? 0;
            o.watchStatusReporter(AstUtil.NewCompilerDiagnostic(count == 1 ? Diagnostics.Found_1_error_Watching_for_file_changes : Diagnostics.Found_0_errors_Watching_for_file_changes, count));
        }
        else
        {
            o.errorSummaryReporter(Errors?.ToArray());
        }
        if (reportFilesToDelete && FilesToDelete != null)
        {
            var sb = new StringBuilder();
            foreach (var f in FilesToDelete)
            {
                sb.Append("\r\n * ").Append(f.AsString());
            }
            o.createBuilderStatusReporter(null)(
                AstUtil.NewCompilerDiagnostic(
                    Diagnostics.A_non_dry_build_would_delete_the_following_files_Colon_0,
                    sb.ToString()));
        }
        if (!o.opts.Command.CompilerOptions.Diagnostics.IsTrue() && !o.opts.Command.CompilerOptions.ExtendedDiagnostics.IsTrue())
        {
            return;
        }
        Statistics.SetTotalTime(o.opts.Sys.SinceStart());
        Statistics.Report(o.opts.Sys.Writer(), o.opts.Testing);
    }
}

/// <summary>Go: <c>build.Orchestrator</c>.</summary>
public sealed class Orchestrator : IWatcher
{
    internal Options opts;
    internal RootedDirectoryPath currentDirectory;
    internal CaseSensitivity caseSensitivity;
    internal buildHost host;

    // contentMapperHost transforms content-mapped files; it is created once per build session (when
    // enabled) and shared across all projects so mapper processes are consolidated. It closes itself when
    // the session context is cancelled (see contentmapper.New).
    internal TsSharp.ContentMapping.Host contentMapperHost;

    // order generation result
    internal SyncMap<PathKey, BuildTask> tasks;
    internal List<BuildTask> order;
    internal List<Diagnostic> errors;
    internal bool graphGenerated;

    internal DiagnosticsReporter errorSummaryReporter;
    internal DiagnosticReporter watchStatusReporter;

    // fswatch event-based watching
    internal WatchManager wm;
    // order sorted by dependency depth, to reduce how often builders block on upstream projects
    internal List<BuildTask> scheduleOrder;

    internal string relativeFileName(RootedFilePath fileName) => relativePath(fileName.AsPath());

    internal string relativePath(RootedPath path)
    {
        var (relative, ok) = caseSensitivity.RelativePathFromPath(currentDirectory, path);
        if (ok)
        {
            return relative.AsString();
        }
        return path.AsString();
    }

    public RootedFilePath[] Order()
    {
        var result = new RootedFilePath[order?.Count ?? 0];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = order[i].config;
        }
        return result;
    }

    /// <summary>ScheduleOrder is the order in which builders pick up projects: Order() stably sorted by dependency depth.</summary>
    public string[] ScheduleOrder()
    {
        var result = new string[scheduleOrder?.Count ?? 0];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = scheduleOrder[i].config.AsString();
        }
        return result;
    }

    private struct scheduleEntry
    {
        internal BuildTask task;
        internal int depth;
    }

    /// <summary>
    /// computeScheduleOrder sorts the build order by dependency depth (projects with no
    /// upstream first, then their dependents, and so on). Builders take projects from this
    /// order and block until upstream projects are done, so with the plain depth-first order
    /// a builder that picks the root of a long chain sits idle while another builder works
    /// through the chain, even when unrelated projects are ready to build. Depth order reduces
    /// that avoidable blocking but does not eliminate it: a shallower project that has been
    /// picked up may not be done yet, so a builder can take a dependent of a slow project and
    /// wait on that project while a later project's upstream has already finished. The stable
    /// sort preserves the original order within a depth, and reporting still follows Order().
    /// </summary>
    internal List<BuildTask> computeScheduleOrder(Context ctx, List<BuildTask> order)
    {
        var entries = new scheduleEntry[order.Count];
        var depths = new Dictionary<BuildTask, int>(order.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < order.Count; i++)
        {
            var task = order[i];
            if (ctx.Err() != null)
            {
                return null;
            }
            int depth = 0;
            foreach (var upstream in task.upStream ?? [])
            {
                if (ctx.Err() != null)
                {
                    return null;
                }
                depths.TryGetValue(upstream.task, out int upstreamDepth);
                depth = Math.Max(depth, upstreamDepth + 1);
            }
            depths[task] = depth;
            entries[i] = new scheduleEntry { task = task, depth = depth };
        }
        GoSort.SortStableFunc<scheduleEntry>(entries, static (a, b) => a.depth - b.depth);
        var scheduleOrder = new List<BuildTask>(entries.Length);
        foreach (var entry in entries)
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            scheduleOrder.Add(entry.task);
        }
        return scheduleOrder;
    }

    public string[] Upstream(string configName)
    {
        var path = caseSensitivity.PathKey(TsPathUtil.ToRootedPath(configName, currentDirectory));
        var task = getTask(path);
        var result = new string[task.upStream?.Count ?? 0];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = task.upStream[i].task.config.AsString();
        }
        return result;
    }

    public string[] Downstream(string configName)
    {
        var path = caseSensitivity.PathKey(TsPathUtil.ToRootedPath(configName, currentDirectory));
        var task = getTask(path);
        var result = new string[task.downStream?.Count ?? 0];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = task.downStream[i].config.AsString();
        }
        return result;
    }

    internal BuildTask getTask(PathKey path)
    {
        if (!tasks.TryLoad(path, out var task))
        {
            throw new InvalidOperationException("No build task found for " + path.AsString());
        }
        return task;
    }

    internal void createBuildTasks(Context ctx, SyncMap<PathKey, BuildTask> oldTasks, RootedFilePath[] configs, IWorkGroup wg)
    {
        foreach (var config in configs ?? [])
        {
            if (ctx.Err() != null)
            {
                return;
            }
            wg.Queue(() =>
            {
                if (ctx.Err() != null)
                {
                    return;
                }
                var path = caseSensitivity.PathKey(config.AsPath());
                BuildTask task = null;
                buildInfoEntry buildInfo = null;
                if (oldTasks != null)
                {
                    if (oldTasks.TryLoad(path, out var existing))
                    {
                        if (!existing.dirty)
                        {
                            // Reuse existing task if config is same
                            task = existing;
                        }
                        else
                        {
                            existing.contentMapperProject?.Close();
                            buildInfo = existing.buildInfoEntry;
                        }
                    }
                }
                if (task == null)
                {
                    task = new BuildTask { config = config, path = path, isInitialCycle = oldTasks == null };
                    task.pendingStore(true);
                    task.buildInfoEntry = buildInfo;
                }
                var (_, loaded) = tasks.LoadOrStore(path, task);
                if (loaded)
                {
                    return;
                }
                task.resolved = host.GetResolvedProjectReference(config, path);
                task.upStream = null;
                if (task.resolved != null)
                {
                    createBuildTasks(ctx, oldTasks, task.resolved.ResolvedProjectReferencePaths(), wg);
                }
            });
        }
    }

    internal BuildTask setupBuildTask(
        Context ctx,
        RootedFilePath configName,
        BuildTask downStream,
        bool inCircularContext,
        Set<PathKey> completed,
        Set<PathKey> analyzing,
        List<string> circularityStack)
    {
        if (ctx.Err() != null)
        {
            return null;
        }
        var path = caseSensitivity.PathKey(configName.AsPath());
        var task = getTask(path);
        if (!completed.Has(path))
        {
            if (analyzing.Has(path))
            {
                if (!inCircularContext)
                {
                    (errors ??= []).Add(AstUtil.NewCompilerDiagnostic(
                        Diagnostics.Project_references_may_not_form_a_circular_graph_Cycle_detected_Colon_0,
                        string.Join("\n", circularityStack)));
                }
                return null;
            }
            analyzing.Add(path);
            circularityStack.Add(configName.AsString());
            if (task.resolved != null)
            {
                var subReferences = task.resolved.ResolvedProjectReferencePaths() ?? [];
                for (int index = 0; index < subReferences.Length; index++)
                {
                    var subReference = subReferences[index];
                    if (ctx.Err() != null)
                    {
                        return null;
                    }
                    var upstream = setupBuildTask(ctx, subReference, task, inCircularContext || task.resolved.ProjectReferences()[index].Circular, completed, analyzing, circularityStack);
                    if (upstream != null)
                    {
                        (task.upStream ??= []).Add(new upstreamTask { task = upstream, refIndex = index });
                    }
                }
            }
            circularityStack.RemoveAt(circularityStack.Count - 1);
            completed.Add(path);
            task.built = new GoDoneChan();
            task.done = new GoDoneChan();
            (order ??= []).Add(task);
        }
        if (opts.Command.CompilerOptions.Watch.IsTrue() && downStream != null)
        {
            (task.downStream ??= []).Add(downStream);
        }
        return task;
    }

    public void GenerateGraphReusingOldTasks(Context ctx)
    {
        var oldTasks = tasks;
        tasks = new SyncMap<PathKey, BuildTask>();
        order = null;
        errors = null;
        GenerateGraph(ctx, oldTasks);
    }

    public void GenerateGraph(Context ctx, SyncMap<PathKey, BuildTask> oldTasks)
    {
        graphGenerated = false;
        try
        {
            if (ctx.Err() != null)
            {
                return;
            }
            var projects = opts.Command.ResolvedProjectPaths();
            // Parse all config files in parallel
            var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(opts.Command.CompilerOptions.SingleThreaded.IsTrue()));
            createBuildTasks(ctx, oldTasks, projects, wg);
            wg.RunAndWait();
            if (ctx.Err() != null)
            {
                return;
            }

            // Generate the graph
            var completed = new Set<PathKey>();
            var analyzing = new Set<PathKey>();
            var circularityStack = new List<string>();
            foreach (var project in projects)
            {
                if (ctx.Err() != null)
                {
                    return;
                }
                setupBuildTask(ctx, project, null, false, completed, analyzing, circularityStack);
            }
            scheduleOrder = computeScheduleOrder(ctx, order ?? []);
            graphGenerated = ctx.Err() == null;
        }
        finally
        {
            if (oldTasks != null)
            {
                oldTasks.Range((path, oldTask) =>
                {
                    if (tasks.TryLoad(path, out var task) && task == oldTask)
                    {
                        return true;
                    }
                    oldTask.contentMapperProject?.Close();
                    return true;
                });
            }
            if (ctx.Err() != null)
            {
                // A partial graph must not be reused or built on a subsequent request.
                tasks.Range((_, task) =>
                {
                    task.contentMapperProject?.Close();
                    return true;
                });
                tasks = new SyncMap<PathKey, BuildTask>();
                order = null;
                scheduleOrder = null;
                errors = null;
                graphGenerated = false;
            }
        }
    }

    /// <summary>tsc -b entrypoint</summary>
    public CommandLineResult Start(Context ctx) => start(ctx, "", false /*onlyReferences*/).Result;

    /// <summary>orchestrator.Build() entrypoint for api</summary>
    public OrchestratorResult Build(Context ctx, string project)
    {
        recheckAllProjects(ctx, project);
        return start(ctx, project, false /*onlyReferences*/);
    }

    /// <summary>orchestrator.BuildReferences() entrypoint for api</summary>
    public OrchestratorResult BuildReferences(Context ctx, string project)
    {
        recheckAllProjects(ctx, project);
        return start(ctx, project, true /*onlyReferences*/);
    }

    internal OrchestratorResult start(Context ctx, string project, bool onlyReferences)
    {
        if (ctx.Err() != null)
        {
            return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.Cancelled } };
        }
        contentMapperHost = TscUtil.NewContentMapperHost(ctx, opts.Sys, opts.Command.CompilerOptions);
        bool closeContentMapperHost = contentMapperHost != null && (!opts.Command.CompilerOptions.Watch.IsTrue() || opts.Testing == null);
        try
        {
            if (opts.Command.CompilerOptions.Watch.IsTrue())
            {
                watchStatusReporter(AstUtil.NewCompilerDiagnostic(Diagnostics.Starting_compilation_in_watch_mode));
            }
            if (graphGenerated)
            {
                GenerateGraphReusingOldTasks(ctx);
            }
            else
            {
                GenerateGraph(ctx, null);
            }
            if (ctx.Err() != null)
            {
                return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.Cancelled } };
            }
            var (order, ok) = getBuildOrderFor(project);
            if (!ok)
            {
                return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.InvalidProject_OutputsSkipped } };
            }
            if (onlyReferences && (errors?.Count ?? 0) == 0)
            {
                if (project == "")
                {
                    return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.InvalidProject_OutputsSkipped } };
                }
                order = order.GetRange(0, order.Count - 1);
            }
            var result = buildOrCleanOrder(ctx, order);
            if (opts.Command.CompilerOptions.Watch.IsTrue() && ctx.Err() == null)
            {
                Watch(ctx);
                result.Result.Watcher = this;
            }
            if (ctx.Err() != null)
            {
                result.Result.Status = ExitStatus.Cancelled;
            }
            return result;
        }
        finally
        {
            if (closeContentMapperHost)
            {
                contentMapperHost.Close();
            }
        }
    }

    internal void recheckAllProjects(Context ctx, string project)
    {
        if (!graphGenerated || ctx.Err() != null)
        {
            return;
        }
        var (order, ok) = getBuildOrderFor(project);
        if (!ok)
        {
            return;
        }
        rangeTasks(order, (path, task) =>
        {
            if (ctx.Err() != null)
            {
                return;
            }
            task.resetStatus();
            task.resetConfig(this, path);
        });
        host.mTimes = new SyncMap<PathKey, DateTime>();
        resetCaches();
    }

    /// <summary>orchestrator.Clean() entrypoint for api</summary>
    public OrchestratorResult Clean(Context ctx, string project) => clean(ctx, project, false);

    /// <summary>orchestrator.CleanReferences() entrypoint for api</summary>
    public OrchestratorResult CleanReferences(Context ctx, string project) => clean(ctx, project, true);

    internal OrchestratorResult clean(Context ctx, string project, bool onlyReferences)
    {
        if (ctx.Err() != null)
        {
            return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.Cancelled } };
        }
        if (!graphGenerated)
        {
            GenerateGraph(ctx, null);
        }
        if (ctx.Err() != null)
        {
            return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.Cancelled } };
        }
        if ((errors?.Count ?? 0) != 0)
        {
            var errorResult = new OrchestratorResult
            {
                Result = new CommandLineResult { Status = ExitStatus.ProjectReferenceCycle_OutputsSkipped },
                Errors = errors,
            };
            errorResult.reportWithFilesToDelete(this, true);
            return errorResult;
        }

        var (order, ok) = getBuildOrderFor(project);
        if (!ok)
        {
            return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.InvalidProject_OutputsSkipped } };
        }
        if (onlyReferences)
        {
            order = order.GetRange(0, order.Count - 1);
        }

        var result = new OrchestratorResult();
        result.Statistics.Projects = order.Count;
        bool dry = opts.Command.BuildOptions.Dry.IsTrue();
        var reportDiagnostic = createDiagnosticReporter(null);
        foreach (var task in order)
        {
            if (ctx.Err() != null)
            {
                break;
            }
            if (task.resolved == null)
            {
                var diagnostic = AstUtil.NewCompilerDiagnostic(Diagnostics.File_0_not_found, task.config);
                reportDiagnostic(diagnostic);
                (result.Errors ??= []).Add(diagnostic);
                continue;
            }

            var inputs = new Set<PathKey>();
            foreach (var fileName in task.resolved.FileNames())
            {
                inputs.Add(caseSensitivity.PathKey(fileName.AsPath()));
            }
            var projectOutputs = task.resolved.GetOutputFileNames();
            bool deleted = false;
            foreach (var outputFile in projectOutputs)
            {
                if (ctx.Err() != null)
                {
                    break;
                }
                deleted = cleanProjectOutput(ctx, outputFile, inputs, dry, ref result.FilesToDelete, reportDiagnostic) || deleted;
            }
            deleted = cleanProjectOutput(ctx, task.resolved.GetBuildInfoFileName(), inputs, dry, ref result.FilesToDelete, reportDiagnostic) || deleted;
            if (deleted)
            {
                task.resetStatus();
                lock (task.buildInfoEntryMu)
                {
                    task.buildInfoEntry = null;
                }
            }
        }

        if (ctx.Err() != null)
        {
            result.Result.Status = ExitStatus.Cancelled;
        }
        else
        {
            result.reportWithFilesToDelete(this, dry);
        }
        return result;
    }

    internal (List<BuildTask> order, bool ok) getBuildOrderFor(string project)
    {
        if (project == "")
        {
            return (order ?? [], true);
        }

        var config = CoreUtil.ResolveConfigFileNameOfProjectReference(
            TsPathUtil.ToRootedPath(project, currentDirectory));
        if (!tasks.TryLoad(caseSensitivity.PathKey(config.AsPath()), out var target))
        {
            return (null, false);
        }

        var projects = new Set<PathKey>();
        void addProjectAndReferences(BuildTask task)
        {
            if (projects.Has(task.path))
            {
                return;
            }
            projects.Add(task.path);
            foreach (var upstream in task.upStream ?? [])
            {
                addProjectAndReferences(upstream.task);
            }
        }
        addProjectAndReferences(target);

        var result = new List<BuildTask>(projects.Len());
        foreach (var task in order ?? [])
        {
            if (projects.Has(task.path))
            {
                result.Add(task);
            }
        }
        return (result, true);
    }

    internal bool cleanProjectOutput(
        Context ctx,
        RootedFilePath outputFile,
        Set<PathKey> inputs,
        bool dry,
        ref List<RootedFilePath> filesToDelete,
        DiagnosticReporter reportDiagnostic)
    {
        if (ctx.Err() != null || outputFile.IsEmpty || inputs.Has(caseSensitivity.PathKey(outputFile.AsPath())) || !host.FS().FileExists(outputFile))
        {
            return false;
        }
        if (ctx.Err() != null)
        {
            return false;
        }
        (filesToDelete ??= []).Add(outputFile);
        if (dry)
        {
            return false;
        }
        var err = host.FS().Remove(outputFile.AsPath());
        if (err != null)
        {
            reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.Failed_to_delete_file_0, outputFile));
            return false;
        }
        return true;
    }

    public void Watch(Context ctx)
    {
        wm.Lock();
        try
        {
            if (opts.Testing == null)
            {
                var (value, _) = opts.Sys.GetEnvironmentVariable("TS_WATCH_DEBUG");
                if (!string.IsNullOrEmpty(value))
                {
                    wm.DebugLog = opts.Sys.Writer();
                }
                wm.EnsureDefaultBackend();
            }

            updateWatch();
            var desiredDirs = computeDesiredWatches();
            var err = wm.ReconcileWatches(desiredDirs);
            if (err != null)
            {
                opts.Sys.Writer().Write(GoErrors.Error(err) + "\n");
                wm.ForceOverflow();
            }
            resetCaches();
        }
        finally
        {
            wm.Unlock();
        }

        if (opts.Testing == null)
        {
            wm.RunLoop(ctx, DoCycle);
        }
    }

    internal void updateWatch()
    {
        var oldCache = host.mTimes;
        host.mTimes = new SyncMap<PathKey, DateTime>();
        rangeTask((path, task) => task.updateWatch(this, oldCache));
    }

    internal void resetCaches()
    {
        // Clean out all the caches
        var cachesVfs = (CachedFS)host.innerHost.FS();
        cachesVfs.ClearCache();
        host.extendedConfigCache = new TsSharp.Execute.Tsc.ExtendedConfigCache();
        host.sourceFiles.reset();
        host.configTimes = new SyncMap<PathKey, TimeSpan>();
    }

    internal void checkTasksForEventChanges(Dictionary<RootedPath, EventKind> changedPaths, ref bool needsConfigUpdate, ref bool needsUpdate)
    {
        var normalizedPaths = new Dictionary<PathKey, EventKind>(changedPaths.Count);
        foreach (var (eventPath, kind) in changedPaths)
        {
            normalizedPaths[caseSensitivity.PathKey(eventPath)] = kind;
        }

        for (int i = 0; i < (order?.Count ?? 0); i++)
        {
            var task = order[i];
            var path = task.path;

            if (normalizedPaths.ContainsKey(path))
            {
                task.resetConfig(this, path);
                needsConfigUpdate = true;
                needsUpdate = true;
                continue;
            }

            if (task.resolved == null)
            {
                continue;
            }

            bool configChanged = false;
            foreach (var file in task.resolved.ExtendedSourceFiles() ?? [])
            {
                var fp = caseSensitivity.PathKey(file.AsPath());
                if (normalizedPaths.ContainsKey(fp))
                {
                    task.resetConfig(this, path);
                    needsConfigUpdate = true;
                    needsUpdate = true;
                    configChanged = true;
                    break;
                }
            }
            if (configChanged)
            {
                continue;
            }
            foreach (var mapper in task.resolved.ContentMappers() ?? [])
            {
                if (mapper.PackageDirectory.IsEmpty || mapper.ContributionID != "")
                {
                    continue;
                }
                var manifestPath = caseSensitivity.PathKey(mapper.PackageDirectory.ResolveFile("package.json").AsPath());
                if (normalizedPaths.ContainsKey(manifestPath))
                {
                    task.resetConfig(this, path);
                    needsConfigUpdate = true;
                    needsUpdate = true;
                    configChanged = true;
                    break;
                }
            }
            if (configChanged)
            {
                continue;
            }

            bool rootChanged = false;
            if (task.contentMapperProject != null)
            {
                var (watchedFiles, err) = task.contentMapperProject.WatchedFiles();
                if (err != null)
                {
                    task.contentMapperProjectErr = err;
                    task.resetStatus();
                    needsUpdate = true;
                    rootChanged = true;
                }
                foreach (var fileName in watchedFiles ?? [])
                {
                    if (normalizedPaths.ContainsKey(caseSensitivity.PathKey(fileName.AsPath())))
                    {
                        task.refreshContentMapperProject(this);
                        task.resetStatus();
                        needsUpdate = true;
                        rootChanged = true;
                        break;
                    }
                }
            }
            var fileNames = task.resolved.FileNames();
            var roots = CollectionsUtil.NewSetWithSizeHint<PathKey>(fileNames.Length);
            foreach (var file in fileNames)
            {
                var fp = caseSensitivity.PathKey(file.AsPath());
                roots.Add(fp);
                if (!rootChanged)
                {
                    if (normalizedPaths.ContainsKey(fp))
                    {
                        task.resetStatus();
                        needsUpdate = true;
                        rootChanged = true;
                    }
                }
            }

            if (!rootChanged)
            {
                buildInfoEntry bi;
                lock (task.buildInfoEntryMu)
                {
                    bi = task.buildInfoEntry;
                }
                if (bi != null && bi.buildInfo != null)
                {
                    var buildInfoDir = bi.fileName.Directory();
                    foreach (var fileName in bi.buildInfo.FileNames ?? [])
                    {
                        var fp = caseSensitivity.PathKey(IncrementalUtil.ResolveBuildInfoFileName(fileName, buildInfoDir, host.DefaultLibraryPath()).AsPath());
                        if (roots.Has(fp))
                        {
                            continue;
                        }
                        if (normalizedPaths.ContainsKey(fp))
                        {
                            task.resetStatus();
                            needsUpdate = true;
                            break;
                        }
                    }
                    foreach (var packageJson in bi.buildInfo.GetPackageJsons(buildInfoDir))
                    {
                        if (packageJsonLookupChanged(packageJson, normalizedPaths))
                        {
                            task.resetStatus();
                            needsUpdate = true;
                            break;
                        }
                    }
                    foreach (var packageJson in bi.buildInfo.GetMissingPackageJsons(buildInfoDir))
                    {
                        if (packageJsonLookupChanged(packageJson, normalizedPaths))
                        {
                            task.resetStatus();
                            needsUpdate = true;
                            break;
                        }
                    }
                }
                foreach (var packageJson in task.packageJsons ?? [])
                {
                    if (packageJsonLookupChanged(packageJson, normalizedPaths))
                    {
                        task.resetStatus();
                        needsUpdate = true;
                        break;
                    }
                }
            }

            task.built = new GoDoneChan();
            task.done = new GoDoneChan();

            var newConfig = task.resolved.ReloadFileNamesOfParsedCommandLine(host.FS());
            if (!task.resolved.FileNames().AsSpan().SequenceEqual(newConfig.FileNames()))
            {
                host.resolvedReferences.store(path, newConfig);
                task.resolved = newConfig;
                task.resetStatus();
                needsUpdate = true;
            }
        }

        if (!needsUpdate)
        {
            foreach (var (eventPath, _) in changedPaths)
            {
                if (host.FS().DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(eventPath)))
                {
                    if (wm.IsPathUnderWatch(eventPath))
                    {
                        rangeTask((path, task) =>
                        {
                            task.resetStatus();
                            task.built = new GoDoneChan();
                            task.done = new GoDoneChan();
                        });
                        needsUpdate = true;
                        break;
                    }
                }
            }
        }
    }

    internal bool packageJsonLookupChanged(RootedFilePath packageJson, Dictionary<PathKey, EventKind> changedPaths)
    {
        var packageJsonPath = caseSensitivity.PathKey(packageJson.AsPath());
        if (changedPaths.ContainsKey(packageJsonPath))
        {
            return true;
        }
        foreach (var (changedPath, kind) in changedPaths)
        {
            if (kind == EventKind.EventDelete && changedPath.ContainsPath(packageJsonPath))
            {
                return true;
            }
        }
        return false;
    }

    internal Dictionary<RootedDirectoryPath, bool> computeDesiredWatches()
    {
        var desiredDirs = WatchManagerUtil.NewDirWatchSet(caseSensitivity);

        for (int i = 0; i < (order?.Count ?? 0); i++)
        {
            var task = order[i];

            // Watch config file directory
            var configDir = task.config.Directory();
            var realConfigDir = TsPathUtil.RootedDirectoryPathFromPath(host.FS().Realpath(configDir.AsPath()));
            desiredDirs.Set(realConfigDir, false);

            if (task.resolved == null)
            {
                continue;
            }

            // Extended config file directories
            foreach (var cfgPath in task.resolved.ExtendedSourceFiles() ?? [])
            {
                var realPath = host.FS().Realpath(cfgPath.AsPath());
                desiredDirs.Set(realPath.Directory(), false);
            }

            // Wildcard directories from tsconfig
            if (task.resolved.WildcardDirectories() is { } wildcardDirectories)
            {
                foreach (var (dir, recursive) in wildcardDirectories)
                {
                    var realDir = TsPathUtil.RootedDirectoryPathFromPath(host.FS().Realpath(dir.AsPath()));
                    desiredDirs.Set(realDir, recursive);
                }
            }

            // Input file directories not already covered
            foreach (var fileName in task.resolved.FileNames())
            {
                addProgramFileWatchDir(desiredDirs, fileName.Directory());
                foreach (var mapper in task.resolved.ContentMappers() ?? [])
                {
                    if (mapper.PackageDirectory.IsEmpty || mapper.ContributionID != "")
                    {
                        continue;
                    }
                    var dir = mapper.PackageDirectory;
                    if (!desiredDirs.Covered(dir) && WatchManagerUtil.CanWatchDirectory(dir))
                    {
                        desiredDirs.Set(dir, false);
                    }
                }
            }
            if (task.contentMapperProject != null)
            {
                var (watchedFiles, err) = task.contentMapperProject.WatchedFiles();
                if (err != null)
                {
                    task.contentMapperProjectErr = err;
                }
                foreach (var fileName in watchedFiles ?? [])
                {
                    var absPath = host.FS().Realpath(fileName.AsPath());
                    var dir = absPath.Directory();
                    if (!desiredDirs.Covered(dir) && WatchManagerUtil.CanWatchDirectory(dir))
                    {
                        desiredDirs.Set(dir, false);
                    }
                }
            }

            // Non-root dependency directories from buildinfo (e.g. node_modules .d.ts files).
            buildInfoEntry bi;
            lock (task.buildInfoEntryMu)
            {
                bi = task.buildInfoEntry;
            }
            if (bi != null && bi.buildInfo != null)
            {
                var buildInfoDir = bi.fileName.Directory();
                var roots = new Set<PathKey>();
                foreach (var fileName in task.resolved.FileNames())
                {
                    roots.Add(caseSensitivity.PathKey(fileName.AsPath()));
                }
                foreach (var fileName in bi.buildInfo.FileNames ?? [])
                {
                    var absPath = host.FS().Realpath(IncrementalUtil.ResolveBuildInfoFileName(fileName, buildInfoDir, host.DefaultLibraryPath()).AsPath());
                    var fp = caseSensitivity.PathKey(absPath);
                    if (roots.Has(fp))
                    {
                        continue;
                    }
                    addProgramFileWatchDir(desiredDirs, absPath.Directory());
                }
                foreach (var packageJson in bi.buildInfo.GetPackageJsons(buildInfoDir))
                {
                    addPackageJsonWatchDirs(desiredDirs, packageJson);
                }
                foreach (var packageJson in bi.buildInfo.GetMissingPackageJsons(buildInfoDir))
                {
                    addPackageJsonWatchDirs(desiredDirs, packageJson);
                }
            }
            foreach (var packageJson in task.packageJsons ?? [])
            {
                addPackageJsonWatchDirs(desiredDirs, packageJson);
            }
        }

        return wm.ResolveDesiredDirs(desiredDirs.Dirs());
    }

    internal void addWatchDir(DirWatchSet desiredDirs, RootedDirectoryPath dir)
    {
        if (!desiredDirs.Covered(dir) && WatchManagerUtil.CanWatchDirectory(dir))
        {
            desiredDirs.Set(dir, false);
        }
    }

    /// <summary>
    /// addProgramFileWatchDir watches the directory of a program file at any depth, unlike addWatchDir, which guards
    /// lookup locations against watching something as generic as / or /home.
    /// </summary>
    internal void addProgramFileWatchDir(DirWatchSet desiredDirs, RootedDirectoryPath dir)
    {
        if (!desiredDirs.Covered(dir))
        {
            desiredDirs.Set(dir, false);
        }
    }

    internal void addPackageJsonWatchDirs(DirWatchSet desiredDirs, RootedFilePath packageJson)
    {
        var dir = packageJson.Directory();
        var dirs = new List<RootedDirectoryPath> { dir };
        bool foundNodeModules = false;
        for (var current = dir; ;)
        {
            var parent = current.AsPath().Directory();
            if (parent.IsEmpty || parent == current)
            {
                break;
            }
            dirs.Add(parent);
            if (parent.BaseName() == "node_modules")
            {
                foundNodeModules = true;
                var grandparent = parent.AsPath().Directory();
                if (!grandparent.IsEmpty && grandparent != parent)
                {
                    dirs.Add(grandparent);
                }
                break;
            }
            current = parent;
        }

        if (!foundNodeModules)
        {
            addWatchDir(desiredDirs, dir);
            return;
        }
        foreach (var d in dirs)
        {
            addWatchDir(desiredDirs, d);
        }
    }

    public void DoCycle(Context ctx)
    {
        wm.Lock();
        try
        {
            if (ctx.Err() != null)
            {
                return;
            }

            var (changedPaths, overflow) = wm.DrainEvents();
            bool hasEvents = (changedPaths?.Count ?? 0) > 0 || overflow;

            if (!hasEvents)
            {
                wm.DebugLog?.Write("[watch] DoCycle: no events, skipping\n");
                return;
            }

            bool needsConfigUpdate = false;
            bool needsUpdate = false;

            if (overflow)
            {
                // Overflow: reset all tasks to force a full rebuild.
                rangeTask((path, task) =>
                {
                    task.resetConfig(this, path);
                    task.built = new GoDoneChan();
                    task.done = new GoDoneChan();
                });
                needsConfigUpdate = true;
                needsUpdate = true;
            }
            else
            {
                // Event-driven: check only tasks affected by changed paths
                checkTasksForEventChanges(changedPaths, ref needsConfigUpdate, ref needsUpdate);
            }

            if (!needsUpdate)
            {
                resetCaches();
                return;
            }

            watchStatusReporter(AstUtil.NewCompilerDiagnostic(Diagnostics.File_change_detected_Starting_incremental_compilation));
            if (needsConfigUpdate)
            {
                // Generate new tasks
                GenerateGraphReusingOldTasks(ctx);
            }
            if (ctx.Err() != null)
            {
                return;
            }

            buildOrClean(ctx);
            if (ctx.Err() != null)
            {
                return;
            }
            updateWatch();
            var desiredDirs = computeDesiredWatches();
            var err = wm.ReconcileWatches(desiredDirs);
            if (err != null)
            {
                opts.Sys.Writer().Write(GoErrors.Error(err) + "\n");
                // Mark overflow so the next event triggers a full rebuild
                wm.ForceOverflow();
            }
            resetCaches();
        }
        finally
        {
            wm.Unlock();
        }
    }

    internal CommandLineResult buildOrClean(Context ctx) => buildOrCleanOrder(ctx, order ?? []).Result;

    internal OrchestratorResult buildOrCleanOrder(Context ctx, List<BuildTask> order)
    {
        if (ctx.Err() != null)
        {
            return new OrchestratorResult { Result = new CommandLineResult { Status = ExitStatus.Cancelled } };
        }
        if (!opts.Command.BuildOptions.Clean.IsTrue() && opts.Command.BuildOptions.Verbose.IsTrue())
        {
            var sb = new StringBuilder();
            foreach (var task in order)
            {
                sb.Append("\r\n    * ").Append(relativeFileName(task.config));
            }
            createBuilderStatusReporter(null)(AstUtil.NewCompilerDiagnostic(
                Diagnostics.Projects_in_this_build_Colon_0,
                sb.ToString()));
        }
        var buildResult = new OrchestratorResult();
        if ((errors?.Count ?? 0) == 0)
        {
            buildResult.Statistics.Projects = order.Count;
            var scheduleOrder = this.scheduleOrder;
            if (order.Count != (this.order?.Count ?? 0))
            {
                scheduleOrder = computeScheduleOrder(ctx, order);
            }
            if (ctx.Err() != null)
            {
                buildResult.Result.Status = ExitStatus.Cancelled;
                return buildResult;
            }
            // Builders pick up selected projects in dependency-depth order; reporting preserves the selected build order.
            var reported = new GoDoneChan();
            GoRoutine.Go(() =>
            {
                try
                {
                    foreach (var task in order)
                    {
                        task.built.Wait();
                        if (ctx.Err() == null)
                        {
                            task.report(this, task.path, buildResult);
                        }
                        else
                        {
                            task.result = null;
                        }
                    }
                }
                finally
                {
                    reported.Close();
                }
            });
            buildTasks(ctx, scheduleOrder);
            reported.Wait();
        }
        else
        {
            // Circularity errors prevent any project from being built
            buildResult.Result.Status = ExitStatus.ProjectReferenceCycle_OutputsSkipped;
            var reportDiagnostic = createDiagnosticReporter(null);
            foreach (var err in errors)
            {
                reportDiagnostic(err);
            }
            buildResult.Errors = errors;
        }
        if (ctx.Err() != null)
        {
            buildResult.Result.Status = ExitStatus.Cancelled;
        }
        else
        {
            buildResult.report(this);
        }
        return buildResult;
    }

    internal void rangeTask(Action<PathKey, BuildTask> f) => rangeTasks(order ?? [], f);

    private int builderCount() =>
        opts.Command.CompilerOptions.SingleThreaded.IsTrue() ? 1 : opts.Command.BuildOptions.Builders ?? 4;

    /// <summary>
    /// Go: <c>rangeTasks(scheduleOrder, buildOrCleanProject)</c>. With several builders a project is started when its
    /// upstreams are done, instead of being picked up in order and blocking on them (see <see cref="ReadyScheduler"/>).
    /// </summary>
    private void buildTasks(Context ctx, List<BuildTask> scheduleOrder)
    {
        int builders = builderCount();
        if (builders == 1 || scheduleOrder.Count < 2 || opts.Command.BuildOptions.Clean.IsTrue())
        {
            rangeTasks(scheduleOrder, (path, task) => buildOrCleanProject(ctx, task, path));
            return;
        }
        var indices = new Dictionary<BuildTask, int>(scheduleOrder.Count, ReferenceEqualityComparer.Instance);
        var upstream = new int[scheduleOrder.Count][];
        var weights = new long[scheduleOrder.Count];
        var found = new HashSet<int>();
        for (int i = 0; i < upstream.Length; i++)
        {
            var task = scheduleOrder[i];
            foreach (var up in task.upStream ?? [])
            {
                // Always earlier: the order is sorted by dependency depth.
                if (indices.TryGetValue(up.task, out int index))
                {
                    found.Add(index);
                }
            }
            upstream[i] = [.. found];
            found.Clear();
            // File counts are known before anything is read, and rank the chains well enough.
            weights[i] = 1 + (task.resolved?.FileNames().Length ?? 0);
            indices.Add(task, i);
        }
        ReadyScheduler.Run(upstream, weights, builders, i => buildOrCleanProject(ctx, scheduleOrder[i], scheduleOrder[i].path));
    }

    internal void rangeTasks(List<BuildTask> order, Action<PathKey, BuildTask> f)
    {
        int numRoutines = builderCount();

        long currentTaskIndex = 0;
        (PathKey path, BuildTask task, bool ok) getNextTask()
        {
            int index = (int)(Interlocked.Increment(ref currentTaskIndex) - 1);
            if (index >= order.Count)
            {
                return (default, null, false);
            }
            var task = order[index];
            return (task.path, task, true);
        }
        void runTask()
        {
            for (var (path, task, ok) = getNextTask(); ok; (path, task, ok) = getNextTask())
            {
                f(path, task);
            }
        }

        if (numRoutines == 1)
        {
            runTask();
        }
        else
        {
            var wg = CoreUtil.NewWorkGroup(0);
            for (int i = 0; i < numRoutines; i++)
            {
                wg.Queue(runTask);
            }
            wg.RunAndWait();
        }
    }

    private int finishedTasks;

    internal void buildOrCleanProject(Context ctx, BuildTask task, PathKey path)
    {
        task.result = new taskResult();
        task.result.reportStatus = createBuilderStatusReporter(task);
        task.result.diagnosticReporter = createDiagnosticReporter(task);
        if (!opts.Command.BuildOptions.Clean.IsTrue())
        {
            task.buildProject(ctx, this, path);
        }
        else
        {
            task.cleanProject(ctx, this, path);
        }
        if (opts.Testing == null)
        {
            // The program is only needed by Testing.OnProgram at report time; drop it now so a task
            // that has finished but is not yet reported does not keep its program alive.
            task.result.program = null;
        }
        task.built.Close();
        if (Interlocked.Increment(ref finishedTasks) < tasks.Size()) // after the last one the process ends
        {
            task.gcProject?.Dispose();
        }
        task.gcProject = null;
    }

    internal TextWriter getWriter(BuildTask task)
    {
        if (task == null)
        {
            return opts.Sys.Writer();
        }
        return task.result.builder;
    }

    internal DiagnosticReporter createBuilderStatusReporter(BuildTask task) =>
        TscUtil.CreateBuilderStatusReporter(opts.Sys, getWriter(task), opts.Command.Locale(), opts.Command.CompilerOptions, opts.Testing);

    internal DiagnosticReporter createDiagnosticReporter(BuildTask task) =>
        TscUtil.CreateDiagnosticReporter(opts.Sys, getWriter(task), opts.Command.Locale(), opts.Command.CompilerOptions);
}

public static partial class BuildUtil
{
    public static Orchestrator NewOrchestrator(Options opts)
    {
        var currentDirectory = opts.Sys.GetCurrentDirectory();
        var caseSensitivity = opts.Sys.FS().CaseSensitivity();
        var wm = WatchManagerUtil.NewWatchManager(opts.Sys.Writer(), opts.Sys.FS().DirectoryExists, caseSensitivity);
        var orchestrator = new Orchestrator
        {
            opts = opts,
            currentDirectory = currentDirectory,
            caseSensitivity = caseSensitivity,
            tasks = new SyncMap<PathKey, BuildTask>(),
            wm = wm,
        };
        orchestrator.host = new buildHost
        {
            orchestrator = orchestrator,
            innerHost = CompilerUtil.NewCachedFSCompilerHost(
                orchestrator.opts.Sys.FS(),
                orchestrator.opts.Sys.DefaultLibraryPath(),
                null,
                null,
                null),
            mTimes = new SyncMap<PathKey, DateTime>(),
        };
        if (opts.Command.CompilerOptions.Watch.IsTrue())
        {
            orchestrator.watchStatusReporter = TscUtil.CreateWatchStatusReporter(opts.Sys, opts.Command.Locale(), opts.Command.CompilerOptions, opts.Testing);
            if (opts.Testing is CommandLineTestingWithWatchBackend t)
            {
                wm.SetBackend(t.WatchBackend());
            }
        }
        else
        {
            orchestrator.errorSummaryReporter = TscUtil.CreateReportErrorSummary(opts.Sys, opts.Command.Locale(), opts.Command.CompilerOptions);
        }
        return orchestrator;
    }
}

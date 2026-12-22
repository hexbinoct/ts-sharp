// Ported from TypeScript v7.1.2: tsc/internal/execute/watcher.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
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
using TsSharp.OutputPathing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.CachedVfs;
using TsSharp.Vfs.TrackingVfs;
using CompilerProgram = TsSharp.Compiling.Program;
using IncrementalProgram = TsSharp.Execute.Incremental.Program;

namespace TsSharp.Execute;

/// <summary>Go: <c>cachedSourceFile</c>.</summary>
internal sealed class cachedSourceFile
{
    internal SourceFile file;
    internal DateTime modTime;
}

/// <summary>Go: <c>watchCompilerHost</c> (embeds compiler.CompilerHost).</summary>
internal sealed class watchCompilerHost : CompilerHost
{
    internal CompilerHost CompilerHost;
    internal SyncMap<PathKey, cachedSourceFile> cache;

    public IFS FS() => CompilerHost.FS();

    public RootedDirectoryPath DefaultLibraryPath() => CompilerHost.DefaultLibraryPath();

    public void Trace(Message msg, params object[] args) => CompilerHost.Trace(msg, args);

    public (SourceFiles files, Exception err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper) =>
        CompilerHost.GetContentMappedSourceFiles(parseOptions, mapper);

    public Project ContentMapperProject() => CompilerHost.ContentMapperProject();

    public ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path) => CompilerHost.GetResolvedProjectReference(fileName, path);

    public SourceFile GetSourceFile(SourceFileParseOptions opts)
    {
        var info = CompilerHost.FS().Stat(opts.FileName.AsPath());

        if (cache.TryLoad(opts.PathKey, out var cached))
        {
            if (info != null && info.ModTime == cached.modTime)
            {
                return cached.file;
            }
        }

        var file = CompilerHost.GetSourceFile(opts);
        if (file != null)
        {
            if (info != null)
            {
                cache.Store(opts.PathKey, new cachedSourceFile
                {
                    file = file,
                    modTime = info.ModTime,
                });
            }
        }
        else
        {
            cache.Delete(opts.PathKey);
        }
        return file;
    }
}

/// <summary>Go: <c>execute.Watcher</c>.</summary>
public sealed class Watcher : IWatcher
{
    internal ISystem sys;
    internal RootedFilePath configFileName;
    internal ParsedCommandLine config;
    internal CompilerOptions compilerOptionsFromCommandLine;
    internal OrderedMap<string, object> commandLineRaw;
    internal DiagnosticReporter reportDiagnostic;
    internal DiagnosticsReporter reportErrorSummary;
    internal DiagnosticReporter reportWatchStatus;
    internal ICommandLineTesting testing;

    // contentMapperHost transforms content-mapped files; it is created once per watch session (when
    // enabled) and reused across cycles. It closes itself when the session context is cancelled (see
    // contentmapper.New).
    internal TsSharp.ContentMapping.Host contentMapperHost;
    internal Project contentMapperProject;

    internal IncrementalProgram program;
    internal TsSharp.Execute.Tsc.ExtendedConfigCache extendedConfigCache;
    internal bool configModified;
    internal bool configHasErrors;
    internal List<RootedFilePath> configFilePaths;

    internal SyncMap<PathKey, cachedSourceFile> sourceFileCache;

    internal WatchManager wm;
    internal Set<PathKey> seenFiles; // all build dependencies (for event filtering)
    internal readonly Set<PathKey> seenDirectories = new();
    internal readonly SyncMap<PathKey, PathKey> emittedFiles = new(); // output → source; empty source for build info
    internal Dictionary<RootedFilePath, DateTime> configMtimes;
    internal bool watchSetDirty;
    // forceFullRebuild records a reason that requires a full NewProgram rebuild
    // (e.g. an event overflow, a mid-cycle watch failure, a newly appeared
    // project file, or a changed non-source dependency). Unlike watchSetDirty,
    // which is only raised to recheck wildcard roots and may be cleared once the
    // file set is confirmed unchanged, this flag is preserved until a full
    // rebuild actually runs so the single-file fast path cannot silently reuse a
    // stale program.
    internal bool forceFullRebuild;
    internal bool programReady;

    // Test-only observability of which build path was taken.
    internal int fastPathBuilds;
    internal int fullBuilds;

    internal void start(Context ctx)
    {
        contentMapperHost = TscUtil.NewContentMapperHost(ctx, sys, config.CompilerOptions());
        bool closeContentMapperHost = contentMapperHost != null && testing == null;
        try
        {
            replaceContentMapperProject(config);
            wm.Lock();
            try
            {
                extendedConfigCache = new TsSharp.Execute.Tsc.ExtendedConfigCache();
                var host = CompilerUtil.NewCompilerHost(
                    sys.FS(),
                    sys.DefaultLibraryPath(),
                    extendedConfigCache,
                    ExecuteUtil.getTraceFromSys(sys, config.Locale(), testing),
                    contentMapperProject);
                program = IncrementalUtil.ReadBuildInfoProgram(config, IncrementalUtil.NewBuildInfoReader(host), host);

                if (!configFileName.IsEmpty)
                {
                    configFilePaths = [configFileName, .. config.ExtendedSourceFiles() ?? []];
                }

                var (value, _) = sys.GetEnvironmentVariable("TS_WATCH_DEBUG");
                if (!string.IsNullOrEmpty(value))
                {
                    wm.DebugLog = sys.Writer();
                }

                if (testing == null)
                {
                    wm.EnsureDefaultBackend();
                }

                reportWatchStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.Starting_compilation_in_watch_mode));
                watchSetDirty = true;
                var err = doBuild(ctx);
                if (err != null)
                {
                    wm.ForceOverflow();
                }
            }
            finally
            {
                wm.Unlock();
            }

            if (testing == null)
            {
                // The content mapper host closes itself when ctx is cancelled (see contentmapper.New).
                wm.RunLoop(ctx, DoCycle);
            }
        }
        finally
        {
            if (closeContentMapperHost)
            {
                contentMapperHost.Close();
            }
        }
    }

    internal void replaceContentMapperProject(ParsedCommandLine config)
    {
        if (contentMapperHost == null)
        {
            return;
        }
        var project = contentMapperHost.Project(new ProjectSpec
        {
            ConfigFileName = config.ConfigName(),
            Mappers = config.ContentMappers(),
            CompilerOptions = config.CompilerOptions(),
        });
        contentMapperProject?.Close();
        contentMapperProject = project;
    }

    internal RootedFilePath[] contentMapperWatchedFiles()
    {
        var files = new List<RootedFilePath>();
        foreach (var mapper in config.ContentMappers() ?? [])
        {
            if (!mapper.PackageDirectory.IsEmpty && mapper.ContributionID == "")
            {
                files.Add(mapper.PackageDirectory.ResolveFile("package.json"));
            }
        }
        if (contentMapperProject != null)
        {
            var (dynamicFiles, err) = contentMapperProject.WatchedFiles();
            if (err != null)
            {
                reportDiagnostic(CompilerUtil.ContentMapperProjectDiagnostic(err));
                return files.ToArray();
            }
            files.AddRange(dynamicFiles ?? []);
        }
        var sorted = files.ToArray();
        GoSort.SortFunc<RootedFilePath>(sorted, static (a, b) => a.Compare(b));
        // Go: slices.Compact
        var compacted = new List<RootedFilePath>(sorted.Length);
        foreach (var file in sorted)
        {
            if (compacted.Count == 0 || compacted[^1] != file)
            {
                compacted.Add(file);
            }
        }
        return compacted.ToArray();
    }

    internal Dictionary<RootedDirectoryPath, bool> computeDesiredWatches(RootedPath[] seenFilePaths)
    {
        var desiredDirs = new Dictionary<RootedDirectoryPath, bool>(); // dir → recursive

        // Wildcard directories from tsconfig (recursive or non-recursive)
        if (config.ConfigFile != null && config.WildcardDirectories() is { } wildcardDirectories)
        {
            foreach (var (dir, recursive) in wildcardDirectories)
            {
                var realDir = TsPathUtil.RootedDirectoryPathFromPath(sys.FS().Realpath(dir.AsPath()));
                desiredDirs[realDir] = recursive;
            }
        }

        // For no-config CLI mode, ensure CWD is watched
        if (config.ConfigFile == null && desiredDirs.Count == 0)
        {
            var dir = TsPathUtil.RootedDirectoryPathFromPath(sys.FS().Realpath(config.BaseDirectory().AsPath()));
            desiredDirs[dir] = false;
        }

        // Config file parent directories as non-recursive watches
        foreach (var cfgPath in configFilePaths ?? [])
        {
            var realPath = sys.FS().Realpath(cfgPath.AsPath());
            var dir = realPath.Directory();
            desiredDirs.TryAdd(dir, false);
        }

        // For no-config CLI mode, also watch the CLI-specified files' directories
        if (config.ConfigFile == null)
        {
            foreach (var fileName in config.FileNames())
            {
                var realPath = sys.FS().Realpath(fileName.AsPath());
                var dir = realPath.Directory();
                desiredDirs.TryAdd(dir, false);
            }
        }

        // Add parent directories for seen files not covered by existing dir watches.
        // Resolve ancestor fallbacks first so coverage checks use final dirs.
        var resolvedDirs = wm.ResolveDesiredDirs(desiredDirs);

        var coverage = WatchManagerUtil.NewDirWatchSet(caseSensitivity());
        foreach (var (dir, recursive) in resolvedDirs)
        {
            coverage.Set(dir, recursive);
        }
        var programFiles = program.GetProgram().FilesByPath();
        var caseSensitivityValue = caseSensitivity();
        var rootFiles = new Set<PathKey>();
        foreach (var fileName in config.FileNames())
        {
            rootFiles.Add(caseSensitivityValue.PathKey(fileName.AsPath()));
        }
        foreach (var filePath in seenFilePaths)
        {
            var dir = filePath.Directory();
            if (coverage.Covered(dir))
            {
                continue;
            }
            // Seen files mix program files with lookup locations. Only lookups keep the depth check, so an imported
            // file outside the tsconfig directory (say /shared next to /app) is still watched. A root file is not in
            // the program while it is missing, but its directory stays watched so that recreating it rebuilds.
            var p = caseSensitivityValue.PathKey(filePath);
            bool isProgramFile = programFiles.ContainsKey(p);
            if (isProgramFile || rootFiles.Has(p) || WatchManagerUtil.CanWatchDirectory(dir))
            {
                coverage.Set(dir, false);
            }
        }

        // Re-resolve in case newly added dirs don't exist
        return wm.ResolveDesiredDirs(coverage.Dirs());
    }

    internal Exception reconcileWatches(RootedPath[] seenFilePaths)
    {
        var desiredDirs = computeDesiredWatches(seenFilePaths);
        return wm.ReconcileWatches(desiredDirs);
    }

    internal CaseSensitivity caseSensitivity() => sys.FS().CaseSensitivity();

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

            if (recheckTsConfig(contentMapperManifestChanged(changedPaths)))
            {
                return;
            }

            if (hasEvents && !overflow && !configModified)
            {
                // Filter fswatch events against known dependencies
                int eventCount = changedPaths.Count;
                filterRelevantChanges(changedPaths);
                if (changedPaths.Count > 0)
                {
                    evictChangedSourceFiles(changedPaths);
                    var caseSensitivityValue = sys.FS().CaseSensitivity();
                    var programFiles = program.GetProgram().FilesByPath();
                    var contentMapperWatchedFileKeys = new Set<PathKey>();
                    foreach (var fileName in contentMapperWatchedFiles())
                    {
                        contentMapperWatchedFileKeys.Add(caseSensitivityValue.PathKey(fileName.AsPath()));
                    }
                    bool contentMapperConfigChanged = false;
                    foreach (var (eventPath, kind) in changedPaths)
                    {
                        if (isDirectoryChange(eventPath))
                        {
                            // A watched directory changed: the wildcard file set may have
                            // changed, so reload file names on the next build.
                            watchSetDirty = true;
                            if (kind == EventKind.EventDelete || seenDirectories.Has(caseSensitivity().PathKey(eventPath)))
                            {
                                forceFullRebuild = true;
                            }
                            continue;
                        }
                        var p = caseSensitivity().PathKey(eventPath);
                        if (contentMapperWatchedFileKeys.Has(p))
                        {
                            contentMapperConfigChanged = true;
                            forceFullRebuild = true;
                        }
                        if (config.ConfigFile != null && config.PossiblyMatchesFileName(TsPathUtil.RootedFilePathFromPath(eventPath)))
                        {
                            if (!seenFiles.Has(p))
                            {
                                // A file that matches the project but was not previously
                                // seen appeared: a structural change that requires a full
                                // rebuild, not the single-file fast path.
                                watchSetDirty = true;
                                forceFullRebuild = true;
                                continue;
                            }
                        }
                        programFiles.TryGetValue(p, out var sourceFile);
                        if (sourceFile != null && sourceFile.ContentMapper() != "")
                        {
                            // Canonical mapped files must be transformed again, and supplemental paths are failed
                            // physical lookups reserved for virtual files. Neither can use single-file AST reuse.
                            forceFullRebuild = true;
                        }
                        else if (!programFiles.ContainsKey(p) && seenFiles.Has(p))
                        {
                            // A non-source build dependency changed. Such dependencies
                            // (e.g. package.json or a previously-missing module path) are
                            // tracked in seenFiles but are not program source files, so a
                            // missing sourceFileCache entry would not account for them.
                            // Module resolution may now differ, so the single-file fast
                            // path is unsafe; force a full rebuild.
                            forceFullRebuild = true;
                        }
                    }
                    if (contentMapperConfigChanged && contentMapperProject != null)
                    {
                        var err = contentMapperProject.Refresh();
                        if (err != null)
                        {
                            reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_process_could_not_be_started_or_initialized));
                            return;
                        }
                    }
                }
                else
                {
                    wm.DebugLog?.Write("[watch] DoCycle: " + eventCount + " event(s) not relevant to compilation, skipping rebuild\n");
                    testing?.OnProgram(program);
                    return;
                }
            }
            else if (overflow)
            {
                // Overflow: evict the entire source file cache and force a full rebuild.
                // The fast path must not run here: after clearing the cache a one-file
                // program would present exactly one cache miss and be misread as a
                // single-file content edit, silently reusing a stale (e.g. unresolved
                // import) program instead of rediscovering the file graph.
                sourceFileCache = new SyncMap<PathKey, cachedSourceFile>();
                watchSetDirty = true;
                forceFullRebuild = true;
            }
            else if (!hasEvents && !configModified)
            {
                // No events and no config change
                wm.DebugLog?.Write("[watch] DoCycle: no events, skipping\n");
                testing?.OnProgram(program);
                return;
            }

            reportWatchStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.File_change_detected_Starting_incremental_compilation));
            var buildErr = doBuild(ctx);
            if (buildErr != null)
            {
                // Mid-cycle watch failure; force a full rebuild on the next event
                wm.ForceOverflow();
            }
        }
        finally
        {
            wm.Unlock();
        }
    }

    internal void filterRelevantChanges(Dictionary<RootedPath, EventKind> changedPaths)
    {
        var caseSensitivityValue = sys.FS().CaseSensitivity();
        var supportedExtensions = TsOptionsUtil.GetSupportedExtensionsWithJsonIfResolveJsonModule(
            config.CompilerOptions(),
            TsOptionsUtil.GetSupportedExtensions(config.CompilerOptions(), config.ContentMapperExtensions()));
        if (!caseSensitivityValue.IsCaseSensitive())
        {
            var canonical = new string[supportedExtensions.Length][];
            for (int i = 0; i < supportedExtensions.Length; i++)
            {
                var extensions = supportedExtensions[i];
                canonical[i] = new string[extensions.Length];
                for (int j = 0; j < extensions.Length; j++)
                {
                    canonical[i][j] = caseSensitivityValue.Canonicalize(extensions[j]);
                }
            }
            supportedExtensions = canonical;
        }
        var contentMapperWatchedFileKeys = new Set<PathKey>();
        foreach (var fileName in contentMapperWatchedFiles())
        {
            contentMapperWatchedFileKeys.Add(caseSensitivityValue.PathKey(fileName.AsPath()));
        }
        var eventPaths = new List<RootedPath>(changedPaths.Keys);
        foreach (var eventPath in eventPaths)
        {
            var p = caseSensitivityValue.PathKey(eventPath);
            if (contentMapperWatchedFileKeys.Has(p) || seenFiles.Has(p))
            {
                continue;
            }
            if (isDirectoryChange(eventPath))
            {
                if (wm.IsPathUnderWatch(eventPath) &&
                    (seenDirectories.Has(p) || !config.IsExcludedDirectory(TsPathUtil.RootedDirectoryPathFromPath(eventPath))))
                {
                    continue;
                }
            }
            else if (!emittedFiles.TryLoad(p, out _) &&
                containsExtension(supportedExtensions, p) &&
                config.ConfigFile != null &&
                config.PossiblyMatchesFileName(TsPathUtil.RootedFilePathFromPath(eventPath)))
            {
                continue;
            }
            changedPaths.Remove(eventPath);
        }

        static bool containsExtension(string[][] supportedExtensions, PathKey p)
        {
            foreach (var extensions in supportedExtensions)
            {
                if (p.ExtensionIsOneOf(extensions))
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal bool isDirectoryChange(RootedPath path)
    {
        if (sys.FS().DirectoryExists(TsPathUtil.RootedDirectoryPathFromPath(path)))
        {
            return true;
        }
        // Events do not distinguish files from directories. A former directory may
        // now be absent or a file after a coalesced update, but its dependencies
        // must still invalidate the file set and module resolutions.
        return seenDirectories.Has(caseSensitivity().PathKey(path));
    }

    internal Exception doBuild(Context ctx)
    {
        var ctxErr = ctx.Err();
        if (ctxErr != null)
        {
            return ctxErr;
        }
        if (configModified)
        {
            sourceFileCache = new SyncMap<PathKey, cachedSourceFile>();
            watchSetDirty = true;
        }

        bool reloadedFileNames = false;
        if (watchSetDirty)
        {
            if (config.ConfigFile != null && (config.WildcardDirectories()?.Count ?? 0) > 0)
            {
                var newConfig = config.ReloadFileNamesOfParsedCommandLine(sys.FS());
                reloadedFileNames = true;
                if (!config.FileNames().AsSpan().SequenceEqual(newConfig.FileNames()))
                {
                    config = newConfig;
                }
                else
                {
                    watchSetDirty = false;
                    config = newConfig;
                }
            }
            else if (!configModified)
            {
                watchSetDirty = false;
            }
        }

        if (program != null && programReady && !configModified && !watchSetDirty && !forceFullRebuild)
        {
            var fastCached = CachedFS.From(sys.FS());
            var fastInnerHost = CompilerUtil.NewCompilerHost(
                fastCached,
                sys.DefaultLibraryPath(),
                extendedConfigCache,
                ExecuteUtil.getTraceFromSys(sys, config.Locale(), testing),
                contentMapperProject);
            var fastHost = new watchCompilerHost { CompilerHost = fastInnerHost, cache = sourceFileCache };

            if (tryUpdateProgram(fastHost))
            {
                fastPathBuilds++;
                var fastResult = compileAndEmit(ctx);
                fastCached.DisableAndClearCache();
                var err = ctx.Err();
                if (err != null)
                {
                    return err;
                }

                storeConfigMtimes();
                configModified = false;

                reportErrorCount(fastResult.Diagnostics?.Length ?? 0);
                testing?.OnProgram(program);
                return null;
            }
            fastCached.DisableAndClearCache();
        }

        var cached = CachedFS.From(sys.FS());
        var tfs = new TrackingFS(cached);
        var innerHost = CompilerUtil.NewCompilerHost(
            tfs,
            sys.DefaultLibraryPath(),
            extendedConfigCache,
            ExecuteUtil.getTraceFromSys(sys, config.Locale(), testing),
            contentMapperProject);
        var host = new watchCompilerHost { CompilerHost = innerHost, cache = sourceFileCache };

        if (config.ConfigFile != null)
        {
            if (config.WildcardDirectories() is { } wildcardDirectories)
            {
                foreach (var (dir, _) in wildcardDirectories)
                {
                    tfs.SeenFiles.Add(dir.AsPath());
                }
            }
            if (!reloadedFileNames && !watchSetDirty && (config.WildcardDirectories()?.Count ?? 0) > 0)
            {
                config = config.ReloadFileNamesOfParsedCommandLine(sys.FS());
            }
        }
        foreach (var path in configFilePaths ?? [])
        {
            tfs.SeenFiles.Add(path.AsPath());
        }
        foreach (var path in contentMapperWatchedFiles())
        {
            tfs.SeenFiles.Add(path.AsPath());
        }

        var (newProgram, programErr) = CompilerUtil.NewProgram(ctx, new ProgramOptions
        {
            Config = config,
            Host = host,
        });
        if (programErr != null)
        {
            cached.DisableAndClearCache();
            return programErr;
        }
        program = IncrementalUtil.NewProgram(newProgram, program, null, sys.Now, testing != null);
        if (!programReady)
        {
            program.ForEachEmittedDeclarationFile((output, sourceFile) =>
            {
                // Restored emit signatures confirm prior emission. Do not track these
                // output probes as input dependencies.
                if (sys.FS().FileExists(output))
                {
                    emittedFiles.Store(caseSensitivity().PathKey(output.AsPath()), sourceFile.PathKey());
                }
            });
        }
        programReady = true;
        fullBuilds++;

        var result = compileAndEmit(ctx);
        cached.DisableAndClearCache();
        var cerr = ctx.Err();
        if (cerr != null)
        {
            return cerr;
        }

        var caseSensitivityValue = sys.FS().CaseSensitivity();
        var seenSlice = tfs.SeenFiles.ToSlice();
        seenFiles = CollectionsUtil.NewSetWithSizeHint<PathKey>(seenSlice.Length);
        seenDirectories.Clear();
        foreach (var p in seenSlice)
        {
            var path = caseSensitivityValue.PathKey(p);
            seenFiles.Add(path);
            for (var dir = path.Parent(); ; dir = dir.Parent())
            {
                if (!seenDirectories.AddIfAbsent(dir))
                {
                    break;
                }
            }
        }

        storeConfigMtimes();

        var rerr = reconcileWatches(seenSlice);
        if (rerr != null)
        {
            sys.Writer().Write(GoErrors.Error(rerr) + "\n");
            return rerr;
        }
        watchSetDirty = false;
        configModified = false;
        forceFullRebuild = false;

        var programFiles = program.GetProgram().FilesByPath();
        sourceFileCache.Range((path, _) =>
        {
            if (!programFiles.ContainsKey(path))
            {
                sourceFileCache.Delete(path);
            }
            return true;
        });

        reportErrorCount(result.Diagnostics?.Length ?? 0);

        testing?.OnProgram(program);
        return null;
    }

    // Go: inline in doBuild (twice).
    private void storeConfigMtimes()
    {
        configMtimes = new Dictionary<RootedFilePath, DateTime>(configFilePaths?.Count ?? 0);
        foreach (var cfgPath in configFilePaths ?? [])
        {
            var s = sys.FS().Stat(cfgPath.AsPath());
            if (s != null)
            {
                configMtimes[cfgPath] = s.ModTime;
            }
        }
    }

    // Go: inline in doBuild and parseConfigFile.
    private void reportErrorCount(int errorCount)
    {
        if (errorCount == 1)
        {
            reportWatchStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.Found_1_error_Watching_for_file_changes));
        }
        else
        {
            reportWatchStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.Found_0_errors_Watching_for_file_changes, errorCount));
        }
    }

    internal bool tryUpdateProgram(watchCompilerHost host)
    {
        var oldProgram = program.GetProgram();

        PathKey changedPath = default;
        int changedCount = 0;
        foreach (var (path, file) in oldProgram.FilesByPath())
        {
            if (file.ContentMapper() != "")
            {
                continue;
            }
            if (!sourceFileCache.TryLoad(path, out _))
            {
                changedPath = path;
                changedCount++;
                if (changedCount > 1)
                {
                    return false;
                }
            }
        }
        if (changedCount == 0)
        {
            return false;
        }

        if (oldProgram.FilesByPath().TryGetValue(changedPath, out var oldFile) && oldFile != null)
        {
            var newFile = host.GetSourceFile(oldFile.ParseOptions());
            if (newFile != null)
            {
                if (!ExecuteUtil.equalJSXImplicitImport(oldProgram.Options(), oldFile, newFile))
                {
                    return false;
                }
            }
        }

        var (newProgram, _, reused) = oldProgram.ReuseProgram(changedPath, host, null, null);
        if (reused)
        {
            program = IncrementalUtil.NewProgram(newProgram, program, null, sys.Now, testing != null);
        }
        return reused;
    }

    /// <summary>
    /// FastPathBuilds reports how many builds reused an existing program via the UpdateProgram single-file fast path.
    /// It is intended for tests that need to verify which build path was taken.
    /// </summary>
    public int FastPathBuilds() => fastPathBuilds;

    /// <summary>
    /// FullBuilds reports how many builds constructed a full program via NewProgram. It is intended for tests that need
    /// to verify which build path was taken.
    /// </summary>
    public int FullBuilds() => fullBuilds;

    internal void evictChangedSourceFiles(Dictionary<RootedPath, EventKind> changedPaths)
    {
        var caseSensitivityValue = sys.FS().CaseSensitivity();
        var changedDirectories = new Set<PathKey>();
        foreach (var (eventPath, _) in changedPaths)
        {
            var p = caseSensitivityValue.PathKey(eventPath);
            if (seenDirectories.Has(p))
            {
                changedDirectories.Add(p);
            }
            if (sourceFileCache.TryLoad(p, out _))
            {
                wm.DebugLog?.Write("[watch] evicting cached source file: " + p.AsString() + "\n");
                sourceFileCache.Delete(p);
            }
        }
        if (changedDirectories.Len() == 0)
        {
            return;
        }
        sourceFileCache.Range((path, _) =>
        {
            for (var dir = path.Parent(); ; dir = dir.Parent())
            {
                if (changedDirectories.Has(dir))
                {
                    sourceFileCache.Delete(path);
                    break;
                }
                if (dir == dir.Parent())
                {
                    break;
                }
            }
            return true;
        });
    }

    internal void pruneEmittedFiles(CompilerProgram program)
    {
        var caseSensitivityValue = caseSensitivity();
        var buildInfoPath = caseSensitivityValue.PathKey(config.GetBuildInfoFileName().AsPath());
        emittedFiles.Range((outputPath, sourcePath) =>
        {
            if (sourcePath.IsEmpty)
            {
                if (outputPath != buildInfoPath)
                {
                    emittedFiles.Delete(outputPath);
                }
                return true;
            }
            var sourceFile = program.GetSourceFileByPath(sourcePath);
            if (sourceFile == null || program.Options().NoEmit.IsTrue() || !program.SourceFileMayBeEmitted(sourceFile, false))
            {
                emittedFiles.Delete(outputPath);
                return true;
            }
            var paths = OutputPathsUtil.GetOutputPathsFor(sourceFile, program.Options(), program, default);
            ReadOnlySpan<RootedFilePath> candidates =
            [
                paths.JsFilePath(),
                paths.SourceMapFilePath(),
                paths.DeclarationFilePath(),
                paths.DeclarationMapPath(),
                paths.ExternalOutputFilePath(),
            ];
            bool found = false;
            foreach (var path in candidates)
            {
                if (!path.IsEmpty && caseSensitivityValue.PathKey(path.AsPath()) == outputPath)
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                emittedFiles.Delete(outputPath);
            }
            return true;
        });
    }

    internal CompileAndEmitResult compileAndEmit(Context ctx)
    {
        var program = this.program.GetProgram();
        pruneEmittedFiles(program);
        var caseSensitivityValue = caseSensitivity();
        return TscUtil.EmitFilesAndReportErrors(ctx, new EmitInput
        {
            Sys = sys,
            ProgramLike = this.program,
            Program = program,
            Config = config,
            ReportDiagnostic = reportDiagnostic,
            ReportErrorSummary = reportErrorSummary,
            Writer = sys.Writer(),
            CompileTimes = new CompileTimes(),
            Testing = testing,
            WriteFile = (fileName, text, data) =>
            {
                var err = program.Host().FS().WriteFile(fileName, text);
                if (err != null)
                {
                    return err;
                }
                PathKey sourcePath = default;
                if (data != null && data.SourceFile != null)
                {
                    sourcePath = data.SourceFile.PathKey();
                }
                emittedFiles.Store(caseSensitivityValue.PathKey(fileName.AsPath()), sourcePath);
                return null;
            },
        });
    }

    internal bool contentMapperManifestChanged(Dictionary<RootedPath, EventKind> changedPaths)
    {
        var caseSensitivityValue = caseSensitivity();
        HashSet<PathKey> changedPathKeys = null;
        foreach (var mapper in config.ContentMappers() ?? [])
        {
            if (mapper.PackageDirectory.IsEmpty || mapper.ContributionID != "")
            {
                continue;
            }
            if (changedPathKeys == null)
            {
                changedPathKeys = new HashSet<PathKey>(changedPaths?.Count ?? 0);
                foreach (var (path, _) in changedPaths ?? [])
                {
                    changedPathKeys.Add(caseSensitivityValue.PathKey(path));
                }
            }
            var manifestPath = mapper.PackageDirectory.ResolveFile("package.json");
            if (changedPathKeys.Contains(caseSensitivityValue.PathKey(manifestPath.AsPath())))
            {
                return true;
            }
        }
        return false;
    }

    internal bool recheckTsConfig(bool force)
    {
        if (configFileName.IsEmpty)
        {
            return false;
        }

        if (!force && !configHasErrors && (configFilePaths?.Count ?? 0) > 0)
        {
            bool changed = false;
            foreach (var path in configFilePaths)
            {
                bool ok = configMtimes.TryGetValue(path, out var oldMtime);
                var s = sys.FS().Stat(path.AsPath());
                if (!ok)
                {
                    if (s != null)
                    {
                        changed = true;
                        break;
                    }
                }
                else if (s == null || s.ModTime != oldMtime)
                {
                    changed = true;
                    break;
                }
            }
            if (!changed)
            {
                return false;
            }
        }

        var configParseResult = parseConfigFile();
        if (configParseResult == null)
        {
            return true;
        }
        if (configHasErrors)
        {
            configModified = true;
        }
        configHasErrors = false;
        configFilePaths = [configFileName, .. configParseResult.ExtendedSourceFiles() ?? []];
        if (!config.ParsedConfig.Equals(configParseResult.ParsedConfig))
        {
            configModified = true;
        }
        replaceContentMapperProject(configParseResult);
        config = configParseResult;
        return false;
    }

    internal ParsedCommandLine parseConfigFile()
    {
        var extendedConfigCache = new TsSharp.Execute.Tsc.ExtendedConfigCache();
        var (configParseResult, errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(configFileName, compilerOptionsFromCommandLine, commandLineRaw, TsOptionsUtil.NewDefaultParseConfigHost(sys.FS()), extendedConfigCache);
        if (errors != null && errors.Count > 0)
        {
            foreach (var e in errors)
            {
                reportDiagnostic(e);
            }
            configHasErrors = true;
            reportErrorCount(errors.Count);
            return null;
        }
        this.extendedConfigCache = extendedConfigCache;
        return configParseResult;
    }
}

public static partial class ExecuteUtil
{
    internal static Watcher createWatcher(
        ISystem sys,
        ParsedCommandLine configParseResult,
        CompilerOptions compilerOptionsFromCommandLine,
        OrderedMap<string, object> commandLineRaw,
        DiagnosticReporter reportDiagnostic,
        DiagnosticsReporter reportErrorSummary,
        ICommandLineTesting testing)
    {
        var caseSensitivity = sys.FS().CaseSensitivity();
        var wm = WatchManagerUtil.NewWatchManager(sys.Writer(), sys.FS().DirectoryExists, caseSensitivity);
        if (testing is CommandLineTestingWithWatchBackend t)
        {
            wm.SetBackend(t.WatchBackend());
        }
        var w = new Watcher
        {
            sys = sys,
            config = configParseResult,
            compilerOptionsFromCommandLine = compilerOptionsFromCommandLine,
            commandLineRaw = commandLineRaw,
            reportDiagnostic = reportDiagnostic,
            reportErrorSummary = reportErrorSummary,
            reportWatchStatus = TscUtil.CreateWatchStatusReporter(sys, configParseResult.Locale(), configParseResult.CompilerOptions(), testing),
            testing = testing,
            sourceFileCache = new SyncMap<PathKey, cachedSourceFile>(),
            wm = wm,
        };
        if (configParseResult.ConfigFile != null)
        {
            w.configFileName = configParseResult.ConfigFile.SourceFile.FileName();
        }
        return w;
    }

    internal static bool equalJSXImplicitImport(CompilerOptions options, SourceFile oldFile, SourceFile newFile)
    {
        static bool isJSX(SourceFile file) => file.ScriptKind == ScriptKind.JSX || file.ScriptKind == ScriptKind.TSX;
        if (!isJSX(oldFile) && !isJSX(newFile))
        {
            return true;
        }
        var oldImport = AstUtil.GetJSXRuntimeImport(AstUtil.GetJSXImplicitImportBase(options, oldFile), options);
        var newImport = AstUtil.GetJSXRuntimeImport(AstUtil.GetJSXImplicitImportBase(options, newFile), options);
        return oldImport == newImport;
    }
}

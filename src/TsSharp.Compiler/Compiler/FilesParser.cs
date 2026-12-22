// Ported from TypeScript v7.1.2: tsc/internal/compiler/filesparser.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Module;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.parseTask</c>.</summary>
internal sealed class parseTask : HasFileName
{
    internal RootedFilePath normalizedFilePath;
    internal PathKey path;
    internal SourceFile file;
    internal LibFile libFile;
    internal parseTask redirectedParseTask;
    internal List<parseTask> subTasks;
    internal bool loaded;
    internal bool startedSubTasks;
    internal bool isForAutomaticTypeDirective;
    internal bool isContentMapperSupplemental;
    internal bool failedLookup;
    internal FileIncludeReason includeReason;
    internal PackageId? packageId;
    internal bool increaseDepth;
    internal bool elideOnDepth;
    internal parseTask loadedTask;

    // Most tasks are duplicate references to an already-loaded file, so state produced by loading lives in a
    // separately allocated record that is only created when the task is loaded. (Go: embedded *parseTaskResult.)
    internal parseTaskResult result;

    public RootedFilePath FileName() => normalizedFilePath;

    public PathKey PathKey() => path;

    /// <summary>Go: <c>(*parseTask).load</c>.</summary>
    internal void load(Context ctx, fileLoader loader)
    {
        loaded = true;
        result ??= new parseTaskResult();
        if (isForAutomaticTypeDirective)
        {
            loadAutomaticTypeDirectives(ctx, loader);
            return;
        }
        if (failedLookup)
        {
            // The root file name did not resolve to a supported extension; the task
            // exists only to carry its processing diagnostic, so nothing is parsed.
            return;
        }
        Action traceDone = loader.tracing?.Push(Phase.Program, "findSourceFile", new Dictionary<string, object> { ["fileName"] = normalizedFilePath.AsString() }, false);
        try
        {
            loadWorker(ctx, loader);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    private void loadWorker(Context ctx, fileLoader loader)
    {
        var (redirectName, redirectPath) = loader.projectReferences.getParseFileRedirect(this);
        if (!redirectName.IsEmpty)
        {
            redirect(loader, redirectName, redirectPath);
            return;
        }

        if (!isContentMapperSupplemental && normalizedFilePath.HasExtension())
        {
            var config = loader.projectReferences.getContentMapperConfigForSource(path);
            if (config.ContentMapperFileMatcher().IsUnclaimed(normalizedFilePath))
            {
                (result.processingDiagnostics ??= []).Add(new processingDiagnostic
                {
                    kind = processingDiagnosticKind.ExplainingFileInclude,
                    explanation = new includeExplainingDiagnostic
                    {
                        diagnosticReason = includeReason,
                        message = Diagnostics.File_0_has_a_registered_content_mapper_extension_but_does_not_match_any_content_mapper_s_include,
                        args = [normalizedFilePath.AsString()],
                    },
                });
                return;
            }
            var compilerOptions0 = loader.opts.Config.CompilerOptions();
            bool allowNonTsExtensions = compilerOptions0.AllowNonTsExtensions.IsTrue();
            if (!allowNonTsExtensions)
            {
                var canonicalFileName = path;
                if (!loader.isSupportedExtension(canonicalFileName))
                {
                    if (canonicalFileName.HasJSFileExtension())
                    {
                        (result.processingDiagnostics ??= []).Add(new processingDiagnostic
                        {
                            kind = processingDiagnosticKind.ExplainingFileInclude,
                            explanation = new includeExplainingDiagnostic
                            {
                                diagnosticReason = includeReason,
                                message = Diagnostics.File_0_is_a_JavaScript_file_Did_you_mean_to_enable_the_allowJs_option,
                                args = [normalizedFilePath.AsString()],
                            },
                        });
                    }
                    else
                    {
                        (result.processingDiagnostics ??= []).Add(new processingDiagnostic
                        {
                            kind = processingDiagnosticKind.ExplainingFileInclude,
                            explanation = new includeExplainingDiagnostic
                            {
                                diagnosticReason = includeReason,
                                message = Diagnostics.File_0_has_an_unsupported_extension_The_only_supported_extensions_are_1,
                                args = [normalizedFilePath.AsString(), "'" + string.Join("', '", CompilerUtil.flatten(loader.supportedExtensions)) + "'"],
                            },
                        });
                    }
                    return;
                }
            }
        }

        Interlocked.Increment(ref loader.totalFileCount);
        if (libFile != null)
        {
            Interlocked.Increment(ref loader.libFileCount);
            // Default lib files are all scripts; we can safely skip looking up their package.json
            // to avoid adding spurious lookups to file watcher tracking.
            result.metadata = new SourceFileMetaData { ImpliedNodeFormat = ResolutionMode.CommonJS };
        }
        else
        {
            result.metadata = loader.loadSourceFileMetaData(normalizedFilePath);
        }

        var file = this.file;
        file ??= loader.parseSourceFile(ctx, this);
        if (file == null)
        {
            return;
        }

        this.file = file;
        if (ctx.Err() != null)
        {
            return;
        }
        var virtualFileName = file.VirtualFileName();
        if (!virtualFileName.IsEmpty)
        {
            result.metadata.ImpliedNodeFormat = AstUtil.GetImpliedNodeFormatForFile(virtualFileName, result.metadata.PackageJsonType);
        }
        subTasks = new List<parseTask>((file.ReferencedFiles?.Count ?? 0) + (file.Imports()?.Length ?? 0) + (file.ModuleAugmentations?.Count ?? 0));

        var compilerOptions = loader.opts.Config.CompilerOptions();
        if (!compilerOptions.NoResolve.IsTrue() && !loader.opts.SkipModuleResolution)
        {
            for (int index = 0; index < (file.ReferencedFiles?.Count ?? 0); index++)
            {
                var @ref = file.ReferencedFiles[index];
                if (ctx.Err() != null)
                {
                    return;
                }
                var (resolvedRef, processingDiagnostic) = loader.resolveTripleslashPathReference(@ref.FileName, file.FileName(), index);
                if (processingDiagnostic != null)
                {
                    (result.processingDiagnostics ??= []).Add(processingDiagnostic);
                    continue;
                }
                addSubTask(resolvedRef.Value, null);
            }

            loader.resolveTypeReferenceDirectives(ctx, this);
        }

        if (compilerOptions.NoLib != Tristate.TSTrue && !loader.opts.SkipModuleResolution)
        {
            for (int index = 0; index < (file.LibReferenceDirectives?.Count ?? 0); index++)
            {
                var lib = file.LibReferenceDirectives[index];
                if (ctx.Err() != null)
                {
                    return;
                }
                var includeReason = CompilerUtil.newReferencedFileIncludeReason(fileIncludeKind.LibReferenceDirective, path, index, syntheticImportKind.None);
                var (name, ok) = TsOptionsUtil.GetLibFileName(lib.FileName);
                if (ok)
                {
                    var libFile = loader.pathForLibFile(name);
                    addSubTask(new resolvedRef
                    {
                        fileName = libFile.path,
                        path = libFile.pathKey,
                        includeReason = includeReason,
                    }, libFile);
                }
                else
                {
                    (result.processingDiagnostics ??= []).Add(new processingDiagnostic
                    {
                        kind = processingDiagnosticKind.UnknownReference,
                        reason = includeReason,
                    });
                }
            }
        }

        loader.resolveImportsAndModuleAugmentations(ctx, this);
        foreach (var supplemental in file.SupplementalSourceFiles() ?? [])
        {
            subTasks.Add(new parseTask
            {
                normalizedFilePath = supplemental.FileName(),
                path = loader.caseSensitivity.PathKey(supplemental.FileName().AsPath()),
                file = supplemental,
                isContentMapperSupplemental = true,
                includeReason = new FileIncludeReason
                {
                    kind = fileIncludeKind.ContentMapperSupplemental,
                    canonicalSourceFile = path,
                },
            });
        }
    }

    /// <summary>Go: <c>(*parseTask).redirect</c>.</summary>
    internal void redirect(fileLoader loader, RootedFilePath fileName, PathKey path)
    {
        redirectedParseTask = new parseTask
        {
            normalizedFilePath = fileName,
            path = path,
            libFile = libFile,
            includeReason = includeReason,
        };
        // increaseDepth and elideOnDepth are not copied to redirects, otherwise their depth would be double counted.
        subTasks = [redirectedParseTask];
    }

    /// <summary>Go: <c>(*parseTask).loadAutomaticTypeDirectives</c>.</summary>
    internal void loadAutomaticTypeDirectives(Context ctx, fileLoader loader)
    {
        Action traceDone = loader.tracing?.Push(Phase.Program, "processTypeReferences", null, false);
        try
        {
            var (toParseTypeRefs, typeResolutionsInFile, typeResolutionsTrace, pDiagnostics) = loader.resolveAutomaticTypeDirectives(ctx, normalizedFilePath);
            result.typeResolutionsInFile = typeResolutionsInFile;
            result.typeResolutionsTrace = typeResolutionsTrace;
            if (pDiagnostics != null)
            {
                (result.processingDiagnostics ??= []).AddRange(pDiagnostics);
            }
            foreach (var typeResolution in toParseTypeRefs ?? [])
            {
                addSubTask(typeResolution, null);
            }
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>Go: <c>(*parseTask).addSubTask</c>.</summary>
    internal void addSubTask(resolvedRef @ref, LibFile libFile)
    {
        var subTask = new parseTask
        {
            normalizedFilePath = @ref.fileName,
            path = @ref.path,
            libFile = libFile,
            increaseDepth = @ref.increaseDepth,
            elideOnDepth = @ref.elideOnDepth,
            includeReason = @ref.includeReason,
            packageId = @ref.packageId,
        };
        (subTasks ??= []).Add(subTask);
    }
}

/// <summary>Go: <c>compiler.parseTaskResult</c>.</summary>
internal sealed class parseTaskResult
{
    internal SourceFileMetaData metadata;
    internal Dictionary<ModeAwareCacheKey, ResolvedModule> resolutionsInFile;
    internal List<DiagAndArgs> resolutionsTrace;
    internal Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective> typeResolutionsInFile;
    internal List<DiagAndArgs> typeResolutionsTrace;
    internal List<processingDiagnostic> processingDiagnostics;
    internal Node importHelpersImportSpecifier;
    internal jsxRuntimeImportSpecifier jsxRuntimeImportSpecifier;
}

/// <summary>Go: <c>compiler.resolvedRef</c>.</summary>
internal struct resolvedRef
{
    internal RootedFilePath fileName;
    internal PathKey path;
    internal bool increaseDepth;
    internal bool elideOnDepth;
    internal FileIncludeReason includeReason;
    internal PackageId? packageId;
}

/// <summary>Go: <c>compiler.parseTaskData</c>.</summary>
internal sealed class parseTaskData
{
    // map of tasks by file casing
    internal readonly Dictionary<RootedFilePath, parseTask> tasks = new(1);
    internal readonly Lock mu = new();
    internal int lowestDepth;
    internal bool startedSubTasks;
    internal PackageId packageId;
}

/// <summary>Go: <c>compiler.filesParser</c>.</summary>
internal sealed class filesParser
{
    internal IWorkGroup wg;
    internal readonly SyncMap<PathKey, parseTaskData> taskDataByPath = new();
    internal int maxDepth;

    /// <summary>Go: <c>compiler.getParseTaskData</c>. PERF: Go pools these (sync.Pool, returned by putParseTaskData); allocated fresh here, so there is no putParseTaskData.</summary>
    private static parseTaskData getParseTaskData(parseTask task)
    {
        var td = new parseTaskData();
        td.tasks[task.normalizedFilePath] = task;
        td.lowestDepth = int.MaxValue;
        return td;
    }

    /// <summary>Go: <c>(*filesParser).parse</c>.</summary>
    internal void parse(Context ctx, fileLoader loader, List<parseTask> tasks)
    {
        start(ctx, loader, tasks, 0);
        wg.RunAndWait();
    }

    /// <summary>Go: <c>(*filesParser).start</c>.</summary>
    internal void start(Context ctx, fileLoader loader, List<parseTask> tasks, int depth)
    {
        if (tasks == null)
        {
            return;
        }
        for (int i = 0; i < tasks.Count; i++)
        {
            if (ctx.Err() != null)
            {
                return;
            }
            var task = tasks[i];
            if (task.path.IsEmpty)
            {
                throw new InvalidOperationException("parse task must have a path key: " + task.normalizedFilePath.AsString());
            }
            var candidate = getParseTaskData(task);
            var (data, loaded) = taskDataByPath.LoadOrStore(task.path, candidate);

            int index = i;
            wg.Queue(() =>
            {
                lock (data.mu)
                {
                    if (ctx.Err() != null)
                    {
                        return;
                    }

                    bool startSubtasks = false;
                    if (loaded)
                    {
                        if (data.tasks.TryGetValue(task.normalizedFilePath, out var existingTask))
                        {
                            tasks[index].loadedTask = existingTask;
                        }
                        else
                        {
                            data.tasks[task.normalizedFilePath] = task;
                            // This is new task for file name - so load subtasks if there was loading for any other casing
                            startSubtasks = data.startedSubTasks;
                        }
                    }

                    // Propagate packageId to data if we have one and data doesn't yet
                    if (string.IsNullOrEmpty(data.packageId.Name) && task.packageId != null)
                    {
                        data.packageId = task.packageId.Value;
                    }

                    int currentDepth = task.increaseDepth ? depth + 1 : depth;
                    bool lowered = currentDepth < data.lowestDepth;
                    if (lowered)
                    {
                        // If we're seeing this task at a lower depth than before,
                        // reprocess its subtasks to ensure they are loaded.
                        data.lowestDepth = currentDepth;
                        startSubtasks = true;
                        data.startedSubTasks = true;
                    }

                    if (task.elideOnDepth && currentDepth > maxDepth)
                    {
                        return;
                    }

                    // Go ranges over a map here (random order); there is normally one casing per path, and no other
                    // task can add to data.tasks while this one holds data.mu.
                    foreach (var taskByFileName in data.tasks.Values)
                    {
                        if (ctx.Err() != null)
                        {
                            return;
                        }
                        bool loadSubTasks = startSubtasks;
                        if (!taskByFileName.loaded)
                        {
                            taskByFileName.load(ctx, loader);
                            if (taskByFileName.redirectedParseTask != null)
                            {
                                // Always load redirected task
                                loadSubTasks = true;
                                data.startedSubTasks = true;
                            }
                        }
                        if (loadSubTasks && (lowered || !taskByFileName.startedSubTasks))
                        {
                            taskByFileName.startedSubTasks = true;
                            start(ctx, loader, taskByFileName.subTasks, data.lowestDepth);
                        }
                    }
                }
            });
        }
    }

    /// <summary>Go: <c>(*filesParser).getProcessedFiles</c>.</summary>
    internal processedFiles getProcessedFiles(Context ctx, fileLoader loader)
    {
        int totalFileCount = Volatile.Read(ref loader.totalFileCount);
        int libFileCount = Volatile.Read(ref loader.libFileCount);

        var missingFiles = new Set<PathKey>();
        List<DuplicateSourceFile> duplicateSourceFiles = null;
        var files = new List<SourceFile>(Math.Max(totalFileCount - libFileCount, 0));
        var libFiles = new List<SourceFile>(totalFileCount); // totalFileCount here since we append files to it later to construct the final list

        var filesByPath = new Dictionary<PathKey, SourceFile>(totalFileCount);
        // stores 'filename -> file association' ignoring case
        // used to track cases when two file names differ only in casing
        Dictionary<PathKey, parseTask> tasksSeenByNameIgnoreCase = null;
        if (loader.caseSensitivity.IsCaseSensitive())
        {
            tasksSeenByNameIgnoreCase = new Dictionary<PathKey, parseTask>(totalFileCount);
        }

        var includeData = new fileIncludeData
        {
            fileIncludeReasons = new Dictionary<PathKey, List<FileIncludeReason>>(totalFileCount),
        };
        Dictionary<PathKey, RootedFilePath> outputFileToProjectReferenceSource = null;
        if (!loader.opts.canUseProjectReferenceSource())
        {
            outputFileToProjectReferenceSource = new Dictionary<PathKey, RootedFilePath>(totalFileCount);
        }
        var resolvedModules = new Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>>(totalFileCount + 1);
        var typeResolutionsInFile = new Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective>>(totalFileCount);
        var sourceFileMetaDatas = new Dictionary<PathKey, SourceFileMetaData>(totalFileCount);
        Dictionary<PathKey, jsxRuntimeImportSpecifier> jsxRuntimeImportSpecifiers = null;
        Dictionary<PathKey, Node> importHelpersImportSpecifiers = null;
        var sourceFilesFoundSearchingNodeModules = new Set<PathKey>();
        var libFilesMap = new Dictionary<PathKey, LibFile>(libFileCount);

        Dictionary<PathKey, List<RootedFilePath>> redirectTargetsMap = null;
        Dictionary<PathKey, redirectsFile> redirectFilesByPath = null;
        Dictionary<PackageId, SourceFile> packageIdToSourceFile = null;
        if (!loader.opts.Config.CompilerOptions().DeduplicatePackages.IsFalse())
        {
            redirectTargetsMap = [];
            packageIdToSourceFile = [];
        }

        // recordedDuplicates tracks, per task data, the set of file-name casings that
        // have already been recorded in duplicateSourceFiles. A file that is reached
        // from multiple import sites is walked once per site, but each distinct casing
        // is only parsed and acquired in the parse cache once. Recording the same casing
        // as a duplicate more than once would cause it to be released more times than it
        // was acquired when the snapshot is disposed, leaving a dangling cache entry that
        // panics the next time it is referenced.
        Dictionary<parseTaskData, Set<RootedFilePath>> recordedDuplicates = null;
        void collectFiles(List<parseTask> tasks, Dictionary<parseTaskData, RootedFilePath> seen)
        {
            foreach (var task0 in tasks)
            {
                var task = task0;
                if (ctx.Err() != null)
                {
                    return;
                }
                var includeReason = task.includeReason;
                // Exclude automatic type directive tasks from include reason processing,
                // as these are internal implementation details and should not contribute
                // to the reasons for including files.
                if (task.redirectedParseTask == null && !task.isForAutomaticTypeDirective)
                {
                    if (task.loadedTask != null)
                    {
                        task = task.loadedTask;
                    }
                    addIncludeReason(includeData, task, includeReason);
                }
                var (data, _) = taskDataByPath.Load(task.path);
                if (!task.loaded)
                {
                    continue;
                }

                // ensure we only walk each task once
                if (seen.TryGetValue(data, out var checkedName))
                {
                    if (task.file != null && checkedName != task.normalizedFilePath)
                    {
                        recordedDuplicates ??= [];
                        if (!recordedDuplicates.TryGetValue(data, out var dups))
                        {
                            dups = new Set<RootedFilePath>();
                            recordedDuplicates[data] = dups;
                        }
                        if (dups.AddIfAbsent(task.normalizedFilePath))
                        {
                            (duplicateSourceFiles ??= []).Add(newDuplicateSourceFile(task.file));
                        }
                    }
                    if (!loader.opts.Config.CompilerOptions().ForceConsistentCasingInFileNames.IsFalse())
                    {
                        // Check if it differs only in drive letters its ok to ignore that error:
                        string checkedAbsolutePath = checkedName.WithoutRoot();
                        string inputAbsolutePath = task.normalizedFilePath.WithoutRoot();
                        if (checkedAbsolutePath != inputAbsolutePath)
                        {
                            includeData.addProcessingDiagnosticsForFileCasing(task.path, checkedName.AsString(), task.normalizedFilePath.AsString(), includeReason);
                        }
                    }
                    continue;
                }
                seen[data] = task.normalizedFilePath;

                if (tasksSeenByNameIgnoreCase != null)
                {
                    var pathLowerCase = task.path.CaseInsensitiveKey();
                    if (tasksSeenByNameIgnoreCase.TryGetValue(pathLowerCase, out var taskByIgnoreCase))
                    {
                        includeData.addProcessingDiagnosticsForFileCasing(taskByIgnoreCase.path, taskByIgnoreCase.normalizedFilePath.AsString(), task.normalizedFilePath.AsString(), includeReason);
                    }
                    else
                    {
                        tasksSeenByNameIgnoreCase[pathLowerCase] = task;
                    }
                }

                foreach (var trace in task.result.typeResolutionsTrace ?? [])
                {
                    loader.host.Trace(trace.Message, trace.Args);
                }
                foreach (var trace in task.result.resolutionsTrace ?? [])
                {
                    loader.host.Trace(trace.Message, trace.Args);
                }

                var file = task.file;
                if (packageIdToSourceFile != null && !string.IsNullOrEmpty(data.packageId.Name))
                {
                    if (packageIdToSourceFile.TryGetValue(data.packageId, out var packageIdFile))
                    {
                        if (file != null)
                        {
                            // Package deduplication keeps the first package instance in the
                            // program, but we still parsed this file and acquired it through
                            // the host, so snapshot disposal must release that extra owner.
                            (duplicateSourceFiles ??= []).Add(newDuplicateSourceFile(file));
                        }
                        if (!redirectTargetsMap.TryGetValue(packageIdFile.PathKey(), out var targets))
                        {
                            targets = [];
                            redirectTargetsMap[packageIdFile.PathKey()] = targets;
                        }
                        targets.Add(task.normalizedFilePath);
                        redirectFilesByPath ??= new Dictionary<PathKey, redirectsFile>(totalFileCount);
                        redirectFilesByPath[task.path] = new redirectsFile
                        {
                            index = files.Count + redirectFilesByPath.Count,
                            fileName = task.normalizedFilePath,
                            path = task.path,
                            target = packageIdFile.PathKey(),
                        };
                        filesByPath[task.path] = packageIdFile;
                        if (data.lowestDepth > 0)
                        {
                            sourceFilesFoundSearchingNodeModules.Add(task.path);
                        }
                        continue;
                    }
                    else if (file != null)
                    {
                        packageIdToSourceFile[data.packageId] = file;
                    }
                }

                if (task.subTasks is { Count: > 0 } subTasks)
                {
                    collectFiles(subTasks, seen);
                }

                // Exclude automatic type directive tasks from include reason processing,
                // as these are internal implementation details and should not contribute
                // to the reasons for including files.
                if (task.redirectedParseTask != null)
                {
                    if (!loader.opts.canUseProjectReferenceSource())
                    {
                        outputFileToProjectReferenceSource[task.redirectedParseTask.path] = task.FileName();
                    }
                    continue;
                }

                if (task.isForAutomaticTypeDirective)
                {
                    typeResolutionsInFile[task.path] = task.result.typeResolutionsInFile;
                    if (task.result.processingDiagnostics is { Count: > 0 })
                    {
                        (includeData.processingDiagnostics ??= []).AddRange(task.result.processingDiagnostics);
                    }
                    continue;
                }

                var path = task.path;

                if (task.result.processingDiagnostics is { Count: > 0 })
                {
                    (includeData.processingDiagnostics ??= []).AddRange(task.result.processingDiagnostics);
                }

                if (file == null)
                {
                    missingFiles.Add(path);
                    continue;
                }

                if (task.libFile != null)
                {
                    libFiles.Add(file);
                    libFilesMap[path] = task.libFile;
                }
                else
                {
                    files.Add(file);
                }
                filesByPath[path] = file;
                resolvedModules[path] = task.result.resolutionsInFile;
                typeResolutionsInFile[path] = task.result.typeResolutionsInFile;
                sourceFileMetaDatas[path] = task.result.metadata;

                if (task.result.jsxRuntimeImportSpecifier != null)
                {
                    jsxRuntimeImportSpecifiers ??= new Dictionary<PathKey, jsxRuntimeImportSpecifier>(totalFileCount);
                    jsxRuntimeImportSpecifiers[path] = task.result.jsxRuntimeImportSpecifier;
                }
                if (task.result.importHelpersImportSpecifier != null)
                {
                    importHelpersImportSpecifiers ??= new Dictionary<PathKey, Node>(totalFileCount);
                    importHelpersImportSpecifiers[path] = task.result.importHelpersImportSpecifier;
                }
                if (data.lowestDepth > 0)
                {
                    sourceFilesFoundSearchingNodeModules.Add(path);
                }
            }
        }

        collectFiles(loader.rootTasks, new Dictionary<parseTaskData, RootedFilePath>(totalFileCount));
        if (ctx.Err() != null)
        {
            return new processedFiles();
        }
        loader.sortLibs(libFiles);

        var allFiles = new List<SourceFile>(libFiles.Count + files.Count);
        allFiles.AddRange(libFiles);
        allFiles.AddRange(files);
        if (redirectFilesByPath != null)
        {
            foreach (var redirectFile in redirectFilesByPath.Values)
            {
                redirectFile.index += libFiles.Count;
            }
        }

        var keys = new List<PathKey>(loader.pathForLibFileResolutions.Keys());
        GoSort.SortFunc(keys, static (a, b) => a.CompareTo(b));
        foreach (var key in keys)
        {
            var (value, _) = loader.pathForLibFileResolutions.Load(key);
            resolvedModules[key] = new Dictionary<ModeAwareCacheKey, ResolvedModule>
            {
                [new ModeAwareCacheKey(value.libraryName, ModuleKind.CommonJS)] = value.resolution,
            };
            foreach (var trace in value.trace ?? [])
            {
                loader.host.Trace(trace.Message, trace.Args);
            }
        }

        return new processedFiles
        {
            finishedProcessing = true,
            files = allFiles.ToArray(),
            duplicateSourceFiles = duplicateSourceFiles,
            filesByPath = filesByPath,
            projectReferenceFileMapper = loader.projectReferences.mapper,
            resolvedModules = resolvedModules,
            typeResolutionsInFile = typeResolutionsInFile,
            sourceFileMetaDatas = sourceFileMetaDatas,
            jsxRuntimeImportSpecifiers = jsxRuntimeImportSpecifiers,
            importHelpersImportSpecifiers = importHelpersImportSpecifiers,
            sourceFilesFoundSearchingNodeModules = sourceFilesFoundSearchingNodeModules,
            libFiles = libFilesMap,
            missingFiles = missingFiles,
            fileIncludeData = includeData,
            outputFileToProjectReferenceSource = outputFileToProjectReferenceSource,
            redirectTargetsMap = redirectTargetsMap,
            redirectFilesByPath = redirectFilesByPath,
            contentMapperDiagnostics = loader.contentMapperDiagnostics,
        };
    }

    private static DuplicateSourceFile newDuplicateSourceFile(SourceFile file) => new()
    {
        ParseOptions = file.ParseOptions(),
        ContentMapperParseOptions = file.ContentMapperParseOptions(),
        Hash = file.Hash,
        ScriptKind = file.ScriptKind,
        ContentMapper = file.ContentMapper(),
        IsContentMapperFailureStub = file.IsContentMapperFailureStub(),
    };

    /// <summary>Go: <c>(*filesParser).addIncludeReason</c>.</summary>
    internal void addIncludeReason(fileIncludeData includeProcessor, parseTask task, FileIncludeReason reason)
    {
        if (task.redirectedParseTask != null)
        {
            addIncludeReason(includeProcessor, task.redirectedParseTask, reason);
        }
        else if (task.loaded)
        {
            if (includeProcessor.fileIncludeReasons.TryGetValue(task.path, out var existing))
            {
                existing.Add(reason);
            }
            else
            {
                includeProcessor.fileIncludeReasons[task.path] = [reason];
            }
        }
    }
}

public static partial class CompilerUtil
{
    /// <summary>
    /// Go: <c>compiler.packageIdRef</c> — returns id, or null if id is empty. Pointing into an existing resolution keeps
    /// the commonly empty ID out of every parse task.
    /// </summary>
    internal static PackageId? packageIdRef(PackageId id)
    {
        if (string.IsNullOrEmpty(id.Name))
        {
            return null;
        }
        return id;
    }
}

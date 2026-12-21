// Ported from TypeScript v7.1.2: tsc/internal/compiler/projectreferenceparser.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.EventTracing;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.projectReferenceParseTask</c>.</summary>
internal sealed class projectReferenceParseTask
{
    internal RootedFilePath configName;
    internal ParsedCommandLine resolved;
    internal projectReferenceParseTask[] subTasks;

    /// <summary>Go: <c>(*projectReferenceParseTask).parse</c>.</summary>
    internal void parse(Context ctx, projectReferenceParser projectReferenceParser)
    {
        var loader = projectReferenceParser.loader;
        Action traceDone = loader.tracing?.Push(Phase.Parse, "parseJsonSourceFileConfigFileContent", new Dictionary<string, object> { ["path"] = configName.AsString() }, false);
        try
        {
            resolved = loader.host.GetResolvedProjectReference(configName, loader.toPath(configName.AsPath()));
            if (resolved == null || ctx.Err() != null)
            {
                return;
            }
            resolved.ParseInputOutputNames();
            var subReferences = resolved.ResolvedProjectReferencePaths();
            if (subReferences is { Length: > 0 })
            {
                subTasks = CompilerUtil.createProjectReferenceParseTasks(subReferences);
            }
        }
        finally
        {
            traceDone?.Invoke();
        }
    }
}

/// <summary>Go: <c>compiler.projectReferenceParser</c>.</summary>
internal sealed class projectReferenceParser
{
    internal fileLoader loader;
    internal IWorkGroup wg;
    internal readonly SyncMap<PathKey, projectReferenceParseTask> tasksByFileName = new();

    /// <summary>Go: <c>(*projectReferenceParser).parse</c>.</summary>
    internal void parse(Context ctx, projectReferenceParseTask[] tasks)
    {
        start(ctx, tasks);
        wg.RunAndWait();
        if (ctx.Err() != null)
        {
            return;
        }
        initMapper(ctx, tasks);
    }

    /// <summary>Go: <c>(*projectReferenceParser).start</c>.</summary>
    internal void start(Context ctx, projectReferenceParseTask[] tasks)
    {
        if (tasks == null)
        {
            return;
        }
        for (int i = 0; i < tasks.Length; i++)
        {
            if (ctx.Err() != null)
            {
                return;
            }
            var task = tasks[i];
            var path = loader.toPath(task.configName.AsPath());
            var (loadedTask, loaded) = tasksByFileName.LoadOrStore(path, task);
            if (loaded)
            {
                // dedup tasks to ensure correct file order, regardless of which task would be started first
                tasks[i] = loadedTask;
            }
            else
            {
                wg.Queue(() =>
                {
                    if (ctx.Err() != null)
                    {
                        return;
                    }
                    task.parse(ctx, this);
                    start(ctx, task.subTasks);
                });
            }
        }
    }

    /// <summary>Go: <c>(*projectReferenceParser).initMapper</c>.</summary>
    internal void initMapper(Context ctx, projectReferenceParseTask[] tasks)
    {
        int totalReferences = tasksByFileName.Size() + 1;
        var mapper = loader.projectReferences.mapper;
        mapper.configToProjectReference = new Dictionary<PathKey, ParsedCommandLine>(totalReferences);
        mapper.referencesInConfigFile = new Dictionary<PathKey, List<PathKey>>(totalReferences);
        mapper.sourceToProjectReference = [];
        mapper.outputDtsToProjectReference = [];
        mapper.referencesInConfigFile[mapper.rootConfigPath()] = initMapperWorker(ctx, tasks, new Set<projectReferenceParseTask>());
        loader.projectReferences.host = mapper.resolutionHost(loader.projectReferences.host);
    }

    /// <summary>Go: <c>(*projectReferenceParser).initMapperWorker</c>.</summary>
    internal List<PathKey> initMapperWorker(Context ctx, projectReferenceParseTask[] tasks, Set<projectReferenceParseTask> seen)
    {
        if (tasks is not { Length: > 0 })
        {
            return null;
        }
        var mapper = loader.projectReferences.mapper;
        var results = new List<PathKey>(tasks.Length);
        foreach (var task in tasks)
        {
            if (ctx.Err() != null)
            {
                return results;
            }
            var path = loader.toPath(task.configName.AsPath());
            results.Add(path);
            // ensure we only walk each task once
            if (!seen.AddIfAbsent(task))
            {
                continue;
            }
            mapper.configToProjectReference[path] = task.resolved;
            if (task.resolved != null && mapper.config.ConfigFile != task.resolved.ConfigFile)
            {
                // Map current task's files first, before recursing into subtasks.
                // This matches TypeScript's behavior where child project references
                // overwrite parent entries when a file belongs to multiple projects.
                foreach (var (k, v) in task.resolved.SourceToProjectReference() ?? [])
                {
                    mapper.sourceToProjectReference[k] = v;
                }
                foreach (var (k, v) in task.resolved.OutputDtsToProjectReference() ?? [])
                {
                    mapper.outputDtsToProjectReference[k] = v;
                }
                if (mapper.useSourceOfProjectReference)
                {
                    var declDir = task.resolved.CompilerOptions().DeclarationDir;
                    if (declDir.IsEmpty)
                    {
                        declDir = task.resolved.CompilerOptions().OutDir;
                    }
                    if (!declDir.IsEmpty)
                    {
                        mapper.dtsDirectories.Add(loader.toPath(declDir.AsPath()));
                    }
                }
            }
            var referencesInConfig = initMapperWorker(ctx, task.subTasks, seen);
            mapper.referencesInConfigFile[path] = referencesInConfig;
        }
        return results;
    }
}

public static partial class CompilerUtil
{
    /// <summary>Go: <c>compiler.createProjectReferenceParseTasks</c>.</summary>
    internal static projectReferenceParseTask[] createProjectReferenceParseTasks(RootedFilePath[] projectReferences)
    {
        var result = new projectReferenceParseTask[projectReferences.Length];
        for (int i = 0; i < projectReferences.Length; i++)
        {
            result[i] = new projectReferenceParseTask { configName = projectReferences[i] };
        }
        return result;
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/execute/build/host.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Incremental;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Execute.Build;

/// <summary>Go: <c>build.host</c> (renamed: an all-lowercase type name is reserved in C#).</summary>
internal sealed class buildHost : CompilerHost, BuildInfoReader, TsSharp.Execute.Incremental.Host
{
    internal Orchestrator orchestrator;
    internal CompilerHost innerHost;

    // Caches that last only for build cycle and then cleared out
    internal TsSharp.Execute.Tsc.ExtendedConfigCache extendedConfigCache = new();
    internal parseCache<SourceFileParseOptions, SourceFile> sourceFiles = new();
    internal SyncMap<PathKey, TimeSpan> configTimes = new();

    // caches that stay as long as they are needed
    internal parseCache<PathKey, ParsedCommandLine> resolvedReferences = new();
    internal SyncMap<PathKey, DateTime> mTimes;

    public IFS FS() => innerHost.FS();

    public RootedDirectoryPath DefaultLibraryPath() => innerHost.DefaultLibraryPath();

    public void Trace(Message msg, params object[] args) =>
        throw new InvalidOperationException("build.Orchestrator.host does not support tracing; use a different host for tracing");

    public SourceFile GetSourceFile(SourceFileParseOptions opts)
    {
        if (opts.FileName.IsDeclarationFile() || opts.FileName.ExtensionIs(TsPathUtil.ExtensionJson))
        {
            // Cache dts and json files as they will be reused
            return sourceFiles.loadOrStore(opts, innerHost.GetSourceFile, false /* allowZero */);
        }
        return innerHost.GetSourceFile(opts);
    }

    public (SourceFiles files, Exception err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper) =>
        (default, ContentMapperUtil.ErrProjectUnavailable);

    public Project ContentMapperProject() =>
        throw new InvalidOperationException("build.Orchestrator.host does not support content mapper project; use an individual project's compiler host instead");

    public ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path) =>
        resolvedReferences.loadOrStore(path, path =>
        {
            var configStart = orchestrator.opts.Sys.Now();
            // Wrap command line options in "compilerOptions" key to match tsconfig.json structure
            OrderedMap<string, object> commandLineRaw = null;
            if (orchestrator.opts.Command.Raw is OrderedMap<string, object> raw)
            {
                var wrapped = new OrderedMap<string, object>();
                wrapped.Set("compilerOptions", raw);
                commandLineRaw = wrapped;
            }
            var (commandLine, _) = TsOptionsUtil.GetParsedCommandLineOfConfigFilePath(fileName, path, orchestrator.opts.Command.CompilerOptions, commandLineRaw, TsOptionsUtil.NewDefaultParseConfigHost(FS()), extendedConfigCache);
            var configTime = orchestrator.opts.Sys.Now() - configStart;
            configTimes.Store(path, configTime);
            return commandLine;
        }, true /* allowZero */);

    public BuildInfo ReadBuildInfo(ParsedCommandLine config)
    {
        var configPath = orchestrator.caseSensitivity.PathKey(config.ConfigName().AsPath());
        var task = orchestrator.getTask(configPath);
        var (buildInfo, _) = task.loadOrStoreBuildInfo(orchestrator, config.GetBuildInfoFileName());
        return buildInfo;
    }

    public DateTime GetMTime(RootedFilePath file) => loadOrStoreMTime(file, null, true);

    public Exception SetMTime(RootedFilePath file, DateTime mTime) => FS().Chtimes(file.AsPath(), default, mTime);

    internal DateTime loadOrStoreMTime(RootedFilePath file, SyncMap<PathKey, DateTime> oldCache, bool store)
    {
        var path = orchestrator.caseSensitivity.PathKey(file.AsPath());
        if (mTimes.TryLoad(path, out var existing))
        {
            return existing;
        }
        bool found = false;
        DateTime mTime = default;
        if (oldCache != null)
        {
            found = oldCache.TryLoad(path, out mTime);
        }
        if (!found)
        {
            mTime = IncrementalUtil.GetMTime(innerHost, file);
        }
        if (store)
        {
            (mTime, _) = mTimes.LoadOrStore(path, mTime);
        }
        return mTime;
    }

    internal void storeMTime(RootedFilePath file, DateTime mTime)
    {
        TsSharp.Core.Debug.Assert(mTime.Kind != DateTimeKind.Local, "times of files are in UTC");
        var path = orchestrator.caseSensitivity.PathKey(file.AsPath());
        mTimes.Store(path, mTime);
    }

    internal void storeMTimeFromOldCache(RootedFilePath file, SyncMap<PathKey, DateTime> oldCache)
    {
        var path = orchestrator.caseSensitivity.PathKey(file.AsPath());
        if (oldCache.TryLoad(path, out var mTime))
        {
            mTimes.Store(path, mTime);
        }
    }
}

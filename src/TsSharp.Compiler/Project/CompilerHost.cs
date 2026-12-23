// Ported from TypeScript v7.1.2: tsc/internal/project/compilerhost.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.Projects.Logging;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Projects;

/// <summary>What the program of a project gets its files from. Several threads call it while the program is made.</summary>
internal sealed class ProjectCompilerHost : CompilerHost
{
    internal readonly SessionOptions sessionOptions;
    internal readonly SourceFS sourceFS;
    private ConfigFileRegistry? configFileRegistry;

    private Project? project;
    internal ProjectCollectionBuilder? builder;
    private LogTree? logger;
    private ContentMapping.Project? contentMapperProject;
    private bool isContentMapperProjectKnown;
    private readonly Lock contentMapperLock = new();

    internal ProjectCompilerHost(Project project, ProjectCollectionBuilder builder, LogTree? logger)
    {
        sessionOptions = builder.sessionOptions;
        sourceFS = new SourceFS(true, builder.fs);
        this.project = project;
        this.builder = builder;
        this.logger = logger;
    }

    /// <summary>
    /// freeze clears references to mutable state to make the compilerHost safe for use
    /// after the snapshot has been finalized. See the usage in Snapshot.cs for more details.
    /// </summary>
    internal void Freeze(SnapshotFS snapshotFS, ConfigFileRegistry configFileRegistry)
    {
        if (builder is null) throw new InvalidOperationException("freeze can only be called once");
        sourceFS.source = snapshotFS;
        sourceFS.DisableTracking();
        this.configFileRegistry = configFileRegistry;
        builder = null;
        project = null;
        logger = null;
    }

    private ProjectCollectionBuilder ensureAlive() =>
        project is not null && builder is not null ? builder : throw new InvalidOperationException("method must not be called after snapshot initialization");

    public RootedDirectoryPath DefaultLibraryPath() => sessionOptions.DefaultLibraryPath;

    public IFS FS() => sourceFS;

    public ParsedCommandLine? GetResolvedProjectReference(RootedFilePath fileName, PathKey path)
    {
        if (builder is null) return configFileRegistry!.GetConfig(path);
        // AcquireConfigForProject will bypass sourceFS, so track the file here.
        sourceFS.Track(fileName);
        return builder.configFileRegistryBuilder.AcquireConfigForProject(fileName, path, project!.ID(), logger);
    }

    /// <summary>Files are cached in parseCache and acquired immediately for the in-progress program.</summary>
    public SourceFile? GetSourceFile(SourceFileParseOptions opts)
    {
        ProjectCollectionBuilder builder = ensureAlive();
        if (sourceFS.GetFileByPath(opts.FileName, opts.PathKey) is not { } fh) return null;
        return builder.programFiles.ParseCache.Acquire(new ParseCacheKey(opts, fh.Hash(), fh.Kind()), fh);
    }

    public (SourceFiles files, Exception? err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper)
    {
        ProjectCollectionBuilder builder = ensureAlive();
        if (sourceFS.GetFileByPath(parseOptions.FileName, parseOptions.PathKey) is not { } fh) return default;
        if (ContentMapperProject() is not { } project) return (default, ContentMapperUtil.ErrProjectUnavailable);
        (string identity, Exception? err) = project.Identity(mapper);
        if (err is not null) return (default, ContentMapperUtil.NewTransformError(TransformErrorKind.Project, err));

        var key = new ContentMappedParseCacheKey(parseOptions, fh.Hash(), HashExtensions.HashText(identity), LocaleUtil.FromContext(builder.ctx));
        (SourceFiles files, err) = builder.programFiles.ContentMappedParseCache.AcquireOrError(key, () =>
        {
            (SourceFiles files, Exception? transformErr) = ContentMapperUtil.TransformAndParse(parseOptions, fh.Content(), mapper, project);
            if (transformErr is not null) return (default, transformErr);
            files.Canonical.Hash = key.Hash;
            BinderUtil.BindSourceFile(files.Canonical);
            foreach (SourceFile supplemental in files.Supplemental ?? [])
            {
                supplemental.Hash = key.Hash;
                BinderUtil.BindSourceFile(supplemental);
            }
            return (files, null);
        });
        if (err is null)
        {
            err = ContentMapperUtil.CheckSupplementalFileNameCollisions(files, sourceFS.FileExists);
            if (err is not null)
            {
                builder.programFiles.ContentMappedParseCache.Deref(key);
                return (default, err);
            }
        }
        return (files, err);
    }

    public ContentMapping.Project? ContentMapperProject()
    {
        lock (contentMapperLock)
        {
            if (isContentMapperProjectKnown) return contentMapperProject;
            isContentMapperProjectKnown = true;
            if (builder?.contentMapperHost is not { } host) return null;
            return contentMapperProject = ContentMapperProjects.New(
                host,
                project!.GetCommandLineWithTypingsFiles(),
                reference => GetResolvedProjectReference(reference, sourceFS.CaseSensitivity().PathKey(reference.AsPath())));
        }
    }

    public void Trace(Message msg, params object[] args) => logger?.Log(msg.Localize(Locale.Default, args));
}

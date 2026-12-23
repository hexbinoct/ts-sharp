// Ported from TypeScript v7.1.2: tsc/internal/project/snapshothost.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using TsSharp.Vfs;
using WatchKind = TsSharp.Lsp.LsProto.WatchKind;

namespace TsSharp.Projects;

/// <summary>A source file of the parse cache. The last lease of a file, and the last program with it, lets the cache drop it.</summary>
public sealed class SourceFileLease : IDisposable
{
    private readonly ParseCache cache;
    private readonly ParseCacheKey key;
    private int released;

    internal SourceFileLease(ParseCache cache, ParseCacheKey key, SourceFile sourceFile)
    {
        this.cache = cache;
        this.key = key;
        SourceFile = sourceFile;
    }

    public SourceFile SourceFile { get; }

    /// <summary>Go: <c>Release</c>.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref released, 1) == 0) cache.Deref(key);
    }
}

/// <summary>SnapshotHost owns the services shared by a collection of immutable snapshots.</summary>
public class SnapshotHost
{
    internal readonly SessionOptions options;
    internal readonly CaseSensitivity caseSensitivity;

    /// <summary>The disk. (Go: <c>fs</c>.)</summary>
    internal readonly IFS hostFS;
    internal readonly ProgramFiles programFiles;
    internal readonly SharedExtendedConfigCache extendedConfigCache = new();
#if DEBUG

    /// <summary>Snapshots that nobody can reach any more, but that still hold on to parsed files, for tests.</summary>
    internal int LeakedSnapshots;
#endif
    internal readonly ProgramCounter programCounter = new();

    /// <summary>
    /// The session's shared content mapper host, when the workspace is trusted and a spawner is available; otherwise
    /// null, and programs report that configured content mappers require runExternalCode.
    /// </summary>
    internal readonly Host? contentMapperHost;
    private ulong snapshotID;

    public SnapshotHost(SessionInit init)
    {
        options = init.Options;
        caseSensitivity = init.FS.CaseSensitivity();
        hostFS = init.FS;
        programFiles = new ProgramFiles(init.ParseCache ?? new ParseCache(null), init.ContentMappedParseCache ?? new ContentMappedParseCache(null));
        if (init.Options.RunExternalCode && init.Spawner is not null)
        {
            contentMapperHost = ContentMapperUtil.NewHostWithOptions(
                init.BackgroundCtx, init.Spawner, init.Client?.GetLocale() ?? Locale.Default, new HostOptions { Logger = init.ContentMapperLogger });
        }
    }

    internal ParseCache parseCache => programFiles.ParseCache;

    internal ulong nextSnapshotID() => Interlocked.Increment(ref snapshotID);

    public SourceFileLease AcquireSourceFile(SourceFileParseOptions parseOptions, string text, ScriptKind scriptKind)
    {
        var fileHandle = new CachedFile(parseOptions.FileName, text);
        var key = new ParseCacheKey(parseOptions, fileHandle.Hash(), scriptKind);
        return new SourceFileLease(parseCache, key, parseCache.Acquire(key, fileHandle));
    }

    /// <summary>Null if the cache does not have the file.</summary>
    public SourceFileLease? AcquireExistingSourceFile(ParseCacheKey key) =>
        parseCache.AcquireExisting(key) is ({ } sourceFile, true) ? new SourceFileLease(parseCache, key, sourceFile) : null;

    /// <summary>NewRootSnapshot creates an independent root snapshot.</summary>
    public Snapshot NewRootSnapshot() => newRootSnapshot(0, false);

    /// <summary>RetainSnapshot adds a reference to a snapshot owned by this host.</summary>
    public static void RetainSnapshot(Snapshot snapshot) => snapshot.Ref();

    /// <summary>
    /// CloneSnapshot derives a snapshot from baseSnapshot without adopting it as any
    /// canonical session state or performing session side effects.
    /// The snapshot is there even if there is an error; the caller derefs it.
    /// </summary>
    public (Snapshot snapshot, Exception? err) CloneSnapshot(Context ctx, Snapshot baseSnapshot, FileChangeSummary fileChanges, APISnapshotRequest? apiRequest)
    {
        Snapshot snapshot = update(ctx, baseSnapshot, new SnapshotChange
        {
            ApiRequest = apiRequest,
            FileChanges = fileChanges,
            FS = apiRequest?.FileSystem,
            FileSystemOverride = apiRequest?.FileSystem is not null,
            ReplaceFileSystem = apiRequest is { ReplaceFileSystem: true },
            NewConfig = apiRequest?.UserPreferences,
            Request = apiRequest is not null && !apiRequest.PrepareAutoImports.IsEmpty()
                ? baseSnapshot.autoImportsRequest(apiRequest.PrepareAutoImports)
                : new ResourceRequest(),
        });
        return (snapshot, snapshot.apiError);
    }

    /// <summary>
    /// update derives a snapshot from baseSnapshot without adopting it as any
    /// canonical session state or performing session side effects.
    /// </summary>
    internal Snapshot update(Context ctx, Snapshot baseSnapshot, SnapshotChange change) => baseSnapshot.Clone(ctx, change, baseSnapshot.overlays(), null, null);

    /// <summary>
    /// CloneSnapshotWithAutoImports derives a snapshot with auto-import preparation without
    /// adopting the clone in the background.
    /// </summary>
    public Snapshot CloneSnapshotWithAutoImports(Context ctx, Snapshot baseSnapshot, DocumentUri uri, Logging.Logger? logger) => baseSnapshot.Clone(
        ctx,
        new SnapshotChange
        {
            Reason = UpdateReason.RequestedLanguageServiceWithAutoImports,
            FS = baseSnapshot.fs.fs,
            FileSystemOverride = baseSnapshot.fileSystemOverride,
            Request = baseSnapshot.autoImportsRequest(uri),
        },
        baseSnapshot.overlays(),
        logger,
        null);

    internal Snapshot newRootSnapshot(ulong id, bool relativePatternSupport)
    {
        var fs = new SnapshotFS(new OverlayFS(hostFS, [], options.PositionEncoding));
        return new Snapshot(this, id, fs)
        {
            ProjectCollection = new ProjectCollection(caseSensitivity, []),
            ConfigFileRegistry = new ConfigFileRegistry(),
            userPreferences = UserPreferences.Default,
            autoImportsWatch = new WatchedFiles<Dictionary<PathKey, RootedDirectoryPath>>(
                "auto-import",
                WatchKind.Create | WatchKind.Change | WatchKind.Delete,
                relativePatternSupport,
                static nodeModulesDirs =>
                {
                    var patterns = new List<string>();
                    foreach (RootedDirectoryPath dir in nodeModulesDirs?.Values ?? (IEnumerable<RootedDirectoryPath>)[]) patterns.Add(WatchUtil.GetRecursiveGlobPattern(dir));
                    patterns.Sort(StringUtil.CompareCodePoints);
                    return new PatternsAndIgnored { patternsInsideWorkspace = patterns };
                }),
        };
    }

    public RootedDirectoryPath GetCurrentDirectory() => options.CurrentDirectory;

    public RootedDirectoryPath DefaultLibraryPath() => options.DefaultLibraryPath;

    /// <summary>Go: <c>(*SnapshotHost).Close</c>.</summary>
    protected void CloseHost() => contentMapperHost?.Close();
}

// Ported from TypeScript v7.1.2: tsc/internal/project/autoimport.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Projects;

/// <summary>
/// Go: <c>autoImportBuilderFS</c>. We want to avoid long-term caching of files referenced only by auto-imports, so
/// this does not collect more files into the cacheFiles of the <see cref="SnapshotFSBuilder"/>. (Note the reason we can't
/// just use the finalized SnapshotFS is that changed files not read during other parts of the snapshot clone will be
/// marked as dirty, but not yet refreshed from the source filesystem.)
/// </summary>
internal sealed class AutoImportBuilderFS(SnapshotFSBuilder snapshotFSBuilder) : FileSource
{
    private readonly SyncMap<PathKey, FileHandle?> untrackedFiles = new();

    public IFS FS() => snapshotFSBuilder.fs;

    public FileHandle? GetFile(RootedFilePath fileName) => GetFileByPath(fileName, snapshotFSBuilder.fs.CaseSensitivity().PathKey(fileName.AsPath()));

    public FileHandle? GetFileByPath(RootedFilePath fileName, PathKey path)
    {
        if (snapshotFSBuilder.cacheFiles.Load(path) is ({ } cachedFile, true)) return snapshotFSBuilder.ReloadEntryIfNeeded(cachedFile);
        if (untrackedFiles.TryLoad(path, out FileHandle? known)) return known;
        return untrackedFiles.LoadOrStore(path, snapshotFSBuilder.fs.GetFileByPath(fileName, path)).actual;
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => snapshotFSBuilder.GetAccessibleEntries(path);

    public bool FileExists(RootedFilePath fileName, PathKey path) => snapshotFSBuilder.FileExists(fileName, path);
}

/// <summary>
/// Go: <c>autoImportRegistryCloneHost</c>. What the auto-import registry needs from a session, for one update of the
/// registry. Files come from the parse cache, which programs use as well, and go back to it when the update is done.
/// </summary>
internal sealed class SnapshotAutoImportHost(ProjectCollection projectCollection, ParseCache parseCache, SnapshotFSBuilder snapshotFSBuilder) : RegistryCloneHost
{
    private readonly SourceFS fs = new(false, new AutoImportBuilderFS(snapshotFSBuilder));
    private readonly Lock filesMu = new();
    private readonly List<ParseCacheKey> files = [];

    public IFS FS() => fs;

    public (ProjectID projectID, Program program) GetDefaultProject(PathKey path) =>
        projectCollection.GetDefaultProject(path) is { } project ? (project.ID(), project.GetProgram()) : ((ProjectID)null!, null!);

    public Program GetProgramForProject(ProjectID projectID) =>
        projectCollection.GetProject(projectID is ID id ? id : throw new InvalidOperationException($"unexpected project ID type {projectID.GetType()}"))?.GetProgram()!;

    public InfoCacheEntry GetPackageJson(RootedFilePath fileName)
    {
        // !!! ref-counted shared cache
        RootedDirectoryPath packageDirectory = fileName.Directory();
        PackageDirectory cachePackageDirectory = PackageDirectory.NewPackageDirectory(packageDirectory, fs.CaseSensitivity());
        if (fs.GetFile(fileName) is not { } fh)
        {
            return new InfoCacheEntry { DirectoryExists = fs.DirectoryExists(packageDirectory), PackageDirectory = cachePackageDirectory };
        }
        (Fields fields, Exception? err) = PackageJsonUtil.Parse(fh.Content());
        return new InfoCacheEntry
        {
            DirectoryExists = true,
            PackageDirectory = cachePackageDirectory,
            Contents = err is null ? new PackageJson { Fields = fields, Parseable = true } : new PackageJson { Parseable = false },
        };
    }

    public SourceFile? GetSourceFile(RootedFilePath fileName, PathKey path)
    {
        if (fs.GetFile(fileName) is not { } fh) return null;
        var key = new ParseCacheKey(new SourceFileParseOptions { FileName = fh.FileName(), PathKey = path }, fh.Hash(), fh.Kind());
        SourceFile result = parseCache.Acquire(key, fh);
        lock (filesMu) files.Add(key);
        return result;
    }

    public void Dispose()
    {
        lock (filesMu)
        {
            foreach (ParseCacheKey key in files) parseCache.Deref(key);
            files.Clear();
        }
    }
}

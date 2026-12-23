// Ported from TypeScript v7.1.2: tsc/internal/project/autoimport.go (the clone host; the file system and the cache of
// parsed files are the caller's)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using TsSharp.Ast;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.PackageJsonParsing;
using TsSharp.Parsing;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Projects;

/// <summary>
/// What the auto-import registry needs from a session, for one update of the registry: files are parsed once per instance.
/// </summary>
/// <param name="fs">With the open files, as the editor has them.</param>
/// <param name="getDefaultProject">The project of a file, or (null, null).</param>
/// <param name="getProgram">The program of a project, or null if the project is gone.</param>
internal sealed class AutoImportRegistryCloneHost(IFS fs, Func<PathKey, (ProjectID, Program)> getDefaultProject, Func<ProjectID, Program> getProgram)
    : RegistryCloneHost
{
    private readonly ConcurrentDictionary<PathKey, SourceFile> files = new();

    public IFS FS() => fs;

    public (ProjectID projectID, Program program) GetDefaultProject(PathKey path) => getDefaultProject(path);

    public Program GetProgramForProject(ProjectID projectID) => getProgram(projectID);

    public InfoCacheEntry GetPackageJson(RootedFilePath fileName)
    {
        var (content, ok) = fs.ReadFile(fileName);
        var packageDirectory = fileName.Directory();
        var cachePackageDirectory = PackageDirectory.NewPackageDirectory(packageDirectory, fs.CaseSensitivity());
        if (!ok)
        {
            return new InfoCacheEntry
            {
                DirectoryExists = fs.DirectoryExists(packageDirectory),
                PackageDirectory = cachePackageDirectory,
            };
        }
        var (fields, err) = PackageJsonUtil.Parse(content);
        return new InfoCacheEntry
        {
            DirectoryExists = true,
            PackageDirectory = cachePackageDirectory,
            Contents = err != null ? new PackageJson { Parseable = false } : new PackageJson { Fields = fields, Parseable = true },
        };
    }

    public SourceFile GetSourceFile(RootedFilePath fileName, PathKey path)
    {
        if (files.TryGetValue(path, out var file))
        {
            return file;
        }
        var (text, ok) = fs.ReadFile(fileName);
        if (!ok)
        {
            return null;
        }
        file = ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = fileName, PathKey = path }, text, Core.CoreUtil.GetScriptKindFromFileName(fileName));
        // Two threads may parse the same file; all get the first result, because symbols are compared by identity.
        return files.GetOrAdd(path, file);
    }

    public void Dispose()
    {
    }
}

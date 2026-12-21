// Ported from TypeScript v7.1.2: tsc/internal/compiler/host.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Parsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.CachedVfs;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.CompilerHost</c>.</summary>
public interface CompilerHost
{
    IFS FS();
    RootedDirectoryPath DefaultLibraryPath();
    void Trace(Message msg, params object[] args);
    SourceFile GetSourceFile(SourceFileParseOptions opts);

    /// <summary>
    /// GetContentMappedSourceFiles produces the source file for a content-mapped (foreign) file by running the given
    /// mapper's transform on the file's content. The caller resolves the mapper (and owns the failure accounting), so
    /// implementations must use it as-is. It returns no files if the file cannot be read, or an error if the transform
    /// fails or the mapper produces invalid position mappings. Implementations may cache successful results.
    /// </summary>
    (SourceFiles files, Exception err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper);

    /// <summary>
    /// ContentMapperProject returns the project-scoped content mapper used by this host, or null when the command line
    /// has no content mappers. The project owns transform identity and lifecycle state.
    /// </summary>
    Project ContentMapperProject();

    ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path);
}

/// <summary>Go: <c>compiler.compilerHost</c>.</summary>
internal sealed class compilerHost : CompilerHost
{
    internal IFS fs;
    internal RootedDirectoryPath defaultLibraryPath;
    internal ExtendedConfigCache extendedConfigCache;
    internal Action<Message, object[]> trace;
    internal Project contentMapperProject;

    public IFS FS() => fs;

    public RootedDirectoryPath DefaultLibraryPath() => defaultLibraryPath;

    public void Trace(Message msg, params object[] args) => trace(msg, args);

    public SourceFile GetSourceFile(SourceFileParseOptions opts)
    {
        var (text, ok) = FS().ReadFile(opts.FileName);
        if (!ok)
        {
            return null;
        }
        return ParserUtil.ParseSourceFile(opts, text, CoreUtil.EnsureScriptKindFromFileName(opts.FileName));
    }

    public (SourceFiles files, Exception err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper)
    {
        if (contentMapperProject == null)
        {
            return (default, ContentMapperUtil.ErrProjectUnavailable);
        }
        var (content, ok) = FS().ReadFile(parseOptions.FileName);
        if (!ok)
        {
            return (default, null);
        }
        var (files, err) = ContentMapperUtil.TransformAndParse(parseOptions, content, mapper, contentMapperProject);
        if (err == null)
        {
            err = ContentMapperUtil.CheckSupplementalFileNameCollisions(files, FS().FileExists);
        }
        return (files, err);
    }

    public Project ContentMapperProject() => contentMapperProject;

    public ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path)
    {
        var (commandLine, _) = TsOptionsUtil.GetParsedCommandLineOfConfigFilePath(fileName, path, null, null /*optionsRaw*/, TsOptionsUtil.NewDefaultParseConfigHost(fs), extendedConfigCache);
        return commandLine;
    }
}

public static partial class CompilerUtil
{
    /// <summary>Go: <c>compiler.NewCachedFSCompilerHost</c>.</summary>
    public static CompilerHost NewCachedFSCompilerHost(
        IFS fs,
        RootedDirectoryPath defaultLibraryPath,
        ExtendedConfigCache extendedConfigCache,
        Action<Message, object[]> trace,
        Project contentMapperProject) =>
        NewCompilerHost(CachedFS.From(fs), defaultLibraryPath, extendedConfigCache, trace, contentMapperProject);

    /// <summary>Go: <c>compiler.NewCompilerHost</c>.</summary>
    public static CompilerHost NewCompilerHost(
        IFS fs,
        RootedDirectoryPath defaultLibraryPath,
        ExtendedConfigCache extendedConfigCache,
        Action<Message, object[]> trace,
        Project contentMapperProject)
    {
        trace ??= static (msg, args) => { };
        return new compilerHost
        {
            fs = fs,
            defaultLibraryPath = defaultLibraryPath,
            extendedConfigCache = extendedConfigCache,
            trace = trace,
            contentMapperProject = contentMapperProject,
        };
    }
}

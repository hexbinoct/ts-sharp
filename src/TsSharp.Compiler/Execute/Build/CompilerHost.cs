// Ported from TypeScript v7.1.2: tsc/internal/execute/build/compilerHost.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.DiagnosticMessages;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Execute.Build;

/// <summary>Go: <c>build.compilerHost</c>.</summary>
internal sealed class compilerHost : CompilerHost
{
    internal buildHost host;
    internal Action<Message, object[]> trace;
    internal Project contentMapperProject;

    public IFS FS() => host.FS();

    public RootedDirectoryPath DefaultLibraryPath() => host.DefaultLibraryPath();

    public void Trace(Message msg, params object[] args) => trace(msg, args);

    public SourceFile GetSourceFile(SourceFileParseOptions opts) => host.GetSourceFile(opts);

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

    public ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path) => host.GetResolvedProjectReference(fileName, path);
}

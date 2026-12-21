// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/parsedbuildcommandline.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>type ParsedBuildCommandLine struct</c>.</summary>
public sealed class ParsedBuildCommandLine
{
    public BuildOptions BuildOptions = null!; // json:"buildOptions"
    public CompilerOptions CompilerOptions = null!; // json:"compilerOptions"
    public List<string> Projects = []; // json:"projects"
    public List<Diagnostic> Errors = []; // json:"errors"
    public object? Raw; // json:"raw"

    internal RootedDirectoryPath CurrentDirectory;

    private RootedFilePath[]? _resolvedProjectPaths;
    private bool _resolvedProjectPathsDone;
    private readonly Lock _resolvedProjectPathsLock = new();

    private TsSharp.Localization.Locale _locale;
    private bool _localeDone;
    private readonly Lock _localeLock = new();

    /// <summary>Go: <c>(*ParsedBuildCommandLine).ResolvedProjectPaths</c>.</summary>
    public RootedFilePath[] ResolvedProjectPaths()
    {
        lock (_resolvedProjectPathsLock)
        {
            if (!_resolvedProjectPathsDone)
            {
                var result = new RootedFilePath[Projects.Count];
                for (int i = 0; i < result.Length; i++)
                {
                    result[i] = CoreUtil.ResolveConfigFileNameOfProjectReference(CurrentDirectory.ResolveFile(Projects[i]).AsPath());
                }
                _resolvedProjectPaths = result;
                _resolvedProjectPathsDone = true;
            }
            return _resolvedProjectPaths!;
        }
    }

    /// <summary>Go: <c>(*ParsedBuildCommandLine).Locale</c>.</summary>
    public TsSharp.Localization.Locale Locale()
    {
        lock (_localeLock)
        {
            if (!_localeDone)
            {
                (_locale, _) = TsSharp.Localization.LocaleUtil.Parse(CompilerOptions.Locale);
                _localeDone = true;
            }
            return _locale;
        }
    }
}

// SHIM (lane tsoptions): stands for tsc/internal/outputpaths (no lane owns it yet; expected namespace TsSharp.OutputPaths,
// class OutputPathsUtil). Delete when the real port lands on main.
// Ported from TypeScript v7.1.2: tsc/internal/outputpaths/outputpaths.go, commonsourcedirectory.go (signatures only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.OutputPaths;

/// <summary>Go: <c>outputpaths.OutputPathsHost</c>.</summary>
public interface OutputPathsHost
{
    RootedDirectoryPath CommonSourceDirectory();

    string ContentMapperExtensionForFileName(RootedFilePath fileName);

    ExtensionRewrite[]? ContentMapperExtensionRewrites();

    CaseSensitivity CaseSensitivity();
}

public static partial class OutputPathsUtil
{
    public static RootedDirectoryPath GetCommonSourceDirectory(CompilerOptions options, Func<RootedFilePath[]?> files, RootedDirectoryPath currentDirectory,
        CaseSensitivity caseSensitivity, Func<RootedFilePath[]?, RootedDirectoryPath, bool>? checkSourceFilesBelongToPath) =>
        throw new NotImplementedException("port: outputpaths/commonsourcedirectory.go:GetCommonSourceDirectory (unowned)");

    public static RootedFilePath GetOutputDeclarationFileNameWorker(RootedFilePath inputFileName, CompilerOptions options, OutputPathsHost host) =>
        throw new NotImplementedException("port: outputpaths/outputpaths.go:GetOutputDeclarationFileNameWorker (unowned)");

    public static RootedFilePath GetOutputJSFileName(RootedFilePath inputFileName, CompilerOptions options, OutputPathsHost host) =>
        throw new NotImplementedException("port: outputpaths/outputpaths.go:GetOutputJSFileName (unowned)");

    public static RootedFilePath GetSourceMapFilePath(RootedFilePath jsFilePath, CompilerOptions options) =>
        throw new NotImplementedException("port: outputpaths/outputpaths.go:GetSourceMapFilePath (unowned)");

    public static RootedFilePath GetBuildInfoFileName(CompilerOptions options, CaseSensitivity caseSensitivity) =>
        throw new NotImplementedException("port: outputpaths/outputpaths.go:GetBuildInfoFileName (unowned)");
}

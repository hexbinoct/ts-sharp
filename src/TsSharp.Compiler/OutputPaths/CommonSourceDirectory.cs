// Ported from TypeScript v7.1.2: tsc/internal/outputpaths/commonsourcedirectory.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.OutputPathing;

public static partial class OutputPathsUtil
{
    /// <summary>Go: <c>outputpaths.computeCommonSourceDirectoryOfFilenames</c>.</summary>
    internal static RootedDirectoryPath ComputeCommonSourceDirectoryOfFilenames(RootedFilePath[]? fileNames, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        if (fileNames is null || fileNames.Length == 0)
        {
            // Can happen when all input files are .d.ts files.
            return currentDirectory;
        }
        return caseSensitivity.CommonDirectoryOfFiles(fileNames);
    }

    /// <summary>Go: <c>outputpaths.GetComputedCommonSourceDirectory</c>.</summary>
    public static RootedDirectoryPath GetComputedCommonSourceDirectory(RootedFilePath[]? emittedFiles, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity) =>
        ComputeCommonSourceDirectoryOfFilenames(emittedFiles, currentDirectory, caseSensitivity);

    /// <summary>Go: <c>outputpaths.GetCommonSourceDirectory</c>.</summary>
    public static RootedDirectoryPath GetCommonSourceDirectory(CompilerOptions options, Func<RootedFilePath[]?> files, RootedDirectoryPath currentDirectory,
        CaseSensitivity caseSensitivity, Func<RootedFilePath[]?, RootedDirectoryPath, bool>? checkSourceFilesBelongToPath)
    {
        RootedDirectoryPath commonSourceDirectory;
        if (!options.RootDir.IsEmpty)
        {
            // If a rootDir is specified use it as the commonSourceDirectory
            commonSourceDirectory = options.RootDir;
            if (checkSourceFilesBelongToPath is not null)
            {
                checkSourceFilesBelongToPath(files(), commonSourceDirectory);
            }
        }
        else if (!options.ConfigFilePath.IsEmpty)
        {
            // If the rootDir is not specified, then the common source directory is the directory of the config file.
            commonSourceDirectory = options.ConfigFilePath.Directory();
            if (checkSourceFilesBelongToPath is not null)
            {
                checkSourceFilesBelongToPath(files(), commonSourceDirectory);
            }
        }
        else
        {
            commonSourceDirectory = ComputeCommonSourceDirectoryOfFilenames(files(), currentDirectory, caseSensitivity);
        }
        return commonSourceDirectory;
    }
}

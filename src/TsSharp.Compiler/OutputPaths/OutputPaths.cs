// Ported from TypeScript v7.1.2: tsc/internal/outputpaths/outputpaths.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.OutputPathing;

/// <summary>Go: <c>outputpaths.OutputPathsHost</c>.</summary>
public interface OutputPathsHost
{
    RootedDirectoryPath CommonSourceDirectory();

    string ContentMapperExtensionForFileName(RootedFilePath fileName);

    ExtensionRewrite[]? ContentMapperExtensionRewrites();

    CaseSensitivity CaseSensitivity();
}

/// <summary>Go: <c>outputpaths.OutputPaths</c>.</summary>
public sealed class OutputPaths : TsSharp.Transformers.Declarations.OutputPaths
{
    internal RootedFilePath jsFilePath;
    internal RootedFilePath sourceMapFilePath;
    internal RootedFilePath declarationFilePath;
    internal RootedFilePath declarationMapPath;
    internal RootedFilePath externalOutputFilePath;

    /// <summary>Go: <c>(*OutputPaths).DeclarationFilePath</c> — implements declarations.OutputPaths.</summary>
    public RootedFilePath DeclarationFilePath() => declarationFilePath;

    /// <summary>Go: <c>(*OutputPaths).JsFilePath</c> — implements declarations.OutputPaths.</summary>
    public RootedFilePath JsFilePath() => jsFilePath;

    public RootedFilePath SourceMapFilePath() => sourceMapFilePath;

    public RootedFilePath DeclarationMapPath() => declarationMapPath;

    public RootedFilePath ExternalOutputFilePath() => externalOutputFilePath;
}

/// <summary>Go: <c>outputpaths.ForceEmitPaths</c>.</summary>
public struct ForceEmitPaths
{
    public bool Dts;
    public bool Js;
    public bool DeclarationMap;
}

public static partial class OutputPathsUtil
{
    /// <summary>Go: <c>outputpaths.GetOutputPathsFor</c>.</summary>
    public static OutputPaths GetOutputPathsFor(SourceFile sourceFile, CompilerOptions options, OutputPathsHost host, ForceEmitPaths force)
    {
        RootedFilePath fileName = sourceFile.FileName();
        RootedFilePath ownOutputFilePath = GetOwnEmitOutputFilePathForFileName(fileName, options, host, GetOutputExtensionForFileName(fileName, options.Jsx));
        bool isJsonFile = AstUtil.IsJsonSourceFile(sourceFile);
        // If json file emits to the same location skip writing it, if emitDeclarationOnly skip writing it
        bool isJsonEmittedToSameLocation = isJsonFile &&
            host.CaseSensitivity().CompareFilePaths(fileName, ownOutputFilePath) == 0;
        var paths = new OutputPaths();
        if (sourceFile.ContentMapper() != "")
        {
            paths.externalOutputFilePath = GetExternalOutputFileName(sourceFile.FileName(), options, host);
        }
        if (sourceFile.ContentMapper() == "" && (force.Js || options.EmitDeclarationOnly != Tristate.TSTrue) && !isJsonEmittedToSameLocation)
        {
            paths.jsFilePath = ownOutputFilePath;
            if (!AstUtil.IsJsonSourceFile(sourceFile))
            {
                paths.sourceMapFilePath = GetSourceMapFilePath(paths.jsFilePath, options);
            }
        }
        if (force.Dts || options.GetEmitDeclarations() && !isJsonFile)
        {
            paths.declarationFilePath = GetDeclarationEmitOutputFilePathForFileName(fileName, options, host);
            if (options.GetAreDeclarationMapsEnabled() || force.DeclarationMap && options.DeclarationMap.IsTrue())
            {
                paths.declarationMapPath = paths.declarationFilePath.AppendSuffix(".map");
            }
        }
        return paths;
    }

    /// <summary>Go: <c>outputpaths.ForEachEmittedFile</c>.</summary>
    public static bool ForEachEmittedFile(
        OutputPathsHost host,
        CompilerOptions options,
        Func<OutputPaths, SourceFile, bool> action,
        SourceFile[]? sourceFiles,
        SourceFile[]? externalOutputSourceFiles,
        bool forceDtsEmit)
    {
        var seen = new HashSet<SourceFile>(sourceFiles?.Length ?? 0, ReferenceEqualityComparer.Instance);
        foreach (SourceFile sourceFile in sourceFiles.AsSpan())
        {
            seen.Add(sourceFile);
            if (action(GetOutputPathsFor(sourceFile, options, host, new ForceEmitPaths { Dts = forceDtsEmit }), sourceFile))
            {
                return true;
            }
        }
        foreach (SourceFile sourceFile in externalOutputSourceFiles.AsSpan())
        {
            if (seen.Contains(sourceFile))
            {
                continue;
            }
            var paths = new OutputPaths { externalOutputFilePath = GetExternalOutputFileName(sourceFile.FileName(), options, host) };
            if (action(paths, sourceFile))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Go: <c>outputpaths.GetOutputJSFileName</c>.</summary>
    public static RootedFilePath GetOutputJSFileName(RootedFilePath inputFileName, CompilerOptions options, OutputPathsHost host)
    {
        if (options.EmitDeclarationOnly.IsTrue() || IsContentMappedFileName(inputFileName, host))
        {
            return default;
        }
        RootedFilePath outputFileName = GetOutputJSFileNameWorker(inputFileName, options, host);
        if (!outputFileName.ExtensionIs(TsPathUtil.ExtensionJson) ||
            host.CaseSensitivity().CompareFilePaths(inputFileName, outputFileName) != 0)
        {
            return outputFileName;
        }
        return default;
    }

    /// <summary>Go: <c>outputpaths.isContentMappedFileName</c>.</summary>
    private static bool IsContentMappedFileName(RootedFilePath fileName, OutputPathsHost host) =>
        host.ContentMapperExtensionForFileName(fileName) != "";

    /// <summary>Go: <c>outputpaths.GetOutputJSFileNameWorker</c>.</summary>
    public static RootedFilePath GetOutputJSFileNameWorker(RootedFilePath inputFileName, CompilerOptions options, OutputPathsHost host) =>
        GetOutputFileNameWithoutChangingExtension(inputFileName, options.OutDir, host)
            .ChangeExtension(GetOutputExtensionForFileName(inputFileName, options.Jsx));

    /// <summary>Go: <c>outputpaths.GetOutputDeclarationFileNameWorker</c>.</summary>
    public static RootedFilePath GetOutputDeclarationFileNameWorker(RootedFilePath inputFileName, CompilerOptions options, OutputPathsHost host)
    {
        RootedDirectoryPath dir = options.DeclarationDir;
        if (dir.IsEmpty)
        {
            dir = options.OutDir;
        }
        RootedFilePath path = GetOutputFileNameWithoutChangingExtension(inputFileName, dir, host);
        return ChangeToDeclarationExtensionForSource(path, inputFileName, host);
    }

    /// <summary>Go: <c>outputpaths.GetExternalOutputFileName</c>.</summary>
    public static RootedFilePath GetExternalOutputFileName(RootedFilePath inputFileName, CompilerOptions options, OutputPathsHost host)
    {
        string extension = host.ContentMapperExtensionForFileName(inputFileName);
        if (extension == "")
        {
            return default;
        }
        RootedFilePath outputPath = GetOutputFileNameWithoutChangingExtension(inputFileName, options.OutDir, host);
        (RootedFilePath rewritten, bool ok) = RewriteContentMapperExtension(outputPath, extension, host);
        if (!ok)
        {
            return default;
        }
        return rewritten;
    }

    /// <summary>Go: <c>outputpaths.GetOutputExtension</c>.</summary>
    public static string GetOutputExtension(string fileName, JsxEmit jsx)
    {
        if (TsPathUtil.FileExtensionIs(fileName, TsPathUtil.ExtensionJson))
        {
            return TsPathUtil.ExtensionJson;
        }
        if (jsx == JsxEmit.Preserve && TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionJsx, TsPathUtil.ExtensionTsx]))
        {
            return TsPathUtil.ExtensionJsx;
        }
        if (TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionMts, TsPathUtil.ExtensionMjs]))
        {
            return TsPathUtil.ExtensionMjs;
        }
        if (TsPathUtil.FileExtensionIsOneOf(fileName, [TsPathUtil.ExtensionCts, TsPathUtil.ExtensionCjs]))
        {
            return TsPathUtil.ExtensionCjs;
        }
        return TsPathUtil.ExtensionJs;
    }

    /// <summary>Go: <c>outputpaths.GetOutputExtensionForFileName</c>.</summary>
    public static string GetOutputExtensionForFileName(RootedFilePath fileName, JsxEmit jsx) =>
        GetOutputExtension(fileName.AsString(), jsx);

    /// <summary>Go: <c>outputpaths.getDeclarationEmitOutputFilePathForFileName</c>.</summary>
    internal static RootedFilePath GetDeclarationEmitOutputFilePathForFileName(RootedFilePath file, CompilerOptions options, OutputPathsHost host)
    {
        RootedDirectoryPath outputDir = default;
        if (options.DeclarationDir.AsString().Length > 0)
        {
            outputDir = options.DeclarationDir;
        }
        else if (options.OutDir.AsString().Length > 0)
        {
            outputDir = options.OutDir;
        }
        if (!outputDir.IsEmpty)
        {
            return ChangeToDeclarationExtensionForSource(
                GetSourceFileNameInNewDir(
                    file,
                    outputDir,
                    host.CommonSourceDirectory(),
                    host.CaseSensitivity()),
                file,
                host);
        }
        return ChangeToDeclarationExtension(file, host);
    }

    /// <summary>Go: <c>outputpaths.ChangeToDeclarationExtension</c>.</summary>
    public static RootedFilePath ChangeToDeclarationExtension(RootedFilePath path, OutputPathsHost host) =>
        ChangeToDeclarationExtensionForSource(path, path, host);

    /// <summary>Go: <c>outputpaths.rewriteContentMapperExtension</c>.</summary>
    private static (RootedFilePath path, bool ok) RewriteContentMapperExtension(RootedFilePath path, string extension, OutputPathsHost host)
    {
        ReadOnlySpan<ExtensionRewrite> rewrites = ContentMapperUtil.FilterExtensionRewrites(host.ContentMapperExtensionRewrites(), extension, host.CaseSensitivity());
        return path.RewriteExtension(rewrites, host.CaseSensitivity());
    }

    /// <summary>Go: <c>outputpaths.changeToDeclarationExtensionForSource</c>.</summary>
    private static RootedFilePath ChangeToDeclarationExtensionForSource(RootedFilePath path, RootedFilePath source, OutputPathsHost host)
    {
        string extension = host.ContentMapperExtensionForFileName(source);
        if (extension == "")
        {
            return ChangeToDeclarationExtensionInternal(path);
        }
        (RootedFilePath rewritten, bool ok) = RewriteContentMapperExtension(path, extension, host);
        if (ok)
        {
            return ChangeToDeclarationExtensionInternal(rewritten);
        }
        return path.RemoveExtension(extension).AppendSuffix(".d" + extension + ".ts");
    }

    /// <summary>Go: <c>outputpaths.changeToDeclarationExtension</c>.</summary>
    private static RootedFilePath ChangeToDeclarationExtensionInternal(RootedFilePath path)
    {
        FileNameStem pathWithoutExtension = path.RemoveFileExtension();
        if (pathWithoutExtension.AsString() == path.AsString())
        {
            string extension = path.AnyExtension(default, TsSharp.TsPath.CaseSensitivity.CaseSensitive);
            if (extension != "")
            {
                pathWithoutExtension = path.RemoveExtension(extension);
            }
        }
        return pathWithoutExtension.AppendSuffix(path.DeclarationEmitExtension());
    }

    /// <summary>Go: <c>outputpaths.getOutputFileNameWithoutChangingExtension</c>.</summary>
    private static RootedFilePath GetOutputFileNameWithoutChangingExtension(RootedFilePath inputFileName, RootedDirectoryPath outputDirectory, OutputPathsHost host)
    {
        if (!outputDirectory.IsEmpty)
        {
            (RelativePath relativePath, bool ok) = host.CaseSensitivity().RelativePathFromDirectory(
                host.CommonSourceDirectory(),
                inputFileName);
            if (!ok)
            {
                return inputFileName;
            }
            return outputDirectory.ResolveRelativeFile(relativePath);
        }
        return inputFileName;
    }

    /// <summary>Go: <c>outputpaths.GetSourceFileNameInNewDir</c>.</summary>
    public static RootedFilePath GetSourceFileNameInNewDir(RootedFilePath fileName, RootedDirectoryPath newDirPath, RootedDirectoryPath commonSourceDirectory, CaseSensitivity caseSensitivity)
    {
        if (fileName.AsPath() == commonSourceDirectory.AsPath())
        {
            return fileName;
        }
        (RelativePath relativePath, bool ok) = caseSensitivity.RelativeFilePathFromDirectory(commonSourceDirectory, fileName);
        if (ok)
        {
            return newDirPath.ResolveRelativeFile(relativePath);
        }
        return fileName;
    }

    /// <summary>Go: <c>outputpaths.getOwnEmitOutputFilePathForFileName</c>.</summary>
    private static RootedFilePath GetOwnEmitOutputFilePathForFileName(RootedFilePath fileName, CompilerOptions options, OutputPathsHost host, string extension)
    {
        RootedFilePath emitOutputFilePath;
        if (options.OutDir.AsString().Length > 0)
        {
            emitOutputFilePath = GetSourceFileNameInNewDir(
                fileName,
                options.OutDir,
                host.CommonSourceDirectory(),
                host.CaseSensitivity());
        }
        else
        {
            emitOutputFilePath = fileName;
        }
        return emitOutputFilePath.RemoveFileExtension().AppendSuffix(extension);
    }

    /// <summary>Go: <c>outputpaths.GetSourceMapFilePath</c>.</summary>
    public static RootedFilePath GetSourceMapFilePath(RootedFilePath jsFilePath, CompilerOptions options)
    {
        if (options.SourceMap.IsTrue() && !options.InlineSourceMap.IsTrue())
        {
            return jsFilePath.AppendSuffix(".map");
        }
        return default;
    }

    /// <summary>Go: <c>outputpaths.GetBuildInfoFileName</c>.</summary>
    public static RootedFilePath GetBuildInfoFileName(CompilerOptions options, CaseSensitivity caseSensitivity)
    {
        if (!options.IsIncremental() && !options.Build.IsTrue())
        {
            return default;
        }
        if (!options.TsBuildInfoFile.IsEmpty)
        {
            return options.TsBuildInfoFile;
        }
        if (options.ConfigFilePath.IsEmpty)
        {
            return default;
        }
        RootedFilePath configFileName = options.ConfigFilePath;
        RootedFilePath buildInfoFileName;
        if (!options.OutDir.IsEmpty)
        {
            if (!options.RootDir.IsEmpty)
            {
                (RelativePath relativePath, bool ok) = caseSensitivity.RelativePathFromDirectory(options.RootDir, configFileName);
                if (ok)
                {
                    buildInfoFileName = options.OutDir.ResolveRelativeFile(relativePath);
                }
                else
                {
                    buildInfoFileName = configFileName;
                }
            }
            else
            {
                buildInfoFileName = options.OutDir.ResolveFile(configFileName.BaseName());
            }
        }
        else
        {
            buildInfoFileName = configFileName;
        }
        return buildInfoFileName.RemoveFileExtension().AppendSuffix(TsPathUtil.ExtensionTsBuildInfo);
    }
}

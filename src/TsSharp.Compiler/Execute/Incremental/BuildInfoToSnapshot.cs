// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/buildinfotosnapshot.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Execute.Incremental;

public static partial class IncrementalUtil
{
    internal static Snapshot buildInfoToSnapshot(BuildInfo buildInfo, ParsedCommandLine config, CompilerHost host)
    {
        var to = new toSnapshot
        {
            buildInfo = buildInfo,
            buildInfoDirectory = config.GetBuildInfoFileName().Directory(),
        };
        var fileNames = buildInfo.FileNames ?? [];
        to.filePaths = new PathKey[fileNames.Count];
        for (int i = 0; i < fileNames.Count; i++)
        {
            to.filePaths[i] = config.CaseSensitivity().PathKey(ResolveBuildInfoFileName(fileNames[i], to.buildInfoDirectory, host.DefaultLibraryPath()).AsPath());
        }
        to.snapshot.fileOrder = to.filePaths;
        var fileIdsList = buildInfo.FileIdsList ?? [];
        to.filePathSet = new Set<PathKey>[fileIdsList.Count];
        for (int i = 0; i < fileIdsList.Count; i++)
        {
            var fileIdList = fileIdsList[i] ?? [];
            var fileSet = CollectionsUtil.NewSetWithSizeHint<PathKey>(fileIdList.Length);
            foreach (var fileId in fileIdList)
            {
                fileSet.Add(to.filePathKey(fileId));
            }
            to.filePathSet[i] = fileSet;
        }
        to.setCompilerOptions();
        to.setFileInfoAndEmitSignatures();
        to.setReferencedMap();
        to.setChangeFileSet();
        to.setSemanticDiagnostics();
        to.setEmitDiagnostics();
        to.setAffectedFilesPendingEmit();
        if (buildInfo.LatestChangedDtsFile != "")
        {
            to.snapshot.latestChangedDtsFile = to.toAbsoluteFileName(buildInfo.LatestChangedDtsFile);
        }
        to.snapshot.hasErrors = buildInfo.Errors ? Tristate.TSTrue : Tristate.TSFalse;
        to.snapshot.hasSemanticErrors = buildInfo.SemanticErrors;
        to.snapshot.checkPending = buildInfo.CheckPending;
        to.setPackageJsons();
        return to.snapshot;
    }

    internal static RepopulateDiagnosticInfo fromBuildInfoRepopulateInfo(BuildInfoRepopulateInfo info)
    {
        if (info == null)
        {
            return null;
        }
        return new RepopulateDiagnosticInfo
        {
            Kind = info.Kind,
            ModuleReference = info.ModuleReference,
            Mode = info.Mode,
            PackageName = info.PackageName,
        };
    }
}

/// <summary>Go: <c>incremental.toSnapshot</c>.</summary>
internal sealed class toSnapshot
{
    internal BuildInfo buildInfo;
    internal RootedDirectoryPath buildInfoDirectory;
    internal Snapshot snapshot = new();
    internal PathKey[] filePaths;
    internal Set<PathKey>[] filePathSet;

    internal RootedFilePath toAbsoluteFileName(string path) => buildInfoDirectory.ResolveFile(path);

    internal PathKey filePathKey(int fileId) => filePaths[fileId - 1];

    internal Set<PathKey> toFilePathSet(int fileIdListId) => filePathSet[fileIdListId - 1];

    internal List<buildInfoDiagnosticWithFileName> toBuildInfoDiagnosticsWithFileName(BuildInfoDiagnostic[] diagnostics)
    {
        if (diagnostics == null)
        {
            return null;
        }
        var result = new List<buildInfoDiagnosticWithFileName>(diagnostics.Length);
        foreach (var d in diagnostics)
        {
            PathKey file = default;
            if (d.File != 0)
            {
                file = filePathKey(d.File);
            }
            result.Add(new buildInfoDiagnosticWithFileName
            {
                file = file,
                noFile = d.NoFile,
                pos = d.Pos,
                end = d.End,
                code = d.Code,
                category = d.Category,
                source = d.Source,
                messageText = d.MessageText,
                messageKey = d.MessageKey,
                messageArgs = d.MessageArgs,
                messageChain = toBuildInfoDiagnosticsWithFileName(d.MessageChain),
                relatedInformation = toBuildInfoDiagnosticsWithFileName(d.RelatedInformation),
                reportsUnnecessary = d.ReportsUnnecessary,
                reportsDeprecated = d.ReportsDeprecated,
                skippedOnNoEmit = d.SkippedOnNoEmit,
                repopulateInfo = IncrementalUtil.fromBuildInfoRepopulateInfo(d.RepopulateInfo),
            });
        }
        return result;
    }

    internal DiagnosticsOrBuildInfoDiagnosticsWithFileName toDiagnosticsOrBuildInfoDiagnosticsWithFileName(BuildInfoDiagnosticsOfFile dig) => new()
    {
        buildInfoDiagnostics = toBuildInfoDiagnosticsWithFileName(dig.Diagnostics),
    };

    internal void setCompilerOptions()
    {
        snapshot.options = buildInfo.GetCompilerOptions(buildInfoDirectory);
    }

    internal void setFileInfoAndEmitSignatures()
    {
        bool isComposite = snapshot.options.Composite.IsTrue();
        var fileInfos = buildInfo.FileInfos ?? [];
        for (int index = 0; index < fileInfos.Length; index++)
        {
            var path = filePathKey(index + 1);
            var info = fileInfos[index].GetFileInfo();
            snapshot.fileInfos.Store(path, info);
            // Add default emit signature as file's signature
            if (info.signature != "" && isComposite)
            {
                snapshot.emitSignatures.Store(path, new emitSignature { signature = info.signature });
            }
        }
        // Fix up emit signatures
        foreach (var value in buildInfo.EmitSignatures ?? [])
        {
            if (value.noEmitSignature())
            {
                snapshot.emitSignatures.Delete(filePathKey(value.FileId));
            }
            else
            {
                var path = filePathKey(value.FileId);
                snapshot.emitSignatures.Store(path, value.toEmitSignature(path, snapshot.emitSignatures));
            }
        }
    }

    internal void setReferencedMap()
    {
        foreach (var entry in buildInfo.ReferencedMap ?? [])
        {
            snapshot.referencedMap.storeReferences(filePathKey(entry.FileId), toFilePathSet(entry.FileIdListId));
        }
    }

    internal void setChangeFileSet()
    {
        foreach (var fileId in buildInfo.ChangeFileSet ?? [])
        {
            var filePath = filePathKey(fileId);
            snapshot.changedFilesSet.Add(filePath);
        }
    }

    internal void setSemanticDiagnostics()
    {
        snapshot.fileInfos.Range((path, info) =>
        {
            // Initialize to have no diagnostics if its not changed file
            if (!snapshot.changedFilesSet.Has(path))
            {
                snapshot.semanticDiagnosticsPerFile.Store(path, new DiagnosticsOrBuildInfoDiagnosticsWithFileName());
            }
            return true;
        });
        foreach (var diagnostic in buildInfo.SemanticDiagnosticsPerFile ?? [])
        {
            if (diagnostic.FileId != 0)
            {
                var filePath = filePathKey(diagnostic.FileId);
                snapshot.semanticDiagnosticsPerFile.Delete(filePath); // does not have cached diagnostics
            }
            else
            {
                var filePath = filePathKey(diagnostic.Diagnostics.FileId);
                snapshot.semanticDiagnosticsPerFile.Store(filePath, toDiagnosticsOrBuildInfoDiagnosticsWithFileName(diagnostic.Diagnostics));
            }
        }
    }

    internal void setEmitDiagnostics()
    {
        foreach (var diagnostic in buildInfo.EmitDiagnosticsPerFile ?? [])
        {
            var filePath = filePathKey(diagnostic.FileId);
            snapshot.emitDiagnosticsPerFile.Store(filePath, toDiagnosticsOrBuildInfoDiagnosticsWithFileName(diagnostic));
        }
    }

    internal void setAffectedFilesPendingEmit()
    {
        if ((buildInfo.AffectedFilesPendingEmit?.Count ?? 0) == 0)
        {
            return;
        }
        var ownOptionsEmitKind = IncrementalUtil.GetFileEmitKind(snapshot.options);
        foreach (var pendingEmit in buildInfo.AffectedFilesPendingEmit)
        {
            snapshot.affectedFilesPendingEmit.Store(filePathKey(pendingEmit.FileId), pendingEmit.EmitKind == 0 ? ownOptionsEmitKind : pendingEmit.EmitKind);
        }
    }

    internal void setPackageJsons()
    {
        if (buildInfo.PackageJsons != null)
        {
            snapshot.packageJsons = [.. CoreUtil.Map(buildInfo.PackageJsons, toAbsoluteFileName)];
        }
        else
        {
            snapshot.packageJsons = [];
        }
        if (buildInfo.MissingPackageJsons != null)
        {
            snapshot.missingPackageJsons = [.. CoreUtil.Map(buildInfo.MissingPackageJsons, toAbsoluteFileName)];
        }
        else
        {
            snapshot.missingPackageJsons = [];
        }
    }
}

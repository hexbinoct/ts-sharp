// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/snapshottobuildinfo.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using CompilerProgram = TsSharp.Compiling.Program;

namespace TsSharp.Execute.Incremental;

public static partial class IncrementalUtil
{
    internal static (BuildInfo buildInfo, Exception err) snapshotToBuildInfo(Snapshot snapshot, CompilerProgram program, RootedFilePath buildInfoFileName)
    {
        var (contentMapperIdentities, err) = ContentMapperIdentities(program.ContentMapperProject());
        if (err != null)
        {
            return (null, err);
        }
        var buildInfo = new BuildInfo
        {
            Version = CoreUtil.Version(),
            ContentMapperIdentities = contentMapperIdentities,
        };
        var to = new toBuildInfo
        {
            snapshot = snapshot,
            program = program,
            buildInfo = buildInfo,
            buildInfoDirectory = buildInfoFileName.Directory(),
            caseSensitivity = program.CaseSensitivity(),
        };

        if (snapshot.options.IsIncremental())
        {
            to.collectRootFiles();
            to.setFileInfoAndEmitSignatures();
            to.setRootOfIncrementalProgram();
            to.setCompilerOptions();
            to.setReferencedMap();
            to.setChangeFileSet();
            to.setSemanticDiagnostics();
            to.setEmitDiagnostics();
            to.setAffectedFilesPendingEmit();
            if (!snapshot.latestChangedDtsFile.IsEmpty)
            {
                buildInfo.LatestChangedDtsFile = to.fileNameRelativeToBuildInfo(snapshot.latestChangedDtsFile);
            }
        }
        else
        {
            to.setRootOfNonIncrementalProgram();
        }
        buildInfo.Errors = snapshot.hasErrors.IsTrue();
        buildInfo.SemanticErrors = snapshot.hasSemanticErrors;
        buildInfo.CheckPending = snapshot.checkPending;
        to.setPackageJsons();
        return (buildInfo, null);
    }

    internal static BuildInfoRepopulateInfo toBuildInfoRepopulateInfo(RepopulateDiagnosticInfo info)
    {
        if (info == null)
        {
            return null;
        }
        return new BuildInfoRepopulateInfo
        {
            Kind = info.Kind,
            ModuleReference = info.ModuleReference ?? "",
            Mode = info.Mode,
            PackageName = info.PackageName ?? "",
        };
    }
}

/// <summary>Go: <c>incremental.toBuildInfo</c>.</summary>
internal sealed class toBuildInfo
{
    internal Snapshot snapshot;
    internal CompilerProgram program;
    internal BuildInfo buildInfo;
    internal RootedDirectoryPath buildInfoDirectory;
    internal CaseSensitivity caseSensitivity;
    internal readonly Dictionary<PathKey, int> fileNameToFileId = new();
    internal readonly Dictionary<int[], int> fileNamesToFileIdListId = new(new fileIdListComparer()); // Go: the ids as text, "1,2,3"
    internal readonly Dictionary<SourceFile, PathKey> roots = new(ReferenceEqualityComparer.Instance);

    internal string relativeToBuildInfo(RootedPath path)
    {
        var (relativePath, ok) = caseSensitivity.RelativePathFromDirectory(buildInfoDirectory, TsPathUtil.RootedFilePathFromPath(path));
        if (ok)
        {
            return relativePath.AsModuleSpecifier().AsString();
        }
        return path.AsString();
    }

    internal string fileNameRelativeToBuildInfo(RootedFilePath path)
    {
        var (relativePath, ok) = caseSensitivity.RelativePathFromDirectory(buildInfoDirectory, path);
        if (ok)
        {
            return relativePath.AsModuleSpecifier().AsString();
        }
        return path.AsString();
    }

    internal string serializedPathKeyRelativeToBuildInfo(PathKey path) =>
        TsPathUtil.EnsurePathIsNonModuleName(TsPathUtil.GetRelativePathFromDirectory(
            buildInfoDirectory.AsString(),
            path.AsString(),
            caseSensitivity));

    internal int toFileId(PathKey path)
    {
        fileNameToFileId.TryGetValue(path, out int fileId);
        if (fileId == 0)
        {
            buildInfo.FileNames ??= [];
            var libFile = program.GetDefaultLibFile(path);
            if (libFile != null && !libFile.Replaced)
            {
                buildInfo.FileNames.Add(libFile.Name);
            }
            else
            {
                buildInfo.FileNames.Add(serializedPathKeyRelativeToBuildInfo(path));
            }
            fileId = buildInfo.FileNames.Count;
            fileNameToFileId[path] = fileId;
        }
        return fileId;
    }

    private sealed class fileIdListComparer : IEqualityComparer<int[]>
    {
        public bool Equals(int[] a, int[] b) => a.AsSpan().SequenceEqual(b);

        public int GetHashCode(int[] ids)
        {
            var hash = new HashCode();
            hash.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(ids.AsSpan()));
            return hash.ToHashCode();
        }
    }

    internal int toFileIdListId(Set<PathKey> set)
    {
        // Go collects the set's keys in map order; the referenced files all have ids already (they are program files),
        // so the order only matters if one does not.
        var keys = new List<PathKey>(set.Keys() ?? []);
        if (!keys.TrueForAll(fileNameToFileId.ContainsKey))
        {
            keys.Sort(static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        }
        var fileIds = new int[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            fileIds[i] = toFileId(keys[i]);
        }
        Array.Sort(fileIds);
        fileNamesToFileIdListId.TryGetValue(fileIds, out int fileIdListId);
        if (fileIdListId == 0)
        {
            buildInfo.FileIdsList ??= [];
            buildInfo.FileIdsList.Add(fileIds);
            fileIdListId = buildInfo.FileIdsList.Count;
            fileNamesToFileIdListId[fileIds] = fileIdListId;
        }
        return fileIdListId;
    }

    internal object toRelativeToBuildInfoCompilerOptionValue(CommandLineOption option, object v)
    {
        if (option.Kind == CommandLineOptionKind.List)
        {
            if (option.Elements().PathKind.IsRooted())
            {
                switch (v)
                {
                    case RootedFilePath[] paths:
                        return Array.ConvertAll(paths, path => relativeToBuildInfo(path.AsPath()));
                    case RootedDirectoryPath[] paths:
                        return Array.ConvertAll(paths, path => relativeToBuildInfo(path.AsPath()));
                }
            }
        }
        else if (option.PathKind.IsRooted())
        {
            switch (v)
            {
                case RootedFilePath path:
                    if (!path.IsEmpty)
                    {
                        return relativeToBuildInfo(path.AsPath());
                    }
                    break;
                case RootedDirectoryPath path:
                    if (!path.IsEmpty)
                    {
                        return relativeToBuildInfo(path.AsPath());
                    }
                    break;
                case RootedPath path:
                    if (!path.IsEmpty)
                    {
                        return relativeToBuildInfo(path);
                    }
                    break;
            }
        }
        return v;
    }

    internal BuildInfoDiagnostic[] toBuildInfoDiagnosticsFromFileNameDiagnostics(List<buildInfoDiagnosticWithFileName> diagnostics) =>
        CoreUtil.Map(diagnostics, d =>
        {
            int file = 0;
            if (!d.file.IsEmpty)
            {
                file = toFileId(d.file);
            }
            return new BuildInfoDiagnostic
            {
                File = file,
                NoFile = d.noFile,
                Pos = d.pos,
                End = d.end,
                Code = d.code,
                Category = d.category,
                Source = d.source ?? "",
                MessageText = d.messageText ?? "",
                MessageKey = d.messageKey ?? "",
                MessageArgs = d.messageArgs,
                MessageChain = toBuildInfoDiagnosticsFromFileNameDiagnostics(d.messageChain),
                RelatedInformation = toBuildInfoDiagnosticsFromFileNameDiagnostics(d.relatedInformation),
                ReportsUnnecessary = d.reportsUnnecessary,
                ReportsDeprecated = d.reportsDeprecated,
                SkippedOnNoEmit = d.skippedOnNoEmit,
                RepopulateInfo = IncrementalUtil.toBuildInfoRepopulateInfo(d.repopulateInfo),
            };
        });

    internal BuildInfoDiagnostic[] toBuildInfoDiagnosticsFromDiagnostics(PathKey filePath, IReadOnlyList<Diagnostic> diagnostics)
    {
        if (diagnostics == null)
        {
            return null;
        }
        var result = new BuildInfoDiagnostic[diagnostics.Count];
        for (int i = 0; i < diagnostics.Count; i++)
        {
            var d = diagnostics[i];
            int file = 0;
            bool noFile = false;
            if (d.File() == null)
            {
                noFile = true;
            }
            else if (d.File().PathKey() != filePath)
            {
                file = toFileId(d.File().PathKey());
            }
            result[i] = new BuildInfoDiagnostic
            {
                File = file,
                NoFile = noFile,
                Pos = IncrementalUtil.utf8Pos(d.File(), d.Loc().Pos),
                End = IncrementalUtil.utf8Pos(d.File(), d.Loc().End),
                Code = d.Code(),
                Category = d.Category(),
                Source = d.Source() ?? "",
                MessageText = d.MessageText() ?? "",
                MessageKey = d.MessageKey() ?? "",
                MessageArgs = d.MessageArgs(),
                MessageChain = toBuildInfoDiagnosticsFromDiagnostics(filePath, d.MessageChain()),
                RelatedInformation = toBuildInfoDiagnosticsFromDiagnostics(filePath, d.RelatedInformation()),
                ReportsUnnecessary = d.ReportsUnnecessary(),
                ReportsDeprecated = d.ReportsDeprecated(),
                SkippedOnNoEmit = d.SkippedOnNoEmit(),
                RepopulateInfo = IncrementalUtil.toBuildInfoRepopulateInfo(d.RepopulateInfo()),
            };
        }
        return result;
    }

    internal BuildInfoDiagnosticsOfFile toBuildInfoDiagnosticsOfFile(PathKey filePath, DiagnosticsOrBuildInfoDiagnosticsWithFileName diags)
    {
        if ((diags.diagnostics?.Length ?? 0) > 0)
        {
            return new BuildInfoDiagnosticsOfFile
            {
                FileId = toFileId(filePath),
                Diagnostics = toBuildInfoDiagnosticsFromDiagnostics(filePath, diags.diagnostics),
            };
        }
        if ((diags.buildInfoDiagnostics?.Count ?? 0) > 0)
        {
            return new BuildInfoDiagnosticsOfFile
            {
                FileId = toFileId(filePath),
                Diagnostics = toBuildInfoDiagnosticsFromFileNameDiagnostics(diags.buildInfoDiagnostics),
            };
        }
        return null;
    }

    internal void collectRootFiles()
    {
        foreach (var fileName in program.CommandLine().FileNames())
        {
            SourceFile file;
            var redirect = program.GetParseFileRedirect(fileName);
            if (!redirect.IsEmpty)
            {
                file = program.GetSourceFile(redirect);
            }
            else
            {
                file = program.GetSourceFile(fileName);
            }
            if (file != null)
            {
                roots[file] = caseSensitivity.PathKey(fileName.AsPath());
            }
        }
    }

    // Go checks this in every build. toFileId has just made the name from the same key, so it cannot fail.
    [System.Diagnostics.Conditional("DEBUG")]
    private void checkFileName(SourceFile file, int fileId)
    {
        if (buildInfo.FileNames[fileId - 1] != serializedPathKeyRelativeToBuildInfo(file.PathKey()))
        {
            var libFile = program.GetDefaultLibFile(file.PathKey());
            if (libFile == null || libFile.Replaced || buildInfo.FileNames[fileId - 1] != libFile.Name)
            {
                throw new InvalidOperationException("File name at index " + (fileId - 1).ToString(CultureInfo.InvariantCulture) + " does not match expected relative path or libName: " + buildInfo.FileNames[fileId - 1] + " != " + serializedPathKeyRelativeToBuildInfo(file.PathKey()));
            }
        }
    }

    internal void setFileInfoAndEmitSignatures()
    {
        buildInfo.FileInfos = CoreUtil.Map(program.GetSourceFiles(), file =>
        {
            var (info, _) = snapshot.fileInfos.Load(file.PathKey());
            int fileId = toFileId(file.PathKey());
            //  tryAddRoot(key, fileId);
            checkFileName(file, fileId);
            if (snapshot.options.Composite.IsTrue())
            {
                if (!AstUtil.IsJsonSourceFile(file) && program.SourceFileMayBeEmitted(file, false))
                {
                    var (emitSignature, loaded) = snapshot.emitSignatures.Load(file.PathKey());
                    if (!loaded)
                    {
                        (buildInfo.EmitSignatures ??= []).Add(new BuildInfoEmitSignature { FileId = fileId });
                    }
                    else if (emitSignature.signature != info.signature)
                    {
                        var incrementalEmitSignature = new BuildInfoEmitSignature { FileId = fileId };
                        if (emitSignature.signature != "")
                        {
                            incrementalEmitSignature.Signature = emitSignature.signature;
                        }
                        else if (emitSignature.signatureWithDifferentOptions[0] == info.signature)
                        {
                            incrementalEmitSignature.DiffersOnlyInDtsMap = true;
                        }
                        else
                        {
                            incrementalEmitSignature.Signature = emitSignature.signatureWithDifferentOptions[0];
                            incrementalEmitSignature.DiffersInOptions = true;
                        }
                        (buildInfo.EmitSignatures ??= []).Add(incrementalEmitSignature);
                    }
                }
            }
            return BuildInfoFileInfo.newBuildInfoFileInfo(info);
        });
    }

    internal void setRootOfIncrementalProgram()
    {
        var keys = new SourceFile[roots.Count];
        roots.Keys.CopyTo(keys, 0);
        // The file ids are distinct, so the unstable sort's order is fully determined.
        GoSort.SortFunc<SourceFile>(keys, (a, b) => toFileId(a.PathKey()) - toFileId(b.PathKey()));
        foreach (var file in keys)
        {
            int root = toFileId(roots[file]);
            int resolved = toFileId(file.PathKey());
            if (buildInfo.Root == null)
            {
                // First fileId as is
                buildInfo.Root = [new BuildInfoRoot { Start = resolved }];
            }
            else
            {
                var last = buildInfo.Root[^1];
                if (last.End == resolved - 1)
                {
                    // If its [..., last = [start, end = fileId - 1]], update last to [start, fileId]
                    last.End = resolved;
                }
                else if (last.End == 0 && last.Start == resolved - 1)
                {
                    // If its [..., last = start = fileId - 1 ], update last to [start, fileId]
                    last.End = resolved;
                }
                else
                {
                    buildInfo.Root.Add(new BuildInfoRoot { Start = resolved });
                }
            }
            if (root != resolved)
            {
                (buildInfo.ResolvedRoot ??= []).Add(new BuildInfoResolvedRoot
                {
                    Resolved = resolved,
                    Root = root,
                });
            }
        }
    }

    internal void setCompilerOptions()
    {
        TsOptionsUtil.ForEachCompilerOptionAffectingBuildInfo(
            snapshot.options,
            (option, value) =>
            {
                // Make it relative to buildInfo directory if file path
                buildInfo.Options ??= new BuildInfoCompilerOptions();
                buildInfo.Options.Set(option.Name, toRelativeToBuildInfoCompilerOptionValue(option, value));
            });
        // The inherited paths base is derived, not a declared compiler option.
        var pathsBasePath = snapshot.options.GetPathsBasePath(default);
        if (!pathsBasePath.IsEmpty)
        {
            buildInfo.Options.Set("pathsBasePath", relativeToBuildInfo(pathsBasePath.AsPath()));
        }
    }

    internal void setReferencedMap()
    {
        var keys = snapshot.referencedMap.getPathsWithReferences();
        keys.Sort(static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        // Go: slices.Collect of an empty sequence is nil, and core.Map keeps nil (omitted by omitzero).
        buildInfo.ReferencedMap = keys.Count == 0 ? null : CoreUtil.Map(keys, filePath =>
        {
            var (references, _) = snapshot.referencedMap.getReferences(filePath);
            return new BuildInfoReferenceMapEntry
            {
                FileId = toFileId(filePath),
                FileIdListId = toFileIdListId(references),
            };
        });
    }

    internal void setChangeFileSet()
    {
        var files = new List<PathKey>(snapshot.changedFilesSet.Keys());
        files.Sort(static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        buildInfo.ChangeFileSet = files.Count == 0 ? null : CoreUtil.Map(files, toFileId);
    }

    internal void setSemanticDiagnostics()
    {
        foreach (var file in program.GetSourceFiles())
        {
            var (value, ok) = snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
            if (!ok)
            {
                if (!snapshot.changedFilesSet.Has(file.PathKey()))
                {
                    (buildInfo.SemanticDiagnosticsPerFile ??= []).Add(new BuildInfoSemanticDiagnostic
                    {
                        FileId = toFileId(file.PathKey()),
                    });
                }
            }
            else
            {
                var diagnostics = toBuildInfoDiagnosticsOfFile(file.PathKey(), value);
                if (diagnostics != null)
                {
                    (buildInfo.SemanticDiagnosticsPerFile ??= []).Add(new BuildInfoSemanticDiagnostic
                    {
                        Diagnostics = diagnostics,
                    });
                }
            }
        }
    }

    internal void setEmitDiagnostics()
    {
        var files = new List<PathKey>(snapshot.emitDiagnosticsPerFile.Keys());
        files.Sort(static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        buildInfo.EmitDiagnosticsPerFile = files.Count == 0 ? null : CoreUtil.Map(files, filePath =>
        {
            var (value, _) = snapshot.emitDiagnosticsPerFile.Load(filePath);
            return toBuildInfoDiagnosticsOfFile(filePath, value);
        });
    }

    internal void setAffectedFilesPendingEmit()
    {
        var files = new List<PathKey>(snapshot.affectedFilesPendingEmit.Keys());
        files.Sort(static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        var fullEmitKind = IncrementalUtil.GetFileEmitKind(snapshot.options);
        foreach (var filePath in files)
        {
            var file = program.GetSourceFileByPath(filePath);
            if (file == null || !program.SourceFileMayBeEmitted(file, false))
            {
                continue;
            }
            var (pendingEmit, _) = snapshot.affectedFilesPendingEmit.Load(filePath);
            (buildInfo.AffectedFilesPendingEmit ??= []).Add(new BuildInfoFilePendingEmit
            {
                FileId = toFileId(filePath),
                EmitKind = pendingEmit == fullEmitKind ? 0 : pendingEmit,
            });
        }
    }

    internal void setRootOfNonIncrementalProgram()
    {
        var fileNames = program.CommandLine().FileNames();
        // Go: core.Map of a nil FileNames() is nil (omitted by omitzero).
        buildInfo.Root = fileNames.Length == 0 ? null : [.. CoreUtil.Map(fileNames, fileName => new BuildInfoRoot
        {
            NonIncremental = serializedPathKeyRelativeToBuildInfo(caseSensitivity.PathKey(fileName.AsPath())),
        })];
    }

    internal void setPackageJsons()
    {
        if ((snapshot.packageJsons?.Count ?? 0) > 0)
        {
            buildInfo.PackageJsons = CoreUtil.Map(snapshot.packageJsons, fileNameRelativeToBuildInfo);
        }
        if ((snapshot.missingPackageJsons?.Count ?? 0) > 0)
        {
            buildInfo.MissingPackageJsons = CoreUtil.Map(snapshot.missingPackageJsons, fileNameRelativeToBuildInfo);
        }
    }
}

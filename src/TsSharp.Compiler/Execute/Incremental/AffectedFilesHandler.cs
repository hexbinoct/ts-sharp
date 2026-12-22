// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/affectedfileshandler.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Execute.Incremental;

/// <summary>Go: <c>incremental.dtsMayChange</c> (a map[PathKey]FileEmitKind).</summary>
internal sealed class dtsMayChange
{
    internal readonly Dictionary<PathKey, FileEmitKind> m = new();

    internal void addFileToAffectedFilesPendingEmit(PathKey filePath, FileEmitKind emitKind) => m[filePath] = emitKind;
}

/// <summary>Go: <c>incremental.updatedSignature</c>.</summary>
internal sealed class updatedSignature
{
    internal readonly Lock mu = new();
    internal string signature = "";
    internal SignatureUpdateKind kind;
}

/// <summary>Go: <c>incremental.affectedFilesHandler</c>.</summary>
internal sealed class affectedFilesHandler
{
    internal Context ctx;
    internal Program program;
    private int _hasAllFilesExcludingDefaultLibraryFile;

    /// <summary>Go: <c>hasAllFilesExcludingDefaultLibraryFile.Load()</c>.</summary>
    internal bool hasAllFilesExcludingDefaultLibraryFile => Volatile.Read(ref _hasAllFilesExcludingDefaultLibraryFile) != 0;
    internal readonly SyncMap<PathKey, updatedSignature> updatedSignatures = new();
    internal readonly List<dtsMayChange> dtsMayChange = [];
    private readonly Lock _dtsMayChangeLock = new();
    internal readonly SyncSet<PathKey> filesToRemoveDiagnostics = new();
    private int _cleanedDiagnosticsOfLibFiles;
    internal readonly SyncMap<PathKey, bool> seenFileAndReferences = new();

    internal dtsMayChange getDtsMayChange(PathKey affectedFilePath, FileEmitKind affectedFileEmitKind)
    {
        var result = new dtsMayChange();
        result.m[affectedFilePath] = affectedFileEmitKind;
        lock (_dtsMayChangeLock)
        {
            dtsMayChange.Add(result);
        }
        return result;
    }

    internal bool isChangedSignature(PathKey path)
    {
        var (newSignature, _) = updatedSignatures.Load(path);
        // This method is called after updating signatures of that path, so signature is present in updatedSignatures
        // And is already calculated, so no need to lock and unlock mutex on the entry
        var (oldInfo, _) = program.snapshot.fileInfos.Load(path);
        return newSignature.signature != oldInfo.signature;
    }

    internal void removeSemanticDiagnosticsOf(PathKey path) => filesToRemoveDiagnostics.Add(path);

    internal void removeDiagnosticsOfLibraryFiles()
    {
        // Go: sync.Once
        if (Interlocked.CompareExchange(ref _cleanedDiagnosticsOfLibFiles, 1, 0) != 0)
        {
            return;
        }
        foreach (var file in program.GetSourceFiles())
        {
            if (program.program.IsSourceFileDefaultLibrary(file.PathKey()) && !program.program.SkipTypeChecking(file, true))
            {
                removeSemanticDiagnosticsOf(file.PathKey());
            }
        }
    }

    internal string computeDtsSignature(SourceFile file)
    {
        string signature = "";
        var done = program.beginNestedEmit();
        try
        {
            program.program.Emit(ctx, new EmitOptions
            {
                TargetSourceFiles = CoreUtil.SingleElementSlice(file),
                EmitOnly = EmitOnly.BuilderSignature,
                WriteFile = (fileName, text, data) =>
                {
                    if (!fileName.IsDeclarationFile())
                    {
                        throw new InvalidOperationException("File extension for signature expected to be dts, got : " + fileName.AsString());
                    }
                    signature = program.snapshot.computeSignatureWithDiagnostics(file, text, data);
                    return null;
                },
            });
        }
        finally
        {
            done();
        }
        return signature;
    }

    internal bool updateShapeSignature(SourceFile file, bool useFileVersionAsSignature)
    {
        var update = new updatedSignature();
        update.mu.Enter();
        try
        {
            var (existing, ok) = updatedSignatures.LoadOrStore(file.PathKey(), update);
            if (ok)
            {
                // Ensure calculations for existing ones are complete before using the value
                existing.mu.Enter();
                existing.mu.Exit();
                return isChangedSignature(file.PathKey());
            }

            var (info, _) = program.snapshot.fileInfos.Load(file.PathKey());
            string prevSignature = info.signature;
            // JSON files have no declaration output from which to compute a shape
            // signature, so use the file version to conservatively invalidate dependents.
            if (!file.IsDeclarationFile && !AstUtil.IsJsonSourceFile(file) && !useFileVersionAsSignature)
            {
                update.signature = computeDtsSignature(file);
            }
            // Default is to use file version as signature
            if (update.signature == "")
            {
                update.signature = info.version;
                update.kind = SignatureUpdateKind.UsedVersion;
            }
            return update.signature != prevSignature;
        }
        finally
        {
            update.mu.Exit();
        }
    }

    internal void collectFilesAffectedBy(PathKey path, IWorkGroup wg, SyncSet<SourceFile> result)
    {
        var file = program.program.GetSourceFileByPath(path);
        if (file == null)
        {
            return;
        }

        if (!updateShapeSignature(file, false))
        {
            result.Add(file);
            return;
        }

        var (info, _) = program.snapshot.fileInfos.Load(file.PathKey());
        if (info.affectsGlobalScope)
        {
            Volatile.Write(ref _hasAllFilesExcludingDefaultLibraryFile, 1);
            foreach (var affectedFile in program.snapshot.getAllFilesExcludingDefaultLibraryFile(program.program, file))
            {
                result.Add(affectedFile);
            }
            return;
        }

        result.Add(file);
        if (program.snapshot.options.IsolatedModules.IsTrue())
        {
            return;
        }

        collectReferencingFiles(file, wg, result);
    }

    internal void collectReferencingFiles(SourceFile file, IWorkGroup wg, SyncSet<SourceFile> result)
    {
        foreach (var path in program.snapshot.referencedMap.getReferencedBy(file.PathKey()))
        {
            var currentFile = program.program.GetSourceFileByPath(path);
            if (currentFile == null || !result.AddIfAbsent(currentFile))
            {
                continue;
            }
            wg.Queue(() =>
            {
                if (updateShapeSignature(currentFile, false))
                {
                    collectReferencingFiles(currentFile, wg, result);
                }
            });
        }
    }

    internal Dictionary<PathKey, SourceFile> forEachFileReferencedBy(SourceFile file, Func<SourceFile, PathKey, (bool queueForFile, bool fastReturn)> fn)
    {
        // Now we need to if each file in the referencedBy list has a shape change as well.
        // Because if so, its own referencedBy files need to be saved as well to make the
        // emitting result consistent with files on disk.
        var seenFileNamesMap = new Dictionary<PathKey, SourceFile>();
        // Start with the paths this file was referenced by
        seenFileNamesMap[file.PathKey()] = file;
        var queue = new List<PathKey>(program.snapshot.referencedMap.getReferencedBy(file.PathKey()));
        while (queue.Count > 0)
        {
            var currentPath = queue[^1];
            queue.RemoveAt(queue.Count - 1);
            if (!seenFileNamesMap.ContainsKey(currentPath))
            {
                var currentFile = program.program.GetSourceFileByPath(currentPath);
                seenFileNamesMap[currentPath] = currentFile;
                var (queueForFile, fastReturn) = fn(currentFile, currentPath);
                if (fastReturn)
                {
                    return seenFileNamesMap;
                }
                if (queueForFile)
                {
                    queue.AddRange(program.snapshot.referencedMap.getReferencedBy(currentFile.PathKey()));
                }
            }
        }
        return seenFileNamesMap;
    }

    /// <summary>
    /// Handles semantic diagnostics and dts emit for affectedFile and files, that are referencing modules that export entities from affected file
    /// This is because even though js emit doesnt change, dts emit / type used can change resulting in need for dts emit and js change
    /// </summary>
    internal void handleDtsMayChangeOfAffectedFile(dtsMayChange dtsMayChange, SourceFile affectedFile)
    {
        removeSemanticDiagnosticsOf(affectedFile.PathKey());

        // If affected files is everything except default library, then nothing more to do
        if (Volatile.Read(ref _hasAllFilesExcludingDefaultLibraryFile) != 0)
        {
            removeDiagnosticsOfLibraryFiles();
            // When a change affects the global scope, all files are considered to be affected without updating their signature
            // That means when affected file is handled, its signature can be out of date
            // To avoid this, ensure that we update the signature for any affected file in this scenario.
            updateShapeSignature(affectedFile, false);
            return;
        }

        if (program.snapshot.options.AssumeChangesOnlyAffectDirectDependencies.IsTrue())
        {
            return;
        }

        // Iterate on referencing modules that export entities from affected file and delete diagnostics and add pending emit
        // If there was change in signature (dts output) for the changed file,
        // then only we need to handle pending file emit
        if (!program.snapshot.changedFilesSet.Has(affectedFile.PathKey()) ||
            !isChangedSignature(affectedFile.PathKey()))
        {
            return;
        }

        // At this point affectedFile is actually one of the changed files
        // that has some change in its .d.ts signature.

        // Since isolated modules dont change js files, files affected by change in signature is itself
        // But we need to cleanup semantic diagnostics and queue dts emit for affected files
        if (program.snapshot.options.IsolatedModules.IsTrue())
        {
            forEachFileReferencedBy(
                affectedFile,
                (currentFile, currentPath) =>
                {
                    if (handleDtsMayChangeOfGlobalScope(dtsMayChange, currentPath, false /*invalidateJsFiles*/))
                    {
                        return (false, true);
                    }
                    handleDtsMayChangeOf(dtsMayChange, currentPath, false /*invalidateJsFiles*/);
                    if (isChangedSignature(currentPath))
                    {
                        return (true, false);
                    }
                    return (false, false);
                });
        }

        bool invalidateJsFiles = false;
        Checker typeChecker = null;
        Action done = null;
        // If exported const enum, we need to ensure that js files are emitted as well since the const enum value changed
        if (affectedFile.Symbol != null)
        {
            foreach (var exported in affectedFile.Symbol.Exports().Values())
            {
                if ((exported.Flags() & SymbolFlags.ConstEnum) != 0)
                {
                    invalidateJsFiles = true;
                    break;
                }
                if (typeChecker == null)
                {
                    (typeChecker, done) = program.program.GetTypeCheckerForFileExclusive(ctx, affectedFile);
                }
                var aliased = CheckerUtil.SkipAlias(exported, typeChecker);
                if (aliased == exported)
                {
                    continue;
                }
                if ((aliased.Flags() & SymbolFlags.ConstEnum) != 0)
                {
                    bool declaredInAffectedFile = false;
                    foreach (var d in aliased.Declarations() ?? [])
                    {
                        if (AstUtil.GetSourceFileOfNode(d) == affectedFile)
                        {
                            declaredInAffectedFile = true;
                            break;
                        }
                    }
                    if (declaredInAffectedFile)
                    {
                        invalidateJsFiles = true;
                        break;
                    }
                }
            }
        }
        done?.Invoke();

        // Go through files that reference affected file and handle dts emit and semantic diagnostics for them and their references
        foreach (var fileReferencingChangedFile in program.snapshot.referencedMap.getReferencedBy(affectedFile.PathKey()))
        {
            if (handleDtsMayChangeOfGlobalScope(dtsMayChange, fileReferencingChangedFile, invalidateJsFiles))
            {
                return;
            }
            // Since references of changed file = affected files - we would have already handled d.ts emit and semantic diagnostics
            // for those files. Now we need to handle files referencing those affected files to ensure correctness.
            foreach (var fileReferencingAffectedFile in program.snapshot.referencedMap.getReferencedBy(fileReferencingChangedFile))
            {
                if (handleDtsMayChangeOfFileAndReferences(dtsMayChange, fileReferencingAffectedFile, invalidateJsFiles))
                {
                    return;
                }
            }
        }
    }

    internal bool handleDtsMayChangeOfFileAndReferences(dtsMayChange dtsMayChange, PathKey filePath, bool invalidateJsFiles)
    {
        var (existing, loaded) = seenFileAndReferences.LoadOrStore(filePath, invalidateJsFiles);
        if (loaded && (existing || !invalidateJsFiles))
        {
            return false;
        }
        else if (loaded && invalidateJsFiles)
        {
            seenFileAndReferences.Store(filePath, true);
        }

        if (handleDtsMayChangeOfGlobalScope(dtsMayChange, filePath, invalidateJsFiles))
        {
            return true;
        }
        handleDtsMayChangeOf(dtsMayChange, filePath, invalidateJsFiles);

        // Remove the diagnostics of files that import this file and
        // any files that are referenced by it (directly or indirectly)
        foreach (var referencingFilePath in program.snapshot.referencedMap.getReferencedBy(filePath))
        {
            if (handleDtsMayChangeOfFileAndReferences(dtsMayChange, referencingFilePath, invalidateJsFiles))
            {
                return true;
            }
        }
        return false;
    }

    internal bool handleDtsMayChangeOfGlobalScope(dtsMayChange dtsMayChange, PathKey filePath, bool invalidateJsFiles)
    {
        var (info, ok) = program.snapshot.fileInfos.Load(filePath);
        if (!ok || !info.affectsGlobalScope)
        {
            return false;
        }
        // Every file needs to be handled
        foreach (var file in program.snapshot.getAllFilesExcludingDefaultLibraryFile(program.program, null))
        {
            handleDtsMayChangeOf(dtsMayChange, file.PathKey(), invalidateJsFiles);
        }
        removeDiagnosticsOfLibraryFiles();
        return true;
    }

    /// <summary>
    /// Handle the dts may change, so they need to be added to pending emit if dts emit is enabled,
    /// Also we need to make sure signature is updated for these files
    /// </summary>
    internal void handleDtsMayChangeOf(dtsMayChange dtsMayChange, PathKey path, bool invalidateJsFiles)
    {
        if (program.snapshot.changedFilesSet.Has(path))
        {
            return;
        }
        var file = program.program.GetSourceFileByPath(path);
        if (file == null)
        {
            return;
        }
        removeSemanticDiagnosticsOf(path);
        // Even though the js emit doesnt change and we are already handling dts emit and semantic diagnostics
        // we need to update the signature to reflect correctness of the signature(which is output d.ts emit) of this file
        // This ensures that we dont later during incremental builds considering wrong signature.
        // Eg where this also is needed to ensure that .tsbuildinfo generated by incremental build should be same as if it was first fresh build
        // But we avoid expensive full shape computation, as using file version as shape is enough for correctness.
        updateShapeSignature(file, true);
        // If not dts emit, nothing more to do
        if (invalidateJsFiles)
        {
            dtsMayChange.addFileToAffectedFilesPendingEmit(path, IncrementalUtil.GetFileEmitKind(program.snapshot.options));
        }
        else if (program.snapshot.options.GetEmitDeclarations())
        {
            dtsMayChange.addFileToAffectedFilesPendingEmit(path, program.snapshot.options.DeclarationMap.IsTrue() ? FileEmitKind.AllDts : FileEmitKind.Dts);
        }
    }

    internal void updateSnapshot()
    {
        if (ctx.Err() != null)
        {
            return;
        }
        updatedSignatures.Range((filePath, update) =>
        {
            var (info, ok) = program.snapshot.fileInfos.Load(filePath);
            if (ok)
            {
                info.signature = update.signature;
                if (program.testingData != null)
                {
                    program.testingData.UpdatedSignatureKinds[filePath] = update.kind;
                }
            }
            return true;
        });
        filesToRemoveDiagnostics.Range(file =>
        {
            program.snapshot.semanticDiagnosticsPerFile.Delete(file);
            return true;
        });
        foreach (var change in dtsMayChange)
        {
            foreach (var entry in change.m)
            {
                program.snapshot.addFileToAffectedFilesPendingEmit(entry.Key, entry.Value);
            }
        }
        program.snapshot.changedFilesSet = new SyncSet<PathKey>();
        program.snapshot.buildInfoEmitPendingStore(true);
    }
}

public static partial class IncrementalUtil
{
    internal static void collectAllAffectedFiles(Context ctx, Program program)
    {
        if (program.snapshot.changedFilesSet.Size() == 0)
        {
            return;
        }

        var handler = new affectedFilesHandler { ctx = ctx, program = program };
        // Starting every signature at once raises peak memory without finishing sooner.
        int concurrency = program.program.SingleThreaded() ? 1 : Environment.ProcessorCount;
        var wg = CoreUtil.NewWorkGroup(concurrency);
        var result = new SyncSet<SourceFile>();
        program.snapshot.changedFilesSet.Range(file =>
        {
            wg.Queue(() => handler.collectFilesAffectedBy(file, wg, result));
            return true;
        });
        wg.RunAndWait();

        if (ctx.Err() != null)
        {
            return;
        }

        // For all the affected files, get all the files that would need to change their dts or js files,
        // update their diagnostics
        wg = CoreUtil.NewWorkGroup(concurrency);
        var emitKind = GetFileEmitKind(program.snapshot.options);
        result.Range(file =>
        {
            // remove the cached semantic diagnostics and handle dts emit and js emit if needed
            var dtsMayChange = handler.getDtsMayChange(file.PathKey(), emitKind);
            wg.Queue(() => handler.handleDtsMayChangeOfAffectedFile(dtsMayChange, file));
            return true;
        });
        wg.RunAndWait();

        // Update the snapshot with the new state
        handler.updateSnapshot();
    }
}

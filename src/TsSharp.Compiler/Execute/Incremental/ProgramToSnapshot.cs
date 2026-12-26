// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/programtosnapshot.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Checking;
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
    internal static Snapshot programToSnapshot(CompilerProgram program, Program oldProgram, bool hashWithText)
    {
        if (oldProgram != null && oldProgram.program == program)
        {
            return oldProgram.snapshot;
        }
        var snapshot = new Snapshot
        {
            options = program.Options(),
            hashWithText = hashWithText,
            checkPending = program.Options().NoCheck.IsTrue(),
            fileOrder = CoreUtil.Map(program.GetSourceFiles(), static file => file.PathKey()),
        };
        var to = new toProgramSnapshot
        {
            program = program,
            oldProgram = oldProgram,
            snapshot = snapshot,
        };

        if (to.snapshot.canUseIncrementalState())
        {
            to.reuseFromOldProgram();
            to.computeProgramFileChanges();
            to.handleGlobalFileOrderChange();
            to.handleFileDelete();
            to.handleGlobalScopeChange();
            to.handlePendingEmit();
            to.handlePendingCheck();
        }
        return snapshot;
    }

    internal static void forEachDeletedFile(
        Action<Func<PathKey, FileInfo, bool>> rangeOldFileInfos,
        SyncMap<PathKey, FileInfo> newFileInfos,
        Action<PathKey, FileInfo> onDeletedFile)
    {
        rangeOldFileInfos((filePath, oldInfo) =>
        {
            var (_, retained) = newFileInfos.Load(filePath);
            if (!retained)
            {
                onDeletedFile(filePath, oldInfo);
            }
            return true;
        });
    }

    internal static bool globalFileOrderChanged(Snapshot oldSnapshot, Snapshot newSnapshot)
    {
        bool isSharedGlobal(PathKey path)
        {
            var (oldInfo, oldOK) = oldSnapshot.fileInfos.Load(path);
            var (newInfo, newOK) = newSnapshot.fileInfos.Load(path);
            return oldOK && newOK && oldInfo.affectsGlobalScope && newInfo.affectsGlobalScope;
        }
        int oldIndex = 0;
        var oldOrder = oldSnapshot.fileOrder ?? [];
        foreach (var path in newSnapshot.fileOrder ?? [])
        {
            if (!isSharedGlobal(path))
            {
                continue;
            }
            while (oldIndex < oldOrder.Length && !isSharedGlobal(oldOrder[oldIndex]))
            {
                oldIndex++;
            }
            if (oldIndex == oldOrder.Length || oldOrder[oldIndex] != path)
            {
                return true;
            }
            oldIndex++;
        }
        return false;
    }

    internal static bool fileAffectsGlobalScope(SourceFile file)
    {
        BinderUtil.BindSourceFile(file);
        // if file contains anything that augments to global scope we need to build them as if
        // they are global files as well as module
        foreach (var augmentation in file.ModuleAugmentations ?? [])
        {
            if (AstUtil.IsGlobalScopeAugmentation(augmentation.Parent))
            {
                return true;
            }
        }

        if (AstUtil.IsExternalOrCommonJSModule(file) || AstUtil.IsJsonSourceFile(file))
        {
            return false;
        }

        // For script files that contains only ambient external modules, although they are not actually external module files,
        // they can only be consumed via importing elements from them. Regular script files cannot consume them. Therefore,
        // there are no point to rebuild all script files if these special files have changed. However, if any statement
        // in the file is not ambient external module, we treat it as a regular script file.
        if (file.Statements == null || file.Statements.Nodes == null)
        {
            return false;
        }
        foreach (var stmt in file.Statements.Nodes)
        {
            if (!AstUtil.IsModuleWithStringLiteralName(stmt))
            {
                return true;
            }
        }
        return false;
    }

    internal static void addReferencedFilesFromSymbol(SourceFile file, Set<PathKey> referencedFiles, Symbol symbol)
    {
        if (symbol == null)
        {
            return;
        }
        SourceFile previous = null; // C#-only: several declarations in a row are often in the same file
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            var fileOfDecl = AstUtil.GetSourceFileOfNode(declaration);
            if (fileOfDecl == null || fileOfDecl == previous)
            {
                continue;
            }
            previous = fileOfDecl;
            if (file != fileOfDecl)
            {
                referencedFiles.Add(fileOfDecl.PathKey());
            }
        }
    }

    /// <summary>Get the module source file and all augmenting files from the import name node from file</summary>
    internal static void addReferencedFilesFromImportLiteral(SourceFile file, Set<PathKey> referencedFiles, Checker checker, Node importName)
    {
        var symbol = checker.GetSymbolAtLocation(importName);
        addReferencedFilesFromSymbol(file, referencedFiles, symbol);
    }

    /// <summary>Gets the path to reference file from file name, it could be resolvedPath if present otherwise path.</summary>
    internal static void addReferencedFileFromFileName(CompilerProgram program, RootedFilePath fileName, Set<PathKey> referencedFiles)
    {
        var redirect = program.GetParseFileRedirect(fileName);
        if (!redirect.IsEmpty)
        {
            referencedFiles.Add(program.PathKeyForFileName(redirect));
        }
        else
        {
            referencedFiles.Add(program.PathKeyForFileName(fileName));
        }
    }

    /// <summary>Gets the referenced files for a file from the program with values for the keys as referenced file's path to be true</summary>
    internal static Set<PathKey> getReferencedFiles(CompilerProgram program, SourceFile file)
    {
        // C#-only: collected in a set that grows once for the thread, and copied into one of the right size.
        var referencedFiles = t_referencedFiles ?? new Set<PathKey>();
        t_referencedFiles = null;
        collectReferencedFiles(program, file, referencedFiles);
        Set<PathKey> result = null;
        if (referencedFiles.Len() > 0)
        {
            result = new Set<PathKey> { M = new HashSet<PathKey>(referencedFiles.M) };
            result.M.TrimExcess();
            referencedFiles.M.Clear();
        }
        t_referencedFiles = referencedFiles;
        return result;
    }

    [ThreadStatic]
    private static Set<PathKey> t_referencedFiles;

    private static void collectReferencedFiles(CompilerProgram program, SourceFile file, Set<PathKey> referencedFiles)
    {

        // We need to use a set here since the code can contain the same import twice,
        // but that will only be one dependency.
        // To avoid invernal conversion, the key of the referencedFiles map must be of type Path
        var (checker, done) = program.GetTypeCheckerForFileExclusive(Context.Background, file);
        try
        {
            foreach (var importName in file.Imports() ?? [])
            {
                addReferencedFilesFromImportLiteral(file, referencedFiles, checker, importName);
            }

            var sourceFileDirectory = file.FileName().Directory();
            // Handle triple slash references
            foreach (var referencedFile in file.ReferencedFiles ?? [])
            {
                addReferencedFileFromFileName(
                    program,
                    TsPathUtil.ToRootedFilePath(referencedFile.FileName, sourceFileDirectory),
                    referencedFiles);
            }

            // Handle type reference directives
            var typeResolutions = program.GetResolvedTypeReferenceDirectives();
            if (typeResolutions != null && typeResolutions.TryGetValue(file.PathKey(), out var typeRefsInFile) && typeRefsInFile != null)
            {
                foreach (var typeRef in typeRefsInFile.Values)
                {
                    if (!typeRef.ResolvedFileName.IsEmpty)
                    {
                        addReferencedFileFromFileName(program, typeRef.ResolvedFileName, referencedFiles);
                    }
                }
            }

            // Add module augmentation as references
            foreach (var moduleName in file.ModuleAugmentations ?? [])
            {
                if (!AstUtil.IsStringLiteral(moduleName))
                {
                    continue;
                }
                addReferencedFilesFromImportLiteral(file, referencedFiles, checker, moduleName);
            }

            // From ambient modules
            foreach (var ambientModule in checker.GetAmbientModules() ?? [])
            {
                addReferencedFilesFromSymbol(file, referencedFiles, ambientModule);
            }
        }
        finally
        {
            done();
        }
    }

    /// <summary>
    /// repopulateDiagnosticsOfFile repopulates diagnostic chains that depend on program state.
    /// When diagnostics are copied from a previous build, their message chains may reference
    /// stale program state (e.g., resolved module alternate results, package.json scope).
    /// This function recomputes those chains using the current program's state.
    /// </summary>
    internal static DiagnosticsOrBuildInfoDiagnosticsWithFileName repopulateDiagnosticsOfFile(DiagnosticsOrBuildInfoDiagnosticsWithFileName diags, CompilerProgram p, SourceFile file)
    {
        if (diags.diagnostics != null)
        {
            var repopulated = repopulateDiagnosticsList(diags.diagnostics, p, file);
            if (repopulated == null)
            {
                return diags;
            }
            return new DiagnosticsOrBuildInfoDiagnosticsWithFileName { diagnostics = repopulated };
        }
        // buildInfoDiagnostics will be repopulated via toDiagnostic's repopulateInfo handling
        return diags;
    }

    /// <summary>
    /// repopulateDiagnosticsList repopulates diagnostic chains in a list of diagnostics.
    /// Returns null if no diagnostics needed repopulation (i.e., no changes were made).
    /// </summary>
    internal static Diagnostic[] repopulateDiagnosticsList(Diagnostic[] diags, CompilerProgram p, SourceFile file)
    {
        bool changed = false;
        var result = new Diagnostic[diags.Length];
        for (int i = 0; i < diags.Length; i++)
        {
            var d = diags[i];
            var repopulated = repopulateDiagnosticMessageChain(d.MessageChain(), p, file);
            if (repopulated != null)
            {
                var clone = d.Clone();
                clone.SetMessageChain(repopulated);
                result[i] = clone;
                changed = true;
            }
            else
            {
                result[i] = d;
            }
        }
        if (!changed)
        {
            return null;
        }
        return result;
    }

    /// <summary>
    /// repopulateDiagnosticMessageChain repopulates chains that have repopulate info.
    /// Returns null if no changes were made.
    /// </summary>
    internal static List<Diagnostic> repopulateDiagnosticMessageChain(List<Diagnostic> chain, CompilerProgram p, SourceFile file)
    {
        if (chain == null || chain.Count == 0)
        {
            return null;
        }
        bool changed = false;
        var result = new List<Diagnostic>(chain.Count);
        foreach (var c in chain)
        {
            if (c.RepopulateInfo() != null)
            {
                // Convert to buildInfoDiagnosticWithFileName and repopulate
                var b = new buildInfoDiagnosticWithFileName
                {
                    // Stored as UTF-8 offsets of file, which repopulateDiagnosticChain converts back with.
                    pos = utf8Pos(file, c.Pos()),
                    end = utf8Pos(file, c.End()),
                    code = c.Code(),
                    category = c.Category(),
                    source = c.Source(),
                    messageText = c.MessageText(),
                    messageKey = c.MessageKey(),
                    messageArgs = c.MessageArgs(),
                    repopulateInfo = c.RepopulateInfo(),
                };
                // Recursively handle nested chains
                foreach (var nested in c.MessageChain() ?? [])
                {
                    (b.messageChain ??= []).Add(astDiagToBuildInfoDiag(nested, file));
                }
                result.Add(repopulateDiagnosticChain(b, p, file));
                changed = true;
            }
            else
            {
                // Check nested chains
                var nested = repopulateDiagnosticMessageChain(c.MessageChain(), p, file);
                if (nested != null)
                {
                    var clone = c.Clone();
                    clone.SetMessageChain(nested);
                    result.Add(clone);
                    changed = true;
                }
                else
                {
                    result.Add(c);
                }
            }
        }
        if (!changed)
        {
            return null;
        }
        return result;
    }

    internal static buildInfoDiagnosticWithFileName astDiagToBuildInfoDiag(Diagnostic d, SourceFile file)
    {
        var b = new buildInfoDiagnosticWithFileName
        {
            pos = utf8Pos(file, d.Pos()),
            end = utf8Pos(file, d.End()),
            code = d.Code(),
            category = d.Category(),
            source = d.Source(),
            messageText = d.MessageText(),
            messageKey = d.MessageKey(),
            messageArgs = d.MessageArgs(),
            repopulateInfo = d.RepopulateInfo(),
        };
        foreach (var nested in d.MessageChain() ?? [])
        {
            (b.messageChain ??= []).Add(astDiagToBuildInfoDiag(nested, file));
        }
        return b;
    }
}

/// <summary>Go: <c>incremental.toProgramSnapshot</c>.</summary>
internal sealed class toProgramSnapshot
{
    internal CompilerProgram program;
    internal Program oldProgram;
    internal Snapshot snapshot;
    internal bool globalFileRemoved;

    internal void reuseFromOldProgram()
    {
        if (oldProgram != null)
        {
            if (snapshot.options.Composite.IsTrue())
            {
                snapshot.latestChangedDtsFile = oldProgram.snapshot.latestChangedDtsFile;
            }
            snapshot.buildInfoEmitPendingStore(oldProgram.snapshot.buildInfoEmitPendingLoad());
            // Copy old snapshot's changed files set
            oldProgram.snapshot.changedFilesSet.Range(key =>
            {
                if (program.GetSourceFileByPath(key) != null)
                {
                    snapshot.changedFilesSet.Add(key);
                }
                else
                {
                    snapshot.buildInfoEmitPendingStore(true);
                }
                return true;
            });
            oldProgram.snapshot.affectedFilesPendingEmit.Range((key, emitKind) =>
            {
                if (program.GetSourceFileByPath(key) != null)
                {
                    snapshot.affectedFilesPendingEmit.Store(key, emitKind);
                }
                else
                {
                    snapshot.buildInfoEmitPendingStore(true);
                }
                return true;
            });
            snapshot.hasErrorsFromOldState = oldProgram.snapshot.hasErrors;
            snapshot.hasSemanticErrorsFromOldState = oldProgram.snapshot.hasSemanticErrors;
            snapshot.packageJsonsFromOldState = oldProgram.snapshot.packageJsons;
            snapshot.missingPackageJsonsFromOldState = oldProgram.snapshot.missingPackageJsons;
        }
        else
        {
            snapshot.buildInfoEmitPendingStore(snapshot.options.IsIncremental());
        }
    }

    internal void computeProgramFileChanges()
    {
        bool canCopySemanticDiagnostics = oldProgram != null &&
            !TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(oldProgram.snapshot.options, program.Options());
        // We can only reuse emit signatures (i.e. .d.ts signatures) if the .d.ts file is unchanged,
        // which will eg be depedent on change in options like declarationDir and outDir options are unchanged.
        // We need to look in oldState.compilerOptions, rather than oldCompilerOptions (i.e.we need to disregard useOldState) because
        // oldCompilerOptions can be undefined if there was change in say module from None to some other option
        // which would make useOldState as false since we can now use reference maps that are needed to track what to emit, what to check etc
        // but that option change does not affect d.ts file name so emitSignatures should still be reused.
        bool canCopyEmitSignatures = snapshot.options.Composite.IsTrue() &&
            oldProgram != null &&
            !TsOptionsUtil.CompilerOptionsAffectDeclarationPath(oldProgram.snapshot.options, program.Options());
        bool copyDeclarationFileDiagnostics = canCopySemanticDiagnostics &&
            snapshot.options.SkipLibCheck.IsTrue() == oldProgram.snapshot.options.SkipLibCheck.IsTrue();
        bool copyLibFileDiagnostics = copyDeclarationFileDiagnostics &&
            snapshot.options.SkipDefaultLibCheck.IsTrue() == oldProgram.snapshot.options.SkipDefaultLibCheck.IsTrue();

        var files = program.GetSourceFiles();
        var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(program.SingleThreaded()));
        foreach (var file in files)
        {
            wg.Queue(() =>
            {
                string versionText = file.Text();
                if (file.ContentMapper() != "")
                {
                    versionText = file.OriginalText() + "\0" + file.ContentMapperTransformIdentity();
                }
                string version = snapshot.computeHash(versionText);
                var impliedNodeFormat = program.GetSourceFileMetaData(file.PathKey()).ImpliedNodeFormat;
                bool affectsGlobalScope = IncrementalUtil.fileAffectsGlobalScope(file);
                string signature = "";
                var newReferences = IncrementalUtil.getReferencedFiles(program, file);
                if (newReferences != null)
                {
                    snapshot.referencedMap.storeReferences(file.PathKey(), newReferences);
                }
                if (oldProgram != null)
                {
                    var (oldFileInfo, ok) = oldProgram.snapshot.fileInfos.Load(file.PathKey());
                    if (ok)
                    {
                        signature = oldFileInfo.signature;
                        if (oldFileInfo.version != version || oldFileInfo.affectsGlobalScope != affectsGlobalScope || oldFileInfo.impliedNodeFormat != impliedNodeFormat)
                        {
                            snapshot.addFileToChangeSet(file.PathKey());
                        }
                        else if (!newReferences.SetEquals(oldProgram.snapshot.referencedMap.getReferences(file.PathKey()).refs))
                        {
                            // Referenced files changed
                            snapshot.addFileToChangeSet(file.PathKey());
                        }
                        else if (newReferences != null)
                        {
                            foreach (var refPath in newReferences.Keys())
                            {
                                if (program.GetSourceFileByPath(refPath) == null)
                                {
                                    if (oldProgram.snapshot.fileInfos.Load(refPath).ok)
                                    {
                                        // Referenced file was deleted in the new program
                                        snapshot.addFileToChangeSet(file.PathKey());
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        snapshot.addFileToChangeSet(file.PathKey());
                    }
                    if (!snapshot.changedFilesSet.Has(file.PathKey()))
                    {
                        var (emitDiagnostics, hasEmitDiagnostics) = oldProgram.snapshot.emitDiagnosticsPerFile.Load(file.PathKey());
                        if (hasEmitDiagnostics)
                        {
                            snapshot.emitDiagnosticsPerFile.Store(file.PathKey(), IncrementalUtil.repopulateDiagnosticsOfFile(emitDiagnostics, program, file));
                        }
                        if (canCopySemanticDiagnostics)
                        {
                            if ((!file.IsDeclarationFile || copyDeclarationFileDiagnostics) &&
                                (!program.IsSourceFileDefaultLibrary(file.PathKey()) || copyLibFileDiagnostics))
                            {
                                // Unchanged file copy diagnostics
                                var (diagnostics, hasDiagnostics) = oldProgram.snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
                                if (hasDiagnostics)
                                {
                                    snapshot.semanticDiagnosticsPerFile.Store(file.PathKey(), IncrementalUtil.repopulateDiagnosticsOfFile(diagnostics, program, file));
                                }
                            }
                        }
                    }
                    if (canCopyEmitSignatures)
                    {
                        var (oldEmitSignature, hasOldEmitSignature) = oldProgram.snapshot.emitSignatures.Load(file.PathKey());
                        if (hasOldEmitSignature)
                        {
                            snapshot.emitSignatures.Store(file.PathKey(), oldEmitSignature.getNewEmitSignature(oldProgram.snapshot.options, snapshot.options));
                        }
                    }
                }
                else
                {
                    snapshot.addFileToAffectedFilesPendingEmit(file.PathKey(), IncrementalUtil.GetFileEmitKind(snapshot.options));
                    signature = version;
                }
                snapshot.fileInfos.Store(file.PathKey(), new FileInfo
                {
                    version = version,
                    signature = signature,
                    affectsGlobalScope = affectsGlobalScope,
                    impliedNodeFormat = impliedNodeFormat,
                });
            });
        }
        wg.RunAndWait();
    }

    internal void handleFileDelete()
    {
        if (oldProgram != null)
        {
            IncrementalUtil.forEachDeletedFile(oldProgram.snapshot.fileInfos.Range, snapshot.fileInfos, handleDeletedFile);
            if (globalFileRemoved)
            {
                invalidateGlobalScope();
            }
        }
    }

    internal void handleDeletedFile(PathKey filePath, FileInfo oldInfo)
    {
        snapshot.buildInfoEmitPendingStore(true);
        snapshot.changedFilesSet.Delete(filePath);
        snapshot.affectedFilesPendingEmit.Delete(filePath);
        globalFileRemoved = globalFileRemoved || oldInfo.affectsGlobalScope;
    }

    internal void invalidateGlobalScope()
    {
        snapshot.buildInfoEmitPendingStore(true);
        foreach (var file in program.GetSourceFiles())
        {
            if (!program.IsSourceFileDefaultLibrary(file.PathKey()))
            {
                snapshot.addFileToChangeSet(file.PathKey());
            }
            else if (!program.SkipTypeChecking(file, true))
            {
                snapshot.semanticDiagnosticsPerFile.Delete(file.PathKey());
            }
        }
    }

    internal void handleGlobalFileOrderChange()
    {
        if (oldProgram == null || !IncrementalUtil.globalFileOrderChanged(oldProgram.snapshot, snapshot))
        {
            return;
        }
        foreach (var file in program.GetSourceFiles())
        {
            snapshot.addFileToChangeSet(file.PathKey());
            snapshot.semanticDiagnosticsPerFile.Delete(file.PathKey());
            snapshot.emitDiagnosticsPerFile.Delete(file.PathKey());
        }
    }

    internal void handleGlobalScopeChange()
    {
        if (oldProgram == null || globalFileRemoved)
        {
            return;
        }
        bool globalScopeLost = false;
        oldProgram.snapshot.fileInfos.Range((filePath, oldInfo) =>
        {
            if (!oldInfo.affectsGlobalScope)
            {
                return true;
            }
            var (newInfo, ok) = snapshot.fileInfos.Load(filePath);
            if (ok && !newInfo.affectsGlobalScope)
            {
                globalScopeLost = true;
                return false;
            }
            return true;
        });
        if (globalScopeLost)
        {
            invalidateGlobalScope();
        }
    }

    internal void handlePendingEmit()
    {
        if (oldProgram != null && !globalFileRemoved)
        {
            // If options affect emit, then we need to do complete emit per compiler options
            // otherwise only the js or dts that needs to emitted because its different from previously emitted options
            FileEmitKind pendingEmitKind;
            if (TsOptionsUtil.CompilerOptionsAffectEmit(oldProgram.snapshot.options, snapshot.options))
            {
                pendingEmitKind = IncrementalUtil.GetFileEmitKind(snapshot.options);
            }
            else
            {
                pendingEmitKind = IncrementalUtil.getPendingEmitKindWithOptions(snapshot.options, oldProgram.snapshot.options);
            }
            if (pendingEmitKind != FileEmitKind.None)
            {
                // Add all files to affectedFilesPendingEmit since emit changed
                foreach (var file in program.GetSourceFiles())
                {
                    // Add to affectedFilesPending emit only if not changed since any changed file will do full emit
                    if (!snapshot.changedFilesSet.Has(file.PathKey()))
                    {
                        snapshot.addFileToAffectedFilesPendingEmit(file.PathKey(), pendingEmitKind);
                    }
                }
                snapshot.buildInfoEmitPendingStore(true);
            }
        }
    }

    internal void handlePendingCheck()
    {
        if (oldProgram != null &&
            snapshot.semanticDiagnosticsPerFile.Size() != program.GetSourceFiles().Length &&
            oldProgram.snapshot.checkPending != snapshot.checkPending)
        {
            snapshot.buildInfoEmitPendingStore(true);
        }
    }
}

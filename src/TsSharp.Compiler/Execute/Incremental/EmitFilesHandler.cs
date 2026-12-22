// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/emitfileshandler.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Execute.Incremental;

/// <summary>Go: <c>incremental.emitUpdate</c>.</summary>
internal sealed class emitUpdate
{
    internal FileEmitKind pendingKind;
    internal EmitResult result;
    internal bool dtsErrorsFromCache;
}

/// <summary>Go: <c>incremental.emitFilesHandler</c>.</summary>
internal sealed class emitFilesHandler
{
    internal Context ctx;
    internal Program program;
    internal bool isForDtsErrors;
    internal readonly SyncMap<PathKey, string> signatures = new();
    internal readonly SyncMap<PathKey, emitSignature> emitSignatures = new();
    internal readonly SyncMap<PathKey, RootedFilePath> latestChangedDtsFiles = new();
    internal readonly Set<PathKey> deletedPendingKinds = new();
    internal readonly SyncMap<PathKey, emitUpdate> emitUpdates = new();
    private int _hasEmitDiagnostics;

    /// <summary>Determining what all is pending to be emitted based on previous options or previous file emit flags</summary>
    internal FileEmitKind getPendingEmitKindForEmitOptions(FileEmitKind emitKind, EmitOptions options)
    {
        var pendingKind = IncrementalUtil.getPendingEmitKind(emitKind, 0);
        if (options.EmitOnly == EmitOnly.Dts)
        {
            pendingKind &= FileEmitKind.AllDts;
        }
        if (isForDtsErrors)
        {
            pendingKind &= FileEmitKind.DtsErrors;
        }
        return pendingKind;
    }

    /// <summary>
    /// Emits the next affected file's emit result (EmitResult and sourceFiles emitted) or returns undefined if iteration is complete
    /// The first of writeFile if provided, writeFile of BuilderProgramHost if provided, writeFile of compiler host
    /// in that order would be used to write the files
    /// </summary>
    internal EmitResult emitAllAffectedFiles(EmitOptions options)
    {
        // Emit all affected files
        if (program.snapshot.canUseIncrementalState())
        {
            var results = emitFilesIncremental(options);
            if (isForDtsErrors)
            {
                if (options.TargetSourceFiles != null)
                {
                    // Result from cache
                    var diagnostics = new List<Diagnostic>();
                    foreach (var targetFile in options.TargetSourceFiles)
                    {
                        var (cached, _) = program.snapshot.emitDiagnosticsPerFile.Load(targetFile.PathKey());
                        diagnostics.AddRange(cached.getDiagnostics(program.program, targetFile) ?? []);
                    }
                    var result = new EmitResult
                    {
                        EmitSkipped = true,
                        Diagnostics = diagnostics,
                    };
                    updateHasEmitDiagnostics(result);
                    return result;
                }
                foreach (var result in results ?? [])
                {
                    updateHasEmitDiagnostics(result);
                }
                return CompilerUtil.CombineEmitResults(results?.ToArray() ?? []);
            }
            else
            {
                // Combine results and update buildInfo
                var result = CompilerUtil.CombineEmitResults(results?.ToArray() ?? []);
                updateHasEmitDiagnostics(result);
                emitBuildInfo(options, result);
                return result;
            }
        }
        else if (!isForDtsErrors)
        {
            var result = program.program.Emit(ctx, getEmitOptions(options));
            updateHasEmitDiagnostics(result);
            updateSnapshot();
            emitBuildInfo(options, result);
            return result;
        }
        else
        {
            var diagnostics = new List<Diagnostic>();
            if (options.TargetSourceFiles == null)
            {
                diagnostics.AddRange(program.program.GetDeclarationDiagnostics(ctx, null) ?? []);
            }
            else
            {
                foreach (var targetSourceFile in options.TargetSourceFiles)
                {
                    diagnostics.AddRange(program.program.GetDeclarationDiagnostics(ctx, targetSourceFile) ?? []);
                }
            }
            var result = new EmitResult
            {
                EmitSkipped = true,
                Diagnostics = diagnostics.Count == 0 ? null : diagnostics,
            };
            if ((result.Diagnostics?.Count ?? 0) != 0)
            {
                updateHasEmitDiagnostics(result);
                program.snapshot.hasEmitDiagnostics = true;
            }
            return result;
        }
    }

    internal void updateHasEmitDiagnostics(EmitResult result)
    {
        if (result != null && (result.Diagnostics?.Count ?? 0) != 0)
        {
            Volatile.Write(ref _hasEmitDiagnostics, 1);
        }
    }

    internal void emitBuildInfo(EmitOptions options, EmitResult result)
    {
        var buildInfoResult = program.emitBuildInfo(ctx, options);
        if (buildInfoResult != null)
        {
            if (buildInfoResult.Diagnostics != null)
            {
                (result.Diagnostics ??= []).AddRange(buildInfoResult.Diagnostics);
            }
            if (buildInfoResult.EmittedFiles != null)
            {
                (result.EmittedFiles ??= []).AddRange(buildInfoResult.EmittedFiles);
            }
        }
    }

    internal List<EmitResult> emitFilesIncremental(EmitOptions options)
    {
        // Get all affected files
        IncrementalUtil.collectAllAffectedFiles(ctx, program);
        if (ctx.Err() != null)
        {
            return null;
        }

        var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(program.program.SingleThreaded()));
        program.snapshot.affectedFilesPendingEmit.Range((path, emitKind) =>
        {
            var affectedFile = program.program.GetSourceFileByPath(path);
            if (affectedFile == null || !program.program.SourceFileMayBeEmitted(affectedFile, false))
            {
                lock (deletedPendingKinds)
                {
                    deletedPendingKinds.Add(path);
                }
                return true;
            }
            var pendingKind = getPendingEmitKindForEmitOptions(emitKind, options);
            if (pendingKind != 0)
            {
                wg.Queue(() =>
                {
                    // Determine if we can do partial emit
                    EmitOnly emitOnly = default;
                    if ((pendingKind & FileEmitKind.AllJs) != 0)
                    {
                        emitOnly = EmitOnly.Js;
                    }
                    if ((pendingKind & FileEmitKind.AllDts) != 0)
                    {
                        if (emitOnly == EmitOnly.Js)
                        {
                            emitOnly = EmitOnly.All;
                        }
                        else
                        {
                            emitOnly = EmitOnly.Dts;
                        }
                    }
                    EmitResult result;
                    if (!isForDtsErrors)
                    {
                        result = program.program.Emit(ctx, getEmitOptions(new EmitOptions
                        {
                            TargetSourceFiles = CoreUtil.SingleElementSlice(affectedFile),
                            EmitOnly = emitOnly,
                            WriteFile = options.WriteFile,
                        }));
                    }
                    else
                    {
                        var diags = program.program.GetDeclarationDiagnostics(ctx, affectedFile);
                        result = new EmitResult
                        {
                            EmitSkipped = true,
                            Diagnostics = diags == null ? null : [.. diags],
                        };
                    }
                    updateHasEmitDiagnostics(result);

                    // Update the pendingEmit for the file
                    emitUpdates.Store(path, new emitUpdate { pendingKind = IncrementalUtil.getPendingEmitKind(emitKind, pendingKind), result = result });
                });
            }
            return true;
        });
        wg.RunAndWait();
        if (ctx.Err() != null)
        {
            return null;
        }

        // Get updated errors that were not included in affected files emit
        program.snapshot.emitDiagnosticsPerFile.Range((path, diagnostics) =>
        {
            if (!emitUpdates.Load(path).ok)
            {
                var affectedFile = program.program.GetSourceFileByPath(path);
                if (affectedFile == null || !program.program.SourceFileMayBeEmitted(affectedFile, false))
                {
                    deletedPendingKinds.Add(path);
                    return true;
                }
                var (pendingKind, _) = program.snapshot.affectedFilesPendingEmit.Load(path);
                var diags = diagnostics.getDiagnostics(program.program, affectedFile);
                emitUpdates.Store(path, new emitUpdate
                {
                    pendingKind = pendingKind,
                    result = new EmitResult
                    {
                        EmitSkipped = true,
                        Diagnostics = diags == null ? null : [.. diags],
                    },
                    dtsErrorsFromCache = true,
                });
            }
            return true;
        });

        return updateSnapshot();
    }

    internal EmitOptions getEmitOptions(EmitOptions options)
    {
        if (!program.snapshot.options.GetEmitDeclarations())
        {
            return options;
        }
        bool canUseIncrementalState = program.snapshot.canUseIncrementalState();
        return new EmitOptions
        {
            TargetSourceFiles = options.TargetSourceFiles,
            EmitOnly = options.EmitOnly,
            ForceEmit = options.ForceEmit,
            WriteFile = (fileName, text, data) =>
            {
                bool differsOnlyInMap = false;
                if (fileName.IsDeclarationFile())
                {
                    if (canUseIncrementalState)
                    {
                        string emitSignature = "";
                        var (info, _) = program.snapshot.fileInfos.Load(data.SourceFile.PathKey());
                        string signature = program.snapshot.computeSignatureWithDiagnostics(data.SourceFile, text, data);
                        // With d.ts diagnostics they are also part of the signature so emitSignature will be different from it since its just hash of d.ts
                        if ((data.Diagnostics?.Length ?? 0) == 0)
                        {
                            emitSignature = signature;
                        }
                        if (signature != info.signature)
                        {
                            signatures.Store(data.SourceFile.PathKey(), signature);
                        }

                        // Store d.ts emit hash so later can be compared to check if d.ts has changed.
                        // Currently we do this only for composite projects since these are the only projects that can be referenced by other projects
                        // and would need their d.ts change time in --build mode
                        if (skipDtsOutputOfComposite(data.SourceFile, fileName, text, data, emitSignature, ref differsOnlyInMap))
                        {
                            return null;
                        }
                    }
                }

                DateTime aTime = default;
                if (differsOnlyInMap)
                {
                    aTime = program.host.GetMTime(fileName);
                }
                Exception err;
                if (options.WriteFile != null)
                {
                    err = options.WriteFile(fileName, text, data);
                }
                else
                {
                    err = program.program.Host().FS().WriteFile(fileName, text);
                }
                if (err == null && differsOnlyInMap)
                {
                    // Revert the time to original one
                    err = program.host.SetMTime(fileName, aTime);
                }
                return err;
            },
        };
    }

    /// <summary>
    /// Compare to existing computed signature and store it or handle the changes in d.ts map option from before
    /// returning undefined means that, we dont need to emit this d.ts file since its contents didnt change
    /// </summary>
    internal bool skipDtsOutputOfComposite(SourceFile file, RootedFilePath outputFileName, string text, WriteFileData data, string newSignature, ref bool differsOnlyInMap)
    {
        if (!program.snapshot.options.Composite.IsTrue())
        {
            return false;
        }
        string oldSignature = "";
        var (oldSignatureFormat, ok) = program.snapshot.emitSignatures.Load(file.PathKey());
        if (ok)
        {
            if (oldSignatureFormat.signature != "")
            {
                oldSignature = oldSignatureFormat.signature;
            }
            else
            {
                oldSignature = oldSignatureFormat.signatureWithDifferentOptions[0];
            }
        }
        if (newSignature == "")
        {
            newSignature = program.snapshot.computeHash(IncrementalUtil.getTextHandlingSourceMapForSignature(text, data));
        }
        // Dont write dts files if they didn't change
        if (newSignature == oldSignature)
        {
            // If the signature was encoded as string the dts map options match so nothing to do
            if (oldSignatureFormat != null && oldSignatureFormat.signature == oldSignature)
            {
                data.SkippedDtsWrite = true;
                return true;
            }
            // Mark as differsOnlyInMap so that we can reverse the timestamp with --build so that
            // the downstream projects dont detect this as change in d.ts file
            differsOnlyInMap = program.Options().Build.IsTrue();
        }
        else
        {
            latestChangedDtsFiles.Store(file.PathKey(), outputFileName);
        }
        emitSignatures.Store(file.PathKey(), new emitSignature { signature = newSignature });
        return false;
    }

    internal List<EmitResult> updateSnapshot()
    {
        if (program.snapshot.canUseIncrementalState())
        {
            signatures.Range((file, signature) =>
            {
                var (info, _) = program.snapshot.fileInfos.Load(file);
                info.signature = signature;
                if (program.testingData != null)
                {
                    program.testingData.UpdatedSignatureKinds[file] = SignatureUpdateKind.StoredAtEmit;
                }
                program.snapshot.buildInfoEmitPendingStore(true);
                return true;
            });
            emitSignatures.Range((file, signature) =>
            {
                program.snapshot.emitSignatures.Store(file, signature);
                program.snapshot.buildInfoEmitPendingStore(true);
                return true;
            });
            foreach (var file in deletedPendingKinds.Keys() ?? [])
            {
                program.snapshot.affectedFilesPendingEmit.Delete(file);
                program.snapshot.buildInfoEmitPendingStore(true);
            }
            // Always use correct order when to collect the result
            List<EmitResult> results = null;
            foreach (var file in program.GetSourceFiles())
            {
                var (latestChangedDtsFile, hasLatest) = latestChangedDtsFiles.Load(file.PathKey());
                if (hasLatest)
                {
                    program.snapshot.latestChangedDtsFile = latestChangedDtsFile;
                    program.snapshot.buildInfoEmitPendingStore(true);
                    program.snapshot.hasChangedDtsFile = true;
                }
                var (update, ok) = emitUpdates.Load(file.PathKey());
                if (ok)
                {
                    if (!update.dtsErrorsFromCache)
                    {
                        if (update.pendingKind == 0)
                        {
                            program.snapshot.affectedFilesPendingEmit.Delete(file.PathKey());
                        }
                        else
                        {
                            program.snapshot.affectedFilesPendingEmit.Store(file.PathKey(), update.pendingKind);
                        }
                        program.snapshot.buildInfoEmitPendingStore(true);
                    }
                    if (update.result != null)
                    {
                        (results ??= []).Add(update.result);
                        if ((update.result.Diagnostics?.Count ?? 0) != 0)
                        {
                            program.snapshot.emitDiagnosticsPerFile.Store(file.PathKey(), new DiagnosticsOrBuildInfoDiagnosticsWithFileName { diagnostics = [.. update.result.Diagnostics] });
                        }
                    }
                }
            }
            return results;
        }
        else if (Volatile.Read(ref _hasEmitDiagnostics) != 0)
        {
            program.snapshot.hasEmitDiagnostics = true;
        }
        return null;
    }
}

public static partial class IncrementalUtil
{
    internal static EmitResult emitFiles(Context ctx, Program program, EmitOptions options, bool isForDtsErrors)
    {
        var emitHandler = new emitFilesHandler { ctx = ctx, program = program, isForDtsErrors = isForDtsErrors };

        // Single file emit - do direct from program
        if (!isForDtsErrors && options.TargetSourceFiles != null)
        {
            var result = program.program.Emit(ctx, emitHandler.getEmitOptions(options));
            emitHandler.updateHasEmitDiagnostics(result);
            if (ctx.Err() != null)
            {
                return null;
            }
            emitHandler.updateSnapshot();
            return result;
        }

        // Emit only affected files if using builder for emit
        return emitHandler.emitAllAffectedFiles(options);
    }
}

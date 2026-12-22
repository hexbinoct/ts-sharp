// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/program.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Json;
using TsSharp.OutputPathing;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using CompilerProgram = TsSharp.Compiling.Program;

namespace TsSharp.Execute.Incremental;

/// <summary>Go: <c>incremental.SignatureUpdateKind</c>.</summary>
public enum SignatureUpdateKind : byte
{
    ComputedDts = 0,
    StoredAtEmit = 1,
    UsedVersion = 2,
}

/// <summary>Go: <c>incremental.TestingData</c>.</summary>
public sealed class TestingData
{
    public SyncMap<PathKey, DiagnosticsOrBuildInfoDiagnosticsWithFileName> SemanticDiagnosticsPerFile;
    public SyncMap<PathKey, DiagnosticsOrBuildInfoDiagnosticsWithFileName> OldProgramSemanticDiagnosticsPerFile;
    public Dictionary<PathKey, SignatureUpdateKind> UpdatedSignatureKinds;
}

/// <summary>Go: <c>incremental.Program</c>.</summary>
public sealed class Program : ProgramLike
{
    internal Snapshot snapshot;
    internal CompilerProgram program;
    internal Host host;

    // Testing data
    internal TestingData testingData;

    private readonly Lock nestedEmitMu = new();
    private Func<DateTime> nestedEmitNow;
    private int nestedEmitDepth;
    private DateTime nestedEmitStart;
    private TimeSpan nestedEmitTime;

    internal Program(Snapshot snapshot)
    {
        this.snapshot = snapshot;
    }

    public TestingData GetTestingData() => testingData;

    internal void SetNestedEmitNow(Func<DateTime> now) => nestedEmitNow = now;

    internal Action beginNestedEmit()
    {
        Func<DateTime> now;
        lock (nestedEmitMu)
        {
            now = nestedEmitNow;
            if (now == null)
            {
                return static () => { };
            }
            if (nestedEmitDepth == 0)
            {
                nestedEmitStart = now();
            }
            nestedEmitDepth++;
        }

        return () =>
        {
            lock (nestedEmitMu)
            {
                nestedEmitDepth--;
                if (nestedEmitDepth == 0)
                {
                    nestedEmitTime += now() - nestedEmitStart;
                }
            }
        };
    }

    public TimeSpan TakeNestedEmitTime()
    {
        lock (nestedEmitMu)
        {
            var result = nestedEmitTime;
            nestedEmitTime = TimeSpan.Zero;
            return result;
        }
    }

    private void panicIfNoProgram(string method)
    {
        if (program == null)
        {
            throw new InvalidOperationException(method + ": should not be called without program");
        }
    }

    public CompilerProgram GetProgram()
    {
        panicIfNoProgram("GetProgram");
        return program;
    }

    public void ForEachEmittedDeclarationFile(Action<RootedFilePath, SourceFile> action)
    {
        panicIfNoProgram("ForEachEmittedDeclarationFile");
        if (Options().NoEmit.IsTrue())
        {
            return;
        }
        snapshot.emitSignatures.Range((path, _) =>
        {
            var sourceFile = program.GetSourceFileByPath(path);
            if (sourceFile != null && program.SourceFileMayBeEmitted(sourceFile, false))
            {
                var output = OutputPathsUtil.GetOutputPathsFor(sourceFile, Options(), program, default).DeclarationFilePath();
                if (!output.IsEmpty)
                {
                    action(output, sourceFile);
                }
            }
            return true;
        });
    }

    public bool HasChangedDtsFile() => snapshot.hasChangedDtsFile;

    /// <summary>Options implements compiler.AnyProgram interface.</summary>
    public CompilerOptions Options() => snapshot.options;

    /// <summary>CommonSourceDirectory implements compiler.AnyProgram interface.</summary>
    public RootedDirectoryPath CommonSourceDirectory()
    {
        panicIfNoProgram("CommonSourceDirectory");
        return program.CommonSourceDirectory();
    }

    /// <summary>Program implements compiler.AnyProgram interface.</summary>
    CompilerProgram ProgramLike.Program()
    {
        panicIfNoProgram("Program");
        return program;
    }

    /// <summary>IsSourceFileDefaultLibrary implements compiler.AnyProgram interface.</summary>
    public bool IsSourceFileDefaultLibrary(PathKey path)
    {
        panicIfNoProgram("IsSourceFileDefaultLibrary");
        return program.IsSourceFileDefaultLibrary(path);
    }

    /// <summary>GetSourceFiles implements compiler.AnyProgram interface.</summary>
    public SourceFile[] GetSourceFiles()
    {
        panicIfNoProgram("GetSourceFiles");
        return program.GetSourceFiles();
    }

    /// <summary>GetSourceFile implements compiler.AnyProgram interface.</summary>
    public SourceFile GetSourceFile(RootedFilePath path)
    {
        panicIfNoProgram("GetSourceFile");
        return program.GetSourceFile(path);
    }

    /// <summary>GetConfigFileParsingDiagnostics implements compiler.AnyProgram interface.</summary>
    public Diagnostic[] GetConfigFileParsingDiagnostics()
    {
        panicIfNoProgram("GetConfigFileParsingDiagnostics");
        return program.GetConfigFileParsingDiagnostics();
    }

    /// <summary>GetSyntacticDiagnostics implements compiler.AnyProgram interface.</summary>
    public Diagnostic[] GetSyntacticDiagnostics(Context ctx, SourceFile file)
    {
        panicIfNoProgram("GetSyntacticDiagnostics");
        return program.GetSyntacticDiagnostics(ctx, file);
    }

    /// <summary>GetBindDiagnostics implements compiler.AnyProgram interface.</summary>
    public Diagnostic[] GetBindDiagnostics(Context ctx, SourceFile file)
    {
        panicIfNoProgram("GetBindDiagnostics");
        return program.GetBindDiagnostics(ctx, file);
    }

    public Diagnostic[] GetProgramDiagnostics()
    {
        panicIfNoProgram("GetProgramDiagnostics");
        return program.GetProgramDiagnostics();
    }

    public Diagnostic[] GetGlobalDiagnostics(Context ctx)
    {
        panicIfNoProgram("GetGlobalDiagnostics");
        return program.GetGlobalDiagnostics(ctx);
    }

    /// <summary>GetSemanticDiagnostics implements compiler.AnyProgram interface.</summary>
    public Diagnostic[] GetSemanticDiagnostics(Context ctx, SourceFile file)
    {
        panicIfNoProgram("GetSemanticDiagnostics");
        if (snapshot.options.NoCheck.IsTrue())
        {
            return null;
        }

        // Ensure all the diagnsotics are cached
        collectSemanticDiagnosticsOfAffectedFiles(ctx, file);
        if (ctx.Err() != null)
        {
            return null;
        }

        // Return result from cache
        if (file != null)
        {
            return getSemanticDiagnosticsOfFile(file);
        }

        List<Diagnostic> diagnostics = null;
        foreach (var f in program.GetSourceFiles())
        {
            var d = getSemanticDiagnosticsOfFile(f);
            if (d != null && d.Length > 0)
            {
                (diagnostics ??= []).AddRange(d);
            }
        }
        return diagnostics?.ToArray();
    }

    private Diagnostic[] getSemanticDiagnosticsOfFile(SourceFile file)
    {
        var (cachedDiagnostics, ok) = snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
        if (!ok)
        {
            throw new InvalidOperationException("After handling all the affected files, there shouldnt be more changes");
        }
        var a = CompilerUtil.FilterNoEmitSemanticDiagnostics(cachedDiagnostics.getDiagnostics(program, file), snapshot.options) ?? [];
        var b = program.GetIncludeProcessorDiagnostics(file) ?? [];
        if (a.Length == 0 && b.Length == 0)
        {
            return null;
        }
        return [.. a, .. b];
    }

    /// <summary>GetDeclarationDiagnostics implements compiler.AnyProgram interface.</summary>
    public Diagnostic[] GetDeclarationDiagnostics(Context ctx, SourceFile file)
    {
        panicIfNoProgram("GetDeclarationDiagnostics");
        var result = IncrementalUtil.emitFiles(ctx, this, new EmitOptions
        {
            TargetSourceFiles = CoreUtil.SingleElementSlice(file),
        }, true);
        if (result != null)
        {
            return result.Diagnostics?.ToArray();
        }
        return null;
    }

    /// <summary>GetSuggestionDiagnostics implements compiler.AnyProgram interface.</summary>
    public Diagnostic[] GetSuggestionDiagnostics(Context ctx, SourceFile file)
    {
        panicIfNoProgram("GetSuggestionDiagnostics");
        return program.GetSuggestionDiagnostics(ctx, file); // TODO: incremental suggestion diagnostics (only relevant in editor incremental builder?)
    }

    public EmitResult Emit(Context ctx, EmitOptions options)
    {
        panicIfNoProgram("Emit");

        EmitResult result = null;
        if (!options.ForceEmit && options.EmitOnly != EmitOnly.BuilderSignature)
        {
            Func<EmitResult> emitBuildInfo = null;
            if (Options().NoEmit.IsTrue())
            {
                emitBuildInfo = () => this.emitBuildInfo(ctx, options);
            }
            result = CompilerUtil.HandleNoEmitOptions(ctx, this, options.TargetSourceFiles, emitBuildInfo);
            if (ctx.Err() != null)
            {
                return null;
            }
        }
        if (result != null)
        {
            if (options.TargetSourceFiles != null || Options().NoEmit.IsTrue())
            {
                return result;
            }

            // Emit buildInfo and combine result
            var buildInfoResult = emitBuildInfo(ctx, options);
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
            return result;
        }
        return IncrementalUtil.emitFiles(ctx, this, options, false);
    }

    /// <summary>Handle affected files and cache the semantic diagnostics for all of them or the file asked for</summary>
    private void collectSemanticDiagnosticsOfAffectedFiles(Context ctx, SourceFile file)
    {
        if (snapshot.canUseIncrementalState())
        {
            // Get all affected files
            IncrementalUtil.collectAllAffectedFiles(ctx, this);
            if (ctx.Err() != null)
            {
                return;
            }

            if (snapshot.semanticDiagnosticsPerFile.Size() == program.GetSourceFiles().Length)
            {
                // If we have all the files,
                return;
            }
        }

        SourceFile[] affectedFiles;
        if (file != null)
        {
            if (snapshot.semanticDiagnosticsPerFile.Load(file.PathKey()).ok)
            {
                return;
            }
            affectedFiles = [file];
        }
        else
        {
            var list = new List<SourceFile>();
            foreach (var f in program.GetSourceFiles())
            {
                if (!snapshot.semanticDiagnosticsPerFile.Load(f.PathKey()).ok)
                {
                    list.Add(f);
                }
            }
            affectedFiles = list.Count == 0 ? null : [.. list];
        }

        // Get their diagnostics and cache them
        var diagnosticsPerFile = program.GetSemanticDiagnosticsForIncremental(ctx, affectedFiles);
        // commit changes if no err
        if (ctx.Err() != null)
        {
            return;
        }

        // Commit changes to snapshot
        foreach (var entry in diagnosticsPerFile)
        {
            snapshot.semanticDiagnosticsPerFile.Store(entry.Key.PathKey(), new DiagnosticsOrBuildInfoDiagnosticsWithFileName { diagnostics = entry.Value });
        }
        if (snapshot.semanticDiagnosticsPerFile.Size() == program.GetSourceFiles().Length && snapshot.checkPending && !snapshot.options.NoCheck.IsTrue())
        {
            snapshot.checkPending = false;
        }
        snapshot.buildInfoEmitPendingStore(true);
    }

    internal EmitResult emitBuildInfo(Context ctx, EmitOptions options)
    {
        Action traceDone = program.Tracing()?.Push(Phase.Emit, "emitBuildInfo", null, true);
        try
        {
            var buildInfoFileName = OutputPathsUtil.GetBuildInfoFileName(
                snapshot.options,
                program.CaseSensitivity());
            if (buildInfoFileName.IsEmpty || program.IsEmitBlocked(buildInfoFileName))
            {
                return null;
            }
            if (snapshot.hasErrors == Tristate.TSUnknown)
            {
                ensureHasErrorsForState(ctx, program);
                if (snapshot.hasErrors != snapshot.hasErrorsFromOldState || snapshot.hasSemanticErrors != snapshot.hasSemanticErrorsFromOldState)
                {
                    snapshot.buildInfoEmitPendingStore(true);
                }
            }
            if (snapshot.packageJsons == null)
            {
                ensurePackageJsonsForState();
                if (!IncrementalUtil.pathsEqual(snapshot.packageJsons, snapshot.packageJsonsFromOldState) ||
                    !IncrementalUtil.pathsEqual(snapshot.missingPackageJsons, snapshot.missingPackageJsonsFromOldState))
                {
                    snapshot.buildInfoEmitPendingStore(true);
                }
            }
            if (!snapshot.buildInfoEmitPendingLoad())
            {
                return null;
            }
            if (ctx.Err() != null)
            {
                return null;
            }
            var (buildInfo, err) = IncrementalUtil.snapshotToBuildInfo(snapshot, program, buildInfoFileName);
            if (err != null)
            {
                return new EmitResult
                {
                    EmitSkipped = true,
                    Diagnostics = [CompilerUtil.ContentMapperProjectDiagnostic(err)],
                };
            }
            var (text, marshalErr) = JsonUtil.Marshal(buildInfo);
            if (marshalErr != null)
            {
                throw new InvalidOperationException("Failed to marshal build info: " + marshalErr.Message);
            }
            Exception writeErr;
            if (options.WriteFile != null)
            {
                writeErr = options.WriteFile(buildInfoFileName, text, new WriteFileData { BuildInfo = buildInfo });
            }
            else
            {
                writeErr = program.Host().FS().WriteFile(buildInfoFileName, text);
            }
            if (writeErr != null)
            {
                return new EmitResult
                {
                    EmitSkipped = true,
                    Diagnostics = [AstUtil.NewCompilerDiagnostic(Diagnostics.Could_not_write_file_0_Colon_1, buildInfoFileName, writeErr.Message)],
                };
            }
            snapshot.buildInfoEmitPendingStore(false);
            return new EmitResult
            {
                EmitSkipped = false,
                EmittedFiles = [buildInfoFileName],
            };
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    private void ensureHasErrorsForState(Context ctx, CompilerProgram program)
    {
        Func<bool> hasIncludeProcessingDiagnostics = null;
        bool hasEmitDiagnostics = false;
        if (snapshot.canUseIncrementalState())
        {
            foreach (var file in program.GetSourceFiles())
            {
                if (snapshot.emitDiagnosticsPerFile.Load(file.PathKey()).ok)
                {
                    // emit diagnostics will be encoded in buildInfo;
                    hasEmitDiagnostics = true;
                    break;
                }
                if (hasIncludeProcessingDiagnostics == null && (this.program.GetIncludeProcessorDiagnostics(file)?.Length ?? 0) > 0)
                {
                    hasIncludeProcessingDiagnostics = static () => true;
                }
            }
            hasIncludeProcessingDiagnostics ??= static () => false;
        }
        else
        {
            hasEmitDiagnostics = snapshot.hasEmitDiagnostics;
            hasIncludeProcessingDiagnostics = () =>
            {
                foreach (var file in program.GetSourceFiles())
                {
                    if ((this.program.GetIncludeProcessorDiagnostics(file)?.Length ?? 0) > 0)
                    {
                        return true;
                    }
                }
                return false;
            };
        }

        if (hasEmitDiagnostics)
        {
            // Record this for only non incremental build info
            snapshot.hasErrors = snapshot.options.IsIncremental() ? Tristate.TSFalse : Tristate.TSTrue;
            // Dont need to encode semantic errors state since the emit diagnostics are encoded
            snapshot.hasSemanticErrors = false;
            return;
        }

        if (hasIncludeProcessingDiagnostics() ||
            (program.GetConfigFileParsingDiagnostics()?.Length ?? 0) > 0 ||
            (program.GetSyntacticDiagnostics(ctx, null)?.Length ?? 0) > 0 ||
            (program.GetProgramDiagnostics()?.Length ?? 0) > 0 ||
            (program.GetGlobalDiagnostics(ctx)?.Length ?? 0) > 0)
        {
            snapshot.hasErrors = Tristate.TSTrue;
            // Dont need to encode semantic errors state since the syntax and program diagnostics are encoded as present
            snapshot.hasSemanticErrors = false;
            return;
        }

        snapshot.hasErrors = Tristate.TSFalse;
        // Check semantic and emit diagnostics first as we dont need to ask program about it
        foreach (var file in this.program.GetSourceFiles())
        {
            var (semanticDiagnostics, ok) = snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
            bool found;
            if (!ok)
            {
                // Missing semantic diagnostics in cache will be encoded in incremental buildInfo
                found = snapshot.options.IsIncremental();
            }
            else
            {
                // cached semantic diagnostics will be encoded in buildInfo
                found = (semanticDiagnostics.diagnostics?.Length ?? 0) > 0 || (semanticDiagnostics.buildInfoDiagnostics?.Count ?? 0) > 0;
            }
            if (found)
            {
                // Because semantic diagnostics are recorded in buildInfo, we dont need to encode hasErrors in incremental buildInfo
                // But encode as errors in non incremental buildInfo
                snapshot.hasSemanticErrors = !snapshot.options.IsIncremental();
                break;
            }
        }
    }

    private void ensurePackageJsonsForState()
    {
        var config = program.CommandLine().ConfigName().Directory();
        if (!config.IsEmpty)
        {
            program.PackageJsonCacheEntries((key, value) =>
            {
                if (value == null)
                {
                    return true;
                }
                var packageJson = value.PackageDirectory.ResolveFile("package.json");
                if (value.Exists() || value.DirectoryExists)
                {
                    packageJson = TsPathUtil.RootedFilePathFromPath(program.Host().FS().Realpath(packageJson.AsPath()));
                }
                if (value.Exists())
                {
                    (snapshot.packageJsons ??= []).Add(packageJson);
                }
                else if (packageJson.ContainsLowercaseDirectorySequence("/node_modules/"))
                {
                    (snapshot.missingPackageJsons ??= []).Add(packageJson);
                }
                return true;
            });
        }
        snapshot.packageJsons = IncrementalUtil.normalizePackageJsons(snapshot.packageJsons);
        snapshot.missingPackageJsons = IncrementalUtil.normalizePackageJsons(snapshot.missingPackageJsons);
    }

    public RootedFilePath[] PackageJsonLookupPaths()
    {
        var config = program.CommandLine().ConfigName().Directory();
        if (config.IsEmpty)
        {
            return null;
        }

        var packageJsons = new List<RootedFilePath>();
        program.PackageJsonCacheEntries((key, value) =>
        {
            if (value == null)
            {
                return true;
            }
            var packageJson = value.PackageDirectory.ResolveFile("package.json");
            if (value.Exists() || value.DirectoryExists)
            {
                packageJson = TsPathUtil.RootedFilePathFromPath(program.Host().FS().Realpath(packageJson.AsPath()));
            }
            packageJsons.Add(packageJson);
            return true;
        });
        return [.. IncrementalUtil.normalizePackageJsons(packageJsons)];
    }
}

public static partial class IncrementalUtil
{
    public static Program NewProgram(CompilerProgram program, Program oldProgram, Host host, Func<DateTime> nestedEmitNow, bool testing)
    {
        var incrementalProgram = new Program(programToSnapshot(program, oldProgram, testing))
        {
            program = program,
            host = host,
        };
        incrementalProgram.SetNestedEmitNow(nestedEmitNow);

        if (testing)
        {
            incrementalProgram.testingData = new TestingData
            {
                SemanticDiagnosticsPerFile = incrementalProgram.snapshot.semanticDiagnosticsPerFile,
                OldProgramSemanticDiagnosticsPerFile = oldProgram != null
                    ? oldProgram.snapshot.semanticDiagnosticsPerFile
                    : new SyncMap<PathKey, DiagnosticsOrBuildInfoDiagnosticsWithFileName>(),
                UpdatedSignatureKinds = new Dictionary<PathKey, SignatureUpdateKind>(),
            };
        }
        return incrementalProgram;
    }

    /// <summary>Go: <c>normalizePackageJsons</c> — slices.Sort (byte order) then core.Deduplicate; nil becomes empty.</summary>
    internal static List<RootedFilePath> normalizePackageJsons(List<RootedFilePath> packageJsons)
    {
        if (packageJsons == null)
        {
            return [];
        }
        packageJsons.Sort(static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        var result = new List<RootedFilePath>(packageJsons.Count);
        foreach (var p in packageJsons)
        {
            if (result.Count == 0 || result[^1] != p)
            {
                result.Add(p);
            }
        }
        return result;
    }

    /// <summary>Go: <c>slices.Equal</c> on path slices (nil equals empty).</summary>
    internal static bool pathsEqual(List<RootedFilePath> a, List<RootedFilePath> b)
    {
        int la = a?.Count ?? 0, lb = b?.Count ?? 0;
        if (la != lb)
        {
            return false;
        }
        for (int i = 0; i < la; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }
}

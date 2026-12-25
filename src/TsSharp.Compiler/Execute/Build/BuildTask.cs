// Ported from TypeScript v7.1.2: tsc/internal/execute/build/buildtask.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Incremental;
using TsSharp.Execute.Tsc;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using IncrementalProgram = TsSharp.Execute.Incremental.Program;

namespace TsSharp.Execute.Build;

/// <summary>Go: <c>buildKind</c>.</summary>
internal enum buildKind : uint
{
    buildKindNone = 0,
    buildKindPseudo = 1,
    buildKindProgram = 2,
}

/// <summary>Go: <c>upstreamTask</c>.</summary>
internal sealed class upstreamTask
{
    internal BuildTask task;
    internal int refIndex;
}

/// <summary>Go: <c>buildInfoEntry</c>.</summary>
internal sealed class buildInfoEntry
{
    internal BuildInfo buildInfo;
    internal RootedFilePath fileName;
    internal PathKey path;
    internal DateTime mTime;
    internal DateTime? dtsTime;
}

/// <summary>Go: <c>taskResult</c>.</summary>
internal sealed class taskResult
{
    internal readonly StringWriter builder = new();
    internal DiagnosticReporter reportStatus;
    internal DiagnosticReporter diagnosticReporter;
    internal ExitStatus exitStatus;
    internal Statistics statistics;
    internal IncrementalProgram program;
    internal buildKind buildKind;
    internal List<RootedFilePath> filesToDelete;
}

/// <summary>Go: <c>build.BuildTask</c>.</summary>
public sealed class BuildTask
{
    internal RootedFilePath config;
    internal PathKey path;
    internal ParsedCommandLine resolved;
    internal List<upstreamTask> upStream;
    internal List<BuildTask> downStream; // Only set and used in watch mode
    internal upToDateStatus status;
    internal GoDoneChan done;

    // task reporting
    internal taskResult result;
    internal GoDoneChan built; // closed when result is ready to be reported

    internal buildInfoEntry buildInfoEntry;
    internal readonly Lock buildInfoEntryMu = new();
    internal RootedFilePath[] packageJsons;

    internal List<Diagnostic> errors;
    private int pendingFlag; // Go: pending atomic.Bool
    internal bool isInitialCycle;
    internal readonly Lock downStreamUpdateMu = new();
    internal bool dirty;

    private readonly Lock contentMapperProjectOnceMu = new();
    private bool contentMapperProjectOnceDone;
    internal Project contentMapperProject;
    internal Exception contentMapperProjectErr;

    internal bool pendingLoad() => Volatile.Read(ref pendingFlag) != 0;

    internal void pendingStore(bool value) => Volatile.Write(ref pendingFlag, value ? 1 : 0);

    internal (Project project, Exception err) getContentMapperProject(Orchestrator orchestrator)
    {
        lock (contentMapperProjectOnceMu)
        {
            if (!contentMapperProjectOnceDone)
            {
                contentMapperProjectOnceDone = true;
                if (orchestrator.contentMapperHost != null && resolved != null && (resolved.ContentMappers()?.Length ?? 0) != 0)
                {
                    contentMapperProject = orchestrator.contentMapperHost.Project(new ProjectSpec
                    {
                        ConfigFileName = resolved.ConfigName(),
                        Mappers = resolved.ContentMappers(),
                        CompilerOptions = resolved.CompilerOptions(),
                    });
                }
            }
        }
        return (contentMapperProject, contentMapperProjectErr);
    }

    internal void refreshContentMapperProject(Orchestrator orchestrator)
    {
        if (contentMapperProject != null)
        {
            contentMapperProjectErr = contentMapperProject.Refresh();
        }
    }

    internal void waitOnUpstream(Context ctx)
    {
        foreach (var upstream in upStream ?? [])
        {
            if (!upstream.task.done.Wait(ctx.CancellationToken))
            {
                return;
            }
        }
    }

    internal void unblockDownstream()
    {
        pendingStore(false);
        isInitialCycle = false;
        done.Close();
    }

    internal void reportDiagnostic(Diagnostic err)
    {
        (errors ??= []).Add(err);
        result.diagnosticReporter(err);
    }

    internal void report(Orchestrator orchestrator, PathKey configPath, OrchestratorResult buildResult)
    {
        if (errors != null && errors.Count > 0)
        {
            buildResult.Errors ??= [];
            buildResult.Errors.AddRange(errors);
        }
        orchestrator.opts.Sys.Writer().Write(result.builder.ToString());
        if (result.exitStatus > buildResult.Result.Status)
        {
            buildResult.Result.Status = result.exitStatus;
        }
        if (result.statistics != null)
        {
            buildResult.Statistics.Aggregate(result.statistics);
        }
        // If we built the program, or updated timestamps, or had errors, we need to
        // delete files that are no longer needed
        switch (result.buildKind)
        {
            case buildKind.buildKindProgram:
                orchestrator.opts.Testing?.OnProgram(result.program);
                buildResult.Statistics.ProjectsBuilt++;
                break;
            case buildKind.buildKindPseudo:
                buildResult.Statistics.TimestampUpdates++;
                break;
        }
        if (result.filesToDelete != null)
        {
            (buildResult.FilesToDelete ??= []).AddRange(result.filesToDelete);
        }
        result = null;
    }

    internal void buildProject(Context ctx, Orchestrator orchestrator, PathKey path)
    {
        try
        {
            // Wait on upstream tasks to complete
            waitOnUpstream(ctx);
            if (ctx.Err() != null)
            {
                result.exitStatus = ExitStatus.Cancelled;
                return;
            }
            if (pendingLoad())
            {
                var status = getUpToDateStatus(ctx, orchestrator, path);
                if (ctx.Err() != null)
                {
                    result.exitStatus = ExitStatus.Cancelled;
                    return;
                }
                this.status = status;
                reportUpToDateStatus(orchestrator);
                bool handled = handleStatusThatDoesntRequireBuild(ctx, orchestrator);
                if (ctx.Err() != null)
                {
                    result.exitStatus = ExitStatus.Cancelled;
                    return;
                }
                if (!handled)
                {
                    compileAndEmit(ctx, orchestrator, path);
                    if (ctx.Err() == null)
                    {
                        updateDownstream(orchestrator, path);
                    }
                }
                else
                {
                    if (resolved != null)
                    {
                        foreach (var diagnostic in resolved.GetConfigFileParsingDiagnostics())
                        {
                            reportDiagnostic(diagnostic);
                        }
                    }
                    if (errors != null && errors.Count > 0)
                    {
                        result.exitStatus = ExitStatus.DiagnosticsPresent_OutputsSkipped;
                    }
                }
            }
            else
            {
                if (errors != null && errors.Count > 0)
                {
                    reportUpToDateStatus(orchestrator);
                    foreach (var err in errors)
                    {
                        // Should not add the diagnostics so just reporting
                        result.diagnosticReporter(err);
                    }
                }
            }
        }
        finally
        {
            unblockDownstream();
        }
    }

    internal void updateDownstream(Orchestrator orchestrator, PathKey path)
    {
        if (isInitialCycle)
        {
            return;
        }
        if (orchestrator.opts.Command.BuildOptions.StopBuildOnErrors.IsTrue() && status.isError())
        {
            return;
        }
        if (result.program == null)
        {
            foreach (var downStream in this.downStream ?? [])
            {
                lock (downStream.downStreamUpdateMu)
                {
                    downStream.resetStatus();
                    downStream.pendingStore(true);
                }
            }
            return;
        }

        foreach (var downStream in this.downStream ?? [])
        {
            lock (downStream.downStreamUpdateMu)
            {
                if (downStream.status != null)
                {
                    switch (downStream.status.kind)
                    {
                        case upToDateStatusType.upToDateStatusTypeUpToDate:
                            if (!result.program.HasChangedDtsFile())
                            {
                                downStream.status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeUpToDateWithUpstreamTypes, data = downStream.status.data };
                                break;
                            }
                            goto case upToDateStatusType.upToDateStatusTypeUpToDateWithUpstreamTypes;
                        case upToDateStatusType.upToDateStatusTypeUpToDateWithUpstreamTypes:
                        case upToDateStatusType.upToDateStatusTypeUpToDateWithInputFileText:
                            if (result.program.HasChangedDtsFile())
                            {
                                downStream.status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(config.AsPath(), downStream.status.oldestOutputFileName()) };
                            }
                            break;
                        case upToDateStatusType.upToDateStatusTypeUpstreamErrors:
                            var upstreamErrors = downStream.status.upstreamErrors();
                            var refConfig = CoreUtil.ResolveConfigFileNameOfProjectReference(upstreamErrors.@ref);
                            if (orchestrator.caseSensitivity.PathKey(refConfig.AsPath()) == path)
                            {
                                downStream.resetStatus();
                            }
                            break;
                    }
                }
                downStream.pendingStore(true);
            }
        }
    }

    internal GcHints.Project gcProject;

    internal void compileAndEmit(Context ctx, Orchestrator orchestrator, PathKey path)
    {
        errors = null;
        if (orchestrator.opts.Command.BuildOptions.Verbose.IsTrue())
        {
            result.reportStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.Building_project_0, orchestrator.relativeFileName(config)));
        }

        // Real build
        if (!orchestrator.opts.Command.CompilerOptions.Watch.IsTrue())
        {
            BatchHeap.Begin();
            gcProject = GcHints.StartProject();
        }
        var compileTimes = new CompileTimes();
        orchestrator.host.configTimes.TryLoad(path, out var configTime);
        compileTimes.ConfigTime = configTime;
        var buildInfoReadStart = orchestrator.opts.Sys.Now();
        IncrementalProgram oldProgram = null;
        var (contentMapperProject, err) = getContentMapperProject(orchestrator);
        if (err != null)
        {
            reportDiagnostic(CompilerUtil.ContentMapperProjectDiagnostic(err));
            status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeBuildErrors };
            result.exitStatus = ExitStatus.DiagnosticsPresent_OutputsSkipped;
            return;
        }
        var compilerHost = new compilerHost
        {
            host = orchestrator.host,
            trace = TscUtil.GetTraceWithWriterFromSys(result.builder, orchestrator.opts.Command.Locale(), orchestrator.opts.Testing),
            contentMapperProject = contentMapperProject,
        };
        if (!orchestrator.opts.Command.BuildOptions.Force.IsTrue())
        {
            oldProgram = IncrementalUtil.ReadBuildInfoProgram(resolved, orchestrator.host, compilerHost);
        }
        compileTimes.BuildInfoReadTime = orchestrator.opts.Sys.Now() - buildInfoReadStart;
        var parseStart = orchestrator.opts.Sys.Now();
        var (program, programErr) = CompilerUtil.NewProgram(ctx, new ProgramOptions
        {
            Config = resolved,
            Host = compilerHost,
        });
        if (programErr != null)
        {
            result.exitStatus = ExitStatus.Cancelled;
            return;
        }
        program.GcProject = gcProject;
        compileTimes.ParseTime = orchestrator.opts.Sys.Now() - parseStart;
        var changesComputeStart = orchestrator.opts.Sys.Now();
        result.program = IncrementalUtil.NewProgram(program, oldProgram, orchestrator.host, orchestrator.opts.Sys.Now, orchestrator.opts.Testing != null);
        compileTimes.ChangesComputeTime = orchestrator.opts.Sys.Now() - changesComputeStart;

        var (emitResult, statistics) = TscUtil.EmitAndReportStatistics(ctx, new EmitInput
        {
            Sys = orchestrator.opts.Sys,
            ProgramLike = result.program,
            Program = program,
            Config = resolved,
            ReportDiagnostic = reportDiagnostic,
            ReportErrorSummary = TscUtil.QuietDiagnosticsReporter,
            Writer = result.builder,
            WriteFile = (fileName, text, data) => writeFile(orchestrator, fileName, text, data),
            CompileTimes = compileTimes,
            Testing = orchestrator.opts.Testing,
            TestingMTimesCache = orchestrator.host.mTimes,
        });
        result.exitStatus = emitResult.Status;
        result.statistics = statistics;
        if (ctx.Err() != null)
        {
            return;
        }
        packageJsons = result.program.PackageJsonLookupPaths();
        int emittedCount = emitResult.EmitResult?.EmittedFiles?.Count ?? 0;
        if ((!program.Options().NoEmitOnError.IsTrue() || (emitResult.Diagnostics?.Length ?? 0) == 0) &&
            (emittedCount > 0 || status.kind != upToDateStatusType.upToDateStatusTypeOutOfDateBuildInfoWithErrors))
        {
            // Update time stamps for rest of the outputs
            updateTimeStamps(ctx, orchestrator, emitResult.EmitResult?.EmittedFiles, Diagnostics.Updating_unchanged_output_timestamps_of_project_0);
        }
        if (ctx.Err() != null)
        {
            result.exitStatus = ExitStatus.Cancelled;
            return;
        }
        result.buildKind = buildKind.buildKindProgram;
        if (emitResult.Status == ExitStatus.DiagnosticsPresent_OutputsSkipped || emitResult.Status == ExitStatus.DiagnosticsPresent_OutputsGenerated)
        {
            status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeBuildErrors };
        }
        else
        {
            RootedFilePath oldestOutputFileName;
            if (emittedCount > 0)
            {
                oldestOutputFileName = emitResult.EmitResult.EmittedFiles[0];
            }
            else
            {
                oldestOutputFileName = CoreUtil.FirstOrNilSeq(resolved.GetOutputFileNames());
            }
            status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeUpToDate, data = oldestOutputFileName };
        }
    }

    internal bool handleStatusThatDoesntRequireBuild(Context ctx, Orchestrator orchestrator)
    {
        if (ctx.Err() != null)
        {
            return true;
        }
        switch (status.kind)
        {
            case upToDateStatusType.upToDateStatusTypeUpToDate:
                if (orchestrator.opts.Command.BuildOptions.Dry.IsTrue())
                {
                    result.reportStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.Project_0_is_up_to_date, config));
                }
                return true;
            case upToDateStatusType.upToDateStatusTypeUpstreamErrors:
                var upstreamStatus = status.upstreamErrors();
                if (orchestrator.opts.Command.BuildOptions.Verbose.IsTrue())
                {
                    result.reportStatus(AstUtil.NewCompilerDiagnostic(
                        upstreamStatus.refHasUpstreamErrors
                            ? Diagnostics.Skipping_build_of_project_0_because_its_dependency_1_was_not_built
                            : Diagnostics.Skipping_build_of_project_0_because_its_dependency_1_has_errors,
                        orchestrator.relativeFileName(config),
                        orchestrator.relativePath(upstreamStatus.@ref)));
                }
                return true;
            case upToDateStatusType.upToDateStatusTypeSolution:
                return true;
            case upToDateStatusType.upToDateStatusTypeConfigFileNotFound:
                reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.File_0_not_found, config));
                return true;
        }

        // update timestamps
        if (status.isPseudoBuild())
        {
            if (orchestrator.opts.Command.BuildOptions.Dry.IsTrue())
            {
                result.reportStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.A_non_dry_build_would_update_timestamps_for_output_of_project_0, config));
                status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeUpToDate };
                return true;
            }

            updateTimeStamps(ctx, orchestrator, null, Diagnostics.Updating_output_timestamps_of_project_0);
            if (ctx.Err() != null)
            {
                return true;
            }
            status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeUpToDate, data = status.data };
            result.buildKind = buildKind.buildKindPseudo;
            return true;
        }

        if (orchestrator.opts.Command.BuildOptions.Dry.IsTrue())
        {
            result.reportStatus(AstUtil.NewCompilerDiagnostic(Diagnostics.A_non_dry_build_would_build_project_0, config));
            status = new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeUpToDate };
            return true;
        }
        return false;
    }

    /// <summary>Returns nil when ctx is cancelled; the caller must check before adopting the status.</summary>
    internal upToDateStatus getUpToDateStatus(Context ctx, Orchestrator orchestrator, PathKey configPath)
    {
        if (ctx.Err() != null)
        {
            return null;
        }
        if (status != null)
        {
            return status;
        }
        // Config file not found
        if (resolved == null)
        {
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeConfigFileNotFound };
        }

        // Solution - nothing to build
        if (resolved.FileNames().Length == 0 && resolved.ProjectReferences() != null)
        {
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeSolution };
        }

        foreach (var upstream in upStream ?? [])
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            if (orchestrator.opts.Command.BuildOptions.StopBuildOnErrors.IsTrue() && upstream.task.status.isError())
            {
                // Upstream project has errors, so we cannot build this project
                return new upToDateStatus
                {
                    kind = upToDateStatusType.upToDateStatusTypeUpstreamErrors,
                    data = new upstreamErrors(resolved.ProjectReferences()[upstream.refIndex].Path, upstream.task.status.kind == upToDateStatusType.upToDateStatusTypeUpstreamErrors),
                };
            }
        }

        if (orchestrator.opts.Command.BuildOptions.Force.IsTrue())
        {
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeForceBuild };
        }

        // Check the build info
        var buildInfoPath = resolved.GetBuildInfoFileName();
        var getBuildInfoDirectory = CoreUtil.Memoize(() => buildInfoPath.Directory());
        var (buildInfo, buildInfoTime) = loadOrStoreBuildInfo(orchestrator, buildInfoPath);
        if (ctx.Err() != null)
        {
            return null;
        }
        if (buildInfo == null)
        {
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutputMissing, data = buildInfoPath };
        }

        // build info version
        if (!buildInfo.IsValidVersion())
        {
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeTsVersionOutputOfDate, data = buildInfo.Version };
        }

        // If a configured content mapper's identity has changed, files it produced may be stale.
        var (contentMapperProject, err) = getContentMapperProject(orchestrator);
        if (ctx.Err() != null)
        {
            return null;
        }
        var (contentMapperIdentities, identityErr) = IncrementalUtil.ContentMapperIdentities(contentMapperProject);
        if (ctx.Err() != null)
        {
            return null;
        }
        if (identityErr != null)
        {
            contentMapperProjectErr = identityErr;
        }
        if (err != null || identityErr != null || !buildInfo.ContentMapperIdentitiesMatch(contentMapperIdentities))
        {
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutOfDateOptions, data = buildInfoPath };
        }

        // Report errors if build info indicates errors
        if (buildInfo.Errors || // Errors that need to be reported irrespective of "--noCheck"
            (!resolved.CompilerOptions().NoCheck.IsTrue() && (buildInfo.SemanticErrors || buildInfo.CheckPending))) // Errors without --noCheck
        {
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutOfDateBuildInfoWithErrors, data = buildInfoPath };
        }

        if (resolved.CompilerOptions().IsIncremental())
        {
            if (!buildInfo.IsIncremental())
            {
                // Program options out of date
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutOfDateOptions, data = buildInfoPath };
            }

            // Errors need to be reported if build info has errors
            if ((resolved.CompilerOptions().GetEmitDeclarations() && buildInfo.EmitDiagnosticsPerFile != null) || // Always reported errors
                (!resolved.CompilerOptions().NoCheck.IsTrue() && // Semantic errors if not --noCheck
                    (buildInfo.ChangeFileSet != null || buildInfo.SemanticDiagnosticsPerFile != null)))
            {
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutOfDateBuildInfoWithErrors, data = buildInfoPath };
            }

            // Pending emit files
            if (!resolved.CompilerOptions().NoEmit.IsTrue() &&
                (buildInfo.ChangeFileSet != null || buildInfo.AffectedFilesPendingEmit != null))
            {
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutOfDateBuildInfoWithPendingEmit, data = buildInfoPath };
            }

            // Some of the emit files like source map or dts etc are not yet done
            if (buildInfo.IsEmitPending(resolved, getBuildInfoDirectory()))
            {
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutOfDateOptions, data = buildInfoPath };
            }
        }
        bool inputTextUnchanged = false;
        var oldestOutputFileAndTime = new fileAndTime(buildInfoPath, buildInfoTime);
        var newestInputFileAndTime = default(fileAndTime);
        var seenRoots = new Set<PathKey>();
        var getBuildInfoRootInfoReader = CoreUtil.Memoize(() => buildInfo.GetBuildInfoRootInfoReader(getBuildInfoDirectory(), orchestrator.caseSensitivity));
        foreach (var inputFile in resolved.FileNames())
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            var inputTime = orchestrator.host.GetMTime(inputFile);
            if (ctx.Err() != null)
            {
                return null;
            }
            if (inputTime == default)
            {
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileMissing, data = inputFile };
            }
            var inputPath = orchestrator.caseSensitivity.PathKey(inputFile.AsPath());
            if (inputTime > oldestOutputFileAndTime.time)
            {
                string version = "";
                string currentVersion = "";
                if (buildInfo.IsIncremental())
                {
                    var (buildInfoFileInfo, resolvedInputPath) = getBuildInfoRootInfoReader().GetBuildInfoFileInfo(inputPath);
                    var fileInfo = buildInfoFileInfo?.GetFileInfo();
                    if (fileInfo != null && fileInfo.Version() != "")
                    {
                        version = fileInfo.Version();
                        var (text, ok) = orchestrator.host.FS().ReadFile(resolvedInputPath);
                        if (ok)
                        {
                            if (ctx.Err() != null)
                            {
                                return null;
                            }
                            currentVersion = IncrementalUtil.ComputeHash(text, orchestrator.opts.Testing != null);
                            if (version == currentVersion)
                            {
                                inputTextUnchanged = true;
                            }
                        }
                    }
                }

                if (version == "" || version != currentVersion)
                {
                    return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(inputFile.AsPath(), buildInfoPath) };
                }
            }
            if (inputTime > newestInputFileAndTime.time)
            {
                newestInputFileAndTime = new fileAndTime(inputFile, inputTime);
            }
            seenRoots.Add(inputPath);
        }

        foreach (var root in getBuildInfoRootInfoReader().Roots())
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            if (!seenRoots.Has(root))
            {
                // File was root file when project was built but its not any more
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutOfDateRoots, data = new inputOutputName(getBuildInfoRootInfoReader().RootFileName(root).AsPath(), buildInfoPath) };
            }
        }

        if (buildInfo.IsIncremental())
        {
            var resolvedRoots = new Set<PathKey>();
            foreach (var root in getBuildInfoRootInfoReader().Roots())
            {
                if (ctx.Err() != null)
                {
                    return null;
                }
                var (_, resolvedRoot) = getBuildInfoRootInfoReader().GetBuildInfoFileInfo(root);
                if (!resolvedRoot.IsEmpty)
                {
                    resolvedRoots.Add(orchestrator.caseSensitivity.PathKey(resolvedRoot.AsPath()));
                }
            }
            for (int index = 0; index < buildInfo.FileInfos.Length; index++)
            {
                var buildInfoFileInfo = buildInfo.FileInfos[index];
                if (ctx.Err() != null)
                {
                    return null;
                }
                var buildInfoFileName = buildInfo.FileNames[index];
                // Lib files bundled with the compiler can change only with the version of the compiler,
                // which is already verified with buildInfo.Version
                if (IncrementalUtil.IsBuildInfoFileNameDefaultLibrary(buildInfoFileName))
                {
                    continue;
                }
                var inputFileName = IncrementalUtil.ResolveBuildInfoFileName(buildInfoFileName, getBuildInfoDirectory(), orchestrator.host.DefaultLibraryPath());
                var inputPath = orchestrator.caseSensitivity.PathKey(inputFileName.AsPath());
                // Root files are already checked
                if (seenRoots.Has(inputPath) || resolvedRoots.Has(inputPath))
                {
                    continue;
                }
                if (BuildUtil.isContentMapperVirtualFilePath(inputPath, getBuildInfoRootInfoReader()) &&
                    !orchestrator.host.FS().FileExists(inputFileName))
                {
                    continue;
                }
                var inputTime = orchestrator.host.GetMTime(inputFileName);
                if (ctx.Err() != null)
                {
                    return null;
                }
                if (inputTime == default)
                {
                    // Input file that was part of the program is missing (eg: dependency was removed)
                    return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileMissing, data = inputFileName };
                }

                if (inputTime > oldestOutputFileAndTime.time)
                {
                    string currentVersion = "";
                    string version = buildInfoFileInfo.GetFileInfo().Version();
                    if (version != "")
                    {
                        var (text, ok) = orchestrator.host.FS().ReadFile(inputFileName);
                        if (ok)
                        {
                            if (ctx.Err() != null)
                            {
                                return null;
                            }
                            currentVersion = IncrementalUtil.ComputeHash(text, orchestrator.opts.Testing != null);
                        }
                    }
                    if (version == "" || version != currentVersion)
                    {
                        return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(inputFileName.AsPath(), buildInfoPath) };
                    }
                    inputTextUnchanged = true;
                }
            }
        }

        if (!resolved.CompilerOptions().IsIncremental())
        {
            // Check output file stamps
            foreach (var outputFile in resolved.GetOutputFileNames())
            {
                if (ctx.Err() != null)
                {
                    return null;
                }
                var outputTime = orchestrator.host.GetMTime(outputFile);
                if (outputTime == default)
                {
                    // Output file missing
                    return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeOutputMissing, data = outputFile };
                }

                if (outputTime < newestInputFileAndTime.time)
                {
                    // Output file is older than input file
                    return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(newestInputFileAndTime.file.AsPath(), outputFile) };
                }

                if (outputTime < oldestOutputFileAndTime.time)
                {
                    oldestOutputFileAndTime = new fileAndTime(outputFile, outputTime);
                }
            }
        }

        bool refDtsUnchanged = false;
        foreach (var upstream in upStream ?? [])
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            if (upstream.task.status.kind == upToDateStatusType.upToDateStatusTypeSolution)
            {
                // Not dependent on the status or this upstream project
                // (eg: expected cycle was detected and hence skipped, or is solution)
                continue;
            }

            // If the upstream project's newest file is older than our oldest output,
            // we can't be out of date because of it
            // inputTime will not be present if we just built this project or updated timestamps
            // - in that case we do want to either build or update timestamps
            var refInputOutputFileAndTime = upstream.task.status.inputOutputFileAndTime();
            if (refInputOutputFileAndTime != null && refInputOutputFileAndTime.input.time != default && refInputOutputFileAndTime.input.time < oldestOutputFileAndTime.time)
            {
                continue;
            }

            // Check if tsbuildinfo path is shared, then we need to rebuild
            if (hasConflictingBuildInfo(orchestrator, upstream.task))
            {
                // We have an output older than an upstream output - we are out of date
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(resolved.ProjectReferences()[upstream.refIndex].Path, oldestOutputFileAndTime.file) };
            }

            // If the upstream project has only change .d.ts files, and we've built
            // *after* those files, then we're "pseudo up to date" and eligible for a fast rebuild
            var newestDtsChangeTime = upstream.task.getLatestChangedDtsMTime(orchestrator);
            if (newestDtsChangeTime != default && newestDtsChangeTime < oldestOutputFileAndTime.time)
            {
                refDtsUnchanged = true;
                continue;
            }

            // We have an output older than an upstream output - we are out of date
            return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(resolved.ProjectReferences()[upstream.refIndex].Path, oldestOutputFileAndTime.file) };
        }

        upToDateStatus checkInputFileTime(RootedFilePath inputFile)
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            var inputTime = orchestrator.host.GetMTime(inputFile);
            if (inputTime > oldestOutputFileAndTime.time)
            {
                // Output file is older than input file
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(inputFile.AsPath(), oldestOutputFileAndTime.file) };
            }
            return null;
        }

        var configStatus = checkInputFileTime(config);
        if (ctx.Err() != null)
        {
            return null;
        }
        if (configStatus != null)
        {
            return configStatus;
        }

        foreach (var extendedConfig in resolved.ExtendedSourceFiles() ?? [])
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            var extendedConfigStatus = checkInputFileTime(extendedConfig);
            if (extendedConfigStatus != null)
            {
                return extendedConfigStatus;
            }
        }

        foreach (var packageJson in buildInfo.GetPackageJsons(getBuildInfoDirectory()))
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            var packageJsonTime = orchestrator.host.GetMTime(packageJson);
            if (packageJsonTime == default)
            {
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileMissing, data = packageJson };
            }
            if (packageJsonTime > oldestOutputFileAndTime.time)
            {
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(packageJson.AsPath(), oldestOutputFileAndTime.file) };
            }
        }
        foreach (var packageJson in buildInfo.GetMissingPackageJsons(getBuildInfoDirectory()))
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            if (orchestrator.host.GetMTime(packageJson) != default)
            {
                return new upToDateStatus { kind = upToDateStatusType.upToDateStatusTypeInputFileNewer, data = new inputOutputName(packageJson.AsPath(), oldestOutputFileAndTime.file) };
            }
        }
        if (ctx.Err() != null)
        {
            return null;
        }
        var packageJsonList = new List<RootedFilePath>(buildInfo.GetPackageJsons(getBuildInfoDirectory()));
        packageJsonList.AddRange(buildInfo.GetMissingPackageJsons(getBuildInfoDirectory()));
        packageJsons = packageJsonList.ToArray();

        return new upToDateStatus
        {
            kind = refDtsUnchanged
                ? upToDateStatusType.upToDateStatusTypeUpToDateWithUpstreamTypes
                : inputTextUnchanged ? upToDateStatusType.upToDateStatusTypeUpToDateWithInputFileText : upToDateStatusType.upToDateStatusTypeUpToDate,
            data = new inputOutputFileAndTime(newestInputFileAndTime, oldestOutputFileAndTime),
        };
    }

    internal void reportUpToDateStatus(Orchestrator orchestrator)
    {
        if (!orchestrator.opts.Command.BuildOptions.Verbose.IsTrue())
        {
            return;
        }
        switch (status.kind)
        {
            case upToDateStatusType.upToDateStatusTypeConfigFileNotFound:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_config_file_does_not_exist,
                    orchestrator.relativeFileName(config)));
                break;
            case upToDateStatusType.upToDateStatusTypeUpstreamErrors:
                var upstreamStatus = status.upstreamErrors();
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    upstreamStatus.refHasUpstreamErrors
                        ? Diagnostics.Project_0_can_t_be_built_because_its_dependency_1_was_not_built
                        : Diagnostics.Project_0_can_t_be_built_because_its_dependency_1_has_errors,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativePath(upstreamStatus.@ref)));
                break;
            case upToDateStatusType.upToDateStatusTypeBuildErrors:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_it_has_errors,
                    orchestrator.relativeFileName(config)));
                break;
            case upToDateStatusType.upToDateStatusTypeUpToDate:
                // This is to ensure skipping verbose log for projects that were built,
                // and then some other package changed but this package doesnt need update
                if (status.inputOutputFileAndTime() is { } inputOutputFileAndTime)
                {
                    result.reportStatus(AstUtil.NewCompilerDiagnostic(
                        Diagnostics.Project_0_is_up_to_date_because_newest_input_1_is_older_than_output_2,
                        orchestrator.relativeFileName(config),
                        orchestrator.relativeFileName(inputOutputFileAndTime.input.file),
                        orchestrator.relativeFileName(inputOutputFileAndTime.output.file)));
                }
                break;
            case upToDateStatusType.upToDateStatusTypeUpToDateWithUpstreamTypes:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_up_to_date_with_d_ts_files_from_its_dependencies,
                    orchestrator.relativeFileName(config)));
                break;
            case upToDateStatusType.upToDateStatusTypeUpToDateWithInputFileText:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_up_to_date_but_needs_to_update_timestamps_of_output_files_that_are_older_than_input_files,
                    orchestrator.relativeFileName(config)));
                break;
            case upToDateStatusType.upToDateStatusTypeInputFileMissing:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_input_1_does_not_exist,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativeFileName((RootedFilePath)status.data)));
                break;
            case upToDateStatusType.upToDateStatusTypeOutputMissing:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_output_file_1_does_not_exist,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativeFileName((RootedFilePath)status.data)));
                break;
            case upToDateStatusType.upToDateStatusTypeInputFileNewer:
                var inputOutput = status.inputOutputName();
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_output_1_is_older_than_input_2,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativeFileName(inputOutput.output),
                    orchestrator.relativePath(inputOutput.input)));
                break;
            case upToDateStatusType.upToDateStatusTypeOutOfDateBuildInfoWithPendingEmit:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_buildinfo_file_1_indicates_that_some_of_the_changes_were_not_emitted,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativeFileName((RootedFilePath)status.data)));
                break;
            case upToDateStatusType.upToDateStatusTypeOutOfDateBuildInfoWithErrors:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_buildinfo_file_1_indicates_that_program_needs_to_report_errors,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativeFileName((RootedFilePath)status.data)));
                break;
            case upToDateStatusType.upToDateStatusTypeOutOfDateOptions:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_buildinfo_file_1_indicates_there_is_change_in_compilerOptions,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativeFileName((RootedFilePath)status.data)));
                break;
            case upToDateStatusType.upToDateStatusTypeOutOfDateRoots:
                var rootsInputOutput = status.inputOutputName();
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_buildinfo_file_1_indicates_that_file_2_was_root_file_of_compilation_but_not_any_more,
                    orchestrator.relativeFileName(config),
                    orchestrator.relativeFileName(rootsInputOutput.output),
                    orchestrator.relativePath(rootsInputOutput.input)));
                break;
            case upToDateStatusType.upToDateStatusTypeTsVersionOutputOfDate:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_out_of_date_because_output_for_it_was_generated_with_version_1_that_differs_with_current_version_2,
                    orchestrator.relativeFileName(config),
                    (string)status.data,
                    CoreUtil.Version()));
                break;
            case upToDateStatusType.upToDateStatusTypeForceBuild:
                result.reportStatus(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.Project_0_is_being_forcibly_rebuilt,
                    orchestrator.relativeFileName(config)));
                break;
            case upToDateStatusType.upToDateStatusTypeSolution:
                // Does not need to report status
                break;
            default:
                throw new InvalidOperationException("Unknown up to date status kind: " + ((ushort)status.kind).ToString(CultureInfo.InvariantCulture));
        }
    }

    internal bool canUpdateJsDtsOutputTimestamps() => !resolved.CompilerOptions().NoEmit.IsTrue() && !resolved.CompilerOptions().IsIncremental();

    internal void updateTimeStamps(Context ctx, Orchestrator orchestrator, List<RootedFilePath> emittedFiles, Message verboseMessage)
    {
        if (ctx.Err() != null)
        {
            return;
        }
        var emitted = CollectionsUtil.NewSetFromItems<RootedFilePath>(emittedFiles == null ? [] : System.Runtime.InteropServices.CollectionsMarshal.AsSpan(emittedFiles));
        bool verboseMessageReported = false;
        var buildInfoName = resolved.GetBuildInfoFileName();
        var now = orchestrator.opts.Sys.Now();
        void updateTimeStamp(RootedFilePath file)
        {
            if (ctx.Err() != null || emitted.Has(file))
            {
                return;
            }
            if (!verboseMessageReported && orchestrator.opts.Command.BuildOptions.Verbose.IsTrue())
            {
                result.reportStatus(AstUtil.NewCompilerDiagnostic(verboseMessage, orchestrator.relativeFileName(config)));
                verboseMessageReported = true;
            }
            if (ctx.Err() != null)
            {
                return;
            }
            var err = orchestrator.host.SetMTime(file, now);
            if (err == null)
            {
                if (file == buildInfoName)
                {
                    lock (buildInfoEntryMu)
                    {
                        if (buildInfoEntry != null)
                        {
                            buildInfoEntry.mTime = now;
                        }
                    }
                }
                else if (storeOutputTimeStamp(orchestrator))
                {
                    orchestrator.host.storeMTime(file, now);
                }
            }
        }

        if (canUpdateJsDtsOutputTimestamps())
        {
            foreach (var outputFile in resolved.GetOutputFileNames())
            {
                if (ctx.Err() != null)
                {
                    return;
                }
                updateTimeStamp(outputFile);
            }
        }
        updateTimeStamp(resolved.GetBuildInfoFileName());
    }

    internal void cleanProject(Context ctx, Orchestrator orchestrator, PathKey path)
    {
        if (ctx.Err() != null)
        {
            result.exitStatus = ExitStatus.Cancelled;
            return;
        }
        if (resolved == null)
        {
            reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.File_0_not_found, config));
            result.exitStatus = ExitStatus.DiagnosticsPresent_OutputsSkipped;
            return;
        }

        var inputs = new Set<PathKey>();
        foreach (var fileName in resolved.FileNames())
        {
            inputs.Add(orchestrator.caseSensitivity.PathKey(fileName.AsPath()));
        }
        foreach (var outputFile in resolved.GetOutputFileNames())
        {
            if (ctx.Err() != null)
            {
                break;
            }
            cleanProjectOutput(ctx, orchestrator, outputFile, inputs);
        }
        cleanProjectOutput(ctx, orchestrator, resolved.GetBuildInfoFileName(), inputs);
        if (ctx.Err() != null)
        {
            result.exitStatus = ExitStatus.Cancelled;
        }
    }

    internal void cleanProjectOutput(Context ctx, Orchestrator orchestrator, RootedFilePath outputFile, Set<PathKey> inputs)
    {
        if (ctx.Err() != null)
        {
            return;
        }
        var outputPath = orchestrator.caseSensitivity.PathKey(outputFile.AsPath());
        // If output name is same as input file name, do not delete and ignore the error
        if (inputs.Has(outputPath))
        {
            return;
        }
        if (orchestrator.host.FS().FileExists(outputFile))
        {
            if (ctx.Err() != null)
            {
                return;
            }
            if (!orchestrator.opts.Command.BuildOptions.Dry.IsTrue())
            {
                var err = orchestrator.host.FS().Remove(outputFile.AsPath());
                if (err != null)
                {
                    reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.Failed_to_delete_file_0, outputFile));
                }
            }
            else
            {
                (result.filesToDelete ??= []).Add(outputFile);
            }
        }
    }

    internal void updateWatch(Orchestrator orchestrator, SyncMap<PathKey, DateTime> oldCache)
    {
        if (resolved != null)
        {
            if (canUpdateJsDtsOutputTimestamps())
            {
                foreach (var outputFile in resolved.GetOutputFileNames())
                {
                    orchestrator.host.storeMTimeFromOldCache(outputFile, oldCache);
                }
            }
        }
    }

    internal void resetStatus()
    {
        status = null;
        pendingStore(true);
        errors = null;
    }

    internal void resetConfig(Orchestrator orchestrator, PathKey path)
    {
        dirty = true;
        orchestrator.host.resolvedReferences.delete(path);
    }

    internal (BuildInfo buildInfo, DateTime mTime) loadOrStoreBuildInfo(Orchestrator orchestrator, RootedFilePath buildInfoFileName)
    {
        var path = orchestrator.caseSensitivity.PathKey(buildInfoFileName.AsPath());
        lock (buildInfoEntryMu)
        {
            if (buildInfoEntry != null && buildInfoEntry.path == path)
            {
                return (buildInfoEntry.buildInfo, buildInfoEntry.mTime);
            }
            buildInfoEntry = new buildInfoEntry
            {
                buildInfo = IncrementalUtil.NewBuildInfoReader(orchestrator.host).ReadBuildInfo(resolved),
                fileName = buildInfoFileName,
                path = path,
            };
            DateTime mTime = default;
            if (buildInfoEntry.buildInfo != null)
            {
                mTime = orchestrator.host.GetMTime(buildInfoFileName);
            }
            buildInfoEntry.mTime = mTime;
            return (buildInfoEntry.buildInfo, mTime);
        }
    }

    internal void onBuildInfoEmit(Orchestrator orchestrator, RootedFilePath buildInfoFileName, BuildInfo buildInfo, bool hasChangedDtsFile)
    {
        lock (buildInfoEntryMu)
        {
            DateTime? dtsTime = null;
            var mTime = orchestrator.opts.Sys.Now();
            if (hasChangedDtsFile)
            {
                dtsTime = mTime;
            }
            else if (buildInfoEntry != null)
            {
                dtsTime = buildInfoEntry.dtsTime;
            }
            buildInfoEntry = new buildInfoEntry
            {
                buildInfo = buildInfo,
                fileName = buildInfoFileName,
                path = orchestrator.caseSensitivity.PathKey(buildInfoFileName.AsPath()),
                mTime = mTime,
                dtsTime = dtsTime,
            };
        }
    }

    internal bool hasConflictingBuildInfo(Orchestrator orchestrator, BuildTask upstream)
    {
        if (buildInfoEntry != null && upstream.buildInfoEntry != null)
        {
            return buildInfoEntry.path == upstream.buildInfoEntry.path;
        }
        return false;
    }

    internal DateTime getLatestChangedDtsMTime(Orchestrator orchestrator)
    {
        lock (buildInfoEntryMu)
        {
            if (buildInfoEntry.dtsTime is { } t)
            {
                return t;
            }
            var dtsTime = orchestrator.host.GetMTime(
                IncrementalUtil.ResolveBuildInfoFileName(
                    buildInfoEntry.buildInfo.LatestChangedDtsFile,
                    buildInfoEntry.fileName.Directory(),
                    orchestrator.host.DefaultLibraryPath()));
            buildInfoEntry.dtsTime = dtsTime;
            return dtsTime;
        }
    }

    internal bool storeOutputTimeStamp(Orchestrator orchestrator) =>
        orchestrator.opts.Command.CompilerOptions.Watch.IsTrue() && !resolved.CompilerOptions().IsIncremental();

    internal Exception writeFile(Orchestrator orchestrator, RootedFilePath fileName, string text, WriteFileData data)
    {
        var err = orchestrator.host.FS().WriteFile(fileName, text);
        if (err == null)
        {
            if (data != null && data.BuildInfo != null)
            {
                onBuildInfoEmit(orchestrator, fileName, (BuildInfo)data.BuildInfo, result.program.HasChangedDtsFile());
            }
            else if (storeOutputTimeStamp(orchestrator))
            {
                // Store time stamps
                orchestrator.host.storeMTime(fileName, orchestrator.opts.Sys.Now());
            }
        }
        return err;
    }
}

public static partial class BuildUtil
{
    internal static bool isContentMapperVirtualFilePath(PathKey inputPath, BuildInfoRootInfoReader roots)
    {
        string extension = inputPath.Extension();
        if (!ContentMapperUtil.IsSupportedVirtualExtension(extension))
        {
            return false;
        }

        string pathWithoutExtension = TsPathUtil.RemoveExtension(inputPath.AsString(), extension);
        // Go: strings.CutLast(pathWithoutExtension, ".")
        int dot = pathWithoutExtension.LastIndexOf('.');
        if (dot < 0)
        {
            return false;
        }
        string rootName = pathWithoutExtension[..dot];
        string index = pathWithoutExtension[(dot + 1)..];

        var (rootPath, ok) = TsPathUtil.TryPathKeyFromCanonical(rootName);
        if (!ok || !roots.HasRoot(rootPath))
        {
            return false;
        }

        // Go: strconv.Atoi(index)
        return long.TryParse(index, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    }
}

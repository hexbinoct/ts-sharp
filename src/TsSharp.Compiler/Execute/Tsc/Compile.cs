// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/compile.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Execute.Tsc;

/// <summary>
/// Go: <c>tsc.System</c>. Go's <c>io.Writer</c> is a <see cref="TextWriter"/> here; Spawn (from
/// <see cref="Spawner"/>, which Go's System satisfies implicitly) keeps the Go io types the content mapper host uses.
/// </summary>
public interface ISystem : Spawner
{
    TextWriter Writer();
    TextWriter ErrorWriter();
    IFS FS();
    RootedDirectoryPath DefaultLibraryPath();
    RootedDirectoryPath GetCurrentDirectory();
    bool WriteOutputIsTTY();
    int GetWidthOfTerminal();
    (string value, bool ok) GetEnvironmentVariable(string name);
    /// <summary>In UTC: a Go time knows its zone, a DateTime does not, and --build compares this with the times of files.</summary>
    DateTime Now();
    TimeSpan SinceStart();
}

/// <summary>Go: <c>tsc.ExitStatus</c>.</summary>
public enum ExitStatus
{
    Success = 0,
    DiagnosticsPresent_OutputsSkipped = 1,
    DiagnosticsPresent_OutputsGenerated = 2,
    InvalidProject_OutputsSkipped = 3,
    ProjectReferenceCycle_OutputsSkipped = 4,
    NotImplemented = 5,
    Cancelled = 6,
}

/// <summary>Go: <c>tsc.Watcher</c>.</summary>
public interface IWatcher
{
    void DoCycle(Context ctx);
}

/// <summary>Go: <c>tsc.CommandLineResult</c>.</summary>
public struct CommandLineResult
{
    public ExitStatus Status;
    public IWatcher Watcher;
}

/// <summary>Go: <c>tsc.CommandLineTesting</c>.</summary>
public interface ICommandLineTesting
{
    /// <summary>Ensure that all emitted files are timestamped in order to ensure they are deterministic for test baseline</summary>
    void OnEmittedFiles(EmitResult result, SyncMap<PathKey, DateTime> mTimesCache);
    void OnListFilesStart(TextWriter w);
    void OnListFilesEnd(TextWriter w);
    void OnStatisticsStart(TextWriter w);
    void OnStatisticsEnd(TextWriter w);
    void OnBuildStatusReportStart(TextWriter w);
    void OnBuildStatusReportEnd(TextWriter w);
    void OnWatchStatusReportStart();
    void OnWatchStatusReportEnd();
    Action<Message, object[]> GetTrace(TextWriter w, Locale locale);
    void OnProgram(TsSharp.Execute.Incremental.Program program);
}

/// <summary>Go: <c>tsc.CompileTimes</c>.</summary>
public sealed class CompileTimes
{
    public TimeSpan ConfigTime;
    public TimeSpan ParseTime;
    public Timings ContentMapperTimes;
    internal TimeSpan bindTime;
    internal TimeSpan checkTime;
    internal TimeSpan totalTime;
    internal TimeSpan emitTime;
    public TimeSpan BuildInfoReadTime;
    public TimeSpan ChangesComputeTime;
}

/// <summary>Go: <c>tsc.CompileAndEmitResult</c>.</summary>
public struct CompileAndEmitResult
{
    public Diagnostic[] Diagnostics;
    public EmitResult EmitResult;
    public ExitStatus Status;
    internal CompileTimes times;
}

public static partial class TscUtil
{
    /// <summary>Go: <c>tsc.newContentMapperLogger</c>.</summary>
    internal static Logger newContentMapperLogger(ISystem sys)
    {
        var (value, _) = sys.GetEnvironmentVariable("TS_CONTENT_MAPPER_DEBUG");
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }
        var writer = sys.ErrorWriter();
        var mu = new System.Threading.Lock();
        return message =>
        {
            lock (mu)
            {
                writer.Write(message);
                writer.Write('\n');
            }
        };
    }

    /// <summary>
    /// Go: <c>tsc.NewContentMapperHost</c>. NewContentMapperHost creates a content mapper host when content mappers are
    /// enabled via the --runExternalCode flag, spawning mapper processes through the system's Spawn. It returns null
    /// otherwise, in which case no content-mapped files can be loaded. The caller owns the host and must Close it when the
    /// compilation session ends.
    /// </summary>
    public static Host NewContentMapperHost(Context ctx, ISystem sys, CompilerOptions options)
    {
        if (!options.RunExternalCode.IsTrue())
        {
            return null;
        }
        var (diagnosticLocale, _) = LocaleUtil.Parse(options.Locale);
        return ContentMapperUtil.NewHostWithOptions(ctx, sys, diagnosticLocale, new HostOptions
        {
            Logger = newContentMapperLogger(sys),
        });
    }
}

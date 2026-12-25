// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/emit.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.IO;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Localization;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using SourceFile = TsSharp.Ast.SourceFile;

namespace TsSharp.Execute.Tsc;

/// <summary>Go: <c>tsc.EmitInput</c>.</summary>
public sealed class EmitInput
{
    public ISystem Sys;
    public ProgramLike ProgramLike;
    public Program Program;
    public ParsedCommandLine Config;
    public DiagnosticReporter ReportDiagnostic;
    public DiagnosticsReporter ReportErrorSummary;
    public TextWriter Writer;
    public WriteFile WriteFile;
    public CompileTimes CompileTimes;
    public ICommandLineTesting Testing;
    public SyncMap<PathKey, DateTime> TestingMTimesCache;
    public Tracing Tracing;
}

public static partial class TscUtil
{
    public static Action<Message, object[]> GetTraceWithWriterFromSys(TextWriter w, Locale locale, ICommandLineTesting testing)
    {
        if (testing == null)
        {
            return (msg, args) =>
            {
                w.Write(msg.Localize(locale, args));
                w.Write('\n');
            };
        }
        return testing.GetTrace(w, locale);
    }

    public static (CompileAndEmitResult result, Statistics statistics) EmitAndReportStatistics(Context ctx, EmitInput input)
    {
        Statistics statistics = null;
        var result = EmitFilesAndReportErrors(ctx, input);
        if (result.Status != ExitStatus.Success)
        {
            // compile exited early
            return (result, null);
        }
        result.times.totalTime = input.Sys.SinceStart();

        if (input.Config.CompilerOptions().Diagnostics.IsTrue() || input.Config.CompilerOptions().ExtendedDiagnostics.IsTrue())
        {
            // GC must be called twice to allow things to settle.
            GC.Collect();
            if (ctx.Err() != null)
            {
                return (cancelledCompilation(input.CompileTimes), null);
            }
            GC.Collect();
            if (ctx.Err() != null)
            {
                return (cancelledCompilation(input.CompileTimes), null);
            }
            var memStats = MemStats.Read();

            statistics = statisticsFromProgram(input, memStats);
            if (ctx.Err() != null)
            {
                return (cancelledCompilation(input.CompileTimes), null);
            }
            statistics.Report(input.Writer, input.Testing);
        }

        if (result.EmitResult.EmitSkipped && (result.Diagnostics?.Length ?? 0) > 0)
        {
            result.Status = ExitStatus.DiagnosticsPresent_OutputsSkipped;
        }
        else if ((result.Diagnostics?.Length ?? 0) > 0)
        {
            result.Status = ExitStatus.DiagnosticsPresent_OutputsGenerated;
        }
        return (result, statistics);
    }

    internal static CompileAndEmitResult cancelledCompilation(CompileTimes times) => new()
    {
        Status = ExitStatus.Cancelled,
        EmitResult = new EmitResult { EmitSkipped = true },
        times = times,
    };

    public static CompileAndEmitResult EmitFilesAndReportErrors(Context ctx, EmitInput input)
    {
        var result = new CompileAndEmitResult();
        result.times = input.CompileTimes;
        if (ctx.Err() != null)
        {
            return cancelledCompilation(input.CompileTimes);
        }

        var times = result.times;
        var allDiagnosticsList = CompilerUtil.GetDiagnosticsOfAnyProgram(
            ctx,
            input.ProgramLike,
            null,
            false,
            (c, file) =>
            {
                // Options diagnostics include global diagnostics (even though we collect them separately),
                // and global diagnostics create checkers, which then bind all of the files. Do this binding
                // early so we can track the time.
                Action traceDone = input.Tracing?.Push(Phase.Bind, "bindSourceFiles", null, true);
                try
                {
                    var bindStart = input.Sys.Now();
                    var diags = input.ProgramLike.GetBindDiagnostics(c, file);
                    times.bindTime = input.Sys.Now() - bindStart;
                    GcExperiment.LoadingDone();
                    return diags;
                }
                finally
                {
                    traceDone?.Invoke();
                }
            },
            (c, file) =>
            {
                Action traceDone = input.Tracing?.Push(Phase.Check, "checkSourceFiles", null, true);
                try
                {
                    var checkStart = input.Sys.Now();
                    var diags = input.ProgramLike.GetSemanticDiagnostics(c, file);
                    times.checkTime = input.Sys.Now() - checkStart;
                    if (input.ProgramLike is TsSharp.Execute.Incremental.Program program)
                    {
                        var nestedEmitTime = program.TakeNestedEmitTime();
                        if (nestedEmitTime > times.checkTime)
                        {
                            times.checkTime = TimeSpan.Zero;
                        }
                        else
                        {
                            times.checkTime -= nestedEmitTime;
                        }
                        times.emitTime += nestedEmitTime;
                    }
                    return diags;
                }
                finally
                {
                    traceDone?.Invoke();
                }
            });
        if (ctx.Err() != null)
        {
            return cancelledCompilation(input.CompileTimes);
        }

        var emitResult = new EmitResult { EmitSkipped = true, Diagnostics = [] };
        if (!input.ProgramLike.Options().ListFilesOnly.IsTrue())
        {
            var emitStart = input.Sys.Now();
            emitResult = input.ProgramLike.Emit(ctx, new EmitOptions { WriteFile = input.WriteFile });
            times.emitTime += input.Sys.Now() - emitStart;
        }
        if (ctx.Err() != null)
        {
            return cancelledCompilation(input.CompileTimes);
        }
        allDiagnosticsList ??= [];
        if (emitResult != null && emitResult.Diagnostics != null)
        {
            allDiagnosticsList.AddRange(emitResult.Diagnostics);
        }
        input.Testing?.OnEmittedFiles(emitResult, input.TestingMTimesCache);

        var allDiagnostics = CompilerUtil.SortAndDeduplicateDiagnostics(allDiagnosticsList.ToArray());
        foreach (var diagnostic in allDiagnostics)
        {
            if (ctx.Err() != null)
            {
                return cancelledCompilation(input.CompileTimes);
            }
            input.ReportDiagnostic(diagnostic);
        }
        if (ctx.Err() != null)
        {
            return cancelledCompilation(input.CompileTimes);
        }

        listFiles(ctx, input, emitResult);
        if (ctx.Err() != null)
        {
            return cancelledCompilation(input.CompileTimes);
        }

        input.ReportErrorSummary(allDiagnostics);
        result.Diagnostics = allDiagnostics;
        result.EmitResult = emitResult;
        result.Status = ExitStatus.Success;
        return result;
    }

    internal static void listFiles(Context ctx, EmitInput input, EmitResult emitResult)
    {
        input.Testing?.OnListFilesStart(input.Writer);
        try
        {
            var options = input.Program.Options();
            if (options.ListEmittedFiles.IsTrue())
            {
                foreach (var file in emitResult.EmittedFiles ?? [])
                {
                    if (ctx.Err() != null)
                    {
                        return;
                    }
                    input.Writer.Write("TSFILE: " + file.AsString() + "\n");
                }
            }
            if (options.ExplainFiles.IsTrue())
            {
                input.Program.ExplainFiles(ctx, input.Writer, input.Config.Locale(), input.Sys.GetCurrentDirectory());
            }
            else if (options.ListFiles.IsTrue() || options.ListFilesOnly.IsTrue())
            {
                foreach (SourceFile file in input.Program.GetSourceFiles())
                {
                    if (ctx.Err() != null)
                    {
                        return;
                    }
                    input.Writer.Write(file.FileName().AsString() + "\n");
                }
            }
        }
        finally
        {
            input.Testing?.OnListFilesEnd(input.Writer);
        }
    }
}

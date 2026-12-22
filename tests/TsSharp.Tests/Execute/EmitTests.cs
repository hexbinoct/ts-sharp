// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/emit_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Execute.Incremental;
using TsSharp.Execute.Tsc;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using CompilerProgram = TsSharp.Compiling.Program;
using IncrementalProgram = TsSharp.Execute.Incremental.Program;

namespace TsSharp.Tests.Execute;

public sealed class EmitTests
{
    private static RootedFilePath F(string s) => TsPathUtil.RootedFilePathFromNormalized(s);

    private static RootedDirectoryPath D(string s) => TsPathUtil.RootedDirectoryPathFromNormalized(s);

    /// <summary>Go: <c>cancellingProgram</c> (embeds compiler.ProgramLike).</summary>
    private sealed class cancellingProgram(ProgramLike inner, Action cancel, string phase) : ProgramLike
    {
        internal int checks;
        internal int emits;

        public CompilerOptions Options() => inner.Options();

        public SourceFile GetSourceFile(RootedFilePath fileName) => inner.GetSourceFile(fileName);

        public SourceFile[] GetSourceFiles() => inner.GetSourceFiles();

        public Diagnostic[] GetConfigFileParsingDiagnostics() => inner.GetConfigFileParsingDiagnostics();

        public Diagnostic[] GetSyntacticDiagnostics(Context ctx, SourceFile file) => inner.GetSyntacticDiagnostics(ctx, file);

        public Diagnostic[] GetBindDiagnostics(Context ctx, SourceFile file) => inner.GetBindDiagnostics(ctx, file);

        public Diagnostic[] GetProgramDiagnostics() => inner.GetProgramDiagnostics();

        public Diagnostic[] GetGlobalDiagnostics(Context ctx) => null;

        public Diagnostic[] GetSemanticDiagnostics(Context ctx, SourceFile file)
        {
            checks++;
            if (phase == "check")
            {
                cancel();
                assertContextCancelled(ctx);
            }
            return null;
        }

        public Diagnostic[] GetDeclarationDiagnostics(Context ctx, SourceFile file) => inner.GetDeclarationDiagnostics(ctx, file);

        public Diagnostic[] GetSuggestionDiagnostics(Context ctx, SourceFile file) => inner.GetSuggestionDiagnostics(ctx, file);

        public EmitResult Emit(Context ctx, EmitOptions options)
        {
            emits++;
            if (phase == "emit")
            {
                cancel();
                assertContextCancelled(ctx);
                return null;
            }
            return new EmitResult();
        }

        public RootedDirectoryPath CommonSourceDirectory() => inner.CommonSourceDirectory();

        public bool IsSourceFileDefaultLibrary(PathKey path) => inner.IsSourceFileDefaultLibrary(path);

        public CompilerProgram Program() => inner.Program();
    }

    private static void assertContextCancelled(Context ctx)
    {
        if (ctx.Err() == null)
        {
            throw new InvalidOperationException("compilation did not pass the cancellation context");
        }
    }

    [Theory]
    [InlineData("before")]
    [InlineData("check")]
    [InlineData("emit")]
    public void TestEmitStopsOnCancellation(string phase)
    {
        var fs = VfsTestUtil.FromMap(new Dictionary<string, string> { ["/project/a.ts"] = "export const a = 1;" }, CaseSensitivity.CaseSensitive);
        var config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions { NoLib = Tristate.TSTrue, ExtendedDiagnostics = Tristate.TSTrue }, [F("/project/a.ts")], null, D("/project"), CaseSensitivity.CaseSensitive);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = config,
            Host = CompilerUtil.NewCompilerHost(fs, D("/lib"), null, null, null),
        });
        Assert.Null(err);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            if (phase == "before")
            {
                cancel();
            }
            var cancelling = new cancellingProgram(program, cancel, phase);
            var output = new StringWriter();
            bool reported = false;
            var (result, statistics) = TscUtil.EmitAndReportStatistics(ctx, new EmitInput
            {
                Sys = new timingTestSystem(fs, new controlledClock { now = DateTime.UnixEpoch }),
                ProgramLike = cancelling,
                Program = program,
                Config = config,
                ReportDiagnostic = _ => reported = true,
                ReportErrorSummary = _ => reported = true,
                Writer = output,
                CompileTimes = new CompileTimes(),
            });
            Assert.Equal(ExitStatus.Cancelled, result.Status);
            Assert.True(result.EmitResult.EmitSkipped);
            Assert.Null(statistics);
            Assert.False(reported);
            Assert.Equal(0, output.ToString().Length);
            Assert.Equal(phase == "emit" ? 1 : 0, cancelling.emits);
        }
        finally
        {
            cancel();
        }
    }

    /// <summary>Go: <c>cancellingListingWriter</c>: cancels once it has seen cancelAfter writes.</summary>
    private sealed class cancellingListingWriter(Action cancel, int cancelAfter) : StringWriter
    {
        internal int writes;

        public override void Write(string value)
        {
            base.Write(value);
            countWrite();
        }

        public override void Write(char value)
        {
            base.Write(value);
            countWrite();
        }

        private void countWrite()
        {
            writes++;
            if (writes == cancelAfter)
            {
                cancel();
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TestExplainFilesStopsOnCancellation(int cancelAfter)
    {
        var fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/project/a.ts"] = "export const a = 1;",
            ["/project/b.ts"] = "export const b = 2;",
        }, CaseSensitivity.CaseSensitive);
        var config = TsOptionsUtil.NewParsedCommandLine(new CompilerOptions
        {
            NoLib = Tristate.TSTrue,
            ListFilesOnly = Tristate.TSTrue,
            ExplainFiles = Tristate.TSTrue,
        }, [F("/project/a.ts"), F("/project/b.ts")], null, D("/project"), CaseSensitivity.CaseSensitive);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = config,
            Host = CompilerUtil.NewCompilerHost(fs, D("/lib"), null, null, null),
        });
        Assert.Null(err);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var output = new cancellingListingWriter(cancel, cancelAfter);
            bool reported = false;

            var (result, statistics) = TscUtil.EmitAndReportStatistics(ctx, new EmitInput
            {
                Sys = new timingTestSystem(fs, new controlledClock { now = DateTime.UnixEpoch }),
                ProgramLike = program,
                Program = program,
                Config = config,
                ReportDiagnostic = _ => reported = true,
                ReportErrorSummary = _ => reported = true,
                Writer = output,
                CompileTimes = new CompileTimes(),
            });

            Assert.Equal(ExitStatus.Cancelled, result.Status);
            Assert.Null(statistics);
            Assert.False(reported);
            Assert.Equal(cancelAfter, output.writes);
            Assert.StartsWith("a.ts\n", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("b.ts", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            cancel();
        }
    }

    /// <summary>Go: <c>contentMapperLoggingTestSystem</c>.</summary>
    private sealed class contentMapperLoggingTestSystem() : timingTestSystem(null, null)
    {
        internal bool enabled;
        internal readonly StringWriter stderr = new();

        public override (string value, bool ok) GetEnvironmentVariable(string name)
        {
            if (name == "TS_CONTENT_MAPPER_DEBUG" && enabled)
            {
                return ("1", true);
            }
            return ("", false);
        }

        public override TextWriter ErrorWriter() => stderr;
    }

    [Fact]
    public void TestContentMapperLoggerEnvironmentVariable()
    {
        var sys = new contentMapperLoggingTestSystem();
        Assert.Null(TscUtil.newContentMapperLogger(sys));
        sys.enabled = true;
        var logger = TscUtil.newContentMapperLogger(sys);
        Assert.NotNull(logger);
        var threads = new List<Thread>();
        for (int i = 0; i < 10; i++)
        {
            var thread = new Thread(() => logger("mapper log"));
            thread.Start();
            threads.Add(thread);
        }
        foreach (var thread in threads)
        {
            thread.Join();
        }
        Assert.Equal(string.Concat(Enumerable.Repeat("mapper log\n", 10)), sys.stderr.ToString());
    }

    /// <summary>Go: <c>controlledClock</c>.</summary>
    private sealed class controlledClock : IClock
    {
        private readonly object mu = new();
        internal DateTime now;
        private bool nestedEmitInProgress;
        private int nestedEmitCalls;

        public DateTime Now()
        {
            lock (mu)
            {
                return now;
            }
        }

        internal DateTime NestedEmitNow()
        {
            lock (mu)
            {
                nestedEmitCalls++;
                if (nestedEmitInProgress)
                {
                    now = now.AddSeconds(1);
                }
                nestedEmitInProgress = !nestedEmitInProgress;
                return now;
            }
        }

        internal int NestedEmitCalls()
        {
            lock (mu)
            {
                return nestedEmitCalls;
            }
        }

        public TimeSpan SinceStart() => TimeSpan.Zero;
    }

    /// <summary>Go: <c>fileClock</c>.</summary>
    private sealed class fileClock : IClock
    {
        private readonly object mu = new();
        private DateTime now = DateTime.MinValue;

        public DateTime Now()
        {
            lock (mu)
            {
                now = now.AddSeconds(1);
                return now;
            }
        }

        public TimeSpan SinceStart() => TimeSpan.Zero;
    }

    /// <summary>Go: <c>timingTestSystem</c>.</summary>
    private class timingTestSystem(IFS fs, controlledClock clock) : ISystem
    {
        internal readonly IFS fs = fs;
        internal readonly controlledClock clock = clock;

        public TextWriter Writer() => TextWriter.Null;

        public virtual TextWriter ErrorWriter() => TextWriter.Null;

        public IFS FS() => fs;

        public RootedDirectoryPath DefaultLibraryPath() => D("/lib");

        public RootedDirectoryPath GetCurrentDirectory() => D("/project");

        public bool WriteOutputIsTTY() => false;

        public int GetWidthOfTerminal() => 0;

        public virtual (string value, bool ok) GetEnvironmentVariable(string name) => ("", false);

        public DateTime Now() => clock.Now();

        public TimeSpan SinceStart() => clock.SinceStart();

        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) =>
            (null, GoErrors.New("spawn not implemented in timingTestSystem"));
    }

    [Fact]
    public void TestIncrementalDeclarationEmitTimeIsExcludedFromCheckTime()
    {
        var files = new Dictionary<string, string>
        {
            ["/lib/lib.d.ts"] = """

interface Array<T> {}
interface Boolean {}
interface CallableFunction {}
interface Function {}
interface IArguments {}
interface NewableFunction {}
interface Number {}
interface Object {}
interface RegExp {}
interface String {}

""",
            ["/project/hub.ts"] = """

export interface Box {
    value: string;
}
export const make = (): Box => ({ value: "ok" });

""",
            ["/project/spoke.ts"] = """import { make, type Box } from "./hub"; export const value: Box = make();""",
        };
        var clock = new controlledClock { now = DateTime.UnixEpoch };
        var sys = new timingTestSystem(VfsTestUtil.FromMapWithClock(files, CaseSensitivity.CaseSensitive, new fileClock()), clock);
        var options = new CompilerOptions
        {
            Declaration = Tristate.TSTrue,
            Incremental = Tristate.TSTrue,
            Module = ModuleKind.ESNext,
            NoEmit = Tristate.TSTrue,
            TsBuildInfoFile = F("/project/tsconfig.tsbuildinfo"),
        };
        var currentDirectory = D("/project");
        var config = TsOptionsUtil.NewParsedCommandLine(
            options,
            [.. new[] { "/lib/lib.d.ts", "/project/hub.ts", "/project/spoke.ts" }.Select(fileName => TsPathUtil.ToRootedFilePath(fileName, currentDirectory))],
            null,
            currentDirectory,
            CaseSensitivity.CaseSensitive);

        (IncrementalProgram program, CompileTimes times) compile(IncrementalProgram oldProgram)
        {
            var host = CompilerUtil.NewCachedFSCompilerHost(sys.FS(), sys.DefaultLibraryPath(), null, null, null);
            var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions { Config = config, Host = host });
            Assert.Null(err);
            Assert.NotNull(program.GetSourceFile(F("/lib/lib.d.ts")));
            var incrementalProgram = IncrementalUtil.NewProgram(program, oldProgram, IncrementalUtil.CreateHost(host), clock.NestedEmitNow, false);
            var times = new CompileTimes();
            TscUtil.EmitFilesAndReportErrors(Context.Background, new EmitInput
            {
                Sys = sys,
                ProgramLike = incrementalProgram,
                Program = program,
                Config = config,
                ReportDiagnostic = TscUtil.QuietDiagnosticReporter,
                ReportErrorSummary = TscUtil.QuietDiagnosticsReporter,
                Writer = TextWriter.Null,
                WriteFile = (fileName, text, data) => sys.fs.WriteFile(fileName, text),
                CompileTimes = times,
            });
            return (incrementalProgram, times);
        }
        var (oldProgram, _) = compile(null);
        Assert.Null(sys.fs.WriteFile(F("/project/hub.ts"), files["/project/hub.ts"] + "\n// comment only change\n"));
        var (_, compileTimes) = compile(oldProgram);

        Assert.Equal(TimeSpan.Zero, compileTimes.checkTime);
        Assert.Equal(TimeSpan.FromSeconds(2), compileTimes.emitTime);
        Assert.Equal(4, clock.NestedEmitCalls());
    }
}

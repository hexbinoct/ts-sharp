// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Execute.Tsc;
using TsSharp.Formatting;
using TsSharp.Json;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Parsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using IncrementalProgram = TsSharp.Execute.Incremental.Program;
using IncrementalUtil = TsSharp.Execute.Incremental.IncrementalUtil;

namespace TsSharp.Execute;

public static partial class ExecuteUtil
{
    internal static Tracing startTracingIfNeeded(ISystem sys, ParsedCommandLine config, ICommandLineTesting testing)
    {
        var traceDir = config.CompilerOptions().GenerateTrace;
        if (traceDir.IsEmpty)
        {
            return null;
        }
        string configFilePath = "";
        if (config.ConfigFile != null && config.ConfigFile.SourceFile != null)
        {
            configFilePath = config.ConfigFile.SourceFile.FileName().AsString();
        }
        var (tr, err) = Tracing.StartTracing(sys.FS(), traceDir, configFilePath, testing != null);
        if (err != null)
        {
            sys.Writer().Write("Warning: Failed to start tracing: " + GoErrors.Error(err) + "\n");
        }
        return tr;
    }

    internal static void stopTracing(ISystem sys, Tracing tr)
    {
        if (tr == null)
        {
            return;
        }
        var err = tr.StopTracing();
        if (err != null)
        {
            sys.Writer().Write("Warning: Failed to stop tracing: " + GoErrors.Error(err) + "\n");
        }
    }

    public static CommandLineResult CommandLine(Context ctx, ISystem sys, string[] commandLineArgs, ICommandLineTesting testing)
    {
        if (ctx.Err() != null)
        {
            return new CommandLineResult { Status = ExitStatus.Cancelled };
        }
        if (commandLineArgs != null && commandLineArgs.Length > 0)
        {
            switch (commandLineArgs[0].ToLowerInvariant())
            {
                case "-b":
                case "--b":
                case "-build":
                case "--build":
                    return tscBuildCompilation(ctx, sys, TsOptionsUtil.ParseBuildCommandLine(commandLineArgs, sys.FS(), sys.GetCurrentDirectory()), testing);
                    // case "-f":
                    // 	return fmtMain(sys, commandLineArgs[1], commandLineArgs[1])
            }
        }

        return tscCompilation(ctx, sys, TsOptionsUtil.ParseCommandLine(commandLineArgs, sys.FS(), sys.GetCurrentDirectory()), testing);
    }

    internal static ExitStatus fmtMain(ISystem sys, string input, string output)
    {
        var ctx = FormatUtil.WithFormatCodeSettings(Context.Background, LsUtilities.GetDefaultFormatCodeSettings(), "\n");
        var fileName = TsPathUtil.ToRootedFilePath(input, sys.GetCurrentDirectory());
        var outputFileName = TsPathUtil.ToRootedFilePath(output, sys.GetCurrentDirectory());
        var (text, ok) = sys.FS().ReadFile(fileName);
        if (!ok)
        {
            sys.Writer().Write("File not found: " + fileName.AsString() + "\n");
            return ExitStatus.NotImplemented;
        }
        var sourceFile = ParserUtil.ParseSourceFile(
            new SourceFileParseOptions { FileName = fileName, PathKey = CaseSensitivity.CaseSensitive.PathKey(fileName.AsPath()) },
            text,
            CoreUtil.GetScriptKindFromFileName(fileName));
        var edits = FormatUtil.FormatDocument(ctx, sourceFile);
        var newText = CoreUtil.ApplyBulkEdits(text, CollectionsMarshal.AsSpan(edits));

        var err = sys.FS().WriteFile(outputFileName, newText);
        if (err != null)
        {
            sys.Writer().Write(GoErrors.Error(err) + "\n");
            return ExitStatus.NotImplemented;
        }
        return ExitStatus.Success;
    }

    internal static CommandLineResult tscBuildCompilation(Context ctx, ISystem sys, ParsedBuildCommandLine buildCommand, ICommandLineTesting testing)
    {
        var locale = buildCommand.Locale();
        var reportDiagnostic = TscUtil.CreateDiagnosticReporter(sys, sys.Writer(), locale, buildCommand.CompilerOptions);

        if (buildCommand.Errors.Count > 0)
        {
            foreach (var err in buildCommand.Errors)
            {
                reportDiagnostic(err);
            }
            return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
        }

        var pprofDir = buildCommand.CompilerOptions.PprofDir;
        using var profileSession = !pprofDir.IsEmpty ? PprofUtil.BeginProfiling(pprofDir.AsString(), sys.Writer()) : null;

        if (buildCommand.CompilerOptions.Help.IsTrue())
        {
            TscUtil.PrintVersion(sys, locale);
            TscUtil.PrintBuildHelp(sys, locale, TsOptionsUtil.BuildOpts);
            return new CommandLineResult { Status = ExitStatus.Success };
        }

        var orchestrator = TsSharp.Execute.Build.BuildUtil.NewOrchestrator(new TsSharp.Execute.Build.Options
        {
            Sys = sys,
            Command = buildCommand,
            Testing = testing,
        });
        return orchestrator.Start(ctx);
    }

    internal static CommandLineResult tscCompilation(Context ctx, ISystem sys, ParsedCommandLine commandLine, ICommandLineTesting testing)
    {
        RootedFilePath configFileName = default;
        var locale = commandLine.Locale();
        var reportDiagnostic = TscUtil.CreateDiagnosticReporter(sys, sys.Writer(), locale, commandLine.CompilerOptions());

        if (commandLine.Errors.Count > 0)
        {
            foreach (var e in commandLine.Errors)
            {
                reportDiagnostic(e);
            }
            return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
        }

        var pprofDir = commandLine.CompilerOptions().PprofDir;
        using var profileSession = !pprofDir.IsEmpty ? PprofUtil.BeginProfiling(pprofDir.AsString(), sys.Writer()) : null;

        if (commandLine.CompilerOptions().Init.IsTrue())
        {
            TscUtil.WriteConfigFile(sys, locale, reportDiagnostic, (OrderedMap<string, object>)commandLine.Raw);
            return new CommandLineResult { Status = ExitStatus.Success };
        }

        if (commandLine.CompilerOptions().Version.IsTrue())
        {
            TscUtil.PrintVersion(sys, locale);
            return new CommandLineResult { Status = ExitStatus.Success };
        }

        if (commandLine.CompilerOptions().Help.IsTrue() || commandLine.CompilerOptions().All.IsTrue())
        {
            TscUtil.PrintHelp(sys, locale, commandLine);
            return new CommandLineResult { Status = ExitStatus.Success };
        }

        if (commandLine.CompilerOptions().Watch.IsTrue() && commandLine.CompilerOptions().ListFilesOnly.IsTrue())
        {
            reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.Options_0_and_1_cannot_be_combined, "watch", "listFilesOnly"));
            return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
        }

        if (!commandLine.CompilerOptions().Project.IsEmpty)
        {
            if (commandLine.FileNames().Length != 0)
            {
                reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.Option_project_cannot_be_mixed_with_source_files_on_a_command_line));
                return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
            }

            var fileOrDirectory = commandLine.CompilerOptions().Project;
            var directory = TsPathUtil.RootedDirectoryPathFromPath(fileOrDirectory);
            if (sys.FS().DirectoryExists(directory))
            {
                configFileName = directory.ResolveFile("tsconfig.json");
                if (!sys.FS().FileExists(configFileName))
                {
                    reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_find_a_tsconfig_json_file_at_the_current_directory_Colon_0, configFileName));
                    return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
                }
            }
            else
            {
                configFileName = TsPathUtil.RootedFilePathFromPath(fileOrDirectory);
                if (!sys.FS().FileExists(configFileName))
                {
                    reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.The_specified_path_does_not_exist_Colon_0, fileOrDirectory));
                    return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
                }
            }
        }
        else if (!commandLine.CompilerOptions().IgnoreConfig.IsTrue() || commandLine.FileNames().Length == 0)
        {
            var foundConfigFileName = findConfigFile(sys.GetCurrentDirectory(), sys.FS().FileExists, "tsconfig.json");
            if (!foundConfigFileName.IsEmpty)
            {
                configFileName = foundConfigFileName;
            }
            if (commandLine.FileNames().Length != 0)
            {
                if (!configFileName.IsEmpty)
                {
                    // Error to not specify config file
                    reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.X_tsconfig_json_is_present_but_will_not_be_loaded_if_files_are_specified_on_commandline_Use_ignoreConfig_to_skip_this_error));
                    return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
                }
            }
            else if (configFileName.IsEmpty)
            {
                if (commandLine.CompilerOptions().ShowConfig.IsTrue())
                {
                    reportDiagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_find_a_tsconfig_json_file_at_the_current_directory_Colon_0, sys.GetCurrentDirectory().AsString()));
                }
                else
                {
                    TscUtil.PrintVersion(sys, locale);
                    TscUtil.PrintHelp(sys, locale, commandLine);
                }
                return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
            }
        }

        // !!! convert to options with absolute paths is usually done here, but for ease of implementation, it's done in `tsoptions.ParseCommandLine()`
        var compilerOptionsFromCommandLine = commandLine.CompilerOptions();
        var configForCompilation = commandLine;
        var extendedConfigCache = new TsSharp.Execute.Tsc.ExtendedConfigCache();
        var compileTimes = new CompileTimes();
        OrderedMap<string, object> commandLineRaw = null;
        if (!configFileName.IsEmpty)
        {
            var configStart = sys.Now();
            if (commandLine.Raw is OrderedMap<string, object> raw)
            {
                // Wrap command line options in a "compilerOptions" key to match tsconfig.json structure
                var wrapped = new OrderedMap<string, object>();
                wrapped.Set("compilerOptions", raw);
                commandLineRaw = wrapped;
            }
            var path = sys.FS().CaseSensitivity().PathKey(configFileName.AsPath());
            var (configParseResult, errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFilePath(configFileName, path, compilerOptionsFromCommandLine, commandLineRaw, TsOptionsUtil.NewDefaultParseConfigHost(sys.FS()), extendedConfigCache);
            compileTimes.ConfigTime = sys.Now() - configStart;
            if (errors != null && errors.Count != 0)
            {
                // these are unrecoverable errors--exit to report them as diagnostics
                foreach (var e in errors)
                {
                    reportDiagnostic(e);
                }
                return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsGenerated };
            }
            configForCompilation = configParseResult;
            // Updater to reflect pretty
            reportDiagnostic = TscUtil.CreateDiagnosticReporter(sys, sys.Writer(), locale, commandLine.CompilerOptions());
        }

        var reportErrorSummary = TscUtil.CreateReportErrorSummary(sys, locale, configForCompilation.CompilerOptions());
        if (compilerOptionsFromCommandLine.ShowConfig.IsTrue())
        {
            if (configForCompilation.Errors.Count != 0)
            {
                foreach (var e in configForCompilation.Errors)
                {
                    reportDiagnostic(e);
                }
                return new CommandLineResult { Status = ExitStatus.DiagnosticsPresent_OutputsSkipped };
            }
            showConfig(sys, configForCompilation, configFileName);
            return new CommandLineResult { Status = ExitStatus.Success };
        }
        if (configForCompilation.CompilerOptions().Watch.IsTrue())
        {
            var watcher = createWatcher(
                sys,
                configForCompilation,
                compilerOptionsFromCommandLine,
                commandLineRaw,
                reportDiagnostic,
                reportErrorSummary,
                testing);
            watcher.start(ctx);
            if (ctx.Err() != null)
            {
                return new CommandLineResult { Status = ExitStatus.Cancelled, Watcher = watcher };
            }
            return new CommandLineResult { Status = ExitStatus.Success, Watcher = watcher };
        }
        BatchHeap.Begin();
        if (configForCompilation.CompilerOptions().IsIncremental())
        {
            return performIncrementalCompilation(
                ctx,
                sys,
                configForCompilation,
                reportDiagnostic,
                reportErrorSummary,
                extendedConfigCache,
                compileTimes,
                testing);
        }
        return performCompilation(
            ctx,
            sys,
            configForCompilation,
            reportDiagnostic,
            reportErrorSummary,
            extendedConfigCache,
            compileTimes,
            testing);
    }

    internal static RootedFilePath findConfigFile(RootedDirectoryPath searchPath, Func<RootedFilePath, bool> fileExists, string configName)
    {
        var (result, ok) = searchPath.ForEachAncestorDirectory(ancestor =>
        {
            var fullConfigName = ancestor.ResolveFile(configName);
            if (fileExists(fullConfigName))
            {
                return (fullConfigName, true);
            }
            return (fullConfigName, false);
        });
        if (!ok)
        {
            return default;
        }
        return result;
    }

    internal static Action<Message, object[]> getTraceFromSys(ISystem sys, Locale locale, ICommandLineTesting testing) =>
        TscUtil.GetTraceWithWriterFromSys(sys.Writer(), locale, testing);

    internal static CommandLineResult performIncrementalCompilation(
        Context ctx,
        ISystem sys,
        ParsedCommandLine config,
        DiagnosticReporter reportDiagnostic,
        DiagnosticsReporter reportErrorSummary,
        TsSharp.TsOptions.ExtendedConfigCache extendedConfigCache,
        CompileTimes compileTimes,
        ICommandLineTesting testing)
    {
        var contentMapperHost = TscUtil.NewContentMapperHost(ctx, sys, config.CompilerOptions());
        var contentMapperProject = getContentMapperProject(contentMapperHost, config);
        try
        {
            var host = CompilerUtil.NewCachedFSCompilerHost(
                sys.FS(),
                sys.DefaultLibraryPath(),
                extendedConfigCache,
                getTraceFromSys(sys, config.Locale(), testing),
                contentMapperProject);
            var buildInfoReadStart = sys.Now();
            var oldProgram = IncrementalUtil.ReadBuildInfoProgram(config, IncrementalUtil.NewBuildInfoReader(host), host);
            compileTimes.BuildInfoReadTime = sys.Now() - buildInfoReadStart;

            var tr = startTracingIfNeeded(sys, config, testing);

            var parseStart = sys.Now();
            var gcProject = GcHints.StartProject(); // Never disposed: the process ends with it.
            var (program, err) = CompilerUtil.NewProgram(ctx, new ProgramOptions
            {
                Config = config,
                Host = host,
                Tracing = tr,
            });
            if (err != null)
            {
                stopTracing(sys, tr);
                return new CommandLineResult { Status = ExitStatus.Cancelled };
            }
            program.GcProject = gcProject;
            compileTimes.ParseTime = sys.Now() - parseStart;
            var changesComputeStart = sys.Now();
            var incrementalProgram = IncrementalUtil.NewProgram(program, oldProgram, IncrementalUtil.CreateHost(host), sys.Now, testing != null);
            compileTimes.ChangesComputeTime = sys.Now() - changesComputeStart;
            if (contentMapperHost != null)
            {
                compileTimes.ContentMapperTimes = contentMapperHost.Timings();
            }
            var (result, _) = TscUtil.EmitAndReportStatistics(ctx, new EmitInput
            {
                Sys = sys,
                ProgramLike = incrementalProgram,
                Program = incrementalProgram.GetProgram(),
                Config = config,
                ReportDiagnostic = reportDiagnostic,
                ReportErrorSummary = reportErrorSummary,
                Writer = sys.Writer(),
                CompileTimes = compileTimes,
                Testing = testing,
                Tracing = tr,
            });

            stopTracing(sys, tr);

            testing?.OnProgram(incrementalProgram);
            return new CommandLineResult { Status = result.Status };
        }
        finally
        {
            contentMapperProject?.Close();
        }
    }

    internal static CommandLineResult performCompilation(
        Context ctx,
        ISystem sys,
        ParsedCommandLine config,
        DiagnosticReporter reportDiagnostic,
        DiagnosticsReporter reportErrorSummary,
        TsSharp.TsOptions.ExtendedConfigCache extendedConfigCache,
        CompileTimes compileTimes,
        ICommandLineTesting testing)
    {
        var contentMapperHost = TscUtil.NewContentMapperHost(ctx, sys, config.CompilerOptions());
        var contentMapperProject = getContentMapperProject(contentMapperHost, config);
        try
        {
            var host = CompilerUtil.NewCachedFSCompilerHost(
                sys.FS(),
                sys.DefaultLibraryPath(),
                extendedConfigCache,
                getTraceFromSys(sys, config.Locale(), testing),
                contentMapperProject);

            var tr = startTracingIfNeeded(sys, config, testing);

            var parseStart = sys.Now();
            var gcProject = GcHints.StartProject(); // Never disposed: the process ends with it.
            var (program, err) = CompilerUtil.NewProgram(ctx, new ProgramOptions
            {
                Config = config,
                Host = host,
                Tracing = tr,
            });
            if (err != null)
            {
                stopTracing(sys, tr);
                return new CommandLineResult { Status = ExitStatus.Cancelled };
            }
            program.GcProject = gcProject;
            compileTimes.ParseTime = sys.Now() - parseStart;
            if (contentMapperHost != null)
            {
                compileTimes.ContentMapperTimes = contentMapperHost.Timings();
            }
            var (result, _) = TscUtil.EmitAndReportStatistics(ctx, new EmitInput
            {
                Sys = sys,
                ProgramLike = program,
                Program = program,
                Config = config,
                ReportDiagnostic = reportDiagnostic,
                ReportErrorSummary = reportErrorSummary,
                Writer = sys.Writer(),
                CompileTimes = compileTimes,
                Testing = testing,
                Tracing = tr,
            });

            stopTracing(sys, tr);

            return new CommandLineResult { Status = result.Status };
        }
        finally
        {
            contentMapperProject?.Close();
        }
    }

    internal static Project getContentMapperProject(Host host, ParsedCommandLine config)
    {
        if (host == null || (config.ContentMappers()?.Length ?? 0) == 0)
        {
            return null;
        }
        return host.Project(new ProjectSpec
        {
            ConfigFileName = config.ConfigName(),
            Mappers = config.ContentMappers(),
            CompilerOptions = config.CompilerOptions(),
        });
    }

    internal static void showConfig(ISystem sys, ParsedCommandLine config, RootedFilePath configFileName)
    {
        var tsConfig = TsOptionsUtil.ConvertToTSConfig(config, configFileName);
        _ = JsonUtil.MarshalIndentWrite(sys.Writer(), tsConfig, "", "    ");
    }
}

/// <summary>
/// Go: <c>pprof.ProfileSession</c> (tsc/internal/pprof). DIVERGENCE: .NET has no in-process pprof equivalent, so
/// --pprofDir is accepted and ignored (profile tssharp with dotnet-trace / dotnet-counters instead).
/// </summary>
internal sealed class ProfileSession : IDisposable
{
    public void Dispose()
    {
    }
}

internal static class PprofUtil
{
    internal static ProfileSession BeginProfiling(string profileDir, System.IO.TextWriter logWriter) => new();
}

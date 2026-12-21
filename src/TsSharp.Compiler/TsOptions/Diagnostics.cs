// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/diagnostics.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.DiagnosticMessages;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>DidYouMeanOptionsDiagnostics</c>.</summary>
public sealed class DidYouMeanOptionsDiagnostics
{
    internal AlternateModeDiagnostics? AlternateMode;
    public CommandLineOption[] OptionDeclarations = [];
    public Message UnknownOptionDiagnostic = null!;
    public Message UnknownDidYouMeanDiagnostic = null!;
}

/// <summary>Go: <c>AlternateModeDiagnostics</c>.</summary>
public sealed class AlternateModeDiagnostics
{
    internal Message Diagnostic = null!;
    internal NameMap? OptionsNameMap;
}

/// <summary>Go: <c>ParseCommandLineWorkerDiagnostics</c>.</summary>
public sealed class ParseCommandLineWorkerDiagnostics
{
    internal DidYouMeanOptionsDiagnostics DidYouMean = new();
    public Message OptionTypeMismatchDiagnostic = null!;
}

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>CompilerOptionsDidYouMeanDiagnostics</c>.</summary>
    public static ParseCommandLineWorkerDiagnostics CompilerOptionsDidYouMeanDiagnostics => WorkerDiagnosticsHolder.CompilerOptions;

    internal static ParseCommandLineWorkerDiagnostics BuildOptionsDidYouMeanDiagnostics => WorkerDiagnosticsHolder.BuildOptions;

    private static class WorkerDiagnosticsHolder
    {
        internal static readonly ParseCommandLineWorkerDiagnostics CompilerOptions = GetParseCommandLineWorkerDiagnostics(OptionsDeclarations);

        internal static readonly ParseCommandLineWorkerDiagnostics BuildOptions = new()
        {
            DidYouMean = new DidYouMeanOptionsDiagnostics
            {
                AlternateMode = new AlternateModeDiagnostics
                {
                    Diagnostic = Diagnostics.Compiler_option_0_may_not_be_used_with_build,
                    OptionsNameMap = CompilerNameMap,
                },
                OptionDeclarations = BuildOpts,
                UnknownOptionDiagnostic = Diagnostics.Unknown_build_option_0,
                UnknownDidYouMeanDiagnostic = Diagnostics.Unknown_build_option_0_Did_you_mean_1,
            },
            OptionTypeMismatchDiagnostic = Diagnostics.Build_option_0_requires_a_value_of_type_1,
        };
    }

    /// <summary>
    /// Go: <c>getParseCommandLineWorkerDiagnostics</c>. This will only return the correct diagnostics for `compiler`
    /// mode, and is factored into a function for testing reasons.
    /// </summary>
    internal static ParseCommandLineWorkerDiagnostics GetParseCommandLineWorkerDiagnostics(CommandLineOption[] decls) => new()
    {
        DidYouMean = new DidYouMeanOptionsDiagnostics
        {
            AlternateMode = new AlternateModeDiagnostics
            {
                Diagnostic = Diagnostics.Compiler_option_0_may_only_be_used_with_build,
                OptionsNameMap = BuildNameMap,
            },
            OptionDeclarations = decls,
            UnknownOptionDiagnostic = Diagnostics.Unknown_compiler_option_0,
            UnknownDidYouMeanDiagnostic = Diagnostics.Unknown_compiler_option_0_Did_you_mean_1,
        },
        OptionTypeMismatchDiagnostic = Diagnostics.Compiler_option_0_expects_an_argument,
    };
}

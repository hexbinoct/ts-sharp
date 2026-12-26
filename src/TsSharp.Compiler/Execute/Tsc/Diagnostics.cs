// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/diagnostics.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Globalization;
using System.IO;
using TsSharp.Core;
using TsSharp.DiagnosticWriter;
using TsSharp.Localization;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Execute.Tsc;

/// <summary>Go: <c>tsc.DiagnosticReporter</c>.</summary>
public delegate void DiagnosticReporter(Diagnostic diagnostic);

/// <summary>Go: <c>tsc.DiagnosticsReporter</c>.</summary>
public delegate void DiagnosticsReporter(Diagnostic[] diagnostics);

public static partial class TscUtil
{
    internal static FormattingOptions getFormatOptsOfSys(ISystem sys, Locale locale) => new()
    {
        NewLine = "\n",
        CurrentDirectory = sys.GetCurrentDirectory(),
        CaseSensitivity = sys.FS().CaseSensitivity(),
        Locale = locale,
    };

    public static void QuietDiagnosticReporter(Diagnostic diagnostic)
    {
    }

    public static DiagnosticReporter CreateDiagnosticReporter(ISystem sys, TextWriter w, Locale locale, CompilerOptions options)
    {
        if (options.Quiet.IsTrue())
        {
            return QuietDiagnosticReporter;
        }
        var formatOpts = getFormatOptsOfSys(sys, locale);
        if (shouldBePretty(sys, options))
        {
            return diagnostic =>
            {
                DiagnosticWriterUtil.FormatDiagnosticWithColorAndContext(w, DiagnosticWriterUtil.WrapASTDiagnostic(diagnostic), formatOpts);
                w.Write(formatOpts.NewLine);
            };
        }
        return diagnostic => DiagnosticWriterUtil.WriteFormatDiagnostic(w, DiagnosticWriterUtil.WrapASTDiagnostic(diagnostic), formatOpts);
    }

    internal static bool defaultIsPretty(ISystem sys)
    {
        var (forceColor, ok) = sys.GetEnvironmentVariable("FORCE_COLOR");
        if (ok)
        {
            switch (forceColor)
            {
                case "":
                case "1":
                case "2":
                case "3":
                case "true":
                    return true;
                default:
                    return false;
            }
        }
        var (noColor, _) = sys.GetEnvironmentVariable("NO_COLOR");
        if (!string.IsNullOrEmpty(noColor))
        {
            return false;
        }
        var (term, _) = sys.GetEnvironmentVariable("TERM");
        if (term == "dumb")
        {
            return false;
        }
        return sys.WriteOutputIsTTY();
    }

    internal static bool shouldBePretty(ISystem sys, CompilerOptions options)
    {
        if (options == null || options.Pretty.IsUnknown())
        {
            return defaultIsPretty(sys);
        }
        return options.Pretty.IsTrue();
    }

    internal static Colors createColors(ISystem sys)
    {
        if (!defaultIsPretty(sys))
        {
            return new Colors { showColors = false };
        }

        var (os, _) = sys.GetEnvironmentVariable("OS");
        bool isWindows = (os ?? "").ToLowerInvariant().Contains("windows", StringComparison.Ordinal);
        var (wtSession, _) = sys.GetEnvironmentVariable("WT_SESSION");
        var (termProgram, _) = sys.GetEnvironmentVariable("TERM_PROGRAM");
        var (colorTerm, _) = sys.GetEnvironmentVariable("COLORTERM");
        var (term, _) = sys.GetEnvironmentVariable("TERM");

        return new Colors
        {
            showColors = true,
            isWindows = isWindows,
            isWindowsTerminal = !string.IsNullOrEmpty(wtSession),
            isVSCode = termProgram == "vscode",
            supportsRicherColors = colorTerm == "truecolor" || term == "xterm-256color",
        };
    }

    public static void QuietDiagnosticsReporter(Diagnostic[] diagnostics)
    {
    }

    public static DiagnosticsReporter CreateReportErrorSummary(ISystem sys, Locale locale, CompilerOptions options)
    {
        if (shouldBePretty(sys, options))
        {
            var formatOpts = getFormatOptsOfSys(sys, locale);
            return diagnostics => DiagnosticWriterUtil.WriteErrorSummaryText(sys.Writer(), DiagnosticWriterUtil.FromASTDiagnostics(diagnostics ?? []), formatOpts);
        }
        return QuietDiagnosticsReporter;
    }

    /// <summary>Go: <c>time.Format("03:04:05 PM")</c>.</summary>
    internal static string formatStatusTime(DateTime now) => (now.Kind == DateTimeKind.Utc ? now.ToLocalTime() : now).ToString("hh:mm:ss tt", CultureInfo.InvariantCulture);

    public static DiagnosticReporter CreateBuilderStatusReporter(ISystem sys, TextWriter w, Locale locale, CompilerOptions options, ICommandLineTesting testing)
    {
        if (options.Quiet.IsTrue())
        {
            return QuietDiagnosticReporter;
        }

        var formatOpts = getFormatOptsOfSys(sys, locale);
        Action<TextWriter, string, IDiagnostic, FormattingOptions> writeStatus = shouldBePretty(sys, options)
            ? DiagnosticWriterUtil.FormatDiagnosticsStatusWithColorAndTime
            : DiagnosticWriterUtil.FormatDiagnosticsStatusAndTime;
        return diagnostic =>
        {
            var writerDiagnostic = DiagnosticWriterUtil.WrapASTDiagnostic(diagnostic);
            testing?.OnBuildStatusReportStart(w);
            try
            {
                writeStatus(w, formatStatusTime(sys.Now()), writerDiagnostic, formatOpts);
                w.Write(formatOpts.NewLine);
                w.Write(formatOpts.NewLine);
            }
            finally
            {
                testing?.OnBuildStatusReportEnd(w);
            }
        };
    }

    public static DiagnosticReporter CreateWatchStatusReporter(ISystem sys, Locale locale, CompilerOptions options, ICommandLineTesting testing)
    {
        var formatOpts = getFormatOptsOfSys(sys, locale);
        Action<TextWriter, string, IDiagnostic, FormattingOptions> writeStatus = shouldBePretty(sys, options)
            ? DiagnosticWriterUtil.FormatDiagnosticsStatusWithColorAndTime
            : DiagnosticWriterUtil.FormatDiagnosticsStatusAndTime;
        return diagnostic =>
        {
            var writerDiagnostic = DiagnosticWriterUtil.WrapASTDiagnostic(diagnostic);
            var writer = sys.Writer();
            testing?.OnWatchStatusReportStart();
            try
            {
                DiagnosticWriterUtil.TryClearScreen(writer, writerDiagnostic, options);
                writeStatus(writer, formatStatusTime(sys.Now()), writerDiagnostic, formatOpts);
                writer.Write(formatOpts.NewLine);
                writer.Write(formatOpts.NewLine);
            }
            finally
            {
                testing?.OnWatchStatusReportEnd();
            }
        };
    }
}

/// <summary>Go: <c>tsc.colors</c>.</summary>
internal sealed class Colors
{
    internal bool showColors;

    internal bool isWindows;
    internal bool isWindowsTerminal;
    internal bool isVSCode;
    internal bool supportsRicherColors;

    internal string bold(string str)
    {
        if (!showColors)
        {
            return str;
        }
        return "\u001b[1m" + str + "\u001b[22m";
    }

    internal string blue(string str)
    {
        if (!showColors)
        {
            return str;
        }

        // Effectively Powershell and Command prompt users use cyan instead
        // of blue because the default theme doesn't show blue with enough contrast.
        if (isWindows && !isWindowsTerminal && !isVSCode)
        {
            return brightWhite(str);
        }
        return "\u001b[94m" + str + "\u001b[39m";
    }

    internal string blueBackground(string str)
    {
        if (!showColors)
        {
            return str;
        }
        if (supportsRicherColors)
        {
            return "\u001B[48;5;68m" + str + "\u001B[39;49m";
        }
        return "\u001b[44m" + str + "\u001B[39;49m";
    }

    internal string brightWhite(string str)
    {
        if (!showColors)
        {
            return str;
        }
        return "\u001b[97m" + str + "\u001b[39m";
    }
}

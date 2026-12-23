// Ported from TypeScript v7.1.2: tsc/internal/project/logging/logger.go, logcollector.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace TsSharp.Projects.Logging;

/// <summary>
/// Go: <c>logging.Logger</c>. Go has a variant with a format string of each method; C# callers interpolate. Go's callers
/// may use a nil logger: here they write <c>logger?.Log($"...")</c>, which also does not build the text without a logger.
/// </summary>
public interface Logger
{
    /// <summary>Logs an error message.</summary>
    void Error(string msg);

    /// <summary>Logs a warning message.</summary>
    void Warn(string msg);

    /// <summary>Logs an info message.</summary>
    void Info(string msg);

    /// <summary>Prints a line to the output writer with a header.</summary>
    void Log(string msg);

    /// <summary>Returns the logger instance if verbose logging is enabled, and otherwise returns null.</summary>
    Logger? Verbose();

    /// <summary>Returns true if verbose logging is enabled, and false otherwise.</summary>
    bool IsVerbose();

    /// <summary>Sets the verbose logging flag.</summary>
    void SetVerbose(bool verbose);
}

/// <summary>A logger that keeps its lines.</summary>
public interface LogCollector : Logger
{
    string String();
}

internal class WriterLogger(TextWriter writer, Func<string> prefix) : Logger
{
    private readonly Lock mu = new();
    private bool verbose;

    public void Log(string msg)
    {
        lock (mu)
        {
            writer.Write($"{prefix()} {msg}\n");
        }
    }

    public Logger? Verbose() => IsVerbose() ? this : null;

    public bool IsVerbose()
    {
        lock (mu)
        {
            return verbose;
        }
    }

    public void SetVerbose(bool verbose)
    {
        lock (mu)
        {
            this.verbose = verbose;
        }
    }

    public void Error(string msg) => Log(msg);

    public void Warn(string msg) => Log(msg);

    public void Info(string msg) => Log(msg);
}

/// <summary>Go: a nil <c>*logger</c>.</summary>
internal sealed class NopLogger : Logger
{
    public static readonly NopLogger Instance = new();

    public void Error(string msg)
    {
    }

    public void Warn(string msg)
    {
    }

    public void Info(string msg)
    {
    }

    public void Log(string msg)
    {
    }

    public Logger? Verbose() => null;

    public bool IsVerbose() => false;

    public void SetVerbose(bool verbose)
    {
    }
}

internal sealed class StringLogCollector(StringWriter writer, Func<string> prefix) : WriterLogger(writer, prefix), LogCollector
{
    public string String() => writer.ToString();
}

public static class LoggingUtil
{
    /// <summary>Each line is one call of <see cref="TextWriter.Write(string)"/>.</summary>
    public static Logger NewLogger(TextWriter output) => new WriterLogger(output, static () => formatTime(DateTime.Now));

    /// <summary>NewNopLogger returns a no-op Logger that discards all log messages.</summary>
    public static Logger NewNopLogger() => NopLogger.Instance;

    /// <summary>A logger whose lines all have the same time.</summary>
    public static LogCollector NewTestLogger() =>
        new StringLogCollector(new StringWriter(CultureInfo.InvariantCulture), static () => formatTime(DateTimeOffset.FromUnixTimeSeconds(1349085672).LocalDateTime));

    internal static string formatTime(DateTime t) => t.ToString("'['HH':'mm':'ss'.'fff']'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Go: <c>time.Duration.String</c>, what <c>%v</c> prints: "1m3.5s", "12.3ms", "500ns". A TimeSpan counts in units of
    /// 100 ns, like the clock that it comes from.
    /// </summary>
    public static string FormatDuration(TimeSpan d)
    {
        // The digits are written from the end, as in Go.
        Span<char> buf = stackalloc char[32];
        int w = buf.Length;
        ulong u = (ulong)(d.Ticks < 0 ? -(Int128)d.Ticks : d.Ticks) * 100;
        if (u < 1_000_000_000)
        {
            // Special case: if duration is smaller than a second, use smaller units, like 1.2ms
            if (u == 0)
            {
                return "0s";
            }
            buf[--w] = 's';
            int prec;
            if (u < 1_000)
            {
                prec = 0;
                buf[--w] = 'n';
            }
            else if (u < 1_000_000)
            {
                prec = 3;
                buf[--w] = '\u00B5'; // U+00B5 'µ' micro sign
            }
            else
            {
                prec = 6;
                buf[--w] = 'm';
            }
            (w, u) = fmtFrac(buf[..w], u, prec);
            w = fmtInt(buf[..w], u);
        }
        else
        {
            buf[--w] = 's';
            (w, u) = fmtFrac(buf[..w], u, 9);
            // u is now integer seconds
            w = fmtInt(buf[..w], u % 60);
            u /= 60;
            // u is now integer minutes
            if (u > 0)
            {
                buf[--w] = 'm';
                w = fmtInt(buf[..w], u % 60);
                u /= 60;
                // u is now integer hours. Stop at hours because days can be different lengths.
                if (u > 0)
                {
                    buf[--w] = 'h';
                    w = fmtInt(buf[..w], u);
                }
            }
        }
        if (d.Ticks < 0)
        {
            buf[--w] = '-';
        }
        return buf[w..].ToString();
    }

    /// <summary>Formats the fraction of v/10**prec into the tail of buf, omitting trailing zeros.</summary>
    private static (int w, ulong v) fmtFrac(Span<char> buf, ulong v, int prec)
    {
        int w = buf.Length;
        bool print = false;
        for (int i = 0; i < prec; i++)
        {
            ulong digit = v % 10;
            print = print || digit != 0;
            if (print)
            {
                buf[--w] = (char)('0' + digit);
            }
            v /= 10;
        }
        if (print)
        {
            buf[--w] = '.';
        }
        return (w, v);
    }

    private static int fmtInt(Span<char> buf, ulong v)
    {
        int w = buf.Length;
        do
        {
            buf[--w] = (char)('0' + v % 10);
            v /= 10;
        }
        while (v > 0);
        return w;
    }
}

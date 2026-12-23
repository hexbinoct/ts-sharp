// Ported from TypeScript v7.1.2: tsc/internal/lsp/stack_sanitizer.go (for the stack traces of .NET)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;
using System.Text.RegularExpressions;

namespace TsSharp.Lsp;

/// <summary>Takes everything out of a stack trace that may be about the user, so that it can be sent as telemetry.</summary>
/// <remarks>
/// DIVERGENCE: the format is that of <see cref="Exception.StackTrace"/>, a line per frame: "   at TsSharp.A.B(Type p) + 0x1c"
/// (NativeAOT) or "   at TsSharp.A.B(Type p) in /path/File.cs:line 5". What is left is "   at TsSharp.A.B()".
/// </remarks>
internal static partial class StackSanitizer
{
    // VS Code's telemetry pipeline redacts any string matching
    // /(key|token|sig|secret|signature|password|passwd|pwd|android:value)[^a-zA-Z0-9]/i
    // as `<REDACTED: Generic Secret>`, which trips on innocuous frames like
    // `getSignatureHelp(`. Insert `X_X` after each trigger keyword that we know
    // can appear in our sanitized output, when followed by punctuation we
    // actually emit; reverse by removing the marker (replace
    // `X_X` with the empty string) on the dashboard.
    [GeneratedRegex("(key|token|signature|sig|pwd)([^a-zA-Z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericSecretKeyword { get; }

    internal static string Sanitize(string? stack)
    {
        if (string.IsNullOrEmpty(stack)) return "";
        var result = new StringBuilder();
        foreach (ReadOnlySpan<char> rawLine in stack.AsSpan().EnumerateLines())
        {
            ReadOnlySpan<char> line = rawLine.Trim();
            if (line.IsEmpty) continue;
            if (result.Length > 0) result.Append('\n');
            result.Append("   ");
            if (line.StartsWith("at TsSharp.", StringComparison.Ordinal) && line.IndexOf('(') is > 0 and var end) result.Append(line[..end]).Append("()");
            else result.Append("(REDACTED FRAME)");
        }
        return GenericSecretKeyword.Replace(result.ToString(), "$1X_X$2");
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/testutil/tsbaseline/contentmapper_baseline.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Ast;
using TsSharp.Baselines.Baselines;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticWriter;
using TsSharp.TsPath;
using static TsSharp.Baselines.TsBaseline.TsBaselineUtil;

namespace TsSharp.Baselines.TsBaseline;

public static partial class ContentMapperBaseline
{
    private static readonly Regex s_ansiEscape = new("\x1b\\[[0-9;]*m", RegexOptions.CultureInvariant);

    private static readonly FormattingOptions s_contentMapperFormatOpts = new() { NewLine = "\n" };

    /// <summary>
    /// DoContentMapperBaseline produces a baseline for content-mapped files that shows the original source, the
    /// transformed source the compiler actually checks, and the file's diagnostics. Diagnostics are rendered with the
    /// standard diagnostic writer, which maps each one to the text it belongs to: mapper-produced diagnostics render
    /// against the original source, compiler diagnostics on mappable code render against the original source, and
    /// compiler diagnostics on synthesized code render against the transformed source. If the program has no
    /// content-mapped files, no baseline is written (null).
    /// </summary>
    public static string DoContentMapperBaseline(ProgramLike program, Diagnostic[] diagnostics)
    {
        string content = getContentMapperBaseline(program, diagnostics);
        return content == "" ? null : content;
    }

    private static string getContentMapperBaseline(ProgramLike program, Diagnostic[] diagnostics)
    {
        TsSharp.Compiling.Program prog = program.Program();
        var mapped = new Dictionary<RootedFilePath, Mapper>();
        var files = new List<SourceFile>();
        foreach (SourceFile file in program.GetSourceFiles())
        {
            Mapper mapper = prog.GetContentMapper(file);
            if (mapper != null)
            {
                mapped[file.FileName()] = mapper;
                files.Add(file);
            }
        }
        if (files.Count == 0)
        {
            return "";
        }

        var b = new StringBuilder();
        foreach (SourceFile file in files)
        {
            Mapper mapper = mapped[file.FileName()];
            // Go: %v of a []string is "[a b]".
            b.Append("//// [").Append(RemoveTestPathPrefixes(file.FileName().AsString(), false)).Append("] (ScriptKind: ")
                .Append(file.ScriptKind.String()).Append(", ContentMapper: [").Append(string.Join(" ", mapper.Definition.Extensions ?? [])).Append("])\n");
            b.Append("--- Original ---\n");
            b.Append(ensureTrailingNewline(file.OriginalText()));
            b.Append("--- Transformed ---\n");
            b.Append(ensureTrailingNewline(file.Text()));
            b.Append('\n');
        }

        var fileDiagnostics = new List<Diagnostic>();
        foreach (Diagnostic d in diagnostics ?? [])
        {
            if (d.File() != null && mapped.ContainsKey(d.File().FileName()))
            {
                fileDiagnostics.Add(d);
            }
        }

        b.Append("=== Diagnostics ===\n\n");
        if (fileDiagnostics.Count == 0)
        {
            b.Append(BaselineText.NoContent + "\n");
            return b.ToString();
        }
        var rendered = new StringWriter();
        DiagnosticWriterUtil.FormatDiagnosticsWithColorAndContext(
            rendered,
            DiagnosticWriterUtil.ToDiagnostics<ASTDiagnostic>(DiagnosticWriterUtil.WrapASTDiagnostics(fileDiagnostics.ToArray())),
            s_contentMapperFormatOpts);
        b.Append(RemoveTestPathPrefixes(s_ansiEscape.Replace(rendered.ToString(), ""), false));
        return b.ToString();
    }

    private static string ensureTrailingNewline(string s)
    {
        if (string.IsNullOrEmpty(s) || s.EndsWith('\n'))
        {
            return s ?? "";
        }
        return s + "\n";
    }
}

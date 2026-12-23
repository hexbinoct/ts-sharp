// Ported from TypeScript v7.1.2: tsc/internal/format/api_test.go (BenchmarkFormat) + a benchmark of the request an editor
// sends most often. Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Parsing;
using TsSharp.TsPath;

namespace TsSharp.Benchmarks;

[MemoryDiagnoser]
public class FormatBenchmarks
{
    private readonly Context ctx = FormatUtil.WithFormatCodeSettings(Context.Background, new FormatCodeSettings
    {
        TabSize = 4,
        IndentSize = 4,
        BaseIndentSize = 4,
        NewLineCharacter = "\n",
        ConvertTabsToSpaces = Tristate.TSTrue,
        IndentStyle = IndentStyle.Smart,
        TrimTrailingWhitespace = Tristate.TSTrue,
        InsertSpaceBeforeTypeAnnotation = Tristate.TSTrue,
    }, "\n");

    private string text = "";
    private SourceFile sourceFile = null!;
    private int position;

    [GlobalSetup]
    public void Setup()
    {
        var root = ParseBenchmarks.FindReferenceRoot() ?? throw new InvalidOperationException(
            "reference checkout not found: set TSSHARP_REFERENCE to external/TypeScript");
        text = File.ReadAllText(Path.Combine(root, "tsc", "testdata", "fixtures", "compiler", "checker.ts"));
        var fileName = TsPathUtil.RootedFilePathFromNormalized("/checker.ts");
        sourceFile = ParserUtil.ParseSourceFile(new SourceFileParseOptions
        {
            FileName = fileName,
            PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseSensitive, (RootedPath)fileName),
        }, text, ScriptKind.TS);
        position = text.IndexOf('\n', text.Length / 2) + 1;
    }

    /// <summary>Go: "format checker.ts".</summary>
    [Benchmark]
    public string FormatDocument() => CoreUtil.ApplyBulkEdits(text, CollectionsMarshal.AsSpan(FormatUtil.FormatDocument(ctx, sourceFile)));

    /// <summary>Go: "format checker.ts (no edit application)".</summary>
    [Benchmark]
    public List<TextChange> FormatDocumentEdits() => FormatUtil.FormatDocument(ctx, sourceFile);

    [Benchmark]
    public List<TextChange> FormatOnEnter() => FormatUtil.FormatOnEnter(ctx, sourceFile, position);
}

// Ported from TypeScript v7.1.2: tsc/internal/parser/parser_test.go (BenchmarkParse; fixtures from
// tsc/internal/testutil/fixtures BenchFixtures) + a scan-only benchmark over the same fixtures.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using BenchmarkDotNet.Attributes;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Parsing;
using TsSharp.Scanning;
using TsSharp.TsPath;

namespace TsSharp.Benchmarks;

[MemoryDiagnoser]
public class ParseBenchmarks
{
    // Go: fixtures.BenchFixtures (name, path under tsc/testdata).
    public static readonly string[] Fixtures =
    [
        "compiler/checker.ts",
        "lib/dom.generated.d.ts",
        "typescript/Herebyfile.mjs",
        "testcases/compiler/jsxComplexSignatureHasApplicabilityError.tsx",
    ];

    [ParamsSource(nameof(FixtureNames))]
    public string Fixture { get; set; } = "";

    public static string[] FixtureNames => Fixtures;

    private string text = "";
    private SourceFileParseOptions opts;
    private ScriptKind scriptKind;
    private LanguageVariant languageVariant;
    private readonly Scanner scanner = Scanner.NewScanner();

    [GlobalSetup]
    public void Setup()
    {
        var root = FindReferenceRoot() ?? throw new InvalidOperationException(
            "reference checkout not found: set TSSHARP_REFERENCE to external/TypeScript");
        var path = Path.Combine(root, "tsc", "testdata", "fixtures", Fixture);
        text = File.ReadAllText(path);
        // Go: fileName := tspath.ToRootedFilePath(f.Path(), "/"); PathKey from the OS case sensitivity.
        var fileName = TsPathUtil.RootedFilePathFromNormalized("/" + Fixture);
        opts = new SourceFileParseOptions
        {
            FileName = fileName,
            PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseSensitive, (RootedPath)fileName),
        };
        scriptKind = CoreUtil.GetScriptKindFromFileName(fileName);
        // Go: parser.getLanguageVariant.
        languageVariant = scriptKind is ScriptKind.TSX or ScriptKind.JSX or ScriptKind.JS or ScriptKind.JSON ? LanguageVariant.JSX : LanguageVariant.Standard;
    }

    /// <summary>Go: BenchmarkParse.</summary>
    [Benchmark]
    public SourceFile Parse() => ParserUtil.ParseSourceFile(opts, text, scriptKind);

    /// <summary>C#-only: the raw token stream (the oracle's tokens mode) over the same text.</summary>
    [Benchmark]
    public int Scan()
    {
        scanner.SetText(text);
        scanner.SetLanguageVariant(languageVariant);
        var count = 0;
        while (scanner.Scan() != Kind.EndOfFile)
        {
            count++;
        }
        return count;
    }

    internal static string? FindReferenceRoot()
    {
        var env = Environment.GetEnvironmentVariable("TSSHARP_REFERENCE");
        if (!string.IsNullOrEmpty(env) && Directory.Exists(env))
        {
            return env;
        }
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (string? dir = start; dir is not null; dir = Path.GetDirectoryName(dir))
            {
                var candidate = Path.Combine(dir, "external", "TypeScript");
                if (Directory.Exists(Path.Combine(candidate, "tsc", "testdata", "fixtures")))
                {
                    return candidate;
                }
            }
        }
        return null;
    }
}

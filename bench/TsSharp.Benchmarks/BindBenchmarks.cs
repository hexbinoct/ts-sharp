// Ported from TypeScript v7.1.2: tsc/internal/binder/binder_test.go (BenchmarkBind; fixtures from
// tsc/internal/testutil/fixtures BenchFixtures, shared with ParseBenchmarks).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using BenchmarkDotNet.Attributes;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Parsing;
using TsSharp.TsPath;

namespace TsSharp.Benchmarks;

[MemoryDiagnoser]
public class BindBenchmarks
{
    // Each invocation binds a fresh parse; Go parses b.N files before the timer starts. BenchmarkDotNet's equivalent is
    // a fixed invocation count per iteration with the files parsed in IterationSetup (outside the measurement).
    private const int FilesPerIteration = 16;

    [ParamsSource(nameof(FixtureNames))]
    public string Fixture { get; set; } = "";

    public static string[] FixtureNames => ParseBenchmarks.Fixtures;

    private string text = "";
    private SourceFileParseOptions opts;
    private ScriptKind scriptKind;
    private readonly SourceFile[] sourceFiles = new SourceFile[FilesPerIteration];
    private int next;

    [GlobalSetup]
    public void Setup()
    {
        var root = ParseBenchmarks.FindReferenceRoot() ?? throw new InvalidOperationException(
            "reference checkout not found: set TSSHARP_REFERENCE to external/TypeScript");
        text = File.ReadAllText(Path.Combine(root, "tsc", "testdata", "fixtures", Fixture));
        var fileName = TsPathUtil.RootedFilePathFromNormalized("/" + Fixture);
        opts = new SourceFileParseOptions
        {
            FileName = fileName,
            PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseSensitive, (RootedPath)fileName),
        };
        scriptKind = CoreUtil.GetScriptKindFromFileName(fileName);
    }

    [IterationSetup]
    public void ParseFiles()
    {
        for (var i = 0; i < FilesPerIteration; i++)
        {
            sourceFiles[i] = ParserUtil.ParseSourceFile(opts, text, scriptKind);
        }
        next = 0;
        // The parses do a lot of work; ensure GC is finished before the measurement starts (Go calls runtime.GC twice).
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>Go: BenchmarkBind.</summary>
    [Benchmark]
    [InvocationCount(FilesPerIteration)]
    public void Bind() => BinderUtil.BindSourceFile(sourceFiles[next++]);
}

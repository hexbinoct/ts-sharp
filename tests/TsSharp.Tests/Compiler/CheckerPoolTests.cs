// Ported from TypeScript v7.1.2: tsc/internal/compiler/checkerpool_test.go and emit_test.go
//   (TestEmitStopsWritingOnCancellation).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Tests.Compiling;

public sealed class CheckerPoolTests
{
    private static RootedFilePath F(string s) => TsPathUtil.RootedFilePathFromNormalized(s);

    private static RootedDirectoryPath D(string s) => TsPathUtil.RootedDirectoryPathFromNormalized(s);

    private static Program NewProgram(Dictionary<string, object> files, CompilerOptions options, Tristate singleThreaded, params string[] roots)
    {
        var fs = VfsTestUtil.FromMap(files, TsPathUtil.CaseSensitive);
        var config = TsOptionsUtil.NewParsedCommandLine(options, Array.ConvertAll(roots, F), null, D("/src"), TsPathUtil.CaseSensitive);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = config,
            SingleThreaded = singleThreaded,
            Host = CompilerUtil.NewCompilerHost(fs, D("/"), null, null, null),
        });
        Assert.Null(err);
        return program;
    }

    [Fact]
    public void TestCheckerGroupStopsOnCancellation()
    {
        var program = NewProgram(new()
        {
            ["/src/a.ts"] = "export const a = 1;",
            ["/src/b.ts"] = "export const b = 2;",
        }, new CompilerOptions { NoLib = Tristate.TSTrue }, Tristate.TSTrue, "/src/a.ts", "/src/b.ts");
        using var cts = new CancellationTokenSource();
        var ctx = Context.WithCancellation(Context.Background, cts.Token);
        int visited = 0;
        program.compilerCheckerPool.forEachCheckerGroupDo(ctx, program.files, true, (c, _, file) =>
        {
            visited++;
            cts.Cancel();
            c.GetDiagnostics(ctx.CancellationToken, file);
        });
        Assert.Equal(1, visited);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TestSemanticDiagnosticsWithCancelledContext(bool singleThreaded)
    {
        var program = NewProgram(new()
        {
            ["/src/a.ts"] = "export const a: string = 1;",
            ["/src/b.ts"] = "export const b: string = 2;",
        }, new CompilerOptions { NoLib = Tristate.TSTrue }, CoreUtil.BoolToTristate(singleThreaded), "/src/a.ts", "/src/b.ts");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Empty(program.GetSemanticDiagnostics(Context.WithCancellation(Context.Background, cts.Token), null) ?? []);
        Assert.Equal(2, program.GetSemanticDiagnostics(Context.Background, null).Length);
    }

    [Fact]
    public void TestGetSourceFileForResolvedModuleUsesResolvedPath()
    {
        var path = (PathKey)"/resolved.ts";
        var file = new SourceFile();
        var program = new Program();
        program.filesByPath = new Dictionary<PathKey, SourceFile> { [path] = file };

        var resolved = new ResolvedModule
        {
            ResolvedFileName = (RootedFilePath)"/different.ts",
            ResolvedPath = path,
        };
        Assert.Same(file, program.GetSourceFileForResolvedModule(resolved));
    }

    [Fact]
    public void TestGetCheckerAssociationBaseWeight()
    {
        Assert.Equal(125, CompilerUtil.getCheckerAssociationBaseWeight(100, 2500));
    }

    [Fact]
    public void TestShouldPrioritizeSourceFiles()
    {
        Assert.True(CompilerUtil.shouldPrioritizeSourceFiles(1000, 100, 4));
        Assert.True(CompilerUtil.shouldPrioritizeSourceFiles(1000, 125, 4)); // at boundary
        Assert.False(CompilerUtil.shouldPrioritizeSourceFiles(1000, 126, 4));
    }

    [Theory]
    [InlineData("source dominated at any checker count", 1000, 100, 2, true, 1, CompilerUtil.checkerAssociationPrioritizedSourcePenalty)]
    [InlineData("declaration heavy with few checkers", 1000, 400, 2, false, 1, 1)]
    [InlineData("source dominated with many checkers", 1000, 50, 8, true, 1, CompilerUtil.checkerAssociationPrioritizedSourcePenalty)]
    [InlineData("declaration heavy with many checkers", 1000, 400, 4, false, CompilerUtil.checkerAssociationSourceFileWeightMultiplier, CompilerUtil.checkerAssociationBalancePenaltyMultiplier)]
    public void TestGetCheckerAssociationPolicy(string name, int totalWeight, int declarationWeight, int checkerCount, bool prioritize, int sourceMultiplier, int penalty)
    {
        _ = name;
        var got = CompilerUtil.getCheckerAssociationPolicy(totalWeight, declarationWeight, checkerCount);
        Assert.Equal(prioritize, got.prioritizeSourceFiles);
        Assert.Equal(sourceMultiplier, got.sourceFileWeightMultiplier);
        Assert.Equal(penalty, got.balancePenaltyMultiplier);
    }

    [Fact]
    public void TestGetCheckerAssociationOrder()
    {
        Assert.Equal([1, 2, 0, 3], CompilerUtil.getCheckerAssociationOrder([5, 10, 7, 2], [true, false, false, true], true));
        Assert.Null(CompilerUtil.getCheckerAssociationOrder([5], [false], false));
    }

    [Theory]
    [InlineData(new[] { 100, 50, 25 }, new[] { 0, 1, 3 }, new[] { 100, 93, 154 })] // normalizes import work to syntax work
    [InlineData(new[] { 100, 50, 25 }, new[] { 0, 0, 0 }, new[] { 100, 50, 25 })] // no imports preserves base weights
    public void TestGetCheckerAssociationWeights(int[] baseWeights, int[] importCounts, int[] want)
    {
        Assert.Equal(want, CompilerUtil.getCheckerAssociationWeights(baseWeights, importCounts));
    }

    private static List<int>[] Adjacency(params int[][] edges)
    {
        var result = new List<int>[edges.Length];
        for (int i = 0; i < edges.Length; i++)
        {
            result[i] = edges[i] == null ? null : new List<int>(edges[i]);
        }
        return result;
    }

    [Fact]
    public void TestGetCheckerAssociations()
    {
        // empty
        Assert.Null(CompilerUtil.getCheckerAssociationsInOrder([], [], null, 4, CompilerUtil.checkerAssociationBalancePenaltyMultiplier));

        // balances disconnected files
        Assert.Equal([0, 1, 2, 0, 1, 2], CompilerUtil.getCheckerAssociationsInOrder([1, 1, 1, 1, 1, 1], new List<int>[6], null, 3, 1));

        // uses program order
        Assert.Equal([0, 1, 0], CompilerUtil.getCheckerAssociationsInOrder([1, 3, 2], new List<int>[3], null, 2, 1));

        // keeps dense components together
        Assert.Equal([0, 0, 0, 1, 1, 1], CompilerUtil.getCheckerAssociationsInOrder(
            [1, 1, 1, 1, 1, 1],
            Adjacency([1, 2], [0, 2], [0, 1], [4, 5], [3, 5], [3, 4]),
            null,
            2,
            1));

        // respects weighted balance cap
        int[] weights = [8, 7, 6, 5, 4, 3, 2, 1];
        var got = CompilerUtil.getCheckerAssociationsInOrder(weights, new List<int>[weights.Length], null, 3, 1);
        var loads = new int[3];
        for (int i = 0; i < got.Length; i++)
        {
            loads[got[i]] += weights[i];
        }
        foreach (int load in loads)
        {
            Assert.True(load <= 13, $"load = {load}, want at most 13");
        }
    }

    /// <summary>
    /// Not a Go test (differential run, zustand): the association weight uses Go's <c>len(file.Text())</c>, the UTF-8
    /// byte length. With UTF-16 lengths a.ts (3000 CJK characters: 9000 bytes, 3000 units) sorts after b.ts and c.ts
    /// and shares b.ts's checker; with byte lengths it sorts first and b.ts and c.ts share the other checker.
    /// </summary>
    [Fact]
    public void TestCheckerAssociationWeighsUtf8Length()
    {
        var program = NewProgram(new()
        {
            ["/src/a.ts"] = "// " + new string('\u65E5', 3000) + "\nexport {};\n",
            ["/src/b.ts"] = "// " + new string('x', 5000) + "\nexport {};\n",
            ["/src/c.ts"] = "// " + new string('x', 5000) + "\nexport {};\n",
        }, new CompilerOptions { NoLib = Tristate.TSTrue, Checkers = 2 }, Tristate.TSFalse, "/src/a.ts", "/src/b.ts", "/src/c.ts");
        var pool = program.compilerCheckerPool;
        var checkerOf = new Dictionary<string, object>();
        foreach (var file in program.files)
        {
            checkerOf[file.FileName().ToString()] = pool.getCheckerForFileNonExclusive(file).checker;
        }
        Assert.Same(checkerOf["/src/b.ts"], checkerOf["/src/c.ts"]);
        Assert.NotSame(checkerOf["/src/a.ts"], checkerOf["/src/b.ts"]);
    }

    /// <summary>Go: emit_test.go TestEmitStopsWritingOnCancellation.</summary>
    [Fact]
    public void TestEmitStopsWritingOnCancellation()
    {
        var program = NewProgram(new()
        {
            ["/src/a.ts"] = "export const a = 1;",
            ["/src/b.ts"] = "export const b = 2;",
        }, new CompilerOptions { NoLib = Tristate.TSTrue, Declaration = Tristate.TSTrue, SourceMap = Tristate.TSTrue }, Tristate.TSTrue, "/src/a.ts", "/src/b.ts");
        using var cts = new CancellationTokenSource();
        var ctx = Context.WithCancellation(Context.Background, cts.Token);
        int writes = 0;
        var result = program.Emit(ctx, new EmitOptions
        {
            WriteFile = (fileName, text, data) =>
            {
                writes++;
                cts.Cancel();
                return null;
            },
        });
        Assert.Equal(1, writes);
        Assert.Null(result);
    }

    /// <summary>TestEmitStopsWritingOnCancellation with Declaration off (JS and source maps only).</summary>
    [Fact]
    public void TestEmitStopsWritingOnCancellationWithoutDeclarations()
    {
        var program = NewProgram(new()
        {
            ["/src/a.ts"] = "export const a = 1;",
            ["/src/b.ts"] = "export const b = 2;",
        }, new CompilerOptions { NoLib = Tristate.TSTrue, SourceMap = Tristate.TSTrue }, Tristate.TSTrue, "/src/a.ts", "/src/b.ts");
        using var cts = new CancellationTokenSource();
        var ctx = Context.WithCancellation(Context.Background, cts.Token);
        int writes = 0;
        var result = program.Emit(ctx, new EmitOptions
        {
            WriteFile = (fileName, text, data) =>
            {
                writes++;
                cts.Cancel();
                return null;
            },
        });
        Assert.Equal(1, writes);
        Assert.Null(result);
    }

    /// <summary>The emitter end to end: CommonJS output of a small program (expected text captured from tsgo's tsc, `--noLib --module commonjs --target es2022 --newLine lf`).</summary>
    [Fact]
    public void TestEmitCommonJS()
    {
        var program = NewProgram(new()
        {
            ["/src/a.ts"] = "export enum E { A, B = A + 2 }\nexport const a: number = E.B;\n",
            ["/src/b.ts"] = "import { a } from \"./a\";\nexport default class C { x = a; }\n",
        }, new CompilerOptions { NoLib = Tristate.TSTrue, Module = ModuleKind.CommonJS, Target = ScriptTarget.ES2022, NewLine = NewLineKind.LF }, Tristate.TSTrue, "/src/a.ts", "/src/b.ts");
        var outputs = new Dictionary<string, string>();
        var result = program.Emit(Context.Background, new EmitOptions
        {
            WriteFile = (fileName, text, data) =>
            {
                outputs[fileName.AsString()] = text;
                return null;
            },
        });
        Assert.NotNull(result);
        Assert.False(result.EmitSkipped);
        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.a = exports.E = void 0;\n" +
            "var E;\n" +
            "(function (E) {\n" +
            "    E[E[\"A\"] = 0] = \"A\";\n" +
            "    E[E[\"B\"] = 2] = \"B\";\n" +
            "})(E || (exports.E = E = {}));\n" +
            "exports.a = E.B;\n",
            outputs["/src/a.js"]);
        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "const a_1 = require(\"./a\");\n" +
            "class C {\n" +
            "    x = a_1.a;\n" +
            "}\n" +
            "exports.default = C;\n",
            outputs["/src/b.js"]);
    }
}

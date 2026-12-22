// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/affectedfileshandler_internal_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Bundled;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Execute.Incremental;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using IncrementalProgram = TsSharp.Execute.Incremental.Program;

namespace TsSharp.Tests.Execute;

public sealed class AffectedFilesHandlerTests
{
    private static RootedFilePath F(string s) => TsPathUtil.RootedFilePathFromNormalized(s);

    private static IncrementalProgram buildTestProgram(IFS fs)
    {
        var host = CompilerUtil.NewCompilerHost(fs, BundledUtil.LibDirectoryPath(), null, null, null);
        var (config, diagnostics) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(F("/tsconfig.json"), new CompilerOptions(), null, TsOptionsUtil.NewDefaultParseConfigHost(fs), null);
        Assert.Empty(diagnostics ?? []);
        var old = IncrementalUtil.ReadBuildInfoProgram(config, IncrementalUtil.NewBuildInfoReader(host), host);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions { Config = config, Host = host });
        Assert.Null(err);
        return IncrementalUtil.NewProgram(program, old, IncrementalUtil.CreateHost(host), null, false);
    }

    private static void buildAndEmitTestProgram(IFS fs)
    {
        var program = buildTestProgram(fs);
        Assert.Empty(program.GetSemanticDiagnostics(Context.Background, null) ?? []);
        Assert.Empty(program.Emit(Context.Background, default).Diagnostics ?? []);
    }

    [Fact]
    public void TestUpdateShapeSignatureCachedResult()
    {
        var fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/tsconfig.json"] = """{"compilerOptions":{"strict":true,"noEmit":true,"incremental":true,"skipLibCheck":true}}""",
            ["/a.ts"] = "export const a = 1;",
            ["/b.ts"] = """import { a } from "./a"; export const b = a; declare global { interface Window { fromB: string; } }""",
            ["/c.ts"] = "export const c = window.fromB;",
            ["/d.ts"] = """import { b } from "./b"; export const d = 2;""",
        }, CaseSensitivity.CaseSensitive));
        buildAndEmitTestProgram(fs);
        // A rebuild replaces the version-based signatures of a, b and d with computed ones.
        Assert.Null(fs.AppendFile(F("/a.ts"), "\n// edit\n"));
        buildAndEmitTestProgram(fs);

        Assert.Null(fs.WriteFile(F("/a.ts"), """export const a = "changed";"""));
        Assert.Null(fs.AppendFile(F("/b.ts"), "\n// edit\n"));
        var program = buildTestProgram(fs);
        var h = new affectedFilesHandler { ctx = Context.Background, program = program };
        var b = program.program.GetSourceFile(F("/b.ts"));
        var c = program.program.GetSourceFile(F("/c.ts"));
        var d = program.program.GetSourceFile(F("/d.ts"));

        Assert.True(h.updateShapeSignature(b, false));
        Assert.True(h.updateShapeSignature(b, false), "cached result must still report the changed signature");
        Assert.False(h.updateShapeSignature(d, false));
        Assert.False(h.updateShapeSignature(d, false));

        var wg = CoreUtil.NewWorkGroup(1);
        var result = new SyncSet<SourceFile>();
        wg.Queue(() => h.collectFilesAffectedBy(b.PathKey(), wg, result));
        wg.RunAndWait();
        Assert.True(h.hasAllFilesExcludingDefaultLibraryFile, "global-scope invalidation must not depend on which traversal computed the signature");
        Assert.True(result.Has(c));
    }

    [Fact]
    public void TestCollectFilesAffectedByChangedDefaultLibrary()
    {
        const string libPath = "/node_modules/@typescript/lib-dom/index.d.ts";
        var fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/tsconfig.json"] = """{"compilerOptions":{"strict":true,"noEmit":true,"incremental":true,"lib":["es5","dom"],"libReplacement":true}}""",
            [libPath] = "interface DOMInterface { value: string; }",
            ["/a.ts"] = "export const a = 1;",
        }, CaseSensitivity.CaseSensitive));
        buildAndEmitTestProgram(fs);

        Assert.Null(fs.WriteFile(F(libPath), "interface DOMInterface { value: number; }"));
        var program = buildTestProgram(fs);
        var h = new affectedFilesHandler { ctx = Context.Background, program = program };
        var lib = program.program.GetSourceFile(F(libPath));
        Assert.True(program.program.IsSourceFileDefaultLibrary(lib.PathKey()));

        var wg = CoreUtil.NewWorkGroup(1);
        var result = new SyncSet<SourceFile>();
        wg.Queue(() => h.collectFilesAffectedBy(lib.PathKey(), wg, result));
        wg.RunAndWait();
        Assert.True(h.hasAllFilesExcludingDefaultLibraryFile);
        Assert.True(result.Has(program.program.GetSourceFile(F("/a.ts"))));
        Assert.False(result.Has(lib));
    }
}

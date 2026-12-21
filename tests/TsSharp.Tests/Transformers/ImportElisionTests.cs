// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/importelision_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The Go test builds a checker over a fake program (fakeProgram, in tests/TsSharp.Tests/Checker/FakeProgram.cs) and
// transforms with the checker's EmitResolver (IsReferencedAliasDeclaration / IsValueAliasDeclaration decide what is
// elided).
#nullable disable
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.Printing;
using TsSharp.Tests.Checking;
using TsSharp.Tests.Parsing;
using TsSharp.Tests.Printing;
using TsSharp.Transformers;
using TsSharp.Transformers.TsTransforms;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Transformers;

public class ImportElisionTests
{
    // title, input, other, output (Go: jsx is false for every case)
    public static TheoryData<string, string, string, string> Cases => new()
    {
        { "ImportEquals#1", "import x = require(\"other\"); x;", "", "import x = require(\"other\");\nx;" },
        { "ImportEquals#2", "import x = require(\"other\");", "", "" },
        { "ImportDeclaration#1", "import \"m\";", "", "import \"m\";" },
        { "ImportDeclaration#2", "import * as x from \"other\"; x;", "", "import * as x from \"other\";\nx;" },
        { "ImportDeclaration#3", "import x from \"other\"; x;", "", "import x from \"other\";\nx;" },
        { "ImportDeclaration#4", "import { x } from \"other\"; x;", "", "import { x } from \"other\";\nx;" },
        { "ImportDeclaration#5", "import * as x from \"other\";", "", "" },
        { "ImportDeclaration#6", "import x from \"other\";", "", "" },
        { "ImportDeclaration#7", "import { x } from \"other\";", "", "" },
        { "ExportDeclaration#1", "export * from \"other\";", "export let x;", "export * from \"other\";" },
        { "ExportDeclaration#2", "export * as x from \"other\";", "export let x;", "export * as x from \"other\";" },
        { "ExportDeclaration#3", "export * from \"other\";", "export let x;", "export * from \"other\";" },
        { "ExportDeclaration#4", "export * as x from \"other\";", "export let x;", "export * as x from \"other\";" },
        { "ExportDeclaration#5", "export { x } from \"other\";", "export let x;", "export { x } from \"other\";" },
        { "ExportDeclaration#6", "export { x } from \"other\";", "export type x = any;", "" },
        { "ExportDeclaration#7", "export { x }; let x;", "", "export { x };\nlet x;" },
        { "ExportDeclaration#8", "export { x }; type x = any;", "", "" },
        { "ExportDeclaration#9", "import { x } from \"other\"; export { x };", "export type x = any;", "" },
        { "ExportAssignment#1", "let x; export default x;", "", "let x;\nexport default x;" },
        { "ExportAssignment#2", "type x = any; export default x;", "", "" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ImportElision(string title, string input, string other, string output)
    {
        _ = title;
        const bool jsx = false;
        var file = ParseTestUtil.ParseTypeScript(input, jsx);
        ParseTestUtil.CheckDiagnostics(file);
        SourceFile[] files = [file];

        SourceFile otherFile = null;
        if (other.Length > 0)
        {
            otherFile = ParseTestUtil.ParseTypeScript(other, jsx);
            ParseTestUtil.CheckDiagnostics(otherFile);
            files = [file, otherFile];
        }

        var compilerOptions = new CompilerOptions();

        var (c, _) = CheckerUtil.NewChecker(new FakeProgram
        {
            singleThreaded = true,
            compilerOptions = compilerOptions,
            files = files,
            getEmitModuleFormatOfFile = _ => ModuleKind.ESNext,
            getImpliedNodeFormatForEmit = _ => ModuleKind.ESNext,
            getSourceFile = fileName => fileName == "other.ts" ? otherFile : null,
            getSourceFileForResolvedModule = fileName => fileName == "/other.ts" ? otherFile : null,
            getResolvedModule = (currentSourceFile, moduleReference, mode) =>
            {
                if (currentSourceFile == file && moduleReference == "other")
                {
                    return new ResolvedModule
                    {
                        ResolvedFileName = TsPathUtil.RootedFilePathFromNormalized("/other.ts"),
                        Extension = TsPathUtil.ExtensionTs,
                    };
                }
                return null;
            },
        }, null);

        var emitContext = PrinterUtil.NewEmitContext();
        var emitResolver = c.NewEmitResolver(emitContext);

        var opts = new TransformOptions { CompilerOptions = compilerOptions, Context = emitContext, EmitResolver = emitResolver, Resolver = emitResolver };
        file = TsTransformsUtil.NewTypeEraserTransformer(opts).TransformSourceFile(file);
        file = TsTransformsUtil.NewImportElisionTransformer(opts).TransformSourceFile(file);
        EmitTestUtil.CheckEmit(null, file, output);
    }
}

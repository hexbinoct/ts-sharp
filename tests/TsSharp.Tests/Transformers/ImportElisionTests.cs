// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/importelision_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The Go test builds a checker over a fake program (fakeProgram) and transforms with the checker's EmitResolver
// (IsReferencedAliasDeclaration / IsValueAliasDeclaration decide what is elided). The checker is not on main yet, so
// the cases are kept here verbatim and skipped; the fakeProgram (checker.Program implementation) comes with them
// once checker.NewChecker and Checker.NewEmitResolver are ported.
#nullable disable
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
        _ = (title, input, other, output);
        // Go: parse input (and other) -> checker.NewChecker(&fakeProgram{...}) -> c.NewEmitResolver(emitContext) ->
        //   NewTypeEraserTransformer -> NewImportElisionTransformer -> emittestutil.CheckEmit(t, nil, file, output)
        Assert.Skip("needs a cross-lane API that is not on main yet: port: checker/emitresolver.go:NewEmitResolver");
    }
}

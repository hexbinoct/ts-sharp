// Emit tests for tsc/internal/transformers/inliners/constenum.go (Go has no tests for this package). The expected
// outputs were produced by tsgo v7.1.2 itself: parse -> NewTypeEraserTransformer -> NewConstEnumInliningTransformer
// (with the checker's EmitResolver) -> printer with LF newlines, in a scratch copy of the reference module. Here the
// constant values the checker computed are supplied by FakeEmitResolver.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.Printing;
using TsSharp.Tests.Parsing;
using TsSharp.Tests.Printing;
using TsSharp.Transformers;
using TsSharp.Transformers.Inliners;
using TsSharp.Transformers.TsTransforms;
using Xunit;

namespace TsSharp.Tests.Transformers;

public class ConstEnumInliningTests
{
    // The values tsgo's checker gives each const enum member access in the inputs below, by case name.
    private static readonly Dictionary<string, Dictionary<string, object>> s_constantValues = new()
    {
        ["Values"] = new()
        {
            { "E.A", (Number)1 },
            { "E.B", "x" },
            { "E.C", (Number)(-2) },
            { "E[\"D\"]", (Number)1.5 },
            { "E.F", (Number)0 },
        },
        ["Special"] = new()
        {
            { "F.N", (Number)double.NaN },
            { "F.I", (Number)double.PositiveInfinity },
            { "F.J", (Number)double.NegativeInfinity },
            { "F.Z", (Number)(-0.0) },
        },
        ["CommentEscape"] = new()
        {
            { "G[\"a*/b\"]", (Number)3 },
        },
        ["Nested"] = new()
        {
            { "E.A", (Number)1 },
            { "E.B", (Number)4 },
        },
        ["NotConst"] = new(),
    };

    public static TheoryData<string, bool, string, string> Cases => new()
    {
        { "Values", false, "declare const enum E { A = 1, B = \"x\", C = -2, D = 1.5, F = 0 }\nlet a = E.A, b = E.B, c = E.C, d = E[\"D\"], f = E.F;", "let a = 1 /* E.A */, b = \"x\" /* E.B */, c = -2 /* E.C */, d = 1.5 /* E[\"D\"] */, f = 0 /* E.F */;" },
        { "Special", false, "declare const enum F { N = 0 / 0, I = 1 / 0, J = -1 / 0, Z = -0 }\nlet n = F.N, i = F.I, j = F.J, z = F.Z;", "let n = NaN /* F.N */, i = Infinity /* F.I */, j = -Infinity /* F.J */, z = 0 /* F.Z */;" },
        { "CommentEscape", false, "declare const enum G { \"a*/b\" = 3 }\nlet g = G[\"a*/b\"];", "let g = 3 /* G[\"a*_/b\"] */;" },
        { "Nested", false, "declare const enum E { A = 1, B = A << 2 }\nf(E.B, E.A + E.B, x.E.A, E);", "f(4 /* E.B */, 1 /* E.A */ + 4 /* E.B */, x.E.A, E);" },
        { "NotConst", false, "declare enum R { A = 1 }\nlet r = R.A;", "let r = R.A;" },
        { "Values", true, "declare const enum E { A = 1, B = \"x\", C = -2, D = 1.5, F = 0 }\nlet a = E.A, b = E.B, c = E.C, d = E[\"D\"], f = E.F;", "let a = 1, b = \"x\", c = -2, d = 1.5, f = 0;" },
        { "Special", true, "declare const enum F { N = 0 / 0, I = 1 / 0, J = -1 / 0, Z = -0 }\nlet n = F.N, i = F.I, j = F.J, z = F.Z;", "let n = NaN, i = Infinity, j = -Infinity, z = 0;" },
        { "CommentEscape", true, "declare const enum G { \"a*/b\" = 3 }\nlet g = G[\"a*/b\"];", "let g = 3;" },
        { "Nested", true, "declare const enum E { A = 1, B = A << 2 }\nf(E.B, E.A + E.B, x.E.A, E);", "f(4, 1 + 4, x.E.A, E);" },
        { "NotConst", true, "declare enum R { A = 1 }\nlet r = R.A;", "let r = R.A;" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ConstEnumInliningTransformer(string name, bool removeComments, string input, string output)
    {
        _ = name;
        var compilerOptions = new CompilerOptions { Target = ScriptTarget.ESNext, Module = ModuleKind.ESNext };
        if (removeComments)
        {
            compilerOptions.RemoveComments = Tristate.TSTrue;
        }
        var file = ParseTestUtil.ParseTypeScript(input, false /*jsx*/);
        ParseTestUtil.CheckDiagnostics(file);
        var emitContext = PrinterUtil.NewEmitContext();
        var emitResolver = new FakeEmitResolver(emitContext) { ConstantValues = s_constantValues[name] };
        var opts = new TransformOptions { CompilerOptions = compilerOptions, Context = emitContext, EmitResolver = emitResolver, Resolver = emitResolver };
        file = TsTransformsUtil.NewTypeEraserTransformer(opts).TransformSourceFile(file);
        file = InlinersUtil.NewConstEnumInliningTransformer(opts).TransformSourceFile(file);
        EmitTestUtil.CheckEmit(emitContext, file, output);
    }

    [Theory]
    [InlineData("E.A", " E.A ")]
    [InlineData("a*/b", " a*_/b ")]
    [InlineData("*/*/", " *_/*_/ ")]
    [InlineData("", "  ")]
    public void SafeMultiLineComment(string text, string expected)
    {
        Assert.Equal(expected, InlinersUtil.safeMultiLineComment(text));
    }
}

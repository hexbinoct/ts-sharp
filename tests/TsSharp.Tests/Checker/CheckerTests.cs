// Ported from TypeScript v7.1.2: tsc/internal/checker/checker_test.go (the Benchmark* functions are not ported) and
// tsc/internal/checker/tracer_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Bundled;
using TsSharp.Checking;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.EventTracing;
using TsSharp.Json;
using TsSharp.Scanning;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Program = TsSharp.Compiling.Program;
using Tracing = TsSharp.EventTracing.Tracing;
using Type = TsSharp.Checking.Type;

namespace TsSharp.Tests.Checking;

public sealed class CheckerTests
{
    private static RootedFilePath F(string s) => TsPathUtil.RootedFilePathFromNormalized(s);

    private static Program NewConfigProgram(Dictionary<string, string> files)
    {
        IFS fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        fs = BundledUtil.WrapFS(fs);
        CompilerHost host = CompilerUtil.NewCompilerHost(fs, TsPathUtil.RootedDirectoryPathFromNormalized(BundledUtil.LibPath), null, null, null);
        var (parsed, errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(F("/tsconfig.json"), new CompilerOptions(), null, TsOptionsUtil.NewDefaultParseConfigHost(fs), null);
        Assert.True((errors?.Count ?? 0) == 0, "Expected no errors in parsed command line");
        var (p, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions { Config = parsed, Host = host });
        Assert.Null(err);
        p.BindSourceFiles();
        return p;
    }

    // C#-only: relating to a target with many properties skips the names that the source cannot have. The elements and the length of a
    // tuple are not in the table of its members, and must be compared all the same. (With the usual library, the many names in Array hide a
    // mistake here, so this has a library of its own.)
    [Fact]
    public void ATupleIsComparedWithEachPropertyOfALargeTarget()
    {
        var many = new StringBuilder();
        for (var i = 0; i < 20; i++)
        {
            many.Append($"optional{i}?: string; ");
        }
        Program p = NewConfigProgram(new()
        {
            ["/t.ts"] = $$"""
                interface OfLength { length: 3; {{many}} }
                interface WithFirst { 0: string; {{many}} }
                interface WithSecond { 1?: string; {{many}} }
                declare const good: [string, string, string], pair: [number, number], four: [boolean, boolean, string, string];
                // The properties are looked at in another way from the second time on.
                const g1: OfLength = good, g2: WithFirst = good, g3: WithSecond = good;
                const a1: OfLength = pair;
                const a2: OfLength = four;
                const b1: WithFirst = pair;
                const b2: WithFirst = four;
                const c1: WithSecond = pair;
                const c2: WithSecond = four;
                interface Array<T> { length: number; [index: number]: T }
                interface Boolean {} interface CallableFunction {} interface Function {} interface IArguments {} interface NewableFunction {}
                interface Number {} interface Object {} interface RegExp {} interface String {}
                """,
            ["/tsconfig.json"] = """{ "compilerOptions": { "strict": true, "noLib": true }, "files": ["t.ts"] }""",
        });
        var file = p.GetSourceFile(F("/t.ts"));
        var lines = Array.ConvertAll([.. p.GetSemanticDiagnostics(Context.Background, file)], (Diagnostic d) => file.Text()[..d.Pos()].Split('\n').Length);
        Assert.Equal([7, 8, 9, 10, 11, 12], lines);
    }

    // C#-only: `never` has no constituents (Type.Distributed() is null, a nil slice in Go), also as the value of a discriminant and as
    // the type of an object. This crashed on tldraw.
    [Fact]
    public void ADiscriminantCanBeNever()
    {
        Program p = NewConfigProgram(new()
        {
            ["/t.ts"] = """
                type Shape = { kind: "circle"; radius: number } | { kind: "square"; size: number };
                declare function draw(shape: Shape): void;
                declare const nothing: never;
                const kind = nothing;
                draw({ kind: nothing, radius: 1 });
                export const shape: Shape = { kind, size: 1 };
                export const { a } = nothing;
                draw({ kind: "square", radius: 1 });
                """,
            ["/tsconfig.json"] = """{ "compilerOptions": { "strict": true }, "files": ["t.ts"] }""",
        });
        var file = p.GetSourceFile(F("/t.ts"));
        var found = Array.ConvertAll([.. p.GetSemanticDiagnostics(Context.Background, file)], (Diagnostic d) => (file.Text()[..d.Pos()].Split('\n').Length, d.Code()));
        Assert.Equal([(8, 2353)], found);
    }

    // docs/SPAN-CHECKER-REVIEW.md, finding 1: with the hash of a4c909b, `${T}A` and `${T}B` were one type for these texts,
    // since the second lookup found the first type by its key without comparing the texts.
    [Fact]
    public void CraftedTemplateTextsStayDifferentTypes()
    {
        static string escape(string text) => string.Concat(Array.ConvertAll(text.ToCharArray(), ch => $"\\u{(int)ch:x4}"));
        var source = new StringBuilder();
        foreach (var (a, b) in TsSharp.Tests.Checking.TypesTests.craftedTemplateTexts)
        {
            // The pairs were made for a hole of type id 15, which is `number` with these options.
            source.Append($"export type A{source.Length} = `${{number}}{escape(a)}`;\n");
            source.Append($"export type B{source.Length} = `${{number}}{escape(b)}`;\n");
        }
        Program p = NewConfigProgram(new()
        {
            ["/t.ts"] = source.ToString(),
            ["/tsconfig.json"] = """{ "compilerOptions": {}, "files": ["t.ts"] }""",
        });
        var (c, done) = p.GetTypeChecker(Context.Background);
        try
        {
            Assert.Equal(15u, c.numberType.id);
            var statements = p.GetSourceFile(F("/t.ts")).Statements.Nodes;
            Assert.Equal(4, statements.Length);
            for (var i = 0; i < statements.Length; i += 2)
            {
                Type a = c.GetTypeAtLocation(statements[i].AsTypeAliasDeclaration().Type);
                Type b = c.GetTypeAtLocation(statements[i + 1].AsTypeAliasDeclaration().Type);
                Assert.True((a.flags & TypeFlags.TemplateLiteral) != 0 && (b.flags & TypeFlags.TemplateLiteral) != 0);
                Assert.NotSame(a, b);
                Assert.Equal(TsSharp.Tests.Checking.TypesTests.craftedTemplateTexts[i / 2].Item1, a.AsTemplateLiteralType().texts[1]);
                Assert.Equal(TsSharp.Tests.Checking.TypesTests.craftedTemplateTexts[i / 2].Item2, b.AsTemplateLiteralType().texts[1]);
            }
        }
        finally
        {
            done();
        }
    }

    [Fact]
    public void TestGetSymbolAtLocation()
    {
        const string content = "interface Foo {\n  bar: string;\n}\ndeclare const foo: Foo;\nfoo.bar;";
        Program p = NewConfigProgram(new()
        {
            ["/foo.ts"] = content,
            ["/tsconfig.json"] = """

                				{
                					"compilerOptions": {},
                					"files": ["foo.ts"]
                				}

                """,
        });
        var (c, done) = p.GetTypeChecker(Context.Background);
        try
        {
            SourceFile file = p.GetSourceFile(F("/foo.ts"));
            Node interfaceId = file.Statements.Nodes[0].Name();
            Node varId = file.Statements.Nodes[1].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0].Name();
            Node propAccess = file.Statements.Nodes[2].Expression();
            foreach (Node node in new[] { interfaceId, varId, propAccess })
            {
                Assert.True(c.GetSymbolAtLocation(node) != null, "Expected symbol to be non-nil");
            }
        }
        finally
        {
            done();
        }
    }

    [Fact]
    public void TestGetTypeAtLocationOfTypeOnlyImportClause()
    {
        Program p = NewConfigProgram(new()
        {
            ["/types.ts"] = "export type U = number;\nexport default interface D { x: number }",
            ["/main.ts"] = "import type { U } from \"./types\";\nimport type * as types from \"./types\";\nimport { U as V } from \"./types\";\nimport type D from \"./types\";\nexport const u: U = 1;\nexport const v: V = 1;\nexport type W = types.U;\nexport type E = D;",
            ["/tsconfig.json"] = """

                				{
                					"compilerOptions": {},
                					"files": ["types.ts", "main.ts"]
                				}

                """,
        });
        var (c, done) = p.GetTypeChecker(Context.Background);
        try
        {
            SourceFile file = p.GetSourceFile(F("/main.ts"));
            Node ImportClauseAt(int index) => file.Statements.Nodes[index].AsImportDeclaration().ImportClause;
            // An import clause without a default binding has no symbol of its own. A type-only one
            // should get the same type as the equivalent regular import instead of crashing.
            Type regular = c.GetTypeAtLocation(ImportClauseAt(2));
            foreach (int index in new[] { 0, 1 })
            {
                Type typ = c.GetTypeAtLocation(ImportClauseAt(index));
                Assert.True(typ != null, $"Expected type of import clause {index} to be non-nil");
                Assert.Same(regular, typ);
            }

            Type defaultClause = c.GetTypeAtLocation(ImportClauseAt(3));
            Type defaultReference = c.GetTypeAtLocation(file.Statements.Nodes[7].AsTypeAliasDeclaration().Type);
            Assert.Same(defaultReference, defaultClause);
        }
        finally
        {
            done();
        }
    }

    [Fact]
    public void TestGetTypeAtLocationOfTypeReferenceName()
    {
        Program p = NewConfigProgram(new()
        {
            ["/foo.ts"] = "interface Foo { a: number }\ndeclare namespace NS { interface Bar { b: string } }\nexport declare let x: Foo;\nexport declare let y: NS.Bar;\nexport declare class C implements NS.Bar { b: string }",
            ["/tsconfig.json"] = """

                				{
                					"compilerOptions": { "strict": true, "noEmit": true },
                					"files": ["foo.ts"]
                				}

                """,
        });
        var (c, done) = p.GetTypeChecker(Context.Background);
        try
        {
            SourceFile file = p.GetSourceFile(F("/foo.ts"));
            Node VariableTypeAt(int index) =>
                file.Statements.Nodes[index].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0].Type();

            Node fooReference = VariableTypeAt(2);
            Type fooType = c.GetTypeAtLocation(fooReference);
            Assert.Equal("Foo", c.TypeToString(fooType));

            Node barReference = VariableTypeAt(3);
            Type barType = c.GetTypeAtLocation(barReference);
            Assert.False(CheckerUtil.IsTypeAny(barType));

            Node implementsName = AstUtil.GetHeritageClauseElementName(AstUtil.GetImplementsHeritageClauseElements(file.Statements.Nodes[4])[0]);

            // Names within a type reference should get the declared type of the referenced symbol.
            (Node node, Type expected)[] cases =
            [
                (fooReference.AsTypeReferenceNode().TypeName, fooType),
                (barReference.AsTypeReferenceNode().TypeName, barType),
                (barReference.AsTypeReferenceNode().TypeName.AsQualifiedName().Right, barType),
                (implementsName, barType),
                (implementsName.AsQualifiedName().Right, barType),
            ];
            foreach ((Node node, Type expected) in cases)
            {
                Assert.True(ReferenceEquals(c.GetTypeAtLocation(node), expected), $"Unexpected type for \"{ScannerUtil.GetTextOfNode(node)}\"");
            }
        }
        finally
        {
            done();
        }
    }

    [Fact]
    public void TestTypeAllocationAcrossCheckerGrowth()
    {
        var content = new StringBuilder();
        content.Append("interface Box<T> { value: T }\nexport type Initial = Box<\"first\">;\n");
        for (int i = 0; i < 1024; i++)
        {
            content.Append($"export type T{i} = Box<\"value{i}\">;\n");
        }
        IFS fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(new Dictionary<string, string> { ["/foo.ts"] = content.ToString() }, CaseSensitivity.CaseSensitive));
        var opts = new CompilerOptions { NoLib = Tristate.TSTrue };
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = TsOptionsUtil.NewParsedCommandLine(opts, [F("/foo.ts")], null, TsPathUtil.RootedDirectoryPathFromNormalized("/"), fs.CaseSensitivity()),
            Host = CompilerUtil.NewCompilerHost(fs, TsPathUtil.RootedDirectoryPathFromNormalized(BundledUtil.LibPath), null, null, null),
        });
        Assert.Null(err);
        program.BindSourceFiles();
        var (c, done) = program.GetTypeChecker(Context.Background);
        try
        {
            SourceFile file = program.GetSourceFile(F("/foo.ts"));
            Type initial = c.GetTypeAtLocation(file.Statements.Nodes[1].AsTypeAliasDeclaration().Type);
            for (int i = 0; i < 1024; i++)
            {
                Node node = file.Statements.Nodes[i + 2].AsTypeAliasDeclaration().Type;
                Type typ = c.GetTypeAtLocation(node);
                Assert.Equal($"T{i}", c.TypeToString(typ));
            }
            Assert.Same(initial, c.GetTypeAtLocation(file.Statements.Nodes[1].AsTypeAliasDeclaration().Type));
            Assert.Equal("Initial", c.TypeToString(initial));
            Assert.Empty(c.GetDiagnostics(System.Threading.CancellationToken.None, file) ?? []);
        }
        finally
        {
            done();
        }
    }

    [Fact]
    public void TestTracerPushPreservesEndArgMutations()
    {
        IFS fsys = VfsTestUtil.FromMap(new Dictionary<string, MapFile>
        {
            ["/trace"] = new MapFile { Mode = FileMode.ModeDir },
        }, CaseSensitivity.CaseSensitive);

        var (tr, err) = Tracing.StartTracing(fsys, TsPathUtil.RootedDirectoryPathFromNormalized("/trace"), "", true /*deterministic*/);
        Assert.Null(err);

        var args = new Dictionary<string, object> { ["id"] = 1 };
        TsSharp.Checking.Tracer tracer = CheckerUtil.NewTracer(tr, 7);
        Action pop = tracer.Push(Phase.CheckTypes, "getVariancesWorker", args, true);
        Assert.False(args.ContainsKey("checkerId"));

        args["variances"] = new[] { "out" };
        pop();
        Assert.False(args.ContainsKey("checkerId"));

        Assert.Null(tr.StopTracing());

        var (traceText, ok) = fsys.ReadFile(F("/trace/trace.json"));
        Assert.True(ok);

        Assert.Null(JsonUtil.Unmarshal(traceText, out object parsed));
        var events = (object[])parsed;

        IDictionary<string, object> beginEvent = FindTestTraceEvent(events, "B", "getVariancesWorker");
        IDictionary<string, object> beginArgs = Args(beginEvent);
        Assert.Equal(7.0, beginArgs["checkerId"]);
        Assert.Null(beginArgs.TryGetValue("variances", out object v) ? v : null);

        IDictionary<string, object> endEvent = FindTestTraceEvent(events, "E", "getVariancesWorker");
        IDictionary<string, object> endArgs = Args(endEvent);
        Assert.Equal(7.0, endArgs["checkerId"]);
        var variances = Assert.IsType<object[]>(endArgs["variances"]);
        Assert.Equal(new object[] { "out" }, variances);
    }

    private static IDictionary<string, object> Args(IDictionary<string, object> traceEvent) =>
        traceEvent.TryGetValue("args", out object args) && args is IDictionary<string, object> map ? map : new Dictionary<string, object>();

    private static IDictionary<string, object> FindTestTraceEvent(object[] events, string phase, string name)
    {
        foreach (object item in events)
        {
            if (item is IDictionary<string, object> traceEvent &&
                traceEvent.TryGetValue("ph", out object ph) && (string)ph == phase &&
                traceEvent.TryGetValue("name", out object n) && (string)n == name)
            {
                return traceEvent;
            }
        }
        Assert.Fail($"failed to find {phase} event \"{name}\"");
        return null;
    }
}

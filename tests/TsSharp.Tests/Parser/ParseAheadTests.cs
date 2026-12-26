// C#-only: large files that were edited are parsed and bound by several threads. `TsSharp.Baselines check-reparse` compares the
// complete trees, symbols and flow graphs of thousands of files that it edits at random; these are the cases that matter most.
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Parsing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Parsing;

public class ParseAheadTests
{
    private const string Text = """
        import { a, b } from "./other";
        import.meta;
        call();
        export function first(x: number) {
            // @ts-ignore
            const y = x?.toString();
            return y;
        }
        export class C<T> {
            constructor(private p: T, public q = 1) { this.p = p; }
            method<U extends T>(u: U) { return u && this.p; }
            get accessor() { return () => this.q; }
            property = () => { const self = () => { return this; }; return function () { return self(); }; };
            /** @see first */
            async other() { await this.method(this.p); }
        }
        function outer() {
            /** @deprecated */
            function inner1(a = (b, c) => b) { return inner2; }
            function inner2() { for (;;) { if (a) break; } }
            // @ts-expect-error
            function inner3() { inner3.expando = 1; }
            const last = inner1 as any as { [key: string]: string };
            return `${last}` + inner2();
        }
        namespace N.M {
            export const z = (first(1), import("./other"));
            export function f() { type T = typeof z extends infer V ? V : never; }
        }
        const arrow = async () => { function deep() { return arrow; } return deep; };
        describe("tests", () => { it("works", function () { this.x = () => C; }); });

        """;

    private static SourceFile Parse(string text, SourceFile? previous) =>
        ParserUtil.ParseSourceFile(ParseTestUtil.Options("/a.ts"), text, ScriptKind.TS, previous);

    /// <summary>All that the parser and the binder find.</summary>
    private static string Describe(SourceFile file)
    {
        var result = new StringBuilder();
        result.AppendLine($"{file.NodeCount} {file.TextCount} {file.IdentifierCount} {file.SymbolCount} {file.Flags}");
        foreach (Diagnostic d in (file.Diagnostics() ?? []).Concat(file.BindDiagnostics() ?? [])) result.AppendLine($"{d.Code()} {d.Pos()} {d.End()}");
        foreach (CommentDirective d in file.CommentDirectives ?? []) result.AppendLine($"{d.Kind} {d.Loc.Pos}");
        var flows = new Dictionary<FlowNode, int>();
        void Visit(Node node, int depth)
        {
            result.Append(' ', depth).Append($"{node.Kind} {node.Pos()}-{node.End()} {node.Flags} {node.Symbol()?.Flags()} {node.Symbol()?.Declarations()?.Length}");
            if (node.LocalsContainerData() is { } container) result.Append($" locals {string.Join(",", container.Locals.Keys())} next {container.NextContainer?.Pos()}");
            for (FlowNode? flow = node.FlowNodeData()?.FlowNode; flow is not null; flow = flow.Antecedent)
            {
                result.Append($" <- {flow.Flags} {flow.Node?.Pos()}");
                if (!flows.TryAdd(flow, flows.Count))
                {
                    result.Append($" #{flows[flow]}");
                    break;
                }
            }
            result.AppendLine();
            node.ForEachChild(child =>
            {
                Assert.Same(node, child.Parent);
                Visit(child, depth + 1);
                return false;
            });
        }
        Visit(file.AsNode(), 0);
        return result.ToString();
    }

    /// <summary>Parses and binds a text as after an edit, and in one go.</summary>
    private static (int runsTaken, int functionsInParts) Check(string before, string after, int runLength = 40)
    {
        SourceFile previous = Parse(before, null);
        BinderUtil.BindSourceFile(previous);
        SourceFile expected = Parse(after, null);
        BinderUtil.BindSourceFile(expected);
        (int runs, int functions) = (ParseAhead.RunsTaken, BindParts.FunctionsInParts);
        SourceFile actual;
        try
        {
            ParseAhead.t_limits = (0, runLength, comesFirst: true);
            BindParts.t_limits = (0, runLength);
            actual = Parse(after, previous);
            BinderUtil.BindSourceFile(actual, inParts: true);
        }
        finally
        {
            ParseAhead.t_limits = null;
            BindParts.t_limits = null;
        }
        Assert.Equal(Describe(expected), Describe(actual));
        return (ParseAhead.RunsTaken - runs, BindParts.FunctionsInParts - functions);
    }

    [Fact]
    public void NothingChanged()
    {
        (int runs, int functions) = Check(Text, Text);
        Assert.True(runs > 10, $"{runs} runs");
        Assert.True(functions > 6, $"{functions} functions");
    }

    [Theory]
    [InlineData("return y;", "return y.")]
    [InlineData("return y;", "return y; }")]
    [InlineData("return y;", "return `y;")]
    [InlineData("return y;", "/* return y;")]
    [InlineData("function outer() {", "async function outer() {")]
    [InlineData("function outer() {", "const outer = (a = function () {")]
    [InlineData("function outer() {", "declare namespace outer {")]
    [InlineData("function outer() {", "function outer() { let inner1; let inner1; await;")]
    [InlineData("function inner2()", "function inner1()")]
    [InlineData("import.meta;", "await;")]
    [InlineData("call();", "")]
    [InlineData("call();\n", "a && function () { function g() { h(); } function i() { h()?.x; } }; h?.y;")]
    [InlineData("export class C<T> {", "class C<T> {")]
    [InlineData("export class C<T> {", "export class C<T> { static { await; }")]
    [InlineData("a, b", "a, b, c")]
    [InlineData("\nnamespace", "\n<<<<<<<\nnamespace")]
    public void OneEdit(string old, string @new)
    {
        Assert.Contains(old, Text);
        string after = Text.Replace(old, @new);
        foreach (int runLength in (int[])[1, 40, 200])
        {
            Check(Text, after, runLength);
            Check(after, Text, runLength);
        }
    }

    [Fact]
    public void EveryPlace()
    {
        for (int i = 0; i <= Text.Length; i += 7)
        {
            Check(Text, Text.Insert(i, "}"));
            Check(Text, Text.Insert(i, "x"));
            if (i > 9) Check(Text, Text.Remove(i - 9, 9));
        }
    }

    [Fact]
    public void ThreadsShareTheWork()
    {
        var text = new StringBuilder();
        for (int i = 0; i < 3000; i++) text.Append($"export function f{i}(a: number) {{ return a?.toFixed({i}) || f{i / 2}(a); }}\n");
        SourceFile previous = Parse(text.ToString(), null);
        BinderUtil.BindSourceFile(previous);
        string expected = Describe(previous);
        for (int i = 0; i < 20; i++)
        {
            SourceFile file = Parse(text.ToString(), previous);
            BinderUtil.BindSourceFile(file, inParts: true);
            Assert.Equal(expected, Describe(file));
        }
    }
}

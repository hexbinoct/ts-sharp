// Tests of the parent-pointer check (tests/TsSharp.Baselines/Dump/ParentCheck.cs, linked into this project). The
// whole corpus is checked by `TsSharp.Baselines check-parents` and diffed against the Go oracle's parents mode; these
// tests cover the rule itself, a handful of JSDoc/reparser-heavy corpus cases and the parser fixtures.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Baselines.Dump;
using TsSharp.Core;
using TsSharp.Parsing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Parsing;

public class ParentCheckTests
{
    // The walk (and the parser) recurse as deep as the source nests; run them on a large stack, as the dump tool does.
    private static T OnLargeStack<T>(Func<T> f)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { result = f(); }
            catch (Exception e) { error = e; }
        }, maxStackSize: 64 * 1024 * 1024);
        t.Start();
        t.Join();
        if (error is not null) throw new InvalidOperationException("parent check failed", error);
        return result;
    }

    private static SourceFile Parse(string fileName, string text) =>
        ParserUtil.ParseSourceFile(ParseTestUtil.Options(fileName), text, CoreUtil.GetScriptKindFromFileName(TsPathUtil.RootedFilePathFromNormalized(fileName)));

    private static ParentCheckResult Check(string fileName, string text) => OnLargeStack(() => ParentChecker.Check(Parse(fileName, text)));

    private static string Describe(string where, ParentCheckResult r)
    {
        var sb = new StringBuilder();
        sb.Append(where).Append(": ").Append(r.ViolationCount).Append(" violation(s)\n");
        foreach (ParentViolation v in r.Violations) sb.Append("  ").Append(v).Append('\n');
        return sb.ToString();
    }

    private static void AssertClean(string where, ParentCheckResult r)
    {
        if (r.ViolationCount != 0) Assert.Fail(Describe(where, r));
    }

    [Fact]
    public void PlainTreeHasNoViolations()
    {
        ParentCheckResult r = Check("/a.ts", "class C<T> extends B<T> implements I { m(x: number) { return <div>{x}</div>; } }\nlet y = a?.b!(c) as const;");
        AssertClean("/a.ts", r);
        Assert.True(r.Nodes > 30);
        Assert.Equal(0, r.JSDocNodes);
    }

    [Fact]
    public void LazyJSDocInTypeScriptIsChecked()
    {
        ParentCheckResult r = Check("/a.ts", "/** Doc {@link C} @param x the x\n * @returns {number} */\nfunction f(x) { return x; }\n/** @deprecated */ let v = 1;");
        AssertClean("/a.ts", r);
        Assert.Equal(2, r.JSDocNodes);
        Assert.Equal(0, r.ReparsedNodes);
    }

    [Fact]
    public void ReparsedJavaScriptNodesAreChecked()
    {
        const string text = """
            /** @template T @param {T} x @param {{a: string}} [y] @returns {T} */
            function f(x, y) { return /** @type {T} */ (x); }
            /** @type {number} */ var n = 1;
            /** @satisfies {object} */ var o = {};
            /** @callback Cb @param {string} s @returns {void} */
            /** @implements {I} @augments {B<number>} */ class C extends B {}
            /** @overload @param {string} a @returns {void} */
            /** @overload @param {number} a @returns {void} */
            /** @this {C} @param {any} a */ function g(a) {}
            /** @import { X } from "x" */
            """;
        ParentCheckResult r = Check("/a.js", text);
        AssertClean("/a.js", r);
        Assert.True(r.ReparsedNodes > 20, $"reparsed={r.ReparsedNodes}");
        Assert.Equal(1, r.SharedJSDoc); // the @callback alias shares its comment's JSDoc
    }

    [Fact]
    public void TypedefSharesItsHostsJSDoc()
    {
        ParentCheckResult r = Check("/a.js", "/** @typedef {{a: number}} Foo */\n/** @typedef {Object} NS.Bar @property {string} p */\nconst x = 1;");
        AssertClean("/a.js", r);
        Assert.Equal(2, r.SharedJSDoc);
    }

    [Fact]
    public void TopLevelAwaitReparseLeavesTheTypedefJSDocOnTheDiscardedStatement()
    {
        // compiler/jsDocAwaitMemberAccessTopLevel.ts: tsgo has the same violation (the oracle's parents dump reports it).
        const string text = "const M = /** @type {any} */ ({});\n/** @typedef {number} Foo */\nexport const a = M.await(1);\n";
        ParentCheckResult r = Check("/repro.js", text);
        Assert.Equal(1, r.ViolationCount);
        Assert.Equal("unreached-shared-jsdoc", r.Violations[0].Reason);
        Assert.Equal(Kind.JSDoc, r.Violations[0].Node.Kind);
        Assert.Equal(Kind.VariableStatement, r.Violations[0].Actual!.Kind);
    }

    [Fact]
    public void WrongChildParentIsReported()
    {
        SourceFile file = Parse("/a.ts", "let x = f(a, b);");
        Node call = file.Statements.Nodes[0].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0].Initializer();
        Node arg = call.Arguments()[1];
        arg.Parent = file;
        ParentCheckResult r = OnLargeStack(() => ParentChecker.Check(file));
        Assert.Equal(1, r.ViolationCount);
        ParentViolation v = r.Violations[0];
        Assert.Equal("child", v.Reason);
        Assert.Same(arg, v.Node);
        Assert.Same(call, v.Expected);
        Assert.Same(file, v.Actual);
        var sb = new StringBuilder();
        r.WriteDump(sb);
        Assert.Equal($"parents {r.Nodes} 0 0 0 1\n  child Identifier 12 14 0 parent=SourceFile 0 16 0 expected=CallExpression 7 15 0\n", sb.ToString());
    }

    [Fact]
    public void WrongJSDocParentIsReported()
    {
        SourceFile file = Parse("/a.js", "/** @param {string} s */\nfunction f(s) {}");
        Node fn = file.Statements.Nodes[0];
        Node jsdoc = fn.JSDoc(file)[0];
        jsdoc.Parent = file;
        ParentCheckResult r = OnLargeStack(() => ParentChecker.Check(file));
        Assert.Equal(1, r.ViolationCount);
        Assert.Equal("jsdoc", r.Violations[0].Reason);
        Assert.Same(fn, r.Violations[0].Expected);
    }

    [Fact]
    public void SharedNodeIsReported()
    {
        SourceFile file = Parse("/a.ts", "f(a, b);");
        Node call = file.Statements.Nodes[0].Expression();
        Node[] args = call.Arguments();
        args[1] = args[0];
        ParentCheckResult r = OnLargeStack(() => ParentChecker.Check(file));
        Assert.Equal(1, r.ViolationCount);
        Assert.Equal("twice", r.Violations[0].Reason);
    }

    // ---------------------------------------------------------------------------
    // Corpus cases (the units of a test file, split on its @filename directives) and the parser fixtures.

    public static IEnumerable<object[]> CorpusCases() =>
    [
        ["conformance/jsdoc/jsdocParamTagTypeLiteral.ts"],
        ["conformance/jsdoc/typedefOnStatements.ts"],
        ["conformance/jsdoc/jsdocVariadicInOverload.ts"],
        ["conformance/jsdoc/jsdocTemplateTagDefault.ts"],
        ["conformance/jsdoc/templateInsideCallback.ts"],
        ["conformance/jsdoc/typedefTagWrapping.ts"],
        ["conformance/jsdoc/callbackTag2.ts"],
        ["conformance/jsdoc/overloadTag1.ts"],
        ["conformance/jsdoc/jsdocLinkTag3.ts"],
        ["compiler/jsDocTypedefTagNamespace.ts"],
        ["compiler/topLevelAwaitReparseWithTypedef.ts"],
        ["compiler/errorSpanForUnclosedJsxTag.tsx"],
    ];

    private static readonly Regex s_fileName = new(@"^\s*//\s*@filename\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A unit per @filename directive; text before the first one (other than directives) is a unit named after the
    // test file, as is the whole text of a test without @filename.
    private static List<(string Name, string Text)> SplitUnits(string testFile, string text)
    {
        var units = new List<(string, string)>();
        string name = "/" + Path.GetFileName(testFile);
        var sb = new StringBuilder();
        bool named = false;
        void Flush()
        {
            if (named || !IsOnlyDirectives(sb.ToString())) units.Add((name, sb.ToString()));
        }
        foreach (string line in text.Split('\n'))
        {
            Match m = s_fileName.Match(line);
            if (!m.Success)
            {
                sb.Append(line).Append('\n');
                continue;
            }
            Flush();
            name = "/" + m.Groups[1].Value.TrimStart('/');
            named = true;
            sb.Clear();
        }
        Flush();
        return units;
    }

    private static bool IsOnlyDirectives(string text)
    {
        foreach (string line in text.Split('\n'))
        {
            string t = line.Trim();
            if (t.Length > 0 && !t.StartsWith("// @", StringComparison.Ordinal)) return false;
        }
        return true;
    }

    [Theory]
    [MemberData(nameof(CorpusCases))]
    public void CorpusCaseHasNoViolations(string relativePath)
    {
        string? root = ReferencePaths.TypeScriptRoot();
        string? path = root is null ? null : Path.Combine(root, "tsc", "testdata", "tests", "cases", relativePath);
        if (path is null || !File.Exists(path)) Assert.Skip("reference test case " + relativePath + " not found");
        int jsdoc = 0;
        foreach ((string name, string text) in SplitUnits(relativePath, File.ReadAllText(path)))
        {
            string ext = TsPathUtil.TryGetExtensionFromPath(name);
            if (ext is not (".ts" or ".tsx" or ".js" or ".jsx" or ".mts" or ".cts" or ".mjs" or ".cjs" or ".d.ts")) continue;
            ParentCheckResult r = Check(name, text);
            AssertClean(relativePath + " " + name, r);
            jsdoc += r.JSDocNodes;
        }
        Assert.True(relativePath.EndsWith(".tsx", StringComparison.Ordinal) || jsdoc > 0, "expected JSDoc nodes in " + relativePath);
    }

    [Theory]
    [MemberData(nameof(ParserTests.FuzzSeedFixtures), MemberType = typeof(ParserTests))]
    public void FixtureHasNoViolations(string relativePath)
    {
        string root = ReferencePaths.TypeScriptRoot()!;
        string ext = TsPathUtil.TryGetExtensionFromPath(relativePath);
        bool supported = false;
        foreach (string[] group in TsPathUtil.AllSupportedExtensionsWithJson)
        {
            if (Array.IndexOf(group, ext) >= 0) supported = true;
        }
        if (!supported) Assert.Skip("unsupported extension " + ext);
        string text = File.ReadAllText(Path.Combine(root, "tsc", "testdata", "fixtures", relativePath));
        AssertClean(relativePath, Check("/index" + ext, text));
    }
}

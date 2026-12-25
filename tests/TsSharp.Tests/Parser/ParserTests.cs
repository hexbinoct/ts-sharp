// Ported from TypeScript v7.1.2: tsc/internal/parser/parser_test.go (+ tsc/internal/testutil/parsetestutil)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// BenchmarkParse lives in the benchmarks project. FuzzParser is ported as its seed corpus over tsc/testdata/fixtures
// (every parsable fixture must parse without throwing); the test-case seeds (every unit of
// tests/cases/{compiler,conformance}) are parsed by `TsSharp.Baselines dump`, whose output is diffed against the Go
// oracle (docs/ORACLE.md).
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Parsing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Parsing;

/// <summary>Go: package parsetestutil.</summary>
internal static class ParseTestUtil
{
    internal static SourceFileParseOptions Options(string fileName, bool force = false)
    {
        var rooted = TsPathUtil.RootedFilePathFromNormalized(fileName);
        return new SourceFileParseOptions
        {
            FileName = rooted,
            PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseSensitive, (RootedPath)rooted),
            ExternalModuleIndicatorOptions = new ExternalModuleIndicatorOptions { Force = force },
        };
    }

    internal static SourceFile Parse(string fileName, string text) =>
        ParserUtil.ParseSourceFile(Options(fileName), text, CoreUtil.GetScriptKindFromFileName(TsPathUtil.RootedFilePathFromNormalized(fileName)));

    /// <summary>Simplifies parsing an input string into a SourceFile for testing purposes.</summary>
    internal static SourceFile ParseTypeScript(string text, bool jsx) => Parse(jsx ? "/main.tsx" : "/main.ts", text);

    /// <summary>C#-only: every node below <paramref name="root"/> (preorder, ForEachChild) matching <paramref name="match"/>.</summary>
    internal static List<Node> FindAll(Node root, Func<Node, bool> match)
    {
        var result = new List<Node>();
        bool Visit(Node n)
        {
            if (match(n))
            {
                result.Add(n);
            }
            n.ForEachChild(Visit);
            return false;
        }
        root.ForEachChild(Visit);
        return result;
    }

    /// <summary>C#-only: the first node below <paramref name="root"/> matching <paramref name="match"/>.</summary>
    internal static Node Find(Node root, Func<Node, bool> match)
    {
        var all = FindAll(root, match);
        Assert.NotEmpty(all);
        return all[0];
    }

    /// <summary>C#-only: the first identifier below <paramref name="root"/> with the given text.</summary>
    internal static Node FindIdentifier(Node root, string text) =>
        Find(root, n => n.Kind == Kind.Identifier && n.Text() == text);

    /// <summary>Asserts that the given file has no parse diagnostics.</summary>
    internal static void CheckDiagnostics(SourceFile file)
    {
        var diagnostics = file.Diagnostics();
        if (diagnostics != null && diagnostics.Length > 0)
        {
            var b = new StringBuilder();
            foreach (var d in diagnostics)
            {
                b.Append("TS").Append(d.Code()).Append(" at ").Append(d.Pos()).Append(": ").Append(d.MessageText()).Append('\n');
            }
            Assert.Fail(b.ToString());
        }
    }
}

public class ParserTests
{
    private static Node[] Statements(SourceFile file) => file.Statements.Nodes;

    public static IEnumerable<object[]> FuzzSeedFixtures()
    {
        var root = ReferencePaths.TypeScriptRoot();
        var dir = root is null ? null : Path.Combine(root, "tsc", "testdata", "fixtures");
        if (dir is null || !Directory.Exists(dir))
        {
            yield break;
        }
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var path in files)
        {
            if (TsPathUtil.TryGetExtensionFromPath(path) != "")
            {
                yield return [Path.GetRelativePath(dir, path).Replace('\\', '/')];
            }
        }
    }

    /// <summary>Go: FuzzParser, run over its fixture seeds (with both module-indicator flags false).</summary>
    [Theory]
    [MemberData(nameof(FuzzSeedFixtures))]
    public void FuzzParserFixtureSeeds(string relativePath)
    {
        var root = ReferencePaths.TypeScriptRoot();
        var text = File.ReadAllText(Path.Combine(root, "tsc", "testdata", "fixtures", relativePath));
        var extension = TsPathUtil.TryGetExtensionFromPath(relativePath);
        var supported = false;
        foreach (var group in TsPathUtil.AllSupportedExtensionsWithJson)
        {
            if (Array.IndexOf(group, extension) >= 0)
            {
                supported = true;
            }
        }
        if (!supported)
        {
            Assert.Skip("unsupported extension " + extension);
        }
        var fileName = TsPathUtil.RootedFilePathFromNormalized("/index" + extension);
        var opts = new SourceFileParseOptions
        {
            FileName = fileName,
            PathKey = TsPathUtil.PathKeyFromCanonical(fileName.AsString()),
        };
        var file = ParserUtil.ParseSourceFile(opts, text, CoreUtil.GetScriptKindFromFileName(fileName));
        Assert.NotNull(file);
    }

    [Fact]
    public void HeritageClauseElementKinds()
    {
        var sourceText = @"
class C extends Base<number> implements Contract<string> {}
interface I extends Parent<boolean> {}
interface Invalid implements Recovery {}
interface MissingExtends extends A. {}
class MissingImplements implements B. {}
";
        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.ts"), sourceText, ScriptKind.TS);

        var classDecl = Statements(file)[0].AsClassDeclaration();
        Assert.Equal(Kind.ExpressionWithTypeArguments, classDecl.HeritageClauses.Nodes[0].AsHeritageClause().Types.Nodes[0].Kind);
        Assert.Equal(Kind.TypeReference, classDecl.HeritageClauses.Nodes[1].AsHeritageClause().Types.Nodes[0].Kind);

        var interfaceDecl = Statements(file)[1].AsInterfaceDeclaration();
        Assert.Equal(Kind.TypeReference, interfaceDecl.HeritageClauses.Nodes[0].AsHeritageClause().Types.Nodes[0].Kind);

        var invalidInterfaceDecl = Statements(file)[2].AsInterfaceDeclaration();
        Assert.Equal(Kind.ExpressionWithTypeArguments, invalidInterfaceDecl.HeritageClauses.Nodes[0].AsHeritageClause().Types.Nodes[0].Kind);

        var missingExtendsDecl = Statements(file)[3].AsInterfaceDeclaration();
        Assert.Equal(Kind.ExpressionWithTypeArguments, missingExtendsDecl.HeritageClauses.Nodes[0].AsHeritageClause().Types.Nodes[0].Kind);

        var missingImplementsDecl = Statements(file)[4].AsClassDeclaration();
        Assert.Equal(Kind.ExpressionWithTypeArguments, missingImplementsDecl.HeritageClauses.Nodes[0].AsHeritageClause().Types.Nodes[0].Kind);
    }

    public static TheoryData<string, string, Kind, string, bool> StaticSourcePhaseImportCases() => new()
    {
        { "source phase", "import source a from \"./a.wasm\";", Kind.SourceKeyword, "a", false },
        { "source phase with import attributes", "import source a from \"./a.wasm\" with { type: \"webassembly\" };", Kind.SourceKeyword, "a", true },
        { "from as source phase binding", "import source from from \"./module.js\";", Kind.SourceKeyword, "from", false },
        { "source as ordinary default binding", "import source from \"./module.js\";", Kind.Unknown, "source", false },
        { "source as ordinary default binding with named imports", "import source, { value } from \"./module.js\";", Kind.Unknown, "source", false },
        { "escaped source as ordinary default binding", "import s\\u006furce from \"./module.js\";", Kind.Unknown, "source", false },
        { "escaped defer as ordinary default binding", "import d\\u0065fer from \"./module.js\";", Kind.Unknown, "defer", false },
    };

    [Theory]
    [MemberData(nameof(StaticSourcePhaseImportCases))]
    public void ParseStaticSourcePhaseImport(string name, string source, Kind phaseModifier, string bindingName, bool hasAttributes)
    {
        _ = name;
        var file = ParseTestUtil.ParseTypeScript(source, false);
        ParseTestUtil.CheckDiagnostics(file);
        Assert.Single(Statements(file));

        var statement = Statements(file)[0];
        Assert.True(AstUtil.IsImportDeclaration(statement));

        var declaration = statement.AsImportDeclaration();
        Assert.NotNull(declaration.ImportClause);

        var clause = declaration.ImportClause.AsImportClause();
        Assert.Equal(phaseModifier, clause.PhaseModifier);
        Assert.NotNull(clause.Name());
        Assert.Equal(bindingName, clause.Name().Text());
        Assert.Equal(hasAttributes, declaration.Attributes != null);
    }

    [Fact]
    public void ParseSourceAsImportEqualsBinding()
    {
        var file = ParseTestUtil.ParseTypeScript("import source = require(\"./module.js\");", false);
        ParseTestUtil.CheckDiagnostics(file);
        Assert.Single(Statements(file));

        var statement = Statements(file)[0];
        Assert.True(AstUtil.IsImportEqualsDeclaration(statement));

        Assert.Equal("source", statement.Name().Text());
    }

    [Theory]
    [InlineData("import source \"./a.js\";", false, false)]
    [InlineData("import source * as a from \"./a.js\";", false, true)]
    [InlineData("import source { a } from \"./a.js\";", false, true)]
    [InlineData("import source a, { b } from \"./a.js\";", true, true)]
    public void ParseInvalidStaticSourcePhaseImports(string source, bool hasName, bool hasNamedBindings)
    {
        var file = ParseTestUtil.ParseTypeScript(source, false);
        ParseTestUtil.CheckDiagnostics(file);
        Assert.Single(Statements(file));

        var statement = Statements(file)[0];
        Assert.True(AstUtil.IsImportDeclaration(statement));

        var declaration = statement.AsImportDeclaration();
        Assert.NotNull(declaration.ImportClause);

        var clause = declaration.ImportClause.AsImportClause();
        Assert.Equal(Kind.SourceKeyword, clause.PhaseModifier);
        Assert.Equal(hasName, clause.Name() != null);
        Assert.Equal(hasNamedBindings, clause.NamedBindings != null);
    }

    [Fact]
    public void ParseDynamicSourcePhaseImport()
    {
        var file = ParseTestUtil.ParseTypeScript("import.source(\"./a.wasm\", { with: { type: \"webassembly\" } });", false);
        ParseTestUtil.CheckDiagnostics(file);
        Assert.Single(Statements(file));

        var statement = Statements(file)[0];
        Assert.True(AstUtil.IsExpressionStatement(statement));

        var call = statement.AsExpressionStatement().Expression;
        Assert.True(AstUtil.IsCallExpression(call));
        Assert.True(AstUtil.IsImportCall(call));
        Assert.True((call.SubtreeFacts() & SubtreeFacts.SubtreeContainsDynamicImport) != 0);

        var metaProperty = call.Expression();
        Assert.True(AstUtil.IsMetaProperty(metaProperty));
        Assert.Equal(Kind.ImportKeyword, metaProperty.AsMetaProperty().KeywordToken);
        Assert.Equal("source", metaProperty.Text());
        Assert.Equal(2, call.Arguments().Length);
        Assert.True((file.Flags & NodeFlags.PossiblyContainsDynamicImport) != 0);
        Assert.False((file.Flags & NodeFlags.PossiblyContainsImportMeta) != 0);
        Assert.Null(file.ExternalModuleIndicator);
    }

    [Theory]
    [InlineData("import.d\\u0065fer(\"./a.js\");", "defer")]
    [InlineData("import.s\\u006furce(\"./a.wasm\");", "source")]
    public void ParseEscapedDynamicImportPhase(string source, string phaseName)
    {
        var file = ParseTestUtil.ParseTypeScript(source, false);
        Assert.Single(file.Diagnostics());
        Assert.Equal(Diagnostics.Keywords_cannot_contain_escape_characters.Code(), file.Diagnostics()[0].Code());
        Assert.Single(Statements(file));

        var statement = Statements(file)[0];
        Assert.True(AstUtil.IsExpressionStatement(statement));

        var call = statement.AsExpressionStatement().Expression;
        Assert.True(AstUtil.IsCallExpression(call));
        Assert.True(AstUtil.IsImportCall(call));

        var metaProperty = call.Expression();
        Assert.True(AstUtil.IsMetaProperty(metaProperty));
        Assert.Equal(phaseName, metaProperty.Text());
        Assert.True((file.Flags & NodeFlags.PossiblyContainsDynamicImport) != 0);
        Assert.False((file.Flags & NodeFlags.PossiblyContainsImportMeta) != 0);
    }

    public static TheoryData<string, string, Kind> InlineLinkCases()
    {
        var data = new TheoryData<string, string, Kind>();
        foreach (var tag in new[] { "throws", "returns", "param value" })
        {
            data.Add(tag, "link", Kind.JSDocLink);
            data.Add(tag, "linkcode", Kind.JSDocLinkCode);
            data.Add(tag, "linkplain", Kind.JSDocLinkPlain);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(InlineLinkCases))]
    public void JSDocInlineLinksInOptionalTypePositions(string tag, string linkName, Kind linkKind)
    {
        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.ts"), "/** @" + tag + " {@" + linkName + " C} */\nfunction f(value) {}", ScriptKind.TS);
        var jsDocs = Statements(file)[0].JSDoc(file);
        Assert.Single(jsDocs);
        var tags = jsDocs[0].AsJSDoc().Tags.Nodes;
        Assert.Single(tags.ToArray());
        Assert.Null(tags[0].TypeExpression());
        var comments = tags[0].CommentList();
        Assert.NotNull(comments);
        var links = new List<Node>();
        foreach (var c in comments.Nodes)
        {
            if (AstUtil.IsJSDocLinkLike(c))
            {
                links.Add(c);
            }
        }
        Assert.Single(links);
        Assert.Equal(linkKind, links[0].Kind);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("returns")]
    [InlineData("param value")]
    public void JSDocTypesInOptionalTypePositions(string tag)
    {
        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.ts"), "/** @" + tag + " {C} description */\nfunction f(value) {}", ScriptKind.TS);
        var jsDocs = Statements(file)[0].JSDoc(file);
        Assert.Single(jsDocs);
        var tags = jsDocs[0].AsJSDoc().Tags.Nodes;
        Assert.Single(tags.ToArray());
        var typeExpression = tags[0].TypeExpression();
        Assert.NotNull(typeExpression);
        Assert.Equal("C", ScannerUtil.GetTextOfNode(typeExpression.Type()));
    }

    [Fact]
    public void JSDocImportTypeParentChain()
    {
        var sourceText = """
            test("", async function () {
              ;(/** @type {typeof import("a")} */ ({}))
            })

            test("", async function () {
              ;(/** @type {typeof import("a")} */ a)
            })

            test("", async function () {
              (/** @type {typeof import("a")} */ ({}))
              ;(/** @type {typeof import("a")} */ ({}))
            })

            test("", async function () {
              (/** @type {typeof import("a")} */ a)
              ;(/** @type {typeof import("a")} */ a)
            })

            test("", async function () {
              (/** @type {typeof import("a")} */ ({}))
              ;(/** @type {typeof import("a")} */ ({}))
            })

            """.Replace("\r\n", "\n");

        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.js"), sourceText, ScriptKind.JS);

        for (var i = 1; i < file.ReparsedClones.Count; i++)
        {
            Node a = file.ReparsedClones[i - 1], b = file.ReparsedClones[i];
            Assert.False(a.Pos() == b.Pos() && a.End() == b.End() && a.Kind == b.Kind,
                $"duplicate ReparsedClones at [{i - 1}] and [{i}]: {a.Kind.String()} pos={a.Pos()} end={a.End()}");
        }

        foreach (var imp in file.Imports())
        {
            var reparsed = AstUtil.GetReparsedNodeForNode(imp);
            Assert.True(AstUtil.GetSourceFileOfNode(reparsed) != null, $"reparsed import at pos={imp.Pos()} has broken parent chain");
        }
    }

    [Fact]
    public void JSDocTypeSourceSurvivesReparse()
    {
        var sourceText = "/**\n * @typedef {(\n *   \"a\" |\n *   \"b\"\n * )[]} T\n */\nconst value = 0;";

        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.js"), sourceText, ScriptKind.JS);
        Node typeAlias = null;
        foreach (var statement in Statements(file))
        {
            if (AstUtil.IsJSTypeAliasDeclaration(statement))
            {
                typeAlias = statement;
                break;
            }
        }
        Assert.NotNull(typeAlias);

        var jsDocs = typeAlias.JSDoc(file);
        Assert.Single(jsDocs);
        Assert.NotNull(jsDocs[0].AsJSDoc().Tags);
        Assert.Single(jsDocs[0].AsJSDoc().Tags.Nodes.ToArray());

        var typeExpression = jsDocs[0].AsJSDoc().Tags.Nodes[0].TypeExpression();
        Assert.NotNull(typeExpression);

        var expected = string.Join(NewLineKind.LF.GetNewLineCharacter(), "(", "\"a\" |", "\"b\"", ")[]");
        Assert.Equal(expected, ScannerUtil.GetTextOfNode(typeExpression.Type())); // original
        Assert.Equal(expected, ScannerUtil.GetTextOfNode(typeAlias.Type())); // reparsed
    }

    [Fact]
    public void JSDocTypeSourcePropagatesToConstructedReparse()
    {
        var sourceText = "/**\n * @param {{\n *   value: string\n * }} options\n */\nfunction foo(options) {}";

        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.js"), sourceText, ScriptKind.JS);
        var function = Statements(file)[0];
        Assert.True(AstUtil.IsFunctionDeclaration(function));
        Assert.Single(function.Parameters().ToArray());

        var typeNode = function.Parameters()[0].Type();
        Assert.NotNull(typeNode);
        Assert.True((typeNode.Flags & NodeFlags.Reparsed) != 0);

        var expected = string.Join(NewLineKind.LF.GetNewLineCharacter(), "{", "value: string", "}");
        Assert.Equal(expected, ScannerUtil.GetTextOfNode(typeNode));
        Assert.Equal(sourceText.IndexOf("{{", StringComparison.Ordinal) + 1, ScannerUtil.GetTokenPosOfNode(typeNode, file, false /*includeJSDoc*/));
    }

    public static TheoryData<string, string, string, bool> AugmentsHeritageCases() => new()
    {
        { "identifier", "A", "A", true },
        { "dotted name", "ns.A", "ns.A", true },
        { "call", "A.extend()", "A", true },
        { "mixin", "mixin(A)", "A", true },
        { "element access", "ns[\"A\"]", "A", true },
        { "conditional", "(cond ? A : A)", "A", true },
        { "parenthesized name", "(A)", "A", true },
        { "null", "null", "A", false },
        { "mismatched identifier", "A", "Other", false },
        { "mismatched dotted name", "ns.A", "ns.Other", false },
    };

    [Theory]
    [MemberData(nameof(AugmentsHeritageCases))]
    public void JSDocAugmentsHeritage(string name, string expression, string tagName, bool augments)
    {
        _ = name;
        var sourceText = "/** @extends {" + tagName + "<string>} */\nclass B extends " + expression + " {}";
        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.js"), sourceText, ScriptKind.JS);
        ParseTestUtil.CheckDiagnostics(file);
        Assert.Single(Statements(file));
        var classB = Statements(file)[0];
        Assert.True(AstUtil.IsClassDeclaration(classB));

        var baseType = AstUtil.GetClassExtendsHeritageElement(classB);
        Assert.NotNull(baseType);
        Assert.Equal(expression, ScannerUtil.GetTextOfNode(baseType.Expression()));

        var jsDocs = classB.JSDoc(file);
        Assert.Single(jsDocs);
        var tags = jsDocs[0].AsJSDoc().Tags;
        Assert.NotNull(tags);
        Assert.Single(tags.Nodes.ToArray());
        var tag = tags.Nodes[0];
        Assert.True(AstUtil.IsJSDocAugmentsTag(tag));
        var sourceTypeArguments = tag.ClassName().TypeArguments();
        Assert.Single(sourceTypeArguments.ToArray());

        var typeArguments = baseType.TypeArguments();
        if (augments)
        {
            Assert.Single(typeArguments.ToArray());
            var typeArgument = typeArguments[0];
            Assert.Equal(Kind.StringKeyword, typeArgument.Kind);
            Assert.True((typeArgument.Flags & NodeFlags.Reparsed) != 0);
            Assert.Same(baseType, typeArgument.Parent);
            Assert.Equal("string", ScannerUtil.GetTextOfNode(typeArgument));
            Assert.Same(typeArgument, AstUtil.GetReparsedNodeForNode(sourceTypeArguments[0]));
        }
        else
        {
            Assert.True(typeArguments == null || typeArguments.Length == 0);
            Assert.Same(sourceTypeArguments[0], AstUtil.GetReparsedNodeForNode(sourceTypeArguments[0]));
        }
    }

    [Fact]
    public void SourceFilePositionMapWithNonASCIIStringLiteral()
    {
        var sourceText = "const x = \"\u2500\";\n\nnamespace N {\n  export const y = x;\n}\n";

        var file = ParserUtil.ParseSourceFile(ParseTestUtil.Options("/index.ts"), sourceText, ScriptKind.TS);

        var positionMap = file.GetPositionMap();
        Assert.False(positionMap.IsAsciiOnly());
        // UTF16: Go measures in UTF-8 bytes; "\u2500" is 3 bytes and 1 UTF-16 unit.
        var utf8Len = Encoding.UTF8.GetByteCount(sourceText);
        var afterBoxDrawingCharacter = Encoding.UTF8.GetByteCount(sourceText.AsSpan(0, sourceText.IndexOf('\u2500') + 1));
        Assert.Equal(afterBoxDrawingCharacter - 2, positionMap.UTF8ToUTF16(afterBoxDrawingCharacter));
        Assert.Equal(utf8Len - 2, positionMap.UTF8ToUTF16(utf8Len));
    }

    public static TheoryData<string, string, bool> CommonJSModuleIndicatorCases() => new()
    {
        { "/a.js", "const x = require(\"x\");", true },
        { "/a.js", "module.exports = {};", true },
        { "/a.js", "exports.x = 1;", true },
        { "/a.js", "module.exports.x = 1;", true },
        { "/a.js", "Object.defineProperty(exports, \"x\", { value: 1 });", true },
        { "/a.js", "function f() { exports.x = 1; }", true },
        { "/a.js", "var x = 1; foo(x);", false },
        { "/a.js", "/** @type {{ [require(\"x\")]: number }} */ var x;", true },
        { "/a.js", "/** @param {number} [x=require(\"x\")] */ function f(x) {}", false },
        { "/a.js", "/**\n * @type {{ [require('x')]: () => void }}\n * @type {() => void}\n */\nfunction f() {}", false },
        { "/a.js", "/**\n * @type {{ [require('x')]: number }}\n * @type {number}\n */\nthis.x = 1;", false },
        { "/a.js", "/**\n * @template {{ [require('x')]: number }} T\n * @typedef\n */\nfunction f() {}", false },
        { "/a.js", "exports.x = 1; export {};", false },
        { "/a.js", "export const y = require(\"x\");", false },
        { "/a.js", "/** @satisfies {any} */ module.exports = exports;", true },
        { "/a.js", "await / import.meta / 1;\nawait / require('x') / 1;", false },
        { "/a.js", "await / 1 ; export {}; / ; require('x');", true },
        { "/a.cjs", "exports.x = 1;", true },
        { "/a.cjs", "await / 1 ; export {}; / ; require('x');", true },
        { "/a.mjs", "await /require(\"x\")/;", false },
        { "/a.ts", "exports.x = 1; const y = require(\"x\");", false },
    };

    [Theory]
    [MemberData(nameof(CommonJSModuleIndicatorCases))]
    public void CommonJSModuleIndicator(string fileName, string source, bool expected)
    {
        var rooted = TsPathUtil.RootedFilePathFromNormalized(fileName);
        var opts = ParseTestUtil.Options(fileName, force: rooted.ExtensionIsOneOf([TsPathUtil.ExtensionCjs, TsPathUtil.ExtensionMjs]));
        var file = ParserUtil.ParseSourceFile(opts, source, CoreUtil.GetScriptKindFromFileName(rooted));
        Assert.Equal(expected, file.CommonJSModuleIndicator != null);
    }

    // ── C#-only regression tests ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// parseJSDocComment narrows the scanner (SetText) and rewinds it afterwards; comment directives collected before
    /// an eagerly parsed JSDoc comment (JS files) must survive the rewind, like the slice header Go restores.
    /// </summary>
    [Theory]
    [InlineData("/a.js")]
    [InlineData("/a.ts")]
    public void CommentDirectivesSurviveJSDocParsing(string fileName)
    {
        var source = "// @ts-ignore\nlet a = 1;\n/** @type {number} @see x */\nlet b = 2;\n// @ts-expect-error\nlet c = 3;\n";
        var file = ParseTestUtil.Parse(fileName, source);
        var directives = file.CommentDirectives;
        Assert.NotNull(directives);
        Assert.Equal(2, directives.Count);
        Assert.Equal(CommentDirectiveKind.Ignore, directives[0].Kind);
        Assert.Equal(CommentDirectiveKind.ExpectError, directives[1].Kind);
        Assert.Equal(0, directives[0].Loc.Pos);
    }

    /// <summary>The JSDoc scanner window: a JSDoc type must not see the text after the comment's closing <c>*/</c>.</summary>
    [Fact]
    public void JSDocScannerWindowStopsAtCommentEnd()
    {
        var file = ParseTestUtil.Parse("/a.js", "/** @type {string */ var x = \"}\";");
        var declaration = Statements(file)[0].AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes[0];
        Assert.NotNull(declaration.Type());
        Assert.Equal(Kind.StringKeyword, declaration.Type().Kind);
        Assert.Equal("\"}\"", ScannerUtil.GetTextOfNode(declaration.Initializer()));
    }

    /// <summary>The cached per-thread parser is reused; a second parse must not see state from the first.</summary>
    [Fact]
    public void ParserReuseDoesNotLeakJSDocState()
    {
        var first = ParseTestUtil.Parse("/a.js", "/**\n * hello\n * @param {number} x the x\n */\nfunction f(x) {}");
        var second = ParseTestUtil.Parse("/b.js", "/** world */\nfunction g() {}");
        var jsDoc = Statements(second)[0].JSDoc(second);
        Assert.Single(jsDoc);
        Assert.Null(jsDoc[0].AsJSDoc().Tags);
        Assert.Single(Statements(first)[0].JSDoc(first));
    }
}

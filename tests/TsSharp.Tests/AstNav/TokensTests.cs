// Ported from TypeScript v7.1.2: tsc/internal/astnav/tokens_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Every astnav entry point needs a parsed SourceFile and the scanner, so these tests are skipped until the parser and
// scanner lanes land: then replace the body of ParseSourceFile with the real parser call and drop the Skip arguments.
// The "baseline" (TS-vs-Go via Node.js) subtests of the Go file are not ported; the "go baseline json" subtests are,
// comparing against tsc/testdata/baselines/reference/astnav/*.baseline.json (mapCode.ts is ASCII, so UTF-8 and UTF-16
// positions coincide).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.AstNav;

[Trait("NeedsParser", "true")]
public class TokensTests
{
    private const string NeedsParser = "needs parser";

    /// <summary>Go: parser.ParseSourceFile(ast.SourceFileParseOptions{FileName, PathKey}, text, scriptKind).</summary>
    internal static SourceFile ParseSourceFile(string fileName, string text, ScriptKind scriptKind)
    {
        _ = fileName;
        _ = text;
        _ = scriptKind;
        // port: replace with TsSharp.Parser.ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = ..., PathKey = ... }, text, scriptKind)
        throw new NotImplementedException("port: parser/parser.go:ParseSourceFile");
    }

    private static string? MapCodeFixture()
    {
        var root = ReferencePaths.TypeScriptRoot();
        var path = root is null ? null : Path.Combine(root, "tsc", "testdata", "fixtures", "services", "mapCode.ts");
        if (path is null || !File.Exists(path))
        {
            Assert.Skip("reference fixture tsc/testdata/fixtures/services/mapCode.ts not found");
        }
        return path;
    }

    private sealed record TokenInfo(string Kind, int Pos, int End);

    private static TokenInfo? ToTokenInfo(Node? node)
    {
        if (node is null)
        {
            return null;
        }
        var kind = node.Kind.String();
        var idx = kind.IndexOf("Kind", StringComparison.Ordinal);
        if (idx >= 0)
        {
            kind = kind.Remove(idx, 4);
        }
        if (kind == "EndOfFile")
        {
            kind = "EndOfFileToken";
        }
        return new TokenInfo(kind, node.Pos(), node.End());
    }

    private struct TokenRun
    {
        public int StartPos, EndPos, NodePos, NodeEnd;
        public string Kind;
    }

    /// <summary>Go: baselineGoTokensJSON.</summary>
    private static void BaselineGoTokensJson(string testName, Func<SourceFile, int, TokenInfo?> getGoToken)
    {
        var fileName = MapCodeFixture()!;
        var fileText = File.ReadAllText(fileName);
        var file = ParseSourceFile("/file.ts", fileText, ScriptKind.TS);

        var maxPos = fileText.Length;
        var runs = new List<TokenRun>();
        TokenRun? current = null;
        for (var pos = 0; pos < maxPos; pos++)
        {
            var token = getGoToken(file, pos);
            if (current is { } c && token is not null && c.Kind == token.Kind && c.NodePos == token.Pos && c.NodeEnd == token.End)
            {
                c.EndPos = pos;
                current = c;
            }
            else
            {
                if (current is { } prev)
                {
                    runs.Add(prev);
                }
                current = token is null ? null : new TokenRun { StartPos = pos, EndPos = pos, Kind = token.Kind, NodePos = token.Pos, NodeEnd = token.End };
            }
        }
        if (current is { } last)
        {
            runs.Add(last);
        }

        // Go: core.StringifyJson(runs, "", "  ") (encoding/json MarshalIndent).
        var sb = new StringBuilder();
        if (runs.Count == 0)
        {
            sb.Append("null");
        }
        else
        {
            sb.Append("[\n");
            for (var i = 0; i < runs.Count; i++)
            {
                var r = runs[i];
                sb.Append("  {\n");
                sb.Append("    \"startPos\": ").Append(r.StartPos).Append(",\n");
                sb.Append("    \"endPos\": ").Append(r.EndPos).Append(",\n");
                sb.Append("    \"kind\": \"").Append(r.Kind).Append("\",\n");
                sb.Append("    \"nodePos\": ").Append(r.NodePos).Append(",\n");
                sb.Append("    \"nodeEnd\": ").Append(r.NodeEnd).Append('\n');
                sb.Append(i == runs.Count - 1 ? "  }\n" : "  },\n");
            }
            sb.Append(']');
        }

        var root = ReferencePaths.TypeScriptRoot()!;
        var reference = File.ReadAllText(Path.Combine(root, "tsc", "testdata", "baselines", "reference", "astnav",
            $"{testName}.{Path.GetFileName(fileName)}.baseline.json"));
        Assert.Equal(reference.Replace("\r\n", "\n").TrimEnd('\n'), sb.ToString());
    }

    // TestGetTokenAtPosition

    [Fact(Skip = NeedsParser)]
    public void GetTokenAtPosition_GoBaselineJson() =>
        BaselineGoTokensJson("GetTokenAtPosition", static (file, pos) => ToTokenInfo(AstNavUtil.GetTokenAtPosition(file, pos)));

    [Fact(Skip = NeedsParser)]
    public void GetTokenAtPosition_JSDocTypeAssertion()
    {
        var fileText = "function foo(x) {\n    const s = /**@type {string}*/(x)\n}";
        var file = ParseSourceFile("/test.js", fileText, ScriptKind.JS);

        // Position of 'x' inside the parenthesized expression (position 52)
        var position = 52;

        // This should not panic - it previously panicked with:
        // "did not expect KindParenthesizedExpression to have KindIdentifier in its trivia"
        var token = AstNavUtil.GetTouchingPropertyName(file, position);
        Assert.NotNull(token);

        // The function may return either the identifier itself or the containing
        // parenthesized expression, depending on how the AST is structured
        Assert.True(token.Kind == Kind.Identifier || token.Kind == Kind.ParenthesizedExpression,
            $"Expected identifier or parenthesized expression, got {token.Kind.String()}");
    }

    [Fact(Skip = NeedsParser)]
    public void GetTokenAtPosition_JSDocTypeAssertionWithComment()
    {
        // Exact code from the issue report
        var fileText = "function foo(x) {\n    const s = /**@type {string}*/(x)  // Go-to-definition on x causes panic\n}";
        var file = ParseSourceFile("/test.js", fileText, ScriptKind.JS);

        // Find position of 'x' in the type assertion
        var xPos = 52; // Position of 'x' in (x)

        // This should not panic
        var token = AstNavUtil.GetTouchingPropertyName(file, xPos);
        Assert.NotNull(token);
    }

    [Fact(Skip = NeedsParser)]
    public void GetTokenAtPosition_PointerEquality()
    {
        var fileText = "\n\t\t\tfunction foo() {\n\t\t\t\treturn 0;\n\t\t\t}\n\t\t";
        var file = ParseSourceFile("/file.ts", fileText, ScriptKind.TS);
        Assert.Same(AstNavUtil.GetTokenAtPosition(file, 0), AstNavUtil.GetTokenAtPosition(file, 0));
    }

    // TestGetTouchingPropertyName

    [Fact(Skip = NeedsParser)]
    public void GetTouchingPropertyName_GoBaselineJson() =>
        BaselineGoTokensJson("GetTouchingPropertyName", static (file, pos) => ToTokenInfo(AstNavUtil.GetTouchingPropertyName(file, pos)));

    // TestFindPrecedingToken

    [Fact(Skip = NeedsParser)]
    public void FindPrecedingToken_GoBaselineJson() =>
        BaselineGoTokensJson("FindPrecedingToken", static (file, pos) => ToTokenInfo(AstNavUtil.FindPrecedingToken(file, pos)));

    // TestFindNextToken

    [Fact(Skip = NeedsParser)]
    public void FindNextToken_GoBaselineJson() =>
        BaselineGoTokensJson("FindNextToken", static (file, pos) =>
        {
            // FindNextToken panics (like Go's assert) when the scanner finds trivia between
            // previousToken.End() and the next syntactic token. Catch those to avoid crashing
            // the baseline generator; those positions will be absent from the baseline.
            try
            {
                var token = AstNavUtil.GetTokenAtPosition(file, pos);
                var next = AstNavUtil.FindNextToken(token, file.AsNode(), file);
                return ToTokenInfo(next);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        });

    // TestUnitFindPrecedingToken

    private const string AfterDotInJSDoc = """
        import {
            CharacterCodes,
            compareStringsCaseInsensitive,
            compareStringsCaseSensitive,
            compareValues,
            Comparison,
            Debug,
            endsWith,
            equateStringsCaseInsensitive,
            equateStringsCaseSensitive,
            GetCanonicalFileName,
            getDeclarationFileExtension,
            getStringComparer,
            identity,
            lastOrUndefined,
            Path,
            some,
            startsWith,
        } from "./_namespaces/ts.js";

        /**
         * Internally, we represent paths as strings with '/' as the directory separator.
         * When we make system calls (eg: LanguageServiceHost.getDirectory()),
         * we expect the host to correctly handle paths in our specified format.
         *
         * @internal
         */
        export const directorySeparator = "/";
        /** @internal */
        export const altDirectorySeparator = "\\";
        const urlSchemeSeparator = "://";
        const backslashRegExp = /\\/g;


        backslashRegExp.

        //Path Tests

        /**
         * Determines whether a charCode corresponds to '/' or '\'.
         *
         * @internal
         */
        export function isAnyDirectorySeparator(charCode: number): boolean {
            return charCode === CharacterCodes.slash || charCode === CharacterCodes.backslash;
        }
        """;

    public static TheoryData<string, string, int, Kind> UnitFindPrecedingTokenCases() => new()
    {
        { "after dot in jsdoc", AfterDotInJSDoc.Replace("\r\n", "\n"), 839, Kind.DotToken },
        { "after comma in parameter list", "takesCb((n, s, ))", 15, Kind.CommaToken },
    };

    [Theory(Skip = NeedsParser)]
    [MemberData(nameof(UnitFindPrecedingTokenCases))]
    public void UnitFindPrecedingToken(string name, string fileContent, int position, Kind expectedKind)
    {
        _ = name;
        var file = ParseSourceFile("/file.ts", fileContent, ScriptKind.TS);
        var token = AstNavUtil.FindPrecedingToken(file, position);
        Assert.Equal(expectedKind, token.Kind);
    }

    // BenchmarkGetTokenAtPositionNested (as a correctness test)

    [Fact(Skip = NeedsParser)]
    public void GetTokenAtPositionNested()
    {
        var text = "const value = " + string.Concat(System.Linq.Enumerable.Repeat("call(", 24)) + "target" + new string(')', 24) + ";";
        var file = ParseSourceFile("/test.ts", text, ScriptKind.TS);
        var position = text.IndexOf("target", StringComparison.Ordinal);
        var token = AstNavUtil.GetTokenAtPosition(file, position);
        Assert.NotNull(token);
        Assert.Equal(Kind.Identifier, token.Kind);
    }

    [Fact]
    public void UnitCaseFixtureMatchesGoSource()
    {
        // The raw-string fixture above must reproduce the Go test's text byte for byte (position 839 depends on it).
        var fixture = AfterDotInJSDoc.Replace("\r\n", "\n");
        Assert.Equal(839, fixture.IndexOf("backslashRegExp.\n", StringComparison.Ordinal) + "backslashRegExp.".Length);
        var root = ReferencePaths.TypeScriptRoot();
        var goTest = root is null ? null : Path.Combine(root, "tsc", "internal", "astnav", "tokens_test.go");
        if (goTest is null || !File.Exists(goTest))
        {
            Assert.Skip("reference tsc/internal/astnav/tokens_test.go not found");
        }
        var go = File.ReadAllText(goTest).Replace("\r\n", "\n");
        var start = go.IndexOf("fileContent: `import {", StringComparison.Ordinal) + "fileContent: `".Length;
        var end = go.IndexOf('`', start);
        Assert.Equal(go[start..end], fixture);
    }
}

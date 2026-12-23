// Ported from TypeScript v7.1.2: tsc/internal/api/proto_test.go, jsonvalue_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Linq;
using System.Text;
using TsSharp.Api;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Lsp.LsProto;
using TsSharp.Parsing;
using TsSharp.Projects;
using TsSharp.TsPath;
using Xunit;
using Diagnostic = TsSharp.Ast.Diagnostic;
using ID = TsSharp.Projects.ID;

namespace TsSharp.Tests.Api;

public sealed class ProtoTests
{
    [Fact]
    public void CompilerOptionsInput()
    {
        var (options, err) = LspJson.Unmarshal<TranspileOptions>("""{"compilerOptions":{"module":1,"outDir":"dist"}}"""u8);
        Assert.Null(err);
        var (compilerOptions, diagnostics) = options.CompilerOptionsInput!.Finalize((RootedDirectoryPath)"/project");
        Assert.Empty(diagnostics ?? []);
        Assert.Equal(ModuleKind.CommonJS, compilerOptions.Module);
        Assert.Equal("/project/dist", compilerOptions.OutDir.AsString());
    }

    [Theory]
    [InlineData("\"foo.ts\"", "foo.ts", "")]
    [InlineData("""{"uri":"file:///foo.ts"}""", "", "file:///foo.ts")]
    [InlineData("""{"uri":"file:/workspace/sub/src/index.ts"}""", "", "file:///workspace/sub/src/index.ts", "/workspace/sub/src/index.ts")]
    [InlineData("""{"uri":"file:workspace/sub/src/index.ts"}""", "", "file:///workspace/sub/src/index.ts", "/workspace/sub/src/index.ts")]
    [InlineData("""{"uri":"/workspace/sub/src/index.ts"}""", "", "file:///workspace/sub/src/index.ts", "/workspace/sub/src/index.ts")]
    [InlineData("""{"uri":"file:/workspace/file%20name.ts"}""", "", "file:///workspace/file%20name.ts", "/workspace/file name.ts")]
    [InlineData("""{"uri":"file:workspace/file%20name.ts"}""", "", "file:///workspace/file%20name.ts", "/workspace/file name.ts")]
    [InlineData("""{"uri":"file://server/share/index.ts"}""", "", "file://server/share/index.ts", "//server/share/index.ts")]
    [InlineData("""{"uri":"file://"}""", "", "file:///", "/")]
    [InlineData("""{"uri":"untitled:Untitled-1"}""", "", "untitled:Untitled-1")]
    [InlineData("""{"uri":"vscode-remote://ssh-remote+host/workspace/file%20name.ts?query#fragment"}""", "", "vscode-remote://ssh-remote+host/workspace/file%20name.ts?query#fragment")]
    [InlineData("\"file:/workspace/sub/src/index.ts\"", "file:/workspace/sub/src/index.ts", "")]
    [InlineData("""{"uri":"file:///foo.ts","extra":true}""", "", "file:///foo.ts")]
    [InlineData("""{"extra":{"nested":true},"uri":"file:///foo.ts"}""", "", "file:///foo.ts")]
    public void DocumentIdentifierUnmarshalJSON(string input, string fileName, string uri, string resolved = "")
    {
        var (d, err) = LspJson.Unmarshal<DocumentIdentifier>(Encoding.UTF8.GetBytes(input));
        Assert.Null(err);
        Assert.Equal(fileName, d.FileName);
        Assert.Equal(uri, d.URI.ToString() ?? "");
        if (resolved != "")
        {
            Assert.Equal(resolved, d.ToFileName((RootedDirectoryPath)"/cwd").AsString());
            Assert.Equal(uri, d.ToURI((RootedDirectoryPath)"/cwd").ToString());
        }
    }

    [Theory]
    [InlineData("""{"uri":"file:workspace/file%xx.ts"}""", "invalid URI")]
    [InlineData("""{"uri":"file:///test%xx.ts"}""", "invalid URI")]
    [InlineData("""{"uri":"vscode-remote://host/test%xx.ts"}""", "invalid URI")]
    [InlineData("""{"uri":"file:////server/share"}""", "invalid URI")]
    [InlineData("{}", "object must contain uri")]
    [InlineData("\"\"", "file name must not be empty")]
    [InlineData("""{"uri":""}""", "uri must be a non-empty string")]
    [InlineData("""{"uri":42}""", "uri must be a non-empty string")]
    [InlineData("""{"uri":null}""", "uri must be a non-empty string")]
    [InlineData("""{"uri":"file:///foo.ts","uri":"file:///bar.ts"}""", "duplicate object member name \"uri\"")]
    [InlineData("42", "expected string or object, got number")]
    public void DocumentIdentifierUnmarshalJSONErrors(string input, string expected) =>
        Assert.Contains(expected, LspJson.Unmarshal<DocumentIdentifier>(Encoding.UTF8.GetBytes(input)).err!.Message);

    [Fact]
    public void EnsureProgramsUnmarshalJSON()
    {
        Assert.True(LspJson.Unmarshal<EnsurePrograms>("true"u8).value.All);
        Assert.Equal(
            [ConfiguredProjectID.Parse(TsPathUtil.PathKeyFromCanonical("/tsconfig.json")).id.AsID(), new SyntheticProjectID(1).AsID()],
            LspJson.Unmarshal<EnsurePrograms>("""["/tsconfig.json","/dev/null/synthetic/1"]"""u8).value.Projects);
        Assert.Contains("must be true or an array", LspJson.Unmarshal<EnsurePrograms>("false"u8).err!.Message);
    }

    private static (DiagnosticResponse response, string[] lines) Respond(string text, int pos, int end)
    {
        SourceFile file = ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = (RootedFilePath)"/file.ts" }, text, ScriptKind.TS);
        DiagnosticResponse response = Responses.Diagnostic(AstUtil.NewDiagnostic(file, new TextRange(pos, end), Diagnostics.Expression_expected));
        return (response, [.. response.SourceLines.Select(static line => $"{line!.Line}: {line.Text}")]);
    }

    [Fact]
    public void NewDiagnosticResponseIncludesFormattingContext()
    {
        const string text = "const \U0001F4A9 = 1;";
        int pos = text.IndexOf('=', StringComparison.Ordinal);
        var (response, lines) = Respond(text, pos, pos + 1);
        Assert.Equal((9, 10), ((int)response.Pos, (int)response.End));
        Assert.Equal((0, 9), ((int)response.StartPosition!.Line, (int)response.StartPosition.Character));
        Assert.Equal((0, 10), ((int)response.EndPosition!.Line, (int)response.EndPosition.Character));
        Assert.Equal(["0: " + text], lines);
    }

    [Fact]
    public void NewDiagnosticResponseTruncatesLongFormattingContext()
    {
        const string text = "one\ntwo\nthree\nfour\nfive\nsix\nseven";
        var (response, lines) = Respond(text, 0, text.Length);
        Assert.Equal((0, 0), ((int)response.StartPosition!.Line, (int)response.StartPosition.Character));
        Assert.Equal((6, 5), ((int)response.EndPosition!.Line, (int)response.EndPosition.Character));
        Assert.Equal(["0: one\n", "1: two\n", "5: six\n", "6: seven"], lines);
    }

    /// <summary>The members of an object stay in the order that they have in the text: options are checked in it.</summary>
    [Fact]
    public void JSONValueToAny()
    {
        var r = new LspReader("""{"z":1,"a":{"y":2,"x":3},"m":[{"b":4,"a":5},null],"e":[]}"""u8);
        var root = (OrderedMap<string, object?>)ApiJson.ReadOrdered(ref r)!;
        Assert.Equal(["z", "a", "m", "e"], (string[])[.. root.Keys()]);
        Assert.Equal(1.0, Convert.ToDouble(root.GetOrZero("z"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(["y", "x"], (string[])[.. ((OrderedMap<string, object?>)root.GetOrZero("a")!).Keys()]);
        var array = (object?[])root.GetOrZero("m")!;
        Assert.Equal(["b", "a"], (string[])[.. ((OrderedMap<string, object?>)array[0]!).Keys()]);
        Assert.Null(array[1]);
        Assert.Empty((object?[])root.GetOrZero("e")!);
    }
}

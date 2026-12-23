// Ported from TypeScript v7.1.2: tsc/internal/ls/selectionranges_test.go, tsc/internal/lsp/server_semantictokens_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Parsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.LanguageServices;

/// <summary>The features themselves are tested by tests/TsSharp.Fourslash.</summary>
public sealed class InformationTests
{
    /// <summary>The parser recurses for each parenthesis: like the server's requests, the test needs a large stack.</summary>
    [Fact]
    public void SelectionRangeDepthIsLimited()
    {
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(selectionRangeDepthIsLimited), maxStackSize: 256 * 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    private static void selectionRangeDepthIsLimited()
    {
        const int nestingDepth = 12000;
        string text = "const x = " + new string('(', nestingDepth) + "1" + new string(')', nestingDepth) + ";";
        SourceFile sourceFile = ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = (RootedFilePath)"/index.ts", PathKey = (PathKey)"/index.ts" }, text, ScriptKind.TS);
        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(text);
        var converters = new Converters(PositionEncodingKind.UTF16, _ => lineMap);
        int position = "const x = ".Length + nestingDepth;

        SelectionRange result = new smartSelection(converters, sourceFile, position).getSmartSelectionRange();
        int depth = 0;
        SelectionRange outermost = result;
        for (SelectionRange? current = result; current != null; current = current.Parent)
        {
            depth++;
            outermost = current;
        }

        Assert.Equal(LanguageService.maxSelectionRangeDepth, depth);
        Assert.Equal(0u, result.Range.Start.Line);
        Assert.Equal((uint)position, result.Range.Start.Character);
        Assert.Equal((uint)position + 1, result.Range.End.Character);
        Assert.Equal(0u, outermost.Range.Start.Character);
        Assert.Equal((uint)text.Length, outermost.Range.End.Character);

        Assert.Equal(depth, LspJson.Marshal(new SelectionRangesOrNull([result])).AsSpan().Count("\"range\":"u8));
    }

    private static Context withSemanticTokens() => LsProtoUtil.WithClientCapabilities(Context.Background, new ResolvedClientCapabilities(new ClientCapabilities
    {
        TextDocument = new TextDocumentClientCapabilities
        {
            SemanticTokens = new SemanticTokensClientCapabilities
            {
                Requests = new ClientSemanticTokensRequestOptions { Full = true },
                TokenTypes = ["namespace", "type", "class", "enum", "interface", "struct", "typeParameter", "parameter", "variable", "property", "enumMember", "event", "function", "method", "macro", "keyword", "modifier", "comment", "string", "number", "regexp", "operator", "decorator"],
                TokenModifiers = ["declaration", "definition", "readonly", "static", "deprecated", "abstract", "async", "modification", "documentation", "defaultLibrary", "local"],
                Formats = [],
            },
        },
    }));

    /// <summary>The program knows the file with other line endings than the editor.</summary>
    [Fact]
    public void SemanticTokensCRLF()
    {
        // Enough lines so the cumulative \r\n vs \n offset difference
        // causes an LF-based position to land on a \r in the CRLF text.
        const string fileOnDisk = "var x\nvar x\nvar x\nvar x\nvar x\nvar x\nconst a = 1\n";
        using var session = new SingleProjectSession(TsPathUtil.RootedDirectoryPathFromNormalized("/"), Bundled.BundledUtil.WrapFS(VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/test.ts"] = fileOnDisk,
            ["/other.ts"] = "import './test';",
        }, CaseSensitivity.CaseInsensitive)), PositionEncodingKind.UTF16, null);
        uint[] tokens(string name, string text)
        {
            var uri = (DocumentUri)("file://" + name);
            session.DidOpen(new DidOpenTextDocumentParams { TextDocument = new TextDocumentItem { Uri = uri, LanguageId = LanguageKind.TypeScript, Version = 1, Text = text } });
            (SemanticTokensOrNull response, Exception? err) = session.GetLanguageService(uri).ProvideSemanticTokens(withSemanticTokens(), uri);
            Assert.Null(err);
            return response.SemanticTokens?.Data ?? [];
        }
        Assert.Empty(tokens("/other.ts", "import './test';"));
        uint[] data = tokens("/test.ts", fileOnDisk.Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.Equal(7 * 5, data.Length);
        Assert.Equal([1u, 6u, 1u], data[^5..^2]); // The a of the last line.
    }

    /// <summary>The program's map of library files has canonical (lowercase) keys.</summary>
    [Fact]
    public void SemanticTokensDefaultLibraryCaseInsensitive()
    {
        const string libContent = """
            /// <reference no-default-lib="true"/>
            interface Boolean {}
            interface Function {}
            interface CallableFunction {}
            interface NewableFunction {}
            interface IArguments {}
            interface Number { toExponential: any; }
            interface Object {}
            interface RegExp {}
            interface String { charAt: any; }
            interface Array<T> { length: number; [n: number]: T; }
            interface ReadonlyArray<T> {}
            declare const console: { log(msg: any): void; };

            """;
        var fs = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/home/projects/test.ts"] = "console.log(\"hi\");",
            ["/TSLib/lib.es5.d.ts"] = libContent,
        }, CaseSensitivity.CaseInsensitive);
        var options = new CompilerOptions { Lib = ["lib.es5.d.ts"] };
        (Program? program, Exception? err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = TsOptionsUtil.NewParsedCommandLine(options, [(RootedFilePath)"/home/projects/test.ts"], null, (RootedDirectoryPath)"/home/projects", CaseSensitivity.CaseInsensitive),
            Host = CompilerUtil.NewCompilerHost(fs, (RootedDirectoryPath)"/TSLib", null, null, null),
        });
        Assert.Null(err);
        var service = new LanguageService(null!, program!, new LanguageServiceTests.TestHost(null, fs), "");
        (SemanticTokensOrNull response, err) = service.ProvideSemanticTokens(withSemanticTokens(), (DocumentUri)"file:///home/projects/test.ts");
        Assert.Null(err);
        uint[] data = response.SemanticTokens!.Data;
        Assert.Equal(0, data.Length % 5);

        // Tokens are encoded as 5 ints each; the 5th is the modifier bitset.
        // defaultLibrary is index 9 in the TokenModifiers legend above.
        bool hasDefaultLibrary = false;
        for (int i = 4; i < data.Length; i += 5)
        {
            hasDefaultLibrary |= (data[i] & (1 << 9)) != 0;
        }
        Assert.True(hasDefaultLibrary);
    }
}

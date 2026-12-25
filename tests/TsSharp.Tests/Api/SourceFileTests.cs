// Ported from TypeScript v7.1.2: tsc/internal/api/session_createsourcefile_test.go, session_printnode_test.go,
// tsc/internal/transpile/fs_test.go, options_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TsSharp.Api;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.Tests.Projects.GoTest;

using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Parsing;
using TsSharp.Transpiling;
using TranspileOptions = TsSharp.Transpiling.TranspileOptions;

namespace TsSharp.Tests.Api;

public sealed class SourceFileTests
{
    private sealed record Created(ulong Lease, SourceFile File, JsonNode Descriptor);

    /// <summary>A file as a client gets it, which has the lease and the description from the header of the tree.</summary>
    private static Created Create(ApiClient client, string fileName, string sourceText, object? options = null)
    {
        HashSet<ulong> before = [.. client.Session.sourceFileLeases.Keys];
        Assert.NotNull(client.Call("createSourceFile", new { fileName, sourceText, options = options ?? new { } })["data"]);
        ulong lease = Assert.Single(client.Session.sourceFileLeases.Keys, id => !before.Contains(id));
        SourceFile file = client.Session.sourceFileLeases[lease].SourceFile;
        return new Created(lease, file, ApiClient.ToNode(Responses.Descriptor(file))!);
    }

    private static void Release(ApiClient client, ulong lease) => client.Call("releaseSourceFile", new { lease });

    [Fact]
    public void Text()
    {
        using ApiClient client = ApiClient.Standalone([]);
        SourceFile file = Create(client, "src/input.tsx", "export const element = <div />;").File;
        Assert.Equal(("/src/input.tsx", "/src/input.tsx"), (file.FileName().AsString(), file.PathKey().AsString()));
        Assert.Equal("export const element = <div />;", file.Text());
        Assert.Equal(ScriptKind.TSX, file.ScriptKind);
        Assert.Single(file.Statements.Nodes.ToArray());
        Assert.True(file.IsBound());
    }

    [Fact]
    public void ScriptKindOfOptionsOrExtension()
    {
        using ApiClient client = ApiClient.Standalone([]);
        SourceFile given = Create(client, "/src/component.txt", "export const element = <div />;", new { scriptKind = 4 }).File;
        Assert.Equal((ScriptKind.TSX, 0), (given.ScriptKind, given.Diagnostics().Count()));
        SourceFile unknown = Create(client, "/src/component2.txt", "export const value: string = \"ok\";").File;
        Assert.Equal((ScriptKind.TS, 0), (unknown.ScriptKind, unknown.Diagnostics().Count()));
        Assert.Contains("invalid scriptKind 999", client.Fail("createSourceFile", new { fileName = "/src/input.ts", sourceText = "", options = new { scriptKind = 999 } }));
    }

    [Fact]
    public void SharesParseCacheWithPrograms()
    {
        const string fileName = "/src/shared.ts", text = "export const shared = 1;";
        var (projectSession, _) = ProjectTestUtil.Setup(new() { [fileName] = text });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        projectSession.DidOpenFile(Context.Background, (DocumentUri)("file://" + fileName), 1, text, LanguageKind.TypeScript);
        TsSharp.LanguageServices.LanguageService service = projectSession.GetLanguageService(Context.Background, (DocumentUri)("file://" + fileName));
        projectSession.WaitForBackgroundTasks();
        SourceFile programFile = service.GetProgram().GetSourceFile((RootedFilePath)fileName)!;
        using SourceFileLease lease = client.Session.snapshotHost.AcquireSourceFile(programFile.ParseOptions(), text, programFile.ScriptKind);
        Assert.Same(programFile, lease.SourceFile);
    }

    [Fact]
    public void LeaseRelease()
    {
        using ApiClient client = ApiClient.Standalone([]);
        ulong first = Create(client, "/src/lease-1.ts", "export {};").Lease;
        ulong second = Create(client, "/src/lease-2.ts", "export {};").Lease;
        Release(client, first);
        Assert.DoesNotContain(first, client.Session.sourceFileLeases.Keys);
        Assert.Contains("source file lease", client.Fail("releaseSourceFile", new { lease = first }));
        Release(client, second);
    }

    [Fact]
    public void RetainByDescriptor()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Created created = Create(client, "/src/retained.ts", "export const retained = true;");
        ulong retained = (ulong)client.Call("retainSourceFile", new { file = created.Descriptor })["lease"]!;
        Assert.Same(created.File, client.Session.sourceFileLeases[retained].SourceFile);
        Release(client, created.Lease);
        Assert.NotNull(client.Call("getCachedSourceFile", new { file = created.Descriptor }));
        Release(client, retained);
        Assert.Contains("source file is not available", client.Fail("getCachedSourceFile", new { file = created.Descriptor }));
    }

    [Fact]
    public void RetainCacheMiss()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Assert.Contains("source file is not available", client.Fail("retainSourceFile", new
        {
            file = new { fileName = "/src/missing.ts", path = "/src/missing.ts", contentHash = "00000000000000000000000000000000", parseOptionsKey = "0", scriptKind = 3, nodeId = "1" },
        }));
    }

    [Fact]
    public void DeclarationSymbolLookup()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Created created = Create(client, "/src/symbols.ts", "function present() {}\nimport {} from './missing';");
        NodeIndexTable table = EncoderUtil.GetNodeIndexTable(created.File);
        Node function = created.File.Statements.Nodes[0];
        JsonNode present = client.Call("getSymbolOfDeclaration", new { file = created.Descriptor, index = table.GetIndex(function) });
        Assert.Equal("present", (string)present["name"]!);
        Assert.Equal((int)SymbolOwnerKind.File, (int)present["reference"]!["kind"]!);
        Assert.Null(client.Call("getSymbolOfDeclaration", new { file = created.Descriptor, index = table.GetIndex(function.Body()!) }));
        Assert.Contains("out of range", client.Fail("getSymbolOfDeclaration", new { file = created.Descriptor, index = 0 }));
    }

    [Fact]
    public void RejectsStaleDescriptors()
    {
        using ApiClient client = ApiClient.Standalone([]);
        Created first = Create(client, "/src/stale.ts", "export {};");
        JsonNode stale = first.Descriptor.DeepClone();
        stale["nodeId"] = "0";
        Assert.Contains("cached source file", client.Fail("retainSourceFile", new { file = stale }));

        // The same key for another tree, because nobody held the first one.
        Release(client, first.Lease);
        Created second = Create(client, "/src/stale.ts", "export {};");
        Assert.NotEqual((string)first.Descriptor["nodeId"]!, (string)second.Descriptor["nodeId"]!);
        Assert.Contains("cached source file", client.Fail("retainSourceFile", new { file = first.Descriptor }));
    }

    [Fact]
    public void FromFile()
    {
        using ApiClient client = ApiClient.Standalone(new() { ["/src/input.ts"] = "export const fromFile = 1;" });
        Assert.NotNull(client.Call("createSourceFileFromFile", new { fileName = "/src/input.ts" }));
        Assert.Contains("could not read file \"/src/missing.ts\"", client.Fail("createSourceFileFromFile", new { fileName = "/src/missing.ts" }));
        Assert.Contains("fileName must not be empty", client.Fail("createSourceFileFromFile", new { }));
        Assert.Contains("fileName must not be empty", client.Fail("createSourceFile", new { }));
    }

    // ---- printing ----------------------------------------------------------------------------------------------------

    private const string TypeAlias = "type T = { a: string; b: number };";

    /// <summary>
    /// Prints a statement without its file, with something on the node that <paramref name="select"/> finds. The nodes of a
    /// tree have the numbers that they are decoded with.
    /// </summary>
    private static (string? text, Exception? err) Print(string text, Func<Node, bool> select, object? emitNode)
    {
        SourceFile file = ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = (RootedFilePath)"/test.ts", PathKey = TsPathUtil.PathKeyFromCanonical("/test.ts") }, text, ScriptKind.TS);
        byte[] data;
        using (EncodedTree tree = EncoderUtil.EncodeNode(file.Statements.Nodes[0], file))
        {
            data = tree.ToArray();
        }
        var selected = new List<int>();
        DecoderUtil.DecodeNodes(data, (node, index) =>
        {
            if (select(node))
            {
                selected.Add(index);
            }
        });
        int target = selected.Count == 0 ? 1 << 20 : selected.Min();
        using ApiClient client = ApiClient.Standalone([]);
        (JsonNode? result, Exception? err) = client.Try("printNode", new { data = Convert.ToBase64String(data), emitNodes = new Dictionary<string, object?> { [target.ToString(System.Globalization.CultureInfo.InvariantCulture)] = emitNode } });
        return ((string?)result, err);
    }

    private static object[] Comment(string text, int kind = (int)Kind.SingleLineCommentTrivia) => [new { kind, text }];

    [Fact]
    public void DecodePrintNodeAppliesEmitNodes()
    {
        object[] comments = [.. Comment(" single line"), .. Comment(" block ", (int)Kind.MultiLineCommentTrivia)];
        (string? text, Exception? err) = Print(TypeAlias, static node => node.Kind == Kind.TypeAliasDeclaration, new { emitFlags = 1, leadingComments = comments, trailingComments = comments });
        Assert.Null(err);
        Assert.Equal("// single line\n/* block */ type T = {\n    a: string;\n    b: number;\n}; // single line\n/* block */", text);
    }

    [Fact]
    public void DecodePrintNodeRejectsInvalidEmitNodes()
    {
        IsClientError(Print(TypeAlias, static node => node.Kind == Kind.TypeAliasDeclaration, null));
        IsClientError(Print(TypeAlias, static _ => false, new { }));
        foreach (int kind in new[] { 0, (int)Kind.Identifier, -1, 1 << 16 | (int)Kind.SingleLineCommentTrivia })
        {
            IsClientError(Print(TypeAlias, static node => node.Kind == Kind.TypeAliasDeclaration, new { leadingComments = Comment(" comment", kind) }));
            IsClientError(Print(TypeAlias, static node => node.Kind == Kind.TypeAliasDeclaration, new { trailingComments = Comment(" comment", kind) }));
        }

        static void IsClientError((string? text, Exception? err) result) =>
            Assert.True(result.err is not null && GoErrors.Is(result.err, TsSharp.Api.Session.ErrClientError), result.text ?? result.err?.Message);
    }

    [Theory]
    [InlineData("const o = { a: 1, b: 2 };", Kind.PropertyAssignment, false, " note", "const o = { a: 1 // note\n    , b: 2 };")]
    [InlineData("function f() { return 1; }", Kind.NumericLiteral, true, " comment", "function f() { return (\n// comment\n1); }")]
    [InlineData("function f() { throw e; }", Kind.Identifier, true, " comment", "function f() { throw (\n// comment\ne); }")]
    [InlineData("function f() { return a.b; }", Kind.Identifier, true, " comment", "function f() { return (\n// comment\na).b; }")]
    public void PrintNodeSingleLineComments(string source, Kind kind, bool isLeading, string comment, string expected)
    {
        (string? text, Exception? err) = Print(
            source,
            node => node.Kind == kind && node is not Identifier { Text: "f" or "o" or "b" },
            isLeading ? new { leadingComments = Comment(comment) } : new { trailingComments = Comment(comment) });
        Assert.Null(err);
        Assert.Equal(expected, text);
    }

    // ---- transpiling -------------------------------------------------------------------------------------------------

    [Fact]
    public void TranspileFSRejectsDirectoryAccess()
    {
        var fs = new TranspileFS(new() { [(RootedFilePath)"/src/module.ts"] = "" });
        Assert.Contains("unexpected directory existence check for \"/src\"", Assert.Throws<InvalidOperationException>(() => fs.DirectoryExists((RootedDirectoryPath)"/src")).Message);
        Assert.Contains("unexpected realpath request for \"/src/module.ts\"", Assert.Throws<InvalidOperationException>(() => fs.Realpath((RootedPath)"/src/module.ts")).Message);
    }

    [Fact]
    public void TranspileConditionalOptions()
    {
        foreach ((bool declaration, Tristate map) in new[] { (false, Tristate.TSFalse), (true, Tristate.TSTrue) })
        {
            foreach ((Tristate verbatim, Tristate isolated, Tristate expected) in new[]
            {
                (Tristate.TSUnknown, Tristate.TSUnknown, Tristate.TSTrue),
                (Tristate.TSFalse, Tristate.TSFalse, Tristate.TSTrue),
                (Tristate.TSTrue, Tristate.TSUnknown, Tristate.TSUnknown),
                (Tristate.TSTrue, Tristate.TSFalse, Tristate.TSFalse),
                (Tristate.TSTrue, Tristate.TSTrue, Tristate.TSTrue),
            })
            {
                var options = new CompilerOptions { VerbatimModuleSyntax = verbatim, IsolatedModules = isolated, DeclarationMap = Tristate.TSTrue };
                Transpiler.SetOptions(options, declaration);
                Assert.Equal((expected, map), (options.IsolatedModules, options.DeclarationMap));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TranspileClearsInapplicableOptions(bool declaration)
    {
        var paths = new OrderedMap<string, string[]?>();
        paths.Set("*", ["/missing/*"]);
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            Declaration = Tristate.TSTrue,
            EmitDeclarationOnly = Tristate.TSTrue,
            NoEmit = Tristate.TSTrue,
            Lib = ["missing.d.ts"],
            OutFile = (RootedFilePath)"/other/output.js",
            Composite = Tristate.TSTrue,
            TsBuildInfoFile = (RootedFilePath)"/other/buildinfo",
            Paths = paths,
            RootDirs = [(RootedDirectoryPath)"/missing"],
            Types = ["missing"],
            AllowImportingTsExtensions = Tristate.TSTrue,
            NoEmitOnError = Tristate.TSTrue,
            DeclarationDir = (RootedDirectoryPath)"/other/declarations",
        };
        string before = ApiClient.Write(options);
        TranspileOutput Transpile(CompilerOptions? given)
        {
            var transpile = new TranspileOptions { CompilerOptions = given, ReportDiagnostics = true };
            const string source = "export const value: number = 1;";
            return (declaration ? Transpiler.TranspileDeclaration(Context.Background, source, transpile) : Transpiler.TranspileModule(Context.Background, source, transpile))!;
        }
        TranspileOutput expected = Transpile(null), actual = Transpile(options);
        Assert.NotEqual("", expected.OutputText);
        Assert.Equal((expected.OutputText, expected.SourceMapText), (actual.OutputText, actual.SourceMapText));
        Assert.Empty(expected.Diagnostics);
        Assert.Empty(actual.Diagnostics);
        Assert.Equal(before, ApiClient.Write(options));
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/api/nodehandle_test.go, projecthandle_test.go, session_symbolresponse_test.go,
// session_textedit_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TsSharp.Api;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Parsing;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using Xunit;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;
using TextEdit = TsSharp.Lsp.LsProto.TextEdit;
using static TsSharp.Tests.Projects.GoTest;

namespace TsSharp.Tests.Api;

public sealed class HandleTests
{
    private static readonly object s_oneFile = new { createPrograms = new[] { new { rootFiles = new[] { "/index.ts" }, compilerOptions = new { noLib = true } } } };

    [Fact]
    public void NodeHandlesIdentifyExactSourceFiles()
    {
        const string text = "export const x = 1;";
        var (projectSession, _) = ProjectTestUtil.Setup(new Dictionary<string, object> { ["/index.ts"] = text });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode response = client.Call("createSnapshot", s_oneFile);
        Program program = client.Program(response);
        SourceFile file = program.GetSourceFiles()[0];
        Node node = file.Statements.Nodes[0];
        ulong fileID = AstUtil.GetNodeId(file);
        Parallel.For(0, 8, _ => Assert.Same(file, program.GetSourceFileByNodeID(fileID)));
        uint index = EncoderUtil.GetNodeIndexTable(file).GetIndex(node);
        Assert.Same(node, SnapshotData.ResolveNode(program, $"{index}.#{fileID}"));

        // Equal text and path do not make a separately parsed AST part of this program.
        SourceFile separate = ParseAndBind("/index.ts", text);
        Assert.Contains("could not be resolved", Fail($"1.#{Responses.SourceFileNodeID(separate)}"));

        Assert.Same(file, SnapshotData.ResolveNode(program, $"1.#{fileID}"));
        Assert.Equal($"{index}.{(int)node.Kind}.#{fileID}.{file.PathKey().AsString()}", Responses.Node(node).ToString());

        foreach (string handle in new[]
        {
            Responses.Node(node).ToString(), $"1.{(int)node.Kind}.#{fileID}", $"1.{(int)file.Kind}.{file.PathKey().AsString()}",
            "1.#0", "1.#x", "x.#1", "1.1", "1.#18446744073709551616", $"0.#{fileID}", $"4294967295.#{fileID}",
        })
        {
            Fail(handle);
        }

        string Fail(string handle) => Assert.Throws<RequestException>(() => SnapshotData.ResolveNode(program, handle)).Message;
    }

    /// <summary>The one request whose result is handles and nothing around them.</summary>
    [Fact]
    public void ReferencesToSymbolInFileAreNodeHandles()
    {
        using ApiClient client = ApiClient.Standalone(new() { ["/index.ts"] = "const x = 1; x;", ["/module.ts"] = "export {};" });
        JsonNode response = client.Call("createSnapshot", s_oneFile);
        ulong snapshot = (ulong)response["snapshot"]!;
        ulong project = response.Project().Value;
        JsonNode symbol = client.Call("getSymbolAtPosition", new { snapshot, project, file = "/index.ts", position = 6 });
        JsonNode references = client.Call("getReferencesToSymbolInFile", new { snapshot, project, file = "/index.ts", symbol = symbol["reference"] });
        Assert.Equal(2, references.AsArray().Count);
        Assert.All(references.AsArray(), node => Assert.EndsWith("./index.ts", (string)node!));

        // A symbol whose name is not in the file, here the module itself.
        JsonNode other = client.Call("createSnapshot", new { createPrograms = new[] { new { rootFiles = new[] { "/module.ts" }, compilerOptions = new { noLib = true } } } });
        JsonNode module = client.Call("getSymbolOfSourceFile", ApiClient.In(other, 0, new { file = "/module.ts" }));
        Assert.Empty(client.Call("getReferencesToSymbolInFile", ApiClient.In(other, 0, new { file = "/module.ts", symbol = module["reference"] })).AsArray());
    }

    [Fact]
    public void ProjectHandles()
    {
        var (decoded, err) = LspJson.Unmarshal<GetSourceFileNamesParams>("""{"snapshot":1,"project":42}"""u8);
        Assert.Null(err);
        Assert.Equal(new Handle(42), decoded.Project);
        Assert.NotNull(LspJson.Unmarshal<GetSourceFileNamesParams>("""{"snapshot":1,"project":"#42"}"""u8).err);
        Assert.NotNull(LspJson.Unmarshal<GetSourceFileNamesParams>("""{"snapshot":1,"project":"/full/tsconfig.json"}"""u8).err);
    }

    [Fact]
    public void ProjectHandlesAreScopedToSnapshots()
    {
        var (projectSession, _) = ProjectTestUtil.Setup(new Dictionary<string, object> { ["/index.ts"] = "export const x = 1;" });
        using var close = defer(projectSession.Close);
        using ApiClient client = ApiClient.Of(projectSession);
        JsonNode first = client.Call("createSnapshot", s_oneFile);
        JsonNode second = client.Call("createSnapshot", s_oneFile);
        Assert.Equal(first.ProjectID(), second.ProjectID());
        Assert.NotEqual(first.Project(), second.Project());
        client.Call("getSourceFileNames", ApiClient.In(first));
        client.Call("getSourceFileNames", ApiClient.In(second));
        Assert.Contains("not found", client.Fail("getSourceFileNames", new { snapshot = (ulong)second["snapshot"]!, project = first.Project().Value }));
    }

    // ---- symbols -----------------------------------------------------------------------------------------------------

    private static SourceFile ParseAndBind(string fileName, string text, Action<SourceFile>? prepare = null)
    {
        RootedFilePath rooted = TsPathUtil.ToRootedFilePath(fileName, (RootedDirectoryPath)"/");
        SourceFile file = ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = rooted, PathKey = CaseSensitivity.CaseSensitive.PathKey(rooted.AsPath()) }, text, ScriptKind.TS);
        prepare?.Invoke(file);
        BinderUtil.BindSourceFile(file);
        return file;
    }

    private static SnapshotData NewTestSnapshotData() => new(1, null!, null, new OpenState());

    [Fact]
    public void FileSymbolResponseSerializesDescriptorOnce()
    {
        SourceFile file = ParseAndBind("/file.ts", "class C { property = 1 }");
        string encoded = ApiClient.Write(Responses.FileSymbol(file.Statements.Nodes[0].Symbol()!));
        Assert.Equal(1, encoded.Split("\"contentHash\"").Length - 1);
        Assert.DoesNotContain("\"project\"", encoded);
    }

    [Fact]
    public void FileOwnedSymbolsAreNotRegisteredInSnapshot()
    {
        SourceFile file = ParseAndBind("/file.ts", "export class C { property = 1 }");
        SnapshotData data = NewTestSnapshotData();
        SymbolResponse response = data.Symbol(file.Statements.Nodes[0].Symbol(), new Handle(1))!;
        Assert.Equal(SymbolOwnerKind.File, response.Reference.Kind);
        Assert.Throws<RequestException>(() => data.ResolveSymbol(response.Reference.Id));
    }

    [Fact]
    public void TransientSymbolWithFileDeclarationIsSnapshotOwned()
    {
        SourceFile file = ParseAndBind("/file.ts", "export class C { property = 1 }");
        Symbol symbol = AstUtil.NewSymbol();
        symbol.SetFlags(SymbolFlags.Class | SymbolFlags.Transient);
        symbol.SetName("C");
        symbol.SetDeclarations([file.Statements.Nodes[0]]);
        SnapshotData data = NewTestSnapshotData();
        SymbolResponse response = data.Symbol(symbol, new Handle(1))!;
        Assert.Equal(SymbolOwnerKind.Snapshot, response.Reference.Kind);
        Assert.Same(symbol, data.ResolveSymbol(response.Reference.Id));
    }

    [Fact]
    public void SymbolReferencesIdentifyOwnerWithoutDescriptor()
    {
        SourceFile file = ParseAndBind("/file.ts", "export class C { property = 1 }");
        Symbol @class = file.Statements.Nodes[0].Symbol()!;
        JsonNode reference = ApiClient.ToNode(Responses.Reference(@class))!;
        Assert.Equal(AstUtil.GetSymbolId(@class), (ulong)reference["id"]!);
        Assert.Equal(Responses.SourceFileNodeID(file).ToString(System.Globalization.CultureInfo.InvariantCulture), (string)reference["file"]!);
        Assert.DoesNotContain("contentHash", reference.ToJsonString());

        // A file-owned symbol's relationships are references into the same file.
        JsonNode member = ApiClient.ToNode(Responses.FileSymbol(@class.Members().Get("property")!))!;
        Assert.Equal(reference.ToJsonString(), member["parent"]!.ToJsonString());
    }

    [Fact]
    public void ContentMappedSymbolsAreSnapshotOwned()
    {
        SourceFile file = ParseAndBind("/component.vue.ts", "export class C { property = 1 }", static file =>
            file.SetContentMapperInfo(new ContentMapperSourceFileInfo { ContentMapper = "mapper" }));
        Symbol @class = file.Statements.Nodes[0].Symbol()!;
        SnapshotData data = NewTestSnapshotData();
        SymbolResponse response = data.Symbol(@class, new Handle(1))!;
        Assert.Equal(SymbolOwnerKind.Snapshot, response.Reference.Kind);
        Assert.Null(response.Reference.File);
        Assert.Equal(1UL, response.Reference.Snapshot);
        Assert.Same(@class, data.ResolveSymbol(response.Reference.Id));
        Assert.Null(ApiClient.ToNode(Responses.Reference(@class.Members().Get("property")!))!["file"]);
    }

    /// <summary>The range is one of the text that the user has. UTF16: 4 is the same here as in Go, which converts.</summary>
    [Fact]
    public void ToAPITextEditsUsesOriginalCoordinates()
    {
        SourceFile file = ParseAndBind("/app.vue", "const transformed = true;", static file => file.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            OriginalText = "\U0001F600\nabc",
            ContentMapper = "mapper",
        }));
        var edits = TsSharp.Api.Session.ToTextEdits(file, [new TextEdit { Range = new Range(new Position(1, 1), new Position(1, 2)), NewText = "x" }]);
        var edit = Assert.Single(edits);
        Assert.Equal((4, 5, "x"), ((int)edit!.Pos, (int)edit.End, edit.NewText));
    }
}

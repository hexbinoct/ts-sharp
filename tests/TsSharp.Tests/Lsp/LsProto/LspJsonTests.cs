// Ported from TypeScript v7.1.2: tsc/internal/lsp/lsproto/lsp_json_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Not ported: "optional discriminator is preserved" and bufferedWorkDoneProgressUnion with its benchmark, which are
// about how Go replays the properties before the discriminator. The reader here goes back instead.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using Xunit;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Tests.Lsp.LsProto;

public sealed class LspJsonTests
{
    private static (T value, Exception? err) Unmarshal<T>(string json) where T : ILspValue<T> => LspJson.Unmarshal<T>(Encoding.UTF8.GetBytes(json));

    private static T Read<T>(string json) where T : ILspValue<T>
    {
        (T value, Exception? err) = Unmarshal<T>(json);
        Assert.Null(err);
        return value;
    }

    private static string Fail<T>(string json) where T : ILspValue<T>
    {
        (_, Exception? err) = Unmarshal<T>(json);
        Assert.NotNull(err);
        return err.Message;
    }

    private static string Marshal(ILspWritable value) => Encoding.UTF8.GetString(LspJson.Marshal(value));

    [Fact]
    public void UnmarshalRejectsNullForOptionalNonNullableFields()
    {
        Check<InlayHint>("""{"position": {"line": 0, "character": 0}, "label": "foo", "kind": null}""", "kind");
        Check<InlayHint>("""{"position": {"line": 0, "character": 0}, "label": "foo", "textEdits": null}""", "textEdits");
        Check<InlayHint>("""{"position": {"line": 0, "character": 0}, "label": "foo", "paddingLeft": null}""", "paddingLeft");
        Check<FoldingRange>("""{"startLine": 0, "endLine": 10, "kind": null}""", "kind");
        Check<FoldingRange>("""{"startLine": 0, "endLine": 10, "startCharacter": null}""", "startCharacter");
        Check<CompletionItem>("""{"label": "test", "insertTextFormat": null}""", "insertTextFormat");
        Check<Hover>("""{"contents": {"kind": "plaintext", "value": "hi"}, "range": null}""", "range");
        Check<WorkDoneProgressOptions>("""{"workDoneProgress": null}""", "workDoneProgress");
        Check<CallHierarchyIncomingCallsParams>("""{"item": null}""", "item");
        Check<CallHierarchyIncomingCall>("""{"from": null, "fromRanges": []}""", "from");
        Check<InitializeParams>("""{"processId": null, "rootUri": null, "capabilities": null}""", "capabilities");
        Check<InitializeResult>("""{"capabilities": null}""", "capabilities");
        Check<SemanticTokens>("""{"data": null}""", "data");
        Check<TextDocumentEdit>("""{"textDocument": {"uri": "file:///a.ts", "version": 1}, "edits": null}""", "edits");

        static void Check<T>(string json, string field) where T : ILspValue<T> =>
            Assert.Contains($"null value is not allowed for field \"{field}\"", Fail<T>(json));
    }

    [Theory]
    [InlineData("file:///test.ts", "file:///test.ts")]
    [InlineData("file:/test.ts", "file:///test.ts")]
    [InlineData("file:/file%20name.ts", "file:///file%20name.ts")]
    [InlineData("untitled:Untitled-1", "untitled:Untitled-1")]
    [InlineData("file://", "file:///")]
    [InlineData("file:test.ts", "file:///test.ts")]
    [InlineData("file:workspace/file%20name.ts", "file:///workspace/file%20name.ts")]
    [InlineData("file:workspace/file%2520name.ts", "file:///workspace/file%2520name.ts")]
    [InlineData("file:workspace/file%xx.ts", null)]
    [InlineData("/test.ts", "file:///test.ts")]
    [InlineData("file:///test%xx.ts", null)]
    [InlineData("file:////server/share", null)]
    public void UnmarshalURI(string uri, string? expected)
    {
        if (expected is null)
        {
            Assert.Contains("invalid URI", Fail<DocumentUri>($"\"{uri}\""));
            Assert.Contains("invalid URI", Fail<URI>($"\"{uri}\""));
            return;
        }
        Assert.Equal(expected, Read<DocumentUri>($"\"{uri}\"").ToString());
        Assert.Equal(expected, Read<URI>($"\"{uri}\"").ToString());
    }

    [Fact]
    public void UnmarshalURIInParams()
    {
        var request = new RequestMessage { Params = Raw("""{"textDocument":{"uri":"file:////server/share","languageId":"typescript","version":1,"text":""}}""") };
        (_, Exception? err) = request.UnmarshalParams<DidOpenTextDocumentParams>();
        Assert.True(GoErrors.Is(err, LspErrorCode.InvalidParams));
        Assert.Contains("invalid URI", err!.Message);
    }

    [Fact]
    public void UnmarshalDocumentUriMapKey()
    {
        WorkspaceEdit edit = Read<WorkspaceEdit>("""{"changes":{"file://":[]}}""");
        Assert.Equal([(DocumentUri)"file:///"], edit.Changes!.Keys);
        Assert.Contains("invalid URI", Fail<WorkspaceEdit>("""{"changes":{"file:////server/share":[]}}"""));
    }

    [Fact]
    public void UnmarshalAcceptsNullForNullableFields()
    {
        Read<InitializeParams>("""{"processId": null, "rootUri": null, "capabilities": {}}""");
        Read<InitializeParams>("""{"processId": null, "rootUri": null, "capabilities": {}, "workspaceFolders": null}""");
        Read<InitializationOptions>("""{"userPreferences": null}""");
        Read<InitializeParams>("""{"processId": null, "rootUri": null, "capabilities": {}, "initializationOptions": null}""");
    }

    [Fact]
    public void UnmarshalAcceptsOmittedOptionalFields()
    {
        InlayHint hint = Read<InlayHint>("""{"position": {"line": 1, "character": 5}, "label": "test"}""");
        Assert.Null(hint.Kind);
        Assert.Null(hint.TextEdits);
        Assert.Null(hint.Tooltip);
        Assert.Null(hint.PaddingLeft);
        Assert.Null(hint.PaddingRight);
        Assert.Null(hint.Data);
        Assert.Equal(new Position(1, 5), hint.Position);

        FoldingRange range = Read<FoldingRange>("""{"startLine": 5, "endLine": 10}""");
        Assert.Null(range.Kind);
        Assert.Null(range.StartCharacter);
        Assert.Null(range.EndCharacter);
        Assert.Null(range.CollapsedText);
        Assert.Equal(5u, range.StartLine);
        Assert.Equal(10u, range.EndLine);
    }

    [Fact]
    public void UnmarshalRejectsIncompleteObjects()
    {
        Assert.EndsWith("missing required properties: position", Fail<InlayHint>("""{"label": "test"}"""));
        Assert.EndsWith("missing required properties: label", Fail<InlayHint>("""{"position": {"line": 0, "character": 0}}"""));
        Assert.EndsWith("missing required properties: uri", Fail<Location>("""{"range": {"start": {"line": 0, "character": 0}, "end": {"line": 0, "character": 0}}}"""));
        Assert.EndsWith("missing required properties: uri, range", Fail<Location>("{}"));
    }

    private static T RoundTrip<T>(T value, string expected) where T : ILspValue<T>
    {
        string json = Marshal(value);
        Assert.Equal(expected, json);
        T again = Read<T>(json);
        Assert.Equal(json, Marshal(again));
        return again;
    }

    [Fact]
    public void MarshalUnmarshalRoundTrip()
    {
        InlayHint hint = RoundTrip(
            new InlayHint { Position = new(1, 5), Label = "param", Kind = InlayHintKind.Parameter },
            """{"position":{"line":1,"character":5},"label":"param","kind":2}""");
        Assert.Equal((new Position(1, 5), "param", InlayHintKind.Parameter), (hint.Position, hint.Label.String, hint.Kind));

        RoundTrip(new InlayHint { Label = "x" }, """{"position":{"line":0,"character":0},"label":"x"}""");

        FoldingRange range = RoundTrip(
            new FoldingRange { StartLine = 1, StartCharacter = 0, EndLine = 10, EndCharacter = 5, Kind = FoldingRangeKind.Region, CollapsedText = "..." },
            """{"startLine":1,"startCharacter":0,"endLine":10,"endCharacter":5,"kind":"region","collapsedText":"..."}""");
        Assert.Equal((1u, 0u, 10u, 5u, "..."), (range.StartLine, range.StartCharacter, range.EndLine, range.EndCharacter, range.CollapsedText));
        Assert.Equal(FoldingRangeKind.Region, range.Kind);

        var location = new Location((DocumentUri)"file:///test.ts", new(new(1, 2), new(3, 4)));
        Assert.Equal(location, RoundTrip(location, """{"uri":"file:///test.ts","range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4}}}"""));

        InitializeParams initialize = RoundTrip(
            new InitializeParams { RootUri = (DocumentUri)"file:///workspace", Capabilities = new() },
            """{"processId":null,"rootUri":"file:///workspace","capabilities":{}}""");
        Assert.Null(initialize.ProcessId.Integer);
        Assert.Equal("file:///workspace", initialize.RootUri.DocumentUri!.Value);
    }

    [Fact]
    public void UnionTypes()
    {
        IntegerOrString number = RoundTrip<IntegerOrString>(42, "42");
        Assert.Equal(42, number.Integer);
        Assert.Null(number.String);

        IntegerOrString text = RoundTrip<IntegerOrString>("hello", "\"hello\"");
        Assert.Equal("hello", text.String);
        Assert.Null(text.Integer);

        Assert.Equal(42, RoundTrip<IntegerOrNull>(42, "42").Integer);
        Assert.Null(RoundTrip<IntegerOrNull>(default, "null").Integer);
        Assert.Equal((DocumentUri)"file:///test.ts", RoundTrip<DocumentUriOrNull>((DocumentUri)"file:///test.ts", "\"file:///test.ts\"").DocumentUri);
        Assert.Null(RoundTrip<DocumentUriOrNull>(default, "null").DocumentUri);

        // The compiler knows the arms.
        Assert.Equal(["number 42", "text hello"], [Describe(number), Describe(text)]);
        static string Describe(IntegerOrString value) => value switch
        {
            int i => "number " + i,
            string s => "text " + s,
        };

        Assert.Equal("exactly one element of IntegerOrString should be set", Assert.Throws<InvalidOperationException>(() => Marshal(default(IntegerOrString))).Message);
    }

    [Fact]
    public void UnmarshalIgnoresUnknownFields()
    {
        Location location = Read<Location>("""
            {
                "uri": "file:///test.ts",
                "range": {"start": {"line": 0, "character": 0}, "end": {"line": 0, "character": 5}},
                "someUnknownField": 42,
                "anotherUnknown": {"nested": true}
            }
            """);
        Assert.Equal((DocumentUri)"file:///test.ts", location.Uri);
        Read<InlayHint>("""{"position": {"line": 0, "character": 0}, "label": "x", "futureField": [1, 2, 3]}""");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"not an object\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void UnmarshalRejectsWrongTypes(string json) => Fail<Location>(json);

    [Fact]
    public void UnmarshalUnionTypeWrongKind()
    {
        Fail<FoldingRange>("true");
        Fail<IntegerOrString>("true");
        Fail<IntegerOrString>("null");
        Fail<IntegerOrString>("{}");
        Fail<IntegerOrString>("[]");
        Fail<StringOrInlayHintLabelParts>("42");
        Fail<StringOrInlayHintLabelParts>("true");
        Fail<BooleanOrHoverOptions>("\"nope\"");
    }

    [Fact]
    public void UnmarshalBooleanUnionTypes()
    {
        BooleanOrHoverOptions v = Read<BooleanOrHoverOptions>("true");
        Assert.True(v.Boolean);
        Assert.Null(v.HoverOptions);
        Assert.False(Read<BooleanOrHoverOptions>("false").Boolean);
        v = Read<BooleanOrHoverOptions>("{}");
        Assert.Null(v.Boolean);
        Assert.NotNull(v.HoverOptions);
    }

    [Fact]
    public void UnmarshalDiscriminatorUnion()
    {
        Assert.Equal("Indexing", Assert.IsType<WorkDoneProgressBegin>(Progress("""{"kind": "begin", "title": "Indexing"}""")).Title);
        Assert.Equal("50%", Assert.IsType<WorkDoneProgressReport>(Progress("""{"kind": "report", "message": "50%"}""")).Message);
        Assert.IsType<WorkDoneProgressEnd>(Progress("""{"kind": "end"}"""));

        var begin = Assert.IsType<WorkDoneProgressBegin>(Progress("""{"title": "Indexing", "percentage": 25, "kind": "begin"}"""));
        Assert.Equal("Indexing", begin.Title);
        Assert.Equal(25u, begin.Percentage);

        Fail<WorkDoneProgressBeginOrReportOrEnd>("""{"kind": "invalid"}""");
        Fail<WorkDoneProgressBeginOrReportOrEnd>("""{"kind": null}""");
        Assert.EndsWith("missing discriminator \"kind\"", Fail<WorkDoneProgressBeginOrReportOrEnd>("""{"message": "missing kind"}"""));

        static object? Progress(string json) => Read<WorkDoneProgressBeginOrReportOrEnd>(json).Value;
    }

    [Fact]
    public void UnmarshalPresenceDiscriminatorUnion()
    {
        TextEditOrInsertReplaceEdit v = Read<TextEditOrInsertReplaceEdit>(
            """{"range": {"start": {"line": 0, "character": 0}, "end": {"line": 0, "character": 1}}, "newText": "x"}""");
        Assert.Null(v.InsertReplaceEdit);
        Assert.Equal("x", v.TextEdit!.NewText);

        v = Read<TextEditOrInsertReplaceEdit>("""
            {
                "insert": {"start": {"line": 0, "character": 0}, "end": {"line": 0, "character": 1}},
                "replace": {"start": {"line": 0, "character": 0}, "end": {"line": 0, "character": 2}},
                "newText": "y"
            }
            """);
        Assert.Null(v.TextEdit);
        Assert.Equal("y", v.InsertReplaceEdit!.NewText);
    }

    [Fact]
    public void UnmarshalStringOrArrayUnion()
    {
        StringOrInlayHintLabelParts v = Read<StringOrInlayHintLabelParts>("\"hello\"");
        Assert.Equal("hello", v.String);
        Assert.Null(v.InlayHintLabelParts);
        v = Read<StringOrInlayHintLabelParts>("""[{"value": "param"}, {"value": ": "}, {"value": "string"}]""");
        Assert.Null(v.String);
        Assert.Equal(["param", ": ", "string"], Array.ConvertAll(v.InlayHintLabelParts!, p => p.Value));
    }

    [Fact]
    public void UnmarshalDocumentEditUnion()
    {
        Assert.IsType<TextDocumentEdit>(Change("""
            {
                "textDocument": {"uri": "file:///a.ts", "version": 1},
                "edits": [{"range": {"start": {"line": 0, "character": 0}, "end": {"line": 0, "character": 0}}, "newText": "x"}]
            }
            """));
        Assert.IsType<TextDocumentEdit>(Change("""{"kind": null, "textDocument": {"uri": "file:///a.ts", "version": 1}, "edits": []}"""));
        Assert.Equal((DocumentUri)"file:///new.ts", Assert.IsType<CreateFile>(Change("""{"kind": "create", "uri": "file:///new.ts"}""")).Uri);
        Assert.Equal((DocumentUri)"file:///new.ts", Assert.IsType<CreateFile>(Change("""{"uri": "file:///new.ts", "kind": "create"}""")).Uri);
        Assert.Equal((DocumentUri)"file:///old.ts", Assert.IsType<RenameFile>(Change("""{"kind": "rename", "oldUri": "file:///old.ts", "newUri": "file:///new.ts"}""")).OldUri);
        Assert.Equal((DocumentUri)"file:///gone.ts", Assert.IsType<DeleteFile>(Change("""{"kind": "delete", "uri": "file:///gone.ts"}""")).Uri);

        static object? Change(string json) => Read<TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile>(json).Value;
    }

    [Fact]
    public void UnmarshalFieldOrdering()
    {
        Location location = Read<Location>("""{"range": {"start": {"line": 1, "character": 2}, "end": {"line": 3, "character": 4}}, "uri": "file:///test.ts"}""");
        Assert.Equal((DocumentUri)"file:///test.ts", location.Uri);
        Assert.Equal(1u, location.Range.Start.Line);
        Assert.Equal(InlayHintKind.Type, Read<InlayHint>("""{"kind": 1, "label": "x", "position": {"line": 0, "character": 0}}""").Kind);
    }

    [Fact]
    public void UnmarshalCompletionItemDataFileName() =>
        Assert.Equal("/src/index.ts", Read<CompletionItemData>("""{"fileName":"/src/index.ts","position":1,"name":"value"}""").FileName);

    [Fact]
    public void UnmarshalEmptyObject()
    {
        Assert.Null(Read<WorkDoneProgressOptions>("{}").WorkDoneProgress);
        Read<InitializationOptions>("{}");
        Read<ClientCapabilities>("{}");
        Read<ServerCapabilities>("{}");
    }

    [Fact]
    public void MarshalOmitsZeroOptionalFields()
    {
        Assert.Equal("""{"position":{"line":0,"character":0},"label":"x"}""", Marshal(new InlayHint { Label = "x" }));
        Assert.Equal("""{"startLine":1,"endLine":10}""", Marshal(new FoldingRange { StartLine = 1, EndLine = 10 }));
    }

    /// <summary>Go has a type per literal; here only a structure has them.</summary>
    [Fact]
    public void LiteralTypes()
    {
        Assert.Equal("""{"kind":"create","uri":"file:///a"}""", Marshal(new CreateFile { Uri = (DocumentUri)"file:///a" }));
        Read<CreateFile>("""{"kind":"create","uri":"file:///a"}""");
        Assert.Contains("expected StringLiteralCreate value \"create\", got \"delete\"", Fail<CreateFile>("""{"kind":"delete","uri":"file:///a"}"""));
        Fail<CreateFile>("""{"kind":42,"uri":"file:///a"}""");
    }

    [Fact]
    public void EnumStringValues()
    {
        Assert.Equal("Type", InlayHintKind.Type.String());
        Assert.Equal("Parameter", InlayHintKind.Parameter.String());
        Assert.Equal("File", SymbolKind.File.String());
        Assert.Equal("Function", SymbolKind.Function.String());
        Assert.Equal("Variable", SymbolKind.Variable.String());
        Assert.Contains("999", ((InlayHintKind)999).String());
    }

    [Fact]
    public void RoundTrips()
    {
        var range = new Range(new(1, 2), new(3, 4));
        RoundTrip(range, """{"start":{"line":1,"character":2},"end":{"line":3,"character":4}}""");
        RoundTrip(new TextEdit { Range = range, NewText = "hello" }, """{"range":{"start":{"line":1,"character":2},"end":{"line":3,"character":4}},"newText":"hello"}""");
        RoundTrip(new MarkupContent { Kind = MarkupKind.Markdown, Value = "**x**" }, """{"kind":"markdown","value":"**x**"}""");
        RoundTrip(
            new DidChangeConfigurationParams { Settings = new Dictionary<string, object?> { ["js/ts"] = new Dictionary<string, object?> { ["x"] = 1.0 } } },
            """{"settings":{"js/ts":{"x":1}}}""");
        RoundTrip(new DidChangeConfigurationParams(), """{"settings":null}""");
        RoundTrip(
            new CompletionItem { Label = "pageXOffset", Kind = CompletionItemKind.Field, SortText = "15", InsertTextFormat = InsertTextFormat.PlainText },
            """{"label":"pageXOffset","kind":5,"sortText":"15","insertTextFormat":1}""");
        RoundTrip(new ParameterInformation { Label = "p: number" }, """{"label":"p: number"}""");
        Assert.Equal((0u, 4u), RoundTrip(new ParameterInformation { Label = (0u, 4u) }, """{"label":[0,4]}""").Label.Tuple);
    }

    [Fact]
    public void StrictnessMissingRequired()
    {
        Assert.Contains("missing required properties", Fail<TextEdit>("""{"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":1}}}"""));
        Assert.Contains("missing required properties", Fail<Range>("""{"start":{"line":0,"character":0}}"""));
        Assert.Contains("missing required properties", Fail<Position>("""{"line":0}"""));
    }

    [Fact]
    public void StrictnessNotObject() => Assert.Contains("expected object start", Fail<TextEdit>("\"oops\""));

    private static RawJson Raw(string json) => new(Encoding.UTF8.GetBytes(json));

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("null", true)]
    [InlineData("{}", true)]
    public void UnmarshalParamsRequiresNoParams(string? json, bool wantErr)
    {
        (_, Exception? err) = new RequestMessage { Params = json is null ? null : Raw(json) }.UnmarshalParams<NoParams>();
        Assert.Equal(wantErr, GoErrors.Is(err, LspErrorCode.InvalidParams));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("null", true)]
    [InlineData("5", true)]
    [InlineData("\"x\"", true)]
    [InlineData("""{"settings":{"x":1}}""", false)]
    public void UnmarshalParamsRequiresParams(string? json, bool wantErr)
    {
        (DidChangeConfigurationParams value, Exception? err) = new RequestMessage { Params = json is null ? null : Raw(json) }.UnmarshalParams<DidChangeConfigurationParams>();
        Assert.Equal(wantErr, GoErrors.Is(err, LspErrorCode.InvalidParams));
        if (!wantErr)
        {
            Assert.NotNull(value.Settings);
        }
    }
}

// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Lsp;

/// <summary>The rest of the session and all handlers are tested by tests/TsSharp.Fourslash.</summary>
public sealed class SingleProjectSessionTests
{
    private static readonly DocumentUri s_main = (DocumentUri)"file:///main.ts";

    private static SingleProjectSession NewSession(params (string name, string text)[] files)
    {
        var map = new Dictionary<string, MapFile>();
        foreach ((string name, string text) in files) map[name] = new MapFile { Data = Encoding.UTF8.GetBytes(text) };
        return new SingleProjectSession(TsPathUtil.RootedDirectoryPathFromNormalized("/"),
            Bundled.BundledUtil.WrapFS(VfsTestUtil.FromMap(map, CaseSensitivity.CaseSensitive)), PositionEncodingKind.UTF16, null);
    }

    private static void Open(SingleProjectSession session, DocumentUri uri, string text) => session.DidOpen(new DidOpenTextDocumentParams
    {
        TextDocument = new TextDocumentItem { Uri = uri, LanguageId = LanguageKind.TypeScript, Version = 1, Text = text },
    });

    private static void Insert(SingleProjectSession session, DocumentUri uri, uint line, uint character, string text)
    {
        var position = new Position { Line = line, Character = character };
        session.DidChange(new DidChangeTextDocumentParams
        {
            TextDocument = new VersionedTextDocumentIdentifier { Uri = uri, Version = 2 },
            ContentChanges = [new TextDocumentContentChangePartial { Range = new TsSharp.Lsp.LsProto.Range { Start = position, End = position }, Text = text }],
        });
    }

    /// <summary>The codes of the errors, through the table of handlers.</summary>
    private static string Errors(SingleProjectSession session, DocumentUri uri)
    {
        RequestMessage request = Methods.TextDocumentDiagnosticInfo.NewRequestMessage(TsSharp.JsonRpc.JsonRpcUtil.NewIDInt(1),
            new DocumentDiagnosticParams { TextDocument = new TextDocumentIdentifier { Uri = uri } });
        ResponseMessage response = RequestHandlers.Find(Method.TextDocumentDiagnostic)!(session, Context.Background, request);
        Assert.Null(response.Error);
        (DocumentDiagnosticResponse result, Exception? err) = Methods.TextDocumentDiagnosticInfo.UnmarshalResult(response.Result);
        Assert.Null(err);
        var codes = new List<string>();
        foreach (Diagnostic diagnostic in result.FullDocumentDiagnosticReport!.Items)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error) codes.Add($"{diagnostic.Code!.Value.Integer}@{diagnostic.Range.Start.Line}");
        }
        return string.Join(' ', codes);
    }

    [Fact]
    public void EditsGiveANewProgram()
    {
        using SingleProjectSession session = NewSession(("/other.ts", "export const x = 1;"));
        Open(session, s_main, "import { x } from './other';\nconst y: string = 'é';\n");
        Program first = session.GetLanguageService(s_main).GetProgram();
        Assert.Same(first, session.GetLanguageService(s_main).GetProgram());
        Assert.Equal("", Errors(session, s_main));

        // Only the text changes: the other files are shared.
        Insert(session, s_main, 1, 21, " + x; x = ''");
        Assert.Equal("2632@1", Errors(session, s_main));
        Program second = session.GetLanguageService(s_main).GetProgram();
        Assert.NotSame(first, second);
        Assert.Same(File(first, "/other.ts"), File(second, "/other.ts"));

        // The imports change.
        Insert(session, s_main, 0, 0, "import './missing';\n");
        Assert.Equal("2882@0 2632@2", Errors(session, s_main));
        Assert.Same(File(first, "/other.ts"), File(session.GetLanguageService(s_main).GetProgram(), "/other.ts"));
    }

    [Fact]
    public void OpenFilesShadowTheDisk()
    {
        using SingleProjectSession session = NewSession(("/other.ts", "export const x = 1;"));
        Open(session, s_main, "import { x } from './other';\nx.length;");
        Assert.Equal("2339@1", Errors(session, s_main));
        var other = (DocumentUri)"file:///other.ts";
        Open(session, other, "export const x = '';");
        Assert.Equal("", Errors(session, s_main));
        session.DidClose(new DidCloseTextDocumentParams { TextDocument = new TextDocumentIdentifier { Uri = other } });
        Assert.Equal("2339@1", Errors(session, s_main));
    }

    [Fact]
    public void AClosedFileCanBeAskedFor()
    {
        using SingleProjectSession session = NewSession(("/closed.ts", "let a: number = '';"));
        Open(session, s_main, "");
        Assert.Equal("2322@0", Errors(session, (DocumentUri)"file:///closed.ts"));
        Assert.Throws<InvalidOperationException>(() => session.GetLanguageService((DocumentUri)"file:///nothing.ts"));
    }

    [Fact]
    public void AConfiguredProjectIsNotPortedYet()
    {
        using SingleProjectSession session = NewSession(("/tsconfig.json", "{}"));
        Open(session, s_main, "");
        Assert.Throws<NotImplementedException>(() => session.GetLanguageService(s_main));
    }

    private static TsSharp.Ast.SourceFile? File(Program program, string name) => program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(name));
}

// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices;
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

    /// <summary>The codes and lines of the errors.</summary>
    private static string Errors(SingleProjectSession session, DocumentUri uri) => ErrorsOf(session.GetLanguageService(uri), uri);

    private static string ErrorsOf(LanguageService service, DocumentUri uri)
    {
        (DocumentDiagnosticResponse result, Exception? err) = service.ProvideDiagnostics(Context.Background, uri);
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
        Assert.Throws<NoProjectException>(() => session.GetLanguageService((DocumentUri)"file:///nothing.ts"));
    }

    [Fact]
    public void ASnapshotStaysAsItWas()
    {
        using SingleProjectSession session = NewSession();
        Open(session, s_main, "const x: string = 1;");
        ILanguageServiceSession before = session.GetSnapshot(s_main);
        Insert(session, s_main, 0, 18, "'' + ");
        Assert.Equal("", Errors(session, s_main));
        session.DidClose(new DidCloseTextDocumentParams { TextDocument = new TextDocumentIdentifier { Uri = s_main } });
        Assert.Equal("2322@0", ErrorsOf(before.GetLanguageService(s_main), s_main));
    }

    /// <summary>A program is large: only those of requests that still run may be kept. (Once, each kept the one before it.)</summary>
    [Fact]
    public void OldProgramsAreNotKept()
    {
        using SingleProjectSession session = NewSession(("/tsconfig.json", "{}"), ("/main.ts", ""), ("/other.ts", "export const x = 1;"));
        Open(session, s_main, "import { x } from './other';\n");
        var programs = new List<WeakReference>();
        for (int i = 0; i < 6; i++) EditAndAsk(i);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Single(programs, static program => program.IsAlive);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void EditAndAsk(int i)
        {
            // Some edits change the imports.
            Insert(session, s_main, 1, 0, i % 3 == 2 ? "import './missing';\n" : "x;");
            Errors(session, s_main);
            programs.Add(new WeakReference(session.GetLanguageService(s_main).GetProgram()));
        }
    }

    /// <summary>The nearest config that has the file, what it references, and those above it.</summary>
    [Theory]
    [InlineData("/a/src/x.ts", "/a/tsconfig.json")]
    [InlineData("/a/test/x.ts", "/a/tsconfig.test.json")]
    [InlineData("/a/scripts/x.ts", "/tsconfig.json")]
    [InlineData("/b/x.js", "/b/jsconfig.json")]
    [InlineData("/b/imported.ts", "/b/jsconfig.json")]
    [InlineData("/c/x.ts", "")]
    public void AFileHasTheProjectThatIncludesIt(string file, string config)
    {
        using SingleProjectSession session = NewSession(
            ("/tsconfig.json", """{ "include": ["a/scripts"] }"""),
            ("/a/tsconfig.json", """{ "include": ["src"], "references": [{ "path": "tsconfig.test.json" }] }"""),
            ("/a/tsconfig.test.json", """{ "include": ["test"], "compilerOptions": { "composite": true } }"""),
            ("/a/src/x.ts", ""), ("/a/test/x.ts", ""), ("/a/scripts/x.ts", ""),
            ("/b/jsconfig.json", """{ "include": ["*.js"] }"""),
            ("/b/x.js", "import './imported'"), ("/b/imported.ts", "export {}"), ("/c/x.ts", ""));
        var uri = (DocumentUri)("file://" + file);
        Open(session, uri, session.GetSnapshot(uri).GetLanguageService(uri).GetProgram().GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(file))!.Text());
        Assert.Equal(config, session.GetLanguageService(uri).GetProgram().CommandLine().ConfigName().AsString());
    }

    [Fact]
    public void ChangesOnDiskAreSeen()
    {
        var map = new Dictionary<string, string> { ["/tsconfig.json"] = "{}", ["/main.ts"] = "import { x } from './other'; x.length;", ["/other.ts"] = "export const x = 1;" };
        TsSharp.Vfs.IFS fs = VfsTestUtil.FromMap(map, CaseSensitivity.CaseSensitive);
        using var session = new SingleProjectSession(TsPathUtil.RootedDirectoryPathFromNormalized("/"), Bundled.BundledUtil.WrapFS(fs), PositionEncodingKind.UTF16, null)
        {
            WatchedDirectories = [TsPathUtil.RootedDirectoryPathFromNormalized("/")],
        };
        Open(session, s_main, map["/main.ts"]);
        Assert.Equal("2339@0", Errors(session, s_main));

        Write("/other.ts", "export const x = '';", FileChangeType.Changed);
        Assert.Equal("", Errors(session, s_main));

        Write("/tsconfig.json", """{ "compilerOptions": { "noLib": true } }""", FileChangeType.Changed);
        Assert.True(session.GetLanguageService(s_main).GetProgram().Options().NoLib.IsTrue());

        Write("/new.ts", "", FileChangeType.Created);
        Assert.NotNull(File(session.GetLanguageService(s_main).GetProgram(), "/new.ts"));

        Assert.Null(fs.Remove(TsPathUtil.RootedFilePathFromNormalized("/other.ts").AsPath()));
        Tell("/other.ts", FileChangeType.Deleted);
        Assert.Null(File(session.GetLanguageService(s_main).GetProgram(), "/other.ts"));

        void Write(string file, string text, FileChangeType type)
        {
            Assert.Null(fs.WriteFile(TsPathUtil.RootedFilePathFromNormalized(file), text));
            Tell(file, type);
        }
        void Tell(string file, FileChangeType type) =>
            session.DidChangeWatchedFiles(new DidChangeWatchedFilesParams { Changes = [new FileEvent { Uri = (DocumentUri)("file://" + file), Type = type }] });
    }

    private static TsSharp.Ast.SourceFile? File(Program program, string name) => program.GetSourceFile(TsPathUtil.RootedFilePathFromNormalized(name));
}

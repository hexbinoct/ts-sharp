// Ported from TypeScript v7.1.2: tsc/internal/ls/change/trackerimpl_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Parsing;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Xunit;
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;
using SpanKind = TsSharp.SpanMapping.Kind;

namespace TsSharp.Tests.LanguageServices;

public sealed class ChangeTrackerTests
{
    [Fact]
    public void TextEditsConflictAtSameInsertionPointAcrossProjections()
    {
        var position = new Position(1, 2);
        var a = new TextEdit { Range = new Range(position, position), NewText = "a" };
        var b = new TextEdit { Range = new Range(position, position), NewText = "b" };

        // different insertions at the same position across projections should conflict
        Assert.True(Tracker.textEditsConflict(a, b, true));
        // insertions at the same position within one projection should retain their existing ordering
        Assert.False(Tracker.textEditsConflict(a, b, false));
    }

    // ---- not in the Go tests -------------------------------------------------------------------------------------
    // Go has no other test here (fourslash covers the tracker). What follows was compared with Go: the same operations
    // on the nodes of 1,118 of the reference's test cases give the same edits.

    private static readonly RootedFilePath fileName = (RootedFilePath)"/test.ts";

    private static SourceFile Parse(string text, string pathKey = "/test.ts") =>
        ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = fileName, PathKey = (PathKey)pathKey }, text, ScriptKind.TS);

    private static Tracker NewTracker(string originalText, bool utf8 = false)
    {
        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(originalText);
        return new Tracker(
            Context.Background,
            new CompilerOptions { NewLine = NewLineKind.LF },
            UserPreferences.Default.FormatCodeSettings,
            new Converters(utf8 ? PositionEncodingKind.UTF8 : PositionEncodingKind.UTF16, _ => lineMap));
    }

    private static string Apply(string text, TextEdit[] edits)
    {
        int[] lineStarts = LsConvUtil.ComputeLSPLineStarts(text).LineStarts;
        int Offset(Position p) => lineStarts[(int)p.Line] + (int)p.Character;
        var result = new StringBuilder();
        int last = 0;
        foreach (TextEdit edit in edits)
        {
            result.Append(text, last, Offset(edit.Range.Start) - last).Append(edit.NewText);
            last = Offset(edit.Range.End);
        }
        return result.Append(text, last, text.Length - last).ToString();
    }

    private static string Change(string text, Action<Tracker, SourceFile> change)
    {
        SourceFile file = Parse(text);
        Tracker tracker = NewTracker(text);
        change(tracker, file);
        (Dictionary<RootedFilePath, TextEdit[]> changes, RootedFilePath[] unmappable) = tracker.GetChanges();
        Assert.Empty(unmappable);
        return changes.TryGetValue(fileName, out TextEdit[] edits) ? Apply(text, edits) : text;
    }

    /// <summary>The first node of the kind whose text has the content.</summary>
    private static Node Find(SourceFile file, Kind kind, string content = "")
    {
        Node found = null;
        bool Visit(Node node)
        {
            if (node.Kind == kind && file.Text()[node.Pos()..node.End()].Contains(content, StringComparison.Ordinal))
            {
                found = node;
                return true;
            }
            return node.ForEachChild(Visit);
        }
        file.ForEachChild(Visit);
        Assert.NotNull(found);
        return found;
    }

    [Theory]
    [InlineData("function f(a, b, c) {}", Kind.Parameter, "a", "function f(b, c) {}")]
    [InlineData("function f(a, b, c) {}", Kind.Parameter, "b", "function f(a, c) {}")]
    [InlineData("function f(a, b, c) {}", Kind.Parameter, "c", "function f(a, b) {}")]
    [InlineData("x => 1", Kind.Parameter, "x", "()=> 1")]
    [InlineData("const [a, b, c] = d;", Kind.BindingElement, "b", "const [a,, c] = d;")]
    [InlineData("const { a, b, c } = d;", Kind.BindingElement, "b", "const { a, c } = d;")]
    [InlineData("import { a } from 'x';\nb;", Kind.ImportSpecifier, "a", "b;")]
    [InlineData("import d, { a } from 'x';\nb;", Kind.ImportSpecifier, "a", "import d from 'x';\nb;")]
    [InlineData("import d, * as a from 'x';\nb;", Kind.Identifier, "d", "import * as a from 'x';\nb;")]
    [InlineData("// header\nimport 'x';\nimport 'y';\n", Kind.ImportDeclaration, "x", "// header\nimport 'y';\n")]
    [InlineData("a;\n/** doc */\nfunction f() {}\nb;", Kind.FunctionDeclaration, "f", "a;\nb;")]
    [InlineData("for (const x of y) {}", Kind.VariableDeclaration, "x", "for (const {} of y) {}")]
    [InlineData("try {} catch (e) {}", Kind.VariableDeclaration, "e", "try {} catch{}")]
    [InlineData("let a = 1, b = 2;", Kind.VariableDeclaration, "b", "let a = 1;")]
    [InlineData("f(\n    a,\n    b,\n    c\n);", Kind.Identifier, "b", "f(\n    a,\n    c\n);")]
    public void Delete(string text, Kind kind, string content, string expected) =>
        Assert.Equal(expected, Change(text, (tracker, file) => tracker.Delete(file, Find(file, kind, content))));

    [Fact]
    public void Delete_SeveralInOneList() =>
        Assert.Equal("import { a } from 'x';", Change("import { a, b, c } from 'x';", static (tracker, file) =>
        {
            tracker.Delete(file, Find(file, Kind.ImportSpecifier, "c"));
            tracker.Delete(file, Find(file, Kind.ImportSpecifier, "b"));
        }));

    [Theory]
    [InlineData("f(a, b);", "a", "f(a, zz, b);")]
    [InlineData("f(a, b);", "b", "f(a, b, zz);")]
    [InlineData("f(\n  a,\n  b // last\n);", "a", "f(\n  a,\n  zz,\n  b // last\n);")]
    [InlineData("f(\n  a,\n  b // last\n);", "b", "f(\n  a,\n  b, // last // last\n  zz\n);")] // As in Go: the printer finds the comment after the position of the new comma.
    [InlineData("f(\r\n  a,\r\n  b\r\n);", "b", "f(\r\n  a,\r\n  b,\n  zz\r\n);")]
    public void InsertNodeInListAfter(string text, string after, string expected) =>
        Assert.Equal(expected, Change(text, (tracker, file) =>
            tracker.InsertNodeInListAfter(file, Find(file, Kind.Identifier, after), tracker.NodeFactory.NewIdentifier("zz"))));

    [Fact]
    public void InsertStatements()
    {
        static Node Statement(Tracker tracker, string name) => tracker.NodeFactory.NewExpressionStatement(tracker.NodeFactory.NewIdentifier(name));

        const string text = "function f() {\n    a;\n    b\n}\n";
        Assert.Equal("function f() {\n    a;\n    zz;\n    b\n}\n", Change(text, static (tracker, file) =>
            tracker.InsertNodeAfter(file, Find(file, Kind.ExpressionStatement, "a"), Statement(tracker, "zz"))));
        Assert.Equal("function f() {\n    a;\n    b;\n    zz;\n}\n", Change(text, static (tracker, file) =>
            tracker.InsertNodeAfter(file, Find(file, Kind.ExpressionStatement, "b"), Statement(tracker, "zz"))));
        Assert.Equal("function f() {\n    zz;\n\n    a;\n    b\n}\n", Change(text, static (tracker, file) =>
            tracker.InsertNodeBefore(file, Find(file, Kind.ExpressionStatement, "a"), Statement(tracker, "zz"), true, LeadingTriviaOption.None)));
        Assert.Equal("/*! pinned */\n\nyy;\nzz;\na;\n", Change("/*! pinned */\na;\n", static (tracker, file) =>
            tracker.InsertAtTopOfFile(file, [Statement(tracker, "yy"), Statement(tracker, "zz")], false)));
        Assert.Equal("#!/bin/node\n\nyy;\nzz;\na;\n", Change("#!/bin/node\na;\n", static (tracker, file) =>
            tracker.InsertAtTopOfFile(file, [Statement(tracker, "yy"), Statement(tracker, "zz")], false)));
        // As in Go: the formatter gets the options as they came, not those adapted to a file without semicolons.
        Assert.Equal("yy;\nzz;\n\na\nb\n", Change("a\nb\n", static (tracker, file) =>
            tracker.InsertAtTopOfFile(file, [Statement(tracker, "yy"), Statement(tracker, "zz")], true)));
    }

    [Fact]
    public void InsertMembers()
    {
        static Node Property(Tracker tracker, string name) =>
            tracker.NodeFactory.NewPropertyDeclaration(null, tracker.NodeFactory.NewIdentifier(name), null, tracker.NodeFactory.NewKeywordTypeNode(Kind.StringKeyword), null);

        Assert.Equal("class C {\n    x: string;\n    y: string;\n}", Change("class C {}", static (tracker, file) =>
        {
            tracker.InsertMemberAtStart(file, file.Statements.Nodes[0], Property(tracker, "x"));
            tracker.InsertMemberAtStart(file, file.Statements.Nodes[0], Property(tracker, "y"));
        }));
        Assert.Equal("class C {\n  x: string;\n  a;\n}", Change("class C {\n  a;\n}", static (tracker, file) =>
            tracker.InsertMemberAtStart(file, file.Statements.Nodes[0], Property(tracker, "x"))));
    }

    [Theory]
    [InlineData("x => x", Kind.ArrowFunction, "(x): string => x")]
    [InlineData("function f(a) {}", Kind.FunctionDeclaration, "function f(a): string {}")]
    [InlineData("function f(a?) {}", Kind.Parameter, "function f(a?: string) {}")]
    [InlineData("let a!, b;", Kind.VariableDeclaration, "let a!: string, b;")]
    public void TypeAnnotation(string text, Kind kind, string expected) =>
        Assert.Equal(expected, Change(text, (tracker, file) =>
        {
            Node node = Find(file, kind);
            if (kind == Kind.ArrowFunction)
            {
                tracker.ParenthesizeArrowParameters(file, node);
            }
            Assert.True(tracker.TryInsertTypeAnnotation(file, node, tracker.NodeFactory.NewKeywordTypeNode(Kind.StringKeyword)));
        }));

    [Fact]
    public void TextRanges_AreInTheUnitsOfTheClient()
    {
        const string text = "const é = '\U0001F600'; a;";
        SourceFile file = Parse(text);
        foreach (bool utf8 in (bool[])[false, true])
        {
            Tracker tracker = NewTracker(text, utf8);
            tracker.ReplaceNode(file, Find(file, Kind.ExpressionStatement).Expression(), tracker.NodeFactory.NewIdentifier("b"));
            uint start = utf8 ? 19u : 16u;
            TextEdit edit = Assert.Single(tracker.GetChanges().changes[fileName]);
            Assert.Equal(new Range(new Position(0, start), new Position(0, start + 1)), edit.Range);
            Assert.Equal("b", edit.NewText);
        }
    }

    [Fact]
    public void OverlappingChanges()
    {
        SourceFile file = Parse("abcdef;");
        Tracker tracker = NewTracker("abcdef;");
        tracker.DeleteRange(file, new TextRange(0, 3));
        tracker.DeleteRange(file, new TextRange(2, 4));
        Assert.Throws<InvalidOperationException>(() => tracker.GetChanges());
    }

    /// <summary>A file whose text is made from the original: each segment is copied from there.</summary>
    private static SourceFile Mapped(string original, string text, string pathKey, params Segment[] segments)
    {
        SourceFile file = Parse(text, pathKey);
        file.SetContentMapperInfo(new ContentMapperSourceFileInfo { OriginalText = original, ContentMapper = "mapper", SpanMap = SpanMapUtil.New(segments) });
        return file;
    }

    private static Segment Verbatim(int virtualStart, int originalStart, int length) => new()
    {
        VirtualStart = virtualStart,
        VirtualEnd = virtualStart + length,
        OriginalStart = originalStart,
        OriginalEnd = originalStart + length,
        Kind = SpanKind.Verbatim,
        Features = Feature.All,
    };

    [Fact]
    public void ContentMapped()
    {
        const string original = "<script>\n  a;\n</script>";
        const string text = "synthesized;\na;\n";
        SourceFile file = Mapped(original, text, "/test.ts", Verbatim(13, 11, 3));

        // An edit in text that comes from the original is made there.
        Tracker tracker = NewTracker(original);
        tracker.ReplaceNode(file, file.Statements.Nodes[1].Expression(), tracker.NodeFactory.NewIdentifier("b"));
        tracker.InsertAtTopOfFile(file, [tracker.NodeFactory.NewExpressionStatement(tracker.NodeFactory.NewIdentifier("top"))], false);
        (Dictionary<RootedFilePath, TextEdit[]> changes, RootedFilePath[] unmappable) = tracker.GetChanges();
        Assert.Empty(unmappable);
        // The insertion is not at the start of the file, so it has a line break before it; the rest of the line gets its indentation back.
        Assert.Equal("<script>\n  \ntop;\n  b;\n</script>", Apply(original, changes[fileName]));

        // One edit in synthesized text takes the others of the file with it.
        tracker = NewTracker(original);
        tracker.ReplaceNode(file, file.Statements.Nodes[1].Expression(), tracker.NodeFactory.NewIdentifier("b"));
        tracker.DeleteRange(file, new TextRange(0, 3));
        (changes, unmappable) = tracker.GetChanges();
        Assert.Empty(changes);
        Assert.Equal([fileName], unmappable);
    }

    [Fact]
    public void ContentMapped_SeveralProjections()
    {
        const string original = "a; b;";
        SourceFile first = Mapped(original, "a; b;", "/test.ts", Verbatim(0, 0, 5));
        SourceFile second = Mapped(original, "/**/a; b;", "/test.ts::2", Verbatim(4, 0, 5));

        // The same edit from both is made once.
        Tracker tracker = NewTracker(original);
        tracker.DeleteRange(first, new TextRange(0, 3));
        tracker.DeleteRange(second, new TextRange(4, 7));
        (Dictionary<RootedFilePath, TextEdit[]> changes, RootedFilePath[] unmappable) = tracker.GetChanges();
        Assert.Empty(unmappable);
        Assert.Equal("b;", Apply(original, changes[fileName]));

        // Different edits at the same place are not made at all.
        tracker = NewTracker(original);
        tracker.InsertText(first, new Position(0, 3), "x");
        tracker.InsertText(second, new Position(0, 3), "y");
        (changes, unmappable) = tracker.GetChanges();
        Assert.Empty(changes);
        Assert.Equal([fileName], unmappable);
    }
}

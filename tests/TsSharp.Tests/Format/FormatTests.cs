// Ported from TypeScript v7.1.2: tsc/internal/format/format_test.go, indent_test.go and indent_getindentation_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The tests from SpacesThatAreNotAscii on have no counterpart in Go. Their expected results are those of the Go formatter
// (the format mode of tools/oracle compares both over whole corpora; these were taken from its output).
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Baselines.Tsc;
using TsSharp.Core;
using TsSharp.Execute;
using TsSharp.Execute.Tsc;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Format;

public class FormatTests
{
    [Theory]
    [InlineData("1;")]
    [InlineData("console.log('hello');")]
    [InlineData("if (true) { }")]
    [InlineData("class A {\n    // Class Contents Go Here\n}")]
    [InlineData("class A {\n    // Class Contents Go Here\n}\n")]
    [InlineData("if (true) {}")]
    [InlineData("module M { }")]
    [InlineData("enum E { A, B }")]
    public void TestFormatNoTrailingSpace(string text)
    {
        // Formatting should not add trailing whitespace at end of file
        foreach (var line in FormatTestUtil.FormatDocument(text, FormatTestUtil.BaseSettings).Split('\n'))
        {
            Assert.Equal(line.TrimEnd(' ', '\t'), line);
        }
    }

    [Fact]
    public void TestGetContainingList_NamedImports()
    {
        var sourceFile = FormatTestUtil.Parse("import type {\n    AAA,\n    BBB,\n} from \"./bar\";");

        // Find ImportSpecifier nodes (AAA and BBB)
        var importSpecifiers = new List<Node>();
        void collect(Node node) => node.ForEachChild(child =>
        {
            if (child.Kind == Kind.ImportSpecifier)
            {
                importSpecifiers.Add(child);
            }
            collect(child);
            return false;
        });
        collect(sourceFile.AsNode());
        Assert.Equal(2, importSpecifiers.Count);

        // Test GetContainingList for each import specifier
        foreach (var specifier in importSpecifiers)
        {
            var list = FormatUtil.GetContainingList(specifier, sourceFile);
            Assert.NotNull(list);
            Assert.Equal(2, list.Nodes.Length);
        }
    }

    [Fact]
    public void TestGetIndentationForNamedImportsPosition()
    {
        var sourceFile = FormatTestUtil.Parse("import {\n    type SomeInterface,\n} from \"./exports.js\";");

        // The getAdjustedStartPosition with LeadingTriviaOptionNone returns line start.
        var lineStart = FormatUtil.GetLineStartPositionForPosition(14, sourceFile); // 14 is somewhere in "    type"
        Assert.Equal(9, lineStart);
        Assert.Equal(4, FormatUtil.GetIndentation(lineStart, sourceFile, LsUtilities.GetDefaultFormatCodeSettings(), true));
    }

    [Theory]
    // Only ASCII white space is trimmed: Go looks at single UTF-8 bytes.
    [InlineData("a;\u00A0  \nb;", "a;\u00A0\nb;")]
    [InlineData("a; \u00A0\nb;", "a; \u00A0\nb;")]
    [InlineData("a;\u3000\nb;", "a;\u3000\nb;")]
    [InlineData("a; \t\v\f\nb;", "a;\nb;")]
    // All white space counts as indentation, one column per character.
    [InlineData("{\n\u3000a;\n}", "{\n    a;\n}")]
    [InlineData("{\n\u00A0\u00A0\u00A0\u00A0a;\n}", "{\n    a;\n}")]
    // The last line of white space in a comment that is moved: the multi-byte character belongs to it, an ASCII one does not.
    [InlineData("{\n/*\n \u00A0\nx */\na;\n}", "{\n    /*\n      \n    x */\n    a;\n}")]
    // Characters outside the BMP before a token on the same line.
    [InlineData("{\n\"\U0001F600\";/*\U0001F600*/a;\n}", "{\n    \"\U0001F600\";/*\U0001F600*/a;\n}")]
    [InlineData("a;  \r\n\r\n   b;  \rd;", "a;\r\n\r\nb;\rd;")]
    public void SpacesThatAreNotAscii(string text, string want) =>
        Assert.Equal(want, FormatTestUtil.FormatDocument(text, LsUtilities.GetDefaultFormatCodeSettings()));

    [Fact]
    public void FormatOnEnterKeepsTheIndentationOfAnEmptyLine()
    {
        var text = "function f() {\nreturn 1;\n    \n}";
        var position = text.IndexOf("    ", System.StringComparison.Ordinal) + 4;
        var edits = FormatUtil.FormatOnEnter(FormatTestUtil.WithSettings(LsUtilities.GetDefaultFormatCodeSettings()), FormatTestUtil.Parse(text), position);
        Assert.Equal("function f() {\n    return 1;\n    \n}", FormatTestUtil.Apply(text, edits));
    }

    [Fact]
    public void WhiteSpaceBeforeALineSeparatorAfterACommentIsTrimmed()
    {
        // The line break U+2028 has three bytes, and Go goes on one byte after the comment, which is still on its line.
        var text = "// a\t \u2028\n// b";
        var edits = FormatUtil.FormatOnEnter(FormatTestUtil.WithSettings(LsUtilities.GetDefaultFormatCodeSettings()), FormatTestUtil.Parse(text), 8);
        Assert.Equal("// a\u2028\n// b", FormatTestUtil.Apply(text, edits));
    }

    [Fact]
    public void FmtMainFormatsAFile()
    {
        var input = new TscCase();
        input.Files.Add(("/home/src/workspaces/project/a.ts", "let  x=1;", null));
        var sys = TestSys.newTestSys(input, false);
        Assert.Equal(ExitStatus.Success, ExecuteUtil.fmtMain(sys, "a.ts", "b.ts"));
        var (text, ok) = sys.FS().ReadFile(TsPathUtil.RootedFilePathFromNormalized("/home/src/workspaces/project/b.ts"));
        Assert.True(ok);
        Assert.Equal("let x = 1;", text);

        sys.clearOutput();
        Assert.Equal(ExitStatus.NotImplemented, ExecuteUtil.fmtMain(sys, "c.ts", "c.ts"));
        Assert.Contains("File not found: /home/src/workspaces/project/c.ts", sys.currentWrite.ToString(), System.StringComparison.Ordinal);
    }

    [Fact]
    public void FormattingTwiceUsesTheCachedScannerCorrectly()
    {
        var settings = LsUtilities.GetDefaultFormatCodeSettings();
        Assert.Equal("let x = 1;", FormatTestUtil.FormatDocument("let  x=1;", settings));
        Assert.Equal("let x = <a b={1} />;", FormatTestUtil.FormatDocument("let  x=<a b={ 1 }/>;", settings, "/test.tsx", ScriptKind.TSX));
        Assert.Equal("let x = <a>b;", FormatTestUtil.FormatDocument("let  x=< a >b;", settings));
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/format/comment_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsUtil;
using Xunit;

namespace TsSharp.Tests.Format;

public class CommentTests
{
    private static readonly FormatCodeSettings s_tabs = FormatTestUtil.BaseSettings with
    {
        ConvertTabsToSpaces = Tristate.TSFalse,
        InsertSpaceBeforeTypeAnnotation = Tristate.TSTrue,
    };

    [Fact]
    public void FormatCommentIssueReproduction()
    {
        var settings = FormatTestUtil.BaseSettings with { BaseIndentSize = 4, InsertSpaceBeforeTypeAnnotation = Tristate.TSTrue };

        // Original code that causes the bug
        var originalText = "class C {\n    /**\n     *\n    */\n    async x() {}\n}";

        // Apply formatting once
        var firstFormatted = FormatTestUtil.FormatDocument(originalText, settings);

        // Check that the asterisk is not corrupted
        Assert.DoesNotContain("*/\n   /", firstFormatted);
        Assert.Contains("*/", firstFormatted);
        Assert.Contains("async", firstFormatted);

        // Apply formatting a second time to test stability
        var secondFormatted = FormatTestUtil.FormatDocument(firstFormatted, settings);

        // Check that second formatting doesn't introduce corruption
        Assert.DoesNotContain(" sync x()", secondFormatted);
        Assert.Contains("async", secondFormatted);
    }

    [Fact]
    public void FormatJSDocWithTabIndentation()
    {
        // Original code with tab indentation (tabs represented as \t)
        var originalText = "class Foo {\n\t/**\n\t * @param {string} argument - This is a param description.\n\t */\n\texample(argument) {\nconsole.log(argument);\n\t}\n}";
        var formatted = FormatTestUtil.FormatDocument(originalText, s_tabs);

        // Check that tabs come before spaces (not spaces before tabs)
        // The comment lines should have format: tab followed by space and asterisk
        // NOT: space followed by tab and asterisk
        Assert.DoesNotContain(" \t*", formatted);
        Assert.Contains("\t *", formatted);

        // Verify console.log is properly indented with tabs
        Assert.Contains("\t\tconsole.log", formatted);
    }

    [Fact]
    public void FormatCommentInsideMultiLineArgumentList()
    {
        var originalText = "console.log(\n\t\"a\",\n\t// the second arg\n\t\"b\"\n);";
        var formatted = FormatTestUtil.FormatDocument(originalText, s_tabs);

        Assert.Contains("\t// the second arg", formatted);
        Assert.DoesNotContain("\n// the second arg", formatted);
    }

    // Also the regression test for issue #1928 - panic when formatting chained method call with comment. That code
    // caused a panic with "strings: negative Repeat count" because tokenIndentation was -1 and was being used directly
    // for indentation. (Two subtests with the same text in Go.)
    [Fact]
    public void FormatCommentInChainedMethodCalls()
    {
        var originalText = "foo\n\t.bar()\n\t// A second call\n\t.baz();";
        var formatted = FormatTestUtil.FormatDocument(originalText, s_tabs);

        Assert.True(formatted.Contains("\t// A second call", StringComparison.Ordinal) || formatted.Contains("   // A second call", StringComparison.Ordinal), "comment should be indented");
        Assert.DoesNotContain("\n// A second call", formatted);
    }

    // issue #2649
    [Theory]
    [InlineData("document.addEventListener('DOMContentLoaded', () => {\n    /** @type {NodeListOf<HTMLSpanElement>} */\n    const elements = document.querySelectorAll('.test')\n});", "/test.js", ScriptKind.JS)]
    [InlineData("document.addEventListener('DOMContentLoaded', () => {\n    // a comment\n    const x = 1\n});", "/test.ts", ScriptKind.TS)]
    public void CommentInsideBlockThatOpensOnFirstLine(string originalText, string fileName, ScriptKind scriptKind)
    {
        var settings = FormatTestUtil.BaseSettings with { ConvertTabsToSpaces = Tristate.TSFalse };
        Assert.NotEqual("", FormatTestUtil.FormatDocument(originalText, settings, fileName, scriptKind));
    }

    [Fact]
    public void FormatSelectionShouldNotDeleteBlockCommentWhenSelectionEndsInsideComment()
    {
        // Reproduce: const test/* comment */=5;
        // When selecting a range that ends inside the comment (before */), format selection should not delete the comment.
        var originalText = "const test/* comment */=5;";

        // Select a range that starts at the beginning of the line and ends inside the block comment.
        // This covers `const test/* comment`, stopping before the closing `*/`.
        var commentStart = originalText.IndexOf("/*", StringComparison.Ordinal);
        var selectionEnd = commentStart + "/* comment".Length; // ends inside the comment, before the closing `*/`

        var edits = FormatUtil.FormatSelection(FormatTestUtil.WithSettings(FormatTestUtil.BaseSettings), FormatTestUtil.Parse(originalText), 0, selectionEnd);
        Assert.Equal(originalText, FormatTestUtil.Apply(originalText, edits));
    }

    [Fact]
    public void FormatSelectionShouldNotDeleteBlockCommentWhenSelectionStartsInsideComment()
    {
        var originalText = "const test/* comment */=5;";

        // Select from inside the comment to the end
        var commentStart = originalText.IndexOf("/*", StringComparison.Ordinal);
        var selectionStart = commentStart + 3; // inside the comment

        var edits = FormatUtil.FormatSelection(FormatTestUtil.WithSettings(FormatTestUtil.BaseSettings), FormatTestUtil.Parse(originalText), selectionStart, originalText.Length);
        Assert.Equal(originalText, FormatTestUtil.Apply(originalText, edits));
    }

    [Fact]
    public void FullDocumentFormatShouldPreserveBlockCommentAndAddSpaces()
    {
        var settings = FormatTestUtil.BaseSettings with { InsertSpaceBeforeAndAfterBinaryOperators = Tristate.TSTrue };
        Assert.Equal("const test/* comment */ = 5;", FormatTestUtil.FormatDocument("const test/* comment */=5;", settings));
    }

    [Fact]
    public void FormatCodeWithTrailingSemicolonShouldNotPanic()
    {
        var settings = FormatTestUtil.BaseSettings with { BaseIndentSize = 4, InsertSpaceBeforeTypeAnnotation = Tristate.TSTrue };

        // Code from the issue that causes slice bounds panic
        var originalText = "const _enableDisposeWithListenerWarning = false\n\t// || Boolean(\"TRUE\") // causes a linter warning so that it cannot be pushed\n\t;\n";
        Assert.Contains("_enableDisposeWithListenerWarning", FormatTestUtil.FormatDocument(originalText, settings));
    }
}

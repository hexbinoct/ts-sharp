// Ported from TypeScript v7.1.2: tsc/internal/testutil/emittestutil/emittestutil.go and the printer-related part of
// tsc/internal/testutil/parsetestutil/parsetestutil.go (CheckDiagnosticsMessage, MarkSyntheticRecursive).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Tests.Parsing;
using Xunit;

namespace TsSharp.Tests.Printing;

/// <summary>Go: package emittestutil.</summary>
internal static class EmitTestUtil
{
    /// <summary>Checks that pretty-printing the given file matches the expected output.</summary>
    internal static void CheckEmit(EmitContext emitContext, SourceFile file, string expected)
    {
        var printer = PrinterUtil.NewPrinter(
            new PrinterOptions
            {
                NewLine = NewLineKind.LF,
            },
            default(PrintHandlers),
            emitContext);
        var text = printer.EmitSourceFile(file);
        var actual = text.EndsWith('\n') ? text[..^1] : text; // Go: strings.TrimSuffix(text, "\n")
        Assert.Equal(expected, actual);
        var file2 = ParseTestUtil.ParseTypeScript(text, file.LanguageVariant == LanguageVariant.JSX);
        CheckDiagnosticsMessage(file2, "error on reparse: ");
    }

    /// <summary>
    /// Go: parsetestutil.CheckDiagnosticsMessage. Asserts that the given file has no parse diagnostics; the failure
    /// message is prefixed with <paramref name="message"/>. (Go formats the diagnostics with diagnosticwriter; the code,
    /// position and text are enough to identify a failure here.)
    /// </summary>
    internal static void CheckDiagnosticsMessage(SourceFile file, string message)
    {
        var diagnostics = file.Diagnostics();
        if (diagnostics != null && diagnostics.Length > 0)
        {
            var b = new StringBuilder(message);
            foreach (var d in diagnostics)
            {
                b.Append("TS").Append(d.Code()).Append(" at ").Append(d.Pos()).Append(": ").Append(d.MessageText()).Append('\n');
            }
            Assert.Fail(b.ToString());
        }
    }

    private static NodeVisitor newSyntheticRecursiveVisitor()
    {
        NodeVisitor v = null;
        v = AstUtil.NewNodeVisitor(
            node => v.VisitEachChild(node),
            AstUtil.NewNodeFactory(default),
            new NodeVisitorHooks
            {
                VisitNode = static (node, v) =>
                {
                    if (node != null)
                    {
                        node.Loc = TextRange.UndefinedTextRange();
                    }
                    return v.VisitNode(node);
                },
                VisitToken = static (node, v) =>
                {
                    if (node != null)
                    {
                        node.Loc = TextRange.UndefinedTextRange();
                    }
                    return v.VisitNode(node);
                },
                VisitNodes = static (nodes, v) =>
                {
                    if (nodes != null)
                    {
                        nodes.Loc = TextRange.UndefinedTextRange();
                    }
                    return v.VisitNodes(nodes);
                },
                VisitModifiers = static (nodes, v) =>
                {
                    if (nodes != null)
                    {
                        nodes.Loc = TextRange.UndefinedTextRange();
                    }
                    return v.VisitModifiers(nodes);
                },
            });
        return v;
    }

    /// <summary>Sets the Loc of the given node and every Node in its subtree to an undefined TextRange (-1,-1).</summary>
    internal static void MarkSyntheticRecursive(Node node)
    {
        newSyntheticRecursiveVisitor().VisitNode(node);
    }
}

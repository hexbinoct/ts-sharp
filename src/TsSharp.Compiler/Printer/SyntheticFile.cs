// Ported from TypeScript v7.1.2: tsc/internal/printer/syntheticfile.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Printing;

public static partial class PrinterUtil
{
    // PrintAndPositionNode prints a synthesized node to text using the standard
    // change-tracker printer options, trims the trailing newline, and assigns
    // positions to the resulting node tree.
    // sourceFile may be nil; when non-nil it is passed to the printer for comment
    // preservation.
    // The returned text is the printed source, and positioned is the node with
    // concrete source positions assigned to it and all descendants.
    public static (string text, Node positioned) PrintAndPositionNode(NodeFactory factory, Node node, SourceFile sourceFile, string newLine, int indentSize, EmitContext emitContext)
    {
        var writer = NewChangeTrackerWriter(newLine, indentSize);
        NewPrinter(
            new PrinterOptions
            {
                NewLine = CoreUtil.GetNewLineKind(newLine),
                NeverAsciiEscape = true,
                PreserveSourceNewlines = true,
                TerminateUnterminatedLiterals = true,
            },
            writer.GetPrintHandlers(),
            emitContext).Write(node, sourceFile, writer, null);

        var text = writer.String();
        // Go: strings.TrimSuffix(text, newLine)
        if (newLine.Length != 0 && text.EndsWith(newLine, System.StringComparison.Ordinal))
        {
            text = text[..^newLine.Length];
        }
        var positioned = writer.AssignPositionsToNode(node, factory);
        return (text, positioned);
    }

    // CreateSyntheticSourceFile provides text and line maps for formatting a printed
    // fragment. The fragment is formatted separately: it need not be a statement and
    // must not be added to the source file's statement list.
    public static SourceFile CreateSyntheticSourceFile(NodeFactory factory, string text, SourceFileParseOptions parseOptions)
    {
        var eof = factory.NewToken(Kind.EndOfFile);
        eof.Loc = CoreUtil.NewTextRange(text.Length, text.Length);
        var statements = factory.NewNodeList(null);
        statements.Loc = CoreUtil.NewTextRange(0, 0);
        var syntheticFile = factory.NewSourceFile(
            parseOptions,
            text,
            statements,
            eof);
        syntheticFile.Loc = CoreUtil.NewTextRange(0, text.Length);
        AstUtil.SetParentInChildren(syntheticFile);
        return syntheticFile.AsSourceFile();
    }
}

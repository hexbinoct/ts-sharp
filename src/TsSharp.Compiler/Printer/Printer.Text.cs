// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (getLiteralTextOfNode, getTextOfNode,
// isFileLevelUniqueNameInCurrentFile)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    /// <summary>PERF: returns a span; Go returns a string that is usually a free substring of the source text.</summary>
    internal ReadOnlySpan<char> getLiteralTextOfNode(Node node, SourceFile sourceFile, getLiteralTextFlags flags)
    {
        if (AstUtil.IsStringLiteral(node))
        {
            var textSourceNode = emitContext.TextSource(node);
            if (textSourceNode != null)
            {
                string text;
                switch (textSourceNode.Kind)
                {
                    case Kind.NumericLiteral:
                        text = textSourceNode.Text();
                        break;
                    case Kind.Identifier:
                    case Kind.PrivateIdentifier:
                    case Kind.JsxNamespacedName:
                        text = getTextOfNode(textSourceNode, false).ToString();
                        break;
                    default:
                        return getLiteralTextOfNode(textSourceNode, AstUtil.GetSourceFileOfNode(textSourceNode), flags);
                }

                if ((flags & getLiteralTextFlags.JsxAttributeEscape) != 0)
                {
                    return "\"" + PrinterUtil.escapeJsxAttributeString(text, QuoteChar.DoubleQuote) + "\"";
                }
                else if ((flags & getLiteralTextFlags.NeverAsciiEscape) != 0 || (emitContext.EmitFlags(node) & EFNoAsciiEscaping) != 0)
                {
                    return "\"" + PrinterUtil.EscapeString(text, QuoteChar.DoubleQuote) + "\"";
                }
                else
                {
                    return "\"" + PrinterUtil.escapeNonAsciiString(text, QuoteChar.DoubleQuote) + "\"";
                }
            }
        }
        // !!! Printer option to control whether to terminate unterminated literals
        if ((emitContext.EmitFlags(node) & EFNoAsciiEscaping) != 0)
        {
            flags |= getLiteralTextFlags.NeverAsciiEscape;
        }
        if (Options.Target >= ScriptTarget.ES2021)
        {
            flags |= getLiteralTextFlags.AllowNumericSeparator;
        }
        return PrinterUtil.getLiteralText(node, sourceFile ?? currentSourceFile, flags);
    }

    /// <summary>
    /// `node` must be one of Identifier | PrivateIdentifier | LiteralExpression | JsxNamespacedName.
    /// PERF: returns a span (a slice of the source text where Go takes a substring).
    /// </summary>
    internal ReadOnlySpan<char> getTextOfNode(Node node, bool includeTrivia)
    {
        if (AstUtil.IsMemberName(node) && emitContext.GetAutoGenerateInfo(node) != null)
        {
            return nameGenerator.GenerateName(node);
        }

        if (AstUtil.IsStringLiteral(node))
        {
            var textSourceNode = emitContext.TextSource(node);
            if (textSourceNode != null)
            {
                return getTextOfNode(textSourceNode, includeTrivia);
            }
        }

        var canUseSourceFile = currentSourceFile != null && node.Parent != null && !AstUtil.NodeIsSynthesized(node);

        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.JsxNamespacedName:
                // PERF: whether the node belongs to the current file is a walk through all its parents, and does not matter if the
                // text in the file is the same as the name.
                if (!MeasureSwitch.NoNames && canUseSourceFile && !includeTrivia && AstUtil.IsMemberName(node) &&
                    (node.Flags & (NodeFlags.JSDoc | NodeFlags.Reparsed | NodeFlags.ReparserTransformedLiteral)) == 0 &&
                    PrinterUtil.isNameAt(currentSourceFile.Text(), node.Loc, node.Text()))
                {
                    return node.Text();
                }
                if (!canUseSourceFile || AstUtil.GetSourceFileOfNode(node) != emitContext.MostOriginal(currentSourceFile.AsNode()).AsSourceFile())
                {
                    return node.Text();
                }
                break;
            case Kind.StringLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateHead:
            case Kind.TemplateMiddle:
            case Kind.TemplateTail:
                return getLiteralTextOfNode(node, null /*sourceFile*/, getLiteralTextFlags.None);
            default:
                throw new InvalidOperationException("unexpected node: " + node.Kind.String());
        }
        return PrinterUtil.getSourceTextOfNodeFromSourceFile(currentSourceFile, node, includeTrivia);
    }

    /// <summary>Returns a value indicating whether a name is unique globally or within the current file.</summary>
    internal bool isFileLevelUniqueNameInCurrentFile(string name, bool _)
    {
        if (currentSourceFile != null)
        {
            return emitContext.IsFileLevelUniqueName(currentSourceFile, name, PrintHandlers.HasGlobalName);
        }
        else
        {
            return true;
        }
    }
}

public static partial class PrinterUtil
{
    /// <summary>C#-only: whether the range, without leading trivia, is exactly this name in the text.</summary>
    internal static bool isNameAt(string text, TextRange loc, string name)
    {
        var start = loc.End - name.Length;
        return start >= loc.Pos && loc.End <= text.Length && text.AsSpan(start, name.Length).SequenceEqual(name) &&
            (start == loc.Pos || ScannerUtil.SkipTrivia(text, loc.Pos) == start);
    }

    /// <summary>
    /// Go: <c>scanner.GetSourceTextOfNodeFromSourceFile</c>. PERF: returns a slice of the source text without allocating
    /// in the common case; nodes that need the scanner's JSDoc/reparser text normalization go through the scanner.
    /// </summary>
    internal static ReadOnlySpan<char> getSourceTextOfNodeFromSourceFile(SourceFile sourceFile, Node node, bool includeTrivia)
    {
        if ((node.Flags & (NodeFlags.JSDoc | NodeFlags.Reparsed | NodeFlags.ReparserTransformedLiteral)) != 0 || AstUtil.IsJSDocTypeExpression(node))
        {
            return ScannerUtil.GetSourceTextOfNodeFromSourceFile(sourceFile, node, includeTrivia);
        }
        if (AstUtil.NodeIsMissing(node))
        {
            return "";
        }
        var text = sourceFile.Text();
        var pos = node.Pos();
        if (!includeTrivia)
        {
            pos = ScannerUtil.SkipTrivia(text, pos);
        }
        return text.AsSpan(pos, node.End() - pos);
    }
}

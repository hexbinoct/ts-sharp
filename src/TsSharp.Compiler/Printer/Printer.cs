// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (declarations, setup and tail: types, NewPrinter,
// scoped operations, ListFormat). The emit functions are in Printer.*.cs partial files, in Go order.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Package printer exports a Printer for pretty-printing TS ASTs and writer interfaces and implementations for using them.
//
// Namespace is TsSharp.Printing (not TsSharp.Printer) so the Go type name `Printer` can be kept (PORTING.md §1 collision rule).
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.SourceMap;
using static TsSharp.Printing.ListFormat;

namespace TsSharp.Printing;

public struct PrinterOptions
{
    public bool RemoveComments;
    public NewLineKind NewLine;
    public bool OmitTrailingSemicolon;
    public bool NoEmitHelpers;
    // Module                        core.ModuleKind
    // ModuleResolution              core.ModuleResolutionKind
    public ScriptTarget Target;
    public bool SourceMap;
    public bool InlineSourceMap;
    public bool InlineSources;
    public bool OmitBraceSourceMapPositions;
    // ExtendedDiagnostics           bool
    public bool OnlyPrintJSDocStyle;
    public bool NeverAsciiEscape;
    // StripInternal                 bool
    public bool PreserveSourceNewlines;
    public bool TerminateUnterminatedLiterals; // !!!
}

public struct PrintHandlers
{
    // A hook used by the Printer when generating unique names to avoid collisions with
    // globally defined names that exist outside of the current source file.
    public Func<string, bool> HasGlobalName;

    // MapSourcePosition composes source-map positions before they reach the generator.
    // Returning ok=false emits a generated-only mapping.
    public Func<Source, int, (Source mappedSource, int mappedPos, bool ok)> MapSourcePosition;

    // !!! OnEmitNode, IsEmitNotificationEnabled, SubstituteNode, OnEmitSourceMapOfNode, OnEmitSourceMapOfToken,
    // OnEmitSourceMapOfPosition (commented out in Go).

    public Action<Node> OnBeforeEmitNode;
    public Action<Node> OnAfterEmitNode;
    public Action<NodeList> OnBeforeEmitNodeList;
    public Action<NodeList> OnAfterEmitNodeList;
    public Action<Node> OnBeforeEmitToken;
    public Action<Node> OnAfterEmitToken;
}

public sealed partial class Printer
{
    // Go embeds PrintHandlers; its fields are promoted (p.HasGlobalName, p.OnBeforeEmitNode, ...).
    public PrintHandlers PrintHandlers;
    public PrinterOptions Options;
    internal EmitContext emitContext;
    internal SourceFile currentSourceFile;
    internal Dictionary<string, Node> uniqueHelperNames;
    internal Node externalHelpersModuleName;
    internal int nextListElementPos;
    internal EmitTextWriter writer;
    internal textWriter plainWriter; // C#-only: writer if it is a textWriter, else null
    internal EmitTextWriter ownWriter;
    internal WriteKind writeKind;
    internal bool sourceMapsDisabled;
    internal Generator sourceMapGenerator;
    internal Source sourceMapSource;
    internal int sourceMapSourceIndex; // Go: sourcemap.SourceIndex
    internal bool sourceMapSourceIsJson;
    internal lineCharacterCache sourceMapLineCharCache;
    internal Source mostRecentSourceMapSource;
    internal int mostRecentSourceMapSourceIndex; // Go: sourcemap.SourceIndex
    internal int containerPos;
    internal int containerEnd;
    internal int declarationListContainerEnd;
    internal readonly TsSharp.Core.Stack<detachedCommentsInfo> detachedCommentsInfo = new();
    internal bool commentsDisabled;
    internal bool inExtends; // whether we are emitting the `extends` clause of a ConditionalTypeNode or InferTypeNode
    internal readonly NameGenerator nameGenerator = new();
    internal Func<string, string> makeFileLevelOptimisticUniqueName;
    // Go: commentStateArena / sourceMapStateArena. The states are value types here (Nullable<T> plays the nil pointer).
    public Dictionary<Node, Symbol> IdToSymbol;

    internal Printer()
    {
    }
}

internal struct detachedCommentsInfo
{
    public int nodePos;
    public int detachedCommentEndPos;
}

internal struct commentState
{
    public EmitFlags emitFlags; // holds the emit flags for the current node
    public TextRange commentRange; // holds the comment range calculated for the current node
    public int containerPos; // captures the value of containerPos prior to entering an node
    public int containerEnd; // captures the value of containerEnd prior to entering an node
    public int declarationListContainerEnd; // captures the value of declarationListContainerEnd prior to entering an node

    public commentState(EmitFlags emitFlags, TextRange commentRange, int containerPos, int containerEnd, int declarationListContainerEnd)
    {
        this.emitFlags = emitFlags;
        this.commentRange = commentRange;
        this.containerPos = containerPos;
        this.containerEnd = containerEnd;
        this.declarationListContainerEnd = declarationListContainerEnd;
    }
}

internal struct sourceMapState
{
    public EmitFlags emitFlags; // holds the emit flags for the current node
    public TextRange sourceMapRange; // holds the source map range calculated for the current node
    public bool hasTokenSourceMapRange; // captures whether the source map range was set for the current node

    public sourceMapState(EmitFlags emitFlags, TextRange sourceMapRange, bool hasTokenSourceMapRange)
    {
        this.emitFlags = emitFlags;
        this.sourceMapRange = sourceMapRange;
        this.hasTokenSourceMapRange = hasTokenSourceMapRange;
    }
}

/// <summary>Go: <c>printerState{commentState *commentState; sourceMapState *sourceMapState}</c> (null = nil pointer).</summary>
internal struct printerState
{
    public commentState? commentState;
    public sourceMapState? sourceMapState;
}

public enum WriteKind
{
    None,
    Keyword,
    Operator,
    Punctuation,
    StringLiteral,
    Parameter,
    Property,
    Comment,
    Literal,
}

[Flags]
internal enum tokenEmitFlags : uint
{
    tefNoComments = 1u << 0,
    tefIndentLeadingComments = 1u << 1,
    tefNoSourceMaps = 1u << 2,

    tefNone = 0,
}

[Flags]
public enum ListFormat
{
    LFNone = 0,

    // Line separators
    LFSingleLine = 0, // Prints the list on a single line (default).
    LFMultiLine = 1 << 0, // Prints the list on multiple lines.
    LFPreserveLines = 1 << 1, // Prints the list using line preservation if possible.
    LFLinesMask = LFSingleLine | LFMultiLine | LFPreserveLines,

    // Delimiters
    LFNotDelimited = 0, // There is no delimiter between list items (default).
    LFBarDelimited = 1 << 2, // Each list item is space-and-bar (" |") delimited.
    LFAmpersandDelimited = 1 << 3, // Each list item is space-and-ampersand (" &") delimited.
    LFCommaDelimited = 1 << 4, // Each list item is comma (",") delimited.
    LFAsteriskDelimited = 1 << 5, // Each list item is asterisk ("\n *") delimited, used with JSDoc.
    LFDelimitersMask = LFBarDelimited | LFAmpersandDelimited | LFCommaDelimited | LFAsteriskDelimited,

    LFAllowTrailingComma = 1 << 6, // Write a trailing comma (",") if present.

    // Whitespace
    LFIndented = 1 << 7, // The list should be indented.
    LFSpaceBetweenBraces = 1 << 8, // Inserts a space after the opening brace and before the closing brace.
    LFSpaceBetweenSiblings = 1 << 9, // Inserts a space between each sibling node.

    // Brackets/Braces
    LFBraces = 1 << 10, // The list is surrounded by "{" and "}".
    LFParenthesis = 1 << 11, // The list is surrounded by "(" and ")".
    LFAngleBrackets = 1 << 12, // The list is surrounded by "<" and ">".
    LFSquareBrackets = 1 << 13, // The list is surrounded by "[" and "]".
    LFBracketsMask = LFBraces | LFParenthesis | LFAngleBrackets | LFSquareBrackets,

    LFOptionalIfNil = 1 << 14, // Do not emit brackets if the list is nil.
    LFOptionalIfEmpty = 1 << 15, // Do not emit brackets if the list is empty.
    LFOptional = LFOptionalIfNil | LFOptionalIfEmpty,

    // Other
    LFPreferNewLine = 1 << 16, // Prefer adding a LineTerminator between synthesized nodes.
    LFNoTrailingNewLine = 1 << 17, // Do not emit a trailing NewLine for a MultiLine list.
    LFNoInterveningComments = 1 << 18, // Do not emit comments between each node
    LFNoSpaceIfEmpty = 1 << 19, // If the literal is empty, do not add spaces between braces.
    LFSingleElement = 1 << 20,
    LFSpaceAfterList = 1 << 21, // Add space after list

    // Precomputed Formats
    LFModifiers = LFSingleLine | LFSpaceBetweenSiblings | LFNoInterveningComments | LFSpaceAfterList,
    LFHeritageClauses = LFSingleLine | LFSpaceBetweenSiblings,
    LFSingleLineTypeLiteralMembers = LFSingleLine | LFSpaceBetweenBraces | LFSpaceBetweenSiblings,
    LFMultiLineTypeLiteralMembers = LFMultiLine | LFIndented | LFOptionalIfEmpty,

    LFSingleLineTupleTypeElements = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine,
    LFMultiLineTupleTypeElements = LFCommaDelimited | LFIndented | LFSpaceBetweenSiblings | LFMultiLine,
    LFUnionTypeConstituents = LFBarDelimited | LFSpaceBetweenSiblings | LFSingleLine,
    LFIntersectionTypeConstituents = LFAmpersandDelimited | LFSpaceBetweenSiblings | LFSingleLine,
    LFObjectBindingPatternElements = LFSingleLine | LFAllowTrailingComma | LFSpaceBetweenBraces | LFCommaDelimited | LFSpaceBetweenSiblings | LFNoSpaceIfEmpty,
    LFArrayBindingPatternElements = LFSingleLine | LFAllowTrailingComma | LFCommaDelimited | LFSpaceBetweenSiblings | LFNoSpaceIfEmpty,
    LFObjectLiteralExpressionProperties = LFPreserveLines | LFCommaDelimited | LFSpaceBetweenSiblings | LFSpaceBetweenBraces | LFIndented | LFBraces | LFNoSpaceIfEmpty,
    LFImportAttributes = LFPreserveLines | LFCommaDelimited | LFSpaceBetweenSiblings | LFSpaceBetweenBraces | LFIndented | LFBraces | LFNoSpaceIfEmpty,
    LFArrayLiteralExpressionElements = LFPreserveLines | LFCommaDelimited | LFSpaceBetweenSiblings | LFAllowTrailingComma | LFIndented | LFSquareBrackets,
    LFCommaListElements = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine,
    LFCallExpressionArguments = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine | LFParenthesis,
    LFNewExpressionArguments = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine | LFParenthesis | LFOptionalIfNil,
    LFTemplateExpressionSpans = LFSingleLine | LFNoInterveningComments,
    LFSingleLineBlockStatements = LFSpaceBetweenBraces | LFSpaceBetweenSiblings | LFSingleLine,
    LFMultiLineBlockStatements = LFIndented | LFMultiLine,
    LFVariableDeclarationList = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine,
    LFSingleLineFunctionBodyStatements = LFSingleLine | LFSpaceBetweenSiblings | LFSpaceBetweenBraces,
    LFMultiLineFunctionBodyStatements = LFMultiLine,
    LFClassHeritageClauses = LFSingleLine,
    LFClassMembers = LFIndented | LFMultiLine,
    LFInterfaceMembers = LFIndented | LFMultiLine,
    LFEnumMembers = LFCommaDelimited | LFIndented | LFMultiLine,
    LFCaseBlockClauses = LFIndented | LFMultiLine,
    LFNamedImportsOrExportsElements = LFCommaDelimited | LFSpaceBetweenSiblings | LFAllowTrailingComma | LFSingleLine | LFSpaceBetweenBraces | LFNoSpaceIfEmpty,
    LFJsxElementOrFragmentChildren = LFSingleLine | LFNoInterveningComments,
    LFJsxElementAttributes = LFSingleLine | LFSpaceBetweenSiblings | LFNoInterveningComments,
    LFCaseOrDefaultClauseStatements = LFIndented | LFMultiLine | LFNoTrailingNewLine | LFOptionalIfEmpty,
    LFHeritageClauseTypes = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine,
    LFSourceFileStatements = LFMultiLine | LFNoTrailingNewLine,
    LFDecorators = LFMultiLine | LFOptional | LFSpaceAfterList,
    LFTypeArguments = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine | LFAngleBrackets | LFOptional,
    LFTypeParameters = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine | LFAngleBrackets | LFOptional,
    LFParameters = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine | LFParenthesis,
    LFSingleArrowParameter = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine,
    LFIndexSignatureParameters = LFCommaDelimited | LFSpaceBetweenSiblings | LFSingleLine | LFIndented | LFSquareBrackets,
    LFJSDocComment = LFMultiLine | LFAsteriskDelimited,
    LFImportClauseEntries = LFImportAttributes, // Deprecated: Use LFImportAttributes
}

public static partial class PrinterUtil
{
    public static Printer NewPrinter(PrinterOptions options, PrintHandlers handlers, EmitContext emitContext)
    {
        var printer = new Printer
        {
            PrintHandlers = handlers,
            Options = options,
            emitContext = emitContext,
        };
        // wire up name generator
        printer.emitContext ??= NewEmitContext();
        printer.nameGenerator.Context = printer.emitContext;
        printer.nameGenerator.GetTextOfNode = node => printer.getTextOfNode(node, false).ToString();
        printer.nameGenerator.IsFileLevelUniqueNameInCurrentFile = printer.isFileLevelUniqueNameInCurrentFile;
        printer.makeFileLevelOptimisticUniqueName = name => printer.nameGenerator.MakeFileLevelOptimisticUniqueName(name);
        printer.containerPos = -1;
        printer.containerEnd = -1;
        printer.declarationListContainerEnd = -1;
        printer.commentsDisabled = options.RemoveComments;
        return printer;
    }

    internal static string getOpeningBracket(ListFormat format)
    {
        switch (format & LFBracketsMask)
        {
            case LFBraces:
                return "{";
            case LFParenthesis:
                return "(";
            case LFAngleBrackets:
                return "<";
            case LFSquareBrackets:
                return "[";
            default:
                throw new InvalidOperationException("Unexpected bracket: " + (int)(format & LFBracketsMask));
        }
    }

    internal static string getClosingBracket(ListFormat format)
    {
        switch (format & LFBracketsMask)
        {
            case LFBraces:
                return "}";
            case LFParenthesis:
                return ")";
            case LFAngleBrackets:
                return ">";
            case LFSquareBrackets:
                return "]";
            default:
                throw new InvalidOperationException("Unexpected bracket: " + (int)(format & LFBracketsMask));
        }
    }
}

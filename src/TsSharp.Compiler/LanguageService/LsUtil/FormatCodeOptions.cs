// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/formatcodeoptions.go, and the EditorSettings and
// FormatCodeSettings structs of userpreferences_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;

namespace TsSharp.LanguageServices.LsUtil;

/// <summary>Go: <c>lsutil.IndentStyle</c>, a string type ("none", "block", "smart"); the empty string is <see cref="Unset"/>.</summary>
public enum IndentStyle : byte
{
    Unset = 0,
    None = 1,
    Block = 2,
    Smart = 3,
}

/// <summary>Go: <c>lsutil.SemicolonPreference</c>, a string type ("ignore", "insert", "remove"); the empty string is <see cref="Unset"/>.</summary>
public enum SemicolonPreference : byte
{
    Unset = 0,
    Ignore = 1,
    Insert = 2,
    Remove = 3,
}

/// <summary>
/// Go: <c>lsutil.FormatCodeSettings</c> (with its embedded <c>EditorSettings</c> flattened). Go copies the struct
/// through every call and closure; here it is one immutable object, so passing it is a pointer and a changed copy is
/// <c>settings with { ... }</c>.
/// </summary>
public sealed partial record FormatCodeSettings
{
    // EditorSettings
    public int BaseIndentSize { get; init; }
    public Tristate ConvertTabsToSpaces { get; init; }
    public int IndentSize { get; init; }
    public IndentStyle IndentStyle { get; init; }
    public string NewLineCharacter { get; init; } = "";
    public int TabSize { get; init; }
    public Tristate TrimTrailingWhitespace { get; init; }

    // FormatCodeSettings
    public Tristate IndentMultiLineObjectLiteralBeginningOnBlankLine { get; init; }
    public Tristate IndentSwitchCase { get; init; }
    public Tristate InsertSpaceAfterCommaDelimiter { get; init; }
    public Tristate InsertSpaceAfterConstructor { get; init; }
    public Tristate InsertSpaceAfterFunctionKeywordForAnonymousFunctions { get; init; }
    public Tristate InsertSpaceAfterKeywordsInControlFlowStatements { get; init; }
    public Tristate InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces { get; init; }
    public Tristate InsertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces { get; init; }
    public Tristate InsertSpaceAfterOpeningAndBeforeClosingNonemptyBraces { get; init; }
    public Tristate InsertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets { get; init; }
    public Tristate InsertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis { get; init; }
    public Tristate InsertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces { get; init; }
    public Tristate InsertSpaceAfterSemicolonInForStatements { get; init; }
    public Tristate InsertSpaceAfterTypeAssertion { get; init; }
    public Tristate InsertSpaceBeforeAndAfterBinaryOperators { get; init; }
    public Tristate InsertSpaceBeforeFunctionParenthesis { get; init; }
    public Tristate InsertSpaceBeforeTypeAnnotation { get; init; }
    public Tristate PlaceOpenBraceOnNewLineForControlBlocks { get; init; }
    public Tristate PlaceOpenBraceOnNewLineForFunctions { get; init; }
    public SemicolonPreference Semicolons { get; init; }

    public FormattingOptions ToLSFormatOptions() => new()
    {
        TabSize = (uint)TabSize,
        InsertSpaces = ConvertTabsToSpaces.IsTrue(),
        TrimTrailingWhitespace = TrimTrailingWhitespace.IsTrue(),
    };
}

public static partial class LsUtilities
{
    private static readonly FormatCodeSettings s_defaultFormatCodeSettings = new()
    {
        IndentSize = PrinterUtil.GetDefaultIndentSize(),
        TabSize = PrinterUtil.GetDefaultIndentSize(),
        NewLineCharacter = "\n",
        ConvertTabsToSpaces = Tristate.TSTrue,
        IndentStyle = IndentStyle.Smart,
        TrimTrailingWhitespace = Tristate.TSTrue,
        InsertSpaceAfterConstructor = Tristate.TSFalse,
        InsertSpaceAfterCommaDelimiter = Tristate.TSTrue,
        InsertSpaceAfterSemicolonInForStatements = Tristate.TSTrue,
        InsertSpaceBeforeAndAfterBinaryOperators = Tristate.TSTrue,
        InsertSpaceAfterKeywordsInControlFlowStatements = Tristate.TSTrue,
        InsertSpaceAfterFunctionKeywordForAnonymousFunctions = Tristate.TSFalse,
        InsertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis = Tristate.TSFalse,
        InsertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets = Tristate.TSFalse,
        InsertSpaceAfterOpeningAndBeforeClosingNonemptyBraces = Tristate.TSTrue,
        InsertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces = Tristate.TSFalse,
        InsertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces = Tristate.TSFalse,
        InsertSpaceBeforeFunctionParenthesis = Tristate.TSFalse,
        PlaceOpenBraceOnNewLineForFunctions = Tristate.TSFalse,
        PlaceOpenBraceOnNewLineForControlBlocks = Tristate.TSFalse,
        Semicolons = SemicolonPreference.Ignore,
        IndentSwitchCase = Tristate.TSTrue,
    };

    public static FormatCodeSettings FromLSFormatOptions(FormatCodeSettings f, FormattingOptions opt) => f with
    {
        TabSize = (int)opt.TabSize,
        IndentSize = (int)opt.TabSize,
        ConvertTabsToSpaces = CoreUtil.BoolToTristate(opt.InsertSpaces),
        TrimTrailingWhitespace = opt.TrimTrailingWhitespace is { } trim ? CoreUtil.BoolToTristate(trim) : f.TrimTrailingWhitespace,
    };

    public static FormatCodeSettings GetDefaultFormatCodeSettings() => s_defaultFormatCodeSettings;
}

// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/userpreferences_generated.go (the JSON of FormatCodeSettings)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.

using System;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Api;

/// <summary>The settings as JSON, in the order of Go's fields. What is not set is left out; a number is always there.</summary>
internal sealed class FormatCodeSettingsResponse(FormatCodeSettings settings) : ILspWritable
{
    public void Write(LspWriter w)
    {
        w.BeginObject();
        w.Name("\"baseIndentSize\":"u8);
        w.Integer(settings.BaseIndentSize);
        Tristate("\"convertTabsToSpaces\":"u8, settings.ConvertTabsToSpaces);
        w.Name("\"indentSize\":"u8);
        w.Integer(settings.IndentSize);
        Text("\"indentStyle\":"u8, settings.IndentStyle switch { IndentStyle.None => "none", IndentStyle.Block => "block", IndentStyle.Smart => "smart", _ => "" });
        Text("\"newLineCharacter\":"u8, settings.NewLineCharacter);
        w.Name("\"tabSize\":"u8);
        w.Integer(settings.TabSize);
        Tristate("\"trimTrailingWhitespace\":"u8, settings.TrimTrailingWhitespace);
        Tristate("\"indentMultiLineObjectLiteralBeginningOnBlankLine\":"u8, settings.IndentMultiLineObjectLiteralBeginningOnBlankLine);
        Tristate("\"indentSwitchCase\":"u8, settings.IndentSwitchCase);
        Tristate("\"insertSpaceAfterCommaDelimiter\":"u8, settings.InsertSpaceAfterCommaDelimiter);
        Tristate("\"insertSpaceAfterConstructor\":"u8, settings.InsertSpaceAfterConstructor);
        Tristate("\"insertSpaceAfterFunctionKeywordForAnonymousFunctions\":"u8, settings.InsertSpaceAfterFunctionKeywordForAnonymousFunctions);
        Tristate("\"insertSpaceAfterKeywordsInControlFlowStatements\":"u8, settings.InsertSpaceAfterKeywordsInControlFlowStatements);
        Tristate("\"insertSpaceAfterOpeningAndBeforeClosingEmptyBraces\":"u8, settings.InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces);
        Tristate("\"insertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces\":"u8, settings.InsertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces);
        Tristate("\"insertSpaceAfterOpeningAndBeforeClosingNonemptyBraces\":"u8, settings.InsertSpaceAfterOpeningAndBeforeClosingNonemptyBraces);
        Tristate("\"insertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets\":"u8, settings.InsertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets);
        Tristate("\"insertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis\":"u8, settings.InsertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis);
        Tristate("\"insertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces\":"u8, settings.InsertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces);
        Tristate("\"insertSpaceAfterSemicolonInForStatements\":"u8, settings.InsertSpaceAfterSemicolonInForStatements);
        Tristate("\"insertSpaceAfterTypeAssertion\":"u8, settings.InsertSpaceAfterTypeAssertion);
        Tristate("\"insertSpaceBeforeAndAfterBinaryOperators\":"u8, settings.InsertSpaceBeforeAndAfterBinaryOperators);
        Tristate("\"insertSpaceBeforeFunctionParenthesis\":"u8, settings.InsertSpaceBeforeFunctionParenthesis);
        Tristate("\"insertSpaceBeforeTypeAnnotation\":"u8, settings.InsertSpaceBeforeTypeAnnotation);
        Tristate("\"placeOpenBraceOnNewLineForControlBlocks\":"u8, settings.PlaceOpenBraceOnNewLineForControlBlocks);
        Tristate("\"placeOpenBraceOnNewLineForFunctions\":"u8, settings.PlaceOpenBraceOnNewLineForFunctions);
        Text("\"semicolons\":"u8, settings.Semicolons switch { SemicolonPreference.Ignore => "ignore", SemicolonPreference.Insert => "insert", SemicolonPreference.Remove => "remove", _ => "" });
        w.EndObject();

        void Tristate(ReadOnlySpan<byte> name, Tristate value)
        {
            if (!value.IsUnknown())
            {
                w.Name(name);
                w.Bool(value.IsTrue());
            }
        }

        void Text(ReadOnlySpan<byte> name, string value)
        {
            if (value != "")
            {
                w.Name(name);
                w.String(value);
            }
        }
    }
}

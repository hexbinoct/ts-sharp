// Mirrors tools/oracle/format.go line by line; the format is specified in docs/ORACLE.md.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsUtil;

namespace TsSharp.Baselines.Dump;

/// <summary>The formatter dump (mode "format"): the edits of the format package, with three sets of options.</summary>
internal static class FormatDump
{
    /// <summary>The defaults, their opposite in every option, and mostly unset options.</summary>
    private static readonly (string Name, FormatCodeSettings Settings)[] s_variants =
    [
        ("default", LsUtilities.GetDefaultFormatCodeSettings()),
        ("opposite", new FormatCodeSettings
        {
            IndentSize = 4,
            TabSize = 4,
            NewLineCharacter = "\r\n",
            ConvertTabsToSpaces = Tristate.TSFalse,
            IndentStyle = IndentStyle.Smart,
            TrimTrailingWhitespace = Tristate.TSTrue,
            InsertSpaceAfterConstructor = Tristate.TSTrue,
            InsertSpaceAfterCommaDelimiter = Tristate.TSFalse,
            InsertSpaceAfterSemicolonInForStatements = Tristate.TSFalse,
            InsertSpaceBeforeAndAfterBinaryOperators = Tristate.TSFalse,
            InsertSpaceAfterKeywordsInControlFlowStatements = Tristate.TSFalse,
            InsertSpaceAfterFunctionKeywordForAnonymousFunctions = Tristate.TSTrue,
            InsertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis = Tristate.TSTrue,
            InsertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets = Tristate.TSTrue,
            InsertSpaceAfterOpeningAndBeforeClosingNonemptyBraces = Tristate.TSFalse,
            InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces = Tristate.TSTrue,
            InsertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces = Tristate.TSTrue,
            InsertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces = Tristate.TSTrue,
            InsertSpaceAfterTypeAssertion = Tristate.TSTrue,
            InsertSpaceBeforeFunctionParenthesis = Tristate.TSTrue,
            InsertSpaceBeforeTypeAnnotation = Tristate.TSTrue,
            PlaceOpenBraceOnNewLineForFunctions = Tristate.TSTrue,
            PlaceOpenBraceOnNewLineForControlBlocks = Tristate.TSTrue,
            IndentMultiLineObjectLiteralBeginningOnBlankLine = Tristate.TSTrue,
            IndentSwitchCase = Tristate.TSFalse,
            Semicolons = SemicolonPreference.Remove,
        }),
        ("unset", new FormatCodeSettings
        {
            BaseIndentSize = 3,
            IndentSize = 2,
            TabSize = 8,
            ConvertTabsToSpaces = Tristate.TSTrue,
            IndentStyle = IndentStyle.Block,
            InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces = Tristate.TSFalse,
            Semicolons = SemicolonPreference.Insert,
        }),
    ];

    /// <summary>The positions after up to <paramref name="limit"/> occurrences of the character, spread over the text.</summary>
    private static List<int> SampleAfter(string text, char ch, int limit)
    {
        int n = text.AsSpan().Count(ch);
        int step = Math.Max(1, (n + limit - 1) / limit);
        var result = new List<int>();
        int seen = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == ch)
            {
                if (seen % step == 0) result.Add(i + 1);
                seen++;
            }
        }
        return result;
    }

    public static void Dump(StringBuilder sb, SourceFile file)
    {
        string text = file.Text();

        // The position n code units after pos, or one more if that is inside a surrogate pair.
        int Forward(int pos, int n)
        {
            int end = Math.Min(pos + n, text.Length);
            return end > pos && end < text.Length && char.IsSurrogatePair(text[end - 1], text[end]) ? end + 1 : end;
        }

        List<int> lines = SampleAfter(text, '\n', 12);
        List<int> semicolons = SampleAfter(text, ';', 6);
        List<int> opening = SampleAfter(text, '{', 6);
        List<int> closing = SampleAfter(text, '}', 6);

        foreach ((string name, FormatCodeSettings settings) in s_variants)
        {
            Context ctx = FormatUtil.WithFormatCodeSettings(Context.Background, settings, "\n");

            void Edits(string op, int pos, Func<List<TextChange>> f)
            {
                sb.Append(name).Append(' ').Append(op).Append(' ').Append(pos).Append('\n');
                try
                {
                    foreach (TextChange e in f())
                    {
                        sb.Append("  ").Append(e.TextRange.Pos).Append(' ').Append(e.TextRange.End).Append(' ');
                        DumpWriter.Quote(sb, e.NewText);
                        sb.Append('\n');
                    }
                }
                catch (Exception e)
                {
                    sb.Append("  !! panic\n");
                    Console.Error.WriteLine($"panic: {file.FileName()} {name} {op} {pos}: {e}");
                }
            }

            void Indentation(List<int> positions)
            {
                foreach (int after in positions)
                {
                    for (int pos = after - 1; pos <= after; pos++)
                    {
                        for (int assume = 0; assume < 2; assume++)
                        {
                            sb.Append(name).Append(" indentation ").Append(pos).Append(' ');
                            try
                            {
                                sb.Append(FormatUtil.GetIndentation(pos, file, settings, assume != 0)).Append('\n');
                            }
                            catch (Exception e)
                            {
                                sb.Append("!! panic\n");
                                Console.Error.WriteLine($"panic: {file.FileName()} {name} indentation {pos}: {e}");
                            }
                        }
                    }
                }
            }

            Edits("document", 0, () => FormatUtil.FormatDocument(ctx, file));
            int start = 0;
            foreach (int pos in lines)
            {
                int from = start;
                Edits("selection", pos, () => FormatUtil.FormatSelection(ctx, file, from, pos));
                Edits("enter", pos, () => FormatUtil.FormatOnEnter(ctx, file, pos));
                Edits("span", pos, () => FormatUtil.FormatSpan(ctx, new TextRange(Forward(pos, 13), Forward(pos, 150)), file, FormatRequestKind.FormatSelection));
                start = pos;
            }
            foreach (int pos in semicolons)
            {
                Edits("semicolon", pos, () => FormatUtil.FormatOnSemicolon(ctx, file, pos));
            }
            foreach (int pos in opening)
            {
                Edits("openbrace", pos, () => FormatUtil.FormatOnOpeningCurly(ctx, file, pos));
                Edits("selection", pos, () => FormatUtil.FormatSelection(ctx, file, pos, Forward(pos, 100)));
            }
            foreach (int pos in closing)
            {
                Edits("closebrace", pos, () => FormatUtil.FormatOnClosingCurly(ctx, file, pos));
            }
            Indentation(lines);
            Indentation(semicolons);
            Indentation(opening);
            Indentation(closing);
        }
    }
}

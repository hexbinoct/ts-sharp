using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Tests.AstNav;

namespace TsSharp.Tests.Format;

internal static class FormatTestUtil
{
    /// <summary>The settings most of the Go tests use; each test changes some of them.</summary>
    internal static readonly FormatCodeSettings BaseSettings = new()
    {
        TabSize = 4,
        IndentSize = 4,
        NewLineCharacter = "\n",
        ConvertTabsToSpaces = Tristate.TSTrue,
        IndentStyle = IndentStyle.Smart,
        TrimTrailingWhitespace = Tristate.TSTrue,
    };

    internal static SourceFile Parse(string text, string fileName = "/test.ts", ScriptKind scriptKind = ScriptKind.TS) =>
        TokensTests.ParseSourceFile(fileName, text, scriptKind);

    internal static Context WithSettings(FormatCodeSettings settings) => FormatUtil.WithFormatCodeSettings(Context.Background, settings, "\n");

    internal static string Apply(string text, List<TextChange> edits) => CoreUtil.ApplyBulkEdits(text, CollectionsMarshal.AsSpan(edits));

    internal static string FormatDocument(string text, FormatCodeSettings settings, string fileName = "/test.ts", ScriptKind scriptKind = ScriptKind.TS) =>
        Apply(text, FormatUtil.FormatDocument(WithSettings(settings), Parse(text, fileName, scriptKind)));
}

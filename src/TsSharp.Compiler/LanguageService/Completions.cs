// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Only what the files of other lanes use. The rest is lane M8 L6's.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Scanning;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    public static readonly Exception ErrNeedsAutoImports = GoErrors.New("completion list needs auto imports");

    internal static Type getSwitchedType(Node caseClause, Checker typeChecker) =>
        typeChecker.GetTypeAtLocation(caseClause.Parent.Parent.Expression());

    internal static bool isEqualityOperatorKind(Kind kind) =>
        kind is Kind.EqualsEqualsEqualsToken or Kind.EqualsEqualsToken or Kind.ExclamationEqualsEqualsToken or Kind.ExclamationEqualsToken;

    internal static int getLineOfPosition(SourceFile file, int pos) => ScannerUtil.ComputeLineOfPosition(file.ECMALineMap(), pos);

    internal static int getLineEndOfPosition(SourceFile file, int pos)
    {
        int line = getLineOfPosition(file, pos);
        var lineStarts = file.ECMALineMap();
        int lastCharPos = line + 1 >= lineStarts.Length ? file.End() : lineStarts[line + 1] - 1;
        string fullText = file.Text();
        return lastCharPos > 0 && lastCharPos < fullText.Length && fullText[lastCharPos] == '\n' && fullText[lastCharPos - 1] == '\r'
            ? lastCharPos - 1
            : lastCharPos;
    }

    internal static string escapeSnippetText(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal);
}

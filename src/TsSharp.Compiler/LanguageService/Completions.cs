// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Only what utilities.go and languageservice.go use. The rest is lane M8 L6's.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    public static readonly Exception ErrNeedsAutoImports = GoErrors.New("completion list needs auto imports");

    internal static Type getSwitchedType(Node caseClause, Checker typeChecker) =>
        typeChecker.GetTypeAtLocation(caseClause.Parent.Parent.Expression());

    internal static bool isEqualityOperatorKind(Kind kind) =>
        kind is Kind.EqualsEqualsEqualsToken or Kind.EqualsEqualsToken or Kind.ExclamationEqualsEqualsToken or Kind.ExclamationEqualsToken;
}

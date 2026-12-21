// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// PLACEHOLDER: entry point only; the parser is being ported.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Parsing;

public static partial class ParserUtil
{
    public static SourceFile ParseSourceFile(SourceFileParseOptions opts, string sourceText, ScriptKind scriptKind) =>
        throw new NotImplementedException("port: parser/parser.go:ParseSourceFile");
}

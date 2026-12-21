// SHIM (lane tsoptions): stands for the parser lane's TsSharp.Parsing.ParserUtil.ParseSourceFile (same signature as that
// lane's entry point). Delete when the real one lands on main.
// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (signature only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Parsing;

public static partial class ParserUtil
{
    public static SourceFile ParseSourceFile(SourceFileParseOptions opts, string sourceText, ScriptKind scriptKind) =>
        throw new NotImplementedException("port: parser/parser.go:ParseSourceFile (needs parser lane)");
}

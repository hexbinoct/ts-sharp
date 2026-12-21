// Ported from TypeScript v7.1.2: tsc/internal/diagnosticwriter/diagnosticwriter.go (FileLike)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
namespace TsSharp.Ast;

/// <summary>
/// Go's <c>*ast.SourceFile</c> satisfies <c>diagnosticwriter.FileLike</c> structurally (FileName, Text, ECMALineMap).
/// C# needs the interface declared; it must be the SourceFile itself (not a wrapper) because the error summary groups
/// diagnostics by FileLike identity.
/// </summary>
public sealed partial class SourceFile : TsSharp.DiagnosticWriter.FileLike
{
}

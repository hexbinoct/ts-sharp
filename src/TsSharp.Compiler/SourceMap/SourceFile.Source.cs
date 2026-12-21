// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/source.go (Source)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
namespace TsSharp.Ast;

/// <summary>
/// Go's <c>*ast.SourceFile</c> satisfies <c>sourcemap.Source</c> structurally (Text, FileName, ECMALineMap); the printer
/// passes the source file itself as the source-map source. C# needs the interface declared.
/// </summary>
public sealed partial class SourceFile : TsSharp.SourceMap.Source
{
}

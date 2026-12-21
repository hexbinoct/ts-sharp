// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/source.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.TsPath;

namespace TsSharp.SourceMap;

/// <summary>
/// Go: <c>type Source interface</c>. Go's <c>*ast.SourceFile</c> satisfies it structurally; in C# a type must declare it
/// (<c>TsSharp.Ast.SourceFile</c> already has these three members).
/// </summary>
public interface Source
{
    string Text();

    RootedFilePath FileName();

    int[] ECMALineMap(); // Go: []core.TextPos
}

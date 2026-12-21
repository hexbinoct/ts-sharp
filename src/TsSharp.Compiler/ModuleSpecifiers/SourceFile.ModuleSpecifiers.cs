// Go's *ast.SourceFile satisfies modulespecifiers.SourceFileForSpecifierGeneration structurally (PathKey, FileName,
// Imports, IsJS); C# needs the interface declared. Lives here so the ast package does not depend on modulespecifiers.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
namespace TsSharp.Ast;

public sealed partial class SourceFile : TsSharp.ModuleSpecifiers.SourceFileForSpecifierGeneration;

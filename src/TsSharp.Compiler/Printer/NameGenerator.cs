// Ported from TypeScript v7.1.2: tsc/internal/printer/namegenerator.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// TODO(port): stub surface only — the full port replaces this file.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.Printing;

public sealed class NameGenerator
{
    public EmitContext Context;
    public Func<string, bool, bool> IsFileLevelUniqueNameInCurrentFile; // callback for Printer.isFileLevelUniqueNameInCurrentFile
    public Func<Node, string> GetTextOfNode; // callback for Printer.getTextOfNode

    public void PushScope(bool reuseTempVariableScope) => throw new NotImplementedException("port: printer/namegenerator.go:PushScope");

    public void PopScope(bool reuseTempVariableScope) => throw new NotImplementedException("port: printer/namegenerator.go:PopScope");

    public string GenerateName(Node name) => throw new NotImplementedException("port: printer/namegenerator.go:GenerateName");

    public string MakeFileLevelOptimisticUniqueName(string name) => throw new NotImplementedException("port: printer/namegenerator.go:MakeFileLevelOptimisticUniqueName");
}

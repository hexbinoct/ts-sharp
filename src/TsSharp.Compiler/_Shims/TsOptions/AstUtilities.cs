// SHIM (lane tsoptions): stands for the ast/utilities lane's AstUtil members below (same signatures as that lane uses).
// Delete when the real ones land on main.
// Ported from TypeScript v7.1.2: tsc/internal/ast/utilities.go (signatures only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;

namespace TsSharp.Ast;

public static partial class AstUtil
{
    public static bool IsComputedNonLiteralName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:IsComputedNonLiteralName (needs ast lane)");

    public static string GetTextOfPropertyName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetTextOfPropertyName (needs ast lane)");

    public static (string value, bool ok) TryGetTextOfPropertyName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:TryGetTextOfPropertyName (needs ast lane)");
}

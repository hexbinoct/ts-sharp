// Ported from TypeScript v7.1.2: tsc/internal/ast/functionflags.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;

namespace TsSharp.Ast;

[Flags]
public enum FunctionFlags : uint
{
    Normal = 0,
    Generator = 1 << 0,
    Async = 1 << 1,
    Invalid = 1 << 2,
    AsyncGenerator = Async | Generator,
}

public static partial class AstUtil
{
    public static FunctionFlags GetFunctionFlags(Node node)
    {
        if (node == null)
        {
            return FunctionFlags.Invalid;
        }
        var data = node.BodyData();
        if (data == null)
        {
            return FunctionFlags.Invalid;
        }
        var flags = FunctionFlags.Normal;
        switch (node.Kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.MethodDeclaration:
                if (data.AsteriskToken != null)
                {
                    flags |= FunctionFlags.Generator;
                }
                goto case Kind.ArrowFunction;
            case Kind.ArrowFunction:
                if (HasSyntacticModifier(node, ModifierFlags.Async))
                {
                    flags |= FunctionFlags.Async;
                }
                break;
        }
        if (data.Body == null)
        {
            flags |= FunctionFlags.Invalid;
        }
        return flags;
    }
}

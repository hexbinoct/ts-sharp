// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.JsNum;
using TsSharp.Printing;

namespace TsSharp.Transformers.TsTransforms;

public static partial class TsTransformsUtil
{
    internal static Node constantExpression(object value, NodeFactory factory)
    {
        switch (value)
        {
            case string s:
                return factory.NewStringLiteral(s, TokenFlags.None);
            case Number n:
                if (n.IsInf())
                {
                    if (n > 0)
                    {
                        return factory.NewIdentifier("Infinity");
                    }
                    return factory.NewPrefixUnaryExpression(Kind.MinusToken, factory.NewIdentifier("Infinity"));
                }
                if (n.IsNaN())
                {
                    return factory.NewIdentifier("NaN");
                }
                if (n < 0)
                {
                    return factory.NewPrefixUnaryExpression(Kind.MinusToken, constantExpression(-n, factory));
                }
                return factory.NewNumericLiteral(n.String(), TokenFlags.None);
        }
        return null;
    }
}

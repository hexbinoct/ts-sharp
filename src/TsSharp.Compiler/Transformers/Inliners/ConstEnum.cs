// Ported from TypeScript v7.1.2: tsc/internal/transformers/inliners/constenum.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.Printing;
using TsSharp.Scanning;

namespace TsSharp.Transformers.Inliners;

public sealed partial class ConstEnumInliningTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal SourceFile currentSourceFile;
    internal EmitResolver emitResolver;
}

public static partial class InlinersUtil
{
    public static Transformer NewConstEnumInliningTransformer(TransformOptions opt)
    {
        var compilerOptions = opt.CompilerOptions;
        var emitContext = opt.Context;
        if (compilerOptions.GetIsolatedModules())
        {
            Debug.Fail("const enums are not inlined under isolated modules");
        }
        var tx = new ConstEnumInliningTransformer { compilerOptions = compilerOptions, emitResolver = opt.EmitResolver };
        return tx.NewTransformer(tx.visit, emitContext);
    }
}

public sealed partial class ConstEnumInliningTransformer
{
    internal Node visit(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            {
                var parse = EmitContext().ParseNode(node);
                if (parse == null)
                {
                    return Visitor().VisitEachChild(node);
                }
                var value = emitResolver.GetConstantValue(parse);
                if (value != null)
                {
                    Node replacement = null;
                    switch (value)
                    {
                        case Number v:
                            if (v.IsInf())
                            {
                                if (v.Abs() == v)
                                {
                                    replacement = Factory().NewIdentifier("Infinity");
                                }
                                else
                                {
                                    replacement = Factory().NewPrefixUnaryExpression(Kind.MinusToken, Factory().NewIdentifier("Infinity"));
                                }
                            }
                            else if (v.IsNaN())
                            {
                                replacement = Factory().NewIdentifier("NaN");
                            }
                            else if (v.Abs() == v)
                            {
                                replacement = Factory().NewNumericLiteral(v.String(), TokenFlags.None);
                            }
                            else
                            {
                                replacement = Factory().NewPrefixUnaryExpression(Kind.MinusToken, Factory().NewNumericLiteral(v.Abs().String(), TokenFlags.None));
                            }
                            break;
                        case string v:
                            replacement = Factory().NewStringLiteral(v, TokenFlags.None);
                            break;
                        case PseudoBigInt v: // technically not supported by strada, and issues a checker error, handled here for completeness
                            if (v.Equals(default(PseudoBigInt)))
                            {
                                replacement = Factory().NewBigIntLiteral("0", TokenFlags.None);
                            }
                            else if (!v.Negative)
                            {
                                replacement = Factory().NewBigIntLiteral(v.Base10Value, TokenFlags.None);
                            }
                            else
                            {
                                replacement = Factory().NewPrefixUnaryExpression(Kind.MinusToken, Factory().NewBigIntLiteral(v.Base10Value, TokenFlags.None));
                            }
                            break;
                    }

                    if (compilerOptions.RemoveComments.IsFalseOrUnknown())
                    {
                        var original = EmitContext().MostOriginal(node);
                        if (original != null && !AstUtil.NodeIsSynthesized(original))
                        {
                            var originalText = ScannerUtil.GetTextOfNode(original);
                            var escapedText = InlinersUtil.safeMultiLineComment(originalText);
                            EmitContext().AddSyntheticTrailingComment(replacement, Kind.MultiLineCommentTrivia, escapedText, false);
                        }
                    }
                    return replacement;
                }
                return Visitor().VisitEachChild(node);
            }
        }
        return Visitor().VisitEachChild(node);
    }
}

public static partial class InlinersUtil
{
    internal static string safeMultiLineComment(string text)
    {
        var b = new StringBuilder(text.Length + 2);
        b.Append(' ');
        while (true)
        {
            var i = text.IndexOf("*/", System.StringComparison.Ordinal);
            if (i < 0)
            {
                break;
            }
            b.Append(text, 0, i);
            b.Append("*_/");
            text = text[(i + 2)..];
        }
        b.Append(text);
        b.Append(' ');
        return b.ToString();
    }
}

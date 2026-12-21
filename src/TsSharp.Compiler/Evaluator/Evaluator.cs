// Ported from TypeScript v7.1.2: tsc/internal/evaluator/evaluator.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.JsNum;

namespace TsSharp.Evaluation;

public struct Result
{
    public object Value; // Go: any — null, string, jsnum.Number, bool or jsnum.PseudoBigInt
    public bool IsSyntacticallyString;
    public bool ResolvedOtherFiles;
    public bool HasExternalReferences;

    public Result(object value, bool isSyntacticallyString, bool resolvedOtherFiles, bool hasExternalReferences)
    {
        Value = value;
        IsSyntacticallyString = isSyntacticallyString;
        ResolvedOtherFiles = resolvedOtherFiles;
        HasExternalReferences = hasExternalReferences;
    }
}

public delegate Result Evaluator(Node expr, Node location);

public static partial class EvaluatorUtil
{
    public static Result NewResult(object value, bool isSyntacticallyString, bool resolvedOtherFiles, bool hasExternalReferences) =>
        new(value, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);

    public static Evaluator NewEvaluator(Evaluator evaluateEntity, OuterExpressionKinds outerExpressionsToSkip)
    {
        Evaluator evaluate = null;
        evaluate = (Node expr, Node location) =>
        {
            var isSyntacticallyString = false;
            var resolvedOtherFiles = false;
            var hasExternalReferences = false;
            // It's unclear when/whether we should consider skipping other kinds of outer expressions.
            // Type assertions intentionally break evaluation when evaluating literal types, such as:
            //     type T = `one ${"two" as any} three`; // string
            // But it's less clear whether such an assertion should break enum member evaluation:
            //     enum E {
            //       A = "one" as any
            //     }
            // SatisfiesExpressions and non-null assertions seem to have even less reason to break
            // emitting enum members as literals. However, these expressions also break Babel's
            // evaluation (but not esbuild's), and the isolatedModules errors we give depend on
            // our evaluation results, so we're currently being conservative so as to issue errors
            // on code that might break Babel.
            expr = AstUtil.SkipOuterExpressions(expr, outerExpressionsToSkip | OuterExpressionKinds.OEKParentheses);
            switch (expr.Kind)
            {
                case Kind.PrefixUnaryExpression:
                {
                    var result = evaluate(expr.AsPrefixUnaryExpression().Operand, location);
                    resolvedOtherFiles = result.ResolvedOtherFiles;
                    hasExternalReferences = result.HasExternalReferences;
                    if (result.Value is Number value)
                    {
                        switch (expr.AsPrefixUnaryExpression().Operator)
                        {
                            case Kind.PlusToken:
                                return new Result(value, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.MinusToken:
                                return new Result(-value, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.TildeToken:
                                return new Result(value.BitwiseNOT(), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                        }
                    }
                    break;
                }
                case Kind.BinaryExpression:
                {
                    var left = evaluate(expr.AsBinaryExpression().Left, location);
                    var right = evaluate(expr.AsBinaryExpression().Right, location);
                    var @operator = expr.AsBinaryExpression().OperatorToken.Kind;
                    isSyntacticallyString = (left.IsSyntacticallyString || right.IsSyntacticallyString) && expr.AsBinaryExpression().OperatorToken.Kind == Kind.PlusToken;
                    resolvedOtherFiles = left.ResolvedOtherFiles || right.ResolvedOtherFiles;
                    hasExternalReferences = left.HasExternalReferences || right.HasExternalReferences;
                    var leftIsNum = left.Value is Number;
                    var leftNum = leftIsNum ? (Number)left.Value : default;
                    var rightIsNum = right.Value is Number;
                    var rightNum = rightIsNum ? (Number)right.Value : default;
                    if (leftIsNum && rightIsNum)
                    {
                        switch (@operator)
                        {
                            case Kind.BarToken:
                                return new Result(leftNum.BitwiseOR(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.AmpersandToken:
                                return new Result(leftNum.BitwiseAND(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.GreaterThanGreaterThanToken:
                                return new Result(leftNum.SignedRightShift(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.GreaterThanGreaterThanGreaterThanToken:
                                return new Result(leftNum.UnsignedRightShift(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.LessThanLessThanToken:
                                return new Result(leftNum.LeftShift(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.CaretToken:
                                return new Result(leftNum.BitwiseXOR(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.AsteriskToken:
                                return new Result(leftNum * rightNum, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.SlashToken:
                                return new Result(leftNum / rightNum, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.PlusToken:
                                return new Result(leftNum + rightNum, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.MinusToken:
                                return new Result(leftNum - rightNum, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.PercentToken:
                                return new Result(leftNum.Remainder(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                            case Kind.AsteriskAsteriskToken:
                                return new Result(leftNum.Exponentiate(rightNum), isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                        }
                    }
                    var leftStr = left.Value as string;
                    var leftIsStr = leftStr != null;
                    var rightStr = right.Value as string;
                    var rightIsStr = rightStr != null;
                    if ((leftIsStr || leftIsNum) && (rightIsStr || rightIsNum) && @operator == Kind.PlusToken)
                    {
                        if (leftIsNum)
                        {
                            leftStr = leftNum.String();
                        }
                        if (rightIsNum)
                        {
                            rightStr = rightNum.String();
                        }
                        return new Result(leftStr + rightStr, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
                    }
                    break;
                }
                case Kind.StringLiteral:
                case Kind.NoSubstitutionTemplateLiteral:
                    return new Result(expr.Text(), true /*isSyntacticallyString*/, false, false);
                case Kind.TemplateExpression:
                    return evaluateTemplateExpression(expr, location, evaluate);
                case Kind.NumericLiteral:
                    return new Result(JsNumUtil.FromString(expr.Text()), false, false, false);
                case Kind.Identifier:
                    return evaluateEntity(expr, location);
                case Kind.ElementAccessExpression:
                case Kind.PropertyAccessExpression:
                    if (AstUtil.IsEntityNameExpression(expr.Expression()))
                    {
                        return evaluateEntity(expr, location);
                    }
                    break;
            }
            return new Result(null, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
        };
        return evaluate;
    }

    internal static Result evaluateTemplateExpression(Node expr, Node location, Evaluator evaluate)
    {
        var sb = new StringBuilder();
        sb.Append(expr.AsTemplateExpression().Head.Text());
        var resolvedOtherFiles = false;
        var hasExternalReferences = false;
        foreach (var span in expr.AsTemplateExpression().TemplateSpans.Nodes)
        {
            var spanResult = evaluate(span.Expression(), location);
            if (spanResult.Value == null)
            {
                return new Result(null, true /*isSyntacticallyString*/, false, false);
            }
            sb.Append(AnyToString(spanResult.Value));
            sb.Append(span.AsTemplateSpan().Literal.Text());
            resolvedOtherFiles = resolvedOtherFiles || spanResult.ResolvedOtherFiles;
            hasExternalReferences = hasExternalReferences || spanResult.HasExternalReferences;
        }
        return new Result(sb.ToString(), true, resolvedOtherFiles, hasExternalReferences);
    }

    public static string AnyToString(object v)
    {
        switch (v)
        {
            case string s:
                return s;
            case Number n:
                return n.String();
            case bool b:
                return CoreUtil.IfElse(b, "true", "false");
            case PseudoBigInt p:
                return p.String();
        }
        throw new InvalidOperationException("Unhandled case in AnyToString");
    }

    public static bool IsTruthy(object v)
    {
        switch (v)
        {
            case string s:
                return s.Length != 0;
            case Number n:
                return n != 0 && !n.IsNaN();
            case bool b:
                return b;
            case PseudoBigInt p:
                return p != default(PseudoBigInt);
        }
        throw new InvalidOperationException("Unhandled case in IsTruthy");
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (expressions, part 1)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Printing.ListFormat;
using static TsSharp.Printing.tokenEmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // Expressions
    //

    internal void emitKeywordExpression(Node node)
    {
        emitKeywordNode(node);
    }

    internal void emitArrayLiteralExpressionElement(Node node)
    {
        emitExpression(node, OperatorPrecedence.Spread);
    }

    internal void emitArrayLiteralExpression(Node node)
    {
        var n = node.AsArrayLiteralExpression();
        var state = enterNode(node);
        emitList(s_emitArrayLiteralExpressionElement, node, n.Elements, LFArrayLiteralExpressionElements | (n.MultiLine ? LFPreferNewLine : LFNone));
        exitNode(node, state);
    }

    internal void emitObjectLiteralExpression(Node node)
    {
        var n = node.AsObjectLiteralExpression();
        var state = enterNode(node);
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        generateAllMemberNames(n.Properties);
        emitList(s_emitObjectLiteralElement, node, n.Properties, LFObjectLiteralExpressionProperties |
            (n.MultiLine ? LFPreferNewLine : LFNone) |
            (shouldAllowTrailingComma(node, n.Properties) ? LFAllowTrailingComma : LFNone));
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    /// <summary>
    /// 1..toString is a valid property access, emit a dot after the literal.
    /// Also emit a dot if expression is a integer const enum value - it will appear in generated code as numeric literal.
    /// </summary>
    internal bool mayNeedDotDotForPropertyAccess(Node expression)
    {
        expression = AstUtil.SkipPartiallyEmittedExpressions(expression);
        if (AstUtil.IsNumericLiteral(expression))
        {
            // check if numeric literal is a decimal literal that was originally written with a dot
            var text = getLiteralTextOfNode(expression, null /*sourceFile*/, getLiteralTextFlags.NeverAsciiEscape);
            // If the number will be printed verbatim and it doesn't already contain a dot or an exponent indicator, add one
            // if the expression doesn't have any comments that will be emitted.
            return (expression.AsNumericLiteral().TokenFlags & TokenFlags.WithSpecifier) == 0 &&
                !text.Contains(ScannerUtil.TokenToString(Kind.DotToken), StringComparison.Ordinal) &&
                !text.Contains('E') &&
                !text.Contains('e');
        }
        return false;
    }

    internal void emitPropertyAccessExpression(Node node)
    {
        var n = node.AsPropertyAccessExpression();
        var state = enterNode(node);
        emitExpression(n.Expression, AstUtil.IsOptionalChain(node) ? OperatorPrecedence.OptionalChain : OperatorPrecedence.Member);
        var token = n.QuestionDotToken;
        if (token == null)
        {
            token = emitContext.Factory.NewToken(Kind.DotToken);
            token.Loc = CoreUtil.NewTextRange(n.Expression.End(), node.Name().Pos());
            emitContext.AddEmitFlags(token, EFNoSourceMap);
        }
        var linesBeforeDot = getLinesBetweenNodes(node, n.Expression, token);
        writeLineRepeat(linesBeforeDot);
        increaseIndentIf(linesBeforeDot > 0);
        var shouldEmitDotDot = token.Kind != Kind.QuestionDotToken &&
            mayNeedDotDotForPropertyAccess(n.Expression) &&
            !writer.HasTrailingComment() &&
            !writer.HasTrailingWhitespace();
        if (shouldEmitDotDot)
        {
            writePunctuation(".");
        }
        if (n.QuestionDotToken != null)
        {
            emitTokenNode(token);
        }
        else
        {
            emitToken(Kind.DotToken, n.Expression.End(), WriteKind.Punctuation, node);
        }
        var linesAfterDot = getLinesBetweenNodes(node, token, node.Name());
        writeLineRepeat(linesAfterDot);
        increaseIndentIf(linesAfterDot > 0);
        emitMemberName(node.Name());
        decreaseIndentIf(linesAfterDot > 0);
        decreaseIndentIf(linesBeforeDot > 0);
        exitNode(node, state);
    }

    internal void emitElementAccessExpression(Node node)
    {
        var n = node.AsElementAccessExpression();
        var state = enterNode(node);
        emitExpression(n.Expression, AstUtil.IsOptionalChain(node) ? OperatorPrecedence.OptionalChain : OperatorPrecedence.Member);
        emitTokenNode(n.QuestionDotToken);
        emitToken(Kind.OpenBracketToken, PrinterUtil.greatestEnd(-1, n.Expression, n.QuestionDotToken), WriteKind.Punctuation, node);
        emitExpression(n.ArgumentExpression, OperatorPrecedence.Comma);
        emitToken(Kind.CloseBracketToken, n.ArgumentExpression.End(), WriteKind.Punctuation, node);
        exitNode(node, state);
    }

    internal void emitArgument(Node node)
    {
        emitExpression(node, OperatorPrecedence.Spread);
    }

    internal void emitCallee(Node callee, Node parentNode)
    {
        if (shouldEmitIndirectCall(parentNode))
        {
            writePunctuation("(");
            writeLiteral("0");
            writePunctuation(",");
            writeSpace();
            emitExpression(callee, OperatorPrecedence.Comma);
            writePunctuation(")");
        }
        else if (parentNode.Kind == Kind.CallExpression && PrinterUtil.isNewExpressionWithoutArguments(AstUtil.SkipPartiallyEmittedExpressions(callee)))
        {
            // Parenthesize `new C` inside of a CallExpression so it is treated as `(new C)()` and not `new C()`
            emitExpression(callee, OperatorPrecedence.Parentheses);
        }
        else
        {
            emitExpression(callee, AstUtil.IsOptionalChain(parentNode) ? OperatorPrecedence.OptionalChain : OperatorPrecedence.Member);
        }
    }

    internal void emitCallExpression(Node node)
    {
        var n = node.AsCallExpression();
        var state = enterNode(node);
        emitCallee(n.Expression, node);
        emitTokenNode(n.QuestionDotToken);
        emitTypeArguments(node, n.TypeArguments);
        emitList(s_emitArgument, node, n.Arguments, LFCallExpressionArguments);
        exitNode(node, state);
    }

    internal void emitNewExpression(Node node)
    {
        var n = node.AsNewExpression();
        var state = enterNode(node);
        emitToken(Kind.NewKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        if (PrinterUtil.hasUnparenthesizedCallAtStartOfMemberChain(n.Expression))
        {
            // Parenthesize `C()` or `C().D` inside of a NewExpression so it is treated as `new (C())` or `new (C().D)`
            // and not `new C()` or `new C().D`
            emitExpression(n.Expression, OperatorPrecedence.Parentheses);
        }
        else
        {
            emitExpression(n.Expression, OperatorPrecedence.Member);
        }
        emitTypeArguments(node, n.TypeArguments);
        emitList(s_emitArgument, node, n.Arguments, LFNewExpressionArguments);
        exitNode(node, state);
    }

    internal void emitTemplateLiteral(Node node)
    {
        switch (node.Kind)
        {
            case Kind.NoSubstitutionTemplateLiteral:
                emitNoSubstitutionTemplateLiteral(node);
                break;
            case Kind.TemplateExpression:
                emitTemplateExpression(node);
                break;
            default:
                throw new InvalidOperationException("unhandled TemplateLiteral: " + node.Kind.String());
        }
    }

    internal void emitTaggedTemplateExpression(Node node)
    {
        var n = node.AsTaggedTemplateExpression();
        var state = enterNode(node);
        emitCallee(n.Tag, node);
        emitTypeArguments(node, n.TypeArguments);
        writeSpace();
        emitTemplateLiteral(n.Template);
        exitNode(node, state);
    }

    internal void emitTypeAssertionExpression(Node node)
    {
        var n = node.AsTypeAssertion();
        var state = enterNode(node);
        writePunctuation("<");
        emitTypeNodeOutsideExtends(n.Type);
        writePunctuation(">");
        emitExpression(n.Expression, OperatorPrecedence.Update);
        exitNode(node, state);
    }

    internal void emitParenthesizedExpression(Node node)
    {
        var n = node.AsParenthesizedExpression();
        var state = enterNode(node);
        var openParenPos = emitToken(Kind.OpenParenToken, node.Pos(), WriteKind.Punctuation, node);
        var indented = writeLineSeparatorsAndIndentBefore(n.Expression, node);
        emitExpression(n.Expression, OperatorPrecedence.Comma);
        writeLineSeparatorsAfter(n.Expression, node);
        decreaseIndentIf(indented);
        var closeParenPos = openParenPos;
        if (n.Expression != null)
        {
            closeParenPos = n.Expression.End();
        }
        emitToken(Kind.CloseParenToken, closeParenPos, WriteKind.Punctuation, node);
        exitNode(node, state);
    }

    internal void emitFunctionExpression(Node node)
    {
        var n = node.AsFunctionExpression();
        var state = enterNode(node);
        generateNameIfNeeded(node.Name());
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        writeKeyword("function");
        emitTokenNode(n.AsteriskToken);
        writeSpace();
        emitIdentifierNameNode(node.Name());
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        emitFunctionBodyNode(node.Body());
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitConciseBody(Node node)
    {
        if (AstUtil.IsBlock(node))
        {
            emitFunctionBody(node);
        }
        else if (AstUtil.IsObjectLiteralExpression(AstUtil.GetLeftmostExpression(node, false /*stopAtCallExpressions*/)))
        {
            // Wrap in ParenthesizedExpression to ensure parens are emitted after any leading
            // PartiallyEmittedExpression comments, matching TypeScript's factory-time wrapping
            // via parenthesizeConciseBodyOfArrowFunction.
            var paren = emitContext.Factory.NewParenthesizedExpression(node);
            paren.Loc = node.Loc;
            emitExpression(paren, OperatorPrecedence.Lowest);
        }
        else if (AstUtil.IsExpression(node))
        {
            emitExpression(node, OperatorPrecedence.Yield);
        }
        else
        {
            throw new InvalidOperationException("unexpected ConciseBody: " + node.Kind.String());
        }
    }

    internal void emitArrowFunction(Node node)
    {
        var n = node.AsArrowFunction();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitTypeParameters(node, n.TypeParameters);
        emitParametersForArrow(node, n.Parameters);
        emitTypeAnnotation(n.Type);
        writeSpace();
        emitTokenNode(n.EqualsGreaterThanToken);
        writeSpace();
        emitConciseBody(node.Body());
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitDeleteExpression(Node node)
    {
        var state = enterNode(node);
        emitToken(Kind.DeleteKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitExpression(node.AsDeleteExpression().Expression, OperatorPrecedence.Unary);
        exitNode(node, state);
    }

    internal void emitTypeOfExpression(Node node)
    {
        var state = enterNode(node);
        emitToken(Kind.TypeOfKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitExpression(node.AsTypeOfExpression().Expression, OperatorPrecedence.Unary);
        exitNode(node, state);
    }

    internal void emitVoidExpression(Node node)
    {
        var state = enterNode(node);
        emitToken(Kind.VoidKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitExpression(node.AsVoidExpression().Expression, OperatorPrecedence.Unary);
        exitNode(node, state);
    }

    internal void emitAwaitExpression(Node node)
    {
        var state = enterNode(node);
        emitToken(Kind.AwaitKeyword, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitExpression(node.AsAwaitExpression().Expression, OperatorPrecedence.Unary);
        exitNode(node, state);
    }

    internal void emitPrefixUnaryExpression(Node node)
    {
        var n = node.AsPrefixUnaryExpression();
        var state = enterNode(node);
        var @operator = n.Operator;
        var operand = n.Operand;
        emitToken(@operator, node.Pos(), WriteKind.Operator, node);

        // In some cases, we need to emit a space between the operator and the operand. One obvious case
        // is when the operator is an identifier, like delete or typeof. We also need to do this for plus
        // and minus expressions in certain cases. Specifically, consider the following two cases (parens
        // are just for clarity of exposition, and not part of the source code):
        //
        //  (+(+1))
        //  (+(++1))
        //
        // We need to emit a space in both cases. In the first case, the absence of a space will make
        // the resulting expression a prefix increment operation. And in the second, it will make the resulting
        // expression a prefix increment whose operand is a plus expression - (++(+x))
        // The same is true of minus of course.
        if (operand.Kind == Kind.PrefixUnaryExpression)
        {
            var inner = operand.AsPrefixUnaryExpression().Operator;
            if ((@operator == Kind.PlusToken && (inner == Kind.PlusToken || inner == Kind.PlusPlusToken)) ||
                (@operator == Kind.MinusToken && (inner == Kind.MinusToken || inner == Kind.MinusMinusToken)))
            {
                writeSpace();
            }
        }

        emitExpression(n.Operand, OperatorPrecedence.Unary);
        exitNode(node, state);
    }

    internal void emitPostfixUnaryExpression(Node node)
    {
        var n = node.AsPostfixUnaryExpression();
        var state = enterNode(node);
        emitExpression(n.Operand, OperatorPrecedence.LeftHandSide);
        emitToken(n.Operator, n.Operand.End(), WriteKind.Operator, node);
        exitNode(node, state);
    }

    /// <summary>
    /// This function determines whether an expression consists of a homogeneous set of
    /// literal expressions or binary plus expressions that all share the same literal kind.
    /// It is used to determine whether the right-hand operand of a binary plus expression can be
    /// emitted without parentheses.
    /// </summary>
    internal Kind getLiteralKindOfBinaryPlusOperand(Node node)
    {
        node = AstUtil.SkipPartiallyEmittedExpressions(node);

        if (AstUtil.IsLiteralKind(node.Kind))
        {
            return node.Kind;
        }

        if (node.Kind == Kind.BinaryExpression)
        {
            var n = node.AsBinaryExpression();
            if (n.OperatorToken.Kind == Kind.PlusToken)
            {
                // !!! Determine if caching this is worthwhile over recomputing
                var leftKind = getLiteralKindOfBinaryPlusOperand(n.Left);
                var literalKind = Kind.Unknown;
                if (AstUtil.IsLiteralKind(leftKind) && leftKind == getLiteralKindOfBinaryPlusOperand(n.Right))
                {
                    literalKind = leftKind;
                }

                return literalKind;
            }
        }

        return Kind.Unknown;
    }

    internal (OperatorPrecedence leftPrec, OperatorPrecedence rightPrec) getBinaryExpressionPrecedence(Node node)
    {
        var n = node.AsBinaryExpression();
        var precedence = AstUtil.GetExpressionPrecedence(node);
        var leftPrec = precedence;
        var rightPrec = precedence;
        switch (precedence)
        {
            case OperatorPrecedence.Comma:
                // No need to parenthesize the right operand when the binary operator and
                // operand are both ,:
                //  x,(a,b)     => x,a,b
                break;
            case OperatorPrecedence.Assignment:
                // assignment is right-associative
                leftPrec = OperatorPrecedence.Conditional;
                rightPrec = OperatorPrecedence.Yield;
                break;
            case OperatorPrecedence.LogicalOR:
                rightPrec = OperatorPrecedence.LogicalAND;
                break;
            case OperatorPrecedence.LogicalAND:
                rightPrec = OperatorPrecedence.BitwiseOR;
                break;
            case OperatorPrecedence.BitwiseOR:
                // No need to parenthesize the right operand when the binary operator and
                // operand are both | due to the associative property of mathematics:
                //  x|(a|b)     => x|a|b
                break;
            case OperatorPrecedence.BitwiseXOR:
                // No need to parenthesize the right operand when the binary operator and
                // operand are both ^ due to the associative property of mathematics:
                //  x^(a^b)     => x^a^b
                break;
            case OperatorPrecedence.BitwiseAND:
                // No need to parenthesize the right operand when the binary operator and
                // operand are both & due to the associative property of mathematics:
                //  x&(a&b)     => x&a&b
                break;
            case OperatorPrecedence.Equality:
                rightPrec = OperatorPrecedence.Relational;
                break;
            case OperatorPrecedence.Relational:
                rightPrec = OperatorPrecedence.Shift;
                break;
            case OperatorPrecedence.Shift:
                rightPrec = OperatorPrecedence.Additive;
                break;
            case OperatorPrecedence.Additive:
                if (n.OperatorToken.Kind == Kind.PlusToken && PrinterUtil.isBinaryOperation(n.Right, Kind.PlusToken))
                {
                    var leftKind = getLiteralKindOfBinaryPlusOperand(n.Left);
                    if (AstUtil.IsLiteralKind(leftKind) && leftKind == getLiteralKindOfBinaryPlusOperand(n.Right))
                    {
                        // No need to parenthesize the right operand when the binary operator
                        // is plus (+) if both the left and right operands consist solely of either
                        // literals of the same kind or binary plus (+) expressions for literals of
                        // the same kind (recursively).
                        //  "a"+(1+2)       => "a"+(1+2)
                        //  "a"+("b"+"c")   => "a"+"b"+"c"
                        break;
                    }
                }
                rightPrec = OperatorPrecedence.Multiplicative;
                break;
            case OperatorPrecedence.Multiplicative:
                if (n.OperatorToken.Kind == Kind.AsteriskToken && PrinterUtil.isBinaryOperation(n.Right, Kind.AsteriskToken))
                {
                    // No need to parenthesize the right operand when the binary operator and
                    // operand are both * due to the associative property of mathematics:
                    //  x*(a*b)     => x*a*b
                    break;
                }
                rightPrec = OperatorPrecedence.Exponentiation;
                break;
            case OperatorPrecedence.Exponentiation:
                // exponentiation is right-associative
                leftPrec = OperatorPrecedence.Update;
                break;
            default:
                throw new InvalidOperationException("unhandled precedence: " + (int)precedence);
        }
        return (leftPrec, rightPrec);
    }

    internal void emitBinaryExpression(Node node)
    {
        var n = node.AsBinaryExpression();
        var (leftPrec, rightPrec) = getBinaryExpressionPrecedence(node);
        var emittedLeft = AstUtil.SkipPartiallyEmittedExpressions(n.Left);
        if (PrinterUtil.isSynthesizedForEmit(emittedLeft) && emittedLeft.Kind == Kind.BinaryExpression && PrinterUtil.mixingBinaryOperatorsRequiresParentheses(n.OperatorToken.Kind, emittedLeft.AsBinaryExpression().OperatorToken.Kind))
        {
            leftPrec = OperatorPrecedence.Highest;
        }
        var emittedRight = AstUtil.SkipPartiallyEmittedExpressions(n.Right);
        if (PrinterUtil.isSynthesizedForEmit(emittedRight) && emittedRight.Kind == Kind.BinaryExpression && PrinterUtil.mixingBinaryOperatorsRequiresParentheses(n.OperatorToken.Kind, emittedRight.AsBinaryExpression().OperatorToken.Kind))
        {
            rightPrec = OperatorPrecedence.Highest;
        }
        var state = enterNode(node);
        emitExpression(n.Left, leftPrec);
        var linesBeforeOperator = getLinesBetweenNodes(node, n.Left, n.OperatorToken);
        var linesAfterOperator = getLinesBetweenNodes(node, n.OperatorToken, n.Right);
        writeLinesAndIndent(linesBeforeOperator, n.OperatorToken.Kind != Kind.CommaToken /*writeSpaceIfNotIndenting*/);
        emitTokenNodeEx(n.OperatorToken, tefNoSourceMaps);
        writeLinesAndIndent(linesAfterOperator, true /*writeSpaceIfNotIndenting*/); // Binary operators should have a space before the comment starts
        emitExpression(n.Right, rightPrec);
        decreaseIndentIf(linesAfterOperator > 0);
        decreaseIndentIf(linesBeforeOperator > 0);
        exitNode(node, state);
    }

    internal void emitShortCircuitExpression(Node node)
    {
        if (PrinterUtil.isBinaryOperation(AstUtil.SkipPartiallyEmittedExpressions(node), Kind.QuestionQuestionToken))
        {
            emitExpression(node, OperatorPrecedence.Coalesce);
        }
        else
        {
            emitExpression(node, OperatorPrecedence.LogicalOR);
        }
    }
}

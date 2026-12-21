// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (lines 4203-4916: expressions up to update expressions)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Parsing.ParserUtil;

namespace TsSharp.Parsing;

public sealed partial class Parser
{
    internal Node parseExpression()
    {
        // Expression[in]:
        //      AssignmentExpression[in]
        //      Expression[in] , AssignmentExpression[in]

        // clear the decorator context when parsing Expression, as it should be unambiguous when parsing a decorator
        var saveContextFlags = contextFlags;
        contextFlags &= ~NodeFlags.DecoratorContext;
        var pos = nodePos();
        var expr = parseAssignmentExpressionOrHigher();
        while (true)
        {
            var operatorToken = parseOptionalToken(Kind.CommaToken);
            if (operatorToken == null)
            {
                break;
            }
            expr = makeBinaryExpression(expr, operatorToken, parseAssignmentExpressionOrHigher(), pos);
        }
        contextFlags = saveContextFlags;
        return expr;
    }

    internal static readonly Func<Parser, Node> s_parseExpression = static p => p.parseExpression();

    internal static readonly Func<Parser, Node> s_parseAssignmentExpressionOrHigher = static p => p.parseAssignmentExpressionOrHigher();

    internal Node parseExpressionAllowIn() => doInContext(NodeFlags.DisallowInContext, false, s_parseExpression);

    internal Node parseAssignmentExpressionOrHigher() => parseAssignmentExpressionOrHigherWorker(true /*allowReturnTypeInArrowFunction*/);

    internal Node parseAssignmentExpressionOrHigherWorker(bool allowReturnTypeInArrowFunction)
    {
        //  AssignmentExpression[in,yield]:
        //      1) ConditionalExpression[?in,?yield]
        //      2) LeftHandSideExpression = AssignmentExpression[?in,?yield]
        //      3) LeftHandSideExpression AssignmentOperator AssignmentExpression[?in,?yield]
        //      4) ArrowFunctionExpression[?in,?yield]
        //      5) AsyncArrowFunctionExpression[in,yield,await]
        //      6) [+Yield] YieldExpression[?In]
        //
        // Note: for ease of implementation we treat productions '2' and '3' as the same thing.
        // (i.e. they're both BinaryExpressions with an assignment operator in it).
        // First, do the simple check if we have a YieldExpression (production '6').
        if (isYieldExpression())
        {
            return parseYieldExpression();
        }
        // Then, check if we have an arrow function (production '4' and '5') that starts with a parenthesized
        // parameter list or is an async arrow function.
        //
        // If we do successfully parse arrow-function, we must *not* recurse for productions 1, 2 or 3. An ArrowFunction is
        // not a LeftHandSideExpression, nor does it start a ConditionalExpression.  So we are done
        // with AssignmentExpression if we see one.
        var arrowExpression = tryParseParenthesizedArrowFunctionExpression(allowReturnTypeInArrowFunction);
        if (arrowExpression != null)
        {
            return arrowExpression;
        }
        arrowExpression = tryParseAsyncSimpleArrowFunctionExpression(allowReturnTypeInArrowFunction);
        if (arrowExpression != null)
        {
            return arrowExpression;
        }
        // Now try to see if we're in production '1', '2' or '3'.  A conditional expression can
        // start with a LogicalOrExpression, while the assignment productions can only start with
        // LeftHandSideExpressions.
        //
        // So, first, we try to just parse out a BinaryExpression.  If we get something that is a
        // LeftHandSide or higher, then we can try to parse out the assignment expression part.
        // Otherwise, we try to parse out the conditional expression bit.  We want to allow any
        // binary expression here, so we pass in the 'lowest' precedence here so that it matches
        // and consumes anything.
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var expr = parseBinaryExpressionOrHigher(OperatorPrecedence.Lowest);
        // To avoid a look-ahead, we did not handle the case of an arrow function with a single un-parenthesized
        // parameter ('x => ...') above. We handle it here by checking if the parsed expression was a single
        // identifier and the current token is an arrow.
        if (expr.Kind == Kind.Identifier && token == Kind.EqualsGreaterThanToken)
        {
            return parseSimpleArrowFunctionExpression(pos, expr, allowReturnTypeInArrowFunction, jsdoc, null /*asyncModifier*/);
        }
        // Now see if we might be in cases '2' or '3'.
        // If the expression was a LHS expression, and we have an assignment operator, then
        // we're in '2' or '3'. Consume the assignment and return.
        //
        // Note: we call reScanGreaterToken so that we get an appropriately merged token
        // for cases like `> > =` becoming `>>=`
        if (IsLeftHandSideExpression(expr) && IsAssignmentOperator(reScanGreaterThanToken()))
        {
            var operatorToken = parseTokenNode();
            return makeBinaryExpression(expr, operatorToken, parseAssignmentExpressionOrHigherWorker(allowReturnTypeInArrowFunction), pos);
        }
        // It wasn't an assignment or a lambda.  This is a conditional expression:
        return parseConditionalExpressionRest(expr, pos, allowReturnTypeInArrowFunction);
    }

    internal bool isYieldExpression()
    {
        if (token == Kind.YieldKeyword)
        {
            // If we have a 'yield' keyword, and this is a context where yield expressions are
            // allowed, then definitely parse out a yield expression.
            if (inYieldContext())
            {
                return true;
            }

            // We're in a context where 'yield expr' is not allowed.  However, if we can
            // definitely tell that the user was trying to parse a 'yield expr' and not
            // just a normal expr that start with a 'yield' identifier, then parse out
            // a 'yield expr'.  We can then report an error later that they are only
            // allowed in generator expressions.
            return lookAhead(static p => p.nextTokenIsIdentifierOrKeywordOrLiteralOnSameLine());
        }
        return false;
    }

    internal Node parseYieldExpression()
    {
        var pos = nodePos();
        // YieldExpression[In] :
        //      yield
        //      yield [no LineTerminator here] [Lexical goal InputElementRegExp]AssignmentExpression[?In, Yield]
        //      yield [no LineTerminator here] * [Lexical goal InputElementRegExp]AssignmentExpression[?In, Yield]
        nextToken();
        Node result;
        if (!hasPrecedingLineBreak() && (token == Kind.AsteriskToken || isStartOfExpression()))
        {
            var asteriskToken = parseOptionalToken(Kind.AsteriskToken);
            result = factory.NewYieldExpression(asteriskToken, parseAssignmentExpressionOrHigher());
        }
        else
        {
            // if the next token is not on the same line as yield.  or we don't have an '*' or
            // the start of an expression, then this is just a simple "yield" expression.
            result = factory.NewYieldExpression(null /*asteriskToken*/, null /*expression*/);
        }
        return finishNode(result, pos);
    }

    internal Tristate isParenthesizedArrowFunctionExpression()
    {
        if (token == Kind.OpenParenToken || token == Kind.LessThanToken || token == Kind.AsyncKeyword)
        {
            var state = mark();
            var result = nextIsParenthesizedArrowFunctionExpression();
            rewind(state);
            return result;
        }
        if (token == Kind.EqualsGreaterThanToken)
        {
            // ERROR RECOVERY TWEAK:
            // If we see a standalone => try to parse it as an arrow function expression as that's
            // likely what the user intended to write.
            return Tristate.TSTrue;
        }
        // Definitely not a parenthesized arrow function.
        return Tristate.TSFalse;
    }

    internal Tristate nextIsParenthesizedArrowFunctionExpression()
    {
        if (token == Kind.AsyncKeyword)
        {
            nextToken();
            if (hasPrecedingLineBreak())
            {
                return Tristate.TSFalse;
            }
            if (token != Kind.OpenParenToken && token != Kind.LessThanToken)
            {
                return Tristate.TSFalse;
            }
        }
        var first = token;
        var second = nextToken();
        if (first == Kind.OpenParenToken)
        {
            if (second == Kind.CloseParenToken)
            {
                // Simple cases: "() =>", "(): ", and "() {".
                // This is an arrow function with no parameters.
                // The last one is not actually an arrow function,
                // but this is probably what the user intended.
                var third = nextToken();
                switch (third)
                {
                    case Kind.EqualsGreaterThanToken:
                    case Kind.ColonToken:
                    case Kind.OpenBraceToken:
                        return Tristate.TSTrue;
                }
                return Tristate.TSFalse;
            }
            // If encounter "([" or "({", this could be the start of a binding pattern.
            if (second == Kind.OpenBracketToken || second == Kind.OpenBraceToken)
            {
                return Tristate.TSUnknown;
            }
            // Simple case: "(..."
            // This is an arrow function with a rest parameter.
            if (second == Kind.DotDotDotToken)
            {
                return Tristate.TSTrue;
            }
            // Check for "(xxx yyy", where xxx is a modifier and yyy is an identifier. This
            // isn't actually allowed, but we want to treat it as a lambda so we can provide
            // a good error message.
            if (IsModifierKind(second) && second != Kind.AsyncKeyword && lookAhead(static p => p.nextTokenIsIdentifier()))
            {
                if (nextToken() == Kind.AsKeyword)
                {
                    // https://github.com/microsoft/TypeScript/issues/44466
                    return Tristate.TSFalse;
                }
                return Tristate.TSTrue;
            }
            // If we had "(" followed by something that's not an identifier,
            // then this definitely doesn't look like a lambda.  "this" is not
            // valid, but we want to parse it and then give a semantic error.
            if (!isIdentifier() && second != Kind.ThisKeyword)
            {
                return Tristate.TSFalse;
            }
            switch (nextToken())
            {
                case Kind.ColonToken:
                    // If we have something like "(a:", then we must have a
                    // type-annotated parameter in an arrow function expression.
                    return Tristate.TSTrue;
                case Kind.QuestionToken:
                    nextToken();
                    // If we have "(a?:" or "(a?," or "(a?=" or "(a?)" then it is definitely a lambda.
                    if (token == Kind.ColonToken || token == Kind.CommaToken || token == Kind.EqualsToken || token == Kind.CloseParenToken)
                    {
                        return Tristate.TSTrue;
                    }
                    // Otherwise it is definitely not a lambda.
                    return Tristate.TSFalse;
                case Kind.CommaToken:
                case Kind.EqualsToken:
                case Kind.CloseParenToken:
                    // If we have "(a," or "(a=" or "(a)" this *could* be an arrow function
                    return Tristate.TSUnknown;
            }
            // It is definitely not an arrow function
            return Tristate.TSFalse;
        }
        else
        {
            Debug.Assert(first == Kind.LessThanToken);
            // If we have "<" not followed by an identifier,
            // then this definitely is not an arrow function.
            if (!isIdentifier() && token != Kind.ConstKeyword)
            {
                return Tristate.TSFalse;
            }
            // JSX overrides
            if (languageVariant == LanguageVariant.JSX)
            {
                var isArrowFunctionInJsx = lookAhead(static p =>
                {
                    p.parseOptional(Kind.ConstKeyword);
                    var third = p.nextToken();
                    if (third == Kind.ExtendsKeyword)
                    {
                        var fourth = p.nextToken();
                        switch (fourth)
                        {
                            case Kind.EqualsToken:
                            case Kind.GreaterThanToken:
                            case Kind.SlashToken:
                                return false;
                        }
                        return true;
                    }
                    else if (third == Kind.CommaToken || third == Kind.EqualsToken)
                    {
                        return true;
                    }
                    return false;
                });
                if (isArrowFunctionInJsx)
                {
                    return Tristate.TSTrue;
                }
                return Tristate.TSFalse;
            }
            // This *could* be a parenthesized arrow function.
            return Tristate.TSUnknown;
        }
    }

    internal Node tryParseParenthesizedArrowFunctionExpression(bool allowReturnTypeInArrowFunction)
    {
        var tristate = isParenthesizedArrowFunctionExpression();
        if (tristate == Tristate.TSFalse)
        {
            // It's definitely not a parenthesized arrow function expression.
            return null;
        }
        // If we definitely have an arrow function, then we can just parse one, not requiring a
        // following => or { token. Otherwise, we *might* have an arrow function.  Try to parse
        // it out, but don't allow any ambiguity, and return 'undefined' if this could be an
        // expression instead.
        if (tristate == Tristate.TSTrue)
        {
            return parseParenthesizedArrowFunctionExpression(true /*allowAmbiguity*/, true /*allowReturnTypeInArrowFunction*/);
        }
        var state = mark();
        var result = parsePossibleParenthesizedArrowFunctionExpression(allowReturnTypeInArrowFunction);
        if (result == null)
        {
            rewind(state);
        }
        return result;
    }

    internal Node parseParenthesizedArrowFunctionExpression(bool allowAmbiguity, bool allowReturnTypeInArrowFunction)
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var modifiers = parseModifiersForArrowFunction();
        var isAsync = modifierListHasAsync(modifiers);
        var signatureFlags = isAsync ? ParseFlags.Await : ParseFlags.None;
        // Arrow functions are never generators.
        //
        // If we're speculatively parsing a signature for a parenthesized arrow function, then
        // we have to have a complete parameter list.  Otherwise we might see something like
        // a => (b => c)
        // And think that "(b =>" was actually a parenthesized arrow function with a missing
        // close paren.
        var typeParameters = parseTypeParameters();
        NodeList parameters;
        if (!parseExpected(Kind.OpenParenToken))
        {
            if (!allowAmbiguity)
            {
                return null;
            }
            parameters = createMissingList();
        }
        else
        {
            if (!allowAmbiguity)
            {
                var maybeParameters = parseParametersWorker(signatureFlags, allowAmbiguity);
                if (maybeParameters == null)
                {
                    return null;
                }
                parameters = maybeParameters;
            }
            else
            {
                parameters = parseParametersWorker(signatureFlags, allowAmbiguity);
            }
            if (!parseExpected(Kind.CloseParenToken) && !allowAmbiguity)
            {
                return null;
            }
        }
        var hasReturnColon = token == Kind.ColonToken;
        var returnType = parseReturnType(Kind.ColonToken /*isType*/, false);
        if (returnType != null && !allowAmbiguity && typeHasArrowFunctionBlockingParseError(returnType))
        {
            return null;
        }
        // Parsing a signature isn't enough.
        // Parenthesized arrow signatures often look like other valid expressions.
        // So we need just a bit of lookahead to ensure that it can only be a signature.
        var unwrappedType = returnType;
        while (unwrappedType != null && unwrappedType.Kind == Kind.ParenthesizedType)
        {
            unwrappedType = unwrappedType.Type(); // Skip parens if need be
        }
        if (!allowAmbiguity && token != Kind.EqualsGreaterThanToken && token != Kind.OpenBraceToken)
        {
            // Returning undefined here will cause our caller to rewind to where we started from.
            return null;
        }
        // If we have an arrow, then try to parse the body. Even if not, try to parse if we
        // have an opening brace, just in case we're in an error state.
        var lastToken = token;
        var equalsGreaterThanToken = parseExpectedToken(Kind.EqualsGreaterThanToken);
        Node body;
        if (lastToken == Kind.EqualsGreaterThanToken || lastToken == Kind.OpenBraceToken)
        {
            body = parseArrowFunctionExpressionBody(isAsync, allowReturnTypeInArrowFunction);
        }
        else
        {
            body = parseIdentifier();
        }
        // Given:
        //     x ? y => ({ y }) : z => ({ z })
        // We try to parse the body of the first arrow function by looking at:
        //     ({ y }) : z => ({ z })
        // This is a valid arrow function with "z" as the return type.
        //
        // But, if we're in the true side of a conditional expression, this colon
        // terminates the expression, so we cannot allow a return type if we aren't
        // certain whether or not the preceding text was parsed as a parameter list.
        if (!allowReturnTypeInArrowFunction && hasReturnColon)
        {
            // However, if the arrow function we were able to parse is followed by another colon
            // as in:
            //     a ? (x): string => x : null
            // Then allow the arrow function, and treat the second colon as terminating
            // the conditional expression. It's okay to do this because this code would
            // be a syntax error in JavaScript (as the second colon shouldn't be there).
            if (token != Kind.ColonToken)
            {
                return null;
            }
        }
        var result = finishNode(factory.NewArrowFunction(modifiers, typeParameters, parameters, returnType, null /*fullSignature*/, equalsGreaterThanToken, body), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal ModifierList parseModifiersForArrowFunction()
    {
        if (token == Kind.AsyncKeyword)
        {
            var pos = nodePos();
            nextToken();
            var modifier = finishNode(factory.NewModifier(Kind.AsyncKeyword), pos);
            return newModifierList(modifier.Loc, [modifier]);
        }
        return null;
    }

    /// <summary>If true, we should abort parsing an error function.</summary>
    internal static bool typeHasArrowFunctionBlockingParseError(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TypeReference:
                return NodeIsMissing(node.AsTypeReferenceNode().TypeName);
            case Kind.FunctionType:
            case Kind.ConstructorType:
                return isMissingNodeList(node.FunctionLikeData().Parameters) || typeHasArrowFunctionBlockingParseError(node.Type());
            case Kind.ParenthesizedType:
                return typeHasArrowFunctionBlockingParseError(node.Type());
        }
        return false;
    }

    internal Node parseArrowFunctionExpressionBody(bool isAsync, bool allowReturnTypeInArrowFunction)
    {
        if (token == Kind.OpenBraceToken)
        {
            return parseFunctionBlock(isAsync ? ParseFlags.Await : ParseFlags.None, null /*diagnosticMessage*/);
        }
        if (token != Kind.SemicolonToken && token != Kind.FunctionKeyword && token != Kind.ClassKeyword && isStartOfStatement() && !isStartOfExpressionStatement())
        {
            // Check if we got a plain statement (i.e. no expression-statements, no function/class expressions/declarations)
            //
            // Here we try to recover from a potential error situation in the case where the
            // user meant to supply a block.
            //
            // Note: even when 'IgnoreMissingOpenBrace' is passed, parseBody will still error.
            return parseFunctionBlock(ParseFlags.IgnoreMissingOpenBrace | (isAsync ? ParseFlags.Await : ParseFlags.None), null /*diagnosticMessage*/);
        }
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.AwaitContext, isAsync);
        setContextFlags(NodeFlags.YieldContext, false);
        var node = parseAssignmentExpressionOrHigherWorker(allowReturnTypeInArrowFunction);
        contextFlags = saveContextFlags;
        return node;
    }

    internal bool isStartOfExpressionStatement()
    {
        // As per the grammar, none of '{' or 'function' or 'class' can start an expression statement.
        return token != Kind.OpenBraceToken && token != Kind.FunctionKeyword && token != Kind.ClassKeyword && token != Kind.AtToken && isStartOfExpression();
    }

    internal Node parsePossibleParenthesizedArrowFunctionExpression(bool allowReturnTypeInArrowFunction)
    {
        var tokenPos = scanner.TokenStart();
        if (notParenthesizedArrow != null && notParenthesizedArrow.Has(tokenPos))
        {
            return null;
        }
        var result = parseParenthesizedArrowFunctionExpression(false /*allowAmbiguity*/, allowReturnTypeInArrowFunction);
        if (result == null)
        {
            notParenthesizedArrow ??= new Set<int>();
            notParenthesizedArrow.Add(tokenPos);
        }
        return result;
    }

    internal Node tryParseAsyncSimpleArrowFunctionExpression(bool allowReturnTypeInArrowFunction)
    {
        // We do a check here so that we won't be doing unnecessarily call to "lookAhead"
        if (token == Kind.AsyncKeyword && lookAhead(static p => p.nextIsUnParenthesizedAsyncArrowFunction()))
        {
            var pos = nodePos();
            var jsdoc = jsdocScannerInfo();
            var asyncModifier = parseModifiersForArrowFunction();
            var expr = parseBinaryExpressionOrHigher(OperatorPrecedence.Lowest);
            return parseSimpleArrowFunctionExpression(pos, expr, allowReturnTypeInArrowFunction, jsdoc, asyncModifier);
        }
        return null;
    }

    internal bool nextIsUnParenthesizedAsyncArrowFunction()
    {
        // AsyncArrowFunctionExpression:
        //      1) async[no LineTerminator here]AsyncArrowBindingIdentifier[?Yield][no LineTerminator here]=>AsyncConciseBody[?In]
        //      2) CoverCallExpressionAndAsyncArrowHead[?Yield, ?Await][no LineTerminator here]=>AsyncConciseBody[?In]
        if (token == Kind.AsyncKeyword)
        {
            nextToken();
            // If the "async" is followed by "=>" token then it is not a beginning of an async arrow-function
            // but instead a simple arrow-function which will be parsed inside "parseAssignmentExpressionOrHigher"
            if (hasPrecedingLineBreak() || token == Kind.EqualsGreaterThanToken)
            {
                return false;
            }
            // Check for un-parenthesized AsyncArrowFunction
            if (!isIdentifier())
            {
                return false;
            }
            nextTokenWithoutCheck();
            return !hasPrecedingLineBreak() && token == Kind.EqualsGreaterThanToken;
        }
        return false;
    }

    internal Node parseSimpleArrowFunctionExpression(int pos, Node identifier, bool allowReturnTypeInArrowFunction, JsdocScannerInfo jsdoc, ModifierList asyncModifier)
    {
        Debug.Assert(token == Kind.EqualsGreaterThanToken, "parseSimpleArrowFunctionExpression should only have been called if we had a =>");
        var parameter = finishNode(factory.NewParameterDeclaration(null /*modifiers*/, null /*dotDotDotToken*/, identifier, null /*questionToken*/, null /*typeNode*/, null /*initializer*/), identifier.Pos());
        var parameters = newNodeList(parameter.Loc, [parameter]);
        var equalsGreaterThanToken = parseExpectedToken(Kind.EqualsGreaterThanToken);
        var body = parseArrowFunctionExpressionBody(asyncModifier != null /*isAsync*/, allowReturnTypeInArrowFunction);
        var result = finishNode(factory.NewArrowFunction(asyncModifier, null /*typeParameters*/, parameters, null /*returnType*/, null /*fullSignature*/, equalsGreaterThanToken, body), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseConditionalExpressionRest(Node leftOperand, int pos, bool allowReturnTypeInArrowFunction)
    {
        // Note: we are passed in an expression which was produced from parseBinaryExpressionOrHigher.
        var questionToken = parseOptionalToken(Kind.QuestionToken);
        if (questionToken == null)
        {
            return leftOperand;
        }
        // Note: we explicitly 'allowIn' in the whenTrue part of the condition expression, and
        // we do not that for the 'whenFalse' part.
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.DisallowInContext, false);
        var trueExpression = parseAssignmentExpressionOrHigherWorker(false /*allowReturnTypeInArrowFunction*/);
        contextFlags = saveContextFlags;
        var colonToken = parseExpectedToken(Kind.ColonToken);
        Node falseExpression;
        if (NodeIsPresent(colonToken))
        {
            falseExpression = parseAssignmentExpressionOrHigherWorker(allowReturnTypeInArrowFunction);
        }
        else
        {
            falseExpression = createMissingIdentifier();
        }
        return finishNode(factory.NewConditionalExpression(leftOperand, questionToken, trueExpression, colonToken, falseExpression), pos);
    }

    internal Node parseBinaryExpressionOrHigher(OperatorPrecedence precedence)
    {
        var pos = nodePos();
        var leftOperand = parseUnaryExpressionOrHigher();
        return parseBinaryExpressionRest(precedence, leftOperand, pos);
    }

    /// <summary>
    /// shouldConsumeBinaryOperator reports whether an operator binds before the operator represented by currentPrecedence.
    /// At equal precedence, only the right-associative exponentiation operator binds first.
    /// </summary>
    internal static bool shouldConsumeBinaryOperator(Kind @operator, OperatorPrecedence operatorPrecedence, OperatorPrecedence currentPrecedence)
    {
        if (operatorPrecedence > currentPrecedence)
        {
            return true;
        }
        return operatorPrecedence == currentPrecedence && @operator == Kind.AsteriskAsteriskToken;
    }

    internal Node parseBinaryExpressionRest(OperatorPrecedence precedence, Node leftOperand, int pos)
    {
        var lastOperand = leftOperand;
        while (true)
        {
            // We either have a binary operator here, or we're finished.  We call
            // reScanGreaterToken so that we merge token sequences like > and = into >=
            var @operator = reScanGreaterThanToken();
            var newPrecedence = GetBinaryOperatorPrecedence(@operator);
            // Check the precedence to see if we should "take" this operator
            if (!shouldConsumeBinaryOperator(@operator, newPrecedence, precedence))
            {
                break;
            }
            if (hasPrecedingLineBreak() && (scanner.HasUnicodeEscape() || scanner.HasExtendedUnicodeEscape()) && NodeIsPresent(leftOperand))
            {
                break;
            }
            if (@operator == Kind.InKeyword && inDisallowInContext())
            {
                break;
            }
            if (@operator == Kind.AsKeyword || @operator == Kind.SatisfiesKeyword)
            {
                // Make sure we *do* perform ASI for constructs like this:
                //    var x = foo
                //    as (Bar)
                // This should be parsed as an initialized variable, followed
                // by a function call to 'as' with the argument 'Bar'
                if (hasPrecedingLineBreak())
                {
                    break;
                }
                else
                {
                    nextToken();
                    // When we have 'a ## b as SomeType $$ c' or 'a ## b satisfies SomeType $$ c', where ## and $$
                    // are binary operators, we want to stop parsing when $$ would bind before ## after erasing the
                    // assertion. See https://github.com/microsoft/TypeScript/issues/63527.
                    var lastPrecedence = OperatorPrecedence.Highest;
                    var unaryOperator = Kind.Unknown;
                    // Unary expressions cannot be exposed on the left of '**', but update expressions can.
                    switch (lastOperand.Kind)
                    {
                        case Kind.BinaryExpression:
                            lastPrecedence = GetBinaryOperatorPrecedence(lastOperand.AsBinaryExpression().OperatorToken.Kind);
                            break;
                        case Kind.PrefixUnaryExpression:
                        {
                            var op = lastOperand.AsPrefixUnaryExpression().Operator;
                            if (op != Kind.PlusPlusToken && op != Kind.MinusMinusToken)
                            {
                                unaryOperator = op;
                            }
                            break;
                        }
                        case Kind.DeleteExpression:
                            unaryOperator = Kind.DeleteKeyword;
                            break;
                        case Kind.TypeOfExpression:
                            unaryOperator = Kind.TypeOfKeyword;
                            break;
                        case Kind.VoidExpression:
                            unaryOperator = Kind.VoidKeyword;
                            break;
                        case Kind.AwaitExpression:
                            unaryOperator = Kind.AwaitKeyword;
                            break;
                        case Kind.TypeAssertionExpression:
                            unaryOperator = Kind.LessThanToken;
                            break;
                    }
                    if (@operator == Kind.SatisfiesKeyword)
                    {
                        leftOperand = makeSatisfiesExpression(leftOperand, parseType());
                    }
                    else
                    {
                        leftOperand = makeAsExpression(leftOperand, parseType());
                    }
                    // Stop if the next operator would bind before the last operator when the assertion is erased.
                    var nextOperator = reScanGreaterThanToken();
                    var nextPrecedence = GetBinaryOperatorPrecedence(nextOperator);
                    if (nextOperator == Kind.AsteriskAsteriskToken && unaryOperator != Kind.Unknown)
                    {
                        reportInvalidExponentiationLeftOperand(lastOperand, unaryOperator);
                    }
                    if (shouldConsumeBinaryOperator(nextOperator, nextPrecedence, lastPrecedence))
                    {
                        break;
                    }
                }
            }
            else
            {
                var operatorToken = parseTokenNode();
                leftOperand = makeBinaryExpression(leftOperand, operatorToken, parseBinaryExpressionOrHigher(newPrecedence), pos);
                lastOperand = leftOperand;
            }
        }
        return leftOperand;
    }

    internal Node makeSatisfiesExpression(Node expression, Node typeNode) =>
        checkJSSyntax(finishNode(factory.NewSatisfiesExpression(expression, typeNode), expression.Pos()));

    internal Node makeAsExpression(Node left, Node right) =>
        checkJSSyntax(finishNode(factory.NewAsExpression(left, right), left.Pos()));

    internal Node makeBinaryExpression(Node left, Node operatorToken, Node right, int pos) =>
        checkCommonJSModuleIndicator(finishNode(factory.NewBinaryExpression(null /*modifiers*/, left, null /*typeNode*/, operatorToken, right), pos));

    internal Node parseUnaryExpressionOrHigher()
    {
        // ES7 UpdateExpression:
        //      1) LeftHandSideExpression[?Yield]
        //      2) LeftHandSideExpression[?Yield][no LineTerminator here]++
        //      3) LeftHandSideExpression[?Yield][no LineTerminator here]--
        //      4) ++UnaryExpression[?Yield]
        //      5) --UnaryExpression[?Yield]
        if (isUpdateExpression())
        {
            var pos = nodePos();
            var updateExpression = parseUpdateExpression();
            if (token == Kind.AsteriskAsteriskToken)
            {
                return parseBinaryExpressionRest(GetBinaryOperatorPrecedence(token), updateExpression, pos);
            }
            return updateExpression;
        }
        // ES7 UnaryExpression:
        //      1) UpdateExpression[?yield]
        //      2) delete UpdateExpression[?yield]
        //      3) void UpdateExpression[?yield]
        //      4) typeof UpdateExpression[?yield]
        //      5) + UpdateExpression[?yield]
        //      6) - UpdateExpression[?yield]
        //      7) ~ UpdateExpression[?yield]
        //      8) ! UpdateExpression[?yield]
        var unaryOperator = token;
        var simpleUnaryExpression = parseSimpleUnaryExpression();
        if (token == Kind.AsteriskAsteriskToken)
        {
            reportInvalidExponentiationLeftOperand(simpleUnaryExpression, unaryOperator);
        }
        return simpleUnaryExpression;
    }

    internal void reportInvalidExponentiationLeftOperand(Node expression, Kind unaryOperator)
    {
        var pos = ScannerUtil.SkipTrivia(sourceText, expression.Pos());
        var end = expression.End();
        if (expression.Kind == Kind.TypeAssertionExpression)
        {
            parseErrorAt(pos, end, Diagnostics.A_type_assertion_expression_is_not_allowed_in_the_left_hand_side_of_an_exponentiation_expression_Consider_enclosing_the_expression_in_parentheses);
        }
        else
        {
            Debug.Assert(isKeywordOrPunctuation(unaryOperator));
            parseErrorAt(pos, end, Diagnostics.An_unary_expression_with_the_0_operator_is_not_allowed_in_the_left_hand_side_of_an_exponentiation_expression_Consider_enclosing_the_expression_in_parentheses, ScannerUtil.TokenToString(unaryOperator));
        }
    }

    internal bool isUpdateExpression()
    {
        switch (token)
        {
            case Kind.PlusToken:
            case Kind.MinusToken:
            case Kind.TildeToken:
            case Kind.ExclamationToken:
            case Kind.DeleteKeyword:
            case Kind.TypeOfKeyword:
            case Kind.VoidKeyword:
            case Kind.AwaitKeyword:
                return false;
            case Kind.LessThanToken:
                return languageVariant == LanguageVariant.JSX;
        }
        return true;
    }

    internal Node parseUpdateExpression()
    {
        var pos = nodePos();
        if (token == Kind.PlusPlusToken || token == Kind.MinusMinusToken)
        {
            var @operator = token;
            nextToken();
            return finishNode(factory.NewPrefixUnaryExpression(@operator, parseLeftHandSideExpressionOrHigher()), pos);
        }
        else if (languageVariant == LanguageVariant.JSX && token == Kind.LessThanToken && lookAhead(static p => p.nextTokenIsIdentifierOrKeywordOrGreaterThan()))
        {
            // JSXElement is part of primaryExpression
            return parseJsxElementOrSelfClosingElementOrFragment(true /*inExpressionContext*/, -1 /*topInvalidNodePosition*/, null /*openingTag*/, false /*mustBeUnary*/);
        }
        var expression = parseLeftHandSideExpressionOrHigher();
        if ((token == Kind.PlusPlusToken || token == Kind.MinusMinusToken) && !hasPrecedingLineBreak())
        {
            var @operator = token;
            nextToken();
            return finishNode(factory.NewPostfixUnaryExpression(expression, @operator), pos);
        }
        return expression;
    }
}

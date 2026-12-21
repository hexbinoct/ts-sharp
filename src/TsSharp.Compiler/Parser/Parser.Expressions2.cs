// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (lines 5337-6100: left-hand-side, member, call and primary expressions; identifiers)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Parsing.ParserUtil;

namespace TsSharp.Parsing;

public sealed partial class Parser
{
    internal Node parseLeftHandSideExpressionOrHigher()
    {
        // Original Ecma:
        // LeftHandSideExpression: See 11.2
        //      NewExpression
        //      CallExpression
        //
        // Our simplification:
        //
        // LeftHandSideExpression: See 11.2
        //      MemberExpression
        //      CallExpression
        //
        // See comment in parseMemberExpressionOrHigher on how we replaced NewExpression with
        // MemberExpression to make our lives easier.
        //
        // Because of the recursion in these calls, we need to bottom out first. There are three
        // bottom out states we can run into: 1) We see 'super' which must start either of
        // the last two CallExpression productions. 2) We see 'import' which must start import call.
        // 3)we have a MemberExpression which either completes the LeftHandSideExpression,
        // or starts the beginning of the first four CallExpression productions.
        var pos = nodePos();
        Node expression;
        if (token == Kind.ImportKeyword)
        {
            if (lookAhead(static p => p.nextTokenIsOpenParenOrLessThan()))
            {
                // We don't want to eagerly consume all import keyword as import call expression so we look ahead to find "("
                // For example:
                //      var foo3 = require("subfolder
                //      import * as foo1 from "module-from-node
                // We want this import to be a statement rather than import call expression
                sourceFlags |= NodeFlags.PossiblyContainsDynamicImport;
                expression = parseKeywordExpression();
            }
            else if (lookAhead(static p => p.nextTokenIsDot()))
            {
                // This is an 'import.*' metaproperty (i.e. 'import.meta')
                nextToken(); // advance past the 'import'
                nextToken(); // advance past the dot
                expression = finishNode(factory.NewMetaProperty(Kind.ImportKeyword, parseImportMetaPropertyName()), pos);
                if (IsImportPhaseMetaProperty(expression))
                {
                    if (token == Kind.OpenParenToken || token == Kind.LessThanToken)
                    {
                        sourceFlags |= NodeFlags.PossiblyContainsDynamicImport;
                    }
                }
                else
                {
                    sourceFlags |= NodeFlags.PossiblyContainsImportMeta;
                }
            }
            else
            {
                expression = parseMemberExpressionOrHigher();
            }
        }
        else if (token == Kind.SuperKeyword)
        {
            expression = parseSuperExpression();
        }
        else
        {
            expression = parseMemberExpressionOrHigher();
        }
        // Now, we *may* be complete.  However, we might have consumed the start of a
        // CallExpression or OptionalExpression.  As such, we need to consume the rest
        // of it here to be complete.
        return parseCallExpressionRest(pos, expression);
    }

    internal bool nextTokenIsDot() => nextToken() == Kind.DotToken;

    internal Node parseImportMetaPropertyName()
    {
        switch (token)
        {
            case Kind.DeferKeyword:
            case Kind.SourceKeyword:
                if (currentImportPhaseModifier() == Kind.Unknown)
                {
                    parseErrorAtCurrentToken(Diagnostics.Keywords_cannot_contain_escape_characters);
                }
                break;
        }
        return parseIdentifierName();
    }

    internal Node parseSuperExpression()
    {
        var pos = nodePos();
        var expression = parseKeywordExpression();
        if (token == Kind.LessThanToken)
        {
            var startPos = nodePos();
            var typeArguments = tryParseTypeArgumentsInExpression();
            if (typeArguments != null)
            {
                if (isTemplateStartOfTaggedTemplate())
                {
                    // A template following `super<...>` parses as a tagged template whose tag is a recovered
                    // `super.` property access. End the property access at `super` with a missing identifier
                    // at `startPos`, and place the type arguments on the tagged template so they stay inside
                    // the AST with non-overlapping ranges. Only the missing member access is reported, as for
                    // `super` followed by a template without type arguments.
                    parseErrorAtCurrentToken(Diagnostics.X_super_must_be_followed_by_an_argument_list_or_member_access);
                    var name = createMissingIdentifierAt(startPos);
                    var access = finishNodeWithEnd(factory.NewPropertyAccessExpression(expression, null /*questionDotToken*/, name, NodeFlags.None), pos, startPos);
                    return parseTaggedTemplateRest(pos, access, null /*questionDotToken*/, typeArguments);
                }
                parseErrorAt(startPos, nodePos(), Diagnostics.X_super_may_not_use_type_arguments);
                expression = finishNode(factory.NewExpressionWithTypeArguments(expression, typeArguments), pos);
            }
        }
        if (token == Kind.OpenParenToken || token == Kind.DotToken || token == Kind.OpenBracketToken)
        {
            return expression;
        }
        // If we have seen "super" it must be followed by '(' or '.'.
        // If it wasn't then just try to parse out a '.' and report an error.
        parseErrorAtCurrentToken(Diagnostics.X_super_must_be_followed_by_an_argument_list_or_member_access);
        // private names will never work with `super` (`super.#foo`), but that's a semantic error, not syntactic
        return finishNode(factory.NewPropertyAccessExpression(expression, null /*questionDotToken*/, parseRightSideOfDot(true /*allowIdentifierNames*/, true /*allowPrivateIdentifiers*/, true /*allowUnicodeEscapeSequenceInIdentifierName*/), NodeFlags.None), pos);
    }

    internal bool isTemplateStartOfTaggedTemplate() => token == Kind.NoSubstitutionTemplateLiteral || token == Kind.TemplateHead;

    internal NodeList tryParseTypeArgumentsInExpression()
    {
        // TypeArguments must not be parsed in JavaScript files to avoid ambiguity with binary operators.
        // Check the cheap preconditions before saving the parser state: unless the current token is `<`
        // (or `<<`, which reScanLessThanToken would split), there is nothing to speculatively parse and
        // the mark/rewind would be a no-op.
        if ((contextFlags & NodeFlags.JavaScriptFile) != 0 || (token != Kind.LessThanToken && token != Kind.LessThanLessThanToken))
        {
            return null;
        }
        var state = mark();
        if (reScanLessThanToken() == Kind.LessThanToken)
        {
            nextToken();
            var typeArguments = parseDelimitedList(ParsingContext.TypeArguments, s_parseType);
            // If it doesn't have the closing `>` then it's definitely not an type argument list.
            if (reScanGreaterThanToken() == Kind.GreaterThanToken)
            {
                nextToken();
                // We successfully parsed a type argument list. The next token determines whether we want to
                // treat it as such. If the type argument list is followed by `(` or a template literal, as in
                // `f<number>(42)`, we favor the type argument interpretation even though JavaScript would view
                // it as a relational expression.
                if (canFollowTypeArgumentsInExpression())
                {
                    return typeArguments;
                }
            }
        }
        rewind(state);
        return null;
    }

    internal bool canFollowTypeArgumentsInExpression()
    {
        switch (token)
        {
            // These tokens can follow a type argument list in a call expression:
            // foo<x>(
            // foo<T> `...`
            // foo<T> `...${100}...`
            case Kind.OpenParenToken:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateHead:
                return true;
            // A type argument list followed by `<` never makes sense, and a type argument list followed
            // by `>` is ambiguous with a (re-scanned) `>>` operator, so we disqualify both. Also, in
            // this context, `+` and `-` are unary operators, not binary operators.
            case Kind.LessThanToken:
            case Kind.GreaterThanToken:
            case Kind.PlusToken:
            case Kind.MinusToken:
                return false;
        }
        // We favor the type argument list interpretation when it is immediately followed by
        // a line break, a binary operator, or something that can't start an expression.
        return hasPrecedingLineBreak() || isBinaryOperator() || !isStartOfExpression();
    }

    internal Node parseMemberExpressionOrHigher()
    {
        // Note: to make our lives simpler, we decompose the NewExpression productions and
        // place ObjectCreationExpression and FunctionExpression into PrimaryExpression.
        // (See the Go source for the full explanation.)
        //
        // Because CallExpression and MemberExpression are left recursive, we need to bottom out
        // of the recursion immediately.  So we parse out a primary expression to start with.
        var pos = nodePos();
        var expression = parsePrimaryExpression();
        return parseMemberExpressionRest(pos, expression, true /*allowOptionalChain*/);
    }

    internal Node parseMemberExpressionRest(int pos, Node expression, bool allowOptionalChain)
    {
        while (true)
        {
            Node questionDotToken = null;
            var isPropertyAccess = false;
            if (allowOptionalChain && isStartOfOptionalPropertyOrElementAccessChain())
            {
                questionDotToken = parseExpectedToken(Kind.QuestionDotToken);
                isPropertyAccess = tokenIsIdentifierOrKeyword(token);
            }
            else
            {
                isPropertyAccess = parseOptional(Kind.DotToken);
            }
            if (isPropertyAccess)
            {
                expression = parsePropertyAccessExpressionRest(pos, expression, questionDotToken);
                continue;
            }
            // when in the [Decorator] context, we do not parse ElementAccess as it could be part of a ComputedPropertyName
            if ((questionDotToken != null || !inDecoratorContext()) && parseOptional(Kind.OpenBracketToken))
            {
                expression = parseElementAccessExpressionRest(pos, expression, questionDotToken);
                continue;
            }
            if (isTemplateStartOfTaggedTemplate())
            {
                // Absorb type arguments into TemplateExpression when preceding expression is ExpressionWithTypeArguments
                if (questionDotToken == null && IsExpressionWithTypeArguments(expression))
                {
                    var original = expression.AsExpressionWithTypeArguments();
                    expression = parseTaggedTemplateRest(pos, original.Expression, questionDotToken, original.TypeArguments);
                    unparseExpressionWithTypeArguments(original.Expression, original.TypeArguments, expression);
                }
                else
                {
                    expression = parseTaggedTemplateRest(pos, expression, questionDotToken, null /*typeArguments*/);
                }
                continue;
            }
            if (questionDotToken == null)
            {
                if (token == Kind.ExclamationToken && !hasPrecedingLineBreak())
                {
                    nextToken();
                    expression = checkJSSyntax(finishNode(factory.NewNonNullExpression(expression, NodeFlags.None), pos));
                    continue;
                }
                var typeArguments = tryParseTypeArgumentsInExpression();
                if (typeArguments != null)
                {
                    expression = finishNode(factory.NewExpressionWithTypeArguments(expression, typeArguments), pos);
                    continue;
                }
            }
            return expression;
        }
    }

    internal bool isStartOfOptionalPropertyOrElementAccessChain() =>
        token == Kind.QuestionDotToken && lookAhead(static p => p.nextTokenIsIdentifierOrKeywordOrOpenBracketOrTemplate());

    internal bool nextTokenIsIdentifierOrKeywordOrOpenBracketOrTemplate()
    {
        nextToken();
        return tokenIsIdentifierOrKeyword(token) || token == Kind.OpenBracketToken || isTemplateStartOfTaggedTemplate();
    }

    internal Node parsePropertyAccessExpressionRest(int pos, Node expression, Node questionDotToken)
    {
        var name = parseRightSideOfDot(true /*allowIdentifierNames*/, true /*allowPrivateIdentifiers*/, true /*allowUnicodeEscapeSequenceInIdentifierName*/);
        var isOptionalChain = questionDotToken != null || tryReparseOptionalChain(expression);
        var propertyAccess = factory.NewPropertyAccessExpression(expression, questionDotToken, name, isOptionalChain ? NodeFlags.OptionalChain : NodeFlags.None);
        if (isOptionalChain && IsPrivateIdentifier(name))
        {
            parseErrorAtRange(skipRangeTrivia(name.Loc), Diagnostics.An_optional_chain_cannot_contain_private_identifiers);
        }
        if (IsExpressionWithTypeArguments(expression))
        {
            var typeArguments = expression.TypeArgumentList();
            if (typeArguments != null)
            {
                var loc = CoreUtil.NewTextRange(typeArguments.Pos() - 1, ScannerUtil.SkipTrivia(sourceText, typeArguments.End()) + 1);
                parseErrorAtRange(loc, Diagnostics.An_instantiation_expression_cannot_be_followed_by_a_property_access);
            }
        }
        return finishNode(propertyAccess, pos);
    }

    internal bool tryReparseOptionalChain(Node node)
    {
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            return true;
        }
        // check for an optional chain in a non-null expression
        if (IsNonNullExpression(node))
        {
            var expr = node.Expression();
            while (IsNonNullExpression(expr) && (expr.Flags & NodeFlags.OptionalChain) == 0)
            {
                expr = expr.Expression();
            }
            if ((expr.Flags & NodeFlags.OptionalChain) != 0)
            {
                // this is part of an optional chain. Walk down from `node` to `expression` and set the flag.
                while (IsNonNullExpression(node))
                {
                    node.Flags |= NodeFlags.OptionalChain;
                    node = node.Expression();
                }
                return true;
            }
        }
        return false;
    }

    internal Node parseElementAccessExpressionRest(int pos, Node expression, Node questionDotToken)
    {
        var argumentExpression = createMissingIdentifier();
        if (token == Kind.CloseBracketToken)
        {
            parseErrorAt(nodePos(), nodePos(), Diagnostics.An_element_access_expression_should_take_an_argument);
        }
        else
        {
            argumentExpression = parseExpressionAllowIn();
        }
        parseExpected(Kind.CloseBracketToken);
        var isOptionalChain = questionDotToken != null || tryReparseOptionalChain(expression);
        return finishNode(factory.NewElementAccessExpression(expression, questionDotToken, argumentExpression, isOptionalChain ? NodeFlags.OptionalChain : NodeFlags.None), pos);
    }

    internal Node parseCallExpressionRest(int pos, Node expression)
    {
        while (true)
        {
            expression = parseMemberExpressionRest(pos, expression /*allowOptionalChain*/, true);
            NodeList typeArguments = null;
            var questionDotToken = parseOptionalToken(Kind.QuestionDotToken);
            if (questionDotToken != null)
            {
                typeArguments = tryParseTypeArgumentsInExpression();
                if (isTemplateStartOfTaggedTemplate())
                {
                    expression = parseTaggedTemplateRest(pos, expression, questionDotToken, typeArguments);
                    continue;
                }
            }
            if (typeArguments != null || token == Kind.OpenParenToken)
            {
                // Absorb type arguments into CallExpression when preceding expression is ExpressionWithTypeArguments
                if (questionDotToken == null && expression.Kind == Kind.ExpressionWithTypeArguments)
                {
                    typeArguments = expression.TypeArgumentList();
                    expression = expression.AsExpressionWithTypeArguments().Expression;
                }
                var inner = expression;
                var argumentList = parseArgumentList();
                var isOptionalChain = questionDotToken != null || tryReparseOptionalChain(expression);
                expression = checkCommonJSModuleIndicator(checkJSSyntax(finishNode(factory.NewCallExpression(expression, questionDotToken, typeArguments, argumentList, isOptionalChain ? NodeFlags.OptionalChain : NodeFlags.None), pos)));
                unparseExpressionWithTypeArguments(inner, typeArguments, expression);
                continue;
            }
            if (questionDotToken != null)
            {
                // We parsed `?.` but then failed to parse anything, so report a missing identifier here.
                parseErrorAtCurrentToken(Diagnostics.Identifier_expected);
                var name = createMissingIdentifier();
                expression = finishNode(factory.NewPropertyAccessExpression(expression, questionDotToken, name, NodeFlags.OptionalChain), pos);
            }
            break;
        }
        return expression;
    }

    internal NodeList parseArgumentList()
    {
        parseExpected(Kind.OpenParenToken);
        var result = parseDelimitedList(ParsingContext.ArgumentExpressions, static p => p.parseArgumentExpression());
        parseExpected(Kind.CloseParenToken);
        return result;
    }

    internal static readonly Func<Parser, Node> s_parseArgumentOrArrayLiteralElement = static p => p.parseArgumentOrArrayLiteralElement();

    internal Node parseArgumentExpression() =>
        doInContext(NodeFlags.DisallowInContext | NodeFlags.DecoratorContext, false, s_parseArgumentOrArrayLiteralElement);

    internal Node parseArgumentOrArrayLiteralElement()
    {
        switch (token)
        {
            case Kind.DotDotDotToken:
                return parseSpreadElement();
            case Kind.CommaToken:
                return finishNode(factory.NewOmittedExpression(), nodePos());
        }
        return parseAssignmentExpressionOrHigher();
    }

    internal Node parseSpreadElement()
    {
        var pos = nodePos();
        parseExpected(Kind.DotDotDotToken);
        var expression = parseAssignmentExpressionOrHigher();
        return finishNode(factory.NewSpreadElement(expression), pos);
    }

    internal Node parseTaggedTemplateRest(int pos, Node tag, Node questionDotToken, NodeList typeArguments)
    {
        Node template;
        if (token == Kind.NoSubstitutionTemplateLiteral)
        {
            reScanTemplateToken(true /*isTaggedTemplate*/);
            template = parseLiteralExpression();
        }
        else
        {
            template = parseTemplateExpression(true /*isTaggedTemplate*/);
        }
        var isOptionalChain = questionDotToken != null || (tag.Flags & NodeFlags.OptionalChain) != 0;
        return checkJSSyntax(finishNode(factory.NewTaggedTemplateExpression(tag, questionDotToken, typeArguments, template, isOptionalChain ? NodeFlags.OptionalChain : NodeFlags.None), pos));
    }

    internal Node parseTemplateExpression(bool isTaggedTemplate)
    {
        var pos = nodePos();
        var head = parseTemplateHead(isTaggedTemplate);
        return finishNode(factory.NewTemplateExpression(head, parseTemplateSpans(isTaggedTemplate)), pos);
    }

    internal NodeList parseTemplateSpans(bool isTaggedTemplate)
    {
        var pos = nodePos();
        var list = rentNodeList();
        while (true)
        {
            var span = parseTemplateSpan(isTaggedTemplate);
            list.Add(span);
            if (span.AsTemplateSpan().Literal.Kind != Kind.TemplateMiddle)
            {
                break;
            }
        }
        return newNodeList(CoreUtil.NewTextRange(pos, nodePos()), toArrayAndReturn(list));
    }

    internal Node parseTemplateSpan(bool isTaggedTemplate)
    {
        var pos = nodePos();
        var expression = parseExpressionAllowIn();
        var literal = parseLiteralOfTemplateSpan(isTaggedTemplate);
        return finishNode(factory.NewTemplateSpan(expression, literal), pos);
    }

    internal Node parsePrimaryExpression()
    {
        switch (token)
        {
            case Kind.NoSubstitutionTemplateLiteral:
                if ((scanner.TokenFlags() & TokenFlags.IsInvalid) != 0)
                {
                    reScanTemplateToken(false /*isTaggedTemplate*/);
                }
                goto case Kind.NumericLiteral;
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.StringLiteral:
                return parseLiteralExpression();
            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
            case Kind.NullKeyword:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
                return parseKeywordExpression();
            case Kind.OpenParenToken:
                return parseParenthesizedExpression();
            case Kind.OpenBracketToken:
                return parseArrayLiteralExpression();
            case Kind.OpenBraceToken:
                return parseObjectLiteralExpression();
            case Kind.AsyncKeyword:
                // Async arrow functions are parsed earlier in parseAssignmentExpressionOrHigher.
                // If we encounter `async [no LineTerminator here] function` then this is an async
                // function; otherwise, its an identifier.
                if (!lookAhead(static p => p.nextTokenIsFunctionKeywordOnSameLine()))
                {
                    break;
                }
                return parseFunctionExpression();
            case Kind.AtToken:
                return parseDecoratedExpression();
            case Kind.ClassKeyword:
                return parseClassExpression();
            case Kind.FunctionKeyword:
                return parseFunctionExpression();
            case Kind.NewKeyword:
                return parseNewExpressionOrNewDotTarget();
            case Kind.SlashToken:
            case Kind.SlashEqualsToken:
                if (reScanSlashToken() == Kind.RegularExpressionLiteral)
                {
                    return parseLiteralExpression();
                }
                break;
            case Kind.TemplateHead:
                return parseTemplateExpression(false /*isTaggedTemplate*/);
            case Kind.PrivateIdentifier:
                return parsePrivateIdentifier();
        }
        return parseIdentifierWithDiagnostic(Diagnostics.Expression_expected, null);
    }

    internal Node parseParenthesizedExpression()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.OpenParenToken);
        var expression = parseExpressionAllowIn();
        parseExpected(Kind.CloseParenToken);
        var result = finishNode(factory.NewParenthesizedExpression(expression), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseArrayLiteralExpression()
    {
        var pos = nodePos();
        var openBracketPosition = scanner.TokenStart();
        var openBracketParsed = parseExpected(Kind.OpenBracketToken);
        var multiLine = hasPrecedingLineBreak();
        var elements = parseDelimitedList(ParsingContext.ArrayLiteralMembers, s_parseArgumentOrArrayLiteralElement);
        parseExpectedMatchingBrackets(Kind.OpenBracketToken, Kind.CloseBracketToken, openBracketParsed, openBracketPosition);
        return finishNode(factory.NewArrayLiteralExpression(elements, multiLine), pos);
    }

    internal Node parseObjectLiteralExpression()
    {
        var pos = nodePos();
        var openBracePosition = scanner.TokenStart();
        var openBraceParsed = parseExpected(Kind.OpenBraceToken);
        var multiLine = hasPrecedingLineBreak();
        var properties = parseDelimitedList(ParsingContext.ObjectLiteralMembers, static p => p.parseObjectLiteralElement());
        parseExpectedMatchingBrackets(Kind.OpenBraceToken, Kind.CloseBraceToken, openBraceParsed, openBracePosition);
        return finishNode(factory.NewObjectLiteralExpression(properties, multiLine), pos);
    }

    internal Node parseObjectLiteralElement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        if (parseOptional(Kind.DotDotDotToken))
        {
            var expression = parseAssignmentExpressionOrHigher();
            var spread = finishNode(factory.NewSpreadAssignment(expression), pos);
            withJSDoc(spread, jsdoc);
            return spread;
        }
        var modifiers = parseModifiersEx(true /*allowDecorators*/, false /*permitConstAsModifier*/, false /*stopOnStartOfClassStaticBlock*/);
        if (parseContextualModifier(Kind.GetKeyword))
        {
            return parseAccessorDeclaration(pos, jsdoc, modifiers, Kind.GetAccessor, ParseFlags.None);
        }
        if (parseContextualModifier(Kind.SetKeyword))
        {
            return parseAccessorDeclaration(pos, jsdoc, modifiers, Kind.SetAccessor, ParseFlags.None);
        }
        var asteriskToken = parseOptionalToken(Kind.AsteriskToken);
        var tokenIsIdentifier = isIdentifier();
        var name = parsePropertyName();
        // Disallowing of optional property assignments and definite assignment assertion happens in the grammar checker.
        var postfixToken = parseOptionalToken(Kind.QuestionToken);
        // Decorators, Modifiers, questionToken, and exclamationToken are not supported by property assignments and are reported in the grammar checker
        if (postfixToken == null)
        {
            postfixToken = parseOptionalToken(Kind.ExclamationToken);
        }
        if (asteriskToken != null || token == Kind.OpenParenToken || token == Kind.LessThanToken)
        {
            return parseMethodDeclaration(pos, jsdoc, modifiers, asteriskToken, name, postfixToken, null /*diagnosticMessage*/);
        }
        // check if it is short-hand property assignment or normal property assignment
        // NOTE: if token is EqualsToken it is interpreted as CoverInitializedName production
        // CoverInitializedName[Yield] :
        //     IdentifierReference[?Yield] Initializer[In, ?Yield]
        // this is necessary because ObjectLiteral productions are also used to cover grammar for ObjectAssignmentPattern
        Node node;
        var isShorthandPropertyAssignment = tokenIsIdentifier && token != Kind.ColonToken;
        if (isShorthandPropertyAssignment)
        {
            var equalsToken = parseOptionalToken(Kind.EqualsToken);
            Node initializer = null;
            if (equalsToken != null)
            {
                initializer = doInContext(NodeFlags.DisallowInContext, false, s_parseAssignmentExpressionOrHigher);
            }
            node = factory.NewShorthandPropertyAssignment(modifiers, name, postfixToken, null /*typeNode*/, equalsToken, initializer);
        }
        else
        {
            parseExpected(Kind.ColonToken);
            var initializer = doInContext(NodeFlags.DisallowInContext, false, s_parseAssignmentExpressionOrHigher);
            node = factory.NewPropertyAssignment(modifiers, name, postfixToken, null /*typeNode*/, initializer);
        }
        finishNode(node, pos);
        withJSDoc(node, jsdoc);
        return node;
    }

    internal static readonly Func<Parser, Node> s_parseOptionalBindingIdentifier = static p => p.parseOptionalBindingIdentifier();

    internal Node parseFunctionExpression()
    {
        // GeneratorExpression:
        //      function* BindingIdentifier [Yield][opt](FormalParameters[Yield]){ GeneratorBody }
        //
        // FunctionExpression:
        //      function BindingIdentifier[opt](FormalParameters){ FunctionBody }
        var saveContexFlags = contextFlags;
        setContextFlags(NodeFlags.DecoratorContext, false);
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var modifiers = parseModifiers();
        parseExpected(Kind.FunctionKeyword);
        var asteriskToken = parseOptionalToken(Kind.AsteriskToken);
        var isGenerator = asteriskToken != null;
        var isAsync = modifierListHasAsync(modifiers);
        var signatureFlags = (isGenerator ? ParseFlags.Yield : ParseFlags.None) | (isAsync ? ParseFlags.Await : ParseFlags.None);
        Node name;
        if (isGenerator && isAsync)
        {
            name = doInContext(NodeFlags.YieldContext | NodeFlags.AwaitContext, true, s_parseOptionalBindingIdentifier);
        }
        else if (isGenerator)
        {
            name = doInContext(NodeFlags.YieldContext, true, s_parseOptionalBindingIdentifier);
        }
        else if (isAsync)
        {
            name = doInContext(NodeFlags.AwaitContext, true, s_parseOptionalBindingIdentifier);
        }
        else
        {
            name = parseOptionalBindingIdentifier();
        }
        var typeParameters = parseTypeParameters();
        var parameters = parseParameters(signatureFlags);
        var returnType = parseReturnType(Kind.ColonToken, false /*isType*/);
        var body = parseFunctionBlock(signatureFlags, null /*diagnosticMessage*/);
        contextFlags = saveContexFlags;
        var result = factory.NewFunctionExpression(modifiers, asteriskToken, name, typeParameters, parameters, returnType, null /*fullSignature*/, body);
        finishNode(result, pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal Node parseOptionalBindingIdentifier()
    {
        if (isBindingIdentifier())
        {
            return parseBindingIdentifier();
        }
        return null;
    }

    internal Node parseDecoratedExpression()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var modifiers = parseModifiersEx(true /*allowDecorators*/, false /*permitConstAsModifier*/, false /*stopOnStartOfClassStaticBlock*/);
        if (token == Kind.ClassKeyword)
        {
            return parseClassDeclarationOrExpression(pos, jsdoc, modifiers, Kind.ClassExpression);
        }
        parseErrorAt(nodePos(), nodePos(), Diagnostics.Expression_expected);
        return createMissingIdentifier();
    }

    internal void unparseExpressionWithTypeArguments(Node expression, NodeList typeArguments, Node result)
    {
        // force overwrite the `.Parent` of the expression and type arguments to erase the fact that they may have originally been parsed as an ExpressionWithTypeArguments and be parented to such
        if (expression != null)
        {
            expression.Parent = result;
        }
        if (typeArguments != null)
        {
            foreach (var a in typeArguments.Nodes)
            {
                a.Parent = result;
            }
        }
    }

    internal Node parseNewExpressionOrNewDotTarget()
    {
        var pos = nodePos();
        parseExpected(Kind.NewKeyword);
        if (parseOptional(Kind.DotToken))
        {
            var name = parseIdentifierName();
            return finishNode(factory.NewMetaProperty(Kind.NewKeyword, name), pos);
        }
        var expressionPos = nodePos();
        var expression = parseMemberExpressionRest(expressionPos, parsePrimaryExpression(), false /*allowOptionalChain*/);
        NodeList typeArguments = null;
        // Absorb type arguments into NewExpression when preceding expression is ExpressionWithTypeArguments
        if (expression.Kind == Kind.ExpressionWithTypeArguments)
        {
            typeArguments = expression.TypeArgumentList();
            expression = expression.AsExpressionWithTypeArguments().Expression;
        }
        if (token == Kind.QuestionDotToken)
        {
            parseErrorAtCurrentToken(Diagnostics.Invalid_optional_chain_from_new_expression_Did_you_mean_to_call_0, ScannerUtil.GetTextOfNodeFromSourceText(sourceText, expression, false /*includeTrivia*/));
        }
        NodeList argumentList = null;
        if (token == Kind.OpenParenToken)
        {
            argumentList = parseArgumentList();
        }
        var result = checkJSSyntax(finishNode(factory.NewNewExpression(expression, typeArguments, argumentList), pos));
        unparseExpressionWithTypeArguments(expression, typeArguments, result);
        return result;
    }

    internal Node parseKeywordExpression()
    {
        var pos = nodePos();
        var result = factory.NewKeywordExpression(token);
        nextToken();
        return finishNode(result, pos);
    }

    internal Node parseLiteralExpression()
    {
        var pos = nodePos();
        var text = scanner.TokenValue();
        var tokenFlags = scanner.TokenFlags();
        Node result;
        switch (token)
        {
            case Kind.StringLiteral:
                result = factory.NewStringLiteral(text, tokenFlags);
                break;
            case Kind.NumericLiteral:
                result = factory.NewNumericLiteral(text, tokenFlags);
                break;
            case Kind.BigIntLiteral:
                result = factory.NewBigIntLiteral(text, tokenFlags);
                break;
            case Kind.RegularExpressionLiteral:
                result = factory.NewRegularExpressionLiteral(text, tokenFlags);
                break;
            case Kind.NoSubstitutionTemplateLiteral:
                result = factory.NewNoSubstitutionTemplateLiteral(text, tokenFlags);
                break;
            default:
                throw new InvalidOperationException("Unhandled case in parseLiteralExpression");
        }
        nextToken();
        return finishNode(result, pos);
    }

    internal Node parseIdentifierNameErrorOnUnicodeEscapeSequence()
    {
        if (scanner.HasUnicodeEscape() || scanner.HasExtendedUnicodeEscape())
        {
            parseErrorAtCurrentToken(Diagnostics.Unicode_escape_sequence_cannot_appear_here);
        }
        return createIdentifier(tokenIsIdentifierOrKeyword(token));
    }

    internal Node parseBindingIdentifier() => parseBindingIdentifierWithDiagnostic(null);

    internal Node parseBindingIdentifierWithDiagnostic(Message privateIdentifierDiagnosticMessage)
    {
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        var id = createIdentifierWithDiagnostic(isBindingIdentifier(), null /*diagnosticMessage*/, privateIdentifierDiagnosticMessage);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return id;
    }

    internal Node parseIdentifierName() => parseIdentifierNameWithDiagnostic(null);

    internal Node parseIdentifierNameWithDiagnostic(Message diagnosticMessage) =>
        createIdentifierWithDiagnostic(tokenIsIdentifierOrKeyword(token), diagnosticMessage, null);

    internal Node parseIdentifier() => parseIdentifierWithDiagnostic(null, null);

    internal Node parseIdentifierWithDiagnostic(Message diagnosticMessage, Message privateIdentifierDiagnosticMessage) =>
        createIdentifierWithDiagnostic(isIdentifier(), diagnosticMessage, privateIdentifierDiagnosticMessage);

    internal Node createIdentifier(bool isIdentifier) => createIdentifierWithDiagnostic(isIdentifier, null, null);

    internal Node createIdentifierWithDiagnostic(bool isIdentifier, Message diagnosticMessage, Message privateIdentifierDiagnosticMessage)
    {
        if (isIdentifier)
        {
            int pos;
            if (scanner.HasPrecedingJSDocLeadingAsterisks())
            {
                pos = scanner.TokenStart();
            }
            else
            {
                pos = nodePos();
            }
            var text = scanner.TokenValue();
            nextTokenWithoutCheck();
            return finishNode(newIdentifier(text), pos);
        }
        if (token == Kind.PrivateIdentifier)
        {
            if (privateIdentifierDiagnosticMessage != null)
            {
                parseErrorAtCurrentToken(privateIdentifierDiagnosticMessage);
            }
            else
            {
                parseErrorAtCurrentToken(Diagnostics.Private_identifiers_are_not_allowed_outside_class_bodies);
            }
            return createIdentifier(true /*isIdentifier*/);
        }
        // Only for end of file because the error gets reported incorrectly on embedded script tags.
        var reportAtCurrentPosition = token == Kind.EndOfFile;
        if (diagnosticMessage != null)
        {
            if (reportAtCurrentPosition)
            {
                var pos = scanner.TokenFullStart();
                parseErrorAt(pos, pos, diagnosticMessage);
            }
            else
            {
                parseErrorAtCurrentToken(diagnosticMessage);
            }
        }
        else if (isReservedWord(token))
        {
            if (reportAtCurrentPosition)
            {
                var pos = scanner.TokenFullStart();
                parseErrorAt(pos, pos, Diagnostics.Identifier_expected_0_is_a_reserved_word_that_cannot_be_used_here, scanner.TokenText());
            }
            else
            {
                parseErrorAtCurrentToken(Diagnostics.Identifier_expected_0_is_a_reserved_word_that_cannot_be_used_here, scanner.TokenText());
            }
        }
        else
        {
            if (reportAtCurrentPosition)
            {
                var pos = scanner.TokenFullStart();
                parseErrorAt(pos, pos, Diagnostics.Identifier_expected);
            }
            else
            {
                parseErrorAtCurrentToken(Diagnostics.Identifier_expected);
            }
        }
        return createMissingIdentifier();
    }
}

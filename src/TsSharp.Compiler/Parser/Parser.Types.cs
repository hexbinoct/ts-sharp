// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (lines 2738-4201: types, signatures, modifiers)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Parsing.ParserUtil;

namespace TsSharp.Parsing;

public sealed partial class Parser
{
    // TYPES

    internal Node parseType()
    {
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.TypeExcludesFlags, false);
        Node typeNode;
        if (isStartOfFunctionTypeOrConstructorType())
        {
            typeNode = parseFunctionOrConstructorType();
        }
        else
        {
            var pos = nodePos();
            typeNode = parseUnionTypeOrHigher();
            if (!inDisallowConditionalTypesContext() && !hasPrecedingLineBreak() && parseOptional(Kind.ExtendsKeyword))
            {
                // The type following 'extends' is not permitted to be another conditional type
                var extendsType = doInContext(NodeFlags.DisallowConditionalTypesContext, true, s_parseType);
                parseExpected(Kind.QuestionToken);
                var trueType = doInContext(NodeFlags.DisallowConditionalTypesContext, false, s_parseType);
                parseExpected(Kind.ColonToken);
                var falseType = doInContext(NodeFlags.DisallowConditionalTypesContext, false, s_parseType);
                var conditionalType = factory.NewConditionalTypeNode(typeNode, extendsType, trueType, falseType);
                finishNode(conditionalType, pos);
                typeNode = conditionalType;
            }
        }
        contextFlags = saveContextFlags;
        return typeNode;
    }

    internal static readonly Func<Parser, Node> s_parseType = static p => p.parseType();

    internal Node parseUnionTypeOrHigher() => parseUnionOrIntersectionType(Kind.BarToken, static p => p.parseIntersectionTypeOrHigher());

    internal Node parseIntersectionTypeOrHigher() => parseUnionOrIntersectionType(Kind.AmpersandToken, static p => p.parseTypeOperatorOrHigher());

    internal Node parseUnionOrIntersectionType(Kind @operator, Func<Parser, Node> parseConstituentType)
    {
        var pos = nodePos();
        var isUnionType = @operator == Kind.BarToken;
        var hasLeadingOperator = parseOptional(@operator);
        Node typeNode;
        if (hasLeadingOperator)
        {
            typeNode = parseFunctionOrConstructorTypeToError(isUnionType, parseConstituentType);
        }
        else
        {
            typeNode = parseConstituentType(this);
        }
        if (token == @operator || hasLeadingOperator)
        {
            var types = rentNodeList();
            types.Add(typeNode);
            while (parseOptional(@operator))
            {
                types.Add(parseFunctionOrConstructorTypeToError(isUnionType, parseConstituentType));
            }
            typeNode = createUnionOrIntersectionTypeNode(@operator, newNodeList(CoreUtil.NewTextRange(pos, nodePos()), toArrayAndReturn(types)));
            finishNode(typeNode, pos);
        }
        return typeNode;
    }

    internal Node createUnionOrIntersectionTypeNode(Kind @operator, NodeList types)
    {
        switch (@operator)
        {
            case Kind.BarToken:
                return factory.NewUnionTypeNode(types);
            case Kind.AmpersandToken:
                return factory.NewIntersectionTypeNode(types);
            default:
                throw new InvalidOperationException("Unhandled case in createUnionOrIntersectionType");
        }
    }

    internal static bool isContextualTypePrefixKeyword(Kind token)
    {
        switch (token)
        {
            case Kind.KeyOfKeyword:
            case Kind.UniqueKeyword:
            case Kind.ReadonlyKeyword:
            case Kind.InferKeyword:
                return true;
        }
        return false;
    }

    internal static readonly Func<Parser, Node> s_parsePostfixTypeOrHigher = static p => p.parsePostfixTypeOrHigher();

    internal Node parseTypeOperatorOrHigher()
    {
        // A dot after a contextual type prefix starts a qualified name.
        if (isContextualTypePrefixKeyword(token) && lookAhead(static p => p.nextTokenIsDot()))
        {
            return doInContext(NodeFlags.DisallowConditionalTypesContext, false, s_parsePostfixTypeOrHigher);
        }

        var @operator = token;
        switch (@operator)
        {
            case Kind.KeyOfKeyword:
            case Kind.UniqueKeyword:
            case Kind.ReadonlyKeyword:
                return parseTypeOperator(@operator);
            case Kind.InferKeyword:
                return parseInferType();
        }
        return doInContext(NodeFlags.DisallowConditionalTypesContext, false, s_parsePostfixTypeOrHigher);
    }

    internal Node parseTypeOperator(Kind @operator)
    {
        var pos = nodePos();
        parseExpected(@operator);
        return finishNode(factory.NewTypeOperatorNode(@operator, parseTypeOperatorOrHigher()), pos);
    }

    internal Node parseInferType()
    {
        var pos = nodePos();
        parseExpected(Kind.InferKeyword);
        return finishNode(factory.NewInferTypeNode(parseTypeParameterOfInferType()), pos);
    }

    internal Node parseTypeParameterOfInferType()
    {
        var pos = nodePos();
        var name = parseIdentifier();
        var constraint = tryParseConstraintOfInferType();
        return finishNode(factory.NewTypeParameterDeclaration(null /*modifiers*/, name, constraint, null /*expression*/, null /*defaultType*/), pos);
    }

    internal Node tryParseConstraintOfInferType()
    {
        var state = mark();
        if (parseOptional(Kind.ExtendsKeyword))
        {
            var constraint = doInContext(NodeFlags.DisallowConditionalTypesContext, true, s_parseType);
            if (inDisallowConditionalTypesContext() || token != Kind.QuestionToken)
            {
                return constraint;
            }
        }
        rewind(state);
        return null;
    }

    internal Node parsePostfixTypeOrHigher()
    {
        var pos = nodePos();
        var typeNode = parseNonArrayType();
        while (!hasPrecedingLineBreak())
        {
            switch (token)
            {
                case Kind.ExclamationToken:
                    nextToken();
                    typeNode = finishNode(factory.NewJSDocNonNullableType(typeNode), pos);
                    break;
                case Kind.QuestionToken:
                    // If next token is start of a type we have a conditional type
                    if (lookAhead(static p => p.nextIsStartOfType()))
                    {
                        return typeNode;
                    }
                    nextToken();
                    typeNode = finishNode(factory.NewJSDocNullableType(typeNode), pos);
                    break;
                case Kind.OpenBracketToken:
                    parseExpected(Kind.OpenBracketToken);
                    if (isStartOfType(false /*isStartOfParameter*/))
                    {
                        var indexType = parseType();
                        parseExpected(Kind.CloseBracketToken);
                        typeNode = finishNode(factory.NewIndexedAccessTypeNode(typeNode, indexType), pos);
                    }
                    else
                    {
                        parseExpected(Kind.CloseBracketToken);
                        typeNode = finishNode(factory.NewArrayTypeNode(typeNode), pos);
                    }
                    break;
                default:
                    return typeNode;
            }
        }
        return typeNode;
    }

    internal bool nextIsStartOfType()
    {
        nextToken();
        return isStartOfType(false /*inStartOfParameter*/);
    }

    internal Node parseNonArrayType()
    {
        switch (token)
        {
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.StringKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.SymbolKeyword:
            case Kind.BooleanKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NeverKeyword:
            case Kind.ObjectKeyword:
            {
                var state = mark();
                var keywordTypeNode = parseKeywordTypeNode();
                // If these are followed by a dot then parse these out as a dotted type reference instead
                if (token != Kind.DotToken)
                {
                    return keywordTypeNode;
                }
                rewind(state);
                return parseTypeReference();
            }
            case Kind.AsteriskEqualsToken:
                // If there is '*=', treat it as * followed by postfix =
                scanner.ReScanAsteriskEqualsToken();
                goto case Kind.AsteriskToken;
            case Kind.AsteriskToken:
                return parseJSDocAllType();
            case Kind.QuestionQuestionToken:
                // If there is '??', treat it as prefix-'?' in JSDoc type.
                scanner.ReScanQuestionToken();
                goto case Kind.QuestionToken;
            case Kind.QuestionToken:
                return parseJSDocNullableType();
            case Kind.ExclamationToken:
                return parseJSDocNonNullableType();
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.StringLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NullKeyword:
                return parseLiteralTypeNode(false /*negative*/);
            case Kind.MinusToken:
                if (lookAhead(static p => p.nextTokenIsNumericOrBigIntLiteral()))
                {
                    return parseLiteralTypeNode(true /*negative*/);
                }
                return parseTypeReference();
            case Kind.VoidKeyword:
                return parseKeywordTypeNode();
            case Kind.ThisKeyword:
            {
                var thisKeyword = parseThisTypeNode();
                if (token == Kind.IsKeyword && !hasPrecedingLineBreak())
                {
                    return parseThisTypePredicate(thisKeyword);
                }
                return thisKeyword;
            }
            case Kind.TypeOfKeyword:
                if (lookAhead(static p => p.nextIsStartOfTypeOfImportType()))
                {
                    return parseImportType();
                }
                return parseTypeQuery();
            case Kind.OpenBraceToken:
                if (lookAhead(static p => p.nextIsStartOfMappedType()))
                {
                    return parseMappedType();
                }
                return parseTypeLiteral();
            case Kind.OpenBracketToken:
                return parseTupleType();
            case Kind.OpenParenToken:
                return parseParenthesizedType();
            case Kind.ImportKeyword:
                return parseImportType();
            case Kind.AssertsKeyword:
                if (lookAhead(static p => p.nextTokenIsIdentifierOrKeywordOnSameLine()))
                {
                    return parseAssertsTypePredicate();
                }
                return parseTypeReference();
            case Kind.TemplateHead:
                return parseTemplateType();
            default:
                return parseTypeReference();
        }
    }

    internal Node parseKeywordTypeNode()
    {
        var pos = nodePos();
        var result = factory.NewKeywordTypeNode(token);
        nextToken();
        return finishNode(result, pos);
    }

    internal Node parseThisTypeNode()
    {
        var pos = nodePos();
        nextToken();
        return finishNode(factory.NewThisTypeNode(), pos);
    }

    internal Node parseThisTypePredicate(Node lhs)
    {
        nextToken();
        return finishNode(factory.NewTypePredicateNode(null /*assertsModifier*/, lhs, parseType()), lhs.Pos());
    }

    internal Node parseJSDocAllType()
    {
        var pos = nodePos();
        nextToken();
        return finishNode(factory.NewJSDocAllType(), pos);
    }

    internal Node parseJSDocNonNullableType()
    {
        var pos = nodePos();
        nextToken();
        return finishNode(factory.NewJSDocNonNullableType(parseTypeOperatorOrHigher()), pos);
    }

    internal Node parseJSDocNullableType()
    {
        var pos = nodePos();
        // skip the ?
        nextToken();
        return finishNode(factory.NewJSDocNullableType(parseTypeOperatorOrHigher()), pos);
    }

    internal Node parseJSDocType()
    {
        scanner.SetSkipJSDocLeadingAsterisks(true);
        var pos = nodePos();

        var hasDotDotDot = parseOptional(Kind.DotDotDotToken);
        var t = parseTypeOrTypePredicate();
        scanner.SetSkipJSDocLeadingAsterisks(false);
        if (hasDotDotDot)
        {
            t = finishNode(factory.NewJSDocVariadicType(t), pos);
        }
        if (token == Kind.EqualsToken)
        {
            nextToken();
            return finishNode(factory.NewJSDocOptionalType(t), pos);
        }
        return t;
    }

    internal Node parseLiteralTypeNode(bool negative)
    {
        var pos = nodePos();
        if (negative)
        {
            nextToken();
        }
        Node expression;
        if (token == Kind.TrueKeyword || token == Kind.FalseKeyword || token == Kind.NullKeyword)
        {
            expression = parseKeywordExpression();
        }
        else
        {
            expression = parseLiteralExpression();
        }
        if (negative)
        {
            expression = finishNode(factory.NewPrefixUnaryExpression(Kind.MinusToken, expression), pos);
        }
        return finishNode(factory.NewLiteralTypeNode(expression), pos);
    }

    internal Node parseTypeReference()
    {
        var pos = nodePos();
        var typeName = parseEntityNameOfTypeReference();
        return finishNode(factory.NewTypeReferenceNode(typeName, parseTypeArgumentsOfTypeReference()), pos);
    }

    internal Node parseEntityNameOfTypeReference() =>
        parseEntityName(true /*allowReservedWords*/, false /*allowPrivateName*/, Diagnostics.Type_expected);

    internal Node parseEntityName(bool allowReservedWords, bool allowPrivateName, Message diagnosticMessage)
    {
        var pos = nodePos();
        Node entity;
        if (allowReservedWords)
        {
            entity = parseIdentifierNameWithDiagnostic(diagnosticMessage);
        }
        else
        {
            entity = parseIdentifierWithDiagnostic(diagnosticMessage, null);
        }
        while (parseOptional(Kind.DotToken))
        {
            if (token == Kind.LessThanToken)
            {
                // The entity is part of a JSDoc-style generic. We will use the gap between `typeName` and
                // `typeArguments` to report it as a grammar error in the checker.
                break;
            }
            entity = finishNode(factory.NewQualifiedName(entity, parseRightSideOfDot(allowReservedWords, allowPrivateName, true /*allowUnicodeEscapeSequenceInIdentifierName*/)), pos);
        }
        return entity;
    }

    internal Node parseRightSideOfDot(bool allowIdentifierNames, bool allowPrivateIdentifiers, bool allowUnicodeEscapeSequenceInIdentifierName)
    {
        // Technically a keyword is valid here as all identifiers and keywords are identifier names.
        // However, often we'll encounter this in error situations when the identifier or keyword
        // is actually starting another valid construct.
        //
        // So, we check for the following specific case:
        //
        //      name.
        //      identifierOrKeyword identifierNameOrKeyword
        //
        // Note: the newlines are important here.  For example, if that above code
        // were rewritten into:
        //
        //      name.identifierOrKeyword
        //      identifierNameOrKeyword
        //
        // Then we would consider it valid.  That's because ASI would take effect and
        // the code would be implicitly: "name.identifierOrKeyword; identifierNameOrKeyword".
        // In the first case though, ASI will not take effect because there is not a
        // line terminator after the identifier or keyword.
        if (hasPrecedingLineBreak() && tokenIsIdentifierOrKeyword(token) && lookAhead(static p => p.nextTokenIsIdentifierOrKeywordOnSameLine()))
        {
            // Report that we need an identifier.  However, report it right after the dot,
            // and not on the next token.  This is because the next token might actually
            // be an identifier and the error would be quite confusing.
            parseErrorAt(nodePos(), nodePos(), Diagnostics.Identifier_expected);
            return createMissingIdentifier();
        }
        if (token == Kind.PrivateIdentifier)
        {
            var node = parsePrivateIdentifier();
            if (allowPrivateIdentifiers)
            {
                return node;
            }
            parseErrorAt(nodePos(), nodePos(), Diagnostics.Identifier_expected);
            return createMissingIdentifier();
        }
        if (allowIdentifierNames)
        {
            if (allowUnicodeEscapeSequenceInIdentifierName)
            {
                return parseIdentifierName();
            }
            return parseIdentifierNameErrorOnUnicodeEscapeSequence();
        }
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        var id = parseIdentifier();
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return id;
    }

    internal Node newIdentifier(string text)
    {
        identifierCount++;
        var id = factory.NewIdentifier(text);
        if (text == "await")
        {
            statementHasAwaitIdentifier = true;
        }
        return id;
    }

    internal Node createMissingIdentifier() => createMissingIdentifierAt(nodePos());

    internal Node createMissingIdentifierAt(int pos) => finishNodeWithEnd(newIdentifier(""), pos, pos);

    internal Node parsePrivateIdentifier()
    {
        var pos = nodePos();
        var text = scanner.TokenValue();
        nextToken();
        return finishNode(factory.NewPrivateIdentifier(text), pos);
    }

    internal Kind reScanLessThanToken()
    {
        token = scanner.ReScanLessThanToken();
        return token;
    }

    internal Kind reScanGreaterThanToken()
    {
        token = scanner.ReScanGreaterThanToken();
        return token;
    }

    internal Kind reScanSlashToken()
    {
        token = scanner.ReScanSlashToken();
        return token;
    }

    internal Kind reScanTemplateToken(bool isTaggedTemplate)
    {
        token = scanner.ReScanTemplateToken(isTaggedTemplate);
        return token;
    }

    internal NodeList parseTypeArgumentsOfTypeReference()
    {
        if (!hasPrecedingLineBreak() && reScanLessThanToken() == Kind.LessThanToken)
        {
            return parseTypeArguments();
        }
        return null;
    }

    internal NodeList parseTypeArguments()
    {
        if (token == Kind.LessThanToken)
        {
            return parseBracketedList(ParsingContext.TypeArguments, s_parseType, Kind.LessThanToken, Kind.GreaterThanToken);
        }
        return null;
    }

    internal bool nextIsStartOfTypeOfImportType()
    {
        nextToken();
        return token == Kind.ImportKeyword;
    }

    internal Node parseImportType()
    {
        sourceFlags |= NodeFlags.PossiblyContainsDynamicImport;
        var pos = nodePos();
        var isTypeOf = parseOptional(Kind.TypeOfKeyword);
        parseExpected(Kind.ImportKeyword);
        parseExpected(Kind.OpenParenToken);
        var typeNode = parseType();
        Node attributes = null;
        if (parseOptional(Kind.CommaToken))
        {
            var openBracePosition = scanner.TokenStart();
            parseExpected(Kind.OpenBraceToken);
            var currentToken = token;
            if (currentToken == Kind.WithKeyword || currentToken == Kind.AssertKeyword)
            {
                if (currentToken == Kind.AssertKeyword)
                {
                    parseErrorAtCurrentToken(Diagnostics.Import_assertions_have_been_replaced_by_import_attributes_Use_with_instead_of_assert);
                }
                nextToken();
            }
            else
            {
                parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(Kind.WithKeyword));
            }
            parseExpected(Kind.ColonToken);
            attributes = parseImportAttributes(currentToken, true /*skipKeyword*/);
            parseOptional(Kind.CommaToken);
            if (!parseExpected(Kind.CloseBraceToken))
            {
                if (diagnostics.Count != 0)
                {
                    var lastDiagnostic = diagnostics[^1];
                    if (lastDiagnostic.Code() == Diagnostics.X_0_expected.Code())
                    {
                        var related = NewDiagnostic(null, CoreUtil.NewTextRange(openBracePosition, openBracePosition), Diagnostics.The_parser_expected_to_find_a_1_to_match_the_0_token_here, "{", "}");
                        lastDiagnostic.AddRelatedInfo(related);
                    }
                }
            }
        }
        parseExpected(Kind.CloseParenToken);
        Node qualifier = null;
        if (parseOptional(Kind.DotToken))
        {
            qualifier = parseEntityNameOfTypeReference();
        }
        var typeArguments = parseTypeArgumentsOfTypeReference();
        return finishNode(factory.NewImportTypeNode(isTypeOf, typeNode, attributes, qualifier, typeArguments), pos);
    }

    internal Node parseImportAttribute()
    {
        var pos = nodePos();
        Node name = null;
        if (tokenIsIdentifierOrKeyword(token))
        {
            name = parseIdentifierName();
        }
        else if (token == Kind.StringLiteral)
        {
            name = parseLiteralExpression();
        }
        if (name != null)
        {
            parseExpected(Kind.ColonToken);
        }
        else
        {
            parseErrorAtCurrentToken(Diagnostics.Identifier_or_string_literal_expected);
        }
        var value = parseAssignmentExpressionOrHigher();
        return finishNode(factory.NewImportAttribute(name, value), pos);
    }

    internal Node parseImportAttributes(Kind t, bool skipKeyword)
    {
        var pos = nodePos();
        if (!skipKeyword)
        {
            parseExpected(t);
        }
        NodeList elements;
        var multiLine = false;
        var openBracePosition = scanner.TokenStart();
        if (parseExpected(Kind.OpenBraceToken))
        {
            multiLine = hasPrecedingLineBreak();
            elements = parseDelimitedList(ParsingContext.ImportAttributes, static p => p.parseImportAttribute());
            if (!parseExpected(Kind.CloseBraceToken))
            {
                if (diagnostics.Count != 0)
                {
                    var lastDiagnostic = diagnostics[^1];
                    if (lastDiagnostic.Code() == Diagnostics.X_0_expected.Code())
                    {
                        var related = NewDiagnostic(null, CoreUtil.NewTextRange(openBracePosition, openBracePosition), Diagnostics.The_parser_expected_to_find_a_1_to_match_the_0_token_here, "{", "}");
                        lastDiagnostic.AddRelatedInfo(related);
                    }
                }
            }
        }
        else
        {
            elements = parseEmptyNodeList();
        }
        return finishNode(factory.NewImportAttributes(t, elements, multiLine), pos);
    }

    internal Node parseTypeQuery()
    {
        var pos = nodePos();
        parseExpected(Kind.TypeOfKeyword);
        var entityName = parseEntityName(true /*allowReservedWords*/, true /*allowPrivateName*/, null);
        // Make sure we perform ASI to prevent parsing the next line's type arguments as part of an instantiation expression
        NodeList typeArguments = null;
        if (!hasPrecedingLineBreak())
        {
            typeArguments = parseTypeArguments();
        }
        return finishNode(factory.NewTypeQueryNode(entityName, typeArguments), pos);
    }

    internal bool nextIsStartOfMappedType()
    {
        nextToken();
        if (token == Kind.PlusToken || token == Kind.MinusToken)
        {
            return nextToken() == Kind.ReadonlyKeyword;
        }
        if (token == Kind.ReadonlyKeyword)
        {
            nextToken();
        }
        return token == Kind.OpenBracketToken && nextTokenIsIdentifier() && nextToken() == Kind.InKeyword;
    }

    internal Node parseMappedType()
    {
        var pos = nodePos();
        parseExpected(Kind.OpenBraceToken);
        Node readonlyToken = null; // ReadonlyKeyword | PlusToken | MinusToken
        if (token == Kind.ReadonlyKeyword || token == Kind.PlusToken || token == Kind.MinusToken)
        {
            readonlyToken = parseTokenNode();
            if (readonlyToken.Kind != Kind.ReadonlyKeyword)
            {
                parseExpected(Kind.ReadonlyKeyword);
            }
        }
        parseExpected(Kind.OpenBracketToken);
        var typeParameter = parseMappedTypeParameter();
        Node nameType = null;
        if (parseOptional(Kind.AsKeyword))
        {
            nameType = parseType();
        }
        parseExpected(Kind.CloseBracketToken);
        Node questionToken = null; // QuestionToken | PlusToken | MinusToken
        if (token == Kind.QuestionToken || token == Kind.PlusToken || token == Kind.MinusToken)
        {
            questionToken = parseTokenNode();
            if (questionToken.Kind != Kind.QuestionToken)
            {
                parseExpected(Kind.QuestionToken);
            }
        }
        var typeNode = parseTypeAnnotation();
        parseSemicolon();
        var members = parseList(ParsingContext.TypeMembers, s_parseTypeMember);
        parseExpected(Kind.CloseBraceToken);
        return finishNode(factory.NewMappedTypeNode(readonlyToken, typeParameter, nameType, questionToken, typeNode, members), pos);
    }

    internal static readonly Func<Parser, Node> s_parseTypeMember = static p => p.parseTypeMember();

    internal Node parseMappedTypeParameter()
    {
        var pos = nodePos();
        var name = parseIdentifierName();
        parseExpected(Kind.InKeyword);
        var typeNode = parseType();
        return finishNode(factory.NewTypeParameterDeclaration(null /*modifiers*/, name, typeNode, null /*expression*/, null /*defaultType*/), pos);
    }

    internal Node parseTypeMember()
    {
        if (token == Kind.OpenParenToken || token == Kind.LessThanToken)
        {
            return parseSignatureMember(Kind.CallSignature);
        }
        if (token == Kind.NewKeyword && lookAhead(static p => p.nextTokenIsOpenParenOrLessThan()))
        {
            return parseSignatureMember(Kind.ConstructSignature);
        }
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var modifiers = parseModifiers();
        if (parseContextualModifier(Kind.GetKeyword))
        {
            return parseAccessorDeclaration(pos, jsdoc, modifiers, Kind.GetAccessor, ParseFlags.Type);
        }
        if (parseContextualModifier(Kind.SetKeyword))
        {
            return parseAccessorDeclaration(pos, jsdoc, modifiers, Kind.SetAccessor, ParseFlags.Type);
        }
        if (isIndexSignature())
        {
            return parseIndexSignatureDeclaration(pos, jsdoc, modifiers);
        }
        return parsePropertyOrMethodSignature(pos, jsdoc, modifiers);
    }

    internal bool nextTokenIsOpenParenOrLessThan()
    {
        nextToken();
        return token == Kind.OpenParenToken || token == Kind.LessThanToken;
    }

    internal Node parseSignatureMember(Kind kind)
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        if (kind == Kind.ConstructSignature)
        {
            parseExpected(Kind.NewKeyword);
        }
        var typeParameters = parseTypeParameters();
        var parameters = parseParameters(ParseFlags.Type);
        var typeNode = parseReturnType(Kind.ColonToken /*isType*/, true);
        parseTypeMemberSemicolon();
        Node result;
        if (kind == Kind.CallSignature)
        {
            result = factory.NewCallSignatureDeclaration(typeParameters, parameters, typeNode);
        }
        else
        {
            result = factory.NewConstructSignatureDeclaration(typeParameters, parameters, typeNode);
        }
        finishNode(result, pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal NodeList parseTypeParameters()
    {
        if (token == Kind.LessThanToken)
        {
            return parseBracketedList(ParsingContext.TypeParameters, static p => p.parseTypeParameter(), Kind.LessThanToken, Kind.GreaterThanToken);
        }
        return null;
    }

    internal Node parseTypeParameter()
    {
        var pos = nodePos();
        var modifiers = parseModifiersEx(false /*allowDecorators*/, true /*permitConstAsModifier*/, false /*stopOnStartOfClassStaticBlock*/);
        var name = parseIdentifier();
        Node constraint = null;
        Node expression = null;
        if (parseOptional(Kind.ExtendsKeyword))
        {
            // It's not uncommon for people to write improper constraints to a generic.  If the
            // user writes a constraint that is an expression and not an actual type, then parse
            // it out as an expression (so we can recover well), but report that a type is needed
            // instead.
            if (isStartOfType(false /*inStartOfParameter*/) || !isStartOfExpression())
            {
                constraint = parseType();
            }
            else
            {
                // It was not a type, and it looked like an expression.  Parse out an expression
                // here so we recover well.  Note: it is important that we call parseUnaryExpression
                // and not parseExpression here.  If the user has:
                //
                //      <T extends "">
                //
                // We do *not* want to consume the `>` as we're consuming the expression for "".
                expression = parseUnaryExpressionOrHigher();
            }
        }
        Node defaultType = null;
        if (parseOptional(Kind.EqualsToken))
        {
            defaultType = parseType();
        }
        var result = factory.NewTypeParameterDeclaration(modifiers, name, constraint, expression, defaultType);
        return finishNode(result, pos);
    }

    internal NodeList parseParameters(ParseFlags flags)
    {
        // FormalParameters [Yield,Await]: (modified)
        //      [empty]
        //      FormalParameterList[?Yield,Await]
        if (parseExpected(Kind.OpenParenToken))
        {
            var parameters = parseParametersWorker(flags, true /*allowAmbiguity*/);
            parseExpected(Kind.CloseParenToken);
            return parameters;
        }
        return createMissingList();
    }

    internal NodeList parseParametersWorker(ParseFlags flags, bool allowAmbiguity)
    {
        // FormalParameters [Yield,Await]: (modified)
        //      [empty]
        //      FormalParameterList[?Yield,Await]
        var inAwaitContext = (contextFlags & NodeFlags.AwaitContext) != 0;
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.YieldContext, (flags & ParseFlags.Yield) != 0);
        setContextFlags(NodeFlags.AwaitContext, (flags & ParseFlags.Await) != 0);
        var parameters = parseDelimitedList(ParsingContext.Parameters, (inAwaitContext, allowAmbiguity, flags), static (p, s) =>
        {
            var parameter = p.parseParameterEx(s.inAwaitContext, s.allowAmbiguity);
            if (parameter != null && (s.flags & ParseFlags.Type) == 0)
            {
                p.checkJSSyntax(parameter);
            }
            return parameter;
        });
        contextFlags = saveContextFlags;
        return parameters;
    }

    internal Node parseParameter() => parseParameterEx(false /*inOuterAwaitContext*/, true /*allowAmbiguity*/);

    internal Node parseParameterEx(bool inOuterAwaitContext, bool allowAmbiguity)
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        // FormalParameter [Yield,Await]:
        //      BindingElement[?Yield,?Await]
        // Decorators are parsed in the outer [Await] context, the rest of the parameter is parsed in the function's [Await] context.
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.AwaitContext, inOuterAwaitContext);
        var modifiers = parseModifiersEx(true /*allowDecorators*/, false /*permitConstAsModifier*/, false /*stopOnStartOfClassStaticBlock*/);
        contextFlags = saveContextFlags;
        if (token == Kind.ThisKeyword)
        {
            // Go evaluates the factory call's arguments left to right.
            var thisName = createIdentifier(true /*isIdentifier*/);
            var thisType = parseTypeAnnotation();
            var thisParam = factory.NewParameterDeclaration(modifiers, null /*dotDotDotToken*/, thisName, null /*questionToken*/, thisType, null /*initializer*/);
            if (modifiers != null)
            {
                parseErrorAtRange(modifiers.Nodes[0].Loc, Diagnostics.Neither_decorators_nor_modifiers_may_be_applied_to_this_parameters);
            }
            withJSDoc(finishNode(thisParam, pos), jsdoc);
            return thisParam;
        }
        var dotDotDotToken = parseOptionalToken(Kind.DotDotDotToken);
        if (!allowAmbiguity && !isParameterNameStart())
        {
            return null;
        }
        var name = parseNameOfParameter(modifiers);
        var questionToken = parseOptionalToken(Kind.QuestionToken);
        var typeNode = parseTypeAnnotation();
        var initializer = parseInitializer();
        var result = factory.NewParameterDeclaration(modifiers, dotDotDotToken, name, questionToken, typeNode, initializer);
        withJSDoc(finishNode(result, pos), jsdoc);
        return result;
    }

    internal bool isParameterNameStart()
    {
        // Be permissive about await and yield by calling isBindingIdentifier instead of isIdentifier; disallowing
        // them during a speculative parse leads to many more follow-on errors than allowing the function to parse then later
        // complaining about the use of the keywords.
        return isBindingIdentifier() || token == Kind.OpenBracketToken || token == Kind.OpenBraceToken;
    }

    internal Node parseNameOfParameter(ModifierList modifiers)
    {
        // FormalParameter [Yield,Await]:
        //      BindingElement[?Yield,?Await]
        var name = parseIdentifierOrPatternWithDiagnostic(Diagnostics.Private_identifiers_cannot_be_used_as_parameters);
        if (name.Loc.Len == 0 && modifiers == null && IsModifierKind(token))
        {
            // in cases like
            // 'use strict'
            // function foo(static)
            // isParameter('static') == true, because of isModifier('static')
            // however 'static' is not a legal identifier in a strict mode.
            // so result of this function will be Parameter (flags = 0, name = missing, type = undefined, initializer = undefined)
            // and current token will not change => parsing of the enclosing parameter list will last till the end of time (or OOM)
            // to avoid this we'll advance cursor to the next token.
            nextToken();
        }
        return name;
    }

    internal Node parseReturnType(Kind returnToken, bool isType)
    {
        if (shouldParseReturnType(returnToken, isType))
        {
            return doInContext(NodeFlags.DisallowConditionalTypesContext, false, static p => p.parseTypeOrTypePredicate());
        }
        return null;
    }

    internal bool shouldParseReturnType(Kind returnToken, bool isType)
    {
        if (returnToken == Kind.EqualsGreaterThanToken)
        {
            parseExpected(returnToken);
            return true;
        }
        else if (parseOptional(Kind.ColonToken))
        {
            return true;
        }
        else if (isType && token == Kind.EqualsGreaterThanToken)
        {
            // This is easy to get backward, especially in type contexts, so parse the type anyway
            parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(Kind.ColonToken));
            nextToken();
            return true;
        }
        return false;
    }

    internal Node parseTypeOrTypePredicate()
    {
        if (isIdentifier())
        {
            var state = mark();
            var pos = nodePos();
            var id = parseIdentifier();
            if (token == Kind.IsKeyword && !hasPrecedingLineBreak())
            {
                nextToken();
                return finishNode(factory.NewTypePredicateNode(null /*assertsModifier*/, id, parseType()), pos);
            }
            rewind(state);
        }
        return parseType();
    }

    internal void parseTypeMemberSemicolon()
    {
        // We allow type members to be separated by commas or (possibly ASI) semicolons.
        // First check if it was a comma.  If so, we're done with the member.
        if (parseOptional(Kind.CommaToken))
        {
            return;
        }
        // Didn't have a comma.  We must have a (possible ASI) semicolon.
        parseSemicolon();
    }

    internal Node parseAccessorDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers, Kind kind, ParseFlags flags)
    {
        var name = parsePropertyName();
        var typeParameters = parseTypeParameters();
        var parameters = parseParameters(ParseFlags.None);
        var returnType = parseReturnType(Kind.ColonToken, false /*isType*/);
        var body = parseFunctionBlockOrSemicolon(flags, null /*diagnosticMessage*/);
        Node result;
        // Keep track of `typeParameters` (for both) and `type` (for setters) if they were parsed those indicate grammar errors
        if (kind == Kind.GetAccessor)
        {
            result = factory.NewGetAccessorDeclaration(modifiers, name, typeParameters, parameters, returnType, null /*fullSignature*/, body);
        }
        else
        {
            result = factory.NewSetAccessorDeclaration(modifiers, name, typeParameters, parameters, returnType, null /*fullSignature*/, body);
        }
        withJSDoc(finishNode(result, pos), jsdoc);
        if ((flags & ParseFlags.Type) == 0)
        {
            checkJSSyntax(result);
        }
        return result;
    }

    internal Node parsePropertyName()
    {
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        var prop = parsePropertyNameWorker(true /*allowComputedPropertyNames*/);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return prop;
    }

    internal Node parsePropertyNameWorker(bool allowComputedPropertyNames)
    {
        if (token == Kind.StringLiteral || token == Kind.NumericLiteral || token == Kind.BigIntLiteral)
        {
            return parseLiteralExpression();
        }
        if (allowComputedPropertyNames && token == Kind.OpenBracketToken)
        {
            return parseComputedPropertyName();
        }
        if (token == Kind.PrivateIdentifier)
        {
            return parsePrivateIdentifier();
        }
        return parseIdentifierName();
    }

    internal Node parseComputedPropertyName()
    {
        // PropertyName [Yield]:
        //      LiteralPropertyName
        //      ComputedPropertyName[?Yield]
        var pos = nodePos();
        parseExpected(Kind.OpenBracketToken);
        // We parse any expression (including a comma expression). But the grammar
        // says that only an assignment expression is allowed, so the grammar checker
        // will error if it sees a comma expression.
        var expression = parseExpressionAllowIn();
        parseExpected(Kind.CloseBracketToken);
        return finishNode(factory.NewComputedPropertyName(expression), pos);
    }

    internal Node parseFunctionBlockOrSemicolon(ParseFlags flags, Message diagnosticMessage)
    {
        if (token != Kind.OpenBraceToken)
        {
            if ((flags & ParseFlags.Type) != 0)
            {
                parseTypeMemberSemicolon();
                return null;
            }
            if (canParseSemicolon())
            {
                parseSemicolon();
                return null;
            }
        }
        return parseFunctionBlock(flags, diagnosticMessage);
    }

    internal Node parseFunctionBlock(ParseFlags flags, Message diagnosticMessage)
    {
        var saveContextFlags = contextFlags;
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        setContextFlags(NodeFlags.YieldContext, (flags & ParseFlags.Yield) != 0);
        setContextFlags(NodeFlags.AwaitContext, (flags & ParseFlags.Await) != 0);
        // We may be in a [Decorator] context when parsing a function expression or
        // arrow function. The body of the function is not in [Decorator] context.
        setContextFlags(NodeFlags.DecoratorContext, false);
        var block = parseBlock((flags & ParseFlags.IgnoreMissingOpenBrace) != 0, diagnosticMessage);
        contextFlags = saveContextFlags;
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return block;
    }

    internal bool isIndexSignature() => token == Kind.OpenBracketToken && lookAhead(static p => p.nextIsUnambiguouslyIndexSignature());

    internal bool nextIsUnambiguouslyIndexSignature()
    {
        // The only allowed sequence is:
        //
        //   [id:
        //
        // However, for error recovery, we also check the following cases:
        //
        //   [...
        //   [id,
        //   [id?,
        //   [id?:
        //   [id?]
        //   [public id
        //   [private id
        //   [protected id
        //   []
        //
        nextToken();
        if (token == Kind.DotDotDotToken || token == Kind.CloseBracketToken)
        {
            return true;
        }
        if (IsModifierKind(token))
        {
            nextToken();
            if (isIdentifier())
            {
                return true;
            }
        }
        else if (!isIdentifier())
        {
            return false;
        }
        else
        {
            // Skip the identifier
            nextToken();
        }
        // A colon signifies a well formed indexer
        // A comma should be a badly formed indexer because comma expressions are not allowed
        // in computed properties.
        if (token == Kind.ColonToken || token == Kind.CommaToken)
        {
            return true;
        }
        // Question mark could be an indexer with an optional property,
        // or it could be a conditional expression in a computed property.
        if (token != Kind.QuestionToken)
        {
            return false;
        }
        // If any of the following tokens are after the question mark, it cannot
        // be a conditional expression, so treat it as an indexer.
        nextToken();
        return token == Kind.ColonToken || token == Kind.CommaToken || token == Kind.CloseBracketToken;
    }

    internal Node parseIndexSignatureDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var parameters = parseBracketedList(ParsingContext.Parameters, static p => p.parseParameter(), Kind.OpenBracketToken, Kind.CloseBracketToken);
        var typeNode = parseTypeAnnotation();
        parseTypeMemberSemicolon();
        var result = finishNode(factory.NewIndexSignatureDeclaration(modifiers, parameters, typeNode), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parsePropertyOrMethodSignature(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var name = parsePropertyName();
        var questionToken = parseOptionalToken(Kind.QuestionToken);
        Node result;
        if (token == Kind.OpenParenToken || token == Kind.LessThanToken)
        {
            // Method signatures don't exist in expression contexts.  So they have neither
            // [Yield] nor [Await]
            var typeParameters = parseTypeParameters();
            var parameters = parseParameters(ParseFlags.Type);
            var returnType = parseReturnType(Kind.ColonToken /*isType*/, true);
            result = factory.NewMethodSignatureDeclaration(modifiers, name, questionToken, typeParameters, parameters, returnType);
        }
        else
        {
            var typeNode = parseTypeAnnotation();
            // Although type literal properties cannot not have initializers, we attempt
            // to parse an initializer so we can report in the checker that an interface
            // property or type literal property cannot have an initializer.
            Node initializer = null;
            if (token == Kind.EqualsToken)
            {
                initializer = parseInitializer();
            }
            result = factory.NewPropertySignatureDeclaration(modifiers, name, questionToken, typeNode, initializer);
        }
        parseTypeMemberSemicolon();
        withJSDoc(finishNode(result, pos), jsdoc);
        return result;
    }

    internal Node parseTypeLiteral()
    {
        var pos = nodePos();
        var result = finishNode(factory.NewTypeLiteralNode(parseObjectTypeMembers()), pos);
        return result;
    }

    internal NodeList parseObjectTypeMembers()
    {
        if (parseExpected(Kind.OpenBraceToken))
        {
            var members = parseList(ParsingContext.TypeMembers, s_parseTypeMember);
            parseExpected(Kind.CloseBraceToken);
            return members;
        }
        return createMissingList();
    }

    internal Node parseTupleType()
    {
        var pos = nodePos();
        return finishNode(factory.NewTupleTypeNode(parseBracketedList(ParsingContext.TupleElementTypes, static p => p.parseTupleElementNameOrTupleElementType(), Kind.OpenBracketToken, Kind.CloseBracketToken)), pos);
    }

    internal Node parseTupleElementNameOrTupleElementType()
    {
        if (lookAhead(static p => p.scanStartOfNamedTupleElement()))
        {
            var pos = nodePos();
            var jsdoc = jsdocScannerInfo();
            var dotDotDotToken = parseOptionalToken(Kind.DotDotDotToken);
            var name = parseIdentifierName();
            var questionToken = parseOptionalToken(Kind.QuestionToken);
            parseExpected(Kind.ColonToken);
            var typeNode = parseTupleElementType();
            var result = finishNode(factory.NewNamedTupleMember(dotDotDotToken, name, questionToken, typeNode), pos);
            withJSDoc(result, jsdoc);
            return result;
        }
        return parseTupleElementType();
    }

    internal bool scanStartOfNamedTupleElement()
    {
        if (token == Kind.DotDotDotToken)
        {
            return tokenIsIdentifierOrKeyword(nextToken()) && nextTokenIsColonOrQuestionColon();
        }
        return tokenIsIdentifierOrKeyword(token) && nextTokenIsColonOrQuestionColon();
    }

    internal bool nextTokenIsColonOrQuestionColon() =>
        nextToken() == Kind.ColonToken || token == Kind.QuestionToken && nextToken() == Kind.ColonToken;

    internal Node parseTupleElementType()
    {
        var pos = nodePos();
        if (parseOptional(Kind.DotDotDotToken))
        {
            return finishNode(factory.NewRestTypeNode(parseType()), pos);
        }
        var typeNode = parseType();
        if (IsJSDocNullableType(typeNode) && typeNode.Pos() == typeNode.Type().Pos())
        {
            var node = factory.NewOptionalTypeNode(typeNode.Type());
            node.Flags = typeNode.Flags;
            node.Loc = typeNode.Loc;
            typeNode.Type().Parent = node;
            return node;
        }
        return typeNode;
    }

    internal Node parseParenthesizedType()
    {
        var pos = nodePos();
        parseExpected(Kind.OpenParenToken);
        var typeNode = parseType();
        parseExpected(Kind.CloseParenToken);
        return finishNode(factory.NewParenthesizedTypeNode(typeNode), pos);
    }

    internal Node parseAssertsTypePredicate()
    {
        var pos = nodePos();
        var assertsModifier = parseExpectedToken(Kind.AssertsKeyword);
        Node parameterName;
        if (token == Kind.ThisKeyword)
        {
            parameterName = parseThisTypeNode();
        }
        else
        {
            parameterName = parseIdentifier();
        }
        Node typeNode = null;
        if (parseOptional(Kind.IsKeyword))
        {
            typeNode = parseType();
        }
        return finishNode(factory.NewTypePredicateNode(assertsModifier, parameterName, typeNode), pos);
    }

    internal Node parseTemplateType()
    {
        var pos = nodePos();
        var head = parseTemplateHead(false /*isTaggedTemplate*/);
        return finishNode(factory.NewTemplateLiteralTypeNode(head, parseTemplateTypeSpans()), pos);
    }

    internal Node parseTemplateHead(bool isTaggedTemplate)
    {
        if (!isTaggedTemplate && (scanner.TokenFlags() & TokenFlags.IsInvalid) != 0)
        {
            reScanTemplateToken(false /*isTaggedTemplate*/);
        }
        var pos = nodePos();
        var result = factory.NewTemplateHead(scanner.TokenValue(), getTemplateLiteralRawText(2 /*endLength*/), scanner.TokenFlags());
        nextToken();
        return finishNode(result, pos);
    }

    internal string getTemplateLiteralRawText(int endLength)
    {
        var tokenText = scanner.TokenTextSpan();
        if ((scanner.TokenFlags() & TokenFlags.Unterminated) != 0)
        {
            endLength = 0;
        }
        return tokenText[1..(tokenText.Length - endLength)].ToString();
    }

    internal NodeList parseTemplateTypeSpans()
    {
        var pos = nodePos();
        var list = rentNodeList();
        while (true)
        {
            var span = parseTemplateTypeSpan();
            list.Add(span);
            if (span.AsTemplateLiteralTypeSpan().Literal.Kind != Kind.TemplateMiddle)
            {
                break;
            }
        }
        return newNodeList(CoreUtil.NewTextRange(pos, nodePos()), toArrayAndReturn(list));
    }

    internal Node parseTemplateTypeSpan()
    {
        var pos = nodePos();
        var typeNode = parseType();
        return finishNode(factory.NewTemplateLiteralTypeSpan(typeNode, parseLiteralOfTemplateSpan(false /*isTaggedTemplate*/)), pos);
    }

    internal Node parseLiteralOfTemplateSpan(bool isTaggedTemplate)
    {
        if (token == Kind.CloseBraceToken)
        {
            reScanTemplateToken(isTaggedTemplate);
            return parseTemplateMiddleOrTail();
        }
        parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(Kind.CloseBraceToken));
        return finishNode(factory.NewTemplateTail("", "", TokenFlags.None), nodePos());
    }

    internal Node parseTemplateMiddleOrTail()
    {
        var pos = nodePos();
        Node result;
        if (token == Kind.TemplateMiddle)
        {
            result = factory.NewTemplateMiddle(scanner.TokenValue(), getTemplateLiteralRawText(2 /*endLength*/), scanner.TokenFlags());
        }
        else
        {
            result = factory.NewTemplateTail(scanner.TokenValue(), getTemplateLiteralRawText(1 /*endLength*/), scanner.TokenFlags());
        }
        nextToken();
        return finishNode(result, pos);
    }

    internal Node parseFunctionOrConstructorTypeToError(bool isInUnionType, Func<Parser, Node> parseConstituentType)
    {
        // the function type and constructor type shorthand notation
        // are not allowed directly in unions and intersections, but we'll
        // try to parse them gracefully and issue a helpful message.
        if (isStartOfFunctionTypeOrConstructorType())
        {
            var typeNode = parseFunctionOrConstructorType();
            Message diagnostic;
            if (typeNode.Kind == Kind.FunctionType)
            {
                diagnostic = isInUnionType
                    ? Diagnostics.Function_type_notation_must_be_parenthesized_when_used_in_a_union_type
                    : Diagnostics.Function_type_notation_must_be_parenthesized_when_used_in_an_intersection_type;
            }
            else
            {
                diagnostic = isInUnionType
                    ? Diagnostics.Constructor_type_notation_must_be_parenthesized_when_used_in_a_union_type
                    : Diagnostics.Constructor_type_notation_must_be_parenthesized_when_used_in_an_intersection_type;
            }
            parseErrorAtRange(typeNode.Loc, diagnostic);
            return typeNode;
        }
        return parseConstituentType(this);
    }

    internal bool isStartOfFunctionTypeOrConstructorType() =>
        token == Kind.LessThanToken ||
        token == Kind.OpenParenToken && lookAhead(static p => p.nextIsUnambiguouslyStartOfFunctionType()) ||
        token == Kind.NewKeyword ||
        token == Kind.AbstractKeyword && lookAhead(static p => p.nextTokenIsNewKeyword());

    internal Node parseFunctionOrConstructorType()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var modifiers = parseModifiersForConstructorType();
        var isConstructorType = parseOptional(Kind.NewKeyword);
        Debug.Assert(modifiers == null || isConstructorType, "Per isStartOfFunctionOrConstructorType, a function type cannot have modifiers.");
        var typeParameters = parseTypeParameters();
        var parameters = parseParameters(ParseFlags.Type);
        var returnType = parseReturnType(Kind.EqualsGreaterThanToken, false /*isType*/);
        Node result;
        if (isConstructorType)
        {
            result = factory.NewConstructorTypeNode(modifiers, typeParameters, parameters, returnType);
        }
        else
        {
            result = factory.NewFunctionTypeNode(typeParameters, parameters, returnType);
        }
        finishNode(result, pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal ModifierList parseModifiersForConstructorType()
    {
        if (token == Kind.AbstractKeyword)
        {
            var pos = nodePos();
            var modifier = factory.NewModifier(token);
            nextToken();
            finishNode(modifier, pos);
            return newModifierList(modifier.Loc, [modifier]);
        }
        return null;
    }

    internal bool nextTokenIsNewKeyword() => nextToken() == Kind.NewKeyword;

    internal bool nextIsUnambiguouslyStartOfFunctionType()
    {
        nextToken();
        if (token == Kind.CloseParenToken || token == Kind.DotDotDotToken)
        {
            // ( )
            // ( ...
            return true;
        }
        if (skipParameterStart())
        {
            // We successfully skipped modifiers (if any) and an identifier or binding pattern,
            // now see if we have something that indicates a parameter declaration
            if (token == Kind.ColonToken || token == Kind.CommaToken || token == Kind.QuestionToken || token == Kind.EqualsToken)
            {
                // ( xxx :
                // ( xxx ,
                // ( xxx ?
                // ( xxx =
                return true;
            }
            if (token == Kind.CloseParenToken && nextToken() == Kind.EqualsGreaterThanToken)
            {
                // ( xxx ) =>
                return true;
            }
        }
        return false;
    }

    internal bool skipParameterStart()
    {
        if (IsModifierKind(token))
        {
            // Skip modifiers
            parseModifiers();
        }
        parseOptional(Kind.DotDotDotToken);
        if (isIdentifier() || token == Kind.ThisKeyword)
        {
            nextToken();
            return true;
        }
        if (token == Kind.OpenBracketToken || token == Kind.OpenBraceToken)
        {
            // Return true if we can parse an array or object binding pattern with no errors
            var previousErrorCount = diagnostics.Count;
            parseIdentifierOrPattern();
            return previousErrorCount == diagnostics.Count;
        }
        return false;
    }

    internal ModifierList parseModifiers() => parseModifiersEx(false, false, false);

    internal ModifierList parseModifiersEx(bool allowDecorators, bool permitConstAsModifier, bool stopOnStartOfClassStaticBlock)
    {
        var hasLeadingModifier = false;
        var hasTrailingDecorator = false;
        var hasTrailingModifier = false;
        var hasStaticModifier = false;
        // Decorators should be contiguous in a list of modifiers but can potentially appear in two places (i.e., `[...leadingDecorators, ...leadingModifiers, ...trailingDecorators, ...trailingModifiers]`).
        // The leading modifiers *should* only contain `export` and `default` when trailingDecorators are present, but we'll handle errors for any other leading modifiers in the checker.
        // It is illegal to have both leadingDecorators and trailingDecorators, but we will report that as a grammar check in the checker.
        // parse leading decorators
        var pos = nodePos();
        List<Node> list = null;
        while (true)
        {
            if (allowDecorators && token == Kind.AtToken && !hasTrailingModifier)
            {
                var decorator = parseDecorator();
                list ??= rentNodeList();
                list.Add(decorator);
                if (hasLeadingModifier)
                {
                    hasTrailingDecorator = true;
                }
            }
            else
            {
                var modifier = tryParseModifier(hasStaticModifier, permitConstAsModifier, stopOnStartOfClassStaticBlock);
                if (modifier == null)
                {
                    break;
                }
                if (modifier.Kind == Kind.StaticKeyword)
                {
                    hasStaticModifier = true;
                }
                list ??= rentNodeList();
                list.Add(modifier);
                if (hasTrailingDecorator)
                {
                    hasTrailingModifier = true;
                }
                else
                {
                    hasLeadingModifier = true;
                }
            }
        }
        if (list != null)
        {
            return newModifierList(CoreUtil.NewTextRange(pos, nodePos()), toArrayAndReturn(list));
        }
        return null;
    }

    internal Node parseDecorator()
    {
        var pos = nodePos();
        parseExpected(Kind.AtToken);
        var expression = doInContext(NodeFlags.DecoratorContext, true, static p => p.parseDecoratorExpression());
        return finishNode(factory.NewDecorator(expression), pos);
    }

    internal Node parseDecoratorExpression()
    {
        if (inAwaitContext() && token == Kind.AwaitKeyword)
        {
            // `@await` is disallowed in an [Await] context, but can cause parsing to go off the rails
            // This simply parses the missing identifier and moves on.
            var pos = nodePos();
            var awaitExpression = parseIdentifierWithDiagnostic(Diagnostics.Expression_expected, null);
            nextToken();
            var memberExpression = parseMemberExpressionRest(pos, awaitExpression /*allowOptionalChain*/, true);
            return parseCallExpressionRest(pos, memberExpression);
        }
        return parseLeftHandSideExpressionOrHigher();
    }

    internal Node tryParseModifier(bool hasSeenStaticModifier, bool permitConstAsModifier, bool stopOnStartOfClassStaticBlock)
    {
        var pos = nodePos();
        var kind = token;
        if (token == Kind.ConstKeyword && permitConstAsModifier)
        {
            // We need to ensure that any subsequent modifiers appear on the same line
            // so that when 'const' is a standalone declaration, we don't issue an error.
            if (!lookAhead(static p => p.nextTokenIsOnSameLineAndCanFollowModifier()))
            {
                return null;
            }
            else
            {
                nextToken();
            }
        }
        else if (stopOnStartOfClassStaticBlock && token == Kind.StaticKeyword && lookAhead(static p => p.nextTokenIsOpenBrace()))
        {
            return null;
        }
        else if (hasSeenStaticModifier && token == Kind.StaticKeyword)
        {
            return null;
        }
        else
        {
            if (!parseAnyContextualModifier())
            {
                return null;
            }
        }
        return finishNode(factory.NewModifier(kind), pos);
    }

    internal bool parseContextualModifier(Kind t)
    {
        var state = mark();
        if (token == t && nextTokenCanFollowModifier())
        {
            return true;
        }
        rewind(state);
        return false;
    }

    internal bool parseAnyContextualModifier()
    {
        var state = mark();
        if (IsModifierKind(token) && nextTokenCanFollowModifier())
        {
            return true;
        }
        rewind(state);
        return false;
    }

    internal bool nextTokenCanFollowModifier()
    {
        switch (token)
        {
            case Kind.ConstKeyword:
                // 'const' is only a modifier if followed by 'enum'.
                return nextToken() == Kind.EnumKeyword;
            case Kind.ExportKeyword:
                nextToken();
                if (token == Kind.DefaultKeyword)
                {
                    return lookAhead(static p => p.nextTokenCanFollowDefaultKeyword());
                }
                if (token == Kind.TypeKeyword)
                {
                    return lookAhead(static p => p.nextTokenCanFollowExportModifier());
                }
                return canFollowExportModifier();
            case Kind.DefaultKeyword:
                return nextTokenCanFollowDefaultKeyword();
            case Kind.StaticKeyword:
                nextToken();
                return canFollowModifier();
            case Kind.GetKeyword:
            case Kind.SetKeyword:
                nextToken();
                return canFollowGetOrSetKeyword();
            default:
                return nextTokenIsOnSameLineAndCanFollowModifier();
        }
    }

    internal bool nextTokenCanFollowDefaultKeyword()
    {
        switch (nextToken())
        {
            case Kind.ClassKeyword:
            case Kind.FunctionKeyword:
            case Kind.InterfaceKeyword:
            case Kind.AtToken:
                return true;
            case Kind.AbstractKeyword:
                return lookAhead(static p => p.nextTokenIsClassKeywordOnSameLine());
            case Kind.AsyncKeyword:
                return lookAhead(static p => p.nextTokenIsFunctionKeywordOnSameLine());
        }
        return false;
    }

    internal bool nextTokenIsIdentifierOrKeyword() => tokenIsIdentifierOrKeyword(nextToken());

    internal bool nextTokenIsIdentifierOrKeywordOrGreaterThan() => tokenIsIdentifierOrKeywordOrGreaterThan(nextToken());

    internal bool nextTokenIsIdentifierOrKeywordOnSameLine() => nextTokenIsIdentifierOrKeyword() && !hasPrecedingLineBreak();

    internal bool nextTokenIsIdentifierOrKeywordOrLiteralOnSameLine() =>
        (nextTokenIsIdentifierOrKeyword() || token == Kind.NumericLiteral || token == Kind.BigIntLiteral || token == Kind.StringLiteral) && !hasPrecedingLineBreak();

    internal bool nextTokenIsClassKeywordOnSameLine() => nextToken() == Kind.ClassKeyword && !hasPrecedingLineBreak();

    internal bool nextTokenIsFunctionKeywordOnSameLine() => nextToken() == Kind.FunctionKeyword && !hasPrecedingLineBreak();

    internal bool nextTokenCanFollowExportModifier()
    {
        nextToken();
        return canFollowExportModifier();
    }

    internal bool canFollowExportModifier() =>
        token == Kind.AtToken || token != Kind.AsteriskToken && token != Kind.AsKeyword && token != Kind.OpenBraceToken && canFollowModifier();

    internal bool canFollowModifier() =>
        token == Kind.OpenBracketToken || token == Kind.OpenBraceToken || token == Kind.AsteriskToken || token == Kind.DotDotDotToken || isLiteralPropertyName();

    internal bool canFollowGetOrSetKeyword() => token == Kind.OpenBracketToken || isLiteralPropertyName();

    internal bool nextTokenIsOnSameLineAndCanFollowModifier()
    {
        nextToken();
        if (hasPrecedingLineBreak())
        {
            return false;
        }
        return canFollowModifier();
    }

    internal bool nextTokenIsOpenBrace() => nextToken() == Kind.OpenBraceToken;
}

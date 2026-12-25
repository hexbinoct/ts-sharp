// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (lines 4918-5335: JSX, simple unary expressions)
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
    internal Node parseJsxElementOrSelfClosingElementOrFragment(bool inExpressionContext, int topInvalidNodePosition, Node openingTag, bool mustBeUnary)
    {
        var pos = nodePos();
        var opening = parseJsxOpeningOrSelfClosingElementOrOpeningFragment(inExpressionContext);
        Node result;
        switch (opening.Kind)
        {
            case Kind.JsxOpeningElement:
            {
                var children = parseJsxChildren(opening);
                Node closingElement;
                Node[] childNodes = children.Nodes;
                var lastChild = childNodes.Length > 0 ? childNodes[^1] : null;
                if (lastChild != null && lastChild.Kind == Kind.JsxElement &&
                    !TagNamesAreEquivalent(lastChild.AsJsxElement().OpeningElement.TagName(), lastChild.AsJsxElement().ClosingElement.TagName()) &&
                    TagNamesAreEquivalent(opening.TagName(), lastChild.AsJsxElement().ClosingElement.TagName()))
                {
                    // when an unclosed JsxOpeningElement incorrectly parses its parent's JsxClosingElement,
                    // restructure (<div>(...<span>...</div>)) --> (<div>(...<span>...</>)</div>)
                    // (no need to error; the parent will error)
                    var end = lastChild.Children().End();
                    var missingIdentifier = finishNodeWithEnd(newIdentifier(""), end, end);
                    var newClosingElement = finishNodeWithEnd(factory.NewJsxClosingElement(missingIdentifier), end, end);
                    var newLast = finishNodeWithEnd(
                        factory.NewJsxElement(lastChild.AsJsxElement().OpeningElement, lastChild.Children(), newClosingElement),
                        lastChild.AsJsxElement().OpeningElement.Pos(),
                        end);
                    // force reset parent pointers from discarded parse result
                    if (lastChild.AsJsxElement().OpeningElement != null)
                    {
                        lastChild.AsJsxElement().OpeningElement.Parent = newLast;
                    }
                    if (lastChild.Children() != null)
                    {
                        foreach (var c in lastChild.Children().Nodes)
                        {
                            c.Parent = newLast;
                        }
                    }
                    newClosingElement.Parent = newLast;
                    // Go: append(children.Nodes[0:len-1], newLast) reuses the backing array in place.
                    childNodes[^1] = newLast;
                    children = newNodeList(CoreUtil.NewTextRange(children.Pos(), newLast.End()), childNodes);
                    closingElement = lastChild.AsJsxElement().ClosingElement;
                }
                else
                {
                    closingElement = parseJsxClosingElement(opening, inExpressionContext);
                    if (!TagNamesAreEquivalent(opening.TagName(), closingElement.TagName()))
                    {
                        if (openingTag != null && IsJsxOpeningElement(openingTag) && TagNamesAreEquivalent(closingElement.TagName(), openingTag.TagName()))
                        {
                            // opening incorrectly matched with its parent's closing -- put error on opening
                            parseErrorAtRange(opening.TagName().Loc, Diagnostics.JSX_element_0_has_no_corresponding_closing_tag, ScannerUtil.GetTextOfNodeFromSourceText(sourceText, opening.TagName(), false /*includeTrivia*/));
                        }
                        else
                        {
                            // other opening/closing mismatches -- put error on closing
                            parseErrorAtRange(closingElement.TagName().Loc, Diagnostics.Expected_corresponding_JSX_closing_tag_for_0, ScannerUtil.GetTextOfNodeFromSourceText(sourceText, opening.TagName(), false /*includeTrivia*/));
                        }
                    }
                }
                result = finishNode(factory.NewJsxElement(opening, children, closingElement), pos);
                closingElement.Parent = result; // force reset parent pointers from possibly discarded parse result
                break;
            }
            case Kind.JsxOpeningFragment:
            {
                var children = parseJsxChildren(opening);
                result = finishNode(factory.NewJsxFragment(opening, children, parseJsxClosingFragment(inExpressionContext)), pos);
                break;
            }
            case Kind.JsxSelfClosingElement:
                // Nothing else to do for self-closing elements
                result = opening;
                break;
            default:
                throw new InvalidOperationException("Unhandled case in parseJsxElementOrSelfClosingElementOrFragment");
        }
        // If the user writes the invalid code '<div></div><div></div>' in an expression context (i.e. not wrapped in
        // an enclosing tag), we'll naively try to parse   ^ this as a 'less than' operator and the remainder of the tag
        // as garbage, which will cause the formatter to badly mangle the JSX. Perform a speculative parse of a JSX
        // element if we see a < token so that we can wrap it in a synthetic binary expression so the formatter
        // does less damage and we can report a better error.
        // Since JSX elements are invalid < operands anyway, this lookahead parse will only occur in error scenarios
        // of one sort or another.
        // If we are in a unary context, we can't do this recovery; the binary expression we return here is not
        // a valid UnaryExpression and will cause problems later.
        if (!mustBeUnary && inExpressionContext && token == Kind.LessThanToken)
        {
            var topBadPos = topInvalidNodePosition;
            if (topBadPos < 0)
            {
                topBadPos = result.Pos();
            }
            var invalidElement = parseJsxElementOrSelfClosingElementOrFragment(true /*inExpressionContext*/, topBadPos, null, false);
            var operatorToken = factory.NewToken(Kind.CommaToken);
            operatorToken.Loc = CoreUtil.NewTextRange(invalidElement.Pos(), invalidElement.Pos());
            parseErrorAt(ScannerUtil.SkipTrivia(sourceText, topBadPos), invalidElement.End(), Diagnostics.JSX_expressions_must_have_one_parent_element);
            result = finishNode(factory.NewBinaryExpression(null /*modifiers*/, result, null /*typeNode*/, operatorToken, invalidElement), pos);
        }
        return result;
    }

    internal NodeList parseJsxChildren(Node openingTag)
    {
        var pos = nodePos();
        var saveParsingContexts = parsingContexts;
        parsingContexts |= 1 << (int)ParsingContext.JsxChildren;
        var list = rentNodeList();
        while (true)
        {
            var currentToken = scanner.ReScanJsxToken(true /*allowMultilineJsxText*/);
            var child = parseJsxChild(openingTag, currentToken);
            if (child == null)
            {
                break;
            }
            list.Add(child);
            if (IsJsxOpeningElement(openingTag) && child.Kind == Kind.JsxElement &&
                !TagNamesAreEquivalent(child.AsJsxElement().OpeningElement.TagName(), child.AsJsxElement().ClosingElement.TagName()) &&
                TagNamesAreEquivalent(openingTag.TagName(), child.AsJsxElement().ClosingElement.TagName()))
            {
                // stop after parsing a mismatched child like <div>...(<span></div>) in order to reattach the </div> higher
                break;
            }
        }
        parsingContexts = saveParsingContexts;
        return newNodeList(CoreUtil.NewTextRange(pos, nodePos()), toArrayAndReturn(list));
    }

    internal Node parseJsxChild(Node openingTag, Kind t)
    {
        switch (t)
        {
            case Kind.EndOfFile:
                // If we hit EOF, issue the error at the tag that lacks the closing element
                // rather than at the end of the file (which is useless)
                if (IsJsxOpeningFragment(openingTag))
                {
                    parseErrorAtRange(openingTag.Loc, Diagnostics.JSX_fragment_has_no_corresponding_closing_tag);
                }
                else
                {
                    // We want the error span to cover only 'Foo.Bar' in < Foo.Bar >
                    // or to cover only 'Foo' in < Foo >
                    var tag = openingTag.TagName();
                    var start = Math.Min(ScannerUtil.SkipTrivia(sourceText, tag.Pos()), tag.End());
                    parseErrorAt(start, tag.End(), Diagnostics.JSX_element_0_has_no_corresponding_closing_tag,
                        ScannerUtil.GetTextOfNodeFromSourceText(sourceText, openingTag.TagName(), false /*includeTrivia*/));
                }
                return null;
            case Kind.LessThanSlashToken:
            case Kind.ConflictMarkerTrivia:
                return null;
            case Kind.JsxText:
            case Kind.JsxTextAllWhiteSpaces:
                return parseJsxText();
            case Kind.OpenBraceToken:
                return parseJsxExpression(false /*inExpressionContext*/);
            case Kind.LessThanToken:
                return parseJsxElementOrSelfClosingElementOrFragment(false /*inExpressionContext*/, -1 /*topInvalidNodePosition*/, openingTag, false);
        }
        throw new InvalidOperationException("Unhandled case in parseJsxChild");
    }

    internal Node parseJsxText()
    {
        var pos = nodePos();
        var result = factory.NewJsxText(scanner.TokenValue(), token == Kind.JsxTextAllWhiteSpaces);
        scanJsxText();
        return finishNode(result, pos);
    }

    internal Node parseJsxExpression(bool inExpressionContext)
    {
        var pos = nodePos();
        if (!parseExpected(Kind.OpenBraceToken))
        {
            return null;
        }
        Node dotDotDotToken = null;
        Node expression = null;
        if (token != Kind.CloseBraceToken)
        {
            if (!inExpressionContext)
            {
                dotDotDotToken = parseOptionalToken(Kind.DotDotDotToken);
            }
            // Only an AssignmentExpression is valid here per the JSX spec,
            // but we can unambiguously parse a comma sequence and provide
            // a better error message in grammar checking.
            expression = parseExpression();
        }
        if (inExpressionContext)
        {
            parseExpected(Kind.CloseBraceToken);
        }
        else if (parseExpectedWithoutAdvancing(Kind.CloseBraceToken))
        {
            scanJsxText();
        }
        return finishNode(factory.NewJsxExpression(dotDotDotToken, expression), pos);
    }

    internal Kind scanJsxText()
    {
        token = scanner.ScanJsxToken();
        return token;
    }

    internal Kind scanJsxIdentifier()
    {
        token = scanner.ScanJsxIdentifier();
        return token;
    }

    internal Kind scanJsxAttributeValue()
    {
        token = scanner.ScanJsxAttributeValue();
        return token;
    }

    internal Node parseJsxClosingElement(Node open, bool inExpressionContext)
    {
        var pos = nodePos();
        parseExpected(Kind.LessThanSlashToken);
        var tagName = parseJsxElementName();
        if (parseExpectedWithDiagnostic(Kind.GreaterThanToken, null /*diagnosticMessage*/, false /*shouldAdvance*/))
        {
            // manually advance the scanner in order to look for jsx text inside jsx
            if (inExpressionContext || !TagNamesAreEquivalent(open.TagName(), tagName))
            {
                nextToken();
            }
            else
            {
                scanJsxText();
            }
        }
        return finishNode(factory.NewJsxClosingElement(tagName), pos);
    }

    internal Node parseJsxOpeningOrSelfClosingElementOrOpeningFragment(bool inExpressionContext)
    {
        var pos = nodePos();
        parseExpected(Kind.LessThanToken);
        if (token == Kind.GreaterThanToken)
        {
            // See below for explanation of scanJsxText
            scanJsxText();
            return finishNode(factory.NewJsxOpeningFragment(), pos);
        }
        var tagName = parseJsxElementName();
        NodeList typeArguments = null;
        if ((contextFlags & NodeFlags.JavaScriptFile) == 0)
        {
            typeArguments = parseTypeArguments();
        }
        var attributes = parseJsxAttributes();
        Node result;
        if (token == Kind.GreaterThanToken)
        {
            // Closing tag, so scan the immediately-following text with the JSX scanning instead
            // of regular scanning to avoid treating illegal characters (e.g. '#') as immediate
            // scanning errors
            scanJsxText();
            result = factory.NewJsxOpeningElement(tagName, typeArguments, attributes);
        }
        else
        {
            parseExpected(Kind.SlashToken);
            if (parseExpectedWithoutAdvancing(Kind.GreaterThanToken))
            {
                if (inExpressionContext)
                {
                    nextToken();
                }
                else
                {
                    scanJsxText();
                }
            }
            result = factory.NewJsxSelfClosingElement(tagName, typeArguments, attributes);
        }
        return finishNode(result, pos);
    }

    internal Node parseJsxElementName()
    {
        var pos = nodePos();
        // JsxElement can have name in the form of
        //      propertyAccessExpression
        //      primaryExpression in the form of an identifier and "this" keyword
        // We can't just simply use parseLeftHandSideExpressionOrHigher because then we will start consider class,function etc as a keyword
        // We only want to consider "this" as a primaryExpression
        var initialExpression = parseJsxTagName();
        if (IsJsxNamespacedName(initialExpression))
        {
            return initialExpression; // `a:b.c` is invalid syntax, don't even look for the `.` if we parse `a:b`, and let `parseAttribute` report "unexpected :" instead.
        }
        var expression = initialExpression;
        while (parseOptional(Kind.DotToken))
        {
            expression = finishNode(factory.NewPropertyAccessExpression(expression, null, parseRightSideOfDot(true /*allowIdentifierNames*/, false /*allowPrivateIdentifiers*/, false /*allowUnicodeEscapeSequenceInIdentifierName*/), NodeFlags.None), pos);
        }
        return expression;
    }

    internal Node parseJsxTagName()
    {
        var pos = nodePos();
        scanJsxIdentifier();
        var isThis = token == Kind.ThisKeyword;
        var tagName = parseJsxIdentifierName();
        if (parseOptional(Kind.ColonToken))
        {
            scanJsxIdentifier();
            return finishNode(factory.NewJsxNamespacedName(tagName, parseJsxIdentifierName()), pos);
        }
        if (isThis)
        {
            var result = factory.NewKeywordExpression(Kind.ThisKeyword);
            return finishNode(result, pos);
        }
        return tagName;
    }

    internal Node parseJsxIdentifierName()
    {
        if (token == Kind.PrivateIdentifier)
        {
            // '#' is not a valid JSX identifier character. Consume the private identifier and produce a missing
            // identifier, as parseRightSideOfDot does for `<a.#b />`.
            parseErrorAtCurrentToken(Diagnostics.Identifier_expected);
            nextToken();
            return createMissingIdentifier();
        }
        return parseIdentifierNameErrorOnUnicodeEscapeSequence();
    }

    internal Node parseJsxAttributes()
    {
        var pos = nodePos();
        return finishNode(factory.NewJsxAttributes(parseList(ParsingContext.JsxAttributes, static p => p.parseJsxAttribute())), pos);
    }

    internal Node parseJsxAttribute()
    {
        if (token == Kind.OpenBraceToken)
        {
            return parseJsxSpreadAttribute();
        }
        var pos = nodePos();
        var name = parseJsxAttributeName();
        return finishNode(factory.NewJsxAttribute(name, parseJsxAttributeValue()), pos);
    }

    internal Node parseJsxSpreadAttribute()
    {
        var pos = nodePos();
        parseExpected(Kind.OpenBraceToken);
        parseExpected(Kind.DotDotDotToken);
        var expression = parseExpression();
        parseExpected(Kind.CloseBraceToken);
        return finishNode(factory.NewJsxSpreadAttribute(expression), pos);
    }

    internal Node parseJsxAttributeName()
    {
        var pos = nodePos();
        scanJsxIdentifier();
        var attrName = parseJsxIdentifierName();
        if (parseOptional(Kind.ColonToken))
        {
            scanJsxIdentifier();
            return finishNode(factory.NewJsxNamespacedName(attrName, parseJsxIdentifierName()), pos);
        }
        return attrName;
    }

    internal Node parseJsxAttributeValue()
    {
        if (token == Kind.EqualsToken)
        {
            if (scanJsxAttributeValue() == Kind.StringLiteral)
            {
                return parseLiteralExpression();
            }
            if (token == Kind.OpenBraceToken)
            {
                return parseJsxExpression(true /*inExpressionContext*/);
            }
            if (token == Kind.LessThanToken)
            {
                // An attribute value must be a single JsxAttributeValue, so don't allow the sibling-element
                // recovery to wrap it in a synthetic binary expression.
                return parseJsxElementOrSelfClosingElementOrFragment(true /*inExpressionContext*/, -1 /*topInvalidNodePosition*/, null /*openingTag*/, true /*mustBeUnary*/);
            }
            parseErrorAtCurrentToken(Diagnostics.X_or_JSX_element_expected);
        }
        return null;
    }

    internal Node parseJsxClosingFragment(bool inExpressionContext)
    {
        var pos = nodePos();
        parseExpected(Kind.LessThanSlashToken);
        if (parseExpectedWithDiagnostic(Kind.GreaterThanToken, Diagnostics.Expected_corresponding_closing_tag_for_JSX_fragment, false /*shouldAdvance*/))
        {
            // manually advance the scanner in order to look for jsx text inside jsx
            if (inExpressionContext)
            {
                nextToken();
            }
            else
            {
                scanJsxText();
            }
        }
        return finishNode(factory.NewJsxClosingFragment(), pos);
    }

    internal Node parseSimpleUnaryExpression()
    {
        switch (token)
        {
            case Kind.PlusToken:
            case Kind.MinusToken:
            case Kind.TildeToken:
            case Kind.ExclamationToken:
                return parsePrefixUnaryExpression();
            case Kind.DeleteKeyword:
                return parseDeleteExpression();
            case Kind.TypeOfKeyword:
                return parseTypeOfExpression();
            case Kind.VoidKeyword:
                return parseVoidExpression();
            case Kind.LessThanToken:
                // Just like in parseUpdateExpression, we need to avoid parsing type assertions when
                // in JSX and we see an expression like "+ <foo> bar".
                if (languageVariant == LanguageVariant.JSX)
                {
                    return parseJsxElementOrSelfClosingElementOrFragment(true /*inExpressionContext*/, -1 /*topInvalidNodePosition*/, null /*openingTag*/, true /*mustBeUnary*/);
                }
                // This is modified UnaryExpression grammar in TypeScript
                //  UnaryExpression (modified):
                //      < type > UnaryExpression
                return parseTypeAssertion();
            case Kind.AwaitKeyword:
                if (isAwaitExpression())
                {
                    return parseAwaitExpression();
                }
                goto default;
            default:
                return parseUpdateExpression();
        }
    }

    internal Node parsePrefixUnaryExpression()
    {
        var pos = nodePos();
        var @operator = token;
        nextToken();
        return finishNode(factory.NewPrefixUnaryExpression(@operator, parseSimpleUnaryExpression()), pos);
    }

    internal Node parseDeleteExpression()
    {
        var pos = nodePos();
        nextToken();
        return finishNode(factory.NewDeleteExpression(parseSimpleUnaryExpression()), pos);
    }

    internal Node parseTypeOfExpression()
    {
        var pos = nodePos();
        nextToken();
        return finishNode(factory.NewTypeOfExpression(parseSimpleUnaryExpression()), pos);
    }

    internal Node parseVoidExpression()
    {
        var pos = nodePos();
        nextToken();
        return finishNode(factory.NewVoidExpression(parseSimpleUnaryExpression()), pos);
    }

    internal bool isAwaitExpression()
    {
        if (token == Kind.AwaitKeyword)
        {
            if (inAwaitContext())
            {
                return true;
            }
            // here we are using similar heuristics as 'isYieldExpression'
            return lookAhead(static p => p.nextTokenIsIdentifierOrKeywordOrLiteralOnSameLine());
        }
        return false;
    }

    internal Node parseAwaitExpression()
    {
        var pos = nodePos();
        nextToken();
        return finishNode(factory.NewAwaitExpression(parseSimpleUnaryExpression()), pos);
    }

    internal Node parseTypeAssertion()
    {
        Debug.Assert(languageVariant != LanguageVariant.JSX, "Type assertions should never be parsed in JSX; they should be parsed as comparisons or JSX elements/fragments.");
        var pos = nodePos();
        parseExpected(Kind.LessThanToken);
        var typeNode = parseType();
        parseExpected(Kind.GreaterThanToken);
        var expression = parseSimpleUnaryExpression();
        return finishNode(factory.NewTypeAssertion(typeNode, expression), pos);
    }
}

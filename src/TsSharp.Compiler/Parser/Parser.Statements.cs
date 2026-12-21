// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (lines 1122-2736: statements and declarations)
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
    internal Node parseStatement()
    {
        switch (token)
        {
            case Kind.SemicolonToken:
                return parseEmptyStatement();
            case Kind.OpenBraceToken:
                return parseBlock(false /*ignoreMissingOpenBrace*/, null);
            case Kind.VarKeyword:
                return parseVariableStatement(nodePos(), jsdocScannerInfo(), null /*modifiers*/);
            case Kind.LetKeyword:
                if (isLetDeclaration())
                {
                    return parseVariableStatement(nodePos(), jsdocScannerInfo(), null /*modifiers*/);
                }
                break;
            case Kind.AwaitKeyword:
                if (isAwaitUsingDeclaration())
                {
                    return parseVariableStatement(nodePos(), jsdocScannerInfo(), null /*modifiers*/);
                }
                break;
            case Kind.UsingKeyword:
                if (isUsingDeclaration())
                {
                    return parseVariableStatement(nodePos(), jsdocScannerInfo(), null /*modifiers*/);
                }
                break;
            case Kind.FunctionKeyword:
                return parseFunctionDeclaration(nodePos(), jsdocScannerInfo(), null /*modifiers*/);
            case Kind.ClassKeyword:
                return parseClassDeclaration(nodePos(), jsdocScannerInfo(), null /*modifiers*/);
            case Kind.IfKeyword:
                return parseIfStatement();
            case Kind.DoKeyword:
                return parseDoStatement();
            case Kind.WhileKeyword:
                return parseWhileStatement();
            case Kind.ForKeyword:
                return parseForOrForInOrForOfStatement();
            case Kind.ContinueKeyword:
                return parseContinueStatement();
            case Kind.BreakKeyword:
                return parseBreakStatement();
            case Kind.ReturnKeyword:
                return parseReturnStatement();
            case Kind.WithKeyword:
                return parseWithStatement();
            case Kind.SwitchKeyword:
                return parseSwitchStatement();
            case Kind.ThrowKeyword:
                return parseThrowStatement();
            case Kind.TryKeyword:
            case Kind.CatchKeyword:
            case Kind.FinallyKeyword:
                return parseTryStatement();
            case Kind.DebuggerKeyword:
                return parseDebuggerStatement();
            case Kind.AtToken:
                return parseDeclaration();
            case Kind.AsyncKeyword:
            case Kind.InterfaceKeyword:
            case Kind.TypeKeyword:
            case Kind.ModuleKeyword:
            case Kind.NamespaceKeyword:
            case Kind.DeclareKeyword:
            case Kind.ConstKeyword:
            case Kind.EnumKeyword:
            case Kind.ExportKeyword:
            case Kind.ImportKeyword:
            case Kind.PrivateKeyword:
            case Kind.ProtectedKeyword:
            case Kind.PublicKeyword:
            case Kind.AbstractKeyword:
            case Kind.AccessorKeyword:
            case Kind.StaticKeyword:
            case Kind.ReadonlyKeyword:
            case Kind.GlobalKeyword:
                if (isStartOfDeclaration())
                {
                    return parseDeclaration();
                }
                break;
        }
        return parseExpressionOrLabeledStatement();
    }

    internal Node parseDeclaration()
    {
        // `parseListElement` attempted to get the reused node at this position,
        // but the ambient context flag was not yet set, so the node appeared
        // not reusable in that context.
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var modifiers = parseModifiersEx(true /*allowDecorators*/, false /*permitConstAsModifier*/, false /*stopOnStartOfClassStaticBlock*/);
        var isAmbient = modifiers != null && CoreUtil.Some<Node>(modifiers.Nodes, isDeclareModifier);
        if (isAmbient)
        {
            // !!! incremental parsing
            foreach (var m in modifiers.Nodes)
            {
                m.Flags |= NodeFlags.Ambient;
            }
            var saveContextFlags = contextFlags;
            setContextFlags(NodeFlags.Ambient, true);
            var result = parseDeclarationWorker(pos, jsdoc, modifiers);
            contextFlags = saveContextFlags;
            return result;
        }
        else
        {
            return parseDeclarationWorker(pos, jsdoc, modifiers);
        }
    }

    internal Node parseDeclarationWorker(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        switch (token)
        {
            case Kind.VarKeyword:
            case Kind.LetKeyword:
            case Kind.ConstKeyword:
            case Kind.UsingKeyword:
                return parseVariableStatement(pos, jsdoc, modifiers);
            case Kind.AwaitKeyword:
                if (isAwaitUsingDeclaration())
                {
                    return parseVariableStatement(pos, jsdoc, modifiers);
                }
                break;
            case Kind.FunctionKeyword:
                return parseFunctionDeclaration(pos, jsdoc, modifiers);
            case Kind.ClassKeyword:
                return parseClassDeclaration(pos, jsdoc, modifiers);
            case Kind.InterfaceKeyword:
                return parseInterfaceDeclaration(pos, jsdoc, modifiers);
            case Kind.TypeKeyword:
                return parseTypeAliasDeclaration(pos, jsdoc, modifiers);
            case Kind.EnumKeyword:
                return parseEnumDeclaration(pos, jsdoc, modifiers);
            case Kind.GlobalKeyword:
            case Kind.ModuleKeyword:
            case Kind.NamespaceKeyword:
                return parseModuleDeclaration(pos, jsdoc, modifiers);
            case Kind.ImportKeyword:
                return parseImportDeclarationOrImportEqualsDeclaration(pos, jsdoc, modifiers);
            case Kind.ExportKeyword:
                nextToken();
                switch (token)
                {
                    case Kind.DefaultKeyword:
                    case Kind.EqualsToken:
                        return parseExportAssignment(pos, jsdoc, modifiers);
                    case Kind.AsKeyword:
                        return parseNamespaceExportDeclaration(pos, jsdoc, modifiers);
                    default:
                        return parseExportDeclaration(pos, jsdoc, modifiers);
                }
        }
        if (modifiers != null)
        {
            // We reached this point because we encountered decorators and/or modifiers and assumed a declaration
            // would follow. For recovery and error reporting purposes, return an incomplete declaration.
            parseErrorAt(nodePos(), nodePos(), Diagnostics.Declaration_expected);
            return finishNode(factory.NewMissingDeclaration(modifiers), pos);
        }
        throw new InvalidOperationException("Unhandled case in parseDeclarationWorker");
    }

    internal static bool isDeclareModifier(Node modifier) => modifier.Kind == Kind.DeclareKeyword;

    internal bool isLetDeclaration()
    {
        // In ES6 'let' always starts a lexical declaration if followed by an identifier or {
        // or [.
        return lookAhead(static p => p.nextTokenIsBindingIdentifierOrStartOfDestructuring());
    }

    internal bool nextTokenIsBindingIdentifierOrStartOfDestructuring()
    {
        nextToken();
        return isBindingIdentifier() || token == Kind.OpenBraceToken || token == Kind.OpenBracketToken;
    }

    internal Node parseBlock(bool ignoreMissingOpenBrace, Message diagnosticMessage)
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var openBracePosition = scanner.TokenStart();
        var openBraceParsed = parseExpectedWithDiagnostic(Kind.OpenBraceToken, diagnosticMessage, true /*shouldAdvance*/);
        var multiline = false;
        if (openBraceParsed || ignoreMissingOpenBrace)
        {
            multiline = hasPrecedingLineBreak();
            var statements = parseList(ParsingContext.BlockStatements, s_parseStatement);
            parseExpectedMatchingBrackets(Kind.OpenBraceToken, Kind.CloseBraceToken, openBraceParsed, openBracePosition);
            var result = finishNode(factory.NewBlock(statements, multiline), pos);
            withJSDoc(result, jsdoc);
            if (token == Kind.EqualsToken)
            {
                parseErrorAtCurrentToken(Diagnostics.Declaration_or_statement_expected_This_follows_a_block_of_statements_so_if_you_intended_to_write_a_destructuring_assignment_you_might_need_to_wrap_the_whole_assignment_in_parentheses);
                nextToken();
            }
            return result;
        }
        var missing = finishNode(factory.NewBlock(createMissingList(), multiline), pos);
        withJSDoc(missing, jsdoc);
        return missing;
    }

    internal static readonly Func<Parser, Node> s_parseStatement = static p => p.parseStatement();

    internal Node parseEmptyStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.SemicolonToken);
        var result = finishNode(factory.NewEmptyStatement(), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseIfStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.IfKeyword);
        var openParenPosition = scanner.TokenStart();
        var openParenParsed = parseExpected(Kind.OpenParenToken);
        var expression = parseExpressionAllowIn();
        parseExpectedMatchingBrackets(Kind.OpenParenToken, Kind.CloseParenToken, openParenParsed, openParenPosition);
        var thenStatement = parseStatement();
        Node elseStatement = null;
        if (parseOptional(Kind.ElseKeyword))
        {
            elseStatement = parseStatement();
        }
        var result = finishNode(factory.NewIfStatement(expression, thenStatement, elseStatement), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseDoStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.DoKeyword);
        var statement = parseStatement();
        parseExpected(Kind.WhileKeyword);
        var openParenPosition = scanner.TokenStart();
        var openParenParsed = parseExpected(Kind.OpenParenToken);
        var expression = parseExpressionAllowIn();
        parseExpectedMatchingBrackets(Kind.OpenParenToken, Kind.CloseParenToken, openParenParsed, openParenPosition);
        // From: https://mail.mozilla.org/pipermail/es-discuss/2011-August/016188.html
        // 157 min --- All allen at wirfs-brock.com CONF --- "do{;}while(false)false" prohibited in
        // spec but allowed in consensus reality. Approved -- this is the de-facto standard whereby
        //  do;while(0)x will have a semicolon inserted before x.
        parseOptional(Kind.SemicolonToken);
        var result = finishNode(factory.NewDoStatement(statement, expression), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseWhileStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.WhileKeyword);
        var openParenPosition = scanner.TokenStart();
        var openParenParsed = parseExpected(Kind.OpenParenToken);
        var expression = parseExpressionAllowIn();
        parseExpectedMatchingBrackets(Kind.OpenParenToken, Kind.CloseParenToken, openParenParsed, openParenPosition);
        var statement = parseStatement();
        var result = finishNode(factory.NewWhileStatement(expression, statement), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseForOrForInOrForOfStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.ForKeyword);
        var awaitToken = parseOptionalToken(Kind.AwaitKeyword);
        parseExpected(Kind.OpenParenToken);
        Node initializer = null;
        if (token != Kind.SemicolonToken)
        {
            if (token == Kind.VarKeyword || token == Kind.LetKeyword || token == Kind.ConstKeyword ||
                token == Kind.UsingKeyword && lookAhead(static p => p.nextTokenIsBindingIdentifierOrStartOfDestructuringOnSameLineDisallowOf()) ||
                // this one is meant to allow of
                token == Kind.AwaitKeyword && lookAhead(static p => p.nextIsUsingKeywordThenBindingIdentifierOrStartOfObjectDestructuringOnSameLine()))
            {
                initializer = parseVariableDeclarationList(true /*inForStatementInitializer*/);
            }
            else
            {
                initializer = doInContext(NodeFlags.DisallowInContext, true, s_parseExpression);
            }
        }
        Node result;
        if (awaitToken != null && parseExpected(Kind.OfKeyword) || awaitToken == null && parseOptional(Kind.OfKeyword))
        {
            var expression = doInContext(NodeFlags.DisallowInContext, false, s_parseAssignmentExpressionOrHigher);
            parseExpected(Kind.CloseParenToken);
            result = factory.NewForInOrOfStatement(Kind.ForOfStatement, awaitToken, initializer, expression, parseStatement());
        }
        else if (parseOptional(Kind.InKeyword))
        {
            var expression = parseExpressionAllowIn();
            parseExpected(Kind.CloseParenToken);
            result = factory.NewForInOrOfStatement(Kind.ForInStatement, null /*awaitToken*/, initializer, expression, parseStatement());
        }
        else
        {
            parseExpected(Kind.SemicolonToken);
            Node condition = null;
            if (token != Kind.SemicolonToken && token != Kind.CloseParenToken)
            {
                condition = parseExpressionAllowIn();
            }
            parseExpected(Kind.SemicolonToken);
            Node incrementor = null;
            if (token != Kind.CloseParenToken)
            {
                incrementor = parseExpressionAllowIn();
            }
            parseExpected(Kind.CloseParenToken);
            result = factory.NewForStatement(initializer, condition, incrementor, parseStatement());
        }
        finishNode(result, pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseBreakStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.BreakKeyword);
        var label = parseIdentifierUnlessAtSemicolon();
        parseSemicolon();
        var result = finishNode(factory.NewBreakStatement(label), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseContinueStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.ContinueKeyword);
        var label = parseIdentifierUnlessAtSemicolon();
        parseSemicolon();
        var result = finishNode(factory.NewContinueStatement(label), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseIdentifierUnlessAtSemicolon()
    {
        if (!canParseSemicolon())
        {
            return parseIdentifier();
        }
        return null;
    }

    internal Node parseReturnStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.ReturnKeyword);
        Node expression = null;
        if (!canParseSemicolon())
        {
            expression = parseExpressionAllowIn();
        }
        parseSemicolon();
        var result = finishNode(factory.NewReturnStatement(expression), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseWithStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.WithKeyword);
        var openParenPosition = scanner.TokenStart();
        var openParenParsed = parseExpected(Kind.OpenParenToken);
        var expression = parseExpressionAllowIn();
        parseExpectedMatchingBrackets(Kind.OpenParenToken, Kind.CloseParenToken, openParenParsed, openParenPosition);
        var statement = doInContext(NodeFlags.InWithStatement, true, s_parseStatement);
        var result = finishNode(factory.NewWithStatement(expression, statement), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseCaseClause()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.CaseKeyword);
        var expression = parseExpressionAllowIn();
        parseExpected(Kind.ColonToken);
        var statements = parseList(ParsingContext.SwitchClauseStatements, s_parseStatement);
        var result = finishNode(factory.NewCaseClause(expression, statements), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseDefaultClause()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.DefaultKeyword);
        parseExpected(Kind.ColonToken);
        var statements = parseList(ParsingContext.SwitchClauseStatements, s_parseStatement);
        var result = finishNode(factory.NewDefaultClause(statements), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseCaseOrDefaultClause()
    {
        if (token == Kind.CaseKeyword)
        {
            return parseCaseClause();
        }
        return parseDefaultClause();
    }

    internal Node parseCaseBlock()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.OpenBraceToken);
        var clauses = parseList(ParsingContext.SwitchClauses, static p => p.parseCaseOrDefaultClause());
        parseExpected(Kind.CloseBraceToken);
        var result = finishNode(factory.NewCaseBlock(clauses), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseSwitchStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.SwitchKeyword);
        parseExpected(Kind.OpenParenToken);
        var expression = parseExpressionAllowIn();
        parseExpected(Kind.CloseParenToken);
        var caseBlock = parseCaseBlock();
        var result = finishNode(factory.NewSwitchStatement(expression, caseBlock), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseThrowStatement()
    {
        // ThrowStatement[Yield] :
        //      throw [no LineTerminator here]Expression[In, ?Yield];
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.ThrowKeyword);
        // Because of automatic semicolon insertion, we need to report error if this
        // throw could be terminated with a semicolon.  Note: we can't call 'parseExpression'
        // directly as that might consume an expression on the following line.
        // Instead, we create a "missing" identifier, but don't report an error. The actual error
        // will be reported in the grammar walker.
        Node expression;
        if (!hasPrecedingLineBreak())
        {
            expression = parseExpressionAllowIn();
        }
        else
        {
            expression = createMissingIdentifier();
        }
        if (!tryParseSemicolon())
        {
            parseErrorForMissingSemicolonAfter(expression);
        }
        var result = finishNode(factory.NewThrowStatement(expression), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    // TODO: Review for error recovery
    internal Node parseTryStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.TryKeyword);
        var tryBlock = parseBlock(false /*ignoreMissingOpenBrace*/, null);
        Node catchClause = null;
        if (token == Kind.CatchKeyword)
        {
            catchClause = parseCatchClause();
        }
        // If we don't have a catch clause, then we must have a finally clause.  Try to parse
        // one out no matter what.
        Node finallyBlock = null;
        if (catchClause == null || token == Kind.FinallyKeyword)
        {
            parseExpectedWithDiagnostic(Kind.FinallyKeyword, Diagnostics.X_catch_or_finally_expected, true /*shouldAdvance*/);
            finallyBlock = parseBlock(false /*ignoreMissingOpenBrace*/, null);
        }
        var result = finishNode(factory.NewTryStatement(tryBlock, catchClause, finallyBlock), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseCatchClause()
    {
        var pos = nodePos();
        parseExpected(Kind.CatchKeyword);
        Node variableDeclaration = null;
        if (parseOptional(Kind.OpenParenToken))
        {
            variableDeclaration = parseVariableDeclaration();
            parseExpected(Kind.CloseParenToken);
        }
        var block = parseBlock(false /*ignoreMissingOpenBrace*/, null);
        var result = finishNode(factory.NewCatchClause(variableDeclaration, block), pos);
        return result;
    }

    internal Node parseDebuggerStatement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        parseExpected(Kind.DebuggerKeyword);
        parseSemicolon();
        var result = finishNode(factory.NewDebuggerStatement(), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseExpressionOrLabeledStatement()
    {
        // Avoiding having to do the lookahead for a labeled statement by just trying to parse
        // out an expression, seeing if it is identifier and then seeing if it is followed by
        // a colon.
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var hasParen = token == Kind.OpenParenToken;
        var expression = parseExpression();

        if (expression.Kind == Kind.Identifier && parseOptional(Kind.ColonToken))
        {
            var labeled = finishNode(factory.NewLabeledStatement(expression, parseStatement()), pos);
            withJSDoc(labeled, jsdoc);
            return labeled;
        }

        if (!tryParseSemicolon())
        {
            parseErrorForMissingSemicolonAfter(expression);
        }
        var result = finishNode(factory.NewExpressionStatement(expression), pos);
        if (hasParen)
        {
            jsdoc &= ~JsdocScannerInfo.HasJSDoc;
        }
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseVariableStatement(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var declarationList = parseVariableDeclarationList(false /*inForStatementInitializer*/);
        parseSemicolon();
        var result = finishNode(factory.NewVariableStatement(modifiers, declarationList), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal Node parseVariableDeclarationList(bool inForStatementInitializer)
    {
        var pos = nodePos();
        var flags = NodeFlags.None;
        switch (token)
        {
            case Kind.VarKeyword:
                flags = NodeFlags.None;
                break;
            case Kind.LetKeyword:
                flags = NodeFlags.Let;
                break;
            case Kind.ConstKeyword:
                flags = NodeFlags.Const;
                break;
            case Kind.UsingKeyword:
                flags = NodeFlags.Using;
                break;
            case Kind.AwaitKeyword:
                if (!isAwaitUsingDeclaration())
                {
                    break;
                }
                flags = NodeFlags.AwaitUsing;
                nextToken();
                break;
            default:
                throw new InvalidOperationException("Unhandled case in parseVariableDeclarationList");
        }
        nextToken();
        // The user may have written the following:
        //
        //    for (let of X) { }
        //
        // In this case, we want to parse an empty declaration list, and then parse 'of'
        // as a keyword. The reason this is not automatic is that 'of' is a valid identifier.
        // So we need to look ahead to determine if 'of' should be treated as a keyword in
        // this context.
        // The checker will then give an error that there is an empty declaration list.
        NodeList declarations;
        if (token == Kind.OfKeyword && lookAhead(static p => p.nextIsIdentifierAndCloseParen()))
        {
            declarations = createMissingList();
        }
        else
        {
            var saveContextFlags = contextFlags;
            setContextFlags(NodeFlags.DisallowInContext, inForStatementInitializer);
            declarations = parseDelimitedList(ParsingContext.VariableDeclarations, inForStatementInitializer ? static p => p.parseVariableDeclaration() : static p => p.parseVariableDeclarationAllowExclamation());
            contextFlags = saveContextFlags;
        }
        var result = finishNode(factory.NewVariableDeclarationList(declarations, flags), pos);
        return result;
    }

    internal bool nextIsIdentifierAndCloseParen() => nextTokenIsIdentifier() && nextToken() == Kind.CloseParenToken;

    internal bool nextTokenIsIdentifier()
    {
        nextToken();
        return isIdentifier();
    }

    internal Node parseVariableDeclaration() => parseVariableDeclarationWorker(false /*allowExclamation*/);

    internal Node parseVariableDeclarationAllowExclamation() => parseVariableDeclarationWorker(true /*allowExclamation*/);

    internal Node parseVariableDeclarationWorker(bool allowExclamation)
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var name = parseIdentifierOrPatternWithDiagnostic(Diagnostics.Private_identifiers_are_not_allowed_in_variable_declarations);
        Node exclamationToken = null;
        if (allowExclamation && name.Kind == Kind.Identifier && token == Kind.ExclamationToken && !hasPrecedingLineBreak())
        {
            exclamationToken = parseTokenNode();
        }
        var typeNode = parseTypeAnnotation();
        Node initializer = null;
        if (token != Kind.InKeyword && token != Kind.OfKeyword)
        {
            initializer = parseInitializer();
        }
        var result = finishNode(factory.NewVariableDeclaration(name, exclamationToken, typeNode, initializer), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal Node parseIdentifierOrPattern() => parseIdentifierOrPatternWithDiagnostic(null);

    internal Node parseIdentifierOrPatternWithDiagnostic(Message privateIdentifierDiagnosticMessage)
    {
        if (token == Kind.OpenBracketToken)
        {
            return parseArrayBindingPattern();
        }
        if (token == Kind.OpenBraceToken)
        {
            return parseObjectBindingPattern();
        }
        return parseBindingIdentifierWithDiagnostic(privateIdentifierDiagnosticMessage);
    }

    internal Node parseArrayBindingPattern()
    {
        var pos = nodePos();
        parseExpected(Kind.OpenBracketToken);
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.DisallowInContext, false);
        var elements = parseDelimitedList(ParsingContext.ArrayBindingElements, static p => p.parseArrayBindingElement());
        contextFlags = saveContextFlags;
        parseExpected(Kind.CloseBracketToken);
        return finishNode(factory.NewBindingPattern(Kind.ArrayBindingPattern, elements), pos);
    }

    internal Node parseArrayBindingElement()
    {
        var pos = nodePos();
        Node dotDotDotToken = null;
        Node name = null;
        Node initializer = null;
        if (token != Kind.CommaToken)
        {
            // These are all nil for a missing element
            dotDotDotToken = parseOptionalToken(Kind.DotDotDotToken);
            name = parseIdentifierOrPattern();
            initializer = parseInitializer();
        }
        return finishNode(factory.NewBindingElement(dotDotDotToken, null /*propertyName*/, name, initializer), pos);
    }

    internal Node parseObjectBindingPattern()
    {
        var pos = nodePos();
        parseExpected(Kind.OpenBraceToken);
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.DisallowInContext, false);
        var elements = parseDelimitedList(ParsingContext.ObjectBindingElements, static p => p.parseObjectBindingElement());
        contextFlags = saveContextFlags;
        parseExpected(Kind.CloseBraceToken);
        return finishNode(factory.NewBindingPattern(Kind.ObjectBindingPattern, elements), pos);
    }

    internal Node parseObjectBindingElement()
    {
        var pos = nodePos();
        var dotDotDotToken = parseOptionalToken(Kind.DotDotDotToken);
        var tokenIsIdentifier = isBindingIdentifier();
        var propertyName = parsePropertyName();
        Node name;
        if (tokenIsIdentifier && token != Kind.ColonToken)
        {
            name = propertyName;
            propertyName = null;
        }
        else
        {
            parseExpected(Kind.ColonToken);
            name = parseIdentifierOrPattern();
        }
        var initializer = parseInitializer();
        return finishNode(factory.NewBindingElement(dotDotDotToken, propertyName, name, initializer), pos);
    }

    internal Node parseInitializer()
    {
        if (parseOptional(Kind.EqualsToken))
        {
            return parseAssignmentExpressionOrHigher();
        }
        return null;
    }

    internal static readonly Func<Parser, Node> s_parseInitializer = static p => p.parseInitializer();

    internal Node parseTypeAnnotation()
    {
        if (parseOptional(Kind.ColonToken))
        {
            return parseType();
        }
        return null;
    }

    internal Node parseFunctionDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        parseExpected(Kind.FunctionKeyword);
        var asteriskToken = parseOptionalToken(Kind.AsteriskToken);
        // We don't parse the name here in await context, instead we will report a grammar error in the checker.
        Node name = null;
        if (modifiers == null || (modifiers.ModifierFlags & ModifierFlags.Default) == 0 || isBindingIdentifier())
        {
            name = parseBindingIdentifier();
        }
        var signatureFlags = (asteriskToken != null ? ParseFlags.Yield : ParseFlags.None) | (modifiers != null && (modifiers.ModifierFlags & ModifierFlags.Async) != 0 ? ParseFlags.Await : ParseFlags.None);
        var typeParameters = parseTypeParameters();
        var saveContextFlags = contextFlags;
        if (modifiers != null && (modifiers.ModifierFlags & ModifierFlags.Export) != 0)
        {
            setContextFlags(NodeFlags.AwaitContext, true);
        }
        var parameters = parseParameters(signatureFlags);
        var returnType = parseReturnType(Kind.ColonToken, false /*isType*/);
        var body = parseFunctionBlockOrSemicolon(signatureFlags, Diagnostics.X_or_expected);
        contextFlags = saveContextFlags;
        var result = finishNode(factory.NewFunctionDeclaration(modifiers, asteriskToken, name, typeParameters, parameters, returnType, null /*fullSignature*/, body), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal Node parseClassDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers) =>
        parseClassDeclarationOrExpression(pos, jsdoc, modifiers, Kind.ClassDeclaration);

    internal Node parseClassExpression() =>
        parseClassDeclarationOrExpression(nodePos(), jsdocScannerInfo(), null /*modifiers*/, Kind.ClassExpression);

    internal Node parseClassDeclarationOrExpression(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers, Kind kind)
    {
        var saveContextFlags = contextFlags;
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        parseExpected(Kind.ClassKeyword);
        // We don't parse the name here in await context, instead we will report a grammar error in the checker.
        var name = parseNameOfClassDeclarationOrExpression();
        var typeParameters = parseTypeParameters();
        if (modifiers != null &&
            (parsingContexts & (1 << (int)ParsingContext.SourceElements)) != 0 &&
            (parsingContexts & ((1 << (int)ParsingContext.BlockStatements) | (1 << (int)ParsingContext.SwitchClauseStatements))) == 0 &&
            CoreUtil.Some<Node>(modifiers.Nodes, isExportModifier))
        {
            setContextFlags(NodeFlags.AwaitContext, true /*value*/);
        }
        var heritageClauses = parseHeritageClauses(false /*isInterface*/);
        NodeList members;
        if (parseExpected(Kind.OpenBraceToken))
        {
            // ClassTail[Yield,Await] : (Modified) See 14.5
            //      ClassHeritage[?Yield,?Await]opt { ClassBody[?Yield,?Await]opt }
            members = parseList(ParsingContext.ClassMembers, static p => p.parseClassElement());
            parseExpected(Kind.CloseBraceToken);
        }
        else
        {
            members = createMissingList();
        }
        contextFlags = saveContextFlags;
        Node result;
        if (modifiers != null && (ModifiersToFlags(modifiers.Nodes) & ModifierFlags.Ambient) != 0)
        {
            statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        }
        if (kind == Kind.ClassDeclaration)
        {
            result = factory.NewClassDeclaration(modifiers, name, typeParameters, heritageClauses, members);
        }
        else
        {
            result = factory.NewClassExpression(modifiers, name, typeParameters, heritageClauses, members);
        }
        finishNode(result, pos);
        withJSDoc(result, jsdoc);
        if ((result.Flags & NodeFlags.JavaScriptFile) != 0)
        {
            checkJSSyntax(result);
            if (heritageClauses != null)
            {
                foreach (var clause in heritageClauses.Nodes)
                {
                    if (clause.AsHeritageClause().Token == Kind.ExtendsKeyword)
                    {
                        foreach (var expr in clause.AsHeritageClause().Types.Nodes)
                        {
                            checkJSSyntax(expr);
                        }
                    }
                }
            }
        }
        return result;
    }

    internal Node parseNameOfClassDeclarationOrExpression()
    {
        // implements is a future reserved word so
        // 'class implements' might mean either
        // - class expression with omitted name, 'implements' starts heritage clause
        // - class with name 'implements'
        // 'isImplementsClause' helps to disambiguate between these two cases
        if (isBindingIdentifier() && !isImplementsClause())
        {
            var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
            var id = createIdentifier(isBindingIdentifier());
            statementHasAwaitIdentifier = saveHasAwaitIdentifier;
            return id;
        }
        return null;
    }

    internal bool isImplementsClause() => token == Kind.ImplementsKeyword && lookAhead(static p => p.nextTokenIsIdentifierOrKeyword());

    internal static bool isExportModifier(Node modifier) => modifier.Kind == Kind.ExportKeyword;

    internal static bool isAsyncModifier(Node modifier) => modifier.Kind == Kind.AsyncKeyword;

    internal NodeList parseHeritageClauses(bool isInterface)
    {
        // ClassTail[Yield,Await] : (Modified) See 14.5
        //      ClassHeritage[?Yield,?Await]opt { ClassBody[?Yield,?Await]opt }
        if (isHeritageClause())
        {
            return parseList(ParsingContext.HeritageClauses, isInterface ? static p => p.parseHeritageClause(true) : static p => p.parseHeritageClause(false));
        }
        return null;
    }

    internal Node parseHeritageClause(bool isInterface)
    {
        var pos = nodePos();
        var kind = token;
        nextToken();
        Func<Parser, Node> parseElement = static p => p.parseExpressionWithTypeArguments();
        if (isTypeHeritageClause(isInterface, kind))
        {
            parseElement = static p => p.parseTypeHeritageClauseElement();
        }
        var types = parseDelimitedList(ParsingContext.HeritageClauseElement, parseElement);
        return checkJSSyntax(finishNode(factory.NewHeritageClause(kind, types), pos));
    }

    internal static bool isTypeHeritageClause(bool isInterface, Kind token) =>
        isInterface && token == Kind.ExtendsKeyword ||
        !isInterface && token == Kind.ImplementsKeyword;

    internal Node parseTypeHeritageClauseElement()
    {
        var pos = nodePos();
        var expressionWithTypeArguments = parseExpressionWithTypeArguments().AsExpressionWithTypeArguments();
        if (!isValidHeritageTypeReferenceExpression(expressionWithTypeArguments.Expression))
        {
            return expressionWithTypeArguments.AsNode();
        }
        var typeName = convertEntityNameExpressionToEntityName(expressionWithTypeArguments.Expression);
        return finishNode(factory.NewTypeReferenceNode(typeName, expressionWithTypeArguments.TypeArguments), pos);
    }

    internal static bool isValidHeritageTypeReferenceExpression(Node node)
    {
        if (IsIdentifier(node))
        {
            return NodeIsPresent(node);
        }
        return IsPropertyAccessExpression(node) &&
            !IsOptionalChain(node) &&
            NodeIsPresent(node.Name()) &&
            isValidHeritageTypeReferenceExpression(node.Expression());
    }

    internal Node convertEntityNameExpressionToEntityName(Node node)
    {
        if (IsIdentifier(node))
        {
            return node;
        }
        var propertyAccess = node.AsPropertyAccessExpression();
        var result = factory.NewQualifiedName(
            convertEntityNameExpressionToEntityName(propertyAccess.Expression),
            propertyAccess.Name());
        return finishNodeWithEnd(result, node.Pos(), node.End());
    }

    internal Node parseExpressionWithTypeArguments()
    {
        var pos = nodePos();
        var expression = parseLeftHandSideExpressionOrHigher();
        if (IsExpressionWithTypeArguments(expression))
        {
            return expression;
        }
        var typeArguments = parseTypeArguments();
        return finishNode(factory.NewExpressionWithTypeArguments(expression, typeArguments), pos);
    }

    internal Node parseClassElement()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        if (token == Kind.SemicolonToken)
        {
            nextToken();
            var semicolon = finishNode(factory.NewSemicolonClassElement(), pos);
            withJSDoc(semicolon, jsdoc);
            return semicolon;
        }
        var modifiers = parseModifiersEx(true /*allowDecorators*/, true /*permitConstAsModifier*/, true /*stopOnStartOfClassStaticBlock*/);
        if (token == Kind.StaticKeyword && lookAhead(static p => p.nextTokenIsOpenBrace()))
        {
            return parseClassStaticBlockDeclaration(pos, jsdoc, modifiers);
        }
        if (parseContextualModifier(Kind.GetKeyword))
        {
            return parseAccessorDeclaration(pos, jsdoc, modifiers, Kind.GetAccessor, ParseFlags.None);
        }
        if (parseContextualModifier(Kind.SetKeyword))
        {
            return parseAccessorDeclaration(pos, jsdoc, modifiers, Kind.SetAccessor, ParseFlags.None);
        }
        if (token == Kind.ConstructorKeyword || token == Kind.StringLiteral)
        {
            var constructorDeclaration = tryParseConstructorDeclaration(pos, jsdoc, modifiers);
            if (constructorDeclaration != null)
            {
                return constructorDeclaration;
            }
        }
        if (isIndexSignature())
        {
            return checkJSSyntax(parseIndexSignatureDeclaration(pos, jsdoc, modifiers));
        }
        // It is very important that we check this *after* checking indexers because
        // the [ token can start an index signature or a computed property name
        if (tokenIsIdentifierOrKeyword(token) || token == Kind.StringLiteral || token == Kind.NumericLiteral || token == Kind.BigIntLiteral || token == Kind.AsteriskToken || token == Kind.OpenBracketToken)
        {
            var isAmbient = modifiers != null && CoreUtil.Some<Node>(modifiers.Nodes, isDeclareModifier);
            if (isAmbient)
            {
                foreach (var m in modifiers.Nodes)
                {
                    m.Flags |= NodeFlags.Ambient;
                }
                var saveContextFlags = contextFlags;
                setContextFlags(NodeFlags.Ambient, true);
                var result = parsePropertyOrMethodDeclaration(pos, jsdoc, modifiers);
                contextFlags = saveContextFlags;
                return result;
            }
            else
            {
                return parsePropertyOrMethodDeclaration(pos, jsdoc, modifiers);
            }
        }
        if (modifiers != null)
        {
            // treat this as a property declaration with a missing name.
            parseErrorAt(nodePos(), nodePos(), Diagnostics.Declaration_expected);
            var name = createMissingIdentifier();
            return parsePropertyDeclaration(pos, jsdoc, modifiers, name, null /*questionToken*/);
        }
        // 'isClassMemberStart' should have hinted not to attempt parsing.
        throw new InvalidOperationException("Should not have attempted to parse class member declaration.");
    }

    internal Node parseClassStaticBlockDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        parseExpectedToken(Kind.StaticKeyword);
        var body = parseClassStaticBlockBody();
        var result = finishNode(factory.NewClassStaticBlockDeclaration(modifiers, body), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseClassStaticBlockBody()
    {
        var saveContextFlags = contextFlags;
        setContextFlags(NodeFlags.YieldContext, false);
        setContextFlags(NodeFlags.AwaitContext, true);
        var body = parseBlock(false /*ignoreMissingOpenBrace*/, null /*diagnosticMessage*/);
        contextFlags = saveContextFlags;
        return body;
    }

    internal Node tryParseConstructorDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var state = mark();
        if (token == Kind.ConstructorKeyword || token == Kind.StringLiteral && scanner.TokenValue() == "constructor" && lookAhead(static p => p.nextTokenIsOpenParen()))
        {
            nextToken();
            var typeParameters = parseTypeParameters();
            var parameters = parseParameters(ParseFlags.None);
            var returnType = parseReturnType(Kind.ColonToken, false /*isType*/);
            var body = parseFunctionBlockOrSemicolon(ParseFlags.None, Diagnostics.X_or_expected);
            var result = finishNode(factory.NewConstructorDeclaration(modifiers, typeParameters, parameters, returnType, null /*fullSignature*/, body), pos);
            withJSDoc(result, jsdoc);
            checkJSSyntax(result);
            return result;
        }
        rewind(state);
        return null;
    }

    internal bool nextTokenIsOpenParen() => nextToken() == Kind.OpenParenToken;

    internal Node parsePropertyOrMethodDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var asteriskToken = parseOptionalToken(Kind.AsteriskToken);
        var name = parsePropertyName();
        // Note: this is not legal as per the grammar.  But we allow it in the parser and
        // report an error in the grammar checker.
        var questionToken = parseOptionalToken(Kind.QuestionToken);
        if (asteriskToken != null || token == Kind.OpenParenToken || token == Kind.LessThanToken)
        {
            return parseMethodDeclaration(pos, jsdoc, modifiers, asteriskToken, name, questionToken, Diagnostics.X_or_expected);
        }
        return parsePropertyDeclaration(pos, jsdoc, modifiers, name, questionToken);
    }

    internal Node parseMethodDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers, Node asteriskToken, Node name, Node questionToken, Message diagnosticMessage)
    {
        var signatureFlags = (asteriskToken != null ? ParseFlags.Yield : ParseFlags.None) | (modifierListHasAsync(modifiers) ? ParseFlags.Await : ParseFlags.None);
        var typeParameters = parseTypeParameters();
        var parameters = parseParameters(signatureFlags);
        var typeNode = parseReturnType(Kind.ColonToken, false /*isType*/);
        var body = parseFunctionBlockOrSemicolon(signatureFlags, diagnosticMessage);
        var result = finishNode(factory.NewMethodDeclaration(modifiers, asteriskToken, name, questionToken, typeParameters, parameters, typeNode, null /*fullSignature*/, body), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal static bool modifierListHasAsync(ModifierList modifiers) => modifiers != null && CoreUtil.Some<Node>(modifiers.Nodes, isAsyncModifier);

    internal Node parsePropertyDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers, Node name, Node questionToken)
    {
        var postfixToken = questionToken;
        if (postfixToken == null && !hasPrecedingLineBreak())
        {
            postfixToken = parseOptionalToken(Kind.ExclamationToken);
        }
        var typeNode = parseTypeAnnotation();
        var initializer = doInContext(NodeFlags.YieldContext | NodeFlags.AwaitContext | NodeFlags.DisallowInContext, false, s_parseInitializer);
        parseSemicolonAfterPropertyName(name, typeNode, initializer);
        var result = finishNode(factory.NewPropertyDeclaration(modifiers, name, postfixToken, typeNode, initializer), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal void parseSemicolonAfterPropertyName(Node name, Node typeNode, Node initializer)
    {
        if (token == Kind.AtToken && !hasPrecedingLineBreak())
        {
            parseErrorAtCurrentToken(Diagnostics.Decorators_must_precede_the_name_and_all_keywords_of_property_declarations);
            return;
        }
        if (token == Kind.OpenParenToken)
        {
            parseErrorAtCurrentToken(Diagnostics.Cannot_start_a_function_call_in_a_type_annotation);
            nextToken();
            return;
        }
        if (typeNode != null && !canParseSemicolon())
        {
            if (initializer != null)
            {
                parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(Kind.SemicolonToken));
            }
            else
            {
                parseErrorAtCurrentToken(Diagnostics.Expected_for_property_initializer);
            }
            return;
        }
        if (tryParseSemicolon())
        {
            return;
        }
        if (initializer != null)
        {
            parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(Kind.SemicolonToken));
            return;
        }
        parseErrorForMissingSemicolonAfter(name);
    }

    internal void parseErrorForMissingSemicolonAfter(Node node)
    {
        // Tagged template literals are sometimes used in places where only simple strings are allowed, i.e.:
        //   module `M1` {
        //   ^^^^^^^^^^^ This block is parsed as a template literal like module`M1`.
        if (node.Kind == Kind.TaggedTemplateExpression)
        {
            parseErrorAtRange(skipRangeTrivia(node.AsTaggedTemplateExpression().Template.Loc), Diagnostics.Module_declaration_names_may_only_use_or_quoted_strings);
            return;
        }
        // Otherwise, if this isn't a well-known keyword-like identifier, give the generic fallback message.
        var expressionText = "";
        if (node.Kind == Kind.Identifier)
        {
            expressionText = node.Text();
        }
        if (expressionText == "")
        {
            parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(Kind.SemicolonToken));
            return;
        }
        var pos = ScannerUtil.SkipTrivia(sourceText, node.Pos());
        // Some known keywords are likely signs of syntax being used improperly.
        switch (expressionText)
        {
            case "const":
            case "let":
            case "var":
                parseErrorAt(pos, node.End(), Diagnostics.Variable_declaration_not_allowed_at_this_location);
                return;
            case "declare":
                // If a declared node failed to parse, it would have emitted a diagnostic already.
                return;
            case "interface":
                parseErrorForInvalidName(Diagnostics.Interface_name_cannot_be_0, Diagnostics.Interface_must_be_given_a_name, Kind.OpenBraceToken);
                return;
            case "is":
                parseErrorAt(pos, scanner.TokenStart(), Diagnostics.A_type_predicate_is_only_allowed_in_return_type_position_for_functions_and_methods);
                return;
            case "module":
            case "namespace":
                parseErrorForInvalidName(Diagnostics.Namespace_name_cannot_be_0, Diagnostics.Namespace_must_be_given_a_name, Kind.OpenBraceToken);
                return;
            case "type":
                parseErrorForInvalidName(Diagnostics.Type_alias_name_cannot_be_0, Diagnostics.Type_alias_must_be_given_a_name, Kind.EqualsToken);
                return;
        }
        // The user alternatively might have misspelled or forgotten to add a space after a common keyword.
        var suggestion = CoreUtil.GetSpellingSuggestionForStrings(expressionText, viableKeywordSuggestions) ?? "";
        if (suggestion == "")
        {
            suggestion = getSpaceSuggestion(expressionText);
        }
        if (suggestion != "")
        {
            parseErrorAt(pos, node.End(), Diagnostics.Unknown_keyword_or_identifier_Did_you_mean_0, suggestion);
            return;
        }
        // Unknown tokens are handled with their own errors in the scanner
        if (token == Kind.Unknown)
        {
            return;
        }
        // Otherwise, we know this some kind of unknown word, not just a missing expected semicolon.
        parseErrorAt(pos, node.End(), Diagnostics.Unexpected_keyword_or_identifier);
    }

    internal static string getSpaceSuggestion(string expressionText)
    {
        foreach (var keyword in viableKeywordSuggestions)
        {
            // UTF16: Go compares UTF-8 byte lengths (keywords are ASCII, so only expressionText needs converting).
            if (System.Text.Encoding.UTF8.GetByteCount(expressionText) > keyword.Length + 2 && expressionText.StartsWith(keyword, StringComparison.Ordinal))
            {
                return keyword + " " + expressionText[keyword.Length..];
            }
        }
        return "";
    }

    internal void parseErrorForInvalidName(Message nameDiagnostic, Message blankDiagnostic, Kind tokenIfBlankName)
    {
        if (token == tokenIfBlankName)
        {
            parseErrorAtCurrentToken(blankDiagnostic);
        }
        else
        {
            parseErrorAtCurrentToken(nameDiagnostic, scanner.TokenValue());
        }
    }

    internal Node parseInterfaceDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        parseExpected(Kind.InterfaceKeyword);
        var name = parseIdentifier();
        var typeParameters = parseTypeParameters();
        var heritageClauses = parseHeritageClauses(true /*isInterface*/);
        var members = parseObjectTypeMembers();
        var result = finishNode(factory.NewInterfaceDeclaration(modifiers, name, typeParameters, heritageClauses, members), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal Node parseTypeAliasDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        parseExpected(Kind.TypeKeyword);
        if (hasPrecedingLineBreak())
        {
            parseErrorAtCurrentToken(Diagnostics.Line_break_not_permitted_here);
        }
        var name = parseIdentifier();
        var typeParameters = parseTypeParameters();
        parseExpected(Kind.EqualsToken);
        Node typeNode;
        if (token == Kind.IntrinsicKeyword && lookAhead(static p => p.nextIsNotDot()))
        {
            typeNode = parseKeywordTypeNode();
        }
        else
        {
            typeNode = parseType();
        }
        parseSemicolon();
        var result = finishNode(factory.NewTypeAliasDeclaration(modifiers, name, typeParameters, typeNode), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal bool nextIsNotDot() => nextToken() != Kind.DotToken;

    // In an ambient declaration, the grammar only allows integer literals as initializers.
    // In a non-ambient declaration, the grammar allows uninitialized members only in a
    // ConstantEnumMemberSection, which starts at the beginning of an enum declaration
    // or any time an integer literal initializer is encountered.
    internal Node parseEnumMember()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var name = parsePropertyName();
        var initializer = doInContext(NodeFlags.DisallowInContext, false, s_parseInitializer);
        var result = finishNode(factory.NewEnumMember(name, initializer), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseEnumDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        parseExpected(Kind.EnumKeyword);
        var name = parseIdentifier();
        NodeList members;
        if (parseExpected(Kind.OpenBraceToken))
        {
            var saveContextFlags = contextFlags;
            setContextFlags(NodeFlags.YieldContext | NodeFlags.AwaitContext, false);
            members = parseDelimitedList(ParsingContext.EnumMembers, static p => p.parseEnumMember());
            contextFlags = saveContextFlags;
            parseExpected(Kind.CloseBraceToken);
        }
        else
        {
            members = createMissingList();
        }
        var result = finishNode(factory.NewEnumDeclaration(modifiers, name, members), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return result;
    }

    internal Node parseModuleDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var keyword = Kind.ModuleKeyword;
        if (token == Kind.GlobalKeyword)
        {
            // global augmentation
            return parseAmbientExternalModuleDeclaration(pos, jsdoc, modifiers);
        }
        else if (parseOptional(Kind.NamespaceKeyword))
        {
            keyword = Kind.NamespaceKeyword;
        }
        else
        {
            parseExpected(Kind.ModuleKeyword);
            if (token == Kind.StringLiteral)
            {
                return parseAmbientExternalModuleDeclaration(pos, jsdoc, modifiers);
            }
        }
        return parseModuleOrNamespaceDeclaration(pos, jsdoc, modifiers, false /*nested*/, keyword);
    }

    internal Node parseAmbientExternalModuleDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        Node name;
        var keyword = Kind.ModuleKeyword;
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        if (token == Kind.GlobalKeyword)
        {
            // parse 'global' as name of global scope augmentation
            name = parseIdentifier();
            keyword = Kind.GlobalKeyword;
        }
        else
        {
            // parse string literal
            name = parseLiteralExpression();
        }
        Node attributes = null;
        if (keyword == Kind.ModuleKeyword && parseOptional(Kind.WithKeyword))
        {
            attributes = parseTypeLiteral();
        }
        Node body = null;
        if (token == Kind.OpenBraceToken)
        {
            body = parseModuleBlock();
        }
        else
        {
            parseSemicolon();
        }
        var result = finishNode(factory.NewModuleDeclaration(modifiers, keyword, name, attributes, body), pos);
        withJSDoc(result, jsdoc);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return result;
    }

    internal Node parseModuleBlock()
    {
        var pos = nodePos();
        NodeList statements;
        if (parseExpected(Kind.OpenBraceToken))
        {
            statements = parseList(ParsingContext.BlockStatements, s_parseStatement);
            parseExpected(Kind.CloseBraceToken);
        }
        else
        {
            statements = createMissingList();
        }
        return finishNode(factory.NewModuleBlock(statements), pos);
    }

    internal Node parseModuleOrNamespaceDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers, bool nested, Kind keyword)
    {
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        Node name;
        if (nested)
        {
            name = parseIdentifierName();
        }
        else
        {
            name = parseIdentifier();
        }
        Node body;
        if (parseOptional(Kind.DotToken))
        {
            var implicitExport = factory.NewModifier(Kind.ExportKeyword);
            implicitExport.Loc = CoreUtil.NewTextRange(nodePos(), nodePos());
            implicitExport.Flags = NodeFlags.Reparsed;
            var implicitModifiers = newModifierList(implicitExport.Loc, [implicitExport]);
            body = parseModuleOrNamespaceDeclaration(nodePos(), 0 /*jsdoc*/, implicitModifiers, true /*nested*/, keyword);
        }
        else
        {
            body = parseModuleBlock();
        }
        var result = finishNode(factory.NewModuleDeclaration(modifiers, keyword, name, null, body), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return result;
    }

    internal Node parseImportDeclarationOrImportEqualsDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        parseExpected(Kind.ImportKeyword);
        var afterImportPos = nodePos();
        // We don't parse the identifier here in await context, instead we will report a grammar error in the checker.
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        var phaseModifierCandidate = currentImportPhaseModifier();
        Node identifier = null;
        if (isIdentifier())
        {
            identifier = parseIdentifier();
        }
        var phaseModifier = Kind.Unknown;
        if (identifier != null && identifier.Text() == "type" &&
            (token != Kind.FromKeyword || isIdentifier() && lookAhead(static p => p.nextTokenIsFromKeywordOrEqualsToken())) &&
            (isIdentifier() || tokenAfterImportDefinitelyProducesImportDeclaration()))
        {
            phaseModifier = Kind.TypeKeyword;
            identifier = null;
            if (isIdentifier())
            {
                identifier = parseIdentifier();
            }
        }
        else if (identifier != null && phaseModifierCandidate != Kind.Unknown && shouldParseImportPhaseModifier())
        {
            phaseModifier = phaseModifierCandidate;
            identifier = null;
            if (isIdentifier())
            {
                identifier = parseIdentifier();
            }
        }
        if (identifier != null && tokenAfterImportedIdentifierAllowsImportEqualsDeclaration() && phaseModifier != Kind.DeferKeyword && phaseModifier != Kind.SourceKeyword)
        {
            var importEquals = checkJSSyntax(parseImportEqualsDeclaration(pos, jsdoc, modifiers, identifier, phaseModifier == Kind.TypeKeyword));
            statementHasAwaitIdentifier = saveHasAwaitIdentifier; // Import= declaration is always parsed in an Await context, no need to reparse
            return importEquals;
        }
        var importClause = tryParseImportClause(identifier, afterImportPos, phaseModifier, false /*skipJSDocLeadingAsterisks*/);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier; // import clause is always parsed in an Await context
        var moduleSpecifier = parseModuleSpecifier();
        var attributes = tryParseImportAttributes();
        parseSemicolon();
        var result = finishNode(factory.NewImportDeclaration(modifiers, importClause, moduleSpecifier, attributes), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal bool nextTokenIsFromKeywordOrEqualsToken()
    {
        nextToken();
        return token == Kind.FromKeyword || token == Kind.EqualsToken;
    }

    internal bool shouldParseImportPhaseModifier()
    {
        switch (token)
        {
            case Kind.CommaToken:
            case Kind.EqualsToken:
                return false;
            case Kind.FromKeyword:
                if (lookAhead(static p => p.nextTokenIsTokenStringLiteral()))
                {
                    return false;
                }
                break;
        }
        return true;
    }

    internal Kind currentImportPhaseModifier()
    {
        var text = scanner.TokenTextSpan();
        if (text.SequenceEqual("defer"))
        {
            return Kind.DeferKeyword;
        }
        if (text.SequenceEqual("source"))
        {
            return Kind.SourceKeyword;
        }
        return Kind.Unknown;
    }

    internal bool tokenAfterImportDefinitelyProducesImportDeclaration() => token == Kind.AsteriskToken || token == Kind.OpenBraceToken;

    internal bool tokenAfterImportedIdentifierAllowsImportEqualsDeclaration()
    {
        switch (token)
        {
            case Kind.CommaToken:
            case Kind.FromKeyword:
                return false;
            default:
                return true;
        }
    }

    internal Node parseImportEqualsDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers, Node identifier, bool isTypeOnly)
    {
        parseExpected(Kind.EqualsToken);
        var moduleReference = parseModuleReference();
        parseSemicolon();
        var result = finishNode(factory.NewImportEqualsDeclaration(modifiers, isTypeOnly, identifier, moduleReference), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseModuleReference()
    {
        if (token == Kind.RequireKeyword && lookAhead(static p => p.nextTokenIsOpenParen()))
        {
            return parseExternalModuleReference();
        }
        return parseEntityName(false /*allowReservedWords*/, false /*allowPrivateName*/, null /*diagnosticMessage*/);
    }

    internal Node parseExternalModuleReference()
    {
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        var pos = nodePos();
        parseExpected(Kind.RequireKeyword);
        parseExpected(Kind.OpenParenToken);
        var expression = parseModuleSpecifier();
        parseExpected(Kind.CloseParenToken);
        var result = finishNode(factory.NewExternalModuleReference(expression), pos);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return result;
    }

    internal Node parseModuleSpecifier()
    {
        if (token == Kind.StringLiteral)
        {
            return parseLiteralExpression();
        }
        // We allow arbitrary expressions here, even though the grammar only allows string
        // literals.  We check to ensure that it is only a string literal later in the grammar
        // check pass.
        return parseExpression();
    }

    internal Node tryParseImportClause(Node identifier, int pos, Kind phaseModifier, bool skipJSDocLeadingAsterisks)
    {
        // ImportDeclaration:
        //  import ImportClause from ModuleSpecifier ;
        //  import ModuleSpecifier;
        if (identifier != null || token == Kind.AsteriskToken || token == Kind.OpenBraceToken)
        {
            var importClause = parseImportClause(identifier, pos, phaseModifier, skipJSDocLeadingAsterisks);
            parseExpected(Kind.FromKeyword);
            return importClause;
        }
        if (phaseModifier == Kind.DeferKeyword || phaseModifier == Kind.SourceKeyword)
        {
            return finishNode(factory.NewImportClause(phaseModifier, null /*name*/, null /*namedBindings*/), pos);
        }
        return null;
    }

    internal Node parseImportClause(Node identifier, int pos, Kind phaseModifier, bool skipJSDocLeadingAsterisks)
    {
        // ImportClause:
        //  ImportedDefaultBinding
        //  NameSpaceImport
        //  NamedImports
        //  ImportedDefaultBinding, NameSpaceImport
        //  ImportedDefaultBinding, NamedImports
        // If there was no default import or if there is comma token after default import
        // parse namespace or named imports
        Node namedBindings = null;
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        if (identifier == null || parseOptional(Kind.CommaToken))
        {
            if (skipJSDocLeadingAsterisks)
            {
                scanner.SetSkipJSDocLeadingAsterisks(true);
            }
            if (token == Kind.AsteriskToken)
            {
                namedBindings = parseNamespaceImport();
            }
            else
            {
                namedBindings = parseNamedImports();
            }
            if (skipJSDocLeadingAsterisks)
            {
                scanner.SetSkipJSDocLeadingAsterisks(false);
            }
        }
        var result = finishNode(factory.NewImportClause(phaseModifier, identifier, namedBindings), pos);
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        return result;
    }

    internal Node parseNamespaceImport()
    {
        // NameSpaceImport:
        //  * as ImportedBinding
        var pos = nodePos();
        parseExpected(Kind.AsteriskToken);
        parseExpected(Kind.AsKeyword);
        var name = parseIdentifier();
        return finishNode(factory.NewNamespaceImport(name), pos);
    }

    internal Node parseNamedImports()
    {
        var pos = nodePos();
        // NamedImports:
        //  { }
        //  { ImportsList }
        //  { ImportsList, }
        var imports = parseBracketedList(ParsingContext.ImportOrExportSpecifiers, static p => p.parseImportSpecifier(), Kind.OpenBraceToken, Kind.CloseBraceToken);
        return finishNode(factory.NewNamedImports(imports), pos);
    }

    internal Node parseImportSpecifier()
    {
        var pos = nodePos();
        var (isTypeOnly, propertyName, name) = parseImportOrExportSpecifier(Kind.ImportSpecifier);
        Node identifierName;
        if (name.Kind == Kind.Identifier)
        {
            identifierName = name;
        }
        else
        {
            parseErrorAtRange(skipRangeTrivia(name.Loc), Diagnostics.Identifier_expected);
            identifierName = newIdentifier("");
            finishNode(identifierName, name.Pos());
        }
        var result = checkJSSyntax(finishNode(factory.NewImportSpecifier(isTypeOnly, propertyName, identifierName), pos));
        return result;
    }

    internal (bool isTypeOnly, Node propertyName, Node name) parseImportOrExportSpecifier(Kind kind)
    {
        // ImportSpecifier:
        //   BindingIdentifier
        //   ModuleExportName as BindingIdentifier
        // ExportSpecifier:
        //   ModuleExportName
        //   ModuleExportName as ModuleExportName
        // let checkIdentifierIsKeyword = isKeyword(token()) && !isIdentifier();
        // let checkIdentifierStart = scanner.getTokenStart();
        // let checkIdentifierEnd = scanner.getTokenEnd();
        var isTypeOnly = false;
        Node propertyName = null;
        var canParseAsKeyword = true;
        var disallowKeywords = kind == Kind.ImportSpecifier;
        var (name, nameOk) = parseModuleExportName(disallowKeywords);
        if (name.Kind == Kind.Identifier && name.Text() == "type")
        {
            // If the first token of an import specifier is 'type', there are a lot of possibilities,
            // especially if we see 'as' afterwards:
            //
            // import { type } from "mod";          - isTypeOnly: false,   name: type
            // import { type as } from "mod";       - isTypeOnly: true,    name: as
            // import { type as as } from "mod";    - isTypeOnly: false,   name: as,    propertyName: type
            // import { type as as as } from "mod"; - isTypeOnly: true,    name: as,    propertyName: as
            if (token == Kind.AsKeyword)
            {
                // { type as ...? }
                var firstAs = parseIdentifierName();
                if (token == Kind.AsKeyword)
                {
                    // { type as as ...? }
                    var secondAs = parseIdentifierName();
                    if (canParseModuleExportName())
                    {
                        // { type as as something }
                        // { type as as "something" }
                        isTypeOnly = true;
                        propertyName = firstAs;
                        (name, nameOk) = parseModuleExportName(disallowKeywords);
                        canParseAsKeyword = false;
                    }
                    else
                    {
                        // { type as as }
                        propertyName = name;
                        name = secondAs;
                        canParseAsKeyword = false;
                    }
                }
                else if (canParseModuleExportName())
                {
                    // { type as something }
                    // { type as "something" }
                    propertyName = name;
                    canParseAsKeyword = false;
                    (name, nameOk) = parseModuleExportName(disallowKeywords);
                }
                else
                {
                    // { type as }
                    isTypeOnly = true;
                    name = firstAs;
                }
            }
            else if (canParseModuleExportName())
            {
                // { type something ...? }
                // { type "something" ...? }
                isTypeOnly = true;
                (name, nameOk) = parseModuleExportName(disallowKeywords);
            }
        }
        if (canParseAsKeyword && token == Kind.AsKeyword)
        {
            propertyName = name;
            parseExpected(Kind.AsKeyword);
            (name, nameOk) = parseModuleExportName(disallowKeywords);
        }

        if (!nameOk)
        {
            parseErrorAtRange(skipRangeTrivia(name.Loc), Diagnostics.Identifier_expected);
        }

        return (isTypeOnly, propertyName, name);
    }

    internal bool canParseModuleExportName() => tokenIsIdentifierOrKeyword(token) || token == Kind.StringLiteral;

    internal (Node node, bool nameOk) parseModuleExportName(bool disallowKeywords)
    {
        var nameOk = true;

        if (token == Kind.StringLiteral)
        {
            return (parseLiteralExpression(), nameOk);
        }
        if (disallowKeywords && IsKeyword(token) && !isIdentifier())
        {
            nameOk = false;
        }
        return (parseIdentifierName(), nameOk);
    }

    internal Node tryParseImportAttributes()
    {
        if (token == Kind.WithKeyword || (token == Kind.AssertKeyword && !hasPrecedingLineBreak()))
        {
            if (token == Kind.AssertKeyword)
            {
                parseErrorAtCurrentToken(Diagnostics.Import_assertions_have_been_replaced_by_import_attributes_Use_with_instead_of_assert);
            }
            return parseImportAttributes(token, false /*skipKeyword*/);
        }
        return null;
    }

    internal Node parseExportAssignment(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var saveContextFlags = contextFlags;
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        setContextFlags(NodeFlags.AwaitContext, true);
        var isExportEquals = false;
        if (parseOptional(Kind.EqualsToken))
        {
            isExportEquals = true;
        }
        else
        {
            parseExpected(Kind.DefaultKeyword);
        }
        var expression = parseAssignmentExpressionOrHigher();
        parseSemicolon();
        contextFlags = saveContextFlags;
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        var result = finishNode(factory.NewExportAssignment(modifiers, isExportEquals, null /*typeNode*/, expression), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal Node parseNamespaceExportDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        parseExpected(Kind.AsKeyword);
        parseExpected(Kind.NamespaceKeyword);
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        var name = parseIdentifier();
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        parseSemicolon();
        // NamespaceExportDeclaration nodes cannot have decorators or modifiers, we attach them here so we can report them in the grammar checker
        var result = finishNode(factory.NewNamespaceExportDeclaration(modifiers, name), pos);
        withJSDoc(result, jsdoc);
        return result;
    }

    internal Node parseExportDeclaration(int pos, JsdocScannerInfo jsdoc, ModifierList modifiers)
    {
        var saveContextFlags = contextFlags;
        var saveHasAwaitIdentifier = statementHasAwaitIdentifier;
        setContextFlags(NodeFlags.AwaitContext, true);
        Node exportClause = null;
        Node moduleSpecifier = null;
        Node attributes = null;
        var isTypeOnly = parseOptional(Kind.TypeKeyword);
        var namespaceExportPos = nodePos();
        if (parseOptional(Kind.AsteriskToken))
        {
            if (parseOptional(Kind.AsKeyword))
            {
                exportClause = parseNamespaceExport(namespaceExportPos);
            }
            parseExpected(Kind.FromKeyword);
            moduleSpecifier = parseModuleSpecifier();
        }
        else
        {
            exportClause = parseNamedExports();
            // It is not uncommon to accidentally omit the 'from' keyword. Additionally, in editing scenarios,
            // the 'from' keyword can be parsed as a named export when the export clause is unterminated (i.e. `export { from "moduleName";`)
            // If we don't have a 'from' keyword, see if we have a string literal such that ASI won't take effect.
            if (token == Kind.FromKeyword || (token == Kind.StringLiteral && !hasPrecedingLineBreak()))
            {
                parseExpected(Kind.FromKeyword);
                moduleSpecifier = parseModuleSpecifier();
            }
        }
        if (moduleSpecifier != null && (token == Kind.WithKeyword || token == Kind.AssertKeyword) && !hasPrecedingLineBreak())
        {
            if (token == Kind.AssertKeyword)
            {
                parseErrorAtCurrentToken(Diagnostics.Import_assertions_have_been_replaced_by_import_attributes_Use_with_instead_of_assert);
            }
            attributes = parseImportAttributes(token, false /*skipKeyword*/);
        }
        parseSemicolon();
        contextFlags = saveContextFlags;
        statementHasAwaitIdentifier = saveHasAwaitIdentifier;
        var result = finishNode(factory.NewExportDeclaration(modifiers, isTypeOnly, exportClause, moduleSpecifier, attributes), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }

    internal Node parseNamespaceExport(int pos)
    {
        var (exportName, _) = parseModuleExportName(false /*disallowKeywords*/);
        return finishNode(factory.NewNamespaceExport(exportName), pos);
    }

    internal Node parseNamedExports()
    {
        var pos = nodePos();
        // NamedImports:
        //  { }
        //  { ImportsList }
        //  { ImportsList, }
        var exports = parseBracketedList(ParsingContext.ImportOrExportSpecifiers, static p => p.parseExportSpecifier(), Kind.OpenBraceToken, Kind.CloseBraceToken);
        return finishNode(factory.NewNamedExports(exports), pos);
    }

    internal Node parseExportSpecifier()
    {
        var pos = nodePos();
        var jsdoc = jsdocScannerInfo();
        var (isTypeOnly, propertyName, name) = parseImportOrExportSpecifier(Kind.ExportSpecifier);
        var result = finishNode(factory.NewExportSpecifier(isTypeOnly, propertyName, name), pos);
        withJSDoc(result, jsdoc);
        checkJSSyntax(result);
        return result;
    }
}

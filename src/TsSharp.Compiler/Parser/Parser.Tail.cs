// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (lines 6102-7011: node finishing, token predicates,
// context flags, pragmas, JS-only syntax checks)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Parsing.ParserUtil;

namespace TsSharp.Parsing;

public sealed partial class Parser
{
    internal Node currentParent;

    internal NodeList newNodeList(TextRange loc, NodeSlice nodes)
    {
        var list = factory.NewNodeList(nodes);
        list.Loc = loc;
        return list;
    }

    internal ModifierList newModifierList(TextRange loc, NodeSlice nodes)
    {
        var list = factory.NewModifierList(nodes);
        list.Loc = loc;
        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Node finishNode(Node node, int pos) => finishNodeWithEnd(node, pos, nodePos());

    internal Node finishNodeWithEnd(Node node, int pos, int end)
    {
        node.Loc = CoreUtil.NewTextRange(pos, end);
        node.Flags |= contextFlags;
        if (hasParseError)
        {
            node.Flags |= NodeFlags.ThisNodeHasError;
            hasParseError = false;
        }
        overrideParentInImmediateChildren(node);
        return node;
    }

    internal void overrideParentInImmediateChildren(Node node)
    {
        // PERF: Go keeps a closure (p.setParentFromContext) reading p.currentParent; C# uses an allocation-free
        // struct visitor carrying the parent.
        currentParent = node;
        var visitor = new SetParentVisitor { parent = node };
        node.ForEachChild(ref visitor);
        currentParent = null;
    }

    internal bool nextTokenIsSlash() => nextToken() == Kind.SlashToken;

    internal bool scanTypeMemberStart()
    {
        // Return true if we have the start of a signature member
        if (token == Kind.OpenParenToken || token == Kind.LessThanToken || token == Kind.GetKeyword || token == Kind.SetKeyword)
        {
            return true;
        }
        var idToken = false;
        // Eat up all modifiers, but hold on to the last one in case it is actually an identifier
        while (IsModifierKind(token))
        {
            idToken = true;
            nextToken();
        }
        // Index signatures and computed property names are type members
        if (token == Kind.OpenBracketToken)
        {
            return true;
        }
        // Try to get the first property-like token following all modifiers
        if (isLiteralPropertyName())
        {
            idToken = true;
            nextToken();
        }
        // If we were able to get any potential identifier, check that it is
        // the start of a member declaration
        if (idToken)
        {
            return token == Kind.OpenParenToken || token == Kind.LessThanToken || token == Kind.QuestionToken || token == Kind.ColonToken || token == Kind.CommaToken || canParseSemicolon();
        }
        return false;
    }

    internal bool scanClassMemberStart()
    {
        var idToken = Kind.Unknown;
        if (token == Kind.AtToken)
        {
            return true;
        }
        // Eat up all modifiers, but hold on to the last one in case it is actually an identifier.
        while (IsModifierKind(token))
        {
            idToken = token;
            // If the idToken is a class modifier (protected, private, public, and static), it is
            // certain that we are starting to parse class member. This allows better error recovery
            if (IsClassMemberModifier(idToken))
            {
                return true;
            }
            nextToken();
        }
        if (token == Kind.AsteriskToken)
        {
            return true;
        }
        // Try to get the first property-like token following all modifiers.
        // This can either be an identifier or the 'get' or 'set' keywords.
        if (isLiteralPropertyName())
        {
            idToken = token;
            nextToken();
        }
        // Index signatures and computed properties are class members; we can parse.
        if (token == Kind.OpenBracketToken)
        {
            return true;
        }
        // If we were able to get any potential identifier...
        if (idToken != Kind.Unknown)
        {
            // If we have a non-keyword identifier, or if we have an accessor, then it's safe to parse.
            if (!IsKeyword(idToken) || idToken == Kind.SetKeyword || idToken == Kind.GetKeyword)
            {
                return true;
            }
            // If it *is* a keyword, but not an accessor, check a little farther along
            // to see if it should actually be parsed as a class member.
            switch (token)
            {
                case Kind.OpenParenToken: // Method declaration
                case Kind.LessThanToken: // Generic Method declaration
                case Kind.ExclamationToken: // Non-null assertion on property name
                case Kind.ColonToken: // Type Annotation for declaration
                case Kind.EqualsToken: // Initializer for declaration
                case Kind.QuestionToken: // Not valid, but permitted so that it gets caught later on.
                    return true;
            }
            // Covers semicolons, closing braces, end-of-files, line-breaks (ASI)
            return canParseSemicolon();
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool canParseSemicolon()
    {
        // If there's a real semicolon, then we can always parse it out.
        // We can parse out an optional semicolon in ASI cases in the following cases.
        return token == Kind.SemicolonToken || token == Kind.CloseBraceToken || token == Kind.EndOfFile || hasPrecedingLineBreak();
    }

    internal bool tryParseSemicolon()
    {
        if (!canParseSemicolon())
        {
            return false;
        }
        if (token == Kind.SemicolonToken)
        {
            // consume the semicolon if it was explicitly provided.
            nextToken();
        }
        return true;
    }

    internal bool parseSemicolon() => tryParseSemicolon() || parseExpected(Kind.SemicolonToken);

    internal bool isLiteralPropertyName() =>
        tokenIsIdentifierOrKeyword(token) || token == Kind.StringLiteral || token == Kind.NumericLiteral || token == Kind.BigIntLiteral;

    internal bool isStartOfStatement()
    {
        switch (token)
        {
            // 'catch' and 'finally' do not actually indicate that the code is part of a statement,
            // however, we say they are here so that we may gracefully parse them and error later.
            case Kind.AtToken:
            case Kind.SemicolonToken:
            case Kind.OpenBraceToken:
            case Kind.VarKeyword:
            case Kind.LetKeyword:
            case Kind.UsingKeyword:
            case Kind.FunctionKeyword:
            case Kind.ClassKeyword:
            case Kind.EnumKeyword:
            case Kind.IfKeyword:
            case Kind.DoKeyword:
            case Kind.WhileKeyword:
            case Kind.ForKeyword:
            case Kind.ContinueKeyword:
            case Kind.BreakKeyword:
            case Kind.ReturnKeyword:
            case Kind.WithKeyword:
            case Kind.SwitchKeyword:
            case Kind.ThrowKeyword:
            case Kind.TryKeyword:
            case Kind.DebuggerKeyword:
            case Kind.CatchKeyword:
            case Kind.FinallyKeyword:
                return true;
            case Kind.ImportKeyword:
                return isStartOfDeclaration() || isNextTokenOpenParenOrLessThanOrDot();
            case Kind.ConstKeyword:
            case Kind.ExportKeyword:
                return isStartOfDeclaration();
            case Kind.AsyncKeyword:
            case Kind.DeclareKeyword:
            case Kind.InterfaceKeyword:
            case Kind.ModuleKeyword:
            case Kind.NamespaceKeyword:
            case Kind.TypeKeyword:
            case Kind.GlobalKeyword:
            case Kind.DeferKeyword:
            case Kind.SourceKeyword:
                // When these don't start a declaration, they're an identifier in an expression statement
                return true;
            case Kind.AccessorKeyword:
            case Kind.PublicKeyword:
            case Kind.PrivateKeyword:
            case Kind.ProtectedKeyword:
            case Kind.StaticKeyword:
            case Kind.ReadonlyKeyword:
                // When these don't start a declaration, they may be the start of a class member if an identifier
                // immediately follows. Otherwise they're an identifier in an expression statement.
                return isStartOfDeclaration() || !lookAhead(static p => p.nextTokenIsIdentifierOrKeywordOnSameLine());
            default:
                return isStartOfExpression();
        }
    }

    internal bool isStartOfDeclaration() => lookAhead(static p => p.scanStartOfDeclaration());

    internal bool scanStartOfDeclaration()
    {
        while (true)
        {
            switch (token)
            {
                case Kind.VarKeyword:
                case Kind.LetKeyword:
                case Kind.ConstKeyword:
                case Kind.FunctionKeyword:
                case Kind.ClassKeyword:
                case Kind.EnumKeyword:
                    return true;
                case Kind.UsingKeyword:
                    return isUsingDeclaration();
                case Kind.AwaitKeyword:
                    return isAwaitUsingDeclaration();
                // 'declare', 'module', 'namespace', 'interface'* and 'type' are all legal JavaScript identifiers;
                // however, an identifier cannot be followed by another identifier on the same line.
                case Kind.InterfaceKeyword:
                case Kind.TypeKeyword:
                case Kind.DeferKeyword:
                case Kind.SourceKeyword:
                    return nextTokenIsIdentifierOnSameLine();
                case Kind.ModuleKeyword:
                case Kind.NamespaceKeyword:
                    return nextTokenIsIdentifierOrStringLiteralOnSameLine();
                case Kind.AbstractKeyword:
                case Kind.AccessorKeyword:
                case Kind.AsyncKeyword:
                case Kind.DeclareKeyword:
                case Kind.PrivateKeyword:
                case Kind.ProtectedKeyword:
                case Kind.PublicKeyword:
                case Kind.ReadonlyKeyword:
                {
                    var previousToken = token;
                    nextToken();
                    // ASI takes effect for this modifier.
                    if (hasPrecedingLineBreak())
                    {
                        return false;
                    }
                    if (previousToken == Kind.DeclareKeyword && token == Kind.TypeKeyword)
                    {
                        // If we see 'declare type', then commit to parsing a type alias.
                        return true;
                    }
                    continue;
                }
                case Kind.GlobalKeyword:
                    nextToken();
                    return token == Kind.OpenBraceToken || token == Kind.Identifier || token == Kind.ExportKeyword;
                case Kind.ImportKeyword:
                    nextToken();
                    return token == Kind.DeferKeyword || token == Kind.SourceKeyword || token == Kind.StringLiteral || token == Kind.AsteriskToken || token == Kind.OpenBraceToken || tokenIsIdentifierOrKeyword(token);
                case Kind.ExportKeyword:
                    nextToken();
                    if (token == Kind.EqualsToken || token == Kind.AsteriskToken || token == Kind.OpenBraceToken ||
                        token == Kind.DefaultKeyword || token == Kind.AsKeyword || token == Kind.AtToken)
                    {
                        return true;
                    }
                    if (token == Kind.TypeKeyword)
                    {
                        nextToken();
                        return token == Kind.AsteriskToken || token == Kind.OpenBraceToken || isIdentifier() && !hasPrecedingLineBreak();
                    }
                    continue;
                case Kind.StaticKeyword:
                    nextToken();
                    continue;
            }
            return false;
        }
    }

    internal bool isStartOfExpression()
    {
        if (isStartOfLeftHandSideExpression())
        {
            return true;
        }
        switch (token)
        {
            case Kind.PlusToken:
            case Kind.MinusToken:
            case Kind.TildeToken:
            case Kind.ExclamationToken:
            case Kind.DeleteKeyword:
            case Kind.TypeOfKeyword:
            case Kind.VoidKeyword:
            case Kind.PlusPlusToken:
            case Kind.MinusMinusToken:
            case Kind.LessThanToken:
            case Kind.AwaitKeyword:
            case Kind.YieldKeyword:
            case Kind.PrivateIdentifier:
            case Kind.AtToken:
                return true;
        }
        // Error tolerance.  If we see the start of some binary operator, we consider
        // that the start of an expression.
        if (isBinaryOperator())
        {
            return true;
        }
        return isIdentifier();
    }

    internal bool isStartOfLeftHandSideExpression()
    {
        switch (token)
        {
            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
            case Kind.NullKeyword:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateHead:
            case Kind.OpenParenToken:
            case Kind.OpenBracketToken:
            case Kind.OpenBraceToken:
            case Kind.FunctionKeyword:
            case Kind.ClassKeyword:
            case Kind.NewKeyword:
            case Kind.SlashToken:
            case Kind.SlashEqualsToken:
            case Kind.Identifier:
                return true;
            case Kind.ImportKeyword:
                return isNextTokenOpenParenOrLessThanOrDot();
        }
        return isIdentifier();
    }

    internal bool isStartOfType(bool inStartOfParameter)
    {
        switch (token)
        {
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.StringKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.BooleanKeyword:
            case Kind.ReadonlyKeyword:
            case Kind.SymbolKeyword:
            case Kind.UniqueKeyword:
            case Kind.VoidKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NullKeyword:
            case Kind.ThisKeyword:
            case Kind.TypeOfKeyword:
            case Kind.NeverKeyword:
            case Kind.OpenBraceToken:
            case Kind.OpenBracketToken:
            case Kind.LessThanToken:
            case Kind.BarToken:
            case Kind.AmpersandToken:
            case Kind.NewKeyword:
            case Kind.StringLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.ObjectKeyword:
            case Kind.AsteriskToken:
            case Kind.QuestionToken:
            case Kind.ExclamationToken:
            case Kind.DotDotDotToken:
            case Kind.InferKeyword:
            case Kind.ImportKeyword:
            case Kind.AssertsKeyword:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateHead:
                return true;
            case Kind.FunctionKeyword:
                return !inStartOfParameter;
            case Kind.MinusToken:
                return !inStartOfParameter && lookAhead(static p => p.nextTokenIsNumericOrBigIntLiteral());
            case Kind.OpenParenToken:
                // Only consider '(' the start of a type if followed by ')', '...', an identifier, a modifier,
                // or something that starts a type. We don't want to consider things like '(1)' a type.
                return !inStartOfParameter && lookAhead(static p => p.nextIsParenthesizedOrFunctionType());
        }
        return isIdentifier();
    }

    internal bool nextTokenIsNumericOrBigIntLiteral()
    {
        nextToken();
        return token == Kind.NumericLiteral || token == Kind.BigIntLiteral;
    }

    internal bool nextIsParenthesizedOrFunctionType()
    {
        nextToken();
        return token == Kind.CloseParenToken || isStartOfParameter(false /*isJSDocParameter*/) || isStartOfType(false /*inStartOfParameter*/);
    }

    internal bool isStartOfParameter(bool isJSDocParameter) =>
        token == Kind.DotDotDotToken ||
        isBindingIdentifierOrPrivateIdentifierOrPattern() ||
        IsModifierKind(token) ||
        token == Kind.AtToken ||
        isStartOfType(!isJSDocParameter /*inStartOfParameter*/);

    internal bool isBindingIdentifierOrPrivateIdentifierOrPattern() =>
        token == Kind.OpenBraceToken || token == Kind.OpenBracketToken || token == Kind.PrivateIdentifier || isBindingIdentifier();

    internal bool isNextTokenOpenParenOrLessThanOrDot() => lookAhead(static p => p.nextTokenIsOpenParenOrLessThanOrDot());

    internal bool nextTokenIsOpenParenOrLessThanOrDot()
    {
        switch (nextToken())
        {
            case Kind.OpenParenToken:
            case Kind.LessThanToken:
            case Kind.DotToken:
                return true;
        }
        return false;
    }

    internal bool nextTokenIsIdentifierOnSameLine()
    {
        nextToken();
        return isIdentifier() && !hasPrecedingLineBreak();
    }

    internal bool nextTokenIsIdentifierOrStringLiteralOnSameLine()
    {
        nextToken();
        return (isIdentifier() || token == Kind.StringLiteral) && !hasPrecedingLineBreak();
    }

    /// <summary>Ignore strict mode flag because we will report an error in type checker instead.</summary>
    internal bool isIdentifier()
    {
        if (token == Kind.Identifier)
        {
            return true;
        }
        // If we have a 'yield' keyword, and we're in the [yield] context, then 'yield' is
        // considered a keyword and is not an identifier.
        // If we have a 'await' keyword, and we're in the [Await] context, then 'await' is
        // considered a keyword and is not an identifier.
        if (token == Kind.YieldKeyword && inYieldContext() || token == Kind.AwaitKeyword && inAwaitContext())
        {
            return false;
        }
        return token > Kind.LastReservedWord;
    }

    internal bool isBindingIdentifier()
    {
        // `let await`/`let yield` in [Yield] or [Await] are allowed here and disallowed in the binder.
        return token == Kind.Identifier || token > Kind.LastReservedWord;
    }

    internal bool isImportAttributeName() => tokenIsIdentifierOrKeyword(token) || token == Kind.StringLiteral;

    internal bool isBinaryOperator()
    {
        if (inDisallowInContext() && token == Kind.InKeyword)
        {
            return false;
        }
        return GetBinaryOperatorPrecedence(token) != OperatorPrecedence.Invalid;
    }

    internal bool isValidHeritageClauseObjectLiteral() => lookAhead(static p => p.nextIsValidHeritageClauseObjectLiteral());

    internal bool nextIsValidHeritageClauseObjectLiteral()
    {
        if (nextToken() == Kind.CloseBraceToken)
        {
            // if we see "extends {}" then only treat the {} as what we're extending (and not
            // the class body) if we have:
            //
            //      extends {} {
            //      extends {},
            //      extends {} extends
            //      extends {} implements
            var next = nextToken();
            return next == Kind.CommaToken || next == Kind.OpenBraceToken || next == Kind.ExtendsKeyword || next == Kind.ImplementsKeyword;
        }
        return true;
    }

    internal bool isHeritageClause() => token == Kind.ExtendsKeyword || token == Kind.ImplementsKeyword;

    internal bool isHeritageClauseExtendsOrImplementsKeyword() => isHeritageClause() && lookAhead(static p => p.nextIsStartOfExpression());

    internal bool nextIsStartOfExpression()
    {
        nextToken();
        return isStartOfExpression();
    }

    internal bool isUsingDeclaration()
    {
        // 'using' always starts a lexical declaration if followed by an identifier. We also eagerly parse
        // |ObjectBindingPattern| so that we can report a grammar error during check. We don't parse out
        // |ArrayBindingPattern| since it potentially conflicts with element access (i.e., `using[x]`).
        return lookAhead(static p => p.nextTokenIsBindingIdentifierOrStartOfDestructuringOnSameLine(false /*disallowOf*/));
    }

    internal bool nextTokenIsEqualsOrSemicolonOrColonToken()
    {
        nextToken();
        return token == Kind.EqualsToken || token == Kind.SemicolonToken || token == Kind.ColonToken;
    }

    internal bool nextTokenIsBindingIdentifierOrStartOfDestructuringOnSameLine(bool disallowOf)
    {
        nextToken();
        if (disallowOf && token == Kind.OfKeyword)
        {
            return lookAhead(static p => p.nextTokenIsEqualsOrSemicolonOrColonToken());
        }
        return (isBindingIdentifier() || token == Kind.OpenBraceToken) && !hasPrecedingLineBreak();
    }

    internal bool nextTokenIsBindingIdentifierOrStartOfDestructuringOnSameLineDisallowOf() =>
        nextTokenIsBindingIdentifierOrStartOfDestructuringOnSameLine(true /*disallowOf*/);

    internal bool isAwaitUsingDeclaration() => lookAhead(static p => p.nextIsUsingKeywordThenBindingIdentifierOrStartOfObjectDestructuringOnSameLine());

    internal bool nextIsUsingKeywordThenBindingIdentifierOrStartOfObjectDestructuringOnSameLine() =>
        nextToken() == Kind.UsingKeyword && nextTokenIsBindingIdentifierOrStartOfDestructuringOnSameLine(false /*disallowOf*/);

    internal bool nextTokenIsTokenStringLiteral() => nextToken() == Kind.StringLiteral;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void setContextFlags(NodeFlags flags, bool value)
    {
        if (value)
        {
            contextFlags |= flags;
        }
        else
        {
            contextFlags &= ~flags;
        }
    }

    internal Node doInContext(NodeFlags flags, bool value, Func<Parser, Node> f)
    {
        var saveContextFlags = contextFlags;
        setContextFlags(flags, value);
        var result = f(this);
        contextFlags = saveContextFlags;
        return result;
    }

    internal bool inYieldContext() => (contextFlags & NodeFlags.YieldContext) != 0;

    internal bool inDisallowInContext() => (contextFlags & NodeFlags.DisallowInContext) != 0;

    internal bool inDisallowConditionalTypesContext() => (contextFlags & NodeFlags.DisallowConditionalTypesContext) != 0;

    internal bool inDecoratorContext() => (contextFlags & NodeFlags.DecoratorContext) != 0;

    internal bool inAwaitContext() => (contextFlags & NodeFlags.AwaitContext) != 0;

    internal TextRange skipRangeTrivia(TextRange textRange) =>
        CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceText, textRange.Pos), textRange.End);

    internal static bool isReservedWord(Kind token) => Kind.FirstReservedWord <= token && token <= Kind.LastReservedWord;

    internal static Diagnostic[] attachFileToDiagnostics(List<Diagnostic> diagnostics, SourceFile file)
    {
        foreach (var d in diagnostics)
        {
            d.SetFile(file);
            var related = d.RelatedInformation();
            if (related != null)
            {
                foreach (var r in related)
                {
                    r.SetFile(file);
                }
            }
        }
        return diagnostics.ToArray();
    }

    internal static List<Pragma> getCommentPragmas(NodeFactory f, string sourceText)
    {
        List<Pragma> pragmas = null;
        foreach (var commentRange in ScannerUtil.GetLeadingCommentRanges(f, sourceText, 0))
        {
            var comment = sourceText.AsSpan(commentRange.Pos(), commentRange.End() - commentRange.Pos());
            extractPragmas(commentRange, comment, ref pragmas);
        }
        return pragmas;
    }

    /// <summary>Go returns a slice that the caller appends; C# appends to <paramref name="pragmas"/> directly.</summary>
    internal static void extractPragmas(CommentRange commentRange, ReadOnlySpan<char> text, ref List<Pragma> pragmas)
    {
        if (commentRange.Kind == Kind.SingleLineCommentTrivia)
        {
            var pos = 2;
            var tripleSlash = match(text, pos, "/");
            if (tripleSlash)
            {
                pos++;
            }
            pos = skipBlanks(text, pos);
            if (tripleSlash && match(text, pos, "<"))
            {
                var tagName = extractName(text, pos + 1);
                if (tagName != "reference")
                {
                    return;
                }
                pos += 10;
                var args = new Dictionary<string, PragmaArgument>();
                while (true)
                {
                    pos = skipBlanks(text, pos);
                    if (match(text, pos, "/>"))
                    {
                        break;
                    }
                    var argName = extractName(text, pos);
                    if (argName == "")
                    {
                        break;
                    }
                    pos = skipBlanks(text, pos + argName.Length);
                    if (!match(text, pos, "="))
                    {
                        break;
                    }
                    pos = skipBlanks(text, pos + 1);
                    var (value, ok) = extractQuotedString(text, pos);
                    if (!ok)
                    {
                        break;
                    }
                    args[argName] = new PragmaArgument
                    {
                        Name = argName,
                        Value = value,
                        TextRange = CoreUtil.NewTextRange(commentRange.Pos() + pos + 1, commentRange.Pos() + pos + 1 + value.Length),
                    };
                    pos += value.Length + 2;
                }
                (pragmas ??= new List<Pragma>()).Add(new Pragma
                {
                    CommentRange = commentRange,
                    Name = "reference",
                    Args = args,
                });
                return;
            }
            if (match(text, pos, "@"))
            {
                pos++;
                var pragmaName = extractName(text, pos);
                if (!(pragmaName == "ts-check" || pragmaName == "ts-nocheck"))
                {
                    return;
                }
                (pragmas ??= new List<Pragma>()).Add(new Pragma
                {
                    CommentRange = commentRange,
                    Name = pragmaName,
                });
                return;
            }
        }
        if (commentRange.Kind == Kind.MultiLineCommentTrivia)
        {
            if (text.EndsWith("*/", StringComparison.Ordinal))
            {
                text = text[..^2];
            }
            var pos = 2;
            while (true)
            {
                if ((pos = skipTo(text, pos, "@")) < 0)
                {
                    break;
                }
                // Mirrors the /@(\S+)(\s+(?:\S.*)?)?$/gm pragma regex used by TypeScript: the '@'
                // must be immediately followed by a non-whitespace pragma name, and the remainder
                // of the line is consumed as that pragma's arguments.
                var namePos = pos + 1;
                var nameEnd = skipNonBlanks(text, namePos);
                if (nameEnd == namePos)
                {
                    pos++;
                    continue;
                }
                var lineEnd = lineEndPos(text, pos);
                var pragmaName = StringUtil.GoToLower(text[namePos..nameEnd].ToString());
                if (pragmaName == "jsx" || pragmaName == "jsxfrag" || pragmaName == "jsximportsource" || pragmaName == "jsxruntime")
                {
                    var start = skipBlanks(text, nameEnd);
                    var argEnd = skipNonBlanks(text, start);
                    if (argEnd != start)
                    {
                        var args = new Dictionary<string, PragmaArgument>(1)
                        {
                            ["factory"] = new PragmaArgument
                            {
                                Name = "factory",
                                Value = text[start..argEnd].ToString(),
                                TextRange = CoreUtil.NewTextRange(commentRange.Pos() + start, commentRange.Pos() + argEnd),
                            },
                        };
                        (pragmas ??= new List<Pragma>()).Add(new Pragma
                        {
                            CommentRange = commentRange,
                            Name = pragmaName,
                            Args = args,
                        });
                    }
                }
                pos = lineEnd;
            }
        }
    }

    internal static bool match(ReadOnlySpan<char> text, int pos, string s) => text[pos..].StartsWith(s, StringComparison.Ordinal);

    internal static int skipBlanks(ReadOnlySpan<char> text, int pos)
    {
        while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t'))
        {
            pos++;
        }
        return pos;
    }

    internal static int skipNonBlanks(ReadOnlySpan<char> text, int pos)
    {
        while (pos < text.Length && (text[pos] != ' ' && text[pos] != '\t' && text[pos] != '\r' && text[pos] != '\n'))
        {
            pos++;
        }
        return pos;
    }

    internal static int skipTo(ReadOnlySpan<char> text, int pos, string s)
    {
        if (pos >= text.Length)
        {
            return -1;
        }
        var i = text[pos..].IndexOf(s, StringComparison.Ordinal);
        if (i < 0)
        {
            return -1;
        }
        return pos + i;
    }

    internal static int lineEndPos(ReadOnlySpan<char> text, int pos)
    {
        while (pos < text.Length)
        {
            var ch = CharUtil.CodePointAt(text, pos, out var size);
            if (StringUtil.IsLineBreak(ch))
            {
                return pos;
            }
            pos += size;
        }
        return text.Length;
    }

    internal static string extractName(ReadOnlySpan<char> text, int pos)
    {
        var start = pos;
        while (pos < text.Length && (text[pos] >= 'A' && text[pos] <= 'Z' || text[pos] >= 'a' && text[pos] <= 'z' || text[pos] == '-'))
        {
            pos++;
        }
        // Go: strings.ToLower on ASCII letters and '-'.
        return text[start..pos].ToString().ToLowerInvariant();
    }

    internal static (string, bool) extractQuotedString(ReadOnlySpan<char> text, int pos)
    {
        if (pos == text.Length)
        {
            return ("", false);
        }
        var quote = text[pos];
        if (quote != '\'' && quote != '"')
        {
            return ("", false);
        }
        pos++;
        var start = pos;
        while (pos < text.Length && text[pos] != quote)
        {
            pos++;
        }
        if (pos == text.Length)
        {
            return ("", false);
        }
        return (text[start..pos].ToString(), true);
    }

    internal void processPragmasIntoFields(SourceFile context)
    {
        context.CheckJsDirective = null;
        context.ReferencedFiles = null;
        context.TypeReferenceDirectives = null;
        context.LibReferenceDirectives = null;
        // context.AmdDependencies = nil
        if (context.Pragmas == null)
        {
            return;
        }
        foreach (var pragma in context.Pragmas)
        {
            switch (pragma.Name)
            {
                case "reference":
                {
                    PragmaArgument types = default, lib = default, path = default, resolutionMode = default, preserve = default, noDefaultLib = default;
                    var typesOk = pragma.Args != null && pragma.Args.TryGetValue("types", out types);
                    var libOk = pragma.Args != null && pragma.Args.TryGetValue("lib", out lib);
                    var pathOk = pragma.Args != null && pragma.Args.TryGetValue("path", out path);
                    var resolutionModeOk = pragma.Args != null && pragma.Args.TryGetValue("resolution-mode", out resolutionMode);
                    var preserveOk = pragma.Args != null && pragma.Args.TryGetValue("preserve", out preserve);
                    var noDefaultLibOk = pragma.Args != null && pragma.Args.TryGetValue("no-default-lib", out noDefaultLib);
                    if (noDefaultLibOk && noDefaultLib.Value == "true")
                    {
                        // Ignored.
                    }
                    else if (typesOk)
                    {
                        var parsed = default(ModuleKind);
                        if (resolutionModeOk)
                        {
                            parsed = parseResolutionMode(resolutionMode.Value, resolutionMode.Pos(), resolutionMode.End());
                        }
                        (context.TypeReferenceDirectives ??= new()).Add(new FileReference
                        {
                            TextRange = types.TextRange,
                            FileName = types.Value,
                            ResolutionMode = parsed,
                            Preserve = preserveOk && preserve.Value == "true",
                        });
                    }
                    else if (libOk)
                    {
                        (context.LibReferenceDirectives ??= new()).Add(new FileReference
                        {
                            TextRange = lib.TextRange,
                            FileName = lib.Value,
                            Preserve = preserveOk && preserve.Value == "true",
                        });
                    }
                    else if (pathOk)
                    {
                        (context.ReferencedFiles ??= new()).Add(new FileReference
                        {
                            TextRange = path.TextRange,
                            FileName = path.Value,
                            Preserve = preserveOk && preserve.Value == "true",
                        });
                    }
                    else
                    {
                        parseErrorAtRange(pragma.CommentRange.TextRange, Diagnostics.Invalid_reference_directive_syntax);
                    }
                    break;
                }
                case "ts-check":
                case "ts-nocheck":
                    // _last_ of either nocheck or check in a file is the "winner"
                    if (context.CheckJsDirective == null || pragma.CommentRange.Pos() > context.CheckJsDirective.Value.Range.Pos())
                    {
                        context.CheckJsDirective = new CheckJsDirective
                        {
                            Enabled = pragma.Name == "ts-check",
                            Range = pragma.CommentRange,
                        };
                    }
                    break;
                case "jsx":
                case "jsxfrag":
                case "jsximportsource":
                case "jsxruntime":
                    // Nothing to do here
                    break;
                default:
                    throw new InvalidOperationException("Unhandled pragma kind: " + pragma.Name);
            }
        }
    }

    internal ModuleKind parseResolutionMode(string mode, int pos, int end)
    {
        if (mode == "import")
        {
            return ModuleKind.ESNext;
        }
        if (mode == "require")
        {
            return ModuleKind.CommonJS;
        }
        parseErrorAt(pos, end, Diagnostics.X_resolution_mode_should_be_either_require_or_import);
        return default;
    }

    internal void jsErrorAtRange(TextRange loc, Message message, params ReadOnlySpan<object> args) =>
        jsDiagnostics.Add(NewDiagnostic(null, CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceText, loc.Pos), loc.End), message, args));

    internal void checkJSDecoratorSyntax(Node node)
    {
        var modifiers = node.ModifierNodes();
        if (modifiers == null || modifiers.Length == 0)
        {
            return;
        }

        if (CanHaveIllegalDecorators(node))
        {
            foreach (var modifier in modifiers)
            {
                if (IsDecorator(modifier))
                {
                    jsErrorAtRange(modifier.Loc, Diagnostics.Decorators_are_not_valid_here);
                    break;
                }
            }
        }
        else if (CanHaveDecorators(node))
        {
            var decoratorIndex = CoreUtil.FindIndex(modifiers, IsDecorator);
            if (decoratorIndex >= 0)
            {
                if (IsClassDeclaration(node))
                {
                    var exportIndex = CoreUtil.FindIndex(modifiers, isExportModifier);
                    if (exportIndex >= 0)
                    {
                        var defaultIndex = CoreUtil.FindIndex(modifiers, static m => m.Kind == Kind.DefaultKeyword);
                        if (decoratorIndex > exportIndex && defaultIndex >= 0 && decoratorIndex < defaultIndex)
                        {
                            // Decorator between `export` and `default`
                            jsErrorAtRange(modifiers[decoratorIndex].Loc, Diagnostics.Decorators_are_not_valid_here);
                        }
                        else if (decoratorIndex < exportIndex)
                        {
                            // Find a trailing decorator after the export keyword
                            var trailingDecoratorIndex = -1;
                            for (var i = exportIndex; i < modifiers.Length; i++)
                            {
                                if (IsDecorator(modifiers[i]))
                                {
                                    trailingDecoratorIndex = i;
                                    break;
                                }
                            }
                            if (trailingDecoratorIndex >= 0)
                            {
                                var diag = NewDiagnostic(
                                    null,
                                    CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceText, modifiers[trailingDecoratorIndex].Loc.Pos), modifiers[trailingDecoratorIndex].Loc.End),
                                    Diagnostics.Decorators_may_not_appear_after_export_or_export_default_if_they_also_appear_before_export);
                                diag.AddRelatedInfo(NewDiagnostic(
                                    null,
                                    CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceText, modifiers[decoratorIndex].Loc.Pos), modifiers[decoratorIndex].Loc.End),
                                    Diagnostics.Decorator_used_before_export_here));
                                jsDiagnostics.Add(diag);
                            }
                        }
                    }
                }
            }
        }
    }

    private static bool isNotReparsed(Node n) => (n.Flags & NodeFlags.Reparsed) == 0;

    internal Node checkJSSyntax(Node node)
    {
        if ((node.Flags & NodeFlags.JavaScriptFile) == 0 || (node.Flags & (NodeFlags.JSDoc | NodeFlags.Reparsed)) != 0)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.Parameter:
            case Kind.PropertyDeclaration:
            case Kind.MethodDeclaration:
            {
                var questionToken = node.QuestionToken();
                if (questionToken != null && (questionToken.Flags & NodeFlags.Reparsed) == 0 && IsQuestionToken(questionToken))
                {
                    jsErrorAtRange(questionToken.Loc, Diagnostics.The_0_modifier_can_only_be_used_in_TypeScript_files, "?");
                }
                goto case Kind.MethodSignature;
            }
            case Kind.MethodSignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
            case Kind.ArrowFunction:
            case Kind.VariableDeclaration:
            case Kind.IndexSignature:
            {
                if (IsFunctionLike(node) && node.Body() == null)
                {
                    jsErrorAtRange(node.Loc, Diagnostics.Signature_declarations_can_only_be_used_in_TypeScript_files);
                }
                else
                {
                    var t = node.Type();
                    if (t != null && (t.Flags & NodeFlags.Reparsed) == 0)
                    {
                        jsErrorAtRange(t.Loc, Diagnostics.Type_annotations_can_only_be_used_in_TypeScript_files);
                    }
                }
                break;
            }
            case Kind.ImportDeclaration:
            {
                var clause = node.ImportClause();
                if (clause != null && clause.IsTypeOnly())
                {
                    jsErrorAtRange(node.Loc, Diagnostics.X_0_declarations_can_only_be_used_in_TypeScript_files, "import type");
                }
                break;
            }
            case Kind.ExportDeclaration:
                if (node.IsTypeOnly())
                {
                    jsErrorAtRange(node.Loc, Diagnostics.X_0_declarations_can_only_be_used_in_TypeScript_files, "export type");
                }
                break;
            case Kind.ImportSpecifier:
                if (node.IsTypeOnly())
                {
                    jsErrorAtRange(node.Loc, Diagnostics.X_0_declarations_can_only_be_used_in_TypeScript_files, "import...type");
                }
                break;
            case Kind.ExportSpecifier:
                if (node.IsTypeOnly())
                {
                    jsErrorAtRange(node.Loc, Diagnostics.X_0_declarations_can_only_be_used_in_TypeScript_files, "export...type");
                }
                break;
            case Kind.ImportEqualsDeclaration:
                jsErrorAtRange(node.Loc, Diagnostics.X_import_can_only_be_used_in_TypeScript_files);
                break;
            case Kind.ExportAssignment:
                if (node.AsExportAssignment().IsExportEquals)
                {
                    jsErrorAtRange(node.Loc, Diagnostics.X_export_can_only_be_used_in_TypeScript_files);
                }
                break;
            case Kind.HeritageClause:
                if (node.AsHeritageClause().Token == Kind.ImplementsKeyword)
                {
                    jsErrorAtRange(node.Loc, Diagnostics.X_implements_clauses_can_only_be_used_in_TypeScript_files);
                }
                break;
            case Kind.InterfaceDeclaration:
                jsErrorAtRange(node.Name().Loc, Diagnostics.X_0_declarations_can_only_be_used_in_TypeScript_files, "interface");
                break;
            case Kind.ModuleDeclaration:
                jsErrorAtRange(node.Name().Loc, Diagnostics.X_0_declarations_can_only_be_used_in_TypeScript_files, ScannerUtil.TokenToString(node.AsModuleDeclaration().Keyword));
                break;
            case Kind.TypeAliasDeclaration:
                jsErrorAtRange(node.Name().Loc, Diagnostics.Type_aliases_can_only_be_used_in_TypeScript_files);
                break;
            case Kind.EnumDeclaration:
                jsErrorAtRange(node.Name().Loc, Diagnostics.X_0_declarations_can_only_be_used_in_TypeScript_files, "enum");
                break;
            case Kind.NonNullExpression:
                jsErrorAtRange(node.Loc, Diagnostics.Non_null_assertions_can_only_be_used_in_TypeScript_files);
                break;
            case Kind.AsExpression:
                jsErrorAtRange(node.Type().Loc, Diagnostics.Type_assertion_expressions_can_only_be_used_in_TypeScript_files);
                break;
            case Kind.SatisfiesExpression:
                jsErrorAtRange(node.Type().Loc, Diagnostics.Type_satisfaction_expressions_can_only_be_used_in_TypeScript_files);
                break;
        }
        // Check decorator placement in JS files
        checkJSDecoratorSyntax(node);
        // Check absence of type parameters, type arguments and non-JavaScript modifiers
        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.MethodDeclaration:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
            case Kind.ArrowFunction:
            {
                var list = node.TypeParameterList();
                if (list != null && CoreUtil.Some<Node>(list.Nodes, isNotReparsed))
                {
                    jsErrorAtRange(list.Loc, Diagnostics.Type_parameter_declarations_can_only_be_used_in_TypeScript_files);
                }
                goto case Kind.VariableStatement;
            }
            case Kind.VariableStatement:
            case Kind.PropertyDeclaration:
            {
                var modifierNodes = node.ModifierNodes();
                if (modifierNodes != null)
                {
                    foreach (var modifier in modifierNodes)
                    {
                        if ((modifier.Flags & NodeFlags.Reparsed) == 0 && modifier.Kind != Kind.Decorator && (ModifierToFlag(modifier.Kind) & ModifierFlags.JavaScript) == 0)
                        {
                            jsErrorAtRange(modifier.Loc, Diagnostics.The_0_modifier_can_only_be_used_in_TypeScript_files, ScannerUtil.TokenToString(modifier.Kind));
                        }
                    }
                }
                break;
            }
            case Kind.Parameter:
            {
                var modifierNodes = node.ModifierNodes();
                if (modifierNodes != null && CoreUtil.Some<Node>(modifierNodes, IsModifier))
                {
                    jsErrorAtRange(node.Modifiers().Loc, Diagnostics.Parameter_modifiers_can_only_be_used_in_TypeScript_files);
                }
                break;
            }
            case Kind.CallExpression:
            case Kind.NewExpression:
            case Kind.ExpressionWithTypeArguments:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxOpeningElement:
            case Kind.TaggedTemplateExpression:
            {
                var list = node.TypeArgumentList();
                if (list != null && CoreUtil.Some<Node>(list.Nodes, isNotReparsed))
                {
                    jsErrorAtRange(list.Loc, Diagnostics.Type_arguments_can_only_be_used_in_TypeScript_files);
                }
                break;
            }
        }
        return node;
    }
}

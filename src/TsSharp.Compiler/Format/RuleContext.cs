// Ported from TypeScript v7.1.2: tsc/internal/format/rulecontext.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Scanning;

namespace TsSharp.Formatting;

///
/// Contexts
///

/// <summary>
/// The settings predicates of the rules (Go: closures made by <c>isOptionEnabled(insertSpaceAfterCommaDelimiterOption)</c>
/// and its siblings). Each value names one option state; "Not" values are <c>isOptionDisabledOrUndefined</c>.
/// </summary>
[Flags]
internal enum OptionFacts : ulong
{
    None = 0,
    SpaceAfterConstructor = 1UL << 0,
    NotSpaceAfterConstructor = 1UL << 1,
    SpaceAfterCommaDelimiter = 1UL << 2,
    NotSpaceAfterCommaDelimiter = 1UL << 3,
    SpaceAfterFunctionKeywordForAnonymousFunctions = 1UL << 4,
    NotSpaceAfterFunctionKeywordForAnonymousFunctions = 1UL << 5,
    SpaceAfterKeywordsInControlFlowStatements = 1UL << 6,
    NotSpaceAfterKeywordsInControlFlowStatements = 1UL << 7,
    SpaceInNonemptyParenthesis = 1UL << 8,
    NotSpaceInNonemptyParenthesis = 1UL << 9,
    SpaceInNonemptyBrackets = 1UL << 10,
    NotSpaceInNonemptyBrackets = 1UL << 11,
    SpaceInNonemptyBracesOrUndefined = 1UL << 12, // isOptionEnabledOrUndefined
    SpaceInNonemptyBracesDisabled = 1UL << 13, // isOptionDisabled
    SpaceInEmptyBraces = 1UL << 14,
    SpaceInEmptyBracesDisabled = 1UL << 15, // isOptionDisabled
    SpaceInTemplateStringBraces = 1UL << 16,
    NotSpaceInTemplateStringBraces = 1UL << 17,
    SpaceInJsxExpressionBraces = 1UL << 18,
    NotSpaceInJsxExpressionBraces = 1UL << 19,
    SpaceAfterSemicolonInForStatements = 1UL << 20,
    NotSpaceAfterSemicolonInForStatements = 1UL << 21,
    SpaceAroundBinaryOperators = 1UL << 22,
    NotSpaceAroundBinaryOperators = 1UL << 23,
    SpaceBeforeFunctionParenthesis = 1UL << 24,
    NotSpaceBeforeFunctionParenthesis = 1UL << 25,
    OpenBraceOnNewLineForControlBlocks = 1UL << 26,
    NotOpenBraceOnNewLineForControlBlocks = 1UL << 27,
    OpenBraceOnNewLineForFunctions = 1UL << 28,
    NotOpenBraceOnNewLineForFunctions = 1UL << 29,
    SpaceAfterTypeAssertion = 1UL << 30,
    NotSpaceAfterTypeAssertion = 1UL << 31,
    SpaceBeforeTypeAnnotation = 1UL << 32,
    NotSpaceBeforeTypeAnnotation = 1UL << 33,
    SemicolonsRemove = 1UL << 34,
    SemicolonsInsert = 1UL << 35,
}

/// <summary>
/// The predicates on the token pair (Go: the <c>func(*FormattingContext) bool</c> functions of this file). They are
/// numbered from cheap to expensive, the order <see cref="FormattingContext.Satisfies"/> evaluates them in.
/// </summary>
[Flags]
internal enum ContextFacts : ulong
{
    None = 0,

    // Facts about the kind of the context node, looked up in a table (see getContextNodeKindFacts).
    For = 1UL << 0,
    NotFor = 1UL << 1,
    NotTypeAnnotation = 1UL << 2,
    TypeAnnotation = 1UL << 3,
    ConditionalOperator = 1UL << 4,
    FunctionDecl = 1UL << 5,
    NotFunctionDecl = 1UL << 6,
    FunctionDeclarationOrFunctionExpression = 1UL << 7,
    TypeScriptDeclWithBlock = 1UL << 8,
    ControlDecl = 1UL << 9,
    Object = 1UL << 10,
    FunctionCallOrNew = 1UL << 11,
    ArrowFunction = 1UL << 12,
    ImportType = 1UL << 13,
    NonJsxText = 1UL << 14,
    NonJsxElementOrFragment = 1UL << 15,
    JsxExpression = 1UL << 16,
    JsxAttribute = 1UL << 17,
    JsxSelfClosingElement = 1UL << 18,
    ModuleDecl = 1UL << 19,
    ObjectType = 1UL << 20,
    ConstructorSignature = 1UL << 21,
    TypeAssertion = 1UL << 22,
    NonTypeAssertion = 1UL << 23,
    NonNullAssertion = 1UL << 24,
    NotStatementCondition = 1UL << 25,
    ContextNodeKindFacts = (1UL << 26) - 1,

    // Facts about the token pair.
    TokensAreOnSameLine = 1UL << 26,
    NonJsxSameLineToken = TokensAreOnSameLine | NonJsxText,
    PreviousTokenNotComma = 1UL << 27,
    NextTokenNotCloseBracket = 1UL << 28,
    NextTokenNotCloseParen = 1UL << 29,
    NotFormatOnEnter = 1UL << 30,
    NextTokenParentJsxAttribute = 1UL << 31,
    NextTokenParentNotJsxNamespacedName = 1UL << 32,
    NextTokenParentJsxNamespacedName = 1UL << 33,
    BinaryOp = 1UL << 34,
    NotBinaryOp = 1UL << 35,
    AfterCodeBlock = 1UL << 36,
    VoidOp = 1UL << 37,
    YieldOrYieldStarWithOperand = 1UL << 38,
    TypeArgumentOrParameterOrAssertion = 1UL << 39,
    BeforeBlock = 1UL << 40,
    NotBeforeBlockInFunctionDeclaration = 1UL << 41,
    SameLineTokenOrBeforeBlock = 1UL << 42,
    NotOpenBraceOnNewLineForControlBlocksOrTokensOnSameLine = 1UL << 43,
    NotOpenBraceOnNewLineForFunctionsOrTokensOnSameLine = 1UL << 44,
    NonOptionalProperty = 1UL << 45,
    NotPropertyAccessOnIntegerLiteral = 1UL << 46,
    EndOfDecoratorContextOnSameLine = 1UL << 47,
    StartOfVariableDeclarationList = 1UL << 48,
    BraceWrapped = 1UL << 49,
    BeforeMultilineBlock = 1UL << 50,
    MultilineBlock = 1UL << 51,
    SemicolonDeletion = 1UL << 52,
    SemicolonInsertion = 1UL << 53,
}

public static partial class FormatUtil
{
    /// <summary>Evaluates every settings predicate (Go evaluates them again for every rule and token pair).</summary>
    internal static OptionFacts getOptionFacts(FormatCodeSettings options)
    {
        static OptionFacts Choose(Tristate option, OptionFacts enabled, OptionFacts disabledOrUndefined) =>
            option.IsTrue() ? enabled : disabledOrUndefined;

        return Choose(options.InsertSpaceAfterConstructor, OptionFacts.SpaceAfterConstructor, OptionFacts.NotSpaceAfterConstructor)
            | Choose(options.InsertSpaceAfterCommaDelimiter, OptionFacts.SpaceAfterCommaDelimiter, OptionFacts.NotSpaceAfterCommaDelimiter)
            | Choose(options.InsertSpaceAfterFunctionKeywordForAnonymousFunctions, OptionFacts.SpaceAfterFunctionKeywordForAnonymousFunctions, OptionFacts.NotSpaceAfterFunctionKeywordForAnonymousFunctions)
            | Choose(options.InsertSpaceAfterKeywordsInControlFlowStatements, OptionFacts.SpaceAfterKeywordsInControlFlowStatements, OptionFacts.NotSpaceAfterKeywordsInControlFlowStatements)
            | Choose(options.InsertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis, OptionFacts.SpaceInNonemptyParenthesis, OptionFacts.NotSpaceInNonemptyParenthesis)
            | Choose(options.InsertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets, OptionFacts.SpaceInNonemptyBrackets, OptionFacts.NotSpaceInNonemptyBrackets)
            | (options.InsertSpaceAfterOpeningAndBeforeClosingNonemptyBraces.IsTrueOrUnknown() ? OptionFacts.SpaceInNonemptyBracesOrUndefined : OptionFacts.SpaceInNonemptyBracesDisabled)
            | (options.InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces.IsTrue() ? OptionFacts.SpaceInEmptyBraces : OptionFacts.None)
            | (options.InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces.IsFalse() ? OptionFacts.SpaceInEmptyBracesDisabled : OptionFacts.None)
            | Choose(options.InsertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces, OptionFacts.SpaceInTemplateStringBraces, OptionFacts.NotSpaceInTemplateStringBraces)
            | Choose(options.InsertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces, OptionFacts.SpaceInJsxExpressionBraces, OptionFacts.NotSpaceInJsxExpressionBraces)
            | Choose(options.InsertSpaceAfterSemicolonInForStatements, OptionFacts.SpaceAfterSemicolonInForStatements, OptionFacts.NotSpaceAfterSemicolonInForStatements)
            | Choose(options.InsertSpaceBeforeAndAfterBinaryOperators, OptionFacts.SpaceAroundBinaryOperators, OptionFacts.NotSpaceAroundBinaryOperators)
            | Choose(options.InsertSpaceBeforeFunctionParenthesis, OptionFacts.SpaceBeforeFunctionParenthesis, OptionFacts.NotSpaceBeforeFunctionParenthesis)
            | Choose(options.PlaceOpenBraceOnNewLineForControlBlocks, OptionFacts.OpenBraceOnNewLineForControlBlocks, OptionFacts.NotOpenBraceOnNewLineForControlBlocks)
            | Choose(options.PlaceOpenBraceOnNewLineForFunctions, OptionFacts.OpenBraceOnNewLineForFunctions, OptionFacts.NotOpenBraceOnNewLineForFunctions)
            | Choose(options.InsertSpaceAfterTypeAssertion, OptionFacts.SpaceAfterTypeAssertion, OptionFacts.NotSpaceAfterTypeAssertion)
            | Choose(options.InsertSpaceBeforeTypeAnnotation, OptionFacts.SpaceBeforeTypeAnnotation, OptionFacts.NotSpaceBeforeTypeAnnotation)
            | (options.Semicolons == SemicolonPreference.Remove ? OptionFacts.SemicolonsRemove : OptionFacts.None)
            | (options.Semicolons == SemicolonPreference.Insert ? OptionFacts.SemicolonsInsert : OptionFacts.None);
    }

    /// <summary>
    /// The predicates that look at nothing but <c>context.contextNode.Kind</c>, for one kind. Evaluated once per kind
    /// when the rules are indexed; Go calls the function named on the right for every rule and token pair.
    /// </summary>
    internal static ContextFacts getContextNodeKindFacts(Kind kind)
    {
        static ContextFacts If(bool condition, ContextFacts fact) => condition ? fact : ContextFacts.None;

        var isFor = kind == Kind.ForStatement;
        var isTypeAnnotation = kind is Kind.PropertyDeclaration or Kind.PropertySignature or Kind.Parameter or Kind.VariableDeclaration ||
            AstUtil.IsFunctionLikeKind(kind);
        var isFunctionDecl = isFunctionDeclContext(kind);
        var isStatementCondition = kind is Kind.IfStatement or Kind.ForStatement or Kind.ForInStatement or Kind.ForOfStatement or Kind.DoStatement or Kind.WhileStatement;

        return If(isFor, ContextFacts.For) // isForContext
            | If(!isFor, ContextFacts.NotFor) // isNotForContext
            | If(isTypeAnnotation, ContextFacts.TypeAnnotation) // isTypeAnnotationContext
            | If(!isTypeAnnotation, ContextFacts.NotTypeAnnotation) // isNotTypeAnnotationContext
            | If(kind is Kind.ConditionalExpression or Kind.ConditionalType, ContextFacts.ConditionalOperator) // isConditionalOperatorContext
            | If(isFunctionDecl, ContextFacts.FunctionDecl) // isFunctionDeclContext
            | If(!isFunctionDecl, ContextFacts.NotFunctionDecl) // isNotFunctionDeclContext
            | If(kind is Kind.FunctionDeclaration or Kind.FunctionExpression, ContextFacts.FunctionDeclarationOrFunctionExpression) // isFunctionDeclarationOrFunctionExpressionContext
            | If(nodeIsTypeScriptDeclWithBlockContext(kind), ContextFacts.TypeScriptDeclWithBlock) // isTypeScriptDeclWithBlockContext
            | If(isControlDeclContext(kind), ContextFacts.ControlDecl) // isControlDeclContext
            | If(kind == Kind.ObjectLiteralExpression, ContextFacts.Object) // isObjectContext
            | If(kind is Kind.CallExpression or Kind.NewExpression, ContextFacts.FunctionCallOrNew) // isFunctionCallOrNewContext
            | If(kind == Kind.ArrowFunction, ContextFacts.ArrowFunction) // isArrowFunctionContext
            | If(kind == Kind.ImportType, ContextFacts.ImportType) // isImportTypeContext
            | If(kind != Kind.JsxText, ContextFacts.NonJsxText) // isNonJsxTextContext
            | If(kind is not (Kind.JsxElement or Kind.JsxFragment), ContextFacts.NonJsxElementOrFragment) // isNonJsxElementOrFragmentContext
            | If(kind is Kind.JsxExpression or Kind.JsxSpreadAttribute, ContextFacts.JsxExpression) // isJsxExpressionContext
            | If(kind == Kind.JsxAttribute, ContextFacts.JsxAttribute) // isJsxAttributeContext
            | If(kind == Kind.JsxSelfClosingElement, ContextFacts.JsxSelfClosingElement) // isJsxSelfClosingElementContext
            | If(kind == Kind.ModuleDeclaration, ContextFacts.ModuleDecl) // isModuleDeclContext
            | If(kind == Kind.TypeLiteral, ContextFacts.ObjectType) // isObjectTypeContext
            | If(kind == Kind.ConstructSignature, ContextFacts.ConstructorSignature) // isConstructorSignatureContext
            | If(kind == Kind.TypeAssertionExpression, ContextFacts.TypeAssertion) // isTypeAssertionContext
            | If(kind != Kind.TypeAssertionExpression, ContextFacts.NonTypeAssertion) // isNonTypeAssertionContext
            | If(kind == Kind.NonNullExpression, ContextFacts.NonNullAssertion) // isNonNullAssertionContext
            | If(!isStatementCondition, ContextFacts.NotStatementCondition); // isNotStatementConditionContext
    }

    // IMPORTANT!!! This method must return true ONLY for nodes with open and close braces as immediate children
    internal static bool nodeIsBlockContext(Kind kind)
    {
        if (nodeIsTypeScriptDeclWithBlockContext(kind))
        {
            // This means we are in a context that looks like a block to the user, but in the grammar is actually not a node (it's a class, module, enum, object type literal, etc).
            return true;
        }

        return kind is Kind.Block or Kind.CaseBlock or Kind.ObjectLiteralExpression or Kind.ModuleBlock;
    }

    internal static bool isFunctionDeclContext(Kind kind)
    {
        switch (kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            // case Kind.MemberFunctionDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            // case Kind.MethodSignature:
            case Kind.CallSignature:
            case Kind.FunctionExpression:
            case Kind.Constructor:
            case Kind.ArrowFunction:
            // case Kind.ConstructorDeclaration:
            // case Kind.SimpleArrowFunctionExpression:
            // case Kind.ParenthesizedArrowFunctionExpression:
            case Kind.InterfaceDeclaration: // This one is not truly a function, but for formatting purposes, it acts just like one
                return true;
        }

        return false;
    }

    private static bool nodeIsTypeScriptDeclWithBlockContext(Kind kind)
    {
        switch (kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.EnumDeclaration:
            case Kind.TypeLiteral:
            case Kind.ModuleDeclaration:
            case Kind.ExportDeclaration:
            case Kind.NamedExports:
            case Kind.ImportDeclaration:
            case Kind.NamedImports:
                return true;
        }

        return false;
    }

    private static bool isControlDeclContext(Kind kind)
    {
        switch (kind)
        {
            case Kind.IfStatement:
            case Kind.SwitchStatement:
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.WhileStatement:
            case Kind.TryStatement:
            case Kind.DoStatement:
            case Kind.WithStatement:
            // TODO
            // case Kind.ElseClause:
            case Kind.CatchClause:
                return true;

            default:
                return false;
        }
    }
}

public sealed partial class FormattingContext
{
    // The predicates evaluated for the current token pair, and those of them that hold.
    private ContextFacts _knownFacts;
    private ContextFacts _facts;

    /// <summary>
    /// Whether all of <paramref name="required"/> hold for the current pair. The caller has already filtered the rules
    /// by the facts of the context node's kind.
    /// </summary>
    internal bool Satisfies(ContextFacts required)
    {
        required &= ~ContextFacts.ContextNodeKindFacts;
        if ((required & _knownFacts & ~_facts) != 0)
        {
            return false;
        }
        for (var pending = (ulong)(required & ~_knownFacts); pending != 0; pending &= pending - 1)
        {
            var fact = (ContextFacts)(pending & (~pending + 1));
            _knownFacts |= fact;
            if (!Evaluate(fact))
            {
                return false;
            }
            _facts |= fact;
        }
        return true;
    }

    private bool Evaluate(ContextFacts fact)
    {
        switch (fact)
        {
            case ContextFacts.TokensAreOnSameLine:
                return TokensAreOnSameLine();
            case ContextFacts.PreviousTokenNotComma:
                return currentTokenSpan.Kind != Kind.CommaToken;
            case ContextFacts.NextTokenNotCloseBracket:
                return nextTokenSpan.Kind != Kind.CloseBracketToken;
            case ContextFacts.NextTokenNotCloseParen:
                return nextTokenSpan.Kind != Kind.CloseParenToken;
            case ContextFacts.NotFormatOnEnter:
                return FormattingRequestKind != FormatRequestKind.FormatOnEnter;
            case ContextFacts.NextTokenParentJsxAttribute:
                return nextTokenParent.Kind == Kind.JsxAttribute || (nextTokenParent.Kind == Kind.JsxNamespacedName && nextTokenParent.Parent.Kind == Kind.JsxAttribute);
            case ContextFacts.NextTokenParentNotJsxNamespacedName:
                return nextTokenParent.Kind != Kind.JsxNamespacedName;
            case ContextFacts.NextTokenParentJsxNamespacedName:
                return nextTokenParent.Kind == Kind.JsxNamespacedName;
            case ContextFacts.BinaryOp:
                return isBinaryOpContext();
            case ContextFacts.NotBinaryOp:
                return !isBinaryOpContext();
            case ContextFacts.AfterCodeBlock:
                return isAfterCodeBlockContext();
            case ContextFacts.VoidOp:
                return currentTokenSpan.Kind == Kind.VoidKeyword && currentTokenParent.Kind == Kind.VoidExpression;
            case ContextFacts.YieldOrYieldStarWithOperand:
                return contextNode.Kind == Kind.YieldExpression && contextNode.Expression() != null;
            case ContextFacts.TypeArgumentOrParameterOrAssertion:
                return isTypeArgumentOrParameterOrAssertion(currentTokenSpan, currentTokenParent) ||
                    isTypeArgumentOrParameterOrAssertion(nextTokenSpan, nextTokenParent);
            case ContextFacts.BeforeBlock:
                return isBeforeBlockContext();
            case ContextFacts.NotBeforeBlockInFunctionDeclaration:
                return !FormatUtil.isFunctionDeclContext(contextNode.Kind) && !isBeforeBlockContext();
            case ContextFacts.SameLineTokenOrBeforeBlock:
                return TokensAreOnSameLine() || isBeforeBlockContext();
            case ContextFacts.NotOpenBraceOnNewLineForControlBlocksOrTokensOnSameLine:
                return Options.PlaceOpenBraceOnNewLineForControlBlocks.IsFalseOrUnknown() || TokensAreOnSameLine();
            case ContextFacts.NotOpenBraceOnNewLineForFunctionsOrTokensOnSameLine:
                return Options.PlaceOpenBraceOnNewLineForFunctions.IsFalseOrUnknown() || TokensAreOnSameLine();
            case ContextFacts.NonOptionalProperty:
                return !(AstUtil.IsPropertyDeclaration(contextNode) && AstUtil.HasQuestionToken(contextNode));
            case ContextFacts.NotPropertyAccessOnIntegerLiteral:
                return isNotPropertyAccessOnIntegerLiteral();
            case ContextFacts.EndOfDecoratorContextOnSameLine:
                return isEndOfDecoratorContextOnSameLine();
            case ContextFacts.StartOfVariableDeclarationList:
                return currentTokenParent.Kind == Kind.VariableDeclarationList &&
                    ScannerUtil.GetTokenPosOfNode(currentTokenParent, SourceFile, false) == currentTokenSpan.Loc.Pos;
            case ContextFacts.BraceWrapped:
                return contextNode.Kind == Kind.ObjectBindingPattern ||
                    contextNode.Kind == Kind.MappedType ||
                    isSingleLineBlockContext();
            case ContextFacts.BeforeMultilineBlock:
                return isBeforeMultilineBlockContext();
            case ContextFacts.MultilineBlock:
                return isMultilineBlockContext();
            case ContextFacts.SemicolonDeletion:
                return isSemicolonDeletionContext();
            case ContextFacts.SemicolonInsertion:
                return LsUtilities.PositionIsASICandidate(currentTokenSpan.Loc.End, currentTokenParent, SourceFile);
        }
        Debug.AssertNever(fact, "unhandled context fact");
        return false;
    }

    private bool isBinaryOpContext()
    {
        switch (contextNode.Kind)
        {
            case Kind.BinaryExpression:
                return contextNode.AsBinaryExpression().OperatorToken.Kind != Kind.CommaToken;
            case Kind.ConditionalExpression:
            case Kind.ConditionalType:
            case Kind.AsExpression:
            case Kind.ExportSpecifier:
            case Kind.ImportSpecifier:
            case Kind.TypePredicate:
            case Kind.UnionType:
            case Kind.IntersectionType:
            case Kind.SatisfiesExpression:
                return true;

            // equals in binding elements func foo([[x, y] = [1, 2]])
            case Kind.BindingElement:
            // equals in type X = ...
            case Kind.TypeAliasDeclaration:
            // equal in import a = module('a');
            case Kind.ImportEqualsDeclaration:
            // equal in export = 1
            case Kind.ExportAssignment:
            // equal in let a = 0
            case Kind.VariableDeclaration:
            // equal in p = 0
            case Kind.Parameter:
            case Kind.EnumMember:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
                return currentTokenSpan.Kind == Kind.EqualsToken || nextTokenSpan.Kind == Kind.EqualsToken;
            // "in" keyword in for (let x in []) { }
            case Kind.ForInStatement:
            // "in" keyword in [P in keyof T] T[P]
            case Kind.TypeParameter:
                return currentTokenSpan.Kind == Kind.InKeyword || nextTokenSpan.Kind == Kind.InKeyword || currentTokenSpan.Kind == Kind.EqualsToken || nextTokenSpan.Kind == Kind.EqualsToken;
            // Technically, "of" is not a binary operator, but format it the same way as "in"
            case Kind.ForOfStatement:
                return currentTokenSpan.Kind == Kind.OfKeyword || nextTokenSpan.Kind == Kind.OfKeyword;
        }
        return false;
    }

    // This check is done before an open brace in a control construct, a function, or a typescript block declaration
    private bool isBeforeMultilineBlockContext() => isBeforeBlockContext() && !(NextNodeAllOnSameLine() || NextNodeBlockIsOnOneLine());

    private bool isMultilineBlockContext() => isBlockContext() && !(ContextNodeAllOnSameLine() || ContextNodeBlockIsOnOneLine());

    private bool isSingleLineBlockContext() => isBlockContext() && (ContextNodeAllOnSameLine() || ContextNodeBlockIsOnOneLine());

    private bool isBlockContext() => FormatUtil.nodeIsBlockContext(contextNode.Kind);

    private bool isBeforeBlockContext() => FormatUtil.nodeIsBlockContext(nextTokenParent.Kind);

    private bool isAfterCodeBlockContext()
    {
        switch (currentTokenParent.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.EnumDeclaration:
            case Kind.CatchClause:
            case Kind.ModuleBlock:
            case Kind.SwitchStatement:
                return true;
            case Kind.Block:
                var blockParent = currentTokenParent.Parent;
                // In a codefix scenario, we can't rely on parents being set. So just always return true.
                if (blockParent == null || blockParent.Kind != Kind.ArrowFunction && blockParent.Kind != Kind.FunctionExpression)
                {
                    return true;
                }
                break;
        }
        return false;
    }

    private bool isEndOfDecoratorContextOnSameLine() =>
        TokensAreOnSameLine() &&
        AstUtil.HasDecorators(contextNode) &&
        nodeIsInDecoratorContext(currentTokenParent) &&
        !nodeIsInDecoratorContext(nextTokenParent);

    private static bool nodeIsInDecoratorContext(Node node)
    {
        while (node != null && AstUtil.IsExpression(node))
        {
            node = node.Parent;
        }
        return node != null && node.Kind == Kind.Decorator;
    }

    private static bool isTypeArgumentOrParameterOrAssertion(TextRangeWithKind token, Node parent)
    {
        if (token.Kind != Kind.LessThanToken && token.Kind != Kind.GreaterThanToken)
        {
            return false;
        }
        switch (parent.Kind)
        {
            case Kind.TypeReference:
            case Kind.TypeAssertionExpression:
            case Kind.TypeAliasDeclaration:
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.CallExpression:
            case Kind.NewExpression:
            case Kind.ExpressionWithTypeArguments:
                return true;
            default:
                return false;
        }
    }

    private bool isSemicolonDeletionContext()
    {
        var nextTokenKind = nextTokenSpan.Kind;
        var nextTokenStart = nextTokenSpan.Loc.Pos;
        if (AstUtil.IsTrivia(nextTokenKind))
        {
            Node nextRealToken;
            if (nextTokenParent == currentTokenParent)
            {
                // !!! TODO: very different from strada, but strada's logic here is wonky - find the first ancestor without a parent? that's just the source file.
                nextRealToken = AstNavUtil.FindNextToken(nextTokenParent, SourceFile.AsNode(), SourceFile);
            }
            else
            {
                nextRealToken = LsUtilities.GetFirstToken(nextTokenParent, SourceFile);
            }

            if (nextRealToken == null)
            {
                return true;
            }
            nextTokenKind = nextRealToken.Kind;
            nextTokenStart = ScannerUtil.GetTokenPosOfNode(nextRealToken, SourceFile, false);
        }

        var startLine = ScannerUtil.GetECMALineOfPosition(SourceFile, currentTokenSpan.Loc.Pos);
        var endLine = ScannerUtil.GetECMALineOfPosition(SourceFile, nextTokenStart);
        if (startLine == endLine)
        {
            return nextTokenKind is Kind.CloseBraceToken or Kind.EndOfFile;
        }

        if (nextTokenKind == Kind.SemicolonToken &&
            currentTokenSpan.Kind == Kind.SemicolonToken)
        {
            return true;
        }

        if (nextTokenKind is Kind.SemicolonClassElement or Kind.SemicolonToken)
        {
            return false;
        }

        if (contextNode.Kind is Kind.InterfaceDeclaration or Kind.TypeAliasDeclaration)
        {
            // Can't remove semicolon after `foo`; it would parse as a method declaration:
            //
            // interface I {
            //   foo;
            //   () void
            // }
            return currentTokenParent.Kind != Kind.PropertySignature ||
                currentTokenParent.Type() != null ||
                nextTokenKind != Kind.OpenParenToken;
        }

        if (AstUtil.IsPropertyDeclaration(currentTokenParent))
        {
            return currentTokenParent.Initializer() == null;
        }

        return currentTokenParent.Kind is not (Kind.ForStatement or Kind.EmptyStatement or Kind.SemicolonClassElement) &&
            nextTokenKind is not (Kind.OpenBracketToken
                or Kind.OpenParenToken
                or Kind.PlusToken
                or Kind.MinusToken
                or Kind.SlashToken
                or Kind.RegularExpressionLiteral
                or Kind.CommaToken
                or Kind.TemplateExpression
                or Kind.TemplateHead
                or Kind.NoSubstitutionTemplateLiteral
                or Kind.DotToken);
    }

    private bool isNotPropertyAccessOnIntegerLiteral() =>
        !AstUtil.IsPropertyAccessExpression(contextNode) ||
        !AstUtil.IsNumericLiteral(contextNode.Expression()) ||
        contextNode.Expression().Text().Contains('.');
}

// Ported from TypeScript v7.1.2: tsc/internal/format/rules.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Ast;
using A = TsSharp.Formatting.RuleAction;
using C = TsSharp.Formatting.ContextFacts;
using O = TsSharp.Formatting.OptionFacts;

namespace TsSharp.Formatting;

public static partial class FormatUtil
{
    private static RuleSpec rule(string debugName, TokenRange left, TokenRange right, C context, A action, RuleFlags flags = RuleFlags.None) =>
        new(left, right, new Rule(debugName, O.None, context, action, flags));

    private static RuleSpec rule(string debugName, TokenRange left, TokenRange right, O options, C context, A action, RuleFlags flags = RuleFlags.None) =>
        new(left, right, new Rule(debugName, options, context, action, flags));

    internal static RuleSpec[] getAllRules()
    {
        TokenRange anyToken = TokenRange.FromRange(Kind.FirstToken, Kind.LastToken).Except(Kind.EndOfFile).WithSpecific(false);

        // Every token already includes MultiLineCommentTrivia (Go appends it to a slice whose backing array the next line's
        // append overwrites with EndOfFile; that leaves these rules in the unreachable buckets with EndOfFile on the left).
        TokenRange anyTokenIncludingMultilineComments = anyToken.WithSpecific(true);
        TokenRange anyTokenIncludingEOF = anyToken.Union(Kind.EndOfFile).WithSpecific(true);
        TokenRange keywords = TokenRange.FromRange(Kind.FirstKeyword, Kind.LastKeyword);
        TokenRange binaryOperators = TokenRange.FromRange(Kind.FirstBinaryOperator, Kind.LastBinaryOperator);
        TokenRange binaryKeywordOperators = TokenRange.From(
            Kind.InKeyword,
            Kind.InstanceOfKeyword,
            Kind.OfKeyword,
            Kind.AsKeyword,
            Kind.IsKeyword,
            Kind.SatisfiesKeyword);
        TokenRange unaryPrefixOperators = TokenRange.From(Kind.PlusPlusToken, Kind.MinusToken, Kind.TildeToken, Kind.ExclamationToken);
        TokenRange unaryPrefixExpressions = TokenRange.From(
            Kind.NumericLiteral,
            Kind.BigIntLiteral,
            Kind.Identifier,
            Kind.OpenParenToken,
            Kind.OpenBracketToken,
            Kind.OpenBraceToken,
            Kind.ThisKeyword,
            Kind.NewKeyword);
        TokenRange unaryPreincrementExpressions = TokenRange.From(Kind.Identifier, Kind.OpenParenToken, Kind.ThisKeyword, Kind.NewKeyword);
        TokenRange unaryPostincrementExpressions = TokenRange.From(Kind.Identifier, Kind.CloseParenToken, Kind.CloseBracketToken, Kind.NewKeyword);
        TokenRange unaryPredecrementExpressions = TokenRange.From(Kind.Identifier, Kind.OpenParenToken, Kind.ThisKeyword, Kind.NewKeyword);
        TokenRange unaryPostdecrementExpressions = TokenRange.From(Kind.Identifier, Kind.CloseParenToken, Kind.CloseBracketToken, Kind.NewKeyword);
        TokenRange comments = TokenRange.From(Kind.SingleLineCommentTrivia, Kind.MultiLineCommentTrivia);
        TokenRange typeKeywords = TokenRange.From(
            Kind.AnyKeyword,
            Kind.AssertsKeyword,
            Kind.BigIntKeyword,
            Kind.BooleanKeyword,
            Kind.FalseKeyword,
            Kind.InferKeyword,
            Kind.KeyOfKeyword,
            Kind.NeverKeyword,
            Kind.NullKeyword,
            Kind.NumberKeyword,
            Kind.ObjectKeyword,
            Kind.ReadonlyKeyword,
            Kind.StringKeyword,
            Kind.SymbolKeyword,
            Kind.TypeOfKeyword,
            Kind.TrueKeyword,
            Kind.VoidKeyword,
            Kind.UndefinedKeyword,
            Kind.UniqueKeyword,
            Kind.UnknownKeyword);
        TokenRange typeNames = typeKeywords.Union(Kind.Identifier);

        // Place a space before open brace in a function declaration
        // TypeScript: Function can have return types, which can be made of tons of different token kinds
        TokenRange functionOpenBraceLeftTokenRange = anyTokenIncludingMultilineComments;

        // Place a space before open brace in a TypeScript declaration that has braces as children (class, module, enum, etc)
        TokenRange typeScriptOpenBraceLeftTokenRange = TokenRange.From(Kind.Identifier, Kind.GreaterThanToken, Kind.MultiLineCommentTrivia, Kind.ClassKeyword, Kind.ExportKeyword, Kind.ImportKeyword);

        // Place a space before open brace in a control flow construct
        TokenRange controlOpenBraceLeftTokenRange = TokenRange.From(Kind.CloseParenToken, Kind.MultiLineCommentTrivia, Kind.DoKeyword, Kind.TryKeyword, Kind.FinallyKeyword, Kind.ElseKeyword, Kind.CatchKeyword);

        return
        [
            // These rules are higher in priority than user-configurable
            // Leave comments alone
            rule("IgnoreBeforeComment", anyToken, comments, C.None, A.StopProcessingSpaceActions),
            rule("IgnoreAfterLineComment", Kind.SingleLineCommentTrivia, anyToken, C.None, A.StopProcessingSpaceActions),

            rule("NotSpaceBeforeColon", anyToken, Kind.ColonToken, C.NonJsxSameLineToken | C.NotBinaryOp | C.NotTypeAnnotation, A.DeleteSpace),
            rule("SpaceAfterColon", Kind.ColonToken, anyToken, C.NonJsxSameLineToken | C.NotBinaryOp | C.NextTokenParentNotJsxNamespacedName, A.InsertSpace),
            rule("NoSpaceBeforeQuestionMark", anyToken, Kind.QuestionToken, C.NonJsxSameLineToken | C.NotBinaryOp | C.NotTypeAnnotation, A.DeleteSpace),
            // insert space after '?' only when it is used in conditional operator
            rule("SpaceAfterQuestionMarkInConditionalOperator", Kind.QuestionToken, anyToken, C.NonJsxSameLineToken | C.ConditionalOperator, A.InsertSpace),

            // in other cases there should be no space between '?' and next token
            rule("NoSpaceAfterQuestionMark", Kind.QuestionToken, anyToken, C.NonJsxSameLineToken | C.NonOptionalProperty, A.DeleteSpace),

            rule("NoSpaceBeforeDot", anyToken, TokenRange.From(Kind.DotToken, Kind.QuestionDotToken), C.NonJsxSameLineToken | C.NotPropertyAccessOnIntegerLiteral, A.DeleteSpace),
            rule("NoSpaceAfterDot", TokenRange.From(Kind.DotToken, Kind.QuestionDotToken), anyToken, C.NonJsxSameLineToken, A.DeleteSpace),

            rule("NoSpaceBetweenImportParenInImportType", Kind.ImportKeyword, Kind.OpenParenToken, C.NonJsxSameLineToken | C.ImportType, A.DeleteSpace),

            // Special handling of unary operators.
            // Prefix operators generally shouldn't have a space between
            // them and their target unary expression.
            rule("NoSpaceAfterUnaryPrefixOperator", unaryPrefixOperators, unaryPrefixExpressions, C.NonJsxSameLineToken | C.NotBinaryOp, A.DeleteSpace),
            rule("NoSpaceAfterUnaryPreincrementOperator", Kind.PlusPlusToken, unaryPreincrementExpressions, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceAfterUnaryPredecrementOperator", Kind.MinusMinusToken, unaryPredecrementExpressions, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceBeforeUnaryPostincrementOperator", unaryPostincrementExpressions, Kind.PlusPlusToken, C.NonJsxSameLineToken | C.NotStatementCondition, A.DeleteSpace),
            rule("NoSpaceBeforeUnaryPostdecrementOperator", unaryPostdecrementExpressions, Kind.MinusMinusToken, C.NonJsxSameLineToken | C.NotStatementCondition, A.DeleteSpace),

            // More unary operator special-casing.
            // DevDiv 181814: Be careful when removing leading whitespace
            // around unary operators.  Examples:
            //      1 - -2  --X--> 1--2
            //      a + ++b --X--> a+++b
            rule("SpaceAfterPostincrementWhenFollowedByAdd", Kind.PlusPlusToken, Kind.PlusToken, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("SpaceAfterAddWhenFollowedByUnaryPlus", Kind.PlusToken, Kind.PlusToken, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("SpaceAfterAddWhenFollowedByPreincrement", Kind.PlusToken, Kind.PlusPlusToken, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("SpaceAfterPostdecrementWhenFollowedBySubtract", Kind.MinusMinusToken, Kind.MinusToken, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("SpaceAfterSubtractWhenFollowedByUnaryMinus", Kind.MinusToken, Kind.MinusToken, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("SpaceAfterSubtractWhenFollowedByPredecrement", Kind.MinusToken, Kind.MinusMinusToken, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),

            rule("NoSpaceAfterCloseBrace", Kind.CloseBraceToken, TokenRange.From(Kind.CommaToken, Kind.SemicolonToken), C.NonJsxSameLineToken, A.DeleteSpace),
            // For functions and control block place } on a new line [multi-line rule]
            rule("NewLineBeforeCloseBraceInBlockContext", anyTokenIncludingMultilineComments, Kind.CloseBraceToken, C.MultilineBlock, A.InsertNewLine),

            // Space/new line after }.
            rule("SpaceAfterCloseBrace", Kind.CloseBraceToken, anyToken.Except(Kind.CloseParenToken), C.NonJsxSameLineToken | C.AfterCodeBlock, A.InsertSpace),
            // Special case for (}, else) and (}, while) since else & while tokens are not part of the tree which makes SpaceAfterCloseBrace rule not applied
            // Also should not apply to })
            rule("SpaceBetweenCloseBraceAndElse", Kind.CloseBraceToken, Kind.ElseKeyword, C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceBetweenCloseBraceAndWhile", Kind.CloseBraceToken, Kind.WhileKeyword, C.NonJsxSameLineToken, A.InsertSpace),
            rule("NoSpaceBetweenEmptyBraceBrackets", Kind.OpenBraceToken, Kind.CloseBraceToken, C.NonJsxSameLineToken | C.Object, A.DeleteSpace),

            // Add a space after control dec context if the next character is an open bracket ex: 'if (false)[a, b] = [1, 2];' -> 'if (false) [a, b] = [1, 2];'
            rule("SpaceAfterConditionalClosingParen", Kind.CloseParenToken, Kind.OpenBracketToken, C.ControlDecl, A.InsertSpace),

            rule("NoSpaceBetweenFunctionKeywordAndStar", Kind.FunctionKeyword, Kind.AsteriskToken, C.FunctionDeclarationOrFunctionExpression, A.DeleteSpace),
            rule("SpaceAfterStarInGeneratorDeclaration", Kind.AsteriskToken, Kind.Identifier, C.FunctionDeclarationOrFunctionExpression, A.InsertSpace),

            rule("SpaceAfterFunctionInFuncDecl", Kind.FunctionKeyword, anyToken, C.FunctionDecl, A.InsertSpace),
            // Insert new line after { and before } in multi-line contexts.
            rule("NewLineAfterOpenBraceInBlockContext", Kind.OpenBraceToken, anyToken, C.MultilineBlock, A.InsertNewLine),

            // For get/set members, we check for (identifier,identifier) since get/set don't have tokens and they are represented as just an identifier token.
            // Though, we do extra check on the context to make sure we are dealing with get/set node. Example:
            //      get x() {}
            //      set x(val) {}
            rule("SpaceAfterGetSetInMember", TokenRange.From(Kind.GetKeyword, Kind.SetKeyword), Kind.Identifier, C.FunctionDecl, A.InsertSpace),

            rule("NoSpaceBetweenYieldKeywordAndStar", Kind.YieldKeyword, Kind.AsteriskToken, C.NonJsxSameLineToken | C.YieldOrYieldStarWithOperand, A.DeleteSpace),
            rule("SpaceBetweenYieldOrYieldStarAndOperand", TokenRange.From(Kind.YieldKeyword, Kind.AsteriskToken), anyToken, C.NonJsxSameLineToken | C.YieldOrYieldStarWithOperand, A.InsertSpace),

            rule("NoSpaceBetweenReturnAndSemicolon", Kind.ReturnKeyword, Kind.SemicolonToken, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("SpaceAfterCertainKeywords", TokenRange.From(Kind.VarKeyword, Kind.ThrowKeyword, Kind.NewKeyword, Kind.DeleteKeyword, Kind.ReturnKeyword, Kind.TypeOfKeyword, Kind.AwaitKeyword), anyToken, C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceAfterLetConstInVariableDeclaration", TokenRange.From(Kind.LetKeyword, Kind.ConstKeyword), anyToken, C.NonJsxSameLineToken | C.StartOfVariableDeclarationList, A.InsertSpace),
            rule("NoSpaceBeforeOpenParenInFuncCall", anyToken, Kind.OpenParenToken, C.NonJsxSameLineToken | C.FunctionCallOrNew | C.PreviousTokenNotComma, A.DeleteSpace),

            // Special case for binary operators (that are keywords). For these we have to add a space and shouldn't follow any user options.
            rule("SpaceBeforeBinaryKeywordOperator", anyToken, binaryKeywordOperators, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("SpaceAfterBinaryKeywordOperator", binaryKeywordOperators, anyToken, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),

            rule("SpaceAfterVoidOperator", Kind.VoidKeyword, anyToken, C.NonJsxSameLineToken | C.VoidOp, A.InsertSpace),

            // Async-await
            rule("SpaceBetweenAsyncAndOpenParen", Kind.AsyncKeyword, Kind.OpenParenToken, C.ArrowFunction | C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceBetweenAsyncAndFunctionKeyword", Kind.AsyncKeyword, TokenRange.From(Kind.FunctionKeyword, Kind.Identifier), C.NonJsxSameLineToken, A.InsertSpace),

            // Template string
            rule("NoSpaceBetweenTagAndTemplateString", TokenRange.From(Kind.Identifier, Kind.CloseParenToken), TokenRange.From(Kind.NoSubstitutionTemplateLiteral, Kind.TemplateHead), C.NonJsxSameLineToken, A.DeleteSpace),

            // JSX opening elements
            rule("SpaceBeforeJsxAttribute", anyToken, Kind.Identifier, C.NextTokenParentJsxAttribute | C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceBeforeSlashInJsxOpeningElement", anyToken, Kind.SlashToken, C.JsxSelfClosingElement | C.NonJsxSameLineToken, A.InsertSpace),
            rule("NoSpaceBeforeGreaterThanTokenInJsxOpeningElement", Kind.SlashToken, Kind.GreaterThanToken, C.JsxSelfClosingElement | C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceBeforeEqualInJsxAttribute", anyToken, Kind.EqualsToken, C.JsxAttribute | C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceAfterEqualInJsxAttribute", Kind.EqualsToken, anyToken, C.JsxAttribute | C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceBeforeJsxNamespaceColon", Kind.Identifier, Kind.ColonToken, C.NextTokenParentJsxNamespacedName, A.DeleteSpace),
            rule("NoSpaceAfterJsxNamespaceColon", Kind.ColonToken, Kind.Identifier, C.NextTokenParentJsxNamespacedName, A.DeleteSpace),

            // TypeScript-specific rules
            // Use of module as a function call. e.g.: import m2 = module("m2");
            rule("NoSpaceAfterModuleImport", TokenRange.From(Kind.ModuleKeyword, Kind.RequireKeyword), Kind.OpenParenToken, C.NonJsxSameLineToken, A.DeleteSpace),
            // Add a space around certain TypeScript keywords
            rule("SpaceAfterCertainTypeScriptKeywords", TokenRange.From(Kind.AbstractKeyword, Kind.AccessorKeyword, Kind.ClassKeyword, Kind.DeclareKeyword, Kind.DefaultKeyword, Kind.EnumKeyword, Kind.ExportKeyword, Kind.ExtendsKeyword, Kind.GetKeyword, Kind.ImplementsKeyword, Kind.ImportKeyword, Kind.InterfaceKeyword, Kind.ModuleKeyword, Kind.NamespaceKeyword, Kind.OverrideKeyword, Kind.PrivateKeyword, Kind.PublicKeyword, Kind.ProtectedKeyword, Kind.ReadonlyKeyword, Kind.SetKeyword, Kind.StaticKeyword, Kind.TypeKeyword, Kind.FromKeyword, Kind.KeyOfKeyword, Kind.InferKeyword), anyToken, C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceBeforeCertainTypeScriptKeywords", anyToken, TokenRange.From(Kind.ExtendsKeyword, Kind.ImplementsKeyword, Kind.FromKeyword), C.NonJsxSameLineToken, A.InsertSpace),
            // Treat string literals in module names as identifiers, and add a space between the literal and the opening braces, e.g.: module "m2" {
            rule("SpaceAfterModuleName", Kind.StringLiteral, Kind.OpenBraceToken, C.ModuleDecl, A.InsertSpace),

            // Lambda expressions
            rule("SpaceBeforeArrow", anyToken, Kind.EqualsGreaterThanToken, C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceAfterArrow", Kind.EqualsGreaterThanToken, anyToken, C.NonJsxSameLineToken, A.InsertSpace),

            // Optional parameters and let args
            rule("NoSpaceAfterEllipsis", Kind.DotDotDotToken, Kind.Identifier, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceAfterOptionalParameters", Kind.QuestionToken, TokenRange.From(Kind.CloseParenToken, Kind.CommaToken), C.NonJsxSameLineToken | C.NotBinaryOp, A.DeleteSpace),

            // Remove spaces in empty interface literals. e.g.: x: {}
            rule("NoSpaceBetweenEmptyInterfaceBraceBrackets", Kind.OpenBraceToken, Kind.CloseBraceToken, C.NonJsxSameLineToken | C.ObjectType, A.DeleteSpace),

            // generics and type assertions
            rule("NoSpaceBeforeOpenAngularBracket", typeNames, Kind.LessThanToken, C.NonJsxSameLineToken | C.TypeArgumentOrParameterOrAssertion, A.DeleteSpace),
            rule("NoSpaceBetweenCloseParenAndAngularBracket", Kind.CloseParenToken, Kind.LessThanToken, C.NonJsxSameLineToken | C.TypeArgumentOrParameterOrAssertion, A.DeleteSpace),
            rule("NoSpaceAfterOpenAngularBracket", Kind.LessThanToken, anyToken, C.NonJsxSameLineToken | C.TypeArgumentOrParameterOrAssertion, A.DeleteSpace),
            rule("NoSpaceBeforeCloseAngularBracket", anyToken, Kind.GreaterThanToken, C.NonJsxSameLineToken | C.TypeArgumentOrParameterOrAssertion, A.DeleteSpace),
            rule("NoSpaceAfterCloseAngularBracket", Kind.GreaterThanToken, TokenRange.From(Kind.OpenParenToken, Kind.OpenBracketToken, Kind.GreaterThanToken, Kind.CommaToken), C.NonJsxSameLineToken | C.TypeArgumentOrParameterOrAssertion | C.NotFunctionDecl | C.NonTypeAssertion, A.DeleteSpace),

            // decorators
            rule("SpaceBeforeAt", TokenRange.From(Kind.CloseParenToken, Kind.Identifier), Kind.AtToken, C.NonJsxSameLineToken, A.InsertSpace),
            rule("NoSpaceAfterAt", Kind.AtToken, anyToken, C.NonJsxSameLineToken, A.DeleteSpace),
            // Insert space after @ in decorator
            rule("SpaceAfterDecorator", anyToken, TokenRange.From(Kind.AbstractKeyword, Kind.Identifier, Kind.ExportKeyword, Kind.DefaultKeyword, Kind.ClassKeyword, Kind.StaticKeyword, Kind.PublicKeyword, Kind.PrivateKeyword, Kind.ProtectedKeyword, Kind.GetKeyword, Kind.SetKeyword, Kind.OpenBracketToken, Kind.AsteriskToken), C.EndOfDecoratorContextOnSameLine, A.InsertSpace),

            rule("NoSpaceBeforeNonNullAssertionOperator", anyToken, Kind.ExclamationToken, C.NonJsxSameLineToken | C.NonNullAssertion, A.DeleteSpace),
            rule("NoSpaceAfterNewKeywordOnConstructorSignature", Kind.NewKeyword, Kind.OpenParenToken, C.NonJsxSameLineToken | C.ConstructorSignature, A.DeleteSpace),
            rule("SpaceLessThanAndNonJSXTypeAnnotation", Kind.LessThanToken, Kind.LessThanToken, C.NonJsxSameLineToken, A.InsertSpace),

            // These rules are applied after high priority
            // Treat constructor as an identifier in a function declaration, and remove spaces between constructor and following left parentheses
            rule("SpaceAfterConstructor", Kind.ConstructorKeyword, Kind.OpenParenToken, O.SpaceAfterConstructor, C.NonJsxSameLineToken, A.InsertSpace),
            rule("NoSpaceAfterConstructor", Kind.ConstructorKeyword, Kind.OpenParenToken, O.NotSpaceAfterConstructor, C.NonJsxSameLineToken, A.DeleteSpace),

            rule("SpaceAfterComma", Kind.CommaToken, anyToken, O.SpaceAfterCommaDelimiter, C.NonJsxSameLineToken | C.NonJsxElementOrFragment | C.NextTokenNotCloseBracket | C.NextTokenNotCloseParen, A.InsertSpace),
            rule("NoSpaceAfterComma", Kind.CommaToken, anyToken, O.NotSpaceAfterCommaDelimiter, C.NonJsxSameLineToken | C.NonJsxElementOrFragment, A.DeleteSpace),

            // Insert space after function keyword for anonymous functions
            rule("SpaceAfterAnonymousFunctionKeyword", TokenRange.From(Kind.FunctionKeyword, Kind.AsteriskToken), Kind.OpenParenToken, O.SpaceAfterFunctionKeywordForAnonymousFunctions, C.FunctionDecl, A.InsertSpace),
            rule("NoSpaceAfterAnonymousFunctionKeyword", TokenRange.From(Kind.FunctionKeyword, Kind.AsteriskToken), Kind.OpenParenToken, O.NotSpaceAfterFunctionKeywordForAnonymousFunctions, C.FunctionDecl, A.DeleteSpace),

            // Insert space after keywords in control flow statements
            rule("SpaceAfterKeywordInControl", keywords, Kind.OpenParenToken, O.SpaceAfterKeywordsInControlFlowStatements, C.ControlDecl, A.InsertSpace),
            rule("NoSpaceAfterKeywordInControl", keywords, Kind.OpenParenToken, O.NotSpaceAfterKeywordsInControlFlowStatements, C.ControlDecl, A.DeleteSpace),

            // Insert space after opening and before closing nonempty parenthesis
            rule("SpaceAfterOpenParen", Kind.OpenParenToken, anyToken, O.SpaceInNonemptyParenthesis, C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceBeforeCloseParen", anyToken, Kind.CloseParenToken, O.SpaceInNonemptyParenthesis, C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceBetweenOpenParens", Kind.OpenParenToken, Kind.OpenParenToken, O.SpaceInNonemptyParenthesis, C.NonJsxSameLineToken, A.InsertSpace),
            rule("NoSpaceBetweenParens", Kind.OpenParenToken, Kind.CloseParenToken, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceAfterOpenParen", Kind.OpenParenToken, anyToken, O.NotSpaceInNonemptyParenthesis, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceBeforeCloseParen", anyToken, Kind.CloseParenToken, O.NotSpaceInNonemptyParenthesis, C.NonJsxSameLineToken, A.DeleteSpace),

            // Insert space after opening and before closing nonempty brackets
            rule("SpaceAfterOpenBracket", Kind.OpenBracketToken, anyToken, O.SpaceInNonemptyBrackets, C.NonJsxSameLineToken, A.InsertSpace),
            rule("SpaceBeforeCloseBracket", anyToken, Kind.CloseBracketToken, O.SpaceInNonemptyBrackets, C.NonJsxSameLineToken, A.InsertSpace),
            rule("NoSpaceBetweenBrackets", Kind.OpenBracketToken, Kind.CloseBracketToken, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceAfterOpenBracket", Kind.OpenBracketToken, anyToken, O.NotSpaceInNonemptyBrackets, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceBeforeCloseBracket", anyToken, Kind.CloseBracketToken, O.NotSpaceInNonemptyBrackets, C.NonJsxSameLineToken, A.DeleteSpace),

            // Insert a space after { and before } in single-line contexts, but remove space from empty object literals {}.
            rule("SpaceAfterOpenBrace", Kind.OpenBraceToken, anyToken, O.SpaceInNonemptyBracesOrUndefined, C.BraceWrapped, A.InsertSpace),
            rule("SpaceBeforeCloseBrace", anyToken, Kind.CloseBraceToken, O.SpaceInNonemptyBracesOrUndefined, C.BraceWrapped, A.InsertSpace),
            rule("NoSpaceBetweenEmptyBraceBrackets", Kind.OpenBraceToken, Kind.CloseBraceToken, C.NonJsxSameLineToken | C.Object, A.DeleteSpace),
            rule("NoSpaceAfterOpenBrace", Kind.OpenBraceToken, anyToken, O.SpaceInNonemptyBracesDisabled, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceBeforeCloseBrace", anyToken, Kind.CloseBraceToken, O.SpaceInNonemptyBracesDisabled, C.NonJsxSameLineToken, A.DeleteSpace),

            // Insert a space after opening and before closing empty brace brackets
            rule("SpaceBetweenEmptyBraceBrackets", Kind.OpenBraceToken, Kind.CloseBraceToken, O.SpaceInEmptyBraces, C.None, A.InsertSpace),
            rule("NoSpaceBetweenEmptyBraceBrackets", Kind.OpenBraceToken, Kind.CloseBraceToken, O.SpaceInEmptyBracesDisabled, C.NonJsxSameLineToken, A.DeleteSpace),

            // Insert space after opening and before closing template string braces
            rule("SpaceAfterTemplateHeadAndMiddle", TokenRange.From(Kind.TemplateHead, Kind.TemplateMiddle), anyToken, O.SpaceInTemplateStringBraces, C.NonJsxText, A.InsertSpace, RuleFlags.CanDeleteNewLines),
            rule("SpaceBeforeTemplateMiddleAndTail", anyToken, TokenRange.From(Kind.TemplateMiddle, Kind.TemplateTail), O.SpaceInTemplateStringBraces, C.NonJsxSameLineToken, A.InsertSpace),
            rule("NoSpaceAfterTemplateHeadAndMiddle", TokenRange.From(Kind.TemplateHead, Kind.TemplateMiddle), anyToken, O.NotSpaceInTemplateStringBraces, C.NonJsxText, A.DeleteSpace, RuleFlags.CanDeleteNewLines),
            rule("NoSpaceBeforeTemplateMiddleAndTail", anyToken, TokenRange.From(Kind.TemplateMiddle, Kind.TemplateTail), O.NotSpaceInTemplateStringBraces, C.NonJsxSameLineToken, A.DeleteSpace),

            // No space after { and before } in JSX expression
            rule("SpaceAfterOpenBraceInJsxExpression", Kind.OpenBraceToken, anyToken, O.SpaceInJsxExpressionBraces, C.NonJsxSameLineToken | C.JsxExpression, A.InsertSpace),
            rule("SpaceBeforeCloseBraceInJsxExpression", anyToken, Kind.CloseBraceToken, O.SpaceInJsxExpressionBraces, C.NonJsxSameLineToken | C.JsxExpression, A.InsertSpace),
            rule("NoSpaceAfterOpenBraceInJsxExpression", Kind.OpenBraceToken, anyToken, O.NotSpaceInJsxExpressionBraces, C.NonJsxSameLineToken | C.JsxExpression, A.DeleteSpace),
            rule("NoSpaceBeforeCloseBraceInJsxExpression", anyToken, Kind.CloseBraceToken, O.NotSpaceInJsxExpressionBraces, C.NonJsxSameLineToken | C.JsxExpression, A.DeleteSpace),

            // Insert space after semicolon in for statement
            rule("SpaceAfterSemicolonInFor", Kind.SemicolonToken, anyToken, O.SpaceAfterSemicolonInForStatements, C.NonJsxSameLineToken | C.For, A.InsertSpace),
            rule("NoSpaceAfterSemicolonInFor", Kind.SemicolonToken, anyToken, O.NotSpaceAfterSemicolonInForStatements, C.NonJsxSameLineToken | C.For, A.DeleteSpace),

            // Insert space before and after binary operators
            rule("SpaceBeforeBinaryOperator", anyToken, binaryOperators, O.SpaceAroundBinaryOperators, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("SpaceAfterBinaryOperator", binaryOperators, anyToken, O.SpaceAroundBinaryOperators, C.NonJsxSameLineToken | C.BinaryOp, A.InsertSpace),
            rule("NoSpaceBeforeBinaryOperator", anyToken, binaryOperators, O.NotSpaceAroundBinaryOperators, C.NonJsxSameLineToken | C.BinaryOp, A.DeleteSpace),
            rule("NoSpaceAfterBinaryOperator", binaryOperators, anyToken, O.NotSpaceAroundBinaryOperators, C.NonJsxSameLineToken | C.BinaryOp, A.DeleteSpace),

            rule("SpaceBeforeOpenParenInFuncDecl", anyToken, Kind.OpenParenToken, O.SpaceBeforeFunctionParenthesis, C.NonJsxSameLineToken | C.FunctionDecl, A.InsertSpace),
            rule("NoSpaceBeforeOpenParenInFuncDecl", anyToken, Kind.OpenParenToken, O.NotSpaceBeforeFunctionParenthesis, C.NonJsxSameLineToken | C.FunctionDecl, A.DeleteSpace),

            // Open braces after control block
            rule("NewLineBeforeOpenBraceInControl", controlOpenBraceLeftTokenRange, Kind.OpenBraceToken, O.OpenBraceOnNewLineForControlBlocks, C.ControlDecl | C.BeforeMultilineBlock, A.InsertNewLine, RuleFlags.CanDeleteNewLines),

            // Open braces after function
            // TypeScript: Function can have return types, which can be made of tons of different token kinds
            rule("NewLineBeforeOpenBraceInFunction", functionOpenBraceLeftTokenRange, Kind.OpenBraceToken, O.OpenBraceOnNewLineForFunctions, C.FunctionDecl | C.BeforeMultilineBlock, A.InsertNewLine, RuleFlags.CanDeleteNewLines),
            // Open braces after TypeScript module/class/interface
            rule("NewLineBeforeOpenBraceInTypeScriptDeclWithBlock", typeScriptOpenBraceLeftTokenRange, Kind.OpenBraceToken, O.OpenBraceOnNewLineForFunctions, C.TypeScriptDeclWithBlock | C.BeforeMultilineBlock, A.InsertNewLine, RuleFlags.CanDeleteNewLines),

            rule("SpaceAfterTypeAssertion", Kind.GreaterThanToken, anyToken, O.SpaceAfterTypeAssertion, C.NonJsxSameLineToken | C.TypeAssertion, A.InsertSpace),
            rule("NoSpaceAfterTypeAssertion", Kind.GreaterThanToken, anyToken, O.NotSpaceAfterTypeAssertion, C.NonJsxSameLineToken | C.TypeAssertion, A.DeleteSpace),

            rule("SpaceBeforeTypeAnnotation", anyToken, TokenRange.From(Kind.QuestionToken, Kind.ColonToken), O.SpaceBeforeTypeAnnotation, C.NonJsxSameLineToken | C.TypeAnnotation, A.InsertSpace),
            rule("NoSpaceBeforeTypeAnnotation", anyToken, TokenRange.From(Kind.QuestionToken, Kind.ColonToken), O.NotSpaceBeforeTypeAnnotation, C.NonJsxSameLineToken | C.TypeAnnotation, A.DeleteSpace),

            rule("NoOptionalSemicolon", Kind.SemicolonToken, anyTokenIncludingEOF, O.SemicolonsRemove, C.SemicolonDeletion, A.DeleteToken),
            rule("OptionalSemicolon", anyToken, anyTokenIncludingEOF, O.SemicolonsInsert, C.SemicolonInsertion, A.InsertTrailingSemicolon),

            // These rules are lower in priority than user-configurable. Rules earlier in this list have priority over rules later in the list.
            // Space after keyword but not before ; or : or ?
            rule("NoSpaceBeforeSemicolon", anyToken, Kind.SemicolonToken, C.NonJsxSameLineToken, A.DeleteSpace),

            rule("SpaceBeforeOpenBraceInControl", controlOpenBraceLeftTokenRange, Kind.OpenBraceToken, C.NotOpenBraceOnNewLineForControlBlocksOrTokensOnSameLine | C.ControlDecl | C.NotFormatOnEnter | C.SameLineTokenOrBeforeBlock, A.InsertSpace, RuleFlags.CanDeleteNewLines),
            rule("SpaceBeforeOpenBraceInFunction", functionOpenBraceLeftTokenRange, Kind.OpenBraceToken, C.NotOpenBraceOnNewLineForFunctionsOrTokensOnSameLine | C.FunctionDecl | C.BeforeBlock | C.NotFormatOnEnter | C.SameLineTokenOrBeforeBlock, A.InsertSpace, RuleFlags.CanDeleteNewLines),
            rule("SpaceBeforeOpenBraceInTypeScriptDeclWithBlock", typeScriptOpenBraceLeftTokenRange, Kind.OpenBraceToken, C.NotOpenBraceOnNewLineForFunctionsOrTokensOnSameLine | C.TypeScriptDeclWithBlock | C.NotFormatOnEnter | C.SameLineTokenOrBeforeBlock, A.InsertSpace, RuleFlags.CanDeleteNewLines),

            rule("NoSpaceBeforeComma", anyToken, Kind.CommaToken, C.NonJsxSameLineToken, A.DeleteSpace),

            // No space before and after indexer `x[]`
            rule("NoSpaceBeforeOpenBracket", anyToken.Except(Kind.AsyncKeyword, Kind.CaseKeyword), Kind.OpenBracketToken, C.NonJsxSameLineToken, A.DeleteSpace),
            rule("NoSpaceAfterCloseBracket", Kind.CloseBracketToken, anyToken, C.NonJsxSameLineToken | C.NotBeforeBlockInFunctionDeclaration, A.DeleteSpace),
            rule("SpaceAfterSemicolon", Kind.SemicolonToken, anyToken, C.NonJsxSameLineToken, A.InsertSpace),

            // Remove extra space between for and await
            rule("SpaceBetweenForAndAwaitKeyword", Kind.ForKeyword, Kind.AwaitKeyword, C.NonJsxSameLineToken, A.InsertSpace),

            // Remove extra spaces between ... and type name in tuple spread
            rule("SpaceBetweenDotDotDotAndTypeName", Kind.DotDotDotToken, typeNames, C.NonJsxSameLineToken, A.DeleteSpace),

            // Add a space between statements. All keywords except (do,else,case) has open/close parens after them.
            // So, we have a rule to add a space for [),Any], [do,Any], [else,Any], and [case,Any]
            rule("SpaceBetweenStatements", TokenRange.From(Kind.CloseParenToken, Kind.DoKeyword, Kind.ElseKeyword, Kind.CaseKeyword), anyToken, C.NonJsxSameLineToken | C.NonJsxElementOrFragment | C.NotFor, A.InsertSpace),
            // This low-pri rule takes care of "try {", "catch {" and "finally {" in case the rule SpaceBeforeOpenBraceInControl didn't execute on FormatOnEnter.
            rule("SpaceAfterTryCatchFinally", TokenRange.From(Kind.TryKeyword, Kind.CatchKeyword, Kind.FinallyKeyword), Kind.OpenBraceToken, C.NonJsxSameLineToken, A.InsertSpace),
        ];
    }
}

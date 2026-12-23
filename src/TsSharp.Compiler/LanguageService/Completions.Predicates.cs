// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go (contexts, containers, keywords, filters)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.JsNum;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Flags = TsSharp.NodeBuilding.Flags;
using Kind = TsSharp.Ast.Kind;
using LspCompletionItem = TsSharp.Lsp.LsProto.CompletionItem;
using LspCompletionList = TsSharp.Lsp.LsProto.CompletionList;
using NodeFactory = TsSharp.Ast.NodeFactory;
using Range = TsSharp.Lsp.LsProto.Range;
using Signature = TsSharp.Checking.Signature;
using SignatureKind = TsSharp.Checking.SignatureKind;
using SymbolTable = TsSharp.Ast.SymbolTable;
using Type = TsSharp.Checking.Type;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    internal static bool isClassLikeMemberCompletion(Symbol symbol, Node location, SourceFile file)
    {
        if (IsInJSFile(location))
        {
            return false;
        }
        const SymbolFlags memberFlags = SymbolFlags.ClassMember & SymbolFlags.EnumMemberExcludes;
        return (symbol.Flags() & memberFlags) != 0 &&
            (IsClassLike(location) ||
                (location.Parent != null && location.Parent.Parent != null && IsClassElement(location.Parent) && location == location.Parent.Name() && LsUtilities.GetLastToken(location.Parent, file) == location.Parent.Name() && IsClassLike(location.Parent.Parent)) ||
                (location.Parent != null && IsSyntaxList(location) && IsClassLike(location.Parent)));
    }

    internal static bool symbolAppearsToBeTypeOnly(Symbol symbol, Checker typeChecker)
    {
        var flags = CheckerUtil.SkipAlias(symbol, typeChecker).CombinedLocalAndExportSymbolFlags();
        return (flags & SymbolFlags.Value) == 0 &&
            (symbol.Declarations() is not { Length: > 0 } declarations || !IsInJSFile(declarations[0]) || (flags & SymbolFlags.Type) != 0);
    }

    internal static bool shouldIncludeSymbol(
        Symbol symbol,
        completionDataData data,
        Node closestSymbolDeclaration,
        SourceFile file,
        Checker typeChecker,
        CompilerOptions compilerOptions)
    {
        var allFlags = symbol.Flags();
        var location = data.location;
        // export = /**/ here we want to get all meanings, so any symbol is ok
        if (location.Parent != null && IsExportAssignment(location.Parent))
        {
            return true;
        }

        // Filter out variables from their own initializers
        // `const a = /* no 'a' here */`
        if (closestSymbolDeclaration != null &&
            IsVariableDeclaration(closestSymbolDeclaration) &&
            symbol.ValueDeclaration() == closestSymbolDeclaration)
        {
            return false;
        }

        // Filter out current and latter parameters from defaults
        // `function f(a = /* no 'a' and 'b' here */, b) { }` or
        // `function f<T = /* no 'T' and 'T2' here */>(a: T, b: T2) { }`
        var symbolDeclaration = symbol.ValueDeclaration();
        if (symbolDeclaration == null && symbol.Declarations() is { Length: > 0 } declarations)
        {
            symbolDeclaration = declarations[0];
        }

        if (closestSymbolDeclaration != null && symbolDeclaration != null)
        {
            if (IsParameterDeclaration(closestSymbolDeclaration) && IsParameterDeclaration(symbolDeclaration))
            {
                var parameters = closestSymbolDeclaration.Parent.ParameterList();
                if (symbolDeclaration.Pos() >= closestSymbolDeclaration.Pos() &&
                    symbolDeclaration.Pos() < parameters.End())
                {
                    return false;
                }
            }
            else if (IsTypeParameterDeclaration(closestSymbolDeclaration) &&
                IsTypeParameterDeclaration(symbolDeclaration))
            {
                if (closestSymbolDeclaration == symbolDeclaration && data.contextToken != null && data.contextToken.Kind == Kind.ExtendsKeyword)
                {
                    // filter out the directly self-recursive type parameters
                    // `type A<K extends /* no 'K' here*/> = K`
                    return false;
                }
                if (isInTypeParameterDefault(data.contextToken) && !IsInferTypeNode(closestSymbolDeclaration.Parent))
                {
                    var typeParameters = closestSymbolDeclaration.Parent.TypeParameterList();
                    if (typeParameters != null && symbolDeclaration.Pos() >= closestSymbolDeclaration.Pos() &&
                        symbolDeclaration.Pos() < typeParameters.End())
                    {
                        return false;
                    }
                }
            }
        }

        // External modules can have global export declarations that will be
        // available as global keywords in all scopes. But if the external module
        // already has an explicit export and user only wants to use explicit
        // module imports then the global keywords will be filtered out so auto
        // import suggestions will win in the completion.
        var symbolOrigin = CheckerUtil.SkipAlias(symbol, typeChecker);
        // We only want to filter out the global keywords.
        // Auto Imports are not available for scripts so this conditional is always false.
        if (file.ExternalModuleIndicator != null &&
            compilerOptions.AllowUmdGlobalAccess != Tristate.TSTrue &&
            symbol != symbolOrigin &&
            data.symbolToSortTextMap.GetValueOrDefault(GetSymbolId(symbol)) == SortText.GlobalsOrKeywords &&
            symbol.Parent() != null && CheckerUtil.IsExternalModuleSymbol(symbol.Parent()))
        {
            return false;
        }

        allFlags |= symbolOrigin.CombinedLocalAndExportSymbolFlags();
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            allFlags |= typeChecker.GetSymbolFlags(symbol, false /*excludeTypeOnlyMeanings*/);
        }

        // import m = /**/ <-- It can only access namespace (if typing import = x. this would get member symbols and not namespace)
        if (isInRightSideOfInternalImportEqualsDeclaration(data.location))
        {
            return (allFlags & SymbolFlags.Namespace) != 0;
        }

        if (data.isTypeOnlyLocation)
        {
            // It's a type, but you can reach it by namespace.type as well.
            return symbolCanBeReferencedAtTypeLocation(symbol, typeChecker, null);
        }

        // expressions are value space (which includes the value namespaces)
        return (allFlags & SymbolFlags.Value) != 0;
    }

    internal static (string displayName, bool needsConvertPropertyAccess) getCompletionEntryDisplayNameForSymbol(
        SourceFile file,
        UserPreferences preferences,
        Symbol symbol,
        symbolOriginInfo origin,
        CompletionKind completionKind,
        bool isJsxIdentifierExpected)
    {
        if (originIsIgnore(origin))
        {
            return ("", false);
        }

        string name = originIncludesSymbolName(origin) ? origin.symbolName() : SymbolName(symbol);
        if (name == "" ||
            // If the symbol is external module, don't show it in the completion list
            // (i.e declare module "http" { const x; } | // <= request completion here, "http" should not be there)
            (symbol.Flags() & SymbolFlags.Module) != 0 && startsWithQuote(name) ||
            // If the symbol is the internal name of an ES symbol, it is not a valid entry. Internal names for ES symbols start with "__@"
            CheckerUtil.IsKnownSymbol(symbol))
        {
            return ("", false);
        }

        var variant = isJsxIdentifierExpected ? LanguageVariant.JSX : LanguageVariant.Standard;
        // name is a valid identifier or private identifier text
        if (ScannerUtil.IsIdentifierText(name, variant) ||
            symbol.ValueDeclaration() is { } valueDeclaration && IsPrivateIdentifierClassElementDeclaration(valueDeclaration))
        {
            return (name, false);
        }
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            // Allow non-identifier import/export aliases since we can insert them as string literals
            return (name, true);
        }

        switch (completionKind)
        {
            case CompletionKind.MemberLike:
                if (originIsComputedPropertyName(origin))
                {
                    return (origin.symbolName(), false);
                }
                return ("", false);
            case CompletionKind.ObjectPropertyDeclaration:
                return (quote(file, preferences, name), false);
            case CompletionKind.PropertyAccess:
            case CompletionKind.Global:
                // For a 'this.' completion it will be in a global context, but may have a non-identifier name.
                // Don't add a completion for a name starting with a space. See https://github.com/Microsoft/TypeScript/pull/20547
                if (name[0] == ' ')
                {
                    return ("", false);
                }
                return (name, true);
            case CompletionKind.None:
            case CompletionKind.String:
                return (name, false);
            default:
                throw new InvalidOperationException($"Unexpected completion kind: {completionKind}");
        }
    }

    // !!! refactor symbolOriginInfo so that we can tell the difference between flags and the kind of data it has
    internal static bool originIsIgnore(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.Ignore) != 0;

    internal static bool originIncludesSymbolName(symbolOriginInfo origin) => originIsComputedPropertyName(origin);

    internal static bool originIsComputedPropertyName(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.ComputedPropertyName) != 0;

    internal static bool originIsObjectLiteralMethod(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.ObjectLiteralMethod) != 0;

    internal static bool originIsThisTypeNode(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.ThisType) != 0;

    internal static bool originIsTypeOnlyAlias(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.TypeOnlyAlias) != 0;

    internal static bool originIsSymbolMember(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.SymbolMember) != 0;

    internal static bool originIsNullableMember(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.Nullable) != 0;

    internal static bool originIsPromise(symbolOriginInfo origin) => origin != null && (origin.kind & symbolOriginInfoKind.Promise) != 0;

    internal static string getSourceFromOrigin(symbolOriginInfo origin)
    {
        if (originIsThisTypeNode(origin))
        {
            return completionSource.ThisProperty;
        }

        if (originIsTypeOnlyAlias(origin))
        {
            return completionSource.TypeOnlyAlias;
        }

        return "";
    }

    /// <summary>
    /// In a scenarion such as `const x = 1 * |`, the context and previous tokens are both `*`.
    /// In `const x = 1 * o|`, the context token is *, and the previous token is `o`.
    /// `contextToken` and `previousToken` can both be nil if we are at the beginning of the file.
    /// </summary>
    internal static (Node contextToken, Node previousToken) getRelevantTokens(int position, SourceFile file)
    {
        var previousToken = AstNavUtil.FindPrecedingToken(file, position);
        if (previousToken != null && position <= previousToken.End() && (IsMemberName(previousToken) || IsKeywordKind(previousToken.Kind)))
        {
            var contextToken = AstNavUtil.FindPrecedingToken(file, previousToken.Pos());
            return (contextToken, previousToken);
        }
        return (previousToken, previousToken);
    }

    /// <param name="triggerCharacter">"." | '"' | "'" | "`" | "/" | "@" | "&lt;" | "#" | " " | "*"</param>
    internal static bool isValidTrigger(SourceFile file, string triggerCharacter, Node contextToken, int position)
    {
        switch (triggerCharacter)
        {
            case "." or "@":
                return true;
            case "\"" or "'" or "`":
                // Only automatically bring up completions if this is an opening quote.
                return contextToken != null &&
                    isStringLiteralOrTemplate(contextToken) &&
                    position == AstNavUtil.GetStartOfNode(contextToken, file, false /*includeJSDoc*/) + 1;
            case "#":
                return contextToken != null &&
                    IsPrivateIdentifier(contextToken) &&
                    GetContainingClass(contextToken) != null;
            case "<":
                // Opening JSX tag
                return contextToken != null &&
                    contextToken.Kind == Kind.LessThanToken &&
                    (!IsBinaryExpression(contextToken.Parent) || binaryExpressionMayBeOpenTag(contextToken.Parent.AsBinaryExpression()));
            case "/":
                if (contextToken == null)
                {
                    return false;
                }
                if (IsStringLiteralLike(contextToken))
                {
                    return TryGetImportFromModuleSpecifier(contextToken) != null;
                }
                return contextToken.Kind == Kind.LessThanSlashToken && IsJsxClosingElement(contextToken.Parent);
            case " ":
                return contextToken != null && contextToken.Kind == Kind.ImportKeyword && contextToken.Parent.Kind == Kind.SourceFile;
            case "*":
                return isPotentiallyValidJSDocSnippetCompletionPosition(file, position);
            default:
                throw new InvalidOperationException("Unknown trigger character: " + triggerCharacter);
        }
    }

    internal static bool isStringLiteralOrTemplate(Node node) =>
        node.Kind is Kind.StringLiteral or Kind.NoSubstitutionTemplateLiteral or Kind.TemplateExpression or Kind.TaggedTemplateExpression;

    internal static bool binaryExpressionMayBeOpenTag(BinaryExpression binaryExpression) => NodeIsMissing(binaryExpression.Left);

    internal static bool isCheckedFile(SourceFile file, CompilerOptions compilerOptions) =>
        !IsSourceFileJS(file) || IsCheckJSEnabledForFile(file, compilerOptions);

    internal static bool isContextTokenValueLocation(Node contextToken) =>
        contextToken != null && ((contextToken.Kind == Kind.TypeOfKeyword &&
            (contextToken.Parent.Kind == Kind.TypeQuery || IsTypeOfExpression(contextToken.Parent))) ||
            (contextToken.Kind == Kind.AssertsKeyword && contextToken.Parent.Kind == Kind.TypePredicate));

    internal static bool isPossiblyTypeArgumentPosition(Node token, SourceFile sourceFile, Checker typeChecker)
    {
        var info = getPossibleTypeArgumentsInfo(token, sourceFile);
        return info != null && (IsPartOfTypeNode(info.called) ||
            getPossibleGenericSignatures(info.called, info.nTypeArguments, typeChecker) is { Length: > 0 } ||
            isPossiblyTypeArgumentPosition(info.called, sourceFile, typeChecker));
    }

    internal static bool isContextTokenTypeLocation(Node contextToken)
    {
        if (contextToken != null)
        {
            var parentKind = contextToken.Parent.Kind;
            switch (contextToken.Kind)
            {
                case Kind.ColonToken:
                    return parentKind is Kind.PropertyDeclaration or Kind.PropertySignature or Kind.Parameter or Kind.VariableDeclaration ||
                        IsFunctionLikeKind(parentKind);
                case Kind.EqualsToken:
                    return parentKind is Kind.TypeAliasDeclaration or Kind.TypeParameter;
                case Kind.AsKeyword:
                    return parentKind == Kind.AsExpression;
                case Kind.LessThanToken:
                    return parentKind is Kind.TypeReference or Kind.TypeAssertionExpression;
                case Kind.ExtendsKeyword:
                    return parentKind == Kind.TypeParameter;
                case Kind.SatisfiesKeyword:
                    return parentKind == Kind.SatisfiesExpression;
                case Kind.OpenBracketToken or Kind.CommaToken:
                    return parentKind == Kind.TupleType;
            }
        }
        return false;
    }

    /// <summary>
    /// True if symbol is a type or a module containing at least one type.
    /// Go passes the set by value, so an empty one (here: null) is not shared by the callees that add the first module.
    /// </summary>
    internal static bool symbolCanBeReferencedAtTypeLocation(Symbol symbol, Checker typeChecker, HashSet<SymbolId> seenModules) =>
        // Since an alias can be merged with a local declaration, we need to test both the alias and its target.
        // This code used to just test the result of `skipAlias`, but that would ignore any locally introduced meanings.
        nonAliasCanBeReferencedAtTypeLocation(symbol, typeChecker, seenModules) ||
            nonAliasCanBeReferencedAtTypeLocation(
                CheckerUtil.SkipAlias(symbol.ExportSymbol() ?? symbol, typeChecker),
                typeChecker,
                seenModules);

    internal static bool nonAliasCanBeReferencedAtTypeLocation(Symbol symbol, Checker typeChecker, HashSet<SymbolId> seenModules)
    {
        if ((symbol.Flags() & SymbolFlags.Type) != 0 || typeChecker.IsUnknownSymbol(symbol))
        {
            return true;
        }
        if ((symbol.Flags() & SymbolFlags.Module) != 0 && (seenModules ??= []).Add(GetSymbolId(symbol)))
        {
            foreach (var e in typeChecker.GetExportsOfModule(symbol) ?? [])
            {
                if (symbolCanBeReferencedAtTypeLocation(e, typeChecker, seenModules))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Gets all properties on a type, but if that type is a union of several types,
    /// excludes array-like types or callable/constructable types.
    /// </summary>
    internal static Symbol[] getPropertiesForCompletion(Type t, Checker typeChecker) => t.IsUnion()
        ? CoreUtil.CheckEachDefined(typeChecker.GetAllPossiblePropertiesOfTypes(t.Types()) ?? [], "getAllPossiblePropertiesOfTypes() should all be defined.")
        : CoreUtil.CheckEachDefined(typeChecker.GetApparentProperties(t) ?? [], "getApparentProperties() should all be defined.");

    /// <summary>Given 'a.b.c', returns 'a'.</summary>
    internal static Node getLeftMostName(Node e)
    {
        while (IsPropertyAccessExpression(e))
        {
            e = e.Expression();
        }
        return IsIdentifier(e) ? e : null;
    }

    internal static Symbol getFirstSymbolInChain(Symbol symbol, Node enclosingDeclaration, Checker typeChecker)
    {
        var chain = typeChecker.GetAccessibleSymbolChain(
            symbol,
            enclosingDeclaration,
            SymbolFlags.All /*meaning*/,
            false /*useOnlyExternalAliasing*/);
        if (chain is { Length: > 0 })
        {
            return chain[0];
        }
        if (symbol.Parent() != null)
        {
            if (isModuleSymbol(symbol.Parent()))
            {
                return symbol;
            }
            return getFirstSymbolInChain(symbol.Parent(), enclosingDeclaration, typeChecker);
        }
        return null;
    }

    internal static bool isModuleSymbol(Symbol symbol) => CoreUtil.Some<Node>(symbol.Declarations(), static decl => decl.Kind == Kind.SourceFile);

    internal static symbolOriginInfoKind getNullableSymbolOriginInfoKind(symbolOriginInfoKind kind, bool insertQuestionDot) =>
        insertQuestionDot ? kind | symbolOriginInfoKind.Nullable : kind;

    internal static bool isStaticProperty(Symbol symbol) =>
        symbol.ValueDeclaration() is { } valueDeclaration &&
        (valueDeclaration.ModifierFlags() & ModifierFlags.Static) != 0 &&
        IsClassLike(valueDeclaration.Parent);

    /// <summary>
    /// getContextualTypeForConditionalExpression handles completion within a conditional expression
    /// (ternary operator) by using the parent expression to find the contextual type.
    /// </summary>
    internal static Type getContextualTypeForConditionalExpression(Node conditionalExpr, int position, SourceFile file, Checker typeChecker)
    {
        if (getArgumentInfoForCompletions(conditionalExpr, position, file, typeChecker) is { } argInfo)
        {
            return typeChecker.GetContextualTypeForArgumentAtIndex(argInfo.invocation, argInfo.argumentIndex);
        }
        // Fall through to regular contextual type logic if not in an argument
        return typeChecker.GetContextualType(conditionalExpr, ContextFlags.IgnoreNodeInferences) ??
            typeChecker.GetContextualType(conditionalExpr, ContextFlags.None);
    }

    internal static Type getContextualType(Node previousToken, int position, SourceFile file, Checker typeChecker)
    {
        var parent = previousToken.Parent;
        switch (previousToken.Kind)
        {
            case Kind.Identifier:
                return getContextualTypeFromParent(previousToken, typeChecker, ContextFlags.None);
            case Kind.EqualsToken:
                switch (parent.Kind)
                {
                    case Kind.VariableDeclaration:
                        return typeChecker.GetContextualType(parent.Initializer(), ContextFlags.None);
                    case Kind.BinaryExpression:
                        return typeChecker.GetTypeAtLocation(parent.AsBinaryExpression().Left);
                    case Kind.JsxAttribute:
                        return typeChecker.GetContextualTypeForJsxAttribute(parent);
                    default:
                        return null;
                }
            case Kind.NewKeyword:
                return typeChecker.GetContextualType(parent, ContextFlags.None);
            case Kind.CaseKeyword:
                return IsCaseClause(parent) ? getSwitchedType(parent, typeChecker) : null;
            case Kind.OpenBraceToken:
                if (IsJsxExpression(parent) && !IsJsxElement(parent.Parent) && !IsJsxFragment(parent.Parent))
                {
                    return typeChecker.GetContextualTypeForJsxAttribute(parent.Parent);
                }
                return null;
            case Kind.OpenBracketToken:
                // When completing after `[` in an array literal (e.g., `[/*here*/]`),
                // we should provide contextual type for the first element
                if (IsArrayLiteralExpression(parent))
                {
                    var contextualArrayType = typeChecker.GetContextualType(parent, ContextFlags.None);
                    if (contextualArrayType != null)
                    {
                        // Get the type for the first element (index 0)
                        return typeChecker.GetContextualTypeForArrayLiteralAtPosition(contextualArrayType, parent, position);
                    }
                }
                return null;
            case Kind.CloseBracketToken:
                // When completing after `]` (e.g., `[x]/*here*/`), we should not provide a contextual type
                // for the closing bracket token itself. Without this case, CloseBracketToken would fall through
                // to the default case, and if the parent is an array literal, GetContextualType would try to
                // find the token's index in the array elements (returning -1), leading to an out-of-bounds panic
                // in getContextualTypeForElementExpression.
                return null;
            case Kind.QuestionToken:
                // When completing after `?` in a ternary conditional (e.g., `foo(a ? /*here*/)`),
                // we need to look at the parent conditional expression to find the contextual type.
                if (IsConditionalExpression(parent))
                {
                    return getContextualTypeForConditionalExpression(parent, position, file, typeChecker);
                }
                return null;
            case Kind.ColonToken:
                // When completing after `:` in a ternary conditional (e.g., `foo(a ? b : /*here*/)`),
                // we need to look at the parent conditional expression to find the contextual type.
                // Only handle this if parent is ConditionalExpression, otherwise fall through to default
                // (colons are used in other contexts like object literals, type annotations, etc.)
                if (IsConditionalExpression(parent))
                {
                    return getContextualTypeForConditionalExpression(parent, position, file, typeChecker);
                }
                break;
            case Kind.CommaToken:
                // When completing after `,` in an array literal (e.g., `[x, /*here*/]`),
                // we should provide contextual type for the element after the comma.
                if (IsArrayLiteralExpression(parent))
                {
                    var contextualArrayType = typeChecker.GetContextualType(parent, ContextFlags.None);
                    if (contextualArrayType != null)
                    {
                        return typeChecker.GetContextualTypeForArrayLiteralAtPosition(contextualArrayType, parent, position);
                    }
                    return null;
                }
                break;
        }
        // Default case: see if we're in an argument position.
        if (getArgumentInfoForCompletions(previousToken, position, file, typeChecker) is { } argInfo)
        {
            return typeChecker.GetContextualTypeForArgumentAtIndex(argInfo.invocation, argInfo.argumentIndex);
        }
        else if (isEqualityOperatorKind(previousToken.Kind) && IsBinaryExpression(parent) && isEqualityOperatorKind(parent.AsBinaryExpression().OperatorToken.Kind))
        {
            // completion at `x ===/**/`
            return typeChecker.GetTypeAtLocation(parent.AsBinaryExpression().Left);
        }
        else
        {
            return typeChecker.GetContextualType(previousToken, ContextFlags.IgnoreNodeInferences) ??
                typeChecker.GetContextualType(previousToken, ContextFlags.None);
        }
    }

    internal static Type getSwitchedType(Node caseClause, Checker typeChecker) =>
        typeChecker.GetTypeAtLocation(caseClause.Parent.Parent.Expression());

    internal static bool isEqualityOperatorKind(Kind kind) =>
        kind is Kind.EqualsEqualsEqualsToken or Kind.EqualsEqualsToken or Kind.ExclamationEqualsEqualsToken or Kind.ExclamationEqualsToken;

    /// <summary>We disregard boolean literals for completion purposes.</summary>
    internal static bool isLiteral(Type t) => t.IsStringLiteral() || t.IsNumberLiteral() || t.IsBigIntLiteral();

    internal static Symbol getRecommendedCompletion(Node previousToken, Type contextualType, Checker typeChecker)
    {
        ReadOnlySpan<Type> types = contextualType.IsUnion() ? contextualType.Types() : new ReadOnlySpan<Type>(in contextualType);
        // For a union, return the first one with a recommended completion.
        foreach (var t in types)
        {
            var symbol = t.Symbol();
            // Don't make a recommended completion for an abstract class.
            if (symbol != null &&
                (symbol.Flags() & (SymbolFlags.EnumMember | SymbolFlags.Enum | SymbolFlags.Class)) != 0 &&
                !isAbstractConstructorSymbol(symbol))
            {
                if (getFirstSymbolInChain(symbol, previousToken, typeChecker) is { } first)
                {
                    return first;
                }
            }
        }
        return null;
    }

    internal static bool isAbstractConstructorSymbol(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.Class) != 0)
        {
            var declaration = GetClassLikeDeclarationOfSymbol(symbol);
            return declaration != null && HasSyntacticModifier(declaration, ModifierFlags.Abstract);
        }
        return false;
    }

    internal static bool startsWithQuote(string s) => s.StartsWith('"') || s.StartsWith('\'');

    internal static Node getClosestSymbolDeclaration(Node contextToken, Node location)
    {
        if (contextToken == null)
        {
            return null;
        }

        var closestDeclaration = FindAncestorOrQuit(contextToken, static node =>
        {
            if (IsFunctionBlock(node) || isArrowFunctionBody(node) || IsBindingPattern(node))
            {
                return FindAncestorResult.Quit;
            }

            if ((IsParameterDeclaration(node) || IsTypeParameterDeclaration(node)) &&
                !IsIndexSignatureDeclaration(node.Parent))
            {
                return FindAncestorResult.True;
            }
            return FindAncestorResult.False;
        });

        closestDeclaration ??= FindAncestorOrQuit(location, static node =>
        {
            if (IsFunctionBlock(node) || isArrowFunctionBody(node) || IsBindingPattern(node))
            {
                return FindAncestorResult.Quit;
            }

            if (IsVariableDeclaration(node))
            {
                return FindAncestorResult.True;
            }
            return FindAncestorResult.False;
        });
        return closestDeclaration;
    }

    internal static bool isArrowFunctionBody(Node node) =>
        node.Parent != null && IsArrowFunction(node.Parent) &&
        (node.Parent.Body() == node ||
            // const a = () => /**/;
            node.Kind == Kind.EqualsGreaterThanToken);

    internal static bool isInTypeParameterDefault(Node contextToken)
    {
        if (contextToken == null)
        {
            return false;
        }

        var node = contextToken;
        var parent = contextToken.Parent;
        while (parent != null)
        {
            if (IsTypeParameterDeclaration(parent))
            {
                return parent.AsTypeParameterDeclaration().DefaultType == node || node.Kind == Kind.EqualsToken;
            }
            node = parent;
            parent = parent.Parent;
        }

        return false;
    }

    internal static bool isDeprecated(Symbol symbol, Checker typeChecker)
    {
        var declarations = CheckerUtil.SkipAlias(symbol, typeChecker).Declarations();
        if (declarations is null or [])
        {
            return false;
        }
        foreach (var declaration in declarations)
        {
            if (!typeChecker.IsDeprecatedDeclaration(declaration))
            {
                return false;
            }
        }
        return true;
    }
}

public sealed partial class LanguageService
{
    private Range? getReplacementRangeForContextToken(SourceFile file, Node contextToken, int position)
    {
        if (contextToken == null)
        {
            return null;
        }

        // !!! ensure range is single line
        switch (contextToken.Kind)
        {
            case Kind.StringLiteral or Kind.NoSubstitutionTemplateLiteral:
                return createRangeFromStringLiteralLikeContent(file, contextToken, position);
            default:
                var (lspRange, fidelity) = createLspRangeFromNode(contextToken, file);
                return fidelity.IsExact() ? lspRange : null;
        }
    }

    private Range? createRangeFromStringLiteralLikeContent(SourceFile file, Node node, int position)
    {
        int replacementEnd = node.End() - 1;
        int nodeStart = AstNavUtil.GetStartOfNode(node, file, false /*includeJSDoc*/);
        if (IsUnterminatedLiteral(node))
        {
            // we return no replacement range only if unterminated string is empty
            if (nodeStart == replacementEnd)
            {
                return null;
            }
            replacementEnd = Math.Min(position, node.End());
        }
        var (lspRange, fidelity) = createLspRangeFromBounds(nodeStart + 1, replacementEnd, file);
        return fidelity.IsExact() ? lspRange : null;
    }
}

public static partial class LanguageServiceUtil
{
    internal static string quotePropertyName(SourceFile file, UserPreferences preferences, string name)
    {
        if (name != "" && name[0] is >= '0' and <= '9' && JsNumUtil.IsNumericLiteralName(name))
        {
            return name;
        }
        return quote(file, preferences, name);
    }

    /// <summary>
    /// Checks whether type is `string &amp; {}`, which is semantically equivalent to string but
    /// is not reduced by the checker as a special case used for supporting string literal completions
    /// for string type.
    /// </summary>
    internal static bool isStringAndEmptyAnonymousObjectIntersection(Checker typeChecker, Type t)
    {
        if (!t.IsIntersection())
        {
            return false;
        }

        return t.Types() is [var t0, var t1] &&
            (areIntersectedTypesAvoidingStringReduction(typeChecker, t0, t1) ||
                areIntersectedTypesAvoidingStringReduction(typeChecker, t1, t0));
    }

    internal static bool areIntersectedTypesAvoidingStringReduction(Checker typeChecker, Type t1, Type t2) =>
        t1.IsString() && typeChecker.IsEmptyAnonymousObjectType(t2);

    internal static string escapeSnippetText(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal);

    internal static bool isNamedImportsOrExports(Node node) => IsNamedImports(node) || IsNamedExports(node);

    internal static string generateIdentifierForArbitraryString(string text)
    {
        bool needsUnderscore = false;
        var identifier = new StringBuilder();

        // Convert "(example, text)" into "_example_text_"
        for (int pos = 0, size; pos < text.Length; pos += size)
        {
            (int ch, size) = StringUtil.DecodeJSStringRune(text, pos);
            bool validChar = pos == 0 ? ScannerUtil.IsIdentifierStart(ch) : ScannerUtil.IsIdentifierPart(ch);
            if (validChar)
            {
                if (needsUnderscore)
                {
                    identifier.Append('_');
                }
                identifier.Append(text, pos, size);
                needsUnderscore = false;
            }
            else
            {
                needsUnderscore = true;
            }
        }

        if (needsUnderscore)
        {
            identifier.Append('_');
        }

        // Default to "_" if the provided text was empty
        return identifier.Length == 0 ? "_" : identifier.ToString();
    }

    /// <summary>Copied from vscode TS extension.</summary>
    internal static CompletionItemKind getCompletionsSymbolKind(ScriptElementKind kind)
    {
        switch (kind)
        {
            case ScriptElementKind.PrimitiveType:
            case ScriptElementKind.Keyword:
                return CompletionItemKind.Keyword;
            case ScriptElementKind.ConstElement:
            case ScriptElementKind.LetElement:
            case ScriptElementKind.VariableElement:
            case ScriptElementKind.LocalVariableElement:
            case ScriptElementKind.Alias:
            case ScriptElementKind.ParameterElement:
                return CompletionItemKind.Variable;

            case ScriptElementKind.MemberVariableElement:
            case ScriptElementKind.MemberGetAccessorElement:
            case ScriptElementKind.MemberSetAccessorElement:
                return CompletionItemKind.Field;

            case ScriptElementKind.FunctionElement:
            case ScriptElementKind.LocalFunctionElement:
                return CompletionItemKind.Function;

            case ScriptElementKind.MemberFunctionElement:
            case ScriptElementKind.ConstructSignatureElement:
            case ScriptElementKind.CallSignatureElement:
            case ScriptElementKind.IndexSignatureElement:
                return CompletionItemKind.Method;

            case ScriptElementKind.EnumElement:
                return CompletionItemKind.Enum;

            case ScriptElementKind.EnumMemberElement:
                return CompletionItemKind.EnumMember;

            case ScriptElementKind.ModuleElement:
            case ScriptElementKind.ExternalModuleName:
                return CompletionItemKind.Module;

            case ScriptElementKind.ClassElement:
            case ScriptElementKind.TypeElement:
                return CompletionItemKind.Class;

            case ScriptElementKind.InterfaceElement:
                return CompletionItemKind.Interface;

            case ScriptElementKind.Warning:
                return CompletionItemKind.Text;

            case ScriptElementKind.ScriptElement:
                return CompletionItemKind.File;

            case ScriptElementKind.Directory:
                return CompletionItemKind.Folder;

            case ScriptElementKind.String:
                return CompletionItemKind.Constant;

            default:
                return CompletionItemKind.Property;
        }
    }

    /// <summary>
    /// Editors will use the `sortText` and then fall back to `name` for sorting, but leave ties in response order.
    /// So, it's important that we sort those ties in the order we want them displayed if it matters. We don't
    /// strictly need to sort by name or SortText here since clients are going to do it anyway, but we have to
    /// do the work of comparing them so we can sort those ties appropriately.
    /// </summary>
    public static int CompareCompletionEntries(LspCompletionItem a, LspCompletionItem b)
    {
        int result = StringUtil.CompareStringsCaseInsensitiveThenSensitive(a.SortText, b.SortText);
        if (result == 0)
        {
            result = StringUtil.CompareStringsCaseInsensitiveThenSensitive(a.Label, b.Label);
        }
        return result;
    }

    // PERF: Go caches the items and copies them for each list; here the keywords are cached, and items are made of them.
    // The second half is for the filters without TypeScript-only keywords. A race computes an entry twice.
    internal static readonly string[][] keywordCompletionsCache = new string[2 * ((int)KeywordCompletionFilters.Last + 1)][];

    internal static CompletionItem[] createKeywordItems(string[] keywords)
    {
        var entries = new CompletionItem[keywords.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            entries[i] = new CompletionItem(createKeywordItem(keywords[i]));
        }
        return entries;
    }

    internal static LspCompletionItem createKeywordItem(string keyword) => new()
    {
        Label = keyword,
        Kind = CompletionItemKind.Keyword,
        SortText = SortText.GlobalsOrKeywords,
    };

    internal static CompletionItem[] getKeywordCompletions(KeywordCompletionFilters keywordFilter, bool filterOutTsOnlyKeywords)
    {
        if (!filterOutTsOnlyKeywords)
        {
            return createKeywordItems(getTypescriptKeywordCompletions(keywordFilter));
        }

        ref string[] cached = ref keywordCompletionsCache[(int)keywordFilter + (int)KeywordCompletionFilters.Last + 1];
        cached ??= Array.FindAll(getTypescriptKeywordCompletions(keywordFilter), static keyword => !isTypeScriptOnlyKeyword(ScannerUtil.StringToToken(keyword)));
        return createKeywordItems(cached);
    }

    internal static string[] getTypescriptKeywordCompletions(KeywordCompletionFilters keywordFilter)
    {
        ref string[] cached = ref keywordCompletionsCache[(int)keywordFilter];
        if (cached != null)
        {
            return cached;
        }
        List<string> result = [];
        for (var kind = Kind.FirstKeyword; kind <= Kind.LastKeyword; kind++)
        {
            bool include = keywordFilter switch
            {
                KeywordCompletionFilters.None => false,
                KeywordCompletionFilters.All =>
                    isFunctionLikeBodyKeyword(kind) ||
                    kind is Kind.DeclareKeyword or Kind.ModuleKeyword or Kind.TypeKeyword or Kind.NamespaceKeyword or Kind.AbstractKeyword ||
                    isTypeKeyword(kind) && kind != Kind.UndefinedKeyword,
                KeywordCompletionFilters.FunctionLikeBodyKeywords => isFunctionLikeBodyKeyword(kind),
                KeywordCompletionFilters.ClassElementKeywords => isClassMemberCompletionKeyword(kind),
                KeywordCompletionFilters.InterfaceElementKeywords => isInterfaceOrTypeLiteralCompletionKeyword(kind),
                KeywordCompletionFilters.ConstructorParameterKeywords => IsParameterPropertyModifier(kind),
                KeywordCompletionFilters.TypeAssertionKeywords => isTypeKeyword(kind) || kind == Kind.ConstKeyword,
                KeywordCompletionFilters.TypeKeywords => isTypeKeyword(kind),
                KeywordCompletionFilters.TypeKeyword => kind == Kind.TypeKeyword,
                _ => throw new InvalidOperationException($"Unknown keyword filter: {keywordFilter}"),
            };
            if (include)
            {
                result.Add(ScannerUtil.TokenToString(kind));
            }
        }
        return cached = result.ToArray();
    }

    internal static bool isTypeScriptOnlyKeyword(Kind kind) => kind is
        Kind.AbstractKeyword or
        Kind.AnyKeyword or
        Kind.BigIntKeyword or
        Kind.BooleanKeyword or
        Kind.DeclareKeyword or
        Kind.EnumKeyword or
        Kind.GlobalKeyword or
        Kind.ImplementsKeyword or
        Kind.InferKeyword or
        Kind.InterfaceKeyword or
        Kind.IsKeyword or
        Kind.KeyOfKeyword or
        Kind.ModuleKeyword or
        Kind.NamespaceKeyword or
        Kind.NeverKeyword or
        Kind.NumberKeyword or
        Kind.ObjectKeyword or
        Kind.OverrideKeyword or
        Kind.PrivateKeyword or
        Kind.ProtectedKeyword or
        Kind.PublicKeyword or
        Kind.ReadonlyKeyword or
        Kind.StringKeyword or
        Kind.SymbolKeyword or
        Kind.TypeKeyword or
        Kind.UniqueKeyword or
        Kind.UnknownKeyword;

    internal static bool isFunctionLikeBodyKeyword(Kind kind) =>
        kind is Kind.AsyncKeyword or Kind.AwaitKeyword or Kind.UsingKeyword or Kind.AsKeyword or Kind.SatisfiesKeyword or Kind.TypeKeyword ||
        !IsContextualKeyword(kind) && !isClassMemberCompletionKeyword(kind);

    internal static bool isClassMemberCompletionKeyword(Kind kind) => kind switch
    {
        Kind.AbstractKeyword or Kind.AccessorKeyword or Kind.ConstructorKeyword or Kind.GetKeyword or
            Kind.SetKeyword or Kind.AsyncKeyword or Kind.DeclareKeyword or Kind.OverrideKeyword => true,
        _ => IsClassMemberModifier(kind),
    };

    internal static bool isInterfaceOrTypeLiteralCompletionKeyword(Kind kind) => kind == Kind.ReadonlyKeyword;

    internal static bool isContextualKeywordInAutoImportableExpressionSpace(string keyword) => keyword is
        "abstract" or
        "async" or
        "await" or
        "declare" or
        "module" or
        "namespace" or
        "type" or
        "satisfies" or
        "as";

    internal static LspCompletionItem[] getContextualKeywords(SourceFile file, Node contextToken, int position)
    {
        // An `AssertClause` can come after an import declaration:
        //  import * from "foo" |
        //  import "foo" |
        // or after a re-export declaration that has a module specifier:
        //  export { foo } from "foo" |
        // Source: https://tc39.es/proposal-import-assertions/
        if (contextToken != null)
        {
            var parent = contextToken.Parent;
            if ((IsImportDeclaration(parent) ||
                    IsExportDeclaration(parent) && parent.ModuleSpecifier() != null) &&
                contextToken == parent.ModuleSpecifier() &&
                getLineOfPosition(file, contextToken.End()) == getLineOfPosition(file, position))
            {
                return [createKeywordItem("assert")];
            }
        }
        return [];
    }
}

public sealed partial class LanguageService
{
    /// <summary>
    /// Go ranges over a map, so its order is random; here it is the order in which the names come in the file. Clients
    /// sort the items by their names.
    /// </summary>
    private static void getJSCompletionEntries(Context ctx, SourceFile file, int position, Dictionary<string, bool> uniqueNames, List<CompletionItem> sortedEntries)
    {
        var nameTable = file.GetNameTable();
        foreach (var (name, pos) in nameTable)
        {
            // Skip identifiers produced only from the current location
            if (pos == position)
            {
                continue;
            }
            if (!uniqueNames.ContainsKey(name) && ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard))
            {
                uniqueNames.Add(name, true);
                sortedEntries.Add(new CompletionItem(new LspCompletionItem
                {
                    Label = name,
                    Kind = CompletionItemKind.Text,
                    SortText = SortText.JavascriptIdentifiers,
                    CommitCharacters = emptyCommitCharacters,
                }));
            }
        }
    }

    private Range? getOptionalReplacementSpan(Node location, SourceFile file)
    {
        // StringLiteralLike locations are handled separately in stringCompletions.ts
        if (location is { Kind: Kind.Identifier or Kind.PrivateIdentifier })
        {
            int start = AstNavUtil.GetStartOfNode(location, file, false /*includeJSDoc*/);
            var (lspRange, fidelity) = createLspRangeFromBounds(start, location.End(), file);
            if (fidelity.IsExact())
            {
                return lspRange;
            }
        }
        return null;
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isMemberCompletionKind(CompletionKind kind) =>
        kind is CompletionKind.ObjectPropertyDeclaration or CompletionKind.MemberLike or CompletionKind.PropertyAccess;

    internal static Node tryGetFunctionLikeBodyCompletionContainer(Node contextToken)
    {
        Node prev = null;
        for (var node = contextToken; node != null; node = node.Parent)
        {
            if (IsClassLike(node))
            {
                return null;
            }
            if (IsFunctionLikeDeclaration(node) && prev == node.Body())
            {
                return node;
            }
            prev = node;
        }
        return null;
    }

    internal static (bool isNewIdentifierLocation, string[] defaultCommitCharacters) computeCommitCharactersAndIsNewIdentifier(Node contextToken, SourceFile file, int position)
    {
        if (contextToken == null)
        {
            return (false, allCommitCharacters);
        }
        var containingNodeKind = contextToken.Parent.Kind;
        var tokenKind = keywordForNode(contextToken);
        // Previous token may have been a keyword that was converted to an identifier.
        switch (tokenKind)
        {
            case Kind.CommaToken:
                switch (containingNodeKind)
                {
                    // func( a, |
                    // new C(a, |
                    case Kind.CallExpression:
                    case Kind.NewExpression:
                        var expression = contextToken.Parent.Expression();
                        // func\n(a, |
                        if (getLineOfPosition(file, expression.End()) != getLineOfPosition(file, position))
                        {
                            return (true, noCommaCommitCharacters);
                        }
                        return (true, allCommitCharacters);
                    // const x = (a, |
                    case Kind.BinaryExpression:
                        return (true, noCommaCommitCharacters);
                    // constructor( a, | /* public, protected, private keywords are allowed here, so show completion */
                    // var x: (s: string, list|
                    // const obj = { x, |
                    case Kind.Constructor:
                    case Kind.FunctionType:
                    case Kind.ObjectLiteralExpression:
                        return (true, emptyCommitCharacters);
                    // [a, |
                    case Kind.ArrayLiteralExpression:
                        return (true, allCommitCharacters);
                    default:
                        return (false, allCommitCharacters);
                }
            case Kind.OpenParenToken:
                switch (containingNodeKind)
                {
                    // func( |
                    // new C(a|
                    case Kind.CallExpression:
                    case Kind.NewExpression:
                        var expression = contextToken.Parent.Expression();
                        // func\n( |
                        if (getLineOfPosition(file, expression.End()) != getLineOfPosition(file, position))
                        {
                            return (true, noCommaCommitCharacters);
                        }
                        return (true, allCommitCharacters);
                    // const x = (a|
                    case Kind.ParenthesizedExpression:
                        return (true, noCommaCommitCharacters);
                    // constructor( |
                    // function F(pred: (a| /* this can become an arrow function, where 'a' is the argument */
                    case Kind.Constructor:
                    case Kind.ParenthesizedType:
                        return (true, emptyCommitCharacters);
                    default:
                        return (false, allCommitCharacters);
                }
            case Kind.OpenBracketToken:
                switch (containingNodeKind)
                {
                    // [ |
                    // [ | : string ]
                    // [ | : string ]
                    // [ |    /* this can become an index signature */
                    case Kind.ArrayLiteralExpression:
                    case Kind.IndexSignature:
                    case Kind.TupleType:
                    case Kind.ComputedPropertyName:
                        return (true, allCommitCharacters);
                    default:
                        return (false, allCommitCharacters);
                }
            // module |
            // namespace |
            // import |
            case Kind.ModuleKeyword:
            case Kind.NamespaceKeyword:
            case Kind.ImportKeyword:
                return (true, emptyCommitCharacters);
            case Kind.DotToken:
                switch (containingNodeKind)
                {
                    // module A.|
                    case Kind.ModuleDeclaration:
                        return (true, emptyCommitCharacters);
                    default:
                        return (false, allCommitCharacters);
                }
            case Kind.OpenBraceToken:
                switch (containingNodeKind)
                {
                    // class A { |
                    // const obj = { |
                    case Kind.ClassDeclaration:
                    case Kind.ObjectLiteralExpression:
                        return (true, emptyCommitCharacters);
                    default:
                        return (false, allCommitCharacters);
                }
            case Kind.EqualsToken:
                switch (containingNodeKind)
                {
                    // const x = a|
                    // x = a|
                    case Kind.VariableDeclaration:
                    case Kind.BinaryExpression:
                        return (true, allCommitCharacters);
                    default:
                        return (false, allCommitCharacters);
                }
            case Kind.TemplateHead:
                // `aa ${|
                return (containingNodeKind == Kind.TemplateExpression, allCommitCharacters);
            case Kind.TemplateMiddle:
                // `aa ${10} dd ${|
                return (containingNodeKind == Kind.TemplateSpan, allCommitCharacters);
            case Kind.AsyncKeyword:
                // const obj = { async c|()
                // const obj = { async c|
                if (containingNodeKind is Kind.MethodDeclaration or Kind.ShorthandPropertyAssignment)
                {
                    return (true, emptyCommitCharacters);
                }
                return (false, allCommitCharacters);
            case Kind.AsteriskToken:
                // const obj = { * c|
                if (containingNodeKind == Kind.MethodDeclaration)
                {
                    return (true, emptyCommitCharacters);
                }
                return (false, allCommitCharacters);
        }

        if (isClassMemberCompletionKeyword(tokenKind))
        {
            return (true, emptyCommitCharacters);
        }

        return (false, allCommitCharacters);
    }

    internal static Kind keywordForNode(Node node) => IsIdentifier(node) ? ScannerUtil.IdentifierToKeywordKind(node.AsIdentifier()) : node.Kind;

    /// <summary>
    /// Finds the first node that "embraces" the position, so that one may
    /// accurately aggregate locals from the closest containing scope.
    /// </summary>
    internal static Node getScopeNode(Node initialToken, int position, SourceFile file)
    {
        var scope = initialToken;
        while (scope != null && !positionBelongsToNode(scope, position, file))
        {
            scope = scope.Parent;
        }
        return scope;
    }

    internal static bool isSnippetScope(Node scopeNode) =>
        scopeNode.Kind is Kind.SourceFile or Kind.TemplateExpression or Kind.JsxExpression or Kind.Block || IsStatement(scopeNode);

    /// <summary>Determines if a type is exactly the same type resolved by the global 'self', 'global', or 'globalThis'.</summary>
    internal static bool isProbablyGlobalType(Type t, SourceFile file, Checker typeChecker)
    {
        // The type of `self` and `window` is the same in lib.dom.d.ts, but `window` does not exist in
        // lib.webworker.d.ts, so checking against `self` is also a check against `window` when it exists.
        var selfSymbol = typeChecker.GetGlobalSymbol("self", SymbolFlags.Value, null /*diagnostic*/);
        if (selfSymbol != null && typeChecker.GetTypeOfSymbolAtLocation(selfSymbol, file) == t)
        {
            return true;
        }
        var globalSymbol = typeChecker.GetGlobalSymbol("global", SymbolFlags.Value, null /*diagnostic*/);
        if (globalSymbol != null && typeChecker.GetTypeOfSymbolAtLocation(globalSymbol, file) == t)
        {
            return true;
        }
        var globalThisSymbol = typeChecker.GetGlobalSymbol("globalThis", SymbolFlags.Value, null /*diagnostic*/);
        if (globalThisSymbol != null && typeChecker.GetTypeOfSymbolAtLocation(globalThisSymbol, file) == t)
        {
            return true;
        }
        return false;
    }

    internal static Node tryGetTypeLiteralNode(Node node)
    {
        if (node == null)
        {
            return null;
        }

        var parent = node.Parent;
        switch (node.Kind)
        {
            case Kind.OpenBraceToken:
                if (IsTypeLiteralNode(parent))
                {
                    return parent;
                }
                break;
            case Kind.SemicolonToken or Kind.CommaToken or Kind.Identifier:
                if (parent.Kind == Kind.PropertySignature && IsTypeLiteralNode(parent.Parent))
                {
                    return parent.Parent;
                }
                break;
        }

        return null;
    }

    internal static Type getConstraintOfTypeArgumentProperty(Node node, Checker typeChecker)
    {
        if (node == null)
        {
            return null;
        }

        if (IsTypeNode(node))
        {
            var constraint = typeChecker.GetTypeArgumentConstraint(node);
            if (constraint != null)
            {
                return constraint;
            }
        }

        var t = getConstraintOfTypeArgumentProperty(node.Parent, typeChecker);
        if (t == null)
        {
            return null;
        }

        switch (node.Kind)
        {
            case Kind.PropertySignature:
                // Try to get the reparsed node first - we may be in JSDoc.
                var reparsed = GetReparsedNodeForNode(node);
                if (reparsed.Symbol() is { } symbol)
                {
                    return typeChecker.GetTypeOfPropertyOfContextualType(t, symbol.Name());
                }

                // In some cases, we won't have a corresponding symbol
                // (e.g. JSDoc types that never get re-attached) so we'll use
                // the name as declared by the property as a best-effort.
                if (TryGetTextOfPropertyName(reparsed.Name()) is (var name, true))
                {
                    return typeChecker.GetTypeOfPropertyOfContextualType(t, name);
                }

                return null;
            case Kind.ColonToken:
                if (node.Parent.Kind == Kind.PropertySignature)
                {
                    // The cursor is at a property value location like `Foo<{ x: | }`.
                    // `t` already refers to the appropriate property type.
                    return t;
                }
                break;
            case Kind.IntersectionType or Kind.TypeLiteral or Kind.UnionType:
                return t;
            case Kind.OpenBracketToken:
                return typeChecker.GetElementTypeOfArrayType(t);
        }

        return null;
    }

    internal static Node tryGetObjectLikeCompletionContainer(Node contextToken, int position, SourceFile file)
    {
        if (contextToken == null)
        {
            return null;
        }

        var parent = contextToken.Parent;
        switch (contextToken.Kind)
        {
            // const x = { |
            // const x = { a: 0, |
            case Kind.OpenBraceToken or Kind.CommaToken:
                if (IsObjectLiteralExpression(parent) || IsObjectBindingPattern(parent))
                {
                    return parent;
                }
                break;
            case Kind.AsteriskToken:
                if (IsMethodDeclaration(parent) && IsObjectLiteralExpression(parent.Parent))
                {
                    return parent.Parent;
                }
                break;
            case Kind.AsyncKeyword:
                if (IsObjectLiteralExpression(parent.Parent))
                {
                    return parent.Parent;
                }
                break;
            case Kind.Identifier:
                if (contextToken.Text() == "async" && IsShorthandPropertyAssignment(parent))
                {
                    return parent.Parent;
                }
                else
                {
                    if (IsObjectLiteralExpression(parent.Parent) &&
                        (IsSpreadAssignment(parent) ||
                            IsShorthandPropertyAssignment(parent) &&
                                getLineOfPosition(file, contextToken.End()) != getLineOfPosition(file, position)))
                    {
                        return parent.Parent;
                    }
                    var ancestorNode = FindAncestor(parent, IsPropertyAssignment);
                    if (ancestorNode != null && LsUtilities.GetLastToken(ancestorNode, file) == contextToken && IsObjectLiteralExpression(ancestorNode.Parent))
                    {
                        return ancestorNode.Parent;
                    }
                }
                break;
            default:
            {
                if (parent.Parent != null && parent.Parent.Parent != null &&
                    (IsMethodDeclaration(parent.Parent) ||
                        IsGetAccessorDeclaration(parent.Parent) ||
                        IsSetAccessorDeclaration(parent.Parent)) &&
                    IsObjectLiteralExpression(parent.Parent.Parent))
                {
                    return parent.Parent.Parent;
                }
                if (IsSpreadAssignment(parent) && IsObjectLiteralExpression(parent.Parent))
                {
                    return parent.Parent;
                }
                var ancestorNode = FindAncestor(parent, IsPropertyAssignment);
                if (contextToken.Kind != Kind.ColonToken &&
                    ancestorNode != null && LsUtilities.GetLastToken(ancestorNode, file) == contextToken &&
                    IsObjectLiteralExpression(ancestorNode.Parent))
                {
                    return ancestorNode.Parent;
                }
                break;
            }
        }

        return null;
    }

    internal static Type tryGetObjectLiteralContextualType(Node node, Checker typeChecker)
    {
        var t = typeChecker.GetContextualType(node, ContextFlags.None);
        if (t != null)
        {
            return t;
        }

        var parent = WalkUpParenthesizedExpressions(node.Parent);
        if (IsBinaryExpression(parent) &&
            parent.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken &&
            node == parent.AsBinaryExpression().Left)
        {
            // Object literal is assignment pattern: ({ | } = x)
            return typeChecker.GetTypeAtLocation(parent);
        }
        if (IsExpression(parent))
        {
            // f(() => (({ | })));
            return typeChecker.GetContextualType(parent, ContextFlags.None);
        }

        return null;
    }

    internal static Symbol[] getPropertiesForObjectExpression(Type contextualType, Type completionsType, Node obj, Checker typeChecker)
    {
        bool hasCompletionsType = completionsType != null && completionsType != contextualType;
        Type[] types = contextualType.IsUnion() ? contextualType.Types() : [contextualType];
        var promiseFilteredContextualType = typeChecker.GetUnionType(
            CoreUtil.Filter(types, typeChecker, static (typeChecker, t) => typeChecker.GetPromisedTypeOfPromise(t) == null));

        var t = hasCompletionsType && (completionsType.Flags() & TypeFlags.AnyOrUnknown) == 0
            ? typeChecker.GetUnionType([promiseFilteredContextualType, completionsType])
            : promiseFilteredContextualType;

        // Filter out members whose only declaration is the object literal itself to avoid
        // self-fulfilling completions like:
        //
        // function f<T>(x: T) {}
        // f({ abc/**/: "" }) // `abc` is a member of `T` but only because it declares itself
        static bool hasDeclarationOtherThanSelf(Node obj, Symbol member)
        {
            var declarations = member.Declarations();
            return declarations is null or [] || CoreUtil.Some<Node, Node>(declarations, obj, static (obj, decl) => decl.Parent != obj);
        }

        var properties = getApparentProperties(t, obj, typeChecker) ?? [];
        if (t.IsClass() && containsNonPublicProperties(properties))
        {
            return [];
        }
        else if (hasCompletionsType)
        {
            return CoreUtil.Filter(properties, obj, hasDeclarationOtherThanSelf) ?? [];
        }
        else
        {
            return properties;
        }
    }

    internal static Symbol[] getApparentProperties(Type t, Node node, Checker typeChecker)
    {
        if (!t.IsUnion())
        {
            return typeChecker.GetApparentProperties(t);
        }
        return typeChecker.GetAllPossiblePropertiesOfTypes(CoreUtil.Filter(t.Types(), (typeChecker, node), static (s, memberType) =>
            !((memberType.Flags() & TypeFlags.Primitive) != 0 ||
                s.typeChecker.IsArrayLikeType(memberType) ||
                s.typeChecker.IsTypeInvalidDueToUnionDiscriminant(memberType, s.node) ||
                s.typeChecker.TypeHasCallOrConstructSignatures(memberType) ||
                memberType.IsClass() && containsNonPublicProperties(s.typeChecker.GetApparentProperties(memberType)))));
    }

    internal static bool containsNonPublicProperties(Symbol[] props) =>
        CoreUtil.Some<Symbol>(props, static p => (CheckerUtil.GetDeclarationModifierFlagsFromSymbol(p) & ModifierFlags.NonPublicAccessibilityModifier) != 0);

    /// <summary>
    /// Filters out members that are already declared in the object literal or binding pattern.
    /// Also computes the set of existing members declared by spread assignment (null: there are none).
    /// </summary>
    internal static (List<Symbol> filteredMembers, HashSet<string> spreadMemberNames) filterObjectMembersList(
        ReadOnlySpan<Symbol> contextualMemberSymbols,
        ReadOnlySpan<Node> existingMembers,
        SourceFile file,
        int position,
        Checker typeChecker)
    {
        var filteredSymbols = new List<Symbol>(contextualMemberSymbols.Length);
        if (existingMembers.Length == 0)
        {
            filteredSymbols.AddRange(contextualMemberSymbols);
            return (filteredSymbols, null);
        }

        HashSet<string> membersDeclaredBySpreadAssignment = null;
        HashSet<string> existingMemberNames = [];
        foreach (var member in existingMembers)
        {
            // Ignore omitted expressions for missing members.
            if (member.Kind is not (Kind.PropertyAssignment or
                Kind.ShorthandPropertyAssignment or
                Kind.BindingElement or
                Kind.MethodDeclaration or
                Kind.GetAccessor or
                Kind.SetAccessor or
                Kind.SpreadAssignment))
            {
                continue;
            }

            // If this is the current item we are editing right now, do not filter it out.
            if (isCurrentlyEditingNode(member, file, position))
            {
                continue;
            }

            string existingName = "";

            if (IsSpreadAssignment(member))
            {
                setMemberDeclaredBySpreadAssignment(member, ref membersDeclaredBySpreadAssignment, typeChecker);
            }
            else if (IsBindingElement(member) && member.PropertyName() != null)
            {
                // include only identifiers in completion list
                if (member.PropertyName().Kind == Kind.Identifier)
                {
                    existingName = member.PropertyName().Text();
                }
            }
            else
            {
                // TODO: Account for computed property name
                // NOTE: if one only performs this step when m.name is an identifier,
                // things like '__proto__' are not filtered out.
                var name = GetNameOfDeclaration(member);
                if (name != null && IsPropertyNameLiteral(name))
                {
                    existingName = name.Text();
                }
            }

            if (existingName != "")
            {
                existingMemberNames.Add(existingName);
            }
        }

        foreach (var m in contextualMemberSymbols)
        {
            if (!existingMemberNames.Contains(m.Name()))
            {
                filteredSymbols.Add(m);
            }
        }

        return (filteredSymbols, membersDeclaredBySpreadAssignment);
    }

    internal static bool isCurrentlyEditingNode(Node node, SourceFile file, int position)
    {
        int start = AstNavUtil.GetStartOfNode(node, file, false /*includeJSDoc*/);
        return start <= position && position <= node.End();
    }

    internal static void setMemberDeclaredBySpreadAssignment(Node declaration, ref HashSet<string> members, Checker typeChecker)
    {
        var expression = declaration.Expression();
        var symbol = typeChecker.GetSymbolAtLocation(expression);
        var t = symbol != null ? typeChecker.GetTypeOfSymbolAtLocation(symbol, expression) : null;
        if (t != null && (t.Flags() & TypeFlags.StructuredType) != 0)
        {
            foreach (var property in t.AsStructuredType().Properties() ?? [])
            {
                (members ??= []).Add(property.Name());
            }
        }
    }

    /// <summary>
    /// Returns the immediate owning class declaration of a context token,
    /// on the condition that one exists and that the context implies completion should be given.
    /// </summary>
    internal static Node tryGetConstructorLikeCompletionContainer(Node contextToken)
    {
        if (contextToken == null)
        {
            return null;
        }

        var parent = contextToken.Parent;
        switch (contextToken.Kind)
        {
            case Kind.OpenParenToken or Kind.CommaToken:
                return IsConstructorDeclaration(parent) ? parent : null;
            default:
                return isConstructorParameterCompletion(contextToken) ? parent.Parent : null;
        }
    }

    internal static bool isConstructorParameterCompletion(Node node) =>
        node.Parent != null && IsParameterDeclaration(node.Parent) && IsConstructorDeclaration(node.Parent.Parent) &&
        (IsParameterPropertyModifier(node.Kind) || IsDeclarationName(node));

    /// <summary>
    /// Returns the immediate owning class declaration of a context token,
    /// on the condition that one exists and that the context implies completion should be given.
    /// </summary>
    internal static Node tryGetObjectTypeDeclarationCompletionContainer(SourceFile file, Node contextToken, Node location, int position)
    {
        // class c { method() { } | method2() { } }
        switch (location.Kind)
        {
            case Kind.SyntaxList:
                if (IsObjectTypeDeclaration(location.Parent))
                {
                    return location.Parent;
                }
                return null;
            case Kind.EndOfFile:
                if (location.Parent.StatementList()?.Nodes is { Length: > 0 } statements && IsObjectTypeDeclaration(statements[^1]))
                {
                    var cls = statements[^1];
                    if (AstNavUtil.FindChildOfKind(cls, Kind.CloseBraceToken, file) == null)
                    {
                        return cls;
                    }
                }
                break;
            case Kind.PrivateIdentifier:
                if (IsPropertyDeclaration(location.Parent))
                {
                    return FindAncestor(location, IsClassLike);
                }
                break;
            case Kind.Identifier:
                var originalKeywordKind = ScannerUtil.IdentifierToKeywordKind(location.AsIdentifier());
                if (originalKeywordKind != Kind.Unknown)
                {
                    return null;
                }
                // class c { public prop = c| }
                if (IsPropertyDeclaration(location.Parent) && location.Parent.Initializer() == location)
                {
                    return null;
                }
                // class c extends React.Component { a: () => 1\n compon| }
                if (isFromObjectTypeDeclaration(location))
                {
                    return FindAncestor(location, IsObjectTypeDeclaration);
                }
                break;
        }

        if (contextToken == null)
        {
            return null;
        }

        // class C { blah; constructor/**/ }
        // or
        // class C { blah \n constructor/**/ }
        if (location.Kind == Kind.ConstructorKeyword ||
            (IsIdentifier(contextToken) && IsPropertyDeclaration(contextToken.Parent) && IsClassLike(location)))
        {
            return FindAncestor(contextToken, IsClassLike);
        }

        switch (contextToken.Kind)
        {
            // class c { public prop = | /* global completions */ }
            case Kind.EqualsToken:
                return null;
            // class c {getValue(): number; | }
            // class c { method() { } | }
            case Kind.SemicolonToken or Kind.CloseBraceToken:
                // class c { method() { } b| }
                if (isFromObjectTypeDeclaration(location) && location.Parent.Name() == location)
                {
                    return location.Parent.Parent;
                }
                if (IsObjectTypeDeclaration(location))
                {
                    return location;
                }
                return null;
            // class c { |
            // class c {getValue(): number, | }
            case Kind.OpenBraceToken or Kind.CommaToken:
                if (IsObjectTypeDeclaration(contextToken.Parent))
                {
                    return contextToken.Parent;
                }
                return null;
            default:
                if (IsObjectTypeDeclaration(location))
                {
                    // class C extends React.Component { a: () => 1\n| }
                    // class C { prop = ""\n | }
                    if (getLineOfPosition(file, contextToken.End()) != getLineOfPosition(file, position))
                    {
                        return location;
                    }
                    bool isInClass = IsClassLike(contextToken.Parent.Parent);
                    bool isValidKeyword(Kind kind) => isInClass ? isClassMemberCompletionKeyword(kind) : isInterfaceOrTypeLiteralCompletionKeyword(kind);

                    if (isValidKeyword(contextToken.Kind) || contextToken.Kind == Kind.AsteriskToken ||
                        IsIdentifier(contextToken) && isValidKeyword(ScannerUtil.IdentifierToKeywordKind(contextToken.AsIdentifier())))
                    {
                        return contextToken.Parent.Parent;
                    }
                }

                return null;
        }
    }

    internal static bool isFromObjectTypeDeclaration(Node node) =>
        node.Parent != null && IsClassOrTypeElement(node.Parent) && IsObjectTypeDeclaration(node.Parent.Parent);

    /// <summary>
    /// Filters out completion suggestions for class elements.
    /// PERF: Go returns the symbols that it appends to its own; here they go to <paramref name="symbols"/> directly.
    /// </summary>
    internal static void filterClassMembersList(
        List<Symbol> baseSymbols,
        ReadOnlySpan<Node> existingMembers,
        ModifierFlags classElementModifierFlags,
        SourceFile file,
        int position,
        List<Symbol> symbols)
    {
        HashSet<string> existingMemberNames = [];
        foreach (var member in existingMembers)
        {
            // Ignore omitted expressions for missing members.
            if (member.Kind is not (Kind.PropertyDeclaration or
                Kind.MethodDeclaration or
                Kind.GetAccessor or
                Kind.SetAccessor))
            {
                continue;
            }

            // If this is the current item we are editing right now, do not filter it out
            if (isCurrentlyEditingNode(member, file, position))
            {
                continue;
            }

            // Don't filter member even if the name matches if it is declared private in the list.
            if ((member.ModifierFlags() & ModifierFlags.Private) != 0)
            {
                continue;
            }

            // Do not filter it out if the static presence doesn't match.
            if (IsStatic(member) != ((classElementModifierFlags & ModifierFlags.Static) != 0))
            {
                continue;
            }

            string existingName = GetPropertyNameForPropertyNameNode(member.Name());
            if (existingName != "")
            {
                existingMemberNames.Add(existingName);
            }
        }

        foreach (var propertySymbol in baseSymbols)
        {
            if (!existingMemberNames.Contains(SymbolName(propertySymbol)) &&
                propertySymbol.Declarations() is { Length: > 0 } &&
                (CheckerUtil.GetDeclarationModifierFlagsFromSymbol(propertySymbol) & ModifierFlags.Private) == 0 &&
                !(propertySymbol.ValueDeclaration() is { } valueDeclaration && IsPrivateIdentifierClassElementDeclaration(valueDeclaration)))
            {
                symbols.Add(propertySymbol);
            }
        }
    }

    internal static Node tryGetContainingJsxElement(Node contextToken, SourceFile file)
    {
        if (contextToken == null)
        {
            return null;
        }

        var parent = contextToken.Parent;
        switch (contextToken.Kind)
        {
            case Kind.GreaterThanToken:
            case Kind.LessThanSlashToken:
            case Kind.SlashToken:
            case Kind.Identifier:
            case Kind.PropertyAccessExpression:
            case Kind.JsxNamespacedName:
            case Kind.JsxAttributes:
            case Kind.JsxAttribute:
            case Kind.JsxSpreadAttribute:
                if (parent is { Kind: Kind.JsxSelfClosingElement or Kind.JsxOpeningElement })
                {
                    if (contextToken.Kind == Kind.GreaterThanToken)
                    {
                        var precedingToken = AstNavUtil.FindPrecedingToken(file, contextToken.Pos());
                        if (parent.TypeArguments() is null or { Length: 0 } ||
                            precedingToken != null && precedingToken.Kind == Kind.SlashToken)
                        {
                            return null;
                        }
                    }
                    return parent;
                }
                else if (parent != null && IsJsxNamespacedName(parent) &&
                    parent.Parent is { Kind: Kind.JsxSelfClosingElement or Kind.JsxOpeningElement })
                {
                    return parent.Parent;
                }
                else if (parent != null && parent.Kind == Kind.JsxAttribute)
                {
                    // Currently we parse JsxOpeningLikeElement as:
                    //      JsxOpeningLikeElement
                    //          attributes: JsxAttributes
                    //             properties: NodeArray<JsxAttributeLike>
                    return parent.Parent.Parent;
                }
                break;
            // The context token is the closing } or " of an attribute, which means
            // its parent is a JsxExpression, whose parent is a JsxAttribute,
            // whose parent is a JsxOpeningLikeElement
            case Kind.StringLiteral:
                if (parent is { Kind: Kind.JsxAttribute or Kind.JsxSpreadAttribute })
                {
                    // Currently we parse JsxOpeningLikeElement as:
                    //      JsxOpeningLikeElement
                    //          attributes: JsxAttributes
                    //             properties: NodeArray<JsxAttributeLike>
                    return parent.Parent.Parent;
                }
                break;
            case Kind.CloseBraceToken:
                if (parent != null && parent.Kind == Kind.JsxExpression &&
                    parent.Parent != null && parent.Parent.Kind == Kind.JsxAttribute)
                {
                    // Currently we parse JsxOpeningLikeElement as:
                    //      JsxOpeningLikeElement
                    //          attributes: JsxAttributes
                    //             properties: NodeArray<JsxAttributeLike>
                    //                  each JsxAttribute can have initializer as JsxExpression
                    return parent.Parent.Parent.Parent;
                }
                if (parent != null && parent.Kind == Kind.JsxSpreadAttribute)
                {
                    // Currently we parse JsxOpeningLikeElement as:
                    //      JsxOpeningLikeElement
                    //          attributes: JsxAttributes
                    //             properties: NodeArray<JsxAttributeLike>
                    return parent.Parent.Parent;
                }
                break;
        }

        return null;
    }

    /// <summary>
    /// Filters out completion suggestions from 'symbols' according to existing JSX attributes.
    /// </summary>
    /// <returns>
    /// Symbols to be suggested in a JSX element, barring those whose attributes
    /// do not occur at the current position and have not otherwise been typed.
    /// </returns>
    internal static (List<Symbol> filteredMembers, HashSet<string> spreadMemberNames) filterJsxAttributes(
        ReadOnlySpan<Symbol> symbols,
        ReadOnlySpan<Node> attributes,
        SourceFile file,
        int position,
        Checker typeChecker)
    {
        HashSet<string> existingNames = [];
        HashSet<string> membersDeclaredBySpreadAssignment = null;
        foreach (var attr in attributes)
        {
            // If this is the item we are editing right now, do not filter it out.
            if (isCurrentlyEditingNode(attr, file, position))
            {
                continue;
            }

            if (attr.Kind == Kind.JsxAttribute)
            {
                existingNames.Add(attr.Name().Text());
            }
            else if (IsJsxSpreadAttribute(attr))
            {
                setMemberDeclaredBySpreadAssignment(attr, ref membersDeclaredBySpreadAssignment, typeChecker);
            }
        }

        var filtered = new List<Symbol>(symbols.Length);
        foreach (var a in symbols)
        {
            if (!existingNames.Contains(a.Name()))
            {
                filtered.Add(a);
            }
        }
        return (filtered, membersDeclaredBySpreadAssignment);
    }

    internal static bool isTypeKeywordTokenOrIdentifier(Node node) =>
        IsTypeKeywordToken(node) ||
        IsIdentifier(node) && ScannerUtil.IdentifierToKeywordKind(node.AsIdentifier()) == Kind.TypeKeyword;
}

public sealed partial class LanguageService
{
    /// <summary>
    /// Returns the item defaults for completion items, if that capability is supported.
    /// Otherwise, if some item default is not supported by client, sets that property on each item.
    /// </summary>
    private CompletionItemDefaults setItemDefaults(
        Context ctx,
        int position,
        SourceFile file,
        List<CompletionItem> items,
        string[] defaultCommitCharacters,
        Range? optionalReplacementSpan)
    {
        CompletionItemDefaults itemDefaults = null;
        if (defaultCommitCharacters != null)
        {
            bool supportsItemCommitCharacters = clientSupportsItemCommitCharacters(ctx);
            if (clientSupportsDefaultCommitCharacters(ctx) && supportsItemCommitCharacters)
            {
                itemDefaults = new CompletionItemDefaults
                {
                    CommitCharacters = defaultCommitCharacters,
                };
            }
            else if (supportsItemCommitCharacters)
            {
                foreach (var (item, _) in items)
                {
                    item.CommitCharacters ??= defaultCommitCharacters;
                }
            }
        }
        if (optionalReplacementSpan is { } replacementSpan)
        {
            // Ported from vscode ts extension.
            var (end, fidelity) = createLspPosition(position, file);
            if (!fidelity.IsExact())
            {
                return itemDefaults;
            }
            var insertRange = new Range
            {
                Start = replacementSpan.Start,
                End = end,
            };
            if (clientSupportsDefaultEditRange(ctx))
            {
                itemDefaults ??= new CompletionItemDefaults();
                itemDefaults.EditRange = new EditRangeWithInsertReplace
                {
                    Insert = insertRange,
                    Replace = replacementSpan,
                };
                foreach (var (item, _) in items)
                {
                    // If `editRange` is set, `insertText` is ignored by the client, so we need to
                    // provide `textEdit` instead.
                    if (item.InsertText != null && item.TextEdit == null)
                    {
                        item.TextEdit = new InsertReplaceEdit
                        {
                            NewText = item.InsertText,
                            Insert = insertRange,
                            Replace = replacementSpan,
                        };
                        item.InsertText = null;
                    }
                }
            }
            else if (clientSupportsItemInsertReplace(ctx))
            {
                foreach (var (item, _) in items)
                {
                    if (item.TextEdit == null)
                    {
                        item.TextEdit = new InsertReplaceEdit
                        {
                            NewText = item.InsertText ?? item.Label,
                            Insert = insertRange,
                            Replace = replacementSpan,
                        };
                    }
                }
            }
        }

        return itemDefaults;
    }

    private CompletionList specificKeywordCompletionInfo(
        Context ctx,
        int position,
        SourceFile file,
        List<CompletionItem> items,
        bool isNewIdentifierLocation,
        Range? optionalReplacementSpan)
    {
        var itemDefaults = setItemDefaults(ctx, position, file, items, getDefaultCommitCharacters(isNewIdentifierLocation), optionalReplacementSpan);
        return new CompletionList
        {
            IsIncomplete = false,
            ItemDefaults = itemDefaults,
            Items = items,
        };
    }

    private CompletionList getJsxClosingTagCompletion(Context ctx, Node location, SourceFile file, int position)
    {
        // We wanna walk up the tree till we find a JSX closing element.
        var jsxClosingElement = FindAncestorOrQuit(location, static node => node.Kind switch
        {
            Kind.JsxClosingElement => FindAncestorResult.True,
            Kind.LessThanSlashToken or Kind.GreaterThanToken or Kind.Identifier or Kind.PropertyAccessExpression => FindAncestorResult.False,
            _ => FindAncestorResult.Quit,
        });

        if (jsxClosingElement == null)
        {
            return null;
        }

        // In the TypeScript JSX element, if such element is not defined. When users query for completion at closing tag,
        // instead of simply giving unknown value, the completion will return the tag-name of an associated opening-element.
        // For example:
        //     var x = <div> </ /*1*/
        // The completion list at "1" will contain "div>" with type any
        // And at `<div> </ /*1*/ >` (with a closing `>`), the completion list will contain "div".
        // And at property access expressions `<MainComponent.Child> </MainComponent. /*1*/ >` the completion will
        // return full closing tag with an optional replacement span
        // For example:
        //     var x = <MainComponent.Child> </     MainComponent /*1*/  >
        //     var y = <MainComponent.Child> </   /*2*/   MainComponent >
        // the completion list at "1" and "2" will contain "MainComponent.Child" with a replacement span of closing tag name
        bool hasClosingAngleBracket = AstNavUtil.FindChildOfKind(jsxClosingElement, Kind.GreaterThanToken, file) != null;
        var tagName = jsxClosingElement.Parent.AsJsxElement().OpeningElement.TagName();
        string closingTag = ScannerUtil.GetTextOfNode(tagName);
        string fullClosingTag = hasClosingAngleBracket ? closingTag : closingTag + ">";
        var (optionalReplacementSpan, fidelity) = createLspRangeFromNode(jsxClosingElement.TagName(), file);
        if (!fidelity.IsExact())
        {
            return null;
        }
        var defaultCommitCharacters = getDefaultCommitCharacters(false /*isNewIdentifierLocation*/);

        var item = createLSPCompletionItem(
            ctx,
            fullClosingTag /*name*/,
            "" /*insertText*/,
            "" /*filterText*/,
            SortText.LocationPriority,
            ScriptElementKind.ClassElement,
            ScriptElementKindModifier.None /*kindModifiers*/,
            null /*replacementSpan*/,
            null /*commitCharacters*/,
            null /*labelDetails*/,
            file,
            position,
            true /*isMemberCompletion*/,
            false /*isSnippet*/,
            false /*hasAction*/,
            false /*preselect*/,
            "" /*source*/,
            null /*autoImportEntryData*/, // !!! jsx autoimports
            null /*additionalTextEdits*/,
            null /*detail*/);
        List<CompletionItem> items = [new CompletionItem(item)];
        var itemDefaults = setItemDefaults(ctx, position, file, items, defaultCommitCharacters, optionalReplacementSpan);

        return new CompletionList
        {
            IsIncomplete = false,
            ItemDefaults = itemDefaults,
            Items = items,
        };
    }
}

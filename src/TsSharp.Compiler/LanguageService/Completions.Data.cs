// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go (getCompletionData)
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
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using LspCompletionItem = TsSharp.Lsp.LsProto.CompletionItem;
using LspCompletionList = TsSharp.Lsp.LsProto.CompletionList;
using Range = TsSharp.Lsp.LsProto.Range;
using Signature = TsSharp.Checking.Signature;
using SymbolTable = TsSharp.Ast.SymbolTable;
using Type = TsSharp.Checking.Type;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    // PERF: Go's closures are local functions, and nothing in this method may capture its variables in a lambda: then
    // they live in a struct on the stack.
    private (completionData, Exception) getCompletionData(Context ctx, Checker typeChecker, SourceFile file, int position, UserPreferences preferences, bool forItemResolve)
    {
        bool inCheckedFile = isCheckedFile(file, GetProgram().Options());

        var currentToken = AstNavUtil.GetTokenAtPosition(file, position);

        var insideComment = isInComment(file, position, currentToken);

        bool insideJSDocTagTypeExpression = false;
        bool insideJsDocImportTag = false;
        bool isInSnippetScope = false;
        if (insideComment != null)
        {
            if (hasDocComment(file, position))
            {
                if (position > 0 && file.Text()[position - 1] == '@')
                {
                    // The current position is next to the '@' sign, when no tag name being provided yet.
                    // Provide a full list of tag names
                    return (new completionDataJSDocTagName(), null);
                }
                else
                {
                    // When completion is requested without "@", we will have check to make sure that
                    // there are no comments prefix the request position. We will only allow "*" and space.
                    // e.g
                    //   /** |c| /*
                    //
                    //   /**
                    //     |c|
                    //    */
                    //
                    //   /**
                    //    * |c|
                    //    */
                    //
                    //   /**
                    //    *         |c|
                    //    */
                    int lineStart = FormatUtil.GetLineStartPositionForPosition(position, file);
                    bool noCommentPrefix = true;
                    foreach (char r in file.Text().AsSpan(lineStart, position - lineStart))
                    {
                        if (!(StringUtil.IsWhiteSpaceSingleLine(r) || r is '*' or '/' or '(' or ')' or '|'))
                        {
                            noCommentPrefix = false;
                            break;
                        }
                    }
                    if (noCommentPrefix)
                    {
                        return (new completionDataJSDocTag(), null);
                    }
                }
            }

            // Completion should work inside certain JSDoc tags. For example:
            //     /** @type {number | string} */
            // Completion should work in the brackets
            if (getJSDocTagAtPosition(currentToken, position) is { } tag)
            {
                if (tag.TagName().Pos() <= position && position <= tag.TagName().End())
                {
                    return (new completionDataJSDocTagName(), null);
                }
                if (IsJSDocImportTag(tag))
                {
                    insideJsDocImportTag = true;
                }
                else
                {
                    if (tryGetTypeExpressionFromTag(tag) is { } typeExpression)
                    {
                        currentToken = AstNavUtil.GetTokenAtPosition(file, position);
                        if (currentToken == null ||
                            (!IsDeclarationName(currentToken) &&
                                (currentToken.Parent.Kind != Kind.JSDocPropertyTag ||
                                    currentToken.Parent.Name() != currentToken)))
                        {
                            // Use as type location if inside tag's type expression
                            insideJSDocTagTypeExpression = isCurrentlyEditingNode(typeExpression, file, position);
                        }
                    }
                    if (!insideJSDocTagTypeExpression &&
                        IsJSDocParameterTag(tag) &&
                        (NodeIsMissing(tag.Name()) || tag.Name().Pos() <= position && position <= tag.Name().End()))
                    {
                        return (new completionDataJSDocParameterName(tag.AsJSDocParameterOrPropertyTag()), null);
                    }
                }
            }

            if (!insideJSDocTagTypeExpression && !insideJsDocImportTag)
            {
                // Proceed if the current position is in JSDoc tag expression; otherwise it is a normal
                // comment or the plain text part of a JSDoc comment, so no completion should be available
                return (null, null);
            }
        }

        // The decision to provide completion depends on the contextToken, which is determined through the previousToken.
        // Note: 'previousToken' (and thus 'contextToken') can be undefined if we are the beginning of the file
        bool isJSOnlyLocation = !insideJSDocTagTypeExpression && !insideJsDocImportTag && IsSourceFileJS(file);
        var (contextToken, previousToken) = getRelevantTokens(position, file);

        // Find the node where completion is requested on.
        // Also determine whether we are trying to complete with members of that node
        // or attributes of a JSX tag.
        var node = currentToken;
        Node propertyAccessToConvert = null;
        bool isRightOfDot = false;
        bool isRightOfQuestionDot = false;
        bool isRightOfOpenTag = false;
        bool isStartingCloseTag = false;
        jsxInitializer jsxInitializer = default;
        bool isJsxIdentifierExpected = false;
        importStatementCompletionInfo importStatementCompletion = null;
        var location = AstNavUtil.GetTouchingPropertyName(file, position);
        var keywordFilters = KeywordCompletionFilters.None;
        bool isNewIdentifierLocation = false;
        // !!! flags := CompletionInfoFlagsNone
        string[] defaultCommitCharacters = null;

        if (contextToken != null)
        {
            var importStatementCompletionInfo = getImportStatementCompletionInfo(contextToken, file);
            if (importStatementCompletionInfo.keywordCompletion != Kind.Unknown)
            {
                if (importStatementCompletionInfo.isKeywordOnlyCompletion)
                {
                    return (new completionDataKeyword(
                        [
                            new CompletionItem(new LspCompletionItem
                            {
                                Label = ScannerUtil.TokenToString(importStatementCompletionInfo.keywordCompletion),
                                Kind = CompletionItemKind.Keyword,
                                SortText = SortText.GlobalsOrKeywords,
                            }),
                        ],
                        importStatementCompletionInfo.isNewIdentifierLocation), null);
                }
                keywordFilters = keywordFiltersFromSyntaxKind(importStatementCompletionInfo.keywordCompletion);
            }
            if (importStatementCompletionInfo.replacementSpan != null && preferences.CompletionPreferences.IncludeCompletionsForImportStatements.IsTrue())
            {
                // !!! flags |= CompletionInfoFlags.IsImportStatementCompletion;
                importStatementCompletion = importStatementCompletionInfo;
                isNewIdentifierLocation = importStatementCompletionInfo.isNewIdentifierLocation;
            }
            // Bail out if this is a known invalid completion location.
            if (importStatementCompletionInfo.replacementSpan == null && isCompletionListBlocker(contextToken, previousToken, location, file, position, typeChecker))
            {
                if (keywordFilters != KeywordCompletionFilters.None)
                {
                    var (isNewIdentifier, _) = computeCommitCharactersAndIsNewIdentifier(contextToken, file, position);
                    return (keywordCompletionData(keywordFilters, isJSOnlyLocation, isNewIdentifier), null);
                }
                return (null, null);
            }

            var parent = contextToken.Parent;
            if (contextToken.Kind is Kind.DotToken or Kind.QuestionDotToken)
            {
                isRightOfDot = contextToken.Kind == Kind.DotToken;
                isRightOfQuestionDot = contextToken.Kind == Kind.QuestionDotToken;
                switch (parent.Kind)
                {
                    case Kind.PropertyAccessExpression:
                        propertyAccessToConvert = parent;
                        node = propertyAccessToConvert.Expression();
                        var leftMostAccessExpression = GetLeftmostAccessExpression(parent);
                        if (NodeIsMissing(leftMostAccessExpression) ||
                            ((IsCallExpression(node) || IsFunctionLike(node)) &&
                                node.End() == contextToken.Pos() &&
                                LsUtilities.GetLastChild(node, file).Kind != Kind.CloseParenToken))
                        {
                            // This is likely dot from incorrectly parsed expression and user is starting to write spread
                            // eg: Math.min(./**/)
                            // const x = function (./**/) {}
                            // ({./**/})
                            return (null, null);
                        }
                        break;
                    case Kind.QualifiedName:
                        node = parent.AsQualifiedName().Left;
                        break;
                    case Kind.ModuleDeclaration:
                        node = parent.Name();
                        break;
                    case Kind.ImportType:
                        node = parent;
                        break;
                    case Kind.MetaProperty:
                        node = LsUtilities.GetFirstToken(parent, file);
                        if (node.Kind is not (Kind.ImportKeyword or Kind.NewKeyword))
                        {
                            throw new InvalidOperationException($"Unexpected token kind: {node.Kind}");
                        }
                        break;
                    default:
                        // There is nothing that precedes the dot, so this likely just a stray character
                        // or leading into a '...' token. Just bail out instead.
                        return (null, null);
                }
            }
            else if (importStatementCompletion == null)
            {
                // <UI.Test /* completion position */ />
                // If the tagname is a property access expression, we will then walk up to the top most of property access expression.
                // Then, try to get a JSX container and its associated attributes type.
                if (parent != null && parent.Kind == Kind.PropertyAccessExpression)
                {
                    contextToken = parent;
                    parent = parent.Parent;
                }

                // Fix location
                if (parent == location)
                {
                    switch (currentToken.Kind)
                    {
                        case Kind.GreaterThanToken:
                            if (parent.Kind is Kind.JsxElement or Kind.JsxOpeningElement)
                            {
                                location = currentToken;
                            }
                            break;
                        case Kind.LessThanSlashToken:
                            if (parent.Kind == Kind.JsxSelfClosingElement)
                            {
                                location = currentToken;
                            }
                            break;
                    }
                }

                switch (parent.Kind)
                {
                    case Kind.JsxClosingElement:
                        if (contextToken.Kind == Kind.LessThanSlashToken)
                        {
                            isStartingCloseTag = true;
                            location = contextToken;
                        }
                        break;
                    case Kind.BinaryExpression:
                        if (!binaryExpressionMayBeOpenTag(parent.AsBinaryExpression()))
                        {
                            break;
                        }
                        goto case Kind.JsxOpeningElement;
                    case Kind.JsxSelfClosingElement:
                    case Kind.JsxElement:
                    case Kind.JsxOpeningElement:
                        isJsxIdentifierExpected = true;
                        if (contextToken.Kind == Kind.LessThanToken)
                        {
                            isRightOfOpenTag = true;
                            location = contextToken;
                        }
                        break;
                    case Kind.JsxExpression:
                    case Kind.JsxSpreadAttribute:
                        // First case is for `<div foo={true} [||] />` or `<div foo={true} [||] ></div>`,
                        // `parent` will be `{true}` and `previousToken` will be `}`.
                        // Second case is for `<div foo={true} t[||] ></div>`.
                        // Second case must not match for `<div foo={undefine[||]}></div>`.
                        if (previousToken.Kind == Kind.CloseBraceToken ||
                            previousToken.Kind == Kind.Identifier && previousToken.Parent.Kind == Kind.JsxAttribute)
                        {
                            isJsxIdentifierExpected = true;
                        }
                        break;
                    case Kind.JsxAttribute:
                        // For `<div className="x" [||] ></div>`, `parent` will be JsxAttribute and `previousToken` will be its initializer.
                        if (parent.Initializer() == previousToken && previousToken.End() < position)
                        {
                            isJsxIdentifierExpected = true;
                        }
                        else
                        {
                            switch (previousToken.Kind)
                            {
                                case Kind.EqualsToken:
                                    jsxInitializer.isInitializer = true;
                                    break;
                                case Kind.Identifier:
                                    isJsxIdentifierExpected = true;
                                    // For `<div x=[|f/**/|]`, `parent` will be `x` and `previousToken.parent` will be `f` (which is its own JsxAttribute).
                                    // Note for `<div someBool f>` we don't want to treat this as a jsx inializer, instead it's the attribute name.
                                    if (parent != previousToken.Parent &&
                                        parent.Initializer() == null &&
                                        AstNavUtil.FindChildOfKind(parent, Kind.EqualsToken, file) != null)
                                    {
                                        jsxInitializer.isInitializer = true;
                                        jsxInitializer.initializer = previousToken;
                                    }
                                    break;
                            }
                        }
                        break;
                }
            }
        }

        var completionKind = CompletionKind.None;
        bool hasUnresolvedAutoImports = false;
        // This also gets mutated in nested-functions after the return
        List<Symbol> symbols = [];
        List<FixAndExport> autoImports = null;
        // Keys are indexes of `symbols`.
        Dictionary<int, symbolOriginInfo> symbolToOriginInfoMap = [];
        Dictionary<SymbolId, string> symbolToSortTextMap = [];
        HashSet<SymbolId> seenPropertySymbols = [];
        Exception searchError = null;
        bool isTypeOnlyLocation = insideJSDocTagTypeExpression || insideJsDocImportTag ||
            importStatementCompletion != null && location.Parent != null && IsTypeOnlyImportOrExportDeclaration(location.Parent) ||
            !isContextTokenValueLocation(contextToken) &&
                (isPossiblyTypeArgumentPosition(contextToken, file, typeChecker) ||
                    IsPartOfTypeNode(location) ||
                    isContextTokenTypeLocation(contextToken));

        void addSymbolOriginInfo(Symbol symbol, bool insertQuestionDot, bool insertAwait)
        {
            if (insertAwait && seenPropertySymbols.Add(GetSymbolId(symbol)))
            {
                symbolToOriginInfoMap[symbols.Count - 1] = new symbolOriginInfo(getNullableSymbolOriginInfoKind(symbolOriginInfoKind.Promise, insertQuestionDot));
            }
            else if (insertQuestionDot)
            {
                symbolToOriginInfoMap[symbols.Count - 1] = new symbolOriginInfo(symbolOriginInfoKind.Nullable);
            }
        }

        void addSymbolSortInfo(Symbol symbol)
        {
            if (isStaticProperty(symbol))
            {
                symbolToSortTextMap[GetSymbolId(symbol)] = SortText.LocalDeclarationPriority;
            }
        }

        void addPropertySymbol(Symbol symbol, bool insertAwait, bool insertQuestionDot)
        {
            // For a computed property with an accessible name like `Symbol.iterator`,
            // we'll add a completion for the *name* `Symbol` instead of for the property.
            // If this is e.g. [Symbol.iterator], add a completion for `Symbol`.
            Node computedPropertyName = null;
            foreach (var decl in symbol.Declarations() ?? [])
            {
                var name = GetNameOfDeclaration(decl);
                if (name != null && name.Kind == Kind.ComputedPropertyName)
                {
                    computedPropertyName = name;
                    break;
                }
            }

            if (computedPropertyName != null)
            {
                var leftMostName = getLeftMostName(computedPropertyName.Expression()); // The completion is for `Symbol`, not `iterator`.
                Symbol nameSymbol = null;
                if (leftMostName != null)
                {
                    nameSymbol = typeChecker.GetSymbolAtLocation(leftMostName);
                }
                // If this is nested like for `namespace N { export const sym = Symbol(); }`, we'll add the completion for `N`.
                Symbol firstAccessibleSymbol = null;
                if (nameSymbol != null)
                {
                    firstAccessibleSymbol = getFirstSymbolInChain(nameSymbol, contextToken, typeChecker);
                }
                SymbolId firstAccessibleSymbolId = 0;
                if (firstAccessibleSymbol != null)
                {
                    firstAccessibleSymbolId = GetSymbolId(firstAccessibleSymbol);
                }
                if (firstAccessibleSymbolId != 0 && seenPropertySymbols.Add(firstAccessibleSymbolId))
                {
                    symbols.Add(firstAccessibleSymbol);
                    symbolToSortTextMap[firstAccessibleSymbolId] = SortText.GlobalsOrKeywords;
                    var moduleSymbol = firstAccessibleSymbol.Parent();
                    if (moduleSymbol == null ||
                        !CheckerUtil.IsExternalModuleSymbol(moduleSymbol) ||
                        typeChecker.TryGetMemberInModuleExportsAndProperties(firstAccessibleSymbol.Name(), moduleSymbol) != firstAccessibleSymbol)
                    {
                        symbolToOriginInfoMap[symbols.Count - 1] = new symbolOriginInfo(getNullableSymbolOriginInfoKind(symbolOriginInfoKind.SymbolMember, insertQuestionDot));
                    }
                    else
                    {
                        // !!! auto-import symbol
                    }
                }
                else if (firstAccessibleSymbolId == 0 || !seenPropertySymbols.Contains(firstAccessibleSymbolId))
                {
                    symbols.Add(symbol);
                    addSymbolOriginInfo(symbol, insertQuestionDot, insertAwait);
                    addSymbolSortInfo(symbol);
                }
            }
            else
            {
                symbols.Add(symbol);
                addSymbolOriginInfo(symbol, insertQuestionDot, insertAwait);
                addSymbolSortInfo(symbol);
            }
        }

        void addTypeProperties(Type t, bool insertAwait, bool insertQuestionDot)
        {
            if (typeChecker.GetStringIndexType(t) != null)
            {
                isNewIdentifierLocation = true;
                defaultCommitCharacters = emptyCommitCharacters;
            }
            if (isRightOfQuestionDot && typeChecker.GetCallSignatures(t) is { Length: > 0 })
            {
                isNewIdentifierLocation = true;
                defaultCommitCharacters ??= allCommitCharacters; // Only invalid commit character here would be `(`.
            }

            var propertyAccess = node.Kind == Kind.ImportType ? node : node.Parent;

            if (inCheckedFile)
            {
                foreach (var symbol in typeChecker.GetApparentProperties(t) ?? [])
                {
                    if (typeChecker.IsValidPropertyAccessForCompletions(propertyAccess, t, symbol))
                    {
                        addPropertySymbol(symbol, false /*insertAwait*/, insertQuestionDot);
                    }
                }
            }
            else
            {
                // In javascript files, for union types, we don't just get the members that
                // the individual types have in common, we also include all the members that
                // each individual type has. This is because we're going to add all identifiers
                // anyways. So we might as well elevate the members that were at least part
                // of the individual types to a higher status since we know what they are.
                foreach (var symbol in getPropertiesForCompletion(t, typeChecker) ?? [])
                {
                    if (typeChecker.IsValidPropertyAccessForCompletions(propertyAccess, t, symbol))
                    {
                        symbols.Add(symbol);
                    }
                }
            }

            if (insertAwait)
            {
                var promiseType = typeChecker.GetPromisedTypeOfPromise(t);
                if (promiseType != null)
                {
                    foreach (var symbol in typeChecker.GetApparentProperties(promiseType) ?? [])
                    {
                        if (typeChecker.IsValidPropertyAccessForCompletions(propertyAccess, promiseType, symbol))
                        {
                            addPropertySymbol(symbol, true /*insertAwait*/, insertQuestionDot);
                        }
                    }
                }
            }
        }

        void getTypeScriptMemberSymbols()
        {
            // Right of dot member completion list
            completionKind = CompletionKind.PropertyAccess;

            // Since this is qualified name check it's a type node location
            bool isImportType = IsLiteralImportTypeNode(node);
            bool isTypeLocation = (isImportType && !node.AsImportTypeNode().IsTypeOf) ||
                IsPartOfTypeNode(node.Parent) ||
                isPossiblyTypeArgumentPosition(contextToken, file, typeChecker);
            bool isRhsOfImportDeclaration = isInRightSideOfInternalImportEqualsDeclaration(node);
            if (IsEntityName(node) || isImportType || IsPropertyAccessExpression(node))
            {
                bool isNamespaceName = IsModuleDeclaration(node.Parent);
                if (isNamespaceName)
                {
                    isNewIdentifierLocation = true;
                    defaultCommitCharacters = emptyCommitCharacters;
                }
                var symbol = typeChecker.GetSymbolAtLocation(node);
                if (symbol != null)
                {
                    symbol = CheckerUtil.SkipAlias(symbol, typeChecker);
                    if ((symbol.Flags() & (SymbolFlags.Module | SymbolFlags.Enum)) != 0)
                    {
                        var valueAccessNode = isImportType ? node : node.Parent;
                        // Extract module or enum members
                        foreach (var exportedSymbol in typeChecker.GetExportsOfModule(symbol) ?? [])
                        {
                            if (exportedSymbol == null)
                            {
                                throw new InvalidOperationException("getExporsOfModule() should all be defined");
                            }
                            bool isValidValueAccess(Symbol s) => typeChecker.IsValidPropertyAccess(valueAccessNode, s.Name());
                            bool isValidTypeAccess(Symbol s) => symbolCanBeReferencedAtTypeLocation(s, typeChecker, null);
                            bool isValidAccess;
                            if (isNamespaceName)
                            {
                                // At `namespace N.M/**/`, if this is the only declaration of `M`, don't include `M` as a completion.
                                isValidAccess = (exportedSymbol.Flags() & SymbolFlags.Namespace) != 0 &&
                                    !CoreUtil.Every<Node, Node>(exportedSymbol.Declarations(), node.Parent, static (parent, declaration) => declaration.Parent == parent);
                            }
                            else if (isRhsOfImportDeclaration)
                            {
                                // Any kind is allowed when dotting off namespace in internal import equals declaration
                                isValidAccess = isValidTypeAccess(exportedSymbol) || isValidValueAccess(exportedSymbol);
                            }
                            else if (isTypeLocation || insideJSDocTagTypeExpression)
                            {
                                isValidAccess = isValidTypeAccess(exportedSymbol);
                            }
                            else
                            {
                                isValidAccess = isValidValueAccess(exportedSymbol);
                            }
                            if (isValidAccess)
                            {
                                symbols.Add(exportedSymbol);
                            }
                        }

                        // If the module is merged with a value, we must get the type of the class and add its properties (for inherited static methods).
                        if (!isTypeLocation && !insideJSDocTagTypeExpression &&
                            CoreUtil.Some<Node>(symbol.Declarations(), static decl => decl.Kind is not (Kind.SourceFile or Kind.ModuleDeclaration or Kind.EnumDeclaration)))
                        {
                            var t = typeChecker.GetNonOptionalType(typeChecker.GetTypeOfSymbolAtLocation(symbol, node));
                            bool insertQuestionDot = false;
                            if (typeChecker.IsNullableType(t))
                            {
                                bool canCorrectToQuestionDot = isRightOfDot && !isRightOfQuestionDot &&
                                    !preferences.CompletionPreferences.IncludeAutomaticOptionalChainCompletions.IsFalse();
                                if (canCorrectToQuestionDot || isRightOfQuestionDot)
                                {
                                    t = typeChecker.GetNonNullableType(t);
                                    if (canCorrectToQuestionDot)
                                    {
                                        insertQuestionDot = true;
                                    }
                                }
                            }
                            addTypeProperties(t, (node.Flags & NodeFlags.AwaitContext) != 0, insertQuestionDot);
                        }

                        return;
                    }
                }
            }

            if (!isTypeLocation || CheckerUtil.IsInTypeQuery(node))
            {
                // microsoft/TypeScript#39946. Pulling on the type of a node inside of a function with a contextual `this` parameter can result in a circularity
                // if the `node` is part of the exprssion of a `yield` or `return`. This circularity doesn't exist at compile time because
                // we will check (and cache) the type of `this` *before* checking the type of the node.
                typeChecker.TryGetThisTypeAtEx(node, false /*includeGlobalThis*/, null);
                var t = typeChecker.GetNonOptionalType(typeChecker.GetTypeAtLocation(node));

                if (!isTypeLocation)
                {
                    bool insertQuestionDot = false;
                    if (typeChecker.IsNullableType(t))
                    {
                        bool canCorrectToQuestionDot = isRightOfDot && !isRightOfQuestionDot &&
                            !preferences.CompletionPreferences.IncludeAutomaticOptionalChainCompletions.IsFalse();

                        if (canCorrectToQuestionDot || isRightOfQuestionDot)
                        {
                            t = typeChecker.GetNonNullableType(t);
                            if (canCorrectToQuestionDot)
                            {
                                insertQuestionDot = true;
                            }
                        }
                    }
                    addTypeProperties(t, (node.Flags & NodeFlags.AwaitContext) != 0, insertQuestionDot);
                }
                else
                {
                    addTypeProperties(typeChecker.GetNonNullableType(t), false /*insertAwait*/, false /*insertQuestionDot*/);
                }
            }
        }

        // Aggregates relevant symbols for completion in object literals in type argument positions.
        globalsSearch tryGetObjectTypeLiteralInTypeArgumentCompletionSymbols()
        {
            var typeLiteralNode = tryGetTypeLiteralNode(contextToken);
            if (typeLiteralNode == null)
            {
                return globalsSearch.Continue;
            }

            var intersectionTypeNode = IsIntersectionTypeNode(typeLiteralNode.Parent) ? typeLiteralNode.Parent : null;
            var containerTypeNode = intersectionTypeNode ?? typeLiteralNode;

            var containerExpectedType = getConstraintOfTypeArgumentProperty(containerTypeNode, typeChecker);
            if (containerExpectedType == null)
            {
                return globalsSearch.Continue;
            }

            var containerActualType = typeChecker.GetTypeFromTypeNode(containerTypeNode);

            var members = getPropertiesForCompletion(containerExpectedType, typeChecker) ?? [];
            var existingMembers = getPropertiesForCompletion(containerActualType, typeChecker) ?? [];

            HashSet<string> existingMemberNames = [];
            foreach (var member in existingMembers)
            {
                existingMemberNames.Add(member.Name());
            }

            foreach (var member in members)
            {
                if (!existingMemberNames.Contains(member.Name()))
                {
                    symbols.Add(member);
                }
            }

            completionKind = CompletionKind.ObjectPropertyDeclaration;
            isNewIdentifierLocation = true;

            return globalsSearch.Success;
        }

        // Aggregates relevant symbols for completion in object literals and object binding patterns.
        // Relevant symbols are stored in the captured 'symbols' variable.
        globalsSearch tryGetObjectLikeCompletionSymbols()
        {
            if (contextToken != null && contextToken.Kind == Kind.DotDotDotToken)
            {
                return globalsSearch.Continue;
            }
            var objectLikeContainer = tryGetObjectLikeCompletionContainer(contextToken, position, file);
            if (objectLikeContainer == null)
            {
                return globalsSearch.Continue;
            }

            // We're looking up possible property names from contextual/inferred/declared type.
            completionKind = CompletionKind.ObjectPropertyDeclaration;

            Symbol[] typeMembers = null;
            Node[] existingMembers = null;

            if (objectLikeContainer.Kind == Kind.ObjectLiteralExpression)
            {
                var instantiatedType = tryGetObjectLiteralContextualType(objectLikeContainer, typeChecker);

                // Check completions for Object property value shorthand
                if (instantiatedType == null)
                {
                    if ((objectLikeContainer.Flags & NodeFlags.InWithStatement) != 0)
                    {
                        return globalsSearch.Fail;
                    }
                    return globalsSearch.Continue;
                }
                var completionsType = typeChecker.GetContextualType(objectLikeContainer, ContextFlags.IgnoreNodeInferences);
                var t = completionsType ?? instantiatedType;
                var stringIndexType = typeChecker.GetStringIndexType(t);
                var numberIndexType = typeChecker.GetNumberIndexType(t);
                isNewIdentifierLocation = stringIndexType != null || numberIndexType != null;
                typeMembers = getPropertiesForObjectExpression(instantiatedType, completionsType, objectLikeContainer, typeChecker);
                existingMembers = objectLikeContainer.Properties();

                if (typeMembers is null or { Length: 0 })
                {
                    // Edge case: If NumberIndexType exists
                    if (numberIndexType == null)
                    {
                        return globalsSearch.Continue;
                    }
                }
            }
            else
            {
                if (objectLikeContainer.Kind != Kind.ObjectBindingPattern)
                {
                    throw new InvalidOperationException("Expected 'objectLikeContainer' to be an object binding pattern.");
                }
                // We are *only* completing on properties from the type being destructured.
                isNewIdentifierLocation = false;
                var rootDeclaration = GetRootDeclaration(objectLikeContainer.Parent);
                if (!IsVariableLike(rootDeclaration))
                {
                    throw new InvalidOperationException("Root declaration is not variable-like.");
                }

                // We don't want to complete using the type acquired by the shape
                // of the binding pattern; we are only interested in types acquired
                // through type declaration or inference.
                // Also proceed if rootDeclaration is a parameter and if its containing function expression/arrow function is contextually typed -
                // type of parameter will flow in from the contextual type of the function.
                bool canGetType = HasInitializer(rootDeclaration) ||
                    GetTypeAnnotationNode(rootDeclaration) != null ||
                    rootDeclaration.Parent.Parent.Kind == Kind.ForOfStatement;
                if (!canGetType && rootDeclaration.Kind == Kind.Parameter)
                {
                    if (IsExpression(rootDeclaration.Parent))
                    {
                        canGetType = typeChecker.GetContextualType(rootDeclaration.Parent, ContextFlags.None) != null;
                    }
                    else if (rootDeclaration.Parent.Kind is Kind.MethodDeclaration or Kind.SetAccessor)
                    {
                        canGetType = IsExpression(rootDeclaration.Parent.Parent) &&
                            typeChecker.GetContextualType(rootDeclaration.Parent.Parent, ContextFlags.None) != null;
                    }
                }
                if (canGetType)
                {
                    var typeForObject = typeChecker.GetTypeAtLocation(objectLikeContainer);
                    if (typeForObject == null)
                    {
                        return globalsSearch.Fail;
                    }
                    typeMembers = CoreUtil.Filter(
                        typeChecker.GetPropertiesOfType(typeForObject),
                        (typeChecker, objectLikeContainer, typeForObject),
                        static (s, propertySymbol) => s.typeChecker.IsPropertyAccessible(
                            s.objectLikeContainer,
                            false /*isSuper*/,
                            false /*isWrite*/,
                            s.typeForObject,
                            propertySymbol));
                    existingMembers = objectLikeContainer.Elements();
                }
            }

            if (typeMembers is { Length: > 0 })
            {
                // Add filtered items to the completion list.
                var (filteredMembers, spreadMemberNames) = filterObjectMembersList(
                    typeMembers,
                    CoreUtil.CheckEachDefined(existingMembers ?? [], "object like properties or elements should all be defined"),
                    file,
                    position,
                    typeChecker);
                symbols.AddRange(filteredMembers);

                bool objectLiteralMethodSnippets = objectLikeContainer.Kind == Kind.ObjectLiteralExpression &&
                    preferences.CompletionPreferences.IncludeCompletionsWithObjectLiteralMethodSnippets.IsTrue();

                // Set sort texts.
                foreach (var member in filteredMembers)
                {
                    var symbolId = GetSymbolId(member);
                    if (spreadMemberNames != null && spreadMemberNames.Contains(member.Name()))
                    {
                        symbolToSortTextMap[symbolId] = SortText.MemberDeclaredBySpreadAssignment;
                    }
                    if ((member.Flags() & SymbolFlags.Optional) != 0)
                    {
                        symbolToSortTextMap.TryAdd(symbolId, SortText.OptionalMember);
                    }
                    if (objectLiteralMethodSnippets)
                    {
                        var (displayName, _) = getCompletionEntryDisplayNameForSymbol(file, preferences, member, null /*origin*/, CompletionKind.ObjectPropertyDeclaration, false /*isJsxIdentifierExpected*/);
                        if (displayName != "")
                        {
                            string originalSortText = symbolToSortTextMap.GetValueOrDefault(symbolId, SortText.LocationPriority);
                            symbolToSortTextMap[symbolId] = ObjectLiteralPropertySortText(originalSortText, displayName);
                        }
                    }
                }

                if (objectLiteralMethodSnippets)
                {
                    foreach (var (symbol, origin) in collectObjectLiteralMethodSymbols(ctx, typeChecker, filteredMembers, objectLikeContainer, file))
                    {
                        symbolToOriginInfoMap[symbols.Count] = origin;
                        symbols.Add(symbol);
                    }
                }
            }

            return globalsSearch.Success;
        }

        bool shouldOfferImportCompletions()
        {
            if (file.FileName().IsDynamic())
            {
                return false;
            }
            // If already typing an import statement, provide completions for it.
            if (importStatementCompletion != null)
            {
                return true;
            }
            // If not already a module, must have modules enabled.
            if (preferences.CompletionPreferences.IncludeCompletionsForModuleExports.IsFalse())
            {
                return false;
            }
            // Always using ES modules in 6.0+
            return true;
        }

        // Mutates `symbols`, `symbolToOriginInfoMap`, and `symbolToSortTextMap`
        Exception collectAutoImports()
        {
            // `completionItem/resolve` for auto-import completions should be resolved via the completion item data,
            // so we don't need to collect auto-import entries again.
            if (forItemResolve)
            {
                return null;
            }
            if (!shouldOfferImportCompletions())
            {
                return null;
            }

            // import { type | -> token text should be blank
            string lowerCaseTokenText = "";
            var (usagePosition, fidelity) = createLspPosition(position, file);
            if (!fidelity.IsExact())
            {
                return null;
            }
            if (previousToken != null && IsIdentifier(previousToken))
            {
                (usagePosition, fidelity) = createLspPosition(ScannerUtil.GetTokenPosOfNode(previousToken, file, false /*includeJSDoc*/), file);
                if (!fidelity.IsExact())
                {
                    return null;
                }
                if (!(previousToken == contextToken && importStatementCompletion != null))
                {
                    lowerCaseTokenText = StringUtil.GoToLower(previousToken.Text());
                }
            }

            var (view, err) = getPreparedAutoImportView(file, typeChecker);
            if (err != null)
            {
                return err;
            }
            if (view == null)
            {
                return null;
            }

            autoImports = view.GetCompletions(lowerCaseTokenText, usagePosition, isRightOfOpenTag, isTypeOnlyLocation);
            return null;
        }

        globalsSearch tryGetImportCompletionSymbols()
        {
            if (importStatementCompletion == null)
            {
                return globalsSearch.Continue;
            }
            isNewIdentifierLocation = true;
            searchError = collectAutoImports();
            return searchError != null ? globalsSearch.Fail : globalsSearch.Success;
        }

        // Aggregates relevant symbols for completion in import clauses and export clauses
        // whose declarations have a module specifier; for instance, symbols will be aggregated for
        //
        //      import { | } from "moduleName";
        //      export { a as foo, | } from "moduleName";
        //
        // but not for
        //
        //      export { | };
        //
        // Relevant symbols are stored in the captured 'symbols' variable.
        globalsSearch tryGetImportOrExportClauseCompletionSymbols()
        {
            if (contextToken == null)
            {
                return globalsSearch.Continue;
            }

            // `import { |` or `import { a as 0, | }` or `import { type | }`
            Node namedImportsOrExports = null;
            if (contextToken.Kind is Kind.OpenBraceToken or Kind.CommaToken)
            {
                namedImportsOrExports = isNamedImportsOrExports(contextToken.Parent) ? contextToken.Parent : null;
            }
            else if (isTypeKeywordTokenOrIdentifier(contextToken))
            {
                namedImportsOrExports = isNamedImportsOrExports(contextToken.Parent.Parent) ? contextToken.Parent.Parent : null;
            }

            if (namedImportsOrExports == null)
            {
                return globalsSearch.Continue;
            }

            // We can at least offer `type` at `import { |`
            if (!isTypeKeywordTokenOrIdentifier(contextToken))
            {
                keywordFilters = KeywordCompletionFilters.TypeKeyword;
            }

            // try to show exported member for imported/re-exported module
            var moduleSpecifier = (namedImportsOrExports.Kind == Kind.NamedImports
                ? namedImportsOrExports.Parent.Parent
                : namedImportsOrExports.Parent).ModuleSpecifier();
            if (moduleSpecifier == null)
            {
                isNewIdentifierLocation = true;
                if (namedImportsOrExports.Kind == Kind.NamedImports)
                {
                    return globalsSearch.Fail;
                }
                return globalsSearch.Continue;
            }

            var moduleSpecifierSymbol = typeChecker.GetSymbolAtLocation(moduleSpecifier);
            if (moduleSpecifierSymbol == null)
            {
                isNewIdentifierLocation = true;
                return globalsSearch.Fail;
            }

            completionKind = CompletionKind.MemberLike;
            isNewIdentifierLocation = false;
            var exports = typeChecker.GetExportsAndPropertiesOfModule(moduleSpecifierSymbol) ?? [];

            HashSet<string> existing = [];
            foreach (var element in namedImportsOrExports.Elements() ?? [])
            {
                if (isCurrentlyEditingNode(element, file, position))
                {
                    continue;
                }
                existing.Add(element.PropertyNameOrName().Text());
            }
            bool anyUnique = false;
            foreach (var symbol in exports)
            {
                string name = SymbolName(symbol);
                if (name != InternalSymbolNameDefault && !existing.Contains(name))
                {
                    symbols.Add(symbol);
                    anyUnique = true;
                }
            }
            if (!anyUnique)
            {
                // If there's nothing else to import, don't offer `type` either.
                keywordFilters = KeywordCompletionFilters.None;
            }
            return globalsSearch.Success;
        }

        // import { x } from "foo" with { | }
        globalsSearch tryGetImportAttributesCompletionSymbols()
        {
            if (contextToken == null)
            {
                return globalsSearch.Continue;
            }

            var importAttributes = contextToken.Kind switch
            {
                Kind.OpenBraceToken or Kind.CommaToken => contextToken.Parent,
                Kind.ColonToken => contextToken.Parent.Parent,
                _ => null,
            };
            if (importAttributes == null || !IsImportAttributes(importAttributes))
            {
                return globalsSearch.Continue;
            }

            HashSet<string> existing = [];
            foreach (var element in importAttributes.AsImportAttributes().Attributes?.Nodes ?? [])
            {
                existing.Add(element.Name().Text());
            }
            foreach (var symbol in typeChecker.GetApparentProperties(typeChecker.GetTypeAtLocation(importAttributes)) ?? [])
            {
                if (!existing.Contains(SymbolName(symbol)))
                {
                    symbols.Add(symbol);
                }
            }
            return globalsSearch.Success;
        }

        // Adds local declarations for completions in named exports:
        //   export { | };
        // Does not check for the absence of a module specifier (`export {} from "./other"`)
        // because `tryGetImportOrExportClauseCompletionSymbols` runs first and handles that,
        // preventing this function from running.
        globalsSearch tryGetLocalNamedExportCompletionSymbols()
        {
            if (contextToken == null)
            {
                return globalsSearch.Continue;
            }
            Node namedExports = null;
            if (contextToken.Kind is Kind.OpenBraceToken or Kind.CommaToken)
            {
                namedExports = IsNamedExports(contextToken.Parent) ? contextToken.Parent : null;
            }

            if (namedExports == null)
            {
                return globalsSearch.Continue;
            }

            var localsContainer = FindAncestor(namedExports, static node => IsSourceFile(node) || IsModuleDeclaration(node));
            completionKind = CompletionKind.None;
            isNewIdentifierLocation = false;
            var localExports = localsContainer.Symbol()?.Exports();
            foreach (var (name, symbol) in localsContainer.Locals().All())
            {
                symbols.Add(symbol);
                if (localExports.Find(name) >= 0)
                {
                    symbolToSortTextMap[GetSymbolId(symbol)] = SortText.OptionalMember;
                }
            }

            return globalsSearch.Success;
        }

        globalsSearch tryGetConstructorCompletion()
        {
            if (tryGetConstructorLikeCompletionContainer(contextToken) == null)
            {
                return globalsSearch.Continue;
            }

            // no members, only keywords
            completionKind = CompletionKind.None;
            // Declaring new property/method/accessor
            isNewIdentifierLocation = true;
            // Has keywords for constructor parameter
            keywordFilters = KeywordCompletionFilters.ConstructorParameterKeywords;
            return globalsSearch.Success;
        }

        // Aggregates relevant symbols for completion in class declaration
        // Relevant symbols are stored in the captured 'symbols' variable.
        globalsSearch tryGetClassLikeCompletionSymbols()
        {
            var decl = tryGetObjectTypeDeclarationCompletionContainer(file, contextToken, location, position);
            if (decl == null)
            {
                return globalsSearch.Continue;
            }

            // We're looking up possible property names from parent type.
            completionKind = CompletionKind.MemberLike;
            // Declaring new property/method/accessor
            isNewIdentifierLocation = true;
            if (contextToken.Kind == Kind.AsteriskToken)
            {
                keywordFilters = KeywordCompletionFilters.None;
            }
            else if (IsClassLike(decl))
            {
                keywordFilters = KeywordCompletionFilters.ClassElementKeywords;
            }
            else
            {
                keywordFilters = KeywordCompletionFilters.InterfaceElementKeywords;
            }

            // If you're in an interface you don't want to repeat things from super-interface. So just stop here.
            if (!IsClassLike(decl))
            {
                return globalsSearch.Success;
            }

            var classElement = contextToken.Kind == Kind.SemicolonToken ? contextToken.Parent.Parent : contextToken.Parent;
            var classElementModifierFlags = ModifierFlags.None;
            if (IsClassElement(classElement))
            {
                classElementModifierFlags = classElement.ModifierFlags();
            }
            // If this is context token is not something we are editing now, consider if this would lead to be modifier.
            if (contextToken.Kind == Kind.Identifier && !isCurrentlyEditingNode(contextToken, file, position))
            {
                switch (contextToken.Text())
                {
                    case "private":
                        classElementModifierFlags |= ModifierFlags.Private;
                        break;
                    case "static":
                        classElementModifierFlags |= ModifierFlags.Static;
                        break;
                    case "override":
                        classElementModifierFlags |= ModifierFlags.Override;
                        break;
                }
            }
            if (IsClassStaticBlockDeclaration(classElement))
            {
                classElementModifierFlags |= ModifierFlags.Static;
            }

            // No member list for private methods
            if ((classElementModifierFlags & ModifierFlags.Private) == 0)
            {
                // List of property symbols of base type that are not private and already implemented
                Node[] baseTypeNodes;
                if ((classElementModifierFlags & ModifierFlags.Override) != 0)
                {
                    baseTypeNodes = CoreUtil.SingleElementSlice(GetClassExtendsHeritageElement(decl));
                }
                else
                {
                    baseTypeNodes = getAllSuperTypeNodes(decl);
                }
                List<Symbol> baseSymbols = [];
                foreach (var baseTypeNode in baseTypeNodes ?? [])
                {
                    var t = typeChecker.GetTypeAtLocation(baseTypeNode);
                    if ((classElementModifierFlags & ModifierFlags.Static) != 0)
                    {
                        if (t.Symbol() != null)
                        {
                            baseSymbols.AddRange(typeChecker.GetPropertiesOfType(typeChecker.GetTypeOfSymbolAtLocation(t.Symbol(), decl)) ?? []);
                        }
                    }
                    else if (t != null)
                    {
                        baseSymbols.AddRange(typeChecker.GetPropertiesOfType(t) ?? []);
                    }
                }

                filterClassMembersList(baseSymbols, decl.Members(), classElementModifierFlags, file, position, symbols);
                for (int index = 0; index < symbols.Count; index++)
                {
                    var symbol = symbols[index];
                    var declaration = symbol.ValueDeclaration();
                    if (declaration != null && IsClassElement(declaration) &&
                        declaration.Name() != null &&
                        IsComputedPropertyName(declaration.Name()))
                    {
                        symbolToOriginInfoMap[index] = new symbolOriginInfo(
                            symbolOriginInfoKind.ComputedPropertyName,
                            new symbolOriginInfoComputedPropertyName(typeChecker.SymbolToString(symbol)));
                    }
                }
            }

            return globalsSearch.Success;
        }

        globalsSearch tryGetJsxCompletionSymbols()
        {
            var jsxContainer = tryGetContainingJsxElement(contextToken, file);
            if (jsxContainer == null)
            {
                return globalsSearch.Continue;
            }
            // Cursor is inside a JSX self-closing element or opening element.
            var attrsType = typeChecker.GetContextualType(jsxContainer.Attributes(), ContextFlags.None);
            if (attrsType == null)
            {
                return globalsSearch.Continue;
            }
            var completionsType = typeChecker.GetContextualType(jsxContainer.Attributes(), ContextFlags.IgnoreNodeInferences);
            var (filteredSymbols, spreadMemberNames) = filterJsxAttributes(
                getPropertiesForObjectExpression(attrsType, completionsType, jsxContainer.Attributes(), typeChecker),
                jsxContainer.Attributes().Properties(),
                file,
                position,
                typeChecker);

            symbols.AddRange(filteredSymbols);
            // Set sort texts.
            foreach (var symbol in filteredSymbols)
            {
                var symbolId = GetSymbolId(symbol);
                if (spreadMemberNames != null && spreadMemberNames.Contains(SymbolName(symbol)))
                {
                    symbolToSortTextMap[symbolId] = SortText.MemberDeclaredBySpreadAssignment;
                }
                if ((symbol.Flags() & SymbolFlags.Optional) != 0)
                {
                    symbolToSortTextMap.TryAdd(symbolId, SortText.OptionalMember);
                }
            }

            completionKind = CompletionKind.MemberLike;
            isNewIdentifierLocation = false;
            return globalsSearch.Success;
        }

        globalsSearch getGlobalCompletions()
        {
            keywordFilters = tryGetFunctionLikeBodyCompletionContainer(contextToken) != null
                ? KeywordCompletionFilters.FunctionLikeBodyKeywords
                : KeywordCompletionFilters.All;
            // Get all entities in the current scope.
            completionKind = CompletionKind.Global;
            (isNewIdentifierLocation, defaultCommitCharacters) = computeCommitCharactersAndIsNewIdentifier(contextToken, file, position);

            if (previousToken != contextToken)
            {
                if (previousToken == null)
                {
                    throw new InvalidOperationException("Expected 'contextToken' to be defined when different from 'previousToken'.");
                }
            }

            // We need to find the node that will give us an appropriate scope to begin
            // aggregating completion candidates. This is achieved in 'getScopeNode'
            // by finding the first node that encompasses a position, accounting for whether a node
            // is "complete" to decide whether a position belongs to the node.
            //
            // However, at the end of an identifier, we are interested in the scope of the identifier
            // itself, but fall outside of the identifier. For instance:
            //
            //      xyz => x$
            //
            // the cursor is outside of both the 'x' and the arrow function 'xyz => x',
            // so 'xyz' is not returned in our results.
            //
            // We define 'adjustedPosition' so that we may appropriately account for
            // being at the end of an identifier. The intention is that if requesting completion
            // at the end of an identifier, it should be effectively equivalent to requesting completion
            // anywhere inside/at the beginning of the identifier. So in the previous case, the
            // 'adjustedPosition' will work as if requesting completion in the following:
            //
            //      xyz => $x
            //
            // If previousToken !== contextToken, then
            //   - 'contextToken' was adjusted to the token prior to 'previousToken'
            //      because we were at the end of an identifier.
            //   - 'previousToken' is defined.
            int adjustedPosition = previousToken != contextToken
                ? AstNavUtil.GetStartOfNode(previousToken, file, false /*includeJSDoc*/)
                : position;

            var scopeNode = getScopeNode(contextToken, adjustedPosition, file) ?? file;
            isInSnippetScope = isSnippetScope(scopeNode);

            var symbolMeanings = (isTypeOnlyLocation ? SymbolFlags.None : SymbolFlags.Value) |
                SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias;
            bool typeOnlyAliasNeedsPromotion = previousToken != null && !IsValidTypeOnlyAliasUseSite(previousToken);

            symbols.AddRange(typeChecker.GetSymbolsInScope(scopeNode, symbolMeanings) ?? []);
            for (int index = 0; index < symbols.Count; index++)
            {
                var symbol = symbols[index];
                Debug.Assert(symbol != null, "getSymbolsInScope() should all be defined");
                var symbolId = GetSymbolId(symbol);
                if (!typeChecker.IsArgumentsSymbol(symbol) && !isDeclaredInFile(symbol, file))
                {
                    symbolToSortTextMap[symbolId] = SortText.GlobalsOrKeywords;
                }
                if (typeOnlyAliasNeedsPromotion && (symbol.Flags() & SymbolFlags.Value) == 0)
                {
                    var typeOnlyAliasDeclaration = CoreUtil.Find<Node>(symbol.Declarations(), IsTypeOnlyImportDeclaration);
                    if (typeOnlyAliasDeclaration != null)
                    {
                        symbolToOriginInfoMap[index] = new symbolOriginInfo(
                            symbolOriginInfoKind.TypeOnlyAlias,
                            new symbolOriginInfoTypeOnlyAlias(typeOnlyAliasDeclaration));
                    }
                }
            }

            // Need to insert 'this.' before properties of `this` type.
            if (scopeNode.Kind != Kind.SourceFile)
            {
                var thisType = typeChecker.TryGetThisTypeAtEx(
                    scopeNode,
                    false /*includeGlobalThis*/,
                    IsClassLike(scopeNode.Parent) ? scopeNode : null);
                if (thisType != null && !isProbablyGlobalType(thisType, file, typeChecker))
                {
                    foreach (var symbol in getPropertiesForCompletion(thisType, typeChecker) ?? [])
                    {
                        symbols.Add(symbol);
                        symbolToOriginInfoMap[symbols.Count - 1] = symbolOriginInfo.thisType;
                        symbolToSortTextMap[GetSymbolId(symbol)] = SortText.SuggestedClassMembers;
                    }
                }
            }

            searchError = collectAutoImports();
            if (searchError != null)
            {
                return globalsSearch.Fail;
            }
            if (isTypeOnlyLocation)
            {
                keywordFilters = contextToken != null && IsAssertionExpression(contextToken.Parent)
                    ? KeywordCompletionFilters.TypeAssertionKeywords
                    : KeywordCompletionFilters.TypeKeywords;
            }

            return globalsSearch.Success;
        }

        // Go also returns the error, which is in searchError here.
        bool tryGetGlobalSymbols()
        {
            // PERF: Go loops over a slice of these functions.
            var result = tryGetObjectTypeLiteralInTypeArgumentCompletionSymbols();
            result = result != globalsSearch.Continue ? result : tryGetObjectLikeCompletionSymbols();
            result = result != globalsSearch.Continue ? result : tryGetImportCompletionSymbols();
            result = result != globalsSearch.Continue ? result : tryGetImportOrExportClauseCompletionSymbols();
            result = result != globalsSearch.Continue ? result : tryGetImportAttributesCompletionSymbols();
            result = result != globalsSearch.Continue ? result : tryGetLocalNamedExportCompletionSymbols();
            result = result != globalsSearch.Continue ? result : tryGetConstructorCompletion();
            result = result != globalsSearch.Continue ? result : tryGetClassLikeCompletionSymbols();
            result = result != globalsSearch.Continue ? result : tryGetJsxCompletionSymbols();
            result = result != globalsSearch.Continue ? result : getGlobalCompletions();
            return result == globalsSearch.Success;
        }

        if (isRightOfDot || isRightOfQuestionDot)
        {
            getTypeScriptMemberSymbols();
        }
        else if (isRightOfOpenTag)
        {
            symbols.AddRange(typeChecker.GetJsxIntrinsicTagNamesAt(location) ?? []);
            tryGetGlobalSymbols();
            if (searchError != null)
            {
                return (null, searchError);
            }
            completionKind = CompletionKind.Global;
            keywordFilters = KeywordCompletionFilters.None;
        }
        else if (isStartingCloseTag)
        {
            var tagName = contextToken.Parent.Parent.AsJsxElement().OpeningElement.TagName();
            var tagSymbol = typeChecker.GetSymbolAtLocation(tagName);
            if (tagSymbol != null)
            {
                symbols.Add(tagSymbol);
            }
            completionKind = CompletionKind.Global;
            keywordFilters = KeywordCompletionFilters.None;
        }
        else
        {
            // For JavaScript or TypeScript, if we're not after a dot, then just try to get the
            // global symbols in scope.  These results should be valid for either language as
            // the set of symbols that can be referenced from this location.
            if (!tryGetGlobalSymbols())
            {
                if (searchError != null)
                {
                    return (null, searchError);
                }
                if (keywordFilters != KeywordCompletionFilters.None)
                {
                    return (keywordCompletionData(keywordFilters, isJSOnlyLocation, isNewIdentifierLocation), null);
                }
                return (null, null);
            }
        }

        Type contextualTypeOrConstraint = null;
        if (previousToken != null)
        {
            contextualTypeOrConstraint = getContextualType(previousToken, position, file, typeChecker) ??
                getConstraintOfTypeArgumentProperty(previousToken, typeChecker);
        }

        // exclude literal suggestions after <input type="text" [||] /> microsoft/TypeScript#51667) and after closing quote (microsoft/TypeScript#52675)
        // for strings getStringLiteralCompletions handles completions
        bool isLiteralExpected = !(previousToken != null && IsStringLiteralLike(previousToken)) && !isJsxIdentifierExpected;
        List<object> literals = null;
        if (isLiteralExpected && contextualTypeOrConstraint != null)
        {
            ReadOnlySpan<Type> types = contextualTypeOrConstraint.IsUnion()
                ? contextualTypeOrConstraint.Types()
                : new ReadOnlySpan<Type>(in contextualTypeOrConstraint);
            foreach (var t in types)
            {
                if (isLiteral(t) && !t.IsEnumLiteral() && t.AsLiteralType().Value() is { } value)
                {
                    (literals ??= []).Add(value);
                }
            }
        }

        Symbol recommendedCompletion = null;
        if (previousToken != null && contextualTypeOrConstraint != null)
        {
            recommendedCompletion = getRecommendedCompletion(previousToken, contextualTypeOrConstraint, typeChecker);
        }

        defaultCommitCharacters ??= getDefaultCommitCharacters(isNewIdentifierLocation);

        return (new completionDataData
        {
            symbols = symbols,
            autoImports = autoImports,
            completionKind = completionKind,
            isInSnippetScope = isInSnippetScope,
            propertyAccessToConvert = propertyAccessToConvert,
            isNewIdentifierLocation = isNewIdentifierLocation,
            location = location,
            keywordFilters = keywordFilters,
            literals = literals,
            symbolToOriginInfoMap = symbolToOriginInfoMap,
            symbolToSortTextMap = symbolToSortTextMap,
            recommendedCompletion = recommendedCompletion,
            previousToken = previousToken,
            contextToken = contextToken,
            jsxInitializer = jsxInitializer,
            insideJSDocTagTypeExpression = insideJSDocTagTypeExpression,
            isTypeOnlyLocation = isTypeOnlyLocation,
            isJsxIdentifierExpected = isJsxIdentifierExpected,
            isRightOfOpenTag = isRightOfOpenTag,
            isRightOfDotOrQuestionDot = isRightOfDot || isRightOfQuestionDot,
            importStatementCompletion = importStatementCompletion,
            hasUnresolvedAutoImports = hasUnresolvedAutoImports,
            defaultCommitCharacters = defaultCommitCharacters,
        }, null);
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isDeclaredInFile(Symbol symbol, SourceFile file)
    {
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            if (GetSourceFileOfNode(declaration) == file)
            {
                return true;
            }
        }
        return false;
    }
}

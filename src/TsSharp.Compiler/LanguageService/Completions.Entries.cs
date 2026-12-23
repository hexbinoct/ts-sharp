// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go (from symbols to entries, snippets of members)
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
    internal static completionDataKeyword keywordCompletionData(KeywordCompletionFilters keywordFilters, bool filterOutTSOnlyKeywords, bool isNewIdentifierLocation) =>
        new(new List<CompletionItem>(getKeywordCompletions(keywordFilters, filterOutTSOnlyKeywords)), isNewIdentifierLocation);

    internal static string[] getDefaultCommitCharacters(bool isNewIdentifierLocation) =>
        isNewIdentifierLocation ? emptyCommitCharacters : allCommitCharacters;
}

public sealed partial class LanguageService
{
    private (CompletionList, Exception) completionInfoFromData(
        Context ctx,
        Checker typeChecker,
        SourceFile file,
        CompilerOptions compilerOptions,
        completionDataData data,
        int position,
        Range? optionalReplacementSpan,
        bool includeSymbols)
    {
        var keywordFilters = data.keywordFilters;
        bool isNewIdentifierLocation = data.isNewIdentifierLocation;
        var contextToken = data.contextToken;
        var literals = data.literals;
        var preferences = UserPreferences();

        // Verify if the file is JSX language variant
        if (file.LanguageVariant == LanguageVariant.JSX)
        {
            var list = getJsxClosingTagCompletion(ctx, data.location, file, position);
            if (list != null)
            {
                return (list, null);
            }
        }

        // When the completion is for the expression of a case clause (e.g. `case |`),
        // filter literals & enum symbols whose values are already present in existing case clauses.
        var caseClause = FindAncestor(contextToken, IsCaseClause);
        if (caseClause != null &&
            (contextToken.Kind == Kind.CaseKeyword ||
                IsNodeDescendantOf(contextToken, caseClause.Expression())))
        {
            var tracker = new caseClauseTracker(typeChecker, caseClause.Parent.AsCaseBlock().Clauses.Nodes);
            literals?.RemoveAll(tracker.hasValue);
            // DIVERGENCE: as in Go, the keys of symbolToOriginInfoMap stay what they were before.
            data.symbols.RemoveAll(symbol =>
                symbol.ValueDeclaration() is { } valueDeclaration && IsEnumMember(valueDeclaration) &&
                typeChecker.GetConstantValue(valueDeclaration) is { } value && tracker.hasValue(value));
        }

        bool isChecked = isCheckedFile(file, compilerOptions);
        if (isChecked && !isNewIdentifierLocation && data.symbols.Count == 0 && keywordFilters == KeywordCompletionFilters.None)
        {
            return (null, null);
        }

        var (uniqueNames, sortedEntries, err) = getCompletionEntriesFromSymbols(
            ctx,
            typeChecker,
            data,
            null /*replacementToken*/,
            position,
            file,
            compilerOptions,
            includeSymbols);
        if (err != null)
        {
            return (null, err);
        }

        if (data.keywordFilters != KeywordCompletionFilters.None)
        {
            var keywordCompletions = getKeywordCompletions(data.keywordFilters, !data.insideJSDocTagTypeExpression && IsSourceFileJS(file));
            foreach (var keywordEntry in keywordCompletions)
            {
                string label = keywordEntry.Item.Label;
                if (data.isTypeOnlyLocation && isTypeKeyword(ScannerUtil.StringToToken(label)) ||
                    !data.isTypeOnlyLocation && isContextualKeywordInAutoImportableExpressionSpace(label) ||
                    !uniqueNames.ContainsKey(label))
                {
                    uniqueNames.TryAdd(label, true);
                    sortedEntries.Add(keywordEntry);
                }
            }
        }

        foreach (var keywordEntry in getContextualKeywords(file, contextToken, position))
        {
            if (uniqueNames.TryAdd(keywordEntry.Label, true))
            {
                sortedEntries.Add(new CompletionItem(keywordEntry));
            }
        }

        foreach (object literal in literals ?? [])
        {
            var literalEntry = createCompletionItemForLiteral(file, preferences, literal, data.jsxInitializer.isInitializer);
            uniqueNames.TryAdd(literalEntry.Label, true);
            sortedEntries.Add(new CompletionItem(literalEntry));
        }

        if (!isChecked)
        {
            getJSCompletionEntries(ctx, file, position, uniqueNames, sortedEntries);
        }

        if (contextToken != null && !data.isRightOfOpenTag && !data.isRightOfDotOrQuestionDot)
        {
            if (FindAncestorKind(contextToken, Kind.CaseBlock) is { } caseBlock)
            {
                (var casesItem, err) = getExhaustiveCaseSnippets(ctx, caseBlock.AsCaseBlock(), file, position, program, typeChecker);
                if (err != null)
                {
                    return (null, err);
                }
                if (casesItem != null)
                {
                    sortedEntries.Add(new CompletionItem(casesItem));
                }
            }
        }

        var itemDefaults = setItemDefaults(ctx, position, file, sortedEntries, data.defaultCommitCharacters, optionalReplacementSpan);

        return (new CompletionList
        {
            IsIncomplete = data.hasUnresolvedAutoImports,
            ItemDefaults = itemDefaults,
            Items = sortedEntries,
        }, null);
    }

    /// <summary>
    /// PERF: Go copies the names to a set at the end; the keys of uniqueNames are that set. The values mean nothing to
    /// the caller.
    /// </summary>
    private (Dictionary<string, bool> uniqueNames, List<CompletionItem> sortedEntries, Exception err) getCompletionEntriesFromSymbols(
        Context ctx,
        Checker typeChecker,
        completionDataData data,
        Node replacementToken,
        int position,
        SourceFile file,
        CompilerOptions compilerOptions,
        bool includeSymbols)
    {
        var closestSymbolDeclaration = getClosestSymbolDeclaration(data.contextToken, data.location);
        bool useSemicolons = LsUtilities.ProbablyUsesSemicolons(file);
        var preferences = UserPreferences();
        bool isMemberCompletion = isMemberCompletionKind(data.completionKind);
        bool isJSFile = IsSourceFileJS(file);
        var sortedEntries = new List<CompletionItem>(data.symbols.Count + (data.autoImports?.Count ?? 0));
        // Tracks unique names.
        // Value is set to false for global variables or completions from external module exports, because we can have multiple of those;
        // true otherwise. Based on the order we add things we will always see locals first, then globals, then module exports.
        // So adding a completion for a local will prevent us from adding completions for external module exports sharing the same name.
        var uniques = new Dictionary<string, bool>(data.symbols.Count);
        for (int index = 0; index < data.symbols.Count; index++)
        {
            var symbol = data.symbols[index];
            var origin = data.symbolToOriginInfoMap?.GetValueOrDefault(index);
            var (name, needsConvertPropertyAccess) = getCompletionEntryDisplayNameForSymbol(
                file,
                preferences,
                symbol,
                origin,
                data.completionKind,
                data.isJsxIdentifierExpected);
            if (name == "" ||
                uniques.GetValueOrDefault(name) && (origin == null || !originIsObjectLiteralMethod(origin)) ||
                data.completionKind == CompletionKind.Global &&
                    !shouldIncludeSymbol(symbol, data, closestSymbolDeclaration, file, typeChecker, compilerOptions))
            {
                continue;
            }

            // When in a value location in a JS file, ignore symbols that definitely seem to be type-only.
            if (!data.isTypeOnlyLocation && isJSFile && symbolAppearsToBeTypeOnly(symbol, typeChecker))
            {
                continue;
            }

            string originalSortText = data.symbolToSortTextMap?.GetValueOrDefault(GetSymbolId(symbol)) ?? SortText.LocationPriority;

            string sortText = isDeprecated(symbol, typeChecker) ? DeprecateSortText(originalSortText) : originalSortText;
            var (entry, err) = createCompletionItem(
                ctx,
                typeChecker,
                symbol,
                sortText,
                replacementToken,
                data,
                position,
                file,
                name,
                needsConvertPropertyAccess,
                origin,
                useSemicolons,
                compilerOptions,
                isMemberCompletion);
            if (err != null)
            {
                return (uniques, null, err);
            }
            if (entry == null)
            {
                continue;
            }

            // True for locals; false for globals, module exports from other files, `this.` completions.
            bool shouldShadowLaterSymbols = (origin == null || originIsTypeOnlyAlias(origin)) &&
                !(symbol.Parent() == null && !isDeclaredInFile(symbol, file));
            uniques[name] = shouldShadowLaterSymbols;
            sortedEntries.Add(new CompletionItem(entry, includeSymbols ? symbol : null));
        }

        foreach (var autoImport in data.autoImports ?? [])
        {
            // !!! check for type-only in JS
            // !!! deprecation

            Range? replacementSpan = null;
            string insertText = "";
            string filterText = "";
            bool isSnippet = false;
            string sortText = SortText.AutoImportSuggestions;

            if (data.importStatementCompletion != null)
            {
                isSnippet = clientSupportsItemSnippet(ctx);
                var importKind = AutoImportUtil.GetImportKindForImportStatement(file, autoImport.Export, GetProgram());
                (insertText, replacementSpan) = getInsertTextAndReplacementSpanForImportCompletion(
                    autoImport.Fix,
                    importKind,
                    data.importStatementCompletion,
                    useSemicolons,
                    file,
                    preferences,
                    isSnippet);
                // The edit range covers the whole import statement typed so far, and clients match that text against the
                // filter text, so it has to be the statement being inserted (as in Strada) without any snippet syntax.
                filterText = insertText;
                if (isSnippet)
                {
                    (filterText, _) = getInsertTextAndReplacementSpanForImportCompletion(
                        autoImport.Fix,
                        importKind,
                        data.importStatementCompletion,
                        useSemicolons,
                        file,
                        preferences,
                        false /*isSnippet*/);
                }
                sortText = SortText.LocationPriority;
            }

            // Non-contextual keywords (e.g., `function`, `class`, `const`) cannot be used as identifiers,
            // so auto-imports with these names should not shadow keyword completions.
            var token = ScannerUtil.StringToToken(autoImport.Fix.Name);
            if (token != Kind.Unknown && IsNonContextualKeyword(token))
            {
                continue;
            }

            if (!autoImport.Export.IsUnresolvedAlias())
            {
                if (data.isTypeOnlyLocation)
                {
                    if ((autoImport.Export.Flags & SymbolFlags.Type) == 0 && (autoImport.Export.Flags & SymbolFlags.Module) == 0)
                    {
                        continue;
                    }
                }
                else if (data.importStatementCompletion == null && (autoImport.Export.Flags & SymbolFlags.Value) == 0)
                {
                    continue;
                }
            }

            // PERF: Go decides this after creating the item.
            if (uniques.GetValueOrDefault(autoImport.Fix.Name))
            {
                continue;
            }

            var entry = createLSPCompletionItem(
                ctx,
                autoImport.Fix.Name,
                insertText,
                filterText,
                sortText,
                autoImport.Export.ScriptElementKind,
                autoImport.Export.ScriptElementKindModifiers,
                replacementSpan,
                null,
                new CompletionItemLabelDetails
                {
                    Description = autoImport.Fix.ModuleSpecifier,
                },
                file,
                position,
                false /*isMemberCompletion*/,
                isSnippet,
                data.importStatementCompletion == null /*hasAction*/,
                false /*preselect*/,
                autoImport.Fix.ModuleSpecifier,
                autoImport.Fix.AutoImportFix,
                null /*additionalTextEdits*/,
                null /*detail*/);

            entry.Data.IsImportStatementCompletion = data.importStatementCompletion != null;

            uniques[autoImport.Fix.Name] = false;
            sortedEntries.Add(new CompletionItem(entry));
        }

        return (uniques, sortedEntries, null);
    }
}

public static partial class LanguageServiceUtil
{
    internal static string completionNameForLiteral(SourceFile file, UserPreferences preferences, object literal) => literal switch
    {
        string s => quote(file, preferences, s),
        // Go gets an error, and so an empty name, for a number that JSON does not have.
        Number n => CoreUtil.StringifyJson((double)n, "" /*prefix*/, "" /*suffix*/).Item1,
        PseudoBigInt b => b.ToString() + "n",
        _ => throw new InvalidOperationException($"Unhandled literal value: {literal}"),
    };

    internal static (string insertText, Range? replacementSpan) getInsertTextAndReplacementSpanForImportCompletion(
        Fix fix, ImportKind importKind, importStatementCompletionInfo importStatementCompletion, bool useSemicolons, SourceFile file, UserPreferences preferences, bool isSnippet)
    {
        string quotedModuleSpecifier = quote(file, preferences, fix.ModuleSpecifier);
        string name = fix.Name;
        if (isSnippet)
        {
            quotedModuleSpecifier = escapeSnippetText(quotedModuleSpecifier);
            name = escapeSnippetText(name);
        }
        string tabStop = isSnippet ? "$1" : "";
        string suffix = useSemicolons ? ";" : "";
        string topLevelTypeOnlyText = importStatementCompletion.isTopLevelTypeOnly ? " type " : " ";
        var replacementSpan = importStatementCompletion.replacementSpan;

        switch (importKind)
        {
            case ImportKind.CommonJS:
                return ($"import{topLevelTypeOnlyText}{name}{tabStop} = require({quotedModuleSpecifier}){suffix}", replacementSpan);
            case ImportKind.Default:
                return ($"import{topLevelTypeOnlyText}{name}{tabStop} from {quotedModuleSpecifier}{suffix}", replacementSpan);
            case ImportKind.Namespace:
                return ($"import{topLevelTypeOnlyText}* as {name} from {quotedModuleSpecifier}{suffix}", replacementSpan);
            case ImportKind.Named:
                string typeOnly = importStatementCompletion.couldBeTypeOnlyImportSpecifier ? "type " : "";
                return ($"import{topLevelTypeOnlyText}{{ {typeOnly}{name}{tabStop} }} from {quotedModuleSpecifier}{suffix}", replacementSpan);
            default:
                throw new InvalidOperationException($"unhandled import kind: {importKind}");
        }
    }

    internal static LspCompletionItem createCompletionItemForLiteral(SourceFile file, UserPreferences preferences, object literal, bool isJsxInitializer)
    {
        var item = new LspCompletionItem
        {
            Label = completionNameForLiteral(file, preferences, literal),
            Kind = CompletionItemKind.Constant,
            SortText = SortText.LocationPriority,
            CommitCharacters = emptyCommitCharacters,
        };
        if (isJsxInitializer)
        {
            string insertText = literal is string value
                ? jsxAttributeInitializerText(file, preferences, value)
                : "{" + item.Label + "}";
            if (insertText != item.Label)
            {
                item.InsertText = insertText;
            }
        }
        return item;
    }
}

public sealed partial class LanguageService
{
    private (LspCompletionItem, Exception) createCompletionItem(
        Context ctx,
        Checker typeChecker,
        Symbol symbol,
        string sortText,
        Node replacementToken,
        completionDataData data,
        int position,
        SourceFile file,
        string name,
        bool needsConvertPropertyAccess,
        symbolOriginInfo origin,
        bool useSemicolons,
        CompilerOptions compilerOptions,
        bool isMemberCompletion)
    {
        var contextToken = data.contextToken;
        string insertText = "";
        string filterText = "";
        var replacementSpan = getReplacementRangeForContextToken(file, replacementToken, position);
        bool isSnippet = false, hasAction = false;
        string source = getSourceFromOrigin(origin);
        CompletionItemLabelDetails labelDetails = null;
        var preferences = UserPreferences();
        if (data.completionKind == CompletionKind.String)
        {
            string escaped = LsUtilities.EscapeString(name, LsUtilities.QuoteCharOfLiteral(contextToken));
            if (escaped != name)
            {
                insertText = escaped;
            }
        }
        bool insertQuestionDot = originIsNullableMember(origin);
        bool useBraces = originIsSymbolMember(origin) || needsConvertPropertyAccess;
        if (originIsThisTypeNode(origin))
        {
            insertText = needsConvertPropertyAccess
                ? $"this{(insertQuestionDot ? "?." : "")}[{quotePropertyName(file, preferences, name)}]"
                : string.Concat("this", insertQuestionDot ? "?." : ".", name);
        }
        else if (data.propertyAccessToConvert != null && (useBraces || insertQuestionDot))
        {
            // We should only have needsConvertPropertyAccess if there's a property access to convert. But see microsoft/TypeScript#21790.
            // Somehow there was a global with a non-identifier name. Hopefully someone will complain about getting a "foo bar" global completion and provide a repro.
            if (useBraces)
            {
                insertText = string.Concat("[", needsConvertPropertyAccess ? quotePropertyName(file, preferences, name) : name, "]");
            }
            else
            {
                insertText = name;
            }

            if (insertQuestionDot || data.propertyAccessToConvert.QuestionDotToken() != null)
            {
                insertText = "?." + insertText;
            }

            var dot = AstNavUtil.FindChildOfKind(data.propertyAccessToConvert, Kind.DotToken, file) ??
                AstNavUtil.FindChildOfKind(data.propertyAccessToConvert, Kind.QuestionDotToken, file);

            if (dot == null)
            {
                return (null, null);
            }

            // If the text after the '.' starts with this name, write over it. Else, add new text.
            int end = name.StartsWith(data.propertyAccessToConvert.Name().Text(), StringComparison.Ordinal)
                ? data.propertyAccessToConvert.End()
                : dot.End();
            var (lspRange, fidelity) = createLspRangeFromBounds(AstNavUtil.GetStartOfNode(dot, file, false /*includeJSDoc*/), end, file);
            if (!fidelity.IsExact())
            {
                return (null, null);
            }
            replacementSpan = lspRange;
        }

        if (data.jsxInitializer.isInitializer)
        {
            if (insertText == "")
            {
                insertText = name;
            }
            insertText = string.Concat("{", insertText, "}");
            if (data.jsxInitializer.initializer != null)
            {
                var (lspRange, fidelity) = createLspRangeFromNode(data.jsxInitializer.initializer, file);
                if (!fidelity.IsExact())
                {
                    return (null, null);
                }
                replacementSpan = lspRange;
            }
        }

        if (originIsPromise(origin) && data.propertyAccessToConvert != null)
        {
            if (insertText == "")
            {
                insertText = name;
            }
            var precedingToken = AstNavUtil.FindPrecedingToken(file, data.propertyAccessToConvert.Pos());
            string awaitText = "";
            if (precedingToken != null && LsUtilities.PositionIsASICandidate(precedingToken.End(), precedingToken.Parent, file))
            {
                awaitText = ";";
            }

            awaitText += "(await " + ScannerUtil.GetTextOfNode(data.propertyAccessToConvert.Expression()) + ")";
            if (needsConvertPropertyAccess)
            {
                insertText = awaitText + insertText;
            }
            else
            {
                insertText = string.Concat(awaitText, insertQuestionDot ? "?." : ".", insertText);
            }
            bool isInAwaitExpression = IsAwaitExpression(data.propertyAccessToConvert.Parent);
            var wrapNode = isInAwaitExpression ? data.propertyAccessToConvert.Parent : data.propertyAccessToConvert.Expression();
            var (lspRange, fidelity) = createLspRangeFromBounds(
                AstNavUtil.GetStartOfNode(wrapNode, file, false /*includeJSDoc*/),
                data.propertyAccessToConvert.End(),
                file);
            if (!fidelity.IsExact())
            {
                return (null, null);
            }
            replacementSpan = lspRange;
        }

        if (originIsTypeOnlyAlias(origin))
        {
            hasAction = true;
        }

        // Provide object member completions when missing commas, and insert missing commas.
        // For example:
        //
        //    interface I {
        //        a: string;
        //        b: number
        //     }
        //
        //     const cc: I = { a: "red" | }
        //
        // Completion should add a comma after "red" and provide completions for b
        if (data.completionKind == CompletionKind.ObjectPropertyDeclaration &&
            contextToken != null &&
            !NodeHasKind(AstNavUtil.FindPrecedingTokenEx(file, contextToken.Pos(), contextToken, false /*excludeJSDoc*/), Kind.CommaToken))
        {
            if (IsMethodDeclaration(contextToken.Parent.Parent) ||
                IsGetAccessorDeclaration(contextToken.Parent.Parent) ||
                IsSetAccessorDeclaration(contextToken.Parent.Parent) ||
                IsSpreadAssignment(contextToken.Parent) ||
                LsUtilities.GetLastToken(FindAncestor(contextToken.Parent, IsPropertyAssignment), file) == contextToken ||
                IsShorthandPropertyAssignment(contextToken.Parent) &&
                    getLineOfPosition(file, contextToken.End()) != getLineOfPosition(file, position))
            {
                source = completionSource.ObjectLiteralMemberWithComma;
                hasAction = true;
            }
        }

        TextEdit[] additionalTextEdits = null;
        if (preferences.CompletionPreferences.IncludeCompletionsWithClassMemberSnippets.IsTrue() && data.completionKind == CompletionKind.MemberLike && isClassLikeMemberCompletion(symbol, data.location, file))
        {
            var (memberCompletionEntry, err) = getEntryForMemberCompletion(ctx, typeChecker, symbol, name, data.location, position, contextToken, file);
            if (err != null)
            {
                return (null, err);
            }
            if (memberCompletionEntry == null)
            {
                return (null, null);
            }
            insertText = memberCompletionEntry.insertText;
            filterText = memberCompletionEntry.filterText;
            isSnippet = memberCompletionEntry.isSnippet;
            if (memberCompletionEntry.additionalTextEdits.Count > 0)
            {
                additionalTextEdits = memberCompletionEntry.additionalTextEdits.ToArray();
                hasAction = true;
                source = completionSource.ClassMemberSnippet;
            }
        }

        if (originIsObjectLiteralMethod(origin))
        {
            var objectLiteralMethod = origin.asObjectLiteralMethod();
            insertText = objectLiteralMethod.insertText;
            isSnippet = objectLiteralMethod.isSnippet;
            labelDetails = objectLiteralMethod.labelDetails;
            if (!clientSupportsItemLabelDetails(ctx))
            {
                name += labelDetails.Detail;
                labelDetails = null;
            }
            source = completionSource.ObjectLiteralMethodSnippet;
            sortText = SortBelow(sortText);
        }

        if (data.isJsxIdentifierExpected &&
            !data.isRightOfOpenTag &&
            clientSupportsItemSnippet(ctx) &&
            preferences.CompletionPreferences.JsxAttributeCompletionStyle != JsxAttributeCompletionStyle.None &&
            !(data.location.Parent != null && IsJsxAttribute(data.location.Parent) && data.location.Parent.Initializer() != null))
        {
            bool useJsxBraces = preferences.CompletionPreferences.JsxAttributeCompletionStyle == JsxAttributeCompletionStyle.Braces;
            var t = typeChecker.GetTypeOfSymbolAtLocation(symbol, data.location);

            // If is boolean like or undefined, don't return a snippet, we want to return just the completion.
            if (preferences.CompletionPreferences.JsxAttributeCompletionStyle == JsxAttributeCompletionStyle.Auto &&
                !t.IsBooleanLike() &&
                !(t.IsUnion() && CoreUtil.Some<Type>(t.Types(), static t => t.IsBooleanLike())))
            {
                if (t.IsStringLike() ||
                    t.IsUnion() &&
                        CoreUtil.Every<Type, Checker>(
                            t.Types(),
                            typeChecker,
                            static (typeChecker, t) =>
                                (t.Flags() & (TypeFlags.StringLike | TypeFlags.Undefined)) != 0 ||
                                isStringAndEmptyAnonymousObjectIntersection(typeChecker, t)))
                {
                    // If type is string-like or undefined, use quotes.
                    insertText = string.Concat(escapeSnippetText(name), "=", quote(file, preferences, "$1"));
                    isSnippet = true;
                }
                else
                {
                    // Use braces for everything else.
                    useJsxBraces = true;
                }
            }

            if (useJsxBraces)
            {
                insertText = escapeSnippetText(name) + "={$1}";
                isSnippet = true;
            }
        }

        var parentNamedImportOrExport = FindAncestor(data.location, isNamedImportsOrExports);
        if (parentNamedImportOrExport != null)
        {
            if (!ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard))
            {
                insertText = quote(file, preferences, name);

                if (parentNamedImportOrExport.Kind == Kind.NamedImports)
                {
                    // Check if it is `import { ^here as name } from '...'``.
                    // We have to access the scanner here to check if it is `{ ^here as name }`` or `{ ^here, as, name }`.
                    var scanner = Scanner.NewScanner();
                    scanner.SetText(file.Text());
                    scanner.ResetPos(position);
                    if (!(scanner.Scan() == Kind.AsKeyword && scanner.Scan() == Kind.Identifier))
                    {
                        insertText += " as " + generateIdentifierForArbitraryString(name);
                    }
                }
            }
            else if (parentNamedImportOrExport.Kind == Kind.NamedImports)
            {
                var possibleToken = ScannerUtil.StringToToken(name);
                if (possibleToken != Kind.Unknown &&
                    (possibleToken == Kind.AwaitKeyword || LsUtilities.IsNonContextualKeyword(possibleToken)))
                {
                    insertText = $"{name} as {name}_";
                }
            }
        }

        // Commit characters

        var elementKind = LsUtilities.GetSymbolKind(typeChecker, symbol, data.location);
        string[] commitCharacters = null;
        if (clientSupportsItemCommitCharacters(ctx))
        {
            if (elementKind is ScriptElementKind.Warning or ScriptElementKind.String)
            {
                commitCharacters = emptyCommitCharacters;
            }
            else if (!clientSupportsDefaultCommitCharacters(ctx))
            {
                commitCharacters = data.defaultCommitCharacters;
            }
            // Otherwise use the completion list default.
        }

        bool preselect = isRecommendedCompletionMatch(symbol, data.recommendedCompletion, typeChecker);
        var kindModifiers = LsUtilities.GetSymbolModifiers(typeChecker, symbol);

        return (createLSPCompletionItem(
            ctx,
            name,
            insertText,
            filterText,
            sortText,
            elementKind,
            kindModifiers,
            replacementSpan,
            commitCharacters,
            labelDetails,
            file,
            position,
            isMemberCompletion,
            isSnippet,
            hasAction,
            preselect,
            source,
            null /*autoImportFix*/,
            additionalTextEdits,
            null /*detail*/), null);
    }
}

internal sealed record memberCompletionEntry(string insertText, string filterText, bool isSnippet, List<TextEdit> additionalTextEdits);

public sealed partial class LanguageService
{
    private symbolOriginInfoObjectLiteralMethod getEntryForObjectLiteralMethodCompletion(Context ctx, Checker typeChecker, Symbol symbol, Node enclosingDeclaration, SourceFile file)
    {
        bool isSnippet = clientSupportsItemSnippet(ctx);
        var snippetPrinter = createSnippetPrinter(new PrinterOptions
        {
            RemoveComments = true,
            NewLine = CoreUtil.GetNewLineKind(FormatOptions().NewLineCharacter),
            Target = GetProgram().Options().GetEmitScriptTarget(),
        }, null /*emitContext*/, isSnippet);
        var method = createObjectLiteralMethod(snippetPrinter, typeChecker, symbol, enclosingDeclaration, file, isSnippet);
        if (method == null)
        {
            return null;
        }

        string insertText = snippetPrinter.printAndFormatNodeWithSettings(ctx, method, file, Tracker.GetFormatCodeSettingsForWriting(FormatOptions(), file));
        insertText += ",";

        return new symbolOriginInfoObjectLiteralMethod(
            insertText,
            new CompletionItemLabelDetails
            {
                Detail = printObjectLiteralMethodLabelDetail(method, file, snippetPrinter.factory),
            },
            isSnippet);
    }

    private Node createObjectLiteralMethod(snippetPrinter snippetPrinter, Checker typeChecker, Symbol symbol, Node enclosingDeclaration, SourceFile file, bool isSnippet)
    {
        var factory = snippetPrinter.factory;
        var emitContext = snippetPrinter.emitContext;

        var declaration = CoreUtil.FirstOrNil<Node>(symbol.Declarations());
        if (!isObjectLiteralMethodCompletionCandidateDeclaration(declaration))
        {
            return null;
        }

        var effectiveType = typeChecker.GetWidenedType(typeChecker.GetTypeOfSymbolAtLocation(symbol, enclosingDeclaration));
        if ((effectiveType.Flags() & TypeFlags.Union) != 0 && effectiveType.Types().Length < 10)
        {
            effectiveType = typeChecker.GetUnionTypeEx(effectiveType.Types(), UnionReduction.Subtype);
        }
        if ((effectiveType.Flags() & TypeFlags.Union) != 0)
        {
            Type functionType = null;
            foreach (var unionType in effectiveType.Types())
            {
                if (typeChecker.GetSignaturesOfType(unionType, SignatureKind.Call) is null or { Length: 0 })
                {
                    continue;
                }
                if (functionType != null)
                {
                    return null;
                }
                functionType = unionType;
            }
            if (functionType == null)
            {
                return null;
            }
            effectiveType = functionType;
        }

        var signatures = typeChecker.GetSignaturesOfType(effectiveType, SignatureKind.Call);
        if (signatures is not { Length: 1 })
        {
            return null;
        }

        var flags = Flags.OmitThisParameter;
        if (LsUtilities.GetQuotePreference(file, UserPreferences()) == QuotePreference.Single)
        {
            flags |= Flags.UseSingleQuotesForStringLiteralType;
        }
        var typeNode = typeChecker.TypeToTypeNode(effectiveType, enclosingDeclaration, flags, null /*idToSymbol*/);
        if (typeNode == null || typeNode.Kind != Kind.FunctionType)
        {
            return null;
        }

        var typeNodeParameters = typeNode.AsFunctionTypeNode().Parameters.Nodes ?? [];
        var parameters = new Node[typeNodeParameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            var parameter = typeNodeParameters[i];
            parameters[i] = factory.NewParameterDeclaration(
                null /*modifiers*/,
                parameter.AsParameterDeclaration().DotDotDotToken,
                parameter.Name().Clone(factory),
                null /*questionToken*/,
                null /*typeNode*/,
                parameter.AsParameterDeclaration().Initializer);
        }

        var body = isSnippet
            ? createSnippetTabStopBody(factory, emitContext)
            : factory.NewBlock(factory.NewNodeList([] /*nodes*/), true /*multiLine*/);

        return factory.NewMethodDeclaration(
            null /*modifiers*/,
            null /*asteriskToken*/,
            declaration.Name().Clone(factory),
            null /*postfixToken*/,
            null /*typeParameters*/,
            factory.NewNodeList(parameters),
            null /*typeNode*/,
            null /*fullSignature*/,
            body);
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isObjectLiteralMethodCompletionCandidateDeclaration(Node declaration) =>
        declaration is { Kind: Kind.PropertySignature or Kind.PropertyDeclaration or Kind.MethodSignature or Kind.MethodDeclaration };

    internal static bool isObjectLiteralMethodSymbol(Symbol symbol) =>
        (symbol.Flags() & (SymbolFlags.Property | SymbolFlags.Method)) != 0;
}

public sealed partial class LanguageService
{
    private List<(Symbol symbol, symbolOriginInfo origin)> collectObjectLiteralMethodSymbols(Context ctx, Checker typeChecker, List<Symbol> members, Node enclosingDeclaration, SourceFile file)
    {
        List<(Symbol symbol, symbolOriginInfo origin)> methods = [];
        if (IsSourceFileJS(file))
        {
            return methods;
        }

        var preferences = UserPreferences();
        foreach (var member in members)
        {
            if (!isObjectLiteralMethodSymbol(member))
            {
                continue;
            }
            var (displayName, _) = getCompletionEntryDisplayNameForSymbol(file, preferences, member, null /*origin*/, CompletionKind.ObjectPropertyDeclaration, false /*isJsxIdentifierExpected*/);
            if (displayName == "")
            {
                continue;
            }
            var entry = getEntryForObjectLiteralMethodCompletion(ctx, typeChecker, member, enclosingDeclaration, file);
            if (entry == null)
            {
                continue;
            }
            methods.Add((member, new symbolOriginInfo(symbolOriginInfoKind.ObjectLiteralMethod, entry)));
        }
        return methods;
    }

    private string printObjectLiteralMethodLabelDetail(Node method, SourceFile file, NodeFactory factory)
    {
        var methodDeclaration = method.AsMethodDeclaration();
        var methodSignature = factory.NewMethodSignatureDeclaration(
            null /*modifiers*/,
            factory.NewIdentifier(""),
            methodDeclaration.PostfixToken,
            methodDeclaration.TypeParameters,
            methodDeclaration.Parameters,
            methodDeclaration.Type);
        var signaturePrinter = PrinterUtil.NewPrinter(new PrinterOptions
        {
            RemoveComments = true,
            OmitTrailingSemicolon = true,
            NewLine = CoreUtil.GetNewLineKind(FormatOptions().NewLineCharacter),
            Target = GetProgram().Options().GetEmitScriptTarget(),
        }, default, null /*emitContext*/);
        return signaturePrinter.Emit(methodSignature, file);
    }

    private (memberCompletionEntry, Exception) getEntryForMemberCompletion(Context ctx, Checker typeChecker, Symbol symbol, string name, Node location, int position, Node contextToken, SourceFile file)
    {
        var classLikeDeclaration = FindAncestor(location, IsClassLike);
        if (classLikeDeclaration == null)
        {
            return (null, null);
        }

        var (importAdder, err) = createImportAdder(ctx, typeChecker, file);
        if (err != null)
        {
            return (null, err);
        }

        var changeTracker = new Tracker(ctx, GetProgram().Options(), FormatOptions(), converters);
        var fixer = new missingMemberFixer(changeTracker, GetProgram(), typeChecker, UserPreferences(), importAdder, LocaleUtil.FromContext(ctx));

        var presentModifiers = getPresentMemberModifiers(contextToken, file, position);
        bool @abstract = (presentModifiers.modifiers & ModifierFlags.Abstract) != 0 && (classLikeDeclaration.ModifierFlags() & ModifierFlags.Abstract) != 0;
        bool isSnippet = clientSupportsItemSnippet(ctx);
        var body = isSnippet
            ? createSnippetTabStopBody(changeTracker.NodeFactory, changeTracker.EmitContext)
            : changeTracker.NodeFactory.NewBlock(changeTracker.NodeFactory.NewNodeList([]), true /*multiLine*/);

        var nodes = fixer.createMemberFromSymbol(symbol, classLikeDeclaration, file, body, preserveOptionalFlags.Property, @abstract);
        List<TextEdit> additionalTextEdits = [];
        if (importAdder != null && importAdder.HasFixes())
        {
            additionalTextEdits.AddRange(importAdder.Edits());
        }
        if (presentModifiers.eraseRange is { } eraseRange)
        {
            additionalTextEdits.Add(new TextEdit
            {
                Range = eraseRange,
                NewText = "",
            });
        }

        var modifiers = ModifierFlags.None;
        var completionNodes = new List<Node>(nodes?.Count ?? 0);
        foreach (var node in nodes ?? [])
        {
            if (node == null)
            {
                continue;
            }
            if (completionNodes.Count == 0)
            {
                modifiers = node.ModifierFlags();
                if (@abstract)
                {
                    modifiers |= ModifierFlags.Abstract;
                }
                if (IsClassElement(node) && typeChecker.GetMemberOverrideModifierStatus(classLikeDeclaration, node, symbol) == MemberOverrideStatus.NeedsOverride)
                {
                    modifiers |= ModifierFlags.Override;
                }
            }
            completionNodes.Add(node);
        }

        if (completionNodes.Count == 0)
        {
            return (new memberCompletionEntry(name, name, isSnippet, additionalTextEdits), null);
        }

        var allowedModifiers = modifiers | ModifierFlags.Override | ModifierFlags.Public;
        if ((symbol.Flags() & SymbolFlags.Method) != 0)
        {
            allowedModifiers |= ModifierFlags.Async;
        }
        else
        {
            allowedModifiers |= ModifierFlags.Ambient | ModifierFlags.Readonly;
        }

        var allowedAndPresent = presentModifiers.modifiers & allowedModifiers;
        if ((presentModifiers.modifiers & ~allowedModifiers) != 0)
        {
            return (null, null);
        }

        if ((modifiers & ModifierFlags.Protected) != 0 && (allowedAndPresent & ModifierFlags.Public) != 0)
        {
            modifiers &= ~ModifierFlags.Protected;
        }

        if (allowedAndPresent != ModifierFlags.None && (allowedAndPresent & ModifierFlags.Public) == 0)
        {
            modifiers &= ~ModifierFlags.Public;
        }

        modifiers |= allowedAndPresent;
        string newLine = FormatOptions().NewLineCharacter;
        var snippetPrinter = createSnippetPrinter(new PrinterOptions
        {
            RemoveComments = true,
            NewLine = CoreUtil.GetNewLineKind(newLine),
            Target = GetProgram().Options().GetEmitScriptTarget(),
        }, changeTracker.EmitContext, isSnippet);

        Node decoratedNode = null;
        if (presentModifiers.decorators is { Count: > 0 })
        {
            if (CanHaveDecorators(completionNodes[^1]))
            {
                decoratedNode = completionNodes[^1];
            }
        }

        var texts = new string[completionNodes.Count];
        for (int i = 0; i < texts.Length; i++)
        {
            var node = completionNodes[i];
            node = ReplaceModifiers(changeTracker.NodeFactory, node, createModifierList(changeTracker.NodeFactory, modifiers, node == decoratedNode ? presentModifiers.decorators : null));
            texts[i] = snippetPrinter.printAndFormatNodeWithSettings(ctx, node, file, Tracker.GetFormatCodeSettingsForWriting(FormatOptions(), file));
        }

        string insertText = string.Join(newLine, texts);
        if (insertText == "")
        {
            return (null, null);
        }

        return (new memberCompletionEntry(insertText, name, isSnippet, additionalTextEdits), null);
    }

    private (ModifierFlags modifiers, List<Node> decorators, Range? eraseRange) getPresentMemberModifiers(Node contextToken, SourceFile file, int position)
    {
        if (contextToken == null || getLineOfPosition(file, position) > getLineOfPosition(file, contextToken.End()))
        {
            return default;
        }

        var modifiers = ModifierFlags.None;
        List<Node> decorators = null;
        int rangePos = position;
        int rangeEnd = position;

        if (IsPropertyDeclaration(contextToken.Parent))
        {
            var contextModifierKind = modifierLikeKind(contextToken);
            if (contextModifierKind == Kind.Unknown)
            {
                return default;
            }

            var modifierNodes = contextToken.Parent.ModifierNodes() ?? [];
            if (modifierNodes.Length > 0)
            {
                modifiers |= ModifiersToFlags(modifierNodes) & ModifierFlags.Modifier;
                foreach (var modifier in modifierNodes)
                {
                    if (IsDecorator(modifier))
                    {
                        (decorators ??= []).Add(modifier);
                    }
                    rangePos = Math.Min(rangePos, ScannerUtil.GetTokenPosOfNode(modifier, file, false /*includeJSDoc*/));
                }
            }

            var contextModifierFlag = ModifierToFlag(contextModifierKind);
            if ((modifiers & contextModifierFlag) == 0)
            {
                modifiers |= contextModifierFlag;
                rangePos = Math.Min(rangePos, AstNavUtil.GetStartOfNode(contextToken, file, false /*includeJSDoc*/));
            }

            if (contextToken.Parent.Name() != contextToken)
            {
                rangeEnd = AstNavUtil.GetStartOfNode(contextToken.Parent.Name(), file, false /*includeJSDoc*/);
            }
        }

        Range? eraseRange = null;
        if (rangePos < rangeEnd)
        {
            var (lspRange, fidelity) = createLspRangeFromBounds(rangePos, rangeEnd, file);
            if (fidelity.IsExact())
            {
                eraseRange = lspRange;
            }
        }

        return (modifiers, decorators, eraseRange);
    }
}

public static partial class LanguageServiceUtil
{
    internal static Kind modifierLikeKind(Node node)
    {
        if (node == null)
        {
            return Kind.Unknown;
        }
        if (IsModifier(node))
        {
            return node.Kind;
        }
        if (IsIdentifier(node))
        {
            var keywordKind = ScannerUtil.IdentifierToKeywordKind(node.AsIdentifier());
            if (keywordKind != Kind.Unknown && IsModifierKind(keywordKind))
            {
                return keywordKind;
            }
        }
        return Kind.Unknown;
    }

    internal static ModifierList createModifierList(NodeFactory factory, ModifierFlags flags, List<Node> decorators)
    {
        List<Node> nodes = [];
        foreach (var decorator in decorators ?? [])
        {
            nodes.Add(decorator.Clone(factory));
        }
        nodes.AddRange(CreateModifiersFromModifierFlags(flags, factory.NewModifier) ?? []);
        if (nodes.Count == 0)
        {
            return null;
        }
        return factory.NewModifierList(nodes.ToArray());
    }

    internal static Node createSnippetTabStopBody(NodeFactory factory, EmitContext emitContext)
    {
        var emptyStatement = factory.NewEmptyStatement();
        emitContext.SetSnippetElement(emptyStatement, new SnippetElement
        {
            Kind = SnippetKind.TabStop,
            Order = 0,
        });
        return factory.NewBlock(factory.NewNodeList([emptyStatement]), true /*multiLine*/);
    }
}

public sealed partial class LanguageService
{
    private (ImportAdder, Exception) createImportAdder(Context ctx, Checker typeChecker, SourceFile file)
    {
        if (file.FileName().IsDynamic())
        {
            return (null, null);
        }
        var (view, err) = getPreparedAutoImportView(file, typeChecker);
        if (err != null)
        {
            return (null, err);
        }
        if (view == null)
        {
            return (null, null);
        }
        return (AutoImportUtil.NewImportAdder(ctx, typeChecker, view, FormatOptions(), converters, UserPreferences()), null);
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isRecommendedCompletionMatch(Symbol localSymbol, Symbol recommendedCompletion, Checker typeChecker) =>
        localSymbol == recommendedCompletion ||
        (localSymbol.Flags() & SymbolFlags.ExportValue) != 0 && typeChecker.GetExportSymbolOfSymbol(localSymbol) == recommendedCompletion;

    /// <summary>Ported from vscode.</summary>
    internal static readonly System.Buffers.SearchValues<char> wordSeparators = System.Buffers.SearchValues.Create("`~!@%^&*()-=+[{]}\\|;:'\",.<>/?");

    /// <summary>
    /// Finds the length and first rune of the word that ends at the given position.
    /// e.g. for "abc def.ghi|jkl", the word length is 3 and the word start is 'g'.
    /// UTF16: the length is in UTF-16 units, and the first of two surrogates stands for the rune (it is only compared
    /// with ASCII characters).
    /// </summary>
    internal static (int wordLength, char wordStart) getWordLengthAndStart(SourceFile sourceFile, int position)
    {
        // !!! Port other case of vscode's `DEFAULT_WORD_REGEXP` that covers words that start like numbers, e.g. -123.456abcd.
        var text = sourceFile.Text().AsSpan(0, position);
        int start = text.Length;
        while (start > 0 && !wordSeparators.Contains(text[start - 1]) && !char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }
        // Go disregards a first `@` here, but that is among the separators, so no word starts with it.
        return (text.Length - start, start < text.Length ? text[start] : '\0');
    }

    /// <summary>
    /// `["ab c"]` -> `ab c`
    /// `['ab c']` -> `ab c`
    /// `[123]` -> `123`
    /// </summary>
    internal static ReadOnlySpan<char> trimElementAccess(ReadOnlySpan<char> text)
    {
        text = text.StartsWith("[") ? text[1..] : text;
        text = text.EndsWith("]") ? text[..^1] : text;
        foreach (char quote in "'\"")
        {
            if (!text.IsEmpty && text[0] == quote && text[^1] == quote)
            {
                text = text[..^1];
                text = !text.IsEmpty && text[0] == quote ? text[1..] : text;
            }
        }
        return text;
    }

    /// <summary>Ported from vscode ts extension: `getFilterText`.</summary>
    internal static string getFilterText(SourceFile file, int position, string insertText, string label, char wordStart, string dotAccessor)
    {
        // Private field completion, e.g. label `#bar`.
        if (label.StartsWith('#'))
        {
            if (insertText != "")
            {
                if (insertText.StartsWith("this.#", StringComparison.Ordinal))
                {
                    if (wordStart == '#')
                    {
                        // `method() { this.#| }`
                        // `method() { #| }`
                        return "";
                    }
                    else
                    {
                        // `method() { this.| }`
                        // `method() { | }`
                        return insertText["this.#".Length..];
                    }
                }
            }
            else
            {
                if (wordStart == '#')
                {
                    // `method() { this.#| }`
                    return "";
                }
                else
                {
                    // `method() { this.| }`
                    // `method() { | }`
                    return label[1..];
                }
            }
        }

        // For `this.` completions, generally don't set the filter text since we don't want them to be overly deprioritized. microsoft/vscode#74164
        if (insertText.StartsWith("this.", StringComparison.Ordinal))
        {
            return "";
        }

        // Handle the case:
        // ```
        // const xyz = { 'ab c': 1 };
        // xyz.ab|
        // ```
        // In which case we want to insert a bracket accessor but should use `.abc` as the filter text instead of
        // the bracketed insert text.
        if (insertText.StartsWith('['))
        {
            return string.Concat(dotAccessor, trimElementAccess(insertText));
        }

        if (insertText.StartsWith("?.", StringComparison.Ordinal))
        {
            // Handle this case like the case above:
            // ```
            // const xyz = { 'ab c': 1 } | undefined;
            // xyz.ab|
            // ```
            // filterText should be `.ab c` instead of `?.['ab c']`.
            if (insertText.StartsWith("?.[", StringComparison.Ordinal))
            {
                return string.Concat(dotAccessor, trimElementAccess(insertText.AsSpan(2)));
            }
            else
            {
                // ```
                // const xyz = { abc: 1 } | undefined;
                // xyz.ab|
                // ```
                // filterText should be `.abc` instead of `?.abc.
                return string.Concat(dotAccessor, insertText.AsSpan(2));
            }
        }

        // In all other cases, fall back to using the insertText.
        return insertText;
    }

    /// <summary>Ported from vscode's `provideCompletionItems`.</summary>
    internal static string getDotAccessor(SourceFile file, int position)
    {
        var text = file.Text().AsSpan(0, position);
        if (text.EndsWith("?."))
        {
            return "?.";
        }
        if (text.EndsWith("."))
        {
            return ".";
        }
        return "";
    }

    /// <summary>Go: strPtrTo.</summary>
    internal static string nullIfEmpty(string v) => v == "" ? null : v;

    internal static int getLineOfPosition(SourceFile file, int pos) => ScannerUtil.ComputeLineOfPosition(file.ECMALineMap(), pos);

    internal static int getLineEndOfPosition(SourceFile file, int pos)
    {
        int line = getLineOfPosition(file, pos);
        var lineStarts = file.ECMALineMap();
        int lastCharPos = line + 1 >= lineStarts.Length ? file.End() : lineStarts[line + 1] - 1;
        string fullText = file.Text();
        return lastCharPos > 0 && lastCharPos < fullText.Length && fullText[lastCharPos] == '\n' && fullText[lastCharPos - 1] == '\r'
            ? lastCharPos - 1
            : lastCharPos;
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go (items, positions without completions, resolve, import statements)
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
using TsSharp.TsPath;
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

public sealed partial class LanguageService
{
    private static LspCompletionItem createLSPCompletionItem(
        Context ctx,
        string name,
        string insertText,
        string filterText,
        string sortText,
        ScriptElementKind elementKind,
        ScriptElementKindModifier kindModifiers,
        Range? replacementSpan,
        string[] commitCharacters,
        CompletionItemLabelDetails labelDetails,
        SourceFile file,
        int position,
        bool isMemberCompletion,
        bool isSnippet,
        bool hasAction,
        bool preselect,
        string source,
        AutoImportFix autoImportFix,
        TextEdit[] additionalTextEdits,
        string detail)
    {
        var kind = getCompletionsSymbolKind(elementKind);
        var data = new CompletionItemData
        {
            FileName = file.OriginalFileName().AsString(),
            Position = position,
            SupplementalFileIndex = supplementalFileIndex(file),
            Source = source,
            Name = name,
            AutoImport = autoImportFix,
        };

        // Text edit
        TextEditOrInsertReplaceEdit? textEdit = null;
        if (replacementSpan is { } span)
        {
            textEdit = new TextEdit
            {
                NewText = insertText == "" ? name : insertText,
                Range = span,
            };
        }

        // Filter text

        // Ported from vscode ts extension.
        if (filterText == "")
        {
            var (wordSize, wordStart) = getWordLengthAndStart(file, position);
            string dotAccessor = getDotAccessor(file, position - wordSize);
            filterText = getFilterText(file, position, insertText, name, wordStart, dotAccessor);
        }

        // Adjustements based on kind modifiers.
        CompletionItemTag[] tags = null;
        // Copied from vscode ts extension: `MyCompletionItem.constructor`.
        if (isMemberCompletion && (kindModifiers & ScriptElementKindModifier.Optional) != 0)
        {
            if (insertText == "")
            {
                insertText = name;
            }
            if (filterText == "" || isSnippet)
            {
                filterText = name;
            }
            name += "?";
        }
        if ((kindModifiers & ScriptElementKindModifier.Deprecated) != 0)
        {
            tags = deprecatedTags;
        }

        if (hasAction && source != "")
        {
            // !!! adjust label like vscode does
        }

        return new LspCompletionItem
        {
            Label = name,
            LabelDetails = labelDetails,
            Kind = kind,
            Tags = tags,
            Detail = detail,
            Preselect = preselect ? true : null,
            SortText = sortText,
            FilterText = nullIfEmpty(filterText),
            InsertText = nullIfEmpty(insertText),
            // Client assumes plain text by default.
            InsertTextFormat = isSnippet ? InsertTextFormat.Snippet : null,
            TextEdit = textEdit,
            CommitCharacters = commitCharacters,
            AdditionalTextEdits = additionalTextEdits,
            Data = data,
        };
    }

    private static readonly CompletionItemTag[] deprecatedTags = [CompletionItemTag.Deprecated];

    private CompletionList getLabelCompletionsAtPosition(Context ctx, Node node, SourceFile file, int position, Range? optionalReplacementSpan)
    {
        var items = getLabelStatementCompletions(ctx, node, file, position);
        if (items.Count == 0)
        {
            return null;
        }
        var itemDefaults = setItemDefaults(ctx, position, file, items, getDefaultCommitCharacters(false /*isNewIdentifierLocation*/), optionalReplacementSpan);
        return new CompletionList
        {
            IsIncomplete = false,
            ItemDefaults = itemDefaults,
            Items = items,
        };
    }

    private static List<CompletionItem> getLabelStatementCompletions(Context ctx, Node node, SourceFile file, int position)
    {
        HashSet<string> uniques = [];
        List<CompletionItem> items = [];
        var current = node;
        while (current != null)
        {
            if (IsFunctionLike(current))
            {
                break;
            }
            if (IsLabeledStatement(current))
            {
                string name = current.Label().Text();
                if (uniques.Add(name))
                {
                    items.Add(new CompletionItem(createLSPCompletionItem(
                        ctx,
                        name,
                        "" /*insertText*/,
                        "" /*filterText*/,
                        SortText.LocationPriority,
                        ScriptElementKind.Label,
                        ScriptElementKindModifier.None /*kindModifiers*/,
                        null /*replacementSpan*/,
                        null /*commitCharacters*/,
                        null /*labelDetails*/,
                        file,
                        position,
                        false /*isMemberCompletion*/,
                        false /*isSnippet*/,
                        false /*hasAction*/,
                        false /*preselect*/,
                        "" /*source*/,
                        null /*autoImportEntryData*/,
                        null /*additionalTextEdits*/,
                        null /*detail*/)));
                }
            }
            current = current.Parent;
        }
        return items;
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isCompletionListBlocker(Node contextToken, Node previousToken, Node location, SourceFile file, int position, Checker typeChecker) =>
        isInStringOrRegularExpressionOrTemplateLiteral(contextToken, position) ||
        isSolelyIdentifierDefinitionLocation(contextToken, previousToken, file, position, typeChecker) ||
        isDotOfNumericLiteral(contextToken, file) ||
        isInJsxText(contextToken, location) ||
        IsBigIntLiteral(contextToken);

    internal static bool isInStringOrRegularExpressionOrTemplateLiteral(Node contextToken, int position) =>
        // To be "in" one of these literals, the position has to be:
        //   1. entirely within the token text.
        //   2. at the end position of an unterminated token.
        //   3. at the end of a regular expression (due to trailing flags like '/foo/g').
        (IsRegularExpressionLiteral(contextToken) || IsStringTextContainingNode(contextToken)) &&
            contextToken.Loc.ContainsExclusive(position) ||
        position == contextToken.End() &&
            (IsUnterminatedLiteral(contextToken) || IsRegularExpressionLiteral(contextToken));

    /// <summary>true if we are certain that the currently edited location must define a new location; false otherwise.</summary>
    internal static bool isSolelyIdentifierDefinitionLocation(Node contextToken, Node previousToken, SourceFile file, int position, Checker typeChecker)
    {
        var parent = contextToken.Parent;
        var containingNodeKind = parent.Kind;
        switch (contextToken.Kind)
        {
            case Kind.CommaToken:
                return containingNodeKind == Kind.VariableDeclaration ||
                    isVariableDeclarationListButNotTypeArgument(contextToken, file, typeChecker) ||
                    containingNodeKind == Kind.VariableStatement ||
                    containingNodeKind == Kind.EnumDeclaration || // enum a { foo, |
                    isFunctionLikeButNotConstructor(containingNodeKind) ||
                    containingNodeKind == Kind.InterfaceDeclaration || // interface A<T, |
                    containingNodeKind == Kind.ArrayBindingPattern || // var [x, y|
                    containingNodeKind == Kind.TypeAliasDeclaration || // type Map, K, |
                    // class A<T, |
                    // var C = class D<T, |
                    (IsClassLike(parent) && parent.TypeParameterList() is { } typeParameterList && typeParameterList.End() >= contextToken.Pos());
            case Kind.DotToken:
                return containingNodeKind == Kind.ArrayBindingPattern; // var [.|
            case Kind.ColonToken:
                return containingNodeKind == Kind.BindingElement; // var {x :html|
            case Kind.OpenBracketToken:
                return containingNodeKind == Kind.ArrayBindingPattern; // var [x|
            case Kind.OpenParenToken:
                return containingNodeKind == Kind.CatchClause || isFunctionLikeButNotConstructor(containingNodeKind);
            case Kind.OpenBraceToken:
                return containingNodeKind == Kind.EnumDeclaration; // enum a { |
            case Kind.LessThanToken:
                return containingNodeKind == Kind.ClassDeclaration || // class A< |
                    containingNodeKind == Kind.ClassExpression || // var C = class D< |
                    containingNodeKind == Kind.InterfaceDeclaration || // interface A< |
                    containingNodeKind == Kind.TypeAliasDeclaration || // type List< |
                    IsFunctionLikeKind(containingNodeKind);
            case Kind.StaticKeyword:
                return containingNodeKind == Kind.PropertyDeclaration &&
                    !IsClassLike(parent.Parent);
            case Kind.DotDotDotToken:
                return containingNodeKind == Kind.Parameter ||
                    (parent.Parent != null && parent.Parent.Kind == Kind.ArrayBindingPattern); // var [...z|
            case Kind.PublicKeyword or Kind.PrivateKeyword or Kind.ProtectedKeyword:
                return containingNodeKind == Kind.Parameter && !IsConstructorDeclaration(parent.Parent);
            case Kind.AsKeyword:
                return containingNodeKind is Kind.ImportSpecifier or Kind.ExportSpecifier or Kind.NamespaceImport;
            case Kind.GetKeyword or Kind.SetKeyword:
                return !isFromObjectTypeDeclaration(contextToken);
            case Kind.Identifier:
                if (containingNodeKind is Kind.ImportSpecifier or Kind.ExportSpecifier &&
                    contextToken == parent.Name() &&
                    contextToken.Text() == "type")
                {
                    // import { type | }
                    return false;
                }
                var ancestorVariableDeclaration = FindAncestor(parent, IsVariableDeclaration);
                if (ancestorVariableDeclaration != null && getLineEndOfPosition(file, contextToken.End()) < position)
                {
                    // let a
                    // |
                    return false;
                }
                break;
            case Kind.ClassKeyword or Kind.EnumKeyword or Kind.InterfaceKeyword or Kind.FunctionKeyword or
                Kind.VarKeyword or Kind.ImportKeyword or Kind.LetKeyword or Kind.ConstKeyword or Kind.InferKeyword:
                return true;
            case Kind.TypeKeyword:
                // import { type foo| }
                return containingNodeKind != Kind.ImportSpecifier;
            case Kind.AsteriskToken:
                return IsFunctionLike(parent) && !IsMethodDeclaration(parent);
        }

        var tokenKind = keywordForNode(contextToken);
        // If the previous token is keyword corresponding to class member completion keyword
        // there will be completion available here
        if (isClassMemberCompletionKeyword(tokenKind) && isFromObjectTypeDeclaration(contextToken))
        {
            return false;
        }

        if (isConstructorParameterCompletion(contextToken))
        {
            // constructor parameter completion is available only if
            // - its modifier of the constructor parameter or
            // - its name of the parameter and not being edited
            // eg. constructor(a |<- this shouldnt show completion
            if (!IsIdentifier(contextToken) ||
                IsParameterPropertyModifier(tokenKind) ||
                isCurrentlyEditingNode(contextToken, file, position))
            {
                return false;
            }
        }

        // Previous token may have been a keyword that was converted to an identifier.
        switch (tokenKind)
        {
            case Kind.AbstractKeyword or Kind.ClassKeyword or Kind.DeclareKeyword or
                Kind.EnumKeyword or Kind.FunctionKeyword or Kind.InterfaceKeyword or Kind.LetKeyword or
                Kind.PrivateKeyword or Kind.ProtectedKeyword or Kind.PublicKeyword or
                Kind.StaticKeyword or Kind.VarKeyword:
                return true;
            case Kind.AsyncKeyword:
                return IsPropertyDeclaration(contextToken.Parent);
        }

        // If we are inside a class declaration, and `constructor` is totally not present,
        // but we request a completion manually at a whitespace...
        var ancestorClassLike = FindAncestor(parent, IsClassLike);
        if (ancestorClassLike != null && contextToken == previousToken &&
            isPreviousPropertyDeclarationTerminated(contextToken, file, position))
        {
            // Don't block completions.
            return false;
        }

        var ancestorPropertyDeclaration = FindAncestor(parent, IsPropertyDeclaration);
        // If we are inside a class declaration and typing `constructor` after property declaration...
        if (ancestorPropertyDeclaration != null && contextToken != previousToken &&
            IsClassLike(previousToken.Parent.Parent) &&
            // And the cursor is at the token...
            position <= previousToken.End())
        {
            // If we are sure that the previous property declaration is terminated according to newline or semicolon...
            if (isPreviousPropertyDeclarationTerminated(contextToken, file, previousToken.End()))
            {
                // Don't block completions.
                return false;
            }
            else if (contextToken.Kind != Kind.EqualsToken &&
                // Should not block: `class C { blah = c/**/ }`
                // But should block: `class C { blah = somewhat c/**/ }` and `class C { blah: SomeType c/**/ }`
                (IsInitializedProperty(ancestorPropertyDeclaration) || ancestorPropertyDeclaration.Type() != null))
            {
                return true;
            }
        }
        if (tokenKind == Kind.ConstKeyword)
        {
            return true;
        }
        return IsDeclarationName(contextToken) &&
            !IsShorthandPropertyAssignment(parent) &&
            !IsJsxAttribute(parent) &&
            // Don't block completions if we're in `class C /**/`, `interface I /**/` or `<T /**/>` ,
            // because we're *past* the end of the identifier and might want to complete `extends`.
            // If `contextToken !== previousToken`, this is `class C ex/**/`, `interface I ex/**/` or `<T ex/**/>`.
            !((IsClassLike(parent) || IsInterfaceDeclaration(parent) || IsTypeParameterDeclaration(parent)) &&
                (contextToken != previousToken || position > previousToken.End()));
    }

    internal static bool isVariableDeclarationListButNotTypeArgument(Node node, SourceFile file, Checker typeChecker) =>
        node.Parent.Kind == Kind.VariableDeclarationList &&
        !isPossiblyTypeArgumentPosition(node, file, typeChecker);

    internal static bool isFunctionLikeButNotConstructor(Kind kind) => IsFunctionLikeKind(kind) && kind != Kind.Constructor;

    internal static bool isPreviousPropertyDeclarationTerminated(Node contextToken, SourceFile file, int position) =>
        contextToken.Kind != Kind.EqualsToken &&
        (contextToken.Kind == Kind.SemicolonToken ||
            getLineOfPosition(file, contextToken.End()) != getLineOfPosition(file, position));

    internal static bool isDotOfNumericLiteral(Node contextToken, SourceFile file) =>
        contextToken.Kind == Kind.NumericLiteral && contextToken.End() > contextToken.Pos() && file.Text()[contextToken.End() - 1] == '.';

    internal static bool isInJsxText(Node contextToken, Node location)
    {
        if (contextToken.Kind == Kind.JsxText)
        {
            return true;
        }

        if (contextToken.Kind == Kind.GreaterThanToken && contextToken.Parent != null)
        {
            // <Component<string> /**/ />
            // <Component<string> /**/ ><Component>
            // - contextToken: GreaterThanToken (before cursor)
            // - location: JsxSelfClosingElement or JsxOpeningElement
            // - contextToken.parent === location
            if (location == contextToken.Parent && IsJsxOpeningLikeElement(location))
            {
                return false;
            }

            if (contextToken.Parent.Kind == Kind.JsxOpeningElement)
            {
                // <div>/**/
                // - contextToken: GreaterThanToken (before cursor)
                // - location: JSXElement
                // - different parents (JSXOpeningElement, JSXElement)
                return location.Parent.Kind != Kind.JsxOpeningElement;
            }

            if (contextToken.Parent.Kind is Kind.JsxClosingElement or Kind.JsxSelfClosingElement)
            {
                return contextToken.Parent.Parent != null && contextToken.Parent.Parent.Kind == Kind.JsxElement;
            }
        }

        return false;
    }

    internal static bool clientSupportsItemLabelDetails(Context ctx) =>
        LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Completion.CompletionItem.LabelDetailsSupport;

    internal static bool clientSupportsItemSnippet(Context ctx) =>
        LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Completion.CompletionItem.SnippetSupport;

    internal static bool clientSupportsItemCommitCharacters(Context ctx) =>
        LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Completion.CompletionItem.CommitCharactersSupport;

    internal static bool clientSupportsItemInsertReplace(Context ctx) =>
        LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Completion.CompletionItem.InsertReplaceSupport;

    internal static bool clientSupportsDefaultCommitCharacters(Context ctx) =>
        LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Completion.CompletionList.ItemDefaults.AsSpan().Contains("commitCharacters");

    internal static bool clientSupportsDefaultEditRange(Context ctx) =>
        LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Completion.CompletionList.ItemDefaults.AsSpan().Contains("editRange");

    internal static (Node invocation, int argumentIndex, int argumentCount)? getArgumentInfoForCompletions(Node node, int position, SourceFile file, Checker typeChecker)
    {
        var info = getImmediatelyContainingArgumentInfo(node, position, file, typeChecker);
        if (info == null || info.isTypeParameterList || info.invocation is not callInvocation call)
        {
            return null;
        }
        return (call.node, info.argumentIndex, info.argumentCount);
    }
}

// Go declares the values of completionSource a second time here, as the exported constants Source….

public sealed partial class LanguageService
{
    public (LspCompletionItem, Exception) ResolveCompletionItem(Context ctx, LspCompletionItem item, CompletionItemData data, RootedFilePath fileName)
    {
        if (data == null)
        {
            return (null, GoErrors.New("completion item data is nil"));
        }

        var (program, file) = tryGetProgramAndFile(fileName);
        if (file == null)
        {
            return (null, GoErrors.New("file not found: " + data.FileName));
        }
        file = sourceFileForSupplementalFileIndex(file, data.SupplementalFileIndex);
        if (file == null)
        {
            return (null, GoErrors.New("supplemental source file index not found: " + data.SupplementalFileIndex));
        }

        var (checker, done) = program.GetTypeCheckerForFile(ctx, file);
        try
        {
            return (getCompletionItemDetails(ctx, program, checker, data.Position, file, item, data), null);
        }
        finally
        {
            done();
        }
    }

    private LspCompletionItem getCompletionItemDetails(
        Context ctx,
        Compiling.Program program,
        Checker checker,
        int position,
        SourceFile file,
        LspCompletionItem item,
        CompletionItemData data)
    {
        var docFormat = getCompletionDocumentationFormat(ctx);
        var (contextToken, previousToken) = getRelevantTokens(position, file);
        if (IsInString(file, position, previousToken))
        {
            return getStringLiteralCompletionDetails(ctx, checker, item, data.Name, file, position, contextToken, docFormat);
        }

        if (data.AutoImport != null)
        {
            if (data.IsImportStatementCompletion)
            {
                return item;
            }
            // Auto-imports in content-mapped files are evaluated eagerly so edits outside
            // of verbatim spans can cause the completion item to be filtered out entirely.
            // Only real files take this code path, so the final Edits() is guaranteed ok.
            var (edits, description, _) = new Fix { AutoImportFix = data.AutoImport }.Edits(ctx, file, program.Options(), FormatOptions(), converters, UserPreferences(), false /*includeSymbolNameInDescription*/);
            item.AdditionalTextEdits = edits;
            item.Detail = nullIfEmpty(description);
            return item;
        }

        // Compute all the completion symbols again.
        var symbolCompletion = getSymbolCompletionFromItemData(ctx, checker, file, position, data);
        var preferences = UserPreferences();

        switch (symbolCompletion)
        {
            case { request: { } request }:
                switch (request)
                {
                    case completionDataJSDocTagName or completionDataJSDocTag or completionDataJSDocParameterName:
                        return createSimpleDetails(item, data.Name, docFormat);
                    case completionDataKeyword keyword:
                        foreach (var (c, _) in keyword.keywordCompletions)
                        {
                            if (c.Label == data.Name)
                            {
                                return createSimpleDetails(item, data.Name, docFormat);
                            }
                        }
                        return item;
                    default:
                        throw new InvalidOperationException($"Unexpected completion data type: {request.GetType()}");
                }
            case { symbol: { } symbolDetails }:
                return createCompletionDetailsForSymbol(item, symbolDetails.symbol, checker, symbolDetails.location, position, docFormat);
            case { literal: { } literal }:
                return createSimpleDetails(item, completionNameForLiteral(file, preferences, literal), docFormat);
            case { cases: true }:
                return item;
            default:
                // Didn't find a symbol with this name.  See if we can find a keyword instead.
                if (ScannerUtil.StringToToken(data.Name) is >= Kind.FirstKeyword and <= Kind.LastKeyword)
                {
                    return createSimpleDetails(item, data.Name, docFormat);
                }
                return item;
        }
    }
}

public static partial class LanguageServiceUtil
{
    internal static MarkupKind getCompletionDocumentationFormat(Context ctx) =>
        LsProtoUtil.PreferredMarkupKind(LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Completion.CompletionItem.DocumentationFormat);
}

internal readonly record struct detailsData(symbolDetails symbol = null, completionData request = null, object literal = null, bool cases = false);

internal sealed class symbolDetails
{
    public Symbol symbol;
    public Node location;
    public symbolOriginInfo origin;
    public Node previousToken;
    public Node contextToken;
    public jsxInitializer jsxInitializer;
    public bool isTypeOnlyLocation;
}

public sealed partial class LanguageService
{
    private detailsData getSymbolCompletionFromItemData(Context ctx, Checker ch, SourceFile file, int position, CompletionItemData itemData)
    {
        if (itemData.Source == completionSource.SwitchCases)
        {
            return new detailsData(cases: true);
        }

        var (completionData, err) = getCompletionData(ctx, ch, file, position, UserPreferences(), true /*forItemResolve*/);
        if (err != null)
        {
            throw new InvalidOperationException(err.Message, err);
        }

        if (completionData == null)
        {
            return default;
        }

        if (completionData is not completionDataData data)
        {
            return new detailsData(request: completionData);
        }

        var preferences = UserPreferences();
        foreach (object literal in data.literals ?? [])
        {
            if (completionNameForLiteral(file, preferences, literal) == itemData.Name)
            {
                return new detailsData(literal: literal);
            }
        }

        // Find the symbol with the matching entry name.
        // We don't need to perform character checks here because we're only comparing the
        // name against 'entryName' (which is known to be good), not building a new
        // completion entry.
        for (int index = 0; index < data.symbols.Count; index++)
        {
            var symbol = data.symbols[index];
            var origin = data.symbolToOriginInfoMap.GetValueOrDefault(index);
            var (displayName, _) = getCompletionEntryDisplayNameForSymbol(file, preferences, symbol, origin, data.completionKind, data.isJsxIdentifierExpected);
            if (displayName == itemData.Name &&
                (itemData.Source == completionSource.ClassMemberSnippet && (symbol.Flags() & SymbolFlags.ClassMember) != 0 ||
                    itemData.Source == completionSource.ObjectLiteralMethodSnippet && (symbol.Flags() & (SymbolFlags.Property | SymbolFlags.Method)) != 0 ||
                    getSourceFromOrigin(origin) == itemData.Source ||
                    itemData.Source == completionSource.ObjectLiteralMemberWithComma))
            {
                return new detailsData(symbol: new symbolDetails
                {
                    symbol = symbol,
                    location = data.location,
                    origin = origin,
                    previousToken = data.previousToken,
                    contextToken = data.contextToken,
                    jsxInitializer = data.jsxInitializer,
                    isTypeOnlyLocation = data.isTypeOnlyLocation,
                });
            }
        }
        return default;
    }
}

public static partial class LanguageServiceUtil
{
    internal static LspCompletionItem createSimpleDetails(LspCompletionItem item, string name, MarkupKind docFormat) =>
        createCompletionDetails(item, name, "" /*documentation*/, docFormat);

    internal static LspCompletionItem createCompletionDetails(LspCompletionItem item, string detail, string documentation, MarkupKind docFormat)
    {
        // !!! fill in additionalTextEdits from code actions
        if (item.Detail == null && detail != "")
        {
            item.Detail = detail;
        }
        if (documentation != "")
        {
            item.Documentation = new MarkupContent
            {
                Kind = docFormat,
                Value = documentation,
            };
        }
        return item;
    }
}

public sealed partial class LanguageService
{
    private LspCompletionItem createCompletionDetailsForSymbol(LspCompletionItem item, Symbol symbol, Checker checker, Node location, int position, MarkupKind docFormat)
    {
        var (quickInfo, documentation, _, _) = getQuickInfoAndDocumentationForSymbol(checker, symbol, location, docFormat, null, false /*vsCapability*/);
        return createCompletionDetails(item, quickInfo, documentation, docFormat);
    }

    private importStatementCompletionInfo getImportStatementCompletionInfo(Node contextToken, SourceFile sourceFile)
    {
        var result = new importStatementCompletionInfo();
        Node candidate = null;
        var parent = contextToken.Parent;
        if (IsImportEqualsDeclaration(parent))
        {
            // import Foo |
            // import Foo f|
            var lastToken = LsUtilities.GetLastToken(parent, sourceFile);
            if (contextToken.Kind == Kind.Identifier && lastToken != contextToken)
            {
                result.keywordCompletion = Kind.FromKeyword;
                result.isKeywordOnlyCompletion = true;
            }
            else
            {
                if (contextToken.Kind != Kind.TypeKeyword)
                {
                    result.keywordCompletion = Kind.TypeKeyword;
                }
                if (isModuleSpecifierMissingOrEmpty(parent.AsImportEqualsDeclaration().ModuleReference))
                {
                    candidate = parent;
                }
            }
        }
        else if (couldBeTypeOnlyImportSpecifier(parent, contextToken) && canCompleteFromNamedBindings(parent.Parent))
        {
            candidate = parent;
        }
        else if (IsNamedImports(parent) || IsNamespaceImport(parent))
        {
            if (!parent.Parent.IsTypeOnly() && contextToken.Kind is (Kind.OpenBraceToken or Kind.ImportKeyword or Kind.CommaToken))
            {
                result.keywordCompletion = Kind.TypeKeyword;
            }
            if (canCompleteFromNamedBindings(parent))
            {
                // At `import { ... } |` or `import * as Foo |`, the only possible completion is `from`
                if (contextToken.Kind is Kind.CloseBraceToken or Kind.Identifier)
                {
                    result.isKeywordOnlyCompletion = true;
                    result.keywordCompletion = Kind.FromKeyword;
                }
                else
                {
                    candidate = parent.Parent.Parent;
                }
            }
        }
        else if (IsExportDeclaration(parent) && contextToken.Kind == Kind.AsteriskToken ||
            IsNamedExports(parent) && contextToken.Kind == Kind.CloseBraceToken)
        {
            result.isKeywordOnlyCompletion = true;
            result.keywordCompletion = Kind.FromKeyword;
        }
        else if (contextToken.Kind == Kind.ImportKeyword)
        {
            if (IsSourceFile(parent))
            {
                // A lone import keyword with nothing following it does not parse as a statement at all
                result.keywordCompletion = Kind.TypeKeyword;
                candidate = contextToken;
            }
            else if (IsImportDeclaration(parent))
            {
                // `import s| from`
                result.keywordCompletion = Kind.TypeKeyword;
                if (isModuleSpecifierMissingOrEmpty(parent.ModuleSpecifier()))
                {
                    candidate = parent;
                }
            }
        }

        if (candidate != null)
        {
            result.isNewIdentifierLocation = true;
            result.replacementSpan = getSingleLineReplacementSpanForImportCompletionNode(candidate);
            result.couldBeTypeOnlyImportSpecifier = couldBeTypeOnlyImportSpecifier(candidate, contextToken);
            if (IsImportDeclaration(candidate))
            {
                if (candidate.ImportClause() is { } importClause)
                {
                    result.isTopLevelTypeOnly = importClause.IsTypeOnly();
                }
            }
            else if (candidate.Kind == Kind.ImportEqualsDeclaration)
            {
                result.isTopLevelTypeOnly = candidate.IsTypeOnly();
            }
        }
        else
        {
            result.isNewIdentifierLocation = result.keywordCompletion == Kind.TypeKeyword;
        }
        return result;
    }

    private Range? getSingleLineReplacementSpanForImportCompletionNode(Node node)
    {
        // node is ImportDeclaration | ImportEqualsDeclaration | ImportSpecifier | JSDocImportTag | Token<SyntaxKind.ImportKeyword>
        if (FindAncestor(node, static node => IsImportDeclaration(node) || IsImportEqualsDeclaration(node) || IsJSDocImportTag(node)) is { } ancestor)
        {
            node = ancestor;
        }
        var sourceFile = GetSourceFileOfNode(node);
        // Use token position (excluding JSDoc/trivia) instead of node.Pos() to avoid including JSDoc comments
        int tokenPos = ScannerUtil.GetTokenPosOfNode(node, sourceFile, false /*includeJSDoc*/);
        if (PrinterUtil.GetLinesBetweenPositions(sourceFile, tokenPos, node.End()) == 0)
        {
            var (lspRange, fidelity) = createLspRangeFromNode(node, sourceFile);
            return fidelity.IsExact() ? lspRange : null;
        }

        if (node.Kind is Kind.ImportKeyword or Kind.ImportSpecifier)
        {
            throw new InvalidOperationException("ImportKeyword was necessarily on one line; ImportSpecifier was necessarily parented in an ImportDeclaration");
        }

        // Guess which point in the import might actually be a later statement parsed as part of the import
        // during parser recovery - either in the middle of named imports, or the module specifier.
        Node potentialSplitPoint;
        if (node.Kind is Kind.ImportDeclaration or Kind.JSDocImportTag)
        {
            Node specifier = null;
            if (node.ImportClause() is { } importClause)
            {
                specifier = getPotentiallyInvalidImportSpecifier(importClause.AsImportClause().NamedBindings);
            }

            potentialSplitPoint = specifier ?? node.ModuleSpecifier();
        }
        else
        {
            potentialSplitPoint = node.AsImportEqualsDeclaration().ModuleReference;
        }

        int start = ScannerUtil.GetTokenPosOfNode(LsUtilities.GetFirstToken(node, sourceFile), sourceFile, false);
        var withoutModuleSpecifier = new TextRange(start, potentialSplitPoint.Pos());
        // The module specifier/reference was previously found to be missing, empty, or
        // not a string literal - in this last case, it's likely that statement on a following
        // line was parsed as the module specifier of a partially-typed import, e.g.
        //   import Foo|
        //   interface Blah {}
        // This appears to be a multiline-import, and editors can't replace multiple lines.
        // But if everything but the "module specifier" is on one line, by this point we can
        // assume that the "module specifier" is actually just another statement, and return
        // the single-line range of the import excluding that probable statement.
        if (PrinterUtil.GetLinesBetweenPositions(sourceFile, withoutModuleSpecifier.Pos, withoutModuleSpecifier.End) == 0)
        {
            var (lspRange, fidelity) = createLspRangeFromBounds(withoutModuleSpecifier.Pos, withoutModuleSpecifier.End, sourceFile);
            return fidelity.IsExact() ? lspRange : null;
        }
        return null;
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool couldBeTypeOnlyImportSpecifier(Node importSpecifier, Node contextToken) =>
        IsImportSpecifier(importSpecifier) && (importSpecifier.IsTypeOnly() || contextToken == importSpecifier.Name() && isTypeKeywordTokenOrIdentifier(contextToken));

    internal static bool canCompleteFromNamedBindings(Node namedBindings)
    {
        if (!isModuleSpecifierMissingOrEmpty(namedBindings.Parent.Parent.ModuleSpecifier()) || namedBindings.Parent.Name() != null)
        {
            return false;
        }
        if (IsNamedImports(namedBindings))
        {
            // We can only complete on named imports if there are no other named imports already,
            // but parser recovery sometimes puts later statements in the named imports list, so
            // we try to only consider the probably-valid ones.
            var invalidNamedImport = getPotentiallyInvalidImportSpecifier(namedBindings);
            var elements = namedBindings.Elements() ?? [];
            int validImports = invalidNamedImport != null ? Array.IndexOf(elements, invalidNamedImport) : elements.Length;

            return validImports < 2 && validImports > -1;
        }
        return true;
    }

    /// <summary>
    /// Tries to identify the first named import that is not really a named import, but rather
    /// just parser recovery for a situation like:
    /// <code>
    ///	import { Foo|
    ///	interface Bar {}
    /// </code>
    /// in which `Foo`, `interface`, and `Bar` are all parsed as import specifiers. The caller
    /// will also check if this token is on a separate line from the rest of the import.
    /// </summary>
    internal static Node getPotentiallyInvalidImportSpecifier(Node namedBindings)
    {
        if (namedBindings == null || namedBindings.Kind != Kind.NamedImports)
        {
            return null;
        }
        foreach (var e in namedBindings.Elements() ?? [])
        {
            if (e.PropertyName() == null && LsUtilities.IsNonContextualKeyword(ScannerUtil.StringToToken(e.Name().Text())) &&
                AstNavUtil.FindPrecedingToken(GetSourceFileOfNode(namedBindings), e.Name().Pos()).Kind != Kind.CommaToken)
            {
                return e;
            }
        }
        return null;
    }

    internal static bool isModuleSpecifierMissingOrEmpty(Node specifier)
    {
        if (NodeIsMissing(specifier))
        {
            return true;
        }
        var node = specifier;
        if (IsExternalModuleReference(node))
        {
            node = node.Expression();
        }
        if (!IsStringLiteralLike(node))
        {
            return true;
        }
        return node.Text() == "";
    }
}

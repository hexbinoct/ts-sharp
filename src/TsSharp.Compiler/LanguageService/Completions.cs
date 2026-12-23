// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// completions.go is spread over several files, in its order:
//   Completions.cs            requests, types, getCompletionsAtPosition
//   Completions.Data.cs       getCompletionData: which symbols there are at a position
//   Completions.Entries.cs    from symbols to items: insert texts, class member and object literal method snippets
//   Completions.Predicates.cs what the entries and the data depend on: contexts, containers, keywords, filters
//   Completions.Items.cs      items and lists of the protocol, resolve, import statements
//   Completions.JsDoc.cs      JSDoc tags and parameters, case clauses, the snippet printer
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
    public (CompletionResponse, Exception) ProvideCompletion(Context ctx, DocumentUri documentURI, Position LSPPosition, CompletionContext context)
    {
        var (program, file) = getProgramAndFile(documentURI);
        string triggerCharacter = context?.TriggerCharacter;
        ctx = FormatUtil.WithFormatCodeSettings(ctx, FormatOptions(), FormatOptions().NewLineCharacter);
        var positions = converters.FromLSPPositionForSourceFile(file, LSPPosition, Feature.Completion);
        if (positions.Length == 0 || !positions[0].Fidelity.IsExact())
        {
            // In a content-mapped file the cursor is outside a verbatim span, so any completion committed here
            // could not be applied to the original text. Offer nothing rather than edits at a bogus location.
            return (default, null);
        }
        file = positions[0].Script;
        int position = positions[0].Position;
        var (completionListInternal, err) = getCompletionsAtPosition(ctx, file, position, triggerCharacter, false /*includeSymbols*/);
        if (err != null)
        {
            return (default, err);
        }
        var completionList = ensureItemData(file, position, completionListInternal?.toLSP());
        if (completionList == null)
        {
            return (default, null);
        }
        if (file.SpanMap() != null)
        {
            filterContentMappedAutoImports(ctx, program, file, completionList);
        }
        return (completionList, null);
    }

    /// <summary>
    /// filterContentMappedAutoImports eagerly resolves auto-import edits for a content-mapped file and drops any
    /// completion whose import edit cannot be placed entirely within verbatim spans (it would otherwise insert
    /// an import into synthesized virtual code with no counterpart in the original file). Surviving auto-imports carry
    /// their additional edits directly so the client applies correct original-text positions on commit.
    /// </summary>
    private void filterContentMappedAutoImports(Context ctx, Compiling.Program program, SourceFile file, LspCompletionList list)
    {
        var filtered = new List<LspCompletionItem>(list.Items.Length);
        foreach (var item in list.Items)
        {
            if (item.Data?.AutoImport == null)
            {
                filtered.Add(item);
                continue;
            }
            var (edits, description, ok) = new Fix { AutoImportFix = item.Data.AutoImport }.Edits(
                ctx,
                file,
                program.Options(),
                FormatOptions(),
                converters,
                UserPreferences(),
                false /*includeSymbolNameInDescription*/);
            if (!ok)
            {
                continue;
            }
            item.AdditionalTextEdits = edits;
            item.Detail = description;
            filtered.Add(item);
        }
        list.Items = filtered.ToArray();
    }

    public (CompletionList, Exception) GetCompletionsAtPosition(Context ctx, SourceFile file, int position, string triggerCharacter, bool includeSymbols) =>
        getCompletionsAtPosition(ctx, file, position, triggerCharacter, includeSymbols);
}

/// <summary>PERF: Go has a pointer to a struct with a pointer to the item; here the pair is a value in the list.</summary>
/// <param name="Item">Go: the embedded <c>*lsproto.CompletionItem</c>.</param>
/// <param name="Symbol">non-nil for symbol completions when IncludeSymbols is set; nil otherwise</param>
public readonly record struct CompletionItem(LspCompletionItem Item, Symbol Symbol = null);

public sealed class CompletionList
{
    public bool IsIncomplete;
    public CompletionItemDefaults ItemDefaults;
    public CompletionItemApplyKinds ApplyKind;
    public List<CompletionItem> Items;

    internal LspCompletionList toLSP()
    {
        var items = Items == null || Items.Count == 0 ? [] : new LspCompletionItem[Items.Count];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = Items[i].Item;
        }
        return new LspCompletionList
        {
            IsIncomplete = IsIncomplete,
            ItemDefaults = ItemDefaults,
            ApplyKind = ApplyKind,
            Items = items,
        };
    }
}

public static partial class LanguageServiceUtil
{
    public static readonly Exception ErrNeedsAutoImports = GoErrors.New("completion list needs auto imports");

    internal static LspCompletionList ensureItemData(SourceFile file, int pos, LspCompletionList list)
    {
        if (list == null)
        {
            return null;
        }
        string fileName = null;
        int? supplementalIndex = null;
        foreach (var item in list.Items)
        {
            if (item.Data == null)
            {
                if (fileName == null)
                {
                    fileName = file.OriginalFileName().AsString();
                    supplementalIndex = supplementalFileIndex(file);
                }
                item.Data = new CompletionItemData
                {
                    FileName = fileName,
                    Position = pos,
                    SupplementalFileIndex = supplementalIndex,
                    Name = item.Label,
                };
            }
        }
        return list;
    }

    /// <summary>The index of a file among the supplemental files of its canonical file. Null for a canonical file.</summary>
    internal static int? supplementalFileIndex(SourceFile file)
    {
        var canonical = file.CanonicalSourceFile();
        if (canonical == null)
        {
            return null;
        }
        int index = Array.IndexOf(canonical.SupplementalSourceFiles() ?? [], file);
        Debug.Assert(index >= 0, "supplemental source file is not linked from its canonical source file");
        return index;
    }

    /// <summary>Null if there is no such file.</summary>
    internal static SourceFile sourceFileForSupplementalFileIndex(SourceFile file, int? index)
    {
        if (index is not { } i)
        {
            return file;
        }
        var supplemental = file.SupplementalSourceFiles() ?? [];
        return i >= 0 && i < supplemental.Length ? supplemental[i] : null;
    }
}

/// <summary>Go: <c>any</c>; one of the classes below.</summary>
internal abstract class completionData;

internal sealed class completionDataData : completionData
{
    public List<Symbol> symbols;
    public List<FixAndExport> autoImports;
    public CompletionKind completionKind;
    public bool isInSnippetScope;
    // Note that the presence of this alone doesn't mean that we need a conversion. Only do that if the completion is not an ordinary identifier.
    public Node propertyAccessToConvert;
    public bool isNewIdentifierLocation;
    public Node location;
    public KeywordCompletionFilters keywordFilters;
    public List<object> literals; // string | Number | PseudoBigInt
    public Dictionary<int, symbolOriginInfo> symbolToOriginInfoMap;
    public Dictionary<SymbolId, string> symbolToSortTextMap;
    public Symbol recommendedCompletion;
    public Node previousToken;
    public Node contextToken;
    public jsxInitializer jsxInitializer;
    public bool insideJSDocTagTypeExpression;
    public bool isTypeOnlyLocation;
    // In JSX tag name and attribute names, identifiers like "my-tag" or "aria-name" is valid identifier.
    public bool isJsxIdentifierExpected;
    public bool isRightOfOpenTag;
    public bool isRightOfDotOrQuestionDot;
    public importStatementCompletionInfo importStatementCompletion; // !!!
    public bool hasUnresolvedAutoImports; // !!!
    // flags CompletionInfoFlags // !!!
    public string[] defaultCommitCharacters;
}

internal sealed class completionDataKeyword(List<CompletionItem> keywordCompletions, bool isNewIdentifierLocation) : completionData
{
    public readonly List<CompletionItem> keywordCompletions = keywordCompletions;
    public readonly bool isNewIdentifierLocation = isNewIdentifierLocation;
}

internal sealed class completionDataJSDocTagName : completionData;

internal sealed class completionDataJSDocTag : completionData;

internal sealed class completionDataJSDocParameterName(JSDocParameterOrPropertyTag tag) : completionData
{
    public readonly JSDocParameterOrPropertyTag tag = tag;
}

internal sealed class importStatementCompletionInfo
{
    public bool isKeywordOnlyCompletion;
    public Kind keywordCompletion; // TokenKind
    public bool isNewIdentifierLocation;
    public bool isTopLevelTypeOnly;
    public bool couldBeTypeOnlyImportSpecifier;
    public Range? replacementSpan;
}

/// <summary>
/// If we're after the `=` sign but no identifier has been typed yet,
/// value will be `true` but initializer will be `nil`.
/// </summary>
internal struct jsxInitializer
{
    public bool isInitializer;
    public Node initializer;
}

internal enum KeywordCompletionFilters
{
    None, // No keywords
    All, // Every possible kewyord
    ClassElementKeywords, // Keywords inside class body
    InterfaceElementKeywords, // Keywords inside interface body
    ConstructorParameterKeywords, // Keywords at constructor parameter
    FunctionLikeBodyKeywords, // Keywords at function like body
    TypeAssertionKeywords,
    TypeKeywords,
    TypeKeyword, // Literally just `type`
    Last = TypeKeyword,
}

internal enum CompletionKind
{
    None,
    ObjectPropertyDeclaration,
    Global,
    PropertyAccess,
    MemberLike,
    String,
}

/// <summary>Go: a string type; an empty string (here: null) is no sort text.</summary>
internal static class SortText
{
    public const string LocalDeclarationPriority = "10";
    public const string LocationPriority = "11";
    public const string OptionalMember = "12";
    public const string MemberDeclaredBySpreadAssignment = "13";
    public const string SuggestedClassMembers = "14";
    public const string GlobalsOrKeywords = "15";
    public const string AutoImportSuggestions = "16";
    public const string ClassMemberSnippets = "17";
    public const string JavascriptIdentifiers = "18";
}

[Flags]
internal enum symbolOriginInfoKind
{
    ThisType = 1 << 0,
    SymbolMember = 1 << 1,
    Promise = 1 << 2,
    Nullable = 1 << 3,
    TypeOnlyAlias = 1 << 4,
    ObjectLiteralMethod = 1 << 5,
    Ignore = 1 << 6,
    ComputedPropertyName = 1 << 7,
}

/// <param name="data">Null, <see cref="symbolOriginInfoObjectLiteralMethod"/>, <see cref="symbolOriginInfoTypeOnlyAlias"/> or <see cref="symbolOriginInfoComputedPropertyName"/>.</param>
internal sealed class symbolOriginInfo(symbolOriginInfoKind kind, object data = null)
{
    // PERF: Go allocates one per property of `this`; without data they are all the same.
    public static readonly symbolOriginInfo thisType = new(symbolOriginInfoKind.ThisType);

    public readonly symbolOriginInfoKind kind = kind;
    public readonly object data = data;

    public string symbolName() => data is symbolOriginInfoComputedPropertyName name
        ? name.symbolName
        : throw new InvalidOperationException($"symbolOriginInfo: unknown data type for symbolName(): {data?.GetType()}");

    public symbolOriginInfoObjectLiteralMethod asObjectLiteralMethod() => (symbolOriginInfoObjectLiteralMethod)data;
}

internal sealed record symbolOriginInfoObjectLiteralMethod(string insertText, CompletionItemLabelDetails labelDetails, bool isSnippet);

internal sealed record symbolOriginInfoTypeOnlyAlias(Node declaration);

internal sealed record symbolOriginInfoComputedPropertyName(string symbolName);

/// <summary>
/// Special values for `CompletionInfo['source']` used to disambiguate
/// completion items with the same `name`. (Each completion item must
/// have a unique name/source combination, because those two fields
/// comprise `CompletionEntryIdentifier` in `getCompletionEntryDetails`.
///
/// When the completion item is an auto-import suggestion, the source
/// is the module specifier of the suggestion. To avoid collisions,
/// the values here should not be a module specifier we would ever
/// generate for an auto-import.
/// </summary>
internal static class completionSource
{
    /// <summary>Completions that require `this.` insertion text.</summary>
    public const string ThisProperty = "ThisProperty/";
    /// <summary>Auto-import that comes attached to a class member snippet.</summary>
    public const string ClassMemberSnippet = "ClassMemberSnippet/";
    /// <summary>A type-only import that needs to be promoted in order to be used at the completion location.</summary>
    public const string TypeOnlyAlias = "TypeOnlyAlias/";
    /// <summary>Auto-import that comes attached to an object literal method snippet.</summary>
    public const string ObjectLiteralMethodSnippet = "ObjectLiteralMethodSnippet/";
    /// <summary>Case completions for switch statements.</summary>
    public const string SwitchCases = "SwitchCases/";
    /// <summary>Completions for an object literal expression.</summary>
    public const string ObjectLiteralMemberWithComma = "ObjectLiteralMemberWithComma/";
}

internal enum globalsSearch
{
    Continue,
    Success,
    Fail,
}

public static partial class LanguageServiceUtil
{
    internal static KeywordCompletionFilters keywordFiltersFromSyntaxKind(Kind keywordCompletion) => keywordCompletion switch
    {
        Kind.TypeKeyword => KeywordCompletionFilters.TypeKeyword,
        _ => throw new InvalidOperationException($"Unknown mapping from ast.Kind `{keywordCompletion}` to KeywordCompletionFilters"),
    };

    public static ReadOnlySpan<string> CompletionTriggerCharacters => new[] { ".", "\"", "'", "`", "/", "@", "<", "#", " ", "*" };

    // DIVERGENCE: Go clones these for each list, since they are slices; nothing writes to them here.
    /// <summary>All commit characters, valid when `isNewIdentifierLocation` is false.</summary>
    internal static readonly string[] allCommitCharacters = [".", ",", ";"];

    /// <summary>Commit characters valid at expression positions where we could be inside a parameter list.</summary>
    internal static readonly string[] noCommaCommitCharacters = [".", ";"];

    internal static readonly string[] emptyCommitCharacters = [];

    internal static string DeprecateSortText(string original) => original switch
    {
        SortText.LocationPriority => "z" + SortText.LocationPriority,
        SortText.GlobalsOrKeywords => "z" + SortText.GlobalsOrKeywords,
        _ => "z" + original,
    };

    internal static string ObjectLiteralPropertySortText(string presetSortText, string symbolDisplayName) =>
        string.Concat(presetSortText, "\0", symbolDisplayName, "\0");

    internal static string SortBelow(string original) => original + "1";
}

public sealed partial class LanguageService
{
    private (CompletionList, Exception) getCompletionsAtPosition(Context ctx, SourceFile file, int position, string triggerCharacter, bool includeSymbols)
    {
        var (_, previousToken) = getRelevantTokens(position, file);
        if (triggerCharacter != null && !IsInString(file, position, previousToken) && !isValidTrigger(file, triggerCharacter, previousToken, position))
        {
            return (null, null);
        }

        if (triggerCharacter == " ")
        {
            // `isValidTrigger` ensures we are at `import |`
            if (UserPreferences().CompletionPreferences.IncludeCompletionsForImportStatements.IsTrue())
            {
                return (new CompletionList { IsIncomplete = true }, null);
            }
            return (null, null);
        }

        if (getJSDocSnippetCompletion(ctx, file, position) is { } jsDocSnippetCompletion)
        {
            return (jsDocSnippetCompletion, null);
        }

        var compilerOptions = GetProgram().Options();

        // !!! see if incomplete completion list and continue or clean

        var (checker, done) = GetProgram().GetTypeCheckerForFile(ctx, file);
        try
        {
            var stringCompletions = getStringLiteralCompletions(ctx, file, position, previousToken, checker, compilerOptions, includeSymbols);
            if (stringCompletions != null)
            {
                return (stringCompletions, null);
            }

            if (previousToken is { Kind: Kind.BreakKeyword or Kind.ContinueKeyword or Kind.Identifier } &&
                IsBreakOrContinueStatement(previousToken.Parent))
            {
                return (getLabelCompletionsAtPosition(ctx, previousToken.Parent, file, position, getOptionalReplacementSpan(previousToken, file)), null);
            }

            var preferences = UserPreferences();
            var (completionData, err) = getCompletionData(ctx, checker, file, position, preferences, false /*forItemResolve*/);
            if (err != null)
            {
                return (null, err);
            }

            switch (completionData)
            {
                case null:
                    return (null, null);
                case completionDataData data:
                {
                    var optionalReplacementSpan = getOptionalReplacementSpan(data.location, file);
                    return completionInfoFromData(ctx, checker, file, compilerOptions, data, position, optionalReplacementSpan, includeSymbols);
                }
                case completionDataKeyword data:
                {
                    var optionalReplacementSpan = getOptionalReplacementSpan(previousToken, file);
                    return (specificKeywordCompletionInfo(ctx, position, file, data.keywordCompletions, data.isNewIdentifierLocation, optionalReplacementSpan), null);
                }
                case completionDataJSDocTagName:
                {
                    // If the current position is a jsDoc tag name, only tag names should be provided for completion
                    var items = getJSDocTagNameCompletions();
                    items.AddRange(getJSDocParameterCompletions(ctx, file, position, checker, compilerOptions, preferences, true /*tagNameOnly*/));
                    return (jsDocCompletionInfo(ctx, position, file, items), null);
                }
                case completionDataJSDocTag:
                {
                    // If the current position is a jsDoc tag, only tags should be provided for completion
                    var items = getJSDocTagCompletions();
                    items.AddRange(getJSDocParameterCompletions(ctx, file, position, checker, compilerOptions, preferences, false /*tagNameOnly*/));
                    return (jsDocCompletionInfo(ctx, position, file, items), null);
                }
                case completionDataJSDocParameterName data:
                    return (jsDocCompletionInfo(ctx, position, file, getJSDocParameterNameCompletions(data.tag)), null);
                default:
                    throw new InvalidOperationException($"getCompletionData() returned unexpected type: {completionData.GetType()}");
            }
        }
        finally
        {
            done();
        }
    }
}

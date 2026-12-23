// Ported from TypeScript v7.1.2: tsc/internal/ls/completions.go (JSDoc tags and parameters, case clauses, the snippet printer)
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
    internal static bool hasDocComment(SourceFile file, int position)
    {
        var token = AstNavUtil.GetTokenAtPosition(file, position);
        return FindAncestor(token, static node => node.IsJSDoc()) != null;
    }

    /// <summary>Get the corresponding JSDocTag node if the position is in a JSDoc comment</summary>
    internal static Node getJSDocTagAtPosition(Node node, int position) =>
        FindAncestorOrQuit(node, position, static (position, n) =>
        {
            if (IsJSDocTag(n) && n.Loc.ContainsInclusive(position))
            {
                return FindAncestorResult.True;
            }
            if (n.IsJSDoc())
            {
                return FindAncestorResult.Quit;
            }
            return FindAncestorResult.False;
        });

    internal static Node tryGetTypeExpressionFromTag(Node tag)
    {
        if (isTagWithTypeExpression(tag))
        {
            var typeExpression = IsJSDocTemplateTag(tag) ? tag.AsJSDocTemplateTag().Constraint : tag.TypeExpression();
            if (typeExpression != null && typeExpression.Kind == Kind.JSDocTypeExpression)
            {
                return typeExpression;
            }
        }
        if (IsJSDocAugmentsTag(tag) || IsJSDocImplementsTag(tag))
        {
            return tag.ClassName();
        }
        return null;
    }

    internal static bool isTagWithTypeExpression(Node tag) => tag.Kind switch
    {
        Kind.JSDocParameterTag or Kind.JSDocPropertyTag or Kind.JSDocReturnTag or Kind.JSDocTypeTag or
            Kind.JSDocTypedefTag or Kind.JSDocThrowsTag or Kind.JSDocSatisfiesTag => true,
        Kind.JSDocTemplateTag => tag.AsJSDocTemplateTag().Constraint != null,
        _ => false,
    };
}

public sealed partial class LanguageService
{
    private CompletionList jsDocCompletionInfo(Context ctx, int position, SourceFile file, List<CompletionItem> items)
    {
        var itemDefaults = setItemDefaults(ctx, position, file, items, getDefaultCommitCharacters(false /*isNewIdentifierLocation*/), null /*optionalReplacementSpan*/);
        return new CompletionList
        {
            IsIncomplete = false,
            ItemDefaults = itemDefaults,
            Items = items,
        };
    }
}

public static partial class LanguageServiceUtil
{
    internal static ReadOnlySpan<string> jsDocTagNames => new[]
    {
        "abstract",
        "access",
        "alias",
        "argument",
        "async",
        "augments",
        "author",
        "borrows",
        "callback",
        "class",
        "classdesc",
        "constant",
        "constructor",
        "constructs",
        "copyright",
        "default",
        "deprecated",
        "description",
        "emits",
        "enum",
        "event",
        "example",
        "exports",
        "extends",
        "external",
        "field",
        "file",
        "fileoverview",
        "fires",
        "function",
        "generator",
        "global",
        "hideconstructor",
        "host",
        "ignore",
        "implements",
        "import",
        "inheritdoc",
        "inner",
        "instance",
        "interface",
        "kind",
        "lends",
        "license",
        "link",
        "linkcode",
        "linkplain",
        "listens",
        "member",
        "memberof",
        "method",
        "mixes",
        "module",
        "name",
        "namespace",
        "overload",
        "override",
        "package",
        "param",
        "private",
        "prop",
        "property",
        "protected",
        "public",
        "readonly",
        "requires",
        "returns",
        "satisfies",
        "see",
        "since",
        "static",
        "summary",
        "template",
        "this",
        "throws",
        "todo",
        "tutorial",
        "type",
        "typedef",
        "var",
        "variation",
        "version",
        "virtual",
        "yields",
    };

    // PERF: Go caches the items and copies them for each list.
    internal static List<CompletionItem> getJSDocTagItems(string prefix)
    {
        var tagNames = jsDocTagNames;
        var items = new List<CompletionItem>(tagNames.Length);
        foreach (string tagName in tagNames)
        {
            items.Add(new CompletionItem(new LspCompletionItem
            {
                Label = prefix + tagName,
                Kind = CompletionItemKind.Keyword,
                SortText = SortText.LocationPriority,
            }));
        }
        return items;
    }

    internal static List<CompletionItem> getJSDocTagNameCompletions() => getJSDocTagItems("");

    internal static List<CompletionItem> getJSDocTagCompletions() => getJSDocTagItems("@");

    internal static List<CompletionItem> getJSDocParameterCompletions(
        Context ctx,
        SourceFile file,
        int position,
        Checker typeChecker,
        CompilerOptions options,
        UserPreferences preferences,
        bool tagNameOnly)
    {
        List<CompletionItem> items = [];
        var currentToken = AstNavUtil.GetTokenAtPosition(file, position);
        if (!IsJSDocTag(currentToken) && !currentToken.IsJSDoc())
        {
            return items;
        }
        var jsDoc = currentToken.IsJSDoc() ? currentToken : currentToken.Parent;
        if (!jsDoc.IsJSDoc())
        {
            return items;
        }
        var fun = jsDoc.Parent;
        if (!IsFunctionLike(fun))
        {
            return items;
        }

        bool isJS = IsSourceFileJS(file);
        // isSnippet := clientSupportsItemSnippet(clientOptions)
        bool isSnippet = false; // !!! need snippet printer
        int paramTagCount = 0;
        foreach (var tag in jsDoc.AsJSDoc().Tags?.Nodes ?? [])
        {
            if (IsJSDocParameterTag(tag) &&
                AstNavUtil.GetStartOfNode(tag, file, false /*includeJSDoc*/) < position &&
                IsIdentifier(tag.Name()))
            {
                paramTagCount++;
            }
        }
        int paramIndex = -1;
        EmitContext emitContext = null;
        foreach (var param in fun.Parameters() ?? [])
        {
            paramIndex++;
            if (paramIndex < paramTagCount)
            {
                // This parameter is already annotated.
                continue;
            }
            string displayText;
            string snippetText = "";
            if (IsIdentifier(param.Name())) // Named parameter
            {
                int tabstopCounter = 1;
                string paramName = param.Name().Text();
                displayText = getJSDocParamAnnotation(
                    ref emitContext,
                    paramName,
                    param.Initializer(),
                    param.AsParameterDeclaration().DotDotDotToken,
                    isJS,
                    false /*isObject*/,
                    false /*isSnippet*/,
                    typeChecker,
                    options,
                    preferences,
                    ref tabstopCounter);
                if (isSnippet)
                {
                    snippetText = getJSDocParamAnnotation(
                        ref emitContext,
                        paramName,
                        param.Initializer(),
                        param.AsParameterDeclaration().DotDotDotToken,
                        isJS,
                        false /*isObject*/,
                        true /*isSnippet*/,
                        typeChecker,
                        options,
                        preferences,
                        ref tabstopCounter);
                }
                if (tagNameOnly) // Remove `@`
                {
                    displayText = displayText[1..];
                    if (snippetText != "")
                    {
                        snippetText = snippetText[1..];
                    }
                }
            }
            else if (paramIndex == paramTagCount)
            {
                // Destructuring parameter; do it positionally
                string paramPath = $"param{paramIndex}";
                var displayTextResult = generateJSDocParamTagsForDestructuring(
                    ref emitContext,
                    paramPath,
                    param.Name(),
                    param.Initializer(),
                    param.AsParameterDeclaration().DotDotDotToken,
                    isJS,
                    false /*isSnippet*/,
                    typeChecker,
                    options,
                    preferences);
                if (isSnippet)
                {
                    var snippetTextResult = generateJSDocParamTagsForDestructuring(
                        ref emitContext,
                        paramPath,
                        param.Name(),
                        param.Initializer(),
                        param.AsParameterDeclaration().DotDotDotToken,
                        isJS,
                        true /*isSnippet*/,
                        typeChecker,
                        options,
                        preferences);
                    snippetText = string.Join(options.NewLine.GetNewLineCharacter() + "* ", snippetTextResult);
                }
                displayText = string.Join(options.NewLine.GetNewLineCharacter() + "* ", displayTextResult);
                if (tagNameOnly) // Remove `@`
                {
                    displayText = displayText.StartsWith('@') ? displayText[1..] : displayText;
                    snippetText = snippetText.StartsWith('@') ? snippetText[1..] : snippetText;
                }
            }
            else
            {
                continue;
            }
            items.Add(new CompletionItem(new LspCompletionItem
            {
                Label = displayText,
                Kind = CompletionItemKind.Variable,
                SortText = SortText.LocationPriority,
                InsertText = nullIfEmpty(snippetText),
                InsertTextFormat = isSnippet ? InsertTextFormat.Snippet : null,
            }));
        }
        return items;
    }

    internal static string getJSDocParamAnnotation(
        ref EmitContext emitContext,
        string paramName,
        Node initializer,
        Node dotDotDotToken,
        bool isJS,
        bool isObject,
        bool isSnippet,
        Checker typeChecker,
        CompilerOptions options,
        UserPreferences preferences,
        ref int tabstopCounter)
    {
        if (initializer != null)
        {
            paramName = getJSDocParamNameWithInitializer(paramName, initializer);
        }
        if (isSnippet)
        {
            paramName = escapeSnippetText(paramName);
        }
        if (isJS)
        {
            string t = "*";
            if (isObject)
            {
                Debug.Assert(dotDotDotToken == null, "Cannot annotate a rest parameter with type 'object'.");
                t = "object";
            }
            else
            {
                if (initializer != null)
                {
                    var inferredType = typeChecker.GetTypeAtLocation(initializer.Parent);
                    if ((inferredType.Flags() & (TypeFlags.Any | TypeFlags.Void)) == 0)
                    {
                        var file = GetSourceFileOfNode(initializer);
                        var quotePreference = LsUtilities.GetQuotePreference(file, preferences);
                        var builderFlags = quotePreference == QuotePreference.Single
                            ? Flags.UseSingleQuotesForStringLiteralType
                            : Flags.None;
                        var typeNode = typeChecker.TypeToTypeNode(
                            inferredType,
                            FindAncestor(initializer, IsFunctionLike),
                            builderFlags,
                            null /*idToSymbol*/);
                        if (typeNode != null)
                        {
                            emitContext ??= PrinterUtil.NewEmitContext();
                            // !!! snippet p
                            var p = PrinterUtil.NewPrinter(new PrinterOptions
                            {
                                RemoveComments = true,
                                // !!!
                                // Module: options.Module,
                                // ModuleResolution: options.ModuleResolution,
                                // Target: options.Target,
                            }, default, emitContext);
                            emitContext.SetEmitFlags(typeNode, EmitFlags.EFSingleLine);
                            string typeText = p.Emit(typeNode, file);
                            if (isSafeInJSDocTag(typeText))
                            {
                                t = typeText;
                            }
                        }
                    }
                }
                if (isSnippet && t == "*")
                {
                    int tabstop = tabstopCounter;
                    tabstopCounter++;
                    t = $"${{{tabstop}:{t}}}";
                }
            }
            string dotDotDot = !isObject && dotDotDotToken != null ? "..." : "";
            string description = "";
            if (isSnippet)
            {
                int tabstop = tabstopCounter;
                tabstopCounter++;
                description = $"${{{tabstop}}}";
            }
            return $"@param {{{dotDotDot}{t}}} {paramName} {description}";
        }
        else
        {
            string description = "";
            if (isSnippet)
            {
                int tabstop = tabstopCounter;
                tabstopCounter++;
                description = $"${{{tabstop}}}";
            }
            return $"@param {paramName} {description}";
        }
    }

    /// <summary>
    /// isSafeInJSDocTag reports whether text can be written into a single-line
    /// JSDoc tag without ending the comment or breaking the line.
    /// </summary>
    internal static bool isSafeInJSDocTag(string text) =>
        !text.Contains("*/", StringComparison.Ordinal) && !StringUtil.ContainsLineBreak(text);

    internal static string getJSDocParamNameWithInitializer(string paramName, Node initializer)
    {
        string initializerText = ScannerUtil.GetTextOfNode(initializer).Trim();
        // UTF16: the limit is in UTF-8 bytes, as in Go.
        if (!isSafeInJSDocTag(initializerText) || Encoding.UTF8.GetByteCount(initializerText) > 80)
        {
            return $"[{paramName}]";
        }
        return $"[{paramName}={initializerText}]";
    }

    internal static List<string> generateJSDocParamTagsForDestructuring(
        ref EmitContext emitContext,
        string path,
        Node pattern,
        Node initializer,
        Node dotDotDotToken,
        bool isJS,
        bool isSnippet,
        Checker typeChecker,
        CompilerOptions options,
        UserPreferences preferences)
    {
        int tabstopCounter = 1;
        if (!isJS)
        {
            return
            [
                getJSDocParamAnnotation(
                    ref emitContext,
                    path,
                    initializer,
                    dotDotDotToken,
                    isJS,
                    false /*isObject*/,
                    isSnippet,
                    typeChecker,
                    options,
                    preferences,
                    ref tabstopCounter),
            ];
        }
        return jsDocParamPatternWorker(
            ref emitContext,
            path,
            pattern,
            initializer,
            dotDotDotToken,
            isJS,
            isSnippet,
            typeChecker,
            options,
            preferences,
            ref tabstopCounter);
    }

    internal static List<string> jsDocParamPatternWorker(
        ref EmitContext emitContext,
        string path,
        Node pattern,
        Node initializer,
        Node dotDotDotToken,
        bool isJS,
        bool isSnippet,
        Checker typeChecker,
        CompilerOptions options,
        UserPreferences preferences,
        ref int counter)
    {
        if (IsObjectBindingPattern(pattern) && dotDotDotToken == null)
        {
            int childCounter = counter;
            string rootParam = getJSDocParamAnnotation(
                ref emitContext,
                path,
                initializer,
                dotDotDotToken,
                isJS,
                true /*isObject*/,
                isSnippet,
                typeChecker,
                options,
                preferences,
                ref childCounter);
            List<string> tags = [rootParam];
            foreach (var element in pattern.Elements() ?? [])
            {
                var elementTags = jsDocParamElementWorker(
                    ref emitContext,
                    path,
                    element,
                    initializer,
                    dotDotDotToken,
                    isJS,
                    isSnippet,
                    typeChecker,
                    options,
                    preferences,
                    ref childCounter);
                if (elementTags == null || elementTags.Count == 0)
                {
                    tags.Clear();
                    break;
                }
                tags.AddRange(elementTags);
            }
            if (tags.Count > 1)
            {
                counter = childCounter;
                return tags;
            }
        }
        return
        [
            getJSDocParamAnnotation(
                ref emitContext,
                path,
                initializer,
                dotDotDotToken,
                isJS,
                false /*isObject*/,
                isSnippet,
                typeChecker,
                options,
                preferences,
                ref counter),
        ];
    }

    /// <summary>
    /// Assumes binding element is inside object binding pattern.
    /// We can't deeply annotate an array binding pattern.
    /// </summary>
    internal static List<string> jsDocParamElementWorker(
        ref EmitContext emitContext,
        string path,
        Node element,
        Node initializer,
        Node dotDotDotToken,
        bool isJS,
        bool isSnippet,
        Checker typeChecker,
        CompilerOptions options,
        UserPreferences preferences,
        ref int counter)
    {
        if (IsIdentifier(element.Name())) // `{ b }` or `{ b: newB }`
        {
            string propertyName = element.PropertyName() != null
                ? TryGetTextOfPropertyName(element.PropertyName()).value
                : element.Name().Text();
            if (propertyName is null or "" || !isSafeInJSDocTag(propertyName))
            {
                return null;
            }
            string paramName = $"{path}.{propertyName}";
            return
            [
                getJSDocParamAnnotation(
                    ref emitContext,
                    paramName,
                    element.Initializer(),
                    element.AsBindingElement().DotDotDotToken,
                    isJS,
                    false /*isObject*/,
                    isSnippet,
                    typeChecker,
                    options,
                    preferences,
                    ref counter),
            ];
        }
        else if (element.PropertyName() != null) // `{ b: {...} }` or `{ b: [...] }`
        {
            string propertyName = TryGetTextOfPropertyName(element.PropertyName()).value;
            if (propertyName is null or "" || !isSafeInJSDocTag(propertyName))
            {
                return null;
            }
            return jsDocParamPatternWorker(
                ref emitContext,
                $"{path}.{propertyName}",
                element.Name(),
                element.Initializer(),
                element.AsBindingElement().DotDotDotToken,
                isJS,
                isSnippet,
                typeChecker,
                options,
                preferences,
                ref counter);
        }
        return null;
    }

    internal static List<CompletionItem> getJSDocParameterNameCompletions(JSDocParameterOrPropertyTag tag)
    {
        List<CompletionItem> items = [];
        if (!IsIdentifier(tag.Name()))
        {
            return items;
        }
        string nameThusFar = tag.Name().Text();
        var jsDoc = tag.Parent;
        var fn = jsDoc.Parent;
        if (!IsFunctionLike(fn))
        {
            return items;
        }

        var tags = jsDoc.AsJSDoc().Tags?.Nodes ?? [];

        foreach (var param in fn.Parameters() ?? [])
        {
            if (!IsIdentifier(param.Name()))
            {
                continue;
            }

            string name = param.Name().Text();
            if (CoreUtil.Some<Node, (Node tag, string name)>(tags, (tag, name), static (s, t) =>
                    t != s.tag &&
                    IsJSDocParameterTag(t) &&
                    IsIdentifier(t.Name()) &&
                    t.Name().Text() == s.name) ||
                nameThusFar != "" && !name.StartsWith(nameThusFar, StringComparison.Ordinal))
            {
                continue;
            }

            items.Add(new CompletionItem(new LspCompletionItem
            {
                Label = name,
                Kind = CompletionItemKind.Variable,
                SortText = SortText.LocationPriority,
            }));
        }
        return items;
    }
}

public sealed partial class LanguageService
{
    private (LspCompletionItem, Exception) getExhaustiveCaseSnippets(Context ctx, CaseBlock caseBlock, SourceFile file, int position, Compiling.Program program, Checker c)
    {
        var clauses = caseBlock.Clauses.Nodes;
        var switchType = c.GetTypeAtLocation(caseBlock.Parent.Expression());
        if (switchType == null || !switchType.IsUnion() || !CoreUtil.Every<Type>(switchType.Types(), isLiteral))
        {
            return (null, null);
        }

        // Collect constant values in existing clauses.
        var tracker = new caseClauseTracker(c, clauses);
        var quotePreference = LsUtilities.GetQuotePreference(file, UserPreferences());
        // Tolerate a nil import adder in untitled files.
        var (importAdder, err) = createImportAdder(ctx, c, file);
        if (err != null)
        {
            return (null, err);
        }

        List<Node> elements = [];
        var factory = NewNodeFactory(new NodeFactoryHooks());
        var stringTokenFlags = quotePreference == QuotePreference.Single ? TokenFlags.SingleQuote : TokenFlags.None;
        foreach (var t in switchType.Types())
        {
            // Enums
            if (t.IsEnumLiteral())
            {
                Debug.Assert(t.Symbol() != null, "An enum member type should have a symbol");
                Debug.Assert(t.Symbol().Parent() != null, "An enum member type should have a parent symbol (the enum symbol)");
                // Filter existing enums by their values
                object enumValue = null;
                if (t.Symbol().ValueDeclaration() != null)
                {
                    enumValue = c.GetConstantValue(t.Symbol().ValueDeclaration());
                }
                if (enumValue != null)
                {
                    if (tracker.hasValue(enumValue))
                    {
                        continue;
                    }
                    tracker.addValue(enumValue);
                }
                var typeNode = AutoImportUtil.TypeToAutoImportableTypeNode(c, importAdder, t, caseBlock);
                if (typeNode == null)
                {
                    return (null, null);
                }
                var expr = typeNodeToExpression(typeNode, quotePreference, factory);
                if (expr == null)
                {
                    return (null, null);
                }
                elements.Add(expr);
            }
            else if (t.AsLiteralType().Value() is var value && !tracker.hasValue(value)) // Literals
            {
                switch (value)
                {
                    case PseudoBigInt v:
                        if (v.Negative)
                        {
                            v = v with { Negative = false };
                            elements.Add(factory.NewPrefixUnaryExpression(Kind.MinusToken, factory.NewBigIntLiteral(v.ToString() + "n", TokenFlags.None)));
                        }
                        else
                        {
                            elements.Add(factory.NewBigIntLiteral(v.ToString() + "n", TokenFlags.None));
                        }
                        break;
                    case Number v:
                        if (v < 0)
                        {
                            elements.Add(factory.NewPrefixUnaryExpression(Kind.MinusToken, factory.NewNumericLiteral(v.Abs().ToString(), TokenFlags.None)));
                        }
                        else
                        {
                            elements.Add(factory.NewNumericLiteral(v.ToString(), TokenFlags.None));
                        }
                        break;
                    case string v:
                        elements.Add(factory.NewStringLiteral(v, stringTokenFlags));
                        break;
                }
            }
        }
        if (elements.Count == 0)
        {
            return (null, null);
        }

        string newLineChar = FormatOptions().NewLineCharacter;
        var printer = createSnippetPrinter(new PrinterOptions
        {
            RemoveComments = true,
            NewLine = CoreUtil.GetNewLineKind(newLineChar),
        }, null /*emitContext*/, true /*escapeText*/);
        bool supportsSnippet = clientSupportsItemSnippet(ctx);
        string firstClause = null;
        var insertText = new StringBuilder();
        for (int i = 0; i < elements.Count; i++)
        {
            var clause = factory.NewCaseClause(elements[i], factory.NewNodeList([]));
            firstClause ??= printer.printUnescapedNode(clause);
            if (i > 0)
            {
                insertText.Append(newLineChar);
            }
            if (supportsSnippet)
            {
                insertText.Append(printer.printAndFormatNode(ctx, clause, file)).Append('$').Append(i + 1);
            }
            else
            {
                insertText.Append(printer.printUnescapedNode(clause));
            }
        }

        string name = firstClause + " ...";

        TextEdit[] additionalTextEdits = null;
        if (importAdder != null)
        {
            var edits = importAdder.Edits();
            if (edits is { Length: > 0 })
            {
                additionalTextEdits = edits;
            }
        }

        return (new LspCompletionItem
        {
            Label = name,
            Kind = CompletionItemKind.Snippet,
            SortText = SortText.GlobalsOrKeywords,
            InsertText = nullIfEmpty(insertText.ToString()),
            AdditionalTextEdits = additionalTextEdits,
            InsertTextFormat = supportsSnippet ? InsertTextFormat.Snippet : null,
            Data = new CompletionItemData
            {
                FileName = file.OriginalFileName().AsString(),
                Position = position,
                SupplementalFileIndex = supplementalFileIndex(file),
                Name = name,
                Source = completionSource.SwitchCases,
            },
        }, null);
    }
}

public static partial class LanguageServiceUtil
{
    internal static Node typeNodeToExpression(Node typeNode, QuotePreference quotePreference, NodeFactory factory)
    {
        switch (typeNode.Kind)
        {
            case Kind.TypeReference:
                return entityNameToExpression(typeNode.AsTypeReferenceNode().TypeName, factory);
            case Kind.IndexedAccessType:
            {
                var objectExpression = typeNodeToExpression(typeNode.AsIndexedAccessTypeNode().ObjectType, quotePreference, factory);
                var indexExpression = typeNodeToExpression(typeNode.AsIndexedAccessTypeNode().IndexType, quotePreference, factory);
                if (objectExpression != null && indexExpression != null)
                {
                    return factory.NewElementAccessExpression(objectExpression, null /*questionDotToken*/, indexExpression, NodeFlags.None);
                }
                return null;
            }
            case Kind.LiteralType:
                var literal = typeNode.AsLiteralTypeNode().Literal;
                return literal.Kind switch
                {
                    Kind.StringLiteral => factory.NewStringLiteral(literal.Text(), quotePreference == QuotePreference.Single ? TokenFlags.SingleQuote : TokenFlags.None),
                    Kind.NumericLiteral => factory.NewNumericLiteral(literal.Text(), literal.AsNumericLiteral().TokenFlags),
                    _ => null,
                };
            case Kind.ParenthesizedType:
                var expr = typeNodeToExpression(typeNode.AsParenthesizedTypeNode().Type, quotePreference, factory);
                if (expr == null)
                {
                    return null;
                }
                if (IsIdentifier(expr))
                {
                    return expr;
                }
                return factory.NewParenthesizedExpression(expr);
            case Kind.TypeQuery:
                return entityNameToExpression(typeNode.AsTypeQueryNode().ExprName, factory);
            case Kind.ImportType:
                Debug.Fail("We should not get an import type after calling 'typeToAutoImportableTypeNode'.");
                return null;
        }
        return null;
    }

    internal static Node entityNameToExpression(Node entityName, NodeFactory factory)
    {
        if (IsIdentifier(entityName))
        {
            return entityName;
        }
        return factory.NewPropertyAccessExpression(
            entityNameToExpression(entityName.AsQualifiedName().Left, factory),
            null /*questionDotToken*/,
            entityName.AsQualifiedName().Right,
            NodeFlags.None);
    }

    /// <summary>
    /// createSnippetPrinter creates a printer whose output is snippet-escaped when
    /// escapeText is set. Tab stops from snippet elements are written either way.
    /// </summary>
    internal static snippetPrinter createSnippetPrinter(PrinterOptions options, EmitContext emitContext, bool escapeText)
    {
        emitContext ??= PrinterUtil.NewEmitContext();
        var baseWriter = PrinterUtil.NewChangeTrackerWriter(options.NewLine.GetNewLineCharacter(), -1);
        var printer = PrinterUtil.NewPrinter(options, baseWriter.GetPrintHandlers(), emitContext);
        var writer = new snippetEmitTextWriter(baseWriter, escapeText);
        return new snippetPrinter(baseWriter, emitContext, printer, writer, emitContext.Factory);
    }
}

internal sealed class snippetPrinter(ChangeTrackerWriter baseWriter, EmitContext emitContext, Printer printer, snippetEmitTextWriter writer, NodeFactory factory)
{
    public readonly EmitContext emitContext = emitContext;
    public readonly NodeFactory factory = factory;

    /// <summary>Snippet-escaping version of `printer.printNode`.</summary>
    public string printNode(Node node)
    {
        string unescaped = printUnescapedNode(node);
        if (writer.escapes.Count > 0)
        {
            return CoreUtil.ApplyBulkEdits(unescaped, CollectionsMarshal.AsSpan(writer.escapes));
        }
        return unescaped;
    }

    public string printUnescapedNode(Node node)
    {
        writer.escapes.Clear();
        writer.Clear();
        printer.Write(node, null /*sourceFile*/, writer, null /*sourceMapGenerator*/);
        return writer.String();
    }

    public string printAndFormatNode(Context ctx, Node node, SourceFile sourceFile) =>
        printAndFormatNodeWithSettings(ctx, node, sourceFile, FormatUtil.GetFormatCodeSettingsFromContext(ctx));

    public string printAndFormatNodeWithSettings(Context ctx, Node node, SourceFile sourceFile, FormatCodeSettings formatOptions)
    {
        string text = printUnescapedNode(node);
        var nodeWithPos = baseWriter.AssignPositionsToNode(node, factory);
        var syntheticFile = PrinterUtil.CreateSyntheticSourceFile(factory, text, sourceFile.ParseOptions());
        ctx = FormatUtil.WithFormatCodeSettings(ctx, formatOptions, formatOptions.NewLineCharacter);
        var changes = FormatUtil.FormatNodeGivenIndentation(
            ctx,
            nodeWithPos,
            syntheticFile,
            sourceFile.LanguageVariant,
            0 /*initialIndentation*/,
            0 /*delta*/) ?? [];

        if (writer.escapes.Count > 0)
        {
            changes.AddRange(writer.escapes);
            GoSort.SortFunc(CollectionsMarshal.AsSpan(changes), static (a, b) => CoreUtil.CompareTextRanges(a.TextRange, b.TextRange));
        }

        return CoreUtil.ApplyBulkEdits(syntheticFile.Text(), CollectionsMarshal.AsSpan(changes));
    }
}

/// <summary>
/// Override base writer methods to perform snippet escaping.
/// Go embeds the base writer; the members that it does not override are forwarded here.
/// </summary>
internal sealed class snippetEmitTextWriter(ChangeTrackerWriter baseWriter, bool escapeText) : EmitTextWriter, IGrowableWriter
{
    public readonly List<TextChange> escapes = [];

    public void Write(ReadOnlySpan<char> s)
    {
        int start = GetTextPos();
        baseWriter.Write(s);
        escapingWrite(s, start);
    }

    public void WriteComment(ReadOnlySpan<char> text)
    {
        int start = GetTextPos();
        baseWriter.WriteComment(text);
        escapingWrite(text, start);
    }

    public void WriteStringLiteral(ReadOnlySpan<char> text)
    {
        int start = GetTextPos();
        baseWriter.WriteStringLiteral(text);
        escapingWrite(text, start);
    }

    public void WriteParameter(ReadOnlySpan<char> text)
    {
        int start = GetTextPos();
        baseWriter.WriteParameter(text);
        escapingWrite(text, start);
    }

    public void WriteProperty(ReadOnlySpan<char> text)
    {
        int start = GetTextPos();
        baseWriter.WriteProperty(text);
        escapingWrite(text, start);
    }

    public void WriteSymbol(ReadOnlySpan<char> text, Symbol symbol)
    {
        int start = GetTextPos();
        baseWriter.WriteSymbol(text, symbol);
        escapingWrite(text, start);
    }

    /// <summary>
    /// The formatter/scanner will have issues with snippet-escaped text,
    /// so instead of writing the escaped text directly to the writer,
    /// generate a set of changes that can be applied to the unescaped text
    /// to escape it post-formatting.
    /// </summary>
    private void escapingWrite(ReadOnlySpan<char> s, int start)
    {
        if (escapeText && s.ContainsAny('\\', '$'))
        {
            escapes.Add(new TextChange(new TextRange(start, GetTextPos()), escapeSnippetText(s.ToString())));
        }
    }

    public void Grow(int n) => baseWriter.Grow(n);
    public void WriteTrailingSemicolon(ReadOnlySpan<char> text) => baseWriter.WriteTrailingSemicolon(text);
    public void WriteKeyword(ReadOnlySpan<char> text) => baseWriter.WriteKeyword(text);
    public void WriteOperator(ReadOnlySpan<char> text) => baseWriter.WriteOperator(text);
    public void WritePunctuation(ReadOnlySpan<char> text) => baseWriter.WritePunctuation(text);
    public void WriteSpace(ReadOnlySpan<char> text) => baseWriter.WriteSpace(text);
    public void WriteLine() => baseWriter.WriteLine();
    public void WriteLineForce(bool force) => baseWriter.WriteLineForce(force);
    public void IncreaseIndent() => baseWriter.IncreaseIndent();
    public void DecreaseIndent() => baseWriter.DecreaseIndent();
    public void Clear() => baseWriter.Clear();
    public string String() => baseWriter.String();
    public void RawWrite(ReadOnlySpan<char> s) => baseWriter.RawWrite(s);
    public void WriteLiteral(ReadOnlySpan<char> s) => baseWriter.WriteLiteral(s);
    public int GetTextPos() => baseWriter.GetTextPos();
    public int GetLine() => baseWriter.GetLine();
    public int GetColumn() => baseWriter.GetColumn();
    public int GetIndent() => baseWriter.GetIndent();
    public bool IsAtStartOfLine() => baseWriter.IsAtStartOfLine();
    public bool HasTrailingComment() => baseWriter.HasTrailingComment();
    public bool HasTrailingWhitespace() => baseWriter.HasTrailingWhitespace();
}

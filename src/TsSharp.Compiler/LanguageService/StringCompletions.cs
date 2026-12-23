// Ported from TypeScript v7.1.2: tsc/internal/ls/string_completions.go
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
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.JsNum;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.PackageJsonParsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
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


internal sealed class completionsFromTypes(List<Type> types, bool isNewIdentifier)
{
    public readonly List<Type> types = types;
    public readonly bool isNewIdentifier = isNewIdentifier;
}

internal sealed class completionsFromProperties(List<Symbol> symbols, bool hasIndexSignature)
{
    public readonly List<Symbol> symbols = symbols;
    public readonly bool hasIndexSignature = hasIndexSignature;
}

internal readonly record struct pathCompletion(string name, ScriptElementKind kind, string extension);

internal sealed class pathCompletions(List<pathCompletion> entries, Range? replacementSpan)
{
    public readonly List<pathCompletion> entries = entries;
    public readonly Range? replacementSpan = replacementSpan;
}

/// <summary>At most one is set. All may be null: there is a place for completions then, but there are none.</summary>
internal sealed class stringLiteralCompletions
{
    public completionsFromTypes fromTypes;
    public completionsFromProperties fromProperties;
    public pathCompletions fromPaths;
}

public sealed partial class LanguageService
{
    private CompletionList getStringLiteralCompletions(
        Context ctx,
        SourceFile file,
        int position,
        Node contextToken,
        Checker checker,
        CompilerOptions compilerOptions,
        bool includeSymbols)
    {
        if (isInReferenceComment(file, position))
        {
            var completion = getTripleSlashReferenceCompletions(file, position, GetProgram());
            return convertPathCompletions(ctx, completion, null, file, position);
        }
        if (IsInString(file, position, contextToken))
        {
            if (contextToken == null || !IsStringLiteralLike(contextToken))
            {
                return null;
            }
            var entries = getStringLiteralCompletionEntries(file, contextToken, position, checker);
            return convertStringLiteralCompletions(ctx, entries, contextToken, file, position, checker, compilerOptions, includeSymbols);
        }
        return null;
    }

    private CompletionList convertStringLiteralCompletions(
        Context ctx,
        stringLiteralCompletions completion,
        Node contextToken,
        SourceFile file,
        int position,
        Checker typeChecker,
        CompilerOptions options,
        bool includeSymbols)
    {
        if (completion == null)
        {
            return null;
        }

        if (completion.fromPaths != null)
        {
            return convertPathCompletions(ctx, completion.fromPaths, contextToken, file, position);
        }
        if (completion.fromProperties is { } fromProperties)
        {
            var data = new completionDataData
            {
                symbols = fromProperties.symbols,
                completionKind = CompletionKind.String,
                isNewIdentifierLocation = fromProperties.hasIndexSignature,
                location = file,
                contextToken = contextToken,
            };
            var (_, items, err) = getCompletionEntriesFromSymbols(
                ctx,
                typeChecker,
                data,
                contextToken /*replacementToken*/,
                position,
                file,
                options,
                includeSymbols /*includeSymbols*/);
            if (err != null)
            {
                throw new InvalidOperationException(err.Message, err);
            }
            var itemDefaults = setItemDefaults(
                ctx,
                position,
                file,
                items,
                getDefaultCommitCharacters(fromProperties.hasIndexSignature),
                createRangeFromStringLiteralLikeContent(file, contextToken, position));
            return new CompletionList
            {
                IsIncomplete = false,
                ItemDefaults = itemDefaults,
                Items = items,
            };
        }
        if (completion.fromTypes is { } fromTypes)
        {
            var quoteChar = LsUtilities.QuoteCharOfLiteral(contextToken);
            bool isJsxAttribute = IsJsxAttribute(contextToken.Parent);
            // PERF: Go computes the span for each item.
            var contextReplacementSpan = getReplacementRangeForContextToken(file, contextToken, position);
            var items = new List<CompletionItem>(fromTypes.types.Count);
            foreach (var t in fromTypes.types)
            {
                string value = (string)t.AsLiteralType().Value();
                string name;
                string insertText = "";
                string filterText = "";
                var replacementSpan = contextReplacementSpan;
                if (!isJsxAttribute)
                {
                    name = LsUtilities.EscapeString(value, quoteChar);
                }
                else
                {
                    name = mapLoneSurrogates(value, static s => s);
                    if (!jsxAttributeStringCanContain(value, (char)quoteChar))
                    {
                        // JSX attribute strings have no escape sequences, so replace the
                        // string with an expression container holding the value.
                        if (IsUnterminatedLiteral(contextToken))
                        {
                            continue;
                        }
                        var (lspRange, fidelity) = createLspRangeFromNode(contextToken, file);
                        if (!fidelity.IsExact())
                        {
                            continue;
                        }
                        replacementSpan = lspRange;
                        insertText = jsxExpressionContainerText(file, UserPreferences(), value);
                        filterText = (char)quoteChar + name;
                    }
                }
                items.Add(new CompletionItem(createLSPCompletionItem(
                    ctx,
                    name,
                    insertText,
                    filterText,
                    SortText.LocationPriority,
                    ScriptElementKind.String,
                    ScriptElementKindModifier.None,
                    replacementSpan,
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
            var itemDefaults = setItemDefaults(
                ctx,
                position,
                file,
                items,
                getDefaultCommitCharacters(fromTypes.isNewIdentifier),
                null /*optionalReplacementSpan*/);
            return new CompletionList
            {
                IsIncomplete = false,
                ItemDefaults = itemDefaults,
                Items = items,
            };
        }
        return null;
    }
}

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// JSX attribute strings have no escape sequences and their character references
    /// are decoded only during emit, so values containing the quote character, a
    /// possible character reference, or a lone surrogate must be written as an
    /// expression instead.
    /// </summary>
    internal static bool jsxAttributeStringCanContain(string value, char quoteChar)
    {
        if (value.Contains(quoteChar))
        {
            return false;
        }
        int amp = value.IndexOf('&');
        if (amp >= 0 && value.IndexOf(';', amp) >= 0)
        {
            return false;
        }
        for (int i = 0; i < value.Length; i++)
        {
            if (!char.IsSurrogate(value[i]))
            {
                continue;
            }
            // UTF16: a lone surrogate, which Go meets as such or as invalid UTF-8.
            if (i + 1 == value.Length || !char.IsSurrogatePair(value[i], value[i + 1]))
            {
                return false;
            }
            i++;
        }
        return true;
    }

    internal static string jsxExpressionContainerText(SourceFile file, UserPreferences preferences, string value) =>
        "{" + LsUtilities.QuoteString(value, LsUtilities.GetQuotePreference(file, preferences).GetQuoteChar()) + "}";

    internal static string jsxAttributeInitializerText(SourceFile file, UserPreferences preferences, string value)
    {
        char quoteChar = LsUtilities.GetQuotePreference(file, preferences) == QuotePreference.Single ? '\'' : '"';
        foreach (char q in (ReadOnlySpan<char>)[quoteChar, quoteChar == '"' ? '\'' : '"'])
        {
            if (jsxAttributeStringCanContain(value, q))
            {
                return q + value + q;
            }
        }
        return jsxExpressionContainerText(file, preferences, value);
    }
}

public sealed partial class LanguageService
{
    private CompletionList convertPathCompletions(Context ctx, pathCompletions completion, Node contextToken, SourceFile file, int position)
    {
        if (completion == null)
        {
            return null;
        }
        bool isNewIdentifierLocation = true; // The user may type in a path that doesn't yet exist, creating a "new identifier" with respect to the collection of identifiers the server is aware of.
        var items = new List<CompletionItem>(completion.entries.Count);
        foreach (var pathCompletion in completion.entries)
        {
            string detail = pathCompletion.name;
            if (!pathCompletion.name.EndsWith(pathCompletion.extension, StringComparison.Ordinal))
            {
                detail += pathCompletion.extension;
            }
            string insertText = "";
            if (contextToken != null)
            {
                string escaped = LsUtilities.EscapeString(pathCompletion.name, LsUtilities.QuoteCharOfLiteral(contextToken));
                if (escaped != pathCompletion.name)
                {
                    insertText = escaped;
                }
            }
            items.Add(new CompletionItem(createLSPCompletionItem(
                ctx,
                pathCompletion.name,
                insertText,
                "" /*filterText*/,
                SortText.LocationPriority,
                pathCompletion.kind,
                kindModifiersFromExtension(pathCompletion.extension),
                completion.replacementSpan,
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
                detail)));
        }
        var itemDefaults = setItemDefaults(
            ctx,
            position,
            file,
            items,
            getDefaultCommitCharacters(isNewIdentifierLocation),
            null /*optionalReplacementSpan*/);
        return new CompletionList
        {
            IsIncomplete = false,
            ItemDefaults = itemDefaults,
            Items = items,
        };
    }

    private stringLiteralCompletions getStringLiteralCompletionEntries(SourceFile file, Node node, int position, Checker typeChecker)
    {
        var parent = walkUpParentheses(node.Parent);
        switch (parent.Kind)
        {
            case Kind.LiteralType:
                var grandparent = walkUpParentheses(parent.Parent);
                if (grandparent.Kind == Kind.ImportType)
                {
                    return getStringLiteralCompletionsFromModuleNames(file, node, GetProgram(), typeChecker);
                }
                return fromUnionableLiteralType(grandparent, parent, position, typeChecker);
            case Kind.PropertyAssignment:
                if (IsObjectLiteralExpression(parent.Parent) && parent.Name() == node)
                {
                    // Get quoted name of properties of the object literal expression
                    // i.e. interface ConfigFiles {
                    //          'jspm:dev': string
                    //      }
                    //      let files: ConfigFiles = {
                    //          '/*completion position*/'
                    //      }
                    //
                    //      function foo(c: ConfigFiles) {}
                    //      foo({
                    //          '/*completion position*/'
                    //      });
                    return new stringLiteralCompletions
                    {
                        fromProperties = stringLiteralCompletionsForObjectLiteral(typeChecker, parent.Parent),
                    };
                }
                if (FindAncestor(parent.Parent, IsCallLikeExpression) != null)
                {
                    HashSet<string> uniques = [];
                    List<Type> stringLiteralTypes = [];
                    getStringLiteralTypes(typeChecker.GetContextualType(node, ContextFlags.None), uniques, typeChecker, stringLiteralTypes);
                    getStringLiteralTypes(typeChecker.GetContextualType(node, ContextFlags.IgnoreNodeInferences), uniques, typeChecker, stringLiteralTypes);
                    return toStringLiteralCompletionsFromTypes(stringLiteralTypes);
                }
                return new stringLiteralCompletions
                {
                    fromTypes = fromContextualType(ContextFlags.None, node, typeChecker),
                };
            case Kind.ElementAccessExpression:
                var expression = parent.Expression();
                var argumentExpression = parent.AsElementAccessExpression().ArgumentExpression;
                if (node == SkipParentheses(argumentExpression))
                {
                    // Get all names of properties on the expression
                    // i.e. interface A {
                    //      'prop1': string
                    // }
                    // let a: A;
                    // a['/*completion position*/']
                    var t = typeChecker.GetTypeAtLocation(expression);
                    return new stringLiteralCompletions
                    {
                        fromProperties = stringLiteralCompletionsFromProperties(t, typeChecker),
                    };
                }
                return null;
            case Kind.CallExpression or Kind.NewExpression or Kind.JsxAttribute:
                if (!isRequireCallArgument(node) && !IsImportCall(parent))
                {
                    var argumentNode = parent.Kind == Kind.JsxAttribute ? parent.Parent : node;
                    // Get string literal completions from specialized signatures of the target
                    // i.e. declare function f(a: 'A');
                    // f("/*completion position*/")
                    if (getArgumentInfoForCompletions(argumentNode, position, file, typeChecker) is not { } argumentInfo)
                    {
                        return null;
                    }

                    var signatureTypes = getStringLiteralCompletionsFromSignature(argumentInfo.invocation, node, argumentInfo.argumentIndex, argumentInfo.argumentCount, typeChecker);
                    return new stringLiteralCompletions
                    {
                        fromTypes = signatureTypes ?? fromContextualType(ContextFlags.None, node, typeChecker),
                    };
                }
                goto moduleNames; // is `require("")` or `require(""` or `import("")`
            case Kind.ImportDeclaration or Kind.ExportDeclaration or Kind.ExternalModuleReference or Kind.JSDocImportTag:
            moduleNames:
                // Get all known external module names or complete a path to a module
                // i.e. import * as ns from "/*completion position*/";
                //      var y = import("/*completion position*/");
                //      import x = require("/*completion position*/");
                //      var y = require("/*completion position*/");
                //      export * from "/*completion position*/";
                return getStringLiteralCompletionsFromModuleNames(file, node, GetProgram(), typeChecker);
            case Kind.CaseClause:
                var tracker = new caseClauseTracker(typeChecker, parent.Parent.AsCaseBlock().Clauses.Nodes);
                var contextualTypes = fromContextualType(ContextFlags.IgnoreNodeInferences, node, typeChecker);
                if (contextualTypes == null)
                {
                    return null;
                }
                List<Type> literals = [];
                foreach (var t in contextualTypes.types)
                {
                    if (!tracker.hasValue(t.AsLiteralType().Value()))
                    {
                        literals.Add(t);
                    }
                }
                return new stringLiteralCompletions
                {
                    fromTypes = new completionsFromTypes(literals, isNewIdentifier: false),
                };
            case Kind.ImportSpecifier or Kind.ExportSpecifier:
                // Complete string aliases in `import { "|" } from` and `export { "|" } from`
                var specifier = parent;
                if (specifier.PropertyName() is { } propertyName && node != propertyName)
                {
                    return null; // Don't complete in `export { "..." as "|" } from`
                }
                var namedImportsOrExports = specifier.Parent;
                var moduleSpecifier = namedImportsOrExports.Kind == Kind.NamedImports
                    ? namedImportsOrExports.Parent.Parent.ModuleSpecifier()
                    : namedImportsOrExports.Parent.ModuleSpecifier();
                if (moduleSpecifier == null)
                {
                    return null;
                }
                var moduleSpecifierSymbol = typeChecker.GetSymbolAtLocation(moduleSpecifier);
                if (moduleSpecifierSymbol == null)
                {
                    return null;
                }
                var exports = typeChecker.GetExportsAndPropertiesOfModule(moduleSpecifierSymbol);
                HashSet<string> existing = [];
                foreach (var n in namedImportsOrExports.Elements() ?? [])
                {
                    existing.Add(n.PropertyNameOrName().Text());
                }
                List<Symbol> uniqueExports = [];
                foreach (var e in exports ?? [])
                {
                    if (e.Name() != InternalSymbolNameDefault && !existing.Contains(e.Name()))
                    {
                        uniqueExports.Add(e);
                    }
                }
                return new stringLiteralCompletions
                {
                    fromProperties = new completionsFromProperties(uniqueExports, hasIndexSignature: false),
                };
            case Kind.BinaryExpression:
                if (parent.AsBinaryExpression().OperatorToken.Kind == Kind.InKeyword)
                {
                    var t = typeChecker.GetTypeAtLocation(parent.AsBinaryExpression().Right);
                    return new stringLiteralCompletions
                    {
                        fromProperties = new completionsFromProperties(
                            withoutPrivateIdentifierMembers(getPropertiesForCompletion(t, typeChecker)),
                            hasIndexSignature: false),
                    };
                }
                return new stringLiteralCompletions
                {
                    fromTypes = fromContextualType(ContextFlags.None, node, typeChecker),
                };
            default:
                return new stringLiteralCompletions
                {
                    fromTypes = fromContextualType(ContextFlags.IgnoreNodeInferences, node, typeChecker) ??
                        fromContextualType(ContextFlags.None, node, typeChecker),
                };
        }
    }
}

public static partial class LanguageServiceUtil
{
    /// <summary>Go: a filter written out at its two places.</summary>
    internal static List<Symbol> withoutPrivateIdentifierMembers(ReadOnlySpan<Symbol> symbols)
    {
        var result = new List<Symbol>(symbols.Length);
        foreach (var s in symbols)
        {
            if (s.ValueDeclaration() == null || !IsPrivateIdentifierClassElementDeclaration(s.ValueDeclaration()))
            {
                result.Add(s);
            }
        }
        return result;
    }

    internal static completionsFromTypes fromContextualType(ContextFlags contextFlags, Node node, Checker typeChecker) =>
        // Get completion for string literal from string literal type
        // i.e. var x: "hi" | "hello" = "/*completion position*/"
        toCompletionsFromTypes(getStringLiteralTypes(getContextualTypeFromParent(node, typeChecker, contextFlags), typeChecker));

    internal static completionsFromTypes toCompletionsFromTypes(List<Type> types) =>
        types.Count == 0 ? null : new completionsFromTypes(types, isNewIdentifier: false);

    internal static stringLiteralCompletions toStringLiteralCompletionsFromTypes(List<Type> types)
    {
        var result = toCompletionsFromTypes(types);
        if (result == null)
        {
            return null;
        }
        return new stringLiteralCompletions { fromTypes = result };
    }

    internal static stringLiteralCompletions fromUnionableLiteralType(Node grandparent, Node parent, int position, Checker typeChecker)
    {
        switch (grandparent.Kind)
        {
            case Kind.CallExpression or
                Kind.ExpressionWithTypeArguments or
                Kind.JsxOpeningElement or
                Kind.JsxSelfClosingElement or
                Kind.NewExpression or
                Kind.TaggedTemplateExpression or
                Kind.TypeReference:
            {
                var typeArgument = parent;
                while (typeArgument != null && typeArgument.Parent != grandparent)
                {
                    typeArgument = typeArgument.Parent;
                }
                if (typeArgument != null)
                {
                    var t = typeChecker.GetTypeArgumentConstraint(typeArgument);
                    return new stringLiteralCompletions
                    {
                        fromTypes = new completionsFromTypes(getStringLiteralTypes(t, typeChecker), isNewIdentifier: false),
                    };
                }
                return null;
            }
            case Kind.IndexedAccessType:
            {
                // Get all apparent property names
                // i.e. interface Foo {
                //          foo: string;
                //          bar: string;
                //      }
                //      let x: Foo["/*completion position*/"]
                var indexType = grandparent.AsIndexedAccessTypeNode().IndexType;
                var objectType = grandparent.AsIndexedAccessTypeNode().ObjectType;
                if (!indexType.Loc.ContainsInclusive(position))
                {
                    return null;
                }
                var t = typeChecker.GetTypeFromTypeNode(objectType);
                return new stringLiteralCompletions
                {
                    fromProperties = stringLiteralCompletionsFromProperties(t, typeChecker),
                };
            }
            case Kind.UnionType:
                var result = fromUnionableLiteralType(walkUpParentheses(grandparent.Parent), parent, position, typeChecker);
                if (result == null)
                {
                    return null;
                }
                var alreadyUsedTypes = getAlreadyUsedTypesInStringLiteralUnion(grandparent, parent);
                if (result.fromProperties is { } fromProperties)
                {
                    List<Symbol> symbols = [];
                    foreach (var s in fromProperties.symbols)
                    {
                        if (!alreadyUsedTypes.Contains(s.Name()))
                        {
                            symbols.Add(s);
                        }
                    }
                    return new stringLiteralCompletions
                    {
                        fromProperties = new completionsFromProperties(symbols, fromProperties.hasIndexSignature),
                    };
                }
                if (result.fromTypes is { } fromTypes)
                {
                    List<Type> types = [];
                    foreach (var t in fromTypes.types)
                    {
                        if (!alreadyUsedTypes.Contains((string)t.AsLiteralType().Value()))
                        {
                            types.Add(t);
                        }
                    }
                    return new stringLiteralCompletions
                    {
                        fromTypes = new completionsFromTypes(types, isNewIdentifier: false),
                    };
                }
                return null;
            case Kind.PropertySignature:
                return new stringLiteralCompletions
                {
                    fromTypes = new completionsFromTypes(
                        getStringLiteralTypes(getConstraintOfTypeArgumentProperty(grandparent, typeChecker), typeChecker),
                        isNewIdentifier: false),
                };
            default:
                return null;
        }
    }

    internal static completionsFromProperties stringLiteralCompletionsForObjectLiteral(Checker typeChecker, Node objectLiteralExpression)
    {
        var contextualType = typeChecker.GetContextualType(objectLiteralExpression, ContextFlags.None);
        if (contextualType == null)
        {
            return null;
        }

        var completionsType = typeChecker.GetContextualType(objectLiteralExpression, ContextFlags.IgnoreNodeInferences);
        var symbols = getPropertiesForObjectExpression(contextualType, completionsType, objectLiteralExpression, typeChecker);

        return new completionsFromProperties([.. symbols], hasIndexSignature(contextualType, typeChecker));
    }

    internal static completionsFromProperties stringLiteralCompletionsFromProperties(Type t, Checker typeChecker) =>
        new(withoutPrivateIdentifierMembers(typeChecker.GetApparentProperties(t)), hasIndexSignature(t, typeChecker));
}

public sealed partial class LanguageService
{
    private stringLiteralCompletions getStringLiteralCompletionsFromModuleNames(SourceFile file, Node node, Compiling.Program program, Checker checker)
    {
        var (replacementSpan, ok) = pathCompletionReplacementSpan(file, getDirectoryFragmentRangeOfLiteral(file, node));
        if (!ok)
        {
            return null;
        }
        var nameAndKinds = getStringLiteralCompletionsFromModuleNamesWorker(file, node, program, checker);
        return new stringLiteralCompletions
        {
            fromPaths = new pathCompletions(toPathCompletions(nameAndKinds), replacementSpan),
        };
    }

    private (Range?, bool ok) pathCompletionReplacementSpan(SourceFile file, TextRange? textRange)
    {
        if (textRange is not { } range)
        {
            return (null, true);
        }
        var (lspRange, fidelity) = createLspRangeFromBounds(range.Pos, range.End, file);
        if (!fidelity.IsExact())
        {
            return (null, false);
        }
        return (lspRange, true);
    }
}

public static partial class LanguageServiceUtil
{
    internal static List<pathCompletion> toPathCompletions(IEnumerable<moduleCompletionNameAndKind> names)
    {
        List<pathCompletion> result = [];
        foreach (var nameAndKind in names)
        {
            result.Add(new pathCompletion(nameAndKind.name, moduletToScriptElementKind(nameAndKind.kind), nameAndKind.extension));
        }
        return result;
    }

    internal static ScriptElementKind moduletToScriptElementKind(moduleCompletionKind kind) => kind switch
    {
        moduleCompletionKind.Directory => ScriptElementKind.Directory,
        moduleCompletionKind.File => ScriptElementKind.ScriptElement,
        moduleCompletionKind.ExternalModuleName => ScriptElementKind.ExternalModuleName,
        _ => throw new InvalidOperationException($"Unknown moduleCompletionKind: {(int)kind}"),
    };

    // Go: isAnyDirectorySeparator, with strings.LastIndexFunc.
    internal static int lastIndexOfAnyDirectorySeparator(string text) => text.AsSpan().LastIndexOfAny('/', '\\');

    /// <summary>Replace everything after the last directory separator that appears</summary>
    internal static TextRange? getDirectoryFragmentRange(string text, int textStart)
    {
        int offset = lastIndexOfAnyDirectorySeparator(text) + 1;
        int length = text.Length - offset;
        if (length == 0)
        {
            return null;
        }
        return new TextRange(textStart + offset, textStart + offset + length);
    }

    /// <summary>
    /// Like getDirectoryFragmentRange, but measures the fragment in the source text
    /// of a string literal, whose escape sequences may differ in length from their values.
    /// </summary>
    internal static TextRange? getDirectoryFragmentRangeOfLiteral(SourceFile file, Node node)
    {
        int start = AstNavUtil.GetStartOfNode(node, file, false /*includeJSDoc*/);
        int end = node.End();
        if (!IsUnterminatedLiteral(node))
        {
            end--;
        }
        string rawText = file.Text()[(start + 1)..Math.Max(start + 1, end)];
        string text = node.Text();
        if (rawText == text)
        {
            return getDirectoryFragmentRange(text, start + 1);
        }
        int index = lastIndexOfAnyDirectorySeparator(text);
        int offset = 0;
        if (index != -1)
        {
            offset = ScannerUtil.GetStringLiteralSourceOffset(rawText, index + 1, node.Kind == Kind.NoSubstitutionTemplateLiteral);
            if (offset == -1)
            {
                return null;
            }
        }
        if (offset == rawText.Length)
        {
            return null;
        }
        return new TextRange(start + 1 + offset, start + 1 + rawText.Length);
    }
}

public sealed partial class LanguageService
{
    private IEnumerable<moduleCompletionNameAndKind> getStringLiteralCompletionsFromModuleNamesWorker(SourceFile file, Node node, Compiling.Program program, Checker checker)
    {
        string literalValue = TsPathUtil.NormalizeSlashes(node.Text());
        var mode = ResolutionMode.None;
        if (IsStringLiteralLike(node))
        {
            mode = program.GetModeForUsageLocation(file, node);
        }

        var scriptPath = file.PathKey();
        var scriptDirectory = file.FileName().Directory();
        var options = program.Options();
        var extensionOptions = getExtensionOptions(options, referenceKind.ModuleSpecifier, file, mode, checker);

        if (isPathRelativeToScript(literalValue) ||
            (options.Paths.Size() == 0 && (TsPathUtil.IsRootedDiskPath(literalValue) || TsPathUtil.IsUrl(literalValue))))
        {
            return getCompletionEntriesForRelativeModules(literalValue, scriptDirectory, program, scriptPath, extensionOptions);
        }
        else
        {
            return getCompletionEntriesForNonRelativeModules(literalValue, scriptDirectory, mode, program, checker, extensionOptions);
        }
    }

    /// <summary>
    /// Check all of the declared modules and those in node modules. Possible sources of modules:
    ///
    ///	Modules that are found by the type checker
    ///	Modules found via patterns from "paths" compiler option
    ///	Modules from node_modules (i.e. those listed in package.json)
    ///	    This includes all files that are found in node_modules/moduleName/ with acceptable file extensions
    /// </summary>
    private IEnumerable<moduleCompletionNameAndKind> getCompletionEntriesForNonRelativeModules(
        string fragment,
        RootedDirectoryPath scriptDirectory,
        ModuleKind mode,
        Compiling.Program program,
        Checker typeChecker,
        extensionOptions extensionOptions)
    {
        var compilerOptions = program.Options();
        var paths = compilerOptions.Paths;

        var result = new moduleCompletionNameAndKindSet();
        var moduleResolution = compilerOptions.GetModuleResolutionKind();

        if (paths.Size() > 0)
        {
            var absolute = compilerOptions.GetPathsBasePath(program.BaseDirectory());
            addCompletionEntriesFromPaths(result, program, fragment, absolute, extensionOptions, paths);
        }

        string fragmentDirectory = getFragmentDirectory(fragment);
        foreach (string ambientName in getAmbientModuleCompletions(fragment, fragmentDirectory, typeChecker))
        {
            result.add(new moduleCompletionNameAndKind(ambientName, moduleCompletionKind.ExternalModuleName));
        }

        getCompletionEntriesFromTypings(program, scriptDirectory, fragmentDirectory, extensionOptions, result);

        if (moduleResolutionUsesNodeModules(moduleResolution))
        {
            // If looking for a global package name, don't just include everything in `node_modules` because that includes dependencies' own dependencies.
            // (But do if we didn't find anything, e.g. 'package.json' missing.)
            bool foundGlobal = false;
            if (fragmentDirectory == "")
            {
                foreach (string moduleName in enumerateNodeModulesVisibleToScript(scriptDirectory))
                {
                    if (!result.has(moduleName))
                    {
                        foundGlobal = true;
                        result.add(new moduleCompletionNameAndKind(moduleName, moduleCompletionKind.ExternalModuleName));
                    }
                }
            }
            if (!foundGlobal)
            {
                bool resolvePackageJsonExports = compilerOptions.GetResolvePackageJsonExports();
                bool resolvePackageJsonImports = compilerOptions.GetResolvePackageJsonImports();
                bool seenPackageScope = false;
                var conditions = ModuleUtil.GetConditions(compilerOptions, mode);

                // Returns true if the search should stop.
                bool exportsOrImportsLookup(ExportsOrImports lookupTable, string fragment, RootedDirectoryPath baseDirectory, bool isExports, bool isImports)
                {
                    if (lookupTable.Type != JSONValueType.Object)
                    {
                        return lookupTable.Type != JSONValueType.NotPresent;
                    }
                    var table = lookupTable.AsObject();
                    addCompletionEntriesFromPathsOrExportsOrImports(
                        result,
                        program,
                        isExports,
                        isImports,
                        fragment,
                        baseDirectory,
                        extensionOptions,
                        table.Keys(),
                        key =>
                        {
                            if (!table.TryGetValue(key, out var keyValue))
                            {
                                return null;
                            }
                            string pattern = getPatternFromFirstMatchingCondition(keyValue, conditions);
                            if (pattern == "")
                            {
                                return null;
                            }
                            if (key.EndsWith('/') && pattern.EndsWith('/'))
                            {
                                return [pattern + "*"];
                            }
                            return [pattern];
                        },
                        ModuleUtil.ComparePatternKeys);
                    return true;
                }

                void importsLookup(RootedDirectoryPath directory)
                {
                    if (resolvePackageJsonImports && !seenPackageScope)
                    {
                        var packageJsonInfo = program.GetPackageJsonInfo(directory.ResolveFile("package.json"));
                        if (packageJsonInfo != null && packageJsonInfo.Exists())
                        {
                            seenPackageScope = true;
                            exportsOrImportsLookup(packageJsonInfo.Contents.Imports, fragment, directory, false /*isExports*/, true /*isImports*/);
                        }
                    }
                }

                void nodeModulesDirectoryOrImportsLookup(RootedDirectoryPath ancestor)
                {
                    var nodeModules = ancestor.ResolveDirectory("node_modules");
                    if (host.DirectoryExists(nodeModules))
                    {
                        getCompletionEntriesForDirectoryFragment(
                            fragment,
                            nodeModules,
                            extensionOptions,
                            program,
                            false /*moduleSpecifierIsRelative*/,
                            default,
                            result);
                    }
                    importsLookup(ancestor);
                }

                void ancestorLookup(RootedDirectoryPath ancestor)
                {
                    if (fragmentDirectory == "" || !resolvePackageJsonExports)
                    {
                        nodeModulesDirectoryOrImportsLookup(ancestor);
                        return;
                    }

                    var components = TsPathUtil.GetPathComponents(fragment).AsSpan();
                    components = components[1..]; // shift off empty root
                    if (components.Length == 0)
                    {
                        nodeModulesDirectoryOrImportsLookup(ancestor);
                        return;
                    }
                    string packagePath = components[0];
                    components = components[1..];
                    if (packagePath.StartsWith('@'))
                    {
                        if (components.Length == 0)
                        {
                            nodeModulesDirectoryOrImportsLookup(ancestor);
                            return;
                        }
                        string subName = components[0];
                        components = components[1..];
                        packagePath = TsPathUtil.CombinePaths(packagePath, subName);
                    }
                    if (resolvePackageJsonImports && packagePath.StartsWith('#'))
                    {
                        importsLookup(ancestor);
                        return;
                    }
                    var packageDirectory = ancestor.ResolveDirectory(TsPathUtil.CombinePaths("node_modules", packagePath));
                    var packageJsonInfo = program.GetPackageJsonInfo(packageDirectory.ResolveFile("package.json"));
                    if (packageJsonInfo != null && packageJsonInfo.Exists())
                    {
                        string fragmentSubpath = string.Join('/', (ReadOnlySpan<string>)components);
                        if (components.Length > 0 && TsPathUtil.HasTrailingDirectorySeparator(fragment))
                        {
                            fragmentSubpath += "/";
                        }
                        if (exportsOrImportsLookup(packageJsonInfo.Contents.Exports, fragmentSubpath, packageDirectory, true /*isExports*/, false /*isImports*/))
                        {
                            return;
                        }
                    }
                    nodeModulesDirectoryOrImportsLookup(ancestor);
                }

                TsPathUtil.ForEachAncestorDirectoryPathStoppingAtGlobalCache(
                    program.GetGlobalTypingsCacheLocation(),
                    scriptDirectory,
                    directory =>
                    {
                        ancestorLookup(directory);
                        return (0, false);
                    });
            }
        }

        return result.values();
    }
}

public static partial class LanguageServiceUtil
{
    internal static string getFragmentDirectory(string fragment)
    {
        if (!containsSlash(fragment))
        {
            return "";
        }
        if (TsPathUtil.HasTrailingDirectorySeparator(fragment))
        {
            return fragment;
        }
        return TsPathUtil.GetDirectoryPath(fragment);
    }

    internal static string getPatternFromFirstMatchingCondition(ExportsOrImports target, string[] conditions)
    {
        if (target.Type == JSONValueType.String)
        {
            return target.AsString();
        }
        if (target.Type == JSONValueType.Object)
        {
            foreach (var (condition, pattern) in target.AsObject().Entries())
            {
                if (condition == "default" || conditions.AsSpan().Contains(condition) ||
                    (conditions.AsSpan().Contains("types") && ModuleUtil.IsApplicableVersionedTypesKey(condition)))
                {
                    return getPatternFromFirstMatchingCondition(pattern, conditions);
                }
            }
        }
        return "";
    }

    internal static List<string> getAmbientModuleCompletions(string fragment, string fragmentDirectory, Checker typeChecker)
    {
        List<string> nonRelativeModuleNames = [];
        string moduleNameWithSeparator = fragmentDirectory != "" ? TsPathUtil.EnsureTrailingDirectorySeparator(fragmentDirectory) : "";
        foreach (var sym in typeChecker.GetAmbientModules() ?? [])
        {
            string moduleName = getAmbientModuleName(sym);
            if (moduleName.StartsWith(fragment, StringComparison.Ordinal) && !moduleName.Contains('*'))
            {
                nonRelativeModuleNames.Add(trimPrefix(moduleName, moduleNameWithSeparator));
            }
        }
        return nonRelativeModuleNames;
    }

    /// <summary>Go: <c>strings.TrimPrefix</c>.</summary>
    internal static string trimPrefix(string s, string prefix) =>
        prefix != "" && s.StartsWith(prefix, StringComparison.Ordinal) ? s[prefix.Length..] : s;

    internal static string getAmbientModuleName(Symbol symbol)
    {
        var declaration = GetNonAugmentationDeclaration(symbol);
        if (declaration != null && IsModuleWithStringLiteralName(declaration))
        {
            return declaration.Name().Text();
        }
        return StringUtil.StripQuotes(symbol.Name());
    }
}

public sealed partial class LanguageService
{
    private void getCompletionEntriesFromTypings(
        Compiling.Program program,
        RootedDirectoryPath scriptDirectory,
        string fragmentDirectory,
        extensionOptions extensionOptions,
        moduleCompletionNameAndKindSet result)
    {
        var options = program.Options();
        HashSet<string> seen = [];

        var (typeRoots, _) = options.GetEffectiveTypeRoots(program.BaseDirectory());

        foreach (var root in typeRoots ?? [])
        {
            getCompletionEntriesFromTypingsDirectories(root, options, fragmentDirectory, extensionOptions, program, seen, result);
        }

        TsPathUtil.ForEachAncestorDirectoryPathStoppingAtGlobalCache(program.GetGlobalTypingsCacheLocation(), scriptDirectory, directory =>
        {
            var typesDir = directory.ResolveDirectory("node_modules/@types");
            getCompletionEntriesFromTypingsDirectories(typesDir, options, fragmentDirectory, extensionOptions, program, seen, result);
            return (0, false);
        });
    }

    private void getCompletionEntriesFromTypingsDirectories(
        RootedDirectoryPath directory,
        CompilerOptions options,
        string fragmentDirectory,
        extensionOptions extensionOptions,
        Compiling.Program program,
        HashSet<string> seen,
        moduleCompletionNameAndKindSet result)
    {
        if (!host.DirectoryExists(directory))
        {
            return;
        }

        foreach (string typeDirectoryName in GetDirectories(directory) ?? [])
        {
            string packageName = ModuleUtil.UnmangleScopedPackageName(typeDirectoryName);
            if (options.Types is { Length: > 0 } types && !types.AsSpan().Contains(packageName))
            {
                continue;
            }

            if (fragmentDirectory == "")
            {
                if (seen.Add(packageName))
                {
                    result.add(new moduleCompletionNameAndKind(packageName, moduleCompletionKind.ExternalModuleName));
                }
            }
            else
            {
                var baseDirectory = directory.ResolveDirectory(typeDirectoryName);
                string remainingFragment = tryRemoveDirectoryPrefix(fragmentDirectory, packageName, program.CaseSensitivity());
                if (remainingFragment != null)
                {
                    getCompletionEntriesForDirectoryFragment(
                        remainingFragment,
                        baseDirectory,
                        extensionOptions,
                        program,
                        false,
                        default,
                        result);
                }
            }
        }
    }
}

public static partial class LanguageServiceUtil
{
    internal static string tryRemoveDirectoryPrefix(string path, string prefix, CaseSensitivity caseSensitivity)
    {
        var (withoutPrefix, ok) = caseSensitivity.TrimPrefix(path, prefix);
        if (!ok)
        {
            return null;
        }
        if (withoutPrefix.StartsWith('/') || withoutPrefix.StartsWith('\\'))
        {
            withoutPrefix = withoutPrefix[1..];
        }
        return withoutPrefix;
    }
}

public sealed partial class LanguageService
{
    private List<string> enumerateNodeModulesVisibleToScript(RootedDirectoryPath scriptDirectory)
    {
        List<string> result = [];

        TsPathUtil.ForEachAncestorDirectoryPathStoppingAtGlobalCache(program.GetGlobalTypingsCacheLocation(), scriptDirectory, directory =>
        {
            var packageJsonInfo = program.GetPackageJsonInfo(directory.ResolveFile("package.json"));
            if (packageJsonInfo != null && packageJsonInfo.Exists() && packageJsonInfo.Contents != null)
            {
                packageJsonInfo.Contents.RangeDependencies((name, version, dependencyField) =>
                {
                    if (!name.StartsWith("@types/", StringComparison.Ordinal))
                    {
                        result.Add(name);
                    }
                    return true;
                });
            }
            return (0, false);
        });

        return result;
    }

    private extensionOptions getExtensionOptions(
        CompilerOptions options,
        referenceKind referenceKind,
        SourceFile file,
        ModuleKind mode,
        Checker checker)
    {
        var ambientExtensions = getAmbientModuleExtensions(checker);
        return new extensionOptions
        {
            extensionsToSearch = getSupportedExtensionsForModuleResolution(options, GetProgram().CommandLine().ContentMapperExtensions(), ambientExtensions),
            ambientExtensions = ambientExtensions,
            referenceKind = referenceKind,
            importingSourceFile = file,
            endingPreference = UserPreferences().ImportModuleSpecifierEnding,
            resolutionMode = mode,
        };
    }
}

public static partial class LanguageServiceUtil
{
    internal static string[] getAmbientModuleExtensions(Checker checker)
    {
        if (checker == null)
        {
            return [];
        }
        List<string> extensions = [];
        foreach (var module in checker.GetAmbientModules() ?? [])
        {
            string name = getAmbientModuleName(module);
            if (!name.StartsWith("*.", StringComparison.Ordinal) || name.Contains('/'))
            {
                continue;
            }
            extensions.Add(name[1..]);
        }
        return [.. extensions];
    }

    internal static string[] getSupportedExtensionsForModuleResolution(CompilerOptions options, string[] extraExtensions, string[] ambientExtensions)
    {
        List<string> extensions = [.. ambientExtensions];
        foreach (var ext in TsOptionsUtil.GetSupportedExtensions(options, extraExtensions))
        {
            extensions.AddRange(ext);
        }
        if (moduleResolutionUsesNodeModules(options.GetModuleResolutionKind()) && options.GetResolveJsonModule())
        {
            // Go: GetSupportedExtensionsWithJsonIfResolveJsonModule on a list of this one list, flattened.
            extensions.Add(TsPathUtil.ExtensionJson);
        }
        return [.. extensions];
    }

    internal static bool moduleResolutionUsesNodeModules(ModuleResolutionKind moduleResolution) =>
        moduleResolution is (>= ModuleResolutionKind.Node16 and <= ModuleResolutionKind.NodeNext) or ModuleResolutionKind.Bundler;

    /// <summary>Returns true if the path is explicitly relative (i.e. relative to . or ..)</summary>
    internal static bool isPathRelativeToScript(string path) =>
        path.StartsWith("./", StringComparison.Ordinal) || path.StartsWith("../", StringComparison.Ordinal);
}

public sealed partial class LanguageService
{
    private IEnumerable<moduleCompletionNameAndKind> getCompletionEntriesForRelativeModules(
        string literalValue,
        RootedDirectoryPath scriptDirectory,
        Compiling.Program program,
        PathKey scriptPath,
        extensionOptions extensionOptions)
    {
        var options = program.Options();
        if (options.RootDirs is { Length: > 0 })
        {
            return getCompletionEntriesForDirectoryFragmentWithRootDirs(literalValue, scriptDirectory, program, scriptPath, extensionOptions);
        }
        else
        {
            var result = new moduleCompletionNameAndKindSet();
            getCompletionEntriesForDirectoryFragment(
                literalValue,
                scriptDirectory,
                extensionOptions,
                program,
                true /*moduleSpecifierIsRelative*/,
                scriptPath,
                result);
            return result.values();
        }
    }

    private List<moduleCompletionNameAndKind> getCompletionEntriesForDirectoryFragmentWithRootDirs(
        string fragment,
        RootedDirectoryPath scriptDirectory,
        Compiling.Program program,
        PathKey exclude,
        extensionOptions extensionOptions)
    {
        var options = program.Options();
        var baseDirectories = getBaseDirectoriesFromRootDirs(
            options.GetEffectiveRootDirs(),
            scriptDirectory,
            program.CaseSensitivity());

        List<moduleCompletionNameAndKind> allCompletions = [];
        // Deduplicate based on name, kind, and extension
        HashSet<moduleCompletionNameAndKind> seen = [];
        foreach (var baseDirectory in baseDirectories)
        {
            var result = new moduleCompletionNameAndKindSet();
            getCompletionEntriesForDirectoryFragment(
                fragment,
                baseDirectory,
                extensionOptions,
                program,
                true /*moduleSpecifierIsRelative*/,
                exclude,
                result);
            foreach (var entry in result.values())
            {
                if (seen.Add(entry))
                {
                    allCompletions.Add(entry);
                }
            }
        }

        return allCompletions;
    }
}

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// getBaseDirectoriesFromRootDirs takes a script path and returns paths for all potential folders
    /// that could be merged with its containing folder via the "rootDirs" compiler option.
    /// </summary>
    internal static List<RootedDirectoryPath> getBaseDirectoriesFromRootDirs(RootedDirectoryPath[] rootDirs, RootedDirectoryPath scriptDirectory, CaseSensitivity caseSensitivity)
    {
        // Determine the path to the directory containing the script relative to the root directory it is contained within
        RelativePath relativeDirectory = default;
        foreach (var rootDirectory in rootDirs)
        {
            var (relative, ok) = caseSensitivity.RelativePathWithinDirectory(rootDirectory, scriptDirectory.AsPath());
            if (ok)
            {
                relativeDirectory = relative;
                break;
            }
        }

        // Now find a path for each potential directory that is to be merged with the one containing the script
        var directories = new List<RootedDirectoryPath>(rootDirs.Length + 1);
        foreach (var rootDirectory in rootDirs)
        {
            addIfAbsent(directories, relativeDirectory.IsEmpty ? rootDirectory : rootDirectory.ResolveRelativeDirectory(relativeDirectory));
        }
        addIfAbsent(directories, scriptDirectory);
        return directories;

        // Go: deduplicateDirectoryNames, at the end.
        static void addIfAbsent(List<RootedDirectoryPath> directories, RootedDirectoryPath directory)
        {
            if (!directories.Contains(directory))
            {
                directories.Add(directory);
            }
        }
    }
}

internal enum moduleCompletionKind
{
    Directory,
    File,
    ExternalModuleName,
}

internal readonly record struct moduleCompletionNameAndKind(string name, moduleCompletionKind kind, string extension = "");

/// <summary>
/// DIVERGENCE: Go keeps a map and lists its values in random order; here they stay in the order in which their names
/// were added first.
/// </summary>
internal sealed class moduleCompletionNameAndKindSet
{
    private readonly OrderedMap<string, moduleCompletionNameAndKind> names = new();

    public void add(moduleCompletionNameAndKind entry)
    {
        if (!names.TryGetValue(entry.name, out var existing) || existing.kind < entry.kind)
        {
            names.Set(entry.name, entry);
        }
    }

    public bool has(string name) => names.TryGetValue(name, out _);

    public IEnumerable<moduleCompletionNameAndKind> values()
    {
        foreach (var value in names.Values())
        {
            yield return value;
        }
    }
}

internal sealed class extensionOptions
{
    public string[] extensionsToSearch;
    public string[] ambientExtensions;
    public referenceKind referenceKind;
    public SourceFile importingSourceFile;
    public string endingPreference;
    public ModuleKind resolutionMode;

    public bool shouldIncludeFile(RootedFilePath fileName, Compiling.Program program) =>
        !program.CommandLine().ContentMapperFileMatcher().IsUnclaimed(fileName) ||
        fileName.LongestExtension(ambientExtensions, program.CaseSensitivity()) != "";
}

internal enum referenceKind
{
    FileName,
    ModuleSpecifier,
}

public sealed partial class LanguageService
{
    private static readonly string[] allFilesOfDirectory = ["./*"];

    /// <summary>
    /// Given a path ending at a directory, gets the completions for the path.
    /// Go returns the result set that it was given.
    /// </summary>
    private void getCompletionEntriesForDirectoryFragment(
        string fragment,
        RootedDirectoryPath scriptDirectory,
        extensionOptions extensionOptions,
        Compiling.Program program,
        bool moduleSpecifierIsRelative,
        PathKey exclude,
        moduleCompletionNameAndKindSet result)
    {
        fragment = TsPathUtil.NormalizeSlashes(fragment);

        // Remove the basename from the path.
        // We don't use the basename to filter completions: the client is responsible for that filtering.
        if (!TsPathUtil.HasTrailingDirectorySeparator(fragment))
        {
            fragment = TsPathUtil.GetDirectoryPath(fragment);
        }

        if (fragment == "")
        {
            fragment = ".";
        }

        fragment = TsPathUtil.EnsureTrailingDirectorySeparator(fragment);

        var (baseDirectory, ok) = scriptDirectory.TryResolveDirectory(fragment);
        if (!ok)
        {
            // A URL with a query or fragment (e.g. "https://example.com/a?b/") can't name a directory.
            return;
        }
        if (!moduleSpecifierIsRelative)
        {
            // Check for a version redirect.
            var packageJsonDirectory = program.GetNearestAncestorDirectoryWithPackageJson(baseDirectory);
            if (!packageJsonDirectory.IsEmpty)
            {
                var packageJsonInfo = program.GetPackageJsonInfo(packageJsonDirectory.ResolveFile("package.json"));
                if (packageJsonInfo != null && packageJsonInfo.Contents != null &&
                    packageJsonInfo.Contents.TypesVersions.Type == JSONValueType.Object)
                {
                    var versionPaths = packageJsonInfo.Contents.GetVersionPaths(null);
                    var paths = versionPaths.GetPaths();
                    if (paths.Size() > 0)
                    {
                        (var pathInPackage, ok) = baseDirectory.AsPath().RelativeTo(packageJsonDirectory);
                        if (!ok)
                        {
                            throw new InvalidOperationException("package json directory must be an ancestor of the completion directory");
                        }
                        if (!pathInPackage.IsEmpty)
                        {
                            pathInPackage = pathInPackage.WithTrailingDirectorySeparator();
                        }
                        if (addCompletionEntriesFromPaths(result, program, pathInPackage.AsString(), packageJsonDirectory, extensionOptions, paths))
                        {
                            // One of the `versionPaths` was matched, which will block relative resolution
                            // to files and folders from here.
                            // All reachable paths given the pattern match are already added.
                            return;
                        }
                    }
                }
            }
        }

        if (!host.DirectoryExists(baseDirectory))
        {
            return;
        }

        // Enumerate all available files.
        var files = ReadDirectory(baseDirectory, extensionOptions.extensionsToSearch, allFilesOfDirectory /*include*/);

        foreach (var filePath in files ?? [])
        {
            if (!extensionOptions.shouldIncludeFile(filePath, program))
            {
                continue;
            }
            if (exclude == program.PathKeyForFileName(filePath))
            {
                continue; // Avoid self-imports
            }

            var (name, extension) = getFilenameWithExtensionOption(
                filePath.BaseName(),
                program,
                extensionOptions,
                false /*isExportsOrImportsWildcard*/);
            result.add(new moduleCompletionNameAndKind(name, moduleCompletionKind.File, extension));
        }

        // Get folder completion as well.
        foreach (string directory in GetDirectories(baseDirectory) ?? [])
        {
            string directoryName = TsPathUtil.GetBaseFileName(directory);
            if (directoryName != "@types")
            {
                result.add(new moduleCompletionNameAndKind(directoryName, moduleCompletionKind.Directory));
            }
        }
    }

    /// <summary>
    /// Returns true if `fragment` was a match for any `paths`
    /// (which should indicate whether any other path completions should be offered).
    /// Go: also addCompletionEntriesFromRelativePathPatterns, which only converts the fragment.
    /// </summary>
    private bool addCompletionEntriesFromPaths(
        moduleCompletionNameAndKindSet result,
        Compiling.Program program,
        string fragment,
        RootedDirectoryPath baseDirectory,
        extensionOptions extensionOptions,
        OrderedMap<string, string[]> paths) =>
        addCompletionEntriesFromPathsOrExportsOrImports(
            result,
            program,
            false /*isExports*/,
            false /*isImports*/,
            fragment,
            baseDirectory,
            extensionOptions,
            paths.Keys(),
            paths.GetOrZero,
            static (a, b) =>
            {
                var patternA = CoreUtil.TryParsePattern(a);
                var patternB = CoreUtil.TryParsePattern(b);
                int lengthA = patternA.StarIndex != -1 ? patternA.StarIndex : a.Length;
                int lengthB = patternB.StarIndex != -1 ? patternB.StarIndex : b.Length;
                return lengthB.CompareTo(lengthA);
            });

    /// <summary>
    /// Returns true if `fragment` was a match for any `paths`
    /// (which should indicate whether any other path completions should be offered).
    /// </summary>
    private bool addCompletionEntriesFromPathsOrExportsOrImports<V>(
        moduleCompletionNameAndKindSet result,
        Compiling.Program program,
        bool isExports,
        bool isImports,
        string fragment,
        RootedDirectoryPath baseDirectory,
        extensionOptions extensionOptions,
        OrderedMap<string, V>.KeyEnumerable keys,
        Func<string, string[]> getPatternsForKey,
        Func<string, string, int> comparePaths)
    {
        List<(List<moduleCompletionNameAndKind> results, bool matched)> pathResults = [];
        string matchedPath = null;
        foreach (string key in keys)
        {
            if (key == ".")
            {
                continue;
            }
            string normalizedKey = trimPrefix(key, "./"); // Remove leading "./"
            if ((isExports || isImports) && key.EndsWith('/')) // Normalize trailing "/" to "/*"
            {
                normalizedKey += "*";
            }
            var patterns = getPatternsForKey(key);
            if (patterns is { Length: > 0 })
            {
                var pathPattern = CoreUtil.TryParsePattern(normalizedKey);
                if (!pathPattern.IsValid())
                {
                    continue;
                }
                bool isMatch = pathPattern.Matches(fragment);
                bool isLongestMatch = isMatch && (matchedPath == null || comparePaths(normalizedKey, matchedPath) < 0);
                if (isLongestMatch)
                {
                    // If this is a higher priority match than anything we've seen so far, previous results from matches are invalid, e.g.
                    // for `import {} from "some-package/|"` with a typesVersions:
                    // {
                    //   "bar/*": ["bar/*"], // <-- 1. We add 'bar', but 'bar/*' doesn't match yet.
                    //   "*": ["dist/*"],    // <-- 2. We match here and add files from dist. 'bar' is still ok because it didn't come from a match.
                    //   "foo/*": ["foo/*"]  // <-- 3. We matched '*' earlier and added results from dist, but if 'foo/*' also matched,
                    // }                               results in dist would not be visible. 'bar' still stands because it didn't come from a match.
                    //                                 This is especially important if `dist/foo` is a folder, because if we fail to clear results
                    //                                 added by the '*' match, after typing `"some-package/foo/|"` we would get file results from both
                    //                                 ./dist/foo and ./foo, when only the latter will actually be resolvable.
                    //                                 See pathCompletionsTypesVersionsWildcard6.ts.
                    matchedPath = normalizedKey;
                    pathResults.RemoveAll(static pr => pr.matched);
                }
                if (pathPattern.StarIndex == -1 ||
                    matchedPath == null ||
                    comparePaths(normalizedKey, matchedPath) <= 0)
                {
                    pathResults.Add((
                        getCompletionsForPathMapping(
                            normalizedKey,
                            patterns,
                            fragment,
                            baseDirectory,
                            isExports,
                            isImports,
                            extensionOptions,
                            program),
                        isMatch));
                }
            }
        }

        foreach (var (results, _) in pathResults)
        {
            foreach (var res in results)
            {
                result.add(res);
            }
        }

        return matchedPath != null;
    }

    private List<moduleCompletionNameAndKind> getCompletionsForPathMapping(
        string path,
        string[] patterns,
        string fragment,
        RootedDirectoryPath packageDirectory,
        bool isExports,
        bool isImports,
        extensionOptions extensionOptions,
        Compiling.Program program)
    {
        string fragmentDirectory = getFragmentDirectory(fragment);
        if (fragmentDirectory != "")
        {
            fragmentDirectory = TsPathUtil.EnsureTrailingDirectorySeparator(fragmentDirectory);
        }

        var parsedPath = CoreUtil.TryParsePattern(path);
        if (!parsedPath.IsValid())
        {
            return [];
        }
        // No stars in the pattern.
        if (parsedPath.StarIndex == -1)
        {
            // For a path mapping "foo": ["/x/y/z.ts"], add "foo" itself as a completion.
            return justPathMappingName(path, moduleCompletionKind.File, getFileExtension(patterns[0]), fragment, fragmentDirectory);
        }

        string pathPrefix = parsedPath.Text[..parsedPath.StarIndex];
        string pathSuffix = parsedPath.Text[(parsedPath.StarIndex + 1)..];
        string remainingFragment;
        string remainingDirectoryPrefix = "";
        if (!fragment.StartsWith(pathPrefix, StringComparison.Ordinal))
        {
            // Fragment doesn't match the path mapping prefix at all:
            // we cannot extend it via this path.
            if (!pathPrefix.StartsWith(fragment, StringComparison.Ordinal))
            {
                return [];
            }
            bool starIsFullPathComponent = path.EndsWith("/*", StringComparison.Ordinal);
            if (starIsFullPathComponent)
            {
                return justPathMappingName(pathPrefix, moduleCompletionKind.Directory, "" /*extension*/, fragment, fragmentDirectory);
            }
            // If path is e.g. `foo/bar/*`, and fragment is `foo/b`, then remaining directory prefix is `bar/`,
            remainingDirectoryPrefix = pathPrefix[fragmentDirectory.Length..];
            remainingFragment = "";
        }
        else
        {
            remainingFragment = fragment[pathPrefix.Length..];
            if (!fragmentDirectory.StartsWith(pathPrefix, StringComparison.Ordinal))
            {
                remainingDirectoryPrefix = pathPrefix[fragmentDirectory.Length..];
            }
        }
        List<moduleCompletionNameAndKind> completions = [];
        foreach (string pattern in patterns)
        {
            int start = completions.Count;
            getModulesForPathsPattern(
                remainingFragment,
                packageDirectory,
                pattern,
                isExports,
                isImports,
                extensionOptions,
                program,
                completions);
            foreach (ref var module in CollectionsMarshal.AsSpan(completions)[start..])
            {
                module = module with
                {
                    name = remainingDirectoryPrefix + module.name + (module.kind == moduleCompletionKind.File ? pathSuffix : ""),
                };
            }
        }
        return completions;

        static List<moduleCompletionNameAndKind> justPathMappingName(string name, moduleCompletionKind kind, string extension, string fragment, string fragmentDirectory)
        {
            if (name.StartsWith(fragment, StringComparison.Ordinal))
            {
                name = trimPrefix(TsPathUtil.RemoveTrailingDirectorySeparator(name), fragmentDirectory);
                return [new moduleCompletionNameAndKind(name, kind, extension)];
            }
            return [];
        }
    }
}

public static partial class LanguageServiceUtil
{
    internal static string getFileExtension(string fileName)
    {
        string extension = TsPathUtil.TryGetExtensionFromPath(fileName);
        if (extension == "")
        {
            extension = TsPathUtil.GetAnyExtensionFromPath(fileName, default /*extensions*/, CaseSensitivity.CaseSensitive);
        }
        return extension;
    }
}

public sealed partial class LanguageService
{
    /// <summary>
    /// The input fragment is relative to the path pattern's prefix:
    /// e.g. if path = "bar/_*/baz", and fragment = "bar/_dir", then fragment is "dir".
    /// The names are relative to the path pattern's prefix and fragment directory :
    /// e.g. if path = "bar/_*/baz", and fragment = "bar/_dir/a", and we find result "abd",
    /// the result should be interpreted as "bar/_dir/abd".
    /// Go returns the modules; here they are added to <paramref name="result"/>.
    /// </summary>
    private void getModulesForPathsPattern(
        string fragment,
        RootedDirectoryPath packageDirectory,
        string pattern,
        bool isExports,
        bool isImports,
        extensionOptions extensionOptions,
        Compiling.Program program,
        List<moduleCompletionNameAndKind> result)
    {
        var parsed = CoreUtil.TryParsePattern(pattern);
        if (!parsed.IsValid() || parsed.StarIndex == -1)
        {
            return;
        }

        string prefix = parsed.Text[..parsed.StarIndex];
        string suffix = parsed.Text[(parsed.StarIndex + 1)..];

        // The prefix has two effective parts: the directory path and the base component after the filepath that is not a
        // full directory component. For example: directory/path/of/prefix/base*
        string normalizedPrefix = TsPathUtil.ResolvePath(prefix);
        string normalizedPrefixDirectory;
        string normalizedPrefixBase;
        if (TsPathUtil.HasTrailingDirectorySeparator(prefix))
        {
            normalizedPrefixDirectory = normalizedPrefix;
            normalizedPrefixBase = "";
        }
        else
        {
            normalizedPrefixDirectory = TsPathUtil.GetDirectoryPath(normalizedPrefix);
            normalizedPrefixBase = TsPathUtil.GetBaseFileName(normalizedPrefix);
        }

        bool fragmentHasPath = containsSlash(fragment);
        string fragmentDirectory = getFragmentDirectory(fragment);

        var options = program.Options();
        var caseSensitivity = program.CaseSensitivity();
        var outDir = options.OutDir;
        var declarationDir = options.DeclarationDir;

        // Try and expand the prefix to include any path from the fragment so that we can limit the readDirectory call
        string expandedPrefixDirectory = fragmentHasPath
            ? TsPathUtil.CombinePaths(normalizedPrefixDirectory, normalizedPrefixBase + fragmentDirectory)
            : normalizedPrefixDirectory;
        // Need to normalize after combining: If we combinePaths("a", "../b"), we want "b" and not "a/../b".
        var baseDirectory = packageDirectory.ResolveDirectory(expandedPrefixDirectory);

        RootedDirectoryPath possibleInputBaseDirectoryForOutDir = default;
        RootedDirectoryPath possibleInputBaseDirectoryForDeclarationDir = default;
        if (isImports)
        {
            if (!outDir.IsEmpty)
            {
                possibleInputBaseDirectoryForOutDir = getPossibleOriginalInputPathWithoutChangingExt(baseDirectory, caseSensitivity, outDir, program);
            }
            if (!declarationDir.IsEmpty)
            {
                possibleInputBaseDirectoryForDeclarationDir = getPossibleOriginalInputPathWithoutChangingExt(baseDirectory, caseSensitivity, declarationDir, program);
            }
        }

        string normalizedSuffix = TsPathUtil.NormalizePath(suffix);

        List<string> matchingSuffixes = [];
        if (normalizedSuffix != "")
        {
            string declarationExtension = TsPathUtil.GetDeclarationEmitExtensionForPath("_" + normalizedSuffix);
            if (declarationExtension != "")
            {
                matchingSuffixes.Add(TsPathUtil.ChangeExtension(normalizedSuffix, declarationExtension));
            }
            foreach (string ext in TsPathUtil.GetPossibleOriginalInputExtensionForExtension("_" + normalizedSuffix) ?? [])
            {
                matchingSuffixes.Add(TsPathUtil.ChangeExtension(normalizedSuffix, ext));
            }
        }
        matchingSuffixes.Add(normalizedSuffix);

        // If we have a suffix, then we read the directory all the way down to avoid returning completions for
        // directories that don't contain files that would match the suffix. A previous comment here was concerned
        // about the case where `normalizedSuffix` includes a `?` character, which should be interpreted literally,
        // but will match any single character as part of the `include` pattern in `tryReadDirectory`. This is not
        // a problem, because (in the extremely unusual circumstance where the suffix has a `?` in it) a `?`
        // interpreted as "any character" can only return *too many* results as compared to the literal
        // interpretation, so we can filter those superfluous results out via `trimPrefixAndSuffix` as we've always
        // done.
        string[] includeGlobs = allFilesOfDirectory;
        if (normalizedSuffix != "")
        {
            includeGlobs = new string[matchingSuffixes.Count];
            for (int i = 0; i < includeGlobs.Length; i++)
            {
                includeGlobs[i] = "**/*" + matchingSuffixes[i];
            }
        }

        bool isExportsOrImportsWildcard = (isExports || isImports) && pattern.EndsWith("/*", StringComparison.Ordinal);

        string trimPrefixAndSuffix(string path, string prefixStr)
        {
            foreach (string suffix in matchingSuffixes)
            {
                string inner = withoutStartAndEnd(TsPathUtil.NormalizePath(path), prefixStr, suffix);
                if (inner == null)
                {
                    continue;
                }
                return removeLeadingDirectorySeparator(inner);
            }
            return "";
        }

        void getMatchesWithPrefix(RootedDirectoryPath directory)
        {
            string completePrefix = fragmentHasPath
                ? directory.AsString()
                : TsPathUtil.EnsureTrailingDirectorySeparator(directory.AsString()) + normalizedPrefixBase;

            foreach (var match in ReadDirectory(directory, extensionOptions.extensionsToSearch, includeGlobs) ?? [])
            {
                if (!extensionOptions.shouldIncludeFile(match, program))
                {
                    continue;
                }
                string trimmedWithPattern = trimPrefixAndSuffix(match.AsString(), completePrefix);
                if (trimmedWithPattern != "")
                {
                    if (containsSlash(trimmedWithPattern))
                    {
                        var pathComponents = TsPathUtil.GetPathComponents(removeLeadingDirectorySeparator(trimmedWithPattern));
                        if (pathComponents.Length > 1)
                        {
                            result.Add(new moduleCompletionNameAndKind(pathComponents[1], moduleCompletionKind.Directory));
                        }
                    }
                    else
                    {
                        var (name, extension) = getFilenameWithExtensionOption(trimmedWithPattern, program, extensionOptions, isExportsOrImportsWildcard);
                        if (extension == "")
                        {
                            extension = getFileExtension(match.AsString());
                        }
                        result.Add(new moduleCompletionNameAndKind(name, moduleCompletionKind.File, extension));
                    }
                }
            }
        }

        void getDirectoryMatches(RootedDirectoryPath directoryName)
        {
            foreach (string dir in GetDirectories(directoryName) ?? [])
            {
                if (dir != "node_modules")
                {
                    result.Add(new moduleCompletionNameAndKind(dir, moduleCompletionKind.Directory));
                }
            }
        }

        getMatchesWithPrefix(baseDirectory);

        if (!possibleInputBaseDirectoryForOutDir.IsEmpty)
        {
            getMatchesWithPrefix(possibleInputBaseDirectoryForOutDir);
        }
        if (!possibleInputBaseDirectoryForDeclarationDir.IsEmpty)
        {
            getMatchesWithPrefix(possibleInputBaseDirectoryForDeclarationDir);
        }

        // If we had a suffix, we already recursively searched for all possible files that could match
        // it and returned the directories leading to those files. Otherwise, assume any directory could
        // have something valid to import.
        if (normalizedSuffix == "")
        {
            getDirectoryMatches(baseDirectory);
            if (!possibleInputBaseDirectoryForOutDir.IsEmpty)
            {
                getDirectoryMatches(possibleInputBaseDirectoryForOutDir);
            }
            if (!possibleInputBaseDirectoryForDeclarationDir.IsEmpty)
            {
                getDirectoryMatches(possibleInputBaseDirectoryForDeclarationDir);
            }
        }
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool containsSlash(string fragment) => fragment.Contains('/');

    internal static string withoutStartAndEnd(string s, string start, string end)
    {
        if (s.StartsWith(start, StringComparison.Ordinal) && s.EndsWith(end, StringComparison.Ordinal) && s.Length >= start.Length + end.Length)
        {
            return s[start.Length..^end.Length];
        }
        return null;
    }

    internal static string removeLeadingDirectorySeparator(string path) => trimPrefix(path, "/");

    internal static RootedDirectoryPath getPossibleOriginalInputPathWithoutChangingExt(
        RootedDirectoryPath filePath,
        CaseSensitivity caseSensitivity,
        RootedDirectoryPath outputDir,
        Compiling.Program program)
    {
        if (!outputDir.IsEmpty)
        {
            var (relativePath, ok) = caseSensitivity.RelativePathFromPath(outputDir, filePath.AsPath());
            if (!ok)
            {
                return filePath;
            }
            return program.CommonSourceDirectory().ResolveRelativeDirectory(relativePath);
        }
        return filePath;
    }

    internal static (string name, string extension) getFilenameWithExtensionOption(
        string name,
        Compiling.Program program,
        extensionOptions extensionOptions,
        bool isExportsOrImportsWildcard)
    {
        string nonJSResult = ModuleSpecifiersUtil.TryGetRealFileNameForNonJSDeclarationFileName(name);
        if (nonJSResult != "")
        {
            return (nonJSResult, TsPathUtil.TryGetExtensionFromPath(nonJSResult));
        }
        if (extensionOptions.referenceKind == referenceKind.FileName)
        {
            return (name, TsPathUtil.TryGetExtensionFromPath(name));
        }

        var allowedEndings = ModuleSpecifiersUtil.GetAllowedEndingsInPreferredOrder(
            new ModuleSpecifiers.UserPreferences { ImportModuleSpecifierEnding = extensionOptions.endingPreference },
            program,
            program.Options(),
            extensionOptions.importingSourceFile,
            "" /*oldImportSpecifier*/,
            extensionOptions.resolutionMode);

        // The first allowed ending is all that matters below.
        ModuleSpecifierEnding? firstEnding = null;
        foreach (var e in allowedEndings)
        {
            // If we're completing `import {} from "foo/|"` and subpaths are available via `"exports": { "./*": "./src/*" }`,
            // the completion must be a (potentially extension-swapped) file name. Dropping extensions and index files is not allowed.
            if (!isExportsOrImportsWildcard || e != ModuleSpecifierEnding.Minimal && e != ModuleSpecifierEnding.Index)
            {
                firstEnding = e;
                break;
            }
        }

        if (firstEnding == ModuleSpecifierEnding.TsExtension &&
            TsPathUtil.FileExtensionIsOneOf(name, TsPathUtil.SupportedTSImplementationExtensions))
        {
            return (name, TsPathUtil.TryGetExtensionFromPath(name));
        }

        if (!isExportsOrImportsWildcard &&
            firstEnding is ModuleSpecifierEnding.Minimal or ModuleSpecifierEnding.Index &&
            TsPathUtil.FileExtensionIsOneOf(name, [TsPathUtil.ExtensionJs, TsPathUtil.ExtensionJsx, TsPathUtil.ExtensionTs, TsPathUtil.ExtensionTsx, TsPathUtil.ExtensionDts]))
        {
            return (TsPathUtil.RemoveFileExtension(name), TsPathUtil.TryGetExtensionFromPath(name));
        }

        string outputExtension = ModuleUtil.TryGetJSExtensionForFile(name, program.Options());
        if (outputExtension != "")
        {
            return (TsPathUtil.ChangeExtension(name, outputExtension), outputExtension);
        }
        return (name, TsPathUtil.TryGetExtensionFromPath(name));
    }

    internal static Node walkUpParentheses(Node node) => node.Kind switch
    {
        Kind.ParenthesizedType => WalkUpParenthesizedTypes(node),
        Kind.ParenthesizedExpression => WalkUpParenthesizedExpressions(node),
        _ => node,
    };

    internal static List<Type> getStringLiteralTypes(Type t, Checker typeChecker)
    {
        List<Type> types = [];
        getStringLiteralTypes(t, [], typeChecker, types);
        return types;
    }

    // Go returns a slice for each constituent and appends them.
    internal static void getStringLiteralTypes(Type t, HashSet<string> uniques, Checker typeChecker, List<Type> result)
    {
        if (t == null)
        {
            return;
        }
        t = skipConstraint(t, typeChecker);
        if (t.IsUnion())
        {
            foreach (var elementType in t.Types())
            {
                getStringLiteralTypes(elementType, uniques, typeChecker, result);
            }
            return;
        }
        if (t.IsStringLiteral() && !t.IsEnumLiteral() && uniques.Add((string)t.AsLiteralType().Value()))
        {
            result.Add(t);
        }
    }

    internal static List<string> getAlreadyUsedTypesInStringLiteralUnion(Node union, Node current)
    {
        List<string> values = [];
        foreach (var typeNode in union.AsUnionTypeNode().Types?.Nodes ?? [])
        {
            if (typeNode != current && IsLiteralTypeNode(typeNode) &&
                IsStringLiteral(typeNode.AsLiteralTypeNode().Literal))
            {
                values.Add(typeNode.AsLiteralTypeNode().Literal.Text());
            }
        }
        return values;
    }

    internal static bool hasIndexSignature(Type t, Checker typeChecker) =>
        typeChecker.GetStringIndexType(t) != null || typeChecker.GetNumberIndexType(t) != null;

    /// <summary>
    /// Matches
    ///
    ///	require(""
    ///	require("")
    /// </summary>
    internal static bool isRequireCallArgument(Node node) =>
        IsCallExpression(node.Parent) && node.Parent.Arguments() is { Length: > 0 } arguments && arguments[0] == node &&
        IsIdentifier(node.Parent.Expression()) && node.Parent.Expression().Text() == "require";

    internal static ScriptElementKindModifier kindModifiersFromExtension(string extension) => extension switch
    {
        TsPathUtil.ExtensionDts => ScriptElementKindModifier.Dts,
        TsPathUtil.ExtensionJs => ScriptElementKindModifier.Js,
        TsPathUtil.ExtensionJson => ScriptElementKindModifier.Json,
        TsPathUtil.ExtensionJsx => ScriptElementKindModifier.Jsx,
        TsPathUtil.ExtensionTs => ScriptElementKindModifier.Ts,
        TsPathUtil.ExtensionTsx => ScriptElementKindModifier.Tsx,
        TsPathUtil.ExtensionDmts => ScriptElementKindModifier.Dmts,
        TsPathUtil.ExtensionMjs => ScriptElementKindModifier.Mjs,
        TsPathUtil.ExtensionMts => ScriptElementKindModifier.Mts,
        TsPathUtil.ExtensionDcts => ScriptElementKindModifier.Dcts,
        TsPathUtil.ExtensionCjs => ScriptElementKindModifier.Cjs,
        TsPathUtil.ExtensionCts => ScriptElementKindModifier.Cts,
        TsPathUtil.ExtensionTsBuildInfo => throw new InvalidOperationException($"Extension {TsPathUtil.ExtensionTsBuildInfo} is unsupported."),
        _ => ScriptElementKindModifier.None,
    };

    internal static completionsFromTypes getStringLiteralCompletionsFromSignature(Node call, Node arg, int argumentIndex, int argumentCount, Checker typeChecker)
    {
        bool isNewIdentifier = false;
        HashSet<string> uniques = [];
        var editingArgument = arg;
        bool isJsx = IsJsxOpeningLikeElement(call);
        if (isJsx)
        {
            editingArgument = FindAncestor(arg.Parent, IsJsxAttribute)
                ?? throw new InvalidOperationException("Expected jsx opening-like element to have a jsx attribute as ancestor.");
        }
        List<Type> types = [];
        foreach (var candidate in typeChecker.GetCandidateSignaturesForStringLiteralCompletions(call, editingArgument) ?? [])
        {
            if (!candidate.HasRestParameter() && argumentCount > (candidate.Parameters()?.Length ?? 0))
            {
                continue;
            }
            var t = typeChecker.GetTypeParameterAtPosition(candidate, argumentIndex);
            if (isJsx)
            {
                var propType = typeChecker.GetTypeOfPropertyOfType(t, editingArgument.AsJsxAttribute().Name().Text());
                if (propType != null)
                {
                    t = propType;
                }
            }
            isNewIdentifier = isNewIdentifier || t.IsString();
            getStringLiteralTypes(t, uniques, typeChecker, types);
        }
        if (types.Count > 0)
        {
            return new completionsFromTypes(types, isNewIdentifier);
        }
        return null;
    }
}

public sealed partial class LanguageService
{
    private LspCompletionItem getStringLiteralCompletionDetails(
        Context ctx,
        Checker checker,
        LspCompletionItem item,
        string name,
        SourceFile file,
        int position,
        Node contextToken,
        MarkupKind docFormat)
    {
        if (contextToken == null || !IsStringLiteralLike(contextToken))
        {
            return item;
        }
        var completions = getStringLiteralCompletionEntries(file, contextToken, position, checker);
        if (completions == null)
        {
            return item;
        }
        return stringLiteralCompletionDetails(item, name, contextToken, position, completions, checker, docFormat);
    }

    private LspCompletionItem stringLiteralCompletionDetails(
        LspCompletionItem item,
        string name,
        Node location,
        int position,
        stringLiteralCompletions completion,
        Checker checker,
        MarkupKind docFormat)
    {
        if (completion.fromPaths != null)
        {
            // Path completions have eagerly-resolved details so the client can show an accurate icon
            // for items of file kind based on the file extension provided in the item detail.
            return item;
        }
        if (completion.fromProperties is { } properties)
        {
            foreach (var symbol in properties.symbols)
            {
                if (symbol.Name() == name)
                {
                    return createCompletionDetailsForSymbol(item, symbol, checker, location, position, docFormat);
                }
            }
        }
        else if (completion.fromTypes is { } types)
        {
            foreach (var t in types.types)
            {
                if ((string)t.AsLiteralType().Value() == name)
                {
                    return createCompletionDetails(item, name, "" /*documentation*/, docFormat);
                }
            }
        }
        return item;
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isInReferenceComment(SourceFile file, int position)
    {
        if (isInComment(file, position, AstNavUtil.GetTokenAtPosition(file, position)) is not { } commentRange)
        {
            return false;
        }
        return hasTripleSlashPrefix(file.Text().AsSpan(commentRange.Pos(), commentRange.End() - commentRange.Pos()));
    }

    internal static bool hasTripleSlashPrefix(ReadOnlySpan<char> commentText) =>
        commentText.StartsWith("///") && commentText[3..].TrimStart().StartsWith("<");

    /// <summary>
    /// Matches a triple slash reference directive with an incomplete string literal for its path.
    /// Used to determine if the caret is currently within the string literal and capture the literal
    /// fragment for completions.
    /// For example, this matches
    ///
    /// /// &lt;reference path="fragment
    ///
    /// but not
    ///
    /// /// &lt;reference path="fragment"
    ///
    /// Returns (prefix, kind, toComplete, ok) where:
    ///   - prefix is everything up to and including the opening quote
    ///   - kind is either "path" or "types"
    ///   - toComplete is the fragment after the opening quote
    ///   - ok indicates whether the match was successful
    /// </summary>
    internal static (string prefix, string kind, string toComplete, bool ok) parseTripleSlashDirectiveFragment(string text)
    {
        ReadOnlySpan<char> rest = text;
        if (!rest.StartsWith("///"))
        {
            return default;
        }

        rest = trimLeftWhiteSpaceLike(rest["///".Length..]);

        // <reference
        if (!rest.StartsWith("<reference"))
        {
            return default;
        }
        rest = rest["<reference".Length..];

        // UTF16: Go looks at the first byte only.
        if (rest.Length == 0 || !StringUtil.IsWhiteSpaceLike(rest[0]))
        {
            return default;
        }
        rest = trimLeftWhiteSpaceLike(rest);

        // path or types
        string kind;
        if (rest.StartsWith("path"))
        {
            kind = "path";
        }
        else if (rest.StartsWith("types"))
        {
            kind = "types";
        }
        else
        {
            return default;
        }
        rest = rest[kind.Length..];

        // Skip optional whitespace, then must have "="
        rest = trimLeftWhiteSpaceLike(rest);
        if (!rest.StartsWith('='))
        {
            return default;
        }
        rest = rest[1..];

        // Skip optional whitespace, then must have opening quote (' or ")
        rest = trimLeftWhiteSpaceLike(rest);
        if (rest.Length == 0 || (rest[0] != '\'' && rest[0] != '"'))
        {
            return default;
        }
        rest = rest[1..];

        // The toComplete part is everything after the opening quote
        if (rest.ContainsAny('\'', '"'))
        {
            return default;
        }
        return (text[..^rest.Length], kind, rest.ToString(), true);

        static ReadOnlySpan<char> trimLeftWhiteSpaceLike(ReadOnlySpan<char> s)
        {
            while (s.Length > 0 && StringUtil.IsWhiteSpaceLike(s[0]))
            {
                s = s[1..];
            }
            return s;
        }
    }
}

public sealed partial class LanguageService
{
    private pathCompletions getTripleSlashReferenceCompletions(SourceFile file, int position, Compiling.Program program)
    {
        var compilerOptions = program.Options();
        var token = AstNavUtil.GetTokenAtPosition(file, position);

        CommentRange? foundRange = null;
        foreach (var commentRange in ScannerUtil.GetLeadingCommentRanges(null, file.Text(), token.Pos()))
        {
            if (position >= commentRange.Pos() && position <= commentRange.End())
            {
                foundRange = commentRange;
                break;
            }
        }
        if (foundRange is not { } found)
        {
            return null;
        }

        string text = file.Text()[found.Pos()..position];
        var (prefix, kind, toComplete, ok) = parseTripleSlashDirectiveFragment(text);
        if (!ok)
        {
            return null;
        }
        (var replacementSpan, ok) = pathCompletionReplacementSpan(file, getDirectoryFragmentRange(toComplete, found.Pos() + prefix.Length));
        if (!ok)
        {
            return null;
        }

        var scriptDirectory = file.FileName().Directory();

        var result = new moduleCompletionNameAndKindSet();
        switch (kind)
        {
            case "path":
                getCompletionEntriesForDirectoryFragment(
                    toComplete,
                    scriptDirectory,
                    getExtensionOptions(compilerOptions, referenceKind.FileName, file, ResolutionMode.None, null /*checker*/),
                    program,
                    true /*moduleSpecifierIsRelative*/,
                    file.PathKey(),
                    result);
                break;
            case "types":
                getCompletionEntriesFromTypings(
                    program,
                    scriptDirectory,
                    getFragmentDirectory(toComplete),
                    getExtensionOptions(compilerOptions, referenceKind.ModuleSpecifier, file, ResolutionMode.None, null /*checker*/),
                    result);
                break;
        }
        // Triple-slash directive values cannot contain their own quote character.
        var entries = toPathCompletions(result.values());
        char quoteChar = prefix[^1];
        entries.RemoveAll(entry => entry.name.Contains(quoteChar));

        return new pathCompletions(entries, replacementSpan);
    }
}

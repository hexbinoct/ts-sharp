// Ported from TypeScript v7.1.2: tsc/internal/ls/symbols.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;
using SymbolKind = TsSharp.Lsp.LsProto.SymbolKind;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    public (DocumentSymbolResponse, Exception) ProvideDocumentSymbols(Context ctx, DocumentUri documentURI)
    {
        var (_, file) = getProgramAndFile(documentURI);
        var symbols = new List<DocumentSymbol>();
        var seen = new HashSet<(string name, SymbolKind kind, Range rng)>();
        foreach (var projection in (ReadOnlySpan<SourceFile>)[file, .. file.SupplementalSourceFiles() ?? []])
        {
            foreach (var symbol in getDocumentSymbolsForChildren(ctx, projection, projection))
            {
                if (seen.Add((symbol.Name, symbol.Kind, symbol.Range)))
                {
                    symbols.Add(symbol);
                }
            }
        }
        if (LsProtoUtil.GetClientCapabilities(ctx).TextDocument.DocumentSymbol.HierarchicalDocumentSymbolSupport)
        {
            return (symbols.ToArray(), null);
        }
        // Client doesn't support hierarchical document symbols, return flat SymbolInformation array
        return (flattenDocumentSymbols(symbols.ToArray(), documentURI), null);
    }

    /// <summary>getDocumentSymbolInformations converts hierarchical DocumentSymbols to a flat SymbolInformation array</summary>
    internal SymbolInformation[] getDocumentSymbolInformations(Context ctx, SourceFile file, DocumentUri documentURI) =>
        flattenDocumentSymbols(getDocumentSymbolsForChildren(ctx, file, file), documentURI);

    private static SymbolInformation[] flattenDocumentSymbols(DocumentSymbol[] docSymbols, DocumentUri documentURI)
    {
        // Flatten the hierarchy
        var result = new List<SymbolInformation>();
        flatten(docSymbols, null);
        return result.ToArray();

        void flatten(DocumentSymbol[] symbols, string containerName)
        {
            foreach (var symbol in symbols)
            {
                result.Add(new SymbolInformation
                {
                    Name = symbol.Name,
                    Kind = symbol.Kind,
                    Location = new Location(documentURI, symbol.Range),
                    ContainerName = containerName,
                    Tags = symbol.Tags,
                    Deprecated = symbol.Deprecated,
                });

                // Recursively flatten children with this symbol as container
                if (symbol.Children is { Length: > 0 } children)
                {
                    flatten(children, symbol.Name);
                }
            }
        }
    }

    internal DocumentSymbol[] getDocumentSymbolsForChildren(Context ctx, Node node, SourceFile file)
    {
        var collector = new documentSymbolCollector(this, ctx, file);
        node.ForEachChild(ref collector);
        return mergeExpandos(collector.symbols.ToArray());
    }

    /// <summary>Go: the locals and closures of <c>getDocumentSymbolsForChildren</c>.</summary>
    private struct documentSymbolCollector(LanguageService l, Context ctx, SourceFile file) : INodeVisitor
    {
        public List<DocumentSymbol> symbols = [];
        private HashSet<string> expandoTargets = [];

        private readonly void addSymbolForNode(Node node, Node name = null, DocumentSymbol[] children = null)
        {
            if ((node.Flags & NodeFlags.Reparsed) == 0 && l.newDocumentSymbol(node, name, children) is { } symbol)
            {
                symbols.Add(symbol);
            }
        }

        private DocumentSymbol[] getSymbolsForChildren(Node node)
        {
            if (node == null)
            {
                return [];
            }
            var (saveSymbols, saveExpandoTargets) = (symbols, expandoTargets);
            (symbols, expandoTargets) = ([], []);
            node.ForEachChild(ref this);
            var result = symbols.ToArray();
            (symbols, expandoTargets) = (saveSymbols, saveExpandoTargets);
            return result;
        }

        private DocumentSymbol[] getSymbolsForNode(Node node)
        {
            if (node == null)
            {
                return [];
            }
            var saveSymbols = symbols;
            symbols = [];
            Visit(node);
            var result = symbols.ToArray();
            symbols = saveSymbols;
            return result;
        }

        public bool Visit(Node node)
        {
            if (ctx.Err() != null)
            {
                return true;
            }
            if ((node.Flags & NodeFlags.Reparsed) == 0)
            {
                foreach (var jsdoc in node.JSDoc(file) ?? [])
                {
                    if (jsdoc.AsJSDoc().Tags is not { } tagList)
                    {
                        continue;
                    }
                    foreach (var tag in tagList.Nodes)
                    {
                        if (IsJSDocTypedefTag(tag) || IsJSDocCallbackTag(tag))
                        {
                            addSymbolForNode(tag);
                        }
                    }
                }
            }
            if (node.Parent.Kind == Kind.SourceFile && IsImportOrImportEqualsDeclaration(node))
            {
                return false;
            }
            switch (node.Kind)
            {
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                case Kind.InterfaceDeclaration:
                case Kind.EnumDeclaration:
                    if (IsClassLike(node) && GetDeclarationName(node) is not "" and var className)
                    {
                        expandoTargets.Add(className);
                    }
                    addSymbolForNode(node, children: getSymbolsForChildren(node));
                    break;
                case Kind.ModuleDeclaration:
                    addSymbolForNode(node, children: getSymbolsForChildren(getInteriorModule(node)));
                    break;
                case Kind.Constructor:
                    addSymbolForNode(node, children: getSymbolsForChildren(node.Body()));
                    foreach (var param in node.Parameters() ?? [])
                    {
                        if (IsParameterPropertyDeclaration(param, node))
                        {
                            addSymbolForNode(param);
                        }
                    }
                    break;
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                case Kind.ArrowFunction:
                case Kind.MethodDeclaration:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                    if (GetDeclarationName(node) is not "" and var declName)
                    {
                        expandoTargets.Add(declName);
                    }
                    addSymbolForNode(node, children: getSymbolsForChildren(node.Body()));
                    break;
                case Kind.VariableDeclaration:
                case Kind.BindingElement:
                case Kind.PropertyAssignment:
                case Kind.PropertyDeclaration:
                    if (node.Name() is { } nodeName)
                    {
                        if (IsBindingPattern(nodeName))
                        {
                            Visit(nodeName);
                        }
                        else
                        {
                            addSymbolForNode(node, children: getSymbolsForChildren(node.Initializer()));
                        }
                    }
                    break;
                case Kind.SpreadAssignment:
                    addSymbolForNode(node, node.Expression());
                    break;
                case Kind.MethodSignature:
                case Kind.PropertySignature:
                case Kind.CallSignature:
                case Kind.ConstructSignature:
                case Kind.IndexSignature:
                case Kind.EnumMember:
                case Kind.ShorthandPropertyAssignment:
                case Kind.TypeAliasDeclaration:
                case Kind.ImportEqualsDeclaration:
                case Kind.ExportSpecifier:
                    addSymbolForNode(node);
                    break;
                case Kind.ImportClause:
                    // Handle default import case e.g.:
                    //    import d from "mod";
                    if (node.Name() is { } importName)
                    {
                        addSymbolForNode(importName, importName);
                    }
                    // Handle named bindings in imports e.g.:
                    //    import * as NS from "mod";
                    //    import {a, b as B} from "mod";
                    if (node.AsImportClause().NamedBindings is { } namedBindings)
                    {
                        if (namedBindings.Kind == Kind.NamespaceImport)
                        {
                            addSymbolForNode(namedBindings);
                        }
                        else
                        {
                            foreach (var element in namedBindings.Elements() ?? [])
                            {
                                addSymbolForNode(element);
                            }
                        }
                    }
                    break;
                case Kind.BinaryExpression:
                case Kind.CallExpression:
                    // `module.exports = ...`` should be reparsed into a JSExportAssignment,
                    // and `exports.a = ...`` into a CommonJSExport.
                    if (GetAssignmentDeclarationKind(node) is not (JSDeclarationKind.Property or JSDeclarationKind.ObjectDefinePropertyValue)
                        || !visitExpandoAssignment(node))
                    {
                        node.ForEachChild(ref this);
                    }
                    break;
                case Kind.ExportAssignment:
                    if (node.AsExportAssignment().IsExportEquals)
                    {
                        addSymbolForNode(node, children: getSymbolsForNode(node.Expression()));
                    }
                    else
                    {
                        node.ForEachChild(ref this);
                    }
                    break;
                default:
                    node.ForEachChild(ref this);
                    break;
            }
            return false;
        }

        /// <summary>Whether the assignment is to a property of a function or class that we have seen.</summary>
        private bool visitExpandoAssignment(Node node)
        {
            Node target, targetFunction, definition, propertyName;
            // `A.b = ... ` or `A.prototype.b = ...`
            if (IsBinaryExpression(node))
            {
                var binaryExpr = node.AsBinaryExpression();
                target = binaryExpr.Left;
                targetFunction = target.Expression();
                definition = binaryExpr.Right;
                propertyName = IsPropertyAccessExpression(target)
                    ? target.Name() // `A.b` or `A.prototype.b`
                    : target.AsElementAccessExpression().ArgumentExpression; // `A["b"]` or `A.prototype["b"]`
            }
            else
            {
                // `Object.defineProperty(A, "b", {...})`
                var args = node.Arguments();
                targetFunction = args[0];
                target = args[1];
                propertyName = target;
                definition = args[2];
            }
            if (isPrototypeExpando(targetFunction))
            {
                targetFunction = targetFunction.Expression();
                // If we see a prototype assignment, start tracking the target as an expando target.
                if (IsIdentifier(targetFunction))
                {
                    expandoTargets.Add(targetFunction.Text());
                }
            }
            if (!IsIdentifier(targetFunction) || !expandoTargets.Contains(targetFunction.Text()))
            {
                return false;
            }

            var (saveSymbols, saveExpandoTargets) = (symbols, expandoTargets);
            (symbols, expandoTargets) = ([], []);
            addSymbolForNode(target, propertyName, getSymbolsForNode(definition));
            var result = symbols.ToArray();
            (symbols, expandoTargets) = (saveSymbols, saveExpandoTargets);
            addSymbolForNode(node, targetFunction, result);
            return true;
        }
    }

    private DocumentSymbol newDocumentSymbol(Node node, Node name, DocumentSymbol[] children)
    {
        var file = GetSourceFileOfNode(node);
        int nodeStartPos = ScannerUtil.SkipTrivia(file.Text(), node.Pos());
        name ??= GetNameOfDeclaration(node);
        string text;
        int nameStartPos, nameEndPos;
        if (IsModuleDeclaration(node) && !IsAmbientModule(node))
        {
            text = getModuleName(node);
            nameStartPos = ScannerUtil.SkipTrivia(file.Text(), name.Pos());
            nameEndPos = getInteriorModule(node).Name().End();
        }
        else if (IsAnyExportAssignment(node) && node.AsExportAssignment().IsExportEquals)
        {
            text = "export=";
            if (!NodeIsMissing(name))
            {
                nameStartPos = ScannerUtil.SkipTrivia(file.Text(), name.Pos());
                nameEndPos = name.End();
            }
            else
            {
                nameStartPos = nodeStartPos;
                nameEndPos = node.End();
            }
        }
        else if (name != null)
        {
            text = getTextOfName(name);
            nameStartPos = Math.Max(ScannerUtil.SkipTrivia(file.Text(), name.Pos()), nodeStartPos);
            nameEndPos = Math.Max(name.End(), nodeStartPos);
        }
        else
        {
            text = getUnnamedNodeLabel(node);
            nameStartPos = nodeStartPos;
            nameEndPos = nodeStartPos;
        }
        if (text == "")
        {
            return null;
        }
        string truncatedText = StringUtil.TruncateByRunes(text, maxLength);
        if (truncatedText.Length < text.Length)
        {
            text = truncatedText + "...";
        }
        var (selectionRange, selectionFidelity) = converters.ToLSPRangeForFeature(file, new TextRange(nameStartPos, nameEndPos), Feature.DocumentSymbols);
        if (!selectionFidelity.IsSingleSegment())
        {
            return null;
        }
        var (symbolRange, rangeFidelity) = converters.ToLSPRangeForFeature(file, new TextRange(nodeStartPos, node.End()), Feature.DocumentSymbols);
        return new DocumentSymbol
        {
            Name = text,
            Kind = getSymbolKindFromNode(node),
            Range = rangeFidelity.IsNone() ? selectionRange : symbolRange,
            SelectionRange = selectionRange,
            Children = children ?? [],
        };
    }
}

internal readonly record struct DeclarationInfo(string name, Node declaration, int matchScore);

public static partial class LanguageServiceUtil
{
    internal const int maxLength = 150;

    /// <summary>Target is `f.prototype`.</summary>
    internal static bool isPrototypeExpando(Node target) =>
        IsAccessExpression(target) && GetElementOrPropertyAccessName(target) is { } accessName && accessName.Text() == "prototype";

    /// <summary>
    /// Merges expando symbols into their target symbols, and namespaces of same name.
    /// Modifies the input array.
    /// </summary>
    internal static DocumentSymbol[] mergeExpandos(DocumentSymbol[] symbols)
    {
        if (symbols.Length == 0)
        {
            return symbols;
        }
        // Collect symbols that can be an expando target.
        var nameToExpandoTargetIndex = new MultiMap<string, int>();
        // Collect namespaces.
        var nameToNamespaceIndex = new Dictionary<string, int>();
        for (int i = 0; i < symbols.Length; i++)
        {
            var symbol = symbols[i];
            if (isAnonymousName(symbol.Name))
            {
                continue;
            }
            if (symbol.Kind is SymbolKind.Class or SymbolKind.Function or SymbolKind.Variable)
            {
                nameToExpandoTargetIndex.Add(symbol.Name, i);
            }
            if (symbol.Kind == SymbolKind.Namespace)
            {
                nameToNamespaceIndex.TryAdd(symbol.Name, i);
            }
        }
        for (int i = 0; i < symbols.Length; i++)
        {
            var symbol = symbols[i];
            symbol.Children = mergeExpandos(symbol.Children);

            // Anonymous symbols never merge.
            if (isAnonymousName(symbol.Name))
            {
                continue;
            }

            // Merge expandos.
            if (symbol.Kind == SymbolKind.Property && nameToExpandoTargetIndex.Get(symbol.Name) is { } symbolsWithSameName)
            {
                for (int j = symbolsWithSameName.Count - 1; j >= 0; j--)
                {
                    mergeChildren(symbols[symbolsWithSameName[j]], symbol);
                    // Mark this symbol as merged.
                    symbols[i] = null;
                }
            }
            // Merge namespaces.
            if (symbol.Kind == SymbolKind.Namespace && nameToNamespaceIndex[symbol.Name] is var targetIndex && targetIndex != i)
            {
                mergeChildren(symbols[targetIndex], symbol);
                // Mark this symbol as merged.
                symbols[i] = null;
            }
        }
        return Array.FindAll(symbols, static symbol => symbol != null);
    }

    private static void mergeChildren(DocumentSymbol target, DocumentSymbol source)
    {
        target.Children = mergeExpandos([.. target.Children, .. source.Children]);
        GoSort.SortFunc(target.Children.AsSpan(), static (a, b) => LsProtoUtil.CompareRanges(a.Range, b.Range));
    }

    /// <summary>See `getUnnamedNodeLabel`.</summary>
    private static bool isAnonymousName(string name) =>
        name is "<function>" or "<class>" or "export=" or "default" or "constructor" or "()" or "new()" or "[]"
        || name.EndsWith(") callback", StringComparison.Ordinal);

    internal static string getTextOfName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.NumericLiteral:
                return node.Text();
            case Kind.StringLiteral:
                return "\"" + PrinterUtil.EscapeString(node.Text(), QuoteChar.DoubleQuote) + "\"";
            case Kind.NoSubstitutionTemplateLiteral:
                return "`" + PrinterUtil.EscapeString(node.Text(), QuoteChar.Backtick) + "`";
            case Kind.ComputedPropertyName when IsStringOrNumericLiteralLike(node.Expression()):
                return getTextOfName(node.Expression());
        }
        return ScannerUtil.GetTextOfNode(node);
    }

    internal static string getUnnamedNodeLabel(Node node)
    {
        if (WalkUpParenthesizedExpressions(node.Parent) is { } parent && IsExportAssignment(parent))
        {
            return parent.AsExportAssignment().IsExportEquals ? "export=" : "default";
        }
        switch (node.Kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
                if ((node.ModifierFlags() & ModifierFlags.Default) != 0)
                {
                    return "default";
                }
                if (IsCallExpression(node.Parent) && getCallExpressionName(node.Parent.Expression()) is not "" and var name)
                {
                    name = cleanCallbackText(name);
                    // UTF16: the limit is one of UTF-8 bytes, and decides what the user sees.
                    return Encoding.UTF8.GetByteCount(name) > maxLength
                        ? name + " callback"
                        : name + "(" + cleanCallbackText(getCallExpressionLiteralArgs(node.Parent)) + ") callback";
                }
                return "<function>";
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return (node.ModifierFlags() & ModifierFlags.Default) != 0 ? "default" : "<class>";
            case Kind.Constructor:
                return "constructor";
            case Kind.CallSignature:
                return "()";
            case Kind.ConstructSignature:
                return "new()";
            case Kind.IndexSignature:
                return "[]";
        }
        return "";
    }

    private static string getCallExpressionName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
                return node.Text();
            case Kind.PropertyAccessExpression:
                string left = getCallExpressionName(node.Expression());
                string right = getCallExpressionName(node.Name());
                return left != "" ? left + "." + right : right;
        }
        return "";
    }

    private static string getCallExpressionLiteralArgs(Node callExpr)
    {
        var parts = new List<string>();
        foreach (var arg in callExpr.Arguments() ?? [])
        {
            if (IsStringLiteralLike(arg) || IsTemplateExpression(arg))
            {
                parts.Add(ScannerUtil.GetTextOfNode(arg));
            }
        }
        return string.Join(", ", parts);
    }

    private static string cleanCallbackText(string text)
    {
        string truncated = StringUtil.TruncateByRunes(text, maxLength);
        if (truncated.Length < text.Length)
        {
            text = truncated + "...";
        }
        return string.Concat(text.Split(['\n', '\r', '\u2028', '\u2029']));
    }

    internal static Node getInteriorModule(Node node)
    {
        while (node.Body() is { } body && IsModuleDeclaration(body))
        {
            node = body;
        }
        return node;
    }

    internal static string getModuleName(Node node)
    {
        string result = node.Name().Text();
        while (node.Body() is { } body && IsModuleDeclaration(body))
        {
            node = body;
            result = result + "." + node.Name().Text();
        }
        return result;
    }

    public static (WorkspaceSymbolResponse, Exception) ProvideWorkspaceSymbols(Context ctx, Program[] programs, Converters converters, UserPreferences preferences, string query)
    {
        bool excludeLibrarySymbols = preferences.ExcludeLibrarySymbolsInNavTo.IsTrue();
        // Obtain set of non-declaration source files from all active programs.
        var sourceFiles = new Dictionary<PathKey, SourceFile>();
        foreach (var program in programs)
        {
            foreach (var sourceFile in program.SourceFiles())
            {
                if ((program.HasTSFile() || !sourceFile.IsDeclarationFile) && !shouldExcludeFile(sourceFile, program, excludeLibrarySymbols))
                {
                    sourceFiles[sourceFile.PathKey()] = sourceFile;
                }
            }
        }
        // Create DeclarationInfos for all declarations in the source files.
        var infos = new List<DeclarationInfo>();
        foreach (var sourceFile in sourceFiles.Values)
        {
            if (ctx.Err() != null)
            {
                return default;
            }
            foreach (var (name, declarations) in sourceFile.GetDeclarationMap())
            {
                int score = getMatchScore(name, query);
                if (score >= 0)
                {
                    foreach (var declaration in declarations)
                    {
                        infos.Add(new DeclarationInfo(name, declaration, score));
                    }
                }
            }
        }
        // Sort the DeclarationInfos and return the top 256 matches.
        GoSort.SortFunc(infos, compareDeclarationInfos);
        int count = Math.Min(infos.Count, 256);
        var symbols = new List<SymbolInformation>(count);
        for (int i = 0; i < count; i++)
        {
            var info = infos[i];
            var node = info.declaration;
            var sourceFile = GetSourceFileOfNode(node);
            var container = getContainerNode(node);
            // Use the name node's span so that VS selects just the symbol name (matching
            // the TS5 navto behaviour). GetNameOfDeclaration is always non-nil here because
            // computeDeclarationMap only adds declarations whose GetDeclarationName (string
            // form) is non-empty, which implies a name node exists.
            var nameNode = GetNameOfDeclaration(node);
            int nameStart = AstNavUtil.GetStartOfNode(nameNode, sourceFile, false /*includeJsDoc*/);
            var (location, fidelity) = converters.ToLSPLocationForFeature(sourceFile, new TextRange(nameStart, nameNode.End()), Feature.DocumentSymbols);
            if (!fidelity.IsSingleSegment())
            {
                // The name has no counterpart in the original text, so there is nothing to navigate to.
                continue;
            }
            symbols.Add(new SymbolInformation
            {
                Name = info.name,
                Kind = getSymbolKindFromNode(node),
                Location = location,
                ContainerName = container != null && GetDeclarationName(container) is not "" and var containerName ? containerName : null,
            });
        }

        return (symbols.ToArray(), null);
    }

    private static bool shouldExcludeFile(SourceFile file, Program program, bool excludeLibrarySymbols) =>
        excludeLibrarySymbols && (isInsideNodeModules(file.FileName()) || program.IsLibFile(file));

    internal static bool isInsideNodeModules(RootedFilePath fileName) => fileName.ContainsLowercaseDirectorySequence("/node_modules/");

    /// <summary>
    /// Return a score for matching `s` against `pattern`. In order to match, `s` must contain each of the characters in
    /// `pattern` in the same order. Upper case characters in `pattern` must match exactly, whereas lower case characters
    /// in `pattern` match either case in `s`. If `s` doesn't match, -1 is returned. Otherwise, the returned score is the
    /// number of characters in `s` that weren't matched. Thus, zero represents an exact match, and higher values represent
    /// increasingly less specific partial matches.
    /// </summary>
    internal static int getMatchScore(string s, string pattern)
    {
        int score = 0;
        int pos = 0;
        for (int i = 0; i < pattern.Length;)
        {
            int p = CharUtil.CodePointAt(pattern, i, out int size);
            i += size;
            bool exact = CharUtil.IsUpper(p);
            while (true)
            {
                if (pos >= s.Length)
                {
                    return -1;
                }
                int c = CharUtil.CodePointAt(s, pos, out size);
                pos += size;
                if (exact ? c == p : CharUtil.ToLower(c) == CharUtil.ToLower(p))
                {
                    break;
                }
                score++;
            }
        }
        return score;
    }

    /// <summary>
    /// Sort DeclarationInfos by ascending match score, then ascending case insensitive name, then
    /// ascending case sensitive name, and finally by source file name and position.
    /// </summary>
    private static int compareDeclarationInfos(DeclarationInfo d1, DeclarationInfo d2)
    {
        if (d1.matchScore != d2.matchScore)
        {
            return d1.matchScore - d2.matchScore;
        }
        int c = StringUtil.CompareStringsCaseInsensitive(d1.name, d2.name);
        if (c == 0)
        {
            c = StringUtil.CompareCodePoints(d1.name, d2.name);
        }
        if (c != 0)
        {
            return c;
        }
        var s1 = GetSourceFileOfNode(d1.declaration);
        var s2 = GetSourceFileOfNode(d2.declaration);
        return s1 != s2 ? s1.PathKey().CompareTo(s2.PathKey()) : d1.declaration.Pos() - d2.declaration.Pos();
    }

    /// <summary>
    /// getSymbolKindFromNode converts an AST node to an LSP SymbolKind.
    /// Combines getNodeKind with VS Code's fromProtocolScriptElementKind.
    /// </summary>
    internal static SymbolKind getSymbolKindFromNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.SourceFile:
                return IsExternalModule(node.AsSourceFile()) ? SymbolKind.Module : SymbolKind.File;
            case Kind.ModuleDeclaration:
                return SymbolKind.Namespace;
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return SymbolKind.Class;
            case Kind.InterfaceDeclaration:
                return SymbolKind.Interface;
            case Kind.TypeAliasDeclaration:
            case Kind.JSDocTypedefTag:
            case Kind.JSDocCallbackTag:
                return SymbolKind.Class;
            case Kind.EnumDeclaration:
                return SymbolKind.Enum;
            case Kind.VariableDeclaration:
                return SymbolKind.Variable;
            case Kind.ArrowFunction:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
                return SymbolKind.Function;
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return SymbolKind.Property;
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                return SymbolKind.Method;
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.SpreadAssignment:
            case Kind.IndexSignature:
                return SymbolKind.Property;
            case Kind.CallSignature:
                return SymbolKind.Method;
            case Kind.ConstructSignature:
                return SymbolKind.Constructor;
            case Kind.Constructor:
            case Kind.ClassStaticBlockDeclaration:
                return SymbolKind.Constructor;
            case Kind.TypeParameter:
                return SymbolKind.TypeParameter;
            case Kind.EnumMember:
                return SymbolKind.EnumMember;
            case Kind.Parameter:
                return HasSyntacticModifier(node, ModifierFlags.ParameterPropertyModifier) ? SymbolKind.Property : SymbolKind.Variable;
            case Kind.BinaryExpression:
            case Kind.CallExpression:
                return GetAssignmentDeclarationKind(node) is JSDeclarationKind.ThisProperty or JSDeclarationKind.Property or JSDeclarationKind.ObjectDefinePropertyValue
                    ? SymbolKind.Property
                    : SymbolKind.Variable;
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
                // String literals used as property names (e.g., in Object.defineProperty)
                return SymbolKind.Property;
        }
        return SymbolKind.Variable;
    }
}

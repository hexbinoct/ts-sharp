// Ported from TypeScript v7.1.2: tsc/internal/ls/findallreferences.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

// === types for settings ===
internal enum referenceUse
{
    None = 0,
    Other = 1,
    References = 2,
    Rename = 3,
}

internal struct refOptions
{
    // (Go also has findInStrings and findInComments, which nothing reads yet.)
    public referenceUse use; // other, references, rename
    public bool implementations;
    public bool useAliasesForRename; // renamed from providePrefixAndSuffixTextForRename. default: true
}

// === types for results ===

/// <summary>The file that a reference comment, or a module specifier, refers to.</summary>
internal sealed class refInfo
{
    public SourceFile file;
    public RootedFilePath fileName;
    public FileReference? reference;
    public bool unverified;
}

public sealed class SymbolAndEntries
{
    internal readonly Definition definition;
    internal readonly List<ReferenceEntry> references;

    internal SymbolAndEntries(Definition definition, List<ReferenceEntry> references)
    {
        this.definition = definition;
        this.references = references ?? [];
    }

    /// <summary>Go: <c>NewSymbolAndEntries</c>.</summary>
    public SymbolAndEntries(DefinitionKind kind, Node node, Symbol symbol, List<ReferenceEntry> references)
        : this(new Definition { Kind = kind, node = node, symbol = symbol }, references)
    {
    }

    /// <summary>References returns the reference entries for this symbol.</summary>
    public List<ReferenceEntry> References() => references;

    /// <summary>DefinitionNode returns the defining AST node for this symbol, if any.</summary>
    public Node DefinitionNode() =>
        definition?.node ?? (definition?.symbol?.Declarations() is [var declaration, ..] ? declaration : null);

    public Symbol DefinitionSymbol() => definition?.symbol;

    internal bool canUseDefinitionSymbol() => definition?.Kind switch
    {
        DefinitionKind.Symbol or DefinitionKind.This => definition.symbol != null,
        // !!! TODO : need to find file reference instead?
        // May need to return true to indicate this to be file search instead and might need to do for import stuff as well
        // For now
        DefinitionKind.TripleSlashReference => false,
        _ => false,
    };

    /// <summary>What Go's <c>referenceAdder</c> returns a closure for.</summary>
    internal void add(Node node, entryKind kind) => references.Add(ReferenceEntry.newNodeEntryWithKind(node, kind));
}

public enum DefinitionKind
{
    Symbol = 0,
    Label = 1,
    Keyword = 2,
    This = 3,
    String = 4,
    TripleSlashReference = 5,
}

public sealed class Definition
{
    public DefinitionKind Kind;
    internal Symbol symbol;
    internal Node node;
    internal tripleSlashDefinition tripleSlashFileRef;
}

internal sealed class tripleSlashDefinition
{
    public FileReference? reference;
    public SourceFile file;
}

internal enum entryKind
{
    None = 0,
    Range = 1,
    Node = 2,
    StringLiteral = 3,
    SearchedLocalFoundProperty = 4,
    SearchedPropertyFoundLocal = 5,
}

public sealed class ReferenceEntry
{
    internal entryKind kind;
    internal Node node;
    internal Node context; // !!! ContextWithStartAndEndNode, optional
    internal SourceFile sourceFile;
    internal TextRange? textRange;
    internal Location? lspRange;
    internal bool unmappable;

    /// <summary>Node returns the AST node for this reference entry.</summary>
    public Node Node() => node;

    /// <summary>IsNodeEntry returns true if this is a node-backed reference entry.</summary>
    public bool IsNodeEntry() => node != null;

    internal static ReferenceEntry newNodeEntryWithKind(Node node, entryKind kind) => new()
    {
        kind = kind,
        node = node.Name() ?? node,
        context = getContextNodeForNodeEntry(node),
    };

    internal static ReferenceEntry newNodeEntry(Node node) => newNodeEntryWithKind(node, entryKind.Node);
}

public sealed partial class LanguageService
{
    internal Range getRangeOfEntry(ReferenceEntry entry) => resolveEntry(entry).lspRange.Value.Range;

    internal (Range range, bool ok) getRangeOfEntryForFeature(ReferenceEntry entry, Feature feature)
    {
        var (location, ok) = getLocationOfEntryForFeature(entry, feature);
        return (location.Range, ok);
    }

    internal DocumentUri getFileNameOfEntry(ReferenceEntry entry) => resolveEntry(entry).lspRange.Value.Uri;

    internal (Location location, bool ok) getLocationOfEntryForFeature(ReferenceEntry entry, Feature feature)
    {
        resolveEntrySource(entry);
        var (location, fidelity) = sourceFileRangeToLSPLocationForFeature(entry.sourceFile, entry.textRange.Value, feature);
        return (location, fidelity.IsSingleSegment());
    }

    private static void resolveEntrySource(ReferenceEntry entry)
    {
        if (entry.sourceFile == null)
        {
            Debug.Assert(entry.node != null, "reference entry must have a node or source file");
            entry.sourceFile = GetSourceFileOfNode(entry.node);
        }
        entry.textRange ??= getRangeOfNode(entry.node, entry.sourceFile, null /*endNode*/);
    }

    internal ReferenceEntry resolveEntry(ReferenceEntry entry)
    {
        resolveEntrySource(entry);
        if (entry.lspRange == null)
        {
            var (location, fidelity) = sourceFileRangeToLSPLocation(entry.sourceFile, entry.textRange.Value);
            entry.lspRange = location;
            entry.unmappable = !fidelity.IsSingleSegment();
        }
        return entry;
    }
}

public static partial class LanguageServiceUtil
{
    internal static Node getContextNodeForNodeEntry(Node node)
    {
        if (IsDeclaration(node))
        {
            return getContextNode(node);
        }

        if (node.Parent == null)
        {
            return null;
        }

        if (!IsDeclaration(node.Parent) && !IsExportAssignment(node.Parent))
        {
            // Special property assignment in javascript
            if (IsInJSFile(node))
            {
                // !!! jsdoc: check if branch still needed
                Node binaryExpression = null;
                if (IsBinaryExpression(node.Parent))
                {
                    binaryExpression = node.Parent;
                }
                else if (IsAccessExpression(node.Parent) && IsBinaryExpression(node.Parent.Parent) && node.Parent.Parent.AsBinaryExpression().Left == node.Parent)
                {
                    binaryExpression = node.Parent.Parent;
                }
                if (binaryExpression != null && GetAssignmentDeclarationKind(binaryExpression) != JSDeclarationKind.None)
                {
                    return getContextNode(binaryExpression);
                }
            }

            // Jsx Tags
            switch (node.Parent.Kind)
            {
                case Kind.JsxOpeningElement:
                case Kind.JsxClosingElement:
                    return node.Parent.Parent;
                case Kind.JsxSelfClosingElement:
                case Kind.LabeledStatement:
                case Kind.BreakStatement:
                case Kind.ContinueStatement:
                    return node.Parent;
                case Kind.StringLiteral:
                case Kind.NoSubstitutionTemplateLiteral:
                    if (TryGetImportFromModuleSpecifier(node) is { } validImport)
                    {
                        // (As in Go, the condition is about node and not about the ancestor.)
                        var declOrStatement = FindAncestor(validImport, node, static (node, _) => IsDeclaration(node) || IsStatement(node) || IsJSDocTag(node));
                        return IsDeclaration(declOrStatement) ? getContextNode(declOrStatement) : declOrStatement;
                    }
                    break;
            }

            // Handle computed property name
            var propertyName = FindAncestor(node, IsComputedPropertyName);
            return propertyName != null ? getContextNode(propertyName.Parent) : null;
        }

        if (node.Parent.Name() == node || // node is name of declaration, use parent
            node.Parent.Kind == Kind.Constructor ||
            node.Parent.Kind == Kind.ExportAssignment ||
            // Property name of the import export specifier or binding pattern, use parent
            (IsImportOrExportSpecifier(node.Parent) || node.Parent.Kind == Kind.BindingElement) && node.Parent.PropertyName() == node ||
            // Is default export
            node.Kind == Kind.DefaultKeyword && HasSyntacticModifier(node.Parent, ModifierFlags.ExportDefault))
        {
            return getContextNode(node.Parent);
        }

        return null;
    }

    /// <summary>The declaration or statement that an editor shows around a reference to <paramref name="node"/>.</summary>
    internal static Node getContextNode(Node node)
    {
        switch (node?.Kind)
        {
            case null:
                return null;

            case Kind.VariableDeclaration:
                if (!IsVariableDeclarationList(node.Parent) || node.Parent.AsVariableDeclarationList().Declarations.Nodes.Length != 1)
                {
                    return node;
                }
                if (IsVariableStatement(node.Parent.Parent))
                {
                    return node.Parent.Parent;
                }
                if (IsForInOrOfStatement(node.Parent.Parent))
                {
                    return getContextNode(node.Parent.Parent);
                }
                return node.Parent;

            case Kind.BindingElement:
                return getContextNode(node.Parent.Parent);

            case Kind.ImportSpecifier:
                return node.Parent.Parent.Parent;

            case Kind.ExportSpecifier:
            case Kind.NamespaceImport:
                return node.Parent.Parent;

            case Kind.ImportClause:
            case Kind.NamespaceExport:
                return node.Parent;

            case Kind.BinaryExpression:
                return node.Parent.Kind == Kind.ExpressionStatement ? node.Parent : node;

            case Kind.ForOfStatement:
            case Kind.ForInStatement:
                // !!! not implemented
                return null;

            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
                return IsArrayLiteralOrObjectLiteralDestructuringPattern(node.Parent)
                    ? getContextNode(FindAncestor(node.Parent, static node => node.Kind == Kind.BinaryExpression || IsForInOrOfStatement(node)))
                    : node;

            case Kind.SwitchStatement:
                // !!! not implemented
                return null;

            default:
                return node;
        }
    }

    internal static TextRange getRangeOfNode(Node node, SourceFile sourceFile, Node endNode)
    {
        sourceFile ??= GetSourceFileOfNode(node);
        int start = ScannerUtil.GetTokenPosOfNode(node, sourceFile, false /*includeJsDoc*/);
        int end = (endNode ?? node).End();
        if (IsStringLiteralLike(node) && end - start > 2)
        {
            if (endNode != null)
            {
                throw new InvalidOperationException("endNode is not nil for stringLiteralLike");
            }
            start += 1;
            end -= 1;
        }
        if (endNode != null && endNode.Kind == Kind.CaseBlock)
        {
            end = endNode.Pos();
        }
        return new TextRange(start, end);
    }

    internal static bool isValidReferencePosition(Node node, string searchSymbolName)
    {
        // UTF16: Go compares lengths in bytes. Either way the name was found in the source text at this node, so the lengths
        // are the same if the node is the name and nothing else.
        switch (node.Kind)
        {
            case Kind.PrivateIdentifier:
                // !!!
                // if (isJSDocMemberName(node.Parent)) {
                // 	return true;
                // }
                return node.Text().Length == searchSymbolName.Length;
            case Kind.Identifier:
                return node.Text().Length == searchSymbolName.Length;
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.StringLiteral:
                return node.Text().Length == searchSymbolName.Length &&
                    (isLiteralNameOfPropertyDeclarationOrIndexAccess(node) ||
                        isNameOfModuleDeclaration(node) ||
                        isExpressionOfExternalModuleImportEqualsDeclaration(node) ||
                        IsCallExpression(node.Parent) && IsBindableObjectDefinePropertyCall(node.Parent) && node.Parent.Arguments()[1] == node ||
                        IsImportOrExportSpecifier(node.Parent));
            case Kind.NumericLiteral:
                return isLiteralNameOfPropertyDeclarationOrIndexAccess(node) && node.Text().Length == searchSymbolName.Length;
            case Kind.DefaultKeyword:
                return "default".Length == searchSymbolName.Length;
        }
        return false;
    }

    internal static bool isForRenameWithPrefixAndSuffixText(refOptions options) =>
        options.use == referenceUse.Rename && options.useAliasesForRename;

    internal static Symbol skipPastExportOrImportSpecifierOrUnion(Symbol symbol, Node node, Checker checker, bool useLocalSymbolForExportSpecifier)
    {
        if (node == null)
        {
            return null;
        }
        var parent = node.Parent;
        if (parent.Kind == Kind.ExportSpecifier && useLocalSymbolForExportSpecifier)
        {
            return getLocalSymbolForExportSpecifier(node, symbol, parent.AsExportSpecifier(), checker);
        }
        // If the symbol is declared as part of a declaration like `{ type: "a" } | { type: "b" }`, use the property on the union type to get more references.
        foreach (var decl in symbol.Declarations() ?? [])
        {
            if (decl.Parent == null)
            {
                // Ignore UMD module and global merge and CJS module end exports symbols
                if ((symbol.Flags() & (SymbolFlags.Transient | SymbolFlags.ModuleExports)) != 0)
                {
                    continue;
                }
                // Assertions for GH#21814. We should be handling SourceFile symbols in `getReferencedSymbolsForModule` instead of getting here.
                throw new InvalidOperationException($"Unexpected symbol at {node.Kind}: {symbol.Name()}");
            }
            if (decl.Parent.Kind == Kind.TypeLiteral && decl.Parent.Parent.Kind == Kind.UnionType &&
                checker.GetPropertyOfType(checker.GetTypeFromTypeNode(decl.Parent.Parent), symbol.Name()) is { } property)
            {
                return property;
            }
        }
        return null;
    }

    internal static Node getSymbolScope(Symbol symbol)
    {
        // If this is the symbol of a named function expression or named class expression,
        // then named references are limited to its own scope.
        var valueDeclaration = symbol.ValueDeclaration();
        if (valueDeclaration != null && valueDeclaration.Kind is Kind.FunctionExpression or Kind.ClassExpression)
        {
            return valueDeclaration;
        }

        if (symbol.Declarations() is not { Length: > 0 } declarations)
        {
            return null;
        }

        // If this is private property or method, the scope is the containing class
        if ((symbol.Flags() & (SymbolFlags.Property | SymbolFlags.Method)) != 0)
        {
            var privateDeclaration = Array.Find(declarations, static d => HasModifier(d, ModifierFlags.Private) || IsPrivateIdentifierClassElementDeclaration(d));
            // Else this is a public property and could be accessed from anywhere.
            return privateDeclaration != null ? FindAncestorKind(privateDeclaration, Kind.ClassDeclaration) : null;
        }

        // If symbol is of object binding pattern element without property name we would want to
        // look for property too and that could be anywhere
        if (Array.Exists(declarations, isObjectBindingElementWithoutPropertyName))
        {
            return null;
        }

        /*
            If the symbol has a parent, it's globally visible unless:
            - It's a private property (handled above).
            - It's a type parameter.
            - The parent is an external module: then we should only search in the module (and recurse on the export later).
            - But if the parent has `export as namespace`, the symbol is globally visible through that namespace.
        */
        bool exposedByParent = symbol.Parent() != null && (symbol.Flags() & SymbolFlags.TypeParameter) == 0;
        if (exposedByParent && !(CheckerUtil.IsExternalModuleSymbol(symbol.Parent()) && !isSourceFileWithGlobalExports(symbol.Parent().ValueDeclaration())))
        {
            return null;
        }

        Node scope = null;
        foreach (var declaration in declarations)
        {
            var container = getContainerNode(declaration);
            if (scope != null && scope != container)
            {
                // Different declarations have different containers, bail out
                return null;
            }

            if (container == null || container.Kind == Kind.SourceFile && !IsExternalOrCommonJSModule(container.AsSourceFile()))
            {
                // This is a global variable and not an external module, any declaration defined
                // within this scope is visible outside the file
                return null;
            }

            scope = container;
        }

        // If symbol.parent, this means we are in an export of an external module. (Otherwise we would have returned `undefined` above.)
        // For an export of a module, we may be in a declaration file, and it may be accessed elsewhere. E.g.:
        //     declare module "a" { export type T = number; }
        //     declare module "b" { import { T } from "a"; export const x: T; }
        // So we must search the whole source file. (Because we will mark the source file as seen, we we won't return to it when searching for imports.)
        return exposedByParent ? GetSourceFileOfNode(scope) : scope; // TODO: GH#18217
    }
}

// === functions on (*ls) ===

/// <summary>Go: <c>position</c>.</summary>
internal class documentPosition(DocumentUri uri, Position pos) : HasTextDocumentPosition
{
    public DocumentUri TextDocumentURI() => uri;

    public Position TextDocumentPosition() => pos;
}

/// <summary>A definition that is visible outside of its file. The two mapped positions are computed at most once, when asked for.</summary>
internal sealed class nonLocalDefinition(DocumentUri uri, Position pos, Func<HasTextDocumentPosition> getSourcePosition, Func<HasTextDocumentPosition> getGeneratedPosition)
    : documentPosition(uri, pos)
{
    private readonly Lazy<HasTextDocumentPosition> _sourcePosition = new(getSourcePosition);
    private readonly Lazy<HasTextDocumentPosition> _generatedPosition = new(getGeneratedPosition);

    public HasTextDocumentPosition GetSourcePosition() => _sourcePosition.Value;

    public HasTextDocumentPosition GetGeneratedPosition() => _generatedPosition.Value;
}

public static partial class LanguageServiceUtil
{
    internal static (SourceFile file, int startPos) getFileAndStartPosFromDeclaration(Node declaration)
    {
        var file = GetSourceFileOfNode(declaration);
        var name = GetNameOfDeclaration(declaration) ?? declaration;
        return (file, getRangeOfNode(name, file, null /*endNode*/).Pos);
    }
    /// <summary>
    /// This is special handling to determine if we should load up more projects and find location in other projects
    /// By default arrows (and such other ast kinds) are not visible as declaration emitter doesnt need them
    /// But we want to handle them specially so that they are visible if their parent is visible
    /// </summary>
    internal static bool isDefinitionVisible(Checking.EmitResolver emitResolver, Node declaration)
    {
        if (emitResolver.IsDeclarationVisible(declaration))
        {
            return true;
        }
        if (declaration.Parent == null)
        {
            return false;
        }

        // Variable initializers are visible if variable is visible
        if (HasInitializer(declaration.Parent) && declaration.Parent.Initializer() == declaration)
        {
            return isDefinitionVisible(emitResolver, declaration.Parent);
        }

        // Handle some exceptions here like arrow function, members of class and object literal expression which are technically not visible but we want the definition to be determined by its parent
        switch (declaration.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.MethodDeclaration:
                // Private/protected properties/methods are not visible
                if (HasModifier(declaration, ModifierFlags.Private) || IsPrivateIdentifier(declaration.Name()))
                {
                    return false;
                }
                // Public properties/methods are visible if its parents are visible, so:
                // falls through
                goto case Kind.Constructor;
            case Kind.Constructor:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.ObjectLiteralExpression:
            case Kind.ClassExpression:
            case Kind.ArrowFunction:
            case Kind.FunctionExpression:
                return isDefinitionVisible(emitResolver, declaration.Parent);
            default:
                return false;
        }
    }
}

internal struct symbolEntryTransformOptions
{
    /// <summary>Force the result to be Location objects.</summary>
    public bool requireLocationsResult;

    /// <summary>Omit node(s) containing the original position.</summary>
    public bool dropOriginNodes;
}

public struct SymbolAndEntriesData
{
    public Node OriginalNode;
    public List<SymbolAndEntries> SymbolsAndEntries;
    public int Position;
}

/// <summary>referencedSymbolDefinitionInfo holds the computed info for a definition</summary>
internal sealed record referencedSymbolDefinitionInfo(Node node, Location location, VSClassifiedTextElement displayText);

public sealed partial class LanguageService
{
    internal nonLocalDefinition getNonLocalDefinition(Context ctx, SymbolAndEntries entry)
    {
        if (!entry.canUseDefinitionSymbol())
        {
            return null;
        }

        var (checker, done) = GetProgram().GetTypeChecker(ctx);
        try
        {
            var emitResolver = checker.NewEmitResolver(PrinterUtil.NewEmitContext());
            foreach (var d in entry.definition.symbol.Declarations() ?? [])
            {
                if (isDefinitionVisible(emitResolver, d))
                {
                    var (file, startPos) = getFileAndStartPosFromDeclaration(d);
                    var fileName = file.FileName();
                    var (lspPosition, fidelity) = converters.ToLSPPosition(file, startPos);
                    if (fidelity.IsNone())
                    {
                        continue;
                    }
                    return new nonLocalDefinition(
                        LsConvUtil.FileNameToDocumentURI(fileName),
                        lspPosition,
                        () => toLSP(tryGetSourcePosition(fileName, startPos)),
                        () => toLSP(tryGetGeneratedPosition(fileName, startPos)));
                }
            }
            return null;
        }
        finally
        {
            done();
        }

        HasTextDocumentPosition toLSP(SourceMap.DocumentPosition? mapped)
        {
            if (mapped is not { } position)
            {
                return null;
            }
            var (mappedPosition, mappedFidelity) = converters.ToLSPPosition(getScript(position.FileName), position.Pos);
            return mappedFidelity.IsNone() ? null : new documentPosition(LsConvUtil.FileNameToDocumentURI(position.FileName), mappedPosition);
        }
    }

    internal void forEachOriginalDefinitionLocation(Context ctx, SymbolAndEntries entry, Action<DocumentUri, Position> cb)
    {
        _ = ctx;
        if (!entry.canUseDefinitionSymbol())
        {
            return;
        }

        foreach (var d in entry.definition.symbol.Declarations() ?? [])
        {
            var (file, startPos) = getFileAndStartPosFromDeclaration(d);
            var fileName = file.FileName();
            if (fileName.IsDeclarationFile())
            {
                // Map to ts position
                if (tryGetSourcePosition(fileName, startPos) is { } mapped)
                {
                    var (lspPosition, fidelity) = converters.ToLSPPosition(getScript(mapped.FileName), mapped.Pos);
                    if (!fidelity.IsNone())
                    {
                        cb(LsConvUtil.FileNameToDocumentURI(mapped.FileName), lspPosition);
                    }
                }
            }
            else if (program.IsSourceFromProjectReference(file.PathKey()))
            {
                var (lspPosition, fidelity) = converters.ToLSPPosition(file, startPos);
                if (!fidelity.IsNone())
                {
                    cb(LsConvUtil.FileNameToDocumentURI(fileName), lspPosition);
                }
            }
        }
    }

    internal (SymbolAndEntriesData data, bool ok) provideSymbolsAndEntries(Context ctx, DocumentUri uri, Position documentPosition, bool isRename, bool implementations)
    {
        // `findReferencedSymbols` except only computes the information needed to return reference locations
        var (program, sourceFile) = getProgramAndFile(uri);
        var feature = implementations ? Feature.Implementation : isRename ? Feature.Rename : Feature.References;
        var combined = new SymbolAndEntriesData { SymbolsAndEntries = [] };
        bool ok = false;
        foreach (var mapped in converters.FromLSPPositionForSourceFile(sourceFile, documentPosition, feature))
        {
            if (!mapped.Fidelity.IsSingleSegment())
            {
                continue;
            }
            var (data, found) = provideSymbolsAndEntriesAtPosition(ctx, program, mapped.Script, mapped.Position, isRename, implementations);
            if (!found)
            {
                continue;
            }
            if (!ok)
            {
                combined.OriginalNode = data.OriginalNode;
                combined.Position = data.Position;
                ok = true;
            }
            combined.SymbolsAndEntries.AddRange(data.SymbolsAndEntries);
        }
        return (combined, ok);
    }

    internal (SymbolAndEntriesData data, bool ok) provideSymbolsAndEntriesAtPosition(Context ctx, Program program, SourceFile sourceFile, int position, bool isRename, bool implementations)
    {
        var node = GetTouchingPropertyName(sourceFile, position);
        if (isRename)
        {
            // Adjust modifier/keyword nodes to the declaration name, matching Strada's findRenameLocations.
            node = getAdjustedLocation(node, true /*forRename*/, sourceFile);
        }
        var result = new SymbolAndEntriesData { OriginalNode = node, SymbolsAndEntries = [], Position = position };
        if (isRename && !nodeIsEligibleForRename(node) || implementations && IsSourceFile(node))
        {
            return (result, false);
        }

        var entries = getSymbolAndEntries(ctx, position, node, program, isRename, implementations) ?? [];
        if (!implementations)
        {
            result.SymbolsAndEntries = entries;
            return (result, true);
        }

        var implementationEntries = result.SymbolsAndEntries;
        var queue = new Queue<ReferenceEntry>();
        var seenNodes = new HashSet<Node>();
        var seenDefinitions = new HashSet<Symbol>();

        addToQueue(entries);
        while (queue.TryDequeue(out var entry))
        {
            if (ctx.Err() != null)
            {
                return (new SymbolAndEntriesData { SymbolsAndEntries = [] }, false);
            }

            if (entry.node != null)
            {
                addToQueue(getSymbolAndEntries(ctx, entry.node.Pos(), entry.node, program, isRename, implementations) ?? []);
            }
        }
        return (result, true);

        void addToQueue(List<SymbolAndEntries> symbolAndEntries)
        {
            foreach (var s in symbolAndEntries)
            {
                var newReferences = new List<ReferenceEntry>();
                foreach (var reference in s.references)
                {
                    if (seenNodes.Add(reference.node))
                    {
                        queue.Enqueue(reference);
                        newReferences.Add(reference);
                    }
                }
                if (newReferences.Count > 0 || s.definition == null || seenDefinitions.Add(s.definition.symbol))
                {
                    implementationEntries.Add(new SymbolAndEntries(s.definition, newReferences));
                }
            }
        }
    }

    private List<SymbolAndEntries> getSymbolAndEntries(Context ctx, int position, Node node, Program program, bool isRename, bool implementations)
    {
        var options = isRename
            ? new refOptions { use = referenceUse.Rename, useAliasesForRename = UserPreferences().ProvidePrefixAndSuffixTextForRename.IsTrueOrUnknown() }
            : new refOptions { use = referenceUse.References, implementations = implementations };
        return getReferencedSymbolsForNode(ctx, position, node, program, program.GetSourceFiles(), options);
    }

    public (LocationsOrNull result, Exception err) ProvideReferences(Context ctx, ReferenceParams @params, CrossProjectOrchestrator orchestrator) =>
        provideReferencesFromData(ctx, @params, orchestrator, null /*defaultProjectData*/);

    /// <param name="data">What was found in the default project, if that is known already.</param>
    internal (LocationsOrNull result, Exception err) provideReferencesFromData(Context ctx, ReferenceParams @params, CrossProjectOrchestrator orchestrator, SymbolAndEntriesData? data) =>
        handleCrossProject(
            ctx,
            @params,
            orchestrator,
            static (ls, ctx, @params, data, options) => ls.symbolAndEntriesToReferences(ctx, @params, data, options),
            combineReferences,
            false /*isRename*/,
            false /*implementations*/,
            default,
            data);

    public (VSReferenceItemsOrNull result, Exception err) ProvideVSReferences(Context ctx, ReferenceParams @params, CrossProjectOrchestrator orchestrator) =>
        handleCrossProject(
            ctx,
            @params,
            orchestrator,
            static (ls, ctx, @params, data, options) => ls.symbolAndEntriesToVSReferences(ctx, @params, data, options),
            combineVSReferences,
            false /*isRename*/,
            false /*implementations*/,
            default,
            null /*defaultProjectData*/);

    private (LocationsOrNull result, Exception err) symbolAndEntriesToReferences(Context ctx, ReferenceParams @params, SymbolAndEntriesData data, symbolEntryTransformOptions options)
    {
        _ = ctx;
        _ = options;
        // `findReferencedSymbols` except only computes the information needed to return reference locations
        var locations = new List<Location>();
        var seenLocations = new HashSet<Location>();
        foreach (var symbol in data.SymbolsAndEntries)
        {
            combineLocationArray(locations, convertSymbolAndEntriesToLocations(symbol, @params.Context.IncludeDeclaration, Feature.References), seenLocations);
        }
        return (locations.ToArray(), null);
    }

    private (VSReferenceItemsOrNull result, Exception err) symbolAndEntriesToVSReferences(Context ctx, ReferenceParams @params, SymbolAndEntriesData data, symbolEntryTransformOptions options)
    {
        _ = @params;
        _ = options;
        bool vsCapability = LsProtoUtil.GetClientCapabilities(ctx).VSSupportsVisualStudioExtensions;
        var items = new List<VSReferenceItem>();
        int id = 0;
        string projectName = projectID.String();

        foreach (var s in data.SymbolsAndEntries)
        {
            if (s.definition == null)
            {
                continue;
            }

            // Convert definition to info
            var defInfo = definitionToReferencedSymbolDefinitionInfo(ctx, s.definition, data.OriginalNode, vsCapability, Feature.References);
            if (defInfo == null)
            {
                continue;
            }

            // Create the definition item
            int definitionId = id;
            items.Add(new VSReferenceItem
            {
                VSId = definitionId,
                VSLocation = defInfo.location,
                VSDefinitionText = defInfo.displayText,
                VSKind = [VSReferenceKind.Unknown],
                VSProjectName = projectName,
                VSContainingType = "",
            });
            id++;

            // Create reference items grouped under the definition
            foreach (var reference in s.references)
            {
                // Skip the declaration itself (already represented by the definition item)
                if (s.definition.symbol != null && isDeclarationOfSymbol(reference.node, s.definition.symbol))
                {
                    continue;
                }

                var (refLocation, ok) = getLocationOfEntryForFeature(reference, Feature.References);
                if (!ok)
                {
                    continue;
                }

                // Determine read/write kind
                bool isWrite = reference.kind != entryKind.Range && reference.node != null && IsWriteAccessForReference(reference.node);
                items.Add(new VSReferenceItem
                {
                    VSId = id,
                    VSDefinitionId = definitionId,
                    VSLocation = refLocation,
                    VSKind = [isWrite ? VSReferenceKind.Write : VSReferenceKind.Read],
                    VSProjectName = projectName,
                });
                id++;
            }
        }

        return (items.ToArray(), null);
    }

    /// <summary>definitionToReferencedSymbolDefinitionInfo converts a Definition to display info</summary>
    private referencedSymbolDefinitionInfo definitionToReferencedSymbolDefinitionInfo(Context ctx, Definition def, Node originalNode, bool vsCapability, Feature feature)
    {
        switch (def.Kind)
        {
            case DefinitionKind.Symbol:
            {
                if (def.symbol is not { } symbol)
                {
                    return null;
                }
                // Get display parts
                var element = getDefinitionKindAndDisplayParts(ctx, symbol, originalNode, vsCapability);

                // Get the definition node
                return info(symbol.Declarations() is [var decl, ..] ? decl.Name() ?? decl : originalNode, element);
            }

            case DefinitionKind.Label:
                return def.node == null ? null : info(def.node, text(def.node.Text(), ClassificationTypeName.Text));

            case DefinitionKind.Keyword:
                return def.node == null ? null : info(def.node, text(ScannerUtil.TokenToString(def.node.Kind), ClassificationTypeName.Keyword));

            case DefinitionKind.This:
                return def.node == null || def.symbol == null ? null : info(def.node, getDefinitionKindAndDisplayParts(ctx, def.symbol, def.node, vsCapability));

            case DefinitionKind.String:
                return def.node == null ? null : info(def.node, text(def.node.Text(), ClassificationTypeName.String));

            case DefinitionKind.TripleSlashReference:
                return def.tripleSlashFileRef?.file == null
                    ? null
                    : info(def.tripleSlashFileRef.file, text("\"" + def.tripleSlashFileRef.reference?.FileName + "\"", ClassificationTypeName.String));

            default:
                return null;
        }

        referencedSymbolDefinitionInfo info(Node node, VSClassifiedTextElement displayText)
        {
            var (location, ok) = getLocationOfEntryForFeature(new ReferenceEntry { kind = entryKind.Node, node = node }, feature);
            return ok ? new referencedSymbolDefinitionInfo(node, location, displayText) : null;
        }

        static VSClassifiedTextElement text(string text, ClassificationTypeName name) =>
            new() { Runs = [new VSClassifiedTextRun { Text = text, ClassificationTypeName = name.ToString() }] };
    }

    /// <summary>getDefinitionKindAndDisplayParts returns the classified display text for a symbol definition.</summary>
    private VSClassifiedTextElement getDefinitionKindAndDisplayParts(Context ctx, Symbol symbol, Node originalNode, bool vsCapability)
    {
        var (c, done) = program.GetTypeChecker(ctx);
        try
        {
            var meaning = getIntersectingMeaningFromDeclarations(originalNode, symbol, SemanticMeaning.All);
            var info = getQuickInfoAndDeclarationAtLocation(c, symbol, originalNode, null, vsCapability, meaning);
            return new VSClassifiedTextElement
            {
                Runs = vsCapability
                    ? info.displayParts.GetRuns()
                    // Fallback: single unclassified run with the full text
                    : [new VSClassifiedTextRun { Text = info.displayParts.String(), ClassificationTypeName = ClassificationTypeName.Text.ToString() }],
            };
        }
        finally
        {
            done();
        }
    }

    public (LocationOrLocationsOrDefinitionLinksOrNull result, Exception err) ProvideImplementations(Context ctx, ImplementationParams @params, CrossProjectOrchestrator orchestrator) =>
        provideImplementationsFromData(ctx, @params, default, orchestrator, null /*defaultProjectData*/);

    /// <param name="data">What was found in the default project, if that is known already.</param>
    internal (LocationOrLocationsOrDefinitionLinksOrNull result, Exception err) provideImplementationsFromData(Context ctx, ImplementationParams @params, symbolEntryTransformOptions options, CrossProjectOrchestrator orchestrator, SymbolAndEntriesData? data) =>
        handleCrossProject(
            ctx,
            @params,
            orchestrator,
            static (ls, ctx, @params, data, options) => ls.symbolAndEntriesToImplementations(ctx, @params, data, options),
            combineImplementations,
            false /*isRename*/,
            true /*implementations*/,
            options,
            data);

    private (LocationOrLocationsOrDefinitionLinksOrNull result, Exception err) symbolAndEntriesToImplementations(Context ctx, ImplementationParams @params, SymbolAndEntriesData data, symbolEntryTransformOptions options)
    {
        _ = @params;
        var seenNodes = new HashSet<Node>();
        var entries = new List<ReferenceEntry>();
        foreach (var entry in data.SymbolsAndEntries)
        {
            foreach (var reference in entry.references)
            {
                if (seenNodes.Add(reference.node) && (!options.dropOriginNodes || !reference.node.Loc.ContainsInclusive(data.Position)))
                {
                    entries.Add(reference);
                }
            }
        }

        if (!options.requireLocationsResult && LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Implementation.LinkSupport)
        {
            return (convertEntriesToLocationLinks(entries, Feature.Implementation), null);
        }
        return (convertEntriesToLocations(entries, Feature.Implementation), null);
    }

    // == functions for conversions ==
    private Location[] convertSymbolAndEntriesToLocations(SymbolAndEntries s, bool includeDeclarations, Feature feature)
    {
        var references = s.references;

        // !!! includeDeclarations
        if (!includeDeclarations && s.definition != null)
        {
            references = references.FindAll(entry => !isDeclarationOfSymbol(entry.node, s.definition.symbol));
        }

        return convertEntriesToLocations(references, feature);
    }

    private Location[] convertEntriesToLocations(List<ReferenceEntry> entries, Feature feature)
    {
        var locations = new List<Location>(entries.Count);
        foreach (var entry in entries)
        {
            var (location, ok) = getLocationOfEntryForFeature(entry, feature);
            if (ok)
            {
                locations.Add(location);
            }
        }
        return locations.ToArray();
    }

    private LocationLink[] convertEntriesToLocationLinks(List<ReferenceEntry> entries, Feature feature)
    {
        var links = new List<LocationLink>(entries.Count);
        foreach (var entry in entries)
        {
            // Get the selection range (the actual reference)
            var (loc, ok) = getLocationOfEntryForFeature(entry, feature);
            if (!ok)
            {
                continue;
            }
            var targetSelectionRange = loc.Range;
            var targetRange = targetSelectionRange;

            // For entries with nodes, compute ranges directly from the node
            if (entry.node != null)
            {
                // Get the context range (broader scope including declaration context)
                if (toContextRange(entry.textRange, entry.sourceFile, entry.context) is { } contextTextRange)
                {
                    var (contextLocation, fidelity) = sourceFileRangeToLSPLocationForFeature(entry.sourceFile, contextTextRange, feature);
                    if (!fidelity.IsNone() && contextLocation.Uri == loc.Uri)
                    {
                        targetRange = contextLocation.Range;
                    }
                }
            }

            links.Add(new LocationLink
            {
                TargetUri = LsConvUtil.FileNameToDocumentURI(entry.sourceFile.OriginalFileName()),
                TargetRange = targetRange,
                TargetSelectionRange = targetSelectionRange,
            });
        }
        return links.ToArray();
    }

    /// <summary>A null list is an empty one. The first list that is not empty may be changed.</summary>
    private List<SymbolAndEntries> mergeReferences(Program program, params ReadOnlySpan<List<SymbolAndEntries>> referencesToMerge)
    {
        List<SymbolAndEntries> result = [];
        foreach (var references in referencesToMerge)
        {
            if (references is not { Count: > 0 })
            {
                continue;
            }
            if (result.Count == 0)
            {
                result = references;
                continue;
            }
            foreach (var entry in references)
            {
                if (entry.definition == null || entry.definition.Kind != DefinitionKind.Symbol)
                {
                    result.Add(entry);
                    continue;
                }
                var symbol = entry.definition.symbol;
                int refIndex = result.FindIndex(r => r.definition != null && r.definition.Kind == DefinitionKind.Symbol && r.definition.symbol == symbol);
                if (refIndex == -1)
                {
                    result.Add(entry);
                    continue;
                }

                var reference = result[refIndex];
                List<ReferenceEntry> sortedRefs = [.. reference.references, .. entry.references];
                GoSort.SortStableFunc(sortedRefs, (entry1, entry2) =>
                {
                    int entry1File = getSourceFileIndexOfEntry(entry1);
                    int entry2File = getSourceFileIndexOfEntry(entry2);
                    return entry1File != entry2File
                        ? entry1File.CompareTo(entry2File)
                        : LsProtoUtil.CompareRanges(getRangeOfEntry(entry1), getRangeOfEntry(entry2));
                });
                result[refIndex] = new SymbolAndEntries(reference.definition, sortedRefs);
            }
        }
        return result;

        int getSourceFileIndexOfEntry(ReferenceEntry entry)
        {
            resolveEntrySource(entry);
            return Array.IndexOf(program.SourceFiles(), entry.sourceFile);
        }
    }

    /// <summary>
    /// GetReferencedSymbolsForNode returns all referenced symbols and their reference entries for the given node.
    /// It returns all referenced symbols and their reference entries for the given node across the provided source files.
    /// </summary>
    public List<SymbolAndEntries> GetReferencedSymbolsForNode(Context ctx, int position, Node node, SourceFile[] sourceFiles) =>
        getReferencedSymbolsForNode(ctx, position, node, program, sourceFiles, new refOptions { use = referenceUse.References });

    /// <summary>
    /// GetSignatureUsages returns all usages of a signature declaration as name-call pairs.
    /// For each reference to the signature's name, it returns the reference node and
    /// the call expression it appears in (nil if the reference is not in a call position).
    /// </summary>
    public List<SignatureUsage> GetSignatureUsages(Context ctx, Node signatureDecl)
    {
        var name = signatureDecl.Name();
        if (name == null || !IsIdentifier(name))
        {
            return null;
        }

        var entries = GetReferencedSymbolsForNode(ctx, name.Pos(), name, program.GetSourceFiles()) ?? [];

        // Collect all declaration name nodes for the target symbol so we can
        // filter them out — the caller wants usages, not declarations.
        var declNames = new HashSet<Node>();
        foreach (var entry in entries)
        {
            foreach (var decl in entry.DefinitionSymbol()?.Declarations() ?? [])
            {
                if (decl.Name() is { } n)
                {
                    declNames.Add(n);
                }
            }
        }

        var result = new List<SignatureUsage>();
        foreach (var entry in entries)
        {
            foreach (var reference in entry.References())
            {
                if (!reference.IsNodeEntry())
                {
                    continue;
                }
                var node = reference.Node();
                if (declNames.Contains(node))
                {
                    continue;
                }

                var called = ClimbPastPropertyAccess(node);
                bool isCall = called.Parent != null && IsCallExpression(called.Parent) && called.Parent.Expression() == called;
                result.Add(new SignatureUsage(node, isCall ? called.Parent : null));
            }
        }
        return result;
    }

    // === functions for find all ref implementation ===

    internal List<SymbolAndEntries> getReferencedSymbolsForNode(Context ctx, int position, Node node, Program program, SourceFile[] sourceFiles, refOptions options)
    {
        // !!! cancellationToken
        var sourceFilesSet = new HashSet<RootedFilePath>(sourceFiles.Length);
        foreach (var file in sourceFiles)
        {
            sourceFilesSet.Add(file.FileName());
        }

        if (options.use is referenceUse.References or referenceUse.Rename)
        {
            node = getAdjustedLocation(node, options.use == referenceUse.Rename, GetSourceFileOfNode(node));
        }

        var (checker, done) = program.GetTypeChecker(ctx);
        try
        {
            if (node.Kind == Kind.SourceFile)
            {
                var resolvedRef = getReferenceAtPosition(node.AsSourceFile(), position, program);
                if (resolvedRef?.file == null)
                {
                    return null;
                }

                if (checker.GetMergedSymbol(resolvedRef.file.Symbol()) is { } moduleSymbol)
                {
                    return getReferencedSymbolsForModule(checker, program, moduleSymbol, false /*excludeImportTypeOfExportEquals*/, sourceFiles, sourceFilesSet);
                }

                // !!! not implemented
                // fileIncludeReasons := program.getFileIncludeReasons();
                // if (!fileIncludeReasons) {
                // 	return nil
                // }
                var definition = new Definition { Kind = DefinitionKind.TripleSlashReference, tripleSlashFileRef = new tripleSlashDefinition { reference = resolvedRef.reference } };
                return [new SymbolAndEntries(definition, getReferencesForNonModule(resolvedRef.file, program /*fileIncludeReasons,*/))];
            }

            if (!options.implementations)
            {
                // !!! cancellationToken
                if (getReferencedSymbolsSpecial(node, sourceFiles) is { } special)
                {
                    return special;
                }
            }

            // constructors should use the class symbol, detected by name, if present
            var symbol = checker.GetSymbolAtLocation(node.Kind == Kind.Constructor && node.Parent.Name() != null ? node.Parent.Name() : node);
            // Could not find a symbol e.g. unknown identifier
            if (symbol == null)
            {
                // String literal might be a property (and thus have a symbol), so do this here rather than in getReferencedSymbolsSpecial.
                if (!options.implementations && IsStringLiteralLike(node))
                {
                    // !!! not implemented for isModuleSpecifierLike(node)
                    // fileIncludeReasons := program.GetFileIncludeReasons()
                    // if referencedFile := program.GetResolvedModuleFromModuleSpecifier(node, nil /*sourceFile*/); referencedFile != nil {
                    // return []*SymbolAndEntries{{
                    // 	definition: &Definition{Kind: definitionKindString, node: node},
                    // 	references: getReferencesForNonModule(referencedFile, program /*fileIncludeReasons,*/),
                    // }}
                    // }
                    // Fall through to string literal references. This is not very likely to return
                    // anything useful, but I guess it's better than nothing, and there's an existing
                    // test that expects this to happen (fourslash/cases/untypedModuleImport.ts).
                    return getReferencesForStringLiteral(ctx, node, sourceFiles, checker);
                }
                return null;
            }

            if (symbol.Name() == InternalSymbolNameExportEquals)
            {
                return symbol.Parent() == null
                    ? null
                    : getReferencedSymbolsForModule(checker, program, symbol.Parent(), false /*excludeImportTypeOfExportEquals*/, sourceFiles, sourceFilesSet);
            }

            var moduleReferences = getReferencedSymbolsForModuleIfDeclaredBySourceFile(ctx, symbol, program, sourceFiles, checker, options, sourceFilesSet);
            if (moduleReferences != null && (symbol.Flags() & SymbolFlags.Transient) == 0)
            {
                return moduleReferences;
            }

            var aliasedSymbol = getMergedAliasedSymbolOfNamespaceExportDeclaration(node, symbol, checker);
            var moduleReferencesOfExportTarget = getReferencedSymbolsForModuleIfDeclaredBySourceFile(ctx, aliasedSymbol, program, sourceFiles, checker, options, sourceFilesSet);

            var references = getReferencedSymbolsForSymbol(ctx, program, symbol, node, sourceFiles, sourceFilesSet, checker, options);
            return mergeReferences(program, moduleReferences, references, moduleReferencesOfExportTarget);
        }
        finally
        {
            done();
        }
    }

    private static List<SymbolAndEntries> getReferencesForStringLiteral(Context ctx, Node node, SourceFile[] sourceFiles, Checker checker)
    {
        var t = getContextualTypeFromParentOrAncestorTypeNode(node, checker);
        var references = new List<ReferenceEntry>();
        foreach (var sourceFile in sourceFiles)
        {
            if (ctx.Err() != null)
            {
                break;
            }
            foreach (var reference in GetPossibleSymbolReferenceNodes(sourceFile, node.Text(), null /*container*/) ?? [])
            {
                if (IsStringLiteralLike(reference) && reference.Text() == node.Text())
                {
                    if (t != null)
                    {
                        var refType = getContextualTypeFromParentOrAncestorTypeNode(reference, checker);
                        if (t != checker.GetStringType() && (t == refType || isStringLiteralPropertyReference(reference, checker)))
                        {
                            references.Add(ReferenceEntry.newNodeEntryWithKind(reference, entryKind.StringLiteral));
                        }
                    }
                    else
                    {
                        if (IsNoSubstitutionTemplateLiteral(reference) && !PrinterUtil.RangeIsOnSingleLine(reference.Loc, sourceFile))
                        {
                            continue;
                        }
                        references.Add(ReferenceEntry.newNodeEntryWithKind(reference, entryKind.StringLiteral));
                    }
                }
            }
        }

        return [new SymbolAndEntries(DefinitionKind.String, node, null, references)];
    }

    /// <summary>Null if a file does not declare the symbol.</summary>
    private List<SymbolAndEntries> getReferencedSymbolsForModuleIfDeclaredBySourceFile(Context ctx, Symbol symbol, Program program, SourceFile[] sourceFiles, Checker checker, refOptions options, HashSet<RootedFilePath> sourceFilesSet)
    {
        if (symbol == null || (symbol.Flags() & SymbolFlags.Module) == 0 || Array.Find(symbol.Declarations() ?? [], IsSourceFile) is not { } moduleSourceFile)
        {
            return null;
        }
        var moduleSourceFileName = moduleSourceFile.AsSourceFile().FileName();
        var exportEquals = symbol.Exports().Get(InternalSymbolNameExportEquals);
        // If exportEquals != nil, we're about to add references to `import("mod")` anyway, so don't double-count them.
        var moduleReferences = getReferencedSymbolsForModule(checker, program, symbol, exportEquals != null, sourceFiles, sourceFilesSet);
        if (exportEquals == null || (exportEquals.Flags() & SymbolFlags.Alias) == 0 || !sourceFilesSet.Contains(moduleSourceFileName))
        {
            return moduleReferences;
        }
        (symbol, _) = checker.ResolveAlias(exportEquals);
        return mergeReferences(program, moduleReferences, getReferencedSymbolsForSymbol(ctx, program, symbol, null /*node*/, sourceFiles, sourceFilesSet, checker /*, cancellationToken*/, options));
    }

    private static List<SymbolAndEntries> getReferencedSymbolsForModule(Checker checker, Program program, Symbol symbol, bool excludeImportTypeOfExportEquals, SourceFile[] sourceFiles, HashSet<RootedFilePath> sourceFilesSet)
    {
        Debug.Assert(symbol.ValueDeclaration() != null);

        var references = new List<ReferenceEntry>();
        foreach (var reference in findModuleReferences(program, sourceFiles, symbol, checker))
        {
            switch (reference.kind)
            {
                case ModuleReferenceKind.Import:
                    var parent = reference.literal.Parent;
                    if (IsLiteralTypeNode(parent))
                    {
                        var importType = parent.Parent;
                        if (IsImportTypeNode(importType) && excludeImportTypeOfExportEquals && importType.AsImportTypeNode().Qualifier == null)
                        {
                            continue;
                        }
                    }
                    // import("foo") with no qualifier will reference the `export =` of the module, which may be referenced anyway.
                    references.Add(ReferenceEntry.newNodeEntry(reference.literal));
                    break;
                case ModuleReferenceKind.Implicit:
                    // For implicit references (e.g., JSX runtime imports), return the first JSX node,
                    // the first statement, or the whole file
                    // Skip the JSX search for tslib imports
                    var rangeNode = reference.literal.Text() != "tslib" ? findFirstJsxNode(reference.referencingFile) : null;
                    rangeNode ??= reference.referencingFile.Statements?.Nodes is [var statement, ..] ? statement : reference.referencingFile;
                    references.Add(ReferenceEntry.newNodeEntry(rangeNode));
                    break;
                case ModuleReferenceKind.Reference:
                    references.Add(new ReferenceEntry
                    {
                        kind = entryKind.Range,
                        sourceFile = reference.referencingFile,
                        textRange = reference.@ref.Value.TextRange,
                    });
                    break;
            }
        }

        // Add references to the module declarations themselves
        foreach (var decl in symbol.Declarations() ?? [])
        {
            // Don't include the source file itself. (This may not be ideal behavior, but awkward to include an entire file as a reference.)
            // Other declarations: This may be merged with something (e.g. a class merged with a namespace).
            if (decl.Kind == Kind.ModuleDeclaration && sourceFilesSet.Contains(GetSourceFileOfNode(decl).FileName()))
            {
                references.Add(ReferenceEntry.newNodeEntry(decl.Name()));
            }
        }

        // Handle export equals declarations
        foreach (var decl in symbol.Exports().Get(InternalSymbolNameExportEquals)?.Declarations() ?? [])
        {
            var sourceFile = GetSourceFileOfNode(decl);
            if (sourceFilesSet.Contains(sourceFile.FileName()))
            {
                Node node;
                // At `module.exports = ...`, reference node is `module`
                if (IsBinaryExpression(decl) && IsPropertyAccessExpression(decl.AsBinaryExpression().Left))
                {
                    node = decl.AsBinaryExpression().Left.Expression();
                }
                else if (IsExportAssignment(decl))
                {
                    // Find the export keyword
                    node = FindChildOfKind(decl, Kind.ExportKeyword, sourceFile);
                    Debug.Assert(node != null, "Expected to find export keyword");
                }
                else
                {
                    node = GetNameOfDeclaration(decl) ?? decl;
                }
                references.Add(ReferenceEntry.newNodeEntry(node));
            }
        }

        return references.Count > 0 ? [new SymbolAndEntries(DefinitionKind.Symbol, null, symbol, references)] : [];
    }
}

/// <summary>
/// SignatureUsage represents a single usage of a signature declaration,
/// pairing the reference name node with its containing call expression (if any).
/// </summary>
/// <param name="Name">The identifier reference node</param>
/// <param name="Call">The containing call expression, or nil if not a call usage</param>
public readonly record struct SignatureUsage(Node Name, Node Call);

public static partial class LanguageServiceUtil
{
    internal static bool isDeclarationOfSymbol(Node node, Symbol target)
    {
        if (node == null || target == null)
        {
            return false;
        }

        Node source = null;
        if (GetDeclarationFromName(node) is { } decl)
        {
            source = decl;
        }
        else if (node.Kind == Kind.DefaultKeyword)
        {
            source = node.Parent;
        }
        else if (IsLiteralComputedPropertyDeclarationName(node))
        {
            source = node.Parent.Parent;
        }
        else if (node.Kind == Kind.ConstructorKeyword && IsConstructorDeclaration(node.Parent))
        {
            source = node.Parent.Parent;
        }

        // !!!
        // const commonjsSource = source && isBinaryExpression(source) ? source.left as unknown as Declaration : undefined;

        return source != null && Array.IndexOf(target.Declarations() ?? [], source) >= 0;
    }

    internal static bool isStringLiteralPropertyReference(Node node, Checker checker) =>
        IsPropertySignatureDeclaration(node.Parent) &&
        checker.GetPropertyOfType(checker.GetTypeAtLocation(node.Parent.Parent), node.Text()) != null;

    /// <summary>Null if the node is nothing special, or nothing was found.</summary>
    internal static List<SymbolAndEntries> getReferencedSymbolsSpecial(Node node, SourceFile[] sourceFiles)
    {
        if (isTypeKeyword(node.Kind))
        {
            // A void expression (i.e., `void foo()`) is not special, but the `void` type is.
            if (node.Kind == Kind.VoidKeyword && node.Parent.Kind == Kind.VoidExpression)
            {
                return null;
            }

            // A modifier readonly (like on a property declaration) is not special;
            // a readonly type keyword (like `readonly string[]`) is.
            if (node.Kind == Kind.ReadonlyKeyword && !isReadonlyTypeOperator(node))
            {
                return null;
            }
            // Likewise, when we *are* looking for a special keyword, make sure we
            // *don't* include readonly member modifiers.
            return getAllReferencesForKeyword(
                sourceFiles,
                node.Kind,
                // cancellationToken,
                node.Kind == Kind.ReadonlyKeyword);
        }

        if (IsImportMeta(node.Parent) && node.Parent.Name() == node)
        {
            return getAllReferencesForImportMeta(sourceFiles);
        }

        if (node.Kind == Kind.StaticKeyword && node.Parent.Kind == Kind.ClassStaticBlockDeclaration)
        {
            return [new SymbolAndEntries(DefinitionKind.Keyword, node, null, [ReferenceEntry.newNodeEntry(node)])];
        }

        // Labels
        if (isJumpStatementTarget(node))
        {
            // if we have a label definition, look within its statement for references, if not, then
            // the label is undefined and we have no results..
            return getTargetLabel(node.Parent, node.Text()) is { } labelDefinition
                ? getLabelReferencesInNode(labelDefinition.Parent, labelDefinition)
                : null;
        }

        if (isLabelOfLabeledStatement(node))
        {
            // it is a label definition and not a target, search within the parent labeledStatement
            return getLabelReferencesInNode(node.Parent, node);
        }

        if (isThis(node))
        {
            return getReferencesForThisKeyword(node, sourceFiles /*, cancellationToken*/);
        }

        if (node.Kind == Kind.SuperKeyword)
        {
            return getReferencesForSuperKeyword(node);
        }

        return null;
    }

    internal static List<SymbolAndEntries> getLabelReferencesInNode(Node container, Node targetLabel)
    {
        var sourceFile = GetSourceFileOfNode(container);
        string labelName = targetLabel.Text();
        var references = new List<ReferenceEntry>();
        foreach (var node in GetPossibleSymbolReferenceNodes(sourceFile, labelName, container) ?? [])
        {
            // Only pick labels that are either the target label, or have a target that is the target label
            if (node == targetLabel || isJumpStatementTarget(node) && getTargetLabel(node, labelName) == targetLabel)
            {
                references.Add(ReferenceEntry.newNodeEntry(node));
            }
        }
        return [new SymbolAndEntries(DefinitionKind.Label, targetLabel, null, references)];
    }

    internal static List<SymbolAndEntries> getReferencesForThisKeyword(Node thisOrSuperKeyword, SourceFile[] sourceFiles)
    {
        var searchSpaceNode = GetThisContainer(thisOrSuperKeyword, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);

        // Whether 'this' occurs in a static context within a class.
        var staticFlag = ModifierFlags.Static;

        switch (searchSpaceNode.Kind)
        {
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                staticFlag &= searchSpaceNode.ModifierFlags();
                searchSpaceNode = searchSpaceNode.Parent; // re-assign to be the owning class or object literal
                break;
            case Kind.SourceFile:
                if (IsExternalModule(searchSpaceNode.AsSourceFile()) || isParameterName(thisOrSuperKeyword))
                {
                    return null;
                }
                break;
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
                // Computed properties in classes are not handled here because references to this are illegal,
                // so there is no point finding references to them.
                break;
            default:
                return null;
        }

        var references = new List<ReferenceEntry>();
        foreach (var sourceFile in searchSpaceNode.Kind == Kind.SourceFile ? sourceFiles : [GetSourceFileOfNode(searchSpaceNode)])
        {
            // cancellationToken.throwIfCancellationRequested();
            foreach (var node in GetPossibleSymbolReferenceNodes(sourceFile, "this", searchSpaceNode.Kind == Kind.SourceFile ? sourceFile : searchSpaceNode) ?? [])
            {
                if (isInSearchSpace(node))
                {
                    references.Add(ReferenceEntry.newNodeEntry(node));
                }
            }
        }

        var thisParameter = references.Find(static r => r.node.Parent.Kind == Kind.Parameter)?.node ?? thisOrSuperKeyword;
        return [new SymbolAndEntries(DefinitionKind.This, thisParameter, searchSpaceNode.Symbol(), references)];

        static bool isParameterName(Node node) =>
            node.Kind == Kind.Identifier && node.Parent.Kind == Kind.Parameter && node.Parent.Name() == node;

        bool isInSearchSpace(Node node)
        {
            if (!isThis(node))
            {
                return false;
            }
            var container = GetThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
            if (!CanHaveSymbol(container))
            {
                return false;
            }
            switch (searchSpaceNode.Kind)
            {
                case Kind.FunctionExpression:
                case Kind.FunctionDeclaration:
                    return searchSpaceNode.Symbol() == container.Symbol();
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                    return IsObjectLiteralMethod(searchSpaceNode) && searchSpaceNode.Symbol() == container.Symbol();
                case Kind.ClassExpression:
                case Kind.ClassDeclaration:
                case Kind.ObjectLiteralExpression:
                    // Make sure the container belongs to the same class/object literals
                    // and has the appropriate static modifier from the original container.
                    return container.Parent != null && CanHaveSymbol(container.Parent) && searchSpaceNode.Symbol() == container.Parent.Symbol() &&
                        IsStatic(container) == (staticFlag != ModifierFlags.None);
                case Kind.SourceFile:
                    return container.Kind == Kind.SourceFile && !IsExternalModule(container.AsSourceFile()) && !isParameterName(node);
                default:
                    return false;
            }
        }
    }

    internal static List<SymbolAndEntries> getReferencesForSuperKeyword(Node superKeyword)
    {
        var searchSpaceNode = GetSuperContainer(superKeyword, false /*stopOnFunctions*/);
        if (searchSpaceNode == null)
        {
            return null;
        }
        // Whether 'super' occurs in a static context within a class.
        var staticFlag = ModifierFlags.Static;

        switch (searchSpaceNode.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                staticFlag &= searchSpaceNode.ModifierFlags();
                searchSpaceNode = searchSpaceNode.Parent; // re-assign to be the owning class
                break;
            default:
                return null;
        }

        var sourceFile = GetSourceFileOfNode(searchSpaceNode);
        var references = new List<ReferenceEntry>();
        foreach (var node in GetPossibleSymbolReferenceNodes(sourceFile, "super", searchSpaceNode) ?? [])
        {
            if (node.Kind != Kind.SuperKeyword)
            {
                continue;
            }

            var container = GetSuperContainer(node, false /*stopOnFunctions*/);

            // If we have a 'super' container, we must have an enclosing class.
            // Now make sure the owning class is the same as the search-space
            // and has the same static qualifier as the original 'super's owner.
            if (container != null && IsStatic(container) == (staticFlag != ModifierFlags.None) && container.Parent.Symbol() == searchSpaceNode.Symbol())
            {
                references.Add(ReferenceEntry.newNodeEntry(node));
            }
        }

        return [new SymbolAndEntries(DefinitionKind.Symbol, null, searchSpaceNode.Symbol(), references)];
    }

    internal static List<SymbolAndEntries> getAllReferencesForImportMeta(SourceFile[] sourceFiles)
    {
        var references = new List<ReferenceEntry>();
        foreach (var sourceFile in sourceFiles)
        {
            foreach (var node in GetPossibleSymbolReferenceNodes(sourceFile, "meta", sourceFile) ?? [])
            {
                if (IsImportMeta(node.Parent))
                {
                    references.Add(ReferenceEntry.newNodeEntry(node.Parent));
                }
            }
        }
        return references.Count == 0 ? null : [new SymbolAndEntries(DefinitionKind.Keyword, references[0].node, null, references)];
    }

    internal static List<SymbolAndEntries> getAllReferencesForKeyword(SourceFile[] sourceFiles, Kind keywordKind, bool filterReadOnlyTypeOperator)
    {
        // references is a list of NodeEntry
        var references = new List<ReferenceEntry>();
        foreach (var sourceFile in sourceFiles)
        {
            // cancellationToken.throwIfCancellationRequested();
            foreach (var referenceLocation in GetPossibleSymbolReferenceNodes(sourceFile, ScannerUtil.TokenToString(keywordKind), sourceFile) ?? [])
            {
                if (referenceLocation.Kind == keywordKind && (!filterReadOnlyTypeOperator || isReadonlyTypeOperator(referenceLocation)))
                {
                    references.Add(ReferenceEntry.newNodeEntry(referenceLocation));
                }
            }
        }
        return references.Count == 0 ? null : [new SymbolAndEntries(DefinitionKind.Keyword, references[0].node, null, references)];
    }

    /// <summary>findFirstJsxNode recursively searches for the first JSX element, self-closing element, or fragment</summary>
    internal static Node findFirstJsxNode(Node root)
    {
        var finder = new firstJsxNodeFinder();
        finder.Visit(root);
        return finder.Result;
    }

    private struct firstJsxNodeFinder : INodeVisitor
    {
        public Node Result;

        public bool Visit(Node node)
        {
            // Check if this is a JSX node we're looking for
            if (node.Kind is Kind.JsxElement or Kind.JsxSelfClosingElement or Kind.JsxFragment)
            {
                Result = node;
                return true; // Stop if found
            }

            // Skip subtree if it doesn't contain JSX
            // Traverse children to find JSX node
            return (node.SubtreeFacts() & SubtreeFacts.SubtreeContainsJsx) != 0 && node.ForEachChild(ref this);
        }
    }

    internal static List<ReferenceEntry> getReferencesForNonModule(SourceFile referencedFile, Program program)
    {
        _ = referencedFile;
        _ = program;
        // !!! not implemented
        return [];
    }

    internal static Symbol getMergedAliasedSymbolOfNamespaceExportDeclaration(Node node, Symbol symbol, Checker checker)
    {
        if (node.Parent != null && node.Parent.Kind == Kind.NamespaceExportDeclaration)
        {
            var (aliasedSymbol, ok) = checker.ResolveAlias(symbol);
            if (ok)
            {
                var targetSymbol = checker.GetMergedSymbol(aliasedSymbol);
                if (aliasedSymbol != targetSymbol)
                {
                    return targetSymbol;
                }
            }
        }
        return null;
    }

    // -- Core algorithm for find all references --
    internal static specialSearchKind getSpecialSearchKind(Node node)
    {
        switch (node?.Kind)
        {
            case Kind.Constructor:
            case Kind.ConstructorKeyword:
                return specialSearchKind.Constructor;
            case Kind.Identifier when IsClassLike(node.Parent):
                Debug.Assert(node.Parent.Name() == node);
                return specialSearchKind.Class;
            default:
                return specialSearchKind.None;
        }
    }

    internal static List<SymbolAndEntries> getReferencedSymbolsForSymbol(Context ctx, Program program, Symbol originalSymbol, Node node, SourceFile[] sourceFiles, HashSet<RootedFilePath> sourceFilesSet, Checker checker, refOptions options)
    {
        // Core find-all-references algorithm for a normal symbol.

        var symbol = skipPastExportOrImportSpecifierOrUnion(originalSymbol, node, checker, !isForRenameWithPrefixAndSuffixText(options) /*useLocalSymbolForExportSpecifier*/) ?? originalSymbol;

        // Compute the meaning from the location and the symbol it references
        var searchMeaning = SemanticMeaning.All;
        if (options.use != referenceUse.Rename)
        {
            searchMeaning = getIntersectingMeaningFromDeclarations(node, symbol, SemanticMeaning.All);
        }
        var state = new refState(ctx, program, sourceFiles, sourceFilesSet, getSpecialSearchKind(node), checker, searchMeaning, options);

        Node exportSpecifier = null;
        if (isForRenameWithPrefixAndSuffixText(options))
        {
            exportSpecifier = Array.Find(symbol.Declarations() ?? [], IsExportSpecifier);
        }
        if (exportSpecifier != null)
        {
            // When renaming at an export specifier, rename the export and not the thing being exported.
            state.getReferencesAtExportSpecifier(exportSpecifier.Name(), symbol, exportSpecifier.AsExportSpecifier(), state.createSearch(node, originalSymbol, ImpExpKind.Unknown /*comingFrom*/, "", null), true /*addReferencesHere*/, true /*alwaysGetReferences*/);
        }
        else if (node != null && node.Kind == Kind.DefaultKeyword && symbol.Name() == InternalSymbolNameDefault && symbol.Parent() != null)
        {
            state.addReference(node, symbol, entryKind.Node);
            state.searchForImportsOfExport(node, symbol, new ExportInfo(symbol.Parent(), ExportKind.Default));
        }
        else
        {
            var search = state.createSearch(node, symbol, ImpExpKind.Unknown /*comingFrom*/, "", state.populateSearchSymbolSet(symbol, node, options.use == referenceUse.Rename, options.useAliasesForRename, options.implementations));
            state.getReferencesInContainerOrFiles(symbol, search);
        }

        return state.result;
    }

    internal enum specialSearchKind
    {
        None,
        Constructor,
        Class,
    }

    /// <summary>
    /// Symbol that is currently being searched for.
    /// This will be replaced if we find an alias for the symbol.
    /// </summary>
    private sealed class refSearch
    {
        /// <summary>If coming from an export, we will not recursively search for the imported symbol (since that's where we came from).</summary>
        public ImpExpKind comingFrom; // import, export

        public Symbol symbol;
        public string text;
        public string escapedText;

        /// <summary>Only set if `options.implementations` is true. These are the symbols checked to get the implementations of a property access.</summary>
        public List<Symbol> parents;

        public List<Symbol> allSearchSymbols;

        /// <summary>
        /// Whether a symbol is in the search set.
        /// Do not compare directly to `symbol` because there may be related symbols to search for. See `populateSearchSymbolSet`.
        /// </summary>
        public bool includes(Symbol symbol) => allSearchSymbols.Contains(symbol);
    }

    /// <summary>The two callbacks of <see cref="refState.forEachRelatedSymbol"/>. (Go: closures.)</summary>
    private interface relatedSymbolVisitor
    {
        Symbol cbSymbol(Symbol sym, Symbol root, Symbol @base);

        bool allowBaseTypes(Symbol root);
    }

    private sealed class refState(
        Context ctx,
        Program program,
        SourceFile[] sourceFiles,
        HashSet<RootedFilePath> sourceFilesSet,
        specialSearchKind specialSearchKind,
        Checker checker,
        SemanticMeaning searchMeaning,
        refOptions options)
    {
        /// <summary>Null as long as nothing was found.</summary>
        public List<SymbolAndEntries> result;

        private readonly Dictionary<(Symbol symbol, Symbol parent), bool> inheritsFromCache = [];
        private readonly HashSet<Node> seenContainingTypeReferences = []; // node seen tracker
        private readonly HashSet<Node> seenReExportRHS = []; // node seen tracker
        private readonly Dictionary<Symbol, SymbolAndEntries> symbolToReferences = [];
        private readonly Dictionary<SourceFile, HashSet<Symbol>> sourceFileToSeenSymbols = [];
        private ImportTracker importTracker;

        private bool includesSourceFile(SourceFile sourceFile) => sourceFilesSet.Contains(sourceFile.FileName());

        private ImportsResult getImportSearches(Symbol exportSymbol, ExportInfo exportInfo)
        {
            importTracker ??= new ImportTracker(ctx, program, sourceFiles, sourceFilesSet, checker);
            return importTracker.getImports(exportSymbol, exportInfo, options.use == referenceUse.Rename);
        }

        /// <param name="location">where the search starts, if anywhere</param>
        /// <param name="symbol">the symbol to search for</param>
        /// <param name="comingFrom">whether an import or an export led here</param>
        /// <param name="text">the name to search for; empty for that of the symbol</param>
        /// <param name="allSearchSymbols">set of additional symbols for use by `includes`</param>
        public refSearch createSearch(Node location, Symbol symbol, ImpExpKind comingFrom, string text, List<Symbol> allSearchSymbols)
        {
            // Note: if this is an external module symbol, the name doesn't include quotes.
            // Note: getLocalSymbolForExportDefault handles `export default class C {}`, but not `export default C` or `export { C as default }`.
            // The other two forms seem to be handled downstream (e.g. in `skipPastExportOrImportSpecifier`), so special-casing the first form
            // here appears to be intentional).
            if (text == "")
            {
                var s = Binding.BinderUtil.GetLocalSymbolForExportDefault(symbol) ?? getNonModuleSymbolOfMergedModuleSymbol(symbol) ?? symbol;
                string symbolName = SymbolName(s);
                var (moduleName, ok) = TryGetAmbientModuleNameFromSymbolName(symbolName);
                text = ok ? moduleName : symbolName;
            }
            return new refSearch
            {
                symbol = symbol,
                comingFrom = comingFrom,
                text = text,
                escapedText = text,
                allSearchSymbols = allSearchSymbols is { Count: > 0 } ? allSearchSymbols : [symbol],
                parents = options.implementations && location != null ? getParentSymbolsOfPropertyAccess(location, symbol, checker) : null,
            };
        }

        /// <summary>Go returns a function that adds a reference; here it is <see cref="SymbolAndEntries.add"/> of the result.</summary>
        private SymbolAndEntries referenceAdder(Symbol searchSymbol)
        {
            if (!symbolToReferences.TryGetValue(searchSymbol, out var symbolAndEntries))
            {
                symbolAndEntries = new SymbolAndEntries(DefinitionKind.Symbol, null, searchSymbol, null);
                symbolToReferences.Add(searchSymbol, symbolAndEntries);
                (result ??= []).Add(symbolAndEntries);
            }
            return symbolAndEntries;
        }

        public void addReference(Node referenceLocation, Symbol symbol, entryKind kind)
        {
            // if rename symbol from default export anonymous function, for example `export default function() {}`, we do not need to add reference
            if (options.use == referenceUse.Rename && referenceLocation.Kind == Kind.DefaultKeyword)
            {
                return;
            }

            var references = referenceAdder(symbol);
            if (options.implementations)
            {
                addImplementationReferences(referenceLocation, references, kind);
            }
            else
            {
                references.add(referenceLocation, kind);
            }
        }

        private void getReferenceEntriesForShorthandPropertyAssignment(Node node, SymbolAndEntries references, entryKind kind)
        {
            var valueDeclaration = checker.GetSymbolAtLocation(node)?.ValueDeclaration();
            if (valueDeclaration == null)
            {
                return;
            }
            foreach (var declaration in checker.GetShorthandAssignmentValueSymbol(valueDeclaration)?.Declarations() ?? [])
            {
                if ((GetMeaningFromDeclaration(declaration) & SemanticMeaning.Value) != 0)
                {
                    references.add(declaration, kind);
                }
            }
        }

        private static bool isMethodOrAccessor(Node node) => node.Kind is Kind.MethodDeclaration or Kind.GetAccessor or Kind.SetAccessor;

        private static Node tryGetClassByExtendingIdentifier(Node node) =>
            TryGetClassExtendingExpressionWithTypeArguments(ClimbPastPropertyAccess(node).Parent);

        private static Symbol getClassConstructorSymbol(Symbol classSymbol) =>
            classSymbol.Members().Get(InternalSymbolNameConstructor);

        private static bool hasOwnConstructor(Node classDeclaration) => getClassConstructorSymbol(classDeclaration.Symbol()) != null;

        private void findOwnConstructorReferences(Symbol classSymbol, SourceFile sourceFile)
        {
            foreach (var decl in getClassConstructorSymbol(classSymbol)?.Declarations() ?? [])
            {
                if (decl.Kind == Kind.Constructor && FindChildOfKind(decl, Kind.ConstructorKeyword, sourceFile) is { } ctrKeyword)
                {
                    referenceAdder(classSymbol).add(ctrKeyword, entryKind.Node);
                }
            }

            if (classSymbol.Exports() != null)
            {
                foreach (var (_, member) in classSymbol.Exports().All())
                {
                    var decl = member.ValueDeclaration();
                    if (decl != null && decl.Kind == Kind.MethodDeclaration && decl.Body() is { } body)
                    {
                        forEachDescendantOfKind(body, Kind.ThisKeyword, thisKeyword =>
                        {
                            if (IsNewExpressionTarget(thisKeyword, false, false))
                            {
                                referenceAdder(classSymbol).add(thisKeyword, entryKind.Node);
                            }
                        });
                    }
                }
            }
        }

        private void findSuperConstructorAccesses(Node classDeclaration, Symbol searchSymbol)
        {
            foreach (var decl in getClassConstructorSymbol(classDeclaration.Symbol())?.Declarations() ?? [])
            {
                if (decl.Kind == Kind.Constructor && decl.Body() is { } body)
                {
                    forEachDescendantOfKind(body, Kind.SuperKeyword, node =>
                    {
                        if (IsCallExpressionTarget(node, false, false))
                        {
                            referenceAdder(searchSymbol).add(node, entryKind.Node);
                        }
                    });
                }
            }
        }

        private void addImplementationReferences(Node refNode, SymbolAndEntries references, entryKind kind)
        {
            // Check if we found a function/propertyAssignment/method with an implementation or initializer
            if (IsDeclarationName(refNode) && isImplementation(refNode.Parent))
            {
                references.add(refNode, kind);
                return;
            }

            if (refNode.Kind != Kind.Identifier)
            {
                return;
            }

            if (refNode.Parent.Kind == Kind.ShorthandPropertyAssignment)
            {
                // Go ahead and dereference the shorthand assignment by going to its definition
                getReferenceEntriesForShorthandPropertyAssignment(refNode, references, kind);
            }

            // Check if the node is within an extends or implements clause

            if (getContainingNodeIfInHeritageClause(refNode) is { } containingNode)
            {
                references.add(containingNode, kind);
                return;
            }

            // If we got a type reference, try and see if the reference applies to any expressions that can implement an interface
            // Find the first node whose parent isn't a type node -- i.e., the highest type node.
            var typeNode = FindAncestor(refNode, static a => !IsQualifiedName(a.Parent) && !IsTypeNode(a.Parent) && !IsTypeElement(a.Parent));

            if (typeNode == null || typeNode.Parent.Type() == null)
            {
                return;
            }

            var typeHavingNode = typeNode.Parent;
            if (typeHavingNode.Type() == typeNode && seenContainingTypeReferences.Add(typeHavingNode))
            {
                if (HasInitializer(typeHavingNode))
                {
                    addIfImplementation(typeHavingNode.Initializer());
                }
                else if (IsFunctionLike(typeHavingNode) && typeHavingNode.Body() is { } body)
                {
                    if (body.Kind == Kind.Block)
                    {
                        ForEachReturnStatement(body, returnStatement =>
                        {
                            if (returnStatement.Expression() is { } expr)
                            {
                                addIfImplementation(expr);
                            }
                            return false;
                        });
                    }
                    else
                    {
                        addIfImplementation(body);
                    }
                }
                else if (IsAssertionExpression(typeHavingNode) || IsSatisfiesExpression(typeHavingNode))
                {
                    addIfImplementation(typeHavingNode.Expression());
                }
            }

            void addIfImplementation(Node e)
            {
                if (isImplementationExpression(e))
                {
                    references.add(e, kind);
                }
            }
        }

        public void getReferencesInContainerOrFiles(Symbol symbol, refSearch search)
        {
            // Try to get the smallest valid scope that we can limit our search to;
            // otherwise we'll need to search globally (i.e. include each file).
            if (getSymbolScope(symbol) is { } scope)
            {
                bool addReferencesHere = scope.Kind != Kind.SourceFile || Array.IndexOf(sourceFiles, scope.AsSourceFile()) >= 0;
                getReferencesInContainer(scope, GetSourceFileOfNode(scope), search, addReferencesHere);
            }
            else
            {
                // Global search
                foreach (var sourceFile in sourceFiles)
                {
                    // state.cancellationToken.throwIfCancellationRequested();
                    searchForName(sourceFile, search);
                }
            }
        }

        private void getReferencesInSourceFile(SourceFile sourceFile, refSearch search, bool addReferencesHere) =>
            // state.cancellationToken.throwIfCancellationRequested();
            getReferencesInContainer(sourceFile, sourceFile, search, addReferencesHere);

        private void getReferencesInContainer(Node container, SourceFile sourceFile, refSearch search, bool addReferencesHere)
        {
            // Search within node "container" for references for a search value, where the search value is defined as a
            //     tuple of (searchSymbol, searchText, searchLocation, and searchMeaning).
            // searchLocation: a node where the search value
            if (!markSearchedSymbols(sourceFile, search.allSearchSymbols))
            {
                return;
            }

            foreach (int position in GetPossibleSymbolReferencePositions(sourceFile, search.text, container))
            {
                getReferencesAtLocation(sourceFile, position, search, addReferencesHere);
            }
        }

        private bool markSearchedSymbols(SourceFile sourceFile, List<Symbol> symbols)
        {
            if (!sourceFileToSeenSymbols.TryGetValue(sourceFile, out var seenSymbols))
            {
                sourceFileToSeenSymbols.Add(sourceFile, seenSymbols = []);
            }
            bool anyNewSymbols = false;
            foreach (var sym in symbols)
            {
                anyNewSymbols |= seenSymbols.Add(sym);
            }
            return anyNewSymbols;
        }

        private void getReferencesAtLocation(SourceFile sourceFile, int position, refSearch search, bool addReferencesHere)
        {
            var referenceLocation = GetTouchingPropertyName(sourceFile, position);

            if (!isValidReferencePosition(referenceLocation, search.text))
            {
                // This wasn't the start of a token.  Check to see if it might be a
                // match in a comment or string if that's what the caller is asking
                // for.

                // !!! not implemented
                // if (!state.options.implementations && (state.options.findInStrings && isInString(sourceFile, position) || state.options.findInComments && isInNonReferenceComment(sourceFile, position))) {
                // 	// In the case where we're looking inside comments/strings, we don't have
                // 	// an actual definition.  So just use 'undefined' here.  Features like
                // 	// 'Rename' won't care (as they ignore the definitions), and features like
                // 	// 'FindReferences' will just filter out these results.
                // 	state.addStringOrCommentReference(sourceFile.FileName, createTextSpan(position, search.text.length));
                // }

                return;
            }

            if (!hasMatchingMeaning(referenceLocation))
            {
                return;
            }

            var referenceSymbol = checker.GetSymbolAtLocation(referenceLocation);
            if (referenceSymbol == null)
            {
                return;
            }

            var parent = referenceLocation.Parent;
            if (parent.Kind == Kind.ImportSpecifier && parent.PropertyName() == referenceLocation)
            {
                // This is added through `singleReferences` in ImportsResult. If we happen to see it again, don't add it again.
                return;
            }

            if (parent.Kind == Kind.ExportSpecifier)
            {
                getReferencesAtExportSpecifier(referenceLocation, referenceSymbol, parent.AsExportSpecifier(), search, addReferencesHere, false /*alwaysGetReferences*/);
                return;
            }

            var (relatedSymbol, relatedSymbolKind) = getRelatedSymbol(search, referenceSymbol, referenceLocation);
            if (relatedSymbol == null)
            {
                getReferenceForShorthandProperty(referenceSymbol, search);
                return;
            }

            switch (specialSearchKind)
            {
                case specialSearchKind.None:
                    if (addReferencesHere)
                    {
                        addReference(referenceLocation, relatedSymbol, relatedSymbolKind);
                    }
                    break;
                case specialSearchKind.Constructor:
                    addConstructorReferences(referenceLocation, relatedSymbol, search, addReferencesHere);
                    break;
                case specialSearchKind.Class:
                    addClassStaticThisReferences(referenceLocation, relatedSymbol, search, addReferencesHere);
                    break;
            }

            // Use the parent symbol if the location is commonjs require syntax on javascript files only.
            if (IsInJSFile(referenceLocation) && referenceLocation.Parent.Kind == Kind.BindingElement &&
                IsVariableDeclarationInitializedToBareOrAccessedRequire(referenceLocation.Parent.Parent.Parent))
            {
                referenceSymbol = referenceLocation.Parent.Symbol();
                // The parent will not have a symbol if it's an ObjectBindingPattern (when destructuring is used).  In
                // this case, just skip it, since the bound identifiers are not an alias of the import.
                if (referenceSymbol == null)
                {
                    return;
                }
            }

            getImportOrExportReferences(referenceLocation, referenceSymbol, search);
        }

        private void addConstructorReferences(Node referenceLocation, Symbol symbol, refSearch search, bool addReferencesHere)
        {
            if (IsNewExpressionTarget(referenceLocation, false, false) && addReferencesHere)
            {
                addReference(referenceLocation, symbol, entryKind.Node);
            }

            if (IsClassLike(referenceLocation.Parent))
            {
                // This is the class declaration containing the constructor.
                findOwnConstructorReferences(search.symbol, GetSourceFileOfNode(referenceLocation));
            }
            else
            {
                // If this class appears in `extends C`, then the extending class' "super" calls are references.
                if (tryGetClassByExtendingIdentifier(referenceLocation) is { } classExtending)
                {
                    findSuperConstructorAccesses(classExtending, search.symbol);
                    findInheritedConstructorReferences(classExtending);
                }
            }
        }

        private void addClassStaticThisReferences(Node referenceLocation, Symbol symbol, refSearch search, bool addReferencesHere)
        {
            if (addReferencesHere)
            {
                addReference(referenceLocation, symbol, entryKind.Node);
            }

            var classLike = referenceLocation.Parent;
            if (options.use == referenceUse.Rename || !IsClassLike(classLike))
            {
                return;
            }

            var finder = new staticThisFinder(referenceAdder(search.symbol));
            foreach (var member in classLike.Members() ?? [])
            {
                if (isMethodOrAccessor(member) && HasStaticModifier(member) && member.Body() is { } body)
                {
                    finder.Visit(body);
                }
            }
        }

        private readonly struct staticThisFinder(SymbolAndEntries references) : INodeVisitor
        {
            public bool Visit(Node node)
            {
                if (node.Kind == Kind.ThisKeyword)
                {
                    references.add(node, entryKind.Node);
                }
                else if (!IsFunctionLike(node) && !IsClassLike(node))
                {
                    var self = this;
                    node.ForEachChild(ref self);
                }
                return false;
            }
        }

        private void findInheritedConstructorReferences(Node classDeclaration)
        {
            if (hasOwnConstructor(classDeclaration))
            {
                return;
            }
            var classSymbol = classDeclaration.Symbol();
            var search = createSearch(null, classSymbol, ImpExpKind.Unknown, "", null);
            getReferencesInContainerOrFiles(classSymbol, search);
        }

        private void getImportOrExportReferences(Node referenceLocation, Symbol referenceSymbol, refSearch search)
        {
            var importOrExport = getImportOrExportSymbol(referenceLocation, referenceSymbol, checker, search.comingFrom == ImpExpKind.Export);
            if (importOrExport == null)
            {
                return;
            }
            if (importOrExport.kind == ImpExpKind.Import)
            {
                if (!isForRenameWithPrefixAndSuffixText(options))
                {
                    searchForImportedSymbol(importOrExport.symbol);
                }
            }
            else
            {
                searchForImportsOfExport(referenceLocation, importOrExport.symbol, importOrExport.exportInfo);
            }
        }

        private bool markSeenReExportRHS(Node node) => seenReExportRHS.Add(node);

        public void getReferencesAtExportSpecifier(Node referenceLocation, Symbol referenceSymbol, ExportSpecifier exportSpecifier, refSearch search, bool addReferencesHere, bool alwaysGetReferences)
        {
            Debug.Assert(!alwaysGetReferences || options.useAliasesForRename, "If alwaysGetReferences is true, then prefix/suffix text must be enabled");

            var exportDeclaration = exportSpecifier.Parent.Parent.AsExportDeclaration();
            var propertyName = exportSpecifier.PropertyName;
            var name = exportSpecifier.Name();
            var localSymbol = getLocalSymbolForExportSpecifier(referenceLocation, referenceSymbol, exportSpecifier, checker);

            if (!alwaysGetReferences && !search.includes(localSymbol))
            {
                return;
            }

            if (propertyName == null)
            {
                // Don't rename at `export { default } from "m";`. (but do continue to search for imports of the re-export)
                if (!(options.use == referenceUse.Rename && ModuleExportNameIsDefault(name)))
                {
                    addRef();
                }
            }
            else if (referenceLocation == propertyName)
            {
                // For `export { foo as bar } from "baz"`, "`foo`" will be added from the singleReferences for import searches of the original export.
                // For `export { foo as bar };`, where `foo` is a local, so add it now.
                if (exportDeclaration.ModuleSpecifier == null)
                {
                    addRef();
                }

                if (addReferencesHere && options.use != referenceUse.Rename && markSeenReExportRHS(name))
                {
                    var exportSymbol = exportSpecifier.Symbol();
                    Debug.Assert(exportSymbol != null, "exportSpecifier.Symbol() should not be nil");
                    addReference(name, exportSymbol, entryKind.Node);
                }
            }
            else
            {
                if (markSeenReExportRHS(referenceLocation))
                {
                    addRef();
                }
            }

            // For `export { foo as bar }`, rename `foo`, but not `bar`.
            if (!isForRenameWithPrefixAndSuffixText(options) || alwaysGetReferences)
            {
                bool isDefaultExport = ModuleExportNameIsDefault(referenceLocation) || ModuleExportNameIsDefault(exportSpecifier.Name());
                var exportKind = isDefaultExport ? ExportKind.Default : ExportKind.Named;
                var exportSymbol = exportSpecifier.Symbol();
                Debug.Assert(exportSymbol != null, "exportSpecifier.Symbol() should not be nil");
                if (getExportInfo(exportSymbol, exportKind, checker) is { } exportInfo)
                {
                    searchForImportsOfExport(referenceLocation, exportSymbol, exportInfo);
                }
            }

            // At `export { x } from "foo"`, also search for the imported symbol `"foo".x`.
            if (search.comingFrom != ImpExpKind.Export && exportDeclaration.ModuleSpecifier != null && propertyName == null && !isForRenameWithPrefixAndSuffixText(options))
            {
                if (checker.GetExportSpecifierLocalTargetSymbol(exportSpecifier) is { } imported)
                {
                    searchForImportedSymbol(imported);
                }
            }

            void addRef()
            {
                if (addReferencesHere)
                {
                    addReference(referenceLocation, localSymbol, entryKind.Node);
                }
            }
        }

        /// <summary>Go to the symbol we imported from and find references for it.</summary>
        private void searchForImportedSymbol(Symbol symbol)
        {
            foreach (var declaration in symbol.Declarations() ?? [])
            {
                var exportingFile = GetSourceFileOfNode(declaration);
                // Need to search in the file even if it's not in the search-file set, because it might export the symbol.
                getReferencesInSourceFile(exportingFile, createSearch(declaration, symbol, ImpExpKind.Import, "", null), includesSourceFile(exportingFile));
            }
        }

        /// <summary>Search for all imports of a given exported symbol using `State.getImportSearches`.</summary>
        public void searchForImportsOfExport(Node exportLocation, Symbol exportSymbol, ExportInfo exportInfo)
        {
            var r = getImportSearches(exportSymbol, exportInfo);

            // For `import { foo as bar }` just add the reference to `foo`, and don't otherwise search in the file.
            if (r.singleReferences.Count != 0)
            {
                var references = referenceAdder(exportSymbol);
                foreach (var singleRef in r.singleReferences)
                {
                    if (shouldAddSingleReference(singleRef))
                    {
                        references.add(singleRef, entryKind.Node);
                    }
                }
            }

            // For each import, find all references to that import in its source file.
            foreach (var (importLocation, importSymbol) in r.importSearches)
            {
                getReferencesInSourceFile(GetSourceFileOfNode(importLocation), createSearch(importLocation, importSymbol, ImpExpKind.Export, "", null), true /*addReferencesHere*/);
            }

            if (r.indirectUsers.Length != 0)
            {
                refSearch indirectSearch = null;
                switch (exportInfo.exportKind)
                {
                    case ExportKind.Named:
                        indirectSearch = createSearch(exportLocation, exportSymbol, ImpExpKind.Export, "", null);
                        break;
                    case ExportKind.Default:
                        // Search for a property access to '.default'. This can't be renamed.
                        if (options.use != referenceUse.Rename)
                        {
                            indirectSearch = createSearch(exportLocation, exportSymbol, ImpExpKind.Export, "default", null);
                        }
                        break;
                }
                if (indirectSearch != null)
                {
                    foreach (var indirectUser in r.indirectUsers)
                    {
                        searchForName(indirectUser, indirectSearch);
                    }
                }
            }
        }

        private bool shouldAddSingleReference(Node singleRef)
        {
            if (!hasMatchingMeaning(singleRef))
            {
                return false;
            }
            if (options.use != referenceUse.Rename)
            {
                return true;
            }
            // Don't rename an import type `import("./module-name")` when renaming `name` in `export = name;`
            if (!IsIdentifier(singleRef) && !IsImportOrExportSpecifier(singleRef.Parent))
            {
                return false;
            }
            // At `default` in `import { default as x }` or `export { default as x }`, do add a reference, but do not rename.
            return !(IsImportOrExportSpecifier(singleRef.Parent) && ModuleExportNameIsDefault(singleRef));
        }

        private bool hasMatchingMeaning(Node referenceLocation) => (getMeaningFromLocation(referenceLocation) & searchMeaning) != 0;

        private void getReferenceForShorthandProperty(Symbol referenceSymbol, refSearch search)
        {
            if ((referenceSymbol.Flags() & SymbolFlags.Transient) != 0 || referenceSymbol.ValueDeclaration() == null)
            {
                return;
            }
            var shorthandValueSymbol = checker.GetShorthandAssignmentValueSymbol(referenceSymbol.ValueDeclaration());
            var name = GetNameOfDeclaration(referenceSymbol.ValueDeclaration());

            // Because in short-hand property assignment, an identifier which stored as name of the short-hand property assignment
            // has two meanings: property name and property value. Therefore when we do findAllReference at the position where
            // an identifier is declared, the language service should return the position of the variable declaration as well as
            // the position in short-hand property assignment excluding property accessing. However, if we do findAllReference at the
            // position of property accessing, the referenceEntry of such position will be handled in the first case.
            if (name != null && search.includes(shorthandValueSymbol))
            {
                addReference(name, shorthandValueSymbol, entryKind.Node);
            }
        }

        // === search ===
        public List<Symbol> populateSearchSymbolSet(Symbol symbol, Node location, bool isForRename, bool providePrefixAndSuffixText, bool implementations)
        {
            if (location == null)
            {
                return [symbol];
            }
            List<Symbol> result = [];
            forEachRelatedSymbol(symbol, location, isForRename, !(isForRename && providePrefixAndSuffixText), new searchSymbolCollector(symbol, implementations, result));
            return result;
        }

        private readonly struct searchSymbolCollector(Symbol symbol, bool implementations, List<Symbol> result) : relatedSymbolVisitor
        {
            public Symbol cbSymbol(Symbol sym, Symbol root, Symbol @base)
            {
                // static method/property and instance method/property might have the same name. Only include static or only include instance.
                if (@base != null && isStaticSymbol(symbol) != isStaticSymbol(@base))
                {
                    @base = null;
                }
                result.Add(@base ?? root ?? sym);
                return null;
            }

            // when try to find implementation, implementations is true, and not allowed to find base class
            public bool allowBaseTypes(Symbol root) => !implementations;
        }

        private (Symbol symbol, entryKind kind) getRelatedSymbol(refSearch search, Symbol referenceSymbol, Node referenceLocation) =>
            forEachRelatedSymbol(
                referenceSymbol,
                referenceLocation,
                false /*isForRenamePopulateSearchSymbolSet*/,
                options.use != referenceUse.Rename || options.useAliasesForRename /*onlyIncludeBindingElementAtReferenceLocation*/,
                new relatedSymbolFinder(this, search, referenceSymbol));

        private readonly struct relatedSymbolFinder(refState state, refSearch search, Symbol referenceSymbol) : relatedSymbolVisitor
        {
            public Symbol cbSymbol(Symbol sym, Symbol rootSymbol, Symbol baseSymbol)
            {
                // check whether the symbol used to search itself is just the searched one.
                // static method/property and instance method/property might have the same name. Only check static or only check instance.
                if (baseSymbol != null && isStaticSymbol(referenceSymbol) != isStaticSymbol(baseSymbol))
                {
                    baseSymbol = null;
                }
                var searchSym = baseSymbol ?? rootSymbol ?? sym;
                if (searchSym != null && search.includes(searchSym))
                {
                    return rootSymbol != null && (sym.CheckFlags() & CheckFlags.Synthetic) == 0 ? rootSymbol : sym;
                }
                // For a base type, use the symbol for the derived type. For a synthetic (e.g. union) property, use the union symbol.
                return null;
            }

            public bool allowBaseTypes(Symbol rootSymbol)
            {
                if (search.parents is not { Count: > 0 })
                {
                    return true;
                }
                foreach (var parent in search.parents)
                {
                    if (state.explicitlyInheritsFrom(rootSymbol.Parent(), parent))
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        private (Symbol symbol, entryKind kind) forEachRelatedSymbol<TVisitor>(
            Symbol symbol,
            Node location,
            bool isForRenamePopulateSearchSymbolSet,
            bool onlyIncludeBindingElementAtReferenceLocation,
            TVisitor visitor) where TVisitor : struct, relatedSymbolVisitor
        {
            if (getContainingObjectLiteralElement(location) is { } containingObjectLiteralElement)
            {
                /* Because in short-hand property assignment, location has two meaning : property name and as value of the property
                 * When we do findAllReference at the position of the short-hand property assignment, we would want to have references to position of
                 * property name and variable declaration of the identifier.
                 * Like in below example, when querying for all references for an identifier 'name', of the property assignment, the language service
                 * should show both 'name' in 'obj' and 'name' in variable declaration
                 *      const name = "Foo";
                 *      const obj = { name };
                 * In order to do that, we will populate the search set with the value symbol of the identifier as a value of the property assignment
                 * so that when matching with potential reference symbol, both symbols from property declaration and variable declaration
                 * will be included correctly.
                 */
                var shorthandValueSymbol = checker.GetShorthandAssignmentValueSymbol(location.Parent);
                // gets the local symbol
                if (shorthandValueSymbol != null && isForRenamePopulateSearchSymbolSet)
                {
                    // When renaming 'x' in `const o = { x }`, just rename the local variable, not the property.
                    return (visitor.cbSymbol(shorthandValueSymbol, null /*rootSymbol*/, null /*baseSymbol*/), entryKind.SearchedLocalFoundProperty);
                }
                // If the location is in a context sensitive location (i.e. in an object literal) try
                // to get a contextual type for it, and add the property symbol from the contextual
                // type to the search set
                if (checker.GetContextualType(containingObjectLiteralElement.Parent, ContextFlags.None) is { } contextualType)
                {
                    foreach (var sym in checker.GetPropertySymbolsFromContextualType(containingObjectLiteralElement, contextualType, true /*unionSymbolOk*/) ?? [])
                    {
                        if (fromRoot(sym, visitor) is { } res)
                        {
                            return (res, entryKind.SearchedPropertyFoundLocal);
                        }
                    }
                }
                // If the location is name of property symbol from object literal destructuring pattern
                // Search the property symbol
                //      for ( { property: p2 } of elems) { }
                if (checker.GetPropertySymbolOfDestructuringAssignment(location) is { } propertySymbol)
                {
                    if (visitor.cbSymbol(propertySymbol, null /*rootSymbol*/, null /*baseSymbol*/) is { } res)
                    {
                        return (res, entryKind.SearchedPropertyFoundLocal);
                    }
                }
                if (shorthandValueSymbol != null)
                {
                    if (visitor.cbSymbol(shorthandValueSymbol, null /*rootSymbol*/, null /*baseSymbol*/) is { } res)
                    {
                        return (res, entryKind.SearchedLocalFoundProperty);
                    }
                }
            }

            if (getMergedAliasedSymbolOfNamespaceExportDeclaration(location, symbol, checker) is { } aliasedSymbol)
            {
                // In case of UMD module and global merging, search for global as well
                if (visitor.cbSymbol(aliasedSymbol, null /*rootSymbol*/, null /*baseSymbol*/) is { } res)
                {
                    return (res, entryKind.Node);
                }
            }

            {
                if (fromRoot(symbol, visitor) is { } res)
                {
                    return (res, entryKind.Node);
                }
            }

            if (symbol.ValueDeclaration() != null && IsParameterPropertyDeclaration(symbol.ValueDeclaration(), symbol.ValueDeclaration().Parent))
            {
                var (paramProp1, paramProp2) = checker.GetSymbolsOfParameterPropertyDeclaration(symbol.ValueDeclaration(), symbol.Name());
                Debug.Assert(
                    (paramProp1.Flags() & SymbolFlags.FunctionScopedVariable) != 0 && (paramProp2.Flags() & SymbolFlags.ClassMember) != 0,
                    "GetSymbolsOfParameterPropertyDeclaration must return (parameter, member) pair");
                return (fromRoot((symbol.Flags() & SymbolFlags.FunctionScopedVariable) != 0 ? paramProp2 : paramProp1, visitor), entryKind.Node);
            }

            if (GetDeclarationOfKind(symbol, Kind.ExportSpecifier) is { } exportSpecifier && (!isForRenamePopulateSearchSymbolSet || exportSpecifier.PropertyName() == null))
            {
                if (checker.GetExportSpecifierLocalTargetSymbol(exportSpecifier) is { } localSymbol)
                {
                    if (visitor.cbSymbol(localSymbol, null /*rootSymbol*/, null /*baseSymbol*/) is { } res)
                    {
                        return (res, entryKind.Node);
                    }
                }
            }

            // symbolAtLocation for a binding element is the local symbol. See if the search symbol is the property.
            // Don't do this when populating search set for a rename when prefix and suffix text will be provided -- just rename the local.
            if (!isForRenamePopulateSearchSymbolSet)
            {
                Symbol bindingElementPropertySymbol;
                if (onlyIncludeBindingElementAtReferenceLocation)
                {
                    if (!isObjectBindingElementWithoutPropertyName(location.Parent))
                    {
                        return (null, entryKind.None);
                    }
                    bindingElementPropertySymbol = getPropertySymbolFromBindingElement(checker, location.Parent);
                }
                else
                {
                    bindingElementPropertySymbol = getPropertySymbolOfObjectBindingPatternWithoutPropertyName(symbol, checker);
                }
                return bindingElementPropertySymbol == null
                    ? (null, entryKind.None)
                    : (fromRoot(bindingElementPropertySymbol, visitor), entryKind.SearchedPropertyFoundLocal);
            }

            Debug.Assert(isForRenamePopulateSearchSymbolSet);

            // due to the above assert and the arguments at the uses of this function,
            // (onlyIncludeBindingElementAtReferenceLocation <=> !providePrefixAndSuffixTextForRename) holds
            bool includeOriginalSymbolOfBindingElement = onlyIncludeBindingElementAtReferenceLocation;

            if (includeOriginalSymbolOfBindingElement)
            {
                if (getPropertySymbolOfObjectBindingPatternWithoutPropertyName(symbol, checker) is { } bindingElementPropertySymbol)
                {
                    return (fromRoot(bindingElementPropertySymbol, visitor), entryKind.SearchedPropertyFoundLocal);
                }
            }
            return (null, entryKind.None);
        }

        private Symbol fromRoot<TVisitor>(Symbol sym, TVisitor visitor) where TVisitor : struct, relatedSymbolVisitor
        {
            // If this is a union property:
            //   - In populateSearchSymbolsSet we will add all the symbols from all its source symbols in all unioned types.
            //   - In findRelatedSymbol, we will just use the union symbol if any source symbol is included in the search.
            // If the symbol is an instantiation from a another symbol (e.g. widened symbol):
            //   - In populateSearchSymbolsSet, add the root the list
            //   - In findRelatedSymbol, return the source symbol if that is in the search. (Do not return the instantiation symbol.)
            foreach (var rootSymbol in checker.GetRootSymbols(sym) ?? [])
            {
                if (visitor.cbSymbol(sym, rootSymbol, null /*baseSymbol*/) is { } result)
                {
                    return result;
                }
                // Add symbol of properties/methods of the same name in base classes and implemented interfaces definitions
                if (rootSymbol.Parent() != null && (rootSymbol.Parent().Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) != 0 && visitor.allowBaseTypes(rootSymbol) &&
                    fromBaseTypes(sym, rootSymbol, visitor) is { } baseResult)
                {
                    return baseResult;
                }
            }
            return null;
        }

        private Symbol fromBaseTypes<TVisitor>(Symbol sym, Symbol rootSymbol, TVisitor visitor) where TVisitor : struct, relatedSymbolVisitor =>
            getPropertySymbolsFromBaseTypes(rootSymbol.Parent(), rootSymbol.Name(), checker, @base => visitor.cbSymbol(sym, rootSymbol, @base));

        /// <summary>Search for all occurrences of an identifier in a source file (and filter out the ones that match).</summary>
        private void searchForName(SourceFile sourceFile, refSearch search)
        {
            if (sourceFile.GetNameTable().ContainsKey(search.escapedText))
            {
                getReferencesInSourceFile(sourceFile, search, true /*addReferencesHere*/);
            }
        }

        private bool explicitlyInheritsFrom(Symbol symbol, Symbol parent)
        {
            if (symbol == parent)
            {
                return true;
            }

            // Check cache first
            var key = (symbol, parent);
            if (inheritsFromCache.TryGetValue(key, out bool cached))
            {
                return cached;
            }

            // Set to false initially to prevent infinite recursion
            inheritsFromCache[key] = false;

            foreach (var declaration in symbol.Declarations() ?? [])
            {
                foreach (var typeReference in getAllSuperTypeNodes(declaration))
                {
                    if (checker.GetTypeAtLocation(typeReference)?.Symbol() is { } typeSymbol && explicitlyInheritsFrom(typeSymbol, parent))
                    {
                        // Update cache with the actual result
                        inheritsFromCache[key] = true;
                        return true;
                    }
                }
            }
            return false;
        }
    }

    internal static void forEachDescendantOfKind(Node node, Kind kind, Action<Node> action)
    {
        var visitor = new descendantVisitor(kind, action);
        node.ForEachChild(ref visitor);
    }

    private readonly struct descendantVisitor(Kind kind, Action<Node> action) : INodeVisitor
    {
        public bool Visit(Node child)
        {
            if (child.Kind == kind)
            {
                action(child);
            }
            var self = this;
            child.ForEachChild(ref self);
            return false;
        }
    }
}

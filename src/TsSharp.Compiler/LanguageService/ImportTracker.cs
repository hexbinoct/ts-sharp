// Ported from TypeScript v7.1.2: tsc/internal/ls/importTracker.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.LanguageServices;

internal enum ImpExpKind
{
    Unknown,
    Import,
    Export,
}

internal sealed record ImportExportSymbol(ImpExpKind kind, Symbol symbol, ExportInfo exportInfo);

internal enum ExportKind
{
    Named = 0,
    Default = 1,
    ExportEquals = 2,
    UMD = 3,
    Module = 4,
}

internal sealed record ExportInfo(Symbol exportingModuleSymbol, ExportKind exportKind);

internal readonly record struct LocationAndSymbol(Node importLocation, Symbol importSymbol);

internal sealed record ImportsResult(List<LocationAndSymbol> importSearches, List<Node> singleReferences, SourceFile[] indirectUsers);

internal enum ModuleReferenceKind
{
    Import,
    Reference,
    Implicit,
}

/// <summary>ModuleReference represents a reference to a module, either via import, &lt;reference>, or implicit reference</summary>
/// <param name="kind">which of the three</param>
/// <param name="literal">for import and implicit kinds (StringLiteralLike)</param>
/// <param name="referencingFile">the file with the reference; not set for imports</param>
/// <param name="ref">for reference kind</param>
internal readonly record struct ModuleReference(ModuleReferenceKind kind, Node literal, SourceFile referencingFile, FileReference? @ref);

/// <summary>What <see cref="forEachImport"/> calls for each import. (Go: a closure.)</summary>
internal interface importVisitor
{
    void Visit(Node importStatement, Node imported);
}

/// <summary>
/// Finds the imports of an export. (Go: a function that <c>createImportTracker</c> returns.) Create it lazily to avoid
/// calling `getDirectImportsMap` unnecessarily.
/// </summary>
internal sealed class ImportTracker(Context ctx, Program program, SourceFile[] sourceFiles, HashSet<RootedFilePath> sourceFilesSet, Checker checker)
{
    private readonly Dictionary<Symbol, List<Node>> allDirectImports = getDirectImportsMap(ctx, program, sourceFiles, checker);

    public ImportsResult getImports(Symbol exportSymbol, ExportInfo exportInfo, bool isForRename)
    {
        var finder = new importersFinder(sourceFiles, sourceFilesSet, allDirectImports, exportInfo, checker);
        finder.handleDirectImports(exportInfo.exportingModuleSymbol);
        var indirectUsers = finder.getIndirectUsers();
        var (importSearches, singleReferences) = getSearchesFromDirectImports(finder.directImports, exportSymbol, exportInfo.exportKind, checker, isForRename);
        return new ImportsResult(importSearches, singleReferences, indirectUsers);
    }

    /// <summary>Returns a map from a module symbol to all import statements that directly reference the module</summary>
    private static Dictionary<Symbol, List<Node>> getDirectImportsMap(Context ctx, Program program, SourceFile[] sourceFiles, Checker checker)
    {
        var collector = new directImportCollector(checker);
        foreach (var sourceFile in sourceFiles)
        {
            if (ctx.Err() != null)
            {
                break;
            }
            forEachImport(program, sourceFile, ref collector);
        }
        return collector.Result;
    }

    private readonly struct directImportCollector(Checker checker) : importVisitor
    {
        public readonly Dictionary<Symbol, List<Node>> Result = [];

        public void Visit(Node importDecl, Node moduleSpecifier)
        {
            if (checker.GetSymbolAtLocation(moduleSpecifier) is { } moduleSymbol)
            {
                if (!Result.TryGetValue(moduleSymbol, out var imports))
                {
                    Result.Add(moduleSymbol, imports = []);
                }
                imports.Add(importDecl);
            }
        }
    }

    /// <summary>Go: <c>getImportersForExport</c>, a function with closures over what are fields here.</summary>
    private sealed class importersFinder(
        SourceFile[] sourceFiles,
        HashSet<RootedFilePath> sourceFilesSet,
        Dictionary<Symbol, List<Node>> allDirectImports,
        ExportInfo exportInfo,
        Checker checker)
    {
        public readonly List<Node> directImports = [];
        private readonly List<Node> indirectUserDeclarations = [];
        private readonly HashSet<Node> seenDirectImports = [];
        private readonly HashSet<Node> seenIndirectUsers = [];
        private readonly bool isAvailableThroughGlobal = isSourceFileWithGlobalExports(exportInfo.exportingModuleSymbol.ValueDeclaration());

        private List<Node> getDirectImports(Symbol moduleSymbol) =>
            moduleSymbol != null && allDirectImports.TryGetValue(moduleSymbol, out var imports) ? imports : [];

        /// <summary>Adds a module and all of its transitive dependencies as possible indirect users</summary>
        private void addIndirectUser(Node sourceFileLike, bool addTransitiveDependencies)
        {
            // When isAvailableThroughGlobal, getIndirectUsers already returns all source files,
            // so indirectUserDeclarations is never consulted. Nothing to do here.
            if (isAvailableThroughGlobal)
            {
                return;
            }
            if (!seenIndirectUsers.Add(sourceFileLike))
            {
                return;
            }
            indirectUserDeclarations.Add(sourceFileLike);
            if (!addTransitiveDependencies)
            {
                return;
            }
            var moduleSymbol = checker.GetMergedSymbol(sourceFileLike.Symbol());
            if (moduleSymbol == null)
            {
                return;
            }
            Debug.Assert((moduleSymbol.Flags() & SymbolFlags.Module) != 0);
            foreach (var directImport in getDirectImports(moduleSymbol))
            {
                if (!IsImportTypeNode(directImport))
                {
                    addIndirectUser(getSourceFileLikeForImportDeclaration(directImport), true /*addTransitiveDependencies*/);
                }
            }
        }

        private static bool isExported(Node node, bool stopAtAmbientModule)
        {
            while (node != null && !(stopAtAmbientModule && isAmbientModuleDeclaration(node)))
            {
                if (HasSyntacticModifier(node, ModifierFlags.Export))
                {
                    return true;
                }
                node = node.Parent;
            }
            return false;
        }

        private void handleImportCall(Node importCall)
        {
            var top = FindAncestor(importCall, isAmbientModuleDeclaration) ?? GetSourceFileOfNode(importCall);
            addIndirectUser(top, isExported(importCall, true /*stopAtAmbientModule*/));
        }

        private void handleNamespaceImport(Node importDeclaration, Node name, bool isReExport, bool alreadyAddedDirect)
        {
            if (exportInfo.exportKind == ExportKind.ExportEquals)
            {
                // This is a direct import, not import-as-namespace.
                if (!alreadyAddedDirect)
                {
                    directImports.Add(importDeclaration);
                }
            }
            else if (!isAvailableThroughGlobal)
            {
                var sourceFileLike = getSourceFileLikeForImportDeclaration(importDeclaration);
                Debug.Assert(IsSourceFile(sourceFileLike) || IsModuleDeclaration(sourceFileLike));
                addIndirectUser(sourceFileLike, isReExport || findNamespaceReExports(sourceFileLike, name, checker));
            }
        }

        public void handleDirectImports(Symbol exportingModuleSymbol)
        {
            foreach (var direct in getDirectImports(exportingModuleSymbol))
            {
                if (!seenDirectImports.Add(direct))
                {
                    continue;
                }
                // !!! cancellation
                switch (direct.Kind)
                {
                    case Kind.CallExpression:
                        if (IsImportCall(direct))
                        {
                            handleImportCall(direct);
                        }
                        else if (!isAvailableThroughGlobal)
                        {
                            var parent = direct.Parent;
                            if (exportInfo.exportKind == ExportKind.ExportEquals && IsVariableDeclaration(parent) && IsIdentifier(parent.Name()))
                            {
                                directImports.Add(parent.Name());
                            }
                        }
                        break;
                    case Kind.Identifier:
                        // Nothing
                        break;
                    case Kind.ImportEqualsDeclaration:
                        handleNamespaceImport(direct, direct.Name(), HasSyntacticModifier(direct, ModifierFlags.Export), false /*alreadyAddedDirect*/);
                        break;
                    case Kind.ImportDeclaration:
                    case Kind.JSImportDeclaration:
                    case Kind.JSDocImportTag:
                        directImports.Add(direct);
                        if (direct.ImportClause()?.AsImportClause().NamedBindings is { } namedBindings && IsNamespaceImport(namedBindings))
                        {
                            handleNamespaceImport(direct, namedBindings.Name(), false /*isReExport*/, true /*alreadyAddedDirect*/);
                            break;
                        }
                        if (!isAvailableThroughGlobal && IsDefaultImport(direct))
                        {
                            addIndirectUser(getSourceFileLikeForImportDeclaration(direct), false);
                            // Add a check for indirect uses to handle synthetic default imports
                        }
                        break;
                    case Kind.ExportDeclaration:
                        var exportClause = direct.AsExportDeclaration().ExportClause;
                        if (exportClause == null)
                        {
                            // This is `export * from "foo"`, so imports of this module may import the export too.
                            handleDirectImports(getContainingModuleSymbol(direct, checker));
                        }
                        else if (IsNamespaceExport(exportClause))
                        {
                            // `export * as foo from "foo"` add to indirect uses
                            addIndirectUser(getSourceFileLikeForImportDeclaration(direct), true /*addTransitiveDependencies*/);
                        }
                        else
                        {
                            // This is `export { foo } from "foo"` and creates an alias symbol, so recursive search will get handle re-exports.
                            directImports.Add(direct);
                        }
                        break;
                    case Kind.ImportType:
                        // Only check for typeof import('xyz')
                        if (!isAvailableThroughGlobal && direct.AsImportTypeNode().IsTypeOf && direct.AsImportTypeNode().Qualifier == null && isExported(direct, false))
                        {
                            addIndirectUser(GetSourceFileOfNode(direct), true /*addTransitiveDependencies*/);
                        }
                        directImports.Add(direct);
                        break;
                    default:
                        Debug.FailBadSyntaxKind(direct, "Unexpected import kind.");
                        break;
                }
            }
        }

        public SourceFile[] getIndirectUsers()
        {
            if (isAvailableThroughGlobal)
            {
                // It has `export as namespace`, so anything could potentially use it.
                return sourceFiles;
            }
            // Module augmentations may use this module's exports without importing it.
            foreach (var decl in exportInfo.exportingModuleSymbol.Declarations() ?? [])
            {
                if (IsExternalModuleAugmentation(decl) && sourceFilesSet.Contains(GetSourceFileOfNode(decl).FileName()))
                {
                    addIndirectUser(decl, false);
                }
            }
            // This may return duplicates (if there are multiple module declarations in a single source file, all importing the same thing as a namespace), but `State.markSearchedSymbol` will handle that.
            return indirectUserDeclarations.ConvertAll(GetSourceFileOfNode).ToArray();
        }
    }
}

public static partial class LanguageServiceUtil
{
    /// <summary>Calls `action` for each import, re-export, or require() in a file</summary>
    internal static void forEachImport<TVisitor>(Program program, SourceFile sourceFile, ref TVisitor action) where TVisitor : struct, importVisitor
    {
        var (_, jsxSpecifier) = program.GetJSXRuntimeImportSpecifier(sourceFile.PathKey());
        var importHelpersSpecifier = program.GetImportHelpersImportSpecifier(sourceFile.PathKey());
        var imports = sourceFile.Imports() ?? [];
        if (sourceFile.ExternalModuleIndicator != null || imports.Length != 0 || jsxSpecifier != null || importHelpersSpecifier != null)
        {
            foreach (var i in imports)
            {
                action.Visit(ImportFromModuleSpecifier(i), i);
            }
            foreach (var i in (ReadOnlySpan<Node>)[jsxSpecifier, importHelpersSpecifier])
            {
                if (i != null)
                {
                    action.Visit(ImportFromModuleSpecifier(i), i);
                }
            }
        }
        else
        {
            foreach (var node in possibleImportOrExportStatements(sourceFile))
            {
                switch (node.Kind)
                {
                    case Kind.ExportDeclaration:
                    case Kind.ImportDeclaration:
                    case Kind.JSImportDeclaration:
                        if (node.ModuleSpecifier() is { } specifier && IsStringLiteral(specifier))
                        {
                            action.Visit(node, specifier);
                        }
                        break;
                    case Kind.ImportEqualsDeclaration:
                        if (isExternalModuleImportEquals(node))
                        {
                            action.Visit(node, node.AsImportEqualsDeclaration().ModuleReference.Expression());
                        }
                        break;
                }
            }
        }
    }

    /// <summary>Go: <c>forEachPossibleImportOrExportStatement</c>: the statements of a file or an ambient module, and of the ambient modules in it.</summary>
    internal static IEnumerable<Node> possibleImportOrExportStatements(Node sourceFileLike)
    {
        foreach (var statement in getStatementsOfSourceFileLike(sourceFileLike))
        {
            yield return statement;
            if (isAmbientModuleDeclaration(statement))
            {
                foreach (var nested in possibleImportOrExportStatements(statement))
                {
                    yield return nested;
                }
            }
        }
    }

    internal static Node getSourceFileLikeForImportDeclaration(Node node)
    {
        if (IsCallExpression(node) || IsJSDocImportTag(node))
        {
            return GetSourceFileOfNode(node);
        }
        var parent = node.Parent;
        if (IsSourceFile(parent))
        {
            return parent;
        }
        Debug.Assert(IsModuleBlock(parent) && isAmbientModuleDeclaration(parent.Parent));
        return parent.Parent;
    }

    internal static bool isAmbientModuleDeclaration(Node node) => IsModuleDeclaration(node) && IsStringLiteral(node.Name());

    internal static Node[] getStatementsOfSourceFileLike(Node node) =>
        (IsSourceFile(node) ? node.Statements() : node.Body()?.Statements()) ?? [];

    internal static Symbol getContainingModuleSymbol(Node importer, Checker checker) =>
        checker.GetMergedSymbol(getSourceFileLikeForImportDeclaration(importer).Symbol());

    /// <summary>Returns 'true' is the namespace 'name' is re-exported from this module, and 'false' if it is only used locally</summary>
    internal static bool findNamespaceReExports(Node sourceFileLike, Node name, Checker checker)
    {
        var namespaceImportSymbol = checker.GetSymbolAtLocation(name);
        foreach (var statement in possibleImportOrExportStatements(sourceFileLike))
        {
            if (!IsExportDeclaration(statement))
            {
                continue;
            }
            var exportClause = statement.AsExportDeclaration().ExportClause;
            if (statement.ModuleSpecifier() == null && exportClause != null && IsNamedExports(exportClause))
            {
                foreach (var element in exportClause.Elements())
                {
                    if (checker.GetExportSpecifierLocalTargetSymbol(element) == namespaceImportSymbol)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    internal static (List<LocationAndSymbol> importSearches, List<Node> singleReferences) getSearchesFromDirectImports(List<Node> directImports, Symbol exportSymbol, ExportKind exportKind, Checker checker, bool isForRename)
    {
        var importSearches = new List<LocationAndSymbol>();
        var singleReferences = new List<Node>();

        foreach (var decl in directImports)
        {
            handleImport(decl);
        }
        return (importSearches, singleReferences);

        void addSearch(Node location, Symbol symbol) => importSearches.Add(new LocationAndSymbol(location, symbol));

        // Use name of "default" even in `export =` case because we may have allowSyntheticDefaultImports
        bool isNameMatch(string name) => name == exportSymbol.Name() || exportKind != ExportKind.Named && name == InternalSymbolNameDefault;

        // `import x = require("./x")` or `import * as x from "./x"`.
        // An `export =` may be imported by this syntax, so it may be a direct import.
        // If it's not a direct import, it will be in `indirectUsers`, so we don't have to do anything here.
        void handleNamespaceImportLike(Node importName)
        {
            // Don't rename an import that already has a different name than the export.
            if (exportKind == ExportKind.ExportEquals && (!isForRename || isNameMatch(importName.Text())))
            {
                addSearch(importName, checker.GetSymbolAtLocation(importName));
            }
        }

        void searchForNamedImport(Node namedBindings)
        {
            if (namedBindings == null)
            {
                return;
            }
            foreach (var element in namedBindings.Elements())
            {
                var name = element.Name();
                var propertyName = element.PropertyName();
                if (!isNameMatch((propertyName ?? name).Text()))
                {
                    continue;
                }
                if (propertyName != null)
                {
                    // This is `import { foo as bar } from "./a"` or `export { foo as bar } from "./a"`. `foo` isn't a local in the file, so just add it as a single reference.
                    singleReferences.Add(propertyName);
                    // If renaming `{ foo as bar }`, don't touch `bar`, just `foo`.
                    // But do rename `foo` in ` { default as foo }` if that's the original export name.
                    if (!isForRename || name.Text() == exportSymbol.Name())
                    {
                        // Search locally for `bar`.
                        addSearch(name, checker.GetSymbolAtLocation(name));
                    }
                }
                else
                {
                    // (Go asks here for the local target of an export specifier with a property name, which cannot be.)
                    addSearch(name, checker.GetSymbolAtLocation(name));
                }
            }
        }

        void handleImport(Node decl)
        {
            if (IsImportEqualsDeclaration(decl))
            {
                if (isExternalModuleImportEquals(decl))
                {
                    handleNamespaceImportLike(decl.Name());
                }
                return;
            }
            if (IsIdentifier(decl))
            {
                handleNamespaceImportLike(decl);
                return;
            }
            if (IsImportTypeNode(decl))
            {
                if (decl.AsImportTypeNode().Qualifier is { } qualifier)
                {
                    var firstIdentifier = GetFirstIdentifier(qualifier);
                    if (firstIdentifier.Text() == SymbolName(exportSymbol))
                    {
                        singleReferences.Add(firstIdentifier);
                    }
                }
                else if (exportKind == ExportKind.ExportEquals)
                {
                    singleReferences.Add(decl.AsImportTypeNode().Argument.AsLiteralTypeNode().Literal);
                }
                return;
            }
            // Ignore if there's a grammar error
            if (!IsStringLiteral(decl.ModuleSpecifier()))
            {
                return;
            }
            if (IsExportDeclaration(decl))
            {
                if (decl.AsExportDeclaration().ExportClause is { } exportClause && IsNamedExports(exportClause))
                {
                    searchForNamedImport(exportClause);
                }
                return;
            }
            if (decl.ImportClause() is { } importClause)
            {
                if (importClause.AsImportClause().NamedBindings is { } namedBindings)
                {
                    switch (namedBindings.Kind)
                    {
                        case Kind.NamespaceImport:
                            handleNamespaceImportLike(namedBindings.Name());
                            break;
                        case Kind.NamedImports:
                            // 'default' might be accessed as a named import `{ default as foo }`.
                            if (exportKind is ExportKind.Named or ExportKind.Default)
                            {
                                searchForNamedImport(namedBindings);
                            }
                            break;
                    }
                }
                // `export =` might be imported by a default import if `--allowSyntheticDefaultImports` is on, so this handles both ExportKind.Default and ExportKind.ExportEquals.
                // If a default import has the same name as the default export, allow to rename it.
                // Given `import f` and `export default function f`, we will rename both, but for `import g` we will rename just that.
                if (importClause.Name() is { } name && exportKind is ExportKind.Default or ExportKind.ExportEquals && (!isForRename || name.Text() == symbolNameNoDefault(exportSymbol)))
                {
                    addSearch(name, checker.GetSymbolAtLocation(name) /*defaultImportAlias*/);
                }
            }
        }
    }

    internal static ImportExportSymbol getImportOrExportSymbol(Node node, Symbol symbol, Checker checker, bool comingFromExport)
    {
        return getExport() ?? (comingFromExport ? null : getImport());

        ImportExportSymbol exportInfo(Symbol symbol, ExportKind kind) =>
            getExportInfo(symbol, kind, checker) is { } exportInfo ? new ImportExportSymbol(ImpExpKind.Export, symbol, exportInfo) : null;

        ImportExportSymbol getExport()
        {
            var parent = node.Parent;
            var grandparent = parent.Parent;
            if (symbol.ExportSymbol() != null)
            {
                if (IsPropertyAccessExpression(parent))
                {
                    // When accessing an export of a JS module, there's no alias. The symbol will still be flagged as an export even though we're at the use.
                    // So check that we are at the declaration.
                    return IsBinaryExpression(grandparent) && Array.IndexOf(symbol.Declarations() ?? [], parent) >= 0
                        ? getSpecialPropertyExport(grandparent, false /*useLhsSymbol*/)
                        : null;
                }
                return exportInfo(symbol.ExportSymbol(), getExportKindForDeclaration(parent));
            }

            var exportNode = getExportNode(parent, node);
            if (exportNode != null && (HasSyntacticModifier(exportNode, ModifierFlags.Export) || IsImplicitlyExportedJSDocDeclaration(exportNode)))
            {
                if (IsImportEqualsDeclaration(exportNode) && exportNode.AsImportEqualsDeclaration().ModuleReference == node)
                {
                    // We're at `Y` in `export import X = Y`. This is not the exported symbol, the left-hand-side is. So treat this as an import statement.
                    if (comingFromExport)
                    {
                        return null;
                    }
                    var lhsSymbol = checker.GetSymbolAtLocation(exportNode.Name());
                    return new ImportExportSymbol(ImpExpKind.Import, lhsSymbol, null);
                }
                return exportInfo(symbol, getExportKindForDeclaration(exportNode));
            }
            if (IsNamespaceExport(parent))
            {
                return exportInfo(symbol, ExportKind.Named);
            }
            if (IsExportAssignment(parent))
            {
                return getExportAssignmentExport(parent);
            }
            if (IsExportAssignment(grandparent))
            {
                return getExportAssignmentExport(grandparent);
            }
            if (IsBinaryExpression(parent))
            {
                return getSpecialPropertyExport(parent, true /*useLhsSymbol*/);
            }
            if (IsBinaryExpression(grandparent))
            {
                return getSpecialPropertyExport(grandparent, true /*useLhsSymbol*/);
            }
            if (IsJSDocTypedefTag(parent) || IsJSDocCallbackTag(parent))
            {
                return exportInfo(symbol, ExportKind.Named);
            }
            return null;
        }

        ImportExportSymbol getExportAssignmentExport(Node ex)
        {
            // Get the symbol for the `export =` node; its parent is the module it's the export of.
            if (ex.Symbol().Parent() == null)
            {
                return null;
            }
            var exportKind = ex.AsExportAssignment().IsExportEquals ? ExportKind.ExportEquals : ExportKind.Default;
            return new ImportExportSymbol(ImpExpKind.Export, symbol, new ExportInfo(ex.Symbol().Parent(), exportKind));
        }

        // Not meant for use with export specifiers or export assignment.
        static ExportKind getExportKindForDeclaration(Node node) =>
            HasSyntacticModifier(node, ModifierFlags.Default) ? ExportKind.Default : ExportKind.Named;

        ImportExportSymbol getSpecialPropertyExport(Node node, bool useLhsSymbol)
        {
            ExportKind kind;
            switch (GetAssignmentDeclarationKind(node))
            {
                case JSDeclarationKind.ExportsProperty:
                    kind = ExportKind.Named;
                    break;
                case JSDeclarationKind.ModuleExports:
                    kind = ExportKind.ExportEquals;
                    break;
                default:
                    return null;
            }
            var sym = useLhsSymbol ? node.Symbol() : symbol;
            return sym == null ? null : exportInfo(sym, kind);
        }

        ImportExportSymbol getImport()
        {
            if (!isNodeImport(node))
            {
                return null;
            }
            // JS destructuring from `require(...)` is import-like for references, but the binding element
            // itself is still a local variable symbol rather than an alias.
            var importedSymbol = (symbol.Flags() & SymbolFlags.Alias) != 0
                ? checker.GetImmediateAliasedSymbol(symbol)
                : getPropertySymbolOfObjectBindingPatternWithoutPropertyName(symbol, checker);
            if (importedSymbol == null)
            {
                return null;
            }
            // Search on the local symbol in the exporting module, not the exported symbol.
            importedSymbol = skipExportSpecifierSymbol(importedSymbol, checker);
            if (importedSymbol == null)
            {
                return null;
            }
            // Similarly, skip past the symbol for 'export ='
            if (importedSymbol.Name() == "export=")
            {
                importedSymbol = getExportEqualsLocalSymbol(importedSymbol, checker);
                if (importedSymbol == null)
                {
                    return null;
                }
            }
            // If the import has a different name than the export, do not continue searching.
            // If `importedName` is undefined, do continue searching as the export is anonymous.
            // (All imports returned from this function will be ignored anyway if we are in rename and this is a not a named export.)
            string importedName = symbolNameNoDefault(importedSymbol);
            return importedName == "" || importedName == InternalSymbolNameDefault || importedName == symbol.Name()
                ? new ImportExportSymbol(ImpExpKind.Import, importedSymbol, null)
                : null;
        }
    }

    internal static ExportInfo getExportInfo(Symbol exportSymbol, ExportKind exportKind, Checker c)
    {
        // Parent can be nil if an `export` is not at the top-level (which is a compile error).
        if (exportSymbol.Parent() != null)
        {
            var exportingModuleSymbol = c.GetMergedSymbol(exportSymbol.Parent());
            // `export` may appear in a namespace. In that case, just rely on global search.
            if (CheckerUtil.IsExternalModuleSymbol(exportingModuleSymbol))
            {
                return new ExportInfo(exportingModuleSymbol, exportKind);
            }
        }
        return null;
    }

    /// <summary>
    /// If a reference is a class expression, the exported node would be its parent.
    /// If a reference is a variable declaration, the exported node would be the variable statement.
    /// </summary>
    internal static Node getExportNode(Node parent, Node node)
    {
        var declaration = IsVariableDeclaration(parent) ? parent : IsBindingElement(parent) ? WalkUpBindingElementsAndPatterns(parent) : null;
        if (declaration != null)
        {
            return parent.Name() == node && !IsCatchClause(declaration.Parent) && IsVariableStatement(declaration.Parent.Parent)
                ? declaration.Parent.Parent
                : null;
        }
        return parent;
    }

    internal static bool isNodeImport(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.ImportEqualsDeclaration:
                return parent.Name() == node && isExternalModuleImportEquals(parent);
            case Kind.ImportSpecifier:
                // For a rename import `{ foo as bar }`, don't search for the imported symbol. Just find local uses of `bar`.
                return parent.PropertyName() == null;
            case Kind.ImportClause:
            case Kind.NamespaceImport:
                Debug.Assert(parent.Name() == node);
                return true;
            case Kind.BindingElement:
                return IsInJSFile(node) && IsVariableDeclarationInitializedToBareOrAccessedRequire(parent.Parent.Parent);
        }
        return false;
    }

    internal static bool isExternalModuleImportEquals(Node node)
    {
        var moduleReference = node.AsImportEqualsDeclaration().ModuleReference;
        return IsExternalModuleReference(moduleReference) && moduleReference.Expression().Kind == Kind.StringLiteral;
    }

    /// <summary>If at an export specifier, go to the symbol it refers to.</summary>
    internal static Symbol skipExportSpecifierSymbol(Symbol symbol, Checker checker)
    {
        // For `export { foo } from './bar", there's nothing to skip, because it does not create a new alias. But `export { foo } does.
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            if (IsExportSpecifier(declaration) && declaration.PropertyName() == null && declaration.Parent.Parent.ModuleSpecifier() == null)
            {
                return checker.GetExportSpecifierLocalTargetSymbol(declaration) ?? symbol;
            }
            if (IsPropertyAccessExpression(declaration) && IsModuleExportsAccessExpression(declaration.Expression()) && !IsPrivateIdentifier(declaration.Name()))
            {
                // Export of form 'module.exports.propName = expr';
                return checker.GetSymbolAtLocation(declaration);
            }
            if (IsShorthandPropertyAssignment(declaration) && IsBinaryExpression(declaration.Parent.Parent) && GetAssignmentDeclarationKind(declaration.Parent.Parent) == JSDeclarationKind.ModuleExports)
            {
                return checker.GetExportSpecifierLocalTargetSymbol(declaration.Name());
            }
        }
        return symbol;
    }

    internal static Symbol getExportEqualsLocalSymbol(Symbol importedSymbol, Checker checker)
    {
        if ((importedSymbol.Flags() & SymbolFlags.Alias) != 0)
        {
            return checker.GetImmediateAliasedSymbol(importedSymbol);
        }
        var decl = importedSymbol.ValueDeclaration();
        Debug.Assert(decl != null);
        return decl.Kind switch
        {
            Kind.ExportAssignment => decl.Expression().Symbol(),
            Kind.BinaryExpression => decl.AsBinaryExpression().Right.Symbol(),
            Kind.SourceFile => decl.Symbol(),
            _ => null,
        };
    }

    internal static string symbolNameNoDefault(Symbol symbol)
    {
        if (symbol.Name() != InternalSymbolNameDefault)
        {
            return symbol.Name();
        }
        foreach (var decl in symbol.Declarations() ?? [])
        {
            var name = GetNameOfDeclaration(decl);
            if (name != null && IsIdentifier(name))
            {
                return name.Text();
            }
        }
        return "";
    }

    /// <summary>
    /// findModuleReferences finds all references to a module symbol across the given source files.
    /// This includes import statements, &lt;reference> directives, and implicit references (e.g., JSX runtime imports).
    /// </summary>
    internal static List<ModuleReference> findModuleReferences(Program program, SourceFile[] sourceFiles, Symbol searchModuleSymbol, Checker checker)
    {
        var refs = new List<ModuleReference>();
        var searchSourceFile = searchModuleSymbol.ValueDeclaration() is { Kind: Kind.SourceFile } valueDeclaration ? valueDeclaration.AsSourceFile() : null;

        foreach (var referencingFile in sourceFiles)
        {
            if (searchSourceFile != null)
            {
                // Check <reference path> directives
                foreach (var reference in referencingFile.ReferencedFiles ?? [])
                {
                    if (program.GetSourceFileFromReference(referencingFile, reference) == searchSourceFile)
                    {
                        refs.Add(new ModuleReference(ModuleReferenceKind.Reference, null, referencingFile, reference));
                    }
                }

                // Check <reference types> directives
                foreach (var reference in referencingFile.TypeReferenceDirectives ?? [])
                {
                    var referenced = program.GetResolvedTypeReferenceDirectiveFromTypeReferenceDirective(reference, referencingFile);
                    if (referenced != null && referenced.ResolvedFileName == searchSourceFile.FileName())
                    {
                        refs.Add(new ModuleReference(ModuleReferenceKind.Reference, null, referencingFile, reference));
                    }
                }
            }

            // Check all imports (including require() calls)
            var collector = new moduleReferenceCollector(referencingFile, searchModuleSymbol, checker, refs);
            forEachImport(program, referencingFile, ref collector);
        }

        return refs;
    }

    private readonly struct moduleReferenceCollector(SourceFile referencingFile, Symbol searchModuleSymbol, Checker checker, List<ModuleReference> refs) : importVisitor
    {
        public void Visit(Node importDecl, Node moduleSpecifier)
        {
            if (checker.GetSymbolAtLocation(moduleSpecifier) == searchModuleSymbol)
            {
                refs.Add(NodeIsSynthesized(importDecl)
                    ? new ModuleReference(ModuleReferenceKind.Implicit, moduleSpecifier, referencingFile, null)
                    : new ModuleReference(ModuleReferenceKind.Import, moduleSpecifier, null, null));
            }
        }
    }
}

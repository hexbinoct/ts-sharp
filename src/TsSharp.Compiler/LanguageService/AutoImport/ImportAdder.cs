// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/import_adder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using static TsSharp.Ast.AstUtil;
using Debug = TsSharp.Core.Debug;
using Kind = TsSharp.Ast.Kind;
using NodeFactory = TsSharp.Ast.NodeFactory;
using Program = TsSharp.Compiling.Program;
using Type = TsSharp.Checking.Type;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.LanguageServices.AutoImport;

public interface ImportAdder
{
    bool HasFixes();
    void AddImportFromExportedSymbol(Symbol symbol, bool isValidTypeOnlyUseSite);
    void AddImportFix(Fix fix);
    TextEdit[] Edits();
}

/// <summary>addToExistingState tracks modifications to an existing import clause or binding pattern</summary>
internal sealed class addToExistingState
{
    public newImportBinding defaultImport;
    public readonly Dictionary<string, newImportBinding> namedImports = [];
}

/// <summary>importsCollection tracks new imports to be created for a given module specifier</summary>
internal sealed class importsCollection
{
    public newImportBinding defaultImport;
    public readonly Dictionary<string, newImportBinding> namedImports = [];
    public newImportBinding namespaceLikeImport;
    public bool useRequire;
}

/// <summary>
/// Go goes through <see cref="addToExisting"/> and <see cref="newImports"/> in random order. Here it is the order in
/// which the fixes were added, which shows if two edits insert at the same position.
/// </summary>
internal sealed class importAdder(
    Context ctx,
    Checker checker,
    View view,
    FormatCodeSettings formatOptions,
    Converters converters,
    UserPreferences preferences) : ImportAdder
{
    private readonly List<Fix> addToNamespace = []; // Namespace fixes don't conflict, so just build a list
    private readonly List<Fix> importType = []; // JSDoc type import fixes
    private readonly Dictionary<Node, addToExistingState> addToExisting = []; // importClauseOrBindingPattern -> default or named bindings
    private readonly Dictionary<(string moduleSpecifier, bool topLevelTypeOnly), importsCollection> newImports = [];
    // !!! removeExisting, verbatimImports?

    public bool HasFixes() => addToNamespace.Count > 0 || importType.Count > 0 || addToExisting.Count > 0 || newImports.Count > 0;

    // !!! referenceImport
    public void AddImportFromExportedSymbol(Symbol exportedSymbol, bool isValidTypeOnlyUseSite)
    {
        var symbol = checker.GetMergedSymbol(checker.SkipAlias(exportedSymbol));
        // If no exportInfo is found, this means export could not be resolved when we have filtered for autoImportFileExcludePatterns,
        //     so we should not generate an import.
        if (AutoImportUtil.SymbolToExport(symbol, checker) is { } export &&
            getImportFixForSymbol(view.SearchByExportID(export.ExportID), isValidTypeOnlyUseSite) is { } fix)
        {
            // !!! referenceImport -> propertyName
            AddImportFix(fix);
        }
    }

    public TextEdit[] Edits()
    {
        // !!! organize imports?
        var tracker = new Tracker(ctx, view.program.Options(), formatOptions, converters);
        var quotePreference = LsUtilities.GetQuotePreference(view.importingFile, preferences);
        foreach (var fix in addToNamespace)
        {
            AutoImportUtil.addNamespaceQualifier(fix, tracker, view.importingFile, Locale.Default);
        }
        foreach (var fix in importType)
        {
            AutoImportUtil.addImportType(fix, view.importingFile, preferences, tracker, Locale.Default);
        }
        foreach (var (clauseOrPattern, entry) in addToExisting)
        {
            AutoImportUtil.addToExistingImport(tracker, view.importingFile, clauseOrPattern, entry.defaultImport, sortedNamedImports(entry.namedImports), preferences);
        }

        List<Node> newDeclarations = [];
        foreach (var ((moduleSpecifier, _), newImport) in newImports)
        {
            var namedImports = sortedNamedImports(newImport.namedImports);
            newDeclarations.AddRange(newImport.useRequire
                ? AutoImportUtil.getNewRequires(tracker, moduleSpecifier, quotePreference, newImport.defaultImport, namedImports, newImport.namespaceLikeImport)
                : AutoImportUtil.getNewImports(tracker, moduleSpecifier, quotePreference, newImport.defaultImport, namedImports, newImport.namespaceLikeImport, view.program.Options(), preferences));
        }

        if (newDeclarations.Count > 0)
        {
            AutoImportUtil.insertImports(tracker, view.importingFile, [.. newDeclarations], blankLineBetween: true, preferences);
        }

        // Unmappable files are dropped by GetChanges, so a content-mapped importing file that cannot be
        // faithfully rewritten yields no edits rather than a corrupting one.
        return AutoImportUtil.fileEdits(tracker, view.importingFile).edits;
    }

    private static newImportBinding[] sortedNamedImports(Dictionary<string, newImportBinding> m)
    {
        string[] keys = [.. m.Keys];
        GoSort.SortFunc(keys, StringUtil.CompareCodePoints);
        var result = new newImportBinding[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            result[i] = m[keys[i]];
        }
        return result;
    }

    /// <summary>
    /// AddImportFix adds a fix to the import adder, accumulating it with other fixes
    /// so that multiple imports from the same module are coalesced into a single import statement.
    /// </summary>
    public void AddImportFix(Fix fix)
    {
        string symbolName = fix.Name;
        newImportBinding binding(ImportKind kind, newImportBinding previous) => new()
        {
            kind = kind,
            name = symbolName,
            addAsTypeOnly = reduceAddAsTypeOnlyValues(previous?.addAsTypeOnly ?? default, fix.AddAsTypeOnly),
        };

        switch (fix.Kind)
        {
            case AutoImportFixKind.UseNamespace:
                addToNamespace.Add(fix);
                break;
            case AutoImportFixKind.JsdocTypeImport:
                importType.Add(fix);
                break;
            case AutoImportFixKind.AddToExisting:
            {
                var (importClauseOrBindingPattern, _, _) = AutoImportUtil.getAddToExistingImportFix(view.importingFile, fix);
                ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(addToExisting, importClauseOrBindingPattern, out _);
                entry ??= new addToExistingState();

                if (fix.ImportKind == ImportKind.Named)
                {
                    entry.namedImports[symbolName] = binding(ImportKind.Named, entry.namedImports.GetValueOrDefault(symbolName));
                }
                else
                {
                    // Default import
                    Debug.Assert(entry.defaultImport == null || entry.defaultImport.name == symbolName, "(Add to Existing) Default import should be missing or match symbolName");
                    entry.defaultImport = binding(ImportKind.Default, entry.defaultImport);
                }
                break;
            }
            case AutoImportFixKind.AddNew:
            {
                var entry = getNewImportEntry(fix.ModuleSpecifier, fix.ImportKind, fix.UseRequire, fix.AddAsTypeOnly);
                Debug.Assert(entry.useRequire == fix.UseRequire, "(Add new) Tried to add an `import` and a `require` for the same module");

                switch (fix.ImportKind)
                {
                    case ImportKind.Default:
                        Debug.Assert(entry.defaultImport == null || entry.defaultImport.name == symbolName, "(Add new) Default import should be missing or match symbolName");
                        entry.defaultImport = binding(ImportKind.Default, entry.defaultImport);
                        break;

                    case ImportKind.Named:
                    case ImportKind.CommonJS when view.program.Options().VerbatimModuleSyntax.IsTrue():
                        // !!! propertyName
                        entry.namedImports[symbolName] = binding(fix.ImportKind, entry.namedImports.GetValueOrDefault(symbolName));
                        break;

                    case ImportKind.CommonJS:
                    case ImportKind.Namespace:
                        Debug.Assert(entry.namespaceLikeImport == null || entry.namespaceLikeImport.name == symbolName, "Namespacelike import should be missing or match symbolName");
                        entry.namespaceLikeImport = binding(fix.ImportKind, null);
                        break;
                }
                break;
            }
            case AutoImportFixKind.PromoteTypeOnly:
                // Excluding from fix-all
                break;
            default:
                Debug.Fail("Unexpected fix kind: " + (int)fix.Kind);
                break;
        }
    }

    /// <summary>
    /// `NotAllowed` overrides `Required` because one addition of a new import might be required to be type-only
    /// because of `--importsNotUsedAsValues=error`, but if a second addition of the same import is `NotAllowed`
    /// to be type-only, the reason the first one was `Required` - the unused runtime dependency - is now moot.
    /// Alternatively, if one addition is `Required` because it has no value meaning under `--preserveValueImports`
    /// and `--isolatedModules`, it should be impossible for another addition to be `NotAllowed` since that would
    /// mean a type is being referenced in a value location.
    /// </summary>
    private static AddAsTypeOnly reduceAddAsTypeOnlyValues(AddAsTypeOnly prevValue, AddAsTypeOnly newValue) => newValue > prevValue ? newValue : prevValue;

    private importsCollection getNewImportEntry(string moduleSpecifier, ImportKind importKind, bool useRequire, AddAsTypeOnly addAsTypeOnly)
    {
        // A default import that requires type-only makes the whole import type-only.
        // (We could add `default` as a named import, but that style seems undesirable.)
        // Under `--preserveValueImports` and `--importsNotUsedAsValues=error`, if a
        // module default-exports a type but named-exports some values (weird), you would
        // have to use a type-only default import and non-type-only named imports. These
        // require two separate import declarations, so we build this into the map key.
        var typeOnlyEntry = newImports.GetValueOrDefault((moduleSpecifier, true));
        var nonTypeOnlyEntry = newImports.GetValueOrDefault((moduleSpecifier, false));

        bool topLevelTypeOnly = importKind == ImportKind.Default && addAsTypeOnly == AddAsTypeOnly.Required;
        var existing = topLevelTypeOnly ? typeOnlyEntry
            : addAsTypeOnly == AddAsTypeOnly.Allowed ? typeOnlyEntry ?? nonTypeOnlyEntry
            : nonTypeOnlyEntry;
        if (existing != null)
        {
            return existing;
        }
        var newEntry = new importsCollection { useRequire = useRequire };
        newImports[(moduleSpecifier, topLevelTypeOnly)] = newEntry;
        return newEntry;
    }

    private Fix getImportFixForSymbol(List<Export> exports, bool isValidTypeOnlyUseSite)
    {
        List<Fix> fixes = [];
        foreach (var export in exports)
        {
            fixes.AddRange(view.GetFixes(export, false /*forJSX*/, isValidTypeOnlyUseSite, null /*usagePosition*/));
        }
        GoSort.SortFunc(CollectionsMarshal.AsSpan(fixes), view.CompareFixesForRanking);
        return fixes.Count > 0 ? fixes[0] : null;
    }
}

public static partial class AutoImportUtil
{
    public static ImportAdder NewImportAdder(
        Context ctx,
        Checker checker,
        View view,
        FormatCodeSettings formatOptions,
        Converters converters,
        UserPreferences preferences) =>
        new importAdder(ctx, checker, view, formatOptions, converters, preferences);

    public static Node TypeToAutoImportableTypeNode(Checker c, ImportAdder importAdder, Type t, Node contextNode) // !!! flags
    {
        Dictionary<Node, Symbol> idToSymbol = [];
        var typeNode = c.TypeToTypeNode(t, contextNode, NodeBuilding.Flags.None, idToSymbol);
        return typeNode == null ? null : TypeNodeToAutoImportableTypeNode(typeNode, importAdder, idToSymbol);
    }

    /// <summary>
    /// TypeNodeToAutoImportableTypeNode converts import type references in a type node to
    /// simple type references and registers needed imports with the import adder.
    /// </summary>
    public static Node TypeNodeToAutoImportableTypeNode(Node typeNode, ImportAdder importAdder, Dictionary<Node, Symbol> idToSymbol)
    {
        var (referenceTypeNode, importableSymbols) = TryGetAutoImportableReferenceFromTypeNode(typeNode, idToSymbol);
        if (referenceTypeNode != null)
        {
            if (importAdder != null)
            {
                foreach (var symbol in importableSymbols)
                {
                    importAdder.AddImportFromExportedSymbol(symbol, true /*isValidTypeOnlyUseSite*/);
                }
            }
            typeNode = referenceTypeNode;
        }

        // !!! handle type node reuse: nodes needs to be fresh here but also preserve symbols
        return typeNode;
    }

    /// <summary>
    /// Given a type node containing 'import("./a").SomeType&lt;import("./b").OtherType&lt;...&gt;&gt;',
    /// returns an equivalent type reference node with any nested ImportTypeNodes also replaced
    /// with type references, and a list of symbols that must be imported to use the type reference.
    /// </summary>
    public static (Node typeNode, List<Symbol> symbols) TryGetAutoImportableReferenceFromTypeNode(Node importTypeNode, Dictionary<Node, Symbol> idToSymbol)
    {
        List<Symbol> symbols = [];
        NodeVisitor visitor = null;
        var factory = new NodeFactory();
        visitor = NodeVisitor.NewNodeVisitor(visit, factory, default);

        var typeNode = visitor.VisitNode(importTypeNode);
        Debug.Assert(typeNode == null || IsTypeNode(typeNode), "expected a type node");
        return (typeNode, symbols);

        Node visit(Node node)
        {
            if (!IsLiteralImportTypeNode(node) || node.AsImportTypeNode().Qualifier is not { } qualifier)
            {
                return visitor.VisitEachChild(node);
            }
            // Symbol for the left-most thing after the dot
            var firstIdentifier = GetFirstIdentifier(qualifier);
            if (!idToSymbol.TryGetValue(firstIdentifier, out var symbol) || symbol == null)
            {
                // if symbol is missing then this doesn't come from a synthesized import type node
                // it has to be an import type node authored by the user and thus it has to be valid
                // it can't refer to reserved internal symbol names and such
                return visitor.VisitEachChild(node);
            }
            string name = getNameForExportedSymbol(symbol, false /*preferCapitalized*/);
            if (name != firstIdentifier.Text())
            {
                qualifier = replaceFirstIdentifierOfEntityName(factory, qualifier, factory.NewIdentifier(name));
            }
            symbols.Add(symbol);
            return factory.NewTypeReferenceNode(qualifier, visitor.VisitNodes(node.AsImportTypeNode().TypeArguments));
        }
    }

    /// <summary>
    /// If a type checker and multiple files are available, consider using `forEachNameOfDefaultExport`
    /// instead, which searches for names of re-exported defaults/namespaces in target files.
    /// </summary>
    internal static string getNameForExportedSymbol(Symbol symbol, bool preferCapitalized)
    {
        if (symbol.Name() is InternalSymbolNameExportEquals or InternalSymbolNameDefault)
        {
            // Names for default exports:
            // - export default foo => foo
            // - export { foo as default } => foo
            // - export default 0 => filename converted to camelCase
            string name = getDefaultLikeExportNameFromDeclaration(symbol);
            if (name != "")
            {
                return name;
            }
            Debug.Assert(symbol.Parent() != null, "Expected exported symbol to have module symbol as parent");
            return LsUtilities.ModuleSymbolToValidIdentifier(symbol.Parent(), preferCapitalized);
        }
        return symbol.Name();
    }

    private static Node replaceFirstIdentifierOfEntityName(NodeFactory factory, Node name, Node newIdentifier) =>
        name.Kind == Kind.Identifier
            ? newIdentifier
            : factory.NewQualifiedName(
                replaceFirstIdentifierOfEntityName(factory, name.AsQualifiedName().Left, newIdentifier),
                name.AsQualifiedName().Right);
}

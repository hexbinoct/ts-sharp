// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/fix.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.ModuleSpecifiers;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using Debug = TsSharp.Core.Debug;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.LanguageServices.AutoImport;

internal sealed class newImportBinding
{
    public ImportKind kind;
    public string propertyName = "";
    public string name = "";
    public AddAsTypeOnly addAsTypeOnly;
}

/// <summary>Go embeds the <see cref="AutoImportFix"/>; here properties forward to it.</summary>
public sealed class Fix
{
    public AutoImportFix AutoImportFix;

    public ResultKind ModuleSpecifierKind;
    public bool IsReExport;
    public RootedFilePath ModuleFileName;
    public Node TypeOnlyAliasDeclaration;

    public AutoImportFixKind Kind => AutoImportFix.Kind;
    public string Name => AutoImportFix.Name;
    public ImportKind ImportKind => AutoImportFix.ImportKind;
    public bool UseRequire => AutoImportFix.UseRequire;
    public AddAsTypeOnly AddAsTypeOnly => AutoImportFix.AddAsTypeOnly;
    public string ModuleSpecifier => AutoImportFix.ModuleSpecifier;
    public int ImportIndex => AutoImportFix.ImportIndex;
    public Position? UsagePosition => AutoImportFix.UsagePosition;
    public string NamespacePrefix => AutoImportFix.NamespacePrefix;

    /// <summary>
    /// Edits produces the text edits and a human-readable description for the fix. The returned bool is false
    /// when the fix targets a content-mapped file and any edit could not be placed within a single verbatim
    /// span, meaning it cannot be safely applied to the original text and the caller should discard it.
    /// </summary>
    public (TextEdit[] edits, string description, bool safe) Edits(
        Context ctx,
        SourceFile file,
        CompilerOptions compilerOptions,
        FormatCodeSettings formatOptions,
        Converters converters,
        UserPreferences preferences,
        bool includeSymbolNameInDescription)
    {
        var locale = LocaleUtil.FromContext(ctx);
        var tracker = new Tracker(ctx, compilerOptions, formatOptions, converters);
        string description;
        switch (Kind)
        {
            case AutoImportFixKind.UseNamespace:
                description = AutoImportUtil.addNamespaceQualifier(this, tracker, file, locale);
                break;
            case AutoImportFixKind.AddToExisting:
            {
                if ((file.Imports()?.Length ?? 0) <= ImportIndex)
                {
                    throw new InvalidOperationException("import index out of range");
                }
                var (importClauseOrBindingPattern, defaultImport, namedImport) = AutoImportUtil.getAddToExistingImportFix(file, this);
                AutoImportUtil.addToExistingImport(tracker, file, importClauseOrBindingPattern, defaultImport, namedImport == null ? [] : [namedImport], preferences);
                description = includeSymbolNameInDescription
                    ? Diagnostics.Import_0_from_1.Localize(locale, Name, ModuleSpecifier)
                    : Diagnostics.Update_import_from_0.Localize(locale, ModuleSpecifier);
                break;
            }
            case AutoImportFixKind.AddNew:
            {
                var defaultImport = ImportKind == ImportKind.Default ? new newImportBinding { name = Name, addAsTypeOnly = AddAsTypeOnly } : null;
                newImportBinding[] namedImports = ImportKind == ImportKind.Named ? [new newImportBinding { name = Name, addAsTypeOnly = AddAsTypeOnly }] : [];
                var namespaceLikeImport = ImportKind is ImportKind.Namespace or ImportKind.CommonJS ? new newImportBinding { kind = ImportKind, name = Name } : null;

                var quotePreference = LsUtilities.GetQuotePreference(file, preferences);
                var declarations = UseRequire
                    ? AutoImportUtil.getNewRequires(tracker, ModuleSpecifier, quotePreference, defaultImport, namedImports, namespaceLikeImport)
                    : AutoImportUtil.getNewImports(tracker, ModuleSpecifier, quotePreference, defaultImport, namedImports, namespaceLikeImport, compilerOptions, preferences);

                AutoImportUtil.insertImports(tracker, file, [.. declarations], blankLineBetween: true, preferences);
                description = includeSymbolNameInDescription
                    ? Diagnostics.Import_0_from_1.Localize(locale, Name, ModuleSpecifier)
                    : Diagnostics.Add_import_from_0.Localize(locale, ModuleSpecifier);
                break;
            }
            case AutoImportFixKind.PromoteTypeOnly:
            {
                var promotedDeclaration = AutoImportUtil.promoteFromTypeOnly(tracker, TypeOnlyAliasDeclaration, compilerOptions, file, preferences);
                description = promotedDeclaration.Kind == Ast.Kind.ImportSpecifier
                    ? Diagnostics.Remove_type_from_import_of_0_from_1.Localize(locale, Name, AutoImportUtil.getModuleSpecifierText(promotedDeclaration.Parent.Parent))
                    : Diagnostics.Remove_type_from_import_declaration_from_0.Localize(locale, AutoImportUtil.getModuleSpecifierText(promotedDeclaration));
                break;
            }
            case AutoImportFixKind.JsdocTypeImport:
                description = AutoImportUtil.addImportType(this, file, preferences, tracker, locale);
                break;
            default:
                throw new InvalidOperationException("unimplemented fix edit");
        }
        var (edits, safe) = AutoImportUtil.fileEdits(tracker, file);
        return (edits, description, safe);
    }
}

internal readonly record struct existingImport(Node node, string moduleSpecifier, int index);

/// <summary>fileSyntaxKind represents the detected module syntax of a source file.</summary>
internal enum fileSyntaxKind
{
    Ambiguous,
    ESM,
    CJS,
}

public static partial class AutoImportUtil
{
    /// <summary>
    /// fileEdits returns the edits recorded for file, along with whether they are safe to apply. GetChanges
    /// drops the edits of any content-mapped file that cannot be faithfully mapped back to the original text,
    /// so an empty result with safe == false means the fix could not be represented and must be discarded.
    /// </summary>
    internal static (TextEdit[] edits, bool safe) fileEdits(Tracker tracker, SourceFile file)
    {
        var (changes, unmappable) = tracker.GetChanges();
        return (changes.GetValueOrDefault(file.OriginalFileName()), unmappable is not { Length: > 0 });
    }

    internal static string addImportType(Fix f, SourceFile file, UserPreferences preferences, Tracker tracker, Locale locale)
    {
        if (f.UsagePosition is not { } usagePosition)
        {
            throw new InvalidOperationException("UsagePosition must be set for JSDoc type import fix");
        }
        var quoteChar = LsUtilities.GetQuotePreference(file, preferences).GetQuoteChar();
        string importTypePrefix = "import(" + LsUtilities.QuoteString(f.ModuleSpecifier, quoteChar) + ").";
        tracker.InsertText(file, usagePosition, importTypePrefix);
        return Diagnostics.Change_0_to_1.Localize(locale, f.Name, importTypePrefix + f.Name);
    }

    internal static string addNamespaceQualifier(Fix f, Tracker tracker, SourceFile file, Locale locale)
    {
        if (f.UsagePosition is not { } usagePosition || f.NamespacePrefix == "")
        {
            throw new InvalidOperationException("namespace fix requires usage position and prefix");
        }
        string qualified = f.NamespacePrefix + "." + f.Name;
        tracker.InsertText(file, usagePosition, f.NamespacePrefix + ".");
        return Diagnostics.Change_0_to_1.Localize(locale, f.Name, qualified);
    }

    /// <summary>One of `defaultImport` or `namedImport` will be present.</summary>
    internal static (Node importClauseOrBindingPattern, newImportBinding defaultImport, newImportBinding namedImport) getAddToExistingImportFix(SourceFile file, Fix fix)
    {
        if (fix.Kind != AutoImportFixKind.AddToExisting)
        {
            throw new InvalidOperationException("expected add to existing import fix");
        }
        var moduleSpecifier = file.Imports()[fix.ImportIndex];
        var importNode = TryGetImportFromModuleSpecifier(moduleSpecifier) ?? throw new InvalidOperationException("expected import declaration");
        Node importClauseOrBindingPattern;
        switch (importNode.Kind)
        {
            case Kind.ImportDeclaration:
                importClauseOrBindingPattern = importNode.ImportClause() ?? throw new InvalidOperationException("expected import clause");
                break;
            case Kind.CallExpression:
                if (!IsVariableDeclarationInitializedToRequire(importNode.Parent))
                {
                    throw new InvalidOperationException("expected require call expression to be in variable declaration");
                }
                importClauseOrBindingPattern = importNode.Parent.Name();
                if (importClauseOrBindingPattern == null || !IsObjectBindingPattern(importClauseOrBindingPattern))
                {
                    throw new InvalidOperationException("expected object binding pattern in variable declaration");
                }
                break;
            default:
                throw new InvalidOperationException("expected import declaration or require call expression");
        }

        return (
            importClauseOrBindingPattern,
            fix.ImportKind == ImportKind.Default ? new newImportBinding { kind = ImportKind.Default, name = fix.Name, addAsTypeOnly = fix.AddAsTypeOnly } : null,
            fix.ImportKind == ImportKind.Named ? new newImportBinding { kind = ImportKind.Named, name = fix.Name, addAsTypeOnly = fix.AddAsTypeOnly } : null);
    }

    internal static void addToExistingImport(
        Tracker ct,
        SourceFile file,
        Node importClauseOrBindingPattern,
        newImportBinding defaultImport,
        newImportBinding[] namedImports,
        UserPreferences preferences)
    {
        var factory = ct.NodeFactory;
        switch (importClauseOrBindingPattern.Kind)
        {
            case Kind.ObjectBindingPattern:
                if (defaultImport != null)
                {
                    addElementToBindingPattern(ct, file, importClauseOrBindingPattern, defaultImport.name, "default");
                }
                foreach (var namedImport in namedImports)
                {
                    addElementToBindingPattern(ct, file, importClauseOrBindingPattern, namedImport.name, "");
                }
                return;
            case Kind.ImportClause:
            {
                var importClause = importClauseOrBindingPattern.AsImportClause();

                // promoteFromTypeOnly = true if we need to promote the entire original clause from type only
                bool promoteFromTypeOnly = importClause.IsTypeOnly() &&
                    (defaultImport is { addAsTypeOnly: AddAsTypeOnly.NotAllowed } || CoreUtil.Some<newImportBinding>(namedImports, i => i.addAsTypeOnly == AddAsTypeOnly.NotAllowed));

                Node[] existingSpecifiers = importClause.NamedBindings is { Kind: Kind.NamedImports } ? importClause.NamedBindings.Elements() : [];

                if (defaultImport != null)
                {
                    Debug.Assert(importClauseOrBindingPattern.Name() == null, "Cannot add a default import to an import clause that already has one");
                    ct.InsertNodeAt(file, AstNavUtil.GetStartOfNode(importClauseOrBindingPattern, file, false), factory.NewIdentifier(defaultImport.name), new NodeOptions { Suffix = ", " });
                }

                if (namedImports.Length > 0)
                {
                    var (specifierComparer, isSorted) = LsUtilities.GetNamedImportSpecifierComparerWithDetection(importClauseOrBindingPattern.Parent, file, preferences);
                    var newSpecifiers = new Node[namedImports.Length];
                    for (int i = 0; i < namedImports.Length; i++)
                    {
                        var namedImport = namedImports[i];
                        newSpecifiers[i] = factory.NewImportSpecifier(
                            (!importClause.IsTypeOnly() || promoteFromTypeOnly) && shouldUseTypeOnly(namedImport.addAsTypeOnly, preferences),
                            namedImport.propertyName != "" ? factory.NewIdentifier(namedImport.propertyName) : null,
                            factory.NewIdentifier(namedImport.name));
                    }
                    GoSort.SortFunc(newSpecifiers, specifierComparer);
                    if (existingSpecifiers.Length > 0 && isSorted != Tristate.TSFalse)
                    {
                        // The sorting preference computed earlier may or may not have validated that these particular
                        // import specifiers are sorted. If they aren't, `getImportSpecifierInsertionIndex` will return
                        // nonsense. So if there are existing specifiers, even if we know the sorting preference, we
                        // need to ensure that the existing specifiers are sorted according to the preference in order
                        // to do a sorted insertion.

                        // If we're promoting the clause from type-only, we need to transform the existing imports
                        // before attempting to insert the new named imports (for comparison purposes only)
                        var specsToCompareAgainst = existingSpecifiers;
                        if (promoteFromTypeOnly)
                        {
                            specsToCompareAgainst = CoreUtil.Map<Node, Node>(existingSpecifiers, e =>
                                factory.NewImportSpecifier(true /*isTypeOnly*/, e.AsImportSpecifier().PropertyName, e.Name()));
                        }

                        foreach (var spec in newSpecifiers)
                        {
                            int insertionIndex = LsUtilities.GetImportSpecifierInsertionIndex(specsToCompareAgainst, spec, specifierComparer);
                            ct.InsertImportSpecifierAtIndex(file, spec, importClause.NamedBindings, insertionIndex);
                        }
                    }
                    else if (existingSpecifiers.Length > 0)
                    {
                        foreach (var spec in newSpecifiers)
                        {
                            ct.InsertNodeInListAfter(file, existingSpecifiers[^1], spec, null);
                        }
                    }
                    else
                    {
                        var newNamedImports = factory.NewNamedImports(factory.NewNodeList(newSpecifiers));
                        if (importClause.NamedBindings != null)
                        {
                            ct.ReplaceNode(file, importClause.NamedBindings, newNamedImports, null);
                        }
                        else
                        {
                            var name = importClauseOrBindingPattern.Name() ??
                                throw new InvalidOperationException("Import clause must have either named imports or a default import");
                            ct.InsertNodeAfter(file, name, newNamedImports);
                        }
                    }
                }

                if (promoteFromTypeOnly)
                {
                    // Delete the 'type' keyword from the import clause
                    ct.Delete(file, getTypeKeywordOfTypeOnlyImport(importClauseOrBindingPattern, file));

                    // Add 'type' modifier to existing specifiers (not newly added ones)
                    // We preserve the type-onlyness of existing specifiers regardless of whether
                    // it would make a difference in emit (user preference).
                    foreach (var specifier in existingSpecifiers)
                    {
                        if (!specifier.AsImportSpecifier().IsTypeOnly)
                        {
                            ct.InsertModifierBefore(file, Kind.TypeKeyword, specifier);
                        }
                    }
                }
                break;
            }
            default:
                throw new InvalidOperationException("Unsupported clause kind: " + importClauseOrBindingPattern.KindString() + " for addToExistingImport");
        }
    }

    private static Node getTypeKeywordOfTypeOnlyImport(Node importClause, SourceFile sourceFile)
    {
        Debug.Assert(importClause.AsImportClause().IsTypeOnly(), "import clause must be type-only");
        // The first child of a type-only import clause is the 'type' keyword
        // import type { foo } from './bar'
        //        ^^^^
        var typeKeyword = AstNavUtil.FindChildOfKind(importClause, Kind.TypeKeyword, sourceFile);
        Debug.Assert(typeKeyword != null, "type-only import clause should have a type keyword");
        return typeKeyword;
    }

    private static void addElementToBindingPattern(Tracker ct, SourceFile file, Node bindingPattern, string name, string propertyName)
    {
        // The arguments are in this order in Go too: the property name ends up as the initializer.
        var element = ct.NodeFactory.NewBindingElement(null, null, ct.NodeFactory.NewIdentifier(name), propertyName == "" ? null : ct.NodeFactory.NewIdentifier(propertyName));
        var elements = bindingPattern.AsBindingPattern().Elements;
        if (elements.Nodes.Length > 0)
        {
            ct.InsertNodeInListAfter(file, elements.Nodes[^1], element, elements);
        }
        else
        {
            ct.ReplaceNode(file, bindingPattern, ct.NodeFactory.NewBindingPattern(Kind.ObjectBindingPattern, ct.NodeFactory.NewNodeList([element])), null);
        }
    }

    internal static List<Node> getNewImports(
        Tracker ct,
        string moduleSpecifier,
        QuotePreference quotePreference,
        newImportBinding defaultImport,
        newImportBinding[] namedImports,
        newImportBinding namespaceLikeImport, // { importKind: ImportKind.CommonJS | ImportKind.Namespace; }
        CompilerOptions compilerOptions,
        UserPreferences preferences)
    {
        var factory = ct.NodeFactory;
        var moduleSpecifierStringLiteral = factory.NewStringLiteral(moduleSpecifier, quotePreference == QuotePreference.Single ? TokenFlags.SingleQuote : TokenFlags.None);
        List<Node> statements = [];
        if (defaultImport != null || namedImports.Length > 0)
        {
            // `verbatimModuleSyntax` should prefer top-level `import type` -
            // even though it's not an error, it would add unnecessary runtime emit.
            bool topLevelTypeOnly = (defaultImport == null || needsTypeOnly(defaultImport.addAsTypeOnly)) &&
                CoreUtil.Every<newImportBinding>(namedImports, i => needsTypeOnly(i.addAsTypeOnly)) ||
                (compilerOptions.VerbatimModuleSyntax.IsTrue() || preferences.PreferTypeOnlyAutoImports.IsTrue()) &&
                defaultImport is not { addAsTypeOnly: AddAsTypeOnly.NotAllowed } &&
                !CoreUtil.Some<newImportBinding>(namedImports, i => i.addAsTypeOnly == AddAsTypeOnly.NotAllowed);

            statements.Add(makeImport(
                ct,
                defaultImport != null ? factory.NewIdentifier(defaultImport.name) : null,
                CoreUtil.Map<newImportBinding, Node>(namedImports, namedImport => factory.NewImportSpecifier(
                    !topLevelTypeOnly && shouldUseTypeOnly(namedImport.addAsTypeOnly, preferences),
                    namedImport.propertyName != "" ? factory.NewIdentifier(namedImport.propertyName) : null,
                    factory.NewIdentifier(namedImport.name))),
                moduleSpecifierStringLiteral,
                topLevelTypeOnly));
        }

        if (namespaceLikeImport != null)
        {
            bool typeOnly = shouldUseTypeOnly(namespaceLikeImport.addAsTypeOnly, preferences);
            statements.Add(namespaceLikeImport.kind == ImportKind.CommonJS
                ? factory.NewImportEqualsDeclaration(
                    null /*modifiers*/,
                    typeOnly,
                    factory.NewIdentifier(namespaceLikeImport.name),
                    factory.NewExternalModuleReference(moduleSpecifierStringLiteral))
                : factory.NewImportDeclaration(
                    null /*modifiers*/,
                    factory.NewImportClause(
                        typeOnly ? Kind.TypeKeyword : Kind.Unknown /*phaseModifier*/,
                        null /*name*/,
                        factory.NewNamespaceImport(factory.NewIdentifier(namespaceLikeImport.name))),
                    moduleSpecifierStringLiteral,
                    null /*attributes*/));
        }
        if (statements.Count == 0)
        {
            throw new InvalidOperationException("No statements to insert for new imports");
        }
        return statements;
    }

    internal static List<Node> getNewRequires(
        Tracker changeTracker,
        string moduleSpecifier,
        QuotePreference quotePreference,
        newImportBinding defaultImport,
        newImportBinding[] namedImports,
        newImportBinding namespaceLikeImport)
    {
        var factory = changeTracker.NodeFactory;
        var quotedModuleSpecifier = factory.NewStringLiteral(moduleSpecifier, quotePreference == QuotePreference.Single ? TokenFlags.SingleQuote : TokenFlags.None);
        List<Node> statements = [];

        // const { default: foo, bar, etc } = require('./mod');
        if (defaultImport != null || namedImports.Length > 0)
        {
            var bindingElements = new List<Node>(namedImports.Length + 1);
            if (defaultImport != null)
            {
                bindingElements.Add(factory.NewBindingElement(
                    null /*dotDotDotToken*/,
                    factory.NewIdentifier("default"),
                    factory.NewIdentifier(defaultImport.name),
                    null /*initializer*/));
            }
            foreach (var namedImport in namedImports)
            {
                bindingElements.Add(factory.NewBindingElement(
                    null /*dotDotDotToken*/,
                    namedImport.propertyName != "" ? factory.NewIdentifier(namedImport.propertyName) : null,
                    factory.NewIdentifier(namedImport.name),
                    null /*initializer*/));
            }
            statements.Add(createConstEqualsRequireDeclaration(
                factory,
                factory.NewBindingPattern(Kind.ObjectBindingPattern, factory.NewNodeList([.. bindingElements])),
                quotedModuleSpecifier));
        }

        // const foo = require('./mod');
        if (namespaceLikeImport != null)
        {
            statements.Add(createConstEqualsRequireDeclaration(factory, factory.NewIdentifier(namespaceLikeImport.name), quotedModuleSpecifier));
        }

        Debug.Assert(statements.Count > 0);
        return statements;
    }

    private static Node createConstEqualsRequireDeclaration(NodeFactory factory, Node name, Node quotedModuleSpecifier) =>
        factory.NewVariableStatement(
            null /*modifiers*/,
            factory.NewVariableDeclarationList(
                factory.NewNodeList(
                [
                    factory.NewVariableDeclaration(
                        name,
                        null /*exclamationToken*/,
                        null /*type*/,
                        factory.NewCallExpression(
                            factory.NewIdentifier("require"),
                            null /*questionDotToken*/,
                            null /*typeArguments*/,
                            factory.NewNodeList([quotedModuleSpecifier]),
                            NodeFlags.None)),
                ]),
                NodeFlags.Const));

    /// <summary>Sorts <paramref name="imports"/>.</summary>
    internal static void insertImports(Tracker ct, SourceFile sourceFile, Node[] imports, bool blankLineBetween, UserPreferences preferences)
    {
        Node[] existingImportStatements = CoreUtil.Filter<Node>(
            sourceFile.Statements.Nodes,
            imports[0].Kind == Kind.VariableStatement ? IsRequireVariableStatement : IsAnyImportSyntax) ?? [];
        var (comparer, isSorted) = LsUtilities.GetOrganizeImportsStringComparerWithDetection(existingImportStatements, preferences);
        Comparison<Node> compareStatements = (a, b) => LsUtilities.CompareImportsOrRequireStatements(a, b, comparer);
        GoSort.SortFunc(imports, compareStatements);
        if (existingImportStatements.Length > 0 && isSorted)
        {
            // Existing imports are sorted, insert each new import at the correct position
            foreach (var newImport in imports)
            {
                int insertionIndex = LsUtilities.GetImportDeclarationInsertIndex(existingImportStatements, newImport, compareStatements);
                if (insertionIndex == 0)
                {
                    // If the first import is top-of-file, insert after the leading comment which is likely the header.
                    var leadingTriviaOption = existingImportStatements[0] == sourceFile.Statements.Nodes[0] ? LeadingTriviaOption.Exclude : LeadingTriviaOption.None;
                    ct.InsertNodeBefore(sourceFile, existingImportStatements[0], newImport, false /*blankLineBetween*/, leadingTriviaOption);
                }
                else
                {
                    ct.InsertNodeAfter(sourceFile, existingImportStatements[insertionIndex - 1], newImport);
                }
            }
        }
        else if (existingImportStatements.Length > 0)
        {
            ct.InsertNodesAfter(sourceFile, existingImportStatements[^1], imports);
        }
        else
        {
            ct.InsertAtTopOfFile(sourceFile, imports, blankLineBetween);
        }
    }

    private static Node makeImport(Tracker ct, Node defaultImport, Node[] namedImports, Node moduleSpecifier, bool isTypeOnly)
    {
        var newNamedImports = namedImports is { Length: > 0 } ? ct.NodeFactory.NewNamedImports(ct.NodeFactory.NewNodeList(namedImports)) : null;
        var importClause = defaultImport != null || newNamedImports != null
            ? ct.NodeFactory.NewImportClause(isTypeOnly ? Kind.TypeKeyword : Kind.Unknown, defaultImport, newNamedImports)
            : null;
        return ct.NodeFactory.NewImportDeclaration(null /*modifiers*/, importClause, moduleSpecifier, null /*attributes*/);
    }

    /// <summary>getAddAsTypeOnly determines if an import should be type-only based on usage context</summary>
    internal static AddAsTypeOnly getAddAsTypeOnly(bool isValidTypeOnlyUseSite, Export export, CompilerOptions compilerOptions)
    {
        if (!isValidTypeOnlyUseSite)
        {
            // Can't use a type-only import if the usage is an emitting position
            return AddAsTypeOnly.NotAllowed;
        }
        if (compilerOptions.VerbatimModuleSyntax.IsTrue() && (export.IsTypeOnly || (export.Flags & SymbolFlags.Value) == 0) ||
            export.IsTypeOnly && (export.Flags & SymbolFlags.Value) != 0)
        {
            // A type-only import is required for this symbol if under verbatimModuleSyntax and it's purely a type
            return AddAsTypeOnly.Required;
        }
        return AddAsTypeOnly.Allowed;
    }

    internal static string getNamespaceLikeImportText(Node declaration)
    {
        switch (declaration.Kind)
        {
            case Kind.VariableDeclaration:
                return declaration.Name() is { Kind: Kind.Identifier } name ? name.Text() : "";
            case Kind.ImportEqualsDeclaration:
                return declaration.Name().Text();
            case Kind.JSDocImportTag:
            case Kind.ImportDeclaration:
                return declaration.ImportClause()?.AsImportClause().NamedBindings is { Kind: Kind.NamespaceImport } namespaceImport ? namespaceImport.Name().Text() : "";
            default:
                return "";
        }
    }

    public static ImportKind GetImportKindForImportStatement(SourceFile importingFile, Export export, Program program) =>
        getImportKind(importingFile, export, program, true /*forceImportKeyword*/);

    internal static ImportKind getImportKind(SourceFile importingFile, Export export, Program program, bool forceImportKeyword)
    {
        if (program.Options().VerbatimModuleSyntax.IsTrue() && program.GetEmitModuleFormatOfFile(importingFile) == ModuleKind.CommonJS)
        {
            return ImportKind.CommonJS;
        }
        switch (export.Syntax)
        {
            case ExportSyntax.DefaultModifier:
            case ExportSyntax.DefaultDeclaration:
                return ImportKind.Default;
            case ExportSyntax.Named when export.ExportName == InternalSymbolNameDefault:
                return ImportKind.Default;
            case ExportSyntax.Named:
            case ExportSyntax.Modifier:
            case ExportSyntax.Star:
            case ExportSyntax.CommonJSExportsProperty:
                return ImportKind.Named;
            case ExportSyntax.Equals:
            case ExportSyntax.CommonJSModuleExports:
            case ExportSyntax.UMD:
                // export.Syntax will be ExportSyntax.Equals for named exports/properties of an export='s target.
                if (export.ExportName != InternalSymbolNameExportEquals)
                {
                    return ImportKind.Named;
                }
                // !!! cache this?
                foreach (var statement in importingFile.Statements.Nodes)
                {
                    // `import foo` parses as an ImportEqualsDeclaration even though it could be an ImportDeclaration
                    if (IsImportEqualsDeclaration(statement) && !NodeIsMissing(statement.AsImportEqualsDeclaration().ModuleReference))
                    {
                        return ImportKind.CommonJS;
                    }
                }
                // !!! this logic feels weird; we're basically trying to predict if shouldUseRequire is going to
                //     be true. The meaning of "default import" is different depending on whether we write it as
                //     a require or an es6 import. The latter, compiled to CJS, has interop built in that will
                //     avoid accessing .default, but if we write a require directly and call it a default import,
                //     we emit an unconditional .default access.
                if (importingFile.ExternalModuleIndicator != null || forceImportKeyword || !IsSourceFileJS(importingFile))
                {
                    return ImportKind.Default;
                }
                return ImportKind.CommonJS;
            default:
                throw new InvalidOperationException("unhandled export syntax kind: ExportSyntax" + export.Syntax);
        }
    }

    /// <summary>
    /// detectSyntax returns whether a source file has unambiguous ESM or CJS syntax.
    /// When moduleDetection is "force", ExternalModuleIndicator may be set to the
    /// source file node itself rather than a genuine syntax indicator, so we fall back
    /// to inspecting the file's Imports() to find actual import/export declarations.
    /// </summary>
    internal static fileSyntaxKind detectSyntax(SourceFile file, CompilerOptions options) => detectSyntaxIndicators(file, options) switch
    {
        (hasESM: false, hasCJS: true) => fileSyntaxKind.CJS,
        (hasESM: true, hasCJS: false) => fileSyntaxKind.ESM,
        _ => fileSyntaxKind.Ambiguous,
    };

    /// <summary>
    /// detectSyntaxIndicators checks whether a source file contains genuine ESM
    /// and/or CJS syntax. Under moduleDetection "force", the cached
    /// ExternalModuleIndicator may be the source file itself rather than a real
    /// statement, so we look at Imports() for actual import/export declarations.
    /// </summary>
    private static (bool hasESM, bool hasCJS) detectSyntaxIndicators(SourceFile file, CompilerOptions options)
    {
        bool hasCJS = file.CommonJSModuleIndicator != null;
        if (options.GetEmitModuleDetectionKind() != ModuleDetectionKind.Force)
        {
            // ExternalModuleIndicator is reliable when moduleDetection is not "force"
            return (file.ExternalModuleIndicator != null, hasCJS);
        }
        // Under moduleDetection "force", ExternalModuleIndicator is set to
        // file.AsNode() when there is no genuine ESM syntax, so only trust it
        // when it points to a real statement node.
        if (file.ExternalModuleIndicator != null && file.ExternalModuleIndicator != file.AsNode())
        {
            return (true, hasCJS);
        }
        // Fall back to scanning Imports() for actual import/export declarations
        // (not require() calls or dynamic imports).
        foreach (var imp in file.Imports() ?? [])
        {
            // ExternalModuleReference: import x = require("...") is ESM-ish syntax
            if ((imp.Flags & NodeFlags.Synthesized) == 0 &&
                imp.Parent is { Kind: Kind.ImportDeclaration or Kind.JSImportDeclaration or Kind.ExportDeclaration or Kind.ExternalModuleReference })
            {
                return (true, hasCJS);
            }
        }
        return (false, hasCJS);
    }

    private static bool needsTypeOnly(AddAsTypeOnly addAsTypeOnly) => addAsTypeOnly == AddAsTypeOnly.Required;

    private static bool shouldUseTypeOnly(AddAsTypeOnly addAsTypeOnly, UserPreferences preferences) =>
        needsTypeOnly(addAsTypeOnly) || addAsTypeOnly != AddAsTypeOnly.NotAllowed && preferences.PreferTypeOnlyAutoImports.IsTrue();

    /// <summary>
    /// This is a simple heuristic to try to avoid creating an import cycle with a barrel re-export.
    /// E.g., do not `import { Foo } from ".."` when you could `import { Foo } from "../Foo"`.
    /// This can produce false positives or negatives if re-exports cross into sibling directories
    /// (e.g. `export * from "../whatever"`) or are not named "index". Technically this should do
    /// a PathKey comparison, but it's not worth it to run a heuristic in such a hot path.
    /// </summary>
    internal static bool isFixPossiblyReExportingImportingFile(Fix fix, RootedFilePath importingFileName, CaseSensitivity caseSensitivity) =>
        fix.IsReExport && isIndexFileName(fix.ModuleFileName) && caseSensitivity.StartsWithDirectory(importingFileName, fix.ModuleFileName.Directory());

    private static bool isIndexFileName(RootedFilePath fileName) =>
        fileName.BaseName() is "index.js" or "index.jsx" or "index.d.ts" or "index.ts" or "index.tsx";

    internal static Node promoteFromTypeOnly(Tracker changes, Node aliasDeclaration, CompilerOptions compilerOptions, SourceFile sourceFile, UserPreferences preferences)
    {
        // See comment in `doAddExistingFix` on constant with the same name.
        var convertExistingToTypeOnly = compilerOptions.VerbatimModuleSyntax;

        switch (aliasDeclaration.Kind)
        {
            case Kind.ImportSpecifier:
            {
                var spec = aliasDeclaration.AsImportSpecifier();
                var parent = aliasDeclaration.Parent;
                if (!spec.IsTypeOnly)
                {
                    // The parent import clause is type-only
                    if (parent is not { Kind: Kind.NamedImports })
                    {
                        throw new InvalidOperationException("ImportSpecifier parent must be NamedImports");
                    }
                    if (parent.Parent is not { Kind: Kind.ImportClause })
                    {
                        throw new InvalidOperationException("NamedImports parent must be ImportClause");
                    }
                    promoteImportClause(changes, parent.Parent, sourceFile, preferences, convertExistingToTypeOnly, aliasDeclaration);
                    return parent.Parent;
                }
                if (parent is { Kind: Kind.NamedImports })
                {
                    var elements = parent.AsNamedImports().Elements.Nodes;
                    if (elements.Length > 1)
                    {
                        // Create a synthetic specifier with isTypeOnly=false to compute sorted position
                        var newSpecifier = changes.NodeFactory.NewImportSpecifier(
                            false /*isTypeOnly*/,
                            spec.PropertyName != null ? changes.NodeFactory.DeepCloneNode(spec.PropertyName) : null,
                            changes.NodeFactory.NewIdentifier(aliasDeclaration.Name().Text()));
                        var (specifierComparer, _) = LsUtilities.GetNamedImportSpecifierComparerWithDetection(parent.Parent.Parent /*ImportDeclaration*/, sourceFile, preferences);
                        int insertionIndex = LsUtilities.GetImportSpecifierInsertionIndex(elements, newSpecifier, specifierComparer);
                        if (insertionIndex != Array.IndexOf(elements, aliasDeclaration))
                        {
                            changes.Delete(sourceFile, aliasDeclaration);
                            changes.InsertImportSpecifierAtIndex(sourceFile, newSpecifier, parent, insertionIndex);
                            return aliasDeclaration;
                        }
                    }
                    // If no re-sorting needed, just remove the 'type' keyword
                    var firstToken = LsUtilities.GetFirstToken(aliasDeclaration, sourceFile);
                    changes.DeleteRange(sourceFile, new TextRange(
                        ScannerUtil.GetTokenPosOfNode(firstToken, sourceFile, false),
                        ScannerUtil.GetTokenPosOfNode(spec.PropertyName ?? aliasDeclaration.Name(), sourceFile, false)));
                }
                return aliasDeclaration;
            }

            case Kind.ImportClause:
                promoteImportClause(changes, aliasDeclaration, sourceFile, preferences, convertExistingToTypeOnly, aliasDeclaration);
                return aliasDeclaration;

            case Kind.NamespaceImport:
                // Promote the parent import clause
                if (aliasDeclaration.Parent is not { Kind: Kind.ImportClause })
                {
                    throw new InvalidOperationException("NamespaceImport parent must be ImportClause");
                }
                promoteImportClause(changes, aliasDeclaration.Parent, sourceFile, preferences, convertExistingToTypeOnly, aliasDeclaration);
                return aliasDeclaration.Parent;

            case Kind.ImportEqualsDeclaration:
            {
                // Remove the 'type' keyword (which is the second token: 'import' 'type' name '=' ...)
                // The type keyword is after 'import' and before the name
                var scan = ScannerUtil.GetScannerForSourceFile(sourceFile, aliasDeclaration.Pos());
                // Skip 'import' keyword to get to 'type'
                scan.Scan();
                deleteTypeKeyword(changes, sourceFile, scan.TokenStart());
                return aliasDeclaration;
            }
            default:
                throw new InvalidOperationException("Unexpected alias declaration kind: " + aliasDeclaration.KindString());
        }
    }

    /// <summary>
    /// promoteImportClause removes the type keyword from an import clause.
    /// Go also looks at allowImportingTsExtensions, but does nothing with it.
    /// </summary>
    private static void promoteImportClause(Tracker changes, Node importClause, SourceFile sourceFile, UserPreferences preferences, Tristate convertExistingToTypeOnly, Node aliasDeclaration)
    {
        // Delete the 'type' keyword
        if (importClause.AsImportClause().PhaseModifier == Kind.TypeKeyword)
        {
            deleteTypeKeyword(changes, sourceFile, importClause.Pos());
        }

        // Handle verbatimModuleSyntax conversion
        // If convertExistingToTypeOnly is true, we need to add 'type' to other specifiers
        // in the same import declaration
        if (convertExistingToTypeOnly.IsTrue() && importClause.AsImportClause().NamedBindings is { Kind: Kind.NamedImports } namedImports)
        {
            var elements = namedImports.AsNamedImports().Elements.Nodes;
            if (elements.Length > 1)
            {
                // Check if the list is sorted and if we need to reorder
                var (_, isSorted) = LsUtilities.GetNamedImportSpecifierComparerWithDetection(importClause.Parent, sourceFile, preferences);

                // If the alias declaration is an ImportSpecifier and the list is sorted,
                // move it to index 0 (since it will be the only non-type-only import)
                if (!isSorted.IsFalse() && aliasDeclaration.Kind == Kind.ImportSpecifier && Array.IndexOf(elements, aliasDeclaration) > 0)
                {
                    // Delete the specifier from its current position
                    changes.Delete(sourceFile, aliasDeclaration);
                    // Insert it at index 0
                    changes.InsertImportSpecifierAtIndex(sourceFile, aliasDeclaration, namedImports, 0);
                }

                // Add 'type' keyword to all other import specifiers that aren't already type-only
                foreach (var element in elements)
                {
                    // Skip the specifier being promoted (if aliasDeclaration is an ImportSpecifier), and those that are type-only
                    if (element != aliasDeclaration && !element.AsImportSpecifier().IsTypeOnly)
                    {
                        changes.InsertModifierBefore(sourceFile, Kind.TypeKeyword, element);
                    }
                }
            }
        }
    }

    /// <summary>
    /// deleteTypeKeyword deletes the 'type' keyword token starting at the given position,
    /// including any trailing whitespace.
    /// </summary>
    private static void deleteTypeKeyword(Tracker changes, SourceFile sourceFile, int startPos)
    {
        var scan = ScannerUtil.GetScannerForSourceFile(sourceFile, startPos);
        if (scan.Token() != Kind.TypeKeyword)
        {
            return;
        }
        int typeEnd = scan.TokenEnd();
        // Skip trailing whitespace
        string text = sourceFile.Text();
        while (typeEnd < text.Length && text[typeEnd] is ' ' or '\t')
        {
            typeEnd++;
        }
        changes.DeleteRange(sourceFile, new TextRange(scan.TokenStart(), typeEnd));
    }

    internal static string getModuleSpecifierText(Node promotedDeclaration)
    {
        Node node;
        if (promotedDeclaration.Kind == Kind.ImportEqualsDeclaration)
        {
            node = promotedDeclaration.AsImportEqualsDeclaration().ModuleReference;
            if (IsExternalModuleReference(node) && node.Expression() is { } expr)
            {
                node = expr;
            }
            else
            {
                return ScannerUtil.GetTextOfNode(node);
            }
        }
        else
        {
            node = promotedDeclaration.Parent.ModuleSpecifier();
        }
        return IsStringLiteralLike(node) ? node.Text() : ScannerUtil.GetTextOfNode(node);
    }

    /// <summary>returns `-1` if `a` is better than `b`</summary>
    internal static int compareModuleSpecifierRelativity(Fix a, Fix b, in ModuleSpecifiers.UserPreferences preferences) =>
        preferences.ImportModuleSpecifierPreference is ImportModuleSpecifierPreference.NonRelative or ImportModuleSpecifierPreference.ProjectRelative
            ? CoreUtil.CompareBooleans(a.ModuleSpecifierKind == ResultKind.Relative, b.ModuleSpecifierKind == ResultKind.Relative)
            : 0;
}

public sealed partial class View
{
    public List<Fix> GetFixes(Export export, bool forJSX, bool isValidTypeOnlyUseSite, Position? usagePosition)
    {
        List<Fix> fixes = [];
        if (tryUseExistingNamespaceImport(export, usagePosition) is { } namespaceFix)
        {
            fixes.Add(namespaceFix);
        }

        if (tryAddToExistingImport(export, isValidTypeOnlyUseSite) is { } existingFix)
        {
            fixes.Add(existingFix);
            return fixes;
        }

        // !!! getNewImportFromExistingSpecifier - even worth it?

        var (moduleSpecifier, moduleSpecifierKind) = GetModuleSpecifier(export, preferences);
        if (moduleSpecifier.IsEmpty)
        {
            return fixes;
        }

        // Check if we need a JSDoc import type fix (for JS files with type-only imports)
        bool isJs = importingFile.FileName().HasJSFileExtension();
        bool importedSymbolHasValueMeaning = (export.Flags & SymbolFlags.Value) != 0 || export.IsUnresolvedAlias();
        if (!importedSymbolHasValueMeaning && isJs && usagePosition != null)
        {
            // For pure types in JS files, use JSDoc import type syntax
            return
            [
                new Fix
                {
                    AutoImportFix = new AutoImportFix
                    {
                        Kind = AutoImportFixKind.JsdocTypeImport,
                        ModuleSpecifier = moduleSpecifier.AsString(),
                        Name = export.Name(),
                        UsagePosition = usagePosition,
                    },
                    ModuleSpecifierKind = moduleSpecifierKind,
                    IsReExport = export.Target.ModuleID != export.ModuleID,
                    ModuleFileName = export.ModuleFileName,
                },
            ];
        }

        var importKind = AutoImportUtil.getImportKind(importingFile, export, program, false /*forceImportKeyword*/);
        var addAsTypeOnly = AutoImportUtil.getAddAsTypeOnly(isValidTypeOnlyUseSite, export, program.Options());

        string name = export.Name();
        if (forJSX && ScannerUtil.IsIntrinsicJsxName(name))
        {
            if (!export.IsRenameable())
            {
                return [];
            }
            int first = CharUtil.CodePointAt(name, 0, out int size);
            var sb = new StringBuilder(name.Length);
            CharUtil.AppendCodePoint(sb, CharUtil.ToUpper(first));
            name = sb.Append(name, size, name.Length - size).ToString();
        }

        fixes.Add(new Fix
        {
            AutoImportFix = new AutoImportFix
            {
                Kind = AutoImportFixKind.AddNew,
                ImportKind = importKind,
                ModuleSpecifier = moduleSpecifier.AsString(),
                Name = name,
                UseRequire = shouldUseRequire(),
                AddAsTypeOnly = addAsTypeOnly,
            },
            ModuleSpecifierKind = moduleSpecifierKind,
            IsReExport = export.Target.ModuleID != export.ModuleID,
            ModuleFileName = export.ModuleFileName,
        });
        return fixes;
    }

    private Fix tryUseExistingNamespaceImport(Export export, Position? usagePosition)
    {
        if (usagePosition == null || AutoImportUtil.getImportKind(importingFile, export, program, false /*forceImportKeyword*/) != ImportKind.Named)
        {
            return null;
        }

        foreach (var existingImport in getExistingImports().Get(export.ModuleID) ?? [])
        {
            string namespacePrefix = AutoImportUtil.getNamespaceLikeImportText(existingImport.node);
            if (namespacePrefix == "" || existingImport.moduleSpecifier == "")
            {
                continue;
            }
            return new Fix
            {
                AutoImportFix = new AutoImportFix
                {
                    Kind = AutoImportFixKind.UseNamespace,
                    Name = export.Name(),
                    ModuleSpecifier = existingImport.moduleSpecifier,
                    ImportKind = ImportKind.Namespace,
                    AddAsTypeOnly = AddAsTypeOnly.Allowed,
                    ImportIndex = existingImport.index,
                    UsagePosition = usagePosition,
                    NamespacePrefix = namespacePrefix,
                },
            };
        }

        return null;
    }

    private Fix tryAddToExistingImport(Export export, bool isValidTypeOnlyUseSite)
    {
        var matchingDeclarations = getExistingImports().Get(export.ModuleID);
        if (matchingDeclarations is not { Count: > 0 })
        {
            return null;
        }

        // Can't use an es6 import for a type in JS.
        if (IsSourceFileJS(importingFile) && (export.Flags & SymbolFlags.Value) == 0 &&
            !CoreUtil.Every<existingImport>(CollectionsMarshal.AsSpan(matchingDeclarations), i => IsJSDocImportTag(i.node)))
        {
            return null;
        }

        var importKind = AutoImportUtil.getImportKind(importingFile, export, program, false /*forceImportKeyword*/);
        if (importKind is ImportKind.CommonJS or ImportKind.Namespace)
        {
            return null;
        }

        var addAsTypeOnly = AutoImportUtil.getAddAsTypeOnly(isValidTypeOnlyUseSite, export, program.Options());
        Fix newFix(existingImport existingImport) => new()
        {
            AutoImportFix = new AutoImportFix
            {
                Kind = AutoImportFixKind.AddToExisting,
                Name = export.Name(),
                ImportKind = importKind,
                ImportIndex = existingImport.index,
                ModuleSpecifier = existingImport.moduleSpecifier,
                AddAsTypeOnly = addAsTypeOnly,
            },
        };

        Fix best = null;
        foreach (var existingImport in matchingDeclarations)
        {
            var node = existingImport.node;
            if (node.Kind == Kind.ImportEqualsDeclaration)
            {
                continue;
            }

            if (node.Kind == Kind.VariableDeclaration)
            {
                if (node.Name().Kind == Kind.ObjectBindingPattern)
                {
                    // Variable declarations are never type-only.
                    // Give preference to putting types in existing type-only imports and avoiding conversions
                    // of import statements to/from type-only.
                    if (addAsTypeOnly == AddAsTypeOnly.NotAllowed)
                    {
                        return newFix(existingImport);
                    }
                    best ??= newFix(existingImport);
                }
                continue;
            }

            var importClauseNode = node.ImportClause();
            if (importClauseNode == null || !IsStringLiteralLike(node.ModuleSpecifier()))
            {
                // Side-effect import (no import clause) - can't add to it
                continue;
            }
            var importClause = importClauseNode.AsImportClause();
            if (importClause.PhaseModifier == Kind.SourceKeyword)
            {
                continue;
            }

            var namedBindings = importClause.NamedBindings;
            bool isTypeOnly = importClause.IsTypeOnly();
            // A type-only import may not have both a default and named imports, so the only way a name can
            // be added to an existing type-only import is adding a named import to existing named bindings.
            if (isTypeOnly && !(importKind == ImportKind.Named && namedBindings != null))
            {
                continue;
            }

            if (importKind == ImportKind.Default && (importClauseNode.Name() != null ||
                // Cannot add a default import as type-only if the import already has named bindings
                addAsTypeOnly == AddAsTypeOnly.Required && namedBindings != null))
            {
                continue;
            }

            // Cannot add a named import to a declaration that has a namespace import
            if (importKind == ImportKind.Named && namedBindings is { Kind: Kind.NamespaceImport })
            {
                continue;
            }

            // Give preference to putting types in existing type-only imports and avoiding conversions
            // of import statements to/from type-only.
            if (addAsTypeOnly != AddAsTypeOnly.NotAllowed == isTypeOnly)
            {
                return newFix(existingImport);
            }
            best ??= newFix(existingImport);
        }

        return best;
    }

    private MultiMap<ModuleID, existingImport> getExistingImports()
    {
        if (existingImports != null)
        {
            return existingImports;
        }

        var imports = importingFile.Imports() ?? [];
        var result = CollectionsUtil.NewMultiMapWithSizeHint<ModuleID, existingImport>(imports.Length);
        for (int i = 0; i < imports.Length; i++)
        {
            var moduleSpecifier = imports[i];
            var node = TryGetImportFromModuleSpecifier(moduleSpecifier) ??
                throw new InvalidOperationException("error: did not expect node kind " + moduleSpecifier.KindString());
            Symbol moduleSymbol;
            if (IsVariableDeclarationInitializedToRequire(node.Parent))
            {
                node = node.Parent;
                moduleSymbol = checker.ResolveExternalModuleName(moduleSpecifier, null /*importAttributesType*/);
            }
            else if (node.Kind is Kind.ImportDeclaration or Kind.ImportEqualsDeclaration or Kind.JSDocImportTag)
            {
                moduleSymbol = checker.GetSymbolAtLocation(moduleSpecifier);
            }
            else
            {
                continue;
            }
            if (moduleSymbol != null && AutoImportUtil.tryGetModuleIDAndFileNameOfModuleSymbol(moduleSymbol) is (var moduleID, _, true))
            {
                result.Add(moduleID, new existingImport(node, moduleSpecifier.Text(), i));
            }
        }
        return existingImports = result;
    }

    private bool shouldUseRequire() => shouldUseRequireForFixes ??= computeShouldUseRequire();

    private bool computeShouldUseRequire()
    {
        // 1. TypeScript files don't use require variable declarations
        if (!importingFile.FileName().HasJSFileExtension())
        {
            return false;
        }

        // 2. If the current source file is unambiguously CJS or ESM, go with that
        switch (AutoImportUtil.detectSyntax(importingFile, program.Options()))
        {
            case fileSyntaxKind.CJS:
                return true;
            case fileSyntaxKind.ESM:
                return false;
        }

        // 3. Use the implied node format to determine CJS vs ESM
        //    TODO: consider removing `impliedNodeFormatForEmit`
        switch (program.GetImpliedNodeFormatForEmit(importingFile))
        {
            case ModuleKind.CommonJS:
                return true;
            case ModuleKind.ESNext:
                return false;
        }

        // 4. If there's a tsconfig/jsconfig, use its module setting
        if (!program.Options().ConfigFilePath.IsEmpty)
        {
            return program.Options().GetEmitModuleKind() < ModuleKind.ES2015;
        }

        // 5. Match the first other JS file in the program that's unambiguously CJS or ESM
        foreach (var otherFile in program.GetSourceFiles())
        {
            if (otherFile == importingFile || !IsSourceFileJS(otherFile) || program.IsSourceFileFromExternalLibrary(otherFile))
            {
                continue;
            }
            switch (AutoImportUtil.detectSyntax(otherFile, program.Options()))
            {
                case fileSyntaxKind.CJS:
                    return true;
                case fileSyntaxKind.ESM:
                    return false;
            }
        }

        // 6. Literally nothing to go on
        return true;
    }

    /// <summary>
    /// CompareFixesForSorting returns negative if `a` is better than `b`.
    /// Sorting with this comparator will place the best fix first.
    /// After rank sorting, fixes will be sorted by arbitrary but stable criteria
    /// to ensure a deterministic order.
    /// </summary>
    public int CompareFixesForSorting(Fix a, Fix b)
    {
        int res = CompareFixesForRanking(a, b);
        return res != 0 ? res : compareModuleSpecifiersForSorting(a, b);
    }

    /// <summary>
    /// CompareFixesForRanking returns negative if `a` is better than `b`.
    /// Sorting with this comparator will place the best fix first.
    /// Fixes of equal desirability will be considered equal.
    /// </summary>
    public int CompareFixesForRanking(Fix a, Fix b)
    {
        int res = (int)a.Kind - (int)b.Kind;
        return res != 0 ? res : compareModuleSpecifiersForRanking(a, b);
    }

    private int compareModuleSpecifiersForRanking(Fix a, Fix b)
    {
        int comparison = AutoImportUtil.compareModuleSpecifierRelativity(a, b, preferences);
        if (comparison != 0)
        {
            return comparison;
        }
        comparison = compareNodeCoreModuleSpecifiers(a.ModuleSpecifier, b.ModuleSpecifier);
        if (comparison != 0)
        {
            return comparison;
        }
        comparison = CoreUtil.CompareBooleans(
            AutoImportUtil.isFixPossiblyReExportingImportingFile(a, importingFile.FileName(), program.CaseSensitivity()),
            AutoImportUtil.isFixPossiblyReExportingImportingFile(b, importingFile.FileName(), program.CaseSensitivity()));
        return comparison != 0 ? comparison : TsPathUtil.CompareNumberOfDirectorySeparators(a.ModuleSpecifier, b.ModuleSpecifier);
    }

    private int compareModuleSpecifiersForSorting(Fix a, Fix b)
    {
        int res = compareModuleSpecifiersForRanking(a, b);
        if (res != 0)
        {
            return res;
        }
        // Sort ./foo before ../foo for equal-length specifiers
        bool aInDirectory = a.ModuleSpecifier.StartsWith("./", StringComparison.Ordinal);
        if (aInDirectory != b.ModuleSpecifier.StartsWith("./", StringComparison.Ordinal))
        {
            return aInDirectory ? -1 : 1;
        }
        int comparison = StringUtil.CompareCodePoints(a.ModuleSpecifier, b.ModuleSpecifier);
        // !!! further tie-breakers? In practice this is only called on fixes with the same name
        return comparison != 0 ? comparison : ((int)a.ImportKind).CompareTo((int)b.ImportKind);
    }

    private int compareNodeCoreModuleSpecifiers(string a, string b)
    {
        bool aIsUri = a.StartsWith("node:", StringComparison.Ordinal);
        if (aIsUri == b.StartsWith("node:", StringComparison.Ordinal) || shouldUseUriStyleNodeCoreModules == Tristate.TSUnknown)
        {
            return 0;
        }
        return aIsUri == shouldUseUriStyleNodeCoreModules.IsTrue() ? -1 : 1;
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/ls/organizeimports.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using Kind = TsSharp.Ast.Kind;
using NodeFactory = TsSharp.Ast.NodeFactory;
using Program = TsSharp.Compiling.Program;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.LanguageServices;

internal readonly record struct organizeImportsComparerSettings(
    Comparison<string> moduleSpecifierComparer,
    Comparison<string> namedImportComparer,
    OrganizeImportsTypeOrder typeOrder);

internal sealed class importGroup
{
    public readonly List<Node> defaultImports = [];
    public readonly List<Node> namespaceImports = [];
    public readonly List<Node> namedImports = [];

    public bool isEmpty() => defaultImports.Count == 0 && namespaceImports.Count == 0 && namedImports.Count == 0;
}

internal sealed class categorizedImports
{
    public Node importWithoutClause;
    public readonly List<Node> sourcePhaseImports = [];
    public readonly importGroup typeOnlyImports = new();
    public readonly importGroup regularImports = new();
}

internal sealed class categorizedExports
{
    public Node exportWithoutClause;
    public readonly List<Node> namedExports = [];
    public readonly List<Node> typeOnlyExports = [];
}

public sealed partial class LanguageService
{
    /// <summary>
    /// OrganizeImports organizes imports by:
    /// 1. Removing unused imports
    /// 2. Coalescing imports from the same module
    /// 3. Sorting imports
    /// </summary>
    public Dictionary<RootedFilePath, TextEdit[]> OrganizeImports(Context ctx, SourceFile sourceFile, Program program, CodeActionKind kind)
    {
        var changeTracker = new Tracker(ctx, program.Options(), FormatOptions(), converters);
        bool shouldSort = kind == CodeActionKind.SourceSortImportsTs || kind == CodeActionKind.SourceOrganizeImportsTs;
        bool shouldCombine = shouldSort;
        bool shouldRemove = kind == CodeActionKind.SourceRemoveUnusedImportsTs || kind == CodeActionKind.SourceOrganizeImportsTs;
        var topLevelImportDecls = LsUtilities.FilterImportDeclarations(sourceFile.Statements.Nodes);
        var topLevelImportGroupDecls = LanguageServiceUtil.groupByNewlineContiguous(sourceFile, topLevelImportDecls);

        var preferences = UserPreferences();
        var (comparersToTest, typeOrdersToTest) = LsUtilities.GetDetectionLists(preferences);
        var defaultComparer = comparersToTest[0];
        var sort = LsUtilities.ResolveOrganizeImportsSort(preferences);

        Comparison<string> moduleSpecifierComparer = null;
        Comparison<string> namedImportComparer = null;
        if (sort != OrganizeImportsSort.Auto)
        {
            moduleSpecifierComparer = defaultComparer;
            namedImportComparer = defaultComparer;
        }
        var typeOrder = preferences.OrganizeImportsTypeOrder;

        if (sort == OrganizeImportsSort.Auto)
        {
            (moduleSpecifierComparer, _) = LsUtilities.DetectModuleSpecifierCaseBySort(topLevelImportGroupDecls, comparersToTest);
        }

        if (typeOrder == OrganizeImportsTypeOrder.Auto || sort == OrganizeImportsSort.Auto)
        {
            var (namedImportComparer2, typeOrder2, found) = LsUtilities.DetectNamedImportOrganizationBySort(topLevelImportDecls, comparersToTest, typeOrdersToTest);
            if (found)
            {
                if (namedImportComparer == null || sort == OrganizeImportsSort.Auto)
                {
                    namedImportComparer = namedImportComparer2;
                }
                if (typeOrder == OrganizeImportsTypeOrder.Auto)
                {
                    typeOrder = typeOrder2;
                }
            }
        }

        var comparer = new organizeImportsComparerSettings(moduleSpecifierComparer, namedImportComparer, typeOrder);

        foreach (var importGroupDecl in topLevelImportGroupDecls)
        {
            LanguageServiceUtil.organizeImportsWorker(importGroupDecl, comparer, shouldSort, shouldCombine, shouldRemove, sourceFile, program, changeTracker, ctx);
        }

        if (kind != CodeActionKind.SourceRemoveUnusedImportsTs)
        {
            foreach (var exportGroupDecl in LanguageServiceUtil.getTopLevelExportGroups(sourceFile))
            {
                LanguageServiceUtil.organizeExportsWorker(exportGroupDecl, comparer, sourceFile, changeTracker);
            }
        }

        foreach (var stmt in sourceFile.Statements.Nodes)
        {
            if (!IsAmbientModule(stmt))
            {
                continue;
            }

            var ambientModule = stmt.AsModuleDeclaration();
            if (ambientModule.Body == null)
            {
                continue;
            }

            var moduleBody = ambientModule.Body.AsModuleBlock();

            var ambientModuleImportDecls = LsUtilities.FilterImportDeclarations(moduleBody.Statements.Nodes);
            foreach (var importGroupDecl in LanguageServiceUtil.groupByNewlineContiguous(sourceFile, ambientModuleImportDecls))
            {
                LanguageServiceUtil.organizeImportsWorker(importGroupDecl, comparer, shouldSort, shouldCombine, shouldRemove, sourceFile, program, changeTracker, ctx);
            }

            if (kind != CodeActionKind.SourceRemoveUnusedImportsTs)
            {
                var ambientModuleExportDecls = CoreUtil.Filter(moduleBody.Statements.Nodes, static s => s.Kind == Kind.ExportDeclaration);
                LanguageServiceUtil.organizeExportsWorker(ambientModuleExportDecls, comparer, sourceFile, changeTracker);
            }
        }

        // Unmappable files are dropped by GetChanges, so a content-mapped file whose imports cannot be
        // faithfully rewritten yields no edits rather than a corrupting one.
        return changeTracker.GetChanges().changes;
    }
}

public static partial class LanguageServiceUtil
{
    internal static void organizeImportsWorker(
        Node[] oldImportDecls,
        organizeImportsComparerSettings comparer,
        bool shouldSort,
        bool shouldCombine,
        bool shouldRemove,
        SourceFile sourceFile,
        Program program,
        Tracker changeTracker,
        Context ctx)
    {
        if (oldImportDecls.Length == 0)
        {
            return;
        }

        // Header comment preservation is handled via LeadingTriviaOptionExclude in the change tracker below

        List<Node> processedImports = [.. oldImportDecls];
        Action done = null;
        try
        {
            if (shouldRemove)
            {
                (var typeChecker, done) = program.GetTypeCheckerForFile(ctx, sourceFile);
                processedImports = removeUnusedImports(processedImports, sourceFile, typeChecker, program, changeTracker);
            }

            List<Node> newImportDecls;
            if (shouldCombine)
            {
                var grouped = groupByModuleSpecifier(processedImports);
                if (shouldSort)
                {
                    GoSort.SortFunc(grouped, (a, b) => LsUtilities.CompareModuleSpecifiers(a[0].ModuleSpecifier(), b[0].ModuleSpecifier(), comparer.moduleSpecifierComparer));
                }

                var specifierComparer = LsUtilities.GetNamedImportSpecifierComparer(
                    new UserPreferences { OrganizeImportsTypeOrder = comparer.typeOrder }, comparer.namedImportComparer);

                newImportDecls = [];
                foreach (var importGroup in grouped)
                {
                    var coalesced = coalesceImportsWorker(importGroup, comparer.moduleSpecifierComparer, specifierComparer, sourceFile, changeTracker);
                    if (shouldSort)
                    {
                        GoSort.SortStableFunc(coalesced, (a, b) => LsUtilities.CompareImportsOrRequireStatements(a, b, comparer.moduleSpecifierComparer));
                    }
                    newImportDecls.AddRange(coalesced);
                }
            }
            else
            {
                newImportDecls = processedImports;
            }

            if (shouldSort && !shouldCombine)
            {
                GoSort.SortFunc(newImportDecls, (a, b) => LsUtilities.CompareImportsOrRequireStatements(a, b, comparer.moduleSpecifierComparer));
            }

            foreach (var imp in newImportDecls)
            {
                changeTracker.EmitContext.SetEmitFlags(imp, EmitFlags.EFNoLeadingComments);
            }
            replaceStatements(changeTracker, sourceFile, oldImportDecls, newImportDecls);
        }
        finally
        {
            done?.Invoke();
        }
    }

    /// <summary>The end of both organizeImportsWorker and organizeExportsWorker: puts the new statements in the place of the old ones.</summary>
    private static void replaceStatements(Tracker changeTracker, SourceFile sourceFile, Node[] oldDecls, List<Node> newDecls)
    {
        if (newDecls.Count == 0)
        {
            changeTracker.DeleteNodeRange(
                sourceFile,
                oldDecls[0],
                oldDecls[^1],
                LeadingTriviaOption.Exclude, // Preserve header comment
                TrailingTriviaOption.Include);
            return;
        }

        var options = new NodeOptions
        {
            LeadingTriviaOption = LeadingTriviaOption.Exclude, // Preserve header comment
            TrailingTriviaOption = TrailingTriviaOption.Include,
            Suffix = "\n",
        };
        changeTracker.ReplaceNodeWithNodes(sourceFile, oldDecls[0], newDecls.ToArray(), options);

        for (int i = 1; i < oldDecls.Length; i++)
        {
            changeTracker.Delete(sourceFile, oldDecls[i]);
        }
    }

    /// <summary>The nodes in groups of equal keys, the groups in the order of their first nodes.</summary>
    private static List<List<Node>> groupInOrder(List<Node> nodes, Func<Node, string> getKey)
    {
        var groups = new Dictionary<string, List<Node>>();
        List<List<Node>> result = [];
        foreach (var node in nodes)
        {
            string key = getKey(node);
            if (!groups.TryGetValue(key, out var group))
            {
                groups.Add(key, group = []);
                result.Add(group);
            }
            group.Add(node);
        }
        return result;
    }

    internal static List<List<Node>> groupByModuleSpecifier(List<Node> imports) =>
        groupInOrder(imports, static imp => LsUtilities.GetExternalModuleName(imp.ModuleSpecifier()));

    private static List<Node> removeUnusedImports(List<Node> oldImports, SourceFile sourceFile, Checker typeChecker, Program program, Tracker changeTracker)
    {
        bool jsxElementsPresent = (sourceFile.AsNode().SubtreeFacts() & SubtreeFacts.SubtreeContainsJsx) != 0;
        bool needsExplicitImport = jsxModeNeedsExplicitImport(program.Options().Jsx);

        var factory = new NodeFactory();
        var usedImports = new List<Node>(oldImports.Count);

        foreach (var importDecl in oldImports)
        {
            var importDeclNode = importDecl.AsImportDeclaration();
            if (importDeclNode.ImportClause == null)
            {
                usedImports.Add(importDecl);
                continue;
            }

            var clause = importDeclNode.ImportClause.AsImportClause();
            var name = clause.Name();
            var namedBindings = clause.NamedBindings;

            if (name != null && !isUsed(name))
            {
                name = null;
            }

            switch (namedBindings?.Kind)
            {
                case Kind.NamespaceImport:
                    if (!isUsed(namedBindings.Name()))
                    {
                        namedBindings = null;
                    }
                    break;
                case Kind.NamedImports:
                {
                    var namedImports = namedBindings.AsNamedImports();
                    var originalBindings = namedBindings;
                    // Go: filterUsedImportSpecifiers
                    var newElements = CoreUtil.Filter(namedImports.Elements.Nodes, elem => isUsed(elem.Name()));
                    if (newElements.Length == 0)
                    {
                        namedBindings = null;
                    }
                    else if (newElements.Length < namedImports.Elements.Nodes.Length)
                    {
                        namedBindings = factory.UpdateNamedImports(namedImports, factory.NewNodeList(newElements));
                    }
                    if (namedBindings != null)
                    {
                        keepMultiLine(changeTracker, sourceFile, originalBindings, namedBindings);
                    }
                    break;
                }
            }

            if (name != null || namedBindings != null)
            {
                usedImports.Add(updateImportDeclaration(factory, importDeclNode, factory.UpdateImportClause(clause, clause.PhaseModifier, name, namedBindings)));
            }
            else if (hasModuleDeclarationMatchingSpecifier(sourceFile, importDecl.ModuleSpecifier()))
            {
                usedImports.Add(sourceFile.IsDeclarationFile
                    ? updateImportDeclaration(factory, importDeclNode, null) // no import clause
                    : importDecl);
            }
        }

        return usedImports;

        bool isUsed(Node name) => typeChecker.IsDeclarationUsed(sourceFile, name.AsIdentifier(), jsxElementsPresent, needsExplicitImport);
    }

    private static Node updateImportDeclaration(NodeFactory factory, ImportDeclaration node, Node importClause) =>
        factory.UpdateImportDeclaration(node, node.Modifiers(), importClause, node.ModuleSpecifier, node.Attributes);

    /// <summary>What replaces a node of more than one line has more than one line.</summary>
    private static void keepMultiLine(Tracker changeTracker, SourceFile sourceFile, Node original, Node updated)
    {
        if (!NodeIsSynthesized(original) && !PrinterUtil.RangeIsOnSingleLine(original.Loc, sourceFile))
        {
            changeTracker.EmitContext.SetEmitFlags(updated, EmitFlags.EFMultiLine);
        }
    }

    private static bool hasModuleDeclarationMatchingSpecifier(SourceFile sourceFile, Node moduleSpecifier)
    {
        if (moduleSpecifier == null || !IsStringLiteral(moduleSpecifier))
        {
            return false;
        }
        string moduleSpecifierText = moduleSpecifier.Text();
        foreach (var moduleName in sourceFile.ModuleAugmentations ?? [])
        {
            if (IsStringLiteral(moduleName) && moduleName.Text() == moduleSpecifierText)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>getImportAttributesKey returns a key for grouping imports by their attributes.</summary>
    internal static string getImportAttributesKey(Node attributes)
    {
        if (attributes == null)
        {
            return "";
        }

        var importAttrs = attributes.AsImportAttributes();
        var key = new StringBuilder();
        key.Append(importAttrs.Token).Append(' ');

        Node[] attrNodes = [.. importAttrs.Attributes.Nodes];
        GoSort.SortFunc(attrNodes.AsSpan(), static (a, b) => StringUtil.CompareStringsCaseSensitive(a.Name().Text(), b.Name().Text()));

        foreach (var attrNode in attrNodes)
        {
            var value = attrNode.AsImportAttribute().Value;
            string quote = IsStringLiteralLike(value) ? "\"" : "";
            key.Append(attrNode.Name().Text()).Append(':').Append(quote).Append(value.Text()).Append(quote).Append(' ');
        }

        return key.ToString();
    }

    /// <summary>groupByNewlineContiguous groups declarations by blank lines between them.</summary>
    internal static Node[][] groupByNewlineContiguous(SourceFile sourceFile, ReadOnlySpan<Node> decls)
    {
        List<Node[]> groups = [];
        int start = 0;
        for (int i = 1; i <= decls.Length; i++)
        {
            if (i == decls.Length || isNewGroup(sourceFile, decls[i]))
            {
                groups.Add(decls[start..i].ToArray());
                start = i;
            }
        }
        return groups.ToArray();
    }

    private static bool isNewGroup(SourceFile sourceFile, Node decl)
    {
        int fullStart = decl.Pos();
        string text = sourceFile.Text();
        if (fullStart < 0 || fullStart >= text.Length)
        {
            return false;
        }

        int startPos = ScannerUtil.SkipTrivia(text, fullStart);
        if (startPos <= fullStart)
        {
            return false;
        }

        int triviaLen = startPos - fullStart;
        var s = Scanner.NewScanner();
        s.SetSkipTrivia(false); // Must not skip trivia to detect newlines
        s.SetText(text[fullStart..startPos]);

        int numberOfNewLines = 0;
        while (s.TokenStart() < triviaLen)
        {
            if (s.Scan() == Kind.NewLineTrivia)
            {
                numberOfNewLines++;
                if (numberOfNewLines >= 2)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static List<Node> coalesceImportsWorker(
        List<Node> importDecls,
        Comparison<string> comparer,
        Comparison<Node> specifierComparer,
        SourceFile sourceFile,
        Tracker changeTracker)
    {
        List<Node> coalescedImports = [];
        var factory = new NodeFactory();

        foreach (var importGroupSameAttrs in groupInOrder(importDecls, static decl => getImportAttributesKey(decl.AsImportDeclaration().Attributes)))
        {
            var categorized = getCategorizedImports(importGroupSameAttrs);

            if (categorized.importWithoutClause != null)
            {
                coalescedImports.Add(categorized.importWithoutClause);
            }
            GoSort.SortStableFunc(categorized.sourcePhaseImports, (a, b) =>
            {
                a = a.AsImportDeclaration().ImportClause;
                b = b.AsImportDeclaration().ImportClause;
                if (a.Name() == null && b.Name() == null)
                {
                    return 0;
                }
                if (a.Name() == null)
                {
                    return 1;
                }
                if (b.Name() == null)
                {
                    return -1;
                }
                return specifierComparer(a, b);
            });
            coalescedImports.AddRange(categorized.sourcePhaseImports);

            coalesceGroup(categorized.regularImports, isTypeOnly: false);
            coalesceGroup(categorized.typeOnlyImports, isTypeOnly: true);
        }
        return coalescedImports;

        void coalesceGroup(importGroup group, bool isTypeOnly)
        {
            if (group.isEmpty())
            {
                return;
            }

            if (!isTypeOnly && group.defaultImports.Count == 1 && group.namespaceImports.Count == 1 && group.namedImports.Count == 0)
            {
                var defaultDecl = group.defaultImports[0].AsImportDeclaration();
                var defaultClause = importClauseOf(group.defaultImports[0]);
                var namespaceBindings = importClauseOf(group.namespaceImports[0]).NamedBindings;
                coalescedImports.Add(updateImportDeclaration(factory, defaultDecl,
                    factory.UpdateImportClause(defaultClause, defaultClause.PhaseModifier, defaultClause.Name(), namespaceBindings)));
                return;
            }

            GoSort.SortFunc(group.namespaceImports, (a, b) =>
                comparer(importClauseOf(a).NamedBindings.Name().Text(), importClauseOf(b).NamedBindings.Name().Text()));

            foreach (var nsImport in group.namespaceImports)
            {
                var clause = importClauseOf(nsImport);
                coalescedImports.Add(updateImportDeclaration(factory, nsImport.AsImportDeclaration(),
                    factory.UpdateImportClause(clause, clause.PhaseModifier, null, clause.NamedBindings)));
            }

            var firstNamedImport = group.namedImports.Count > 0 ? group.namedImports[0] : null;
            var importDecl = group.defaultImports.Count > 0 ? group.defaultImports[0] : firstNamedImport;
            if (importDecl == null)
            {
                return;
            }

            Node newDefaultImport = null;
            List<Node> newImportSpecifiers = [];

            if (group.defaultImports.Count == 1)
            {
                newDefaultImport = importClauseOf(group.defaultImports[0]).Name();
            }
            else
            {
                foreach (var defaultImport in group.defaultImports)
                {
                    newImportSpecifiers.Add(factory.NewImportSpecifier(false, factory.NewIdentifier("default"), importClauseOf(defaultImport).Name()));
                }
            }

            addNewImportSpecifiers(newImportSpecifiers, group.namedImports, factory);
            GoSort.SortStableFunc(newImportSpecifiers, specifierComparer);

            var firstNamedBindings = firstNamedImport == null ? null : importClauseOf(firstNamedImport).NamedBindings;
            Node newNamedImports = null;
            if (newImportSpecifiers.Count == 0)
            {
                if (newDefaultImport == null)
                {
                    newNamedImports = factory.NewNamedImports(factory.NewNodeList([]));
                }
            }
            else
            {
                var sortedList = factory.NewNodeList(newImportSpecifiers.ToArray());
                if (firstNamedBindings != null)
                {
                    var namedImports = firstNamedBindings.AsNamedImports();
                    if (namedImports.Elements.HasTrailingComma())
                    {
                        sortedList.Loc = namedImports.Elements.Loc;
                    }
                    newNamedImports = factory.UpdateNamedImports(namedImports, sortedList);
                }
                else
                {
                    newNamedImports = factory.NewNamedImports(sortedList);
                }
            }

            if (sourceFile != null && newNamedImports != null && firstNamedBindings != null)
            {
                keepMultiLine(changeTracker, sourceFile, firstNamedBindings, newNamedImports);
            }

            if (isTypeOnly && newDefaultImport != null && newNamedImports != null)
            {
                coalescedImports.Add(updateImportDeclaration(factory, importDecl.AsImportDeclaration(),
                    factory.NewImportClause(importClauseOf(importDecl).PhaseModifier, newDefaultImport, null)));

                var namedDecl = firstNamedImport ?? importDecl;
                coalescedImports.Add(updateImportDeclaration(factory, namedDecl.AsImportDeclaration(),
                    factory.NewImportClause(importClauseOf(namedDecl).PhaseModifier, null, newNamedImports)));
            }
            else
            {
                var clause = importClauseOf(importDecl);
                coalescedImports.Add(updateImportDeclaration(factory, importDecl.AsImportDeclaration(),
                    factory.UpdateImportClause(clause, clause.PhaseModifier, newDefaultImport, newNamedImports)));
            }
        }

        static ImportClause importClauseOf(Node importDecl) => importDecl.AsImportDeclaration().ImportClause.AsImportClause();
    }

    private static categorizedImports getCategorizedImports(List<Node> importDecls)
    {
        var result = new categorizedImports();
        foreach (var importDecl in importDecls)
        {
            var clause = importDecl.AsImportDeclaration().ImportClause?.AsImportClause();
            if (clause == null)
            {
                result.importWithoutClause ??= importDecl;
                continue;
            }

            if (clause.PhaseModifier == Kind.SourceKeyword)
            {
                result.sourcePhaseImports.Add(importDecl);
                continue;
            }
            var group = clause.IsTypeOnly() ? result.typeOnlyImports : result.regularImports;

            if (clause.Name() != null)
            {
                group.defaultImports.Add(importDecl);
            }

            switch (clause.NamedBindings?.Kind)
            {
                case Kind.NamespaceImport:
                    group.namespaceImports.Add(importDecl);
                    break;
                case Kind.NamedImports:
                    group.namedImports.Add(importDecl);
                    break;
            }
        }
        return result;
    }

    /// <summary>Go: <c>getNewImportSpecifiers</c>, here adding to a list of the caller.</summary>
    private static void addNewImportSpecifiers(List<Node> result, List<Node> namedImports, NodeFactory factory)
    {
        foreach (var namedImport in namedImports)
        {
            // Go: tryGetNamedBindingElements. All of namedImports are import declarations with named imports.
            foreach (var elem in namedImport.AsImportDeclaration().ImportClause.AsImportClause().NamedBindings.AsNamedImports().Elements.Nodes)
            {
                var spec = elem.AsImportSpecifier();
                result.Add(spec.PropertyName != null && spec.Name() != null && spec.PropertyName.Text() == spec.Name().Text()
                    ? factory.UpdateImportSpecifier(spec, spec.IsTypeOnly, null, spec.Name())
                    : elem);
            }
        }
    }

    internal static List<Node[]> getTopLevelExportGroups(SourceFile sourceFile)
    {
        // A group ends at an export without a module specifier (with the exports that directly follow it), or where another
        // statement follows.
        List<Node[]> result = [];
        var statements = sourceFile.Statements.Nodes;
        List<Node> group = [];

        int i = 0;
        while (i < statements.Length)
        {
            if (statements[i].Kind != Kind.ExportDeclaration)
            {
                i++;
                endGroup();
            }
            else if (statements[i].AsExportDeclaration().ModuleSpecifier != null)
            {
                group.Add(statements[i]);
                i++;
            }
            else
            {
                while (i < statements.Length && statements[i].Kind == Kind.ExportDeclaration)
                {
                    group.Add(statements[i]);
                    i++;
                }
                endGroup();
            }
        }
        endGroup();
        return result;

        void endGroup()
        {
            result.AddRange(groupByNewlineContiguous(sourceFile, group.ToArray()));
            group.Clear();
        }
    }

    internal static void organizeExportsWorker(Node[] oldExportDecls, organizeImportsComparerSettings comparer, SourceFile sourceFile, Tracker changeTracker)
    {
        if (oldExportDecls.Length == 0)
        {
            return;
        }

        var specifierComparer = LsUtilities.GetNamedImportSpecifierComparer(
            new UserPreferences { OrganizeImportsTypeOrder = comparer.typeOrder }, comparer.namedImportComparer);

        var newExportDecls = coalesceExportsWorker(oldExportDecls, specifierComparer, comparer.moduleSpecifierComparer, sourceFile, changeTracker);
        foreach (var exp in newExportDecls)
        {
            changeTracker.EmitContext.AddEmitFlags(exp, EmitFlags.EFNoLeadingComments);
        }
        replaceStatements(changeTracker, sourceFile, oldExportDecls, newExportDecls);
    }

    internal static List<Node> coalesceExportsWorker(
        Node[] exportGroup,
        Comparison<Node> specifierComparer,
        Comparison<string> moduleSpecifierComparer,
        SourceFile sourceFile,
        Tracker changeTracker)
    {
        var groups = groupInOrder([.. exportGroup], getModuleSpecifier);

        GoSort.SortStableFunc(groups, (x, y) =>
        {
            string a = getModuleSpecifier(x[0]), b = getModuleSpecifier(y[0]);
            if (a == "" && b != "")
            {
                return 1;
            }
            if (a != "" && b == "")
            {
                return -1;
            }
            return moduleSpecifierComparer(a, b);
        });

        List<Node> coalescedExports = [];
        var factory = new NodeFactory();

        foreach (var group in groups)
        {
            var categorized = getCategorizedExports(group);

            if (categorized.exportWithoutClause != null)
            {
                coalescedExports.Add(categorized.exportWithoutClause);
            }

            coalesceSubGroup(categorized.namedExports);
            coalesceSubGroup(categorized.typeOnlyExports);
        }

        return coalescedExports;

        static string getModuleSpecifier(Node exportDecl) => exportDecl.AsExportDeclaration().ModuleSpecifier?.Text() ?? "";

        void coalesceSubGroup(List<Node> subGroup)
        {
            if (subGroup.Count == 0)
            {
                return;
            }

            List<Node> newExportSpecifiers = [];
            foreach (var decl in subGroup)
            {
                if (decl.AsExportDeclaration().ExportClause is { Kind: Kind.NamedExports } exportClause)
                {
                    newExportSpecifiers.AddRange(exportClause.AsNamedExports().Elements.Nodes);
                }
            }

            GoSort.SortStableFunc(newExportSpecifiers, specifierComparer);

            var exportDecl = subGroup[0].AsExportDeclaration();
            var updatedExportClause = exportDecl.ExportClause;
            if (updatedExportClause is { Kind: Kind.NamedExports })
            {
                var original = updatedExportClause;
                updatedExportClause = factory.UpdateNamedExports(original.AsNamedExports(), factory.NewNodeList(newExportSpecifiers.ToArray()));
                if (sourceFile != null)
                {
                    keepMultiLine(changeTracker, sourceFile, original, updatedExportClause);
                }
            }

            coalescedExports.Add(factory.UpdateExportDeclaration(
                exportDecl,
                exportDecl.Modifiers(),
                exportDecl.IsTypeOnly,
                updatedExportClause,
                exportDecl.ModuleSpecifier,
                exportDecl.Attributes));
        }
    }

    private static categorizedExports getCategorizedExports(List<Node> exportGroup)
    {
        var result = new categorizedExports();
        foreach (var exportDecl in exportGroup)
        {
            var export = exportDecl.AsExportDeclaration();
            if (export.ExportClause == null)
            {
                result.exportWithoutClause ??= exportDecl;
            }
            else if (export.IsTypeOnly)
            {
                result.typeOnlyExports.Add(exportDecl);
            }
            else
            {
                result.namedExports.Add(exportDecl);
            }
        }
        return result;
    }
}

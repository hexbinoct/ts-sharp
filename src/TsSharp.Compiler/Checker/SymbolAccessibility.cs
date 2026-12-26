// Ported from TypeScript v7.1.2: tsc/internal/checker/symbolaccessibility.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    public bool IsTypeSymbolAccessible(Symbol typeSymbol, Node enclosingDeclaration)
    {
        var access = isSymbolAccessibleWorker(typeSymbol, enclosingDeclaration, SymbolFlags.Type, false /*shouldComputeAliasesToMakeVisible*/, true /*allowModules*/);
        return access.Accessibility == SymbolAccessibility.Accessible;
    }

    public bool IsValueSymbolAccessible(Symbol symbol, Node enclosingDeclaration)
    {
        var access = isSymbolAccessibleWorker(symbol, enclosingDeclaration, SymbolFlags.Value, false /*shouldComputeAliasesToMakeVisible*/, true /*allowModules*/);
        return access.Accessibility == SymbolAccessibility.Accessible;
    }

    public bool IsSymbolAccessibleByFlags(Symbol symbol, Node enclosingDeclaration, SymbolFlags flags)
    {
        var access = isSymbolAccessibleWorker(symbol, enclosingDeclaration, flags, false /*shouldComputeAliasesToMakeVisible*/, false /*allowModules*/); // TODO: Strada bug? Why is this allowModules: false?
        return access.Accessibility == SymbolAccessibility.Accessible;
    }

    // ADAPTER: Go returns *printer.SymbolAccessibilityResult, where nil means "no accessible chain was found". The
    // manifest declares the value struct, which cannot carry nil; this declared form returns a NotAccessible result for
    // Go's nil. Part C's callers use IsAnySymbolAccessible_nullable, which keeps the nil.
    public SymbolAccessibilityResult IsAnySymbolAccessible(Symbol[] symbols, Node enclosingDeclaration, Symbol initialSymbol, SymbolFlags meaning, bool shouldComputeAliasesToMakeVisible, bool allowModules)
    {
        return IsAnySymbolAccessible_nullable(symbols, enclosingDeclaration, initialSymbol, meaning, shouldComputeAliasesToMakeVisible, allowModules) ?? new SymbolAccessibilityResult { Accessibility = SymbolAccessibility.NotAccessible };
    }

    internal SymbolAccessibilityResult? IsAnySymbolAccessible_nullable(Symbol[] symbols, Node enclosingDeclaration, Symbol initialSymbol, SymbolFlags meaning, bool shouldComputeAliasesToMakeVisible, bool allowModules)
    {
        if (len(symbols) == 0)
        {
            return null;
        }

        Symbol hadAccessibleChain = null;
        var earlyModuleBail = false;
        foreach (var symbol in symbols)
        {
            // Symbol is accessible if it by itself is accessible
            var accessibleSymbolChain = getAccessibleSymbolChain(symbol, enclosingDeclaration, meaning, false /*useOnlyExternalAliasing*/);
            if (len(accessibleSymbolChain) > 0)
            {
                hadAccessibleChain = symbol;
                var hasAccessibleDeclarations = hasVisibleDeclarations_nullable(accessibleSymbolChain[0], shouldComputeAliasesToMakeVisible);
                if (hasAccessibleDeclarations != null)
                {
                    return hasAccessibleDeclarations;
                }
            }
            if (allowModules)
            {
                if (CoreUtil.Some(symbol.Declarations(), hasNonGlobalAugmentationExternalModuleSymbol))
                {
                    if (shouldComputeAliasesToMakeVisible)
                    {
                        earlyModuleBail = true;
                        // Generally speaking, we want to use the aliases that already exist to refer to a module, if present
                        // In order to do so, we need to find those aliases in order to retain them in declaration emit; so
                        // if we are in declaration emit, we cannot use the fast path for module visibility until we've exhausted
                        // all other visibility options (in order to capture the possible aliases used to reference the module)
                        continue;
                    }
                    // Any meaning of a module symbol is always accessible via an `import` type
                    return new SymbolAccessibilityResult
                    {
                        Accessibility = SymbolAccessibility.Accessible,
                    };
                }
            }

            // If we haven't got the accessible symbol, it doesn't mean the symbol is actually inaccessible.
            // It could be a qualified symbol and hence verify the path
            // e.g.:
            // module m {
            //     export class c {
            //     }
            // }
            // const x: typeof m.c
            // In the above example when we start with checking if typeof m.c symbol is accessible,
            // we are going to see if c can be accessed in scope directly.
            // But it can't, hence the accessible is going to be undefined, but that doesn't mean m.c is inaccessible
            // It is accessible if the parent m is accessible because then m.c can be accessed through qualification

            var containers = getContainersOfSymbol(symbol, enclosingDeclaration, meaning);
            var nextMeaning = meaning;
            if (initialSymbol == symbol)
            {
                nextMeaning = getQualifiedLeftMeaning(meaning);
            }
            var parentResult = IsAnySymbolAccessible_nullable(containers, enclosingDeclaration, initialSymbol, nextMeaning, shouldComputeAliasesToMakeVisible, allowModules);
            if (parentResult != null)
            {
                return parentResult;
            }
        }

        if (earlyModuleBail)
        {
            return new SymbolAccessibilityResult
            {
                Accessibility = SymbolAccessibility.Accessible,
            };
        }

        if (hadAccessibleChain != null)
        {
            var moduleName = "";
            if (hadAccessibleChain != initialSymbol)
            {
                moduleName = symbolToStringEx(hadAccessibleChain, enclosingDeclaration, SymbolFlags.Namespace, SymbolFormatFlags.AllowAnyNodeKind);
            }
            return new SymbolAccessibilityResult
            {
                Accessibility = SymbolAccessibility.NotAccessible,
                ErrorSymbolName = symbolToStringEx(initialSymbol, enclosingDeclaration, meaning, SymbolFormatFlags.AllowAnyNodeKind),
                ErrorModuleName = moduleName,
            };
        }
        return null;
    }

    internal Symbol[] getWithAlternativeContainers(Symbol container, Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning)
    {
        var additionalContainers = CoreUtil.MapNonNil(container.Declarations(), d => getFileSymbolIfFileSymbolExportEqualsContainer(d, container));
        Symbol[] reexportContainers = null;
        if (enclosingDeclaration != null)
        {
            reexportContainers = getAlternativeContainingModules(symbol, enclosingDeclaration);
        }
        var objectLiteralContainer = getVariableDeclarationOfObjectLiteral(container, meaning);
        var leftMeaning = getQualifiedLeftMeaning(meaning);
        if (enclosingDeclaration != null &&
            (container.Flags() & leftMeaning) != 0 &&
            len(getAccessibleSymbolChain(container, enclosingDeclaration, SymbolFlags.Namespace, false /*useOnlyExternalAliasing*/)) > 0)
        {
            // This order expresses a preference for the real container if it is in scope
            var res1 = new List<Symbol> { container };
            res1.AddRange(additionalContainers ?? []);
            res1.AddRange(reexportContainers ?? []);
            if (objectLiteralContainer != null)
            {
                res1.Add(objectLiteralContainer);
            }
            return res1.ToArray();
        }
        // we potentially have a symbol which is a member of the instance side of something - look for a variable in scope with the container's type
        // which may be acting like a namespace (eg, `Symbol` acts like a namespace when looking up `Symbol.toStringTag`)
        List<Symbol> variableMatches = null;
        if ((meaning == SymbolFlags.Value &&
            (container.Flags() & leftMeaning) == 0) &&
            (container.Flags() & SymbolFlags.Type) != 0 &&
            (getDeclaredTypeOfSymbol(container).flags & TypeFlags.Object) != 0)
        {
            someSymbolTableInScope(enclosingDeclaration, (t, _, _, _, _) =>
            {
                var found = false;
                foreach (var (_, s) in t.All())
                {
                    if ((s.Flags() & leftMeaning) != 0 && getTypeOfSymbol(s) == getDeclaredTypeOfSymbol(container))
                    {
                        (variableMatches ??= new()).Add(s);
                        found = true;
                    }
                }
                return found;
            });
            if (variableMatches != null)
            {
                var sorted = variableMatches.ToArray();
                sortSymbols(sorted);
                variableMatches = new List<Symbol>(sorted);
            }
        }

        var res = new List<Symbol>();
        res.AddRange(variableMatches ?? []);
        res.AddRange(additionalContainers ?? []);
        res.Add(container);
        if (objectLiteralContainer != null)
        {
            res.Add(objectLiteralContainer);
        }
        res.AddRange(reexportContainers ?? []);
        return res.ToArray();
    }

    internal Symbol[] getAlternativeContainingModules(Symbol symbol, Node enclosingDeclaration)
    {
        if (enclosingDeclaration == null)
        {
            return null;
        }
        var containingFile = AstUtil.GetSourceFileOfNode(enclosingDeclaration);
        var id = AstUtil.GetNodeId(containingFile.AsNode());
        ref var links = ref symbolContainerLinks.Get(symbol);
        if (links.extendedContainersByFile == null)
        {
            links.extendedContainersByFile = new Dictionary<NodeId, Symbol[]>();
        }
        if (links.extendedContainersByFile.TryGetValue(id, out var existing) && existing != null)
        {
            return existing;
        }
        List<Symbol> results = null;
        if (len(containingFile.Imports()) > 0)
        {
            // Try to make an import using an import already in the enclosing file, if possible
            foreach (var importRef in containingFile.Imports() ?? [])
            {
                if (AstUtil.NodeIsSynthesized(importRef))
                {
                    // Synthetic names can't be resolved by `resolveExternalModuleName` - they'll cause a debug assert if they error
                    continue;
                }
                var resolvedModule = resolveExternalModuleName(enclosingDeclaration, importRef, true /*ignoreErrors*/, getImportAttributesTypeForModuleSpecifier(importRef));
                if (resolvedModule == null)
                {
                    continue;
                }
                var @ref = getAliasForSymbolInContainer(resolvedModule, symbol);
                if (@ref == null)
                {
                    continue;
                }
                (results ??= new()).Add(resolvedModule);
            }
            if (len(results) > 0)
            {
                var arr = results.ToArray();
                links.extendedContainersByFile[id] = arr;
                return arr;
            }
        }

        if (links.extendedContainers != null)
        {
            return links.extendedContainers.Value;
        }
        // No results from files already being imported by this file - expand search (not location-specific, so cached)
        var all = getExternalModuleContainers(symbol);
        links.extendedContainers = new StrongBox<Symbol[]>(all);
        return all;
    }

    internal Symbol[] getExternalModuleContainers(Symbol symbol)
    {
        if (externalModuleContainers == null)
        {
            buildExternalModuleContainerIndex();
        }
        var index = externalModuleContainers;
        if (!index.complete)
        {
            // Re-entered from an alias resolved while building the index; answer this query without it.
            return scanExternalModuleContainers(symbol);
        }
        index.containersByTarget.TryGetValue(getResolvedTarget(symbol), out var containers);
        var parent = getParentOfSymbol(symbol);
        var parentIsModule = false;
        var parentOrder = 0;
        if (parent != null)
        {
            parentIsModule = index.moduleOrder.TryGetValue(parent, out parentOrder);
        }
        if (!parentIsModule)
        {
            return containers;
        }
        // The parent module contains the symbol even when the symbol is absent from its exports.
        // Go: slices.BinarySearchFunc(containers, parentOrder, cmp.Compare(moduleOrder[container], order))
        int lo = 0, hi = len(containers);
        while (lo < hi)
        {
            var mid = (int)((uint)(lo + hi) >> 1);
            index.moduleOrder.TryGetValue(containers[mid], out var midOrder);
            if (midOrder < parentOrder)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        var at = lo;
        var found = false;
        if (at < len(containers))
        {
            index.moduleOrder.TryGetValue(containers[at], out var atOrder);
            found = atOrder == parentOrder;
        }
        if (!found)
        {
            var inserted = new Symbol[len(containers) + 1];
            if (containers != null)
            {
                Array.Copy(containers, 0, inserted, 0, at);
                Array.Copy(containers, at, inserted, at + 1, containers.Length - at);
            }
            inserted[at] = parent;
            return inserted;
        }
        return containers;
    }

    internal void buildExternalModuleContainerIndex()
    {
        var index = new externalModuleContainerIndex
        {
            containersByTarget = new Dictionary<Symbol, Symbol[]>(),
            moduleOrder = new Dictionary<Symbol, int>(program.SourceFiles().Length),
        };
        externalModuleContainers = index;
        foreach (var file in program.SourceFiles())
        {
            if (!AstUtil.IsExternalModule(file))
            {
                continue;
            }
            var container = getSymbolOfDeclaration(file.AsNode());
            index.moduleOrder[container] = index.moduleOrder.Count;
            foreach (var (name, exported) in getExportsOfSymbol(container).All())
            {
                if (isIdentifierExportName(name))
                {
                    index.add(getResolvedTarget(exported), container);
                }
            }
            var exportEquals = container.Exports().Get(AstUtil.InternalSymbolNameExportEquals);
            if (exportEquals != null)
            {
                index.add(getResolvedTarget(exportEquals), container);
            }
        }
        index.complete = true;
    }

    internal Symbol[] scanExternalModuleContainers(Symbol symbol)
    {
        List<Symbol> containers = null;
        foreach (var file in program.SourceFiles())
        {
            if (!AstUtil.IsExternalModule(file))
            {
                continue;
            }
            var container = getSymbolOfDeclaration(file.AsNode());
            if (getAliasForSymbolInContainer(container, symbol) != null)
            {
                (containers ??= new()).Add(container);
            }
        }
        return containers?.ToArray();
    }

    internal Symbol getVariableDeclarationOfObjectLiteral(Symbol symbol, SymbolFlags meaning)
    {
        // If we're trying to reference some object literal in, eg `var a = { x: 1 }`, the symbol for the literal, `__object`, is distinct
        // from the symbol of the declaration it is being assigned to. Since we can use the declaration to refer to the literal, however,
        // we'd like to make that connection here - potentially causing us to paint the declaration's visibility, and therefore the literal.
        if ((meaning & SymbolFlags.Value) == 0)
        {
            return null;
        }
        if (len(symbol.Declarations()) == 0)
        {
            return null;
        }
        var firstDecl = symbol.Declarations()[0];
        if (firstDecl.Parent == null)
        {
            return null;
        }
        if (!AstUtil.IsVariableDeclaration(firstDecl.Parent))
        {
            return null;
        }
        if (AstUtil.IsObjectLiteralExpression(firstDecl) && firstDecl == firstDecl.Parent.Initializer() || AstUtil.IsTypeLiteralNode(firstDecl) && firstDecl == firstDecl.Parent.Type())
        {
            return getSymbolOfDeclaration(firstDecl.Parent);
        }
        return null;
    }

    internal Symbol getExternalModuleContainer(Node declaration)
    {
        var node = AstUtil.FindAncestor(declaration, hasExternalModuleSymbol);
        if (node == null)
        {
            return null;
        }
        return getSymbolOfDeclaration(node);
    }

    internal Symbol getFileSymbolIfFileSymbolExportEqualsContainer(Node d, Symbol container)
    {
        var fileSymbol = getExternalModuleContainer(d);
        if (fileSymbol == null || fileSymbol.Exports() == null)
        {
            return null;
        }
        var (exported, ok) = fileSymbol.Exports().Lookup(AstUtil.InternalSymbolNameExportEquals);
        if (!ok || exported == null)
        {
            return null;
        }
        if (getSymbolIfSameReference(exported, container) != null)
        {
            return fileSymbol;
        }
        return null;
    }

    /**
    * Attempts to find the symbol corresponding to the container a symbol is in - usually this
    * is just its' `.parent`, but for locals, this value is `undefined`
     */
    internal Symbol[] getContainersOfSymbol(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning)
    {
        var container = getParentOfSymbol(symbol);
        // Type parameters end up in the `members` lists but are not externally visible
        if (container != null && ((symbol.Flags() & SymbolFlags.TypeParameter) == 0))
        {
            return getWithAlternativeContainers(container, symbol, enclosingDeclaration, meaning);
        }
        var candidates = new List<Symbol>();
        foreach (var d in symbol.Declarations() ?? [])
        {
            if (!AstUtil.IsAmbientModule(d) && d.Parent != null)
            {
                // direct children of a module
                if (hasNonGlobalAugmentationExternalModuleSymbol(d.Parent))
                {
                    var sym = getSymbolOfDeclaration(d.Parent);
                    if (sym != null && !candidates.Contains(sym))
                    {
                        candidates.Add(sym);
                    }
                    continue;
                }
                // export ='d member of an ambient module
                if (AstUtil.IsModuleBlock(d.Parent) && d.Parent.Parent != null && resolveExternalModuleSymbol(getSymbolOfDeclaration(d.Parent.Parent), false) == symbol)
                {
                    var sym = getSymbolOfDeclaration(d.Parent.Parent);
                    if (sym != null && !candidates.Contains(sym))
                    {
                        candidates.Add(sym);
                    }
                    continue;
                }
            }
            if (AstUtil.IsClassExpression(d) && AstUtil.IsBinaryExpression(d.Parent) && d.Parent.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken && AstUtil.IsAccessExpression(d.Parent.AsBinaryExpression().Left) && AstUtil.IsEntityNameExpression(d.Parent.AsBinaryExpression().Left.Expression()))
            {
                if (AstUtil.IsModuleExportsAccessExpression(d.Parent.AsBinaryExpression().Left) || AstUtil.IsExportsIdentifier(d.Parent.AsBinaryExpression().Left.Expression()))
                {
                    var sym = getSymbolOfDeclaration(AstUtil.GetSourceFileOfNode(d).AsNode());
                    if (sym != null && !candidates.Contains(sym))
                    {
                        candidates.Add(sym);
                    }
                    continue;
                }
                checkExpressionCached(d.Parent.AsBinaryExpression().Left.Expression());
                var sym2 = symbolNodeLinks.Get(d.Parent.AsBinaryExpression().Left.Expression()).resolvedSymbol;
                if (sym2 != null && !candidates.Contains(sym2))
                {
                    candidates.Add(sym2);
                }
                continue;
            }
        }
        if (candidates.Count == 0)
        {
            return null;
        }

        var bestContainers = new List<Symbol>();
        var alternativeContainers = new List<Symbol>();
        foreach (var c in candidates)
        {
            if (getAliasForSymbolInContainer(c, symbol) == null)
            {
                continue;
            }
            var allAlts = getWithAlternativeContainers(c, symbol, enclosingDeclaration, meaning);
            if (len(allAlts) == 0)
            {
                continue;
            }
            bestContainers.Add(allAlts[0]);
            for (var i = 1; i < allAlts.Length; i++)
            {
                alternativeContainers.Add(allAlts[i]);
            }
        }
        if (bestContainers.Count == 0 && alternativeContainers.Count == 0)
        {
            return null; // Go: append(nil, nil...) is nil
        }
        bestContainers.AddRange(alternativeContainers);
        return bestContainers.ToArray();
    }

    internal Symbol getAliasForSymbolInContainer(Symbol container, Symbol symbol)
    {
        if (container == getParentOfSymbol(symbol))
        {
            // fast path, `symbol` is either already the alias or isn't aliased
            return symbol;
        }
        // Check if container is a thing with an `export=` which points directly at `symbol`, and if so, return
        // the container itself as the alias for the symbol
        if (container.Exports() != null)
        {
            var (exportEquals, ok1) = container.Exports().Lookup(AstUtil.InternalSymbolNameExportEquals);
            if (ok1 && exportEquals != null && getSymbolIfSameReference(exportEquals, symbol) != null)
            {
                return container;
            }
        }
        var exports = getExportsOfSymbol(container);
        var (quick, ok) = exports.Lookup(symbol.Name());
        if (ok && quick != null && isIdentifierExportName(quick.Name()) && getSymbolIfSameReference(quick, symbol) != null)
        {
            return quick;
        }
        List<Symbol> candidates = null;
        foreach (var (name, exported) in exports.All())
        {
            if (isIdentifierExportName(name) && getSymbolIfSameReference(exported, symbol) != null)
            {
                (candidates ??= new()).Add(exported);
            }
        }
        if (len(candidates) > 0)
        {
            var arr = candidates.ToArray();
            sortSymbols(arr); // _must_ sort exports for stable results - symbol table is randomly iterated
            return arr[0];
        }
        return null;
    }

    internal Symbol[] getAccessibleSymbolChain(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool useOnlyExternalAliasing)
    {
        return getAccessibleSymbolChainEx(new accessibleSymbolChainContext
        {
            symbol = symbol,
            enclosingDeclaration = enclosingDeclaration,
            meaning = meaning,
            useOnlyExternalAliasing = useOnlyExternalAliasing,
            visitedSymbolTablesMap = new Dictionary<SymbolId, HashSet<symbolTableID>>(),
        });
    }

    public Symbol[] GetAccessibleSymbolChain(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool useOnlyExternalAliasing)
    {
        return getAccessibleSymbolChain(symbol, enclosingDeclaration, meaning, useOnlyExternalAliasing);
    }

    internal Symbol[] getAccessibleSymbolChainEx(accessibleSymbolChainContext ctx)
    {
        if (ctx.symbol == null)
        {
            return null;
        }
        if (isPropertyOrMethodDeclarationSymbol(ctx.symbol))
        {
            return null;
        }
        // Go from enclosingDeclaration to the first scope we check, so the cache is keyed off the scope and thus shared more
        Node firstRelevantLocation = null;
        someSymbolTableInScope(ctx.enclosingDeclaration, (_, _, _, _, node) =>
        {
            firstRelevantLocation = node;
            return true;
        });
        ref var links = ref symbolContainerLinks.Get(ctx.symbol);
        var linkKey = new accessibleChainCacheKey { useOnlyExternalAliasing = ctx.useOnlyExternalAliasing, location = firstRelevantLocation, meaning = ctx.meaning };
        if (links.accessibleChainCache == null)
        {
            links.accessibleChainCache = new Dictionary<accessibleChainCacheKey, Symbol[]>();
        }
        if (links.accessibleChainCache.TryGetValue(linkKey, out var existing))
        {
            return existing;
        }

        Symbol[] result = null;

        someSymbolTableInScope(ctx.enclosingDeclaration, (t, tableId, ignoreQualification, isLocalNameLookup, _) =>
        {
            var res = getAccessibleSymbolChainFromSymbolTable(ctx, t, tableId, ignoreQualification, isLocalNameLookup);
            if (len(res) > 0)
            {
                result = res;
                return true;
            }
            return false;
        });
        links.accessibleChainCache[linkKey] = result;
        return result;
    }

    /**
    * @param {ignoreQualification} boolean Set when a symbol is being looked for through the exports of another symbol (meaning we have a route to qualify it already)
     */
    internal Symbol[] getAccessibleSymbolChainFromSymbolTable(accessibleSymbolChainContext ctx, SymbolTable t, symbolTableID tableId, bool ignoreQualification, bool isLocalNameLookup)
    {
        var symId = AstUtil.GetSymbolId(ctx.symbol);
        if (!ctx.visitedSymbolTablesMap.TryGetValue(symId, out var visitedSymbolTables))
        {
            visitedSymbolTables = new HashSet<symbolTableID>();
            ctx.visitedSymbolTablesMap[symId] = visitedSymbolTables;
        }

        if (visitedSymbolTables.Contains(tableId))
        {
            return null;
        }
        visitedSymbolTables.Add(tableId);

        var res = trySymbolTable(ctx, t, tableId, ignoreQualification, isLocalNameLookup);

        visitedSymbolTables.Remove(tableId);
        return res;
    }

    // getSymbolTableAliases returns only the alias symbols from a symbol table,
    // caching the result by tableId to avoid repeated iteration over large tables.
    // Members tables are skipped entirely since someSymbolTableInScope filters them
    // to SymbolFlagsType & ^SymbolFlagsAssignment, which never includes aliases.
    internal Symbol[] getSymbolTableAliases(SymbolTable symbols, symbolTableID tableId)
    {
        var kind = tableId & symbolTableID.stKindMask;
        // Members tables never contain alias symbols; skip entirely.
        if (kind == symbolTableID.stKindMembers)
        {
            return null;
        }
        // Cache globals and exports tables (which are large and revisited often).
        // Locals tables are small and per-scope, so they are filtered but not cached.
        if (kind == symbolTableID.stKindGlobals || kind == symbolTableID.stKindExports || kind == symbolTableID.stKindResolvedExports)
        {
            if (symbolTableAliasCache != null)
            {
                if (symbolTableAliasCache.TryGetValue(tableId, out var cached))
                {
                    return cached;
                }
            }
        }
        List<Symbol> aliases = null;
        foreach (var (_, sym) in symbols.All())
        {
            if ((sym.Flags() & SymbolFlags.Alias) != 0)
            {
                (aliases ??= new()).Add(sym);
            }
        }
        var result = aliases?.ToArray();
        if (kind == symbolTableID.stKindGlobals || kind == symbolTableID.stKindExports || kind == symbolTableID.stKindResolvedExports)
        {
            if (symbolTableAliasCache == null)
            {
                symbolTableAliasCache = new Dictionary<symbolTableID, Symbol[]>();
            }
            symbolTableAliasCache[tableId] = result;
        }
        return result;
    }

    internal Symbol[] trySymbolTable(accessibleSymbolChainContext ctx, SymbolTable symbols, symbolTableID tableId, bool ignoreQualification, bool isLocalNameLookup)
    {
        var isGlobals = tableId == symbolTableID.stKindGlobals;
        // If symbol is directly available by its name in the symbol table
        var (res, ok) = symbols.Lookup(ctx.symbol.Name());
        if (ok && res != null && isAccessible(ctx, res, null /*resolvedAliasSymbol*/, ignoreQualification))
        {
            return [ctx.symbol];
        }

        List<Symbol[]> candidateChains = null;

        // Check for ExportSymbol by direct name lookup rather than discovering it during
        // the alias iteration below (where it would never match, since only alias-flagged
        // symbols are iterated).
        if (ok && res != null && res.ExportSymbol() != null)
        {
            if (isAccessible(ctx, getMergedSymbol(res.ExportSymbol()), null /*resolvedAliasSymbol*/, ignoreQualification))
            {
                (candidateChains ??= new()).Add([ctx.symbol]);
            }
        }

        // Iterate only alias symbols from the table (cached per tableId).
        // This avoids iterating thousands of non-alias symbols in large tables like globals.
        foreach (var symbolFromSymbolTable in getSymbolTableAliases(symbols, tableId) ?? [])
        {
            // for every non-default, non-export= alias symbol in scope, check if it refers to or can chain to the target symbol
            if (symbolFromSymbolTable.Name() != AstUtil.InternalSymbolNameExportEquals &&
                symbolFromSymbolTable.Name() != AstUtil.InternalSymbolNameDefault &&
                !(isUMDExportSymbol(symbolFromSymbolTable) && ctx.enclosingDeclaration != null && AstUtil.IsExternalModule(AstUtil.GetSourceFileOfNode(ctx.enclosingDeclaration))) &&
                // If `!useOnlyExternalAliasing`, we can use any type of alias to get the name
                (!ctx.useOnlyExternalAliasing || CoreUtil.Some(symbolFromSymbolTable.Declarations(), AstUtil.IsExternalModuleImportEqualsDeclaration)) &&
                // If we're looking up a local name to reference directly, omit namespace reexports, otherwise when we're trawling through an export list to make a dotted name, we can keep it
                (isLocalNameLookup && !CoreUtil.Some(symbolFromSymbolTable.Declarations(), isNamespaceReexportDeclaration) || !isLocalNameLookup) &&
                // While exports are generally considered to be in scope, export-specifier declared symbols are _not_
                // See similar comment in `resolveName` for details
                (ignoreQualification || !CoreUtil.Some(symbolFromSymbolTable.Declarations(), Kind.ExportSpecifier, static (kind, d) => d.Kind == kind)) &&
                // A qualified type name can only reference exports with identifier names;
                // values can use element access, as in `ns["a b"]`
                (!ignoreQualification || (ctx.meaning & SymbolFlags.Value) == SymbolFlags.Value || isIdentifierExportName(symbolFromSymbolTable.Name())))
            {
                var resolvedImportedSymbol = resolveAlias(symbolFromSymbolTable);
                var candidate = getCandidateListForSymbol(ctx, symbolFromSymbolTable, resolvedImportedSymbol, ignoreQualification);
                if (len(candidate) > 0)
                {
                    (candidateChains ??= new()).Add(candidate);
                }
            }
        }

        if (len(candidateChains) > 0)
        {
            // pick first, shortest
            var chains = candidateChains.ToArray();
            GoSort.SortStableFunc<Symbol[]>(chains, (a, b) => compareSymbolChains(a, b));
            return chains[0];
        }

        // If there's no result and we're looking at the global symbol table, treat `globalThis` like an alias and try to lookup thru that
        if (isGlobals)
        {
            return getCandidateListForSymbol(ctx, globalThisSymbol, globalThisSymbol, ignoreQualification);
        }
        return null;
    }

    internal int compareSymbolChainsWorker(Symbol[] a, Symbol[] b)
    {
        var chainLen = len(a) - len(b);
        if (chainLen != 0)
        {
            return chainLen;
        }

        var idx = 0;
        while (idx < len(a))
        {
            var comparison = compareSymbols(a[idx], b[idx]);
            if (comparison != 0)
            {
                return comparison;
            }
            idx++;
        }
        return 0;
    }

    internal Symbol[] getCandidateListForSymbol(accessibleSymbolChainContext ctx, Symbol symbolFromSymbolTable, Symbol resolvedImportedSymbol, bool ignoreQualification)
    {
        if (isAccessible(ctx, symbolFromSymbolTable, resolvedImportedSymbol, ignoreQualification))
        {
            return [symbolFromSymbolTable];
        }

        // Look in the exported members, if we can find accessibleSymbolChain, symbol is accessible using this chain
        // but only if the symbolFromSymbolTable can be qualified
        var candidateTable = getExportsOfSymbol(resolvedImportedSymbol);
        if (candidateTable == null)
        {
            return null;
        }
        var candidateTableId = symbolTableIDFromResolvedExports(resolvedImportedSymbol);
        var accessibleSymbolsFromExports = getAccessibleSymbolChainFromSymbolTable(ctx, candidateTable, candidateTableId, true /*ignoreQualification*/, false);
        if (len(accessibleSymbolsFromExports) == 0)
        {
            return null;
        }
        if (!canQualifySymbol(ctx, symbolFromSymbolTable, getQualifiedLeftMeaning(ctx.meaning)))
        {
            return null;
        }
        var result = new Symbol[accessibleSymbolsFromExports.Length + 1];
        result[0] = symbolFromSymbolTable;
        Array.Copy(accessibleSymbolsFromExports, 0, result, 1, accessibleSymbolsFromExports.Length);
        return result;
    }

    internal bool isAccessible(accessibleSymbolChainContext ctx, Symbol symbolFromSymbolTable, Symbol resolvedAliasSymbol, bool ignoreQualification)
    {
        var likeSymbols = false;
        if (ctx.symbol == resolvedAliasSymbol)
        {
            likeSymbols = true;
        }
        if (ctx.symbol == symbolFromSymbolTable)
        {
            likeSymbols = true;
        }
        var symbol = getMergedSymbol(ctx.symbol);
        if (symbol == getMergedSymbol(resolvedAliasSymbol))
        {
            likeSymbols = true;
        }
        if (symbol == getMergedSymbol(symbolFromSymbolTable))
        {
            likeSymbols = true;
        }
        if (!likeSymbols && resolvedAliasSymbol != null && (resolvedAliasSymbol.Flags() & SymbolFlags.Alias) != 0)
        {
            var seenAliases = new HashSet<Symbol>();
            while ((resolvedAliasSymbol.Flags() & SymbolFlags.Alias) != 0 && !seenAliases.Contains(resolvedAliasSymbol))
            {
                seenAliases.Add(resolvedAliasSymbol);
                resolvedAliasSymbol = getMergedSymbol(resolveAlias(resolvedAliasSymbol));
                if (symbol == resolvedAliasSymbol)
                {
                    likeSymbols = true;
                    break;
                }
            }
        }
        if (!likeSymbols)
        {
            return false;
        }
        // if the symbolFromSymbolTable is not external module (it could be if it was determined as ambient external module and would be in globals table)
        // and if symbolFromSymbolTable or alias resolution matches the symbol,
        // check the symbol can be qualified, it is only then this symbol is accessible
        return !CoreUtil.Some(symbolFromSymbolTable.Declarations(), hasNonGlobalAugmentationExternalModuleSymbol) &&
            (ignoreQualification || canQualifySymbol(ctx, getMergedSymbol(symbolFromSymbolTable), ctx.meaning));
    }

    internal bool canQualifySymbol(accessibleSymbolChainContext ctx, Symbol symbolFromSymbolTable, SymbolFlags meaning)
    {
        // If the symbol is equivalent and doesn't need further qualification, this symbol is accessible
        return !needsQualification(symbolFromSymbolTable, ctx.enclosingDeclaration, meaning) ||
            // If symbol needs qualification, make sure that parent is accessible, if it is then this symbol is accessible too
            len(getAccessibleSymbolChainEx(new accessibleSymbolChainContext
            {
                symbol = symbolFromSymbolTable.Parent(),
                enclosingDeclaration = ctx.enclosingDeclaration,
                meaning = getQualifiedLeftMeaning(meaning),
                useOnlyExternalAliasing = ctx.useOnlyExternalAliasing,
                visitedSymbolTablesMap = ctx.visitedSymbolTablesMap,
            })) > 0;
    }

    internal bool needsQualification(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning)
    {
        var qualify = false;
        someSymbolTableInScope(enclosingDeclaration, (symbolTable, _, _, _, _) =>
        {
            // If symbol of this name is not available in the symbol table we are ok
            var (res, ok) = symbolTable.Lookup(symbol.Name());
            if (!ok || res == null)
            {
                return false;
            }
            var symbolFromSymbolTable = getMergedSymbol(res);
            if (symbolFromSymbolTable == null)
            {
                // Continue to the next symbol table
                return false;
            }
            // If the symbol with this name is present it should refer to the symbol
            if (symbolFromSymbolTable == symbol)
            {
                // No need to qualify
                return true;
            }

            // Qualify if the symbol from symbol table has same meaning as expected
            var shouldResolveAlias = (symbolFromSymbolTable.Flags() & SymbolFlags.Alias) != 0 && AstUtil.GetDeclarationOfKind(symbolFromSymbolTable, Kind.ExportSpecifier) == null;
            if (shouldResolveAlias)
            {
                symbolFromSymbolTable = resolveAlias(symbolFromSymbolTable);
            }
            var flags = symbolFromSymbolTable.Flags();
            if (shouldResolveAlias)
            {
                flags = getSymbolFlags(symbolFromSymbolTable);
            }
            if ((flags & meaning) != 0)
            {
                qualify = true;
                return true;
            }

            // Continue to the next symbol table
            return false;
        });

        return qualify;
    }

    internal bool someSymbolTableInScope(Node enclosingDeclaration, Func<SymbolTable, symbolTableID, bool, bool, Node, bool> callback)
    {
        for (var location = enclosingDeclaration; location != null; location = location.Parent)
        {
            // Locals of a source file are not in scope (because they get merged into the global symbol table)
            if (canHaveLocals(location) && location.Locals() != null && !AstUtil.IsGlobalSourceFile(location))
            {
                if (callback(location.Locals(), symbolTableIDFromLocals(location.AsNode()), false, true, location))
                {
                    return true;
                }
            }
            switch (location.Kind)
            {
                case Kind.SourceFile:
                case Kind.ModuleDeclaration:
                {
                    if (AstUtil.IsSourceFile(location) && !AstUtil.IsExternalOrCommonJSModule(location.AsSourceFile()))
                    {
                        break;
                    }
                    var sym = getSymbolOfDeclaration(AstUtil.GetReparsedNodeForNode(location));
                    if (callback(sym.Exports(), symbolTableIDFromExports(sym), false, true, location))
                    {
                        return true;
                    }
                    break;
                }
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                case Kind.InterfaceDeclaration:
                {
                    // Type parameters are bound into `members` lists so they can merge across declarations
                    // This is troublesome, since in all other respects, they behave like locals :cries:
                    // TODO: the below is shared with similar code in `resolveName` - in fact, rephrasing all this symbol
                    // lookup logic in terms of `resolveName` would be nice
                    // The below is used to lookup type parameters within a class or interface, as they are added to the class/interface locals
                    // These can never be latebound, so the symbol's raw members are sufficient. `getMembersOfNode` cannot be used, as it would
                    // trigger resolving late-bound names, which we may already be in the process of doing while we're here!
                    SymbolTable table = null;
                    var sym = getSymbolOfDeclaration(location);
                    // TODO: Should this filtered table be cached in some way?
                    foreach (var (key, memberSymbol) in sym.Members().All())
                    {
                        if ((memberSymbol.Flags() & (SymbolFlags.Type & ~SymbolFlags.Assignment)) != 0)
                        {
                            if (table == null)
                            {
                                table = AstUtil.NewSymbolTable();
                            }
                            table.Set(key, memberSymbol);
                        }
                    }
                    if (table != null && callback(table, symbolTableIDFromMembers(sym), false, false, location))
                    {
                        return true;
                    }
                    // Class expression names (e.g., `B` in `class B {}`) are not stored in any
                    // scope table — the binder uses bindAnonymousDeclaration. Expose the name
                    // binding here so getAccessibleSymbolChain can resolve self-references.
                    // This mirrors the special casing of class expression names in
                    // (*NameResolver).Resolve; if class names are ever bound differently
                    // (e.g., via class-local type aliases), both sites should be updated.
                    if (AstUtil.IsClassExpression(location) && location.AsClassExpression().Name() != null)
                    {
                        var nameTable = getClassExpressionNameTable(location);
                        if (nameTable != null && callback(nameTable, symbolTableIDFromLocals(location.AsNode()), false, true, location))
                        {
                            return true;
                        }
                    }
                    break;
                }
            }
        }

        return callback(globals, symbolTableIDFromGlobals(), false, true, null);
    }

    // getClassExpressionNameTable returns a cached symbol table containing the class
    // expression's name binding. Class expression names are bound via
    // bindAnonymousDeclaration and aren't stored in any container's locals, so this
    // synthesized table lets someSymbolTableInScope expose them during accessibility checks.
    internal SymbolTable getClassExpressionNameTable(Node location)
    {
        var nodeId = AstUtil.GetNodeId(location);
        if (classExpressionNameTables != null)
        {
            if (classExpressionNameTables.TryGetValue(nodeId, out var cached))
            {
                return cached;
            }
        }
        var classSymbol = getSymbolOfDeclaration(location);
        var nameText = location.AsClassExpression().Name().Text();
        if (len(nameText) == 0 || classSymbol == null)
        {
            return null;
        }
        var table = AstUtil.SymbolTableOf(nameText, classSymbol);
        if (classExpressionNameTables == null)
        {
            classExpressionNameTables = new Dictionary<NodeId, SymbolTable>();
        }
        classExpressionNameTables[nodeId] = table;
        return table;
    }

    /**
     * Check if the given symbol in given enclosing declaration is accessible and mark all associated alias to be visible if requested
     *
     * @param symbol a Symbol to check if accessible
     * @param enclosingDeclaration a Node containing reference to the symbol
     * @param meaning a SymbolFlags to check if such meaning of the symbol is accessible
     * @param shouldComputeAliasToMakeVisible a boolean value to indicate whether to return aliases to be mark visible in case the symbol is accessible
     */

    public SymbolAccessibilityResult IsSymbolAccessible(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool shouldComputeAliasesToMakeVisible)
    {
        return isSymbolAccessibleWorker(symbol, enclosingDeclaration, meaning, shouldComputeAliasesToMakeVisible, true /*allowModules*/);
    }

    internal SymbolAccessibilityResult isSymbolAccessibleWorker(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool shouldComputeAliasesToMakeVisible, bool allowModules)
    {
        if (symbol != null && enclosingDeclaration != null)
        {
            var result = IsAnySymbolAccessible_nullable([symbol], enclosingDeclaration, symbol, meaning, shouldComputeAliasesToMakeVisible, allowModules);
            if (result != null)
            {
                return result.Value;
            }

            // This could be a symbol that is not exported in the external module
            // or it could be a symbol from different external module that is not aliased and hence cannot be named
            var symbolExternalModule = CoreUtil.FirstNonNil(symbol.Declarations(), getExternalModuleContainer);
            if (symbolExternalModule != null)
            {
                var enclosingExternalModule = getExternalModuleContainer(enclosingDeclaration);
                if (symbolExternalModule != enclosingExternalModule)
                {
                    // name from different external module that is not visible
                    return new SymbolAccessibilityResult
                    {
                        Accessibility = SymbolAccessibility.CannotBeNamed,
                        ErrorSymbolName = symbolToStringEx(symbol, enclosingDeclaration, meaning, SymbolFormatFlags.AllowAnyNodeKind),
                        ErrorModuleName = symbolToString(symbolExternalModule),
                        ErrorNode = CoreUtil.IfElse(AstUtil.IsInJSFile(enclosingDeclaration), enclosingDeclaration, null),
                    };
                }
            }

            // Just a local name that is not accessible
            return new SymbolAccessibilityResult
            {
                Accessibility = SymbolAccessibility.NotAccessible,
                ErrorSymbolName = symbolToStringEx(symbol, enclosingDeclaration, meaning, SymbolFormatFlags.AllowAnyNodeKind),
            };
        }

        return new SymbolAccessibilityResult
        {
            Accessibility = SymbolAccessibility.Accessible,
        };
    }
}

internal sealed partial class externalModuleContainerIndex
{
    internal void add(Symbol target, Symbol container)
    {
        // Modules are indexed one at a time, so a repeat of this container is always the last entry.
        containersByTarget.TryGetValue(target, out var existing);
        if (len(existing) == 0 || existing[existing.Length - 1] != container)
        {
            // PERF: Go appends in place; the array is copied here.
            var grown = new Symbol[len(existing) + 1];
            existing?.CopyTo(grown, 0);
            grown[grown.Length - 1] = container;
            containersByTarget[target] = grown;
        }
    }
}

public static partial class CheckerUtil
{
    internal static bool hasNonGlobalAugmentationExternalModuleSymbol(Node declaration)
    {
        return AstUtil.IsModuleWithStringLiteralName(declaration) || (declaration.Kind == Kind.SourceFile && AstUtil.IsExternalOrCommonJSModule(declaration.AsSourceFile()));
    }

    internal static SymbolFlags getQualifiedLeftMeaning(SymbolFlags rightMeaning)
    {
        // If we are looking in value space, the parent meaning is value, other wise it is namespace
        if (rightMeaning == SymbolFlags.Value)
        {
            return SymbolFlags.Value;
        }
        return SymbolFlags.Namespace;
    }

    internal static bool hasExternalModuleSymbol(Node declaration)
    {
        return AstUtil.IsAmbientModule(declaration) || (declaration.Kind == Kind.SourceFile && AstUtil.IsExternalOrCommonJSModule(declaration.AsSourceFile()));
    }

    // isIdentifierExportName reports whether an export can be written as the
    // qualifier of an import type, such as `b` in `import("a").b`. Exports with
    // string literal names, such as `export { x as "a b" }`, cannot.
    internal static bool isIdentifierExportName(string name)
    {
        return ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard);
    }

    internal static symbolTableID symbolTableIDFromLocals(Node node)
    {
        return symbolTableID.stKindLocals | (symbolTableID)(ulong)AstUtil.GetNodeId(node);
    }

    internal static symbolTableID symbolTableIDFromExports(Symbol sym)
    {
        return symbolTableID.stKindExports | (symbolTableID)(ulong)AstUtil.GetSymbolId(sym);
    }

    // symbolTableIDFromResolvedExports returns an ID for resolved/derived export tables
    // (e.g. from getExportsOfSymbol/getExportsOfModule which may include export * resolution
    // and late-bound members). This is distinct from symbolTableIDFromExports to prevent
    // cache collisions with raw sym.Exports tables passed by someSymbolTableInScope.
    internal static symbolTableID symbolTableIDFromResolvedExports(Symbol sym)
    {
        return symbolTableID.stKindResolvedExports | (symbolTableID)(ulong)AstUtil.GetSymbolId(sym);
    }

    internal static symbolTableID symbolTableIDFromMembers(Symbol sym)
    {
        return symbolTableID.stKindMembers | (symbolTableID)(ulong)AstUtil.GetSymbolId(sym);
    }

    internal static symbolTableID symbolTableIDFromGlobals()
    {
        return symbolTableID.stKindGlobals;
    }

    internal static bool isUMDExportSymbol(Symbol symbol)
    {
        return symbol != null && len(symbol.Declarations()) > 0 && symbol.Declarations()[0] != null && AstUtil.IsNamespaceExportDeclaration(symbol.Declarations()[0]);
    }

    internal static bool isNamespaceReexportDeclaration(Node node)
    {
        return AstUtil.IsNamespaceExport(node) && node.Parent.ModuleSpecifier() != null;
    }

    internal static bool isPropertyOrMethodDeclarationSymbol(Symbol symbol)
    {
        if (len(symbol.Declarations()) > 0)
        {
            foreach (var declaration in symbol.Declarations() ?? [])
            {
                switch (declaration.Kind)
                {
                    case Kind.PropertyDeclaration:
                    case Kind.MethodDeclaration:
                    case Kind.GetAccessor:
                    case Kind.SetAccessor:
                        continue;
                    default:
                        return false;
                }
            }
            return true;
        }
        return false;
    }
}

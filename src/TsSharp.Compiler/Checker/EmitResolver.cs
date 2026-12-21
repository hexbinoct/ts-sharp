// Ported from TypeScript v7.1.2: tsc/internal/checker/emitresolver.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Evaluation;
using TsSharp.JsNum;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    internal static EmitResolver newEmitResolver(Checker checker, EmitContext emitContext)
    {
        if (emitContext == null)
        {
            throw new InvalidOperationException("EmitResolver requires an EmitContext");
        }
        var e = new EmitResolver { checker = checker, emitContext = emitContext };
        e.isValueAliasDeclaration = e.isValueAliasDeclarationWorker;
        e.aliasMarkingVisitor = e.aliasMarkingVisitorWorker;
        e.checkerMu = checker.mu;
        return e;
    }

    internal static bool isCommonJSModuleExports(Node node)
    {
        if (AstUtil.IsBinaryExpression(node) && AstUtil.IsExpressionStatement(node.Parent) && AstUtil.IsSourceFile(node.Parent.Parent) &&
            node.Parent.Parent.AsSourceFile().CommonJSModuleIndicator != null)
        {
            switch (AstUtil.GetAssignmentDeclarationKind(node))
            {
                case JSDeclarationKind.ModuleExports:
                case JSDeclarationKind.ExportsProperty:
                    return true;
            }
        }
        return false;
    }

    internal static bool isConstEnumOrConstEnumOnlyModule(Symbol s)
    {
        return isConstEnumSymbol(s) || (s.Flags() & SymbolFlags.ConstEnumOnlyModule) != 0;
    }
}

public sealed partial class EmitResolver
{
    public EmitContext EmitContext()
    {
        return emitContext;
    }

    internal NodeBuilder nodeBuilder()
    {
        if (requestNodeBuilder == null)
        {
            requestNodeBuilder = NewNodeBuilder(checker, emitContext);
        }
        return requestNodeBuilder;
    }

    public Node GetJsxFactoryEntity(Node location)
    {
        lock (checkerMu)
        {
            return checker.getJsxFactoryEntity(location);
        }
    }

    public Node GetJsxFragmentFactoryEntity(Node location)
    {
        lock (checkerMu)
        {
            return checker.getJsxFragmentFactoryEntity(location);
        }
    }

    public bool IsOptionalParameter(Node node)
    {
        lock (checkerMu)
        {
            return isOptionalParameter(node);
        }
    }

    public bool IsLateBound(Node node)
    {
        // TODO: Require an emitContext to construct an EmitResolver, remove all emitContext arguments
        // node = r.emitContext.ParseNode(node)
        if (node == null)
        {
            return false;
        }
        if (!AstUtil.IsParseTreeNode(node))
        {
            return false;
        }
        lock (checkerMu)
        {
            var symbol = checker.getSymbolOfDeclaration(node);
            if (symbol == null)
            {
                return false;
            }
            return (symbol.CheckFlags() & CheckFlags.Late) != 0;
        }
    }

    public Result GetEnumMemberValue(Node node)
    {
        // node = r.emitContext.ParseNode(node)
        if (!AstUtil.IsParseTreeNode(node))
        {
            return EvaluatorUtil.NewResult(null, false, false, false);
        }
        lock (checkerMu)
        {
            checker.computeEnumMemberValues(node.Parent);
            if (!checker.enumMemberLinks.Has(node))
            {
                return EvaluatorUtil.NewResult(null, false, false, false);
            }
            return checker.enumMemberLinks.Get(node).value;
        }
    }

    public bool IsDeclarationVisible(Node node)
    {
        // Only lock on external API func to prevent deadlocks
        lock (checkerMu)
        {
            return checker.isDeclarationVisible(node);
        }
    }

    public void PrecalculateDeclarationEmitVisibility(SourceFile file)
    {
        lock (checkerMu)
        {
            if (checker.emitResolverLinks.declarationFileLinks.Get(file.AsNode()).aliasesMarked)
            {
                return;
            }
            checker.emitResolverLinks.declarationFileLinks.Get(file.AsNode()).aliasesMarked = true;
            // TODO: Does this even *have* to be an upfront walk? If it's not possible for a
            // import a = a.b.c statement to chain into exposing a statement in a sibling scope,
            // it could at least be pushed into scope entry -  then it wouldn't need to be recursive.
            file.AsNode().ForEachChild(new Visitor(aliasMarkingVisitor));
        }
    }

    internal bool aliasMarkingVisitorWorker(Node node)
    {
        switch (node.Kind)
        {
            case Kind.BinaryExpression:
                if (isCommonJSModuleExports(node) && AstUtil.IsIdentifier(node.AsBinaryExpression().Right))
                {
                    markLinkedAliases(node.AsBinaryExpression().Right);
                }
                break;
            case Kind.ExportAssignment:
                if (node.Expression().Kind == Kind.Identifier)
                {
                    markLinkedAliases(node.Expression());
                }
                break;
            case Kind.ExportSpecifier:
                markLinkedAliases(node.PropertyNameOrName());
                break;
        }
        return node.ForEachChild(new Visitor(aliasMarkingVisitor));
    }

    // Sets the isVisible link on statements the Identifier or ExportName node points at
    // Follows chains of import d = a.b.c
    internal void markLinkedAliases(Node node)
    {
        Symbol exportSymbol = null;
        if (node.Kind != Kind.StringLiteral && node.Parent != null && (AstUtil.IsExportAssignment(node.Parent) || isCommonJSModuleExports(node.Parent)))
        {
            exportSymbol = checker.resolveName(node, node.Text(), SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias /*nameNotFoundMessage*/, null /*isUse*/, false, false);
        }
        else if (node.Parent.Kind == Kind.ExportSpecifier)
        {
            exportSymbol = checker.getTargetOfExportSpecifier(node.Parent, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias, false);
        }

        var visited = new HashSet<SymbolId>(2); // guard against circular imports
        while (exportSymbol != null)
        {
            if (visited.Contains(AstUtil.GetSymbolId(exportSymbol)))
            {
                break;
            }
            visited.Add(AstUtil.GetSymbolId(exportSymbol));

            Symbol nextSymbol = null;
            foreach (var declaration in exportSymbol.Declarations() ?? [])
            {
                checker.emitResolverLinks.declarationLinks.Get(declaration).isVisible = Tristate.TSTrue;

                if (AstUtil.IsInternalModuleImportEqualsDeclaration(declaration))
                {
                    // Add the referenced top container visible
                    var internalModuleReference = declaration.AsImportEqualsDeclaration().ModuleReference;
                    var firstIdentifier = AstUtil.GetFirstIdentifier(internalModuleReference);
                    var importSymbol = checker.resolveName(declaration, firstIdentifier.Text(), SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias /*nameNotFoundMessage*/, null /*isUse*/, false, false);
                    nextSymbol = importSymbol;
                }
            }

            exportSymbol = nextSymbol;
        }
    }

    public SymbolAccessibilityResult IsEntityNameVisible(Node entityName, Node enclosingDeclaration)
    {
        lock (checkerMu)
        {
            return checker.isEntityNameVisible(entityName, enclosingDeclaration, true);
        }
    }

    public bool IsImplementationOfOverload(Node node)
    {
        // node = r.emitContext.ParseNode(node)
        if (!AstUtil.IsParseTreeNode(node))
        {
            return false;
        }
        if (AstUtil.NodeIsPresent(node.Body()))
        {
            if (AstUtil.IsGetAccessorDeclaration(node) || AstUtil.IsSetAccessorDeclaration(node))
            {
                return false; // Get or set accessors can never be overload implementations, but can have up to 2 signatures
            }
            lock (checkerMu)
            {
                var symbol = checker.getSymbolOfDeclaration(node);
                var signaturesOfSymbol = checker.getSignaturesOfSymbol(symbol);
                // If this function body corresponds to function with multiple signature, it is implementation of overload
                // e.g.: function foo(a: string): string;
                //       function foo(a: number): number;
                //       function foo(a: any) { // This is implementation of the overloads
                //           return a;
                //       }
                if (len(signaturesOfSymbol) > 1)
                {
                    return true;
                }
                // If there is single signature for the symbol, it is overload if that signature isn't coming from the node
                // e.g.: function foo(a: string): string;
                //       function foo(a: any) { // This is implementation of the overloads
                //           return a;
                //       }
                if (len(signaturesOfSymbol) == 1)
                {
                    var signature = signaturesOfSymbol[0];
                    if (signature == checker.getSignatureOfFullSignatureType(node))
                    {
                        return false;
                    }
                    var declaration = signature.declaration;
                    if (declaration != node && (declaration.Flags & NodeFlags.JSDoc) == 0)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    public bool IsImportRequiredByAugmentation(ImportDeclaration decl)
    {
        // node = r.emitContext.ParseNode(node)
        if (!AstUtil.IsParseTreeNode(decl.AsNode()))
        {
            return false;
        }
        var file = AstUtil.GetSourceFileOfNode(decl.AsNode());
        if (file.Symbol == null)
        {
            // script file
            return false;
        }
        var importTarget = GetExternalModuleFileFromDeclaration(decl.AsNode());
        if (importTarget == null)
        {
            return false;
        }
        if (importTarget == file)
        {
            return false;
        }
        lock (checkerMu)
        {
            var exports = checker.getExportsOfModule(file.Symbol);
            foreach (var s in exports.Values())
            {
                var merged = checker.getMergedSymbol(s);
                if (merged != s)
                {
                    if (len(merged.Declarations()) > 0)
                    {
                        foreach (var d in merged.Declarations() ?? [])
                        {
                            var declFile = AstUtil.GetSourceFileOfNode(d);
                            if (declFile == importTarget)
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            return false;
        }
    }

    public bool IsDefinitelyReferenceToGlobalSymbolObject(Node node)
    {
        if (!AstUtil.IsPropertyAccessExpression(node) ||
            !AstUtil.IsIdentifier(node.Name()) ||
            !AstUtil.IsPropertyAccessExpression(node.Expression()) && !AstUtil.IsIdentifier(node.Expression()))
        {
            return false;
        }
        if (node.Expression().Kind == Kind.Identifier)
        {
            if (node.Expression().Text() != "Symbol")
            {
                return false;
            }
            lock (checkerMu)
            {
                // Exactly `Symbol.something` and `Symbol` either does not resolve or definitely resolves to the global Symbol
                return checker.getResolvedSymbol(node.Expression()) == checker.getGlobalSymbol("Symbol", SymbolFlags.Value | SymbolFlags.ExportValue, null /*diagnostic*/);
            }
        }
        if (node.Expression().Expression().Kind != Kind.Identifier || node.Expression().Expression().Text() != "globalThis" || node.Expression().Name().Text() != "Symbol")
        {
            return false;
        }
        lock (checkerMu)
        {
            // Exactly `globalThis.Symbol.something` and `globalThis` resolves to the global `globalThis`
            return checker.getResolvedSymbol(node.Expression().Expression()) == checker.globalThisSymbol;
        }
    }

    public bool RequiresAddingImplicitUndefined(Node declaration, Symbol symbol, Node enclosingDeclaration)
    {
        if (!AstUtil.IsParseTreeNode(declaration))
        {
            return false;
        }
        lock (checkerMu)
        {
            return checker.requiresAddingImplicitUndefined(declaration, symbol, enclosingDeclaration);
        }
    }

    public bool RequiresAddingImplicitUndefinedUnsafe(Node declaration, Symbol symbol, Node enclosingDeclaration)
    {
        if (!AstUtil.IsParseTreeNode(declaration))
        {
            return false;
        }
        // NO LOCKING - only should be called in contexts that already have a checker lock
        return checker.requiresAddingImplicitUndefined(declaration, symbol, enclosingDeclaration);
    }

    internal bool isOptionalParameter(Node node)
    {
        return checker.isOptionalParameter(node);
    }

    public bool IsLiteralConstDeclaration(Node node)
    {
        // node = r.emitContext.ParseNode(node)
        if (!AstUtil.IsParseTreeNode(node))
        {
            return false;
        }
        if (isDeclarationReadonly(node) || AstUtil.IsVariableDeclaration(node) && AstUtil.IsVarConst(node))
        {
            lock (checkerMu)
            {
                var s = checker.getSymbolOfDeclaration(node);
                if (s == null)
                {
                    return false;
                }
                return isFreshLiteralType(checker.getTypeOfSymbol(s));
            }
        }
        return false;
    }

    public bool IsExpandoFunctionDeclarationUnsafe(Node node)
    {
        // node = r.emitContext.ParseNode(node)
        if (!AstUtil.IsParseTreeNode(node))
        {
            return false;
        }
        // this is substantially different from strada, but so is expando property checking
        var props = GetPropertiesOfContainerFunction(node);
        foreach (var p in props ?? [])
        {
            if (AstUtil.IsExpandoPropertyDeclaration(p.ValueDeclaration()))
            {
                return true;
            }
        }
        return false;
    }

    public bool IsExpandoFunctionDeclaration(Node node)
    {
        lock (checkerMu)
        {
            return IsExpandoFunctionDeclarationUnsafe(node);
        }
    }

    internal SymbolAccessibilityResult isSymbolAccessible(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool shouldComputeAliasToMarkVisible)
    {
        return checker.IsSymbolAccessible(symbol, enclosingDeclaration, meaning, shouldComputeAliasToMarkVisible);
    }

    public SymbolAccessibilityResult IsSymbolAccessible(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool shouldComputeAliasToMarkVisible)
    {
        // TODO: Split into locking and non-locking API methods - only current usage is the symbol tracker, which is non-locking,
        // as all tracker calls happen within a CreateX call below, which already holds a lock
        // r.checkerMu.Lock()
        // defer r.checkerMu.Unlock()
        return isSymbolAccessible(symbol, enclosingDeclaration, meaning, shouldComputeAliasToMarkVisible);
    }

    public bool IsReferencedAliasDeclaration(Node node)
    {
        var c = checker;
        if (!c.canCollectSymbolAliasAccessibilityData || !AstUtil.IsParseTreeNode(node))
        {
            return true;
        }

        lock (checkerMu)
        {
            if (AstUtil.IsAliasSymbolDeclaration(node))
            {
                var symbol = c.getSymbolOfDeclaration(node);
                if (symbol != null)
                {
                    var aliasLinks = c.aliasSymbolLinks.Get(symbol);
                    if (aliasLinks.referenced)
                    {
                        return true;
                    }
                    var target = aliasLinks.aliasTarget;
                    if (target != null && (node.ModifierFlags() & ModifierFlags.Export) != 0 &&
                        (c.getSymbolFlags(target) & SymbolFlags.Value) != 0 &&
                        (c.compilerOptions.ShouldPreserveConstEnums() || !isConstEnumOrConstEnumOnlyModule(target)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }

    public bool IsValueAliasDeclaration(Node node)
    {
        var c = checker;
        if (!c.canCollectSymbolAliasAccessibilityData || !AstUtil.IsParseTreeNode(node))
        {
            return true;
        }

        lock (checkerMu)
        {
            return isValueAliasDeclarationWorker(node);
        }
    }

    internal bool isValueAliasDeclarationWorker(Node node)
    {
        var c = checker;

        switch (node.Kind)
        {
            case Kind.ImportEqualsDeclaration:
                return isAliasResolvedToValue(c.getSymbolOfDeclaration(node), false /*excludeTypeOnlyValues*/);
            case Kind.ImportClause:
            case Kind.NamespaceImport:
            case Kind.ImportSpecifier:
            case Kind.ExportSpecifier:
            {
                var symbol = c.getSymbolOfDeclaration(node);
                return symbol != null && isAliasResolvedToValue(symbol, true /*excludeTypeOnlyValues*/);
            }
            case Kind.ExportDeclaration:
            {
                var exportClause = node.AsExportDeclaration().ExportClause;
                return exportClause != null && (AstUtil.IsNamespaceExport(exportClause) ||
                    CoreUtil.Some(exportClause.Elements(), isValueAliasDeclaration));
            }
            case Kind.ExportAssignment:
                if (node.Expression() != null && node.Expression().Kind == Kind.Identifier)
                {
                    return isAliasResolvedToValue(c.getSymbolOfDeclaration(node), true /*excludeTypeOnlyValues*/);
                }
                return true;
            case Kind.BinaryExpression:
                if (isCommonJSModuleExports(node) && AstUtil.IsIdentifier(node.AsBinaryExpression().Right))
                {
                    return isAliasResolvedToValue(c.getSymbolOfDeclaration(node), true /*excludeTypeOnlyValues*/);
                }
                break;
        }
        return false;
    }

    internal bool isAliasResolvedToValue(Symbol symbol, bool excludeTypeOnlyValues)
    {
        var c = checker;
        if (symbol == null)
        {
            return false;
        }
        if (symbol.ValueDeclaration() != null)
        {
            var container = AstUtil.GetSourceFileOfNode(symbol.ValueDeclaration());
            if (container != null)
            {
                var fileSymbol = c.getSymbolOfDeclaration(container.AsNode());
                // Ensures cjs export assignment is setup, since this symbol may point at, and merge with, the file itself.
                // If we don't, the merge may not have yet occurred, and the flags check below will be missing flags that
                // are added as a result of the merge.
                c.resolveExternalModuleSymbol(fileSymbol, false /*dontResolveAlias*/);
            }
        }
        var target = c.getExportSymbolOfValueSymbolIfExported(c.resolveAlias(symbol));
        if (target == c.unknownSymbol)
        {
            return !excludeTypeOnlyValues || c.getTypeOnlyAliasDeclaration(symbol) == null;
        }
        // const enums and modules that contain only const enums are not considered values from the emit perspective
        // unless 'preserveConstEnums' option is set to true
        return (c.getSymbolFlagsEx(symbol, excludeTypeOnlyValues, true /*excludeLocalMeanings*/) & SymbolFlags.Value) != 0 &&
            (c.compilerOptions.ShouldPreserveConstEnums() ||
                !isConstEnumOrConstEnumOnlyModule(target));
    }

    public bool IsTopLevelValueImportEqualsWithEntityName(Node node)
    {
        var c = checker;
        if (!c.canCollectSymbolAliasAccessibilityData)
        {
            return true;
        }
        if (!AstUtil.IsParseTreeNode(node) || node.Kind != Kind.ImportEqualsDeclaration || node.Parent.Kind != Kind.SourceFile)
        {
            return false;
        }
        if (AstUtil.IsImportEqualsDeclaration(node) &&
            (AstUtil.NodeIsMissing(node.AsImportEqualsDeclaration().ModuleReference) || node.AsImportEqualsDeclaration().ModuleReference.Kind == Kind.ExternalModuleReference))
        {
            return false;
        }

        lock (checkerMu)
        {
            return isAliasResolvedToValue(c.getSymbolOfDeclaration(node), false /*excludeTypeOnlyValues*/);
        }
    }

    public void MarkLinkedReferencesRecursively(SourceFile file)
    {
        if (!AstUtil.IsParseTreeNode(file.AsNode()))
        {
            return;
        }
        lock (checkerMu)
        {
            if (file != null)
            {
                Visitor visit = null;
                visit = n =>
                {
                    if (AstUtil.IsImportEqualsDeclaration(n) && (n.ModifierFlags() & ModifierFlags.Export) == 0)
                    {
                        return false; // These are deferred and marked in a chain when referenced
                    }
                    if (AstUtil.IsImportDeclaration(n))
                    {
                        return false; // likewise, these are ultimately what get marked by calls on other nodes - we want to skip them
                    }
                    checker.markLinkedReferences(n, ReferenceHint.Unspecified, null /*propSymbol*/, null /*parentType*/);
                    n.ForEachChild(visit);
                    return false;
                };
                file.ForEachChild(visit);
            }
        }
    }

    public SourceFile GetExternalModuleFileFromDeclaration(Node declaration)
    {
        if (!AstUtil.IsParseTreeNode(declaration))
        {
            return null;
        }

        lock (checkerMu)
        {
            return checker.getExternalModuleFileFromDeclaration(declaration);
        }
    }

    internal ReferenceResolver getReferenceResolver()
    {
        if (referenceResolver == null)
        {
            referenceResolver = BinderUtil.NewReferenceResolver(checker.compilerOptions, new ReferenceResolverHooks
            {
                ResolveName = checker.resolveName.Invoke,
                GetResolvedSymbol = checker.getResolvedSymbolOrNil,
                GetMergedSymbol = checker.getMergedSymbol,
                GetParentOfSymbol = checker.getParentOfSymbol,
                GetSymbolOfDeclaration = checker.getSymbolOfDeclaration,
                GetTypeOnlyAliasDeclaration = checker.getTypeOnlyAliasDeclarationEx,
                GetExportSymbolOfValueSymbolIfExported = checker.getExportSymbolOfValueSymbolIfExported,
                GetElementAccessExpressionName = checker.tryGetElementAccessExpressionName,
            });
        }
        return referenceResolver;
    }

    public Node GetReferencedExportContainer(Node node, bool prefixLocals)
    {
        if (!AstUtil.IsParseTreeNode(node))
        {
            return null;
        }

        lock (checkerMu)
        {
            return getReferenceResolver().GetReferencedExportContainer(node, prefixLocals);
        }
    }

    public void SetReferencedImportDeclaration(Node node, Node @ref)
    {
        lock (checkerMu)
        {
            checker.emitResolverLinks.jsxLinks.Get(node).importRef = @ref;
        }
    }

    public Node GetReferencedImportDeclaration(Node node)
    {
        lock (checkerMu)
        {
            if (!AstUtil.IsParseTreeNode(node))
            {
                return checker.emitResolverLinks.jsxLinks.Get(node).importRef;
            }

            var symbol = checker.getReferencedValueOrAliasSymbol(node);
            if (AstUtil.IsNonLocalAlias(symbol, SymbolFlags.Value) && checker.getTypeOnlyAliasDeclarationEx(symbol, SymbolFlags.Value) == null)
            {
                return checker.getDeclarationOfAliasSymbol(symbol);
            }
            return null;
        }
    }

    public Node GetReferencedValueDeclaration(Node node)
    {
        if (!AstUtil.IsParseTreeNode(node))
        {
            return null;
        }

        lock (checkerMu)
        {
            return getReferenceResolver().GetReferencedValueDeclaration(node);
        }
    }

    public Node GetReferencedValueDeclarationUnsafe(Node node)
    {
        return getReferenceResolver().GetReferencedValueDeclaration(node);
    }

    public Node[] GetReferencedValueDeclarations(Node node)
    {
        if (!AstUtil.IsParseTreeNode(node))
        {
            return null;
        }

        lock (checkerMu)
        {
            return getReferenceResolver().GetReferencedValueDeclarations(node);
        }
    }

    // IsNameResolvable returns `true` if the given `name` resolves to any symbol at `location`
    public bool IsNameResolvable(Node location, string name)
    {
        lock (checkerMu)
        {
            var symbol = checker.resolveName(location, name, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/);
            return symbol != null;
        }
    }

    public string GetElementAccessExpressionName(ElementAccessExpression expression)
    {
        if (!AstUtil.IsParseTreeNode(expression.AsNode()))
        {
            return "";
        }

        lock (checkerMu)
        {
            return getReferenceResolver().GetElementAccessExpressionName(expression);
        }
    }

    public Node GetReferencedMemberValueDeclaration(Node node)
    {
        if (!AstUtil.IsParseTreeNode(node))
        {
            return null;
        }

        lock (checkerMu)
        {
            return getReferenceResolver().GetReferencedMemberValueDeclaration(node);
        }
    }

    // TODO: the emit resolver being responsible for some amount of node construction is a very leaky abstraction,
    // and requires giving it access to a lot of context it's otherwise not required to have, which also further complicates the API
    // and likely reduces performance. There's probably some refactoring that could be done here to simplify this.

    public Node CreateReturnTypeOfSignatureDeclaration(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        var original = emitContext.ParseNode(signatureDeclaration);
        if (original == null)
        {
            return emitContext.Factory.NewKeywordTypeNode(Kind.AnyKeyword);
        }

        lock (checkerMu)
        {
            return nodeBuilder().SerializeReturnTypeForSignature(original, enclosingDeclaration, flags, internalFlags, tracker);
        }
    }

    public Node[] CreateTypeParametersOfSignatureDeclaration(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        var original = emitContext.ParseNode(signatureDeclaration);
        if (original == null)
        {
            return null;
        }

        lock (checkerMu)
        {
            return nodeBuilder().SerializeTypeParametersForSignature(original, enclosingDeclaration, flags, internalFlags, tracker);
        }
    }

    public Node CreateTypeOfDeclaration(Node declaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        var original = emitContext.ParseNode(declaration);
        if (original == null)
        {
            return emitContext.Factory.NewKeywordTypeNode(Kind.AnyKeyword);
        }

        lock (checkerMu)
        {
            // // Get type of the symbol if this is the valid symbol otherwise get type at location
            var symbol = checker.getSymbolOfDeclaration(declaration);
            return nodeBuilder().SerializeTypeForDeclaration(declaration, symbol, enclosingDeclaration, flags | Flags.MultilineObjectLiterals, internalFlags, tracker);
        }
    }

    public Node CreateLiteralConstValue(Node node, SymbolTracker tracker)
    {
        node = emitContext.ParseNode(node);
        Type t;
        lock (checkerMu)
        {
            t = checker.getTypeOfSymbol(checker.getSymbolOfDeclaration(node));
        }
        if (t == null)
        {
            return null; // TODO: How!? Maybe this should be a panic. All symbols should have a type.
        }

        Node enumResult = null;
        var locked = false;
        try
        {
            if ((t.flags & TypeFlags.EnumLike) != 0)
            {
                // Go: r.checkerMu.Lock(); defer r.checkerMu.Unlock() (held until the function returns)
                checkerMu.Enter();
                locked = true;
                enumResult = nodeBuilder().SymbolToExpression(t.symbol, SymbolFlags.Value, node, Flags.None, InternalFlags.None, tracker);
                // What about regularTrueType/regularFalseType - since those aren't fresh, we never make initializers from them
                // TODO: handle those if this function is ever used for more than initializers in declaration emit
            }
            else if (t == checker.trueType)
            {
                enumResult = emitContext.Factory.NewKeywordExpression(Kind.TrueKeyword);
            }
            else if (t == checker.falseType)
            {
                enumResult = emitContext.Factory.NewKeywordExpression(Kind.FalseKeyword);
            }
            if (enumResult != null)
            {
                return enumResult;
            }
            if ((t.flags & TypeFlags.Literal) == 0)
            {
                return null; // non-literal type
            }
            switch (t.AsLiteralType().value)
            {
                case string value:
                    return emitContext.Factory.NewStringLiteral(value, TokenFlags.None);
                case Number value:
                    if (value.IsInf())
                    {
                        if (value > 0)
                        {
                            return emitContext.Factory.NewIdentifier("Infinity");
                        }
                        return emitContext.Factory.NewPrefixUnaryExpression(Kind.MinusToken, emitContext.Factory.NewIdentifier("Infinity"));
                    }
                    if (value.IsNaN())
                    {
                        return emitContext.Factory.NewIdentifier("NaN");
                    }
                    if (value.Abs() != value)
                    {
                        // negative
                        return emitContext.Factory.NewPrefixUnaryExpression(
                            Kind.MinusToken,
                            emitContext.Factory.NewNumericLiteral(value.String().Substring(1), TokenFlags.None));
                    }
                    return emitContext.Factory.NewNumericLiteral(value.String(), TokenFlags.None);
                case PseudoBigInt value:
                    return emitContext.Factory.NewBigIntLiteral(pseudoBigIntToString(value) + "n", TokenFlags.None);
                case bool value:
                {
                    var kind = Kind.FalseKeyword;
                    if (value)
                    {
                        kind = Kind.TrueKeyword;
                    }
                    return emitContext.Factory.NewKeywordExpression(kind);
                }
            }
            throw new InvalidOperationException("unhandled literal const value kind");
        }
        finally
        {
            if (locked)
            {
                checkerMu.Exit();
            }
        }
    }

    public Node CreateTypeOfExpression(Node expression, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        expression = emitContext.ParseNode(expression);
        if (expression == null)
        {
            return emitContext.Factory.NewKeywordTypeNode(Kind.AnyKeyword);
        }

        lock (checkerMu)
        {
            return nodeBuilder().SerializeTypeForExpression(expression, enclosingDeclaration, flags | Flags.MultilineObjectLiterals, internalFlags, tracker);
        }
    }

    public Node[] CreateLateBoundIndexSignatures(Node container, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        container = emitContext.ParseNode(container);
        lock (checkerMu)
        {
            var sym = container.Symbol();
            var staticInfos = checker.getIndexInfosOfType(checker.getTypeOfSymbol(sym));
            var instanceIndexSymbol = checker.getIndexSymbol(sym);
            IndexInfo[] instanceInfos = null;
            if (instanceIndexSymbol != null)
            {
                var siblingSymbols = new List<Symbol>(checker.getMembersOfSymbol(sym).Values()).ToArray();
                instanceInfos = checker.getIndexInfosOfIndexSymbol(instanceIndexSymbol, siblingSymbols);
            }

            var requestNodeBuilder = nodeBuilder();

            List<Node> result = null;
            IndexInfo[][] infoLists = [staticInfos, instanceInfos];
            for (var i = 0; i < infoLists.Length; i++)
            {
                var infoList = infoLists[i];
                var isStatic = true;
                if (i > 0)
                {
                    isStatic = false;
                }
                if (len(infoList) == 0)
                {
                    continue;
                }
                foreach (var info in infoList)
                {
                    if (info.declaration != null)
                    {
                        continue;
                    }
                    if (info == checker.anyBaseTypeIndexInfo)
                    {
                        continue; // inherited, but looks like a late-bound signature because it has no declarations
                    }
                    if (len(info.components) != 0)
                    {
                        // !!! TODO: Complete late-bound index info support - getObjectLiteralIndexInfo does not yet add late bound components to index signatures
                        var allComponentComputedNamesSerializable = enclosingDeclaration != null && CoreUtil.Every(info.components, c =>
                            c.Name() != null &&
                            AstUtil.IsComputedPropertyName(c.Name()) &&
                            AstUtil.IsEntityNameExpression(c.Name().Expression()) &&
                            checker.isEntityNameVisible(c.Name().Expression(), enclosingDeclaration, false).Accessibility == SymbolAccessibility.Accessible);
                        if (allComponentComputedNamesSerializable)
                        {
                            foreach (var c in info.components)
                            {
                                if (checker.hasLateBindableName(c))
                                {
                                    // skip late bound props that contribute to the index signature - they'll be preserved via other means
                                    continue;
                                }

                                var firstIdentifier = AstUtil.GetFirstIdentifier(c.Name().Expression());
                                var name = checker.resolveName(firstIdentifier, firstIdentifier.Text(), SymbolFlags.Value | SymbolFlags.ExportValue, null /*nameNotFoundMessage*/, true /*isUse*/, false /*excludeGlobals*/);
                                if (name != null)
                                {
                                    tracker.TrackSymbol(name, enclosingDeclaration, SymbolFlags.Value);
                                }

                                List<Node> mods = isStatic ? [emitContext.Factory.NewModifier(Kind.StaticKeyword)] : null;
                                if (info.isReadonly)
                                {
                                    (mods ??= new()).Add(emitContext.Factory.NewModifier(Kind.ReadonlyKeyword));
                                }

                                var decl = emitContext.Factory.NewPropertyDeclaration(
                                    mods != null ? emitContext.Factory.NewModifierList(mods.ToArray()) : null,
                                    c.Name(),
                                    c.QuestionToken(),
                                    requestNodeBuilder.TypeToTypeNode(checker.getTypeOfSymbol(c.Symbol()), enclosingDeclaration, flags, internalFlags, tracker),
                                    null);
                                (result ??= new()).Add(decl);
                            }
                            continue;
                        }
                    }
                    var node = requestNodeBuilder.IndexInfoToIndexSignatureDeclaration(info, enclosingDeclaration, flags, internalFlags, tracker);
                    if (node != null && isStatic)
                    {
                        var modNodes = new List<Node> { emitContext.Factory.NewModifier(Kind.StaticKeyword) };
                        modNodes.AddRange(node.ModifierNodes() ?? []);
                        var mods = emitContext.Factory.NewModifierList(modNodes.ToArray());
                        node = emitContext.Factory.UpdateIndexSignatureDeclaration(
                            node.AsIndexSignatureDeclaration(),
                            mods,
                            node.ParameterList(),
                            node.Type());
                    }
                    if (node != null)
                    {
                        (result ??= new()).Add(node);
                    }
                }
            }
            return result?.ToArray();
        }
    }

    public ModifierFlags GetEffectiveDeclarationFlags(Node node, ModifierFlags flags)
    {
        // node = emitContext.ParseNode(node)
        lock (checkerMu)
        {
            return checker.GetEffectiveDeclarationFlags(node, flags);
        }
    }

    public object GetConstantValue(Node node)
    {
        // node = emitContext.ParseNode(node)
        lock (checkerMu)
        {
            return checker.GetConstantValue(node);
        }
    }

    public TypeReferenceSerializationKind GetTypeReferenceSerializationKind(Node typeName, Node location)
    {
        // typeName = emitContext.ParseNode(typeName)
        // location = emitContext.ParseNode(location)
        lock (checkerMu)
        {
            if (typeName == null || location == null)
            {
                return TypeReferenceSerializationKind.Unknown;
            }

            // Resolve the symbol as a value to ensure the type can be reached at runtime during emit.
            var isTypeOnly = false;
            if (AstUtil.IsQualifiedName(typeName))
            {
                var rootValueSymbol = checker.resolveEntityName(AstUtil.GetFirstIdentifier(typeName), SymbolFlags.Value, true, true, location);

                if (rootValueSymbol != null && len(rootValueSymbol.Declarations()) > 0)
                {
                    isTypeOnly = CoreUtil.Every(rootValueSymbol.Declarations(), AstUtil.IsTypeOnlyImportOrExportDeclaration);
                }
            }
            var valueSymbol = checker.resolveEntityName(typeName, SymbolFlags.Value, true, true, location);
            var resolvedValueSymbol = valueSymbol;
            if (valueSymbol != null && (valueSymbol.Flags() & SymbolFlags.Alias) != 0)
            {
                resolvedValueSymbol = checker.resolveAlias(valueSymbol);
            }

            isTypeOnly = isTypeOnly || (valueSymbol != null && checker.getTypeOnlyAliasDeclarationEx(valueSymbol, SymbolFlags.Value) != null);

            // Resolve the symbol as a type so that we can provide a more useful hint for the type serializer.
            var typeSymbol = checker.resolveEntityName(typeName, SymbolFlags.Type, true, true, location);
            var resolvedTypeSymbol = typeSymbol;
            if (typeSymbol != null && (typeSymbol.Flags() & SymbolFlags.Alias) != 0)
            {
                resolvedTypeSymbol = checker.resolveAlias(typeSymbol);
            }
            // In case the value symbol can't be resolved (e.g. because of missing declarations), use type symbol for reachability check.
            isTypeOnly = isTypeOnly || (typeSymbol != null && checker.getTypeOnlyAliasDeclarationEx(typeSymbol, SymbolFlags.Type) != null);

            if (resolvedValueSymbol != null && resolvedValueSymbol == resolvedTypeSymbol)
            {
                var globalPromiseSymbol = checker.getGlobalPromiseConstructorSymbol();
                if (globalPromiseSymbol != null && resolvedValueSymbol == globalPromiseSymbol)
                {
                    return TypeReferenceSerializationKind.Promise;
                }

                var constructorType = checker.getTypeOfSymbol(resolvedValueSymbol);
                if (constructorType != null && checker.isConstructorType(constructorType))
                {
                    if (isTypeOnly)
                    {
                        return TypeReferenceSerializationKind.TypeWithCallSignature;
                    }
                    return TypeReferenceSerializationKind.TypeWithConstructSignatureAndValue;
                }
            }

            // We might not be able to resolve type symbol so use unknown type in that case (eg error case)
            if (resolvedTypeSymbol == null)
            {
                if (isTypeOnly)
                {
                    return TypeReferenceSerializationKind.ObjectType;
                }
                return TypeReferenceSerializationKind.Unknown;
            }

            var type_ = checker.getDeclaredTypeOfSymbol(resolvedTypeSymbol);
            if (checker.isErrorType(type_))
            {
                if (isTypeOnly)
                {
                    return TypeReferenceSerializationKind.ObjectType;
                }
                return TypeReferenceSerializationKind.Unknown;
            }

            if ((type_.flags & TypeFlags.AnyOrUnknown) != 0)
            {
                return TypeReferenceSerializationKind.ObjectType;
            }
            else if (checker.isTypeAssignableToKind(type_, TypeFlags.Void | TypeFlags.Nullable | TypeFlags.Never))
            {
                return TypeReferenceSerializationKind.VoidNullableOrNeverType;
            }
            else if (checker.isTypeAssignableToKind(type_, TypeFlags.BooleanLike))
            {
                return TypeReferenceSerializationKind.BooleanType;
            }
            else if (checker.isTypeAssignableToKind(type_, TypeFlags.NumberLike))
            {
                return TypeReferenceSerializationKind.NumberLikeType;
            }
            else if (checker.isTypeAssignableToKind(type_, TypeFlags.BigIntLike))
            {
                return TypeReferenceSerializationKind.BigIntLikeType;
            }
            else if (checker.isTypeAssignableToKind(type_, TypeFlags.StringLike))
            {
                return TypeReferenceSerializationKind.StringLikeType;
            }
            else if (isTupleType(type_))
            {
                return TypeReferenceSerializationKind.ArrayLikeType;
            }
            else if (checker.isTypeAssignableToKind(type_, TypeFlags.ESSymbolLike))
            {
                return TypeReferenceSerializationKind.ESSymbolType;
            }
            else if (checker.isFunctionType(type_))
            {
                return TypeReferenceSerializationKind.TypeWithCallSignature;
            }
            else if (checker.isArrayType(type_))
            {
                return TypeReferenceSerializationKind.ArrayLikeType;
            }
            else
            {
                return TypeReferenceSerializationKind.ObjectType;
            }
        }
    }

    public Symbol[] GetPropertiesOfContainerFunction(Node node)
    {
        // This is explicitly _not locked_ because it is only called via error reporters invoked via node builder calls
        // to the symbol tracker already within locked contexts.
        // r.checkerMu.Lock()
        // defer r.checkerMu.Unlock()
        if (node == null)
        {
            return [];
        }
        var s = checker.getSymbolOfDeclaration(node);
        if (s == null)
        {
            return [];
        }
        return checker.getPropertiesOfType(checker.getTypeOfSymbol(s));
    }

    public Node TryJSTypeNodeToTypeNode(Node typeNode, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        typeNode = emitContext.ParseNode(typeNode);
        lock (checkerMu)
        {
            return nodeBuilder().TryJSTypeNodeToTypeNode(typeNode, enclosingDeclaration, flags, internalFlags, tracker);
        }
    }

    // IsThisPropertyAssignmentDeclarationRedundant reports whether a JS `this.<name> = ...` expando
    // assignment should be omitted from declaration emit because the member it would synthesize is
    // already provided by an `extends` base type. This mirrors the skip condition in the checker's
    // serializePropertySymbol: an inherited member is redundant when it is identical to the assigned
    // one (same readonly-ness, optionality and type). Inherited accessors and methods are always
    // treated as redundant here, since accessors merge oddly with value assignments (and run via the
    // accessor at runtime), and `this`-expando props carry the ReplaceableByMethod contract, so a
    // rebind such as `this.method = this.method.bind(this)` must not override the base method.
    //
    // Only `extends` base types are considered. Members coming from `implements` clauses are not
    // inherited, so the class must redeclare them, and they are always emitted.
    public bool IsThisPropertyAssignmentDeclarationRedundant(Node node)
    {
        if (node == null)
        {
            return false;
        }

        lock (checkerMu)
        {
            var s = checker.getSymbolOfDeclaration(node);
            if (s == null || s.Parent() == null)
            {
                return false;
            }
            var parentType = checker.getDeclaredTypeOfSymbol(s.Parent());
            if (parentType == null)
            {
                return false;
            }
            foreach (var @base in checker.getBaseTypes(parentType) ?? [])
            {
                var baseProp = checker.getPropertyOfType(@base, s.Name());
                if (baseProp == null)
                {
                    continue;
                }
                if ((baseProp.Flags() & (SymbolFlags.Accessor | SymbolFlags.Method | SymbolFlags.Function)) != 0)
                {
                    return true;
                }
                if (checker.isReadonlySymbol(baseProp) == checker.isReadonlySymbol(s) &&
                    (s.Flags() & SymbolFlags.Optional) == (baseProp.Flags() & SymbolFlags.Optional) &&
                    checker.isTypeIdenticalTo(checker.getTypeOfSymbol(s), checker.getTypeOfSymbol(baseProp)))
                {
                    return true;
                }
            }
            return false;
        }
    }
}

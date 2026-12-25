// Ported from TypeScript v7.1.2: tsc/internal/checker/services.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Collections;
using TsSharp.Core;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    public Symbol[] GetSymbolsInScope(Node location, SymbolFlags meaning)
    {
        return getSymbolsInScope(location, meaning);
    }

    internal Symbol[] getSymbolsInScope(Node location, SymbolFlags meaning)
    {
        if ((location.Flags & NodeFlags.InWithStatement) != 0)
        {
            // We cannot answer semantic questions within a with block, do not proceed any further
            return null;
        }

        var symbols = AstUtil.NewSymbolTable();
        var isStaticSymbol = false;

        // Copy the given symbol into symbol tables if the symbol has the given meaning
        // and it doesn't already exists in the symbol table.
        void copySymbol(Symbol symbol, SymbolFlags meaning)
        {
            if ((symbol.CombinedLocalAndExportSymbolFlags() & meaning) != 0)
            {
                var id = symbol.Name();
                // We will copy all symbol regardless of its reserved name because
                // symbolsToArray will check whether the key is a reserved name and
                // it will not copy symbol with reserved name to the array
                if (!symbols.Lookup(id).ok)
                {
                    symbols.Set(id, symbol);
                }
            }
        }

        void copySymbols(SymbolTable source, SymbolFlags meaning)
        {
            if (meaning != 0)
            {
                foreach (var (_, symbol) in source.All())
                {
                    copySymbol(symbol, meaning);
                }
            }
        }

        void copyLocallyVisibleExportSymbols(SymbolTable source, SymbolFlags meaning)
        {
            if (meaning != 0)
            {
                foreach (var (_, symbol) in source.All())
                {
                    // Similar condition as in `resolveNameHelper`
                    if (AstUtil.GetDeclarationOfKind(symbol, Kind.ExportSpecifier) == null &&
                        AstUtil.GetDeclarationOfKind(symbol, Kind.NamespaceExport) == null &&
                        symbol.Name() != AstUtil.InternalSymbolNameDefault)
                    {
                        copySymbol(symbol, meaning);
                    }
                }
            }
        }

        void populateSymbols()
        {
            Node lastLocation = null;
            while (location != null)
            {
                if (AstUtil.IsModuleDeclaration(location) &&
                    location.AsModuleDeclaration().Attributes != null &&
                    lastLocation == location.AsModuleDeclaration().Attributes)
                {
                    // Module declaration is not in scope inside its attributes.
                    lastLocation = location;
                    location = location.Parent;
                    continue;
                }

                if (canHaveLocals(location) && location.Locals() != null && !AstUtil.IsGlobalSourceFile(location))
                {
                    copySymbols(location.Locals(), meaning);
                }

                switch (location.Kind)
                {
                    case Kind.SourceFile:
                        if (!AstUtil.IsExternalModule(location.AsSourceFile()))
                        {
                            break;
                        }
                        goto case Kind.ModuleDeclaration;
                    case Kind.ModuleDeclaration:
                        copyLocallyVisibleExportSymbols(getSymbolOfDeclaration(location).Exports(), meaning & SymbolFlags.ModuleMember);
                        break;
                    case Kind.EnumDeclaration:
                        copySymbols(getSymbolOfDeclaration(location).Exports(), meaning & SymbolFlags.EnumMember);
                        break;
                    case Kind.ClassExpression:
                    {
                        var className = location.AsClassExpression().Name();
                        if (className != null)
                        {
                            copySymbol(location.Symbol(), meaning);
                        }
                        // this fall-through is necessary because we would like to handle
                        // type parameter inside class expression similar to how we handle it in classDeclaration and interface Declaration.
                        goto case Kind.ClassDeclaration;
                    }
                    case Kind.ClassDeclaration:
                    case Kind.InterfaceDeclaration:
                        // If we didn't come from static member of class or interface,
                        // add the type parameters into the symbol table
                        // (type parameters of classDeclaration/classExpression and interface are in member property of the symbol.
                        // Note: that the memberFlags come from previous iteration.
                        if (!isStaticSymbol)
                        {
                            copySymbols(getMembersOfSymbol(getSymbolOfDeclaration(location)), meaning & SymbolFlags.Type);
                        }
                        break;
                    case Kind.FunctionExpression:
                    {
                        var funcName = location.Name();
                        if (funcName != null)
                        {
                            copySymbol(location.Symbol(), meaning);
                        }
                        break;
                    }
                }

                if (introducesArgumentsExoticObject(location))
                {
                    copySymbol(argumentsSymbol, meaning);
                }

                isStaticSymbol = AstUtil.IsStatic(location);
                lastLocation = location;
                location = location.Parent;
            }

            copySymbols(globals, meaning);
        }

        populateSymbols();

        symbols.Delete(AstUtil.InternalSymbolNameThis); // Not a symbol, a keyword
        return symbolsToArray(symbols);
    }

    public Symbol[] GetExportsOfModule(Symbol symbol)
    {
        return symbolsToArray(getExportsOfModule(symbol));
    }

    public void ForEachExportAndPropertyOfModule(Symbol moduleSymbol, Action<Symbol, string> cb)
    {
        foreach (var (key, exportedSymbol) in getExportsOfModule(moduleSymbol).All())
        {
            if (!isReservedMemberName(key))
            {
                cb(exportedSymbol, key);
            }
        }

        var exportEquals = resolveExternalModuleSymbol(moduleSymbol, false /*dontResolveAlias*/);
        if (exportEquals == moduleSymbol)
        {
            return;
        }

        var typeOfSymbol = getTypeOfSymbol(exportEquals);
        if (!shouldTreatPropertiesOfExternalModuleAsExports(typeOfSymbol))
        {
            return;
        }

        // forEachPropertyOfType
        var reducedType = getReducedApparentType(typeOfSymbol);
        if ((reducedType.flags & TypeFlags.StructuredType) == 0)
        {
            return;
        }
        foreach (var (name, symbol) in resolveStructuredTypeMembers(reducedType).getMembers().All())
        {
            if (isNamedMember(symbol, name))
            {
                cb(symbol, name);
            }
        }
    }

    public bool IsOptionalParameter(Node node)
    {
        return isOptionalParameter(node);
    }

    public Type[] GetTypeArgumentsForResolvedSignature(Signature signature)
    {
        if (signature.mapper == null)
        {
            return null;
        }
        var target = signature.target ?? signature;
        return instantiateTypes(target.TypeParameters(), signature.mapper);
    }

    public bool IsValidPropertyAccess(Node node, string propertyName)
    {
        return isValidPropertyAccess(node, propertyName);
    }

    internal bool isValidPropertyAccess(Node node, string propertyName)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAccessExpression:
                return isValidPropertyAccessWithType(node, node.Expression().Kind == Kind.SuperKeyword, propertyName, getWidenedType(checkExpression(node.Expression())));
            case Kind.QualifiedName:
                return isValidPropertyAccessWithType(node, false /*isSuper*/, propertyName, getWidenedType(checkExpression(node.AsQualifiedName().Left)));
            case Kind.ImportType:
                return isValidPropertyAccessWithType(node, false /*isSuper*/, propertyName, getTypeFromTypeNode(node));
        }
        throw new InvalidOperationException("Unexpected node kind in isValidPropertyAccess: " + node.Kind.String());
    }

    internal bool isValidPropertyAccessWithType(Node node, bool isSuper, string propertyName, Type t)
    {
        // Short-circuiting for improved performance.
        if (IsTypeAny(t))
        {
            return true;
        }

        var prop = getPropertyOfType(t, propertyName);
        return prop != null && isPropertyAccessible(node, isSuper, false /*isWrite*/, t, prop);
    }

    // Checks if an existing property access is valid for completions purposes.
    // node: a property access-like node where we want to check if we can access a property.
    // This node does not need to be an access of the property we are checking.
    // e.g. in completions, this node will often be an incomplete property access node, as in `foo.`.
    // Besides providing a location (i.e. scope) used to check property accessibility, we use this node for
    // computing whether this is a `super` property access.
    // type: the type whose property we are checking.
    // property: the accessed property's symbol.
    public bool IsValidPropertyAccessForCompletions(Node node, Type t, Symbol property)
    {
        return isPropertyAccessible(
            node,
            node.Kind == Kind.PropertyAccessExpression && node.Expression().Kind == Kind.SuperKeyword,
            false /*isWrite*/,
            t,
            property);
        // Previously we validated the 'this' type of methods but this adversely affected performance. See #31377 for more context.
    }

    public Symbol[] GetAllPossiblePropertiesOfTypes(Type[] types)
    {
        var unionType = getUnionType(types);
        if ((unionType.flags & TypeFlags.Union) == 0)
        {
            return getAugmentedPropertiesOfType(unionType);
        }

        var props = AstUtil.NewSymbolTable();
        foreach (var memberType in types)
        {
            var augmentedProps = getAugmentedPropertiesOfType(memberType);
            foreach (var p in augmentedProps ?? [])
            {
                if (!props.Lookup(p.Name()).ok)
                {
                    var prop = createUnionOrIntersectionProperty(unionType, p.Name(), false /*skipObjectFunctionPropertyAugment*/);
                    // May be undefined if the property is private
                    if (prop != null)
                    {
                        props.Set(p.Name(), prop);
                    }
                }
            }
        }
        var result = new List<Symbol>(props.Values());
        return result.Count == 0 ? null : result.ToArray();
    }

    public bool IsUnknownSymbol(Symbol symbol)
    {
        return symbol == unknownSymbol;
    }

    public bool IsUndefinedSymbol(Symbol symbol)
    {
        return symbol == undefinedSymbol;
    }

    public bool IsArgumentsSymbol(Symbol symbol)
    {
        return symbol == argumentsSymbol;
    }

    // Originally from services.ts
    public Type GetNonOptionalType(Type t)
    {
        return removeOptionalTypeMarker(t);
    }

    public Type GetStringIndexType(Type t)
    {
        return getIndexTypeOfType(t, stringType);
    }

    public Type GetNumberIndexType(Type t)
    {
        return getIndexTypeOfType(t, numberType);
    }

    public Type GetElementTypeOfArrayType(Type t)
    {
        return getElementTypeOfArrayType(t);
    }

    public Signature[] GetCallSignatures(Type t)
    {
        return getSignaturesOfType(t, SignatureKind.Call);
    }

    public Signature[] GetConstructSignatures(Type t)
    {
        return getSignaturesOfType(t, SignatureKind.Construct);
    }

    public Symbol[] GetApparentProperties(Type t)
    {
        return getAugmentedPropertiesOfType(t);
    }

    internal Symbol[] getAugmentedPropertiesOfType(Type t)
    {
        t = getApparentType(t);
        var propsByName = createSymbolTable(getPropertiesOfType(t));
        Type functionType = null;
        if (len(getSignaturesOfType(t, SignatureKind.Call)) > 0)
        {
            functionType = globalCallableFunctionType;
        }
        else if (len(getSignaturesOfType(t, SignatureKind.Construct)) > 0)
        {
            functionType = globalNewableFunctionType;
        }

        if (propsByName == null)
        {
            propsByName = AstUtil.NewSymbolTable();
        }
        if (functionType != null)
        {
            foreach (var p in getPropertiesOfType(functionType) ?? [])
            {
                if (!propsByName.Lookup(p.Name()).ok)
                {
                    propsByName.Set(p.Name(), p);
                }
            }
        }
        return getNamedMembers(propsByName);
    }

    public Symbol TryGetMemberInModuleExportsAndProperties(string memberName, Symbol moduleSymbol)
    {
        var symbol = TryGetMemberInModuleExports(memberName, moduleSymbol);
        if (symbol != null)
        {
            return symbol;
        }

        var exportEquals = resolveExternalModuleSymbol(moduleSymbol, false /*dontResolveAlias*/);
        if (exportEquals == moduleSymbol)
        {
            return null;
        }

        var t = getTypeOfSymbol(exportEquals);
        if (shouldTreatPropertiesOfExternalModuleAsExports(t))
        {
            return getPropertyOfType(t, memberName);
        }
        return null;
    }

    public Symbol TryGetMemberInModuleExports(string memberName, Symbol moduleSymbol)
    {
        var symbolTable = getExportsOfModule(moduleSymbol);
        return symbolTable.Get(memberName);
    }

    internal bool shouldTreatPropertiesOfExternalModuleAsExports(Type resolvedExternalModuleType)
    {
        return (resolvedExternalModuleType.flags & TypeFlags.Primitive) == 0 ||
            (resolvedExternalModuleType.objectFlags & ObjectFlags.Class) != 0 ||
            // `isArrayOrTupleLikeType` is too expensive to use in this auto-imports hot path.
            isArrayType(resolvedExternalModuleType) ||
            isTupleType(resolvedExternalModuleType);
    }

    public Type GetContextualType(Node node, ContextFlags contextFlags)
    {
        if ((contextFlags & ContextFlags.IgnoreNodeInferences) != 0)
        {
            return runWithInferenceBlockedFromSourceNode(node, () => getContextualType(node, contextFlags));
        }
        return getContextualType(node, contextFlags);
    }

    internal T runWithInferenceBlockedFromSourceNode<T>(Node node, Func<T> fn)
    {
        var containingCall = AstUtil.FindAncestor(node, AstUtil.IsCallLikeExpression);
        if (containingCall != null)
        {
            var toMarkSkip = node;
            for (;;)
            {
                skipDirectInferenceNodes.Add(toMarkSkip);
                toMarkSkip = toMarkSkip.Parent;
                if (toMarkSkip == null || toMarkSkip == containingCall)
                {
                    break;
                }
            }
        }

        isInferencePartiallyBlocked = true;
        var result = runWithoutResolvedSignatureCaching(node, fn);
        isInferencePartiallyBlocked = false;

        skipDirectInferenceNodes.Clear();
        return result;
    }

    internal T runWithoutResolvedSignatureCaching<T>(Node node, Func<T> fn)
    {
        var ancestorNode = AstUtil.FindAncestor(node, AstUtil.IsCallLikeOrFunctionLikeExpression);
        if (ancestorNode != null)
        {
            // Go: maps keyed by link pointers, restored in map order; each link appears once, so order does not matter.
            // Here the keys are the node or symbol that the links belong to.
            var cachedResolvedSignatures = new Dictionary<Node, Signature>();
            var cachedTypes = new Dictionary<Symbol, Type>();
            while (ancestorNode != null)
            {
                ref var links = ref signatureLinks.Get(ancestorNode);
                cachedResolvedSignatures[ancestorNode] = links.resolvedSignature;
                links.resolvedSignature = null;
                if (AstUtil.IsFunctionExpressionOrArrowFunction(ancestorNode))
                {
                    var symbol = getSymbolOfDeclaration(ancestorNode);
                    ref var symbolLinks = ref valueSymbolLinks.Get(symbol);
                    var resolvedType = symbolLinks.resolvedType;
                    cachedTypes[symbol] = resolvedType;
                    symbolLinks.resolvedType = null;
                }
                ancestorNode = AstUtil.FindAncestor(ancestorNode.Parent, AstUtil.IsCallLikeOrFunctionLikeExpression);
            }
            var result = fn();
            foreach (var (callOrFunction, resolvedSignature) in cachedResolvedSignatures)
            {
                signatureLinks.Get(callOrFunction).resolvedSignature = resolvedSignature;
            }
            foreach (var (symbol, resolvedType) in cachedTypes)
            {
                valueSymbolLinks.Get(symbol).resolvedType = resolvedType;
            }
            return result;
        }
        return fn();
    }

    public Symbol SkipAlias(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            return GetAliasedSymbol(symbol);
        }
        return symbol;
    }

    public Symbol[] GetRootSymbols(Symbol symbol)
    {
        var roots = getImmediateRootSymbols(symbol);
        if (len(roots) == 0)
        {
            return [symbol];
        }
        List<Symbol> result = null;
        foreach (var root in roots)
        {
            (result ??= new()).AddRange(GetRootSymbols(root));
        }
        return result?.ToArray();
    }

    public Symbol GetMappedTypeSymbolOfProperty(Symbol symbol)
    {
        if (valueSymbolLinks.TryGet(symbol, out var valueLinks))
        {
            return valueLinks.getContainingType().symbol;
        }
        return null;
    }

    internal Symbol[] getImmediateRootSymbols(Symbol symbol)
    {
        if ((symbol.CheckFlags() & CheckFlags.Synthetic) != 0)
        {
            return CoreUtil.MapNonNil(
                valueSymbolLinks.Get(symbol).getContainingType().Types(),
                t => getPropertyOfType(t, symbol.Name()))?.ToArray();
        }
        if ((symbol.Flags() & SymbolFlags.Transient) != 0)
        {
            if (spreadLinks.Has(symbol))
            {
                var leftSpread = spreadLinks.Get(symbol).leftSpread;
                var rightSpread = spreadLinks.Get(symbol).rightSpread;
                if (leftSpread != null)
                {
                    return [leftSpread, rightSpread];
                }
            }
            if (mappedSymbolLinks.Has(symbol))
            {
                var syntheticOrigin = mappedSymbolLinks.Get(symbol).syntheticOrigin;
                if (syntheticOrigin != null)
                {
                    return [syntheticOrigin];
                }
            }
            var target = tryGetTarget(symbol);
            if (target != null)
            {
                return [target];
            }
        }
        return null;
    }

    internal Symbol tryGetTarget(Symbol symbol)
    {
        Symbol target = null;
        var next = symbol;
        for (;;)
        {
            if (valueSymbolLinks.Has(next))
            {
                next = valueSymbolLinks.Get(next).target;
            }
            else if (exportTypeLinks.Has(next))
            {
                next = exportTypeLinks.Get(next).target;
            }
            else
            {
                next = null;
            }
            if (next == null)
            {
                break;
            }
            target = next;
        }
        return target;
    }

    public Symbol GetExportSymbolOfSymbol(Symbol symbol)
    {
        return getMergedSymbol(symbol.ExportSymbol() != null ? symbol.ExportSymbol() : symbol);
    }

    public Symbol GetExportSpecifierLocalTargetSymbol(Node node)
    {
        // node should be ExportSpecifier | Identifier
        switch (node.Kind)
        {
            case Kind.ExportSpecifier:
            {
                if (node.Parent.Parent.ModuleSpecifier() != null)
                {
                    return getExternalModuleMember(node.Parent.Parent, node, false /*dontResolveAlias*/);
                }
                var name = node.PropertyNameOrName();
                if (name.Kind == Kind.StringLiteral)
                {
                    // Skip for invalid syntax like this: export { "x" }
                    return null;
                }
                return resolveEntityName(name, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias, true /*ignoreErrors*/, false, null);
            }
            case Kind.Identifier:
                return resolveEntityName(node, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias, true /*ignoreErrors*/, false, null);
        }
        throw new InvalidOperationException("Unhandled case in getExportSpecifierLocalTargetSymbol, node should be ExportSpecifier | Identifier");
    }

    public Symbol GetShorthandAssignmentValueSymbol(Node location)
    {
        if (location != null && location.Kind == Kind.ShorthandPropertyAssignment)
        {
            return resolveEntityName(location.Name(), SymbolFlags.Value | SymbolFlags.Alias, true /*ignoreErrors*/, false, null);
        }
        return null;
    }

    /**
    * Get symbols that represent parameter-property-declaration as parameter and as property declaration
    * @param parameter a parameterDeclaration node
    * @param parameterName a name of the parameter to get the symbols for.
    * @return a tuple of two symbols
     */
    public (Symbol, Symbol) GetSymbolsOfParameterPropertyDeclaration(Node parameter, string parameterName)
    {
        var constructorDeclaration = parameter.Parent;
        var classDeclaration = parameter.Parent.Parent;

        var parameterSymbol = getSymbol(constructorDeclaration.Locals(), parameterName, SymbolFlags.Value);
        var propertySymbol = getSymbol(getMembersOfSymbol(classDeclaration.Symbol()), parameterName, SymbolFlags.Value);

        if (parameterSymbol != null && propertySymbol != null)
        {
            return (parameterSymbol, propertySymbol);
        }

        throw new InvalidOperationException("There should exist two symbols, one as property declaration and one as parameter declaration");
    }

    // IsDeclarationUsed checks if an import declaration identifier is used in the source file.
    // This is primarily used for organizing imports to determine which imports can be removed.
    public bool IsDeclarationUsed(SourceFile sourceFile, Identifier identifier, bool jsxElementsPresent, bool jsxModeNeedsExplicitImport)
    {
        if (jsxElementsPresent && jsxModeNeedsExplicitImport)
        {
            var jsxNamespace = getJsxNamespace(sourceFile.AsNode());
            var jsxFragmentFactory = GetJsxFragmentFactory(sourceFile.AsNode());
            var identifierText = identifier.Text;
            if (identifierText == jsxNamespace)
            {
                return true;
            }
            if (jsxFragmentFactory != "" && identifierText == jsxFragmentFactory)
            {
                return true;
            }
        }

        var symbol = GetSymbolAtLocation(identifier.AsNode());
        if (symbol == null)
        {
            return true;
        }

        return IsSymbolReferencedInFile(sourceFile, identifier, symbol);
    }

    // IsSymbolReferencedInFile checks if a symbol is referenced in the source file (besides its definition).
    // This is used as a quick check for whether a symbol is used at all in a file.
    public bool IsSymbolReferencedInFile(SourceFile sourceFile, Identifier definition, Symbol symbol)
    {
        var identifierText = definition.Text;
        foreach (var token in AstNavUtil.GetPossibleSymbolReferenceNodes(sourceFile, identifierText, sourceFile.AsNode()) ?? [])
        {
            if (!AstUtil.IsIdentifier(token))
            {
                continue;
            }
            var id = token.AsIdentifier();
            if (id == definition || id.Text != identifierText)
            {
                continue;
            }
            var refSymbol = GetSymbolAtLocation(token);
            if (refSymbol == symbol)
            {
                return true;
            }
            if (token.Parent != null && token.Parent.Kind == Kind.ShorthandPropertyAssignment)
            {
                var shorthandSymbol = GetShorthandAssignmentValueSymbol(token.Parent);
                if (shorthandSymbol == symbol)
                {
                    return true;
                }
            }
            if (token.Parent != null && AstUtil.IsExportSpecifier(token.Parent))
            {
                var localSymbol = getLocalSymbolForExportSpecifier(token.AsIdentifier(), refSymbol, token.Parent.AsExportSpecifier());
                if (localSymbol == symbol)
                {
                    return true;
                }
            }
        }
        return false;
    }

    // GetReferencesToSymbolInFile returns all identifier nodes in the file that reference the given symbol.
    public Node[] GetReferencesToSymbolInFile(SourceFile sourceFile, Symbol symbol)
    {
        var identifierText = symbol.Name();
        List<Node> result = null;
        foreach (var token in AstNavUtil.GetPossibleSymbolReferenceNodes(sourceFile, identifierText, sourceFile.AsNode()) ?? [])
        {
            if (!AstUtil.IsIdentifier(token))
            {
                continue;
            }
            var id = token.AsIdentifier();
            if (id.Text != identifierText)
            {
                continue;
            }
            var refSymbol = GetSymbolAtLocation(token);
            if (refSymbol == symbol)
            {
                (result ??= new()).Add(token);
                continue;
            }
            if (token.Parent != null && token.Parent.Kind == Kind.ShorthandPropertyAssignment)
            {
                var shorthandSymbol = GetShorthandAssignmentValueSymbol(token.Parent);
                if (shorthandSymbol == symbol)
                {
                    (result ??= new()).Add(token);
                    continue;
                }
            }
            if (token.Parent != null && AstUtil.IsExportSpecifier(token.Parent))
            {
                var localSymbol = getLocalSymbolForExportSpecifier(token.AsIdentifier(), refSymbol, token.Parent.AsExportSpecifier());
                if (localSymbol == symbol)
                {
                    (result ??= new()).Add(token);
                    continue;
                }
            }
        }
        return result?.ToArray();
    }

    internal Symbol getLocalSymbolForExportSpecifier(Identifier referenceLocation, Symbol referenceSymbol, ExportSpecifier exportSpecifier)
    {
        if (isExportSpecifierAlias(referenceLocation, exportSpecifier))
        {
            var symbol = GetExportSpecifierLocalTargetSymbol(exportSpecifier.AsNode());
            if (symbol != null)
            {
                return symbol;
            }
        }
        return referenceSymbol;
    }

    public Type GetTypeArgumentConstraint(Node node)
    {
        if (!AstUtil.IsTypeNode(node))
        {
            return null;
        }
        return getTypeArgumentConstraint(node);
    }

    // getUninstantiatedSignatures gets generic signatures from the function's/constructor's type.
    internal Signature[] getUninstantiatedSignatures(Node node)
    {
        switch (node.Kind)
        {
            case Kind.CallExpression:
            case Kind.Decorator:
                return getSignaturesOfType(getTypeOfExpression(node.Expression()), SignatureKind.Call);
            case Kind.NewExpression:
                return getSignaturesOfType(getTypeOfExpression(node.Expression()), SignatureKind.Construct);
            case Kind.JsxSelfClosingElement:
            case Kind.JsxOpeningElement:
                if (isJsxIntrinsicTagName(node.TagName()))
                {
                    return null;
                }
                return getSignaturesOfType(getTypeOfExpression(node.TagName()), SignatureKind.Call);
            case Kind.TaggedTemplateExpression:
                return getSignaturesOfType(getTypeOfExpression(node.AsTaggedTemplateExpression().Tag), SignatureKind.Call);
            case Kind.BinaryExpression:
            case Kind.JsxOpeningFragment:
                return null;
        }
        return null;
    }

    internal Type getTypeParameterConstraintForPositionAcrossSignatures(Signature[] signatures, int position)
    {
        List<Type> relevantConstraints = null;
        foreach (var signature in signatures ?? [])
        {
            if (position >= len(signature.TypeParameters()))
            {
                continue;
            }
            var relevantTypeParameter = signature.TypeParameters()[position];
            var relevantConstraint = getConstraintOfTypeParameter(relevantTypeParameter);
            if (relevantConstraint != null)
            {
                (relevantConstraints ??= new()).Add(relevantConstraint);
            }
        }
        return getUnionType(relevantConstraints?.ToArray());
    }

    internal Type getTypeArgumentConstraint(Node node)
    {
        var typeArgumentPosition = -1;
        if (AstUtil.HasTypeArguments(node.Parent))
        {
            var typeArgs = node.Parent.TypeArguments();
            for (var i = 0; i < len(typeArgs); i++)
            {
                if (typeArgs[i] == node)
                {
                    typeArgumentPosition = i;
                    break;
                }
            }
        }

        if (typeArgumentPosition >= 0)
        {
            // The node could be a type argument of a call, a `new` expression, a decorator, an
            // instantiation expression, or a generic type instantiation.

            if (AstUtil.IsCallLikeExpression(node.Parent))
            {
                return getTypeParameterConstraintForPositionAcrossSignatures(
                    getUninstantiatedSignatures(node.Parent),
                    typeArgumentPosition);
            }

            if (AstUtil.IsDecorator(node.Parent.Parent))
            {
                return getTypeParameterConstraintForPositionAcrossSignatures(
                    getUninstantiatedSignatures(node.Parent.Parent),
                    typeArgumentPosition);
            }

            if (AstUtil.IsExpressionWithTypeArguments(node.Parent) && AstUtil.IsExpressionStatement(node.Parent.Parent))
            {
                var uninstantiatedType = checkExpression(node.Parent.Expression());

                var callConstraint = getTypeParameterConstraintForPositionAcrossSignatures(
                    getSignaturesOfType(uninstantiatedType, SignatureKind.Call),
                    typeArgumentPosition);
                var constructConstraint = getTypeParameterConstraintForPositionAcrossSignatures(
                    getSignaturesOfType(uninstantiatedType, SignatureKind.Construct),
                    typeArgumentPosition);

                // An instantiation expression instantiates both call and construct signatures, so
                // if both exist type arguments must be assignable to both constraints.
                if ((constructConstraint.flags & TypeFlags.Never) != 0)
                {
                    return callConstraint;
                }
                if ((callConstraint.flags & TypeFlags.Never) != 0)
                {
                    return constructConstraint;
                }
                return getIntersectionType([callConstraint, constructConstraint]);
            }

            if (AstUtil.IsTypeReferenceType(node.Parent))
            {
                var typeParameters = getTypeParametersForTypeReferenceOrImport(node.Parent);
                if (len(typeParameters) == 0)
                {
                    return null;
                }
                if (typeArgumentPosition >= typeParameters.Length)
                {
                    return null;
                }
                var relevantTypeParameter = typeParameters[typeArgumentPosition];
                var constraint = getConstraintOfTypeParameter(relevantTypeParameter);
                if (constraint != null)
                {
                    return instantiateType(
                        constraint,
                        newTypeMapper(typeParameters, getEffectiveTypeArguments(node.Parent, typeParameters)));
                }
            }
        }
        return null;
    }

    public bool IsTypeInvalidDueToUnionDiscriminant(Type contextualType, Node obj)
    {
        var properties = obj.Properties();
        return CoreUtil.Some(properties, property =>
        {
            Type nameType = null;
            var propertyName = property.Name();
            if (propertyName != null)
            {
                if (AstUtil.IsJsxNamespacedName(propertyName))
                {
                    nameType = getStringLiteralType(propertyName.Text());
                }
                else
                {
                    nameType = getLiteralTypeFromPropertyName(propertyName);
                }
            }
            var name = "";
            if (nameType != null && isTypeUsableAsPropertyName(nameType))
            {
                name = getPropertyNameFromType(nameType);
            }
            Type expected = null;
            if (name != "")
            {
                expected = getTypeOfPropertyOfType(contextualType, name);
            }
            return expected != null && isLiteralType(expected) && !isTypeAssignableTo(getTypeOfNode(property), expected);
        });
    }

    // Unlike `getExportsOfModule`, this includes properties of an `export =` value.
    public Symbol[] GetExportsAndPropertiesOfModule(Symbol moduleSymbol)
    {
        var exports = getExportsOfModuleAsArray(moduleSymbol);
        var exportEquals = resolveExternalModuleSymbol(moduleSymbol, false /*dontResolveAlias*/);
        if (exportEquals != moduleSymbol)
        {
            var t = getTypeOfSymbol(exportEquals);
            if (shouldTreatPropertiesOfExternalModuleAsExports(t))
            {
                exports = CoreUtil.Concatenate(exports, getPropertiesOfType(t));
            }
        }
        return exports;
    }

    internal Symbol[] getExportsOfModuleAsArray(Symbol moduleSymbol)
    {
        return symbolsToArray(getExportsOfModule(moduleSymbol));
    }

    // Returns all the properties of the Jsx.IntrinsicElements interface.
    public Symbol[] GetJsxIntrinsicTagNamesAt(Node location)
    {
        var intrinsics = getJsxType(JsxNames.IntrinsicElements, location);
        if (intrinsics == null)
        {
            return null;
        }
        return GetPropertiesOfType(intrinsics);
    }

    public Type GetContextualTypeForJsxAttribute(Node attribute)
    {
        return getContextualTypeForJsxAttribute(attribute, ContextFlags.None);
    }

    public object GetConstantValue(Node node)
    {
        if (node.Kind == Kind.EnumMember)
        {
            return getEnumMemberValue(node).Value;
        }

        if (symbolNodeLinks.Get(node).resolvedSymbol == null)
        {
            checkExpressionCached(node); // ensure cached resolved symbol is set
        }
        var symbol = symbolNodeLinks.Get(node).resolvedSymbol;
        if (symbol == null && AstUtil.IsEntityNameExpression(node))
        {
            symbol = resolveEntityName(
                node,
                SymbolFlags.Value,
                true /*ignoreErrors*/,
                false /*dontResolveAlias*/,
                null /*location*/);
        }
        if (symbol != null && (symbol.Flags() & SymbolFlags.EnumMember) != 0)
        {
            // inline property\index accesses only for const enums
            var member = symbol.ValueDeclaration();
            if (AstUtil.IsEnumConst(member.Parent))
            {
                return getEnumMemberValue(member).Value;
            }
        }

        return null;
    }

    internal (Signature, Signature[]) getResolvedSignatureWorker(Node node, CheckMode checkMode, int argumentCount)
    {
        apparentArgumentCount = new StrongBox<int>(argumentCount);
        var candidatesOutArray = new List<Signature>();
        Signature res = null;
        if (node != null && AstUtil.IsParseTreeNode(node))
        {
            res = getResolvedSignature(node, candidatesOutArray, checkMode);
        }
        apparentArgumentCount = null;
        return (res, candidatesOutArray.ToArray());
    }

    public Signature[] GetCandidateSignaturesForStringLiteralCompletions(Node call, Node editingArgument)
    {
        // first, get candidates when inference is blocked from the source node.
        var candidates = runWithInferenceBlockedFromSourceNode(editingArgument, () =>
        {
            var (_, blockedInferenceCandidates) = getResolvedSignatureWorker(call, CheckMode.Normal, 0);
            return blockedInferenceCandidates;
        });
        var candidatesSet = new HashSet<Signature>(candidates ?? []);

        // next, get candidates where the source node is considered for inference.
        var otherCandidates = runWithoutResolvedSignatureCaching(editingArgument, () =>
        {
            var (_, inferenceCandidates) = getResolvedSignatureWorker(call, CheckMode.Normal, 0);
            return inferenceCandidates;
        });

        var result = new List<Signature>(candidates ?? []);
        foreach (var candidate in otherCandidates ?? [])
        {
            if (candidatesSet.Contains(candidate))
            {
                continue;
            }
            result.Add(candidate);
        }

        return result.ToArray();
    }

    // GetTypeAtPosition returns the type of a parameter at a given index in a signature.
    public Type GetTypeAtPosition(Signature s, int pos)
    {
        return getTypeAtPosition(s, pos);
    }

    public Type GetTypeParameterAtPosition(Signature s, int pos)
    {
        var t = getTypeAtPosition(s, pos);
        if (t.IsIndex() && isThisTypeParameter(t.AsIndexType().target))
        {
            var constraint = getBaseConstraintOfType(t.AsIndexType().target);
            if (constraint != null)
            {
                return getIndexType(constraint);
            }
        }
        return t;
    }

    // GetContextualTypeForArrayLiteralAtPosition returns the contextual type for an element at the given position
    // in an array with the given contextual type.
    public Type GetContextualTypeForArrayLiteralAtPosition(Type contextualArrayType, Node arrayLiteral, int position)
    {
        if (contextualArrayType == null)
        {
            return null;
        }
        int firstSpreadIndex = -1, lastSpreadIndex = -1;
        var elementIndex = 0;
        var elements = arrayLiteral.Elements();
        for (var i = 0; i < len(elements); i++)
        {
            var elem = elements[i];
            if (elem.Pos() < position)
            {
                elementIndex++;
            }
            if (AstUtil.IsSpreadElement(elem))
            {
                if (firstSpreadIndex == -1)
                {
                    firstSpreadIndex = i;
                }
                lastSpreadIndex = i;
            }
        }
        // The array may be incomplete, so we don't know its final length.
        return getContextualTypeForElementExpression(
            contextualArrayType,
            elementIndex,
            -1 /*length*/,
            firstSpreadIndex,
            lastSpreadIndex);
    }

    public Type GetFirstTypeArgumentFromKnownType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Reference) != 0 && t.symbol != null && isKnownGenericTypeName(t.symbol.Name()))
        {
            var symbol = getGlobalSymbol(t.symbol.Name(), SymbolFlags.Type, null);
            if (symbol != null && symbol == t.Target().symbol)
            {
                return CoreUtil.FirstOrNil(getTypeArguments(t));
            }
        }
        if (t.alias != null && isKnownGenericTypeName(t.alias.symbol.Name()))
        {
            var symbol = getGlobalSymbol(t.alias.symbol.Name(), SymbolFlags.Type, null);
            if (symbol != null && symbol == t.alias.symbol)
            {
                return CoreUtil.FirstOrNil(t.alias.typeArguments);
            }
        }
        return null;
    }

    // Gets all symbols for one property. Does not get symbols for every property.
    public Symbol[] GetPropertySymbolsFromContextualType(Node node, Type contextualType, bool unionSymbolOk)
    {
        var name = AstUtil.GetTextOfPropertyName(node.Name());
        if (name == "")
        {
            return null;
        }
        if ((contextualType.flags & TypeFlags.Union) == 0)
        {
            var symbol = getPropertyOfType(contextualType, name);
            if (symbol != null)
            {
                return [symbol];
            }
            return null;
        }
        var filteredTypes = contextualType.Types();
        if (AstUtil.IsObjectLiteralExpression(node.Parent) || AstUtil.IsJsxAttributes(node.Parent))
        {
            filteredTypes = CoreUtil.Filter(filteredTypes, t => !IsTypeInvalidDueToUnionDiscriminant(t, node.Parent));
        }
        var discriminatedPropertySymbols = CoreUtil.MapNonNil(filteredTypes, t => getPropertyOfType(t, name))?.ToArray();
        if (unionSymbolOk && (len(discriminatedPropertySymbols) == 0 || len(discriminatedPropertySymbols) == len(contextualType.Types())))
        {
            var symbol = getPropertyOfType(contextualType, name);
            if (symbol != null)
            {
                return [symbol];
            }
        }
        if (len(filteredTypes) == 0 && len(discriminatedPropertySymbols) == 0)
        {
            // Bad discriminant -- do again without discriminating
            return CoreUtil.MapNonNil(contextualType.Types(), t => getPropertyOfType(t, name))?.ToArray();
        }
        // by eliminating duplicates we might even end up with a single symbol
        // that helps with displaying better quick infos on properties of union types
        return CoreUtil.Deduplicate(discriminatedPropertySymbols);
    }

    // Gets the property symbol corresponding to the property in destructuring assignment
    // 'property1' from
    //
    //	for ( { property1: a } of elems) {
    //	}
    //
    // 'property1' at location 'a' from:
    //
    //	[a] = [ property1, property2 ]
    public Symbol GetPropertySymbolOfDestructuringAssignment(Node location)
    {
        if (AstUtil.IsArrayLiteralOrObjectLiteralDestructuringPattern(location.Parent.Parent))
        {
            // Get the type of the object or array literal and then look for property of given name in the type
            var typeOfObjectLiteral = getTypeOfAssignmentPattern(location.Parent.Parent);
            if (typeOfObjectLiteral != null)
            {
                return getPropertyOfType(typeOfObjectLiteral, location.Text());
            }
        }
        return null;
    }

    // Gets the type of object literal or array literal of destructuring assignment.
    // { a } from
    //
    //	for ( { a } of elems) {
    //	}
    //
    // [ a ] from
    //
    //	[a] = [ some array ...]
    public Type GetTypeOfAssignmentPattern(Node expr)
    {
        return getTypeOfAssignmentPattern(expr);
    }

    internal Type getTypeOfAssignmentPattern(Node expr)
    {
        // If this is from "for of"
        //     for ( { a } of elems) {
        //     }
        if (AstUtil.IsForOfStatement(expr.Parent))
        {
            var iteratedType = checkRightHandSideOfForOf(expr.Parent);
            return checkDestructuringAssignment(expr, iteratedType ?? errorType, CheckMode.Normal, false);
        }
        // If this is from "for" initializer
        //     for ({a } = elems[0];.....) { }
        if (AstUtil.IsBinaryExpression(expr.Parent))
        {
            var iteratedType = getTypeOfExpression(expr.Parent.AsBinaryExpression().Right);
            return checkDestructuringAssignment(expr, iteratedType ?? errorType, CheckMode.Normal, false);
        }
        // If this is from nested object binding pattern
        //     for ({ skills: { primary, secondary } } = multiRobot, i = 0; i < 1; i++) {
        if (AstUtil.IsPropertyAssignment(expr.Parent))
        {
            var objectNode = expr.Parent.Parent;
            var typeOfParentObjectLiteral = getTypeOfAssignmentPattern(objectNode) ?? errorType;
            var propertyIndex = Array.IndexOf(objectNode.Properties(), expr.Parent);
            return checkObjectLiteralDestructuringPropertyAssignment(objectNode, typeOfParentObjectLiteral, propertyIndex, null, false);
        }
        // Array literal assignment - array destructuring pattern
        var node = expr.Parent;
        //    [{ property1: p1, property2 }] = elems;
        var typeOfArrayLiteral = getTypeOfAssignmentPattern(node) ?? errorType;
        var elementType = checkIteratedTypeOrElementType(IterationUse.Destructuring, typeOfArrayLiteral, undefinedType, expr.Parent) ?? errorType;
        return checkArrayLiteralDestructuringElementAssignment(node, typeOfArrayLiteral, Array.IndexOf(node.Elements(), expr), elementType, CheckMode.Normal);
    }

    public Signature GetSignatureFromDeclaration(Node node)
    {
        return getSignatureFromDeclaration(node);
    }

    // IsLibSymbolForHoverVerbosity returns true if a symbol is declared in a lib file.
    public bool IsLibSymbolForHoverVerbosity(Symbol symbol)
    {
        if (symbol == null)
        {
            return false;
        }
        foreach (var decl in symbol.Declarations() ?? [])
        {
            var sf = AstUtil.GetSourceFileOfNode(decl);
            if (sf != null && program.IsSourceFileDefaultLibrary(sf.PathKey()))
            {
                return true;
            }
        }
        return false;
    }

    // IsLibTypeForHoverVerbosity returns true if a type is declared in a lib file.
    // Don't expand types like Array or Promise, instead treating them as opaque.
    public bool IsLibTypeForHoverVerbosity(Type t)
    {
        Symbol symbol;
        if ((t.objectFlags & ObjectFlags.Reference) != 0)
        {
            symbol = t.Target().Symbol();
        }
        else
        {
            symbol = t.Symbol();
        }
        if (IsLibSymbolForHoverVerbosity(symbol))
        {
            return true;
        }
        return isTupleType(t);
    }
}

public static partial class CheckerUtil
{
    public static (Signature, Signature[]) GetResolvedSignatureForSignatureHelp(Node node, int argumentCount, Checker c)
    {
        var res = c.runWithoutResolvedSignatureCaching(node, () =>
        {
            var (signature, candidates) = c.getResolvedSignatureWorker(node, CheckMode.IsForSignatureHelp, argumentCount);
            return (signature, candidates);
        });
        return (res.signature, res.candidates);
    }

    internal static bool isExportSpecifierAlias(Identifier referenceLocation, ExportSpecifier exportSpecifier)
    {
        Debug.Assert(exportSpecifier.PropertyName == referenceLocation.AsNode() || exportSpecifier.Name() == referenceLocation.AsNode(), "referenceLocation is not export specifier name or property name");
        var propertyName = exportSpecifier.PropertyName;
        if (propertyName != null)
        {
            // Given `export { foo as bar } [from "someModule"]`: It's an alias at `foo`, but at `bar` it's a new symbol.
            return propertyName == referenceLocation.AsNode();
        }
        else
        {
            // `export { foo } from "foo"` is a re-export.
            // `export { foo };` is not a re-export, it creates an alias for the local variable `foo`.
            return exportSpecifier.Parent.Parent.ModuleSpecifier() == null;
        }
    }

    internal static bool isKnownGenericTypeName(string name)
    {
        return knownGenericTypeNames.Contains(name);
    }
}

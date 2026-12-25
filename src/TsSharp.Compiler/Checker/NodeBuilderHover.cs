// Ported from TypeScript v7.1.2: tsc/internal/checker/nodebuilder_hover.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // isExpanding returns whether the node builder context is operating in hover-expansion mode.
    internal static bool isExpanding(NodeBuilderContext ctx)
    {
        return ctx.maxExpansionDepth != -1;
    }

    // typeElementsToClassElements converts TypeElement nodes (PropertySignature, MethodSignature)
    // to their ClassElement equivalents (PropertyDeclaration, MethodDeclaration) so they can be
    // used as members of a ClassDeclaration. Nodes that are already ClassElements pass through unchanged.
    internal static Node[] typeElementsToClassElements(NodeFactory f, Node[] members)
    {
        for (var i = 0; i < len(members); i++)
        {
            var m = members[i];
            switch (m.Kind)
            {
                case Kind.PropertySignature:
                {
                    var ps = m.AsPropertySignatureDeclaration();
                    members[i] = f.NewPropertyDeclaration(m.Modifiers(), ps.Name(), ps.QuestionToken(), ps.Type, null);
                    break;
                }
                case Kind.MethodSignature:
                {
                    var ms = m.AsMethodSignatureDeclaration();
                    members[i] = f.NewMethodDeclaration(m.Modifiers(), null, ms.Name(), ms.QuestionToken(), ms.TypeParameters, ms.Parameters, ms.Type, null, null);
                    break;
                }
            }
        }
        return members;
    }

    internal static bool isHashPrivate(Symbol s)
    {
        return s.ValueDeclaration() != null && s.ValueDeclaration().Name() != null && AstUtil.IsPrivateIdentifier(s.ValueDeclaration().Name());
    }
}

public sealed partial class NodeBuilderImpl
{
    // expandSymbolForHover produces declaration nodes (class, interface, enum, module) for a symbol
    // for expandable hover. This is a focused alternative to the full symbolTableToDeclarationStatements
    // machinery used by declaration emit — it directly builds the declaration nodes hover needs
    // without the declaration-emit scaffolding (deferred privates, symbol name remapping, export
    // modifier computation, alias resolution, visited symbols tracking).
    internal Node[] expandSymbolForHover(Symbol symbol)
    {
        List<Node> results = null;
        if ((symbol.Flags() & SymbolFlags.Enum) != 0)
        {
            var node = expandEnumDecl(symbol);
            if (node != null)
            {
                (results ??= new()).Add(node);
            }
        }
        if ((symbol.Flags() & SymbolFlags.Class) != 0)
        {
            var node = expandClassDecl(symbol);
            if (node != null)
            {
                (results ??= new()).Add(node);
            }
        }
        // Module/namespace before interface (matching Strada ordering for merged declarations)
        if ((symbol.Flags() & (SymbolFlags.ValueModule | SymbolFlags.NamespaceModule)) != 0)
        {
            var node = expandModuleDecl(symbol);
            if (node != null)
            {
                (results ??= new()).Add(node);
            }
        }
        if ((symbol.Flags() & SymbolFlags.Interface) != 0 && (symbol.Flags() & SymbolFlags.Class) == 0)
        {
            var node = expandInterfaceDecl(symbol);
            if (node != null)
            {
                (results ??= new()).Add(node);
            }
        }
        return results?.ToArray();
    }

    // expandEnumDecl produces an EnumDeclaration node with all members.
    internal Node expandEnumDecl(Symbol symbol)
    {
        var name = AstUtil.SymbolName(symbol);
        ctx.approximateLength += 9 + name.Length; // UTF16: Go adds the UTF-8 length
        var memberProps = CoreUtil.Filter(ch.getPropertiesOfType(ch.getTypeOfSymbol(symbol)), p => (p.Flags() & SymbolFlags.EnumMember) != 0);
        List<Node> members = null;
        for (var i = 0; i < len(memberProps); i++)
        {
            var p = memberProps[i];
            if (checkTruncationLengthIfExpanding() && i + 3 < len(memberProps) - 1)
            {
                ctx.expansionTruncated = true;
                (members ??= new()).Add(f.NewEnumMember(f.NewStringLiteral(" ... " + (len(memberProps) - i - 1) + " more ... ", 0), null));
                var last = memberProps[memberProps.Length - 1];
                members.Add(f.NewEnumMember(f.NewIdentifier(last.Name()), enumMemberInitializer(last)));
                break;
            }
            var memberDecl = CoreUtil.Find(p.Declarations(), AstUtil.IsEnumMember);
            Node initializer;
            if (memberDecl != null && memberDecl.AsEnumMember().Initializer != null)
            {
                initializer = f.DeepCloneNode(memberDecl.AsEnumMember().Initializer);
            }
            else
            {
                initializer = enumMemberInitializer(p);
            }
            ctx.approximateLength += 4 + p.Name().Length;
            if (initializer != null)
            {
                ctx.approximateLength += 5; // " = " + value estimate
            }
            (members ??= new()).Add(f.NewEnumMember(f.NewIdentifier(p.Name()), initializer));
        }

        var constModifier = ModifierFlags.None;
        if (isConstEnumSymbol(symbol))
        {
            constModifier = ModifierFlags.Const;
        }
        ModifierList mods = null;
        if (constModifier != 0)
        {
            mods = f.NewModifierList(AstUtil.CreateModifiersFromModifierFlags(constModifier, f.NewModifier));
        }
        return f.NewEnumDeclaration(mods, f.NewIdentifier(name), f.NewNodeList(members?.ToArray()));
    }

    internal Node enumMemberInitializer(Symbol p)
    {
        var memberDecl = CoreUtil.Find(p.Declarations(), AstUtil.IsEnumMember);
        if (memberDecl == null)
        {
            return null;
        }
        var val = ch.GetConstantValue(memberDecl);
        if (val == null)
        {
            return null;
        }
        switch (val)
        {
            case string v:
                return f.NewStringLiteral(v, 0);
            case Number v:
                return f.NewNumericLiteral(v.String(), 0);
        }
        return null;
    }

    // expandClassDecl produces a ClassDeclaration node with heritage clauses and members.
    internal Node expandClassDecl(Symbol symbol)
    {
        var name = AstUtil.SymbolName(symbol);
        ctx.approximateLength += 9 + name.Length;

        var classLikeDeclarations = CoreUtil.Filter(symbol.Declarations(), AstUtil.IsClassLike);
        var originalDecl = CoreUtil.FirstOrNil(classLikeDeclarations);
        var oldEnclosing = ctx.enclosingDeclaration;
        if (originalDecl != null)
        {
            ctx.enclosingDeclaration = originalDecl;
        }
        try
        {
            var localParams = ch.getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol);
            var typeParamDecls = CoreUtil.Map(localParams, p => typeParameterToDeclaration(p));

            var declaredType = ch.getDeclaredTypeOfClassOrInterface(symbol);
            var classType = ch.getTypeWithThisArgument(declaredType, null, false);
            var baseTypes = ch.getBaseTypes(ch.getTargetType(classType));
            var staticType = ch.getTypeOfSymbol(symbol);
            var isClass = staticType.symbol != null && staticType.symbol.ValueDeclaration() != null && AstUtil.IsClassLike(staticType.symbol.ValueDeclaration());
            Type staticBaseType;
            if (isClass)
            {
                staticBaseType = ch.getBaseConstructorTypeOfClass(declaredType);
            }
            else
            {
                staticBaseType = ch.anyType;
            }

            // Heritage clauses
            var heritageClauses = hoverHeritageClauses(classLikeDeclarations);

            // Instance members via addPropertyToElementList (reusing existing serialization),
            // then convert TypeElements to ClassElements and add class-specific modifiers
            var allProps = ch.getPropertiesOfType(classType);
            var symbolProps = filterInheritedProperties(classType, baseTypes, allProps);
            var publicProps = CoreUtil.Filter(symbolProps, s => !isHashPrivate(s));
            var hasPrivate = CoreUtil.Some(symbolProps, isHashPrivate);

            Node[] instanceMembers = null;
            instanceMembers = serializePropertiesWithTruncation(publicProps, instanceMembers);
            instanceMembers = typeElementsToClassElements(f, instanceMembers);
            instanceMembers = addClassModifiers(instanceMembers, false);

            // Static members
            var staticProps = CoreUtil.Filter(ch.getPropertiesOfType(staticType), p =>
                (p.Flags() & SymbolFlags.Prototype) == 0 && p.Name() != "prototype" && !isNamespaceMember(p));
            Node[] staticMembers = null;
            staticMembers = serializePropertiesWithTruncation(staticProps, staticMembers);
            staticMembers = typeElementsToClassElements(f, staticMembers);
            staticMembers = addClassModifiers(staticMembers, true);

            // Hash-private members
            Node[] privateMembers = null;
            if (hasPrivate)
            {
                privateMembers = serializePropertiesWithTruncation(CoreUtil.Filter(symbolProps, isHashPrivate), privateMembers);
                privateMembers = typeElementsToClassElements(f, privateMembers);
            }

            // Constructors
            var constructors = serializeConstructors(staticType, staticBaseType, isClass, symbol);

            // Index signatures
            var indexSigs = serializeIndexSignaturesOfType(classType, CoreUtil.FirstOrNil(baseTypes));

            var allMembers = new List<Node>(len(indexSigs) + len(staticMembers) + len(constructors) + len(instanceMembers) + len(privateMembers));
            allMembers.AddRange(indexSigs ?? []);
            allMembers.AddRange(staticMembers ?? []);
            allMembers.AddRange(constructors ?? []);
            allMembers.AddRange(instanceMembers ?? []);
            allMembers.AddRange(privateMembers ?? []);

            return f.NewClassDeclaration(null, f.NewIdentifier(name), f.NewNodeList(typeParamDecls), f.NewNodeList(heritageClauses), f.NewNodeList(allMembers.ToArray()));
        }
        finally
        {
            ctx.enclosingDeclaration = oldEnclosing;
        }
    }

    // addClassModifiers post-processes class member nodes to add class-specific modifiers
    // (private, protected, public, abstract, static) based on the original symbol declarations.
    internal Node[] addClassModifiers(Node[] members, bool isStatic)
    {
        for (var i = 0; i < len(members); i++)
        {
            var m = members[i];
            // Find the symbol for this member by matching the property name
            Symbol memberSymbol = null;
            var memberName = m.Name();
            if (memberName != null)
            {
                if (idToSymbol != null && idToSymbol.TryGetValue(memberName, out var sym))
                {
                    memberSymbol = sym;
                }
            }
            if (memberSymbol == null)
            {
                continue;
            }
            var modFlags = getDeclarationModifierFlagsFromSymbol(memberSymbol) & ~ModifierFlags.Async;
            if (isStatic)
            {
                modFlags |= ModifierFlags.Static;
            }
            if (modFlags != 0 && AstUtil.CanHaveModifiers(m))
            {
                var existing = m.ModifierFlags();
                if (modFlags != existing)
                {
                    members[i] = AstUtil.ReplaceModifiers(f, m, f.NewModifierList(AstUtil.CreateModifiersFromModifierFlags(modFlags | existing, f.NewModifier)));
                }
            }
        }
        return members;
    }

    // expandInterfaceDecl produces an InterfaceDeclaration with members.
    // Reuses addPropertyToElementList for property serialization and
    // signatureToSignatureDeclarationHelper for signatures.
    internal Node expandInterfaceDecl(Symbol symbol)
    {
        var name = AstUtil.SymbolName(symbol);
        ctx.approximateLength += 14 + name.Length;

        var interfaceType = ch.getDeclaredTypeOfClassOrInterface(symbol);
        var interfaceDeclarations = CoreUtil.Filter(symbol.Declarations(), AstUtil.IsInterfaceDeclaration);
        var localParams = ch.getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol);
        var typeParamDecls = CoreUtil.Map(localParams, p => typeParameterToDeclaration(p));
        var baseTypes = ch.getBaseTypes(interfaceType);
        Type baseType = null;
        if (len(baseTypes) > 0)
        {
            baseType = ch.getIntersectionType(baseTypes);
        }

        // Members: reuse existing serialization functions
        var resolved = ch.resolveStructuredTypeMembers(interfaceType);
        var members = new List<Node>();

        // Index signatures, filtering those identical to base
        members.AddRange(serializeIndexSignaturesOfType(interfaceType, baseType) ?? []);
        // Construct signatures (skip abstract)
        foreach (var sig in resolved.ConstructSignatures() ?? [])
        {
            if ((sig.flags & SignatureFlags.Abstract) != 0)
            {
                continue;
            }
            members.Add(signatureToSignatureDeclarationHelper(sig, Kind.ConstructSignature, null));
        }
        // Call signatures
        foreach (var sig in resolved.CallSignatures() ?? [])
        {
            members.Add(signatureToSignatureDeclarationHelper(sig, Kind.CallSignature, null));
        }
        // Properties, filtering inherited
        var filteredProps = filterInheritedProperties(interfaceType, baseTypes, resolved.getProperties());
        var memberArray = serializePropertiesWithTruncation(filteredProps, members.Count == 0 ? null : members.ToArray());

        // Heritage clauses
        var heritageClauses = hoverHeritageClauses(interfaceDeclarations);

        return f.NewInterfaceDeclaration(null, f.NewIdentifier(name), f.NewNodeList(typeParamDecls), f.NewNodeList(heritageClauses), f.NewNodeList(memberArray));
    }

    internal Node[] hoverHeritageClauses(NodeSlice declarations)
    {
        List<Node> extendsTypes = null;
        List<Node> implementsTypes = null;
        foreach (var declaration in declarations)
        {
            foreach (var heritageElement in AstUtil.GetExtendsHeritageClauseElements(declaration) ?? [])
            {
                (extendsTypes ??= new()).Add(f.DeepCloneNode(heritageElement.AsNode()));
            }
            foreach (var heritageElement in AstUtil.GetImplementsHeritageClauseElements(declaration) ?? [])
            {
                (implementsTypes ??= new()).Add(f.DeepCloneNode(heritageElement.AsNode()));
            }
        }

        List<Node> heritageClauses = null;
        if (len(extendsTypes) > 0)
        {
            (heritageClauses ??= new()).Add(f.NewHeritageClause(Kind.ExtendsKeyword, f.NewNodeList(extendsTypes.ToArray())));
        }
        if (len(implementsTypes) > 0)
        {
            (heritageClauses ??= new()).Add(f.NewHeritageClause(Kind.ImplementsKeyword, f.NewNodeList(implementsTypes.ToArray())));
        }
        return heritageClauses?.ToArray();
    }

    // serializePropertiesWithTruncation iterates properties using addPropertyToElementList,
    // with truncation checks matching Strada's createTypeNodesFromResolvedType behavior.
    internal Node[] serializePropertiesWithTruncation(Symbol[] properties, NodeSlice elements)
    {
        properties = CoreUtil.Filter(properties, p => (p.Flags() & SymbolFlags.Prototype) == 0);
        for (var i = 0; i < len(properties); i++)
        {
            var p = properties[i];
            if (checkTruncationLengthIfExpanding() && (i + 3 < len(properties) - 1))
            {
                ctx.expansionTruncated = true;
                var text = "... " + (len(properties) - i - 1) + " more ...";
                elements = CoreUtil.Concatenate(elements, [f.NewPropertySignatureDeclaration(null, f.NewIdentifier(text), null, null, null)]);
                elements = addPropertyToElementList(properties[properties.Length - 1], elements);
                break;
            }
            elements = addPropertyToElementList(p, elements);
        }
        return elements;
    }

    // serializeConstructors builds constructor signature(s) for a class, with base type filtering.
    internal Node[] serializeConstructors(Type staticType, Type staticBaseType, bool isClass, Symbol symbol)
    {
        var isNonConstructable = !isClass &&
            symbol.ValueDeclaration() != null &&
            AstUtil.IsInJSFile(symbol.ValueDeclaration()) &&
            len(ch.getSignaturesOfType(staticType, SignatureKind.Construct)) == 0;
        if (isNonConstructable)
        {
            ctx.approximateLength += 21;
            var modifiers = AstUtil.CreateModifiersFromModifierFlags(ModifierFlags.Private, f.NewModifier);
            return [f.NewConstructorDeclaration(f.NewModifierList(modifiers), null, f.NewNodeList(null), null, null, null)];
        }
        var signatures = ch.getSignaturesOfType(staticType, SignatureKind.Construct);
        if (staticBaseType != null)
        {
            var baseSigs = ch.getSignaturesOfType(staticBaseType, SignatureKind.Construct);
            if (len(baseSigs) == 0 && CoreUtil.Every(signatures, sig => len(sig.parameters) == 0))
            {
                return null;
            }
            if (len(baseSigs) == len(signatures))
            {
                var allMatch = true;
                for (var i = 0; i < len(baseSigs); i++)
                {
                    if (ch.compareSignaturesIdentical(signatures[i], baseSigs[i], false, false, true, ch.compareTypesIdentical) != Ternary.True)
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch)
                {
                    return null;
                }
            }
            ModifierFlags privateProtected = 0;
            foreach (var sig in signatures ?? [])
            {
                if (sig.declaration != null)
                {
                    privateProtected |= sig.declaration.ModifierFlags() & (ModifierFlags.Private | ModifierFlags.Protected);
                }
            }
            if (privateProtected != 0)
            {
                return [f.NewConstructorDeclaration(
                    f.NewModifierList(AstUtil.CreateModifiersFromModifierFlags(privateProtected, f.NewModifier)),
                    null, f.NewNodeList(null), null, null, null)];
            }
        }
        else if (CoreUtil.Every(signatures, sig => len(sig.parameters) == 0))
        {
            return null;
        }
        List<Node> result = null;
        foreach (var sig in signatures ?? [])
        {
            ctx.approximateLength++;
            (result ??= new()).Add(signatureToSignatureDeclarationHelper(sig, Kind.Constructor, null));
        }
        return result?.ToArray();
    }

    // serializeIndexSignaturesOfType builds index signature declarations, filtering those identical to baseType.
    internal Node[] serializeIndexSignaturesOfType(Type input, Type baseType)
    {
        List<Node> result = null;
        foreach (var info in ch.getIndexInfosOfType(input) ?? [])
        {
            if (baseType != null)
            {
                var baseInfo = ch.getIndexInfoOfType(baseType, info.keyType);
                if (baseInfo != null && ch.isTypeIdenticalTo(info.valueType, baseInfo.valueType))
                {
                    continue;
                }
            }
            (result ??= new()).Add(indexInfoToIndexSignatureDeclarationHelper(info, null));
        }
        return result?.ToArray();
    }

    // serializeNamespaceMember produces the appropriate declaration node for a namespace member
    // based on its symbol flags (type alias, enum, class, interface, nested namespace, or variable).
    internal Node serializeNamespaceMember(Symbol resolved, string name)
    {
        if ((resolved.Flags() & SymbolFlags.TypeAlias) != 0)
        {
            return serializeTypeAliasForNamespace(resolved, name);
        }
        else if ((resolved.Flags() & SymbolFlags.Enum) != 0)
        {
            return expandEnumDecl(resolved);
        }
        else if ((resolved.Flags() & SymbolFlags.Class) != 0)
        {
            return expandClassDecl(resolved);
        }
        else if ((resolved.Flags() & SymbolFlags.Interface) != 0)
        {
            return expandInterfaceDecl(resolved);
        }
        else if ((resolved.Flags() & (SymbolFlags.ValueModule | SymbolFlags.NamespaceModule)) != 0)
        {
            return expandModuleDecl(resolved);
        }
        else
        {
            var t = ch.getWidenedType(ch.getTypeOfSymbol(resolved));
            ctx.approximateLength += name.Length + 5;
            return f.NewVariableStatement(
                null,
                f.NewVariableDeclarationList(
                    f.NewNodeList([
                        f.NewVariableDeclaration(f.NewIdentifier(name), null, serializeTypeForDeclaration(null, t, resolved, true), null),
                    ]),
                    NodeFlags.Let));
        }
    }

    private struct expandModuleDecl_hoverStatement
    {
        internal Node node;
        internal bool isLocal; // local declarations (e.g. alias targets) should not get export modifier
    }

    // expandModuleDecl produces a ModuleDeclaration with exported members.
    internal Node expandModuleDecl(Symbol symbol)
    {
        var exports = ch.getExportsOfSymbol(symbol);
        var memberList = new List<Symbol>();
        foreach (var (_, sym) in exports.All())
        {
            // Filter to namespace-relevant members
            if (!isNamespaceMember(sym))
            {
                continue;
            }
            if (!ScannerUtil.IsIdentifierText(sym.Name(), LanguageVariant.Standard))
            {
                continue;
            }
            memberList.Add(sym);
        }
        var members = memberList.ToArray();
        ch.sortSymbols(members);
        ctx.approximateLength += 14;

        // Use the same name as symbol display.
        var oldFlags = ctx.flags;
        Node localName;
        var bodyStmts = new List<expandModuleDecl_hoverStatement>();
        try
        {
            ctx.flags |= Flags.WriteTypeParametersInQualifiedName | (Flags)SymbolFormatFlags.UseOnlyExternalAliasing;
            localName = symbolToNode(symbol, SymbolFlags.All);
            ctx.flags = oldFlags;

            var emittedLocals = new Set<Symbol>();
            for (var i = 0; i < members.Length; i++)
            {
                var m = members[i];
                if (checkTruncationLengthIfExpanding() && i + 3 < members.Length - 1)
                {
                    ctx.expansionTruncated = true;
                    bodyStmts.Add(new expandModuleDecl_hoverStatement { node = f.NewExpressionStatement(f.NewIdentifier("... (" + (members.Length - i - 1) + " more) ...")) });
                    i = members.Length - 2; // skip to last member after i++ at end of iteration
                    continue;
                }

                // Handle alias/re-export symbols
                if ((m.Flags() & SymbolFlags.Alias) != 0)
                {
                    var aliasDecl = ch.getDeclarationOfAliasSymbol(m);
                    var target = ch.getMergedSymbol(ch.getTargetOfAliasDeclaration(aliasDecl, false /*dontRecursivelyResolve*/));
                    if (target != null)
                    {
                        // If the alias target is a local symbol (not itself an export), emit its declaration first
                        if ((target.Flags() & (SymbolFlags.BlockScopedVariable | SymbolFlags.FunctionScopedVariable | SymbolFlags.Property)) != 0)
                        {
                            if (emittedLocals.AddIfAbsent(target))
                            {
                                var localType = ch.getWidenedType(ch.getTypeOfSymbol(target));
                                ctx.approximateLength += target.Name().Length + 5;
                                var localStmt = f.NewVariableStatement(null,
                                    f.NewVariableDeclarationList(f.NewNodeList([
                                        f.NewVariableDeclaration(f.NewIdentifier(target.Name()), null, serializeTypeForDeclaration(null, localType, target, true), null),
                                    ]), NodeFlags.Let));
                                bodyStmts.Add(new expandModuleDecl_hoverStatement { node = localStmt, isLocal = true });
                            }
                        }
                        var targetName = target.Name();
                        ctx.approximateLength += 16 + m.Name().Length;
                        Node propertyName = null;
                        if (m.Name() != targetName)
                        {
                            propertyName = f.NewIdentifier(targetName);
                        }
                        var stmt = f.NewExportDeclaration(
                            null, false,
                            f.NewNamedExports(f.NewNodeList([
                                f.NewExportSpecifier(false, propertyName, f.NewIdentifier(m.Name())),
                            ])),
                            null, null);
                        bodyStmts.Add(new expandModuleDecl_hoverStatement { node = stmt });
                        continue;
                    }
                }

                var resolved = ch.resolveSymbol(m);

                // Handle functions as function declarations
                if ((resolved.Flags() & (SymbolFlags.Function | SymbolFlags.Method)) != 0)
                {
                    var t = ch.getTypeOfSymbol(resolved);
                    var sigs = ch.getSignaturesOfType(t, SignatureKind.Call);
                    foreach (var sig in sigs ?? [])
                    {
                        ctx.approximateLength++;
                        var decl = signatureToSignatureDeclarationHelper(sig, Kind.FunctionDeclaration, new SignatureToSignatureDeclarationOptions
                        {
                            name = f.NewIdentifier(m.Name()),
                        });
                        bodyStmts.Add(new expandModuleDecl_hoverStatement { node = decl });
                    }
                    // If the function also has namespace characteristics, emit an empty namespace.
                    var merged = ch.getMergedSymbol(resolved);
                    var hasModuleExports = (merged.Flags() & (SymbolFlags.ValueModule | SymbolFlags.NamespaceModule)) != 0 && merged.Exports() != null && merged.Exports().Len() != 0;
                    if (!hasModuleExports)
                    {
                        bodyStmts.Add(new expandModuleDecl_hoverStatement { node = f.NewModuleDeclaration(null, Kind.NamespaceKeyword, f.NewIdentifier(m.Name()), null /*attributes*/, f.NewModuleBlock(f.NewNodeList(null))) });
                    }
                    continue;
                }

                // Handle remaining member kinds (type alias, enum, class, interface, namespace, variable)
                var node = serializeNamespaceMember(resolved, m.Name());
                if (node != null)
                {
                    bodyStmts.Add(new expandModuleDecl_hoverStatement { node = node });
                }
            }
        }
        finally
        {
            ctx.flags = oldFlags;
        }

        // Add export modifier to exported statements (skip local declarations and ExportDeclarations).
        for (var i = 0; i < bodyStmts.Count; i++)
        {
            var s = bodyStmts[i];
            if (s.isLocal || AstUtil.IsExportDeclaration(s.node))
            {
                continue;
            }
            if (AstUtil.CanHaveModifiers(s.node))
            {
                var mf = s.node.ModifierFlags() | ModifierFlags.Export;
                s.node = AstUtil.ReplaceModifiers(f, s.node, f.NewModifierList(AstUtil.CreateModifiersFromModifierFlags(mf, f.NewModifier)));
                bodyStmts[i] = s;
            }
        }

        // Collect nodes, stripping export if all statements are exported.
        var bodyStatements = new Node[bodyStmts.Count];
        for (var i = 0; i < bodyStmts.Count; i++)
        {
            bodyStatements[i] = bodyStmts[i].node;
        }
        var allExported = bodyStatements.Length > 0 && CoreUtil.Every(bodyStatements, d => AstUtil.HasSyntacticModifier(d, ModifierFlags.Export));
        if (allExported)
        {
            for (var i = 0; i < bodyStatements.Length; i++)
            {
                var stmt = bodyStatements[i];
                if (AstUtil.CanHaveModifiers(stmt))
                {
                    var mf = stmt.ModifierFlags() & ~ModifierFlags.Export;
                    bodyStatements[i] = AstUtil.ReplaceModifiers(f, stmt, f.NewModifierList(AstUtil.CreateModifiersFromModifierFlags(mf, f.NewModifier)));
                }
            }
        }

        var keyword = Kind.NamespaceKeyword;
        if (!AstUtil.IsIdentifier(localName))
        {
            keyword = Kind.ModuleKeyword;
        }
        Node attributes = null;
        var declaration = CoreUtil.Find(symbol.Declarations(), declaration =>
            AstUtil.IsModuleDeclaration(declaration) && declaration.AsModuleDeclaration().Attributes != null);
        if (declaration != null)
        {
            attributes = f.DeepCloneNode(declaration.AsModuleDeclaration().Attributes);
            e.SetEmitFlags(attributes, EmitFlags.EFSingleLine);
        }
        return f.NewModuleDeclaration(null, keyword, localName, attributes, f.NewModuleBlock(f.NewNodeList(bodyStatements)));
    }

    // serializeTypeAliasForNamespace produces a TypeAliasDeclaration for a type alias inside a namespace body.
    internal Node serializeTypeAliasForNamespace(Symbol symbol, string name)
    {
        var aliasType = ch.getDeclaredTypeOfTypeAlias(symbol);
        var typeParams = ch.getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol);
        var typeParamDecls = CoreUtil.Map(typeParams, p => typeParameterToDeclaration(p));
        var restoreFlags = saveRestoreFlags();
        ctx.flags |= Flags.InTypeAlias;
        var typeNode = typeToTypeNode(aliasType);
        restoreFlags();
        ctx.approximateLength += 8 + name.Length;
        return f.NewTypeAliasDeclaration(null, f.NewIdentifier(name), f.NewNodeList(typeParamDecls), typeNode);
    }

    // filterInheritedProperties removes properties already present in base types.
    internal Symbol[] filterInheritedProperties(Type t, Type[] baseTypes, Symbol[] properties)
    {
        if (len(baseTypes) == 0)
        {
            return properties;
        }
        // Build a lookup from property name to symbol for parent-identity comparison.
        var propsByName = new Dictionary<string, Symbol>(len(properties));
        foreach (var p in properties ?? [])
        {
            propsByName[p.Name()] = p;
        }
        // Collect names of properties inherited unchanged from base types.
        var inherited = new Set<string>();
        foreach (var @base in baseTypes)
        {
            var baseWithThis = ch.getTypeWithThisArgument(@base, ch.getTargetType(t).AsInterfaceType().thisType, false);
            foreach (var prop in ch.getPropertiesOfType(baseWithThis) ?? [])
            {
                if (propsByName.TryGetValue(prop.Name(), out var existing) && prop.Parent() == existing.Parent())
                {
                    inherited.Add(prop.Name());
                }
            }
        }
        if (inherited.Len() == 0)
        {
            return properties;
        }
        return CoreUtil.Filter(properties, p => !inherited.Has(p.Name()));
    }

    internal bool isNamespaceMember(Symbol p)
    {
        return (p.Flags() & (SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias)) != 0 ||
            !((p.Flags() & SymbolFlags.Prototype) != 0 || p.Name() == "prototype" || (p.ValueDeclaration() != null && AstUtil.HasStaticModifier(p.ValueDeclaration()) && AstUtil.IsClassLike(p.ValueDeclaration().Parent)));
    }
}

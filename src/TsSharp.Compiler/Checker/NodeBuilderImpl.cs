// Ported from TypeScript v7.1.2: tsc/internal/checker/nodebuilderimpl.go (lines 1-1899: node builder utilities, type
// expansion, symbol chains and entity names, module specifiers, type parameters, mapped types, parameters).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.PseudoChecking;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Checking;

// Node builder utility functions

public static partial class CheckerUtil
{
    internal static NodeBuilderImpl newNodeBuilderImpl(Checker ch, EmitContext e, Dictionary<Node, Symbol> idToSymbol)
    {
        if (idToSymbol == null)
        {
            idToSymbol = new Dictionary<Node, Symbol>();
        }
        var b = new NodeBuilderImpl { f = e.Factory.AsNodeFactory(), ch = ch, e = e, idToSymbol = idToSymbol, pc = PseudoCheckerUtil.NewPseudoChecker(ch.strictNullChecks, ch.exactOptionalPropertyTypes) };
        b.cloneBindingNameVisitor = AstUtil.NewNodeVisitor(b.cloneBindingName, b.f, new NodeVisitorHooks());
        return b;
    }
}

public sealed partial class NodeBuilderImpl
{
    internal Action saveRestoreFlags()
    {
        var flags = ctx.flags;
        var internalFlags = ctx.internalFlags;
        var depth = ctx.depth;

        return () =>
        {
            ctx.flags = flags;
            ctx.internalFlags = internalFlags;
            ctx.depth = depth;
        };
    }

    internal bool checkTruncationLength()
    {
        if (ctx.truncating)
        {
            return ctx.truncating;
        }
        int maxLength;
        if ((ctx.flags & Flags.NoTruncation) != 0)
        {
            maxLength = noTruncationMaximumTruncationLength;
        }
        else if (ctx.maxTruncationLength > 0)
        {
            maxLength = ctx.maxTruncationLength;
        }
        else
        {
            maxLength = defaultMaximumTruncationLength;
        }
        ctx.truncating = ctx.approximateLength > maxLength;
        return ctx.truncating;
    }

    // checkTruncationLengthIfExpanding returns true if maxExpansionDepth >= 0 and truncation length exceeded.
    // When expanding, we need to mark the output as truncated so we know not to offer further expansion.
    internal bool checkTruncationLengthIfExpanding()
    {
        if (ctx.maxExpansionDepth >= 0 && checkTruncationLength())
        {
            ctx.expansionTruncated = true;
            return true;
        }
        return false;
    }

    // isExpandableType reports whether t has a named representation that could be inlined
    // as its structural form during hover expansion. Filters out lib types.
    // When isAlias is true, checks whether t's alias symbol is from user code (not lib).
    internal bool isExpandableType(Type t, bool isAlias)
    {
        if (isAlias)
        {
            return !ch.IsLibSymbolForHoverVerbosity(t.alias.Symbol());
        }
        if (ch.IsLibTypeForHoverVerbosity(t))
        {
            return false;
        }
        var objectFlags = t.objectFlags;
        if ((t.flags & TypeFlags.EnumLike) != 0 ||
            (objectFlags & ObjectFlags.Reference) != 0 ||
            (objectFlags & ObjectFlags.ClassOrInterface) != 0)
        {
            return true;
        }
        if ((objectFlags & ObjectFlags.Anonymous) != 0 && t.symbol != null &&
            (t.symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Enum | SymbolFlags.ValueModule | SymbolFlags.Function | SymbolFlags.Method)) != 0)
        {
            return true;
        }
        return false;
    }

    // isTypeOnStack reports whether t is already being processed in the current expansion,
    // excluding the last element (which is the type currently being serialized by typeToTypeNode).
    internal bool isTypeOnStack(Type t)
    {
        for (var i = 0; i < len(ctx.typeStack) - 1; i++)
        {
            if (ctx.typeStack[i] == t)
            {
                return true;
            }
        }
        return false;
    }

    // shouldExpandType decides whether to expand this type at the current depth.
    // Returns true when depth < maxExpansionDepth (expand now).
    // At the boundary (depth == maxExpansionDepth), sets canIncreaseExpansionDepth
    // to signal that a higher verbosity level would reveal more detail.
    // Returns false when expansion is disabled (maxExpansionDepth < 0), the type
    // is not expandable, or the type is cyclic.
    internal bool shouldExpandType(Type t, bool isAlias)
    {
        if (ctx.maxExpansionDepth < 0)
        {
            return false;
        }
        if (!isExpandableType(t, isAlias))
        {
            return false;
        }
        if (isTypeOnStack(t))
        {
            return false;
        }
        if (ctx.depth < ctx.maxExpansionDepth)
        {
            return true;
        }
        ctx.canIncreaseExpansionDepth = true;
        return false;
    }

    // isActivelyExpanding reports whether the current depth is below maxExpansionDepth,
    // meaning type-node reuse should be skipped so typeToTypeNode can expand named types.
    internal bool isActivelyExpanding() => ctx.maxExpansionDepth > 0 && ctx.depth < ctx.maxExpansionDepth;

    // checkTypeExpandability probes whether a type (or its type arguments) could be expanded,
    // for use after type-node reuse where shouldExpandType was never called.
    // Delegates to shouldExpandType for the actual check, then recurses into type arguments
    // of reference types (e.g., Apple inside Promise<Apple>).
    internal void checkTypeExpandability(Type t)
    {
        if (ctx.maxExpansionDepth < 0 || t == null || ctx.canIncreaseExpansionDepth)
        {
            return;
        }
        // Push t onto the type stack so shouldExpandType's cycle detection works correctly.
        (ctx.typeStack ??= new()).Add(t);
        try
        {
            // If t is an ancestor in the current expansion, return early to avoid unbounded recursion.
            if (isTypeOnStack(t))
            {
                return;
            }
            if (t.alias != null)
            {
                shouldExpandType(t, true);
            }
            if (!ctx.canIncreaseExpansionDepth)
            {
                shouldExpandType(t, false);
            }
            if (ctx.canIncreaseExpansionDepth)
            {
                return;
            }
            // Recurse into type arguments (e.g., check Apple in Promise<Apple>).
            if ((t.objectFlags & ObjectFlags.Reference) != 0)
            {
                foreach (var arg in ch.getTypeArguments(t) ?? [])
                {
                    checkTypeExpandability(arg);
                    if (ctx.canIncreaseExpansionDepth)
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            ctx.typeStack.RemoveAt(ctx.typeStack.Count - 1);
        }
    }

    internal Node appendReferenceToType(Node root, Node @ref)
    {
        if (AstUtil.IsImportTypeNode(root))
        {
            // first shift type arguments

            // !!! In the old emitter, an Identifier could have type arguments for use with quickinfo:
            // typeArguments := root.TypeArguments
            // qualifier := root.AsImportTypeNode().Qualifier
            // if qualifier != nil {
            // 	if ast.IsIdentifier(qualifier) {
            // 		if typeArguments != getIdentifierTypeArguments(qualifier) {
            // 			qualifier = setIdentifierTypeArguments(b.f.CloneNode(qualifier), typeArguments)
            // 		}
            // 	} else {
            // 		if typeArguments != getIdentifierTypeArguments(qualifier.Right) {
            // 			qualifier = b.f.UpdateQualifiedName(qualifier, qualifier.Left, setIdentifierTypeArguments(b.f.cloneNode(qualifier.Right), typeArguments))
            // 		}
            // 	}
            // }
            // !!! Without the above, nested type args are silently elided
            var imprt = root.AsImportTypeNode();
            // then move qualifiers
            var ids = getAccessStack(@ref);
            var qualifier = root.AsImportTypeNode().Qualifier;
            foreach (var id in ids)
            {
                if (qualifier != null)
                {
                    qualifier = f.NewQualifiedName(qualifier, id);
                }
                else
                {
                    qualifier = id;
                }
            }
            return f.UpdateImportTypeNode(imprt, imprt.IsTypeOf, imprt.Argument, imprt.Attributes, qualifier, @ref.TypeArgumentList());
        }
        else if (AstUtil.IsTypeReferenceNode(root))
        {
            var typeRef = root.AsTypeReferenceNode();
            Node typeName = typeRef.TypeName;
            if ((ctx.flags & Flags.UseInstantiationExpressions) != 0 && typeRef.TypeArguments != null && typeRef.TypeArguments.Nodes.Length != 0)
            {
                // The root's type arguments belong to its last name, ahead of the
                // appended names.
                e.SetDisplayTypeArguments(getLastIdentifier(typeName), typeRef.TypeArguments);
            }
            foreach (var id in getAccessStack(@ref))
            {
                typeName = f.NewQualifiedName(typeName, id);
            }
            return f.UpdateTypeReferenceNode(typeRef, typeName, @ref.TypeArgumentList());
        }
        Debug.FailBadSyntaxKind(root);
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static Node getLastIdentifier(Node name)
    {
        if (AstUtil.IsQualifiedName(name))
        {
            return name.AsQualifiedName().Right;
        }
        return name;
    }

    internal static Node[] getAccessStack(Node @ref)
    {
        Node state = @ref.AsTypeReferenceNode().TypeName;
        var ids = new List<Node>();
        while (!AstUtil.IsIdentifier(state))
        {
            var entity = state.AsQualifiedName();
            ids.Insert(0, entity.Right);
            state = entity.Left;
        }
        ids.Insert(0, state);
        return ids.ToArray();
    }

    internal static bool isClassInstanceSide(Checker c, Type t) =>
        t.symbol != null && (t.symbol.Flags() & SymbolFlags.Class) != 0 && (t == c.getDeclaredTypeOfClassOrInterface(t.symbol) || ((t.flags & TypeFlags.Object) != 0 && (t.objectFlags & ObjectFlags.IsClassInstanceClone) != 0));
}

public sealed partial class NodeBuilderImpl
{
    internal Node createElidedInformationPlaceholder()
    {
        ctx.approximateLength += 3;
        if ((ctx.flags & Flags.NoTruncation) == 0)
        {
            return f.NewTypeReferenceNode(f.NewIdentifier("..."), null /*typeArguments*/);
        }
        return e.AddSyntheticLeadingComment(f.NewKeywordTypeNode(Kind.AnyKeyword), Kind.MultiLineCommentTrivia, "elided", false /*hasTrailingNewLine*/);
    }

    // Go: the local `seenName` struct of mapToTypeNodes.
    private readonly record struct mapToTypeNodes_seenName(Type t, int i);

    internal NodeList mapToTypeNodes(Type[] list, bool isBareList)
    {
        if (len(list) == 0)
        {
            return null;
        }

        if (checkTruncationLength())
        {
            if (!isBareList)
            {
                Node node;
                if ((ctx.flags & Flags.NoTruncation) != 0)
                {
                    node = e.AddSyntheticLeadingComment(f.NewKeywordTypeNode(Kind.AnyKeyword), Kind.MultiLineCommentTrivia, "elided", false /*hasTrailingNewLine*/);
                }
                else
                {
                    node = f.NewTypeReferenceNode(f.NewIdentifier("..."), null /*typeArguments*/);
                }
                return f.NewNodeList([node]);
            }
            else if (list.Length > 2)
            {
                var nodes = new Node[]
                {
                    typeToTypeNode(list[0]),
                    null,
                    typeToTypeNode(list[list.Length - 1]),
                };

                if ((ctx.flags & Flags.NoTruncation) != 0)
                {
                    nodes[1] = e.AddSyntheticLeadingComment(f.NewKeywordTypeNode(Kind.AnyKeyword), Kind.MultiLineCommentTrivia, $"... {list.Length - 2} more elided ...", false /*hasTrailingNewLine*/);
                }
                else
                {
                    var text = $"... {list.Length - 2} more ...";
                    nodes[1] = f.NewTypeReferenceNode(f.NewIdentifier(text), null /*typeArguments*/);
                }
                return f.NewNodeList(nodes);
            }
        }

        var mayHaveNameCollisions = (ctx.flags & Flags.UseFullyQualifiedType) == 0;
        MultiMap<string, mapToTypeNodes_seenName> seenNames = null;
        if (mayHaveNameCollisions)
        {
            seenNames = new MultiMap<string, mapToTypeNodes_seenName>();
        }

        var result = new List<Node>(list.Length);

        for (var i = 0; i < list.Length; i++)
        {
            var t = list[i];
            var displayIndex = i + 1;
            if (checkTruncationLength() && (displayIndex + 2 < list.Length - 1))
            {
                if ((ctx.flags & Flags.NoTruncation) != 0)
                {
                    result.Add(e.AddSyntheticLeadingComment(f.NewKeywordTypeNode(Kind.AnyKeyword), Kind.MultiLineCommentTrivia, $"... {list.Length - displayIndex} more elided ...", false /*hasTrailingNewLine*/));
                }
                else
                {
                    var text = $"... {list.Length - displayIndex} more ...";
                    result.Add(f.NewTypeReferenceNode(f.NewIdentifier(text), null /*typeArguments*/));
                }
                var lastTypeNode = typeToTypeNode(list[list.Length - 1]);
                if (lastTypeNode != null)
                {
                    result.Add(lastTypeNode);
                }
                break;
            }
            ctx.approximateLength += 2; // Account for whitespace + separator
            var typeNode = typeToTypeNode(t);
            if (typeNode != null)
            {
                result.Add(typeNode);
                if (seenNames != null && isIdentifierTypeReference(typeNode))
                {
                    seenNames.Add(typeNode.AsTypeReferenceNode().TypeName.Text(), new mapToTypeNodes_seenName(t, result.Count - 1));
                }
            }
        }

        if (seenNames != null)
        {
            // To avoid printing types like `[Foo, Foo]` or `Bar & Bar` where
            // occurrences of the same name actually come from different
            // namespaces, go through the single-identifier type reference nodes
            // we just generated, and see if any names were generated more than
            // once while referring to different types. If so, regenerate the
            // type node for each entry by that name with the
            // `UseFullyQualifiedType` flag enabled.
            var restoreFlags = saveRestoreFlags();
            ctx.flags |= Flags.UseFullyQualifiedType;
            foreach (var types in seenNames.Values())
            {
                if (!arrayIsHomogeneous(types.ToArray(), (a, b) => typesAreSameReference(a.t, b.t)))
                {
                    foreach (var seen in types)
                    {
                        result[seen.i] = typeToTypeNode(seen.t);
                    }
                }
            }
            restoreFlags();
        }

        return f.NewNodeList(result.ToArray());
    }

    internal Node serializeTypeName(Node node, bool isTypeOf, NodeList typeArguments)
    {
        var meaning = SymbolFlags.Type;
        if (isTypeOf)
        {
            meaning = SymbolFlags.Value;
        }
        var symbol = ch.resolveEntityName(node, meaning, true, false, node);
        if (symbol == null)
        {
            return null;
        }

        var resolvedSymbol = symbol;
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            resolvedSymbol = ch.resolveAlias(symbol);
        }

        if (ch.IsSymbolAccessible(symbol, ctx.enclosingDeclaration, meaning, false).Accessibility != SymbolAccessibility.Accessible)
        {
            return null;
        }
        return symbolToTypeNode(resolvedSymbol, meaning, typeArguments);
    }
}

public static partial class CheckerUtil
{
    internal static bool isIdentifierTypeReference(Node node) =>
        AstUtil.IsTypeReferenceNode(node) && AstUtil.IsIdentifier(node.AsTypeReferenceNode().TypeName);

    internal static bool arrayIsHomogeneous<T>(T[] array, Func<T, T, bool> comparer)
    {
        if (len(array) < 2)
        {
            return true;
        }
        var first = array[0];
        for (var i = 1; i < array.Length; i++)
        {
            var target = array[i];
            if (!comparer(first, target))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool typesAreSameReference(Type a, Type b) =>
        a == b || a.symbol != null && a.symbol == b.symbol || a.alias != null && a.alias == b.alias;
}

public sealed partial class NodeBuilderImpl
{
    internal void setCommentRange(Node node, Node range_)
    {
        if (range_ != null && ctx.enclosingFile != null && ctx.enclosingFile == AstUtil.GetSourceFileOfNode(range_))
        {
            // Copy comments to node for declaration emit
            e.AssignCommentRange(node, range_);
        }
    }

    internal bool typeNodeIsEquivalentToType(Node annotatedDeclaration, Type t, Type typeFromTypeNode)
    {
        if (typeFromTypeNode == t)
        {
            return true;
        }
        if (annotatedDeclaration == null)
        {
            return false;
        }
        // !!!
        // used to be hasEffectiveQuestionToken for JSDoc
        if (isOptionalDeclaration(annotatedDeclaration))
        {
            return ch.getTypeWithFacts(t, TypeFacts.NEUndefined) == typeFromTypeNode;
        }
        return false;
    }

    internal bool canReuseExistingJSTypeNode(Node existing, Type t) =>
        ch.getIntendedTypeFromJSDocTypeReference(existing) == null && existingTypeNodeIsNotReferenceOrIsReferenceWithCompatibleTypeArgumentCount(existing, t);

    internal Symbol tryGetResolvedSymbolFromTypeNode(Node node)
    {
        if (node == null || node.Parent == null)
        {
            return null;
        }
        ch.getTypeFromTypeNode(node);
        // call to ensure symbol is resolved
        var links = ch.symbolNodeLinks.TryGet(node);
        if (links == null)
        {
            return null;
        }
        return links.resolvedSymbol;
    }

    internal bool existingTypeNodeIsNotReferenceOrIsReferenceWithCompatibleTypeArgumentCount(Node existing, Type t)
    {
        // In JS, you can say something like `Foo` and get a `Foo<any>` implicitly - we don't want to preserve that original `Foo` in these cases, though.
        if ((t.objectFlags & ObjectFlags.Reference) == 0)
        {
            return true;
        }
        if (!AstUtil.IsTypeReferenceNode(existing))
        {
            return true;
        }

        var symbol = tryGetResolvedSymbolFromTypeNode(existing);
        if (symbol == null)
        {
            return true;
        }

        // `type` is a reference type, and `existing` is a type reference node, but we still need to make sure they refer to the _same_ target type
        // before we go comparing their type argument counts.

        var existingTarget = ch.getDeclaredTypeOfSymbol(symbol);
        if (existingTarget == null || existingTarget != t.AsTypeReference().target)
        {
            return true;
        }
        return len(existing.TypeArguments()) >= ch.getMinTypeArgumentCount(t.AsTypeReference().target.AsInterfaceType().TypeParameters());
    }

    internal Node tryReuseExistingNonParameterTypeNode(Node existing, Type t, Node host, Type annotationType)
    {
        if (host == null)
        {
            host = ctx.enclosingDeclaration;
        }
        if (annotationType == null)
        {
            annotationType = getTypeFromTypeNode(existing, true);
        }
        if (annotationType != null && typeNodeIsEquivalentToType(host, t, annotationType) && canReuseExistingJSTypeNode(existing, t))
        {
            var result = tryReuseExistingNodeHelper(existing);
            if (result != null)
            {
                return result;
            }
        }
        return null;
    }

    internal Type getResolvedTypeWithoutAbstractConstructSignatures(StructuredType t)
    {
        if (len(t.ConstructSignatures()) == 0)
        {
            return t.AsType();
        }
        if (t.extra.objectTypeWithoutAbstractConstructSignatures != null)
        {
            return t.extra.objectTypeWithoutAbstractConstructSignatures;
        }
        var constructSignatures = CoreUtil.Filter(t.ConstructSignatures(), signature => (signature.flags & SignatureFlags.Abstract) == 0);
        if (len(constructSignatures) == len(t.ConstructSignatures()))
        {
            t.extra.objectTypeWithoutAbstractConstructSignatures = t.AsType();
            return t.AsType();
        }
        var typeCopy = ch.newAnonymousType(t.symbol, t.getMembers(), t.CallSignatures(), CoreUtil.IfElse(len(constructSignatures) > 0, constructSignatures, Array.Empty<Signature>()), t.getIndexInfos());
        t.extra.objectTypeWithoutAbstractConstructSignatures = typeCopy;
        typeCopy.AsStructuredType().ensureExtra().objectTypeWithoutAbstractConstructSignatures = typeCopy;
        return typeCopy;
    }

    internal Node symbolToNode(Symbol symbol, SymbolFlags meaning)
    {
        if ((ctx.internalFlags & InternalFlags.WriteComputedProps) != 0)
        {
            if (symbol.ValueDeclaration() != null)
            {
                var name = AstUtil.GetNameOfDeclaration(symbol.ValueDeclaration());
                if (name != null && AstUtil.IsComputedPropertyName(name))
                {
                    return name;
                }
            }
            if (ch.valueSymbolLinks.Has(symbol))
            {
                var nameType = ch.valueSymbolLinks.Get(symbol).getNameType();
                if (nameType != null && (nameType.flags & (TypeFlags.EnumLiteral | TypeFlags.UniqueESSymbol)) != 0)
                {
                    var oldEnclosing = ctx.enclosingDeclaration;
                    ctx.enclosingDeclaration = nameType.symbol.ValueDeclaration();
                    var result = f.NewComputedPropertyName(symbolToExpressionWorker(nameType.symbol, meaning));
                    ctx.enclosingDeclaration = oldEnclosing;
                    return result;
                }
            }
        }
        return symbolToExpression(symbol, meaning);
    }

    internal Node symbolToName(Symbol symbol, SymbolFlags meaning, bool expectsIdentifier)
    {
        var chain = lookupSymbolChain(symbol, meaning, false);
        if (expectsIdentifier && len(chain) != 1 && !ctx.encounteredError && ((ctx.flags & Flags.AllowQualifiedNameInPlaceOfIdentifier) != 0))
        {
            ctx.encounteredError = true;
        }
        return createEntityNameFromSymbolChain(chain, len(chain) - 1);
    }

    internal Node createEntityNameFromSymbolChain(Symbol[] chain, int index)
    {
        // typeParameterNodes := b.lookupTypeParameterNodes(chain, index)
        var symbol = chain[index];

        if (index == 0)
        {
            ctx.flags |= Flags.InInitialEntityName;
        }
        var symbolName = getNameOfSymbolAsWritten(symbol);
        if (index == 0)
        {
            ctx.flags ^= Flags.InInitialEntityName;
        }

        var identifier = newIdentifier(symbolName, symbol);
        e.AddEmitFlags(identifier, EFNoAsciiEscaping);
        // !!! TODO: smuggle type arguments out
        // if (typeParameterNodes) setIdentifierTypeArguments(identifier, factory.createNodeArray<TypeNode | TypeParameterDeclaration>(typeParameterNodes));
        // identifier.symbol = symbol;
        // expression = identifier;
        if (index > 0)
        {
            return f.NewQualifiedName(
                createEntityNameFromSymbolChain(chain, index - 1),
                identifier);
        }
        return identifier;
    }

    // TODO: Audit usages of symbolToEntityNameNode - they should probably all be symbolToName
    internal Node symbolToEntityNameNode(Symbol symbol)
    {
        var identifier = newIdentifier(symbol.Name(), symbol);
        if (symbol.Parent() != null)
        {
            return f.NewQualifiedName(symbolToEntityNameNode(symbol.Parent()), identifier);
        }
        return identifier;
    }

    internal Node symbolToTypeNode(Symbol symbol, SymbolFlags mask, NodeList typeArguments)
    {
        var chain = lookupSymbolChain(symbol, mask, ((ctx.flags & Flags.UseAliasDefinedOutsideCurrentScope) == 0)); // If we're using aliases outside the current scope, dont bother with the module
        if (len(chain) == 0)
        {
            return null; // TODO: shouldn't be possible, `lookupSymbolChain` should always at least return the input symbol and issue an error
        }
        var isTypeOf = mask == SymbolFlags.Value;
        if (CoreUtil.Some(chain[0].Declarations(), hasNonGlobalAugmentationExternalModuleSymbol))
        {
            // module is root, must use `ImportTypeNode`
            Node nonRootParts = null;
            if (chain.Length > 1)
            {
                nonRootParts = createAccessFromSymbolChain(chain, chain.Length - 1, 1, typeArguments);
            }
            var typeParameterNodes = typeArguments;
            if (typeParameterNodes == null)
            {
                typeParameterNodes = lookupTypeParameterNodes(chain, 0);
            }
            var contextFile = AstUtil.GetSourceFileOfNode(e.MostOriginal(ctx.enclosingDeclaration)); // TODO: Just use b.ctx.enclosingFile ? Or is the delayed lookup important for context moves?
            var targetFile = AstUtil.GetSourceFileOfModule(chain[0]);
            var specifierResult = new moduleSpecifierResult();
            ModuleKind importModeOverride = ModuleKind.None;
            if (ch.compilerOptions.GetModuleResolutionKind() == ModuleResolutionKind.Node16 || ch.compilerOptions.GetModuleResolutionKind() == ModuleResolutionKind.NodeNext)
            {
                // An `import` type directed at an esm format file is only going to resolve in esm mode - set the esm mode assertion
                if (targetFile != null && contextFile != null && ch.program.GetEmitModuleFormatOfFile(targetFile) == ModuleKind.ESNext && ch.program.GetEmitModuleFormatOfFile(targetFile) != ch.program.GetEmitModuleFormatOfFile(contextFile))
                {
                    specifierResult = getSpecifierForModuleSymbol(chain[0], ModuleKind.ESNext);
                    importModeOverride = ModuleKind.ESNext;
                }
            }
            if (specifierResult.specifier.IsEmpty)
            {
                specifierResult = getSpecifierForModuleSymbol(chain[0], ModuleKind.None);
            }
            if (((ctx.flags & Flags.AllowNodeModulesRelativePaths) == 0) /* && b.ch.compilerOptions.GetModuleResolutionKind() != core.ModuleResolutionKindClassic */ && specifierResult.specifier.AsString().Contains("/node_modules/", StringComparison.Ordinal))
            {
                var oldSpecifierResult = specifierResult;

                if (ch.compilerOptions.GetModuleResolutionKind() == ModuleResolutionKind.Node16 || ch.compilerOptions.GetModuleResolutionKind() == ModuleResolutionKind.NodeNext)
                {
                    // We might be able to write a portable import type using a mode override; try specifier generation again, but with a different mode set
                    var swappedMode = ModuleKind.ESNext;
                    if (ch.program.GetEmitModuleFormatOfFile(contextFile) == ModuleKind.ESNext)
                    {
                        swappedMode = ModuleKind.CommonJS;
                    }
                    specifierResult = getSpecifierForModuleSymbol(chain[0], swappedMode);

                    if (specifierResult.specifier.AsString().Contains("/node_modules/", StringComparison.Ordinal))
                    {
                        // Still unreachable :(
                        specifierResult = oldSpecifierResult;
                    }
                    else
                    {
                        importModeOverride = swappedMode;
                    }
                }

                if (importModeOverride == ModuleKind.None)
                {
                    // If ultimately we can only name the symbol with a reference that dives into a `node_modules` folder, we should error
                    // since declaration files with these kinds of references are liable to fail when published :(
                    ctx.encounteredError = true;
                    ctx.tracker.ReportLikelyUnsafeImportRequiredError(oldSpecifierResult.specifier.AsString(), symbol.Name());
                }
            }

            var attributes = createImportAttributesForModuleSpecifier(specifierResult, importModeOverride);
            var lit = f.NewLiteralTypeNode(newStringLiteral(specifierResult.specifier.AsString()));
            ctx.approximateLength += len(specifierResult.specifier.AsString()) + 10; // specifier + import("")
            if (nonRootParts == null || AstUtil.IsEntityName(nonRootParts))
            {
                if (nonRootParts != null)
                {
                    // !!! TODO: smuggle type arguments out
                    // const lastId = isIdentifier(nonRootParts) ? nonRootParts : nonRootParts.right;
                    // setIdentifierTypeArguments(lastId, /*typeArguments*/ undefined);
                }
                return f.NewImportTypeNode(isTypeOf, lit, attributes, nonRootParts, typeParameterNodes);
            }

            Node rebuild(Node node)
            {
                var indexedAccess = node.AsIndexedAccessTypeNode();
                Node objectType;
                if (AstUtil.IsIndexedAccessTypeNode(indexedAccess.ObjectType))
                {
                    objectType = rebuild(indexedAccess.ObjectType);
                }
                else if (AstUtil.IsParenthesizedTypeNode(indexedAccess.ObjectType))
                {
                    // (typeof A.B)[...] becomes typeof import("...").A.B[...]
                    var qualifier = indexedAccess.ObjectType.Type().AsTypeQueryNode().ExprName;
                    objectType = f.NewImportTypeNode(true /*isTypeOf*/, lit, attributes, qualifier, typeParameterNodes);
                }
                else
                {
                    var qualifier = indexedAccess.ObjectType.AsTypeReferenceNode().TypeName;
                    objectType = f.NewImportTypeNode(isTypeOf, lit, attributes, qualifier, typeParameterNodes);
                }
                return f.NewIndexedAccessTypeNode(objectType, indexedAccess.IndexType);
            }
            return rebuild(nonRootParts);
        }

        var entityName = createAccessFromSymbolChain(chain, chain.Length - 1, 0, typeArguments);
        if (AstUtil.IsIndexedAccessTypeNode(entityName))
        {
            return entityName; // Indexed accesses can never be `typeof`
        }
        Debug.Assert(AstUtil.IsEntityName(entityName));
        if (isTypeOf)
        {
            return f.NewTypeQueryNode(entityName, typeArguments);
        }
        return f.NewTypeReferenceNode(entityName, typeArguments);
    }

    internal Node createAccessFromSymbolChain(Symbol[] chain, int index, int stopper, NodeList overrideTypeArguments)
    {
        var typeParameterNodes = overrideTypeArguments;
        if (index != (chain.Length - 1))
        {
            typeParameterNodes = lookupTypeParameterNodes(chain, index);
        }
        var symbol = chain[index];
        Symbol parent = null;
        if (index > 0)
        {
            parent = chain[index - 1];
        }

        string symbolName = "";
        if (index == 0)
        {
            ctx.flags |= Flags.InInitialEntityName;
            symbolName = getNameOfSymbolAsWritten(symbol);
            ctx.approximateLength += len(symbolName) + 1;
            ctx.flags ^= Flags.InInitialEntityName;
        }
        else
        {
            // lookup a ref to symbol within parent to handle export aliases
            if (parent != null)
            {
                var exports = ch.getExportsOfSymbol(parent);
                if (exports != null)
                {
                    // avoid exhaustive iteration in the common case
                    var (res, ok) = exports.Lookup(symbol.Name());
                    if (symbol.Name() != AstUtil.InternalSymbolNameExportEquals && !isLateBoundName(symbol.Name()) && ok && res != null && ch.getSymbolIfSameReference(res, symbol) != null)
                    {
                        symbolName = symbol.Name();
                    }
                    else
                    {
                        var results = new Dictionary<Symbol, string>(1);
                        foreach (var (name, ex) in exports.All())
                        {
                            if (ch.getSymbolIfSameReference(ex, symbol) != null && !isLateBoundName(name) && name != AstUtil.InternalSymbolNameExportEquals)
                            {
                                results[ex] = name;
                                // break // must collect all results and sort them - exports are randomly iterated
                            }
                        }
                        var resultSymbols = new Symbol[results.Count];
                        results.Keys.CopyTo(resultSymbols, 0);
                        if (resultSymbols.Length > 0)
                        {
                            ch.sortSymbols(resultSymbols);
                            symbolName = results[resultSymbols[0]];
                        }
                    }
                }
            }
        }

        var exportName = symbolName;
        if (len(symbolName) == 0)
        {
            Node name = null;
            foreach (var d in symbol.Declarations() ?? [])
            {
                name = AstUtil.GetNameOfDeclaration(d);
                if (name != null)
                {
                    break;
                }
            }
            if (name != null && AstUtil.IsComputedPropertyName(name) && AstUtil.IsEntityName(name.Expression()))
            {
                var lhs0 = createAccessFromSymbolChain(chain, index - 1, stopper, overrideTypeArguments);
                if (AstUtil.IsEntityName(lhs0))
                {
                    return f.NewIndexedAccessTypeNode(
                        f.NewParenthesizedTypeNode(f.NewTypeQueryNode(lhs0, null)),
                        f.NewTypeQueryNode(name.Expression(), null));
                }
                return lhs0;
            }
            symbolName = getNameOfSymbolAsWritten(symbol);
            exportName = symbol.Name();
        }
        ctx.approximateLength += len(symbolName) + 1;

        if (((ctx.flags & Flags.ForbidIndexedAccessSymbolReferences) == 0) && parent != null &&
            ch.getMembersOfSymbol(parent) != null && ch.getMembersOfSymbol(parent).Get(symbol.Name()) != null &&
            ch.getSymbolIfSameReference(ch.getMembersOfSymbol(parent).Get(symbol.Name()), symbol) != null)
        {
            // Should use an indexed access
            var lhs1 = createAccessFromSymbolChain(chain, index - 1, stopper, overrideTypeArguments);
            if (AstUtil.IsIndexedAccessTypeNode(lhs1))
            {
                return f.NewIndexedAccessTypeNode(
                    lhs1,
                    f.NewLiteralTypeNode(newStringLiteral(symbolName)));
            }
            return f.NewIndexedAccessTypeNode(
                f.NewTypeReferenceNode(lhs1, referenceTypeArguments(lhs1, typeParameterNodes)),
                f.NewLiteralTypeNode(newStringLiteral(symbolName)));
        }

        if (index > stopper && !ScannerUtil.IsIdentifierText(exportName, LanguageVariant.Standard))
        {
            // Type names can't reference exports with string literal names, so these
            // chains reach a value, as in (typeof ns)["a b"]
            var lhs2 = createAccessFromSymbolChain(chain, index - 1, stopper, overrideTypeArguments);
            if (!AstUtil.IsIndexedAccessTypeNode(lhs2))
            {
                lhs2 = f.NewParenthesizedTypeNode(f.NewTypeQueryNode(lhs2, null));
            }
            return f.NewIndexedAccessTypeNode(lhs2, f.NewLiteralTypeNode(newStringLiteral(exportName)));
        }

        var identifier = newIdentifier(symbolName, symbol);
        e.AddEmitFlags(identifier, EFNoAsciiEscaping);

        if (index > stopper)
        {
            var lhs = createAccessFromSymbolChain(chain, index - 1, stopper, overrideTypeArguments);
            if (AstUtil.IsIndexedAccessTypeNode(lhs))
            {
                return f.NewIndexedAccessTypeNode(lhs, f.NewLiteralTypeNode(newStringLiteral(exportName)));
            }
            if ((ctx.flags & Flags.UseInstantiationExpressions) != 0 && index < chain.Length - 1 && typeParameterNodes != null && typeParameterNodes.Nodes.Length != 0)
            {
                e.SetDisplayTypeArguments(identifier, typeParameterNodes);
            }
            return f.NewQualifiedName(lhs, identifier);
        }
        return identifier;
    }

    internal Node symbolToExpression(Symbol symbol, SymbolFlags mask)
    {
        ctx.tracker.TrackSymbol(symbol, ctx.enclosingDeclaration, mask);
        return symbolToExpressionWorker(symbol, mask);
    }

    internal Node symbolToExpressionWorker(Symbol symbol, SymbolFlags mask)
    {
        var chain = lookupSymbolChainWorker(symbol, mask, false);
        return createExpressionFromSymbolChain(chain, chain.Length - 1);
    }

    internal Node createExpressionFromSymbolChain(Symbol[] chain, int index)
    {
        var typeParameterNodes = lookupExpressionChainTypeArgumentNodes(chain, index);
        var symbol = chain[index];

        if (index == 0)
        {
            ctx.flags |= Flags.InInitialEntityName;
        }
        var symbolName = getNameOfSymbolAsWritten(symbol);
        if (index == 0)
        {
            ctx.flags ^= Flags.InInitialEntityName;
        }

        if (startsWithSingleOrDoubleQuote(symbolName) && CoreUtil.Some(symbol.Declarations(), hasNonGlobalAugmentationExternalModuleSymbol))
        {
            var specifierResult = getSpecifierForModuleSymbol(symbol, ModuleKind.None);
            ctx.approximateLength += 2 + len(specifierResult.specifier.AsString());
            return newStringLiteral(specifierResult.specifier.AsString());
        }

        if (index == 0 || canUsePropertyAccess(symbolName))
        {
            var identifier = newIdentifier(symbolName, symbol);
            e.AddEmitFlags(identifier, EFNoAsciiEscaping);
            ctx.approximateLength += 1 + len(symbolName);
            setDisplayTypeArgumentsIfAny(identifier, typeParameterNodes);
            if (index > 0)
            {
                var result = f.NewPropertyAccessExpression(createExpressionFromSymbolChain(chain, index - 1), null, identifier, NodeFlags.None);
                e.AddEmitFlags(result, EFNoIndentation);
                return result;
            }
            return identifier;
        }

        if (startsWithSquareBracket(symbolName))
        {
            symbolName = symbolName[1..(symbolName.Length - 1)];
        }

        Node expression = null;
        if (startsWithSingleOrDoubleQuote(symbolName) && (symbol.Flags() & SymbolFlags.EnumMember) == 0)
        {
            var literalText = StringUtil.UnquoteString(symbolName);
            ctx.approximateLength += len(literalText) + 2;
            expression = newStringLiteralEx(literalText, symbolName[0] == '\'');
        }
        else if (JsNumUtil.IsNumericLiteralName(symbolName))
        {
            // TODO: the follwing in strada would assert if the number is negative, but no such assertion exists here
            // Moreover, what's even guaranteeing the name *isn't* -1 here anyway? Needs double-checking.
            ctx.approximateLength += len(symbolName);
            expression = f.NewNumericLiteral(symbolName, TokenFlags.None);
        }
        if (expression == null)
        {
            ctx.approximateLength += len(symbolName);
            expression = newIdentifier(symbolName, symbol);
            e.AddEmitFlags(expression, EFNoAsciiEscaping);
            setDisplayTypeArgumentsIfAny(expression, typeParameterNodes);
        }
        ctx.approximateLength += 2; // []
        return f.NewElementAccessExpression(createExpressionFromSymbolChain(chain, index - 1), null, expression, NodeFlags.None);
    }
}

public static partial class CheckerUtil
{
    internal static bool canUsePropertyAccess(string name)
    {
        if (len(name) == 0)
        {
            return false;
        }
        // TODO: in strada, this only used `isIdentifierStart` on the first character, while this checks the whole string for validity
        // - possible strada bug?
        if (name.StartsWith('#'))
        {
            return name.Length > 1 && ScannerUtil.IsIdentifierText(name[1..], LanguageVariant.Standard);
        }
        return ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard);
    }

    internal static bool startsWithSingleOrDoubleQuote(string str) => str.StartsWith('\'') || str.StartsWith('"');

    internal static bool startsWithSquareBracket(string str) => str.StartsWith('[');

    internal static bool isDefaultBindingContext(Node location) => location.Kind == Kind.SourceFile || AstUtil.IsAmbientModule(location);
}

public sealed partial class NodeBuilderImpl
{
    internal string getNameOfSymbolFromNameType(Symbol symbol)
    {
        if (ch.valueSymbolLinks.Has(symbol))
        {
            var nameType = ch.valueSymbolLinks.Get(symbol).getNameType();
            if (nameType == null)
            {
                return "";
            }
            if ((nameType.flags & TypeFlags.StringOrNumberLiteral) != 0)
            {
                string name = "";
                switch (nameType.AsLiteralType().value)
                {
                    case string v:
                        name = v;
                        break;
                    case Number v:
                        name = v.String();
                        break;
                }
                if (!ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard) && !JsNumUtil.IsNumericLiteralName(name))
                {
                    return ch.valueToString(nameType.AsLiteralType().value);
                }
                if (JsNumUtil.IsNumericLiteralName(name) && name.StartsWith('-'))
                {
                    return $"[{name}]";
                }
                return name;
            }
            if ((nameType.flags & TypeFlags.UniqueESSymbol) != 0)
            {
                var text = getNameOfSymbolAsWritten(nameType.AsUniqueESSymbolType().symbol);
                return $"[{text}]";
            }
        }
        return "";
    }

    /**
    * Gets a human-readable name for a symbol.
    * Should *not* be used for the right-hand side of a `.` -- use `symbolName(symbol)` for that instead.
    *
    * Unlike `symbolName(symbol)`, this will include quotes if the name is from a string literal.
    * It will also use a representation of a number as written instead of a decimal form, e.g. `0o11` instead of `9`.
     */
    internal string getNameOfSymbolAsWritten(Symbol symbol)
    {
        if (ctx.remappedSymbolReferences != null && ctx.remappedSymbolReferences.TryGetValue(AstUtil.GetSymbolId(symbol), out var result))
        {
            symbol = result;
        }
        if (symbol.Name() == AstUtil.InternalSymbolNameDefault && ((ctx.flags & Flags.UseAliasDefinedOutsideCurrentScope) == 0) &&
            // If it's not the first part of an entity name, it must print as `default`
            (((ctx.flags & Flags.InInitialEntityName) == 0) ||
            // if the symbol is synthesized, it will only be referenced externally it must print as `default`
            len(symbol.Declarations()) == 0 ||
            // if not in the same binding context (source file, module declaration), it must print as `default`
            (ctx.enclosingDeclaration != null && AstUtil.FindAncestor(symbol.Declarations()[0], isDefaultBindingContext) != AstUtil.FindAncestor(ctx.enclosingDeclaration, isDefaultBindingContext))))
        {
            return "default";
        }
        if (len(symbol.Declarations()) > 0)
        {
            var name = CoreUtil.FirstNonNil<Node, Node>(symbol.Declarations(), AstUtil.GetNameOfDeclaration); // Try using a declaration with a name, first
            if (name != null)
            {
                // !!! TODO: JS Object.defineProperty declarations
                // if ast.IsCallExpression(declaration) && ast.IsBindableObjectDefinePropertyCall(declaration) {
                // 	return symbol.Name
                // }
                if (AstUtil.IsComputedPropertyName(name) && (symbol.CheckFlags() & CheckFlags.Late) == 0)
                {
                    if (ch.valueSymbolLinks.Has(symbol) && ch.valueSymbolLinks.Get(symbol).getNameType() != null && (ch.valueSymbolLinks.Get(symbol).getNameType().flags & TypeFlags.StringOrNumberLiteral) != 0)
                    {
                        var nameTypeResult = getNameOfSymbolFromNameType(symbol);
                        if (len(nameTypeResult) > 0)
                        {
                            return nameTypeResult;
                        }
                    }
                }
                return ScannerUtil.DeclarationNameToString(name);
            }
            var declaration = symbol.Declarations()[0]; // Declaration may be nameless, but we'll try anyway
            if (declaration.Parent != null && declaration.Parent.Kind == Kind.VariableDeclaration)
            {
                return ScannerUtil.DeclarationNameToString(declaration.Parent.AsVariableDeclaration().Name());
            }
            if (AstUtil.IsClassExpression(declaration) || AstUtil.IsFunctionExpression(declaration) || AstUtil.IsArrowFunction(declaration))
            {
                if (ctx != null && !ctx.encounteredError && (ctx.flags & Flags.AllowAnonymousIdentifier) == 0)
                {
                    ctx.encounteredError = true;
                }
                switch (declaration.Kind)
                {
                    case Kind.ClassExpression:
                        return "(Anonymous class)";
                    case Kind.FunctionExpression:
                    case Kind.ArrowFunction:
                        return "(Anonymous function)";
                }
            }
        }
        var name2 = getNameOfSymbolFromNameType(symbol);
        if (len(name2) > 0)
        {
            return name2;
        }
        return AstUtil.EscapeInternalSymbolName(symbol.Name());
    }

    // The full set of type parameters for a generic class or interface type consists of its outer type parameters plus
    // its locally declared type parameters.
    internal Type[] getTypeParametersOfClassOrInterface(Symbol symbol)
    {
        var result = new List<Type>();
        result.AddRange(ch.getOuterTypeParametersOfClassOrInterface(symbol) ?? []);
        result.AddRange(ch.getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol) ?? []);
        return result.ToArray();
    }

    internal NodeList lookupTypeParameterNodes(Symbol[] chain, int index)
    {
        Debug.Assert(chain != null && 0 <= index && index < chain.Length);
        var symbol = chain[index];
        var symbolId = AstUtil.GetSymbolId(symbol);
        if (ctx.typeParameterSymbolList.Has(symbolId))
        {
            return null;
        }
        ctx.typeParameterSymbolList.Add(symbolId);

        if ((ctx.flags & Flags.WriteTypeParametersInQualifiedName) != 0 && index < (chain.Length - 1))
        {
            var typeArgumentNodes = lookupInstantiatedTypeArgumentNodes(chain, index);
            if (typeArgumentNodes != null)
            {
                return typeArgumentNodes;
            }
            else
            {
                var typeParameterNodes = typeParametersToTypeParameterDeclarations(symbol);
                if (len(typeParameterNodes) > 0)
                {
                    return f.NewNodeList(typeParameterNodes);
                }
                return null;
            }
        }

        return null;
    }

    // TODO: move `lookupSymbolChain` and co to `symbolaccessibility.go` (but getSpecifierForModuleSymbol uses much context which makes that hard?)
    internal Symbol[] lookupSymbolChain(Symbol symbol, SymbolFlags meaning, bool yieldModuleSymbol)
    {
        ctx.tracker.TrackSymbol(symbol, ctx.enclosingDeclaration, meaning);
        return lookupSymbolChainWorker(symbol, meaning, yieldModuleSymbol);
    }

    internal Symbol[] lookupSymbolChainWorker(Symbol symbol, SymbolFlags meaning, bool yieldModuleSymbol)
    {
        // Try to get qualified name if the symbol is not a type parameter and there is an enclosing declaration.
        Symbol[] chain;
        var isTypeParameter = (symbol.Flags() & SymbolFlags.TypeParameter) != 0;
        if (!isTypeParameter && (ctx.enclosingDeclaration != null || (ctx.flags & Flags.UseFullyQualifiedType) != 0) && ((ctx.internalFlags & InternalFlags.DoNotIncludeSymbolChain) == 0))
        {
            var res = getSymbolChain(symbol, meaning /*endOfChain*/, true, yieldModuleSymbol);
            chain = res;
            Debug.Assert(chain != null);
            Debug.Assert(chain.Length > 0);
        }
        else
        {
            chain = [symbol];
        }
        return chain;
    }

    /** @param endOfChain Set to false for recursive calls; non-recursive calls should always output something. */
    internal Symbol[] getSymbolChain(Symbol symbol, SymbolFlags meaning, bool endOfChain, bool yieldModuleSymbol)
    {
        var accessibleSymbolChain = ch.getAccessibleSymbolChain(symbol, ctx.enclosingDeclaration, meaning, (ctx.flags & Flags.UseOnlyExternalAliasing) != 0);
        var qualifierMeaning = meaning;
        if (len(accessibleSymbolChain) > 1)
        {
            qualifierMeaning = getQualifiedLeftMeaning(meaning);
        }
        if (len(accessibleSymbolChain) == 0 ||
            ch.needsQualification(accessibleSymbolChain[0], ctx.enclosingDeclaration, qualifierMeaning))
        {
            // Go up and add our parent.
            var root = symbol;
            if (len(accessibleSymbolChain) > 0)
            {
                root = accessibleSymbolChain[0];
            }
            var parents = ch.getContainersOfSymbol(root, ctx.enclosingDeclaration, meaning);
            if (len(parents) > 0)
            {
                var parentSpecifiers = CoreUtil.Map(parents, symbol =>
                {
                    if (CoreUtil.Some(symbol.Declarations(), hasNonGlobalAugmentationExternalModuleSymbol))
                    {
                        return new sortedSymbolNamePair { sym = symbol, name = getSpecifierForModuleSymbol(symbol, ModuleKind.None).specifier.AsString() };
                    }
                    return new sortedSymbolNamePair { sym = symbol, name = "" };
                });
                GoSort.SortStableFunc<sortedSymbolNamePair>(parentSpecifiers, sortByBestName);
                foreach (var pair in parentSpecifiers)
                {
                    var parent = pair.sym;
                    var parentChain = getSymbolChain(parent, getQualifiedLeftMeaning(meaning), false, yieldModuleSymbol);
                    if (len(parentChain) > 0)
                    {
                        if (parent.Exports() != null)
                        {
                            var (exported, ok) = parent.Exports().Lookup(AstUtil.InternalSymbolNameExportEquals);
                            if (ok && ch.getSymbolIfSameReference(exported, symbol) != null)
                            {
                                // parentChain root _is_ symbol - symbol is a module export=, so it kinda looks like it's own parent
                                // No need to lookup an alias for the symbol in itself
                                accessibleSymbolChain = parentChain;
                                break;
                            }
                        }
                        var nextSyms = accessibleSymbolChain;
                        if (len(nextSyms) == 0)
                        {
                            var fallback = ch.getAliasForSymbolInContainer(parent, symbol);
                            if (fallback == null)
                            {
                                fallback = symbol;
                            }
                            nextSyms = [fallback];
                        }
                        accessibleSymbolChain = [.. parentChain, .. nextSyms];
                        break;
                    }
                }
            }
        }
        if (len(accessibleSymbolChain) > 0)
        {
            return accessibleSymbolChain;
        }
        if (
        // If this is the last part of outputting the symbol, always output. The cases apply only to parent symbols.
        endOfChain ||
            // If a parent symbol is an anonymous type, don't write it.
            ((symbol.Flags() & (SymbolFlags.TypeLiteral | SymbolFlags.ObjectLiteral)) == 0))
        {
            // If a parent symbol is an external module, don't write it. (We prefer just `x` vs `"foo/bar".x`.)
            if (!endOfChain && !yieldModuleSymbol && CoreUtil.Some(symbol.Declarations(), hasNonGlobalAugmentationExternalModuleSymbol))
            {
                return null;
            }
            return [symbol];
        }
        return null;
    }

    internal int sortByBestName(sortedSymbolNamePair a, sortedSymbolNamePair b)
    {
        var specifierA = a.name;
        var specifierB = b.name;
        if (len(specifierA) > 0 && len(specifierB) > 0)
        {
            var isBRelative = TsPathUtil.PathIsRelative(specifierB);
            if (TsPathUtil.PathIsRelative(specifierA) == isBRelative)
            {
                // Both relative or both non-relative, sort by number of parts
                return ModuleSpecifiersUtil.CountPathComponents(specifierA) - ModuleSpecifiersUtil.CountPathComponents(specifierB);
            }
            if (isBRelative)
            {
                // A is non-relative, B is relative: prefer A
                return -1;
            }
            // A is relative, B is non-relative: prefer B
            return 1;
        }
        return ch.compareSymbols(a.sym, b.sym); // must sort symbols for stable ordering
    }
}

public static partial class CheckerUtil
{
    internal static bool canHaveModuleSpecifier(Node node)
    {
        if (node == null)
        {
            return false;
        }
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.BindingElement:
            case Kind.ImportDeclaration:
            case Kind.ExportDeclaration:
            case Kind.ImportEqualsDeclaration:
            case Kind.ImportClause:
            case Kind.NamespaceExport:
            case Kind.NamespaceImport:
            case Kind.ExportSpecifier:
            case Kind.ImportSpecifier:
            case Kind.ImportType:
                return true;
        }
        return false;
    }

    public static Node TryGetModuleSpecifierFromDeclaration(Node node)
    {
        var res = tryGetModuleSpecifierFromDeclarationWorker(node);
        if (res == null || !AstUtil.IsStringLiteral(res))
        {
            return null;
        }
        return res;
    }

    internal static Node tryGetModuleSpecifierFromDeclarationWorker(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.BindingElement:
            {
                var moduleCall = AstUtil.FindAncestor(node.Initializer(), node =>
                    AstUtil.IsRequireCall(node, true /*requireStringLiteralLikeArgument*/) || AstUtil.IsImportCall(node));
                if (moduleCall == null)
                {
                    return null;
                }
                return moduleCall.Arguments()[0];
            }
            case Kind.ImportDeclaration:
            case Kind.ExportDeclaration:
            case Kind.JSDocImportTag:
                return node.ModuleSpecifier();
            case Kind.ImportEqualsDeclaration:
            {
                var @ref = node.AsImportEqualsDeclaration().ModuleReference;
                if (@ref.Kind != Kind.ExternalModuleReference)
                {
                    return null;
                }
                return @ref.Expression();
            }
            case Kind.ImportClause:
                if (AstUtil.IsImportDeclaration(node.Parent))
                {
                    return node.Parent.ModuleSpecifier();
                }
                return node.Parent.ModuleSpecifier();
            case Kind.NamespaceExport:
                return node.Parent.ModuleSpecifier();
            case Kind.NamespaceImport:
                if (AstUtil.IsImportDeclaration(node.Parent.Parent))
                {
                    return node.Parent.Parent.ModuleSpecifier();
                }
                return node.Parent.Parent.ModuleSpecifier();
            case Kind.ExportSpecifier:
                return node.Parent.Parent.ModuleSpecifier();
            case Kind.ImportSpecifier:
                if (AstUtil.IsImportDeclaration(node.Parent.Parent.Parent))
                {
                    return node.Parent.Parent.Parent.ModuleSpecifier();
                }
                return node.Parent.Parent.Parent.ModuleSpecifier();
            case Kind.ImportType:
                if (AstUtil.IsLiteralImportTypeNode(node))
                {
                    return node.AsImportTypeNode().Argument.AsLiteralTypeNode().Literal;
                }
                return null;
            default:
                Debug.AssertNever(node);
                return null;
        }
    }
}

public sealed partial class NodeBuilderImpl
{
    internal moduleSpecifierResult getSpecifierForModuleSymbol(Symbol symbol, ModuleKind overrideImportMode)
    {
        var enclosingDeclaration = e.MostOriginal(ctx.enclosingDeclaration);
        Node originalModuleSpecifier = null;
        if (canHaveModuleSpecifier(enclosingDeclaration))
        {
            originalModuleSpecifier = TryGetModuleSpecifierFromDeclaration(enclosingDeclaration);
        }
        Type originalImportAttributesType = null;
        if (originalModuleSpecifier != null)
        {
            originalImportAttributesType = ch.getImportAttributesTypeForModuleSpecifier(originalModuleSpecifier);
        }

        var file = AstUtil.GetDeclarationOfKind(symbol, Kind.SourceFile);
        if (file == null)
        {
            var equivalentSymbol = CoreUtil.FirstNonNil<Node, Symbol>(symbol.Declarations(), d => ch.getFileSymbolIfFileSymbolExportEqualsContainer(d, symbol));
            if (equivalentSymbol != null)
            {
                file = AstUtil.GetDeclarationOfKind(equivalentSymbol, Kind.SourceFile);
            }
        }

        if (file == null)
        {
            var declaration = CoreUtil.Find(symbol.Declarations(), AstUtil.IsModuleWithStringLiteralName);
            if (declaration != null)
            {
                var specifier = TsPathUtil.ToModuleSpecifier(declaration.Name().Text());
                if (originalImportAttributesType != null && moduleSpecifierResolvesToSymbol(specifier, originalImportAttributesType, symbol))
                {
                    return new moduleSpecifierResult { specifier = specifier, importAttributesType = originalImportAttributesType };
                }
                return new moduleSpecifierResult { specifier = specifier, importAttributesType = ch.getTypeOfModuleImportAttributes(symbol) };
            }
            var (ambientSpecifier, ok) = AstUtil.TryGetAmbientModuleNameFromSymbolName(symbol.Name());
            if (ok)
            {
                return new moduleSpecifierResult { specifier = TsPathUtil.ToModuleSpecifier(ambientSpecifier) };
            }
        }
        if (ctx.enclosingFile == null)
        {
            var (ambientSpecifier, ok) = AstUtil.TryGetAmbientModuleNameFromSymbolName(symbol.Name());
            if (ok)
            {
                return new moduleSpecifierResult { specifier = TsPathUtil.ToModuleSpecifier(ambientSpecifier) };
            }
            return new moduleSpecifierResult { specifier = AstUtil.GetSourceFileOfModule(symbol).FileName().AsModuleSpecifier() };
        }

        var contextFile = ctx.enclosingFile;
        var resolutionMode = overrideImportMode;
        if (resolutionMode == ModuleKind.None && originalModuleSpecifier != null)
        {
            resolutionMode = ch.program.GetModeForUsageLocation(contextFile, originalModuleSpecifier);
        }
        else if (resolutionMode == ModuleKind.None && contextFile != null)
        {
            resolutionMode = ch.program.GetDefaultResolutionModeForFile(contextFile);
        }
        var cacheKey = new ModeAwareCacheKey(contextFile.PathKey().AsString(), resolutionMode);
        var links = symbolLinks.Get(symbol);
        if (links.specifierCache == null)
        {
            links.specifierCache = new Dictionary<ModeAwareCacheKey, moduleSpecifierResult>();
        }
        if (links.specifierCache.TryGetValue(cacheKey, out var cachedResult))
        {
            return moduleSpecifierResultForSymbol(cachedResult, originalImportAttributesType, symbol);
        }
        // For declaration bundles, we need to generate absolute paths relative to the common source dir for imports,
        // just like how the declaration emitter does for the ambient module declarations - we can easily accomplish this
        // using the `baseUrl` compiler option (which we would otherwise never use in declaration emit) and a non-relative
        // specifier preference
        var host = ctx.host;
        var specifierCompilerOptions = ch.compilerOptions;
        var specifierPref = ImportModuleSpecifierPreference.ProjectRelative;
        var endingPref = ImportModuleSpecifierEndingPreference.None;
        if (resolutionMode == ModuleKind.ESNext)
        {
            endingPref = ImportModuleSpecifierEndingPreference.Js;
        }
        var moduleSpecifiersResult = ModuleSpecifiersUtil.GetModuleSpecifiers(
            symbol,
            ch,
            specifierCompilerOptions,
            contextFile,
            host,
            new UserPreferences
            {
                ImportModuleSpecifierPreference = specifierPref,
                ImportModuleSpecifierEnding = endingPref,
            },
            new ModuleSpecifierOptions
            {
                OverrideImportMode = overrideImportMode,
            },
            false /*forAutoImports*/);
        Debug.Assert(len(moduleSpecifiersResult.Specifiers) > 0);
        var result = new moduleSpecifierResult { specifier = moduleSpecifiersResult.Specifiers[0] };
        if (moduleSpecifiersResult.AmbientModuleSymbol != null)
        {
            result.importAttributesType = ch.getTypeOfModuleImportAttributes(moduleSpecifiersResult.AmbientModuleSymbol);
        }
        links.specifierCache[cacheKey] = result;
        return moduleSpecifierResultForSymbol(result, originalImportAttributesType, symbol);
    }

    internal moduleSpecifierResult moduleSpecifierResultForSymbol(moduleSpecifierResult result, Type importAttributesType, Symbol symbol)
    {
        if (importAttributesType != null && moduleSpecifierResolvesToSymbol(result.specifier, importAttributesType, symbol))
        {
            result.importAttributesType = importAttributesType;
        }
        result.specifier = rewriteContentMappedModuleSpecifier(result.specifier);
        return result;
    }

    internal ModuleSpecifier rewriteContentMappedModuleSpecifier(ModuleSpecifier specifier)
    {
        if ((ctx.internalFlags & InternalFlags.RewriteModuleSpecifiers) != 0 && ch.compilerOptions.RewriteRelativeImportExtensions.IsTrue())
        {
            var allRewrites = ctx.host.ContentMapperExtensionRewrites();
            ReadOnlySpan<ExtensionRewrite> rewrites = allRewrites;
            var caseSensitivity = ctx.host.CaseSensitivity();
            if (ctx.enclosingFile != null)
            {
                rewrites = rewriteContentMappedModuleSpecifier_rewritesForImport(allRewrites, ctx.enclosingFile.FileName(), specifier, ctx.host.ContentMapperExtensionForFileName, caseSensitivity);
            }
            if (specifier.ShouldRewriteExtension(rewrites, caseSensitivity))
            {
                var (rewritten, _) = specifier.RewriteExtension(rewrites, caseSensitivity);
                return rewritten;
            }
        }
        return specifier;
    }

    internal bool moduleSpecifierResolvesToSymbol(ModuleSpecifier specifier, Type importAttributesType, Symbol symbol)
    {
        var location = ctx.enclosingDeclaration;
        if (location == null && ctx.enclosingFile != null)
        {
            location = ctx.enclosingFile.AsNode();
        }
        if (location == null)
        {
            return false;
        }
        var resolved = ch.resolveExternalModule(location, specifier.AsString(), null, null, false /*isForAugmentation*/, importAttributesType);
        return resolved != null && ch.getMergedSymbol(resolved) == ch.getMergedSymbol(symbol);
    }

    internal Node createImportAttributesForModuleSpecifier(moduleSpecifierResult result, ModuleKind importModeOverride)
    {
        var isEmptyAttributesType = result.importAttributesType == null || ch.isEmptyObjectType(result.importAttributesType);
        if (isEmptyAttributesType && importModeOverride == ModuleKind.None)
        {
            return null;
        }

        Symbol[] properties = null;
        if (!isEmptyAttributesType)
        {
            properties = (Symbol[])ch.getPropertiesOfType(result.importAttributesType).Clone();
        }
        if (properties != null)
        {
            GoSort.SortFunc<Symbol>(properties, (a, b) => StringUtil.CompareCodePoints(a.Name(), b.Name()));
        }
        var attributes = new List<Node>(len(properties) + 1);
        var resolutionMode = "";
        if (importModeOverride != ModuleKind.None)
        {
            resolutionMode = CoreUtil.IfElse(importModeOverride == ModuleKind.ESNext, "import", "require");
            attributes.Add(f.NewImportAttribute(newStringLiteral("resolution-mode"), newStringLiteral(resolutionMode)));
            ctx.approximateLength += len("resolution-mode") + len(resolutionMode) + 6; // `"resolution-mode": "value"`
        }
        if (properties != null)
        {
            foreach (var property in properties)
            {
                var name = property.Name();
                var propertyType = ch.getTypeOfSymbol(property);
                if ((propertyType.flags & TypeFlags.StringLiteral) == 0)
                {
                    continue;
                }
                var value = getStringLiteralValue(propertyType);
                Node nameNode;
                if (ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard))
                {
                    nameNode = f.NewIdentifier(name);
                }
                else
                {
                    nameNode = newStringLiteral(name);
                    ctx.approximateLength += 2;
                }
                attributes.Add(f.NewImportAttribute(nameNode, newStringLiteral(value)));
                ctx.approximateLength += len(name) + len(value) + 4; // `name: "value"`
            }
        }
        if (attributes.Count == 0)
        {
            return null;
        }
        ctx.approximateLength += 16 + 2 * (attributes.Count - 1); // `, { with: { , ... , } }`
        return f.NewImportAttributes(Kind.WithKeyword, f.NewNodeList(attributes.ToArray()), false);
    }

    internal Node typeParameterToDeclarationWithConstraint(Type typeParameter, Node constraintNode)
    {
        var restoreFlags = saveRestoreFlags();
        ctx.flags &= ~Flags.WriteTypeParametersInQualifiedName; // Avoids potential infinite loop when building for a claimspace with a generic
        var modifiers = AstUtil.CreateModifiersFromModifierFlags(ch.getTypeParameterModifiers(typeParameter), f.NewModifier);
        ModifierList modifiersList = null;
        if (len(modifiers) > 0)
        {
            modifiersList = f.NewModifierList(modifiers);
        }
        var name = typeParameterToName(typeParameter);
        var defaultParameter = ch.getDefaultFromTypeParameter(typeParameter);
        Node defaultParameterDeclarationNode = null;
        if (defaultParameter != null)
        {
            defaultParameterDeclarationNode = typeToTypeNode(defaultParameter);
        }
        restoreFlags();
        return f.NewTypeParameterDeclaration(
            modifiersList,
            name.AsNode(),
            constraintNode,
            null, // expression
            defaultParameterDeclarationNode);
    }

    /**
    * Unlike the utilities `setTextRange`, this checks if the `location` we're trying to set on `range` is within the
    * same file as the active context. If not, the range is not applied. This prevents us from copying ranges across files,
    * which will confuse the node printer (as it assumes all node ranges are within the current file).
    * Additionally, if `range` _isn't synthetic_, or isn't in the current file, it will _copy_ it to _remove_ its' position
    * information.
    *
    * It also calls `setOriginalNode` to setup a `.original` pointer, since you basically *always* want these in the node builder.
     */
    internal Node setTextRange(Node range_, Node location)
    {
        if (range_ == null)
        {
            return range_;
        }
        if (!AstUtil.NodeIsSynthesized(range_) || ((range_.Flags & NodeFlags.Synthesized) == 0) || ctx.enclosingFile == null || ctx.enclosingFile != AstUtil.GetSourceFileOfNode(e.MostOriginal(range_)))
        {
            var original0 = range_;
            range_ = range_.Clone(f); // if `range` is synthesized or originates in another file, copy it so it definitely has synthetic positions
            range_.Loc = CoreUtil.NewTextRange(-1, -1);
            if (idToSymbol.TryGetValue(original0, out var symbol))
            {
                idToSymbol[range_] = symbol;
            }
        }
        if (range_ == location || location == null)
        {
            return range_;
        }
        // Don't overwrite the original node if `range` has an `original` node that points either directly or indirectly to `location`
        var original = e.Original(range_);
        while (original != null && original != location)
        {
            original = e.Original(original);
        }
        if (original == null)
        {
            e.SetOriginalEx(range_, location, true);
        }

        // only set positions if range comes from the same file since copying text across files isn't supported by the emitter
        if (ctx.enclosingFile != null && ctx.enclosingFile == AstUtil.GetSourceFileOfNode(e.MostOriginal(location)))
        {
            range_.Loc = location.Loc;
            return range_;
        }
        else
        {
            range_.Loc = CoreUtil.NewTextRange(-1, -1);
        }
        return range_;
    }

    internal bool typeParameterShadowsOtherTypeParameterInScope(string name, Type typeParameter)
    {
        var result = ch.resolveName(ctx.enclosingDeclaration, name, SymbolFlags.Type, null, false, false);
        if (result != null && (result.Flags() & SymbolFlags.TypeParameter) != 0)
        {
            return result != typeParameter.symbol;
        }
        return false;
    }

    internal Identifier typeParameterToName(Type typeParameter)
    {
        if ((ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0)
        {
            var (cached, ok) = ctx.typeParameterNames.Get(typeParameter.id);
            if (ok)
            {
                return cached;
            }
        }
        var result = symbolToName(typeParameter.symbol, SymbolFlags.Type /*expectsIdentifier*/, true);
        if (!AstUtil.IsIdentifier(result))
        {
            return f.NewIdentifier("(Missing type parameter)").AsIdentifier();
        }
        if (typeParameter.symbol != null && len(typeParameter.symbol.Declarations()) > 0)
        {
            var decl = typeParameter.symbol.Declarations()[0];
            if (decl != null && AstUtil.IsTypeParameterDeclaration(decl))
            {
                result = setTextRange(result, decl.Name());
            }
        }
        if ((ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0)
        {
            var rawText = result.Text();
            var (i, _) = ctx.typeParameterNamesByTextNextNameCount.Get(rawText);
            var text = rawText;

            while (true)
            {
                if (!ctx.typeParameterNamesByText.Has(text) && !typeParameterShadowsOtherTypeParameterInScope(text, typeParameter))
                {
                    break;
                }
                i++;
                text = $"{rawText}_{i}";
            }

            if (text != rawText)
            {
                // !!! TODO: smuggle type arguments out
                // const typeArguments = getIdentifierTypeArguments(result);
                result = newIdentifier(text, typeParameter.symbol);
                // setIdentifierTypeArguments(result, typeArguments);
            }

            // avoiding iterations of the above loop turns out to be worth it when `i` starts to get large, so we cache the max
            // `i` we've used thus far, to save work later
            ctx.typeParameterNamesByTextNextNameCount.Set(rawText, i);
            ctx.typeParameterNames.Set(typeParameter.id, result.AsIdentifier());
            ctx.typeParameterNamesByText.Add(text);
        }

        return result.AsIdentifier();
    }

    internal bool isMappedTypeHomomorphic(Type mapped) => ch.getHomomorphicTypeVariable(mapped) != null;

    internal bool isHomomorphicMappedTypeWithNonHomomorphicInstantiation(MappedType mapped) =>
        mapped.target != null && !isMappedTypeHomomorphic(mapped.AsType()) && isMappedTypeHomomorphic(mapped.target);

    internal Node createMappedTypeNodeFromType(Type t)
    {
        Debug.Assert((t.Flags() & TypeFlags.Object) != 0);
        var mapped = t.AsMappedType();
        Node readonlyToken = null;
        if (mapped.declaration.ReadonlyToken != null)
        {
            readonlyToken = f.NewToken(mapped.declaration.ReadonlyToken.Kind);
        }
        Node questionToken = null;
        if (mapped.declaration.QuestionToken != null)
        {
            questionToken = f.NewToken(mapped.declaration.QuestionToken.Kind);
        }
        Node appropriateConstraintTypeNode;
        Node newTypeVariable = null;
        var templateType = ch.getTemplateTypeFromMappedType(t);
        var typeParameter = ch.getTypeParameterFromMappedType(t);

        // If the mapped type isn't `keyof` constraint-declared, _but_ still has modifiers preserved, and its naive instantiation won't preserve modifiers because its constraint isn't `keyof` constrained, we have work to do
        var needsModifierPreservingWrapper = !ch.isMappedTypeWithKeyofConstraintDeclaration(t) &&
            (ch.getModifiersTypeFromMappedType(t).flags & TypeFlags.Unknown) == 0 &&
            (ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0 &&
            !((ch.getConstraintTypeFromMappedType(t).flags & TypeFlags.TypeParameter) != 0 && (ch.getConstraintOfTypeParameter(ch.getConstraintTypeFromMappedType(t)).flags & TypeFlags.Index) != 0);

        if (ch.isMappedTypeWithKeyofConstraintDeclaration(t))
        {
            // We have a { [P in keyof T]: X }
            // We do this to ensure we retain the toplevel keyof-ness of the type which may be lost due to keyof distribution during `getConstraintTypeFromMappedType`
            if ((ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0 && isHomomorphicMappedTypeWithNonHomomorphicInstantiation(mapped))
            {
                var newConstraintParam = ch.newTypeParameter(
                    ch.newSymbol(SymbolFlags.TypeParameter, "T"));
                var name = typeParameterToName(newConstraintParam);
                var target = t.Target();
                newTypeVariable = f.NewTypeReferenceNode(name.AsNode(), null);
                templateType = ch.instantiateType(ch.getTemplateTypeFromMappedType(target), newTypeMapper([ch.getTypeParameterFromMappedType(target), ch.getModifiersTypeFromMappedType(target)], [typeParameter, newConstraintParam]));
            }
            var indexTarget = newTypeVariable;
            if (indexTarget == null)
            {
                indexTarget = typeToTypeNode(ch.getModifiersTypeFromMappedType(t));
            }
            appropriateConstraintTypeNode = f.NewTypeOperatorNode(Kind.KeyOfKeyword, indexTarget);
        }
        else if (needsModifierPreservingWrapper)
        {
            // So, step 1: new type variable
            var newParam = ch.newTypeParameter(
                ch.newSymbol(SymbolFlags.TypeParameter, "T"));
            var name = typeParameterToName(newParam);
            newTypeVariable = f.NewTypeReferenceNode(name.AsNode(), null);
            // step 2: make that new type variable itself the constraint node, making the mapped type `{[K in T_1]: Template}`
            appropriateConstraintTypeNode = newTypeVariable;
        }
        else
        {
            appropriateConstraintTypeNode = typeToTypeNode(ch.getConstraintTypeFromMappedType(t));
        }

        // nameType and templateType nodes have to be in the new scope
        var cleanup = enterNewScope(mapped.declaration.AsNode(), null, [ch.getTypeParameterFromMappedType(t)], null, null);
        var typeParameterDeclarationNode = typeParameterToDeclarationWithConstraint(typeParameter, appropriateConstraintTypeNode);
        Node nameTypeNode = null;
        if (mapped.declaration.NameType != null)
        {
            nameTypeNode = typeToTypeNode(ch.getNameTypeFromMappedType(t));
        }
        var templateTypeNode = typeToTypeNode(ch.removeMissingType(
            templateType,
            (getMappedTypeModifiers(t) & MappedTypeModifiers.IncludeOptional) != 0));
        cleanup();
        var result = f.NewMappedTypeNode(
            readonlyToken,
            typeParameterDeclarationNode,
            nameTypeNode,
            questionToken,
            templateTypeNode,
            null);
        ctx.approximateLength += 10;
        e.AddEmitFlags(result, EFSingleLine);

        if ((ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0 && isHomomorphicMappedTypeWithNonHomomorphicInstantiation(mapped))
        {
            // homomorphic mapped type with a non-homomorphic naive inlining
            // wrap it with a conditional like `SomeModifiersType extends infer U ? {..the mapped type...} : never` to ensure the resulting
            // type stays homomorphic

            var rawConstraintTypeFromDeclaration = getTypeFromTypeNode(mapped.declaration.TypeParameter.AsTypeParameterDeclaration().Constraint.Type(), false);
            if (rawConstraintTypeFromDeclaration != null)
            {
                rawConstraintTypeFromDeclaration = ch.getConstraintOfTypeParameter(rawConstraintTypeFromDeclaration);
            }
            if (rawConstraintTypeFromDeclaration == null)
            {
                rawConstraintTypeFromDeclaration = ch.unknownType;
            }
            var originalConstraint = ch.instantiateType(rawConstraintTypeFromDeclaration, mapped.mapper);

            Node originalConstraintNode = null;
            if ((originalConstraint.flags & TypeFlags.Unknown) == 0)
            {
                originalConstraintNode = typeToTypeNode(originalConstraint);
            }

            return f.NewConditionalTypeNode(
                typeToTypeNode(ch.getModifiersTypeFromMappedType(t)),
                f.NewInferTypeNode(f.NewTypeParameterDeclaration(null, newTypeVariable.AsTypeReferenceNode().TypeName.Clone(f), originalConstraintNode, null, null)),
                result,
                f.NewKeywordTypeNode(Kind.NeverKeyword));
        }
        else if (needsModifierPreservingWrapper)
        {
            // and step 3: once the mapped type is reconstructed, create a `ConstraintType extends infer T_1 extends keyof ModifiersType ? {[K in T_1]: Template} : never`
            // subtly different from the `keyof` constraint case, by including the `keyof` constraint on the `infer` type parameter, it doesn't rely on the constraint type being itself
            // constrained to a `keyof` type to preserve its modifier-preserving behavior. This is all basically because we preserve modifiers for a wider set of mapped types than
            // just homomorphic ones.
            return f.NewConditionalTypeNode(
                typeToTypeNode(ch.getConstraintTypeFromMappedType(t)),
                f.NewInferTypeNode(f.NewTypeParameterDeclaration(null, newTypeVariable.AsTypeReferenceNode().TypeName.Clone(f), f.NewTypeOperatorNode(Kind.KeyOfKeyword, typeToTypeNode(ch.getModifiersTypeFromMappedType(t))), null, null)),
                result,
                f.NewKeywordTypeNode(Kind.NeverKeyword));
        }

        return result;
    }

    internal Node typePredicateToTypePredicateNode(TypePredicate predicate)
    {
        Node assertsModifier = null;
        if (predicate.kind == TypePredicateKind.AssertsIdentifier || predicate.kind == TypePredicateKind.AssertsThis)
        {
            assertsModifier = f.NewToken(Kind.AssertsKeyword);
        }
        Node parameterName;
        if (predicate.kind == TypePredicateKind.Identifier || predicate.kind == TypePredicateKind.AssertsIdentifier)
        {
            parameterName = f.NewIdentifier(predicate.parameterName);
            e.AddEmitFlags(parameterName, EFNoAsciiEscaping);
        }
        else
        {
            parameterName = f.NewThisTypeNode();
        }
        Node typeNode = null;
        if (predicate.t != null)
        {
            typeNode = typeToTypeNode(predicate.t);
        }
        return f.NewTypePredicateNode(
            assertsModifier,
            parameterName,
            typeNode);
    }

    internal Node typeToTypeNodeHelperWithPossibleReusableTypeNode(Type t, Node typeNode)
    {
        if (t == null)
        {
            return f.NewKeywordTypeNode(Kind.AnyKeyword);
        }
        if (!isActivelyExpanding() && typeNode != null && getTypeFromTypeNode(typeNode, false) == t)
        {
            var reused = tryReuseExistingNodeHelper(typeNode);
            if (reused != null)
            {
                checkTypeExpandability(t);
                return reused;
            }
        }
        return typeToTypeNode(t);
    }

    internal Node typeParameterToDeclaration(Type parameter)
    {
        var constraint = ch.getConstraintOfTypeParameter(parameter);
        Node constraintNode = null;
        if (constraint != null)
        {
            constraintNode = typeToTypeNodeHelperWithPossibleReusableTypeNode(constraint, ch.getConstraintDeclaration(parameter));
        }
        return typeParameterToDeclarationWithConstraint(parameter, constraintNode);
    }

    internal Node[] symbolToTypeParameterDeclarations(Symbol symbol) => typeParametersToTypeParameterDeclarations(symbol);

    internal Node[] typeParametersToTypeParameterDeclarations(Symbol symbol)
    {
        var targetSymbol = ch.getTargetSymbol(symbol);
        if ((targetSymbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface | SymbolFlags.TypeAlias)) != 0)
        {
            List<Node> results = null;
            var @params = ch.getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol);
            if (@params != null)
            {
                foreach (var param in @params)
                {
                    (results ??= new()).Add(typeParameterToDeclaration(param));
                }
            }
            return results?.ToArray();
        }
        else if ((targetSymbol.Flags() & SymbolFlags.Function) != 0)
        {
            List<Node> results = null;
            var @params = ch.getTypeParametersFromDeclaration(symbol.ValueDeclaration());
            if (@params != null)
            {
                foreach (var param in @params)
                {
                    (results ??= new()).Add(typeParameterToDeclaration(param));
                }
            }
            return results?.ToArray();
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static Node getEffectiveParameterDeclaration(Symbol symbol)
    {
        var parameterDeclaration = AstUtil.GetDeclarationOfKind(symbol, Kind.Parameter);
        if (parameterDeclaration != null)
        {
            return parameterDeclaration;
        }
        if ((symbol.Flags() & SymbolFlags.Transient) == 0)
        {
            return AstUtil.GetDeclarationOfKind(symbol, Kind.JSDocParameterTag);
        }
        return null;
    }
}

public sealed partial class NodeBuilderImpl
{
    internal Node symbolToParameterDeclaration(Symbol parameterSymbol, bool preserveModifierFlags)
    {
        var parameterDeclaration = getEffectiveParameterDeclaration(parameterSymbol);

        var parameterType = ch.getTypeOfSymbol(parameterSymbol);
        var parameterTypeNode = serializeTypeForDeclaration(parameterDeclaration, parameterType, parameterSymbol, true);
        ModifierList modifiers = null;
        if ((ctx.flags & Flags.OmitParameterModifiers) == 0 && preserveModifierFlags && parameterDeclaration != null && AstUtil.CanHaveModifiers(parameterDeclaration))
        {
            var originals = CoreUtil.Filter(parameterDeclaration.ModifierNodes(), AstUtil.IsModifier);
            var clones = CoreUtil.Map(originals, node => node.Clone(f));
            if (len(clones) > 0)
            {
                modifiers = f.NewModifierList(clones);
            }
        }
        var isRest = parameterDeclaration != null && isRestParameter(parameterDeclaration) || (parameterSymbol.CheckFlags() & CheckFlags.RestParameter) != 0;
        Node dotDotDotToken = null;
        if (isRest)
        {
            dotDotDotToken = f.NewToken(Kind.DotDotDotToken);
        }
        var name = parameterToParameterDeclarationName(parameterSymbol, parameterDeclaration);
        var isOptional = parameterDeclaration != null && ch.isOptionalParameter(parameterDeclaration) || (parameterSymbol.CheckFlags() & CheckFlags.OptionalParameter) != 0;
        Node questionToken = null;
        if (isOptional)
        {
            questionToken = f.NewToken(Kind.QuestionToken);
        }

        var parameterNode = f.NewParameterDeclaration(
            modifiers,
            dotDotDotToken,
            name,
            questionToken,
            parameterTypeNode,
            /*initializer*/ null);
        ctx.approximateLength += len(parameterSymbol.Name()) + 3;
        return parameterNode;
    }

    internal Node parameterToParameterDeclarationName(Symbol parameterSymbol, Node parameterDeclaration)
    {
        if (parameterDeclaration == null || parameterDeclaration.Name() == null)
        {
            return newIdentifier(parameterSymbol.Name(), parameterSymbol);
        }

        var name = parameterDeclaration.Name();
        switch (name.Kind)
        {
            case Kind.Identifier:
            {
                var cloned = f.DeepCloneNode(name);
                e.SetEmitFlags(cloned, EFNoAsciiEscaping);
                idToSymbol[cloned] = parameterSymbol;
                return cloned;
            }
            case Kind.QualifiedName:
            {
                var cloned = f.DeepCloneNode(name.AsQualifiedName().Right);
                e.SetEmitFlags(cloned, EFNoAsciiEscaping);
                idToSymbol[cloned] = parameterSymbol;
                return cloned;
            }
            default:
                return cloneBindingName(name);
        }
    }

    internal Node cloneBindingName(Node node)
    {
        if (AstUtil.IsComputedPropertyName(node) && ch.isLateBindableName(node))
        {
            trackComputedName(node.Expression(), ctx.enclosingDeclaration);
        }

        var visited = cloneBindingNameVisitor.VisitEachChild(node);

        if (AstUtil.IsBindingElement(visited))
        {
            var bindingElement = visited.AsBindingElement();
            visited = f.UpdateBindingElement(
                bindingElement,
                bindingElement.DotDotDotToken,
                bindingElement.PropertyName,
                bindingElement.Name(),
                null); // remove initializer
        }

        if (!AstUtil.NodeIsSynthesized(visited))
        {
            visited = f.DeepCloneNode(visited);
        }

        e.SetEmitFlags(visited, EFSingleLine | EFNoAsciiEscaping);
        return visited;
    }

    internal Node serializeTypeForExpression(Node expr)
    {
        // !!! TODO: shim, add node reuse
        var t = ch.instantiateType(ch.getWidenedType(ch.getRegularTypeOfExpression(expr)), ctx.mapper);
        return typeToTypeNode(t);
    }

    internal Node serializeInferredReturnTypeForSignature(Signature signature, Type returnType)
    {
        var oldSuppressReportInferenceFallback = ctx.suppressReportInferenceFallback;
        ctx.suppressReportInferenceFallback = true;
        var typePredicate = ch.getTypePredicateOfSignature(signature);
        Node returnTypeNode;
        if (typePredicate != null)
        {
            TypePredicate predicate;
            if (ctx.mapper != null)
            {
                predicate = ch.instantiateTypePredicate(typePredicate, ctx.mapper);
            }
            else
            {
                predicate = typePredicate;
            }
            returnTypeNode = typePredicateToTypePredicateNodeHelper(predicate);
        }
        else
        {
            returnTypeNode = typeToTypeNode(returnType);
        }
        ctx.suppressReportInferenceFallback = oldSuppressReportInferenceFallback;
        return returnTypeNode;
    }

    internal Node typePredicateToTypePredicateNodeHelper(TypePredicate typePredicate)
    {
        Node assertsModifier;
        if (typePredicate.kind == TypePredicateKind.AssertsThis || typePredicate.kind == TypePredicateKind.AssertsIdentifier)
        {
            assertsModifier = f.NewToken(Kind.AssertsKeyword);
        }
        else
        {
            assertsModifier = null;
        }
        Node parameterName;
        if (typePredicate.kind == TypePredicateKind.Identifier || typePredicate.kind == TypePredicateKind.AssertsIdentifier)
        {
            parameterName = newIdentifier(typePredicate.parameterName, null /*symbol*/);
            e.SetEmitFlags(parameterName, EFNoAsciiEscaping);
        }
        else
        {
            parameterName = f.NewThisTypeNode();
        }
        Node typeNode = null;
        if (typePredicate.t != null)
        {
            typeNode = typeToTypeNode(typePredicate.t);
        }
        return f.NewTypePredicateNode(assertsModifier, parameterName, typeNode);
    }
}

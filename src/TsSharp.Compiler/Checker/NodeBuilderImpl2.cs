// Ported from TypeScript v7.1.2: tsc/internal/checker/nodebuilderimpl.go (lines 1900-3813: signatures, index infos,
// declaration types, property names, object type literals, anonymous types, conditional/array/tuple/reference type
// nodes, visitAndTransformType, typeToTypeNode, identifiers and literals, display type arguments).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.PseudoChecking;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Checking;

public sealed partial class NodeBuilderImpl
{
    internal Node signatureToSignatureDeclarationHelper(Signature signature, Kind kind, SignatureToSignatureDeclarationOptions options)
    {
        List<Node> typeParameters = null;
        List<Node> typeArguments = null;

        var (expandedParams, cleanup) = enterSignatureScope(signature);
        ctx.approximateLength += 3;
        // Usually a signature contributes a few more characters than this, but 3 is the minimum

        if ((ctx.flags & Flags.WriteTypeArgumentsOfSignature) != 0 && signature.target != null && signature.mapper != null && len(signature.target.TypeParameters()) != 0)
        {
            foreach (var parameter in signature.target.TypeParameters() ?? [])
            {
                (typeArguments ??= new()).Add(typeToTypeNode(ch.instantiateType(parameter, signature.mapper)));
            }
        }
        else
        {
            var sigTypeParameters = signature.TypeParameters();
            if (sigTypeParameters != null)
            {
                foreach (var parameter in sigTypeParameters)
                {
                    (typeParameters ??= new()).Add(typeParameterToDeclaration(parameter));
                }
            }
        }

        var restoreFlags = saveRestoreFlags();
        ctx.flags &= ~Flags.SuppressAnyReturnType;
        // If the expanded parameter list had a variadic in a non-trailing position, don't expand it
        var parameters = new List<Node>(CoreUtil.Map(CoreUtil.IfElse(CoreUtil.Some(expandedParams, p =>
            p != expandedParams[expandedParams.Length - 1] && (p.CheckFlags() & CheckFlags.RestParameter) != 0), signature.parameters, expandedParams), parameter =>
            symbolToParameterDeclaration(parameter, kind == Kind.Constructor)) ?? []);
        Node thisParameter;
        if ((ctx.flags & Flags.OmitThisParameter) != 0)
        {
            thisParameter = null;
        }
        else
        {
            thisParameter = tryGetThisParameterDeclaration(signature);
        }
        if (thisParameter != null)
        {
            parameters.Insert(0, thisParameter);
        }
        restoreFlags();

        var returnTypeNode = serializeReturnTypeForSignature(signature, true);

        Node[] modifiers = null;
        if (options != null)
        {
            modifiers = options.modifiers;
        }
        if ((kind == Kind.ConstructorType) && (signature.flags & SignatureFlags.Abstract) != 0)
        {
            var flags = AstUtil.ModifiersToFlags(modifiers);
            modifiers = AstUtil.CreateModifiersFromModifierFlags(flags | ModifierFlags.Abstract, f.NewModifier);
        }

        var paramList = f.NewNodeList(parameters.ToArray());
        NodeList typeParamList = null;
        if (len(typeParameters) != 0)
        {
            typeParamList = f.NewNodeList(typeParameters.ToArray());
        }
        ModifierList modifierList = null;
        if (len(modifiers) > 0)
        {
            modifierList = f.NewModifierList(modifiers);
        }
        Node name = null;
        if (options != null)
        {
            name = options.name;
        }
        if (name == null)
        {
            name = f.NewIdentifier("");
        }

        Node node;
        switch (kind)
        {
            case Kind.CallSignature:
                node = f.NewCallSignatureDeclaration(typeParamList, paramList, returnTypeNode);
                break;
            case Kind.ConstructSignature:
                node = f.NewConstructSignatureDeclaration(typeParamList, paramList, returnTypeNode);
                break;
            case Kind.MethodSignature:
            {
                Node questionToken = null;
                if (options != null)
                {
                    questionToken = options.questionToken;
                }
                node = f.NewMethodSignatureDeclaration(modifierList, name, questionToken, typeParamList, paramList, returnTypeNode);
                break;
            }
            case Kind.MethodDeclaration:
                node = f.NewMethodDeclaration(modifierList, null /*asteriskToken*/, name, null /*questionToken*/, typeParamList, paramList, returnTypeNode, null /*fullSignature*/, null /*body*/);
                break;
            case Kind.Constructor:
                node = f.NewConstructorDeclaration(modifierList, null /*typeParamList*/, paramList, null /*returnTypeNode*/, null /*fullSignature*/, null /*body*/);
                break;
            case Kind.GetAccessor:
                node = f.NewGetAccessorDeclaration(modifierList, name, null /*typeParamList*/, paramList, returnTypeNode, null /*fullSignature*/, null /*body*/);
                break;
            case Kind.SetAccessor:
                node = f.NewSetAccessorDeclaration(modifierList, name, null /*typeParamList*/, paramList, null /*returnTypeNode*/, null /*fullSignature*/, null /*body*/);
                break;
            case Kind.IndexSignature:
                node = f.NewIndexSignatureDeclaration(modifierList, paramList, returnTypeNode);
                break;
            // !!! JSDoc Support
            // case kind == ast.KindJSDocFunctionType:
            // 	node = b.f.NewJSDocFunctionType(parameters, returnTypeNode)
            case Kind.FunctionType:
                if (returnTypeNode == null)
                {
                    returnTypeNode = f.NewTypeReferenceNode(f.NewIdentifier(""), null);
                }
                node = f.NewFunctionTypeNode(typeParamList, paramList, returnTypeNode);
                break;
            case Kind.ConstructorType:
                if (returnTypeNode == null)
                {
                    returnTypeNode = f.NewTypeReferenceNode(f.NewIdentifier(""), null);
                }
                node = f.NewConstructorTypeNode(modifierList, typeParamList, paramList, returnTypeNode);
                break;
            case Kind.FunctionDeclaration:
                // TODO: assert name is Identifier
                node = f.NewFunctionDeclaration(modifierList, null /*asteriskToken*/, name, typeParamList, paramList, returnTypeNode, null /*fullSignature*/, null /*body*/);
                break;
            case Kind.FunctionExpression:
                // TODO: assert name is Identifier
                node = f.NewFunctionExpression(modifierList, null /*asteriskToken*/, name, typeParamList, paramList, returnTypeNode, null /*fullSignature*/, f.NewBlock(f.NewNodeList([]), false));
                break;
            case Kind.ArrowFunction:
                node = f.NewArrowFunction(modifierList, typeParamList, paramList, returnTypeNode, null /*fullSignature*/, null /*equalsGreaterThanToken*/, f.NewBlock(f.NewNodeList([]), false));
                break;
            default:
                throw new InvalidOperationException("Unhandled kind in signatureToSignatureDeclarationHelper");
        }

        if (len(typeArguments) != 0)
        {
            // The printer shows these in place of the type parameters.
            e.SetDisplayTypeArguments(node, f.NewNodeList(typeArguments.ToArray()));
        }

        cleanup();
        return node;
    }
}

public sealed partial class Checker
{
    internal Symbol[][] getExpandedParameters(Signature sig, bool skipUnionExpanding)
    {
        if (signatureHasRestParameter(sig))
        {
            var restIndex = sig.parameters.Length - 1;
            var restSymbol = sig.parameters[restIndex];
            var restType = getTypeOfSymbol(restSymbol);
            string[] getUniqAssociatedNamesFromTupleType(Type t, Symbol restSymbol)
            {
                var names = CoreUtil.MapIndex(t.Target().AsTupleType().elementInfos, (info, i) => getTupleElementLabel(info, restSymbol, i));
                if (len(names) > 0)
                {
                    var duplicates = new List<int>();
                    var uniqueNames = new Dictionary<string, bool>();
                    for (var i = 0; i < names.Length; i++)
                    {
                        var name = names[i];
                        if (uniqueNames.ContainsKey(name))
                        {
                            duplicates.Add(i);
                        }
                        else
                        {
                            uniqueNames[name] = true;
                        }
                    }
                    var counters = new Dictionary<string, int>();
                    foreach (var i in duplicates)
                    {
                        if (!counters.TryGetValue(names[i], out var counter))
                        {
                            counter = 1;
                        }
                        string name;
                        while (true)
                        {
                            name = $"{names[i]}_{counter}";
                            if (uniqueNames.ContainsKey(name))
                            {
                                counter++;
                                continue;
                            }
                            else
                            {
                                uniqueNames[name] = true;
                                break;
                            }
                        }
                        names[i] = name;
                        counters[names[i]] = counter + 1;
                    }
                }
                return names;
            }
            Symbol[] expandSignatureParametersWithTupleMembers(Type restType, int restIndex, Symbol restSymbol)
            {
                var elementTypes = getTypeArguments(restType);
                var associatedNames = getUniqAssociatedNamesFromTupleType(restType, restSymbol);
                var restParams = CoreUtil.MapIndex(elementTypes, (t, i) =>
                {
                    // Lookup the label from the individual tuple passed in before falling back to the signature `rest` parameter name
                    // TODO: getTupleElementLabel can no longer fail, investigate if this lack of falliability meaningfully changes output
                    // var name *string
                    // if associatedNames != nil && associatedNames[i] != nil {
                    // 	name = associatedNames[i]
                    // } else {
                    // 	name = c.getParameterNameAtPosition(sig, restIndex+i, restType)
                    // }
                    var name = associatedNames[i];
                    var flags = restType.Target().AsTupleType().elementInfos[i].flags;
                    var checkFlags = CheckFlags.None;
                    if ((flags & ElementFlags.Variable) != 0)
                    {
                        checkFlags = CheckFlags.RestParameter;
                    }
                    else if ((flags & ElementFlags.Optional) != 0)
                    {
                        checkFlags = CheckFlags.OptionalParameter;
                    }
                    var symbol = newSymbolEx(SymbolFlags.FunctionScopedVariable, name, checkFlags);
                    var links = valueSymbolLinks.Get(symbol);
                    if ((flags & ElementFlags.Rest) != 0)
                    {
                        links.resolvedType = createArrayType(t);
                    }
                    else
                    {
                        links.resolvedType = t;
                    }
                    return symbol;
                });
                return CoreUtil.Concatenate(sig.parameters[..restIndex], restParams);
            }

            if (isTupleType(restType))
            {
                return [expandSignatureParametersWithTupleMembers(restType, restIndex, restSymbol)];
            }
            else if (!skipUnionExpanding && (restType.flags & TypeFlags.Union) != 0 && CoreUtil.Every(restType.AsUnionType().types, isTupleType))
            {
                return CoreUtil.Map(restType.AsUnionType().types, t => expandSignatureParametersWithTupleMembers(t, restIndex, restSymbol));
            }
        }
        return [sig.parameters];
    }
}

public sealed partial class NodeBuilderImpl
{
    internal Node tryGetThisParameterDeclaration(Signature signature)
    {
        if (signature.ThisParameter() != null)
        {
            return symbolToParameterDeclaration(signature.ThisParameter(), false);
        }
        if (signature.declaration != null && AstUtil.IsInJSFile(signature.declaration))
        {
            // !!! JSDoc Support
            // thisTag := getJSDocThisTag(signature.declaration)
            // if (thisTag && thisTag.typeExpression) {
            // 	return factory.createParameterDeclaration(
            // 		/*modifiers*/ undefined,
            // 		/*dotDotDotToken*/ undefined,
            // 		"this",
            // 		/*questionToken*/ undefined,
            // 		typeToTypeNodeHelper(getTypeFromTypeNode(context, thisTag.typeExpression), context),
            // 	);
            // }
        }
        return null;
    }

    /**
    * Serializes the return type of the signature by first trying to use the syntactic printer if possible and falling back to the checker type if not.
     */
    internal Node serializeReturnTypeForSignature(Signature signature, bool tryReuse)
    {
        var suppressAny = (ctx.flags & Flags.SuppressAnyReturnType) != 0;
        var restoreFlags = saveRestoreFlags();
        if (suppressAny)
        {
            ctx.flags &= ~Flags.SuppressAnyReturnType; // suppress only toplevel `any`s
        }
        Node returnTypeNode = null;

        Type returnType;
        if (signature.declaration != null && !AstUtil.NodeIsSynthesized(signature.declaration))
        {
            var symbol = ch.getSymbolOfDeclaration(signature.declaration);
            Type found = null;
            var ok = ctx.enclosingSymbolTypes != null && ctx.enclosingSymbolTypes.TryGetValue(AstUtil.GetSymbolId(symbol), out found);
            returnType = found;
            if (!ok || returnType == null)
            {
                returnType = ch.instantiateType(ch.getReturnTypeOfSignature(signature), ctx.mapper);
            }
        }
        else
        {
            returnType = ch.getReturnTypeOfSignature(signature);
        }
        if (!(suppressAny && IsTypeAny(returnType)))
        {
            if (!isActivelyExpanding() && tryReuse && ctx.enclosingDeclaration != null && signature.declaration != null && !AstUtil.NodeIsSynthesized(signature.declaration))
            {
                var declarationSymbol = ch.getSymbolOfDeclaration(signature.declaration);
                var restore = addSymbolTypeToContext(declarationSymbol, returnType);
                var pt = pc.GetReturnTypeOfSignature(signature.declaration);
                if (pseudoTypeEquivalentToType(pt, returnType, false, !ctx.suppressReportInferenceFallback))
                {
                    // Also verify the pseudo type captures any inferred type predicate, not just the boolean return type.
                    // The pseudochecker is unaware of inferred type predicates, so it produces boolean where
                    // the checker infers e.g. `x is string`.
                    var typePredicate = ch.getTypePredicateOfSignature(signature);
                    if (typePredicate != null && !pseudoReturnTypeMatchesPredicate(pt, typePredicate))
                    {
                        if (!ctx.suppressReportInferenceFallback)
                        {
                            ctx.tracker.ReportInferenceFallback(signature.declaration);
                        }
                        pt = null;
                    }
                    if (pt != null)
                    {
                        // !!! TODO: If annotated type node is a reference with insufficient type arguments, we should still fall back to type serialization
                        // see: canReuseTypeNodeAnnotation in strada for context
                        returnTypeNode = pseudoTypeToNodeWithCheckerFallback(pt, returnType);
                    }
                }
                restore();
            }
            if (returnTypeNode == null)
            {
                returnTypeNode = serializeInferredReturnTypeForSignature(signature, returnType);
            }
        }

        if (returnTypeNode == null && !suppressAny)
        {
            returnTypeNode = f.NewKeywordTypeNode(Kind.AnyKeyword);
        }
        restoreFlags();
        return returnTypeNode;
    }

    internal bool isTriviallySerializableComputedName(Node e)
    {
        var shapeGood = e != null && e.Name() != null && AstUtil.IsComputedPropertyName(e.Name()) && AstUtil.IsEntityNameExpression(e.Name().Expression());
        if (!shapeGood)
        {
            return false;
        }
        return ch.isEntityNameVisible(e.Name().Expression(), ctx.enclosingDeclaration, false).Accessibility == SymbolAccessibility.Accessible;
    }

    internal Node[] indexInfoToObjectComputedNamesOrSignatureDeclaration(IndexInfo indexInfo, Node typeNode)
    {
        if (len(indexInfo.components) > 0)
        {
            // Index info is derived from object or class computed property names (plus explicit named members) - we can clone those instead of writing out the result computed index signature
            var allComponentComputedNamesSerializable = ctx.enclosingDeclaration != null && CoreUtil.Every(indexInfo.components, isTriviallySerializableComputedName);
            if (allComponentComputedNamesSerializable)
            {
                // Only use computed name serialization form if all components are visible and take the `a.b.c` form
                var newComponents = CoreUtil.Filter(indexInfo.components, c =>
                    // skip late bound props that contribute to the index signature - they'll be created by property creation anyway
                    !ch.hasLateBindableName(c));
                var bailed = false;
                var results = CoreUtil.Map(newComponents, e =>
                {
                    var name = reuseNode(e.Name());
                    if (name != null)
                    {
                        // Still need to track visibility even if we've already checked it to paint references as used
                        trackComputedName(e.Name().Expression(), ctx.enclosingDeclaration);
                        ModifierList mods = null;
                        if (indexInfo.isReadonly)
                        {
                            mods = f.NewModifierList([f.NewModifier(Kind.ReadonlyKeyword)]);
                        }
                        Node postfixToken = null;
                        if (e.PostfixToken() != null)
                        {
                            postfixToken = e.PostfixToken().Clone(f);
                        }
                        Node currentTypeNode;
                        if (typeNode != null)
                        {
                            currentTypeNode = f.DeepCloneNode(typeNode);
                        }
                        else
                        {
                            currentTypeNode = typeToTypeNode(ch.getTypeOfSymbol(e.Symbol()));
                        }
                        var sig = f.NewPropertySignatureDeclaration(
                            mods,
                            name,
                            postfixToken,
                            currentTypeNode,
                            null);
                        sig.Loc = e.Loc;
                        return sig;
                    }
                    bailed = true;
                    return null;
                });
                if (!bailed)
                {
                    return results;
                }
            }
        }
        return [indexInfoToIndexSignatureDeclarationHelper(indexInfo, typeNode)];
    }

    internal Node indexInfoToIndexSignatureDeclarationHelper(IndexInfo indexInfo, Node typeNode)
    {
        var name = getNameFromIndexInfo(indexInfo);
        var indexerTypeNode = typeToTypeNode(indexInfo.keyType);

        var indexingParameter = f.NewParameterDeclaration(null, null, newIdentifier(name, null /*symbol*/), null, indexerTypeNode, null);
        if (typeNode == null)
        {
            if (indexInfo.valueType == null)
            {
                typeNode = f.NewKeywordTypeNode(Kind.AnyKeyword);
            }
            else
            {
                typeNode = typeToTypeNode(indexInfo.valueType);
            }
        }
        if (indexInfo.valueType == null && (ctx.flags & Flags.AllowEmptyIndexInfoType) == 0)
        {
            ctx.encounteredError = true;
        }
        ctx.approximateLength += len(name) + 4;
        ModifierList modifiers = null;
        if (indexInfo.isReadonly)
        {
            ctx.approximateLength += 9;
            modifiers = f.NewModifierList([f.NewModifier(Kind.ReadonlyKeyword)]);
        }
        return f.NewIndexSignatureDeclaration(modifiers, f.NewNodeList([indexingParameter]), typeNode);
    }
}

public static partial class CheckerUtil
{
    internal static bool hasTypeAnnotation(Node declaration)
    {
        if (declaration == null || declaration.Type() == null)
        {
            return false;
        }
        // Type alias declarations have a .Type() that is their type definition, not a type annotation on a value.
        // Exclude them so callers don't mistake them for annotated value declarations.
        if (AstUtil.IsTypeAliasDeclaration(declaration) || AstUtil.IsJSTypeAliasDeclaration(declaration))
        {
            return false;
        }
        return true;
    }
}

public sealed partial class NodeBuilderImpl
{
    /**
    * Unlike `typeToTypeNodeHelper`, this handles setting up the `AllowUniqueESSymbolType` flag
    * so a `unique symbol` is returned when appropriate for the input symbol, rather than `typeof sym`
    * @param declaration - The preferred declaration to pull existing type nodes from (the symbol will be used as a fallback to find any annotated declaration)
    * @param type - The type to write; an existing annotation must match this type if it's used, otherwise this is the type serialized as a new type node
    * @param symbol - The symbol is used both to find an existing annotation if declaration is not provided, and to determine if `unique symbol` should be printed
     */
    internal Node serializeTypeForDeclaration(Node declaration, Type t, Symbol symbol, bool tryReuse)
    {
        if (declaration == null)
        {
            if (symbol != null)
            {
                declaration = symbol.ValueDeclaration();
                if (declaration == null)
                {
                    // TODO: prefer annotated declarations like in strada (but does this ever even matter in practice? All callers should supply a declaration!)
                    declaration = CoreUtil.FirstOrNil(symbol.Declarations());
                }
            }
        }
        if (symbol == null)
        {
            symbol = ch.getSymbolOfDeclaration(declaration);
        }
        if (t == null)
        {
            if (symbol == null)
            {
                if (AstUtil.IsVariableLike(declaration))
                {
                    t = ch.getTypeForVariableLikeDeclaration(declaration, false, CheckMode.Normal);
                }
                else
                {
                    t = ch.errorType;
                }
            }
            else
            {
                t = ctx.enclosingSymbolTypes?.GetValueOrDefault(AstUtil.GetSymbolId(symbol));
                if (t == null)
                {
                    if ((symbol.Flags() & SymbolFlags.Accessor) != 0 && declaration.Kind == Kind.SetAccessor)
                    {
                        t = ch.instantiateType(ch.getWriteTypeOfSymbol(symbol), ctx.mapper);
                    }
                    else if (symbol != null && ((symbol.Flags() & (SymbolFlags.TypeLiteral | SymbolFlags.Signature)) == 0))
                    {
                        t = ch.instantiateType(ch.getWidenedLiteralType(ch.getTypeOfSymbol(symbol)), ctx.mapper);
                    }
                    else
                    {
                        t = ch.errorType;
                    }
                }
            }
        }

        var requiresAddingUndefined = declaration != null && (AstUtil.IsParameterDeclaration(declaration) || AstUtil.IsPropertySignatureDeclaration(declaration) || AstUtil.IsPropertyDeclaration(declaration)) && ch.requiresAddingImplicitUndefined(declaration, symbol, ctx.enclosingDeclaration);
        var addUndefinedForParameter = requiresAddingUndefined && (AstUtil.IsParameterDeclaration(declaration) /*|| ast.IsJSDocParameterTag(declaration)*/);
        if (addUndefinedForParameter)
        {
            t = ch.getOptionalType(t, false);
        }

        var restoreFlags = saveRestoreFlags();
        if ((t.flags & TypeFlags.UniqueESSymbol) != 0 && t.symbol == symbol && (ctx.enclosingDeclaration == null || CoreUtil.Some(symbol.Declarations(), d =>
            AstUtil.GetSourceFileOfNode(d) == ctx.enclosingFile)))
        {
            ctx.flags |= Flags.AllowUniqueESSymbolType;
        }
        Node result = null;
        var reportedInferenceFallback = false;
        // !!! expandable hover support
        if (!isActivelyExpanding() && tryReuse && ctx.enclosingDeclaration != null && declaration != null && (AstUtil.IsAccessor(declaration) || (AstUtil.HasInferredType(declaration) && !AstUtil.NodeIsSynthesized(declaration) && (t.ObjectFlags() & ObjectFlags.RequiresWidening) == 0)))
        {
            Action remove = null;
            if (symbol != null)
            {
                remove = addSymbolTypeToContext(symbol, t);
            }
            PseudoType pt;
            if (AstUtil.IsAccessor(declaration))
            {
                pt = pc.GetTypeOfAccessor(declaration);
            }
            else
            {
                pt = pc.GetTypeOfDeclaration(declaration);
            }
            if ((pt == null || pt.Kind == PseudoTypeKind.NoResult) && AstUtil.IsBinaryExpression(declaration) && symbol != null)
            {
                var decl = CoreUtil.Find(symbol.Declarations(), hasTypeAnnotation);
                if (decl != null)
                {
                    // Binary expressions have a first-in-wins type annotation system. The first one with an annotation supplies the type for the rest.
                    pt = pc.GetTypeOfDeclaration(decl);
                }
            }
            var reportErrors = !ctx.suppressReportInferenceFallback;
            if (pseudoTypeEquivalentToType(pt, t, !requiresAddingUndefined && (AstUtil.IsParameterDeclaration(declaration) || AstUtil.IsPropertySignatureDeclaration(declaration) || AstUtil.IsPropertyDeclaration(declaration)) && isOptionalDeclaration(declaration), reportErrors))
            {
                // !!! TODO: If annotated type node is a reference with insufficient type arguments, we should still fall back to type serialization
                // see: canReuseTypeNodeAnnotation in strada for context
                var ptt = pseudoTypeToType(pt);
                if (ptt != null && requiresAddingUndefined && containsNonMissingUndefinedType(ch, t) && !containsNonMissingUndefinedType(ch, ptt))
                {
                    pt = PseudoCheckerUtil.NewPseudoTypeUnion([pt, PseudoCheckerUtil.PseudoTypeUndefined]);
                }
                result = pseudoTypeToNodeWithCheckerFallback(pt, t);
            }
            else
            {
                // Equivalence failed; if errors from inferred-with-errors pseudo types were
                // reported, note it so we can suppress nested errors during the fallback
                // typeToTypeNode serialization (mirroring the suppression that
                // pseudoTypeToNodeWithCheckerFallback provides).
                reportedInferenceFallback = reportErrors && pt.Kind == PseudoTypeKind.Inferred && len(pt.AsPseudoTypeInferred().ErrorNodes) > 0;
                var shouldAddUndefined = false;
                if (requiresAddingUndefined)
                {
                    var ptt = pseudoTypeToType(pt);
                    if (ptt != null)
                    {
                        shouldAddUndefined = !containsNonMissingUndefinedType(ch, ptt);
                    }
                    else
                    {
                        shouldAddUndefined = !PseudoCheckerUtil.CouldAlreadyReferToUndefinedType(pt);
                    }
                }
                if (shouldAddUndefined)
                {
                    pt = PseudoCheckerUtil.NewPseudoTypeUnion([pt, PseudoCheckerUtil.PseudoTypeUndefined]);
                    if (pseudoTypeEquivalentToType(pt, t, false, reportErrors))
                    {
                        result = pseudoTypeToNodeWithCheckerFallback(pt, t);
                        reportedInferenceFallback = false;
                    }
                }
            }
            if (remove != null)
            {
                remove();
            }
        }
        if (result == null)
        {
            if (reportedInferenceFallback)
            {
                var oldSuppress = ctx.suppressReportInferenceFallback;
                ctx.suppressReportInferenceFallback = true;
                result = typeToTypeNode(t);
                ctx.suppressReportInferenceFallback = oldSuppress;
            }
            else
            {
                result = typeToTypeNode(t);
            }
        }
        restoreFlags();
        if (result == null)
        {
            return f.NewKeywordTypeNode(Kind.AnyKeyword);
        }
        return result;
    }

    internal bool shouldUsePlaceholderForProperty(Symbol propertySymbol)
    {
        // Reverse mapped type placeholders are for display, not declaration emit.
        if ((ctx.flags & Flags.AllowAnonymousIdentifier) == 0)
        {
            return false;
        }
        // Use placeholders for reverse mapped types we've either
        // (1) already descended into, or
        // (2) are nested reverse mappings within a mapping over a non-anonymous type, or
        // (3) are deeply nested properties that originate from the same mapped type.
        // Condition (2) is a restriction mostly just to
        // reduce the blowup in printback size from doing, eg, a deep reverse mapping over `Window`.
        // Since anonymous types usually come from expressions, this allows us to preserve the output
        // for deep mappings which likely come from expressions, while truncating those parts which
        // come from mappings over library functions.
        // Condition (3) limits printing of possibly infinitely deep reverse mapped types.
        if ((propertySymbol.CheckFlags() & CheckFlags.ReverseMapped) == 0)
        {
            return false;
        }
        // (1)
        if (ctx.reverseMappedStack != null && ctx.reverseMappedStack.Contains(propertySymbol))
        {
            return true;
        }
        // (2)
        if (len(ctx.reverseMappedStack) > 0)
        {
            var last = ctx.reverseMappedStack[ctx.reverseMappedStack.Count - 1];
            if (ch.ReverseMappedSymbolLinks.Has(last))
            {
                var links = ch.ReverseMappedSymbolLinks.TryGet(last);
                var propertyType = links.propertyType;
                if (propertyType != null && (propertyType.objectFlags & ObjectFlags.Anonymous) == 0)
                {
                    return true;
                }
            }
        }
        // (3) - we only inspect the last MAX_REVERSE_MAPPED_NESTING_INSPECTION_DEPTH elements of the
        // stack for approximate matches to catch tight infinite loops
        // TODO: Why? Reasoning lost to time. this could probably stand to be improved?
        if (len(ctx.reverseMappedStack) < MAX_REVERSE_MAPPED_NESTING_INSPECTION_DEPTH)
        {
            return false;
        }
        if (!ch.ReverseMappedSymbolLinks.Has(propertySymbol))
        {
            return false;
        }
        var propertyLinks = ch.ReverseMappedSymbolLinks.TryGet(propertySymbol);
        var propMappedType = propertyLinks.mappedType;
        if (propMappedType == null || propMappedType.symbol == null)
        {
            return false;
        }
        for (var i = 0; i < ctx.reverseMappedStack.Count; i++)
        {
            if (i > MAX_REVERSE_MAPPED_NESTING_INSPECTION_DEPTH)
            {
                break;
            }
            var prop = ctx.reverseMappedStack[ctx.reverseMappedStack.Count - 1 - i];
            if (ch.ReverseMappedSymbolLinks.Has(prop))
            {
                var links = ch.ReverseMappedSymbolLinks.TryGet(prop);
                var mappedType = links.mappedType;
                if (mappedType != null && mappedType.symbol == propMappedType.symbol)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal void trackComputedName(Node accessExpression, Node enclosingDeclaration)
    {
        // get symbol of the first identifier of the entityName
        var firstIdentifier = AstUtil.GetFirstIdentifier(accessExpression);
        var name = ch.resolveName(enclosingDeclaration, firstIdentifier.Text(), SymbolFlags.Value | SymbolFlags.ExportValue, null /*nameNotFoundMessage*/, true /*isUse*/, false);
        if (name != null)
        {
            ctx.tracker.TrackSymbol(name, enclosingDeclaration, SymbolFlags.Value);
        }
        else
        {
            // Name does not resolve at target location, track symbol at dest location (should be inaccessible)
            var fallback = ch.resolveName(firstIdentifier, firstIdentifier.Text(), SymbolFlags.Value | SymbolFlags.ExportValue, null /*nameNotFoundMessage*/, true /*isUse*/, false);
            if (fallback != null)
            {
                ctx.tracker.TrackSymbol(fallback, enclosingDeclaration, SymbolFlags.Value);
            }
        }
    }
}

public static partial class CheckerUtil
{
    internal static propertyNameNodeKind classifyPropertyName(string name, bool stringNamed, bool isMethod)
    {
        if (isMethod && name == "new")
        {
            return propertyNameNodeKind.StringLiteral;
        }
        if (ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard))
        {
            return propertyNameNodeKind.Identifier;
        }
        return CoreUtil.IfElse(!stringNamed && JsNumUtil.IsNumericLiteralName(name) && JsNumUtil.FromString(name) >= 0, propertyNameNodeKind.NumericLiteral, propertyNameNodeKind.StringLiteral);
    }
}

public sealed partial class NodeBuilderImpl
{
    internal Node createPropertyNameNodeForIdentifierOrLiteral(string name, bool singleQuote, bool stringNamed, bool isMethod, Symbol symbol)
    {
        switch (classifyPropertyName(name, stringNamed, isMethod))
        {
            case propertyNameNodeKind.Identifier:
                return newIdentifier(name, symbol);
            case propertyNameNodeKind.NumericLiteral:
                return f.NewNumericLiteral(name, TokenFlags.None);
            default:
                return f.NewStringLiteral(name, CoreUtil.IfElse(singleQuote, TokenFlags.SingleQuote, TokenFlags.None));
        }
    }

    internal bool isStringNamed(Node d)
    {
        var name = AstUtil.GetNameOfDeclaration(d);
        if (name == null)
        {
            return false;
        }
        if (AstUtil.IsComputedPropertyName(name))
        {
            var t = ch.checkExpression(name.Expression());
            return (t.flags & TypeFlags.StringLike) != 0;
        }
        if (AstUtil.IsElementAccessExpression(name))
        {
            var t = ch.checkExpression(name.AsElementAccessExpression().ArgumentExpression);
            return (t.flags & TypeFlags.StringLike) != 0;
        }
        return AstUtil.IsStringLiteral(name);
    }

    internal bool isSingleQuotedStringNamed(Node d)
    {
        var name = AstUtil.GetNameOfDeclaration(d);
        return name != null && AstUtil.IsStringLiteral(name) && (name.AsStringLiteral().TokenFlags & TokenFlags.SingleQuote) != 0;
    }

    internal Node getPropertyNameNodeForSymbol(Symbol symbol, Node enclosingDeclaration)
    {
        // For hash-private names, clone the original private identifier from the declaration
        if (symbol.ValueDeclaration() != null)
        {
            var declName = symbol.ValueDeclaration().Name();
            if (declName != null && AstUtil.IsPrivateIdentifier(declName))
            {
                return f.DeepCloneNode(declName);
            }
        }
        var stringNamed = len(symbol.Declarations()) != 0 && CoreUtil.Every(symbol.Declarations(), isStringNamed);
        var singleQuote = len(symbol.Declarations()) != 0 && CoreUtil.Every(symbol.Declarations(), isSingleQuotedStringNamed);
        var isMethod = (symbol.Flags() & SymbolFlags.Method) != 0;
        var fromNameType = getPropertyNameNodeForSymbolFromNameType(symbol, enclosingDeclaration, singleQuote, stringNamed, isMethod);
        if (fromNameType != null)
        {
            return fromNameType;
        }

        var name = symbol.Name();
        const string privateNamePrefix = AstUtil.InternalSymbolNamePrefix + "#";
        if (name.StartsWith(privateNamePrefix, StringComparison.Ordinal))
        {
            // symbol IDs are unstable - replace #nnn# with #private#
            name = name[privateNamePrefix.Length..];
            var digits = 0;
            while (digits < name.Length && StringUtil.IsDigit(name[digits]))
            {
                digits++;
            }
            name = name[digits..];
            name = "__#private" + name;
        }

        return createPropertyNameNodeForIdentifierOrLiteral(name, singleQuote, stringNamed, isMethod, symbol);
    }

    // See getNameForSymbolFromNameType for a stringy equivalent
    internal Node getPropertyNameNodeForSymbolFromNameType(Symbol symbol, Node enclosingDeclaration, bool singleQuote, bool stringNamed, bool isMethod)
    {
        if (!ch.valueSymbolLinks.Has(symbol))
        {
            return null;
        }
        var nameType = ch.valueSymbolLinks.TryGet(symbol).getNameType();
        if (nameType == null)
        {
            return null;
        }
        var enumEnclosingDeclaration = enclosingDeclaration;
        if (enumEnclosingDeclaration == null && ctx.enclosingFile != null)
        {
            enumEnclosingDeclaration = ctx.enclosingFile.AsNode();
        }
        if ((nameType.flags & TypeFlags.EnumLiteral) != 0)
        {
            var enumSymbol = nameType.symbol.Parent();
            if (enumSymbol == null)
            {
                enumSymbol = nameType.symbol;
            }
            if (enumEnclosingDeclaration != null &&
                ch.IsSymbolAccessibleByFlags(enumSymbol, enumEnclosingDeclaration, SymbolFlags.Value))
            {
                var saveEnclosingDeclaration = ctx.enclosingDeclaration;
                ctx.enclosingDeclaration = enumEnclosingDeclaration;
                var result = f.NewComputedPropertyName(symbolToExpression(nameType.symbol, SymbolFlags.Value));
                ctx.enclosingDeclaration = saveEnclosingDeclaration;
                return result;
            }
        }
        if ((nameType.flags & TypeFlags.StringOrNumberLiteral) != 0)
        {
            string name = "";
            switch (nameType.AsLiteralType().value)
            {
                case Number n:
                    name = n.String();
                    break;
                case string s:
                    name = s;
                    break;
            }
            if (!ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard) && (stringNamed || !JsNumUtil.IsNumericLiteralName(name)))
            {
                var node = f.NewStringLiteral(name, CoreUtil.IfElse(singleQuote, TokenFlags.SingleQuote, TokenFlags.None));
                return node;
            }
            if (JsNumUtil.IsNumericLiteralName(name) && name[0] == '-')
            {
                return f.NewComputedPropertyName(f.NewPrefixUnaryExpression(Kind.MinusToken, f.NewNumericLiteral(name[1..], TokenFlags.None)));
            }
            return createPropertyNameNodeForIdentifierOrLiteral(name, singleQuote, stringNamed, isMethod, symbol);
        }
        if ((nameType.flags & TypeFlags.UniqueESSymbol) != 0)
        {
            // The reference was tracked in the destination scope by trackComputedName.
            // Reconstructing its spelling in the source scope must not paint that scope's declarations visible.
            return f.NewComputedPropertyName(symbolToExpressionWorker(nameType.AsUniqueESSymbolType().symbol, SymbolFlags.Value));
        }
        return null;
    }

    internal Node[] addPropertyToElementList(Symbol propertySymbol, Node[] typeElementsIn)
    {
        var typeElements = new List<Node>(typeElementsIn ?? []);
        var propertyIsReverseMapped = (propertySymbol.CheckFlags() & CheckFlags.ReverseMapped) != 0;
        Type propertyType;
        if (shouldUsePlaceholderForProperty(propertySymbol))
        {
            propertyType = ch.anyType;
        }
        else
        {
            propertyType = ch.getNonMissingTypeOfSymbol(propertySymbol);
        }
        var saveEnclosingDeclaration = ctx.enclosingDeclaration;
        ctx.enclosingDeclaration = null;
        if (isLateBoundName(propertySymbol.Name()))
        {
            if (len(propertySymbol.Declarations()) > 0)
            {
                var decl = propertySymbol.Declarations()[0];
                if (ch.hasLateBindableName(decl))
                {
                    if (AstUtil.IsBinaryExpression(decl))
                    {
                        var name = AstUtil.GetNameOfDeclaration(decl);
                        if (name != null && AstUtil.IsElementAccessExpression(name) && AstUtil.IsPropertyAccessEntityNameExpression(name.AsElementAccessExpression().ArgumentExpression, false /*allowJs*/))
                        {
                            trackComputedName(name.AsElementAccessExpression().ArgumentExpression, saveEnclosingDeclaration);
                        }
                    }
                    else
                    {
                        trackComputedName(decl.Name().Expression(), saveEnclosingDeclaration);
                    }
                }
            }
            else
            {
                ctx.tracker.ReportNonSerializableProperty(ch.symbolToString(propertySymbol));
            }
        }
        if (propertySymbol.ValueDeclaration() != null)
        {
            ctx.enclosingDeclaration = propertySymbol.ValueDeclaration();
        }
        else if (len(propertySymbol.Declarations()) > 0 && propertySymbol.Declarations()[0] != null)
        {
            ctx.enclosingDeclaration = propertySymbol.Declarations()[0];
        }
        else
        {
            ctx.enclosingDeclaration = saveEnclosingDeclaration;
        }
        var propertyName = getPropertyNameNodeForSymbol(propertySymbol, saveEnclosingDeclaration);
        ctx.enclosingDeclaration = saveEnclosingDeclaration;
        ctx.approximateLength += len(AstUtil.SymbolName(propertySymbol)) + 1;

        if ((propertySymbol.Flags() & SymbolFlags.Accessor) != 0)
        {
            var writeType = ch.getWriteTypeOfSymbol(propertySymbol);
            if (!ch.isErrorType(propertyType) && !ch.isErrorType(writeType))
            {
                var propDeclaration = AstUtil.GetDeclarationOfKind(propertySymbol, Kind.PropertyDeclaration);
                if (propertyType != writeType || propertySymbol.Parent() != null && (propertySymbol.Parent().Flags() & SymbolFlags.Class) != 0 && propDeclaration == null)
                {
                    var symbolMapper = ch.valueSymbolLinks.Get(propertySymbol).mapper;
                    var getterDeclaration = AstUtil.GetDeclarationOfKind(propertySymbol, Kind.GetAccessor);
                    if (getterDeclaration != null)
                    {
                        var getterSignature = ch.getSignatureFromDeclaration(getterDeclaration);
                        if (symbolMapper != null)
                        {
                            getterSignature = ch.instantiateSignature(getterSignature, symbolMapper);
                        }
                        var getter = signatureToSignatureDeclarationHelper(getterSignature, Kind.GetAccessor, new SignatureToSignatureDeclarationOptions
                        {
                            name = propertyName,
                        });
                        setCommentRange(getter, getterDeclaration);
                        typeElements.Add(getter);
                    }
                    var setterDeclaration = AstUtil.GetDeclarationOfKind(propertySymbol, Kind.SetAccessor);
                    if (setterDeclaration != null)
                    {
                        var setterSignature = ch.getSignatureFromDeclaration(setterDeclaration);
                        if (symbolMapper != null)
                        {
                            setterSignature = ch.instantiateSignature(setterSignature, symbolMapper);
                        }
                        var setter = signatureToSignatureDeclarationHelper(setterSignature, Kind.SetAccessor, new SignatureToSignatureDeclarationOptions
                        {
                            name = propertyName,
                        });
                        setCommentRange(setter, setterDeclaration);
                        typeElements.Add(setter);
                    }
                    return typeElements.ToArray();
                }
                else if (propertySymbol.Parent() != null && (propertySymbol.Parent().Flags() & SymbolFlags.Class) != 0 && propDeclaration != null && CoreUtil.Find(propDeclaration.ModifierNodes(), m => m.Kind == Kind.AccessorKeyword) != null)
                {
                    var fakeGetterSignature = ch.newSignature(SignatureFlags.None, null, null, null, null, propertyType, null, 0);
                    var fakeGetterDeclaration = signatureToSignatureDeclarationHelper(fakeGetterSignature, Kind.GetAccessor, new SignatureToSignatureDeclarationOptions
                    {
                        name = propertyName,
                    });
                    setCommentRange(fakeGetterDeclaration, propDeclaration);
                    typeElements.Add(fakeGetterDeclaration);

                    var setterParam = ch.newSymbol(SymbolFlags.FunctionScopedVariable, "arg");
                    ch.valueSymbolLinks.Get(setterParam).resolvedType = writeType;
                    var fakeSetterSignature = ch.newSignature(SignatureFlags.None, null, null, null, [setterParam], ch.voidType, null, 0);
                    var fakeSetterDeclaration = signatureToSignatureDeclarationHelper(fakeSetterSignature, Kind.SetAccessor, new SignatureToSignatureDeclarationOptions
                    {
                        name = propertyName,
                    });
                    typeElements.Add(fakeSetterDeclaration);
                    return typeElements.ToArray();
                }
            }
        }

        Node optionalToken;
        if ((propertySymbol.Flags() & SymbolFlags.Optional) != 0)
        {
            optionalToken = f.NewToken(Kind.QuestionToken);
        }
        else
        {
            optionalToken = null;
        }
        if ((propertySymbol.Flags() & (SymbolFlags.Function | SymbolFlags.Method)) != 0 && len(ch.getPropertiesOfObjectType(propertyType)) == 0 && !ch.isReadonlySymbol(propertySymbol))
        {
            var signatures = ch.getSignaturesOfType(ch.filterType(propertyType, t => (t.flags & TypeFlags.Undefined) == 0), SignatureKind.Call);
            foreach (var signature in signatures ?? [])
            {
                var methodDeclaration = signatureToSignatureDeclarationHelper(signature, Kind.MethodSignature, new SignatureToSignatureDeclarationOptions
                {
                    name = propertyName,
                    questionToken = optionalToken,
                });
                setCommentRange(methodDeclaration, CoreUtil.Coalesce(signature.declaration, propertySymbol.ValueDeclaration()));
                typeElements.Add(methodDeclaration);
            }
            if (len(signatures) != 0 || optionalToken == null)
            {
                return typeElements.ToArray();
            }
        }
        Node propertyTypeNode;
        if (shouldUsePlaceholderForProperty(propertySymbol))
        {
            propertyTypeNode = createElidedInformationPlaceholder();
        }
        else
        {
            if (propertyIsReverseMapped)
            {
                (ctx.reverseMappedStack ??= new()).Add(propertySymbol);
            }
            if (propertyType != null)
            {
                propertyTypeNode = serializeTypeForDeclaration(null /*declaration*/, propertyType, propertySymbol, true);
            }
            else
            {
                propertyTypeNode = f.NewKeywordTypeNode(Kind.AnyKeyword);
            }
            if (propertyIsReverseMapped)
            {
                ctx.reverseMappedStack.RemoveAt(ctx.reverseMappedStack.Count - 1);
            }
        }

        ModifierList modifiers = null;
        if (ch.isReadonlySymbol(propertySymbol))
        {
            modifiers = f.NewModifierList([f.NewModifier(Kind.ReadonlyKeyword)]);
            ctx.approximateLength += 9;
        }
        var propertySignature = f.NewPropertySignatureDeclaration(modifiers, propertyName, optionalToken, propertyTypeNode, null);

        setCommentRange(propertySignature, propertySymbol.ValueDeclaration());
        typeElements.Add(propertySignature);

        return typeElements.ToArray();
    }

    internal NodeList createTypeNodesFromResolvedType(StructuredType resolvedType)
    {
        if (checkTruncationLength())
        {
            if ((ctx.flags & Flags.NoTruncation) != 0)
            {
                var elem = f.NewNotEmittedTypeElement();
                return f.NewNodeList([e.AddSyntheticTrailingComment(elem, Kind.MultiLineCommentTrivia, "elided", false /*hasTrailingNewLine*/)]);
            }
            return f.NewNodeList([f.NewPropertySignatureDeclaration(null, f.NewIdentifier("..."), null, null, null)]);
        }
        Node[] typeElements = null;
        var typeElementsList = new List<Node>();
        foreach (var signature in resolvedType.CallSignatures() ?? [])
        {
            typeElementsList.Add(signatureToSignatureDeclarationHelper(signature, Kind.CallSignature, null));
        }
        foreach (var signature in resolvedType.ConstructSignatures() ?? [])
        {
            if ((signature.flags & SignatureFlags.Abstract) != 0)
            {
                continue;
            }
            typeElementsList.Add(signatureToSignatureDeclarationHelper(signature, Kind.ConstructSignature, null));
        }
        foreach (var info in resolvedType.getIndexInfos() ?? [])
        {
            Node typeNode = null;
            if ((resolvedType.objectFlags & ObjectFlags.ReverseMapped) != 0 && (ctx.flags & Flags.AllowAnonymousIdentifier) != 0)
            {
                typeNode = createElidedInformationPlaceholder();
            }
            typeElementsList.AddRange(indexInfoToObjectComputedNamesOrSignatureDeclaration(info, typeNode) ?? []);
        }
        if (typeElementsList.Count != 0)
        {
            typeElements = typeElementsList.ToArray();
        }

        var properties = resolvedType.getProperties();
        if (len(properties) == 0)
        {
            return f.NewNodeList(typeElements);
        }

        var i = 0;
        foreach (var propertySymbol in properties)
        {
            if (isExpanding(ctx) && (propertySymbol.Flags() & SymbolFlags.Prototype) != 0)
            {
                continue;
            }
            i++;
            if ((ctx.flags & Flags.WriteClassExpressionAsTypeLiteral) != 0)
            {
                if ((propertySymbol.Flags() & SymbolFlags.Prototype) != 0)
                {
                    continue;
                }
                if ((getDeclarationModifierFlagsFromSymbol(propertySymbol) & (ModifierFlags.Private | ModifierFlags.Protected)) != 0)
                {
                    ctx.tracker.ReportPrivateInBaseOfClassExpression(propertySymbol.Name());
                }
                if (IsPrivateIdentifierSymbol(propertySymbol))
                {
                    ctx.tracker.ReportPrivateInBaseOfClassExpression(AstUtil.SymbolName(propertySymbol));
                }
            }
            if (checkTruncationLength() && (i + 2 < properties.Length - 1))
            {
                if ((ctx.flags & Flags.NoTruncation) != 0)
                {
                    typeElements[typeElements.Length - 1] = e.AddSyntheticTrailingComment(typeElements[typeElements.Length - 1], Kind.MultiLineCommentTrivia, $"... {properties.Length - i} more elided ...", false /*hasTrailingNewLine*/);
                }
                else
                {
                    var text = $"... {properties.Length - i} more ...";
                    typeElements = partF_append(typeElements, f.NewPropertySignatureDeclaration(null, f.NewIdentifier(text), null, null, null));
                }
                typeElements = addPropertyToElementList(properties[properties.Length - 1], typeElements);
                break;
            }
            typeElements = addPropertyToElementList(propertySymbol, typeElements);
        }
        if (len(typeElements) != 0)
        {
            return f.NewNodeList(typeElements);
        }
        else
        {
            return null;
        }
    }

    internal Node createTypeNodeFromObjectType(Type t)
    {
        if (ch.isGenericMappedType(t) || ((t.objectFlags & ObjectFlags.Mapped) != 0 && t.AsMappedType().containsError))
        {
            return createMappedTypeNodeFromType(t);
        }

        var resolved = ch.resolveStructuredTypeMembers(t);
        var callSigs = resolved.CallSignatures();
        var ctorSigs = resolved.ConstructSignatures();
        if (len(resolved.getProperties()) == 0 && len(resolved.getIndexInfos()) == 0)
        {
            if (len(callSigs) == 0 && len(ctorSigs) == 0)
            {
                ctx.approximateLength += 2;
                var result = f.NewTypeLiteralNode(f.NewNodeList([]));
                e.SetEmitFlags(result, EFSingleLine);
                return result;
            }

            if (len(callSigs) == 1 && len(ctorSigs) == 0)
            {
                var signature = callSigs[0];
                var signatureNode = signatureToSignatureDeclarationHelper(signature, Kind.FunctionType, null);
                return signatureNode;
            }

            if (len(ctorSigs) == 1 && len(callSigs) == 0)
            {
                var signature = ctorSigs[0];
                var signatureNode = signatureToSignatureDeclarationHelper(signature, Kind.ConstructorType, null);
                return signatureNode;
            }
        }

        var abstractSignatures = CoreUtil.Filter(ctorSigs, signature => (signature.flags & SignatureFlags.Abstract) != 0);
        if (len(abstractSignatures) > 0)
        {
            var types = CoreUtil.Map(abstractSignatures, s => ch.getOrCreateTypeFromSignature(s));
            // count the number of type elements excluding abstract constructors
            var typeElementCount = len(callSigs) + (len(ctorSigs) - len(abstractSignatures)) + len(resolved.getIndexInfos()) + CoreUtil.IfElse((ctx.flags & Flags.WriteClassExpressionAsTypeLiteral) != 0, CoreUtil.CountWhere(resolved.getProperties(), p => (p.Flags() & SymbolFlags.Prototype) == 0), len(resolved.getProperties()));
            // don't include an empty object literal if there were no other static-side
            // properties to write, i.e. `abstract class C { }` becomes `abstract new () => {}`
            // and not `(abstract new () => {}) & {}`
            if (typeElementCount != 0)
            {
                // create a copy of the object type without any abstract construct signatures.
                types = partF_append(types, getResolvedTypeWithoutAbstractConstructSignatures(resolved));
            }
            return typeToTypeNode(ch.getIntersectionType(types));
        }

        var restoreFlags = saveRestoreFlags();
        ctx.flags |= Flags.InObjectTypeLiteral;
        var members = createTypeNodesFromResolvedType(resolved);
        restoreFlags();
        var typeLiteralNode = f.NewTypeLiteralNode(members);
        ctx.approximateLength += 2;
        e.SetEmitFlags(typeLiteralNode, CoreUtil.IfElse(((ctx.flags & Flags.MultilineObjectLiterals) != 0), (EmitFlags)0, EFSingleLine));
        return typeLiteralNode;
    }
}

public static partial class CheckerUtil
{
    internal static Symbol getTypeAliasForTypeLiteral(Checker c, Type t)
    {
        if (t.symbol != null && (t.symbol.Flags() & SymbolFlags.TypeLiteral) != 0 && t.symbol.Declarations() != null)
        {
            var node = AstUtil.WalkUpParenthesizedTypes(t.symbol.Declarations()[0].Parent);
            if (AstUtil.IsTypeAliasDeclaration(node))
            {
                return c.getSymbolOfDeclaration(node);
            }
        }
        return null;
    }
}

public sealed partial class NodeBuilderImpl
{
    internal (bool, Symbol) shouldWriteTypeOfFunctionSymbol(Symbol symbol, TypeId typeId)
    {
        // `typeof C.name` can only be written when the member name is a valid identifier
        var isStaticMethodSymbol = (symbol.Flags() & SymbolFlags.Method) != 0 && ScannerUtil.IsIdentifierText(symbol.Name(), LanguageVariant.Standard) && CoreUtil.Some(symbol.Declarations(), declaration =>
            AstUtil.IsStatic(declaration) && !ch.isLateBindableIndexSignature(AstUtil.GetNameOfDeclaration(declaration)));
        var isNonLocalFunctionSymbol = false;
        var isFunctionExpressionSymbol = false;
        if ((symbol.Flags() & SymbolFlags.Function) != 0)
        {
            if (symbol.Parent() != null)
            {
                isNonLocalFunctionSymbol = true;
            }
            else
            {
                foreach (var declaration in symbol.Declarations() ?? [])
                {
                    if (declaration.Parent.Kind == Kind.SourceFile || declaration.Parent.Kind == Kind.ModuleBlock)
                    {
                        isNonLocalFunctionSymbol = true;
                        break;
                    }
                    if (AstUtil.IsFunctionExpressionOrArrowFunction(declaration) && AstUtil.IsVariableDeclaration(declaration.Parent) &&
                        AstUtil.IsVariableDeclarationList(declaration.Parent.Parent) && AstUtil.IsVariableStatement(declaration.Parent.Parent.Parent) &&
                        declaration.Parent.Parent.Parent.Parent != null &&
                        (declaration.Parent.Parent.Parent.Parent.Kind == Kind.SourceFile || declaration.Parent.Parent.Parent.Parent.Kind == Kind.ModuleBlock))
                    {
                        isNonLocalFunctionSymbol = true;
                        isFunctionExpressionSymbol = true;
                        break;
                    }
                }
            }
        }
        if (isStaticMethodSymbol || isNonLocalFunctionSymbol)
        {
            if (isFunctionExpressionSymbol && symbol.ValueDeclaration() != null && symbol.ValueDeclaration().Parent != null && symbol.ValueDeclaration().Parent != ctx.enclosingDeclaration)
            {
                symbol = ch.getMergedSymbol(symbol.ValueDeclaration().Parent.Symbol());
            }
            // typeof is allowed only for static/non local functions
            return (((ctx.flags & Flags.UseTypeOfFunction) != 0 || ctx.visitedTypes.Has(typeId)) && // it is type of the symbol uses itself recursively
                ((ctx.flags & Flags.UseStructuralFallback) == 0 || ch.IsValueSymbolAccessible(symbol, ctx.enclosingDeclaration)), symbol); // And the build is going to succeed without visibility error or there is no structural fallback allowed
        }
        return (false, symbol);
    }

    internal Node createAnonymousTypeNode(Type t) => createAnonymousTypeNodeEx(t, false, false);

    internal (bool, Symbol) shouldEmitTypeOfSymbol(bool forceExpansion, bool forceClassExpansion, SymbolFlags isInstanceType, Symbol symbol, TypeId typeId)
    {
        if (forceExpansion)
        {
            return (false, symbol);
        }
        var nonFunctionResult = (symbol.Flags() & SymbolFlags.Class) != 0 && !forceClassExpansion && ch.getBaseTypeVariableOfClass(symbol) == null && !(symbol.ValueDeclaration() != null && AstUtil.IsClassLike(symbol.ValueDeclaration()) && (ctx.flags & Flags.WriteClassExpressionAsTypeLiteral) != 0 && (!AstUtil.IsClassDeclaration(symbol.ValueDeclaration()) || ch.IsSymbolAccessible(symbol, ctx.enclosingDeclaration, isInstanceType, false /*shouldComputeAliasesToMakeVisible*/).Accessibility != SymbolAccessibility.Accessible)) || (symbol.Flags() & (SymbolFlags.Enum | SymbolFlags.ValueModule)) != 0;
        if (nonFunctionResult)
        {
            return (true, symbol);
        }
        return shouldWriteTypeOfFunctionSymbol(symbol, typeId);
    }

    internal Node createAnonymousTypeNodeEx(Type t, bool forceClassExpansion, bool forceExpansion)
    {
        var typeId = t.id;
        var symbol = t.symbol;
        if (symbol != null)
        {
            var isInstantiationExpressionType = (t.objectFlags & ObjectFlags.InstantiationExpressionType) != 0;
            if (isInstantiationExpressionType)
            {
                var instantiationExpressionType = t.AsInstantiationExpressionType();
                var existing = instantiationExpressionType.node;
                //  instantiationExpressionType.node is unreliable for constituents of unions and intersections.
                // declare const Err: typeof ErrImpl & (<T>() => T);
                // type ErrAlias<U> = typeof Err<U>;
                // declare const e: ErrAlias<number>;
                // ErrAlias<number> = typeof Err<number> = typeof ErrImpl & (<number>() => number)
                // The problem is each constituent of the intersection will be associated with typeof Err<number>
                // And when extracting a type for typeof ErrImpl from typeof Err<number> does not make sense.
                if (AstUtil.IsTypeQueryNode(existing) && getTypeFromTypeNode(existing, false) == t)
                {
                    // Guard against unbounded recursion when the existing typeof node fails to be reused
                    // (e.g. its entity name isn't accessible from this scope) and the recovery boundary's
                    // fallback re-enters typeToTypeNode with the very same instantiation type, which would
                    // in turn try to reuse the same node again. Mark the type as visited around the reuse
                    // attempt so the inner recursion bottoms out via the visitedTypes guard below.
                    if (ctx.visitedTypes.Has(typeId))
                    {
                        return createElidedInformationPlaceholder();
                    }
                    ctx.visitedTypes.Add(typeId);
                    var typeNode = tryReuseExistingNonParameterTypeNode(existing, t, null, null);
                    ctx.visitedTypes.Delete(typeId);
                    if (typeNode != null)
                    {
                        return typeNode;
                    }
                }
                if (ctx.visitedTypes.Has(typeId))
                {
                    return createElidedInformationPlaceholder();
                }
                return visitAndTransformType(t, static (b, t) => b.createTypeNodeFromObjectType(t));
            }
            SymbolFlags isInstanceType;
            if (isClassInstanceSide(ch, t))
            {
                isInstanceType = SymbolFlags.Type;
            }
            else
            {
                isInstanceType = SymbolFlags.Value;
            }

            // !!! JS support
            // if c.isJSConstructor(symbol.ValueDeclaration) {
            // 	// Instance and static types share the same symbol; only add 'typeof' for the static side.
            // 	return b.symbolToTypeNode(symbol, isInstanceType, nil)
            // } else
            {
                // Go: `if ok, symbol := ...; ok` shadows symbol only inside the if statement.
                var (ok, shadowedSymbol) = shouldEmitTypeOfSymbol(forceExpansion, forceClassExpansion, isInstanceType, symbol, typeId);
                if (ok)
                {
                    if (shouldExpandType(t, false /*isAlias*/))
                    {
                        ctx.depth++;
                    }
                    else
                    {
                        return symbolToTypeNode(shadowedSymbol, isInstanceType, null);
                    }
                }
            }
            if (ctx.visitedTypes.Has(typeId))
            {
                // If type is an anonymous type literal in a type alias declaration, use type alias name
                var typeAlias = getTypeAliasForTypeLiteral(ch, t);
                if (typeAlias != null)
                {
                    // The specified symbol flags need to be reinterpreted as type flags
                    return symbolToTypeNode(typeAlias, SymbolFlags.Type, null);
                }
                else
                {
                    return createElidedInformationPlaceholder();
                }
            }
            else
            {
                return visitAndTransformType(t, static (b, t) => b.createTypeNodeFromObjectType(t));
            }
        }
        else if ((t.objectFlags & ObjectFlags.ReverseMapped) != 0 && (ctx.flags & Flags.AllowAnonymousIdentifier) == 0)
        {
            if (ctx.visitedTypes.Has(typeId))
            {
                return createElidedInformationPlaceholder();
            }
            return visitAndTransformType(t, static (b, t) => b.createTypeNodeFromObjectType(t));
        }
        else
        {
            // Reverse mapped types use property and index signature placeholders for display.
            return createTypeNodeFromObjectType(t);
        }
    }

    internal Type getTypeFromTypeNode(Node node, bool noMappedTypes)
    {
        // !!! noMappedTypes optional param support
        if (node.Parent == null)
        {
            return ch.errorType;
        }
        var t = ch.getTypeFromTypeNode(node);
        if (ctx.mapper == null)
        {
            return t;
        }

        var instantiated = ch.instantiateType(t, ctx.mapper);
        if (noMappedTypes && instantiated != t)
        {
            return null;
        }
        return instantiated;
    }

    internal Node typeToTypeNodeOrCircularityElision(Type t)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            if (ctx.visitedTypes.Has(t.id))
            {
                if ((ctx.flags & Flags.AllowAnonymousIdentifier) == 0)
                {
                    ctx.encounteredError = true;
                    ctx.tracker.ReportCyclicStructureError();
                }
                return createElidedInformationPlaceholder();
            }
            return visitAndTransformType(t, static (b, t) => b.typeToTypeNode(t));
        }
        return typeToTypeNode(t);
    }

    internal Node conditionalTypeToTypeNode(Type _t)
    {
        if (checkTruncationLength())
        {
            return createElidedInformationPlaceholder();
        }
        var t = _t.AsConditionalType();
        var checkTypeNode = typeToTypeNode(t.checkType);
        ctx.approximateLength += 15;
        if ((ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0 && t.root.isDistributive && (t.checkType.flags & TypeFlags.TypeParameter) == 0)
        {
            var newParam = ch.newTypeParameter(ch.newSymbol(SymbolFlags.TypeParameter, "T" /* as __String */));
            var name = typeParameterToName(newParam);
            var newTypeVariable = f.NewTypeReferenceNode(name.AsNode(), null);
            ctx.approximateLength += 37;
            // 15 each for two added conditionals, 7 for an added infer type
            var newMapper = prependTypeMapping(t.root.checkType, newParam, t.mapper);
            var saveInferTypeParameters0 = ctx.inferTypeParameters;
            ctx.inferTypeParameters = t.root.inferTypeParameters;
            var extendsTypeNode0 = typeToTypeNode(ch.instantiateType(t.root.extendsType, newMapper));
            ctx.inferTypeParameters = saveInferTypeParameters0;
            var trueTypeNode0 = typeToTypeNodeOrCircularityElision(ch.instantiateType(getTypeFromTypeNode(t.root.node.TrueType, false), newMapper));
            var falseTypeNode0 = typeToTypeNodeOrCircularityElision(ch.instantiateType(getTypeFromTypeNode(t.root.node.FalseType, false), newMapper));

            // outermost conditional makes `T` a type parameter, allowing the inner conditionals to be distributive
            // second conditional makes `T` have `T & checkType` substitution, so it is correctly usable as the checkType
            // inner conditional runs the check the user provided on the check type (distributively) and returns the result
            // checkType extends infer T ? T extends checkType ? T extends extendsType<T> ? trueType<T> : falseType<T> : never : never;
            // this is potentially simplifiable to
            // checkType extends infer T ? T extends checkType & extendsType<T> ? trueType<T> : falseType<T> : never;
            // but that may confuse users who read the output more.
            // On the other hand,
            // checkType extends infer T extends checkType ? T extends extendsType<T> ? trueType<T> : falseType<T> : never;
            // may also work with `infer ... extends ...` in, but would produce declarations only compatible with the latest TS.
            var newId = newTypeVariable.AsTypeReferenceNode().TypeName.AsIdentifier().Clone(f);
            var syntheticExtendsNode = f.NewInferTypeNode(f.NewTypeParameterDeclaration(null, newId, null, null, null));
            var innerCheckConditionalNode = f.NewConditionalTypeNode(newTypeVariable, extendsTypeNode0, trueTypeNode0, falseTypeNode0);
            var syntheticTrueNode = f.NewConditionalTypeNode(f.NewTypeReferenceNode(name.Clone(f), null), f.DeepCloneNode(checkTypeNode), innerCheckConditionalNode, f.NewKeywordTypeNode(Kind.NeverKeyword));
            return f.NewConditionalTypeNode(checkTypeNode, syntheticExtendsNode, syntheticTrueNode, f.NewKeywordTypeNode(Kind.NeverKeyword));
        }
        var saveInferTypeParameters = ctx.inferTypeParameters;
        ctx.inferTypeParameters = t.root.inferTypeParameters;
        var extendsTypeNode = typeToTypeNode(t.extendsType);
        ctx.inferTypeParameters = saveInferTypeParameters;
        var trueTypeNode = typeToTypeNodeOrCircularityElision(ch.getTrueTypeFromConditionalType(_t));
        var falseTypeNode = typeToTypeNodeOrCircularityElision(ch.getFalseTypeFromConditionalType(_t));
        return f.NewConditionalTypeNode(checkTypeNode, extendsTypeNode, trueTypeNode, falseTypeNode);
    }

    internal Symbol getParentSymbolOfTypeParameter(TypeParameter typeParameter)
    {
        var tp = AstUtil.GetDeclarationOfKind(typeParameter.symbol, Kind.TypeParameter);
        Node host;
        // !!! JSDoc support
        // if ast.IsJSDocTemplateTag(tp.Parent) {
        // 	host = getEffectiveContainerForJSDocTemplateTag(tp.Parent)
        // } else {
        host = tp.Parent;
        // }
        if (host == null)
        {
            return null;
        }
        return ch.getSymbolOfNode(host);
    }

    internal Node arrayOrTupleTypeToNode(Type t)
    {
        Type[] typeArguments = ch.getTypeArguments(t);
        if (t.Target() == ch.globalArrayType || t.Target() == ch.globalReadonlyArrayType)
        {
            if ((ctx.flags & Flags.WriteArrayAsGenericType) != 0)
            {
                var typeArgumentNode = typeToTypeNode(typeArguments[0]);
                return f.NewTypeReferenceNode(
                    newIdentifier(CoreUtil.IfElse(t.Target() == ch.globalArrayType, "Array", "ReadonlyArray"), t.Target().symbol),
                    f.NewNodeList([typeArgumentNode]));
            }
            var elementType = typeToTypeNode(typeArguments[0]);
            var arrayType = f.NewArrayTypeNode(elementType);
            if (t.Target() == ch.globalArrayType)
            {
                return arrayType;
            }
            else
            {
                return f.NewTypeOperatorNode(Kind.ReadonlyKeyword, arrayType);
            }
        }
        else
        {
            Debug.Assert((t.Target().objectFlags & ObjectFlags.Tuple) != 0);
            typeArguments = CoreUtil.SameMapIndex(typeArguments, (arg, i) =>
            {
                var isOptional = false;
                if (i < len(t.Target().AsTupleType().elementInfos))
                {
                    isOptional = (t.Target().AsTupleType().elementInfos[i].flags & ElementFlags.Optional) != 0;
                }
                return ch.removeMissingType(arg, isOptional);
            });
            if (len(typeArguments) > 0)
            {
                var arity = ch.getTypeReferenceArity(t);
                var tupleConstituentNodes = mapToTypeNodes(typeArguments[..arity], false /*isBareList*/);
                if (tupleConstituentNodes != null)
                {
                    for (var i = 0; i < tupleConstituentNodes.Nodes.Length; i++)
                    {
                        var flags = t.Target().AsTupleType().elementInfos[i].flags;
                        var labeledElementDeclaration = t.Target().AsTupleType().elementInfos[i].labeledDeclaration;

                        if (labeledElementDeclaration != null)
                        {
                            tupleConstituentNodes.Nodes[i] = f.NewNamedTupleMember(
                                CoreUtil.IfElse((flags & ElementFlags.Variable) != 0, f.NewToken(Kind.DotDotDotToken), null),
                                newIdentifier(ch.getTupleElementLabel(t.Target().AsTupleType().elementInfos[i], null, i), null /*symbol*/),
                                CoreUtil.IfElse((flags & ElementFlags.Optional) != 0, f.NewToken(Kind.QuestionToken), null),
                                CoreUtil.IfElse((flags & ElementFlags.Rest) != 0, f.NewArrayTypeNode(tupleConstituentNodes.Nodes[i]), tupleConstituentNodes.Nodes[i]));
                        }
                        else
                        {
                            if ((flags & ElementFlags.Variable) != 0)
                            {
                                tupleConstituentNodes.Nodes[i] = f.NewRestTypeNode(CoreUtil.IfElse((flags & ElementFlags.Rest) != 0, f.NewArrayTypeNode(tupleConstituentNodes.Nodes[i]), tupleConstituentNodes.Nodes[i]));
                            }
                            else if ((flags & ElementFlags.Optional) != 0)
                            {
                                tupleConstituentNodes.Nodes[i] = f.NewOptionalTypeNode(tupleConstituentNodes.Nodes[i]);
                            }
                        }
                    }
                    var tupleTypeNode = f.NewTupleTypeNode(tupleConstituentNodes);
                    e.SetEmitFlags(tupleTypeNode, EFSingleLine);
                    if (t.Target().AsTupleType().@readonly)
                    {
                        return f.NewTypeOperatorNode(Kind.ReadonlyKeyword, tupleTypeNode);
                    }
                    else
                    {
                        return tupleTypeNode;
                    }
                }
            }
            if (ctx.encounteredError || ((ctx.flags & Flags.AllowEmptyTuple) != 0))
            {
                var tupleTypeNode = f.NewTupleTypeNode(f.NewNodeList([]));
                e.SetEmitFlags(tupleTypeNode, EFSingleLine);
                if (t.Target().AsTupleType().@readonly)
                {
                    return f.NewTypeOperatorNode(Kind.ReadonlyKeyword, tupleTypeNode);
                }
                else
                {
                    return tupleTypeNode;
                }
            }
            ctx.encounteredError = true;
            return null;
            // TODO: GH#18217
        }
    }

    internal Node typeReferenceToTypeNode(Type t)
    {
        Type[] typeArguments = ch.getTypeArguments(t);
        if ((ctx.flags & Flags.WriteClassExpressionAsTypeLiteral) != 0 && t.symbol.ValueDeclaration() != null && AstUtil.IsClassLike(t.symbol.ValueDeclaration()) && !ch.IsValueSymbolAccessible(t.symbol, ctx.enclosingDeclaration))
        {
            return createAnonymousTypeNode(t);
        }
        else
        {
            var outerTypeParameters = t.Target().AsInterfaceType().OuterTypeParameters();
            var i = 0;
            Node resultType = null;
            if (outerTypeParameters != null)
            {
                var length = outerTypeParameters.Length;
                while (i < length)
                {
                    // Find group of type arguments for type parameters with the same declaring container.
                    var start = i;
                    var parent = getParentSymbolOfTypeParameter(outerTypeParameters[i].AsTypeParameter());
                    do
                    {
                        i++;
                    } while (i < length && getParentSymbolOfTypeParameter(outerTypeParameters[i].AsTypeParameter()) == parent);
                    // When type parameters are their own type arguments for the whole group (i.e. we have
                    // the default outer type arguments), we don't show the group.

                    if (!outerTypeParameters.AsSpan(start, i - start).SequenceEqual(typeArguments.AsSpan(start, i - start)))
                    {
                        var typeArgumentSlice = mapToTypeNodes(typeArguments[start..i], false /*isBareList*/);
                        var restoreFlags0 = saveRestoreFlags();
                        ctx.flags |= Flags.ForbidIndexedAccessSymbolReferences;
                        var @ref = symbolToTypeNode(parent, SymbolFlags.Type, typeArgumentSlice);
                        restoreFlags0();
                        if (resultType == null)
                        {
                            resultType = @ref;
                        }
                        else
                        {
                            resultType = appendReferenceToType(resultType, @ref);
                        }
                    }
                }
            }
            NodeList typeArgumentNodes = null;
            if (len(typeArguments) > 0)
            {
                var typeParameterCount = 0;
                var typeParams = t.Target().AsInterfaceType().TypeParameters();
                if (typeParams != null)
                {
                    typeParameterCount = Math.Min(typeParams.Length, typeArguments.Length);

                    // Maybe we should do this for more types, but for now we only elide type arguments that are
                    // identical to their associated type parameters' defaults for `Iterable`, `IterableIterator`,
                    // `AsyncIterable`, and `AsyncIterableIterator` to provide backwards-compatible .d.ts emit due
                    // to each now having three type parameters instead of only one.
                    if (ch.isReferenceToType(t, ch.getGlobalIterableType()) || ch.isReferenceToType(t, ch.getGlobalIterableIteratorType()) || ch.isReferenceToType(t, ch.getGlobalAsyncIterableType()) || ch.isReferenceToType(t, ch.getGlobalAsyncIterableIteratorType()))
                    {
                        if (t.AsTypeReference().node == null || !AstUtil.IsTypeReferenceNode(t.AsTypeReference().node) || t.AsTypeReference().node.TypeArguments() == null || len(t.AsTypeReference().node.TypeArguments()) < typeParameterCount)
                        {
                            while (typeParameterCount > 0)
                            {
                                var typeArgument = typeArguments[typeParameterCount - 1];
                                var typeParameter = t.Target().AsInterfaceType().TypeParameters()[typeParameterCount - 1];
                                var defaultType = ch.getDefaultFromTypeParameter(typeParameter);
                                if (defaultType == null || !ch.isTypeIdenticalTo(typeArgument, defaultType))
                                {
                                    break;
                                }
                                typeParameterCount--;
                            }
                        }
                    }
                }

                typeArgumentNodes = mapToTypeNodes(typeArguments[i..typeParameterCount], false /*isBareList*/);
            }
            var restoreFlags = saveRestoreFlags();
            ctx.flags |= Flags.ForbidIndexedAccessSymbolReferences;
            var finalRef = symbolToTypeNode(t.symbol, SymbolFlags.Type, typeArgumentNodes);
            restoreFlags();
            if (resultType == null)
            {
                return finalRef;
            }
            else
            {
                return appendReferenceToType(resultType, finalRef);
            }
        }
    }

    internal Node visitAndTransformType(Type t, Func<NodeBuilderImpl, Type, Node> transform)
    {
        if (checkTruncationLength())
        {
            return createElidedInformationPlaceholder();
        }
        var typeId = t.id;
        var isArrayOrTuple = ch.isArrayOrTupleType(t);
        if (isArrayOrTuple)
        {
            // Deferred and regular references share a cycle identity.
            typeId = ch.createTypeReference(t.Target(), ch.getTypeArguments(t)).id;
        }
        if (ctx.visitedTypes.Has(typeId))
        {
            return createElidedInformationPlaceholder();
        }

        var isConstructorObject = (t.objectFlags & ObjectFlags.Anonymous) != 0 && t.symbol != null && (t.symbol.Flags() & SymbolFlags.Class) != 0;
        CompositeSymbolIdentity id;
        if ((t.objectFlags & ObjectFlags.Reference) != 0 && t.AsTypeReference().node != null)
        {
            // A deferred reference, array and tuple ones included, nests through its
            // node, which is how a recursive type nests without end.
            id = new CompositeSymbolIdentity { isConstructorNode = false, symbolId = default, nodeId = AstUtil.GetNodeId(t.AsTypeReference().node) };
        }
        else if ((t.flags & TypeFlags.Conditional) != 0)
        {
            id = new CompositeSymbolIdentity { isConstructorNode = false, symbolId = default, nodeId = AstUtil.GetNodeId(t.AsConditionalType().root.node.AsNode()) };
        }
        else if (isArrayOrTuple)
        {
            // Do not bound finite container nesting by the shared Array symbol or tuple origin.
            id = null;
        }
        else if (t.symbol != null)
        {
            id = new CompositeSymbolIdentity { isConstructorNode = isConstructorObject, symbolId = AstUtil.GetSymbolId(t.symbol), nodeId = default };
        }
        else
        {
            id = null;
        }
        // Since instantiations of the same anonymous type have the same symbol, tracking symbols instead
        // of types allows us to catch circular references to instantiations of the same anonymous type

        var key = new CompositeTypeCacheIdentity
        {
            typeId = typeId,
            flags = ctx.flags,
            internalFlags = ctx.internalFlags,
        };
        if (len(ctx.inferTypeParameters) != 0)
        {
            key.inferTypeParameters = getTypeListKey(ctx.inferTypeParameters);
        }
        // Don't rely on type cache if we're expanding a type, because we need to compute `canIncreaseExpansionDepth`.
        // Display type arguments are cleared after each operation, and outer type
        // parameters are written only at their first occurrence in an operation,
        // so skip the cache when display flags are set.
        var canUseCache = ctx.maxExpansionDepth < 0 && (ctx.flags & displayFlags) == 0;
        if (canUseCache && ctx.enclosingDeclaration != null && links.Has(ctx.enclosingDeclaration))
        {
            var cacheLinks = links.Get(ctx.enclosingDeclaration);
            if (cacheLinks.serializedTypes != null && cacheLinks.serializedTypes.TryGetValue(key, out var cachedResult))
            {
                // TODO:: check if we instead store late painted statements associated with this?
                if (cachedResult.trackedSymbols != null)
                {
                    foreach (var arg in cachedResult.trackedSymbols)
                    {
                        ctx.tracker.TrackSymbol(arg.symbol, arg.enclosingDeclaration, arg.meaning);
                    }
                }
                if (cachedResult.truncating)
                {
                    ctx.truncating = true;
                }
                ctx.approximateLength += cachedResult.addedLength;
                return f.DeepCloneNode(cachedResult.node);
            }
        }

        CompositeSymbolIdentity origin = null;
        var originDepth = 0;
        if ((t.objectFlags & ObjectFlags.ReverseMapped) != 0)
        {
            // Growing type arguments can prevent a reverse mapped type from repeating.
            // Bound expansion by its mapped declaration as well as its type identity.
            origin = new CompositeSymbolIdentity { nodeId = AstUtil.GetNodeId(t.AsReverseMappedType().mappedType.AsMappedType().declaration.AsNode()) };
            originDepth = ctx.symbolDepth.GetValueOrDefault(origin);
            if (originDepth >= 100)
            {
                ctx.truncating = true;
                return createElidedInformationPlaceholder();
            }
            ctx.symbolDepth[origin] = originDepth + 1;
        }
        try
        {
            var depth = 0;
            if (id != null)
            {
                depth = ctx.symbolDepth.GetValueOrDefault(id);
                if (depth > 10)
                {
                    return createElidedInformationPlaceholder();
                }
                ctx.symbolDepth[id] = depth + 1;
            }
            ctx.visitedTypes.Add(typeId);
            var prevTrackedSymbols = ctx.trackedSymbols;
            ctx.trackedSymbols = null;
            var startLength = ctx.approximateLength;
            var result = transform(this, t);
            var addedLength = ctx.approximateLength - startLength;
            // Go stores under a nil enclosingDeclaration too (a nil map key); that entry is never read back (the
            // lookup above requires a non-nil enclosingDeclaration), and a C# dictionary cannot hold a null key.
            if (canUseCache && !ctx.reportedDiagnostic && !ctx.encounteredError && ctx.enclosingDeclaration != null)
            {
                var storeLinks = links.Get(ctx.enclosingDeclaration);
                if (storeLinks.serializedTypes == null)
                {
                    storeLinks.serializedTypes = new Dictionary<CompositeTypeCacheIdentity, SerializedTypeEntry>();
                }
                storeLinks.serializedTypes[key] = new SerializedTypeEntry
                {
                    node = result,
                    truncating = ctx.truncating,
                    addedLength = addedLength,
                    trackedSymbols = ctx.trackedSymbols?.ToArray(),
                };
            }
            ctx.visitedTypes.Delete(typeId);
            if (id != null)
            {
                ctx.symbolDepth[id] = depth;
            }
            ctx.trackedSymbols = prevTrackedSymbols;
            return result;
        }
        finally
        {
            if (origin != null)
            {
                ctx.symbolDepth[origin] = originDepth;
            }
        }

        // !!! TODO: Attempt node reuse or parse nodes to minimize copying once text range setting is set up
        // deepCloneOrReuseNode := func(node T) T {
        // 	if !nodeIsSynthesized(node) && getParseTreeNode(node) == node {
        // 		return node
        // 	}
        // 	return setTextRange(b.ctx, b.f.cloneNode(visitEachChildWorker(node, deepCloneOrReuseNode, nil /*b.ctx*/, deepCloneOrReuseNodes, deepCloneOrReuseNode)), node)
        // }

        // deepCloneOrReuseNodes := func(nodes *NodeArray[*ast.Node], visitor Visitor, test func(node *ast.Node) bool, start number, count number) *NodeArray[*ast.Node] {
        // 	if nodes != nil && nodes.length == 0 {
        // 		// Ensure we explicitly make a copy of an empty array; visitNodes will not do this unless the array has elements,
        // 		// which can lead to us reusing the same empty NodeArray more than once within the same AST during type noding.
        // 		return setTextRangeWorker(b.f.NewNodeArray(nil, nodes.hasTrailingComma), nodes)
        // 	}
        // 	return visitNodes(nodes, visitor, test, start, count)
        // }
    }

    internal Node typeToTypeNode(Type t)
    {
        var inTypeAlias = ctx.flags & Flags.InTypeAlias;
        ctx.flags &= ~Flags.InTypeAlias;

        if (t == null)
        {
            if ((ctx.flags & Flags.AllowEmptyUnionOrIntersection) == 0)
            {
                ctx.encounteredError = true;
                return null;
                // TODO: GH#18217
            }
            ctx.approximateLength += 3;
            return f.NewKeywordTypeNode(Kind.AnyKeyword);
        }

        t = getNonDistributedTypeParameter(t);

        // Push type onto typeStack for expansion depth tracking
        var pushedTypeStack = false;
        if (ctx.maxExpansionDepth >= 0)
        {
            (ctx.typeStack ??= new()).Add(t);
            pushedTypeStack = true;
        }
        var decrementDepth = false;
        try
        {
            return typeToTypeNode_body(t, inTypeAlias, ref decrementDepth);
        }
        finally
        {
            if (decrementDepth)
            {
                ctx.depth--;
            }
            if (pushedTypeStack)
            {
                ctx.typeStack.RemoveAt(ctx.typeStack.Count - 1);
            }
        }
    }

    // C#-only: the body of typeToTypeNode after its deferred cleanups are registered (Go's `defer`s run in
    // typeToTypeNode's finally block).
    private Node typeToTypeNode_body(Type t, Flags inTypeAlias, ref bool decrementDepth)
    {
        if ((ctx.flags & Flags.NoTypeReduction) == 0)
        {
            t = ch.getReducedType(t);
        }

        if ((t.flags & TypeFlags.Any) != 0)
        {
            if (t.alias != null)
            {
                return t.alias.ToTypeReferenceNode(this);
            }
            if (t == ch.unresolvedType)
            {
                return e.AddSyntheticLeadingComment(f.NewKeywordTypeNode(Kind.AnyKeyword), Kind.MultiLineCommentTrivia, "unresolved", false /*hasTrailingNewLine*/);
            }
            ctx.approximateLength += 3;
            return f.NewKeywordTypeNode(CoreUtil.IfElse(t == ch.intrinsicMarkerType, Kind.IntrinsicKeyword, Kind.AnyKeyword));
        }
        if ((t.flags & TypeFlags.Unknown) != 0)
        {
            return f.NewKeywordTypeNode(Kind.UnknownKeyword);
        }
        if ((t.flags & TypeFlags.String) != 0)
        {
            ctx.approximateLength += 6;
            return f.NewKeywordTypeNode(Kind.StringKeyword);
        }
        if ((t.flags & TypeFlags.Number) != 0)
        {
            ctx.approximateLength += 6;
            return f.NewKeywordTypeNode(Kind.NumberKeyword);
        }
        if ((t.flags & TypeFlags.BigInt) != 0)
        {
            ctx.approximateLength += 6;
            return f.NewKeywordTypeNode(Kind.BigIntKeyword);
        }
        if ((t.flags & TypeFlags.Boolean) != 0 && t.alias == null)
        {
            ctx.approximateLength += 7;
            return f.NewKeywordTypeNode(Kind.BooleanKeyword);
        }
        var expandingEnum = false;
        if ((t.flags & TypeFlags.EnumLike) != 0)
        {
            if ((t.symbol.Flags() & SymbolFlags.EnumMember) != 0)
            {
                var parentSymbol = ch.getParentOfSymbol(t.symbol);
                var parentName = symbolToTypeNode(parentSymbol, SymbolFlags.Type, null);
                if (ch.getDeclaredTypeOfSymbol(parentSymbol) == t)
                {
                    return parentName;
                }
                var memberName = AstUtil.SymbolName(t.symbol);
                if (ScannerUtil.IsIdentifierText(memberName, LanguageVariant.Standard))
                {
                    return appendReferenceToType(parentName /* as TypeReference | ImportTypeNode */, f.NewTypeReferenceNode(f.NewIdentifier(memberName), null /*typeArguments*/));
                }
                if (AstUtil.IsImportTypeNode(parentName))
                {
                    parentName.AsImportTypeNode().IsTypeOf = true;
                    // mutably update, node is freshly manufactured anyhow
                    return f.NewIndexedAccessTypeNode(parentName, f.NewLiteralTypeNode(newStringLiteral(memberName)));
                }
                else if (AstUtil.IsTypeReferenceNode(parentName))
                {
                    return f.NewIndexedAccessTypeNode(f.NewTypeQueryNode(parentName.AsTypeReferenceNode().TypeName, null), f.NewLiteralTypeNode(newStringLiteral(memberName)));
                }
                else
                {
                    throw new InvalidOperationException("Unhandled type node kind returned from `symbolToTypeNode`.");
                }
            }
            if ((t.flags & TypeFlags.Union) == 0 || !shouldExpandType(t, false /*isAlias*/))
            {
                return symbolToTypeNode(t.symbol, SymbolFlags.Type, null);
            }
            expandingEnum = true;
        }
        if ((t.flags & TypeFlags.StringLiteral) != 0)
        {
            ctx.approximateLength += len((string)t.AsLiteralType().value) + 2;
            var lit = newStringLiteral((string)t.AsLiteralType().value);
            e.AddEmitFlags(lit, EFNoAsciiEscaping);
            return f.NewLiteralTypeNode(lit);
        }
        if ((t.flags & TypeFlags.NumberLiteral) != 0)
        {
            var value = (Number)t.AsLiteralType().value;
            ctx.approximateLength += len(value.String());
            if (value < 0)
            {
                return f.NewLiteralTypeNode(f.NewPrefixUnaryExpression(Kind.MinusToken, f.NewNumericLiteral(value.String()[1..], TokenFlags.None)));
            }
            else
            {
                return f.NewLiteralTypeNode(f.NewNumericLiteral(value.String(), TokenFlags.None));
            }
        }
        if ((t.flags & TypeFlags.BigIntLiteral) != 0)
        {
            ctx.approximateLength += len(pseudoBigIntToString(getBigIntLiteralValue(t))) + 1;
            return f.NewLiteralTypeNode(f.NewBigIntLiteral(pseudoBigIntToString(getBigIntLiteralValue(t)) + "n", TokenFlags.None));
        }
        if ((t.flags & TypeFlags.BooleanLiteral) != 0)
        {
            if ((bool)t.AsLiteralType().value)
            {
                ctx.approximateLength += 4;
                return f.NewLiteralTypeNode(f.NewKeywordExpression(Kind.TrueKeyword));
            }
            else
            {
                ctx.approximateLength += 5;
                return f.NewLiteralTypeNode(f.NewKeywordExpression(Kind.FalseKeyword));
            }
        }
        if ((t.flags & TypeFlags.UniqueESSymbol) != 0)
        {
            if ((ctx.flags & Flags.AllowUniqueESSymbolType) == 0)
            {
                if (ch.IsValueSymbolAccessible(t.symbol, ctx.enclosingDeclaration))
                {
                    ctx.approximateLength += 6;
                    return symbolToTypeNode(t.symbol, SymbolFlags.Value, null);
                }
                ctx.tracker.ReportInaccessibleUniqueSymbolError();
            }
            ctx.approximateLength += 13;
            return f.NewTypeOperatorNode(Kind.UniqueKeyword, f.NewKeywordTypeNode(Kind.SymbolKeyword));
        }
        if ((t.flags & TypeFlags.Void) != 0)
        {
            ctx.approximateLength += 4;
            return f.NewKeywordTypeNode(Kind.VoidKeyword);
        }
        if ((t.flags & TypeFlags.Undefined) != 0)
        {
            ctx.approximateLength += 9;
            return f.NewKeywordTypeNode(Kind.UndefinedKeyword);
        }
        if ((t.flags & TypeFlags.Null) != 0)
        {
            ctx.approximateLength += 4;
            return f.NewLiteralTypeNode(f.NewKeywordExpression(Kind.NullKeyword));
        }
        if ((t.flags & TypeFlags.Never) != 0)
        {
            ctx.approximateLength += 5;
            return f.NewKeywordTypeNode(Kind.NeverKeyword);
        }
        if ((t.flags & TypeFlags.ESSymbol) != 0)
        {
            ctx.approximateLength += 6;
            return f.NewKeywordTypeNode(Kind.SymbolKeyword);
        }
        if ((t.flags & TypeFlags.NonPrimitive) != 0)
        {
            ctx.approximateLength += 6;
            return f.NewKeywordTypeNode(Kind.ObjectKeyword);
        }
        if (isThisTypeParameter(t))
        {
            if ((ctx.flags & Flags.InObjectTypeLiteral) != 0)
            {
                if (!ctx.encounteredError && (ctx.flags & Flags.AllowThisInObjectLiteral) == 0)
                {
                    ctx.encounteredError = true;
                }
                ctx.tracker.ReportInaccessibleThisError();
            }
            ctx.approximateLength += 4;
            return f.NewThisTypeNode();
        }

        if (inTypeAlias == 0 && t.alias != null && ((ctx.flags & Flags.UseAliasDefinedOutsideCurrentScope) != 0 || ch.IsTypeSymbolAccessible(t.alias.Symbol(), ctx.enclosingDeclaration)))
        {
            // If we should expand this type alias, skip the alias and fall through to expand the underlying type
            if (!shouldExpandType(t, true /*isAlias*/))
            {
                var sym = t.alias.Symbol();
                var typeArgumentNodes = mapToTypeNodes(t.alias.TypeArguments(), false /*isBareList*/);
                if (isReservedMemberName(sym.Name()) && (sym.Flags() & SymbolFlags.Class) == 0)
                {
                    return f.NewTypeReferenceNode(f.NewIdentifier(""), typeArgumentNodes);
                }
                if (typeArgumentNodes != null && typeArgumentNodes.Nodes.Length == 1 && sym == ch.globalArrayType.symbol)
                {
                    return f.NewArrayTypeNode(typeArgumentNodes.Nodes[0]);
                }
                return symbolToTypeNode(sym, SymbolFlags.Type, typeArgumentNodes);
            }
            // Expanding: increment depth and process the underlying type
            ctx.depth++;
            decrementDepth = true;
        }

        var objectFlags = t.objectFlags;

        if ((objectFlags & ObjectFlags.Reference) != 0)
        {
            Debug.Assert((t.Flags() & TypeFlags.Object) != 0);
            // When expanding, expand type references to their structural form
            if (shouldExpandType(t, false /*isAlias*/))
            {
                ctx.depth++;
                var result = createAnonymousTypeNodeEx(t, true /*forceClassExpansion*/, true /*forceExpansion*/);
                ctx.depth--;
                return result;
            }
            if (ch.isArrayOrTupleType(t))
            {
                return visitAndTransformType(t, static (b, t) => b.arrayOrTupleTypeToNode(t));
            }
            else if (t.AsTypeReference().node != null)
            {
                return visitAndTransformType(t, static (b, t) => b.typeReferenceToTypeNode(t));
            }
            else
            {
                return typeReferenceToTypeNode(t);
            }
        }
        if ((t.flags & TypeFlags.TypeParameter) != 0 || (objectFlags & ObjectFlags.ClassOrInterface) != 0)
        {
            // When expanding class or interface types, show their structural form
            if ((objectFlags & ObjectFlags.ClassOrInterface) != 0 && shouldExpandType(t, false /*isAlias*/))
            {
                ctx.depth++;
                var result = createAnonymousTypeNodeEx(t, true /*forceClassExpansion*/, true /*forceExpansion*/);
                ctx.depth--;
                return result;
            }
            if ((t.flags & TypeFlags.TypeParameter) != 0 && ctx.inferTypeParameters != null && Array.IndexOf(ctx.inferTypeParameters, t) >= 0)
            {
                ctx.approximateLength += len(AstUtil.SymbolName(t.symbol)) + 6;
                Node constraintNode = null;
                var constraint = ch.getConstraintOfTypeParameter(t);
                if (constraint != null)
                {
                    // If the infer type has a constraint that is not the same as the constraint
                    // we would have normally inferred based on b, we emit the constraint
                    // using `infer T extends ?`. We omit inferred constraints from type references
                    // as they may be elided.
                    var inferredConstraint = ch.getInferredTypeParameterConstraint(t, true /*omitTypeReferences*/);
                    if (!(inferredConstraint != null && ch.isTypeIdenticalTo(constraint, inferredConstraint)))
                    {
                        ctx.approximateLength += 9;
                        constraintNode = typeToTypeNode(constraint);
                    }
                }
                return f.NewInferTypeNode(typeParameterToDeclarationWithConstraint(t, constraintNode));
            }
            if ((ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0 && (t.flags & TypeFlags.TypeParameter) != 0)
            {
                var name = typeParameterToName(t);
                ctx.approximateLength += len(name.Text);
                return f.NewTypeReferenceNode(newIdentifier(name.Text, t.symbol), null /*typeArguments*/);
            }
            // Ignore constraint/default when creating a usage (as opposed to declaration) of a type parameter.
            if (t.symbol != null)
            {
                return symbolToTypeNode(t.symbol, SymbolFlags.Type, null);
            }
            string name2;
            if ((t == ch.markerSuperTypeForCheck || t == ch.markerSubTypeForCheck) && ch.varianceTypeParameter != null && ch.varianceTypeParameter.symbol != null)
            {
                name2 = CoreUtil.IfElse(t == ch.markerSubTypeForCheck, "sub-", "super-") + AstUtil.SymbolName(ch.varianceTypeParameter.symbol);
            }
            else
            {
                name2 = "?";
            }
            return f.NewTypeReferenceNode(newIdentifier(name2, null /*symbol*/), null /*typeArguments*/);
        }
        if ((t.flags & TypeFlags.Union) != 0 && t.AsUnionType().origin != null)
        {
            t = t.AsUnionType().origin;
        }
        if ((t.flags & (TypeFlags.Union | TypeFlags.Intersection)) != 0)
        {
            Type[] types;
            if ((t.flags & TypeFlags.Union) != 0)
            {
                types = ch.formatUnionTypes(t.AsUnionType().types, expandingEnum);
            }
            else
            {
                types = t.AsIntersectionType().types;
            }
            if (len(types) == 1)
            {
                return typeToTypeNode(types[0]);
            }
            var typeNodes = mapToTypeNodes(types, true /*isBareList*/);
            if (typeNodes != null && typeNodes.Nodes.Length > 0)
            {
                if ((t.flags & TypeFlags.Union) != 0)
                {
                    return f.NewUnionTypeNode(typeNodes);
                }
                else
                {
                    return f.NewIntersectionTypeNode(typeNodes);
                }
            }
            else
            {
                if (!ctx.encounteredError && (ctx.flags & Flags.AllowEmptyUnionOrIntersection) == 0)
                {
                    ctx.encounteredError = true;
                }
                return null;
                // TODO: GH#18217
            }
        }
        if ((objectFlags & (ObjectFlags.Anonymous | ObjectFlags.Mapped)) != 0)
        {
            Debug.Assert((t.Flags() & TypeFlags.Object) != 0);
            // The type is an object literal type.
            return createAnonymousTypeNode(t);
        }
        if ((t.flags & TypeFlags.Index) != 0)
        {
            var indexedType = t.Target();
            ctx.approximateLength += 6;
            var indexTypeNode = typeToTypeNode(indexedType);
            return f.NewTypeOperatorNode(Kind.KeyOfKeyword, indexTypeNode);
        }
        if ((t.flags & TypeFlags.TemplateLiteral) != 0)
        {
            var texts = t.AsTemplateLiteralType().texts;
            var types = t.AsTemplateLiteralType().types;
            var templateHead = f.NewTemplateHead(texts[0], "", TokenFlags.None);
            e.AddEmitFlags(templateHead, EFNoAsciiEscaping);
            var templateSpans = f.NewNodeList(CoreUtil.MapIndex(types, (t, i) =>
            {
                Node res;
                if (i < types.Length - 1)
                {
                    res = f.NewTemplateMiddle(texts[i + 1], "", TokenFlags.None);
                }
                else
                {
                    res = f.NewTemplateTail(texts[i + 1], "", TokenFlags.None);
                }
                e.AddEmitFlags(res, EFNoAsciiEscaping);
                return f.NewTemplateLiteralTypeSpan(typeToTypeNode(t), res);
            }));
            ctx.approximateLength += 2;
            return f.NewTemplateLiteralTypeNode(templateHead, templateSpans);
        }
        if ((t.flags & TypeFlags.StringMapping) != 0)
        {
            var typeNode = typeToTypeNode(t.Target());
            return symbolToTypeNode(t.AsStringMappingType().symbol, SymbolFlags.Type, f.NewNodeList([typeNode]));
        }
        if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            var objectTypeNode = typeToTypeNode(t.AsIndexedAccessType().objectType);
            var indexTypeNode = typeToTypeNode(t.AsIndexedAccessType().indexType);
            ctx.approximateLength += 2;
            return f.NewIndexedAccessTypeNode(objectTypeNode, indexTypeNode);
        }
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            return visitAndTransformType(t, static (b, t) => b.conditionalTypeToTypeNode(t));
        }
        if ((t.flags & TypeFlags.Substitution) != 0)
        {
            var typeNode = typeToTypeNode(t.AsSubstitutionType().baseType);
            if (!ch.isNoInferType(t))
            {
                return typeNode;
            }
            var noInferSymbol = ch.getGlobalTypeAliasSymbol("NoInfer", 1, false);
            if (noInferSymbol != null)
            {
                return symbolToTypeNode(noInferSymbol, SymbolFlags.Type, f.NewNodeList([typeNode]));
            }
            else
            {
                return typeNode;
            }
        }

        throw new InvalidOperationException("Should be unreachable.");
    }

    internal Node newStringLiteral(string text) => newStringLiteralEx(text, false /*isSingleQuote*/);

    internal Node newStringLiteralEx(string text, bool isSingleQuote)
    {
        var flags = TokenFlags.None;
        if (isSingleQuote || (ctx.flags & Flags.UseSingleQuotesForStringLiteralType) != 0)
        {
            flags |= TokenFlags.SingleQuote;
        }
        var node = f.NewStringLiteral(text, flags);
        return node;
    }
}

// Direct serialization core functions for types, type aliases, and symbols

public sealed partial class TypeAlias
{
    public Node ToTypeReferenceNode(NodeBuilderImpl b) =>
        b.f.NewTypeReferenceNode(b.symbolToEntityNameNode(this.Symbol()), b.mapToTypeNodes(this.TypeArguments(), false /*isBareList*/));
}

public sealed partial class NodeBuilderImpl
{
    internal Node newIdentifier(string text, Symbol symbol)
    {
        var id = f.NewIdentifier(text);
        if (symbol != null)
        {
            idToSymbol[id] = symbol;
        }
        return id;
    }

    internal void setDisplayTypeArgumentsIfAny(Node node, NodeList typeArguments)
    {
        if (typeArguments != null && typeArguments.Nodes.Length != 0)
        {
            e.SetDisplayTypeArguments(node, typeArguments);
        }
    }

    // referenceTypeArguments returns typeArguments for a reference to name. A list
    // with type parameter declarations is recorded as display type arguments of
    // name's last identifier, and the reference gets no type arguments.
    internal NodeList referenceTypeArguments(Node name, NodeList typeArguments)
    {
        if (typeArguments == null || !CoreUtil.Some(typeArguments.Nodes, AstUtil.IsTypeParameterDeclaration))
        {
            return typeArguments;
        }
        e.SetDisplayTypeArguments(getLastIdentifier(name), typeArguments);
        return null;
    }

    internal NodeList lookupInstantiatedTypeArgumentNodes(Symbol[] chain, int index)
    {
        if (shouldWriteTypeParametersInQualifiedName(chain, index))
        {
            var symbol = chain[index];
            var nextSymbol = chain[index + 1];
            if ((nextSymbol.CheckFlags() & CheckFlags.Instantiated) == 0)
            {
                return null;
            }

            var targetSymbol = symbol;
            if ((symbol.Flags() & SymbolFlags.Alias) != 0 && !ch.canGetTypeParametersOfClassOrInterface(symbol))
            {
                targetSymbol = ch.resolveAlias(symbol);
            }

            if (!ch.canGetTypeParametersOfClassOrInterface(targetSymbol))
            {
                return null;
            }

            var @params = getTypeParametersOfClassOrInterface(targetSymbol);
            var targetMapper = ch.valueSymbolLinks.Get(nextSymbol).mapper;
            if (targetMapper != null)
            {
                @params = CoreUtil.Map(@params, targetMapper.Map);
            }
            return mapToTypeNodes(@params, false /*isBareList*/);
        }
        return null;
    }

    internal NodeList lookupExpressionChainTypeArgumentNodes(Symbol[] chain, int index)
    {
        if (shouldWriteTypeParametersInQualifiedName(chain, index))
        {
            var symbol = chain[index];
            var symbolId = AstUtil.GetSymbolId(symbol);
            if (ctx.typeParameterSymbolList.Has(symbolId))
            {
                return null;
            }

            ctx.typeParameterSymbolList.Add(symbolId);
            var typeArgumentNodes = lookupInstantiatedTypeArgumentNodes(chain, index);
            if (typeArgumentNodes != null)
            {
                return typeArgumentNodes;
            }
            var typeParameterNodes = typeParametersToTypeParameterDeclarations(symbol);
            if (len(typeParameterNodes) > 0)
            {
                return f.NewNodeList(typeParameterNodes);
            }
        }
        return null;
    }

    internal bool shouldWriteTypeParametersInQualifiedName(Symbol[] chain, int index) =>
        (ctx.flags & Flags.WriteTypeParametersInQualifiedName) != 0 && index < chain.Length - 1;
}

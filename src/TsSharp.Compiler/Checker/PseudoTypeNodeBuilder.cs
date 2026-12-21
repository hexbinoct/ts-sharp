// Ported from TypeScript v7.1.2: tsc/internal/checker/pseudotypenodebuilder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.PseudoChecking;
using static TsSharp.Checking.CheckerUtil;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Checking;

public sealed partial class NodeBuilderImpl
{
    // pseudoTypeToNodeWithCheckerFallback is like pseudoTypeToNode but when the top-level pseudo type
    // is PseudoTypeInferred, it reports any error nodes and then serializes from the checker's type.
    // This avoids incorrect type output when PseudoTypeInferred would derive the type from the
    // original declaration expression in an instantiated context.
    internal Node pseudoTypeToNodeWithCheckerFallback(PseudoType t, Type checkerType)
    {
        if (t.Kind == PseudoTypeKind.Inferred)
        {
            if (!ctx.suppressReportInferenceFallback)
            {
                var errorNodes = t.AsPseudoTypeInferred().ErrorNodes;
                if (len(errorNodes) > 0)
                {
                    foreach (var n in errorNodes)
                    {
                        ctx.tracker.ReportInferenceFallback(n);
                    }
                }
                else
                {
                    ctx.tracker.ReportInferenceFallback(t.AsPseudoTypeInferred().Expression);
                }
            }
            var oldSuppress = ctx.suppressReportInferenceFallback;
            ctx.suppressReportInferenceFallback = true;
            var result = typeToTypeNode(checkerType);
            ctx.suppressReportInferenceFallback = oldSuppress;
            return result;
        }
        else if (t.Kind == PseudoTypeKind.Direct)
        {
            var existing = t.AsPseudoTypeDirect().TypeNode;
            if (!canReuseExistingJSTypeNode(existing, checkerType))
            {
                if (!ctx.suppressReportInferenceFallback)
                {
                    ctx.tracker.ReportInferenceFallback(existing);
                }
                var oldSuppress = ctx.suppressReportInferenceFallback;
                ctx.suppressReportInferenceFallback = true;
                var result = typeToTypeNode(checkerType);
                ctx.suppressReportInferenceFallback = oldSuppress;
                return result;
            }
        }
        return pseudoTypeToNode(t);
    }

    // Maps a pseudochecker's pseudotypes into ast nodes and reports any inference fallback errors the pseudotype structure implies
    internal Node pseudoTypeToNode(PseudoType t)
    {
        Debug.Assert(t != null, "Attempted to serialize nil pseudotype");
        switch (t.Kind)
        {
            case PseudoTypeKind.Direct:
                return reuseTypeNode(t.AsPseudoTypeDirect().TypeNode);
            case PseudoTypeKind.Inferred:
            {
                var inferred = t.AsPseudoTypeInferred();
                var node = inferred.Expression;
                var errorNodes = inferred.ErrorNodes;
                if (len(errorNodes) > 0)
                {
                    foreach (var n in errorNodes)
                    {
                        ctx.tracker.ReportInferenceFallback(n);
                    }
                }
                else if (AstUtil.IsEntityNameExpression(node) && AstUtil.IsDeclaration(node.Parent))
                {
                    ctx.tracker.ReportInferenceFallback(node.Parent);
                }
                else
                {
                    ctx.tracker.ReportInferenceFallback(node);
                }
                if (inferred.IsSignatureReturn)
                {
                    return serializeReturnTypeForSignature(ch.getSignatureFromDeclaration(node), false);
                }
                // use symbol type from parent declaration to automatically handle expression type widening without duplicating logic
                if (AstUtil.IsReturnStatement(node.Parent))
                {
                    var enclosing = AstUtil.GetContainingFunction(node);
                    if (AstUtil.IsAccessor(enclosing))
                    {
                        return serializeTypeForDeclaration(enclosing, null, null, false);
                    }
                    return serializeReturnTypeForSignature(ch.getSignatureFromDeclaration(enclosing), false);
                }
                if (AstUtil.IsArrowFunction(node.Parent) && node.Parent.AsArrowFunction().Body == node)
                {
                    return serializeReturnTypeForSignature(ch.getSignatureFromDeclaration(node.Parent), false);
                }
                if (AstUtil.IsDeclaration(node.Parent))
                {
                    return serializeTypeForDeclaration(node.Parent, null, null, false);
                }
                // This might be effectively unreachable. If it's not, it may need more widening rules to mirror checker behavior for whatever expressions are serialized here
                var ty = ch.getTypeOfExpression(node);
                return typeToTypeNode(ty);
            }
            case PseudoTypeKind.NoResult:
            {
                var node = t.AsPseudoTypeNoResult().Declaration;
                ctx.tracker.ReportInferenceFallback(node);
                if (AstUtil.IsFunctionLike(node) && !AstUtil.IsAccessor(node))
                {
                    return serializeReturnTypeForSignature(ch.getSignatureFromDeclaration(node), false);
                }
                return serializeTypeForDeclaration(node, null, null, false);
            }
            case PseudoTypeKind.MaybeConstLocation:
            {
                var d = t.AsPseudoTypeMaybeConstLocation();
                // see checkExpressionWithContextualType for general literal widening rules which need to be emulated here, plus
                // checkTemplateLiteralExpression for template literal widening rules if the pseudochecker ever supports literalized templates
                var isInConstContext = ch.isConstContext(d.Node);
                if (!isInConstContext && PseudoCheckerUtil.IsInConstContext(d.Node))
                {
                    // Only consult the contextual type if the pseudochecker's syntactic check also puts us in a const context.
                    // getContextualType returns post-inference results at node-printing time which may not have existed
                    // during initial checking (e.g. when the contextual type depends on inference), causing incorrect
                    // literal type preservation.
                    var contextualType = ch.getContextualType(d.Node, ContextFlags.None);
                    var ct = pseudoTypeToType(d.ConstType);
                    if (ct != null && ch.isLiteralOfContextualType(ct, ch.instantiateContextualType(contextualType, d.Node, ContextFlags.None)))
                    {
                        isInConstContext = true;
                    }
                }
                if (isInConstContext)
                {
                    return pseudoTypeToNode(d.ConstType);
                }
                else
                {
                    return pseudoTypeToNode(d.RegularType);
                }
            }
            case PseudoTypeKind.Union:
            {
                var res = new List<Node>();
                var hasElidedType = false;
                var hasUndefined = false;
                var members = t.AsPseudoTypeUnion().Types;
                void appendTypeNode(Node node)
                {
                    if (AstUtil.IsUnionTypeNode(node))
                    {
                        foreach (var n in node.AsUnionTypeNode().Types.Nodes)
                        {
                            appendTypeNode(n);
                        }
                        return;
                    }
                    if (node.Kind == Kind.UndefinedKeyword)
                    {
                        if (hasUndefined)
                        {
                            return;
                        }
                        hasUndefined = true;
                    }
                    res.Add(node);
                }
                foreach (var m in members ?? [])
                {
                    if (!ch.strictNullChecks)
                    {
                        if (m.Kind == PseudoTypeKind.Undefined || m.Kind == PseudoTypeKind.Null)
                        {
                            hasElidedType = true;
                            continue;
                        }
                    }
                    appendTypeNode(pseudoTypeToNode(m));
                }
                if (res.Count == 1)
                {
                    return res[0];
                }
                if (res.Count == 0)
                {
                    if (hasElidedType)
                    {
                        return f.NewKeywordTypeNode(Kind.AnyKeyword);
                    }
                    return f.NewKeywordTypeNode(Kind.NeverKeyword);
                }
                return f.NewUnionTypeNode(f.NewNodeList(res.ToArray()));
            }
            case PseudoTypeKind.Undefined:
                if (!ch.strictNullChecks)
                {
                    return f.NewKeywordTypeNode(Kind.AnyKeyword);
                }
                return f.NewKeywordTypeNode(Kind.UndefinedKeyword);
            case PseudoTypeKind.Null:
                if (!ch.strictNullChecks)
                {
                    return f.NewKeywordTypeNode(Kind.AnyKeyword);
                }
                return f.NewLiteralTypeNode(f.NewKeywordExpression(Kind.NullKeyword));
            case PseudoTypeKind.Any:
                return f.NewKeywordTypeNode(Kind.AnyKeyword);
            case PseudoTypeKind.String:
                return f.NewKeywordTypeNode(Kind.StringKeyword);
            case PseudoTypeKind.Number:
                return f.NewKeywordTypeNode(Kind.NumberKeyword);
            case PseudoTypeKind.BigInt:
                return f.NewKeywordTypeNode(Kind.BigIntKeyword);
            case PseudoTypeKind.Boolean:
                return f.NewKeywordTypeNode(Kind.BooleanKeyword);
            case PseudoTypeKind.False:
                return f.NewLiteralTypeNode(f.NewKeywordExpression(Kind.FalseKeyword));
            case PseudoTypeKind.True:
                return f.NewLiteralTypeNode(f.NewKeywordExpression(Kind.TrueKeyword));
            case PseudoTypeKind.SingleCallSignature:
            {
                var d = t.AsPseudoTypeSingleCallSignature();
                var signature = ch.getSignatureFromDeclaration(d.Signature);
                var expandedParams = ch.getExpandedParameters(signature, true /*skipUnionExpanding*/)[0];
                var cleanup = enterNewScope(d.Signature, expandedParams, signature.TypeParameters(), signature.parameters, signature.mapper);
                try
                {
                    NodeList typeParams = null;
                    if (len(d.TypeParameters) > 0)
                    {
                        var res = new List<Node>(d.TypeParameters.Length);
                        foreach (var tp in d.TypeParameters)
                        {
                            res.Add(reuseNode(tp.AsNode()));
                        }
                        typeParams = f.NewNodeList(res.ToArray());
                    }
                    var @params = pseudoParametersToNodeList(d.Parameters);
                    var returnType = pseudoTypeToNode(d.ReturnType);
                    return f.NewFunctionTypeNode(typeParams, @params, returnType);
                }
                finally
                {
                    cleanup();
                }
            }
            case PseudoTypeKind.Tuple:
            {
                var res = new List<Node>();
                var elements = t.AsPseudoTypeTuple().Elements;
                foreach (var el in elements ?? [])
                {
                    res.Add(pseudoTypeToNode(el));
                }
                // pseudo-tuples are implicitly `readonly` since they originate from `as const` contexts
                // but strada *sometimes* fails to add the `readonly` modifier to the generated node.
                var result = f.NewTupleTypeNode(f.NewNodeList(res.ToArray()));
                e.AddEmitFlags(result, EFSingleLine);
                return f.NewTypeOperatorNode(Kind.ReadonlyKeyword, result);
            }
            case PseudoTypeKind.ObjectLiteral:
            {
                var elements = t.AsPseudoTypeObjectLiteral().Elements;
                if (len(elements) == 0)
                {
                    var emptyResult = f.NewTypeLiteralNode(f.NewNodeList(null));
                    e.AddEmitFlags(emptyResult, EFSingleLine);
                    return emptyResult;
                }
                // NOTE: using the checker's `isConstContext` instead of the pseudochecker's `isInConstContext`
                // results in different results here. The checker one is more "correct" but means we'll mark
                // objects in parameter positions contextually typed by const type parameters as readonly -
                // something a true syntactic ID emitter couldn't possibly know (since the signature could
                // be from across files). This can't *really* happen in any cases ID doesn't already error on, though.
                // Just something to keep in mind if the ID checker keeps growing.
                var isConst = ch.isConstContext(elements[0].Name.Parent.Parent);
                var newElements = new List<Node>(elements.Length);

                // Member types are serialized within an object type literal, so set the
                // corresponding flag to mirror createTypeNodeFromObjectType. This ensures
                // inaccessible `this` references inside the members are reported (TS2527).
                var restoreObjectLiteralFlags = saveRestoreFlags();
                ctx.flags |= Flags.InObjectTypeLiteral;

                foreach (var el in elements ?? [])
                {
                    ModifierList modifiers = null;
                    if (isConst || (el.Kind == PseudoObjectElementKind.PropertyAssignment && el.AsPseudoPropertyAssignment().Readonly))
                    {
                        modifiers = f.NewModifierList([f.NewModifier(Kind.ReadonlyKeyword)]);
                    }
                    Action cleanup = null;
                    if (el.Kind != PseudoObjectElementKind.PropertyAssignment)
                    {
                        var signature = ch.getSignatureFromDeclaration(el.Signature());
                        var expandedParams = ch.getExpandedParameters(signature, true /*skipUnionExpanding*/)[0];
                        cleanup = enterNewScope(el.Signature(), expandedParams, signature.TypeParameters(), signature.parameters, signature.mapper);
                    }
                    Node newProp = null;
                    switch (el.Kind)
                    {
                        case PseudoObjectElementKind.Method:
                        {
                            var d = el.AsPseudoObjectMethod();
                            NodeList typeParams = null;
                            if (len(d.TypeParameters) > 0)
                            {
                                var res = new List<Node>(d.TypeParameters.Length);
                                foreach (var tp in d.TypeParameters)
                                {
                                    res.Add(reuseNode(tp.AsNode()));
                                }
                                typeParams = f.NewNodeList(res.ToArray());
                            }
                            if (isConst)
                            {
                                newProp = f.NewPropertySignatureDeclaration(
                                    modifiers,
                                    reuseName(el.Name, false /*isMethod*/),
                                    null,
                                    f.NewFunctionTypeNode(
                                        typeParams,
                                        pseudoParametersToNodeList(d.Parameters),
                                        pseudoTypeToNode(d.ReturnType)),
                                    null);
                                break;
                            }
                            newProp = f.NewMethodSignatureDeclaration(
                                modifiers,
                                reuseName(el.Name, true /*isMethod*/),
                                null,
                                typeParams,
                                pseudoParametersToNodeList(d.Parameters),
                                pseudoTypeToNode(d.ReturnType));
                            break;
                        }
                        case PseudoObjectElementKind.PropertyAssignment:
                        {
                            var d = el.AsPseudoPropertyAssignment();
                            newProp = f.NewPropertySignatureDeclaration(
                                modifiers,
                                reuseName(el.Name, false /*isMethod*/),
                                null,
                                pseudoTypeToNode(d.Type),
                                null);
                            break;
                        }
                        case PseudoObjectElementKind.SetAccessor:
                        {
                            var d = el.AsPseudoSetAccessor();
                            newProp = f.NewSetAccessorDeclaration(
                                null,
                                reuseName(el.Name, false /*isMethod*/),
                                null,
                                f.NewNodeList([pseudoParameterToNode(d.Parameter)]),
                                null,
                                null,
                                null);
                            break;
                        }
                        case PseudoObjectElementKind.GetAccessor:
                        {
                            var d = el.AsPseudoGetAccessor();
                            newProp = f.NewGetAccessorDeclaration(
                                null,
                                reuseName(el.Name, false /*isMethod*/),
                                null,
                                null,
                                pseudoTypeToNode(d.Type),
                                null,
                                null);
                            break;
                        }
                    }
                    if (ctx.enclosingFile == AstUtil.GetSourceFileOfNode(el.Name))
                    {
                        e.SetCommentRange(newProp, el.Name.Parent.Loc);
                    }
                    newElements.Add(newProp);
                    if (cleanup != null)
                    {
                        cleanup();
                    }
                }
                restoreObjectLiteralFlags();
                var result = f.NewTypeLiteralNode(f.NewNodeList(newElements.ToArray()));
                if ((ctx.flags & Flags.MultilineObjectLiterals) == 0)
                {
                    e.AddEmitFlags(result, EFSingleLine);
                }
                return result;
            }
            case PseudoTypeKind.StringLiteral:
            case PseudoTypeKind.NumericLiteral:
            case PseudoTypeKind.BigIntLiteral:
            {
                var source = t.AsPseudoTypeLiteral().Node;
                return f.NewLiteralTypeNode(reuseNode(source));
            }
            default:
                Debug.AssertNever(t.Kind, "Unhandled pseudotype kind in pseudotype node construction");
                return null;
        }
    }

    internal NodeList pseudoParametersToNodeList(PseudoParameter[] @params)
    {
        var res = new List<Node>(len(@params));
        if (@params != null)
        {
            foreach (var p in @params)
            {
                res.Add(pseudoParameterToNode(p));
            }
        }
        return f.NewNodeList(res.ToArray());
    }

    internal Node pseudoParameterToNode(PseudoParameter p)
    {
        Node dotDotDot = null;
        Node questionMark = null;
        if (p.Rest)
        {
            dotDotDot = f.NewToken(Kind.DotDotDotToken);
        }
        if (p.Optional)
        {
            questionMark = f.NewToken(Kind.QuestionToken);
        }
        var parameter = f.NewParameterDeclaration(
            null,
            dotDotDot,
            // matches strada behavior of always reserializing param names from scratch
            parameterToParameterDeclarationName(p.Name.Parent.Symbol(), p.Name.Parent),
            questionMark,
            pseudoTypeToNode(p.Type),
            null);
        var original = p.Name.Parent;
        if (AstUtil.IsParameterDeclaration(original))
        {
            setCommentRange(parameter, original);
        }
        return parameter;
    }

    // see `typeNodeIsEquivalentToType` in strada, but applied more broadly here, so is setup to handle more equivalences - strada only used it via
    // the `canReuseTypeNodeAnnotation` host hook and not the `canReuseTypeNode` hook, which meant locations using the later were reliant on
    // over-invalidation by the ID inference engine to not emit incorrect types.
    internal bool pseudoTypeEquivalentToType(PseudoType t, Type type_, bool isOptionalAnnotated, bool reportErrors)
    {
        // if type_ resolves to an error, we charitably assume equality, since we might be in a single-file checking mode
        if (type_ != null && ch.isErrorType(type_))
        {
            return true;
        }
        // If we can easily operate on just types, we should
        var typeFromPseudo = pseudoTypeToType(t); // note: cannot convert complex types like objects, which must be validated separately
        if (typeFromPseudo == type_)
        {
            return true;
        }
        var undefinedStripped = type_;
        if (isOptionalAnnotated)
        {
            undefinedStripped = ch.getTypeWithFacts(type_, TypeFacts.NEUndefined);
        }
        if (typeFromPseudo != null && type_ != null)
        {
            if (isOptionalAnnotated)
            {
                if (undefinedStripped == typeFromPseudo)
                {
                    return true;
                }
                if ((typeFromPseudo.flags & TypeFlags.Union) != 0 && (undefinedStripped.flags & TypeFlags.Union) != 0)
                {
                    // does union comparison in general, since the unions may not be `==` identical due to aliasing and the like
                    if (ch.compareTypesIdentical(typeFromPseudo, undefinedStripped) == Ternary.True)
                    {
                        return true;
                    }
                }
            }
            // handles freshness mismatches (e.g., fresh true vs regular true in as const)
            if (ch.getRegularTypeOfLiteralType(typeFromPseudo) == ch.getRegularTypeOfLiteralType(type_))
            {
                return true;
            }
            if ((typeFromPseudo.flags & TypeFlags.Union) != 0 && (type_.flags & TypeFlags.Union) != 0)
            {
                // handles union comparison in general, since unions may not be `==` identical due to aliasing
                if (ch.compareTypesIdentical(typeFromPseudo, type_) == Ternary.True)
                {
                    return true;
                }
            }
        }
        // otherwise, fallback to actual pseudo/type cross-comparisons
        switch (t.Kind)
        {
            case PseudoTypeKind.Inferred:
            {
                // PseudoTypeInferred with error nodes identifies specific problematic children.
                // Report fine-grained errors on them, then return false so the parent falls back
                // to checker-based serialization (avoiding issues like reusing raw JSON string
                // literal property names from the pseudochecker's AST).
                var errorNodes = t.AsPseudoTypeInferred().ErrorNodes;
                if (len(errorNodes) > 0)
                {
                    if (reportErrors)
                    {
                        foreach (var n in errorNodes)
                        {
                            ctx.tracker.ReportInferenceFallback(n);
                        }
                    }
                    return false;
                }
                if (reportErrors)
                {
                    ctx.tracker.ReportInferenceFallback(t.AsPseudoTypeInferred().Expression);
                }
                return false;
            }
            case PseudoTypeKind.ObjectLiteral:
            {
                var pt = t.AsPseudoTypeObjectLiteral();
                if (type_ == null)
                {
                    return false;
                }
                var targetProps = ch.getPropertiesOfType(undefinedStripped);
                // Count total declarations across all target prop symbols to handle getter/setter pairs,
                // which are two elements in pt.Elements but only one symbol in targetProps.
                var targetDeclCount = 0;
                foreach (var prop in targetProps ?? [])
                {
                    targetDeclCount += len(prop.Declarations());
                }
                if (len(pt.Elements) != targetDeclCount)
                {
                    return false;
                }
                foreach (var el in pt.Elements ?? [])
                {
                    Symbol targetProp = null;
                    var elemSymbol = el.Name.Parent.Symbol();
                    if (elemSymbol != null)
                    {
                        targetProp = ch.getPropertyOfType(undefinedStripped, elemSymbol.Name());
                    }
                    if (targetProp == null)
                    {
                        // Name lookup failed or returned no result; search target properties
                        // for one whose declaration name node matches the one we have
                        foreach (var prop in targetProps ?? [])
                        {
                            if (prop.ValueDeclaration() != null && prop.ValueDeclaration().Name() == el.Name)
                            {
                                targetProp = prop;
                                break;
                            }
                        }
                        if (targetProp == null)
                        {
                            if (reportErrors)
                            {
                                ctx.tracker.ReportInferenceFallback(el.Name.Parent);
                            }
                            return false;
                        }
                    }
                    var targetIsOptional = (targetProp.Flags() & SymbolFlags.Optional) != 0;
                    if (el.Optional != targetIsOptional)
                    {
                        if (reportErrors)
                        {
                            ctx.tracker.ReportInferenceFallback(el.Name.Parent);
                        }
                        return false;
                    }
                    var propType = ch.getTypeOfSymbol(targetProp);
                    propType = ch.removeMissingType(propType, targetIsOptional);
                    switch (el.Kind)
                    {
                        case PseudoObjectElementKind.PropertyAssignment:
                        {
                            var d = el.AsPseudoPropertyAssignment();
                            if (!pseudoTypeEquivalentToType(d.Type, propType, el.Optional, false))
                            {
                                if (reportErrors)
                                {
                                    if (d.Type.Kind == PseudoTypeKind.Inferred && len(d.Type.AsPseudoTypeInferred().ErrorNodes) > 0)
                                    {
                                        // Re-report the fine-grained error nodes; the recursive call used reportErrors=false
                                        foreach (var n in d.Type.AsPseudoTypeInferred().ErrorNodes)
                                        {
                                            ctx.tracker.ReportInferenceFallback(n);
                                        }
                                    }
                                    else if (!isStructuralPseudoType(d.Type))
                                    {
                                        ctx.tracker.ReportInferenceFallback(el.Name.Parent);
                                    }
                                }
                                return false;
                            }
                            break;
                        }
                        case PseudoObjectElementKind.Method:
                        {
                            var d = el.AsPseudoObjectMethod();
                            var targetSig = ch.getSingleCallSignature(propType);
                            if (targetSig == null)
                            {
                                // Target property type doesn't have a single call signature; can't validate
                                continue;
                            }
                            var paramEq = pseudoParametersEquivalentToParameters(d.Parameters, targetSig, reportErrors, el.Name.Parent);
                            if (!paramEq)
                            {
                                return false;
                            }
                            var targetPredicate = ch.getTypePredicateOfSignature(targetSig);
                            if (targetPredicate != null)
                            {
                                if (!pseudoReturnTypeMatchesPredicate(d.ReturnType, targetPredicate))
                                {
                                    if (reportErrors)
                                    {
                                        ctx.tracker.ReportInferenceFallback(el.Name.Parent);
                                    }
                                    return false;
                                }
                            }
                            else if (!pseudoTypeEquivalentToType(d.ReturnType, ch.getReturnTypeOfSignature(targetSig), false, false))
                            {
                                if (reportErrors)
                                {
                                    ctx.tracker.ReportInferenceFallback(el.Name.Parent);
                                }
                                return false;
                            }
                            break;
                        }
                        case PseudoObjectElementKind.GetAccessor:
                        {
                            var d = el.AsPseudoGetAccessor();
                            if (!pseudoTypeEquivalentToType(d.Type, propType, false, false))
                            {
                                if (reportErrors)
                                {
                                    ctx.tracker.ReportInferenceFallback(el.Name.Parent);
                                }
                                return false;
                            }
                            break;
                        }
                        case PseudoObjectElementKind.SetAccessor:
                        {
                            var d = el.AsPseudoSetAccessor();
                            var writeType = ch.getWriteTypeOfSymbol(targetProp);
                            if (!pseudoTypeEquivalentToType(d.Parameter.Type, writeType, false, false))
                            {
                                if (reportErrors)
                                {
                                    ctx.tracker.ReportInferenceFallback(el.Name.Parent);
                                }
                                return false;
                            }
                            break;
                        }
                    }
                }
                return true;
            }
            case PseudoTypeKind.Tuple:
            {
                var pt = t.AsPseudoTypeTuple();
                if (undefinedStripped == null || !isTupleType(undefinedStripped))
                {
                    return false;
                }
                var tupleTarget = undefinedStripped.TargetTupleType();
                // Pseudo-tuples come from `as const` array literals, so they only ever have required elements.
                // If the target tuple has optional, rest, or variadic elements, the structures can't match.
                if ((tupleTarget.combinedFlags & ElementFlags.NonRequired) != 0)
                {
                    return false;
                }
                var elementTypes = ch.getTypeArguments(undefinedStripped);
                if (len(pt.Elements) != len(elementTypes))
                {
                    return false;
                }
                for (var i = 0; i < pt.Elements.Length; i++)
                {
                    if (!pseudoTypeEquivalentToType(pt.Elements[i], elementTypes[i], false, reportErrors))
                    {
                        return false;
                    }
                }
                return true;
            }
            case PseudoTypeKind.SingleCallSignature:
            {
                var targetSig = ch.getSingleCallSignature(undefinedStripped);
                if (targetSig == null)
                {
                    return false;
                }
                var pt = t.AsPseudoTypeSingleCallSignature();
                if (len(targetSig.TypeParameters()) != len(pt.TypeParameters))
                {
                    if (reportErrors)
                    {
                        ctx.tracker.ReportInferenceFallback(pt.Signature);
                    }
                    return false;
                }
                var paramEq = pseudoParametersEquivalentToParameters(pt.Parameters, targetSig, reportErrors, pt.Signature);
                if (!paramEq)
                {
                    return false;
                }
                var targetPredicate = ch.getTypePredicateOfSignature(targetSig);
                if (targetPredicate != null)
                {
                    if (!pseudoReturnTypeMatchesPredicate(pt.ReturnType, targetPredicate))
                    {
                        if (reportErrors)
                        {
                            ctx.tracker.ReportInferenceFallback(pt.Signature);
                        }
                        return false;
                    }
                }
                else if (!pseudoTypeEquivalentToType(pt.ReturnType, ch.getReturnTypeOfSignature(targetSig), false, reportErrors))
                {
                    // error reported within the return type
                    return false;
                }
                return true;
            }
            case PseudoTypeKind.NoResult:
                if (reportErrors)
                {
                    ctx.tracker.ReportInferenceFallback(t.AsPseudoTypeNoResult().Declaration);
                }
                return false;
            default:
                return false;
        }
    }

    internal bool pseudoParametersEquivalentToParameters(PseudoParameter[] @params, Signature targetSig, bool reportErrors, Node nonParamErrorLocation)
    {
        var start = 0;
        if (targetSig.ThisParameter() != null && len(@params) == 0)
        {
            if (reportErrors)
            {
                ctx.tracker.ReportInferenceFallback(nonParamErrorLocation); // missing `this` param
            }
            return false;
        }
        else if (targetSig.ThisParameter() != null && AstUtil.IsThisIdentifier(@params[0].Name))
        {
            var targetParam = targetSig.ThisParameter();
            var paramType = ch.getTypeOfParameter(targetParam);
            if (!pseudoTypeEquivalentToType(@params[0].Type, paramType, @params[0].Optional, false))
            {
                if (reportErrors)
                {
                    ctx.tracker.ReportInferenceFallback(@params[0].Name.Parent);
                }
                return false;
            }
            start = 1; // Go: params = params[1:]
        }
        else if (targetSig.ThisParameter() != null)
        {
            if (reportErrors)
            {
                ctx.tracker.ReportInferenceFallback(nonParamErrorLocation);
            }
            return false;
        }
        if (len(targetSig.parameters) != len(@params) - start)
        {
            if (reportErrors)
            {
                ctx.tracker.ReportInferenceFallback(nonParamErrorLocation);
            }
            return false; // TODO: spread tuple params may mess with this check
        }
        for (var i = 0; i < len(@params) - start; i++)
        {
            var p = @params[start + i];
            var targetParam = targetSig.parameters[i];
            if (p.Optional != ch.isOptionalParameter(targetParam.ValueDeclaration()))
            {
                if (reportErrors)
                {
                    ctx.tracker.ReportInferenceFallback(p.Name.Parent);
                }
                return false;
            }
            var paramType = ch.getTypeOfParameter(targetParam);
            if (!pseudoTypeEquivalentToType(p.Type, paramType, p.Optional, false))
            {
                if (reportErrors)
                {
                    ctx.tracker.ReportInferenceFallback(p.Name.Parent);
                }
                return false;
            }
        }
        return true;
    }
}

public static partial class CheckerUtil
{
    internal static bool isStructuralPseudoType(PseudoType t)
    {
        switch (t.Kind)
        {
            case PseudoTypeKind.ObjectLiteral:
            case PseudoTypeKind.Tuple:
            case PseudoTypeKind.SingleCallSignature:
                return true;
            case PseudoTypeKind.MaybeConstLocation:
                var d = t.AsPseudoTypeMaybeConstLocation();
                return isStructuralPseudoType(d.ConstType) || isStructuralPseudoType(d.RegularType);
        }
        return false;
    }
}

public sealed partial class NodeBuilderImpl
{
    // pseudoReturnTypeMatchesPredicate checks if a pseudo return type (which should be a Direct type
    // wrapping a TypePredicate) matches the given type predicate from the checker.
    internal bool pseudoReturnTypeMatchesPredicate(PseudoType rt, TypePredicate predicate)
    {
        if (rt.Kind != PseudoTypeKind.Direct)
        {
            return false;
        }
        var node = rt.AsPseudoTypeDirect().TypeNode;
        if (!AstUtil.IsTypePredicateNode(node))
        {
            return false;
        }
        var tp = node.AsTypePredicateNode();
        // Check asserts modifier matches
        var isAsserts = tp.AssertsModifier != null;
        var predicateIsAsserts = predicate.kind == TypePredicateKind.AssertsThis || predicate.kind == TypePredicateKind.AssertsIdentifier;
        if (isAsserts != predicateIsAsserts)
        {
            return false;
        }
        // Check this vs identifier matches
        var isThis = AstUtil.IsThisTypeNode(tp.ParameterName);
        var predicateIsThis = predicate.kind == TypePredicateKind.This || predicate.kind == TypePredicateKind.AssertsThis;
        if (isThis != predicateIsThis)
        {
            return false;
        }
        // For identifier predicates, check parameter name matches
        if (!isThis)
        {
            if (tp.ParameterName.Text() != predicate.parameterName)
            {
                return false;
            }
        }
        // Check the narrowed type, if any
        if (predicate.t != null)
        {
            if (tp.Type == null)
            {
                return false;
            }
            var predicateTypeFromNode = ch.getTypeFromTypeNode(tp.Type);
            if (predicateTypeFromNode != predicate.t)
            {
                if (ch.compareTypesIdentical(predicateTypeFromNode, predicate.t) != Ternary.True)
                {
                    return false;
                }
            }
        }
        else if (tp.Type != null)
        {
            return false;
        }
        return true;
    }

    internal Type pseudoTypeToType(PseudoType t)
    {
        // !!! TODO: only literal types currently mapped because this is only used to determine if literal contextual typing need apply to the pseudotype
        // If this is used more broadly, the implementation needs to be filled out more to handle the structural pseudotypes - signatures, objects, tuples, etc
        Debug.Assert(t != null, "Attempted to realize nil pseudotype");
        switch (t.Kind)
        {
            case PseudoTypeKind.Direct:
                return ch.getTypeFromTypeNode(t.AsPseudoTypeDirect().TypeNode);
            case PseudoTypeKind.Inferred:
            {
                var node = t.AsPseudoTypeInferred().Expression;
                if (t.AsPseudoTypeInferred().IsSignatureReturn)
                {
                    return ch.getReturnTypeOfSignature(ch.getSignatureFromDeclaration(node));
                }
                var ty = ch.getWidenedType(ch.getRegularTypeOfExpression(node));
                return ty;
            }
            case PseudoTypeKind.NoResult:
                return null; // TODO: extract type selection logic from `serializeTypeForDeclaration`, not needed for current usecases but needed if completeness becomes required
            case PseudoTypeKind.MaybeConstLocation:
            {
                var d = t.AsPseudoTypeMaybeConstLocation();
                if (ch.isConstContext(d.Node))
                {
                    return pseudoTypeToType(d.ConstType);
                }
                return pseudoTypeToType(d.RegularType);
            }
            case PseudoTypeKind.Union:
            {
                var res = new List<Type>();
                var hasElidedType = false;
                var members = t.AsPseudoTypeUnion().Types;
                foreach (var m in members ?? [])
                {
                    if (!ch.strictNullChecks)
                    {
                        if (m.Kind == PseudoTypeKind.Undefined || m.Kind == PseudoTypeKind.Null)
                        {
                            hasElidedType = true;
                            continue;
                        }
                    }
                    var mt = pseudoTypeToType(m);
                    if (mt == null)
                    {
                        return null; // propagate failure
                    }
                    res.Add(mt);
                }
                if (res.Count == 1)
                {
                    return res[0];
                }
                if (res.Count == 0)
                {
                    if (hasElidedType)
                    {
                        return ch.anyType;
                    }
                    return ch.neverType;
                }
                return ch.getUnionType(res.ToArray());
            }
            case PseudoTypeKind.Undefined:
                return ch.undefinedWideningType;
            case PseudoTypeKind.Null:
                return ch.nullWideningType;
            case PseudoTypeKind.Any:
                return ch.anyType;
            case PseudoTypeKind.String:
                return ch.stringType;
            case PseudoTypeKind.Number:
                return ch.numberType;
            case PseudoTypeKind.BigInt:
                return ch.bigintType;
            case PseudoTypeKind.Boolean:
                return ch.booleanType;
            case PseudoTypeKind.False:
                return ch.falseType;
            case PseudoTypeKind.True:
                return ch.trueType;
            case PseudoTypeKind.StringLiteral:
            case PseudoTypeKind.NumericLiteral:
            case PseudoTypeKind.BigIntLiteral:
            {
                var source = t.AsPseudoTypeLiteral().Node;
                return ch.getRegularTypeOfExpression(source); // big shortcut, uses cached expression types where possible
            }
            case PseudoTypeKind.ObjectLiteral:
            case PseudoTypeKind.SingleCallSignature:
            case PseudoTypeKind.Tuple:
                return null; // no simple mapping to a type, since these are structural types
            default:
                Debug.Fail("Unhandled pseudochecker.PseudoTypeKind in pseudoTypeToType");
                return null;
        }
    }
}

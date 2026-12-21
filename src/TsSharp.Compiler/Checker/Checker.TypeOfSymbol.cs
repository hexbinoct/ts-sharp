// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 17449-17902 and 18189-19604: base constructor
// types, constraints, declared types of classes and interfaces, types of symbols, widening)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Type getBaseTypeVariableOfClass(Symbol symbol)
    {
        var baseConstructorType = getBaseConstructorTypeOfClass(getDeclaredTypeOfClassOrInterface(symbol));
        if ((baseConstructorType.flags & TypeFlags.TypeVariable) != 0)
        {
            return baseConstructorType;
        }
        if ((baseConstructorType.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Find<Type>(baseConstructorType.Types(), t => (t.flags & TypeFlags.TypeVariable) != 0);
        }
        return null;
    }

    /**
     * The base constructor of a class can resolve to
     * * undefinedType if the class has no extends clause,
     * * errorType if an error occurred during resolution of the extends expression,
     * * nullType if the extends expression is the null value,
     * * anyType if the extends expression has type any, or
     * * an object type with at least one construct signature.
     */
    internal Type getBaseConstructorTypeOfClass(Type t)
    {
        var data = t.AsInterfaceType();
        if (data.resolvedBaseConstructorType != null)
        {
            return data.resolvedBaseConstructorType;
        }
        var baseTypeNode = getBaseTypeNodeOfClass(t);
        if (baseTypeNode == null)
        {
            data.resolvedBaseConstructorType = undefinedType;
            return data.resolvedBaseConstructorType;
        }
        if (!pushTypeResolution(t, TypeSystemPropertyName.ResolvedBaseConstructorType))
        {
            return errorType;
        }
        var baseConstructorType = checkExpression(baseTypeNode.Expression());
        if ((baseConstructorType.flags & (TypeFlags.Object | TypeFlags.Intersection)) != 0)
        {
            // Resolving the members of a class requires us to resolve the base class of that class.
            // We force resolution here such that we catch circularities now.
            resolveStructuredTypeMembers(baseConstructorType);
        }
        if (!popTypeResolution())
        {
            error(t.symbol.ValueDeclaration(), Diagnostics.X_0_is_referenced_directly_or_indirectly_in_its_own_base_expression, symbolToString(t.symbol));
            if (data.resolvedBaseConstructorType == null)
            {
                data.resolvedBaseConstructorType = errorType;
            }
            return data.resolvedBaseConstructorType;
        }
        if ((baseConstructorType.flags & TypeFlags.Any) == 0 && baseConstructorType != nullWideningType && !isConstructorType(baseConstructorType))
        {
            var err = error(baseTypeNode.Expression(), Diagnostics.Type_0_is_not_a_constructor_function_type, TypeToString(baseConstructorType));
            if ((baseConstructorType.flags & TypeFlags.TypeParameter) != 0)
            {
                var constraint = getConstraintFromTypeParameter(baseConstructorType);
                Type ctorReturn = unknownType;
                if (constraint != null)
                {
                    var ctorSigs = getSignaturesOfType(constraint, SignatureKind.Construct);
                    if (len(ctorSigs) != 0)
                    {
                        ctorReturn = getReturnTypeOfSignature(ctorSigs[0]);
                    }
                }
                if (baseConstructorType.symbol.Declarations() != null)
                {
                    err.AddRelatedInfo(createDiagnosticForNode(baseConstructorType.symbol.Declarations()[0], Diagnostics.Did_you_mean_for_0_to_be_constrained_to_type_new_args_Colon_any_1, symbolToString(baseConstructorType.symbol), TypeToString(ctorReturn)));
                }
            }
            if (data.resolvedBaseConstructorType == null)
            {
                data.resolvedBaseConstructorType = errorType;
            }
            return data.resolvedBaseConstructorType;
        }
        if (data.resolvedBaseConstructorType == null)
        {
            data.resolvedBaseConstructorType = baseConstructorType;
        }
        return data.resolvedBaseConstructorType;
    }

    internal bool isFunctionType(Type t) =>
        (t.flags & TypeFlags.Object) != 0 && len(getSignaturesOfType(t, SignatureKind.Call)) > 0;

    internal bool isConstructorType(Type t)
    {
        if (len(getSignaturesOfType(t, SignatureKind.Construct)) > 0)
        {
            return true;
        }
        if ((t.flags & TypeFlags.TypeVariable) != 0)
        {
            var constraint = getBaseConstraintOfType(t);
            return constraint != null && isMixinConstructorType(constraint);
        }
        return false;
    }

    // A type is a mixin constructor if it has a single construct signature taking no type parameters and a single
    // rest parameter of type any[].
    internal bool isMixinConstructorType(Type t)
    {
        var signatures = getSignaturesOfType(t, SignatureKind.Construct);
        if (len(signatures) == 1)
        {
            var s = signatures[0];
            if (len(s.TypeParameters()) == 0 && len(s.parameters) == 1 && signatureHasRestParameter(s))
            {
                var paramType = getTypeOfParameter(s.parameters[0]);
                return IsTypeAny(paramType) || getElementTypeOfArrayType(paramType) == anyType;
            }
        }
        return false;
    }
}

public static partial class CheckerUtil
{
    internal static bool signatureHasRestParameter(Signature sig) => (sig.flags & SignatureFlags.HasRestParameter) != 0;
}

public sealed partial class Checker
{
    internal Type getTypeOfParameter(Symbol symbol)
    {
        var declaration = symbol.ValueDeclaration();
        return addOptionalityEx(getTypeOfSymbol(symbol), false, declaration != null && (declaration.Initializer() != null || isOptionalDeclaration(declaration)));
    }

    internal Type getConstraintOfType(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0)
        {
            return getConstraintOfTypeParameter(t);
        }
        if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            return getConstraintOfIndexedAccess(t);
        }
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            return getConstraintOfConditionalType(t);
        }
        return getBaseConstraintOfType(t);
    }

    internal Type getConstraintOfTypeParameter(Type typeParameter)
    {
        if (hasNonCircularBaseConstraint(typeParameter))
        {
            return getConstraintFromTypeParameter(typeParameter);
        }
        return null;
    }

    internal bool hasNonCircularBaseConstraint(Type t) => getResolvedBaseConstraint(t, null) != circularConstraintType;

    // This is a worker function. Use getConstraintOfTypeParameter which guards against circular constraints
    internal Type getConstraintFromTypeParameter(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) == 0)
        {
            return null;
        }

        var tp = t.AsTypeParameter();
        if (tp.constraint == null)
        {
            Type constraint;
            if (tp.target != null)
            {
                constraint = instantiateType(getConstraintOfTypeParameter(tp.target), tp.mapper);
            }
            else
            {
                var constraintDeclaration = getConstraintDeclaration(t);
                if (constraintDeclaration != null)
                {
                    constraint = getTypeFromTypeNode(constraintDeclaration);
                    if ((constraint.flags & TypeFlags.Any) != 0 && !isErrorType(constraint))
                    {
                        // use stringNumberSymbolType as the base constraint for mapped type key constraints (unknown isn;t assignable to that, but `any` was),
                        // use unknown otherwise
                        if (AstUtil.IsMappedTypeNode(constraintDeclaration.Parent.Parent))
                        {
                            constraint = stringNumberSymbolType;
                        }
                        else
                        {
                            constraint = unknownType;
                        }
                    }
                }
                else
                {
                    constraint = getInferredTypeParameterConstraint(t, false);
                }
            }
            if (constraint == null)
            {
                constraint = noConstraintType;
            }
            tp.constraint = constraint;
        }
        if (tp.constraint != noConstraintType)
        {
            return tp.constraint;
        }
        return null;
    }

    internal Type getConstraintOrUnknownFromTypeParameter(Type t)
    {
        var result = getConstraintFromTypeParameter(t);
        return CoreUtil.IfElse(result != null, result, unknownType);
    }

    internal Type getInferredTypeParameterConstraint(Type t, bool omitTypeReferences)
    {
        List<Type> inferences = null;
        if (t.symbol != null && len(t.symbol.Declarations()) != 0)
        {
            foreach (var declaration in t.symbol.Declarations())
            {
                if (AstUtil.IsInferTypeNode(declaration.Parent))
                {
                    // When an 'infer T' declaration is immediately contained in a type reference node
                    // (such as 'Foo<infer T>'), T's constraint is inferred from the constraint of the
                    // corresponding type parameter in 'Foo'. When multiple 'infer T' declarations are
                    // present, we form an intersection of the inferred constraint types.
                    var child = declaration.Parent;
                    var parent = child.Parent;
                    while (parent != null && AstUtil.IsParenthesizedTypeNode(parent))
                    {
                        child = parent;
                        parent = child.Parent;
                    }
                    if (AstUtil.IsTypeReferenceNode(parent) && !omitTypeReferences)
                    {
                        var typeParameters = getTypeParametersForTypeReferenceOrImport(parent);
                        if (typeParameters != null)
                        {
                            var index = CoreUtil.Index<Node>(parent.TypeArguments(), child);
                            if (index >= 0 && index < len(typeParameters))
                            {
                                var declaredConstraint = getConstraintOfTypeParameter(typeParameters[index]);
                                if (declaredConstraint != null)
                                {
                                    // Type parameter constraints can reference other type parameters so
                                    // constraints need to be instantiated. If instantiation produces the
                                    // type parameter itself, we discard that inference. For example, in
                                    //   type Foo<T extends string, U extends T> = [T, U];
                                    //   type Bar<T> = T extends Foo<infer X, infer X> ? Foo<X, X> : T;
                                    // the instantiated constraint for U is X, so we discard that inference.
                                    var p = parent;
                                    var mapper = newDeferredTypeMapper(typeParameters, CoreUtil.MapIndex<Type, Func<Type>>(typeParameters, (_, index) =>
                                        () => getEffectiveTypeArgumentAtIndex(p, typeParameters, index)));
                                    var constraint = instantiateType(declaredConstraint, mapper);
                                    if (constraint != t)
                                    {
                                        (inferences ??= new()).Add(constraint);
                                    }
                                }
                            }
                        }
                    }
                    else if (AstUtil.IsParameterDeclaration(parent) && parent.AsParameterDeclaration().DotDotDotToken != null ||
                        AstUtil.IsRestTypeNode(parent) ||
                        AstUtil.IsNamedTupleMember(parent) && parent.AsNamedTupleMember().DotDotDotToken != null)
                    {
                        (inferences ??= new()).Add(createArrayType(unknownType));
                    }
                    else if (AstUtil.IsTemplateLiteralTypeSpan(parent))
                    {
                        (inferences ??= new()).Add(stringType);
                    }
                    else if (AstUtil.IsTypeParameterDeclaration(parent) && AstUtil.IsMappedTypeNode(parent.Parent))
                    {
                        (inferences ??= new()).Add(stringNumberSymbolType);
                    }
                    else if (AstUtil.IsMappedTypeNode(parent) && parent.Type() != null &&
                        AstUtil.SkipParentheses(parent.Type()) == declaration.Parent &&
                        AstUtil.IsConditionalTypeNode(parent.Parent) &&
                        parent.Parent.AsConditionalTypeNode().ExtendsType == parent &&
                        AstUtil.IsMappedTypeNode(parent.Parent.AsConditionalTypeNode().CheckType) &&
                        parent.Parent.AsConditionalTypeNode().CheckType.Type() != null)
                    {
                        var checkMappedType = parent.Parent.AsConditionalTypeNode().CheckType;
                        var nodeType = getTypeFromTypeNode(checkMappedType.Type());
                        var checkMappedTypeParameter = checkMappedType.AsMappedTypeNode().TypeParameter;
                        var mapper = newSimpleTypeMapper(getDeclaredTypeOfTypeParameter(getSymbolOfDeclaration(checkMappedTypeParameter)),
                            CoreUtil.IfElse(checkMappedTypeParameter.AsTypeParameterDeclaration().Constraint != null,
                                getTypeFromTypeNode(checkMappedTypeParameter.AsTypeParameterDeclaration().Constraint),
                                stringNumberSymbolType));
                        (inferences ??= new()).Add(instantiateType(nodeType, mapper));
                    }
                }
            }
        }
        if (len(inferences) != 0)
        {
            return getIntersectionType(inferences.ToArray());
        }
        return null;
    }

    internal Type[] getTypeParametersForTypeReferenceOrImport(Node node)
    {
        var t = getTypeFromTypeNode(node);
        if (!isErrorType(t))
        {
            var symbol = getResolvedSymbolOrNil(node);
            if (symbol != null)
            {
                return getTypeParametersForTypeAndSymbol(t, symbol);
            }
        }
        return null;
    }

    internal Type[] getTypeParametersForTypeAndSymbol(Type t, Symbol symbol)
    {
        if (!isErrorType(t))
        {
            if ((symbol.Flags() & SymbolFlags.TypeAlias) != 0)
            {
                var typeParameters = typeAliasLinks.Get(symbol).typeParameters;
                if (len(typeParameters) != 0)
                {
                    return typeParameters;
                }
            }
            if ((t.objectFlags & ObjectFlags.Reference) != 0)
            {
                return t.Target().AsInterfaceType().LocalTypeParameters();
            }
        }
        return null;
    }

    internal Type getEffectiveTypeArgumentAtIndex(Node node, Type[] typeParameters, int index)
    {
        var typeArguments = node.TypeArguments();
        if (index < len(typeArguments))
        {
            return getTypeFromTypeNode(typeArguments[index]);
        }
        return getEffectiveTypeArguments(node, typeParameters)[index];
    }

    internal Type getConstraintOfIndexedAccess(Type t)
    {
        if (hasNonCircularBaseConstraint(t))
        {
            return getConstraintFromIndexedAccess(t);
        }
        return null;
    }

    internal Type getConstraintFromIndexedAccess(Type t)
    {
        var d = t.AsIndexedAccessType();
        if (d.resolvedConstraint == null)
        {
            // The constraint is cached because it can be expensive to compute (e.g. when the index type is constrained
            // to a large union) and type relations may request it many times, such as once per constituent of a target union.
            d.resolvedConstraint = CoreUtil.OrElse(computeConstraintFromIndexedAccess(t), noConstraintType);
        }
        if (d.resolvedConstraint != noConstraintType)
        {
            return d.resolvedConstraint;
        }
        return null;
    }

    internal Type computeConstraintFromIndexedAccess(Type t)
    {
        var d = t.AsIndexedAccessType();
        if (isMappedTypeGenericIndexedAccess(t))
        {
            // For indexed access types of the form { [P in K]: E }[X], where K is non-generic and X is generic,
            // we substitute an instantiation of E where P is replaced with X.
            return substituteIndexedMappedType(d.objectType, d.indexType);
        }
        var indexConstraint = getSimplifiedTypeOrConstraint(d.indexType);
        if (indexConstraint != null && indexConstraint != d.indexType)
        {
            var indexedAccess = getIndexedAccessTypeOrUndefined(d.objectType, indexConstraint, d.accessFlags, null, null);
            if (indexedAccess != null)
            {
                return indexedAccess;
            }
        }
        var objectConstraint = getSimplifiedTypeOrConstraint(d.objectType);
        if (objectConstraint != null && objectConstraint != d.objectType)
        {
            return getIndexedAccessTypeOrUndefined(objectConstraint, d.indexType, d.accessFlags, null, null);
        }
        return null;
    }

    internal Type getConstraintOfConditionalType(Type t)
    {
        if (hasNonCircularBaseConstraint(t))
        {
            return getConstraintFromConditionalType(t);
        }
        return null;
    }

    internal Type getConstraintFromConditionalType(Type t)
    {
        var constraint = getConstraintOfDistributiveConditionalType(t);
        if (constraint != null)
        {
            return constraint;
        }
        return getDefaultConstraintOfConditionalType(t);
    }

    internal Type getDefaultConstraintOfConditionalType(Type t)
    {
        var d = t.AsConditionalType();
        if (d.resolvedDefaultConstraint == null)
        {
            // An `any` branch of a conditional type would normally be viral - specifically, without special handling here,
            // a conditional type with a single branch of type `any` would be assignable to anything, since it's constraint would simplify to
            // just `any`. This result is _usually_ unwanted - so instead here we elide an `any` branch from the constraint type,
            // in effect treating `any` like `never` rather than `unknown` in this location.
            var trueConstraint = getInferredTrueTypeFromConditionalType(t);
            var falseConstraint = getFalseTypeFromConditionalType(t);
            if (IsTypeAny(trueConstraint))
            {
                d.resolvedDefaultConstraint = falseConstraint;
            }
            else if (IsTypeAny(falseConstraint))
            {
                d.resolvedDefaultConstraint = trueConstraint;
            }
            else
            {
                d.resolvedDefaultConstraint = getUnionType([trueConstraint, falseConstraint]);
            }
        }
        return d.resolvedDefaultConstraint;
    }

    internal Type getConstraintOfDistributiveConditionalType(Type t)
    {
        var d = t.AsConditionalType();
        if (d.resolvedConstraintOfDistributive == null)
        {
            // Check if we have a conditional type of the form 'T extends U ? X : Y', where T is a constrained
            // type parameter. If so, create an instantiation of the conditional type where T is replaced
            // with its constraint. We do this because if the constraint is a union type it will be distributed
            // over the conditional type and possibly reduced. For example, 'T extends undefined ? never : T'
            // removes 'undefined' from T.
            // We skip returning a distributive constraint for a restrictive instantiation of a conditional type
            // as the constraint for all type params (check type included) have been replace with `unknown`, which
            // is going to produce even more false positive/negative results than the distribute constraint already does.
            // Please note: the distributive constraint is a kludge for emulating what a negated type could to do filter
            // a union - once negated types exist and are applied to the conditional false branch, this "constraint"
            // likely doesn't need to exist.
            if (d.root.isDistributive && cachedTypes.GetValueOrDefault(new CachedTypeKey { kind = CachedTypeKind.RestrictiveInstantiation, typeId = t.id }) != t)
            {
                var constraint = getSimplifiedType(d.checkType, false /*writing*/);
                if (constraint == d.checkType)
                {
                    constraint = getConstraintOfType(constraint);
                }
                if (constraint != null && constraint != d.checkType)
                {
                    var instantiated = getConditionalTypeInstantiation(t, prependTypeMapping(d.root.checkType, constraint, d.mapper), true /*forConstraint*/, null);
                    if ((instantiated.flags & TypeFlags.Never) == 0)
                    {
                        d.resolvedConstraintOfDistributive = instantiated;
                        return instantiated;
                    }
                }
            }
            d.resolvedConstraintOfDistributive = noConstraintType;
        }
        if (d.resolvedConstraintOfDistributive != noConstraintType)
        {
            return d.resolvedConstraintOfDistributive;
        }
        return null;
    }

    internal Type getDeclaredTypeOfClassOrInterface(Symbol symbol)
    {
        var links = declaredTypeLinks.Get(symbol);
        if (links.declaredType == null)
        {
            var kind = CoreUtil.IfElse((symbol.Flags() & SymbolFlags.Class) != 0, ObjectFlags.Class, ObjectFlags.Interface);
            var t = newObjectType(kind, symbol);
            links.declaredType = t;
            var outerTypeParameters = getOuterTypeParametersOfClassOrInterface(symbol);
            var typeParameters = appendLocalTypeParametersOfClassOrInterfaceOrTypeAlias(outerTypeParameters, symbol);
            // A class or interface is generic if it has type parameters or a "this" type. We always give classes a "this" type
            // because it is not feasible to analyze all members to determine if the "this" type escapes the class (in particular,
            // property types inferred from initializers and method return types inferred from return statements are very hard
            // to exhaustively analyze). We give interfaces a "this" type if we can't definitely determine that they are free of
            // "this" references.
            if (typeParameters != null || kind == ObjectFlags.Class || !isThislessInterface(symbol))
            {
                t.objectFlags |= ObjectFlags.Reference;
                var d = t.AsInterfaceType();
                d.thisType = newTypeParameter(symbol);
                d.thisType.AsTypeParameter().isThisType = true;
                d.thisType.AsTypeParameter().constraint = t;
                d.allTypeParameters = [.. typeParameters ?? [], d.thisType];
                d.outerTypeParameterCount = len(outerTypeParameters);
                d.resolvedTypeArguments = d.TypeParameters();
                d.instantiations = new();
                d.instantiations[getTypeListKey(d.resolvedTypeArguments)] = t;
                d.target = t;
            }
        }
        return links.declaredType;
    }

    /**
     * Returns true if the interface given by the symbol is free of "this" references.
     *
     * Specifically, the result is true if the interface itself contains no references
     * to "this" in its body, if all base types are interfaces,
     * and if none of the base interfaces have a "this" type.
     */
    internal bool isThislessInterface(Symbol symbol)
    {
        foreach (var declaration in symbol.Declarations())
        {
            if (AstUtil.IsInterfaceDeclaration(declaration))
            {
                if ((declaration.Flags & NodeFlags.ContainsThis) != 0)
                {
                    return false;
                }
                var baseTypeNodes = AstUtil.GetExtendsHeritageClauseElements(declaration);
                foreach (var node in baseTypeNodes)
                {
                    var name = AstUtil.GetHeritageClauseElementName(node);
                    if (AstUtil.IsEntityName(name) || AstUtil.IsEntityNameExpression(name))
                    {
                        var baseSymbol = resolveEntityName(name, SymbolFlags.Type, true /*ignoreErrors*/, false, null);
                        if (baseSymbol == null || (baseSymbol.Flags() & SymbolFlags.Interface) == 0 || getDeclaredTypeOfClassOrInterface(baseSymbol).AsInterfaceType().thisType != null)
                        {
                            return false;
                        }
                    }
                }
            }
        }
        return true;
    }
}

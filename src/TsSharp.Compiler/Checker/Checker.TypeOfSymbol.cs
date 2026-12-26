// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 17449-17902 and 18189-19604: base constructor
// types, constraints, declared types of classes and interfaces, types of symbols, widening)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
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
            ReplacedTypes.Set(ref tp.constraint, constraint);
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
            foreach (var declaration in t.symbol.Declarations() ?? [])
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
            return getIntersectionType(asSpan(inferences));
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
        ref var links = ref declaredTypeLinks.Get(symbol);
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
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            if (AstUtil.IsInterfaceDeclaration(declaration))
            {
                if ((declaration.Flags & NodeFlags.ContainsThis) != 0)
                {
                    return false;
                }
                var baseTypeNodes = AstUtil.GetExtendsHeritageClauseElements(declaration);
                foreach (var node in baseTypeNodes ?? [])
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

public static partial class CheckerUtil
{
    internal static bool isTypeReferenceWithGenericArguments(Type t) =>
        isNonDeferredTypeReference(t) && CoreUtil.Some<Type>(t.checker.getTypeArguments(t), t =>
            (t.flags & TypeFlags.TypeParameter) != 0 || isTypeReferenceWithGenericArguments(t));

    internal static bool isNonDeferredTypeReference(Type t) =>
        (t.objectFlags & ObjectFlags.Reference) != 0 && t.AsTypeReference().node == null;

    // Return true if type parameter originates in an unconstrained declaration in a type parameter list
    internal static bool isUnconstrainedTypeParameter(Type tp)
    {
        var target = tp.Target();
        if (target == null)
        {
            target = tp;
        }
        if (target.symbol == null)
        {
            return false;
        }
        foreach (var d in target.symbol.Declarations() ?? [])
        {
            if (AstUtil.IsTypeParameterDeclaration(d) && (d.AsTypeParameterDeclaration().Constraint != null || AstUtil.IsMappedTypeNode(d.Parent) || AstUtil.IsInferTypeNode(d.Parent)))
            {
                return false;
            }
        }
        return true;
    }
}

public sealed partial class Checker
{
    internal bool isNullOrUndefined(Node node)
    {
        var expr = AstUtil.SkipParentheses(node);
        switch (expr.Kind)
        {
            case Kind.NullKeyword:
                return true;
            case Kind.Identifier:
                return getResolvedSymbol(expr) == undefinedSymbol;
        }
        return false;
    }

    internal Type checkRightHandSideOfForOf(Node statement)
    {
        var use = CoreUtil.IfElse(statement.AsForInOrOfStatement().AwaitModifier != null, IterationUse.ForAwaitOf, IterationUse.ForOf);
        return checkIteratedTypeOrElementType(use, checkNonNullExpression(statement.Expression()), undefinedType, statement.Expression());
    }

    // Return the inferred type for a binding element
    internal Type getTypeForBindingElement(Node declaration)
    {
        var checkMode = CoreUtil.IfElse(hasDotDotDotToken(declaration), CheckMode.RestBindingElement, CheckMode.Normal);
        var parentType = getTypeForBindingElementParent(declaration.Parent.Parent, checkMode);
        if (parentType != null)
        {
            return getBindingElementTypeFromParentType(declaration, parentType, false /*noTupleBoundsCheck*/);
        }
        return null;
    }

    // Return the type of a binding element parent. We check SymbolLinks first to see if a type has been
    // assigned by contextual typing.
    internal Type getTypeForBindingElementParent(Node node, CheckMode checkMode)
    {
        if (checkMode == CheckMode.Normal)
        {
            // We can use a cached resolved type if no optionality was included in that type.
            var symbol = getSymbolOfDeclaration(node);
            if (symbol != null)
            {
                var resolvedType = valueSymbolLinks.Get(symbol).resolvedType;
                if (resolvedType != null && !(strictNullChecks && isOptionalDeclaration(node)))
                {
                    return resolvedType;
                }
            }
        }
        return getTypeForVariableLikeDeclaration(node, false /*includeOptionality*/, checkMode);
    }

    internal Type getBindingElementTypeFromParentType(Node declaration, Type parentType, bool noTupleBoundsCheck)
    {
        // If an any type was inferred for parent, infer that for the binding element
        if (IsTypeAny(parentType))
        {
            return parentType;
        }
        var pattern = declaration.Parent;
        // Relax null check on ambient destructuring parameters, since the parameters have no implementation and are just documentation
        if (strictNullChecks && (declaration.Flags & NodeFlags.Ambient) != 0 && AstUtil.IsPartOfParameterDeclaration(declaration))
        {
            parentType = GetNonNullableType(parentType);
        }
        else if (strictNullChecks && pattern.Parent.Initializer() != null && !hasTypeFacts(getTypeOfInitializer(pattern.Parent.Initializer()), TypeFacts.EQUndefined))
        {
            parentType = getTypeWithFacts(parentType, TypeFacts.NEUndefined);
        }
        var accessFlags = AccessFlags.ExpressionPosition | CoreUtil.IfElse(noTupleBoundsCheck || hasDefaultValue(declaration), AccessFlags.AllowMissing, AccessFlags.None);
        Type t;
        switch (pattern.Kind)
        {
            case Kind.ObjectBindingPattern:
                if (hasDotDotDotToken(declaration))
                {
                    parentType = getReducedType(parentType);
                    if ((parentType.flags & TypeFlags.Unknown) != 0 || !isValidSpreadType(parentType))
                    {
                        error(declaration, Diagnostics.Rest_types_may_only_be_created_from_object_types);
                        return errorType;
                    }
                    var elements = pattern.Elements();
                    var literalMembers = new List<Node>(len(elements));
                    foreach (var element in elements)
                    {
                        if (!hasDotDotDotToken(element))
                        {
                            var name = element.PropertyNameOrName();
                            literalMembers.Add(name);
                        }
                    }
                    t = getRestType(parentType, literalMembers.ToArray(), declaration.Symbol());
                }
                else
                {
                    // Use explicitly specified property name ({ p: xxx } form), or otherwise the implied name ({ p } form)
                    var name = declaration.PropertyNameOrName();
                    var indexType = getLiteralTypeFromPropertyName(name);
                    var declaredType = getIndexedAccessTypeEx(parentType, indexType, accessFlags, name, null);
                    t = getFlowTypeOfDestructuring(declaration, declaredType);
                }
                break;
            case Kind.ArrayBindingPattern:
            {
                // This elementType will be used if the specific property corresponding to this index is not
                // present (aka the tuple element property). This call also checks that the parentType is in
                // fact an iterable or array (depending on target language).
                var elementType = checkIteratedTypeOrElementType(IterationUse.Destructuring | CoreUtil.IfElse(hasDotDotDotToken(declaration), (IterationUse)0, IterationUse.PossiblyOutOfBounds), parentType, undefinedType, pattern);
                var index = CoreUtil.Index<Node>(pattern.Elements(), declaration);
                if (hasDotDotDotToken(declaration))
                {
                    // If the parent is a tuple type, the rest element has a tuple type of the
                    // remaining tuple element types. Otherwise, the rest element has an array type with same
                    // element type as the parent type.
                    var baseConstraint = mapType(parentType, t =>
                    {
                        if ((t.flags & TypeFlags.InstantiableNonPrimitive) != 0)
                        {
                            return getBaseConstraintOrType(t);
                        }
                        return t;
                    });
                    if (everyType(baseConstraint, isTupleType))
                    {
                        t = mapType(baseConstraint, t => sliceTupleType(t, index, 0));
                    }
                    else
                    {
                        t = createArrayType(elementType);
                    }
                }
                else if (isArrayLikeType(parentType))
                {
                    var indexType = getNumberLiteralType((Number)index);
                    var declaredType = CoreUtil.OrElse(getIndexedAccessTypeOrUndefined(parentType, indexType, accessFlags, declaration.Name(), null), errorType);
                    t = getFlowTypeOfDestructuring(declaration, declaredType);
                }
                else
                {
                    t = elementType;
                }
                break;
            }
            default:
                throw new InvalidOperationException("Unhandled case in getBindingElementTypeFromParentType");
        }
        if (declaration.Initializer() == null)
        {
            return t;
        }
        if (AstUtil.WalkUpBindingElementsAndPatterns(declaration).Type() != null)
        {
            // In strict null checking mode, if a default value of a non-undefined type is specified, remove
            // undefined from the final type.
            if (strictNullChecks && !hasTypeFacts(checkDeclarationInitializer(declaration, CheckMode.Normal, null), TypeFacts.IsUndefined))
            {
                return getNonUndefinedType(t);
            }
            return t;
        }
        return widenTypeInferredFromInitializer(declaration, getUnionTypeEx([getNonUndefinedType(t), checkDeclarationInitializer(declaration, CheckMode.Normal, null)], UnionReduction.Subtype, null, null));
    }

    internal Type getRestType(Type source, Node[] properties, Symbol symbol)
    {
        source = filterType(source, t => (t.flags & TypeFlags.Nullable) == 0);
        if ((source.flags & TypeFlags.Never) != 0)
        {
            return emptyObjectType;
        }
        if ((source.flags & TypeFlags.Union) != 0)
        {
            return mapType(source, t => getRestType(t, properties, symbol));
        }
        var omitKeyType = getUnionType(CoreUtil.Map<Node, Type>(properties, getLiteralTypeFromPropertyName));
        List<Symbol> spreadableProperties = null;
        List<Type> unspreadableToRestKeys = null;
        foreach (var prop in getPropertiesOfType(source) ?? [])
        {
            var literalTypeFromProperty = getLiteralTypeFromProperty(prop, TypeFlags.StringOrNumberLiteralOrUnique, false);
            if (!isTypeAssignableTo(literalTypeFromProperty, omitKeyType) && (getDeclarationModifierFlagsFromSymbol(prop) & (ModifierFlags.Private | ModifierFlags.Protected)) == 0 && isSpreadableProperty(prop))
            {
                (spreadableProperties ??= new()).Add(prop);
            }
            else
            {
                (unspreadableToRestKeys ??= new()).Add(literalTypeFromProperty);
            }
        }
        if (isGenericObjectType(source) || isGenericIndexType(omitKeyType))
        {
            if (len(unspreadableToRestKeys) != 0)
            {
                // If the type we're spreading from has properties that cannot
                // be spread into the rest type (e.g. getters, methods), ensure
                // they are explicitly omitted, as they would in the non-generic case.
                omitKeyType = getUnionType([omitKeyType, .. unspreadableToRestKeys]);
            }
            if ((omitKeyType.flags & TypeFlags.Never) != 0)
            {
                return source;
            }
            var omitTypeAlias = getGlobalOmitSymbol();
            if (omitTypeAlias == null)
            {
                return errorType;
            }
            return getTypeAliasInstantiation(omitTypeAlias, [source, omitKeyType], null);
        }
        var members = AstUtil.NewSymbolTable();
        if (spreadableProperties != null)
        {
            foreach (var prop in spreadableProperties)
            {
                members.Set(prop.Name(), getSpreadSymbol(prop, false /*readonly*/));
            }
        }
        var result = newAnonymousType(symbol, members, null, null, getIndexInfosOfType(source));
        result.objectFlags |= ObjectFlags.ObjectRestType;
        return result;
    }

    // Determine the control flow type associated with a destructuring declaration or assignment. The following
    // forms of destructuring are possible:
    //
    //	let { x } = obj;  // BindingElement
    //	let [ x ] = obj;  // BindingElement
    //	{ x } = obj;      // ShorthandPropertyAssignment
    //	{ x: v } = obj;   // PropertyAssignment
    //	[ x ] = obj;      // Expression
    //
    // We construct a synthetic element access expression corresponding to 'obj.x' such that the control
    // flow analyzer doesn't have to handle all the different syntactic forms.
    internal Type getFlowTypeOfDestructuring(Node node, Type declaredType)
    {
        var reference = getSyntheticElementAccess(node);
        if (reference != null)
        {
            return getFlowTypeOfReference(reference, declaredType);
        }
        return declaredType;
    }

    internal Node getSyntheticElementAccess(Node node)
    {
        var parentAccess = getParentElementAccess(node);
        if (parentAccess != null && getFlowNodeOfNode(parentAccess) != null)
        {
            var (propName, ok) = getDestructuringPropertyName(node);
            if (ok)
            {
                var literal = factory.NewStringLiteral(propName, TokenFlags.None);
                literal.Loc = node.Loc;
                var lhsExpr = parentAccess;
                if (!AstUtil.IsLeftHandSideExpression(parentAccess))
                {
                    lhsExpr = factory.NewParenthesizedExpression(parentAccess);
                    lhsExpr.Loc = node.Loc;
                }
                var result = factory.NewElementAccessExpression(lhsExpr, null, literal, NodeFlags.None);
                result.Loc = node.Loc;
                literal.Parent = result;
                result.Parent = node;
                if (lhsExpr != parentAccess)
                {
                    lhsExpr.Parent = result;
                }
                result.FlowNodeData().FlowNode = getFlowNodeOfNode(parentAccess);
                return result;
            }
        }
        return null;
    }

    internal Node getParentElementAccess(Node node)
    {
        var ancestor = node.Parent.Parent;
        switch (ancestor.Kind)
        {
            case Kind.BindingElement:
            case Kind.PropertyAssignment:
                return getSyntheticElementAccess(ancestor);
            case Kind.ArrayLiteralExpression:
                return getSyntheticElementAccess(node.Parent);
            case Kind.VariableDeclaration:
                return ancestor.Initializer();
            case Kind.BinaryExpression:
                return ancestor.AsBinaryExpression().Right;
        }
        return null;
    }

    // Return the type implied by a binding pattern. This is the type implied purely by the binding pattern itself
    // and without regard to its context (i.e. without regard any type annotation or initializer associated with the
    // declaration in which the binding pattern is contained). For example, the implied type of [x, y] is [any, any]
    // and the implied type of { x, y: z = 1 } is { x: any; y: number; }. The type implied by a binding pattern is
    // used as the contextual type of an initializer associated with the binding pattern. Also, for a destructuring
    // parameter with no type annotation or initializer, the type implied by the binding pattern becomes the type of
    // the parameter.
    internal Type getTypeFromBindingPattern(Node pattern, bool includePatternInType, bool reportErrors)
    {
        if (includePatternInType)
        {
            (contextualBindingPatterns ??= new()).Add(pattern);
        }
        Type result;
        if (AstUtil.IsObjectBindingPattern(pattern))
        {
            result = getTypeFromObjectBindingPattern(pattern, includePatternInType, reportErrors);
        }
        else
        {
            result = getTypeFromArrayBindingPattern(pattern, includePatternInType, reportErrors);
        }
        if (includePatternInType)
        {
            contextualBindingPatterns.RemoveAt(contextualBindingPatterns.Count - 1);
        }
        return result;
    }

    // Return the type implied by an object binding pattern
    internal Type getTypeFromObjectBindingPattern(Node pattern, bool includePatternInType, bool reportErrors)
    {
        var members = AstUtil.NewSymbolTable();
        IndexInfo stringIndexInfo = null;
        var objectFlags = ObjectFlags.ObjectLiteral | ObjectFlags.ContainsObjectOrArrayLiteral;
        foreach (var e in pattern.Elements())
        {
            var name = e.PropertyNameOrName();
            if (hasDotDotDotToken(e))
            {
                stringIndexInfo = newIndexInfo(stringType, anyType, false /*isReadonly*/, null, null);
                continue;
            }
            var exprType = getLiteralTypeFromPropertyName(name);
            if (!isTypeUsableAsPropertyName(exprType))
            {
                // do not include computed properties in the implied type
                objectFlags |= ObjectFlags.ObjectLiteralPatternWithComputedProperties;
                continue;
            }
            var text = getPropertyNameFromType(exprType);
            var flags = SymbolFlags.Property | CoreUtil.IfElse(e.Initializer() != null, SymbolFlags.Optional, SymbolFlags.None);
            var symbol = newSymbol(flags, text);
            valueSymbolLinks.Get(symbol).resolvedType = getTypeFromBindingElement(e, includePatternInType, reportErrors);
            members.Set(symbol.Name(), symbol);
        }
        IndexInfo[] indexInfos = null;
        if (stringIndexInfo != null)
        {
            indexInfos = [stringIndexInfo];
        }
        var result = newAnonymousType(null, members, null, null, indexInfos);
        result.objectFlags |= objectFlags;
        if (includePatternInType)
        {
            patternForType[result] = pattern;
            result.objectFlags |= ObjectFlags.ContainsObjectOrArrayLiteral;
        }
        return result;
    }

    // Return the type implied by an array binding pattern
    internal Type getTypeFromArrayBindingPattern(Node pattern, bool includePatternInType, bool reportErrors)
    {
        var elements = pattern.Elements();
        var lastElement = CoreUtil.LastOrNil<Node>(elements);
        Node restElement = null;
        if (lastElement != null && AstUtil.IsBindingElement(lastElement) && hasDotDotDotToken(lastElement))
        {
            restElement = lastElement;
        }
        if (len(elements) == 0 || len(elements) == 1 && restElement != null)
        {
            // TODO: remove ScriptTargetES2015
            if (languageVersion >= ScriptTarget.ES2015)
            {
                return createIterableType(anyType);
            }
            return anyArrayType;
        }
        var minLength = CoreUtil.FindLastIndex<Node>(elements, e => !(e == restElement || e.Name() == null || hasDefaultValue(e))) + 1;
        var elementTypes = new Type[len(elements)];
        var elementInfos = new TupleElementInfo[len(elements)];
        for (var i = 0; i < elements.Length; i++)
        {
            var e = elements[i];
            Type t;
            if (e.Name() == null)
            {
                t = anyType;
            }
            else
            {
                t = getTypeFromBindingElement(e, includePatternInType, reportErrors);
            }
            ElementFlags flags;
            if (e == restElement)
            {
                flags = ElementFlags.Rest;
            }
            else if (i >= minLength)
            {
                flags = ElementFlags.Optional;
            }
            else
            {
                flags = ElementFlags.Required;
            }
            elementTypes[i] = t;
            elementInfos[i] = new TupleElementInfo { flags = flags };
        }
        var result = createTupleTypeEx(elementTypes, elementInfos, false);
        if (includePatternInType)
        {
            result = cloneTypeReference(result);
            patternForType[result] = pattern;
            result.objectFlags |= ObjectFlags.ContainsObjectOrArrayLiteral;
        }
        return result;
    }

    // Return the type implied by a binding pattern element. This is the type of the initializer of the element if
    // one is present. Otherwise, if the element is itself a binding pattern, it is the type implied by the binding
    // pattern. Otherwise, it is the type any.
    internal Type getTypeFromBindingElement(Node element, bool includePatternInType, bool reportErrors)
    {
        if (element.Initializer() != null)
        {
            // The type implied by a binding pattern is independent of context, so we check the initializer with no
            // contextual type or, if the element itself is a binding pattern, with the type implied by that binding
            // pattern.
            var contextualType = unknownType;
            if (AstUtil.IsBindingPattern(element.Name()))
            {
                contextualType = getTypeFromBindingPattern(element.Name(), true /*includePatternInType*/, false /*reportErrors*/);
            }
            return addOptionality(getWidenedLiteralTypeForInitializer(element, checkDeclarationInitializer(element, CheckMode.Normal, contextualType)));
        }
        if (AstUtil.IsBindingPattern(element.Name()))
        {
            return getTypeFromBindingPattern(element.Name(), includePatternInType, reportErrors);
        }
        if (reportErrors && !declarationBelongsToPrivateAmbientMember(element))
        {
            reportImplicitAny(element, anyType, WideningKind.Normal);
        }
        // When we're including the pattern in the type (an indication we're obtaining a contextual type), we
        // use a non-inferrable any type. Inference will never directly infer this type, but it is possible
        // to infer a type that contains it, e.g. for a binding pattern like [foo] or { foo }. In such cases,
        // widening of the binding pattern type substitutes a regular any for the non-inferrable any.
        if (includePatternInType)
        {
            return nonInferrableAnyType;
        }
        return anyType;
    }

    internal bool declarationBelongsToPrivateAmbientMember(Node declaration)
    {
        var memberDeclaration = AstUtil.GetRootDeclaration(declaration);
        if (AstUtil.IsParameterDeclaration(memberDeclaration))
        {
            memberDeclaration = memberDeclaration.Parent;
        }
        return isPrivateWithinAmbient(memberDeclaration);
    }

    internal Type getTypeOfPrototypeProperty(Symbol prototype)
    {
        // TypeScript 1.0 spec (April 2014): 8.4
        // Every class automatically contains a static property member named 'prototype',
        // the type of which is an instantiation of the class type with type Any supplied as a type argument for each type parameter.
        // It is an error to explicitly declare a static property member with the name 'prototype'.
        var classType = getDeclaredTypeOfSymbol(getParentOfSymbol(prototype));
        var typeParameters = classType.AsInterfaceType().TypeParameters();
        if (len(typeParameters) != 0)
        {
            return createTypeReference(classType, CoreUtil.Map<Type, Type>(typeParameters, _ => anyType));
        }
        return classType;
    }

    internal Type getWidenedTypeForAssignmentDeclaration(Symbol symbol)
    {
        Type t = null;
        var (kind, location) = isConstructorDeclaredThisProperty(symbol);
        switch (kind)
        {
            case thisAssignmentDeclarationKind.thisAssignmentDeclarationTyped:
                if (location == null)
                {
                    throw new InvalidOperationException("location should not be nil when this assignment has a type.");
                }
                t = getTypeFromTypeNode(location);
                break;
            case thisAssignmentDeclarationKind.thisAssignmentDeclarationConstructor:
                if (location == null)
                {
                    throw new InvalidOperationException("constructor should not be nil when this assignment is in a constructor.");
                }
                t = getFlowTypeInConstructor(symbol, location);
                break;
            case thisAssignmentDeclarationKind.thisAssignmentDeclarationMethod:
                t = getTypeOfPropertyInBaseClass(symbol);
                break;
        }
        if (t == null)
        {
            Type[] types = null;
            var declarations = symbol.Declarations();
            for (var i = 0; i < len(declarations); i++)
            {
                var declaration = declarations[i];
                if (AstUtil.IsBinaryExpression(declaration) && declaration.Type() != null)
                {
                    t = getTypeFromTypeNode(declaration.Type());
                    break;
                }
                var assignedType = getAssignmentDeclarationInitializerType(declaration);
                if (assignedType != null)
                {
                    // We ignore initial assignments of undefined to CommonJS exports when there are multiple assignment declarations
                    if (AstUtil.GetAssignmentDeclarationKind(declaration) != JSDeclarationKind.ExportsProperty || i != 0 || len(symbol.Declarations()) == 1 || (assignedType.flags & TypeFlags.Undefined) == 0)
                    {
                        types = CoreUtil.AppendIfUnique(types, assignedType);
                    }
                }
            }
            if (kind == thisAssignmentDeclarationKind.thisAssignmentDeclarationMethod && len(types) > 0)
            {
                if (strictNullChecks)
                {
                    types = CoreUtil.AppendIfUnique(types, undefinedOrMissingType);
                }
            }
            if (t == null)
            {
                t = anyType;
                if (len(types) != 0)
                {
                    t = getUnionType(types);
                }
            }
        }
        t = getWidenedType(t);
        // report an all-nullable or empty union as an implicit any in JS files
        if (symbol.ValueDeclaration() != null && AstUtil.IsInJSFile(symbol.ValueDeclaration()) &&
            filterType(t, c => (c.Flags() & ~TypeFlags.Nullable) != 0) == neverType)
        {
            reportImplicitAny(symbol.ValueDeclaration(), anyType, WideningKind.Normal);
            return anyType;
        }
        return t;
    }

    internal Type getAssignmentDeclarationInitializerType(Node node)
    {
        if (AstUtil.IsBinaryExpression(node))
        {
            Type t;
            switch (AstUtil.GetAssignmentDeclarationKind(node))
            {
                case JSDeclarationKind.ModuleExports:
                case JSDeclarationKind.ExportsProperty:
                    t = getRegularTypeOfLiteralType(checkExpressionCached(AstUtil.GetRightMostAssignedExpression(node)));
                    break;
                case JSDeclarationKind.ThisProperty:
                    if (containsSameNamedThisProperty(node.AsBinaryExpression().Left, node.AsBinaryExpression().Right))
                    {
                        return null;
                    }
                    goto default;
                default:
                    t = checkExpressionForMutableLocation(node.AsBinaryExpression().Right, CheckMode.Normal);
                    break;
            }
            if (isEmptyArrayLiteralType(t) && !hasParentWithTypeAnnotation(node.Symbol()))
            {
                reportImplicitAny(node, anyArrayType, WideningKind.Normal);
                return anyArrayType;
            }
            return t;
        }
        if (AstUtil.IsCallExpression(node))
        {
            return getTypeFromPropertyDescriptor(node.Arguments()[2]);
        }
        return null;
    }

    // Return true if the parent symbol of the given assignment declaration symbol has declaration with a type
    // annotation. For example, returns true for the symbol associated with `f.a` below:
    //
    //	const f: { (): void, a: string[] } = () => {};
    //	f.a = [];
    internal bool hasParentWithTypeAnnotation(Symbol symbol)
    {
        if (symbol.Parent() != null && symbol.Parent().ValueDeclaration() != null && AstUtil.IsFunctionExpressionOrArrowFunction(symbol.Parent().ValueDeclaration()))
        {
            var possiblyAnnotatedSymbol = getSymbolOfNode(symbol.Parent().ValueDeclaration().Parent);
            if (possiblyAnnotatedSymbol != null && possiblyAnnotatedSymbol.ValueDeclaration() != null)
            {
                return possiblyAnnotatedSymbol.ValueDeclaration().Type() != null;
            }
        }
        return false;
    }

    internal bool containsSameNamedThisProperty(Node thisProperty, Node expression)
    {
        Visitor visit = null;
        visit = node =>
        {
            if (isMatchingReference(thisProperty, node))
            {
                return true;
            }
            if (AstUtil.IsFunctionLike(node))
            {
                return false;
            }
            return node.ForEachChild(visit);
        };
        return visit(expression);
    }

    internal Type getTypeFromPropertyDescriptor(Node node)
    {
        var objectLiteralType = checkExpressionCached(node);
        var valueType = getTypeOfPropertyOfType(objectLiteralType, "value");
        if (valueType != null)
        {
            return valueType;
        }
        var getFunc = getTypeOfPropertyOfType(objectLiteralType, "get");
        if (getFunc != null)
        {
            var getSig = getSingleCallSignature(getFunc);
            if (getSig != null)
            {
                return getReturnTypeOfSignature(getSig);
            }
        }
        var setFunc = getTypeOfPropertyOfType(objectLiteralType, "set");
        if (setFunc != null)
        {
            var setSig = getSingleCallSignature(setFunc);
            if (setSig != null)
            {
                return getTypeOfFirstParameterOfSignature(setSig);
            }
        }
        return anyType;
    }

    // A property is considered a constructor declared property when all declaration sites are this.xxx assignments,
    // when no declaration sites have JSDoc type annotations, and when at least one declaration site is in the body of
    // a class constructor.
    internal (thisAssignmentDeclarationKind, Node) isConstructorDeclaredThisProperty(Symbol symbol)
    {
        if (symbol.ValueDeclaration() == null || !AstUtil.IsBinaryExpression(symbol.ValueDeclaration()))
        {
            return (thisAssignmentDeclarationKind.thisAssignmentDeclarationNone, null);
        }
        if (thisExpandoKinds.TryGetValue(symbol, out var cachedKind))
        {
            if (!thisExpandoLocations.TryGetValue(symbol, out var cachedLocation))
            {
                throw new InvalidOperationException("location should be cached whenever this expando symbol is cached");
            }
            return (cachedKind, cachedLocation);
        }
        var allThis = true;
        Node typeAnnotation = null;
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            if (!AstUtil.IsBinaryExpression(declaration))
            {
                allThis = false;
                break;
            }
            var bin = declaration.AsBinaryExpression();
            if (AstUtil.GetAssignmentDeclarationKind(declaration) == JSDeclarationKind.ThisProperty &&
                (bin.Left.Kind != Kind.ElementAccessExpression || AstUtil.IsStringOrNumericLiteralLike(bin.Left.AsElementAccessExpression().ArgumentExpression)))
            {
                if (bin.Type != null)
                {
                    typeAnnotation = bin.Type;
                }
            }
            else
            {
                allThis = false;
                break;
            }
        }
        Node location = null;
        var kind = thisAssignmentDeclarationKind.thisAssignmentDeclarationNone;
        if (allThis)
        {
            if (typeAnnotation != null)
            {
                location = typeAnnotation;
                kind = thisAssignmentDeclarationKind.thisAssignmentDeclarationTyped;
            }
            else
            {
                location = getDeclaringConstructor(symbol);
                kind = CoreUtil.IfElse(location == null, thisAssignmentDeclarationKind.thisAssignmentDeclarationMethod, thisAssignmentDeclarationKind.thisAssignmentDeclarationConstructor);
            }
        }
        thisExpandoKinds[symbol] = kind;
        thisExpandoLocations[symbol] = location;
        return (kind, location);
    }

    internal bool isGlobalSymbolConstructor(Node node)
    {
        var symbol = getSymbolOfNode(node);
        var globalSymbol = getGlobalESSymbolConstructorTypeSymbolOrNil();
        return globalSymbol != null && symbol == globalSymbol;
    }

    internal Type widenTypeForVariableLikeDeclaration(Type t, Node declaration, bool reportErrors)
    {
        if (t != null)
        {
            // This special case is required for backwards compatibility with libraries that merge a `symbol` property into `SymbolConstructor`.
            // See https://github.com/microsoft/TypeScript/tsc/issues/1212
            if ((t.flags & TypeFlags.ESSymbol) != 0 && isGlobalSymbolConstructor(declaration.Parent))
            {
                t = getESSymbolLikeTypeForNode(declaration);
            }

            if (reportErrors)
            {
                reportErrorsFromWidening(declaration, t, WideningKind.Normal);
            }

            // always widen a 'unique symbol' type if the type was created for a different declaration.
            if ((t.flags & TypeFlags.UniqueESSymbol) != 0 && (AstUtil.IsBindingElement(declaration) || declaration.Type() == null) && t.symbol != getSymbolOfDeclaration(declaration))
            {
                t = esSymbolType;
            }
            return getWidenedType(t);
        }
        // Rest parameters default to type any[], other parameters default to type any
        if (AstUtil.IsParameterDeclaration(declaration) && declaration.AsParameterDeclaration().DotDotDotToken != null)
        {
            t = anyArrayType;
        }
        else
        {
            t = anyType;
        }
        // Report implicit any errors unless this is a private property within an ambient declaration
        if (reportErrors)
        {
            if (!CheckerUtil.declarationBelongsToPrivateAmbientMember(declaration))
            {
                reportImplicitAny(declaration, t, WideningKind.Normal);
            }
        }
        return t;
    }

    internal void reportImplicitAny(Node declaration, Type t, WideningKind wideningKind)
    {
        if (AstUtil.IsInJSFile(declaration) && !AstUtil.IsCheckJSEnabledForFile(AstUtil.GetSourceFileOfNode(declaration), compilerOptions))
        {
            // Only report implicit any errors/suggestions in TS and ts-check JS files
            return;
        }
        var typeAsString = TypeToString(getWidenedType(t));
        Message diagnostic;
        switch (declaration.Kind)
        {
            case Kind.BinaryExpression:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
                diagnostic = CoreUtil.IfElse(noImplicitAny,
                    Diagnostics.Member_0_implicitly_has_an_1_type,
                    Diagnostics.Member_0_implicitly_has_an_1_type_but_a_better_type_may_be_inferred_from_usage);
                break;
            case Kind.Parameter:
            {
                var param = declaration.AsParameterDeclaration();
                if (AstUtil.IsIdentifier(param.Name()))
                {
                    var name = param.Name().AsIdentifier();
                    var originalKeywordKind = Scanning.ScannerUtil.IdentifierToKeywordKind(name);
                    if ((AstUtil.IsCallSignatureDeclaration(declaration.Parent) || AstUtil.IsMethodSignatureDeclaration(declaration.Parent) || AstUtil.IsFunctionTypeNode(declaration.Parent)) &&
                        CoreUtil.Contains<Node>(declaration.Parent.Parameters(), declaration) &&
                        (AstUtil.IsTypeNodeKind(originalKeywordKind) || resolveName(declaration, name.Text, SymbolFlags.Type, null /*nameNotFoundMessage*/, true /*isUse*/, false /*excludeGlobals*/) != null))
                    {
                        var newName = "arg" + CoreUtil.Index<Node>(declaration.Parent.Parameters(), declaration).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var typeName = Scanning.ScannerUtil.DeclarationNameToString(param.Name()) + CoreUtil.IfElse(param.DotDotDotToken != null, "[]", "");
                        errorOrSuggestion(noImplicitAny, declaration, Diagnostics.Parameter_has_a_name_but_no_type_Did_you_mean_0_Colon_1, newName, typeName);
                        return;
                    }
                }
                if (param.DotDotDotToken != null)
                {
                    if (noImplicitAny)
                    {
                        diagnostic = Diagnostics.Rest_parameter_0_implicitly_has_an_any_type;
                    }
                    else
                    {
                        diagnostic = Diagnostics.Rest_parameter_0_implicitly_has_an_any_type_but_a_better_type_may_be_inferred_from_usage;
                    }
                }
                else if (noImplicitAny)
                {
                    diagnostic = Diagnostics.Parameter_0_implicitly_has_an_1_type;
                }
                else
                {
                    diagnostic = Diagnostics.Parameter_0_implicitly_has_an_1_type_but_a_better_type_may_be_inferred_from_usage;
                }
                break;
            }
            case Kind.BindingElement:
                diagnostic = Diagnostics.Binding_element_0_implicitly_has_an_1_type;
                if (!noImplicitAny)
                {
                    // Don't issue a suggestion for binding elements since the codefix doesn't yet support them.
                    return;
                }
                break;
            case Kind.FunctionDeclaration:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
                if (noImplicitAny && declaration.Name() == null)
                {
                    if (wideningKind == WideningKind.GeneratorYield)
                    {
                        error(declaration, Diagnostics.Generator_implicitly_has_yield_type_0_Consider_supplying_a_return_type_annotation, typeAsString);
                    }
                    else
                    {
                        error(declaration, Diagnostics.Function_expression_which_lacks_return_type_annotation_implicitly_has_an_0_return_type, typeAsString);
                    }
                    return;
                }
                if (!noImplicitAny)
                {
                    diagnostic = Diagnostics.X_0_implicitly_has_an_1_return_type_but_a_better_type_may_be_inferred_from_usage;
                }
                else if ((declaration.Flags & NodeFlags.Reparsed) != 0)
                {
                    var name = Scanning.ScannerUtil.DeclarationNameToString(AstUtil.GetNameOfDeclaration(declaration));
                    if (name != "")
                    {
                        error(declaration, Diagnostics.X_0_which_lacks_return_type_annotation_implicitly_has_an_1_return_type, name, typeAsString);
                    }
                    else
                    {
                        error(declaration, Diagnostics.This_overload_implicitly_returns_the_type_0_because_it_lacks_a_return_type_annotation, typeAsString);
                    }
                    return;
                }
                else if (wideningKind == WideningKind.GeneratorYield)
                {
                    diagnostic = Diagnostics.X_0_which_lacks_return_type_annotation_implicitly_has_an_1_yield_type;
                }
                else
                {
                    diagnostic = Diagnostics.X_0_which_lacks_return_type_annotation_implicitly_has_an_1_return_type;
                }
                break;
            case Kind.MappedType:
                if (noImplicitAny)
                {
                    error(declaration, Diagnostics.Mapped_object_type_implicitly_has_an_any_template_type);
                }
                return;
            default:
                if (noImplicitAny)
                {
                    diagnostic = Diagnostics.Variable_0_implicitly_has_an_1_type;
                }
                else
                {
                    diagnostic = Diagnostics.Variable_0_implicitly_has_an_1_type_but_a_better_type_may_be_inferred_from_usage;
                }
                break;
        }
        errorOrSuggestion(noImplicitAny, declaration, diagnostic, Scanning.ScannerUtil.DeclarationNameToString(AstUtil.GetNameOfDeclaration(declaration)), typeAsString);
    }

    internal Type getWidenedType(Type t) => getWidenedTypeWithContext(t, null /*context*/);

    internal Type getWidenedTypeWithContext(Type t, WideningContext context)
    {
        if ((t.objectFlags & ObjectFlags.RequiresWidening) != 0)
        {
            if (context == null)
            {
                var cached = cachedTypes.GetValueOrDefault(new CachedTypeKey { kind = CachedTypeKind.Widened, typeId = t.id });
                if (cached != null)
                {
                    return cached;
                }
            }
            Type result = null;
            if ((t.flags & (TypeFlags.Any | TypeFlags.Nullable)) != 0)
            {
                result = anyType;
            }
            else if (isObjectLiteralType(t))
            {
                result = getWidenedTypeOfObjectLiteral(t, context);
            }
            else if ((t.flags & TypeFlags.Union) != 0)
            {
                var unionContext = context;
                if (unionContext == null)
                {
                    unionContext = new WideningContext { siblings = t.Types() };
                }
                var widenedTypes = CoreUtil.SameMap(t.Types(), (c: this, unionContext), static (st, t) =>
                {
                    if ((t.flags & TypeFlags.Nullable) != 0)
                    {
                        return t;
                    }
                    return st.c.getWidenedTypeWithContext(t, st.unionContext);
                });
                // Widening an empty object literal transitions from a highly restrictive type to
                // a highly inclusive one. For that reason we perform subtype reduction here if the
                // union includes empty object types (e.g. reducing {} | string to just {}).
                result = getUnionTypeEx(widenedTypes, CoreUtil.IfElse(CoreUtil.Some(widenedTypes, this, static (c, t) => c.isEmptyObjectType(t)), UnionReduction.Subtype, UnionReduction.Literal), null, null);
            }
            else if ((t.flags & TypeFlags.Intersection) != 0)
            {
                result = getIntersectionType(CoreUtil.SameMap(t.Types(), this, static (c, t) => c.getWidenedType(t)));
            }
            else if (isArrayOrTupleType(t))
            {
                result = createTypeReference(t.Target(), CoreUtil.SameMap(getTypeArguments(t), this, static (c, t) => c.getWidenedType(t)));
            }
            if (result != null && context == null)
            {
                cachedTypes[new CachedTypeKey { kind = CachedTypeKind.Widened, typeId = t.id }] = result;
            }
            return CoreUtil.OrElse(result, t);
        }
        return t;
    }

    internal Type getWidenedTypeOfObjectLiteral(Type t, WideningContext context)
    {
        if (context != null)
        {
            var cached = context.widenedTypes?.GetValueOrDefault(t);
            if (cached != null)
            {
                return cached;
            }
        }
        var members = AstUtil.NewSymbolTable();
        foreach (var prop in getPropertiesOfObjectType(t) ?? [])
        {
            members.Set(prop.Name(), getWidenedProperty(prop, context));
        }
        if (context != null)
        {
            foreach (var prop in getPropertiesOfContext(context) ?? [])
            {
                if (!members.Lookup(prop.Name()).ok)
                {
                    members.Set(prop.Name(), getUndefinedProperty(prop));
                }
            }
        }
        var result = newAnonymousType(t.symbol, members, null, null, CoreUtil.SameMap(getIndexInfosOfType(t), info =>
            newIndexInfo(info.keyType, getWidenedType(info.valueType), info.isReadonly, info.declaration, info.components)));
        // Retain js literal flag through widening
        result.objectFlags |= t.objectFlags & (ObjectFlags.JSLiteral | ObjectFlags.NonInferrableType);
        // Only cache in child contexts since the root context never widens a particular object literal type more than once
        if (context != null && context.parent != null)
        {
            if (context.widenedTypes == null)
            {
                context.widenedTypes = new();
            }
            context.widenedTypes[t] = result;
        }
        return result;
    }

    internal Symbol getWidenedProperty(Symbol prop, WideningContext context)
    {
        if ((prop.Flags() & SymbolFlags.Property) == 0)
        {
            // Since get accessors already widen their return value there is no need to
            // widen accessor based properties here.
            return prop;
        }
        var original = getTypeOfSymbol(prop);
        WideningContext propContext = null;
        if (context != null)
        {
            propContext = context.getChildContext(prop.Name());
        }
        var widened = getWidenedTypeWithContext(original, propContext);
        if (widened == original)
        {
            return prop;
        }
        return createSymbolWithType(prop, widened);
    }
}

public sealed partial class WideningContext
{
    internal WideningContext getChildContext(string propertyName)
    {
        var cached = childContexts?.GetValueOrDefault(propertyName);
        if (cached != null)
        {
            return cached;
        }
        var result = new WideningContext { parent = this, propertyName = propertyName };
        if (childContexts == null)
        {
            childContexts = new();
        }
        childContexts[propertyName] = result;
        return result;
    }
}

public sealed partial class Checker
{
    internal Symbol[] getPropertiesOfContext(WideningContext context)
    {
        if (context.resolvedProperties == null)
        {
            var names = new OrderedMap<string, Symbol>();
            foreach (var t in getSiblingsOfContext(context) ?? [])
            {
                if (isObjectLiteralType(t) && (t.objectFlags & ObjectFlags.ContainsSpread) == 0)
                {
                    foreach (var prop in getPropertiesOfType(t) ?? [])
                    {
                        names.Set(prop.Name(), prop);
                    }
                }
            }
            List<Symbol> collected = null; // Go: slices.Collect (nil when empty)
            foreach (var prop in names.Values())
            {
                (collected ??= new()).Add(prop);
            }
            context.resolvedProperties = collected?.ToArray();
        }
        return context.resolvedProperties;
    }

    internal Type[] getSiblingsOfContext(WideningContext context)
    {
        if (context.siblings == null)
        {
            var siblings = new List<Type>();
            foreach (var t in getSiblingsOfContext(context.parent) ?? [])
            {
                if (isObjectLiteralType(t))
                {
                    var prop = getPropertyOfObjectType(t, context.propertyName);
                    if (prop != null)
                    {
                        var distributed = getTypeOfSymbol(prop).Distributed();
                        if (distributed != null)
                        {
                            siblings.AddRange(distributed);
                        }
                    }
                }
            }
            context.siblings = siblings.ToArray();
        }
        return context.siblings;
    }

    internal Symbol getUndefinedProperty(Symbol prop)
    {
        var cached = undefinedProperties.GetValueOrDefault(prop);
        if (cached != null)
        {
            return cached;
        }
        var result = createSymbolWithType(prop, undefinedOrMissingType);
        result.SetFlags(result.Flags() | SymbolFlags.Optional);
        undefinedProperties[prop] = result;
        return result;
    }

    internal Type getTypeOfEnumMember(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            links.resolvedType = getDeclaredTypeOfEnumMember(symbol);
        }
        return links.resolvedType;
    }
}

public sealed partial class Checker
{
    internal Type getTypeOfAccessors(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            if (!pushTypeResolution(symbol, TypeSystemPropertyName.Type))
            {
                return errorType;
            }
            var getter = AstUtil.GetDeclarationOfKind(symbol, Kind.GetAccessor);
            var setter = AstUtil.GetDeclarationOfKind(symbol, Kind.SetAccessor);
            var accessor = CoreUtil.Find<Node>(symbol.Declarations(), AstUtil.IsAutoAccessorPropertyDeclaration);
            // We try to resolve a getter type annotation, a setter type annotation, or a getter function
            // body return type inference, in that order.
            var t = getAnnotatedAccessorType(getter);
            if (t == null)
            {
                t = getAnnotatedAccessorType(setter);
            }
            if (t == null)
            {
                t = getAnnotatedAccessorType(accessor);
            }
            if (t == null && getter != null)
            {
                var body = getter.Body();
                if (body != null)
                {
                    t = getReturnTypeFromBody(getter, CheckMode.Normal);
                }
            }
            if (t == null && accessor != null)
            {
                t = getWidenedTypeForVariableLikeDeclaration(accessor, true /*reportErrors*/);
            }
            if (t == null)
            {
                if (setter != null && !isPrivateWithinAmbient(setter))
                {
                    errorOrSuggestion(noImplicitAny, setter, Diagnostics.Property_0_implicitly_has_type_any_because_its_set_accessor_lacks_a_parameter_type_annotation, symbolToString(symbol));
                }
                else if (getter != null && !isPrivateWithinAmbient(getter))
                {
                    errorOrSuggestion(noImplicitAny, getter, Diagnostics.Property_0_implicitly_has_type_any_because_its_get_accessor_lacks_a_return_type_annotation, symbolToString(symbol));
                }
                else if (accessor != null && !isPrivateWithinAmbient(accessor))
                {
                    errorOrSuggestion(noImplicitAny, accessor, Diagnostics.Member_0_implicitly_has_an_1_type, symbolToString(symbol), "any");
                }
                t = anyType;
            }
            if (!popTypeResolution())
            {
                if (getAnnotatedAccessorTypeNode(getter) != null)
                {
                    error(getter, Diagnostics.X_0_is_referenced_directly_or_indirectly_in_its_own_type_annotation, symbolToString(symbol));
                }
                else if (getAnnotatedAccessorTypeNode(setter) != null)
                {
                    error(setter, Diagnostics.X_0_is_referenced_directly_or_indirectly_in_its_own_type_annotation, symbolToString(symbol));
                }
                else if (getAnnotatedAccessorTypeNode(accessor) != null)
                {
                    error(setter, Diagnostics.X_0_is_referenced_directly_or_indirectly_in_its_own_type_annotation, symbolToString(symbol));
                }
                else if (getter != null && noImplicitAny)
                {
                    error(getter, Diagnostics.X_0_implicitly_has_return_type_any_because_it_does_not_have_a_return_type_annotation_and_is_referenced_directly_or_indirectly_in_one_of_its_return_expressions, symbolToString(symbol));
                }
                t = anyType;
            }
            if (links.resolvedType == null)
            {
                links.resolvedType = t;
            }
        }
        return links.resolvedType;
    }

    internal Type getWriteTypeOfAccessors(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.getWriteType() == null)
        {
            if (!pushTypeResolution(symbol, TypeSystemPropertyName.WriteType))
            {
                return errorType;
            }
            var setter = AstUtil.GetDeclarationOfKind(symbol, Kind.SetAccessor);
            if (setter == null)
            {
                var propDeclaration = AstUtil.GetDeclarationOfKind(symbol, Kind.PropertyDeclaration);
                if (propDeclaration != null && AstUtil.IsAutoAccessorPropertyDeclaration(propDeclaration))
                {
                    setter = propDeclaration;
                }
            }
            var writeType = getAnnotatedAccessorType(setter);
            if (!popTypeResolution())
            {
                if (getAnnotatedAccessorTypeNode(setter) != null)
                {
                    error(setter, Diagnostics.X_0_is_referenced_directly_or_indirectly_in_its_own_type_annotation, symbolToString(symbol));
                }
                writeType = anyType;
            }
            // Absent an explicit setter type annotation we use the read type of the accessor.
            if (links.getWriteType() == null)
            {
                if (writeType != null)
                {
                    links.setWriteType(this, writeType);
                }
                else
                {
                    links.setWriteType(this, getTypeOfAccessors(symbol));
                }
            }
        }
        return links.getWriteType();
    }

    internal Type getTypeOfAlias(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            if (!pushTypeResolution(symbol, TypeSystemPropertyName.Type))
            {
                return errorType;
            }
            var targetSymbol = resolveAlias(symbol);
            var exportSymbol = getTargetOfAliasDeclaration(getDeclarationOfAliasSymbol(symbol), false /*dontRecursivelyResolve*/);
            // It only makes sense to get the type of a value symbol. If the result of resolving
            // the alias is not a value, then it has no type. To get the type associated with a
            // type symbol, call getDeclaredTypeOfSymbol.
            // This check is important because without it, a call to getTypeOfSymbol could end
            // up recursively calling getTypeOfAlias, causing a stack overflow.
            if (links.resolvedType == null)
            {
                if ((getSymbolFlags(targetSymbol) & SymbolFlags.Value) != 0)
                {
                    links.resolvedType = getTypeOfSymbol(targetSymbol);
                }
                else
                {
                    links.resolvedType = errorType;
                }
            }
            if (!popTypeResolution())
            {
                reportCircularityError(CoreUtil.OrElse(exportSymbol, symbol));
                if (links.resolvedType == null)
                {
                    links.resolvedType = errorType;
                }
                return links.resolvedType;
            }
        }
        return links.resolvedType;
    }

    internal Type addOptionality(Type t) => addOptionalityEx(t, false /*isProperty*/, true /*isOptional*/);

    internal Type addOptionalityEx(Type t, bool isProperty, bool isOptional)
    {
        if (strictNullChecks && isOptional)
        {
            return getOptionalType(t, isProperty);
        }
        return t;
    }

    internal Type getOptionalType(Type t, bool isProperty)
    {
        Debug.Assert(strictNullChecks);
        var missingOrUndefined = CoreUtil.IfElse(isProperty, undefinedOrMissingType, undefinedType);
        if (t == missingOrUndefined || (t.flags & TypeFlags.Union) != 0 && t.Types()[0] == missingOrUndefined)
        {
            return t;
        }
        return getUnionType([t, missingOrUndefined]);
    }

    // Add undefined or null or both to a type if they are missing.
    internal Type getNullableType(Type t, TypeFlags flags)
    {
        var missing = (flags & ~t.flags) & (TypeFlags.Undefined | TypeFlags.Null);
        if (missing == 0)
        {
            return t;
        }
        if (missing == TypeFlags.Undefined)
        {
            return getUnionType([t, undefinedType]);
        }
        if (missing == TypeFlags.Null)
        {
            return getUnionType([t, nullType]);
        }
        return getUnionType([t, undefinedType, nullType]);
    }

    public Type GetNonNullableType(Type t)
    {
        if (strictNullChecks)
        {
            return getAdjustedTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
        }
        return t;
    }

    public bool IsNullableType(Type t) => hasTypeFacts(t, TypeFacts.IsUndefinedOrNull);

    internal Type getNonNullableTypeIfNeeded(Type t)
    {
        if (IsNullableType(t))
        {
            return GetNonNullableType(t);
        }
        return t;
    }

    internal NodeFlags getDeclarationNodeFlagsFromSymbol(Symbol s)
    {
        if (s.ValueDeclaration() != null)
        {
            return getCombinedNodeFlagsCached(s.ValueDeclaration());
        }
        return NodeFlags.None;
    }

    internal NodeFlags getCombinedNodeFlagsCached(Node node)
    {
        // we hold onto the last node and result to speed up repeated lookups against the same node.
        if (lastGetCombinedNodeFlagsNode == node)
        {
            return lastGetCombinedNodeFlagsResult;
        }
        lastGetCombinedNodeFlagsNode = node;
        lastGetCombinedNodeFlagsResult = AstUtil.GetCombinedNodeFlags(node);
        return lastGetCombinedNodeFlagsResult;
    }

    internal bool isVarConstLike(Node node)
    {
        var blockScopeKind = getCombinedNodeFlagsCached(node) & NodeFlags.BlockScoped;
        return blockScopeKind == NodeFlags.Const || blockScopeKind == NodeFlags.Using || blockScopeKind == NodeFlags.AwaitUsing;
    }

    internal (string, bool) getEffectivePropertyNameForPropertyNameNode(Node node)
    {
        var name = AstUtil.GetPropertyNameForPropertyNameNode(node);
        if (name != AstUtil.InternalSymbolNameMissing)
        {
            return (name, true);
        }
        if (AstUtil.IsComputedPropertyName(node))
        {
            // This is cached so `getTypeOfExpression` isn't constantly reinvoked for every property name lookup
            ref var links = ref computedNameLinks.Get(node);
            if (!links.hasName.IsUnknown())
            {
                return (links.name, links.hasName.IsTrue());
            }
            var (computedName, exists) = tryGetNameFromType(getTypeOfExpression(node.Expression()));
            links.name = computedName;
            links.hasName = CoreUtil.BoolToTristate(exists);
            return (computedName, exists);
        }
        return ("", false);
    }

    internal (string name, bool ok) tryGetNameFromType(Type t)
    {
        if ((t.flags & TypeFlags.UniqueESSymbol) != 0)
        {
            return (t.AsUniqueESSymbolType().name, true);
        }
        if ((t.flags & TypeFlags.StringLiteral) != 0)
        {
            var s = getStringLiteralValue(t);
            return (s, true);
        }
        if ((t.flags & TypeFlags.NumberLiteral) != 0)
        {
            var s = getNumberLiteralValue(t).String();
            return (s, true);
        }
        return ("", false);
    }

    internal ModifierFlags getCombinedModifierFlagsCached(Node node)
    {
        // we hold onto the last node and result to speed up repeated lookups against the same node.
        if (lastGetCombinedModifierFlagsNode == node)
        {
            return lastGetCombinedModifierFlagsResult;
        }
        lastGetCombinedModifierFlagsNode = node;
        lastGetCombinedModifierFlagsResult = AstUtil.GetCombinedModifierFlags(node);
        return lastGetCombinedModifierFlagsResult;
    }

    /**
     * Push an entry on the type resolution stack. If an entry with the given target and the given property name
     * is already on the stack, and no entries in between already have a type, then a circularity has occurred.
     * In this case, the result values of the existing entry and all entries pushed after it are changed to false,
     * and the value false is returned. Otherwise, the new entry is just pushed onto the stack, and true is returned.
     * In order to see if the same query has already been done before, the target object and the propertyName both
     * must match the one passed in.
     *
     * @param target The symbol, type, or signature whose type is being queried
     * @param propertyName The property name that should be used to query the target for its type
     */
    internal bool pushTypeResolution(object target, TypeSystemPropertyName propertyName)
    {
        var resolutionCycleStartIndex = findResolutionCycleStartIndex(target, propertyName);
        if (resolutionCycleStartIndex >= 0)
        {
            // A cycle was found
            foreach (ref var resolution in CollectionsMarshal.AsSpan(typeResolutions)[resolutionCycleStartIndex..])
            {
                resolution.result = false;
            }
            return false;
        }
        (typeResolutions ??= new()).Add(new TypeResolution { target = target, propertyName = propertyName, result = true });
        return true;
    }

    /**
     * Pop an entry from the type resolution stack and return its associated result value. The result value will
     * be true if no circularities were detected, or false if a circularity was found.
     */
    internal bool popTypeResolution()
    {
        var lastIndex = typeResolutions.Count - 1;
        var result = typeResolutions[lastIndex].result;
        typeResolutions.RemoveAt(lastIndex); // Go also clears the last entry to avoid memory leaks
        return result;
    }

    internal int findResolutionCycleStartIndex(object target, TypeSystemPropertyName propertyName)
    {
        for (var i = len(typeResolutions) - 1; i >= resolutionStart; i--)
        {
            var resolution = typeResolutions[i];
            if (typeResolutionHasProperty(resolution))
            {
                return -1;
            }
            if (resolution.target == target && resolution.propertyName == propertyName)
            {
                return i;
            }
        }
        return -1;
    }

    internal bool typeResolutionHasProperty(TypeResolution r)
    {
        switch (r.propertyName)
        {
            case TypeSystemPropertyName.Type:
                return valueSymbolLinks.Get((Symbol)r.target).resolvedType != null;
            case TypeSystemPropertyName.DeclaredType:
                return typeAliasLinks.Get((Symbol)r.target).declaredType != null;
            case TypeSystemPropertyName.ResolvedTypeArguments:
                return ((Type)r.target).AsTypeReference().resolvedTypeArguments != null;
            case TypeSystemPropertyName.ResolvedBaseTypes:
                return ((Type)r.target).AsInterfaceType().baseTypesResolved;
            case TypeSystemPropertyName.ResolvedBaseConstructorType:
                return ((Type)r.target).AsInterfaceType().resolvedBaseConstructorType != null;
            case TypeSystemPropertyName.ResolvedReturnType:
                return ((Signature)r.target).resolvedReturnType != null;
            case TypeSystemPropertyName.ResolvedBaseConstraint:
                return ((Type)r.target).AsConstrainedType().resolvedBaseConstraint != null;
            case TypeSystemPropertyName.InitializerIsUndefined:
                return (nodeLinks.Get((Node)r.target).flags & NodeCheckFlags.InitializerIsUndefinedComputed) != 0;
            case TypeSystemPropertyName.WriteType:
                return valueSymbolLinks.Get((Symbol)r.target).getWriteType() != null;
            case TypeSystemPropertyName.AliasTarget:
                return aliasSymbolLinks.Get((Symbol)r.target).aliasTarget != null;
        }
        throw new InvalidOperationException("Unhandled case in typeResolutionHasProperty");
    }

    internal Type reportCircularityError(Symbol symbol)
    {
        var declaration = symbol.ValueDeclaration();
        // Check if variable has type annotation that circularly references the variable itself
        if (declaration != null)
        {
            if (declaration.Type() != null)
            {
                error(symbol.ValueDeclaration(), Diagnostics.X_0_is_referenced_directly_or_indirectly_in_its_own_type_annotation, symbolToString(symbol));
                return errorType;
            }
            // Check if variable has initializer that circularly references the variable itself
            if (noImplicitAny && (!AstUtil.IsParameterDeclaration(declaration) || declaration.Initializer() != null))
            {
                error(symbol.ValueDeclaration(), Diagnostics.X_0_implicitly_has_type_any_because_it_does_not_have_a_type_annotation_and_is_referenced_directly_or_indirectly_in_its_own_initializer, symbolToString(symbol));
            }
        }
        else if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            var node = getDeclarationOfAliasSymbol(symbol);
            if (node != null)
            {
                error(node, Diagnostics.Circular_definition_of_import_alias_0, symbolToString(symbol));
            }
        }
        // Circularities could also result from parameters in function expressions that end up
        // having themselves as contextual types following type argument inference. In those cases
        // we have already reported an implicit any error so we don't report anything here.
        return anyType;
    }

    internal Symbol[] getPropertiesOfType(Type t)
    {
        t = getReducedApparentType(t);
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            return getPropertiesOfUnionOrIntersectionType(t);
        }
        return getPropertiesOfObjectType(t);
    }

    internal Symbol[] getPropertiesOfObjectType(Type t)
    {
        if ((t.flags & TypeFlags.Object) != 0)
        {
            return resolveStructuredTypeMembers(t).getProperties();
        }
        return null;
    }

    // For classes and interfaces, the layout properties of the type are uninstantiated symbols from
    // the shared member layout. When operations only process the declaration, flags, and/or name
    // of members (and not their type), using the layout properties helps defer instantiation of
    // the members. For example, `keyof T` can be computed entirely from layout properties.
    internal Symbol[] getLayoutPropertiesOfType(Type t)
    {
        t = getReducedApparentType(t);
        var lazy = getLazyStateOfType(t);
        if (lazy == null)
        {
            return getPropertiesOfType(t);
        }
        var layout = lazy.layout;
        if (layout.layoutProperties == null)
        {
            var props = new Symbol[layout.Len()];
            for (var i = 0; i < props.Length; i++)
            {
                props[i] = layout.SymbolAt(i);
            }
            layout.layoutProperties = props;
        }
        return layout.layoutProperties;
    }

    internal int getPropertyCountOfType(Type t)
    {
        t = getReducedApparentType(t);
        var lazy = getLazyStateOfType(t);
        if (lazy != null)
        {
            return lazy.layout.Len();
        }
        return len(getPropertiesOfType(t));
    }

    internal LazyState getLazyStateOfType(Type t)
    {
        if ((t.flags & TypeFlags.Object) != 0)
        {
            return resolveStructuredTypeMembers(t).getLazyState();
        }
        return null;
    }

    internal Symbol[] getPropertiesOfUnionOrIntersectionType(Type t)
    {
        var d = t.AsUnionOrIntersectionType();
        if (d.resolvedProperties == null)
        {
            var checkedNames = new Set<string>();
            var props = new List<Symbol>();
            var types = d.types;
            if ((t.flags & TypeFlags.Union) != 0)
            {
                // Find the constituent type of the union with the fewest properties and no index signature. This type will be used
                // as the representative for checking properties of the union, as all properties must be present in all constituent types.
                Type smallestType = null;
                var smallestPropertyCount = 0;
                foreach (var current in d.types)
                {
                    if (len(getIndexInfosOfType(current)) == 0)
                    {
                        var count = getPropertyCountOfType(current);
                        if (smallestType == null || count < smallestPropertyCount)
                        {
                            smallestType = current;
                            smallestPropertyCount = count;
                            if (count == 0)
                            {
                                break;
                            }
                        }
                    }
                }
                if (smallestType != null)
                {
                    types = [smallestType];
                }
            }
            foreach (var current in types)
            {
                foreach (var prop in getPropertiesOfType(current) ?? [])
                {
                    if (!checkedNames.Has(prop.Name()))
                    {
                        checkedNames.Add(prop.Name());
                        var combinedProp = getPropertyOfUnionOrIntersectionType(t, prop.Name(), (t.flags & TypeFlags.Intersection) != 0 /*skipObjectFunctionPropertyAugment*/);
                        if (combinedProp != null)
                        {
                            props.Add(combinedProp);
                        }
                    }
                }
            }
            d.resolvedProperties = props.ToArray();
        }
        return d.resolvedProperties;
    }

    internal Symbol getPropertyOfType(Type t, string name) =>
        getPropertyOfTypeEx(t, name, false /*skipObjectFunctionPropertyAugment*/, false /*includeTypeOnlyMembers*/);

    /**
     * Return the symbol for the property with the given name in the given type. Creates synthetic union properties when
     * necessary, maps primitive types and type parameters are to their apparent types, and augments with properties from
     * Object and Function as appropriate.
     *
     * @param type a type to look up property from
     * @param name a name of property to look up in a given type
     */
    internal Symbol getPropertyOfTypeEx(Type t, string name, bool skipObjectFunctionPropertyAugment, bool includeTypeOnlyMembers)
    {
        t = getReducedApparentType(t);
        if ((t.flags & TypeFlags.Object) != 0)
        {
            if ((t.objectFlags & ObjectFlags.MembersResolved) == 0 && len(resolvingObjectTypeStack) != 0)
            {
                var declared = getDeclaredPropertyOfResolvingType(t, name);
                if (declared != null)
                {
                    return declared;
                }
            }
            var resolved = resolveStructuredTypeMembers(t);
            var symbol = resolved.getMember(name);
            if (symbol != null)
            {
                if (!includeTypeOnlyMembers && t.symbol != null && (t.symbol.Flags() & SymbolFlags.ValueModule) != 0 && moduleSymbolLinks.Get(t.symbol).typeOnlyExportStarMap?.GetValueOrDefault(name) != null)
                {
                    // If this is the type of a module, `resolved.members.get(name)` might have effectively skipped over
                    // an `export type * from './foo'`, leaving `symbolIsValue` unable to see that the symbol is being
                    // viewed through a type-only export.
                    return null;
                }
                if (symbolIsValueEx(symbol, includeTypeOnlyMembers))
                {
                    return symbol;
                }
            }
            if (skipObjectFunctionPropertyAugment)
            {
                return null;
            }
            Type functionType = null;
            if (t == anyFunctionType)
            {
                functionType = globalFunctionType;
            }
            else if (len(resolved.CallSignatures()) != 0)
            {
                functionType = globalCallableFunctionType;
            }
            else if (len(resolved.ConstructSignatures()) != 0)
            {
                functionType = globalNewableFunctionType;
            }
            if (functionType != null)
            {
                symbol = getPropertyOfObjectType(functionType, name);
                if (symbol != null)
                {
                    return symbol;
                }
            }
            return getPropertyOfObjectType(globalObjectType, name);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            var prop = getPropertyOfUnionOrIntersectionType(t, name, true /*skipObjectFunctionPropertyAugment*/);
            if (prop != null)
            {
                return prop;
            }
            if (!skipObjectFunctionPropertyAugment)
            {
                return getPropertyOfUnionOrIntersectionType(t, name, skipObjectFunctionPropertyAugment);
            }
            return null;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return getPropertyOfUnionOrIntersectionType(t, name, skipObjectFunctionPropertyAugment);
        }
        return null;
    }

    // We allow accessing declared members of a class or interface while building its member layout. This
    // means that base classes of a class or interface can access members declared in the class or interface
    // during its resolution without causing a circularity error. Members resolved by this function are
    // eventually propagated into the resolved members of the class or interface.
    internal Symbol getDeclaredPropertyOfResolvingType(Type t, string name)
    {
        for (var i = len(resolvingObjectTypeStack) - 1; i >= 0; i--)
        {
            if (resolvingObjectTypeStack[i].t == t)
            {
                var resolved = resolvingObjectTypeStack[i].resolvedMembers.Get(name);
                if (resolved == null)
                {
                    var declared = resolveDeclaredMembers(CheckerUtil.getTargetType(t));
                    var symbol = declared is TupleType tuple && tuple.findDeclaredMember(name) is >= 0 and var index ? tuple.getDeclaredMemberAt(index) : declared.declaredMembers.Get(name);
                    if (symbol != null && isNamedMember(symbol, name))
                    {
                        resolved = instantiateSymbol(symbol, resolvingObjectTypeStack[i].mapper);
                    }
                    else
                    {
                        foreach (var baseType in resolvingObjectTypeStack[i].baseTypes ?? [])
                        {
                            var baseSymbol = getPropertyOfTypeEx(baseType, name, true, false);
                            if (baseSymbol != null && !isStaticPrivateIdentifierProperty(baseSymbol))
                            {
                                resolved = baseSymbol;
                                break;
                            }
                        }
                    }
                    if (resolved != null)
                    {
                        if (resolvingObjectTypeStack[i].resolvedMembers == null)
                        {
                            resolvingObjectTypeStack[i].resolvedMembers = AstUtil.NewSymbolTableWithCapacity(1);
                        }
                        resolvingObjectTypeStack[i].resolvedMembers.Set(name, resolved);
                    }
                }
                return resolved;
            }
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    // Looks up a value member on a non-mapped object type whose members are already resolved,
    // matching getPropertyOfTypeEx(t, name, skipObjectFunctionPropertyAugment, false).
    // Reports false when full lookup is needed (unresolved, mapped, or value-module types,
    // symbols without SymbolFlagsValue, or missing members when Object/Function augmentation applies).
    internal static (Symbol, bool) getValueMemberOfResolvedObjectType(Type t, string name, bool skipObjectFunctionPropertyAugment)
    {
        if (t.flags != TypeFlags.Object || (t.objectFlags & (ObjectFlags.Mapped | ObjectFlags.MembersResolved)) != ObjectFlags.MembersResolved ||
            t.symbol != null && (t.symbol.Flags() & SymbolFlags.ValueModule) != 0)
        {
            return (null, false);
        }
        var prop = t.AsStructuredType().getMember(name);
        if (prop == null)
        {
            return (null, skipObjectFunctionPropertyAugment);
        }
        return (prop, (prop.Flags() & SymbolFlags.Value) != 0);
    }
}

public sealed partial class Checker
{
    // Return the type of the given property in the given type, or nil if no such property exists
    internal Type getTypeOfPropertyOfType(Type t, string name)
    {
        var prop = getPropertyOfType(t, name);
        if (prop != null)
        {
            return getTypeOfSymbol(prop);
        }
        return null;
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 28797-31570: property comparison, normalized and
// simplified types, linked-reference marking, external emit helpers, promised types, mapped type modifiers, optional
// and falsy types, template literal and string mapping types, contextual typing of expressions, effective call
// arguments, decorator call signatures).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Ternary compareProperties(Symbol sourceProp, Symbol targetProp, Func<Type, Type, Ternary> compareTypes)
    {
        // Two members are considered identical when
        // - they are public properties with identical names, optionality, and types,
        // - they are private or protected properties originating in the same declaration and having identical types
        if (sourceProp == targetProp)
        {
            return Ternary.True;
        }
        var sourcePropAccessibility = getDeclarationModifierFlagsFromSymbol(sourceProp) & ModifierFlags.NonPublicAccessibilityModifier;
        var targetPropAccessibility = getDeclarationModifierFlagsFromSymbol(targetProp) & ModifierFlags.NonPublicAccessibilityModifier;
        if (sourcePropAccessibility != targetPropAccessibility)
        {
            return Ternary.False;
        }
        if (sourcePropAccessibility != ModifierFlags.None)
        {
            if (getTargetSymbol(sourceProp) != getTargetSymbol(targetProp))
            {
                return Ternary.False;
            }
        }
        else
        {
            if ((sourceProp.Flags() & SymbolFlags.Optional) != (targetProp.Flags() & SymbolFlags.Optional))
            {
                return Ternary.False;
            }
        }
        if (isReadonlySymbol(sourceProp) != isReadonlySymbol(targetProp))
        {
            return Ternary.False;
        }
        return compareTypes(getNonMissingTypeOfSymbol(sourceProp), getNonMissingTypeOfSymbol(targetProp));
    }
}

public static partial class CheckerUtil
{
    internal static Ternary compareTypesEqual(Type s, Type t)
    {
        if (s == t)
        {
            return Ternary.True;
        }
        return Ternary.False;
    }
}

public sealed partial class Checker
{
    internal void markPropertyAsReferenced(Symbol prop, Node nodeForCheckWriteOnly, bool isSelfTypeAccess)
    {
        if ((prop.Flags() & SymbolFlags.ClassMember) == 0 || prop.ValueDeclaration() == null)
        {
            return;
        }
        var hasPrivateModifier = AstUtil.HasModifier(prop.ValueDeclaration(), ModifierFlags.Private);
        var hasPrivateIdentifier = prop.ValueDeclaration().Name() != null && AstUtil.IsPrivateIdentifier(prop.ValueDeclaration().Name());
        if (!hasPrivateModifier && !hasPrivateIdentifier)
        {
            return;
        }
        if (nodeForCheckWriteOnly != null && AstUtil.IsWriteOnlyAccess(nodeForCheckWriteOnly) && (prop.Flags() & SymbolFlags.SetAccessor) == 0)
        {
            return;
        }
        if (isSelfTypeAccess)
        {
            // Find any FunctionLikeDeclaration because those create a new 'this' binding. But this should only matter for methods (or getters/setters).
            var containingMethod = AstUtil.FindAncestor(nodeForCheckWriteOnly, AstUtil.IsFunctionLikeDeclaration);
            if (containingMethod != null && containingMethod.Symbol() == prop)
            {
                return;
            }
        }
        var target = prop;
        if ((prop.CheckFlags() & CheckFlags.Instantiated) != 0)
        {
            target = valueSymbolLinks.Get(prop).target;
        }
        symbolReferenceLinks.Get(target).referenceKinds |= SymbolFlags.All;
    }

    internal Symbol[] expandSignatureParametersWithTupleMembers(Signature signature, TypeReference restType, int restIndex, Symbol restSymbol)
    {
        var elementTypes = getTypeArguments(restType.AsType());
        var elementInfos = restType.TargetTupleType().elementInfos;
        var associatedNames = getUniqAssociatedNamesFromTupleType(restType, restSymbol);
        var expanded = new List<Symbol>(restIndex + len(elementTypes));
        for (var j = 0; j < restIndex; j++)
        {
            expanded.Add(signature.parameters[j]);
        }
        for (var i = 0; i < elementTypes.Length; i++)
        {
            var t = elementTypes[i];
            var flags = elementInfos[i].flags;
            var checkFlags = CheckFlags.None;
            if ((flags & ElementFlags.Variable) != 0)
            {
                checkFlags = CheckFlags.RestParameter;
            }
            else if ((flags & ElementFlags.Optional) != 0)
            {
                checkFlags = CheckFlags.OptionalParameter;
            }
            var symbol = newSymbolEx(SymbolFlags.FunctionScopedVariable, associatedNames[i], checkFlags);
            ref var links = ref valueSymbolLinks.Get(symbol);
            if ((flags & ElementFlags.Rest) != 0)
            {
                links.resolvedType = createArrayType(t);
            }
            else
            {
                links.resolvedType = t;
            }
            expanded.Add(symbol);
        }
        return expanded.ToArray();
    }

    internal string[] getUniqAssociatedNamesFromTupleType(TypeReference t, Symbol restSymbol)
    {
        var elementInfos = t.TargetTupleType().elementInfos;
        var names = new string[len(elementInfos)];
        var counters = new Dictionary<string, int>();
        for (var i = 0; i < len(elementInfos); i++)
        {
            names[i] = getTupleElementLabel(elementInfos[i], restSymbol, i);
            // count duplicates using negative values
            CollectionsMarshal.GetValueRefOrAddDefault(counters, names[i], out _)--;
        }
        for (var i = 0; i < names.Length; i++)
        {
            var name = names[i];
            if (counters.GetValueOrDefault(name) == -1)
            {
                continue;
            }
            while (true)
            {
                if (counters.GetValueOrDefault(name) < 0)
                {
                    // switch to a positive suffix counter
                    counters[name] = 0;
                }
                CollectionsMarshal.GetValueRefOrAddDefault(counters, name, out _)++;
                var candidateName = name + "_" + counters[name].ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (counters.GetValueOrDefault(candidateName) == 0)
                {
                    names[i] = candidateName;
                    break;
                }
            }
        }
        return names;
    }
}

public static partial class CheckerUtil
{
    internal static bool hasRestParameter(Node signature)
    {
        var last = CoreUtil.LastOrNil(signature.Parameters());
        return last != null && isRestParameter(last);
    }

    internal static bool isRestParameter(Node param) => param.AsParameterDeclaration().DotDotDotToken != null;

    internal static string getNameFromIndexInfo(IndexInfo info)
    {
        if (info.declaration != null)
        {
            return ScannerUtil.DeclarationNameToString(info.declaration.Parameters()[0].Name());
        }
        return "x";
    }
}

public sealed partial class Checker
{
    internal bool isUnknownLikeUnionType(Type t)
    {
        if (strictNullChecks && (t.flags & TypeFlags.Union) != 0)
        {
            if ((t.objectFlags & ObjectFlags.IsUnknownLikeUnionComputed) == 0)
            {
                t.objectFlags |= ObjectFlags.IsUnknownLikeUnionComputed;
                var types = t.Types();
                if (types.Length >= 3 && (types[0].flags & TypeFlags.Undefined) != 0 && (types[1].flags & TypeFlags.Null) != 0 && CoreUtil.Some(types, IsEmptyAnonymousObjectType))
                {
                    t.objectFlags |= ObjectFlags.IsUnknownLikeUnion;
                }
            }
            return (t.objectFlags & ObjectFlags.IsUnknownLikeUnion) != 0;
        }
        return false;
    }

    // Return true the given type is a primitive union type where no two literal type constituents are
    // comparable. Specifically, that means (a) the union doesn't contain literals from different enum
    // types, and (b) the union doesn't contain both enum literals and string or number literals.
    internal bool isUniformUnionType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.PrimitiveUnion) != 0)
        {
            if ((t.objectFlags & ObjectFlags.IsUniformEnumComputed) == 0)
            {
                t.objectFlags |= ObjectFlags.IsUniformEnumComputed | CoreUtil.IfElse(computeIsUniformUnionType(t.Types()), ObjectFlags.IsUniformEnum, ObjectFlags.None);
            }
            return (t.objectFlags & ObjectFlags.IsUniformEnum) != 0;
        }
        return false;
    }

    internal bool computeIsUniformUnionType(Type[] types)
    {
        Symbol enumSymbol = null;
        var hasStringOrNumberLiteral = false;
        foreach (var t in types)
        {
            if ((t.flags & TypeFlags.EnumLike) != 0)
            {
                if (hasStringOrNumberLiteral)
                {
                    return false;
                }
                var parent = getParentOfSymbol(t.symbol);
                if (enumSymbol == null)
                {
                    enumSymbol = parent;
                }
                else if (enumSymbol != parent)
                {
                    return false;
                }
            }
            else if ((t.flags & TypeFlags.StringOrNumberLiteral) != 0)
            {
                if (enumSymbol != null)
                {
                    return false;
                }
                hasStringOrNumberLiteral = true;
            }
        }
        return true;
    }

    internal bool containsUndefinedType(Type t)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            t = t.Types()[0];
        }
        return (t.flags & TypeFlags.Undefined) != 0;
    }

    internal bool typeHasCallOrConstructSignatures(Type t) =>
        (t.flags & TypeFlags.StructuredType) != 0 && len(resolveStructuredTypeMembers(t).getSignatures()) != 0;

    internal Type getNormalizedType(Type t, bool writing)
    {
        while (true)
        {
            Type n;
            if (isFreshLiteralType(t))
            {
                n = t.AsLiteralType().regularType;
            }
            else if (isGenericTupleType(t))
            {
                n = getNormalizedTupleType(t, writing);
            }
            else if ((t.objectFlags & ObjectFlags.Reference) != 0)
            {
                if (t.AsTypeReference().node != null)
                {
                    n = createTypeReference(t.Target(), getTypeArguments(t));
                }
                else
                {
                    n = getSingleBaseForNonAugmentingSubtype(t);
                    if (n == null)
                    {
                        n = t;
                    }
                }
            }
            else if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
            {
                n = getNormalizedUnionOrIntersectionType(t, writing);
            }
            else if ((t.flags & TypeFlags.Substitution) != 0)
            {
                if (writing)
                {
                    n = t.AsSubstitutionType().baseType;
                }
                else
                {
                    n = getSubstitutionIntersection(t);
                }
            }
            else if ((t.flags & TypeFlags.Simplifiable) != 0)
            {
                n = getSimplifiedType(t, writing);
            }
            else
            {
                return t;
            }
            if (n == t)
            {
                return n;
            }
            t = n;
        }
    }

    internal Type getSimplifiedType(Type t, bool writing)
    {
        if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            return getSimplifiedIndexedAccessType(t, writing);
        }
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            return getSimplifiedConditionalType(t, writing);
        }
        if ((t.flags & TypeFlags.Index) != 0)
        {
            return getSimplifiedIndexType(t);
        }
        return t;
    }

    internal Type getSimplifiedIndexType(Type t)
    {
        var target = t.AsIndexType().target;
        if (isGenericMappedType(target) && getNameTypeFromMappedType(target) != null && !isMappedTypeWithKeyofConstraintDeclaration(target))
        {
            return getIndexTypeForMappedType(target, IndexFlags.None);
        }
        return t;
    }

    // Transform an indexed access to a simpler form, if possible. Return the simpler form, or return
    // the type itself if no transformation is possible. The writing flag indicates that the type is
    // the target of an assignment.
    internal Type getSimplifiedIndexedAccessType(Type t, bool writing)
    {
        var key = new CachedTypeKey { kind = CoreUtil.IfElse(writing, CachedTypeKind.IndexedAccessForWriting, CachedTypeKind.IndexedAccessForReading), typeId = t.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return CoreUtil.IfElse(cached == circularConstraintType, t, cached);
        }
        cachedTypes[key] = t;
        var result = getSimplifiedIndexedAccessTypeWorker(t, writing);
        if (result != t)
        {
            // If the simplification is a union type that includes t, remove t from the type.
            result = removeType(result, t);
            cachedTypes[key] = result;
        }
        return result;
    }

    internal Type getSimplifiedIndexedAccessTypeWorker(Type t, bool writing)
    {
        // We recursively simplify the object type as it may in turn be an indexed access type. For example, with
        // '{ [P in T]: { [Q in U]: number } }[T][U]' we want to first simplify the inner indexed access type.
        var objectType = getSimplifiedType(t.AsIndexedAccessType().objectType, writing);
        var indexType = getSimplifiedType(t.AsIndexedAccessType().indexType, writing);
        // T[A | B] -> T[A] | T[B] (reading)
        // T[A | B] -> T[A] & T[B] (writing)
        var distributedOverIndex = distributeObjectOverIndexType(objectType, indexType, writing);
        if (distributedOverIndex != null)
        {
            return distributedOverIndex;
        }
        // Only do the inner distributions if the index can no longer be instantiated to cause index distribution again
        if ((indexType.flags & TypeFlags.Instantiable) == 0)
        {
            // (T | U)[K] -> T[K] | U[K] (reading)
            // (T | U)[K] -> T[K] & U[K] (writing)
            // (T & U)[K] -> T[K] & U[K]
            var distributedOverObject = distributeIndexOverObjectType(objectType, indexType, writing);
            if (distributedOverObject != null)
            {
                return distributedOverObject;
            }
        }
        // So ultimately (reading):
        // ((A & B) | C)[K1 | K2] -> ((A & B) | C)[K1] | ((A & B) | C)[K2] -> (A & B)[K1] | C[K1] | (A & B)[K2] | C[K2] -> (A[K1] & B[K1]) | C[K1] | (A[K2] & B[K2]) | C[K2]
        // A generic tuple type indexed by a number exists only when the index type doesn't select a
        // fixed element. We simplify to either the combined type of all elements (when the index type
        // the actual number type) or to the combined type of all non-fixed elements.
        if (isGenericTupleType(objectType) && (indexType.flags & TypeFlags.NumberLike) != 0)
        {
            var elementType = getElementTypeOfSliceOfTupleType(objectType, CoreUtil.IfElse((indexType.flags & TypeFlags.Number) != 0, 0, objectType.TargetTupleType().fixedLength), 0 /*endSkipCount*/, writing, false);
            if (elementType != null)
            {
                return elementType;
            }
        }
        // If the object type is a mapped type { [P in K]: E }, where K is generic, or { [P in K as N]: E }, where
        // K is generic and N is assignable to P, instantiate E using a mapper that substitutes the index type for P.
        // For example, for an index access { [P in K]: Box<T[P]> }[X], we construct the type Box<T[X]>.
        if (isGenericMappedType(objectType))
        {
            if (getMappedTypeNameTypeKind(objectType) != MappedTypeNameTypeKind.Remapping)
            {
                return mapType(substituteIndexedMappedType(objectType, t.AsIndexedAccessType().indexType), t => getSimplifiedType(t, writing));
            }
        }
        return t;
    }

    internal Type distributeObjectOverIndexType(Type objectType, Type indexType, bool writing)
    {
        // T[A | B] -> T[A] | T[B] (reading)
        // T[A | B] -> T[A] & T[B] (writing)
        if ((indexType.flags & TypeFlags.Union) != 0)
        {
            var types = CoreUtil.Map(indexType.Types(), t => getSimplifiedType(getIndexedAccessType(objectType, t), writing));
            if (writing)
            {
                return getIntersectionType(types);
            }
            return getUnionType(types);
        }
        return null;
    }

    internal Type distributeIndexOverObjectType(Type objectType, Type indexType, bool writing)
    {
        // (T | U)[K] -> T[K] | U[K] (reading)
        // (T | U)[K] -> T[K] & U[K] (writing)
        // (T & U)[K] -> T[K] & U[K]
        if ((objectType.flags & TypeFlags.Union) != 0 || (objectType.flags & TypeFlags.Intersection) != 0 && !shouldDeferIndexType(objectType, IndexFlags.None))
        {
            var types = CoreUtil.Map(objectType.Types(), t => getSimplifiedType(getIndexedAccessType(t, indexType), writing));
            if ((objectType.flags & TypeFlags.Intersection) != 0 || writing)
            {
                return getIntersectionType(types);
            }
            return getUnionType(types);
        }
        return null;
    }

    internal Type getSimplifiedConditionalType(Type t, bool writing)
    {
        var key = new CachedTypeKey { kind = CoreUtil.IfElse(writing, CachedTypeKind.SimplifiedConditionalTypeForWriting, CachedTypeKind.SimplifiedConditionalTypeForReading), typeId = t.id };
        if (cachedTypes.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var result = getSimplifiedConditionalTypeWorker(t, writing);
        cachedTypes[key] = result;
        return result;
    }

    internal Type getSimplifiedConditionalTypeWorker(Type t, bool writing)
    {
        var checkType = t.AsConditionalType().checkType;
        var extendsType = t.AsConditionalType().extendsType;
        var trueType = getTrueTypeFromConditionalType(t);
        var falseType = getFalseTypeFromConditionalType(t);
        // Simplifications for types of the form `T extends U ? T : never` and `T extends U ? never : T`.
        if ((falseType.flags & TypeFlags.Never) != 0 && getActualTypeVariable(trueType) == getActualTypeVariable(checkType))
        {
            if ((checkType.flags & TypeFlags.Any) != 0 || isTypeAssignableTo(getRestrictiveInstantiation(checkType), getRestrictiveInstantiation(extendsType)))
            {
                return getSimplifiedType(trueType, writing);
            }
            else if (isIntersectionEmpty(checkType, extendsType))
            {
                return neverType;
            }
        }
        else if ((trueType.flags & TypeFlags.Never) != 0 && getActualTypeVariable(falseType) == getActualTypeVariable(checkType))
        {
            if ((checkType.flags & TypeFlags.Any) == 0 && isTypeAssignableTo(getRestrictiveInstantiation(checkType), getRestrictiveInstantiation(extendsType)))
            {
                return neverType;
            }
            else if ((checkType.flags & TypeFlags.Any) != 0 || isIntersectionEmpty(checkType, extendsType))
            {
                return getSimplifiedType(falseType, writing);
            }
        }
        return t;
    }

    // Invokes union simplification logic to determine if an intersection is considered empty as a union constituent
    internal bool isIntersectionEmpty(Type type1, Type type2) =>
        (getUnionType([intersectTypes(type1, type2), neverType]).flags & TypeFlags.Never) != 0;

    internal Type getSimplifiedTypeOrConstraint(Type t)
    {
        var simplified = getSimplifiedType(t, false /*writing*/);
        if (simplified != t)
        {
            return simplified;
        }
        return getConstraintOfType(t);
    }

    internal Type getNormalizedUnionOrIntersectionType(Type t, bool writing)
    {
        var reduced = getReducedType(t);
        if (reduced != t)
        {
            return reduced;
        }
        if ((t.flags & TypeFlags.Intersection) != 0 && shouldNormalizeIntersection(t))
        {
            // Normalization handles cases like
            // Partial<T>[K] & ({} | null) ==>
            // Partial<T>[K] & {} | Partial<T>[K} & null ==>
            // (T[K] | undefined) & {} | (T[K] | undefined) & null ==>
            // T[K] & {} | undefined & {} | T[K] & null | undefined & null ==>
            // T[K] & {} | T[K] & null
            var types = t.Types();
            var normalizedTypes = CoreUtil.SameMap(types, (c: this, writing), static (st, u) => st.c.getNormalizedType(u, st.writing)); // state: no closure per call
            if (!CoreUtil.Same(normalizedTypes, types))
            {
                return getIntersectionType(normalizedTypes);
            }
        }
        return t;
    }

    internal bool shouldNormalizeIntersection(Type t)
    {
        var hasInstantiable = false;
        var hasNullableOrEmpty = false;
        foreach (var u in t.Types() ?? [])
        {
            hasInstantiable = hasInstantiable || (u.flags & TypeFlags.Instantiable) != 0;
            hasNullableOrEmpty = hasNullableOrEmpty || (u.flags & TypeFlags.Nullable) != 0 || IsEmptyAnonymousObjectType(u);
            if (hasInstantiable && hasNullableOrEmpty)
            {
                return true;
            }
        }
        return false;
    }

    internal Type getNormalizedTupleType(Type t, bool writing)
    {
        var elements = getElementTypes(t);
        var normalizedElements = CoreUtil.SameMap(elements, t =>
        {
            if ((t.flags & TypeFlags.Simplifiable) != 0)
            {
                return getSimplifiedType(t, writing);
            }
            return t;
        });
        if (!CoreUtil.Same(elements, normalizedElements))
        {
            return createNormalizedTupleType(t.Target(), normalizedElements);
        }
        return t;
    }

    internal Type getSingleBaseForNonAugmentingSubtype(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Reference) == 0 || (t.Target().objectFlags & ObjectFlags.ClassOrInterface) == 0)
        {
            return null;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.EquivalentBaseType, typeId = t.id };
        if ((t.objectFlags & ObjectFlags.IdenticalBaseTypeCalculated) != 0)
        {
            return cachedTypes.GetValueOrDefault(key);
        }
        t.objectFlags |= ObjectFlags.IdenticalBaseTypeCalculated;
        var target = t.Target();
        if ((target.objectFlags & ObjectFlags.Class) != 0)
        {
            var baseTypeNode = getBaseTypeNodeOfClass(target);
            // A base type expression may circularly reference the class itself (e.g. as an argument to function call), so we only
            // check for base types specified as simple qualified names.
            if (baseTypeNode != null && !AstUtil.IsIdentifier(baseTypeNode.Expression()) && !AstUtil.IsPropertyAccessExpression(baseTypeNode.Expression()))
            {
                return null;
            }
        }
        var bases = getBaseTypes(target);
        if (len(bases) != 1)
        {
            return null;
        }
        if (getMembersOfSymbol(t.symbol).Len() != 0)
        {
            // If the interface has any members, they may subtype members in the base, so we should do a full structural comparison
            return null;
        }
        Type instantiatedBase;
        var typeParameters = target.AsInterfaceType().TypeParameters();
        if (len(typeParameters) == 0)
        {
            instantiatedBase = bases[0];
        }
        else
        {
            instantiatedBase = instantiateType(bases[0], newTypeMapper(typeParameters, getTypeArguments(t)[..typeParameters.Length]));
        }
        if (len(getTypeArguments(t)) > len(typeParameters))
        {
            instantiatedBase = getTypeWithThisArgument(instantiatedBase, CoreUtil.LastOrNil(getTypeArguments(t)), false);
        }
        cachedTypes[key] = instantiatedBase;
        return instantiatedBase;
    }

    internal Type getModifiersTypeFromMappedType(Type t)
    {
        var m = t.AsMappedType();
        if (m.modifiersType == null)
        {
            if (isMappedTypeWithKeyofConstraintDeclaration(t))
            {
                // If the constraint declaration is a 'keyof T' node, the modifiers type is T. We check
                // AST nodes here because, when T is a non-generic type, the logic below eagerly resolves
                // 'keyof T' to a literal union type and we can't recover T from that type.
                m.modifiersType = instantiateType(getTypeFromTypeNode(getConstraintDeclarationForMappedType(t).Type()), m.mapper);
            }
            else
            {
                // Otherwise, get the declared constraint type, and if the constraint type is a type parameter,
                // get the constraint of that type parameter. If the resulting type is an indexed type 'keyof T',
                // the modifiers type is T. Otherwise, the modifiers type is unknown.
                var declaredType = getTypeFromMappedTypeNode(m.declaration.AsNode());
                var constraint = getConstraintTypeFromMappedType(declaredType);
                var extendedConstraint = constraint;
                if (constraint != null && (constraint.flags & TypeFlags.TypeParameter) != 0)
                {
                    extendedConstraint = getConstraintOfTypeParameter(getNonDistributedTypeParameter(constraint));
                }
                if (extendedConstraint != null && (extendedConstraint.flags & TypeFlags.Index) != 0)
                {
                    m.modifiersType = instantiateType(extendedConstraint.AsIndexType().target, m.mapper);
                }
                else
                {
                    m.modifiersType = unknownType;
                }
            }
        }
        return m.modifiersType;
    }

    internal Type extractTypesOfKind(Type t, TypeFlags kind) => filterType(t, kind, static (kind, t) => (t.flags & kind) != 0);

    internal Type getRegularTypeOfObjectLiteral(Type t)
    {
        if (!(isObjectLiteralType(t) && (t.objectFlags & ObjectFlags.FreshLiteral) != 0))
        {
            return t;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.RegularObjectLiteral, typeId = t.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var resolved = resolveStructuredTypeMembers(t);
        var members = transformTypeOfMembers(t, getRegularTypeOfObjectLiteral);
        var regular = newAnonymousType(t.symbol, members, resolved.CallSignatures(), resolved.ConstructSignatures(), resolved.getIndexInfos());
        regular.flags = resolved.flags;
        regular.objectFlags |= resolved.objectFlags & ~ObjectFlags.FreshLiteral;
        cachedTypes[key] = regular;
        return regular;
    }

    internal SymbolTable transformTypeOfMembers(Type t, Func<Type, Type> f)
    {
        var members = AstUtil.NewSymbolTable();
        foreach (var p in getPropertiesOfObjectType(t) ?? [])
        {
            var property = p;
            var original = getTypeOfSymbol(property);
            var updated = f(original);
            if (updated != original)
            {
                property = createSymbolWithType(property, updated);
            }
            members.Set(property.Name(), property);
        }
        return members;
    }

    internal void markLinkedReferences(Node location, ReferenceHint hint, Symbol propSymbol, Type parentType)
    {
        if (!canCollectSymbolAliasAccessibilityData)
        {
            return;
        }
        if ((location.Flags & NodeFlags.Ambient) != 0 && !AstUtil.IsPropertySignatureDeclaration(location) && !AstUtil.IsPropertyDeclaration(location))
        {
            // References within types and declaration files are never going to contribute to retaining a JS import,
            // except for properties (which can be decorated).
            return;
        }
        switch (hint)
        {
            case ReferenceHint.Identifier:
                markIdentifierAliasReferenced(location);
                break;
            case ReferenceHint.Property:
                markPropertyAliasReferenced(location, propSymbol, parentType);
                break;
            case ReferenceHint.ExportAssignment:
                markExportAssignmentAliasReferenced(location);
                break;
            case ReferenceHint.Jsx:
                markJsxAliasReferenced(location);
                break;
            case ReferenceHint.ExportImportEquals:
                markImportEqualsAliasReferenced(location);
                break;
            case ReferenceHint.ExportSpecifier:
                markExportSpecifierAliasReferenced(location);
                break;
            case ReferenceHint.Decorator:
                markDecoratorAliasReferenced(location);
                break;
            case ReferenceHint.Unspecified:
                if ((location.Flags & NodeFlags.InWithStatement) != 0)
                {
                    // We cannot answer semantic questions within a with block, do not proceed any further
                    return;
                }
                if (AstUtil.IsJsxTagName(location) && isJsxIntrinsicTagName(location))
                {
                    return; // builtin JSX tag names aren't real type refs by most metrics, but are expressions, so must be filtered
                }
                if (AstUtil.IsIdentifier(location))
                {
                    // A shorthand property with an object-assignment-initializer (e.g. `{ s = 5 }`) is only valid inside a
                    // destructuring assignment target. When it appears in an ordinary object literal expression, the checker
                    // checks the initializer and never resolves the property name, so resolving it here would report a spurious
                    // "No value exists in scope for the shorthand property" diagnostic. Skip such names to match checking.
                    var parent = location.Parent;
                    if (AstUtil.IsShorthandPropertyAssignment(parent) &&
                        parent.Name() == location &&
                        parent.AsShorthandPropertyAssignment().ObjectAssignmentInitializer != null &&
                        !AstUtil.IsAssignmentTarget(parent.Parent))
                    {
                        return;
                    }
                    // DIVERGENCE: Go looks at the ancestors first, for every identifier. They only decide whether an identifier that
                    // would be marked is skipped after all, and nothing below applies to an identifier that is not marked.
                    //
                    // Identifiers in expression contexts are emitted, so we need to follow their referenced aliases and mark them as used
                    // Some non-expression identifiers are also treated as expression identifiers for this purpose, eg, `a` in `b = {a}` or `q` in `import r = q`
                    // This is the exception, rather than the rule - most non-expression identifiers are declaration names.
                    if (AstUtil.IsPropertyAccessExpression(parent) || // the LHS is left to checkPropertyAccessExpression, the RHS is a property lookup
                        AstUtil.IsQualifiedName(parent) && parent.AsQualifiedName().Left != location || // Only mark the LHS (the RHS is a property lookup)
                        !AstUtil.IsExpressionNode(location) && !AstUtil.IsShorthandPropertyAssignment(parent) ||
                        !shouldMarkIdentifierAliasReferenced(location))
                    {
                        return;
                    }
                    // Go: ast.FindManyAncestors with one function for each of the kinds. No node has two of them.
                    Node decorator = null;
                    Node forNode = null;
                    Node computedName = null;
                    Node heritageClause = null;
                    for (var n = parent; n != null; n = n.Parent)
                    {
                        switch (n.Kind)
                        {
                            case Kind.MetaProperty:
                                return; // identifiers in meta properties shouldn't be resolved, but are expressions, so must be filtered
                            case Kind.Decorator:
                                decorator ??= n;
                                break;
                            case Kind.ForInStatement:
                            case Kind.ForOfStatement:
                                forNode ??= n;
                                break;
                            case Kind.ComputedPropertyName:
                                computedName ??= n;
                                break;
                            case Kind.HeritageClause:
                                heritageClause ??= n;
                                break;
                        }
                    }
                    if (decorator != null)
                    {
                        // Decorators on nodes that cannot be decorated (e.g. class expressions, static blocks,
                        // `this` parameters) are never resolved during normal checking, so resolving them here would
                        // report spurious diagnostics. Only bail out for such invalid-position decorators; valid
                        // decorator expressions must still be resolved and marked for emit.
                        var decorated = decorator.Parent;
                        if (decorated != null && !AstUtil.NodeCanBeDecorated(legacyDecorators, decorated, decorated.Parent, decorated.Parent.Parent))
                        {
                            return;
                        }
                    }
                    // The right-hand side of a 'for-in'/'for-of' statement whose initializer is an empty variable
                    // declaration list (a grammar error, e.g. `for (var of X)`) is never checked, because the RHS
                    // is only checked while inferring the type of a variable declaration and there is none here.
                    // Resolving identifiers in the RHS here would report spurious diagnostics.
                    if (forNode != null)
                    {
                        var data = forNode.AsForInOrOfStatement();
                        if (AstUtil.IsVariableDeclarationList(data.Initializer) &&
                            data.Initializer.AsVariableDeclarationList().Declarations.Nodes.Length == 0 &&
                            data.Expression != null &&
                            (location == data.Expression || AstUtil.IsNodeDescendantOf(location, data.Expression)))
                        {
                            return;
                        }
                    }
                    if (computedName != null)
                    {
                        if (isInvalidComputedPropertyName(computedName))
                        {
                            return;
                        }
                    }
                    if (heritageClause != null)
                    {
                        // extends heritage clauses on interfaces are not expressions and are unchecked if they are
                        if (AstUtil.IsInterfaceDeclaration(heritageClause.Parent))
                        {
                            return;
                        }
                        // On a class, only the first `extends` type is resolved as a value (the base class); any
                        // additional `extends` types are grammar errors (e.g. `class C extends A extends B` or
                        // `class C extends A, B`) and are never resolved during checking.
                        if (AstUtil.IsClassLike(heritageClause.Parent) &&
                            heritageClause.AsHeritageClause().Token == Kind.ExtendsKeyword)
                        {
                            var firstExtends = AstUtil.GetClassExtendsHeritageElement(heritageClause.Parent);
                            if (firstExtends != null &&
                                location != firstExtends && !AstUtil.IsNodeDescendantOf(location, firstExtends))
                            {
                                return;
                            }
                        }
                    }
                    markIdentifierAliasReferenced(location);
                    return;
                }
                if (AstUtil.IsPropertyAccessOrQualifiedName(location))
                {
                    var topProp = location;
                    while (AstUtil.IsPropertyAccessOrQualifiedName(topProp))
                    {
                        // Names in an import type's qualifier (`ns.y` in `typeof import("./b").ns.y`) are exports of the imported module, not references to this file's imports
                        if (AstUtil.IsPartOfTypeNode(topProp) || isImportTypeQualifierPart(topProp) != null)
                        {
                            return;
                        }
                        topProp = topProp.Parent;
                    }
                    markPropertyAliasReferenced(location, null /*propSymbol*/, null /*parentType*/);
                    return;
                }
                if (AstUtil.IsExportAssignment(location))
                {
                    markExportAssignmentAliasReferenced(location);
                    return;
                }
                if (AstUtil.IsJsxOpeningLikeElement(location) || AstUtil.IsJsxOpeningFragment(location))
                {
                    markJsxAliasReferenced(location);
                    return;
                }
                if (AstUtil.IsImportEqualsDeclaration(location))
                {
                    if (isInternalModuleImportEqualsDeclaration(location) || checkExternalImportOrExportDeclaration(location))
                    {
                        markImportEqualsAliasReferenced(location);
                        return;
                    }
                    return;
                }
                if (AstUtil.IsExportSpecifier(location))
                {
                    markExportSpecifierAliasReferenced(location);
                    return;
                }
                if (!compilerOptions.EmitDecoratorMetadata.IsTrue())
                {
                    return;
                }
                if (!AstUtil.CanHaveDecorators(location) || !AstUtil.HasDecorators(location) || location.Modifiers() == null || !AstUtil.NodeCanBeDecorated(legacyDecorators, location, location.Parent, location.Parent.Parent))
                {
                    return;
                }

                markDecoratorAliasReferenced(location);
                return;
            default:
                throw new InvalidOperationException("Unhandled reference hint");
        }
    }
}

public static partial class CheckerUtil
{
    internal static bool isExportOrExportExpression(Node location) =>
        AstUtil.FindAncestor(location, n =>
        {
            var parent = n.Parent;
            if (parent != null)
            {
                if (AstUtil.IsAnyExportAssignment(parent))
                {
                    return parent.Expression() == n && AstUtil.IsEntityNameExpression(n);
                }
                if (AstUtil.IsExportSpecifier(parent))
                {
                    return parent.AsExportSpecifier().Name() == n || parent.PropertyName() == n;
                }
            }
            return false;
        }) != null;

    internal static bool shouldMarkIdentifierAliasReferenced(Node node)
    {
        var parent = node.Parent;
        if (parent != null)
        {
            // A property access expression LHS? checkPropertyAccessExpression will handle that.
            if (AstUtil.IsPropertyAccessExpression(parent) && parent.Expression() == node)
            {
                return false;
            }
            // Next two check for an identifier inside a type only export.
            if (AstUtil.IsExportSpecifier(parent) && parent.IsTypeOnly())
            {
                return false;
            }
            if (parent.Parent != null)
            {
                var greatGrandparent = parent.Parent.Parent;
                if (greatGrandparent != null && AstUtil.IsExportDeclaration(greatGrandparent) && greatGrandparent.IsTypeOnly())
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal static bool isInternalModuleImportEqualsDeclaration(Node node) =>
        node.Kind == Kind.ImportEqualsDeclaration &&
        node.AsImportEqualsDeclaration().ModuleReference.Kind != Kind.ExternalModuleReference;
}

public sealed partial class Checker
{
    internal void markIdentifierAliasReferenced(Node location)
    {
        if (AstUtil.IsThisInTypeQuery(location))
        {
            return;
        }
        var symbol = getResolvedSymbol(location);
        if (symbol != null && symbol != argumentsSymbol && symbol != unknownSymbol)
        {
            markAliasReferenced(symbol, location);
        }
    }

    internal void markPropertyAliasReferenced(Node location /*PropertyAccessExpression | QualifiedName*/, Symbol propSymbol, Type parentType)
    {
        if (isPartOfImportEqualsModuleReference(location))
        {
            return;
        }
        Node left;
        if (AstUtil.IsPropertyAccessExpression(location))
        {
            left = location.Expression();
        }
        else
        {
            left = location.AsQualifiedName().Left;
        }
        if (AstUtil.IsThisIdentifier(left) || !AstUtil.IsIdentifier(left))
        {
            return;
        }
        var parentSymbol = getResolvedSymbol(left);
        if (parentSymbol == null || parentSymbol == unknownSymbol)
        {
            return;
        }
        // In `Foo.Bar.Baz`, 'Foo' is not referenced if 'Bar' is a const enum or a module containing only const enums.
        // `Foo` is also not referenced in `enum FooCopy { Bar = Foo.Bar }`, because the enum member value gets inlined
        // here even if `Foo` is not a const enum.
        //
        // The exceptions are:
        //   1. if 'isolatedModules' is enabled, because the const enum value will not be inlined, and
        //   2. if 'preserveConstEnums' is enabled and the expression is itself an export, e.g. `export = Foo.Bar.Baz`.
        //
        // The property lookup is deferred as much as possible, in as many situations as possible, to avoid alias marking
        // pulling on types/symbols it doesn't strictly need to.
        if (compilerOptions.GetIsolatedModules() || (compilerOptions.ShouldPreserveConstEnums() && isExportOrExportExpression(location)))
        {
            markAliasReferenced(parentSymbol, location);
            return;
        }
        // Hereafter, this relies on type checking - but every check prior to this only used symbol information
        var leftType = parentType;
        if (leftType == null)
        {
            leftType = checkExpressionCached(left);
        }
        if (IsTypeAny(leftType) || leftType == silentNeverType)
        {
            markAliasReferenced(parentSymbol, location);
            return;
        }
        var prop = propSymbol;
        if (prop == null && parentType == null)
        {
            Node right;
            if (AstUtil.IsPropertyAccessExpression(location))
            {
                right = location.AsPropertyAccessExpression().Name();
            }
            else
            {
                right = location.AsQualifiedName().Right;
            }
            Symbol lexicallyScopedSymbol = null;
            if (AstUtil.IsPrivateIdentifier(right))
            {
                lexicallyScopedSymbol = lookupSymbolForPrivateIdentifierDeclaration(right.Text(), right);
            }
            var assignmentKind = getAssignmentTargetKind(location);
            Type apparentType;
            if (assignmentKind != AssignmentKind.None || isMethodAccessForCall(location))
            {
                apparentType = getApparentType(getWidenedType(leftType));
            }
            else
            {
                apparentType = getApparentType(leftType);
            }
            if (AstUtil.IsPrivateIdentifier(right))
            {
                if (lexicallyScopedSymbol != null)
                {
                    prop = getPrivateIdentifierPropertyOfType(apparentType, lexicallyScopedSymbol);
                }
            }
            else
            {
                prop = getPropertyOfType(apparentType, right.Text());
            }
        }
        if (!(prop != null && (isConstEnumOrConstEnumOnlyModule(prop) || (prop.Flags() & SymbolFlags.EnumMember) != 0 && location.Parent.Kind == Kind.EnumMember)))
        {
            markAliasReferenced(parentSymbol, location);
        }
    }
}

public static partial class CheckerUtil
{
    internal static bool isPartOfImportEqualsModuleReference(Node location)
    {
        var importEquals = AstUtil.FindAncestorKind(location, Kind.ImportEqualsDeclaration);
        if (importEquals == null)
        {
            return false;
        }
        for (var node = location; node != null && node != importEquals; node = node.Parent)
        {
            if (node == importEquals.AsImportEqualsDeclaration().ModuleReference)
            {
                return true;
            }
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal void markExportAssignmentAliasReferenced(Node location /*ExportAssignment*/)
    {
        var id = location.Expression();
        if (AstUtil.IsIdentifier(id))
        {
            var sym = getExportSymbolOfValueSymbolIfExported(resolveEntityName(id, SymbolFlags.All, true /*ignoreErrors*/, true /*dontResolveAlias*/, location));
            if (sym != null)
            {
                markAliasReferenced(sym, id);
            }
        }
    }

    internal void markJsxAliasReferenced(Node node /*JsxOpeningLikeElement | JsxOpeningFragment*/)
    {
        if (getJsxNamespaceContainerForImplicitImport(node) != null)
        {
            return;
        }
        // The reactNamespace/jsxFactory's root symbol should be marked as 'used' so we don't incorrectly elide its import.
        // And if there is no reactNamespace/jsxFactory's symbol in scope when targeting React emit, we should issue an error.
        var jsxFactoryRefErr = CoreUtil.IfElse(compilerOptions.Jsx == JsxEmit.React, Diagnostics.This_JSX_tag_requires_0_to_be_in_scope_but_it_could_not_be_found, null);
        var jsxFactoryNamespace = getJsxNamespace(node);
        var jsxFactoryLocation = node;
        if (AstUtil.IsJsxOpeningLikeElement(node))
        {
            jsxFactoryLocation = node.TagName();
        }
        var shouldFactoryRefErr = compilerOptions.Jsx != JsxEmit.Preserve && compilerOptions.Jsx != JsxEmit.ReactNative;
        // #38720/60122, allow null as jsxFragmentFactory
        Symbol jsxFactorySym = null;
        if (!(AstUtil.IsJsxOpeningFragment(node) && jsxFactoryNamespace == "null"))
        {
            var flags = SymbolFlags.Value;
            if (!shouldFactoryRefErr)
            {
                flags &= ~SymbolFlags.Enum;
            }
            jsxFactorySym = resolveName(jsxFactoryLocation, jsxFactoryNamespace, flags, jsxFactoryRefErr, true /*isUse*/, false /*excludeGlobals*/);
        }
        if (jsxFactorySym != null)
        {
            // Mark local symbol as referenced here because it might not have been marked
            // if jsx emit was not jsxFactory as there wont be error being emitted
            symbolReferenced(jsxFactorySym, SymbolFlags.All);
            // If react/jsxFactory symbol is alias, mark it as referenced
            if (canCollectSymbolAliasAccessibilityData && (jsxFactorySym.Flags() & SymbolFlags.Alias) != 0 && getTypeOnlyAliasDeclaration(jsxFactorySym) == null)
            {
                markAliasSymbolAsReferenced(jsxFactorySym);
            }
        }
        // if JsxFragment, additionally mark jsx pragma as referenced, since `getJsxNamespace` above would have resolved to only the fragment factory if they are distinct
        if (AstUtil.IsJsxOpeningFragment(node))
        {
            var file = AstUtil.GetSourceFileOfNode(node);
            var entity = getJsxFactoryEntity(file.AsNode());
            if (entity != null)
            {
                var localJsxNamespace = AstUtil.GetFirstIdentifier(entity).Text();
                var flags = SymbolFlags.Value;
                if (!shouldFactoryRefErr)
                {
                    flags &= ~SymbolFlags.Enum;
                }
                resolveName(jsxFactoryLocation, localJsxNamespace, flags, jsxFactoryRefErr, true /*isUse*/, false /*excludeGlobals*/);
            }
        }
    }

    internal void markImportEqualsAliasReferenced(Node location /*ImportEqualsDeclaration*/)
    {
        if (AstUtil.HasSyntacticModifier(location, ModifierFlags.Export))
        {
            markExportAsReferenced(location);
        }
    }

    internal void markExportSpecifierAliasReferenced(Node location)
    {
        if (location.Parent.Parent.ModuleSpecifier() == null && !location.IsTypeOnly() && !location.Parent.Parent.IsTypeOnly())
        {
            var exportedName = location.PropertyNameOrName();
            if (exportedName.Kind == Kind.StringLiteral)
            {
                return; // Skip for invalid syntax like this: export { "x" }
            }
            var symbol = resolveName(exportedName, exportedName.Text(), SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias, null /*nameNotFoundMessage*/, true /*isUse*/, false /*excludeGlobals*/);
            if (symbol != null && (symbol == undefinedSymbol || symbol == globalThisSymbol || symbol.Declarations() != null && AstUtil.IsGlobalSourceFile(AstUtil.GetDeclarationContainer(symbol.Declarations()[0]))))
            {
                // Do nothing, non-local symbol
            }
            else
            {
                var target = symbol;
                if (target != null && (target.Flags() & SymbolFlags.Alias) != 0)
                {
                    target = resolveAlias(target);
                }
                if (target == null || (getSymbolFlags(target) & SymbolFlags.Value) != 0)
                {
                    markExportAsReferenced(location); // marks export as used
                    markIdentifierAliasReferenced(exportedName); // marks target of export as used
                }
            }
        }
    }

    internal void checkExternalEmitHelpers(Node location, ExternalEmitHelpers helpers)
    {
        if (!compilerOptions.ImportHelpers.IsTrue())
        {
            return;
        }
        var sourceFile = AstUtil.GetSourceFileOfNode(location);
        if (!AstUtil.IsEffectiveExternalModule(sourceFile, compilerOptions) || (location.Flags & NodeFlags.Ambient) != 0)
        {
            return;
        }
        var helpersModule = resolveHelpersModule(sourceFile, location);
        if (helpersModule == unknownSymbol)
        {
            return;
        }
        var links = sourceFileLinks.Get(sourceFile);
        if ((links.requestedExternalEmitHelpers & helpers) != helpers)
        {
            var uncheckedHelpers = helpers & ~links.requestedExternalEmitHelpers;
            for (var helper = ExternalEmitHelpers.FirstEmitHelper; helper <= ExternalEmitHelpers.LastEmitHelper; helper = (ExternalEmitHelpers)((uint)helper << 1))
            {
                if ((uncheckedHelpers & helper) == 0)
                {
                    continue;
                }
                foreach (var name in getHelperNames(helper))
                {
                    var symbol = resolveSymbol(getSymbol(getExportsOfModule(helpersModule), name, SymbolFlags.Value));
                    if (symbol == null)
                    {
                        error(location, Diagnostics.This_syntax_requires_an_imported_helper_named_1_which_does_not_exist_in_0_Consider_upgrading_your_version_of_0, externalHelpersModuleNameText, name);
                    }
                    else if ((helper & ExternalEmitHelpers.ClassPrivateFieldGet) != 0)
                    {
                        if (!hasSignatureWithArityGreaterThan(symbol, 3))
                        {
                            error(location, Diagnostics.This_syntax_requires_an_imported_helper_named_1_with_2_parameters_which_is_not_compatible_with_the_one_in_0_Consider_upgrading_your_version_of_0, externalHelpersModuleNameText, name, 4);
                        }
                    }
                    else if ((helper & ExternalEmitHelpers.ClassPrivateFieldSet) != 0)
                    {
                        if (!hasSignatureWithArityGreaterThan(symbol, 4))
                        {
                            error(location, Diagnostics.This_syntax_requires_an_imported_helper_named_1_with_2_parameters_which_is_not_compatible_with_the_one_in_0_Consider_upgrading_your_version_of_0, externalHelpersModuleNameText, name, 5);
                        }
                    }
                    else if ((helper & ExternalEmitHelpers.RewriteRelativeImportExtension) != 0 && TsPathUtil.HasRuntimeExtensionRewrites(program.ContentMapperExtensionRewrites()))
                    {
                        if (!hasSignatureWithArityGreaterThan(symbol, 3))
                        {
                            error(location, Diagnostics.This_syntax_requires_an_imported_helper_named_1_with_2_parameters_which_is_not_compatible_with_the_one_in_0_Consider_upgrading_your_version_of_0, externalHelpersModuleNameText, name, 4);
                        }
                    }
                }
            }
        }
        links.requestedExternalEmitHelpers |= helpers;
    }

    internal bool hasSignatureWithArityGreaterThan(Symbol symbol, int arity)
    {
        foreach (var signature in getSignaturesOfSymbol(symbol) ?? [])
        {
            if (getParameterCount(signature) > arity)
            {
                return true;
            }
        }
        return false;
    }

    internal string[] getHelperNames(ExternalEmitHelpers helper)
    {
        switch (helper)
        {
            case ExternalEmitHelpers.Rest:
                return ["__rest"];
            case ExternalEmitHelpers.Decorate:
                if (legacyDecorators)
                {
                    return ["__decorate"];
                }
                return ["__esDecorate", "__runInitializers"];
            case ExternalEmitHelpers.Metadata:
                return ["__metadata"];
            case ExternalEmitHelpers.Param:
                return ["__param"];
            case ExternalEmitHelpers.Awaiter:
                return ["__awaiter"];
            case ExternalEmitHelpers.Await:
                return ["__await"];
            case ExternalEmitHelpers.AsyncGenerator:
                return ["__asyncGenerator"];
            case ExternalEmitHelpers.AsyncDelegator:
                return ["__asyncDelegator"];
            case ExternalEmitHelpers.AsyncValues:
                return ["__asyncValues"];
            case ExternalEmitHelpers.ExportStar:
                return ["__exportStar"];
            case ExternalEmitHelpers.ImportStar:
                return ["__importStar"];
            case ExternalEmitHelpers.ImportDefault:
                return ["__importDefault"];
            case ExternalEmitHelpers.MakeTemplateObject:
                return ["__makeTemplateObject"];
            case ExternalEmitHelpers.ClassPrivateFieldGet:
                return ["__classPrivateFieldGet"];
            case ExternalEmitHelpers.ClassPrivateFieldSet:
                return ["__classPrivateFieldSet"];
            case ExternalEmitHelpers.ClassPrivateFieldIn:
                return ["__classPrivateFieldIn"];
            case ExternalEmitHelpers.SetFunctionName:
                return ["__setFunctionName"];
            case ExternalEmitHelpers.PropKey:
                return ["__propKey"];
            case ExternalEmitHelpers.AddDisposableResourceAndDisposeResources:
                return ["__addDisposableResource", "__disposeResources"];
            case ExternalEmitHelpers.RewriteRelativeImportExtension:
                return ["__rewriteRelativeImportExtension"];
            default:
                throw new InvalidOperationException("Unrecognized helper");
        }
    }

    internal Symbol resolveHelpersModule(SourceFile file, Node errorNode)
    {
        var links = sourceFileLinks.Get(file);
        if (links.externalHelpersModule == null)
        {
            var location = program.GetImportHelpersImportSpecifier(file.PathKey());
            var helpersModule = resolveExternalModule(location, externalHelpersModuleNameText, Diagnostics.This_syntax_requires_an_imported_helper_but_module_0_cannot_be_found, errorNode, false /*isForAugmentation*/, null /*importAttributesType*/);
            if (helpersModule == null)
            {
                helpersModule = unknownSymbol;
            }
            links.externalHelpersModule = helpersModule;
        }
        return links.externalHelpersModule;
    }

    internal void markDecoratorAliasReferenced(Node node /*HasDecorators*/)
    {
        if (compilerOptions.EmitDecoratorMetadata.IsFalseOrUnknown())
        {
            return;
        }
        var firstDecorator = CoreUtil.FirstOrNil(node.Decorators());
        if (firstDecorator == null)
        {
            return;
        }

        checkExternalEmitHelpers(firstDecorator, ExternalEmitHelpers.Metadata);

        // we only need to perform these checks if we are emitting serialized type metadata for the target of a decorator.
        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
            {
                var ctor = AstUtil.GetFirstConstructorWithBody(node);
                if (ctor != null)
                {
                    foreach (var p in ctor.Parameters())
                    {
                        markDecoratorMedataDataTypeNodeAsReferenced(getParameterTypeNodeForDecoratorCheck(p));
                    }
                }
                break;
            }
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            {
                var otherKind = Kind.SetAccessor;
                if (node.Kind == Kind.SetAccessor)
                {
                    otherKind = Kind.GetAccessor;
                }
                var otherAccessor = AstUtil.GetDeclarationOfKind(getSymbolOfDeclaration(node), otherKind);
                var annotation = getAnnotatedAccessorTypeNode(node);
                if (annotation == null && otherAccessor != null)
                {
                    annotation = getAnnotatedAccessorTypeNode(otherAccessor);
                }
                markDecoratorMedataDataTypeNodeAsReferenced(annotation);
                break;
            }
            case Kind.MethodDeclaration:
                foreach (var p in node.Parameters())
                {
                    markDecoratorMedataDataTypeNodeAsReferenced(getParameterTypeNodeForDecoratorCheck(p));
                }
                markDecoratorMedataDataTypeNodeAsReferenced(node.Type());
                break;
            case Kind.PropertyDeclaration:
                markDecoratorMedataDataTypeNodeAsReferenced(node.Type());
                break;
            case Kind.Parameter:
            {
                markDecoratorMedataDataTypeNodeAsReferenced(getParameterTypeNodeForDecoratorCheck(node));
                var containingSignature = node.Parent;
                foreach (var p in containingSignature.Parameters())
                {
                    markDecoratorMedataDataTypeNodeAsReferenced(getParameterTypeNodeForDecoratorCheck(p));
                }
                markDecoratorMedataDataTypeNodeAsReferenced(containingSignature.Type());
                break;
            }
        }
    }

    internal Node getParameterTypeNodeForDecoratorCheck(Node node)
    {
        var typeNode = node.Type();
        if (node.AsParameterDeclaration().DotDotDotToken != null)
        {
            return AstUtil.GetRestParameterElementType(typeNode);
        }
        return typeNode;
    }

    internal void markDecoratorMedataDataTypeNodeAsReferenced(Node node /*TypeNode*/)
    {
        var entityName = getEntityNameForDecoratorMetadata(node);
        if (entityName != null && AstUtil.IsEntityName(entityName))
        {
            markEntityNameOrEntityExpressionAsReference(entityName, true);
        }
    }

    internal Node getEntityNameForDecoratorMetadata(Node node)
    {
        if (node == null)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.IntersectionType:
                return getEntityNameForDecoratorMetadataFromTypeList(node.AsIntersectionTypeNode().Types.Nodes);
            case Kind.UnionType:
                return getEntityNameForDecoratorMetadataFromTypeList(node.AsUnionTypeNode().Types.Nodes);
            case Kind.ConditionalType:
                return getEntityNameForDecoratorMetadataFromTypeList([node.AsConditionalTypeNode().TrueType, node.AsConditionalTypeNode().FalseType]);
            case Kind.ParenthesizedType:
                return getEntityNameForDecoratorMetadata(node.AsParenthesizedTypeNode().Type);
            case Kind.NamedTupleMember:
                return getEntityNameForDecoratorMetadata(node.AsNamedTupleMember().Type);
            case Kind.TypeReference:
                return node.AsTypeReferenceNode().TypeName;
        }
        return null;
    }

    internal Node getEntityNameForDecoratorMetadataFromTypeList(Node[] typeNodes)
    {
        Node commonEntityName = null;
        foreach (var typeNode in typeNodes)
        {
            if (typeNode.Kind == Kind.NeverKeyword)
            {
                continue; // Always elide `never` from the union/intersection if possible
            }
            if (!strictNullChecks && (typeNode.Kind == Kind.LiteralType && typeNode.AsLiteralTypeNode().Literal.Kind == Kind.NullKeyword || typeNode.Kind == Kind.UndefinedKeyword))
            {
                continue; // Elide null and undefined from unions for metadata, just like what we did prior to the implementation of strict null checks
            }
            var individualEntityName = getEntityNameForDecoratorMetadata(typeNode);
            if (individualEntityName == null)
            {
                // Individual is something like string number
                // So it would be serialized to either that type or object
                // Safe to return here
                return null;
            }

            if (commonEntityName == null)
            {
                commonEntityName = individualEntityName;
            }
            else
            {
                // Note this is in sync with the transformation that happens for type node.
                // Keep this in sync with serializeUnionOrIntersectionType
                // Verify if they refer to same entity and is identifier
                // return undefined if they dont match because we would emit object
                if (!AstUtil.IsIdentifier(commonEntityName) || !AstUtil.IsIdentifier(individualEntityName) || commonEntityName.AsIdentifier().Text != individualEntityName.AsIdentifier().Text)
                {
                    return null;
                }
            }
        }
        return commonEntityName;
    }

    internal void markAliasReferenced(Symbol symbol, Node location)
    {
        if (!canCollectSymbolAliasAccessibilityData)
        {
            return;
        }
        if (AstUtil.IsNonLocalAlias(symbol, SymbolFlags.Value /*excludes*/) && !IsInTypeQuery(location))
        {
            var target = resolveAlias(symbol);
            if ((getSymbolFlagsEx(symbol, true /*excludeTypeOnlyMeanings*/, false /*excludeLocalMeanings*/) & (SymbolFlags.Value | SymbolFlags.ExportValue)) != 0)
            {
                // An alias resolving to a const enum cannot be elided if (1) 'isolatedModules' is enabled
                // (because the const enum value will not be inlined), or if (2) the alias is an export
                // of a const enum declaration that will be preserved.
                if (compilerOptions.GetIsolatedModules() ||
                    compilerOptions.ShouldPreserveConstEnums() && isExportOrExportExpression(location) ||
                    !isConstEnumOrConstEnumOnlyModule(getExportSymbolOfValueSymbolIfExported(target)))
                {
                    markAliasSymbolAsReferenced(symbol);
                }
            }
        }
    }

    // When an alias symbol is referenced, we need to mark the entity it references as referenced and in turn repeat that until
    // we reach a non-alias or an exported entity (which is always considered referenced). We do this by checking the target of
    // the alias as an expression (which recursively takes us back here if the target references another alias).
    internal void markAliasSymbolAsReferenced(Symbol symbol)
    {
        ref var links = ref aliasSymbolLinks.Get(symbol);
        if (!links.referenced)
        {
            links.referenced = true;
            var node = getDeclarationOfAliasSymbol(symbol);
            if (node == null)
            {
                throw new InvalidOperationException("Unexpected nil in markAliasSymbolAsReferenced");
            }
            // We defer checking of the reference of an `import =` until the import itself is referenced,
            // This way a chain of imports can be elided if ultimately the final input is only used in a type
            // position.
            if (AstUtil.IsImportEqualsDeclaration(node) && node.AsImportEqualsDeclaration().ModuleReference.Kind != Kind.ExternalModuleReference)
            {
                if ((getSymbolFlags(resolveSymbol(symbol)) & SymbolFlags.Value) != 0)
                {
                    // import foo = <symbol>
                    var left = AstUtil.GetFirstIdentifier(node.AsImportEqualsDeclaration().ModuleReference);
                    markIdentifierAliasReferenced(left);
                }
            }
        }
    }

    internal void markExportAsReferenced(Node node /*ImportEqualsDeclaration | ExportSpecifier*/)
    {
        var symbol = getSymbolOfDeclaration(node);
        var target = resolveAlias(symbol);
        if (target != null)
        {
            var markAlias = target == unknownSymbol ||
                (((getSymbolFlagsEx(symbol, true /*excludeTypeOnlyMeanings*/, false /*excludeLocalMeanings*/) & SymbolFlags.Value) != 0) && !isConstEnumOrConstEnumOnlyModule(target));
            if (markAlias)
            {
                markAliasSymbolAsReferenced(symbol);
            }
        }
    }

    internal void markEntityNameOrEntityExpressionAsReference(Node typeName /*EntityNameOrEntityNameExpression | nil*/, bool forDecoratorMetadata)
    {
        if (typeName == null)
        {
            return;
        }

        var rootName = AstUtil.GetFirstIdentifier(typeName);
        var meaning = CoreUtil.IfElse(typeName.Kind == Kind.Identifier, SymbolFlags.Type, SymbolFlags.Namespace) | SymbolFlags.Alias;
        var rootSymbol = resolveName(rootName, rootName.Text(), meaning, null /*nameNotFoundMessage*/, true /*isUse*/, false /*excludeGlobals*/);

        if (rootSymbol != null && (rootSymbol.Flags() & SymbolFlags.Alias) != 0)
        {
            if (canCollectSymbolAliasAccessibilityData &&
                symbolIsValue(rootSymbol) &&
                !isConstEnumOrConstEnumOnlyModule(resolveAlias(rootSymbol)) &&
                getTypeOnlyAliasDeclaration(rootSymbol) == null)
            {
                markAliasSymbolAsReferenced(rootSymbol);
            }
            else if (forDecoratorMetadata &&
                compilerOptions.GetIsolatedModules() &&
                compilerOptions.GetEmitModuleKind() >= ModuleKind.ES2015 &&
                !symbolIsValue(rootSymbol) &&
                !CoreUtil.Some(rootSymbol.Declarations(), AstUtil.IsTypeOnlyImportOrExportDeclaration))
            {
                var diag = error(typeName, Diagnostics.A_type_referenced_in_a_decorated_signature_must_be_imported_with_import_type_or_a_namespace_import_when_isolatedModules_and_emitDecoratorMetadata_are_enabled);
                Node aliasDeclaration = null;
                foreach (var decl in rootSymbol.Declarations() ?? [])
                {
                    if (AstUtil.IsAliasSymbolDeclaration(decl))
                    {
                        aliasDeclaration = decl;
                        break;
                    }
                }
                if (aliasDeclaration != null)
                {
                    diag.SetRelatedInfo([createDiagnosticForNode(aliasDeclaration, Diagnostics.X_0_was_imported_here, rootName.Text())]);
                }
            }
        }
    }
}

public static partial class CheckerUtil
{
    internal static Node getEntityNameFromTypeNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TypeReference:
                return node.AsTypeReferenceNode().TypeName;

            case Kind.ExpressionWithTypeArguments:
                if (AstUtil.IsEntityNameExpression(node.Expression()))
                {
                    return node.Expression();
                }
                return null;

            // These aren't valid TypeNodes, but we treat them as such because of `isPartOfTypeNode`, which returns `true` for things that aren't `TypeNode`s.
            case Kind.Identifier:
            case Kind.QualifiedName:
                return node;
        }

        return null;
    }
}

public sealed partial class Checker
{
    // If a TypeNode can be resolved to a value symbol imported from an external module, it is
    // marked as referenced to prevent import elision.
    internal void markTypeNodeAsReferenced(Node node)
    {
        if (node != null)
        {
            markEntityNameOrEntityExpressionAsReference(getEntityNameFromTypeNode(node), false /*forDecoratorMetadata*/);
        }
    }

    public Type GetPromisedTypeOfPromise(Type t) => getPromisedTypeOfPromiseEx(t, null, null);

    // Gets the "promised type" of a promise.
    // @param type The type of the promise.
    // @remarks The "promised type" of a type is the type of the "value" parameter of the "onfulfilled" callback.
    internal Type getPromisedTypeOfPromiseEx(Type t, Node errorNode, StrongBox<Type> thisTypeForErrorOut)
    {
        //  { // type
        //      then( // thenFunction
        //          onfulfilled: ( // onfulfilledParameterType
        //              value: T // valueParameterType
        //          ) => any
        //      ): any;
        //  }
        if (IsTypeAny(t))
        {
            return null;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.PromisedTypeOfPromise, typeId = t.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        if (isReferenceToType(t, getGlobalPromiseType()))
        {
            var result0 = getTypeArguments(t)[0];
            cachedTypes[key] = result0;
            return result0;
        }
        // primitives with a `{ then() }` won't be unwrapped/adopted.
        if (allTypesAssignableToKind(getBaseConstraintOrType(t), TypeFlags.Primitive | TypeFlags.Never))
        {
            return null;
        }
        var thenFunction = getTypeOfPropertyOfType(t, "then");
        // TODO: GH#18217
        if (IsTypeAny(thenFunction))
        {
            return null;
        }
        Signature[] thenSignatures = null;
        if (thenFunction != null)
        {
            thenSignatures = getSignaturesOfType(thenFunction, SignatureKind.Call);
        }
        if (len(thenSignatures) == 0)
        {
            if (errorNode != null)
            {
                error(errorNode, Diagnostics.A_promise_must_have_a_then_method);
            }
            return null;
        }
        Type thisTypeForError = null;
        List<Signature> candidates = null;
        foreach (var thenSignature in thenSignatures)
        {
            var thisType = getThisTypeOfSignature(thenSignature);
            if (thisType != null && thisType != voidType && !isTypeRelatedTo(t, thisType, subtypeRelation))
            {
                thisTypeForError = thisType;
            }
            else
            {
                (candidates ??= new()).Add(thenSignature);
            }
        }
        if (len(candidates) == 0)
        {
            Debug.Assert(thisTypeForError != null);
            if (thisTypeForErrorOut != null)
            {
                thisTypeForErrorOut.Value = thisTypeForError;
            }
            if (errorNode != null)
            {
                error(errorNode, Diagnostics.The_this_context_of_type_0_is_not_assignable_to_method_s_this_of_type_1, TypeToString(t), TypeToString(thisTypeForError));
            }
            return null;
        }
        var onfulfilledParameterType = getTypeWithFacts(getUnionType(CoreUtil.Map(candidates.ToArray(), getTypeOfFirstParameterOfSignature)), TypeFacts.NEUndefinedOrNull);
        if (IsTypeAny(onfulfilledParameterType))
        {
            return null;
        }
        var onfulfilledParameterSignatures = getSignaturesOfType(onfulfilledParameterType, SignatureKind.Call);
        if (len(onfulfilledParameterSignatures) == 0)
        {
            if (errorNode != null)
            {
                error(errorNode, Diagnostics.The_first_parameter_of_the_then_method_of_a_promise_must_be_a_callback);
            }
            return null;
        }
        var result = getUnionTypeEx(CoreUtil.Map(onfulfilledParameterSignatures, getTypeOfFirstParameterOfSignature), UnionReduction.Subtype, null, null);
        cachedTypes[key] = result;
        return result;
    }

    internal Type getTypeOfFirstParameterOfSignature(Signature signature) =>
        getTypeOfFirstParameterOfSignatureWithFallback(signature, neverType);

    internal Type getTypeOfFirstParameterOfSignatureWithFallback(Signature signature, Type fallbackType)
    {
        if (len(signature.parameters) > 0)
        {
            return getTypeAtPosition(signature, 0);
        }
        return fallbackType;
    }
}

public static partial class CheckerUtil
{
    internal static MappedTypeModifiers getMappedTypeModifiers(Type t)
    {
        var declaration = t.AsMappedType().declaration;
        MappedTypeModifiers modifiers = 0;
        if (declaration.ReadonlyToken != null)
        {
            modifiers |= CoreUtil.IfElse(declaration.ReadonlyToken.Kind == Kind.MinusToken, MappedTypeModifiers.ExcludeReadonly, MappedTypeModifiers.IncludeReadonly);
        }
        if (declaration.QuestionToken != null)
        {
            modifiers |= CoreUtil.IfElse(declaration.QuestionToken.Kind == Kind.MinusToken, MappedTypeModifiers.ExcludeOptional, MappedTypeModifiers.IncludeOptional);
        }
        return modifiers;
    }

    // Return -1, 0, or 1, where -1 means optionality is stripped (i.e. -?), 0 means optionality is unchanged, and 1 means
    // optionality is added (i.e. +?).
    internal static int getMappedTypeOptionality(Type t)
    {
        var modifiers = getMappedTypeModifiers(t);
        if ((modifiers & MappedTypeModifiers.ExcludeOptional) != 0)
        {
            return -1;
        }
        if ((modifiers & MappedTypeModifiers.IncludeOptional) != 0)
        {
            return 1;
        }
        return 0;
    }
}

public sealed partial class Checker
{
    // Return -1, 0, or 1, for stripped, unchanged, or added optionality respectively. When a homomorphic mapped type doesn't
    // modify optionality, recursively consult the optionality of the type being mapped over to see if it strips or adds optionality.
    // For intersections, return -1 or 1 when all constituents strip or add optionality, otherwise return 0.
    internal int getCombinedMappedTypeOptionality(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Mapped) != 0)
        {
            var optionality = getMappedTypeOptionality(t);
            if (optionality != 0)
            {
                return optionality;
            }
            return getCombinedMappedTypeOptionality(getModifiersTypeFromMappedType(t));
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            var types = t.Types();
            var optionality = getCombinedMappedTypeOptionality(types[0]);
            for (var i = 1; i < types.Length; i++)
            {
                if (getCombinedMappedTypeOptionality(types[i]) != optionality)
                {
                    return 0;
                }
            }
            return optionality;
        }
        return 0;
    }
}

public static partial class CheckerUtil
{
    internal static bool isPartialMappedType(Type t) =>
        (t.objectFlags & ObjectFlags.Mapped) != 0 && (getMappedTypeModifiers(t) & MappedTypeModifiers.IncludeOptional) != 0;
}

public sealed partial class Checker
{
    internal Type getOptionalExpressionType(Type exprType, Node expression)
    {
        if (AstUtil.IsExpressionOfOptionalChainRoot(expression))
        {
            return GetNonNullableType(exprType);
        }
        if (AstUtil.IsOptionalChain(expression))
        {
            return removeOptionalTypeMarker(exprType);
        }
        return exprType;
    }

    internal Type removeOptionalTypeMarker(Type t)
    {
        if (strictNullChecks)
        {
            return removeType(t, optionalType);
        }
        return t;
    }

    internal Type propagateOptionalTypeMarker(Type t, Node node, bool wasOptional)
    {
        if (wasOptional)
        {
            if (AstUtil.IsOutermostOptionalChain(node))
            {
                return getOptionalType(t, false);
            }
            return addOptionalTypeMarker(t);
        }
        return t;
    }

    internal Type removeMissingType(Type t, bool isOptional)
    {
        if (exactOptionalPropertyTypes && isOptional)
        {
            return removeType(t, missingType);
        }
        return t;
    }

    internal Type removeMissingOrUndefinedType(Type t)
    {
        if (exactOptionalPropertyTypes)
        {
            return removeType(t, missingType);
        }
        return getTypeWithFacts(t, TypeFacts.NEUndefined);
    }

    internal Type removeDefinitelyFalsyTypes(Type t) => filterType(t, this, static (c, t) => c.hasTypeFacts(t, TypeFacts.Truthy));

    internal Type extractDefinitelyFalsyTypes(Type t) => mapType(t, this, static (c, t) => c.getDefinitelyFalsyPartOfType(t));

    internal Type getDefinitelyFalsyPartOfType(Type t)
    {
        if ((t.flags & TypeFlags.String) != 0)
        {
            return emptyStringType;
        }
        if ((t.flags & TypeFlags.Number) != 0)
        {
            return zeroType;
        }
        if ((t.flags & TypeFlags.BigInt) != 0)
        {
            return zeroBigIntType;
        }
        if (t == regularFalseType || t == falseType ||
            (t.flags & (TypeFlags.Void | TypeFlags.Undefined | TypeFlags.Null | TypeFlags.AnyOrUnknown)) != 0 ||
            (t.flags & TypeFlags.StringLiteral) != 0 && getStringLiteralValue(t) == "" ||
            (t.flags & TypeFlags.NumberLiteral) != 0 && getNumberLiteralValue(t) == 0 ||
            (t.flags & TypeFlags.BigIntLiteral) != 0 && isZeroBigInt(t))
        {
            return t;
        }
        return neverType;
    }

    internal Node getConstraintDeclaration(Type t)
    {
        if (t.symbol != null)
        {
            foreach (var d in t.symbol.Declarations() ?? [])
            {
                if (AstUtil.IsTypeParameterDeclaration(d))
                {
                    var constraint = d.AsTypeParameterDeclaration().Constraint;
                    if (constraint != null)
                    {
                        return constraint;
                    }
                }
            }
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal Type getTemplateLiteralType(ReadOnlySpan<string> texts, ReadOnlySpan<Type> types)
    {
        for (var i = 0; i < types.Length; i++)
        {
            if ((types[i].flags & (TypeFlags.Never | TypeFlags.Union)) != 0)
            {
                if (!checkCrossProductUnion(types))
                {
                    return errorType;
                }
                // Captures passed as state: a lambda capturing the parameters would allocate its closure on every call.
                return mapType(types[i], (c: this, texts: texts.ToArray(), types: types.ToArray(), unionIndex: i),
                    static (st, t) =>
                    {
                        st.types[st.unionIndex] = t; // C#-only: one array for all of them, nobody keeps it
                        return st.c.getTemplateLiteralType(st.texts, st.types);
                    });
            }
        }
        foreach (var t in types)
        {
            if (t == wildcardType)
            {
                return wildcardType;
            }
        }
        // Go appends to a strings.Builder and to slices for the new texts and types. Nearly all results exist already (97 %
        // in type-fest), so the texts are put together in one buffer on the stack here, and looked up as spans of it.
        var newTypes = getTemporaryTypeSet();
        var newTexts = new templateTexts(stackalloc char[256], stackalloc int[16]);
        newTexts.append(texts[0]);
        var result = addSpans(texts, types, ref newTexts, newTypes, out var tooLarge) ?
            getTemplateLiteralType(ref newTexts, newTypes) :
            tooLarge ? errorType : stringType;
        newTexts.Dispose();
        releaseTemporaryTypeSet(newTypes);
        if (tooLarge)
        {
            error(currentNode, Diagnostics.Type_instantiation_is_excessively_deep_and_possibly_infinite);
        }
        return result;

        bool addSpans(ReadOnlySpan<string> texts, ReadOnlySpan<Type> types, ref templateTexts newTexts, temporaryTypeSet newTypes, out bool tooLarge)
        {
            tooLarge = false;
            for (var i = 0; i < types.Length; i++)
            {
                var t = types[i];
                if ((t.flags & (TypeFlags.Literal | TypeFlags.Null | TypeFlags.Undefined)) != 0)
                {
                    newTexts.append(getTemplateStringForType(t));
                    newTexts.append(texts[i + 1]);
                }
                else if ((t.flags & TypeFlags.TemplateLiteral) != 0)
                {
                    var template = t.AsTemplateLiteralType();
                    newTexts.append(template.texts[0]);
                    if (!addSpans(template.texts, template.types, ref newTexts, newTypes, out tooLarge))
                    {
                        return false;
                    }
                    newTexts.append(texts[i + 1]);
                }
                else if (isGenericIndexType(t) || isPatternLiteralPlaceholderType(t))
                {
                    newTypes.add(t);
                    newTexts.endText();
                    newTexts.append(texts[i + 1]);
                }
                else
                {
                    return false;
                }
                // UTF16: Go measures the text in UTF-8 bytes; the limit only guards against runaway growth.
                if (newTexts.TotalLength > maxTemplateLiteralTypeLength || newTypes.Count > maxTemplateLiteralTypeSpans)
                {
                    tooLarge = true;
                    return false;
                }
            }
            return true;
        }
    }

    private Type getTemplateLiteralType(ref templateTexts newTexts, temporaryTypeSet newTypes)
    {
        newTexts.endText();
        if (newTypes.Count == 0)
        {
            return getStringLiteralType(newTexts[0]);
        }
        if (newTexts.TotalLength == 0)
        {
            if (everyIn(newTypes.AsSpan(), static t => (t.flags & TypeFlags.String) != 0))
            {
                return stringType;
            }
            // Normalize `${Mapping<xxx>}` into Mapping<xxx>
            if (newTypes.Count == 1 && isPatternLiteralType(newTypes[0]))
            {
                return newTypes[0];
            }
        }
        var key = getTemplateTypeKey(newTexts, newTypes.AsSpan());
        var result = templateLiteralTypes.GetValueOrDefault(key);
        if (result == null)
        {
            result = newTemplateLiteralType(newTexts.ToArray(), newTypes.AsSpan().ToArray());
            templateLiteralTypes[key] = result;
        }
        return result;
    }

    internal string getTemplateStringForType(Type t)
    {
        if ((t.flags & (TypeFlags.StringLiteral | TypeFlags.NumberLiteral | TypeFlags.BooleanLiteral | TypeFlags.BigIntLiteral)) != 0)
        {
            return TsSharp.Evaluation.EvaluatorUtil.AnyToString(t.AsLiteralType().value);
        }
        if ((t.flags & TypeFlags.Nullable) != 0)
        {
            return t.AsIntrinsicType().intrinsicName;
        }
        return "";
    }

    internal Type getStringMappingType(Symbol symbol, Type t)
    {
        if ((t.flags & (TypeFlags.Union | TypeFlags.Never)) != 0)
        {
            return mapType(t, t => getStringMappingType(symbol, t));
        }
        if ((t.flags & TypeFlags.StringLiteral) != 0)
        {
            return getStringLiteralType(applyStringMapping(symbol, getStringLiteralValue(t)));
        }
        if ((t.flags & TypeFlags.TemplateLiteral) != 0)
        {
            var (texts, types) = applyTemplateStringMapping(symbol, t.AsTemplateLiteralType().texts, t.AsTemplateLiteralType().types);
            return getTemplateLiteralType(texts, types);
        }
        if ((t.flags & TypeFlags.StringMapping) != 0 && symbol == t.symbol)
        {
            return t;
        }
        if ((t.flags & (TypeFlags.Any | TypeFlags.String | TypeFlags.StringMapping)) != 0 || isGenericIndexType(t))
        {
            return getStringMappingTypeForGenericType(symbol, t);
        }
        if (isPatternLiteralPlaceholderType(t))
        {
            return getStringMappingTypeForGenericType(symbol, getTemplateLiteralType(["", ""], [t]));
        }
        return t;
    }
}

public static partial class CheckerUtil
{
    internal static string applyStringMapping(Symbol symbol, string str)
    {
        switch (intrinsicTypeKinds.GetValueOrDefault(symbol.Name()))
        {
            case IntrinsicTypeKind.Uppercase:
                return StringUtil.ToUpperJS(str);
            case IntrinsicTypeKind.Lowercase:
                return StringUtil.ToLowerJS(str);
            case IntrinsicTypeKind.Capitalize:
            {
                var (_, size) = StringUtil.DecodeJSStringRune(str);
                return StringUtil.ToUpperJS(str[..size]) + str[size..];
            }
            case IntrinsicTypeKind.Uncapitalize:
            {
                var (_, size) = StringUtil.DecodeJSStringRune(str);
                return StringUtil.ToLowerJS(str[..size]) + str[size..];
            }
        }
        return str;
    }
}

public sealed partial class Checker
{
    internal (string[], Type[]) applyTemplateStringMapping(Symbol symbol, string[] texts, Type[] types)
    {
        switch (intrinsicTypeKinds.GetValueOrDefault(symbol.Name()))
        {
            case IntrinsicTypeKind.Uppercase:
            case IntrinsicTypeKind.Lowercase:
                return (CoreUtil.Map(texts, t => applyStringMapping(symbol, t)),
                    CoreUtil.Map(types, t => getStringMappingType(symbol, t)));
            case IntrinsicTypeKind.Capitalize:
            case IntrinsicTypeKind.Uncapitalize:
                if (texts[0] != "")
                {
                    var newTexts = (string[])texts.Clone();
                    newTexts[0] = applyStringMapping(symbol, newTexts[0]);
                    return (newTexts, types);
                }
                var newTypes = (Type[])types.Clone();
                newTypes[0] = getStringMappingType(symbol, newTypes[0]);
                return (texts, newTypes);
        }
        return (texts, types);
    }

    internal Type getStringMappingTypeForGenericType(Symbol symbol, Type t)
    {
        var key = new StringMappingKey { s = symbol, t = t };
        var result = stringMappingTypes.GetValueOrDefault(key);
        if (result == null)
        {
            result = newStringMappingType(symbol, t);
            stringMappingTypes[key] = result;
        }
        return result;
    }

    // Given an indexed access on a mapped type of the form { [P in K]: E }[X], return an instantiation of E where P is
    // replaced with X. Since this simplification doesn't account for mapped type modifiers, add 'undefined' to the
    // resulting type if the mapped type includes a '?' modifier or if the modifiers type indicates that some properties
    // are optional. If the modifiers type is generic, conservatively estimate optionality by recursively looking for
    // mapped types that include '?' modifiers.
    internal Type substituteIndexedMappedType(Type objectType, Type index)
    {
        var mapper = newSimpleTypeMapper(getTypeParameterFromMappedType(objectType), index);
        var templateMapper = combineTypeMappers(objectType.AsMappedType().mapper, mapper);
        var instantiatedTemplateType = instantiateType(getTemplateTypeFromMappedType(CoreUtil.OrElse(objectType.AsMappedType().target, objectType)), templateMapper);
        var isOptional = getMappedTypeOptionality(objectType) > 0;
        if (!isOptional)
        {
            if (isGenericType(objectType))
            {
                isOptional = getCombinedMappedTypeOptionality(getModifiersTypeFromMappedType(objectType)) > 0;
            }
            else
            {
                isOptional = couldAccessOptionalProperty(objectType, index);
            }
        }
        return addOptionalityEx(instantiatedTemplateType, true /*isProperty*/, isOptional);
    }

    // Return true if an indexed access with the given object and index types could access an optional property.
    internal bool couldAccessOptionalProperty(Type objectType, Type indexType)
    {
        var indexConstraint = getBaseConstraintOfType(indexType);
        return indexConstraint != null && CoreUtil.Some(getPropertiesOfType(objectType), p =>
            (p.Flags() & SymbolFlags.Optional) != 0 && isTypeAssignableTo(getLiteralTypeFromProperty(p, TypeFlags.StringOrNumberLiteralOrUnique, false), indexConstraint));
    }

    internal Type getTypeOfPropertyOrIndexSignatureOfType(Type t, string name)
    {
        var propType = getTypeOfPropertyOfType(t, name);
        if (propType != null)
        {
            return propType;
        }
        var indexInfo = getApplicableIndexInfoForName(t, name);
        if (indexInfo != null)
        {
            return addOptionalityEx(indexInfo.valueType, true /*isProperty*/, true /*isOptional*/);
        }
        return null;
    }

    /**
     * Whoa! Do you really want to use this function?
     *
     * Unless you're trying to get the *non-apparent* type for a
     * value-literal type or you're authoring relevant portions of this algorithm,
     * you probably meant to use 'getApparentTypeOfContextualType'.
     * Otherwise this may not be very useful.
     *
     * In cases where you *are* working on this function, you should understand
     * when it is appropriate to use 'getContextualType' and 'getApparentTypeOfContextualType'.
     *
     *   - Use 'getContextualType' when you are simply going to propagate the result to the expression.
     *   - Use 'getApparentTypeOfContextualType' when you're going to need the members of the type.
     *
     * @param node the expression whose contextual type will be returned.
     * @returns the contextual type of an expression.
     */
    internal Type getContextualType(Node node, ContextFlags contextFlags)
    {
        if ((node.Flags & NodeFlags.InWithStatement) != 0)
        {
            // We cannot answer semantic questions within a with block, do not proceed any further
            return null;
        }
        // Cached contextual types are obtained with no ContextFlags, so we can only consult them for
        // requests with no ContextFlags.
        var index = findContextualNode(node, contextFlags == ContextFlags.None /*includeCaches*/);
        if (index >= 0)
        {
            return contextualInfos[index].t;
        }
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.BindingElement:
                return getContextualTypeForInitializerExpression(node, contextFlags);
            case Kind.ArrowFunction:
            case Kind.ReturnStatement:
                return getContextualTypeForReturnExpression(node, contextFlags);
            case Kind.YieldExpression:
                return getContextualTypeForYieldOperand(parent, contextFlags);
            case Kind.AwaitExpression:
                return getContextualTypeForAwaitOperand(parent, contextFlags);
            case Kind.CallExpression:
            case Kind.NewExpression:
                return getContextualTypeForArgument(parent, node);
            case Kind.Decorator:
                return getContextualTypeForDecorator(parent);
            case Kind.TypeAssertionExpression:
            case Kind.AsExpression:
                if (AstUtil.IsConstAssertion(parent))
                {
                    return getContextualType(parent, contextFlags);
                }
                return getTypeFromTypeNode(parent.Type());
            case Kind.BinaryExpression:
                return getContextualTypeForBinaryOperand(node, contextFlags);
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
                return getContextualTypeForObjectLiteralElement(parent, contextFlags);
            case Kind.SpreadAssignment:
                return getContextualType(parent.Parent, contextFlags);
            case Kind.ArrayLiteralExpression:
            {
                var t = getApparentTypeOfContextualType(parent, contextFlags);
                var elementIndex = AstUtil.IndexOfNode(parent.Elements(), node);
                if (elementIndex < 0)
                {
                    return null;
                }
                var (firstSpreadIndex, lastSpreadIndex) = getSpreadIndices(parent);
                return getContextualTypeForElementExpression(t, elementIndex, len(parent.Elements()), firstSpreadIndex, lastSpreadIndex);
            }
            case Kind.ConditionalExpression:
                return getContextualTypeForConditionalOperand(node, contextFlags);
            case Kind.TemplateSpan:
                return getContextualTypeForSubstitutionExpression(parent.Parent, node);
            case Kind.ParenthesizedExpression:
                return getContextualType(parent, contextFlags);
            case Kind.NonNullExpression:
                return getContextualType(parent, contextFlags);
            case Kind.SatisfiesExpression:
                return getTypeFromTypeNode(parent.Type());
            case Kind.ExportAssignment:
                return tryGetTypeFromTypeNode(parent);
            case Kind.JsxExpression:
                return getContextualTypeForJsxExpression(parent, contextFlags);
            case Kind.JsxAttribute:
            case Kind.JsxSpreadAttribute:
                return getContextualTypeForJsxAttribute(parent, contextFlags);
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
                return getContextualJsxElementAttributesType(parent, contextFlags);
            case Kind.ImportAttribute:
                return getContextualImportAttributeType(parent);
        }
        return null;
    }

    // In a variable, parameter or property declaration with a type annotation,
    // the contextual type of an initializer expression is the type of the variable, parameter or property.
    //
    // Otherwise, in a parameter declaration of a contextually typed function expression,
    // the contextual type of an initializer expression is the contextual type of the parameter.
    //
    // Otherwise, in a variable or parameter declaration with a binding pattern name,
    // the contextual type of an initializer expression is the type implied by the binding pattern.
    //
    // Otherwise, in a binding pattern inside a variable or parameter declaration,
    // the contextual type of an initializer expression is the type annotation of the containing declaration, if present.
    internal Type getContextualTypeForInitializerExpression(Node node, ContextFlags contextFlags)
    {
        var declaration = node.Parent;
        var initializer = declaration.Initializer();
        if (node == initializer)
        {
            var result = getContextualTypeForVariableLikeDeclaration(declaration, contextFlags);
            if (result != null)
            {
                return result;
            }
            if ((contextFlags & ContextFlags.SkipBindingPatterns) == 0 && AstUtil.IsBindingPattern(declaration.Name()) && len(declaration.Name().Elements()) > 0)
            {
                return getTypeFromBindingPattern(declaration.Name(), true /*includePatternInType*/, false /*reportErrors*/);
            }
        }
        return null;
    }

    internal Type getContextualTypeForVariableLikeDeclaration(Node declaration, ContextFlags contextFlags)
    {
        var typeNode = declaration.Type();
        if (typeNode != null)
        {
            return getTypeFromTypeNode(typeNode);
        }
        switch (declaration.Kind)
        {
            case Kind.Parameter:
                return getContextuallyTypedParameterType(declaration);
            case Kind.BindingElement:
                return getContextualTypeForBindingElement(declaration, contextFlags);
            case Kind.PropertyDeclaration:
                if (AstUtil.IsStatic(declaration))
                {
                    return getContextualTypeForStaticPropertyDeclaration(declaration, contextFlags);
                }
                break;
        }
        // By default, do nothing and return nil - only the above cases have context implied by a parent
        return null;
    }

    // Return contextual type of parameter or undefined if no contextual type is available
    internal Type getContextuallyTypedParameterType(Node parameter)
    {
        var fn = parameter.Parent;
        if (!isContextSensitiveFunctionOrObjectLiteralMethod(fn))
        {
            return null;
        }
        var iife = AstUtil.GetImmediatelyInvokedFunctionExpression(fn);
        if (iife != null)
        {
            var args = getEffectiveCallArguments(iife);
            var indexOfParameter = Array.IndexOf(fn.Parameters(), parameter);
            if (hasDotDotDotToken(parameter))
            {
                return getSpreadArgumentType(args, indexOfParameter, len(args), anyType, null /*context*/, CheckMode.Normal);
            }
            ref var links = ref signatureLinks.Get(iife);
            var cached = links.resolvedSignature;
            links.resolvedSignature = anySignature;
            Type t;
            if (indexOfParameter < len(args))
            {
                t = getWidenedLiteralType(checkExpression(args[indexOfParameter]));
            }
            else if (parameter.Initializer() != null)
            {
                t = null;
            }
            else
            {
                t = undefinedWideningType;
            }
            links.resolvedSignature = cached;
            return t;
        }
        var contextualSignature = getContextualSignature(fn);
        if (contextualSignature != null)
        {
            var index = Array.IndexOf(fn.Parameters(), parameter) - CoreUtil.IfElse(AstUtil.GetThisParameter(fn) != null, 1, 0);
            if (hasDotDotDotToken(parameter) && CoreUtil.LastOrNil(fn.Parameters()) == parameter)
            {
                return getRestTypeAtPosition(contextualSignature, index, false);
            }
            return tryGetTypeAtPosition(contextualSignature, index);
        }
        return null;
    }

    internal bool isContextSensitiveFunctionOrObjectLiteralMethod(Node fn) =>
        (AstUtil.IsFunctionExpressionOrArrowFunction(fn) || AstUtil.IsObjectLiteralMethod(fn)) && isContextSensitiveFunctionLikeDeclaration(fn);

    internal Type getSpreadArgumentType(Node[] args, int index, int argCount, Type restType, InferenceContext context, CheckMode checkMode)
    {
        var inConstContext = isConstTypeVariable(restType, 0);
        if (argCount > 0 && index >= argCount - 1)
        {
            var arg = args[argCount - 1];
            if (isSpreadArgument(arg))
            {
                // We are inferring from a spread expression in the last argument position, i.e. both the parameter
                // and the argument are ...x forms.
                Type spreadType;
                if (AstUtil.IsSyntheticExpression(arg))
                {
                    spreadType = (Type)arg.AsSyntheticExpression().Type;
                }
                else
                {
                    spreadType = checkExpressionWithContextualType(arg.Expression(), restType, context, checkMode);
                }
                if (isArrayLikeType(spreadType))
                {
                    return getMutableArrayOrTupleType(spreadType);
                }
                if (AstUtil.IsSpreadElement(arg))
                {
                    arg = arg.Expression();
                }
                return createArrayTypeEx(checkIteratedTypeOrElementType(IterationUse.Spread, spreadType, undefinedType, arg), inConstContext);
            }
        }
        var types = new List<Type>();
        var infos = new List<TupleElementInfo>();
        for (var i = index; i < argCount; i++)
        {
            var arg = args[i];
            Type t;
            var info = new TupleElementInfo();
            if (isSpreadArgument(arg))
            {
                Type spreadType;
                if (AstUtil.IsSyntheticExpression(arg))
                {
                    spreadType = (Type)arg.AsSyntheticExpression().Type;
                }
                else
                {
                    spreadType = checkExpression(arg.Expression());
                }
                if (isArrayLikeType(spreadType))
                {
                    t = spreadType;
                    info.flags = ElementFlags.Variadic;
                }
                else
                {
                    if (AstUtil.IsSpreadElement(arg))
                    {
                        t = checkIteratedTypeOrElementType(IterationUse.Spread, spreadType, undefinedType, arg.Expression());
                    }
                    else
                    {
                        t = checkIteratedTypeOrElementType(IterationUse.Spread, spreadType, undefinedType, arg);
                    }
                    info.flags = ElementFlags.Rest;
                }
            }
            else
            {
                Type contextualType;
                if (isTupleType(restType))
                {
                    contextualType = CoreUtil.OrElse(getContextualTypeForElementExpression(restType, i - index, argCount - index, -1, -1), unknownType);
                }
                else
                {
                    contextualType = getIndexedAccessTypeEx(restType, getNumberLiteralType((Number)(i - index)), AccessFlags.Contextual, null, null);
                }
                var argType = checkExpressionWithContextualType(arg, contextualType, context, checkMode);
                var hasPrimitiveContextualType = inConstContext || maybeTypeOfKind(contextualType, TypeFlags.Primitive | TypeFlags.Index | TypeFlags.TemplateLiteral | TypeFlags.StringMapping);
                if (hasPrimitiveContextualType)
                {
                    t = getRegularTypeOfLiteralType(argType);
                }
                else
                {
                    t = getWidenedLiteralType(argType);
                }
                info.flags = ElementFlags.Required;
            }
            if (AstUtil.IsSyntheticExpression(arg) && arg.AsSyntheticExpression().TupleNameSource != null)
            {
                info.labeledDeclaration = arg.AsSyntheticExpression().TupleNameSource;
            }
            types.Add(t);
            infos.Add(info);
        }
        return createTupleTypeEx(types.ToArray(), infos.ToArray(), inConstContext && !someType(restType, isMutableArrayLikeType));
    }

    internal Type getMutableArrayOrTupleType(Type t)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return mapType(t, getMutableArrayOrTupleType);
        }
        if ((t.flags & TypeFlags.Any) != 0 || isMutableArrayOrTuple(getBaseConstraintOrType(t)))
        {
            return t;
        }
        if (isTupleType(t))
        {
            return createTupleTypeEx(getElementTypes(t), t.TargetTupleType().elementInfos, false /*readonly*/);
        }
        return createTupleTypeEx([t], [new TupleElementInfo { flags = ElementFlags.Variadic }], false);
    }

    internal Type getContextualTypeForBindingElement(Node declaration, ContextFlags contextFlags)
    {
        var name = declaration.PropertyNameOrName();
        if (AstUtil.IsBindingPattern(name) || AstUtil.IsComputedNonLiteralName(name))
        {
            return null;
        }
        var parent = declaration.Parent.Parent;
        var parentType = getContextualTypeForVariableLikeDeclaration(parent, contextFlags);
        if (parentType == null)
        {
            if (!AstUtil.IsBindingElement(parent) && parent.Initializer() != null)
            {
                parentType = checkDeclarationInitializer(parent, CoreUtil.IfElse(hasDotDotDotToken(declaration), CheckMode.RestBindingElement, CheckMode.Normal), null);
            }
        }
        if (parentType == null)
        {
            return null;
        }
        if (AstUtil.IsArrayBindingPattern(parent.Name()))
        {
            var index = Array.IndexOf(declaration.Parent.Elements(), declaration);
            if (index < 0)
            {
                return null;
            }
            return getContextualTypeForElementExpression(parentType, index, -1, -1, -1);
        }
        var nameType = getLiteralTypeFromPropertyName(name);
        if (isTypeUsableAsPropertyName(nameType))
        {
            return getTypeOfPropertyOfType(parentType, getPropertyNameFromType(nameType));
        }
        return null;
    }

    internal Type getContextualTypeForStaticPropertyDeclaration(Node declaration, ContextFlags contextFlags)
    {
        if (AstUtil.IsExpression(declaration.Parent))
        {
            // Don't contextually type a static property by its own class, its type might still be in-progress and that would cause spurious circularities
            var parentType = getContextualType(declaration.Parent, contextFlags);
            if (parentType != null && parentType.symbol != getSymbolOfDeclaration(declaration.Parent))
            {
                return getTypeOfPropertyOfContextualType(parentType, getSymbolOfDeclaration(declaration).Name());
            }
        }
        return null;
    }

    internal Type getContextualTypeForReturnExpression(Node node, ContextFlags contextFlags)
    {
        var fn = AstUtil.GetContainingFunction(node);
        if (fn != null)
        {
            var contextualReturnType = getContextualReturnType(fn, contextFlags);
            if (contextualReturnType != null)
            {
                var functionFlags = AstUtil.GetFunctionFlags(fn);
                if ((functionFlags & FunctionFlags.Generator) != 0)
                {
                    var isAsyncGenerator = (functionFlags & FunctionFlags.Async) != 0;
                    if ((contextualReturnType.flags & TypeFlags.Union) != 0)
                    {
                        contextualReturnType = filterType(contextualReturnType, t =>
                            getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Return, t, isAsyncGenerator) != null);
                    }
                    var iterationReturnType = getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Return, contextualReturnType, (functionFlags & FunctionFlags.Async) != 0);
                    if (iterationReturnType == null)
                    {
                        return null;
                    }
                    contextualReturnType = iterationReturnType;
                    // falls through to unwrap Promise for AsyncGenerators
                }
                if ((functionFlags & FunctionFlags.Async) != 0)
                {
                    // Get the awaited type without the `Awaited<T>` alias
                    var contextualAwaitedType = mapType(contextualReturnType, getAwaitedTypeNoAlias);
                    if (contextualAwaitedType == null)
                    {
                        return null;
                    }
                    return getUnionType([contextualAwaitedType, createPromiseLikeType(contextualAwaitedType)]);
                }
                // Regular function or Generator function
                return contextualReturnType;
            }
        }
        return null;
    }

    internal Type getContextualIterationType(IterationTypeKind kind, Node functionDecl)
    {
        var isAsync = (AstUtil.GetFunctionFlags(functionDecl) & FunctionFlags.Async) != 0;
        var contextualReturnType = getContextualReturnType(functionDecl, ContextFlags.None);
        if (contextualReturnType != null)
        {
            return getIterationTypeOfGeneratorFunctionReturnType(kind, contextualReturnType, isAsync);
        }
        return null;
    }

    internal Type getContextualReturnType(Node functionDecl, ContextFlags contextFlags)
    {
        // If the containing function has a return type annotation, is a constructor, or is a get accessor whose
        // corresponding set accessor has a type annotation, return statements in the function are contextually typed
        var returnType = getReturnTypeFromAnnotation(functionDecl);
        if (returnType != null)
        {
            return returnType;
        }
        // Otherwise, if the containing function is contextually typed by a function type with exactly one call signature
        // and that call signature is non-generic, return statements are contextually typed by the return type of the signature
        var signature = getContextualSignatureForFunctionLikeDeclaration(functionDecl);
        if (signature != null && !isResolvingReturnTypeOfSignature(signature))
        {
            var returnType2 = getReturnTypeOfSignature(signature);
            var functionFlags = AstUtil.GetFunctionFlags(functionDecl);
            if ((functionFlags & FunctionFlags.Generator) != 0)
            {
                return filterType(returnType2, t =>
                    (t.flags & (TypeFlags.AnyOrUnknown | TypeFlags.Void | TypeFlags.InstantiableNonPrimitive)) != 0 || checkGeneratorInstantiationAssignabilityToReturnType(t, functionFlags, null /*errorNode*/));
            }
            if ((functionFlags & FunctionFlags.Async) != 0)
            {
                return filterType(returnType2, t =>
                    (t.flags & (TypeFlags.AnyOrUnknown | TypeFlags.Void | TypeFlags.InstantiableNonPrimitive)) != 0 || getAwaitedTypeOfPromise(t) != null);
            }
            return returnType2;
        }
        var iife = AstUtil.GetImmediatelyInvokedFunctionExpression(functionDecl);
        if (iife != null)
        {
            return getContextualType(iife, contextFlags);
        }
        return null;
    }

    internal bool checkGeneratorInstantiationAssignabilityToReturnType(Type returnType, FunctionFlags functionFlags, Node errorNode)
    {
        // Naively, one could check that Generator<any, any, any> is assignable to the return type annotation.
        // However, that would not catch the error in the following case.
        //
        //    interface BadGenerator extends Iterable<number>, Iterator<string> { }
        //    function* g(): BadGenerator { } // Iterable and Iterator have different types!
        //
        var generatorYieldType = CoreUtil.OrElse(getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Yield, returnType, (functionFlags & FunctionFlags.Async) != 0), anyType);
        var generatorReturnType = CoreUtil.OrElse(getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Return, returnType, (functionFlags & FunctionFlags.Async) != 0), generatorYieldType);
        var generatorNextType = CoreUtil.OrElse(getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Next, returnType, (functionFlags & FunctionFlags.Async) != 0), unknownType);
        var generatorInstantiation = createGeneratorType(generatorYieldType, generatorReturnType, generatorNextType, (functionFlags & FunctionFlags.Async) != 0);
        return checkTypeAssignableTo(generatorInstantiation, returnType, errorNode, null);
    }

    internal Signature getContextualSignatureForFunctionLikeDeclaration(Node node)
    {
        // Only function expressions, arrow functions, and object literal methods are contextually typed.
        if (AstUtil.IsFunctionExpressionOrArrowFunction(node) || AstUtil.IsObjectLiteralMethod(node))
        {
            return getContextualSignature(node);
        }
        return null;
    }

    internal Type getContextualTypeForYieldOperand(Node node, ContextFlags contextFlags)
    {
        var fn = AstUtil.GetContainingFunction(node);
        if (fn != null)
        {
            var functionFlags = AstUtil.GetFunctionFlags(fn);
            var contextualReturnType = getContextualReturnType(fn, contextFlags);
            if (contextualReturnType != null)
            {
                var isAsyncGenerator = (functionFlags & FunctionFlags.Async) != 0;
                var isYieldStar = node.AsYieldExpression().AsteriskToken != null;
                if (!isYieldStar && (contextualReturnType.flags & TypeFlags.Union) != 0)
                {
                    contextualReturnType = filterType(contextualReturnType, t =>
                        getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Return, t, isAsyncGenerator) != null);
                }
                if (isYieldStar)
                {
                    var iterationTypes = getIterationTypesOfGeneratorFunctionReturnType(contextualReturnType, isAsyncGenerator);
                    var yieldType = CoreUtil.OrElse(iterationTypes.yieldType, silentNeverType);
                    var returnType = CoreUtil.OrElse(getContextualType(node, contextFlags), silentNeverType);
                    var nextType = CoreUtil.OrElse(iterationTypes.nextType, unknownType);
                    var generatorType = createGeneratorType(yieldType, returnType, nextType, false /*isAsyncGenerator*/);
                    if (isAsyncGenerator)
                    {
                        var asyncGeneratorType = createGeneratorType(yieldType, returnType, nextType, true /*isAsyncGenerator*/);
                        return getUnionType([generatorType, asyncGeneratorType]);
                    }
                    return generatorType;
                }
                return getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Yield, contextualReturnType, isAsyncGenerator);
            }
        }
        return null;
    }

    internal Type getContextualTypeForAwaitOperand(Node node, ContextFlags contextFlags)
    {
        var contextualType = getContextualType(node, contextFlags);
        if (contextualType != null)
        {
            var contextualAwaitedType = getAwaitedTypeNoAlias(contextualType);
            if (contextualAwaitedType != null)
            {
                return getUnionType([contextualAwaitedType, createPromiseLikeType(contextualAwaitedType)]);
            }
        }
        return null;
    }

    // In a typed function call, an argument or substitution expression is contextually typed by the type of the corresponding parameter.
    internal Type getContextualTypeForArgument(Node callTarget, Node arg)
    {
        var args = getEffectiveCallArguments(callTarget);
        var argIndex = args == null ? -1 : Array.IndexOf(args, arg);
        // -1 for e.g. the expression of a CallExpression, or the tag of a TaggedTemplateExpression
        if (argIndex == -1)
        {
            return null;
        }
        return getContextualTypeForArgumentAtIndex(callTarget, argIndex);
    }

    internal Type getContextualTypeForArgumentAtIndex(Node callTarget, int argIndex)
    {
        if (AstUtil.IsImportCall(callTarget))
        {
            if (argIndex == 0)
            {
                return stringType;
            }
            if (argIndex == 1)
            {
                return getGlobalImportCallOptionsType();
            }
            return anyType;
        }
        // If we're already in the process of resolving the given signature, don't resolve again as
        // that could cause infinite recursion. Instead, return anySignature.
        Signature signature;
        if (signatureLinks.Get(callTarget).resolvedSignature == resolvingSignature)
        {
            signature = resolvingSignature;
        }
        else
        {
            signature = getResolvedSignature(callTarget, null, CheckMode.Normal);
        }
        if (AstUtil.IsJsxOpeningLikeElement(callTarget) && argIndex == 0)
        {
            return getEffectiveFirstArgumentForJsxSignature(signature, callTarget);
        }
        var restIndex = len(signature.parameters) - 1;
        if (signatureHasRestParameter(signature) && argIndex >= restIndex)
        {
            return getIndexedAccessTypeEx(getTypeOfSymbol(signature.parameters[restIndex]), getNumberLiteralType((Number)(argIndex - restIndex)), AccessFlags.Contextual, null, null);
        }
        return getTypeAtPosition(signature, argIndex);
    }

    internal Type getContextualTypeForDecorator(Node decorator)
    {
        var signature = getDecoratorCallSignature(decorator);
        if (signature != null)
        {
            return getOrCreateTypeFromSignature(signature);
        }
        return null;
    }

    internal Type getContextualTypeForBinaryOperand(Node node, ContextFlags contextFlags)
    {
        var binary = node.Parent.AsBinaryExpression();
        var bt = binary.Type;
        if (bt != null)
        {
            return getTypeFromTypeNode(bt);
        }
        switch (binary.OperatorToken.Kind)
        {
            case Kind.EqualsToken:
            case Kind.AmpersandAmpersandEqualsToken:
            case Kind.BarBarEqualsToken:
            case Kind.QuestionQuestionEqualsToken:
                // In an assignment expression, the right operand is contextually typed by the type of the left operand
                // unless it's an assignment declaration.
                if (node == binary.Right)
                {
                    var target = AstUtil.GetLeftmostExpression(binary.Left, false);
                    if (!(AstUtil.IsIdentifier(target) && (getResolvedSymbol(target).Flags() & SymbolFlags.ModuleExports) != 0))
                    {
                        return getContextualTypeForAssignmentExpression(binary);
                    }
                }
                break;
            case Kind.BarBarToken:
            case Kind.QuestionQuestionToken:
            {
                // When an || expression has a contextual type, the operands are contextually typed by that type, except
                // when that type originates in a binding pattern, the right operand is contextually typed by the type of
                // the left operand. When an || expression has no contextual type, the right operand is contextually typed
                // by the type of the left operand, except for the special case of Javascript declarations of the form
                // `namespace.prop = namespace.prop || {}`.
                var t = getContextualType(binary.AsNode(), contextFlags);
                if (node == binary.Right && (t == null || patternForType.GetValueOrDefault(t) != null))
                {
                    return getTypeOfExpression(binary.Left);
                }
                return t;
            }
            case Kind.AmpersandAmpersandToken:
            case Kind.CommaToken:
                if (node == binary.Right)
                {
                    return getContextualType(binary.AsNode(), contextFlags);
                }
                break;
        }
        return null;
    }

    internal Type getContextualTypeForAssignmentExpression(BinaryExpression binary)
    {
        var left = binary.Left;
        if (AstUtil.IsAccessExpression(left))
        {
            var expr = left.Expression();
            switch (expr.Kind)
            {
                case Kind.Identifier:
                {
                    var symbol = getExportSymbolOfValueSymbolIfExported(getResolvedSymbol(expr));
                    if ((symbol.Flags() & SymbolFlags.ModuleExports) != 0)
                    {
                        // No contextual type for an expression of the form 'module.exports = expr'.
                        return null;
                    }
                    if (binary.Symbol != null)
                    {
                        // We have an assignment declaration (a binary expression with a symbol assigned by the binder) of the form
                        // 'F.id = expr' or 'F[xxx] = expr'. If 'F' is declared as a variable with a type annotation, we can obtain a
                        // contextual type from the annotated type without triggering a circularity. Otherwise, the assignment
                        // declaration has no contextual type.
                        if (symbol.ValueDeclaration() != null && AstUtil.IsVariableDeclaration(symbol.ValueDeclaration()))
                        {
                            var typeNode = symbol.ValueDeclaration().Type();
                            if (typeNode != null)
                            {
                                if (AstUtil.IsPropertyAccessExpression(left))
                                {
                                    return getTypeOfPropertyOfContextualType(getTypeFromTypeNode(typeNode), left.Name().Text());
                                }
                                var nameType = checkExpressionCached(left.AsElementAccessExpression().ArgumentExpression);
                                if (isTypeUsableAsPropertyName(nameType))
                                {
                                    return getTypeOfPropertyOfContextualTypeEx(getTypeFromTypeNode(typeNode), getPropertyNameFromType(nameType), nameType);
                                }
                                return getTypeOfExpression(left);
                            }
                        }
                        return null;
                    }
                    break;
                }
                case Kind.PropertyAccessExpression:
                case Kind.ElementAccessExpression:
                    if (binary.Symbol != null)
                    {
                        return null;
                    }
                    break;
                case Kind.ThisKeyword:
                {
                    Symbol symbol = null;
                    var thisType = getTypeOfExpression(expr);
                    if (AstUtil.IsPropertyAccessExpression(left))
                    {
                        var name = left.Name();
                        if (AstUtil.IsPrivateIdentifier(name))
                        {
                            if (thisType.symbol != null)
                            {
                                symbol = getPropertyOfType(thisType, BinderUtil.GetSymbolNameForPrivateIdentifier(thisType.symbol, name.Text()));
                            }
                        }
                        else
                        {
                            symbol = getPropertyOfType(thisType, name.Text());
                        }
                    }
                    else
                    {
                        var propType = checkExpressionCached(left.AsElementAccessExpression().ArgumentExpression);
                        if (isTypeUsableAsPropertyName(propType))
                        {
                            symbol = getPropertyOfType(thisType, getPropertyNameFromType(propType));
                        }
                    }
                    if (symbol != null)
                    {
                        var d = symbol.ValueDeclaration();
                        if (d != null && (AstUtil.IsPropertyDeclaration(d) || AstUtil.IsPropertySignatureDeclaration(d)) && d.Type() == null && d.Initializer() == null)
                        {
                            // No contextual type for 'this.xxx = expr', where xxx is declared as a property with no type annotation or initializer.
                            return null;
                        }
                    }
                    if (binary.Symbol != null && binary.Symbol.ValueDeclaration() != null && binary.Symbol.ValueDeclaration().Type() == null)
                    {
                        // We have an assignment declaration 'this.xxx = expr' with no (synthetic) type annotation
                        if (!AstUtil.IsObjectLiteralMethod(getThisContainer(expr, false, false)))
                        {
                            return null;
                        }
                        // and now for one single case of object literal methods
                        var name = AstUtil.GetElementOrPropertyAccessName(left);
                        if (name == null)
                        {
                            return null;
                        }
                        else
                        {
                            // !!! contextual typing for `this` in object literals
                            return null;
                        }
                    }
                    break;
                }
            }
        }
        return getTypeOfExpression(left);
    }

    internal Type getContextualTypeForObjectLiteralElement(Node element, ContextFlags contextFlags)
    {
        var et = element.Type();
        if (et != null && !AstUtil.IsObjectLiteralMethod(element))
        {
            return getTypeFromTypeNode(et);
        }
        var objectLiteral = element.Parent;
        var t = getApparentTypeOfContextualType(objectLiteral, contextFlags);
        if (t != null)
        {
            if (hasBindableName(element))
            {
                // For a (non-symbol) computed property, there is no reason to look up the name
                // in the type. It will just be "__computed", which does not appear in any
                // SymbolTable.
                var symbol = getSymbolOfDeclaration(element);
                return getTypeOfPropertyOfContextualTypeEx(t, symbol.Name(), valueSymbolLinks.Get(symbol).getNameType());
            }
            if (AstUtil.HasDynamicName(element))
            {
                var name = AstUtil.GetNameOfDeclaration(element);
                if (name != null && AstUtil.IsComputedPropertyName(name))
                {
                    var exprType = checkExpression(name.Expression());
                    if (isTypeUsableAsPropertyName(exprType))
                    {
                        var propType = getTypeOfPropertyOfContextualType(t, getPropertyNameFromType(exprType));
                        if (propType != null)
                        {
                            return propType;
                        }
                    }
                }
            }
            if (element.Name() != null)
            {
                var nameType = getLiteralTypeFromPropertyName(element.Name());
                // We avoid calling getApplicableIndexInfo here because it performs potentially expensive intersection reduction.
                return mapTypeEx(t, (c: this, nameType), static (st, t) =>
                {
                    var indexInfo = st.c.findApplicableIndexInfo(st.c.getIndexInfosOfStructuredType(t), st.nameType);
                    if (indexInfo == null)
                    {
                        return null;
                    }
                    return indexInfo.valueType;
                }, true /*noReductions*/);
            }
        }
        return null;
    }

    // In an object literal contextually typed by a type T, the contextual type of a property assignment is the type of
    // the matching property in T, if one exists. Otherwise, it is the type of the numeric index signature in T, if one
    // exists. Otherwise, it is the type of the string index signature in T, if one exists.
    internal Type getContextualTypeForObjectLiteralMethod(Node node, ContextFlags contextFlags)
    {
        if ((node.Flags & NodeFlags.InWithStatement) != 0)
        {
            // We cannot answer semantic questions within a with block, do not proceed any further
            return null;
        }
        return getContextualTypeForObjectLiteralElement(node, contextFlags);
    }

    internal Type getContextualTypeForElementExpression(Type t, int index, int length, int firstSpreadIndex, int lastSpreadIndex)
    {
        if (t == null)
        {
            return null;
        }
        // The captures are passed as state: a closure over the parameters would be allocated on every call.
        return mapTypeEx(t, (c: this, index, length, firstSpreadIndex, lastSpreadIndex), static (st, t) =>
        {
            var (c, index, length, firstSpreadIndex, lastSpreadIndex) = st;
            if (isTupleType(t))
            {
                // If index is before any spread element and within the fixed part of the contextual tuple type, return
                // the type of the contextual tuple element.
                if ((firstSpreadIndex < 0 || index < firstSpreadIndex) && index < t.TargetTupleType().fixedLength)
                {
                    return c.removeMissingType(c.getTypeArguments(t)[index], (t.TargetTupleType().elementInfos[index].flags & ElementFlags.Optional) != 0);
                }
                // When the length is known and the index is after all spread elements we compute the offset from the element
                // to the end and the number of ending fixed elements in the contextual tuple type.
                var offset = 0;
                if (length >= 0 && (lastSpreadIndex < 0 || index > lastSpreadIndex))
                {
                    offset = length - index;
                }
                var fixedEndLength = 0;
                if (offset > 0 && (t.TargetTupleType().combinedFlags & ElementFlags.Variable) != 0)
                {
                    fixedEndLength = getEndElementCount(t.TargetTupleType(), ElementFlags.Fixed);
                }
                // If the offset is within the ending fixed part of the contextual tuple type, return the type of the contextual
                // tuple element.
                if (offset > 0 && offset <= fixedEndLength)
                {
                    return c.getTypeArguments(t)[c.getTypeReferenceArity(t) - offset];
                }
                // Return a union of the possible contextual element types with no subtype reduction.
                var tupleIndex = t.TargetTupleType().fixedLength;
                if (firstSpreadIndex >= 0)
                {
                    tupleIndex = Math.Min(tupleIndex, firstSpreadIndex);
                }
                var endSkipCount = fixedEndLength;
                if (length >= 0 && lastSpreadIndex >= 0)
                {
                    endSkipCount = Math.Min(fixedEndLength, length - lastSpreadIndex);
                }
                return c.getElementTypeOfSliceOfTupleType(t, tupleIndex, endSkipCount, false /*writing*/, true /*noReductions*/);
            }
            // If element index is known and a contextual property with that name exists, return it. Otherwise return the
            // iterated or element type of the contextual type.
            if (firstSpreadIndex < 0 || index < firstSpreadIndex)
            {
                var propType = c.getTypeOfPropertyOfContextualType(t, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (propType != null)
                {
                    return propType;
                }
            }
            return c.getIteratedTypeOrElementType(IterationUse.Element, t, c.undefinedType, null /*errorNode*/, false /*checkAssignability*/);
        }, true /*noReductions*/);
    }

    // In a contextually typed conditional expression, the true/false expressions are contextually typed by the same type.
    internal Type getContextualTypeForConditionalOperand(Node node, ContextFlags contextFlags)
    {
        var conditional = node.Parent.AsConditionalExpression();
        if (node == conditional.WhenTrue || node == conditional.WhenFalse)
        {
            return getContextualType(node.Parent, contextFlags);
        }
        return null;
    }

    internal Type getContextualTypeForSubstitutionExpression(Node template, Node substitutionExpression)
    {
        if (AstUtil.IsTaggedTemplateExpression(template.Parent))
        {
            return getContextualTypeForArgument(template.Parent, substitutionExpression);
        }
        return null;
    }

    internal Type getContextualImportAttributeType(Node node) =>
        getTypeOfPropertyOfContextualType(getGlobalImportAttributesType(), node.Name().Text());

    // Returns the effective arguments for an expression that works like a function invocation.
    internal Node[] getEffectiveCallArguments(Node node)
    {
        if (AstUtil.IsJsxOpeningFragment(node))
        {
            // This attributes Type does not include a children property yet, the same way a fragment created with <React.Fragment> does not at this stage
            return [createSyntheticExpression(node, emptyFreshJsxObjectType, false, null)];
        }
        if (AstUtil.IsTaggedTemplateExpression(node))
        {
            var template = node.AsTaggedTemplateExpression().Template;
            var firstArg = createSyntheticExpression(template, getGlobalTemplateStringsArrayType(), false, null);
            if (!AstUtil.IsTemplateExpression(template))
            {
                return [firstArg];
            }
            var spans = template.AsTemplateExpression().TemplateSpans.Nodes;
            var args = new Node[spans.Length + 1];
            args[0] = firstArg;
            for (var i = 0; i < spans.Length; i++)
            {
                args[i + 1] = spans[i].Expression();
            }
            return args;
        }
        if (AstUtil.IsDecorator(node))
        {
            return getEffectiveDecoratorArguments(node);
        }
        if (AstUtil.IsBinaryExpression(node))
        {
            // Handles instanceof operator
            return [node.AsBinaryExpression().Left];
        }
        if (AstUtil.IsJsxOpeningLikeElement(node))
        {
            if (len(node.Attributes().Properties()) != 0 || (AstUtil.IsJsxOpeningElement(node) && len(node.Parent.Children().Nodes) != 0))
            {
                return [node.Attributes()];
            }
            return null;
        }
        {
            var args = node.Arguments();
            var spreadIndex = getSpreadArgumentIndex(args);
            if (spreadIndex >= 0)
            {
                // Create synthetic arguments from spreads of tuple types.
                var effectiveArgs = new List<Node>(spreadIndex);
                for (var j = 0; j < spreadIndex; j++)
                {
                    effectiveArgs.Add(args[j]);
                }
                for (var i = spreadIndex; i < args.Length; i++)
                {
                    var arg = args[i];
                    Type spreadType = null;
                    // We can call checkExpressionCached because spread expressions never have a contextual type.
                    if (AstUtil.IsSpreadElement(arg))
                    {
                        if (len(flowLoopStack) != 0)
                        {
                            spreadType = checkExpression(arg.Expression());
                        }
                        else
                        {
                            spreadType = checkExpressionCached(arg.Expression());
                        }
                    }
                    if (spreadType != null && isTupleType(spreadType))
                    {
                        var elementTypes = getElementTypes(spreadType);
                        for (var k = 0; k < elementTypes.Length; k++)
                        {
                            var t = elementTypes[k];
                            var elementInfos = spreadType.TargetTupleType().elementInfos;
                            var flags = elementInfos[k].flags;
                            var syntheticType = t;
                            if ((flags & ElementFlags.Rest) != 0)
                            {
                                syntheticType = createArrayType(t);
                            }
                            var syntheticArg = createSyntheticExpression(arg, syntheticType, (flags & ElementFlags.Variable) != 0, elementInfos[k].labeledDeclaration);
                            effectiveArgs.Add(syntheticArg);
                        }
                    }
                    else
                    {
                        effectiveArgs.Add(arg);
                    }
                }
                return effectiveArgs.ToArray();
            }
            return args;
        }
    }

    internal int getSpreadArgumentIndex(Node[] args) => CoreUtil.FindIndex(args, isSpreadArgument);
}

public static partial class CheckerUtil
{
    internal static bool isSpreadArgument(Node arg) =>
        AstUtil.IsSpreadElement(arg) || AstUtil.IsSyntheticExpression(arg) && arg.AsSyntheticExpression().IsSpread;
}

public sealed partial class Checker
{
    internal Node createSyntheticExpression(Node parent, Type t, bool isSpread, Node tupleNameSource)
    {
        var result = factory.NewSyntheticExpression(t, isSpread, tupleNameSource);
        result.Loc = parent.Loc;
        result.Parent = parent;
        return result;
    }

    internal (int, int) getSpreadIndices(Node node)
    {
        ref var links = ref arrayLiteralLinks.Get(node);
        if (!links.indicesComputed)
        {
            int first = -1, last = -1;
            var elements = node.Elements();
            for (var i = 0; i < len(elements); i++)
            {
                if (AstUtil.IsSpreadElement(elements[i]))
                {
                    if (first < 0)
                    {
                        first = i;
                    }
                    last = i;
                }
            }
            (links.firstSpreadIndex, links.lastSpreadIndex) = (first, last);
            links.indicesComputed = true;
        }
        return (links.firstSpreadIndex, links.lastSpreadIndex);
    }

    // Returns the synthetic argument list for a decorator invocation.
    internal Node[] getEffectiveDecoratorArguments(Node node)
    {
        var expr = node.Expression();
        var signature = getDecoratorCallSignature(node);
        if (signature != null)
        {
            var args = new Node[len(signature.parameters)];
            for (var i = 0; i < args.Length; i++)
            {
                args[i] = createSyntheticExpression(expr, getTypeOfSymbol(signature.parameters[i]), false, null);
            }
            return args;
        }
        throw new InvalidOperationException("Decorator signature not found");
    }

    internal Signature getDecoratorCallSignature(Node decorator)
    {
        if (legacyDecorators)
        {
            return getLegacyDecoratorCallSignature(decorator);
        }
        return getESDecoratorCallSignature(decorator);
    }
}

public sealed partial class Checker
{
    internal Signature getLegacyDecoratorCallSignature(Node decorator)
    {
        var node = decorator.Parent;
        ref var links = ref signatureLinks.Get(node);
        if (links.decoratorSignature == null)
        {
            links.decoratorSignature = anySignature;
            switch (node.Kind)
            {
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                {
                    // For a class decorator, the `target` is the type of the class (e.g. the
                    // "static" or "constructor" side of the class).
                    var targetType = getTypeOfSymbol(getSymbolOfDeclaration(node));
                    var targetParam = newParameter("target", targetType);
                    links.decoratorSignature = newCallSignature(null, null, [targetParam], getUnionType([targetType, voidType]));
                    break;
                }
                case Kind.Parameter:
                {
                    if (!AstUtil.IsConstructorDeclaration(node.Parent) && !(AstUtil.IsMethodDeclaration(node.Parent) || AstUtil.IsSetAccessorDeclaration(node.Parent) && AstUtil.IsClassLike(node.Parent.Parent)))
                    {
                        break;
                    }
                    if (AstUtil.GetThisParameter(node.Parent) == node)
                    {
                        break;
                    }
                    var index = Array.IndexOf(node.Parent.Parameters(), node) - CoreUtil.IfElse(AstUtil.GetThisParameter(node.Parent) != null, 1, 0);
                    Debug.Assert(index >= 0);
                    // A parameter declaration decorator will have three arguments (see `ParameterDecorator` in
                    // core.d.ts).
                    Type targetType;
                    Type keyType;
                    if (AstUtil.IsConstructorDeclaration(node.Parent))
                    {
                        targetType = getTypeOfSymbol(getSymbolOfDeclaration(node.Parent.Parent));
                        keyType = undefinedType;
                    }
                    else
                    {
                        targetType = getParentTypeOfClassElement(node.Parent);
                        keyType = getClassElementPropertyKeyType(node.Parent);
                    }
                    var indexType = getNumberLiteralType((Number)index);
                    var targetParam = newParameter("target", targetType);
                    var keyParam = newParameter("propertyKey", keyType);
                    var indexParam = newParameter("parameterIndex", indexType);
                    links.decoratorSignature = newCallSignature(null, null, [targetParam, keyParam, indexParam], voidType);
                    break;
                }
                case Kind.MethodDeclaration:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                case Kind.PropertyDeclaration:
                {
                    if (!AstUtil.IsClassLike(node.Parent))
                    {
                        break;
                    }
                    // A method or accessor declaration decorator will have either two or three arguments (see
                    // `PropertyDecorator` and `MethodDecorator` in core.d.ts).
                    var targetType = getParentTypeOfClassElement(node);
                    var targetParam = newParameter("target", targetType);
                    var keyType = getClassElementPropertyKeyType(node);
                    var keyParam = newParameter("propertyKey", keyType);
                    var returnType = voidType;
                    if (!AstUtil.IsPropertyDeclaration(node))
                    {
                        returnType = newTypedPropertyDescriptorType(getTypeOfNode(node));
                    }
                    var hasPropDesc = !AstUtil.IsPropertyDeclaration(node) || AstUtil.HasAccessorModifier(node);
                    if (hasPropDesc)
                    {
                        var descriptorType = newTypedPropertyDescriptorType(getTypeOfNode(node));
                        var descriptorParam = newParameter("descriptor", descriptorType);
                        links.decoratorSignature = newCallSignature(null, null, [targetParam, keyParam, descriptorParam], getUnionType([returnType, voidType]));
                    }
                    else
                    {
                        links.decoratorSignature = newCallSignature(null, null, [targetParam, keyParam], getUnionType([returnType, voidType]));
                    }
                    break;
                }
            }
        }
        if (links.decoratorSignature == anySignature)
        {
            return null;
        }
        return links.decoratorSignature;
    }

    internal Signature getESDecoratorCallSignature(Node decorator)
    {
        // We are considering a future change that would allow the type of a decorator to affect the type of the
        // class and its members, such as a `@Stringify` decorator changing the type of a `number` field to `string`, or
        // a `@Callable` decorator adding a call signature to a `class`. The type arguments for the various context
        // types may eventually change to reflect such mutations.
        //
        // In some cases we describe such potential mutations as coming from a "prior decorator application". It is
        // important to note that, while decorators are *evaluated* left to right, they are *applied* right to left
        // to preserve f ৹ g -> f(g(x)) application order. In these cases, a "prior" decorator usually means the
        // next decorator following this one in document order.
        //
        // The "original type" of a class or member is the type it was declared as, or the type we infer from
        // initializers, before _any_ decorators are applied.
        //
        // The type of a class or member that is a result of a prior decorator application represents the
        // "current type", i.e., the type for the declaration at the time the decorator is _applied_.
        //
        // The type of a class or member that is the result of the application of *all* relevant decorators is the
        // "final type".
        //
        // Any decorator that allows mutation or replacement will also refer to an "input type" and an
        // "output type". The "input type" corresponds to the "current type" of the declaration, while the
        // "output type" will become either the "input type/current type" for a subsequent decorator application,
        // or the "final type" for the decorated declaration.
        //
        // It is important to understand decorator application order as it relates to how the "current", "input",
        // "output", and "final" types will be determined:
        //
        //  @E2 @E1 class SomeClass {
        //      @A2 @A1 static f() {}
        //      @B2 @B1 g() {}
        //      @C2 @C1 static x;
        //      @D2 @D1 y;
        //  }
        //
        // Per [the specification][1], decorators are applied in the following order:
        //
        // 1. For each static method (incl. get/set methods and `accessor` fields), in document order:
        //    a. Apply each decorator for that method, in reverse order (`A1`, `A2`).
        // 2. For each instance method (incl. get/set methods and `accessor` fields), in document order:
        //    a. Apply each decorator for that method, in reverse order (`B1`, `B2`).
        // 3. For each static field (excl. auto-accessors), in document order:
        //    a. Apply each decorator for that field, in reverse order (`C1`, `C2`).
        // 4. For each instance field (excl. auto-accessors), in document order:
        //    a. Apply each decorator for that field, in reverse order (`D1`, `D2`).
        // 5. Apply each decorator for the class, in reverse order (`E1`, `E2`).
        //
        // As a result, "current" types at each decorator application are as follows:
        // - For `A1`, the "current" types of the class and method are their "original" types.
        // - For `A2`, the "current type" of the method is the "output type" of `A1`, and the "current type" of the
        //   class is the type of `SomeClass` where `f` is the "output type" of `A1`. This becomes the "final type"
        //   of `f`.
        // - For `B1`, the "current type" of the method is its "original type", and the "current type" of the class
        //   is the type of `SomeClass` where `f` now has its "final type".
        // - etc.
        //
        // [1]: https://arai-a.github.io/ecma262-compare/?pr=2417&id=sec-runtime-semantics-classdefinitionevaluation
        //
        // This seems complicated at first glance, but is not unlike our existing inference for functions:
        //
        //  declare function pipe<Original, A1, A2, B1, B2, C1, C2, D1, D2, E1, E2>(
        //      original: Original,
        //      a1: (input: Original, context: Context<E2>) => A1,
        //      a2: (input: A1, context: Context<E2>) => A2,
        //      b1: (input: A2, context: Context<E2>) => B1,
        //      b2: (input: B1, context: Context<E2>) => B2,
        //      c1: (input: B2, context: Context<E2>) => C1,
        //      c2: (input: C1, context: Context<E2>) => C2,
        //      d1: (input: C2, context: Context<E2>) => D1,
        //      d2: (input: D1, context: Context<E2>) => D2,
        //      e1: (input: D2, context: Context<E2>) => E1,
        //      e2: (input: E1, context: Context<E2>) => E2,
        //  ): E2;

        // When a decorator is applied, it is passed two arguments: "target", which is a value representing the
        // thing being decorated (constructors for classes, functions for methods/accessors, `undefined` for fields,
        // and a `{ get, set }` object for auto-accessors), and "context", which is an object that provides
        // reflection information about the decorated element, as well as the ability to add additional "extra"
        // initializers. In most cases, the "target" argument corresponds to the "input type" in some way, and the
        // return value similarly corresponds to the "output type" (though if the "output type" is `void` or
        // `undefined` then the "output type" is the "input type").
        var node = decorator.Parent;
        ref var links = ref signatureLinks.Get(node);
        if (links.decoratorSignature == null)
        {
            links.decoratorSignature = anySignature;
            switch (node.Kind)
            {
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                {
                    // Class decorators have a `context` of `ClassDecoratorContext<Class>`, where the `Class` type
                    // argument will be the "final type" of the class after all decorators are applied.
                    var targetType = getTypeOfSymbol(getSymbolOfDeclaration(node));
                    var contextType = newClassDecoratorContextType(targetType);
                    links.decoratorSignature = newESDecoratorCallSignature(targetType, contextType, targetType);
                    break;
                }
                case Kind.MethodDeclaration:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                {
                    if (!AstUtil.IsClassLike(node.Parent))
                    {
                        break;
                    }
                    // Method decorators have a `context` of `ClassMethodDecoratorContext<This, Value>`, where the
                    // `Value` type argument corresponds to the "final type" of the method.
                    //
                    // Getter decorators have a `context` of `ClassGetterDecoratorContext<This, Value>`, where the
                    // `Value` type argument corresponds to the "final type" of the value returned by the getter.
                    //
                    // Setter decorators have a `context` of `ClassSetterDecoratorContext<This, Value>`, where the
                    // `Value` type argument corresponds to the "final type" of the parameter of the setter.
                    //
                    // In all three cases, the `This` type argument is the "final type" of either the class or
                    // instance, depending on whether the member was `static`.
                    Type valueType;
                    if (AstUtil.IsMethodDeclaration(node))
                    {
                        valueType = getOrCreateTypeFromSignature(getSignatureFromDeclaration(node));
                    }
                    else
                    {
                        valueType = getTypeOfNode(node);
                    }
                    Type thisType;
                    if (AstUtil.HasStaticModifier(node))
                    {
                        thisType = getTypeOfSymbol(getSymbolOfDeclaration(node.Parent));
                    }
                    else
                    {
                        thisType = getDeclaredTypeOfClassOrInterface(getSymbolOfDeclaration(node.Parent));
                    }
                    // We wrap the "input type", if necessary, to match the decoration target. For getters this is
                    // something like `() => inputType`, for setters it's `(value: inputType) => void` and for
                    // methods it is just the input type.
                    Type targetType;
                    if (AstUtil.IsGetAccessorDeclaration(node))
                    {
                        targetType = newGetterFunctionType(valueType);
                    }
                    else if (AstUtil.IsSetAccessorDeclaration(node))
                    {
                        targetType = newSetterFunctionType(valueType);
                    }
                    else
                    {
                        targetType = valueType;
                    }
                    var contextType = newClassMemberDecoratorContextTypeForNode(node, thisType, valueType);
                    links.decoratorSignature = newESDecoratorCallSignature(targetType, contextType, targetType);
                    break;
                }
                case Kind.PropertyDeclaration:
                {
                    if (!AstUtil.IsClassLike(node.Parent))
                    {
                        break;
                    }
                    // Field decorators have a `context` of `ClassFieldDecoratorContext<This, Value>` and
                    // auto-accessor decorators have a `context` of `ClassAccessorDecoratorContext<This, Value>. In
                    // both cases, the `This` type argument is the "final type" of either the class or instance,
                    // depending on whether the member was `static`, and the `Value` type argument corresponds to
                    // the "final type" of the value stored in the field.
                    var valueType = getTypeOfNode(node);
                    Type thisType;
                    if (AstUtil.HasStaticModifier(node))
                    {
                        thisType = getTypeOfSymbol(getSymbolOfDeclaration(node.Parent));
                    }
                    else
                    {
                        thisType = getDeclaredTypeOfClassOrInterface(getSymbolOfDeclaration(node.Parent));
                    }
                    // The `target` of an auto-accessor decorator is a `{ get, set }` object, representing the
                    // runtime-generated getter and setter that are added to the class/prototype. The `target` of a
                    // regular field decorator is always `undefined` as it isn't installed until it is initialized.
                    Type targetType;
                    if (AstUtil.HasAccessorModifier(node))
                    {
                        targetType = newClassAccessorDecoratorTargetType(thisType, valueType);
                    }
                    else
                    {
                        targetType = undefinedType;
                    }
                    // We wrap the "output type" depending on the declaration. For auto-accessors, we wrap the
                    // "output type" in a `ClassAccessorDecoratorResult<This, In, Out>` type, which allows for
                    // mutation of the runtime-generated getter and setter, as well as the injection of an
                    // initializer mutator. For regular fields, we wrap the "output type" in an initializer mutator.
                    Type returnType;
                    if (AstUtil.HasAccessorModifier(node))
                    {
                        returnType = newClassAccessorDecoratorResultType(thisType, valueType);
                    }
                    else
                    {
                        returnType = newClassFieldDecoratorInitializerMutatorType(thisType, valueType);
                    }
                    var contextType = newClassMemberDecoratorContextTypeForNode(node, thisType, valueType);
                    links.decoratorSignature = newESDecoratorCallSignature(targetType, contextType, returnType);
                    break;
                }
            }
        }
        if (links.decoratorSignature == anySignature)
        {
            return null;
        }
        return links.decoratorSignature;
    }
}

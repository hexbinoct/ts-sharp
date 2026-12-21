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
            var links = valueSymbolLinks.Get(symbol);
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
            var normalizedTypes = CoreUtil.SameMap(types, u => getNormalizedType(u, writing));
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
        foreach (var u in t.Types())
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

    internal Type extractTypesOfKind(Type t, TypeFlags kind) => filterType(t, t => (t.flags & kind) != 0);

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
        foreach (var p in getPropertiesOfObjectType(t))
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
                    var res = AstUtil.FindManyAncestors(location, AstUtil.IsMetaProperty, AstUtil.IsDecorator, AstUtil.IsForInOrOfStatement, AstUtil.IsComputedPropertyName, AstUtil.IsHeritageClause);
                    var metaProperty = res[0];
                    var decorator = res[1];
                    var forNode = res[2];
                    var computedName = res[3];
                    var heritageClause = res[4];
                    if (metaProperty != null)
                    {
                        return; // identifiers in meta properties shouldn't be resolved, but are expressions, so must be filtered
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
                    // Identifiers in expression contexts are emitted, so we need to follow their referenced aliases and mark them as used
                    // Some non-expression identifiers are also treated as expression identifiers for this purpose, eg, `a` in `b = {a}` or `q` in `import r = q`
                    // This is the exception, rather than the rule - most non-expression identifiers are declaration names.
                    if ((AstUtil.IsExpressionNode(location) ||
                        AstUtil.IsShorthandPropertyAssignment(location.Parent)) &&
                        shouldMarkIdentifierAliasReferenced(location))
                    {
                        if (AstUtil.IsPropertyAccessOrQualifiedName(location.Parent))
                        {
                            Node left;
                            if (AstUtil.IsPropertyAccessExpression(location.Parent))
                            {
                                left = location.Parent.Expression();
                            }
                            else
                            {
                                left = location.Parent.AsQualifiedName().Left;
                            }
                            if (left != location)
                            {
                                return; // Only mark the LHS (the RHS is a property lookup)
                            }
                        }
                        markIdentifierAliasReferenced(location);
                        return;
                    }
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
        foreach (var signature in getSignaturesOfSymbol(symbol))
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
        var links = aliasSymbolLinks.Get(symbol);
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
                foreach (var decl in rootSymbol.Declarations())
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

    internal Type removeDefinitelyFalsyTypes(Type t) => filterType(t, t => hasTypeFacts(t, TypeFacts.Truthy));

    internal Type extractDefinitelyFalsyTypes(Type t) => mapType(t, getDefinitelyFalsyPartOfType);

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
            foreach (var d in t.symbol.Declarations())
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

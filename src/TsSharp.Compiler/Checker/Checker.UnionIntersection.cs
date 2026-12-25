// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 26442-28796: unit and literal types, mapType,
// union and intersection construction and reduction, index types, indexed access types, substitution types, base
// constraints, type kind predicates).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.JsNum;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // C#-only helper for part E: Go's slices.Delete(s, i, i+1) on a slice used as a value (returns a shorter copy).
    internal static T[] partE_delete<T>(T[] s, int i)
    {
        var result = new T[s.Length - 1];
        Array.Copy(s, 0, result, 0, i);
        Array.Copy(s, i + 1, result, i, s.Length - i - 1);
        return result;
    }

    internal static bool isNeitherUnitTypeNorNever(Type t) => (t.flags & (TypeFlags.Unit | TypeFlags.Never)) == 0;

    internal static bool isUnitType(Type t) => (t.flags & TypeFlags.Unit) != 0;
}

public sealed partial class Checker
{
    internal bool isUnitLikeType(Type t)
    {
        // Intersections that reduce to 'never' (e.g. 'T & null' where 'T extends {}') are not unit types.
        t = getBaseConstraintOrType(t);
        // Scan intersections such that tagged literal types are considered unit types.
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Some(t.AsIntersectionType().types, isUnitType);
        }
        return isUnitType(t);
    }

    internal Type extractUnitType(Type t)
    {
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            var u = CoreUtil.Find(t.AsIntersectionType().types, isUnitType);
            if (u != null)
            {
                return u;
            }
        }
        return t;
    }

    internal Type getBaseTypeOfLiteralType(Type t)
    {
        if ((t.flags & TypeFlags.EnumLike) != 0)
        {
            return getBaseTypeOfEnumLikeType(t);
        }
        if ((t.flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0)
        {
            return stringType;
        }
        if ((t.flags & TypeFlags.NumberLiteral) != 0)
        {
            return numberType;
        }
        if ((t.flags & TypeFlags.BigIntLiteral) != 0)
        {
            return bigintType;
        }
        if ((t.flags & TypeFlags.BooleanLiteral) != 0)
        {
            return booleanType;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return getBaseTypeOfLiteralTypeUnion(t);
        }
        return t;
    }

    // This like getBaseTypeOfLiteralType, but instead treats enum literals as strings/numbers instead
    // of returning their enum base type (which depends on the types of other literals in the enum).
    internal Type getBaseTypeOfLiteralTypeForComparison(Type t)
    {
        if ((t.flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0)
        {
            return stringType;
        }
        if ((t.flags & (TypeFlags.NumberLiteral | TypeFlags.Enum)) != 0)
        {
            return numberType;
        }
        if ((t.flags & TypeFlags.BigIntLiteral) != 0)
        {
            return bigintType;
        }
        if ((t.flags & TypeFlags.BooleanLiteral) != 0)
        {
            return booleanType;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return mapType(t, getBaseTypeOfLiteralTypeForComparison);
        }
        return t;
    }

    internal Type getBaseTypeOfEnumLikeType(Type t)
    {
        if ((t.flags & TypeFlags.EnumLike) != 0 && (t.symbol.Flags() & SymbolFlags.EnumMember) != 0)
        {
            return getDeclaredTypeOfSymbol(getParentOfSymbol(t.symbol));
        }
        return t;
    }

    internal Type getBaseTypeOfLiteralTypeUnion(Type t)
    {
        var key = new CachedTypeKey { kind = CachedTypeKind.LiteralUnionBaseType, typeId = t.id };
        if (cachedTypes.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var result = mapType(t, getBaseTypeOfLiteralType);
        cachedTypes[key] = result;
        return result;
    }

    internal Type getWidenedLiteralType(Type t)
    {
        if ((t.flags & TypeFlags.EnumLike) != 0 && isFreshLiteralType(t))
        {
            return getBaseTypeOfEnumLikeType(t);
        }
        if ((t.flags & TypeFlags.StringLiteral) != 0 && isFreshLiteralType(t))
        {
            return stringType;
        }
        if ((t.flags & TypeFlags.NumberLiteral) != 0 && isFreshLiteralType(t))
        {
            return numberType;
        }
        if ((t.flags & TypeFlags.BigIntLiteral) != 0 && isFreshLiteralType(t))
        {
            return bigintType;
        }
        if ((t.flags & TypeFlags.BooleanLiteral) != 0 && isFreshLiteralType(t))
        {
            return booleanType;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return mapType(t, getWidenedLiteralType);
        }
        return t;
    }

    internal Type getWidenedUniqueESSymbolType(Type t)
    {
        if ((t.flags & TypeFlags.UniqueESSymbol) != 0)
        {
            return esSymbolType;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return mapType(t, getWidenedUniqueESSymbolType);
        }
        return t;
    }

    internal Type getWidenedLiteralLikeTypeForContextualType(Type t, Type contextualType)
    {
        if (!isLiteralOfContextualType(t, contextualType))
        {
            t = getWidenedUniqueESSymbolType(getWidenedLiteralType(t));
        }
        return getRegularTypeOfLiteralType(t);
    }

    internal bool isLiteralOfContextualType(Type candidateType, Type contextualType)
    {
        if (contextualType != null)
        {
            if ((contextualType.flags & TypeFlags.UnionOrIntersection) != 0)
            {
                return CoreUtil.Some(contextualType.Types(), (c: this, candidateType), static (st, t) => st.c.isLiteralOfContextualType(st.candidateType, t)); // state: no closure per call
            }
            if ((contextualType.flags & TypeFlags.InstantiableNonPrimitive) != 0)
            {
                // If the contextual type is a type variable constrained to a primitive type, consider
                // this a literal context for literals of that primitive type. For example, given a
                // type parameter 'T extends string', infer string literal types for T.
                var constraint = getBaseConstraintOfType(contextualType);
                if (constraint == null)
                {
                    constraint = unknownType;
                }
                return maybeTypeOfKind(constraint, TypeFlags.String) && maybeTypeOfKind(candidateType, TypeFlags.StringLiteral) ||
                    maybeTypeOfKind(constraint, TypeFlags.Number) && maybeTypeOfKind(candidateType, TypeFlags.NumberLiteral) ||
                    maybeTypeOfKind(constraint, TypeFlags.BigInt) && maybeTypeOfKind(candidateType, TypeFlags.BigIntLiteral) ||
                    maybeTypeOfKind(constraint, TypeFlags.ESSymbol) && maybeTypeOfKind(candidateType, TypeFlags.UniqueESSymbol) ||
                    isLiteralOfContextualType(candidateType, constraint);
            }
            // If the contextual type is a literal of a particular primitive type, we consider this a
            // literal context for all literals of that primitive type.
            return (contextualType.flags & (TypeFlags.StringLiteral | TypeFlags.Index | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0 && maybeTypeOfKind(candidateType, TypeFlags.StringLiteral) ||
                (contextualType.flags & TypeFlags.NumberLiteral) != 0 && maybeTypeOfKind(candidateType, TypeFlags.NumberLiteral) ||
                (contextualType.flags & TypeFlags.BigIntLiteral) != 0 && maybeTypeOfKind(candidateType, TypeFlags.BigIntLiteral) ||
                (contextualType.flags & TypeFlags.BooleanLiteral) != 0 && maybeTypeOfKind(candidateType, TypeFlags.BooleanLiteral) ||
                (contextualType.flags & TypeFlags.UniqueESSymbol) != 0 && maybeTypeOfKind(candidateType, TypeFlags.UniqueESSymbol);
        }
        return false;
    }

    internal Type mapTypeWithAlias(Type t, Func<Type, Type> f, TypeAlias alias) =>
        mapTypeWithAlias(t, f, static (f, u) => f(u), alias);

    internal Type mapType(Type t, Func<Type, Type> f) => mapTypeEx(t, f, false /*noReductions*/);

    internal Type mapTypeEx(Type t, Func<Type, Type> f, bool noReductions) =>
        mapTypeEx(t, f, static (f, u) => f(u), noReductions);

    // The <TState> overloads of mapType, filterType, someType and everyType take what the Go closure captures as
    // explicit state, so hot callers can pass a static lambda instead of allocating a closure and a delegate per
    // call. The overloads without state forward to them.
    internal Type mapTypeWithAlias<TState>(Type t, TState state, Func<TState, Type, Type> f, TypeAlias alias)
    {
        if ((t.flags & TypeFlags.Union) != 0 && alias != null)
        {
            return getUnionTypeEx(CoreUtil.Map(t.Types(), state, f), UnionReduction.Literal, alias, null);
        }
        return mapType(t, state, f);
    }

    internal Type mapType<TState>(Type t, TState state, Func<TState, Type, Type> f) =>
        mapTypeEx(t, state, f, false /*noReductions*/);

    internal Type mapTypeEx<TState>(Type t, TState state, Func<TState, Type, Type> f, bool noReductions)
    {
        if ((t.flags & TypeFlags.Never) != 0)
        {
            return t;
        }
        if ((t.flags & TypeFlags.Union) == 0)
        {
            return f(state, t);
        }
        var u = t.AsUnionType();
        var types = u.types;
        if (u.origin != null && (u.origin.flags & TypeFlags.Union) != 0)
        {
            types = u.origin.Types();
        }
        temporaryTypeSet set = null;
        try
        {
            List<Type> mappedTypes = null;
            var changed = false;
            for (var i = 0; i < types.Length; i++)
            {
                var s = types[i];
                Type mapped;
                if ((s.flags & TypeFlags.Union) != 0)
                {
                    mapped = mapTypeEx(s, state, f, noReductions);
                }
                else
                {
                    mapped = f(state, s);
                }
                if (mapped != s && !changed)
                {
                    changed = true;
                    set = getTemporaryTypeSet();
                    mappedTypes = set.values;
                    mappedTypes.Clear();
                    mappedTypes.AddRange(types.AsSpan(0, i));
                }
                if (changed && mapped != null)
                {
                    mappedTypes.Add(mapped);
                }
            }
            if (changed)
            {
                if (mappedTypes.Count == 0)
                {
                    return null;
                }
                return getUnionTypeEx(mappedTypes.ToArray(), CoreUtil.IfElse(noReductions, UnionReduction.None, UnionReduction.Literal), null /*alias*/, null /*origin*/);
            }
            return t;
        }
        finally
        {
            if (set != null)
            {
                releaseTemporaryTypeSet(set);
            }
        }
    }

    internal Type getUnionOrIntersectionType(Type[] types, bool isUnion, UnionReduction unionReduction)
    {
        if (isUnion)
        {
            return getUnionTypeEx(types, unionReduction, null, null);
        }
        return getIntersectionType(types);
    }

    internal Type getUnionType(Type[] types) => getUnionTypeEx(types, UnionReduction.Literal, null /*alias*/, null /*origin*/);

    // We sort and deduplicate the constituent types based on object identity. If the subtypeReduction
    // flag is specified we also reduce the constituent type set to only include types that aren't subtypes
    // of other types. Subtype reduction is expensive for large union types and is possible only when union
    // types are known not to circularly reference themselves (as is the case with union types created by
    // expression constructs such as array literals and the || and ?: operators). Named types can
    // circularly reference themselves and therefore cannot be subtype reduced during their declaration.
    // For example, "type Item = string | (() => Item" is a named type that circularly references itself.
    internal Type getUnionTypeEx(Type[] types, UnionReduction unionReduction, TypeAlias alias, Type origin)
    {
        if (len(types) == 0)
        {
            return neverType;
        }
        if (len(types) == 1)
        {
            return types[0];
        }
        // We optimize for the common case of unioning a union type with some other type (such as `undefined`).
        if (len(types) == 2 && origin == null && ((types[0].flags & TypeFlags.Union) != 0 || (types[1].flags & TypeFlags.Union) != 0))
        {
            var id1 = types[0].id;
            var id2 = types[1].id;
            if (id1 > id2)
            {
                (id1, id2) = (id2, id1);
            }
            var key = new UnionOfUnionKey { id1 = id1, id2 = id2, r = unionReduction, a = getAliasKey(alias) };
            var t = unionOfUnionTypes.GetValueOrDefault(key);
            if (t == null)
            {
                t = getUnionTypeWorker(types, unionReduction, alias, null /*origin*/);
                unionOfUnionTypes[key] = t;
            }
            return t;
        }
        return getUnionTypeWorker(types, unionReduction, alias, origin);
    }

    internal Type getUnionTypeWorker(Type[] types, UnionReduction unionReduction, TypeAlias alias, Type origin)
    {
        var set = getTemporaryTypeSet();
        try
        {
            set.values.Clear();
            // PERF: Go passes set.values[:0] and appends to it; the C# core appends to the temporary set's List.
            var includes = addTypesToUnion_core(types, set.values);
            var typeSet = set.values.ToArray();
            if (unionReduction != UnionReduction.None)
            {
                if ((includes & TypeFlags.AnyOrUnknown) != 0)
                {
                    if ((includes & TypeFlags.Any) != 0)
                    {
                        if ((includes & TypeFlags.IncludesWildcard) != 0)
                        {
                            return wildcardType;
                        }
                        if ((includes & TypeFlags.IncludesError) != 0)
                        {
                            return errorType;
                        }
                        return anyType;
                    }
                    return unknownType;
                }
                if ((includes & TypeFlags.Undefined) != 0)
                {
                    // If type set contains both undefinedType and missingType, remove missingType
                    if (typeSet.Length >= 2 && typeSet[0] == undefinedType && typeSet[1] == missingType)
                    {
                        typeSet = partE_delete(typeSet, 1);
                    }
                }
                if ((includes & (TypeFlags.Enum | TypeFlags.Literal | TypeFlags.UniqueESSymbol | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0 ||
                    (includes & TypeFlags.Void) != 0 && (includes & TypeFlags.Undefined) != 0)
                {
                    typeSet = removeRedundantLiteralTypes(typeSet, includes, (unionReduction & UnionReduction.Subtype) != 0);
                }
                if ((includes & TypeFlags.StringLiteral) != 0 && (includes & (TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0)
                {
                    typeSet = removeStringLiteralsMatchedByTemplateLiterals(typeSet);
                }
                if ((includes & TypeFlags.IncludesConstrainedTypeVariable) != 0)
                {
                    typeSet = removeConstrainedTypeVariables(typeSet);
                }
                if (unionReduction == UnionReduction.Subtype)
                {
                    typeSet = removeSubtypes(typeSet, (includes & TypeFlags.Object) != 0);
                    if (typeSet == null)
                    {
                        return errorType;
                    }
                }
                if (typeSet.Length == 0)
                {
                    if ((includes & TypeFlags.Null) != 0)
                    {
                        if ((includes & TypeFlags.IncludesNonWideningType) != 0)
                        {
                            return nullType;
                        }
                        return nullWideningType;
                    }
                    if ((includes & TypeFlags.Undefined) != 0)
                    {
                        if ((includes & TypeFlags.IncludesNonWideningType) != 0)
                        {
                            return undefinedType;
                        }
                        return undefinedWideningType;
                    }
                    return neverType;
                }
            }
            if (origin == null && (includes & TypeFlags.Union) != 0)
            {
                var namedUnions = addNamedUnions(null, types);
                // CompareTypes only returns 0 for identical types, so membership is a pointer lookup.
                var namedTypes = new Set<Type>();
                foreach (var u in namedUnions ?? [])
                {
                    foreach (var t in u.Types() ?? [])
                    {
                        namedTypes.Add(t);
                    }
                }
                Type[] reducedTypes = null;
                List<Type> reducedList = null;
                foreach (var t in typeSet)
                {
                    if (!namedTypes.Has(t))
                    {
                        (reducedList ??= new()).Add(t);
                    }
                }
                reducedTypes = reducedList?.ToArray();
                if (alias == null && len(namedUnions) == 1 && len(reducedTypes) == 0)
                {
                    return namedUnions[0];
                }
                // We create a denormalized origin type only when the union was created from one or more named unions
                // (unions with alias symbols or origins) and when there is no overlap between those named unions.
                var namedTypesCount = 0;
                foreach (var u in namedUnions ?? [])
                {
                    namedTypesCount += len(u.Types());
                }
                if (namedTypesCount + len(reducedTypes) == typeSet.Length)
                {
                    foreach (var t in namedUnions ?? [])
                    {
                        (reducedTypes, _) = insertType(reducedTypes, t);
                    }
                    origin = newUnionType(ObjectFlags.None, reducedTypes);
                }
            }
            var objectFlags = CoreUtil.IfElse((includes & TypeFlags.NotPrimitiveUnion) != 0, ObjectFlags.None, ObjectFlags.PrimitiveUnion) |
                CoreUtil.IfElse((includes & TypeFlags.Intersection) != 0, ObjectFlags.ContainsIntersections, ObjectFlags.None);
            return getUnionTypeFromSortedList(typeSet, objectFlags, alias, origin);
        }
        finally
        {
            releaseTemporaryTypeSet(set);
        }
    }

    // This function assumes the constituent type list is sorted and deduplicated.
    internal Type getUnionTypeFromSortedList(Type[] types, ObjectFlags precomputedObjectFlags, TypeAlias alias, Type origin)
    {
        if (len(types) == 0)
        {
            return neverType;
        }
        if (len(types) == 1)
        {
            return types[0];
        }
        var key = getUnionKey(types, origin, alias);
        var t = unionTypes.GetValueOrDefault(key);
        if (t == null)
        {
            t = newUnionType(precomputedObjectFlags | getPropagatingFlagsOfTypes(types, TypeFlags.Nullable), types);
            t.AsUnionType().origin = origin;
            t.alias = alias;
            if (types.Length == 2 && (types[0].flags & TypeFlags.BooleanLiteral) != 0 && (types[1].flags & TypeFlags.BooleanLiteral) != 0)
            {
                t.flags |= TypeFlags.Boolean;
            }
            unionTypes[key] = t;
        }
        return t;
    }

    public IEnumerable<Type> UnionTypes() => unionTypes.Values;

    internal (Type[], TypeFlags) addTypesToUnion(Type[] sourceTypes, Type[] types)
    {
        var list = new List<Type>(types ?? []);
        var includes = addTypesToUnion_core(sourceTypes, list);
        return (list.ToArray(), includes);
    }

    // C#-only core of addTypesToUnion: appends to a List (Go appends to the slice it is given and returns it).
    internal TypeFlags addTypesToUnion_core(Type[] sourceTypes, List<Type> types)
    {
        TypeFlags includes = 0;
        void addType(Type t)
        {
            var flags = t.flags;
            // We ignore 'never' types in unions
            if ((flags & TypeFlags.Never) != 0)
            {
                return;
            }
            includes |= flags & TypeFlags.IncludesMask;
            if ((flags & TypeFlags.Instantiable) != 0)
            {
                includes |= TypeFlags.IncludesInstantiable;
            }
            if ((flags & TypeFlags.Intersection) != 0 && (t.objectFlags & ObjectFlags.IsConstrainedTypeVariable) != 0)
            {
                includes |= TypeFlags.IncludesConstrainedTypeVariable;
            }
            if (t == wildcardType)
            {
                includes |= TypeFlags.IncludesWildcard;
            }
            if (isErrorType(t))
            {
                includes |= TypeFlags.IncludesError;
            }
            if (!strictNullChecks && (flags & TypeFlags.Nullable) != 0)
            {
                if ((t.objectFlags & ObjectFlags.ContainsWideningType) == 0)
                {
                    includes |= TypeFlags.IncludesNonWideningType;
                }
                return;
            }
            types.Add(t);
        }
        Type lastType = null;
        foreach (var t in sourceTypes ?? [])
        {
            if (t != lastType)
            {
                if ((t.flags & TypeFlags.Union) != 0)
                {
                    var u = t.AsUnionType();
                    if (t.alias != null || u.origin != null)
                    {
                        includes |= TypeFlags.Union;
                    }
                    foreach (var s in u.types)
                    {
                        addType(s);
                    }
                }
                else
                {
                    addType(t);
                }
                lastType = t;
            }
        }
        if (types.Count >= 2)
        {
            // Sort and deduplicate types
            var span = CollectionsMarshal.AsSpan(types);
            GoSort.SortStableFunc(span, CompareTypes);
            var unique = 1;
            for (var i = 1; i < span.Length; i++)
            {
                var t = span[i];
                if (t != span[unique - 1])
                {
                    span[unique] = t;
                    unique++;
                }
            }
            types.RemoveRange(unique, types.Count - unique);
        }
        return includes;
    }

    internal Type[] addNamedUnions(Type[] namedUnions, Type[] types)
    {
        foreach (var t in types ?? [])
        {
            if ((t.flags & TypeFlags.Union) != 0)
            {
                var u = t.AsUnionType();
                if (t.alias != null || u.origin != null && (u.origin.flags & TypeFlags.Union) == 0)
                {
                    namedUnions = CoreUtil.AppendIfUnique(namedUnions, t);
                }
                else if (u.origin != null && (u.origin.flags & TypeFlags.Union) != 0)
                {
                    namedUnions = addNamedUnions(namedUnions, u.origin.Types());
                }
            }
        }
        return namedUnions;
    }

    internal Type[] removeRedundantLiteralTypes(Type[] types, TypeFlags includes, bool reduceVoidUndefined)
    {
        var i = len(types);
        while (i > 0)
        {
            i--;
            var t = types[i];
            var flags = t.flags;
            var remove = (flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0 && (includes & TypeFlags.String) != 0 ||
                (flags & TypeFlags.NumberLiteral) != 0 && (includes & TypeFlags.Number) != 0 ||
                (flags & TypeFlags.BigIntLiteral) != 0 && (includes & TypeFlags.BigInt) != 0 ||
                (flags & TypeFlags.UniqueESSymbol) != 0 && (includes & TypeFlags.ESSymbol) != 0 ||
                reduceVoidUndefined && (flags & TypeFlags.Undefined) != 0 && (includes & TypeFlags.Void) != 0 ||
                isFreshLiteralType(t) && containsType(types, t.AsLiteralType().regularType);
            if (remove)
            {
                types = partE_delete(types, i);
            }
        }
        return types;
    }

    internal Type[] removeStringLiteralsMatchedByTemplateLiterals(Type[] types)
    {
        var templates = CoreUtil.Filter(types, isPatternLiteralType);
        if (len(templates) != 0)
        {
            var i = len(types);
            while (i > 0)
            {
                i--;
                var t = types[i];
                if ((t.flags & TypeFlags.StringLiteral) != 0 && CoreUtil.Some(templates, template => isTypeMatchedByTemplateLiteralOrStringMapping(t, template)))
                {
                    types = partE_delete(types, i);
                }
            }
        }
        return types;
    }

    internal bool isTypeMatchedByTemplateLiteralOrStringMapping(Type t, Type template)
    {
        if ((template.flags & TypeFlags.TemplateLiteral) != 0)
        {
            return isTypeMatchedByTemplateLiteralType(t, template.AsTemplateLiteralType(), compareTypesAssignable);
        }
        return isMemberOfStringMapping(t, template);
    }

    internal Type[] removeConstrainedTypeVariables(Type[] types)
    {
        Type[] typeVariables = null;
        // First collect a list of the type variables occurring in constraining intersections.
        foreach (var t in types)
        {
            if ((t.flags & TypeFlags.Intersection) != 0 && (t.objectFlags & ObjectFlags.IsConstrainedTypeVariable) != 0)
            {
                var index = 0;
                if ((t.AsIntersectionType().types[0].flags & TypeFlags.TypeVariable) == 0)
                {
                    index = 1;
                }
                typeVariables = CoreUtil.AppendIfUnique(typeVariables, t.AsIntersectionType().types[index]);
            }
        }
        // For each type variable, check if the constraining intersections for that type variable fully
        // cover the constraint of the type variable; if so, remove the constraining intersections and
        // substitute the type variable.
        foreach (var typeVariable in typeVariables ?? [])
        {
            Type[] primitives = null;
            // First collect the primitive types from the constraining intersections.
            foreach (var t in types)
            {
                if ((t.flags & TypeFlags.Intersection) != 0 && (t.objectFlags & ObjectFlags.IsConstrainedTypeVariable) != 0)
                {
                    var index = 0;
                    if ((t.AsIntersectionType().types[0].flags & TypeFlags.TypeVariable) == 0)
                    {
                        index = 1;
                    }
                    if (t.AsIntersectionType().types[index] == typeVariable)
                    {
                        (primitives, _) = insertType(primitives, t.AsIntersectionType().types[1 - index]);
                    }
                }
            }
            // If every constituent in the type variable's constraint is covered by an intersection of the type
            // variable and that constituent, remove those intersections and substitute the type variable.
            var constraint = getBaseConstraintOfType(typeVariable);
            if (everyType(constraint, t => containsType(primitives, t)))
            {
                var i = types.Length;
                while (i > 0)
                {
                    i--;
                    var t = types[i];
                    if ((t.flags & TypeFlags.Intersection) != 0 && (t.objectFlags & ObjectFlags.IsConstrainedTypeVariable) != 0)
                    {
                        var index = 0;
                        if ((t.AsIntersectionType().types[0].flags & TypeFlags.TypeVariable) == 0)
                        {
                            index = 1;
                        }
                        if (t.AsIntersectionType().types[index] == typeVariable && containsType(primitives, t.AsIntersectionType().types[1 - index]))
                        {
                            types = partE_delete(types, i);
                        }
                    }
                }
                (types, _) = insertType(types, typeVariable);
            }
        }
        return types;
    }

    internal Type[] removeSubtypes(Type[] types, bool hasObjectTypes)
    {
        // [] and [T] immediately reduce to [] and [T] respectively
        if (len(types) < 2)
        {
            return types;
        }
        var key = getTypeListKey(types);
        var cached = subtypeReductionCache.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        // We assume that redundant primitive types have already been removed from the types array and that there
        // are no any and unknown types in the array. Thus, the only possible supertypes for primitive types are empty
        // object types, and if none of those are present we can exclude primitive types from the subtype check.
        var hasEmptyObject = hasObjectTypes && CoreUtil.Some(types, t =>
            (t.flags & TypeFlags.Object) != 0 && !isGenericMappedType(t) && isEmptyResolvedType(resolveStructuredTypeMembers(t)));
        var length = types.Length;
        var i = length;
        var count = 0;
        while (i > 0)
        {
            i--;
            var source = types[i];
            if (hasEmptyObject || (source.flags & TypeFlags.StructuredOrInstantiable) != 0)
            {
                // A type parameter with a union constraint may be a subtype of some union, but not a subtype of the
                // individual constituents of that union. For example, `T extends A | B` is a subtype of `A | B`, but not
                // a subtype of just `A` or just `B`. When we encounter such a type parameter, we therefore check if the
                // type parameter is a subtype of a union of all the other types.
                if ((source.flags & TypeFlags.TypeParameter) != 0 && (getBaseConstraintOrType(source).flags & TypeFlags.Union) != 0)
                {
                    if (isTypeRelatedTo(source, getUnionType(CoreUtil.Map(types, t =>
                    {
                        if (t == source)
                        {
                            return neverType;
                        }
                        return t;
                    })), strictSubtypeRelation))
                    {
                        types = partE_delete(types, i);
                    }
                    continue;
                }
                // Find the first property with a unit type, if any. When constituents have a property by the same name
                // but of a different unit type, we can quickly disqualify them from subtype checks. This helps subtype
                // reduction of large discriminated union types.
                Symbol keyProperty = null;
                Type keyPropertyType = null;
                if ((source.flags & (TypeFlags.Object | TypeFlags.Intersection | TypeFlags.InstantiableNonPrimitive)) != 0)
                {
                    keyProperty = CoreUtil.Find(getPropertiesOfType(source), p => isUnitType(getTypeOfSymbol(p)));
                }
                if (keyProperty != null)
                {
                    keyPropertyType = getRegularTypeOfLiteralType(getTypeOfSymbol(keyProperty));
                }
                var targets = types;
                foreach (var target in targets)
                {
                    if (source != target)
                    {
                        if (count == 100000)
                        {
                            // After 100000 subtype checks we estimate the remaining amount of work by assuming the
                            // same ratio of checks per element. If the estimated number of remaining type checks is
                            // greater than 1M we deem the union type too complex to represent. This for example
                            // caps union types at 1000 unique object types.
                            var estimatedCount = (count / (length - i)) * length;
                            if (estimatedCount > 1000000)
                            {
                                var tr = tracer;
                                if (tr != null)
                                {
                                    tr.Instant(Phase.CheckTypes, "removeSubtypes_DepthLimit", new Dictionary<string, object> { ["estimatedCount"] = estimatedCount });
                                }
                                error(currentNode, Diagnostics.Expression_produces_a_union_type_that_is_too_complex_to_represent);
                                return null;
                            }
                        }
                        count++;
                        if (keyProperty != null && (target.flags & (TypeFlags.Object | TypeFlags.Intersection | TypeFlags.InstantiableNonPrimitive)) != 0)
                        {
                            var t = getTypeOfPropertyOfType(target, keyProperty.Name());
                            if (t != null && isUnitType(t) && getRegularTypeOfLiteralType(t) != keyPropertyType)
                            {
                                continue;
                            }
                        }
                        if ((source == emptyObjectType || source == unknownEmptyObjectType) && target.symbol != null && IsEmptyAnonymousObjectType(target))
                        {
                            continue;
                        }
                        if (isTypeRelatedTo(source, target, strictSubtypeRelation) && ((getTargetType(source).objectFlags & ObjectFlags.Class) == 0 ||
                            (getTargetType(target).objectFlags & ObjectFlags.Class) == 0 ||
                            isTypeDerivedFrom(source, target)))
                        {
                            types = partE_delete(types, i);
                            break;
                        }
                    }
                }
            }
        }
        var reduced = typeListArena.Clone(types);
        subtypeReductionCache[key] = reduced;
        return reduced;
    }

    internal Type intersectTypes(Type type1, Type type2)
    {
        if (type1 == null)
        {
            return type2;
        }
        if (type2 == null)
        {
            return type1;
        }
        return getIntersectionType([type1, type2]);
    }

    // We normalize combinations of intersection and union types based on the distributive property of the '&'
    // operator. Specifically, because X & (A | B) is equivalent to X & A | X & B, we can transform intersection
    // types with union type constituents into equivalent union types with intersection type constituents and
    // effectively ensure that union types are always at the top level in type representations.
    //
    // We do not perform structural deduplication on intersection types. Intersection types are created only by the &
    // type operator and we can't reduce those because we want to support recursive intersection types. For example,
    // a type alias of the form "type List<T> = T & { next: List<T> }" cannot be reduced during its declaration.
    // Also, unlike union types, the order of the constituent types is preserved in order that overload resolution
    // for intersections of types with signatures can be deterministic.
    internal Type getIntersectionType(Type[] types) => getIntersectionTypeEx(types, IntersectionFlags.None, null /*alias*/);

    internal Type getIntersectionTypeEx(Type[] types, IntersectionFlags flags, TypeAlias alias)
    {
        var set = getTemporaryTypeSet();
        try
        {
            var includes = addTypesToIntersection(set, 0, types);
            var typeSet = (set.values ?? new()).ToArray();
            var objectFlags = ObjectFlags.None;
            // An intersection type is considered empty if it contains
            // the type never, or
            // more than one unit type or,
            // an object type and a nullable type (null or undefined), or
            // a string-like type and a type known to be non-string-like, or
            // a number-like type and a type known to be non-number-like, or
            // a symbol-like type and a type known to be non-symbol-like, or
            // a void-like type and a type known to be non-void-like, or
            // a non-primitive type and a type known to be primitive.
            if ((includes & TypeFlags.Never) != 0)
            {
                if (CoreUtil.Contains<Type>(typeSet, silentNeverType))
                {
                    return silentNeverType;
                }
                return neverType;
            }
            if (strictNullChecks && (includes & TypeFlags.Nullable) != 0 && (includes & (TypeFlags.Object | TypeFlags.NonPrimitive | TypeFlags.IncludesEmptyObject)) != 0 ||
                (includes & TypeFlags.NonPrimitive) != 0 && (includes & (TypeFlags.DisjointDomains & ~TypeFlags.NonPrimitive)) != 0 ||
                (includes & TypeFlags.StringLike) != 0 && (includes & (TypeFlags.DisjointDomains & ~TypeFlags.StringLike)) != 0 ||
                (includes & TypeFlags.NumberLike) != 0 && (includes & (TypeFlags.DisjointDomains & ~TypeFlags.NumberLike)) != 0 ||
                (includes & TypeFlags.BigIntLike) != 0 && (includes & (TypeFlags.DisjointDomains & ~TypeFlags.BigIntLike)) != 0 ||
                (includes & TypeFlags.ESSymbolLike) != 0 && (includes & (TypeFlags.DisjointDomains & ~TypeFlags.ESSymbolLike)) != 0 ||
                (includes & TypeFlags.VoidLike) != 0 && (includes & (TypeFlags.DisjointDomains & ~TypeFlags.VoidLike)) != 0)
            {
                return neverType;
            }
            if ((includes & (TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0 && (includes & TypeFlags.StringLiteral) != 0)
            {
                bool isEmptySet;
                (typeSet, isEmptySet) = extractRedundantTemplateLiterals(typeSet);
                if (isEmptySet)
                {
                    return neverType;
                }
            }
            if ((includes & TypeFlags.Any) != 0)
            {
                if ((includes & TypeFlags.IncludesWildcard) != 0)
                {
                    return wildcardType;
                }
                if ((includes & TypeFlags.IncludesError) != 0)
                {
                    return errorType;
                }
                return anyType;
            }
            if (!strictNullChecks && (includes & TypeFlags.Nullable) != 0)
            {
                if ((includes & TypeFlags.IncludesEmptyObject) != 0)
                {
                    return neverType;
                }
                if ((includes & TypeFlags.Undefined) != 0)
                {
                    return undefinedType;
                }
                return nullType;
            }
            if ((includes & TypeFlags.String) != 0 && (includes & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0 ||
                (includes & TypeFlags.Number) != 0 && (includes & TypeFlags.NumberLiteral) != 0 ||
                (includes & TypeFlags.BigInt) != 0 && (includes & TypeFlags.BigIntLiteral) != 0 ||
                (includes & TypeFlags.ESSymbol) != 0 && (includes & TypeFlags.UniqueESSymbol) != 0 ||
                (includes & TypeFlags.Void) != 0 && (includes & TypeFlags.Undefined) != 0 ||
                (includes & TypeFlags.IncludesEmptyObject) != 0 && (includes & TypeFlags.DefinitelyNonNullable) != 0)
            {
                if ((flags & IntersectionFlags.NoSupertypeReduction) == 0)
                {
                    typeSet = removeRedundantSupertypes(typeSet, includes);
                }
            }
            if ((includes & TypeFlags.IncludesMissingType) != 0)
            {
                typeSet[CoreUtil.Index<Type>(typeSet, undefinedType)] = missingType;
            }
            if (typeSet.Length == 0)
            {
                return unknownType;
            }
            if (typeSet.Length == 1)
            {
                return typeSet[0];
            }
            if (typeSet.Length == 2 && (flags & IntersectionFlags.NoConstraintReduction) == 0)
            {
                var typeVarIndex = 0;
                if ((typeSet[0].flags & TypeFlags.TypeVariable) == 0)
                {
                    typeVarIndex = 1;
                }
                var typeVariable = typeSet[typeVarIndex];
                var primitiveType = typeSet[1 - typeVarIndex];
                if ((typeVariable.flags & TypeFlags.TypeVariable) != 0 && ((primitiveType.flags & (TypeFlags.Primitive | TypeFlags.NonPrimitive)) != 0 && !isGenericStringLikeType(primitiveType) ||
                    (includes & TypeFlags.IncludesEmptyObject) != 0))
                {
                    // We have an intersection T & P or P & T, where T is a type variable and P is a primitive type, the object type, or {}.
                    var constraint = getBaseConstraintOfType(typeVariable);
                    // Check that T's constraint is similarly composed of primitive types, the object type, or {}.
                    if (constraint != null && everyType(constraint, isPrimitiveOrObjectOrEmptyType))
                    {
                        // If T's constraint is a subtype of P, simply return T. For example, given `T extends "a" | "b"`,
                        // the intersection `T & string` reduces to just T.
                        if (isTypeStrictSubtypeOf(constraint, primitiveType))
                        {
                            return typeVariable;
                        }
                        if (!((constraint.flags & TypeFlags.Union) != 0 && someType(constraint, (c: this, primitiveType), static (st, n) => st.c.isTypeStrictSubtypeOf(n, st.primitiveType))))
                        {
                            // No constituent of T's constraint is a subtype of P. If P is also not a subtype of T's constraint,
                            // then the constraint and P are unrelated, and the intersection reduces to never. For example, given
                            // `T extends "a" | "b"`, the intersection `T & number` reduces to never.
                            if (!isTypeStrictSubtypeOf(primitiveType, constraint))
                            {
                                return neverType;
                            }
                        }
                        // Some constituent of T's constraint is a subtype of P, or P is a subtype of T's constraint. Thus,
                        // the intersection further constrains the type variable. For example, given `T extends string | number`,
                        // the intersection `T & "a"` is marked as a constrained type variable. Likewise, given `T extends "a" | 1`,
                        // the intersection `T & number` is marked as a constrained type variable.
                        objectFlags = ObjectFlags.IsConstrainedTypeVariable;
                    }
                }
            }
            var key = getIntersectionKey(typeSet, flags, alias);
            var result = intersectionTypes.GetValueOrDefault(key);
            if (result == null)
            {
                if ((includes & TypeFlags.Union) != 0)
                {
                    bool reduced;
                    (typeSet, reduced) = intersectUnionsOfPrimitiveTypes(typeSet);
                    if (reduced)
                    {
                        // When the intersection creates a reduced set (which might mean that *all* union types have
                        // disappeared), we restart the operation to get a new set of combined flags. Once we have
                        // reduced we'll never reduce again, so this occurs at most once.
                        result = getIntersectionTypeEx(typeSet, flags, alias);
                    }
                    else if (CoreUtil.Every(typeSet, isUnionWithUndefined))
                    {
                        var containedUndefinedType = undefinedType;
                        if (CoreUtil.Some(typeSet, containsMissingType))
                        {
                            containedUndefinedType = missingType;
                        }
                        filterTypes(typeSet, isNotUndefinedType);
                        result = getUnionTypeEx([getIntersectionTypeEx(typeSet, flags, null /*alias*/), containedUndefinedType], UnionReduction.Literal, alias, null /*origin*/);
                    }
                    else if (CoreUtil.Every(typeSet, isUnionWithNull))
                    {
                        filterTypes(typeSet, isNotNullType);
                        result = getUnionTypeEx([getIntersectionTypeEx(typeSet, flags, null /*alias*/), nullType], UnionReduction.Literal, alias, null /*origin*/);
                    }
                    else if (typeSet.Length >= 3 && len(types) > 2)
                    {
                        // When we have three or more constituents, more than two inputs (to head off infinite reexpansion), some of which are unions, we employ a "divide and conquer" strategy
                        // where A & B & C & D is processed as (A & B) & (C & D). Since intersections of unions often produce far smaller
                        // unions of intersections than the full cartesian product (due to some intersections becoming `never`), this can
                        // dramatically reduce the overall work.
                        var middle = typeSet.Length / 2;
                        result = getIntersectionTypeEx([
                            getIntersectionTypeEx(typeSet.AsSpan(0, middle).ToArray(), flags, null /*alias*/),
                            getIntersectionTypeEx(typeSet.AsSpan(middle).ToArray(), flags, null /*alias*/),
                        ],
                            flags, alias);
                    }
                    else
                    {
                        // We are attempting to construct a type of the form X & (A | B) & (C | D). Transform this into a type of
                        // the form X & A & C | X & A & D | X & B & C | X & B & D. If the estimated size of the resulting union type
                        // exceeds 100000 constituents, report an error.
                        if (!checkCrossProductUnion(typeSet))
                        {
                            return errorType;
                        }
                        var constituents = getCrossProductIntersections(typeSet, flags);
                        // We attach a denormalized origin type when at least one constituent of the cross-product union is an
                        // intersection (i.e. when the intersection didn't just reduce one or more unions to smaller unions) and
                        // the denormalized origin has fewer constituents than the union itself.
                        Type origin = null;
                        if (CoreUtil.Some(constituents, isIntersectionType) && getConstituentCountOfTypes(constituents) > getConstituentCountOfTypes(typeSet))
                        {
                            origin = newIntersectionType(ObjectFlags.None, typeSet);
                        }
                        result = getUnionTypeEx(constituents, UnionReduction.Literal, alias, origin);
                    }
                }
                else
                {
                    result = newIntersectionType(objectFlags | getPropagatingFlagsOfTypes(types /*excludeKinds*/, TypeFlags.Nullable), typeSet);
                    result.alias = alias;
                }
                intersectionTypes[key] = result;
            }
            return result;
        }
        finally
        {
            releaseTemporaryTypeSet(set);
        }
    }
}

public static partial class CheckerUtil
{
    internal static bool isUnionWithUndefined(Type t) => (t.flags & TypeFlags.Union) != 0 && (t.Types()[0].flags & TypeFlags.Undefined) != 0;

    internal static bool isUnionWithNull(Type t) =>
        (t.flags & TypeFlags.Union) != 0 && ((t.Types()[0].flags & TypeFlags.Null) != 0 || (t.Types()[1].flags & TypeFlags.Null) != 0);

    internal static bool isIntersectionType(Type t) => (t.flags & TypeFlags.Intersection) != 0;

    internal static bool isPrimitiveUnion(Type t) => (t.objectFlags & ObjectFlags.PrimitiveUnion) != 0;

    internal static bool isNotUndefinedType(Type t) => (t.flags & TypeFlags.Undefined) == 0;

    internal static bool isNotNullType(Type t) => (t.flags & TypeFlags.Null) == 0;
}

public sealed partial class Checker
{
    // Add the given types to the given type set. Order is preserved, freshness is removed from literal
    // types, duplicates are removed, and nested types of the given kind are flattened into the set.
    internal TypeFlags addTypesToIntersection(orderedSet<Type> typeSet, TypeFlags includes, Type[] types)
    {
        foreach (var t in types ?? [])
        {
            includes = addTypeToIntersection(typeSet, includes, getRegularTypeOfLiteralType(t));
        }
        return includes;
    }

    internal TypeFlags addTypeToIntersection(orderedSet<Type> typeSet, TypeFlags includes, Type t)
    {
        var flags = t.flags;
        if ((flags & TypeFlags.Intersection) != 0)
        {
            return addTypesToIntersection(typeSet, includes, t.Types());
        }
        if (IsEmptyAnonymousObjectType(t))
        {
            if ((includes & TypeFlags.IncludesEmptyObject) == 0)
            {
                includes |= TypeFlags.IncludesEmptyObject;
                typeSet.add(t);
            }
        }
        else
        {
            if ((flags & TypeFlags.AnyOrUnknown) != 0)
            {
                if (t == wildcardType)
                {
                    includes |= TypeFlags.IncludesWildcard;
                }
                if (isErrorType(t))
                {
                    includes |= TypeFlags.IncludesError;
                }
            }
            else if (strictNullChecks || (flags & TypeFlags.Nullable) == 0)
            {
                if (t == missingType)
                {
                    includes |= TypeFlags.IncludesMissingType;
                    t = undefinedType;
                }
                if (!typeSet.contains(t))
                {
                    if ((t.flags & TypeFlags.Unit) != 0 && (includes & TypeFlags.Unit) != 0)
                    {
                        // An enum member is a subtype of the plain literal with the same value.
                        if ((flags & TypeFlags.EnumLiteral) != 0)
                        {
                            var literal = getMatchingNonEnumLiteral(t);
                            if (literal != null && typeSet.replace(literal, t))
                            {
                                return includes | flags & TypeFlags.IncludesMask;
                            }
                        }
                        else if ((flags & TypeFlags.StringOrNumberLiteral) != 0 && (includes & TypeFlags.EnumLiteral) != 0)
                        {
                            foreach (var existing in typeSet.values ?? [])
                            {
                                if (getMatchingNonEnumLiteral(existing) == t)
                                {
                                    return includes;
                                }
                            }
                        }
                        // We have seen two distinct unit types which means we should reduce to an
                        // empty intersection. Adding TypeFlags.NonPrimitive causes that to happen.
                        includes |= TypeFlags.NonPrimitive;
                    }
                    typeSet.add(t);
                }
            }
            includes |= flags & TypeFlags.IncludesMask;
        }
        return includes;
    }

    internal Type[] removeRedundantSupertypes(Type[] types, TypeFlags includes)
    {
        var i = len(types);
        while (i > 0)
        {
            i--;
            var t = types[i];
            var remove = (t.flags & TypeFlags.String) != 0 && (includes & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0 ||
                (t.flags & TypeFlags.Number) != 0 && (includes & TypeFlags.NumberLiteral) != 0 ||
                (t.flags & TypeFlags.BigInt) != 0 && (includes & TypeFlags.BigIntLiteral) != 0 ||
                (t.flags & TypeFlags.ESSymbol) != 0 && (includes & TypeFlags.UniqueESSymbol) != 0 ||
                (t.flags & TypeFlags.Void) != 0 && (includes & TypeFlags.Undefined) != 0 ||
                IsEmptyAnonymousObjectType(t) && (includes & TypeFlags.DefinitelyNonNullable) != 0;
            if (remove)
            {
                types = partE_delete(types, i);
            }
        }
        return types;
    }

    /**
     * Returns true if the intersection of the template literals and string literals is the empty set,
     * for example `get${string}` & "setX", and should reduce to never.
     */
    internal (Type[], bool) extractRedundantTemplateLiterals(Type[] types)
    {
        var literals = CoreUtil.Filter(types, static t => (t.flags & TypeFlags.StringLiteral) != 0);
        var i = len(types);
        while (i > 0)
        {
            i--;
            var t = types[i];
            if ((t.flags & (TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) == 0)
            {
                continue;
            }
            foreach (var t2 in literals ?? [])
            {
                if (isTypeSubtypeOf(t2, t))
                {
                    // For example, `get${T}` & "getX" is just "getX", and Lowercase<string> & "foo" is just "foo"
                    types = partE_delete(types, i);
                    break;
                }
                if (isPatternLiteralType(t))
                {
                    return (types, true);
                }
            }
        }
        return (types, false);
    }

    // If the given list of types contains more than one union of primitive types, replace the
    // first with a union containing an intersection of those primitive types, then remove the
    // other unions and return true. Otherwise, do nothing and return false.
    internal (Type[], bool) intersectUnionsOfPrimitiveTypes(Type[] types)
    {
        var index = CoreUtil.FindIndex(types, isPrimitiveUnion);
        if (index < 0)
        {
            return (types, false);
        }
        // Remove all but the first union of primitive types and collect them in
        // the unionTypes array.
        var i = index + 1;
        var unionTypesList = new List<Type> { types[index] };
        while (i < types.Length)
        {
            var t = types[i];
            if ((t.objectFlags & ObjectFlags.PrimitiveUnion) != 0)
            {
                unionTypesList.Add(t);
                types = partE_delete(types, i);
            }
            else
            {
                i++;
            }
        }
        // Return false if there was only one union of primitive types
        if (unionTypesList.Count == 1)
        {
            return (types, false);
        }
        var unionTypes = unionTypesList.ToArray();
        // We have more than one union of primitive types, now intersect them. For each
        // type in each union we check if the type is matched in every union and if so
        // we include it in the result.
        // Go: checked and result are slices that slices.Insert grows with amortized appends. Arrays would be
        // reallocated on every insertion (quadratic in the union sizes), so they are lists here (same contents).
        List<Type> @checked = null;
        List<Type> result = null;
        foreach (var u in unionTypes)
        {
            foreach (var t in u.Types() ?? [])
            {
                bool inserted;
                (@checked, inserted) = insertType(@checked, t);
                if (inserted)
                {
                    if (eachUnionContains(unionTypes, t))
                    {
                        // undefinedType/missingType are always sorted first so we leverage that here
                        if (t == undefinedType && result?.Count > 0 && result[0] == missingType)
                        {
                            continue;
                        }
                        if (t == missingType && result?.Count > 0 && result[0] == undefinedType)
                        {
                            result[0] = missingType;
                            continue;
                        }
                        (result, _) = insertType(result, t);
                    }
                }
            }
        }
        // Finally replace the first union with the result
        types[index] = getUnionTypeFromSortedList(result?.ToArray(), ObjectFlags.PrimitiveUnion, null /*alias*/, null /*origin*/);
        return (types, true);
    }

    // Check that the given type has a match in every union. A given type is matched by
    // an identical type, a literal type by its corresponding primitive type, an enum member
    // by its plain literal, and missingType by undefinedType (and vice versa).
    internal bool eachUnionContains(Type[] unionTypes, Type t)
    {
        var literal = getMatchingNonEnumLiteral(t);
        foreach (var u in unionTypes)
        {
            if (!unionContainsType(u, t, true /*matchSymbol*/) && (literal == null || !containsType(u.Types(), literal)))
            {
                return false;
            }
        }
        return true;
    }

    internal bool unionContainsType(Type union, Type t, bool matchSymbol)
    {
        var types = union.Types();
        if (containsType(types, t))
        {
            return true;
        }
        if (t == missingType)
        {
            return containsType(types, undefinedType);
        }
        if (t == undefinedType)
        {
            return containsType(types, missingType);
        }
        Type primitive = null;
        if ((t.flags & TypeFlags.StringLiteral) != 0)
        {
            primitive = stringType;
        }
        else if ((t.flags & (TypeFlags.Enum | TypeFlags.NumberLiteral)) != 0)
        {
            primitive = numberType;
        }
        else if ((t.flags & TypeFlags.BigIntLiteral) != 0)
        {
            primitive = bigintType;
        }
        else if ((t.flags & TypeFlags.UniqueESSymbol) != 0 && matchSymbol)
        {
            primitive = esSymbolType;
        }
        return primitive != null && containsType(types, primitive);
    }

    internal Type[] getCrossProductIntersections(Type[] types, IntersectionFlags flags)
    {
        var count = getCrossProductUnionSize(types);
        List<Type> intersections = null;
        for (var i = 0; i < count; i++)
        {
            // Go: slices.Clone. A new exact Type[], so stores through the span skip the covariant array-store check.
            var constituents = new ReadOnlySpan<Type>(types).ToArray();
            var dst = constituents.AsSpan();
            var n = i;
            for (var j = types.Length - 1; j >= 0; j--)
            {
                if ((types[j].flags & TypeFlags.Union) != 0)
                {
                    var sourceTypes = types[j].Types();
                    var length = sourceTypes.Length;
                    dst[j] = sourceTypes[n % length];
                    n = n / length;
                }
            }
            var t = getIntersectionTypeEx(constituents, flags, null /*alias*/);
            if ((t.flags & TypeFlags.Never) == 0)
            {
                (intersections ??= new()).Add(t);
            }
        }
        return intersections?.ToArray();
    }
}

public static partial class CheckerUtil
{
    internal static int getConstituentCount(Type t)
    {
        if ((t.flags & TypeFlags.UnionOrIntersection) == 0 || t.alias != null)
        {
            return 1;
        }
        if ((t.flags & TypeFlags.Union) != 0 && t.AsUnionType().origin != null)
        {
            return getConstituentCount(t.AsUnionType().origin);
        }
        return getConstituentCountOfTypes(t.Types());
    }

    internal static int getConstituentCountOfTypes(Type[] types)
    {
        var n = 0;
        foreach (var t in types ?? [])
        {
            n += getConstituentCount(t);
        }
        return n;
    }
}

public sealed partial class Checker
{
    internal void filterTypes(Type[] types, Func<Type, bool> predicate)
    {
        for (var i = 0; i < len(types); i++)
        {
            types[i] = filterType(types[i], predicate);
        }
    }
}

public sealed partial class Checker
{
    public bool IsEmptyAnonymousObjectType(Type t) =>
        (t.objectFlags & ObjectFlags.Anonymous) != 0 && ((t.objectFlags & ObjectFlags.MembersResolved) != 0 && isEmptyResolvedType(t.AsStructuredType()) ||
            t.symbol != null && (t.symbol.Flags() & SymbolFlags.TypeLiteral) != 0 && getMembersOfSymbol(t.symbol).Len() == 0);

    internal bool isEmptyResolvedType(StructuredType t) =>
        t.AsType() != anyFunctionType && !t.hasProperties() && len(t.getSignatures()) == 0 && len(t.getIndexInfos()) == 0;

    internal bool isEmptyObjectType(Type t)
    {
        if ((t.flags & TypeFlags.Object) != 0)
        {
            return !isGenericMappedType(t) && isEmptyResolvedType(resolveStructuredTypeMembers(t));
        }
        if ((t.flags & TypeFlags.NonPrimitive) != 0)
        {
            return true;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return CoreUtil.Some(t.Types(), isEmptyObjectType);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Every(t.Types(), isEmptyObjectType);
        }
        return false;
    }

    internal bool isPatternLiteralPlaceholderType(Type t)
    {
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            // Return true if the intersection consists of one or more placeholders and zero or
            // more object type tags.
            var seenPlaceholder = false;
            foreach (var s in t.Types() ?? [])
            {
                if ((s.flags & (TypeFlags.Literal | TypeFlags.Nullable)) != 0 || isPatternLiteralPlaceholderType(s))
                {
                    seenPlaceholder = true;
                }
                else if ((s.flags & TypeFlags.Object) == 0)
                {
                    return false;
                }
            }
            return seenPlaceholder;
        }
        return (t.flags & (TypeFlags.Any | TypeFlags.String | TypeFlags.Number | TypeFlags.BigInt)) != 0 || isPatternLiteralType(t);
    }

    internal bool isPatternLiteralType(Type t) =>
        // A pattern literal type is a template literal or a string mapping type that contains only
        // non-generic pattern literal placeholders.
        (t.flags & TypeFlags.TemplateLiteral) != 0 && CoreUtil.Every(t.AsTemplateLiteralType().types, this, static (c, t) => c.isPatternLiteralPlaceholderType(t)) ||
        (t.flags & TypeFlags.StringMapping) != 0 && isPatternLiteralPlaceholderType(t.Target());

    internal bool isGenericStringLikeType(Type t) =>
        (t.flags & (TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0 && !isPatternLiteralType(t);
}

public static partial class CheckerUtil
{
    internal static void forEachType(Type t, Action<Type> f)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            foreach (var u in t.Types() ?? [])
            {
                f(u);
            }
        }
        else
        {
            f(t);
        }
    }

    internal static bool someType(Type t, Func<Type, bool> f)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return CoreUtil.Some(t.Types(), f);
        }
        return f(t);
    }

    internal static bool everyType(Type t, Func<Type, bool> f)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return CoreUtil.Every(t.Types(), f);
        }
        return f(t);
    }

    internal static bool someType<TState>(Type t, TState state, Func<TState, Type, bool> f)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return CoreUtil.Some(t.Types(), state, f);
        }
        return f(state, t);
    }

    internal static bool everyType<TState>(Type t, TState state, Func<TState, Type, bool> f)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return CoreUtil.Every(t.Types(), state, f);
        }
        return f(state, t);
    }

    internal static bool someContainedType(Type t, Func<Type, bool> f)
    {
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            return CoreUtil.Some(t.Types(), f);
        }
        return f(t);
    }

    internal static bool everyContainedType(Type t, Func<Type, bool> f)
    {
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            return CoreUtil.Every(t.Types(), f);
        }
        return f(t);
    }

    internal static bool someContainedType<TState>(Type t, TState state, Func<TState, Type, bool> f)
    {
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            return CoreUtil.Some(t.Types(), state, f);
        }
        return f(state, t);
    }

    internal static bool everyContainedType<TState>(Type t, TState state, Func<TState, Type, bool> f)
    {
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            return CoreUtil.Every(t.Types(), state, f);
        }
        return f(state, t);
    }
}

public sealed partial class Checker
{
    internal Type filterType(Type t, Func<Type, bool> f) => filterType(t, f, static (f, u) => f(u));

    internal Type filterType<TState>(Type t, TState state, Func<TState, Type, bool> f)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            var types = t.Types();
            var firstRemoved = CoreUtil.FindIndex(types, (state, f), static (st, u) => !st.f(st.state, u));
            if (firstRemoved < 0)
            {
                return t;
            }
            // The filtered lists are only needed while constructing the result, which copies them
            // into a new type if needed, so borrow temporary storage for them.
            var set = getTemporaryTypeSet();
            temporaryTypeSet originSet = null;
            try
            {
                var filtered = set.values;
                filtered.Clear();
                filtered.AddRange(types.AsSpan(0, firstRemoved));
                for (var i = firstRemoved + 1; i < types.Length; i++)
                {
                    var u = types[i];
                    if (f(state, u))
                    {
                        filtered.Add(u);
                    }
                }
                var origin = t.AsUnionType().origin;
                Type newOrigin = null;
                if (origin != null && (origin.flags & TypeFlags.Union) != 0)
                {
                    // If the origin type is a (denormalized) union type, filter its non-union constituents. If that ends
                    // up removing a smaller number of types than in the normalized constituent set (meaning some of the
                    // filtered types are within nested unions in the origin), then we can't construct a new origin type.
                    // Otherwise, if we have exactly one type left in the origin set, return that as the filtered type.
                    // Otherwise, construct a new filtered origin type.
                    var originTypes = origin.Types();
                    originSet = getTemporaryTypeSet();
                    var originFiltered = originSet.values;
                    originFiltered.Clear();
                    foreach (var u in originTypes)
                    {
                        if ((u.flags & TypeFlags.Union) != 0 || f(state, u))
                        {
                            originFiltered.Add(u);
                        }
                    }
                    if (originTypes.Length - originFiltered.Count == types.Length - filtered.Count)
                    {
                        if (originFiltered.Count == 1)
                        {
                            return originFiltered[0];
                        }
                        newOrigin = newUnionType(ObjectFlags.None, originFiltered.ToArray());
                    }
                }
                // filtering could remove intersections so `ContainsIntersections` might be forwarded "incorrectly"
                // it is purely an optimization hint so there is no harm in accidentally forwarding it
                return getUnionTypeFromSortedList(filtered.ToArray(), t.AsUnionType().objectFlags & (ObjectFlags.PrimitiveUnion | ObjectFlags.ContainsIntersections), null /*alias*/, newOrigin);
            }
            finally
            {
                // Go: deferred releases run in reverse order.
                if (originSet != null)
                {
                    releaseTemporaryTypeSet(originSet);
                }
                releaseTemporaryTypeSet(set);
            }
        }
        if ((t.flags & TypeFlags.Never) != 0 || f(state, t))
        {
            return t;
        }
        return neverType;
    }

    internal Type removeType(Type t, Type targetType)
    {
        if ((t.flags & TypeFlags.Union) == 0)
        {
            if (t == targetType)
            {
                return neverType;
            }
            return t;
        }
        var origin = t.AsUnionType().origin;
        if (origin != null && (origin.flags & TypeFlags.Union) != 0 && containsType(origin.Types(), targetType))
        {
            return filterType(t, targetType, static (targetType, t) => t != targetType); // state: no closure per call
        }
        var types = t.Types();
        if (types.Length == 2)
        {
            if (targetType == types[0])
            {
                return types[1];
            }
            if (targetType == types[1])
            {
                return types[0];
            }
            return t;
        }
        var (i, ok) = GoSort.BinarySearchFunc<Type, Type>(types, targetType, CompareTypes);
        if (ok)
        {
            // Remove the target type from the slice.
            var set = getTemporaryTypeSet();
            try
            {
                set.values.Clear();
                set.values.AddRange(types.AsSpan(0, i));
                set.values.AddRange(types.AsSpan(i + 1));
                var filtered = set.values.ToArray();
                return getUnionTypeFromSortedList(filtered, t.AsUnionType().objectFlags & (ObjectFlags.PrimitiveUnion | ObjectFlags.ContainsIntersections), null /*alias*/, null /*origin*/);
            }
            finally
            {
                releaseTemporaryTypeSet(set);
            }
        }
        return t;
    }
}

public static partial class CheckerUtil
{
    internal static bool containsType(Type[] types, Type t)
    {
        var (_, ok) = GoSort.BinarySearchFunc<Type, Type>(types, t, CompareTypes);
        return ok;
    }

    internal static (Type[], bool) insertType(Type[] types, Type t)
    {
        var (i, ok) = GoSort.BinarySearchFunc<Type, Type>(types, t, CompareTypes);
        if (!ok)
        {
            return (CoreUtil.Splice(types, i, 0, t) ?? [t], true);
        }
        return (types, false);
    }

    // insertType for a list that grows in place (amortized, like Go's slices.Insert).
    internal static (List<Type>, bool) insertType(List<Type> types, Type t)
    {
        var (i, ok) = GoSort.BinarySearchFunc<Type, Type>(CollectionsMarshal.AsSpan(types), t, CompareTypes);
        if (!ok)
        {
            (types ??= new()).Insert(i, t);
            return (types, true);
        }
        return (types, false);
    }

    internal static int countTypes(Type t)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return len(t.Types());
        }
        if ((t.flags & TypeFlags.Never) != 0)
        {
            return 0;
        }
        return 1;
    }
}

public sealed partial class Checker
{
    internal bool isErrorType(Type t) =>
        // The only 'any' types that have alias symbols are those manufactured by getTypeFromTypeAliasReference for
        // a reference to an unresolved symbol. We want those to behave like the errorType.
        t == errorType || (t.flags & TypeFlags.Any) != 0 && t.alias != null;
}

public static partial class CheckerUtil
{
    internal static int compareTypeIds(Type t1, Type t2) => (int)t1.id - (int)t2.id;
}

public sealed partial class Checker
{
    internal bool checkCrossProductUnion(Type[] types)
    {
        var size = getCrossProductUnionSize(types);
        if (size >= 100_000)
        {
            var tr = tracer;
            if (tr != null)
            {
                tr.Instant(Phase.CheckTypes, "checkCrossProductUnion_DepthLimit", new Dictionary<string, object> { ["size"] = size });
            }
            error(currentNode, Diagnostics.Expression_produces_a_union_type_that_is_too_complex_to_represent);
            return false;
        }
        return true;
    }

    internal int getCrossProductUnionSize(Type[] types)
    {
        var size = 1;
        foreach (var t in types ?? [])
        {
            if ((t.flags & TypeFlags.Union) != 0)
            {
                var n = len(t.Types());
                // Cap the result to avoid integer overflow when computing the cross product of many large unions.
                // In TypeScript, number overflow produces Infinity which naturally exceeds the limit check;
                // in Go, we must guard against int wrapping to zero or negative.
                if (n > 0 && size > int.MaxValue / n)
                {
                    return int.MaxValue;
                }
                size *= n;
            }
            else if ((t.flags & TypeFlags.Never) != 0)
            {
                return 0;
            }
        }
        return size;
    }

    internal Type getIndexType(Type t) => getIndexTypeEx(t, IndexFlags.None);

    internal Type getIndexTypeEx(Type t, IndexFlags indexFlags)
    {
        t = getReducedType(t);
        if (isNoInferType(t))
        {
            return getNoInferType(getIndexTypeEx(t.AsSubstitutionType().baseType, indexFlags));
        }
        if (shouldDeferIndexType(t, indexFlags))
        {
            return getIndexTypeForGenericType(t, indexFlags);
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            // State instead of closures capturing indexFlags: those would be allocated on every call.
            return getIntersectionType(CoreUtil.Map(t.Types(), (c: this, indexFlags), static (st, t) => st.c.getIndexTypeEx(t, st.indexFlags)));
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return getUnionType(CoreUtil.Map(t.Types(), (c: this, indexFlags), static (st, t) => st.c.getIndexTypeEx(t, st.indexFlags)));
        }
        if ((t.objectFlags & ObjectFlags.Mapped) != 0)
        {
            return getIndexTypeForMappedType(t, indexFlags);
        }
        if (t == wildcardType)
        {
            return wildcardType;
        }
        if ((t.flags & TypeFlags.Unknown) != 0)
        {
            return neverType;
        }
        if ((t.flags & (TypeFlags.Any | TypeFlags.Never)) != 0)
        {
            return stringNumberSymbolType;
        }
        var include = CoreUtil.IfElse((indexFlags & IndexFlags.NoIndexSignatures) != 0, TypeFlags.StringLiteral, TypeFlags.StringLike) |
            CoreUtil.IfElse((indexFlags & IndexFlags.StringsOnly) != 0, TypeFlags.None, TypeFlags.NumberLike | TypeFlags.ESSymbolLike);
        return getLiteralTypeFromProperties(t, include, indexFlags == IndexFlags.None);
    }

    internal Type getExtractStringType(Type t)
    {
        var extractTypeAlias = getGlobalExtractSymbol();
        if (extractTypeAlias != null)
        {
            return getTypeAliasInstantiation(extractTypeAlias, [t, stringType], null);
        }
        return stringType;
    }

    internal Type getLiteralTypeFromProperties(Type t, TypeFlags include, bool includeOrigin)
    {
        var key = new PropertiesTypesKey { typeId = t.id, include = include, includeOrigin = includeOrigin };
        if (propertiesTypes.TryGetValue(key, out var cached))
        {
            return cached;
        }
        Type origin = null;
        if (includeOrigin && (t.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) != 0 || t.alias != null)
        {
            origin = newIndexType(t, IndexFlags.None);
        }
        var props = getLayoutPropertiesOfType(t);
        var indexInfos = getIndexInfosOfType(t);
        var types = new List<Type>(len(props) + len(indexInfos));
        foreach (var prop in props ?? [])
        {
            types.Add(getLiteralTypeFromProperty(prop, include, false));
        }
        foreach (var info in indexInfos ?? [])
        {
            if (info != enumNumberIndexInfo && isKeyTypeIncluded(info.keyType, include))
            {
                if (info.keyType == stringType && (include & TypeFlags.Number) != 0)
                {
                    types.Add(stringOrNumberType);
                }
                else
                {
                    types.Add(info.keyType);
                }
            }
        }
        var result = getUnionTypeEx(types.ToArray(), UnionReduction.Literal, null, origin);
        propertiesTypes[key] = result;
        return result;
    }

    internal Type getLiteralTypeFromProperty(Symbol prop, TypeFlags include, bool includeNonPublic)
    {
        if (includeNonPublic || (getDeclarationModifierFlagsFromSymbol(prop) & ModifierFlags.NonPublicAccessibilityModifier) == 0)
        {
            var t = valueSymbolLinks.Get(getLateBoundSymbol(prop)).getNameType();
            if (t == null)
            {
                if (prop.Name() == AstUtil.InternalSymbolNameDefault)
                {
                    t = getStringLiteralType("default");
                }
                else
                {
                    var name = AstUtil.GetNameOfDeclaration(prop.ValueDeclaration());
                    if (name != null)
                    {
                        t = getLiteralTypeFromPropertyName(name);
                    }
                    if (t == null && !IsKnownSymbol(prop))
                    {
                        t = getStringLiteralType(AstUtil.SymbolName(prop));
                    }
                }
            }
            if (t != null && (t.flags & include) != 0)
            {
                return t;
            }
        }
        return neverType;
    }

    internal Type getLiteralTypeFromPropertyName(Node name)
    {
        if (AstUtil.IsPrivateIdentifier(name))
        {
            return neverType;
        }
        if (AstUtil.IsNumericLiteral(name))
        {
            return getRegularTypeOfLiteralType(checkExpression(name));
        }
        if (AstUtil.IsComputedPropertyName(name))
        {
            return getRegularTypeOfLiteralType(checkComputedPropertyName(name));
        }
        var propertyName = AstUtil.GetPropertyNameForPropertyNameNode(name);
        if (propertyName != AstUtil.InternalSymbolNameMissing)
        {
            return getStringLiteralType(propertyName);
        }
        if (AstUtil.IsExpression(name))
        {
            return getRegularTypeOfLiteralType(checkExpression(name));
        }
        return neverType;
    }

    internal bool isKeyTypeIncluded(Type keyType, TypeFlags include) =>
        (keyType.flags & include) != 0 ||
        (keyType.flags & TypeFlags.Intersection) != 0 && CoreUtil.Some(keyType.Types(), t => isKeyTypeIncluded(t, include));
}

public static partial class CheckerUtil
{
    internal static bool isInvalidComputedPropertyName(Node node) =>
        (AstUtil.IsTypeLiteralNode(node.Parent.Parent) || AstUtil.IsClassLike(node.Parent.Parent) || AstUtil.IsInterfaceDeclaration(node.Parent.Parent)) &&
        AstUtil.IsBinaryExpression(node.Expression()) && node.Expression().AsBinaryExpression().OperatorToken.Kind == Kind.InKeyword &&
        !AstUtil.IsAccessor(node.Parent);
}

public sealed partial class Checker
{
    internal Type checkComputedPropertyName(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            links.resolvedType = circularConstraintType;
            if (isInvalidComputedPropertyName(node))
            {
                links.resolvedType = errorType;
                return links.resolvedType;
            }
            links.resolvedType = getRegularTypeOfLiteralType(checkExpression(node.Expression()));
            // This will allow types number, string, symbol or any. It will also allow enums, the unknown
            // type, and any union of these types (like string | number).
            if ((links.resolvedType.flags & TypeFlags.Nullable) != 0 ||
                !isTypeAssignableToKind(links.resolvedType, TypeFlags.StringLike | TypeFlags.NumberLike | TypeFlags.ESSymbolLike) &&
                !isTypeAssignableTo(links.resolvedType, stringNumberSymbolType))
            {
                error(node, Diagnostics.A_computed_property_name_must_be_of_type_string_number_symbol_or_any);
            }
        }
        return links.resolvedType;
    }

    internal bool isNoInferType(Type t) =>
        // A NoInfer<T> type is represented as a substitution type with a TypeFlags.Unknown constraint.
        (t.flags & TypeFlags.Substitution) != 0 && (t.AsSubstitutionType().constraint.flags & TypeFlags.Unknown) != 0;

    internal Type getSubstitutionIntersection(Type t)
    {
        if (isNoInferType(t))
        {
            return t.AsSubstitutionType().baseType;
        }
        return getIntersectionType([t.AsSubstitutionType().constraint, t.AsSubstitutionType().baseType]);
    }

    internal bool shouldDeferIndexType(Type t, IndexFlags indexFlags) =>
        (t.flags & TypeFlags.InstantiableNonPrimitive) != 0 ||
        isGenericTupleType(t) ||
        isGenericMappedType(t) && getNameTypeFromMappedType(t) != null ||
        (t.flags & TypeFlags.Union) != 0 && (indexFlags & IndexFlags.NoReducibleCheck) == 0 && isGenericReducibleType(t) ||
        (t.flags & TypeFlags.Intersection) != 0 && maybeTypeOfKind(t, TypeFlags.Instantiable) && CoreUtil.Some(t.Types(), IsEmptyAnonymousObjectType);

    internal MappedTypeNameTypeKind getMappedTypeNameTypeKind(Type t)
    {
        var nameType = getNameTypeFromMappedType(t);
        if (nameType == null)
        {
            return MappedTypeNameTypeKind.None;
        }
        if (isTypeAssignableTo(nameType, getTypeParameterFromMappedType(t)))
        {
            return MappedTypeNameTypeKind.Filtering;
        }
        return MappedTypeNameTypeKind.Remapping;
    }
}

public sealed partial class Checker
{
    internal Type getIndexTypeForGenericType(Type t, IndexFlags indexFlags)
    {
        var key = new CachedTypeKey
        {
            kind = CoreUtil.IfElse((indexFlags & IndexFlags.StringsOnly) != 0, CachedTypeKind.StringIndexType, CachedTypeKind.IndexType),
            typeId = t.id,
        };
        var indexType = cachedTypes.GetValueOrDefault(key);
        if (indexType != null)
        {
            return indexType;
        }
        indexType = newIndexType(t, indexFlags & IndexFlags.StringsOnly);
        cachedTypes[key] = indexType;
        return indexType;
    }

    // This roughly mirrors `resolveMappedTypeMembers` in the nongeneric case, except only reports a union of the keys calculated,
    // rather than manufacturing the properties. We can't just fetch the `constraintType` since that would ignore mappings
    // and mapping the `constraintType` directly ignores how mapped types map _properties_ and not keys (thus ignoring subtype
    // reduction in the constraintType) when possible.
    // @param noIndexSignatures Indicates if _string_ index signatures should be elided. (other index signatures are always reported)
    internal Type getIndexTypeForMappedType(Type t, IndexFlags indexFlags)
    {
        var typeParameter = getTypeParameterFromMappedType(t);
        var constraintType = getConstraintTypeFromMappedType(t);
        var nameType = getNameTypeFromMappedType(CoreUtil.OrElse(t.AsMappedType().target, t));
        if (nameType == null && (indexFlags & IndexFlags.NoIndexSignatures) == 0)
        {
            // no mapping and no filtering required, just quickly bail to returning the constraint in the common case
            return constraintType;
        }
        List<Type> keyTypes = null;
        void addMemberForKeyType(Type keyType)
        {
            var propNameType = keyType;
            if (nameType != null)
            {
                propNameType = instantiateType(nameType, appendTypeMapping(t.AsMappedType().mapper, typeParameter, keyType));
            }
            // `keyof` currently always returns `string | number` for concrete `string` index signatures - the below ternary keeps that behavior for mapped types
            // See `getLiteralTypeFromProperties` where there's a similar ternary to cause the same behavior.
            (keyTypes ??= new()).Add(CoreUtil.IfElse(propNameType == stringType, stringOrNumberType, propNameType));
        }
        // Calling getApparentType on the `T` of a `keyof T` in the constraint type of a generic mapped type can
        // trigger a circularity. For example, `T extends { [P in keyof T & string as Captitalize<P>]: any }` is
        // a circular definition. For this reason, we only eagerly manifest the keys if the constraint is non-generic.
        if (isGenericIndexType(constraintType))
        {
            if (isMappedTypeWithKeyofConstraintDeclaration(t))
            {
                // We have a generic index and a homomorphic mapping and a key remapping - we need to defer
                // the whole `keyof whatever` for later since it's not safe to resolve the shape of modifier type.
                return getIndexTypeForGenericType(t, indexFlags);
            }
            // Include the generic component in the resulting type.
            forEachType(constraintType, addMemberForKeyType);
        }
        else if (isMappedTypeWithKeyofConstraintDeclaration(t))
        {
            var modifiersType = getApparentType(getModifiersTypeFromMappedType(t));
            // The 'T' in 'keyof T'
            forEachMappedTypePropertyKeyTypeAndIndexSignatureKeyType(modifiersType, TypeFlags.StringOrNumberLiteralOrUnique, (indexFlags & IndexFlags.StringsOnly) != 0, addMemberForKeyType);
        }
        else
        {
            forEachType(getLowerBoundOfKeyType(constraintType), addMemberForKeyType);
        }
        // We had to pick apart the constraintType to potentially map/filter it - compare the final resulting list with the
        // original constraintType, so we can return the union that preserves aliases/origin data if possible.
        Type result;
        if ((indexFlags & IndexFlags.NoIndexSignatures) != 0)
        {
            result = filterType(getUnionType(keyTypes?.ToArray()), static t => (t.flags & (TypeFlags.Any | TypeFlags.String)) == 0);
        }
        else
        {
            result = getUnionType(keyTypes?.ToArray());
        }
        if ((result.flags & TypeFlags.Union) != 0 && (constraintType.flags & TypeFlags.Union) != 0 && getTypeListKey(result.Types()) == getTypeListKey(constraintType.Types()))
        {
            return constraintType;
        }
        return result;
    }

    internal Type getIndexedAccessType(Type objectType, Type indexType) => getIndexedAccessTypeEx(objectType, indexType, AccessFlags.None, null, null);

    internal Type getIndexedAccessTypeEx(Type objectType, Type indexType, AccessFlags accessFlags, Node accessNode, TypeAlias alias)
    {
        var result = getIndexedAccessTypeOrUndefined(objectType, indexType, accessFlags, accessNode, alias);
        if (result == null)
        {
            result = CoreUtil.IfElse(accessNode != null, errorType, unknownType);
        }
        return result;
    }

    internal Type getIndexedAccessTypeOrUndefined(Type objectType, Type indexType, AccessFlags accessFlags, Node accessNode, TypeAlias alias)
    {
        if (objectType == wildcardType || indexType == wildcardType)
        {
            return wildcardType;
        }
        objectType = getReducedType(objectType);
        // If the object type has a string index signature and no other members we know that the result will
        // always be the type of that index signature and we can simplify accordingly.
        if (isStringIndexSignatureOnlyType(objectType) && (indexType.flags & TypeFlags.Nullable) == 0 && isTypeAssignableToKind(indexType, TypeFlags.String | TypeFlags.Number))
        {
            indexType = stringType;
        }
        // In noUncheckedIndexedAccess mode, indexed access operations that occur in an expression in a read position and resolve to
        // an index signature have 'undefined' included in their type.
        if (compilerOptions.NoUncheckedIndexedAccess == Tristate.TSTrue && (accessFlags & AccessFlags.ExpressionPosition) != 0)
        {
            accessFlags |= AccessFlags.IncludeUndefined;
        }
        // If the index type is generic, or if the object type is generic and doesn't originate in an expression and
        // the operation isn't exclusively indexing the fixed (non-variadic) portion of a tuple type, we are performing
        // a higher-order index access where we cannot meaningfully access the properties of the object type. Note that
        // for a generic T and a non-generic K, we eagerly resolve T[K] if it originates in an expression. This is to
        // preserve backwards compatibility. For example, an element access 'this["foo"]' has always been resolved
        // eagerly using the constraint type of 'this' at the given location.
        if (shouldDeferIndexedAccessType(objectType, indexType, accessNode))
        {
            if ((objectType.flags & TypeFlags.AnyOrUnknown) != 0)
            {
                return objectType;
            }
            // Defer the operation by creating an indexed access type.
            var persistentAccessFlags = accessFlags & AccessFlags.Persistent;
            var key = getIndexedAccessKey(objectType, indexType, persistentAccessFlags, alias);
            var t = indexedAccessTypes.GetValueOrDefault(key);
            if (t == null)
            {
                t = newIndexedAccessType(objectType, indexType, persistentAccessFlags);
                t.alias = alias;
                indexedAccessTypes[key] = t;
            }
            return t;
        }
        // In the following we resolve T[K] to the type of the property in T selected by K.
        // We treat boolean as different from other unions to improve errors;
        // skipping straight to getPropertyTypeForIndexType gives errors with 'boolean' instead of 'true'.
        var apparentObjectType = getReducedApparentType(objectType);
        if ((indexType.flags & TypeFlags.Union) != 0 && (indexType.flags & TypeFlags.Boolean) == 0)
        {
            List<Type> propTypes = null;
            var wasMissingProp = false;
            foreach (var t in indexType.Types() ?? [])
            {
                var propType = getPropertyTypeForIndexType(objectType, apparentObjectType, t, indexType, accessNode, accessFlags | CoreUtil.IfElse(wasMissingProp, AccessFlags.SuppressNoImplicitAnyError, (AccessFlags)0));
                if (propType != null)
                {
                    (propTypes ??= new()).Add(propType);
                }
                else if (accessNode == null)
                {
                    // If there's no error node, we can immediately stop, since error reporting is off
                    return null;
                }
                else
                {
                    // Otherwise we set a flag and return at the end of the loop so we still mark all errors
                    wasMissingProp = true;
                }
            }
            if (wasMissingProp)
            {
                return null;
            }
            if ((accessFlags & AccessFlags.Writing) != 0)
            {
                return getIntersectionTypeEx(propTypes?.ToArray(), IntersectionFlags.None, alias);
            }
            return getUnionTypeEx(propTypes?.ToArray(), UnionReduction.Literal, alias, null);
        }
        return getPropertyTypeForIndexType(objectType, apparentObjectType, indexType, indexType, accessNode, accessFlags | AccessFlags.CacheSymbol | AccessFlags.ReportDeprecated);
    }

    internal Type getPropertyTypeForIndexType(Type originalObjectType, Type objectType, Type indexType, Type fullIndexType, Node accessNode, AccessFlags accessFlags)
    {
        Node accessExpression = null;
        if (accessNode != null && AstUtil.IsElementAccessExpression(accessNode))
        {
            accessExpression = accessNode;
        }
        string propName = null;
        var hasPropName = false;
        if (!(accessNode != null && AstUtil.IsPrivateIdentifier(accessNode)))
        {
            propName = getPropertyNameFromIndex(indexType, accessNode);
            hasPropName = propName != AstUtil.InternalSymbolNameMissing;
        }
        if (hasPropName)
        {
            if ((accessFlags & AccessFlags.Contextual) != 0)
            {
                var t = getTypeOfPropertyOfContextualType(objectType, propName);
                if (t == null)
                {
                    t = anyType;
                }
                return t;
            }
            var prop = getPropertyOfType(objectType, propName);
            if (prop != null)
            {
                if ((accessFlags & AccessFlags.ReportDeprecated) != 0 && accessNode != null && len(prop.Declarations()) != 0 && isDeprecatedSymbol(prop) && isUncalledFunctionReference(accessNode, prop))
                {
                    Node deprecatedNode;
                    if (accessExpression != null)
                    {
                        deprecatedNode = accessExpression.AsElementAccessExpression().ArgumentExpression;
                    }
                    else if (AstUtil.IsIndexedAccessTypeNode(accessNode))
                    {
                        deprecatedNode = accessNode.AsIndexedAccessTypeNode().IndexType;
                    }
                    else
                    {
                        deprecatedNode = accessNode;
                    }
                    addDeprecatedSuggestion(deprecatedNode, prop.Declarations(), propName);
                }
                if (accessExpression != null)
                {
                    markPropertyAsReferenced(prop, accessExpression, isSelfTypeAccess(accessExpression.Expression(), objectType.symbol));
                    if (isAssignmentToReadonlyEntity(accessExpression, prop, getAssignmentTargetKind(accessExpression)))
                    {
                        error(accessExpression.AsElementAccessExpression().ArgumentExpression, Diagnostics.Cannot_assign_to_0_because_it_is_a_read_only_property, symbolToString(prop));
                        return null;
                    }
                    if ((accessFlags & AccessFlags.CacheSymbol) != 0)
                    {
                        symbolNodeLinks.Get(accessNode).resolvedSymbol = prop;
                    }
                    if (isThisPropertyAccessInConstructor(accessExpression, prop))
                    {
                        return autoType;
                    }
                }
                Type propType;
                if ((accessFlags & AccessFlags.Writing) != 0)
                {
                    propType = getWriteTypeOfSymbol(prop);
                }
                else
                {
                    propType = getTypeOfSymbol(prop);
                }
                if (accessExpression != null && getAssignmentTargetKind(accessExpression) != AssignmentKind.Definite)
                {
                    return getFlowTypeOfReference(accessExpression, propType);
                }
                if (accessNode != null && AstUtil.IsIndexedAccessTypeNode(accessNode) && containsMissingType(propType))
                {
                    return getUnionType([propType, undefinedType]);
                }
                return propType;
            }
            if (everyType(objectType, isTupleType) && JsNumUtil.IsNumericLiteralName(propName))
            {
                var index = JsNumUtil.FromString(propName);
                if (accessNode != null && everyType(objectType, static t => (t.TargetTupleType().combinedFlags & ElementFlags.Variable) == 0) && (accessFlags & AccessFlags.AllowMissing) == 0)
                {
                    var indexNode = getIndexNodeForAccessExpression(accessNode);
                    if (isTupleType(objectType))
                    {
                        if (index < 0)
                        {
                            error(indexNode, Diagnostics.A_tuple_type_cannot_be_indexed_with_a_negative_value);
                            return undefinedType;
                        }
                        error(indexNode, Diagnostics.Tuple_type_0_of_length_1_has_no_element_at_index_2, TypeToString(objectType), getTypeReferenceArity(objectType), propName);
                    }
                    else
                    {
                        error(indexNode, Diagnostics.Property_0_does_not_exist_on_type_1, propName, TypeToString(objectType));
                    }
                }
                if (index >= 0)
                {
                    errorIfWritingToReadonlyIndex(getIndexInfoOfType(objectType, numberType), objectType, accessExpression);
                    return getTupleElementTypeOutOfStartCount(objectType, index, CoreUtil.IfElse((accessFlags & AccessFlags.IncludeUndefined) != 0, missingType, null));
                }
            }
        }
        if ((indexType.flags & TypeFlags.Nullable) == 0 && isTypeAssignableToKind(indexType, TypeFlags.StringLike | TypeFlags.NumberLike | TypeFlags.ESSymbolLike))
        {
            if ((objectType.flags & (TypeFlags.Any | TypeFlags.Never)) != 0)
            {
                return objectType;
            }
            // If no index signature is applicable, we default to the string index signature. In effect, this means the string
            // index signature applies even when accessing with a symbol-like type.
            var indexInfo = getApplicableIndexInfo(objectType, indexType);
            if (indexInfo == null)
            {
                indexInfo = getIndexInfoOfType(objectType, stringType);
            }
            if (indexInfo != null)
            {
                if ((accessFlags & AccessFlags.NoIndexSignatures) != 0 && indexInfo.keyType != numberType)
                {
                    if (accessExpression != null)
                    {
                        if ((accessFlags & AccessFlags.Writing) != 0)
                        {
                            error(accessExpression, Diagnostics.Type_0_is_generic_and_can_only_be_indexed_for_reading, TypeToString(originalObjectType));
                        }
                        else
                        {
                            error(accessExpression, Diagnostics.Type_0_cannot_be_used_to_index_type_1, TypeToString(indexType), TypeToString(originalObjectType));
                        }
                    }
                    return null;
                }
                if (accessNode != null && indexInfo.keyType == stringType && !isTypeAssignableToKind(indexType, TypeFlags.String | TypeFlags.Number))
                {
                    var indexNode = getIndexNodeForAccessExpression(accessNode);
                    error(indexNode, Diagnostics.Type_0_cannot_be_used_as_an_index_type, TypeToString(indexType));
                    if ((accessFlags & AccessFlags.IncludeUndefined) != 0)
                    {
                        return getUnionType([indexInfo.valueType, missingType]);
                    }
                    else
                    {
                        return indexInfo.valueType;
                    }
                }
                errorIfWritingToReadonlyIndex(indexInfo, objectType, accessExpression);
                // When accessing an enum object with its own type,
                // e.g. E[E.A] for enum E { A }, undefined shouldn't
                // be included in the result type
                if ((accessFlags & AccessFlags.IncludeUndefined) != 0 &&
                    !(objectType.symbol != null &&
                        (objectType.symbol.Flags() & (SymbolFlags.RegularEnum | SymbolFlags.ConstEnum)) != 0 &&
                        (indexType.symbol != null &&
                            (indexType.flags & TypeFlags.EnumLiteral) != 0 &&
                            getParentOfSymbol(indexType.symbol) == objectType.symbol)))
                {
                    return getUnionType([indexInfo.valueType, missingType]);
                }
                return indexInfo.valueType;
            }
            if ((indexType.flags & TypeFlags.Never) != 0)
            {
                return neverType;
            }
            if (isJSLiteralType(objectType))
            {
                return anyType;
            }
            if (accessExpression != null && !isConstEnumObjectType(objectType))
            {
                if (isObjectLiteralType(objectType))
                {
                    if (noImplicitAny && (indexType.flags & (TypeFlags.StringLiteral | TypeFlags.NumberLiteral)) != 0)
                    {
                        addDiagnostic(createDiagnosticForNode(accessExpression, Diagnostics.Property_0_does_not_exist_on_type_1, indexType.AsLiteralType().value, TypeToString(objectType)));
                        return undefinedType;
                    }
                    else if ((indexType.flags & (TypeFlags.Number | TypeFlags.String)) != 0)
                    {
                        var types = CoreUtil.Map(objectType.AsStructuredType().getProperties(), prop => getTypeOfSymbol(prop));
                        return getUnionType(partE_append(types, undefinedType));
                    }
                }
                if (objectType.symbol == globalThisSymbol && hasPropName && globalThisSymbol.Exports().Get(propName) != null && (globalThisSymbol.Exports().Get(propName).Flags() & SymbolFlags.BlockScoped) != 0)
                {
                    error(accessExpression, Diagnostics.Property_0_does_not_exist_on_type_1, propName, TypeToString(objectType));
                }
                else if (noImplicitAny && (accessFlags & AccessFlags.SuppressNoImplicitAnyError) == 0)
                {
                    if (hasPropName && typeHasStaticProperty(propName, objectType))
                    {
                        var typeName = TypeToString(objectType);
                        error(accessExpression, Diagnostics.Property_0_does_not_exist_on_type_1_Did_you_mean_to_access_the_static_member_2_instead, propName /* as string */, typeName, typeName + "[" + TsSharp.Scanning.ScannerUtil.GetTextOfNode(accessExpression.AsElementAccessExpression().ArgumentExpression) + "]");
                    }
                    else if (getIndexTypeOfType(objectType, numberType) != null)
                    {
                        error(accessExpression.AsElementAccessExpression().ArgumentExpression, Diagnostics.Element_implicitly_has_an_any_type_because_index_expression_is_not_of_type_number);
                    }
                    else
                    {
                        var suggestion = "";
                        if (hasPropName)
                        {
                            suggestion = getSuggestionForNonexistentProperty(propName, objectType);
                        }
                        if (suggestion != "")
                        {
                            error(accessExpression.AsElementAccessExpression().ArgumentExpression, Diagnostics.Property_0_does_not_exist_on_type_1_Did_you_mean_2, propName /* as string */, TypeToString(objectType), suggestion);
                        }
                        else
                        {
                            suggestion = getSuggestionForNonexistentIndexSignature(objectType, accessExpression, indexType);
                            if (suggestion != "")
                            {
                                error(accessExpression, Diagnostics.Element_implicitly_has_an_any_type_because_type_0_has_no_index_signature_Did_you_mean_to_call_1, TypeToString(objectType), suggestion);
                            }
                            else
                            {
                                Diagnostic diagnostic = null;
                                if ((indexType.flags & TypeFlags.EnumLiteral) != 0)
                                {
                                    diagnostic = NewDiagnosticForNode(accessExpression, Diagnostics.Property_0_does_not_exist_on_type_1, "[" + TypeToString(indexType) + "]", TypeToString(objectType));
                                }
                                else if ((indexType.flags & TypeFlags.UniqueESSymbol) != 0)
                                {
                                    var symbolName = getFullyQualifiedName(indexType.symbol, accessExpression);
                                    diagnostic = NewDiagnosticForNode(accessExpression, Diagnostics.Property_0_does_not_exist_on_type_1, "[" + symbolName + "]", TypeToString(objectType));
                                }
                                else if ((indexType.flags & TypeFlags.StringLiteral) != 0)
                                {
                                    diagnostic = NewDiagnosticForNode(accessExpression, Diagnostics.Property_0_does_not_exist_on_type_1, indexType.AsLiteralType().value, TypeToString(objectType));
                                }
                                else if ((indexType.flags & TypeFlags.NumberLiteral) != 0)
                                {
                                    diagnostic = NewDiagnosticForNode(accessExpression, Diagnostics.Property_0_does_not_exist_on_type_1, indexType.AsLiteralType().value, TypeToString(objectType));
                                }
                                else if ((indexType.flags & (TypeFlags.Number | TypeFlags.String)) != 0)
                                {
                                    diagnostic = NewDiagnosticForNode(accessExpression, Diagnostics.No_index_signature_with_a_parameter_of_type_0_was_found_on_type_1, TypeToString(indexType), TypeToString(objectType));
                                }
                                addDiagnostic(NewDiagnosticChainForNode(diagnostic, accessExpression, Diagnostics.Element_implicitly_has_an_any_type_because_expression_of_type_0_can_t_be_used_to_index_type_1, TypeToString(fullIndexType), TypeToString(objectType)));
                            }
                        }
                    }
                }
                return null;
            }
        }
        if ((accessFlags & AccessFlags.AllowMissing) != 0 && isObjectLiteralType(objectType))
        {
            return undefinedType;
        }
        if (isJSLiteralType(objectType))
        {
            return anyType;
        }
        if (accessNode != null)
        {
            var indexNode = getIndexNodeForAccessExpression(accessNode);
            if (indexNode.Kind != Kind.BigIntLiteral && (indexType.flags & (TypeFlags.StringLiteral | TypeFlags.NumberLiteral)) != 0)
            {
                error(indexNode, Diagnostics.Property_0_does_not_exist_on_type_1, indexType.AsLiteralType().value, TypeToString(objectType));
            }
            else if ((indexType.flags & (TypeFlags.String | TypeFlags.Number)) != 0)
            {
                error(indexNode, Diagnostics.Type_0_has_no_matching_index_signature_for_type_1, TypeToString(objectType), TypeToString(indexType));
            }
            else
            {
                string typeString;
                if (indexNode.Kind == Kind.BigIntLiteral)
                {
                    typeString = "bigint";
                }
                else
                {
                    typeString = TypeToString(indexType);
                }
                error(indexNode, Diagnostics.Type_0_cannot_be_used_as_an_index_type, typeString);
            }
        }
        if (IsTypeAny(indexType))
        {
            return indexType;
        }
        return null;
    }

    internal bool typeHasStaticProperty(string propName, Type containingType)
    {
        if (containingType.symbol != null)
        {
            var prop = getPropertyOfType(getTypeOfSymbol(containingType.symbol), propName);
            return prop != null && prop.ValueDeclaration() != null && AstUtil.IsStatic(prop.ValueDeclaration());
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal string getSuggestionForNonexistentProperty(string name, Type containingType)
    {
        var symbol = getSpellingSuggestionForName(name, getPropertiesOfType(containingType) ?? [], SymbolFlags.Value);
        if (symbol != null)
        {
            return symbol.Name();
        }
        return "";
    }

    internal string getSuggestionForNonexistentIndexSignature(Type objectType, Node expr, Type keyedType)
    {
        // check if object type has setter or getter
        bool hasProp(string name)
        {
            var prop = getPropertyOfObjectType(objectType, name);
            if (prop != null)
            {
                var s = getSingleCallSignature(getTypeOfSymbol(prop));
                return s != null && getMinArgumentCount(s) >= 1 && isTypeAssignableTo(keyedType, getTypeAtPosition(s, 0));
            }
            return false;
        }
        var suggestedMethod = CoreUtil.IfElse(AstUtil.IsAssignmentTarget(expr), "set", "get");
        if (!hasProp(suggestedMethod))
        {
            return "";
        }
        var suggestion = tryGetPropertyAccessOrIdentifierToString(expr.Expression());
        if (suggestion == "")
        {
            return suggestedMethod;
        }
        return suggestion + "." + suggestedMethod;
    }

    internal Type getSuggestedTypeForNonexistentStringLiteralType(Type source, Type target)
    {
        var candidates = CoreUtil.FilterSeq(target.Types(), static t => (t.flags & TypeFlags.StringLiteral) != 0);
        return CoreUtil.GetSpellingSuggestionWithMaxCandidateCount(getStringLiteralValue(source), candidates, getStringLiteralValue, CompareTypes, 1000);
    }
}

public static partial class CheckerUtil
{
    internal static Node getIndexNodeForAccessExpression(Node accessNode)
    {
        switch (accessNode.Kind)
        {
            case Kind.ElementAccessExpression:
                return accessNode.AsElementAccessExpression().ArgumentExpression;
            case Kind.IndexedAccessType:
                return accessNode.AsIndexedAccessTypeNode().IndexType;
            case Kind.ComputedPropertyName:
                return accessNode.Expression();
        }
        return accessNode;
    }
}

public sealed partial class Checker
{
    internal void errorIfWritingToReadonlyIndex(IndexInfo indexInfo, Type objectType, Node accessExpression)
    {
        if (indexInfo != null && indexInfo.isReadonly && accessExpression != null && (AstUtil.IsAssignmentTarget(accessExpression) || isDeleteTarget(accessExpression)))
        {
            error(accessExpression, Diagnostics.Index_signature_in_type_0_only_permits_reading, TypeToString(objectType));
        }
    }

    internal bool isSelfTypeAccess(Node name, Symbol parent) =>
        name.Kind == Kind.ThisKeyword || parent != null && AstUtil.IsEntityNameExpression(name) && parent == getResolvedSymbol(AstUtil.GetFirstIdentifier(name));

    internal bool isAssignmentToReadonlyEntity(Node expr, Symbol symbol, AssignmentKind assignmentKind)
    {
        if (assignmentKind == AssignmentKind.None)
        {
            // no assignment means it doesn't matter whether the entity is readonly
            return false;
        }
        if (AstUtil.IsAccessExpression(expr))
        {
            var node = AstUtil.SkipParentheses(expr.Expression());
            if (AstUtil.IsIdentifier(node))
            {
                var expressionSymbol = getResolvedSymbol(node);
                // CommonJS module.exports is never readonly
                if ((expressionSymbol.Flags() & SymbolFlags.ModuleExports) != 0)
                {
                    return false;
                }
            }
        }
        if (isReadonlySymbol(symbol))
        {
            // Allow assignments to readonly properties within constructors of the same class declaration.
            if ((symbol.Flags() & SymbolFlags.Property) != 0 && AstUtil.IsAccessExpression(expr) && expr.Expression().Kind == Kind.ThisKeyword)
            {
                // Look for if this is the constructor for the class that `symbol` is a property of.
                var ctor = getControlFlowContainer(expr);
                if (ctor == null || !AstUtil.IsConstructorDeclaration(ctor))
                {
                    return true;
                }
                if (symbol.ValueDeclaration() != null)
                {
                    var isAssignmentDeclaration = AstUtil.IsBinaryExpression(symbol.ValueDeclaration());
                    var isLocalPropertyDeclaration = ctor.Parent == symbol.ValueDeclaration().Parent;
                    var isLocalParameterProperty = ctor == symbol.ValueDeclaration().Parent;
                    var isLocalThisPropertyAssignment = isAssignmentDeclaration && symbol.Parent().ValueDeclaration() == ctor.Parent;
                    var isLocalThisPropertyAssignmentConstructorFunction = isAssignmentDeclaration && symbol.Parent().ValueDeclaration() == ctor;
                    var isWriteableSymbol = isLocalPropertyDeclaration || isLocalParameterProperty || isLocalThisPropertyAssignment || isLocalThisPropertyAssignmentConstructorFunction;
                    return !isWriteableSymbol;
                }
            }
            return true;
        }
        if (AstUtil.IsAccessExpression(expr))
        {
            // references through namespace import should be readonly
            var node = AstUtil.SkipParentheses(expr.Expression());
            if (AstUtil.IsIdentifier(node))
            {
                var expressionSymbol = getResolvedSymbol(node);
                if ((expressionSymbol.Flags() & SymbolFlags.Alias) != 0)
                {
                    var declaration = getDeclarationOfAliasSymbol(expressionSymbol);
                    return declaration != null && AstUtil.IsNamespaceImport(declaration);
                }
            }
        }
        return false;
    }

    internal bool isThisPropertyAccessInConstructor(Node node, Symbol prop)
    {
        Node constructor = null;
        var (kind, location) = isConstructorDeclaredThisProperty(prop);
        if (kind == thisAssignmentDeclarationKind.thisAssignmentDeclarationConstructor)
        {
            constructor = location;
        }
        else if (isThisProperty(node) && isAutoTypedProperty(prop))
        {
            constructor = getDeclaringConstructor(prop);
        }
        return AstUtil.GetThisContainer(node, true /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/) == constructor;
    }

    internal bool isAutoTypedProperty(Symbol symbol)
    {
        // A property is auto-typed when its declaration has no type annotation or initializer and we're in
        // noImplicitAny mode or a .js file.
        var declaration = symbol.ValueDeclaration();
        return declaration != null && AstUtil.IsPropertyDeclaration(declaration) && declaration.Type() == null && declaration.Initializer() == null && noImplicitAny;
    }

    internal Node getDeclaringConstructor(Symbol symbol)
    {
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            var container = AstUtil.GetThisContainer(declaration, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
            if (container != null && AstUtil.IsConstructorDeclaration(container))
            {
                return container;
            }
        }
        return null;
    }

    internal string getPropertyNameFromIndex(Type indexType, Node accessNode)
    {
        if (isTypeUsableAsPropertyName(indexType))
        {
            return getPropertyNameFromType(indexType);
        }
        if (accessNode != null && AstUtil.IsPropertyName(accessNode))
        {
            return AstUtil.GetPropertyNameForPropertyNameNode(accessNode);
        }
        return AstUtil.InternalSymbolNameMissing;
    }

    internal bool isStringIndexSignatureOnlyTypeWorker(Type t) =>
        (t.flags & TypeFlags.Object) != 0 && (t.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) == 0 && !isGenericMappedType(t) && getPropertyCountOfType(t) == 0 && len(getIndexInfosOfType(t)) == 1 && getIndexInfoOfType(t, stringType) != null ||
        (t.flags & TypeFlags.UnionOrIntersection) != 0 && CoreUtil.Every(t.Types(), isStringIndexSignatureOnlyType);

    internal bool shouldDeferIndexedAccessType(Type objectType, Type indexType, Node accessNode)
    {
        if (isGenericIndexType(indexType))
        {
            return true;
        }
        if (accessNode != null && !AstUtil.IsIndexedAccessTypeNode(accessNode))
        {
            return isGenericTupleType(objectType) && !indexTypeLessThan(indexType, getTotalFixedElementCount(objectType.TargetTupleType()));
        }
        return isGenericObjectType(objectType) && !(isTupleType(objectType) && indexTypeLessThan(indexType, getTotalFixedElementCount(objectType.TargetTupleType()))) ||
            isGenericReducibleType(objectType);
    }
}

public static partial class CheckerUtil
{
    internal static bool indexTypeLessThan(Type indexType, int limit) =>
        everyType(indexType, t =>
        {
            if ((t.flags & TypeFlags.StringOrNumberLiteral) != 0)
            {
                var propName = getPropertyNameFromType(t);
                if (JsNumUtil.IsNumericLiteralName(propName))
                {
                    var index = JsNumUtil.FromString(propName);
                    return index >= 0 && index < (Number)limit;
                }
            }
            return false;
        });
}

public sealed partial class Checker
{
    internal Type getNoInferType(Type t)
    {
        if (isNoInferTargetType(t))
        {
            return getOrCreateSubstitutionType(t, unknownType);
        }
        return t;
    }

    internal bool isNoInferTargetType(Type t) =>
        // This is effectively a more conservative and predictable form of couldContainTypeVariables. We want to
        // preserve NoInfer<T> only for types that could contain type variables, but we don't want to exhaustively
        // examine all object type members.
        (t.flags & TypeFlags.UnionOrIntersection) != 0 && CoreUtil.Some(t.AsUnionOrIntersectionType().types, isNoInferTargetType) ||
        (t.flags & TypeFlags.Substitution) != 0 && !isNoInferType(t) && isNoInferTargetType(t.AsSubstitutionType().baseType) ||
        (t.flags & TypeFlags.Object) != 0 && !IsEmptyAnonymousObjectType(t) ||
        (t.flags & (TypeFlags.Instantiable & ~TypeFlags.Substitution)) != 0 && !isPatternLiteralType(t);

    internal Type getSubstitutionType(Type baseType, Type constraint)
    {
        if ((constraint.flags & TypeFlags.AnyOrUnknown) != 0 || constraint == baseType || (baseType.flags & TypeFlags.Any) != 0)
        {
            return baseType;
        }
        return getOrCreateSubstitutionType(baseType, constraint);
    }

    internal Type getOrCreateSubstitutionType(Type baseType, Type constraint)
    {
        var key = new SubstitutionTypeKey { baseId = baseType.id, constraintId = constraint.id };
        var cached = substitutionTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var result = newSubstitutionType(baseType, constraint);
        substitutionTypes[key] = result;
        return result;
    }

    internal Type getBaseConstraintOrType(Type t)
    {
        var constraint = getBaseConstraintOfType(t);
        if (constraint != null)
        {
            return constraint;
        }
        return t;
    }

    internal Type getBaseConstraintOfType(Type t)
    {
        if ((t.flags & (TypeFlags.InstantiableNonPrimitive | TypeFlags.UnionOrIntersection | TypeFlags.TemplateLiteral | TypeFlags.StringMapping | TypeFlags.Index)) != 0 || isGenericTupleType(t))
        {
            var constraint = getResolvedBaseConstraint(t, null);
            if (constraint != noConstraintType && constraint != circularConstraintType)
            {
                return constraint;
            }
            return null;
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    // repeatsInBaseConstraintWalk reports whether the candidate type shares a
    // recursion identity with a frame on stack and has an equal or higher type ID.
    // Type IDs are assigned in creation order: expanding instantiations
    // (Foo<T> -> Foo<Foo<T>>) create types with higher IDs, while walking into
    // component types with the same identity, such as the object type of an
    // indexed access (T["a"]["a"] -> T["a"]), moves to lower IDs and terminates.
    internal static bool repeatsInBaseConstraintWalk(RecursionId identity, TypeId id, baseConstraintFrame[] stack)
    {
        foreach (var f in stack ?? [])
        {
            if (object.Equals(f.identity.value, identity.value) && id >= f.id)
            {
                return true;
            }
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal Type getResolvedBaseConstraint(Type t, baseConstraintFrame[] stack)
    {
        var constrained = t.AsConstrainedType();
        if (constrained == null)
        {
            return t;
        }
        if (constrained.resolvedBaseConstraint != null)
        {
            return constrained.resolvedBaseConstraint;
        }
        if (!pushTypeResolution(t, TypeSystemPropertyName.ResolvedBaseConstraint))
        {
            return circularConstraintType;
        }
        Type constraint = null;
        // We always explore at least 10 levels of nested constraints. Thereafter, we continue to explore
        // up to 50 levels of nested constraints provided there are no "deeply nested" types on the stack
        // (i.e. no types for which five instantiations have been recorded on the stack). If we reach 50
        // levels of nesting, we are presumably exploring a repeating pattern with a long cycle that hasn't
        // yet triggered the deeply nested limiter. We have no test cases that actually get to 50 levels of
        // nesting, so it is effectively just a safety stop.
        var identity = getRecursionIdentity(t);
        if (len(stack) < 10 || len(stack) < 50 && !repeatsInBaseConstraintWalk(identity, t.id, stack))
        {
            constraint = computeBaseConstraint(getSimplifiedType(t /*writing*/, false), partE_append(stack, new baseConstraintFrame { identity = identity, id = t.id }));
        }
        if (!popTypeResolution())
        {
            if ((t.flags & TypeFlags.TypeParameter) != 0)
            {
                var errorNode = getConstraintDeclaration(t);
                if (errorNode != null)
                {
                    var diagnostic = error(errorNode, Diagnostics.Type_parameter_0_has_a_circular_constraint, TypeToString(t));
                    if (currentNode != null && !isNodeDescendantOf(errorNode, currentNode) && !isNodeDescendantOf(currentNode, errorNode))
                    {
                        diagnostic.AddRelatedInfo(NewDiagnosticForNode(currentNode, Diagnostics.Circularity_originates_in_type_at_this_location));
                    }
                }
            }
            constraint = circularConstraintType;
        }
        if (constraint == null)
        {
            constraint = noConstraintType;
        }
        if (constrained.resolvedBaseConstraint == null)
        {
            constrained.resolvedBaseConstraint = constraint;
        }
        return constraint;
    }

    internal Type computeBaseConstraint(Type t, baseConstraintFrame[] stack)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0)
        {
            var constraint = getConstraintFromTypeParameter(t);
            if (t.AsTypeParameter().isThisType)
            {
                return constraint;
            }
            return getNextBaseConstraint(constraint, stack);
        }
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            var types = t.Types();
            var constraints = new List<Type>(types.Length);
            var different = false;
            foreach (var s in types)
            {
                var constraint = getNextBaseConstraint(s, stack);
                if (constraint != null)
                {
                    if (constraint != s)
                    {
                        different = true;
                    }
                    constraints.Add(constraint);
                }
                else
                {
                    different = true;
                }
            }
            if (!different)
            {
                return t;
            }
            if ((t.flags & TypeFlags.Union) != 0 && constraints.Count == types.Length)
            {
                return getUnionType(constraints.ToArray());
            }
            if ((t.flags & TypeFlags.Intersection) != 0 && constraints.Count != 0)
            {
                return getIntersectionType(constraints.ToArray());
            }
            return null;
        }
        if ((t.flags & TypeFlags.Index) != 0)
        {
            if (isGenericMappedType(t.AsIndexType().target))
            {
                var mappedType = t.AsIndexType().target;
                if (getNameTypeFromMappedType(mappedType) != null && !isMappedTypeWithKeyofConstraintDeclaration(mappedType))
                {
                    return getNextBaseConstraint(getIndexTypeForMappedType(mappedType, IndexFlags.None), stack);
                }
            }
            return stringNumberSymbolType;
        }
        if ((t.flags & TypeFlags.TemplateLiteral) != 0)
        {
            var types = t.Types();
            var constraints = new List<Type>(types.Length);
            foreach (var s in types)
            {
                var constraint = getNextBaseConstraint(s, stack);
                if (constraint != null)
                {
                    constraints.Add(constraint);
                }
            }
            if (constraints.Count == types.Length)
            {
                return getTemplateLiteralType(t.AsTemplateLiteralType().texts, constraints.ToArray());
            }
            return stringType;
        }
        if ((t.flags & TypeFlags.StringMapping) != 0)
        {
            var constraint = getNextBaseConstraint(t.Target(), stack);
            if (constraint != null && constraint != t.Target())
            {
                return getStringMappingType(t.symbol, constraint);
            }
            return stringType;
        }
        if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            if (isMappedTypeGenericIndexedAccess(t))
            {
                // For indexed access types of the form { [P in K]: E }[X], where K is non-generic and X is generic,
                // we substitute an instantiation of E where P is replaced with X.
                return getNextBaseConstraint(substituteIndexedMappedType(t.AsIndexedAccessType().objectType, t.AsIndexedAccessType().indexType), stack);
            }
            var baseObjectType = getNextBaseConstraint(t.AsIndexedAccessType().objectType, stack);
            var baseIndexType = getNextBaseConstraint(t.AsIndexedAccessType().indexType, stack);
            if (baseObjectType == null || baseIndexType == null)
            {
                return null;
            }
            return getNextBaseConstraint(getIndexedAccessTypeOrUndefined(baseObjectType, baseIndexType, t.AsIndexedAccessType().accessFlags, null, null), stack);
        }
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            if (conditionalConstraintDepth >= 100)
            {
                return null;
            }
            conditionalConstraintDepth++;
            var constraint = getConstraintFromConditionalType(t);
            conditionalConstraintDepth--;
            return getNextBaseConstraint(constraint, stack);
        }
        if ((t.flags & TypeFlags.Substitution) != 0)
        {
            return getNextBaseConstraint(getSubstitutionIntersection(t), stack);
        }
        if (isGenericTupleType(t))
        {
            // We substitute constraints for variadic elements only when the constraints are array types or
            // non-variadic tuple types as we want to avoid further (possibly unbounded) recursion.
            var elementTypes = getElementTypes(t);
            var elementInfos = t.TargetTupleType().elementInfos;
            var newElements = new Type[len(elementTypes)];
            for (var i = 0; i < newElements.Length; i++)
            {
                var v = elementTypes[i];
                var newElement = v;
                if ((v.flags & TypeFlags.TypeParameter) != 0 && (elementInfos[i].flags & ElementFlags.Variadic) != 0)
                {
                    var constraint = getNextBaseConstraint(v, stack);
                    if (constraint != null && constraint != v && everyType(constraint, n => isArrayOrTupleType(n) && !isGenericTupleType(n)))
                    {
                        newElement = constraint;
                    }
                }
                newElements[i] = newElement;
            }
            return createTupleTypeEx(newElements, elementInfos, t.TargetTupleType().@readonly);
        }
        return t;
    }

    internal Type getNextBaseConstraint(Type t, baseConstraintFrame[] stack)
    {
        if (t == null)
        {
            return null;
        }
        var constraint = getResolvedBaseConstraint(t, stack);
        if (constraint == noConstraintType || constraint == circularConstraintType)
        {
            return null;
        }
        return constraint;
    }

    // Return true if type might be of the given kind. A union or intersection type might be of a given
    // kind if at least one constituent type is of the given kind.
    internal bool maybeTypeOfKind(Type t, TypeFlags kind)
    {
        if ((t.flags & kind) != 0)
        {
            return true;
        }
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            foreach (var u in t.Types() ?? [])
            {
                if (maybeTypeOfKind(u, kind))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal bool maybeTypeOfKindConsideringBaseConstraint(Type t, TypeFlags kind)
    {
        if (maybeTypeOfKind(t, kind))
        {
            return true;
        }
        var baseConstraint = getBaseConstraintOrType(t);
        return baseConstraint != null && maybeTypeOfKind(baseConstraint, kind);
    }

    internal bool allTypesAssignableToKind(Type source, TypeFlags kind) => allTypesAssignableToKindEx(source, kind, false);

    internal bool allTypesAssignableToKindEx(Type source, TypeFlags kind, bool strict)
    {
        if ((source.flags & TypeFlags.Union) != 0)
        {
            return CoreUtil.Every(source.Types(), (c: this, kind, strict), static (st, subType) => st.c.allTypesAssignableToKindEx(subType, st.kind, st.strict)); // state: no closure per call
        }
        return isTypeAssignableToKindEx(source, kind, strict);
    }

    internal bool isTypeAssignableToKind(Type source, TypeFlags kind) => isTypeAssignableToKindEx(source, kind, false);

    internal bool isTypeAssignableToKindEx(Type source, TypeFlags kind, bool strict)
    {
        if ((source.flags & kind) != 0)
        {
            return true;
        }
        if (strict && (source.flags & (TypeFlags.AnyOrUnknown | TypeFlags.Void | TypeFlags.Undefined | TypeFlags.Null)) != 0)
        {
            return false;
        }
        return (kind & TypeFlags.NumberLike) != 0 && isTypeAssignableTo(source, numberType) ||
            (kind & TypeFlags.BigIntLike) != 0 && isTypeAssignableTo(source, bigintType) ||
            (kind & TypeFlags.StringLike) != 0 && isTypeAssignableTo(source, stringType) ||
            (kind & TypeFlags.BooleanLike) != 0 && isTypeAssignableTo(source, booleanType) ||
            (kind & TypeFlags.Void) != 0 && isTypeAssignableTo(source, voidType) ||
            (kind & TypeFlags.Never) != 0 && isTypeAssignableTo(source, neverType) ||
            (kind & TypeFlags.Null) != 0 && isTypeAssignableTo(source, nullType) ||
            (kind & TypeFlags.Undefined) != 0 && isTypeAssignableTo(source, undefinedType) ||
            (kind & TypeFlags.ESSymbol) != 0 && isTypeAssignableTo(source, esSymbolType) ||
            (kind & TypeFlags.NonPrimitive) != 0 && isTypeAssignableTo(source, nonPrimitiveType);
    }
}

public static partial class CheckerUtil
{
    internal static bool isConstEnumObjectType(Type t) => (t.objectFlags & ObjectFlags.Anonymous) != 0 && t.symbol != null && isConstEnumSymbol(t.symbol);

    internal static bool isConstEnumSymbol(Symbol symbol) => (symbol.Flags() & SymbolFlags.ConstEnum) != 0;
}

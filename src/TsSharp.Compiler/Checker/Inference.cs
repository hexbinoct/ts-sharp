// Ported from TypeScript v7.1.2: tsc/internal/checker/inference.go (functions; the type declarations are in
// Inference.Types.cs)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.JsNum;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal InferenceState getInferenceState()
    {
        var n = freeinferenceState;
        if (n == null)
        {
            n = new InferenceState();
        }
        freeinferenceState = n.next;
        return n;
    }

    internal void putInferenceState(InferenceState n)
    {
        n.visited.clear();
        // Go: *n = InferenceState{inferences: n.inferences[:0], visited: n.visited, sourceStack: n.sourceStack[:0],
        // targetStack: n.targetStack[:0], next: c.freeinferenceState}
        n.inferences = null;
        n.originalSource = null;
        n.originalTarget = null;
        n.priority = 0;
        n.inferencePriority = 0;
        n.contravariant = false;
        n.bivariant = false;
        n.expandingFlags = 0;
        n.propagationType = null;
        n.sourceStack?.Clear();
        n.targetStack?.Clear();
        n.next = freeinferenceState;
        freeinferenceState = n;
    }

    internal void inferTypes(InferenceInfo[] inferences, Type originalSource, Type originalTarget, InferencePriority priority, bool contravariant)
    {
        var n = getInferenceState();
        n.inferences = inferences;
        n.originalSource = originalSource;
        n.originalTarget = originalTarget;
        n.priority = priority;
        n.inferencePriority = InferencePriority.MaxValue;
        n.contravariant = contravariant;
        inferFromTypes(n, originalSource, originalTarget);
        putInferenceState(n);
    }

    internal void inferFromTypes(InferenceState n, Type source, Type target)
    {
        if (!couldContainTypeVariables(target) || isNoInferType(target))
        {
            return;
        }
        if (source == wildcardType || source == blockedStringType)
        {
            // We are inferring from an 'any' type. We want to infer this type for every type parameter
            // referenced in the target type, so we record it as the propagation type and infer from the
            // target to itself. Then, as we find candidates we substitute the propagation type.
            var savePropagationType = n.propagationType;
            n.propagationType = source;
            inferFromTypes(n, target, target);
            n.propagationType = savePropagationType;
            return;
        }
        if (source.alias != null && target.alias != null && source.alias.symbol == target.alias.symbol)
        {
            if (len(source.alias.typeArguments) != 0 || len(target.alias.typeArguments) != 0)
            {
                invokeOnce(n, source, target, static (c, n, s, t) => c.inferFromAliasTypeArguments(n, s, t));
            }
            // And if there weren't any type arguments, there's no reason to run inference as the types must be the same.
            return;
        }
        if (source == target && (source.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            // When source and target are the same union or intersection type, just relate each constituent
            // type to itself.
            foreach (var t in source.Types() ?? [])
            {
                inferFromTypes(n, t, t);
            }
            return;
        }
        if ((target.flags & TypeFlags.Union) != 0)
        {
            Type[] sourceTypes;
            if ((source.flags & TypeFlags.Union) != 0)
            {
                sourceTypes = source.Types();
            }
            else
            {
                sourceTypes = [source];
            }
            // First, infer between identically matching source and target constituents and remove the
            // matching types.
            var (tempSources, tempTargets) = inferFromMatchingTypes(n, sourceTypes, target.Types(), static (c, s, t) => c.isTypeOrBaseIdenticalTo(s, t), false /*sort*/);
            // Next, infer between closely matching source and target constituents and remove
            // the matching types. Types closely match when they are instantiations of the same
            // object type or instantiations of the same type alias.
            var (sources, targets) = inferFromMatchingTypes(n, tempSources, tempTargets, static (c, s, t) => c.isTypeCloselyMatchedBy(s, t), true /*sort*/);
            if (len(targets) == 0)
            {
                return;
            }
            target = getUnionType(targets);
            if (len(sources) == 0)
            {
                // All source constituents have been matched and there is nothing further to infer from.
                // However, simply making no inferences is undesirable because it could ultimately mean
                // inferring a type parameter constraint. Instead, make a lower priority inference from
                // the full source to whatever remains in the target. For example, when inferring from
                // string to 'string | T', make a lower priority inference of string for T.
                inferWithPriority(n, source, target, InferencePriority.NakedTypeVariable);
                return;
            }
            source = getUnionType(sources);
        }
        else if ((target.flags & TypeFlags.Intersection) != 0 && !CoreUtil.Every<Type>(target.Types(), isNonGenericObjectType))
        {
            // We reduce intersection types unless they're simple combinations of object types. For example,
            // when inferring from 'string[] & { extra: any }' to 'string[] & T' we want to remove string[] and
            // infer { extra: any } for T. But when inferring to 'string[] & Iterable<T>' we want to keep the
            // string[] on the source side and infer string for T.
            if ((source.flags & TypeFlags.Union) == 0)
            {
                Type[] sourceTypes;
                if ((source.flags & TypeFlags.Intersection) != 0)
                {
                    sourceTypes = source.Types();
                }
                else
                {
                    sourceTypes = [source];
                }
                // Infer between identically matching source and target constituents and remove the matching types.
                var (sources, targets) = inferFromMatchingTypes(n, sourceTypes, target.Types(), static (c, s, t) => c.isTypeIdenticalTo(s, t), false /*sort*/);
                if (len(sources) == 0 || len(targets) == 0)
                {
                    return;
                }
                source = getIntersectionType(sources);
                target = getIntersectionType(targets);
            }
        }
        if ((target.flags & (TypeFlags.IndexedAccess | TypeFlags.Substitution)) != 0)
        {
            if (isNoInferType(target))
            {
                return;
            }
            target = getActualTypeVariable(target);
        }
        if ((target.flags & TypeFlags.TypeVariable) != 0)
        {
            // Skip inference if the source is "blocked", which is used by the language service to
            // prevent inference on nodes currently being edited.
            if (isFromInferenceBlockedSource(source))
            {
                return;
            }
            var inference = getInferenceInfoForType(n, target);
            if (inference != null)
            {
                // If target is a type parameter, make an inference, unless the source type contains
                // a "non-inferrable" type. Types with this flag set are markers used to prevent inference.
                //
                // For example:
                //     - anyFunctionType is a wildcard type that's used to avoid contextually typing functions;
                //       it's internal, so should not be exposed to the user by adding it as a candidate.
                //     - autoType (and autoArrayType) is a special "any" used in control flow; like anyFunctionType,
                //       it's internal and should not be observable.
                //     - silentNeverType is returned by getInferredType when instantiating a generic function for
                //       inference (and a type variable has no mapping).
                //
                // This flag is infectious; if we produce Box<never> (where never is silentNeverType), Box<never> is
                // also non-inferrable.
                //
                // As a special case, also ignore nonInferrableAnyType, which is a special form of the any type
                // used as a stand-in for binding elements when they are being inferred.
                if ((source.objectFlags & ObjectFlags.NonInferrableType) != 0 || source == nonInferrableAnyType)
                {
                    return;
                }
                if (!inference.isFixed)
                {
                    var candidate = CoreUtil.OrElse(n.propagationType, source);
                    if (candidate == blockedStringType)
                    {
                        return;
                    }
                    if (n.priority < inference.priority)
                    {
                        inference.candidates = null;
                        inference.contraCandidates = null;
                        inference.topLevel = true;
                        inference.priority = n.priority;
                    }
                    if (n.priority == inference.priority)
                    {
                        // We make contravariant inferences only if we are in a pure contravariant position,
                        // i.e. only if we have not descended into a bivariant position.
                        if (n.contravariant && !n.bivariant)
                        {
                            if (inference.contraCandidates == null || !inference.contraCandidates.Contains(candidate))
                            {
                                (inference.contraCandidates ??= new()).Add(candidate);
                                clearCachedInferences(n.inferences);
                            }
                        }
                        else if (inference.candidates == null || !inference.candidates.Contains(candidate))
                        {
                            (inference.candidates ??= new()).Add(candidate);
                            clearCachedInferences(n.inferences);
                        }
                    }
                    if ((n.priority & InferencePriority.ReturnType) == 0 && (target.flags & TypeFlags.TypeParameter) != 0 && inference.topLevel && !isTypeParameterAtTopLevel(n.originalTarget, target, 0))
                    {
                        inference.topLevel = false;
                        clearCachedInferences(n.inferences);
                    }
                }
                n.inferencePriority = (InferencePriority)Math.Min((int)n.inferencePriority, (int)n.priority);
                return;
            }
            // Infer to the simplified version of an indexed access, if possible, to (hopefully) expose more bare type parameters to the inference engine
            var simplified = getSimplifiedType(target, false /*writing*/);
            if (simplified != target)
            {
                inferFromTypes(n, source, simplified);
            }
            else if ((target.flags & TypeFlags.IndexedAccess) != 0)
            {
                var indexType = getSimplifiedType(target.AsIndexedAccessType().indexType, false /*writing*/);
                // Generally simplifications of instantiable indexes are avoided to keep relationship checking correct, however if our target is an access, we can consider
                // that key of that access to be "instantiated", since we're looking to find the infernce goal in any way we can.
                if ((indexType.flags & TypeFlags.Instantiable) != 0)
                {
                    var simplifiedAccess = distributeIndexOverObjectType(getSimplifiedType(target.AsIndexedAccessType().objectType, false /*writing*/), indexType, false /*writing*/);
                    if (simplifiedAccess != null && simplifiedAccess != target)
                    {
                        inferFromTypes(n, source, simplifiedAccess);
                    }
                }
            }
        }
        if ((source.objectFlags & ObjectFlags.Reference) != 0 && (target.objectFlags & ObjectFlags.Reference) != 0 && (source.AsTypeReference().target == target.AsTypeReference().target || isArrayType(source) && isArrayType(target)) && !(source.AsTypeReference().node != null && target.AsTypeReference().node != null))
        {
            // If source and target are references to the same generic type, infer from type arguments
            invokeOnce(n, source, target, static (c, n, s, t) => c.inferFromReferenceTypeArguments(n, s, t));
        }
        else if ((source.flags & TypeFlags.Index) != 0 && (target.flags & TypeFlags.Index) != 0)
        {
            inferFromContravariantTypes(n, source.AsIndexType().target, target.AsIndexType().target);
        }
        else if ((isLiteralType(source) || (source.flags & TypeFlags.String) != 0) && (target.flags & TypeFlags.Index) != 0)
        {
            var empty = createEmptyObjectTypeFromStringLiteral(source);
            inferFromContravariantTypesWithPriority(n, empty, target.AsIndexType().target, InferencePriority.LiteralKeyof);
        }
        else if ((source.flags & TypeFlags.IndexedAccess) != 0 && (target.flags & TypeFlags.IndexedAccess) != 0)
        {
            inferFromTypes(n, source.AsIndexedAccessType().objectType, target.AsIndexedAccessType().objectType);
            inferFromTypes(n, source.AsIndexedAccessType().indexType, target.AsIndexedAccessType().indexType);
        }
        else if ((source.flags & TypeFlags.StringMapping) != 0 && (target.flags & TypeFlags.StringMapping) != 0)
        {
            if (source.symbol == target.symbol)
            {
                inferFromTypes(n, source.AsStringMappingType().target, target.AsStringMappingType().target);
            }
        }
        else if ((source.flags & TypeFlags.Substitution) != 0)
        {
            inferFromTypes(n, source.AsSubstitutionType().baseType, target);
            // Make substitute inference at a lower priority
            inferWithPriority(n, getSubstitutionIntersection(source), target, InferencePriority.SubstituteSource);
        }
        else if ((target.flags & TypeFlags.Conditional) != 0)
        {
            invokeOnce(n, source, target, static (c, n, s, t) => c.inferToConditionalType(n, s, t));
        }
        else if ((target.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            inferToMultipleTypes(n, source, target.Types(), target.flags);
        }
        else if ((source.flags & TypeFlags.Union) != 0)
        {
            // Source is a union or intersection type, infer from each constituent type
            foreach (var sourceType in source.Types() ?? [])
            {
                inferFromTypes(n, sourceType, target);
            }
        }
        else if ((target.flags & TypeFlags.TemplateLiteral) != 0)
        {
            inferToTemplateLiteralType(n, source, target.AsTemplateLiteralType());
        }
        else
        {
            source = getReducedType(source);
            if (isGenericMappedType(source) && isGenericMappedType(target))
            {
                invokeOnce(n, source, target, static (c, n, s, t) => c.inferFromGenericMappedTypes(n, s, t));
            }
            if (!((n.priority & InferencePriority.NoConstraints) != 0 && (source.flags & (TypeFlags.Intersection | TypeFlags.Instantiable)) != 0))
            {
                var apparentSource = getApparentType(source);
                // getApparentType can return _any_ type, since an indexed access or conditional may simplify to any other type.
                // If that occurs and it doesn't simplify to an object or intersection, we'll need to restart `inferFromTypes`
                // with the simplified source.
                if (apparentSource != source && (apparentSource.flags & (TypeFlags.Object | TypeFlags.Intersection)) == 0)
                {
                    inferFromTypes(n, apparentSource, target);
                    return;
                }
                source = apparentSource;
            }
            if ((source.flags & (TypeFlags.Object | TypeFlags.Intersection)) != 0)
            {
                invokeOnce(n, source, target, static (c, n, s, t) => c.inferFromObjectTypes(n, s, t));
            }
        }
    }

    internal void inferFromAliasTypeArguments(InferenceState n, Type source, Type target)
    {
        // Source and target are types originating in the same generic type alias declaration.
        // Simply infer from source type arguments to target type arguments, with defaults applied.
        var @params = typeAliasLinks.Get(source.alias.symbol).typeParameters;
        var minParams = getMinTypeArgumentCount(@params);
        var nodeIsInJsFile = AstUtil.IsInJSFile(source.alias.symbol.ValueDeclaration());
        var sourceTypes = fillMissingTypeArguments(source.alias.typeArguments, @params, minParams, nodeIsInJsFile);
        var targetTypes = fillMissingTypeArguments(target.alias.typeArguments, @params, minParams, nodeIsInJsFile);
        inferFromTypeArguments(n, sourceTypes, targetTypes, getAliasVariances(source.alias.symbol));
    }

    internal void inferFromReferenceTypeArguments(InferenceState n, Type source, Type target) =>
        inferFromTypeArguments(n, getTypeArguments(source), getTypeArguments(target), getVariances(source.AsTypeReference().target));

    internal void inferFromTypeArguments(InferenceState n, Type[] sourceTypes, Type[] targetTypes, VarianceFlags[] variances)
    {
        var count = Math.Min(len(sourceTypes), len(targetTypes));
        for (var i = 0; i < count; i++)
        {
            if (i < len(variances) && (variances[i] & VarianceFlags.VarianceMask) == VarianceFlags.Contravariant)
            {
                inferFromContravariantTypes(n, sourceTypes[i], targetTypes[i]);
            }
            else
            {
                inferFromTypes(n, sourceTypes[i], targetTypes[i]);
            }
        }
    }

    internal void inferWithPriority(InferenceState n, Type source, Type target, InferencePriority newPriority)
    {
        var savePriority = n.priority;
        n.priority |= newPriority;
        inferFromTypes(n, source, target);
        n.priority = savePriority;
    }

    internal void inferFromContravariantTypesWithPriority(InferenceState n, Type source, Type target, InferencePriority newPriority)
    {
        var savePriority = n.priority;
        n.priority |= newPriority;
        inferFromContravariantTypes(n, source, target);
        n.priority = savePriority;
    }

    internal void inferFromContravariantTypes(InferenceState n, Type source, Type target)
    {
        n.contravariant = !n.contravariant;
        inferFromTypes(n, source, target);
        n.contravariant = !n.contravariant;
    }

    internal void inferFromContravariantTypesIfStrictFunctionTypes(InferenceState n, Type source, Type target)
    {
        if (strictFunctionTypes || (n.priority & InferencePriority.AlwaysStrict) != 0)
        {
            inferFromContravariantTypes(n, source, target);
        }
        else
        {
            inferFromTypes(n, source, target);
        }
    }

    // Ensure an inference action is performed only once for the given source and target types.
    // This includes two things:
    // Avoiding inferring between the same pair of source and target types,
    // and avoiding circularly inferring between source and target types.
    // For an example of the last, consider if we are inferring between source type
    // `type Deep<T> = { next: Deep<Deep<T>> }` and target type `type Loop<U> = { next: Loop<U> }`.
    // We would then infer between the types of the `next` property: `Deep<Deep<T>>` = `{ next: Deep<Deep<Deep<T>>> }` and `Loop<U>` = `{ next: Loop<U> }`.
    // We will then infer again between the types of the `next` property:
    // `Deep<Deep<Deep<T>>>` and `Loop<U>`, and so on, such that we would be forever inferring
    // between instantiations of the same types `Deep` and `Loop`.
    // In particular, we would be inferring from increasingly deep instantiations of `Deep` to `Loop`,
    // such that we would go on inferring forever, even though we would never infer
    // between the same pair of types.
    internal void invokeOnce(InferenceState n, Type source, Type target, Action<Checker, InferenceState, Type, Type> action)
    {
        var key = new CacheHashKey(
            Hi: (ulong)(uint)n.priority << 2 | CoreUtil.IfElse(n.contravariant, 2UL, 0UL) | CoreUtil.IfElse(n.bivariant, 1UL, 0UL),
            Lo: (ulong)source.id << 32 | (ulong)target.id);
        var (status, ok) = n.visited.get(key);
        if (ok)
        {
            n.inferencePriority = (InferencePriority)Math.Min((int)n.inferencePriority, (int)status);
            return;
        }
        n.visited.set(key, InferencePriority.Circularity);
        var saveInferencePriority = n.inferencePriority;
        n.inferencePriority = InferencePriority.MaxValue;
        // We stop inferring and report a circularity if we encounter duplicate recursion identities on both
        // the source side and the target side.
        var saveExpandingFlags = n.expandingFlags;
        (n.sourceStack ??= new()).Add(source);
        (n.targetStack ??= new()).Add(target);
        // PERF: the stacks are Lists here; pass spans over them instead of copying to arrays.
        if (isDeeplyNestedType_span(source, CollectionsMarshal.AsSpan(n.sourceStack), 2))
        {
            n.expandingFlags |= ExpandingFlags.Source;
        }
        if (isDeeplyNestedType_span(target, CollectionsMarshal.AsSpan(n.targetStack), 2))
        {
            n.expandingFlags |= ExpandingFlags.Target;
        }
        if (n.expandingFlags != ExpandingFlags.Both)
        {
            action(this, n, source, target);
        }
        else
        {
            n.inferencePriority = InferencePriority.Circularity;
        }
        n.targetStack.RemoveAt(n.targetStack.Count - 1);
        n.sourceStack.RemoveAt(n.sourceStack.Count - 1);
        n.expandingFlags = saveExpandingFlags;
        n.visited.set(key, n.inferencePriority);
        n.inferencePriority = (InferencePriority)Math.Min((int)n.inferencePriority, (int)saveInferencePriority);
    }

    internal (Type[], Type[]) inferFromMatchingTypes(InferenceState n, Type[] sources, Type[] targets, Func<Checker, Type, Type, bool> matches, bool sort)
    {
        Type[] matchedSources = null;
        Type[] matchedTargets = null;
        foreach (var t in targets ?? [])
        {
            foreach (var s in sources ?? [])
            {
                if (matches(this, s, t))
                {
                    if (!sort)
                    {
                        inferFromTypes(n, s, t);
                    }
                    matchedSources = CoreUtil.AppendIfUnique(matchedSources, s);
                    matchedTargets = CoreUtil.AppendIfUnique(matchedTargets, t);
                }
            }
        }
        if (sort)
        {
            // Sort target types by decreasing depth of generic instantiations. Intuitively, a successful
            // inference from a type argument with deeper nesting is of higher quality because we've stripped
            // away more layers of type instantiations that otherwise might skew the results. For example,
            // when inferring from string[] | string[][] to T[] | T[][], the inference of string we make from
            // relating string[][] to T[][] is of higher quality than the inference of string[] we make relating
            // string[][] to T[].
            if (matchedTargets != null)
            {
                GoSort.SortFunc<Type>(matchedTargets, compareTypesAndDepth);
            }
            foreach (var t in matchedTargets ?? [])
            {
                foreach (var s in matchedSources ?? [])
                {
                    if (matches(this, s, t))
                    {
                        inferFromTypes(n, s, t);
                    }
                }
            }
        }
        if (len(matchedSources) != 0)
        {
            // State, not closures: a closure over these locals would be allocated on every call.
            sources = CoreUtil.Filter(sources, matchedSources, static (matchedSources, t) => !CoreUtil.Contains<Type>(matchedSources, t));
        }
        if (len(matchedTargets) != 0)
        {
            targets = CoreUtil.Filter(targets, matchedTargets, static (matchedTargets, t) => !CoreUtil.Contains<Type>(matchedTargets, t));
        }
        return (sources, targets);
    }
}

public static partial class CheckerUtil
{
    // Compare two types first by depth and then by the regular type ordering.
    internal static int compareTypesAndDepth(Type t1, Type t2)
    {
        var d1 = getTypeDepth(t1, 3);
        var d2 = getTypeDepth(t2, 3);
        if (d1 != d2)
        {
            return d2 - d1; // Largest depth sorts first
        }
        return CompareTypes(t1, t2);
    }

    // Return the depth of the given type up to the given maximum depth. For generic aliased types
    // and type references, the depth is one plus the largest type argument depth. For union and
    // intersection types, the depth is the largest constituent type depth. For all other types,
    // the depth is zero. The maximum depth limits infinite recursion of circular types.
    internal static int getTypeDepth(Type t, int maxDepth)
    {
        if (maxDepth != 0)
        {
            if (t.alias != null && len(t.alias.typeArguments) != 0)
            {
                return getTypeListDepth(t.alias.typeArguments, maxDepth - 1) + 1;
            }
            if ((t.objectFlags & ObjectFlags.Reference) != 0)
            {
                var typeArguments = t.checker.getTypeArguments(t);
                if (len(typeArguments) != 0)
                {
                    return getTypeListDepth(typeArguments, maxDepth - 1) + 1;
                }
            }
            if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
            {
                return getTypeListDepth(t.Types(), maxDepth);
            }
        }
        return 0;
    }

    internal static int getTypeListDepth(Type[] types, int maxDepth)
    {
        var depth = 0;
        foreach (var t in types ?? [])
        {
            depth = Math.Max(depth, getTypeDepth(t, maxDepth));
        }
        return depth;
    }
}

public sealed partial class Checker
{
    internal void inferToMultipleTypes(InferenceState n, Type source, Type[] targets, TypeFlags targetFlags)
    {
        var typeVariableCount = 0;
        if ((targetFlags & TypeFlags.Union) != 0)
        {
            Type nakedTypeVariable = null;
            Type[] sources;
            if ((source.flags & TypeFlags.Union) != 0)
            {
                sources = source.Types();
            }
            else
            {
                sources = [source];
            }
            var matched = new bool[sources.Length];
            var inferenceCircularity = false;
            // First infer to types that are not naked type variables. For each source type we
            // track whether inferences were made from that particular type to some target with
            // equal priority (i.e. of equal quality) to what we would infer for a naked type
            // parameter.
            foreach (var t in targets)
            {
                if (getInferenceInfoForType(n, t) != null)
                {
                    nakedTypeVariable = t;
                    typeVariableCount++;
                }
                else
                {
                    for (var i = 0; i < sources.Length; i++)
                    {
                        var saveInferencePriority = n.inferencePriority;
                        n.inferencePriority = InferencePriority.MaxValue;
                        inferFromTypes(n, sources[i], t);
                        if (n.inferencePriority == n.priority)
                        {
                            matched[i] = true;
                        }
                        inferenceCircularity = inferenceCircularity || n.inferencePriority == InferencePriority.Circularity;
                        n.inferencePriority = (InferencePriority)Math.Min((int)n.inferencePriority, (int)saveInferencePriority);
                    }
                }
            }
            if (typeVariableCount == 0)
            {
                // If every target is an intersection of types containing a single naked type variable,
                // make a lower priority inference to that type variable. This handles inferring from
                // 'A | B' to 'T & (X | Y)' where we want to infer 'A | B' for T.
                var intersectionTypeVariable = getSingleTypeVariableFromIntersectionTypes(n, targets);
                if (intersectionTypeVariable != null)
                {
                    inferWithPriority(n, source, intersectionTypeVariable, InferencePriority.NakedTypeVariable);
                }
                return;
            }
            // If the target has a single naked type variable and no inference circularities were
            // encountered above (meaning we explored the types fully), create a union of the source
            // types from which no inferences have been made so far and infer from that union to the
            // naked type variable.
            if (typeVariableCount == 1 && !inferenceCircularity)
            {
                List<Type> unmatched = null;
                for (var i = 0; i < sources.Length; i++)
                {
                    if (!matched[i])
                    {
                        (unmatched ??= new()).Add(sources[i]);
                    }
                }
                if (unmatched != null)
                {
                    inferFromTypes(n, getUnionType(unmatched.ToArray()), nakedTypeVariable);
                    return;
                }
            }
        }
        else
        {
            // We infer from types that are not naked type variables first so that inferences we
            // make from nested naked type variables and given slightly higher priority by virtue
            // of being first in the candidates array.
            foreach (var t in targets)
            {
                if (getInferenceInfoForType(n, t) != null)
                {
                    typeVariableCount++;
                }
                else
                {
                    inferFromTypes(n, source, t);
                }
            }
        }
        // Inferences directly to naked type variables are given lower priority as they are
        // less specific. For example, when inferring from Promise<string> to T | Promise<T>,
        // we want to infer string for T, not Promise<string> | string. For intersection types
        // we only infer to single naked type variables.
        if ((targetFlags & TypeFlags.Intersection) != 0 && typeVariableCount == 1 || (targetFlags & TypeFlags.Intersection) == 0 && typeVariableCount > 0)
        {
            foreach (var t in targets)
            {
                if (getInferenceInfoForType(n, t) != null)
                {
                    inferWithPriority(n, source, t, InferencePriority.NakedTypeVariable);
                }
            }
        }
    }
}

public static partial class CheckerUtil
{
    internal static Type getSingleTypeVariableFromIntersectionTypes(InferenceState n, Type[] types)
    {
        Type typeVariable = null;
        foreach (var t in types)
        {
            if ((t.flags & TypeFlags.Intersection) == 0)
            {
                return null;
            }
            var v = CoreUtil.Find(t.Types(), n, static (n, t) => getInferenceInfoForType(n, t) != null);
            if (v == null || typeVariable != null && v != typeVariable)
            {
                return null;
            }
            typeVariable = v;
        }
        return typeVariable;
    }
}

public sealed partial class Checker
{
    internal void inferToMultipleTypesWithPriority(InferenceState n, Type source, Type[] targets, TypeFlags targetFlags, InferencePriority newPriority)
    {
        var savePriority = n.priority;
        n.priority |= newPriority;
        inferToMultipleTypes(n, source, targets, targetFlags);
        n.priority = savePriority;
    }

    internal void inferToConditionalType(InferenceState n, Type source, Type target)
    {
        if ((source.flags & TypeFlags.Conditional) != 0)
        {
            var nonDistributed = getNonDistributedConditionalType(source);
            inferFromTypes(n, nonDistributed.AsConditionalType().checkType, target.AsConditionalType().checkType);
            inferFromTypes(n, nonDistributed.AsConditionalType().extendsType, target.AsConditionalType().extendsType);
            inferFromTypes(n, getTrueTypeFromConditionalType(nonDistributed), getTrueTypeFromConditionalType(target));
            inferFromTypes(n, getFalseTypeFromConditionalType(nonDistributed), getFalseTypeFromConditionalType(target));
        }
        else
        {
            Type[] targetTypes = [getTrueTypeFromConditionalType(target), getFalseTypeFromConditionalType(target)];
            inferToMultipleTypesWithPriority(n, source, targetTypes, target.flags, CoreUtil.IfElse(n.contravariant, InferencePriority.ContravariantConditional, InferencePriority.None));
        }
    }
}

public sealed partial class Checker
{
    internal void inferToTemplateLiteralType(InferenceState n, Type source, TemplateLiteralType target)
    {
        var matches = inferTypesFromTemplateLiteralType(source, target, compareTypesAssignable);
        var types = target.types;
        // When the target template literal contains only placeholders (meaning that inference is intended to extract
        // single characters and remainder strings) and inference fails to produce matches, we want to infer 'never' for
        // each placeholder such that instantiation with the inferred value(s) produces 'never', a type for which an
        // assignment check will fail. If we make no inferences, we'll likely end up with the constraint 'string' which,
        // upon instantiation, would collapse all the placeholders to just 'string', and an assignment check might
        // succeed. That would be a pointless and confusing outcome.
        if (len(matches) != 0 || CoreUtil.Every<string>(target.texts, s => s == ""))
        {
            for (var i = 0; i < types.Length; i++)
            {
                var targetType = types[i];
                Type sourceType;
                if (len(matches) != 0)
                {
                    sourceType = matches[i];
                }
                else
                {
                    sourceType = neverType;
                }
                // If we are inferring from a string literal type to a type variable whose constraint includes one of the
                // allowed template literal placeholder types, infer from a literal type corresponding to the constraint.
                if ((sourceType.flags & TypeFlags.StringLiteral) != 0 && (targetType.flags & TypeFlags.TypeVariable) != 0)
                {
                    var inferenceContext = getInferenceInfoForType(n, targetType);
                    if (inferenceContext != null)
                    {
                        var constraint = getBaseConstraintOfType(inferenceContext.typeParameter);
                        if (constraint != null && !IsTypeAny(constraint))
                        {
                            var allTypeFlags = TypeFlags.None;
                            foreach (var t in constraint.Distributed() ?? [])
                            {
                                allTypeFlags |= t.flags;
                            }
                            // If the constraint contains `string`, we don't need to look for a more preferred type
                            if ((allTypeFlags & TypeFlags.String) == 0)
                            {
                                var str = getStringLiteralValue(sourceType);
                                // If the type contains `number` or a number literal and the string isn't a valid number, exclude numbers
                                if ((allTypeFlags & TypeFlags.NumberLike) != 0 && !isValidNumberString(str, true /*roundTripOnly*/))
                                {
                                    allTypeFlags &= ~TypeFlags.NumberLike;
                                }
                                // If the type contains `bigint` or a bigint literal and the string isn't a valid bigint, exclude bigints
                                if ((allTypeFlags & TypeFlags.BigIntLike) != 0 && !isValidBigIntString(str, true /*roundTripOnly*/))
                                {
                                    allTypeFlags &= ~TypeFlags.BigIntLike;
                                }
                                var source2 = sourceType;
                                Type choose(Type left, Type right)
                                {
                                    if ((right.flags & allTypeFlags) == 0)
                                    {
                                        return left;
                                    }
                                    if ((left.flags & TypeFlags.String) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.String) != 0)
                                    {
                                        return source2;
                                    }
                                    if ((left.flags & TypeFlags.TemplateLiteral) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.TemplateLiteral) != 0 && isTypeMatchedByTemplateLiteralType(source2, right.AsTemplateLiteralType(), compareTypesAssignable))
                                    {
                                        return source2;
                                    }
                                    if ((left.flags & TypeFlags.StringMapping) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.StringMapping) != 0 && str == applyStringMapping(right.symbol, str))
                                    {
                                        return source2;
                                    }
                                    if ((left.flags & TypeFlags.StringLiteral) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.StringLiteral) != 0 && getStringLiteralValue(right) == str)
                                    {
                                        return right;
                                    }
                                    if ((left.flags & TypeFlags.Number) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.Number) != 0)
                                    {
                                        return getNumberLiteralType(JsNumUtil.FromString(str));
                                    }
                                    if ((left.flags & TypeFlags.Enum) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.Enum) != 0)
                                    {
                                        return getNumberLiteralType(JsNumUtil.FromString(str));
                                    }
                                    if ((left.flags & TypeFlags.NumberLiteral) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.NumberLiteral) != 0 && getNumberLiteralValue(right) == JsNumUtil.FromString(str))
                                    {
                                        return right;
                                    }
                                    if ((left.flags & TypeFlags.BigInt) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.BigInt) != 0)
                                    {
                                        return parseBigIntLiteralType(str);
                                    }
                                    if ((left.flags & TypeFlags.BigIntLiteral) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.BigIntLiteral) != 0 && pseudoBigIntToString(getBigIntLiteralValue(right)) == str)
                                    {
                                        return right;
                                    }
                                    if ((left.flags & TypeFlags.Boolean) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.Boolean) != 0)
                                    {
                                        if (str == "true")
                                        {
                                            return trueType;
                                        }
                                        if (str == "false")
                                        {
                                            return falseType;
                                        }
                                        return booleanType;
                                    }
                                    if ((left.flags & TypeFlags.BooleanLiteral) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.BooleanLiteral) != 0 && CoreUtil.IfElse(getBooleanLiteralValue(right), "true", "false") == str)
                                    {
                                        return right;
                                    }
                                    if ((left.flags & TypeFlags.Undefined) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.Undefined) != 0 && right.AsIntrinsicType().intrinsicName == str)
                                    {
                                        return right;
                                    }
                                    if ((left.flags & TypeFlags.Null) != 0)
                                    {
                                        return left;
                                    }
                                    if ((right.flags & TypeFlags.Null) != 0 && right.AsIntrinsicType().intrinsicName == str)
                                    {
                                        return right;
                                    }
                                    return left;
                                }
                                var matchingType = neverType;
                                foreach (var t in constraint.Distributed() ?? [])
                                {
                                    matchingType = choose(matchingType, t);
                                }
                                if ((matchingType.flags & TypeFlags.Never) == 0)
                                {
                                    inferFromTypes(n, matchingType, targetType);
                                    continue;
                                }
                            }
                        }
                    }
                }
                inferFromTypes(n, sourceType, targetType);
            }
        }
    }

    internal void inferFromGenericMappedTypes(InferenceState n, Type source, Type target)
    {
        // The source and target types are generic types { [P in S]: X } and { [P in T]: Y }, so we infer
        // from S to T and from X to Y.
        inferFromTypes(n, getConstraintTypeFromMappedType(source), getConstraintTypeFromMappedType(target));
        inferFromTypes(n, getTemplateTypeFromMappedType(source), getTemplateTypeFromMappedType(target));
        var sourceNameType = getNameTypeFromMappedType(source);
        var targetNameType = getNameTypeFromMappedType(target);
        if (sourceNameType != null && targetNameType != null)
        {
            inferFromTypes(n, sourceNameType, targetNameType);
        }
    }

    internal void inferFromObjectTypes(InferenceState n, Type source, Type target)
    {
        if ((source.objectFlags & ObjectFlags.Reference) != 0 && (target.objectFlags & ObjectFlags.Reference) != 0 && (source.Target() == target.Target() || isArrayType(source) && isArrayType(target)))
        {
            // If source and target are references to the same generic type, infer from type arguments
            inferFromReferenceTypeArguments(n, source, target);
            return;
        }
        if (isGenericMappedType(source) && isGenericMappedType(target))
        {
            inferFromGenericMappedTypes(n, source, target);
        }
        if ((target.objectFlags & ObjectFlags.Mapped) != 0 && target.AsMappedType().declaration.NameType == null)
        {
            var constraintType = getConstraintTypeFromMappedType(target);
            if (inferToMappedType(n, source, target, constraintType))
            {
                return;
            }
        }
        // Infer from the members of source and target only if the two types are possibly related
        if (typesDefinitelyUnrelated(source, target))
        {
            return;
        }
        if (isArrayOrTupleType(source))
        {
            if (isTupleType(target))
            {
                var sourceArity = getTypeReferenceArity(source);
                var targetArity = getTypeReferenceArity(target);
                var elementTypes = getTypeArguments(target);
                var elementInfos = target.TargetTupleType().elementInfos;
                // When source and target are tuple types with the same structure (fixed, variadic, and rest are matched
                // to the same kind in each position), simply infer between the element types.
                if (isTupleType(source) && isTupleTypeStructureMatching(source, target))
                {
                    for (var i = 0; i < targetArity; i++)
                    {
                        inferFromTypes(n, getTypeArguments(source)[i], elementTypes[i]);
                    }
                    return;
                }
                var startLength = 0;
                var endLength = 0;
                if (isTupleType(source))
                {
                    startLength = Math.Min(source.TargetTupleType().fixedLength, target.TargetTupleType().fixedLength);
                    if ((target.TargetTupleType().combinedFlags & ElementFlags.Variable) != 0)
                    {
                        endLength = Math.Min(getEndElementCount(source.TargetTupleType(), ElementFlags.Fixed), getEndElementCount(target.TargetTupleType(), ElementFlags.Fixed));
                    }
                }
                // Infer between starting fixed elements.
                for (var i = 0; i < startLength; i++)
                {
                    inferFromTypes(n, getTypeArguments(source)[i], elementTypes[i]);
                }
                if (!isTupleType(source) || sourceArity - startLength - endLength == 1 && (source.TargetTupleType().elementInfos[startLength].flags & ElementFlags.Rest) != 0)
                {
                    // Single rest element remains in source, infer from that to every element in target
                    var restType = getTypeArguments(source)[startLength];
                    for (var i = startLength; i < targetArity - endLength; i++)
                    {
                        var t = restType;
                        if ((elementInfos[i].flags & ElementFlags.Variadic) != 0)
                        {
                            t = createArrayType(t);
                        }
                        inferFromTypes(n, t, elementTypes[i]);
                    }
                }
                else
                {
                    var middleLength = targetArity - startLength - endLength;
                    if (middleLength == 2)
                    {
                        if ((elementInfos[startLength].flags & elementInfos[startLength + 1].flags & ElementFlags.Variadic) != 0)
                        {
                            // Middle of target is [...T, ...U] and source is tuple type
                            var targetInfo = getInferenceInfoForType(n, elementTypes[startLength]);
                            if (targetInfo != null && targetInfo.impliedArity >= 0)
                            {
                                // Infer slices from source based on implied arity of T.
                                inferFromTypes(n, sliceTupleType(source, startLength, endLength + sourceArity - targetInfo.impliedArity), elementTypes[startLength]);
                                inferFromTypes(n, sliceTupleType(source, startLength + targetInfo.impliedArity, endLength), elementTypes[startLength + 1]);
                            }
                        }
                        else if ((elementInfos[startLength].flags & ElementFlags.Variadic) != 0 && (elementInfos[startLength + 1].flags & ElementFlags.Rest) != 0)
                        {
                            // Middle of target is [...T, ...rest] and source is tuple type
                            // if T is constrained by a fixed-size tuple we might be able to use its arity to infer T
                            var info = getInferenceInfoForType(n, elementTypes[startLength]);
                            if (info != null)
                            {
                                var constraint = getBaseConstraintOfType(info.typeParameter);
                                if (constraint != null && isTupleType(constraint) && (constraint.TargetTupleType().combinedFlags & ElementFlags.Variable) == 0)
                                {
                                    var impliedArity = constraint.TargetTupleType().fixedLength;
                                    inferFromTypes(n, sliceTupleType(source, startLength, sourceArity - (startLength + impliedArity)), elementTypes[startLength]);
                                    var restType = getElementTypeOfSliceOfTupleType(source, startLength + impliedArity, endLength, false, false);
                                    if (restType != null)
                                    {
                                        inferFromTypes(n, restType, elementTypes[startLength + 1]);
                                    }
                                }
                            }
                        }
                        else if ((elementInfos[startLength].flags & ElementFlags.Rest) != 0 && (elementInfos[startLength + 1].flags & ElementFlags.Variadic) != 0)
                        {
                            // Middle of target is [...rest, ...T] and source is tuple type
                            // if T is constrained by a fixed-size tuple we might be able to use its arity to infer T
                            var info = getInferenceInfoForType(n, elementTypes[startLength + 1]);
                            if (info != null)
                            {
                                var constraint = getBaseConstraintOfType(info.typeParameter);
                                if (constraint != null && isTupleType(constraint) && (constraint.TargetTupleType().combinedFlags & ElementFlags.Variable) == 0)
                                {
                                    var impliedArity = constraint.TargetTupleType().fixedLength;
                                    var endIndex = sourceArity - getEndElementCount(target.TargetTupleType(), ElementFlags.Fixed);
                                    var startIndex = endIndex - impliedArity;
                                    if (startIndex >= startLength)
                                    {
                                        var trailingSlice = createTupleTypeEx(getTypeArguments(source).AsSpan(startIndex, endIndex - startIndex).ToArray(), source.TargetTupleType().elementInfos.AsSpan(startIndex, endIndex - startIndex).ToArray(), false /*readonly*/);
                                        var restType = getElementTypeOfSliceOfTupleType(source, startLength, endLength + impliedArity, false, false);
                                        if (restType != null)
                                        {
                                            inferFromTypes(n, restType, elementTypes[startLength]);
                                        }
                                        inferFromTypes(n, trailingSlice, elementTypes[startLength + 1]);
                                    }
                                }
                            }
                        }
                    }
                    else if (middleLength == 1 && (elementInfos[startLength].flags & ElementFlags.Variadic) != 0)
                    {
                        // Middle of target is exactly one variadic element. Infer the slice between the fixed parts in the source.
                        // If target ends in optional element(s), make a lower priority a speculative inference.
                        var priority = CoreUtil.IfElse((elementInfos[targetArity - 1].flags & ElementFlags.Optional) != 0, InferencePriority.SpeculativeTuple, InferencePriority.None);
                        var sourceSlice = sliceTupleType(source, startLength, endLength);
                        inferWithPriority(n, sourceSlice, elementTypes[startLength], priority);
                    }
                    else if (middleLength == 1 && (elementInfos[startLength].flags & ElementFlags.Rest) != 0)
                    {
                        // Middle of target is exactly one rest element. If middle of source is not empty, infer union of middle element types.
                        var restType = getElementTypeOfSliceOfTupleType(source, startLength, endLength, false, false);
                        if (restType != null)
                        {
                            inferFromTypes(n, restType, elementTypes[startLength]);
                        }
                    }
                }
                // Infer between ending fixed elements
                for (var i = 0; i < endLength; i++)
                {
                    inferFromTypes(n, getTypeArguments(source)[sourceArity - i - 1], elementTypes[targetArity - i - 1]);
                }
                return;
            }
            if (isArrayType(target))
            {
                inferFromIndexTypes(n, source, target);
                return;
            }
        }
        inferFromProperties(n, source, target);
        inferFromSignatures(n, source, target, SignatureKind.Call);
        inferFromSignatures(n, source, target, SignatureKind.Construct);
        inferFromIndexTypes(n, source, target);
    }

    internal void inferFromProperties(InferenceState n, Type source, Type target)
    {
        var properties = getPropertiesOfObjectType(target);
        foreach (var targetProp in properties ?? [])
        {
            var sourceProp = getPropertyOfType(source, targetProp.Name());
            if (sourceProp != null && !CoreUtil.Some(sourceProp.Declarations(), this, static (c, d) => c.isSkipDirectInferenceNode(d)))
            {
                inferFromTypes(n, removeMissingType(getTypeOfSymbol(sourceProp), (sourceProp.Flags() & SymbolFlags.Optional) != 0), removeMissingType(getTypeOfSymbol(targetProp), (targetProp.Flags() & SymbolFlags.Optional) != 0));
            }
        }
    }

    internal void inferFromSignatures(InferenceState n, Type source, Type target, SignatureKind kind)
    {
        var sourceSignatures = getSignaturesOfType(source, kind);
        var sourceLen = len(sourceSignatures);
        if (sourceLen > 0)
        {
            // We match source and target signatures from the bottom up, and if the source has fewer signatures
            // than the target, we infer from the first source signature to the excess target signatures.
            var targetSignatures = getSignaturesOfType(target, kind);
            var targetLen = len(targetSignatures);
            for (var i = 0; i < targetLen; i++)
            {
                var sourceIndex = Math.Max(sourceLen - targetLen + i, 0);
                inferFromSignature(n, getBaseSignature(sourceSignatures[sourceIndex]), getErasedSignature(targetSignatures[i]));
            }
        }
    }

    internal void inferFromSignature(InferenceState n, Signature source, Signature target)
    {
        if ((source.flags & SignatureFlags.IsNonInferrable) == 0)
        {
            var saveBivariant = n.bivariant;
            var kind = Kind.Unknown;
            if (target.declaration != null)
            {
                kind = target.declaration.Kind;
            }
            // Once we descend into a bivariant signature we remain bivariant for all nested inferences
            n.bivariant = n.bivariant || kind == Kind.MethodDeclaration || kind == Kind.MethodSignature || kind == Kind.Constructor;
            applyToParameterTypes(source, target, (c: this, n), static (st, s, t) => st.c.inferFromContravariantTypesIfStrictFunctionTypes(st.n, s, t));
            n.bivariant = saveBivariant;
        }
        applyToReturnTypes(source, target, (c: this, n), static (st, s, t) => st.c.inferFromTypes(st.n, s, t));
    }
}

public sealed partial class Checker
{
    internal void applyToParameterTypes(Signature source, Signature target, Action<Type, Type> callback) =>
        applyToParameterTypes(source, target, callback, static (callback, s, t) => callback(s, t));

    internal void applyToReturnTypes(Signature source, Signature target, Action<Type, Type> callback) =>
        applyToReturnTypes(source, target, callback, static (callback, s, t) => callback(s, t));

    // The <TState> overloads take what the Go closure captures as explicit state, so hot callers can pass a static
    // lambda instead of allocating a closure and a delegate per call.
    internal void applyToParameterTypes<TState>(Signature source, Signature target, TState state, Action<TState, Type, Type> callback)
    {
        var sourceCount = getParameterCount(source);
        var targetCount = getParameterCount(target);
        var sourceRestType = getEffectiveRestType(source);
        var targetRestType = getEffectiveRestType(target);
        var targetNonRestCount = targetCount;
        if (targetRestType != null)
        {
            targetNonRestCount--;
        }
        var paramCount = targetNonRestCount;
        if (sourceRestType == null)
        {
            paramCount = Math.Min(sourceCount, targetNonRestCount);
        }
        var sourceThisType = getThisTypeOfSignature(source);
        if (sourceThisType != null)
        {
            var targetThisType = getThisTypeOfSignature(target);
            if (targetThisType != null)
            {
                callback(state, sourceThisType, targetThisType);
            }
        }
        for (var i = 0; i < paramCount; i++)
        {
            callback(state, getTypeAtPosition(source, i), getTypeAtPosition(target, i));
        }
        if (targetRestType != null)
        {
            callback(state, getRestTypeAtPosition(source, paramCount, isConstTypeVariable(targetRestType, 0) && !someType(targetRestType, this, static (c, t) => c.isMutableArrayLikeType(t)) /*readonly*/), targetRestType);
        }
    }

    internal void applyToReturnTypes<TState>(Signature source, Signature target, TState state, Action<TState, Type, Type> callback)
    {
        var targetTypePredicate = getTypePredicateOfSignature(target);
        if (targetTypePredicate != null)
        {
            var sourceTypePredicate = getTypePredicateOfSignature(source);
            if (sourceTypePredicate != null && typePredicateKindsMatch(sourceTypePredicate, targetTypePredicate) && sourceTypePredicate.t != null && targetTypePredicate.t != null)
            {
                callback(state, sourceTypePredicate.t, targetTypePredicate.t);
                return;
            }
        }
        var targetReturnType = getReturnTypeOfSignature(target);
        if (couldContainTypeVariables(targetReturnType))
        {
            callback(state, getReturnTypeOfSignature(source), targetReturnType);
        }
    }

    internal void inferFromIndexTypes(InferenceState n, Type source, Type target)
    {
        // Inferences across mapped type index signatures are pretty much the same a inferences to homomorphic variables
        var priority = InferencePriority.None;
        if ((source.objectFlags & target.objectFlags & ObjectFlags.Mapped) != 0)
        {
            priority = InferencePriority.HomomorphicMappedType;
        }
        var indexInfos = getIndexInfosOfType(target);
        if (isObjectTypeWithInferableIndex(source))
        {
            foreach (var targetInfo in indexInfos ?? [])
            {
                List<Type> propTypes = null;
                foreach (var prop in getPropertiesOfType(source) ?? [])
                {
                    if (isApplicableIndexType(getLiteralTypeFromProperty(prop, TypeFlags.StringOrNumberLiteralOrUnique, false), targetInfo.keyType))
                    {
                        var propType = getTypeOfSymbol(prop);
                        if ((prop.Flags() & SymbolFlags.Optional) != 0)
                        {
                            propType = removeMissingOrUndefinedType(propType);
                        }
                        (propTypes ??= new()).Add(propType);
                    }
                }
                foreach (var info in getIndexInfosOfType(source) ?? [])
                {
                    if (isApplicableIndexType(info.keyType, targetInfo.keyType))
                    {
                        (propTypes ??= new()).Add(info.valueType);
                    }
                }
                if (propTypes != null)
                {
                    inferWithPriority(n, getUnionType(propTypes.ToArray()), targetInfo.valueType, priority);
                }
            }
        }
        foreach (var targetInfo in indexInfos ?? [])
        {
            var sourceInfo = getApplicableIndexInfo(source, targetInfo.keyType);
            if (sourceInfo != null)
            {
                inferWithPriority(n, sourceInfo.valueType, targetInfo.valueType, priority);
            }
        }
    }

    internal bool inferToMappedType(InferenceState n, Type source, Type target, Type constraintType)
    {
        if ((constraintType.flags & TypeFlags.Union) != 0 || (constraintType.flags & TypeFlags.Intersection) != 0)
        {
            var result = false;
            foreach (var t in constraintType.Types() ?? [])
            {
                // Go: core.OrElse(c.inferToMappedType(...), result), which always evaluates the call
                var inferred = inferToMappedType(n, source, target, t);
                result = inferred || result;
            }
            return result;
        }
        if ((constraintType.flags & TypeFlags.Index) != 0)
        {
            // We're inferring from some source type S to a homomorphic mapped type { [P in keyof T]: X },
            // where T is a type variable. Use inferTypeForHomomorphicMappedType to infer a suitable source
            // type and then make a secondary inference from that type to T. We make a secondary inference
            // such that direct inferences to T get priority over inferences to Partial<T>, for example.
            var inference = getInferenceInfoForType(n, constraintType.AsIndexType().target);
            if (inference != null && !inference.isFixed && !isFromInferenceBlockedSource(source))
            {
                var inferredType = inferTypeForHomomorphicMappedType(source, target, constraintType);
                if (inferredType != null)
                {
                    // We assign a lower priority to inferences made from types containing non-inferrable
                    // types because we may only have a partial result (i.e. we may have failed to make
                    // reverse inferences for some properties).
                    inferWithPriority(n, inferredType, inference.typeParameter, CoreUtil.IfElse((source.objectFlags & ObjectFlags.NonInferrableType) != 0, InferencePriority.PartialHomomorphicMappedType, InferencePriority.HomomorphicMappedType));
                }
            }
            return true;
        }
        if ((constraintType.flags & TypeFlags.TypeParameter) != 0)
        {
            // We're inferring from some source type S to a mapped type { [P in K]: X }, where K is a type
            // parameter. First infer from 'keyof S' to K.
            inferWithPriority(n, getIndexTypeEx(source, CoreUtil.IfElse(patternForType.GetValueOrDefault(source) != null, IndexFlags.NoIndexSignatures, IndexFlags.None)), constraintType, InferencePriority.MappedTypeConstraint);
            // If K is constrained to a type C, also infer to C. Thus, for a mapped type { [P in K]: X },
            // where K extends keyof T, we make the same inferences as for a homomorphic mapped type
            // { [P in keyof T]: X }. This enables us to make meaningful inferences when the target is a
            // Pick<T, K>.
            var extendedConstraint = getConstraintOfType(constraintType);
            if (extendedConstraint != null && inferToMappedType(n, source, target, extendedConstraint))
            {
                return true;
            }
            // If no inferences can be made to K's constraint, infer from a union of the property types
            // in the source to the template type X.
            var propTypes = CoreUtil.Map<Symbol, Type>(getPropertiesOfType(source), getTypeOfSymbol);
            var indexTypes = CoreUtil.Map<IndexInfo, Type>(getIndexInfosOfType(source), info =>
            {
                if (info != enumNumberIndexInfo)
                {
                    return info.valueType;
                }
                return neverType;
            });
            inferFromTypes(n, getUnionType(CoreUtil.Concatenate(propTypes, indexTypes)), getTemplateTypeFromMappedType(target));
            return true;
        }
        return false;
    }

    // Infer a suitable input type for a homomorphic mapped type { [P in keyof T]: X }. We construct
    // an object type with the same set of properties as the source type, where the type of each
    // property is computed by inferring from the source property type to X for the type
    // variable T[P] (i.e. we treat the type T[P] as the type variable we're inferring for).
    internal Type inferTypeForHomomorphicMappedType(Type source, Type target, Type constraint)
    {
        var key = new ReverseMappedTypeKey { sourceId = source.id, targetId = target.id, constraintId = constraint.id };
        var cached = reverseHomomorphicMappedCache.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var t = createReverseMappedType(source, target, constraint);
        reverseHomomorphicMappedCache[key] = t;
        return t;
    }

    internal Type createReverseMappedType(Type source, Type target, Type constraint)
    {
        // We consider a source type reverse mappable if it has a string index signature or if
        // it has one or more properties and is of a partially inferable type.
        if (!(getIndexInfoOfType(source, stringType) != null || len(getPropertiesOfType(source)) != 0 && isPartiallyInferableType(source)))
        {
            return null;
        }
        // For arrays and tuples we infer new arrays and tuples where the reverse mapping has been
        // applied to the element type(s).
        if (isArrayType(source))
        {
            var elementType = inferReverseMappedType(getTypeArguments(source)[0], target, constraint);
            if (elementType == null)
            {
                return null;
            }
            return createArrayTypeEx(elementType, isReadonlyArrayType(source));
        }
        if (isTupleType(source))
        {
            var elementTypes = CoreUtil.Map<Type, Type>(getElementTypes(source), t => inferReverseMappedType(t, target, constraint));
            if (!CoreUtil.Every<Type>(elementTypes, t => t != null))
            {
                return null;
            }
            var elementInfos = source.TargetTupleType().elementInfos;
            if ((getMappedTypeModifiers(target) & MappedTypeModifiers.IncludeOptional) != 0)
            {
                elementInfos = CoreUtil.SameMap(elementInfos, info =>
                {
                    if ((info.flags & ElementFlags.Optional) != 0)
                    {
                        return new TupleElementInfo { flags = ElementFlags.Required, labeledDeclaration = info.labeledDeclaration };
                    }
                    return info;
                });
            }
            return createTupleTypeEx(elementTypes, elementInfos, source.TargetTupleType().@readonly);
        }
        // For all other object types we infer a new object type where the reverse mapping has been
        // applied to the type of each property.
        var reversed = newObjectType(ObjectFlags.ReverseMapped | ObjectFlags.Anonymous, null /*symbol*/);
        reversed.AsReverseMappedType().source = source;
        reversed.AsReverseMappedType().mappedType = target;
        reversed.AsReverseMappedType().constraintType = constraint;
        return reversed;
    }

    // We consider a type to be partially inferable if it isn't marked non-inferable or if it is
    // an object literal type with at least one property of an inferable type. For example, an object
    // literal { a: 123, b: x => true } is marked non-inferable because it contains a context sensitive
    // arrow function, but is considered partially inferable because property 'a' has an inferable type.
    internal bool isPartiallyInferableType(Type t) =>
        (t.objectFlags & ObjectFlags.NonInferrableType) == 0 || isObjectLiteralType(t) && CoreUtil.Some<Symbol>(getPropertiesOfType(t), prop =>
            isPartiallyInferableType(getTypeOfSymbol(prop))) || isTupleType(t) && CoreUtil.Some<Type>(getElementTypes(t), isPartiallyInferableType);

    internal Type inferReverseMappedType(Type source, Type target, Type constraint)
    {
        var key = new ReverseMappedTypeKey { sourceId = source.id, targetId = target.id, constraintId = constraint.id };
        if (reverseMappedCache.TryGetValue(key, out var cached))
        {
            return CoreUtil.OrElse(cached, unknownType);
        }
        (reverseMappedSourceStack ??= new()).Add(source);
        (reverseMappedTargetStack ??= new()).Add(target);
        var saveExpandingFlags = reverseExpandingFlags;
        // PERF: the stacks are Lists here; pass spans over them instead of copying to arrays.
        if (isDeeplyNestedType_span(source, CollectionsMarshal.AsSpan(reverseMappedSourceStack), 2))
        {
            reverseExpandingFlags |= ExpandingFlags.Source;
        }
        if (isDeeplyNestedType_span(target, CollectionsMarshal.AsSpan(reverseMappedTargetStack), 2))
        {
            reverseExpandingFlags |= ExpandingFlags.Target;
        }
        Type t = null;
        if (reverseExpandingFlags != ExpandingFlags.Both)
        {
            t = inferReverseMappedTypeWorker(source, target, constraint);
        }
        reverseMappedSourceStack.RemoveAt(reverseMappedSourceStack.Count - 1);
        reverseMappedTargetStack.RemoveAt(reverseMappedTargetStack.Count - 1);
        reverseExpandingFlags = saveExpandingFlags;
        reverseMappedCache[key] = t;
        return t;
    }

    internal Type inferReverseMappedTypeWorker(Type source, Type target, Type constraint)
    {
        var typeParameter = getIndexedAccessType(constraint.AsIndexType().target, getTypeParameterFromMappedType(target));
        var templateType = getTemplateTypeFromMappedType(target);
        var inference = newInferenceInfo(typeParameter);
        inferTypes([inference], source, templateType, InferencePriority.None, false);
        return getWidenedType(CoreUtil.OrElse(getTypeFromInference(inference), unknownType));
    }

    internal void resolveReverseMappedTypeMembers(Type t)
    {
        var r = t.AsReverseMappedType();
        var indexInfo = getIndexInfoOfType(r.source, stringType);
        var modifiers = getMappedTypeModifiers(r.mappedType);
        var readonlyMask = (modifiers & MappedTypeModifiers.IncludeReadonly) == 0;
        var optionalMask = CoreUtil.IfElse((modifiers & MappedTypeModifiers.IncludeOptional) != 0, SymbolFlags.None, SymbolFlags.Optional);
        IndexInfo[] indexInfos = null;
        if (indexInfo != null)
        {
            indexInfos = [newIndexInfo(stringType, CoreUtil.OrElse(inferReverseMappedType(indexInfo.valueType, r.mappedType, r.constraintType), unknownType), readonlyMask && indexInfo.isReadonly, null, null)];
        }
        var members = AstUtil.NewSymbolTable();
        var limitedConstraint = getLimitedConstraint(t);
        foreach (var prop in getPropertiesOfType(r.source) ?? [])
        {
            // Private and protected properties are never produced by keyof, so they have no counterpart in a
            // reverse mapped type. Copying them would surface them as public properties of the inferred type.
            if ((getDeclarationModifierFlagsFromSymbol(prop) & ModifierFlags.NonPublicAccessibilityModifier) != 0)
            {
                continue;
            }
            // In case of a reverse mapped type with an intersection constraint, if we were able to
            // extract the filtering type literals we skip those properties that are not assignable to them,
            // because the extra properties wouldn't get through the application of the mapped type anyway
            if (limitedConstraint != null)
            {
                var propertyNameType = getLiteralTypeFromProperty(prop, TypeFlags.StringOrNumberLiteralOrUnique, false);
                if (!isTypeAssignableTo(propertyNameType, limitedConstraint))
                {
                    continue;
                }
            }
            var checkFlags = CheckFlags.ReverseMapped | CoreUtil.IfElse(readonlyMask && isReadonlySymbol(prop), CheckFlags.Readonly, (CheckFlags)0);
            var inferredProp = newSymbolEx(SymbolFlags.Property | prop.Flags() & optionalMask, prop.Name(), checkFlags);
            inferredProp.SetDeclarations(prop.Declarations());
            valueSymbolLinks.Get(inferredProp).setNameType(this, valueSymbolLinks.Get(prop).getNameType());
            ref var links = ref ReverseMappedSymbolLinks.Get(inferredProp);
            links.propertyType = getTypeOfSymbol(prop);
            var constraintTarget = r.constraintType.AsIndexType().target;
            if ((constraintTarget.flags & TypeFlags.IndexedAccess) != 0 && (constraintTarget.AsIndexedAccessType().objectType.flags & TypeFlags.TypeParameter) != 0 && (constraintTarget.AsIndexedAccessType().indexType.flags & TypeFlags.TypeParameter) != 0)
            {
                // A reverse mapping of `{[K in keyof T[K_1]]: T[K_1]}` is the same as that of `{[K in keyof T]: T}`, since all we care about is
                // inferring to the "type parameter" (or indexed access) shared by the constraint and template. So, to reduce the number of
                // type identities produced, we simplify such indexed access occurrences
                var newTypeParam = constraintTarget.AsIndexedAccessType().objectType;
                var newMappedType = replaceIndexedAccess(r.mappedType, constraintTarget, newTypeParam);
                links.mappedType = newMappedType;
                links.constraintType = getIndexType(newTypeParam);
            }
            else
            {
                links.mappedType = r.mappedType;
                links.constraintType = r.constraintType;
            }
            members.Set(prop.Name(), inferredProp);
        }
        setStructuredTypeMembers(t, members, null, null, indexInfos);
    }

    internal Type getTypeOfReverseMappedSymbol(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            ref var reverseLinks = ref ReverseMappedSymbolLinks.Get(symbol);
            links.resolvedType = CoreUtil.OrElse(inferReverseMappedType(reverseLinks.propertyType, reverseLinks.mappedType, reverseLinks.constraintType), unknownType);
        }
        return links.resolvedType;
    }

    // If the original mapped type had an intersection constraint we extract its components,
    // and we make an attempt to do so even if the intersection has been reduced to a union.
    // This entire process allows us to possibly retrieve the filtering type literals.
    // e.g. { [K in keyof U & ("a" | "b") ] } -> "a" | "b"
    internal Type getLimitedConstraint(Type t)
    {
        var constraint = getConstraintTypeFromMappedType(t.AsReverseMappedType().mappedType);
        if (!((constraint.flags & TypeFlags.Union) != 0 || (constraint.flags & TypeFlags.Intersection) != 0))
        {
            return null;
        }
        var origin = constraint;
        if ((constraint.flags & TypeFlags.Union) != 0)
        {
            origin = constraint.AsUnionType().origin;
        }
        if (origin == null || (origin.flags & TypeFlags.Intersection) == 0)
        {
            return null;
        }
        var constraintType = t.AsReverseMappedType().constraintType;
        var limitedConstraint = getIntersectionType(CoreUtil.Filter(origin.Types(), t => t != constraintType));
        if (limitedConstraint != neverType)
        {
            return limitedConstraint;
        }
        return null;
    }

    internal Type replaceIndexedAccess(Type instantiable, Type t, Type replacement) =>
        // map type.indexType to 0
        // map type.objectType to `[TReplacement]`
        // thus making the indexed access `[TReplacement][0]` or `TReplacement`
        instantiateType(instantiable, newTypeMapper([t.AsIndexedAccessType().indexType, t.AsIndexedAccessType().objectType], [getNumberLiteralType(0), createTupleType([replacement])]));

    internal bool typesDefinitelyUnrelated(Type source, Type target)
    {
        // Two tuple types with incompatible arities are definitely unrelated.
        // Two object types that each have a property that is unmatched in the other are definitely unrelated.
        if (isTupleType(source) && isTupleType(target))
        {
            return tupleTypesDefinitelyUnrelated(source, target);
        }
        return getUnmatchedProperty(source, target, false /*requireOptionalProperties*/, true /*matchDiscriminantProperties*/) != null &&
            getUnmatchedProperty(target, source, false /*requireOptionalProperties*/, false /*matchDiscriminantProperties*/) != null;
    }
}

public static partial class CheckerUtil
{
    internal static bool tupleTypesDefinitelyUnrelated(Type source, Type target)
    {
        var s = source.TargetTupleType();
        var t = target.TargetTupleType();
        return (t.combinedFlags & ElementFlags.Variadic) == 0 && t.minLength > s.minLength ||
            (t.combinedFlags & ElementFlags.Variable) == 0 && ((s.combinedFlags & ElementFlags.Variable) != 0 || t.fixedLength < s.fixedLength);
    }
}

public sealed partial class Checker
{
    internal bool isTupleTypeStructureMatching(Type t1, Type t2)
    {
        if (getTypeReferenceArity(t1) != getTypeReferenceArity(t2))
        {
            return false;
        }
        var infos = t1.TargetTupleType().elementInfos;
        for (var i = 0; i < len(infos); i++)
        {
            if ((infos[i].flags & ElementFlags.Variable) != (t2.TargetTupleType().elementInfos[i].flags & ElementFlags.Variable))
            {
                return false;
            }
        }
        return true;
    }

    internal bool isTypeOrBaseIdenticalTo(Type s, Type t)
    {
        if (t == missingType)
        {
            return s == t;
        }
        return isTypeIdenticalTo(s, t) ||
            (t.flags & TypeFlags.String) != 0 && (s.flags & TypeFlags.StringLiteral) != 0 ||
            (t.flags & TypeFlags.Number) != 0 && (s.flags & TypeFlags.NumberLiteral) != 0;
    }

    internal bool isTypeCloselyMatchedBy(Type s, Type t) =>
        (s.flags & TypeFlags.Object) != 0 && (t.flags & TypeFlags.Object) != 0 && s.symbol != null && s.symbol == t.symbol ||
        s.alias != null && t.alias != null && len(s.alias.typeArguments) != 0 && s.alias.symbol == t.alias.symbol;

    // Create an object with properties named in the string literal type. Every property has type `any`.
    internal Type createEmptyObjectTypeFromStringLiteral(Type t)
    {
        var members = AstUtil.NewSymbolTable();
        foreach (var d in t.Distributed() ?? [])
        {
            if ((d.flags & TypeFlags.StringLiteral) == 0)
            {
                continue;
            }
            var name = getStringLiteralValue(d);
            var literalProp = newSymbol(SymbolFlags.Property, name);
            valueSymbolLinks.Get(literalProp).resolvedType = anyType;
            if (d.symbol != null)
            {
                literalProp.SetDeclarations(d.symbol.Declarations());
                literalProp.SetValueDeclaration(d.symbol.ValueDeclaration());
            }
            members.Set(name, literalProp);
        }
        IndexInfo[] indexInfos = null;
        if ((t.flags & TypeFlags.String) != 0)
        {
            indexInfos = [newIndexInfo(stringType, emptyObjectType, false /*isReadonly*/, null, null)];
        }
        return newAnonymousType(null, members, null, null, indexInfos);
    }
}

public sealed partial class Checker
{
    internal InferenceContext newInferenceContext(Type[] typeParameters, Signature signature, InferenceFlags flags, TypeComparer compareTypes)
    {
        if (compareTypes == null)
        {
            compareTypes = compareTypesAssignable;
        }
        return newInferenceContextWorker(CoreUtil.Map<Type, InferenceInfo>(typeParameters, newInferenceInfo), signature, flags, compareTypes);
    }

    internal InferenceContext cloneInferenceContext(InferenceContext n, InferenceFlags extraFlags)
    {
        if (n == null)
        {
            return null;
        }
        return newInferenceContextWorker(CoreUtil.Map<InferenceInfo, InferenceInfo>(n.inferences, cloneInferenceInfo), n.signature, n.flags | extraFlags, n.compareTypes);
    }

    internal InferenceContext cloneInferredPartOfContext(InferenceContext n)
    {
        var inferences = CoreUtil.Filter(n.inferences, hasInferenceCandidates);
        if (len(inferences) == 0)
        {
            return null;
        }
        return newInferenceContextWorker(CoreUtil.Map<InferenceInfo, InferenceInfo>(inferences, cloneInferenceInfo), n.signature, n.flags, n.compareTypes);
    }

    internal InferenceContext newInferenceContextWorker(InferenceInfo[] inferences, Signature signature, InferenceFlags flags, TypeComparer compareTypes)
    {
        var n = new InferenceContext
        {
            inferences = inferences,
            signature = signature,
            flags = flags,
            compareTypes = compareTypes,
        };
        // Go: mapperStorage is a [2]InferenceTypeMapper value array inside the context.
        n.mapperStorage = [new InferenceTypeMapper(), new InferenceTypeMapper()];
        n.mapper = initInferenceTypeMapper(n.mapperStorage[0], n, true /*fixing*/);
        n.nonFixingMapper = initInferenceTypeMapper(n.mapperStorage[1], n, false /*fixing*/);
        return n;
    }

    internal void addIntraExpressionInferenceSite(InferenceContext n, Node node, Type t) =>
        (n.intraExpressionInferenceSites ??= new()).Add(new IntraExpressionInferenceSite { node = node, t = t });

    // We collect intra-expression inference sites within object and array literals to handle cases where
    // inferred types flow between context sensitive element expressions. For example:
    //
    //	declare function foo<T>(arg: [(n: number) => T, (x: T) => void]): void;
    //	foo([_a => 0, n => n.toFixed()]);
    //
    // Above, both arrow functions in the tuple argument are context sensitive, thus both are omitted from the
    // pass that collects inferences from the non-context sensitive parts of the arguments. In the subsequent
    // pass where nothing is omitted, we need to commit to an inference for T in order to contextually type the
    // parameter in the second arrow function, but we want to first infer from the return type of the first
    // arrow function. This happens automatically when the arrow functions are discrete arguments (because we
    // infer from each argument before processing the next), but when the arrow functions are elements of an
    // object or array literal, we need to perform intra-expression inferences early.
    internal void inferFromIntraExpressionSites(InferenceContext n)
    {
        if (n.intraExpressionInferenceSites != null)
        {
            // Go ranges over the slice value it read at the start of the loop.
            var sites = n.intraExpressionInferenceSites.ToArray();
            foreach (var site in sites)
            {
                Type contextualType;
                if (AstUtil.IsMethodDeclaration(site.node))
                {
                    contextualType = getContextualTypeForObjectLiteralMethod(site.node, ContextFlags.NoConstraints);
                }
                else
                {
                    contextualType = getContextualType(site.node, ContextFlags.NoConstraints);
                }
                if (contextualType != null)
                {
                    inferTypes(n.inferences, site.t, contextualType, InferencePriority.None, false);
                }
            }
        }
        n.intraExpressionInferenceSites = null;
    }

    internal Type getInferredType(InferenceContext n, int index)
    {
        var inference = n.inferences[index];
        if (inference.inferredType == null)
        {
            if (inference.typeParameter == errorType)
            {
                return inference.typeParameter;
            }
            Type inferredType = null;
            Type fallbackType = null;
            if (n.signature != null)
            {
                Type inferredCovariantType = null;
                if (len(inference.candidates) != 0)
                {
                    inferredCovariantType = getCovariantInference(inference, n.signature);
                }
                Type inferredContravariantType = null;
                if (len(inference.contraCandidates) != 0)
                {
                    inferredContravariantType = getContravariantInference(inference);
                }
                if (inferredCovariantType != null || inferredContravariantType != null)
                {
                    // If we have both co- and contra-variant inferences, we prefer the co-variant inference if it is not 'never',
                    // all co-variant inferences are assignable to it (i.e. it isn't one of a conflicting set of candidates), it is
                    // assignable to some contra-variant inference, and no other type parameter is constrained to this type parameter
                    // and has inferences that would conflict. Otherwise, we prefer the contra-variant inference.
                    // Similarly ignore co-variant `any` inference when both are available as almost everything is assignable to it
                    // and it would spoil the overall inference.
                    var preferCovariantType = inferredCovariantType != null && (inferredContravariantType == null ||
                        (inferredCovariantType.flags & (TypeFlags.Never | TypeFlags.Any)) == 0 &&
                        // Captures passed as state: closures over n and inference would be allocated on every call.
                        CoreUtil.Some(inference.contraCandidates, (c: this, inferredCovariantType), static (st, t) => st.c.isTypeAssignableTo(st.inferredCovariantType, t)) &&
                        CoreUtil.Every(n.inferences, (c: this, inference, inferredCovariantType), static (st, other) =>
                            other != st.inference && st.c.getConstraintOfTypeParameter(other.typeParameter) != st.inference.typeParameter ||
                            CoreUtil.Every(other.candidates, (st.c, st.inferredCovariantType), static (st, t) => st.c.isTypeAssignableTo(t, st.inferredCovariantType))));
                    if (preferCovariantType)
                    {
                        inferredType = inferredCovariantType;
                        fallbackType = inferredContravariantType;
                    }
                    else
                    {
                        inferredType = inferredContravariantType;
                        fallbackType = inferredCovariantType;
                    }
                }
                else if ((n.flags & InferenceFlags.NoDefault) != 0)
                {
                    // We use silentNeverType as the wildcard that signals no inferences.
                    inferredType = silentNeverType;
                }
                else
                {
                    // Infer either the default or the empty object type when no inferences were
                    // made. It is important to remember that in this case, inference still
                    // succeeds, meaning there is no error for not having inference candidates. An
                    // inference error only occurs when there are *conflicting* candidates, i.e.
                    // candidates with no common supertype.
                    var defaultType = getDefaultFromTypeParameter(inference.typeParameter);
                    if (defaultType != null)
                    {
                        // Instantiate the default type. Any forward reference to a type
                        // parameter should be instantiated to the empty object type.
                        inferredType = instantiateType(defaultType, mergeTypeMappers(newBackreferenceMapper(n, index), n.nonFixingMapper));
                    }
                }
            }
            else
            {
                inferredType = getTypeFromInference(inference);
            }
            inference.inferredType = inferredType;
            if (inference.inferredType == null)
            {
                inference.inferredType = CoreUtil.IfElse((n.flags & InferenceFlags.AnyDefault) != 0, anyType, unknownType);
            }
            var constraint = getConstraintOfTypeParameter(inference.typeParameter);
            if (constraint != null)
            {
                var instantiatedConstraint = instantiateType(constraint, n.nonFixingMapper);
                // A pure return type inference is still filtered in a recursive call resolution, whose result can become the type of the enclosing declaration.
                if (inferredType != null && ((n.flags & InferenceFlags.NoConstraintChecks) == 0 || inference.priority == InferencePriority.ReturnType))
                {
                    var constraintWithThis = getTypeWithThisArgument(instantiatedConstraint, inferredType, false);
                    if (n.compareTypes(inferredType, constraintWithThis, false) == Ternary.False)
                    {
                        Type filteredByConstraint = null;
                        if (inference.priority == InferencePriority.ReturnType)
                        {
                            // If we have a pure return type inference, we may succeed by removing constituents of the inferred type
                            // that aren't assignable to the constraint type (pure return type inferences are speculation anyway).
                            filteredByConstraint = mapType(inferredType, (c: this, n, constraintWithThis), static (st, t) =>
                                CoreUtil.IfElse(st.n.compareTypes(t, st.constraintWithThis, false) != Ternary.False, t, st.c.neverType));
                        }
                        inferredType = CoreUtil.IfElse(filteredByConstraint != null && (filteredByConstraint.flags & TypeFlags.Never) == 0, filteredByConstraint, null);
                    }
                }
                if (inferredType == null)
                {
                    // If the fallback type satisfies the constraint, we pick it. Otherwise, we pick the constraint.
                    inferredType = CoreUtil.IfElse(fallbackType != null && n.compareTypes(fallbackType, getTypeWithThisArgument(instantiatedConstraint, fallbackType, false), false) != Ternary.False, fallbackType, instantiatedConstraint);
                }
                inference.inferredType = inferredType;
            }
            clearActiveMapperCaches();
        }
        return inference.inferredType;
    }

    internal Type[] getInferredTypes(InferenceContext n)
    {
        var result = new Type[len(n.inferences)];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = getInferredType(n, i);
        }
        return result;
    }

    internal TypeMapper getMapperFromContext(InferenceContext n)
    {
        if (n == null)
        {
            return null;
        }
        return n.mapper;
    }

    // Return a type mapper that combines the context's return mapper with a mapper that erases any additional type parameters
    // to their inferences at the time of creation.
    internal TypeMapper createOuterReturnMapper(InferenceContext context)
    {
        if (context.outerReturnMapper == null)
        {
            var mapper = cloneInferenceContext(context, InferenceFlags.None).mapper;
            if (context.returnMapper != null)
            {
                mapper = newMergedTypeMapper(context.returnMapper, mapper);
            }
            context.outerReturnMapper = mapper;
        }
        return context.outerReturnMapper;
    }

    internal Type getCovariantInference(InferenceInfo inference, Signature signature)
    {
        // Extract all object and array literal types and replace them with a single widened and normalized type.
        var candidates = unionObjectAndArrayLiteralCandidates(inference.candidates?.ToArray());
        // We widen inferred literal types if
        // all inferences were made to top-level occurrences of the type parameter, and
        // the type parameter has no constraint or its constraint includes no primitive or literal types, and
        // the type parameter was fixed during inference or does not occur at top-level in the return type.
        var primitiveConstraint = hasPrimitiveConstraint(inference.typeParameter) || isConstTypeVariable(inference.typeParameter, 0);
        var widenLiteralTypes = !primitiveConstraint && inference.topLevel && (inference.isFixed || !isTypeParameterAtTopLevelInReturnType(signature, inference.typeParameter));
        Type[] baseCandidates;
        if (primitiveConstraint)
        {
            baseCandidates = CoreUtil.SameMap(candidates, this, static (c, t) => c.getRegularTypeOfLiteralType(t));
        }
        else if (widenLiteralTypes)
        {
            baseCandidates = CoreUtil.SameMap(candidates, this, static (c, t) => c.getWidenedLiteralType(t));
        }
        else
        {
            baseCandidates = candidates;
        }
        // If all inferences were made from a position that implies a combined result, infer a union type.
        // Otherwise, infer a common supertype.
        Type unwidenedType;
        if ((inference.priority & InferencePriority.PriorityImpliesCombination) != 0)
        {
            unwidenedType = getUnionTypeEx(baseCandidates, UnionReduction.Subtype, null, null);
        }
        else
        {
            unwidenedType = getCommonSupertype(baseCandidates);
        }
        return getWidenedType(unwidenedType);
    }

    internal Type getContravariantInference(InferenceInfo inference)
    {
        if ((inference.priority & InferencePriority.PriorityImpliesCombination) != 0)
        {
            return getIntersectionType(inference.contraCandidates?.ToArray());
        }
        return getCommonSubtype(inference.contraCandidates?.ToArray());
    }

    internal Type[] unionObjectAndArrayLiteralCandidates(Type[] candidates)
    {
        if (len(candidates) > 1)
        {
            var objectLiterals = CoreUtil.Filter(candidates, isObjectOrArrayLiteralType);
            if (len(objectLiterals) != 0)
            {
                var literalsType = getUnionTypeEx(objectLiterals, UnionReduction.Subtype, null, null);
                var nonLiteralTypes = CoreUtil.Filter(candidates, t => !isObjectOrArrayLiteralType(t));
                return CoreUtil.Concatenate(nonLiteralTypes, [literalsType]);
            }
        }
        return candidates;
    }

    internal bool hasPrimitiveConstraint(Type t)
    {
        var constraint = getConstraintOfTypeParameter(t);
        if (constraint != null)
        {
            if ((constraint.flags & TypeFlags.Conditional) != 0)
            {
                constraint = getDefaultConstraintOfConditionalType(constraint);
            }
            return maybeTypeOfKind(constraint, TypeFlags.Primitive | TypeFlags.Index | TypeFlags.TemplateLiteral | TypeFlags.StringMapping);
        }
        return false;
    }

    internal bool isTypeParameterAtTopLevel(Type t, Type tp, int depth) =>
        t == tp ||
        (t.flags & TypeFlags.UnionOrIntersection) != 0 && CoreUtil.Some(t.Types(), (c: this, tp, depth), static (st, t) => st.c.isTypeParameterAtTopLevel(t, st.tp, st.depth)) ||
        depth < 3 && (t.flags & TypeFlags.Conditional) != 0 &&
        (isTypeParameterAtTopLevel(getTrueTypeFromConditionalType(t), tp, depth + 1) ||
            isTypeParameterAtTopLevel(getFalseTypeFromConditionalType(t), tp, depth + 1));

    internal bool isTypeParameterAtTopLevelInReturnType(Signature signature, Type typeParameter)
    {
        var typePredicate = getTypePredicateOfSignature(signature);
        if (typePredicate != null)
        {
            return typePredicate.t != null && isTypeParameterAtTopLevel(typePredicate.t, typeParameter, 0);
        }
        return isTypeParameterAtTopLevel(getReturnTypeOfSignature(signature), typeParameter, 0);
    }

    internal Type getTypeFromInference(InferenceInfo inference)
    {
        if (len(inference.candidates) != 0)
        {
            return getUnionTypeEx(inference.candidates.ToArray(), UnionReduction.Subtype, null, null);
        }
        if (len(inference.contraCandidates) != 0)
        {
            return getIntersectionType(inference.contraCandidates.ToArray());
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static InferenceInfo getInferenceInfoForType(InferenceState n, Type t)
    {
        if ((t.flags & TypeFlags.TypeVariable) != 0)
        {
            t = getNonDistributedTypeParameter(t);
            foreach (var inference in n.inferences ?? [])
            {
                if (t == inference.typeParameter)
                {
                    return inference;
                }
            }
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal Type getCommonSupertype(Type[] types)
    {
        if (len(types) == 1)
        {
            return types[0];
        }
        // Remove nullable types from each of the candidates.
        var primaryTypes = types;
        if (strictNullChecks)
        {
            primaryTypes = CoreUtil.SameMap(types, this, static (c, t) => c.filterType(t, static u => (u.flags & TypeFlags.Nullable) == 0));
        }
        // When the candidate types are all literal types with the same base type, return a union
        // of those literal types. Otherwise, return the leftmost type for which no type to the
        // right is a supertype.
        Type supertype;
        if (literalTypesWithSameBaseType(primaryTypes))
        {
            supertype = getUnionType(primaryTypes);
        }
        else
        {
            supertype = getSingleCommonSupertype(primaryTypes);
        }
        // Add any nullable types that occurred in the candidates back to the result.
        if (CoreUtil.Same<Type>(primaryTypes, types))
        {
            return supertype;
        }
        return getNullableType(supertype, getCombinedTypeFlags(types) & TypeFlags.Nullable);
    }

    internal Type getSingleCommonSupertype(Type[] types)
    {
        // First, find the leftmost type for which no type to the right is a strict supertype, and if that
        // type is a strict supertype of all other candidates, return it. Otherwise, return the leftmost type
        // for which no type to the right is a (regular) supertype.
        var candidate = findLeftmostType(types, static (c, s, t) => c.isTypeStrictSubtypeOf(s, t));
        if (CoreUtil.Every(types, (c: this, candidate), static (st, t) => t == st.candidate || st.c.isTypeStrictSubtypeOf(t, st.candidate)))
        {
            return candidate;
        }
        return findLeftmostType(types, static (c, s, t) => c.isTypeSubtypeOf(s, t));
    }

    internal Type findLeftmostType(Type[] types, Func<Checker, Type, Type, bool> f)
    {
        Type candidate = null;
        foreach (var t in types ?? [])
        {
            if (candidate == null || f(this, candidate, t))
            {
                candidate = t;
            }
        }
        return candidate;
    }

    // Return the leftmost type for which no type to the right is a subtype.
    internal Type getCommonSubtype(Type[] types)
    {
        Type subtype = null;
        foreach (var t in types ?? [])
        {
            if (subtype == null || isTypeSubtypeOf(t, subtype))
            {
                subtype = t;
            }
        }
        return subtype;
    }

    internal TypeFlags getCombinedTypeFlags(Type[] types)
    {
        var flags = TypeFlags.None;
        foreach (var t in types ?? [])
        {
            if ((t.flags & TypeFlags.Union) != 0)
            {
                flags |= getCombinedTypeFlags(t.Types());
            }
            else
            {
                flags |= t.flags;
            }
        }
        return flags;
    }

    internal bool literalTypesWithSameBaseType(Type[] types)
    {
        Type commonBaseType = null;
        foreach (var t in types ?? [])
        {
            if ((t.flags & TypeFlags.Never) == 0)
            {
                var baseType = getBaseTypeOfLiteralType(t);
                if (commonBaseType == null)
                {
                    commonBaseType = baseType;
                }
                if (baseType == t || baseType != commonBaseType)
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal bool isFromInferenceBlockedSource(Type t) =>
        t.symbol != null && CoreUtil.Some(t.symbol.Declarations(), this, static (c, d) => c.isSkipDirectInferenceNode(d));

    internal bool isSkipDirectInferenceNode(Node node) => skipDirectInferenceNodes.Has(node);
}

public static partial class CheckerUtil
{
    internal static InferenceInfo newInferenceInfo(Type typeParameter) =>
        new InferenceInfo { typeParameter = typeParameter, priority = InferencePriority.MaxValue, topLevel = true, impliedArity = -1 };

    internal static InferenceInfo cloneInferenceInfo(InferenceInfo info) =>
        new InferenceInfo
        {
            typeParameter = info.typeParameter,
            candidates = info.candidates == null ? null : new List<Type>(info.candidates),
            contraCandidates = info.contraCandidates == null ? null : new List<Type>(info.contraCandidates),
            inferredType = info.inferredType,
            priority = info.priority,
            topLevel = info.topLevel,
            isFixed = info.isFixed,
            impliedArity = info.impliedArity,
        };

    internal static void clearCachedInferences(InferenceInfo[] inferences)
    {
        foreach (var inference in inferences ?? [])
        {
            if (!inference.isFixed)
            {
                inference.inferredType = null;
            }
        }
    }

    internal static bool hasInferenceCandidates(InferenceInfo info) => len(info.candidates) != 0 || len(info.contraCandidates) != 0;

    internal static bool hasInferenceCandidatesOrDefault(InferenceInfo info) =>
        hasInferenceCandidates(info) || hasTypeParameterDefault(info.typeParameter);

    internal static bool hasTypeParameterDefault(Type tp)
    {
        if (tp.symbol != null)
        {
            foreach (var d in tp.symbol.Declarations() ?? [])
            {
                if (AstUtil.IsTypeParameterDeclaration(d) && d.AsTypeParameterDeclaration().DefaultType != null)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static bool hasOverlappingInferences(InferenceInfo[] a, InferenceInfo[] b)
    {
        for (var i = 0; i < len(a); i++)
        {
            if (hasInferenceCandidates(a[i]) && hasInferenceCandidates(b[i]))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal void mergeInferences(InferenceInfo[] target, InferenceInfo[] source)
    {
        for (var i = 0; i < len(target); i++)
        {
            if (!hasInferenceCandidates(target[i]) && hasInferenceCandidates(source[i]))
            {
                target[i] = source[i];
            }
        }
    }
}

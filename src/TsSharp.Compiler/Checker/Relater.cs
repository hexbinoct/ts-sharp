// Ported from TypeScript v7.1.2: tsc/internal/checker/relater.go (lines 2653-5156: the Relater: isRelatedTo,
// excess and common property checks, union/intersection relations, recursive and structured relations, variances,
// properties, signatures, index signatures, error reporting).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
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

public sealed partial class Checker
{
    internal Relater getRelater()
    {
        var r = freeRelater;
        if (r == null)
        {
            r = new Relater { c = this };
        }
        freeRelater = r.next;
        return r;
    }

    internal void putRelater(Relater r)
    {
        r.maybeKeysSet.Clear();
        // Go: *r = Relater{c, maybeKeys[:0], maybeKeysSet, sourceStack[:0], targetStack[:0], next}
        r.c = this;
        r.relation = null;
        r.errorNode = null;
        r.errorChain = null;
        r.relatedInfo = null;
        r.maybeKeys?.Clear();
        r.sourceStack?.Clear();
        r.targetStack?.Clear();
        r.maybeCount = 0;
        r.sourceDepth = 0;
        r.targetDepth = 0;
        r.expandingFlags = ExpandingFlags.None;
        r.overflow = false;
        r.relationCount = 0;
        r.next = freeRelater;
        freeRelater = r;
    }
}

public sealed partial class Relater
{
    internal Ternary isRelatedToSimple(Type source, Type target) =>
        isRelatedToEx(source, target, RecursionFlags.Both, false /*reportErrors*/, null /*headMessage*/, IntersectionState.None);

    internal Ternary isRelatedToWorker(Type source, Type target, bool reportErrors) =>
        isRelatedToEx(source, target, RecursionFlags.Both, reportErrors, null, IntersectionState.None);

    internal Ternary isRelatedTo(Type source, Type target, RecursionFlags recursionFlags, bool reportErrors) =>
        isRelatedToEx(source, target, recursionFlags, reportErrors, null, IntersectionState.None);

    internal Ternary isRelatedToEx(Type originalSource, Type originalTarget, RecursionFlags recursionFlags, bool reportErrors, Message headMessage, IntersectionState intersectionState)
    {
        if (originalSource == originalTarget)
        {
            return Ternary.True;
        }
        // Before normalization: if `source` is type an object type, and `target` is primitive,
        // skip all the checks we don't need and just return `isSimpleTypeRelatedTo` result
        if ((originalSource.flags & TypeFlags.Object) != 0 && (originalTarget.flags & TypeFlags.Primitive) != 0)
        {
            if (relation == c.comparableRelation && (originalTarget.flags & TypeFlags.Never) == 0 && c.isSimpleTypeRelatedTo(originalTarget, originalSource, relation, null) ||
                c.isSimpleTypeRelatedTo(originalSource, originalTarget, relation, reportErrors ? reportError : null))
            {
                return Ternary.True;
            }
            if (reportErrors)
            {
                reportErrorResults(originalSource, originalTarget, originalSource, originalTarget, headMessage);
            }
            return Ternary.False;
        }
        if ((originalTarget.flags & TypeFlags.TemplateLiteral) != 0 && relation != c.identityRelation &&
            c.isDefinitelyNotRelatedToTemplateLiteral(originalSource, originalTarget.AsTemplateLiteralType(), relation))
        {
            if (reportErrors)
            {
                var source0 = c.getNormalizedType(originalSource, false /*writing*/);
                reportErrorResults(originalSource, originalTarget, source0, originalTarget, headMessage);
            }
            return Ternary.False;
        }
        // Normalize the source and target types: Turn fresh literal types into regular literal types,
        // turn deferred type references into regular type references, simplify indexed access and
        // conditional types, and resolve substitution types to either the substitution (on the source
        // side) or the type variable (on the target side).
        var source = c.getNormalizedType(originalSource, false /*writing*/);
        var target = c.getNormalizedType(originalTarget, true /*writing*/);
        if (source == target)
        {
            return Ternary.True;
        }
        if (relation == c.identityRelation)
        {
            if (source.flags != target.flags)
            {
                return Ternary.False;
            }
            if ((source.flags & TypeFlags.Singleton) != 0)
            {
                return Ternary.True;
            }
            traceUnionsOrIntersectionsTooLarge(source, target);
            return recursiveTypeRelatedTo(source, target, false /*reportErrors*/, IntersectionState.None, recursionFlags);
        }
        // We fastpath comparing a type parameter to exactly its constraint, as this is _super_ common,
        // and otherwise, for type parameters in large unions, causes us to need to compare the union to itself,
        // as we break down the _target_ union first, _then_ get the source constraint - so for every
        // member of the target, we attempt to find a match in the source. This avoids that in cases where
        // the target is exactly the constraint.
        if ((source.flags & TypeFlags.TypeParameter) != 0 && c.getConstraintOfType(source) == target)
        {
            return Ternary.True;
        }
        // See if we're relating a definitely non-nullable type to a union that includes null and/or undefined
        // plus a single non-nullable type. If so, remove null and/or undefined from the target type.
        if ((source.flags & TypeFlags.DefinitelyNonNullable) != 0 && (target.flags & TypeFlags.Union) != 0)
        {
            var types = target.Types();
            Type candidate = null;
            if (types.Length == 2 && (types[0].flags & TypeFlags.Nullable) != 0)
            {
                candidate = types[1];
            }
            else if (types.Length == 3 && (types[0].flags & TypeFlags.Nullable) != 0 && (types[1].flags & TypeFlags.Nullable) != 0)
            {
                candidate = types[2];
            }
            if (candidate != null && (candidate.flags & TypeFlags.Nullable) == 0)
            {
                target = c.getNormalizedType(candidate /*writing*/, true);
                if (source == target)
                {
                    return Ternary.True;
                }
            }
        }
        if (relation == c.comparableRelation && (target.flags & TypeFlags.Never) == 0 && c.isSimpleTypeRelatedTo(target, source, relation, null) ||
            c.isSimpleTypeRelatedTo(source, target, relation, reportErrors ? reportError : null))
        {
            return Ternary.True;
        }
        if ((source.flags & TypeFlags.StructuredOrInstantiable) != 0 || (target.flags & TypeFlags.StructuredOrInstantiable) != 0)
        {
            var isPerformingExcessPropertyChecks = (intersectionState & IntersectionState.Target) == 0 && isObjectLiteralType(source) && (source.objectFlags & ObjectFlags.FreshLiteral) != 0;
            if (isPerformingExcessPropertyChecks)
            {
                if (hasExcessProperties(source, target, reportErrors))
                {
                    if (reportErrors)
                    {
                        reportRelationError(headMessage, source, CoreUtil.IfElse(originalTarget.alias != null, originalTarget, target));
                    }
                    return Ternary.False;
                }
            }
            var isPerformingCommonPropertyChecks = (relation != c.comparableRelation || isUnitType(source)) &&
                (intersectionState & IntersectionState.Target) == 0 &&
                (source.flags & (TypeFlags.Primitive | TypeFlags.Object | TypeFlags.Intersection)) != 0 && source != c.globalObjectType &&
                (target.flags & (TypeFlags.Object | TypeFlags.Intersection)) != 0 && c.isWeakType(target) && (len(c.getPropertiesOfType(source)) > 0 || c.typeHasCallOrConstructSignatures(source));
            var isComparingJsxAttributes = (source.objectFlags & ObjectFlags.JsxAttributes) != 0;
            if (isPerformingCommonPropertyChecks && !c.hasCommonProperties(source, target, isComparingJsxAttributes))
            {
                if (reportErrors)
                {
                    var sourceString = c.TypeToString(CoreUtil.IfElse(originalSource.alias != null, originalSource, source));
                    var targetString = c.TypeToString(CoreUtil.IfElse(originalTarget.alias != null, originalTarget, target));
                    var calls = c.getSignaturesOfType(source, SignatureKind.Call);
                    var constructs = c.getSignaturesOfType(source, SignatureKind.Construct);
                    if (len(calls) > 0 && isRelatedTo(c.getReturnTypeOfSignature(calls[0]), target, RecursionFlags.Source, false /*reportErrors*/) != Ternary.False ||
                        len(constructs) > 0 && isRelatedTo(c.getReturnTypeOfSignature(constructs[0]), target, RecursionFlags.Source, false /*reportErrors*/) != Ternary.False)
                    {
                        reportError(Diagnostics.Value_of_type_0_has_no_properties_in_common_with_type_1_Did_you_mean_to_call_it, sourceString, targetString);
                    }
                    else
                    {
                        reportError(Diagnostics.Type_0_has_no_properties_in_common_with_type_1, sourceString, targetString);
                    }
                }
                return Ternary.False;
            }
            traceUnionsOrIntersectionsTooLarge(source, target);
            var skipCaching = (source.flags & TypeFlags.Union) != 0 && source.Types().Length < 4 && (target.flags & TypeFlags.Union) == 0 ||
                (target.flags & TypeFlags.Union) != 0 && target.Types().Length < 4 && (source.flags & TypeFlags.StructuredOrInstantiable) == 0;
            Ternary result;
            if (skipCaching)
            {
                result = unionOrIntersectionRelatedTo(source, target, reportErrors, intersectionState);
            }
            else
            {
                result = recursiveTypeRelatedTo(source, target, reportErrors, intersectionState, recursionFlags);
            }
            if (result != Ternary.False)
            {
                return result;
            }
        }
        if (reportErrors)
        {
            reportErrorResults(originalSource, originalTarget, source, target, headMessage);
        }
        return Ternary.False;
    }

    internal bool hasExcessProperties(Type source, Type target, bool reportErrors)
    {
        if (!isExcessPropertyCheckTarget(target) || !c.noImplicitAny && (target.objectFlags & ObjectFlags.JSLiteral) != 0)
        {
            // Disable excess property checks on JS literals to simulate having an implicit "index signature" - but only outside of noImplicitAny
            return false;
        }
        var isComparingJsxAttributes = (source.objectFlags & ObjectFlags.JsxAttributes) != 0;
        if ((relation == c.assignableRelation || relation == c.comparableRelation) && (c.isTypeSubsetOf(c.globalObjectType, target) || (!isComparingJsxAttributes && c.isEmptyObjectType(target))))
        {
            return false;
        }
        var reducedTarget = target;
        Type[] checkTypes = null;
        if ((target.flags & TypeFlags.Union) != 0)
        {
            reducedTarget = c.findMatchingDiscriminantType(source, target, isRelatedToSimple);
            if (reducedTarget == null)
            {
                reducedTarget = c.filterPrimitivesIfContainsNonPrimitive(target);
            }
            checkTypes = reducedTarget.Distributed();
        }
        foreach (var prop in c.getPropertiesOfType(source) ?? [])
        {
            if (shouldCheckAsExcessProperty(prop, source.symbol) && !isIgnoredJsxProperty(source, prop))
            {
                if (!c.isKnownProperty(reducedTarget, prop.Name(), isComparingJsxAttributes))
                {
                    if (reportErrors)
                    {
                        // Report error in terms of object types in the target as those are the only ones
                        // we check in isKnownProperty.
                        var errorTarget = c.filterType(reducedTarget, isExcessPropertyCheckTarget);
                        // We know *exactly* where things went wrong when comparing the types.
                        // Use this property as the error node as this will be more helpful in
                        // reasoning about what went wrong.
                        if (errorNode == null)
                        {
                            throw new InvalidOperationException("No errorNode in hasExcessProperties");
                        }
                        if (AstUtil.IsJsxAttributes(errorNode) || AstUtil.IsJsxOpeningLikeElement(errorNode) || AstUtil.IsJsxOpeningLikeElement(errorNode.Parent))
                        {
                            // JsxAttributes has an object-literal flag and undergo same type-assignablity check as normal object-literal.
                            // However, using an object-literal error message will be very confusing to the users so we give different a message.
                            if (prop.ValueDeclaration() != null && AstUtil.IsJsxAttribute(prop.ValueDeclaration()) && AstUtil.GetSourceFileOfNode(errorNode) == AstUtil.GetSourceFileOfNode(prop.ValueDeclaration().Name()))
                            {
                                // Note that extraneous children (as in `<NoChild>extra</NoChild>`) don't pass this check,
                                // since `children` is a Kind.PropertySignature instead of a Kind.JsxAttribute.
                                errorNode = prop.ValueDeclaration().Name();
                            }
                            var propName = c.symbolToString(prop);
                            var suggestionSymbol = c.getSuggestedSymbolForNonexistentJSXAttribute(propName, errorTarget);
                            if (suggestionSymbol != null)
                            {
                                reportError(Diagnostics.Property_0_does_not_exist_on_type_1_Did_you_mean_2, propName, c.TypeToString(errorTarget), c.symbolToString(suggestionSymbol));
                            }
                            else
                            {
                                reportError(Diagnostics.Property_0_does_not_exist_on_type_1, propName, c.TypeToString(errorTarget));
                            }
                        }
                        else
                        {
                            // use the property's value declaration if the property is assigned inside the literal itself
                            Node objectLiteralDeclaration = null;
                            if (source.symbol != null)
                            {
                                objectLiteralDeclaration = CoreUtil.FirstOrNil<Node>(source.symbol.Declarations());
                            }
                            var suggestion = "";
                            if (prop.ValueDeclaration() != null && AstUtil.IsObjectLiteralElement(prop.ValueDeclaration()) &&
                                AstUtil.FindAncestor(prop.ValueDeclaration(), d => d == objectLiteralDeclaration) != null &&
                                AstUtil.GetSourceFileOfNode(objectLiteralDeclaration) == AstUtil.GetSourceFileOfNode(errorNode))
                            {
                                var name = prop.ValueDeclaration().Name();
                                errorNode = name;
                                if (AstUtil.IsIdentifier(name))
                                {
                                    suggestion = c.getSuggestionForNonexistentProperty(name.Text(), errorTarget);
                                }
                            }
                            if (suggestion != "")
                            {
                                reportError(Diagnostics.Object_literal_may_only_specify_known_properties_but_0_does_not_exist_in_type_1_Did_you_mean_to_write_2, c.symbolToString(prop), c.TypeToString(errorTarget), suggestion);
                            }
                            else
                            {
                                reportError(Diagnostics.Object_literal_may_only_specify_known_properties_and_0_does_not_exist_in_type_1, c.symbolToString(prop), c.TypeToString(errorTarget));
                            }
                        }
                    }
                    return true;
                }
                if (checkTypes != null && isRelatedTo(c.getTypeOfSymbol(prop), c.getTypeOfPropertyInTypes(checkTypes, prop.Name()), RecursionFlags.Both, reportErrors) == Ternary.False)
                {
                    if (reportErrors)
                    {
                        reportError(Diagnostics.Types_of_property_0_are_incompatible, c.symbolToString(prop));
                    }
                    return true;
                }
            }
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal Type getTypeOfPropertyInTypes(Type[] types, string name)
    {
        List<Type> propTypes = null;
        foreach (var t in types ?? [])
        {
            (propTypes ??= new()).Add(getTypeOfPropertyInType(t, name));
        }
        return getUnionType(propTypes?.ToArray());
    }

    internal Type getTypeOfPropertyInType(Type t, string name)
    {
        t = getApparentType(t);
        Symbol prop;
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            prop = getPropertyOfUnionOrIntersectionType(t, name, false);
        }
        else
        {
            prop = getPropertyOfObjectType(t, name);
        }
        if (prop != null)
        {
            return getTypeOfSymbol(prop);
        }
        var indexInfo = getApplicableIndexInfoForName(t, name);
        if (indexInfo != null)
        {
            return indexInfo.valueType;
        }
        return undefinedType;
    }
}

public static partial class CheckerUtil
{
    internal static bool shouldCheckAsExcessProperty(Symbol prop, Symbol container) =>
        prop.ValueDeclaration() != null && container.ValueDeclaration() != null && prop.ValueDeclaration().Parent == container.ValueDeclaration();

    internal static bool isIgnoredJsxProperty(Type source, Symbol sourceProp) =>
        (source.objectFlags & ObjectFlags.JsxAttributes) != 0 && isHyphenatedJsxName(sourceProp.Name());
}

public sealed partial class Checker
{
    internal bool isTypeSubsetOf(Type source, Type target) =>
        source == target || (source.flags & TypeFlags.Never) != 0 || (target.flags & TypeFlags.Union) != 0 && isTypeSubsetOfUnion(source, target);

    internal bool isTypeSubsetOfUnion(Type source, Type target)
    {
        if ((source.flags & TypeFlags.Union) != 0)
        {
            var sourceTypes = source.Types();
            ReadOnlySpan<Type> targetTypes = target.Types();
            if (sourceTypes.Length > targetTypes.Length)
            {
                return false;
            }
            // Scan by identity unless a few source types are looked for in a large target. A CompareTypes call costs
            // roughly 8 pointer comparisons, so there a binary search is cheaper than walking the target.
            if (sourceTypes.Length * (64 - BitOperations.LeadingZeroCount((ulong)targetTypes.Length)) * 8 >= targetTypes.Length)
            {
                foreach (var t in sourceTypes)
                {
                    var i = CoreUtil.Index(targetTypes, t);
                    if (i < 0)
                    {
                        return false;
                    }
                    // Union types are sorted by CompareTypes, so the next source type can only appear after this one.
                    targetTypes = targetTypes.Slice(i + 1);
                }
                return true;
            }
            foreach (var t in sourceTypes)
            {
                var (i, found) = GoSort.BinarySearchFunc<Type, Type>(targetTypes, t, CompareTypes);
                if (!found)
                {
                    return false;
                }
                targetTypes = targetTypes.Slice(i + 1);
            }
            return true;
        }
        if ((source.flags & TypeFlags.EnumLike) != 0 && getBaseTypeOfEnumLikeType(source) == target)
        {
            return true;
        }
        return containsType(target.Types(), source);
    }
}

public sealed partial class Relater
{
    internal Ternary unionOrIntersectionRelatedTo(Type source, Type target, bool reportErrors, IntersectionState intersectionState)
    {
        // Note that these checks are specifically ordered to produce correct results. In particular,
        // we need to deconstruct unions before intersections (because unions are always at the top),
        // and we need to handle "each" relations before "some" relations for the same kind of type.
        if ((source.flags & TypeFlags.Union) != 0)
        {
            if ((target.flags & TypeFlags.Union) != 0)
            {
                // Intersections of union types are normalized into unions of intersection types, and such normalized
                // unions can get very large and expensive to relate. The following fast path checks if the source union
                // originated in an intersection. If so, and if that intersection contains the target type, then we know
                // the result to be true (for any two types A and B, A & B is related to both A and B).
                var sourceOrigin = source.AsUnionType().origin;
                if (sourceOrigin != null && (sourceOrigin.flags & TypeFlags.Intersection) != 0 && target.alias != null && CoreUtil.Contains<Type>(sourceOrigin.Types(), target))
                {
                    return Ternary.True;
                }
                // Similarly, in unions of unions the we preserve the original list of unions. This original list is often
                // much shorter than the normalized result, so we scan it in the following fast path.
                var targetOrigin = target.AsUnionType().origin;
                if (targetOrigin != null && (targetOrigin.flags & TypeFlags.Union) != 0 && source.alias != null && CoreUtil.Contains<Type>(targetOrigin.Types(), source))
                {
                    return Ternary.True;
                }
            }
            if (relation == c.comparableRelation)
            {
                return someTypeRelatedToType(source, target, reportErrors && (source.flags & TypeFlags.Primitive) == 0, intersectionState);
            }
            return eachTypeRelatedToType(source, target, reportErrors && (source.flags & TypeFlags.Primitive) == 0, intersectionState);
        }
        if ((target.flags & TypeFlags.Union) != 0)
        {
            return typeRelatedToSomeType(c.getRegularTypeOfObjectLiteral(source), target, reportErrors && (source.flags & TypeFlags.Primitive) == 0 && (target.flags & TypeFlags.Primitive) == 0, intersectionState);
        }
        if ((target.flags & TypeFlags.Intersection) != 0)
        {
            return typeRelatedToEachType(source, target, reportErrors, IntersectionState.Target);
        }
        // Source is an intersection. For the comparable relation, if the target is a primitive type we hoist the
        // constraints of all non-primitive types in the source into a new intersection. We do this because the
        // intersection may further constrain the constraints of the non-primitive types. For example, given a type
        // parameter 'T extends 1 | 2', the intersection 'T & 1' should be reduced to '1' such that it doesn't
        // appear to be comparable to '2'.
        if (relation == c.comparableRelation && (target.flags & TypeFlags.Primitive) != 0)
        {
            var constraints = CoreUtil.SameMap(source.Types(), t =>
            {
                if ((t.flags & TypeFlags.Instantiable) != 0)
                {
                    var constraint = c.getBaseConstraintOfType(t);
                    if (constraint != null)
                    {
                        return constraint;
                    }
                    return c.unknownType;
                }
                return t;
            });
            if (!CoreUtil.Same<Type>(constraints, source.Types()))
            {
                source = c.getIntersectionType(constraints);
                if ((source.flags & TypeFlags.Never) != 0)
                {
                    return Ternary.False;
                }
                if ((source.flags & TypeFlags.Intersection) == 0)
                {
                    var result = isRelatedTo(source, target, RecursionFlags.Source, false /*reportErrors*/);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                    return isRelatedTo(target, source, RecursionFlags.Source, false /*reportErrors*/);
                }
            }
        }
        // Check to see if any constituents of the intersection are immediately related to the target.
        // Don't report errors though. Elaborating on whether a source constituent is related to the target is
        // not actually useful and leads to some confusing error messages. Instead, we rely on the caller
        // checking whether the full intersection viewed as an object is related to the target.
        return someTypeRelatedToType(source, target, false /*reportErrors*/, IntersectionState.Source);
    }

    internal Ternary someTypeRelatedToType(Type source, Type target, bool reportErrors, IntersectionState intersectionState)
    {
        var sourceTypes = source.Types();
        if ((source.flags & TypeFlags.Union) != 0 && containsType(sourceTypes, target))
        {
            return Ternary.True;
        }
        for (var i = 0; i < sourceTypes.Length; i++)
        {
            var related = isRelatedToEx(sourceTypes[i], target, RecursionFlags.Source, reportErrors && i == sourceTypes.Length - 1, null /*headMessage*/, intersectionState);
            if (related != Ternary.False)
            {
                return related;
            }
        }
        return Ternary.False;
    }

    internal Ternary eachTypeRelatedToType(Type source, Type target, bool reportErrors, IntersectionState intersectionState)
    {
        var result = Ternary.True;
        var sourceTypes = source.Types();
        // We strip `undefined` from the target if the `source` trivially doesn't contain it for our correspondence-checking fastpath
        // since `undefined` is frequently added by optionality and would otherwise spoil a potentially useful correspondence
        var strippedTarget = getUndefinedStrippedTargetIfNeeded(source, target);
        Type[] strippedTypes = null;
        if ((strippedTarget.flags & TypeFlags.Union) != 0)
        {
            strippedTypes = strippedTarget.Types();
        }
        for (var i = 0; i < sourceTypes.Length; i++)
        {
            var sourceType = sourceTypes[i];
            if ((strippedTarget.flags & TypeFlags.Union) != 0 && sourceTypes.Length >= strippedTypes.Length && sourceTypes.Length % strippedTypes.Length == 0)
            {
                // many unions are mappings of one another; in such cases, simply comparing members at the same index can shortcut the comparison
                // such unions will have identical lengths, and their corresponding elements will match up. Another common scenario is where a large
                // union has a union of objects intersected with it. In such cases, if the input was, eg `("a" | "b" | "c") & (string | boolean | {} | {whatever})`,
                // the result will have the structure `"a" | "b" | "c" | "a" & {} | "b" & {} | "c" & {} | "a" & {whatever} | "b" & {whatever} | "c" & {whatever}`
                // - the resulting union has a length which is a multiple of the original union, and the elements correspond modulo the length of the original union
                var related0 = isRelatedToEx(sourceType, strippedTypes[i % strippedTypes.Length], RecursionFlags.Both, false /*reportErrors*/, null /*headMessage*/, intersectionState);
                if (related0 != Ternary.False)
                {
                    result &= related0;
                    continue;
                }
            }
            var related = isRelatedToEx(sourceType, target, RecursionFlags.Source, reportErrors, null /*headMessage*/, intersectionState);
            if (related == Ternary.False)
            {
                return Ternary.False;
            }
            result &= related;
        }
        return result;
    }

    internal Type getUndefinedStrippedTargetIfNeeded(Type source, Type target)
    {
        if ((source.flags & TypeFlags.Union) != 0 && (target.flags & TypeFlags.Union) != 0 && (source.Types()[0].flags & TypeFlags.Undefined) == 0 && (target.Types()[0].flags & TypeFlags.Undefined) != 0)
        {
            return c.extractTypesOfKind(target, ~TypeFlags.Undefined);
        }
        return target;
    }
}

public sealed partial class Relater
{
    internal Ternary typeRelatedToSomeType(Type source, Type target, bool reportErrors, IntersectionState intersectionState)
    {
        var targetTypes = target.Types();
        if ((target.flags & TypeFlags.Union) != 0)
        {
            if (containsType(targetTypes, source))
            {
                return Ternary.True;
            }
            if (relation != c.comparableRelation && (target.objectFlags & ObjectFlags.PrimitiveUnion) != 0 && (source.flags & TypeFlags.EnumLiteral) == 0 &&
                ((source.flags & (TypeFlags.StringLiteral | TypeFlags.BooleanLiteral | TypeFlags.BigIntLiteral)) != 0 ||
                    (relation == c.subtypeRelation || relation == c.strictSubtypeRelation) && (source.flags & TypeFlags.NumberLiteral) != 0))
            {
                // When relating a literal type to a union of primitive types, we know the relation is false unless
                // the union contains the base primitive type or the literal type in one of its fresh/regular forms.
                // We exclude numeric literals for non-subtype relations because numeric literals are assignable to
                // numeric enum literals with the same value. Similarly, we exclude enum literal types because
                // identically named enum types are related (see isEnumTypeRelatedTo). We exclude the comparable
                // relation in entirety because it needs to be checked in both directions.
                Type alternateForm;
                if (source == source.AsLiteralType().regularType)
                {
                    alternateForm = source.AsLiteralType().freshType;
                }
                else
                {
                    alternateForm = source.AsLiteralType().regularType;
                }
                Type primitive = null;
                if ((source.flags & TypeFlags.StringLiteral) != 0)
                {
                    primitive = c.stringType;
                }
                else if ((source.flags & TypeFlags.NumberLiteral) != 0)
                {
                    primitive = c.numberType;
                }
                else if ((source.flags & TypeFlags.BigIntLiteral) != 0)
                {
                    primitive = c.bigintType;
                }
                if (primitive != null && containsType(targetTypes, primitive) || alternateForm != null && containsType(targetTypes, alternateForm))
                {
                    return Ternary.True;
                }
                return Ternary.False;
            }
            var match = c.getMatchingUnionConstituentForType(target, source);
            if (match != null)
            {
                var related0 = isRelatedToEx(source, match, RecursionFlags.Target, false /*reportErrors*/, null /*headMessage*/, intersectionState);
                if (related0 != Ternary.False)
                {
                    return related0;
                }
            }
        }
        foreach (var t in targetTypes)
        {
            var related = isRelatedToEx(source, t, RecursionFlags.Target, false /*reportErrors*/, null /*headMessage*/, intersectionState);
            if (related != Ternary.False)
            {
                return related;
            }
        }
        if (reportErrors)
        {
            // Elaborate only if we can find a best matching type in the target union
            var bestMatchingType = c.getBestMatchingType(source, target, isRelatedToSimple);
            if (bestMatchingType != null)
            {
                isRelatedToEx(source, bestMatchingType, RecursionFlags.Target, true /*reportErrors*/, null /*headMessage*/, intersectionState);
            }
        }
        return Ternary.False;
    }

    internal Ternary typeRelatedToEachType(Type source, Type target, bool reportErrors, IntersectionState intersectionState)
    {
        var result = Ternary.True;
        var targetTypes = target.Types();
        foreach (var targetType in targetTypes)
        {
            var related = isRelatedToEx(source, targetType, RecursionFlags.Target, reportErrors /*headMessage*/, null, intersectionState);
            if (related == Ternary.False)
            {
                return Ternary.False;
            }
            result &= related;
        }
        return result;
    }

    internal Ternary eachTypeRelatedToSomeType(Type source, Type target)
    {
        var result = Ternary.True;
        var sourceTypes = source.Types();
        foreach (var sourceType in sourceTypes)
        {
            var related = typeRelatedToSomeType(sourceType, target, false /*reportErrors*/, IntersectionState.None);
            if (related == Ternary.False)
            {
                return Ternary.False;
            }
            result &= related;
        }
        return result;
    }

    // Determine if possibly recursive types are related. First, check if the result is already available in the global cache.
    // Second, check if we have already started a comparison of the given two types in which case we assume the result to be true.
    // Third, check if both types are part of deeply nested chains of generic type instantiations and if so assume the types are
    // equal and infinitely expanding. Fourth, if we have reached a depth of 100 nested comparisons, assume we have runaway recursion
    // and issue an error. Otherwise, actually compare the structure of the two types.
    internal Ternary recursiveTypeRelatedTo(Type source, Type target, bool reportErrors, IntersectionState intersectionState, RecursionFlags recursionFlags)
    {
        if (overflow)
        {
            // Note that stack depth overflows can cause _any_ relation involving structured types to become false, so it is
            // important to have well-defined behavior even in cases that shouldn't normally occur.
            return Ternary.False;
        }
        var (id, constrained) = getRelationKey(source, target, intersectionState, relation == c.identityRelation, false /*ignoreConstraints*/);
        var entry = relation.get(id);
        if (entry != RelationComparisonResult.None)
        {
            if (reportErrors && (entry & RelationComparisonResult.Failed) != 0 && (entry & RelationComparisonResult.Overflow) == 0)
            {
                // We are elaborating errors and the cached result is a failure not due to a comparison overflow,
                // so we will do the comparison again to generate an error message.
            }
            else
            {
                c.reliabilityFlags |= entry & (RelationComparisonResult.ReportsUnmeasurable | RelationComparisonResult.ReportsUnreliable);
                if (reportErrors && (entry & RelationComparisonResult.Overflow) != 0)
                {
                    reportError(Diagnostics.Excessive_complexity_comparing_types_0_and_1, c.TypeToString(source), c.TypeToString(target));
                }
                if ((entry & RelationComparisonResult.Succeeded) != 0)
                {
                    return Ternary.True;
                }
                return Ternary.False;
            }
        }
        if (relationCount <= 0)
        {
            overflow = true;
            return Ternary.False;
        }
        // If source and target are already being compared, consider them related with assumptions
        if (maybeKeysSet.Has(id))
        {
            return Ternary.Maybe;
        }
        // A constrained key indicates that we have type references that reference constrained
        // type parameters. For such keys we also check against the key we would have gotten if all type parameters
        // were unconstrained.
        if (constrained)
        {
            var (broadestEquivalentId, _) = getRelationKey(source, target, intersectionState, relation == c.identityRelation, true /*ignoreConstraints*/);
            if (maybeKeysSet.Has(broadestEquivalentId))
            {
                return Ternary.Maybe;
            }
        }
        if (len(sourceStack) == 100 || len(targetStack) == 100)
        {
            // We stop relating if we reach 100 levels of nesting. This is a backstop to catch infinite recursion
            // that wasn't caught by isDeeplyNestedType. It will also stop relating types that truly are over 100
            // levels deep, but those are exceedingly rare.
            return Ternary.Maybe;
        }
        var maybeStart = len(maybeKeys);
        (maybeKeys ??= new()).Add(id);
        maybeKeysSet.Add(id);
        var saveExpandingFlags = expandingFlags;
        if ((recursionFlags & RecursionFlags.Source) != 0)
        {
            (sourceStack ??= new()).Add(source);
            if ((expandingFlags & ExpandingFlags.Source) == 0 && c.isDeeplyNestedType_span(source, CollectionsMarshal.AsSpan(sourceStack), 3))
            {
                expandingFlags |= ExpandingFlags.Source;
            }
        }
        if ((recursionFlags & RecursionFlags.Target) != 0)
        {
            (targetStack ??= new()).Add(target);
            if ((expandingFlags & ExpandingFlags.Target) == 0 && c.isDeeplyNestedType_span(target, CollectionsMarshal.AsSpan(targetStack), 3))
            {
                expandingFlags |= ExpandingFlags.Target;
            }
        }
        var saveReliabilityFlags = c.reliabilityFlags;
        c.reliabilityFlags = 0;
        Ternary result;
        Action tracePop = null;
        try
        {
            if (expandingFlags == ExpandingFlags.Both)
            {
                var tr = c.tracer;
                if (tr != null)
                {
                    tr.Instant(Phase.CheckTypes, "recursiveTypeRelatedTo_DepthLimit", new Dictionary<string, object> { ["sourceId"] = source.id, ["targetId"] = target.id, ["depth"] = len(sourceStack), ["targetDepth"] = len(targetStack) });
                }
                result = Ternary.Maybe;
            }
            else
            {
                var tr = c.tracer;
                if (tr != null)
                {
                    // Go: defer tr.Push(...)() runs the pop when recursiveTypeRelatedTo returns.
                    tracePop = tr.Push(Phase.CheckTypes, "structuredTypeRelatedTo", new Dictionary<string, object> { ["sourceId"] = source.id, ["targetId"] = target.id }, false);
                }
                result = structuredTypeRelatedTo(source, target, reportErrors, intersectionState);
            }
            var propagatingVarianceFlags = c.reliabilityFlags;
            c.reliabilityFlags |= saveReliabilityFlags;
            if ((recursionFlags & RecursionFlags.Source) != 0)
            {
                sourceStack.RemoveAt(sourceStack.Count - 1);
            }
            if ((recursionFlags & RecursionFlags.Target) != 0)
            {
                targetStack.RemoveAt(targetStack.Count - 1);
            }
            expandingFlags = saveExpandingFlags;
            if (result != Ternary.False)
            {
                if (result == Ternary.True || (len(sourceStack) == 0 && len(targetStack) == 0))
                {
                    if (result == Ternary.True || result == Ternary.Maybe)
                    {
                        // If result is definitely true, record all maybe keys as having succeeded. Also, record Ternary.Maybe
                        // results as having succeeded once we reach depth 0, but never record Ternary.Unknown results.
                        resetMaybeStack(maybeStart, propagatingVarianceFlags, true);
                    }
                    else
                    {
                        resetMaybeStack(maybeStart, propagatingVarianceFlags, false);
                    }
                }
                // Note: it's intentional that we don't reset in the else case;
                // we leave them on the stack such that when we hit depth zero
                // above, we can report all of them as successful.
            }
            else
            {
                // A false result goes straight into global cache (when something is false under
                // assumptions it will also be false without assumptions)
                relation.set(id, RelationComparisonResult.Failed | propagatingVarianceFlags);
                relationCount--;
                resetMaybeStack(maybeStart, propagatingVarianceFlags, false);
            }
            return result;
        }
        finally
        {
            tracePop?.Invoke();
        }
    }

    internal void resetMaybeStack(int maybeStart, RelationComparisonResult propagatingVarianceFlags, bool markAllAsSucceeded)
    {
        for (var i = maybeStart; i < len(maybeKeys); i++)
        {
            maybeKeysSet.Delete(maybeKeys[i]);
            if (markAllAsSucceeded)
            {
                relation.set(maybeKeys[i], RelationComparisonResult.Succeeded | propagatingVarianceFlags);
                relationCount--;
            }
        }
        if (maybeKeys != null)
        {
            maybeKeys.RemoveRange(maybeStart, maybeKeys.Count - maybeStart);
        }
    }

    internal errorState getErrorState() => new errorState
    {
        errorChain = errorChain,
        relatedInfo = relatedInfo?.ToArray(), // Go: saves the slice header; restoring yields the saved prefix
    };

    internal void restoreErrorState(errorState e)
    {
        errorChain = e.errorChain;
        relatedInfo = e.relatedInfo == null ? null : new List<Diagnostic>(e.relatedInfo);
    }

    internal Ternary structuredTypeRelatedTo(Type source, Type target, bool reportErrors, IntersectionState intersectionState)
    {
        var saveErrorState = getErrorState();
        var result = structuredTypeRelatedToWorker(source, target, reportErrors, intersectionState);
        if (relation != c.identityRelation)
        {
            // The combined constraint of an intersection type is the intersection of the constraints of
            // the constituents. When an intersection type contains instantiable types with union type
            // constraints, there are situations where we need to examine the combined constraint. One is
            // when the target is a union type. Another is when the intersection contains types belonging
            // to one of the disjoint domains. For example, given type variables T and U, each with the
            // constraint 'string | number', the combined constraint of 'T & U' is 'string | number' and
            // we need to check this constraint against a union on the target side. Also, given a type
            // variable V constrained to 'string | number', 'V & number' has a combined constraint of
            // 'string & number | number & number' which reduces to just 'number'.
            // This also handles type parameters, as a type parameter with a union constraint compared against a union
            // needs to have its constraint hoisted into an intersection with said type parameter, this way
            // the type param can be compared with itself in the target (with the influence of its constraint to match other parts)
            // For example, if `T extends 1 | 2` and `U extends 2 | 3` and we compare `T & U` to `T & U & (1 | 2 | 3)`
            if (result == Ternary.False && ((source.flags & TypeFlags.Intersection) != 0 || (source.flags & TypeFlags.TypeParameter) != 0 && (target.flags & TypeFlags.Union) != 0))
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
                var constraint = c.getEffectiveConstraintOfIntersection(sourceTypes, (target.flags & TypeFlags.Union) != 0);
                if (constraint != null && everyType(constraint, t => t != source))
                {
                    // TODO: Stack errors so we get a pyramid for the "normal" comparison above, _and_ a second for this
                    result = isRelatedToEx(constraint, target, RecursionFlags.Source, false /*reportErrors*/, null /*headMessage*/, intersectionState);
                }
            }
            // When the target is an intersection we need an extra property check in order to detect nested excess
            // properties and nested weak types. The following are motivating examples that all should be errors, but
            // aren't without this extra property check:
            //
            //   let obj: { a: { x: string } } & { c: number } = { a: { x: 'hello', y: 2 }, c: 5 };  // Nested excess property
            //
            //   declare let wrong: { a: { y: string } };
            //   let weak: { a?: { x?: number } } & { c?: string } = wrong;  // Nested weak object type
            //
            if (result != Ternary.False && (intersectionState & IntersectionState.Target) == 0 && (target.flags & TypeFlags.Intersection) != 0 && !c.isGenericObjectType(target) && (source.flags & (TypeFlags.Object | TypeFlags.Intersection)) != 0)
            {
                result &= propertiesRelatedTo(source, target, reportErrors, new Set<string>() /*excludedProperties*/, false /*optionalsOnly*/, IntersectionState.None);
                if (result != 0 && isObjectLiteralType(source) && (source.objectFlags & ObjectFlags.FreshLiteral) != 0)
                {
                    result &= indexSignaturesRelatedTo(source, target, false /*sourceIsPrimitive*/, reportErrors, IntersectionState.None);
                }
            }
            // When the source is an intersection we need an extra check of any optional properties in the target to
            // detect possible mismatched property types. For example:
            //
            //   function foo<T extends object>(x: { a?: string }, y: T & { a: boolean }) {
            //     x = y;  // Mismatched property in source intersection
            //   }
            //
            else if (result != 0 && c.isNonGenericObjectType(target) && !c.isArrayOrTupleType(target) && isSourceIntersectionNeedingExtraCheck(source, target))
            {
                result &= propertiesRelatedTo(source, target, reportErrors, new Set<string>() /*excludedProperties*/, true /*optionalsOnly*/, intersectionState);
            }
        }
        if (result != Ternary.False)
        {
            restoreErrorState(saveErrorState);
        }
        return result;
    }

    internal bool isSourceIntersectionNeedingExtraCheck(Type source, Type target) =>
        (source.flags & TypeFlags.Intersection) != 0 && (c.getApparentType(source).flags & TypeFlags.StructuredType) != 0 &&
        !CoreUtil.Some(source.Types(), t => t == target || (t.objectFlags & ObjectFlags.NonInferrableType) != 0);

    // relateVariances relates type arguments according to the given variances. The boolean result
    // reports whether the returned Ternary is final; otherwise a structural comparison should follow.
    internal (Ternary, bool) relateVariances(Type[] sourceTypeArguments, Type[] targetTypeArguments, VarianceFlags[] variances, bool reportErrors, IntersectionState intersectionState, errorState saveErrorState, StrongBox<bool> varianceCheckFailed, StrongBox<ErrorChain> originalErrorChain)
    {
        var result = typeArgumentsRelatedTo(sourceTypeArguments, targetTypeArguments, variances, reportErrors, intersectionState);
        if (result != Ternary.False)
        {
            return (result, true);
        }
        if (CoreUtil.Some(variances, static v => (v & VarianceFlags.AllowsStructuralFallback) != 0))
        {
            // If some type parameter was `Unmeasurable` or `Unreliable`, and we couldn't pass by assuming it was identical, then we
            // have to allow a structural fallback check
            // We elide the variance-based error elaborations, since those might not be too helpful, since we'll potentially
            // be assuming identity of the type parameter.
            originalErrorChain.Value = null;
            restoreErrorState(saveErrorState);
            return (Ternary.False, false);
        }
        var allowStructuralFallback = c.hasCovariantVoidArgument(targetTypeArguments, variances);
        varianceCheckFailed.Value = !allowStructuralFallback;
        // The type arguments did not relate appropriately, but it may be because we have no variance
        // information (in which case typeArgumentsRelatedTo defaulted to covariance for all type
        // arguments). It might also be the case that the target type has a 'void' type argument for
        // a covariant type parameter that is only used in return positions within the generic type
        // (in which case any type argument is permitted on the source side). In those cases we proceed
        // with a structural comparison. Otherwise, we know for certain the instantiations aren't
        // related and we can return here.
        if (len(variances) != 0 && !allowStructuralFallback)
        {
            // In some cases generic types that are covariant in regular type checking mode become
            // invariant in --strictFunctionTypes mode because one or more type parameters are used in
            // both co- and contravariant positions. In order to make it easier to diagnose *why* such
            // types are invariant, if any of the type parameters are invariant we reset the reported
            // errors and instead force a structural comparison (which will include elaborations that
            // reveal the reason).
            // We can switch on `reportErrors` here, since varianceCheckFailed guarantees we return `False`,
            // we can return `False` early here to skip calculating the structural error message we don't need.
            if (varianceCheckFailed.Value && !(reportErrors && CoreUtil.Some(variances, static v => (v & VarianceFlags.VarianceMask) == VarianceFlags.Invariant)))
            {
                return (Ternary.False, true);
            }
            // We remember the original error information so we can restore it in case the structural
            // comparison unexpectedly succeeds. This can happen when the structural comparison result
            // is a Ternary.Maybe for example caused by the recursion depth limiter.
            originalErrorChain.Value = errorChain;
            restoreErrorState(saveErrorState);
        }
        return (Ternary.False, false);
    }
}

public sealed partial class Relater
{
    internal Ternary structuredTypeRelatedToWorker(Type source, Type target, bool reportErrors, IntersectionState intersectionState)
    {
        Ternary result = Ternary.False;
        var varianceCheckFailed = false;
        ErrorChain originalErrorChain = null;
        var saveErrorState = getErrorState();
        if (relation == c.identityRelation)
        {
            // We've already checked that source.flags and target.flags are identical
            if ((source.flags & TypeFlags.UnionOrIntersection) != 0)
            {
                var result0 = eachTypeRelatedToSomeType(source, target);
                if (result0 != Ternary.False)
                {
                    result0 &= eachTypeRelatedToSomeType(target, source);
                }
                return result0;
            }
            else if ((source.flags & TypeFlags.Index) != 0)
            {
                return isRelatedTo(source.Target(), target.Target(), RecursionFlags.Both, false /*reportErrors*/);
            }
            else if ((source.flags & TypeFlags.IndexedAccess) != 0)
            {
                result = isRelatedTo(source.AsIndexedAccessType().objectType, target.AsIndexedAccessType().objectType, RecursionFlags.Both, false /*reportErrors*/);
                if (result != Ternary.False)
                {
                    result &= isRelatedTo(source.AsIndexedAccessType().indexType, target.AsIndexedAccessType().indexType, RecursionFlags.Both, false /*reportErrors*/);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
            else if ((source.flags & TypeFlags.Conditional) != 0)
            {
                if (source.AsConditionalType().root.isDistributive == target.AsConditionalType().root.isDistributive)
                {
                    var s = c.getNonDistributedConditionalType(source);
                    var t = c.getNonDistributedConditionalType(target);
                    result = isRelatedTo(s.AsConditionalType().checkType, t.AsConditionalType().checkType, RecursionFlags.Both, false /*reportErrors*/);
                    if (result != Ternary.False)
                    {
                        result &= isRelatedTo(s.AsConditionalType().extendsType, t.AsConditionalType().extendsType, RecursionFlags.Both, false /*reportErrors*/);
                        if (result != Ternary.False)
                        {
                            result &= isRelatedTo(c.getTrueTypeFromConditionalType(s), c.getTrueTypeFromConditionalType(t), RecursionFlags.Both, false /*reportErrors*/);
                            if (result != Ternary.False)
                            {
                                result &= isRelatedTo(c.getFalseTypeFromConditionalType(s), c.getFalseTypeFromConditionalType(t), RecursionFlags.Both, false /*reportErrors*/);
                                if (result != Ternary.False)
                                {
                                    return result;
                                }
                            }
                        }
                    }
                }
            }
            else if ((source.flags & TypeFlags.Substitution) != 0)
            {
                result = isRelatedTo(source.AsSubstitutionType().baseType, target.AsSubstitutionType().baseType, RecursionFlags.Both, false /*reportErrors*/);
                if (result != Ternary.False)
                {
                    result &= isRelatedTo(source.AsSubstitutionType().constraint, target.AsSubstitutionType().constraint, RecursionFlags.Both, false /*reportErrors*/);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
            else if ((source.flags & TypeFlags.TemplateLiteral) != 0)
            {
                if (CoreUtil.SliceEqual<string>(source.AsTemplateLiteralType().texts, target.AsTemplateLiteralType().texts))
                {
                    result = Ternary.True;
                    var sourceTypes = source.AsTemplateLiteralType().types;
                    for (var i = 0; i < sourceTypes.Length; i++)
                    {
                        var targetType = target.AsTemplateLiteralType().types[i];
                        result &= isRelatedTo(sourceTypes[i], targetType, RecursionFlags.Both, false /*reportErrors*/);
                        if (result == Ternary.False)
                        {
                            return result;
                        }
                    }
                    return result;
                }
            }
            else if ((source.flags & TypeFlags.StringMapping) != 0)
            {
                if (source.AsStringMappingType().Symbol() == target.AsStringMappingType().Symbol())
                {
                    return isRelatedTo(source.AsStringMappingType().target, target.AsStringMappingType().target, RecursionFlags.Both, false /*reportErrors*/);
                }
            }
            if ((source.flags & TypeFlags.Object) == 0)
            {
                return Ternary.False;
            }
        }
        else if ((source.flags & TypeFlags.UnionOrIntersection) != 0 || (target.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            result = unionOrIntersectionRelatedTo(source, target, reportErrors, intersectionState);
            if (result != Ternary.False)
            {
                return result;
            }
            // The ordered decomposition above doesn't handle all cases. Specifically, we also need to handle:
            // Source is instantiable (e.g. source has union or intersection constraint).
            // Source is an object, target is a union (e.g. { a, b: boolean } <=> { a, b: true } | { a, b: false }).
            // Source is an intersection, target is an object (e.g. { a } & { b } <=> { a, b }).
            // Source is an intersection, target is a union (e.g. { a } & { b: boolean } <=> { a, b: true } | { a, b: false }).
            // Source is an intersection, target instantiable (e.g. string & { tag } <=> T["a"] constrained to string & { tag }).
            if (!((source.flags & TypeFlags.Instantiable) != 0 ||
                (source.flags & TypeFlags.Object) != 0 && (target.flags & TypeFlags.Union) != 0 ||
                (source.flags & TypeFlags.Intersection) != 0 && (target.flags & (TypeFlags.Object | TypeFlags.Union | TypeFlags.Instantiable)) != 0))
            {
                return Ternary.False;
            }
        }
        // We limit alias variance probing to only object and conditional types since their alias behavior
        // is more predictable than other, interned types, which may or may not have an alias depending on
        // the order in which things were checked.
        if ((source.flags & (TypeFlags.Object | TypeFlags.Conditional)) != 0 && source.alias != null && len(source.alias.typeArguments) != 0 &&
            target.alias != null && source.alias.symbol == target.alias.symbol && !(c.isMarkerType(source) || c.isMarkerType(target)))
        {
            var variances = c.getAliasVariances(source.alias.symbol);
            if (len(variances) == 0)
            {
                return Ternary.Unknown;
            }
            var @params = c.typeAliasLinks.Get(source.alias.symbol).typeParameters;
            var minParams = c.getMinTypeArgumentCount(@params);
            var nodeIsInJsFile = AstUtil.IsInJSFile(source.alias.symbol.ValueDeclaration());
            var sourceTypes = c.fillMissingTypeArguments(source.alias.typeArguments, @params, minParams, nodeIsInJsFile);
            var targetTypes = c.fillMissingTypeArguments(target.alias.typeArguments, @params, minParams, nodeIsInJsFile);
            var varianceCheckFailedBox = new StrongBox<bool>(varianceCheckFailed);
            var originalErrorChainBox = new StrongBox<ErrorChain>(originalErrorChain);
            var (varianceResult, ok) = relateVariances(sourceTypes, targetTypes, variances, reportErrors, intersectionState, saveErrorState, varianceCheckFailedBox, originalErrorChainBox);
            varianceCheckFailed = varianceCheckFailedBox.Value;
            originalErrorChain = originalErrorChainBox.Value;
            if (ok)
            {
                return varianceResult;
            }
        }
        // For a generic type T and a type U that is assignable to T, [...U] is assignable to T, U is assignable to readonly [...T],
        // and U is assignable to [...T] when U is constrained to a mutable array or tuple type.
        if (isSingleElementGenericTupleType(source) && !source.TargetTupleType().@readonly)
        {
            result = isRelatedTo(c.getTypeArguments(source)[0], target, RecursionFlags.Source, false /*reportErrors*/);
            if (result != Ternary.False)
            {
                return result;
            }
        }
        if (isSingleElementGenericTupleType(target) && (target.TargetTupleType().@readonly || c.isMutableArrayOrTuple(c.getBaseConstraintOrType(source))))
        {
            result = isRelatedTo(source, c.getTypeArguments(target)[0], RecursionFlags.Target, false /*reportErrors*/);
            if (result != Ternary.False)
            {
                return result;
            }
        }
        if ((target.flags & TypeFlags.TypeParameter) != 0)
        {
            // A source type { [P in Q]: X } is related to a target type T if keyof T is related to Q and X is related to T[Q].
            if ((source.objectFlags & ObjectFlags.Mapped) != 0 && source.AsMappedType().declaration.NameType == null && isRelatedTo(c.getIndexType(target), c.getConstraintTypeFromMappedType(source), RecursionFlags.Both, false) != Ternary.False)
            {
                if ((getMappedTypeModifiers(source) & MappedTypeModifiers.IncludeOptional) == 0)
                {
                    var templateType = c.getTemplateTypeFromMappedType(source);
                    var indexedAccessType = c.getIndexedAccessType(target, c.getTypeParameterFromMappedType(source));
                    result = isRelatedTo(templateType, indexedAccessType, RecursionFlags.Both, reportErrors);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
            if (relation == c.comparableRelation && (source.flags & TypeFlags.TypeParameter) != 0)
            {
                // This is a carve-out in comparability to essentially forbid comparing a type parameter with another type parameter
                // unless one extends the other. (Remember: comparability is mostly bidirectional!)
                var constraint = c.getConstraintOfTypeParameter(source);
                if (constraint != null && someType(constraint, static ct => (ct.flags & TypeFlags.TypeParameter) != 0))
                {
                    return isRelatedTo(constraint, target, RecursionFlags.Source, false /*reportErrors*/);
                }
                return Ternary.False;
            }
        }
        else if ((target.flags & TypeFlags.IndexedAccess) != 0)
        {
            if ((source.flags & TypeFlags.IndexedAccess) != 0)
            {
                // Relate components directly before falling back to constraint relationships
                // A type S[K] is related to a type T[J] if S is related to T and K is related to J.
                result = isRelatedTo(source.AsIndexedAccessType().objectType, target.AsIndexedAccessType().objectType, RecursionFlags.Both, reportErrors);
                if (result != Ternary.False)
                {
                    result &= isRelatedTo(source.AsIndexedAccessType().indexType, target.AsIndexedAccessType().indexType, RecursionFlags.Both, reportErrors);
                }
                if (result != Ternary.False)
                {
                    return result;
                }
                if (reportErrors)
                {
                    originalErrorChain = errorChain;
                }
            }
            // A type S is related to a type T[K] if S is related to C, where C is the base
            // constraint of T[K] for writing.
            if (relation == c.assignableRelation || relation == c.comparableRelation)
            {
                var objectType = target.AsIndexedAccessType().objectType;
                var indexType = target.AsIndexedAccessType().indexType;
                var baseObjectType = c.getBaseConstraintOrType(objectType);
                var baseIndexType = c.getBaseConstraintOrType(indexType);
                if (!c.isGenericObjectType(baseObjectType) && !c.isGenericIndexType(baseIndexType))
                {
                    var accessFlags = AccessFlags.Writing | CoreUtil.IfElse(baseObjectType != objectType, AccessFlags.NoIndexSignatures, (AccessFlags)0);
                    var constraint = c.getIndexedAccessTypeOrUndefined(baseObjectType, baseIndexType, accessFlags, null, null);
                    if (constraint != null)
                    {
                        if (reportErrors && originalErrorChain != null)
                        {
                            // create a new chain for the constraint error
                            restoreErrorState(saveErrorState);
                        }
                        result = isRelatedToEx(source, constraint, RecursionFlags.Target, reportErrors, null /*headMessage*/, intersectionState);
                        if (result != Ternary.False)
                        {
                            return result;
                        }
                        // prefer the shorter chain of the constraint comparison chain, and the direct comparison chain
                        if (reportErrors && originalErrorChain != null && errorChain != null)
                        {
                            if (chainDepth(originalErrorChain) <= chainDepth(errorChain))
                            {
                                errorChain = originalErrorChain;
                            }
                        }
                    }
                }
            }
            if (reportErrors)
            {
                originalErrorChain = null;
            }
        }
        else if ((target.flags & TypeFlags.Index) != 0)
        {
            var targetType = target.AsIndexType().target;
            // A keyof S is related to a keyof T if T is related to S.
            if ((source.flags & TypeFlags.Index) != 0)
            {
                result = isRelatedTo(targetType, source.AsIndexType().target, RecursionFlags.Both, false /*reportErrors*/);
                if (result != Ternary.False)
                {
                    return result;
                }
            }
            if (isTupleType(targetType))
            {
                // An index type can have a tuple type target when the tuple type contains variadic elements.
                // Check if the source is related to the known keys of the tuple type.
                result = isRelatedTo(source, c.getKnownKeysOfTupleType(targetType), RecursionFlags.Target, reportErrors);
                if (result != Ternary.False)
                {
                    return result;
                }
            }
            else
            {
                // A type S is assignable to keyof T if S is assignable to keyof C, where C is the
                // simplified form of T or, if T doesn't simplify, the constraint of T.
                var constraint = c.getSimplifiedTypeOrConstraint(targetType);
                if (constraint != null)
                {
                    // We require Ternary.True here such that circular constraints don't cause
                    // false positives. For example, given 'T extends { [K in keyof T]: string }',
                    // 'keyof T' has itself as its constraint and produces a Ternary.Maybe when
                    // related to other types.
                    if (isRelatedTo(source, c.getIndexTypeEx(constraint, target.AsIndexType().indexFlags | IndexFlags.NoReducibleCheck), RecursionFlags.Target, reportErrors) == Ternary.True)
                    {
                        return Ternary.True;
                    }
                }
                else if (c.isGenericMappedType(targetType))
                {
                    // generic mapped types that don't simplify or have a constraint still have a very simple set of keys we can compare against
                    // - their nameType or constraintType.
                    // In many ways, this comparison is a deferred version of what `getIndexTypeForMappedType` does to actually resolve the keys for _non_-generic types
                    var nameType = c.getNameTypeFromMappedType(targetType);
                    var constraintType = c.getConstraintTypeFromMappedType(targetType);
                    Type targetKeys;
                    if (nameType != null && c.isMappedTypeWithKeyofConstraintDeclaration(targetType))
                    {
                        // we need to get the apparent mappings and union them with the generic mappings, since some properties may be
                        // missing from the `constraintType` which will otherwise be mapped in the object
                        var mappedKeys = c.getApparentMappedTypeKeys(nameType, targetType);
                        // We still need to include the non-apparent (and thus still generic) keys in the target side of the comparison (in case they're in the source side)
                        targetKeys = c.getUnionType([mappedKeys, nameType]);
                    }
                    else if (nameType != null)
                    {
                        targetKeys = nameType;
                    }
                    else
                    {
                        targetKeys = constraintType;
                    }
                    if (isRelatedTo(source, targetKeys, RecursionFlags.Target, reportErrors) == Ternary.True)
                    {
                        return Ternary.True;
                    }
                }
            }
        }
        else if ((target.flags & TypeFlags.Conditional) != 0)
        {
            // If we reach 10 levels of nesting for the same conditional type, assume it is an infinitely expanding recursive
            // conditional type and bail out with a Ternary.Maybe result.
            if (c.isDeeplyNestedType_span(target, CollectionsMarshal.AsSpan(targetStack), 10))
            {
                return Ternary.Maybe;
            }
            var ct = target.AsConditionalType();
            // We check for a relationship to a conditional type target only when the conditional type has no
            // 'infer' positions, is not distributive or is distributive but doesn't reference the check type
            // parameter in either of the result types, and the source isn't an instantiation of the same
            // conditional type (as happens when computing variance).
            if (ct.root.inferTypeParameters == null && !c.isDistributionDependent(ct.root) && !((source.flags & TypeFlags.Conditional) != 0 && source.AsConditionalType().root == ct.root))
            {
                // Check if the conditional is always true or always false but still deferred for distribution purposes.
                var skipTrue = !c.isTypeAssignableTo(c.getPermissiveInstantiation(ct.checkType), c.getPermissiveInstantiation(ct.extendsType));
                var skipFalse = !skipTrue && c.isTypeAssignableTo(c.getRestrictiveInstantiation(ct.checkType), c.getRestrictiveInstantiation(ct.extendsType));
                // TODO: Find a nice way to include potential conditional type breakdowns in error output, if they seem good (they usually don't)
                if (skipTrue)
                {
                    result = Ternary.True;
                }
                else
                {
                    result = isRelatedToEx(source, c.getTrueTypeFromConditionalType(target), RecursionFlags.Target, false /*reportErrors*/, null /*headMessage*/, intersectionState);
                }
                if (result != Ternary.False)
                {
                    if (skipFalse)
                    {
                        result &= Ternary.True;
                    }
                    else
                    {
                        result &= isRelatedToEx(source, c.getFalseTypeFromConditionalType(target), RecursionFlags.Target, false /*reportErrors*/, null /*headMessage*/, intersectionState);
                    }
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
        }
        else if ((target.flags & TypeFlags.TemplateLiteral) != 0)
        {
            if ((source.flags & TypeFlags.TemplateLiteral) != 0)
            {
                if (relation == c.comparableRelation)
                {
                    if (c.templateLiteralTypesDefinitelyUnrelated(source.AsTemplateLiteralType(), target.AsTemplateLiteralType()))
                    {
                        return Ternary.False;
                    }
                    return Ternary.True;
                }
                // Report unreliable variance for type variables referenced in template literal type placeholders.
                // For example, `foo-${number}` is related to `foo-${string}` even though number isn't related to string.
                c.instantiateType(source, c.reportUnreliableMapper);
            }
            if (c.isTypeMatchedByTemplateLiteralType(source, target.AsTemplateLiteralType(), isRelatedToWorker))
            {
                return Ternary.True;
            }
        }
        else if ((target.flags & TypeFlags.StringMapping) != 0)
        {
            if ((source.flags & TypeFlags.StringMapping) == 0)
            {
                if (c.isMemberOfStringMapping(source, target))
                {
                    return Ternary.True;
                }
            }
        }
        else if (c.isGenericMappedType(target) && relation != c.identityRelation)
        {
            // Check if source type `S` is related to target type `{ [P in Q]: T }` or `{ [P in Q as R]: T}`.
            var keysRemapped = target.AsMappedType().declaration.NameType != null;
            var templateType = c.getTemplateTypeFromMappedType(target);
            var modifiers = getMappedTypeModifiers(target);
            if ((modifiers & MappedTypeModifiers.ExcludeOptional) == 0)
            {
                // If the mapped type has shape `{ [P in Q]: T[P] }`,
                // source `S` is related to target if `T` = `S`, i.e. `S` is related to `{ [P in Q]: S[P] }`.
                if (!keysRemapped && (templateType.flags & TypeFlags.IndexedAccess) != 0 && templateType.AsIndexedAccessType().objectType == source && templateType.AsIndexedAccessType().indexType == c.getTypeParameterFromMappedType(target))
                {
                    return Ternary.True;
                }
                if (!c.isGenericMappedType(source))
                {
                    // If target has shape `{ [P in Q as R]: T}`, then its keys have type `R`.
                    // If target has shape `{ [P in Q]: T }`, then its keys have type `Q`.
                    Type targetKeys;
                    if (keysRemapped)
                    {
                        targetKeys = c.getNameTypeFromMappedType(target);
                    }
                    else
                    {
                        targetKeys = c.getConstraintTypeFromMappedType(target);
                    }
                    // Type of the keys of source type `S`, i.e. `keyof S`.
                    var sourceKeys = c.getIndexTypeEx(source, IndexFlags.NoIndexSignatures);
                    var includeOptional = (modifiers & MappedTypeModifiers.IncludeOptional) != 0;
                    Type filteredByApplicability = null;
                    if (includeOptional)
                    {
                        filteredByApplicability = c.intersectTypes(targetKeys, sourceKeys);
                    }
                    // A source type `S` is related to a target type `{ [P in Q]: T }` if `Q` is related to `keyof S` and `S[Q]` is related to `T`.
                    // A source type `S` is related to a target type `{ [P in Q as R]: T }` if `R` is related to `keyof S` and `S[R]` is related to `T.
                    // A source type `S` is related to a target type `{ [P in Q]?: T }` if some constituent `Q'` of `Q` is related to `keyof S` and `S[Q']` is related to `T`.
                    // A source type `S` is related to a target type `{ [P in Q as R]?: T }` if some constituent `R'` of `R` is related to `keyof S` and `S[R']` is related to `T`.
                    if (includeOptional && (filteredByApplicability.flags & TypeFlags.Never) == 0 || !includeOptional && isRelatedTo(targetKeys, sourceKeys, RecursionFlags.Both, false) != Ternary.False)
                    {
                        var templateType2 = c.getTemplateTypeFromMappedType(target);
                        var typeParameter = c.getTypeParameterFromMappedType(target);
                        // Fastpath: When the template type has the form `Obj[P]` where `P` is the mapped type parameter, directly compare source `S` with `Obj`
                        // to avoid creating the (potentially very large) number of new intermediate types made by manufacturing `S[P]`.
                        var nonNullComponent = c.extractTypesOfKind(templateType2, ~TypeFlags.Nullable);
                        if (!keysRemapped && (nonNullComponent.flags & TypeFlags.IndexedAccess) != 0 && nonNullComponent.AsIndexedAccessType().indexType == typeParameter)
                        {
                            result = isRelatedTo(source, nonNullComponent.AsIndexedAccessType().objectType, RecursionFlags.Target, reportErrors);
                            if (result != Ternary.False)
                            {
                                return result;
                            }
                        }
                        else
                        {
                            // We need to compare the type of a property on the source type `S` to the type of the same property on the target type,
                            // so we need to construct an indexing type representing a property, and then use indexing type to index the source type for comparison.
                            // If the target type has shape `{ [P in Q]: T }`, then a property of the target has type `P`.
                            // If the target type has shape `{ [P in Q]?: T }`, then a property of the target has type `P`,
                            // but the property is optional, so we only want to compare properties `P` that are common between `keyof S` and `Q`.
                            // If the target type has shape `{ [P in Q as R]: T }`, then a property of the target has type `R`.
                            // If the target type has shape `{ [P in Q as R]?: T }`, then a property of the target has type `R`,
                            // but the property is optional, so we only want to compare properties `R` that are common between `keyof S` and `R`.
                            var indexingType = typeParameter;
                            if (keysRemapped)
                            {
                                indexingType = CoreUtil.OrElse(filteredByApplicability, targetKeys);
                            }
                            else if (filteredByApplicability != null)
                            {
                                indexingType = c.getIntersectionType([filteredByApplicability, typeParameter]);
                            }
                            var indexedAccessType = c.getIndexedAccessType(source, indexingType);
                            // Compare `S[indexingType]` to `T`, where `T` is the type of a property of the target type.
                            result = isRelatedTo(indexedAccessType, templateType2, RecursionFlags.Both, reportErrors);
                            if (result != Ternary.False)
                            {
                                return result;
                            }
                        }
                    }
                    originalErrorChain = errorChain;
                    restoreErrorState(saveErrorState);
                }
            }
        }
        if ((source.flags & TypeFlags.TypeVariable) != 0)
        {
            // IndexedAccess comparisons are handled above in the `target.flags&TypeFlagsIndexedAccess` branch
            if ((source.flags & TypeFlags.IndexedAccess) == 0 || (target.flags & TypeFlags.IndexedAccess) == 0)
            {
                var constraint = c.getConstraintOfType(source);
                if (constraint == null)
                {
                    constraint = c.unknownType;
                }
                // hi-speed no-this-instantiation check (less accurate, but avoids costly `this`-instantiation when the constraint will suffice), see #28231 for report on why this is needed
                result = isRelatedToEx(constraint, target, RecursionFlags.Source, false /*reportErrors*/, null /*headMessage*/, intersectionState);
                if (result != Ternary.False)
                {
                    return result;
                }
                var constraintWithThis = c.getTypeWithThisArgument(constraint, source, false /*needApparentType*/);
                result = isRelatedToEx(constraintWithThis, target, RecursionFlags.Source, reportErrors && constraint != c.unknownType && (target.flags & source.flags & TypeFlags.TypeParameter) == 0, null /*headMessage*/, intersectionState);
                if (result != Ternary.False)
                {
                    return result;
                }
                if (c.isMappedTypeGenericIndexedAccess(source))
                {
                    // For an indexed access type { [P in K]: E}[X], above we have already explored an instantiation of E with X
                    // substituted for P. We also want to explore type { [P in K]: E }[C], where C is the constraint of X.
                    var indexConstraint = c.getConstraintOfType(source.AsIndexedAccessType().indexType);
                    if (indexConstraint != null)
                    {
                        result = isRelatedTo(c.getIndexedAccessType(source.AsIndexedAccessType().objectType, indexConstraint), target, RecursionFlags.Source, reportErrors);
                        if (result != Ternary.False)
                        {
                            return result;
                        }
                    }
                }
            }
        }
        else if ((source.flags & TypeFlags.Index) != 0)
        {
            var isDeferredMappedIndex = c.shouldDeferIndexType(source.AsIndexType().target, source.AsIndexType().indexFlags) && (source.AsIndexType().target.objectFlags & ObjectFlags.Mapped) != 0;
            result = isRelatedTo(c.stringNumberSymbolType, target, RecursionFlags.Source, reportErrors && !isDeferredMappedIndex);
            if (result != Ternary.False)
            {
                return result;
            }
            if (isDeferredMappedIndex)
            {
                var mappedType = source.AsIndexType().target;
                var nameType = c.getNameTypeFromMappedType(mappedType);
                // Unlike on the target side, on the source side we do *not* include the generic part of the `nameType`, since that comes from a
                // (potentially anonymous) mapped type local type parameter, so that'd never assign outside the mapped type body, but we still want to
                // allow assignments of index types of identical (or similar enough) mapped types.
                // eg, `keyof {[X in keyof A]: Obj[X]}` should be assignable to `keyof {[Y in keyof A]: Tup[Y]}` because both map over the same set of keys (`keyof A`).
                // Without this source-side breakdown, a `keyof {[X in keyof A]: Obj[X]}` style type won't be assignable to anything except itself, which is much too strict.
                Type sourceMappedKeys;
                if (nameType != null && c.isMappedTypeWithKeyofConstraintDeclaration(mappedType))
                {
                    sourceMappedKeys = c.getApparentMappedTypeKeys(nameType, mappedType);
                }
                else if (nameType != null)
                {
                    sourceMappedKeys = nameType;
                }
                else
                {
                    sourceMappedKeys = c.getConstraintTypeFromMappedType(mappedType);
                }
                result = isRelatedTo(sourceMappedKeys, target, RecursionFlags.Source, reportErrors);
                if (result != Ternary.False)
                {
                    return result;
                }
            }
        }
        else if ((source.flags & TypeFlags.Conditional) != 0)
        {
            // If we reach 10 levels of nesting for the same conditional type, assume it is an infinitely expanding recursive
            // conditional type and bail out with a Ternary.Maybe result.
            if (c.isDeeplyNestedType_span(source, CollectionsMarshal.AsSpan(sourceStack), 10))
            {
                return Ternary.Maybe;
            }
            if ((target.flags & TypeFlags.Conditional) != 0)
            {
                // The constituent types of an uninstantiated distributive conditional type reference the distributed
                // form of the check type parameter. Normalize both sides to their non-distributed form such that the
                // comparison doesn't depend on whether either side has been instantiated.
                var s = c.getNonDistributedConditionalType(source);
                var t = c.getNonDistributedConditionalType(target);
                // Two conditional types 'T1 extends U1 ? X1 : Y1' and 'T2 extends U2 ? X2 : Y2' are related if
                // one of T1 and T2 is related to the other, U1 and U2 are identical types, X1 is related to X2,
                // and Y1 is related to Y2.
                var sourceParams = s.AsConditionalType().root.inferTypeParameters;
                var sourceExtends = s.AsConditionalType().extendsType;
                TypeMapper mapper = null;
                if (len(sourceParams) != 0)
                {
                    // If the source has infer type parameters, we instantiate them in the context of the target
                    var ctx = c.newInferenceContext(sourceParams, null /*signature*/, InferenceFlags.None, isRelatedToWorker);
                    c.inferTypes(ctx.inferences, t.AsConditionalType().extendsType, sourceExtends, InferencePriority.NoConstraints | InferencePriority.AlwaysStrict, false);
                    sourceExtends = c.instantiateType(sourceExtends, ctx.mapper);
                    mapper = ctx.mapper;
                }
                if (c.isTypeIdenticalTo(sourceExtends, t.AsConditionalType().extendsType) && (isRelatedTo(s.AsConditionalType().checkType, t.AsConditionalType().checkType, RecursionFlags.Both, false) != 0 || isRelatedTo(t.AsConditionalType().checkType, s.AsConditionalType().checkType, RecursionFlags.Both, false) != 0))
                {
                    result = isRelatedTo(c.instantiateType(c.getTrueTypeFromConditionalType(s), mapper), c.getTrueTypeFromConditionalType(t), RecursionFlags.Both, reportErrors);
                    if (result != Ternary.False)
                    {
                        result &= isRelatedTo(c.getFalseTypeFromConditionalType(s), c.getFalseTypeFromConditionalType(t), RecursionFlags.Both, reportErrors);
                    }
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
            // conditionals can be related to one another via normal constraint, as, eg, `A extends B ? O : never` should be assignable to `O`
            // when `O` is a conditional (`never` is trivially assignable to `O`, as is `O`!).
            var defaultConstraint = c.getDefaultConstraintOfConditionalType(source);
            if (defaultConstraint != null)
            {
                result = isRelatedTo(defaultConstraint, target, RecursionFlags.Source, reportErrors);
                if (result != Ternary.False)
                {
                    return result;
                }
            }
            // conditionals aren't related to one another via distributive constraint as it is much too inaccurate and allows way
            // more assignments than are desirable (since it maps the source check type to its constraint, it loses information).
            if ((target.flags & TypeFlags.Conditional) == 0 && c.hasNonCircularBaseConstraint(source))
            {
                var distributiveConstraint = c.getConstraintOfDistributiveConditionalType(source);
                if (distributiveConstraint != null)
                {
                    restoreErrorState(saveErrorState);
                    result = isRelatedTo(distributiveConstraint, target, RecursionFlags.Source, reportErrors);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
        }
        else if ((source.flags & TypeFlags.TemplateLiteral) != 0 && (target.flags & TypeFlags.Object) == 0)
        {
            if ((target.flags & TypeFlags.TemplateLiteral) == 0)
            {
                var constraint = c.getBaseConstraintOfType(source);
                if (constraint != null && constraint != source)
                {
                    result = isRelatedTo(constraint, target, RecursionFlags.Source, reportErrors);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
        }
        else if ((source.flags & TypeFlags.StringMapping) != 0)
        {
            if ((target.flags & TypeFlags.StringMapping) != 0)
            {
                if (source.AsStringMappingType().symbol != target.AsStringMappingType().symbol)
                {
                    return Ternary.False;
                }
                result = isRelatedTo(source.AsStringMappingType().target, target.AsStringMappingType().target, RecursionFlags.Both, reportErrors);
                if (result != Ternary.False)
                {
                    return result;
                }
            }
            else
            {
                var constraint = c.getBaseConstraintOfType(source);
                if (constraint != null)
                {
                    result = isRelatedTo(constraint, target, RecursionFlags.Source, reportErrors);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
            }
        }
        else
        {
            // An empty object type is related to any mapped type that includes a '?' modifier.
            if (relation != c.subtypeRelation && relation != c.strictSubtypeRelation && isPartialMappedType(target) && c.isEmptyObjectType(source))
            {
                return Ternary.True;
            }
            if (c.isGenericMappedType(target))
            {
                if (c.isGenericMappedType(source))
                {
                    result = mappedTypeRelatedTo(source, target, reportErrors);
                    if (result != Ternary.False)
                    {
                        return result;
                    }
                }
                return Ternary.False;
            }
            var sourceIsPrimitive = (source.flags & TypeFlags.Primitive) != 0;
            if (relation != c.identityRelation)
            {
                source = c.getApparentType(source);
            }
            else if (c.isGenericMappedType(source))
            {
                return Ternary.False;
            }
            if ((source.objectFlags & ObjectFlags.Reference) != 0 && (target.objectFlags & ObjectFlags.Reference) != 0 && source.Target() == target.Target() && !isTupleType(source) && !c.isMarkerType(source) && !c.isMarkerType(target))
            {
                // When strictNullChecks is disabled, the element type of the empty array literal is undefinedWideningType,
                // and an empty array literal wouldn't be assignable to a `never[]` without this check.
                if (c.isEmptyArrayLiteralType(source))
                {
                    return Ternary.True;
                }
                // We have type references to the same generic type, and the type references are not marker
                // type references (which are intended by be compared structurally). Obtain the variance
                // information for the type parameters and relate the type arguments accordingly.
                var variances = c.getVariances(source.Target());
                // We return Ternary.Maybe for a recursive invocation of getVariances (signaled by emptyArray). This
                // effectively means we measure variance only from type parameter occurrences that aren't nested in
                // recursive instantiations of the generic type.
                if (len(variances) == 0)
                {
                    return Ternary.Unknown;
                }
                var varianceCheckFailedBox = new StrongBox<bool>(varianceCheckFailed);
                var originalErrorChainBox = new StrongBox<ErrorChain>(originalErrorChain);
                var (varianceResult, ok) = relateVariances(c.getTypeArguments(source), c.getTypeArguments(target), variances, reportErrors, intersectionState, saveErrorState, varianceCheckFailedBox, originalErrorChainBox);
                varianceCheckFailed = varianceCheckFailedBox.Value;
                originalErrorChain = originalErrorChainBox.Value;
                if (ok)
                {
                    return varianceResult;
                }
            }
            else if (c.isArrayType(target) && (c.isReadonlyArrayType(target) && everyType(source, c.isArrayOrTupleType) || everyType(source, isMutableTupleType)))
            {
                if (relation != c.identityRelation)
                {
                    return isRelatedTo(c.getIndexTypeOfTypeEx(source, c.numberType, c.anyType), c.getIndexTypeOfTypeEx(target, c.numberType, c.anyType), RecursionFlags.Both, reportErrors);
                }
                // By flags alone, we know that the `target` is a readonly array while the source is a normal array or tuple
                // or `target` is an array and source is a tuple - in both cases the types cannot be identical, by construction
                return Ternary.False;
            }
            else if (c.isGenericTupleType(source) && isTupleType(target) && !c.isGenericTupleType(target))
            {
                var constraint = c.getBaseConstraintOrType(source);
                if (constraint != source)
                {
                    return isRelatedTo(constraint, target, RecursionFlags.Source, reportErrors);
                }
            }
            else if ((relation == c.subtypeRelation || relation == c.strictSubtypeRelation) && c.isEmptyObjectType(target) && (target.objectFlags & ObjectFlags.FreshLiteral) != 0 && !c.isEmptyObjectType(source))
            {
                return Ternary.False;
            }
            // Even if relationship doesn't hold for unions, intersections, or generic type references,
            // it may hold in a structural comparison.
            // In a check of the form X = A & B, we will have previously checked if A relates to X or B relates
            // to X. Failing both of those we want to check if the aggregation of A and B's members structurally
            // relates to X. Thus, we include intersection types on the source side here.
            if ((source.flags & (TypeFlags.Object | TypeFlags.Intersection)) != 0 && (target.flags & TypeFlags.Object) != 0)
            {
                // Report structural errors only if we haven't reported any errors yet
                var reportStructuralErrors = reportErrors && errorChain == saveErrorState.errorChain && !sourceIsPrimitive;
                result = propertiesRelatedTo(source, target, reportStructuralErrors, new Set<string>() /*excludedProperties*/, false /*optionalsOnly*/, intersectionState);
                if (result != Ternary.False)
                {
                    result &= signaturesRelatedTo(source, target, SignatureKind.Call, reportStructuralErrors, intersectionState);
                    if (result != Ternary.False)
                    {
                        result &= signaturesRelatedTo(source, target, SignatureKind.Construct, reportStructuralErrors, intersectionState);
                        if (result != Ternary.False)
                        {
                            result &= indexSignaturesRelatedTo(source, target, sourceIsPrimitive, reportStructuralErrors, intersectionState);
                        }
                    }
                }
                if (result != Ternary.False)
                {
                    if (!varianceCheckFailed)
                    {
                        return result;
                    }
                    if (originalErrorChain != null)
                    {
                        errorChain = originalErrorChain;
                    }
                    else if (errorChain == null)
                    {
                        errorChain = saveErrorState.errorChain;
                    }
                    // Use variance error (there is no structural one) and return false
                }
            }
            // If S is an object type and T is a discriminated union, S may be related to T if
            // there exists a constituent of T for every combination of the discriminants of S
            // with respect to T. We do not report errors here, as we will use the existing
            // error result from checking each constituent of the union.
            if ((source.flags & (TypeFlags.Object | TypeFlags.Intersection)) != 0 && (target.flags & TypeFlags.Union) != 0)
            {
                var objectOnlyTarget = c.extractTypesOfKind(target, TypeFlags.Object | TypeFlags.Intersection | TypeFlags.Substitution);
                if ((objectOnlyTarget.flags & TypeFlags.Union) != 0)
                {
                    var result1 = typeRelatedToDiscriminatedType(source, objectOnlyTarget);
                    if (result1 != Ternary.False)
                    {
                        return result1;
                    }
                }
            }
        }
        return Ternary.False;
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/checker/relater.go (lines 1-2652: relation entry points, simple
// relations, error elaboration, recursion identities, discriminants, variances, signature relations, rest and tuple
// helpers, type predicates, template literal and string mapping relations).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Numerics;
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
    // C#-only helper for part E: Go's == on two `any` values holding literal values (string, jsnum.Number, bool,
    // jsnum.PseudoBigInt or nil). Numbers compare by IEEE equality as in Go (NaN != NaN, -0 == 0).
    internal static bool partE_valueEquals(object a, object b)
    {
        if (a is Number na && b is Number nb)
        {
            return na == nb;
        }
        return object.Equals(a, b);
    }

    // This function exists to constrain the types of values that can be used as recursion IDs.
    internal static RecursionId asRecursionId<T>(T value) => new RecursionId { value = value };
}

public sealed partial class Relation
{
    internal RelationComparisonResult get(CacheHashKey key) => results.get(key).Item1; // the zero value if absent

    internal void set(CacheHashKey key, RelationComparisonResult result) => results.set(key, result); // allocates on first use

    internal int size() => results.count;
}

public sealed partial class Checker
{
    internal bool isTypeIdenticalTo(Type source, Type target) => isTypeRelatedTo(source, target, identityRelation);

    internal Ternary compareTypesIdentical(Type source, Type target)
    {
        if (isTypeRelatedTo(source, target, identityRelation))
        {
            return Ternary.True;
        }
        return Ternary.False;
    }

    internal Ternary compareTypesAssignableSimple(Type source, Type target)
    {
        if (isTypeRelatedTo(source, target, assignableRelation))
        {
            return Ternary.True;
        }
        return Ternary.False;
    }

    internal Ternary compareTypesAssignableWorker(Type source, Type target, bool reportErrors)
    {
        if (isTypeRelatedTo(source, target, assignableRelation))
        {
            return Ternary.True;
        }
        return Ternary.False;
    }

    internal Ternary compareTypesSubtypeOf(Type source, Type target)
    {
        if (isTypeRelatedTo(source, target, subtypeRelation))
        {
            return Ternary.True;
        }
        return Ternary.False;
    }

    internal bool isTypeAssignableTo(Type source, Type target) => isTypeRelatedTo(source, target, assignableRelation);

    internal bool isTypeSubtypeOf(Type source, Type target) => isTypeRelatedTo(source, target, subtypeRelation);

    internal bool isTypeStrictSubtypeOf(Type source, Type target) => isTypeRelatedTo(source, target, strictSubtypeRelation);

    internal bool isTypeComparableTo(Type source, Type target) => isTypeRelatedTo(source, target, comparableRelation);

    internal bool areTypesComparable(Type type1, Type type2) => isTypeComparableTo(type1, type2) || isTypeComparableTo(type2, type1);

    internal bool isTypeRelatedTo(Type source, Type target, Relation relation)
    {
        if (isFreshLiteralType(source))
        {
            source = source.AsLiteralType().regularType;
        }
        if (isFreshLiteralType(target))
        {
            target = target.AsLiteralType().regularType;
        }
        if (source == target)
        {
            return true;
        }
        if (relation != identityRelation)
        {
            if (relation == comparableRelation && (target.flags & TypeFlags.Never) == 0 && isSimpleTypeRelatedTo(target, source, relation, null) || isSimpleTypeRelatedTo(source, target, relation, null))
            {
                return true;
            }
        }
        else if (!(((source.flags | target.flags) & (TypeFlags.UnionOrIntersection | TypeFlags.IndexedAccess | TypeFlags.Conditional | TypeFlags.Substitution)) != 0))
        {
            // We have excluded types that may simplify to other forms, so types must have identical flags
            if (source.flags != target.flags)
            {
                return false;
            }
            if ((source.flags & TypeFlags.Singleton) != 0)
            {
                return true;
            }
        }
        if ((source.flags & TypeFlags.Object) != 0 && (target.flags & TypeFlags.Object) != 0)
        {
            var (id, _) = getRelationKey(source, target, IntersectionState.None, relation == identityRelation, false);
            var related = relation.get(id);
            if (related != RelationComparisonResult.None)
            {
                // Propagate the reliability flags recorded with the cached result so that variance measurement
                // doesn't lose `Unmeasurable`/`Unreliable` when a probe is answered from the cache.
                reliabilityFlags |= related & (RelationComparisonResult.ReportsUnmeasurable | RelationComparisonResult.ReportsUnreliable);
                return (related & RelationComparisonResult.Succeeded) != 0;
            }
        }
        if ((source.flags & TypeFlags.StructuredOrInstantiable) != 0 || (target.flags & TypeFlags.StructuredOrInstantiable) != 0)
        {
            return checkTypeRelatedTo(source, target, relation, null /*errorNode*/);
        }
        return false;
    }

    // isSimpleTypeRelatedTo is small enough to be inlined into callers, so relating two structured or instantiable
    // types when the target isn't a union, by far the most common case, fails without a function call.
    internal bool isSimpleTypeRelatedTo(Type source, Type target, Relation relation, ErrorReporter errorReporter)
    {
        if ((source.flags & ~TypeFlags.StructuredOrInstantiable | target.flags & ~(TypeFlags.StructuredOrInstantiable & ~TypeFlags.Union)) == 0)
        {
            return false;
        }
        return isSimpleTypeRelatedToWorker(source, target, relation, errorReporter);
    }

    internal bool isSimpleTypeRelatedToWorker(Type source, Type target, Relation relation, ErrorReporter errorReporter)
    {
        var s = source.flags;
        var t = target.flags;
        // The following two shortcuts produce the same results as the full set of checks below.
        // Two enum members of the same kind: only the matching value and enum check can apply.
        if (s == t && (s == (TypeFlags.NumberLiteral | TypeFlags.EnumLiteral) || s == (TypeFlags.StringLiteral | TypeFlags.EnumLiteral)))
        {
            return partE_valueEquals(source.AsLiteralType().value, target.AsLiteralType().value) && isEnumTypeRelatedTo(source.symbol, target.symbol, errorReporter);
        }
        // Two structured or instantiable types: only the unknown-like union check can apply.
        if (((s | t) & ~TypeFlags.StructuredOrInstantiable) == 0)
        {
            return (t & TypeFlags.Union) != 0 && (relation == assignableRelation || relation == comparableRelation) && isUnknownLikeUnionType(target);
        }
        if ((t & TypeFlags.Any) != 0 || (s & TypeFlags.Never) != 0 || source == wildcardType)
        {
            return true;
        }
        if ((t & TypeFlags.Unknown) != 0 && !(relation == strictSubtypeRelation && (s & TypeFlags.Any) != 0))
        {
            return true;
        }
        if ((t & TypeFlags.Never) != 0)
        {
            return false;
        }
        if ((s & TypeFlags.StringLike) != 0 && (t & TypeFlags.String) != 0)
        {
            return true;
        }
        if ((s & TypeFlags.StringLiteral) != 0 && (s & TypeFlags.EnumLiteral) != 0 && (t & TypeFlags.StringLiteral) != 0 && (t & TypeFlags.EnumLiteral) == 0 && partE_valueEquals(source.AsLiteralType().value, target.AsLiteralType().value))
        {
            return true;
        }
        if ((s & TypeFlags.NumberLike) != 0 && (t & TypeFlags.Number) != 0)
        {
            return true;
        }
        if ((s & TypeFlags.NumberLiteral) != 0 && (s & TypeFlags.EnumLiteral) != 0 && (t & TypeFlags.NumberLiteral) != 0 && (t & TypeFlags.EnumLiteral) == 0 && partE_valueEquals(source.AsLiteralType().value, target.AsLiteralType().value))
        {
            return true;
        }
        if ((s & TypeFlags.BigIntLike) != 0 && (t & TypeFlags.BigInt) != 0)
        {
            return true;
        }
        if ((s & TypeFlags.BooleanLike) != 0 && (t & TypeFlags.Boolean) != 0)
        {
            return true;
        }
        if ((s & TypeFlags.ESSymbolLike) != 0 && (t & TypeFlags.ESSymbol) != 0)
        {
            return true;
        }
        if ((s & TypeFlags.Enum) != 0 && (t & TypeFlags.Enum) != 0 && source.symbol.Name() == target.symbol.Name() && isEnumTypeRelatedTo(source.symbol, target.symbol, errorReporter))
        {
            return true;
        }
        if ((s & TypeFlags.EnumLiteral) != 0 && (t & TypeFlags.EnumLiteral) != 0)
        {
            if ((s & TypeFlags.Union) != 0 && (t & TypeFlags.Union) != 0 && isEnumTypeRelatedTo(source.symbol, target.symbol, errorReporter))
            {
                return true;
            }
            if ((s & TypeFlags.Literal) != 0 && (t & TypeFlags.Literal) != 0 && partE_valueEquals(source.AsLiteralType().value, target.AsLiteralType().value) && isEnumTypeRelatedTo(source.symbol, target.symbol, errorReporter))
            {
                return true;
            }
        }
        // In non-strictNullChecks mode, `undefined` and `null` are assignable to anything except `never`.
        // Since unions and intersections may reduce to `never`, we exclude them here.
        if ((s & TypeFlags.Undefined) != 0 && (!strictNullChecks && (t & TypeFlags.UnionOrIntersection) == 0 || (t & (TypeFlags.Undefined | TypeFlags.Void)) != 0))
        {
            return true;
        }
        if ((s & TypeFlags.Null) != 0 && (!strictNullChecks && (t & TypeFlags.UnionOrIntersection) == 0 || (t & TypeFlags.Null) != 0))
        {
            return true;
        }
        if ((s & TypeFlags.Object) != 0 && (t & TypeFlags.NonPrimitive) != 0 && !(relation == strictSubtypeRelation && IsEmptyAnonymousObjectType(source) && (source.objectFlags & ObjectFlags.FreshLiteral) == 0))
        {
            return true;
        }
        if (relation == assignableRelation || relation == comparableRelation)
        {
            if ((s & TypeFlags.Any) != 0)
            {
                return true;
            }
            // Type number is assignable to any computed numeric enum type or any numeric enum literal type, and
            // a numeric literal type is assignable any computed numeric enum type or any numeric enum literal type
            // with a matching value. These rules exist such that enums can be used for bit-flag purposes.
            if ((s & TypeFlags.Number) != 0 && ((t & TypeFlags.Enum) != 0 || (t & TypeFlags.NumberLiteral) != 0 && (t & TypeFlags.EnumLiteral) != 0))
            {
                return true;
            }
            if ((s & TypeFlags.NumberLiteral) != 0 && (s & TypeFlags.EnumLiteral) == 0 && ((t & TypeFlags.Enum) != 0 || (t & TypeFlags.NumberLiteral) != 0 && (t & TypeFlags.EnumLiteral) != 0 && partE_valueEquals(source.AsLiteralType().value, target.AsLiteralType().value)))
            {
                return true;
            }
            // Anything is assignable to a union containing undefined, null, and {}
            if (isUnknownLikeUnionType(target))
            {
                return true;
            }
        }
        return false;
    }

    internal bool isEnumTypeRelatedTo(Symbol source, Symbol target, ErrorReporter errorReporter)
    {
        var sourceSymbol = CoreUtil.IfElse((source.Flags() & SymbolFlags.EnumMember) != 0, getParentOfSymbol(source), source);
        var targetSymbol = CoreUtil.IfElse((target.Flags() & SymbolFlags.EnumMember) != 0, getParentOfSymbol(target), target);
        if (sourceSymbol == targetSymbol)
        {
            return true;
        }
        if (sourceSymbol.Name() != targetSymbol.Name() || (sourceSymbol.Flags() & SymbolFlags.RegularEnum) == 0 || (targetSymbol.Flags() & SymbolFlags.RegularEnum) == 0)
        {
            return false;
        }
        var key = new EnumRelationKey { sourceId = AstUtil.GetSymbolId(sourceSymbol), targetId = AstUtil.GetSymbolId(targetSymbol) };
        var entry = enumRelation.GetValueOrDefault(key);
        if (entry != RelationComparisonResult.None && !((entry & RelationComparisonResult.Failed) != 0 && errorReporter != null))
        {
            return (entry & RelationComparisonResult.Succeeded) != 0;
        }
        var targetEnumType = getTypeOfSymbol(targetSymbol);
        foreach (var sourceProperty in getPropertiesOfType(getTypeOfSymbol(sourceSymbol)) ?? [])
        {
            if ((sourceProperty.Flags() & SymbolFlags.EnumMember) != 0)
            {
                var targetProperty = getPropertyOfType(targetEnumType, sourceProperty.Name());
                if (targetProperty == null || (targetProperty.Flags() & SymbolFlags.EnumMember) == 0)
                {
                    if (errorReporter != null)
                    {
                        errorReporter(Diagnostics.Property_0_is_missing_in_type_1, symbolToString(sourceProperty), TypeToStringEx(getDeclaredTypeOfSymbol(targetSymbol), null /*enclosingDeclaration*/, TypeFormatFlags.UseFullyQualifiedType, null));
                    }
                    enumRelation[key] = RelationComparisonResult.Failed;
                    return false;
                }
                var sourceValue = getEnumMemberValue(AstUtil.GetDeclarationOfKind(sourceProperty, Kind.EnumMember)).Value;
                var targetValue = getEnumMemberValue(AstUtil.GetDeclarationOfKind(targetProperty, Kind.EnumMember)).Value;
                if (!partE_valueEquals(sourceValue, targetValue))
                {
                    // If we have 2 enums with *known* values that differ, they are incompatible.
                    if (sourceValue != null && targetValue != null)
                    {
                        if (errorReporter != null)
                        {
                            errorReporter(Diagnostics.Each_declaration_of_0_1_differs_in_its_value_where_2_was_expected_but_3_was_given, symbolToString(targetSymbol), symbolToString(targetProperty), valueToString(targetValue), valueToString(sourceValue));
                        }
                        enumRelation[key] = RelationComparisonResult.Failed;
                        return false;
                    }
                    // At this point we know that at least one of the values is 'undefined'.
                    // This may mean that we have an opaque member from an ambient enum declaration,
                    // or that we were not able to calculate it (which is basically an error).
                    //
                    // Either way, we can assume that it's numeric.
                    // If the other is a string, we have a mismatch in types.
                    var sourceIsString = sourceValue is string;
                    var targetIsString = targetValue is string;
                    if (sourceIsString || targetIsString)
                    {
                        if (errorReporter != null)
                        {
                            var knownStringValue = CoreUtil.OrElse(sourceValue, targetValue);
                            errorReporter(Diagnostics.One_value_of_0_1_is_the_string_2_and_the_other_is_assumed_to_be_an_unknown_numeric_value, symbolToString(targetSymbol), symbolToString(targetProperty), valueToString(knownStringValue));
                        }
                        enumRelation[key] = RelationComparisonResult.Failed;
                        return false;
                    }
                }
            }
        }
        enumRelation[key] = RelationComparisonResult.Succeeded;
        return true;
    }

    internal bool checkTypeAssignableTo(Type source, Type target, Node errorNode, Message headMessage) =>
        checkTypeRelatedToEx(source, target, assignableRelation, errorNode, headMessage, null);

    internal bool checkTypeAssignableToEx(Type source, Type target, Node errorNode, Message headMessage, List<Diagnostic> diagnosticOutput) =>
        checkTypeRelatedToEx(source, target, assignableRelation, errorNode, headMessage, diagnosticOutput);

    internal bool checkTypeComparableTo(Type source, Type target, Node errorNode, Message headMessage) =>
        checkTypeRelatedToEx(source, target, comparableRelation, errorNode, headMessage, null);

    internal bool checkTypeRelatedTo(Type source, Type target, Relation relation, Node errorNode) =>
        checkTypeRelatedToEx(source, target, relation, errorNode, null, null);

    // Check that source is related to target according to the given relation. When errorNode is non-nil, errors are
    // reported to the checker's diagnostic collection or through diagnosticOutput when non-nil. Callers can assume that
    // this function only reports zero or one error to diagnosticOutput (unlike checkTypeRelatedToAndOptionallyElaborate).
    internal bool checkTypeRelatedToEx(Type source, Type target, Relation relation, Node errorNode, Message headMessage, List<Diagnostic> diagnosticOutput)
    {
        var r = getRelater();
        r.relation = relation;
        r.errorNode = errorNode;
        r.relationCount = (16_000_000 - relation.size()) / 8;
        var result = r.isRelatedToEx(source, target, RecursionFlags.Both, errorNode != null /*reportErrors*/, headMessage, IntersectionState.None);
        if (r.overflow)
        {
            // Record this relation as having failed such that we don't attempt the overflowing operation again.
            var (id, _) = getRelationKey(source, target, IntersectionState.None, relation == identityRelation, false /*ignoreConstraints*/);
            relation.set(id, RelationComparisonResult.Failed | RelationComparisonResult.ComplexityOverflow);
            var tr = tracer;
            if (tr != null)
            {
                tr.Instant(Phase.CheckTypes, "checkTypeRelatedTo_DepthLimit", new Dictionary<string, object> { ["sourceId"] = source.id, ["targetId"] = target.id, ["depth"] = len(r.sourceStack), ["targetDepth"] = len(r.targetStack) });
            }
            if (errorNode == null)
            {
                errorNode = currentNode;
            }
            reportDiagnostic(NewDiagnosticForNode(errorNode, Diagnostics.Excessive_complexity_comparing_types_0_and_1, TypeToString(source), TypeToString(target)), diagnosticOutput);
        }
        else if (r.errorChain != null)
        {
            // Check if we should issue an extra diagnostic to produce a quickfix for a slightly incorrect import statement
            if (headMessage != null && errorNode != null && result == Ternary.False && source.symbol != null && exportTypeLinks.Has(source.symbol))
            {
                ref var links = ref exportTypeLinks.Get(source.symbol);
                if (links.originatingImport != null && !AstUtil.IsImportCall(links.originatingImport))
                {
                    var helpfulRetry = checkTypeRelatedTo(getTypeOfSymbol(links.target), target, relation /*errorNode*/, null);
                    if (helpfulRetry)
                    {
                        // Likely an incorrect import. Issue a helpful diagnostic to produce a quickfix to change the import
                        (r.relatedInfo ??= new()).Add(createDiagnosticForNode(links.originatingImport, Diagnostics.Type_originates_at_this_import_A_namespace_style_import_cannot_be_called_or_constructed_and_will_cause_a_failure_at_runtime_Consider_using_a_default_import_or_import_require_here_instead));
                    }
                }
            }
            reportDiagnostic(createDiagnosticChainFromErrorChain(r.errorChain, r.errorNode, r.relatedInfo?.ToArray()), diagnosticOutput);
        }
        putRelater(r);
        return result != Ternary.False;
    }
}

public static partial class CheckerUtil
{
    internal static Diagnostic createDiagnosticChainFromErrorChain(ErrorChain chain, Node errorNode, Diagnostic[] relatedInfo)
    {
        while (chain != null && chain.message.ElidedInCompatibilityPyramid())
        {
            chain = chain.next;
        }
        if (chain == null)
        {
            return null;
        }
        var next = createDiagnosticChainFromErrorChain(chain.next, errorNode, relatedInfo);
        if (next == null)
        {
            return NewDiagnosticForNode(errorNode, chain.message, chain.args).SetRelatedInfo(relatedInfo == null ? null : new List<Diagnostic>(relatedInfo));
        }
        return AstUtil.NewDiagnosticChain(next, chain.message, chain.args);
    }
}

public sealed partial class Checker
{
    internal void reportDiagnostic(Diagnostic diagnostic, List<Diagnostic> diagnosticOutput)
    {
        if (diagnostic != null)
        {
            if (diagnosticOutput != null)
            {
                diagnosticOutput.Add(diagnostic);
            }
            else
            {
                addDiagnostic(diagnostic);
            }
        }
    }

    internal bool checkTypeAssignableToAndOptionallyElaborate(Type source, Type target, Node errorNode, Node expr, Message headMessage, List<Diagnostic> diagnosticOutput) =>
        checkTypeRelatedToAndOptionallyElaborate(source, target, assignableRelation, errorNode, expr, headMessage, diagnosticOutput);

    internal bool checkTypeRelatedToAndOptionallyElaborate(Type source, Type target, Relation relation, Node errorNode, Node expr, Message headMessage, List<Diagnostic> diagnosticOutput)
    {
        if (isTypeRelatedTo(source, target, relation))
        {
            return true;
        }
        if (errorNode != null && !elaborateError(expr, source, target, relation, headMessage, diagnosticOutput))
        {
            return checkTypeRelatedToEx(source, target, relation, errorNode, headMessage, diagnosticOutput);
        }
        return false;
    }

    internal bool elaborateError(Node node, Type source, Type target, Relation relation, Message headMessage, List<Diagnostic> diagnosticOutput)
    {
        if (node == null || isOrHasGenericConditional(target))
        {
            return false;
        }
        if (compilerOptions.NoCheck.IsTrue())
        {
            return false;
        }
        if (elaborateDidYouMeanToCallOrConstruct(node, source, target, relation, SignatureKind.Construct, headMessage, diagnosticOutput) ||
            elaborateDidYouMeanToCallOrConstruct(node, source, target, relation, SignatureKind.Call, headMessage, diagnosticOutput))
        {
            return true;
        }
        switch (node.Kind)
        {
            case Kind.AsExpression:
                if (!AstUtil.IsConstAssertion(node))
                {
                    break;
                }
                goto case Kind.ParenthesizedExpression;
            case Kind.JsxExpression:
            case Kind.ParenthesizedExpression:
                return elaborateError(node.Expression(), source, target, relation, headMessage, diagnosticOutput);
            case Kind.BinaryExpression:
                switch (node.AsBinaryExpression().OperatorToken.Kind)
                {
                    case Kind.EqualsToken:
                    case Kind.CommaToken:
                        return elaborateError(node.AsBinaryExpression().Right, source, target, relation, headMessage, diagnosticOutput);
                }
                break;
            case Kind.ObjectLiteralExpression:
                return elaborateObjectLiteral(node, source, target, relation, diagnosticOutput);
            case Kind.ArrayLiteralExpression:
                return elaborateArrayLiteral(node, source, target, relation, diagnosticOutput);
            case Kind.ArrowFunction:
                return elaborateArrowFunction(node, source, target, relation, diagnosticOutput);
            case Kind.JsxAttributes:
                return elaborateJsxComponents(node, source, target, relation, diagnosticOutput);
        }
        return false;
    }

    internal bool isOrHasGenericConditional(Type t) =>
        (t.flags & TypeFlags.Conditional) != 0 || ((t.flags & TypeFlags.Intersection) != 0 && CoreUtil.Some(t.Types(), isOrHasGenericConditional));

    internal bool elaborateDidYouMeanToCallOrConstruct(Node node, Type source, Type target, Relation relation, SignatureKind kind, Message headMessage, List<Diagnostic> diagnosticOutput)
    {
        if (CoreUtil.Some(getSignaturesOfType(source, kind), s =>
        {
            var returnType = getReturnTypeOfSignature(s);
            return (returnType.flags & (TypeFlags.Any | TypeFlags.Never)) == 0 && checkTypeRelatedTo(returnType, target, relation, null /*errorNode*/);
        }))
        {
            var diags = new List<Diagnostic>();
            if (!checkTypeRelatedToEx(source, target, relation, node, headMessage, diags))
            {
                var diagnostic = diags[0];
                var message = CoreUtil.IfElse(kind == SignatureKind.Construct,
                    Diagnostics.Did_you_mean_to_use_new_with_this_expression,
                    Diagnostics.Did_you_mean_to_call_this_expression);
                reportDiagnostic(diagnostic.AddRelatedInfo(createDiagnosticForNode(node, message)), diagnosticOutput);
                return true;
            }
        }
        return false;
    }

    internal bool elaborateObjectLiteral(Node node, Type source, Type target, Relation relation, List<Diagnostic> diagnosticOutput)
    {
        if ((target.flags & (TypeFlags.Primitive | TypeFlags.Never)) != 0)
        {
            return false;
        }
        var reportedError = false;
        foreach (var prop in node.Properties() ?? [])
        {
            if (AstUtil.IsSpreadAssignment(prop))
            {
                continue;
            }
            var nameType = getLiteralTypeFromProperty(getSymbolOfDeclaration(prop), TypeFlags.StringOrNumberLiteralOrUnique, false);
            if (nameType == null || (nameType.flags & TypeFlags.Never) != 0)
            {
                continue;
            }
            switch (prop.Kind)
            {
                case Kind.SetAccessor:
                case Kind.GetAccessor:
                case Kind.MethodDeclaration:
                case Kind.ShorthandPropertyAssignment:
                    reportedError = elaborateElement(source, target, relation, prop.Name(), null, nameType, null, null, diagnosticOutput) || reportedError;
                    break;
                case Kind.PropertyAssignment:
                {
                    var message = CoreUtil.IfElse(AstUtil.IsComputedNonLiteralName(prop.Name()), Diagnostics.Type_of_computed_property_s_value_is_0_which_is_not_assignable_to_type_1, null);
                    reportedError = elaborateElement(source, target, relation, prop.Name(), prop.Initializer(), nameType, message, null, diagnosticOutput) || reportedError;
                    break;
                }
            }
        }
        return reportedError;
    }

    internal bool elaborateArrayLiteral(Node node, Type source, Type target, Relation relation, List<Diagnostic> diagnosticOutput)
    {
        if ((target.flags & (TypeFlags.Primitive | TypeFlags.Never)) != 0)
        {
            return false;
        }
        if (!isTupleLikeType(source))
        {
            pushContextualType(node, target, false /*isCache*/);
            source = checkArrayLiteral(node, CheckMode.Contextual | CheckMode.ForceTuple);
            popContextualType();
            if (!isTupleLikeType(source))
            {
                return false;
            }
        }
        var reportedError = false;
        var elements = node.Elements() ?? [];
        for (var i = 0; i < elements.Length; i++)
        {
            var element = elements[i];
            if (AstUtil.IsOmittedExpression(element) || isTupleLikeType(target) && getPropertyOfType(target, ((Number)i).String()) == null)
            {
                continue;
            }
            var nameType = getNumberLiteralType(i);
            var checkNode = getEffectiveCheckNode(element);
            reportedError = elaborateElement(source, target, relation, checkNode, checkNode, nameType, null, null, diagnosticOutput) || reportedError;
        }
        return reportedError;
    }

    internal bool elaborateElement(Type source, Type target, Relation relation, Node prop, Node next, Type nameType, Message errorMessage, Func<Node, Diagnostic> diagnosticFactory, List<Diagnostic> diagnosticOutput)
    {
        var targetPropType = getBestMatchIndexedAccessTypeOrUndefined(source, target, nameType);
        if (targetPropType == null || (targetPropType.flags & TypeFlags.IndexedAccess) != 0)
        {
            // Don't elaborate on indexes on generic variables
            return false;
        }
        var sourcePropType = getIndexedAccessTypeOrUndefined(source, nameType, AccessFlags.None, null, null);
        if (sourcePropType == null || checkTypeRelatedTo(sourcePropType, targetPropType, relation, null /*errorNode*/))
        {
            // Don't elaborate on indexes on generic variables or when types match
            return false;
        }
        if (next != null && elaborateError(next, sourcePropType, targetPropType, relation, null /*headMessage*/, diagnosticOutput))
        {
            return true;
        }
        // Issue error on the prop itself, since the prop couldn't elaborate the error
        var diags = new List<Diagnostic>();
        // Use the expression type, if available
        var specificSource = sourcePropType;
        if (next != null)
        {
            specificSource = checkExpressionForMutableLocationWithContextualType(next, sourcePropType);
        }
        if (diagnosticFactory != null)
        {
            // Use the custom diagnostic factory if provided (e.g., for JSX text children with dynamic error messages)
            diags.Add(diagnosticFactory(prop));
        }
        else if (exactOptionalPropertyTypes && isExactOptionalPropertyMismatch(specificSource, targetPropType))
        {
            diags.Add(createDiagnosticForNode(prop, Diagnostics.Type_0_is_not_assignable_to_type_1_with_exactOptionalPropertyTypes_Colon_true_Consider_adding_undefined_to_the_type_of_the_target, TypeToString(specificSource), TypeToString(targetPropType)));
        }
        else
        {
            var propName = getPropertyNameFromIndex(nameType, null /*accessNode*/);
            var targetIsOptional = (CoreUtil.OrElse(getPropertyOfType(target, propName), unknownSymbol).Flags() & SymbolFlags.Optional) != 0;
            var sourceIsOptional = (CoreUtil.OrElse(getPropertyOfType(source, propName), unknownSymbol).Flags() & SymbolFlags.Optional) != 0;
            targetPropType = removeMissingType(targetPropType, targetIsOptional);
            sourcePropType = removeMissingType(sourcePropType, targetIsOptional && sourceIsOptional);
            var result = checkTypeRelatedToEx(specificSource, targetPropType, relation, prop, errorMessage, diags);
            if (result && specificSource != sourcePropType)
            {
                // If for whatever reason the expression type doesn't yield an error, make sure we still issue an error on the sourcePropType
                checkTypeRelatedToEx(sourcePropType, targetPropType, relation, prop, errorMessage, diags);
            }
        }
        if (diags.Count == 0)
        {
            return false;
        }
        var diagnostic = diags[0];
        var propertyName = "";
        Symbol targetProp = null;
        if (isTypeUsableAsPropertyName(nameType))
        {
            propertyName = getPropertyNameFromType(nameType);
            targetProp = getPropertyOfType(target, propertyName);
        }
        var issuedElaboration = false;
        if (targetProp == null)
        {
            var indexInfo = getApplicableIndexInfo(target, nameType);
            if (indexInfo != null && indexInfo.declaration != null && !program.IsSourceFileDefaultLibrary(AstUtil.GetSourceFileOfNode(indexInfo.declaration).PathKey()))
            {
                issuedElaboration = true;
                diagnostic.AddRelatedInfo(createDiagnosticForNode(indexInfo.declaration, Diagnostics.The_expected_type_comes_from_this_index_signature));
            }
        }
        if (!issuedElaboration && (targetProp != null && len(targetProp.Declarations()) != 0 || target.symbol != null && len(target.symbol.Declarations()) != 0))
        {
            Node targetNode;
            if (targetProp != null && len(targetProp.Declarations()) != 0)
            {
                targetNode = targetProp.Declarations()[0];
            }
            else
            {
                targetNode = target.symbol.Declarations()[0];
            }
            if (propertyName == "" || (nameType.flags & TypeFlags.UniqueESSymbol) != 0)
            {
                propertyName = TypeToString(nameType);
            }
            if (!program.IsSourceFileDefaultLibrary(AstUtil.GetSourceFileOfNode(targetNode).PathKey()))
            {
                diagnostic.AddRelatedInfo(createDiagnosticForNode(targetNode, Diagnostics.The_expected_type_comes_from_property_0_which_is_declared_here_on_type_1, propertyName, TypeToString(target)));
            }
        }
        reportDiagnostic(diagnostic, diagnosticOutput);
        return true;
    }

    internal Type getBestMatchIndexedAccessTypeOrUndefined(Type source, Type target, Type nameType)
    {
        var idx = getIndexedAccessTypeOrUndefined(target, nameType, AccessFlags.None, null, null);
        if (idx != null)
        {
            return idx;
        }
        if ((target.flags & TypeFlags.Union) != 0)
        {
            var best = getBestMatchingType(source, target, compareTypesAssignableSimple);
            if (best != null)
            {
                return getIndexedAccessTypeOrUndefined(best, nameType, AccessFlags.None, null, null);
            }
        }
        return null;
    }

    internal Type checkExpressionForMutableLocationWithContextualType(Node next, Type sourcePropType)
    {
        pushContextualType(next, sourcePropType, false /*isCache*/);
        var result = checkExpressionForMutableLocation(next, CheckMode.Contextual);
        popContextualType();
        return result;
    }

    internal bool elaborateArrowFunction(Node node, Type source, Type target, Relation relation, List<Diagnostic> diagnosticOutput)
    {
        // Don't elaborate blocks or functions with annotated parameter types
        if (AstUtil.IsBlock(node.Body()) || CoreUtil.Some(node.Parameters(), hasType))
        {
            return false;
        }
        var sourceSig = getSingleCallSignature(source);
        if (sourceSig == null)
        {
            return false;
        }
        var targetSignatures = getSignaturesOfType(target, SignatureKind.Call);
        if (len(targetSignatures) == 0)
        {
            return false;
        }
        var returnExpression = node.Body();
        var sourceReturn = getReturnTypeOfSignature(sourceSig);
        var targetReturn = getUnionType(CoreUtil.Map(targetSignatures, getReturnTypeOfSignature));
        if (checkTypeRelatedTo(sourceReturn, targetReturn, relation, null /*errorNode*/))
        {
            return false;
        }
        if (returnExpression != null && elaborateError(returnExpression, sourceReturn, targetReturn, relation, null /*headMessage*/, diagnosticOutput))
        {
            return true;
        }
        var diags = new List<Diagnostic>();
        checkTypeRelatedToEx(sourceReturn, targetReturn, relation, returnExpression, null /*headMessage*/, diags);
        if (diags.Count != 0)
        {
            var diagnostic = diags[0];
            if (target.symbol != null && len(target.symbol.Declarations()) != 0)
            {
                diagnostic.AddRelatedInfo(createDiagnosticForNode(target.symbol.Declarations()[0], Diagnostics.The_expected_type_comes_from_the_return_type_of_this_signature));
            }
            if ((AstUtil.GetFunctionFlags(node) & FunctionFlags.Async) == 0 && getTypeOfPropertyOfType(sourceReturn, "then") == null && checkTypeRelatedTo(createPromiseType(sourceReturn), targetReturn, relation, null /*errorNode*/))
            {
                diagnostic.AddRelatedInfo(createDiagnosticForNode(node, Diagnostics.Did_you_mean_to_mark_this_function_as_async));
            }
            reportDiagnostic(diagnostic, diagnosticOutput);
            return true;
        }
        return false;
    }

    // A type is 'weak' if it is an object type with at least one optional property
    // and no required properties, call/construct signatures or index signatures
    internal bool isWeakType(Type t)
    {
        if ((t.flags & TypeFlags.Object) != 0)
        {
            var resolved = resolveStructuredTypeMembers(t);
            return len(resolved.getSignatures()) == 0 && len(resolved.getIndexInfos()) == 0 && getPropertyCountOfType(t) != 0 && CoreUtil.Every(getLayoutPropertiesOfType(t), static p =>
                (p.Flags() & SymbolFlags.Optional) != 0);
        }
        if ((t.flags & TypeFlags.Substitution) != 0)
        {
            return isWeakType(t.AsSubstitutionType().baseType);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Every(t.Types(), this, static (c, t) => c.isWeakType(t));
        }
        return false;
    }

    internal bool hasCommonProperties(Type source, Type target, bool isComparingJsxAttributes)
    {
        foreach (var prop in getPropertiesOfType(source) ?? [])
        {
            if (isKnownProperty(target, prop.Name(), isComparingJsxAttributes))
            {
                return true;
            }
        }
        return false;
    }

    /**
     * Check if a property with the given name is known anywhere in the given type. In an object type, a property
     * is considered known if
     * 1. the object type is empty and the check is for assignability, or
     * 2. if the object type has index signatures, or
     * 3. if the property is actually declared in the object type
     *    (this means that 'toString', for example, is not usually a known property).
     * 4. In a union or intersection type,
     *    a property is considered known if it is known in any constituent type.
     * @param targetType a type to search a given name in
     * @param name a property name to search
     * @param isComparingJsxAttributes a boolean flag indicating whether we are searching in JsxAttributesType
     */
    internal bool isKnownProperty(Type targetType, string name, bool isComparingJsxAttributes)
    {
        if ((targetType.flags & TypeFlags.Object) != 0)
        {
            // For backwards compatibility a symbol-named property is satisfied by a string index signature. This
            // is incorrect and inconsistent with element access expressions, where it is an error, so eventually
            // we should remove this exception.
            if (getPropertyOfObjectType(targetType, name) != null ||
                getApplicableIndexInfoForName(targetType, name) != null ||
                isLateBoundName(name) && getIndexInfoOfType(targetType, stringType) != null ||
                isComparingJsxAttributes && isHyphenatedJsxName(name))
            {
                // For JSXAttributes, if the attribute has a hyphenated name, consider that the attribute to be known.
                return true;
            }
        }
        if ((targetType.flags & TypeFlags.Substitution) != 0)
        {
            return isKnownProperty(targetType.AsSubstitutionType().baseType, name, isComparingJsxAttributes);
        }
        if ((targetType.flags & TypeFlags.UnionOrIntersection) != 0 && isExcessPropertyCheckTarget(targetType))
        {
            foreach (var t in targetType.Types() ?? [])
            {
                if (isKnownProperty(t, name, isComparingJsxAttributes))
                {
                    return true;
                }
            }
        }
        return false;
    }
}

public static partial class CheckerUtil
{
    internal static bool isHyphenatedJsxName(string name) => name.Contains('-');

    internal static bool isExcessPropertyCheckTarget(Type t) =>
        (t.flags & TypeFlags.Object) != 0 && (t.objectFlags & ObjectFlags.ObjectLiteralPatternWithComputedProperties) == 0 ||
        (t.flags & TypeFlags.NonPrimitive) != 0 ||
        (t.flags & TypeFlags.Substitution) != 0 && isExcessPropertyCheckTarget(t.AsSubstitutionType().baseType) ||
        (t.flags & TypeFlags.Union) != 0 && CoreUtil.Some(t.Types(), isExcessPropertyCheckTarget) ||
        (t.flags & TypeFlags.Intersection) != 0 && CoreUtil.Every(t.Types(), isExcessPropertyCheckTarget);
}

public sealed partial class Checker
{
    // Return true if the given type is deeply nested. We consider this to be the case when the given stack contains
    // maxDepth or more occurrences of types with the same recursion identity as the given type. The recursion identity
    // provides a shared identity for type instantiations that repeat in some (possibly infinite) pattern. For example,
    // in `type Deep<T> = { next: Deep<Deep<T>> }`, repeatedly referencing the `next` property leads to an infinite
    // sequence of ever deeper instantiations with the same recursion identity (in this case the symbol associated with
    // the object type literal).
    // A homomorphic mapped type is considered deeply nested if its target type is deeply nested, and an intersection is
    // considered deeply nested if any constituent of the intersection is deeply nested.
    // It is possible, though highly unlikely, for the deeply nested check to be true in a situation where a chain of
    // instantiations is not infinitely expanding. Effectively, we will generate a false positive when two types are
    // structurally equal to at least maxDepth levels, but unequal at some level beyond that.
    internal bool isDeeplyNestedType(Type t, Type[] stack, int maxDepth) => isDeeplyNestedType_span(t, stack, maxDepth);

    // C#-only: isDeeplyNestedType over a span, so the relater can pass its List-backed stacks without copying.
    internal bool isDeeplyNestedType_span(Type t, ReadOnlySpan<Type> stack, int maxDepth)
    {
        if (stack.Length >= maxDepth)
        {
            var target = getRecursionIdentityTarget(t);
            if ((target.flags & TypeFlags.Intersection) != 0)
            {
                foreach (var u in target.Types() ?? [])
                {
                    if (isDeeplyNestedType_span(u, stack, maxDepth))
                    {
                        return true;
                    }
                }
            }
            else
            {
                var identity = getRecursionIdentityFromTarget(target);
                var count = 0;
                var lastTypeId = (TypeId)0;
                foreach (var u in stack)
                {
                    if (hasMatchingRecursionIdentity(u, identity))
                    {
                        // We only count occurrences with a higher type id than the previous occurrence, since higher
                        // type ids are an indicator of newer instantiations caused by recursion.
                        if (u.id >= lastTypeId)
                        {
                            count++;
                            if (count >= maxDepth)
                            {
                                return true;
                            }
                        }
                        lastTypeId = u.id;
                    }
                }
            }
        }
        return false;
    }
}

public static partial class CheckerUtil
{
    internal static bool hasMatchingRecursionIdentity(Type t, RecursionId identity)
    {
        var target = getRecursionIdentityTarget(t);
        if ((target.flags & TypeFlags.Intersection) != 0)
        {
            foreach (var u in target.Types() ?? [])
            {
                if (hasMatchingRecursionIdentity(u, identity))
                {
                    return true;
                }
            }
            return false;
        }
        return getRecursionIdentityFromTarget(target).value == identity.value;
    }
}

public static partial class CheckerUtil
{
    internal static RecursionId getRecursionIdentity(Type t) => getRecursionIdentityFromTarget(getRecursionIdentityTarget(t));

    // Get the recursion identity target type from a type. Recursively (a) obtain the target object type of an
    // indexed access (i.e. the T in T[K]), and (b) unwrap nested homomorphic mapped types and return the deepest
    // target type that has a symbol. The unwrapping better preserves unique type identities for mapped types applied
    // to explicitly written object literals. For example in `Mapped<{ x: Mapped<{ x: Mapped<{ x: string }>}>}>`,
    // each of the mapped type applications will have a unique recursion identity (that of their target object type
    // literal) and thus avoid appearing deeply nested.
    internal static Type getRecursionIdentityTarget(Type t)
    {
        if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            return getRecursionIdentityTarget(t.AsIndexedAccessType().objectType);
        }
        if ((t.objectFlags & ObjectFlags.InstantiatedMapped) == ObjectFlags.InstantiatedMapped)
        {
            var target = t.checker.getModifiersTypeFromMappedType(t);
            if (target != null && (target.symbol != null || (target.flags & TypeFlags.Intersection) != 0 &&
                CoreUtil.Some(target.Types(), static t => t.symbol != null)))
            {
                return getRecursionIdentityTarget(target);
            }
        }
        return t;
    }

    // The recursion identity of a type is an object identity that is shared among multiple instantiations of the type.
    // We track recursion identities in order to identify deeply nested and possibly infinite type instantiations with
    // the same origin. For example, when type parameters are in scope in an object type such as { x: T }, all
    // instantiations of that type have the same recursion identity. The default recursion identity is the object
    // identity of the type, meaning that every type is unique. Generally, types with constituents that could circularly
    // reference the type have a recursion identity that differs from the object identity.
    internal static RecursionId getRecursionIdentityFromTarget(Type t)
    {
        // Object and array literals are known not to contain recursive references and don't need a recursion identity.
        if ((t.flags & TypeFlags.Object) != 0 && !isObjectOrArrayLiteralType(t))
        {
            if ((t.objectFlags & ObjectFlags.Reference) != 0 && t.AsTypeReference().node != null)
            {
                // Deferred type references are tracked through their associated AST node. This gives us finer
                // granularity than using their associated target because each manifest type reference has a
                // unique AST node.
                return asRecursionId(t.AsTypeReference().node);
            }
            if (t.symbol != null && !((t.objectFlags & ObjectFlags.Anonymous) != 0 && (t.symbol.Flags() & SymbolFlags.Class) != 0) && (t.objectFlags & ObjectFlags.FromTypeNode) == 0)
            {
                // We track object types that have a symbol by that symbol (representing the origin of the type), but
                // exclude the static sides of classes (since they share their symbols with the instance sides) and type
                // references that originate in resolution of AST type nodes (since such type nodes cannot be the source
                // of generative recursion without first being instantiated).
                return asRecursionId(t.symbol);
            }
            if (isTupleType(t) && (t.objectFlags & ObjectFlags.FromTypeNode) == 0)
            {
                return asRecursionId(t.Target());
            }
        }
        if ((t.flags & TypeFlags.TypeParameter) != 0 && t.symbol != null)
        {
            // We use the symbol of the type parameter such that all "fresh" instantiations of that type parameter
            // have the same recursion identity.
            return asRecursionId(t.symbol);
        }
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            // The root object represents the origin of the conditional type
            return asRecursionId(t.AsConditionalType().root.node.AsNode());
        }
        return asRecursionId(t);
    }
}

public sealed partial class Checker
{
    internal Type getBestMatchingType(Type source, Type target, Func<Type, Type, Ternary> isRelatedTo)
    {
        var t = findMatchingDiscriminantType(source, target, isRelatedTo);
        if (t != null)
        {
            return t;
        }
        t = findMatchingTypeReferenceOrTypeAliasReference(source, target);
        if (t != null)
        {
            return t;
        }
        t = findBestTypeForObjectLiteral(source, target);
        if (t != null)
        {
            return t;
        }
        t = findBestTypeForInvokable(source, target, SignatureKind.Call);
        if (t != null)
        {
            return t;
        }
        t = findBestTypeForInvokable(source, target, SignatureKind.Construct);
        if (t != null)
        {
            return t;
        }
        return findMostOverlappyType(source, target);
    }

    internal Type findMatchingTypeReferenceOrTypeAliasReference(Type source, Type unionTarget)
    {
        var sourceObjectFlags = source.objectFlags;
        if ((sourceObjectFlags & (ObjectFlags.Reference | ObjectFlags.Anonymous)) != 0 && (unionTarget.flags & TypeFlags.Union) != 0)
        {
            foreach (var target in unionTarget.Types() ?? [])
            {
                if ((target.flags & TypeFlags.Object) != 0)
                {
                    var overlapObjFlags = sourceObjectFlags & target.objectFlags;
                    if ((overlapObjFlags & ObjectFlags.Reference) != 0 && source.Target() == target.Target())
                    {
                        return target;
                    }
                    if ((overlapObjFlags & ObjectFlags.Anonymous) != 0 && source.alias != null && target.alias != null && source.alias.symbol == target.alias.symbol)
                    {
                        return target;
                    }
                }
            }
        }
        return null;
    }

    internal Type findBestTypeForInvokable(Type source, Type unionTarget, SignatureKind kind)
    {
        if (len(getSignaturesOfType(source, kind)) != 0)
        {
            return CoreUtil.Find(unionTarget.Types(), t => len(getSignaturesOfType(t, kind)) != 0);
        }
        return null;
    }

    internal Type findMostOverlappyType(Type source, Type unionTarget)
    {
        Type bestMatch = null;
        if ((source.flags & (TypeFlags.Primitive | TypeFlags.InstantiablePrimitive)) == 0)
        {
            var matchingCount = 0;
            foreach (var target in unionTarget.Types() ?? [])
            {
                if ((target.flags & (TypeFlags.Primitive | TypeFlags.InstantiablePrimitive)) == 0)
                {
                    var overlap = getIntersectionType([getIndexType(source), getIndexType(target)]);
                    if ((overlap.flags & TypeFlags.Index) != 0)
                    {
                        // perfect overlap of keys
                        return target;
                    }
                    else if (isUnitType(overlap) || (overlap.flags & TypeFlags.Union) != 0)
                    {
                        // We only want to account for literal types otherwise.
                        // If we have a union of index types, it seems likely that we
                        // needed to elaborate between two generic mapped types anyway.
                        var length = 1;
                        if ((overlap.flags & TypeFlags.Union) != 0)
                        {
                            length = CoreUtil.CountWhere(overlap.Types(), isUnitType);
                        }
                        if (length >= matchingCount)
                        {
                            bestMatch = target;
                            matchingCount = length;
                        }
                    }
                }
            }
        }
        return bestMatch;
    }

    internal Type findBestTypeForObjectLiteral(Type source, Type unionTarget)
    {
        if ((source.objectFlags & ObjectFlags.ObjectLiteral) != 0 && someType(unionTarget, isArrayLikeType))
        {
            return CoreUtil.Find(unionTarget.Types(), t => !isArrayLikeType(t));
        }
        return null;
    }

    internal bool shouldReportUnmatchedPropertyError(Type source, Type target)
    {
        var typeCallSignatures = getSignaturesOfStructuredType(source, SignatureKind.Call);
        var typeConstructSignatures = getSignaturesOfStructuredType(source, SignatureKind.Construct);
        var typeProperties = getPropertiesOfObjectType(source);
        if ((len(typeCallSignatures) != 0 || len(typeConstructSignatures) != 0) && len(typeProperties) == 0)
        {
            if ((len(getSignaturesOfType(target, SignatureKind.Call)) != 0 && len(typeCallSignatures) != 0) ||
                len(getSignaturesOfType(target, SignatureKind.Construct)) != 0 && len(typeConstructSignatures) != 0)
            {
                // target has similar signature kinds to source, still focus on the unmatched property
                return true;
            }
            return false;
        }
        return true;
    }

    internal Symbol getUnmatchedProperty(Type source, Type target, bool requireOptionalProperties, bool matchDiscriminantProperties) =>
        getUnmatchedPropertiesWorker(source, target, requireOptionalProperties, matchDiscriminantProperties, null);

    internal Symbol[] getUnmatchedProperties(Type source, Type target, bool requireOptionalProperties, bool matchDiscriminantProperties)
    {
        var props = new List<Symbol>();
        getUnmatchedPropertiesWorker(source, target, requireOptionalProperties, matchDiscriminantProperties, props);
        return props.Count == 0 ? null : props.ToArray();
    }

    internal Symbol getUnmatchedPropertiesWorker(Type source, Type target, bool requireOptionalProperties, bool matchDiscriminantProperties, List<Symbol> propsOut)
    {
        var targetProps = getLayoutPropertiesOfType(target) ?? [];
        var required = requireOptionalProperties ? null : getPropertyListSummary(targetProps)?.required; // C#-only
        var count = required == null ? targetProps.Length : required.Length;
        for (var i = 0; i < count; i++)
        {
            var targetProp = targetProps[required == null ? i : required[i]];
            // TODO: remove this when we support static private identifier fields and find other solutions to get privateNamesAndStaticFields test to pass
            if (isStaticPrivateIdentifierProperty(targetProp))
            {
                continue;
            }
            if (requireOptionalProperties || (targetProp.Flags() & SymbolFlags.Optional) == 0 && (targetProp.CheckFlags() & CheckFlags.Partial) == 0)
            {
                var sourceProp = getPropertyOfType(source, targetProp.Name());
                if (sourceProp == null || matchDiscriminantProperties)
                {
                    targetProp = getPropertyOfType(target, targetProp.Name());
                }
                if (sourceProp == null)
                {
                    if (propsOut == null)
                    {
                        return targetProp;
                    }
                    propsOut.Add(targetProp);
                }
                else if (matchDiscriminantProperties)
                {
                    var targetType = getTypeOfSymbol(targetProp);
                    if ((targetType.flags & TypeFlags.Unit) != 0)
                    {
                        var sourceType = getTypeOfSymbol(sourceProp);
                        if (!((sourceType.flags & TypeFlags.Any) != 0 || getRegularTypeOfLiteralType(sourceType) == getRegularTypeOfLiteralType(targetType)))
                        {
                            if (propsOut == null)
                            {
                                return targetProp;
                            }
                            propsOut.Add(targetProp);
                        }
                    }
                }
            }
        }
        return null;
    }
}

public sealed partial class Checker
{
    // C#-only: what the two loops over the properties of a target need to know about each of them, in one place. Object types with
    // many properties are the target of a relation again and again.
    private Dictionary<Symbol[], propertyListSummary> propertyListSummaries;

    // properties is the result of getLayoutPropertiesOfType, a list that does not change. (The properties of the type itself have the
    // same names and flags.) Null for short lists, and when a list is asked for the first time: many are never needed again.
    internal propertyListSummary getPropertyListSummary(Symbol[] properties)
    {
        if (len(properties) < propertyListSummary.minLength)
        {
            return null;
        }
        propertyListSummaries ??= new(ReferenceEqualityComparer.Instance);
        ref var summary = ref CollectionsMarshal.GetValueRefOrAddDefault(propertyListSummaries, properties, out var again);
        if (again && summary == null)
        {
            summary = new propertyListSummary(properties);
        }
        return summary;
    }

    // C#-only: getPropertyOfType(t, name) is null, and does nothing else, if not all bits of the name are in the result (see
    // SymbolTable.NameBits). All bits are set if that is not certain.
    internal uint getPropertyNameBits(Type t)
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & (ObjectFlags.Mapped | ObjectFlags.MembersResolved)) != ObjectFlags.MembersResolved ||
            t == anyFunctionType || (globalObjectType.objectFlags & ObjectFlags.MembersResolved) == 0)
        {
            return uint.MaxValue;
        }
        var resolved = t.AsStructuredType();
        if (len(resolved.getSignatures()) != 0)
        {
            return uint.MaxValue; // also has the properties of Function
        }
        return resolved.memberNameBits() | globalObjectType.AsStructuredType().memberNameBits();
    }
}

// C#-only: see Checker.getPropertyListSummary
internal sealed class propertyListSummary
{
    internal const int minLength = 16;

    internal readonly uint[] nameBits; // SymbolTable.BitsOf(name)
    internal readonly int[] required; // the places of those that getUnmatchedPropertiesWorker looks at without requireOptionalProperties

    internal propertyListSummary(Symbol[] properties)
    {
        nameBits = new uint[properties.Length];
        var required = new List<int>();
        for (var i = 0; i < properties.Length; i++)
        {
            var prop = properties[i];
            nameBits[i] = SymbolTable.BitsOf(prop.Name());
            if ((prop.Flags() & SymbolFlags.Optional) == 0 && (prop.CheckFlags() & CheckFlags.Partial) == 0 && !CheckerUtil.isStaticPrivateIdentifierProperty(prop))
            {
                required.Add(i);
            }
        }
        this.required = required.ToArray();
    }
}

public static partial class CheckerUtil
{
    internal static Symbol[] excludeProperties(Symbol[] properties, Set<string> excludedProperties)
    {
        if (excludedProperties.Len() == 0 || len(properties) == 0)
        {
            return properties;
        }
        List<Symbol> reduced = null;
        var excluded = false;
        for (var i = 0; i < properties.Length; i++)
        {
            var prop = properties[i];
            if (!excludedProperties.Has(prop.Name()))
            {
                if (excluded)
                {
                    reduced.Add(prop);
                }
            }
            else if (!excluded)
            {
                reduced = new List<Symbol>(properties.AsSpan(0, i).ToArray());
                excluded = true;
            }
        }
        if (excluded)
        {
            return reduced.Count == 0 ? null : reduced.ToArray();
        }
        return properties;
    }
}

public sealed partial class TypeDiscriminator
{
    internal int len() => CheckerUtil.len(props);

    internal string name(int index) => props[index].Name();

    internal bool matches(int index, Type t)
    {
        var propType = c.getTypeOfSymbol(props[index]);
        foreach (var s in propType.Distributed() ?? [])
        {
            if (isRelatedTo(s, t) != Ternary.False)
            {
                return true;
            }
        }
        return false;
    }
}

public sealed partial class Checker
{
    // Keep this up-to-date with the same logic within `getApparentTypeOfContextualType`, since they should behave similarly
    internal Type findMatchingDiscriminantType(Type source, Type target, Func<Type, Type, Ternary> isRelatedTo)
    {
        if ((target.flags & TypeFlags.Union) != 0 && (source.flags & (TypeFlags.Intersection | TypeFlags.Object)) != 0)
        {
            var match = getMatchingUnionConstituentForType(target, source);
            if (match != null)
            {
                return match;
            }
            var discriminantProperties = findDiscriminantProperties(getPropertiesOfType(source), target);
            if (len(discriminantProperties) != 0)
            {
                var discriminator = new TypeDiscriminator { c = this, props = discriminantProperties, isRelatedTo = isRelatedTo };
                var discriminated = discriminateTypeByDiscriminableItems(target, discriminator);
                if (discriminated != target)
                {
                    return discriminated;
                }
            }
        }
        return null;
    }

    internal Symbol[] findDiscriminantProperties(Symbol[] sourceProperties, Type target)
    {
        List<Symbol> result = null;
        foreach (var sourceProperty in sourceProperties ?? [])
        {
            if (isDiscriminantProperty(target, sourceProperty.Name()))
            {
                (result ??= new()).Add(sourceProperty);
            }
        }
        return result?.ToArray();
    }

    internal bool isDiscriminantProperty(Type t, string name)
    {
        if (t != null && (t.flags & TypeFlags.Union) != 0)
        {
            var prop = getUnionOrIntersectionProperty(t, name, false /*skipObjectFunctionPropertyAugment*/);
            if (prop != null && (prop.CheckFlags() & CheckFlags.SyntheticProperty) != 0)
            {
                if ((prop.CheckFlags() & CheckFlags.IsDiscriminantComputed) == 0)
                {
                    prop.SetCheckFlags(prop.CheckFlags() | CheckFlags.IsDiscriminantComputed);
                    if ((prop.CheckFlags() & CheckFlags.NonUniformAndLiteral) == CheckFlags.NonUniformAndLiteral && !isGenericType(getTypeOfSymbol(prop)))
                    {
                        prop.SetCheckFlags(prop.CheckFlags() | CheckFlags.IsDiscriminant);
                    }
                }
                return (prop.CheckFlags() & CheckFlags.IsDiscriminant) != 0;
            }
        }
        return false;
    }

    internal Type getMatchingUnionConstituentForType(Type unionType, Type t)
    {
        var keyPropertyName = getKeyPropertyName(unionType);
        if (keyPropertyName == "")
        {
            return null;
        }
        var propType = getTypeOfPropertyOfType(t, keyPropertyName);
        if (propType == null)
        {
            return null;
        }
        return getConstituentTypeForKeyType(unionType, propType);
    }

    // Return the name of a discriminant property for which it was possible and feasible to construct a map of
    // constituent types keyed by the literal types of the property by that name in each constituent type. Return
    // an empty string if no such discriminant property exists.
    internal string getKeyPropertyName(Type t)
    {
        var u = t.AsUnionType();
        if (string.IsNullOrEmpty(u.keyPropertyName))
        {
            (u.keyPropertyName, u.constituentMap) = computeKeyPropertyNameAndMap(t);
        }
        if (u.keyPropertyName == AstUtil.InternalSymbolNameMissing)
        {
            return "";
        }
        return u.keyPropertyName;
    }

    // Given a union type for which getKeyPropertyName returned a non-empty string, return the constituent
    // that corresponds to the given key type for that property name.
    internal Type getConstituentTypeForKeyType(Type t, Type keyType)
    {
        var result = t.AsUnionType().constituentMap?.GetValueOrDefault(getRegularTypeOfLiteralType(keyType));
        if (result != unknownType)
        {
            return result;
        }
        return null;
    }

    internal (string, Dictionary<Type, Type>) computeKeyPropertyNameAndMap(Type t)
    {
        var types = t.Types();
        if (types.Length < 10 || (t.objectFlags & ObjectFlags.PrimitiveUnion) != 0 || CoreUtil.CountWhere(types, isObjectOrInstantiableNonPrimitive) < 10)
        {
            return (AstUtil.InternalSymbolNameMissing, null);
        }
        var keyPropertyName = getKeyPropertyCandidateName(types);
        if (keyPropertyName == "")
        {
            return (AstUtil.InternalSymbolNameMissing, null);
        }
        var mapByKeyProperty = mapTypesByKeyProperty(types, keyPropertyName);
        if (mapByKeyProperty == null)
        {
            return (AstUtil.InternalSymbolNameMissing, null);
        }
        return (keyPropertyName, mapByKeyProperty);
    }
}

public static partial class CheckerUtil
{
    internal static bool isObjectOrInstantiableNonPrimitive(Type t) => (t.flags & (TypeFlags.Object | TypeFlags.InstantiableNonPrimitive)) != 0;
}

public sealed partial class Checker
{
    internal string getKeyPropertyCandidateName(Type[] types)
    {
        foreach (var t in types)
        {
            if ((t.flags & (TypeFlags.Object | TypeFlags.InstantiableNonPrimitive)) != 0)
            {
                foreach (var p in getPropertiesOfType(t) ?? [])
                {
                    if (isUnitType(getTypeOfSymbol(p)))
                    {
                        return p.Name();
                    }
                }
            }
        }
        return "";
    }

    // Given a set of constituent types and a property name, create and return a map keyed by the literal
    // types of the property by that name in each constituent type. No map is returned if some key property
    // has a non-literal type or if less than 10 or less than 50% of the constituents have a unique key.
    // Entries with duplicate keys have unknownType as the value.
    internal Dictionary<Type, Type> mapTypesByKeyProperty(Type[] types, string keyPropertyName)
    {
        var typesByKey = new Dictionary<Type, Type>();
        var count = 0;
        foreach (var t in types)
        {
            if ((t.flags & (TypeFlags.Object | TypeFlags.Intersection | TypeFlags.InstantiableNonPrimitive)) != 0)
            {
                var discriminant = getTypeOfPropertyOfType(t, keyPropertyName);
                if (discriminant == null || !isLiteralType(discriminant))
                {
                    return null;
                }
                var duplicate = false;
                foreach (var d in discriminant.Distributed() ?? [])
                {
                    var key = getRegularTypeOfLiteralType(d);
                    var existing = typesByKey.GetValueOrDefault(key);
                    if (existing == null)
                    {
                        typesByKey[key] = t;
                    }
                    else if (existing != unknownType)
                    {
                        typesByKey[key] = unknownType;
                        duplicate = true;
                    }
                }
                if (!duplicate)
                {
                    count++;
                }
            }
        }
        if (count >= 10 && count * 2 >= types.Length)
        {
            return typesByKey;
        }
        return null;
    }

    internal Type discriminateTypeByDiscriminableItems(Type target, Discriminator discriminator)
    {
        var types = target.Types();
        var include = new Ternary[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            var t = types[i];
            if ((t.flags & TypeFlags.Primitive) == 0 && (getReducedType(t).flags & TypeFlags.Never) == 0)
            {
                include[i] = Ternary.True;
            }
        }
        var discriminatorLen = discriminator.len();
        for (var n = 0; n < discriminatorLen; n++)
        {
            // If the remaining target types include at least one with a matching discriminant, eliminate those that
            // have non-matching discriminants. This ensures that we ignore erroneous discriminators and gradually
            // refine the target set without eliminating every constituent (which would lead to `never`).
            var matched = false;
            for (var i = 0; i < types.Length; i++)
            {
                if (include[i] != Ternary.False)
                {
                    var targetType = getTypeOfPropertyOrIndexSignatureOfType(types[i], discriminator.name(n));
                    if (targetType != null)
                    {
                        if (discriminator.matches(n, targetType))
                        {
                            matched = true;
                        }
                        else
                        {
                            include[i] = Ternary.Maybe;
                        }
                    }
                }
            }
            // Turn each Ternary.Maybe into Ternary.False if there was a match. Otherwise, revert to Ternary.True.
            for (var i = 0; i < types.Length; i++)
            {
                if (include[i] == Ternary.Maybe)
                {
                    if (matched)
                    {
                        include[i] = Ternary.False;
                    }
                    else
                    {
                        include[i] = Ternary.True;
                    }
                }
            }
        }
        if (CoreUtil.Contains<Ternary>(include, Ternary.False))
        {
            List<Type> filteredTypes = null;
            for (var i = 0; i < types.Length; i++)
            {
                if (include[i] == Ternary.True)
                {
                    (filteredTypes ??= new()).Add(types[i]);
                }
            }
            var filtered = getUnionTypeEx(asSpan(filteredTypes), UnionReduction.None, null, null);
            if ((filtered.flags & TypeFlags.Never) == 0)
            {
                return filtered;
            }
        }
        return target;
    }

    internal Type filterPrimitivesIfContainsNonPrimitive(Type unionType)
    {
        if (maybeTypeOfKind(unionType, TypeFlags.NonPrimitive))
        {
            var result = filterType(unionType, isNonPrimitiveType);
            if ((result.flags & TypeFlags.Never) == 0)
            {
                return result;
            }
        }
        return unionType;
    }
}

public static partial class CheckerUtil
{
    internal static bool isNonPrimitiveType(Type t) => (t.flags & TypeFlags.Primitive) == 0;
}

public sealed partial class Checker
{
    internal (string, string) getTypeNamesForErrorDisplay(Type left, Type right)
    {
        string leftStr;
        if (symbolValueDeclarationIsContextSensitive(left.symbol))
        {
            leftStr = typeToString(left, left.symbol.ValueDeclaration());
        }
        else
        {
            leftStr = TypeToString(left);
        }
        string rightStr;
        if (symbolValueDeclarationIsContextSensitive(right.symbol))
        {
            rightStr = typeToString(right, right.symbol.ValueDeclaration());
        }
        else
        {
            rightStr = TypeToString(right);
        }
        if (leftStr == rightStr)
        {
            leftStr = getTypeNameForErrorDisplay(left);
            rightStr = getTypeNameForErrorDisplay(right);
        }
        return (leftStr, rightStr);
    }

    internal string getTypeNameForErrorDisplay(Type t) => typeToStringEx(t, null /*enclosingDeclaration*/, TypeFormatFlags.UseFullyQualifiedType, null);

    internal bool symbolValueDeclarationIsContextSensitive(Symbol symbol) =>
        symbol != null && symbol.ValueDeclaration() != null && AstUtil.IsExpression(symbol.ValueDeclaration()) && !isContextSensitive(symbol.ValueDeclaration());

    internal bool typeCouldHaveTopLevelSingletonTypes(Type t)
    {
        // Okay, yes, 'boolean' is a union of 'true | false', but that's not useful
        // in error reporting scenarios. If you need to use this function but that detail matters,
        // feel free to add a flag.
        if ((t.flags & TypeFlags.Boolean) != 0)
        {
            return false;
        }
        if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            return CoreUtil.Some(t.Types(), typeCouldHaveTopLevelSingletonTypes);
        }
        if ((t.flags & TypeFlags.Instantiable) != 0)
        {
            var constraint = getConstraintOfType(t);
            if (constraint != null && constraint != t)
            {
                return typeCouldHaveTopLevelSingletonTypes(constraint);
            }
        }
        return isUnitType(t) || (t.flags & TypeFlags.TemplateLiteral) != 0 || (t.flags & TypeFlags.StringMapping) != 0;
    }

    internal VarianceFlags[] getVariances(Type t)
    {
        // Arrays and tuples are known to be covariant, no need to spend time computing this.
        if (t == globalArrayType || t == globalReadonlyArrayType || (t.objectFlags & ObjectFlags.Tuple) != 0)
        {
            return arrayVariances;
        }
        return getVariancesWorker(t.symbol, t.AsInterfaceType().TypeParameters());
    }

    internal VarianceFlags[] getAliasVariances(Symbol symbol) => getVariancesWorker(symbol, typeAliasLinks.Get(symbol).typeParameters);

    // Return an array containing the variance of each type parameter. The variance is effectively
    // a digest of the type comparisons that occur for each type argument when instantiations of the
    // generic type are structurally compared. We infer the variance information by comparing
    // instantiations of the generic type for type arguments with known relations. The function
    // returns an empty slice when invoked recursively for the given generic type.
    internal VarianceFlags[] getVariancesWorker(Symbol symbol, Type[] typeParameters)
    {
        ref var links = ref varianceLinks.Get(symbol);
        if (links.variances == null)
        {
            Dictionary<string, object> traceArgs = null;
            Action popFn = null;
            var tr = tracer;
            if (tr != null)
            {
                traceArgs = new Dictionary<string, object> { ["arity"] = len(typeParameters), ["id"] = getDeclaredTypeOfSymbol(symbol).id };
                popFn = tr.Push(Phase.CheckTypes, "getVariancesWorker", traceArgs, true);
            }
            try
            {
                var stackIndex = getVarianceStackIndex(symbol);
                if (stackIndex < 0)
                {
                    var saveResolutionStart = resolutionStart;
                    if (len(varianceStack) == 0)
                    {
                        resolutionStart = len(typeResolutions);
                    }
                    (varianceStack ??= new()).Add(new VarianceStackEntry { symbol = symbol, typeParameters = typeParameters });
                    var variances = new VarianceFlags[len(typeParameters)];
                    for (var i = 0; i < variances.Length; i++)
                    {
                        var tp = typeParameters[i];
                        var modifiers = getTypeParameterModifiers(tp);
                        VarianceFlags variance;
                        if ((modifiers & ModifierFlags.Out) != 0)
                        {
                            if ((modifiers & ModifierFlags.In) != 0)
                            {
                                variance = VarianceFlags.Invariant;
                            }
                            else
                            {
                                variance = VarianceFlags.Covariant;
                            }
                        }
                        else if ((modifiers & ModifierFlags.In) != 0)
                        {
                            variance = VarianceFlags.Contravariant;
                        }
                        else
                        {
                            var saveReliabilityFlags = reliabilityFlags;
                            reliabilityFlags = 0;
                            // We first compare instantiations where the type parameter is replaced with
                            // marker types that have a known subtype relationship. From this we can infer
                            // invariance, covariance, contravariance or bivariance.
                            var typeWithSuper = createMarkerType(symbol, tp, markerSuperType);
                            var typeWithSub = createMarkerType(symbol, tp, markerSubType);
                            variance = CoreUtil.IfElse(isTypeAssignableTo(typeWithSub, typeWithSuper), VarianceFlags.Covariant, (VarianceFlags)0) |
                                CoreUtil.IfElse(isTypeAssignableTo(typeWithSuper, typeWithSub), VarianceFlags.Contravariant, (VarianceFlags)0);
                            // If the instantiations appear to be related bivariantly it may be because the
                            // type parameter is independent (i.e. it isn't witnessed anywhere in the generic
                            // type). To determine this we compare instantiations where the type parameter is
                            // replaced with marker types that are known to be unrelated.
                            if (variance == VarianceFlags.Bivariant && isTypeAssignableTo(createMarkerType(symbol, tp, markerOtherType), typeWithSuper))
                            {
                                variance = VarianceFlags.Independent;
                            }
                            if ((reliabilityFlags & RelationComparisonResult.ReportsUnmeasurable) != 0)
                            {
                                variance |= VarianceFlags.Unmeasurable;
                            }
                            if ((reliabilityFlags & RelationComparisonResult.ReportsUnreliable) != 0)
                            {
                                variance |= VarianceFlags.Unreliable;
                            }
                            reliabilityFlags = saveReliabilityFlags;
                        }
                        // If variance computation was restarted due to a circularity we may have already
                        // computed variances for this generic type. If so, we exit early.
                        if (len(links.variances) != 0)
                        {
                            break;
                        }
                        variances[i] = variance;
                    }
                    // Store the results unless a restarted computation has already stored them.
                    if (len(links.variances) == 0)
                    {
                        links.variances = variances;
                    }
                    varianceStack.RemoveAt(varianceStack.Count - 1);
                    if (len(varianceStack) == 0)
                    {
                        resolutionStart = saveResolutionStart;
                    }
                }
                else
                {
                    // We've detected a circularity. Since we may compute different variances depending on where
                    // we enter a circularity, we find the generic type with the "smallest" symbol in the circular
                    // region of the variance stack and restart the computation from there if necessary. This
                    // ensures stable results for circular generic types.
                    var minIndex = stackIndex;
                    for (var i = stackIndex + 1; i < varianceStack.Count; i++)
                    {
                        if (compareSymbols(varianceStack[i].symbol, varianceStack[minIndex].symbol) < 0)
                        {
                            minIndex = i;
                        }
                    }
                    if (minIndex > stackIndex)
                    {
                        var saveVarianceStack = varianceStack;
                        varianceStack = null;
                        getVariancesWorker(saveVarianceStack[minIndex].symbol, saveVarianceStack[minIndex].typeParameters);
                        varianceStack = saveVarianceStack;
                    }
                    // Store an empty slice to mark that we can't compute variances for this type. We treat type
                    // parameters as co-variant in this case.
                    if (len(links.variances) == 0)
                    {
                        links.variances = [];
                    }
                }
            }
            finally
            {
                if (popFn != null)
                {
                    var formatted = new string[len(links.variances)];
                    for (var i = 0; i < formatted.Length; i++)
                    {
                        formatted[i] = links.variances[i].String();
                    }
                    traceArgs["variances"] = formatted;
                    popFn();
                }
            }
        }
        return links.variances;
    }

    internal int getVarianceStackIndex(Symbol symbol)
    {
        for (var i = 0; i < len(varianceStack); i++)
        {
            if (varianceStack[i].symbol == symbol)
            {
                return i;
            }
        }
        return -1;
    }

    internal Type createMarkerType(Symbol symbol, Type source, Type target)
    {
        var mapper = newSimpleTypeMapper(source, target);
        var t = getDeclaredTypeOfSymbol(symbol);
        if (isErrorType(t))
        {
            return t;
        }
        Type result;
        if ((symbol.Flags() & SymbolFlags.TypeAlias) != 0)
        {
            result = getTypeAliasInstantiation(symbol, instantiateTypes(typeAliasLinks.Get(symbol).typeParameters, mapper), null);
        }
        else
        {
            result = createTypeReference(t, instantiateTypes(t.AsInterfaceType().TypeParameters(), mapper));
        }
        markerTypes.Add(result);
        return result;
    }

    internal bool isMarkerType(Type t) => markerTypes.Has(t);

    internal ModifierFlags getTypeParameterModifiers(Type tp)
    {
        ModifierFlags flags = 0;
        if (tp.symbol != null)
        {
            foreach (var d in tp.symbol.Declarations() ?? [])
            {
                flags |= d.ModifierFlags();
            }
        }
        return flags & (ModifierFlags.In | ModifierFlags.Out | ModifierFlags.Const);
    }

    // Return true if the given type reference has a 'void' type argument for a covariant type parameter.
    // See comment at call in recursiveTypeRelatedTo for when this case matters.
    internal bool hasCovariantVoidArgument(Type[] typeArguments, VarianceFlags[] variances)
    {
        for (var i = 0; i < len(variances); i++)
        {
            var v = variances[i];
            if ((v & VarianceFlags.VarianceMask) == VarianceFlags.Covariant && (typeArguments[i].flags & TypeFlags.Void) != 0)
            {
                return true;
            }
        }
        return false;
    }

    internal bool isSignatureAssignableTo(Signature source, Signature target, bool ignoreReturnTypes) =>
        compareSignaturesRelated(source, target, CoreUtil.IfElse(ignoreReturnTypes, SignatureCheckMode.IgnoreReturnTypes, SignatureCheckMode.None), false /*reportErrors*/, null /*errorReporter*/, compareTypesAssignable, null /*reportUnreliableMarkers*/) != Ternary.False;
}

public sealed partial class Checker
{
    internal Ternary compareSignaturesRelated(Signature source, Signature target, SignatureCheckMode checkMode, bool reportErrors, ErrorReporter errorReporter, TypeComparer compareTypes, TypeMapper reportUnreliableMarkers)
    {
        if (source == target)
        {
            return Ternary.True;
        }
        if (!((checkMode & SignatureCheckMode.StrictTopSignature) != 0 && isTopSignature(source)) && isTopSignature(target))
        {
            return Ternary.True;
        }
        if ((checkMode & SignatureCheckMode.StrictTopSignature) != 0 && isTopSignature(source) && !isTopSignature(target))
        {
            return Ternary.False;
        }
        var targetCount = getParameterCount(target);
        var sourceHasMoreParameters = false;
        if (!hasEffectiveRestParameter(target))
        {
            if ((checkMode & SignatureCheckMode.StrictArity) != 0)
            {
                sourceHasMoreParameters = hasEffectiveRestParameter(source) || getParameterCount(source) > targetCount;
            }
            else
            {
                sourceHasMoreParameters = getMinArgumentCount(source) > targetCount;
            }
        }
        if (sourceHasMoreParameters)
        {
            if (reportErrors && ((checkMode & SignatureCheckMode.StrictArity) == 0))
            {
                // the second condition should be redundant, because there is no error reporting when comparing signatures by strict arity
                // since it is only done for subtype reduction
                errorReporter(Diagnostics.Target_signature_provides_too_few_arguments_Expected_0_or_more_but_got_1, getMinArgumentCount(source), targetCount);
            }
            return Ternary.False;
        }
        if (len(source.TypeParameters()) != 0 && !CoreUtil.Same<Type>(source.TypeParameters(), target.TypeParameters()))
        {
            target = getCanonicalSignature(target);
            source = instantiateSignatureInContextOf(source, target /*inferenceContext*/, null, compareTypes);
        }
        var sourceCount = getParameterCount(source);
        var sourceRestType = getNonArrayRestType(source);
        var targetRestType = getNonArrayRestType(target);
        if (sourceRestType != null || targetRestType != null)
        {
            instantiateType(CoreUtil.IfElse(sourceRestType != null, sourceRestType, targetRestType), reportUnreliableMarkers);
        }
        var kind = Kind.Unknown;
        if (target.declaration != null)
        {
            kind = target.declaration.Kind;
        }
        var strictVariance = (checkMode & SignatureCheckMode.Callback) == 0 && strictFunctionTypes && kind != Kind.MethodDeclaration && kind != Kind.MethodSignature && kind != Kind.Constructor;
        var result = Ternary.True;
        var sourceThisType = getThisTypeOfSignature(source);
        if (sourceThisType != null && sourceThisType != voidType)
        {
            var targetThisType = getThisTypeOfSignature(target);
            if (targetThisType != null)
            {
                // void sources are assignable to anything.
                var related = Ternary.False;
                if (!strictVariance)
                {
                    related = compareTypes(sourceThisType, targetThisType, false /*reportErrors*/);
                }
                if (related == Ternary.False)
                {
                    related = compareTypes(targetThisType, sourceThisType, reportErrors);
                }
                if (related == Ternary.False)
                {
                    if (reportErrors)
                    {
                        errorReporter(Diagnostics.The_this_types_of_each_signature_are_incompatible);
                    }
                    return Ternary.False;
                }
                result &= related;
            }
        }
        int paramCount;
        if (sourceRestType != null || targetRestType != null)
        {
            paramCount = Math.Min(sourceCount, targetCount);
        }
        else
        {
            paramCount = Math.Max(sourceCount, targetCount);
        }
        int restIndex;
        if (sourceRestType != null || targetRestType != null)
        {
            restIndex = paramCount - 1;
        }
        else
        {
            restIndex = -1;
        }
        for (var i = 0; i < paramCount; i++)
        {
            Type sourceType;
            if (i == restIndex)
            {
                sourceType = getRestOrAnyTypeAtPosition(source, i);
            }
            else
            {
                sourceType = tryGetTypeAtPosition(source, i);
            }
            Type targetType;
            if (i == restIndex)
            {
                targetType = getRestOrAnyTypeAtPosition(target, i);
            }
            else
            {
                targetType = tryGetTypeAtPosition(target, i);
            }
            if (sourceType != null && targetType != null && (sourceType != targetType || (checkMode & SignatureCheckMode.StrictArity) != 0))
            {
                // In order to ensure that any generic type Foo<T> is at least co-variant with respect to T no matter
                // how Foo uses T, we need to relate parameters bi-variantly (given that parameters are input positions,
                // they naturally relate only contra-variantly). However, if the source and target parameters both have
                // function types with a single call signature, we know we are relating two callback parameters. In
                // that case it is sufficient to only relate the parameters of the signatures co-variantly because,
                // similar to return values, callback parameters are output positions. This means that a Promise<T>,
                // where T is used only in callback parameter positions, will be co-variant (as opposed to bi-variant)
                // with respect to T.
                Signature sourceSig = null;
                Signature targetSig = null;
                if ((checkMode & SignatureCheckMode.Callback) == 0 && !isInstantiatedGenericParameter(source, i))
                {
                    sourceSig = getSingleCallSignature(GetNonNullableType(sourceType));
                }
                if ((checkMode & SignatureCheckMode.Callback) == 0 && !isInstantiatedGenericParameter(target, i))
                {
                    targetSig = getSingleCallSignature(GetNonNullableType(targetType));
                }
                var callbacks = sourceSig != null && targetSig != null && getTypePredicateOfSignature(sourceSig) == null && getTypePredicateOfSignature(targetSig) == null &&
                    getTypeFacts(sourceType, TypeFacts.IsUndefinedOrNull) == getTypeFacts(targetType, TypeFacts.IsUndefinedOrNull);
                var related = Ternary.False;
                if (callbacks)
                {
                    related = compareSignaturesRelated(targetSig, sourceSig, checkMode & SignatureCheckMode.StrictArity | CoreUtil.IfElse(strictVariance, SignatureCheckMode.StrictCallback, SignatureCheckMode.BivariantCallback), reportErrors, errorReporter, compareTypes, reportUnreliableMarkers);
                }
                else
                {
                    if ((checkMode & SignatureCheckMode.Callback) == 0 && !strictVariance)
                    {
                        related = compareTypes(sourceType, targetType, false /*reportErrors*/);
                    }
                    if (related == Ternary.False)
                    {
                        related = compareTypes(targetType, sourceType, reportErrors);
                    }
                }
                // With strict arity, (x: number | undefined) => void is a subtype of (x?: number | undefined) => void
                if (related != Ternary.False && (checkMode & SignatureCheckMode.StrictArity) != 0 && i >= getMinArgumentCount(source) && i < getMinArgumentCount(target) && compareTypes(sourceType, targetType, false /*reportErrors*/) != Ternary.False)
                {
                    related = Ternary.False;
                }
                if (related == Ternary.False)
                {
                    if (reportErrors)
                    {
                        errorReporter(Diagnostics.Types_of_parameters_0_and_1_are_incompatible, getParameterNameAtPosition(source, i), getParameterNameAtPosition(target, i));
                    }
                    return Ternary.False;
                }
                result &= related;
            }
        }
        if ((checkMode & SignatureCheckMode.IgnoreReturnTypes) == 0)
        {
            // If a signature resolution is already in-flight, skip issuing a circularity error
            // here and just use the `any` type directly
            var targetReturnType = getNonCircularReturnTypeOfSignature(target);
            if (targetReturnType == voidType || targetReturnType == anyType)
            {
                return result;
            }
            var sourceReturnType = getNonCircularReturnTypeOfSignature(source);
            // The following block preserves behavior forbidding boolean returning functions from being assignable to type guard returning functions
            var targetTypePredicate = getTypePredicateOfSignature(target);
            if (targetTypePredicate != null)
            {
                var sourceTypePredicate = getTypePredicateOfSignature(source);
                if (sourceTypePredicate != null)
                {
                    result &= compareTypePredicateRelatedTo(sourceTypePredicate, targetTypePredicate, reportErrors, errorReporter, compareTypes);
                }
                else if (targetTypePredicate.kind == TypePredicateKind.Identifier || targetTypePredicate.kind == TypePredicateKind.This)
                {
                    if (reportErrors)
                    {
                        errorReporter(Diagnostics.Signature_0_must_be_a_type_predicate, signatureToString(source));
                    }
                    return Ternary.False;
                }
            }
            else
            {
                // When relating callback signatures, we still need to relate return types bi-variantly as otherwise
                // the containing type wouldn't be co-variant. For example, interface Foo<T> { add(cb: () => T): void }
                // wouldn't be co-variant for T without this rule.
                var related = Ternary.False;
                if ((checkMode & SignatureCheckMode.BivariantCallback) != 0)
                {
                    related = compareTypes(targetReturnType, sourceReturnType, false /*reportErrors*/);
                }
                if (related == Ternary.False)
                {
                    related = compareTypes(sourceReturnType, targetReturnType, reportErrors);
                }
                result &= related;
                if (result == Ternary.False && reportErrors)
                {
                    // The errors reported here serve as markers that trigger error chain reduction in the (*Relater).reportError
                    // method. The markers are elided in the final diagnostic chain and never actually reported.
                    Message message;
                    if (len(source.parameters) == 0 && len(target.parameters) == 0)
                    {
                        message = CoreUtil.IfElse((source.flags & SignatureFlags.Construct) != 0,
                            Diagnostics.Construct_signatures_with_no_arguments_have_incompatible_return_types_0_and_1,
                            Diagnostics.Call_signatures_with_no_arguments_have_incompatible_return_types_0_and_1);
                    }
                    else
                    {
                        message = CoreUtil.IfElse((source.flags & SignatureFlags.Construct) != 0,
                            Diagnostics.Construct_signature_return_types_0_and_1_are_incompatible,
                            Diagnostics.Call_signature_return_types_0_and_1_are_incompatible);
                    }
                    errorReporter(message, TypeToString(sourceReturnType), TypeToString(targetReturnType));
                }
            }
        }
        return result;
    }

    internal Ternary compareTypePredicateRelatedTo(TypePredicate source, TypePredicate target, bool reportErrors, ErrorReporter errorReporter, TypeComparer compareTypes)
    {
        if (source.kind != target.kind)
        {
            if (reportErrors)
            {
                errorReporter(Diagnostics.A_this_based_type_guard_is_not_compatible_with_a_parameter_based_type_guard);
                errorReporter(Diagnostics.Type_predicate_0_is_not_assignable_to_1, typePredicateToString(source), typePredicateToString(target));
            }
            return Ternary.False;
        }
        if (source.kind == TypePredicateKind.Identifier || source.kind == TypePredicateKind.AssertsIdentifier)
        {
            if (source.parameterIndex != target.parameterIndex)
            {
                if (reportErrors)
                {
                    errorReporter(Diagnostics.Parameter_0_is_not_in_the_same_position_as_parameter_1, source.parameterName, target.parameterName);
                    errorReporter(Diagnostics.Type_predicate_0_is_not_assignable_to_1, typePredicateToString(source), typePredicateToString(target));
                }
                return Ternary.False;
            }
        }
        Ternary related;
        if (source.t == target.t)
        {
            related = Ternary.True;
        }
        else if (source.t != null && target.t != null)
        {
            related = compareTypes(source.t, target.t, reportErrors);
        }
        else
        {
            related = Ternary.False;
        }
        if (related == Ternary.False && reportErrors)
        {
            errorReporter(Diagnostics.Type_predicate_0_is_not_assignable_to_1, typePredicateToString(source), typePredicateToString(target));
        }
        return related;
    }

    // Returns true if `s` is `(...args: A) => R` where `A` is `any`, `any[]`, `never`, or `never[]`, and `R` is `any` or `unknown`.
    internal bool isTopSignature(Signature s)
    {
        if (len(s.TypeParameters()) == 0 && (s.ThisParameter() == null || IsTypeAny(getTypeOfParameter(s.ThisParameter()))) && len(s.parameters) == 1 && signatureHasRestParameter(s))
        {
            var paramType = getTypeOfParameter(s.parameters[0]);
            Type restType;
            if (isArrayType(paramType))
            {
                restType = getTypeArguments(paramType)[0];
            }
            else
            {
                restType = paramType;
            }
            return (restType.flags & (TypeFlags.Any | TypeFlags.Never)) != 0 && (getReturnTypeOfSignature(s).flags & TypeFlags.AnyOrUnknown) != 0;
        }
        return false;
    }

    // Return the number of parameters in a signature. The rest parameter, if present, counts as one
    // parameter. For example, the parameter count of (x: number, y: number, ...z: string[]) is 3 and
    // the parameter count of (x: number, ...args: [number, ...string[], boolean])) is also 3. In the
    // latter example, the effective rest type is [...string[], boolean].
    internal int getParameterCount(Signature signature)
    {
        var length = len(signature.parameters);
        if (signatureHasRestParameter(signature))
        {
            var restType = getTypeOfSymbol(signature.parameters[length - 1]);
            if (isTupleType(restType))
            {
                return length + restType.TargetTupleType().fixedLength - CoreUtil.IfElse((restType.TargetTupleType().combinedFlags & ElementFlags.Variable) != 0, 0, 1);
            }
        }
        return length;
    }

    internal int getMinArgumentCount(Signature signature) => getMinArgumentCountEx(signature, MinArgumentCountFlags.None);

    internal int getMinArgumentCountEx(Signature signature, MinArgumentCountFlags flags)
    {
        var strongArityForUntypedJS = flags & MinArgumentCountFlags.StrongArityForUntypedJS;
        var voidIsNonOptional = flags & MinArgumentCountFlags.VoidIsNonOptional;
        if (voidIsNonOptional != 0 || signature.resolvedMinArgumentCount == -1)
        {
            var minArgumentCount = -1;
            if (signatureHasRestParameter(signature))
            {
                var restType = getTypeOfSymbol(signature.parameters[len(signature.parameters) - 1]);
                if (isTupleType(restType))
                {
                    var firstOptionalIndex = CoreUtil.FindIndex(restType.TargetTupleType().elementInfos, static info => (info.flags & ElementFlags.Required) == 0);
                    var requiredCount = firstOptionalIndex;
                    if (firstOptionalIndex < 0)
                    {
                        requiredCount = restType.TargetTupleType().fixedLength;
                    }
                    if (requiredCount > 0)
                    {
                        minArgumentCount = len(signature.parameters) - 1 + requiredCount;
                    }
                }
            }
            if (minArgumentCount == -1)
            {
                if (strongArityForUntypedJS == 0 && (signature.flags & SignatureFlags.IsUntypedSignatureInJSFile) != 0)
                {
                    return 0;
                }
                minArgumentCount = signature.minArgumentCount;
            }
            if (voidIsNonOptional != 0)
            {
                return minArgumentCount;
            }
            for (var i = minArgumentCount - 1; i >= 0; i--)
            {
                var t = getTypeAtPosition(signature, i);
                if (!someType(t, static t => (t.flags & TypeFlags.Void) != 0))
                {
                    break;
                }
                minArgumentCount = i;
            }
            signature.resolvedMinArgumentCount = minArgumentCount;
        }
        return signature.resolvedMinArgumentCount;
    }

    internal bool hasEffectiveRestParameter(Signature signature)
    {
        if (signatureHasRestParameter(signature))
        {
            var restType = getTypeOfSymbol(signature.parameters[len(signature.parameters) - 1]);
            return !isTupleType(restType) || (restType.TargetTupleType().combinedFlags & ElementFlags.Variable) != 0;
        }
        return false;
    }

    internal Type getTypeAtPosition(Signature signature, int pos)
    {
        var t = tryGetTypeAtPosition(signature, pos);
        if (t != null)
        {
            return t;
        }
        return anyType;
    }

    internal Type tryGetTypeAtPosition(Signature signature, int pos)
    {
        var paramCount = len(signature.parameters) - CoreUtil.IfElse(signatureHasRestParameter(signature), 1, 0);
        if (pos < paramCount)
        {
            return getTypeOfParameter(signature.parameters[pos]);
        }
        if (signatureHasRestParameter(signature))
        {
            // We want to return the value undefined for an out of bounds parameter position,
            // so we need to check bounds here before calling getIndexedAccessType (which
            // otherwise would return the type 'undefined').
            var restType = getTypeOfSymbol(signature.parameters[paramCount]);
            var index = pos - paramCount;
            if (!isTupleType(restType) || (restType.TargetTupleType().combinedFlags & ElementFlags.Variable) != 0 || index < restType.TargetTupleType().fixedLength)
            {
                return getIndexedAccessType(restType, getNumberLiteralType(index));
            }
        }
        return null;
    }

    // Return the rest type at the given position, transforming `any[]` into just `any`. We do this because
    // in signatures we want `any[]` in a rest position to be compatible with anything, but `any[]` isn't
    // assignable to tuple types with required elements.
    internal Type getRestOrAnyTypeAtPosition(Signature source, int pos)
    {
        var restType = getRestTypeAtPosition(source, pos, false);
        if (restType != null)
        {
            var elementType = getElementTypeOfArrayType(restType);
            if (elementType != null && IsTypeAny(elementType))
            {
                return anyType;
            }
        }
        return restType;
    }

    internal Type getRestTypeAtPosition(Signature source, int pos, bool @readonly)
    {
        var parameterCount = getParameterCount(source);
        var minArgumentCount = getMinArgumentCount(source);
        var restType = getEffectiveRestType(source);
        if (restType != null && pos >= parameterCount - 1)
        {
            if (pos == parameterCount - 1)
            {
                return restType;
            }
            else
            {
                return createArrayType(getIndexedAccessType(restType, numberType));
            }
        }
        var length = parameterCount - pos;
        if (length <= 0)
        {
            return createTupleTypeEx(null, null, @readonly);
        }
        var types = new Type[length];
        var infos = new TupleElementInfo[length];
        for (var i = 0; i < types.Length; i++)
        {
            ElementFlags flags;
            if (restType == null || i < types.Length - 1)
            {
                types[i] = getTypeAtPosition(source, i + pos);
                flags = CoreUtil.IfElse(i + pos < minArgumentCount, ElementFlags.Required, ElementFlags.Optional);
            }
            else
            {
                types[i] = restType;
                flags = ElementFlags.Variadic;
            }
            infos[i] = new TupleElementInfo { flags = flags, labeledDeclaration = getNameableDeclarationAtPosition(source, i + pos) };
        }
        return createTupleTypeEx(types, infos, @readonly);
    }

    internal Node getNameableDeclarationAtPosition(Signature signature, int pos)
    {
        var paramCount = len(signature.parameters) - CoreUtil.IfElse(signatureHasRestParameter(signature), 1, 0);
        if (pos < paramCount)
        {
            var decl = signature.parameters[pos].ValueDeclaration();
            if (decl != null && isValidDeclarationForTupleLabel(decl))
            {
                return decl;
            }
            return null;
        }
        if (signatureHasRestParameter(signature))
        {
            var restParameter = signature.parameters[paramCount];
            var restType = getTypeOfSymbol(restParameter);
            if (isTupleType(restType))
            {
                var elementInfos = restType.TargetTupleType().elementInfos;
                var index = pos - paramCount;
                if (index < len(elementInfos))
                {
                    return elementInfos[index].labeledDeclaration;
                }
                return null;
            }
            if (restParameter.ValueDeclaration() != null && isValidDeclarationForTupleLabel(restParameter.ValueDeclaration()))
            {
                return restParameter.ValueDeclaration();
            }
        }
        return null;
    }

    internal bool isValidDeclarationForTupleLabel(Node d) =>
        AstUtil.IsNamedTupleMember(d) || AstUtil.IsParameterDeclaration(d) && d.Name() != null && AstUtil.IsIdentifier(d.Name());

    internal Type getNonArrayRestType(Signature signature)
    {
        var restType = getEffectiveRestType(signature);
        if (restType != null && !isArrayType(restType) && !IsTypeAny(restType))
        {
            return restType;
        }
        return null;
    }

    internal Type getEffectiveRestType(Signature signature)
    {
        if (signatureHasRestParameter(signature))
        {
            var restType = getTypeOfSymbol(signature.parameters[len(signature.parameters) - 1]);
            if (!isTupleType(restType))
            {
                if (IsTypeAny(restType))
                {
                    return anyArrayType;
                }
                return restType;
            }
            if ((restType.TargetTupleType().combinedFlags & ElementFlags.Variable) != 0)
            {
                return sliceTupleType(restType, restType.TargetTupleType().fixedLength, 0);
            }
        }
        return null;
    }

    internal Type sliceTupleType(Type t, int index, int endSkipCount)
    {
        var target = t.TargetTupleType();
        var endIndex = getTypeReferenceArity(t) - Math.Max(endSkipCount, 0);
        if (index > target.fixedLength)
        {
            var restArrayType = getRestArrayTypeOfTupleType(t);
            if (restArrayType != null)
            {
                return restArrayType;
            }
            return createTupleType(null);
        }
        if (index >= endIndex)
        {
            return createTupleType(null);
        }
        return createTupleTypeEx(getTypeArguments(t).AsSpan(index, endIndex - index).ToArray(), target.elementInfos.AsSpan(index, endIndex - index).ToArray(), false /*readonly*/);
    }

    internal Type getKnownKeysOfTupleType(Type t)
    {
        var fixedLength = t.TargetTupleType().fixedLength;
        var keys = new Type[fixedLength + 1];
        for (var i = 0; i < fixedLength; i++)
        {
            keys[i] = getStringLiteralType(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        keys[fixedLength] = getIndexType(CoreUtil.IfElse(t.TargetTupleType().@readonly, globalReadonlyArrayType, globalArrayType));
        return getUnionType(keys);
    }

    internal Type getRestArrayTypeOfTupleType(Type t)
    {
        var restType = getRestTypeOfTupleType(t);
        if (restType != null)
        {
            return createArrayType(restType);
        }
        return null;
    }

    internal Type getThisTypeOfSignature(Signature signature)
    {
        if (signature.ThisParameter() != null)
        {
            return getTypeOfSymbol(signature.ThisParameter());
        }
        return null;
    }

    internal bool isInstantiatedGenericParameter(Signature signature, int pos)
    {
        if (signature.target == null)
        {
            return false;
        }
        var t = tryGetTypeAtPosition(signature.target, pos);
        return t != null && isGenericType(t);
    }

    internal string getParameterNameAtPosition(Signature signature, int pos)
    {
        var paramCount = len(signature.parameters) - CoreUtil.IfElse(signatureHasRestParameter(signature), 1, 0);
        if (pos < paramCount)
        {
            return signature.parameters[pos].Name();
        }
        var restParameter = signature.parameters[paramCount];
        var restType = getTypeOfSymbol(restParameter);
        if (isTupleType(restType))
        {
            var index = pos - paramCount;
            return getTupleElementLabel(restType.TargetTupleType().elementInfos[index], restParameter, index);
        }
        return restParameter.Name();
    }

    internal string getTupleElementLabel(TupleElementInfo elementInfo, Symbol restSymbol, int index)
    {
        if (elementInfo.labeledDeclaration != null)
        {
            return elementInfo.labeledDeclaration.Name().Text();
        }
        if (restSymbol != null && restSymbol.ValueDeclaration() != null && AstUtil.IsParameterDeclaration(restSymbol.ValueDeclaration()))
        {
            return getTupleElementLabelFromBindingElement(restSymbol.ValueDeclaration(), index, elementInfo.flags);
        }
        string rootName;
        if (restSymbol != null)
        {
            rootName = restSymbol.Name();
        }
        else
        {
            rootName = "arg";
        }
        return rootName + "_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal string getTupleElementLabelFromBindingElement(Node node, int index, ElementFlags elementFlags)
    {
        if (node.Name() != null)
        {
            switch (node.Name().Kind)
            {
                case Kind.Identifier:
                {
                    var name = node.Name().Text();
                    if (hasDotDotDotToken(node))
                    {
                        // given
                        //   (...[x, y, ...z]: [number, number, ...number[]]) => ...
                        // this produces
                        //   (x: number, y: number, ...z: number[]) => ...
                        // which preserves rest elements of 'z'

                        // given
                        //   (...[x, y, ...z]: [number, number, ...[...number[], number]]) => ...
                        // this produces
                        //   (x: number, y: number, ...z: number[], z_1: number) => ...
                        // which preserves rest elements of z but gives distinct numbers to fixed elements of 'z'
                        if ((elementFlags & ElementFlags.Variable) != 0)
                        {
                            return name;
                        }
                        return name + "_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    // given
                    //   (...[x]: [number]) => ...
                    // this produces
                    //   (x: number) => ...
                    // which preserves fixed elements of 'x'

                    // given
                    //   (...[x]: ...number[]) => ...
                    // this produces
                    //   (x_0: number) => ...
                    // which which numbers fixed elements of 'x' whose tuple element type is variable
                    if ((elementFlags & ElementFlags.Fixed) != 0)
                    {
                        return name;
                    }
                    return name + "_n";
                }
                case Kind.ArrayBindingPattern:
                    if (hasDotDotDotToken(node))
                    {
                        var elements = node.Name().Elements();
                        var lastElement = CoreUtil.LastOrNil<Node>(elements);
                        var lastElementIsBindingElementRest = lastElement != null && AstUtil.IsBindingElement(lastElement) && hasDotDotDotToken(lastElement);
                        var elementCount = len(elements) - CoreUtil.IfElse(lastElementIsBindingElementRest, 1, 0);
                        if (index < elementCount)
                        {
                            var element = elements[index];
                            if (AstUtil.IsBindingElement(element))
                            {
                                return getTupleElementLabelFromBindingElement(element, index, elementFlags);
                            }
                        }
                        else if (lastElementIsBindingElementRest)
                        {
                            return getTupleElementLabelFromBindingElement(lastElement, index - elementCount, elementFlags);
                        }
                    }
                    break;
            }
        }
        return "arg_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal TypePredicate getTypePredicateOfSignature(Signature sig)
    {
        if (sig.getResolvedTypePredicate(this) == null)
        {
            if (sig.target != null)
            {
                var targetTypePredicate = getTypePredicateOfSignature(sig.target);
                if (targetTypePredicate != null)
                {
                    sig.setResolvedTypePredicate(this, instantiateTypePredicate(targetTypePredicate, sig.mapper));
                }
            }
            else if (sig.getComposite() != null)
            {
                sig.setResolvedTypePredicate(this, getUnionOrIntersectionTypePredicate(sig.getComposite().signatures, sig.getComposite().isUnion));
            }
            else
            {
                if (sig.declaration != null)
                {
                    var typeNode = sig.declaration.Type();
                    if (typeNode != null)
                    {
                        if (AstUtil.IsTypePredicateNode(typeNode))
                        {
                            sig.setResolvedTypePredicate(this, createTypePredicateFromTypePredicateNode(typeNode, sig));
                        }
                    }
                    else if (AstUtil.IsFunctionLikeDeclaration(sig.declaration) && (sig.resolvedReturnType == null || (sig.resolvedReturnType.flags & TypeFlags.Boolean) != 0) && getParameterCount(sig) > 0)
                    {
                        sig.setResolvedTypePredicate(this, noTypePredicate); // avoid infinite loop
                        sig.setResolvedTypePredicate(this, getTypePredicateFromBody(sig.declaration));
                    }
                }
            }
            if (sig.getResolvedTypePredicate(this) == null)
            {
                sig.setResolvedTypePredicate(this, noTypePredicate);
            }
        }
        var predicate = sig.getResolvedTypePredicate(this);
        if (predicate == noTypePredicate)
        {
            return null;
        }
        return predicate;
    }

    internal TypePredicate getUnionOrIntersectionTypePredicate(Signature[] signatures, bool isUnion)
    {
        TypePredicate last = null;
        List<Type> types = null;
        foreach (var sig in signatures ?? [])
        {
            var pred = getTypePredicateOfSignature(sig);
            if (pred != null)
            {
                // Constituent type predicates must all have matching kinds. We don't create composite type predicates for assertions.
                if (pred.kind != TypePredicateKind.This && pred.kind != TypePredicateKind.Identifier || last != null && !typePredicateKindsMatch(last, pred))
                {
                    return null;
                }
                last = pred;
                (types ??= new()).Add(pred.t);
            }
            else
            {
                // In composite union signatures we permit and ignore signatures with a return type `false`.
                Type returnType = null;
                if (isUnion)
                {
                    returnType = getReturnTypeOfSignature(sig);
                }
                if (returnType != falseType && returnType != regularFalseType)
                {
                    return null;
                }
            }
        }
        if (last == null)
        {
            return null;
        }
        var compositeType = getUnionOrIntersectionType(types?.ToArray(), isUnion, UnionReduction.Literal);
        return newTypePredicate(last.kind, last.parameterName, last.parameterIndex, compositeType);
    }

    internal bool typePredicateKindsMatch(TypePredicate a, TypePredicate b) => a.kind == b.kind && a.parameterIndex == b.parameterIndex;

    internal TypePredicate createTypePredicateFromTypePredicateNode(Node node, Signature signature)
    {
        var predicateNode = node.AsTypePredicateNode();
        Type t = null;
        if (predicateNode.Type != null)
        {
            t = getTypeFromTypeNode(predicateNode.Type);
        }
        if (AstUtil.IsThisTypeNode(predicateNode.ParameterName))
        {
            var kind0 = CoreUtil.IfElse(predicateNode.AssertsModifier != null, TypePredicateKind.AssertsThis, TypePredicateKind.This);
            return newTypePredicate(kind0, "" /*parameterName*/, 0 /*parameterIndex*/, t);
        }
        var kind = CoreUtil.IfElse(predicateNode.AssertsModifier != null, TypePredicateKind.AssertsIdentifier, TypePredicateKind.Identifier);
        var name = predicateNode.ParameterName.Text();
        var index = CoreUtil.FindIndex(signature.parameters, p => p.Name() == name);
        return newTypePredicate(kind, name, index, t);
    }

    internal TypePredicate instantiateTypePredicate(TypePredicate predicate, TypeMapper mapper)
    {
        var t = instantiateType(predicate.t, mapper);
        if (t == predicate.t)
        {
            return predicate;
        }
        return newTypePredicate(predicate.kind, predicate.parameterName, predicate.parameterIndex, t);
    }

    internal TypePredicate newTypePredicate(TypePredicateKind kind, string parameterName, int parameterIndex, Type t) =>
        new TypePredicate { kind = kind, parameterIndex = parameterIndex, parameterName = parameterName, t = t };

    internal bool isResolvingReturnTypeOfSignature(Signature signature)
    {
        if (signature.getComposite() != null && CoreUtil.Some(signature.getComposite().signatures, isResolvingReturnTypeOfSignature))
        {
            return true;
        }
        return signature.resolvedReturnType == null && findResolutionCycleStartIndex(signature, TypeSystemPropertyName.ResolvedReturnType) >= 0;
    }
}

public sealed partial class Checker
{
    internal Signature[] findMatchingSignatures(Signature[][] signatureLists, Signature signature, int listIndex)
    {
        if (len(signature.TypeParameters()) != 0)
        {
            // We require an exact match for generic signatures, so we only return signatures from the first
            // signature list and only if they have exact matches in the other signature lists.
            if (listIndex > 0)
            {
                return null;
            }
            for (var i = 1; i < len(signatureLists); i++)
            {
                if (findMatchingSignature(signatureLists[i], signature, false /*partialMatch*/, false /*ignoreThisTypes*/, false /*ignoreReturnTypes*/) == null)
                {
                    return null;
                }
            }
            return [signature];
        }
        Signature[] result = null;
        for (var i = 0; i < len(signatureLists); i++)
        {
            // Allow matching non-generic signatures to have excess parameters (as a fallback if exact parameter match is not found) and different return types.
            // Prefer matching this types if possible.
            Signature match;
            if (i == listIndex)
            {
                match = signature;
            }
            else
            {
                match = findMatchingSignature(signatureLists[i], signature, false /*partialMatch*/, false /*ignoreThisTypes*/, true /*ignoreReturnTypes*/);
                if (match == null)
                {
                    match = findMatchingSignature(signatureLists[i], signature, true /*partialMatch*/, false /*ignoreThisTypes*/, true /*ignoreReturnTypes*/);
                }
            }
            if (match == null)
            {
                return null;
            }
            result = CoreUtil.AppendIfUnique(result, match);
        }
        return result;
    }

    internal Signature findMatchingSignature(Signature[] signatureList, Signature signature, bool partialMatch, bool ignoreThisTypes, bool ignoreReturnTypes)
    {
        Func<Type, Type, Ternary> compareTypes = partialMatch ? compareTypesSubtypeOfFunc : compareTypesIdenticalFunc;
        foreach (var s in signatureList ?? [])
        {
            if (compareSignaturesIdentical(s, signature, partialMatch, ignoreThisTypes, ignoreReturnTypes, compareTypes) != 0)
            {
                return s;
            }
        }
        return null;
    }

    /**
     * See signatureRelatedTo, compareSignaturesIdentical
     */
    internal Ternary compareSignaturesIdentical(Signature source, Signature target, bool partialMatch, bool ignoreThisTypes, bool ignoreReturnTypes, Func<Type, Type, Ternary> compareTypes)
    {
        if (source == target)
        {
            return Ternary.True;
        }
        if (!isMatchingSignature(source, target, partialMatch))
        {
            return Ternary.False;
        }
        // Check that the two signatures have the same number of type parameters.
        if (len(source.TypeParameters()) != len(target.TypeParameters()))
        {
            return Ternary.False;
        }
        // Check that type parameter constraints and defaults match. If they do, instantiate the source
        // signature with the type parameters of the target signature and continue the comparison.
        if (len(target.TypeParameters()) != 0)
        {
            var mapper = newTypeMapper(source.TypeParameters(), target.TypeParameters());
            for (var i = 0; i < len(target.TypeParameters()); i++)
            {
                var s = source.TypeParameters()[i];
                var t = target.TypeParameters()[i];
                if (!(s == t || compareTypes(instantiateType(getConstraintOrUnknownFromTypeParameter(s), mapper), getConstraintOrUnknownFromTypeParameter(t)) != Ternary.False &&
                    compareTypes(instantiateType(getDefaultOrUnknownFromTypeParameter(s), mapper), getDefaultOrUnknownFromTypeParameter(t)) != Ternary.False))
                {
                    return Ternary.False;
                }
            }
            source = instantiateSignatureEx(source, mapper, true /*eraseTypeParameters*/);
        }
        var result = Ternary.True;
        if (!ignoreThisTypes)
        {
            var sourceThisType = getThisTypeOfSignature(source);
            if (sourceThisType != null)
            {
                var targetThisType = getThisTypeOfSignature(target);
                if (targetThisType != null)
                {
                    var related = compareTypes(sourceThisType, targetThisType);
                    if (related == Ternary.False)
                    {
                        return Ternary.False;
                    }
                    result &= related;
                }
            }
        }
        var targetParameterCount = getParameterCount(target);
        for (var i = 0; i < targetParameterCount; i++)
        {
            var s = getTypeAtPosition(source, i);
            var t = getTypeAtPosition(target, i);
            var related = compareTypes(t, s);
            if (related == Ternary.False)
            {
                return Ternary.False;
            }
            result &= related;
        }
        if (!ignoreReturnTypes)
        {
            var sourceTypePredicate = getTypePredicateOfSignature(source);
            var targetTypePredicate = getTypePredicateOfSignature(target);
            if (sourceTypePredicate != null || targetTypePredicate != null)
            {
                result &= compareTypePredicatesIdentical(sourceTypePredicate, targetTypePredicate, compareTypes);
            }
            else
            {
                result &= compareTypes(getReturnTypeOfSignature(source), getReturnTypeOfSignature(target));
            }
        }
        return result;
    }

    internal bool isMatchingSignature(Signature source, Signature target, bool partialMatch)
    {
        var sourceParameterCount = getParameterCount(source);
        var targetParameterCount = getParameterCount(target);
        var sourceMinArgumentCount = getMinArgumentCount(source);
        var targetMinArgumentCount = getMinArgumentCount(target);
        var sourceHasRestParameter = hasEffectiveRestParameter(source);
        var targetHasRestParameter = hasEffectiveRestParameter(target);
        // A source signature matches a target signature if the two signatures have the same number of required,
        // optional, and rest parameters.
        if (sourceParameterCount == targetParameterCount && sourceMinArgumentCount == targetMinArgumentCount && sourceHasRestParameter == targetHasRestParameter)
        {
            return true;
        }
        // A source signature partially matches a target signature if the target signature has no fewer required
        // parameters
        if (partialMatch && sourceMinArgumentCount <= targetMinArgumentCount)
        {
            return true;
        }
        return false;
    }

    internal bool compareTypeParametersIdentical(Type[] sourceParams, Type[] targetParams)
    {
        if (len(sourceParams) != len(targetParams))
        {
            return false;
        }
        var mapper = newTypeMapper(targetParams, sourceParams);
        for (var i = 0; i < len(sourceParams); i++)
        {
            var source = sourceParams[i];
            var target = targetParams[i];
            if (source == target)
            {
                continue;
            }
            // We instantiate the target type parameter constraints into the source types so we can recognize `<T, U extends T>` as the same as `<A, B extends A>`
            if (!isTypeIdenticalTo(CoreUtil.OrElse(getConstraintFromTypeParameter(source), unknownType), instantiateType(CoreUtil.OrElse(getConstraintFromTypeParameter(target), unknownType), mapper)))
            {
                return false;
            }
            // We don't compare defaults - we just use the type parameter defaults from the first signature that seems to match.
            // It might make sense to combine these defaults in the future, but doing so intelligently requires knowing
            // if the parameter is used covariantly or contravariantly (so we intersect if it's used like a parameter or union if used like a return type)
            // and, since it's just an inference _default_, just picking one arbitrarily works OK.
        }
        return true;
    }

    internal Ternary compareTypePredicatesIdentical(TypePredicate source, TypePredicate target, Func<Type, Type, Ternary> compareTypes)
    {
        if (source == null || target == null || !typePredicateKindsMatch(source, target))
        {
            return Ternary.False;
        }
        if (source.t == target.t)
        {
            return Ternary.True;
        }
        if (source.t != null && target.t != null)
        {
            return compareTypes(source.t, target.t);
        }
        return Ternary.False;
    }

    internal Type getEffectiveConstraintOfIntersection(Type[] types, bool targetIsUnion)
    {
        List<Type> constraints = null;
        var hasDisjointDomainType = false;
        foreach (var t in types)
        {
            if ((t.flags & TypeFlags.Instantiable) != 0)
            {
                // We keep following constraints as long as we have an instantiable type that is known
                // not to be circular or infinite (hence we stop on index access types).
                var constraint = getConstraintOfType(t);
                while (constraint != null && (constraint.flags & (TypeFlags.TypeParameter | TypeFlags.Index | TypeFlags.Conditional)) != 0)
                {
                    constraint = getConstraintOfType(constraint);
                }
                if (constraint != null)
                {
                    (constraints ??= new()).Add(constraint);
                    if (targetIsUnion)
                    {
                        constraints.Add(t);
                    }
                }
            }
            else if ((t.flags & TypeFlags.DisjointDomains) != 0 || IsEmptyAnonymousObjectType(t))
            {
                hasDisjointDomainType = true;
            }
        }
        // If the target is a union type or if we are intersecting with types belonging to one of the
        // disjoint domains, we may end up producing a constraint that hasn't been examined before.
        if (constraints != null && (targetIsUnion || hasDisjointDomainType))
        {
            if (hasDisjointDomainType)
            {
                // We add any types belong to one of the disjoint domains because they might cause the final
                // intersection operation to reduce the union constraints.
                foreach (var t in types)
                {
                    if ((t.flags & TypeFlags.DisjointDomains) != 0 || IsEmptyAnonymousObjectType(t))
                    {
                        constraints.Add(t);
                    }
                }
            }
            // The source types were normalized; ensure the result is normalized too.
            return getNormalizedType(getIntersectionTypeEx(asSpan(constraints), IntersectionFlags.NoConstraintReduction, null), false /*writing*/);
        }
        return null;
    }

    internal bool templateLiteralTypesDefinitelyUnrelated(TemplateLiteralType source, TemplateLiteralType target)
    {
        // Two template literal types with differences in their starting or ending text spans are definitely unrelated.
        // UTF16: prefix/suffix comparisons of the shorter length give the same answer on UTF-16 units as on UTF-8 bytes.
        var sourceStart = source.texts[0];
        var targetStart = target.texts[0];
        var sourceEnd = source.texts[source.texts.Length - 1];
        var targetEnd = target.texts[target.texts.Length - 1];
        var startLen = Math.Min(sourceStart.Length, targetStart.Length);
        var endLen = Math.Min(sourceEnd.Length, targetEnd.Length);
        return !sourceStart.AsSpan(0, startLen).SequenceEqual(targetStart.AsSpan(0, startLen)) ||
            !sourceEnd.AsSpan(sourceEnd.Length - endLen).SequenceEqual(targetEnd.AsSpan(targetEnd.Length - endLen));
    }

    // isDefinitelyNotRelatedToTemplateLiteral reports whether source cannot be related to the
    // template literal type target, using only the literal text spans of both types. It must
    // return true only when isTypeMatchedByTemplateLiteralType(source, target) would return false
    // and no other branch of the relation could succeed.
    internal bool isDefinitelyNotRelatedToTemplateLiteral(Type source, TemplateLiteralType target, Relation relation)
    {
        var targetTexts = target.texts;
        var last = targetTexts.Length - 1;
        var targetStart = targetTexts[0];
        var targetEnd = targetTexts[last];
        if ((source.flags & TypeFlags.StringLiteral) != 0)
        {
            var value = getStringLiteralValue(source);
            if (value.Length < targetStart.Length + targetEnd.Length || !value.StartsWith(targetStart, StringComparison.Ordinal) || !value.EndsWith(targetEnd, StringComparison.Ordinal))
            {
                return true;
            }
            // Each non-empty middle text span of the target must occur, in order, in the
            // remaining source text.
            var middle = value.Substring(targetStart.Length, value.Length - targetEnd.Length - targetStart.Length);
            var pos = 0;
            for (var i = 1; i < last; i++)
            {
                var delim = targetTexts[i];
                if (delim.Length > 0)
                {
                    var d = middle.IndexOf(delim, pos, StringComparison.Ordinal);
                    if (d < 0)
                    {
                        return true;
                    }
                    pos = d + delim.Length;
                }
            }
            return false;
        }
        if ((source.flags & TypeFlags.TemplateLiteral) != 0)
        {
            var s = source.AsTemplateLiteralType();
            if (relation == comparableRelation)
            {
                return templateLiteralTypesDefinitelyUnrelated(s, target);
            }
            var sourceStart = s.texts[0];
            var sourceEnd = s.texts[s.texts.Length - 1];
            if (sourceStart.StartsWith(targetStart, StringComparison.Ordinal) && sourceEnd.EndsWith(targetEnd, StringComparison.Ordinal))
            {
                return false;
            }
            // Only reject concrete sources; placeholders that are type variables or other
            // instantiable types can relate through other paths.
            return CoreUtil.Every(s.types, static t => (t.flags & TypeFlags.Primitive) != 0 && (t.flags & TypeFlags.Instantiable) == 0);
        }
        return false;
    }

    internal bool isTypeMatchedByTemplateLiteralType(Type source, TemplateLiteralType target, TypeComparer compareTypes)
    {
        var inferences = inferTypesFromTemplateLiteralType(source, target, compareTypes);
        if (inferences != null)
        {
            for (var i = 0; i < inferences.Length; i++)
            {
                if (!isValidTypeForTemplateLiteralPlaceholder(inferences[i], target.types[i], compareTypes))
                {
                    return false;
                }
            }
            return true;
        }
        return false;
    }

    internal Type[] inferTypesFromTemplateLiteralType(Type source, TemplateLiteralType target, TypeComparer compareTypes)
    {
        if ((source.flags & TypeFlags.StringLiteral) != 0)
        {
            return inferFromLiteralPartsToTemplateLiteral([getStringLiteralValue(source)], null, target);
        }
        if ((source.flags & TypeFlags.TemplateLiteral) != 0)
        {
            if (CoreUtil.SliceEqual<string>(source.AsTemplateLiteralType().texts, target.texts))
            {
                // State, not a closure over the parameters (which would be allocated on every call).
                return CoreUtil.MapIndex(source.AsTemplateLiteralType().types, (c: this, target, compareTypes), static (st, s, i) =>
                {
                    if (st.compareTypes(st.c.getBaseConstraintOrType(s), st.c.getBaseConstraintOrType(st.target.types[i]), false /*partialMatch*/) != Ternary.False)
                    {
                        return s;
                    }
                    return st.c.getStringLikeTypeForType(s);
                });
            }
            return inferFromLiteralPartsToTemplateLiteral(source.AsTemplateLiteralType().texts, source.AsTemplateLiteralType().types, target);
        }
        return null;
    }

    // This function infers from the text parts and type parts of a source literal to a target template literal. The number
    // of text parts is always one more than the number of type parts, and a source string literal is treated as a source
    // with one text part and zero type parts. The function returns an array of inferred string or template literal types
    // corresponding to the placeholders in the target template literal, or undefined if the source doesn't match the target.
    //
    // We first check that the starting source text part matches the starting target text part, and that the ending source
    // text part ends matches the ending target text part. We then iterate through the remaining target text parts, finding
    // a match for each in the source and inferring string or template literal types created from the segments of the source
    // that occur between the matches. During this iteration, seg holds the index of the current text part in the sourceTexts
    // array and pos holds the current character position in the current text part.
    //
    // Consider inference from type `<<${string}>.<${number}-${number}>>` to type `<${string}.${string}>`, i.e.
    //
    //	sourceTexts = ['<<', '>.<', '-', '>>']
    //	sourceTypes = [string, number, number]
    //	target.texts = ['<', '.', '>']
    //
    // We first match '<' in the target to the start of '<<' in the source and '>' in the target to the end of '>>' in
    // the source. The first match for the '.' in target occurs at character 1 in the source text part at index 1, and thus
    // the first inference is the template literal type `<${string}>`. The remainder of the source makes up the second
    // inference, the template literal type `<${number}-${number}>`.
    internal Type[] inferFromLiteralPartsToTemplateLiteral(string[] sourceTexts, Type[] sourceTypes, TemplateLiteralType target)
    {
        var lastSourceIndex = sourceTexts.Length - 1;
        var sourceStartText = sourceTexts[0];
        var sourceEndText = sourceTexts[lastSourceIndex];
        var targetTexts = target.texts;
        var lastTargetIndex = targetTexts.Length - 1;
        var targetStartText = targetTexts[0];
        var targetEndText = targetTexts[lastTargetIndex];
        if (lastSourceIndex == 0 && sourceStartText.Length < targetStartText.Length + targetEndText.Length || !sourceStartText.StartsWith(targetStartText, StringComparison.Ordinal) || !sourceEndText.EndsWith(targetEndText, StringComparison.Ordinal))
        {
            return null;
        }
        var remainingEndText = sourceEndText.Substring(0, sourceEndText.Length - targetEndText.Length);
        var seg = 0;
        var pos = targetStartText.Length;
        List<Type> matches = null;
        string getSourceText(int index)
        {
            if (index < lastSourceIndex)
            {
                return sourceTexts[index];
            }
            return remainingEndText;
        }
        void addMatch(int s, int p)
        {
            Type matchType;
            if (s == seg)
            {
                matchType = getStringLiteralType(StringUtil.CombineSurrogatePairs(getSourceText(s).Substring(pos, p - pos)));
            }
            else
            {
                var matchTexts = new string[s - seg + 1];
                matchTexts[0] = sourceTexts[seg].Substring(pos);
                Array.Copy(sourceTexts, seg + 1, matchTexts, 1, s - seg - 1);
                matchTexts[s - seg] = getSourceText(s).Substring(0, p);
                matchType = getTemplateLiteralType(matchTexts, sourceTypes.AsSpan(seg, s - seg).ToArray());
            }
            (matches ??= new()).Add(matchType);
            seg = s;
            pos = p;
        }
        for (var i = 1; i < lastTargetIndex; i++)
        {
            var delim = targetTexts[i];
            if (delim.Length > 0)
            {
                var s = seg;
                var p = pos;
                while (true)
                {
                    var d = getSourceText(s).IndexOf(delim, p, StringComparison.Ordinal);
                    if (d >= 0)
                    {
                        p = d;
                        break;
                    }
                    s++;
                    if (s == sourceTexts.Length)
                    {
                        return null;
                    }
                    p = 0;
                }
                addMatch(s, p);
                pos += delim.Length;
            }
            else
            {
                var sourceText = getSourceText(seg);
                if (pos < sourceText.Length)
                {
                    // Consume one code point at a time, matching the string iterator
                    // (`[x, ..._] = s`) rather than UTF-16 code-unit indexing (`s[0]`).
                    // DecodeJSStringRune is required rather than utf8.DecodeRuneInString
                    // because a lone surrogate is stored as an invalid-UTF-8 sentinel;
                    // utf8 would treat that as an error and advance a single byte,
                    // breaking the sentinel into stray bytes, whereas DecodeJSStringRune
                    // pulls the whole sentinel off as one code point.
                    //
                    // This intentionally diverges from Strada, which advances one UTF-16
                    // code unit at a time (`s[0]` semantics) and therefore splits a
                    // supplementary code point such as an emoji into its surrogate
                    // halves. If we ever need to match that, expand sourceTexts and
                    // targetTexts into code-unit space up front with a SplitSurrogatePairs
                    // helper (the inverse of CombineSurrogatePairs) and decode by code
                    // unit here; the CombineSurrogatePairs call in addMatch already
                    // recombines captured halves back into canonical form.
                    var (_, size) = StringUtil.DecodeJSStringRune(sourceText, pos);
                    addMatch(seg, pos + size);
                }
                else if (seg < lastSourceIndex)
                {
                    addMatch(seg + 1, 0);
                }
                else
                {
                    return null;
                }
            }
        }
        addMatch(lastSourceIndex, getSourceText(lastSourceIndex).Length);
        return matches?.ToArray();
    }

    internal Type getStringLikeTypeForType(Type t)
    {
        if ((t.flags & (TypeFlags.Any | TypeFlags.StringLike)) != 0)
        {
            return t;
        }
        return getTemplateLiteralType(["", ""], [t]);
    }

    internal bool isValidTypeForTemplateLiteralPlaceholder(Type source, Type target, TypeComparer compareTypes)
    {
        if ((target.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Every(target.Types(), t => t == emptyTypeLiteralType || isValidTypeForTemplateLiteralPlaceholder(source, t, compareTypes));
        }
        if ((target.flags & TypeFlags.String) != 0 || compareTypes(source, target, false) != Ternary.False)
        {
            return true;
        }
        if ((source.flags & TypeFlags.StringLiteral) != 0)
        {
            var value = getStringLiteralValue(source);
            return (target.flags & TypeFlags.Number) != 0 && isValidNumberString(value, false /*roundTripOnly*/) ||
                (target.flags & TypeFlags.BigInt) != 0 && isValidBigIntString(value, false /*roundTripOnly*/) ||
                (target.flags & (TypeFlags.BooleanLiteral | TypeFlags.Nullable)) != 0 && value == target.AsIntrinsicType().intrinsicName ||
                (target.flags & TypeFlags.StringMapping) != 0 && isMemberOfStringMapping(source, target) ||
                (target.flags & TypeFlags.TemplateLiteral) != 0 && isTypeMatchedByTemplateLiteralType(source, target.AsTemplateLiteralType(), compareTypes);
        }
        if ((source.flags & TypeFlags.TemplateLiteral) != 0)
        {
            var texts = source.AsTemplateLiteralType().texts;
            return texts.Length == 2 && texts[0] == "" && texts[1] == "" && compareTypes(source.AsTemplateLiteralType().types[0], target, false) != Ternary.False;
        }
        return false;
    }

    internal bool isMemberOfStringMapping(Type source, Type target)
    {
        if ((target.flags & TypeFlags.Any) != 0)
        {
            return true;
        }
        if ((target.flags & (TypeFlags.String | TypeFlags.TemplateLiteral)) != 0)
        {
            return isTypeAssignableTo(source, target);
        }
        if ((target.flags & TypeFlags.StringMapping) != 0)
        {
            // We need to see whether applying the same mappings of the target
            // onto the source would produce an identical type *and* that
            // it's compatible with the inner-most non-string-mapped type.
            //
            // The intuition here is that if same mappings don't affect the source at all,
            // and the source is compatible with the unmapped target, then they must
            // still reside in the same domain.
            var (mapped, inner) = applyTargetStringMappingToSource(source, target);
            return mapped == source && isMemberOfStringMapping(source, inner);
        }
        return false;
    }

    internal (Type, Type) applyTargetStringMappingToSource(Type source, Type target)
    {
        var inner = target.AsStringMappingType().target;
        if ((inner.flags & TypeFlags.StringMapping) != 0)
        {
            (source, inner) = applyTargetStringMappingToSource(source, inner);
        }
        return (getStringMappingType(target.symbol, source), inner);
    }
}

public static partial class CheckerUtil
{
    internal static string visibilityToString(ModifierFlags flags)
    {
        if (flags == ModifierFlags.Private)
        {
            return "private";
        }
        if (flags == ModifierFlags.Protected)
        {
            return "protected";
        }
        return "public";
    }
}

// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 13400-14982: object literals and spreads,
// const contexts, narrowed symbol types, resolved symbols, diagnostics, symbol creation, symbol merging, alias targets of
// import-equals, import clauses, module defaults and namespace imports/exports)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Symbol[] getExactOptionalUnassignableProperties(Type source, Type target)
    {
        if (isTupleType(source) && isTupleType(target))
        {
            return null;
        }
        return CoreUtil.Filter(getPropertiesOfType(target), targetProp =>
            isExactOptionalPropertyMismatch(getTypeOfPropertyOfType(source, targetProp.Name()), getTypeOfSymbol(targetProp)));
    }

    internal bool isExactOptionalPropertyMismatch(Type source, Type target)
    {
        return source != null && target != null && maybeTypeOfKind(source, TypeFlags.Undefined) && containsMissingType(target);
    }

    internal bool checkReferenceExpression(Node expr, Message invalidReferenceMessage, Message invalidOptionalChainMessage)
    {
        // References are combinations of identifiers, parentheses, and property accesses.
        var node = AstUtil.SkipOuterExpressions(expr, OuterExpressionKinds.OEKAssertions | OuterExpressionKinds.OEKParentheses);
        if (node.Kind != Kind.Identifier && !AstUtil.IsAccessExpression(node))
        {
            error(expr, invalidReferenceMessage);
            return false;
        }
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            error(expr, invalidOptionalChainMessage);
            return false;
        }
        return true;
    }

    internal Type checkObjectLiteral(Node node, CheckMode checkMode)
    {
        // Expando object literals have empty properties but filled exports
        if (len(node.Properties()) == 0 && node.Symbol() != null && node.Symbol().Exports().Len() != 0)
        {
            var expando = newAnonymousType(node.Symbol(), node.Symbol().Exports(), null, null, null);
            if (AstUtil.IsInJSFile(node) && !AstUtil.IsInJsonFile(node))
            {
                expando.objectFlags |= ObjectFlags.JSLiteral;
            }
            // An expando object literal has no property children (len == 0), so there
            // is nothing to check here.
            return expando;
        }
        checkNodeDeferred(node);
        var inDestructuringPattern = AstUtil.IsAssignmentTarget(node);
        // Grammar checking
        checkGrammarObjectLiteralExpression(node.AsObjectLiteralExpression(), inDestructuringPattern);
        SymbolTable allPropertiesTable = null;
        if (strictNullChecks)
        {
            allPropertiesTable = AstUtil.NewSymbolTable();
        }
        var propertiesTable = AstUtil.NewSymbolTable();
        List<Symbol> propertiesArray = null;
        var spread = emptyObjectType;
        pushCachedContextualType(node);
        var contextualType = getApparentTypeOfContextualType(node, ContextFlags.None);
        var contextualTypeHasPattern = false;
        if (contextualType != null)
        {
            if (patternForType.TryGetValue(contextualType, out var pattern) && pattern != null && (AstUtil.IsObjectBindingPattern(pattern) || AstUtil.IsObjectLiteralExpression(pattern)))
            {
                contextualTypeHasPattern = true;
            }
        }
        var inConstContext = isConstContext(node);
        CheckFlags checkFlags = 0;
        if (inConstContext)
        {
            checkFlags = CheckFlags.Readonly;
        }
        var objectFlags = ObjectFlags.FreshLiteral;
        var patternWithComputedProperties = false;
        var hasComputedStringProperty = false;
        var hasComputedNumberProperty = false;
        var hasComputedSymbolProperty = false;
        // Spreads may cause an early bail; ensure computed names are always checked (this is cached)
        // As otherwise they may not be checked until exports for the type at this position are retrieved,
        // which may never occur.
        foreach (var elem in node.Properties())
        {
            if (elem.Name() != null && AstUtil.IsComputedPropertyName(elem.Name()))
            {
                checkComputedPropertyName(elem.Name());
            }
        }
        var offset = 0;
        Type createObjectLiteralType()
        {
            List<IndexInfo> indexInfos = null;
            var isReadonly = isConstContext(node);
            var rest = propertiesArray == null ? null : propertiesArray.GetRange(offset, propertiesArray.Count - offset).ToArray();
            if (hasComputedStringProperty)
            {
                (indexInfos ??= new()).Add(getObjectLiteralIndexInfo(isReadonly, rest, stringType));
            }
            if (hasComputedNumberProperty)
            {
                (indexInfos ??= new()).Add(getObjectLiteralIndexInfo(isReadonly, rest, numberType));
            }
            if (hasComputedSymbolProperty)
            {
                (indexInfos ??= new()).Add(getObjectLiteralIndexInfo(isReadonly, rest, esSymbolType));
            }
            var result = newAnonymousType(node.Symbol(), propertiesTable, null, null, indexInfos?.ToArray());
            result.objectFlags |= objectFlags | ObjectFlags.ObjectLiteral | ObjectFlags.ContainsObjectOrArrayLiteral;
            if (contextualType == null && AstUtil.IsInJSFile(node) && !AstUtil.IsInJsonFile(node))
            {
                result.objectFlags |= ObjectFlags.JSLiteral;
            }
            if (patternWithComputedProperties)
            {
                result.objectFlags |= ObjectFlags.ObjectLiteralPatternWithComputedProperties;
            }
            if (inDestructuringPattern)
            {
                patternForType[result] = node;
            }
            return result;
        }
        foreach (var memberDecl in node.Properties())
        {
            var member = getSymbolOfDeclaration(memberDecl);
            Type computedNameType = null;
            if (memberDecl.Name() != null && memberDecl.Name().Kind == Kind.ComputedPropertyName)
            {
                computedNameType = checkComputedPropertyName(memberDecl.Name());
            }
            if (AstUtil.IsPropertyAssignment(memberDecl) || AstUtil.IsShorthandPropertyAssignment(memberDecl) || AstUtil.IsObjectLiteralMethod(memberDecl))
            {
                Type t;
                switch (memberDecl.Kind)
                {
                    case Kind.PropertyAssignment:
                        t = checkPropertyAssignment(memberDecl, checkMode);
                        break;
                    case Kind.ShorthandPropertyAssignment:
                        t = checkShorthandPropertyAssignment(memberDecl, inDestructuringPattern, checkMode);
                        break;
                    default:
                        t = checkObjectLiteralMethod(memberDecl, checkMode);
                        break;
                }
                objectFlags |= t.objectFlags & ObjectFlags.PropagatingFlags;
                Type nameType = null;
                if (computedNameType != null && isTypeUsableAsPropertyName(computedNameType))
                {
                    nameType = computedNameType;
                }
                Symbol prop;
                if (nameType != null)
                {
                    prop = newSymbolEx(SymbolFlags.Property | member.Flags(), getPropertyNameFromType(nameType), checkFlags | CheckFlags.Late);
                }
                else
                {
                    prop = newSymbolEx(SymbolFlags.Property | member.Flags(), member.Name(), checkFlags);
                }
                ref var links = ref valueSymbolLinks.Get(prop);
                if (nameType != null)
                {
                    links.setNameType(this, nameType);
                }
                if (inDestructuringPattern && hasDefaultValue(memberDecl))
                {
                    // If object literal is an assignment pattern and if the assignment pattern specifies a default value
                    // for the property, make the property optional.
                    prop.SetFlags(prop.Flags() | SymbolFlags.Optional);
                }
                else if (contextualTypeHasPattern && (contextualType.objectFlags & ObjectFlags.ObjectLiteralPatternWithComputedProperties) == 0)
                {
                    // If object literal is contextually typed by the implied type of a binding pattern, and if the
                    // binding pattern specifies a default value for the property, make the property optional.
                    var impliedProp = getPropertyOfType(contextualType, member.Name());
                    if (impliedProp != null)
                    {
                        prop.SetFlags(prop.Flags() | impliedProp.Flags() & SymbolFlags.Optional);
                    }
                    else if (getIndexInfoOfType(contextualType, stringType) == null)
                    {
                        error(memberDecl.Name(), Diagnostics.Object_literal_may_only_specify_known_properties_and_0_does_not_exist_in_type_1, symbolToString(member), TypeToString(contextualType));
                    }
                }
                prop.SetDeclarations(member.Declarations());
                prop.SetParent(member.Parent());
                prop.SetValueDeclaration(member.ValueDeclaration());
                links.resolvedType = t;
                links.target = member;
                member = prop;
                if (allPropertiesTable != null)
                {
                    allPropertiesTable.Set(prop.Name(), prop);
                }
                if (contextualType != null && (checkMode & CheckMode.Inferential) != 0 && (checkMode & CheckMode.SkipContextSensitive) == 0 && (AstUtil.IsPropertyAssignment(memberDecl) || AstUtil.IsMethodDeclaration(memberDecl)) && isContextSensitive(memberDecl))
                {
                    var inferenceContext = getInferenceContext(node);
                    // In CheckMode.Inferential we should always have an inference context
                    var inferenceNode = memberDecl;
                    if (AstUtil.IsPropertyAssignment(memberDecl))
                    {
                        inferenceNode = memberDecl.Initializer();
                    }
                    addIntraExpressionInferenceSite(inferenceContext, inferenceNode, t);
                }
            }
            else if (memberDecl.Kind == Kind.SpreadAssignment)
            {
                if (len(propertiesArray) > 0)
                {
                    spread = getSpreadType(spread, createObjectLiteralType(), node.Symbol(), objectFlags, inConstContext);
                    propertiesArray = null;
                    propertiesTable = AstUtil.NewSymbolTable();
                    hasComputedStringProperty = false;
                    hasComputedNumberProperty = false;
                    hasComputedSymbolProperty = false;
                }
                var t = getReducedType(checkExpressionEx(memberDecl.Expression(), checkMode & CheckMode.Inferential));
                if (isValidSpreadType(t))
                {
                    var mergedType = tryMergeUnionOfObjectTypeAndEmptyObject(t, inConstContext);
                    if (allPropertiesTable != null)
                    {
                        checkSpreadPropOverrides(mergedType, allPropertiesTable, memberDecl);
                    }
                    offset = len(propertiesArray);
                    if (isErrorType(spread))
                    {
                        continue;
                    }
                    spread = getSpreadType(spread, mergedType, node.Symbol(), objectFlags, inConstContext);
                }
                else
                {
                    error(memberDecl, Diagnostics.Spread_types_may_only_be_created_from_object_types);
                    spread = errorType;
                }
                continue;
            }
            else
            {
                // TypeScript 1.0 spec (April 2014)
                // A get accessor declaration is processed in the same manner as
                // an ordinary function declaration(section 6.1) with no parameters.
                // A set accessor declaration is processed in the same manner
                // as an ordinary function declaration with a single parameter and a Void return type.
                Debug.Assert(memberDecl.Kind == Kind.GetAccessor || memberDecl.Kind == Kind.SetAccessor);
                checkNodeDeferred(memberDecl);
            }
            if (computedNameType != null && (computedNameType.flags & TypeFlags.StringOrNumberLiteralOrUnique) == 0)
            {
                if (isTypeAssignableTo(computedNameType, stringNumberSymbolType))
                {
                    if (isTypeAssignableTo(computedNameType, numberType))
                    {
                        hasComputedNumberProperty = true;
                    }
                    else if (isTypeAssignableTo(computedNameType, esSymbolType))
                    {
                        hasComputedSymbolProperty = true;
                    }
                    else
                    {
                        hasComputedStringProperty = true;
                    }
                    if (inDestructuringPattern)
                    {
                        patternWithComputedProperties = true;
                    }
                }
            }
            else
            {
                propertiesTable.Set(member.Name(), member);
            }
            (propertiesArray ??= new()).Add(member);
        }
        popContextualType();
        if (isErrorType(spread))
        {
            return errorType;
        }
        if (spread != emptyObjectType)
        {
            if (len(propertiesArray) > 0)
            {
                spread = getSpreadType(spread, createObjectLiteralType(), node.Symbol(), objectFlags, inConstContext);
                propertiesArray = null;
                propertiesTable = AstUtil.NewSymbolTable();
                hasComputedStringProperty = false;
                hasComputedNumberProperty = false;
            }
            // remap the raw emptyObjectType fed in at the top into a fresh empty object literal type, unique to this use site
            return mapType(spread, t =>
            {
                if (t == emptyObjectType)
                {
                    return createObjectLiteralType();
                }
                return t;
            });
        }
        return createObjectLiteralType();
    }

    internal void checkContextualDeprecations(Node node)
    {
        var contextualType = getApparentTypeOfContextualType(node, ContextFlags.None);
        foreach (var property in node.Properties())
        {
            if (isCanceled())
            {
                return;
            }
            if (property.Name() != null && !AstUtil.IsComputedPropertyName(property.Name()))
            {
                checkDeprecatedProperty(property.Name(), contextualType);
            }
        }
    }

    internal void checkDeprecatedProperty(Node name, Type contextualType)
    {
        if (contextualType == null)
        {
            return;
        }
        var prop = getPropertyOfType(contextualType, name.Text());
        if (prop == null || len(prop.Declarations()) == 0)
        {
            return;
        }
        if (isDeprecatedSymbol(prop))
        {
            addDeprecatedSuggestion(name, prop.Declarations(), name.Text());
        }
    }

    internal void checkSpreadPropOverrides(Type t, SymbolTable props, Node spread)
    {
        foreach (var right in getPropertiesOfType(t) ?? [])
        {
            if ((right.Flags() & SymbolFlags.Optional) == 0 && (right.CheckFlags() & CheckFlags.Partial) == 0)
            {
                var left = props.Get(right.Name());
                if (left != null)
                {
                    var diagnostic = error(left.ValueDeclaration(), Diagnostics.X_0_is_specified_more_than_once_so_this_usage_will_be_overwritten, left.Name());
                    diagnostic.AddRelatedInfo(NewDiagnosticForNode(spread, Diagnostics.This_spread_always_overwrites_this_property));
                }
            }
        }
    }

    /**
     * Since the source of spread types are object literals, which are not binary,
     * this function should be called in a left folding style, with left = previous result of getSpreadType
     * and right = the new element to be spread.
     */
    internal Type getSpreadType(Type left, Type right, Symbol symbol, ObjectFlags objectFlags, bool @readonly)
    {
        if ((left.flags & TypeFlags.Any) != 0 || (right.flags & TypeFlags.Any) != 0)
        {
            return anyType;
        }
        if ((left.flags & TypeFlags.Unknown) != 0 || (right.flags & TypeFlags.Unknown) != 0)
        {
            return unknownType;
        }
        if ((left.flags & TypeFlags.Never) != 0)
        {
            return right;
        }
        if ((right.flags & TypeFlags.Never) != 0)
        {
            return left;
        }
        left = tryMergeUnionOfObjectTypeAndEmptyObject(left, @readonly);
        if ((left.flags & TypeFlags.Union) != 0)
        {
            if (checkCrossProductUnion([left, right]))
            {
                return mapType(left, t => getSpreadType(t, right, symbol, objectFlags, @readonly));
            }
            return errorType;
        }
        right = tryMergeUnionOfObjectTypeAndEmptyObject(right, @readonly);
        if ((right.flags & TypeFlags.Union) != 0)
        {
            if (checkCrossProductUnion([left, right]))
            {
                return mapType(right, t => getSpreadType(left, t, symbol, objectFlags, @readonly));
            }
            return errorType;
        }
        if ((right.flags & (TypeFlags.BooleanLike | TypeFlags.NumberLike | TypeFlags.BigIntLike | TypeFlags.StringLike | TypeFlags.EnumLike | TypeFlags.NonPrimitive | TypeFlags.Index)) != 0)
        {
            return left;
        }
        if (isGenericObjectType(left) || isGenericObjectType(right))
        {
            if (isEmptyObjectType(left))
            {
                return right;
            }
            // When the left type is an intersection, we may need to merge the last constituent of the
            // intersection with the right type. For example when the left type is 'T & { a: string }'
            // and the right type is '{ b: string }' we produce 'T & { a: string, b: string }'.
            if ((left.flags & TypeFlags.Intersection) != 0)
            {
                var types = left.Types();
                var lastLeft = types[types.Length - 1];
                if (isNonGenericObjectType(lastLeft) && isNonGenericObjectType(right))
                {
                    var newTypes = (Type[])types.Clone();
                    newTypes[newTypes.Length - 1] = getSpreadType(lastLeft, right, symbol, objectFlags, @readonly);
                    return getIntersectionType(newTypes);
                }
            }
            return getIntersectionType([left, right]);
        }
        var members = AstUtil.NewSymbolTable();
        var skippedPrivateMembers = new Set<string>();
        IndexInfo[] indexInfos;
        if (left == emptyObjectType)
        {
            indexInfos = getIndexInfosOfType(right);
        }
        else
        {
            indexInfos = getUnionIndexInfos([left, right]);
        }
        foreach (var rightProp in getPropertiesOfType(right) ?? [])
        {
            if ((getDeclarationModifierFlagsFromSymbol(rightProp) & (ModifierFlags.Private | ModifierFlags.Protected)) != 0)
            {
                skippedPrivateMembers.Add(rightProp.Name());
            }
            else if (isSpreadableProperty(rightProp))
            {
                members.Set(rightProp.Name(), getSpreadSymbol(rightProp, @readonly));
            }
        }

        foreach (var leftProp in getPropertiesOfType(left) ?? [])
        {
            if (skippedPrivateMembers.Has(leftProp.Name()) || !isSpreadableProperty(leftProp))
            {
                continue;
            }
            if (members.Get(leftProp.Name()) != null)
            {
                var rightProp = members.Get(leftProp.Name());
                var rightType = getTypeOfSymbol(rightProp);
                if ((rightProp.Flags() & SymbolFlags.Optional) != 0)
                {
                    var declarations = CoreUtil.Concatenate(leftProp.Declarations(), rightProp.Declarations());
                    var flags = SymbolFlags.Property | (leftProp.Flags() & SymbolFlags.Optional);
                    var result = newSymbol(flags, leftProp.Name());
                    ref var links = ref valueSymbolLinks.Get(result);
                    // Optimization: avoid calculating the union type if spreading into the exact same type.
                    // This is common, e.g. spreading one options bag into another where the bags have the
                    // same type, or have properties which overlap. If the unions are large, it may turn out
                    // to be expensive to perform subtype reduction.
                    var leftType = getTypeOfSymbol(leftProp);
                    var leftTypeWithoutUndefined = removeMissingOrUndefinedType(leftType);
                    var rightTypeWithoutUndefined = removeMissingOrUndefinedType(rightType);
                    if (leftTypeWithoutUndefined == rightTypeWithoutUndefined)
                    {
                        links.resolvedType = leftType;
                    }
                    else
                    {
                        links.resolvedType = getUnionTypeEx([leftType, rightTypeWithoutUndefined], UnionReduction.Subtype, null, null);
                    }
                    spreadLinks.Get(result).leftSpread = leftProp;
                    spreadLinks.Get(result).rightSpread = rightProp;
                    result.SetDeclarations(declarations);
                    links.setNameType(this, valueSymbolLinks.Get(leftProp).getNameType());
                    members.Set(leftProp.Name(), result);
                }
            }
            else
            {
                members.Set(leftProp.Name(), getSpreadSymbol(leftProp, @readonly));
            }
        }
        var spreadIndexInfos = CoreUtil.SameMap(indexInfos, info => getIndexInfoWithReadonly(info, @readonly));
        var spread = newAnonymousType(symbol, members, null, null, spreadIndexInfos);
        spread.objectFlags |= ObjectFlags.ObjectLiteral | ObjectFlags.ContainsObjectOrArrayLiteral | ObjectFlags.ContainsSpread | objectFlags;
        return spread;
    }

    internal IndexInfo getIndexInfoWithReadonly(IndexInfo info, bool @readonly)
    {
        if (info.isReadonly != @readonly)
        {
            return newIndexInfo(info.keyType, info.valueType, @readonly, info.declaration, info.components);
        }
        return info;
    }

    internal bool isValidSpreadType(Type t)
    {
        var s = removeDefinitelyFalsyTypes(mapType(t, getBaseConstraintOrType));
        return (s.flags & (TypeFlags.Any | TypeFlags.NonPrimitive | TypeFlags.Object | TypeFlags.InstantiableNonPrimitive)) != 0 ||
            (s.flags & TypeFlags.UnionOrIntersection) != 0 && CoreUtil.Every(s.Types(), isValidSpreadType);
    }

    internal IndexInfo[] getUnionIndexInfos(Type[] types)
    {
        var sourceInfos = getIndexInfosOfType(types[0]);
        List<IndexInfo> result = null;
        foreach (var info in sourceInfos ?? [])
        {
            var indexType = info.keyType;
            if (CoreUtil.Every(types, t => getIndexInfoOfType(t, indexType) != null))
            {
                var valueType = getUnionType(CoreUtil.Map(types, t => getIndexTypeOfType(t, indexType)));
                var isReadonly = CoreUtil.Some(types, t => getIndexInfoOfType(t, indexType).isReadonly);
                (result ??= new()).Add(newIndexInfo(indexType, valueType, isReadonly, null, null));
            }
        }
        return result?.ToArray();
    }

    internal bool isNonGenericObjectType(Type t)
    {
        return (t.flags & TypeFlags.Object) != 0 && !isGenericMappedType(t);
    }

    internal Type tryMergeUnionOfObjectTypeAndEmptyObject(Type t, bool @readonly)
    {
        if ((t.flags & TypeFlags.Union) == 0)
        {
            return t;
        }
        if (CoreUtil.Every(t.Types(), isEmptyObjectTypeOrSpreadsIntoEmptyObject))
        {
            var empty = CoreUtil.Find(t.Types(), isEmptyObjectType);
            if (empty != null)
            {
                return empty;
            }
            return emptyObjectType;
        }
        var firstType = CoreUtil.Find(t.Types(), t => !isEmptyObjectTypeOrSpreadsIntoEmptyObject(t));
        if (firstType == null)
        {
            return t;
        }
        var secondType = CoreUtil.Find(t.Types(), t => t != firstType && !isEmptyObjectTypeOrSpreadsIntoEmptyObject(t));
        if (secondType != null)
        {
            return t;
        }
        // gets the type as if it had been spread, but where everything in the spread is made optional
        var members = AstUtil.NewSymbolTable();
        foreach (var prop in getPropertiesOfType(firstType) ?? [])
        {
            if ((getDeclarationModifierFlagsFromSymbol(prop) & (ModifierFlags.Private | ModifierFlags.Protected)) != 0)
            {
                // do nothing, skip privates
            }
            else if (isSpreadableProperty(prop))
            {
                var isSetonlyAccessor = (prop.Flags() & SymbolFlags.SetAccessor) != 0 && (prop.Flags() & SymbolFlags.GetAccessor) == 0;
                var flags = SymbolFlags.Property | SymbolFlags.Optional;
                var result = newSymbolEx(flags, prop.Name(), prop.CheckFlags() & CheckFlags.Late | CoreUtil.IfElse(@readonly, CheckFlags.Readonly, (CheckFlags)0));
                ref var links = ref valueSymbolLinks.Get(result);
                if (isSetonlyAccessor)
                {
                    links.resolvedType = undefinedType;
                }
                else
                {
                    links.resolvedType = addOptionalityEx(getTypeOfSymbol(prop), true /*isProperty*/, true /*isOptional*/);
                }
                result.SetDeclarations(prop.Declarations());
                links.setNameType(this, valueSymbolLinks.Get(prop).getNameType());
                mappedSymbolLinks.Get(result).syntheticOrigin = prop;
                members.Set(prop.Name(), result);
            }
        }
        var spread = newAnonymousType(firstType.symbol, members, null, null, getIndexInfosOfType(firstType));
        spread.objectFlags |= ObjectFlags.ObjectLiteral | ObjectFlags.ContainsObjectOrArrayLiteral;
        return spread;
    }

    // We approximate own properties as non-methods plus methods that are inside the object literal
    internal bool isSpreadableProperty(Symbol prop)
    {
        return !CoreUtil.Some(prop.Declarations(), AstUtil.IsPrivateIdentifierClassElementDeclaration) && (prop.Flags() & (SymbolFlags.Method | SymbolFlags.GetAccessor | SymbolFlags.SetAccessor)) == 0 ||
            !CoreUtil.Some(prop.Declarations(), d => d.Parent != null && AstUtil.IsClassLike(d.Parent));
    }

    internal Symbol getSpreadSymbol(Symbol prop, bool @readonly)
    {
        var isSetonlyAccessor = (prop.Flags() & SymbolFlags.SetAccessor) != 0 && (prop.Flags() & SymbolFlags.GetAccessor) == 0;
        if (!isSetonlyAccessor && @readonly == isReadonlySymbol(prop))
        {
            return prop;
        }
        var flags = SymbolFlags.Property | (prop.Flags() & SymbolFlags.Optional);
        var result = newSymbolEx(flags, prop.Name(), prop.CheckFlags() & CheckFlags.Late | CoreUtil.IfElse(@readonly, CheckFlags.Readonly, (CheckFlags)0));
        ref var links = ref valueSymbolLinks.Get(result);
        if (isSetonlyAccessor)
        {
            links.resolvedType = undefinedType;
        }
        else
        {
            links.resolvedType = getTypeOfSymbol(prop);
        }
        result.SetDeclarations(prop.Declarations());
        links.setNameType(this, valueSymbolLinks.Get(prop).getNameType());
        mappedSymbolLinks.Get(result).syntheticOrigin = prop;
        return result;
    }

    internal bool isEmptyObjectTypeOrSpreadsIntoEmptyObject(Type t)
    {
        return isEmptyObjectType(t) || (t.flags & (TypeFlags.Null | TypeFlags.Undefined | TypeFlags.BooleanLike | TypeFlags.NumberLike | TypeFlags.BigIntLike | TypeFlags.StringLike | TypeFlags.EnumLike | TypeFlags.NonPrimitive | TypeFlags.Index)) != 0;
    }

    internal bool hasDefaultValue(Node node)
    {
        return AstUtil.IsBindingElement(node) && node.Initializer() != null ||
            AstUtil.IsPropertyAssignment(node) && hasDefaultValue(node.Initializer()) ||
            AstUtil.IsShorthandPropertyAssignment(node) && node.AsShorthandPropertyAssignment().ObjectAssignmentInitializer != null ||
            AstUtil.IsBinaryExpression(node) && node.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken;
    }

    internal bool isConstContext(Node node)
    {
        var parent = node.Parent;
        return AstUtil.IsConstAssertion(parent) ||
            isInlineImportAttributes(node) ||
            isValidConstAssertionArgument(node) && isConstTypeVariable(getContextualType(node, ContextFlags.None), 0) ||
            (AstUtil.IsParenthesizedExpression(parent) || AstUtil.IsArrayLiteralExpression(parent) || AstUtil.IsSpreadElement(parent)) && isConstContext(parent) ||
            (AstUtil.IsPropertyAssignment(parent) || AstUtil.IsShorthandPropertyAssignment(parent) || AstUtil.IsTemplateSpan(parent)) && isConstContext(parent.Parent);
    }

    internal bool isInlineImportAttributes(Node node)
    {
        if (!AstUtil.IsObjectLiteralExpression(node) || !AstUtil.IsPropertyAssignment(node.Parent) || node.Parent.Initializer() != node)
        {
            return false;
        }
        var property = node.Parent;
        if ((!AstUtil.IsIdentifier(property.Name()) && !AstUtil.IsStringLiteralLike(property.Name())) || property.Name().Text() != "with")
        {
            return false;
        }
        var options = property.Parent;
        if (!AstUtil.IsObjectLiteralExpression(options))
        {
            return false;
        }
        var importCall = AstUtil.FindAncestor(options, AstUtil.IsImportCall);
        return importCall != null && len(importCall.Arguments()) > 1 && AstUtil.SkipParentheses(importCall.Arguments()[1]) == options;
    }

    internal bool isValidConstAssertionArgument(Node node)
    {
        switch (node.Kind)
        {
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.ArrayLiteralExpression:
            case Kind.ObjectLiteralExpression:
            case Kind.TemplateExpression:
                return true;
            case Kind.ParenthesizedExpression:
                return isValidConstAssertionArgument(node.Expression());
            case Kind.PrefixUnaryExpression:
            {
                var op = node.AsPrefixUnaryExpression().Operator;
                var arg = node.AsPrefixUnaryExpression().Operand;
                return op == Kind.MinusToken && (arg.Kind == Kind.NumericLiteral || arg.Kind == Kind.BigIntLiteral) || op == Kind.PlusToken && arg.Kind == Kind.NumericLiteral;
            }
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            {
                var expr = AstUtil.SkipParentheses(node.Expression());
                Symbol symbol = null;
                if (AstUtil.IsEntityNameExpression(expr))
                {
                    symbol = resolveEntityName(expr, SymbolFlags.Value, true /*ignoreErrors*/, false, null);
                }
                return symbol != null && (symbol.Flags() & SymbolFlags.Enum) != 0;
            }
        }
        return false;
    }

    internal bool isConstTypeVariable(Type t, int depth)
    {
        if (depth >= 5 || t == null)
        {
            return false;
        }
        if ((t.flags & TypeFlags.TypeParameter) != 0)
        {
            return t.symbol != null && CoreUtil.Some(t.symbol.Declarations(), static d => AstUtil.HasSyntacticModifier(d, ModifierFlags.Const));
        }
        else if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
        {
            // State, not a closure over depth (which would be allocated on every call).
            return CoreUtil.Some(t.Types(), (c: this, depth), static (st, s) => st.c.isConstTypeVariable(s, st.depth));
        }
        else if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            return isConstTypeVariable(t.AsIndexedAccessType().objectType, depth + 1);
        }
        else if ((t.flags & TypeFlags.Conditional) != 0)
        {
            return isConstTypeVariable(getConstraintOfConditionalType(t), depth + 1);
        }
        else if ((t.flags & TypeFlags.Substitution) != 0)
        {
            return isConstTypeVariable(t.AsSubstitutionType().baseType, depth);
        }
        else if ((t.objectFlags & ObjectFlags.Mapped) != 0)
        {
            var typeVariable = getHomomorphicTypeVariable(t);
            return typeVariable != null && isConstTypeVariable(typeVariable, depth);
        }
        else if (isGenericTupleType(t))
        {
            var elementTypes = getElementTypes(t);
            for (var i = 0; i < elementTypes.Length; i++)
            {
                var s = elementTypes[i];
                if ((t.TargetTupleType().elementInfos[i].flags & ElementFlags.Variadic) != 0 && isConstTypeVariable(s, depth))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal Type checkPropertyAssignment(Node node, CheckMode checkMode)
    {
        // Do not use hasDynamicName here, because that returns false for well known symbols.
        // We want to perform checkComputedPropertyName for all computed properties, including
        // well known symbols.
        if (AstUtil.IsComputedPropertyName(node.Name()))
        {
            checkComputedPropertyName(node.Name());
        }
        var initializerType = checkExpressionForMutableLocation(node.Initializer(), checkMode);
        if (node.Type() != null)
        {
            var t = getTypeFromTypeNode(node.Type());
            checkTypeAssignableToAndOptionallyElaborate(initializerType, t, node, node.Initializer(), null /*headMessage*/, null);
            return t;
        }
        return initializerType;
    }

    internal Type checkShorthandPropertyAssignment(Node node, bool inDestructuringPattern, CheckMode checkMode)
    {
        Node expr = null;
        if (!inDestructuringPattern)
        {
            expr = node.AsShorthandPropertyAssignment().ObjectAssignmentInitializer;
        }
        if (expr == null)
        {
            expr = node.Name();
        }
        var expressionType = checkExpressionForMutableLocation(expr, checkMode);
        if (node.Type() != null)
        {
            var t = getTypeFromTypeNode(node.Type());
            checkTypeAssignableToAndOptionallyElaborate(expressionType, t, node, expr, null /*headMessage*/, null);
            return t;
        }
        return expressionType;
    }

    internal bool isInPropertyInitializerOrClassStaticBlock(Node node, bool ignoreArrowFunctions)
    {
        return AstUtil.FindAncestorOrQuit(node, ignoreArrowFunctions, static (ignoreArrowFunctions, node) =>
        {
            switch (node.Kind)
            {
                case Kind.PropertyDeclaration:
                case Kind.ClassStaticBlockDeclaration:
                    return FindAncestorResult.True;
                case Kind.TypeQuery:
                case Kind.JsxClosingElement:
                    return FindAncestorResult.Quit;
                case Kind.ArrowFunction:
                    return CoreUtil.IfElse(ignoreArrowFunctions, FindAncestorResult.False, FindAncestorResult.Quit);
                case Kind.Block:
                    return CoreUtil.IfElse(AstUtil.IsFunctionLikeDeclaration(node.Parent) && node.Parent.Kind != Kind.ArrowFunction, FindAncestorResult.Quit, FindAncestorResult.False);
                default:
                    return FindAncestorResult.False;
            }
        }) != null;
    }

    internal Type getNarrowedTypeOfSymbol(Symbol symbol, Node location)
    {
        var t = getTypeOfSymbol(symbol);
        var declaration = symbol.ValueDeclaration();
        if (declaration != null)
        {
            // If we have a non-rest binding element with no initializer declared as a const variable or a const-like
            // parameter (a parameter for which there are no assignments in the function body), and if the parent type
            // for the destructuring is a union type, one or more of the binding elements may represent discriminant
            // properties, and we want the effects of conditional checks on such discriminants to affect the types of
            // other binding elements from the same destructuring. Consider:
            //
            //   type Action =
            //       | { kind: 'A', payload: number }
            //       | { kind: 'B', payload: string };
            //
            //   function f({ kind, payload }: Action) {
            //       if (kind === 'A') {
            //           payload.toFixed();
            //       }
            //       if (kind === 'B') {
            //           payload.toUpperCase();
            //       }
            //   }
            //
            // Above, we want the conditional checks on 'kind' to affect the type of 'payload'. To facilitate this, we use
            // the binding pattern AST instance for '{ kind, payload }' as a pseudo-reference and narrow this reference
            // as if it occurred in the specified location. We then recompute the narrowed binding element type by
            // destructuring from the narrowed parent type.
            if (AstUtil.IsBindingElement(declaration) && declaration.Initializer() == null && !hasDotDotDotToken(declaration) && len(declaration.Parent.Elements()) >= 2)
            {
                var rootDeclaration = AstUtil.GetRootDeclaration(declaration);
                var rootInitializer = rootDeclaration.Initializer();
                // Avoid declaration circularity without blocking binding defaults or nested callbacks.
                if (rootInitializer != null &&
                    AstUtil.IsNodeDescendantOf(location, rootInitializer) &&
                    getControlFlowContainer(declaration) == getControlFlowContainer(location))
                {
                    return t;
                }
                var parent = declaration.Parent.Parent;
                if (AstUtil.IsVariableDeclaration(rootDeclaration) && (getCombinedNodeFlagsCached(rootDeclaration) & NodeFlags.Constant) != 0 || AstUtil.IsParameterDeclaration(rootDeclaration))
                {
                    ref var links = ref nodeLinks.Get(parent);
                    if ((links.flags & NodeCheckFlags.InCheckIdentifier) == 0)
                    {
                        links.flags |= NodeCheckFlags.InCheckIdentifier;
                        var parentType = getTypeForBindingElementParent(parent, CheckMode.Normal);
                        Type parentTypeConstraint = null;
                        if (parentType != null)
                        {
                            parentTypeConstraint = mapType(parentType, getBaseConstraintOrType);
                        }
                        // Guard parent-type resolution only; flow analysis should allow re-entrant narrowing
                        links.flags &= ~NodeCheckFlags.InCheckIdentifier;
                        if (parentTypeConstraint != null && (parentTypeConstraint.flags & TypeFlags.Union) != 0 && !(AstUtil.IsParameterDeclaration(rootDeclaration) && isSomeSymbolAssigned(rootDeclaration)))
                        {
                            var pattern = declaration.Parent;
                            var narrowedType = getFlowTypeOfReferenceEx(pattern, parentTypeConstraint, parentTypeConstraint, null /*flowContainer*/, getFlowNodeOfNode(location));
                            if ((narrowedType.flags & TypeFlags.Never) != 0)
                            {
                                t = neverType;
                            }
                            else
                            {
                                // Destructurings are validated against the parent type elsewhere. Here we disable tuple bounds
                                // checks because the narrowed type may have lower arity than the full parent type. For example,
                                // for the declaration [x, y]: [1, 2] | [3], we may have narrowed the parent type to just [3].
                                t = getBindingElementTypeFromParentType(declaration, narrowedType, true /*noTupleBoundsCheck*/);
                            }
                        }
                    }
                }
            }
            // If we have a const-like parameter with no type annotation or initializer, and if the parameter is contextually
            // typed by a signature with a single rest parameter of a union of tuple types, one or more of the parameters may
            // represent discriminant tuple elements, and we want the effects of conditional checks on such discriminants to
            // affect the types of other parameters in the same parameter list. Consider:
            //
            //   type Action = [kind: 'A', payload: number] | [kind: 'B', payload: string];
            //
            //   const f: (...args: Action) => void = (kind, payload) => {
            //       if (kind === 'A') {
            //           payload.toFixed();
            //       }
            //       if (kind === 'B') {
            //           payload.toUpperCase();
            //       }
            //   }
            //
            // Above, we want the conditional checks on 'kind' to affect the type of 'payload'. To facilitate this, we use
            // the arrow function AST node for '(kind, payload) => ...' as a pseudo-reference and narrow this reference as
            // if it occurred in the specified location. We then recompute the narrowed parameter type by indexing into the
            // narrowed tuple type.
            else if (AstUtil.IsParameterDeclaration(declaration) && declaration.Type() == null && declaration.Initializer() == null && !hasDotDotDotToken(declaration))
            {
                var fn = declaration.Parent;
                if (len(fn.Parameters()) >= 2 && isContextSensitiveFunctionOrObjectLiteralMethod(fn))
                {
                    var contextualSignature = getContextualSignature(fn);
                    if (contextualSignature != null && len(contextualSignature.parameters) == 1 && signatureHasRestParameter(contextualSignature))
                    {
                        TypeMapper mapper = null;
                        var context = getInferenceContext(fn);
                        if (context != null)
                        {
                            mapper = context.nonFixingMapper;
                        }
                        var restType = getReducedApparentType(instantiateType(getTypeOfSymbol(contextualSignature.parameters[0]), mapper));
                        if ((restType.flags & TypeFlags.Union) != 0 && everyType(restType, isTupleType) && !CoreUtil.Some(fn.Parameters(), isSomeSymbolAssigned))
                        {
                            var narrowedType = getFlowTypeOfReferenceEx(fn, restType, restType, null /*flowContainer*/, getFlowNodeOfNode(location));
                            var index = Array.IndexOf(fn.Parameters(), declaration) - CoreUtil.IfElse(AstUtil.GetThisParameter(fn) != null, 1, 0);
                            t = getIndexedAccessType(narrowedType, getNumberLiteralType((Number)index));
                        }
                    }
                }
            }
        }
        return t;
    }

    internal bool isReadonlyAssignmentDeclaration(Node node)
    {
        if (!AstUtil.IsCallExpression(node))
        {
            return false;
        }
        var propertyDescriptorType = checkExpressionCached(node.Arguments()[2]);
        var valueType = getTypeOfPropertyOfType(propertyDescriptorType, "value");
        if (valueType != null)
        {
            var writableProp = getPropertyOfType(propertyDescriptorType, "writable");
            if (writableProp != null)
            {
                Type writableType;
                if (writableProp.ValueDeclaration() != null && AstUtil.IsPropertyAssignment(writableProp.ValueDeclaration()))
                {
                    writableType = checkExpression(writableProp.ValueDeclaration().Initializer());
                }
                else
                {
                    writableType = getTypeOfSymbol(writableProp);
                }
                return (writableType.flags & TypeFlags.BooleanLiteral) != 0 && getBooleanLiteralValue(writableType) == false;
            }
            return true;
        }
        return getTypeOfPropertyOfType(propertyDescriptorType, "set") == null;
    }

    internal bool isReadonlySymbol(Symbol symbol)
    {
        // The following symbols are considered read-only:
        // Properties with a 'readonly' modifier
        // Variables declared with 'const'
        // Get accessors without matching set accessors
        // Enum members
        // Object.defineProperty assignments with writable false or no setter
        // Unions and intersections of the above (unions and intersections eagerly set isReadonly on creation)
        return (symbol.CheckFlags() & CheckFlags.Readonly) != 0 ||
            (symbol.Flags() & SymbolFlags.Property) != 0 && (getDeclarationModifierFlagsFromSymbol(symbol) & ModifierFlags.Readonly) != 0 ||
            (symbol.Flags() & SymbolFlags.Variable) != 0 && (getDeclarationNodeFlagsFromSymbol(symbol) & NodeFlags.Constant) != 0 ||
            (symbol.Flags() & SymbolFlags.Accessor) != 0 && (symbol.Flags() & SymbolFlags.SetAccessor) == 0 ||
            (symbol.Flags() & SymbolFlags.EnumMember) != 0 ||
            CoreUtil.Some(symbol.Declarations(), this, static (c, d) => c.isReadonlyAssignmentDeclaration(d));
    }

    internal Type checkObjectLiteralMethod(Node node, CheckMode checkMode)
    {
        // Grammar checking
        checkGrammarMethod(node);
        // Do not use hasDynamicName here, because that returns false for well known symbols.
        // We want to perform checkComputedPropertyName for all computed properties, including
        // well known symbols.
        if (AstUtil.IsComputedPropertyName(node.Name()))
        {
            checkComputedPropertyName(node.Name());
        }
        var uninstantiatedType = checkFunctionExpressionOrObjectLiteralMethod(node, checkMode);
        return instantiateTypeWithSingleGenericCallSignature(node, uninstantiatedType, checkMode);
    }

    internal Type checkExpressionForMutableLocation(Node node, CheckMode checkMode)
    {
        var t = checkExpressionEx(node, checkMode);
        if (isConstContext(node))
        {
            return getRegularTypeOfLiteralType(t);
        }
        else if (isTypeAssertion(node))
        {
            return t;
        }
        else
        {
            return getWidenedLiteralLikeTypeForContextualType(t, instantiateContextualType(getContextualType(node, ContextFlags.None), node, ContextFlags.None));
        }
    }

    internal Symbol getResolvedSymbol(Node node)
    {
        ref var links = ref symbolNodeLinks.Get(node);
        if (links.resolvedSymbol == null)
        {
            Symbol symbol = null;
            if (!AstUtil.NodeIsMissing(node))
            {
                symbol = resolveName(node, node.Text(), SymbolFlags.Value | SymbolFlags.ExportValue,
                    getCannotFindNameDiagnosticForName(node), !AstUtil.IsWriteOnlyAccess(node), false /*excludeGlobals*/);
            }
            links.resolvedSymbol = symbol ?? unknownSymbol;
        }
        return links.resolvedSymbol;
    }

    internal Symbol getResolvedSymbolOrNil(Node node)
    {
        return symbolNodeLinks.Get(node).resolvedSymbol;
    }

    internal Symbol getReferencedValueOrAliasSymbol(Node reference)
    {
        var resolvedSymbol = symbolNodeLinks.Get(reference).resolvedSymbol;
        if (resolvedSymbol != null && resolvedSymbol != unknownSymbol)
        {
            return resolvedSymbol;
        }
        return resolveName(reference, reference.Text(), SymbolFlags.Value | SymbolFlags.ExportValue | SymbolFlags.Alias, null, false /*isUse*/, false /*excludeGlobals*/);
    }

    internal Message getCannotFindNameDiagnosticForName(Node node)
    {
        switch (node.Text())
        {
            case "document":
            case "console":
                return Diagnostics.Cannot_find_name_0_Do_you_need_to_change_your_target_library_Try_changing_the_lib_compiler_option_to_include_dom;
            case "$":
                return CoreUtil.IfElse(compilerOptions.UsesWildcardTypes(),
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_jQuery_Try_npm_i_save_dev_types_Slashjquery,
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_jQuery_Try_npm_i_save_dev_types_Slashjquery_and_then_add_jquery_to_the_types_field_in_your_tsconfig);
            case "beforeEach":
            case "describe":
            case "suite":
            case "it":
            case "test":
                return CoreUtil.IfElse(compilerOptions.UsesWildcardTypes(),
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_a_test_runner_Try_npm_i_save_dev_types_Slashjest_or_npm_i_save_dev_types_Slashmocha,
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_a_test_runner_Try_npm_i_save_dev_types_Slashjest_or_npm_i_save_dev_types_Slashmocha_and_then_add_jest_or_mocha_to_the_types_field_in_your_tsconfig);
            case "process":
            case "require":
            case "Buffer":
            case "module":
            case "NodeJS":
                return CoreUtil.IfElse(compilerOptions.UsesWildcardTypes(),
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_node_Try_npm_i_save_dev_types_Slashnode,
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_node_Try_npm_i_save_dev_types_Slashnode_and_then_add_node_to_the_types_field_in_your_tsconfig);
            case "Bun":
                return CoreUtil.IfElse(compilerOptions.UsesWildcardTypes(),
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_Bun_Try_npm_i_save_dev_types_Slashbun,
                    Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_Bun_Try_npm_i_save_dev_types_Slashbun_and_then_add_bun_to_the_types_field_in_your_tsconfig);
            case "Map":
            case "Set":
            case "Promise":
            case "Symbol":
            case "WeakMap":
            case "WeakSet":
            case "Iterator":
            case "AsyncIterator":
            case "SharedArrayBuffer":
            case "Atomics":
            case "AsyncIterable":
            case "AsyncIterableIterator":
            case "AsyncGenerator":
            case "AsyncGeneratorFunction":
            case "BigInt":
            case "Reflect":
            case "BigInt64Array":
            case "BigUint64Array":
                return Diagnostics.Cannot_find_name_0_Do_you_need_to_change_your_target_library_Try_changing_the_lib_compiler_option_to_1_or_later;
            case "await":
                if (AstUtil.IsCallExpression(node.Parent))
                {
                    return Diagnostics.Cannot_find_name_0_Did_you_mean_to_write_this_in_an_async_function;
                }
                goto default;
            default:
                if (node.Parent.Kind == Kind.ShorthandPropertyAssignment)
                {
                    return Diagnostics.No_value_exists_in_scope_for_the_shorthand_property_0_Either_declare_one_or_provide_an_initializer;
                }
                return Diagnostics.Cannot_find_name_0;
        }
    }

    public Diagnostic[] GetDiagnostics(System.Threading.CancellationToken ctx, SourceFile sourceFile)
    {
        return getDiagnostics(ctx, sourceFile, diagnostics);
    }

    public Diagnostic[] GetSuggestionDiagnostics(System.Threading.CancellationToken ctx, SourceFile sourceFile)
    {
        return getDiagnostics(ctx, sourceFile, suggestionDiagnostics);
    }

    internal Diagnostic[] getDiagnostics(System.Threading.CancellationToken ctx, SourceFile sourceFile, DiagnosticsCollection collection)
    {
        checkNotCanceled();
        var checkUnused = compilerOptions.NoUnusedLocals.IsTrue() || compilerOptions.NoUnusedParameters.IsTrue() || collection == suggestionDiagnostics;
        checkSourceFile(ctx, sourceFile, checkUnused);
        if (wasCanceled)
        {
            return null;
        }
        return collection.GetDiagnosticsForFile(sourceFile);
    }

    public Diagnostic[] GetGlobalDiagnostics()
    {
        checkNotCanceled();
        produceDeferredDiagnostics();
        return diagnostics.GetGlobalDiagnostics();
    }

    internal void addDeferredDiagnostic(Action callback)
    {
        (deferredDiagnosticCallbacks ??= new()).Add(callback);
    }

    internal void produceDeferredDiagnostics()
    {
        if (deferredDiagnosticCallbacks != null)
        {
            // Go ranges over the slice header captured at loop start; callbacks appended meanwhile are not run.
            var count = deferredDiagnosticCallbacks.Count;
            for (var i = 0; i < count; i++)
            {
                deferredDiagnosticCallbacks[i]();
            }
        }
        deferredDiagnosticCallbacks = null;
    }

    internal Diagnostic addDiagnostic(Diagnostic diagnostic)
    {
        Debug.Assert(diagnostic.Category() != Category.Message, "Cannot report a Message-category diagnostic as an error.");
        // Discard diagnostics created while at the maximum number of recursive TypeToString invocations.
        if (serializationLevel < maxSerializationLevel)
        {
            return diagnostics.Add(diagnostic);
        }
        return diagnostic;
    }

    internal Diagnostic addSuggestionDiagnostic(Diagnostic diagnostic)
    {
        // Discard diagnostics created while at the maximum number of recursive TypeToString invocations.
        if (serializationLevel < maxSerializationLevel)
        {
            return suggestionDiagnostics.Add(diagnostic);
        }
        return diagnostic;
    }

    internal Diagnostic error(Node location, Message message, params ReadOnlySpan<object> args)
    {
        return addDiagnostic(NewDiagnosticForNode(location, message, args));
    }

    internal Diagnostic errorSkippedOnNoEmit(Node location, Message message, params ReadOnlySpan<object> args)
    {
        var diagnostic = error(location, message, args);
        diagnostic.SetSkippedOnNoEmit();
        return diagnostic;
    }

    internal void errorOrSuggestion(bool isError, Node location, Message message, params ReadOnlySpan<object> args)
    {
        addErrorOrSuggestion(isError, NewDiagnosticForNode(location, message, args));
    }

    internal Diagnostic errorAndMaybeSuggestAwait(Node location, bool maybeMissingAwait, Message message, params ReadOnlySpan<object> args)
    {
        var diagnostic = error(location, message, args);
        if (maybeMissingAwait)
        {
            diagnostic.AddRelatedInfo(createDiagnosticForNode(location, Diagnostics.Did_you_forget_to_use_await));
        }
        return diagnostic;
    }

    internal void addErrorOrSuggestion(bool isError, Diagnostic diagnostic)
    {
        if (isError)
        {
            addDiagnostic(diagnostic);
        }
        else
        {
            var suggestion = diagnostic.Clone(); // Go: suggestion := *diagnostic
            suggestion.SetCategory(Category.Suggestion);
            addSuggestionDiagnostic(suggestion);
        }
    }

    public bool IsDeprecatedDeclaration(Node declaration)
    {
        return AstUtil.IsDeprecatedDeclarationWithCachedFlags(declaration, getCombinedNodeFlagsCached(declaration));
    }

    internal Diagnostic addDeprecatedSuggestion(Node location, Node[] declarations, string deprecatedEntity)
    {
        var diagnostic = NewDiagnosticForNode(location, Diagnostics.X_0_is_deprecated, deprecatedEntity);
        return addDeprecatedSuggestionWorker(declarations, diagnostic);
    }

    internal Diagnostic addDeprecatedSuggestionWorker(Node[] declarations, Diagnostic diagnostic)
    {
        foreach (var declaration in declarations ?? [])
        {
            var deprecatedTag = AstUtil.GetJSDocDeprecatedTag(declaration);
            if (deprecatedTag != null)
            {
                diagnostic.AddRelatedInfo(NewDiagnosticForNode(deprecatedTag, Diagnostics.The_declaration_was_marked_as_deprecated_here));
                break;
            }
        }
        return addSuggestionDiagnostic(diagnostic);
    }

    internal bool isDeprecatedSymbol(Symbol symbol)
    {
        var parentSymbol = getParentOfSymbol(symbol);
        if (parentSymbol != null && len(symbol.Declarations()) > 1)
        {
            // (c, d) => c.IsDeprecatedDeclaration(d): the instance method group would allocate a delegate per call.
            if ((parentSymbol.Flags() & SymbolFlags.Interface) != 0)
            {
                return CoreUtil.Some(symbol.Declarations(), this, static (c, d) => c.IsDeprecatedDeclaration(d));
            }
            else
            {
                return CoreUtil.Every(symbol.Declarations(), this, static (c, d) => c.IsDeprecatedDeclaration(d));
            }
        }
        return symbol.ValueDeclaration() != null && IsDeprecatedDeclaration(symbol.ValueDeclaration()) || len(symbol.Declarations()) != 0 && CoreUtil.Every(symbol.Declarations(), this, static (c, d) => c.IsDeprecatedDeclaration(d));
    }

    internal bool hasParseDiagnostics(SourceFile sourceFile)
    {
        return len(sourceFile.Diagnostics()) > 0;
    }

    internal Symbol newSymbol(SymbolFlags flags, string name)
    {
        SymbolCount++;
        var result = symbolWithDataArena.New().Initialize();
        result.SetFlags(flags | SymbolFlags.Transient);
        result.SetName(name);
        return result;
    }

    // C#-only: the part of Go's createTupleTargetType that TupleType.getElementProperty puts off. The symbol was counted there.
    internal Symbol newTupleElementProperty(TupleType t, int index)
    {
        var optional = (t.elementInfos[index].flags & ElementFlags.Optional) != 0;
        var property = newSymbolEx(SymbolFlags.Property | (optional ? SymbolFlags.Optional : 0), index.ToString(System.Globalization.CultureInfo.InvariantCulture), t.@readonly ? CheckFlags.Readonly : 0);
        SymbolCount--;
        valueSymbolLinks.Get(property).resolvedType = t.allTypeParameters[index];
        // c.valueSymbolLinks.get(property).tupleLabelDeclaration = elementInfos[i].labeledDeclaration
        return property;
    }

    internal Symbol newSharedDataSymbol(Symbol symbol)
    {
        SymbolCount++;
        var result = symbolArena.New();
        result.SetFlags(symbol.Flags() | SymbolFlags.Transient);
        result.SetSymbolData(symbol);
        return result;
    }

    internal Symbol newSymbolEx(SymbolFlags flags, string name, CheckFlags checkFlags)
    {
        var result = newSymbol(flags, name);
        result.SetCheckFlags(checkFlags);
        return result;
    }

    internal Symbol newParameter(string name, Type t)
    {
        var symbol = newSymbol(SymbolFlags.FunctionScopedVariable, name);
        valueSymbolLinks.Get(symbol).resolvedType = t;
        return symbol;
    }

    internal Symbol newProperty(string name, Type t)
    {
        var symbol = newSymbol(SymbolFlags.Property, name);
        valueSymbolLinks.Get(symbol).resolvedType = t;
        return symbol;
    }

    internal SymbolTable combineSymbolTables(SymbolTable first, SymbolTable second)
    {
        if (first.Len() == 0)
        {
            return second;
        }
        if (second.Len() == 0)
        {
            return first;
        }
        var combined = AstUtil.NewSymbolTable();
        mergeSymbolTable(combined, first, false, null);
        mergeSymbolTable(combined, second, false, null);
        return combined;
    }

    internal void mergeSymbolTable(SymbolTable target, SymbolTable source, bool unidirectional, Symbol mergedParent)
    {
        foreach (var (id, sourceSymbol) in source.All())
        {
            var targetSymbol = target.Get(id);
            Symbol merged;
            if (targetSymbol != null)
            {
                merged = mergeSymbol(targetSymbol, sourceSymbol, unidirectional);
            }
            else
            {
                merged = getMergedSymbol(sourceSymbol);
            }
            if (mergedParent != null && targetSymbol != null)
            {
                // If a merge was performed on the target symbol, set its parent to the merged parent that initiated the merge
                // of its exports. Otherwise, `merged` came only from `sourceSymbol` and can keep its parent:
                //
                // // a.ts
                // export interface A { x: number; }
                //
                // // b.ts
                // declare module "./a" {
                //   interface A { y: number; }
                //   interface B {}
                // }
                //
                // When merging the module augmentation into a.ts, the symbol for `A` will itself be merged, so its parent
                // should be the merged module symbol. But the symbol for `B` has only one declaration, so its parent should
                // be the module augmentation symbol, which contains its only declaration.
                if ((merged.Flags() & SymbolFlags.Transient) != 0)
                {
                    merged.SetParent(mergedParent);
                }
            }
            target.Set(id, merged);
        }
    }

    /**
     * Note: if target is transient, then it is mutable, and mergeSymbol with both mutate and return it.
     * If target is not transient, mergeSymbol will produce a transient clone, mutate that and return it.
     */
    internal Symbol mergeSymbol(Symbol target, Symbol source, bool unidirectional)
    {
        if (canMergeSymbols(target.Flags(), source.Flags()))
        {
            if (source == target)
            {
                // This can happen when an export assigned namespace exports something also erroneously exported at the top level
                // See `declarationFileNoCrashOnExtraExportModifier` for an example
                return target;
            }
            if ((target.Flags() & SymbolFlags.Transient) == 0)
            {
                var resolvedTarget = resolveSymbol(target);
                if (resolvedTarget == unknownSymbol)
                {
                    return source;
                }
                if (canMergeSymbols(resolvedTarget.Flags(), source.Flags()))
                {
                    target = cloneSymbol(resolvedTarget);
                }
                else
                {
                    reportMergeSymbolError(target, source);
                    return source;
                }
            }
            // Javascript static-property-assignment declarations always merge, even though they are also values
            if ((source.Flags() & SymbolFlags.ValueModule) != 0 && (target.Flags() & SymbolFlags.ValueModule) != 0 && (target.Flags() & SymbolFlags.ConstEnumOnlyModule) != 0 && (source.Flags() & SymbolFlags.ConstEnumOnlyModule) == 0)
            {
                // reset flag when merging instantiated module into value module that has only const enums
                target.SetFlags(target.Flags() & ~SymbolFlags.ConstEnumOnlyModule);
            }
            var sourceFlags = source.Flags();
            if ((target.Flags() & SymbolFlags.ConstEnumOnlyModule) == 0)
            {
                sourceFlags &= ~SymbolFlags.ConstEnumOnlyModule;
            }
            target.SetFlags(target.Flags() | sourceFlags);
            if (source.ValueDeclaration() != null)
            {
                BinderUtil.SetValueDeclaration(target, source.ValueDeclaration());
            }
            target.SetDeclarations(CoreUtil.Concatenate(target.Declarations(), source.Declarations()));
            if (source.Members() != null)
            {
                mergeSymbolTable(AstUtil.GetMembers(target, symbolExtraArena), source.Members(), unidirectional, null);
            }
            if (source.Exports() != null)
            {
                mergeSymbolTable(AstUtil.GetExports(target, symbolExtraArena), source.Exports(), unidirectional, target);
            }
            if (!unidirectional)
            {
                recordMergedSymbol(target, source);
            }
        }
        else if ((target.Flags() & SymbolFlags.NamespaceModule) != 0)
        {
            // Do not report an error when merging `var globalThis` with the built-in `globalThis`,
            // as we will already report a "Declaration name conflicts..." error, and this error
            // won't make much sense.
            if (target != globalThisSymbol)
            {
                error(AstUtil.GetNameOfDeclaration(getFirstDeclaration(source)), Diagnostics.Cannot_augment_module_0_with_value_exports_because_it_resolves_to_a_non_module_entity, symbolToString(target));
            }
        }
        else
        {
            reportMergeSymbolError(target, source);
        }
        return target;
    }

    internal void reportMergeSymbolError(Symbol target, Symbol source)
    {
        var isEitherEnum = (target.Flags() & SymbolFlags.Enum) != 0 || (source.Flags() & SymbolFlags.Enum) != 0;
        var isEitherBlockScoped = (target.Flags() & SymbolFlags.BlockScopedVariable) != 0 || (source.Flags() & SymbolFlags.BlockScopedVariable) != 0;
        Message message;
        if (isEitherEnum)
        {
            message = Diagnostics.Enum_declarations_can_only_merge_with_namespace_or_other_enum_declarations;
        }
        else if (isEitherBlockScoped)
        {
            message = Diagnostics.Cannot_redeclare_block_scoped_variable_0;
        }
        else
        {
            message = Diagnostics.Duplicate_identifier_0;
        }
        var sourceSymbolFile = AstUtil.GetSourceFileOfNode(getFirstDeclaration(source));
        var targetSymbolFile = AstUtil.GetSourceFileOfNode(getFirstDeclaration(target));
        var isSourcePlainJS = AstUtil.IsPlainJSFile(sourceSymbolFile, compilerOptions.CheckJs);
        var isTargetPlainJS = AstUtil.IsPlainJSFile(targetSymbolFile, compilerOptions.CheckJs);
        var symbolName = symbolToString(source);
        if (!isSourcePlainJS)
        {
            addDuplicateDeclarationErrorsForSymbols(source, message, symbolName, target);
        }
        if (!isTargetPlainJS)
        {
            addDuplicateDeclarationErrorsForSymbols(target, message, symbolName, source);
        }
    }

    internal void addDuplicateDeclarationErrorsForSymbols(Symbol target, Message message, string symbolName, Symbol source)
    {
        foreach (var node in target.Declarations() ?? [])
        {
            addDuplicateDeclarationError(node, message, symbolName, source.Declarations());
        }
    }

    internal void addDuplicateDeclarationError(Node node, Message message, string symbolName, Node[] relatedNodes)
    {
        var errorNode = getAdjustedNodeForError(node);
        if (errorNode == null)
        {
            errorNode = node;
        }
        var err = lookupOrIssueError(errorNode, message, symbolName);
        foreach (var relatedNode in relatedNodes ?? [])
        {
            var adjustedNode = getAdjustedNodeForError(relatedNode);
            if (adjustedNode == errorNode)
            {
                continue;
            }
            var leadingMessage = createDiagnosticForNode(adjustedNode, Diagnostics.X_0_was_also_declared_here, symbolName);
            var followOnMessage = createDiagnosticForNode(adjustedNode, Diagnostics.X_and_here);
            if (len(err.RelatedInformation()) >= 5 || CoreUtil.Some(err.RelatedInformation()?.ToArray(), d =>
                AstUtil.CompareDiagnostics(d, followOnMessage) == 0 || AstUtil.CompareDiagnostics(d, leadingMessage) == 0))
            {
                continue;
            }
            if (len(err.RelatedInformation()) == 0)
            {
                err.AddRelatedInfo(leadingMessage);
            }
            else
            {
                err.AddRelatedInfo(followOnMessage);
            }
        }
    }

    internal Diagnostic lookupOrIssueError(Node location, Message message, params ReadOnlySpan<object> args)
    {
        return addDiagnostic(NewDiagnosticForNode(location, message, args));
    }

    internal Symbol cloneSymbol(Symbol symbol)
    {
        var result = newSymbol(symbol.Flags(), symbol.Name());
        // Force reallocation if anything is ever appended to declarations
        result.SetDeclarations(symbol.Declarations());
        result.SetParent(symbol.Parent());
        result.SetValueDeclaration(symbol.ValueDeclaration());
        result.SetMembers(symbol.Members().Clone(), symbolExtraArena);
        result.SetExports(symbol.Exports().Clone(), symbolExtraArena);
        recordMergedSymbol(result, symbol);
        return result;
    }

    internal Symbol getMergedSymbol(Symbol symbol)
    {
        if (symbol != null)
        {
            if (mergedSymbols.TryGet(symbol, out var merged) && merged.target != null)
            {
                return merged.target;
            }
        }
        return symbol;
    }

    internal Symbol getParentOfSymbol(Symbol symbol)
    {
        if (symbol.Parent() != null)
        {
            return getMergedSymbol(getLateBoundSymbol(symbol.Parent()));
        }
        return null;
    }

    internal void recordMergedSymbol(Symbol target, Symbol source)
    {
        mergedSymbols.Get(source).target = target;
    }

    internal Symbol getResolvedTarget(Symbol symbol)
    {
        return getMergedSymbol(resolveSymbol(getMergedSymbol(symbol)));
    }

    internal Symbol getSymbolIfSameReference(Symbol s1, Symbol s2)
    {
        if (getResolvedTarget(s1) == getResolvedTarget(s2))
        {
            return s1;
        }
        return null;
    }

    internal Symbol getExportSymbolOfValueSymbolIfExported(Symbol symbol)
    {
        if (symbol != null && (symbol.Flags() & SymbolFlags.ExportValue) != 0 && symbol.ExportSymbol() != null)
        {
            symbol = symbol.ExportSymbol();
        }
        return getMergedSymbol(symbol);
    }

    internal Symbol getSymbolOfDeclaration(Node node)
    {
        var symbol = node.Symbol();
        if (symbol != null)
        {
            return getMergedSymbol(getLateBoundSymbol(symbol));
        }
        return null;
    }

    // Get the merged symbol for a node. If you know the node is a `Declaration`, it is more type safe to
    // use use `getSymbolOfDeclaration` instead.
    internal Symbol getSymbolOfNode(Node node)
    {
        var data = node.DeclarationData();
        if (data != null && data.Symbol != null)
        {
            return getMergedSymbol(getLateBoundSymbol(data.Symbol));
        }
        return null;
    }

    internal Symbol getLateBoundSymbol(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.ClassMember) == 0 || symbol.Name() != AstUtil.InternalSymbolNameComputed)
        {
            return symbol;
        }
        ref var links = ref lateBoundLinks.Get(symbol);
        if (links.lateSymbol == null && CoreUtil.Some(symbol.Declarations(), hasLateBindableName))
        {
            // force late binding of members/exports. This will set the late-bound symbol
            var parent = getMergedSymbol(symbol.Parent());
            if (CoreUtil.Some(symbol.Declarations(), AstUtil.HasStaticModifier))
            {
                getExportsOfSymbol(parent);
            }
            else
            {
                getMembersOfSymbol(parent);
            }
        }
        if (links.lateSymbol == null)
        {
            links.lateSymbol = symbol;
        }
        return links.lateSymbol;
    }

    internal Symbol resolveSymbol(Symbol symbol)
    {
        return resolveSymbolEx(symbol, false /*dontResolveAlias*/);
    }

    internal Symbol resolveSymbolEx(Symbol symbol, bool dontResolveAlias)
    {
        if (!dontResolveAlias && AstUtil.IsNonLocalAlias(symbol, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace))
        {
            return resolveAlias(symbol);
        }
        return symbol;
    }

    internal Symbol getTargetOfImportEqualsDeclaration(Node node)
    {
        // Node is ImportEqualsDeclaration | VariableDeclaration
        if (AstUtil.IsVariableDeclaration(node) || node.AsImportEqualsDeclaration().ModuleReference.Kind == Kind.ExternalModuleReference)
        {
            var moduleReference = getExternalModuleRequireArgument(node);
            if (moduleReference == null)
            {
                moduleReference = AstUtil.GetExternalModuleImportEqualsDeclarationExpression(node);
            }
            var immediate = resolveExternalModuleName(node, moduleReference, false /*ignoreErrors*/, null /*importAttributesType*/);
            var resolved = resolveExternalModuleSymbol(immediate, true /*dontResolveAlias*/);
            if (resolved != null && ModuleKind.Node20 <= moduleKind && moduleKind <= ModuleKind.NodeNext)
            {
                var moduleExports = getExportOfModule(resolved, AstUtil.InternalSymbolNameModuleExports, node, true /*dontResolveAlias*/);
                if (moduleExports != null)
                {
                    return moduleExports;
                }
            }
            markSymbolOfAliasDeclarationIfTypeOnly(node, null);
            return resolved;
        }
        var resolved2 = getSymbolOfPartOfRightHandSideOfImportEquals(node.AsImportEqualsDeclaration().ModuleReference);
        checkAndReportErrorForResolvingImportAliasToTypeOnlySymbol(node, resolved2);
        return resolved2;
    }

    internal Type resolveExternalModuleTypeByLiteral(Node name)
    {
        var moduleSym = resolveExternalModuleName(name, name, false /*ignoreErrors*/, null /*importAttributesType*/);
        if (moduleSym != null)
        {
            var resolvedModuleSymbol = resolveExternalModuleSymbol(moduleSym, false /*dontResolveAlias*/);
            if (resolvedModuleSymbol != null)
            {
                return getTypeOfSymbol(resolvedModuleSymbol);
            }
        }
        return anyType;
    }

    // This function is only for imports with entity names
    internal Symbol getSymbolOfPartOfRightHandSideOfImportEquals(Node entityName)
    {
        // There are three things we might try to look for. In the following examples,
        // the search term is enclosed in |...|:
        //
        //     import a = |b|; // Namespace
        //     import a = |b.c|; // Value, type, namespace
        //     import a = |b.c|.d; // Namespace
        if (entityName.Kind == Kind.Identifier && AstUtil.IsRightSideOfQualifiedNameOrPropertyAccess(entityName))
        {
            entityName = entityName.Parent; // QualifiedName
        }
        // Check for case 1 and 3 in the above example
        if (entityName.Kind == Kind.Identifier || entityName.Parent.Kind == Kind.QualifiedName)
        {
            return resolveEntityName(entityName, SymbolFlags.Namespace, false /*ignoreErrors*/, true /*dontResolveAlias*/, null /*location*/);
        }
        // Case 2 in above example
        // entityName.kind could be a QualifiedName or a Missing identifier
        Debug.Assert(entityName.Parent.Kind == Kind.ImportEqualsDeclaration);
        return resolveEntityName(entityName, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace, false /*ignoreErrors*/, true /*dontResolveAlias*/, null /*location*/);
    }

    internal void checkAndReportErrorForResolvingImportAliasToTypeOnlySymbol(Node node, Symbol resolved)
    {
        var decl = node.AsImportEqualsDeclaration();
        var name = decl.ModuleReference;
        for (;;)
        {
            var typeOnlyDeclaration = getTypeOnlyDeclarationOfEntityName(name);
            if (typeOnlyDeclaration != null)
            {
                var isExport = AstUtil.NodeKindIs(typeOnlyDeclaration, Kind.ExportSpecifier, Kind.ExportDeclaration);
                var message = CoreUtil.IfElse(isExport,
                    Diagnostics.An_import_alias_cannot_reference_a_declaration_that_was_exported_using_export_type,
                    Diagnostics.An_import_alias_cannot_reference_a_declaration_that_was_imported_using_import_type);
                var relatedMessage = CoreUtil.IfElse(isExport,
                    Diagnostics.X_0_was_exported_here,
                    Diagnostics.X_0_was_imported_here);
                // TODO: how to get name for export *?
                var nameText = "*";
                if (!AstUtil.IsExportDeclaration(typeOnlyDeclaration))
                {
                    nameText = typeOnlyDeclaration.Name().Text();
                }
                error(decl.ModuleReference, message).AddRelatedInfo(createDiagnosticForNode(typeOnlyDeclaration, relatedMessage, nameText));
                break;
            }
            if (AstUtil.IsIdentifier(name))
            {
                break;
            }
            name = name.AsQualifiedName().Left;
        }
    }

    internal Node getTypeOnlyDeclarationOfEntityName(Node name)
    {
        var symbol = resolveEntityName(name, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace, true /*ignoreErrors*/, true /*dontResolveAlias*/, null /*location*/);
        if (symbol != null)
        {
            return getTypeOnlyAliasDeclaration(symbol);
        }
        return null;
    }

    internal Symbol getTargetOfImportClause(Node node)
    {
        if (node.AsImportClause().PhaseModifier == Kind.SourceKeyword)
        {
            var alias = getSymbolOfDeclaration(node);
            ref var links = ref aliasSymbolLinks.Get(alias);
            if (links.immediateTarget == null)
            {
                var symbol = newSymbol(SymbolFlags.FunctionScopedVariable, node.Name().Text());
                symbol.SetDeclarations(alias.Declarations());
                valueSymbolLinks.Get(symbol).resolvedType = getGlobalAbstractModuleSourceType();
                links.immediateTarget = symbol;
            }
            return links.immediateTarget;
        }
        var moduleSymbol = resolveExternalModuleName(node, getModuleSpecifierFromNode(node.Parent), false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node.Parent)));
        if (moduleSymbol != null)
        {
            return getTargetOfModuleDefault(moduleSymbol, node, true /*dontResolveAlias*/);
        }
        return null;
    }

    internal Symbol getTargetOfModuleDefault(Symbol moduleSymbol, Node node, bool dontResolveAlias)
    {
        var file = CoreUtil.Find(moduleSymbol.Declarations(), AstUtil.IsSourceFile);
        var specifier = getModuleSpecifierForImportOrExport(node);
        Symbol exportDefaultSymbol = null;
        Symbol exportModuleDotExportsSymbol = null;
        if (isShorthandAmbientModuleSymbol(moduleSymbol))
        {
            // !!! exportDefaultSymbol = moduleSymbol
            // Does nothing?
        }
        else if (file != null && specifier != null &&
            ModuleKind.Node20 <= moduleKind && moduleKind <= ModuleKind.NodeNext &&
            getEmitSyntaxForModuleSpecifierExpression(specifier) == ModuleKind.CommonJS &&
            program.GetImpliedNodeFormatForEmit(file.AsSourceFile()) == ModuleKind.ESNext)
        {
            exportModuleDotExportsSymbol = resolveExportByName(moduleSymbol, AstUtil.InternalSymbolNameModuleExports, node, dontResolveAlias);
        }
        if (exportModuleDotExportsSymbol != null)
        {
            // We have a transpiled default import where the `require` resolves to an ES module with a `module.exports` named
            // export. With `esModuleInterop` (always enabled), this will work:
            //
            // const dep_1 = __importDefault(require("./dep.mjs")); // wraps like { default: require("./dep.mjs") }
            // dep_1.default; // require("./dep.mjs") -> the `module.exports` export value
            markSymbolOfAliasDeclarationIfTypeOnly(node, null);
            return exportModuleDotExportsSymbol;
        }
        else
        {
            exportDefaultSymbol = resolveExportByName(moduleSymbol, AstUtil.InternalSymbolNameDefault, node, dontResolveAlias);
        }
        if (specifier == null)
        {
            return exportDefaultSymbol;
        }
        // node is ImportClause | ImportSpecifier | ExportSpecifier
        Node attributes = null;
        if (AstUtil.IsImportClause(node))
        {
            attributes = AstUtil.GetImportAttributes(node.Parent);
        }
        else if (AstUtil.IsImportSpecifier(node))
        {
            attributes = AstUtil.GetImportAttributes(node.Parent.Parent.Parent);
        }
        else if (AstUtil.IsExportSpecifier(node))
        {
            attributes = AstUtil.GetImportAttributes(node.Parent.Parent);
        }
        var hasDefaultOnly = isOnlyImportableAsDefault(specifier, moduleSymbol, getTypeFromImportAttributes(attributes));
        var hasSyntheticDefault = canHaveSyntheticDefault(file, moduleSymbol, dontResolveAlias, specifier);
        if (exportDefaultSymbol == null && !hasSyntheticDefault && !hasDefaultOnly)
        {
            if (AstUtil.IsImportClause(node))
            {
                reportNonDefaultExport(moduleSymbol, node);
            }
            else
            {
                Node name;
                if (AstUtil.IsImportOrExportSpecifier(node))
                {
                    name = node.PropertyNameOrName();
                }
                else
                {
                    name = node.Name();
                }
                errorNoModuleMemberSymbol(moduleSymbol, moduleSymbol, node, name);
            }
        }
        else if (hasSyntheticDefault || hasDefaultOnly)
        {
            // per emit behavior, a synthetic default overrides a "real" .default member if `__esModule` is not present
            var resolved = resolveExternalModuleSymbol(moduleSymbol, dontResolveAlias);
            if (resolved == null)
            {
                resolved = resolveSymbolEx(moduleSymbol, dontResolveAlias);
            }
            markSymbolOfAliasDeclarationIfTypeOnly(node, null);
            return resolved;
        }
        markSymbolOfAliasDeclarationIfTypeOnly(node, null);
        return exportDefaultSymbol;
    }

    internal void reportNonDefaultExport(Symbol moduleSymbol, Node node)
    {
        if (moduleSymbol.Exports() != null && moduleSymbol.Exports().Get(node.Symbol().Name()) != null)
        {
            error(node, Diagnostics.Module_0_has_no_default_export_Did_you_mean_to_use_import_1_from_0_instead, symbolToString(moduleSymbol), symbolToString(node.Symbol()));
        }
        else
        {
            var diagnostic = error(node.Name(), Diagnostics.Module_0_has_no_default_export, symbolToString(moduleSymbol));
            Symbol exportStar = null;
            if (moduleSymbol.Exports() != null)
            {
                exportStar = moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportStar);
            }
            if (exportStar != null)
            {
                var defaultExport = CoreUtil.Find(exportStar.Declarations(), decl =>
                {
                    if (!(AstUtil.IsExportDeclaration(decl) && decl.ModuleSpecifier() != null))
                    {
                        return false;
                    }
                    var resolvedExternalModuleName = resolveExternalModuleName(decl, decl.ModuleSpecifier(), false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(decl)));
                    return resolvedExternalModuleName != null && resolvedExternalModuleName.Exports().Get(AstUtil.InternalSymbolNameDefault) != null;
                });
                if (defaultExport != null)
                {
                    diagnostic.AddRelatedInfo(createDiagnosticForNode(defaultExport, Diagnostics.X_export_Asterisk_does_not_re_export_a_default));
                }
            }
        }
    }

    internal Symbol resolveExportByName(Symbol moduleSymbol, string name, Node sourceNode, bool dontResolveAlias)
    {
        var exportValue = moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportEquals);
        Symbol exportSymbol;
        if (exportValue != null)
        {
            exportSymbol = getPropertyOfTypeEx(getTypeOfSymbol(exportValue), name, true /*skipObjectFunctionPropertyAugment*/, false /*includeTypeOnlyMembers*/);
        }
        else
        {
            exportSymbol = moduleSymbol.Exports().Get(name);
        }
        var resolved = resolveSymbolEx(exportSymbol, dontResolveAlias);
        markSymbolOfAliasDeclarationIfTypeOnly(sourceNode, null);
        return resolved;
    }

    internal Symbol getTargetOfNamespaceImport(Node node, bool dontRecursivelyResolve)
    {
        var moduleSpecifier = getModuleSpecifierForImportOrExport(node);
        var immediate = resolveExternalModuleName(node, moduleSpecifier, false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node.Parent.Parent)));
        var resolved = resolveESModuleSymbol(immediate, node, moduleSpecifier, dontRecursivelyResolve);
        markSymbolOfAliasDeclarationIfTypeOnly(node, null);
        return resolved;
    }

    internal Symbol getTargetOfNamespaceExport(Node node, bool dontRecursivelyResolve)
    {
        var moduleSpecifier = getModuleSpecifierForImportOrExport(node);
        if (moduleSpecifier != null)
        {
            var immediate = resolveExternalModuleName(node, moduleSpecifier, false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node.Parent)));
            var resolved = resolveESModuleSymbol(immediate, node, moduleSpecifier, dontRecursivelyResolve);
            markSymbolOfAliasDeclarationIfTypeOnly(node, null);
            return resolved;
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static Diagnostic createDiagnosticForNode(Node node, Message message, params ReadOnlySpan<object> args)
    {
        return NewDiagnosticForNode(node, message, args);
    }

    internal static Node getAdjustedNodeForError(Node node)
    {
        var name = AstUtil.GetNameOfDeclaration(node);
        if (name != null)
        {
            return name;
        }
        return node;
    }

    internal static Node getFirstDeclaration(Symbol symbol)
    {
        if (len(symbol.Declarations()) > 0)
        {
            return symbol.Declarations()[0];
        }
        return null;
    }

    /// <summary>C#-only: a condition that Go has twice in mergeSymbol.</summary>
    internal static bool canMergeSymbols(SymbolFlags target, SymbolFlags source) =>
        (target & getExcludedSymbolFlags(source)) == 0 || ((source | target) & SymbolFlags.Assignment) != 0;

    internal static SymbolFlags getExcludedSymbolFlags(SymbolFlags flags)
    {
        SymbolFlags result = 0;
        if ((flags & SymbolFlags.BlockScopedVariable) != 0)
        {
            result |= SymbolFlags.BlockScopedVariableExcludes;
        }
        if ((flags & SymbolFlags.FunctionScopedVariable) != 0)
        {
            result |= SymbolFlags.FunctionScopedVariableExcludes;
        }
        if ((flags & SymbolFlags.Property) != 0)
        {
            result |= SymbolFlags.PropertyExcludes;
        }
        if ((flags & SymbolFlags.EnumMember) != 0)
        {
            result |= SymbolFlags.EnumMemberExcludes;
        }
        if ((flags & SymbolFlags.Function) != 0)
        {
            result |= SymbolFlags.FunctionExcludes;
        }
        if ((flags & SymbolFlags.Class) != 0)
        {
            result |= SymbolFlags.ClassExcludes;
        }
        if ((flags & SymbolFlags.Interface) != 0)
        {
            result |= SymbolFlags.InterfaceExcludes;
        }
        if ((flags & SymbolFlags.RegularEnum) != 0)
        {
            result |= SymbolFlags.RegularEnumExcludes;
        }
        if ((flags & SymbolFlags.ConstEnum) != 0)
        {
            result |= SymbolFlags.ConstEnumExcludes;
        }
        if ((flags & SymbolFlags.ValueModule) != 0)
        {
            result |= SymbolFlags.ValueModuleExcludes;
        }
        if ((flags & SymbolFlags.Method) != 0)
        {
            result |= SymbolFlags.MethodExcludes;
        }
        if ((flags & SymbolFlags.GetAccessor) != 0)
        {
            result |= SymbolFlags.GetAccessorExcludes;
        }
        if ((flags & SymbolFlags.SetAccessor) != 0)
        {
            result |= SymbolFlags.SetAccessorExcludes;
        }
        if ((flags & SymbolFlags.TypeParameter) != 0)
        {
            result |= SymbolFlags.TypeParameterExcludes;
        }
        if ((flags & SymbolFlags.TypeAlias) != 0)
        {
            result |= SymbolFlags.TypeAliasExcludes;
        }
        if ((flags & SymbolFlags.Alias) != 0)
        {
            result |= SymbolFlags.AliasExcludes;
        }
        if ((flags & SymbolFlags.ReplaceableByMethod) != 0)
        {
            result &= ~SymbolFlags.Method;
        }
        return result;
    }
}

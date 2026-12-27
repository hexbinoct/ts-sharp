// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 31571-33352: decorator context types, contextual
// types of properties and object literals, contextual type stacks, context sensitivity, type facts, awaited types,
// narrowable reference types, symbol and type at location, public API wrappers).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Printing;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // C#-only helper for part F: Go's append(s, v) on a slice passed and returned by value.
    internal static T[] partF_append<T>(T[] s, T v)
    {
        var n = len(s);
        var result = new T[n + 1];
        if (n != 0)
        {
            Array.Copy(s, result, n);
        }
        result[n] = v;
        return result;
    }
}

public sealed partial class Checker
{
    internal Type newClassDecoratorContextType(Type classType) =>
        tryCreateTypeReference(getGlobalClassDecoratorContextType(), [classType]);

    internal Type newClassMethodDecoratorContextType(Type classType, Type valueType) =>
        tryCreateTypeReference(getGlobalClassMethodDecoratorContextType(), [classType, valueType]);

    internal Type newClassGetterDecoratorContextType(Type classType, Type valueType) =>
        tryCreateTypeReference(getGlobalClassGetterDecoratorContextType(), [classType, valueType]);

    internal Type newClassSetterDecoratorContextType(Type classType, Type valueType) =>
        tryCreateTypeReference(getGlobalClassSetterDecoratorContextType(), [classType, valueType]);

    internal Type newClassAccessorDecoratorContextType(Type thisType, Type valueType) =>
        tryCreateTypeReference(getGlobalClassAccessorDecoratorContextType(), [thisType, valueType]);

    internal Type newClassFieldDecoratorContextType(Type thisType, Type valueType) =>
        tryCreateTypeReference(getGlobalClassFieldDecoratorContextType(), [thisType, valueType]);

    // Gets a type like `{ name: "foo", private: false, static: true }` that is used to provided member-specific
    // details that will be intersected with a decorator context type.
    internal Type getClassMemberDecoratorContextOverrideType(Type nameType, bool isPrivate, bool isStatic)
    {
        var kind = CoreUtil.IfElse(
            isPrivate,
            CoreUtil.IfElse(isStatic, CachedTypeKind.DecoratorContextPrivateStatic, CachedTypeKind.DecoratorContextPrivate),
            CoreUtil.IfElse(isStatic, CachedTypeKind.DecoratorContextStatic, CachedTypeKind.DecoratorContext));
        var key = new CachedTypeKey { kind = kind, typeId = nameType.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var members = AstUtil.NewSymbolTable();
        members.Set("name", newProperty("name", nameType));
        members.Set("private", newProperty("private", CoreUtil.IfElse(isPrivate, trueType, falseType)));
        members.Set("static", newProperty("static", CoreUtil.IfElse(isStatic, trueType, falseType)));
        var overrideType = newAnonymousType(null, members, null, null, null);
        cachedTypes[key] = overrideType;
        return overrideType;
    }

    internal Type newClassMemberDecoratorContextTypeForNode(Node node, Type thisType, Type valueType)
    {
        var isStatic = AstUtil.HasStaticModifier(node);
        var isPrivate = AstUtil.IsPrivateIdentifier(node.Name());
        Type nameType;
        if (isPrivate)
        {
            nameType = getStringLiteralType(node.Name().Text());
        }
        else
        {
            nameType = getLiteralTypeFromPropertyName(node.Name());
        }
        Type contextType;
        if (AstUtil.IsMethodDeclaration(node))
        {
            contextType = newClassMethodDecoratorContextType(thisType, valueType);
        }
        else if (AstUtil.IsGetAccessorDeclaration(node))
        {
            contextType = newClassGetterDecoratorContextType(thisType, valueType);
        }
        else if (AstUtil.IsSetAccessorDeclaration(node))
        {
            contextType = newClassSetterDecoratorContextType(thisType, valueType);
        }
        else if (AstUtil.IsAutoAccessorPropertyDeclaration(node))
        {
            contextType = newClassAccessorDecoratorContextType(thisType, valueType);
        }
        else if (AstUtil.IsPropertyDeclaration(node))
        {
            contextType = newClassFieldDecoratorContextType(thisType, valueType);
        }
        else
        {
            throw new InvalidOperationException("Unhandled case in createClassMemberDecoratorContextTypeForNode");
        }
        var overrideType = getClassMemberDecoratorContextOverrideType(nameType, isPrivate, isStatic);
        return getIntersectionType([contextType, overrideType]);
    }

    internal Type newClassAccessorDecoratorTargetType(Type thisType, Type valueType) =>
        tryCreateTypeReference(getGlobalClassAccessorDecoratorTargetType(), [thisType, valueType]);

    internal Type newClassAccessorDecoratorResultType(Type thisType, Type valueType) =>
        tryCreateTypeReference(getGlobalClassAccessorDecoratorResultType(), [thisType, valueType]);

    internal Type newClassFieldDecoratorInitializerMutatorType(Type thisType, Type valueType)
    {
        var thisParam = newParameter("this", thisType);
        var valueParam = newParameter("value", valueType);
        return newFunctionType(null, thisParam, [valueParam], valueType);
    }

    // Creates a call signature for an ES Decorator. This method is used by the semantics of
    // `getESDecoratorCallSignature`, which you should probably be using instead.
    internal Signature newESDecoratorCallSignature(Type targetType, Type contextType, Type nonOptionalReturnType)
    {
        var targetParam = newParameter("target", targetType);
        var contextParam = newParameter("context", contextType);
        var returnType = getUnionType([nonOptionalReturnType, voidType]);
        return newCallSignature(null, null /*thisParameter*/, [targetParam, contextParam], returnType);
    }

    // Creates a synthetic `FunctionType`
    internal Type newFunctionType(Type[] typeParameters, Symbol thisParameter, Symbol[] parameters, Type returnType)
    {
        var signature = newCallSignature(typeParameters, thisParameter, parameters, returnType);
        return getOrCreateTypeFromSignature(signature);
    }

    internal Type newGetterFunctionType(Type t) => newFunctionType(null, null /*thisParameter*/, null, t);

    internal Type newSetterFunctionType(Type t)
    {
        var valueParam = newParameter("value", t);
        return newFunctionType(null, null /*thisParameter*/, [valueParam], voidType);
    }

    // Creates a synthetic `Signature` corresponding to a call signature.
    internal Signature newCallSignature(Type[] typeParameters, Symbol thisParameter, Symbol[] parameters, Type returnType)
    {
        var decl = factory.NewFunctionTypeNode(null, null, factory.NewKeywordTypeNode(Kind.AnyKeyword));
        return newSignature(SignatureFlags.None, decl, typeParameters, thisParameter, parameters, returnType, null, len(parameters));
    }

    internal Type newTypedPropertyDescriptorType(Type propertyType) =>
        createTypeFromGenericGlobalType(getGlobalTypedPropertyDescriptorType(), [propertyType]);

    internal Type getParentTypeOfClassElement(Node node)
    {
        var classSymbol = getSymbolOfNode(node.Parent);
        if (AstUtil.IsStatic(node))
        {
            return getTypeOfSymbol(classSymbol);
        }
        return getDeclaredTypeOfSymbol(classSymbol);
    }

    internal Type getClassElementPropertyKeyType(Node element)
    {
        var name = element.Name();
        switch (name.Kind)
        {
            case Kind.Identifier:
            case Kind.NumericLiteral:
            case Kind.StringLiteral:
                return getStringLiteralType(name.Text());
            case Kind.ComputedPropertyName:
                var nameType = checkComputedPropertyName(name);
                if (isTypeAssignableToKind(nameType, TypeFlags.ESSymbolLike))
                {
                    return nameType;
                }
                return stringType;
        }
        return errorType;
    }

    internal Type getTypeOfPropertyOfContextualType(Type t, string name) => getTypeOfPropertyOfContextualTypeEx(t, name, null);

    internal Type getTypeOfPropertyOfContextualTypeEx(Type t, string name, Type nameType)
    {
        if ((t.flags & TypeFlags.Union) == 0)
        {
            // Handle non-union types directly to avoid allocating a closure for mapTypeEx.
            if ((t.flags & TypeFlags.Never) != 0)
            {
                return t;
            }
            return getTypeOfPropertyOfContextualTypeWorker(t, name, nameType);
        }
        return mapTypeEx(t, (c: this, name, nameType), static (st, t) => st.c.getTypeOfPropertyOfContextualTypeWorker(t, st.name, st.nameType), true /*noReductions*/);
    }

    internal Type getTypeOfPropertyOfContextualTypeWorker(Type t, string name, Type nameType)
    {
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            Type[] types = null;
            List<Type> indexInfoCandidates = null;
            var ignoreIndexInfos = false;
            foreach (var constituentType in t.Types() ?? [])
            {
                if ((constituentType.flags & TypeFlags.Object) == 0)
                {
                    continue;
                }
                if (isGenericMappedType(constituentType) && getMappedTypeNameTypeKind(constituentType) != MappedTypeNameTypeKind.Remapping)
                {
                    var substitutedType = getIndexedMappedTypeSubstitutedTypeOfContextualType(constituentType, name, nameType);
                    types = appendContextualPropertyTypeConstituent(types, substitutedType);
                    continue;
                }
                var propertyType = getTypeOfConcretePropertyOfContextualType(constituentType, name);
                if (propertyType == null)
                {
                    if (!ignoreIndexInfos)
                    {
                        (indexInfoCandidates ??= new()).Add(constituentType);
                    }
                    continue;
                }
                ignoreIndexInfos = true;
                indexInfoCandidates = null;
                types = appendContextualPropertyTypeConstituent(types, propertyType);
            }
            if (indexInfoCandidates != null)
            {
                foreach (var candidate in indexInfoCandidates)
                {
                    var indexInfoType = getTypeFromIndexInfosOfContextualType(candidate, name, nameType);
                    types = appendContextualPropertyTypeConstituent(types, indexInfoType);
                }
            }
            if (len(types) == 0)
            {
                return null;
            }
            if (types.Length == 1)
            {
                return types[0];
            }
            return getIntersectionType(types);
        }
        if ((t.flags & TypeFlags.Object) == 0)
        {
            return null;
        }
        if (isGenericMappedType(t) && getMappedTypeNameTypeKind(t) != MappedTypeNameTypeKind.Remapping)
        {
            return getIndexedMappedTypeSubstitutedTypeOfContextualType(t, name, nameType);
        }
        var result = getTypeOfConcretePropertyOfContextualType(t, name);
        if (result != null)
        {
            return result;
        }
        return getTypeFromIndexInfosOfContextualType(t, name, nameType);
    }

    internal Type getIndexedMappedTypeSubstitutedTypeOfContextualType(Type t, string name, Type nameType)
    {
        var propertyNameType = nameType;
        if (propertyNameType == null)
        {
            propertyNameType = getStringLiteralType(name);
        }
        var constraint = getConstraintTypeFromMappedType(t);
        // special case for conditional types pretending to be negated types
        if (t.AsMappedType().nameType != null && isExcludedMappedPropertyName(t.AsMappedType().nameType, propertyNameType) || isExcludedMappedPropertyName(constraint, propertyNameType))
        {
            return null;
        }
        var constraintOfConstraint = getBaseConstraintOrType(constraint);
        if (!isTypeAssignableTo(propertyNameType, constraintOfConstraint))
        {
            return null;
        }
        return substituteIndexedMappedType(t, propertyNameType);
    }

    internal bool isExcludedMappedPropertyName(Type t, Type propertyNameType)
    {
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            return (getReducedType(getTrueTypeFromConditionalType(t)).flags & TypeFlags.Never) != 0 &&
                getActualTypeVariable(getFalseTypeFromConditionalType(t)) == getActualTypeVariable(t.AsConditionalType().checkType) &&
                isTypeAssignableTo(propertyNameType, t.AsConditionalType().extendsType);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Some(t.Types(), (c: this, propertyNameType), static (st, t) => st.c.isExcludedMappedPropertyName(t, st.propertyNameType));
        }
        return false;
    }

    internal Type getTypeOfConcretePropertyOfContextualType(Type t, string name)
    {
        var prop = getPropertyOfType(t, name);
        if (prop == null || isCircularMappedProperty(prop))
        {
            return null;
        }
        return removeMissingType(getTypeOfSymbol(prop), (prop.Flags() & SymbolFlags.Optional) != 0);
    }

    internal Type getTypeFromIndexInfosOfContextualType(Type t, string name, Type nameType)
    {
        if (isTupleType(t) && JsNumUtil.IsNumericLiteralName(name) && JsNumUtil.FromString(name) >= 0)
        {
            var restType = getElementTypeOfSliceOfTupleType(t, t.TargetTupleType().fixedLength, 0 /*endSkipCount*/, false /*writing*/, true /*noReductions*/);
            if (restType != null)
            {
                return restType;
            }
        }
        var indexInfos = getIndexInfosOfStructuredType(t);
        if (len(indexInfos) == 0)
        {
            return null;
        }
        if (nameType == null)
        {
            nameType = getStringLiteralType(name);
        }
        var indexInfo = findApplicableIndexInfo(indexInfos, nameType);
        if (indexInfo == null)
        {
            return null;
        }
        return indexInfo.valueType;
    }

    internal bool isCircularMappedProperty(Symbol symbol)
    {
        if ((symbol.CheckFlags() & CheckFlags.Mapped) != 0)
        {
            ref var links = ref valueSymbolLinks.Get(symbol);
            return links.resolvedType == null && findResolutionCycleStartIndex(symbol, TypeSystemPropertyName.Type) >= 0;
        }
        return false;
    }

    internal Type[] appendContextualPropertyTypeConstituent(Type[] types, Type t)
    {
        // any doesn't provide any contextual information but could spoil the overall result by nullifying contextual information
        // provided by other intersection constituents so it gets replaced with `unknown` as `T & unknown` is just `T` and all
        // types computed based on the contextual information provided by other constituens are still assignable to any
        if (t == null)
        {
            return types;
        }
        if ((t.flags & TypeFlags.Any) != 0)
        {
            return partF_append(types, unknownType);
        }
        return partF_append(types, t);
    }

    // Return the contextual type for a given expression node. During overload resolution, a contextual type may temporarily
    // be "pushed" onto a node using the contextualType property.
    internal Type getApparentTypeOfContextualType(Node node, ContextFlags contextFlags)
    {
        Type contextualType;
        if (AstUtil.IsObjectLiteralMethod(node))
        {
            contextualType = getContextualTypeForObjectLiteralMethod(node, contextFlags);
        }
        else
        {
            contextualType = getContextualType(node, contextFlags);
        }
        var instantiatedType = instantiateContextualType(contextualType, node, contextFlags);
        if (instantiatedType != null && !((contextFlags & ContextFlags.NoConstraints) != 0 && (instantiatedType.flags & TypeFlags.TypeVariable) != 0))
        {
            var apparentType = mapTypeEx(instantiatedType, this, static (c, t) =>
            {
                if ((t.objectFlags & ObjectFlags.Mapped) != 0)
                {
                    return t;
                }
                return c.getApparentType(t);
            }, true);
            if ((apparentType.flags & TypeFlags.Union) != 0 && AstUtil.IsObjectLiteralExpression(node))
            {
                return discriminateContextualTypeByObjectMembers(node, apparentType);
            }
            if ((apparentType.flags & TypeFlags.Union) != 0 && AstUtil.IsJsxAttributes(node))
            {
                return discriminateContextualTypeByJSXAttributes(node, apparentType);
            }
            return apparentType;
        }
        return null;
    }
}

public sealed partial class ObjectLiteralDiscriminator
{
    internal int len() => CheckerUtil.len(props) + CheckerUtil.len(members);

    internal string name(int index)
    {
        if (index < CheckerUtil.len(props))
        {
            return props[index].Symbol().Name();
        }
        return members[index - CheckerUtil.len(props)].Name();
    }

    internal bool matches(int index, Type t)
    {
        Type propType;
        if (index < CheckerUtil.len(props))
        {
            var prop = props[index];
            if (AstUtil.IsPropertyAssignment(prop) || AstUtil.IsJsxAttribute(prop))
            {
                var initializer = prop.Initializer();
                if (initializer != null)
                {
                    propType = c.getContextFreeTypeOfExpression(prop.Initializer());
                }
                else
                {
                    propType = c.trueType; // JsxAttribute without initializer is always true
                }
            }
            else
            {
                propType = c.getContextFreeTypeOfExpression(prop.Name());
            }
        }
        else
        {
            propType = c.undefinedType;
        }
        foreach (var s in propType.Distributed() ?? [])
        {
            if (c.isTypeAssignableTo(s, t))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal Type discriminateContextualTypeByObjectMembers(Node node, Type contextualType)
    {
        var key = new DiscriminatedContextualTypeKey { nodeId = AstUtil.GetNodeId(node), typeId = contextualType.id };
        var discriminated = discriminatedContextualTypes.GetValueOrDefault(key);
        if (discriminated != null)
        {
            return discriminated;
        }
        discriminated = getMatchingUnionConstituentForObjectLiteral(contextualType, node);
        if (discriminated == null)
        {
            // Captures passed as state: closures over the parameters would be allocated on every call, cache hits included.
            var discriminantProperties = CoreUtil.Filter(node.Properties(), (c: this, contextualType), static (st, p) =>
            {
                var symbol = p.Symbol();
                if (symbol == null)
                {
                    return false;
                }
                if (AstUtil.IsPropertyAssignment(p))
                {
                    return st.c.isPossiblyDiscriminantValue(p.Initializer()) && st.c.isDiscriminantProperty(st.contextualType, symbol.Name());
                }
                if (AstUtil.IsShorthandPropertyAssignment(p))
                {
                    return st.c.isDiscriminantProperty(st.contextualType, symbol.Name());
                }
                return false;
            });
            var discriminantMembers = CoreUtil.Filter(getLayoutPropertiesOfType(contextualType), (c: this, node, contextualType), static (st, s) =>
                (s.Flags() & SymbolFlags.Optional) != 0 && st.node.Symbol().Members().Get(s.Name()) == null && st.c.isDiscriminantProperty(st.contextualType, s.Name()));
            var discriminator = new ObjectLiteralDiscriminator { c = this, props = discriminantProperties, members = discriminantMembers };
            discriminated = discriminateTypeByDiscriminableItems(contextualType, discriminator);
        }
        discriminatedContextualTypes[key] = discriminated;
        return discriminated;
    }

    internal Type getMatchingUnionConstituentForObjectLiteral(Type unionType, Node node)
    {
        var keyPropertyName = getKeyPropertyName(unionType);
        if (keyPropertyName != "")
        {
            var propNode = CoreUtil.Find(node.Properties(), p =>
                p.Symbol() != null && AstUtil.IsPropertyAssignment(p) && p.Symbol().Name() == keyPropertyName && isPossiblyDiscriminantValue(p.Initializer()));
            if (propNode != null)
            {
                var propType = getContextFreeTypeOfExpression(propNode.Initializer());
                return getConstituentTypeForKeyType(unionType, propType);
            }
        }
        return null;
    }

    // Return true if the given expression is possibly a discriminant value. We limit the kinds of
    // expressions we check to those that don't depend on their contextual type in order not to cause
    // recursive (and possibly infinite) invocations of getContextualType.
    internal bool isPossiblyDiscriminantValue(Node node)
    {
        switch (node.Kind)
        {
            case Kind.StringLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateExpression:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NullKeyword:
            case Kind.Identifier:
            case Kind.UndefinedKeyword:
                return true;
            case Kind.PropertyAccessExpression:
            case Kind.ParenthesizedExpression:
                return isPossiblyDiscriminantValue(node.Expression());
            case Kind.JsxExpression:
                return node.Expression() == null || isPossiblyDiscriminantValue(node.Expression());
        }
        return false;
    }

    // If the given contextual type contains instantiable types and if a mapper representing
    // return type inferences is available, instantiate those types using that mapper.
    internal Type instantiateContextualType(Type contextualType, Node node, ContextFlags contextFlags)
    {
        if (contextualType != null && maybeTypeOfKind(contextualType, TypeFlags.Instantiable))
        {
            var inferenceContext = getInferenceContext(node);
            // If no inferences have been made, and none of the type parameters for which we are inferring
            // specify default types, nothing is gained from instantiating as type parameters would just be
            // replaced with their constraints similar to the apparent type.
            if (inferenceContext != null)
            {
                if ((contextFlags & ContextFlags.Signature) != 0 && CoreUtil.Some(inferenceContext.inferences, hasInferenceCandidatesOrDefault))
                {
                    // For contextual signatures we incorporate all inferences made so far, e.g. from return
                    // types as well as arguments to the left in a function call.
                    var t = instantiateInstantiableTypes(contextualType, inferenceContext.nonFixingMapper);
                    if ((t.flags & TypeFlags.AnyOrUnknown) == 0)
                    {
                        return t;
                    }
                }
                if (inferenceContext.returnMapper != null)
                {
                    // For other purposes (e.g. determining whether to produce literal types) we only
                    // incorporate inferences made from the return type in a function call. We remove
                    // the 'boolean' type from the contextual type such that contextually typed boolean
                    // literals actually end up widening to 'boolean' (see #48363).
                    var t = instantiateInstantiableTypes(contextualType, inferenceContext.returnMapper);
                    if ((t.flags & (TypeFlags.AnyOrUnknown | TypeFlags.Never)) == 0)
                    {
                        if ((t.flags & TypeFlags.Union) != 0 && containsType(t.Types(), regularFalseType) && containsType(t.Types(), regularTrueType))
                        {
                            return filterType(t, this, static (c, t) => t != c.regularFalseType && t != c.regularTrueType);
                        }
                        return t;
                    }
                }
            }
        }
        return contextualType;
    }

    // This function is similar to instantiateType, except that (a) it only instantiates types that
    // are classified as instantiable (i.e. it doesn't instantiate object types), and (b) it performs
    // no reductions on instantiated union types.
    internal Type instantiateInstantiableTypes(Type t, TypeMapper mapper)
    {
        if ((t.flags & TypeFlags.Instantiable) != 0)
        {
            return instantiateType(t, mapper);
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return getUnionTypeEx(CoreUtil.Map(t.Types(), (c: this, mapper), static (st, t) => st.c.instantiateInstantiableTypes(t, st.mapper)), UnionReduction.None, null, null);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return getIntersectionType(CoreUtil.Map(t.Types(), (c: this, mapper), static (st, t) => st.c.instantiateInstantiableTypes(t, st.mapper)));
        }
        return t;
    }

    internal void pushCachedContextualType(Node node) =>
        pushContextualType(node, getContextualType(node, ContextFlags.None), true /*isCache*/);

    internal void pushContextualType(Node node, Type t, bool isCache) =>
        (contextualInfos ??= new()).Add(new ContextualInfo { node = node, t = t, isCache = isCache });

    internal void popContextualType()
    {
        var lastIndex = len(contextualInfos) - 1;
        contextualInfos.RemoveAt(lastIndex);
    }

    internal int findContextualNode(Node node, bool includeCaches)
    {
        for (var i = 0; i < len(contextualInfos); i++)
        {
            var info = contextualInfos[i];
            if (node == info.node && (includeCaches || !info.isCache))
            {
                return i;
            }
        }
        return -1;
    }

    // Returns true if the given expression contains (at any level of nesting) a function or arrow expression
    // that is subject to contextual typing.
    internal bool isContextSensitive(Node node)
    {
        switch (node.Kind)
        {
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.MethodDeclaration:
            case Kind.FunctionDeclaration:
                return isContextSensitiveFunctionLikeDeclaration(node);
            case Kind.ObjectLiteralExpression:
                return CoreUtil.Some(node.Properties(), isContextSensitive);
            case Kind.ArrayLiteralExpression:
                return CoreUtil.Some(node.Elements(), isContextSensitive);
            case Kind.ConditionalExpression:
                return isContextSensitive(node.AsConditionalExpression().WhenTrue) || isContextSensitive(node.AsConditionalExpression().WhenFalse);
            case Kind.BinaryExpression:
            {
                var binary = node.AsBinaryExpression();
                return AstUtil.NodeKindIs(binary.OperatorToken, Kind.BarBarToken, Kind.QuestionQuestionToken) && (isContextSensitive(binary.Left) || isContextSensitive(binary.Right));
            }
            case Kind.PropertyAssignment:
                return isContextSensitive(node.Initializer());
            case Kind.ParenthesizedExpression:
                return isContextSensitive(node.Expression());
            case Kind.JsxAttributes:
                return CoreUtil.Some(node.Properties(), isContextSensitive) || AstUtil.IsJsxOpeningElement(node.Parent) && CoreUtil.Some(node.Parent.Parent.Children().Nodes, isContextSensitive);
            case Kind.JsxAttribute:
            {
                // If there is no initializer, JSX attribute has a boolean value of true which is not context sensitive.
                var initializer = node.Initializer();
                return initializer != null && isContextSensitive(initializer);
            }
            case Kind.JsxExpression:
            {
                // It is possible to that node.expression is undefined (e.g <div x={} />)
                var expression = node.Expression();
                return expression != null && isContextSensitive(expression);
            }
            case Kind.YieldExpression:
            {
                var expression = node.Expression();
                return expression != null && isContextSensitive(expression);
            }
        }
        return false;
    }

    internal bool isContextSensitiveFunctionLikeDeclaration(Node node) =>
        AstUtil.HasContextSensitiveParameters(node) || hasContextSensitiveReturnExpression(node) || hasContextSensitiveYieldExpression(node);

    internal bool hasContextSensitiveReturnExpression(Node node)
    {
        if (node.TypeParameters() != null || node.Type() != null)
        {
            return false;
        }
        var body = node.Body();
        if (body == null)
        {
            return false;
        }
        if (!AstUtil.IsBlock(body))
        {
            return isContextSensitive(body);
        }
        // Go: func(statement) bool { return statement.Expression() != nil && c.isContextSensitive(statement.Expression()) },
        // cached once per checker (Checker.Delegates.cs) instead of allocated per call.
        return AstUtil.ForEachReturnStatement(body, isContextSensitiveReturnStatementFunc);
    }

    internal bool hasContextSensitiveYieldExpression(Node node) =>
        (AstUtil.GetFunctionFlags(node) & FunctionFlags.Generator) != 0 && node.Body() != null && forEachYieldExpression(node.Body(), isContextSensitive);

    internal void pushInferenceContext(Node node, InferenceContext context) =>
        (inferenceContextInfos ??= new()).Add(new InferenceContextInfo { node = node, context = context });

    internal void popInferenceContext()
    {
        var lastIndex = len(inferenceContextInfos) - 1;
        inferenceContextInfos.RemoveAt(lastIndex);
    }

    internal InferenceContext getInferenceContext(Node node)
    {
        for (var i = len(inferenceContextInfos) - 1; i >= 0; i--)
        {
            var v = inferenceContextInfos[i];
            if (isNodeDescendantOf(node, v.node))
            {
                return v.context;
            }
        }
        return null;
    }

    internal TypeFacts getTypeFacts(Type t, TypeFacts mask) => getTypeFactsWorker(t, mask) & mask;

    internal bool hasTypeFacts(Type t, TypeFacts mask) => getTypeFacts(t, mask) != 0;

    internal TypeFacts getTypeFactsWorker(Type t, TypeFacts callerOnlyNeeds)
    {
        if ((t.flags & (TypeFlags.Intersection | TypeFlags.Instantiable)) != 0)
        {
            t = getBaseConstraintOfType(t);
            if (t == null)
            {
                t = unknownType;
            }
        }
        var flags = t.flags;
        if ((flags & (TypeFlags.String | TypeFlags.StringMapping)) != 0)
        {
            if (strictNullChecks)
            {
                return TypeFacts.StringStrictFacts;
            }
            return TypeFacts.StringFacts;
        }
        if ((flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral)) != 0)
        {
            var isEmpty = (flags & TypeFlags.StringLiteral) != 0 && getStringLiteralValue(t) == "";
            if (strictNullChecks)
            {
                if (isEmpty)
                {
                    return TypeFacts.EmptyStringStrictFacts;
                }
                return TypeFacts.NonEmptyStringStrictFacts;
            }
            if (isEmpty)
            {
                return TypeFacts.EmptyStringFacts;
            }
            return TypeFacts.NonEmptyStringFacts;
        }
        if ((flags & (TypeFlags.Number | TypeFlags.Enum)) != 0)
        {
            if (strictNullChecks)
            {
                return TypeFacts.NumberStrictFacts;
            }
            return TypeFacts.NumberFacts;
        }
        if ((flags & TypeFlags.NumberLiteral) != 0)
        {
            var isZero = getNumberLiteralValue(t) == 0;
            if (strictNullChecks)
            {
                if (isZero)
                {
                    return TypeFacts.ZeroNumberStrictFacts;
                }
                return TypeFacts.NonZeroNumberStrictFacts;
            }
            if (isZero)
            {
                return TypeFacts.ZeroNumberFacts;
            }
            return TypeFacts.NonZeroNumberFacts;
        }
        if ((flags & TypeFlags.BigInt) != 0)
        {
            if (strictNullChecks)
            {
                return TypeFacts.BigIntStrictFacts;
            }
            return TypeFacts.BigIntFacts;
        }
        if ((flags & TypeFlags.BigIntLiteral) != 0)
        {
            var isZero = isZeroBigInt(t);
            if (strictNullChecks)
            {
                if (isZero)
                {
                    return TypeFacts.ZeroBigIntStrictFacts;
                }
                return TypeFacts.NonZeroBigIntStrictFacts;
            }
            if (isZero)
            {
                return TypeFacts.ZeroBigIntFacts;
            }
            return TypeFacts.NonZeroBigIntFacts;
        }
        if ((flags & TypeFlags.Boolean) != 0)
        {
            if (strictNullChecks)
            {
                return TypeFacts.BooleanStrictFacts;
            }
            return TypeFacts.BooleanFacts;
        }
        if ((flags & TypeFlags.BooleanLike) != 0)
        {
            var isFalse = t == falseType || t == regularFalseType;
            if (strictNullChecks)
            {
                if (isFalse)
                {
                    return TypeFacts.FalseStrictFacts;
                }
                return TypeFacts.TrueStrictFacts;
            }
            if (isFalse)
            {
                return TypeFacts.FalseFacts;
            }
            return TypeFacts.TrueFacts;
        }
        if ((flags & TypeFlags.Object) != 0)
        {
            TypeFacts possibleFacts;
            if (strictNullChecks)
            {
                possibleFacts = TypeFacts.EmptyObjectStrictFacts | TypeFacts.FunctionStrictFacts | TypeFacts.ObjectStrictFacts;
            }
            else
            {
                possibleFacts = TypeFacts.EmptyObjectFacts | TypeFacts.FunctionFacts | TypeFacts.ObjectFacts;
            }
            if ((callerOnlyNeeds & possibleFacts) == 0)
            {
                // If the caller doesn't care about any of the facts that we could possibly produce,
                // return zero so we can skip resolving members.
                return TypeFacts.None;
            }
            if ((t.objectFlags & ObjectFlags.Anonymous) != 0 && isEmptyObjectType(t))
            {
                if (strictNullChecks)
                {
                    return TypeFacts.EmptyObjectStrictFacts;
                }
                return TypeFacts.EmptyObjectFacts;
            }
            if (isFunctionObjectType(t))
            {
                if (strictNullChecks)
                {
                    return TypeFacts.FunctionStrictFacts;
                }
                return TypeFacts.FunctionFacts;
            }
            if (strictNullChecks)
            {
                return TypeFacts.ObjectStrictFacts;
            }
            return TypeFacts.ObjectFacts;
        }
        if ((flags & TypeFlags.Void) != 0)
        {
            return TypeFacts.VoidFacts;
        }
        if ((flags & TypeFlags.Undefined) != 0)
        {
            return TypeFacts.UndefinedFacts;
        }
        if ((flags & TypeFlags.Null) != 0)
        {
            return TypeFacts.NullFacts;
        }
        if ((flags & TypeFlags.ESSymbolLike) != 0)
        {
            if (strictNullChecks)
            {
                return TypeFacts.SymbolStrictFacts;
            }
            else
            {
                return TypeFacts.SymbolFacts;
            }
        }
        if ((flags & TypeFlags.NonPrimitive) != 0)
        {
            if (strictNullChecks)
            {
                return TypeFacts.ObjectStrictFacts;
            }
            else
            {
                return TypeFacts.ObjectFacts;
            }
        }
        if ((flags & TypeFlags.Never) != 0)
        {
            return TypeFacts.None;
        }
        if ((flags & TypeFlags.Union) != 0)
        {
            TypeFacts facts = 0;
            foreach (var u in t.Types() ?? [])
            {
                facts |= getTypeFactsWorker(u, callerOnlyNeeds);
            }
            return facts;
        }
        if ((flags & TypeFlags.Intersection) != 0)
        {
            return getIntersectionTypeFacts(t, callerOnlyNeeds);
        }
        return TypeFacts.UnknownFacts;
    }

    internal TypeFacts getIntersectionTypeFacts(Type t, TypeFacts callerOnlyNeeds)
    {
        // When an intersection contains a primitive type we ignore object type constituents as they are
        // presumably type tags. For example, in string & { __kind__: "name" } we ignore the object type.
        var ignoreObjects = maybeTypeOfKind(t, TypeFlags.Primitive);
        // When computing the type facts of an intersection type, certain type facts are computed as `and`
        // and others are computed as `or`.
        var oredFacts = TypeFacts.None;
        var andedFacts = TypeFacts.All;
        foreach (var u in t.Types() ?? [])
        {
            if (!(ignoreObjects && (u.flags & TypeFlags.Object) != 0))
            {
                var f = getTypeFactsWorker(u, callerOnlyNeeds);
                oredFacts |= f;
                andedFacts &= f;
            }
        }
        return oredFacts & TypeFacts.OrFactsMask | andedFacts & TypeFacts.AndFactsMask;
    }
}

public static partial class CheckerUtil
{
    internal static bool isZeroBigInt(Type t) => getBigIntLiteralValue(t) == default(PseudoBigInt);
}

public sealed partial class Checker
{
    internal bool isFunctionObjectType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.EvolvingArray) != 0)
        {
            return false;
        }
        // We do a quick check for a "bind" property before performing the more expensive subtype
        // check. This gives us a quicker out in the common case where an object type is not a function.
        var resolved = resolveStructuredTypeMembers(t);
        return len(resolved.getSignatures()) != 0 || resolved.getMember("bind") != null && isTypeSubtypeOf(t, globalFunctionType);
    }

    internal Type getTypeWithFacts(Type t, TypeFacts include) => filterType(t, (c: this, include), static (st, t) => st.c.hasTypeFacts(t, st.include));

    // This function is similar to getTypeWithFacts, except that in strictNullChecks mode it replaces type
    // unknown with the union {} | null | undefined (and reduces that accordingly), and it intersects remaining
    // instantiable types with {}, {} | null, or {} | undefined in order to remove null and/or undefined.
    internal Type getAdjustedTypeWithFacts(Type t, TypeFacts facts)
    {
        var reduced = recombineUnknownType(getTypeWithFacts(CoreUtil.IfElse(strictNullChecks && (t.flags & TypeFlags.Unknown) != 0, unknownUnionType, t), facts));
        if (strictNullChecks)
        {
            switch (facts)
            {
                case TypeFacts.NEUndefined:
                    return removeNullableByIntersection(reduced, TypeFacts.EQUndefined, TypeFacts.EQNull, TypeFacts.IsNull, nullType);
                case TypeFacts.NENull:
                    return removeNullableByIntersection(reduced, TypeFacts.EQNull, TypeFacts.EQUndefined, TypeFacts.IsUndefined, undefinedType);
                case TypeFacts.NEUndefinedOrNull:
                case TypeFacts.Truthy:
                    return mapType(reduced, this, static (c, t) =>
                    {
                        if (c.hasTypeFacts(t, TypeFacts.EQUndefinedOrNull))
                        {
                            return c.getGlobalNonNullableTypeInstantiation(t);
                        }
                        return t;
                    });
            }
        }
        return reduced;
    }

    internal Type removeNullableByIntersection(Type t, TypeFacts targetFacts, TypeFacts otherFacts, TypeFacts otherIncludesFacts, Type otherType)
    {
        var facts = getTypeFacts(t, TypeFacts.EQUndefined | TypeFacts.EQNull | TypeFacts.IsUndefined | TypeFacts.IsNull);
        // Simply return the type if it never compares equal to the target nullable.
        if ((facts & targetFacts) == 0)
        {
            return t;
        }
        // By default we intersect with a union of {} and the opposite nullable.
        var emptyAndOtherUnion = getUnionType([emptyObjectType, otherType]);
        // For each constituent type that can compare equal to the target nullable, intersect with the above union
        // if the type doesn't already include the opposite nullable and the constituent can compare equal to the
        // opposite nullable; otherwise, just intersect with {}.
        return mapType(t, t =>
        {
            if (hasTypeFacts(t, targetFacts))
            {
                if ((facts & otherIncludesFacts) == 0 && hasTypeFacts(t, otherFacts))
                {
                    return getIntersectionType([t, emptyAndOtherUnion]);
                }
                return getIntersectionType([t, emptyObjectType]);
            }
            return t;
        });
    }

    internal Type recombineUnknownType(Type t)
    {
        if (t == unknownUnionType)
        {
            return unknownType;
        }
        return t;
    }

    internal Type getGlobalNonNullableTypeInstantiation(Type t)
    {
        var alias = getGlobalNonNullableTypeAliasOrNil();
        if (alias != null)
        {
            return getTypeAliasInstantiation(alias, [t], null);
        }
        return getIntersectionType([t, emptyObjectType]);
    }

    internal Type convertAutoToAny(Type t)
    {
        if (t == autoType)
        {
            return anyType;
        }
        if (t == autoArrayType)
        {
            return anyArrayType;
        }
        return t;
    }

    // Gets the "awaited type" of a type.
    // @param type The type to await.
    // @param withAlias When `true`, wraps the "awaited type" in `Awaited<T>` if needed.
    // @remarks The "awaited type" of an expression is its "promised type" if the expression is a
    // Promise-like type; otherwise, it is the type of the expression. This is used to reflect
    // The runtime behavior of the `await` keyword.
    internal Type checkAwaitedType(Type t, bool withAlias, Node errorNode, Message diagnosticMessage)
    {
        Type awaitedType;
        if (withAlias)
        {
            awaitedType = getAwaitedTypeEx(t, errorNode, diagnosticMessage);
        }
        else
        {
            awaitedType = getAwaitedTypeNoAliasEx(t, errorNode, diagnosticMessage);
        }
        if (awaitedType != null)
        {
            return awaitedType;
        }
        return errorType;
    }

    // Gets the "awaited type" of a type.
    //
    // The "awaited type" of an expression is its "promised type" if the expression is a
    // Promise-like type; otherwise, it is the type of the expression. If the "promised
    // type" is itself a Promise-like, the "promised type" is recursively unwrapped until a
    // non-promise type is found.
    //
    // This is used to reflect the runtime behavior of the `await` keyword.
    internal Type getAwaitedType(Type t) => getAwaitedTypeEx(t, null, null);

    internal Type getAwaitedTypeEx(Type t, Node errorNode, Message diagnosticMessage, params ReadOnlySpan<object> args)
    {
        var awaitedType = getAwaitedTypeNoAliasEx(t, errorNode, diagnosticMessage, args);
        if (awaitedType != null)
        {
            return createAwaitedTypeIfNeeded(awaitedType);
        }
        return null;
    }

    // Gets the "awaited type" of a type without introducing an `Awaited<T>` wrapper.
    internal Type getAwaitedTypeNoAlias(Type t) => getAwaitedTypeNoAliasEx(t, null, null);

    internal Type getAwaitedTypeNoAliasEx(Type t, Node errorNode, Message diagnosticMessage, params ReadOnlySpan<object> args)
    {
        if (IsTypeAny(t))
        {
            return t;
        }
        // If this is already an `Awaited<T>`, just return it. This avoids `Awaited<Awaited<T>>` in higher-order
        if (isAwaitedTypeInstantiation(t))
        {
            return t;
        }
        // If we've already cached an awaited type, return a possible `Awaited<T>` for it.
        var key = new CachedTypeKey { kind = CachedTypeKind.AwaitedType, typeId = t.id };
        var cachedAwaitedType = cachedTypes.GetValueOrDefault(key);
        if (cachedAwaitedType != null)
        {
            return cachedAwaitedType;
        }
        // For a union, get a union of the awaited types of each constituent.
        if ((t.flags & TypeFlags.Union) != 0)
        {
            if (awaitedTypeStack != null && awaitedTypeStack.Contains(t))
            {
                if (errorNode != null)
                {
                    error(errorNode, Diagnostics.Type_is_referenced_directly_or_indirectly_in_the_fulfillment_callback_of_its_own_then_method);
                }
                return null;
            }
            (awaitedTypeStack ??= new()).Add(t);
            var argsArray = args.ToArray();
            var mapped = mapType(t, t => getAwaitedTypeNoAliasEx(t, errorNode, diagnosticMessage, argsArray));
            awaitedTypeStack.RemoveAt(awaitedTypeStack.Count - 1);
            cachedTypes[key] = mapped;
            return mapped;
        }
        // If `type` is generic and should be wrapped in `Awaited<T>`, return it.
        if (isAwaitedTypeNeeded(t))
        {
            cachedTypes[key] = t;
            return t;
        }
        var thisTypeForError = new StrongBox<Type>();
        var promisedType = getPromisedTypeOfPromiseEx(t, null /*errorNode*/, thisTypeForError);
        if (promisedType != null)
        {
            if (t == promisedType || awaitedTypeStack != null && awaitedTypeStack.Contains(promisedType))
            {
                // Verify that we don't have a bad actor in the form of a promise whose
                // promised type is the same as the promise type, or a mutually recursive
                // promise. If so, we return undefined as we cannot guess the shape. If this
                // were the actual case in the JavaScript, this Promise would never resolve.
                //
                // An example of a bad actor with a singly-recursive promise type might
                // be:
                //
                //  interface BadPromise {
                //      then(
                //          onfulfilled: (value: BadPromise) => any,
                //          onrejected: (error: any) => any): BadPromise;
                //  }
                //
                // The above interface will pass the PromiseLike check, and return a
                // promised type of `BadPromise`. Since this is a self reference, we
                // don't want to keep recursing ad infinitum.
                //
                // An example of a bad actor in the form of a mutually-recursive
                // promise type might be:
                //
                //  interface BadPromiseA {
                //      then(
                //          onfulfilled: (value: BadPromiseB) => any,
                //          onrejected: (error: any) => any): BadPromiseB;
                //  }
                //
                //  interface BadPromiseB {
                //      then(
                //          onfulfilled: (value: BadPromiseA) => any,
                //          onrejected: (error: any) => any): BadPromiseA;
                //  }
                //
                if (errorNode != null)
                {
                    error(errorNode, Diagnostics.Type_is_referenced_directly_or_indirectly_in_the_fulfillment_callback_of_its_own_then_method);
                }
                return null;
            }
            // Keep track of the type we're about to unwrap to avoid bad recursive promise types.
            // See the comments above for more information.
            (awaitedTypeStack ??= new()).Add(t);
            var awaitedType = getAwaitedTypeNoAliasEx(promisedType, errorNode, diagnosticMessage, args);
            awaitedTypeStack.RemoveAt(awaitedTypeStack.Count - 1);
            if (awaitedType == null)
            {
                return null;
            }
            cachedTypes[key] = awaitedType;
            return awaitedType;
        }
        // The type was not a promise, so it could not be unwrapped any further.
        // As long as the type does not have a callable "then" property, it is
        // safe to return the type; otherwise, an error is reported and we return
        // undefined.
        //
        // An example of a non-promise "thenable" might be:
        //
        //  await { then(): void {} }
        //
        // The "thenable" does not match the minimal definition for a promise. When
        // a Promise/A+-compatible or ES6 promise tries to adopt this value, the promise
        // will never settle. We treat this as an error to help flag an early indicator
        // of a runtime problem. If the user wants to return this value from an async
        // function, they would need to wrap it in some other value. If they want it to
        // be treated as a promise, they can cast to <any>.
        if (isThenableType(t))
        {
            if (errorNode != null)
            {
                Diagnostic diagnostic = null;
                if (thisTypeForError.Value != null)
                {
                    diagnostic = NewDiagnosticForNode(errorNode, Diagnostics.The_this_context_of_type_0_is_not_assignable_to_method_s_this_of_type_1, TypeToString(t), TypeToString(thisTypeForError.Value));
                }
                addDiagnostic(NewDiagnosticChainForNode(diagnostic, errorNode, diagnosticMessage, args));
            }
            return null;
        }
        cachedTypes[key] = t;
        return t;
    }

    internal bool isAwaitedTypeInstantiation(Type t)
    {
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            var awaitedSymbol = getGlobalAwaitedSymbolOrNil();
            return awaitedSymbol != null && t.alias != null && t.alias.symbol == awaitedSymbol && len(t.alias.typeArguments) == 1;
        }
        return false;
    }

    internal bool isAwaitedTypeNeeded(Type t)
    {
        // If this is already an `Awaited<T>`, we shouldn't wrap it. This helps to avoid `Awaited<Awaited<T>>` in higher-order.
        if (IsTypeAny(t) || isAwaitedTypeInstantiation(t))
        {
            return false;
        }
        // We only need `Awaited<T>` if `T` contains possibly non-primitive types.
        if (isGenericObjectType(t))
        {
            var baseConstraint = getBaseConstraintOfType(t);
            // We only need `Awaited<T>` if `T` is a type variable that has no base constraint, or the base constraint of `T` is `any`, `unknown`, `{}`, `object`,
            // or is promise-like.
            if (baseConstraint != null)
            {
                return (baseConstraint.flags & TypeFlags.AnyOrUnknown) != 0 || isEmptyObjectType(baseConstraint) || someType(baseConstraint, isThenableType);
            }
            return maybeTypeOfKind(t, TypeFlags.TypeVariable);
        }
        return false;
    }

    internal Type createAwaitedTypeIfNeeded(Type t)
    {
        // We wrap type `T` in `Awaited<T>` based on the following conditions:
        // - `T` is not already an `Awaited<U>`, and
        // - `T` is generic, and
        // - One of the following applies:
        //   - `T` has no base constraint, or
        //   - The base constraint of `T` is `any`, `unknown`, `object`, or `{}`, or
        //   - The base constraint of `T` is an object type with a callable `then` method.
        if (isAwaitedTypeNeeded(t))
        {
            var awaitedType = tryCreateAwaitedType(t);
            if (awaitedType != null)
            {
                return awaitedType;
            }
        }
        return t;
    }

    internal Type tryCreateAwaitedType(Type t)
    {
        // Nothing to do if `Awaited<T>` doesn't exist
        var awaitedSymbol = getGlobalAwaitedSymbol();
        if (awaitedSymbol != null)
        {
            // Unwrap unions that may contain `Awaited<T>`, otherwise its possible to manufacture an `Awaited<Awaited<T> | U>` where
            // an `Awaited<T | U>` would suffice.
            return getTypeAliasInstantiation(awaitedSymbol, [unwrapAwaitedType(t)], null);
        }
        return null;
    }

    // For a generic `Awaited<T>`, gets `T`.
    internal Type unwrapAwaitedType(Type t)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return mapType(t, unwrapAwaitedType);
        }
        if (isAwaitedTypeInstantiation(t))
        {
            return t.alias.typeArguments[0];
        }
        return t;
    }

    internal bool isThenableType(Type t)
    {
        if (allTypesAssignableToKind(getBaseConstraintOrType(t), TypeFlags.Primitive | TypeFlags.Never))
        {
            // primitive types cannot be considered "thenable" since they are not objects.
            return false;
        }
        var thenFunction = getTypeOfPropertyOfType(t, "then");
        return thenFunction != null && len(getSignaturesOfType(getTypeWithFacts(thenFunction, TypeFacts.NEUndefinedOrNull), SignatureKind.Call)) != 0;
    }

    internal Type getAwaitedTypeOfPromise(Type t) => getAwaitedTypeOfPromiseEx(t, null, null);

    internal Type getAwaitedTypeOfPromiseEx(Type t, Node errorNode, Message diagnosticMessage, params ReadOnlySpan<object> args)
    {
        var promisedType = getPromisedTypeOfPromiseEx(t, errorNode, null);
        if (promisedType != null)
        {
            return getAwaitedTypeEx(promisedType, errorNode, diagnosticMessage, args);
        }
        return null;
    }

    // Check if a parameter or catch variable (or their bindings elements) is assigned anywhere
    internal bool isSomeSymbolAssigned(Node rootDeclaration) => isSomeSymbolAssignedWorker(rootDeclaration.Name());

    internal bool isSomeSymbolAssignedWorker(Node node)
    {
        if (node.Kind == Kind.Identifier)
        {
            return isSymbolAssigned(getSymbolOfDeclaration(node.Parent));
        }
        return CoreUtil.Some(node.Elements(), e => e.Name() != null && isSomeSymbolAssignedWorker(e.Name()));
    }

    internal Type getTargetType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Reference) != 0)
        {
            return t.AsTypeReference().target;
        }
        return t;
    }

    internal Type getNarrowableTypeForReference(Type t, Node reference, CheckMode checkMode)
    {
        if (isNoInferType(t))
        {
            t = t.AsSubstitutionType().baseType;
        }
        // When the type of a reference is or contains an instantiable type with a union type constraint, and
        // when the reference is in a constraint position (where it is known we'll obtain the apparent type) or
        // has a contextual type containing no top-level instantiables (meaning constraints will determine
        // assignability), we substitute constraints for all instantiables in the type of the reference to give
        // control flow analysis an opportunity to narrow it further. For example, for a reference of a type
        // parameter type 'T extends string | undefined' with a contextual type 'string', we substitute
        // 'string | undefined' to give control flow analysis the opportunity to narrow to type 'string'.
        // (c, t) => c.m(t) with state instead of instance method groups, which allocate a delegate per call.
        var substituteConstraints = (checkMode & CheckMode.Inferential) == 0 && someType(t, this, static (c, t) => c.isGenericTypeWithUnionConstraint(t)) && (isConstraintPosition(t, reference) || hasContextualTypeWithNoGenericTypes(reference, checkMode));
        if (substituteConstraints)
        {
            return mapType(t, this, static (c, t) => c.getBaseConstraintOrType(t));
        }
        return t;
    }

    internal bool isConstraintPosition(Type t, Node node)
    {
        var parent = node.Parent;
        // In an element access obj[x], we consider obj to be in a constraint position, except when obj is of
        // a generic type without a nullable constraint and x is a generic type. This is because when both obj
        // and x are of generic types T and K, we want the resulting type to be T[K].
        return AstUtil.IsPropertyAccessExpression(parent) || AstUtil.IsQualifiedName(parent) ||
            (AstUtil.IsCallExpression(parent) || AstUtil.IsNewExpression(parent)) && parent.Expression() == node ||
            AstUtil.IsElementAccessExpression(parent) && parent.Expression() == node && !(someType(t, this, static (c, t) => c.isGenericTypeWithoutNullableConstraint(t)) && isGenericIndexType(getTypeOfExpression(parent.AsElementAccessExpression().ArgumentExpression)));
    }

    internal bool isGenericTypeWithUnionConstraint(Type t)
    {
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Some(t.AsIntersectionType().types, this, static (c, t) => c.isGenericTypeWithUnionConstraint(t));
        }
        return (t.flags & TypeFlags.Instantiable) != 0 && (getBaseConstraintOrType(t).flags & (TypeFlags.Nullable | TypeFlags.Union)) != 0;
    }

    internal bool isGenericTypeWithoutNullableConstraint(Type t)
    {
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Some(t.AsIntersectionType().types, this, static (c, t) => c.isGenericTypeWithoutNullableConstraint(t));
        }
        return (t.flags & TypeFlags.Instantiable) != 0 && !maybeTypeOfKind(getBaseConstraintOrType(t), TypeFlags.Nullable);
    }

    internal bool hasContextualTypeWithNoGenericTypes(Node node, CheckMode checkMode)
    {
        // Computing the contextual type for a child of a JSX element involves resolving the type of the
        // element's tag name, so we exclude that here to avoid circularities.
        // If check mode has `CheckMode.RestBindingElement`, we skip binding pattern contextual types,
        // as we want the type of a rest element to be generic when possible.
        if ((AstUtil.IsIdentifier(node) || AstUtil.IsPropertyAccessExpression(node) || AstUtil.IsElementAccessExpression(node)) &&
            !((AstUtil.IsJsxOpeningElement(node.Parent) || AstUtil.IsJsxSelfClosingElement(node.Parent)) && node.Parent.TagName() == node))
        {
            var contextualType = getContextualType(node, CoreUtil.IfElse((checkMode & CheckMode.RestBindingElement) != 0, ContextFlags.SkipBindingPatterns, ContextFlags.None));
            if (contextualType != null)
            {
                return !isGenericType(contextualType);
            }
        }
        return false;
    }

    internal Type getNonUndefinedType(Type t)
    {
        var typeOrConstraint = t;
        if (someType(t, this, static (c, t) => c.isGenericTypeWithUndefinedConstraint(t)))
        {
            typeOrConstraint = mapType(t, this, static (c, t) =>
            {
                if ((t.flags & TypeFlags.Instantiable) != 0)
                {
                    return c.getBaseConstraintOrType(t);
                }
                return t;
            });
        }
        return getTypeWithFacts(typeOrConstraint, TypeFacts.NEUndefined);
    }

    internal bool isGenericTypeWithUndefinedConstraint(Type t)
    {
        if ((t.flags & TypeFlags.Instantiable) != 0)
        {
            var constraint = getBaseConstraintOfType(t);
            if (constraint != null)
            {
                return maybeTypeOfKind(constraint, TypeFlags.Undefined);
            }
        }
        return false;
    }

    internal Type getActualTypeVariable(Type t)
    {
        if ((t.flags & TypeFlags.Substitution) != 0)
        {
            return getActualTypeVariable(t.AsSubstitutionType().baseType);
        }
        if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            var objectType = getActualTypeVariable(t.AsIndexedAccessType().objectType);
            var indexType = getActualTypeVariable(t.AsIndexedAccessType().indexType);
            if (objectType != t.AsIndexedAccessType().objectType || indexType != t.AsIndexedAccessType().indexType)
            {
                if ((objectType.flags & TypeFlags.TypeVariable) == 0)
                {
                    unsettledTypes++; // can be the type of a property; for T[K] it is the one type for T and K
                }
                return getIndexedAccessType(objectType, indexType);
            }
        }
        return getNonDistributedTypeParameter(t);
    }

    public Symbol GetSymbolAtLocation(Node node)
    {
        // !!!
        // const node = getParseTreeNode(nodeIn);

        // set ignoreErrors: true because any lookups invoked by the API shouldn't cause any new errors
        return getSymbolAtLocation(AstUtil.GetReparsedNodeForNode(node), true /*ignoreErrors*/);
    }

    // Returns the symbol associated with a given AST node. Do *not* use this function in the checker itself! It should
    // be used only by the language service and external tools. The semantics of the function are deliberately "fuzzy"
    // and aim to just return *some* symbol for the node. To obtain the symbol associated with a node for type checking
    // purposes, use appropriate function for the context, e.g. `getResolvedSymbol` for an expression identifier,
    // `getSymbolOfDeclaration` for a declaration, etc.
    internal Symbol getSymbolAtLocation(Node node, bool ignoreErrors)
    {
        if (AstUtil.IsSourceFile(node))
        {
            if (AstUtil.IsExternalOrCommonJSModule(node.AsSourceFile()))
            {
                return getMergedSymbol(node.Symbol());
            }
            return null;
        }
        var parent = node.Parent;
        var grandParent = parent.Parent;

        if ((node.Flags & NodeFlags.InWithStatement) != 0)
        {
            // We cannot answer semantic questions within a with block, do not proceed any further
            return null;
        }

        if (AstUtil.IsDeclarationNameOrImportPropertyName(node))
        {
            // This is a declaration, call getSymbolOfNode
            var parentSymbol = getSymbolOfDeclaration(parent);
            if (AstUtil.IsImportOrExportSpecifier(parent) && parent.PropertyName() == node)
            {
                return getImmediateAliasedSymbol(parentSymbol);
            }
            return parentSymbol;
        }
        else if (AstUtil.IsLiteralComputedPropertyDeclarationName(node))
        {
            return getSymbolOfDeclaration(grandParent);
        }

        if (AstUtil.IsIdentifier(node))
        {
            if (isInRightSideOfImportOrExportAssignment(node))
            {
                return getSymbolOfNameOrPropertyAccessExpression(node);
            }
            else if (AstUtil.IsBindingElement(parent) && AstUtil.IsObjectBindingPattern(grandParent) && node == parent.PropertyName())
            {
                var typeOfPattern = getTypeOfNode(grandParent);
                var propertyDeclaration = getPropertyOfType(typeOfPattern, node.Text());
                if (propertyDeclaration != null)
                {
                    return propertyDeclaration;
                }
            }
            else if (AstUtil.IsMetaProperty(parent) && parent.Name() == node)
            {
                var metaProp = parent.AsMetaProperty();
                if (metaProp.KeywordToken == Kind.NewKeyword && node.Text() == "target")
                {
                    // `target` in `new.target`
                    return checkNewTargetMetaProperty(parent).symbol;
                }
                // The `meta` in `import.meta` could be given `getTypeOfNode(parent).symbol` (the `ImportMeta` interface symbol), but
                // we have a fake expression type made for other reasons already, whose transient `meta`
                // member should more exactly be the kind of (declarationless) symbol we want.
                // (See #44364 and #45031 for relevant implementation PRs)
                if (metaProp.KeywordToken == Kind.ImportKeyword && node.Text() == "meta")
                {
                    return getGlobalImportMetaExpressionType().AsObjectType().getMember("meta");
                }
                // no other meta properties are valid syntax, thus no others should have symbols
                return null;
            }
            else if (AstUtil.IsJSDocParameterTag(parent) && parent.Name() == node)
            {
                var fn = AstUtil.GetNodeAtPosition(AstUtil.GetSourceFileOfNode(node), node.Pos(), false);
                if (fn != null && AstUtil.IsFunctionLike(fn))
                {
                    foreach (var param in fn.Parameters())
                    {
                        if (AstUtil.IsIdentifier(param.Name()) && param.Name().Text() == node.Text())
                        {
                            return getSymbolOfNode(param);
                        }
                    }
                }
            }
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.PropertyAccessExpression:
            case Kind.QualifiedName:
                if (!AstUtil.IsThisInTypeQuery(node))
                {
                    return getSymbolOfNameOrPropertyAccessExpression(node);
                }
                goto case Kind.ThisKeyword;
            case Kind.ThisKeyword:
            {
                var container = getThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
                if (AstUtil.IsFunctionLike(container))
                {
                    var sig = getSignatureFromDeclaration(container);
                    if (sig.ThisParameter() != null)
                    {
                        return sig.ThisParameter();
                    }
                }
                if (AstUtil.IsInExpressionContext(node))
                {
                    return checkExpression(node).symbol;
                }
                goto case Kind.ThisType;
            }
            case Kind.ThisType:
                return getTypeFromThisTypeNode(node).symbol;
            case Kind.SuperKeyword:
                return checkExpression(node).symbol;
            case Kind.ConstructorKeyword:
            {
                // constructor keyword for an overload, should take us to the definition if it exist
                var constructorDeclaration = parent;
                if (constructorDeclaration != null && constructorDeclaration.Kind == Kind.Constructor)
                {
                    return constructorDeclaration.Parent.Symbol();
                }
                return null;
            }
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
                // 1). import x = require("./mo/*gotToDefinitionHere*/d")
                // 2). External module name in an import declaration
                // 3). Require in Javascript
                // 4). type A = import("./f/*gotToDefinitionHere*/oo")
                if ((AstUtil.IsExternalModuleImportEqualsDeclaration(grandParent) && AstUtil.GetExternalModuleImportEqualsDeclarationExpression(grandParent) == node) ||
                    ((parent.Kind == Kind.ImportDeclaration || parent.Kind == Kind.JSImportDeclaration || parent.Kind == Kind.ExportDeclaration) && AstUtil.GetExternalModuleName(parent) == node) ||
                    AstUtil.IsVariableDeclarationInitializedToRequire(grandParent) || AstUtil.IsImportCall(parent) ||
                    (AstUtil.IsLiteralTypeNode(parent) && AstUtil.IsLiteralImportTypeNode(grandParent) && grandParent.AsImportTypeNode().Argument == parent))
                {
                    return resolveExternalModuleName(node, node, ignoreErrors, getImportAttributesTypeForModuleSpecifier(node));
                }
                if (AstUtil.IsCallExpression(parent) && AstUtil.IsBindableObjectDefinePropertyCall(parent) && parent.Arguments()[1] == node)
                {
                    return getSymbolOfDeclaration(parent);
                }
                goto case Kind.NumericLiteral;
            case Kind.NumericLiteral:
            {
                // index access
                Type objectType = null;
                if (AstUtil.IsElementAccessExpression(parent))
                {
                    if (parent.AsElementAccessExpression().ArgumentExpression == node)
                    {
                        objectType = getTypeOfExpression(parent.Expression());
                    }
                }
                else if (AstUtil.IsLiteralTypeNode(parent) && AstUtil.IsIndexedAccessTypeNode(grandParent))
                {
                    objectType = getTypeFromTypeNode(grandParent.AsIndexedAccessTypeNode().ObjectType);
                }

                if (objectType != null)
                {
                    return getPropertyOfType(objectType, node.Text());
                }
                return null;
            }
            case Kind.DefaultKeyword:
            case Kind.FunctionKeyword:
            case Kind.EqualsGreaterThanToken:
            case Kind.ClassKeyword:
                return getSymbolOfNode(node.Parent);
            case Kind.ImportType:
                if (AstUtil.IsLiteralImportTypeNode(node))
                {
                    return getSymbolAtLocation(node.AsImportTypeNode().Argument.AsLiteralTypeNode().Literal, ignoreErrors);
                }
                return null;
            case Kind.ExportKeyword:
                if (AstUtil.IsExportAssignment(parent))
                {
                    if (parent.Symbol() == null)
                    {
                        throw new InvalidOperationException("Symbol should be defined");
                    }
                    return parent.Symbol();
                }
                return null;
            case Kind.ImportKeyword:
                if (AstUtil.IsImportPhaseMetaProperty(node.Parent))
                {
                    return null;
                }
                goto case Kind.NewKeyword;
            case Kind.NewKeyword:
                if (AstUtil.IsMetaProperty(parent))
                {
                    return checkMetaPropertyKeyword(parent).symbol;
                }
                return null;
            case Kind.InstanceOfKeyword:
                if (AstUtil.IsBinaryExpression(parent))
                {
                    var t = getTypeOfExpression(parent.AsBinaryExpression().Right);
                    var hasInstanceMethodType = getSymbolHasInstanceMethodOfObjectType(t);
                    if (hasInstanceMethodType != null && hasInstanceMethodType.symbol != null)
                    {
                        return hasInstanceMethodType.symbol;
                    }
                    return t.symbol;
                }
                return null;
            case Kind.MetaProperty:
                return checkExpression(node).symbol;
            case Kind.JsxNamespacedName:
                if (AstUtil.IsJsxTagName(node) && isJsxIntrinsicTagName(node))
                {
                    var symbol = getIntrinsicTagSymbol(node.Parent);
                    if (symbol == unknownSymbol)
                    {
                        return null;
                    }
                    return symbol;
                }
                return null;
            default:
                return null;
        }
    }

    internal Node[] getIndexSignaturesAtLocation(Node node)
    {
        Node[] signatures = null;
        if (AstUtil.IsIdentifier(node) && AstUtil.IsPropertyAccessExpression(node.Parent) && node.Parent.Name() == node)
        {
            var keyType = getLiteralTypeFromPropertyName(node);
            var objectType = getTypeOfExpression(node.Parent.Expression());
            foreach (var t in objectType.Distributed() ?? [])
            {
                foreach (var info in getApplicableIndexInfos(t, keyType) ?? [])
                {
                    if (info.declaration != null)
                    {
                        signatures = CoreUtil.AppendIfUnique(signatures, info.declaration);
                    }
                }
            }
        }
        return signatures;
    }

    internal Symbol getSymbolOfNameOrPropertyAccessExpression(Node name)
    {
        if (AstUtil.IsDeclarationName(name))
        {
            return getSymbolOfNode(name.Parent);
        }
        if (name.Parent.Kind == Kind.ExportAssignment && AstUtil.IsEntityNameExpression(name))
        {
            // Even an entity name expression that doesn't resolve as an entityname may still typecheck as a property access expression
            var success = resolveEntityName(
                name,
                /*all meanings*/ SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias,
                true /*ignoreErrors*/, false /*dontResolveAlias*/, null /*location*/);
            if (success != null && success != unknownSymbol)
            {
                return success;
            }
        }
        else if (AstUtil.IsEntityName(name) && isInRightSideOfImportOrExportAssignment(name))
        {
            // Since we already checked for ExportAssignment, this really could only be an Import
            var importEqualsDeclaration = AstUtil.FindAncestorKind(name, Kind.ImportEqualsDeclaration);
            if (importEqualsDeclaration == null)
            {
                throw new InvalidOperationException("ImportEqualsDeclaration should be defined");
            }
            return getSymbolOfPartOfRightHandSideOfImportEquals(name);
        }

        if (AstUtil.IsEntityName(name))
        {
            var possibleImportNode = isImportTypeQualifierPart(name);
            if (possibleImportNode != null)
            {
                getTypeFromTypeNode(possibleImportNode);
                var sym = getResolvedSymbolOrNil(name);
                return CoreUtil.IfElse(sym == unknownSymbol, null, sym);
            }
        }

        while (AstUtil.IsRightSideOfQualifiedNameOrPropertyAccess(name))
        {
            name = name.Parent;
        }

        if (isInNameOfExpressionWithTypeArgumentsOrHeritageTypeReference(name))
        {
            SymbolFlags meaning;
            if (name.Parent.Kind == Kind.ExpressionWithTypeArguments || name.Parent.Kind == Kind.TypeReference)
            {
                // A heritage element name may appear in type space, value space, or both;
                // ensure the meaning matches its context.
                meaning = CoreUtil.IfElse(AstUtil.IsPartOfTypeNode(name), SymbolFlags.Type, SymbolFlags.Value);

                // In a class 'extends' clause we are also looking for a value.
                if (AstUtil.IsExpressionWithTypeArgumentsInClassExtendsClause(name.Parent))
                {
                    meaning = meaning | SymbolFlags.Value;
                }
            }
            else
            {
                meaning = SymbolFlags.Namespace;
            }

            meaning = meaning | SymbolFlags.Alias;
            Symbol entityNameSymbol = null;
            if (AstUtil.IsEntityNameExpression(name))
            {
                entityNameSymbol = resolveEntityName(name, meaning, true /*ignoreErrors*/, false /*dontResolveAlias*/, null /*location*/);
            }
            if (entityNameSymbol != null)
            {
                return entityNameSymbol;
            }
        }

        if (AstUtil.IsExpressionNode(name))
        {
            if (AstUtil.NodeIsMissing(name))
            {
                // Missing entity name.
                return null;
            }
            var isJSDoc = AstUtil.IsJSDocNameReferenceContext(name);
            if (AstUtil.IsIdentifier(name))
            {
                if (AstUtil.IsJsxTagName(name) && isJsxIntrinsicTagName(name))
                {
                    var symbol = getIntrinsicTagSymbol(name.Parent);
                    return CoreUtil.IfElse(symbol == unknownSymbol, null, symbol);
                }
                var meaning = CoreUtil.IfElse(isJSDoc, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace, SymbolFlags.Value);
                Node location = null;
                if (isJSDoc)
                {
                    location = AstUtil.GetHostSignatureFromJSDoc(name);
                }
                var result = resolveEntityName(name, meaning, true /*ignoreErrors*/, true /*dontResolveAlias*/, location);
                if (result == null && isJSDoc)
                {
                    var container = AstUtil.FindAncestor(name, AstUtil.IsClassOrInterfaceLike);
                    if (container != null)
                    {
                        var symbol = getSymbolOfDeclaration(container);
                        // Handle unqualified references to class static members and class or interface instance members
                        result = getMergedSymbol(getSymbol(getExportsOfSymbol(symbol), name.Text(), meaning));
                        if (result == null)
                        {
                            result = getPropertyOfType(getDeclaredTypeOfSymbol(symbol), name.Text());
                        }
                    }
                }
                return result;
            }
            else if (AstUtil.IsPrivateIdentifier(name))
            {
                return getSymbolForPrivateIdentifierExpression(name);
            }
            else if (AstUtil.IsPropertyAccessExpression(name) || AstUtil.IsQualifiedName(name))
            {
                ref var links = ref symbolNodeLinks.Get(name);
                if (links.resolvedSymbol != null)
                {
                    return links.resolvedSymbol;
                }
                if (AstUtil.IsPropertyAccessExpression(name))
                {
                    checkPropertyAccessExpression(name, CheckMode.Normal, false /*writeOnly*/);
                    if (links.resolvedSymbol == null && !AstUtil.IsPrivateIdentifier(name.Name()))
                    {
                        links.resolvedSymbol = getApplicableIndexSymbol(
                            checkExpressionCached(name.Expression()),
                            getLiteralTypeFromPropertyName(name.Name()));
                    }
                }
                else
                {
                    checkQualifiedName(name, CheckMode.Normal);
                }
                if (links.resolvedSymbol == null && isJSDoc && AstUtil.IsQualifiedName(name))
                {
                    return resolveJSDocMemberName(name);
                }
                return links.resolvedSymbol;
            }
        }
        else if (AstUtil.IsEntityName(name) && isTypeReferenceIdentifier(name))
        {
            var meaning = CoreUtil.IfElse(name.Parent.Kind == Kind.TypeReference, SymbolFlags.Type, SymbolFlags.Namespace);
            var symbol = resolveEntityName(name, meaning, true /*ignoreErrors*/, true /*dontResolveAlias*/, null /*location*/);
            if (symbol != null && symbol != unknownSymbol)
            {
                return symbol;
            }
            if (AstUtil.IsNameOfHeritageClauseTypeReference(name))
            {
                return null;
            }
            return getUnresolvedSymbolForEntityName(name);
        }

        if (name.Parent.Kind == Kind.TypePredicate)
        {
            return resolveEntityName(
                name,
                SymbolFlags.FunctionScopedVariable, /*meaning*/
                true, /*ignoreErrors*/
                false, /*dontResolveAlias*/
                null /*location*/);
        }
        return null;
    }

    internal bool isThisPropertyAndThisTyped(Node node)
    {
        if (node.Expression().Kind == Kind.ThisKeyword)
        {
            var container = getThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
            if (AstUtil.IsFunctionLike(container))
            {
                var containingLiteral = getContainingObjectLiteral(container);
                if (containingLiteral != null)
                {
                    var contextualType = getApparentTypeOfContextualType(containingLiteral, ContextFlags.None);
                    var t = getThisTypeOfObjectLiteralFromContextualType(containingLiteral, contextualType);
                    return t != null && !IsTypeAny(t);
                }
            }
        }
        return false;
    }

    internal Type getTypeOfNode(Node node)
    {
        if (AstUtil.IsSourceFile(node) && !AstUtil.IsExternalOrCommonJSModule(node.AsSourceFile()))
        {
            return errorType;
        }

        if ((node.Flags & NodeFlags.InWithStatement) != 0)
        {
            // We cannot answer semantic questions within a with block, do not proceed any further
            return errorType;
        }

        var (classDecl, isImplements) = AstUtil.TryGetClassImplementingOrExtendingHeritageClauseElement(node);
        Type classType = null;
        if (classDecl != null)
        {
            classType = getDeclaredTypeOfClassOrInterface(getSymbolOfDeclaration(classDecl));
        }

        if (AstUtil.IsPartOfTypeNode(node))
        {
            var typeFromTypeNode = getTypeFromTypeNode(node);
            if (classType != null)
            {
                return getTypeWithThisArgument(
                    typeFromTypeNode,
                    classType.AsInterfaceType().thisType,
                    false /*needApparentType*/);
            }

            return typeFromTypeNode;
        }

        if (AstUtil.IsExpressionNode(node))
        {
            return getRegularTypeOfExpression(node);
        }

        if (classType != null && !isImplements)
        {
            // A SyntaxKind.ExpressionWithTypeArguments is considered a type node, except when it occurs in the
            // extends clause of a class. We handle that case here.
            var baseType = CoreUtil.FirstOrNil(getBaseTypes(classType));
            if (baseType != null)
            {
                return getTypeWithThisArgument(baseType, classType.AsInterfaceType().thisType, false /*needApparentType*/);
            }
            return errorType;
        }

        if (AstUtil.IsTypeDeclaration(node))
        {
            // In this case, we call getSymbolOfDeclaration instead of getSymbolAtLocation because it is a declaration
            var symbol = getSymbolOfDeclaration(node);
            return getDeclaredTypeOfSymbol(symbol);
        }

        if (AstUtil.IsTypeDeclarationName(node))
        {
            var symbol = getSymbolAtLocation(node, false /*ignoreErrors*/);
            if (symbol != null)
            {
                return getDeclaredTypeOfSymbol(symbol);
            }
            return errorType;
        }

        if (AstUtil.IsBindingElement(node))
        {
            var t = getTypeForVariableLikeDeclaration(node, true /*includeOptionality*/, CheckMode.Normal);
            if (t != null)
            {
                return t;
            }
            return errorType;
        }

        if (AstUtil.IsDeclaration(node))
        {
            // In this case, we call getSymbolOfDeclaration instead of getSymbolLAtocation because it is a declaration
            var symbol = getSymbolOfDeclaration(node);
            if (symbol != null)
            {
                return getTypeOfSymbol(symbol);
            }
            return errorType;
        }

        if (AstUtil.IsDeclarationNameOrImportPropertyName(node))
        {
            var symbol = getSymbolAtLocation(node, false /*ignoreErrors*/);
            if (symbol != null)
            {
                return getTypeOfSymbol(symbol);
            }
            return errorType;
        }

        if (AstUtil.IsBindingPattern(node))
        {
            var t = getTypeForVariableLikeDeclaration(node.Parent, true /*includeOptionality*/, CheckMode.Normal);
            if (t != null)
            {
                return t;
            }
            return errorType;
        }

        if (isInRightSideOfImportOrExportAssignment(node))
        {
            var symbol = getSymbolAtLocation(node, false /*ignoreErrors*/);
            if (symbol != null)
            {
                var declaredType = getDeclaredTypeOfSymbol(symbol);
                if (!isErrorType(declaredType))
                {
                    return declaredType;
                }
                return getTypeOfSymbol(symbol);
            }
        }

        if (AstUtil.IsMetaProperty(node.Parent) && node.Parent.AsMetaProperty().KeywordToken == node.Kind)
        {
            return checkMetaPropertyKeyword(node.Parent);
        }

        if (AstUtil.IsImportAttributes(node))
        {
            return checkImportAttributesExpression(node);
        }

        return errorType;
    }

    internal Type getThisTypeOfObjectLiteralFromContextualType(Node containingLiteral, Type contextualType)
    {
        var literal = containingLiteral;
        var t = contextualType;
        while (t != null)
        {
            var thisType = getThisTypeFromContextualType(t);
            if (thisType != null)
            {
                return thisType;
            }
            if (literal.Parent.Kind != Kind.PropertyAssignment)
            {
                break;
            }
            literal = literal.Parent.Parent;
            t = getApparentTypeOfContextualType(literal, ContextFlags.None);
        }
        return null;
    }

    internal Type getThisTypeFromContextualType(Type t) =>
        mapType(t, this, static (c, t) =>
        {
            if ((t.flags & TypeFlags.Intersection) != 0)
            {
                foreach (var u in t.AsIntersectionType().types)
                {
                    var typeArg = c.getThisTypeArgument(u);
                    if (typeArg != null)
                    {
                        return typeArg;
                    }
                }
                return null;
            }
            else
            {
                return c.getThisTypeArgument(t);
            }
        });

    internal Type getThisTypeArgument(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Reference) != 0 && t.AsTypeReference().target == globalThisType)
        {
            return getTypeArguments(t)[0];
        }
        return null;
    }

    internal IndexInfo[] getApplicableIndexInfos(Type t, Type keyType) =>
        CoreUtil.Filter(getIndexInfosOfType(t), (c: this, keyType), static (st, info) => st.c.isApplicableIndexType(st.keyType, info.keyType));

    internal Symbol getApplicableIndexSymbol(Type t, Type keyType)
    {
        var info = getApplicableIndexInfo(t, keyType);
        if (info != null && info != anyBaseTypeIndexInfo)
        {
            if (info.indexSymbol == null)
            {
                List<Node> declarations = null;
                if (info.declaration != null)
                {
                    declarations = [info.declaration];
                }
                else
                {
                    foreach (var i in getIndexInfosOfType(t) ?? [])
                    {
                        if (i.declaration != null && isApplicableIndexType(keyType, i.keyType))
                        {
                            (declarations ??= new()).Add(i.declaration);
                        }
                    }
                }
                if (len(declarations) != 0)
                {
                    var symbol = newSymbol(SymbolFlags.Property, AstUtil.InternalSymbolNameIndex);
                    symbol.SetCheckFlags(symbol.CheckFlags() | CheckFlags.IndexSymbol);
                    symbol.SetDeclarations(declarations.ToArray());
                    symbol.SetValueDeclaration(declarations[0]);
                    symbol.SetParent(t.symbol);
                    ref var links = ref valueSymbolLinks.Get(symbol);
                    links.resolvedType = info.valueType;
                    info.indexSymbol = symbol;
                }
            }
            return info.indexSymbol;
        }
        return null;
    }

    internal Type getRegularTypeOfExpression(Node expr)
    {
        if (AstUtil.IsRightSideOfQualifiedNameOrPropertyAccess(expr))
        {
            expr = expr.Parent;
        }
        return getRegularTypeOfLiteralType(getTypeOfExpression(expr));
    }

    internal bool containsArgumentsReference(Node node)
    {
        if (node.Body() == null)
        {
            return false;
        }

        if (cachedArgumentsReferenced.TryGetValue(node, out var cachedContainsArguments))
        {
            return cachedContainsArguments;
        }

        bool visit(Node node)
        {
            if (node == null)
            {
                return false;
            }
            switch (node.Kind)
            {
                case Kind.Identifier:
                    return node.Text() == argumentsSymbol.Name() && IsArgumentsSymbol(getResolvedSymbol(node));
                case Kind.PropertyDeclaration:
                case Kind.MethodDeclaration:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                    if (AstUtil.IsComputedPropertyName(node.Name()))
                    {
                        return visit(node.Name());
                    }
                    break;
                case Kind.PropertyAccessExpression:
                case Kind.ElementAccessExpression:
                    return visit(node.Expression());
                case Kind.PropertyAssignment:
                    return visit(node.Initializer());
            }
            if (nodeStartsNewLexicalEnvironment(node) || AstUtil.IsPartOfTypeNode(node))
            {
                return false;
            }
            return node.ForEachChild(visit);
        }

        var containsArguments = visit(node.Body());
        cachedArgumentsReferenced[node] = containsArguments;
        return containsArguments;
    }

    public Type GetTypeAtLocation(Node node) => getTypeOfNode(AstUtil.GetReparsedNodeForNode(node));

    public EmitResolver NewEmitResolver(EmitContext emitContext) => newEmitResolver(this, emitContext);

    public Symbol GetAliasedSymbol(Symbol symbol) => resolveAlias(symbol);
}

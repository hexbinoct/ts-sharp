// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 7563-9968: quick expression types, non-null
// checks, checkExpression and its dispatch, super, template and array literals, element access, import calls, call
// and new expressions, signature resolution, overload resolution, applicability, type argument inference for calls,
// overload failure candidates and call resolution diagnostics).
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
using TsSharp.EventTracing;
using TsSharp.JsNum;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    // Returns the type of an expression. Unlike checkExpression, this function is simply concerned
    // with computing the type and may not fully check all contained sub-expressions for errors.
    internal Type getQuickTypeOfExpression(Node node)
    {
        var expr = AstUtil.SkipParentheses(node);
        if (AstUtil.IsAwaitExpression(expr))
        {
            var t = getQuickTypeOfExpression(expr.Expression());
            if (t != null)
            {
                return getAwaitedType(t);
            }
            return null;
        }
        // Optimize for the common case of a call to a function with a single non-generic call
        // signature where we can just fetch the return type without checking the arguments.
        if (AstUtil.IsCallExpression(expr) && expr.Expression().Kind != Kind.SuperKeyword && !AstUtil.IsRequireCall(expr, true /*requireStringLiteralLikeArgument*/) && !isSymbolOrSymbolForCall(expr) && !AstUtil.IsImportCall(expr))
        {
            if (isCallChain(expr))
            {
                return getReturnTypeOfSingleNonGenericSignatureOfCallChain(expr);
            }
            return getReturnTypeOfSingleNonGenericSignature(checkNonNullExpression(expr.Expression()), SignatureKind.Call);
        }
        if (AstUtil.IsNewExpression(expr))
        {
            return getReturnTypeOfSingleNonGenericSignature(checkNonNullExpression(expr.Expression()), SignatureKind.Construct);
        }
        if (AstUtil.IsAssertionExpression(expr) && !AstUtil.IsConstTypeReference(expr.Type()))
        {
            return getTypeFromTypeNode(expr.Type());
        }
        if (AstUtil.IsLiteralExpression(node) || AstUtil.IsBooleanLiteral(node))
        {
            return checkExpression(node);
        }
        return null;
    }

    internal Type getReturnTypeOfSingleNonGenericSignature(Type funcType, SignatureKind kind)
    {
        var signature = getSingleSignature(funcType, kind, true /*allowMembers*/);
        if (signature != null && len(signature.TypeParameters()) == 0)
        {
            return getReturnTypeOfSignature(signature);
        }
        return null;
    }

    internal Type getReturnTypeOfSingleNonGenericSignatureOfCallChain(Node expr)
    {
        var funcType = checkExpression(expr.Expression());
        var nonOptionalType = getOptionalExpressionType(funcType, expr.Expression());
        var returnType = getReturnTypeOfSingleNonGenericSignature(funcType, SignatureKind.Call);
        if (returnType != null)
        {
            return propagateOptionalTypeMarker(returnType, expr, nonOptionalType != funcType);
        }
        return null;
    }

    internal Type checkNonNullExpression(Node node) => checkNonNullType(checkExpression(node), node);

    internal Type checkNonNullType(Type t, Node node) =>
        checkNonNullTypeWithReporter(t, node, static (c, node, facts) => c.reportObjectPossiblyNullOrUndefinedError(node, facts));

    internal Type checkNonNullTypeWithReporter(Type t, Node node, Action<Checker, Node, TypeFacts> reportError)
    {
        if (strictNullChecks && (t.flags & TypeFlags.Unknown) != 0)
        {
            if (AstUtil.IsEntityNameExpression(node))
            {
                var nodeText = entityNameToString(node);
                if (len(nodeText) < 100) // UTF16: Go compares the UTF-8 length; only the cutoff for long names differs
                {
                    error(node, Diagnostics.X_0_is_of_type_unknown, nodeText);
                    return errorType;
                }
            }
            error(node, Diagnostics.Object_is_of_type_unknown);
            return errorType;
        }
        var facts = getTypeFacts(t, TypeFacts.IsUndefinedOrNull);
        if ((facts & TypeFacts.IsUndefinedOrNull) != 0)
        {
            reportError(this, node, facts);
            var nonNullable = GetNonNullableType(t);
            if ((nonNullable.flags & (TypeFlags.Nullable | TypeFlags.Never)) != 0)
            {
                return errorType;
            }
            return nonNullable;
        }
        return t;
    }

    internal Type checkNonNullNonVoidType(Type t, Node node)
    {
        var nonNullType = checkNonNullType(t, node);
        if ((nonNullType.flags & TypeFlags.Void) != 0)
        {
            if (AstUtil.IsEntityNameExpression(node))
            {
                var nodeText = entityNameToString(node);
                if (AstUtil.IsIdentifier(node) && nodeText == "undefined")
                {
                    error(node, Diagnostics.The_value_0_cannot_be_used_here, nodeText);
                    return nonNullType;
                }
                if (len(nodeText) < 100) // UTF16: see checkNonNullTypeWithReporter
                {
                    error(node, Diagnostics.X_0_is_possibly_undefined, nodeText);
                    return nonNullType;
                }
            }
            error(node, Diagnostics.Object_is_possibly_undefined);
        }
        return nonNullType;
    }

    internal void reportObjectPossiblyNullOrUndefinedError(Node node, TypeFacts facts)
    {
        string nodeText = "";
        if (AstUtil.IsEntityNameExpression(node))
        {
            nodeText = entityNameToString(node);
        }
        if (node.Kind == Kind.NullKeyword)
        {
            error(node, Diagnostics.The_value_0_cannot_be_used_here, "null");
            return;
        }
        if (nodeText != "" && len(nodeText) < 100) // UTF16: see checkNonNullTypeWithReporter
        {
            if (AstUtil.IsIdentifier(node) && nodeText == "undefined")
            {
                error(node, Diagnostics.The_value_0_cannot_be_used_here, "undefined");
                return;
            }
            error(node, CoreUtil.IfElse((facts & TypeFacts.IsUndefined) != 0,
                CoreUtil.IfElse((facts & TypeFacts.IsNull) != 0,
                    Diagnostics.X_0_is_possibly_null_or_undefined,
                    Diagnostics.X_0_is_possibly_undefined),
                Diagnostics.X_0_is_possibly_null), nodeText);
        }
        else
        {
            error(node, CoreUtil.IfElse((facts & TypeFacts.IsUndefined) != 0,
                CoreUtil.IfElse((facts & TypeFacts.IsNull) != 0,
                    Diagnostics.Object_is_possibly_null_or_undefined,
                    Diagnostics.Object_is_possibly_undefined),
                Diagnostics.Object_is_possibly_null));
        }
    }

    internal Type checkExpressionWithContextualType(Node node, Type contextualType, InferenceContext inferenceContext, CheckMode checkMode)
    {
        var contextNode = getContextNode(node);
        pushContextualType(contextNode, contextualType, false /*isCache*/);
        pushInferenceContext(contextNode, inferenceContext);
        var t = checkExpressionEx(node, checkMode | CheckMode.Contextual | CoreUtil.IfElse(inferenceContext != null, CheckMode.Inferential, (CheckMode)0));
        // In CheckMode.Inferential we collect intra-expression inference sites to process before fixing any type
        // parameters. This information is no longer needed after the call to checkExpression.
        if (inferenceContext != null && inferenceContext.intraExpressionInferenceSites != null)
        {
            inferenceContext.intraExpressionInferenceSites = null;
        }
        // We strip literal freshness when an appropriate contextual type is present such that contextually typed
        // literals always preserve their literal types (otherwise they might widen during type inference). An alternative
        // here would be to not mark contextually typed literals as fresh in the first place.
        if (maybeTypeOfKind(t, TypeFlags.Literal) && isLiteralOfContextualType(t, instantiateContextualType(contextualType, node, ContextFlags.None)))
        {
            t = getRegularTypeOfLiteralType(t);
        }
        popInferenceContext();
        popContextualType();
        return t;
    }

    internal Node getContextNode(Node node)
    {
        if (AstUtil.IsJsxAttributes(node) && !AstUtil.IsJsxSelfClosingElement(node.Parent))
        {
            // Needs to be the root JsxElement, so it encompasses the attributes _and_ the children (which are essentially part of the attributes)
            return node.Parent.Parent;
        }
        return node;
    }

    internal Type checkExpressionCached(Node node) => checkExpressionCachedEx(node, CheckMode.Normal);

    internal Type checkExpressionCachedEx(Node node, CheckMode checkMode)
    {
        if (checkMode != CheckMode.Normal)
        {
            return checkExpressionEx(node, checkMode);
        }
        var links = typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            // When computing a type that we're going to cache, we need to ignore any ongoing control flow
            // analysis because variables may have transient types in indeterminable states. Moving flowLoopStart
            // to the top of the stack ensures all transient types are computed from a known point.
            var saveFlowLoopStack = flowLoopStack;
            var saveFlowTypeCache = flowTypeCache;
            flowLoopStack = null;
            flowTypeCache = null;
            links.resolvedType = checkExpressionEx(node, checkMode);
            flowTypeCache = saveFlowTypeCache;
            flowLoopStack = saveFlowLoopStack;
        }
        return links.resolvedType;
    }

    // Returns the type of an expression. Unlike checkExpression, this function is simply concerned
    // with computing the type and may not fully check all contained sub-expressions for errors.
    // It is intended for uses where you know there is no contextual type,
    // and requesting the contextual type might cause a circularity or other bad behaviour.
    // It sets the contextual type of the node to any before calling getTypeOfExpression.
    internal Type getContextFreeTypeOfExpression(Node node)
    {
        var cached = contextFreeTypes.GetValueOrDefault(node);
        if (cached != null)
        {
            return cached;
        }
        pushContextualType(node, anyType, false /*isCache*/);
        var t = checkExpressionEx(node, CheckMode.SkipContextSensitive);
        contextFreeTypes[node] = t;
        popContextualType();
        return t;
    }

    internal Type checkExpression(Node node) => checkExpressionEx(node, CheckMode.Normal);

    internal Type checkExpressionEx(Node node, CheckMode checkMode)
    {
        Action pop = null;
        var tr = tracer;
        if (tr != null)
        {
            pop = tr.Push(Phase.Check, "checkExpression", new Dictionary<string, object> { ["kind"] = node.Kind, ["pos"] = node.Pos(), ["end"] = node.End(), ["path"] = AstUtil.GetSourceFileOfNode(node).FileName() }, false);
        }
        try
        {
            var saveCurrentNode = currentNode;
            currentNode = node;
            instantiationCount = 0;
            var uninstantiatedType = checkExpressionWorker(node, checkMode);
            var t = instantiateTypeWithSingleGenericCallSignature(node, uninstantiatedType, checkMode);
            if (isConstEnumObjectType(t))
            {
                checkConstEnumAccess(node, t);
            }
            currentNode = saveCurrentNode;
            return t;
        }
        finally
        {
            pop?.Invoke();
        }
    }

    internal void checkConstEnumAccess(Node node, Type t)
    {
        // enum object type for const enums are only permitted in:
        // - 'left' in property access
        // - 'object' in indexed access
        // - target in rhs of import statement
        var ok = AstUtil.IsPropertyAccessExpression(node.Parent) && node.Parent.Expression() == node ||
            AstUtil.IsElementAccessExpression(node.Parent) && node.Parent.Expression() == node ||
            ((AstUtil.IsIdentifier(node) || AstUtil.IsQualifiedName(node)) && isInRightSideOfImportOrExportAssignment(node) ||
                AstUtil.IsTypeQueryNode(node.Parent) && node.Parent.AsTypeQueryNode().ExprName == node) ||
            AstUtil.IsExportSpecifier(node.Parent); // We allow reexporting const enums
        if (!ok)
        {
            error(node, Diagnostics.X_const_enums_can_only_be_used_in_property_or_index_access_expressions_or_the_right_hand_side_of_an_import_declaration_or_export_assignment_or_type_query);
        }
        // --verbatimModuleSyntax only gets checked here when the enum usage does not
        // resolve to an import, because imports of ambient const enums get checked
        // separately in `checkAliasSymbol`.
        if (compilerOptions.IsolatedModules.IsTrue() || compilerOptions.VerbatimModuleSyntax.IsTrue() && ok && resolveName(node, AstUtil.GetFirstIdentifier(node).Text(), SymbolFlags.Alias, null, false, true) == null)
        {
            Debug.Assert((t.symbol.Flags() & SymbolFlags.ConstEnum) != 0);
            var constEnumDeclaration = t.symbol.ValueDeclaration();
            var redirect = program.GetProjectReferenceFromOutputDts(AstUtil.GetSourceFileOfNode(constEnumDeclaration).PathKey());
            if ((constEnumDeclaration.Flags & NodeFlags.Ambient) != 0 && !AstUtil.IsValidTypeOnlyAliasUseSite(node) && (redirect == null || !redirect.Resolved.CompilerOptions().ShouldPreserveConstEnums()))
            {
                error(node, Diagnostics.Cannot_access_ambient_const_enums_when_0_is_enabled, getIsolatedModulesLikeFlagName());
            }
        }
    }

    internal Type instantiateTypeWithSingleGenericCallSignature(Node node, Type t, CheckMode checkMode)
    {
        if ((checkMode & (CheckMode.Inferential | CheckMode.SkipGenericFunctions)) == 0)
        {
            return t;
        }
        var callSignature = getSingleSignature(t, SignatureKind.Call, true /*allowMembers*/);
        var constructSignature = getSingleSignature(t, SignatureKind.Construct, true /*allowMembers*/);
        var signature = callSignature ?? constructSignature;
        if (signature == null || len(signature.TypeParameters()) == 0)
        {
            return t;
        }
        var contextualType = getApparentTypeOfContextualType(node, ContextFlags.NoConstraints);
        if (contextualType == null)
        {
            return t;
        }
        var contextualSignature = getSingleSignature(GetNonNullableType(contextualType), CoreUtil.IfElse(callSignature != null, SignatureKind.Call, SignatureKind.Construct), false /*allowMembers*/);
        if (contextualSignature == null || len(contextualSignature.TypeParameters()) != 0)
        {
            return t;
        }
        if ((checkMode & CheckMode.SkipGenericFunctions) != 0)
        {
            skippedGenericFunction(node, checkMode);
            return anyFunctionType;
        }
        var context = getInferenceContext(node);
        // We have an expression that is an argument of a generic function for which we are performing
        // type argument inference. The expression is of a function type with a single generic call
        // signature and a contextual function type with a single non-generic call signature. Now check
        // if the outer function returns a function type with a single non-generic call signature and
        // if some of the outer function type parameters have no inferences so far. If so, we can
        // potentially add inferred type parameters to the outer function return type.
        Signature returnSignature = null;
        if (context.signature != null)
        {
            var returnType = getReturnTypeOfSignature(context.signature);
            if (returnType != null)
            {
                returnSignature = getSingleCallOrConstructSignature(returnType);
            }
        }
        if (returnSignature != null && len(returnSignature.TypeParameters()) == 0 && !CoreUtil.Every(context.inferences, hasInferenceCandidates))
        {
            // Instantiate the signature with its own type parameters as type arguments, possibly
            // renaming the type parameters to ensure they have unique names.
            var uniqueTypeParameters = getUniqueTypeParameters(context, signature.TypeParameters());
            var instantiatedSignature = getSignatureInstantiationWithoutFillingInTypeArguments(signature, uniqueTypeParameters);
            // Infer from the parameters of the instantiated signature to the parameters of the
            // contextual signature starting with an empty set of inference candidates.
            var inferences = CoreUtil.Map(context.inferences, info => newInferenceInfo(info.typeParameter));
            applyToParameterTypes(instantiatedSignature, contextualSignature, (source, target) =>
            {
                inferTypes(inferences, source, target, InferencePriority.None, true /*contravariant*/);
            });
            if (CoreUtil.Some(inferences, hasInferenceCandidates))
            {
                // We have inference candidates, indicating that one or more type parameters are referenced
                // in the parameter types of the contextual signature. Now also infer from the return type.
                applyToReturnTypes(instantiatedSignature, contextualSignature, (source, target) =>
                {
                    inferTypes(inferences, source, target, InferencePriority.None, false);
                });
                // If the type parameters for which we produced candidates do not have any inferences yet,
                // we adopt the new inference candidates and add the type parameters of the expression type
                // to the set of inferred type parameters for the outer function return type.
                if (!hasOverlappingInferences(context.inferences, inferences))
                {
                    mergeInferences(context.inferences, inferences);
                    context.inferredTypeParameters = CoreUtil.Concatenate(context.inferredTypeParameters, uniqueTypeParameters);
                    return getOrCreateTypeFromSignature(instantiatedSignature);
                }
            }
        }
        // TODO: The signature may reference any outer inference contexts, but we map pop off and then apply new inference contexts,
        // and thus get different inferred types. That this is cached on the *first* such attempt is not currently an issue, since expression
        // types *also* get cached on the first pass. If we ever properly speculate, though, the cached "isolatedSignatureType" signature
        // field absolutely needs to be included in the list of speculative caches.
        return getOrCreateTypeFromSignature(instantiateSignatureInContextOf(signature, contextualSignature, context, null));
    }

    internal Type[] getOuterInferenceTypeParameters()
    {
        List<Type> result = null;
        for (var i = 0; i < len(inferenceContextInfos); i++)
        {
            var context = inferenceContextInfos[i].context;
            if (context != null)
            {
                foreach (var info in context.inferences ?? [])
                {
                    (result ??= new()).Add(info.typeParameter);
                }
            }
        }
        return result?.ToArray();
    }

    internal Type[] getUniqueTypeParameters(InferenceContext context, Type[] typeParameters)
    {
        List<Type> oldTypeParameters = null;
        List<Type> newTypeParameters = null;
        var result = new List<Type>(len(typeParameters));
        foreach (var tp in typeParameters ?? [])
        {
            var name = tp.symbol.Name();
            if (hasTypeParameterByName(context.inferredTypeParameters, name) || hasTypeParameterByName(result.ToArray(), name))
            {
                var newName = getUniqueTypeParameterName(CoreUtil.Concatenate(context.inferredTypeParameters, result.ToArray()), name);
                var symbol = newSymbol(SymbolFlags.TypeParameter, newName);
                var newTypeParameter = this.newTypeParameter(symbol);
                newTypeParameter.AsTypeParameter().target = tp;
                (oldTypeParameters ??= new()).Add(tp);
                (newTypeParameters ??= new()).Add(newTypeParameter);
                result.Add(newTypeParameter);
            }
            else
            {
                result.Add(tp);
            }
        }
        if (len(newTypeParameters) != 0)
        {
            var mapper = newTypeMapper(oldTypeParameters.ToArray(), newTypeParameters.ToArray());
            foreach (var tp in newTypeParameters)
            {
                tp.AsTypeParameter().mapper = mapper;
            }
        }
        return result.ToArray();
    }
}

public static partial class CheckerUtil
{
    internal static bool hasTypeParameterByName(Type[] typeParameters, string name) =>
        CoreUtil.Some(typeParameters, tp => tp.symbol.Name() == name);

    internal static string getUniqueTypeParameterName(Type[] typeParameters, string baseName)
    {
        while (len(baseName) > 1 && baseName[^1] >= '0' && baseName[^1] <= '9')
        {
            baseName = baseName[..^1];
        }
        var index = 1;
        while (true)
        {
            var augmentedName = baseName + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!hasTypeParameterByName(typeParameters, augmentedName))
            {
                return augmentedName;
            }
            index++;
        }
    }
}

public sealed partial class Checker
{
    internal Type checkExpressionWorker(Node node, CheckMode checkMode)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                return checkIdentifier(node, checkMode);
            case Kind.PrivateIdentifier:
                return checkPrivateIdentifierExpression(node);
            case Kind.ThisKeyword:
                return checkThisExpression(node);
            case Kind.SuperKeyword:
                return checkSuperExpression(node);
            case Kind.NullKeyword:
                return nullWideningType;
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
                if (isSkipDirectInferenceNode(node))
                {
                    return blockedStringType;
                }
                return getFreshTypeOfLiteralType(getStringLiteralType(node.Text()));
            case Kind.NumericLiteral:
                checkGrammarNumericLiteral(node.AsNumericLiteral());
                return getFreshTypeOfLiteralType(getNumberLiteralType(JsNumUtil.FromString(node.Text())));
            case Kind.BigIntLiteral:
                checkGrammarBigIntLiteral(node.AsBigIntLiteral());
                return getFreshTypeOfLiteralType(getBigIntLiteralType(JsNumUtil.NewPseudoBigInt(JsNumUtil.ParsePseudoBigInt(node.Text()), false /*negative*/)));
            case Kind.TrueKeyword:
                return trueType;
            case Kind.FalseKeyword:
                return falseType;
            case Kind.TemplateExpression:
                return checkTemplateExpression(node);
            case Kind.RegularExpressionLiteral:
                return checkRegularExpressionLiteral(node);
            case Kind.ArrayLiteralExpression:
                return checkArrayLiteral(node, checkMode);
            case Kind.ObjectLiteralExpression:
                return checkObjectLiteral(node, checkMode);
            case Kind.PropertyAccessExpression:
                return checkPropertyAccessExpression(node, checkMode, false /*writeOnly*/);
            case Kind.QualifiedName:
                return checkQualifiedName(node, checkMode);
            case Kind.ElementAccessExpression:
                return checkIndexedAccess(node, checkMode);
            case Kind.CallExpression:
                if (AstUtil.IsImportCall(node))
                {
                    return checkImportCallExpression(node);
                }
                return checkCallExpression(node, checkMode);
            case Kind.NewExpression:
                return checkCallExpression(node, checkMode);
            case Kind.TaggedTemplateExpression:
                return checkTaggedTemplateExpression(node);
            case Kind.ParenthesizedExpression:
                return checkParenthesizedExpression(node, checkMode);
            case Kind.ClassExpression:
                return checkClassExpression(node);
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
                return checkFunctionExpressionOrObjectLiteralMethod(node, checkMode);
            case Kind.TypeAssertionExpression:
            case Kind.AsExpression:
                return checkAssertion(node, checkMode);
            case Kind.TypeOfExpression:
                return checkTypeOfExpression(node);
            case Kind.NonNullExpression:
                return checkNonNullAssertion(node);
            case Kind.ExpressionWithTypeArguments:
                return checkExpressionWithTypeArguments(node);
            case Kind.SatisfiesExpression:
                return checkSatisfiesExpression(node);
            case Kind.MetaProperty:
                return checkMetaProperty(node);
            case Kind.DeleteExpression:
                return checkDeleteExpression(node);
            case Kind.VoidExpression:
                return checkVoidExpression(node);
            case Kind.AwaitExpression:
                return checkAwaitExpression(node);
            case Kind.PrefixUnaryExpression:
                return checkPrefixUnaryExpression(node);
            case Kind.PostfixUnaryExpression:
                return checkPostfixUnaryExpression(node);
            case Kind.BinaryExpression:
                return checkBinaryExpression(node, checkMode);
            case Kind.ConditionalExpression:
                return checkConditionalExpression(node, checkMode);
            case Kind.SpreadElement:
                return checkSpreadExpression(node, checkMode);
            case Kind.OmittedExpression:
                return undefinedWideningType;
            case Kind.YieldExpression:
                return checkYieldExpression(node);
            case Kind.SyntheticExpression:
                return checkSyntheticExpression(node);
            case Kind.JsxExpression:
                return checkJsxExpression(node, checkMode);
            case Kind.JsxElement:
                return checkJsxElement(node, checkMode);
            case Kind.JsxSelfClosingElement:
                return checkJsxSelfClosingElement(node, checkMode);
            case Kind.JsxFragment:
                return checkJsxFragment(node);
            case Kind.JsxAttributes:
                return checkJsxAttributes(node, checkMode);
            case Kind.JsxOpeningElement:
                throw new InvalidOperationException("Should never directly check a JsxOpeningElement");
        }
        return errorType;
    }

    internal Type checkPrivateIdentifierExpression(Node node)
    {
        checkGrammarPrivateIdentifierExpression(node.AsPrivateIdentifier());
        var symbol = getSymbolForPrivateIdentifierExpression(node);
        if (symbol != null)
        {
            markPropertyAsReferenced(symbol, null /*nodeForCheckWriteOnly*/, false /*isSelfTypeAccess*/);
        }
        return anyType;
    }

    internal Symbol getSymbolForPrivateIdentifierExpression(Node node)
    {
        var links = symbolNodeLinks.Get(node);
        if (links.resolvedSymbol == null)
        {
            links.resolvedSymbol = lookupSymbolForPrivateIdentifierDeclaration(node.Text(), node);
        }
        return links.resolvedSymbol;
    }

    internal Type checkSuperExpression(Node node)
    {
        var isCallExpression = AstUtil.IsCallExpression(node.Parent) && node.Parent.Expression() == node;
        var immediateContainer = getSuperContainer(node, true /*stopOnFunctions*/);
        var container = immediateContainer;

        // adjust the container reference in case if super is used inside arrow functions with arbitrarily deep nesting
        if (!isCallExpression)
        {
            while (container != null && AstUtil.IsArrowFunction(container))
            {
                container = getSuperContainer(container, true /*stopOnFunctions*/);
            }
        }

        bool isLegalUsageOfSuperExpression()
        {
            if (isCallExpression)
            {
                // TS 1.0 SPEC (April 2014): 4.8.1
                // Super calls are only permitted in constructors of derived classes
                return AstUtil.IsConstructorDeclaration(container);
            }
            // TS 1.0 SPEC (April 2014)
            // 'super' property access is allowed
            // - In a constructor, instance member function, instance member accessor, or instance member variable initializer where this references a derived class instance
            // - In a static member function or static member accessor

            // topmost container must be something that is directly nested in the class declaration\object literal expression
            if (AstUtil.IsClassLike(container.Parent) || AstUtil.IsObjectLiteralExpression(container.Parent))
            {
                if (AstUtil.IsStatic(container))
                {
                    return AstUtil.NodeKindIs(container, Kind.MethodDeclaration, Kind.MethodSignature, Kind.GetAccessor, Kind.SetAccessor, Kind.PropertyDeclaration, Kind.ClassStaticBlockDeclaration);
                }
                return AstUtil.NodeKindIs(container, Kind.MethodDeclaration, Kind.MethodSignature, Kind.GetAccessor, Kind.SetAccessor, Kind.PropertyDeclaration, Kind.PropertySignature, Kind.Constructor);
            }
            return false;
        }

        if (container == null || !isLegalUsageOfSuperExpression())
        {
            // issue more specific error if super is used in computed property name
            // class A { foo() { return "1" }}
            // class B {
            //     [super.foo()]() {}
            // }
            var current = AstUtil.FindAncestorOrQuit(node, n =>
            {
                if (n == container)
                {
                    return FindAncestorResult.Quit;
                }
                if (AstUtil.IsComputedPropertyName(n))
                {
                    return FindAncestorResult.True;
                }
                return FindAncestorResult.False;
            });
            if (current != null && AstUtil.IsComputedPropertyName(current))
            {
                error(node, Diagnostics.X_super_cannot_be_referenced_in_a_computed_property_name);
            }
            else if (isCallExpression)
            {
                error(node, Diagnostics.Super_calls_are_not_permitted_outside_constructors_or_in_nested_functions_inside_constructors);
            }
            else if (container == null || container.Parent == null || !(AstUtil.IsClassLike(container.Parent) || AstUtil.IsObjectLiteralExpression(container.Parent)))
            {
                error(node, Diagnostics.X_super_can_only_be_referenced_in_members_of_derived_classes_or_object_literal_expressions);
            }
            else
            {
                error(node, Diagnostics.X_super_property_access_is_permitted_only_in_a_constructor_member_function_or_member_accessor_of_a_derived_class);
            }
            return errorType;
        }
        if (!isCallExpression && AstUtil.IsConstructorDeclaration(immediateContainer))
        {
            checkThisBeforeSuper(node, container, Diagnostics.X_super_must_be_called_before_accessing_a_property_of_super_in_the_constructor_of_a_derived_class);
        }
        if (container.Parent.Kind == Kind.ObjectLiteralExpression)
        {
            // for object literal assume that type of 'super' is 'any'
            return anyType;
        }
        // at this point the only legal case for parent is ClassLikeDeclaration
        var classLikeDeclaration = container.Parent;
        if (AstUtil.GetClassExtendsHeritageElement(classLikeDeclaration) == null)
        {
            error(node, Diagnostics.X_super_can_only_be_referenced_in_a_derived_class);
            return errorType;
        }
        if (classDeclarationExtendsNull(classLikeDeclaration))
        {
            if (isCallExpression)
            {
                return errorType;
            }
            return nullWideningType;
        }
        var classType = getDeclaredTypeOfSymbol(getSymbolOfDeclaration(classLikeDeclaration));
        Type baseClassType = null;
        if (classType != null)
        {
            baseClassType = CoreUtil.FirstOrNil(getBaseTypes(classType));
        }
        if (baseClassType == null)
        {
            return errorType;
        }
        if (AstUtil.IsConstructorDeclaration(container) && isInConstructorArgumentInitializer(node, container))
        {
            // issue custom error message for super property access in constructor arguments (to be aligned with old compiler)
            error(node, Diagnostics.X_super_cannot_be_referenced_in_constructor_arguments);
            return errorType;
        }
        if (AstUtil.IsStatic(container) || isCallExpression)
        {
            if (!isCallExpression &&
                languageVersion <= ScriptTarget.ES2021 &&
                (AstUtil.IsPropertyDeclaration(container) || AstUtil.IsClassStaticBlockDeclaration(container)))
            {
                // for `super.x` or `super[x]` in a static initializer, mark all enclosing
                // block scope containers so that we can report potential collisions with
                // `Reflect`.
                for (var current = AstUtil.GetEnclosingBlockScopeContainer(node.Parent); current != null; current = AstUtil.GetEnclosingBlockScopeContainer(current))
                {
                    if (!AstUtil.IsSourceFile(current) || AstUtil.IsExternalOrCommonJSModule(current.AsSourceFile()))
                    {
                        nodeLinks.Get(current).flags |= NodeCheckFlags.ContainsSuperPropertyInStaticInitializer;
                    }
                }
            }
            return getBaseConstructorTypeOfClass(classType);
        }
        return getTypeWithThisArgument(baseClassType, classType.AsInterfaceType().thisType, false);
    }

    internal bool isInConstructorArgumentInitializer(Node node, Node constructorDecl) =>
        AstUtil.FindAncestorOrQuit(node, n =>
        {
            if (AstUtil.IsFunctionLikeDeclaration(n))
            {
                return FindAncestorResult.Quit;
            }
            if (AstUtil.IsParameterDeclaration(n) && n.Parent == constructorDecl)
            {
                return FindAncestorResult.True;
            }
            return FindAncestorResult.False;
        }) != null;

    internal Type checkTemplateExpression(Node node)
    {
        var expr = node.AsTemplateExpression();
        var length = len(expr.TemplateSpans.Nodes);
        var texts = new string[length + 1];
        var types = new Type[length];
        texts[0] = expr.Head.Text();
        for (var i = 0; i < length; i++)
        {
            var span = expr.TemplateSpans.Nodes[i];
            var t = checkExpression(span.Expression());
            if (maybeTypeOfKindConsideringBaseConstraint(t, TypeFlags.ESSymbolLike))
            {
                error(span.Expression(), Diagnostics.Implicit_conversion_of_a_symbol_to_a_string_will_fail_at_runtime_Consider_wrapping_this_expression_in_String);
            }
            texts[i + 1] = span.AsTemplateSpan().Literal.Text();
            types[i] = CoreUtil.IfElse(isTypeAssignableTo(t, templateConstraintType), t, stringType);
        }
        object evaluated = null;
        if (!AstUtil.IsTaggedTemplateExpression(node.Parent))
        {
            evaluated = evaluate(node, node).Value;
        }
        if (evaluated != null)
        {
            return getFreshTypeOfLiteralType(getStringLiteralType((string)evaluated));
        }
        if (isConstContext(node) || isTemplateLiteralContext(node) || someType(getContextualType(node, ContextFlags.None) ?? unknownType, isTemplateLiteralContextualType))
        {
            return getTemplateLiteralType(texts, types);
        }
        return stringType;
    }

    internal bool isTemplateLiteralContext(Node node)
    {
        var parent = node.Parent;
        return AstUtil.IsParenthesizedExpression(parent) && isTemplateLiteralContext(parent) || AstUtil.IsElementAccessExpression(parent) && parent.AsElementAccessExpression().ArgumentExpression == node;
    }

    internal bool isTemplateLiteralContextualType(Type t) =>
        (t.flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral)) != 0 || (t.flags & TypeFlags.InstantiableNonPrimitive) != 0 && maybeTypeOfKind(getBaseConstraintOfType(t) ?? unknownType, TypeFlags.StringLike);

    internal Type checkRegularExpressionLiteral(Node node)
    {
        var nodeLinks = this.nodeLinks.Get(node);
        if ((nodeLinks.flags & NodeCheckFlags.TypeChecked) == 0)
        {
            nodeLinks.flags |= NodeCheckFlags.TypeChecked;
            checkGrammarRegularExpressionLiteral(node.AsRegularExpressionLiteral());
        }
        return globalRegExpType;
    }

    internal Type checkArrayLiteral(Node node, CheckMode checkMode)
    {
        var elements = node.Elements();
        var elementTypes = new Type[len(elements)];
        var elementInfos = new TupleElementInfo[len(elements)];
        pushCachedContextualType(node);
        var inDestructuringPattern = AstUtil.IsAssignmentTarget(node);
        var inConstContext = isConstContext(node);
        var contextualType = getApparentTypeOfContextualType(node, ContextFlags.None);
        var inTupleContext = isSpreadIntoCallOrNew(node) || contextualType != null && someType(contextualType, t =>
            isTupleLikeType(t) || isGenericMappedType(t) && t.AsMappedType().nameType == null && getHomomorphicTypeVariable(t.AsMappedType().target ?? t) != null);
        var hasOmittedExpression = false;
        for (var i = 0; i < len(elements); i++)
        {
            var e = elements[i];
            if (AstUtil.IsSpreadElement(e))
            {
                var spreadType = checkExpressionEx(e.Expression(), checkMode);
                if (isArrayLikeType(spreadType))
                {
                    elementTypes[i] = spreadType;
                    elementInfos[i] = new TupleElementInfo { flags = ElementFlags.Variadic };
                }
                else if (inDestructuringPattern)
                {
                    // Given the following situation:
                    //    var c: {};
                    //    [...c] = ["", 0];
                    //
                    // c is represented in the tree as a spread element in an array literal.
                    // But c really functions as a rest element, and its purpose is to provide
                    // a contextual type for the right hand side of the assignment. Therefore,
                    // instead of calling checkExpression on "...c", which will give an error
                    // if c is not iterable/array-like, we need to act as if we are trying to
                    // get the contextual element type from it. So we do something similar to
                    // getContextualTypeForElementExpression, which will crucially not error
                    // if there is no index type / iterated type.
                    var restElementType = getIndexTypeOfType(spreadType, numberType);
                    if (restElementType == null)
                    {
                        restElementType = getIteratedTypeOrElementType(IterationUse.Destructuring, spreadType, undefinedType, null /*errorNode*/, false /*checkAssignability*/);
                        if (restElementType == null)
                        {
                            restElementType = unknownType;
                        }
                    }
                    elementTypes[i] = restElementType;
                    elementInfos[i] = new TupleElementInfo { flags = ElementFlags.Rest };
                }
                else
                {
                    elementTypes[i] = checkIteratedTypeOrElementType(IterationUse.Spread, spreadType, undefinedType, e.Expression());
                    elementInfos[i] = new TupleElementInfo { flags = ElementFlags.Rest };
                }
            }
            else if (exactOptionalPropertyTypes && AstUtil.IsOmittedExpression(e))
            {
                hasOmittedExpression = true;
                elementTypes[i] = undefinedOrMissingType;
                elementInfos[i] = new TupleElementInfo { flags = ElementFlags.Optional };
            }
            else
            {
                var t = checkExpressionForMutableLocation(e, checkMode);
                elementTypes[i] = addOptionalityEx(t, true /*isProperty*/, hasOmittedExpression);
                elementInfos[i] = new TupleElementInfo { flags = CoreUtil.IfElse(hasOmittedExpression, ElementFlags.Optional, ElementFlags.Required) };
                if (inTupleContext && (checkMode & CheckMode.Inferential) != 0 && (checkMode & CheckMode.SkipContextSensitive) == 0 && isContextSensitive(e))
                {
                    var inferenceContext = getInferenceContext(node);
                    // In CheckMode.Inferential we should always have an inference context
                    addIntraExpressionInferenceSite(inferenceContext, e, t);
                }
            }
        }
        popContextualType();
        if (inDestructuringPattern)
        {
            return createTupleTypeEx(elementTypes, elementInfos, false);
        }
        if ((checkMode & CheckMode.ForceTuple) != 0 || inConstContext || inTupleContext)
        {
            return createArrayLiteralType(createTupleTypeEx(elementTypes, elementInfos, inConstContext && !(contextualType != null && someType(contextualType, isMutableArrayLikeType)) /*readonly*/));
        }
        Type elementType;
        if (len(elementTypes) != 0)
        {
            for (var i = 0; i < elementTypes.Length; i++)
            {
                var e = elementTypes[i];
                if ((elementInfos[i].flags & ElementFlags.Variadic) != 0)
                {
                    elementTypes[i] = getIndexedAccessTypeOrUndefined(e, numberType, AccessFlags.None, null, null) ?? anyType;
                }
            }
            elementType = getUnionTypeEx(elementTypes, UnionReduction.Subtype, null, null);
        }
        else
        {
            elementType = CoreUtil.IfElse(strictNullChecks, implicitNeverType, undefinedWideningType);
        }
        return createArrayLiteralType(createArrayTypeEx(elementType, inConstContext));
    }
}

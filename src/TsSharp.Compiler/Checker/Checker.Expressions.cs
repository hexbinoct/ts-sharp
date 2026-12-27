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
        ref var links = ref typeNodeLinks.Get(node);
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
            pop = tr.Push(Phase.Check, "checkExpression", new Dictionary<string, object> { ["kind"] = node.Kind, ["pos"] = CheckerUtil.traceOffset(node, node.Pos()), ["end"] = CheckerUtil.traceOffset(node, node.End()), ["path"] = AstUtil.GetSourceFileOfNode(node).FileName() }, false);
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
            applyToParameterTypes(instantiatedSignature, contextualSignature, (c: this, inferences), static (st, source, target) =>
            {
                st.c.inferTypes(st.inferences, source, target, InferencePriority.None, true /*contravariant*/);
            });
            if (CoreUtil.Some(inferences, hasInferenceCandidates))
            {
                // We have inference candidates, indicating that one or more type parameters are referenced
                // in the parameter types of the contextual signature. Now also infer from the return type.
                applyToReturnTypes(instantiatedSignature, contextualSignature, (c: this, inferences), static (st, source, target) =>
                {
                    st.c.inferTypes(st.inferences, source, target, InferencePriority.None, false);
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
        ref var links = ref symbolNodeLinks.Get(node);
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
        ref var nodeLinks = ref this.nodeLinks.Get(node);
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

public sealed partial class Checker
{
    internal Type createArrayLiteralType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Reference) == 0)
        {
            return t;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.ArrayLiteralType, typeId = t.id };
        if (cachedTypes.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var literalType = cloneTypeReference(t);
        literalType.objectFlags |= ObjectFlags.ArrayLiteral | ObjectFlags.ContainsObjectOrArrayLiteral;
        cachedTypes[key] = literalType;
        return literalType;
    }
}

public static partial class CheckerUtil
{
    internal static bool isSpreadIntoCallOrNew(Node node)
    {
        var parent = AstUtil.WalkUpParenthesizedExpressions(node.Parent);
        return AstUtil.IsSpreadElement(parent) && AstUtil.IsCallOrNewExpression(parent.Parent);
    }
}

public sealed partial class Checker
{
    internal Type checkQualifiedName(Node node, CheckMode checkMode)
    {
        var left = node.AsQualifiedName().Left;
        Type leftType;
        if (AstUtil.IsPartOfTypeQuery(node) && AstUtil.IsThisIdentifier(left))
        {
            leftType = checkNonNullType(checkThisExpression(left), left);
        }
        else
        {
            leftType = checkNonNullExpression(left);
        }
        return checkPropertyAccessExpressionOrQualifiedName(node, left, leftType, node.AsQualifiedName().Right, checkMode, false);
    }

    internal Type checkIndexedAccess(Node node, CheckMode checkMode)
    {
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            return checkElementAccessChain(node, checkMode);
        }
        return checkElementAccessExpression(node, checkNonNullExpression(node.Expression()), checkMode);
    }

    internal Type checkElementAccessChain(Node node, CheckMode checkMode)
    {
        var exprType = checkExpression(node.Expression());
        var nonOptionalType = getOptionalExpressionType(exprType, node.Expression());
        return propagateOptionalTypeMarker(checkElementAccessExpression(node, checkNonNullType(nonOptionalType, node.Expression()), checkMode), node, nonOptionalType != exprType);
    }

    internal Type checkElementAccessExpression(Node node, Type exprType, CheckMode checkMode)
    {
        var objectType = exprType;
        if (getAssignmentTargetKind(node) != AssignmentKind.None || isMethodAccessForCall(node))
        {
            objectType = getWidenedType(objectType);
        }
        var indexExpression = node.AsElementAccessExpression().ArgumentExpression;
        var indexType = checkExpression(indexExpression);
        if (isErrorType(objectType) || objectType == silentNeverType)
        {
            return objectType;
        }
        if (isConstEnumObjectType(objectType) && !AstUtil.IsStringLiteralLike(indexExpression))
        {
            error(indexExpression, Diagnostics.A_const_enum_member_can_only_be_accessed_using_a_string_literal);
            return errorType;
        }
        var effectiveIndexType = indexType;
        if (isForInVariableForNumericPropertyNames(indexExpression))
        {
            effectiveIndexType = numberType;
        }
        var assignmentTargetKind = getAssignmentTargetKind(node);
        AccessFlags accessFlags;
        if (assignmentTargetKind == AssignmentKind.None)
        {
            accessFlags = AccessFlags.ExpressionPosition;
        }
        else
        {
            accessFlags = AccessFlags.Writing |
                CoreUtil.IfElse(assignmentTargetKind == AssignmentKind.Compound, AccessFlags.ExpressionPosition, AccessFlags.None) |
                CoreUtil.IfElse(isGenericObjectType(objectType) && !isThisTypeParameter(objectType), AccessFlags.NoIndexSignatures, AccessFlags.None);
        }
        var indexedAccessType = getIndexedAccessTypeOrUndefined(objectType, effectiveIndexType, accessFlags, node, null) ?? errorType;
        return checkIndexedAccessIndexType(getFlowTypeOfAccessExpression(node, getResolvedSymbolOrNil(node), indexedAccessType, indexExpression, checkMode), node);
    }

    // Return true if given node is an expression consisting of an identifier (possibly parenthesized)
    // that references a for-in variable for an object with numeric property names.
    internal bool isForInVariableForNumericPropertyNames(Node expr)
    {
        var e = AstUtil.SkipParentheses(expr);
        if (AstUtil.IsIdentifier(e))
        {
            var symbol = getResolvedSymbol(e);
            if ((symbol.Flags() & SymbolFlags.Variable) != 0)
            {
                var child = expr;
                var node = expr.Parent;
                while (node != null)
                {
                    if (AstUtil.IsForInStatement(node) && child == node.AsForInOrOfStatement().Statement && getForInVariableSymbol(node) == symbol && hasNumericPropertyNames(getTypeOfExpression(node.Expression())))
                    {
                        return true;
                    }
                    child = node;
                    node = node.Parent;
                }
            }
        }
        return false;
    }

    // Return the symbol of the for-in variable declared or referenced by the given for-in statement.
    internal Symbol getForInVariableSymbol(Node node)
    {
        var initializer = node.Initializer();
        if (AstUtil.IsVariableDeclarationList(initializer))
        {
            var declarations = initializer.AsVariableDeclarationList().Declarations.Nodes;
            if (len(declarations) > 0)
            {
                var variable = declarations[0];
                if (variable != null && !AstUtil.IsBindingPattern(variable.Name()))
                {
                    return getSymbolOfDeclaration(variable);
                }
            }
        }
        else if (AstUtil.IsIdentifier(initializer))
        {
            return getResolvedSymbol(initializer);
        }
        return null;
    }

    // Return true if the given type is considered to have numeric property names.
    internal bool hasNumericPropertyNames(Type t) =>
        len(getIndexInfosOfType(t)) == 1 && getIndexInfoOfType(t, numberType) != null;

    internal Type checkIndexedAccessIndexType(Type t, Node accessNode)
    {
        if ((t.flags & TypeFlags.IndexedAccess) == 0)
        {
            return t;
        }
        // Check if the index type is assignable to 'keyof T' for the object type.
        var objectType = t.AsIndexedAccessType().objectType;
        var indexType = t.AsIndexedAccessType().indexType;
        var hasNumberIndexInfo = getIndexInfoOfType(objectType, numberType) != null;
        if (everyType(indexType, t => isTypeAssignableTo(t, getIndexTypeEx(objectType, IndexFlags.None)) || hasNumberIndexInfo && isApplicableIndexType(t, numberType)))
        {
            if (accessNode.Kind == Kind.ElementAccessExpression && AstUtil.IsAssignmentTarget(accessNode) && (objectType.objectFlags & ObjectFlags.Mapped) != 0 && (getMappedTypeModifiers(objectType) & MappedTypeModifiers.IncludeReadonly) != 0)
            {
                error(accessNode, Diagnostics.Index_signature_in_type_0_only_permits_reading, TypeToString(objectType));
            }
            return t;
        }
        if (isGenericObjectType(objectType))
        {
            var propertyName = getPropertyNameFromIndex(indexType, accessNode);
            if (propertyName != AstUtil.InternalSymbolNameMissing)
            {
                var propertySymbol = getConstituentProperty(objectType, propertyName);
                if (propertySymbol != null && (getDeclarationModifierFlagsFromSymbol(propertySymbol) & ModifierFlags.NonPublicAccessibilityModifier) != 0)
                {
                    error(accessNode, Diagnostics.Private_or_protected_member_0_cannot_be_accessed_on_a_type_parameter, propertyName);
                    return errorType;
                }
            }
        }
        error(accessNode, Diagnostics.Type_0_cannot_be_used_to_index_type_1, TypeToString(indexType), TypeToString(objectType));
        return errorType;
    }

    internal Symbol getConstituentProperty(Type objectType, string propertyName)
    {
        foreach (var t in getApparentType(objectType).Distributed() ?? [])
        {
            var prop = getPropertyOfType(t, propertyName);
            if (prop != null)
            {
                return prop;
            }
        }
        return null;
    }

    internal Type checkImportCallExpression(Node node)
    {
        // Check grammar of dynamic import
        checkGrammarImportCallExpression(node);
        var args = node.Arguments();
        if (len(args) == 0)
        {
            // No call arguments exist, so there are no child expressions to check.
            return createPromiseReturnType(node, anyType);
        }
        var specifier = args[0];
        if (compilerOptions.RewriteRelativeImportExtensions.IsTrue() &&
            !compilerOptions.DisableDynamicImportExtensionRewriting.IsTrue() &&
            !AstUtil.IsStringLiteralLike(specifier))
        {
            checkDynamicImportExtensionRewriting(node);
        }
        var specifierType = checkExpressionCached(specifier);
        Type optionsType = null;
        if (len(args) > 1)
        {
            optionsType = checkExpressionCached(args[1]);
        }
        // Even though multiple arguments is grammatically incorrect, type-check extra arguments for completion
        for (var i = 2; i < len(args); i++)
        {
            checkExpressionCached(args[i]);
        }
        if ((specifierType.flags & TypeFlags.Nullable) != 0 || !isTypeAssignableTo(specifierType, stringType))
        {
            error(specifier, Diagnostics.Dynamic_import_s_specifier_must_be_of_type_string_but_here_has_type_0, TypeToString(specifierType));
        }
        Type importAttributesType = null;
        if (optionsType != null)
        {
            var importCallOptionsType = getGlobalImportCallOptionsTypeChecked();
            if (importCallOptionsType != emptyObjectType)
            {
                checkTypeAssignableTo(optionsType, getNullableType(importCallOptionsType, TypeFlags.Undefined), args[1], null);
            }
            if (AstUtil.IsObjectLiteralExpression(args[1]))
            {
                foreach (var prop in args[1].AsObjectLiteralExpression().Properties.Nodes)
                {
                    if (AstUtil.IsPropertyAssignment(prop) && AstUtil.IsIdentifier(prop.Name()) && prop.Name().Text() == "assert")
                    {
                        error(prop.Name(), Diagnostics.Import_assertions_have_been_replaced_by_import_attributes_Use_with_instead_of_assert);
                        break;
                    }
                }
            }
            importAttributesType = getTypeOfPropertyOfType(optionsType, "with");
        }
        if (AstUtil.IsSourcePhaseImportCall(node))
        {
            return createPromiseReturnType(node, getGlobalAbstractModuleSourceType());
        }
        // resolveExternalModuleName will return undefined if the moduleReferenceExpression is not a string literal
        var moduleSymbol = resolveExternalModuleName(node, specifier, false /*ignoreErrors*/, importAttributesType);
        if (moduleSymbol != null)
        {
            var esModuleSymbol = resolveExternalModuleSymbol(moduleSymbol, true /*dontResolveAlias*/);
            if (esModuleSymbol != null)
            {
                var syntheticType = getTypeWithSyntheticDefaultOnly(getTypeOfSymbol(esModuleSymbol), esModuleSymbol, moduleSymbol, specifier, importAttributesType);
                if (syntheticType == null)
                {
                    syntheticType = getTypeWithSyntheticDefaultImportType(getTypeOfSymbol(esModuleSymbol), esModuleSymbol, moduleSymbol, specifier);
                }
                return createPromiseReturnType(node, syntheticType);
            }
        }
        return createPromiseReturnType(node, anyType);
    }

    internal void checkDynamicImportExtensionRewriting(Node node)
    {
        foreach (var rewrite in program.ContentMapperExtensionRewrites() ?? [])
        {
            if (!rewrite.Runtime && rewrite.Source != rewrite.Target)
            {
                error(node, Diagnostics.Non_literal_import_paths_cannot_be_rewritten_when_a_content_mapper_uses_both_include_and_an_outputExtensions_mapping_Set_disableDynamicImportExtensionRewriting_to_disable_rewriting_of_non_literal_import_paths);
                return;
            }
        }
        checkExternalEmitHelpers(node, ExternalEmitHelpers.RewriteRelativeImportExtension);
    }

    /**
     * Syntactically and semantically checks a call or new expression.
     * @param node The call/new expression to be checked.
     * @returns On success, the expression's signature's return type. On failure, anyType.
     */
    internal Type checkCallExpression(Node node, CheckMode checkMode)
    {
        if (compilerOptions.RewriteRelativeImportExtensions.IsTrue() &&
            !compilerOptions.DisableDynamicImportExtensionRewriting.IsTrue() &&
            AstUtil.IsInJSFile(node) && AstUtil.IsRequireCall(node, false /*requireStringLiteralLikeArgument*/) &&
            !AstUtil.IsStringLiteralLike(node.Arguments()[0]))
        {
            checkDynamicImportExtensionRewriting(node);
        }
        checkGrammarTypeArguments(node, node.TypeArgumentList());
        var signature = getResolvedSignature(node, null /*candidatesOutArray*/, checkMode);
        if (signature == resolvingSignature)
        {
            // CheckMode.SkipGenericFunctions is enabled and this is a call to a generic function that
            // returns a function type. We defer checking and return silentNeverType.
            return silentNeverType;
        }
        checkDeprecatedSignature(signature, node);
        if (node.Expression().Kind == Kind.SuperKeyword)
        {
            return voidType;
        }
        if (AstUtil.IsNewExpression(node))
        {
            var declaration = signature.declaration;
            if (declaration != null && !AstUtil.IsConstructorDeclaration(declaration) && !AstUtil.IsConstructSignatureDeclaration(declaration) && !AstUtil.IsConstructorTypeNode(declaration))
            {
                // When resolved signature is a call signature (and not a construct signature) the result type is any
                if (noImplicitAny)
                {
                    error(node, Diagnostics.X_new_expression_whose_target_lacks_a_construct_signature_implicitly_has_an_any_type);
                }
                return anyType;
            }
        }
        if (AstUtil.IsInJSFile(node) && isCommonJSRequire(node))
        {
            return resolveExternalModuleTypeByLiteral(node.Arguments()[0]);
        }
        var returnType = getReturnTypeOfSignature(signature);
        // Treat any call to the global 'Symbol' function that is part of a const variable or readonly property
        // as a fresh unique symbol literal type.
        if ((returnType.flags & TypeFlags.ESSymbolLike) != 0 && isSymbolOrSymbolForCall(node))
        {
            return getESSymbolLikeTypeForNode(AstUtil.WalkUpParenthesizedExpressions(node.Parent));
        }
        if (AstUtil.IsCallExpression(node) && node.QuestionDotToken() == null && AstUtil.IsExpressionStatement(node.Parent) && (returnType.flags & TypeFlags.Void) != 0 && getTypePredicateOfSignature(signature) != null)
        {
            if (!AstUtil.IsDottedName(node.Expression()))
            {
                error(node.Expression(), Diagnostics.Assertions_require_the_call_target_to_be_an_identifier_or_qualified_name);
            }
            else if (getEffectsSignature(node) == null)
            {
                var diagnostic = error(node.Expression(), Diagnostics.Assertions_require_every_name_in_the_call_target_to_be_declared_with_an_explicit_type_annotation);
                getTypeOfDottedName(node.Expression(), diagnostic);
            }
        }
        return returnType;
    }

    internal void checkDeprecatedSignature(Signature sig, Node node)
    {
        if ((sig.flags & SignatureFlags.IsSignatureCandidateForOverloadFailure) != 0)
        {
            return;
        }
        if (sig.declaration != null && IsDeprecatedDeclaration(sig.declaration))
        {
            var suggestionNode = getDeprecatedSuggestionNode(node);
            var name = tryGetPropertyAccessOrIdentifierToString(AstUtil.GetInvokedExpression(node));
            addDeprecatedSuggestionWithSignature(suggestionNode, sig.declaration, name, signatureToString(sig));
        }
    }

    internal Diagnostic addDeprecatedSuggestionWithSignature(Node location, Node declaration, string deprecatedEntity, string signatureString)
    {
        var message = CoreUtil.IfElse(deprecatedEntity != "", Diagnostics.The_signature_0_of_1_is_deprecated, Diagnostics.X_0_is_deprecated);
        var diagnostic = NewDiagnosticForNode(location, message, signatureString, deprecatedEntity);
        return addDeprecatedSuggestionWorker([declaration], diagnostic);
    }

    internal bool isSymbolOrSymbolForCall(Node node)
    {
        if (!AstUtil.IsCallExpression(node))
        {
            return false;
        }
        var left = node.Expression();
        if (AstUtil.IsPropertyAccessExpression(left) && left.Name().Text() == "for")
        {
            left = left.Expression();
        }
        if (!AstUtil.IsIdentifier(left) || left.Text() != "Symbol")
        {
            return false;
        }
        // make sure `Symbol` is the global symbol
        var globalESSymbol = getGlobalESSymbolConstructorSymbolOrNil();
        if (globalESSymbol == null)
        {
            return false;
        }
        return globalESSymbol == resolveName(left, "Symbol", SymbolFlags.Value, null /*nameNotFoundMessage*/, false /*isUse*/, false);
    }

    /**
     * Resolve a signature of a given call-like expression.
     * @param node a call-like expression to try resolve a signature for
     * @param candidatesOutArray an array of signature to be filled in by the function. It is passed by signature help in the language service;
     *    the function will fill it up with appropriate candidate signatures
     * @return a signature of the call-like expression or undefined if one can't be found
     */
    internal Signature getResolvedSignature(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        ref var links = ref signatureLinks.Get(node);
        // If getResolvedSignature has already been called, we will have cached the resolvedSignature.
        // However, it is possible that either candidatesOutArray was not passed in the first time,
        // or that a different candidatesOutArray was passed in. Therefore, we need to redo the work
        // to correctly fill the candidatesOutArray.
        var cached = links.resolvedSignature;
        if (cached != null && cached != resolvingSignature && candidatesOutArray == null)
        {
            return cached;
        }
        var saveResolutionStart = resolutionStart;
        if (cached == null)
        {
            // If we haven't already done so, temporarily reset the resolution stack. This allows us to
            // handle "inverted" situations where, for example, an API client asks for the type of a symbol
            // containined in a function call argument whose contextual type depends on the symbol itself
            // through resolution of the containing function call. By resetting the resolution stack we'll
            // retry the symbol type resolution with the resolvingSignature marker in place to suppress
            // the contextual type circularity.
            resolutionStart = len(typeResolutions);
        }
        links.resolvedSignature = resolvingSignature;
        var result = resolveSignature(node, candidatesOutArray, checkMode);
        resolutionStart = saveResolutionStart;
        // When CheckMode.SkipGenericFunctions is set we use resolvingSignature to indicate that call
        // resolution should be deferred.
        if (result != resolvingSignature)
        {
            // if the signature resolution originated on a node that itself depends on the contextual type
            // then it's possible that the resolved signature might not be the same as the one that would be computed in source order
            // since resolving such signature leads to resolving the potential outer signature, its arguments and thus the very same signature
            // it's possible that this inner resolution sets the resolvedSignature first.
            // In such a case we ignore the local result and reuse the correct one that was cached.
            if (links.resolvedSignature != resolvingSignature)
            {
                result = links.resolvedSignature;
            }
            // If signature resolution originated in control flow type analysis (for example to compute the
            // assigned type in a flow assignment) we don't cache the result as it may be based on temporary
            // types from the control flow analysis.
            if (len(flowLoopStack) == 0)
            {
                links.resolvedSignature = result;
            }
            else
            {
                links.resolvedSignature = cached;
            }
        }
        return result;
    }

    internal Signature resolveSignature(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        switch (node.Kind)
        {
            case Kind.CallExpression:
                return resolveCallExpression(node, candidatesOutArray, checkMode);
            case Kind.NewExpression:
                return resolveNewExpression(node, candidatesOutArray, checkMode);
            case Kind.TaggedTemplateExpression:
                return resolveTaggedTemplateExpression(node, candidatesOutArray, checkMode);
            case Kind.Decorator:
                return resolveDecorator(node, candidatesOutArray, checkMode);
            case Kind.JsxOpeningFragment:
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
                return resolveJsxOpeningLikeElement(node, candidatesOutArray, checkMode);
            case Kind.BinaryExpression:
                return resolveInstanceofExpression(node, candidatesOutArray, checkMode);
        }
        throw new InvalidOperationException("Unhandled case in resolveSignature");
    }
}

public sealed partial class Checker
{
    internal Signature resolveCallExpression(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        if (node.Expression().Kind == Kind.SuperKeyword)
        {
            var superType = checkSuperExpression(node.Expression());
            if (IsTypeAny(superType))
            {
                foreach (var arg in node.Arguments() ?? [])
                {
                    // Still visit arguments so they get marked for visibility, etc
                    checkExpression(arg);
                }
                return anySignature;
            }
            if (!isErrorType(superType))
            {
                // In super call, the candidate signatures are the matching arity signatures of the base constructor function instantiated
                // with the type arguments specified in the extends clause.
                var baseTypeNode = AstUtil.GetClassExtendsHeritageElement(AstUtil.GetContainingClass(node));
                if (baseTypeNode != null)
                {
                    var baseConstructors = getInstantiatedConstructorsForTypeArguments(superType, baseTypeNode.TypeArguments(), baseTypeNode);
                    return resolveCall(node, baseConstructors, candidatesOutArray, checkMode, SignatureFlags.None, null);
                }
            }
            return resolveUntypedCall(node);
        }
        if (AstUtil.IsImportCall(node))
        {
            return resolveUntypedCall(node);
        }
        SignatureFlags callChainFlags;
        var funcType = checkExpression(node.Expression());
        if (isCallChain(node))
        {
            var nonOptionalType = getOptionalExpressionType(funcType, node.Expression());
            if (nonOptionalType == funcType)
            {
                callChainFlags = SignatureFlags.None;
            }
            else if (AstUtil.IsOutermostOptionalChain(node))
            {
                callChainFlags = SignatureFlags.IsOuterCallChain;
            }
            else
            {
                callChainFlags = SignatureFlags.IsInnerCallChain;
            }
            funcType = nonOptionalType;
        }
        else
        {
            callChainFlags = SignatureFlags.None;
        }
        funcType = checkNonNullTypeWithReporter(funcType, node.Expression(), static (c, node, facts) => c.reportCannotInvokePossiblyNullOrUndefinedError(node, facts));
        if (funcType == silentNeverType)
        {
            return silentNeverSignature;
        }
        var apparentType = getApparentType(funcType);
        if (isErrorType(apparentType))
        {
            // Another error has already been reported
            return resolveErrorCall(node);
        }
        // Technically, this signatures list may be incomplete. We are taking the apparent type,
        // but we are not including call signatures that may have been added to the Object or
        // Function interface, since they have none by default. This is a bit of a leap of faith
        // that the user will not add any.
        var callSignatures = getSignaturesOfType(apparentType, SignatureKind.Call);
        var numConstructSignatures = len(getSignaturesOfType(apparentType, SignatureKind.Construct));
        // TS 1.0 Spec: 4.12
        // In an untyped function call no TypeArgs are permitted, Args can be any argument list, no contextual
        // types are provided for the argument expressions, and the result is always of type Any.
        if (isUntypedFunctionCall(funcType, apparentType, len(callSignatures), numConstructSignatures))
        {
            // The unknownType indicates that an error already occurred (and was reported).  No
            // need to report another error in this case.
            if (!isErrorType(funcType) && node.TypeArguments() != null)
            {
                error(node, Diagnostics.Untyped_function_calls_may_not_accept_type_arguments);
            }
            return resolveUntypedCall(node);
        }
        // If FuncExpr's apparent type(section 3.8.1) is a function type, the call is a typed function call.
        // TypeScript employs overload resolution in typed function calls in order to support functions
        // with multiple call signatures.
        if (len(callSignatures) == 0)
        {
            if (numConstructSignatures != 0)
            {
                error(node, Diagnostics.Value_of_type_0_is_not_callable_Did_you_mean_to_include_new, TypeToString(funcType));
            }
            else
            {
                Diagnostic relatedInformation = null;
                if (len(node.Arguments()) == 1)
                {
                    var text = AstUtil.GetSourceFileOfNode(node).Text();
                    var options = new SkipTriviaOptions { StopAfterLineBreak = true };
                    if (StringUtil.IsLineBreak(text[ScannerUtil.SkipTriviaEx(text, node.Expression().End(), options) - 1]))
                    {
                        relatedInformation = createDiagnosticForNode(node.Expression(), Diagnostics.Are_you_missing_a_semicolon);
                    }
                }
                invocationError(node.Expression(), apparentType, SignatureKind.Call, relatedInformation);
            }
            return resolveErrorCall(node);
        }
        // When a call to a generic function is an argument to an outer call to a generic function for which
        // inference is in process, we have a choice to make. If the inner call relies on inferences made from
        // its contextual type to its return type, deferring the inner call processing allows the best possible
        // contextual type to accumulate. But if the outer call relies on inferences made from the return type of
        // the inner call, the inner call should be processed early. There's no sure way to know which choice is
        // right (only a full unification algorithm can determine that), so we resort to the following heuristic:
        // If no type arguments are specified in the inner call and at least one call signature is generic and
        // returns a function type, we choose to defer processing. This narrowly permits function composition
        // operators to flow inferences through return types, but otherwise processes calls right away. We
        // use the resolvingSignature singleton to indicate that we deferred processing. This result will be
        // propagated out and eventually turned into silentNeverType (a type that is assignable to anything and
        // from which we never make inferences).
        if ((checkMode & CheckMode.SkipGenericFunctions) != 0 && len(node.TypeArguments()) == 0 && CoreUtil.Some(callSignatures, isGenericFunctionReturningFunction))
        {
            skippedGenericFunction(node, checkMode);
            return resolvingSignature;
        }
        return resolveCall(node, callSignatures, candidatesOutArray, checkMode, callChainFlags, null);
    }

    internal Signature resolveNewExpression(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        var expressionType = checkNonNullExpression(node.Expression());
        if (expressionType == silentNeverType)
        {
            return silentNeverSignature;
        }
        // If expressionType's apparent type(section 3.8.1) is an object type with one or
        // more construct signatures, the expression is processed in the same manner as a
        // function call, but using the construct signatures as the initial set of candidate
        // signatures for overload resolution. The result type of the function call becomes
        // the result type of the operation.
        expressionType = getApparentType(expressionType);
        if (isErrorType(expressionType))
        {
            // Another error has already been reported
            return resolveErrorCall(node);
        }
        // TS 1.0 spec: 4.11
        // If expressionType is of type Any, Args can be any argument
        // list and the result of the operation is of type Any.
        if (IsTypeAny(expressionType))
        {
            if (len(node.TypeArguments()) != 0)
            {
                error(node, Diagnostics.Untyped_function_calls_may_not_accept_type_arguments);
            }
            return resolveUntypedCall(node);
        }
        // Technically, this signatures list may be incomplete. We are taking the apparent type,
        // but we are not including construct signatures that may have been added to the Object or
        // Function interface, since they have none by default. This is a bit of a leap of faith
        // that the user will not add any.
        var constructSignatures = getSignaturesOfType(expressionType, SignatureKind.Construct);
        if (len(constructSignatures) != 0)
        {
            var accessibilityError = getConstructorAccessibilityError(node, constructSignatures, ModifierFlags.NonPublicAccessibilityModifier);
            if (accessibilityError != null)
            {
                if ((accessibilityError.kind & ModifierFlags.Private) != 0)
                {
                    error(node, Diagnostics.Constructor_of_class_0_is_private_and_only_accessible_within_the_class_declaration, TypeToString(accessibilityError.declaringClass));
                }
                if ((accessibilityError.kind & ModifierFlags.Protected) != 0)
                {
                    error(node, Diagnostics.Constructor_of_class_0_is_protected_and_only_accessible_within_the_class_declaration, TypeToString(accessibilityError.declaringClass));
                }
                return resolveErrorCall(node);
            }
            // If the expression is a class of abstract type, or an abstract construct signature,
            // then it cannot be instantiated.
            // In the case of a merged class-module or class-interface declaration,
            // only the class declaration node will have the Abstract flag set.
            if (someSignature(constructSignatures, sig => (sig.flags & SignatureFlags.Abstract) != 0))
            {
                error(node, Diagnostics.Cannot_create_an_instance_of_an_abstract_class);
                return resolveErrorCall(node);
            }
            if (expressionType.symbol != null)
            {
                var valueDecl = AstUtil.GetClassLikeDeclarationOfSymbol(expressionType.symbol);
                if (valueDecl != null && AstUtil.HasModifier(valueDecl, ModifierFlags.Abstract))
                {
                    error(node, Diagnostics.Cannot_create_an_instance_of_an_abstract_class);
                    return resolveErrorCall(node);
                }
            }
            return resolveCall(node, constructSignatures, candidatesOutArray, checkMode, SignatureFlags.None, null);
        }
        // If expressionType's apparent type is an object type with no construct signatures but
        // one or more call signatures, the expression is processed as a function call. A compile-time
        // error occurs if the result of the function call is not Void. The type of the result of the
        // operation is Any. It is an error to have a Void this type.
        var callSignatures = getSignaturesOfType(expressionType, SignatureKind.Call);
        if (len(callSignatures) != 0)
        {
            var signature = resolveCall(node, callSignatures, candidatesOutArray, checkMode, SignatureFlags.None, null);
            if (!noImplicitAny)
            {
                if (signature.declaration != null && getReturnTypeOfSignature(signature) != voidType)
                {
                    error(node, Diagnostics.Only_a_void_function_can_be_called_with_the_new_keyword);
                }
                if (getThisTypeOfSignature(signature) == voidType)
                {
                    error(node, Diagnostics.A_function_that_is_called_with_the_new_keyword_cannot_have_a_this_type_that_is_void);
                }
            }
            return signature;
        }
        invocationError(node.Expression(), expressionType, SignatureKind.Construct, null);
        return resolveErrorCall(node);
    }

    internal constructorAccessibilityError getConstructorAccessibilityError(Node node, Signature[] signatures, ModifierFlags modifiersMask)
    {
        foreach (var signature in signatures ?? [])
        {
            if (signature.declaration == null)
            {
                continue;
            }
            var declaration = signature.declaration;
            var modifiers = getSelectedModifierFlags(declaration, modifiersMask);
            // (1) Public constructors and (2) constructor functions are always accessible.
            if (modifiers == 0 || !AstUtil.IsConstructorDeclaration(declaration))
            {
                continue;
            }
            var declaringClassDeclaration = AstUtil.GetClassLikeDeclarationOfSymbol(declaration.Parent.Symbol());
            // A private or protected constructor can only be instantiated within its own class (or a subclass, for protected)
            if (!isNodeWithinClass(node, declaringClassDeclaration))
            {
                var containingClass = AstUtil.GetContainingClass(node);
                if (containingClass != null && (modifiers & ModifierFlags.Protected) != 0)
                {
                    var containingType = getTypeOfNode(containingClass);
                    if (typeHasProtectedAccessibleBase(declaration.Parent.Symbol(), containingType))
                    {
                        continue;
                    }
                }
                return new constructorAccessibilityError
                {
                    kind = modifiers,
                    declaringClass = getDeclaredTypeOfSymbol(declaration.Parent.Symbol()),
                };
            }
        }
        return null;
    }

    internal bool typeHasProtectedAccessibleBase(Symbol target, Type t)
    {
        var baseTypes = getBaseTypes(getTargetType(t));
        if (len(baseTypes) == 0)
        {
            return false;
        }
        var firstBase = baseTypes[0];
        if ((firstBase.flags & TypeFlags.Intersection) != 0)
        {
            var types = firstBase.AsIntersectionType().types;
            var (mixinFlags, _) = findMixins(types);
            var members = firstBase.Types();
            for (var i = 0; i < members.Length; i++)
            {
                var intersectionMember = members[i];
                // We want to ignore mixin ctors
                if (!mixinFlags[i])
                {
                    if ((intersectionMember.objectFlags & (ObjectFlags.Class | ObjectFlags.Interface)) != 0)
                    {
                        if (intersectionMember.symbol == target)
                        {
                            return true;
                        }
                        if (typeHasProtectedAccessibleBase(target, intersectionMember))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }
        if (firstBase.symbol == target)
        {
            return true;
        }
        return typeHasProtectedAccessibleBase(target, firstBase);
    }
}

public static partial class CheckerUtil
{
    internal static bool someSignature(Signature[] signatures, Func<Signature, bool> f)
    {
        foreach (var sig in signatures ?? [])
        {
            if (sig.getComposite() != null && sig.getComposite().isUnion && CoreUtil.Some(sig.getComposite().signatures, f) || sig.getComposite() == null && f(sig))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal Signature resolveTaggedTemplateExpression(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        var tag = node.AsTaggedTemplateExpression().Tag;
        var tagType = checkExpression(tag);
        var apparentType = getApparentType(tagType);
        if (isErrorType(apparentType))
        {
            // Another error has already been reported
            return resolveErrorCall(node);
        }
        var callSignatures = getSignaturesOfType(apparentType, SignatureKind.Call);
        var numConstructSignatures = len(getSignaturesOfType(apparentType, SignatureKind.Construct));
        if (isUntypedFunctionCall(tagType, apparentType, len(callSignatures), numConstructSignatures))
        {
            return resolveUntypedCall(node);
        }
        if (len(callSignatures) == 0)
        {
            if (AstUtil.IsArrayLiteralExpression(node.Parent))
            {
                error(tag, Diagnostics.It_is_likely_that_you_are_missing_a_comma_to_separate_these_two_template_expressions_They_form_a_tagged_template_expression_which_cannot_be_invoked);
                return resolveErrorCall(node);
            }
            invocationError(tag, apparentType, SignatureKind.Call, null);
            return resolveErrorCall(node);
        }
        return resolveCall(node, callSignatures, candidatesOutArray, checkMode, SignatureFlags.None, null);
    }

    internal Signature resolveDecorator(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        if (!AstUtil.CanHaveDecorators(node.Parent))
        {
            return resolveErrorCall(node);
        }
        var funcType = checkExpression(node.Expression());
        var apparentType = getApparentType(funcType);
        if (isErrorType(apparentType))
        {
            return resolveErrorCall(node);
        }
        var callSignatures = getSignaturesOfType(apparentType, SignatureKind.Call);
        var numConstructSignatures = len(getSignaturesOfType(apparentType, SignatureKind.Construct));
        if (isUntypedFunctionCall(funcType, apparentType, len(callSignatures), numConstructSignatures))
        {
            return resolveUntypedCall(node);
        }
        if (isPotentiallyUncalledDecorator(node, callSignatures) && !AstUtil.IsParenthesizedExpression(node.Expression()))
        {
            var nodeStr = ScannerUtil.GetTextOfNode(node.Expression());
            error(node, Diagnostics.X_0_accepts_too_few_arguments_to_be_used_as_a_decorator_here_Did_you_mean_to_call_it_first_and_write_0, nodeStr);
            return resolveErrorCall(node);
        }
        var headMessage = getDiagnosticHeadMessageForDecoratorResolution(node);
        if (len(callSignatures) == 0)
        {
            var diag = AstUtil.NewDiagnosticChain(invocationErrorDetails(node.Expression(), apparentType, SignatureKind.Call), headMessage);
            diag = addDiagnostic(diag);
            invocationErrorRecovery(apparentType, SignatureKind.Call, diag);
            return resolveErrorCall(node);
        }
        var decoratorSignature = getDecoratorCallSignature(node);
        if (decoratorSignature == null)
        {
            return resolveErrorCall(node);
        }
        return resolveCall(node, callSignatures, candidatesOutArray, checkMode, SignatureFlags.None, headMessage);
    }

    // Sometimes, we have a decorator that could accept zero arguments,
    // but is receiving too many arguments as part of the decorator invocation.
    // In those cases, a user may have meant to *call* the expression before using it as a decorator.
    internal bool isPotentiallyUncalledDecorator(Node decorator, Signature[] signatures) =>
        len(signatures) != 0 && CoreUtil.Every(signatures, sig =>
            sig.minArgumentCount == 0 && !signatureHasRestParameter(sig) && len(sig.parameters) < getDecoratorArgumentCount(decorator, sig));

    // Gets the localized diagnostic head message to use for errors when resolving a decorator as a call expression.
    internal Message getDiagnosticHeadMessageForDecoratorResolution(Node node)
    {
        switch (node.Parent.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return Diagnostics.Unable_to_resolve_signature_of_class_decorator_when_called_as_an_expression;
            case Kind.Parameter:
                return Diagnostics.Unable_to_resolve_signature_of_parameter_decorator_when_called_as_an_expression;
            case Kind.PropertyDeclaration:
                return Diagnostics.Unable_to_resolve_signature_of_property_decorator_when_called_as_an_expression;
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return Diagnostics.Unable_to_resolve_signature_of_method_decorator_when_called_as_an_expression;
        }
        throw new InvalidOperationException("Unhandled case in getDiagnosticHeadMessageForDecoratorResolution");
    }

    internal Signature resolveInstanceofExpression(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        // if rightType is an object type with a custom `[Symbol.hasInstance]` method, then it is potentially
        // valid on the right-hand side of the `instanceof` operator. This allows normal `object` types to
        // participate in `instanceof`, as per Step 2 of https://tc39.es/ecma262/#sec-instanceofoperator.
        var right = node.AsBinaryExpression().Right;
        var rightType = checkExpression(right);
        if (!IsTypeAny(rightType))
        {
            var hasInstanceMethodType = getSymbolHasInstanceMethodOfObjectType(rightType);
            if (hasInstanceMethodType != null)
            {
                var apparentType = getApparentType(hasInstanceMethodType);
                if (isErrorType(apparentType))
                {
                    return resolveErrorCall(node);
                }
                var callSignatures = getSignaturesOfType(apparentType, SignatureKind.Call);
                var constructSignatures = getSignaturesOfType(apparentType, SignatureKind.Construct);
                if (isUntypedFunctionCall(hasInstanceMethodType, apparentType, len(callSignatures), len(constructSignatures)))
                {
                    return resolveUntypedCall(node);
                }
                if (len(callSignatures) != 0)
                {
                    return resolveCall(node, callSignatures, candidatesOutArray, checkMode, SignatureFlags.None, null);
                }
            }
            else if (!(typeHasCallOrConstructSignatures(rightType) || isTypeSubtypeOf(rightType, globalFunctionType)))
            {
                error(right, Diagnostics.The_right_hand_side_of_an_instanceof_expression_must_be_either_of_type_any_a_class_function_or_other_type_assignable_to_the_Function_interface_type_or_an_object_type_with_a_Symbol_hasInstance_method);
                return resolveErrorCall(node);
            }
        }
        // fall back to a default signature
        return anySignature;
    }
}

public sealed partial class Checker
{
    internal Signature resolveCall(Node node, Signature[] signatures, List<Signature> candidatesOutArray, CheckMode checkMode, SignatureFlags callChainFlags, Message headMessage)
    {
        var isTaggedTemplate = node.Kind == Kind.TaggedTemplateExpression;
        var isDecorator = node.Kind == Kind.Decorator;
        var isJsxOpeningOrSelfClosingElement = AstUtil.IsJsxOpeningLikeElement(node);
        var isInstanceof = node.Kind == Kind.BinaryExpression;
        var reportErrors = !isInferencePartiallyBlocked && candidatesOutArray == null;
        var s = new CallState();
        s.node = node;
        if (!isDecorator && !isInstanceof && !isSuperCall(node) && !AstUtil.IsJsxOpeningFragment(node))
        {
            s.typeArguments = node.TypeArguments();
            // We already perform checking on the type arguments on the class declaration itself.
            if (isTaggedTemplate || isJsxOpeningOrSelfClosingElement || node.Expression().Kind != Kind.SuperKeyword)
            {
                checkSourceElements(s.typeArguments);
            }
        }
        s.candidates = reorderCandidates(signatures, callChainFlags);
        var result = resolveCallWithCandidates(ref s, signatures, candidatesOutArray, checkMode, headMessage, reportErrors);
        releaseCandidates(s.candidates);
        return result;
    }

    // C#-only: the rest of Go's resolveCall. s.candidates is borrowed until it returns.
    private Signature resolveCallWithCandidates(ref CallState s, Signature[] signatures, List<Signature> candidatesOutArray, CheckMode checkMode, Message headMessage, bool reportErrors)
    {
        var node = s.node;
        if (candidatesOutArray != null)
        {
            // Go: *candidatesOutArray = s.candidates (shares the backing array; resynced below after chooseOverload).
            candidatesOutArray.Clear();
            candidatesOutArray.AddRange(s.candidates);
        }

        if (len(s.candidates) == 0)
        {
            // In Strada we would error here, but no known repro doesn't have at least
            // one other error in this codepath. Just return instead. See #54442
            return unknownSignature;
        }

        s.args = getEffectiveCallArguments(node);
        // The excludeArgument array contains true for each context sensitive argument (an argument
        // is context sensitive it is susceptible to a one-time permanent contextual typing).
        //
        // The idea is that we will perform type argument inference & assignability checking once
        // without using the susceptible parameters that are functions, and once more for those
        // parameters, contextually typing each as we go along.
        //
        // For a tagged template, then the first argument be 'undefined' if necessary because it
        // represents a TemplateStringsArray.
        //
        // For a decorator, no arguments are susceptible to contextual typing due to the fact
        // decorators are applied to a declaration by the emitter, and not to an expression.
        s.isSingleNonGenericCandidate = len(s.candidates) == 1 && len(s.candidates[0].TypeParameters()) == 0;
        if (node.Kind != Kind.Decorator && !s.isSingleNonGenericCandidate && CoreUtil.Some(s.args, this, static (c, a) => c.isContextSensitive(a)))
        {
            s.argCheckMode = CheckMode.SkipContextSensitive;
        }
        else
        {
            s.argCheckMode = CheckMode.Normal;
        }
        // The following variables are captured and modified by calls to chooseOverload.
        // If overload resolution or type argument inference fails, we want to report the
        // best error possible. The best error is one which says that an argument was not
        // assignable to a parameter. This implies that everything else about the overload
        // was fine. So if there is any overload that is only incorrect because of an
        // argument, we will report an error on that one.
        //
        //     function foo(s: string): void;
        //     function foo(n: number): void; // Report argument error on this overload
        //     function foo(): void;
        //     foo(true);
        //
        // If none of the overloads even made it that far, there are two possibilities.
        // There was a problem with type arguments for some overload, in which case
        // report an error on that. Or none of the overloads even had correct arity,
        // in which case give an arity error.
        //
        //     function foo<T extends string>(x: T): void; // Report type argument error
        //     function foo(): void;
        //     foo<number>(0);
        //
        // If we are in signature help, a trailing comma indicates that we intend to provide another argument,
        // so we will only accept overloads with arity at least 1 higher than the current number of provided arguments.
        s.signatureHelpTrailingComma = (checkMode & CheckMode.IsForSignatureHelp) != 0 && AstUtil.IsCallExpression(node) && node.ArgumentList().HasTrailingComma();
        // Section 4.12.1:
        // if the candidate list contains one or more signatures for which the type of each argument
        // expression is a subtype of each corresponding parameter type, the return type of the first
        // of those signatures becomes the return type of the function call.
        // Otherwise, the return type of the first signature in the candidate list becomes the return
        // type of the function call.
        //
        // Whether the call is an error is determined by assignability of the arguments. The subtype pass
        // is just important for choosing the best signature. So in the case where there is only one
        // signature, the subtype pass is useless. So skipping it is an optimization.
        Signature result = null;
        s.recursiveResolution = callResolutionStack != null && callResolutionStack.Contains(s.node);
        (callResolutionStack ??= new()).Add(s.node);
        if (len(s.candidates) > 1)
        {
            result = chooseOverload(ref s, subtypeRelation);
        }
        if (result == null)
        {
            result = chooseOverload(ref s, assignableRelation);
        }
        callResolutionStack.RemoveAt(callResolutionStack.Count - 1);
        if (candidatesOutArray != null)
        {
            // Go: chooseOverload writes s.candidates[i], which the caller's slice aliases.
            candidatesOutArray.Clear();
            candidatesOutArray.AddRange(s.candidates);
        }
        if (result != null)
        {
            return result;
        }
        var failedCandidates = s.candidates.ToArray();
        result = getCandidateForOverloadFailure(s.node, failedCandidates, s.args, candidatesOutArray != null, checkMode);
        if (candidatesOutArray != null)
        {
            // Go: pickLongestCandidateSignature writes candidates[bestIndex], which the caller's slice aliases.
            candidatesOutArray.Clear();
            candidatesOutArray.AddRange(failedCandidates);
        }
        // Preemptively cache the result; getResolvedSignature will do this after we return, but
        // we need to ensure that the result is present for the error checks below so that if
        // this signature is encountered again, we handle the circularity (rather than producing a
        // different result which may produce no errors and assert). Callers of getResolvedSignature
        // don't hit this issue because they only observe this result after it's had a chance to
        // be cached, but the error reporting code below executes before getResolvedSignature sets
        // resolvedSignature.
        signatureLinks.Get(node).resolvedSignature = result;
        // No signatures were applicable. Now report errors based on the last applicable signature with
        // no arguments excluded from assignability checks.
        // If candidate is undefined, it means that no candidates had a suitable arity. In that case,
        // skip the checkApplicableSignature check.
        if (reportErrors)
        {
            // If the call expression is a synthetic call to a `[Symbol.hasInstance]` method then we will produce a head
            // message when reporting diagnostics that explains how we got to `right[Symbol.hasInstance](left)` from
            // `left instanceof right`, as it pertains to "Argument" related messages reported for the call.
            if (headMessage == null && node.Kind == Kind.BinaryExpression)
            {
                headMessage = Diagnostics.The_left_hand_side_of_an_instanceof_expression_must_be_assignable_to_the_first_argument_of_the_right_hand_side_s_Symbol_hasInstance_method;
            }
            reportCallResolutionErrors(node, ref s, signatures, headMessage);
        }
        return result;
    }

    // C#-only: the lists of reorderCandidates that nobody uses now.
    private readonly System.Collections.Generic.Stack<List<Signature>> freeCandidateLists = new();

    private void releaseCandidates(List<Signature> candidates)
    {
        candidates.Clear();
        freeCandidateLists.Push(candidates);
    }

    // The result is borrowed: give it to releaseCandidates. Go allocates it for each call.
    private List<Signature> reorderCandidates(Signature[] signatures, SignatureFlags callChainFlags)
    {
        Node lastParent = null;
        Symbol lastSymbol = null;
        var index = 0;
        var cutoffIndex = 0;
        var spliceIndex = 0;
        var specializedIndex = -1;
        if (!freeCandidateLists.TryPop(out var result)) result = [];
        foreach (var sig in signatures ?? [])
        {
            var signature = sig;
            Symbol symbol = null;
            Node parent = null;
            if (signature.declaration != null)
            {
                symbol = getSymbolOfDeclaration(signature.declaration);
                parent = signature.declaration.Parent;
            }
            if (lastSymbol == null || symbol == lastSymbol)
            {
                if (lastParent != null && parent == lastParent)
                {
                    index = index + 1;
                }
                else
                {
                    lastParent = parent;
                    index = cutoffIndex;
                }
            }
            else
            {
                // current declaration belongs to a different symbol
                // set cutoffIndex so re-orderings in the future won't change result set from 0 to cutoffIndex
                index = result.Count;
                cutoffIndex = result.Count;
                lastParent = parent;
            }
            lastSymbol = symbol;
            // specialized signatures always need to be placed before non-specialized signatures regardless
            // of the cutoff position; see GH#1133
            if (signatureHasLiteralTypes(signature))
            {
                specializedIndex++;
                spliceIndex = specializedIndex;
                // The cutoff index always needs to be greater than or equal to the specialized signature index
                // in order to prevent non-specialized signatures from being added before a specialized
                // signature.
                cutoffIndex++;
            }
            else
            {
                spliceIndex = index;
            }
            if (callChainFlags != 0)
            {
                signature = getOptionalCallSignature(signature, callChainFlags);
            }
            result.Insert(spliceIndex, signature);
        }
        return result;
    }
}

public static partial class CheckerUtil
{
    internal static bool signatureHasLiteralTypes(Signature s) => (s.flags & SignatureFlags.HasLiteralTypes) != 0;
}

public sealed partial class Checker
{
    internal Signature getOptionalCallSignature(Signature signature, SignatureFlags callChainFlags)
    {
        if ((signature.flags & SignatureFlags.CallChainFlags) == callChainFlags)
        {
            return signature;
        }
        var key = new CachedSignatureKey { sig = signature, key = CoreUtil.IfElse(callChainFlags == SignatureFlags.IsInnerCallChain, SignatureKeyInner, SignatureKeyOuter) };
        var cached = cachedSignatures.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var result = cloneSignature(signature);
        result.flags |= callChainFlags;
        cachedSignatures[key] = result;
        return result;
    }

    internal Signature chooseOverload(ref CallState s, Relation relation)
    {
        s.candidatesForArgumentError = null;
        s.candidateForArgumentArityError = null;
        s.candidateForTypeArgumentError = null;
        if (s.isSingleNonGenericCandidate)
        {
            var candidate = s.candidates[0];
            if (len(s.typeArguments) != 0 || !hasCorrectArity(s.node, s.args, candidate, s.signatureHelpTrailingComma))
            {
                return null;
            }
            if (!isSignatureApplicable(s.node, s.args, candidate, relation, CheckMode.Normal, false /*reportErrors*/, null /*diagnosticOutput*/))
            {
                s.candidatesForArgumentError = [candidate];
                return null;
            }
            return candidate;
        }
        for (var candidateIndex = 0; candidateIndex < s.candidates.Count; candidateIndex++)
        {
            var candidate = s.candidates[candidateIndex];
            if (!hasCorrectTypeArgumentArity(candidate, s.typeArguments) || !hasCorrectArity(s.node, s.args, candidate, s.signatureHelpTrailingComma))
            {
                continue;
            }
            Signature checkCandidate;
            InferenceContext inferenceContext = null;
            if (len(candidate.TypeParameters()) != 0)
            {
                Type[] typeArgumentTypes;
                if (len(s.typeArguments) != 0)
                {
                    typeArgumentTypes = checkTypeArguments(candidate, s.typeArguments, false /*reportErrors*/, null);
                    if (typeArgumentTypes == null)
                    {
                        s.candidateForTypeArgumentError = candidate;
                        continue;
                    }
                }
                else
                {
                    // When we are recursively resolving a call with a single candidate, we skip constraints checks during
                    // type inference to avoid circularity errors. For example, see #64192.
                    var inferenceFlags = CoreUtil.IfElse(s.recursiveResolution && len(s.candidates) == 1, InferenceFlags.NoConstraintChecks, InferenceFlags.None) |
                        CoreUtil.IfElse(AstUtil.IsInJSFile(s.node), InferenceFlags.AnyDefault, InferenceFlags.None);
                    inferenceContext = newInferenceContext(candidate.TypeParameters(), candidate, inferenceFlags /*flags*/, null);
                    typeArgumentTypes = inferTypeArguments(s.node, candidate, s.args, s.argCheckMode | CheckMode.SkipGenericFunctions, inferenceContext);
                    if ((inferenceContext.flags & InferenceFlags.SkippedGenericFunction) != 0)
                    {
                        s.argCheckMode |= CheckMode.SkipGenericFunctions;
                    }
                }
                Type[] inferredTypeParameters = null;
                if (inferenceContext != null)
                {
                    inferredTypeParameters = inferenceContext.inferredTypeParameters;
                }
                checkCandidate = getSignatureInstantiation(candidate, typeArgumentTypes, AstUtil.IsInJSFile(candidate.declaration), inferredTypeParameters);
                // If the original signature has a generic rest type, instantiation may produce a
                // signature with different arity and we need to perform another arity check.
                if (getNonArrayRestType(candidate) != null && !hasCorrectArity(s.node, s.args, checkCandidate, s.signatureHelpTrailingComma))
                {
                    s.candidateForArgumentArityError = checkCandidate;
                    continue;
                }
            }
            else
            {
                checkCandidate = candidate;
            }
            if (!isSignatureApplicable(s.node, s.args, checkCandidate, relation, s.argCheckMode, false /*reportErrors*/, null /*diagnosticOutput*/))
            {
                // Give preference to error candidates that have no rest parameters (as they are more specific)
                (s.candidatesForArgumentError ??= new()).Add(checkCandidate);
                continue;
            }
            if (s.argCheckMode != 0)
            {
                // If one or more context sensitive arguments were excluded, we start including
                // them now (and keeping do so for any subsequent candidates) and perform a second
                // round of type inference and applicability checking for this particular candidate.
                s.argCheckMode = CheckMode.Normal;
                if (inferenceContext != null)
                {
                    var typeArgumentTypes = inferTypeArguments(s.node, candidate, s.args, s.argCheckMode, inferenceContext);
                    checkCandidate = getSignatureInstantiation(candidate, typeArgumentTypes, AstUtil.IsInJSFile(candidate.declaration), inferenceContext.inferredTypeParameters);
                    // If the original signature has a generic rest type, instantiation may produce a
                    // signature with different arity and we need to perform another arity check.
                    if (getNonArrayRestType(candidate) != null && !hasCorrectArity(s.node, s.args, checkCandidate, s.signatureHelpTrailingComma))
                    {
                        s.candidateForArgumentArityError = checkCandidate;
                        continue;
                    }
                }
                if (!isSignatureApplicable(s.node, s.args, checkCandidate, relation, s.argCheckMode, false /*reportErrors*/, null /*diagnosticOutput*/))
                {
                    // Give preference to error candidates that have no rest parameters (as they are more specific)
                    (s.candidatesForArgumentError ??= new()).Add(checkCandidate);
                    continue;
                }
            }
            s.candidates[candidateIndex] = checkCandidate;
            return checkCandidate;
        }
        return null;
    }

    internal bool hasCorrectArity(Node node, Node[] args, Signature signature, bool signatureHelpTrailingComma)
    {
        if (AstUtil.IsJsxOpeningFragment(node))
        {
            return true;
        }
        int argCount;
        var callIsIncomplete = false;
        // In incomplete call we want to be lenient when we have too few arguments
        var effectiveParameterCount = getParameterCount(signature);
        var effectiveMinimumArguments = getMinArgumentCount(signature);
        if (AstUtil.IsTaggedTemplateExpression(node))
        {
            argCount = len(args);
            var template = node.AsTaggedTemplateExpression().Template;
            if (AstUtil.IsTemplateExpression(template))
            {
                // If a tagged template expression lacks a tail literal, the call is incomplete.
                // Specifically, a template only can end in a TemplateTail or a Missing literal.
                var lastSpan = CoreUtil.LastOrNil(template.AsTemplateExpression().TemplateSpans.Nodes);
                // we should always have at least one span.
                callIsIncomplete = AstUtil.NodeIsMissing(lastSpan.AsTemplateSpan().Literal) || AstUtil.IsUnterminatedLiteral(lastSpan.AsTemplateSpan().Literal);
            }
            else
            {
                // If the template didn't end in a backtick, or its beginning occurred right prior to EOF,
                // then this might actually turn out to be a TemplateHead in the future;
                // so we consider the call to be incomplete.
                callIsIncomplete = AstUtil.IsUnterminatedLiteral(template);
            }
        }
        else if (AstUtil.IsDecorator(node))
        {
            argCount = getDecoratorArgumentCount(node, signature);
        }
        else if (AstUtil.IsBinaryExpression(node))
        {
            argCount = 1;
        }
        else if (AstUtil.IsJsxOpeningLikeElement(node))
        {
            callIsIncomplete = node.Attributes().End() == node.End();
            if (callIsIncomplete)
            {
                return true;
            }
            argCount = CoreUtil.IfElse(effectiveMinimumArguments == 0, len(args), 1);
            effectiveParameterCount = CoreUtil.IfElse(len(args) == 0, effectiveParameterCount, 1); // class may have argumentless ctor functions - still resolve ctor and compare vs props member type
            effectiveMinimumArguments = Math.Min(effectiveMinimumArguments, 1); // sfc may specify context argument - handled by framework and not typechecked
        }
        else if (AstUtil.IsNewExpression(node) && node.ArgumentList() == null)
        {
            // This only happens when we have something of the form: 'new C'
            return getMinArgumentCount(signature) == 0;
        }
        else
        {
            if (signatureHelpTrailingComma)
            {
                argCount = len(args) + 1;
            }
            else
            {
                argCount = len(args);
            }
            // If we are missing the close parenthesis, the call is incomplete.
            callIsIncomplete = node.ArgumentList().End() == node.End();
            // If a spread argument is present, check that it corresponds to a rest parameter or at least that it's in the valid range.
            var spreadArgIndex = getSpreadArgumentIndex(args);
            if (spreadArgIndex >= 0)
            {
                return spreadArgIndex >= getMinArgumentCount(signature) && (hasEffectiveRestParameter(signature) || spreadArgIndex < getParameterCount(signature));
            }
        }
        // Too many arguments implies incorrect arity.
        if (!hasEffectiveRestParameter(signature) && argCount > effectiveParameterCount)
        {
            return false;
        }
        // If the call is incomplete, we should skip the lower bound check.
        // JSX signatures can have extra parameters provided by the library which we don't check
        if (callIsIncomplete || argCount >= effectiveMinimumArguments)
        {
            return true;
        }
        for (var i = argCount; i < effectiveMinimumArguments; i++)
        {
            var t = getTypeAtPosition(signature, i);
            if ((filterType(t, acceptsVoid).flags & TypeFlags.Never) != 0)
            {
                return false;
            }
        }
        return true;
    }
}

public static partial class CheckerUtil
{
    internal static bool acceptsVoid(Type t) => (t.flags & TypeFlags.Void) != 0;
}

public sealed partial class Checker
{
    internal int getDecoratorArgumentCount(Node node, Signature signature)
    {
        if (compilerOptions.ExperimentalDecorators.IsTrue())
        {
            return getLegacyDecoratorArgumentCount(node, signature);
        }
        return Math.Min(Math.Max(getParameterCount(signature), 1), 2);
    }

    /**
     * Returns the argument count for a decorator node that works like a function invocation.
     */
    internal int getLegacyDecoratorArgumentCount(Node node, Signature signature)
    {
        switch (node.Parent.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return 1;
            case Kind.PropertyDeclaration:
                if (AstUtil.HasAccessorModifier(node.Parent))
                {
                    return 3;
                }
                return 2;
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                // For decorators with only two parameters we supply only two arguments
                if (getParameterCount(signature) <= 2)
                {
                    return 2;
                }
                return 3;
            case Kind.Parameter:
                return 3;
        }
        throw new InvalidOperationException("Unhandled case in getLegacyDecoratorArgumentCount");
    }

    internal bool hasCorrectTypeArgumentArity(Signature signature, Node[] typeArguments)
    {
        // If the user supplied type arguments, but the number of type arguments does not match
        // the declared number of type parameters, the call has an incorrect arity.
        var numTypeParameters = len(signature.TypeParameters());
        var minTypeArgumentCount = getMinTypeArgumentCount(signature.TypeParameters());
        return len(typeArguments) == 0 || len(typeArguments) >= minTypeArgumentCount && len(typeArguments) <= numTypeParameters;
    }

    internal Type[] checkTypeArguments(Signature signature, Node[] typeArgumentNodes, bool reportErrors, Message headMessage)
    {
        var isJavaScript = AstUtil.IsInJSFile(signature.declaration);
        var typeParameters = signature.TypeParameters();
        var typeArgumentTypes = fillMissingTypeArguments(CoreUtil.Map(typeArgumentNodes, this, static (c, n) => c.getTypeFromTypeNode(n)), typeParameters, getMinTypeArgumentCount(typeParameters), isJavaScript);
        TypeMapper mapper = null;
        for (var i = 0; i < len(typeArgumentNodes); i++)
        {
            Debug.Assert(typeParameters[i] != null, "Should not call checkTypeArguments with too many type arguments");
            var constraint = getConstraintOfTypeParameter(typeParameters[i]);
            if (constraint != null)
            {
                var typeArgumentHeadMessage = headMessage ?? Diagnostics.Type_0_does_not_satisfy_the_constraint_1;
                if (mapper == null)
                {
                    mapper = newTypeMapper(typeParameters, typeArgumentTypes);
                }
                var typeArgument = typeArgumentTypes[i];
                Node errorNode = null;
                if (reportErrors)
                {
                    errorNode = typeArgumentNodes[i];
                }
                var diags = new List<Diagnostic>();
                var instantiatedConstraint = getTypeWithThisArgument(instantiateType(constraint, mapper), typeArgument, false);
                if (!checkTypeAssignableToEx(typeArgument, instantiatedConstraint, errorNode, typeArgumentHeadMessage, diags))
                {
                    if (diags.Count != 0)
                    {
                        var diagnostic = diags[0];
                        if (headMessage != null)
                        {
                            diagnostic = AstUtil.NewDiagnosticChain(diagnostic, Diagnostics.Type_0_does_not_satisfy_the_constraint_1, typeToString(typeArgument, null), typeToString(instantiatedConstraint, null));
                        }
                        addDiagnostic(diagnostic);
                    }
                    return null;
                }
            }
        }
        return typeArgumentTypes;
    }
}

public sealed partial class Checker
{
    internal bool isSignatureApplicable(Node node, Node[] args, Signature signature, Relation relation, CheckMode checkMode, bool reportErrors, List<Diagnostic> diagnosticOutput)
    {
        if (AstUtil.IsJsxCallLike(node))
        {
            return checkApplicableSignatureForJsxCallLikeElement(node, signature, relation, checkMode, reportErrors, diagnosticOutput);
        }
        var thisType = getThisTypeOfSignature(signature);
        if (thisType != null && thisType != voidType && !(AstUtil.IsNewExpression(node) || AstUtil.IsCallExpression(node) && AstUtil.IsSuperProperty(node.Expression())))
        {
            // If the called expression is not of the form `x.f` or `x["f"]`, then sourceType = voidType
            // If the signature's 'this' type is voidType, then the check is skipped -- anything is compatible.
            // If the expression is a new expression or super call expression, then the check is skipped.
            var thisArgumentNode = getThisArgumentOfCall(node);
            var thisArgumentType = getThisArgumentType(thisArgumentNode);
            Node errorNode = null;
            if (reportErrors)
            {
                errorNode = thisArgumentNode;
                if (errorNode == null)
                {
                    errorNode = node;
                }
            }
            var thisHeadMessage = Diagnostics.The_this_context_of_type_0_is_not_assignable_to_method_s_this_of_type_1;
            if (!checkTypeRelatedToEx(thisArgumentType, thisType, relation, errorNode, thisHeadMessage, diagnosticOutput))
            {
                return false;
            }
        }
        var headMessage = Diagnostics.Argument_of_type_0_is_not_assignable_to_parameter_of_type_1;
        var restType = getNonArrayRestType(signature);
        int argCount;
        if (restType != null)
        {
            argCount = Math.Min(getParameterCount(signature) - 1, len(args));
        }
        else
        {
            argCount = len(args);
        }
        for (var i = 0; i < argCount; i++)
        {
            var arg = args[i];
            if (!AstUtil.IsOmittedExpression(arg))
            {
                var paramType = getTypeAtPosition(signature, i);
                var argType = checkExpressionWithContextualType(arg, paramType, null /*inferenceContext*/, checkMode);
                // If one or more arguments are still excluded (as indicated by CheckMode.SkipContextSensitive),
                // we obtain the regular type of any object literal arguments because we may not have inferred complete
                // parameter types yet and therefore excess property checks may yield false positives (see #17041).
                Type checkArgType;
                if ((checkMode & CheckMode.SkipContextSensitive) != 0)
                {
                    checkArgType = getRegularTypeOfObjectLiteral(argType);
                }
                else
                {
                    checkArgType = argType;
                }
                var effectiveCheckArgumentNode = getEffectiveCheckNode(arg);
                if (!checkTypeRelatedToAndOptionallyElaborate(checkArgType, paramType, relation, CoreUtil.IfElse(reportErrors, effectiveCheckArgumentNode, null), effectiveCheckArgumentNode, headMessage, diagnosticOutput))
                {
                    maybeAddMissingAwaitInfo(arg, checkArgType, paramType, relation, reportErrors, diagnosticOutput);
                    return false;
                }
            }
        }
        if (restType != null)
        {
            var spreadType = getSpreadArgumentType(args, argCount, len(args), restType, null /*context*/, checkMode);
            var restArgCount = len(args) - argCount;
            Node errorNode = null;
            if (reportErrors)
            {
                switch (restArgCount)
                {
                    case 0:
                        errorNode = node;
                        break;
                    case 1:
                        errorNode = getEffectiveCheckNode(args[argCount]);
                        break;
                    default:
                        errorNode = createSyntheticExpression(node, spreadType, false, null);
                        errorNode.Loc = CoreUtil.NewTextRange(args[argCount].Pos(), args[len(args) - 1].End());
                        break;
                }
            }
            if (!checkTypeRelatedToEx(spreadType, restType, relation, errorNode, headMessage, diagnosticOutput))
            {
                maybeAddMissingAwaitInfo(errorNode, spreadType, restType, relation, reportErrors, diagnosticOutput);
                return false;
            }
        }
        return true;
    }

    internal void maybeAddMissingAwaitInfo(Node errorNode, Type source, Type target, Relation relation, bool reportErrors, List<Diagnostic> diagnosticOutput)
    {
        if (errorNode != null && reportErrors && diagnosticOutput != null && diagnosticOutput.Count != 0)
        {
            // Bail if target is Promise-like---something else is wrong
            if (getAwaitedTypeOfPromise(target) != null)
            {
                return;
            }
            var awaitedTypeOfSource = getAwaitedTypeOfPromise(source);
            if (awaitedTypeOfSource != null && isTypeRelatedTo(awaitedTypeOfSource, target, relation))
            {
                diagnosticOutput[0].AddRelatedInfo(NewDiagnosticForNode(errorNode, Diagnostics.Did_you_forget_to_use_await));
            }
        }
    }

    // Returns the `this` argument node in calls like `x.f(...)` and `x[f](...)`. `nil` otherwise.
    internal Node getThisArgumentOfCall(Node node)
    {
        if (AstUtil.IsBinaryExpression(node))
        {
            return node.AsBinaryExpression().Right;
        }
        Node expression = null;
        if (AstUtil.IsCallExpression(node))
        {
            expression = node.Expression();
        }
        else if (AstUtil.IsTaggedTemplateExpression(node))
        {
            expression = node.AsTaggedTemplateExpression().Tag;
        }
        else if (AstUtil.IsDecorator(node) && !legacyDecorators)
        {
            expression = node.Expression();
        }
        if (expression != null)
        {
            var callee = AstUtil.SkipOuterExpressions(expression, OuterExpressionKinds.OEKAll);
            if (AstUtil.IsAccessExpression(callee))
            {
                return callee.Expression();
            }
        }
        return null;
    }

    internal Type getThisArgumentType(Node node)
    {
        if (node == null)
        {
            return voidType;
        }
        var thisArgumentType = checkExpression(node);
        if (AstUtil.IsOptionalChainRoot(node.Parent))
        {
            return GetNonNullableType(thisArgumentType);
        }
        if (AstUtil.IsOptionalChain(node.Parent))
        {
            return removeOptionalTypeMarker(thisArgumentType);
        }
        return thisArgumentType;
    }

    internal Node getEffectiveCheckNode(Node argument)
    {
        var flags = CoreUtil.IfElse(
            AstUtil.IsInJSFile(argument),
            OuterExpressionKinds.OEKParentheses | OuterExpressionKinds.OEKSatisfies | OuterExpressionKinds.OEKExcludeJSDocTypeAssertion,
            OuterExpressionKinds.OEKParentheses | OuterExpressionKinds.OEKSatisfies);
        return AstUtil.SkipOuterExpressions(argument, flags);
    }

    internal Type[] inferTypeArguments(Node node, Signature signature, Node[] args, CheckMode checkMode, InferenceContext context)
    {
        if (AstUtil.IsJsxOpeningLikeElement(node))
        {
            return inferJsxTypeArguments(node, signature, checkMode, context);
        }
        // If a contextual type is available, infer from that type to the return type of the call expression. For
        // example, given a 'function wrap<T, U>(cb: (x: T) => U): (x: T) => U' and a call expression
        // 'let f: (x: string) => number = wrap(s => s.length)', we infer from the declared type of 'f' to the
        // return type of 'wrap'.
        if (!AstUtil.IsDecorator(node) && !AstUtil.IsBinaryExpression(node))
        {
            var skipBindingPatterns = CoreUtil.Every(signature.TypeParameters(), this, static (c, p) => c.getDefaultFromTypeParameter(p) != null);
            var contextualType = getContextualType(node, CoreUtil.IfElse(skipBindingPatterns, ContextFlags.SkipBindingPatterns, ContextFlags.None));
            if (contextualType != null)
            {
                var inferenceTargetType = getReturnTypeOfSignature(signature);
                if (couldContainTypeVariables(inferenceTargetType))
                {
                    var outerContext = getInferenceContext(node);
                    var isFromBindingPattern = !skipBindingPatterns && getContextualType(node, ContextFlags.SkipBindingPatterns) != contextualType;
                    // A return type inference from a binding pattern can be used in instantiating the contextual
                    // type of an argument later in inference, but cannot stand on its own as the final return type.
                    // It is incorporated into `context.returnMapper` which is used in `instantiateContextualType`,
                    // but doesn't need to go into `context.inferences`. This allows a an array binding pattern to
                    // produce a tuple for `T` in
                    //   declare function f<T>(cb: () => T): T;
                    //   const [e1, e2, e3] = f(() => [1, "hi", true]);
                    // but does not produce any inference for `T` in
                    //   declare function f<T>(): T;
                    //   const [e1, e2, e3] = f();
                    if (!isFromBindingPattern)
                    {
                        // We clone the inference context to avoid disturbing a resolution in progress for an
                        // outer call expression. Effectively we just want a snapshot of whatever has been
                        // inferred for any outer call expression so far.
                        var outerMapper = getMapperFromContext(cloneInferenceContext(outerContext, InferenceFlags.NoDefault));
                        var instantiatedType = instantiateType(contextualType, outerMapper);
                        // If the contextual type is a generic function type with a single call signature, we
                        // instantiate the type with its own type parameters and type arguments. This ensures that
                        // the type parameters are not erased to type any during type inference such that they can
                        // be inferred as actual types from the contextual type. For example:
                        //   declare function arrayMap<T, U>(f: (x: T) => U): (a: T[]) => U[];
                        //   const boxElements: <A>(a: A[]) => { value: A }[] = arrayMap(value => ({ value }));
                        // Above, the type of the 'value' parameter is inferred to be 'A'.
                        var contextualSignature = getSingleCallSignature(instantiatedType);
                        Type inferenceSourceType;
                        if (contextualSignature != null && len(contextualSignature.TypeParameters()) != 0)
                        {
                            inferenceSourceType = getOrCreateTypeFromSignature(getSignatureInstantiationWithoutFillingInTypeArguments(contextualSignature, contextualSignature.TypeParameters()));
                        }
                        else
                        {
                            inferenceSourceType = instantiatedType;
                        }
                        // Inferences made from return types have lower priority than all other inferences.
                        inferTypes(context.inferences, inferenceSourceType, inferenceTargetType, InferencePriority.ReturnType, false);
                    }
                    // Create a type mapper for instantiating generic contextual types using the inferences made
                    // from the return type. We need a separate inference pass here because (a) instantiation of
                    // the source type uses the outer context's return mapper (which excludes inferences made from
                    // outer arguments), and (b) we don't want any further inferences going into this context.
                    // We use `createOuterReturnMapper` to ensure that all occurrences of outer type parameters are
                    // replaced with inferences produced from the outer return type or preceding outer arguments.
                    // This protects against circular inferences, i.e. avoiding situations where inferences reference
                    // type parameters for which the inferences are being made.
                    var returnContext = newInferenceContext(signature.TypeParameters(), signature, context.flags, null);
                    TypeMapper outerReturnMapper = null;
                    if (outerContext != null)
                    {
                        outerReturnMapper = createOuterReturnMapper(outerContext);
                    }
                    var returnSourceType = instantiateType(contextualType, outerReturnMapper);
                    inferTypes(returnContext.inferences, returnSourceType, inferenceTargetType, InferencePriority.ReturnType, false);
                    if (CoreUtil.Some(returnContext.inferences, hasInferenceCandidates))
                    {
                        context.returnMapper = getMapperFromContext(cloneInferredPartOfContext(returnContext));
                    }
                    else
                    {
                        context.returnMapper = null;
                    }
                }
            }
        }
        var restType = getNonArrayRestType(signature);
        var argCount = len(args);
        if (restType != null)
        {
            argCount = Math.Min(getParameterCount(signature) - 1, argCount);
        }
        if (restType != null && (restType.flags & TypeFlags.TypeParameter) != 0)
        {
            var info = CoreUtil.Find(context.inferences, restType, static (restType, info) => info.typeParameter == restType);
            if (info != null)
            {
                if (CoreUtil.FindIndex(args.AsSpan(argCount), isSpreadArgument) < 0)
                {
                    info.impliedArity = len(args) - argCount;
                }
            }
        }
        var thisType = getThisTypeOfSignature(signature);
        if (thisType != null && couldContainTypeVariables(thisType))
        {
            var thisArgumentNode = getThisArgumentOfCall(node);
            inferTypes(context.inferences, getThisArgumentType(thisArgumentNode), thisType, InferencePriority.None, false);
        }
        for (var i = 0; i < argCount; i++)
        {
            var arg = args[i];
            if (arg.Kind != Kind.OmittedExpression)
            {
                var paramType = getTypeAtPosition(signature, i);
                if (couldContainTypeVariables(paramType))
                {
                    var argType = checkExpressionWithContextualType(arg, paramType, context, checkMode);
                    inferTypes(context.inferences, argType, paramType, InferencePriority.None, false);
                }
            }
        }
        if (restType != null && couldContainTypeVariables(restType))
        {
            var spreadType = getSpreadArgumentType(args, argCount, len(args), restType, context, checkMode);
            inferTypes(context.inferences, spreadType, restType, InferencePriority.None, false);
        }
        return getInferredTypes(context);
    }

    // No signature was applicable. We have already reported the errors for the invalid signature.
    internal Signature getCandidateForOverloadFailure(Node node, Signature[] candidates, Node[] args, bool hasCandidatesOutArray, CheckMode checkMode)
    {
        // Else should not have called this.
        checkNodeDeferred(node);
        // Normally we will combine overloads. Skip this if they have type parameters since that's hard to combine.
        // Don't do this if there is a `candidatesOutArray`,
        // because then we want the chosen best candidate to be one of the overloads, not a combination.
        if (hasCandidatesOutArray || len(candidates) == 1 || CoreUtil.Some(candidates, s => len(s.TypeParameters()) != 0))
        {
            return pickLongestCandidateSignature(node, candidates, args, checkMode);
        }
        return createUnionOfSignaturesForOverloadFailure(candidates);
    }

    internal Signature pickLongestCandidateSignature(Node node, Signature[] candidates, Node[] args, CheckMode checkMode)
    {
        // Pick the longest signature. This way we can get a contextual type for cases like:
        //     declare function f(a: { xa: number; xb: number; }, b: number);
        //     f({ |
        // Also, use explicitly-supplied type arguments if they are provided, so we can get a contextual signature in cases like:
        //     declare function f<T>(k: keyof T);
        //     f<Foo>("
        var argCount = len(args);
        if (apparentArgumentCount != null)
        {
            argCount = apparentArgumentCount.Value;
        }
        var bestIndex = getLongestCandidateIndex(candidates, argCount);
        var candidate = candidates[bestIndex];
        var typeParameters = candidate.TypeParameters();
        if (len(typeParameters) == 0)
        {
            return candidate;
        }
        Node[] typeArgumentNodes = null;
        if (callLikeExpressionMayHaveTypeArguments(node))
        {
            typeArgumentNodes = node.TypeArguments();
        }
        Signature instantiated;
        if (len(typeArgumentNodes) != 0)
        {
            instantiated = createSignatureInstantiation(candidate, getTypeArgumentsFromNodes(typeArgumentNodes, typeParameters));
        }
        else
        {
            instantiated = inferSignatureInstantiationForOverloadFailure(node, typeParameters, candidate, args, checkMode);
        }
        candidates[bestIndex] = instantiated;
        return instantiated;
    }

    internal int getLongestCandidateIndex(Signature[] candidates, int argsCount)
    {
        var maxParamsIndex = -1;
        var maxParams = -1;
        for (var i = 0; i < len(candidates); i++)
        {
            var candidate = candidates[i];
            var paramCount = getParameterCount(candidate);
            if (hasEffectiveRestParameter(candidate) || paramCount >= argsCount)
            {
                return i;
            }
            if (paramCount > maxParams)
            {
                maxParams = paramCount;
                maxParamsIndex = i;
            }
        }
        return maxParamsIndex;
    }

    internal Type[] getTypeArgumentsFromNodes(Node[] typeArgumentNodes, Type[] typeParameters)
    {
        if (len(typeArgumentNodes) > len(typeParameters))
        {
            typeArgumentNodes = typeArgumentNodes.AsSpan(0, len(typeParameters)).ToArray();
        }
        var typeArguments = new List<Type>(CoreUtil.Map(typeArgumentNodes, this, static (c, n) => c.getTypeFromTypeNode(n)) ?? []);
        while (typeArguments.Count < len(typeParameters))
        {
            var t = getDefaultFromTypeParameter(typeParameters[typeArguments.Count]);
            if (t == null)
            {
                t = getConstraintOfTypeParameter(typeParameters[typeArguments.Count]);
                if (t == null)
                {
                    t = unknownType;
                }
            }
            typeArguments.Add(t);
        }
        return typeArguments.ToArray();
    }

    internal Signature inferSignatureInstantiationForOverloadFailure(Node node, Type[] typeParameters, Signature candidate, Node[] args, CheckMode checkMode)
    {
        var inferenceContext = newInferenceContext(typeParameters, candidate, CoreUtil.IfElse(AstUtil.IsInJSFile(node), InferenceFlags.AnyDefault, InferenceFlags.None), null);
        var typeArgumentTypes = inferTypeArguments(node, candidate, args, checkMode | CheckMode.SkipContextSensitive | CheckMode.SkipGenericFunctions, inferenceContext);
        return createSignatureInstantiation(candidate, typeArgumentTypes);
    }

    internal Signature createUnionOfSignaturesForOverloadFailure(Signature[] candidates)
    {
        var thisParameters = CoreUtil.MapNonNil(candidates, c => c.ThisParameter())?.ToArray();
        Symbol thisParameter = null;
        if (len(thisParameters) != 0)
        {
            thisParameter = createCombinedSymbolFromTypes(thisParameters, CoreUtil.Map(thisParameters, getTypeOfParameter));
        }
        var (minArgumentCount, maxNonRestParam) = minAndMax(candidates, getNonRestParameterCount);
        var parameters = new List<Symbol>(maxNonRestParam);
        for (var i = 0; i < maxNonRestParam; i++)
        {
            var symbols = CoreUtil.MapNonNil(candidates, s =>
            {
                if (signatureHasRestParameter(s))
                {
                    if (i < len(s.parameters) - 1)
                    {
                        return s.parameters[i];
                    }
                    return CoreUtil.LastOrNil(s.parameters);
                }
                if (i < len(s.parameters))
                {
                    return s.parameters[i];
                }
                return null;
            })?.ToArray();
            parameters.Add(createCombinedSymbolFromTypes(symbols, CoreUtil.MapNonNil(candidates, s => tryGetTypeAtPosition(s, i))?.ToArray()));
        }
        var restParameterSymbols = CoreUtil.MapNonNil(candidates, s =>
        {
            if (signatureHasRestParameter(s))
            {
                return CoreUtil.LastOrNil(s.parameters);
            }
            return null;
        })?.ToArray();
        var flags = SignatureFlags.IsSignatureCandidateForOverloadFailure;
        if (len(restParameterSymbols) != 0)
        {
            var t = createArrayType(getUnionTypeEx(CoreUtil.MapNonNil(candidates, tryGetRestTypeOfSignature)?.ToArray(), UnionReduction.Subtype, null, null));
            parameters.Add(createCombinedSymbolForOverloadFailure(restParameterSymbols, t));
            flags |= SignatureFlags.HasRestParameter;
        }
        if (CoreUtil.Some(candidates, signatureHasLiteralTypes))
        {
            flags |= SignatureFlags.HasLiteralTypes;
        }
        return newSignature(flags, candidates[0].declaration, null, thisParameter, parameters.ToArray(), getIntersectionType(CoreUtil.Map(candidates, getReturnTypeOfSignature)), null, minArgumentCount);
    }

    internal Symbol createCombinedSymbolFromTypes(Symbol[] sources, Type[] types) =>
        createCombinedSymbolForOverloadFailure(sources, getUnionTypeEx(types, UnionReduction.Subtype, null, null));

    // This function is currently only used for erroneous overloads, so it's good enough to just use the first source.
    internal Symbol createCombinedSymbolForOverloadFailure(Symbol[] sources, Type t) =>
        createSymbolWithType(CoreUtil.FirstOrNil(sources), t);

    internal Type getRestTypeOfSignature(Signature signature) => tryGetRestTypeOfSignature(signature) ?? anyType;

    internal Type tryGetRestTypeOfSignature(Signature signature)
    {
        if (!signatureHasRestParameter(signature))
        {
            return null;
        }
        var restType = getTypeOfSymbol(signature.parameters[len(signature.parameters) - 1]);
        if (isTupleType(restType))
        {
            restType = getRestTypeOfTupleType(restType);
            if (restType == null)
            {
                return null;
            }
        }
        return getIndexTypeOfType(restType, numberType);
    }

    internal void reportCallResolutionErrors(Node node, ref CallState s, Signature[] signatures, Message headMessage)
    {
        if (len(s.candidatesForArgumentError) != 0)
        {
            var last = s.candidatesForArgumentError[s.candidatesForArgumentError.Count - 1];
            var diags = new List<Diagnostic>();
            isSignatureApplicable(s.node, s.args, last, assignableRelation, CheckMode.Normal, true /*reportErrors*/, diags);
            foreach (var d in diags)
            {
                var diagnostic = d;
                if (len(s.candidatesForArgumentError) > 1)
                {
                    diagnostic = AstUtil.NewDiagnosticChain(diagnostic, Diagnostics.The_last_overload_gave_the_following_error);
                    diagnostic = AstUtil.NewDiagnosticChain(diagnostic, Diagnostics.No_overload_matches_this_call);
                }
                if (headMessage != null)
                {
                    diagnostic = AstUtil.NewDiagnosticChain(diagnostic, headMessage);
                }
                if (last.declaration != null && len(s.candidatesForArgumentError) > 1)
                {
                    diagnostic.AddRelatedInfo(NewDiagnosticForNode(last.declaration, Diagnostics.The_last_overload_is_declared_here));
                }
                addImplementationSuccessElaboration(ref s, last, diagnostic);
                addDiagnostic(diagnostic);
            }
        }
        else if (s.candidateForArgumentArityError != null)
        {
            addDiagnostic(getArgumentArityError(s.node, [s.candidateForArgumentArityError], s.args, headMessage));
        }
        else if (s.candidateForTypeArgumentError != null)
        {
            checkTypeArguments(s.candidateForTypeArgumentError, s.node.TypeArguments(), true /*reportErrors*/, headMessage);
        }
        else if (!AstUtil.IsJsxOpeningFragment(node))
        {
            var typeArguments = s.typeArguments;
            var signaturesWithCorrectTypeArgumentArity = CoreUtil.Filter(signatures, sig => hasCorrectTypeArgumentArity(sig, typeArguments));
            if (len(signaturesWithCorrectTypeArgumentArity) == 0)
            {
                addDiagnostic(getTypeArgumentArityError(s.node, signatures, s.typeArguments, headMessage));
            }
            else
            {
                addDiagnostic(getArgumentArityError(s.node, signaturesWithCorrectTypeArgumentArity, s.args, headMessage));
            }
        }
    }

    internal void addImplementationSuccessElaboration(ref CallState s, Signature failed, Diagnostic diagnostic)
    {
        if (failed.declaration != null && failed.declaration.Symbol() != null)
        {
            var declarations = failed.declaration.Symbol().Declarations();
            if (len(declarations) > 1)
            {
                var implementation = CoreUtil.Find(declarations, d => AstUtil.IsFunctionLikeDeclaration(d) && AstUtil.NodeIsPresent(d.Body()));
                if (implementation != null)
                {
                    var candidate = getSignatureFromDeclaration(implementation);
                    var localState = s;
                    localState.candidates = [candidate];
                    localState.isSingleNonGenericCandidate = len(candidate.TypeParameters()) == 0;
                    if (chooseOverload(ref localState, assignableRelation) != null)
                    {
                        diagnostic.AddRelatedInfo(NewDiagnosticForNode(implementation, Diagnostics.The_call_would_have_succeeded_against_this_implementation_but_implementation_signatures_of_overloads_are_not_externally_visible));
                    }
                }
            }
        }
    }
}

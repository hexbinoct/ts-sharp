// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 9969-11953: arity and invocation errors,
// untyped and error calls, tagged templates, class and function expressions, contextual signatures and parameter
// types, generated-code name collisions, typeof/non-null/instantiation/satisfies/meta-property/delete/void/await/unary/
// conditional/yield expressions, identifiers, property access, private identifiers, nonexistent property errors).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Diagnostic getArgumentArityError(Node node, Signature[] signatures, Node[] args, Message headMessage)
    {
        var spreadIndex = getSpreadArgumentIndex(args);
        if (spreadIndex > -1)
        {
            return NewDiagnosticForNode(args[spreadIndex], Diagnostics.A_spread_argument_must_either_have_a_tuple_type_or_be_passed_to_a_rest_parameter);
        }
        var minCount = int.MaxValue; // smallest parameter count
        var maxCount = int.MinValue; // largest parameter count
        var maxBelow = int.MinValue; // largest parameter count that is smaller than the number of arguments
        var minAbove = int.MaxValue; // smallest parameter count that is larger than the number of arguments
        Signature closestSignature = null;
        foreach (var sig in signatures ?? [])
        {
            var minParameter = getMinArgumentCount(sig);
            var maxParameter = getParameterCount(sig);
            // smallest/largest parameter counts
            if (minParameter < minCount)
            {
                minCount = minParameter;
                closestSignature = sig;
            }
            maxCount = Math.Max(maxCount, maxParameter);
            // shortest parameter count *longer than the call*/longest parameter count *shorter than the call*
            if (minParameter < len(args) && minParameter > maxBelow)
            {
                maxBelow = minParameter;
            }
            if (len(args) < maxParameter && maxParameter < minAbove)
            {
                minAbove = maxParameter;
            }
        }
        var hasRestParameter = CoreUtil.Some(signatures, hasEffectiveRestParameter);
        string parameterRange;
        if (hasRestParameter)
        {
            parameterRange = minCount.ToString(CultureInfo.InvariantCulture);
        }
        else if (minCount < maxCount)
        {
            parameterRange = minCount.ToString(CultureInfo.InvariantCulture) + "-" + maxCount.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            parameterRange = minCount.ToString(CultureInfo.InvariantCulture);
        }
        var isVoidPromiseError = !hasRestParameter && parameterRange == "1" && len(args) == 0 && isPromiseResolveArityError(node);
        var errorNode = getErrorNodeForCallNode(node);
        if (isVoidPromiseError && AstUtil.IsInJSFile(node))
        {
            return NewDiagnosticForNode(errorNode, Diagnostics.Expected_1_argument_but_got_0_new_Promise_needs_a_JSDoc_hint_to_produce_a_resolve_that_can_be_called_without_arguments);
        }
        Message message;
        if (AstUtil.IsDecorator(node))
        {
            if (hasRestParameter)
            {
                message = Diagnostics.The_runtime_will_invoke_the_decorator_with_1_arguments_but_the_decorator_expects_at_least_0;
            }
            else
            {
                message = Diagnostics.The_runtime_will_invoke_the_decorator_with_1_arguments_but_the_decorator_expects_0;
            }
        }
        else if (hasRestParameter)
        {
            message = Diagnostics.Expected_at_least_0_arguments_but_got_1;
        }
        else if (isVoidPromiseError)
        {
            message = Diagnostics.Expected_0_arguments_but_got_1_Did_you_forget_to_include_void_in_your_type_argument_to_Promise;
        }
        else
        {
            message = Diagnostics.Expected_0_arguments_but_got_1;
        }
        if (minCount < len(args) && len(args) < maxCount)
        {
            // between min and max, but with no matching overload
            var diagnostic = NewDiagnosticForNode(errorNode, Diagnostics.No_overload_expects_0_arguments_but_overloads_do_exist_that_expect_either_1_or_2_arguments, len(args), maxBelow, minAbove);
            if (headMessage != null)
            {
                diagnostic = AstUtil.NewDiagnosticChain(diagnostic, headMessage);
            }
            return diagnostic;
        }
        else if (len(args) < minCount)
        {
            // too short: put the error span on the call expression, not any of the args
            var diagnostic = NewDiagnosticForNode(errorNode, message, parameterRange, len(args));
            if (headMessage != null)
            {
                diagnostic = AstUtil.NewDiagnosticChain(diagnostic, headMessage);
            }
            Node parameter = null;
            if (closestSignature != null && closestSignature.declaration != null)
            {
                parameter = CoreUtil.ElementOrNil(closestSignature.declaration.Parameters(), len(args) + CoreUtil.IfElse(closestSignature.ThisParameter() != null, 1, 0));
            }
            if (parameter != null)
            {
                Diagnostic related;
                if (AstUtil.IsBindingPattern(parameter.Name()))
                {
                    related = NewDiagnosticForNode(parameter, Diagnostics.An_argument_matching_this_binding_pattern_was_not_provided);
                }
                else if (isRestParameter(parameter))
                {
                    related = NewDiagnosticForNode(parameter, Diagnostics.Arguments_for_the_rest_parameter_0_were_not_provided, parameter.Name().Text());
                }
                else
                {
                    related = NewDiagnosticForNode(parameter, Diagnostics.An_argument_for_0_was_not_provided, parameter.Name().Text());
                }
                diagnostic.AddRelatedInfo(related);
            }
            return diagnostic;
        }
        else
        {
            // Guard against out-of-bounds access when maxCount >= len(args).
            // This can happen when we reach this fallback error path but the argument
            // count actually matches the parameter count (e.g., due to trailing commas
            // causing signature resolution to fail for other reasons).
            if (maxCount >= len(args))
            {
                var diagnostic = NewDiagnosticForNode(errorNode, message, parameterRange, len(args));
                if (headMessage != null)
                {
                    diagnostic = AstUtil.NewDiagnosticChain(diagnostic, headMessage);
                }
                return diagnostic;
            }
            var sourceFile = AstUtil.GetSourceFileOfNode(node);
            var pos = args[maxCount].Pos();
            var end = args[len(args) - 1].End();
            if (end == pos)
            {
                end++;
            }
            pos = ScannerUtil.SkipTrivia(sourceFile.Text(), pos);
            if (end < pos)
            {
                end = pos;
            }
            var diag = AstUtil.NewDiagnostic(sourceFile, CoreUtil.NewTextRange(pos, end), message, parameterRange, len(args));
            if (headMessage != null)
            {
                diag = AstUtil.NewDiagnosticChain(diag, headMessage);
            }
            return diag;
        }
    }

    internal bool isPromiseResolveArityError(Node node)
    {
        if (!AstUtil.IsCallExpression(node) || !AstUtil.IsIdentifier(node.Expression()))
        {
            return false;
        }
        var symbol = resolveName(node.Expression(), node.Expression().Text(), SymbolFlags.Value, null /*nameNotFoundMessage*/, false /*isUse*/, false);
        if (symbol == null)
        {
            return false;
        }
        var decl = symbol.ValueDeclaration();
        if (decl == null || !AstUtil.IsParameterDeclaration(decl) || !AstUtil.IsFunctionExpressionOrArrowFunction(decl.Parent) || !AstUtil.IsNewExpression(decl.Parent.Parent) || !AstUtil.IsIdentifier(decl.Parent.Parent.Expression()))
        {
            return false;
        }
        var globalPromiseSymbol = getGlobalPromiseConstructorSymbolOrNil();
        if (globalPromiseSymbol == null)
        {
            return false;
        }
        var constructorSymbol = getResolvedSymbol(decl.Parent.Parent.Expression());
        return constructorSymbol == globalPromiseSymbol;
    }
}

public static partial class CheckerUtil
{
    internal static Node getErrorNodeForCallNode(Node node)
    {
        if (AstUtil.IsCallExpression(node))
        {
            node = node.Expression();
            if (AstUtil.IsPropertyAccessExpression(node))
            {
                node = node.Name();
            }
        }
        return node;
    }
}

public sealed partial class Checker
{
    internal Diagnostic getTypeArgumentArityError(Node node, Signature[] signatures, Node[] typeArguments, Message headMessage)
    {
        Diagnostic diagnostic;
        var argCount = len(typeArguments);
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        var typeArgumentList = node.TypeArgumentList();
        var loc = CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), typeArgumentList.Loc.Pos), typeArgumentList.Loc.End);
        if (len(signatures) == 1)
        {
            // No overloads exist
            var sig = signatures[0];
            var minCount = getMinTypeArgumentCount(sig.TypeParameters());
            var maxCount = len(sig.TypeParameters());
            var expected = minCount.ToString(CultureInfo.InvariantCulture);
            if (minCount < maxCount)
            {
                expected = expected + "-" + maxCount.ToString(CultureInfo.InvariantCulture);
            }
            diagnostic = AstUtil.NewDiagnostic(sourceFile, loc, Diagnostics.Expected_0_type_arguments_but_got_1, expected, argCount);
        }
        else
        {
            // Overloads exist
            var belowArgCount = int.MinValue;
            var aboveArgCount = int.MaxValue;
            foreach (var sig in signatures)
            {
                var minCount = getMinTypeArgumentCount(sig.TypeParameters());
                var maxCount = len(sig.TypeParameters());
                if (minCount > argCount)
                {
                    aboveArgCount = Math.Min(aboveArgCount, minCount);
                }
                else if (maxCount < argCount)
                {
                    belowArgCount = Math.Max(belowArgCount, maxCount);
                }
            }
            if (belowArgCount != int.MinValue && aboveArgCount != int.MaxValue)
            {
                diagnostic = AstUtil.NewDiagnostic(sourceFile, loc, Diagnostics.No_overload_expects_0_type_arguments_but_overloads_do_exist_that_expect_either_1_or_2_type_arguments, argCount, belowArgCount, aboveArgCount);
            }
            else
            {
                diagnostic = AstUtil.NewDiagnostic(sourceFile, loc, Diagnostics.Expected_0_type_arguments_but_got_1, CoreUtil.IfElse(belowArgCount == int.MinValue, aboveArgCount, belowArgCount), argCount);
            }
        }
        if (headMessage != null)
        {
            diagnostic = AstUtil.NewDiagnosticChain(diagnostic, headMessage);
        }
        return diagnostic;
    }

    internal void reportCannotInvokePossiblyNullOrUndefinedError(Node node, TypeFacts facts)
    {
        error(node, CoreUtil.IfElse((facts & TypeFacts.IsUndefined) != 0,
            CoreUtil.IfElse((facts & TypeFacts.IsNull) != 0,
                Diagnostics.Cannot_invoke_an_object_which_is_possibly_null_or_undefined,
                Diagnostics.Cannot_invoke_an_object_which_is_possibly_undefined),
            Diagnostics.Cannot_invoke_an_object_which_is_possibly_null));
    }

    internal Signature resolveUntypedCall(Node node)
    {
        if (callLikeExpressionMayHaveTypeArguments(node))
        {
            // Check type arguments even though we will give an error that untyped calls may not accept type arguments.
            // This gets us diagnostics for the type arguments and marks them as referenced.
            checkSourceElements(node.TypeArguments());
        }
        switch (node.Kind)
        {
            case Kind.TaggedTemplateExpression:
                checkExpression(node.AsTaggedTemplateExpression().Template);
                break;
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
                checkExpression(node.Attributes());
                break;
            case Kind.BinaryExpression:
                checkExpression(node.AsBinaryExpression().Left);
                break;
            case Kind.CallExpression:
            case Kind.NewExpression:
                foreach (var argument in node.Arguments() ?? [])
                {
                    checkExpression(argument);
                }
                break;
        }
        return anySignature;
    }

    internal Signature resolveErrorCall(Node node)
    {
        resolveUntypedCall(node);
        return unknownSignature;
    }

    /**
     * TS 1.0 spec: 4.12
     * If FuncExpr is of type Any, or of an object type that has no call or construct signatures
     * but is a subtype of the Function interface, the call is an untyped function call.
     */
    internal bool isUntypedFunctionCall(Type funcType, Type apparentFuncType, int numCallSignatures, int numConstructSignatures) =>
        // We exclude union types because we may have a union of function types that happen to have no common signatures.
        IsTypeAny(funcType) || IsTypeAny(apparentFuncType) && (funcType.flags & TypeFlags.TypeParameter) != 0 ||
            numCallSignatures == 0 && numConstructSignatures == 0 && (apparentFuncType.flags & TypeFlags.Union) == 0 &&
                (getReducedType(apparentFuncType).flags & TypeFlags.Never) == 0 && isTypeAssignableTo(funcType, globalFunctionType);

    internal Diagnostic invocationErrorDetails(Node errorTarget, Type apparentType, SignatureKind kind)
    {
        Diagnostic diagnostic = null;
        var isCall = kind == SignatureKind.Call;
        var awaitedType = getAwaitedType(apparentType);
        var maybeMissingAwait = awaitedType != null && len(getSignaturesOfType(awaitedType, kind)) > 0;
        var target = errorTarget;
        if (AstUtil.IsPropertyAccessExpression(errorTarget) && AstUtil.IsCallExpression(errorTarget.Parent))
        {
            target = errorTarget.Name();
        }
        if ((apparentType.flags & TypeFlags.Union) != 0)
        {
            var types = apparentType.Types();
            var hasSignatures = false;
            foreach (var constituent in types)
            {
                var signatures = getSignaturesOfType(constituent, kind);
                if (len(signatures) != 0)
                {
                    hasSignatures = true;
                    if (diagnostic != null)
                    {
                        // Bail early if we already have an error, no chance of "No constituent of type is callable"
                        break;
                    }
                }
                else
                {
                    // Error on the first non callable constituent only
                    if (diagnostic == null)
                    {
                        diagnostic = NewDiagnosticForNode(target, CoreUtil.IfElse(isCall, Diagnostics.Type_0_has_no_call_signatures, Diagnostics.Type_0_has_no_construct_signatures), TypeToString(constituent));
                        diagnostic = NewDiagnosticChainForNode(diagnostic, target, CoreUtil.IfElse(isCall, Diagnostics.Not_all_constituents_of_type_0_are_callable, Diagnostics.Not_all_constituents_of_type_0_are_constructable), TypeToString(apparentType));
                    }
                    if (hasSignatures)
                    {
                        // Bail early if we already found a signature, no chance of "No constituent of type is callable"
                        break;
                    }
                }
            }
            if (!hasSignatures)
            {
                diagnostic = NewDiagnosticForNode(target, CoreUtil.IfElse(isCall, Diagnostics.No_constituent_of_type_0_is_callable, Diagnostics.No_constituent_of_type_0_is_constructable), TypeToString(apparentType));
            }
            if (diagnostic == null)
            {
                diagnostic = NewDiagnosticForNode(target, CoreUtil.IfElse(isCall, Diagnostics.Each_member_of_the_union_type_0_has_signatures_but_none_of_those_signatures_are_compatible_with_each_other, Diagnostics.Each_member_of_the_union_type_0_has_construct_signatures_but_none_of_those_signatures_are_compatible_with_each_other), TypeToString(apparentType));
            }
        }
        else
        {
            diagnostic = NewDiagnosticChainForNode(diagnostic, target, CoreUtil.IfElse(isCall, Diagnostics.Type_0_has_no_call_signatures, Diagnostics.Type_0_has_no_construct_signatures), TypeToString(apparentType));
        }
        var headMessage = CoreUtil.IfElse(isCall, Diagnostics.This_expression_is_not_callable, Diagnostics.This_expression_is_not_constructable);
        // Diagnose get accessors incorrectly called as functions
        if (AstUtil.IsCallExpression(errorTarget.Parent) && len(errorTarget.Parent.Arguments()) == 0)
        {
            var resolvedSymbol = getResolvedSymbolOrNil(errorTarget);
            if (resolvedSymbol != null && (resolvedSymbol.Flags() & SymbolFlags.GetAccessor) != 0)
            {
                headMessage = Diagnostics.This_expression_is_not_callable_because_it_is_a_get_accessor_Did_you_mean_to_use_it_without;
            }
        }
        diagnostic = NewDiagnosticChainForNode(diagnostic, target, headMessage);
        if (maybeMissingAwait)
        {
            diagnostic.AddRelatedInfo(NewDiagnosticForNode(errorTarget, Diagnostics.Did_you_forget_to_use_await));
        }
        return diagnostic;
    }

    internal void invocationError(Node errorTarget, Type apparentType, SignatureKind kind, Diagnostic relatedInformation)
    {
        var diagnostic = invocationErrorDetails(errorTarget, apparentType, kind);
        if (relatedInformation != null)
        {
            diagnostic.AddRelatedInfo(relatedInformation);
        }
        diagnostic = addDiagnostic(diagnostic);
        invocationErrorRecovery(apparentType, kind, diagnostic);
    }

    internal void invocationErrorRecovery(Type apparentType, SignatureKind kind, Diagnostic diagnostic)
    {
        if (apparentType.symbol == null)
        {
            return;
        }
        var importNode = exportTypeLinks.Get(apparentType.symbol).originatingImport;
        // Create a diagnostic on the originating import if possible onto which we can attach a quickfix
        //  An import call expression cannot be rewritten into another form to correct the error - the only solution is to use `.default` at the use-site
        if (importNode != null && !AstUtil.IsImportCall(importNode))
        {
            var sigs = getSignaturesOfType(getTypeOfSymbol(exportTypeLinks.Get(apparentType.symbol).target), kind);
            if (len(sigs) == 0)
            {
                return;
            }
            diagnostic.AddRelatedInfo(NewDiagnosticForNode(importNode, Diagnostics.Type_originates_at_this_import_A_namespace_style_import_cannot_be_called_or_constructed_and_will_cause_a_failure_at_runtime_Consider_using_a_default_import_or_import_require_here_instead));
        }
    }

    internal bool isGenericFunctionReturningFunction(Signature signature) =>
        len(signature.TypeParameters()) != 0 && isFunctionType(getReturnTypeOfSignature(signature));

    internal void skippedGenericFunction(Node node, CheckMode checkMode)
    {
        if ((checkMode & CheckMode.Inferential) != 0)
        {
            // We have skipped a generic function during inferential typing. Obtain the inference context and
            // indicate this has occurred such that we know a second pass of inference is be needed.
            var context = getInferenceContext(node);
            context.flags |= InferenceFlags.SkippedGenericFunction;
        }
    }

    internal Type checkTaggedTemplateExpression(Node node)
    {
        if (!checkGrammarTaggedTemplateChain(node.AsTaggedTemplateExpression()))
        {
            checkGrammarTypeArguments(node, node.TypeArgumentList());
        }
        var signature = getResolvedSignature(node, null, CheckMode.Normal);
        checkDeprecatedSignature(signature, node);
        return getReturnTypeOfSignature(signature);
    }

    internal Type checkParenthesizedExpression(Node node, CheckMode checkMode) => checkExpressionEx(node.Expression(), checkMode);
}

public sealed partial class Checker
{
    internal Type checkClassExpression(Node node)
    {
        checkClassLikeDeclaration(node);
        checkNodeDeferred(node);
        checkClassExpressionExternalHelpers(node);
        return getTypeOfSymbol(getSymbolOfDeclaration(node));
    }

    internal Node getFirstTransformableStaticClassElement(Node node)
    {
        var willTransformStaticElementsOfDecoratedClass = !legacyDecorators &&
            languageVersion < LanguageFeatureMinimumTarget.ClassAndClassElementDecorators &&
            AstUtil.ClassOrConstructorParameterIsDecorated(false, node);
        var willTransformPrivateElementsOrClassStaticBlocks = languageVersion < LanguageFeatureMinimumTarget.PrivateNamesAndClassStaticBlocks || languageVersion < LanguageFeatureMinimumTarget.ClassAndClassElementDecorators;
        var willTransformInitializers = !emitStandardClassFields;
        if (willTransformStaticElementsOfDecoratedClass || willTransformPrivateElementsOrClassStaticBlocks)
        {
            foreach (var member in node.Members())
            {
                if (willTransformStaticElementsOfDecoratedClass && AstUtil.ClassElementOrClassElementParameterIsDecorated(false, member, node))
                {
                    var firstDecorator = CoreUtil.FirstOrNil(node.Decorators());
                    if (firstDecorator != null)
                    {
                        return firstDecorator;
                    }
                    return node;
                }
                else if (willTransformPrivateElementsOrClassStaticBlocks)
                {
                    if (AstUtil.IsClassStaticBlockDeclaration(member))
                    {
                        return member;
                    }
                    else if (AstUtil.IsStatic(member) &&
                        (AstUtil.IsPrivateIdentifierClassElementDeclaration(member) ||
                            willTransformInitializers && AstUtil.IsInitializedProperty(member)))
                    {
                        return member;
                    }
                }
            }
        }
        return null;
    }

    internal void checkClassExpressionExternalHelpers(Node node)
    {
        if (node.Name() != null)
        {
            return;
        }
        var parent = walkUpOuterExpressions(node);
        if (!AstUtil.IsNamedEvaluationSource(parent))
        {
            return;
        }

        var willTransformESDecorators = !legacyDecorators && languageVersion < LanguageFeatureMinimumTarget.ClassAndClassElementDecorators;
        Node location;
        if (willTransformESDecorators && AstUtil.ClassOrConstructorParameterIsDecorated(false, node))
        {
            location = node;
            var firstDecorator = CoreUtil.FirstOrNil(node.Decorators());
            if (firstDecorator != null)
            {
                location = firstDecorator;
            }
        }
        else
        {
            location = getFirstTransformableStaticClassElement(node);
        }

        if (location != null)
        {
            checkExternalEmitHelpers(location, ExternalEmitHelpers.SetFunctionName);
            if ((AstUtil.IsPropertyAssignment(parent) || AstUtil.IsPropertyDeclaration(parent) || AstUtil.IsBindingElement(parent)) && AstUtil.IsComputedPropertyName(parent.Name()))
            {
                checkExternalEmitHelpers(location, ExternalEmitHelpers.PropKey);
            }
        }
    }

    internal void checkClassExpressionDeferred(Node node)
    {
        checkSourceElements(node.Members());
        checkConstructorDeclaredProperties(node);
        registerForUnusedIdentifiersCheck(node);
    }

    internal Type checkFunctionExpressionOrObjectLiteralMethod(Node node, CheckMode checkMode)
    {
        checkNodeDeferred(node);
        if (node.FunctionLikeData().FullSignature != null)
        {
            checkSourceElement(node.FunctionLikeData().FullSignature);
        }
        if (AstUtil.IsFunctionExpression(node))
        {
            checkCollisionsForDeclarationName(node, node.Name());
        }
        if ((checkMode & CheckMode.SkipContextSensitive) != 0 && isContextSensitive(node))
        {
            // Skip parameters, return signature with return type that retains noncontextual parts so inferences can still be drawn in an early stage
            if (node.Type() == null && !AstUtil.HasContextSensitiveParameters(node))
            {
                // Return plain anyFunctionType if there is no possibility we'll make inferences from the return type
                var contextualSignature = getContextualSignature(node);
                if (contextualSignature != null && couldContainTypeVariables(getReturnTypeOfSignature(contextualSignature)))
                {
                    if (contextFreeTypes.TryGetValue(node, out var cached))
                    {
                        return cached;
                    }
                    var returnType = getReturnTypeFromBody(node, checkMode);
                    var returnOnlySignature = newSignature(SignatureFlags.IsNonInferrable, null, null /*typeParameters*/, null /*thisParameter*/, null, returnType, null /*resolvedTypePredicate*/, 0);
                    var returnOnlyType = newAnonymousType(node.Symbol(), null, [returnOnlySignature], null, null);
                    returnOnlyType.objectFlags |= ObjectFlags.NonInferrableType;
                    contextFreeTypes[node] = returnOnlyType;
                    return returnOnlyType;
                }
            }
            return anyFunctionType;
        }
        // Grammar checking
        var hasGrammarError = checkGrammarFunctionLikeDeclaration(node);
        if (!hasGrammarError && AstUtil.IsFunctionExpression(node))
        {
            checkGrammarForGenerator(node);
        }
        if (node.FunctionLikeData().FullSignature != null)
        {
            if (getContextualCallSignature(getTypeFromTypeNode(node.FunctionLikeData().FullSignature), node) == null)
            {
                error(node.FunctionLikeData().FullSignature, Diagnostics.A_JSDoc_type_tag_on_a_function_must_have_a_signature_with_the_correct_number_of_arguments);
            }
        }
        contextuallyCheckFunctionExpressionOrObjectLiteralMethod(node, checkMode);
        return getTypeOfSymbol(getSymbolOfDeclaration(node));
    }

    internal void contextuallyCheckFunctionExpressionOrObjectLiteralMethod(Node node, CheckMode checkMode)
    {
        ref var links = ref nodeLinks.Get(node);
        // Check if function expression is contextually typed and assign parameter types if so.
        if ((links.flags & NodeCheckFlags.ContextChecked) == 0)
        {
            var contextualSignature = getContextualSignature(node);
            // If a type check is started at a function expression that is an argument of a function call, obtaining the
            // contextual type may recursively get back to here during overload resolution of the call. If so, we will have
            // already assigned contextual types.
            if ((links.flags & NodeCheckFlags.ContextChecked) == 0)
            {
                links.flags |= NodeCheckFlags.ContextChecked;
                var signature = CoreUtil.FirstOrNil(getSignaturesOfType(getTypeOfSymbol(getSymbolOfDeclaration(node)), SignatureKind.Call));
                if (signature == null)
                {
                    return;
                }
                if (isContextSensitive(node))
                {
                    if (contextualSignature != null)
                    {
                        var inferenceContext = getInferenceContext(node);
                        Signature instantiatedContextualSignature = null;
                        if ((checkMode & CheckMode.Inferential) != 0)
                        {
                            inferFromAnnotatedParametersAndReturn(signature, contextualSignature, inferenceContext);
                            var restType = getEffectiveRestType(contextualSignature);
                            if (restType != null && (restType.flags & TypeFlags.TypeParameter) != 0)
                            {
                                instantiatedContextualSignature = instantiateSignature(contextualSignature, inferenceContext.nonFixingMapper);
                            }
                        }
                        if (instantiatedContextualSignature == null)
                        {
                            if (inferenceContext != null)
                            {
                                instantiatedContextualSignature = instantiateSignature(contextualSignature, inferenceContext.mapper);
                            }
                            else
                            {
                                instantiatedContextualSignature = contextualSignature;
                            }
                        }
                        assignContextualParameterTypes(signature, instantiatedContextualSignature);
                    }
                    else
                    {
                        // Force resolution of all parameter types such that the absence of a contextual type is consistently reflected.
                        assignNonContextualParameterTypes(signature);
                    }
                }
                else if (contextualSignature != null && node.TypeParameters() == null && len(contextualSignature.parameters) > len(node.Parameters()))
                {
                    var inferenceContext = getInferenceContext(node);
                    if ((checkMode & CheckMode.Inferential) != 0)
                    {
                        inferFromAnnotatedParametersAndReturn(signature, contextualSignature, inferenceContext);
                    }
                }
                if (contextualSignature != null && getReturnTypeFromAnnotation(node) == null && signature.resolvedReturnType == null)
                {
                    // resolvedReturnType is cached indefinitely, so the return type here has to be computed without CheckModeSkipContextSensitive;
                    // otherwise anyFunctionType could leak as part of the computed (and cached) return type.
                    var returnType = getReturnTypeFromBody(node, checkMode & ~CheckMode.SkipContextSensitive);
                    if (signature.resolvedReturnType == null)
                    {
                        signature.resolvedReturnType = returnType;
                    }
                }
                checkSignatureDeclaration(node);
            }
        }
    }

    internal void checkFunctionExpressionOrObjectLiteralMethodDeferred(Node node)
    {
        var functionFlags = AstUtil.GetFunctionFlags(node);
        var returnType = getReturnTypeFromAnnotation(node);
        checkAllCodePathsInNonVoidFunctionReturnOrThrow(node, returnType);
        var body = node.Body();
        if (body != null)
        {
            if (node.Type() == null)
            {
                // There are some checks that are only performed in getReturnTypeFromBody, that may produce errors
                // we need. An example is the noImplicitAny errors resulting from widening the return expression
                // of a function. Because checking of function expression bodies is deferred, there was never an
                // appropriate time to do this during the main walk of the file (see the comment at the top of
                // checkFunctionExpressionBodies). So it must be done now.
                getReturnTypeOfSignature(getSignatureFromDeclaration(node));
            }
            if (AstUtil.IsBlock(body))
            {
                checkSourceElement(body);
            }
            else
            {
                // From within an async function you can return either a non-promise value or a promise. Any
                // Promise/A+ compatible implementation will always assimilate any foreign promise, so we
                // should not be checking assignability of a promise to the return type. Instead, we need to
                // check assignability of the awaited type of the expression body against the promised type of
                // its return type annotation.
                var exprType = checkExpression(body);
                if (returnType != null)
                {
                    var returnOrPromisedType = unwrapReturnType(returnType, functionFlags);
                    if (returnOrPromisedType != null)
                    {
                        checkReturnExpression(node, returnOrPromisedType, body, body, exprType, false);
                    }
                }
            }
        }
    }

    internal void inferFromAnnotatedParametersAndReturn(Signature sig, Signature context, InferenceContext inferenceContext)
    {
        var length = len(sig.parameters) - CoreUtil.IfElse(signatureHasRestParameter(sig), 1, 0);
        for (var i = 0; i < length; i++)
        {
            var declaration = sig.parameters[i].ValueDeclaration();
            var typeNode = declaration.Type();
            if (typeNode != null)
            {
                var source = addOptionalityEx(getTypeFromTypeNode(typeNode), false /*isProperty*/, isOptionalDeclaration(declaration));
                var target = getTypeAtPosition(context, i);
                inferTypes(inferenceContext.inferences, source, target, InferencePriority.None, false);
            }
        }
        var sigDeclaration = sig.Declaration();
        if (sigDeclaration != null)
        {
            var returnTypeNode = sigDeclaration.Type();
            if (returnTypeNode != null)
            {
                var source = getTypeFromTypeNode(returnTypeNode);
                var target = getReturnTypeOfSignature(context);
                inferTypes(inferenceContext.inferences, source, target, InferencePriority.None, false);
            }
        }
    }

    // Return the contextual signature for a given expression node. A contextual type provides a
    // contextual signature if it has a single call signature and if that call signature is non-generic.
    // If the contextual type is a union type, get the signature from each type possible and if they are
    // all identical ignoring their return type, the result is same signature but with return type as
    // union type of return types from these signatures
    internal Signature getContextualSignature(Node node)
    {
        var t = getApparentTypeOfContextualType(node, ContextFlags.Signature);
        if (t == null)
        {
            return null;
        }
        if ((t.flags & TypeFlags.Union) == 0)
        {
            return getContextualCallSignature(t, node);
        }
        List<Signature> signatureList = null;
        var types = t.Types();
        foreach (var current in types)
        {
            var signature = getContextualCallSignature(current, node);
            if (signature != null)
            {
                if (len(signatureList) != 0 && compareSignaturesIdentical(signatureList[0], signature, false /*partialMatch*/, true /*ignoreThisTypes*/, true /*ignoreReturnTypes*/, compareTypesIdenticalFunc) == Ternary.False)
                {
                    // Signatures aren't identical, do not use
                    return null;
                }
                // Use this signature for contextual union signature
                (signatureList ??= new()).Add(signature);
            }
        }
        switch (len(signatureList))
        {
            case 0:
                return null;
            case 1:
                return signatureList[0];
        }
        // Result is union of signatures collected (return type is union of return types of this signature set)
        return createUnionSignature(signatureList[0], signatureList.ToArray());
    }

    internal Signature createUnionSignature(Signature sig, Signature[] unionSignatures)
    {
        var result = cloneSignature(sig);
        result.setComposite(this, new CompositeSignature { isUnion = true, signatures = unionSignatures });
        result.target = null;
        result.mapper = null;
        return result;
    }

    // If the given type is an object or union type with a single signature, and if that signature has at
    // least as many parameters as the given function, return the signature. Otherwise return undefined.
    internal Signature getContextualCallSignature(Type t, Node node)
    {
        var signatures = getSignaturesOfType(t, SignatureKind.Call);
        var applicableByArity = CoreUtil.Filter(signatures, (c: this, node), static (st, s) => !st.c.isAritySmaller(s, st.node));
        if (len(applicableByArity) == 1)
        {
            return applicableByArity[0];
        }
        return getIntersectedSignatures(applicableByArity);
    }

    internal Signature getIntersectedSignatures(Signature[] signatures)
    {
        if (!noImplicitAny)
        {
            return null;
        }
        Signature combined = null;
        foreach (var sig in signatures ?? [])
        {
            if (combined == sig || combined == null)
            {
                combined = sig;
            }
            else if (compareTypeParametersIdentical(combined.TypeParameters(), sig.TypeParameters()))
            {
                combined = combineUnionOrIntersectionMemberSignatures(combined, sig, false /*isUnion*/);
            }
            else
            {
                return null;
            }
        }
        return combined;
    }

    /** If the contextual signature has fewer parameters than the function expression, do not use it */
    internal bool isAritySmaller(Signature signature, Node target)
    {
        var parameters = target.Parameters();
        var targetParameterCount = 0;
        while (targetParameterCount < len(parameters))
        {
            var param = parameters[targetParameterCount];
            if (param.Initializer() != null || param.QuestionToken() != null || hasDotDotDotToken(param))
            {
                break;
            }
            targetParameterCount++;
        }
        if (len(parameters) != 0 && AstUtil.IsThisParameter(parameters[0]))
        {
            targetParameterCount--;
        }
        return !hasEffectiveRestParameter(signature) && getParameterCount(signature) < targetParameterCount;
    }

    internal void assignContextualParameterTypes(Signature sig, Signature context)
    {
        if (len(context.TypeParameters()) != 0)
        {
            if (len(sig.TypeParameters()) != 0)
            {
                // This signature has already has a contextual inference performed and cached on it
                return;
            }
            sig.setTypeParameters(this, context.TypeParameters());
        }
        if (context.ThisParameter() != null)
        {
            var parameter = sig.ThisParameter();
            if (parameter == null || parameter.ValueDeclaration() != null && parameter.ValueDeclaration().Type() == null)
            {
                if (parameter == null)
                {
                    sig.setThisParameter(this, createSymbolWithType(context.ThisParameter(), null /*type*/));
                }
                assignParameterType(sig.ThisParameter(), getTypeOfSymbol(context.ThisParameter()));
            }
        }
        var length = len(sig.parameters) - CoreUtil.IfElse(signatureHasRestParameter(sig), 1, 0);
        for (var i = 0; i < length; i++)
        {
            var parameter = sig.parameters[i];
            var declaration = parameter.ValueDeclaration();
            if (declaration.Type() == null)
            {
                var t = tryGetTypeAtPosition(context, i);
                if (t != null && declaration.Initializer() != null)
                {
                    var initializerType = checkDeclarationInitializer(declaration, CheckMode.Normal, null);
                    if (!isTypeAssignableTo(initializerType, t))
                    {
                        initializerType = widenTypeInferredFromInitializer(declaration, initializerType);
                        if (isTypeAssignableTo(t, initializerType))
                        {
                            t = initializerType;
                        }
                    }
                }
                assignParameterType(parameter, t);
            }
        }
        if (signatureHasRestParameter(sig))
        {
            // parameter might be a transient symbol generated by use of `arguments` in the function body.
            var parameter = CoreUtil.LastOrNil(sig.parameters);
            if (parameter.ValueDeclaration() != null && parameter.ValueDeclaration().Type() == null ||
                parameter.ValueDeclaration() == null && (parameter.CheckFlags() & CheckFlags.DeferredType) != 0)
            {
                var contextualParameterType = getRestTypeAtPosition(context, length, false);
                assignParameterType(parameter, contextualParameterType);
            }
        }
    }

    internal void assignNonContextualParameterTypes(Signature signature)
    {
        if (signature.ThisParameter() != null)
        {
            assignParameterType(signature.ThisParameter(), null);
        }
        foreach (var parameter in signature.parameters ?? [])
        {
            assignParameterType(parameter, null);
        }
    }

    internal void assignParameterType(Symbol parameter, Type contextualType)
    {
        ref var links = ref valueSymbolLinks.Get(parameter);
        if (links.resolvedType != null)
        {
            return;
        }
        var declaration = parameter.ValueDeclaration();
        var t = contextualType;
        if (t == null)
        {
            if (declaration != null)
            {
                t = getWidenedTypeForVariableLikeDeclaration(declaration, true /*reportErrors*/);
            }
            else
            {
                t = getTypeOfSymbol(parameter);
            }
        }
        links.resolvedType = addOptionalityEx(t, false, declaration != null && declaration.Initializer() == null && isOptionalDeclaration(declaration));
        if (declaration != null && !AstUtil.IsIdentifier(declaration.Name()))
        {
            // if inference didn't come up with anything but unknown, fall back to the binding pattern if present.
            if (links.resolvedType == unknownType)
            {
                links.resolvedType = getTypeFromBindingPattern(declaration.Name(), false, false);
            }
            assignBindingElementTypes(declaration.Name(), links.resolvedType);
        }
    }
}

public sealed partial class Checker
{
    // When contextual typing assigns a type to a parameter that contains a binding pattern, we also need to push
    // the destructured type into the contained binding elements.
    internal void assignBindingElementTypes(Node pattern, Type parentType)
    {
        foreach (var element in pattern.Elements() ?? [])
        {
            var name = element.Name();
            if (name != null)
            {
                var t = getBindingElementTypeFromParentType(element, parentType, false /*noTupleBoundsCheck*/);
                if (AstUtil.IsIdentifier(name))
                {
                    valueSymbolLinks.Get(getSymbolOfDeclaration(element)).resolvedType = t;
                }
                else
                {
                    assignBindingElementTypes(name, t);
                }
            }
        }
    }

    internal void checkCollisionsForDeclarationName(Node node, Node name)
    {
        if (name == null)
        {
            return;
        }
        checkCollisionWithRequireExportsInGeneratedCode(node, name);
        checkCollisionWithGlobalObjectInGeneratedCode(node, name);
        checkCollisionWithGlobalPromiseInGeneratedCode(node, name);
        recordPotentialCollisionWithWeakMapSetInGeneratedCode(node, name);
        recordPotentialCollisionWithReflectInGeneratedCode(node, name);
        if (AstUtil.IsClassLike(node))
        {
            checkTypeNameIsReserved(name, Diagnostics.Class_name_cannot_be_0);
            if ((node.Flags & NodeFlags.Ambient) == 0)
            {
                checkClassNameCollisionWithObject(name);
            }
        }
        else if (AstUtil.IsEnumDeclaration(node))
        {
            checkTypeNameIsReserved(name, Diagnostics.Enum_name_cannot_be_0);
        }
    }

    internal void checkCollisionWithRequireExportsInGeneratedCode(Node node, Node name)
    {
        // No need to check for require or exports for ES6 modules and later
        if (program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) >= ModuleKind.ES2015)
        {
            return;
        }
        if (name == null || !needCollisionCheckForIdentifier(node, name, "require") && !needCollisionCheckForIdentifier(node, name, "exports"))
        {
            return;
        }
        // Uninstantiated modules shouldnt do this check
        if (AstUtil.IsModuleDeclaration(node) && AstUtil.GetModuleInstanceState(node) != ModuleInstanceState.Instantiated)
        {
            return;
        }
        // In case of variable declaration, node.parent is variable statement so look at the variable statement's parent
        var parent = AstUtil.GetDeclarationContainer(node);
        if (AstUtil.IsSourceFile(parent) && AstUtil.IsExternalOrCommonJSModule(parent.AsSourceFile()))
        {
            // If the declaration happens to be in external module, report error that require and exports are reserved keywords
            errorSkippedOnNoEmit(name, Diagnostics.Duplicate_identifier_0_Compiler_reserves_name_1_in_top_level_scope_of_a_module, ScannerUtil.DeclarationNameToString(name), ScannerUtil.DeclarationNameToString(name));
        }
    }

    internal void checkCollisionWithGlobalObjectInGeneratedCode(Node node, Node name)
    {
        if (name == null || AstUtil.IsClassLike(node) || !needCollisionCheckForIdentifier(node, name, "Object"))
        {
            return;
        }
        // Uninstantiated modules shouldn't do this check
        if (AstUtil.IsModuleDeclaration(node) && AstUtil.GetModuleInstanceState(node) != ModuleInstanceState.Instantiated)
        {
            return;
        }
        // In case of variable declaration, node.parent is variable statement so look at the variable statement's parent
        var parent = AstUtil.GetDeclarationContainer(node);
        if (AstUtil.IsSourceFile(parent) && AstUtil.IsExternalOrCommonJSModule(parent.AsSourceFile()) && program.GetEmitModuleFormatOfFile(parent.AsSourceFile()) == ModuleKind.CommonJS)
        {
            // If the declaration happens to be in external module, report error that Object is a reserved identifier.
            errorSkippedOnNoEmit(name, Diagnostics.Duplicate_identifier_0_Compiler_reserves_name_1_in_top_level_scope_of_a_module, ScannerUtil.DeclarationNameToString(name), ScannerUtil.DeclarationNameToString(name));
        }
    }

    internal bool needCollisionCheckForIdentifier(Node node, Node identifier, string name)
    {
        if (identifier != null && identifier.Text() != name)
        {
            return false;
        }
        switch (node.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.PropertyAssignment:
                // it is ok to have member named '_super', '_this', `Promise`, etc. - member access is always qualified
                return false;
        }
        if ((node.Flags & NodeFlags.Ambient) != 0)
        {
            // ambient context - no codegen impact
            return false;
        }
        if (AstUtil.IsImportClause(node) || AstUtil.IsImportEqualsDeclaration(node) || AstUtil.IsImportSpecifier(node))
        {
            // type-only imports do not require collision checks against runtime values.
            if (AstUtil.IsTypeOnlyImportOrExportDeclaration(node))
            {
                return false;
            }
        }
        var root = AstUtil.GetRootDeclaration(node);
        if (AstUtil.IsParameterDeclaration(root) && AstUtil.NodeIsMissing(root.Parent.Body()))
        {
            // just an overload - no codegen impact
            return false;
        }
        return true;
    }

    internal void setNodeLinksForPrivateIdentifierScope(Node node)
    {
        var name = node.Name();
        if (AstUtil.IsPrivateIdentifier(name))
        {
            if (languageVersion < LanguageFeatureMinimumTarget.PrivateNamesAndClassStaticBlocks ||
                languageVersion < LanguageFeatureMinimumTarget.ClassAndClassElementDecorators ||
                !compilerOptions.GetUseDefineForClassFields())
            {
                for (var lexicalScope = AstUtil.GetEnclosingBlockScopeContainer(node); lexicalScope != null; lexicalScope = AstUtil.GetEnclosingBlockScopeContainer(lexicalScope))
                {
                    nodeLinks.Get(lexicalScope).flags |= NodeCheckFlags.ContainsClassWithPrivateIdentifiers;
                }
            }
        }
    }

    internal void recordPotentialCollisionWithWeakMapSetInGeneratedCode(Node node, Node name)
    {
        if (languageVersion <= ScriptTarget.ES2021 &&
            (needCollisionCheckForIdentifier(node, name, "WeakMap") || needCollisionCheckForIdentifier(node, name, "WeakSet")))
        {
            // The closure captures a block-local copy: capturing the parameter would allocate it on every call.
            var deferredNode = node;
            addDeferredDiagnostic(() =>
            {
                checkWeakMapSetCollision(deferredNode);
            });
        }
    }

    internal void checkWeakMapSetCollision(Node node)
    {
        var enclosingBlockScope = AstUtil.GetEnclosingBlockScopeContainer(node);
        if ((nodeLinks.Get(enclosingBlockScope).flags & NodeCheckFlags.ContainsClassWithPrivateIdentifiers) != 0)
        {
            var name = node.Name();
            if (name != null && AstUtil.IsIdentifier(name))
            {
                errorSkippedOnNoEmit(node, Diagnostics.Compiler_reserves_name_0_when_emitting_private_identifier_downlevel, name.Text());
            }
        }
    }

    internal void checkCollisionWithGlobalPromiseInGeneratedCode(Node node, Node name)
    {
        if (name == null || languageVersion >= ScriptTarget.ES2017 || !needCollisionCheckForIdentifier(node, name, "Promise"))
        {
            return;
        }
        // Uninstantiated modules shouldn't do this check
        if (AstUtil.IsModuleDeclaration(node) && AstUtil.GetModuleInstanceState(node) != ModuleInstanceState.Instantiated)
        {
            return;
        }
        // In case of variable declaration, node.parent is variable statement so look at the variable statement's parent
        var parent = AstUtil.GetDeclarationContainer(node);
        if (AstUtil.IsSourceFile(parent) && AstUtil.IsExternalOrCommonJSModule(parent.AsSourceFile()) && (parent.Flags & NodeFlags.HasAsyncFunctions) != 0)
        {
            // If the declaration happens to be in external module, report error that Promise is a reserved identifier.
            errorSkippedOnNoEmit(name, Diagnostics.Duplicate_identifier_0_Compiler_reserves_name_1_in_top_level_scope_of_a_module_containing_async_functions, ScannerUtil.DeclarationNameToString(name), ScannerUtil.DeclarationNameToString(name));
        }
    }

    internal void recordPotentialCollisionWithReflectInGeneratedCode(Node node, Node name)
    {
        if (name != null && languageVersion <= ScriptTarget.ES2021 && needCollisionCheckForIdentifier(node, name, "Reflect"))
        {
            // The closure captures a block-local copy: capturing the parameter would allocate it on every call.
            var deferredNode = node;
            addDeferredDiagnostic(() =>
            {
                checkReflectCollision(deferredNode);
            });
        }
    }

    internal void checkReflectCollision(Node node)
    {
        var hasCollision = false;
        if (AstUtil.IsClassExpression(node))
        {
            // ClassExpression names don't contribute to their containers, but do matter for any of their block-scoped members.
            foreach (var member in node.Members())
            {
                if ((nodeLinks.Get(member).flags & NodeCheckFlags.ContainsSuperPropertyInStaticInitializer) != 0)
                {
                    hasCollision = true;
                    break;
                }
            }
        }
        else if (AstUtil.IsFunctionExpression(node))
        {
            // FunctionExpression names don't contribute to their containers, but do matter for their contents
            if ((nodeLinks.Get(node).flags & NodeCheckFlags.ContainsSuperPropertyInStaticInitializer) != 0)
            {
                hasCollision = true;
            }
        }
        else
        {
            var container = AstUtil.GetEnclosingBlockScopeContainer(node);
            if (container != null && (nodeLinks.Get(container).flags & NodeCheckFlags.ContainsSuperPropertyInStaticInitializer) != 0)
            {
                hasCollision = true;
            }
        }
        if (hasCollision)
        {
            var name = node.Name();
            if (name != null && AstUtil.IsIdentifier(name))
            {
                errorSkippedOnNoEmit(node, Diagnostics.Duplicate_identifier_0_Compiler_reserves_name_1_when_emitting_super_references_in_static_initializers, ScannerUtil.DeclarationNameToString(name), "Reflect");
            }
        }
    }

    internal void checkClassNameCollisionWithObject(Node name)
    {
        if (name.Text() == "Object" && program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(name)) < ModuleKind.ES2015)
        {
            error(name, Diagnostics.Class_name_cannot_be_Object_when_targeting_ES5_and_above_with_module_0, moduleKind.String());
        }
    }

    internal Type checkTypeOfExpression(Node node)
    {
        checkExpression(node.Expression());
        return typeofType;
    }

    internal Type checkNonNullAssertion(Node node)
    {
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            // checkNonNullChain checks the same operand expression (node.Expression()),
            // so the child is still visited on this branch.
            return checkNonNullChain(node);
        }
        return GetNonNullableType(checkExpression(node.Expression()));
    }

    internal Type checkNonNullChain(Node node)
    {
        var leftType = checkExpression(node.Expression());
        var nonOptionalType = getOptionalExpressionType(leftType, node.Expression());
        return propagateOptionalTypeMarker(GetNonNullableType(nonOptionalType), node, nonOptionalType != leftType);
    }

    internal Type checkExpressionWithTypeArguments(Node node)
    {
        checkGrammarExpressionWithTypeArguments(node);
        checkSourceElements(node.TypeArguments());
        if (AstUtil.IsExpressionWithTypeArguments(node))
        {
            var parent = AstUtil.WalkUpParenthesizedExpressions(node.Parent);
            if (AstUtil.IsBinaryExpression(parent) && parent.AsBinaryExpression().OperatorToken.Kind == Kind.InstanceOfKeyword && isNodeDescendantOf(node, parent.AsBinaryExpression().Right))
            {
                error(node, Diagnostics.The_right_hand_side_of_an_instanceof_expression_must_not_be_an_instantiation_expression);
            }
        }
        Type exprType;
        if (AstUtil.IsExpressionWithTypeArguments(node))
        {
            exprType = checkExpression(node.Expression());
        }
        else
        {
            var exprName = node.AsTypeQueryNode().ExprName;
            if (AstUtil.IsThisIdentifier(exprName))
            {
                exprType = checkThisExpression(node.AsTypeQueryNode().ExprName);
            }
            else
            {
                exprType = checkExpression(node.AsTypeQueryNode().ExprName);
            }
        }
        return getInstantiationExpressionType(exprType, node);
    }

    internal Type getInstantiationExpressionType(Type exprType, Node node)
    {
        var typeArguments = node.TypeArgumentList();
        if (exprType == silentNeverType || isErrorType(exprType) || typeArguments == null)
        {
            return exprType;
        }
        var key = new InstantiationExpressionKey { nodeId = AstUtil.GetNodeId(node), typeId = exprType.id };
        var cached = instantiationExpressionTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var hasSomeApplicableSignature = false;
        Type nonApplicableType = null;
        Signature[] getInstantiatedSignatures(Signature[] signatures)
        {
            var applicableSignatures = CoreUtil.Filter(signatures, sig => len(sig.TypeParameters()) != 0 && hasCorrectTypeArgumentArity(sig, typeArguments.Nodes));
            return CoreUtil.SameMap(applicableSignatures, sig =>
            {
                var typeArgumentTypes = checkTypeArguments(sig, typeArguments.Nodes, true /*reportErrors*/, null);
                if (typeArgumentTypes != null)
                {
                    return getSignatureInstantiation(sig, typeArgumentTypes, AstUtil.IsInJSFile(sig.declaration), null);
                }
                return sig;
            });
        }
        Type getInstantiatedType(Type t)
        {
            var hasSignatures = false;
            var hasApplicableSignature = false;
            Type getInstantiatedTypePart(Type t)
            {
                if ((t.flags & TypeFlags.Object) != 0)
                {
                    var resolved = resolveStructuredTypeMembers(t);
                    var callSignatures = getInstantiatedSignatures(resolved.CallSignatures());
                    var constructSignatures = getInstantiatedSignatures(resolved.ConstructSignatures());
                    hasSignatures = hasSignatures || len(resolved.CallSignatures()) != 0 || len(resolved.ConstructSignatures()) != 0;
                    hasApplicableSignature = hasApplicableSignature || len(callSignatures) != 0 || len(constructSignatures) != 0;
                    if (!CoreUtil.Same(callSignatures, resolved.CallSignatures()) || !CoreUtil.Same(constructSignatures, resolved.ConstructSignatures()))
                    {
                        var symbol = newSymbol(SymbolFlags.None, AstUtil.InternalSymbolNameInstantiationExpression);
                        Debug.Assert(t.symbol != null, "Instantiation expression source type must have a symbol");
                        symbol.SetDeclarations(t.symbol.Declarations());
                        var result = newObjectType(ObjectFlags.Anonymous | ObjectFlags.InstantiationExpressionType, symbol);
                        setStructuredTypeMembers(result, resolved.getMembers(), callSignatures, constructSignatures, resolved.getIndexInfos());
                        result.AsInstantiationExpressionType().node = node;
                        return result;
                    }
                }
                else if ((t.flags & TypeFlags.InstantiableNonPrimitive) != 0)
                {
                    var constraint = getBaseConstraintOfType(t);
                    if (constraint != null)
                    {
                        var instantiated = getInstantiatedTypePart(constraint);
                        if (instantiated != constraint)
                        {
                            return instantiated;
                        }
                    }
                }
                else if ((t.flags & TypeFlags.Union) != 0)
                {
                    return mapType(t, getInstantiatedType);
                }
                else if ((t.flags & TypeFlags.Intersection) != 0)
                {
                    return getIntersectionType(CoreUtil.SameMap(t.AsIntersectionType().types, getInstantiatedTypePart));
                }
                return t;
            }
            var result = getInstantiatedTypePart(t);
            hasSomeApplicableSignature = hasSomeApplicableSignature || hasApplicableSignature;
            if (hasSignatures && !hasApplicableSignature)
            {
                if (nonApplicableType == null)
                {
                    nonApplicableType = t;
                }
            }
            return result;
        }
        var result = getInstantiatedType(exprType);
        instantiationExpressionTypes[key] = result;
        Type errorType;
        if (hasSomeApplicableSignature)
        {
            errorType = nonApplicableType;
        }
        else
        {
            errorType = exprType;
        }
        if (errorType != null)
        {
            var sourceFile = AstUtil.GetSourceFileOfNode(node);
            var loc = CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), typeArguments.Pos()), typeArguments.End());
            addDiagnostic(AstUtil.NewDiagnostic(sourceFile, loc, Diagnostics.Type_0_has_no_signatures_for_which_the_type_argument_list_is_applicable, TypeToString(errorType)));
        }
        return result;
    }

    internal Type checkSatisfiesExpression(Node node)
    {
        var typeNode = node.Type();
        checkSourceElement(typeNode);
        var exprType = checkExpression(node.Expression());
        var targetType = getTypeFromTypeNode(typeNode);
        if (isErrorType(targetType))
        {
            return targetType;
        }
        checkTypeAssignableToAndOptionallyElaborate(exprType, targetType, node, node.Expression(), Diagnostics.Type_0_does_not_satisfy_the_expected_type_1, null);
        return exprType;
    }

    internal Type checkMetaProperty(Node node)
    {
        checkGrammarMetaProperty(node.AsMetaProperty());
        switch (node.AsMetaProperty().KeywordToken)
        {
            case Kind.NewKeyword:
                return checkNewTargetMetaProperty(node);
            case Kind.ImportKeyword:
                if (AstUtil.IsImportPhaseMetaProperty(node))
                {
                    if (AstUtil.IsCallExpression(node.Parent))
                    {
                        Debug.Assert(node.Parent.Expression() != node, "Trying to get the type of a phase import meta-property in its call");
                    }
                    return errorType;
                }
                return checkImportMetaProperty(node);
        }
        throw new InvalidOperationException("Unhandled case in checkMetaProperty");
    }

    internal Type checkNewTargetMetaProperty(Node node)
    {
        var container = AstUtil.GetNewTargetContainer(node);
        if (container == null)
        {
            error(node, Diagnostics.Meta_property_0_is_only_allowed_in_the_body_of_a_function_declaration_function_expression_or_constructor, "new.target");
            return errorType;
        }
        if (AstUtil.IsConstructorDeclaration(container))
        {
            var symbol = getSymbolOfDeclaration(container.Parent);
            return getTypeOfSymbol(symbol);
        }
        var sym = getSymbolOfDeclaration(container);
        return getTypeOfSymbol(sym);
    }
}

public sealed partial class Checker
{
    internal Type checkImportMetaProperty(Node node)
    {
        if (ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext)
        {
            var sourceFileMetaData = program.GetSourceFileMetaData(AstUtil.GetSourceFileOfNode(node).PathKey());
            if (sourceFileMetaData.ImpliedNodeFormat != ModuleKind.ESNext)
            {
                error(node, Diagnostics.The_import_meta_meta_property_is_not_allowed_in_files_which_will_build_into_CommonJS_output);
            }
        }
        else if (moduleKind < ModuleKind.ES2020 && moduleKind != ModuleKind.System)
        {
            error(node, Diagnostics.The_import_meta_meta_property_is_only_allowed_when_the_module_option_is_es2020_es2022_esnext_system_node16_node18_node20_or_nodenext);
        }
        var file = AstUtil.GetSourceFileOfNode(node);
        Debug.Assert((file.Flags & NodeFlags.PossiblyContainsImportMeta) != 0, "Containing file is missing import meta node flag.");
        if (node.Name().Text() == "meta")
        {
            return getGlobalImportMetaType();
        }
        return errorType;
    }

    // !!! This is effectively a helper for GetSymbolAtLocation and GetTypeAtLocation
    internal Type checkMetaPropertyKeyword(Node node) => errorType;

    internal Type checkDeleteExpression(Node node)
    {
        checkExpression(node.Expression());
        var expr = AstUtil.SkipParentheses(node.Expression());
        if (!AstUtil.IsAccessExpression(expr))
        {
            error(expr, Diagnostics.The_operand_of_a_delete_operator_must_be_a_property_reference);
            return booleanType;
        }
        if (AstUtil.IsPropertyAccessExpression(expr) && AstUtil.IsPrivateIdentifier(expr.Name()))
        {
            error(expr, Diagnostics.The_operand_of_a_delete_operator_cannot_be_a_private_identifier);
        }
        var symbol = getExportSymbolOfValueSymbolIfExported(getResolvedSymbolOrNil(expr));
        if (symbol != null)
        {
            if (isReadonlySymbol(symbol))
            {
                error(expr, Diagnostics.The_operand_of_a_delete_operator_cannot_be_a_read_only_property);
            }
            else
            {
                checkDeleteExpressionMustBeOptional(expr, symbol);
            }
        }
        return booleanType;
    }

    internal void checkDeleteExpressionMustBeOptional(Node expr, Symbol symbol)
    {
        var t = getTypeOfSymbol(symbol);
        if (strictNullChecks && (t.flags & (TypeFlags.AnyOrUnknown | TypeFlags.Never)) == 0)
        {
            bool isOptional;
            if (exactOptionalPropertyTypes)
            {
                isOptional = (symbol.Flags() & SymbolFlags.Optional) != 0;
            }
            else
            {
                isOptional = hasTypeFacts(t, TypeFacts.IsUndefined);
            }
            if (!isOptional)
            {
                error(expr, Diagnostics.The_operand_of_a_delete_operator_must_be_optional);
            }
        }
    }

    internal Type checkVoidExpression(Node node)
    {
        checkNodeDeferred(node);
        return undefinedWideningType;
    }

    internal Type checkAwaitExpression(Node node)
    {
        checkGrammarAwaitOrAwaitUsing(node);
        var operandType = checkExpression(node.Expression());
        var awaitedType = checkAwaitedType(operandType, true /*withAlias*/, node, Diagnostics.Type_of_await_operand_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member);
        if (awaitedType == operandType && !isErrorType(awaitedType) && (operandType.flags & TypeFlags.AnyOrUnknown) == 0)
        {
            addErrorOrSuggestion(false, createDiagnosticForNode(node, Diagnostics.X_await_has_no_effect_on_the_type_of_this_expression));
        }
        return awaitedType;
    }

    internal Type checkPrefixUnaryExpression(Node node)
    {
        var expr = node.AsPrefixUnaryExpression();
        var operandType = checkExpression(expr.Operand);
        if (operandType == silentNeverType)
        {
            return silentNeverType;
        }
        switch (expr.Operand.Kind)
        {
            case Kind.NumericLiteral:
                switch (expr.Operator)
                {
                    case Kind.MinusToken:
                        return getFreshTypeOfLiteralType(getNumberLiteralType(-JsNumUtil.FromString(expr.Operand.Text())));
                    case Kind.PlusToken:
                        return getFreshTypeOfLiteralType(getNumberLiteralType(+JsNumUtil.FromString(expr.Operand.Text())));
                }
                break;
            case Kind.BigIntLiteral:
                if (expr.Operator == Kind.MinusToken)
                {
                    return getFreshTypeOfLiteralType(getBigIntLiteralType(JsNumUtil.NewPseudoBigInt(JsNumUtil.ParsePseudoBigInt(expr.Operand.Text()), true /*negative*/)));
                }
                break;
        }
        switch (expr.Operator)
        {
            case Kind.PlusToken:
            case Kind.MinusToken:
            case Kind.TildeToken:
                checkNonNullType(operandType, expr.Operand);
                if (maybeTypeOfKindConsideringBaseConstraint(operandType, TypeFlags.ESSymbolLike))
                {
                    error(expr.Operand, Diagnostics.The_0_operator_cannot_be_applied_to_type_symbol, ScannerUtil.TokenToString(expr.Operator));
                }
                if (expr.Operator == Kind.PlusToken)
                {
                    if (maybeTypeOfKindConsideringBaseConstraint(operandType, TypeFlags.BigIntLike))
                    {
                        error(expr.Operand, Diagnostics.Operator_0_cannot_be_applied_to_type_1, ScannerUtil.TokenToString(expr.Operator), TypeToString(getBaseTypeOfLiteralType(operandType)));
                    }
                    return numberType;
                }
                return getUnaryResultType(operandType);
            case Kind.ExclamationToken:
            {
                checkTruthinessOfType(operandType, expr.Operand);
                var facts = getTypeFacts(operandType, TypeFacts.Truthy | TypeFacts.Falsy);
                if (facts == TypeFacts.Truthy)
                {
                    return falseType;
                }
                if (facts == TypeFacts.Falsy)
                {
                    return trueType;
                }
                return booleanType;
            }
            case Kind.PlusPlusToken:
            case Kind.MinusMinusToken:
            {
                var ok = checkArithmeticOperandType(expr.Operand, checkNonNullType(operandType, expr.Operand), Diagnostics.An_arithmetic_operand_must_be_of_type_any_number_bigint_or_an_enum_type, false);
                if (ok)
                {
                    // run check only if former checks succeeded to avoid reporting cascading errors
                    checkReferenceExpression(expr.Operand, Diagnostics.The_operand_of_an_increment_or_decrement_operator_must_be_a_variable_or_a_property_access, Diagnostics.The_operand_of_an_increment_or_decrement_operator_may_not_be_an_optional_property_access);
                }
                return getUnaryResultType(operandType);
            }
        }
        return errorType;
    }

    internal Type checkPostfixUnaryExpression(Node node)
    {
        var expr = node.AsPostfixUnaryExpression();
        var operandType = checkExpression(expr.Operand);
        if (operandType == silentNeverType)
        {
            return silentNeverType;
        }
        var ok = checkArithmeticOperandType(expr.Operand, checkNonNullType(operandType, expr.Operand), Diagnostics.An_arithmetic_operand_must_be_of_type_any_number_bigint_or_an_enum_type, false);
        if (ok)
        {
            // run check only if former checks succeeded to avoid reporting cascading errors
            checkReferenceExpression(expr.Operand, Diagnostics.The_operand_of_an_increment_or_decrement_operator_must_be_a_variable_or_a_property_access, Diagnostics.The_operand_of_an_increment_or_decrement_operator_may_not_be_an_optional_property_access);
        }
        return getUnaryResultType(operandType);
    }

    internal Type getUnaryResultType(Type operandType)
    {
        if (maybeTypeOfKind(operandType, TypeFlags.BigIntLike))
        {
            if (isTypeAssignableToKind(operandType, TypeFlags.AnyOrUnknown) || maybeTypeOfKind(operandType, TypeFlags.NumberLike))
            {
                return numberOrBigIntType;
            }
            return bigintType;
        }
        // If it's not a bigint type, implicit coercion will result in a number
        return numberType;
    }

    internal Type checkConditionalExpression(Node node, CheckMode checkMode)
    {
        var cond = node.AsConditionalExpression();
        var t = checkTruthinessExpression(cond.Condition, checkMode);
        checkTestingKnownTruthyCallableOrAwaitableOrEnumMemberType(cond.Condition, t, cond.WhenTrue);
        var type1 = checkExpressionEx(cond.WhenTrue, checkMode);
        var type2 = checkExpressionEx(cond.WhenFalse, checkMode);
        return getUnionTypeEx([type1, type2], UnionReduction.Subtype, null, null);
    }

    internal Type checkTruthinessExpression(Node node, CheckMode checkMode) => checkTruthinessOfType(checkExpressionEx(node, checkMode), node);

    internal Type checkSpreadExpression(Node node, CheckMode checkMode)
    {
        var arrayOrIterableType = checkExpressionEx(node.Expression(), checkMode);
        return checkIteratedTypeOrElementType(IterationUse.Spread, arrayOrIterableType, undefinedType, node.Expression());
    }

    internal Type checkYieldExpression(Node node)
    {
        checkGrammarYieldExpression(node);
        // Always check the operand so its identifiers are resolved even when the yield is
        // outside a generator, keeping diagnostics stable regardless of traversal order.
        Type yieldExpressionType;
        if (node.Expression() != null)
        {
            yieldExpressionType = checkExpression(node.Expression());
        }
        else
        {
            yieldExpressionType = undefinedWideningType;
        }
        var fn = AstUtil.GetContainingFunction(node);
        if (fn == null)
        {
            return anyType;
        }
        var functionFlags = AstUtil.GetFunctionFlags(fn);
        if ((functionFlags & FunctionFlags.Generator) == 0)
        {
            // If the user's code is syntactically correct, the func should always have a star. After all, we are in a yield context.
            return anyType;
        }
        var isAsync = (functionFlags & FunctionFlags.Async) != 0;
        if (node.AsYieldExpression().AsteriskToken != null)
        {
            // Async generator functions prior to ES2018 require the __await, __asyncDelegator,
            // and __asyncValues helpers
            if (isAsync && languageVersion < LanguageFeatureMinimumTarget.AsyncGenerators)
            {
                checkExternalEmitHelpers(node, ExternalEmitHelpers.AsyncDelegatorIncludes);
            }
        }
        // There is no point in doing an assignability check if the function
        // has no explicit return type because the return type is directly computed
        // from the yield expressions.
        var returnType = getReturnTypeFromAnnotation(fn);
        if (returnType != null && (returnType.flags & TypeFlags.Union) != 0)
        {
            returnType = filterType(returnType, t => checkGeneratorInstantiationAssignabilityToReturnType(t, functionFlags, null /*errorNode*/));
        }
        IterationTypes iterationTypes = default;
        if (returnType != null)
        {
            iterationTypes = getIterationTypesOfGeneratorFunctionReturnType(returnType, isAsync);
        }
        var signatureYieldType = iterationTypes.yieldType ?? anyType;
        var signatureNextType = iterationTypes.nextType ?? anyType;
        var yieldedType = getYieldedTypeOfYieldExpression(node, yieldExpressionType, signatureNextType, isAsync);
        if (returnType != null && yieldedType != null)
        {
            checkTypeAssignableToAndOptionallyElaborate(yieldedType, signatureYieldType, node.Expression() ?? node, node.Expression(), null, null);
        }
        if (node.AsYieldExpression().AsteriskToken != null)
        {
            var use = CoreUtil.IfElse(isAsync, IterationUse.AsyncYieldStar, IterationUse.YieldStar);
            return getIterationTypeOfIterable(use, IterationTypeKind.Return, yieldExpressionType, node.Expression()) ?? anyType;
        }
        if (returnType != null)
        {
            return getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Next, returnType, isAsync) ?? anyType;
        }
        var t = getContextualIterationType(IterationTypeKind.Next, fn);
        if (t == null)
        {
            t = anyType;
            if (noImplicitAny && !expressionResultIsUnused(node))
            {
                var contextualType = getContextualType(node, ContextFlags.None);
                if (contextualType == null || IsTypeAny(contextualType))
                {
                    error(node, Diagnostics.X_yield_expression_implicitly_results_in_an_any_type_because_its_containing_generator_lacks_a_return_type_annotation);
                }
            }
        }
        return t;
    }

    internal Type getYieldedTypeOfYieldExpression(Node node, Type expressionType, Type sentType, bool isAsync)
    {
        var errorNode = node.Expression() ?? node;
        var isYieldStar = node.AsYieldExpression().AsteriskToken != null;
        // A `yield*` expression effectively yields everything that its operand yields
        var yieldedType = expressionType;
        if (isYieldStar)
        {
            yieldedType = checkIteratedTypeOrElementType(CoreUtil.IfElse(isAsync, IterationUse.AsyncYieldStar, IterationUse.YieldStar), expressionType, sentType, errorNode);
        }
        if (!isAsync)
        {
            return yieldedType;
        }
        return getAwaitedTypeEx(yieldedType, errorNode, CoreUtil.IfElse(isYieldStar,
            Diagnostics.Type_of_iterated_elements_of_a_yield_Asterisk_operand_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member,
            Diagnostics.Type_of_yield_operand_in_an_async_generator_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member));
    }

    internal Type checkSyntheticExpression(Node node)
    {
        var t = (Type)node.AsSyntheticExpression().Type;
        if (node.AsSyntheticExpression().IsSpread)
        {
            return getIndexedAccessType(t, numberType);
        }
        return t;
    }

    internal Type checkIdentifier(Node node, CheckMode checkMode)
    {
        if (AstUtil.IsThisInTypeQuery(node))
        {
            return checkThisExpression(node);
        }
        var symbol = getResolvedSymbol(node);
        if (symbol == unknownSymbol)
        {
            return errorType;
        }
        if (symbol == argumentsSymbol)
        {
            if (isInPropertyInitializerOrClassStaticBlock(node, true /*ignoreArrowFunctions*/))
            {
                error(node, Diagnostics.X_arguments_cannot_be_referenced_in_property_initializers_or_class_static_initialization_blocks);
                return errorType;
            }
            return getTypeOfSymbol(symbol);
        }
        if (shouldMarkIdentifierAliasReferenced(node))
        {
            markLinkedReferences(node, ReferenceHint.Identifier, null /*propSymbol*/, null /*parentType*/);
        }
        var localOrExportSymbol = getExportSymbolOfValueSymbolIfExported(symbol);
        var targetSymbol = resolveAliasWithDeprecationCheck(localOrExportSymbol, node);
        if (len(targetSymbol.Declarations()) != 0 && isDeprecatedSymbol(targetSymbol) && isUncalledFunctionReference(node, targetSymbol))
        {
            addDeprecatedSuggestion(node, targetSymbol.Declarations(), node.Text());
        }
        var declaration = localOrExportSymbol.ValueDeclaration();
        var immediateDeclaration = declaration;
        // If the identifier is declared in a binding pattern for which we're currently computing the implied type and the
        // reference occurs with the same binding pattern, return the non-inferrable any type. This for example occurs in
        // 'const [a, b = a + 1] = [2]' when we're computing the contextual type for the array literal '[2]'.
        if (declaration != null && declaration.Kind == Kind.BindingElement && contextualBindingPatterns != null && contextualBindingPatterns.Contains(declaration.Parent) &&
            AstUtil.FindAncestor(node, declaration, static (declaration, parent) => parent == declaration.Parent) != null) // state: no closure per call
        {
            return nonInferrableAnyType;
        }
        var t = getNarrowedTypeOfSymbol(localOrExportSymbol, node);
        var assignmentKind = getAssignmentTargetKind(node);
        if (assignmentKind != AssignmentKind.None)
        {
            if ((localOrExportSymbol.Flags() & SymbolFlags.Variable) == 0 && !(AstUtil.IsInJSFile(node) && (localOrExportSymbol.Flags() & SymbolFlags.ValueModule) != 0))
            {
                Message assignmentError;
                if ((localOrExportSymbol.Flags() & SymbolFlags.Enum) != 0)
                {
                    assignmentError = Diagnostics.Cannot_assign_to_0_because_it_is_an_enum;
                }
                else if ((localOrExportSymbol.Flags() & SymbolFlags.Class) != 0)
                {
                    assignmentError = Diagnostics.Cannot_assign_to_0_because_it_is_a_class;
                }
                else if ((localOrExportSymbol.Flags() & SymbolFlags.Module) != 0)
                {
                    assignmentError = Diagnostics.Cannot_assign_to_0_because_it_is_a_namespace;
                }
                else if ((localOrExportSymbol.Flags() & SymbolFlags.Function) != 0)
                {
                    assignmentError = Diagnostics.Cannot_assign_to_0_because_it_is_a_function;
                }
                else if ((localOrExportSymbol.Flags() & SymbolFlags.Alias) != 0)
                {
                    assignmentError = Diagnostics.Cannot_assign_to_0_because_it_is_an_import;
                }
                else
                {
                    assignmentError = Diagnostics.Cannot_assign_to_0_because_it_is_not_a_variable;
                }
                error(node, assignmentError, symbolToString(symbol));
                return errorType;
            }
            if (isReadonlySymbol(localOrExportSymbol))
            {
                if ((localOrExportSymbol.Flags() & SymbolFlags.Variable) != 0)
                {
                    error(node, Diagnostics.Cannot_assign_to_0_because_it_is_a_constant, symbolToString(symbol));
                }
                else
                {
                    error(node, Diagnostics.Cannot_assign_to_0_because_it_is_a_read_only_property, symbolToString(symbol));
                }
                return errorType;
            }
        }
        var isAlias = (localOrExportSymbol.Flags() & SymbolFlags.Alias) != 0;
        // We only narrow variables and parameters occurring in a non-assignment position. For all other
        // entities we simply return the declared type.
        if ((localOrExportSymbol.Flags() & SymbolFlags.Variable) != 0)
        {
            if (assignmentKind == AssignmentKind.Definite)
            {
                if (isInCompoundLikeAssignment(node))
                {
                    return getBaseTypeOfLiteralType(t);
                }
                return t;
            }
        }
        else if (isAlias)
        {
            declaration = getDeclarationOfAliasSymbol(symbol);
        }
        else
        {
            return t;
        }
        if (declaration == null)
        {
            return t;
        }
        t = getNarrowableTypeForReference(t, node, checkMode);
        // The declaration container is the innermost function that encloses the declaration of the variable
        // or parameter. The flow container is the innermost function starting with which we analyze the control
        // flow graph to determine the control flow based type.
        var isParameter = AstUtil.GetRootDeclaration(declaration).Kind == Kind.Parameter;
        var declarationContainer = getControlFlowContainer(declaration);
        var flowContainer = getControlFlowContainer(node);
        var isOuterVariable = flowContainer != declarationContainer;
        var isSpreadDestructuringAssignmentTarget = node.Parent != null && node.Parent.Parent != null && AstUtil.IsSpreadAssignment(node.Parent) && isDestructuringAssignmentTarget(node.Parent.Parent);
        var isModuleExports = (symbol.Flags() & SymbolFlags.ModuleExports) != 0;
        var typeIsAutomatic = t == autoType || t == autoArrayType;
        var isAutomaticTypeInNonNull = typeIsAutomatic && node.Parent.Kind == Kind.NonNullExpression;
        // When the control flow originates in a function expression, arrow function, method, or accessor, and
        // we are referencing a closed-over const variable or parameter or mutable local variable past its last
        // assignment, we extend the origin of the control flow analysis to include the immediately enclosing
        // control flow container.
        while (flowContainer != declarationContainer &&
            (AstUtil.IsFunctionExpressionOrArrowFunction(flowContainer) || AstUtil.IsObjectLiteralOrClassExpressionMethodOrAccessor(flowContainer)) &&
            (isConstantVariable(localOrExportSymbol) && t != autoArrayType || isParameterOrMutableLocalVariable(localOrExportSymbol) && isPastLastAssignment(localOrExportSymbol, node)))
        {
            flowContainer = getControlFlowContainer(flowContainer);
        }
        // We only look for uninitialized variables in strict null checking mode, and only when we can analyze
        // the entire control flow graph from the variable's declaration (i.e. when the flow container and
        // declaration container are the same).
        var isNeverInitialized = immediateDeclaration != null && AstUtil.IsVariableDeclaration(immediateDeclaration) && !AstUtil.IsForInOrOfStatement(immediateDeclaration.Parent.Parent) &&
            immediateDeclaration.Initializer() == null && immediateDeclaration.AsVariableDeclaration().ExclamationToken == null &&
            isMutableLocalVariableDeclaration(immediateDeclaration) && !isSymbolAssignedDefinitely(symbol);
        var assumeInitialized = isParameter ||
            isAlias ||
            (isOuterVariable && !isNeverInitialized) ||
            isSpreadDestructuringAssignmentTarget ||
            isModuleExports ||
            isSameScopedBindingElement(node, declaration) ||
            t != autoType && t != autoArrayType && (!strictNullChecks || (t.flags & (TypeFlags.AnyOrUnknown | TypeFlags.Void)) != 0 || IsInTypeQuery(node) || isInAmbientOrTypeNode(node) || node.Parent.Kind == Kind.ExportSpecifier) ||
            AstUtil.IsNonNullExpression(node.Parent) ||
            AstUtil.IsVariableDeclaration(declaration) && declaration.AsVariableDeclaration().ExclamationToken != null ||
            (declaration.Flags & NodeFlags.Ambient) != 0;
        Type initialType;
        if (isAutomaticTypeInNonNull)
        {
            initialType = undefinedType;
        }
        else if (assumeInitialized && isParameter)
        {
            initialType = removeOptionalityFromDeclaredType(t, declaration);
        }
        else if (assumeInitialized)
        {
            initialType = t;
        }
        else if (typeIsAutomatic)
        {
            initialType = undefinedType;
        }
        else
        {
            initialType = getOptionalType(t, false /*isProperty*/);
        }
        Type flowType;
        if (isAutomaticTypeInNonNull)
        {
            flowType = GetNonNullableType(getFlowTypeOfReferenceEx(node, t, initialType, flowContainer, null));
        }
        else
        {
            flowType = getFlowTypeOfReferenceEx(node, t, initialType, flowContainer, null);
        }
        // A variable is considered uninitialized when it is possible to analyze the entire control flow graph
        // from declaration to use, and when the variable's declared type doesn't include undefined but the
        // control flow based type does include undefined.
        if (!isEvolvingArrayOperationTarget(node) && (t == autoType || t == autoArrayType))
        {
            if (flowType == autoType || flowType == autoArrayType)
            {
                if (noImplicitAny)
                {
                    error(AstUtil.GetNameOfDeclaration(declaration), Diagnostics.Variable_0_implicitly_has_type_1_in_some_locations_where_its_type_cannot_be_determined, symbolToString(symbol), TypeToString(flowType));
                    error(node, Diagnostics.Variable_0_implicitly_has_an_1_type, symbolToString(symbol), TypeToString(flowType));
                }
                return convertAutoToAny(flowType);
            }
        }
        else if (!assumeInitialized && !containsUndefinedType(t) && containsUndefinedType(flowType))
        {
            error(node, Diagnostics.Variable_0_is_used_before_being_assigned, symbolToString(symbol));
            // Return the declared type to reduce follow-on errors
            return t;
        }
        if (assignmentKind != AssignmentKind.None)
        {
            // Identifier is target of a compound assignment
            return getBaseTypeOfLiteralType(flowType);
        }
        return flowType;
    }
}

public sealed partial class Checker
{
    internal bool isSameScopedBindingElement(Node node, Node declaration)
    {
        if (AstUtil.IsBindingElement(declaration))
        {
            var bindingElement = AstUtil.FindAncestor(node, AstUtil.IsBindingElement);
            return bindingElement != null && AstUtil.GetRootDeclaration(bindingElement) == AstUtil.GetRootDeclaration(declaration);
        }
        return false;
    }

    // Remove undefined from the annotated type of a parameter when there is an initializer (that doesn't include undefined)
    internal Type removeOptionalityFromDeclaredType(Type declaredType, Node declaration)
    {
        var removeUndefined = strictNullChecks && AstUtil.IsParameterDeclaration(declaration) && declaration.Initializer() != null && hasTypeFacts(declaredType, TypeFacts.IsUndefined) && !parameterInitializerContainsUndefined(declaration);
        if (removeUndefined)
        {
            return getTypeWithFacts(declaredType, TypeFacts.NEUndefined);
        }
        return declaredType;
    }

    internal bool parameterInitializerContainsUndefined(Node declaration)
    {
        ref var links = ref nodeLinks.Get(declaration);
        if ((links.flags & NodeCheckFlags.InitializerIsUndefinedComputed) == 0)
        {
            if (!pushTypeResolution(declaration, TypeSystemPropertyName.InitializerIsUndefined))
            {
                reportCircularityError(declaration.Symbol());
                return true;
            }
            var containsUndefined = hasTypeFacts(checkDeclarationInitializer(declaration, CheckMode.Normal, null), TypeFacts.IsUndefined);
            if (!popTypeResolution())
            {
                reportCircularityError(declaration.Symbol());
                return true;
            }
            if ((links.flags & NodeCheckFlags.InitializerIsUndefinedComputed) == 0)
            {
                links.flags |= NodeCheckFlags.InitializerIsUndefinedComputed | CoreUtil.IfElse(containsUndefined, NodeCheckFlags.InitializerIsUndefined, (NodeCheckFlags)0);
            }
        }
        return (links.flags & NodeCheckFlags.InitializerIsUndefined) != 0;
    }

    internal bool isInAmbientOrTypeNode(Node node) =>
        (node.Flags & NodeFlags.Ambient) != 0 || AstUtil.FindAncestor(node, n =>
            AstUtil.IsInterfaceDeclaration(n) || AstUtil.IsTypeAliasDeclaration(n) || AstUtil.IsJSTypeAliasDeclaration(n) || AstUtil.IsTypeLiteralNode(n)) != null;

    internal Type checkPropertyAccessExpression(Node node, CheckMode checkMode, bool writeOnly)
    {
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            return checkPropertyAccessChain(node, checkMode);
        }
        var expr = node.Expression();
        return checkPropertyAccessExpressionOrQualifiedName(node, expr, checkNonNullExpression(expr), node.Name(), checkMode, writeOnly);
    }

    internal Type checkPropertyAccessChain(Node node, CheckMode checkMode)
    {
        var leftType = checkExpression(node.Expression());
        var nonOptionalType = getOptionalExpressionType(leftType, node.Expression());
        return propagateOptionalTypeMarker(checkPropertyAccessExpressionOrQualifiedName(node, node.Expression(), checkNonNullType(nonOptionalType, node.Expression()), node.Name(), checkMode, false), node, nonOptionalType != leftType);
    }

    internal Type checkPropertyAccessExpressionOrQualifiedName(Node node, Node left, Type leftType, Node right, CheckMode checkMode, bool writeOnly)
    {
        var parentSymbol = getResolvedSymbolOrNil(left);
        var assignmentKind = getAssignmentTargetKind(node);
        var widenedType = leftType;
        if (assignmentKind != AssignmentKind.None || isMethodAccessForCall(node))
        {
            widenedType = getWidenedType(leftType);
        }
        var apparentType = getApparentType(widenedType);
        var isAnyLike = IsTypeAny(apparentType) || apparentType == silentNeverType;
        Symbol prop = null;
        if (AstUtil.IsPrivateIdentifier(right))
        {
            if (languageVersion < LanguageFeatureMinimumTarget.PrivateNamesAndClassStaticBlocks ||
                languageVersion < LanguageFeatureMinimumTarget.ClassAndClassElementDecorators ||
                !compilerOptions.GetUseDefineForClassFields())
            {
                if (assignmentKind != AssignmentKind.None)
                {
                    checkExternalEmitHelpers(node, ExternalEmitHelpers.ClassPrivateFieldSet);
                }
                if (assignmentKind != AssignmentKind.Definite)
                {
                    checkExternalEmitHelpers(node, ExternalEmitHelpers.ClassPrivateFieldGet);
                }
            }
            var lexicallyScopedSymbol = lookupSymbolForPrivateIdentifierDeclaration(right.Text(), right);
            if (assignmentKind != AssignmentKind.None && lexicallyScopedSymbol != null && lexicallyScopedSymbol.ValueDeclaration() != null && AstUtil.IsMethodDeclaration(lexicallyScopedSymbol.ValueDeclaration()))
            {
                grammarErrorOnNode(right, Diagnostics.Cannot_assign_to_private_method_0_Private_methods_are_not_writable, right.Text());
            }
            if (isAnyLike)
            {
                if (lexicallyScopedSymbol != null)
                {
                    if (isErrorType(apparentType))
                    {
                        return errorType;
                    }
                    return apparentType;
                }
                if (getContainingClassExcludingClassDecorators(right) == null)
                {
                    grammarErrorOnNode(right, Diagnostics.Private_identifiers_are_not_allowed_outside_class_bodies);
                    return anyType;
                }
            }
            if (lexicallyScopedSymbol != null)
            {
                prop = getPrivateIdentifierPropertyOfType(leftType, lexicallyScopedSymbol);
            }
            if (prop == null)
            {
                // Check for private-identifier-specific shadowing and lexical-scoping errors.
                if (checkPrivateIdentifierPropertyAccess(leftType, right, lexicallyScopedSymbol))
                {
                    return errorType;
                }
                var containingClass = getContainingClassExcludingClassDecorators(right);
                if (containingClass != null && AstUtil.IsPlainJSFile(AstUtil.GetSourceFileOfNode(containingClass), compilerOptions.CheckJs))
                {
                    grammarErrorOnNode(right, Diagnostics.Private_field_0_must_be_declared_in_an_enclosing_class, right.Text());
                }
            }
            else
            {
                var isSetonlyAccessor = (prop.Flags() & SymbolFlags.SetAccessor) != 0 && (prop.Flags() & SymbolFlags.GetAccessor) == 0;
                if (isSetonlyAccessor && assignmentKind != AssignmentKind.Definite)
                {
                    error(node, Diagnostics.Private_accessor_was_defined_without_a_getter);
                }
            }
        }
        else
        {
            if (isAnyLike)
            {
                if (AstUtil.IsIdentifier(left) && parentSymbol != null)
                {
                    markLinkedReferences(node, ReferenceHint.Property, null /*propSymbol*/, leftType);
                }
                if (isErrorType(apparentType))
                {
                    return errorType;
                }
                return apparentType;
            }
            prop = getPropertyOfTypeEx(apparentType, right.Text(), isConstEnumObjectType(apparentType) /*skipObjectFunctionPropertyAugment*/, node.Kind == Kind.QualifiedName /*includeTypeOnlyMembers*/);
        }
        markLinkedReferences(node, ReferenceHint.Property, prop, leftType);
        Type propType;
        if (prop == null)
        {
            IndexInfo indexInfo = null;
            if (!AstUtil.IsPrivateIdentifier(right) && (assignmentKind == AssignmentKind.None || !isGenericObjectType(leftType) || isThisTypeParameter(leftType)))
            {
                indexInfo = getApplicableIndexInfoForName(apparentType, right.Text());
            }
            if (indexInfo == null)
            {
                var isUncheckedJS = isUncheckedJSSuggestion(node, leftType.symbol, true /*excludeClasses*/);
                if (!isUncheckedJS && isJSLiteralType(leftType))
                {
                    return anyType;
                }
                if (leftType.symbol == globalThisSymbol)
                {
                    var globalSymbol = globalThisSymbol.Exports().Get(right.Text());
                    if (globalSymbol != null && (globalSymbol.Flags() & SymbolFlags.BlockScoped) != 0)
                    {
                        error(right, Diagnostics.Property_0_does_not_exist_on_type_1, right.Text(), TypeToString(leftType));
                    }
                    else if (noImplicitAny)
                    {
                        error(right, Diagnostics.Element_implicitly_has_an_any_type_because_type_0_has_no_index_signature, TypeToString(leftType));
                    }
                    return anyType;
                }
                if (right.Text() != "" && !checkAndReportErrorForExtendingInterface(node))
                {
                    addDeferredNonexistentPropertyDiagnostic(right, leftType, apparentType, isUncheckedJS);
                }
                return errorType;
            }
            if (indexInfo.isReadonly && (AstUtil.IsAssignmentTarget(node) || isDeleteTarget(node)))
            {
                error(node, Diagnostics.Index_signature_in_type_0_only_permits_reading, TypeToString(apparentType));
            }
            propType = indexInfo.valueType;
            if (compilerOptions.NoUncheckedIndexedAccess == Tristate.TSTrue && getAssignmentTargetKind(node) != AssignmentKind.Definite)
            {
                propType = getUnionType([propType, missingType]);
            }
            if (compilerOptions.NoPropertyAccessFromIndexSignature == Tristate.TSTrue && AstUtil.IsPropertyAccessExpression(node))
            {
                error(right, Diagnostics.Property_0_comes_from_an_index_signature_so_it_must_be_accessed_with_0, right.Text());
            }
            if (indexInfo.declaration != null && IsDeprecatedDeclaration(indexInfo.declaration))
            {
                addDeprecatedSuggestion(right, [indexInfo.declaration], right.Text());
            }
        }
        else
        {
            var targetPropSymbol = resolveAliasWithDeprecationCheck(prop, right);
            if (isDeprecatedSymbol(targetPropSymbol) && isUncalledFunctionReference(node, targetPropSymbol) && targetPropSymbol.Declarations() != null)
            {
                addDeprecatedSuggestion(right, targetPropSymbol.Declarations(), right.Text());
            }
            checkPropertyNotUsedBeforeDeclaration(prop, node, right);
            markPropertyAsReferenced(prop, node, isSelfTypeAccess(left, parentSymbol));
            symbolNodeLinks.Get(node).resolvedSymbol = prop;
            checkPropertyAccessibility(node, left.Kind == Kind.SuperKeyword, AstUtil.IsWriteAccess(node), apparentType, prop);
            if (isAssignmentToReadonlyEntity(node, prop, assignmentKind))
            {
                error(right, Diagnostics.Cannot_assign_to_0_because_it_is_a_read_only_property, right.Text());
                return errorType;
            }
            if (isThisPropertyAccessInConstructor(node, prop))
            {
                propType = autoType;
            }
            else if (writeOnly || AstUtil.IsWriteOnlyAccess(node))
            {
                propType = getWriteTypeOfSymbol(prop);
            }
            else
            {
                propType = getTypeOfSymbol(prop);
            }
        }
        return getFlowTypeOfAccessExpression(node, prop, propType, right, checkMode);
    }

    internal Type getFlowTypeOfAccessExpression(Node node, Symbol prop, Type propType, Node errorNode, CheckMode checkMode)
    {
        // Only compute control flow type if this is a property access expression that isn't an
        // assignment target, and the referenced property was declared as a variable, property,
        // accessor, or optional method.
        var assignmentKind = getAssignmentTargetKind(node);
        if (assignmentKind == AssignmentKind.Definite)
        {
            return removeMissingType(propType, prop != null && (prop.Flags() & SymbolFlags.Optional) != 0);
        }
        if (prop != null && (prop.Flags() & (SymbolFlags.Variable | SymbolFlags.Property | SymbolFlags.Accessor)) == 0 && !((prop.Flags() & SymbolFlags.Method) != 0 && (propType.flags & TypeFlags.Union) != 0))
        {
            return propType;
        }
        if (propType == autoType)
        {
            return getFlowTypeOfProperty(node, prop);
        }
        propType = getNarrowableTypeForReference(propType, node, checkMode);
        // If strict null checks and strict property initialization checks are enabled, if we have
        // a this.xxx property access, if the property is an instance property without an initializer,
        // and if we are in a constructor of the same class as the property declaration, assume that
        // the property is uninitialized at the top of the control flow.
        var assumeUninitialized = false;
        if (strictNullChecks && prop != null)
        {
            var declaration = prop.ValueDeclaration();
            if (declaration != null)
            {
                if (strictPropertyInitialization && AstUtil.IsAccessExpression(node) && node.Expression().Kind == Kind.ThisKeyword)
                {
                    if (isPropertyWithoutInitializer(declaration) && !AstUtil.IsStatic(declaration))
                    {
                        var flowContainer = getControlFlowContainer(node);
                        if (AstUtil.IsConstructorDeclaration(flowContainer) && flowContainer.Parent == declaration.Parent && (declaration.Flags & NodeFlags.Ambient) == 0)
                        {
                            assumeUninitialized = true;
                        }
                    }
                }
                else if (AstUtil.IsBinaryExpression(declaration) && AstUtil.IsPropertyAccessExpression(declaration.AsBinaryExpression().Left) &&
                    getControlFlowContainer(node) == getControlFlowContainer(declaration))
                {
                    assumeUninitialized = true;
                }
            }
        }
        var flowType = getFlowTypeOfReferenceEx(node, propType, addOptionalityEx(propType, false /*isProperty*/, assumeUninitialized), null, null);
        if (assumeUninitialized && !containsUndefinedType(propType) && containsUndefinedType(flowType))
        {
            error(errorNode, Diagnostics.Property_0_is_used_before_being_assigned, symbolToString(prop));
            // Return the declared type to reduce follow-on errors
            return propType;
        }
        if (assignmentKind != AssignmentKind.None)
        {
            return getBaseTypeOfLiteralType(flowType);
        }
        return flowType;
    }

    internal Node getControlFlowContainer(Node node) =>
        AstUtil.FindAncestor(node.Parent, node =>
            AstUtil.IsFunctionLike(node) && AstUtil.GetImmediatelyInvokedFunctionExpression(node) == null || AstUtil.IsModuleBlock(node) || AstUtil.IsSourceFile(node) || AstUtil.IsPropertyDeclaration(node));

    internal Type getFlowTypeOfProperty(Node reference, Symbol prop)
    {
        var initialType = undefinedType;
        if (prop != null && prop.ValueDeclaration() != null && (!isAutoTypedProperty(prop) || (prop.ValueDeclaration().ModifierFlags() & ModifierFlags.Ambient) != 0))
        {
            var baseType = getTypeOfPropertyInBaseClass(prop);
            if (baseType != null)
            {
                initialType = baseType;
            }
        }
        return getFlowTypeOfReferenceEx(reference, autoType, initialType, null, null);
    }

    // Return the inherited type of the given property or undefined if property doesn't exist in a base class.
    internal Type getTypeOfPropertyInBaseClass(Symbol property)
    {
        var classType = getDeclaringClass(property);
        if (classType != null)
        {
            var baseClassTypes = getBaseTypes(classType);
            if (len(baseClassTypes) > 0)
            {
                return getTypeOfPropertyOfType(baseClassTypes[0], property.Name());
            }
        }
        return null;
    }

    internal bool isMethodAccessForCall(Node node)
    {
        while (AstUtil.IsParenthesizedExpression(node.Parent))
        {
            node = node.Parent;
        }
        return AstUtil.IsCallOrNewExpression(node.Parent) && node.Parent.Expression() == node;
    }

    // Lookup the private identifier lexically.
    internal Symbol lookupSymbolForPrivateIdentifierDeclaration(string propName, Node location)
    {
        for (var containingClass = getContainingClassExcludingClassDecorators(location); containingClass != null; containingClass = AstUtil.GetContainingClass(containingClass))
        {
            var symbol = containingClass.Symbol();
            var name = BinderUtil.GetSymbolNameForPrivateIdentifier(symbol, propName);
            var prop = symbol.Members().Get(name);
            if (prop != null)
            {
                return prop;
            }
            prop = symbol.Exports().Get(name);
            if (prop != null)
            {
                return prop;
            }
        }
        return null;
    }

    internal Symbol getPrivateIdentifierPropertyOfType(Type leftType, Symbol lexicallyScopedIdentifier) =>
        getPropertyOfType(leftType, lexicallyScopedIdentifier.Name());

    internal bool checkPrivateIdentifierPropertyAccess(Type leftType, Node right, Symbol lexicallyScopedIdentifier)
    {
        // Either the identifier could not be looked up in the lexical scope OR the lexically scoped identifier did not exist on the type.
        // Find a private identifier with the same description on the type.
        var properties = getPropertiesOfType(leftType);
        Symbol propertyOnType = null;
        foreach (var symbol in properties ?? [])
        {
            var decl = symbol.ValueDeclaration();
            if (decl != null && decl.Name() != null && AstUtil.IsPrivateIdentifier(decl.Name()) && decl.Name().Text() == right.Text())
            {
                propertyOnType = symbol;
                break;
            }
        }
        var diagName = ScannerUtil.DeclarationNameToString(right);
        if (propertyOnType != null)
        {
            var typeValueDecl = propertyOnType.ValueDeclaration();
            var typeClass = AstUtil.GetContainingClass(typeValueDecl);
            // We found a private identifier property with the same description.
            // Either:
            // - There is a lexically scoped private identifier AND it shadows the one we found on the type.
            // - It is an attempt to access the private identifier outside of the class.
            if (lexicallyScopedIdentifier != null && lexicallyScopedIdentifier.ValueDeclaration() != null)
            {
                var lexicalValueDecl = lexicallyScopedIdentifier.ValueDeclaration();
                var lexicalClass = AstUtil.GetContainingClass(lexicalValueDecl);
                if (AstUtil.FindAncestor(lexicalClass, n => typeClass == n) != null)
                {
                    var diagnostic = error(right, Diagnostics.The_property_0_cannot_be_accessed_on_type_1_within_this_class_because_it_is_shadowed_by_another_private_identifier_with_the_same_spelling, diagName, TypeToString(leftType));
                    diagnostic.AddRelatedInfo(createDiagnosticForNode(lexicalValueDecl, Diagnostics.The_shadowing_declaration_of_0_is_defined_here, diagName));
                    diagnostic.AddRelatedInfo(createDiagnosticForNode(typeValueDecl, Diagnostics.The_declaration_of_0_that_you_probably_intended_to_use_is_defined_here, diagName));
                    return true;
                }
            }
            error(right, Diagnostics.Property_0_is_not_accessible_outside_class_1_because_it_has_a_private_identifier, diagName, SymbolToString(typeClass.Symbol()));
            return true;
        }
        return false;
    }
}

public sealed partial class Checker
{
    // Go: the closure is written inline in checkPropertyAccessExpressionOrQualifiedName. Here it is created in its
    // own method: a C# lambda capturing that function's parameters would allocate its closure on every call.
    internal void addDeferredNonexistentPropertyDiagnostic(Node right, Type leftType, Type apparentType, bool isUncheckedJS)
    {
        addDeferredDiagnostic(() =>
        {
            // must be deferred because reporting this error can cause us to materialize the containing type completely (to print it), leading to erroneous circularity errors
            reportNonexistentProperty(right, CoreUtil.IfElse(isThisTypeParameter(leftType), apparentType, leftType), isUncheckedJS);
        });
    }

    internal void reportNonexistentProperty(Node propNode, Type containingType, bool isUncheckedJS)
    {
        var key = new NonExistentPropertyKey { propNode = propNode, containingType = containingType, isUncheckedJS = isUncheckedJS };
        if (nonExistentProperties.Has(key))
        {
            return;
        }
        nonExistentProperties.Add(key);
        ref var links = ref nodeLinks.Get(propNode);
        if ((links.flags & NodeCheckFlags.TypeChecked) != 0)
        {
            return; // error already made/in progress
        }
        links.flags |= NodeCheckFlags.TypeChecked;
        if (AstUtil.IsJSDocNameReferenceContext(propNode))
        {
            return;
        }
        Diagnostic diagnostic = null;
        if (!AstUtil.IsPrivateIdentifier(propNode) && (containingType.flags & TypeFlags.Union) != 0 && (containingType.flags & TypeFlags.Primitive) == 0)
        {
            foreach (var subtype in containingType.Types() ?? [])
            {
                if (getPropertyOfType(subtype, propNode.Text()) == null && getApplicableIndexInfoForName(subtype, propNode.Text()) == null)
                {
                    diagnostic = NewDiagnosticChainForNode(diagnostic, propNode, Diagnostics.Property_0_does_not_exist_on_type_1, ScannerUtil.DeclarationNameToString(propNode), TypeToString(subtype));
                    break;
                }
            }
        }
        if (typeHasStaticProperty(propNode.Text(), containingType))
        {
            var propName = ScannerUtil.DeclarationNameToString(propNode);
            var typeName = TypeToString(containingType);
            diagnostic = NewDiagnosticChainForNode(diagnostic, propNode, Diagnostics.Property_0_does_not_exist_on_type_1_Did_you_mean_to_access_the_static_member_2_instead, propName, typeName, typeName + "." + propName);
        }
        else
        {
            var promisedType = GetPromisedTypeOfPromise(containingType);
            if (promisedType != null && getPropertyOfType(promisedType, propNode.Text()) != null)
            {
                diagnostic = NewDiagnosticChainForNode(diagnostic, propNode, Diagnostics.Property_0_does_not_exist_on_type_1, ScannerUtil.DeclarationNameToString(propNode), TypeToString(containingType));
                diagnostic.AddRelatedInfo(NewDiagnosticForNode(propNode, Diagnostics.Did_you_forget_to_use_await));
            }
            else
            {
                var missingProperty = ScannerUtil.DeclarationNameToString(propNode);
                var container = TypeToString(containingType);
                var libSuggestion = getSuggestedLibForNonExistentProperty(missingProperty, containingType);
                if (libSuggestion != "")
                {
                    diagnostic = NewDiagnosticChainForNode(diagnostic, propNode, Diagnostics.Property_0_does_not_exist_on_type_1_Do_you_need_to_change_your_target_library_Try_changing_the_lib_compiler_option_to_2_or_later, missingProperty, container, libSuggestion);
                }
                else
                {
                    var suggestion = getSuggestedSymbolForNonexistentProperty(propNode, containingType);
                    if (suggestion != null)
                    {
                        var suggestedName = AstUtil.SymbolName(suggestion);
                        var message = CoreUtil.IfElse(isUncheckedJS, Diagnostics.Property_0_may_not_exist_on_type_1_Did_you_mean_2, Diagnostics.Property_0_does_not_exist_on_type_1_Did_you_mean_2);
                        diagnostic = NewDiagnosticChainForNode(diagnostic, propNode, message, missingProperty, container, suggestedName);
                        if (suggestion.ValueDeclaration() != null)
                        {
                            diagnostic.AddRelatedInfo(NewDiagnosticForNode(suggestion.ValueDeclaration(), Diagnostics.X_0_is_declared_here, suggestedName));
                        }
                    }
                    else
                    {
                        diagnostic = elaborateNeverIntersection(diagnostic, propNode, containingType);
                        Message message;
                        if (containerSeemsToBeEmptyDomElement(containingType))
                        {
                            message = Diagnostics.Property_0_does_not_exist_on_type_1_Try_changing_the_lib_compiler_option_to_include_dom;
                        }
                        else
                        {
                            message = Diagnostics.Property_0_does_not_exist_on_type_1;
                        }
                        diagnostic = NewDiagnosticChainForNode(diagnostic, propNode, message, missingProperty, container);
                    }
                }
            }
        }
        addErrorOrSuggestion(!isUncheckedJS || diagnostic.Code() != Diagnostics.Property_0_may_not_exist_on_type_1_Did_you_mean_2.Code(), diagnostic);
    }

    internal string getSuggestedLibForNonExistentProperty(string missingProperty, Type containingType)
    {
        var container = getApparentType(containingType).symbol;
        if (container != null)
        {
            var featureMap = getFeatureMap();
            if (featureMap.TryGetValue(container.Name(), out var typeFeatures))
            {
                foreach (var entry in typeFeatures)
                {
                    if (Array.IndexOf(entry.props, missingProperty) >= 0)
                    {
                        return entry.lib;
                    }
                }
            }
        }
        return "";
    }

    internal Symbol getSuggestedSymbolForNonexistentProperty(Node name, Type containingType)
    {
        var props = getPropertiesOfType(containingType);
        var parent = name.Parent;
        if (AstUtil.IsPropertyAccessExpression(parent))
        {
            props = CoreUtil.Filter(props, prop => isValidPropertyAccessForCompletions(parent, containingType, prop));
        }
        return getSpellingSuggestionForName(name.Text(), props ?? [], SymbolFlags.Value);
    }

    // Checks if an existing property access is valid for completions purposes.
    // @param node a property access-like node where we want to check if we can access a property.
    // This node does not need to be an access of the property we are checking.
    // e.g. in completions, this node will often be an incomplete property access node, as in `foo.`.
    // Besides providing a location (i.e. scope) used to check property accessibility, we use this node for
    // computing whether this is a `super` property access.
    // @param type the type whose property we are checking.
    // @param property the accessed property's symbol.
    internal bool isValidPropertyAccessForCompletions(Node node, Type t, Symbol property) =>
        isPropertyAccessible(node, AstUtil.IsPropertyAccessExpression(node) && node.Expression().Kind == Kind.SuperKeyword, false /*isWrite*/, t, property);
    // Previously we validated the 'this' type of methods but this adversely affected performance. See #31377 for more context.

    // Checks if a property can be accessed in a location.
    // The location is given by the `node` parameter.
    // The node does not need to be a property access.
    // @param node location where to check property accessibility
    // @param isSuper whether to consider this a `super` property access, e.g. `super.foo`.
    // @param isWrite whether this is a write access, e.g. `++foo.x`.
    // @param containingType type where the property comes from.
    // @param property property symbol.
    internal bool isPropertyAccessible(Node node, bool isSuper, bool isWrite, Type containingType, Symbol property)
    {
        // Short-circuiting for improved performance.
        if (IsTypeAny(containingType))
        {
            return true;
        }
        // A #private property access in an optional chain is an error dealt with by the parser.
        // The checker does not check for it, so we need to do our own check here.
        if (property.ValueDeclaration() != null && AstUtil.IsPrivateIdentifierClassElementDeclaration(property.ValueDeclaration()))
        {
            var declClass = AstUtil.GetContainingClass(property.ValueDeclaration());
            return !AstUtil.IsOptionalChain(node) && AstUtil.IsNodeDescendantOf(node, declClass);
        }
        return checkPropertyAccessibilityAtLocation(node, isSuper, isWrite, containingType, property, null);
    }

    internal bool containerSeemsToBeEmptyDomElement(Type containingType) =>
        !(compilerOptions.Lib != null && Array.IndexOf(compilerOptions.Lib, "lib.dom.d.ts") >= 0) && everyContainedType(containingType, hasCommonDomTypeName) && isEmptyObjectType(containingType);
}

public static partial class CheckerUtil
{
    internal static bool hasCommonDomTypeName(Type t)
    {
        if (t.symbol == null)
        {
            return false;
        }
        var name = t.symbol.Name();
        return name == "EventTarget" || name == "Node" || name == "Element" || name.StartsWith("HTML", StringComparison.Ordinal) && name.EndsWith("Element", StringComparison.Ordinal);
    }
}

public sealed partial class Checker
{
    internal bool checkAndReportErrorForExtendingInterface(Node errorLocation)
    {
        var expression = getEntityNameForExtendingInterface(errorLocation);
        if (expression != null && resolveEntityName(expression, SymbolFlags.Interface, true /*ignoreErrors*/, false, null) != null)
        {
            error(errorLocation, Diagnostics.Cannot_extend_an_interface_0_Did_you_mean_implements, ScannerUtil.GetTextOfNode(expression));
            return true;
        }
        return false;
    }

    /**
     * Climbs up parents to a heritage clause element and returns its entity name.
     */
    internal Node getEntityNameForExtendingInterface(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.QualifiedName:
            case Kind.PropertyAccessExpression:
                if (node.Parent != null)
                {
                    return getEntityNameForExtendingInterface(node.Parent);
                }
                break;
            case Kind.TypeReference:
                return node.AsTypeReferenceNode().TypeName;
            case Kind.ExpressionWithTypeArguments:
                if (AstUtil.IsEntityNameExpression(node.Expression()))
                {
                    return node.Expression();
                }
                break;
        }
        return null;
    }
}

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
        var links = nodeLinks.Get(node);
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
                if (len(signatureList) != 0 && compareSignaturesIdentical(signatureList[0], signature, false /*partialMatch*/, true /*ignoreThisTypes*/, true /*ignoreReturnTypes*/, compareTypesIdentical) == Ternary.False)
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
        var applicableByArity = CoreUtil.Filter(signatures, s => !isAritySmaller(s, node));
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
        var links = valueSymbolLinks.Get(parameter);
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
            addDeferredDiagnostic(() =>
            {
                checkWeakMapSetCollision(node);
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
            addDeferredDiagnostic(() =>
            {
                checkReflectCollision(node);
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

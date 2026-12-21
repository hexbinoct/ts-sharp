// Ported from TypeScript v7.1.2: tsc/internal/checker/flow.go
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
using TsSharp.EventTracing;
using TsSharp.Evaluation;
using TsSharp.JsNum;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public partial struct FlowType
{
    internal bool isNil() => t == null;
}

public sealed partial class Checker
{
    internal FlowType newFlowType(Type t, bool incomplete)
    {
        if (incomplete && (t.flags & TypeFlags.Never) != 0)
        {
            t = silentNeverType;
        }
        return new FlowType { t = t, incomplete = incomplete };
    }

    internal FlowState getFlowState()
    {
        var f = freeFlowState;
        if (f == null)
        {
            f = new FlowState();
        }
        freeFlowState = f.next;
        return f;
    }

    internal void putFlowState(FlowState f)
    {
        // Go: *f = FlowState{reduceLabels: f.reduceLabels[:0], next: c.freeFlowState}
        var reduceLabels = f.reduceLabels;
        reduceLabels?.Clear();
        f.reference = null;
        f.declaredType = null;
        f.initialType = null;
        f.flowContainer = null;
        f.refKey = default;
        f.depth = 0;
        f.sharedFlowStart = 0;
        f.reduceLabels = reduceLabels;
        f.next = freeFlowState;
        freeFlowState = f;
    }
}

public static partial class CheckerUtil
{
    internal static FlowNode getFlowNodeOfNode(Node node)
    {
        var flowNodeData = node.FlowNodeData();
        if (flowNodeData != null)
        {
            return flowNodeData.FlowNode;
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal Type getFlowTypeOfReference(Node reference, Type declaredType) =>
        getFlowTypeOfReferenceEx(reference, declaredType, declaredType, null, null);

    internal Type getFlowTypeOfReferenceEx(Node reference, Type declaredType, Type initialType, Node flowContainer, FlowNode flowNode)
    {
        if (flowAnalysisDisabled)
        {
            return errorType;
        }
        if (flowNode == null)
        {
            flowNode = getFlowNodeOfNode(reference);
            if (flowNode == null)
            {
                return declaredType;
            }
        }
        var f = getFlowState();
        f.reference = reference;
        f.declaredType = declaredType;
        f.initialType = initialType ?? declaredType;
        f.flowContainer = flowContainer;
        f.sharedFlowStart = len(sharedFlows);
        flowInvocationCount++;
        var evolvedType = getTypeAtFlowNode(f, flowNode).t;
        if (sharedFlows != null)
        {
            sharedFlows.RemoveRange(f.sharedFlowStart, sharedFlows.Count - f.sharedFlowStart);
        }
        putFlowState(f);
        // When the reference is 'x' in an 'x.length', 'x.push(value)', 'x.unshift(value)' or x[n] = value' operation,
        // we give type 'any[]' to 'x' instead of using the type determined by control flow analysis such that operations
        // on empty arrays are possible without implicit any errors and new element types can be inferred without
        // type mismatch errors.
        Type resultType;
        if ((evolvedType.objectFlags & ObjectFlags.EvolvingArray) != 0 && isEvolvingArrayOperationTarget(reference))
        {
            resultType = autoArrayType;
        }
        else
        {
            resultType = finalizeEvolvingArrayType(evolvedType);
        }
        if (resultType == unreachableNeverType || reference.Parent != null && AstUtil.IsNonNullExpression(reference.Parent) && (resultType.flags & TypeFlags.Never) == 0 && (getTypeWithFacts(resultType, TypeFacts.NEUndefinedOrNull).flags & TypeFlags.Never) != 0)
        {
            return declaredType;
        }
        return resultType;
    }

    internal FlowType getTypeAtFlowNode(FlowState f, FlowNode flow)
    {
        if (f.depth == 2000)
        {
            // We have made 2000 recursive invocations. To avoid overflowing the call stack we report an error
            // and disable further control flow analysis in the containing function or module body.
            var tr = tracer;
            if (tr != null)
            {
                tr.Instant(Phase.CheckTypes, "getTypeAtFlowNode_DepthLimit", new Dictionary<string, object> { ["depth"] = f.depth });
            }
            flowAnalysisDisabled = true;
            reportFlowControlError(f.reference);
            return new FlowType { t = errorType };
        }
        f.depth++;
        FlowNode sharedFlow = null;
        while (true)
        {
            var flags = flow.Flags;
            if ((flags & FlowFlags.Shared) != 0)
            {
                // We cache results of flow type resolution for shared nodes that were previously visited in
                // the same getFlowTypeOfReference invocation. A node is considered shared when it is the
                // antecedent of more than one node.
                for (var i = f.sharedFlowStart; i < len(sharedFlows); i++)
                {
                    if (sharedFlows[i].flow == flow)
                    {
                        f.depth--;
                        return sharedFlows[i].flowType;
                    }
                }
                sharedFlow = flow;
            }
            FlowType t;
            if ((flags & FlowFlags.Assignment) != 0)
            {
                t = getTypeAtFlowAssignment(f, flow);
                if (t.isNil())
                {
                    flow = flow.Antecedent;
                    continue;
                }
            }
            else if ((flags & FlowFlags.Call) != 0)
            {
                t = getTypeAtFlowCall(f, flow);
                if (t.isNil())
                {
                    flow = flow.Antecedent;
                    continue;
                }
            }
            else if ((flags & FlowFlags.Condition) != 0)
            {
                t = getTypeAtFlowCondition(f, flow);
            }
            else if ((flags & FlowFlags.SwitchClause) != 0)
            {
                t = getTypeAtSwitchClause(f, flow);
            }
            else if ((flags & FlowFlags.BranchLabel) != 0)
            {
                // PERF: the manifest declares reduceLabels as an array, so the List is copied (Go passes the slice).
                var antecedents = getBranchLabelAntecedents(flow, f.reduceLabels?.ToArray());
                if (antecedents.Next == null)
                {
                    flow = antecedents.Flow;
                    continue;
                }
                t = getTypeAtFlowBranchLabel(f, flow, antecedents);
            }
            else if ((flags & FlowFlags.LoopLabel) != 0)
            {
                if (flow.Antecedents.Next == null)
                {
                    flow = flow.Antecedents.Flow;
                    continue;
                }
                t = getTypeAtFlowLoopLabel(f, flow);
            }
            else if ((flags & FlowFlags.ArrayMutation) != 0)
            {
                t = getTypeAtFlowArrayMutation(f, flow);
                if (t.isNil())
                {
                    flow = flow.Antecedent;
                    continue;
                }
            }
            else if ((flags & FlowFlags.ReduceLabel) != 0)
            {
                (f.reduceLabels ??= new()).Add(flow.Node.AsFlowReduceLabelData());
                t = getTypeAtFlowNode(f, flow.Antecedent);
                f.reduceLabels.RemoveAt(f.reduceLabels.Count - 1);
            }
            else if ((flags & FlowFlags.Start) != 0)
            {
                // Check if we should continue with the control flow of the containing function.
                var container = flow.Node;
                if (container != null && container != f.flowContainer && !AstUtil.IsPropertyAccessExpression(f.reference) && !AstUtil.IsElementAccessExpression(f.reference) && !(f.reference.Kind == Kind.ThisKeyword && !AstUtil.IsArrowFunction(container)))
                {
                    flow = container.FlowNodeData().FlowNode;
                    continue;
                }
                // At the top of the flow we have the initial type.
                t = new FlowType { t = f.initialType };
            }
            else
            {
                // Unreachable code errors are reported in the binding phase. Here we
                // simply return the non-auto declared type to reduce follow-on errors.
                t = new FlowType { t = convertAutoToAny(f.declaredType) };
            }
            if (sharedFlow != null)
            {
                // Record visited node and the associated type in the cache.
                (sharedFlows ??= new()).Add(new SharedFlow { flow = sharedFlow, flowType = t });
            }
            f.depth--;
            return t;
        }
    }
}

public static partial class CheckerUtil
{
    internal static FlowList getBranchLabelAntecedents(FlowNode flow, FlowReduceLabelData[] reduceLabels)
    {
        var i = len(reduceLabels);
        while (i != 0)
        {
            i--;
            var data = reduceLabels[i];
            if (data.Target == flow)
            {
                return data.Antecedents;
            }
        }
        return flow.Antecedents;
    }
}

public sealed partial class Checker
{
    internal FlowType getTypeAtFlowAssignment(FlowState f, FlowNode flow)
    {
        var node = flow.Node;
        // Assignments only narrow the computed type if the declared type is a union type. Thus, we
        // only need to evaluate the assigned type if the declared type is a union type.
        if (isMatchingReference(f.reference, node))
        {
            if (!isReachableFlowNode(flow))
            {
                return new FlowType { t = unreachableNeverType };
            }
            if (getAssignmentTargetKind(node) == AssignmentKind.Compound)
            {
                var flowType = getTypeAtFlowNode(f, flow.Antecedent);
                return newFlowType(getBaseTypeOfLiteralType(flowType.t), flowType.incomplete);
            }
            if (f.declaredType == autoType || f.declaredType == autoArrayType)
            {
                if (isEmptyArrayAssignment(node))
                {
                    return new FlowType { t = getEvolvingArrayType(neverType) };
                }
                var assignedType = getWidenedLiteralType(getInitialOrAssignedType(f, flow));
                if (isTypeAssignableTo(assignedType, f.declaredType))
                {
                    return new FlowType { t = assignedType };
                }
                return new FlowType { t = anyArrayType };
            }
            var t = f.declaredType;
            if (isInCompoundLikeAssignment(node))
            {
                t = getBaseTypeOfLiteralType(t);
            }
            if ((t.flags & TypeFlags.Union) != 0)
            {
                return new FlowType { t = getAssignmentReducedType(t, getInitialOrAssignedType(f, flow)) };
            }
            return new FlowType { t = t };
        }
        // We didn't have a direct match. However, if the reference is a dotted name, this
        // may be an assignment to a left hand part of the reference. For example, for a
        // reference 'x.y.z', we may be at an assignment to 'x.y' or 'x'. In that case,
        // return the declared type.
        if (containsMatchingReference(f.reference, node))
        {
            if (!isReachableFlowNode(flow))
            {
                return new FlowType { t = unreachableNeverType };
            }
            // A matching dotted name might also be an expando property on a function *expression*,
            // in which case we continue control flow analysis back to the function's declaration
            if (AstUtil.IsVariableDeclaration(node) && (AstUtil.IsInJSFile(node) || AstUtil.IsVarConstLike(node)))
            {
                var init = node.Initializer();
                if (init != null && AstUtil.IsFunctionExpressionOrArrowFunction(init))
                {
                    return getTypeAtFlowNode(f, flow.Antecedent);
                }
            }
            return new FlowType { t = f.declaredType };
        }
        // for (const _ in ref) acts as a nonnull on ref
        if (AstUtil.IsVariableDeclaration(node) && AstUtil.IsForInStatement(node.Parent.Parent) && (isMatchingReference(f.reference, node.Parent.Parent.Expression()) || optionalChainContainsReference(node.Parent.Parent.Expression(), f.reference)))
        {
            return new FlowType { t = getNonNullableTypeIfNeeded(finalizeEvolvingArrayType(getTypeAtFlowNode(f, flow.Antecedent).t)) };
        }
        // Assignment doesn't affect reference
        return default;
    }

    internal Type getInitialOrAssignedType(FlowState f, FlowNode flow)
    {
        if (AstUtil.IsVariableDeclaration(flow.Node) || AstUtil.IsBindingElement(flow.Node))
        {
            return getNarrowableTypeForReference(getInitialType(flow.Node), f.reference, CheckMode.Normal);
        }
        return getNarrowableTypeForReference(getAssignedType(flow.Node), f.reference, CheckMode.Normal);
    }

    internal bool isEmptyArrayAssignment(Node node) =>
        AstUtil.IsVariableDeclaration(node) && node.Initializer() != null && isEmptyArrayLiteral(node.Initializer()) ||
            !AstUtil.IsBindingElement(node) && AstUtil.IsBinaryExpression(node.Parent) && isEmptyArrayLiteral(node.Parent.AsBinaryExpression().Right);

    internal FlowType getTypeAtFlowCall(FlowState f, FlowNode flow)
    {
        var signature = getEffectsSignature(flow.Node);
        if (signature != null)
        {
            var predicate = getTypePredicateOfSignature(signature);
            if (predicate != null && (predicate.kind == TypePredicateKind.AssertsThis || predicate.kind == TypePredicateKind.AssertsIdentifier))
            {
                var flowType = getTypeAtFlowNode(f, flow.Antecedent);
                var t = finalizeEvolvingArrayType(flowType.t);
                Type narrowedType;
                if (predicate.t != null)
                {
                    narrowedType = narrowTypeByTypePredicate(f, t, predicate, flow.Node, true /*assumeTrue*/);
                }
                else if (predicate.kind == TypePredicateKind.AssertsIdentifier && predicate.parameterIndex >= 0 && (int)predicate.parameterIndex < len(flow.Node.Arguments()))
                {
                    narrowedType = narrowTypeByAssertion(f, t, flow.Node.Arguments()[predicate.parameterIndex]);
                }
                else
                {
                    narrowedType = t;
                }
                if (narrowedType == t)
                {
                    return flowType;
                }
                return newFlowType(narrowedType, flowType.incomplete);
            }
            if ((getReturnTypeOfSignature(signature).flags & TypeFlags.Never) != 0)
            {
                return new FlowType { t = unreachableNeverType };
            }
        }
        return default;
    }

    internal Type narrowTypeByTypePredicate(FlowState f, Type t, TypePredicate predicate, Node callExpression, bool assumeTrue)
    {
        // Don't narrow from 'any' if the predicate type is exactly 'Object' or 'Function'
        if (predicate.t != null && !(IsTypeAny(t) && (predicate.t == globalObjectType || predicate.t == globalFunctionType)))
        {
            var predicateArgument = getTypePredicateArgument(predicate, callExpression);
            if (predicateArgument != null)
            {
                if (isMatchingReference(f.reference, predicateArgument))
                {
                    return getNarrowedType(t, predicate.t, assumeTrue, false /*checkDerived*/);
                }
                if (strictNullChecks && optionalChainContainsReference(predicateArgument, f.reference) && (assumeTrue && !hasTypeFacts(predicate.t, TypeFacts.EQUndefined) || !assumeTrue && everyType(predicate.t, IsNullableType)))
                {
                    t = getAdjustedTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
                }
                var access = getDiscriminantPropertyAccess(f, predicateArgument, t);
                if (access != null)
                {
                    return narrowTypeByDiscriminant(t, access, t => getNarrowedType(t, predicate.t, assumeTrue, false /*checkDerived*/));
                }
            }
        }
        return t;
    }

    internal Type narrowTypeByAssertion(FlowState f, Type t, Node expr)
    {
        var node = AstUtil.SkipParentheses(expr);
        if (node.Kind == Kind.FalseKeyword)
        {
            return unreachableNeverType;
        }
        if (node.Kind == Kind.BinaryExpression)
        {
            if (node.AsBinaryExpression().OperatorToken.Kind == Kind.AmpersandAmpersandToken)
            {
                return narrowTypeByAssertion(f, narrowTypeByAssertion(f, t, node.AsBinaryExpression().Left), node.AsBinaryExpression().Right);
            }
            if (node.AsBinaryExpression().OperatorToken.Kind == Kind.BarBarToken)
            {
                return getUnionType([narrowTypeByAssertion(f, t, node.AsBinaryExpression().Left), narrowTypeByAssertion(f, t, node.AsBinaryExpression().Right)]);
            }
        }
        return narrowType(f, t, node, true /*assumeTrue*/);
    }

    internal FlowType getTypeAtFlowCondition(FlowState f, FlowNode flow)
    {
        var flowType = getTypeAtFlowNode(f, flow.Antecedent);
        if ((flowType.t.flags & TypeFlags.Never) != 0)
        {
            return flowType;
        }
        // If we have an antecedent type (meaning we're reachable in some way), we first
        // attempt to narrow the antecedent type. If that produces the never type, and if
        // the antecedent type is incomplete (i.e. a transient type in a loop), then we
        // take the type guard as an indication that control *could* reach here once we
        // have the complete type. We proceed by switching to the silent never type which
        // doesn't report errors when operators are applied to it. Note that this is the
        // *only* place a silent never type is ever generated.
        var assumeTrue = (flow.Flags & FlowFlags.TrueCondition) != 0;
        var nonEvolvingType = finalizeEvolvingArrayType(flowType.t);
        var narrowedType = narrowType(f, nonEvolvingType, flow.Node, assumeTrue);
        if (narrowedType == nonEvolvingType)
        {
            return flowType;
        }
        return newFlowType(narrowedType, flowType.incomplete);
    }

    // Narrow the given type based on the given expression having the assumed boolean value. The returned type
    // will be a subtype or the same type as the argument.
    internal Type narrowType(FlowState f, Type t, Node expr, bool assumeTrue)
    {
        // for `a?.b`, we emulate a synthetic `a !== null && a !== undefined` condition for `a`
        if (AstUtil.IsExpressionOfOptionalChainRoot(expr) || AstUtil.IsBinaryExpression(expr.Parent) && (expr.Parent.AsBinaryExpression().OperatorToken.Kind == Kind.QuestionQuestionToken || expr.Parent.AsBinaryExpression().OperatorToken.Kind == Kind.QuestionQuestionEqualsToken) && expr.Parent.AsBinaryExpression().Left == expr)
        {
            return narrowTypeByOptionality(f, t, expr, assumeTrue);
        }
        switch (expr.Kind)
        {
            case Kind.Identifier:
                // When narrowing a reference to a const variable, non-assigned parameter, or readonly property, we inline
                // up to five levels of aliased conditional expressions that are themselves declared as const variables.
                if (!isMatchingReference(f.reference, expr) && inlineLevel < 5)
                {
                    var symbol = getResolvedSymbol(expr);
                    if (isConstantVariable(symbol))
                    {
                        var declaration = symbol.ValueDeclaration();
                        if (declaration != null && AstUtil.IsVariableDeclaration(declaration) && declaration.Type() == null && declaration.Initializer() != null && isConstantReference(f.reference))
                        {
                            inlineLevel++;
                            var result = narrowType(f, t, declaration.Initializer(), assumeTrue);
                            inlineLevel--;
                            return result;
                        }
                    }
                }
                goto case Kind.ThisKeyword;
            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                return narrowTypeByTruthiness(f, t, expr, assumeTrue);
            case Kind.CallExpression:
                return narrowTypeByCallExpression(f, t, expr, assumeTrue);
            case Kind.ParenthesizedExpression:
            case Kind.NonNullExpression:
            case Kind.SatisfiesExpression:
                return narrowType(f, t, expr.Expression(), assumeTrue);
            case Kind.BinaryExpression:
                return narrowTypeByBinaryExpression(f, t, expr.AsBinaryExpression(), assumeTrue);
            case Kind.PrefixUnaryExpression:
                if (expr.AsPrefixUnaryExpression().Operator == Kind.ExclamationToken)
                {
                    return narrowType(f, t, expr.AsPrefixUnaryExpression().Operand, !assumeTrue);
                }
                break;
        }
        return t;
    }

    internal Type narrowTypeByOptionality(FlowState f, Type t, Node expr, bool assumePresent)
    {
        if (isMatchingReference(f.reference, expr))
        {
            return getAdjustedTypeWithFacts(t, CoreUtil.IfElse(assumePresent, TypeFacts.NEUndefinedOrNull, TypeFacts.EQUndefinedOrNull));
        }
        var access = getDiscriminantPropertyAccess(f, expr, t);
        if (access != null)
        {
            return narrowTypeByDiscriminant(t, access, t => getTypeWithFacts(t, CoreUtil.IfElse(assumePresent, TypeFacts.NEUndefinedOrNull, TypeFacts.EQUndefinedOrNull)));
        }
        return t;
    }

    internal Type narrowTypeByTruthiness(FlowState f, Type t, Node expr, bool assumeTrue)
    {
        if (isMatchingReference(f.reference, expr))
        {
            return getAdjustedTypeWithFacts(t, CoreUtil.IfElse(assumeTrue, TypeFacts.Truthy, TypeFacts.Falsy));
        }
        if (strictNullChecks && assumeTrue && optionalChainContainsReference(expr, f.reference))
        {
            t = getAdjustedTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
        }
        var access = getDiscriminantPropertyAccess(f, expr, t);
        if (access != null)
        {
            return narrowTypeByDiscriminant(t, access, t => getTypeWithFacts(t, CoreUtil.IfElse(assumeTrue, TypeFacts.Truthy, TypeFacts.Falsy)));
        }
        return t;
    }

    internal Type narrowTypeByCallExpression(FlowState f, Type t, Node callExpression, bool assumeTrue)
    {
        if (hasMatchingArgument(callExpression, f.reference))
        {
            TypePredicate predicate = null;
            if (assumeTrue || !isCallChain(callExpression))
            {
                var signature = getEffectsSignature(callExpression);
                if (signature != null)
                {
                    predicate = getTypePredicateOfSignature(signature);
                }
            }
            if (predicate != null && (predicate.kind == TypePredicateKind.This || predicate.kind == TypePredicateKind.Identifier))
            {
                return narrowTypeByTypePredicate(f, t, predicate, callExpression, assumeTrue);
            }
        }
        if (containsMissingType(t) && AstUtil.IsAccessExpression(f.reference) && AstUtil.IsPropertyAccessExpression(callExpression.Expression()))
        {
            var callAccess = callExpression.Expression();
            if (isMatchingReference(f.reference.Expression(), getReferenceCandidate(callAccess.Expression())) && AstUtil.IsIdentifier(callAccess.Name()) && callAccess.Name().Text() == "hasOwnProperty" && len(callExpression.Arguments()) == 1)
            {
                var argument = callExpression.Arguments()[0];
                var (accessedName, ok) = getAccessedPropertyName(f.reference);
                if (ok && AstUtil.IsStringLiteralLike(argument) && accessedName == argument.Text())
                {
                    return getTypeWithFacts(t, CoreUtil.IfElse(assumeTrue, TypeFacts.NEUndefined, TypeFacts.EQUndefined));
                }
            }
        }
        return t;
    }

    internal Type narrowTypeByBinaryExpression(FlowState f, Type t, BinaryExpression expr, bool assumeTrue)
    {
        switch (expr.OperatorToken.Kind)
        {
            case Kind.EqualsToken:
            case Kind.BarBarEqualsToken:
            case Kind.AmpersandAmpersandEqualsToken:
            case Kind.QuestionQuestionEqualsToken:
                return narrowTypeByTruthiness(f, narrowType(f, t, expr.Right, assumeTrue), expr.Left, assumeTrue);
            case Kind.EqualsEqualsToken:
            case Kind.ExclamationEqualsToken:
            case Kind.EqualsEqualsEqualsToken:
            case Kind.ExclamationEqualsEqualsToken:
            {
                var @operator = expr.OperatorToken.Kind;
                var left = getReferenceCandidate(expr.Left);
                var right = getReferenceCandidate(expr.Right);
                if (left.Kind == Kind.TypeOfExpression && AstUtil.IsStringLiteralLike(right))
                {
                    return narrowTypeByTypeof(f, t, left.AsTypeOfExpression(), @operator, right, assumeTrue);
                }
                if (right.Kind == Kind.TypeOfExpression && AstUtil.IsStringLiteralLike(left))
                {
                    return narrowTypeByTypeof(f, t, right.AsTypeOfExpression(), @operator, left, assumeTrue);
                }
                if (isMatchingReference(f.reference, left))
                {
                    return narrowTypeByEquality(t, @operator, right, assumeTrue);
                }
                if (isMatchingReference(f.reference, right))
                {
                    return narrowTypeByEquality(t, @operator, left, assumeTrue);
                }
                if (strictNullChecks)
                {
                    if (optionalChainContainsReference(left, f.reference))
                    {
                        t = narrowTypeByOptionalChainContainment(f, t, @operator, right, assumeTrue);
                    }
                    else if (optionalChainContainsReference(right, f.reference))
                    {
                        t = narrowTypeByOptionalChainContainment(f, t, @operator, left, assumeTrue);
                    }
                }
                var leftAccess = getDiscriminantPropertyAccess(f, left, t);
                if (leftAccess != null)
                {
                    return narrowTypeByDiscriminantProperty(t, leftAccess, @operator, right, assumeTrue);
                }
                var rightAccess = getDiscriminantPropertyAccess(f, right, t);
                if (rightAccess != null)
                {
                    return narrowTypeByDiscriminantProperty(t, rightAccess, @operator, left, assumeTrue);
                }
                if (isMatchingConstructorReference(f, left))
                {
                    return narrowTypeByConstructor(t, @operator, right, assumeTrue);
                }
                if (isMatchingConstructorReference(f, right))
                {
                    return narrowTypeByConstructor(t, @operator, left, assumeTrue);
                }
                if (AstUtil.IsBooleanLiteral(right) && !AstUtil.IsAccessExpression(left))
                {
                    return narrowTypeByBooleanComparison(f, t, left, right, @operator, assumeTrue);
                }
                if (AstUtil.IsBooleanLiteral(left) && !AstUtil.IsAccessExpression(right))
                {
                    return narrowTypeByBooleanComparison(f, t, right, left, @operator, assumeTrue);
                }
                break;
            }
            case Kind.InstanceOfKeyword:
                return narrowTypeByInstanceof(f, t, expr, assumeTrue);
            case Kind.InKeyword:
            {
                if (AstUtil.IsPrivateIdentifier(expr.Left))
                {
                    return narrowTypeByPrivateIdentifierInInExpression(f, t, expr, assumeTrue);
                }
                var target = getReferenceCandidate(expr.Right);
                if (containsMissingType(t) && AstUtil.IsAccessExpression(f.reference) && isMatchingReference(f.reference.Expression(), target))
                {
                    var leftType = getTypeOfExpression(expr.Left);
                    if (isTypeUsableAsPropertyName(leftType))
                    {
                        var (accessedName, ok) = getAccessedPropertyName(f.reference);
                        if (ok && accessedName == getPropertyNameFromType(leftType))
                        {
                            return getTypeWithFacts(t, CoreUtil.IfElse(assumeTrue, TypeFacts.NEUndefined, TypeFacts.EQUndefined));
                        }
                    }
                }
                if (isMatchingReference(f.reference, target))
                {
                    var leftType = getTypeOfExpression(expr.Left);
                    if (isTypeUsableAsPropertyName(leftType))
                    {
                        return narrowTypeByInKeyword(f, t, leftType, assumeTrue);
                    }
                }
                break;
            }
            case Kind.CommaToken:
                return narrowType(f, t, expr.Right, assumeTrue);
            case Kind.AmpersandAmpersandToken:
                // Ordinarily we won't see && and || expressions in control flow analysis because the Binder breaks those
                // expressions down to individual conditional control flows. However, we may encounter them when analyzing
                // aliased conditional expressions.
                if (assumeTrue)
                {
                    return narrowType(f, narrowType(f, t, expr.Left, true /*assumeTrue*/), expr.Right, true /*assumeTrue*/);
                }
                return getUnionType([narrowType(f, t, expr.Left, false /*assumeTrue*/), narrowType(f, t, expr.Right, false /*assumeTrue*/)]);
            case Kind.BarBarToken:
                if (assumeTrue)
                {
                    return getUnionType([narrowType(f, t, expr.Left, true /*assumeTrue*/), narrowType(f, t, expr.Right, true /*assumeTrue*/)]);
                }
                return narrowType(f, narrowType(f, t, expr.Left, false /*assumeTrue*/), expr.Right, false /*assumeTrue*/);
        }
        return t;
    }

    internal Type narrowTypeByEquality(Type t, Kind @operator, Node value, bool assumeTrue)
    {
        if ((t.flags & TypeFlags.Any) != 0)
        {
            return t;
        }
        if (@operator == Kind.ExclamationEqualsToken || @operator == Kind.ExclamationEqualsEqualsToken)
        {
            assumeTrue = !assumeTrue;
        }
        var valueType = getTypeOfExpression(value);
        var doubleEquals = @operator == Kind.EqualsEqualsToken || @operator == Kind.ExclamationEqualsToken;
        if ((valueType.flags & TypeFlags.Nullable) != 0)
        {
            if (!strictNullChecks)
            {
                return t;
            }
            TypeFacts facts;
            if (doubleEquals)
            {
                facts = CoreUtil.IfElse(assumeTrue, TypeFacts.EQUndefinedOrNull, TypeFacts.NEUndefinedOrNull);
            }
            else if ((valueType.flags & TypeFlags.Null) != 0)
            {
                facts = CoreUtil.IfElse(assumeTrue, TypeFacts.EQNull, TypeFacts.NENull);
            }
            else
            {
                facts = CoreUtil.IfElse(assumeTrue, TypeFacts.EQUndefined, TypeFacts.NEUndefined);
            }
            return getAdjustedTypeWithFacts(t, facts);
        }
        if (assumeTrue)
        {
            if (!doubleEquals && ((t.flags & TypeFlags.Unknown) != 0 || someType(t, IsEmptyAnonymousObjectType)))
            {
                if ((valueType.flags & (TypeFlags.Primitive | TypeFlags.NonPrimitive)) != 0 || IsEmptyAnonymousObjectType(valueType))
                {
                    return valueType;
                }
                if ((valueType.flags & TypeFlags.Object) != 0)
                {
                    return nonPrimitiveType;
                }
            }
            if (!doubleEquals && (valueType.flags & TypeFlags.Primitive) != 0 && isUniformUnionType(t))
            {
                var regularType = getRegularTypeOfLiteralType(valueType);
                if (unionContainsType(t, regularType, false /*matchSymbol*/))
                {
                    return regularType;
                }
            }
            var filteredType = filterType(t, t => areTypesComparable(t, valueType) || doubleEquals && isCoercibleUnderDoubleEquals(t, valueType));
            return replacePrimitivesWithLiterals(filteredType, valueType);
        }
        if (isUnitType(valueType))
        {
            if (isUniformUnionType(t))
            {
                var filteredType = removeType(t, getRegularTypeOfLiteralType(valueType));
                if (filteredType != t)
                {
                    return filteredType;
                }
            }
            return filterType(t, t => !(isUnitLikeType(t) && areTypesComparable(t, valueType)));
        }
        return t;
    }

    internal Type narrowTypeByTypeof(FlowState f, Type t, TypeOfExpression typeOfExpr, Kind @operator, Node literal, bool assumeTrue)
    {
        // We have '==', '!=', '===', or !==' operator with 'typeof xxx' and string literal operands
        if (@operator == Kind.ExclamationEqualsToken || @operator == Kind.ExclamationEqualsEqualsToken)
        {
            assumeTrue = !assumeTrue;
        }
        var target = getReferenceCandidate(typeOfExpr.Expression);
        if (!isMatchingReference(f.reference, target))
        {
            if (strictNullChecks && optionalChainContainsReference(target, f.reference) && assumeTrue == (literal.Text() != "undefined"))
            {
                t = getAdjustedTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
            }
            var propertyAccess = getDiscriminantPropertyAccess(f, target, t);
            if (propertyAccess != null)
            {
                return narrowTypeByDiscriminant(t, propertyAccess, t => narrowTypeByLiteralExpression(t, literal, assumeTrue));
            }
            return t;
        }
        return narrowTypeByLiteralExpression(t, literal, assumeTrue);
    }

    internal Type narrowTypeByLiteralExpression(Type t, Node literal, bool assumeTrue)
    {
        if (assumeTrue)
        {
            return narrowTypeByTypeName(t, literal.Text());
        }
        if (!typeofNEFacts.TryGetValue(literal.Text(), out var facts))
        {
            facts = TypeFacts.TypeofNEHostObject;
        }
        return getAdjustedTypeWithFacts(t, facts);
    }

    internal Type narrowTypeByTypeName(Type t, string typeName)
    {
        switch (typeName)
        {
            case "string":
                return narrowTypeByTypeFacts(t, stringType, TypeFacts.TypeofEQString);
            case "number":
                return narrowTypeByTypeFacts(t, numberType, TypeFacts.TypeofEQNumber);
            case "bigint":
                return narrowTypeByTypeFacts(t, bigintType, TypeFacts.TypeofEQBigInt);
            case "boolean":
                return narrowTypeByTypeFacts(t, booleanType, TypeFacts.TypeofEQBoolean);
            case "symbol":
                return narrowTypeByTypeFacts(t, esSymbolType, TypeFacts.TypeofEQSymbol);
            case "object":
                if ((t.flags & TypeFlags.Any) != 0)
                {
                    return t;
                }
                return getUnionType([narrowTypeByTypeFacts(t, nonPrimitiveType, TypeFacts.TypeofEQObject), narrowTypeByTypeFacts(t, nullType, TypeFacts.EQNull)]);
            case "function":
                if ((t.flags & TypeFlags.Any) != 0)
                {
                    return t;
                }
                return narrowTypeByTypeFacts(t, globalFunctionType, TypeFacts.TypeofEQFunction);
            case "undefined":
                return narrowTypeByTypeFacts(t, undefinedType, TypeFacts.EQUndefined);
        }
        return narrowTypeByTypeFacts(t, nonPrimitiveType, TypeFacts.TypeofEQHostObject);
    }

    internal Type narrowTypeByTypeFacts(Type t, Type impliedType, TypeFacts facts) =>
        mapType(t, t =>
        {
            if (isTypeRelatedTo(t, impliedType, strictSubtypeRelation))
            {
                if (hasTypeFacts(t, facts))
                {
                    return t;
                }
                return neverType;
            }
            if (isTypeSubtypeOf(impliedType, t))
            {
                return impliedType;
            }
            if (hasTypeFacts(t, facts))
            {
                return getIntersectionType([t, impliedType]);
            }
            return neverType;
        });
}

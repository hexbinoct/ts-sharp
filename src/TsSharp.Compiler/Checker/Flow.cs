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
                    return narrowTypeByDiscriminant(t, access, (c: this, predicate, assumeTrue), static (st, t) => st.c.getNarrowedType(t, st.predicate.t, st.assumeTrue, false /*checkDerived*/));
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
            return narrowTypeByDiscriminant(t, access, (c: this, assumePresent), static (st, t) => st.c.getTypeWithFacts(t, CoreUtil.IfElse(st.assumePresent, TypeFacts.NEUndefinedOrNull, TypeFacts.EQUndefinedOrNull)));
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
            return narrowTypeByDiscriminant(t, access, (c: this, assumeTrue), static (st, t) => st.c.getTypeWithFacts(t, CoreUtil.IfElse(st.assumeTrue, TypeFacts.Truthy, TypeFacts.Falsy)));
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
            // State, not closures over the parameters (which would be allocated on every call).
            var filteredType = filterType(t, (c: this, valueType, doubleEquals), static (st, t) => st.c.areTypesComparable(t, st.valueType) || st.doubleEquals && isCoercibleUnderDoubleEquals(t, st.valueType));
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
            return filterType(t, (c: this, valueType), static (st, t) => !(st.c.isUnitLikeType(t) && st.c.areTypesComparable(t, st.valueType)));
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
                return narrowTypeByDiscriminant(t, propertyAccess, (c: this, literal, assumeTrue), static (st, t) => st.c.narrowTypeByLiteralExpression(t, st.literal, st.assumeTrue));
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
        mapType(t, (c: this, impliedType, facts), static (st, t) =>
        {
            if (st.c.isTypeRelatedTo(t, st.impliedType, st.c.strictSubtypeRelation))
            {
                if (st.c.hasTypeFacts(t, st.facts))
                {
                    return t;
                }
                return st.c.neverType;
            }
            if (st.c.isTypeSubtypeOf(st.impliedType, t))
            {
                return st.impliedType;
            }
            if (st.c.hasTypeFacts(t, st.facts))
            {
                return st.c.getIntersectionType([t, st.impliedType]);
            }
            return st.c.neverType;
        });
}

public sealed partial class Checker
{
    internal Type narrowTypeByDiscriminantProperty(Type t, Node access, Kind @operator, Node value, bool assumeTrue)
    {
        if ((@operator == Kind.EqualsEqualsEqualsToken || @operator == Kind.ExclamationEqualsEqualsToken) && (t.flags & TypeFlags.Union) != 0)
        {
            var keyPropertyName = getKeyPropertyName(t);
            if (keyPropertyName != "")
            {
                var (accessedName, ok) = getAccessedPropertyName(access);
                if (ok && keyPropertyName == accessedName)
                {
                    var candidate = getConstituentTypeForKeyType(t, getTypeOfExpression(value));
                    if (candidate != null)
                    {
                        if (assumeTrue && @operator == Kind.EqualsEqualsEqualsToken || !assumeTrue && @operator == Kind.ExclamationEqualsEqualsToken)
                        {
                            return candidate;
                        }
                        var propType = getTypeOfPropertyOfType(candidate, keyPropertyName);
                        if (propType != null && isUnitType(propType))
                        {
                            return removeType(t, candidate);
                        }
                        return t;
                    }
                }
            }
        }
        return narrowTypeByDiscriminant(t, access, (c: this, @operator, value, assumeTrue), static (st, t) => st.c.narrowTypeByEquality(t, st.@operator, st.value, st.assumeTrue));
    }

    internal Type narrowTypeByDiscriminant(Type t, Node access, Func<Type, Type> narrowType) =>
        narrowTypeByDiscriminant(t, access, narrowType, static (narrowType, t) => narrowType(t));

    // The <TState> overload takes what the Go closure captures as explicit state (static lambdas, no closure per call).
    internal Type narrowTypeByDiscriminant<TState>(Type t, Node access, TState state, Func<TState, Type, Type> narrowType)
    {
        var (propName, ok) = getAccessedPropertyName(access);
        if (!ok)
        {
            return t;
        }
        var optionalChain = AstUtil.IsOptionalChain(access);
        var removeNullable = strictNullChecks && (optionalChain || isNonNullAccess(access)) && maybeTypeOfKind(t, TypeFlags.Nullable);
        var nonNullType = t;
        if (removeNullable)
        {
            nonNullType = getTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
        }
        var propType = getTypeOfPropertyOfType(nonNullType, propName);
        if (propType == null)
        {
            return t;
        }
        if (removeNullable && optionalChain)
        {
            propType = getOptionalType(propType, false);
        }
        var narrowedPropType = narrowType(state, propType);
        return filterType(t, (c: this, propName, narrowedPropType), static (st, t) =>
        {
            var discriminantType = st.c.getTypeOfPropertyOrIndexSignatureOfType(t, st.propName) ?? st.c.unknownType;
            return (discriminantType.flags & TypeFlags.Never) == 0 && (st.narrowedPropType.flags & TypeFlags.Never) == 0 && st.c.areTypesComparable(st.narrowedPropType, discriminantType);
        });
    }

    internal bool isMatchingConstructorReference(FlowState f, Node expr)
    {
        Node name = null;
        if (AstUtil.IsPropertyAccessExpression(expr))
        {
            name = expr.Name();
        }
        else if (AstUtil.IsElementAccessExpression(expr) && AstUtil.IsStringLiteralLike(expr.AsElementAccessExpression().ArgumentExpression))
        {
            name = expr.AsElementAccessExpression().ArgumentExpression;
        }
        return name != null && name.Text() == "constructor" && isMatchingReference(f.reference, expr.Expression());
    }

    internal Type narrowTypeByConstructor(Type t, Kind @operator, Node identifier, bool assumeTrue)
    {
        // Do not narrow when checking inequality.
        if (assumeTrue && @operator != Kind.EqualsEqualsToken && @operator != Kind.EqualsEqualsEqualsToken || !assumeTrue && @operator != Kind.ExclamationEqualsToken && @operator != Kind.ExclamationEqualsEqualsToken)
        {
            return t;
        }
        // Get the type of the constructor identifier expression, if it is not a function then do not narrow.
        var identifierType = getTypeOfExpression(identifier);
        if (!isFunctionType(identifierType) && !isConstructorType(identifierType))
        {
            return t;
        }
        // Get the prototype property of the type identifier so we can find out its type.
        var prototypeProperty = getPropertyOfType(identifierType, "prototype");
        if (prototypeProperty == null)
        {
            return t;
        }
        // Get the type of the prototype, if it is undefined, or the global `Object` or `Function` types then do not narrow.
        var prototypeType = getTypeOfSymbol(prototypeProperty);
        Type candidate = null;
        if (!IsTypeAny(prototypeType))
        {
            candidate = prototypeType;
        }
        if (candidate == null || candidate == globalObjectType || candidate == globalFunctionType)
        {
            return t;
        }
        // If the type that is being narrowed is `any` then just return the `candidate` type since every type is a subtype of `any`.
        if (IsTypeAny(t))
        {
            return candidate;
        }
        // Filter out types that are not considered to be "constructed by" the `candidate` type.
        return filterType(t, t => isConstructedBy(t, candidate));
    }

    internal bool isConstructedBy(Type source, Type target)
    {
        // If either the source or target type are a class type then we need to check that they are the same exact type.
        // This is because you may have a class `A` that defines some set of properties, and another class `B`
        // that defines the same set of properties as class `A`, in that case they are structurally the same
        // type, but when you do something like `instanceOfA.constructor === B` it will return false.
        if ((source.flags & TypeFlags.Object) != 0 && (source.objectFlags & ObjectFlags.Class) != 0 || (target.flags & TypeFlags.Object) != 0 && (target.objectFlags & ObjectFlags.Class) != 0)
        {
            return source.symbol == target.symbol;
        }
        // For all other types just check that the `source` type is a subtype of the `target` type.
        return isTypeSubtypeOf(source, target);
    }

    internal Type narrowTypeByBooleanComparison(FlowState f, Type t, Node expr, Node boolValue, Kind @operator, bool assumeTrue)
    {
        assumeTrue = (assumeTrue != (boolValue.Kind == Kind.TrueKeyword)) != (@operator != Kind.ExclamationEqualsEqualsToken && @operator != Kind.ExclamationEqualsToken);
        return narrowType(f, t, expr, assumeTrue);
    }

    internal Type narrowTypeByInstanceof(FlowState f, Type t, BinaryExpression expr, bool assumeTrue)
    {
        var left = getReferenceCandidate(expr.Left);
        if (!isMatchingReference(f.reference, left))
        {
            if (assumeTrue && strictNullChecks && optionalChainContainsReference(left, f.reference))
            {
                return getAdjustedTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
            }
            return t;
        }
        var right = expr.Right;
        var rightType = getTypeOfExpression(right);
        if (!isTypeDerivedFrom(rightType, globalObjectType))
        {
            return t;
        }
        // if the right-hand side has an object type with a custom `[Symbol.hasInstance]` method, and that method
        // has a type predicate, use the type predicate to perform narrowing. This allows normal `object` types to
        // participate in `instanceof`, as per Step 2 of https://tc39.es/ecma262/#sec-instanceofoperator.
        TypePredicate predicate = null;
        var signature = getEffectsSignature(expr);
        if (signature != null)
        {
            predicate = getTypePredicateOfSignature(signature);
        }
        if (predicate != null && predicate.kind == TypePredicateKind.Identifier && predicate.parameterIndex == 0)
        {
            return getNarrowedType(t, predicate.t, assumeTrue, true /*checkDerived*/);
        }
        if (!isTypeDerivedFrom(rightType, globalFunctionType))
        {
            return t;
        }
        var instanceType = mapType(rightType, getInstanceType);
        // Don't narrow from `any` if the target type is exactly `Object` or `Function`, and narrow
        // in the false branch only if the target is a non-empty object type.
        if (IsTypeAny(t) && (instanceType == globalObjectType || instanceType == globalFunctionType) || !assumeTrue && !((instanceType.flags & TypeFlags.Object) != 0 && !IsEmptyAnonymousObjectType(instanceType)))
        {
            return t;
        }
        return getNarrowedType(t, instanceType, assumeTrue, true /*checkDerived*/);
    }

    internal Type getNarrowedType(Type t, Type candidate, bool assumeTrue, bool checkDerived)
    {
        if ((t.flags & TypeFlags.Union) == 0)
        {
            return getNarrowedTypeWorker(t, candidate, assumeTrue, checkDerived);
        }
        var key = new NarrowedTypeKey { t = t, candidate = candidate, assumeTrue = assumeTrue, checkDerived = checkDerived };
        if (narrowedTypes.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var narrowedType = getNarrowedTypeWorker(t, candidate, assumeTrue, checkDerived);
        narrowedTypes[key] = narrowedType;
        return narrowedType;
    }

    internal Type getNarrowedTypeWorker(Type t, Type candidate, bool assumeTrue, bool checkDerived)
    {
        if (!assumeTrue)
        {
            if (t == candidate)
            {
                return neverType;
            }
            if (checkDerived)
            {
                return filterType(t, (c: this, candidate), static (st, t) => !st.c.isTypeDerivedFrom(t, st.candidate));
            }
            if ((t.flags & TypeFlags.Unknown) != 0)
            {
                t = unknownUnionType;
            }
            var trueType = getNarrowedType(t, candidate, true /*assumeTrue*/, false /*checkDerived*/);
            return recombineUnknownType(filterType(t, (c: this, trueType), static (st, t) => !st.c.isTypeSubsetOf(t, st.trueType)));
        }
        if ((t.flags & TypeFlags.AnyOrUnknown) != 0)
        {
            return candidate;
        }
        if (t == candidate)
        {
            return candidate;
        }
        // We first attempt to filter the current type, narrowing constituents as appropriate and removing
        // constituents that are unrelated to the candidate.
        var keyPropertyName = "";
        if ((t.flags & TypeFlags.Union) != 0)
        {
            keyPropertyName = getKeyPropertyName(t);
        }
        // The captures of the outer closure are passed as state: a closure over this function's parameters would be
        // allocated on every call, early returns included. The inner lambdas are static too (state: c and n).
        var narrowedType = mapType(candidate, (c: this, t, keyPropertyName, checkDerived), static (st, n) =>
        {
            var c = st.c;
            var t = st.t;
            var keyPropertyName = st.keyPropertyName;
            var checkDerived = st.checkDerived;
            // If a discriminant property is available, use that to reduce the type.
            var matching = t;
            if (keyPropertyName != "")
            {
                var discriminant = c.getTypeOfPropertyOfType(n, keyPropertyName);
                if (discriminant != null)
                {
                    var constituent = c.getConstituentTypeForKeyType(t, discriminant);
                    if (constituent != null)
                    {
                        matching = constituent;
                    }
                }
            }
            // For each constituent t in the current type, if t and c are directly related, pick the most
            // specific of the two. When t and c are related in both directions, we prefer c for type predicates
            // because that is the asserted type, but t for `instanceof` because generics aren't reflected in
            // prototype object types.
            Func<(Checker c, Type n), Type, Type> mapType;
            if (checkDerived)
            {
                mapType = static (st, t) =>
                {
                    if (st.c.isTypeDerivedFrom(t, st.n))
                    {
                        return t;
                    }
                    if (st.c.isTypeDerivedFrom(st.n, t))
                    {
                        return st.n;
                    }
                    return st.c.neverType;
                };
            }
            else
            {
                mapType = static (st, t) =>
                {
                    if (st.c.isTypeStrictSubtypeOf(t, st.n))
                    {
                        return t;
                    }
                    if (st.c.isTypeStrictSubtypeOf(st.n, t))
                    {
                        return st.n;
                    }
                    if (st.c.isTypeSubtypeOf(t, st.n))
                    {
                        return t;
                    }
                    if (st.c.isTypeSubtypeOf(st.n, t))
                    {
                        return st.n;
                    }
                    return st.c.neverType;
                };
            }
            var directlyRelated = c.mapType(matching, (c, n), mapType);
            if ((directlyRelated.flags & TypeFlags.Never) == 0)
            {
                return directlyRelated;
            }
            // If no constituents are directly related, create intersections for any generic constituents that
            // are related by constraint.
            Func<Checker, Type, Type, bool> isRelated;
            if (checkDerived)
            {
                isRelated = static (c, s, t) => c.isTypeDerivedFrom(s, t);
            }
            else
            {
                isRelated = static (c, s, t) => c.isTypeSubtypeOf(s, t);
            }
            return c.mapType(t, (c, n, isRelated), static (st, t) =>
            {
                if (st.c.maybeTypeOfKind(t, TypeFlags.Instantiable))
                {
                    var constraint = st.c.getBaseConstraintOfType(t) ?? st.c.unknownType;
                    if (st.isRelated(st.c, st.n, constraint))
                    {
                        return st.c.getIntersectionType([t, st.n]);
                    }
                }
                return st.c.neverType;
            });
        });
        // If filtering produced a non-empty type, return that. Otherwise, pick the most specific of the two
        // based on assignability, or as a last resort produce an intersection.
        if ((narrowedType.flags & TypeFlags.Never) == 0)
        {
            return narrowedType;
        }
        if (isTypeSubtypeOf(candidate, t))
        {
            return candidate;
        }
        if (isTypeAssignableTo(t, candidate))
        {
            return t;
        }
        if (isTypeAssignableTo(candidate, t))
        {
            return candidate;
        }
        return getIntersectionType([t, candidate]);
    }

    internal Type getInstanceType(Type constructorType)
    {
        var prototypePropertyType = getTypeOfPropertyOfType(constructorType, "prototype");
        if (prototypePropertyType != null && !IsTypeAny(prototypePropertyType))
        {
            return prototypePropertyType;
        }
        var constructSignatures = getSignaturesOfType(constructorType, SignatureKind.Construct);
        if (len(constructSignatures) != 0)
        {
            return getUnionType(CoreUtil.Map(constructSignatures, signature => getReturnTypeOfSignature(getErasedSignature(signature))));
        }
        // We use the empty object type to indicate we don't know the type of objects created by
        // this constructor function.
        return emptyObjectType;
    }

    internal Type narrowTypeByPrivateIdentifierInInExpression(FlowState f, Type t, BinaryExpression expr, bool assumeTrue)
    {
        var target = getReferenceCandidate(expr.Right);
        if (!isMatchingReference(f.reference, target))
        {
            return t;
        }
        var symbol = getSymbolForPrivateIdentifierExpression(expr.Left);
        if (symbol == null)
        {
            return t;
        }
        var classSymbol = symbol.Parent();
        Type targetType;
        if (AstUtil.HasStaticModifier(symbol.ValueDeclaration()))
        {
            targetType = getTypeOfSymbol(classSymbol);
        }
        else
        {
            targetType = getDeclaredTypeOfSymbol(classSymbol);
        }
        return getNarrowedType(t, targetType, assumeTrue, true /*checkDerived*/);
    }

    internal Type narrowTypeByInKeyword(FlowState f, Type t, Type nameType, bool assumeTrue)
    {
        var name = getPropertyNameFromType(nameType);
        var isKnownProperty = someType(t, t => isTypePresencePossible(t, name, true /*assumeTrue*/));
        if (isKnownProperty)
        {
            // If the check is for a known property (i.e. a property declared in some constituent of
            // the target type), we filter the target type by presence of absence of the property.
            return filterType(t, t => isTypePresencePossible(t, name, assumeTrue));
        }
        if (assumeTrue)
        {
            // If the check is for an unknown property, we intersect the target type with `Record<X, unknown>`,
            // where X is the name of the property.
            var recordSymbol = getGlobalRecordSymbol();
            if (recordSymbol != null)
            {
                return getIntersectionType([t, getTypeAliasInstantiation(recordSymbol, [nameType, unknownType], null)]);
            }
        }
        return t;
    }

    internal bool isTypePresencePossible(Type t, string propName, bool assumeTrue)
    {
        var prop = getPropertyOfType(t, propName);
        if (prop != null)
        {
            return (prop.Flags() & SymbolFlags.Optional) != 0 || (prop.CheckFlags() & CheckFlags.Partial) != 0 || assumeTrue;
        }
        return getApplicableIndexInfoForName(t, propName) != null || !assumeTrue;
    }

    internal Type narrowTypeByOptionalChainContainment(FlowState f, Type t, Kind @operator, Node value, bool assumeTrue)
    {
        // We are in a branch of obj?.foo === value (or any one of the other equality operators). We narrow obj as follows:
        // When operator is === and type of value excludes undefined, null and undefined is removed from type of obj in true branch.
        // When operator is !== and type of value excludes undefined, null and undefined is removed from type of obj in false branch.
        // When operator is == and type of value excludes null and undefined, null and undefined is removed from type of obj in true branch.
        // When operator is != and type of value excludes null and undefined, null and undefined is removed from type of obj in false branch.
        // When operator is === and type of value is undefined, null and undefined is removed from type of obj in false branch.
        // When operator is !== and type of value is undefined, null and undefined is removed from type of obj in true branch.
        // When operator is == and type of value is null or undefined, null and undefined is removed from type of obj in false branch.
        // When operator is != and type of value is null or undefined, null and undefined is removed from type of obj in true branch.
        var equalsOperator = @operator == Kind.EqualsEqualsToken || @operator == Kind.EqualsEqualsEqualsToken;
        TypeFlags nullableFlags;
        if (@operator == Kind.EqualsEqualsToken || @operator == Kind.ExclamationEqualsToken)
        {
            nullableFlags = TypeFlags.Nullable;
        }
        else
        {
            nullableFlags = TypeFlags.Undefined;
        }
        var valueType = getTypeOfExpression(value);
        // Note that we include any and unknown in the exclusion test because their domain includes null and undefined.
        var removeNullable = equalsOperator != assumeTrue && everyType(valueType, t => (t.flags & nullableFlags) != 0) ||
            equalsOperator == assumeTrue && everyType(valueType, t => (t.flags & (TypeFlags.AnyOrUnknown | nullableFlags)) == 0);
        if (removeNullable)
        {
            return getAdjustedTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
        }
        return t;
    }
}

public sealed partial class Checker
{
    internal FlowType getTypeAtSwitchClause(FlowState f, FlowNode flow)
    {
        var data = flow.Node.AsFlowSwitchClauseData();
        var expr = AstUtil.SkipParentheses(data.SwitchStatement.Expression());
        var flowType = getTypeAtFlowNode(f, flow.Antecedent);
        var t = flowType.t;
        if (isMatchingReference(f.reference, expr))
        {
            t = narrowTypeBySwitchOnDiscriminant(t, data);
        }
        else if (expr.Kind == Kind.TypeOfExpression && isMatchingReference(f.reference, expr.Expression()))
        {
            t = narrowTypeBySwitchOnTypeOf(t, data);
        }
        else if (expr.Kind == Kind.TrueKeyword)
        {
            t = narrowTypeBySwitchOnTrue(f, t, data);
        }
        else
        {
            if (strictNullChecks)
            {
                if (optionalChainContainsReference(expr, f.reference))
                {
                    t = narrowTypeBySwitchOptionalChainContainment(t, data, t => (t.flags & (TypeFlags.Undefined | TypeFlags.Never)) == 0);
                }
                else if (AstUtil.IsTypeOfExpression(expr) && optionalChainContainsReference(expr.Expression(), f.reference))
                {
                    t = narrowTypeBySwitchOptionalChainContainment(t, data, t => !((t.flags & TypeFlags.Never) != 0 || (t.flags & TypeFlags.StringLiteral) != 0 && getStringLiteralValue(t) == "undefined"));
                }
            }
            var access = getDiscriminantPropertyAccess(f, expr, t);
            if (access != null)
            {
                t = narrowTypeBySwitchOnDiscriminantProperty(t, access, data);
            }
        }
        return newFlowType(t, flowType.incomplete);
    }

    internal Type narrowTypeBySwitchOnDiscriminant(Type t, FlowSwitchClauseData data)
    {
        // We only narrow if all case expressions specify
        // values with unit types, except for the case where
        // `type` is unknown. In this instance we map object
        // types to the nonPrimitive type and narrow with that.
        var switchTypes = getSwitchClauseTypes(data.SwitchStatement);
        if (len(switchTypes) == 0)
        {
            return t;
        }
        var clauseTypes = switchTypes.AsSpan(data.ClauseStart, data.ClauseEnd - data.ClauseStart).ToArray();
        var hasDefaultClause = data.ClauseStart == data.ClauseEnd || Array.IndexOf(clauseTypes, neverType) >= 0;
        if ((t.flags & TypeFlags.Unknown) != 0 && !hasDefaultClause)
        {
            List<Type> groundClauseTypes = null;
            for (var i = 0; i < clauseTypes.Length; i++)
            {
                var s = clauseTypes[i];
                if ((s.flags & (TypeFlags.Primitive | TypeFlags.NonPrimitive)) != 0)
                {
                    if (groundClauseTypes != null)
                    {
                        groundClauseTypes.Add(s);
                    }
                }
                else if ((s.flags & TypeFlags.Object) != 0)
                {
                    if (groundClauseTypes == null)
                    {
                        groundClauseTypes = new List<Type>(clauseTypes.AsSpan(0, i).ToArray());
                    }
                    groundClauseTypes.Add(nonPrimitiveType);
                }
                else
                {
                    return t;
                }
            }
            return getUnionType(groundClauseTypes == null ? clauseTypes : groundClauseTypes.ToArray());
        }
        var discriminantType = getUnionType(clauseTypes);
        Type caseType = null;
        if ((discriminantType.flags & TypeFlags.Never) != 0)
        {
            caseType = neverType;
        }
        else
        {
            if ((discriminantType.flags & TypeFlags.Primitive) != 0 && isUniformUnionType(t))
            {
                var regularType = getRegularTypeOfLiteralType(discriminantType);
                if (unionContainsType(t, regularType, false /*matchSymbol*/))
                {
                    caseType = regularType;
                }
            }
            if (caseType == null)
            {
                var filtered = filterType(t, (c: this, discriminantType), static (st, t) => st.c.areTypesComparable(st.discriminantType, t));
                caseType = replacePrimitivesWithLiterals(filtered, discriminantType);
            }
        }
        if (!hasDefaultClause)
        {
            return caseType;
        }
        // State instead of closures over the locals (allocated on every call otherwise).
        var defaultType = filterType(t, (c: this, switchTypes), static (state, t) =>
        {
            if (!state.c.isUnitLikeType(t))
            {
                return true;
            }
            var u = state.c.undefinedType;
            if ((t.flags & TypeFlags.Undefined) == 0)
            {
                u = state.c.getRegularTypeOfLiteralType(state.c.extractUnitType(t));
            }
            return !CoreUtil.Some(state.switchTypes, (state.c, u), static (s, st) => isUnitType(st) && s.c.areTypesComparable(st, s.u));
        });
        if ((caseType.flags & TypeFlags.Never) != 0)
        {
            return defaultType;
        }
        return getUnionType([caseType, defaultType]);
    }

    internal Type narrowTypeBySwitchOnTypeOf(Type t, FlowSwitchClauseData data)
    {
        var witnesses = getSwitchClauseTypeOfWitnesses(data.SwitchStatement);
        if (witnesses == null)
        {
            return t;
        }
        var clauses = data.SwitchStatement.AsSwitchStatement().CaseBlock.AsCaseBlock().Clauses.Nodes;
        // Equal start and end denotes implicit fallthrough; undefined marks explicit default clause.
        var defaultIndex = CoreUtil.FindIndex(clauses, clause => clause.Kind == Kind.DefaultClause);
        var clauseStart = data.ClauseStart;
        var clauseEnd = data.ClauseEnd;
        var hasDefaultClause = clauseStart == clauseEnd || (defaultIndex >= clauseStart && defaultIndex < clauseEnd);
        if (hasDefaultClause)
        {
            // In the default clause we filter constituents down to those that are not-equal to all handled cases.
            var notEqualFacts = getNotEqualFactsFromTypeofSwitch(clauseStart, clauseEnd, witnesses);
            return filterType(t, (c: this, notEqualFacts), static (st, t) => st.c.getTypeFacts(t, st.notEqualFacts) == st.notEqualFacts);
        }
        // In the non-default cause we create a union of the type narrowed by each of the listed cases.
        var clauseWitnesses = witnesses.AsSpan(clauseStart, clauseEnd - clauseStart).ToArray();
        return getUnionType(CoreUtil.Map(clauseWitnesses, text =>
        {
            if (text != "")
            {
                return narrowTypeByTypeName(t, text);
            }
            return neverType;
        }));
    }

    internal Type narrowTypeBySwitchOnTrue(FlowState f, Type t, FlowSwitchClauseData data)
    {
        var clauses = data.SwitchStatement.AsSwitchStatement().CaseBlock.AsCaseBlock().Clauses.Nodes;
        var defaultIndex = CoreUtil.FindIndex(clauses, clause => clause.Kind == Kind.DefaultClause);
        var clauseStart = data.ClauseStart;
        var clauseEnd = data.ClauseEnd;
        var hasDefaultClause = clauseStart == clauseEnd || (defaultIndex >= clauseStart && defaultIndex < clauseEnd);
        // First, narrow away all of the cases that preceded this set of cases.
        for (var i = 0; i < clauseStart; i++)
        {
            var clause = clauses[i];
            if (clause.Kind == Kind.CaseClause)
            {
                t = narrowType(f, t, clause.Expression(), false /*assumeTrue*/);
            }
        }
        // If our current set has a default, then none the other cases were hit either.
        // There's no point in narrowing by the other cases in the set, since we can
        // get here through other paths.
        if (hasDefaultClause)
        {
            for (var i = clauseEnd; i < len(clauses); i++)
            {
                var clause = clauses[i];
                if (clause.Kind == Kind.CaseClause)
                {
                    t = narrowType(f, t, clause.Expression(), false /*assumeTrue*/);
                }
            }
            return t;
        }
        // Now, narrow based on the cases in this set.
        var narrowed = t;
        return getUnionType(CoreUtil.Map(clauses.AsSpan(clauseStart, clauseEnd - clauseStart).ToArray(), clause =>
        {
            if (clause.Kind == Kind.CaseClause)
            {
                return narrowType(f, narrowed, clause.Expression(), true /*assumeTrue*/);
            }
            return neverType;
        }));
    }

    internal Type narrowTypeBySwitchOptionalChainContainment(Type t, FlowSwitchClauseData data, Func<Type, bool> clauseCheck)
    {
        var everyClauseChecks = data.ClauseStart != data.ClauseEnd && CoreUtil.Every(getSwitchClauseTypes(data.SwitchStatement).AsSpan(data.ClauseStart, data.ClauseEnd - data.ClauseStart), clauseCheck);
        if (everyClauseChecks)
        {
            return getTypeWithFacts(t, TypeFacts.NEUndefinedOrNull);
        }
        return t;
    }

    internal Type narrowTypeBySwitchOnDiscriminantProperty(Type t, Node access, FlowSwitchClauseData data)
    {
        if (data.ClauseStart < data.ClauseEnd && (t.flags & TypeFlags.Union) != 0)
        {
            var (accessedName, _) = getAccessedPropertyName(access);
            if (accessedName != "" && getKeyPropertyName(t) == accessedName)
            {
                var clauseTypes = getSwitchClauseTypes(data.SwitchStatement).AsSpan(data.ClauseStart, data.ClauseEnd - data.ClauseStart).ToArray();
                var candidate = getUnionType(CoreUtil.Map(clauseTypes, s =>
                {
                    var result = getConstituentTypeForKeyType(t, s);
                    if (result != null)
                    {
                        return result;
                    }
                    return unknownType;
                }));
                if (candidate != unknownType)
                {
                    return candidate;
                }
            }
        }
        return narrowTypeByDiscriminant(t, access, (c: this, data), static (st, t) => st.c.narrowTypeBySwitchOnDiscriminant(t, st.data));
    }

    // C#-only helper for getTypeAtFlowBranchLabel: Go's slices.Contains(c.antecedentTypes[start:], t).
    internal bool getTypeAtFlowBranchLabel_contains(int start, Type t)
    {
        for (var i = start; i < len(antecedentTypes); i++)
        {
            if (antecedentTypes[i] == t)
            {
                return true;
            }
        }
        return false;
    }

    // C#-only helper for getTypeAtFlowBranchLabel: Go's c.antecedentTypes = c.antecedentTypes[:start].
    internal void getTypeAtFlowBranchLabel_truncate(int start)
    {
        if (antecedentTypes != null)
        {
            antecedentTypes.RemoveRange(start, antecedentTypes.Count - start);
        }
    }

    internal FlowType getTypeAtFlowBranchLabel(FlowState f, FlowNode flow, FlowList antecedents)
    {
        var antecedentStart = len(antecedentTypes);
        var subtypeReduction = false;
        var seenIncomplete = false;
        FlowNode bypassFlow = null;
        for (var list = antecedents; list != null; list = list.Next)
        {
            var antecedent = list.Flow;
            if (bypassFlow == null && (antecedent.Flags & FlowFlags.SwitchClause) != 0 && antecedent.Node.AsFlowSwitchClauseData().IsEmpty())
            {
                // The antecedent is the bypass branch of a potentially exhaustive switch statement.
                bypassFlow = antecedent;
                continue;
            }
            var flowType = getTypeAtFlowNode(f, antecedent);
            // If the type at a particular antecedent path is the declared type and the
            // reference is known to always be assigned (i.e. when declared and initial types
            // are the same), there is no reason to process more antecedents since the only
            // possible outcome is subtypes that will be removed in the final union type anyway.
            if (flowType.t == f.declaredType && f.declaredType == f.initialType)
            {
                getTypeAtFlowBranchLabel_truncate(antecedentStart);
                return new FlowType { t = flowType.t };
            }
            if (!getTypeAtFlowBranchLabel_contains(antecedentStart, flowType.t))
            {
                (antecedentTypes ??= new()).Add(flowType.t);
            }
            // If an antecedent type is not a subset of the declared type, we need to perform
            // subtype reduction. This happens when a "foreign" type is injected into the control
            // flow using the instanceof operator or a user defined type predicate.
            if (!isTypeSubsetOf(flowType.t, f.initialType))
            {
                subtypeReduction = true;
            }
            if (flowType.incomplete)
            {
                seenIncomplete = true;
            }
        }
        if (bypassFlow != null)
        {
            var flowType = getTypeAtFlowNode(f, bypassFlow);
            // If the bypass flow contributes a type we haven't seen yet and the switch statement
            // isn't exhaustive, process the bypass flow type. Since exhaustiveness checks increase
            // the risk of circularities, we only want to perform them when they make a difference.
            if ((flowType.t.flags & TypeFlags.Never) == 0 && !getTypeAtFlowBranchLabel_contains(antecedentStart, flowType.t) && !isExhaustiveSwitchStatement(bypassFlow.Node.AsFlowSwitchClauseData().SwitchStatement))
            {
                if (flowType.t == f.declaredType && f.declaredType == f.initialType)
                {
                    getTypeAtFlowBranchLabel_truncate(antecedentStart);
                    return new FlowType { t = flowType.t };
                }
                (antecedentTypes ??= new()).Add(flowType.t);
                if (!isTypeSubsetOf(flowType.t, f.initialType))
                {
                    subtypeReduction = true;
                }
                if (flowType.incomplete)
                {
                    seenIncomplete = true;
                }
            }
        }
        // C#-only: what is called from here only adds to antecedentTypes behind these types, and removes no more than it added. If the
        // list grows, the span stays with its old array, which nobody changes any more.
        var types = asSpan(antecedentTypes)[antecedentStart..];
        var result = newFlowType(getUnionOrEvolvingArrayType(f, types, CoreUtil.IfElse(subtypeReduction, UnionReduction.Subtype, UnionReduction.Literal)), seenIncomplete);
        getTypeAtFlowBranchLabel_truncate(antecedentStart);
        return result;
    }

    // At flow control branch or loop junctions, if the type along every antecedent code path
    // is an evolving array type, we construct a combined evolving array type. Otherwise we
    // finalize all evolving array types.
    internal Type getUnionOrEvolvingArrayType(FlowState f, ReadOnlySpan<Type> types, UnionReduction subtypeReduction)
    {
        if (isEvolvingArrayTypeList(types))
        {
            return getEvolvingArrayType(getUnionType(CoreUtil.Map(types.ToArray(), this, static (c, t) => c.getElementTypeOfEvolvingArrayType(t))));
        }
        foreach (var t in types)
        {
            if ((t.objectFlags & ObjectFlags.EvolvingArray) != 0)
            {
                types = CoreUtil.SameMap(types.ToArray(), this, static (c, t) => c.finalizeEvolvingArrayType(t));
                break;
            }
        }
        var result = recombineUnknownType(getUnionTypeEx(types, subtypeReduction, null, null));
        if (result != f.declaredType && (result.flags & f.declaredType.flags & TypeFlags.Union) != 0 && CoreUtil.SliceEqual<Type>(result.AsUnionType().types, f.declaredType.AsUnionType().types))
        {
            return f.declaredType;
        }
        return result;
    }

    internal FlowType getTypeAtFlowLoopLabel(FlowState f, FlowNode flow)
    {
        if (f.refKey.IsZero())
        {
            f.refKey = getFlowReferenceKey(f);
        }
        if (f.refKey == nonDottedNameCacheKey)
        {
            // No cache key is generated when binding patterns are in unnarrowable situations
            return new FlowType { t = f.declaredType };
        }
        var key = new FlowLoopKey { flowNode = flow, refKey = f.refKey };
        // If we have previously computed the control flow type for the reference at
        // this flow loop junction, return the cached type.
        var cached = flowLoopCache.GetValueOrDefault(key);
        if (cached != null)
        {
            return new FlowType { t = cached };
        }
        // If this flow loop junction and reference are already being processed, return
        // the union of the types computed for each branch so far, marked as incomplete.
        // It is possible to see an empty array in cases where loops are nested and the
        // back edge of the outer loop reaches an inner loop that is already being analyzed.
        // In such cases we restart the analysis of the inner loop, which will then see
        // a non-empty in-process array for the outer loop and eventually terminate because
        // the first antecedent of a loop junction is always the non-looping control flow
        // path that leads to the top.
        if (flowLoopStack != null)
        {
            foreach (var loopInfo in flowLoopStack)
            {
                if (loopInfo.key == key && loopInfo.types.Count != 0)
                {
                    return newFlowType(getUnionOrEvolvingArrayType(f, loopInfo.types.AsSpan(), UnionReduction.Literal), true /*incomplete*/);
                }
            }
        }
        // Add the flow loop junction and reference to the in-process stack and analyze
        // each antecedent code path.
        var antecedentTypes = getTemporaryTypeSet();
        var subtypeReduction = false;
        FlowType firstAntecedentType = default;
        for (var list = flow.Antecedents; list != null; list = list.Next)
        {
            FlowType flowType;
            if (firstAntecedentType.isNil())
            {
                // The first antecedent of a loop junction is always the non-looping control
                // flow path that leads to the top.
                firstAntecedentType = getTypeAtFlowNode(f, list.Flow);
                flowType = firstAntecedentType;
            }
            else
            {
                // All but the first antecedent are the looping control flow paths that lead
                // back to the loop junction. We track these on the flow loop stack.
                // antecedentTypes is not modified while the entry is on the stack (Go stores the slice header).
                (flowLoopStack ??= new()).Add(new FlowLoopInfo { key = key, types = antecedentTypes });
                var saveFlowTypeCache = flowTypeCache;
                flowTypeCache = null;
                flowType = getTypeAtFlowNode(f, list.Flow);
                flowTypeCache = saveFlowTypeCache;
                flowLoopStack.RemoveAt(flowLoopStack.Count - 1);
                // If we see a value appear in the cache it is a sign that control flow analysis
                // was restarted and completed by checkExpressionCached. We can simply pick up
                // the resulting type and bail out.
                var cached2 = flowLoopCache.GetValueOrDefault(key);
                if (cached2 != null)
                {
                    releaseTemporaryTypeSet(antecedentTypes);
                    return new FlowType { t = cached2 };
                }
            }
            if (!antecedentTypes.contains(flowType.t))
            {
                antecedentTypes.add(flowType.t);
            }
            // If an antecedent type is not a subset of the declared type, we need to perform
            // subtype reduction. This happens when a "foreign" type is injected into the control
            // flow using the instanceof operator or a user defined type predicate.
            if (!isTypeSubsetOf(flowType.t, f.initialType))
            {
                subtypeReduction = true;
            }
            // If the type at a particular antecedent path is the declared type there is no
            // reason to process more antecedents since the only possible outcome is subtypes
            // that will be removed in the final union type anyway.
            if (flowType.t == f.declaredType)
            {
                break;
            }
        }
        // The result is incomplete if the first antecedent (the non-looping control flow path)
        // is incomplete.
        var result = getUnionOrEvolvingArrayType(f, antecedentTypes.AsSpan(), CoreUtil.IfElse(subtypeReduction, UnionReduction.Subtype, UnionReduction.Literal));
        releaseTemporaryTypeSet(antecedentTypes);
        if (firstAntecedentType.incomplete)
        {
            return newFlowType(result, true /*incomplete*/);
        }
        flowLoopCache[key] = result;
        return new FlowType { t = result };
    }

    internal FlowType getTypeAtFlowArrayMutation(FlowState f, FlowNode flow)
    {
        if (f.declaredType == autoType || f.declaredType == autoArrayType)
        {
            var node = flow.Node;
            Node expr;
            if (AstUtil.IsCallExpression(node))
            {
                expr = node.Expression().Expression();
            }
            else
            {
                expr = node.AsBinaryExpression().Left.Expression();
            }
            if (isMatchingReference(f.reference, getReferenceCandidate(expr)))
            {
                var flowType = getTypeAtFlowNode(f, flow.Antecedent);
                if ((flowType.t.objectFlags & ObjectFlags.EvolvingArray) != 0)
                {
                    var evolvedType = flowType.t;
                    if (AstUtil.IsCallExpression(node))
                    {
                        foreach (var arg in node.Arguments() ?? [])
                        {
                            evolvedType = addEvolvingArrayElementType(evolvedType, arg);
                        }
                    }
                    else
                    {
                        // We must get the context free expression type so as to not recur in an uncached fashion on the LHS (which causes exponential blowup in compile time)
                        var indexType = getContextFreeTypeOfExpression(node.AsBinaryExpression().Left.AsElementAccessExpression().ArgumentExpression);
                        if (isTypeAssignableToKind(indexType, TypeFlags.NumberLike))
                        {
                            evolvedType = addEvolvingArrayElementType(evolvedType, node.AsBinaryExpression().Right);
                        }
                    }
                    return newFlowType(evolvedType, flowType.incomplete);
                }
                return flowType;
            }
        }
        return default;
    }
}

public sealed partial class Checker
{
    internal Node getDiscriminantPropertyAccess(FlowState f, Node expr, Type computedType)
    {
        // As long as the computed type is a subset of the declared type, we use the full declared type to detect
        // a discriminant property. In cases where the computed type isn't a subset, e.g because of a preceding type
        // predicate narrowing, we use the actual computed type.
        if ((f.declaredType.flags & TypeFlags.Union) != 0 || (computedType.flags & TypeFlags.Union) != 0)
        {
            var access = getCandidateDiscriminantPropertyAccess(f, expr);
            if (access != null)
            {
                var (name, ok) = getAccessedPropertyName(access);
                if (ok)
                {
                    var t = computedType;
                    if ((f.declaredType.flags & TypeFlags.Union) != 0 && isTypeSubsetOf(computedType, f.declaredType))
                    {
                        t = f.declaredType;
                    }
                    if (isDiscriminantProperty(t, name))
                    {
                        return access;
                    }
                }
            }
        }
        return null;
    }

    internal Node getCandidateDiscriminantPropertyAccess(FlowState f, Node expr)
    {
        if (AstUtil.IsBindingPattern(f.reference) || AstUtil.IsFunctionExpressionOrArrowFunction(f.reference) || AstUtil.IsObjectLiteralMethod(f.reference))
        {
            // When the reference is a binding pattern or function or arrow expression, we are narrowing a pseudo-reference in
            // getNarrowedTypeOfSymbol. An identifier for a destructuring variable declared in the same binding pattern or
            // parameter declared in the same parameter list is a candidate.
            if (AstUtil.IsIdentifier(expr))
            {
                var symbol = getResolvedSymbol(expr);
                var declaration = getExportSymbolOfValueSymbolIfExported(symbol).ValueDeclaration();
                if (declaration != null && (AstUtil.IsBindingElement(declaration) || AstUtil.IsParameterDeclaration(declaration)) && f.reference == declaration.Parent && declaration.Initializer() == null && !hasDotDotDotToken(declaration))
                {
                    return declaration;
                }
            }
        }
        else if (AstUtil.IsAccessExpression(expr))
        {
            // An access expression is a candidate if the reference matches the left hand expression.
            if (isMatchingReference(f.reference, expr.Expression()))
            {
                return expr;
            }
        }
        else if (AstUtil.IsIdentifier(expr))
        {
            var symbol = getResolvedSymbol(expr);
            if (isConstantVariable(symbol))
            {
                var declaration = symbol.ValueDeclaration();
                var initializer = getCandidateVariableDeclarationInitializer(declaration);
                // Given 'const x = obj.kind', allow 'x' as an alias for 'obj.kind'
                if (initializer != null && AstUtil.IsAccessExpression(initializer) && isMatchingReference(f.reference, initializer.Expression()))
                {
                    return initializer;
                }
                // Given 'const { kind: x } = obj', allow 'x' as an alias for 'obj.kind'
                if (AstUtil.IsBindingElement(declaration) && declaration.Initializer() == null)
                {
                    initializer = getCandidateVariableDeclarationInitializer(declaration.Parent.Parent);
                    if (initializer != null && (AstUtil.IsIdentifier(initializer) || AstUtil.IsAccessExpression(initializer)) && isMatchingReference(f.reference, initializer))
                    {
                        return declaration;
                    }
                }
            }
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static Node getCandidateVariableDeclarationInitializer(Node node)
    {
        if (AstUtil.IsVariableDeclaration(node) && node.Type() == null)
        {
            var initializer = node.Initializer();
            if (initializer != null)
            {
                return AstUtil.SkipParentheses(initializer);
            }
        }
        return null;
    }
}

public sealed partial class Checker
{
    // An evolving array type tracks the element types that have so far been seen in an
    // 'x.push(value)' or 'x[n] = value' operation along the control flow graph. Evolving
    // array types are ultimately converted into manifest array types (using getFinalArrayType)
    // and never escape the getFlowTypeOfReference function.
    internal Type getEvolvingArrayType(Type elementType)
    {
        var key = new CachedTypeKey { kind = CachedTypeKind.EvolvingArrayType, typeId = elementType.id };
        var result = cachedTypes.GetValueOrDefault(key);
        if (result == null)
        {
            result = newObjectType(ObjectFlags.EvolvingArray, null);
            result.AsEvolvingArrayType().elementType = elementType;
            cachedTypes[key] = result;
        }
        return result;
    }

    internal Type getElementTypeOfEvolvingArrayType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.EvolvingArray) != 0)
        {
            return t.AsEvolvingArrayType().elementType;
        }
        return neverType;
    }
}

public static partial class CheckerUtil
{
    internal static bool isEvolvingArrayTypeList(ReadOnlySpan<Type> types)
    {
        var hasEvolvingArrayType = false;
        foreach (var t in types)
        {
            if ((t.flags & TypeFlags.Never) == 0)
            {
                if ((t.objectFlags & ObjectFlags.EvolvingArray) == 0)
                {
                    return false;
                }
                hasEvolvingArrayType = true;
            }
        }
        return hasEvolvingArrayType;
    }
}

public sealed partial class Checker
{
    // Return true if the given node is 'x' in an 'x.length', x.push(value)', 'x.unshift(value)' or
    // 'x[n] = value' operation, where 'n' is an expression of type any, undefined, or a number-like type.
    internal bool isEvolvingArrayOperationTarget(Node node)
    {
        var root = getReferenceRoot(node);
        var parent = root.Parent;
        var isLengthPushOrUnshift = AstUtil.IsPropertyAccessExpression(parent) && (parent.Name().Text() == "length" ||
            AstUtil.IsCallExpression(parent.Parent) && AstUtil.IsIdentifier(parent.Name()) && AstUtil.IsPushOrUnshiftIdentifier(parent.Name()));
        var isElementAssignment = AstUtil.IsElementAccessExpression(parent) && parent.Expression() == root &&
            AstUtil.IsBinaryExpression(parent.Parent) && parent.Parent.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken &&
            parent.Parent.AsBinaryExpression().Left == parent && !AstUtil.IsAssignmentTarget(parent.Parent) &&
            isTypeAssignableToKind(getTypeOfExpression(parent.AsElementAccessExpression().ArgumentExpression), TypeFlags.NumberLike);
        return isLengthPushOrUnshift || isElementAssignment;
    }

    // When adding evolving array element types we do not perform subtype reduction. Instead,
    // we defer subtype reduction until the evolving array type is finalized into a manifest
    // array type.
    internal Type addEvolvingArrayElementType(Type evolvingArrayType, Node node)
    {
        var newElementType = getRegularTypeOfObjectLiteral(getBaseTypeOfLiteralType(getContextFreeTypeOfExpression(node)));
        var elementType = evolvingArrayType.AsEvolvingArrayType().elementType;
        if (isTypeSubsetOf(newElementType, elementType))
        {
            return evolvingArrayType;
        }
        return getEvolvingArrayType(getUnionType([elementType, newElementType]));
    }

    internal Type finalizeEvolvingArrayType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.EvolvingArray) != 0)
        {
            return getFinalArrayType(t.AsEvolvingArrayType());
        }
        return t;
    }

    internal Type getFinalArrayType(EvolvingArrayType t)
    {
        if (t.finalArrayType == null)
        {
            t.finalArrayType = createFinalArrayType(t.elementType);
        }
        return t.finalArrayType;
    }

    internal Type createFinalArrayType(Type elementType)
    {
        if ((elementType.flags & TypeFlags.Never) != 0)
        {
            return autoArrayType;
        }
        if ((elementType.flags & TypeFlags.Union) != 0)
        {
            return createArrayType(getUnionTypeEx(elementType.Types(), UnionReduction.Subtype, null, null));
        }
        return createArrayType(elementType);
    }

    internal void reportFlowControlError(Node node)
    {
        var block = AstUtil.FindAncestor(node, AstUtil.IsFunctionOrModuleBlock);
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        var span = ScannerUtil.GetRangeOfTokenAtPosition(sourceFile, block.StatementList().Pos());
        addDiagnostic(AstUtil.NewDiagnostic(sourceFile, span, Diagnostics.The_containing_function_or_module_body_is_too_large_for_control_flow_analysis));
    }

    internal bool isMatchingReference(Node source, Node target)
    {
        switch (target.Kind)
        {
            case Kind.ParenthesizedExpression:
            case Kind.NonNullExpression:
                return isMatchingReference(source, target.Expression());
            case Kind.BinaryExpression:
                return AstUtil.IsAssignmentExpression(target, false) && isMatchingReference(source, target.AsBinaryExpression().Left) ||
                    AstUtil.IsBinaryExpression(target) && target.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken &&
                        isMatchingReference(source, target.AsBinaryExpression().Right);
        }
        switch (source.Kind)
        {
            case Kind.MetaProperty:
                return AstUtil.IsMetaProperty(target) && source.AsMetaProperty().KeywordToken == target.AsMetaProperty().KeywordToken && source.Name().Text() == target.Name().Text();
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
                if (AstUtil.IsThisInTypeQuery(source))
                {
                    return target.Kind == Kind.ThisKeyword;
                }
                if (AstUtil.IsIdentifier(target))
                {
                    return getResolvedSymbol(source) == getResolvedSymbol(target);
                }
                if (AstUtil.IsVariableDeclaration(target) || AstUtil.IsBindingElement(target))
                {
                    // A declaration's symbol is named by its identifier, so a reference with a
                    // different name cannot resolve to it. Checking names first avoids loading
                    // the symbols of every unrelated declaration seen while walking flow nodes.
                    var name = target.Name();
                    if (name != null && AstUtil.IsIdentifier(name) && name.Text() != source.Text())
                    {
                        return false;
                    }
                    return getExportSymbolOfValueSymbolIfExported(getResolvedSymbol(source)) == getSymbolOfDeclaration(target);
                }
                return false;
            case Kind.ThisKeyword:
                return target.Kind == Kind.ThisKeyword;
            case Kind.SuperKeyword:
                return target.Kind == Kind.SuperKeyword;
            case Kind.NonNullExpression:
            case Kind.ParenthesizedExpression:
            case Kind.SatisfiesExpression:
                return isMatchingReference(source.Expression(), target);
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            {
                if (!AstUtil.IsAccessExpression(target))
                {
                    return false;
                }
                var (sourcePropertyName, ok) = getAccessedPropertyName(source);
                if (ok)
                {
                    var (targetPropertyName, ok2) = getAccessedPropertyName(target);
                    if (ok2)
                    {
                        return targetPropertyName == sourcePropertyName && isMatchingReference(source.Expression(), target.Expression());
                    }
                }
                if (AstUtil.IsElementAccessExpression(source) && AstUtil.IsElementAccessExpression(target))
                {
                    var sourceArg = source.AsElementAccessExpression().ArgumentExpression;
                    var targetArg = target.AsElementAccessExpression().ArgumentExpression;
                    if (AstUtil.IsIdentifier(sourceArg) && AstUtil.IsIdentifier(targetArg))
                    {
                        var symbol = getResolvedSymbol(sourceArg);
                        if (symbol == getResolvedSymbol(targetArg) && (isConstantVariable(symbol) || isParameterOrMutableLocalVariable(symbol) && !isSymbolAssigned(symbol)))
                        {
                            return isMatchingReference(source.Expression(), target.Expression());
                        }
                    }
                }
                break;
            }
            case Kind.QualifiedName:
                if (AstUtil.IsAccessExpression(target))
                {
                    var (targetPropertyName, ok) = getAccessedPropertyName(target);
                    if (ok)
                    {
                        return source.AsQualifiedName().Right.Text() == targetPropertyName && isMatchingReference(source.AsQualifiedName().Left, target.Expression());
                    }
                }
                break;
            case Kind.BinaryExpression:
                return AstUtil.IsBinaryExpression(source) && source.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken && isMatchingReference(source.AsBinaryExpression().Right, target);
        }
        return false;
    }

    // Return the flow cache key for a "dotted name" (i.e. a sequence of identifiers
    // separated by dots). The key consists of the id of the symbol referenced by the
    // leftmost identifier followed by zero or more property names separated by dots.
    // The result is nonDottedNameCacheKey if the reference isn't a dotted name.
    internal CacheHashKey getFlowReferenceKey(FlowState f)
    {
        var b = new keyBuilder();
        if (writeFlowCacheKey(ref b, f.reference, f.declaredType, f.initialType, f.flowContainer))
        {
            return b.hash();
        }
        return nonDottedNameCacheKey; // Reference isn't a dotted name
    }

    internal bool writeFlowCacheKey(ref keyBuilder b, Node node, Type declaredType, Type initialType, Node flowContainer)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                if (!AstUtil.IsThisInTypeQuery(node))
                {
                    var symbol = getResolvedSymbol(node);
                    if (symbol == unknownSymbol)
                    {
                        return false;
                    }
                    b.writeSymbol(symbol);
                }
                goto case Kind.ThisKeyword;
            case Kind.ThisKeyword:
                b.writeByte((byte)':');
                b.writeType(declaredType);
                if (initialType != declaredType)
                {
                    b.writeByte((byte)'=');
                    b.writeType(initialType);
                }
                if (flowContainer != null)
                {
                    b.writeByte((byte)'@');
                    b.writeNode(flowContainer);
                }
                return true;
            case Kind.NonNullExpression:
            case Kind.ParenthesizedExpression:
                return writeFlowCacheKey(ref b, node.Expression(), declaredType, initialType, flowContainer);
            case Kind.QualifiedName:
                if (!writeFlowCacheKey(ref b, node.AsQualifiedName().Left, declaredType, initialType, flowContainer))
                {
                    return false;
                }
                b.writeByte((byte)'.');
                b.writeString(node.AsQualifiedName().Right.Text());
                return true;
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            {
                var (propName, ok) = getAccessedPropertyName(node);
                if (ok)
                {
                    if (!writeFlowCacheKey(ref b, node.Expression(), declaredType, initialType, flowContainer))
                    {
                        return false;
                    }
                    b.writeByte((byte)'.');
                    b.writeString(propName);
                    return true;
                }
                if (AstUtil.IsElementAccessExpression(node) && AstUtil.IsIdentifier(node.AsElementAccessExpression().ArgumentExpression))
                {
                    var symbol = getResolvedSymbol(node.AsElementAccessExpression().ArgumentExpression);
                    if (isConstantVariable(symbol) || isParameterOrMutableLocalVariable(symbol) && !isSymbolAssigned(symbol))
                    {
                        if (!writeFlowCacheKey(ref b, node.Expression(), declaredType, initialType, flowContainer))
                        {
                            return false;
                        }
                        b.writeString(".@");
                        b.writeSymbol(symbol);
                        return true;
                    }
                }
                break;
            }
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.MethodDeclaration:
                b.writeNode(node);
                b.writeByte((byte)'#');
                b.writeType(declaredType);
                return true;
        }
        return false;
    }

    internal (string, bool) getAccessedPropertyName(Node access)
    {
        if (AstUtil.IsPropertyAccessExpression(access))
        {
            return (access.Name().Text(), true);
        }
        if (AstUtil.IsElementAccessExpression(access))
        {
            return tryGetElementAccessExpressionName(access.AsElementAccessExpression());
        }
        if (AstUtil.IsBindingElement(access))
        {
            return getDestructuringPropertyName(access);
        }
        if (AstUtil.IsParameterDeclaration(access))
        {
            return (Array.IndexOf(access.Parent.Parameters(), access).ToString(CultureInfo.InvariantCulture), true);
        }
        return ("", false);
    }

    internal (string, bool) tryGetElementAccessExpressionName(ElementAccessExpression node)
    {
        if (AstUtil.IsStringOrNumericLiteralLike(node.ArgumentExpression))
        {
            return (node.ArgumentExpression.Text(), true);
        }
        if (AstUtil.IsEntityNameExpression(node.ArgumentExpression))
        {
            return tryGetNameFromEntityNameExpression(node.ArgumentExpression);
        }
        return ("", false);
    }

    internal (string, bool) tryGetNameFromEntityNameExpression(Node node)
    {
        var symbol = resolveEntityName(node, SymbolFlags.Value, true /*ignoreErrors*/, false, null);
        if (symbol == null || !(isConstantVariable(symbol) || ((symbol.Flags() & SymbolFlags.EnumMember) != 0)))
        {
            return ("", false);
        }
        var declaration = symbol.ValueDeclaration();
        if (declaration == null)
        {
            return ("", false);
        }
        var t = tryGetTypeFromTypeNode(declaration);
        if (t != null)
        {
            var (name, ok) = CheckerUtil.tryGetNameFromType(t);
            if (ok)
            {
                return (name, true);
            }
        }
        // We exclude binding elements because their initializers don't solely determine their types and resolving
        // full types can cause circularities (see https://github.com/microsoft/TypeScript/issues/63192).
        if (hasOnlyExpressionInitializer(declaration) && !AstUtil.IsBindingElement(declaration) && isBlockScopedNameDeclaredBeforeUse(declaration, node))
        {
            var initializer = declaration.Initializer();
            if (initializer != null)
            {
                var initializerType = getTypeOfExpression(initializer);
                if (initializerType != null)
                {
                    return CheckerUtil.tryGetNameFromType(initializerType);
                }
            }
            else if (AstUtil.IsEnumMember(declaration))
            {
                return AstUtil.TryGetTextOfPropertyName(declaration.Name());
            }
        }
        return ("", false);
    }
}

public static partial class CheckerUtil
{
    internal static (string, bool) tryGetNameFromType(Type t)
    {
        if ((t.flags & TypeFlags.UniqueESSymbol) != 0)
        {
            return (t.AsUniqueESSymbolType().name, true);
        }
        if ((t.flags & TypeFlags.StringOrNumberLiteral) != 0)
        {
            return (EvaluatorUtil.AnyToString(t.AsLiteralType().value), true);
        }
        return ("", false);
    }
}

public sealed partial class Checker
{
    internal (string, bool) getDestructuringPropertyName(Node node)
    {
        var parent = node.Parent;
        if (AstUtil.IsBindingElement(node) && AstUtil.IsObjectBindingPattern(parent))
        {
            return getLiteralPropertyNameText(getBindingElementPropertyName(node));
        }
        if (AstUtil.IsPropertyAssignment(node) || AstUtil.IsShorthandPropertyAssignment(node))
        {
            return getLiteralPropertyNameText(node.Name());
        }
        if (AstUtil.IsArrayLiteralExpression(parent) || AstUtil.IsArrayBindingPattern(parent))
        {
            return (Array.IndexOf(parent.Elements(), node).ToString(CultureInfo.InvariantCulture), true);
        }
        return ("", false);
    }

    internal (string, bool) getLiteralPropertyNameText(Node name)
    {
        var t = getLiteralTypeFromPropertyName(name);
        if ((t.flags & (TypeFlags.StringLiteral | TypeFlags.NumberLiteral)) != 0)
        {
            return (EvaluatorUtil.AnyToString(t.AsLiteralType().value), true);
        }
        return ("", false);
    }
}

public sealed partial class Checker
{
    internal bool isConstantReference(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ThisKeyword:
                return true;
            case Kind.Identifier:
                if (!AstUtil.IsThisInTypeQuery(node))
                {
                    var symbol = getResolvedSymbol(node);
                    return isConstantVariable(symbol) || isParameterOrMutableLocalVariable(symbol) && !isSymbolAssigned(symbol) || symbol.ValueDeclaration() != null && AstUtil.IsFunctionExpression(symbol.ValueDeclaration());
                }
                break;
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                // The resolvedSymbol property is initialized by checkPropertyAccess or checkElementAccess before we get here.
                if (isConstantReference(node.Expression()))
                {
                    var symbol = getResolvedSymbolOrNil(node);
                    if (symbol != null)
                    {
                        return isReadonlySymbol(symbol);
                    }
                }
                break;
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
                var rootDeclaration = AstUtil.GetRootDeclaration(node.Parent);
                if (AstUtil.IsParameterDeclaration(rootDeclaration) || AstUtil.IsVariableDeclaration(rootDeclaration) && AstUtil.IsCatchClause(rootDeclaration.Parent))
                {
                    return !isSomeSymbolAssigned(rootDeclaration);
                }
                return AstUtil.IsVariableDeclaration(rootDeclaration) && isVarConstLike(rootDeclaration);
        }
        return false;
    }

    internal bool containsMatchingReference(Node source, Node target)
    {
        while (AstUtil.IsAccessExpression(source))
        {
            source = source.Expression();
            if (isMatchingReference(source, target))
            {
                return true;
            }
        }
        return false;
    }

    internal bool optionalChainContainsReference(Node source, Node target)
    {
        while (AstUtil.IsOptionalChain(source))
        {
            source = source.Expression();
            if (isMatchingReference(source, target))
            {
                return true;
            }
        }
        return false;
    }

    internal Node getReferenceCandidate(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ParenthesizedExpression:
                return getReferenceCandidate(node.Expression());
            case Kind.BinaryExpression:
                switch (node.AsBinaryExpression().OperatorToken.Kind)
                {
                    case Kind.EqualsToken:
                    case Kind.BarBarEqualsToken:
                    case Kind.AmpersandAmpersandEqualsToken:
                    case Kind.QuestionQuestionEqualsToken:
                        return getReferenceCandidate(node.AsBinaryExpression().Left);
                    case Kind.CommaToken:
                        return getReferenceCandidate(node.AsBinaryExpression().Right);
                }
                break;
        }
        return node;
    }

    internal Node getReferenceRoot(Node node)
    {
        var parent = node.Parent;
        if (AstUtil.IsParenthesizedExpression(parent) ||
            AstUtil.IsBinaryExpression(parent) && parent.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken && parent.AsBinaryExpression().Left == node ||
            AstUtil.IsBinaryExpression(parent) && parent.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken && parent.AsBinaryExpression().Right == node)
        {
            return getReferenceRoot(parent);
        }
        return node;
    }

    internal bool hasMatchingArgument(Node expression, Node reference)
    {
        foreach (var argument in expression.Arguments() ?? [])
        {
            if (isOrContainsMatchingReference(reference, argument) || optionalChainContainsReference(argument, reference))
            {
                return true;
            }
        }
        if (AstUtil.IsPropertyAccessExpression(expression.Expression()) && isOrContainsMatchingReference(reference, expression.Expression().Expression()))
        {
            return true;
        }
        return false;
    }

    internal bool isOrContainsMatchingReference(Node source, Node target) =>
        isMatchingReference(source, target) || containsMatchingReference(source, target);

    // Return a new type in which occurrences of the string, number and bigint primitives and placeholder template
    // literal types in typeWithPrimitives have been replaced with occurrences of compatible and more specific types
    // from typeWithLiterals. This is essentially a limited form of intersection between the two types. We avoid a
    // true intersection because it is more costly and, when applied to union types, generates a large number of
    // types we don't actually care about.
    internal Type replacePrimitivesWithLiterals(Type typeWithPrimitives, Type typeWithLiterals)
    {
        if (maybeTypeOfKind(typeWithPrimitives, TypeFlags.String | TypeFlags.TemplateLiteral | TypeFlags.Number | TypeFlags.BigInt) &&
            maybeTypeOfKind(typeWithLiterals, TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping | TypeFlags.NumberLiteral | TypeFlags.BigIntLiteral))
        {
            return mapType(typeWithPrimitives, t =>
            {
                if ((t.flags & TypeFlags.String) != 0)
                {
                    return extractTypesOfKind(typeWithLiterals, TypeFlags.String | TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping);
                }
                if (isPatternLiteralType(t) && !maybeTypeOfKind(typeWithLiterals, TypeFlags.String | TypeFlags.TemplateLiteral | TypeFlags.StringMapping))
                {
                    return extractTypesOfKind(typeWithLiterals, TypeFlags.StringLiteral);
                }
                if ((t.flags & TypeFlags.Number) != 0)
                {
                    return extractTypesOfKind(typeWithLiterals, TypeFlags.Number | TypeFlags.NumberLiteral);
                }
                if ((t.flags & TypeFlags.BigInt) != 0)
                {
                    return extractTypesOfKind(typeWithLiterals, TypeFlags.BigInt | TypeFlags.BigIntLiteral);
                }
                return t;
            });
        }
        return typeWithPrimitives;
    }
}

public static partial class CheckerUtil
{
    internal static bool isCoercibleUnderDoubleEquals(Type source, Type target) =>
        (source.flags & (TypeFlags.Number | TypeFlags.String | TypeFlags.BooleanLiteral)) != 0 &&
            (target.flags & (TypeFlags.Number | TypeFlags.String | TypeFlags.Boolean)) != 0;
}

public sealed partial class Checker
{
    internal bool isExhaustiveSwitchStatement(Node node)
    {
        ref var links = ref switchStatementLinks.Get(node);
        if (links.exhaustiveState == ExhaustiveState.Unknown)
        {
            // Indicate resolution is in process
            links.exhaustiveState = ExhaustiveState.Computing;
            var isExhaustive = computeExhaustiveSwitchStatement(node);
            if (links.exhaustiveState == ExhaustiveState.Computing)
            {
                links.exhaustiveState = CoreUtil.IfElse(isExhaustive, ExhaustiveState.True, ExhaustiveState.False);
            }
        }
        else if (links.exhaustiveState == ExhaustiveState.Computing)
        {
            // Resolve circularity to false
            links.exhaustiveState = ExhaustiveState.False;
        }
        return links.exhaustiveState == ExhaustiveState.True;
    }

    internal bool computeExhaustiveSwitchStatement(Node node)
    {
        if (AstUtil.IsTypeOfExpression(node.Expression()))
        {
            var witnesses = getSwitchClauseTypeOfWitnesses(node);
            if (witnesses == null)
            {
                return false;
            }
            var operandConstraint = getBaseConstraintOrType(checkExpressionCached(node.Expression().Expression()));
            // Get the not-equal flags for all handled cases.
            var notEqualFacts = getNotEqualFactsFromTypeofSwitch(0, 0, witnesses);
            if ((operandConstraint.flags & TypeFlags.AnyOrUnknown) != 0)
            {
                // We special case the top types to be exhaustive when all cases are handled.
                return (TypeFacts.AllTypeofNE & notEqualFacts) == TypeFacts.AllTypeofNE;
            }
            // A missing not-equal flag indicates that the type wasn't handled by some case.
            return !someType(operandConstraint, t => getTypeFacts(t, notEqualFacts) == notEqualFacts);
        }
        var t = getBaseConstraintOrType(checkExpressionCached(node.Expression()));
        if (!isLiteralType(t))
        {
            return false;
        }
        var switchTypes = getSwitchClauseTypes(node);
        if (len(switchTypes) == 0 || CoreUtil.Some(switchTypes, isNeitherUnitTypeNorNever))
        {
            return false;
        }
        return eachTypeContainedIn(mapType(t, getRegularTypeOfLiteralType), switchTypes);
    }

    internal bool eachTypeContainedIn(Type source, Type[] types)
    {
        if ((source.flags & TypeFlags.Union) != 0)
        {
            return !CoreUtil.Some(source.AsUnionType().types, t => Array.IndexOf(types, t) < 0);
        }
        return types != null && Array.IndexOf(types, source) >= 0;
    }

    // Get the type names from all cases in a switch on `typeof`. The default clause and/or duplicate type names are
    // represented as empty strings. Return nil if one or more case clause expressions are not string literals.
    internal string[] getSwitchClauseTypeOfWitnesses(Node node)
    {
        ref var links = ref switchStatementLinks.Get(node);
        if (!links.witnessesComputed)
        {
            var clauses = node.AsSwitchStatement().CaseBlock.AsCaseBlock().Clauses.Nodes;
            var witnesses = new string[len(clauses)];
            Array.Fill(witnesses, ""); // Go: make([]string, n) is filled with ""
            for (var i = 0; i < len(clauses); i++)
            {
                var clause = clauses[i];
                if (clause.Kind == Kind.CaseClause)
                {
                    if (!AstUtil.IsStringLiteralLike(clause.Expression()))
                    {
                        witnesses = null;
                        break;
                    }
                    var text = clause.Expression().Text();
                    if (Array.IndexOf(witnesses, text) < 0)
                    {
                        witnesses[i] = text;
                    }
                }
            }
            links.witnesses = witnesses;
            links.witnessesComputed = true;
        }
        return links.witnesses;
    }

    // Return the combined not-equal type facts for all cases except those between the start and end indices.
    internal TypeFacts getNotEqualFactsFromTypeofSwitch(int start, int end, string[] witnesses)
    {
        var facts = TypeFacts.None;
        for (var i = 0; i < len(witnesses); i++)
        {
            var witness = witnesses[i];
            if ((i < start || i >= end) && witness != "")
            {
                if (!typeofNEFacts.TryGetValue(witness, out var f))
                {
                    f = TypeFacts.TypeofNEHostObject;
                }
                facts |= f;
            }
        }
        return facts;
    }

    internal Type[] getSwitchClauseTypes(Node node)
    {
        ref var links = ref switchStatementLinks.Get(node);
        if (!links.switchTypesComputed)
        {
            var clauses = node.AsSwitchStatement().CaseBlock.AsCaseBlock().Clauses.Nodes;
            var types = new Type[len(clauses)];
            for (var i = 0; i < len(clauses); i++)
            {
                types[i] = getTypeOfSwitchClause(clauses[i]);
            }
            links.switchTypes = types;
            links.switchTypesComputed = true;
        }
        return links.switchTypes;
    }

    internal Type getTypeOfSwitchClause(Node clause)
    {
        if (clause.Kind == Kind.CaseClause)
        {
            return getRegularTypeOfLiteralType(getTypeOfExpression(clause.Expression()));
        }
        return neverType;
    }

    internal Signature getEffectsSignature(Node node)
    {
        ref var links = ref signatureLinks.Get(node);
        var signature = links.effectsSignature;
        if (signature == null)
        {
            // A call expression parented by an expression statement is a potential assertion. Other call
            // expressions are potential type predicate function calls. In order to avoid triggering
            // circularities in control flow analysis, we use getTypeOfDottedName when resolving the call
            // target expression of an assertion.
            Type funcType = null;
            if (AstUtil.IsBinaryExpression(node))
            {
                var rightType = checkNonNullExpression(node.AsBinaryExpression().Right);
                funcType = getSymbolHasInstanceMethodOfObjectType(rightType);
            }
            else if (AstUtil.IsExpressionStatement(node.Parent))
            {
                funcType = getTypeOfDottedName(node.Expression(), null /*diagnostic*/);
            }
            else if (node.Expression().Kind != Kind.SuperKeyword)
            {
                if (AstUtil.IsOptionalChain(node))
                {
                    funcType = checkNonNullType(getOptionalExpressionType(checkExpression(node.Expression()), node.Expression()), node.Expression());
                }
                else
                {
                    funcType = checkNonNullExpression(node.Expression());
                }
            }
            Type apparentType = null;
            if (funcType != null)
            {
                apparentType = getApparentType(funcType);
            }
            var signatures = getSignaturesOfType(apparentType ?? unknownType, SignatureKind.Call);
            if (len(signatures) == 1 && len(signatures[0].TypeParameters()) == 0)
            {
                signature = signatures[0];
            }
            else if (CoreUtil.Some(signatures, hasTypePredicateOrNeverReturnType))
            {
                signature = getResolvedSignature(node, null, CheckMode.Normal);
            }
            if (!(signature != null && hasTypePredicateOrNeverReturnType(signature)))
            {
                signature = unknownSignature;
            }
            links.effectsSignature = signature;
        }
        if (signature == unknownSignature)
        {
            return null;
        }
        return signature;
    }

    /**
     * Get the type of the `[Symbol.hasInstance]` method of an object type.
     */
    internal Type getSymbolHasInstanceMethodOfObjectType(Type t)
    {
        var hasInstancePropertyName = getPropertyNameForKnownSymbolName("hasInstance");
        if (allTypesAssignableToKind(t, TypeFlags.NonPrimitive))
        {
            var hasInstanceProperty = getPropertyOfType(t, hasInstancePropertyName);
            if (hasInstanceProperty != null)
            {
                var hasInstancePropertyType = getTypeOfSymbol(hasInstanceProperty);
                if (hasInstancePropertyType != null && len(getSignaturesOfType(hasInstancePropertyType, SignatureKind.Call)) != 0)
                {
                    return hasInstancePropertyType;
                }
            }
        }
        return null;
    }

    internal string getPropertyNameForKnownSymbolName(string symbolName)
    {
        var ctorType = getGlobalESSymbolConstructorSymbolOrNil();
        if (ctorType != null)
        {
            var uniqueType = getTypeOfPropertyOfType(getTypeOfSymbol(ctorType), symbolName);
            if (uniqueType != null && isTypeUsableAsPropertyName(uniqueType))
            {
                return getPropertyNameFromType(uniqueType);
            }
        }
        return AstUtil.InternalSymbolNamePrefix + "@" + symbolName;
    }

    // We require the dotted function name in an assertion expression to be comprised of identifiers
    // that reference function, method, class or value module symbols; or variable, property or
    // parameter symbols with declarations that have explicit type annotations. Such references are
    // resolvable with no possibility of triggering circularities in control flow analysis.
    internal Type getTypeOfDottedName(Node node, Diagnostic diagnostic)
    {
        if ((node.Flags & NodeFlags.InWithStatement) == 0)
        {
            switch (node.Kind)
            {
                case Kind.Identifier:
                    var symbol = getExportSymbolOfValueSymbolIfExported(getResolvedSymbol(node));
                    return getExplicitTypeOfSymbol(symbol, diagnostic);
                case Kind.ThisKeyword:
                    return getExplicitThisType(node);
                case Kind.SuperKeyword:
                    return checkSuperExpression(node);
                case Kind.PropertyAccessExpression:
                    var t = getTypeOfDottedName(node.Expression(), diagnostic);
                    if (t != null)
                    {
                        var name = node.Name();
                        Symbol prop = null;
                        if (AstUtil.IsPrivateIdentifier(name))
                        {
                            if (t.symbol != null)
                            {
                                prop = getPropertyOfType(t, BinderUtil.GetSymbolNameForPrivateIdentifier(t.symbol, name.Text()));
                            }
                        }
                        else
                        {
                            prop = getPropertyOfType(t, name.Text());
                        }
                        if (prop != null)
                        {
                            return getExplicitTypeOfSymbol(prop, diagnostic);
                        }
                    }
                    break;
                case Kind.ParenthesizedExpression:
                    return getTypeOfDottedName(node.Expression(), diagnostic);
            }
        }
        return null;
    }

    internal Type getExplicitTypeOfSymbol(Symbol symbol, Diagnostic diagnostic)
    {
        symbol = resolveSymbol(symbol);
        if (!resolvingExplicitTypeOfSymbol.AddIfAbsent(symbol))
        {
            return null;
        }
        try
        {
            if ((symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Method | SymbolFlags.Class | SymbolFlags.ValueModule)) != 0)
            {
                return getTypeOfSymbol(symbol);
            }
            if ((symbol.Flags() & (SymbolFlags.Variable | SymbolFlags.Property)) != 0)
            {
                if ((symbol.CheckFlags() & CheckFlags.Mapped) != 0)
                {
                    var origin = mappedSymbolLinks.Get(symbol).syntheticOrigin;
                    if (origin != null && getExplicitTypeOfSymbol(origin, diagnostic) != null)
                    {
                        return getTypeOfSymbol(symbol);
                    }
                }
                var declaration = symbol.ValueDeclaration();
                if (declaration != null)
                {
                    if (isDeclarationWithExplicitTypeAnnotation(declaration))
                    {
                        return getTypeOfSymbol(symbol);
                    }
                    if (AstUtil.IsVariableDeclaration(declaration) && AstUtil.IsForOfStatement(declaration.Parent.Parent))
                    {
                        var statement = declaration.Parent.Parent;
                        var expressionType = getTypeOfDottedName(statement.Expression(), null /*diagnostic*/);
                        if (expressionType != null)
                        {
                            IterationUse use;
                            if (statement.AsForInOrOfStatement().AwaitModifier != null)
                            {
                                use = IterationUse.ForAwaitOf;
                            }
                            else
                            {
                                use = IterationUse.ForOf;
                            }
                            return checkIteratedTypeOrElementType(use, expressionType, undefinedType, null /*errorNode*/);
                        }
                    }
                    if (diagnostic != null)
                    {
                        diagnostic.AddRelatedInfo(createDiagnosticForNode(declaration, Diagnostics.X_0_needs_an_explicit_type_annotation, symbolToString(symbol)));
                    }
                }
            }
            return null;
        }
        finally
        {
            resolvingExplicitTypeOfSymbol.Delete(symbol);
        }
    }

    internal bool isDeclarationWithExplicitTypeAnnotation(Node node) =>
        (AstUtil.IsVariableDeclaration(node) || AstUtil.IsPropertyDeclaration(node) || AstUtil.IsPropertySignatureDeclaration(node) || AstUtil.IsParameterDeclaration(node)) && node.Type() != null ||
            isExpandoPropertyFunctionWithReturnTypeAnnotation(node);

    internal bool isExpandoPropertyFunctionWithReturnTypeAnnotation(Node node)
    {
        if (AstUtil.IsBinaryExpression(node))
        {
            var expr = node.AsBinaryExpression().Right;
            if (AstUtil.IsFunctionLike(expr) && expr.Type() != null)
            {
                return true;
            }
        }
        return false;
    }

    internal bool hasTypePredicateOrNeverReturnType(Signature sig) =>
        getTypePredicateOfSignature(sig) != null || sig.declaration != null && ((getReturnTypeFromAnnotation(sig.declaration) ?? unknownType).flags & TypeFlags.Never) != 0;

    internal Type getExplicitThisType(Node node)
    {
        var container = AstUtil.GetThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
        if (AstUtil.IsFunctionLike(container))
        {
            var signature = getSignatureFromDeclaration(container);
            if (signature.ThisParameter() != null)
            {
                return getExplicitTypeOfSymbol(signature.ThisParameter(), null);
            }
        }
        if (container.Parent != null && AstUtil.IsClassLike(container.Parent))
        {
            var symbol = getSymbolOfDeclaration(container.Parent);
            if (AstUtil.IsStatic(container))
            {
                return getTypeOfSymbol(symbol);
            }
            else
            {
                return getDeclaredTypeOfSymbol(symbol).AsInterfaceType().thisType;
            }
        }
        return null;
    }

    internal Type getInitialType(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
                return getInitialTypeOfVariableDeclaration(node);
            case Kind.BindingElement:
                return getInitialTypeOfBindingElement(node);
        }
        throw new InvalidOperationException("Unhandled case in getInitialType");
    }

    internal Type getInitialTypeOfVariableDeclaration(Node node)
    {
        if (node.Initializer() != null)
        {
            return getTypeOfInitializer(node.Initializer());
        }
        if (AstUtil.IsForInStatement(node.Parent.Parent))
        {
            return stringType;
        }
        if (AstUtil.IsForOfStatement(node.Parent.Parent))
        {
            var t = checkRightHandSideOfForOf(node.Parent.Parent);
            if (t != null)
            {
                return t;
            }
        }
        return errorType;
    }

    internal Type getTypeOfInitializer(Node node)
    {
        // Return the cached type if one is available. If the type of the variable was inferred
        // from its initializer, we'll already have cached the type. Otherwise we compute it now
        // without caching such that transient types are reflected.
        if (typeNodeLinks.Has(node))
        {
            var t = typeNodeLinks.Get(node).resolvedType;
            if (t != null)
            {
                return t;
            }
        }
        return getTypeOfExpression(node);
    }

    internal Type getInitialTypeOfBindingElement(Node node)
    {
        var pattern = node.Parent;
        var parentType = getInitialType(pattern.Parent);
        Type t;
        if (AstUtil.IsObjectBindingPattern(pattern))
        {
            t = getTypeOfDestructuredProperty(parentType, getBindingElementPropertyName(node));
        }
        else if (!hasDotDotDotToken(node))
        {
            t = getTypeOfDestructuredArrayElement(parentType, Array.IndexOf(pattern.Elements(), node));
        }
        else
        {
            t = getTypeOfDestructuredSpreadExpression(parentType);
        }
        return getTypeWithDefault(t, node.Initializer());
    }

    internal Type getAssignedType(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.ForInStatement:
                return stringType;
            case Kind.ForOfStatement:
                var t = checkRightHandSideOfForOf(parent);
                if (t != null)
                {
                    return t;
                }
                break;
            case Kind.BinaryExpression:
                return getAssignedTypeOfBinaryExpression(parent);
            case Kind.DeleteExpression:
                return undefinedType;
            case Kind.ArrayLiteralExpression:
                return getAssignedTypeOfArrayLiteralElement(parent, node);
            case Kind.SpreadElement:
                return getAssignedTypeOfSpreadExpression(parent);
            case Kind.PropertyAssignment:
                return getAssignedTypeOfPropertyAssignment(parent);
            case Kind.ShorthandPropertyAssignment:
                return getAssignedTypeOfShorthandPropertyAssignment(parent);
        }
        return errorType;
    }
}

public sealed partial class Checker
{
    internal Type getAssignedTypeOfBinaryExpression(Node node)
    {
        var isDestructuringDefaultAssignment = AstUtil.IsArrayLiteralExpression(node.Parent) && isDestructuringAssignmentTarget(node.Parent) ||
            AstUtil.IsPropertyAssignment(node.Parent) && isDestructuringAssignmentTarget(node.Parent.Parent);
        if (isDestructuringDefaultAssignment)
        {
            return getTypeWithDefault(getAssignedType(node), node.AsBinaryExpression().Right);
        }
        return getTypeOfExpression(node.AsBinaryExpression().Right);
    }

    internal Type getAssignedTypeOfArrayLiteralElement(Node node, Node element) =>
        getTypeOfDestructuredArrayElement(getAssignedType(node), Array.IndexOf(node.Elements(), element));

    internal Type getTypeOfDestructuredArrayElement(Type t, int index)
    {
        if (everyType(t, isTupleLikeType))
        {
            var elementType = getTupleElementType(t, index);
            if (elementType != null)
            {
                return elementType;
            }
        }
        var iterated = checkIteratedTypeOrElementType(IterationUse.Destructuring, t, undefinedType, null /*errorNode*/);
        if (iterated != null)
        {
            return includeUndefinedInIndexSignature(iterated);
        }
        return errorType;
    }

    internal Type includeUndefinedInIndexSignature(Type t)
    {
        if (t == null)
        {
            return null;
        }
        if (compilerOptions.NoUncheckedIndexedAccess == Tristate.TSTrue)
        {
            return getUnionType([t, missingType]);
        }
        return t;
    }

    internal Type getAssignedTypeOfSpreadExpression(Node node) =>
        getTypeOfDestructuredSpreadExpression(getAssignedType(node.Parent));

    internal Type getTypeOfDestructuredSpreadExpression(Type t)
    {
        var elementType = checkIteratedTypeOrElementType(IterationUse.Destructuring, t, undefinedType, null /*errorNode*/);
        if (elementType == null)
        {
            elementType = errorType;
        }
        return createArrayType(elementType);
    }

    internal Type getAssignedTypeOfPropertyAssignment(Node node) =>
        getTypeOfDestructuredProperty(getAssignedType(node.Parent), node.Name());

    internal Type getTypeOfDestructuredProperty(Type t, Node name)
    {
        var nameType = getLiteralTypeFromPropertyName(name);
        if (!isTypeUsableAsPropertyName(nameType))
        {
            return errorType;
        }
        var text = getPropertyNameFromType(nameType);
        var propType = getTypeOfPropertyOfType(t, text);
        if (propType != null)
        {
            return propType;
        }
        var indexInfo = getApplicableIndexInfoForName(t, text);
        if (indexInfo != null)
        {
            return includeUndefinedInIndexSignature(indexInfo.valueType);
        }
        return errorType;
    }

    internal Type getAssignedTypeOfShorthandPropertyAssignment(Node node) =>
        getTypeWithDefault(getAssignedTypeOfPropertyAssignment(node), node.AsShorthandPropertyAssignment().ObjectAssignmentInitializer);

    internal bool isDestructuringAssignmentTarget(Node parent) =>
        AstUtil.IsBinaryExpression(parent.Parent) && parent.Parent.AsBinaryExpression().Left == parent ||
            AstUtil.IsForOfStatement(parent.Parent) && parent.Parent.Initializer() == parent;

    internal Type getTypeWithDefault(Type t, Node defaultExpression)
    {
        if (defaultExpression != null)
        {
            return getUnionType([getNonUndefinedType(t), getTypeOfExpression(defaultExpression)]);
        }
        return t;
    }

    // Remove those constituent types of declaredType to which no constituent type of assignedType is assignable.
    // For example, when a variable of type number | string | boolean is assigned a value of type number | boolean,
    // we remove type string.
    internal Type getAssignmentReducedType(Type declaredType, Type assignedType)
    {
        if (declaredType == assignedType)
        {
            return declaredType;
        }
        if ((assignedType.flags & TypeFlags.Never) != 0)
        {
            return assignedType;
        }
        var key = new AssignmentReducedKey { id1 = declaredType.id, id2 = assignedType.id };
        var result = assignmentReducedTypes.GetValueOrDefault(key);
        if (result == null)
        {
            result = getAssignmentReducedTypeWorker(declaredType, assignedType);
            assignmentReducedTypes[key] = result;
        }
        return result;
    }

    internal Type getAssignmentReducedTypeWorker(Type declaredType, Type assignedType)
    {
        var filteredType = filterType(declaredType, t => typeMaybeAssignableTo(assignedType, t));
        // Ensure that we narrow to fresh types if the assignment is a fresh boolean literal type.
        var reducedType = filteredType;
        if ((assignedType.flags & TypeFlags.BooleanLiteral) != 0 && isFreshLiteralType(assignedType))
        {
            reducedType = mapType(filteredType, getFreshTypeOfLiteralType);
        }
        // Our crude heuristic produces an invalid result in some cases: see GH#26130.
        // For now, when that happens, we give up and don't narrow at all.  (This also
        // means we'll never narrow for erroneous assignments where the assigned type
        // is not assignable to the declared type.)
        if (isTypeAssignableTo(assignedType, reducedType))
        {
            return reducedType;
        }
        return declaredType;
    }

    internal bool typeMaybeAssignableTo(Type source, Type target)
    {
        if ((source.flags & TypeFlags.Union) == 0)
        {
            return isTypeAssignableTo(source, target);
        }
        // Quick exit when source union contains the target type
        if (containsType(source.Types(), target))
        {
            return true;
        }
        // Otherwise, check if any constituent type of the source union is assignable to the target type
        foreach (var t in source.Types() ?? [])
        {
            if (isTypeAssignableTo(t, target))
            {
                return true;
            }
        }
        return false;
    }

    internal Node getTypePredicateArgument(TypePredicate predicate, Node callExpression)
    {
        if (predicate.kind == TypePredicateKind.Identifier || predicate.kind == TypePredicateKind.AssertsIdentifier)
        {
            var arguments = callExpression.Arguments();
            if (predicate.parameterIndex >= 0 && (int)predicate.parameterIndex < len(arguments))
            {
                return arguments[predicate.parameterIndex];
            }
        }
        else
        {
            var invokedExpression = AstUtil.SkipParentheses(callExpression.Expression());
            if (AstUtil.IsAccessExpression(invokedExpression))
            {
                return AstUtil.SkipParentheses(invokedExpression.Expression());
            }
        }
        return null;
    }

    // C#-only helper for getFlowTypeInConstructor/getFlowTypeInStaticBlocks: the shared accessName construction.
    internal Node getFlowTypeInConstructor_accessName(Symbol symbol)
    {
        var name = symbol.Name();
        if (name.StartsWith(AstUtil.InternalSymbolNamePrefix + "#", StringComparison.Ordinal))
        {
            return factory.NewPrivateIdentifier(name.Substring(name.IndexOf('@') + 1));
        }
        return factory.NewIdentifier(name);
    }

    internal Type getFlowTypeInConstructor(Symbol symbol, Node constructor)
    {
        var accessName = getFlowTypeInConstructor_accessName(symbol);
        var reference = factory.NewPropertyAccessExpression(factory.NewKeywordExpression(Kind.ThisKeyword), null, accessName, NodeFlags.None);
        reference.Expression().Parent = reference;
        reference.Parent = constructor;
        reference.FlowNodeData().FlowNode = constructor.AsConstructorDeclaration().ReturnFlowNode;
        var flowType = getFlowTypeOfProperty(reference, symbol);
        if (noImplicitAny && (flowType == autoType || flowType == autoArrayType))
        {
            error(symbol.ValueDeclaration(), Diagnostics.Member_0_implicitly_has_an_1_type, symbolToString(symbol), TypeToString(flowType));
        }
        // We don't infer a type if assignments are only null or undefined.
        if (everyType(flowType, IsNullableType))
        {
            return null;
        }
        return convertAutoToAny(flowType);
    }

    internal Type getFlowTypeInStaticBlocks(Symbol symbol, Node[] staticBlocks)
    {
        var accessName = getFlowTypeInConstructor_accessName(symbol);
        foreach (var staticBlock in staticBlocks ?? [])
        {
            var reference = factory.NewPropertyAccessExpression(factory.NewKeywordExpression(Kind.ThisKeyword), null, accessName, NodeFlags.None);
            reference.Expression().Parent = reference;
            reference.Parent = staticBlock;
            reference.FlowNodeData().FlowNode = staticBlock.AsClassStaticBlockDeclaration().ReturnFlowNode;
            var flowType = getFlowTypeOfProperty(reference, symbol);
            if (noImplicitAny && (flowType == autoType || flowType == autoArrayType))
            {
                error(symbol.ValueDeclaration(), Diagnostics.Member_0_implicitly_has_an_1_type, symbolToString(symbol), TypeToString(flowType));
            }
            // We don't infer a type if assignments are only null or undefined.
            if (everyType(flowType, IsNullableType))
            {
                continue;
            }
            return convertAutoToAny(flowType);
        }
        return null;
    }

    internal bool isReachableFlowNode(FlowNode flow)
    {
        var f = getFlowState();
        var result = isReachableFlowNodeWorker(f, flow, false /*noCacheCheck*/);
        putFlowState(f);
        lastFlowNode = flow;
        lastFlowNodeReachable = result;
        return result;
    }

    internal bool isReachableFlowNodeWorker(FlowState f, FlowNode flow, bool noCacheCheck)
    {
        while (true)
        {
            if (flow == lastFlowNode)
            {
                return lastFlowNodeReachable;
            }
            var flags = flow.Flags;
            if ((flags & FlowFlags.Shared) != 0)
            {
                if (!noCacheCheck && len(f.reduceLabels) == 0)
                {
                    if (flowNodeReachable.TryGetValue(flow, out var cachedReachable))
                    {
                        return cachedReachable;
                    }
                    var reachable = isReachableFlowNodeWorker(f, flow, true /*noCacheCheck*/);
                    flowNodeReachable[flow] = reachable;
                    return reachable;
                }
                noCacheCheck = false;
            }
            if ((flags & (FlowFlags.Assignment | FlowFlags.Condition | FlowFlags.ArrayMutation)) != 0)
            {
                flow = flow.Antecedent;
            }
            else if ((flags & FlowFlags.Call) != 0)
            {
                var signature = getEffectsSignature(flow.Node);
                if (signature != null)
                {
                    var predicate = getTypePredicateOfSignature(signature);
                    if (predicate != null && predicate.kind == TypePredicateKind.AssertsIdentifier && predicate.t == null)
                    {
                        var arguments = flow.Node.Arguments();
                        if (predicate.parameterIndex >= 0 && (int)predicate.parameterIndex < len(arguments) && isFalseExpression(arguments[predicate.parameterIndex]))
                        {
                            return false;
                        }
                    }
                    if ((getReturnTypeOfSignature(signature).flags & TypeFlags.Never) != 0)
                    {
                        return false;
                    }
                }
                flow = flow.Antecedent;
            }
            else if ((flags & FlowFlags.BranchLabel) != 0)
            {
                // A branching point is reachable if any branch is reachable.
                for (var list = getBranchLabelAntecedents(flow, f.reduceLabels?.ToArray()); list != null; list = list.Next)
                {
                    if (isReachableFlowNodeWorker(f, list.Flow, false /*noCacheCheck*/))
                    {
                        return true;
                    }
                }
                return false;
            }
            else if ((flags & FlowFlags.LoopLabel) != 0)
            {
                if (flow.Antecedents == null)
                {
                    return false;
                }
                // A loop is reachable if the control flow path that leads to the top is reachable.
                flow = flow.Antecedents.Flow;
            }
            else if ((flags & FlowFlags.SwitchClause) != 0)
            {
                // The control flow path representing an unmatched value in a switch statement with
                // no default clause is unreachable if the switch statement is exhaustive.
                var data = flow.Node.AsFlowSwitchClauseData();
                if (data.ClauseStart == data.ClauseEnd && isExhaustiveSwitchStatement(data.SwitchStatement))
                {
                    return false;
                }
                flow = flow.Antecedent;
            }
            else if ((flags & FlowFlags.ReduceLabel) != 0)
            {
                // Cache is unreliable once we start adjusting labels
                lastFlowNode = null;
                (f.reduceLabels ??= new()).Add(flow.Node.AsFlowReduceLabelData());
                var result = isReachableFlowNodeWorker(f, flow.Antecedent, false /*noCacheCheck*/);
                f.reduceLabels.RemoveAt(f.reduceLabels.Count - 1);
                return result;
            }
            else
            {
                return (flags & FlowFlags.Unreachable) == 0;
            }
        }
    }

    internal bool isFalseExpression(Node expr)
    {
        var node = AstUtil.SkipParentheses(expr);
        if (node.Kind == Kind.FalseKeyword)
        {
            return true;
        }
        if (AstUtil.IsBinaryExpression(node))
        {
            var binary = node.AsBinaryExpression();
            return binary.OperatorToken.Kind == Kind.AmpersandAmpersandToken && (isFalseExpression(binary.Left) || isFalseExpression(binary.Right)) ||
                binary.OperatorToken.Kind == Kind.BarBarToken && isFalseExpression(binary.Left) && isFalseExpression(binary.Right);
        }
        return false;
    }

    // Return true if the given flow node is preceded by a 'super(...)' call in every possible code path
    // leading to the node.
    internal bool isPostSuperFlowNode(FlowNode flow, bool noCacheCheck)
    {
        var f = getFlowState();
        var result = isPostSuperFlowNodeWorker(f, flow, noCacheCheck);
        putFlowState(f);
        return result;
    }

    internal bool isPostSuperFlowNodeWorker(FlowState f, FlowNode flow, bool noCacheCheck)
    {
        while (true)
        {
            var flags = flow.Flags;
            if ((flags & FlowFlags.Shared) != 0)
            {
                if (!noCacheCheck)
                {
                    if (flowNodePostSuper.TryGetValue(flow, out var cachedPostSuper))
                    {
                        return cachedPostSuper;
                    }
                    var postSuper = isPostSuperFlowNodeWorker(f, flow, true /*noCacheCheck*/);
                    flowNodePostSuper[flow] = postSuper;
                    return postSuper;
                }
                noCacheCheck = false;
            }
            if ((flags & (FlowFlags.Assignment | FlowFlags.Condition | FlowFlags.ArrayMutation | FlowFlags.SwitchClause)) != 0)
            {
                flow = flow.Antecedent;
            }
            else if ((flags & FlowFlags.Call) != 0)
            {
                if (flow.Node.Expression().Kind == Kind.SuperKeyword)
                {
                    return true;
                }
                flow = flow.Antecedent;
            }
            else if ((flags & FlowFlags.BranchLabel) != 0)
            {
                for (var list = getBranchLabelAntecedents(flow, f.reduceLabels?.ToArray()); list != null; list = list.Next)
                {
                    if (!isPostSuperFlowNodeWorker(f, list.Flow, false /*noCacheCheck*/))
                    {
                        return false;
                    }
                }
                return true;
            }
            else if ((flags & FlowFlags.LoopLabel) != 0)
            {
                // A loop is post-super if the control flow path that leads to the top is post-super.
                flow = flow.Antecedents.Flow;
            }
            else if ((flags & FlowFlags.ReduceLabel) != 0)
            {
                (f.reduceLabels ??= new()).Add(flow.Node.AsFlowReduceLabelData());
                var result = isPostSuperFlowNodeWorker(f, flow.Antecedent, false /*noCacheCheck*/);
                f.reduceLabels.RemoveAt(f.reduceLabels.Count - 1);
                return result;
            }
            else
            {
                // Unreachable nodes are considered post-super to silence errors
                return (flags & FlowFlags.Unreachable) != 0;
            }
        }
    }

    // Check if a parameter, catch variable, or mutable local variable is definitely assigned anywhere
    internal bool isSymbolAssignedDefinitely(Symbol symbol)
    {
        ensureAssignmentsMarked(symbol);
        return markedAssignmentSymbolLinks.Get(symbol).hasDefiniteAssignment;
    }

    // Check if a parameter, catch variable, or mutable local variable is assigned anywhere
    internal bool isSymbolAssigned(Symbol symbol)
    {
        ensureAssignmentsMarked(symbol);
        return markedAssignmentSymbolLinks.Get(symbol).lastAssignmentPos != 0;
    }

    // Return true if there are no assignments to the given symbol or if the given location
    // is past the last assignment to the symbol.
    internal bool isPastLastAssignment(Symbol symbol, Node location)
    {
        ensureAssignmentsMarked(symbol);
        var lastAssignmentPos = markedAssignmentSymbolLinks.Get(symbol).lastAssignmentPos;
        return lastAssignmentPos == 0 || location != null && lastAssignmentPos < location.Pos();
    }

    internal void ensureAssignmentsMarked(Symbol symbol)
    {
        var parent = AstUtil.FindAncestor(symbol.ValueDeclaration(), AstUtil.IsFunctionOrSourceFile);
        if (parent == null)
        {
            return;
        }
        ref var links = ref nodeLinks.Get(parent);
        if ((links.flags & NodeCheckFlags.AssignmentsMarked) == 0)
        {
            links.flags |= NodeCheckFlags.AssignmentsMarked;
            if (!hasParentWithAssignmentsMarked(parent))
            {
                markNodeAssignments(parent);
            }
        }
    }

    internal bool hasParentWithAssignmentsMarked(Node node) =>
        AstUtil.FindAncestor(node.Parent, node => AstUtil.IsFunctionOrSourceFile(node) && (nodeLinks.Get(node).flags & NodeCheckFlags.AssignmentsMarked) != 0) != null;

    // For all assignments within the given root node, record the last assignment source position for all
    // referenced parameters and mutable local variables. When assignments occur in nested functions  or
    // references occur in export specifiers, record math.MaxInt32 as the assignment position. When
    // assignments occur in compound statements, record the ending source position of the compound statement
    // as the assignment position (this is more conservative than full control flow analysis, but requires
    // only a single walk over the AST).
    internal bool markNodeAssignmentsWorker(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            {
                var assignmentKind = getAssignmentTargetKind(node);
                if (assignmentKind != AssignmentKind.None)
                {
                    var symbol = getResolvedSymbol(node);
                    if (isParameterOrMutableLocalVariable(symbol))
                    {
                        ref var links = ref markedAssignmentSymbolLinks.Get(symbol);
                        var pos = links.lastAssignmentPos;
                        if (pos == 0 || pos != int.MaxValue)
                        {
                            var referencingFunction = AstUtil.FindAncestor(node, AstUtil.IsFunctionOrSourceFile);
                            var declaringFunction = AstUtil.FindAncestor(symbol.ValueDeclaration(), AstUtil.IsFunctionOrSourceFile);
                            if (referencingFunction == declaringFunction)
                            {
                                links.lastAssignmentPos = extendAssignmentPosition(node, symbol.ValueDeclaration());
                            }
                            else
                            {
                                links.lastAssignmentPos = int.MaxValue;
                            }
                        }
                        if (assignmentKind == AssignmentKind.Definite)
                        {
                            links.hasDefiniteAssignment = true;
                        }
                    }
                }
                return false;
            }
            case Kind.ExportSpecifier:
            {
                var exportDeclaration = node.AsExportSpecifier().Parent.Parent.AsExportDeclaration();
                var name = node.PropertyNameOrName();
                if (!node.IsTypeOnly() && !exportDeclaration.IsTypeOnly && exportDeclaration.ModuleSpecifier == null && !AstUtil.IsStringLiteral(name))
                {
                    var symbol = resolveEntityName(name, SymbolFlags.Value, true /*ignoreErrors*/, true /*dontResolveAlias*/, null);
                    if (symbol != null && isParameterOrMutableLocalVariable(symbol))
                    {
                        ref var links = ref markedAssignmentSymbolLinks.Get(symbol);
                        links.lastAssignmentPos = int.MaxValue;
                    }
                }
                return false;
            }
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.EnumDeclaration:
                return false;
        }
        if (AstUtil.IsTypeNode(node))
        {
            return false;
        }
        return node.ForEachChild(markNodeAssignments);
    }

    // Extend the position of the given assignment target node to the end of any intervening variable statement,
    // expression statement, compound statement, or class declaration occurring between the node and the given
    // declaration node.
    internal int extendAssignmentPosition(Node node, Node declaration)
    {
        var pos = node.Pos();
        while (node != null && node.Pos() > declaration.Pos())
        {
            switch (node.Kind)
            {
                case Kind.VariableStatement:
                case Kind.ExpressionStatement:
                case Kind.IfStatement:
                case Kind.DoStatement:
                case Kind.WhileStatement:
                case Kind.ForStatement:
                case Kind.ForInStatement:
                case Kind.ForOfStatement:
                case Kind.WithStatement:
                case Kind.SwitchStatement:
                case Kind.TryStatement:
                case Kind.ClassDeclaration:
                    pos = node.End();
                    break;
            }
            node = node.Parent;
        }
        return pos;
    }
}

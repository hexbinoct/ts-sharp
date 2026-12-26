// Ported from TypeScript v7.1.2: tsc/internal/binder/binder.go (lines 1562-2818: containers, control flow, helpers)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Binding.BinderUtil;
using static TsSharp.Scanning.ScannerUtil;

namespace TsSharp.Binding;

public sealed partial class Binder
{
    // All container nodes are kept on a linked list in declaration order. This list is used by
    // the getLocalNameOfContainer function in the type checker to validate that the local name
    // used for a container is unique.
    internal void bindContainer(Node node, ContainerFlags containerFlags)
    {
        // Before we recurse into a node's children, we first save the existing parent, container
        // and block-container.  Then after we pop out of processing the children, we restore
        // these saved values.
        var saveContainer = container;
        var saveThisContainer = thisContainer;
        var savedBlockScopeContainer = blockScopeContainer;
        // Depending on what kind of node this is, we may have to adjust the current container
        // and block-container.   If the current node is a container, then it is automatically
        // considered the current block-container as well.  Also, for containers that we know
        // may contain locals, we eagerly initialize the .locals field. We do this because
        // it's highly likely that the .locals will be needed to place some child in (for example,
        // a parameter, or variable declaration).
        //
        // However, we do not proactively create the .locals for block-containers because it's
        // totally normal and common for block-containers to never actually have a block-scoped
        // variable in them.  We don't want to end up allocating an object for every 'block' we
        // run into when most of them won't be necessary.
        //
        // Finally, if this is a block-container, then we clear out any existing .locals object
        // it may contain within it.  This happens in incremental scenarios.  Because we can be
        // reusing a node from a previous compilation, that node may have had 'locals' created
        // for it.  We must clear this so we don't accidentally move any stale data forward from
        // a previous compilation.
        if ((containerFlags & ContainerFlags.IsContainer) != 0)
        {
            container = node;
            blockScopeContainer = node;
            if ((containerFlags & ContainerFlags.HasLocals) != 0)
            {
                // localsContainer := node
                // localsContainer.LocalsContainerData().locals = make(SymbolTable)
                addToContainerChain(node);
            }
        }
        else if ((containerFlags & ContainerFlags.IsBlockScopedContainer) != 0)
        {
            blockScopeContainer = node;
            addToContainerChain(node);
        }
        if ((containerFlags & ContainerFlags.IsThisContainer) != 0)
        {
            thisContainer = node;
        }
        if ((containerFlags & ContainerFlags.IsControlFlowContainer) != 0)
        {
            var saveCurrentFlow = currentFlow;
            var saveBreakTarget = currentBreakTarget;
            var saveContinueTarget = currentContinueTarget;
            var saveReturnTarget = currentReturnTarget;
            var saveExceptionTarget = currentExceptionTarget;
            var saveActiveLabelList = activeLabelList;
            var saveHasExplicitReturn = hasExplicitReturn;
            var saveSeenThisKeyword = seenThisKeyword;
            var isImmediatelyInvoked = ((containerFlags & ContainerFlags.IsFunctionExpression) != 0 &&
                !HasSyntacticModifier(node, ModifierFlags.Async) &&
                !isGeneratorFunctionExpression(node) &&
                GetImmediatelyInvokedFunctionExpression(node) != null) || node.Kind == Kind.ClassStaticBlockDeclaration;
            // A non-async, non-generator IIFE is considered part of the containing control flow. Return statements behave
            // similarly to break statements that exit to a label just past the statement body.
            if (!isImmediatelyInvoked)
            {
                var flowStart = newFlowNode(FlowFlags.Start);
                currentFlow = flowStart;
                if ((containerFlags & (ContainerFlags.IsFunctionExpression | ContainerFlags.IsObjectLiteralOrClassExpressionMethodOrAccessor)) != 0)
                {
                    flowStart.Node = node;
                }
            }
            // We create a return control flow graph for IIFEs and constructors. For constructors
            // we use the return control flow graph in strict property initialization checks.
            if (isImmediatelyInvoked || node.Kind == Kind.Constructor)
            {
                currentReturnTarget = newFlowNode(FlowFlags.BranchLabel);
            }
            else
            {
                currentReturnTarget = null;
            }
            currentExceptionTarget = null;
            currentBreakTarget = null;
            currentContinueTarget = null;
            activeLabelList = null;
            hasExplicitReturn = false;
            seenThisKeyword = false;
            bindChildren(node);
            // Reset flags (for incremental scenarios)
            node.Flags &= ~(NodeFlags.ReachabilityAndEmitFlags | NodeFlags.ContainsThis);
            if ((currentFlow.Flags & FlowFlags.Unreachable) == 0 && (containerFlags & ContainerFlags.IsFunctionLike) != 0)
            {
                var bodyData = node.BodyData();
                if (bodyData != null && NodeIsPresent(bodyData.Body))
                {
                    node.Flags |= NodeFlags.HasImplicitReturn;
                    if (hasExplicitReturn)
                    {
                        node.Flags |= NodeFlags.HasExplicitReturn;
                    }
                    bodyData.EndFlowNode = currentFlow;
                }
            }
            if (seenThisKeyword)
            {
                node.Flags |= NodeFlags.ContainsThis;
            }
            if (node.Kind == Kind.SourceFile)
            {
                node.Flags |= emitFlags;
            }
            if (currentReturnTarget != null)
            {
                addAntecedent(currentReturnTarget, currentFlow);
                currentFlow = finishFlowLabel(currentReturnTarget);
                if (node.Kind == Kind.Constructor || node.Kind == Kind.ClassStaticBlockDeclaration)
                {
                    setReturnFlowNode(node, currentFlow);
                }
            }
            if (!isImmediatelyInvoked)
            {
                currentFlow = saveCurrentFlow;
            }
            currentBreakTarget = saveBreakTarget;
            currentContinueTarget = saveContinueTarget;
            currentReturnTarget = saveReturnTarget;
            currentExceptionTarget = saveExceptionTarget;
            activeLabelList = saveActiveLabelList;
            hasExplicitReturn = saveHasExplicitReturn;
            if ((containerFlags & ContainerFlags.PropagatesThisKeyword) != 0)
            {
                seenThisKeyword = saveSeenThisKeyword || seenThisKeyword;
            }
            else
            {
                seenThisKeyword = saveSeenThisKeyword;
            }
        }
        else if ((containerFlags & ContainerFlags.IsInterface) != 0)
        {
            var saveSeenThisKeyword = seenThisKeyword;
            seenThisKeyword = false;
            bindChildren(node);
            // ContainsThis cannot overlap with HasExtendedUnicodeEscape on Identifier
            if (seenThisKeyword)
            {
                node.Flags |= NodeFlags.ContainsThis;
            }
            else
            {
                node.Flags &= ~NodeFlags.ContainsThis;
            }
            seenThisKeyword = saveSeenThisKeyword;
        }
        else
        {
            bindChildren(node);
        }
        if (IsSourceFile(node) && IsInJSFile(node))
        {
            // Binding of top-level JSTypeAliasDeclaration nodes is deferred to ensure CommonJS module
            // indicators, if any, are processed first.
            foreach (var statement in node.Statements())
            {
                if (IsJSTypeAliasDeclaration(statement))
                {
                    bindBlockScopedDeclaration(statement, SymbolFlags.TypeAlias, SymbolFlags.TypeAliasExcludes);
                }
            }
            Debug.Assert(seenCommonJSModuleIndicator == (file.CommonJSModuleIndicator != null), "binder missed a CommonJS module indicator");
            if (seenCommonJSModuleIndicator)
            {
                declareCommonJSVariable("module");
                declareCommonJSVariable("exports");
            }
        }
        if (IsSourceFile(node) && isExternalOrCommonJSModule() || IsAmbientModule(node))
        {
            bindCommonJSTypeExports(node.Symbol());
        }
        container = saveContainer;
        thisContainer = saveThisContainer;
        blockScopeContainer = savedBlockScopeContainer;
    }

    internal void declareCommonJSVariable(string name)
    {
        var locals = GetLocals(file.AsNode());
        if (locals.Get(name) == null)
        {
            var symbol = newSymbol(SymbolFlags.FunctionScopedVariable | SymbolFlags.ModuleExports, name);
            symbol.SetDeclarations(newSingleDeclaration(file.AsNode()));
            symbol.SetValueDeclaration(symbol.Declarations()[0]);
            if (name == "module")
            {
                var exportsProperty = newSymbol(SymbolFlags.ModuleExports | SymbolFlags.Property, "exports");
                exportsProperty.SetDeclarations(symbol.Declarations());
                exportsProperty.SetValueDeclaration(symbol.ValueDeclaration());
                exportsProperty.SetParent(symbol);
                symbol.SetMembers(NewSymbolTableWithCapacity(1), symbolExtraArena);
                symbol.Members().Set("exports", exportsProperty);
            }
            locals.Set(name, symbol);
        }
    }

    internal void bindChildren(Node node)
    {
        var saveInAssignmentPattern = inAssignmentPattern;
        // Most nodes aren't valid in an assignment pattern, so we clear the value here
        // and set it before we descend into nodes that could actually be part of an assignment pattern.
        inAssignmentPattern = false;

        if (currentFlow == unreachableFlow)
        {
            var flowNodeData = node.FlowNodeData();
            if (flowNodeData != null)
            {
                flowNodeData.FlowNode = null;
            }
            if (IsPotentiallyExecutableNode(node))
            {
                node.Flags |= NodeFlags.Unreachable;
            }
            bindEachChild(node);
            inAssignmentPattern = saveInAssignmentPattern;
            return;
        }

        if (Kind.FirstStatement <= node.Kind && node.Kind <= Kind.LastStatement)
        {
            var flowNodeData = node.FlowNodeData();
            if (flowNodeData != null)
            {
                flowNodeData.FlowNode = currentFlow;
            }
        }

        switch (node.Kind)
        {
            case Kind.WhileStatement:
                bindWhileStatement(node);
                break;
            case Kind.DoStatement:
                bindDoStatement(node);
                break;
            case Kind.ForStatement:
                bindForStatement(node);
                break;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                bindForInOrForOfStatement(node);
                break;
            case Kind.IfStatement:
                bindIfStatement(node);
                break;
            case Kind.ReturnStatement:
                bindReturnStatement(node);
                break;
            case Kind.ThrowStatement:
                bindThrowStatement(node);
                break;
            case Kind.BreakStatement:
                bindBreakStatement(node);
                break;
            case Kind.ContinueStatement:
                bindContinueStatement(node);
                break;
            case Kind.TryStatement:
                bindTryStatement(node);
                break;
            case Kind.SwitchStatement:
                bindSwitchStatement(node);
                break;
            case Kind.CaseBlock:
                bindCaseBlock(node);
                break;
            case Kind.CaseClause:
            case Kind.DefaultClause:
                bindCaseOrDefaultClause(node);
                break;
            case Kind.ExpressionStatement:
                bindExpressionStatement(node);
                break;
            case Kind.LabeledStatement:
                bindLabeledStatement(node);
                break;
            case Kind.PrefixUnaryExpression:
                bindPrefixUnaryExpressionFlow(node);
                break;
            case Kind.PostfixUnaryExpression:
                bindPostfixUnaryExpressionFlow(node);
                break;
            case Kind.BinaryExpression:
                if (IsDestructuringAssignment(node))
                {
                    // Carry over whether we are in an assignment pattern to
                    // binary expressions that could actually be an initializer
                    inAssignmentPattern = saveInAssignmentPattern;
                    bindDestructuringAssignmentFlow(node);
                    return;
                }
                bindBinaryExpressionFlow(node);
                break;
            case Kind.DeleteExpression:
                bindDeleteExpressionFlow(node);
                break;
            case Kind.ConditionalExpression:
                bindConditionalExpressionFlow(node);
                break;
            case Kind.VariableDeclaration:
                bindVariableDeclarationFlow(node);
                break;
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                bindAccessExpressionFlow(node);
                break;
            case Kind.CallExpression:
                bindCallExpressionFlow(node);
                break;
            case Kind.NonNullExpression:
                bindNonNullExpressionFlow(node);
                break;
            case Kind.SourceFile:
                var sourceFile = node.AsSourceFile();
                bindEachStatementFunctionsFirst(sourceFile.Statements);
                bind(sourceFile.EndOfFileToken);
                break;
            case Kind.Block:
            case Kind.ModuleBlock:
                bindEachStatementFunctionsFirst(node.StatementList());
                break;
            case Kind.BindingElement:
                bindBindingElementFlow(node);
                break;
            case Kind.Parameter:
                bindParameterFlow(node);
                break;
            case Kind.ObjectLiteralExpression:
            case Kind.ArrayLiteralExpression:
            case Kind.PropertyAssignment:
            case Kind.SpreadElement:
                inAssignmentPattern = saveInAssignmentPattern;
                bindEachChild(node);
                break;
            default:
                bindEachChild(node);
                break;
        }
        inAssignmentPattern = saveInAssignmentPattern;
    }

    internal void bindEachChild(Node node)
    {
        node.ForEachChild(bindFunc);
    }

    internal void bindEach(Node[] nodes)
    {
        if (nodes == null)
        {
            return;
        }
        foreach (var node in nodes)
        {
            bind(node);
        }
    }

    internal void bindNodeList(NodeList nodeList)
    {
        if (nodeList != null)
        {
            bindEach(nodeList.Nodes);
        }
    }

    internal void bindModifiers(ModifierList modifiers)
    {
        if (modifiers != null)
        {
            bindEach(modifiers.Nodes);
        }
    }

    internal void bindEachStatementFunctionsFirst(NodeList statements)
    {
        foreach (var node in statements.Nodes)
        {
            if (node.Kind == Kind.FunctionDeclaration)
            {
                bind(node);
            }
        }
        foreach (var node in statements.Nodes)
        {
            if (node.Kind != Kind.FunctionDeclaration)
            {
                bind(node);
            }
        }
    }

    internal FlowNode setContinueTarget(Node node, FlowNode target)
    {
        var label = activeLabelList;
        while (label != null && node.Parent.Kind == Kind.LabeledStatement)
        {
            label.continueTarget = target;
            label = label.next;
            node = node.Parent;
        }
        return target;
    }

    internal void doWithConditionalBranches(Func<Binder, Node, bool> action, Node value, FlowNode trueTarget, FlowNode falseTarget)
    {
        var savedTrueTarget = currentTrueTarget;
        var savedFalseTarget = currentFalseTarget;
        currentTrueTarget = trueTarget;
        currentFalseTarget = falseTarget;
        action(this, value);
        currentTrueTarget = savedTrueTarget;
        currentFalseTarget = savedFalseTarget;
    }

    // Go: the method values (*Binder).bind and (*Binder).bindOptionalChainRest.
    private static readonly Func<Binder, Node, bool> s_bind = static (b, n) => b.bind(n);
    private static readonly Func<Binder, Node, bool> s_bindOptionalChainRest = static (b, n) => b.bindOptionalChainRest(n);

    internal void bindCondition(Node node, FlowNode trueTarget, FlowNode falseTarget)
    {
        doWithConditionalBranches(s_bind, node, trueTarget, falseTarget);
        if (node == null || !isLogicalAssignmentExpression(node) && !IsLogicalExpression(node) && !(IsOptionalChain(node) && IsOutermostOptionalChain(node)))
        {
            addAntecedent(trueTarget, createFlowCondition(FlowFlags.TrueCondition, currentFlow, node));
            addAntecedent(falseTarget, createFlowCondition(FlowFlags.FalseCondition, currentFlow, node));
        }
    }

    internal void bindIterativeStatement(Node node, FlowNode breakTarget, FlowNode continueTarget)
    {
        var saveBreakTarget = currentBreakTarget;
        var saveContinueTarget = currentContinueTarget;
        currentBreakTarget = breakTarget;
        currentContinueTarget = continueTarget;
        bind(node);
        currentBreakTarget = saveBreakTarget;
        currentContinueTarget = saveContinueTarget;
    }

    internal void bindAssignmentTargetFlow(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ArrayLiteralExpression:
                foreach (var e in node.Elements())
                {
                    if (e.Kind == Kind.SpreadElement)
                    {
                        bindAssignmentTargetFlow(e.Expression());
                    }
                    else
                    {
                        bindDestructuringTargetFlow(e);
                    }
                }
                break;
            case Kind.ObjectLiteralExpression:
                foreach (var p in node.Properties())
                {
                    switch (p.Kind)
                    {
                        case Kind.PropertyAssignment:
                            bindDestructuringTargetFlow(p.Initializer());
                            break;
                        case Kind.ShorthandPropertyAssignment:
                            bindAssignmentTargetFlow(p.AsShorthandPropertyAssignment().Name());
                            break;
                        case Kind.SpreadAssignment:
                            bindAssignmentTargetFlow(p.Expression());
                            break;
                    }
                }
                break;
            default:
                if (isNarrowableReference(node))
                {
                    currentFlow = createFlowMutation(FlowFlags.Assignment, currentFlow, node);
                }
                break;
        }
    }

    internal void bindDestructuringTargetFlow(Node node)
    {
        if (IsBinaryExpression(node) && node.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken)
        {
            bindAssignmentTargetFlow(node.AsBinaryExpression().Left);
        }
        else
        {
            bindAssignmentTargetFlow(node);
        }
    }

    internal void bindWhileStatement(Node node)
    {
        var stmt = node.AsWhileStatement();
        var preWhileLabel = setContinueTarget(node, createLoopLabel());
        var preBodyLabel = createBranchLabel();
        var postWhileLabel = createBranchLabel();
        addAntecedent(preWhileLabel, currentFlow);
        currentFlow = preWhileLabel;
        bindCondition(stmt.Expression, preBodyLabel, postWhileLabel);
        currentFlow = finishFlowLabel(preBodyLabel);
        bindIterativeStatement(stmt.Statement, postWhileLabel, preWhileLabel);
        addAntecedent(preWhileLabel, currentFlow);
        currentFlow = finishFlowLabel(postWhileLabel);
    }

    internal void bindDoStatement(Node node)
    {
        var stmt = node.AsDoStatement();
        var preDoLabel = createLoopLabel();
        var preConditionLabel = setContinueTarget(node, createBranchLabel());
        var postDoLabel = createBranchLabel();
        addAntecedent(preDoLabel, currentFlow);
        currentFlow = preDoLabel;
        bindIterativeStatement(stmt.Statement, postDoLabel, preConditionLabel);
        addAntecedent(preConditionLabel, currentFlow);
        currentFlow = finishFlowLabel(preConditionLabel);
        bindCondition(stmt.Expression, preDoLabel, postDoLabel);
        currentFlow = finishFlowLabel(postDoLabel);
    }

    internal void bindForStatement(Node node)
    {
        var stmt = node.AsForStatement();
        bind(stmt.Initializer);
        if (currentFlow == unreachableFlow)
        {
            // Unlike while/do, the for-loop initializer is bound inside this function before the loop's
            // flow graph is constructed. If it makes flow unreachable (e.g. a throwing IIFE), addAntecedent
            // will filter out the unreachable entry to preLoopLabel, leaving only the back-edge from the
            // incrementor. This creates a cycle with no exit that crashes isReachableFlowNodeWorker.
            // Bail out early and just bind the remaining children with unreachable flow.
            bind(stmt.Condition);
            bind(stmt.Statement);
            bind(stmt.Incrementor);
            return;
        }
        var preLoopLabel = setContinueTarget(node, createLoopLabel());
        var preBodyLabel = createBranchLabel();
        var preIncrementorLabel = createBranchLabel();
        var postLoopLabel = createBranchLabel();
        addAntecedent(preLoopLabel, currentFlow);
        currentFlow = preLoopLabel;
        bindCondition(stmt.Condition, preBodyLabel, postLoopLabel);
        currentFlow = finishFlowLabel(preBodyLabel);
        bindIterativeStatement(stmt.Statement, postLoopLabel, preIncrementorLabel);
        addAntecedent(preIncrementorLabel, currentFlow);
        currentFlow = finishFlowLabel(preIncrementorLabel);
        bind(stmt.Incrementor);
        addAntecedent(preLoopLabel, currentFlow);
        currentFlow = finishFlowLabel(postLoopLabel);
    }

    internal void bindForInOrForOfStatement(Node node)
    {
        var stmt = node.AsForInOrOfStatement();
        bind(stmt.Expression);
        if (currentFlow == unreachableFlow)
        {
            // Like the for-loop initializer, the for-in/for-of expression is bound before the loop's
            // flow graph is constructed. If it makes flow unreachable (e.g. a throwing IIFE), addAntecedent
            // will filter out the unreachable entry to preLoopLabel, leaving only the back-edge from the
            // loop body. This creates a cycle with no exit that crashes isReachableFlowNodeWorker.
            // Bail out early and just bind the remaining children with unreachable flow.
            bind(stmt.Initializer);
            bind(stmt.Statement);
            return;
        }
        var preLoopLabel = setContinueTarget(node, createLoopLabel());
        var postLoopLabel = createBranchLabel();
        addAntecedent(preLoopLabel, currentFlow);
        currentFlow = preLoopLabel;
        if (node.Kind == Kind.ForOfStatement)
        {
            bind(stmt.AwaitModifier);
        }
        addAntecedent(postLoopLabel, currentFlow);
        bind(stmt.Initializer);
        if (stmt.Initializer.Kind != Kind.VariableDeclarationList)
        {
            bindAssignmentTargetFlow(stmt.Initializer);
        }
        bindIterativeStatement(stmt.Statement, postLoopLabel, preLoopLabel);
        addAntecedent(preLoopLabel, currentFlow);
        currentFlow = finishFlowLabel(postLoopLabel);
    }

    internal void bindIfStatement(Node node)
    {
        var stmt = node.AsIfStatement();
        var thenLabel = createBranchLabel();
        var elseLabel = createBranchLabel();
        var postIfLabel = createBranchLabel();
        bindCondition(stmt.Expression, thenLabel, elseLabel);
        currentFlow = finishFlowLabel(thenLabel);
        bind(stmt.ThenStatement);
        addAntecedent(postIfLabel, currentFlow);
        currentFlow = finishFlowLabel(elseLabel);
        bind(stmt.ElseStatement);
        addAntecedent(postIfLabel, currentFlow);
        currentFlow = finishFlowLabel(postIfLabel);
    }

    internal void bindReturnStatement(Node node)
    {
        bind(node.Expression());
        if (currentReturnTarget != null)
        {
            addAntecedent(currentReturnTarget, currentFlow);
        }
        currentFlow = unreachableFlow;
        hasExplicitReturn = true;
        hasFlowEffects = true;
    }

    internal void bindThrowStatement(Node node)
    {
        bind(node.Expression());
        currentFlow = unreachableFlow;
        hasFlowEffects = true;
    }

    private static readonly Func<ActiveLabel, FlowNode> s_breakTarget = static l => l.BreakTarget();
    private static readonly Func<ActiveLabel, FlowNode> s_continueTarget = static l => l.ContinueTarget();

    internal void bindBreakStatement(Node node)
    {
        bindBreakOrContinueStatement(node.Label(), currentBreakTarget, s_breakTarget);
    }

    internal void bindContinueStatement(Node node)
    {
        bindBreakOrContinueStatement(node.Label(), currentContinueTarget, s_continueTarget);
    }

    internal void bindBreakOrContinueStatement(Node label, FlowNode currentTarget, Func<ActiveLabel, FlowNode> getTarget)
    {
        bind(label);
        if (label != null)
        {
            var activeLabel = findActiveLabel(label.Text());
            if (activeLabel != null)
            {
                activeLabel.referenced = true;
                bindBreakOrContinueFlow(getTarget(activeLabel));
            }
        }
        else
        {
            bindBreakOrContinueFlow(currentTarget);
        }
    }

    internal ActiveLabel findActiveLabel(string name)
    {
        for (var label = activeLabelList; label != null; label = label.next)
        {
            if (label.name == name)
            {
                return label;
            }
        }
        return null;
    }

    internal void bindBreakOrContinueFlow(FlowNode flowLabel)
    {
        if (flowLabel != null)
        {
            addAntecedent(flowLabel, currentFlow);
            currentFlow = unreachableFlow;
            hasFlowEffects = true;
        }
    }

    internal void bindTryStatement(Node node)
    {
        // We conservatively assume that *any* code in the try block can cause an exception, but we only need
        // to track code that causes mutations (because only mutations widen the possible control flow type of
        // a variable). The exceptionLabel is the target label for control flows that result from exceptions.
        // We add all mutation flow nodes as antecedents of this label such that we can analyze them as possible
        // antecedents of the start of catch or finally blocks. Furthermore, we add the current control flow to
        // represent exceptions that occur before any mutations.
        var stmt = node.AsTryStatement();
        var saveReturnTarget = currentReturnTarget;
        var saveExceptionTarget = currentExceptionTarget;
        var normalExitLabel = createBranchLabel();
        var returnLabel = createBranchLabel();
        var exceptionLabel = createBranchLabel();
        if (stmt.FinallyBlock != null)
        {
            currentReturnTarget = returnLabel;
        }
        addAntecedent(exceptionLabel, currentFlow);
        currentExceptionTarget = exceptionLabel;
        bind(stmt.TryBlock);
        addAntecedent(normalExitLabel, currentFlow);
        if (stmt.CatchClause != null)
        {
            // Start of catch clause is the target of exceptions from try block.
            currentFlow = finishFlowLabel(exceptionLabel);
            // The currentExceptionTarget now represents control flows from exceptions in the catch clause.
            // Effectively, in a try-catch-finally, if an exception occurs in the try block, the catch block
            // acts like a second try block.
            exceptionLabel = createBranchLabel();
            addAntecedent(exceptionLabel, currentFlow);
            currentExceptionTarget = exceptionLabel;
            bind(stmt.CatchClause);
            addAntecedent(normalExitLabel, currentFlow);
        }
        currentReturnTarget = saveReturnTarget;
        currentExceptionTarget = saveExceptionTarget;
        if (stmt.FinallyBlock != null)
        {
            // Possible ways control can reach the finally block:
            // 1) Normal completion of try block of a try-finally or try-catch-finally
            // 2) Normal completion of catch block (following exception in try block) of a try-catch-finally
            // 3) Return in try or catch block of a try-finally or try-catch-finally
            // 4) Exception in try block of a try-finally
            // 5) Exception in catch block of a try-catch-finally
            // When analyzing a control flow graph that starts inside a finally block we want to consider all
            // five possibilities above. However, when analyzing a control flow graph that starts outside (past)
            // the finally block, we only want to consider the first two (if we're past a finally block then it
            // must have completed normally). Likewise, when analyzing a control flow graph from return statements
            // in try or catch blocks in an IIFE, we only want to consider the third. To make this possible, we
            // inject a ReduceLabel node into the control flow graph. This node contains an alternate reduced
            // set of antecedents for the pre-finally label. As control flow analysis passes by a ReduceLabel
            // node, the pre-finally label is temporarily switched to the reduced antecedent set.
            var finallyLabel = createBranchLabel();
            finallyLabel.Antecedents = combineFlowLists(normalExitLabel.Antecedents, combineFlowLists(exceptionLabel.Antecedents, returnLabel.Antecedents));
            currentFlow = finallyLabel;
            bind(stmt.FinallyBlock);
            if ((currentFlow.Flags & FlowFlags.Unreachable) != 0)
            {
                // If the end of the finally block is unreachable, the end of the entire try statement is unreachable.
                currentFlow = unreachableFlow;
            }
            else
            {
                // If we have an IIFE return target and return statements in the try or catch blocks, add a control
                // flow that goes back through the finally block and back through only the return statements.
                if (currentReturnTarget != null && returnLabel.Antecedents != null)
                {
                    addAntecedent(currentReturnTarget, createReduceLabel(finallyLabel, returnLabel.Antecedents, currentFlow));
                }
                // If we have an outer exception target (i.e. a containing try-finally or try-catch-finally), add a
                // control flow that goes back through the finally block and back through each possible exception source.
                if (currentExceptionTarget != null && exceptionLabel.Antecedents != null)
                {
                    addAntecedent(currentExceptionTarget, createReduceLabel(finallyLabel, exceptionLabel.Antecedents, currentFlow));
                }
                // If the end of the finally block is reachable, but the end of the try and catch blocks are not,
                // convert the current flow to unreachable. For example, 'try { return 1; } finally { ... }' should
                // result in an unreachable current control flow.
                if (normalExitLabel.Antecedents != null)
                {
                    currentFlow = createReduceLabel(finallyLabel, normalExitLabel.Antecedents, currentFlow);
                }
                else
                {
                    currentFlow = unreachableFlow;
                }
            }
        }
        else
        {
            currentFlow = finishFlowLabel(normalExitLabel);
        }
    }

    internal void bindSwitchStatement(Node node)
    {
        var stmt = node.AsSwitchStatement();
        var postSwitchLabel = createBranchLabel();
        bind(stmt.Expression);
        var saveBreakTarget = currentBreakTarget;
        var savePreSwitchCaseFlow = preSwitchCaseFlow;
        currentBreakTarget = postSwitchLabel;
        preSwitchCaseFlow = currentFlow;
        bind(stmt.CaseBlock);
        addAntecedent(postSwitchLabel, currentFlow);
        var hasDefault = CoreUtil.Some<Node>(stmt.CaseBlock.AsCaseBlock().Clauses.Nodes, static c => c.Kind == Kind.DefaultClause);
        if (!hasDefault)
        {
            addAntecedent(postSwitchLabel, createFlowSwitchClause(preSwitchCaseFlow, node, 0, 0));
        }
        currentBreakTarget = saveBreakTarget;
        preSwitchCaseFlow = savePreSwitchCaseFlow;
        currentFlow = finishFlowLabel(postSwitchLabel);
    }

    internal void bindCaseBlock(Node node)
    {
        var switchStatement = node.Parent;
        var clauses = node.AsCaseBlock().Clauses.Nodes;
        var isNarrowingSwitch = switchStatement.Expression().Kind == Kind.TrueKeyword || isNarrowingExpression(switchStatement.Expression());
        var fallthroughFlow = unreachableFlow;
        for (var i = 0; i < clauses.Length; i++)
        {
            var clauseStart = i;
            while (clauses[i].Statements().Length == 0 && i + 1 < clauses.Length)
            {
                if (fallthroughFlow == unreachableFlow)
                {
                    currentFlow = preSwitchCaseFlow;
                }
                bind(clauses[i]);
                i++;
            }
            var preCaseLabel = createBranchLabel();
            var preCaseFlow = preSwitchCaseFlow;
            if (isNarrowingSwitch)
            {
                preCaseFlow = createFlowSwitchClause(preSwitchCaseFlow, switchStatement, clauseStart, i + 1);
            }
            addAntecedent(preCaseLabel, preCaseFlow);
            addAntecedent(preCaseLabel, fallthroughFlow);
            currentFlow = finishFlowLabel(preCaseLabel);
            var clause = clauses[i];
            bind(clause);
            fallthroughFlow = currentFlow;
            if ((currentFlow.Flags & FlowFlags.Unreachable) == 0 && i != clauses.Length - 1)
            {
                clause.CaseOrDefaultClauseData().FallthroughFlowNode = currentFlow;
            }
        }
    }

    internal void bindCaseOrDefaultClause(Node node)
    {
        var clause = node.CaseOrDefaultClauseData();
        if (node.Kind == Kind.CaseClause)
        {
            var saveCurrentFlow = currentFlow;
            currentFlow = preSwitchCaseFlow;
            bind(node.Expression());
            currentFlow = saveCurrentFlow;
        }
        bindEach(clause.Statements.Nodes);
    }

    internal void bindExpressionStatement(Node node)
    {
        var stmt = node.AsExpressionStatement();
        bind(stmt.Expression);
        maybeBindExpressionFlowIfCall(stmt.Expression);
    }

    internal void maybeBindExpressionFlowIfCall(Node node)
    {
        // A top level or comma expression call expression with a dotted function name and at least one argument
        // is potentially an assertion and is therefore included in the control flow.
        if (IsCallExpression(node))
        {
            if (node.Expression().Kind != Kind.SuperKeyword && IsDottedName(node.Expression()))
            {
                currentFlow = createFlowCall(currentFlow, node);
            }
        }
    }

    internal void bindLabeledStatement(Node node)
    {
        var stmt = node.AsLabeledStatement();
        var postStatementLabel = createBranchLabel();
        activeLabelList = new ActiveLabel
        {
            next = activeLabelList,
            name = stmt.Label.Text(),
            breakTarget = postStatementLabel,
            continueTarget = null,
            referenced = false,
        };
        bind(stmt.Label);
        bind(stmt.Statement);
        if (!activeLabelList.referenced)
        {
            // Mark the label as unused; the checker will decide whether to report it
            stmt.Label.Flags |= NodeFlags.Unreachable;
        }
        activeLabelList = activeLabelList.next;
        addAntecedent(postStatementLabel, currentFlow);
        currentFlow = finishFlowLabel(postStatementLabel);
    }

    internal void bindPrefixUnaryExpressionFlow(Node node)
    {
        var expr = node.AsPrefixUnaryExpression();
        if (expr.Operator == Kind.ExclamationToken)
        {
            var saveTrueTarget = currentTrueTarget;
            currentTrueTarget = currentFalseTarget;
            currentFalseTarget = saveTrueTarget;
            bindEachChild(node);
            currentFalseTarget = currentTrueTarget;
            currentTrueTarget = saveTrueTarget;
        }
        else
        {
            bindEachChild(node);
            if (expr.Operator == Kind.PlusPlusToken || expr.Operator == Kind.MinusMinusToken)
            {
                bindAssignmentTargetFlow(expr.Operand);
            }
        }
    }

    internal void bindPostfixUnaryExpressionFlow(Node node)
    {
        var expr = node.AsPostfixUnaryExpression();
        bindEachChild(node);
        if (expr.Operator == Kind.PlusPlusToken || expr.Operator == Kind.MinusMinusToken)
        {
            bindAssignmentTargetFlow(expr.Operand);
        }
    }

    internal void bindDestructuringAssignmentFlow(Node node)
    {
        var expr = node.AsBinaryExpression();
        if (inAssignmentPattern)
        {
            inAssignmentPattern = false;
            bind(expr.OperatorToken);
            bind(expr.Right);
            inAssignmentPattern = true;
            bind(expr.Left);
            bind(expr.Type);
        }
        else
        {
            inAssignmentPattern = true;
            bind(expr.Left);
            bind(expr.Type);
            inAssignmentPattern = false;
            bind(expr.OperatorToken);
            bind(expr.Right);
        }
        bindAssignmentTargetFlow(expr.Left);
    }

    internal void bindBinaryExpressionFlow(Node node)
    {
        var expr = node.AsBinaryExpression();
        var @operator = expr.OperatorToken.Kind;
        if (IsLogicalOrCoalescingBinaryOperator(@operator) || IsLogicalOrCoalescingAssignmentOperator(@operator))
        {
            if (isTopLevelLogicalExpression(node))
            {
                var postExpressionLabel = createBranchLabel();
                var saveCurrentFlow = currentFlow;
                var saveHasFlowEffects = hasFlowEffects;
                hasFlowEffects = false;
                bindLogicalLikeExpression(node, postExpressionLabel, postExpressionLabel);
                if (hasFlowEffects)
                {
                    currentFlow = finishFlowLabel(postExpressionLabel);
                }
                else
                {
                    currentFlow = saveCurrentFlow;
                }
                hasFlowEffects = hasFlowEffects || saveHasFlowEffects;
            }
            else
            {
                bindLogicalLikeExpression(node, currentTrueTarget, currentFalseTarget);
            }
        }
        else
        {
            bind(expr.Left);
            bind(expr.Type);
            if (@operator == Kind.CommaToken)
            {
                maybeBindExpressionFlowIfCall(expr.Left);
            }
            bind(expr.OperatorToken);
            bind(expr.Right);
            if (@operator == Kind.CommaToken)
            {
                maybeBindExpressionFlowIfCall(expr.Right);
            }
            if (IsAssignmentOperator(@operator) && !IsAssignmentTarget(node))
            {
                bindAssignmentTargetFlow(expr.Left);
                if (@operator == Kind.EqualsToken && expr.Left.Kind == Kind.ElementAccessExpression)
                {
                    var elementAccess = expr.Left.AsElementAccessExpression();
                    if (isNarrowableOperand(elementAccess.Expression))
                    {
                        currentFlow = createFlowMutation(FlowFlags.ArrayMutation, currentFlow, node);
                    }
                }
            }
        }
    }

    internal void bindLogicalLikeExpression(Node node, FlowNode trueTarget, FlowNode falseTarget)
    {
        var expr = node.AsBinaryExpression();
        var preRightLabel = createBranchLabel();
        if (expr.OperatorToken.Kind == Kind.AmpersandAmpersandToken || expr.OperatorToken.Kind == Kind.AmpersandAmpersandEqualsToken)
        {
            bindCondition(expr.Left, preRightLabel, falseTarget);
        }
        else
        {
            bindCondition(expr.Left, trueTarget, preRightLabel);
        }
        currentFlow = finishFlowLabel(preRightLabel);
        bind(expr.OperatorToken);
        if (IsLogicalOrCoalescingAssignmentOperator(expr.OperatorToken.Kind))
        {
            doWithConditionalBranches(s_bind, expr.Right, trueTarget, falseTarget);
            bindAssignmentTargetFlow(expr.Left);
            addAntecedent(trueTarget, createFlowCondition(FlowFlags.TrueCondition, currentFlow, node));
            addAntecedent(falseTarget, createFlowCondition(FlowFlags.FalseCondition, currentFlow, node));
        }
        else
        {
            bindCondition(expr.Right, trueTarget, falseTarget);
        }
    }

    internal void bindDeleteExpressionFlow(Node node)
    {
        var expr = node.AsDeleteExpression();
        bindEachChild(node);
        if (expr.Expression.Kind == Kind.PropertyAccessExpression)
        {
            bindAssignmentTargetFlow(expr.Expression);
        }
    }

    internal void bindConditionalExpressionFlow(Node node)
    {
        var expr = node.AsConditionalExpression();
        var trueLabel = createBranchLabel();
        var falseLabel = createBranchLabel();
        var postExpressionLabel = createBranchLabel();
        var saveCurrentFlow = currentFlow;
        var saveHasFlowEffects = hasFlowEffects;
        hasFlowEffects = false;
        bindCondition(expr.Condition, trueLabel, falseLabel);
        currentFlow = finishFlowLabel(trueLabel);
        bind(expr.QuestionToken);
        bind(expr.WhenTrue);
        addAntecedent(postExpressionLabel, currentFlow);
        currentFlow = finishFlowLabel(falseLabel);
        bind(expr.ColonToken);
        bind(expr.WhenFalse);
        addAntecedent(postExpressionLabel, currentFlow);
        if (hasFlowEffects)
        {
            currentFlow = finishFlowLabel(postExpressionLabel);
        }
        else
        {
            currentFlow = saveCurrentFlow;
        }
        hasFlowEffects = hasFlowEffects || saveHasFlowEffects;
    }

    internal void bindVariableDeclarationFlow(Node node)
    {
        bindEachChild(node);
        if (node.Initializer() != null || IsForInOrOfStatement(node.Parent.Parent))
        {
            bindInitializedVariableFlow(node);
        }
    }

    internal void bindInitializedVariableFlow(Node node)
    {
        Node name = null;
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
                name = node.AsVariableDeclaration().Name();
                break;
            case Kind.BindingElement:
                name = node.AsBindingElement().Name();
                break;
        }
        if (name != null && IsBindingPattern(name))
        {
            foreach (var child in name.Elements())
            {
                bindInitializedVariableFlow(child);
            }
        }
        else
        {
            currentFlow = createFlowMutation(FlowFlags.Assignment, currentFlow, node);
        }
    }

    internal void bindAccessExpressionFlow(Node node)
    {
        if (IsOptionalChain(node))
        {
            bindOptionalChainFlow(node);
        }
        else
        {
            bindEachChild(node);
        }
    }

    internal void bindOptionalChainFlow(Node node)
    {
        if (isTopLevelLogicalExpression(node))
        {
            var postExpressionLabel = createBranchLabel();
            var saveCurrentFlow = currentFlow;
            var saveHasFlowEffects = hasFlowEffects;
            bindOptionalChain(node, postExpressionLabel, postExpressionLabel);
            if (hasFlowEffects)
            {
                currentFlow = finishFlowLabel(postExpressionLabel);
            }
            else
            {
                currentFlow = saveCurrentFlow;
            }
            hasFlowEffects = hasFlowEffects || saveHasFlowEffects;
        }
        else
        {
            bindOptionalChain(node, currentTrueTarget, currentFalseTarget);
        }
    }

    internal void bindOptionalChain(Node node, FlowNode trueTarget, FlowNode falseTarget)
    {
        // For an optional chain, we emulate the behavior of a logical expression:
        //
        // a?.b         -> a && a.b
        // a?.b.c       -> a && a.b.c
        // a?.b?.c      -> a && a.b && a.b.c
        // a?.[x = 1]   -> a && a[x = 1]
        //
        // To do this we descend through the chain until we reach the root of a chain (the expression with a `?.`)
        // and build it's CFA graph as if it were the first condition (`a && ...`). Then we bind the rest
        // of the node as part of the "true" branch, and continue to do so as we ascend back up to the outermost
        // chain node. We then treat the entire node as the right side of the expression.
        FlowNode preChainLabel = null;
        if (IsOptionalChainRoot(node))
        {
            preChainLabel = createBranchLabel();
        }
        bindOptionalExpression(node.Expression(), preChainLabel != null ? preChainLabel : trueTarget, falseTarget);
        if (preChainLabel != null)
        {
            currentFlow = finishFlowLabel(preChainLabel);
        }
        doWithConditionalBranches(s_bindOptionalChainRest, node, trueTarget, falseTarget);
        if (IsOutermostOptionalChain(node))
        {
            addAntecedent(trueTarget, createFlowCondition(FlowFlags.TrueCondition, currentFlow, node));
            addAntecedent(falseTarget, createFlowCondition(FlowFlags.FalseCondition, currentFlow, node));
        }
    }

    internal void bindOptionalExpression(Node node, FlowNode trueTarget, FlowNode falseTarget)
    {
        doWithConditionalBranches(s_bind, node, trueTarget, falseTarget);
        if (!IsOptionalChain(node) || IsOutermostOptionalChain(node))
        {
            addAntecedent(trueTarget, createFlowCondition(FlowFlags.TrueCondition, currentFlow, node));
            addAntecedent(falseTarget, createFlowCondition(FlowFlags.FalseCondition, currentFlow, node));
        }
    }

    internal bool bindOptionalChainRest(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAccessExpression:
                bind(node.QuestionDotToken());
                bind(node.Name());
                break;
            case Kind.ElementAccessExpression:
                bind(node.QuestionDotToken());
                bind(node.AsElementAccessExpression().ArgumentExpression);
                break;
            case Kind.CallExpression:
                bind(node.QuestionDotToken());
                bindNodeList(node.TypeArgumentList());
                bindEach(node.Arguments());
                break;
        }
        return false;
    }

    internal void bindCallExpressionFlow(Node node)
    {
        var call = node.AsCallExpression();
        if (IsOptionalChain(node))
        {
            bindOptionalChainFlow(node);
        }
        else
        {
            // If the target of the call expression is a function expression or arrow function we have
            // an immediately invoked function expression (IIFE). Initialize the flowNode property to
            // the current control flow (which includes evaluation of the IIFE arguments).
            var expr = SkipParentheses(call.Expression);
            if (expr.Kind == Kind.FunctionExpression || expr.Kind == Kind.ArrowFunction)
            {
                bindNodeList(call.TypeArguments);
                bindEach(call.Arguments.Nodes);
                bind(call.Expression);
            }
            else
            {
                bindEachChild(node);
                if (call.Expression.Kind == Kind.SuperKeyword)
                {
                    currentFlow = createFlowCall(currentFlow, node);
                }
            }
        }
        if (IsPropertyAccessExpression(call.Expression))
        {
            var access = call.Expression.AsPropertyAccessExpression();
            if (IsIdentifier(access.Name()) && isNarrowableOperand(access.Expression) && IsPushOrUnshiftIdentifier(access.Name()))
            {
                currentFlow = createFlowMutation(FlowFlags.ArrayMutation, currentFlow, node);
            }
        }
    }

    internal void bindNonNullExpressionFlow(Node node)
    {
        if (IsOptionalChain(node))
        {
            bindOptionalChainFlow(node);
        }
        else
        {
            bindEachChild(node);
        }
    }

    internal void bindBindingElementFlow(Node node)
    {
        // When evaluating a binding pattern, the initializer is evaluated before the binding pattern, per:
        // - https://tc39.es/ecma262/#sec-destructuring-binding-patterns-runtime-semantics-iteratorbindinginitialization
        //   - `BindingElement: BindingPattern Initializer?`
        // - https://tc39.es/ecma262/#sec-runtime-semantics-keyedbindinginitialization
        //   - `BindingElement: BindingPattern Initializer?`
        var elem = node.AsBindingElement();
        bind(elem.DotDotDotToken);
        bind(elem.PropertyName);
        bindInitializer(elem.Initializer);
        bind(elem.Name());
    }

    internal void bindParameterFlow(Node node)
    {
        var param = node.AsParameterDeclaration();
        bindModifiers(param.Modifiers());
        bind(param.DotDotDotToken);
        bind(param.QuestionToken);
        bind(param.Type);
        bindInitializer(param.Initializer);
        bind(param.Name());
    }

    // a BindingElement/Parameter does not have side effects if initializers are not evaluated and used. (see GH#49759)
    internal void bindInitializer(Node node)
    {
        if (node == null)
        {
            return;
        }
        var entryFlow = currentFlow;
        bind(node);
        if (entryFlow == unreachableFlow || entryFlow == currentFlow)
        {
            return;
        }
        var exitFlow = createBranchLabel();
        addAntecedent(exitFlow, entryFlow);
        addAntecedent(exitFlow, currentFlow);
        currentFlow = finishFlowLabel(exitFlow);
    }

    internal void addToContainerChain(Node next)
    {
        if (lastContainer != null)
        {
            lastContainer.LocalsContainerData().NextContainer = next;
        }
        else
        {
            firstContainer = next;
        }
        lastContainer = next;
    }

    internal void addDeclarationToSymbol(Symbol symbol, Node node, SymbolFlags symbolFlags)
    {
        symbol.SetFlags(symbol.Flags() | symbolFlags);
        if ((symbolFlags & SymbolFlags.Assignment) != 0)
        {
            file.HasAssignmentDeclarations = true;
        }
        node.DeclarationData().Symbol = symbol;
        if (symbol.Declarations() == null)
        {
            symbol.SetDeclarations(newSingleDeclaration(node));
        }
        else
        {
            symbol.SetDeclarations(CoreUtil.AppendIfUnique(symbol.Declarations(), node));
        }
        // On merge of const enum module with class or function, reset const enum only flag (namespaces will already recalculate)
        if ((symbol.Flags() & SymbolFlags.ConstEnumOnlyModule) != 0 && (symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Class | SymbolFlags.RegularEnum)) != 0)
        {
            symbol.SetFlags(symbol.Flags() & ~SymbolFlags.ConstEnumOnlyModule);
            (notConstEnumOnlyModules ??= new System.Collections.Generic.HashSet<Symbol>()).Add(symbol);
        }
        if ((symbolFlags & SymbolFlags.Value) != 0)
        {
            SetValueDeclaration(symbol, node);
        }
    }

    internal void errorOnNode(Node node, Message message, params ReadOnlySpan<object> args)
    {
        addDiagnostic(createDiagnosticForNode(node, message, args));
    }

    internal void errorOnFirstToken(Node node, Message message, params ReadOnlySpan<object> args)
    {
        var span = GetRangeOfTokenAtPosition(file, node.Pos());
        addDiagnostic(NewDiagnostic(file, span, message, args));
    }

    // Inside the binder, we may create a diagnostic for an as-yet unbound node (with potentially no parent pointers, implying no accessible source file)
    // If so, the node _must_ be in the current file (as that's the only way anything could have traversed to it to yield it as the error node)
    // This version of `createDiagnosticForNode` uses the binder's context to account for this, and always yields correct diagnostics even in these situations.
    internal Diagnostic createDiagnosticForNode(Node node, Message message, params ReadOnlySpan<object> args) =>
        NewDiagnostic(file, GetErrorRangeForNode(file, node), message, args);

    internal void addDiagnostic(Diagnostic diagnostic)
    {
        (bindDiagnostics ??= new System.Collections.Generic.List<Diagnostic>()).Add(diagnostic);
    }
}

public static partial class BinderUtil
{
    internal static bool isLogicalAssignmentExpression(Node node) => IsLogicalOrCoalescingAssignmentExpression(SkipParentheses(node));

    internal static void setFlowNode(Node node, FlowNode flowNode)
    {
        var data = node.FlowNodeData();
        if (data != null)
        {
            data.FlowNode = flowNode;
        }
    }

    internal static void setReturnFlowNode(Node node, FlowNode returnFlowNode)
    {
        switch (node.Kind)
        {
            case Kind.Constructor:
                node.AsConstructorDeclaration().ReturnFlowNode = returnFlowNode;
                break;
            case Kind.FunctionDeclaration:
                node.AsFunctionDeclaration().ReturnFlowNode = returnFlowNode;
                break;
            case Kind.FunctionExpression:
                node.AsFunctionExpression().ReturnFlowNode = returnFlowNode;
                break;
            case Kind.ClassStaticBlockDeclaration:
                node.AsClassStaticBlockDeclaration().ReturnFlowNode = returnFlowNode;
                break;
        }
    }

    internal static bool isGeneratorFunctionExpression(Node node) => IsFunctionExpression(node) && node.AsFunctionExpression().AsteriskToken != null;

    internal static void setFlowNodeReferenced(FlowNode flow)
    {
        // On first reference we set the Referenced flag, thereafter we set the Shared flag
        if ((flow.Flags & FlowFlags.Referenced) == 0)
        {
            flow.Flags |= FlowFlags.Referenced;
        }
        else
        {
            flow.Flags |= FlowFlags.Shared;
        }
    }

    public static void SetValueDeclaration(Symbol symbol, Node node)
    {
        var valueDeclaration = symbol.ValueDeclaration();
        if (valueDeclaration == null ||
            isAssignmentDeclaration(valueDeclaration) && !isAssignmentDeclaration(node) ||
            valueDeclaration.Kind != node.Kind && isEffectiveModuleDeclaration(valueDeclaration))
        {
            // Non-assignment declarations take precedence over assignment declarations and
            // non-namespace declarations take precedence over namespace declarations.
            symbol.SetValueDeclaration(node);
        }
    }

    public static ContainerFlags GetContainerFlags(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ClassExpression:
            case Kind.ClassDeclaration:
            case Kind.EnumDeclaration:
            case Kind.ObjectLiteralExpression:
            case Kind.TypeLiteral:
            case Kind.JsxAttributes:
                return ContainerFlags.IsContainer;
            case Kind.InterfaceDeclaration:
                return ContainerFlags.IsContainer | ContainerFlags.IsInterface;
            case Kind.ModuleDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.MappedType:
            case Kind.IndexSignature:
                return ContainerFlags.IsContainer | ContainerFlags.HasLocals;
            case Kind.SourceFile:
                return ContainerFlags.IsContainer | ContainerFlags.IsControlFlowContainer | ContainerFlags.HasLocals;
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.MethodDeclaration:
                if (IsObjectLiteralOrClassExpressionMethodOrAccessor(node))
                {
                    return ContainerFlags.IsContainer | ContainerFlags.IsControlFlowContainer | ContainerFlags.HasLocals | ContainerFlags.IsFunctionLike | ContainerFlags.IsObjectLiteralOrClassExpressionMethodOrAccessor | ContainerFlags.IsThisContainer;
                }
                goto case Kind.Constructor;
            case Kind.Constructor:
            case Kind.FunctionDeclaration:
            case Kind.ClassStaticBlockDeclaration:
                return ContainerFlags.IsContainer | ContainerFlags.IsControlFlowContainer | ContainerFlags.HasLocals | ContainerFlags.IsFunctionLike | ContainerFlags.IsThisContainer;
            case Kind.MethodSignature:
            case Kind.CallSignature:
            case Kind.FunctionType:
            case Kind.ConstructSignature:
            case Kind.ConstructorType:
                return ContainerFlags.IsContainer | ContainerFlags.IsControlFlowContainer | ContainerFlags.HasLocals | ContainerFlags.IsFunctionLike | ContainerFlags.PropagatesThisKeyword;
            case Kind.FunctionExpression:
                return ContainerFlags.IsContainer | ContainerFlags.IsControlFlowContainer | ContainerFlags.HasLocals | ContainerFlags.IsFunctionLike | ContainerFlags.IsFunctionExpression | ContainerFlags.IsThisContainer;
            case Kind.ArrowFunction:
                return ContainerFlags.IsContainer | ContainerFlags.IsControlFlowContainer | ContainerFlags.HasLocals | ContainerFlags.IsFunctionLike | ContainerFlags.IsFunctionExpression | ContainerFlags.PropagatesThisKeyword;
            case Kind.ModuleBlock:
                return ContainerFlags.IsControlFlowContainer;
            case Kind.PropertyDeclaration:
                if (node.Initializer() != null)
                {
                    return ContainerFlags.IsControlFlowContainer | ContainerFlags.IsThisContainer;
                }
                else
                {
                    return ContainerFlags.None;
                }
            case Kind.CatchClause:
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.CaseBlock:
                return ContainerFlags.IsBlockScopedContainer | ContainerFlags.HasLocals;
            case Kind.Block:
                if (IsFunctionLike(node.Parent) || IsClassStaticBlockDeclaration(node.Parent))
                {
                    return ContainerFlags.None;
                }
                else
                {
                    return ContainerFlags.IsBlockScopedContainer | ContainerFlags.HasLocals;
                }
        }
        return ContainerFlags.None;
    }

    internal static bool isNarrowingExpression(Node expr)
    {
        switch (expr.Kind)
        {
            case Kind.Identifier:
            case Kind.ThisKeyword:
                return true;
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                return containsNarrowableReference(expr);
            case Kind.CallExpression:
                return hasNarrowableArgument(expr);
            case Kind.ParenthesizedExpression:
            case Kind.NonNullExpression:
            case Kind.TypeOfExpression:
                return isNarrowingExpression(expr.Expression());
            case Kind.BinaryExpression:
                return isNarrowingBinaryExpression(expr.AsBinaryExpression());
            case Kind.PrefixUnaryExpression:
                return expr.AsPrefixUnaryExpression().Operator == Kind.ExclamationToken && isNarrowingExpression(expr.AsPrefixUnaryExpression().Operand);
        }
        return false;
    }

    internal static bool containsNarrowableReference(Node expr)
    {
        if (isNarrowableReference(expr))
        {
            return true;
        }
        if ((expr.Flags & NodeFlags.OptionalChain) != 0)
        {
            switch (expr.Kind)
            {
                case Kind.PropertyAccessExpression:
                case Kind.ElementAccessExpression:
                case Kind.CallExpression:
                case Kind.NonNullExpression:
                    return containsNarrowableReference(expr.Expression());
            }
        }
        return false;
    }

    internal static bool isNarrowableReference(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
            case Kind.MetaProperty:
                return true;
            case Kind.PropertyAccessExpression:
            case Kind.ParenthesizedExpression:
            case Kind.NonNullExpression:
                return isNarrowableReference(node.Expression());
            case Kind.ElementAccessExpression:
                var elementAccess = node.AsElementAccessExpression();
                return IsStringOrNumericLiteralLike(elementAccess.ArgumentExpression) ||
                    IsEntityNameExpression(elementAccess.ArgumentExpression) && isNarrowableReference(elementAccess.Expression);
            case Kind.BinaryExpression:
                var expr = node.AsBinaryExpression();
                return expr.OperatorToken.Kind == Kind.CommaToken && isNarrowableReference(expr.Right) ||
                    IsAssignmentOperator(expr.OperatorToken.Kind) && IsLeftHandSideExpression(expr.Left);
        }
        return false;
    }

    internal static bool hasNarrowableArgument(Node expr)
    {
        var call = expr.AsCallExpression();
        foreach (var argument in call.Arguments.Nodes)
        {
            if (containsNarrowableReference(argument))
            {
                return true;
            }
        }
        if (IsPropertyAccessExpression(call.Expression))
        {
            if (containsNarrowableReference(call.Expression.Expression()))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool isNarrowingBinaryExpression(BinaryExpression expr)
    {
        switch (expr.OperatorToken.Kind)
        {
            case Kind.EqualsToken:
            case Kind.BarBarEqualsToken:
            case Kind.AmpersandAmpersandEqualsToken:
            case Kind.QuestionQuestionEqualsToken:
                return containsNarrowableReference(expr.Left);
            case Kind.EqualsEqualsToken:
            case Kind.ExclamationEqualsToken:
            case Kind.EqualsEqualsEqualsToken:
            case Kind.ExclamationEqualsEqualsToken:
                var left = SkipParentheses(expr.Left);
                var right = SkipParentheses(expr.Right);
                return isNarrowableOperand(left) || isNarrowableOperand(right) ||
                    isNarrowingTypeOfOperands(right, left) || isNarrowingTypeOfOperands(left, right) ||
                    (IsBooleanLiteral(right) && isNarrowingExpression(left) || IsBooleanLiteral(left) && isNarrowingExpression(right));
            case Kind.InstanceOfKeyword:
                return isNarrowableOperand(expr.Left);
            case Kind.InKeyword:
                return isNarrowingExpression(expr.Right);
            case Kind.CommaToken:
                return isNarrowingExpression(expr.Right);
        }
        return false;
    }

    internal static bool isNarrowableOperand(Node expr)
    {
        switch (expr.Kind)
        {
            case Kind.ParenthesizedExpression:
                return isNarrowableOperand(expr.Expression());
            case Kind.BinaryExpression:
                var binary = expr.AsBinaryExpression();
                switch (binary.OperatorToken.Kind)
                {
                    case Kind.EqualsToken:
                        return isNarrowableOperand(binary.Left);
                    case Kind.CommaToken:
                        return isNarrowableOperand(binary.Right);
                }
                break;
        }
        return containsNarrowableReference(expr);
    }

    internal static bool isNarrowingTypeOfOperands(Node expr1, Node expr2) =>
        IsTypeOfExpression(expr1) && isNarrowableOperand(expr1.Expression()) && IsStringLiteralLike(expr2);

    internal static bool isSignedNumericLiteral(Node node)
    {
        if (node.Kind == Kind.PrefixUnaryExpression)
        {
            var unary = node.AsPrefixUnaryExpression();
            return (unary.Operator == Kind.PlusToken || unary.Operator == Kind.MinusToken) && IsNumericLiteral(unary.Operand);
        }
        return false;
    }

    internal static SymbolFlags getOptionalSymbolFlagForNode(Node node)
    {
        var postfixToken = node.PostfixToken();
        return postfixToken != null && postfixToken.Kind == Kind.QuestionToken ? SymbolFlags.Optional : SymbolFlags.None;
    }

    internal static bool isFunctionSymbol(Symbol symbol)
    {
        var d = symbol.ValueDeclaration();
        if (d != null)
        {
            if (IsFunctionDeclaration(d))
            {
                return true;
            }
            if (IsVariableDeclaration(d))
            {
                var varDecl = d.AsVariableDeclaration();
                if (varDecl.Initializer != null)
                {
                    return IsFunctionLike(varDecl.Initializer);
                }
            }
        }
        return false;
    }

    internal static bool isStatementCondition(Node node)
    {
        switch (node.Parent.Kind)
        {
            case Kind.IfStatement:
            case Kind.WhileStatement:
            case Kind.DoStatement:
                return node.Parent.Expression() == node;
            case Kind.ForStatement:
                return node.Parent.AsForStatement().Condition == node;
            case Kind.ConditionalExpression:
                return node.Parent.AsConditionalExpression().Condition == node;
        }
        return false;
    }

    internal static bool isTopLevelLogicalExpression(Node node)
    {
        while (IsParenthesizedExpression(node.Parent) || IsPrefixUnaryExpression(node.Parent) && node.Parent.AsPrefixUnaryExpression().Operator == Kind.ExclamationToken)
        {
            node = node.Parent;
        }
        return !isStatementCondition(node) && !IsLogicalExpression(node.Parent) && !(IsOptionalChain(node.Parent) && node.Parent.Expression() == node);
    }

    internal static bool isAssignmentDeclaration(Node decl) =>
        IsBinaryExpression(decl) || IsAccessExpression(decl) || IsIdentifier(decl) || IsCallExpression(decl);

    internal static bool isEffectiveModuleDeclaration(Node node) => IsModuleDeclaration(node) || IsIdentifier(node);
}

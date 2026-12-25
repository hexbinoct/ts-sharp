// Ported from TypeScript v7.1.2: tsc/internal/ast/flow.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Runtime.CompilerServices;
using TsSharp.Core;

namespace TsSharp.Ast;

// FlowFlags

[Flags]
public enum FlowFlags : uint
{
    Unreachable = 1 << 0, // Unreachable code
    Start = 1 << 1, // Start of flow graph
    BranchLabel = 1 << 2, // Non-looping junction
    LoopLabel = 1 << 3, // Looping junction
    Assignment = 1 << 4, // Assignment
    TrueCondition = 1 << 5, // Condition known to be true
    FalseCondition = 1 << 6, // Condition known to be false
    SwitchClause = 1 << 7, // Switch statement clause
    ArrayMutation = 1 << 8, // Potential array mutation
    Call = 1 << 9, // Potential assertion call
    ReduceLabel = 1 << 10, // Temporarily reduce antecedents of label
    Referenced = 1 << 11, // Referenced as antecedent once
    Shared = 1 << 12, // Referenced as antecedent more than once
    Label = BranchLabel | LoopLabel,
    Condition = TrueCondition | FalseCondition,
}

// FlowNode (Go also aliases FlowLabel = FlowNode; C# uses FlowNode for both).

public sealed class FlowNode
{
    public FlowFlags Flags;
    public Node Node; // Associated AST node

    // PERF: Go has a field for each. No flow node uses both, and the flags that tell which are set when it is created.
    private object antecedentOrList;

    public FlowNode Antecedent // Antecedent for all but FlowLabel
    {
        get => (Flags & FlowFlags.Label) == 0 ? Unsafe.As<FlowNode>(antecedentOrList) : null;
        set
        {
            Debug.Assert((Flags & FlowFlags.Label) == 0);
            antecedentOrList = value;
        }
    }

    public FlowList Antecedents // Linked list of antecedents for FlowLabel
    {
        get => (Flags & FlowFlags.Label) != 0 ? Unsafe.As<FlowList>(antecedentOrList) : null;
        set
        {
            Debug.Assert((Flags & FlowFlags.Label) != 0);
            antecedentOrList = value;
        }
    }
}

public sealed class FlowList
{
    public FlowNode Flow;
    public FlowList Next;
}

// FlowSwitchClauseData (synthetic AST node for FlowFlagsSwitchClause). Kind: Kind.kindFlowSwitchClauseData.

public sealed class FlowSwitchClauseData : Node
{
    public Node SwitchStatement;
    public int ClauseStart; // Start index of case/default clause range
    public int ClauseEnd; // End index of case/default clause range

    public bool IsEmpty() => ClauseStart == ClauseEnd;
}

// FlowReduceLabelData (synthetic AST node for FlowFlagsReduceLabel). Kind: Kind.kindFlowReduceLabelData.

public sealed class FlowReduceLabelData : Node
{
    public FlowNode Target; // Target label
    public FlowList Antecedents; // Temporary antecedent list
}

public static partial class AstUtil
{
    public static Node NewFlowSwitchClauseData(Node switchStatement, int clauseStart, int clauseEnd)
    {
        var node = new FlowSwitchClauseData();
        node.SwitchStatement = switchStatement;
        node.ClauseStart = clauseStart;
        node.ClauseEnd = clauseEnd;
        return newNode(Kind.kindFlowSwitchClauseData, node, default);
    }

    public static Node NewFlowReduceLabelData(FlowNode target, FlowList antecedents)
    {
        var node = new FlowReduceLabelData();
        node.Target = target;
        node.Antecedents = antecedents;
        return newNode(Kind.kindFlowReduceLabelData, node, default);
    }
}

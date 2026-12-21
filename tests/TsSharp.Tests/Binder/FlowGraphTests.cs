// C#-only tests of the shape of the binder's flow graph for small programs. The expected graphs were produced by
// tsgo's binder (v7.1.2) with an equivalent renderer; the full graph of every corpus file is verified by
// `TsSharp.Baselines dump --mode bind` against the Go oracle (docs/ORACLE.md "bind", flow graph).
#nullable disable
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Scanning;
using TsSharp.Tests.Parsing;
using Xunit;

namespace TsSharp.Tests.Binding;

public class FlowGraphTests
{
    public enum FlowRoot
    {
        LastExpressionStatement, // FlowNode of the last ExpressionStatement (preorder)
        EndFlowOfLastStatement, // EndFlowNode of the last top-level statement (a function)
        FirstCaseClauseFallthrough, // FallthroughFlowNode of the first CaseClause (preorder)
    }

    private static readonly string[] s_flagNames =
    [
        "Unreachable", "Start", "BranchLabel", "LoopLabel", "Assignment", "TrueCondition", "FalseCondition",
        "SwitchClause", "ArrayMutation", "Call", "ReduceLabel", "Referenced", "Shared",
    ];

    private static void AssertFlow(FlowRoot rootKind, string source, string expected)
    {
        source = source.Replace("\r\n", "\n");
        var file = ParseTestUtil.ParseTypeScript(source, false);
        BinderUtil.BindSourceFile(file);
        var statements = file.Statements.Nodes;
        FlowNode root = rootKind switch
        {
            FlowRoot.LastExpressionStatement => ParseTestUtil.FindAll(file, n => n.Kind == Kind.ExpressionStatement)[^1].FlowNodeData().FlowNode,
            FlowRoot.EndFlowOfLastStatement => statements[^1].BodyData().EndFlowNode,
            _ => ParseTestUtil.Find(file, n => n.Kind == Kind.CaseClause).CaseOrDefaultClauseData().FallthroughFlowNode,
        };
        Assert.NotNull(root);
        Assert.Equal(expected.Replace("\r\n", "\n") + "\n", Render(source, root));
    }

    /// <summary>The subgraph reachable from <paramref name="root"/>, ids in first-reference order (as in the bind dump),
    /// with flag names and the source text of short nodes.</summary>
    private static string Render(string text, FlowNode root)
    {
        var ids = new Dictionary<FlowNode, int>(ReferenceEqualityComparer.Instance);
        var queue = new List<FlowNode>();
        string Ref(FlowNode n)
        {
            if (n is null) return "-";
            if (!ids.TryGetValue(n, out int id))
            {
                id = ids.Count + 1;
                ids[n] = id;
                queue.Add(n);
            }
            return "@" + id;
        }
        string List(FlowList l)
        {
            var parts = new List<string>();
            for (; l is not null; l = l.Next) parts.Add(Ref(l.Flow));
            return "[" + string.Join(",", parts) + "]";
        }
        string NodeText(Node n)
        {
            int start = ScannerUtil.SkipTrivia(text, n.Pos());
            string s = text[start..n.End()];
            return s.Length > 24 ? n.Kind.ToString() : "`" + s + "`";
        }
        var sb = new StringBuilder();
        Ref(root);
        for (int i = 0; i < queue.Count; i++)
        {
            FlowNode n = queue[i];
            var names = new List<string>();
            for (int b = 0; b < s_flagNames.Length; b++)
            {
                if (((uint)n.Flags & (1u << b)) != 0) names.Add(s_flagNames[b]);
            }
            sb.Append('@').Append(i + 1).Append(' ').Append(string.Join("|", names));
            if (n.Node is null)
            {
            }
            else if ((n.Flags & FlowFlags.SwitchClause) != 0)
            {
                var d = n.Node.AsFlowSwitchClauseData();
                sb.Append(" clauses ").Append(d.ClauseStart).Append('-').Append(d.ClauseEnd);
            }
            else if ((n.Flags & FlowFlags.ReduceLabel) != 0)
            {
                var d = n.Node.AsFlowReduceLabelData();
                sb.Append(" target=").Append(Ref(d.Target)).Append(' ').Append(List(d.Antecedents));
            }
            else
            {
                sb.Append(' ').Append(NodeText(n.Node));
            }
            if (n.Antecedent is not null) sb.Append(" <- ").Append(Ref(n.Antecedent));
            if (n.Antecedents is not null) sb.Append(" <- ").Append(List(n.Antecedents));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>if/else: the join after the statement is a branch label over the true branch and the assignment in the false branch.</summary>
    [Fact]
    public void IfElseJoinsBothBranches() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        declare let x: string | undefined;
        if (x) { x; } else { x = "a"; }
        x;
        """,
        """
        @1 BranchLabel <- [@2,@3]
        @2 TrueCondition|Referenced|Shared `x` <- @4
        @3 Assignment|Referenced `x` <- @5
        @4 Start|Referenced|Shared
        @5 FalseCondition|Referenced|Shared `x` <- @4
        """);

    /// <summary>while with break/continue: the loop label joins the entry, the continue and the end of the body; the exit label joins the loop condition being false (<c>i &lt; 10</c> does not narrow, so that is the loop label itself) and the break.</summary>
    [Fact]
    public void WhileWithBreakAndContinue() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        let i = 0;
        while (i < 10) { if (i === 3) break; if (i === 5) continue; i++; }
        i;
        """,
        """
        @1 BranchLabel <- [@2,@3]
        @2 LoopLabel|Referenced|Shared <- [@4,@5,@6]
        @3 TrueCondition|Referenced|Shared `i === 3` <- @2
        @4 Assignment|Referenced `i = 0` <- @7
        @5 TrueCondition|Referenced|Shared `i === 5` <- @8
        @6 Assignment|Referenced `i` <- @9
        @7 Start|Referenced
        @8 FalseCondition|Referenced|Shared `i === 3` <- @2
        @9 FalseCondition|Referenced|Shared `i === 5` <- @8
        """);

    /// <summary>for with continue: the loop label joins the initializer and the incrementor, which follows the continue label (the continue and the end of the body).</summary>
    [Fact]
    public void ForLoopIncrementorAndContinue() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        declare let c: boolean;
        for (let j = 0; j < 3; j++) { if (c) continue; }
        c;
        """,
        """
        @1 LoopLabel|Referenced|Shared <- [@2,@3]
        @2 Assignment|Referenced `j = 0` <- @4
        @3 Assignment|Referenced `j` <- @5
        @4 Start|Referenced
        @5 BranchLabel|Referenced <- [@6,@7]
        @6 TrueCondition|Referenced|Shared `c` <- @1
        @7 FalseCondition|Referenced|Shared `c` <- @1
        """);

    /// <summary>try/finally: the flow after the statement is a reduce label that narrows the finally label (which also holds the exception paths) to the normal completion of the try block.</summary>
    [Fact]
    public void TryFinallyReducesTheFinallyLabel() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        let a: number | string = 1;
        try { a = "s"; } finally { a; }
        a;
        """,
        """
        @1 ReduceLabel target=@2 [@3] <- @2
        @2 BranchLabel <- [@3,@4,@3]
        @3 Assignment|Referenced|Shared `a` <- @4
        @4 Assignment|Referenced|Shared `a: number | string = 1` <- @5
        @5 Start|Referenced
        """);

    /// <summary>try/catch/finally in a function: the end flow of the body is a reduce label over the finally label, keeping the ends of the try and catch blocks and dropping the return path.</summary>
    [Fact]
    public void TryCatchFinallyEndFlow() => AssertFlow(FlowRoot.EndFlowOfLastStatement,
        """
        function f(v: number | string) {
          try { if (v) return; v = 1; } catch (e) { v = 2; } finally { v; }
        }
        """,
        """
        @1 ReduceLabel target=@2 [@3,@4] <- @2
        @2 BranchLabel <- [@3,@4,@5,@4,@6]
        @3 Assignment|Referenced|Shared `v` <- @7
        @4 Assignment|Referenced|Shared `v` <- @5
        @5 BranchLabel|Referenced|Shared <- [@8,@3]
        @6 TrueCondition|Referenced|Shared `v` <- @8
        @7 FalseCondition|Referenced|Shared `v` <- @8
        @8 Start|Referenced|Shared
        """);

    /// <summary>switch: each clause starts from a SwitchClause node for its clause range; case 2 joins its own and the fallthrough from case 1; after the switch, the break and the end of default join.</summary>
    [Fact]
    public void SwitchClausesAndFallthrough() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        declare let x: number;
        switch (x) { case 1: x; case 2: x; break; default: x; }
        x;
        """,
        """
        @1 BranchLabel <- [@2,@3]
        @2 BranchLabel|Referenced <- [@4,@5]
        @3 SwitchClause|Referenced|Shared clauses 2-3 <- @6
        @4 SwitchClause|Referenced clauses 1-2 <- @6
        @5 SwitchClause|Referenced|Shared clauses 0-1 <- @6
        @6 Start|Referenced|Shared
        """);

    /// <summary>labeled statements: continue outer goes back to the outer loop label; break inner goes to the inner loop's exit label, which break outer makes the only way out of the outer loop.</summary>
    [Fact]
    public void LabeledContinueAndBreak() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        declare let x: boolean;
        outer: for (;;) { inner: while (x) { if (x) continue outer; break inner; } break outer; }
        x;
        """,
        """
        @1 BranchLabel|Referenced <- [@2,@3]
        @2 FalseCondition|Referenced|Shared `x` <- @4
        @3 FalseCondition|Referenced|Shared `x` <- @5
        @4 TrueCondition|Referenced|Shared `x` <- @5
        @5 LoopLabel|Referenced|Shared <- [@6]
        @6 LoopLabel|Referenced|Shared <- [@7,@8]
        @7 Start|Referenced
        @8 TrueCondition|Referenced|Shared `x` <- @4
        """);

    /// <summary>&&: inside the then branch both operands are true conditions, chained.</summary>
    [Fact]
    public void AndConditionNarrowsBothOperands() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        declare let o: { y?: string } | undefined;
        if (o && o.y) { o; }
        """,
        """
        @1 TrueCondition|Referenced|Shared `o.y` <- @2
        @2 TrueCondition|Referenced|Shared `o` <- @3
        @3 Start|Referenced|Shared
        """);

    /// <summary>??: the then branch joins the left operand being true and the right operand being true after the left operand was false.</summary>
    [Fact]
    public void NullishCoalescingCondition() => AssertFlow(FlowRoot.LastExpressionStatement,
        """
        declare let o: string | undefined, p: string | undefined;
        if (o ?? p) { o; }
        """,
        """
        @1 BranchLabel|Referenced <- [@2,@3]
        @2 TrueCondition|Referenced `o` <- @4
        @3 TrueCondition|Referenced `p` <- @5
        @4 Start|Referenced|Shared
        @5 FalseCondition|Referenced|Shared `o` <- @4
        """);

    /// <summary>the FallthroughFlowNode of a case clause is the flow at its end.</summary>
    [Fact]
    public void FallthroughFlowNodeOfCaseClause() => AssertFlow(FlowRoot.FirstCaseClauseFallthrough,
        """
        declare let x: number;
        switch (x) { case 1: x = 2; case 2: x; break; default: x; }
        """,
        """
        @1 Assignment|Referenced `x` <- @2
        @2 SwitchClause|Referenced|Shared clauses 0-1 <- @3
        @3 Start|Referenced|Shared
        """);
}

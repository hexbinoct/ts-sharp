// Parent-pointer check (PLAN.md M1 gate). tsgo has no parent verifier of its own (its parser tests only spot-check a
// few parents), so the rule below is derived from how tsgo's parser assigns parents:
//
// * Ordinary children. Every parser-created node goes through finishNode / finishNodeWithEnd, which calls
//   overrideParentInImmediateChildren: `node.ForEachChild(setParentFromContext)`. The few places that set Parent by
//   hand (JSX closing-element recovery, unparseExpressionWithTypeArguments, `T?` in a tuple turned into an OptionalType,
//   the top-level-await reparse of the statement list) do so to keep exactly that invariant. So "child" is defined
//   by the generated ForEachChild: for every node n reachable from the SourceFile and every c that n.ForEachChild
//   visits, c.Parent == n.
//
// * Reparsed nodes (JS files). The reparser builds real TS nodes from JSDoc: fresh nodes finished with
//   finishReparsedNode (= overrideParentInImmediateChildren), deep clones from DeepCloneReparse (SetParentInChildren
//   over the clone), and mutated hosts re-finished with finishMutatedNode (again overrideParentInImmediateChildren).
//   All of these go through ForEachChild, so reparsed nodes follow the same rule: they are children of whatever node's
//   ForEachChild visits them (a reparsed TypeAliasDeclaration is a child of the statement list's owner, a reparsed
//   type annotation a child of the declaration it was attached to). Their JSDoc-side originals stay in the JSDoc
//   subtree with their own parents; the check walks both.
//
// * JSDoc nodes. They are not visited by ForEachChild; they hang off their host through the JSDoc cache, and the
//   parser sets `parsed.Parent = node` for each JSDoc it parses for a host (withJSDoc for JS files and eager TS
//   comments, parseJSDocForNode for lazily parsed TS comments, reparseJSDocComment for the synthetic JSDoc of reparsed
//   parameters and properties). So "child" for JSDoc is node.JSDoc(file) — which forces lazy JSDoc exactly as the
//   oracle's ast dump does — and inside a JSDoc node ForEachChild applies again (finishNode in parseJSDocComment).
//   One documented exception: for @typedef and @callback the reparser registers the *same* JSDoc node under the
//   reparsed JSTypeAliasDeclaration (reparseUnhosted: jsdocInfos gets {typeAlias, [jsDoc]}) without re-parenting it,
//   so that JSDoc's Parent stays the comment's original host. Such a shared JSDoc is accepted when its Parent is a
//   non-reparsed node whose own JSDoc list contains it; its subtree is checked once, from that owner.
//
// Besides wrong parents the walk also reports a node reached twice (a node shared between two places in the tree):
// one of its parents is then necessarily wrong, or the tree is a DAG, which tsgo's parser never builds.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Ast;

namespace TsSharp.Baselines.Dump;

/// <summary>One parent-pointer violation: <see cref="Node"/> was reached from <see cref="Expected"/> (via ForEachChild,
/// or as one of its JSDoc nodes) but its Parent is <see cref="Actual"/>. <see cref="Reason"/> is one of child, jsdoc,
/// twice, root, unreached-shared-jsdoc (the same tokens as the oracle's parents mode).</summary>
internal readonly record struct ParentViolation(Node Node, Node? Expected, Node? Actual, string Reason)
{
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Reason).Append(": ").Append(Describe(Node));
        sb.Append(" expected parent ").Append(Describe(Expected));
        sb.Append(", actual ").Append(Describe(Actual));
        return sb.ToString();
    }

    public static string Describe(Node? n) =>
        n is null ? "<nil>" : $"{n.Kind} [{n.Pos()},{n.End()}]{((n.Flags & NodeFlags.Reparsed) != 0 ? " (reparsed)" : "")}";
}

/// <summary>Result of checking one source file.</summary>
internal sealed class ParentCheckResult
{
    /// <summary>Nodes reached by the walk (ForEachChild children and JSDoc nodes, each counted once).</summary>
    public int Nodes;

    /// <summary>JSDoc nodes reached through a host's JSDoc list.</summary>
    public int JSDocNodes;

    /// <summary>Nodes carrying NodeFlags.Reparsed.</summary>
    public int ReparsedNodes;

    /// <summary>JSDoc nodes accepted under the @typedef/@callback shared-JSDoc exception.</summary>
    public int SharedJSDoc;

    /// <summary>Total violations (only the first <c>maxViolations</c> are kept in <see cref="Violations"/>).</summary>
    public int ViolationCount;

    public readonly List<ParentViolation> Violations = [];

    /// <summary>Kept per input in the dump's parents mode (and in the oracle's).</summary>
    public const int MaxDumpViolations = 20;

    /// <summary>The oracle's parents dump of one input (tools/oracle/parents.go): "parents &lt;nodes&gt; &lt;jsdoc&gt;
    /// &lt;reparsed&gt; &lt;shared&gt; &lt;violations&gt;", then one line per kept violation,
    /// "  &lt;reason&gt; &lt;node&gt; parent=&lt;node&gt; expected=&lt;node&gt;" with &lt;node&gt; = "&lt;Kind&gt; &lt;pos&gt; &lt;end&gt;
    /// &lt;flags&gt;" or "nil".</summary>
    public void WriteDump(StringBuilder sb)
    {
        sb.Append("parents ").Append(Nodes.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(JSDocNodes.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(ReparsedNodes.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(SharedJSDoc.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(ViolationCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (ParentViolation v in Violations)
        {
            sb.Append("  ").Append(v.Reason).Append(' ');
            WriteRef(sb, v.Node);
            sb.Append(" parent=");
            WriteRef(sb, v.Actual);
            sb.Append(" expected=");
            WriteRef(sb, v.Expected);
            sb.Append('\n');
        }
    }

    private static void WriteRef(StringBuilder sb, Node? n)
    {
        if (n is null)
        {
            sb.Append("nil");
            return;
        }
        string kind = n.Kind.String();
        sb.Append(kind.StartsWith("Kind", StringComparison.Ordinal) ? kind[4..] : kind).Append(' ').Append(n.Pos().ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(n.End().ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(((uint)n.Flags).ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>Checks that every node's Parent is the node whose child walk reaches it (see the file comment).</summary>
internal sealed class ParentChecker
{
    private readonly SourceFile _file;
    private readonly ParentCheckResult _result;
    private readonly int _maxViolations;
    private readonly HashSet<Node> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly List<Node> _shared = [];
    private readonly Visitor _visitChild;
    private Node _current = null!;

    private ParentChecker(SourceFile file, int maxViolations)
    {
        _file = file;
        _maxViolations = maxViolations;
        _result = new ParentCheckResult();
        _visitChild = VisitChild;
    }

    /// <summary>Walks <paramref name="file"/> (forcing lazy JSDoc) and returns the violations found. The walk recurses
    /// as deep as the tree nests; run it on a thread with a large stack for arbitrary inputs.</summary>
    public static ParentCheckResult Check(SourceFile file, int maxViolations = ParentCheckResult.MaxDumpViolations)
    {
        var c = new ParentChecker(file, maxViolations);
        Node root = file.AsNode();
        if (root.Parent is not null) c.Report(root, null, root.Parent, "root");
        c.Walk(root);
        // A shared JSDoc is only checked from its owner, so the owner must be part of the tree.
        foreach (Node j in c._shared)
        {
            if (!c._seen.Contains(j)) c.Report(j, null, j.Parent, "unreached-shared-jsdoc");
        }
        return c._result;
    }

    private void Report(Node node, Node? expected, Node? actual, string reason)
    {
        _result.ViolationCount++;
        if (_result.Violations.Count < _maxViolations) _result.Violations.Add(new ParentViolation(node, expected, actual, reason));
    }

    private void Walk(Node n)
    {
        if (!_seen.Add(n))
        {
            Report(n, _current, n.Parent, "twice");
            return;
        }
        _result.Nodes++;
        if ((n.Flags & NodeFlags.Reparsed) != 0) _result.ReparsedNodes++;

        Node[]? jsdoc = n.JSDoc(_file);
        if (jsdoc is not null)
        {
            foreach (Node j in jsdoc)
            {
                if (ReferenceEquals(j.Parent, n))
                {
                    _result.JSDocNodes++;
                    WalkFrom(n, j);
                }
                else if (IsSharedJSDoc(n, j))
                {
                    _result.SharedJSDoc++;
                    _shared.Add(j);
                }
                else
                {
                    Report(j, n, j.Parent, "jsdoc");
                    _result.JSDocNodes++;
                    WalkFrom(n, j);
                }
            }
        }

        Node saved = _current;
        _current = n;
        n.ForEachChild(_visitChild);
        _current = saved;
    }

    private void WalkFrom(Node parent, Node child)
    {
        Node saved = _current;
        _current = parent;
        Walk(child);
        _current = saved;
    }

    private bool VisitChild(Node c)
    {
        if (!ReferenceEquals(c.Parent, _current)) Report(c, _current, c.Parent, "child");
        Walk(c);
        return false;
    }

    // reparseUnhosted (@typedef, @callback): the reparsed JSTypeAliasDeclaration shares the JSDoc of the comment's
    // host, whose Parent stays that host.
    private bool IsSharedJSDoc(Node host, Node jsdoc)
    {
        if (host.Kind != Kind.JSTypeAliasDeclaration || (host.Flags & NodeFlags.Reparsed) == 0) return false;
        Node? owner = jsdoc.Parent;
        if (owner is null || (owner.Flags & NodeFlags.Reparsed) != 0) return false;
        Node[]? ownerDocs = owner.JSDoc(_file);
        return ownerDocs is not null && Array.IndexOf(ownerDocs, jsdoc) >= 0;
    }
}

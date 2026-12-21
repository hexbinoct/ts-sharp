package main

// Parent-pointer check ("parents" mode). tsgo has no parent verifier of its own; the rule mirrors how its parser
// assigns parents, and is the same as the C# ParentChecker (tests/TsSharp.Baselines/Dump/ParentCheck.cs, which
// documents it in full):
//
//   - for every node n reachable from the SourceFile and every c that n.ForEachChild visits, c.Parent == n
//     (finishNode, finishReparsedNode and finishMutatedNode all set parents through ForEachChild, so this also
//     covers reparsed nodes);
//   - for every j in n.JSDoc(file) (lazy JSDoc is forced), j.Parent == n, and inside j ForEachChild applies again;
//   - exception: the reparsed JSTypeAliasDeclaration of a @typedef/@callback shares the JSDoc of the comment's
//     host (reparseUnhosted), whose Parent stays that host; it is accepted when its Parent is a non-reparsed node
//     whose own JSDoc list contains it, and is then checked from that owner, which must be reached by the walk;
//   - a node reached twice is reported.
//
// Output per input: "parents <nodes> <jsdoc> <reparsed> <shared> <violations>", then the first maxParentViolations
// violations as "  <reason> <node> parent=<node> expected=<node>" with <node> = "<Kind> <pos> <end> <flags>" or "nil".

import (
	"slices"
	"strconv"
	"strings"

	"github.com/microsoft/TypeScript/tsc/internal/ast"
)

const maxParentViolations = 20

type parentViolation struct {
	reason             string
	node, parent, want *ast.Node
}

type parentChecker struct {
	file                              *ast.SourceFile
	seen                              map[*ast.Node]bool
	shared                            []*ast.Node
	current                           *ast.Node
	nodes, jsdoc, reparsed, sharedDoc int
	count                             int
	violations                        []parentViolation
}

func checkParents(sb *strings.Builder, file *ast.SourceFile, pm posMap) {
	c := &parentChecker{file: file, seen: map[*ast.Node]bool{}}
	root := file.AsNode()
	if root.Parent != nil {
		c.report("root", root, nil)
	}
	c.walk(root)
	for _, j := range c.shared {
		if !c.seen[j] {
			c.report("unreached-shared-jsdoc", j, nil)
		}
	}
	sb.WriteString("parents ")
	sb.WriteString(strconv.Itoa(c.nodes))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(c.jsdoc))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(c.reparsed))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(c.sharedDoc))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(c.count))
	sb.WriteString("\n")
	for _, v := range c.violations {
		sb.WriteString("  ")
		sb.WriteString(v.reason)
		sb.WriteString(" ")
		writeParentRef(sb, v.node, pm)
		sb.WriteString(" parent=")
		writeParentRef(sb, v.parent, pm)
		sb.WriteString(" expected=")
		writeParentRef(sb, v.want, pm)
		sb.WriteString("\n")
	}
}

func writeParentRef(sb *strings.Builder, n *ast.Node, pm posMap) {
	if n == nil {
		sb.WriteString("nil")
		return
	}
	sb.WriteString(kindName(n.Kind))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(pm.at(n.Pos())))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(pm.at(n.End())))
	sb.WriteString(" ")
	sb.WriteString(strconv.FormatUint(uint64(uint32(n.Flags)), 10))
}

func (c *parentChecker) report(reason string, n *ast.Node, want *ast.Node) {
	c.count++
	if len(c.violations) < maxParentViolations {
		c.violations = append(c.violations, parentViolation{reason, n, n.Parent, want})
	}
}

func (c *parentChecker) walk(n *ast.Node) {
	if c.seen[n] {
		c.report("twice", n, c.current)
		return
	}
	c.seen[n] = true
	c.nodes++
	if n.Flags&ast.NodeFlagsReparsed != 0 {
		c.reparsed++
	}
	for _, j := range n.JSDoc(c.file) {
		switch {
		case j.Parent == n:
			c.jsdoc++
			c.walkFrom(n, j)
		case c.isSharedJSDoc(n, j):
			c.sharedDoc++
			c.shared = append(c.shared, j)
		default:
			c.report("jsdoc", j, n)
			c.jsdoc++
			c.walkFrom(n, j)
		}
	}
	saved := c.current
	c.current = n
	n.ForEachChild(c.visitChild)
	c.current = saved
}

func (c *parentChecker) walkFrom(parent *ast.Node, child *ast.Node) {
	saved := c.current
	c.current = parent
	c.walk(child)
	c.current = saved
}

func (c *parentChecker) visitChild(child *ast.Node) bool {
	if child.Parent != c.current {
		c.report("child", child, c.current)
	}
	c.walk(child)
	return false
}

func (c *parentChecker) isSharedJSDoc(host *ast.Node, jsdoc *ast.Node) bool {
	if host.Kind != ast.KindJSTypeAliasDeclaration || host.Flags&ast.NodeFlagsReparsed == 0 {
		return false
	}
	owner := jsdoc.Parent
	if owner == nil || owner.Flags&ast.NodeFlagsReparsed != 0 {
		return false
	}
	return slices.Contains(owner.JSDoc(c.file), jsdoc)
}

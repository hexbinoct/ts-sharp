package main

// Dump writers. The exact format is specified in docs/ORACLE.md; the C# side
// must produce byte-identical text. Every dump is pure ASCII.

import (
	"fmt"
	"os"
	"path/filepath"
	"runtime/debug"
	"strconv"
	"strings"
	"unicode/utf8"

	"github.com/microsoft/TypeScript/tsc/internal/ast"
	"github.com/microsoft/TypeScript/tsc/internal/binder"
	"github.com/microsoft/TypeScript/tsc/internal/bundled"
	"github.com/microsoft/TypeScript/tsc/internal/core"
	"github.com/microsoft/TypeScript/tsc/internal/diagnostics"
	"github.com/microsoft/TypeScript/tsc/internal/locale"
	"github.com/microsoft/TypeScript/tsc/internal/parser"
	"github.com/microsoft/TypeScript/tsc/internal/scanner"
	"github.com/microsoft/TypeScript/tsc/internal/stringutil"
	"github.com/microsoft/TypeScript/tsc/internal/tspath"
	"github.com/microsoft/TypeScript/tsc/internal/vfs/vfstest"
)

// ---------------------------------------------------------------------------
// UTF-8 byte offset -> UTF-16 code unit offset

type posMap []int32

// newPosMap maps every byte offset 0..len(text) to a UTF-16 offset. Decoding follows
// utf8.DecodeRuneInString: an invalid byte counts as one unit (U+FFFD), a valid rune as
// one unit, or two when it is outside the BMP. Offsets inside a multi-byte sequence map
// to the offset of the sequence start.
func newPosMap(text string) posMap {
	m := make(posMap, len(text)+1)
	u := int32(0)
	for i := 0; i < len(text); {
		r, size := utf8.DecodeRuneInString(text[i:])
		for k := range size {
			m[i+k] = u
		}
		if r >= 0x10000 {
			u += 2
		} else {
			u++
		}
		i += size
	}
	m[len(text)] = u
	return m
}

func (m posMap) at(pos int) int {
	if pos < 0 {
		return pos
	}
	if pos >= len(m) {
		return int(m[len(m)-1]) + (pos - (len(m) - 1))
	}
	return int(m[pos])
}

// ---------------------------------------------------------------------------
// String escaping: printable ASCII except '"' and '\' is written as is; '"' and '\' are
// backslash-escaped; every other code point is written as \uXXXX per UTF-16 code unit
// (uppercase hex); a byte that is not valid UTF-8 (and not a tsgo CESU-8 lone-surrogate
// sentinel) is written as \xHH.

func quote(s string) string {
	var b strings.Builder
	b.Grow(len(s) + 2)
	b.WriteByte('"')
	for i := 0; i < len(s); {
		r, size := stringutil.DecodeJSStringRune(s[i:])
		switch {
		case r == utf8.RuneError && size == 1:
			fmt.Fprintf(&b, "\\x%02X", s[i])
		case r == '"' || r == '\\':
			b.WriteByte('\\')
			b.WriteByte(byte(r))
		case r >= 0x20 && r < 0x7F:
			b.WriteByte(byte(r))
		case r >= 0x10000:
			r1, r2 := stringutil.CodePointToSurrogatePair(r)
			fmt.Fprintf(&b, "\\u%04X\\u%04X", r1, r2)
		default:
			fmt.Fprintf(&b, "\\u%04X", r)
		}
		i += size
	}
	b.WriteByte('"')
	return b.String()
}

func kindName(k ast.Kind) string {
	return strings.TrimPrefix(k.String(), "Kind")
}

func scriptKindName(k core.ScriptKind) string {
	return strings.TrimPrefix(k.String(), "ScriptKind")
}

func boolBit(b bool) int {
	if b {
		return 1
	}
	return 0
}

func sectionHeader(f *parsedFile) string {
	o := f.parseOpts.ExternalModuleIndicatorOptions
	return fmt.Sprintf("==== %s %s jsx=%d force=%d\n", f.fileName, scriptKindName(f.scriptKind), boolBit(o.JSX), boolBit(o.Force))
}

// ---------------------------------------------------------------------------
// Per-case output

// writeCaseDumps parses every file afresh with the parse inputs the Program used and writes
// one file per mode, plus the manifest. Returns the number of bytes written.
func writeCaseDumps(c *testCase, files []*parsedFile) (int64, string) {
	outputs := map[string]*strings.Builder{}
	for mode := range flags.modes {
		if mode == "program" {
			continue // written per configuration by processCase
		}
		outputs[mode] = &strings.Builder{}
	}
	var manifest strings.Builder
	crash := ""
	for _, f := range files {
		manifest.WriteString(fmt.Sprintf("%s\t%s\t%d\t%d\t%d\n", f.fileName, scriptKindName(f.scriptKind),
			boolBit(f.parseOpts.ExternalModuleIndicatorOptions.JSX), boolBit(f.parseOpts.ExternalModuleIndicatorOptions.Force), newPosMap(f.text).at(len(f.text))))
		if msg := dumpFile(f, outputs); msg != "" && crash == "" {
			crash = msg
		}
	}
	var total int64
	write := func(dir string, text string) {
		path := filepath.Join(flags.out, dir, c.suite, c.base+".txt")
		if err := os.WriteFile(path, []byte(text), 0o644); err != nil {
			panic(err)
		}
		total += int64(len(text))
	}
	write("manifest", manifest.String())
	for mode, sb := range outputs {
		write(mode, sb.String())
	}
	return total, crash
}

// dumpFile appends the dumps of one file to every requested mode. A panic in any step is
// recorded in the dumps as "!! crash: ..." and returned.
func dumpFile(f *parsedFile, outputs map[string]*strings.Builder) (crash string) {
	header := sectionHeader(f)
	for _, sb := range outputs {
		sb.WriteString(header)
	}
	pm := newPosMap(f.text)
	defer func() {
		if r := recover(); r != nil {
			crash = firstLine(fmt.Sprintf("%v", r))
			fmt.Fprintf(os.Stderr, "crash dumping %s: %v\n%s\n", f.fileName, r, debug.Stack())
			for _, sb := range outputs {
				sb.WriteString("!! crash: " + quote(crash) + "\n")
			}
		}
	}()

	if sb := outputs["tokens"]; sb != nil {
		dumpTokens(sb, f, pm)
	}
	needTree := outputs["ast"] != nil || outputs["parsediag"] != nil || outputs["bind"] != nil || outputs["parents"] != nil || outputs["format"] != nil
	if !needTree {
		return ""
	}
	file := parser.ParseSourceFile(f.parseOpts, f.text, f.scriptKind)
	if sb := outputs["parsediag"]; sb != nil {
		dumpDiagnostics(sb, "parse", file.Diagnostics(), file, pm)
		dumpDiagnostics(sb, "js", file.JSDiagnostics(), file, pm)
		dumpDiagnostics(sb, "jsdoc", file.JSDocDiagnostics(), file, pm)
	}
	if sb := outputs["format"]; sb != nil {
		dumpFormat(sb, file, pm)
	}
	var preBindFlags map[*ast.Node]ast.NodeFlags
	if sb := outputs["ast"]; sb != nil || outputs["bind"] != nil {
		if sb == nil {
			sb = &strings.Builder{}
		}
		d := &astDumper{file: file, pm: pm, sb: sb, flags: map[*ast.Node]ast.NodeFlags{}}
		d.node(file.AsNode(), 0, false)
		preBindFlags = d.flags
	}
	if sb := outputs["parents"]; sb != nil {
		checkParents(sb, file, pm)
	}
	if sb := outputs["bind"]; sb != nil {
		binder.BindSourceFile(file)
		// Dry run first: it assigns the dump ids (#n) of every symbol, so that the real run can rewrite the
		// process-global ids that tsgo embeds in some internal symbol names (see normalizeName).
		bd := &bindDumper{file: file, pm: pm, sb: &strings.Builder{}, ids: map[*ast.Symbol]int{}, queued: map[*ast.Symbol]bool{}}
		bd.dump(preBindFlags)
		bd.prepareNormalization()
		bd.sb = sb
		bd.dump(preBindFlags)
	}
	return ""
}

// ---------------------------------------------------------------------------
// tokens

func dumpTokens(sb *strings.Builder, f *parsedFile, pm posMap) {
	s := scanner.NewScanner()
	s.SetText(f.text)
	s.SetLanguageVariant(languageVariantOf(f.scriptKind))
	var pending []string
	s.SetOnError(func(message *diagnostics.Message, start, length int, args ...any) {
		text := diagnostics.Localize(locale.Default, message, "", diagnostics.StringifyArgs(args)...)
		pending = append(pending, fmt.Sprintf("  ! %d %d %d %s\n", message.Code(), pm.at(start), pm.at(start+length)-pm.at(start), quote(text)))
	})
	limit := 4*len(f.text) + 16
	for i := 0; ; i++ {
		kind := s.Scan()
		sb.WriteString(kindName(kind))
		sb.WriteString(" ")
		sb.WriteString(strconv.Itoa(pm.at(s.TokenFullStart())))
		sb.WriteString(" ")
		sb.WriteString(strconv.Itoa(pm.at(s.TokenStart())))
		sb.WriteString(" ")
		sb.WriteString(strconv.Itoa(pm.at(s.TokenEnd())))
		sb.WriteString(" ")
		sb.WriteString(strconv.FormatUint(uint64(uint32(s.TokenFlags())), 10))
		if tokenHasValue(kind) {
			sb.WriteString(" ")
			sb.WriteString(quote(s.TokenValue()))
		}
		sb.WriteString("\n")
		for _, p := range pending {
			sb.WriteString(p)
		}
		pending = pending[:0]
		if kind == ast.KindEndOfFile {
			break
		}
		if i > limit {
			sb.WriteString("!! runaway scanner\n")
			break
		}
	}
}

// parser.getLanguageVariant
func languageVariantOf(kind core.ScriptKind) core.LanguageVariant {
	switch kind {
	case core.ScriptKindTSX, core.ScriptKindJSX, core.ScriptKindJS, core.ScriptKindJSON:
		return core.LanguageVariantJSX
	}
	return core.LanguageVariantStandard
}

func tokenHasValue(kind ast.Kind) bool {
	switch {
	case kind == ast.KindIdentifier || kind == ast.KindPrivateIdentifier:
		return true
	case kind >= ast.KindFirstKeyword && kind <= ast.KindLastKeyword:
		return true
	case kind >= ast.KindFirstLiteralToken && kind <= ast.KindLastTemplateToken:
		return true
	}
	return false
}

// ---------------------------------------------------------------------------
// parsediag

func dumpDiagnostics(sb *strings.Builder, group string, diags []*ast.Diagnostic, file *ast.SourceFile, pm posMap) {
	fmt.Fprintf(sb, "%s %d\n", group, len(diags))
	for _, d := range diags {
		writeDiagnostic(sb, "  ", d, file, pm)
	}
}

func writeDiagnostic(sb *strings.Builder, indent string, d *ast.Diagnostic, file *ast.SourceFile, pm posMap) {
	writeDiagnosticLine(sb, indent, "", d, file, pm)
}

// writeDiagnosticLine writes "<indent><prefix><code> <start> <length> <category>[ file=...] <message>", then the
// message chain and the related information, each two spaces deeper than the line.
func writeDiagnosticLine(sb *strings.Builder, indent string, prefix string, d *ast.Diagnostic, file *ast.SourceFile, pm posMap) {
	start := pm.at(d.Pos())
	length := pm.at(d.End()) - start
	where := ""
	if d.File() != nil && d.File() != file {
		where = " file=" + quote(d.File().FileName().AsString())
		dpm := newPosMap(d.File().Text())
		start = dpm.at(d.Pos())
		length = dpm.at(d.End()) - start
	}
	fmt.Fprintf(sb, "%s%s%d %d %d %s%s %s\n", indent, prefix, d.Code(), start, length, d.Category().Name(), where, quote(d.Localize(locale.Default)))
	for _, c := range d.MessageChain() {
		writeChain(sb, indent+"  ", c)
	}
	for _, r := range d.RelatedInformation() {
		writeDiagnosticLine(sb, indent+"  ", "related ", r, file, pm)
	}
}

func writeChain(sb *strings.Builder, indent string, d *ast.Diagnostic) {
	fmt.Fprintf(sb, "%schain %d %s %s\n", indent, d.Code(), d.Category().Name(), quote(d.Localize(locale.Default)))
	for _, c := range d.MessageChain() {
		writeChain(sb, indent+"  ", c)
	}
}

// ---------------------------------------------------------------------------
// ast

type astDumper struct {
	file  *ast.SourceFile
	pm    posMap
	sb    *strings.Builder
	flags map[*ast.Node]ast.NodeFlags // flags before binding, for the bind dump
}

func (d *astDumper) node(n *ast.Node, depth int, isJSDoc bool) {
	d.flags[n] = n.Flags
	sb := d.sb
	for range depth {
		sb.WriteString("  ")
	}
	if isJSDoc {
		sb.WriteString("jsdoc:")
	}
	sb.WriteString(kindName(n.Kind))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(d.pm.at(n.Pos())))
	sb.WriteString(" ")
	sb.WriteString(strconv.Itoa(d.pm.at(n.End())))
	sb.WriteString(" ")
	sb.WriteString(strconv.FormatUint(uint64(uint32(n.Flags)), 10))
	writeAttributes(sb, n)
	sb.WriteString("\n")
	for _, j := range n.JSDoc(d.file) {
		d.node(j, depth+1, true)
	}
	n.ForEachChild(func(c *ast.Node) bool {
		d.node(c, depth+1, false)
		return false
	})
}

// writeAttributes writes the scalar (non-child) data of a node, in a fixed order.
func writeAttributes(sb *strings.Builder, n *ast.Node) {
	switch n.Kind {
	case ast.KindIdentifier, ast.KindPrivateIdentifier,
		ast.KindJSDocText, ast.KindJSDocLink, ast.KindJSDocLinkCode, ast.KindJSDocLinkPlain:
		sb.WriteString(" text=")
		sb.WriteString(quote(n.Text()))
	}
	if lit := n.LiteralLikeData(); lit != nil {
		sb.WriteString(" text=")
		sb.WriteString(quote(lit.Text))
		sb.WriteString(" tokenFlags=")
		sb.WriteString(strconv.FormatUint(uint64(uint32(lit.TokenFlags)), 10))
	}
	if tpl := n.TemplateLiteralLikeData(); tpl != nil {
		sb.WriteString(" rawText=")
		sb.WriteString(quote(tpl.RawText))
		sb.WriteString(" templateFlags=")
		sb.WriteString(strconv.FormatUint(uint64(uint32(tpl.TemplateFlags)), 10))
	}
	kindAttr := func(name string, k ast.Kind) {
		sb.WriteString(" ")
		sb.WriteString(name)
		sb.WriteString("=")
		sb.WriteString(kindName(k))
	}
	boolAttr := func(name string, v bool) {
		if v {
			sb.WriteString(" ")
			sb.WriteString(name)
		}
	}
	switch n.Kind {
	case ast.KindPrefixUnaryExpression:
		kindAttr("operator", n.AsPrefixUnaryExpression().Operator)
	case ast.KindPostfixUnaryExpression:
		kindAttr("operator", n.AsPostfixUnaryExpression().Operator)
	case ast.KindTypeOperator:
		kindAttr("operator", n.AsTypeOperatorNode().Operator)
	case ast.KindHeritageClause:
		kindAttr("token", n.AsHeritageClause().Token)
	case ast.KindImportAttributes:
		kindAttr("token", n.AsImportAttributes().Token)
		boolAttr("multiLine", n.AsImportAttributes().MultiLine)
	case ast.KindMetaProperty:
		kindAttr("keywordToken", n.AsMetaProperty().KeywordToken)
	case ast.KindModuleDeclaration:
		kindAttr("keyword", n.AsModuleDeclaration().Keyword)
	case ast.KindImportClause:
		if k := n.AsImportClause().PhaseModifier; k != ast.KindUnknown {
			kindAttr("phaseModifier", k)
		}
	case ast.KindBlock:
		boolAttr("multiLine", n.AsBlock().MultiLine)
	case ast.KindArrayLiteralExpression:
		boolAttr("multiLine", n.AsArrayLiteralExpression().MultiLine)
	case ast.KindObjectLiteralExpression:
		boolAttr("multiLine", n.AsObjectLiteralExpression().MultiLine)
	case ast.KindExportAssignment:
		boolAttr("isExportEquals", n.AsExportAssignment().IsExportEquals)
	case ast.KindExportSpecifier:
		boolAttr("isTypeOnly", n.AsExportSpecifier().IsTypeOnly)
	case ast.KindImportSpecifier:
		boolAttr("isTypeOnly", n.AsImportSpecifier().IsTypeOnly)
	case ast.KindImportEqualsDeclaration:
		boolAttr("isTypeOnly", n.AsImportEqualsDeclaration().IsTypeOnly)
	case ast.KindExportDeclaration:
		boolAttr("isTypeOnly", n.AsExportDeclaration().IsTypeOnly)
	case ast.KindImportType:
		boolAttr("isTypeOf", n.AsImportTypeNode().IsTypeOf)
	case ast.KindJsxText:
		boolAttr("containsOnlyTriviaWhiteSpaces", n.AsJsxText().ContainsOnlyTriviaWhiteSpaces)
	case ast.KindJSDocTypeLiteral:
		boolAttr("isArrayType", n.AsJSDocTypeLiteral().IsArrayType)
	case ast.KindJSDocParameterTag, ast.KindJSDocPropertyTag:
		tag := n.AsJSDocParameterOrPropertyTag()
		boolAttr("isBracketed", tag.IsBracketed)
		boolAttr("isNameFirst", tag.IsNameFirst)
	}
}

// ---------------------------------------------------------------------------
// bind

type bindDumper struct {
	file *ast.SourceFile
	pm   posMap
	sb   *strings.Builder
	ids  map[*ast.Symbol]int
	// symbols whose details are still to be written, in first-reference order
	queue  []*ast.Symbol
	queued map[*ast.Symbol]bool
	// for normalizeName (nil during the dry run)
	symbolsByID map[ast.SymbolId]*ast.Symbol
	nodesByID   map[ast.NodeId]*ast.Node
}

func (d *bindDumper) prepareNormalization() {
	d.symbolsByID = map[ast.SymbolId]*ast.Symbol{}
	for s := range d.ids {
		d.symbolsByID[ast.GetSymbolId(s)] = s
	}
	d.nodesByID = map[ast.NodeId]*ast.Node{}
	var walk func(n *ast.Node) bool
	walk = func(n *ast.Node) bool {
		d.nodesByID[ast.GetNodeId(n)] = n
		n.ForEachChild(walk)
		return false
	}
	walk(d.file.AsNode())
	d.queue = d.queue[:0]
	d.queued = map[*ast.Symbol]bool{}
}

// normalizeName rewrites the two kinds of binder symbol names that embed process-global ids (which depend on
// what else the process has allocated, so they are not reproducible):
//
//	"\xFE#<symbol id>@<name>"         private names (binder.GetSymbolNameForPrivateIdentifier): the id of the
//	                                   containing class symbol becomes its dump id: "\xFE##<n>@<name>"
//	"\xFE\"<module>\"pattern@<node id>" pattern ambient modules with attributes: the node id of the attributes
//	                                   node becomes "<Kind>@<pos>"
func (d *bindDumper) normalizeName(name string) string {
	if d.symbolsByID == nil {
		return name
	}
	if rest, ok := strings.CutPrefix(name, ast.InternalSymbolNamePrefix+"#"); ok {
		if at := strings.IndexByte(rest, '@'); at > 0 {
			if id, err := strconv.ParseUint(rest[:at], 10, 64); err == nil {
				ref := "#?"
				if s := d.symbolsByID[ast.SymbolId(id)]; s != nil {
					ref = "#" + strconv.Itoa(d.ids[s])
				}
				return ast.InternalSymbolNamePrefix + "#" + ref + rest[at:]
			}
		}
	}
	if strings.HasPrefix(name, ast.InternalSymbolNamePrefix) {
		const marker = "\"pattern@"
		if k := strings.LastIndex(name, marker); k >= 0 {
			if id, err := strconv.ParseUint(name[k+len(marker):], 10, 64); err == nil {
				ref := "?"
				if n := d.nodesByID[ast.NodeId(id)]; n != nil {
					ref = d.ref(n)
				}
				return name[:k+len(marker)] + ref
			}
		}
	}
	return name
}

func (d *bindDumper) ref(n *ast.Node) string {
	if n == nil {
		return "-"
	}
	return kindName(n.Kind) + "@" + strconv.Itoa(d.pm.at(n.Pos()))
}

func (d *bindDumper) symRef(s *ast.Symbol) string {
	if s == nil {
		return "-"
	}
	id, ok := d.ids[s]
	if !ok {
		id = len(d.ids) + 1
		d.ids[s] = id
	}
	if !d.queued[s] {
		d.queued[s] = true
		d.queue = append(d.queue, s)
	}
	return "#" + strconv.Itoa(id)
}

func (d *bindDumper) table(indent string, title string, t ast.SymbolTable) {
	if t.Len() == 0 {
		return
	}
	fmt.Fprintf(d.sb, "%s%s %d\n", indent, title, t.Len())
	for i := range t.Len() {
		fmt.Fprintf(d.sb, "%s  %s %s\n", indent, quote(d.normalizeName(t.KeyAt(i))), d.symRef(t.SymbolAt(i)))
	}
}

func (d *bindDumper) dump(preBindFlags map[*ast.Node]ast.NodeFlags) {
	sb := d.sb
	// Containers and declarations, in preorder (ForEachChild only; JSDoc subtrees are not bound
	// except through reparsed nodes, which are part of the main tree).
	var walk func(n *ast.Node)
	walk = func(n *ast.Node) {
		header := false
		line := func() {
			if !header {
				header = true
				fmt.Fprintf(sb, "node %s\n", d.ref(n))
			}
		}
		if old, ok := preBindFlags[n]; ok && old != n.Flags {
			line()
			fmt.Fprintf(sb, "  flags %d -> %d\n", uint32(old), uint32(n.Flags))
		}
		if s := n.Symbol(); s != nil {
			line()
			fmt.Fprintf(sb, "  symbol %s\n", d.symRef(s))
		}
		if s := n.LocalSymbol(); s != nil {
			line()
			fmt.Fprintf(sb, "  localSymbol %s\n", d.symRef(s))
		}
		if n.LocalsContainerData() != nil {
			if locals := n.Locals(); locals.Len() > 0 {
				line()
				d.table("  ", "locals", locals)
			}
		}
		n.ForEachChild(func(c *ast.Node) bool {
			walk(c)
			return false
		})
	}
	walk(d.file.AsNode())

	// Symbol details, in first-reference order (the queue grows while it is drained).
	for i := 0; i < len(d.queue); i++ {
		s := d.queue[i]
		fmt.Fprintf(sb, "symbol #%d %s flags=%d\n", d.ids[s], quote(d.normalizeName(s.Name())), uint32(s.Flags()))
		decls := s.Declarations()
		var parts []string
		for _, decl := range decls {
			parts = append(parts, d.ref(decl))
		}
		fmt.Fprintf(sb, "  decls [%s]\n", strings.Join(parts, ","))
		if s.ValueDeclaration() != nil {
			fmt.Fprintf(sb, "  value %s\n", d.ref(s.ValueDeclaration()))
		}
		if s.Parent() != nil {
			fmt.Fprintf(sb, "  parent %s\n", d.symRef(s.Parent()))
		}
		if s.ExportSymbol() != nil {
			fmt.Fprintf(sb, "  exportSymbol %s\n", d.symRef(s.ExportSymbol()))
		}
		d.table("  ", "members", s.Members())
		d.table("  ", "exports", s.Exports())
	}

	diags := d.file.BindDiagnostics()
	fmt.Fprintf(sb, "bind %d\n", len(diags))
	for _, diag := range diags {
		writeDiagnostic(sb, "  ", diag, d.file, d.pm)
	}

	(&flowDumper{d: d, ids: map[*ast.FlowNode]int{}}).dump()
}

// ---------------------------------------------------------------------------
// bind: flow graph

type flowDumper struct {
	d     *bindDumper
	ids   map[*ast.FlowNode]int
	queue []*ast.FlowNode // flow nodes in id order; details are written in this order
}

func (f *flowDumper) ref(n *ast.FlowNode) string {
	if n == nil {
		return "-"
	}
	id, ok := f.ids[n]
	if !ok {
		id = len(f.ids) + 1
		f.ids[n] = id
		f.queue = append(f.queue, n)
	}
	return "@" + strconv.Itoa(id)
}

func (f *flowDumper) list(l *ast.FlowList) string {
	var parts []string
	for ; l != nil; l = l.Next {
		parts = append(parts, f.ref(l.Flow))
	}
	return "[" + strings.Join(parts, ",") + "]"
}

// returnFlowNode reads the ReturnFlowNode field of the four kinds that have one (binder.setReturnFlowNode).
func returnFlowNode(n *ast.Node) *ast.FlowNode {
	switch n.Kind {
	case ast.KindConstructor:
		return n.AsConstructorDeclaration().ReturnFlowNode
	case ast.KindFunctionDeclaration:
		return n.AsFunctionDeclaration().ReturnFlowNode
	case ast.KindFunctionExpression:
		return n.AsFunctionExpression().ReturnFlowNode
	case ast.KindClassStaticBlockDeclaration:
		return n.AsClassStaticBlockDeclaration().ReturnFlowNode
	}
	return nil
}

// dump writes the flow graph: first every node (preorder over ForEachChild) with a non-nil flow field, then every
// flow node reachable from those fields, in id order. Ids (@1, @2, ...) are assigned on first reference, left to
// right: the node lines first, then the detail lines, which append newly referenced flow nodes to the queue.
func (f *flowDumper) dump() {
	var refs, details strings.Builder
	refCount := 0
	var walk func(n *ast.Node)
	walk = func(n *ast.Node) {
		var flow, end, ret, fall *ast.FlowNode
		if data := n.FlowNodeData(); data != nil {
			flow = data.FlowNode
		}
		if data := n.BodyData(); data != nil {
			end = data.EndFlowNode
		}
		ret = returnFlowNode(n)
		if data := n.CaseOrDefaultClauseData(); data != nil {
			fall = data.FallthroughFlowNode
		}
		if flow != nil || end != nil || ret != nil || fall != nil {
			refCount++
			refs.WriteString("  ")
			refs.WriteString(f.d.ref(n))
			refs.WriteString(" ")
			refs.WriteString(f.ref(flow))
			if end != nil {
				refs.WriteString(" end=" + f.ref(end))
			}
			if ret != nil {
				refs.WriteString(" return=" + f.ref(ret))
			}
			if fall != nil {
				refs.WriteString(" fallthrough=" + f.ref(fall))
			}
			refs.WriteString("\n")
		}
		n.ForEachChild(func(c *ast.Node) bool {
			walk(c)
			return false
		})
	}
	walk(f.d.file.AsNode())

	for i := 0; i < len(f.queue); i++ {
		n := f.queue[i]
		details.WriteString("@" + strconv.Itoa(i+1) + " " + strconv.FormatUint(uint64(uint32(n.Flags)), 10) + " ")
		switch {
		case n.Node == nil:
			details.WriteString("-")
		case n.Flags&ast.FlowFlagsSwitchClause != 0:
			data := n.Node.AsFlowSwitchClauseData()
			details.WriteString(f.d.ref(data.SwitchStatement) + "/" + strconv.Itoa(int(data.ClauseStart)) + "-" + strconv.Itoa(int(data.ClauseEnd)))
		case n.Flags&ast.FlowFlagsReduceLabel != 0:
			data := n.Node.AsFlowReduceLabelData()
			details.WriteString("reduce:" + f.ref(data.Target))
			details.WriteString(f.list(data.Antecedents))
		default:
			details.WriteString(f.d.ref(n.Node))
		}
		details.WriteString(" " + f.ref(n.Antecedent))
		if n.Antecedents != nil {
			details.WriteString(" " + f.list(n.Antecedents))
		}
		details.WriteString("\n")
	}

	fmt.Fprintf(f.d.sb, "flow %d %d\n", refCount, len(f.queue))
	f.d.sb.WriteString(refs.String())
	f.d.sb.WriteString(details.String())
}

// ---------------------------------------------------------------------------
// bundled libs (suite "libs")

func dumpBundledLibs() (int, int64) {
	fsys := bundled.WrapFS(vfstest.FromMap(map[string]string{}, tspath.CaseSensitive))
	var total int64
	for mode := range flags.modes {
		if err := os.MkdirAll(filepath.Join(flags.out, mode, "libs"), 0o755); err != nil {
			panic(err)
		}
	}
	if err := os.MkdirAll(filepath.Join(flags.out, "manifest", "libs"), 0o755); err != nil {
		panic(err)
	}
	n := 0
	for _, name := range bundled.LibNames {
		fileName := bundled.LibPath().ResolveFile(name)
		text, ok := fsys.ReadFile(fileName)
		if !ok {
			panic("missing bundled lib " + name)
		}
		f := &parsedFile{
			fileName:   fileName.AsString(),
			scriptKind: core.ScriptKindTS,
			parseOpts: ast.SourceFileParseOptions{
				FileName: fileName,
				PathKey:  tspath.CaseSensitive.PathKey(tspath.RootedPath(fileName)),
			},
			text: text,
		}
		b, _ := writeCaseDumps(&testCase{suite: "libs", base: name}, []*parsedFile{f})
		total += b
		n++
	}
	return n, total
}

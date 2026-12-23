package main

import (
	"fmt"
	"go/ast"
	"go/constant"
	"go/token"
	"go/types"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"unicode"
	"unicode/utf8"
)

const (
	lsprotoPath    = modulePath + "lsp/lsproto"
	lsutilPath     = modulePath + "ls/lsutil"
	corePath       = modulePath + "core"
	mapperTestPath = modulePath + "testutil/contentmappertest"
	tspathPath     = modulePath + "tspath"
)

// staticClasses says which C# class holds the functions and variables of a Go package.
var staticClasses = map[string]string{
	fourslashPath:                          "FourslashTest",
	utilPath:                               "Util",
	mapperTestPath:                         "ContentMapperTest",
	modulePath + "ls":                      "Ls",
	modulePath + "ls/lsconv":               "LsConvUtil",
	modulePath + "tspath":                  "TsPathUtil",
	"strings":                              "Strings",
	"strconv":                              "Strconv",
	"fmt":                                  "Fmt",
	"gotest.tools/v3/assert":               "Assert",
	corePath:                               "Go",
	"slices":                               "Go",
	modulePath + "testutil/stringtestutil": "Go",
}

// typePackages are the packages whose types have the same name in C#.
var typePackages = []string{fourslashPath, lsprotoPath, lsutilPath, corePath}

// valueStructs are the lsproto structs that are structs in C# too. The unions are found by their form.
var valueStructs = []string{"Position", "Range", "Location", "TextDocumentIdentifier", "Color", "PreviousResultId",
	"VersionedTextDocumentIdentifier", "OptionalVersionedTextDocumentIdentifier"}

var csharpKeywords = strings.Fields(`abstract as base bool break byte case catch char checked class const continue decimal
	default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int
	interface internal is lock long namespace new null object operator out override params private protected public readonly
	ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong
	unchecked unsafe ushort using virtual void volatile while`)

type test struct {
	name    string
	file    string
	methods []string
	skipped bool
	skip    string
}

// emitter writes C#. It panics with a failure where it meets something that it does not know.
type emitter struct {
	*loader
	pkg       *types.Package
	b         strings.Builder
	indent    int
	records   map[string]string // the structs that tests declare: their Go type to a C# record
	recordDef []string
	calls     map[types.Object][]types.Object // which harness methods and helpers a function uses
	function  types.Object
	done      map[types.Object]string // the second result of NewFourslash to the test that it ends
	depth     int                     // of blocks inside the current function or closure
	temp      int
	record    string // the base name of records
}

type failure struct {
	pos     token.Pos
	message string
}

func (e *emitter) fail(node ast.Node, format string, args ...any) {
	panic(failure{node.Pos(), fmt.Sprintf(format, args...)})
}

func (e *emitter) line(format string, args ...any) {
	e.b.WriteString(strings.Repeat("    ", e.indent))
	if len(args) == 0 {
		e.b.WriteString(format)
	} else {
		fmt.Fprintf(&e.b, format, args...)
	}
	e.b.WriteByte('\n')
}

func (e *emitter) source(node ast.Node) string {
	p := e.fset.Position(node.Pos())
	return filepath.Base(p.Filename) + ":" + strconv.Itoa(p.Line)
}

// ---- declarations ----

func (e *emitter) file(name string, file *ast.File, handwritten map[string]bool) (tests []test, err error) {
	defer func() {
		if r := recover(); r != nil {
			f, ok := r.(failure)
			if !ok {
				panic(r)
			}
			err = fmt.Errorf("%s: %s", e.fset.Position(f.pos), f.message)
		}
	}()
	for _, decl := range file.Decls {
		switch decl := decl.(type) {
		case *ast.GenDecl:
			if decl.Tok != token.IMPORT {
				e.b.WriteByte('\n')
			}
			switch decl.Tok {
			case token.IMPORT:
			case token.CONST:
				for _, spec := range decl.Specs {
					spec := spec.(*ast.ValueSpec)
					for _, name := range spec.Names {
						obj := e.info.Defs[name].(*types.Const)
						e.line("private const %s %s = %s;", e.csType(name, types.Default(obj.Type())), id(name.Name), e.literal(name, obj.Val()))
					}
				}
			case token.VAR:
				for _, spec := range decl.Specs {
					spec := spec.(*ast.ValueSpec)
					if len(spec.Names) != 1 || len(spec.Values) != 1 {
						e.fail(spec, "a variable without a value")
					}
					e.line("internal static readonly %s %s = %s;", e.csType(spec, e.info.Defs[spec.Names[0]].Type()), id(spec.Names[0].Name), e.expr(spec.Values[0]))
				}
			default:
				e.fail(decl, "declaration of a %s", decl.Tok)
			}
		case *ast.FuncDecl:
			if decl.Recv != nil {
				e.fail(decl, "a method")
			}
			e.function = e.info.Defs[decl.Name]
			e.record = decl.Name.Name
			signature := e.function.Type().(*types.Signature)
			isTest := strings.HasPrefix(decl.Name.Name, "Test") && signature.Params().Len() == 1 && isTestingT(signature.Params().At(0).Type())
			if isTest {
				t := test{name: decl.Name.Name, file: name}
				t.skipped, t.skip = e.skipOf(decl.Body)
				tests = append(tests, t)
			}
			if handwritten[decl.Name.Name] {
				// Its C# is in the hand-written part of the class. What it uses still counts for the table.
				e.recordUses(decl.Body)
				continue
			}
			modifier := "private"
			if isTest || decl.Name.IsExported() {
				modifier = "internal"
			}
			e.renameShadows(decl)
			e.b.WriteByte('\n')
			e.line("// %s", e.source(decl))
			e.line("%s static %s %s(%s)", modifier, e.resultType(decl, signature), id(decl.Name.Name), e.params(decl, signature))
			e.function = e.info.Defs[decl.Name]
			e.body(decl.Body)
		}
	}
	return tests, nil
}

// skipOf finds `t.Skip()` among the first statements of a test.
func (e *emitter) skipOf(body *ast.BlockStmt) (bool, string) {
	for _, stmt := range body.List {
		if call := e.testingCall(stmt, "Skip"); call != nil {
			if len(call.Args) == 0 {
				return true, "skipped upstream"
			}
			return true, constant.StringVal(e.info.Types[call.Args[0]].Value)
		}
		if e.testingCall(stmt, "Parallel") == nil {
			return false, ""
		}
	}
	return false, ""
}

func (e *emitter) testingCall(stmt ast.Stmt, name string) *ast.CallExpr {
	if stmt, ok := stmt.(*ast.ExprStmt); ok {
		if call, ok := stmt.X.(*ast.CallExpr); ok {
			if sel, ok := call.Fun.(*ast.SelectorExpr); ok && sel.Sel.Name == name && isTestingT(e.info.TypeOf(sel.X)) {
				return call
			}
		}
	}
	return nil
}

func (e *emitter) recordUses(node ast.Node) {
	ast.Inspect(node, func(n ast.Node) bool {
		if name, ok := n.(*ast.Ident); ok {
			e.use(e.info.Uses[name])
		}
		return true
	})
}

func (e *emitter) use(obj types.Object) {
	if f, ok := obj.(*types.Func); ok && f.Pkg() != nil {
		recv := f.Signature().Recv()
		if f.Pkg().Path() == fourslashPath && recv != nil && strings.HasSuffix(recv.Type().String(), ".FourslashTest") || f.Pkg() == e.pkg {
			if !slices.Contains(e.calls[e.function], obj) {
				e.calls[e.function] = append(e.calls[e.function], obj)
			}
		}
	}
}

// methodsOf are the harness methods that a test calls, by itself or through a helper.
func (e *emitter) methodsOf(f types.Object, seen map[types.Object]bool) []string {
	var result []string
	for _, callee := range e.calls[f] {
		if seen[callee] {
			continue
		}
		seen[callee] = true
		if callee.Pkg() == e.pkg {
			result = append(result, e.methodsOf(callee, seen)...)
		} else {
			result = append(result, callee.Name())
		}
	}
	return result
}

func (e *emitter) params(node ast.Node, signature *types.Signature) string {
	parts := make([]string, 0, signature.Params().Len())
	for i := range signature.Params().Len() {
		p := signature.Params().At(i)
		text := e.csType(node, p.Type()) + " " + id(p.Name())
		if p.Name() == "" || p.Name() == "_" {
			text = e.csType(node, p.Type()) + " _" + strconv.Itoa(i)
		}
		if signature.Variadic() && i == signature.Params().Len()-1 {
			text = "params " + text
		}
		parts = append(parts, text)
	}
	return strings.Join(parts, ", ")
}

func (e *emitter) resultType(node ast.Node, signature *types.Signature) string {
	switch {
	case signature.Results().Len() == 0:
		return "void"
	case signature.Results().Len() == 1:
		return e.csType(node, signature.Results().At(0).Type())
	case isNewFourslash(signature.Results()):
		return "FourslashTest"
	}
	e.fail(node, "a function with results %s", signature.Results())
	return ""
}

// isNewFourslash recognizes (*FourslashTest, func()). In C# the second is the test's Dispose.
func isNewFourslash(t types.Type) bool {
	tuple, ok := t.(*types.Tuple)
	return ok && tuple.Len() == 2 && strings.HasSuffix(tuple.At(0).Type().String(), "fourslash.FourslashTest") && tuple.At(1).Type().String() == "func()"
}

func isTestingT(t types.Type) bool { return t != nil && t.String() == "*testing.T" }

// ---- types ----

func (e *emitter) csType(node ast.Node, t types.Type) string {
	switch t := t.(type) {
	case *types.Alias:
		if _, ok := t.Underlying().(*types.Interface); ok {
			return "object"
		}
		if t.Obj().Pkg() != nil && t.Obj().Pkg().Path() == lsprotoPath {
			return t.Obj().Name()
		}
		return e.csType(node, types.Unalias(t))
	case *types.Basic:
		switch t.Kind() {
		case types.String, types.UntypedString:
			return "string"
		case types.Bool, types.UntypedBool:
			return "bool"
		case types.Int, types.Int32, types.UntypedInt:
			return "int"
		case types.Uint32:
			return "uint"
		}
	case *types.Pointer:
		elem := e.csType(node, t.Elem())
		if e.isValueType(t.Elem()) {
			return elem + "?"
		}
		return elem
	case *types.Slice:
		return e.csType(node, t.Elem()) + "[]"
	case *types.Map:
		return "Dictionary<" + e.csType(node, t.Key()) + ", " + e.csType(node, t.Elem()) + ">"
	case *types.Interface:
		return "object"
	case *types.Struct:
		if t.NumFields() == 0 {
			return "object"
		}
		return e.recordOf(node, t, "Case")
	case *types.Signature:
		if t.Results().Len() == 0 && t.Params().Len() == 0 {
			return "Action"
		}
	case *types.Named:
		obj := t.Obj()
		if obj.Pkg() == nil {
			break
		}
		if isTestingT(types.NewPointer(t)) {
			return "T"
		}
		if obj.Pkg() == e.pkg {
			return e.recordOf(node, t, obj.Name())
		}
		if _, ok := t.Underlying().(*types.Interface); ok && obj.Name() != "MarkerOrRange" {
			return "object"
		}
		if obj.Pkg().Path() == "strings" {
			return "Strings." + obj.Name()
		}
		if t.TypeArgs().Len() == 0 && slices.Contains(typePackages, obj.Pkg().Path()) {
			return obj.Name()
		}
	}
	e.fail(node, "the type %s", t)
	return ""
}

// isValueType tells whether the C# form of a Go type is a value type, so that a pointer to it is a Nullable.
func (e *emitter) isValueType(t types.Type) bool {
	switch u := t.Underlying().(type) {
	case *types.Basic:
		if u.Kind() != types.String {
			return true
		}
		named, ok := types.Unalias(t).(*types.Named)
		return ok && named.Obj().Pkg().Path() == lsprotoPath
	case *types.Struct:
		named, ok := types.Unalias(t).(*types.Named)
		return ok && named.Obj().Pkg().Path() == lsprotoPath && (slices.Contains(valueStructs, named.Obj().Name()) || isUnion(u))
	}
	return false
}

// isUnion tells whether a struct of lsproto is a union: nothing but pointers, none of which has a JSON name.
func isUnion(s *types.Struct) bool {
	for i := range s.NumFields() {
		if _, ok := s.Field(i).Type().(*types.Pointer); !ok || s.Tag(i) != "" {
			return false
		}
	}
	return s.NumFields() > 0
}

// recordOf declares a C# class for a struct that a test declares.
func (e *emitter) recordOf(node ast.Node, t types.Type, name string) string {
	s, ok := t.Underlying().(*types.Struct)
	if !ok {
		e.fail(node, "the local type %s", t)
	}
	key := types.TypeString(t, nil) + "\x00" + types.TypeString(s, nil) + "\x00" + e.record
	if known, ok := e.records[key]; ok {
		return known
	}
	cs := e.record + "_" + name
	for i := 2; slices.ContainsFunc(e.recordDef, func(d string) bool { return strings.Contains(d, " "+cs+"\n") }); i++ {
		cs = e.record + "_" + name + strconv.Itoa(i)
	}
	e.records[key] = cs
	e.recordDef = append(e.recordDef, "")
	index := len(e.recordDef) - 1
	var b strings.Builder
	fmt.Fprintf(&b, "    private sealed class %s\n    {\n", cs)
	for i := range s.NumFields() {
		f := s.Field(i)
		initial := ""
		if zero := e.zero(node, f.Type()); zero != "default" {
			initial = " = " + zero + ";"
		}
		fmt.Fprintf(&b, "        public %s %s { get; init; }%s\n", e.csType(node, f.Type()), id(f.Name()), initial)
	}
	b.WriteString("    }\n")
	e.recordDef[index] = b.String()
	return cs
}

func (e *emitter) zero(node ast.Node, t types.Type) string {
	switch u := t.Underlying().(type) {
	case *types.Basic:
		if _, ok := types.Unalias(t).(*types.Basic); ok && u.Kind() == types.String {
			return `""`
		}
	case *types.Struct:
		if !e.isValueType(t) {
			return "new " + e.csType(node, t) + "()"
		}
	}
	return "default"
}

// renameShadows gives a variable a name of its own if a block around it has one with the same name, before or after it: C#
// does not allow that, except in a closure. It changes the identifiers of the tree.
func (e *emitter) renameShadows(f *ast.FuncDecl) {
	functions := map[*types.Scope]bool{nil: true}
	renamed := map[types.Object]string{}
	ast.Inspect(f, func(n ast.Node) bool {
		if closure, ok := n.(*ast.FuncType); ok {
			functions[e.info.Scopes[closure]] = true
		}
		name, ok := n.(*ast.Ident)
		if !ok {
			return true
		}
		obj := e.info.Defs[name]
		if v, ok := obj.(*types.Var); !ok || v.IsField() || v.Name() == "_" {
			return true
		}
		depth := 1
		for scope := obj.Parent(); !functions[scope]; {
			scope = scope.Parent()
			if scope.Lookup(obj.Name()) != nil {
				depth++
			}
		}
		if depth > 1 {
			renamed[obj] = obj.Name() + "_" + strconv.Itoa(depth)
		}
		return true
	})
	if len(renamed) == 0 {
		return
	}
	ast.Inspect(f, func(n ast.Node) bool {
		if name, ok := n.(*ast.Ident); ok {
			obj := e.info.Defs[name]
			if obj == nil {
				obj = e.info.Uses[name]
			}
			if to, ok := renamed[obj]; ok {
				name.Name = to
			}
		}
		return true
	})
}

// ---- statements ----

func (e *emitter) body(block *ast.BlockStmt) {
	depth := e.depth
	e.depth = 0
	e.block(block)
	e.depth = depth
}

func (e *emitter) block(block *ast.BlockStmt) {
	e.line("{")
	e.indent++
	e.depth++
	e.statements(block.List)
	e.depth--
	e.indent--
	e.line("}")
}

func (e *emitter) statements(list []ast.Stmt) {
	for i, stmt := range list {
		if i > 0 {
			if start, end := e.fset.Position(stmt.Pos()).Line, e.fset.Position(list[i-1].End()).Line; start > end+1 {
				e.b.WriteByte('\n')
			}
		}
		e.stmt(stmt)
	}
}

func (e *emitter) stmt(stmt ast.Stmt) {
	switch stmt := stmt.(type) {
	case *ast.ExprStmt:
		if e.testingCall(stmt, "Parallel") != nil || e.testingCall(stmt, "Helper") != nil {
			return
		}
		if e.testingCall(stmt, "Skip") != nil {
			// The table has it, and the runner does not call the test unless asked to.
			return
		}
		if call, ok := stmt.X.(*ast.CallExpr); ok {
			if name, ok := call.Fun.(*ast.Ident); ok && e.done[e.info.Uses[name]] != "" {
				e.line("%s.Dispose();", e.done[e.info.Uses[name]])
				return
			}
		}
		e.line("%s;", e.expr(stmt.X))
	case *ast.DeferStmt:
		e.deferred(stmt)
	case *ast.AssignStmt:
		e.assign(stmt)
	case *ast.IncDecStmt:
		e.line("%s%s;", e.expr(stmt.X), stmt.Tok)
	case *ast.DeclStmt:
		e.localDecl(stmt.Decl.(*ast.GenDecl))
	case *ast.ReturnStmt:
		switch len(stmt.Results) {
		case 0:
			e.line("return;")
		case 1:
			e.line("return %s;", e.expr(stmt.Results[0]))
		default:
			e.fail(stmt, "several results")
		}
	case *ast.BranchStmt:
		if stmt.Label != nil || stmt.Tok != token.CONTINUE && stmt.Tok != token.BREAK {
			e.fail(stmt, "%s", stmt.Tok)
		}
		e.line("%s;", stmt.Tok)
	case *ast.BlockStmt:
		e.block(stmt)
	case *ast.IfStmt:
		e.ifStmt(stmt)
	case *ast.ForStmt:
		e.forStmt(stmt)
	case *ast.RangeStmt:
		e.rangeStmt(stmt)
	default:
		e.fail(stmt, "a statement %T", stmt)
	}
}

func (e *emitter) deferred(stmt *ast.DeferStmt) {
	if sel, ok := stmt.Call.Fun.(*ast.SelectorExpr); ok && e.info.Uses[sel.Sel].Pkg().Path() == modulePath+"testutil" && sel.Sel.Name == "RecoverAndFail" {
		return // the runner reports exceptions
	}
	if name, ok := stmt.Call.Fun.(*ast.Ident); ok && e.done[e.info.Uses[name]] != "" {
		return // see assign. In a block the test ends with the block in C#, with the function in Go; that is the same to it.
	}
	if e.depth != 1 || len(stmt.Call.Args) != 0 {
		e.fail(stmt, "defer inside a block or with arguments")
	}
	e.temp++
	e.line("using var deferred%d = new Deferred(%s);", e.temp, e.expr(stmt.Call.Fun))
}

func (e *emitter) ifStmt(stmt *ast.IfStmt) {
	if stmt.Init != nil {
		e.fail(stmt, "if with a statement")
	}
	e.line("if (%s)", e.expr(stmt.Cond))
	e.block(stmt.Body)
	if stmt.Else != nil {
		e.line("else")
		if block, ok := stmt.Else.(*ast.BlockStmt); ok {
			e.block(block)
		} else {
			e.line("{")
			e.indent++
			e.stmt(stmt.Else)
			e.indent--
			e.line("}")
		}
	}
}

func (e *emitter) forStmt(stmt *ast.ForStmt) {
	if stmt.Init != nil || stmt.Post != nil || stmt.Cond == nil {
		e.fail(stmt, "for with three parts")
	}
	e.line("while (%s)", e.expr(stmt.Cond))
	e.block(stmt.Body)
}

func (e *emitter) rangeStmt(stmt *ast.RangeStmt) {
	if stmt.Tok != token.DEFINE && stmt.Tok != token.ILLEGAL {
		e.fail(stmt, "range with an assignment")
	}
	name := func(x ast.Expr) string {
		if x == nil || x.(*ast.Ident).Name == "_" {
			return ""
		}
		return id(x.(*ast.Ident).Name)
	}
	key, value := name(stmt.Key), name(stmt.Value)
	of := e.info.TypeOf(stmt.X)
	switch t := of.Underlying().(type) {
	case *types.Basic:
		if t.Info()&types.IsInteger == 0 {
			e.fail(stmt, "range over %s", of)
		}
		if key == "" {
			e.temp++
			key = "i" + strconv.Itoa(e.temp)
		}
		e.line("for (int %s = 0; %s < %s; %s++)", key, key, e.expr(stmt.X), key)
		e.block(stmt.Body)
	case *types.Slice:
		if key == "" {
			e.line("foreach (%s %s in %s)", e.csType(stmt, t.Elem()), value, e.expr(stmt.X))
			e.block(stmt.Body)
			return
		}
		if value == "" {
			e.line("for (int %s = 0; %s < %s.Length; %s++)", key, key, e.expr(stmt.X), key)
			e.block(stmt.Body)
			return
		}
		e.line("foreach ((int %s, %s %s) in Go.Enumerate(%s))", key, e.csType(stmt, t.Elem()), value, e.expr(stmt.X))
		e.block(stmt.Body)
	case *types.Map:
		if key == "" || value == "" {
			e.fail(stmt, "range over a part of a map")
		}
		e.line("foreach ((%s %s, %s %s) in %s)", e.csType(stmt, t.Key()), key, e.csType(stmt, t.Elem()), value, e.expr(stmt.X))
		e.block(stmt.Body)
	default:
		e.fail(stmt, "range over %s", of)
	}
}

func (e *emitter) localDecl(decl *ast.GenDecl) {
	for _, spec := range decl.Specs {
		switch spec := spec.(type) {
		case *ast.TypeSpec:
			// Declared by its first use.
		case *ast.ValueSpec:
			for i, name := range spec.Names {
				obj := e.info.Defs[name]
				cs := e.csType(name, types.Default(obj.Type()))
				switch {
				case decl.Tok == token.CONST && isLarge(obj.(*types.Const).Val()):
					e.line("%s %s = %s;", cs, id(name.Name), largeString(constant.StringVal(obj.(*types.Const).Val())))
				case decl.Tok == token.CONST:
					e.line("const %s %s = %s;", cs, id(name.Name), e.literal(name, obj.(*types.Const).Val()))
				case i < len(spec.Values):
					e.line("%s %s = %s;", cs, id(name.Name), e.expr(spec.Values[i]))
				case strings.HasSuffix(cs, "[]"): // append and range work on a nil slice
					e.line("%s %s = [];", cs, id(name.Name))
				default:
					e.line("%s %s = %s;", cs, id(name.Name), e.zero(name, obj.Type()))
				}
			}
		}
	}
}

func (e *emitter) assign(stmt *ast.AssignStmt) {
	if len(stmt.Lhs) == 2 && len(stmt.Rhs) == 1 && isNewFourslash(e.info.TypeOf(stmt.Rhs[0])) {
		if stmt.Tok != token.DEFINE {
			e.fail(stmt, "a second test in the same variable")
		}
		e.done[e.info.Defs[stmt.Lhs[1].(*ast.Ident)]] = id(stmt.Lhs[0].(*ast.Ident).Name)
		e.line("using FourslashTest %s = %s;", id(stmt.Lhs[0].(*ast.Ident).Name), e.expr(stmt.Rhs[0]))
		return
	}
	if len(stmt.Lhs) != len(stmt.Rhs) {
		e.fail(stmt, "assignment of several results")
	}
	if len(stmt.Lhs) != 1 && stmt.Tok != token.DEFINE {
		e.fail(stmt, "assignment of several values")
	}
	for i, lhs := range stmt.Lhs {
		rhs := stmt.Rhs[i]
		e.checkCopy(rhs)
		if name, ok := lhs.(*ast.Ident); ok {
			if name.Name == "_" {
				e.line("_ = %s;", e.expr(rhs))
				continue
			}
			if obj := e.info.Defs[name]; obj != nil {
				if f, ok := rhs.(*ast.FuncLit); ok {
					signature := obj.Type().(*types.Signature)
					e.line("%s %s(%s)", e.resultType(f, signature), id(name.Name), e.params(f, signature))
					e.body(f.Body)
					continue
				}
				e.line("%s %s = %s;", e.csType(name, obj.Type()), id(name.Name), e.expr(rhs))
				continue
			}
		}
		if base, path := e.recordPath(lhs); path != nil {
			if stmt.Tok != token.ASSIGN {
				e.fail(stmt, "%s", stmt.Tok)
			}
			e.line("%s = %s;", base, withPath(base, path, e.expr(rhs)))
			continue
		}
		e.line("%s %s %s;", e.expr(lhs), stmt.Tok, e.expr(rhs))
	}
}

// checkCopy fails where Go copies a struct that is a class in C#. User preferences are immutable, so they may be shared.
func (e *emitter) checkCopy(x ast.Expr) {
	t := e.info.TypeOf(x)
	if s, ok := t.Underlying().(*types.Struct); !ok || s.NumFields() == 0 || e.isValueType(t) || e.isRecord(t) {
		return
	}
	switch ast.Unparen(x).(type) {
	case *ast.CompositeLit, *ast.CallExpr:
	default:
		e.fail(x, "a copy of a struct %s", t)
	}
}

func (e *emitter) isRecord(t types.Type) bool {
	if p, ok := t.Underlying().(*types.Pointer); ok {
		t = p.Elem()
	}
	named, ok := types.Unalias(t).(*types.Named)
	if !ok || named.Obj().Pkg() == nil || named.Obj().Pkg().Path() != lsutilPath {
		return false
	}
	_, ok = named.Underlying().(*types.Struct)
	return ok
}

// recordPath takes apart a.b.c where a is a variable that holds preferences.
func (e *emitter) recordPath(x ast.Expr) (string, []string) {
	sel, ok := x.(*ast.SelectorExpr)
	if !ok || !e.isRecord(e.info.TypeOf(sel.X)) {
		return "", nil
	}
	base, path := e.recordPath(sel.X)
	if path == nil {
		base = e.expr(sel.X)
	}
	return base, append(path, e.fieldPath(sel)...)
}

func withPath(base string, path []string, value string) string {
	if len(path) == 1 {
		return base + " with { " + path[0] + " = " + value + " }"
	}
	return base + " with { " + path[0] + " = " + withPath(base+"."+path[0], path[1:], value) + " }"
}

// fieldPath are the names from the operand of a selector to its field, with the embedded structs in between.
func (e *emitter) fieldPath(sel *ast.SelectorExpr) []string {
	selection := e.info.Selections[sel]
	return fieldNames(selection.Recv(), selection.Index())
}

func fieldNames(t types.Type, index []int) []string {
	var names []string
	for _, i := range index {
		if p, ok := t.Underlying().(*types.Pointer); ok {
			t = p.Elem()
		}
		f := t.Underlying().(*types.Struct).Field(i)
		t = f.Type()
		if f.Name() != "EditorSettings" { // is part of FormatCodeSettings in C#
			names = append(names, id(f.Name()))
		}
	}
	return names
}

// ---- expressions ----

func (e *emitter) expr(x ast.Expr) string {
	tv := e.info.Types[x]
	if tv.Value != nil {
		if s, ok := e.constant(x, tv); ok {
			return s
		}
	}
	if tv.IsNil() {
		return "null"
	}
	switch x := x.(type) {
	case *ast.ParenExpr:
		return "(" + e.expr(x.X) + ")"
	case *ast.Ident:
		return e.name(x, x)
	case *ast.SelectorExpr:
		selection := e.info.Selections[x]
		if selection == nil {
			return e.name(x, x.Sel)
		}
		if selection.Kind() != types.FieldVal {
			e.use(selection.Obj())
			return e.operand(x.X) + "." + id(x.Sel.Name)
		}
		return e.operand(x.X) + "." + strings.Join(e.fieldPath(x), ".")
	case *ast.BasicLit:
		return e.literal(x, tv.Value)
	case *ast.CompositeLit:
		return e.composite(x)
	case *ast.UnaryExpr:
		switch x.Op {
		case token.AND:
			return e.expr(x.X)
		case token.NOT, token.SUB:
			return x.Op.String() + e.expr(x.X)
		}
	case *ast.StarExpr:
		if e.isValueType(tv.Type) {
			return e.expr(x.X) + ".Value"
		}
		return e.expr(x.X)
	case *ast.BinaryExpr:
		if x.Op == token.EQL && !e.info.Types[x.Y].IsNil() && types.IsInterface(e.info.TypeOf(x.X)) != types.IsInterface(e.info.TypeOf(x.Y)) {
			return "Equals(" + e.expr(x.X) + ", " + e.expr(x.Y) + ")"
		}
		switch x.Op {
		case token.ADD, token.SUB, token.MUL, token.QUO, token.REM, token.LSS, token.GTR, token.LEQ, token.GEQ,
			token.EQL, token.NEQ, token.LAND, token.LOR:
			return e.expr(x.X) + " " + x.Op.String() + " " + e.expr(x.Y)
		}
	case *ast.CallExpr:
		return e.call(x)
	case *ast.IndexExpr:
		return e.operand(x.X) + "[" + e.expr(x.Index) + "]"
	case *ast.SliceExpr:
		if x.Slice3 {
			break
		}
		low, high := "", ""
		if x.Low != nil {
			low = e.expr(x.Low)
		}
		if x.High != nil {
			high = e.expr(x.High)
		}
		return e.operand(x.X) + "[" + low + ".." + high + "]"
	case *ast.TypeAssertExpr:
		return "((" + e.csType(x, tv.Type) + ")" + e.expr(x.X) + ")"
	case *ast.FuncLit:
		return e.closure(x)
	}
	e.fail(x, "an expression %T", x)
	return ""
}

func (e *emitter) operand(x ast.Expr) string {
	s := e.expr(x)
	if star, ok := x.(*ast.StarExpr); ok {
		return e.operand(star.X)
	}
	if t, ok := e.info.TypeOf(x).Underlying().(*types.Pointer); ok && e.isValueType(t.Elem()) {
		return s + ".Value"
	}
	return s
}

func (e *emitter) name(x ast.Expr, name *ast.Ident) string {
	obj := e.info.Uses[name]
	if obj == nil {
		obj = e.info.Defs[name]
	}
	e.use(obj)
	if obj.Pkg() == nil || obj.Pkg() == e.pkg || obj.Parent() != obj.Pkg().Scope() {
		if obj.Pkg() == nil && obj.Name() != "nil" {
			e.fail(x, "the name %s", name.Name)
		}
		return id(name.Name)
	}
	switch obj.(type) {
	case *types.Func, *types.Var:
		if class, ok := staticClasses[obj.Pkg().Path()]; ok {
			if class == obj.Name() { // assert.Assert: a C# class cannot have a member with its own name
				return class + ".True"
			}
			return class + "." + obj.Name()
		}
	}
	e.fail(x, "the name %s.%s", obj.Pkg().Path(), name.Name)
	return ""
}

// constant writes a constant expression: by name if it is one of ours or an enum value, else by its value.
func (e *emitter) constant(x ast.Expr, tv types.TypeAndValue) (string, bool) {
	inner := ast.Unparen(x)
	if name, ok := inner.(*ast.Ident); ok {
		if obj := e.info.Uses[name]; obj != nil && obj.Pkg() == e.pkg {
			return id(name.Name), true
		}
	}
	if named, ok := tv.Type.(*types.Named); ok && named.Obj().Pkg() != nil {
		pkg := named.Obj().Pkg()
		if pkg.Path() == lsprotoPath && slices.Contains([]string{"DocumentUri", "URI"}, named.Obj().Name()) {
			return "new " + named.Obj().Name() + "(" + e.literal(x, tv.Value) + ")", true
		}
		if pkg.Path() == tspathPath && named.Obj().Name() == "RootedFilePath" {
			return "TsPathUtil.RootedFilePathFromNormalized(" + e.literal(x, tv.Value) + ")", true
		}
		if pkg.Path() == lsprotoPath || pkg.Path() == lsutilPath || pkg.Path() == corePath {
			// By value, so that a conversion like lsutil.QuotePreference("auto") finds its constant too.
			var sel types.Object
			if s, ok := inner.(*ast.SelectorExpr); ok {
				sel = e.info.Uses[s.Sel]
			}
			for _, name := range pkg.Scope().Names() {
				c, ok := pkg.Scope().Lookup(name).(*types.Const)
				if ok && (sel == nil || c == sel) && types.Identical(c.Type(), named) && constant.Compare(c.Val(), token.EQL, tv.Value) {
					value := strings.TrimPrefix(name, named.Obj().Name())
					if value == "" || unicode.IsDigit(rune(value[0])) {
						e.fail(x, "the constant %s", name)
					}
					return named.Obj().Name() + "." + value, true
				}
			}
			e.fail(x, "the value %s of %s", tv.Value, named)
		}
	}
	if call, ok := inner.(*ast.CallExpr); ok && len(call.Args) == 1 && !e.info.Types[call.Fun].IsType() {
		return "", false // len("...")
	}
	switch tv.Value.Kind() {
	case constant.String, constant.Int, constant.Bool:
		return e.literal(x, tv.Value), true
	}
	return "", false
}

func (e *emitter) call(call *ast.CallExpr) string {
	fun := ast.Unparen(call.Fun)
	tv := e.info.Types[fun]
	if tv.IsType() {
		return e.conversion(call, tv.Type)
	}
	if name, ok := fun.(*ast.Ident); ok {
		if b, ok := e.info.Uses[name].(*types.Builtin); ok {
			return e.builtin(call, b.Name())
		}
	}
	callee := e.callee(fun)
	if f, ok := callee.(*types.Func); ok && f.Pkg() != nil && f.Signature().Recv() == nil {
		if special := e.special(call, f); special != "" {
			return special
		}
	}
	args := make([]string, len(call.Args))
	for i, arg := range call.Args {
		e.checkArgument(arg)
		args[i] = e.expr(arg)
	}
	name := ""
	if index, ok := fun.(*ast.IndexExpr); ok { // explicit type arguments are inferred
		fun = index.X
	}
	name = e.expr(fun)
	return name + "(" + strings.Join(args, ", ") + ")"
}

// special writes the calls that have another shape in C#.
func (e *emitter) special(call *ast.CallExpr, f *types.Func) string {
	switch f.Pkg().Path() + "." + f.Name() {
	case corePath + ".IfElse":
		return "(" + e.expr(call.Args[0]) + " ? " + e.expr(call.Args[1]) + " : " + e.expr(call.Args[2]) + ")"
	case lsutilPath + ".NewDefaultUserPreferences":
		return "UserPreferences.Default"
	case lsutilPath + ".ParseUserPreferences":
		return "UserPreferences.ParseUserPreferences(" + e.expr(call.Args[0]) + ")"
	}
	return ""
}

func (e *emitter) checkArgument(arg ast.Expr) {
	if t := e.info.TypeOf(arg); t != nil && !e.info.Types[arg].IsNil() {
		if _, ok := t.Underlying().(*types.Struct); ok && e.isValueType(t) {
			return
		}
		e.checkCopy(arg)
	}
}

func (e *emitter) callee(fun ast.Expr) types.Object {
	switch fun := fun.(type) {
	case *ast.Ident:
		return e.info.Uses[fun]
	case *ast.SelectorExpr:
		return e.info.Uses[fun.Sel]
	case *ast.IndexExpr:
		return e.callee(fun.X)
	}
	return nil
}

func (e *emitter) conversion(call *ast.CallExpr, t types.Type) string {
	arg := call.Args[0]
	from := e.info.TypeOf(arg)
	basic, ok := t.Underlying().(*types.Basic)
	if ok && basic.Kind() == types.String && types.Unalias(t) == types.Typ[types.String] {
		if named, ok := types.Unalias(from).(*types.Named); ok && named.Obj().Pkg().Path() == modulePath+"ls" {
			return e.expr(arg) // a sort text is a string in C#
		}
		if named, ok := types.Unalias(from).(*types.Named); ok && named.Obj().Pkg().Path() == lsutilPath {
			return "Go.String(" + e.expr(arg) + ")"
		}
	}
	e.fail(call, "a conversion from %s to %s", from, t)
	return ""
}

func (e *emitter) builtin(call *ast.CallExpr, name string) string {
	switch name {
	case "new":
		if e.info.Types[call.Args[0]].IsType() {
			t := e.info.Types[call.Args[0]].Type
			return e.zero(call, t)
		}
		return e.expr(call.Args[0])
	case "len":
		switch e.info.TypeOf(call.Args[0]).Underlying().(type) {
		case *types.Slice, *types.Basic:
			return e.operand(call.Args[0]) + ".Length"
		case *types.Map:
			return e.operand(call.Args[0]) + ".Count"
		}
	case "make":
		if slice, ok := e.info.TypeOf(call).Underlying().(*types.Slice); ok && len(call.Args) == 2 {
			return "new " + e.csType(call, slice.Elem()) + "[" + e.expr(call.Args[1]) + "]"
		}
	case "append":
		slice := e.info.TypeOf(call).Underlying().(*types.Slice)
		parts := []string{".. " + e.expr(call.Args[0])}
		for i, arg := range call.Args[1:] {
			if call.Ellipsis.IsValid() && i == len(call.Args)-2 {
				spread := e.expr(arg)
				if conditional, ok := arg.(*ast.CallExpr); ok && len(conditional.Args) == 3 && (isNil(conditional.Args[1]) || isNil(conditional.Args[2])) {
					// core.IfElse(condition, []T{...}, nil): a nil slice has no elements, but null cannot be spread.
					spread = "(" + spread + " ?? [])"
				}
				parts = append(parts, ".. "+spread)
			} else {
				parts = append(parts, e.expr(arg))
			}
		}
		return "(" + e.csType(call, slice.Elem()) + "[])[" + strings.Join(parts, ", ") + "]"
	}
	e.fail(call, "the built-in function %s", name)
	return ""
}

func (e *emitter) closure(f *ast.FuncLit) string {
	signature := e.info.TypeOf(f).(*types.Signature)
	saved := e.b.String()
	e.b.Reset()
	e.body(f.Body)
	body := e.b.String()
	e.b.Reset()
	e.b.WriteString(saved)
	return "(" + e.params(f, signature) + ") =>\n" + strings.TrimSuffix(body, "\n")
}

type node struct {
	name     string
	value    string
	children []*node
}

// composite writes an object, array or dictionary.
func (e *emitter) composite(lit *ast.CompositeLit) string {
	t := e.info.TypeOf(lit)
	if p, ok := t.Underlying().(*types.Pointer); ok {
		t = p.Elem()
	}
	var items []string
	head := ""
	switch u := t.Underlying().(type) {
	case *types.Slice:
		head = "new " + e.csType(lit, u.Elem()) + "[]"
		if strings.HasSuffix(e.csType(lit, u.Elem()), "[]") {
			e.fail(lit, "an array of arrays")
		}
		e.indent++
		for _, elt := range lit.Elts {
			if _, ok := elt.(*ast.KeyValueExpr); ok {
				e.fail(elt, "an index in an array")
			}
			items = append(items, e.expr(elt))
		}
		e.indent--
		if len(items) == 0 {
			return head + " { }"
		}
	case *types.Map:
		head = "new " + e.csType(lit, t.Underlying())
		e.indent++
		for _, elt := range lit.Elts {
			kv := elt.(*ast.KeyValueExpr)
			items = append(items, "["+e.expr(kv.Key)+"] = "+e.expr(kv.Value))
		}
		e.indent--
	case *types.Struct:
		head = "new " + e.csType(lit, t)
		root := &node{}
		e.indent++
		for i, elt := range lit.Elts {
			path := []int{i}
			value := elt
			if kv, ok := elt.(*ast.KeyValueExpr); ok {
				value = kv.Value
				name := kv.Key.(*ast.Ident).Name
				var obj types.Object
				obj, path, _ = types.LookupFieldOrMethod(t, true, e.pkg, name)
				if obj == nil {
					e.fail(kv, "no field %s in %s", name, t)
				}
			}
			names := fieldNames(t, path)
			at := root
			for _, name := range names {
				var next *node
				for _, child := range at.children {
					if child.name == name {
						next = child
					}
				}
				if next == nil {
					next = &node{name: name}
					at.children = append(at.children, next)
				}
				at = next
			}
			if len(names) == 0 {
				e.fail(elt, "EditorSettings in a literal")
			}
			e.checkArgument(value)
			at.value = e.expr(value)
			// An embedded struct makes one more level in the initializer, and there the text is a line.
		}
		e.indent--
		for _, child := range root.children {
			items = append(items, child.text())
		}
		if len(items) == 0 {
			return head + "()"
		}
	default:
		e.fail(lit, "a literal of %s", t)
	}
	flat := head + " { " + strings.Join(items, ", ") + " }"
	if len(flat) <= 100 && !strings.Contains(flat, "\n") {
		return flat
	}
	indent := strings.Repeat("    ", e.indent)
	return head + "\n" + indent + "{\n" + indent + "    " + strings.Join(items, ",\n"+indent+"    ") + ",\n" + indent + "}"
}

func (n *node) text() string {
	if n.children == nil {
		return n.name + " = " + n.value
	}
	parts := make([]string, len(n.children))
	for i, child := range n.children {
		parts[i] = child.text()
	}
	// The class of an embedded struct has the name of its field.
	return n.name + " = new " + n.name + " { " + strings.Join(parts, ", ") + " }"
}

func (e *emitter) literal(node ast.Node, value constant.Value) string {
	switch value.Kind() {
	case constant.Bool, constant.Int:
		return value.ExactString()
	case constant.String:
		s := constant.StringVal(value)
		if !utf8.ValidString(s) {
			e.fail(node, "a string that is not UTF-8")
		}
		return csString(s)
	}
	e.fail(node, "the constant %s", value)
	return ""
}

func csString(s string) string {
	plain := !strings.ContainsFunc(s, func(r rune) bool {
		return r != '\n' && r != '\t' && (r < ' ' || r == 0x7f || r == 0x85 || r == 0x2028 || r == 0x2029 || r == 0xfeff || !unicode.IsPrint(r) && r != 0xa0)
	})
	if plain && strings.Contains(s, "\n") {
		quotes := `"""`
		for strings.Contains(s, quotes) {
			quotes += `"`
		}
		return quotes + "\n" + s + "\n" + quotes
	}
	if plain && strings.ContainsAny(s, `"\`) && !strings.HasPrefix(s, `"`) && !strings.HasSuffix(s, `"`) && !strings.Contains(s, `"""`) {
		return `"""` + s + `"""`
	}
	var b strings.Builder
	b.WriteByte('"')
	for _, r := range s {
		switch {
		case r == '"' || r == '\\':
			b.WriteByte('\\')
			b.WriteRune(r)
		case r == '\n':
			b.WriteString(`\n`)
		case r == '\r':
			b.WriteString(`\r`)
		case r == '\t':
			b.WriteString(`\t`)
		case r < ' ' || !unicode.IsPrint(r):
			if r > 0xffff {
				fmt.Fprintf(&b, `\U%08x`, r)
			} else {
				fmt.Fprintf(&b, `\u%04x`, r)
			}
		default:
			b.WriteRune(r)
		}
	}
	b.WriteByte('"')
	return b.String()
}

// isLarge finds the text of reallyLargeFile_test.go, which is nearly nothing but 583,700 empty lines.
func isLarge(value constant.Value) bool {
	return value.Kind() == constant.String && strings.Contains(constant.StringVal(value), strings.Repeat("\n", 10_000))
}

func largeString(s string) string {
	const long = 1000
	var parts []string
	for s != "" {
		start := strings.Index(s, strings.Repeat("\n", long))
		if start < 0 {
			return strings.Join(append(parts, csString(s)), " + ")
		}
		rest := strings.TrimLeft(s[start:], "\n")
		parts = append(parts, csString(s[:start]), "new string('\\n', "+strconv.Itoa(len(s)-start-len(rest))+")")
		s = rest
	}
	return strings.Join(parts, " + ")
}

func id(name string) string {
	if slices.Contains(csharpKeywords, name) {
		return "@" + name
	}
	return name
}

func isNil(expr ast.Expr) bool {
	name, ok := expr.(*ast.Ident)
	return ok && name.Name == "nil"
}

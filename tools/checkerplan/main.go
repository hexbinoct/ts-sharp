// checkerplan: reads tsgo's checker package with go/types and writes
//   - scripts/checker_manifest.json: every Go function and method of the package with its C# container, C#
//     declaration (the contract every lane 13 part implements), Go line range and the split-plan part/file it
//     belongs to (from scripts/checker_split.txt), and
//   - optionally (-decls DIR) draft C# declarations of the package's types and constants, one file per Go file.
//
// It must run with the reference module as the working directory, so that the go/types source importer can
// resolve the checker's imports (it only reads):
//
//	cd external/TypeScript/tsc && GOTOOLCHAIN=auto go run -C ../../../tools/checkerplan . \
//	    -pkg $PWD/internal/checker -split <repo>/scripts/checker_split.txt -out <repo>/scripts/checker_manifest.json
//
// scripts/checker_stubs.py wraps this ("--manifest"); lane 13 agents never need to run it: the manifest is committed.
package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"go/ast"
	"go/importer"
	"go/parser"
	"go/token"
	"go/types"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"unicode"
)

type Func struct {
	GoFile    string `json:"go"`
	Line      int    `json:"line"`
	EndLine   int    `json:"end"`
	Name      string `json:"name"`
	Recv      string `json:"recv,omitempty"` // Go receiver type, e.g. "*Checker"
	Container string `json:"class"`          // C# containing type, e.g. "Checker", "CheckerUtil", "clearableMap<V>"
	Kind      string `json:"kind"`           // "class" | "struct" | "static"
	Decl      string `json:"cs"`             // C# declaration without body
	Part      string `json:"part"`
	CsFile    string `json:"file"`
	Notes     string `json:"notes,omitempty"`
}

var (
	fset     = token.NewFileSet()
	pkg      *types.Package
	info     = &types.Info{Types: map[ast.Expr]types.TypeAndValue{}, Defs: map[*ast.Ident]types.Object{}, Uses: map[*ast.Ident]types.Object{}, Selections: map[*ast.SelectorExpr]*types.Selection{}}
	pointerd = map[*types.TypeName]bool{} // local struct types used through a pointer (→ C# class)
	notes    []string
)

func main() {
	pkgDir := flag.String("pkg", "", "checker package directory")
	splitPath := flag.String("split", "", "split plan (scripts/checker_split.txt)")
	out := flag.String("out", "", "manifest output path")
	decls := flag.String("decls", "", "directory for draft C# type declarations (optional)")
	flag.Parse()

	var files []*ast.File
	paths, _ := filepath.Glob(filepath.Join(*pkgDir, "*.go"))
	sort.Strings(paths)
	for _, p := range paths {
		if strings.HasSuffix(p, "_test.go") {
			continue
		}
		f, err := parser.ParseFile(fset, p, nil, parser.ParseComments)
		if err != nil {
			panic(err)
		}
		files = append(files, f)
	}
	conf := types.Config{Importer: importer.ForCompiler(fset, "source", nil)}
	var err error
	pkg, err = conf.Check("github.com/microsoft/TypeScript/tsc/internal/checker", fset, files, info)
	if err != nil {
		panic(err)
	}
	recvExprs := map[ast.Expr]bool{}
	recvVars := map[types.Object]bool{}
	for _, f := range files {
		for _, d := range f.Decls {
			if fd, ok := d.(*ast.FuncDecl); ok && fd.Recv != nil {
				recvExprs[fd.Recv.List[0].Type] = true
				for _, n := range fd.Recv.List[0].Names {
					recvVars[info.Defs[n]] = true
				}
			}
		}
	}
	for e, tv := range info.Types {
		if id, ok := e.(*ast.Ident); ok && recvVars[info.Uses[id]] {
			continue
		}
		if !recvExprs[e] {
			if os.Getenv("CHECKERPLAN_DEBUG") != "" && strings.Contains(tv.Type.String(), os.Getenv("CHECKERPLAN_DEBUG")) {
				fmt.Fprintln(os.Stderr, "pointer use:", fset.Position(e.Pos()), tv.Type)
			}
			markPointers(tv.Type)
		}
	}
	for _, h := range collectHooks {
		h()
	}
	collectEnumMembers(files)
	collectAppendedFields(files)

	split := readSplit(*splitPath)
	var funcs []Func
	for _, f := range files {
		goFile := filepath.Base(fset.Position(f.Pos()).Filename)
		for _, d := range f.Decls {
			fd, ok := d.(*ast.FuncDecl)
			if !ok || fd.Name.Name == "_" || fd.Name.Name == "init" {
				continue
			}
			fn := describe(goFile, fd)
			fn.Part, fn.CsFile = split.lookup(goFile, fn.Line)
			funcs = append(funcs, fn)
		}
	}
	checkCollisions(funcs)
	if *out != "" {
		data, _ := json.MarshalIndent(funcs, "", " ")
		if err := os.WriteFile(*out, append(data, '\n'), 0o644); err != nil {
			panic(err)
		}
	}
	if *decls != "" {
		os.MkdirAll(*decls, 0o755)
		for _, f := range files {
			goFile := filepath.Base(fset.Position(f.Pos()).Filename)
			text := draftDecls(f)
			if text != "" {
				os.WriteFile(filepath.Join(*decls, strings.TrimSuffix(goFile, ".go")+".decls.cs"), []byte(text), 0o644)
			}
		}
	}
	for _, n := range notes {
		fmt.Fprintln(os.Stderr, "note:", n)
	}
	fmt.Fprintf(os.Stderr, "%d functions\n", len(funcs))
}

func markPointers(t types.Type) {
	if p, ok := t.(*types.Pointer); ok {
		if n, ok := types.Unalias(p.Elem()).(*types.Named); ok && n.Obj().Pkg() == pkg {
			if _, ok := n.Underlying().(*types.Struct); ok {
				pointerd[n.Origin().Obj()] = true
			}
		}
	}
}

// ---------------------------------------------------------------- split plan

type splitRule struct {
	goFile   string
	from, to int
	part     string
	csFile   string
}

type splitPlan []splitRule

func readSplit(path string) splitPlan {
	if path == "" {
		return nil
	}
	data, err := os.ReadFile(path)
	if err != nil {
		panic(err)
	}
	var plan splitPlan
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		fields := strings.Fields(line)
		if len(fields) < 4 {
			panic("bad split line: " + line)
		}
		r := splitRule{goFile: fields[0], part: fields[2], csFile: fields[3]}
		if fields[1] == "*" {
			r.from, r.to = 0, 1<<30
		} else {
			a, b, _ := strings.Cut(fields[1], "-")
			r.from, _ = strconv.Atoi(a)
			r.to, _ = strconv.Atoi(b)
		}
		plan = append(plan, r)
	}
	return plan
}

func (p splitPlan) lookup(goFile string, line int) (string, string) {
	for _, r := range p {
		if r.goFile == goFile && line >= r.from && line <= r.to {
			return r.part, r.csFile
		}
	}
	if p != nil {
		notes = append(notes, fmt.Sprintf("%s:%d not covered by the split plan", goFile, line))
	}
	return "", ""
}

// ---------------------------------------------------------------- functions

var csKeywords = map[string]bool{
	"abstract": true, "as": true, "base": true, "bool": true, "break": true, "byte": true, "case": true, "catch": true,
	"char": true, "checked": true, "class": true, "const": true, "continue": true, "decimal": true, "default": true,
	"delegate": true, "do": true, "double": true, "else": true, "enum": true, "event": true, "explicit": true,
	"extern": true, "false": true, "finally": true, "fixed": true, "float": true, "for": true, "foreach": true,
	"goto": true, "if": true, "implicit": true, "in": true, "int": true, "interface": true, "internal": true, "is": true,
	"lock": true, "long": true, "namespace": true, "new": true, "null": true, "object": true, "operator": true,
	"out": true, "override": true, "params": true, "private": true, "protected": true, "public": true,
	"readonly": true, "ref": true, "return": true, "sbyte": true, "sealed": true, "short": true, "sizeof": true,
	"stackalloc": true, "static": true, "string": true, "struct": true, "switch": true, "this": true, "throw": true,
	"true": true, "try": true, "typeof": true, "uint": true, "ulong": true, "unchecked": true, "unsafe": true,
	"ushort": true, "using": true, "virtual": true, "void": true, "volatile": true, "while": true,
}

func ident(name string) string {
	if csKeywords[name] {
		return "@" + name
	}
	return name
}

func exported(name string) bool { return name != "" && unicode.IsUpper(rune(name[0])) }

type mapper struct {
	internal bool // set when the mapped type mentions an internal (unexported local) type
}

func describe(goFile string, fd *ast.FuncDecl) Func {
	obj := info.Defs[fd.Name].(*types.Func)
	sig := obj.Type().(*types.Signature)
	fn := Func{
		GoFile:  goFile,
		Line:    fset.Position(fd.Pos()).Line,
		EndLine: fset.Position(fd.End()).Line,
		Name:    fd.Name.Name,
	}
	if fd.Doc != nil {
		fn.Line = fset.Position(fd.Doc.Pos()).Line
	}
	m := &mapper{}
	isStatic := ""
	var extThis string
	if recv := sig.Recv(); recv != nil {
		rt := recv.Type()
		fn.Recv = types.TypeString(rt, types.RelativeTo(pkg))
		if p, ok := rt.(*types.Pointer); ok {
			rt = p.Elem()
		}
		named := rt.(*types.Named)
		tn := named.Origin().Obj()
		switch named.Underlying().(type) {
		case *types.Struct:
			if nilReceiverMethod(fd) {
				// A method that handles a nil receiver becomes a nil-safe extension method.
				fn.Container = "CheckerUtil"
				fn.Kind = "static"
				isStatic = "static "
				extThis = "this " + m.typ(named) + " " + recvName(recv.Name())
				fn.Notes = "nil-safe extension method (the Go method handles a nil receiver)"
				break
			}
			fn.Container = containerName(named)
			if !isValueStruct(tn) {
				fn.Kind = "class"
			} else {
				fn.Kind = "struct"
			}
		default:
			// Methods on named non-struct types (enums, ids, slices, maps) become extension methods.
			fn.Container = "CheckerUtil"
			fn.Kind = "static"
			isStatic = "static "
			extThis = "this " + m.typ(named) + " " + recvName(recv.Name())
		}
	} else {
		fn.Container = "CheckerUtil"
		fn.Kind = "static"
		isStatic = "static "
	}
	var b strings.Builder
	params := m.params(sig)
	if extThis != "" {
		if params == "" {
			params = extThis
		} else {
			params = extThis + ", " + params
		}
	}
	result := m.results(sig)
	generic := ""
	if tps := sig.TypeParams(); tps != nil && tps.Len() > 0 {
		var names []string
		for i := range tps.Len() {
			names = append(names, tps.At(i).Obj().Name())
		}
		generic = "<" + strings.Join(names, ", ") + ">"
	}
	access := "internal "
	if exported(fn.Name) && !m.internal {
		access = "public "
	}
	b.WriteString(access)
	b.WriteString(isStatic)
	b.WriteString(result)
	b.WriteString(" ")
	b.WriteString(ident(fn.Name))
	b.WriteString(generic)
	b.WriteString("(")
	b.WriteString(params)
	b.WriteString(")")
	fn.Decl = b.String()
	return fn
}

func recvName(n string) string {
	if n == "" || n == "_" {
		return "recv"
	}
	return ident(n)
}

// isClassByRule: struct types that are C# classes even if Go never takes their address (links stored in
// LinkStore<K, V> need a class V).
func isClassByRule(tn *types.TypeName) bool {
	if forceStruct[tn.Name()] {
		return false
	}
	return strings.HasSuffix(tn.Name(), "Links") || strings.HasSuffix(tn.Name(), "LinkStore")
}

// forceStruct: Go struct types that stay C# structs even though Go takes their address (a pointer parameter
// becomes `ref`).
var forceStruct = map[string]bool{"keyBuilder": true}

func isValueStruct(tn *types.TypeName) bool {
	if _, ok := tn.Type().Underlying().(*types.Struct); !ok || tn.Pkg() != pkg {
		return false
	}
	return forceStruct[tn.Name()] || (!pointerd[tn] && !isClassByRule(tn))
}

func containerName(named *types.Named) string {
	name := named.Origin().Obj().Name()
	if tps := named.Origin().TypeParams(); tps != nil && tps.Len() > 0 {
		var names []string
		for i := range tps.Len() {
			names = append(names, tps.At(i).Obj().Name())
		}
		name += "<" + strings.Join(names, ", ") + ">"
	}
	return name
}

func (m *mapper) params(sig *types.Signature) string {
	var parts []string
	n := sig.Params().Len()
	for i := range n {
		p := sig.Params().At(i)
		name := p.Name()
		if name == "" || name == "_" {
			name = fmt.Sprintf("_%d", i)
		}
		var t string
		if sig.Variadic() && i == n-1 {
			t = "params ReadOnlySpan<" + m.typ(p.Type().(*types.Slice).Elem()) + ">"
		} else {
			t = m.paramType(p.Type())
		}
		parts = append(parts, t+" "+ident(name))
	}
	return strings.Join(parts, ", ")
}

// paramType: like typ, but a pointer to a slice (an output list in Go) is a List<T>.
func (m *mapper) paramType(t types.Type) string {
	if p, ok := t.(*types.Pointer); ok {
		if n, ok := types.Unalias(p.Elem()).(*types.Named); ok && isValueStruct(n.Origin().Obj()) {
			return "ref " + m.typ(n)
		}
		if s, ok := p.Elem().(*types.Slice); ok {
			return "List<" + m.typ(s.Elem()) + ">"
		}
	}
	return m.typ(t)
}

func (m *mapper) results(sig *types.Signature) string {
	r := sig.Results()
	switch r.Len() {
	case 0:
		return "void"
	case 1:
		return m.typ(r.At(0).Type())
	}
	var parts []string
	for i := range r.Len() {
		v := r.At(i)
		s := m.typ(v.Type())
		if v.Name() != "" && v.Name() != "_" {
			s += " " + ident(v.Name())
		}
		parts = append(parts, s)
	}
	return "(" + strings.Join(parts, ", ") + ")"
}

// External named types whose C# name differs from the Go name, keyed by "pkg.Name".
var renamed = map[string]string{
	"diagnostics.Message":   "Message",
	"ast.SymbolMap":         "SymbolTable",
	"core.ResolutionMode":   "ModuleKind",
	"xxh3.Uint128":          "CacheHashKey",
	"sync.Mutex":            "Lock",
	"sync.Once":             "Lazy<bool>",
	"context.Context":       "System.Threading.CancellationToken",
	"strings.Builder":       "StringBuilder",
	"module.ModeAwareCache": "Dictionary<ModeAwareCacheKey, T>",
	"iter.Seq":              "IEnumerable<T>",
	"iter.Seq2":             "IEnumerable<(K, V)>",
}

// Local named types that are C# aliases or special.
var localSpecial = map[string]string{
	"TypeSystemEntity": "object",
}

func (m *mapper) typ(t types.Type) string {
	switch t := t.(type) {
	case *types.Alias:
		// Keep local aliases that are declared as C# types; resolve everything else (ast.Expression = Node, ...).
		return m.typ(types.Unalias(t))
	case *types.Basic:
		switch t.Kind() {
		case types.Bool, types.UntypedBool:
			return "bool"
		case types.String, types.UntypedString:
			return "string"
		case types.Int, types.Int32, types.UntypedInt, types.UntypedRune:
			return "int"
		case types.Int8:
			return "sbyte"
		case types.Int16:
			return "short"
		case types.Int64:
			return "long"
		case types.Uint, types.Uint64, types.Uintptr:
			return "ulong"
		case types.Uint8:
			return "byte"
		case types.Uint16:
			return "ushort"
		case types.Uint32:
			return "uint"
		case types.Float64, types.UntypedFloat:
			return "double"
		case types.Float32:
			return "float"
		}
		return "/*" + t.String() + "*/object"
	case *types.Pointer:
		switch e := types.Unalias(t.Elem()).(type) {
		case *types.Named:
			if _, ok := e.Underlying().(*types.Struct); ok {
				return m.typ(e)
			}
			if _, ok := e.Underlying().(*types.Interface); ok {
				return m.typ(e)
			}
			return "StrongBox<" + m.typ(e) + ">"
		case *types.TypeParam:
			return m.typ(e)
		case *types.Slice:
			return "StrongBox<" + m.typ(e) + ">"
		default:
			return "StrongBox<" + m.typ(e) + ">"
		}
	case *types.Slice:
		return m.typ(t.Elem()) + "[]"
	case *types.Array:
		return m.typ(t.Elem()) + "[]"
	case *types.Map:
		if s, ok := t.Elem().(*types.Struct); ok && s.NumFields() == 0 {
			return "HashSet<" + m.typ(t.Key()) + ">"
		}
		return "Dictionary<" + m.typ(t.Key()) + ", " + m.typ(t.Elem()) + ">"
	case *types.Signature:
		var ps []string
		for i := range t.Params().Len() {
			pt := t.Params().At(i).Type()
			if t.Variadic() && i == t.Params().Len()-1 {
				ps = append(ps, m.typ(pt))
			} else {
				ps = append(ps, m.typ(pt))
			}
		}
		switch t.Results().Len() {
		case 0:
			if len(ps) == 0 {
				return "Action"
			}
			return "Action<" + strings.Join(ps, ", ") + ">"
		default:
			return "Func<" + strings.Join(append(ps, m.results(t)), ", ") + ">"
		}
	case *types.Interface:
		if t.Empty() {
			return "object"
		}
		return "/*interface*/object"
	case *types.Struct:
		if t.NumFields() == 0 {
			return "Unit"
		}
		return "/*struct*/object"
	case *types.TypeParam:
		return t.Obj().Name()
	case *types.Named:
		obj := t.Obj()
		var args []string
		if ta := t.TypeArgs(); ta != nil {
			for i := range ta.Len() {
				args = append(args, m.typ(ta.At(i)))
			}
		}
		if obj.Pkg() == nil {
			if obj.Name() == "error" {
				return "Exception"
			}
			return obj.Name()
		}
		if obj.Pkg() == pkg {
			if s, ok := localSpecial[obj.Name()]; ok {
				return s
			}
			if !obj.Exported() {
				m.internal = true
			}
			if len(args) > 0 {
				return obj.Name() + "<" + strings.Join(args, ", ") + ">"
			}
			return obj.Name()
		}
		key := obj.Pkg().Name() + "." + obj.Name()
		name := obj.Name()
		if r, ok := renamed[key]; ok {
			name = r
			if strings.Contains(name, "<T>") && len(args) == 1 {
				return strings.Replace(name, "<T>", "<"+args[0]+">", 1)
			}
			if strings.Contains(name, "(K, V)") && len(args) == 2 {
				return strings.Replace(name, "(K, V)", "("+args[0]+", "+args[1]+")", 1)
			}
			if strings.HasSuffix(name, ", T>") && len(args) == 1 {
				return strings.Replace(name, ", T>", ", "+args[0]+">", 1)
			}
			return name
		}
		if len(args) > 0 {
			return name + "<" + strings.Join(args, ", ") + ">"
		}
		return name
	}
	return "/*" + t.String() + "*/object"
}

// checkCollisions reports package-level functions whose name is also a Checker method (C# would bind an
// unqualified call inside the Checker to the instance method).
func checkCollisions(funcs []Func) {
	methods := map[string][]string{}
	for _, f := range funcs {
		if f.Container != "CheckerUtil" {
			methods[f.Name] = append(methods[f.Name], f.Container)
		}
	}
	for i := range funcs {
		f := &funcs[i]
		if f.Container == "CheckerUtil" && f.Recv == "" && len(methods[f.Name]) > 0 {
			f.Notes = "also a method of " + strings.Join(methods[f.Name], ", ") + ": qualify calls as CheckerUtil." + f.Name + " inside those classes"
			notes = append(notes, fmt.Sprintf("collision: package func %s (%s:%d) is also a method of %v", f.Name, f.GoFile, f.Line, methods[f.Name]))
		}
	}
}

// ---------------------------------------------------------------- draft type declarations

func draftDecls(f *ast.File) string {
	var b strings.Builder
	for _, d := range f.Decls {
		gd, ok := d.(*ast.GenDecl)
		if !ok {
			continue
		}
		switch gd.Tok {
		case token.TYPE:
			for _, s := range gd.Specs {
				draftType(&b, s.(*ast.TypeSpec))
			}
		case token.CONST, token.VAR:
			draftValues(&b, gd)
		}
	}
	return b.String()
}

func draftType(b *strings.Builder, ts *ast.TypeSpec) {
	obj := info.Defs[ts.Name].(*types.TypeName)
	line := fset.Position(ts.Pos()).Line
	access := "internal"
	if obj.Exported() {
		access = "public"
	}
	fmt.Fprintf(b, "\n// Go line %d\n", line)
	if ts.Assign.IsValid() {
		fmt.Fprintf(b, "// alias: type %s = %s\n", ts.Name.Name, types.TypeString(obj.Type(), types.RelativeTo(pkg)))
		return
	}
	named := obj.Type().(*types.Named)
	m := &mapper{}
	generic := ""
	if tps := named.TypeParams(); tps != nil && tps.Len() > 0 {
		var names []string
		for i := range tps.Len() {
			names = append(names, tps.At(i).Obj().Name())
		}
		generic = "<" + strings.Join(names, ", ") + ">"
	}
	switch u := named.Underlying().(type) {
	case *types.Struct:
		kind := "struct"
		if !isValueStruct(obj) {
			kind = "sealed class"
		}
		if kind == "struct" && keyStructs[obj] {
			kind = "record struct"
		}
		kind = strings.Replace(kind, "class", "partial class", 1)
		if !strings.Contains(kind, "partial") {
			kind = "partial " + kind
		}
		fmt.Fprintf(b, "%s %s %s%s\n{\n", access, kind, ts.Name.Name, generic)
		st, ok := ts.Type.(*ast.StructType)
		if !ok {
			fmt.Fprintf(b, "    // defined as %s\n}\n", types.ExprString(ts.Type))
			return
		}
		for _, field := range st.Fields.List {
			ft := info.Types[field.Type].Type
			comment := ""
			if field.Comment != nil {
				comment = " // " + strings.TrimSpace(field.Comment.Text())
			}
			if len(field.Names) == 0 {
				fmt.Fprintf(b, "    // embeds %s%s\n", types.TypeString(ft, types.RelativeTo(pkg)), comment)
				continue
			}
			for _, n := range field.Names {
				fa := "internal"
				if exported(n.Name) {
					fa = "public"
				}
				csType := m.typ(ft)
				if v, ok := info.Defs[n].(*types.Var); ok && appendedFields[v] {
					if sl, ok := ft.(*types.Slice); ok {
						csType = "List<" + m.typ(sl.Elem()) + ">"
						comment += " // Go: appended slice"
					}
				}
				init := ""
				if needsInit(ft) {
					init = " = new()"
				}
				fmt.Fprintf(b, "    %s %s %s%s;%s\n", fa, csType, ident(n.Name), init, comment)
			}
		}
		b.WriteString("}\n")
	case *types.Interface:
		fmt.Fprintf(b, "%s partial interface %s%s\n{\n", access, ts.Name.Name, generic)
		for i := range u.NumExplicitMethods() {
			meth := u.ExplicitMethod(i)
			sig := meth.Type().(*types.Signature)
			mm := &mapper{}
			fmt.Fprintf(b, "    %s %s(%s);\n", mm.results(sig), ident(meth.Name()), mm.params(sig))
		}
		for i := range u.NumEmbeddeds() {
			fmt.Fprintf(b, "    // embeds %s\n", u.EmbeddedType(i).String())
		}
		b.WriteString("}\n")
	case *types.Signature:
		mm := &mapper{}
		fmt.Fprintf(b, "%s delegate %s %s%s(%s);\n", access, mm.results(u), ts.Name.Name, generic, mm.params(u))
	case *types.Basic:
		draftEnum(b, access, obj, m.typ(u))
	default:
		fmt.Fprintf(b, "// %s %s = %s\n", access, ts.Name.Name, m.typ(u))
	}
}

func draftValues(b *strings.Builder, gd *ast.GenDecl) {
	fmt.Fprintf(b, "\n// Go line %d (%s)\n", fset.Position(gd.Pos()).Line, gd.Tok)
	for _, s := range gd.Specs {
		vs := s.(*ast.ValueSpec)
		for _, n := range vs.Names {
			obj := info.Defs[n]
			if obj == nil {
				continue
			}
			if c, ok := obj.(*types.Const); ok && (enumTypeOf(c) != nil || untypedEnumOf(c) != nil) {
				continue // emitted with its enum
			}
			if c, ok := obj.(*types.Const); ok {
				m := &mapper{}
				t := m.typ(types.Default(c.Type()))
				lit := constLiteral(c)
				if _, named := types.Unalias(c.Type()).(*types.Named); named {
					lit = "(" + t + ")" + lit + "u"
				}
				fmt.Fprintf(b, "public static partial class CheckerUtil { internal const %s %s = %s; }\n", t, n.Name, lit)
				continue
			}
			m := &mapper{}
			if c, ok := obj.(*types.Const); ok {
				fmt.Fprintf(b, "//   %s %s = %s\n", m.typ(c.Type()), n.Name, c.Val().ExactString())
			} else {
				fmt.Fprintf(b, "//   var %s %s\n", m.typ(obj.Type()), n.Name)
			}
		}
	}
}

// keyStructs: local struct types used as map keys (→ C# record struct, for value equality).
var keyStructs = map[*types.TypeName]bool{}

func init() {
	collectHooks = append(collectHooks, func() {
		for _, tv := range info.Types {
			if mt, ok := tv.Type.(*types.Map); ok {
				if n, ok := types.Unalias(mt.Key()).(*types.Named); ok && n.Obj().Pkg() == pkg {
					keyStructs[n.Origin().Obj()] = true
				}
			}
		}
	})
}

var collectHooks []func()

func enumTypeOf(c *types.Const) *types.TypeName {
	if tn := untypedEnumOfCached(c); tn != nil {
		return tn
	}
	n, ok := types.Unalias(c.Type()).(*types.Named)
	if !ok || n.Obj().Pkg() != pkg {
		return nil
	}
	if _, ok := n.Underlying().(*types.Basic); !ok {
		return nil
	}
	return n.Obj()
}

type enumMember struct {
	name, value, comment string
}

var enumMembers map[*types.TypeName][]enumMember

func collectEnumMembers(files []*ast.File) {
	enumMembers = map[*types.TypeName][]enumMember{}
	for _, f := range files {
		for _, d := range f.Decls {
			gd, ok := d.(*ast.GenDecl)
			if !ok || gd.Tok != token.CONST {
				continue
			}
			var governing ast.Expr
			for _, s := range gd.Specs {
				vs := s.(*ast.ValueSpec)
				if len(vs.Values) > 0 {
					governing = vs.Values[0]
				}
				for i, n := range vs.Names {
					c, ok := info.Defs[n].(*types.Const)
					if !ok {
						continue
					}
					tn := enumTypeOf(c)
					if tn == nil {
						tn = untypedEnumOf(c)
					}
					if tn == nil {
						continue
					}
					ut := tn.Type().Underlying().String()
					unsigned := ut == "uint32" || ut == "uint64" || ut == "uint"
					suffix := "u"
					if ut == "uint64" || ut == "uint" {
						suffix = "UL"
					}
					value := c.Val().ExactString()
					if i < len(vs.Values) && !usesIota(vs.Values[i]) {
						value = translateConstExpr(vs.Values[i], tn, unsigned, suffix)
					} else if v, ok := strconv.ParseUint(value, 10, 64); ok == nil && v > 1 && v&(v-1) == 0 && isShift(governing) {
						k := 0
						for v > 1 {
							v >>= 1
							k++
						}
						if unsigned {
							value = fmt.Sprintf("1%s << %d", suffix, k)
						} else {
							value = fmt.Sprintf("1 << %d", k)
						}
					}
					comment := ""
					if vs.Comment != nil {
						comment = " // " + strings.TrimSpace(vs.Comment.Text())
					}
					enumMembers[tn] = append(enumMembers[tn], enumMember{stripPrefix(n.Name, tn.Name()), value, comment})
				}
			}
		}
	}
}

func usesIota(e ast.Expr) bool {
	found := false
	ast.Inspect(e, func(n ast.Node) bool {
		if id, ok := n.(*ast.Ident); ok && id.Name == "iota" {
			found = true
		}
		return true
	})
	return found
}

func stripPrefix(name, prefix string) string {
	if len(name) > len(prefix) && strings.EqualFold(name[:len(prefix)], prefix) {
		rest := name[len(prefix):]
		if unicode.IsDigit(rune(rest[0])) {
			return "_" + rest
		}
		return string(unicode.ToUpper(rune(rest[0]))) + rest[1:]
	}
	return name
}

func translateConstExpr(e ast.Expr, tn *types.TypeName, unsigned bool, suffix string) string {
	var walk func(e ast.Expr) string
	walk = func(e ast.Expr) string {
		switch e := e.(type) {
		case *ast.Ident:
			if c, ok := info.Uses[e].(*types.Const); ok && enumTypeOf(c) == tn {
				return stripPrefix(e.Name, tn.Name())
			}
			if c, ok := info.Uses[e].(*types.Const); ok && enumTypeOf(c) != nil {
				return enumTypeOf(c).Name() + "." + stripPrefix(e.Name, enumTypeOf(c).Name())
			}
			return e.Name
		case *ast.BasicLit:
			if unsigned && e.Kind == token.INT {
				return e.Value + suffix
			}
			return e.Value
		case *ast.BinaryExpr:
			op := e.Op.String()
			if e.Op == token.AND_NOT {
				return walk(e.X) + " & ~" + walk(e.Y)
			}
			if e.Op == token.SHL {
				return "(" + walk(e.X) + " << " + strings.TrimSuffix(strings.TrimSuffix(walk(e.Y), "UL"), "u") + ")"
			}
			return walk(e.X) + " " + op + " " + walk(e.Y)
		case *ast.ParenExpr:
			return "(" + walk(e.X) + ")"
		case *ast.CallExpr:
			if len(e.Args) == 1 {
				return "(" + walk(e.Args[0]) + ")"
			}
		case *ast.UnaryExpr:
			if e.Op == token.XOR {
				return "~" + walk(e.X)
			}
			return e.Op.String() + walk(e.X)
		}
		return types.ExprString(e)
	}
	return walk(e)
}

func draftEnum(b *strings.Builder, access string, tn *types.TypeName, underlying string) {
	members := enumMembers[tn]
	if len(members) == 0 {
		fmt.Fprintf(b, "// %s %s : %s (no constants: a C# alias or struct)\n", access, tn.Name(), underlying)
		return
	}
	if strings.HasSuffix(tn.Name(), "Flags") || strings.HasSuffix(tn.Name(), "Facts") {
		b.WriteString("[Flags]\n")
	}
	fmt.Fprintf(b, "%s enum %s : %s\n{\n", access, tn.Name(), underlying)
	for _, m := range members {
		fmt.Fprintf(b, "    %s = %s,%s\n", m.name, m.value, m.comment)
	}
	b.WriteString("}\n")
}

func isShift(e ast.Expr) bool {
	b, ok := e.(*ast.BinaryExpr)
	return ok && b.Op == token.SHL
}

// nilReceiverMethod: the method body starts with `if recv == nil {`.
func nilReceiverMethod(fd *ast.FuncDecl) bool {
	if fd.Recv == nil || len(fd.Recv.List[0].Names) == 0 || fd.Body == nil || len(fd.Body.List) == 0 {
		return false
	}
	recv := fd.Recv.List[0].Names[0].Name
	ifs, ok := fd.Body.List[0].(*ast.IfStmt)
	if !ok {
		return false
	}
	be, ok := ifs.Cond.(*ast.BinaryExpr)
	if !ok || be.Op != token.EQL {
		return false
	}
	x, ok1 := be.X.(*ast.Ident)
	y, ok2 := be.Y.(*ast.Ident)
	return ok1 && ok2 && x.Name == recv && y.Name == "nil"
}

// appendedFields: struct fields that Go grows with `x.f = append(x.f, ...)` (→ C# List<T>).
var appendedFields = map[*types.Var]bool{}

func collectAppendedFields(files []*ast.File) {
	for _, f := range files {
		ast.Inspect(f, func(n ast.Node) bool {
			as, ok := n.(*ast.AssignStmt)
			if !ok || len(as.Lhs) != 1 || len(as.Rhs) != 1 {
				return true
			}
			call, ok := as.Rhs[0].(*ast.CallExpr)
			if !ok {
				return true
			}
			if id, ok := call.Fun.(*ast.Ident); !ok || id.Name != "append" {
				return true
			}
			if sel, ok := as.Lhs[0].(*ast.SelectorExpr); ok {
				if s, ok := info.Selections[sel]; ok && s.Kind() == types.FieldVal {
					appendedFields[s.Obj().(*types.Var)] = true
				}
			}
			return true
		})
	}
}

// needsInit: Go value-typed fields whose zero value is a usable collection (C# needs `= new()`).
func needsInit(t types.Type) bool {
	n, ok := types.Unalias(t).(*types.Named)
	if !ok {
		return false
	}
	if n.Obj().Pkg() == nil {
		return false
	}
	if n.Obj().Pkg() == pkg {
		_, isStruct := n.Underlying().(*types.Struct)
		return isStruct && (pointerd[n.Origin().Obj()] || isClassByRule(n.Origin().Obj()))
	}
	switch n.Obj().Pkg().Name() + "." + n.Obj().Name() {
	case "collections.Set", "collections.OrderedSet", "collections.OrderedMap", "collections.SyncMap", "collections.SyncSet",
		"core.LinkStore", "core.PagedLinkStore", "core.Arena", "ast.DiagnosticsCollection", "ast.SymbolExtraArena",
		"ast.NodeIdGenerator", "ast.SymbolIdGenerator", "sync.Mutex", "strings.Builder", "ast.NodeFactory":
		return true
	}
	return false
}

// untypedEnumOf: an untyped constant named <EnumType><Member> (Go declares some flags that way, e.g. ObjectFlags).
func untypedEnumOf(c *types.Const) *types.TypeName {
	b, ok := c.Type().(*types.Basic)
	if !ok || b.Info()&types.IsUntyped == 0 {
		return nil
	}
	var best *types.TypeName
	for _, name := range pkg.Scope().Names() {
		tn, ok := pkg.Scope().Lookup(name).(*types.TypeName)
		if !ok || tn.IsAlias() {
			continue
		}
		if _, ok := tn.Type().Underlying().(*types.Basic); !ok {
			continue
		}
		if strings.HasPrefix(c.Name(), tn.Name()) && len(c.Name()) > len(tn.Name()) && unicode.IsUpper(rune(c.Name()[len(tn.Name())])) {
			if best == nil || len(tn.Name()) > len(best.Name()) {
				best = tn
			}
		}
	}
	return best
}

func constLiteral(c *types.Const) string {
	v := c.Val().ExactString()
	if c.Val().Kind() == 0 {
		return v
	}
	return v
}

var untypedCache = map[*types.Const]*types.TypeName{}

func untypedEnumOfCached(c *types.Const) *types.TypeName {
	if tn, ok := untypedCache[c]; ok {
		return tn
	}
	tn := untypedEnumOf(c)
	untypedCache[c] = tn
	return tn
}

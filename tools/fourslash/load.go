package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"go/ast"
	"go/parser"
	"go/token"
	"go/types"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
)

const (
	modulePath    = "github.com/microsoft/TypeScript/tsc/internal/"
	fourslashPath = modulePath + "fourslash"
	testsPath     = fourslashPath + "/tests"
	utilPath      = testsPath + "/util"
)

// goPackage is what `go list -json` says about a package.
type goPackage struct {
	ImportPath string
	Dir        string
	GoFiles    []string
	XTestGoFiles,
	TestGoFiles []string
	XTestImports,
	TestImports []string
	ImportMap map[string]string
}

// loader type-checks the tests from source. The bodies of all other functions are skipped, so nothing is compiled and
// it takes seconds.
type loader struct {
	fset     *token.FileSet
	packages map[string]*goPackage
	checked  map[string]*types.Package
	parsed   map[string][]*ast.File
	info     *types.Info // of the tests and their utilities
}

func load(tsc string) (*loader, *goPackage, error) {
	l := &loader{
		fset:     token.NewFileSet(),
		packages: map[string]*goPackage{},
		checked:  map[string]*types.Package{"unsafe": types.Unsafe},
		parsed:   map[string][]*ast.File{},
		info: &types.Info{
			Types:      map[ast.Expr]types.TypeAndValue{},
			Defs:       map[*ast.Ident]types.Object{},
			Uses:       map[*ast.Ident]types.Object{},
			Selections: map[*ast.SelectorExpr]*types.Selection{},
			Scopes:     map[ast.Node]*types.Scope{},
			Instances:  map[*ast.Ident]types.Instance{},
		},
	}
	tests, err := l.list(tsc, testsPath)
	if err != nil {
		return nil, nil, err
	}
	imports := append(append([]string{"-deps"}, tests[0].XTestImports...), tests[0].TestImports...)
	if _, err := l.list(tsc, imports...); err != nil {
		return nil, nil, err
	}
	if err := l.parseAll(); err != nil {
		return nil, nil, err
	}
	return l, tests[0], nil
}

func (l *loader) list(dir string, args ...string) ([]*goPackage, error) {
	cmd := exec.Command("go", append([]string{"list", "-json=ImportPath,Dir,GoFiles,TestGoFiles,XTestGoFiles,XTestImports,TestImports,ImportMap"}, args...)...)
	cmd.Dir = dir
	cmd.Env = append(os.Environ(), "CGO_ENABLED=0", "GOFLAGS=-mod=readonly")
	cmd.Stderr = os.Stderr
	out, err := cmd.Output()
	if err != nil {
		return nil, fmt.Errorf("go list: %w", err)
	}
	var result []*goPackage
	for d := json.NewDecoder(bytes.NewReader(out)); ; {
		p := &goPackage{}
		if err := d.Decode(p); errors.Is(err, io.EOF) {
			return result, nil
		} else if err != nil {
			return nil, err
		}
		l.packages[p.ImportPath] = p
		result = append(result, p)
	}
}

func (l *loader) parseAll() error {
	var wg sync.WaitGroup
	var mu sync.Mutex
	var errs []error
	for path, p := range l.packages {
		wg.Go(func() {
			files, err := l.parseFiles(p.Dir, p.GoFiles)
			mu.Lock()
			defer mu.Unlock()
			l.parsed[path] = files
			errs = append(errs, err)
		})
	}
	wg.Wait()
	return errors.Join(errs...)
}

func (l *loader) parseFiles(dir string, names []string) ([]*ast.File, error) {
	files := make([]*ast.File, len(names))
	errs := make([]error, len(names))
	var wg sync.WaitGroup
	slots := make(chan struct{}, 4)
	for i, name := range names {
		wg.Go(func() {
			slots <- struct{}{}
			files[i], errs[i] = parser.ParseFile(l.fset, filepath.Join(dir, name), nil, parser.ParseComments|parser.SkipObjectResolution)
			<-slots
		})
	}
	wg.Wait()
	return files, errors.Join(errs...)
}

// check type-checks a package and what it imports.
func (l *loader) check(path string, files []*ast.File) (*types.Package, error) {
	if p := l.checked[path]; p != nil && files == nil {
		return p, nil
	}
	p := l.packages[path]
	if p == nil {
		return nil, fmt.Errorf("package %s is not listed", path)
	}
	config := types.Config{
		Importer: importer(func(name string) (*types.Package, error) {
			if mapped, ok := p.ImportMap[name]; ok {
				name = mapped
			}
			return l.check(name, nil)
		}),
		IgnoreFuncBodies: !strings.HasPrefix(path, testsPath),
		FakeImportC:      true,
	}
	info := l.info
	if config.IgnoreFuncBodies {
		info = nil
	}
	if files == nil {
		files = l.parsed[path]
	}
	result, err := config.Check(path, l.fset, files, info)
	if err != nil {
		return nil, err
	}
	l.checked[path] = result
	return result, nil
}

type importer func(path string) (*types.Package, error)

func (f importer) Import(path string) (*types.Package, error) { return f(path) }

// loadTests parses and checks test files as a package of their own.
func (l *loader) loadTests(path, dir string, names []string) ([]*ast.File, error) {
	files, err := l.parseFiles(dir, names)
	if err != nil {
		return nil, err
	}
	l.packages[path] = &goPackage{ImportPath: path, Dir: dir}
	_, err = l.check(path, files)
	return files, err
}

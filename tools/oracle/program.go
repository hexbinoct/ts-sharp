package main

// program mode (M3 gate): per test configuration, the Program the runner builds —
// its root names, the ordered source file list, ExplainFiles (include reasons,
// redirects and implied module formats) and the program-level diagnostics
// (config parsing, program/options, include processing). Format: docs/ORACLE.md.

import (
	"context"
	"fmt"
	"strings"

	"github.com/microsoft/TypeScript/tsc/internal/ast"
	"github.com/microsoft/TypeScript/tsc/internal/compiler"
	"github.com/microsoft/TypeScript/tsc/internal/locale"
	"github.com/microsoft/TypeScript/tsc/internal/tsoptions"
	"github.com/microsoft/TypeScript/tsc/internal/tspath"
)

// builtProgram is what buildProgramFiles keeps for the program dump.
type builtProgram struct {
	config           *tsoptions.ParsedCommandLine
	program          *compiler.Program
	currentDirectory tspath.RootedDirectoryPath
}

// dumpProgram appends one configuration's section to sb. status is the configs/<suite>.txt status.
func dumpProgram(sb *strings.Builder, configuredName string, status string, bp *builtProgram) {
	fmt.Fprintf(sb, "==== %s\t%s\n", quote(configuredName), quote(status))
	if bp == nil || bp.program == nil {
		return
	}
	defer func() {
		if r := recover(); r != nil {
			sb.WriteString("!! crash: " + quote(firstLine(fmt.Sprintf("%v", r))) + "\n")
		}
	}()
	p := bp.program
	roots := bp.config.FileNames()
	fmt.Fprintf(sb, "roots %d\n", len(roots))
	for _, r := range roots {
		sb.WriteString("  " + quote(r.AsString()) + "\n")
	}
	files := p.GetSourceFiles()
	fmt.Fprintf(sb, "files %d\n", len(files))
	for _, f := range files {
		sb.WriteString("  " + quote(f.FileName().AsString()) + "\n")
	}
	var explain strings.Builder
	p.ExplainFiles(context.Background(), &explain, locale.Default, bp.currentDirectory)
	lines := strings.Split(strings.TrimSuffix(explain.String(), "\n"), "\n")
	if explain.Len() == 0 {
		lines = nil
	}
	fmt.Fprintf(sb, "explain %d\n", len(lines))
	for _, l := range lines {
		sb.WriteString("  " + quote(l) + "\n")
	}
	var diags []*ast.Diagnostic
	diags = append(diags, bp.config.GetConfigFileParsingDiagnostics()...)
	diags = append(diags, p.GetProgramDiagnostics()...)
	for _, f := range files {
		diags = append(diags, p.GetIncludeProcessorDiagnostics(f)...)
	}
	fmt.Fprintf(sb, "diagnostics %d\n", len(diags))
	empty := newPosMap("")
	for _, d := range diags {
		writeDiagnosticLine(sb, "  ", "", d, nil, empty)
	}
}

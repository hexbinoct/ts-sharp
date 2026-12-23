// The formatter dump (mode "format"): the edits of the format package for every parse input, with three sets of
// options. See docs/ORACLE.md. Mirrored by tests/TsSharp.Baselines/Dump/FormatDump.cs.
package main

import (
	"context"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"unicode/utf8"

	"github.com/microsoft/TypeScript/tsc/internal/ast"
	"github.com/microsoft/TypeScript/tsc/internal/core"
	"github.com/microsoft/TypeScript/tsc/internal/format"
	"github.com/microsoft/TypeScript/tsc/internal/ls/lsutil"
	"github.com/microsoft/TypeScript/tsc/internal/tspath"
	"github.com/microsoft/TypeScript/tsc/internal/vfs/osvfs"
)

type formatVariant struct {
	name     string
	settings lsutil.FormatCodeSettings
}

// formatVariants returns the defaults, their opposite in every option, and mostly unset options.
func formatVariants() []formatVariant {
	opposite := lsutil.FormatCodeSettings{
		EditorSettings: lsutil.EditorSettings{
			IndentSize:             4,
			TabSize:                4,
			NewLineCharacter:       "\r\n",
			ConvertTabsToSpaces:    core.TSFalse,
			IndentStyle:            lsutil.IndentStyleSmart,
			TrimTrailingWhitespace: core.TSTrue,
		},
		InsertSpaceAfterConstructor:                                 core.TSTrue,
		InsertSpaceAfterCommaDelimiter:                              core.TSFalse,
		InsertSpaceAfterSemicolonInForStatements:                    core.TSFalse,
		InsertSpaceBeforeAndAfterBinaryOperators:                    core.TSFalse,
		InsertSpaceAfterKeywordsInControlFlowStatements:             core.TSFalse,
		InsertSpaceAfterFunctionKeywordForAnonymousFunctions:        core.TSTrue,
		InsertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis:  core.TSTrue,
		InsertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets:     core.TSTrue,
		InsertSpaceAfterOpeningAndBeforeClosingNonemptyBraces:       core.TSFalse,
		InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces:          core.TSTrue,
		InsertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces: core.TSTrue,
		InsertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces:  core.TSTrue,
		InsertSpaceAfterTypeAssertion:                               core.TSTrue,
		InsertSpaceBeforeFunctionParenthesis:                        core.TSTrue,
		InsertSpaceBeforeTypeAnnotation:                             core.TSTrue,
		PlaceOpenBraceOnNewLineForFunctions:                         core.TSTrue,
		PlaceOpenBraceOnNewLineForControlBlocks:                     core.TSTrue,
		IndentMultiLineObjectLiteralBeginningOnBlankLine:            core.TSTrue,
		IndentSwitchCase: core.TSFalse,
		Semicolons:       lsutil.SemicolonPreferenceRemove,
	}
	unset := lsutil.FormatCodeSettings{
		EditorSettings: lsutil.EditorSettings{
			BaseIndentSize:      3,
			IndentSize:          2,
			TabSize:             8,
			ConvertTabsToSpaces: core.TSTrue,
			IndentStyle:         lsutil.IndentStyleBlock,
		},
		InsertSpaceAfterOpeningAndBeforeClosingEmptyBraces: core.TSFalse,
		Semicolons: lsutil.SemicolonPreferenceInsert,
	}
	return []formatVariant{{"default", lsutil.GetDefaultFormatCodeSettings()}, {"opposite", opposite}, {"unset", unset}}
}

// sampleAfter returns the positions after up to limit occurrences of the ASCII character ch, spread over the text.
func sampleAfter(text string, ch byte, limit int) []int {
	n := strings.Count(text, string(ch))
	step := max(1, (n+limit-1)/limit)
	var result []int
	seen := 0
	for i := range len(text) {
		if text[i] == ch {
			if seen%step == 0 {
				result = append(result, i+1)
			}
			seen++
		}
	}
	return result
}

func dumpFormat(sb *strings.Builder, file *ast.SourceFile, pm posMap) {
	text := file.Text()
	// forward returns the position n UTF-16 code units after pos, or one more if that is inside a surrogate pair.
	forward := func(pos int, n int) int {
		end := pos
		for end < len(text) && pm.at(end)-pm.at(pos) < n {
			_, size := utf8.DecodeRuneInString(text[end:])
			end += size
		}
		return end
	}
	lines := sampleAfter(text, '\n', 12)
	semicolons := sampleAfter(text, ';', 6)
	opening := sampleAfter(text, '{', 6)
	closing := sampleAfter(text, '}', 6)

	for _, v := range formatVariants() {
		ctx := format.WithFormatCodeSettings(context.Background(), v.settings, "\n")

		edits := func(op string, pos int, f func() []core.TextChange) {
			sb.WriteString(v.name + " " + op + " " + strconv.Itoa(pm.at(pos)) + "\n")
			defer func() {
				if r := recover(); r != nil {
					sb.WriteString("  !! panic\n")
					fmt.Fprintf(os.Stderr, "panic: %s %s %s %d: %s\n", file.FileName(), v.name, op, pm.at(pos), firstLine(fmt.Sprintf("%v", r)))
				}
			}()
			for _, e := range f() {
				sb.WriteString("  ")
				sb.WriteString(strconv.Itoa(pm.at(e.Pos())))
				sb.WriteString(" ")
				sb.WriteString(strconv.Itoa(pm.at(e.End())))
				sb.WriteString(" ")
				sb.WriteString(quote(e.NewText))
				sb.WriteString("\n")
			}
		}
		indentation := func(positions []int) {
			for _, after := range positions {
				for _, pos := range []int{after - 1, after} {
					for _, assume := range []bool{false, true} {
						func() {
							sb.WriteString(v.name + " indentation " + strconv.Itoa(pm.at(pos)) + " ")
							defer func() {
								if r := recover(); r != nil {
									sb.WriteString("!! panic\n")
									fmt.Fprintf(os.Stderr, "panic: %s %s indentation %d: %s\n", file.FileName(), v.name, pm.at(pos), firstLine(fmt.Sprintf("%v", r)))
								}
							}()
							sb.WriteString(strconv.Itoa(format.GetIndentation(pos, file, v.settings, assume)) + "\n")
						}()
					}
				}
			}
		}

		edits("document", 0, func() []core.TextChange { return format.FormatDocument(ctx, file) })
		start := 0
		for _, pos := range lines {
			edits("selection", pos, func() []core.TextChange { return format.FormatSelection(ctx, file, start, pos) })
			edits("enter", pos, func() []core.TextChange { return format.FormatOnEnter(ctx, file, pos) })
			edits("span", pos, func() []core.TextChange {
				return format.FormatSpan(ctx, core.NewTextRange(forward(pos, 13), forward(pos, 150)), file, format.FormatRequestKindFormatSelection)
			})
			start = pos
		}
		for _, pos := range semicolons {
			edits("semicolon", pos, func() []core.TextChange { return format.FormatOnSemicolon(ctx, file, pos) })
		}
		for _, pos := range opening {
			edits("openbrace", pos, func() []core.TextChange { return format.FormatOnOpeningCurly(ctx, file, pos) })
			edits("selection", pos, func() []core.TextChange { return format.FormatSelection(ctx, file, pos, forward(pos, 100)) })
		}
		for _, pos := range closing {
			edits("closebrace", pos, func() []core.TextChange { return format.FormatOnClosingCurly(ctx, file, pos) })
		}
		indentation(lines)
		indentation(semicolons)
		indentation(opening)
		indentation(closing)
	}
}

// dumpDirectory dumps the source files below dir as suite "files", named /.files/<path below dir>.
func dumpDirectory(dir string) (int, int64) {
	extensions := []string{".ts", ".tsx", ".mts", ".cts", ".js", ".jsx", ".mjs", ".cjs"}
	for mode := range flags.modes {
		if err := os.MkdirAll(filepath.Join(flags.out, mode, "files"), 0o755); err != nil {
			panic(err)
		}
	}
	if err := os.MkdirAll(filepath.Join(flags.out, "manifest", "files"), 0o755); err != nil {
		panic(err)
	}
	var paths []string
	err := filepath.WalkDir(dir, func(path string, d fs.DirEntry, err error) error {
		if err == nil && d.Type().IsRegular() && slices.Contains(extensions, filepath.Ext(path)) {
			paths = append(paths, path)
		}
		return err
	})
	if err != nil {
		panic(err)
	}
	var next, total atomic.Int64
	var wg sync.WaitGroup
	for range flags.jobs {
		wg.Go(func() {
			for i := next.Add(1) - 1; i < int64(len(paths)); i = next.Add(1) - 1 {
				path := paths[i]
				rel, err := filepath.Rel(dir, path)
				if err != nil {
					panic(err)
				}
				rel = filepath.ToSlash(rel)
				text, ok := osvfs.FS().ReadFile(tspath.ToRootedFilePath(filepath.ToSlash(path), "/"))
				if !ok {
					panic("cannot read " + path)
				}
				fileName := tspath.ToRootedFilePath("/.files/"+rel, "/")
				b, _ := writeCaseDumps(&testCase{suite: "files", base: strings.ReplaceAll(rel, "/", "~")}, []*parsedFile{{
					fileName:   fileName.AsString(),
					scriptKind: core.GetScriptKindFromFileName(fileName),
					parseOpts: ast.SourceFileParseOptions{
						FileName: fileName,
						PathKey:  tspath.CaseSensitive.PathKey(tspath.RootedPath(fileName)),
					},
					text: text,
				}})
				total.Add(b)
			}
		})
	}
	wg.Wait()
	return len(paths), total.Load()
}

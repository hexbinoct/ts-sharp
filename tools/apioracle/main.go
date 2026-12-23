// The Go side of the comparison of the API's binary syntax trees (`TsSharp.Baselines encode`): reads file names from
// stdin and writes, for each, hashes of what tsgo's encoder makes of it.
//
//	<file> <nodes> <source file> <statements> <decoded>
//
// "source file" is EncodeSourceFile, "statements" EncodeNode of each statement (what typeToTypeNode and the like use),
// "decoded" the source file after DecodeSourceFile, encoded again.
package main

import (
	"bufio"
	"crypto/sha256"
	"fmt"
	"os"
	"runtime"
	"strings"
	"sync"

	"github.com/microsoft/TypeScript/tsc/internal/api/encoder"
	"github.com/microsoft/TypeScript/tsc/internal/ast"
	"github.com/microsoft/TypeScript/tsc/internal/core"
	"github.com/microsoft/TypeScript/tsc/internal/parser"
	"github.com/microsoft/TypeScript/tsc/internal/tspath"
	"github.com/microsoft/TypeScript/tsc/internal/vfs/osvfs"
	"github.com/zeebo/xxh3"
)

func main() {
	if len(os.Args) == 3 {
		_, data, again := encode(os.Args[2])
		if os.Args[1] == "-redump" {
			data = again
		}
		os.Stdout.Write(data)
		return
	}
	var files []string
	scanner := bufio.NewScanner(os.Stdin)
	for scanner.Scan() {
		files = append(files, scanner.Text())
	}
	results := make([]string, len(files))
	var wg sync.WaitGroup
	limit := make(chan struct{}, runtime.GOMAXPROCS(0))
	for i, file := range files {
		wg.Add(1)
		limit <- struct{}{}
		go func() {
			defer wg.Done()
			defer func() { <-limit }()
			defer func() {
				if r := recover(); r != nil {
					results[i] = fmt.Sprintf("%s panic", file)
				}
			}()
			results[i], _, _ = encode(file)
		}()
	}
	wg.Wait()
	fmt.Println(strings.Join(results, "\n"))
}

func encode(file string) (line string, data []byte, again []byte) {
	fileName := tspath.RootedFilePathFromNormalized(file)
	text, ok := osvfs.FS().ReadFile(fileName)
	if !ok {
		return file + " unreadable", nil, nil
	}
	sourceFile := parser.ParseSourceFile(ast.SourceFileParseOptions{
		FileName:                       fileName,
		PathKey:                        tspath.CaseSensitive.PathKey(fileName.AsPath()),
		ExternalModuleIndicatorOptions: ast.ExternalModuleIndicatorOptions{JSX: len(file)%2 == 0, Force: len(file)%3 == 0}, // some of each
	}, text, core.GetScriptKindFromFileName(fileName))
	sourceFile.Hash = xxh3.HashString128(text)
	data, table, err := encoder.EncodeSourceFile(sourceFile)
	if err != nil {
		panic(err)
	}
	statements := sha256.New()
	for _, statement := range sourceFile.Statements.Nodes {
		encoded, _, err := encoder.EncodeNode(statement, sourceFile)
		if err != nil {
			panic(err)
		}
		statements.Write(encoded)
	}
	decoded, err := encoder.DecodeSourceFile(data)
	if err != nil {
		return fmt.Sprintf("%s %d %x %x %v", file, len(table.Nodes), sha256.Sum256(data), statements.Sum(nil), err), data, nil
	}
	again, _, err = encoder.EncodeSourceFile(decoded)
	if err != nil {
		panic(err)
	}
	return fmt.Sprintf("%s %d %x %x %x", file, len(table.Nodes), sha256.Sum256(data), statements.Sum(nil), sha256.Sum256(again)), data, again
}

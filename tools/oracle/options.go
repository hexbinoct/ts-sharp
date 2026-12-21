package main

// -modes options: dumps the command-line option tables the compiler test harness uses
// (tsoptions.OptionsDeclarations plus the harness extras in harnessutil.go) and the
// compilerTestVaryBy set, as JSON. scripts/gen_harness_options.py turns this into
// tests/TsSharp.Baselines/Generated/HarnessOptionData.g.cs.

import (
	"encoding/json"
	"fmt"
	"os"
	"slices"

	"github.com/microsoft/TypeScript/tsc/internal/tsoptions"
)

type jsonEnumEntry struct {
	Key   string `json:"key"`
	Value string `json:"value"` // "%T:%v" of the Go value; equal strings <=> equal values
}

type jsonOption struct {
	Name        string          `json:"name"`
	Kind        string          `json:"kind"`
	RootedPath  bool            `json:"rootedPath,omitempty"`
	Enum        []jsonEnumEntry `json:"enum,omitempty"`
	ElementKind string          `json:"elementKind,omitempty"`
	ElementEnum []jsonEnumEntry `json:"elementEnum,omitempty"`
	ElementPath bool            `json:"elementRootedPath,omitempty"`
}

type jsonOptions struct {
	CompilerOptions []jsonOption `json:"compilerOptions"`
	VaryBy          []string     `json:"varyBy"`
}

func enumEntries(o *tsoptions.CommandLineOption) []jsonEnumEntry {
	m := o.EnumMap()
	if m == nil {
		return nil
	}
	var result []jsonEnumEntry
	for k, v := range m.Entries() {
		result = append(result, jsonEnumEntry{Key: k, Value: fmt.Sprintf("%T:%v", v, v)})
	}
	return result
}

func toJSONOption(o *tsoptions.CommandLineOption) jsonOption {
	j := jsonOption{Name: o.Name, Kind: string(o.Kind), RootedPath: o.PathKind.IsRooted(), Enum: enumEntries(o)}
	if e := o.Elements(); e != nil {
		j.ElementKind = string(e.Kind)
		j.ElementEnum = enumEntries(e)
		j.ElementPath = e.PathKind.IsRooted()
	}
	return j
}

func dumpOptions(path string) error {
	var result jsonOptions
	for _, o := range tsoptions.OptionsDeclarations {
		result.CompilerOptions = append(result.CompilerOptions, toJSONOption(o))
	}
	// harnessutil.go: compilerOptions extras
	for _, name := range []string{"allowNonTsExtensions", "noErrorTruncation", "suppressOutputPathCheck", "noCheck"} {
		result.CompilerOptions = append(result.CompilerOptions, jsonOption{Name: name, Kind: "boolean"})
	}
	result.VaryBy = slices.Sorted(func(yield func(string) bool) {
		for k := range loadVaryBy().Keys() {
			if !yield(k) {
				return
			}
		}
	})
	data, err := json.MarshalIndent(result, "", "  ")
	if err != nil {
		return err
	}
	return os.WriteFile(path, append(data, '\n'), 0o644)
}

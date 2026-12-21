package main

// Test-case handling. Exported tsgo harness code is called directly; the few
// unexported pieces of tsc/internal/testrunner (compiler_runner.go,
// test_case_parser.go) and harnessutil (CompileFiles up to program creation)
// are copied here verbatim in logic, with the original function named in a
// comment. Keep them in sync when updating the reference.

import (
	"context"
	"fmt"
	"io/fs"
	"maps"
	"os"
	"path/filepath"
	"regexp"
	"runtime/debug"
	"slices"
	"strings"
	"sync"
	"testing"
	"testing/fstest"

	"github.com/microsoft/TypeScript/tsc/internal/ast"
	"github.com/microsoft/TypeScript/tsc/internal/bundled"
	"github.com/microsoft/TypeScript/tsc/internal/collections"
	"github.com/microsoft/TypeScript/tsc/internal/compiler"
	"github.com/microsoft/TypeScript/tsc/internal/contentmapper"
	"github.com/microsoft/TypeScript/tsc/internal/core"
	"github.com/microsoft/TypeScript/tsc/internal/parser"
	"github.com/microsoft/TypeScript/tsc/internal/repo"
	"github.com/microsoft/TypeScript/tsc/internal/testrunner"
	"github.com/microsoft/TypeScript/tsc/internal/testutil/harnessutil"
	"github.com/microsoft/TypeScript/tsc/internal/tsoptions"
	"github.com/microsoft/TypeScript/tsc/internal/tsoptions/tsoptionstest"
	"github.com/microsoft/TypeScript/tsc/internal/tspath"
	"github.com/microsoft/TypeScript/tsc/internal/vfs"
	"github.com/microsoft/TypeScript/tsc/internal/vfs/osvfs"
	"github.com/microsoft/TypeScript/tsc/internal/vfs/vfstest"
)

type testCase struct {
	suite    string // "compiler" or "conformance"
	filename string // absolute, forward slashes (as tsgo's runner sees it)
	base     string // basename; baselines are named after it (flat per suite)
}

// compiler_runner.go: compilerBaselineRegex
var compilerBaselineRegex = regexp.MustCompile(`\.tsx?$`)

// compiler_runner.go: CompilerBaselineRunner.EnumerateTestFiles
func enumerateTestCases(suite string) []*testCase {
	files, err := harnessutil.EnumerateFiles("tests/cases/"+suite, compilerBaselineRegex, true /*recursive*/)
	if err != nil {
		panic("Could not read compiler test files: " + err.Error())
	}
	result := make([]*testCase, 0, len(files))
	for _, f := range files {
		result = append(result, &testCase{suite: suite, filename: f, base: tspath.GetBaseFileName(f)})
	}
	return result
}

// compiler_runner.go: skippedTests (unexported; copied)
var skippedTests = []string{
	"APILibCheck.ts",
	"APISample_Watch.ts",
	"APISample_WatchWithDefaults.ts",
	"APISample_WatchWithOwnWatchHost.ts",
	"APISample_compile.ts",
	"APISample_jsdoc.ts",
	"APISample_linter.ts",
	"APISample_parseConfig.ts",
	"APISample_transform.ts",
	"APISample_watcher.ts",
	"preserveUnusedImports.ts",
	"noCrashWithVerbatimModuleSyntaxAndImportsNotUsedAsValues.ts",
	"verbatimModuleSyntaxCompat.ts",
	"verbatimModuleSyntaxCompat2.ts",
	"verbatimModuleSyntaxCompat3.ts",
	"verbatimModuleSyntaxCompat4.ts",
	"preserveValueImports.ts",
	"preserveValueImports_importsNotUsedAsValues.ts",
	"preserveValueImports_errors.ts",
	"preserveValueImports_mixedImports.ts",
	"preserveValueImports_module.ts",
	"importsNotUsedAsValues_error.ts",
	"alwaysStrictNoImplicitUseStrict.ts",
	"nonPrimitiveIndexingWithForInSupressError.ts",
	"parameterInitializerBeforeDestructuringEmit.ts",
	"mappedTypeUnionConstraintInferences.ts",
	"lateBoundConstraintTypeChecksCorrectly.ts",
	"keyofDoesntContainSymbols.ts",
	"noStrictGenericChecks.ts",
	"noImplicitUseStrict_umd.ts",
	"noImplicitUseStrict_system.ts",
	"noImplicitUseStrict_es6.ts",
	"noImplicitUseStrict_commonjs.ts",
	"noImplicitAnyIndexingSuppressed.ts",
	"excessPropertyErrorsSuppressed.ts",
	"moduleNoneDynamicImport.ts",
	"moduleNoneErrors.ts",
	"noErrorUsingImportExportModuleAugmentationInDeclarationFile1.ts",
	"noErrorUsingImportExportModuleAugmentationInDeclarationFile2.ts",
	"noErrorUsingImportExportModuleAugmentationInDeclarationFile3.ts",
	"requireOfJsonFileWithModuleEmitNone.ts",
	"requireOfJsonFileWithModuleNodeResolutionEmitNone.ts",
}

// loadVaryBy rebuilds compiler_runner.go's compilerTestVaryBy: the generated
// (unexported) compilerVaryBy list from options_generated.go plus the two
// harness options. The list is read from the reference source so it can never
// drift from it.
func loadVaryBy() *collections.Set[string] {
	path := filepath.Join(repo.RootPath(), "internal", "testrunner", "options_generated.go")
	data, err := os.ReadFile(path)
	if err != nil {
		panic(err)
	}
	text := string(data)
	start := strings.Index(text, "NewSetFromItems(")
	if start < 0 {
		panic("compilerVaryBy not found in " + path)
	}
	end := strings.Index(text[start:], ")")
	items := regexp.MustCompile(`"([^"]+)"`).FindAllStringSubmatch(text[start:start+end], -1)
	s := collections.NewSetFromItems[string]()
	for _, m := range items {
		s.Add(m[1])
	}
	if s.Len() < 50 {
		panic("compilerVaryBy looks wrong")
	}
	s.Add("checkorder")
	s.Add("runexternalcode")
	return s
}

// test_case_parser.go: optionRegex / extractCompilerSettings (unexported; copied)
var optionRegex = regexp.MustCompile(`(?m)^\/{2}\s*@(\w+)\s*:\s*([^\r\n]*)`)

func extractCompilerSettings(content string) map[string]string {
	opts := make(map[string]string)
	for _, match := range optionRegex.FindAllStringSubmatch(content, -1) {
		opts[strings.ToLower(match[1])] = strings.TrimSuffix(strings.TrimSpace(match[2]), ";")
	}
	return opts
}

type testUnit struct {
	content string
	name    string
}

type testCaseContent struct {
	testUnitData         []*testUnit
	tsConfig             *tsoptions.ParsedCommandLine
	tsConfigFileUnitData *testUnit
	symlinks             map[string]string
}

// compiler_runner.go: srcFolder
var srcFolder = tspath.RootedDirectoryPathFromNormalized("/.src")

// test_case_parser.go: makeUnitsFromTest (unexported; copied)
func makeUnitsFromTest(code string, fileName string, configuration harnessutil.TestConfiguration) testCaseContent {
	testUnits, symlinks, rawCurrentDirectory, globalOptions, _ := testrunner.ParseTestFilesAndSymlinks(
		code,
		fileName,
		func(filename string, content string, fileOptions map[string]string) (*testUnit, error) {
			return &testUnit{content: content, name: filename}, nil
		},
	)

	currentDirectory := srcFolder
	if rawCurrentDirectory != "" {
		currentDirectory = tspath.ToRootedDirectoryPath(rawCurrentDirectory, srcFolder)
	}

	allFiles := make(map[string]string)
	for _, data := range testUnits {
		allFiles[tspath.ToRootedFilePath(data.name, currentDirectory).AsString()] = data.content
	}
	configFS := tsoptionstest.NewVFSWithSymlinks(allFiles, symlinks, currentDirectory, tspath.CaseSensitive)

	runExternalCode, ok := configuration["runexternalcode"]
	if !ok {
		runExternalCode = globalOptions["runexternalcode"]
	}
	var existingOptions *core.CompilerOptions
	if runExternalCode == "true" {
		existingOptions = &core.CompilerOptions{RunExternalCode: core.TSTrue}
	}

	var tsConfig *tsoptions.ParsedCommandLine
	var tsConfigFileUnitData *testUnit
	for i, data := range testUnits {
		if harnessutil.GetConfigNameFromFileName(data.name) != "" {
			configFileName := tspath.ToRootedFilePath(data.name, currentDirectory)
			path := configFS.CaseSensitivity().PathKey(tspath.RootedPath(configFileName))
			configJson := parser.ParseSourceFile(ast.SourceFileParseOptions{
				FileName: configFileName,
				PathKey:  path,
			}, data.content, core.ScriptKindJSON)
			tsConfigSourceFile := &tsoptions.TsConfigSourceFile{
				SourceFile: configJson,
			}
			configDir := configFileName.Directory()
			tsConfig = tsoptions.ParseJsonSourceFileConfigFileContent(
				tsConfigSourceFile,
				tsoptions.NewDefaultParseConfigHost(configFS),
				configDir,
				existingOptions,
				nil,
				nil,
				nil,
			)
			tsConfigFileUnitData = data
			testUnits = slices.Delete(testUnits, i, i+1)
			break
		}
	}

	return testCaseContent{
		testUnitData:         testUnits,
		tsConfig:             tsConfig,
		tsConfigFileUnitData: tsConfigFileUnitData,
		symlinks:             symlinks,
	}
}

// compiler_runner.go: requireStr / referencesRegex
var (
	requireStr      = "require("
	referencesRegex = regexp.MustCompile(`reference\spath`)
)

// harnessutil.go: testLibFolder / testLibFolderMap (unexported; copied)
const testLibFolder = "/.lib"

var testLibFolderMap = sync.OnceValue(func() map[string]any {
	testfs := make(map[string]any)
	libfs := os.DirFS(filepath.Join(repo.TestDataPath(), "tests", "lib"))
	err := fs.WalkDir(libfs, ".", func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			return nil
		}
		content, err := fs.ReadFile(libfs, path)
		if err != nil {
			return err
		}
		testfs[testLibFolder+"/"+path] = &fstest.MapFile{Data: content}
		return nil
	})
	if err != nil {
		panic(fmt.Sprintf("Failed to read lib dir: %v", err))
	}
	return testfs
})

// harnessutil.go: cachedCompilerHost. Only lib files are cached.
type cachingHost struct {
	compiler.CompilerHost
}

var libSourceFileCache collections.SyncMap[harnessutil.SourceFileCacheKey, *ast.SourceFile]

func (h *cachingHost) GetSourceFile(opts ast.SourceFileParseOptions) *ast.SourceFile {
	text, ok := h.FS().ReadFile(opts.FileName)
	if !ok {
		return nil
	}
	scriptKind := core.GetScriptKindFromFileName(opts.FileName)
	if scriptKind == core.ScriptKindUnknown {
		panic("Unknown script kind for file  " + opts.FileName.AsString())
	}
	fileName := opts.FileName.AsString()
	if !tspath.ContainsPath(h.DefaultLibraryPath().AsString(), fileName, h.FS().CaseSensitivity()) && !tspath.ContainsPath(testLibFolder, fileName, h.FS().CaseSensitivity()) {
		return parser.ParseSourceFile(opts, text, scriptKind)
	}
	key := harnessutil.GetSourceFileCacheKey(opts, text, scriptKind)
	if cached, ok := libSourceFileCache.Load(key); ok {
		return cached
	}
	sourceFile := parser.ParseSourceFile(opts, text, scriptKind)
	result, _ := libSourceFileCache.LoadOrStore(key, sourceFile)
	return result
}

// parsedFile is one distinct parse input found in a Program.
type parsedFile struct {
	fileName   string
	scriptKind core.ScriptKind
	parseOpts  ast.SourceFileParseOptions
	text       string
}

func (f *parsedFile) key() string {
	o := f.parseOpts.ExternalModuleIndicatorOptions
	return fmt.Sprintf("%s|%d|%t|%t", f.fileName, f.scriptKind, o.JSX, o.Force)
}

// processCase handles one test file: every configuration is run in its own subtest so that
// harness Fatal/Skip calls affect only that configuration, exactly like the real runner.
func processCase(t *testing.T, c *testCase, varyBy *collections.Set[string]) (status *caseStatus, nFiles int, nBytes int64, crashed bool) {
	status = &caseStatus{suite: c.suite, base: c.base}
	if slices.Contains(skippedTests, c.base) {
		status.lines = append(status.lines, c.base+"\tskipped-test")
		return status, 0, 0, false
	}

	var files []*parsedFile
	seen := map[string]bool{}
	var programDump *strings.Builder
	if flags.modes["program"] {
		programDump = &strings.Builder{}
	}

	t.Run(c.suite+"/"+c.base, func(t *testing.T) {
		var content string
		var configurations []*harnessutil.NamedTestConfiguration
		ok := runGuarded(t, func(t *testing.T) {
			text, ok := osvfs.FS().ReadFile(tspath.RootedFilePathFromNormalized(c.filename))
			if !ok {
				panic("Could not read test file: " + c.filename)
			}
			content = text
			settings := extractCompilerSettings(content)
			configurations = harnessutil.GetFileBasedTestConfigurations(t, settings, varyBy)
		}, func(s string) {
			status.lines = append(status.lines, "*\t"+s)
			crashed = crashed || strings.HasPrefix(s, "crash")
		})
		if !ok {
			return
		}
		slices.SortFunc(configurations, func(a, b *harnessutil.NamedTestConfiguration) int { return strings.Compare(a.Name, b.Name) })
		if len(configurations) == 0 {
			configurations = []*harnessutil.NamedTestConfiguration{nil}
		}
		for _, config := range configurations {
			configuredName := configuredNameOf(c.base, config)
			var programFiles []*parsedFile
			var options *core.CompilerOptions
			var built *builtProgram
			ok := runGuarded(t, func(t *testing.T) {
				programFiles, options, built = buildProgramFiles(t, c, content, config)
			}, func(s string) {
				status.lines = append(status.lines, configuredName+"\t"+s)
				crashed = crashed || strings.HasPrefix(s, "crash")
				if programDump != nil {
					dumpProgram(programDump, configuredName, s, nil)
				}
			})
			if !ok {
				continue
			}
			// Same skip decision as the runner (harnessutil.SkipUnsupportedCompilerOptions).
			line := "ok"
			runGuarded(t, func(t *testing.T) {
				harnessutil.SkipUnsupportedCompilerOptions(t, options)
			}, func(s string) {
				if s == "skip" {
					s = "skip: " + skipReason(options)
				}
				line = s
			})
			status.lines = append(status.lines, configuredName+"\t"+line)
			if programDump != nil {
				dumpProgram(programDump, configuredName, line, built)
			}
			for _, f := range programFiles {
				if k := f.key(); !seen[k] {
					seen[k] = true
					files = append(files, f)
				}
			}
		}
	})

	if programDump != nil && programDump.Len() > 0 {
		path := filepath.Join(flags.out, "program", c.suite, c.base+".txt")
		if err := os.WriteFile(path, []byte(programDump.String()), 0o644); err != nil {
			panic(err)
		}
		nBytes += int64(programDump.Len())
	}
	if len(files) > 0 {
		b, crash := writeCaseDumps(c, files)
		nBytes += b
		if crash != "" {
			crashed = true
			status.lines = append(status.lines, "*\tcrash(dump): "+crash)
		}
	}
	return status, len(files), nBytes, crashed
}

// runGuarded runs f in a subtest, recovering panics. report receives "skip", "fatal" or
// "crash: <message>" when f does not complete normally.
func runGuarded(t *testing.T, f func(t *testing.T), report func(string)) bool {
	completed := false
	var crash string
	var skipped, failed bool
	t.Run("step", func(t *testing.T) {
		defer func() {
			if r := recover(); r != nil {
				crash = fmt.Sprintf("%v", r)
				stack := string(debug.Stack())
				t.Logf("panic: %v\n%s", r, stack)
			}
			skipped = t.Skipped()
			failed = t.Failed()
		}()
		f(t)
		completed = true
	})
	switch {
	case crash != "":
		report("crash: " + firstLine(crash))
		return false
	case skipped:
		report("skip")
		return false
	case failed || !completed:
		report("fatal")
		return false
	}
	return true
}

func firstLine(s string) string {
	if i := strings.IndexAny(s, "\r\n"); i >= 0 {
		s = s[:i]
	}
	return strings.ReplaceAll(s, "\t", " ")
}

// compiler_runner.go: newCompilerTest configuredName
func configuredNameOf(basename string, config *harnessutil.NamedTestConfiguration) string {
	if config == nil || config.Name == "" {
		return basename
	}
	extname := tspath.GetAnyExtensionFromPath(basename, nil, tspath.CaseSensitive)
	return fmt.Sprintf("%s(%s)%s", basename[:len(basename)-len(extname)], config.Name, extname)
}

// harnessutil.go: SkipUnsupportedCompilerOptions, reason text only (the decision is made by
// calling the real function).
func skipReason(options *core.CompilerOptions) string {
	switch options.Module {
	case core.ModuleKindUMD, core.ModuleKindSystem:
		return fmt.Sprintf("unsupported module kind %s", options.Module)
	}
	switch options.ModuleResolution {
	case core.ModuleResolutionKindNode10, core.ModuleResolutionKindClassic:
		return fmt.Sprintf("unsupported module resolution kind %d", options.ModuleResolution)
	}
	if options.ESModuleInterop.IsFalse() {
		return "esModuleInterop=false is unsupported"
	}
	if options.AllowSyntheticDefaultImports.IsFalse() {
		return "allowSyntheticDefaultImports=false is unsupported"
	}
	if options.BaseUrl != "" {
		return "unsupported baseUrl"
	}
	if options.Target == core.ScriptTargetES5 {
		return fmt.Sprintf("unsupported target %s", options.Target)
	}
	if options.AlwaysStrict.IsFalse() {
		return "alwaysStrict=false is unsupported"
	}
	return "unknown"
}

// buildProgramFiles follows compiler_runner.go runSingleConfigTest/newCompilerTest and
// harnessutil.CompileFiles/CompileFilesEx up to (and including) program construction.
func buildProgramFiles(t *testing.T, c *testCase, content string, namedConfiguration *harnessutil.NamedTestConfiguration) ([]*parsedFile, *core.CompilerOptions, *builtProgram) {
	var configuration harnessutil.TestConfiguration
	if namedConfiguration != nil {
		configuration = maps.Clone(namedConfiguration.Config)
	}
	payload := makeUnitsFromTest(content, c.filename, configuration)

	// newCompilerTest
	harnessConfig := configuration
	currentDirectory := srcFolder
	if rawCurrentDirectory := harnessConfig["currentdirectory"]; rawCurrentDirectory != "" {
		currentDirectory = tspath.ToRootedDirectoryPath(rawCurrentDirectory, srcFolder)
	}
	units := payload.testUnitData
	var toBeCompiled, otherFiles []*harnessutil.TestFile
	var tsConfig *tsoptions.ParsedCommandLine
	if payload.tsConfig != nil {
		tsConfig = payload.tsConfig
		for _, unit := range units {
			if slices.Contains(tsConfig.ParsedConfig.FileNames, tspath.ToRootedFilePath(unit.name, currentDirectory)) {
				toBeCompiled = append(toBeCompiled, createHarnessTestFile(unit, currentDirectory))
			} else {
				otherFiles = append(otherFiles, createHarnessTestFile(unit, currentDirectory))
			}
		}
	} else {
		baseUrl, ok := harnessConfig["baseurl"]
		if ok && !tspath.IsRootedDiskPath(baseUrl) {
			harnessConfig["baseurl"] = tspath.ToRootedDirectoryPath(baseUrl, currentDirectory).AsString()
		}
		lastUnit := units[len(units)-1]
		if harnessConfig["noimplicitreferences"] != "" ||
			strings.Contains(lastUnit.content, requireStr) ||
			referencesRegex.MatchString(lastUnit.content) {
			toBeCompiled = append(toBeCompiled, createHarnessTestFile(lastUnit, currentDirectory))
			for _, unit := range units[:len(units)-1] {
				otherFiles = append(otherFiles, createHarnessTestFile(unit, currentDirectory))
			}
		} else {
			toBeCompiled = core.Map(units, func(unit *testUnit) *harnessutil.TestFile { return createHarnessTestFile(unit, currentDirectory) })
		}
	}

	// harnessutil.CompileFiles
	var compilerOptions *core.CompilerOptions
	if tsConfig != nil {
		compilerOptions = tsConfig.ParsedConfig.CompilerOptions.Clone()
	}
	if compilerOptions == nil {
		compilerOptions = &core.CompilerOptions{}
	}
	if compilerOptions.NewLine == core.NewLineKindNone {
		compilerOptions.NewLine = core.NewLineKindCRLF
	}
	if compilerOptions.SkipDefaultLibCheck == core.TSUnknown {
		compilerOptions.SkipDefaultLibCheck = core.TSTrue
	}
	compilerOptions.NoErrorTruncation = core.TSTrue
	harnessOptions := harnessutil.HarnessOptions{CaseSensitivity: tspath.CaseSensitive, CurrentDirectory: currentDirectory}
	if harnessConfig != nil {
		harnessutil.SetOptionsFromTestConfig(t, harnessConfig, compilerOptions, &harnessOptions, currentDirectory, false)
	}

	// harnessutil.CompileFilesEx
	var programFileNames []tspath.RootedFilePath
	for _, file := range toBeCompiled {
		fileName := tspath.ToRootedFilePath(file.UnitName, currentDirectory)
		if !fileName.ExtensionIs(tspath.ExtensionJson) && !fileName.ExtensionIs(tspath.ExtensionTsBuildInfo) {
			programFileNames = append(programFileNames, fileName)
		}
	}
	includeLibDir := core.Some(toBeCompiled, func(file *harnessutil.TestFile) bool { return strings.Contains(file.Content, testLibFolder+"/") })
	for _, libFile := range harnessOptions.LibFiles {
		if libFile == "lib.d.ts" && compilerOptions.NoLib != core.TSTrue {
			continue
		}
		programFileNames = append(programFileNames, currentDirectory.ResolveFile(tspath.CombinePaths(testLibFolder, libFile)))
		includeLibDir = true
	}
	var contentMappers = tsConfigContentMappers(tsConfig)

	testfs := map[string]any{}
	for _, file := range toBeCompiled {
		testfs[tspath.GetNormalizedAbsolutePath(file.UnitName, currentDirectory)] = &fstest.MapFile{Data: []byte(file.Content)}
	}
	for _, file := range otherFiles {
		testfs[tspath.GetNormalizedAbsolutePath(file.UnitName, currentDirectory)] = &fstest.MapFile{Data: []byte(file.Content)}
	}
	for src, target := range payload.symlinks {
		testfs[tspath.GetNormalizedAbsolutePath(src, currentDirectory)] = vfstest.Symlink(tspath.GetNormalizedAbsolutePath(target, currentDirectory))
	}
	if includeLibDir {
		maps.Copy(testfs, testLibFolderMap())
	}
	var fsys vfs.FS = vfstest.FromMap(testfs, harnessOptions.CaseSensitivity)
	fsys = bundled.WrapFS(fsys)

	var configFile *tsoptions.TsConfigSourceFile
	var projectReferences []*core.ProjectReference
	if tsConfig != nil {
		configFile = tsConfig.ConfigFile
		projectReferences = tsConfig.ProjectReferences()
	}
	baseDirectory := currentDirectory
	if tsConfig != nil && tsConfig.BaseDirectory() != "" {
		baseDirectory = tsConfig.BaseDirectory()
	}
	config := tsoptions.NewParsedCommandLine(compilerOptions, programFileNames, projectReferences, baseDirectory, harnessOptions.CaseSensitivity)
	config.ParsedConfig.ContentMappers = contentMappers
	config.ConfigFile = configFile
	if tsConfig != nil {
		config.Errors = tsConfig.Errors
	}
	host := &cachingHost{CompilerHost: compiler.NewCompilerHost(fsys, bundled.LibPath(), nil, nil, nil)}
	program, err := compiler.NewProgram(context.Background(), compiler.ProgramOptions{
		ProgramConfig: compiler.ProgramConfig{Config: config, SingleThreaded: core.TSTrue},
		ProgramHosts:  compiler.ProgramHosts{Host: host},
	})
	if err != nil {
		t.Fatal(err)
	}

	var result []*parsedFile
	for _, f := range program.GetSourceFiles() {
		name := f.FileName().AsString()
		if bundled.IsBundled(name) {
			continue
		}
		if program.GetContentMapper(f) != nil {
			// Content-mapped text comes from running external code; not reproducible from the test file.
			continue
		}
		result = append(result, &parsedFile{
			fileName:   name,
			scriptKind: f.ScriptKind,
			parseOpts:  f.ParseOptions(),
			text:       f.Text(),
		})
	}
	return result, config.CompilerOptions(), &builtProgram{config: config, program: program, currentDirectory: currentDirectory}
}

func tsConfigContentMappers(tsConfig *tsoptions.ParsedCommandLine) []*contentmapper.Mapper {
	if tsConfig != nil && tsConfig.ParsedConfig != nil {
		return tsConfig.ParsedConfig.ContentMappers
	}
	return nil
}

// compiler_runner.go: createHarnessTestFile
func createHarnessTestFile(unit *testUnit, currentDirectory tspath.RootedDirectoryPath) *harnessutil.TestFile {
	return &harnessutil.TestFile{
		UnitName: tspath.ToRootedFilePath(unit.name, currentDirectory).AsString(),
		Content:  unit.content,
	}
}

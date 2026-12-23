// tssharp-oracle: differential oracle for ts-sharp.
//
// This program lives in the ts-sharp repository (tools/oracle) but is compiled
// inside the reference TypeScript checkout (tsc/cmd/tssharp-oracle) because it
// imports tsgo's internal/ packages. scripts/build_oracle.py does the copy and
// the build. See docs/ORACLE.md for the output format.
//
// It walks the compiler and conformance test corpus, splits every test case
// into files exactly as tsgo's compiler test runner does, builds the same
// Program the runner builds for every configuration (without checking), and
// dumps, for every distinct parsed file:
//
//	tokens    raw Scanner.Scan() token stream
//	ast       preorder AST (kind, pos, end, flags, scalar attributes), JSDoc included
//	parsediag parse diagnostics (parse, JS-only, JSDoc)
//	format    formatter edits (on request; see format.go)
//	bind      binder output (symbol tables, symbols, binder flag changes, binder diagnostics)
//
// All positions are UTF-16 code unit offsets.
//
// The program runs its work as subtests of a single test through testing.Main,
// so that harness helpers that need a *testing.T (configuration expansion,
// option parsing, unsupported-option skips) behave exactly as in `go test`.
package main

import (
	"flag"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"runtime"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

type oracleFlags struct {
	out      string
	modes    map[string]bool
	suites   []string
	filter   *regexp.Regexp
	jobs     int
	libs     bool
	quiet    bool
	testLogs string
	files    string
}

var flags oracleFlags

var allModes = []string{"tokens", "ast", "parsediag", "bind", "parents", "program", "format"}

// The format dumps are several times the size of all others, so they are written on request only.
var defaultModes = []string{"tokens", "ast", "parsediag", "bind", "parents", "program"}

func main() {
	fs := flag.NewFlagSet("tssharp-oracle", flag.ExitOnError)
	out := fs.String("out", "", "output directory (required)")
	modes := fs.String("modes", strings.Join(defaultModes, ","), "comma-separated dump modes: tokens,ast,parsediag,bind,parents,program,format; or 'options' to dump the harness option tables as JSON")
	suites := fs.String("suites", "compiler,conformance", "comma-separated suites")
	filter := fs.String("filter", "", "regular expression matched against the test file name (basename)")
	jobs := fs.Int("j", runtime.NumCPU(), "number of parallel workers")
	libs := fs.Bool("libs", true, "also dump the bundled lib files (suite 'libs')")
	files := fs.String("files", "", "also dump the .ts, .tsx, .js... files below this directory (suite 'files')")
	quiet := fs.Bool("quiet", false, "no progress output")
	_ = fs.Parse(os.Args[1:])

	if *out == "" {
		fmt.Fprintln(os.Stderr, "tssharp-oracle: -out is required")
		os.Exit(2)
	}
	abs, err := filepath.Abs(*out)
	if err != nil {
		panic(err)
	}
	flags.out = filepath.ToSlash(abs)
	flags.modes = map[string]bool{}
	for m := range strings.SplitSeq(*modes, ",") {
		m = strings.TrimSpace(m)
		if m == "" {
			continue
		}
		if m != "options" && !slices.Contains(allModes, m) {
			fmt.Fprintf(os.Stderr, "tssharp-oracle: unknown mode %q\n", m)
			os.Exit(2)
		}
		flags.modes[m] = true
	}
	for s := range strings.SplitSeq(*suites, ",") {
		if s = strings.TrimSpace(s); s != "" {
			flags.suites = append(flags.suites, s)
		}
	}
	if *filter != "" {
		flags.filter = regexp.MustCompile(*filter)
	}
	flags.jobs = max(1, *jobs)
	flags.libs = *libs
	flags.quiet = *quiet
	if *files != "" {
		if flags.files, err = filepath.Abs(*files); err != nil {
			panic(err)
		}
	}

	if err := os.MkdirAll(flags.out, 0o755); err != nil {
		panic(err)
	}

	if flags.modes["options"] {
		if err := dumpOptions(filepath.Join(flags.out, "options.json")); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		return
	}

	// Everything the testing package prints (failure logs of subtests) goes to a log file;
	// our own progress goes to stderr.
	flags.testLogs = filepath.Join(flags.out, "test-output.log")
	logFile, err := os.Create(flags.testLogs)
	if err != nil {
		panic(err)
	}
	os.Stdout = logFile

	os.Args = []string{os.Args[0], "-test.paniconexit0=false"}
	testing.Main(
		func(pat, str string) (bool, error) { return true, nil },
		[]testing.InternalTest{{Name: "Oracle", F: runOracle}},
		nil,
		nil,
	)
}

// caseStatus is one line of configs/<suite>.txt.
type caseStatus struct {
	suite, base string
	lines       []string // "<configuredName>\t<status>"
}

func runOracle(t *testing.T) {
	start := time.Now()
	varyBy := loadVaryBy()

	var cases []*testCase
	for _, suite := range flags.suites {
		for _, c := range enumerateTestCases(suite) {
			if flags.filter != nil && !flags.filter.MatchString(c.base) {
				continue
			}
			cases = append(cases, c)
		}
	}

	for mode := range flags.modes {
		for _, suite := range flags.suites {
			if err := os.MkdirAll(filepath.Join(flags.out, mode, suite), 0o755); err != nil {
				panic(err)
			}
		}
	}
	for _, suite := range flags.suites {
		if err := os.MkdirAll(filepath.Join(flags.out, "manifest", suite), 0o755); err != nil {
			panic(err)
		}
	}

	statuses := make([]*caseStatus, len(cases))
	var done, crashed, files atomic.Int64
	var outBytes atomic.Int64

	work := make(chan int)
	var wg sync.WaitGroup
	for range flags.jobs {
		wg.Go(func() {
			for i := range work {
				c := cases[i]
				st, nFiles, nBytes, crash := processCase(t, c, varyBy)
				statuses[i] = st
				files.Add(int64(nFiles))
				outBytes.Add(nBytes)
				if crash {
					crashed.Add(1)
				}
				n := done.Add(1)
				if !flags.quiet && n%500 == 0 {
					fmt.Fprintf(os.Stderr, "  %d/%d cases (%s)\n", n, len(cases), time.Since(start).Round(time.Second))
				}
			}
		})
	}
	for i := range cases {
		work <- i
	}
	close(work)
	wg.Wait()

	libFiles := 0
	if flags.libs {
		n, b := dumpBundledLibs()
		libFiles = n
		outBytes.Add(b)
	}

	if flags.files != "" {
		n, b := dumpDirectory(flags.files)
		files.Add(int64(n))
		outBytes.Add(b)
	}

	// configs/<suite>.txt, in enumeration order.
	if err := os.MkdirAll(filepath.Join(flags.out, "configs"), 0o755); err != nil {
		panic(err)
	}
	bySuite := map[string]*strings.Builder{}
	for _, st := range statuses {
		sb := bySuite[st.suite]
		if sb == nil {
			sb = &strings.Builder{}
			bySuite[st.suite] = sb
		}
		for _, line := range st.lines {
			sb.WriteString(st.base)
			sb.WriteString("\t")
			sb.WriteString(line)
			sb.WriteString("\n")
		}
	}
	for suite, sb := range bySuite {
		if err := os.WriteFile(filepath.Join(flags.out, "configs", suite+".txt"), []byte(sb.String()), 0o644); err != nil {
			panic(err)
		}
	}

	elapsed := time.Since(start)
	summary := fmt.Sprintf("cases=%d parsedFiles=%d libFiles=%d crashedCases=%d outputBytes=%d elapsed=%s jobs=%d\n",
		len(cases), files.Load(), libFiles, crashed.Load(), outBytes.Load(), elapsed.Round(time.Millisecond), flags.jobs)
	if err := os.WriteFile(filepath.Join(flags.out, "summary.txt"), []byte(summary), 0o644); err != nil {
		panic(err)
	}
	fmt.Fprint(os.Stderr, summary)
}

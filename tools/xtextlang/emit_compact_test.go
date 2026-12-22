// Emits the tables of golang.org/x/text/internal/language/compact that TsSharp.XTextLanguage ports, as C#.
// Not compiled here: scripts/gen_xtext_language.py copies this file into a scratch copy of the
// golang.org/x/text module (package internal/language/compact) and runs it with `go test -run TestEmitCSharp`.

package compact

import (
	"fmt"
	"os"
	"strings"
	"testing"
)

func TestEmitCSharp(t *testing.T) {
	out := os.Getenv("XTEXT_EMIT_COMPACT")
	if out == "" {
		t.Skip("XTEXT_EMIT_COMPACT not set")
	}
	var b strings.Builder
	w := func(format string, args ...any) { fmt.Fprintf(&b, format, args...) }

	w("internal static partial class CompactTables\n{\n")
	w("    internal const string SpecialTagsStr = %q;\n", specialTagsStr)
	w("\n    // coreTags (%d elements)\n", len(coreTags))
	w("    internal static ReadOnlySpan<uint> CoreTags =>\n    [\n")
	for i := 0; i < len(coreTags); i += 8 {
		w("       ")
		for j := i; j < i+8 && j < len(coreTags); j++ {
			w(" 0x%08x,", uint32(coreTags[j]))
		}
		w("\n")
	}
	w("    ];\n")
	w("}\n")

	if err := os.WriteFile(out, []byte(b.String()), 0o644); err != nil {
		t.Fatal(err)
	}
}

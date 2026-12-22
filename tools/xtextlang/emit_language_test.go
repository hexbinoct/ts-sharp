// Emits the matcher tables of golang.org/x/text/language that TsSharp.Localization ports, as C#.
// Not compiled here: scripts/gen_xtext_language.py copies this file into a scratch copy of the
// golang.org/x/text module (package language) and runs it with `go test -run TestEmitCSharp`.

package language

import (
	"fmt"
	"os"
	"strings"
	"testing"
)

func TestEmitCSharp(t *testing.T) {
	out := os.Getenv("XTEXT_EMIT_LANGUAGE")
	if out == "" {
		t.Skip("XTEXT_EMIT_LANGUAGE not set")
	}
	var b strings.Builder
	w := func(format string, args ...any) { fmt.Fprintf(&b, format, args...) }

	w("internal static partial class MatchTables\n{\n")
	w("    // Language, region and script IDs of language/tables.go used by the code.\n")
	for _, c := range []struct {
		name string
		v    int
	}{{"en", _en}, {"mo", _mo}, {"nb", _nb}, {"no", _no}, {"sh", _sh}} {
		w("    internal const ushort Lang_%s = %d;\n", c.name, c.v)
	}
	for _, c := range []struct {
		name string
		v    int
	}{{"MD", _MD}} {
		w("    internal const ushort Region_%s = %d;\n", c.name, c.v)
	}
	for _, c := range []struct {
		name string
		v    int
	}{{"Latn", _Latn}, {"Qaai", _Qaai}, {"Zinh", _Zinh}, {"Zzzz", _Zzzz}} {
		w("    internal const ushort Script_%s = %d;\n", c.name, c.v)
	}
	w("\n")
	w("    // regionToGroups (%d elements)\n", len(regionToGroups))
	w("    internal static ReadOnlySpan<byte> RegionToGroups =>\n    [\n")
	for i := 0; i < len(regionToGroups); i += 16 {
		w("       ")
		for j := i; j < i+16 && j < len(regionToGroups); j++ {
			w(" 0x%02x,", regionToGroups[j])
		}
		w("\n")
	}
	w("    ];\n")

	// paradigmLocales as the matcher sees them: after match.go's init() replaced undefined (0) regions with the
	// maximized region of the language.
	w("\n    // paradigmLocales (%d elements), after match.go's init() maximized undefined regions.\n", len(paradigmLocales))
	w("    internal static readonly ushort[][] ParadigmLocales =\n    [\n")
	for _, p := range paradigmLocales {
		w("        [%d, %d, %d],\n", p[0], p[1], p[2])
	}
	w("    ];\n")

	w("\n    // matchLang (%d elements)\n", len(matchLang))
	w("    internal static readonly MutualIntelligibility[] MatchLang =\n    [\n")
	for _, m := range matchLang {
		w("        new(%d, %d, %d, %v),\n", m.want, m.have, m.distance, m.oneway)
	}
	w("    ];\n")

	w("\n    // matchScript (%d elements)\n", len(matchScript))
	w("    internal static readonly ScriptIntelligibility[] MatchScript =\n    [\n")
	for _, m := range matchScript {
		w("        new(%d, %d, %d, %d, %d),\n", m.wantLang, m.haveLang, m.wantScript, m.haveScript, m.distance)
	}
	w("    ];\n")

	w("\n    // matchRegion (%d elements)\n", len(matchRegion))
	w("    internal static readonly RegionIntelligibility[] MatchRegion =\n    [\n")
	for _, m := range matchRegion {
		w("        new(%d, %d, %d, %d),\n", m.lang, m.script, m.group, m.distance)
	}
	w("    ];\n")
	w("}\n")

	if err := os.WriteFile(out, []byte(b.String()), 0o644); err != nil {
		t.Fatal(err)
	}
}

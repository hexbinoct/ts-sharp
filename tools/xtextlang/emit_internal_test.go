// Emits the tables of golang.org/x/text/internal/language that TsSharp.Localization ports, as C#.
// Not compiled here: scripts/gen_xtext_language.py copies this file into a scratch copy of the
// golang.org/x/text module (package internal/language) and runs it with `go test -run TestEmitCSharp`.

package language

import (
	"fmt"
	"os"
	"sort"
	"strings"
	"testing"
)

func TestEmitCSharp(t *testing.T) {
	out := os.Getenv("XTEXT_EMIT_INTERNAL")
	if out == "" {
		t.Skip("XTEXT_EMIT_INTERNAL not set")
	}
	var b strings.Builder
	w := func(format string, args ...any) { fmt.Fprintf(&b, format, args...) }

	w("internal static partial class LangTables\n{\n")
	w("    internal const string CLDRVersion = %q;\n", CLDRVersion)
	w("    internal const int NumLanguages = %d;\n", NumLanguages)
	w("    internal const int NumScripts = %d;\n", NumScripts)
	w("    internal const int NumRegions = %d;\n", NumRegions)
	w("    internal const ushort NonCanonicalUnd = %d;\n", nonCanonicalUnd)
	w("    internal const ushort LangNoIndexOffset = %d;\n", langNoIndexOffset)
	w("    internal const ushort LangPrivateStart = %d;\n", langPrivateStart)
	w("    internal const ushort LangPrivateEnd = %d;\n", langPrivateEnd)
	w("    internal const ushort IsoRegionOffset = %d;\n", isoRegionOffset)
	w("    internal const int NRegionGroups = %d;\n", nRegionGroups)
	w("    internal const int VariantNumSpecialized = %d;\n", variantNumSpecialized)
	w("\n    // Language IDs used by the code.\n")
	for _, c := range []struct {
		name string
		v    int
	}{
		{"en", _en}, {"mo", _mo}, {"nb", _nb}, {"nn", _nn}, {"no", _no}, {"sh", _sh},
		{"jbo", _jbo}, {"ami", _ami}, {"bnn", _bnn}, {"hak", _hak}, {"tlh", _tlh}, {"lb", _lb},
		{"nv", _nv}, {"pwn", _pwn}, {"tao", _tao}, {"tay", _tay}, {"tsu", _tsu}, {"sfb", _sfb},
		{"vgt", _vgt}, {"sgg", _sgg}, {"cmn", _cmn}, {"nan", _nan}, {"hsn", _hsn},
	} {
		w("    internal const ushort Lang_%s = %d;\n", c.name, c.v)
	}
	w("\n    // Script IDs used by the code.\n")
	for _, c := range []struct {
		name string
		v    int
	}{{"Latn", _Latn}, {"Qaaa", _Qaaa}, {"Qaai", _Qaai}, {"Qabx", _Qabx}, {"Zinh", _Zinh}} {
		w("    internal const ushort Script_%s = %d;\n", c.name, c.v)
	}
	w("\n    // Region IDs used by the code.\n")
	for _, c := range []struct {
		name string
		v    int
	}{{"MD", _MD}} {
		w("    internal const ushort Region_%s = %d;\n", c.name, c.v)
	}

	bytesTable := func(name, comment string, data []byte) {
		w("\n    // %s (%d bytes)\n", comment, len(data))
		w("    internal static ReadOnlySpan<byte> %s =>\n    [\n", name)
		for i := 0; i < len(data); i += 16 {
			w("       ")
			for j := i; j < i+16 && j < len(data); j++ {
				w(" 0x%02x,", data[j])
			}
			w("\n")
		}
		w("    ];\n")
	}
	numTable := func(name, typ, comment string, n int, get func(i int) any) {
		w("\n    // %s (%d elements)\n", comment, n)
		w("    internal static ReadOnlySpan<%s> %s =>\n    [\n", typ, name)
		for i := 0; i < n; i += 12 {
			w("       ")
			for j := i; j < i+12 && j < n; j++ {
				w(" %v,", get(j))
			}
			w("\n")
		}
		w("    ];\n")
	}
	structTable := func(name, typ, comment string, n int, get func(i int) string) {
		w("\n    // %s (%d elements)\n", comment, n)
		w("    internal static readonly %s[] %s =\n    [\n", typ, name)
		for i := 0; i < n; i++ {
			w("        new(%s),\n", get(i))
		}
		w("    ];\n")
	}

	bytesTable("Lang", "lang tag.Index", []byte(lang))
	bytesTable("LangNoIndex", "langNoIndex", langNoIndex[:])
	bytesTable("AltLangISO3", "altLangISO3 tag.Index", []byte(altLangISO3))
	numTable("AltLangIndex", "ushort", "altLangIndex", len(altLangIndex), func(i int) any { return altLangIndex[i] })
	structTable("AliasMap", "FromTo", "AliasMap", len(AliasMap), func(i int) string {
		return fmt.Sprintf("%d, %d", AliasMap[i].From, AliasMap[i].To)
	})
	numTable("AliasTypes", "sbyte", "AliasTypes", len(AliasTypes), func(i int) any { return int64(AliasTypes[i]) })
	bytesTable("Script", "script tag.Index", []byte(script))
	bytesTable("SuppressScript", "suppressScript", suppressScript[:])
	bytesTable("RegionTypes", "regionTypes", regionTypes[:])
	bytesTable("RegionISO", "regionISO tag.Index", []byte(regionISO))
	w("\n    internal const string AltRegionISO3 = %q;\n", altRegionISO3)
	numTable("AltRegionIDs", "ushort", "altRegionIDs", len(altRegionIDs), func(i int) any { return altRegionIDs[i] })
	structTable("RegionOldMap", "FromTo", "regionOldMap", len(regionOldMap), func(i int) string {
		return fmt.Sprintf("%d, %d", regionOldMap[i].From, regionOldMap[i].To)
	})
	numTable("M49", "short", "m49", len(m49), func(i int) any { return m49[i] })
	numTable("M49Index", "short", "m49Index", len(m49Index), func(i int) any { return m49Index[i] })
	numTable("FromM49", "ushort", "fromM49", len(fromM49), func(i int) any { return fromM49[i] })

	keys := make([]string, 0, len(variantIndex))
	for k := range variantIndex {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	w("\n    // variantIndex (%d entries)\n", len(keys))
	w("    internal static readonly Dictionary<string, byte> VariantIndex = new(StringComparer.Ordinal)\n    {\n")
	for _, k := range keys {
		w("        [%q] = %d,\n", k, variantIndex[k])
	}
	w("    };\n")

	structTable("LikelyScript", "LikelyLangRegion", "likelyScript", len(likelyScript), func(i int) string {
		x := likelyScript[i]
		return fmt.Sprintf("%d, %d", x.lang, x.region)
	})
	structTable("LikelyLang", "LikelyScriptRegion", "likelyLang", len(likelyLang), func(i int) string {
		x := likelyLang[i]
		return fmt.Sprintf("%d, %d, %d", x.region, x.script, x.flags)
	})
	structTable("LikelyLangList", "LikelyScriptRegion", "likelyLangList", len(likelyLangList), func(i int) string {
		x := likelyLangList[i]
		return fmt.Sprintf("%d, %d, %d", x.region, x.script, x.flags)
	})
	structTable("LikelyRegion", "LikelyLangScript", "likelyRegion", len(likelyRegion), func(i int) string {
		x := likelyRegion[i]
		return fmt.Sprintf("%d, %d, %d", x.lang, x.script, x.flags)
	})
	structTable("LikelyRegionList", "LikelyLangScript", "likelyRegionList", len(likelyRegionList), func(i int) string {
		x := likelyRegionList[i]
		return fmt.Sprintf("%d, %d, %d", x.lang, x.script, x.flags)
	})
	structTable("LikelyRegionGroup", "LikelyTag", "likelyRegionGroup", len(likelyRegionGroup), func(i int) string {
		x := likelyRegionGroup[i]
		return fmt.Sprintf("%d, %d, %d", x.lang, x.region, x.script)
	})
	numTable("RegionContainment", "ulong", "regionContainment", len(regionContainment), func(i int) any { return regionContainment[i] })
	bytesTable("RegionInclusion", "regionInclusion", regionInclusion[:])
	numTable("RegionInclusionBits", "ulong", "regionInclusionBits", len(regionInclusionBits), func(i int) any { return regionInclusionBits[i] })
	w("}\n")

	if err := os.WriteFile(out, []byte(b.String()), 0o644); err != nil {
		t.Fatal(err)
	}
}

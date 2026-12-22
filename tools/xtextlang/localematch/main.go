// Prints how tsgo's localized-diagnostics matcher (tsc/internal/diagnostics/loc_generated.go) resolves
// locale strings: locale.Parse (= language.Parse) followed by matcher.Match over tsgo's 14 supported tags.
// The output is the fixture tests/fixtures/localematch/matches.tsv; scripts/gen_xtext_language.py runs this.
//
// Each output line: Go-quoted input, parsed tag, parse ok, matched index, confidence.
// tsgo uses the index when the confidence is at least Low (index 0 = English = no table).
package main

import (
	"bufio"
	"fmt"
	"os"
	"sort"
	"strings"

	"golang.org/x/text/language"
)

// Same list, in the same order, as loc_generated.go.
var supported = []language.Tag{
	language.English,
	language.MustParse("zh-CN"),
	language.MustParse("zh-TW"),
	language.MustParse("cs-CZ"),
	language.MustParse("de-DE"),
	language.MustParse("es-ES"),
	language.MustParse("fr-FR"),
	language.MustParse("it-IT"),
	language.MustParse("ja-JP"),
	language.MustParse("ko-KR"),
	language.MustParse("pl-PL"),
	language.MustParse("pt-BR"),
	language.MustParse("ru-RU"),
	language.MustParse("tr-TR"),
}

var matcher = language.NewMatcher(supported)

func letters(n int) []string {
	if n == 0 {
		return []string{""}
	}
	var out []string
	for _, p := range letters(n - 1) {
		for c := 'a'; c <= 'z'; c++ {
			out = append(out, p+string(c))
		}
	}
	return out
}

func main() {
	var inputs []string
	seen := map[string]bool{}
	add := func(s ...string) {
		for _, x := range s {
			if !seen[x] {
				seen[x] = true
				inputs = append(inputs, x)
			}
		}
	}

	// The supported tags, their bare languages, in several spellings.
	for _, t := range supported {
		s := t.String()
		base, _ := t.Base()
		add(s, strings.ToLower(s), strings.ToUpper(s), strings.ReplaceAll(s, "-", "_"),
			strings.ToLower(strings.ReplaceAll(s, "-", "_")), base.String(), strings.ToUpper(base.String()),
			base.ISO3())
	}
	add("Zh-Cn", "zH-tW", "ZH_hant", "zh_Hant_TW", "zh-hans-cn", "PT_br", "pt-br", "Cs_cz", "EN-us", "en_GB")

	// Valid 2-letter languages, bare and with the scripts whose IDs do not fit the 8 bits of x/text's compact
	// tag index (Zmth, Zsye, Zsym, Zxxx, Zyyy, Zzzz), which can make a parsed tag come back as another tag.
	var regions []string
	for _, l := range letters(2) {
		if _, err := language.ParseBase(l); err == nil {
			add(l, l+"-Zmth", l+"-Zzzz")
		}
		if r, err := language.ParseRegion(l); err == nil && r.String() == strings.ToUpper(l) {
			regions = append(regions, r.String())
		}
	}
	for _, m := range []string{"001", "002", "019", "021", "029", "142", "150", "151", "154", "155", "419", "840", "250", "999"} {
		regions = append(regions, m)
	}
	sort.Strings(regions)

	// Languages with many regional variants that matter to the matcher, with every region.
	for _, l := range []string{"zh", "pt", "es", "en"} {
		for _, r := range regions {
			add(l + "-" + r)
		}
	}
	// The other supported languages with a sample of regions.
	for _, l := range []string{"cs", "de", "fr", "it", "ja", "ko", "pl", "ru", "tr"} {
		for _, r := range []string{"CZ", "SK", "DE", "AT", "CH", "LI", "LU", "FR", "BE", "CA", "IT", "SM", "JP", "KR", "KP",
			"PL", "RU", "UA", "BY", "KZ", "TR", "CY", "US", "GB", "CN", "TW", "BR", "PT", "ES", "MX", "419", "001", "150", "ZZ", "XA", "QO"} {
			add(l + "-" + r)
		}
	}

	// Scripts.
	var scripts []string
	for _, s := range []string{"Latn", "Cyrl", "Hans", "Hant", "Hani", "Jpan", "Kore", "Hira", "Kana", "Hang", "Arab",
		"Grek", "Hebr", "Deva", "Thai", "Geor", "Armn", "Zyyy", "Zzzz", "Qaaa", "Qaai", "Qabx", "Brai", "Zinh", "Zxxx", "Abcd"} {
		scripts = append(scripts, s)
	}
	for _, l := range []string{"und", "zh", "en", "ja", "ko", "ru", "sr", "pt", "de", "tr", "cs", "uz", "az", "mn", "pa"} {
		for _, s := range scripts {
			add(l + "-" + s)
		}
	}
	for _, s := range []string{"zh-Hans-TW", "zh-Hant-CN", "zh-Hans-HK", "zh-Hant-HK", "zh-Hant-MO", "zh-Hans-SG", "zh-Hant-SG",
		"zh-Hans-US", "zh-Hant-US", "zh-Latn-CN", "sr-Cyrl-RS", "sr-Latn-RS", "ru-Latn-RU", "ja-Latn-JP", "en-Latn-US", "en-Cyrl-US",
		"und-Hant-CN", "und-Hans-TW", "und-Latn-CN", "und-Cyrl-RU", "und-Latn-RU", "und-Jpan-JP", "und-Kore-KR", "und-Hani-CN",
		"und-Hani-TW", "und-Hani-JP", "und-Latn-BR", "und-Latn-PT", "und-Latn-ES", "und-Latn-419", "und-Arab-TR"} {
		add(s)
	}

	// und with every region.
	for _, r := range regions {
		add("und-" + r)
	}

	// Three-letter and deprecated codes, macrolanguages, regional languages.
	add("cmn", "yue", "wuu", "hak", "nan", "gan", "hsn", "lzh", "cmn-Hans", "cmn-Hant", "cmn-TW", "yue-HK", "yue-Hans",
		"zh-cmn", "zh-yue", "zh-min-nan", "zh-guoyu", "zh-hakka", "zh-xiang", "zh-min",
		"eng", "deu", "ger", "fra", "fre", "ita", "jpn", "kor", "pol", "por", "rus", "tur", "ces", "cze", "spa", "zho", "chi",
		"slk", "slo", "ukr", "bel", "hbs", "sh", "mo", "iw", "in", "ji", "jw", "tl", "fil", "no", "nb", "nn", "no-bok", "no-nyn",
		"gsw", "bar", "ksh", "nds", "dsb", "hsb", "ast", "ext", "an", "oc", "co", "frp", "wa", "lmo", "vec", "scn", "nap", "sc",
		"fur", "lld", "szl", "csb", "rue", "crh", "tt", "ba", "cv", "sah", "ce", "os", "kbd", "ady", "udm", "kv", "mhr", "myv",
		"mdf", "chm", "tlh", "jbo", "art-lojban", "i-klingon", "i-default", "i-enochian", "i-mingo", "cel-gaulish", "en-GB-oed",
		"sgn-BE-FR", "sgn-BE-NL", "sgn-CH-DE", "i-ami", "i-bnn", "i-hak", "i-lux", "i-navajo", "i-pwn", "i-tao", "i-tay", "i-tsu",
		"root", "und", "mul", "zxx", "mis", "qaa", "qtz", "abc", "xyz", "ccc", "aaa", "zzz")

	// Variants, extensions, private use.
	add("de-DE-1996", "de-1901", "de-CH-1901", "sl-rozaj", "sl-rozaj-biske", "ca-ES-valencia", "en-US-POSIX", "en_US_POSIX",
		"en-US-u-va-posix", "cs-u-co-phonebk", "de-u-co-phonebk-ka-shifted", "de-u-ka-shifted-co-phonebk", "zh-Hant-TW-u-nu-hanidec",
		"ja-JP-u-ca-japanese", "en-u-rg-gbzzzz", "pt-u-rg-ptzzzz", "zh-u-rg-twzzzz", "zh-HK-u-rg-cnzzzz", "es-t-en", "en-t-zh-hant",
		"x-cs", "x-zh-tw", "x-foo-bar", "cs-x-foo", "zh-TW-x-private", "en-a-bbb-x-a-ccc", "ru-RU-a-aaa-b-bbb", "fr-FR-variant",
		"de-DE-1996-1901", "de-1901-1901", "en-Latn-US-u-co-phonebk-x-foo", "ko-KR-u-co-search", "tr-TR-u-ks-level1",
		"de-1996-1901-u-co-phonebk", "sl-biske-rozaj", "sl-rozaj-biske-1994", "en-u-foo-bar-co-phonebk", "en-u-bar-foo",
		"zh-Hant-TW-u-co-pinyin-nu-hanidec-x-private-use-tag", "cs-CZ-u-ca-gregory-co-standard-cu-czk-ms-metric-nu-latn",
		"pt-BR-a-aaaaaaaa-b-bbbbbbbb-c-cccccccc-d-dddddddd-e-eeeeeeee-x-ffffffff", "ru-t-ru-cyrl-m0-iso-2015", "de-t-eng",
		"rooŴ", "en-ŕ",
		"en-u-rg-gbzzzz-va-posix", "cs-u-rg-czzzzz", "cs-u-rg-skzzzz", "cs-u-rg-abzzzz", "cs-u-rg-sk", "cs-CZ-u-co-phonebk-rg-skzzzz",
		"en-Zzzz-u-rg-gbzzzz", "pa-Zzzz-u-rg-inzzzz", "pa-Zzzz-u-rg-pkzzzz", "ja-Zmth-u-rg-jpzzzz", "zh-Zsye", "zh-Zsym", "zh-Zxxx",
		"zh-Zyyy-TW", "pa-Zzzz-IN", "pa-Zzzz-x-foo", "ca-ES-valencia", "ca-ES-valencia-u-co-trad", "en-US-u-va-posix-co-phonebk")

	// Malformed, environment-style and odd inputs.
	add("", " ", "-", "_", "--", "x", "e", "C", "POSIX", "c", "posix", "en.UTF-8", "en_US.UTF-8", "cs_CZ.UTF-8", "de_DE@euro",
		"ja_JP.eucJP", "zh_CN.GB18030", "C.UTF-8", "en-", "-en", "en--US", "en-US-", "en-u", "en-x", "cs-", "zh-", "zh--TW",
		"toolongtag", "abcdefghi", "en-abcdefghi", "123", "1234", "12", "en-12", "en-1234", "en-12345", "de-AB", "cs-AB", "zh-AB",
		"pt-XY", "xx", "xx-CZ", "xx-TW", "xx-Hant", "zh-Abcd", "zh-Abcd-TW", "en US", " en", "en ", "\ten", "ç", "zh-ç", "日本語",
		"en-US;q=0.5", "de,en", "fr-FR,fr;q=0.9", "*", "en-*", "i", "i-", "x-", "a-b", "u-co-phonebk", "t-en", "en-a", "en-a-b",
		"en-u-co", "en-u-attr", "en-u-cu-usd-cu-eur", "en-u-cu-usd-co-phonebk", "zh-Hant-TW-Hant", "zh-TW-TW", "zh-CN-TW",
		"es-419-MX", "en-Latn-Latn", "sr-Cyrl-Latn", "cs-CZ-CZ", "ja-JP-JP-JP")

	out := bufio.NewWriter(os.Stdout)
	defer out.Flush()
	fmt.Fprintln(out, "# Generated by tools/xtextlang/localematch (scripts/gen_xtext_language.py) with golang.org/x/text v0.44.0. Do not edit.")
	fmt.Fprintln(out, "# input (Go-quoted)\tparsed tag\tparse ok\tmatched index\tconfidence")
	for _, s := range inputs {
		tag, err := language.Parse(s)
		_, index, conf := matcher.Match(tag)
		fmt.Fprintf(out, "%q\t%s\t%v\t%d\t%v\n", s, tag.String(), err == nil, index, conf)
	}
}

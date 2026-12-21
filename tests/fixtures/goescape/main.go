package main

import (
	"fmt"
	"strconv"
	"strings"
	"unicode/utf8"
)

func isDigit(ch rune) bool { return ch >= '0' && ch <= '9' }
func isASCIILetter(ch rune) bool { return ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z' }
func baseName(p string) string { i := strings.LastIndexByte(p, '/'); return p[i+1:] }
func decodeJSStringRune(s string) (rune, int) {
	if len(s) >= 3 && s[0] == 0xED && s[1] >= 0xA0 && s[1] <= 0xBF && s[2] >= 0x80 && s[2] <= 0xBF {
		return 0xD000 | rune(s[1]&0x3F)<<6 | rune(s[2]&0x3F), 3
	}
	return utf8.DecodeRuneInString(s)
}
func sentinel(ch rune) string { return string([]byte{0xED, byte(0x80 | ((ch >> 6) & 0x3F)), byte(0x80 | (ch & 0x3F))}) }
type getLiteralTextFlags int

const (
	getLiteralTextFlagsNone                          getLiteralTextFlags = 0
	getLiteralTextFlagsNeverAsciiEscape              getLiteralTextFlags = 1 << 0
	getLiteralTextFlagsJsxAttributeEscape            getLiteralTextFlags = 1 << 1
	getLiteralTextFlagsTerminateUnterminatedLiterals getLiteralTextFlags = 1 << 2
	getLiteralTextFlagsAllowNumericSeparator         getLiteralTextFlags = 1 << 3
)

type QuoteChar rune

const (
	QuoteCharSingleQuote QuoteChar = '\''
	QuoteCharDoubleQuote QuoteChar = '"'
	QuoteCharBacktick    QuoteChar = '`'
)

var jsxEscapedCharsMap = map[rune]string{
	'"':  "&quot;",
	'\'': "&apos;",
}

var escapedCharsMap = map[rune]string{
	'\t':     `\t`,
	'\v':     `\v`,
	'\f':     `\f`,
	'\b':     `\b`,
	'\r':     `\r`,
	'\n':     `\n`,
	'\\':     `\\`,
	'"':      `\"`,
	'\'':     `\'`,
	'`':      "\\`",
	'$':      `\$`,     // when quoteChar == '`'
	'\u2028': `\u2028`, // lineSeparator
	'\u2029': `\u2029`, // paragraphSeparator
	'\u0085': `\u0085`, // nextLine
}

func encodeJsxCharacterEntity(b *strings.Builder, charCode rune) {
	hexCharCode := strings.ToUpper(strconv.FormatUint(uint64(charCode), 16))
	b.WriteString("&#x")
	b.WriteString(hexCharCode)
	b.WriteByte(';')
}

func encodeUtf16EscapeSequence(b *strings.Builder, charCode rune) {
	hexCharCode := strings.ToUpper(strconv.FormatUint(uint64(charCode), 16))
	b.WriteString(`\u`)
	for i := len(hexCharCode); i < 4; i++ {
		b.WriteByte('0')
	}
	b.WriteString(hexCharCode)
}

// Based heavily on the abstract 'Quote'/'QuoteJSONString' operation from ECMA-262 (24.3.2.2),
// but augmented for a few select characters (e.g. lineSeparator, paragraphSeparator, nextLine)
// Note that this doesn't actually wrap the input in double quotes.
func escapeStringWorker(s string, quoteChar QuoteChar, flags getLiteralTextFlags, b *strings.Builder) {
	pos := 0
	i := 0
	for i < len(s) {
		ch, size := decodeJSStringRune(s[i:])

		escape := false
		if ch >= 0xD800 && ch <= 0xDFFF {
			escape = true
		} else if ch == utf8.RuneError && size == 1 {
			// A stray byte that is not valid UTF-8 (for example, a fragment of a
			// surrogate sentinel left behind by code that sliced the string by
			// byte). Escape it as the Unicode replacement character so the output
			// is always well-formed rather than containing raw invalid bytes.
			escape = true
		}

		// This consists of the first 19 unprintable ASCII characters, canonical escapes, lineSeparator,
		// paragraphSeparator, and nextLine. The latter three are just desirable to suppress new lines in
		// the language service. These characters should be escaped when printing, and if any characters are added,
		// `escapedCharsMap` and/or `jsxEscapedCharsMap` must be updated. Note that this *does not* include the 'delete'
		// character. There is no reason for this other than that JSON.stringify does not handle it either.
		switch ch {
		case '\\':
			if flags&getLiteralTextFlagsJsxAttributeEscape == 0 {
				escape = true
			}
		case '$':
			if quoteChar == QuoteCharBacktick && i+1 < len(s) && s[i+1] == '{' {
				escape = true
			}
		case rune(quoteChar), '\u2028', '\u2029', '\u0085', '\r':
			escape = true
		case '\n':
			if quoteChar != QuoteCharBacktick {
				// Template strings preserve simple LF newlines, still encode CRLF (or CR).
				escape = true
			}
		default:
			if ch <= '\u001f' || flags&getLiteralTextFlagsNeverAsciiEscape == 0 && ch > '\u007f' {
				escape = true
			}
		}

		if escape {
			if pos < i {
				// Write string up to this point
				b.WriteString(s[pos:i])
			}

			switch {
			case flags&getLiteralTextFlagsJsxAttributeEscape != 0:
				if ch == 0 {
					b.WriteString("&#0;")
				} else if match, ok := jsxEscapedCharsMap[ch]; ok {
					b.WriteString(match)
				} else {
					encodeJsxCharacterEntity(b, ch)
				}

			default:
				if ch == '\r' && quoteChar == QuoteCharBacktick && i+1 < len(s) && s[i+1] == '\n' {
					// Template strings preserve simple LF newlines, but still must escape CRLF. Left alone, the
					// above cases for `\r` and `\n` would inadvertently escape CRLF as two independent characters.
					size++
					b.WriteString(`\r\n`)
				} else if ch > 0xffff {
					// encode as surrogate pair
					ch -= 0x10000
					encodeUtf16EscapeSequence(b, (ch&0b11111111110000000000>>10)+0xD800)
					encodeUtf16EscapeSequence(b, (ch&0b00000000001111111111)+0xDC00)
				} else if ch >= 0xD800 && ch <= 0xDFFF {
					encodeUtf16EscapeSequence(b, ch)
				} else if ch == 0 {
					if i+1 < len(s) && isDigit(rune(s[i+1])) {
						// If the null character is followed by digits, print as a hex escape to prevent the result from
						// parsing as an octal (which is forbidden in strict mode)
						b.WriteString(`\x00`)
					} else {
						// Otherwise, keep printing a literal \0 for the null character
						b.WriteString(`\0`)
					}
				} else {
					if match, ok := escapedCharsMap[ch]; ok {
						b.WriteString(match)
					} else {
						encodeUtf16EscapeSequence(b, ch)
					}
				}
			}
			pos = i + size
		}

		i += size
	}

	if pos < i {
		b.WriteString(s[pos:])
	}
}

func EscapeString(s string, quoteChar QuoteChar) string {
	var b strings.Builder
	b.Grow(len(s) + 2)
	escapeStringWorker(s, quoteChar, getLiteralTextFlagsNeverAsciiEscape, &b)
	return b.String()
}

func escapeNonAsciiString(s string, quoteChar QuoteChar) string {
	var b strings.Builder
	b.Grow(len(s) + 2)
	escapeStringWorker(s, quoteChar, getLiteralTextFlagsNone, &b)
	return b.String()
}

func escapeJsxAttributeString(s string, quoteChar QuoteChar) string {
	var b strings.Builder
	b.Grow(len(s) + 2)
	escapeStringWorker(s, quoteChar, getLiteralTextFlagsJsxAttributeEscape|getLiteralTextFlagsNeverAsciiEscape, &b)
	return b.String()
}
func isASCIIWordCharacter(ch rune) bool {
	return isASCIILetter(ch) || isDigit(ch) || ch == '_'
}

func makeIdentifierFromModuleName(moduleName string) string {
	moduleName = baseName(moduleName)
	var builder strings.Builder
	start := 0
	pos := 0
	for pos < len(moduleName) {
		ch := rune(moduleName[pos])
		if pos == 0 && isDigit(ch) {
			builder.WriteByte('_')
		} else if !isASCIIWordCharacter(ch) {
			if start < pos {
				builder.WriteString(moduleName[start:pos])
			}
			builder.WriteByte('_')
			start = pos + 1
		}
		pos++
	}
	if start < pos {
		builder.WriteString(moduleName[start:pos])
	}
	return builder.String()
}
func q(s string) string { return strconv.QuoteToASCII(s) }

func main() {
	type c struct{ name, s string }
	cases := []c{
		{"ls", "a\u2028b"}, {"ps_nel", "a\u2029b\u0085c"}, {"nul", "\x00"}, {"nul_digit", "\x001"}, {"nul_x", "\x00x"},
		{"dollar_brace", "${a}"}, {"dollar", "$a"}, {"dollar_end", "a$"}, {"crlf", "a\r\nb"}, {"lf", "a\nb"}, {"cr", "a\rb"},
		{"emoji", "\U0001F600"}, {"lone_hi", sentinel(0xD800) + "x"}, {"lone_lo", "x" + sentinel(0xDFFF)},
		{"controls", "\b\f\v\x7f\x1b\x01"}, {"backslash", "a\\b"}, {"quotes", "'\"`"}, {"e_acute", "\u00e9"},
		{"ff", "\u00ff\uffff"}, {"maxcp", "\U0010FFFF"}, {"bom", "\ufeff"}, {"mixed", "x\u00e9\U0001F600\n'"},
	}
	quotes := []struct{ n string; q QuoteChar }{{"dq", QuoteCharDoubleQuote}, {"sq", QuoteCharSingleQuote}, {"bt", QuoteCharBacktick}}
	for _, k := range cases {
		for _, qq := range quotes {
			fmt.Printf("%s|%s|E|%s\n", k.name, qq.n, q(EscapeString(k.s, qq.q)))
			fmt.Printf("%s|%s|N|%s\n", k.name, qq.n, q(escapeNonAsciiString(k.s, qq.q)))
			fmt.Printf("%s|%s|J|%s\n", k.name, qq.n, q(escapeJsxAttributeString(k.s, qq.q)))
		}
	}
	for _, m := range []string{"foo", "foo-bar", "./foo/bar.js", "1abc", "\u00e9", "a\U0001F600b", "a\u2028b", "@scope/pkg", "", "9", "a" + sentinel(0xD800) + "b", "a1", "_x$y", "lodash.debounce", "\u4e2d\u6587"} {
		fmt.Printf("MI|%s|%s\n", q(m), q(makeIdentifierFromModuleName(m)))
	}
}

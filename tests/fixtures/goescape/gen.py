import sys
src = open(r"F:/ru/myprojects/dec/ts-sharp/external/TypeScript/tsc/internal/printer/utilities.go", encoding="utf-8").read().split("\n")
# lines 18-197 (1-based): flags, QuoteChar, maps, encoders, worker, Escape*; lines 708-734: isASCIIWordCharacter, makeIdentifierFromModuleName
body = "\n".join(src[17:197]) + "\n" + "\n".join(src[707:734])
body = body.replace("stringutil.DecodeJSStringRune", "decodeJSStringRune").replace("stringutil.IsDigit", "isDigit")
body = body.replace("stringutil.IsASCIILetter", "isASCIILetter").replace("tspath.GetBaseFileName", "baseName")
helpers = r'''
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
'''
main = open(sys.argv[1], encoding="utf-8").read()
out = "package main\n\nimport (\n\t\"fmt\"\n\t\"strconv\"\n\t\"strings\"\n\t\"unicode/utf8\"\n)\n" + helpers + body + "\n" + main
open(sys.argv[2], "w", encoding="utf-8").write(out)

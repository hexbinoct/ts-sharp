import sys, re
def go_unquote(s):
    assert s[0] == '"' and s[-1] == '"'
    s = s[1:-1]; out = []; i = 0
    simple = {'a':'\a','b':'\b','f':'\f','n':'\n','r':'\r','t':'\t','v':'\v','\\':'\\','"':'"',"'":"'"}
    while i < len(s):
        c = s[i]
        if c != '\\': out.append(c); i += 1; continue
        e = s[i+1]
        if e in simple: out.append(simple[e]); i += 2
        elif e == 'x': out.append(chr(int(s[i+2:i+4],16))); i += 4
        elif e == 'u': out.append(chr(int(s[i+2:i+6],16))); i += 6
        elif e == 'U': out.append(chr(int(s[i+2:i+10],16))); i += 10
        else: raise Exception(e)
    return ''.join(out)
def cs(s):
    r = ['"']
    for ch in s:
        o = ord(ch)
        if ch == '\\': r.append('\\\\')
        elif ch == '"': r.append('\\"')
        elif 0x20 <= o < 0x7f: r.append(ch)
        elif o > 0xFFFF:
            o -= 0x10000; r.append('\\u%04X\\u%04X' % (0xD800 + (o >> 10), 0xDC00 + (o & 0x3FF)))
        else: r.append('\\u%04X' % o)
    r.append('"'); return ''.join(r)
inputs = {
 "ls": '"a\\u2028b"', "ps_nel": '"a\\u2029b\\u0085c"', "nul": '"\\0"', "nul_digit": '"\\u00001"', "nul_x": '"\\0x"',
 "dollar_brace": '"${a}"', "dollar": '"$a"', "dollar_end": '"a$"', "crlf": '"a\\r\\nb"', "lf": '"a\\nb"', "cr": '"a\\rb"',
 "emoji": '"\\uD83D\\uDE00"', "lone_hi": '"\\uD800x"', "lone_lo": '"x\\uDFFF"', "controls": '"\\b\\f\\v\\u007F\\u001B\\u0001"',
 "backslash": '"a\\\\b"', "quotes": '"\'\\"`"', "e_acute": '"\\u00E9"', "ff": '"\\u00FF\\uFFFF"', "maxcp": '"\\uDBFF\\uDFFF"',
 "bom": '"\\uFEFF"', "mixed": '"x\\u00E9\\uD83D\\uDE00\\n\'"',
}
qmap = {"dq": "QuoteChar.DoubleQuote", "sq": "QuoteChar.SingleQuote", "bt": "QuoteChar.Backtick"}
fmap = {"E": "'E'", "N": "'N'", "J": "'J'"}
rows = []; mi = []
for line in open(sys.argv[1], encoding='utf-8').read().splitlines():
    p = line.split('|')
    if p[0] == 'MI':
        src = go_unquote(p[1]).encode('utf-8', 'surrogatepass')
        # the sentinel input decodes via surrogatepass to a lone surrogate
        mi.append((cs(src.decode('utf-8','surrogatepass')), cs(go_unquote(p[2]))))
    else:
        rows.append('        { %s, %s, %s, %s }, // %s' % (inputs[p[0]], qmap[p[1]], fmap[p[2]], cs(go_unquote(p[3])), p[0]))
print("    public static TheoryData<string, QuoteChar, char, string> GoOracleEscapeCases => new()\n    {")
print("\n".join(rows))
print("    };\n")
print("    public static TheoryData<string, string> GoOracleModuleNameCases => new()\n    {")
for a, b in mi: print('        { %s, %s },' % (a, b))
print("    };")

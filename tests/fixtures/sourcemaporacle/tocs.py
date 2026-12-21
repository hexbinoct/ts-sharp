# Converts out.txt (written by zz_smoracle_test.go, run inside a copy of tsc/internal/printer with
# SMORACLE_OUT=out.txt) into the C# TheoryData rows of tests/TsSharp.Tests/Printer/PrinterSourceMapTests.cs.
import sys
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
        elif ch == '\n': r.append('\\n')
        elif ch == '\r': r.append('\\r')
        elif ch == '\t': r.append('\\t')
        elif 0x20 <= o < 0x7f: r.append(ch)
        elif o > 0xFFFF:
            o -= 0x10000; r.append('\\u%04X\\u%04X' % (0xD800 + (o >> 10), 0xDC00 + (o & 0x3FF)))
        else: r.append('\\u%04X' % o)
    r.append('"'); return ''.join(r)
for line in open(sys.argv[1], encoding='utf-8').read().splitlines():
    name, text, output, jsx, inl, rem, sm = line.split('\t')
    print('        { %s, %s, %s, %s, %s, %s, %s },' % (cs(name), cs(go_unquote(text)), cs(go_unquote(output)), jsx, inl, rem, cs(go_unquote(sm))))

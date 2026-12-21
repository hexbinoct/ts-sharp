# Differential run of the estransforms port against tsgo over the conformance/compiler test corpus (not committed
# output: it is ~35k rows). Steps:
#   python3 corpus.py cases corpus.tsv                       # inputs: single-file tests x 9 target/option runs
#   (in a scratch copy of the reference module, with zz_esoracle_test.go in place)
#   ESORACLE_IN=corpus.tsv ESORACLE_OUT=corpus.out.tsv go test -run TestZZEsOracle ./internal/transformers/estransforms/
#   python3 corpus.py json corpus.out.tsv corpus.json        # drops inputs tsgo could not parse
#   ESCORPUS=corpus.json dotnet test --project tests/TsSharp.Tests/TsSharp.Tests.csproj --filter-class '*EsTransformsCorpusDiffTests*'
# Mismatches are written to corpus.json.report.txt.
import json, os, re, sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..', 'external', 'TypeScript', 'tsc', 'testdata', 'tests', 'cases')
DIRS = ['conformance/classes', 'conformance/async', 'conformance/asyncGenerators', 'conformance/emitter', 'conformance/esDecorators',
        'conformance/es2016', 'conformance/es2017', 'conformance/es2018', 'conformance/es2019', 'conformance/es2020', 'conformance/es2021',
        'conformance/es2022', 'conformance/es7', 'conformance/esnext', 'conformance/expressions', 'conformance/statements', 'conformance/es6',
        'conformance/decorators', 'conformance/functions', 'compiler']
RUNS = [('es2015', ''), ('es2017', ''), ('es2019', ''), ('es2021', ''), ('es2022', ''), ('esnext', ''),
        ('es2015', 'define=false'), ('es2022', 'define=false'), ('esnext', 'define=false')]

def cases(path):
    n = 0
    with open(path, 'w', encoding='utf-8') as out:
        for d in DIRS:
            for dp, _, fs in os.walk(os.path.join(ROOT, d)):
                for f in sorted(fs):
                    if not f.endswith('.ts') or f.endswith('.d.ts'):
                        continue
                    p = os.path.join(dp, f)
                    try:
                        text = open(p, encoding='utf-8').read()
                    except Exception:
                        continue
                    # single-file, no module/JSX settings, nothing that needs an EmitResolver or the module transforms
                    if re.search(r'^\s*//\s*@(filename|jsx|module|isolatedModules)', text, re.I | re.M):
                        continue
                    if re.search(r'\b(enum|namespace|module)\s+[A-Za-z_"\']', text) or 'import ' in text or 'require(' in text:
                        continue
                    if len(text) > 6000:
                        continue
                    expdec = re.search(r'^\s*//\s*@experimentalDecorators:\s*true', text, re.I | re.M) is not None
                    body = '\n'.join(l for l in text.split('\n') if not re.match(r'^\s*//\s*@', l))
                    if d == 'compiler' and not re.search(r'class|async|\?\?|\?\.|\*\*|using|for await|\.\.\.|`', body):
                        continue
                    for target, opt in RUNS:
                        opts = ','.join(x for x in [opt, 'expdec' if expdec else ''] if x)
                        rel = os.path.relpath(p, ROOT).replace(os.sep, '/')
                        out.write('%s|%s|%s\t%s\t%s\t%s\n' % (rel, target, opts, target, opts, json.dumps(body, ensure_ascii=False)))
                        n += 1
    print(n, 'rows')

def go_unquote(s):
    assert s[0] == '"' and s[-1] == '"'
    s = s[1:-1]; out = []; i = 0
    simple = {'a': '\a', 'b': '\b', 'f': '\f', 'n': '\n', 'r': '\r', 't': '\t', 'v': '\v', '\\': '\\', '"': '"', "'": "'"}
    while i < len(s):
        c = s[i]
        if c != '\\': out.append(c); i += 1; continue
        e = s[i + 1]
        if e in simple: out.append(simple[e]); i += 2
        elif e == 'x': out.append(chr(int(s[i + 2:i + 4], 16))); i += 4
        elif e == 'u': out.append(chr(int(s[i + 2:i + 6], 16))); i += 6
        elif e == 'U': out.append(chr(int(s[i + 2:i + 10], 16))); i += 10
        else: raise Exception(e)
    return ''.join(out)

def tojson(src, dst):
    rows = []
    for line in open(src, encoding='utf-8').read().split('\n'):
        if not line:
            continue
        name, target, opts, text, output = line.split('\t')
        output = go_unquote(output)
        if output != 'PARSE ERROR':
            rows.append([name, target, opts, go_unquote(text), output])
    json.dump(rows, open(dst, 'w', encoding='utf-8'))
    print(len(rows), 'rows')

if sys.argv[1] == 'cases':
    cases(sys.argv[2])
else:
    tojson(sys.argv[2], sys.argv[3])

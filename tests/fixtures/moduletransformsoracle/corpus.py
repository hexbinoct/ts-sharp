# Differential run of the moduletransforms port against tsgo over the conformance/compiler test corpus (not committed
# output: it is ~45k rows). Every unit (// @filename section) of every test that has module syntax is one input, run
# under the test's own @module (commonjs when absent) and under commonjs, esnext, nodenext and preserve; units of tests
# without module syntax run once, as CommonJS with moduleDetection force. Steps:
#   python3 corpus.py cases corpus.tsv
#   (in a scratch copy of the reference module, with zz_moduleoracle_test.go in place)
#   MODORACLE_IN=corpus.tsv MODORACLE_OUT=corpus.out.tsv go test -run TestZZModuleOracle ./internal/transformers/moduletransforms/
#   python3 corpus.py json corpus.out.tsv corpus.json        # drops inputs tsgo could not parse
#   MODCORPUS=corpus.json dotnet test --project tests/TsSharp.Tests/TsSharp.Tests.csproj --filter-class '*ModuleTransformsCorpusDiffTests*'
# Mismatches are written to corpus.json.report.txt.
import json, os, posixpath, re, sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..', 'external', 'TypeScript', 'tsc', 'testdata', 'tests', 'cases')
DIRS = ['conformance', 'compiler']
MODULES = {'none', 'commonjs', 'amd', 'umd', 'system', 'es2015', 'es2020', 'es2022', 'esnext', 'node16', 'node18', 'node20', 'nodenext', 'preserve'}
TARGETS = {'es2015', 'es2016', 'es2017', 'es2018', 'es2019', 'es2020', 'es2021', 'es2022', 'esnext'}
EXTS = ('.ts', '.tsx', '.mts', '.cts', '.js', '.jsx', '.mjs', '.cjs')
DIRECTIVE = re.compile(r'^\s*//\s*@(\w+)\s*:\s*([^\r\n]*)', re.M)

def first(value):
    return value.split(',')[0].strip().lower()

def units(text):
    # Go: harnessutil test-file splitting, simplified: "// @filename: x" starts a unit; other directives are global.
    options = {}
    result = []
    name = None
    lines = []
    for line in text.split('\n'):
        m = DIRECTIVE.match(line)
        if m:
            key = m.group(1).lower()
            if key == 'filename':
                if name is not None or any(l.strip() for l in lines):
                    result.append((name, '\n'.join(lines)))
                name = m.group(2).strip()
                lines = []
            else:
                options[key] = m.group(2).strip()
            continue
        lines.append(line)
    result.append((name, '\n'.join(lines)))
    return options, result

def cases(path):
    n = 0
    with open(path, 'w', encoding='utf-8') as out:
        for d in DIRS:
            for dp, _, fs in os.walk(os.path.join(ROOT, d)):
                for f in sorted(fs):
                    if not f.endswith(('.ts', '.tsx')) or f.endswith('.d.ts'):
                        continue
                    p = os.path.join(dp, f)
                    try:
                        text = open(p, encoding='utf-8').read().lstrip('\ufeff')
                    except Exception:
                        continue
                    hasModuleSyntax = re.search(r'\b(import|export|require)\b', text) is not None
                    options, us = units(text)
                    base = []
                    target = first(options.get('target', 'esnext'))
                    if target in ('es5', 'es3'):
                        target = 'es2015'
                    if target in TARGETS:
                        base.append('target=' + target)
                    jsx = first(options.get('jsx', ''))
                    if jsx in ('preserve', 'react', 'react-jsx'):
                        base.append('jsx=' + jsx)
                    for key, opt in (('experimentaldecorators', 'expdec'), ('importhelpers', 'importHelpers'),
                                     ('rewriterelativeimportextensions', 'rewrite'), ('isolatedmodules', 'isolated')):
                        if first(options.get(key, '')) == 'true':
                            base.append(opt)
                    detect = first(options.get('moduledetection', ''))
                    if detect in ('force', 'legacy'):
                        base.append('detect=' + detect)
                    pkgtype = ''
                    for uname, utext in us:
                        if uname and uname.endswith('package.json'):
                            m = re.search(r'"type"\s*:\s*"(module|commonjs)"', utext)
                            if m:
                                pkgtype = m.group(1)
                    if pkgtype:
                        base.append('type=' + pkgtype)
                    own = first(options.get('module', 'commonjs'))
                    if own in ('es6',):
                        own = 'es2015'
                    modules = []
                    for m in [own, 'commonjs', 'esnext', 'nodenext', 'preserve']:
                        if m in MODULES and m not in modules:
                            modules.append(m)
                    if not hasModuleSyntax:
                        # Scripts: only as forced CommonJS modules (every other run leaves them alone).
                        if 'detect=' in ','.join(base):
                            continue
                        base.append('detect=force')
                        modules = ['commonjs']
                    rel = os.path.relpath(p, ROOT).replace(os.sep, '/')
                    for i, (uname, utext) in enumerate(us):
                        fileName = uname or ('/' + os.path.splitext(f)[0] + os.path.splitext(f)[1])
                        if not fileName.startswith('/'):
                            fileName = '/' + fileName
                        fileName = posixpath.normpath(fileName.replace('\\', '/'))
                        if not fileName.endswith(EXTS) or re.search(r'\.d\.[cm]?ts$', fileName) or len(utext) > 20000:
                            continue
                        if not utext.strip():
                            continue
                        for m in modules:
                            opts = ','.join(['module=' + m] + base)
                            out.write('%s|%d|%s\t%s\t%s\t%s\n' % (rel, i, opts, fileName, opts, json.dumps(utext, ensure_ascii=False)))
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
        name, fileName, opts, text, output = line.split('\t')
        output = go_unquote(output)
        if output != 'PARSE ERROR':
            rows.append([name, fileName, opts, go_unquote(text), output])
    json.dump(rows, open(dst, 'w', encoding='utf-8'))
    print(len(rows), 'rows')

if sys.argv[1] == 'cases':
    cases(sys.argv[2])
else:
    tojson(sys.argv[2], sys.argv[3])

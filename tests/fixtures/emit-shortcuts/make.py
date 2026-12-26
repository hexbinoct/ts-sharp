#!/usr/bin/env python3
"""Writes small projects whose output depends on what wip/span-data leaves out or looks up only once (docs/SPAN-DATA-REVIEW.md).

    python3 make.py DIR                    # only write the projects
    python3 make.py DIR A=BINARY B=BINARY  # compile them with each compiler and compare: printed text, exit code, all files

The inputs are made here, and not kept as files, since most are about line breaks, a BOM and other characters that editors and git change.
"""
import json
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path

LS, PS, NEL, BOM = "\u2028", "\u2029", "\u0085", "\ufeff"
files = {}


def write_file(path, text):
    path.write_bytes(text.encode("utf-8"))  # write_text has other line ends and another encoding on Windows


def add(name, text):
    files[name] = text


# --- comments: every start that the look at one character has to tell apart, at every place where the printer asks ---
starts = {
    "line": "// c\n", "block": "/* c */", "empty": "/**/", "jsdoc": "/** c */", "triple": "/// c\n", "bang": "/*! c */",
    "slashstar": "/*/ c */", "html": "\n<!-- c\n", "htmlend": "\n--> c\n",
}
spaces = {"none": "", "sp": " ", "tab": "\t", "vt": "\v", "ff": "\f", "nbsp": "\u00a0", "ogham": "\u1680", "ideo": "\u3000", "bom": BOM,
          "nel": NEL, "zwsp": "\u200b", "nl": "\n", "crlf": "\r\n", "cr": "\r", "ls": LS, "ps": PS, "sp_nbsp": " \u00a0 "}
for sn, sp in spaces.items():
    for cn, c in starts.items():
        if cn.startswith("html") and sn not in ("none", "nl", "cr"):
            continue
        s = sp + c
        add(f"comments/{sn}_{cn}.ts",
            s + "export const a = 1" + s + ";" + s + "\n" + s + "function f(" + s + "x" + s + "," + sp + "y = [" + s + "1" + s + ",2" + s + "]"
            + s + ")" + s + "{" + s + "return" + sp + "(x" + s + "+ y" + s + ")" + s + "}" + s + "\n" + s + "interface I {" + s + "a:" + s + "1" + s + ";"
            + s + "}" + s + "\nexport class K" + s + "{" + s + "m" + s + "()" + s + "{ return " + sp + "f" + s + "(" + s + "1" + s + ") }" + s + "p" + s + "=" + s
            + "1" + s + ";}" + s + "\nexport type T =" + s + "{" + s + "x" + s + ":" + s + "I" + s + "}" + s + "|" + s + "2" + s)
for name, text in {
    "shebang": "#!/usr/bin/env node\n// after\nexport const x = 1;\n",
    "shebang_only": "#!/usr/bin/env node",
    "shebang_crlf": "#!/usr/bin/env node\r\n/* a */ export {}\r\n",
    "shebang_ls": "#!/usr/bin/env node" + LS + "/* a */ export {}",
    "shebang_block": "#!/usr/bin/env node\n/* a */ declare const y: 1; /* b */\nexport { y }",
    "shebang_second": "\n#!/usr/bin/env node\nexport const x = 1;\n",
    "bom_shebang": BOM + "#!/usr/bin/env node\n// after\nexport const x = 1;\n",
    "bom_comment": BOM + "// first\nexport const x = 1;",
    "bom_triple": BOM + "/// <reference types=\"nothing\" />\nexport const x = 1;",
    "empty": "", "only_comment": "// only", "only_block": "/* only */", "only_bom": BOM, "only_space": " \n\t",
    "unterminated": "export const x = 1; /* never", "unterminated_star": "export const x = 1; /*", "slash_end": "export const x = 1 /",
    "end_line": "export const x = 1 // end", "end_block": "export const x = 1 /* end */", "end_empty": "export const x = 1/**/",
    "end_cr": "export const x = 1 // end\r", "end_ls": "export const x = 1 // end" + LS + "/* next */",
    "detached": "/* copyright */\n\n/* second */\n\n// third\nimport type { K } from './none_line';\ninterface I {}\n// kept?\nexport const x: K | I = null!;\n",
    "detached_elided": "/*! pinned */\n\n/// <reference path=\"empty.ts\" />\n// a\ninterface A {}\n/// <reference path=\"empty.ts\" />\n// b\ninterface B {}\n// c\nlet z = 1;",
    "conflict": "export let a = 1;\n<<<<<<< HEAD\nexport let b = 1;\n=======\nexport let b = 2;\n>>>>>>> other\nexport let c = 3;\n",
    "conflict3": "export let a = 1;\n<<<<<<< HEAD\nexport let b = 1;\n||||||| base\nexport let b = 0;\n=======\nexport let b = 2;\n>>>>>>> other\n// after\nexport let c = 3;\n",
    "conflict_expr": "export let a = [\n  1,\n<<<<<<< HEAD\n  2,\n=======\n  3,\n>>>>>>> x\n  4];\nlet s = a\n  .map(x => x << 1)\n  >>>\n 0;",
    "stars": "/**\n * a\n ** b\n */\nexport function f(/** p\n * q */ a: number,\n  /* t */ ...b /* u */: any[] /* v */) /* w */ : /* r */ void /* z */ {\n /* only */ }\n/** last",
    "types": "/** T */\nexport type A</* a */ T /* b */ extends /* c */ {} /* d */ = /* e */ {} /* f */> = /* g */ {\n  // first\n  /** x */ readonly x: T; // after x\n  // last\n};\nexport declare namespace N { // open\n  // in\n  const q: 1; // q\n  // end\n}\nexport enum E { /* a */ A /* b */ = /* c */ 1 /* d */, // e\n  /* f */ B, // g\n  // h\n}\n",
    "control": "export let a = /* 1 */ (function /* 2 */ () { /* 3 */ } /* 4 */) /* 5 */ ();\nif /* a */ (a /* b */) /* c */ { /* d */ } /* e */ else /* f */ { // g\n // h\n}\nfor (/* 1 */ let /* 2 */ i = 0 /* 3 */; /* 4 */ i < 1 /* 5 */; /* 6 */ i++ /* 7 */) /* 8 */ ;\nswitch (/* a */ 1 /* b */) { /* c */ case /* d */ 1 /* e */: /* f */ break /* g */; // h\n // i\n default: // j\n}\ntry { /* a */ } /* b */ catch /* c */ { /* d */ } /* e */ finally /* f */ { }\nlabel: /* x */ while (true) { break /* y */ label /* z */; }\nlet t = `a${/* 1 */ 1 /* 2 */}b${ // 3\n 2 /* 4 */ }`;\nlet o = { /* a */ a /* b */ : /* c */ 1 /* d */, /* e */ };\nlet v = /* x */ <any> /* y */ o /* z */ as /* w */ any /* v */;",
    "nul": "export let a = 1;\0/* x */\0 // y\nlet b = 2;",
}.items():
    add(f"comments/file_{name}.ts", text)
add("comments/jsx.tsx", """declare namespace JSX { interface IntrinsicElements { [n: string]: any } }
declare const React: any;
export const a = <div /* 1 */ a /* 2 */ = /* 3 */ "x" /* 4 */ {/* 5 */ ...{} /* 6 */} // 7
> /* text */ // text <!-- text --> {/* only */}{ /* a */ 1 /* b */ } &nbsp; #! /** x */
  <b.c /> <a:b c:d="1"/>  { // line
  } </div>; // end
export const f = <>{/* x */}// y
</>;
""")

# --- names: the text of a name against the text in the file ---
names = ["\u00e9", "e\u0301", "\u4e2d\u6587", "\U00020bb7", "\\u0061b", "\\u{61}b", "a\\u{20bb7}", "\\u00e9", "\u0915\u094d\u0937", "a\u200db", "$_", "ab"]
text = ""
for i, n in enumerate(names):
    text += f"export namespace N{i} {{ export const {n} = {i}; export function /*c*/ {n}f(/*c*/{n}: number,\u00a0{n}2 = {n}) {{ return {{ {n}, {n}x: {n}, q: N{i} . {n} }}; }}\n"
    text += f"  export class {n}C {{ #{n} = 1; get\n{n}() {{ return this.#{n} + this . /*d*/ #{n}; }} static {n}s = {n}C; }}\n  export enum {n}E {{ {n}, {n}y = {n} }}\n  export type {n}T = typeof {n}; }}\n"
    text += f"export const {{ {n}: {n}z{i} = 1, ...{n}r{i} }} = N{i} as any; {n}z{i}; export let ut{i} = N{i}.{n}f({n}z{i});\n"
add("names/names.ts", text)
add("names/imports.ts", "import * as all from './names';\nimport { N0 as \\u0061, N1 as e\u0301, N3, ut4 as \U00020bb7 } from './names';\nexport { \\u0061, e\u0301 as \"a-b\", \U00020bb7, N3 as default };\nexport const s = [\\u0061, e\u0301.e\u0301, \U00020bb7, all.N3.\U00020bb7, a];\n")
add("names/missing.ts", "let = 1; const {a: } = {}; class { } function (") 
add("names/reserved.ts", "export class \\u0063lass1 {} export let \\u{61}wait1 = 1; export let o = { \\u0063lass: 1, 'cl\\u0061ss2': 2, \"\\u{1F600}\": 3, '\U0001F600\u2028': 4, [`\\u0061`]: 5 }; o.\\u0063lass; o?.\\u{63}lass;\nexport type Q = { \\u0063lass: 1; '\\x41': 2 };")

# --- expando assignments, in TypeScript and JavaScript ---
add("expando/a.ts", """export function f() {} f.a = 1; f['b'] = 2; f['c-d'] = 3; f[`e`] = 4; f.f = f; (f.g) = 1; (f as any).h = 1; f.i ??= 2; f.j ||= 1; f.k += 1;
if (Math.random()) { f.nested = 1; } else f.other = 's';
const fn = () => { f.inArrow = 1; };
export const arrow = () => {}; arrow.x = 1; arrow.y = () => {}; arrow.y.z = 1; arrow.default = 1; arrow.class = 2;
export const fe = function () {}; fe.x = 1; fe.prototype = {}; fe.prototype.q = 1;
export class C { static s: number; } (C as any).t = 1; C.s = 2;
export const typed: { (): void; p: number } = () => {}; typed.p = 1;
export let notConst = () => {}; notConst.x = 1;
export var v = () => {}; v.x = 1;
const s = Symbol(); export function sym() {} sym[s] = 1; const key = 'k1'; sym[key] = 1; sym[0] = 1; sym['1'] = 1;
export default function def() {} def.x = 1;
function hidden() {} hidden.x = 1; export const viaType = hidden; export { hidden as renamed };
export namespace N { export function g() {} g.x = 1; namespace M { g.y = 1; } } N.g.z = 1;
export function over(): void; export function over(a: 1): void; export function over(a?: any) {} over.x = 1;
export async function* gen() {} gen.x = 1;
export function a1() { function inner() {} inner.x = 1; return inner; }
export function dup() {} dup.x = 1; dup.x = 's'; export namespace dup { export let y = 1; }
""")
add("expando/global.ts", "function globalFn() {} globalFn.a = 1; var globalVar = () => {}; globalVar.b = 2;\n")
add("expando/globaluser.ts", "globalFn.c = 1; globalVar.d = 1;\n")
add("expando/last.ts", "export function only() {}\nfunction h() { { { [1].forEach(() => { only.deep = 1; }); } } }")
add("expando/none.ts", "export function plain() {} let o = { a: 1 }; o.a = 2; export let p = o.a = 3; const module = { exports: 1 }; module.exports = 2; const exports = { q: 1 }; exports.q = 3; Object.defineProperty(exports, 'z', { value: 1 });\n")
js = {
    "exp_mod": "function A() { this.x = 1; }\nA.stat = 1;\nA.prototype.m = function () { return 1; };\nmodule.exports = A;\nmodule.exports.extra = 2;\n",
    "exp_obj": "/** @typedef {{ a: number }} T */\nmodule.exports = { a: 1, b() {}, /** @type {T} */ c: { a: 1 } };\n",
    "exp_chain": "exports.a = exports.b = exports.c = void 0;\nexports.a = 1; exports.b = () => {}; exports.b.x = 1; module.exports.c = 's'; exports['d-e'] = 1; exports.default = 3; exports.class = 1;\n",
    "exp_this": "this.x = 1; exports.y = 2;\n",
    "exp_def": "Object.defineProperty(exports, '__esModule', { value: true });\nObject.defineProperty(exports, 'get', { get() { return 1; } }); Object.defineProperty(module.exports, 'ro', { value: 1, writable: false });\n",
    "exp_nested": "(() => { if (1) { module.exports = class Foo { constructor() { this.a = 1; } static s = 1; }; } })();\n",
    "exp_twice": "module.exports = 1;\nmodule.exports = 's';\n",
    "exp_require": "const { a } = require('./exp_obj'); const B = require('./exp_mod');\nexports.a = a; exports.B = B; module.exports.n = new B();\n",
    "exp_alias": "const e = module.exports; e.a = 1; var x = module.exports = {}; x.b = 2; exports = module.exports = { z: 1 };\n",
    "esm": "import B from './exp_mod';\nexport const x = 1; export function f() {} f.a = 1; f['b'] = () => {}; exports.q = 1; module.exports = 1;\nexport class K { constructor() { this.a = 1; this['b'] = 2; /** @type {number} */ this.c; } m() { this.d = 1; } static { this.e = 1; } }\n",
    "script": "function G() {} G.a = 1; G.b = {}; G.b.c = 1; var ns = ns || {}; ns.f = function () {}; ns.f.g = 1; const cls = class {}; cls.x = 1;\n",
    "jsdoc": "/**\n * @template T\n * @param {T} a\n * @param {{ b: number, c?: string }} o\n * @returns {asserts a is NonNullable<T>}\n */\nexport function f(a, o) {}\n/** @enum {number} */ export const E = { A: 1 };\n/** @callback Cb\n * @param {number} x\n * @returns {void} */\n/** @type {Cb} */ export const cb = x => {};\n/** @typedef {import('./exp_mod')} Imp */\n/** @import { x as y } from './esm' */\n/** @overload @param {string} a @returns {string} */\n/** @overload @param {number} a @returns {number} */\nexport function ov(a) { return a; }\nov.x = 1;\n/** @satisfies {Cb} */ export const sat = (x) => {};\nexport const cast = /** @type {const} */ (['a']);\n",
    "jsdoc_cjs": "/** @typedef {string | number} U */\n/** @param {U} u */\nfunction f(u) {}\nf.p = /** @type {U} */ (1);\nexports.f = f; exports.g = f; module.exports.h = /** @type {U} */ ('x');\n",
    "this_class": "class Q { constructor() { this.a = 1; } }\nmodule.exports = { Q };\n",
}
for n, t in js.items():
    add(f"js/{n}.js", t)
add("js/one.cjs", "exports.a = 1; function f() {} f.x = 1; exports.f = f;\n")
add("js/two.mjs", "export const a = 1; exports.b = 2; export function f() {} f.x = 1;\n")
add("js/data.json", '{ "a": [1, -2, "x"], "b": null }')
add("js/usejson.ts", "import d from './data.json'; import * as o from './exp_obj'; export const v = d.b, w = o.a, z = o;\n")

# --- transforms: nodes that are shared, made again, or used for both outputs ---
add("transform/all.ts", """/* h */
declare function dec(...a: any[]): any;
export namespace A.B.C { export let x = 1; export namespace D { export const y = x; } } /* t */
export namespace A.B { C.x++; export let { p, q: [r] } = { p: 1, q: [2] }; ({ p, q: [r] } = null!); }
export const enum CE { A = 1, B = A << 2, C = "x" } export enum E { A = CE.B, B = "s".length, C = `t` } let ce = CE.B + E.A;
@dec export class K<T> { // k
  @dec() private static readonly s = 1; /* a */ @dec accessor acc = 2; // b
  constructor(/* p */ @dec public readonly a: number, private b?: string, protected override c = 1) { /* s */ super_(); /* e */ }
  #priv = 1; static #sp = 2; #m() { return this.#priv++ + K.#sp; } get #g() { return 1; } static { this.#sp = 3; } has(o: any) { return #priv in o; }
  @dec async *m(@dec x = await_, ...r: T[]) { yield* this.#m() as any; for await (const y of r as any) { } }
  declare d: number; abs?: () => void; [k: string]: any; "q-r" = 1; [`c${1}`] = 2; static { }
}
declare function super_(): void; declare const await_: any;
export abstract class L extends K<number> { override acc = 1; abstract z(): void; constructor(public x2 = 1) { "use strict"; super(1); this.x2 = super.acc; } arrow = () => super.has(this); async g() { return () => super.m(arguments); } }
export const cls = class { static a = 1; static b = this.a; }; export default class { static n = cls; }
export let o = { ...{ a: 1 }, async f() { await 1; }, *g() {}, get h() { return 1; }, ["c" + 1]: class {} }, { a, ...rest } = o;
export async function f({ a = 1, ...b }: any = {}, [c, ...d]: any[] = []) { try { using u = null!; await using w = null!; } catch { } a ??= b?.c?.[d](...c) ?? 2 ** 3; label: for (const [k, v] of Object.entries(b)) { continue label; } }
export let tag = String.raw`a\\u{61}${1}\\xg`, big = 1_000n, num = 0b1_1 + 0o17 + 1_0.5e1_0, re = /a(?<n>.)/dv;
export import Al = A.B.C; import type { Q } from './other'; import { type Q as Q2, val } from './other'; export type { Q }; export { val as "v v", Q2 }; export * as ns from './other'; export * from './other';
export const sat = { a: 1 } satisfies Q | object, nn = val!, asT = <const>["a"], im = import('./other'), meta = typeof import.meta;
export function gen<T extends { a: 1 }>(this: K<T>, a: T): a is T; export function gen(a: any) { return true; }
declare global { interface Array<T> { extra: T } var gg: number; }
declare module './other' { interface Q { added: 1 } }
""")
add("transform/other.ts", "export interface Q { a: number } export const val = 1; /** @internal */ export const internal = 2; export interface R { /** @internal */ i: 1; j: 2 }\n")
add("transform/infer.ts", """import { K, L, o, E } from './all';
export const x1 = new K<string>(1), x2 = [K, L], x3 = { ...o, k: x1.acc }, x4 = () => E.A; export function r() { return { x1, m: new Map<string, typeof x3>(), f<T>(t: T) { class Z { t = t; #p = 1; } return new Z(); } }; }
export const long = { a: { b: { c: { d: { e: { f: { g: { h: [1, 2, { i: 'x' }] as const } } } } } } } }; export class M { x = r(); get y() { return this.x.m; } set y(v) { } private z = 1; protected w = x3; static q = Symbol.iterator; [Symbol.iterator]() { return [][Symbol.iterator](); } }
""")
add("transform/react.tsx", "import * as React from './r'; export const C = (p: any) => <><p {...p} key='1' a=\"&amp;\\u0061\u00e9\" b='\"'>{...p.c}  text &lt; \u00a0\n  more\n </p><p.x/><p {...{a:1}} {...p} /></>;\n")
add("transform/r.ts", "export declare function createElement(...a: any[]): any; export declare const Fragment: any; declare global { namespace JSX { interface IntrinsicElements { [n: string]: any } } }\n")
add("transform/script.ts", "var glob = 1; namespace S { export var t = glob; } namespace S { export var u = t; } class Sc { static x = S.t; }\n")

# --- lines and columns ---
for n, nl in {"lf": "\n", "crlf": "\r\n", "cr": "\r", "ls": LS, "ps": PS, "mixed": None, "crcrlf": "\r\r\n", "nel": NEL + "\n"}.items():
    body = ["export function f(a: number, b: string) {", "  // one", "  if (a) {", "    return `x", " y ${a", "  } z`; /* m", "  n */", "  }", "", "", "  return [1,", "    2, { a,", "      b }, {", "    }];", "}", "const o = { a: 1,", " b: 2 }; const p = { a: 1, b: 2 }; f(1,", " 'a\\"]
    body += ["b'); class", "Q { a = 1", "b = 2; }", "interface I { a: 1,", "b: 2 }"]
    seps = ["\n", "\r\n", "\r", LS, PS, "\n\r", "\r\n\n"]
    add(f"lines/{n}.ts", "".join(l + (nl or seps[i % 7]) for i, l in enumerate(body)))
gap = [0, 1, 14, 15, 16, 17, 62, 63, 64, 65, 66, 128, 511, 512, 1023, 1024, 32767, 32768]
add("lines/gaps.ts", "".join(f"export const a{g} = {{{' ' * g}x: 1,{' ' * g}y: [1,{' ' * g}2]{chr(10) if g % 2 else ''}}}, b{g} = f{g}(1,{' ' * g}\n2);{' ' * g}function f{g}(...a: any[]) {{{' ' * g}}}\n" for g in gap))
add("lines/tail.ts", "namespace Z { export const a = 1 }" + "\n" * 70000 + "export const far = 1;" + "\n" + " " * 70000 + "export class Far { @far2 m() { return far; } constructor(public x: number) {} static s = 1 }\ndeclare function far2(...a: any[]): any;\nexport function back() { return Far; } back.x = 1;\n")
add("lines/surr.ts", "export const s = '" + "\U0001F600" * 40 + "', t = `" + "\U0001F600" * 40 + "`, u = /\U0001F600/u; export { s as '\U0001F600' };\n")

# --- module format ---
fmt = "import { x } from './x{e}';\nimport fs = require('fs2');\nexport const y = x, z = import('./x{e}'); export { fs };\n"
for d, pkg in {"root": None, "mod": {"type": "module"}, "cjs": {"type": "commonjs"}, "mod/inner": {"name": "i"}, "mod/cjs": {"type": "commonjs"}, "bad": {"type": "weird"}}.items():
    base = "format/" + (d + "/" if d != "root" else "")
    if pkg is not None:
        add(base + "package.json", json.dumps(pkg))
    for e, je in ((".ts", ".js"), (".mts", ".mjs"), (".cts", ".cjs"), (".tsx", ".js")):
        name = "x" if e != ".tsx" else "t"
        add(base + name + e, "export const x = 1; export default x;\n" if e != ".tsx" else "declare namespace JSX { interface IntrinsicElements { [n: string]: any } } declare const React: any; const q = <a/>;\n")
        add(base + "use_" + e[1:] + e, fmt.replace("{e}", je if e != ".tsx" else ".js") + ("const j = 1 as any;\n"))
    add(base + "script.ts", "const notAModule = 1;\n" if d == "root" else "{ const notAModule = 1; }\n")
    add(base + "plain.js", "exports.a = require('./x.cjs');\n")
    add(base + "import.js", "import d, { x } from './x.cjs'; import * as n from './x.mjs'; export { d, x, n };\n")
add("node_modules/fs2/package.json", '{"name":"fs2","version":"1.0.0","types":"index.d.ts","exports":{".":{"import":"./index.mjs","types":"./index.d.ts"}}}')
add("node_modules/fs2/index.d.ts", "declare const fs2: { a: 1 }; export = fs2;\n")

base = {"allowJs": True, "checkJs": True, "declaration": True, "sourceMap": True, "declarationMap": True, "strict": True, "skipLibCheck": True, "rootDir": ".",
        "types": [], "resolveJsonModule": True, "allowImportingTsExtensions": False}
configs = {
    "cjs": {"module": "commonjs", "target": "es2015", "jsx": "react", "esModuleInterop": True, "experimentalDecorators": True, "emitDecoratorMetadata": True, "moduleResolution": "bundler"},
    "node": {"module": "nodenext", "target": "esnext", "jsx": "react-jsx", "stripInternal": True, "newLine": "crlf"},
    "node18": {"module": "node18", "target": "es2022", "jsx": "preserve", "moduleDetection": "force", "removeComments": True, "inlineSourceMap": True, "sourceMap": False, "inlineSources": True},
    "esnext": {"module": "esnext", "target": "es2015", "moduleResolution": "bundler", "jsx": "react-jsxdev", "useDefineForClassFields": True, "verbatimModuleSyntax": True, "moduleDetection": "legacy"},
    "isolated": {"module": "preserve", "target": "es2020", "isolatedDeclarations": True, "allowJs": False, "checkJs": False, "preserveConstEnums": True, "noEmitHelpers": True, "emitBOM": True},
    "nocheck": {"module": "commonjs", "target": "es2017", "moduleResolution": "bundler", "noCheck": True, "jsx": "react-native", "emitDeclarationOnly": False, "incremental": True, "mapRoot": "http://m/", "sourceRoot": "http://s/"},
}

# Files with syntax errors, or with errors for which no declaration file is written: without them, the checker reports its own errors.
broken = ["comments/*_html*.ts", "comments/file_conflict*.ts", "comments/file_nul.ts", "comments/file_s*.ts", "comments/file_unt*.ts", "comments/jsx.tsx",
          "comments/file_bom_shebang.ts", "lines/nel.ts", "lines/crcrlf.ts", "names/missing.ts", "transform/infer.ts", "js/exp_twice.js", "js/exp_alias.js"]
for name in ("cjs", "node", "esnext", "nocheck"):
    configs[name + "_checked"] = {**configs[name], "exclude": broken}


def write(root):
    shutil.rmtree(root, ignore_errors=True)
    for name, text in files.items():
        p = root / name
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(text.encode("utf-8"))
    for name, options in configs.items():
        o = {**base, **options, "outDir": f"out/{name}"}
        exclude = o.pop("exclude", [])
        if "sourceMap" in options:
            o.pop("sourceMap")
        if not o["allowJs"]:
            o.pop("checkJs")
        write_file((root / f"tsconfig.{name}.json"), json.dumps({"compilerOptions": o, "exclude": ["out", "watch", "build", *exclude]}, indent=1))
    # Three projects, one after the other in one process: different options, and the last uses the others.
    for d, text, options, refs in (
        ("one", "export * from './f'; export { default as E } from './esm.mjs'; import f2 = require('./f'); export const o = f2.f.x;\n", {"module": "node16", "target": "es2015"}, []),
        ("two", "import { f } from '../one/index.js'; import E from '../one/esm.mjs'; export const u = { f, E }; export function g() { } g.x = f.x; export { E };\n",
         {"module": "nodenext", "target": "esnext"}, ["../one"]),
        ("three", "import * as o from '../one/index.js'; import t = require('../two/index.js'); export = { o, t };\n", {"module": "nodenext", "target": "es2017", "removeComments": True}, ["../one", "../two"]),
    ):
        p = root / "build" / d
        p.mkdir(parents=True)
        write_file((p / "index.ts"), text)
        write_file((p / "f.ts"), "/** f */ export function f() { } // t\nf.x = 1; export namespace f { export let y = 2; }\n")
        write_file((p / "esm.mts"), "import { f } from './index.js'; export default class E { a = f.x; }\n" if d == "one" else "export { };\n")
        write_file((p / "package.json"), json.dumps({"type": "module" if d == "two" else "commonjs"}))
        write_file((p / "tsconfig.json"), json.dumps({"compilerOptions": {**base, "composite": True, "outDir": "../../out/build/" + d, **options}, "references": [{"path": r} for r in refs]}))
    w = root / "watch"
    w.mkdir()
    write_file((w / "tsconfig.json"), json.dumps({"compilerOptions": {**base, "module": "nodenext", "target": "es2020", "outDir": "../out/watch"}}))
    for name, text in watch_steps[0].items():
        write_file((w / name), text)


# Each step is written while the compiler watches: the format of a file changes with package.json and with its text.
watch_steps = [
    {"package.json": '{"type":"module"}', "a.ts": "import { b } from './b.js';\nexport const a = b; // a\n", "b.ts": "export const b = 1; export default b;\n", "s.ts": "const s = 1;\n", "c.js": "const c = 1;\n",
     "d.cts": "import b = require('./b.js'); export const d = b.b;\n"},
    {"package.json": '{"type":"commonjs"}'},
    {"b.ts": "export function b() { }\nb.x = 1;\n"},
    {"b.ts": "export function b() { }\n"},
    {"c.js": "exports.c = 1; function f() { } f.x = 1; exports.f = f;\n"},
    {"package.json": '{"type":"module"}', "s.ts": "const s = 1; export { };\n"},
    {"b.ts": "/* c */ export let b = 1;\n"},
    {"package.json": "{}"},
]


def watch(binary, root, results):
    """Runs the steps above. The compiler says after each compilation that it waits for changes."""
    out = root / "watch.log"
    with open(out, "wb") as log:
        p = subprocess.Popen([binary, "-p", "watch", "-w", "--preserveWatchOutput", "--pretty", "false"], cwd=root, stdout=log, stderr=log)
    try:
        for i, step in enumerate(watch_steps):
            if i:
                for name, text in step.items():
                    write_file((root / "watch" / name), text)
            for _ in range(200):
                time.sleep(0.1)
                if out.read_bytes().count(b"Watching for file changes") > i:
                    break
            size = -1
            while size != out.stat().st_size:  # two files that are written at once can be two compilations
                size = out.stat().st_size
                time.sleep(1.5)
            for f in sorted((root / "out/watch").glob("*")):
                results[f"watch step {i} > {f.name}"] = f.read_bytes()
    finally:
        p.kill()
        p.wait()
    results["watch > errors"] = b"\n".join(re.findall(rb".*error TS.*", out.read_bytes()))


def main():
    root = Path(sys.argv[1]).resolve()
    if len(sys.argv) < 3:
        write(root)
        return
    runs = [["-p", f"tsconfig.{c}.json", *extra] for c in configs for extra in ([], ["--singleThreaded"])] + [["-b", "build/three"], ["-b", "build/three", "--force"]]
    results = {}
    for spec in sys.argv[2:]:
        label, binary = spec.split("=", 1)
        write(root)
        results[label] = r = {}
        for args in runs:
            shutil.rmtree(root / "out", ignore_errors=True)
            p = subprocess.run([os.path.abspath(binary), *args, "--pretty", "false"], cwd=root, capture_output=True, timeout=120)
            key = " ".join(args)
            r[key + " > printed"] = p.stdout + p.stderr + str(p.returncode).encode()
            for f in sorted(root.glob("out/**/*")):
                if f.is_file():
                    r[key + " > " + str(f.relative_to(root))] = f.read_bytes()
        shutil.rmtree(root / "out", ignore_errors=True)
        watch(os.path.abspath(binary), root, r)
        keep = root.parent / f"{root.name}-{label}"
        shutil.rmtree(keep, ignore_errors=True)
        for k, v in r.items():
            q = keep / k.replace(" > ", "/").replace(" ", "_")
            q.parent.mkdir(parents=True, exist_ok=True)
            q.write_bytes(v)
    first, *others = results
    failed = False
    for other in others:
        a, b = results[first], results[other]
        diff = [k for k in sorted(a.keys() | b.keys()) if a.get(k) != b.get(k)]
        failed |= bool(diff)
        print(f"{first} and {other}: {len(a)} and {len(b)} outputs, {len(diff)} different")
        for k in diff[:60]:
            print("  ", k, "" if k in a and k in b else "(only one has it)")
    sys.exit(failed)


main()

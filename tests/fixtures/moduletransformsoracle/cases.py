# Inputs for the moduletransforms oracle (zz_moduleoracle_test.go). Writes cases.tsv:
# name<TAB>file<TAB>options<TAB>quoted-input. Each case is run for every listed module kind (options get
# "module=<kind>" prepended); the row name is "<Name>_<module>[_<options>]".
import json, sys

CJS = ["commonjs"]
CJS_ESM = ["commonjs", "esnext"]
MOST = ["commonjs", "esnext", "preserve", "node16"]
ALLMOD = ["none", "commonjs", "amd", "es2015", "es2020", "es2022", "esnext", "node16", "node18", "node20", "nodenext", "preserve"]
NODE = ["node16", "nodenext"]

T = "/main.ts"

many_exports = "export let " + ", ".join("v%d = %d" % (i, i) for i in range(55)) + ";"

cases = [
    # --- commonjsmodule.go: imports -------------------------------------------------------------------------------
    ("ImportSideEffect", T, MOST, "", "import \"mod\";\nimport './rel';\n"),
    ("ImportDefault", T, MOST, "", "import d from \"mod\";\nd();\nuse(d);\nnew d.C();\n"),
    ("ImportNamespace", T, MOST, "", "import * as ns from \"mod\";\nns.f();\nuse(ns);\n"),
    ("ImportNamed", T, MOST, "", "import { a, b as c } from \"mod\";\na();\nc.x;\nf(a, c);\nconst o = { a, c };\n"),
    ("ImportDefaultAndNamed", T, MOST, "", "import d, { a } from \"mod\";\nd(a);\n"),
    ("ImportDefaultAndNamespace", T, MOST, "", "import d, * as ns from \"mod\";\nd(ns);\n"),
    ("ImportNamedDefault", T, CJS_ESM, "", "import { default as d } from \"mod\";\nd();\n"),
    ("ImportNamedMixedDefault", T, CJS_ESM, "", "import { default as d, x } from \"mod\";\nd(x);\n"),
    ("ImportStringName", T, CJS_ESM, "", "import { \"a-b\" as ab, \"default\" as dd } from \"mod\";\nab(dd);\n"),
    ("ImportTaggedTemplate", T, CJS, "", "import { tag } from \"mod\";\nimport t2 from \"m2\";\ntag`x${1}`;\nt2`y`;\n"),
    ("ImportCallsAndScopes", T, CJS, "", "import { f, g } from \"mod\";\nfunction h(f) { return f() + g(); }\nconst k = () => f?.();\nclass C { m() { return g.call(this); } [f]() { } }\n"),
    ("ImportShadowed", T, CJS, "", "import { x } from \"mod\";\n{ let x = 1; use(x); }\nfunction f(x) { return x; }\nuse(x);\n"),
    ("ImportTypeOnly", T, MOST, "", "import type { T } from \"mod\";\nimport { type U, v } from \"mod2\";\nlet a: T = v as U;\n"),
    ("ImportReexported", T, CJS, "", "import d, { a, b as c } from \"mod\";\nimport * as ns from \"mod2\";\nexport { d, a, c as cc, ns };\n"),
    ("ImportEquals", T, MOST, "", "import fs = require(\"fs\");\nfs.readFile();\n"),
    ("ExportImportEquals", T, MOST, "", "export import fs = require(\"fs\");\nfs.x;\n"),
    ("ImportEqualsReexport", T, CJS, "", "import fs = require(\"fs\");\nexport { fs };\n"),
    # --- commonjsmodule.go: exports -------------------------------------------------------------------------------
    ("ExportEquals", T, MOST, "", "const x = 1;\nexport = x;\n"),
    ("ExportEqualsImport", T, MOST, "", "import d from \"m\";\nexport = d;\n"),
    ("ExportEqualsWithExports", T, CJS, "", "export const a = 1;\nexport function f() { }\nexport = { a };\n"),
    ("ExportEqualsDeclare", T, CJS, "", "declare const x: number;\nexport = x;\n"),
    ("ExportVar", T, MOST, "", "export var a = 1, b;\nexport let c = 2;\nexport const d = 3;\nuse(a, b, c, d);\n"),
    ("ExportVarFunctions", T, MOST, "", "export const f = () => 1, g = function () { }, C = class { };\nexport let h = function named() { }, n = 1;\n"),
    ("ExportVarDestructuring", T, MOST, "", "export const { a, b: [c, d] } = o;\nexport let [e, ...f] = arr;\nexport var { g = 1, ...h } = p;\n"),
    ("ExportVarDestructuringAliased", T, CJS, "", "export let { a } = o;\nexport { a as b };\n"),
    ("ExportFunction", T, MOST, "", "export function f() { return g(); }\nexport function g() { }\nexport function* gen() { }\nexport async function af() { }\n"),
    ("ExportDefaultFunction", T, MOST, "", "export default function () { return 1; }\n"),
    ("ExportDefaultNamedFunction", T, MOST, "", "export default function named() { return named; }\n"),
    ("ExportDefaultClass", T, MOST, "", "export default class { m() { } }\n"),
    ("ExportDefaultNamedClass", T, MOST, "", "export default class C { static x = C; }\nnew C();\n"),
    ("ExportClass", T, MOST, "", "export class C { }\nexport class D extends C { }\nnew D();\n"),
    ("ExportDefaultExpr", T, MOST, "", "export default 1 + 2;\n"),
    ("ExportDefaultIdentifier", T, MOST, "", "const x = 1;\nexport default x;\n"),
    ("ExportNamedLocal", T, MOST, "", "let x = 1;\nfunction f() { }\nclass C { }\nexport { x, f, C as D };\n"),
    ("ExportNamedFunctionDefault", T, CJS, "", "function f() { }\nexport { f as default, f as g };\n"),
    ("ExportNamedAssign", T, MOST, "", "let x = 1;\nexport { x };\nx = 2;\nx += 3;\nx++;\n++x;\ny = x--;\nz = --x;\n"),
    ("ExportNamedMultiAlias", T, CJS, "", "let x;\nexport { x, x as y };\nx = 1;\n[x] = [2];\n({ x } = o);\n({ x: x } = o);\n"),
    ("ExportDestructuringAssign", T, CJS, "", "export let a, b;\n[a, b] = [b, a];\n({ a, b } = o);\n({ a = 1, ...b } = o);\nfor ([a] of xs) { }\n"),
    ("ExportDestructuringValue", T, CJS, "", "export let a;\nlet b;\nexport { b as c };\nconst r = ([a] = xs);\nconst s = ({ b } = o);\n"),
    ("ExportDirectAssign", T, CJS, "", "export let a = 1;\na = 2;\na += 1;\na++;\nconst b = a++;\nfunction f() { a = 3; return a; }\n"),
    ("ExportFrom", T, MOST, "", "export { a, b as c, default, default as d } from \"mod\";\n"),
    ("ExportFromString", T, CJS_ESM, "", "export { \"a-b\" as \"c-d\", x as \"e f\", \"g\" } from \"mod\";\n"),
    ("ExportStar", T, MOST, "", "export * from \"mod\";\nexport * from \"mod2\";\n"),
    ("ExportStarAs", T, ["commonjs", "es2015", "es2020", "esnext", "preserve"], "", "export * as ns from \"mod\";\n"),
    ("ExportStarAsDefault", T, ["commonjs", "es2015", "esnext"], "", "export * as default from \"mod\";\n"),
    ("ExportStarAsString", T, CJS, "", "export * as \"a b\" from \"mod\";\n"),
    ("ExportStringLocal", T, CJS_ESM, "", "const x = 1;\nexport { x as \"a b\" };\n"),
    ("ExportMany", T, CJS, "", many_exports),
    ("ExportNamespace", T, CJS, "", "export namespace N { export const x = 1; }\nN.x;\n"),
    ("ExportMergedNamespace", T, CJS, "", "export function F() { }\nexport namespace F { export const y = 2; }\n"),
    ("ExportDecoratedClass", T, CJS, "expdec", "@dec export class C { }\n@dec export default class D { }\n"),
    ("ExportLetNoInit", T, CJS, "", "export let x;\nx = 1;\nexport var y;\n"),
    ("ExportAssignInNested", T, CJS, "", "export let x = 0;\nif (c) { x = 1; } else { x = 2; }\nwhile (x < 3) x++;\n"),
    ("ExportIdentifierUses", T, CJS, "", "export let x = 0;\nexport function f() { }\nuse(x, f, { x }, `${x}`);\nf();\nx.y = 1;\ntypeof x;\n"),
    # --- top-level nested statements ---------------------------------------------------------------------------
    ("NestedVarExports", T, CJS, "", "export { x, y, z, w, v, u, t };\nif (c) { var x = 1; }\nfor (var y = 0; y < 1; y++) { }\nfor (var z in o) { }\nfor (var w of a) z;\ntry { var v = 1; } catch (e) { var u = 2; } finally { }\nswitch (k) { case 1: var t = 1; break; default: }\n"),
    ("NestedVarLoops", T, CJS, "", "export { x };\nlbl: do { var x = 1; } while (c);\nwhile (c) { var y; }\nlab2: for (;;) { break lab2; }\n"),
    ("NestedVarForInit", T, CJS, "", "export { a, b };\nfor (var a = 1, b; a < 2; a++) { }\nfor (let c = 0; c < 1; c++) { }\n"),
    ("NestedIfNoBlock", T, CJS, "", "export { x };\nif (c) var x = 1; else var x = 2;\n"),
    ("NestedExportNoInit", T, CJS, "", "if (c)\nexport const a: number;\nlbl:\nexport let b;\nwhile (c) export var d;\nexport default a;\n"),
    ("WithExportNoInit", "/main.cts", ["commonjs", "nodenext"], "", "declare const obj: object;\nwith (obj) export let a;\nwith (obj) export let d = 1;\nwith (obj) var local = 2;\n"),
    ("OnlyPrologue", T, ["commonjs", "esnext"], "detect=force", "\"use strict\";\n"),
    ("OnlyPrologueHelpers", T, ["commonjs", "esnext"], "detect=force,importHelpers", "\"use strict\";\n\"other\";\n"),
    # --- dynamic import ------------------------------------------------------------------------------------------
    ("DynamicImport", T, ALLMOD, "", "export const m = import(\"mod\");\nimport(x);\nimport(`./${y}`);\nimport('single');\n"),
    ("DynamicImportOptions", T, CJS_ESM, "", "import(\"a\", { with: { type: \"json\" } });\nimport(f(), o);\n"),
    ("DynamicImportScript", T, ["commonjs", "none", "esnext"], "", "const m = import(\"mod\");\n"),
    ("DynamicImportScriptES2020", T, ["none", "commonjs"], "target=es2020", "const m = import(\"mod\");\nimport(x);\n"),
    ("DynamicImportAsync", T, CJS, "target=es2015", "export async function f() { const m = await import(\"m\"); return m; }\n"),
    ("DynamicImportNoArgs", T, CJS, "", "import(\"a\").then(m => m);\n"),
    # --- import.meta / module-ness -------------------------------------------------------------------------------
    ("ImportMeta", T, ["esnext", "es2020", "node16", "nodenext", "preserve"], "", "console.log(import.meta.url);\n"),
    ("Script", T, MOST, "", "var x = 1;\nfunction f() { }\n"),
    ("ScriptForced", T, MOST, "detect=force", "var x = 1;\nfunction f() { }\n"),
    ("ScriptIsolated", T, ["commonjs", "esnext"], "isolated", "var x = 1;\n"),
    ("EmptyModule", T, MOST, "", "export type T = 1;\nimport type { U } from \"u\";\n"),
    ("EmptyModuleInterface", T, ["esnext", "es2015", "preserve"], "", "export interface I { }\n"),
    ("UseStrictPrologue", T, CJS, "", "\"use strict\";\n\"other\";\nimport d from \"m\";\nexport const x = d;\n"),
    ("Comments", T, CJS_ESM, "", "// c1\nimport d from \"m\"; // after import\n/* c2 */ export const x = 1; // trailing\n/** doc */\nexport function f() { }\n// c3\nexport default d;\n"),
    # --- esmodule.go ---------------------------------------------------------------------------------------------
    ("ESMPassthrough", T, ["es2015", "es2020", "esnext", "preserve"], "", "import d, { a } from \"m\";\nimport * as ns from \"n\";\nexport const x = d(a, ns);\nexport default x;\nexport { a };\nexport * from \"o\";\n"),
    ("ESMExportEquals", T, ["es2015", "esnext", "preserve"], "", "const x = 1;\nexport = x;\n"),
    ("ESMImportEquals", T, ["es2015", "esnext", "preserve"], "", "import fs = require(\"fs\");\nfs.x;\n"),
    ("ESMExportImportEquals", T, ["esnext", "preserve"], "", "export import fs = require(\"fs\");\n"),
    ("ESMPreserveMixed", T, ["preserve"], "", "import fs = require(\"fs\");\nimport d from \"d\";\nexport = { fs, d };\n"),
    # --- impliedmodule.go (node16/nodenext formats) -------------------------------------------------------------
    ("ImpliedMts", "/main.mts", NODE, "", "import d from \"m\";\nimport fs = require(\"fs\");\nexport const x = d(fs);\nexport default x;\n"),
    ("ImpliedMtsImportEqualsTwice", "/main.mts", ["node16"], "", "import a = require(\"a\");\nexport import b = require(\"b\");\nuse(a, b);\n"),
    ("ImpliedMtsCreateRequireCollision", "/main.mts", ["nodenext"], "", "const _createRequire = 1, __require = 2;\nimport a = require(\"a\");\nuse(a);\n"),
    ("ImpliedCts", "/main.cts", NODE, "", "import d from \"m\";\nimport fs = require(\"fs\");\nexport const x = d(fs);\nconst y = import(\"z\");\nexport default x;\n"),
    ("ImpliedTsTypeModule", T, NODE, "type=module", "import d from \"m\";\nexport const x = d;\nconst y = import(\"z\");\n"),
    ("ImpliedTsTypeCommonjs", T, NODE, "type=commonjs", "import d from \"m\";\nexport const x = d;\nconst y = import(\"z\");\n"),
    ("ImpliedTsNoType", T, NODE, "", "import d from \"m\";\nexport const x = d;\n"),
    ("ImpliedMtsInCommonjs", "/main.mts", ["commonjs", "esnext"], "", "import d from \"m\";\nexport const x = d;\nimport(\"z\");\n"),
    ("ImpliedCtsInEsnext", "/main.cts", ["esnext", "preserve"], "", "import d from \"m\";\nexport const x = d;\nimport(\"z\");\n"),
    ("ImpliedMtsScript", "/main.mts", NODE, "", "const x = 1;\n"),
    ("ImpliedCtsScript", "/main.cts", NODE, "", "const x = 1;\n"),
    ("ImpliedDts", "/main.d.ts", ["commonjs", "esnext"], "", "export declare const x: number;\nimport d from \"m\";\n"),
    # --- JS inputs -----------------------------------------------------------------------------------------------
    ("JsCommonjs", "/main.js", MOST, "", "const a = require(\"./a\");\nmodule.exports = { a };\nexports.b = 1;\n"),
    ("JsCjsFile", "/main.cjs", ["node16", "commonjs"], "", "const a = require(\"./a\");\nexports.b = a;\n"),
    ("JsEsm", "/main.js", CJS_ESM, "", "import a from \"./a.js\";\nexport const b = a;\n"),
    ("JsMixed", "/main.js", CJS, "", "import a from \"./a.js\";\nconst c = require(\"./c\");\nexport const b = a + c;\n"),
    # --- rewriteRelativeImportExtensions -------------------------------------------------------------------------
    ("Rewrite", T, ["commonjs", "esnext", "preserve", "nodenext"], "rewrite", "import a from \"./a.ts\";\nimport b = require(\"./b.tsx\");\nexport * from \"./c.mts\";\nexport { e } from \"../e.cts\";\nimport \"./f.d.ts\";\nimport g from \"pkg/g.ts\";\nimport h from \"./h.js\";\nconst d = import(\"./d.ts\");\nimport(dyn);\nuse(a, b, g, h);\n"),
    ("RewriteJsxPreserve", "/main.tsx", ["commonjs", "esnext"], "rewrite,jsx=preserve", "import a from \"./a.tsx\";\nimport b from \"./b.ts\";\nimport(\"./c.tsx\");\nimport(dyn);\nuse(a, b);\n"),
    ("RewriteNoDynamic", T, ["commonjs", "esnext"], "rewrite,noDynamicRewrite", "import(\"./a.ts\");\nimport(dyn);\nimport(`./b.ts`);\nexport { };\n"),
    ("RewriteTemplate", T, ["commonjs", "esnext"], "rewrite", "import(`./a.ts`);\nimport(`./b${x}.ts`);\nexport { };\n"),
    ("RewriteRequireJs", "/main.js", ["commonjs", "esnext"], "rewrite", "const a = require(\"./a.ts\");\nconst b = require(dyn);\nrequire();\nmodule.exports = { a, b };\n"),
    ("RewriteContentMapper", T, ["commonjs", "esnext"], "rewrite,vue", "import v from \"./comp.vue\";\nimport w from \"./x.ts\";\nexport * from \"./other.vue\";\nimport(\"./lazy.vue\");\nimport(dyn);\nuse(v, w);\n"),
    ("RewriteExportStarAsES2015", T, ["es2015"], "rewrite", "export * as ns from \"./a.ts\";\n"),
    # --- importHelpers -------------------------------------------------------------------------------------------
    ("ImportHelpersCjs", T, ["commonjs", "node16"], "importHelpers", "import d from \"m\";\nimport * as ns from \"n\";\nexport * from \"o\";\nexport const x = d(ns);\n"),
    ("ImportHelpersCjsDownlevel", T, CJS, "importHelpers,target=es2015", "export async function f() { await g(); }\nexport function h() { }\n"),
    ("ImportHelpersEsm", T, ["esnext", "preserve", "nodenext"], "importHelpers,target=es2015", "export async function f() { await g(); }\nexport const o = { ...p };\n"),
    ("ImportHelpersEsmCollision", T, ["esnext"], "importHelpers,target=es2015", "const __awaiter = 1;\nexport async function f() { await __awaiter; }\n"),
    ("ImportHelpersNoHelpers", T, ["commonjs", "esnext"], "importHelpers", "export const x = 1;\n"),
    ("ImportHelpersScript", T, ["commonjs", "esnext"], "importHelpers,target=es2015", "async function f() { await g(); }\n"),
    ("ImportHelpersMts", "/main.mts", ["node16"], "importHelpers,target=es2015", "import fs = require(\"fs\");\nexport async function f() { await fs; }\n"),
    # --- interplay with the other transformers -------------------------------------------------------------------
    ("JsxReactJsx", "/main.tsx", ["commonjs", "esnext"], "jsx=react-jsx", "import { C } from \"./c\";\nexport const x = <div><C /></div>;\n"),
    ("JsxReact", "/main.tsx", CJS, "jsx=react", "import * as React from \"react\";\nexport const x = <div a={1} />;\n"),
    ("ClassFieldsES2015", T, CJS, "target=es2015", "import { v } from \"m\";\nexport class C { static x = v; #p = 1; m() { return this.#p; } }\nexport default class { static y = 2; }\n"),
    ("UsingTopLevel", T, ["commonjs", "esnext"], "target=es2022", "import { r } from \"m\";\nusing x = r();\nexport const y = 1;\nexport function g() { return x; }\nexport class K { }\n"),
    ("AsyncES2015", T, CJS, "target=es2015", "import { p } from \"m\";\nexport const f = async () => { await p; };\nexport async function* g() { yield await p; }\n"),
    ("ObjectRestExport", T, CJS, "target=es2017", "export const { a, ...rest } = o;\nexport let { b: { c, ...d } } = o;\n"),
    ("Enum", T, CJS, "", "export enum E { A, B }\nE.A;\nenum L { X }\nexport { L };\n"),
]

with open(sys.argv[1] if len(sys.argv) > 1 else "cases.tsv", "w", encoding="utf-8") as out:
    for name, fileName, modules, options, text in cases:
        for module in modules:
            opts = "module=" + module + ("," + options if options else "")
            row = name + "_" + module + ("_" + options.replace(",", "_").replace("=", "") if options else "")
            out.write("%s\t%s\t%s\t%s\n" % (row, fileName, opts, json.dumps(text)))

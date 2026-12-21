# Inputs for the estransforms oracle (zz_esoracle_test.go). Writes cases.tsv: name<TAB>target<TAB>options<TAB>quoted-input.
# Each case is run for every listed target; the row name is "<Name>_<target>[_<options>]".
import json, sys

ALL = ["es2015", "es2016", "es2017", "es2018", "es2019", "es2020", "es2021", "es2022", "esnext"]
CF = ["es2015", "es2021", "es2022", "esnext"]

cases = [
    # exponentiation.go
    ("Exponent", ["es2015", "es2016"], "", "let a = 2 ** 3; a **= 2; o.x **= 2; o[k()] **= 3; f().y **= 4; x = (-2) ** 2; super_ = s ** t ** u;"),
    # logicalassignment.go
    ("LogicalAssign", ["es2020", "es2021"], "", "a ||= b; a &&= c; a ??= d; o.x ||= 1; o[k] ??= 2; f().y &&= 3; o[f()] ||= 4; this.p ??= 5;"),
    # nullishcoalescing.go
    ("Nullish", ["es2019", "es2020"], "", "let x = a ?? b; let y = f() ?? g(); let z = a.b ?? c ?? d; let w = (a ?? b) || c;"),
    # optionalchain.go
    ("OptionalChain", ["es2019", "es2020"], "", "a?.b; a?.[x]; a?.(); a?.b(); a.b?.(); a?.b.c?.d; f()?.x; o.m?.(1, 2); a?.b!.c;"),
    ("OptionalChainParens", ["es2019"], "", "(a?.b)(); (a?.b).c; (a?.[k])(1); delete a?.b; delete (a?.b); delete a?.b.c;"),
    ("OptionalChainThisSuper", ["es2019"], "", "class C extends B { m() { this?.x; super.m?.(); this.f?.(); return super.x?.y; } }"),
    ("OptionalChainCallChain", ["es2019"], "", "a?.b.c(); a?.b?.c?.(); x = a?.b?.[c]?.(d).e;"),
    # optionalcatch.go
    ("OptionalCatch", ["es2018", "es2019"], "", "try { f(); } catch { g(); } try { } catch (e) { h(e); } finally { }"),
    # objectrestspread.go
    ("ObjectSpread", ["es2017", "es2018"], "", "let o1 = { ...a }; let o2 = { a, ...b, c: 1 }; let o3 = { ...a, ...b }; let o4 = { x: 1, ...f(), y }; let o5 = { ...a, get g() { return 1; } };"),
    ("ObjectRestVar", ["es2017", "es2018"], "", "const { a, ...rest } = o; let { b: { c, ...d }, ...e } = o; var { [k]: v, ...w } = o;"),
    ("ObjectRestAssign", ["es2017"], "", "({ a, ...r } = o); x = ({ b, ...s } = o); ({ c: { d, ...t } } = o);"),
    ("ObjectRestParams", ["es2017"], "", "function f({ a, ...r }, b = 1, [c] = []) { return r; } const g = ({ x, ...y }) => y; class K { m({ p, ...q }) { } constructor({ ...z }) { } }"),
    ("ObjectRestForOf", ["es2017"], "", "for (const { a, ...r } of xs) { use(r); } for ({ b, ...s } of ys) use(s); for (let { c, ...t } of zs) ;"),
    ("ObjectRestCatch", ["es2017"], "", "try { } catch ({ message, ...rest }) { log(rest); }"),
    ("ObjectRestExport", ["es2017"], "", "export const { a, ...rest } = o; export let x = { ...y };"),
    # forawait.go
    ("ForAwait", ["es2015", "es2017", "es2018"], "", "async function f(xs) { for await (const x of xs) { g(x); } }"),
    ("ForAwaitLabeled", ["es2017"], "", "async function f(xs, ys) { outer: for await (const x of xs) { for (const y of ys) { if (y) continue outer; } } }"),
    ("ForAwaitNested", ["es2017"], "", "async function f(xs) { while (c) { for await (x of xs) ; } }"),
    ("AsyncGenerator", ["es2015", "es2017", "es2018"], "", "async function* g(a, b = 1) { yield 1; const v = await a; yield* other(); return v; }"),
    ("AsyncGeneratorMethod", ["es2017"], "", "class C extends B { async *m() { yield super.x; yield await super.f(); super.y = 1; } static async *s() { yield this; } }"),
    ("AsyncGeneratorExpr", ["es2017"], "", "const o = { async *m() { yield 1; } }; const f = async function* named() { for await (const x of y) yield x; };"),
    # async.go
    ("AsyncFunction", ["es2015", "es2016", "es2017"], "", "async function f(a, b) { await a; return await b; } const g = async () => { await 1; }; const h = async (x) => await x;"),
    ("AsyncArguments", ["es2016"], "", "function outer() { const f = async () => arguments[0]; const g = async () => { await arguments.length; }; }"),
    ("AsyncParams", ["es2016"], "", "async function f(a, b = 1, ...c) { return a + b; } const g = async (x, { y } = {}) => x + y;"),
    ("AsyncSuper", ["es2016"], "", "class C extends B { async m() { super.x; await super.f(1); super['y'](); return super[k]; } }"),
    ("AsyncSuperAssign", ["es2016"], "", "class C extends B { async m() { super.x = 1; super[k] = 2; [super.a] = [3]; super.n++; } }"),
    ("AsyncCollision", ["es2016"], "", "async function f(x, y) { var x = 1; for (var y in o) { } for (var z of zs) { } try { } catch (x) { var x; } }"),
    ("AsyncMethodsAccessors", ["es2016"], "", "class C { async m() { await this.x; } static async s() { return this; } get g() { return async () => this; } }"),
    ("AsyncTopLevelAwait", ["es2016"], "", "export const x = await f(); async function g() { await x; }"),
    ("AsyncObjectMethod", ["es2016"], "", "const o = { async m() { await super.x; }, async ['c']() { } };"),
    # taggedtemplate.go
    ("TaggedTemplateScript", ["es2017", "es2018"], "", "tag`\\u{`; tag`ok ${x} \\xz ${y} end`; tag`fine`;"),
    ("TaggedTemplateModule", ["es2017"], "", "export const a = tag`\\unicode and ${x} \\u`; const b = t2`\\01`;"),
    # using.go
    ("UsingBlock", ["es2022", "esnext"], "", "function f() { using x = a(); g(x); }"),
    ("AwaitUsingBlock", ["es2022"], "", "async function f() { await using x = a(), y = b(); g(x, y); }"),
    ("UsingForOf", ["es2022"], "", "function f(xs) { for (using x of xs) { g(x); } }"),
    ("AwaitUsingForOf", ["es2022"], "", "async function f(xs) { for (await using x of xs) g(x); }"),
    ("UsingFor", ["es2022"], "", "function f() { for (using x = a(); c; ) { g(x); } }"),
    ("UsingTopLevelModule", ["es2022"], "", "import { w } from 'mod';\nconst before = 1;\nusing y = expr();\nconst z = 2;\nexport function f() { return z; }\nexport class C { }\nexport const q = 3, r = 4;\nexport default class { }\n"),
    ("UsingTopLevelScript", ["es2022"], "", "using y = expr();\nlet z = 2;\nclass D { }\n"),
    ("UsingExportDefaultExpr", ["es2022"], "", "using y = expr();\nexport default function () { }\n"),
    ("UsingExportDefaultValue", ["es2022"], "", "using y = expr();\nexport default 42;\n"),
    ("UsingNamedEvaluation", ["es2022"], "", "function f() { using x = class { static s = 1; }; }"),
    # classfields.go: public fields
    ("FieldsPublic", CF, "", "class C { a = 1; b; static c = 2; static d; ['e'] = 3; [f()] = 4; 5 = 5; 'g' = 6; }"),
    ("FieldsPublic", CF, "define=false", "class C { a = 1; b; static c = 2; static d; ['e'] = 3; [f()] = 4; 5 = 5; 'g' = 6; }"),
    ("FieldsDerived", CF, "", "class D extends B { x = 1; constructor(a) { 'use strict'; super(a); this.y = 2; } }"),
    ("FieldsDerived", ["es2015"], "define=false", "class D extends B { x = 1; constructor(a) { super(a); } }"),
    ("FieldsDerivedNoCtor", CF, "", "class D extends B { x = 1; static y = this.x; }"),
    ("FieldsSuperInTry", ["es2015"], "", "class D extends B { x = 1; constructor() { try { super(); } finally { } } }"),
    ("FieldsParameterProperties", ["es2015", "es2022"], "", "class C { a = 1; constructor(public p, private q = 2) { } }"),
    ("FieldsParameterProperties", ["es2015", "esnext"], "define=false", "class C { a = 1; constructor(public p, private q = 2) { } }"),
    ("FieldsClassExpression", CF, "", "const K = class { static s = 1; x = 2; }; const L = class Named { static t = Named.s; };"),
    ("FieldsStaticThisSuper", CF, "", "class C extends B { static a = this.x; static b = super.y; static c = () => this; static d = super.m(); static e = super['k']; }"),
    ("FieldsStaticSuperAssign", ["es2015"], "", "class C extends B { static a = (super.x = 1); static b = super.y++; static c = (super.z += 2); static { super.w = 3; ++super[k]; } }"),
    ("FieldsComputedThis", ["es2015", "es2022"], "", "class C { static [this.k] = 1; [this.j]() { } }"),
    # classfields.go: private names
    ("PrivateFields", CF, "", "class C { #x = 1; #y; static #s = 2; m() { return this.#x + C.#s; } n(o) { o.#y = 3; this.#x += 1; this.#x++; return #x in o; } }"),
    ("PrivateMethods", CF, "", "class C { #m() { return 1; } static #s() { } get #a() { return 1; } set #a(v) { } static get #b() { return 2; } n() { this.#m(); this.#a = 2; C.#s(); return this.#a + C.#b; } }"),
    ("PrivateCalls", ["es2015", "es2021"], "", "class C { #f() { } #g = () => { }; m(o) { this.#f(); o.#g(); this.#f?.(); this.#f`t`; (this.#f)(); f().#f(1); } }"),
    ("PrivateDestructuring", ["es2015"], "", "class C { #x; #y; m(o) { ({ a: this.#x, b: o.#y } = o); [this.#x, ...f().#y] = o; ({ ...this.#x } = o); } }"),
    ("PrivateCompound", ["es2015"], "", "class C { #x = 0; static #y = 0; m(o) { this.#x ||= 1; o.#x ??= 2; this.#x *= 3; f().#x -= 4; C.#y += 5; o.#x--; return --this.#x; } }"),
    ("PrivateInLoop", ["es2015"], "", "for (const x of xs) { let K = class { #p = x; static #q = 1; get() { return this.#p; } }; }"),
    ("PrivateNested", ["es2015"], "", "class A { #x = 1; m() { return class B { #x = 2; n(a) { return a.#x; } }; } }"),
    ("PrivateStaticAccessors", ["es2015"], "", "class C { static #v = 1; static get #p() { return C.#v; } static set #p(x) { C.#v = x; } static m() { C.#p = C.#p + 1; } }"),
    # classfields.go: static blocks
    ("StaticBlocks", CF, "", "class C { static x = 1; static { this.y = this.x + 1; } static { var z = 2; C.z = z; } }"),
    ("StaticBlocksExpr", ["es2015", "es2021"], "", "const K = class { static { f(this); } };"),
    ("StaticBlocksPrivate", ["es2015"], "", "class C { static #x = 1; static { C.#x = 2; } }"),
    # classfields.go: auto accessors
    ("AutoAccessors", CF, "", "class C { accessor a = 1; static accessor b; accessor #c = 2; accessor ['d'] = 3; accessor [k()] = 4; }"),
    ("AutoAccessors", ["esnext", "es2022"], "define=false", "class C { accessor a = 1; static accessor b = 2; }"),
    ("AutoAccessorsClassExpr", ["es2015"], "", "const K = class { static accessor s = 1; };"),
    # classfields.go: named evaluation
    ("ClassNamedEvaluation", ["es2015", "es2021"], "", "const A = class { static x = 1; }; let B; B = class { static #p = 1; }; const o = { C: class { static { } } }; export default class { static y = 2; }"),
    ("ClassAliasSelfReference", ["es2015"], "", "class C { static x = 1; static y = C.x; m() { return C; } }"),
    ("ClassAliasPrivate", ["es2015"], "", "class C { #x = 1; static f() { return new C().#x; } }"),
    ("ClassExportDefault", ["es2015"], "define=false", "export default class { static s = 1; }"),
    ("ClassExportDefaultNamed", ["es2015"], "", "export default class K { static s = 1; #p = 2; }"),
    # esdecorator.go
    ("DecoratorClass", ["es2015", "es2022"], "", "@dec class C { }"),
    ("DecoratorClassMembers", ["es2022"], "", "@dec class C extends B { static x = 1; y = 2; m() { } }"),
    ("DecoratorMethod", ["es2015", "es2022"], "", "class C { @dec m() { } @dec static s() { } @dec get g() { return 1; } @dec set g(v) { } }"),
    ("DecoratorField", ["es2015", "es2022"], "", "class C { @dec x = 1; @dec static y; @dec ['z'] = 2; }"),
    ("DecoratorAccessor", ["es2015", "es2022"], "", "class C { @dec accessor x = 1; @dec static accessor y; }"),
    ("DecoratorPrivate", ["es2015", "es2022"], "", "class C { @dec #m() { } @dec #f = 1; @dec accessor #a = 2; @dec static #s() { } @dec get #g() { return 1; } }"),
    ("DecoratorComputed", ["es2022"], "", "class C { @dec [k()]() { } @dec [this.j] = 1; }"),
    ("DecoratorExportDefault", ["es2022"], "", "@dec export default class { }"),
    ("DecoratorExportDefaultNamed", ["es2022"], "", "@dec export default class C { static s = C; }"),
    ("DecoratorExport", ["es2022"], "", "@dec export class C { }"),
    ("DecoratorClassExpression", ["es2022"], "", "const K = @dec class { }; const L = class { @dec m() { } };"),
    ("DecoratorAccessExpression", ["es2022"], "", "class C { @a.b m() { } @a.b.c() n() { } @(a[0]) p() { } }"),
    ("DecoratorStaticBlock", ["es2022"], "", "@dec class C { static { this.x = 1; } static y = this; }"),
    ("DecoratorSuper", ["es2022"], "", "@dec class C extends B { static x = super.y; static { super.z(); } }"),
    ("DecoratorConstructor", ["es2022"], "", "class C extends B { @dec m() { } constructor() { super(); this.a = 1; } }"),
    ("DecoratorConstructorNoSuper", ["es2022"], "", "class C { @dec m() { } constructor() { 'use strict'; f(); } }"),
    ("DecoratorFieldsDefineFalse", ["es2022", "esnext"], "define=false", "class C { @dec x = 1; y = 2; }"),
    ("DecoratorStaticPrivate", ["es2015"], "", "@dec class C { static #x = 1; static m() { return C.#x; } }"),
    ("DecoratorLegacy", ["es2015", "es2022"], "expdec", "class C { @dec m() { } static x = 1; }"),
    # usestrict.go
    ("UseStrictScript", ["es2015"], "strict", "let x = 1;"),
    ("UseStrictModule", ["es2015"], "strict", "export let x = 1;"),
    ("UseStrictModuleCommonJS", ["es2015"], "strict,module=commonjs", "export let x = 1;"),
    ("UseStrictExisting", ["es2015"], "strict", "'use strict';\nlet x = 1;"),
    # definitions.go: every target through the whole chain
    ("Chain", ALL, "", "class C { #p = 1; static s = 2; accessor a = 3; async *g() { for await (const x of y) yield x; } async m({ a, ...r }) { return (await a?.b ?? 0) ** 2; } } try { using z = d; z ||= 1; } catch { }"),
]

with open(sys.argv[1] if len(sys.argv) > 1 else "cases.tsv", "w", encoding="utf-8") as out:
    for name, targets, options, text in cases:
        for target in targets:
            row = name + "_" + target + ("_" + options.replace(",", "_").replace("=", "") if options else "")
            out.write("%s\t%s\t%s\t%s\n" % (row, target, options, json.dumps(text)))

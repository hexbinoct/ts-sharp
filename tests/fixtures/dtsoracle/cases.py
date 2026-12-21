# Inputs for the declaration-emit oracle (zz_dtsoracle_test.go.txt) and DeclarationsEmitTests.cs. Writes cases.json:
# [{"name", "files": {path: text}, "options": {...}}]. Every case gets /lib.d.ts (LIB below, or the real lib.es5.d.ts
# for cases whose options say "lib": "es5"; that key is consumed here and not passed on). The main file is /main.ts
# unless the case names /main.js. Option keys understood by both harnesses: strict, strictNullChecks, noImplicitAny,
# isolatedDeclarations, stripInternal, allowJs, checkJs, exactOptionalPropertyTypes, experimentalDecorators,
# useDefineForClassFields, rewriteRelativeImportExtensions, allowImportingTsExtensions, module, target (and the other
# keys listed in the harnesses' option switch). Defaults: strict, declaration,
# emitDeclarationOnly, target esnext, module esnext.
#   python3 cases.py [<reference checkout>]   (default: ../../../external/TypeScript)
import json, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
REF = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "..", "..", "..", "external", "TypeScript")

LIB = """interface Array<T> { length: number; [n: number]: T; push(...items: T[]): number; map<U>(f: (x: T, i: number) => U): U[]; }
interface ReadonlyArray<T> { readonly length: number; readonly [n: number]: T; }
interface Boolean {}
interface Function { apply(this: Function, thisArg: any, argArray?: any): any; }
interface CallableFunction extends Function {}
interface NewableFunction extends Function {}
interface IArguments { length: number; }
interface Number { toFixed(fractionDigits?: number): string; }
interface Object {}
interface ObjectConstructor { defineProperty<T>(o: T, p: PropertyKey, attributes: any): T; keys(o: object): string[]; }
declare var Object: ObjectConstructor;
interface RegExp {}
interface String { readonly length: number; charAt(pos: number): string; }
interface TemplateStringsArray extends ReadonlyArray<string> {}
interface Symbol {}
interface SymbolConstructor { (description?: string | number): symbol; readonly iterator: unique symbol; }
declare var Symbol: SymbolConstructor;
type PropertyKey = string | number | symbol;
interface PromiseLike<T> { then<R>(onfulfilled?: (value: T) => R | PromiseLike<R>): PromiseLike<R>; }
interface Promise<T> { then<R>(onfulfilled?: (value: T) => R | PromiseLike<R>): Promise<R>; }
interface PromiseConstructor { new <T>(executor: (resolve: (value: T) => void) => void): Promise<T>; resolve<T>(value: T): Promise<T>; }
declare var Promise: PromiseConstructor;
type Partial<T> = { [P in keyof T]?: T[P] };
type Readonly<T> = { readonly [P in keyof T]: T[P] };
type Record<K extends keyof any, T> = { [P in K]: T };
type Pick<T, K extends keyof T> = { [P in K]: T[P] };
type ReturnType<T extends (...args: any) => any> = T extends (...args: any) => infer R ? R : any;
interface Map<K, V> { get(key: K): V | undefined; set(key: K, value: V): this; }
interface MapConstructor { new <K, V>(): Map<K, V>; }
declare var Map: MapConstructor;
interface Date { getTime(): number; }
interface DateConstructor { new (): Date; }
declare var Date: DateConstructor;
interface Error { message: string; }
interface ErrorConstructor { new (message?: string): Error; }
declare var Error: ErrorConstructor;
declare var console: { log(...args: any[]): void };
interface PropertyDescriptor { value?: any; }
interface TypedPropertyDescriptor<T> { value?: T; }
interface ThisType<T> {}
"""

CASES = []


def case(name, main=None, files=None, **options):
    fs = dict(files or {})
    if main is not None:
        fs["/main.ts"] = main
    CASES.append((name, fs, options))


def js(name, main, files=None, **options):
    fs = dict(files or {})
    fs["/main.js"] = main
    opts = {"allowJs": True}
    opts.update(options)
    CASES.append((name, fs, opts))


# ---- functions -------------------------------------------------------------------------------------------------
case("fn_basic", "export function add(a: number, b: number): number { return a + b; }\nexport function noop(): void {}\n")
case("fn_inferred_return", """export function double(x: number) { return x * 2; }
export function obj() { return { a: 1, b: "s", c: [true] }; }
export function either(b: boolean) { if (b) return 1; return "x"; }
export function nothing() {}
export function thrower() { throw new Error("x"); }
""")
case("fn_optional_default", """export function f(a: number, b = 2, c?: string) {}
export function g(x = { a: 1, b: [1, 2] }) { return x; }
export function h(a?: number, b: string = "s") { return a; }
""")
case("fn_rest_destructured", """export function rest(...args: number[]) { return args.length; }
export function obj({ a, b }: { a: number; b: string }) {}
export function arr([x, y]: [number, number]) { return x + y; }
export function dflt({ a = 1, b = "s" } = {}) { return a; }
""")
case("fn_async", """export async function f() { return 1; }
export async function g(x: string) { return { x }; }
export const h = async () => "s";
""")
case("fn_overloads", """export function f(x: string): string;
export function f(x: number): number;
export function f(x: any) { return x; }
function g(a: string): void;
function g(a: number): void;
function g(a: any) {}
export const usesG = g;
""")
case("fn_nonexported_helper", """function helper() { return { k: 1 }; }
export const x = helper();
export function wrap() { return helper; }
""")
case("fn_this_param", "export function f(this: { a: number }, b: number) { return this.a + b; }\n")
case("fn_type_predicates", """export function isString(x: unknown): x is string { return typeof x === "string"; }
export function isNum(x: unknown) { return typeof x === "number"; }
export function assertIt(x: unknown): asserts x {}
export function assertStr(x: unknown): asserts x is string {}
""")
case("fn_expressions", """export const inc = (a: number) => a + 1;
export const len = function (s: string) { return s.length; };
export const named = function named(n: number): number { return n; };
export const curried = (a: number) => (b: number) => a + b;
""")
case("fn_expando", """export function f() {}
f.x = 1;
f.y = "s";
export const g = () => 0;
g.z = true;
""")
case("fn_script_globals", """function f(a: number) { return a; }
var x = 1;
let y = "s";
const z = 3;
declare const w: number;
""")
case("fn_generics", """export function id<T>(x: T): T { return x; }
export function pair<A, B extends A = A>(a: A, b: B) { return [a, b] as const; }
export function keys<T extends object>(o: T) { return Object.keys(o) as (keyof T)[]; }
export function shadow<T>(x: T) { return <T>(y: T) => [x, y]; }
""")
case("fn_unique_symbol", """export const sym = Symbol();
export const sym2: unique symbol = Symbol("d");
export const o = { [sym]: 1 };
""")

# ---- variables and inferred types ------------------------------------------------------------------------------
case("var_literals", """export const a = 1;
export const b = "s";
export const c = true;
export let d = 1;
export var e = "x";
export const f = -1;
export const g = 10n;
export const h = null;
export const i = undefined;
export const j = `tpl`;
export let k = "lit" as const;
""")
case("var_objects", """export const o = { a: 1, b: "s", c: [1, 2], d: { e: true } };
export const m = { f() { return 1; }, get g() { return 2; }, set g(v) {} };
export const nested = { inner: { fn: (x: number) => ({ x }) } };
export const quoted = { "a-b": 1, 2: "two", "valid": true };
""")
case("var_arrays_tuples", """export const arr = [1, "a"];
export const t = [1, "a"] as const;
export const ro: readonly number[] = [];
export let tup: [number, string?] = [1];
export const empty = [];
export const nested = [[1], [2, 3]];
""")
case("var_as_const", """export const cfg = { mode: "dark", sizes: [1, 2], nested: { deep: true } } as const;
export const list = ["a", "b"] as const;
""")
case("var_unions", """declare const b: boolean;
export const v = b ? 1 : undefined;
export const w = b ? "a" : null;
export let x: string | number = 1;
export const y = b ? { a: 1 } : { b: "s" };
""")
case("var_destructuring", """const src = { a: 1, b: "x", c: { d: true } };
export const { a, b } = src;
export const [p, q] = [1, "2"];
export const { c: { d } } = src;
export const { a: renamed, ...others } = src;
""")
case("var_typeof_function", """function inner(x: number) { return x; }
export const ref = inner;
export const obj = { inner };
""")
case("var_class_instance", """class C { x = 1; }
export const c = new C();
interface I { a: number }
export const i: I = { a: 1 };
""")
case("var_enum_member", """enum E { A, B }
export const e = E.A;
export let e2 = E.B;
export const all = E;
""")
case("var_function_types", """export const cb: (x: number) => void = () => {};
export let ctor: new () => object;
export const generic: <T>(x: T) => T = x => x;
""")
case("var_shorthand_spread", """const a = 1;
const base = { x: 1, y: "s" };
export const o = { a };
export const merged = { ...base, z: true };
export const arr2 = [...[1, 2], 3];
""")
case("var_generic_calls", """function id<T>(x: T) { return x; }
export const v = id({ a: 1 });
export const m = new Map<string, number>();
export const p = Promise.resolve(1);
export const d = new Date();
""")
case("var_class_expression", """export const K = class { x = 1; m() { return this.x; } static s = "a"; };
export const Named = class Inner { y: string = ""; };
""")
case("var_class_expression_private", """export const K = class { private p = 1; protected q = 2; r = 3; };
""")
case("var_deep_inference", """export const make = () => ({
    items: [{ id: 1, tags: ["a"] }],
    find(id: number) { return this.items.map(x => x.id === id); },
});
""")
case("var_template_and_bigint", """declare const n: number;
export const t = `a${n}b`;
export const big = 1n + 2n;
export const neg = -5n;
""")
case("var_symbol_keys_local", """const s = Symbol();
export const o = { [s]: 1 };
export class C { [s] = 2; }
""")

# ---- classes ---------------------------------------------------------------------------------------------------
case("class_basic", """export class Point {
    x: number;
    y: number;
    constructor(x: number, y: number) { this.x = x; this.y = y; }
    len(): number { return Math2.sqrt(this.x * this.x + this.y * this.y); }
}
declare const Math2: { sqrt(n: number): number };
""")
case("class_inferred", """export class C {
    x = 1;
    s = "a";
    arr = [1];
    m() { return this.x; }
    static create() { return new C(); }
    self() { return this; }
}
""")
case("class_modifiers", """export abstract class A {
    private p: number = 1;
    protected q = 2;
    public r = 3;
    readonly s = 4;
    static t = 5;
    static readonly u = "u";
    abstract m(): void;
    protected abstract n(x: number): string;
    private pm(a: number) { return a; }
    protected static ps() { return 1; }
    private static sp = 1;
}
""")
case("class_param_props", """export class P {
    constructor(public a: number, private b: string, protected readonly c = true, d?: number, readonly e?: string) {}
}
""")
case("class_private_names", """export class C {
    #x = 1;
    #m() {}
    get #g() { return 1; }
    static #s = 2;
    y = 2;
}
export class NoPrivate { z = 1; }
""")
case("class_accessors", """export class C {
    get a() { return 1; }
    set a(v) {}
    get b(): string { return ""; }
    set c(v: number) {}
    private get d() { return 1; }
    private set d(v) {}
    static get e() { return 1; }
    get f() { return { k: 1 }; }
    set f(v: { k: number }) {}
}
""")
case("class_heritage", """interface I { a: number }
class Base { b = 1; }
export class D extends Base implements I { a = 1; }
export interface J extends I { c: string }
""")
case("class_generic", """export class Box<T extends object = {}> {
    constructor(public value: T) {}
    map<U extends object>(f: (v: T) => U): Box<U> { return new Box(f(this.value)); }
    static of<V extends object>(v: V) { return new Box(v); }
}
""")
case("class_extends_expression", """function mixin<T extends new (...a: any[]) => {}>(B: T) { return class extends B { mixed() { return 1; } }; }
class Base { b = 1; }
export class C extends mixin(Base) { own = 2; }
export default class extends mixin(Base) {}
""")
case("class_index_and_optional", """export class C {
    [key: string]: any;
    a?: number;
    b!: string;
    m?(): void;
}
""")
case("class_overloaded_methods", """export class C {
    m(x: string): string;
    m(x: number): number;
    m(x: any) { return x; }
    constructor(a: string);
    constructor(a: number);
    constructor(a: any) {}
}
""")
case("class_static_block", """export class C {
    static x: number;
    static { C.x = 1; }
}
""")
case("class_decorators", """declare function dec(...a: any[]): any;
@dec
export class C {
    @dec m() {}
    @dec p = 1;
    constructor(@dec a: number) {}
}
""", experimentalDecorators=True)
case("class_default_exports", "export default class { x = 1; m(): void {} }\n")
case("class_default_named", "export default class Named { static make() { return new Named(); } }\n")
case("class_computed_names", """const key = "k";
export const s: unique symbol = Symbol();
export class C { [key] = 1; ["lit"]() {} [s]: number = 1; [Symbol.iterator]() { return null; } }
""")
case("class_ctor_visibility", """export abstract class A { constructor(protected x: number) {} }
export class S { private constructor() {} static i = new S(); }
export class Pr { protected constructor(a: string) {} }
""")
case("class_override_accessor_kw", """class B { m() {} n = 1; }
export class D extends B { override m() {} override n = 2; accessor acc = 1; static accessor sacc: string = ""; }
""")
case("class_implements_private", """interface Hidden { h(): void }
export class C implements Hidden { h() {} }
""")
case("class_merged_namespace", """export class C { a = 1; }
export namespace C { export const x = 1; export interface Opts { b: string } }
""")

# ---- interfaces and type aliases -------------------------------------------------------------------------------
case("iface_basic", """export interface I {
    a: number;
    b?: string;
    readonly c: boolean;
    m(x: number): void;
    o?(y: string): number;
    (call: string): number;
    new (x: number): I;
    [k: string]: any;
}
""")
case("iface_generic_extends", """export interface A<T> { x: T }
export interface B<T, U = string> extends A<T> { y: U }
export interface C extends B<number> { z: boolean }
""")
case("iface_merging_overloads", """export interface I { a: number; m(x: string): void; }
export interface I { b: string; m(x: number): void; }
""")
case("iface_nonexported_ref", """interface Hidden { x: number }
interface Unused { y: string }
export function f(): Hidden { return { x: 1 }; }
""")
case("type_basic", """export type U = string | number | null;
export type X = { a: number } & { b: string };
export type K = keyof { a: 1; b: 2 };
export type Idx = { a: number }["a"];
export type Fn = (a: number, ...rest: string[]) => void;
export type Ctor = abstract new () => object;
export type Lit = "a" | 1 | true | -1 | 1n;
""")
case("type_mapped_conditional", """export type M<T> = { readonly [K in keyof T]?: T[K] };
export type N<T> = { -readonly [K in keyof T]-?: T[K] };
export type R<T> = { [K in keyof T as `get_${K & string}`]: () => T[K] };
export type Unwrap<T> = T extends Promise<infer U> ? U : T;
export type Elem<T> = T extends (infer E extends string)[] ? E : never;
export type Dist<T> = T extends any ? T[] : never;
""")
case("type_template_recursive", """export type T = `a-${string}`;
export type Json = string | number | boolean | null | Json[] | { [k: string]: Json };
export type Named = [a: number, b?: string, ...rest: boolean[]];
export type RO = readonly string[];
export type Deep<T> = { [K in keyof T]: Deep<T[K]> };
""")
case("type_private_ref", """type Hidden = { a: 1 };
type Unused = string;
export type Pub = Hidden | string;
interface I2 { z: number }
export type Box<T = I2> = { v: T };
""")
case("type_typeof_query", """const x = { a: 1 };
function fn(n: number) { return n; }
export type X = typeof x;
export type F = typeof fn;
export type RF = ReturnType<typeof fn>;
""")
case("type_import_type", "export type T = import(\"./other\").Foo;\nexport let v: typeof import(\"./other\");\n",
     files={"/other.ts": "export interface Foo { a: number }\nexport const c = 1;\n"})
case("type_this_and_predicates", """export interface Node2 { next(): this; isLeaf(): this is Leaf; }
export interface Leaf extends Node2 { value: number }
""")

# ---- enums -----------------------------------------------------------------------------------------------------
case("enum_basic", "export enum E { A, B, C }\nenum Hidden { X }\nexport const h = Hidden.X;\n")
case("enum_values", """export enum E { A = 1, B = A * 2, C = "c", D = 1 << 3, E = -1, F = ~1, G = "g".length }
export enum S { X = "a" + "b", Y = `t` }
export enum N { I = 1 / 0, NI = -1 / 0, Na = 0 / 0, Frac = 0.5 }
""")
case("enum_const_declare_merge", """export const enum CE { X = 1, Y }
export declare enum D { A }
export enum M { A }
export enum M { B = 2 }
""")

# ---- namespaces ------------------------------------------------------------------------------------------------
case("ns_basic", """export namespace N {
    export const x = 1;
    export function f() { return 2; }
    const hidden = 3;
    export const usesHidden = hidden;
}
""")
case("ns_nested_dotted", "export namespace A.B.C { export const x = 1; }\nexport namespace A { export const y = 2; }\n")
case("ns_merge_function_enum", """export function f() {}
export namespace f { export const y = 1; }
export enum E { A }
export namespace E { export function parse(s: string) { return E.A; } }
""")
case("ns_type_member_use", """namespace M { export interface I { a: number } export type T = string; }
export const v: M.I = { a: 1 };
export let t: M.T;
""")
case("ns_import_alias_chain", """export namespace A {
    export namespace Q { export const z = 1; }
    import B = Q;
    import C = B;
    export import D = C;
}
""")
case("ns_global_augment", "export {};\ndeclare global { interface Window2 { foo: number } var gv: string; }\n")
case("ns_ambient_module", "declare module \"foo\" { export const x: number; export default function f(): void; }\ndeclare module \"bar\";\n")
case("ns_script", "namespace S { export const a = 1; const b = 2; export namespace Inner { export let c = b; } }\n")
case("ns_private_visibility_errors", """module m {
    class private1 { }
    module m2 { export class public1 { } }
    export var x: { x: private1; y: m2.public1; (): m2.public1[]; method(): private1; [n: number]: private1; [s: string]: m2.public1; };
    export var x2 = { x: new private1(), y: new m2.public1(), method() { return new private1(); } };
    export var x3 = x;
    export var y: (a: private1) => m2.public1;
    export var y2 = y;
    export var z: new (a: private1) => m2.public1;
    export var z2 = z;
}
""")
case("ns_privacy_module_exports", """export module m1 {
    class C1_private { }
    export class C2_public { }
    export function f1(p: C1_private) { }
    export function f2(): C1_private { return new C1_private(); }
    export var v1: C1_private;
    export interface I1 { p: C1_private; }
    export class C3 extends C1_private { }
}
""")

# ---- exports ---------------------------------------------------------------------------------------------------
case("exp_export_equals_identifier", "const x = { a: 1 };\nexport = x;\n", module="commonjs")
case("exp_export_equals_expression", "export = { a: 1, f(n: number) { return n; } };\n", module="commonjs")
case("exp_export_equals_class_ns", "class C { m() {} }\nnamespace C { export const v = 1; }\nexport = C;\n", module="commonjs")
case("exp_default_expression", "export default { a: 1, b: [\"s\"] };\n")
case("exp_default_identifier", "const v = 1;\nexport default v;\n")
case("exp_default_function", "export default function () { return 1; }\n")
case("exp_default_named_function", "export default function named(x: number) { return x; }\nexport const n2 = named(1);\n")
case("exp_default_arrow", "export default (x: number) => x;\n")
case("exp_default_class_expression", "export default (class { x = 1; });\n")
case("exp_default_literal", "export default 42;\n")
case("exp_default_call", "declare function make(): { k: number };\nexport default make();\n")
case("exp_reexports", """export * from "./other";
export { a as b, T } from "./other";
export * as ns from "./other";
export type { I } from "./other";
""", files={"/other.ts": "export const a = 1;\nexport type T = string;\nexport interface I { x: number }\n"})
case("exp_local_export_list", """const a = 1;
function f() { return "s"; }
class K {}
interface I {}
export { a, f as g, K, type I };
""")
case("exp_type_only_import_export", """import type { T } from "./other";
import { type U, V } from "./other";
export type { T };
export type W = U;
export const v: V = 1;
""", files={"/other.ts": "export type T = string;\nexport type U = number;\nexport type V = 1;\n"})
case("exp_export_import_equals", "import o = require(\"./other\");\nexport import o2 = require(\"./other\");\nexport const v = o.a;\n",
     files={"/other.ts": "export const a = 1;\n"}, module="commonjs")

# ---- imports ---------------------------------------------------------------------------------------------------
OTHER = """export interface A { a: number }
export interface B { b: string }
export class C { c = 1; }
export default class D { d = 1; }
export type T = string | number;
export function make() { return new C(); }
export function makeHidden() { return { h: 1 } as Hidden; }
interface Hidden { h: number }
"""
case("imp_elision", "import { A, B, C } from \"./other\";\nexport const x: A = null!;\n", files={"/other.ts": OTHER})
case("imp_default_namespace", """import D, * as NS from "./other";
import D2 from "./other";
export let a: NS.T;
export const d: D = new D();
""", files={"/other.ts": OTHER})
case("imp_side_effect_unused", "import \"./other\";\nimport { A } from \"./other\";\nexport const x = 1;\n", files={"/other.ts": OTHER})
case("imp_inferred_import_type", "import { make } from \"./other\";\nexport const v = make();\nexport function g() { return make(); }\n",
     files={"/other.ts": OTHER})
case("imp_inferred_imported_name", "import { make, C } from \"./other\";\nexport const v = make();\n", files={"/other.ts": OTHER})
case("imp_cannot_be_named", "import { makeHidden } from \"./other\";\nexport const v = makeHidden();\nexport function g() { return makeHidden(); }\n",
     files={"/other.ts": OTHER})
case("imp_param_types", "import { A, B } from \"./other\";\nexport function f(x: A, y?: B) {}\nexport class K { constructor(public a: A) {} }\n",
     files={"/other.ts": OTHER})
case("imp_import_equals_entity", """namespace N { export type T = number; export namespace Inner { export const q = 1; } }
import T = N.T;
import Q = N.Inner;
export let x: T;
export const y = Q.q;
""")
case("imp_node_modules", "import { thing } from \"pkg\";\nexport const v = thing();\n",
     files={"/node_modules/pkg/index.d.ts": "export interface Thing { t: number }\nexport declare function thing(): Thing;\n"})
case("imp_node_modules_nested", "import { make } from \"pkg\";\nexport const v = make();\n",
     files={"/node_modules/pkg/index.d.ts": "import { Inner } from \"dep\";\nexport declare function make(): Inner;\n",
            "/node_modules/dep/index.d.ts": "export interface Inner { i: number }\n"})

# ---- diagnostics -----------------------------------------------------------------------------------------------
case("diag_local_class_return", """export function f() { class Local { x = 1; } return new Local(); }
export function g() { interface LI { y: string } const v: LI = { y: "" }; return v; }
""")
case("diag_private_in_class_expr", """class Base { b = 1; }
export const Mixed = class extends Base { private p = 1; protected q = 2; };
""")
case("diag_this_inaccessible", "export const o = { m() { return this; } };\n")
case("diag_private_member_ref", """export class C { #p = 1; static get(c: C) { return c.#p; } }
""")

# ---- JS input --------------------------------------------------------------------------------------------------
js("js_functions_jsdoc", """/**
 * Adds things.
 * @param {number} a first
 * @param {string} [b] second
 * @returns {string}
 */
export function f(a, b) { return b + a; }
/** @param {number[]} xs */
export function sum(xs) { return xs.length; }
export function untyped(x, y) { return x; }
""")
js("js_typedef_callback", """/** @typedef {{ a: number, b?: string }} Opts */
/** @typedef {Object} Shape
 * @property {number} w width
 * @property {number} [h] height
 */
/** @callback Cb
 * @param {string} s
 * @returns {void}
 */
/** @param {Opts} o @param {Shape} s @param {Cb} cb */
export function g(o, s, cb) {}
""")
js("js_class_this_props", """export class C {
    constructor() {
        this.x = 1;
        /** @type {string} */
        this.y = "";
        this.x = 2;
    }
    m() { this.z = true; }
    static s() { this.st = 1; }
}
""")
js("js_cjs_module_exports_object", "function f(a) { return a; }\nconst k = 1;\nmodule.exports = { f, k };\n", module="commonjs")
js("js_cjs_exports_props", "exports.a = 1;\nexports.b = function (x) { return x; };\nmodule.exports.c = \"s\";\n", module="commonjs")
js("js_cjs_module_exports_class", "module.exports = class Thing { m() { return 1; } };\n", module="commonjs")
js("js_cjs_require", """const o = require("./other");
const { a, b: c } = require("./other");
module.exports.v = o.a + c;
""", files={"/other.js": "exports.a = 1;\nexports.b = 2;\n"}, module="commonjs")
js("js_expando", "export function f() {}\nf.prop = 1;\nf.method = function () { return \"s\"; };\n")
js("js_template", """/**
 * @template T
 * @param {T} x
 * @returns {T}
 */
export function id(x) { return x; }
/** @template {string} K @param {K} k */
export function key(k) { return k; }
""")
js("js_jsdoc_types", """/** @type {?number} */
export let a = null;
/** @type {*} */
export let b;
/** @type {Array<string>} */
export const c = [];
/** @param {...number} n */
export function d(...n) {}
/** @type {!Object} */
export let e = {};
/** @type {function(string, number): boolean} */
export let fn;
""")
js("js_define_property", "Object.defineProperty(exports, \"x\", { value: 1 });\nObject.defineProperty(exports, \"y\", { get() { return \"s\"; } });\n", module="commonjs")
js("js_checkjs_inference", """export const o = { a: 1, b: [1, 2] };
export class K { constructor(n) { this.n = n; } }
export default function (s) { return s; }
""", checkJs=True)

# ---- isolatedDeclarations --------------------------------------------------------------------------------------
case("iso_missing_return", """export function f() { return 1; }
export function ok(): number { return 1; }
export const arrow = (a: number) => a;
export class C { m() { return 1; } get g() { return 1; } }
""", isolatedDeclarations=True)
case("iso_var_infer", """declare function g(): number;
export const x = [1, 2];
export let y = g();
export const ok = 1;
export const ok2 = "s" as const;
export const o = { a: 1, b: g() };
export const t = [1, 2] as const;
""", isolatedDeclarations=True)
case("iso_params_fields", """declare function g(): number;
export function f(a = g(), b = 1) {}
export class C { x = g(); y = 1; constructor(public p = g()) {} }
export function opt(a?: number, b: number = 1) {}
""", isolatedDeclarations=True)
case("iso_computed_names", """const k = "a";
declare const sym: unique symbol;
export class C { [k] = 1; }
export const o = { [k]: 1 };
export interface I { [sym]: number }
""", isolatedDeclarations=True)
case("iso_extends_expression", """declare function mixin(b: any): new () => {};
class B {}
export class D extends mixin(B) {}
""", isolatedDeclarations=True)
case("iso_expando", "export function f() {}\nf.x = 1;\n", isolatedDeclarations=True)
case("iso_enum_external", "const v = 1;\nexport enum E { A = v, B = 2, C = B }\n", isolatedDeclarations=True)
case("iso_default_export", "declare function g(): number;\nexport default { a: g() };\n", isolatedDeclarations=True)
case("iso_spread_shorthand", """const a = 1;
export const o = { a };
export const p = { ...o };
export const arr = [...[1]];
""", isolatedDeclarations=True)
case("iso_ok", """export function f(a: number): string { return ""; }
export const x: number = 1;
export class C { p: string = ""; m(): void {} }
export const lit = 1;
export const s = "s";
""", isolatedDeclarations=True)
case("iso_unannotated_param", "export function f(a) { return 1 as number; }\n", isolatedDeclarations=True, noImplicitAny=False)

# ---- misc ------------------------------------------------------------------------------------------------------
case("misc_strip_internal", """/** @internal */
export function i() {}
export function p() {}
export class C {
    /** @internal */ x = 1;
    y = 2;
    constructor(/** @internal */ public a: number, public b: string) {}
}
/** @internal */
export interface Hidden {}
export enum E { A, /** @internal */ B, C }
""", stripInternal=True)
case("misc_comments", """/** The thing. */
export const thing = 1;
// line comment
export function f(/** p */ p: number) {}
/**
 * Docs for C.
 */
export class C {
    /** field */
    a = 1;
    /** method */
    m() {}
}
""")
case("misc_triple_slash", """/// <reference path="./other.d.ts" />
/// <reference path="./kept.d.ts" preserve="true" />
/// <reference types="node" preserve="true" />
/// <reference lib="es2015" preserve="true" />
/// <reference types="dropped" />
export const x = 1;
""", files={"/other.d.ts": "declare const o: number;\n", "/kept.d.ts": "declare const k: number;\n"})
case("misc_declare_forms", """export declare const x: number;
export declare function f(): void;
export declare class C { m(): void; }
declare const hidden: string;
export const usesHidden = hidden;
""")
case("misc_empty_module", "import { A } from \"./other\";\nconst x: A = { a: 1 };\n", files={"/other.ts": OTHER})
case("misc_exact_optional", """export interface I { a?: number }
export function f(x?: string) { return x; }
export class C { p?: number; }
""", exactOptionalPropertyTypes=True)
case("misc_non_strict", """export function f(a = null) { return a; }
export let u = undefined;
export const o = { n: null };
""", strict=False)
case("misc_target_es5", """export class C { x = 1; get a() { return 1; } }
export const t = `x`;
""", target="es5")
case("misc_es5_lib", """export const words = "a b".split(" ");
export const mapped = [1, 2].map(n => ({ n, s: n.toString() }));
export const rec: Record<string, number[]> = {};
export function pick<T extends object, K extends keyof T>(o: T, ...ks: K[]) { return ks.map(k => o[k]); }
export const frozen = Object.freeze({ a: 1 });
export const parsed = JSON.parse("{}");
export function wrap<T>(x: T) { return [x] as const; }
""", lib="es5")
case("misc_es5_lib_classes", """export class Stack<T> {
    private items: T[] = [];
    push(x: T) { this.items.push(x); return this; }
    pop() { return this.items.pop(); }
    get size() { return this.items.length; }
    toArray() { return this.items.slice(); }
}
export const re = /a+/g;
export const fns = { upper: (s: string) => s.toUpperCase(), parts: (s: string) => s.split(",").map(Number) };
""", lib="es5")

case("misc_rewrite_relative_extensions", """import { a } from "./other.ts";
export { b } from "./other.ts";
export type T = typeof import("./other.ts");
export const x = a;
export * as ns from "./other.ts";
""", files={"/other.ts": "export const a = 1;\nexport const b = \"s\";\n"}, rewriteRelativeImportExtensions=True)

# ---- regressions (checker fixes found by the corpus diff) ------------------------------------------------------
js("reg_js_empty_object_literal", """const bar = { arguments: {} };
class A {
    /** @param {object} [foo={}] */
    constructor(foo = {}) {
        /** @type object */
        this.foo = foo;
        this.bar = bar.arguments;
    }
    get g() { return { inner: {} }; }
}
""")
case("reg_array_of_object_literals", "export let b = [{ foo: 0, m() {} }, { bar: 1 }];\nexport const e = [{}];\n")
case("reg_interface_extends_empty", """interface a {}
interface b extends a {}
interface c extends a, b {}
export interface d extends c {}
""")
case("reg_override_late_bound_name", """const prop = "foo";
class Base1 { [prop]() {} }
export class Derived1 extends Base1 { override [prop]() {} }
class Base3 {}
export class Derived3 extends Base3 { override [prop]() {} }
""", noImplicitOverride=True)
case("reg_contextual_intersection_this", """interface Component { el: any; init(data?: object): void; update(): void; }
type Def<T extends object> = T & Partial<Component> & ThisType<T & Component>;
declare function reg<T extends object>(c: Def<T>): T;
export const C = reg({ init() { this.el = 1; }, update() {}, n: 0 });
""")
case("reg_overload_related_info", """declare function f(a: string): void;
declare function f(a: number): void;
function g(a: string): void;
function g(a: number): void;
function g(a: string | number | boolean) {}
f(true);
g(true);
export const r = [1].map((x: string) => x);
""")


def main():
    real_lib = None
    out = []
    for name, files, options in CASES:
        options = dict(options)
        lib = options.pop("lib", None)
        fs = {"/lib.d.ts": LIB}
        if lib == "es5":
            if real_lib is None:
                with open(os.path.join(REF, "tsc", "internal", "bundled", "libs", "lib.es5.d.ts"), encoding="utf-8") as f:
                    real_lib = f.read()
            fs["/lib.d.ts"] = real_lib
        fs.update(files)
        out.append({"name": name, "files": fs, "options": options})
    names = [c["name"] for c in out]
    assert len(names) == len(set(names)), "duplicate case names"
    with open(os.path.join(HERE, "cases.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(out, f, indent=1, ensure_ascii=False)
        f.write("\n")
    print(f"{len(out)} cases")


if __name__ == "__main__":
    main()

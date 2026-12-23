/** Doc of A. @template T the type */
export class A<T extends object = {}, const U = string> extends Map<string, T> implements I<T> {
    static readonly s: unique symbol = Symbol();
    #p = 1n; [key: string]: any;
    /** the m @param x first @returns nothing @deprecated "quoted" é 😀 */
    m(this: this, x: T, ...rest: [a: string, b?: number, ...boolean[]]): asserts x is T & { z: 1 } { }
    get g(): `a${string}b` { return "axb"; } set g(v) { }
    constructor(private q: number, public r = -0.5e300) { super(); }
}
export interface I<T> { m?(...a: any[]): void; new (x: T): A<any>; <V>(v: V): V extends (infer R)[] ? R : keyof T }
export type M<T> = { readonly [K in keyof T as `get${K & string}`]-?: T[K] | null };
export enum E { a, b = 1 << 4, c = "x", d = 1.25 }
export declare const u: "a" | "b" | 12 | 1n | -5n | true | undefined | E.a;
export const fresh = 1, neg = -1, big = 123n, s = "l\u2028\ud83d\ude00", obj = { a: 1, get b() { return 2 }, ["c" + 1]: 3 };
export namespace N { export const v = 1; export namespace O { export type X = I<string>["m"] } }
export function f<T>(x: T): x is T & string; export function f(x: any) { return !!x }
f<string>("a"); const { a: a1, ...others } = obj; let und: Missing = 1;
declare global { interface Window { w: M<{ q: 1 }> } } declare module "amb" { export = f }

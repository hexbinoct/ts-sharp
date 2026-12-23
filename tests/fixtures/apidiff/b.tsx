import type { A, I } from "./a.js"; import * as ns from "./a.js"; import def, { E as EE } from "./a.js"; import x from "nope";
declare namespace JSX { interface IntrinsicElements { div: { id?: string } } interface Element { } }
export const el = <div id="x">text {ns.E.b}</div>;
export const fn = async function* <T,>(a: A, b?: I<T>) { yield* [1, 2]; const c = b!; [ns.fresh] = [1]; ({ q: a.q } = { q: 1 }); };
export { EE as F, ns }; export default (y = 1) => y satisfies number; label: for (const z of [1]) { break label }

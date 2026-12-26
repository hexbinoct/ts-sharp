# Review of `wip/span-checker-clean` (a4c909b)

An adversarial review of the branch described in [SPAN-CHECKER.md](SPAN-CHECKER.md), against its base f9aaa77 and Go's
`internal/checker`. No code on the branch was changed. Findings first, by severity; then what was checked and found right,
and what was not checked.

## Findings

### 1. Confirmed: two different template literal types get the same 128-bit key, found in 4 seconds

The two chains of `keyBuilder.mix` take the same word, one with xor and one with add, before a multiplication by a
constant:

    hi' = F(hi ^ w ^ C1)      lo' = G(lo + w + C3)      F(x) = fold(x * C2), G(y) = fold(y * C4)

Because the multiplier is a constant, each new chain value depends only on `hi ^ w` or `lo + w`. So two keys whose states
differ by (Δh = h ^ h', D = l - l') meet in both chains after one more word pair if `w' = w ^ Δh` and `w' - w = D`. Now
`(w ^ Δh) - w` is a sum of ±2^i over the bits i of Δh, so a solution exists exactly when `(Δh - D)` is even and
`(Δh - D) / 2` (or that plus 2^63) has no bit outside Δh. For random states that is a probability of about
(3/4)^64 = 2^-26.6 per pair of prefixes, so 2^14 prefixes give a pair, and `w` is then computed directly. The 128 bits
behave like 26 bits against a chosen word.

Arbitrary 64-bit words enter only through `writeString` (four UTF-16 units per word; `\uXXXX` in a template literal type
writes any of them). The test program does this for `getTemplateTypeKey` with one hole of type id 15 and an
8-character second text (first word varied over 2^15 values, second word solved):

    text A = "\u1ede\u0061\u0061\u0061\u1595\u8492\u8061\u2038"
    text B = "\u4416\u0061\u0061\u0061\u0002\u2a61\u3282\ucc03"
    both  -> (14806272c8a86cab, 088240da1718e412)

found after 1.7 s, the second pair after 3.8 s. In the checker `${T}A` and `${T}B` would then be one type (the second
lookup returns the first type, without comparing the texts). The pair depends on the id of the type in the hole, which
is fixed for intrinsic types such as `string`. It was not run through `tssharp`.

How bad this is: only for source written to do it (a hostile `.d.ts` in a dependency). Words made of ids, lengths and
tags cannot do it: they are below 2^34, and `w ^ w' = Δh` needs a full 64-bit Δh. Ordinary strings (ASCII text) cannot
either. Go's xxh3 is not built against adversaries either, but I know of no attack this cheap on its keys; I did not check.
Also note that any design of two parallel 64-bit chains is open to Joux's multicollisions (about 2^37 work) even without
the xor/add relation, so "128 bits" should not be claimed for adversarial input.

**Smallest change:** hash the characters of each template text with `Xxh3.Hash128` (the repo's port) and `mix` its two
halves (plus the length), instead of mixing the characters directly. Ids stay on the fast path. Strings are the only
words an attacker can choose freely, and an xxh3 digest cannot be chosen. Cost: one short xxh3 per text of a template
key; type-fest has 4.9 M template lookups with a few texts each, so roughly 0.1 s of 32 s (estimated, not measured).
`stringLiteralTypeTable` also hashes with `keyBuilder`, but compares the strings, so there it is only a matter of
flooding one table (slow, not wrong).

### 2. No accidental weakness found: the hash on the keys that really occur

Test program (copies `mix`, `fold`, `write*` verbatim) over 8 families of structured keys, up to 2^27 keys each, each against xxh3-128 over Go's byte encoding of the same key:

- full 128 bits, each 64-bit half over all keys of a family: **0 collisions** (expected 4.9e-4 per half per family);
- 40-bit windows on a sample of 2^24 keys of each family (expected 128 ± 11.3 collisions each): bits 0-39 and 24-63 of
  each half, 20 bits of each half side by side (independence of the chains), the top 20 bits of each side by side,
  `(hi ^ lo)`, and the 24-bit slot that `CacheHashMap`/`clearableMap` take from it.

Collisions in the 40-bit windows (new hash / xxh3), sample of 2^24 keys, expected 128 ± 11.3:

| Family | keys | hi[0,40) | hi[24,64) | lo[0,40) | lo[24,64) | hi20 \| lo20 | top20 \| top20 | (hi^lo)[0,40) |
|---|---:|---|---|---|---|---|---|---|
| `writeTypes([a, b])`, a, b < 11,585 | 134 M | 138 / 124 | 112 / 142 | 119 / 136 | 135 / 123 | 128 / 126 | 127 / 125 | 128 / 112 |
| `writeTypes([a, b, c])`, ids < 513 | 134 M | 122 / 123 | 119 / 127 | 136 / 121 | 135 / 120 | 133 / 119 | 124 / 130 | 128 / 116 |

The table slot (24 bits): 8,388,698 and 8,384,078 for the new hash, 8,389,255 and 8,388,064 for xxh3, expected
8,388,608 ± 2,896. The other six families (index access keys, consecutive runs with one id changed, permutations,
zero extension / shift / split, template texts, tuples) were queued behind other lanes' jobs when this was written:
see the end of this file.

In the families run, no window is further than 2 standard errors from the expected count, and the new hash is as close to it as xxh3.

Structure, by reading:

- **A word that makes a multiplication zero:** `hi ^ w ^ C1 = 0` or `lo + w + C3 = 0` gives 0 in that chain. Since the
  multiplier is a constant, this is just one of 2^64 inputs: the chain value after any word is a function of
  `state ^ w` (or `state + w`) alone, zero or not. Nothing more is lost than at any other word. At the start
  (state 0) the words needed are C1 and -C3, not small. (The real weakness of this structure is finding 1.)
- **Independence of the chains:** for words below 2^34 an xor difference and an add difference cannot both be cancelled
  by one pair of words (finding 1); the windows that put 20 bits of each chain side by side count as expected.
- **Fields:** every list starts with its length, bytes carry bit 62 and uint32s bit 61, ids are below 2^32, so the
  words parse uniquely: (1,23) and (12,3) are different words, a list and its prefix differ in the length word, a list
  extended by a zero id differs in length. Type pairs are packed `id0 | id1 << 32`; with the length in front a pair is
  not a single id. `getTupleKey` has no length, but its words are tagged bytes and untagged node ids, which also parse
  uniquely.
- **No finalization:** the state is the hash. That is fine for equality; an extra zero word changes the state
  (F(s ^ C1) ≠ s in general).
- **`getRelationKey` packs** (intersectionState, source | target << 32) without hashing. Hashed relation keys have a
  high half below 2^4 with probability 2^-60: fine. Same reasoning as Go's `getActiveMapperCacheKey`.
- **`getNodeListKey`:** `writeNode(null)` writes nothing, so `[null, n]` and `[n, null]` are one key. This is Go's
  code as well (not new).

### 3. Unsure: the hint of `ArrayTypeMapper` assumes that no source appears twice

`MapLong` returns `targets[hint - 1]` or `targets[hint]` when that source is `t`. If a source list ever had the same
type twice, Go returns the first index and the hint can return the later one: sources [A, B, A], Map(B) then Map(A)
gives the third target. The debug assertion would catch it in tests. I did not find a place that builds such a list
(type parameter lists are made with append-if-unique), but did not prove that none does, e.g. after merging mappers.

### 4. Unsure, theoretical: the sort key for a string literal with an alias without a symbol

`typeSortKey` leaves out the string prefix when `t.alias != null`, so that `CompareTypes` decides by alias type
arguments. But the other type's key still has its prefix, so the key decides between them, by the prefix of one of them.
`CompareTypes` would compare the alias type arguments first. So if such a type existed, the order could differ. Literal
types are interned by value and never get an alias, so I believe it cannot happen; the debug check compares with Go's
algorithm.

## Checked and found right

- **Borrowed lists.** All 30 or so borrow sites: every set released once on the normal path; spans of a set are not
  held across an `add` of the same set (loops that delete go backwards by index or leave after the delete;
  `removeSubtypes` deletes and breaks); new types copy what they keep (`newUnionType`/`newIntersectionType` clone,
  `createTypeReferenceEx` `ToArray`, `newTypeMapper` copies unless single, template texts and types `ToArray`, alias
  arguments `ToArray`). `instantiateChangedTypes` adds to its set after recursive calls that borrow other sets.
  `containsId` keeps the id table in step through `forgetIds` on every change that is not an append. `getUnionTypeWorker`
  counts named types with duplicates as Go's `namedTypesCount` does.
- **Exceptions and cancellation.** A set borrowed when an exception passes is simply lost; the chain stays valid. The
  language server disposes a canceled checker (`CheckerPool`: "Canceled checkers must be disposed"), so nothing of a
  canceled request reaches the next one. The active mapper stack is not unwound on an exception, as before and as in Go;
  that is why the checker is disposed. The one place in the checker that catches exceptions (`Tracer`, around
  `typeToString`) can lose sets, which is harmless.
- **Threads, two checkers.** The chain is a checker field; debug builds check checker and thread.
- **Retention.** Released sets keep types alive until reused, at most 4,096 per set and as many sets as the deepest
  recursion, for the lifetime of the checker. Active mapper lists keep up to 64 types per depth.
- **Sort order.** Keys: flags (unsigned, as Go's difference of `int(uint32)`), then named before unnamed, then 31 bits
  of the name or literal in the order of `CompareCodePoints` (the surrogate rotation is applied to one side only when the
  other is below U+D800, where it does not change the order). Different keys imply the same sign as `CompareTypes`;
  equal keys call it. Since each comparison the algorithm makes has the same result as Go's, the sequence of
  comparisons and the result are Go's even if `CompareTypes` were not transitive, and the comparisons the key decides
  are those where `CompareTypes` returns before it would assign a symbol id. The already-sorted fast path and the
  two-element path make no calls that Go would have made with side effects.
- **Order of type creation** in `getObjectTypeInstantiation` (type arguments, then alias arguments, then the key, as Go;
  the alias object is only made for a new type, it is not a type), `getUnionTypeWorker` (origin created at the same
  point), `instantiateChangedTypes` (same calls in the same order as `instantiateList`).
- **Small caches.** `activeMapperCache`: the last entry for an id wins in the list as in the map; at 64 the list moves to
  the table in order; alias keys always go to the table and are hashes with a non-zero high half; `clear` resets both.
  `stringLiteralTypeTable` compares the strings. `cachedTypeTable` keys (kind << 32 | id) are never 0.

## Not checked

- The full diff of `Checker.UnionIntersection.cs` (1,100 lines changed) and `Checker.TypeNodes.cs` line by line against
  Go; I followed the borrow sites and the union worker only. Intersections and tuple normalization are not reviewed in
  detail.
- Whether the crafted pair of finding 1 really merges two types in `tssharp` (only the hash was run).
- The template literal construction on the stack (`templateTexts`, `ValueListBuilder` growth and `Dispose`).
- Whether an attack as cheap as finding 1 exists on xxh3-128 for Go's encoding.

The test program is not in the repository: it is a single C# file that copies the hash, about 300 lines, and is easy to
write again from the description above.

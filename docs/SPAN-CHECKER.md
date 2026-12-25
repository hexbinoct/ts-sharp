# The checker's hot code, built around spans

Research on `wip/span-checker`, started from `wip/live-heap` (f9aaa77). The question: does the checker get faster if its hot
structures are built around `Span<T>`? This file has what was measured, each idea with the most it could gain, its result
and the verdict.

## 1. Where the time goes

NativeAOT, `--singleThreaded`, `perf record -g` (cpu-clock; this VM has no hardware counters, so cache misses are not
counted, only concluded from table sizes). Share of the samples of the thread that compiles, with everything below a function
unless it says "self". In type-fest another 38 % of all samples are in the threads of the garbage collector.

| What | type-fest | react-hook-form-tests | TypeScript 6 | the same in tsgo, type-fest |
|---|---:|---:|---:|---|
| Cache keys (`keyBuilder`, xxh3) | 7.9 % | 3.1 % | 2.5 % | xxh3 about 0.9 % of all samples |
| Caches by such keys (`CacheHashMap`, `clearableMap`) | 8.4 % | 4.5 % | 2.2 % | maps 8.6 % |
| `getUnionTypeEx` | 8.4 % | 5.9 % | 3.6 % | |
| `getIntersectionTypeEx` | 8.8 % | | | |
| `getTemplateLiteralType` | 6.0 % | | | |
| Allocation helpers, zeroing, page faults | 8.7 % | 6.7 % | 5.5 % | |
| Write barriers | 5.7 % | 3.5 % | 3.4 % | only while marking |
| `ArrayTypeMapper.Map` (self) | 3.7 % | 0.1 % | 0 % | 2.1 % of all samples |
| `Dictionary` | 4.4 % | 4.8 % | 4.5 % | |
| `SymbolTable` | 3.5 % | 8.4 % | 4.1 % | 1.8 % |
| `CompareTypes` | 2.9 % | 1.1 % | 0.8 % | 1.5 % |
| `HashSet` | 2.6 % | 0.9 % | 0.9 % | |
| Array store checks | 2.4 % | 1.6 % | 1.0 % | none |

The profile of TypeScript 6 is flat: outside of parsing and binding no function has more than 1.4 % of its own.

### What the structures are used for

Counted in a build with counters, type-fest, one checker:

| Structure | Count | What it shows |
|---|---:|---|
| Conditional type instantiations | 12.4 M | 85 % are in the cache, yet each made an array for its type arguments first |
| Object type instantiations | 2.7 M | 62 % in the cache, the same |
| Type references | 2.1 M | 77 % in the cache, the same |
| Unions looked up | 1.1 M | 72 % in the cache; three arrays each, and a new type copied its list once more |
| Intersections | 13.5 M | only 1.3 M get as far as the cache, the others are `never` or a single type. Half of them used a `HashSet` for two types: a set that was large once kept it for good |
| Template literals | 4.9 M | 97 % give a type that exists; each built its strings in a `StringBuilder` first |
| Cache keys | 32.5 M | 29 bytes on average |
| Caches of active mappers | 34 M lookups | 87 types in 3,125 slots on average, so nearly each lookup is a cache miss. 69 % of the lookups are in caches with at most 8 types |
| `ArrayTypeMapper.Map` | 35 M hits | at index 86 on average: tuples map their type parameters one after the other, each with a search from the start |
| Sorting for a union | 1.0 M | 27 types on average; 76 % are sorted already, 19 % consist of two sorted runs |

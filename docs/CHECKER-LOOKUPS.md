# Less work in the checker

Work of 2026-12-26 on `wip/checker-lookups`, points 6 to 8 of [SPAN-CHECKER.md](SPAN-CHECKER.md), section 6, and what a new look at the profiles
gave. Each idea is one commit. The number of types, symbols and instantiations and every output are the same as before.

**State: not finished.** The code is complete. The timings of the final code and the full test suites are still to run, see "Checked, and not checked".

## Result

Times of the final code are still to be measured. What is known is from builds before the last change to the branches of conditional types. In those builds an assertion made
each walk again even in release, so they show none of the gain of that idea. NativeAOT, Linux x64, 4 cores, rounds with all builds in turns, mean difference of the runs of one
round ± standard error:

| Project | Mode | Rounds | `main` again | this branch | peak memory |
|---|---|---:|---:|---:|---:|
| react-hook-form-tests | single | 20 | -0.3 % ± 1.6 | **-5.3 % ± 1.4** | -1.7 % |
| TypeScript 6 compiler, emit | single | 12 | -1.0 % ± 3.8 | -3.4 % ± 3.4: not proven | -0.6 % |
| TypeScript 6 compiler, `--noEmit` | single | 14 | +6.2 % ± 3.6 | not usable, the machine was not quiet | -1.3 % |
| type-fest | parallel | 4 | +5.5 % ± 2.8 | not usable | |

An earlier series for the first commit alone: TypeScript 6 emit -1.4 % ± 0.5 (`main` again +0.1 % ± 0.8, 10 rounds).

Allocated (`--extendedDiagnostics`, single-threaded, exact, files written), the same builds:

| Project | `main` | this branch |
|---|---:|---:|
| type-fest | 8,519 MB | 7,877 MB (-7.5 %) |
| react-hook-form-tests | 627 MB | 615 MB (-1.9 %) |
| TypeScript 6 `src/compiler` | 693 MB | 689 MB |

## How the repeated work was found

A profile shows where the time goes, not whether it was needed. So about 70 functions of the checker got a wrapper that writes down the arguments of
each call (ids of types, nodes and symbols), and adds up the time and the instantiations of the first, the second and all later calls with the same
arguments. That is a normal `dotnet build -c Release`, one checker, a few minutes per project. The times include the wrappers, so they only give the
order. What came out, without the functions that are cached and only read their result:

| Function | Project | Calls again with the same arguments | Verdict |
|---|---|---|---|
| `getIndexTypeForMappedType` | type-fest | 130,000 of 206,000, with 19 of its 29 million instantiations (the project has 66) | "The names of a mapped type's keys" |
| the type of a branch of a conditional type | type-fest | 5.5 million calls for a few thousand nodes | "The branches of a conditional type" |
| a property that a union or intersection does not have | react-hook-form-tests | 52,000 of 57,000 | left alone, see "Not done" |
| `getJsxManagedAttributesFromLocatedAttributes` | react-hook-form-tests | 6,500 of 12,900 | cannot change, see "Not done" |
| `getContextualType` | react-hook-form-tests | 395,000 of 473,000 | the result depends on the inferences at that moment |
| `getFlowTypeOfReference` | TypeScript 6 | 62,000 of 250,000 | the same: it depends on the types resolved so far |

In TypeScript 6 nothing else stands out. Its profile is flat, and its repeated calls are short ones to results that are kept.

## The ideas

### Names that are not in a table (`SymbolTable`)

The claims of SPAN-CHECKER.md were counted again, and hold. react-hook-form-tests has 8.2 million lookups, and 6.9 million find nothing: 3.1 million in the
global type `Object` with its 7 members, 2.4 million in tables with up to 4 entries, 0.9 million in tables with 9 to 16. A lookup without an index reads
the name of each entry, through two references: 39 million entries, 37 million of them for nothing.

The branch `wip/span-checker-tags` has one byte for each entry in tables with 5 to 16 entries. It was not taken. The object `SymbolTable` has a gap of 4
bytes, and that is enough for a better filter: 32 bits, of which each name sets two, chosen by its length, its first and its last character. If the two bits
of a name are not both set, the name is not in the table, and the lookup ends before it reads any entry.

| Table, react-hook-form-tests | Lookups that find nothing | end at the filter |
|---|---:|---:|
| 1 to 4 entries | 2,430,000 | 98 % |
| 7 entries (`Object`) | 3,076,000 | 88 % |
| 5, 6 and 8 entries | 149,000 | 89 % |
| 9 to 16 entries | 872,000 | 75 % |

So it helps the small tables too, which have no tags in the other version, no table grows, and the code is a third of the size. Entries read for nothing go from
37 to 5 million. A tag for each entry would also help lookups that find something, but those read only 2 million entries in all.

A deleted name leaves its bits behind, which costs a lookup of the entries at worst. `SymbolTableMatchesAModel` compares the table with a plain list.

### Ancestors of identifiers (`markLinkedReferences`)

One switch over the kind in place of five delegates for each ancestor. A node has one kind, so it still matches one of the five at most. More important: the
walk to the top of the file is only needed for an identifier that will be marked in the end. That is asked first now, and it is not the case for names of
declarations, for names in types and for both sides of `a.b`. Nothing else in the function applies to an identifier.

### The branches of a conditional type (`getTypeOfBranch`)

`getConditionalType` asks for the type of the node of a branch each time a conditional type is instantiated: 5.5 million times in type-fest. The type itself is
kept in `typeNodeLinks`, but `getConditionalFlowTypeOfType` walks from the node to the statement every time, and for each conditional type on the way it asks for
the type of the check type. That is another such walk, which asks for the check types further out again. With n conditional types nested in true branches
these are 2^n walks.

`ConditionalRoot` keeps the types of its two branches now, which answers 99 % of the calls in type-fest. The checker also keeps those of the check and extends types that the
walks ask for, so that the walks that are left are no longer 2^n. For 20 conditional types nested in true branches, one run each (not a measurement): main 4.1 s, with the branches alone
3.9 s, with both 0.5 s; tsgo needs 2.6 s, since it makes the same walks.

**Can the result change while types are being resolved?** In general it can, so a result is only kept if a second call could do nothing but read what the first one read:

- The nodes that are asked for are the same in each call, since they depend only on the syntax and on types that were read before.
- After the first call, the type of each of these nodes is in `typeNodeLinks`, and so are the constraint types of mapped types and of their type
  parameters. A second call finds them, so it resolves nothing and does not look at the stack of types being resolved.
- Such an entry can be replaced once more: if a node is asked for while its type is being resolved, the inner call stores a type, and the outer one stores its own
  afterwards. Fields of this kind are written through `ReplacedTypes.Set`, which counts it, and a changed count makes all kept types invalid. This happens
  1,144 times in type-fest, 91 times in react-hook-form-tests.
- Whatever else the result can depend on makes `unsettledTypes` larger, and then it is not kept: kinds of nodes that are not in `typeNodeLinks` (`?T` and the
  like in JSDoc, optional elements of tuples), an intersection of several constraints (it leaves out empty object types as far as their members are resolved),
  an indexed access whose object type is not a type variable, and a type parameter whose constraint is being resolved.

What remains are pure functions of types that do not change (`getActualTypeVariable`, `getSubstitutionType` with its table). A debug build makes each call as before and
compares the result, so all tests of a debug build check this.

### The names of a mapped type's keys (`instantiateNameType`)

For `{ [K in Keys as K extends X ? never : K]: ... }`, `keyof` and the members need the name type once for each key. This was a third of all instantiations in type-fest,
nearly all of them for the same types again: one key made two mappers, pushed two mappers on the stack of active mappers, and then found the instantiation of the
conditional type that had been there since the first time.

If the name type is a conditional type that refers to no type parameter but `K`, the key alone says which instantiation it is. It is looked up directly, and the
two counters of instantiations go up by what the old way would have added: one for the conditional type, and one more in an instantiated mapped type, whose
`K` is mapped to a type parameter of its own first. The conditions, all checked for each key:

- the mapper is the one that `instantiateAnonymousType` makes, and its second part maps the new type parameter to itself without instantiating anything;
- this second part is not active, since then the second instantiation would come from its cache and not be counted;
- neither of the two limits of `instantiateTypeWithAlias` (100 deep, 5 million) would be reached;
- the instantiation exists.

Otherwise everything is as before. A debug build does it both ways and compares result and counters. 6.6 of the 7.9 million keys of type-fest take the short way, and 99.8 %
of those where the shape is right.

### Properties of unions and intersections (`createUnionOrIntersectionProperty`)

Go's `OrderedSet` for the different properties was three objects for each call, and a dictionary as soon as it was used. Most calls find one property or none. It is a
list now, made when there is a second one, with a `HashSet` beside it from 16 properties on.

### Targets with many properties (`propertiesRelatedTo`)

A type like the attributes of an HTML element has nearly 300 properties, all optional, and the source has a few. Two loops go over all of them for each element: one looks for
required ones that are missing, the other one looks up each name in the source, and then in `Object`. For a list of at least 16 properties the places of the
required ones and the bits of each name (as in `SymbolTable`) are kept, from the second time on that it is a target. So the first loop only sees the required
ones, and the second one passes over a name with one comparison if neither the source nor `Object` can have it. This applies to sources whose members are
resolved and that have no signatures. A debug build looks up each name that is passed over.

## Not done, and why

- **Properties that a union does not have.** They are not kept in the property cache of the union, so `isDiscriminantProperty` looks for the same names in all members again: about 1.4 % of
  react-hook-form-tests and 1 % of type-fest. A name that is missing now can be there later, while the members of an object or mapped type are being resolved: they are empty until then, and
  marked as resolved. In react-hook-form-tests three quarters of the repeated calls happen while something is being resolved, in type-fest half, so "only when nothing is" does not help. It would take a mark on each type for this
  state. It was not seen in any of the three projects that a missing property appeared later.
- **The props of a JSX element.** `getStaticTypeOfReferencedJsxConstructor` makes a new type for each call, three for each element like `<div>`, and each is a new
  instantiation of `LibraryManagedAttributes`, 5.7 % of react-hook-form-tests. tsgo does the same. One type would be enough, but then the number of types is
  another, and with it the ids, which decide the order of some types.
- **`checkContextualDeprecations`**, 3 % of react-hook-form-tests, only finds suggestions, which the command line does not print. It makes types on the way, so leaving it
  out changes their number, too.
- **All keys of a mapped type at once.** With the short way above, the rest of a repeated `getIndexTypeForMappedType` is under 1.5 % of type-fest.

## Checked, and not checked

| Check | On which state | Result |
|---|---|---|
| Every file, exit code and output, and the numbers of types, symbols and instantiations against `main` (`scripts/compare_builds.py`) | all ideas, before the last change to the branches | the same in all 9 command lines, type-fest included |
| Compiler tests in debug, where each shortcut is compared with the long way | before "Targets with many properties" and the last change to the branches | 55,476 of 55,479, as `main` |
| Unit tests in debug | after five of the six ideas | 11,652, none fails |
| Unit tests of the checker and the syntax tree in debug | final code | 1,801, none fails |
| Compiler tests about conditional and mapped types, inference and JSX, in debug | final code | 311 configurations, all pass |
| Everything else in CONTRIBUTING.md: all compiler tests in debug and release, all unit tests, command line and language service tests, the comparison with tsgo on real projects | final code | **not run yet** |
| Times on the final code; whether the types of check and extends types gain anything outside of deep nesting | final code | **not run yet** |

An assertion that is only meant for debug builds must be `System.Diagnostics.Debug.Assert`. `Debug` alone is the class of `TsSharp.Core`, which release builds run as well.

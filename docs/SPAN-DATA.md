# Data layout and the front end: what spans can still give

Research of 2026-12-25 on branch `wip/span-data`, on top of `wip/live-heap`. The question was which structures built around
`Span<T>` would make scanner, parser, binder, printer and the data between them faster. This page has the limit of each idea (the
share of a run that it could save at most), what was built, and what came out.

(Draft: numbers follow.)

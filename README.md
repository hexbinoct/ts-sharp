# ts-sharp

A TypeScript compiler in C# (.NET 11 / C# 15), aiming for exact behavioural parity with **TypeScript 7.1.2**,
and high performance (spans, interning, dense id side tables, pooled buffers, parallel checking, NativeAOT).

- Plan and milestones: [docs/PLAN.md](docs/PLAN.md)
- Architecture: [docs/DESIGN.md](docs/DESIGN.md)
- Porting rules: [docs/PORTING.md](docs/PORTING.md)
- Progress: [docs/SCOREBOARD.md](docs/SCOREBOARD.md)

## Getting started

```sh
python scripts/fetch_reference.py      # clones microsoft/TypeScript@v7.1.2 into external/ (read-only reference + tests)
dotnet build TsSharp.slnx
dotnet test --project tests/TsSharp.Tests/TsSharp.Tests.csproj
```

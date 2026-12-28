# Contributing

ts-sharp should do exactly what TypeScript 7.1.2 does, mistakes included. So the best bug report is a small input for which
`tssharp` and `tsc` 7.1.2 give different results, with both outputs. If both do the same and it looks wrong, it belongs in
[microsoft/TypeScript](https://github.com/microsoft/TypeScript/issues).

## Set up

You need the .NET SDK 11.0.101 or later, Python 3 and git.

```sh
python scripts/fetch_reference.py     # TypeScript v7.1.2 (about 70,000 files) into external/, which git ignores
dotnet build TsSharp.slnx
```

On Windows, allow long paths first: `git config --global core.longpaths true`. On Linux, `bash scripts/cloud_setup.sh` does
all of this and installs the SDK if it is missing.

## Rules for code

[docs/PORTING.md](docs/PORTING.md) has them all. In short: code with an effect that a user can see follows the Go code, function by
function and with the same names, so that both can be read side by side. How it works underneath (text, memory, threads,
protocols) is made for .NET. Do not edit files in `Generated/` folders; `tools/TsSharp.Generators` and `scripts/` make them.

## Checks

All of these must pass before a change goes into `main`. The build has to be free of warnings.

```sh
dotnet build TsSharp.slnx
dotnet test --project tests/TsSharp.Tests/TsSharp.Tests.csproj
```

```sh
# TypeScript's compiler tests: 55,476 pass and 3 fail (one test file with invalid UTF-8). Takes 4-25 minutes.
dotnet run --project tests/TsSharp.Baselines -c Release -- run --no-scoreboard
```

```sh
# Its command line tests. All pass. The other folders are tsbuild, tscWatch and tsbuildWatch.
dotnet run --project tests/TsSharp.Baselines -c Release -- tsc --subfolder tsc
```

```sh
# Its language service tests: 4,243 of 4,243. The first command translates them from Go, and needs Go.
python scripts/gen_fourslash_tests.py
dotnet run --project tests/TsSharp.Fourslash -c Release
dotnet run --project tests/TsSharp.Fourslash -c Release -- --server
```

A change to speed or memory needs numbers from before and after, measured in turns on a machine that does nothing else:
`scripts/bench_ab.py` for the compiler, `scripts/bench_lsp.py` for the language server.

- A change in `src/TsSharp.Gc` needs the tests of [docs/GC-TESTS.md](docs/GC-TESTS.md), too.
- `scripts/turns.py` lets several agents share one machine: builds and tests a few at a time, measurements alone.
- `scripts/verify_all.sh` runs all of these checks for one commit.
- `scripts/differential.py` compares with tsgo on real projects ([docs/DIFFERENTIAL.md](docs/DIFFERENTIAL.md)).
- `scripts/api_diff.py` compares the answers of the API.
- The Go programs in `tools/oracle` write down what each stage of tsgo does ([docs/ORACLE.md](docs/ORACLE.md)).

By contributing you agree that your work is licensed under the [Apache License 2.0](LICENSE.txt).

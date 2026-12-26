# ts-sharp

The TypeScript 7 compiler in C#. `tssharp` does what `tsc` 7.1.2 does: it checks types, writes JavaScript and declaration
files, builds projects with references, watches files, and runs as a language server for editors. It is one program of
about 23 MB that needs neither Node.js nor .NET installed.

TypeScript 7 is written in Go. ts-sharp is a port of that code: the rules of the language are translated function by
function, because any difference would be a wrong answer, and what lies underneath (text, memory, threads, protocols) is made
for .NET. The goal is the same output, byte for byte.

> ts-sharp is an independent project, not made or endorsed by Microsoft.

## How close is it?

Measured with TypeScript's own tests and reference files, on Linux x64:

| Tests | Identical |
|---|---:|
| Compiler: errors, types, symbols, JavaScript, declarations, source maps | 55,476 of 55,479 |
| Command line, `--build`, `--watch` | 775 of 775 |
| Editor features: completions, hover, rename, fixes and so on | 4,243 of 4,243 |
| API of the npm package `typescript` | 1,254 of 1,254 |

Of the 55,479, 47,470 are files that must match byte for byte. The others are checks that no file appears where TypeScript
has none, for example no errors for correct code. The three that differ belong to one test file with invalid UTF-8. The API
tests leave out eight about TypeScript's WebAssembly build. On eight open-source projects, 57 command lines gave the same
output and the same files as `tsc`. The details are in [docs/STATUS.md](docs/STATUS.md), and every known difference is in
[docs/KNOWN_DIFFS.md](docs/KNOWN_DIFFS.md).

## How fast is it?

About as fast as `tsc` 7 or faster. On Linux x64 it has [a garbage collector made for it](docs/GC-SHOWCASE.md), and needs about as much memory as `tsc` on large builds.
On other systems it has the one of .NET so far, and needs more memory on most projects: there it avoids garbage collections, because a compilation ends soon.

| Project | `tsc` 7.1.2 | `tssharp` with .NET's collector | with its own | Memory, `tsc` | Memory, `tssharp` with .NET's collector | with its own |
|---|---:|---:|---:|---:|---:|---:|
| type-fest, check only | 18.46 s | 15.66 s | 13.15 s | 6,533 MB | 5,724 MB | 5,161 MB |
| TypeScript 6 compiler, check only | 1.00 s | 0.96 s | 0.89 s | 301 MB | 438 MB | 326 MB |
| TypeScript 6 compiler, with output | 1.77 s | 1.52 s | 1.52 s | 492 MB | 764 MB | 442 MB |
| TypeScript 6, all of it (`--build`) | 2.10 s | 1.95 s | 1.91 s | 424 MB | 1,104 MB | 426 MB |
| react-hook-form with tests, check only | 1.20 s | 0.89 s | 0.80 s | 382 MB | 639 MB | 390 MB |
| vscode-languageserver-node (`--build`) | 1.63 s | 1.66 s | 1.62 s | 240 MB | 1,044 MB | 299 MB |
| yjs, check only | 0.36 s | 0.31 s | 0.27 s | 137 MB | 213 MB | 186 MB |
| ky, check only | 0.08 s | 0.08 s | 0.07 s | 52 MB | 71 MB | 61 MB |

A cloud machine with 4 cores (Xeon, 2.1 GHz), 2026-12-26, medians of 6 to 16 runs in turns. Its own collector is what you get on Linux x64 ([details](docs/GC-SHOWCASE.md)).
In these eight cases the time of `tssharp` was 0.74 to 1.06 times that of
`tsc`, and single-threaded, in four of them, 0.80 to 0.97 times. The ratio depends on the CPU; more cases, measured on another day, are in [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

As a language server, on all of the TypeScript 6 source code (2026-12-23; medians; 1 in 20 takes longer than the number in
brackets):

| After an edit | `tsc` 7.1.2 | `tssharp` |
|---|---:|---:|
| Hover | 12 ms (17) | 15 ms (24) |
| Completion | 14 ms (34) | 15 ms (48) |
| Errors | 85 ms (120) | 93 ms (129) |
| Memory | 323 MB | 470 MB |

With its own collector it needs about 30 % less memory while you type, and a typical pause takes 3.5 ms instead of 29 ([details](docs/GC-SHOWCASE.md#in-an-editor)).

How this was measured, and the rest of it: [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

## State

| Platform | State |
|---|---|
| Linux x64 | Developed and tested here. Needs a CPU with AVX2 (most since 2013-2015) |
| Windows x64 | Passes the same tests as on Linux (Windows 11, December 2026). Needs a CPU with AVX2, too |
| macOS, Linux arm64 | Should build, but the current version has **not been tested** there. The code that watches files on macOS has never run |

The language server passes all of TypeScript's tests, but has not been used much in a real editor yet. There are no ready-made
downloads: build it from source.

Like `tsc` 7, it does not have the JavaScript API of TypeScript 6 and earlier (`ts.createProgram` and so on).

## Build

You need the [.NET SDK](https://dotnet.microsoft.com/download) 11.0.101 or later, and what
[Native AOT](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites) needs: `clang` and `zlib1g-dev` on
Ubuntu, the Xcode command line tools on macOS, "Desktop development with C++" of Visual Studio on Windows.

```sh
git clone https://github.com/hexbinoct/ts-sharp.git
cd ts-sharp
dotnet publish src/TsSharp.Cli -c Release -r linux-x64 -o out
```

Use `win-x64`, `osx-arm64` or `linux-arm64` instead of `linux-x64` for other systems. The program is `out/tssharp`. On Linux x64 it contains the garbage collector made for it;
with `-p:TsSharpGc=false`, or with another .NET runtime than 11.0.1, it gets the one of .NET.

## Use

It takes the options of `tsc`:

```sh
tssharp --noEmit                # check the project in this directory
tssharp -p tsconfig.json        # compile it
tssharp --build --watch         # build with references, and again after each change
tssharp --init                  # make a tsconfig.json
```

**In an editor:** `tssharp --lsp --stdio` is a language server for any editor with a client for the Language Server Protocol.
For VS Code, see [docs/M8.md, section 5.2](docs/M8.md#52-first-usable-milestone-m8a).

**From a program:** `tssharp --api` speaks the protocol that the npm package `typescript` 7 uses to talk to its compiler.

## Read more

| | |
|---|---|
| [CONTRIBUTING.md](CONTRIBUTING.md) | Setting up, the tests, reporting a difference |
| [docs/DESIGN.md](docs/DESIGN.md) | How the code is organised |
| [docs/PORTING.md](docs/PORTING.md) | From Go to C#: the rules |
| [docs/M8.md](docs/M8.md) | The language server: what was ported, what was designed for .NET, and why |
| [docs/BENCHMARKS.md](docs/BENCHMARKS.md) | All measurements, and what they led to |
| [docs/GC-SHOWCASE.md](docs/GC-SHOWCASE.md) | A garbage collector made for this one program: what it brings, and what it cannot do |
| [docs/HISTORY.md](docs/HISTORY.md) | How it was built |

Most of the code was written with Claude Code, and checked against TypeScript's tests as described above.

## License

[Apache License 2.0](LICENSE.txt), like TypeScript. The compiler is Copyright (c) Microsoft Corporation; [NOTICE.md](NOTICE.md)
lists everything that comes from others. TypeScript is a trademark of Microsoft.

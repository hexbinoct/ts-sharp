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

On Linux x64 and on Macs with Apple silicon it has [a garbage collector made for it](docs/GC-SHOWCASE.md). On Linux it took 7 to 40 % less time than `tsc` 7 in these eight cases, with about as much memory or less in the larger ones.
On other systems it has the one of .NET so far. With that one it is about as fast or faster, and needs more memory on most projects, because it avoids collections: a compilation ends soon.

| Project | `tsc` 7.1.2 | `tssharp` with .NET's collector | with its own | Memory, `tsc` | Memory, `tssharp` with .NET's collector | with its own |
|---|---:|---:|---:|---:|---:|---:|
| type-fest, check only | 19.30 s | 13.80 s | 11.53 s | 6,668 MB | 4,958 MB | 4,376 MB |
| TypeScript 6 compiler, check only | 1.07 s | 1.02 s | 0.96 s | 308 MB | 368 MB | 320 MB |
| TypeScript 6 compiler, with output | 1.97 s | 1.57 s | 1.53 s | 499 MB | 586 MB | 430 MB |
| TypeScript 6, all of it (`--build`) | 2.24 s | 2.08 s | 1.96 s | 416 MB | 852 MB | 326 MB |
| react-hook-form with tests, check only | 1.08 s | 0.91 s | 0.79 s | 385 MB | 574 MB | 365 MB |
| vscode-languageserver-node (`--build`) | 1.84 s | 1.62 s | 1.62 s | 240 MB | 817 MB | 243 MB |
| yjs, check only | 0.36 s | 0.36 s | 0.28 s | 137 MB | 191 MB | 172 MB |
| ky, check only | 0.10 s | 0.12 s | 0.09 s | 52 MB | 68 MB | 58 MB |

A cloud machine with 4 cores (Xeon, 2.1 GHz), 2026-12-26, medians of 6 to 16 runs in turns; the times of the smallest projects are uncertain by 5 %. Its own collector is what you get on Linux x64 ([details](docs/GC-SHOWCASE.md)).
With .NET's collector, the time of `tssharp` was 0.71 to 1.15 times that of `tsc`, and single-threaded, in four of them, 0.77 to 0.98 times; with its own, 0.60 to 0.93 and 0.63 to 0.90.
The ratio depends on the CPU; more cases, measured on another day, are in [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

As a language server, on all of the TypeScript 6 source code, with edits in a file of 270 KB (2026-12-26; medians of 66 edits; 1 in 20 takes longer than the number in brackets):

| After an edit | `tsc` 7.1.2 | `tssharp` with .NET's collector | with its own |
|---|---:|---:|---:|
| Hover | 10.8 ms (15) | 6.9 ms (8) | 6.8 ms (8) |
| Completion | 9.9 ms (37) | 8.2 ms (70) | 6.1 ms (22) |
| Errors | 82 ms (102) | 81 ms (99) | 79 ms (86) |
| Memory while typing | 260 MB | 379 MB | 254 MB |

In smaller projects it needs more memory than `tsc` while you type, also with its own collector ([details](docs/LSP-LATENCY.md)).

How this was measured, and the rest of it: [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

## State

| Platform | State |
|---|---|
| Linux x64 | Developed and tested here. Needs a CPU with AVX2 (most since 2013-2015) |
| Windows x64 | Passes the same tests as on Linux (Windows 11, December 2026). Needs a CPU with AVX2, too |
| macOS on Apple silicon | Gives the same results as `tsc` on fifteen projects, with `--watch` and in the editor (M4 Pro, December 2026). TypeScript's own tests have not run there yet |
| Linux arm64, macOS on Intel | Should build, but nobody has tried |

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

Use `win-x64`, `osx-arm64` or `linux-arm64` instead of `linux-x64` for other systems. The program is `out/tssharp`. On Linux x64 and Apple silicon it contains the garbage collector made for it;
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

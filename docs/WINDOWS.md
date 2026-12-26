# Work on a Windows machine

From 2026-12-26, up to three machines work on ts-sharp, each on its own branches, so that nobody does anything twice:

| Machine | Work | Guide |
|---|---|---|
| Linux x64 (cloud) | the garbage collector: `wip/gc*` | [STATUS.md](STATUS.md), "In progress" |
| Mac | does `main` work on macOS (`wip/macos`); lookups by span in the checker: `wip/span-checker-clean` | [MAC.md](MAC.md) |
| Windows | does `main` work on Windows (`wip/windows`); printer, names and emit: `wip/span-data` | this page |

All may merge into `main`: pull first, and run the checks on the merged state.

## Set up

Needed: the .NET SDK 11.0.101 or later, "Desktop development with C++" of Visual Studio or its Build Tools (for NativeAOT), Git, Python 3, Go 1.22 or later (it
fetches the version that TypeScript asks for), Node with npm. In PowerShell:

```powershell
git config --global core.longpaths true
git clone https://github.com/hexbinoct/ts-sharp C:\src\ts-sharp
cd C:\src\ts-sharp
python scripts/fetch_reference.py
dotnet build TsSharp.slnx
```

Take a short folder such as `C:\src`: some paths in TypeScript's tests are long. The virus scanner looks at each of the 70,000 files and makes everything slower. If it is
your decision to make on this machine, exclude the folder; on a computer that belongs to a company, ask first.
Switch off sleep while plugged in, if it is to work alone.

## 1. Does main work on Windows?

**Done on 2026-12-26:** yes, after five fixes. Results in [STATUS.md](STATUS.md), "What was checked". Left: using it in VS Code for real work. What
follows is how it was to be done, for the next time. The file watcher's tests need a machine that is not overloaded, and compilers that run at the same time need memory: Docker or
WSL can hold 20 GB of it.

Nobody had run the current version there. Run all checks of [CONTRIBUTING.md](../CONTRIBUTING.md) on `main` with `python` in place of `python3`, and write down every failure
before fixing any: often several have one cause. Fixes go to `wip/windows`, and from there into `main`. Look especially at these:

- **Watching files.** `src/TsSharp.Compiler/FsWatch/WindowsBackend.cs` has never run. Its tests (`tests/TsSharp.Tests/FsWatch`, `FsWatchTestUtil.cs`) are skipped on Linux.
  Afterwards by hand: `tssharp -w` and `tssharp -b -w` in a small project; change, add, rename and delete files and folders.
- **Stack size.** NativeAOT gives Windows programs 1.5 MB for the main thread. The project sets its own size for pool threads, tested on Linux only ([M8.md](M8.md), 3.3). Compile
  `external/TypeScript/tsc/testdata/tests/cases/compiler/binderBinaryExpressionStress.ts` with the published `tssharp.exe`, in parallel mode and with `--singleThreaded`. It must not crash.
- **Paths:** drive letters in both cases, `\\server\share`, long paths, files that differ only in case.
- **The language server** through standard input and output and through a named pipe, and in VS Code ([M8.md](M8.md), 5.2).
- **The differential test** (`python scripts/differential.py C:\src\work`) was written on Linux, and makes some symbolic links, which need the developer mode of Windows. If a part
  of the script does not work on Windows, fix the script.

A test that asserts something about Linux is not a reason to change the product: compare with what tsgo does on Windows (`go -C external/TypeScript/tsc build ./cmd/tsc`).
At the end, a table for Windows in [STATUS.md](STATUS.md), "What was checked", and the row in README.md, "State".

## 2. `wip/span-data`

6-12 % less CPU time when files are written, single-threaded. It compiles and its unit tests pass; everything else is open: "Next steps" in `docs/SPAN-DATA.md` on that branch.
**It was reviewed: continue on `wip/span-data-review`**, which is the same branch plus the review (`docs/SPAN-DATA-REVIEW.md`) and its tests. No input was found that changes the output, and
all command line baselines and about half of the scoreboard pass in Debug. Merge `main` into it first. What the review asks for: change `StringUtil.HashPath` as it describes (short names share
too many hashes; that costs time, never a wrong result), and remove the `Skip` from its test. Then all checks (the scoreboard once in Debug, that is what tests the skipped walks), then each idea measured by itself. What a change
has to show is in [MAC.md](MAC.md), "What a change has to show before it is merged".

Times on Windows can only be compared with times from the same machine and series. `scripts/turns.py` does not work on Windows, so let only one agent at a time measure.

## With WSL

If WSL 2 is on the machine, it is a full Linux x64, on which everything works, the garbage collector included. It is the better place for the measurements of part 2:
clone into the file system of Linux (`~/ts-sharp`, not `/mnt/c`) and run `bash scripts/cloud_setup.sh`.

# Comparing tsc and ts-sharp on your computer

One program measures everything and writes one file: `scripts/compare.py`. It needs no account, and only its `setup` needs the network. What came out so far: [COMPARISON.md](COMPARISON.md).

It measures, for `tsc` 7.1.2 from npm and `tssharp`: time, processor time and peak memory of whole projects, with many threads and with one; what each step takes; `--checkers` 1 to 16; building again after a change; `--watch`; start-up; the language server
as an editor uses it (hover, completion, errors, references, memory while typing); size; on Linux also energy. After every run it compares the output and all files of both.

## 1. The computer

- Not a virtual machine, not Docker or WSL.
- Power supply connected. A laptop on a hard surface, lid open.
- 16 GB of memory at least: the build of VS Code alone needs 11. 25 GB of free disk.
- Close everything else: browser, editor, chat, cloud drives, updates. Then leave the computer alone until it is finished.

## 2. What to install

**Linux** (Ubuntu 24.04 or 26.04; the desktop edition is fine). To use a disk of its own: write the installer to a USB stick, start from it, and *install* to the external disk ("Something else" lets you choose it; put the boot loader on that disk, too). Do not measure from the live stick.

```sh
sudo apt update && sudo apt install -y git nodejs npm python3 clang zlib1g-dev curl
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 11.0
echo 'export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"' >> ~/.bashrc && source ~/.bashrc
```

Before measuring: full speed, and the right to read how much energy the processor used (both until the next restart).

```sh
sudo apt install -y linux-tools-common linux-tools-generic; sudo cpupower frequency-set -g performance
sudo chmod -R a+r /sys/class/powercap/intel-rapl:0/
```

**macOS**

```sh
xcode-select --install
brew install node git python dotnet-sdk
```

Before measuring: System Settings, Battery, Low Power Mode: Never. Start `run` with `caffeinate -i` in front, so that the Mac stays awake.

**Windows** (PowerShell)

```powershell
winget install Git.Git OpenJS.NodeJS.LTS Python.Python.3.13 Microsoft.DotNet.SDK.11
winget install Microsoft.VisualStudio.2022.BuildTools --override "--add Microsoft.VisualStudio.Workload.VCTools --includeRecommended --passive"
```

Before measuring: Settings, System, Power: "Best performance". Turn on developer mode (Settings, System, For developers), which symbolic links need. Add the folder of the measurements to the exclusions of Windows Security
(Virus & threat protection, Exclusions), since otherwise you measure the virus scanner; remove it afterwards.

## 3. Measuring

In a terminal, not in an editor. On Windows, `python` instead of `python3`, and `$HOME\ts-compare` instead of `~/ts-compare`.

```sh
git clone https://github.com/hexbinoct/ts-sharp && cd ts-sharp
```

```sh
python3 scripts/compare.py setup ~/ts-compare
```

Downloads and builds, 15 to 40 minutes, most of it for the network. At the end it must say "Ready".

```sh
python3 scripts/compare.py run ~/ts-compare --quick
```

A trial of 20 to 40 minutes. If something fails, it says so at the end; better now than after two hours.

```sh
python3 scripts/compare.py run ~/ts-compare
```

The real one, 2 to 4 hours. If it stops, the same command goes on where it was. **Leave the computer alone meanwhile.**

The last lines say where the result is: a file in `benchmarks/results/`. Nothing in it names you or your computer. `python3 scripts/compare.py report` makes the tables from all files in that folder.

#!/usr/bin/env python3
"""Build ts-sharp's own garbage collector (src/TsSharp.Gc) as a shared library.

    python3 scripts/build_gc.py [--out artifacts/gc] [--debug] [--epsilon]

Use it with a tssharp that was published with -p:IlcStandaloneGCSupport=true:

    DOTNET_GCPath=$PWD/artifacts/gc/libtsgc.so tssharp ...

--epsilon makes a library that never collects unless TSGC_EPSILON=0 is set: the upper limit of what a collector can reach in speed.
Linux x64, and macOS on Apple silicon (libtsgc.dylib, docs/GC-MACOS.md). Needs clang++.
"""
import argparse
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
SOURCE = ROOT / "src" / "TsSharp.Gc"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", type=pathlib.Path, default=ROOT / "artifacts" / "gc")
    ap.add_argument("--cxx", default="clang++")
    ap.add_argument("--debug", action="store_true")
    ap.add_argument("--epsilon", action="store_true")
    ap.add_argument("-D", action="append", default=[], metavar="NAME=VALUE", help="for experiments")
    args = ap.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    is_mac = sys.platform == "darwin"
    out = args.out / (("libtsgc-epsilon" if args.epsilon else "libtsgc") + (".dylib" if is_mac else ".so"))
    flags = ["-std=c++20", "-fPIC", *(["-dynamiclib", "-arch", "arm64", "-mmacosx-version-min=14.4"] if is_mac else ["-shared"]), "-fno-exceptions", "-fno-rtti", "-fvisibility=hidden", "-fno-threadsafe-statics",
             "-Wall", "-Wextra", "-Wno-unused-parameter", "-Wno-class-memaccess" if "g++" == args.cxx else "-Wno-unknown-warning-option",
             "-mcpu=apple-m1" if is_mac else "-march=x86-64-v3", "-g", f"-DTSGC_EPSILON_DEFAULT={int(args.epsilon)}"]
    flags += ["-O0", "-D_DEBUG"] if args.debug else ["-O2", "-DNDEBUG", "-flto"]
    flags += [f"-D{define}" for define in args.D]
    if args.cxx == "clang++":
        flags += ["-nostdlib++"] if is_mac else ["-fuse-ld=lld", "-nostdlib++"]
    command = [args.cxx, *flags, *map(str, sorted(SOURCE.glob("*.cpp"))), "-o", str(out)]
    result = subprocess.call(command)
    if result == 0:
        print(out)
    return result


if __name__ == "__main__":
    sys.exit(main())

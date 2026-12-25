#!/usr/bin/env python3
"""Build ts-sharp's own garbage collector (src/TsSharp.Gc) as a shared library.

    python3 scripts/build_gc.py [--out artifacts/gc] [--debug] [--epsilon]

Use it with a tssharp that was published with -p:IlcStandaloneGCSupport=true:

    DOTNET_GCPath=$PWD/artifacts/gc/libtsgc.so tssharp ...

--epsilon makes a library that never collects unless TSGC_EPSILON=0 is set: the upper limit of what a collector can reach in speed.
Linux x64 only so far. Needs clang++.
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
    ap.add_argument("--census", action="store_true", help="never collect, but write down what is dead and who refers to it: src/TsSharp.Gc/census.h")
    ap.add_argument("-D", action="append", default=[], metavar="NAME=VALUE", help="for experiments")
    args = ap.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    out = args.out / ("libtsgc-census.so" if args.census else "libtsgc-epsilon.so" if args.epsilon else "libtsgc.so")
    flags = ["-std=c++20", "-fPIC", "-shared", "-fno-exceptions", "-fno-rtti", "-fvisibility=hidden", "-fno-threadsafe-statics",
             "-Wall", "-Wextra", "-Wno-unused-parameter", "-Wno-class-memaccess" if "g++" == args.cxx else "-Wno-unknown-warning-option",
             "-march=x86-64-v3", "-g", f"-DTSGC_EPSILON_DEFAULT={int(args.epsilon)}"]
    flags += ["-O0", "-D_DEBUG"] if args.debug else ["-O2", "-DNDEBUG", "-flto"]
    flags += [f"-D{define}" for define in args.D]
    if args.census:
        flags += ["-DTSGC_CENSUS", "-fno-omit-frame-pointer"]
    if args.cxx == "clang++":
        flags += ["-fuse-ld=lld", "-nostdlib++"]
    command = [args.cxx, *flags, *map(str, sorted(SOURCE.glob("*.cpp"))), "-o", str(out)]
    result = subprocess.call(command)
    if result == 0:
        print(out)
    return result


if __name__ == "__main__":
    sys.exit(main())

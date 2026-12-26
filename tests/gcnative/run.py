#!/usr/bin/env python3
"""Builds and runs the tests of what the garbage collector needs from the system and the compiler (os.cpp). On Linux with clang, on Windows with cl.exe.

    python tests/gcnative/run.py [--cxx COMPILER]
"""
import argparse
import os
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
GC = HERE.parent.parent / "src" / "TsSharp.Gc"


def visual_studio():
    """The batch file that sets the environment for the C++ tools. NativeAOT looks for it in the same way."""
    vswhere = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
    found = subprocess.run([vswhere, "-latest", "-prerelease", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                            "-property", "installationPath"], stdout=subprocess.PIPE, text=True, check=True).stdout.strip()
    if not found:
        sys.exit("The C++ tools of Visual Studio are not installed.")
    return Path(found) / "VC" / "Auxiliary" / "Build" / "vcvarsall.bat"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--cxx")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as temp:
        program = Path(temp) / ("os.exe" if os.name == "nt" else "os")
        if os.name == "nt":
            command = (f'call "{visual_studio()}" amd64 > NUL && "{args.cxx or "cl"}" /nologo /std:c++20 /O2 /MT /W3 /arch:AVX2 /GR- /D_HAS_EXCEPTIONS=0 /D_CRT_SECURE_NO_WARNINGS '
                       f'/Fe"{program}" /Fo"{temp}\\\\" "{HERE / "os.cpp"}" "{GC / "windows" / "os.cpp"}" /Fd"{temp}\\\\" synchronization.lib')
            batch = Path(temp) / "build.cmd"
            batch.write_text("@echo off\n" + command + "\n")
            subprocess.run([batch], check=True)
        else:
            subprocess.run([args.cxx or "clang++", "-std=c++20", "-O2", "-Wall", "-march=x86-64-v3", "-pthread", HERE / "os.cpp", "-o", program], check=True)
        return subprocess.call([program])


if __name__ == "__main__":
    sys.exit(main())

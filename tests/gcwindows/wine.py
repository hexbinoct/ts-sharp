#!/usr/bin/env python3
"""Checks the Windows build of ts-sharp's garbage collector on Linux: links a NativeAOT program for Windows without anything of Microsoft's that needs
a license, and runs it with Wine. docs/GC-WINDOWS.md says what such a run can show and what it cannot.

    python3 tests/gcwindows/wine.py publish PROJECT -o DIR [-p:TsSharpGc=true ...]     like dotnet publish
    python3 tests/gcwindows/wine.py run DIR/program.exe [ARGUMENTS]                    variables that begin with TS or DOTNET_ are passed on
    python3 tests/gcwindows/wine.py os                                                 tests/gcnative
    python3 tests/gcwindows/wine.py sources                                            looks for what only clang and gcc understand

Needs (Ubuntu 24.04): apt install clang llvm lld wine64 wine gcc-mingw-w64-x86-64 g++-mingw-w64-x86-64, and git, for the headers of Microsoft's C++ library,
which are open source (github.com/microsoft/STL). All that it makes is in artifacts/gcwindows. In place of
    cl.exe      clang in its MSVC mode, but with the parts of msvc.h that are for cl.exe, and MinGW's headers for C and Windows
    ml64.exe    llvm-ml, after two changes of the text
    link.exe    lld-link, with MinGW's import libraries, and crt.cpp for the static part of the C runtime
"""
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
GC = ROOT / "src" / "TsSharp.Gc"
KIT = ROOT / "artifacts" / "gcwindows"
MINGW = Path("/usr/x86_64-w64-mingw32")
STL = "vs-2022-17.11"  # the last one that clang 18 understands
SYSTEM = ("advapi32 bcrypt crypt32 iphlpapi kernel32 mswsock ncrypt normaliz ntdll ole32 oleaut32 secur32 synchronization user32 version ws2_32 ucrt uuid").split()
MORE = ("log strnlen exp ldexp pow sqrt frexp sinh cosh tanh hypot fmod sin cos tan asin acos atan atan2 log2 log10 cbrt floor ceil modf asinh acosh atanh "
        "expf logf powf fmodf sinf cosf tanf sqrtf log2f log10f").split()  # in ucrtbase.dll, but not in MinGW's import library

HEADERS = {
    "prelude.h": """// MinGW's headers in clang's MSVC mode
#pragma once
#define _UCRT
#define _CRT_SECURE_NO_WARNINGS
#include <_mingw.h>
#undef __attribute__
#undef __MINGW_NOTHROW
#define __MINGW_NOTHROW
#undef __MINGW_ATTRIB_NORETURN
#define __MINGW_ATTRIB_NORETURN
#undef __MINGW_ATTRIB_DEPRECATED
#define __MINGW_ATTRIB_DEPRECATED
#undef __MINGW_ATTRIB_DEPRECATED_SEC_WARN
#define __MINGW_ATTRIB_DEPRECATED_SEC_WARN
#undef __MINGW_ATTRIB_DEPRECATED_MSVC2005
#define __MINGW_ATTRIB_DEPRECATED_MSVC2005
#define __CLR_OR_THIS_CALL
#define __CLRCALL_OR_CDECL __cdecl
#define __CLRCALL_PURE_OR_CDECL __cdecl
#include <sal.h>
#include <immintrin.h>
#define _INC_SETJMP // does not fit clang's intrin.h
typedef __int64 jmp_buf[32];
extern "C" __declspec(dllimport) long __stdcall SetThreadDescription(void*, const wchar_t*);
extern "C" __declspec(noreturn) void __cdecl _invoke_watson(const wchar_t*, const wchar_t*, const wchar_t*, unsigned, size_t);
""",
    "vcruntime.h": """#pragma once
#include <crtdefs.h>
#define _VCRUNTIME_H
#define _HAS_CXX17 1
#define _HAS_CXX20 1
#define _HAS_CXX23 0
#define _HAS_CXX26 0
#define _HAS_NODISCARD 1
#define _NODISCARD [[nodiscard]]
#define _CRT_STRINGIZE_(x) #x
#define _CRT_STRINGIZE(x) _CRT_STRINGIZE_(x)
#ifndef _CONCAT
#define _CONCATX(x, y) x ## y
#define _CONCAT(x, y) _CONCATX(x, y)
#endif
#ifndef _VCRTIMP
#define _VCRTIMP
#endif
#define _CRT_BEGIN_C_HEADER extern "C" {
#define _CRT_END_C_HEADER }
""",
    "vcruntime_new.h": "#pragma once\n#include <vcruntime.h>\ninline void* __cdecl operator new(size_t, void* p) noexcept { return p; }\n",
    "vcruntime_exception.h": "#pragma once\n",
}


def run(*command, **options):
    subprocess.run([str(part) for part in command], check=True, **options)


def prepare():
    """The tools, under the names that the build looks for."""
    for folder in ("include", "lib", "bin", "home"):
        (KIT / folder).mkdir(parents=True, exist_ok=True)
    if not (KIT / "stl").exists():
        run("git", "clone", "-q", "--depth", "1", "--branch", STL, "https://github.com/microsoft/STL.git", KIT / "stl", stderr=subprocess.DEVNULL)
    for name, text in HEADERS.items():
        (KIT / "include" / name).write_text(text)
    for name in SYSTEM:
        shutil.copyfile(MINGW / "lib" / f"lib{name}.a", KIT / "lib" / f"{name}.lib")
    shutil.copyfile(KIT / "lib" / "synchronization.lib", KIT / "lib" / "Synchronization.lib")
    for name in ("LIBCMT", "libcmt", "libcpmt", "OLDNAMES", "oldnames"):
        (KIT / "lib" / f"{name}.lib").write_text("!<arch>\n")
    (KIT / "lib" / "more.def").write_text("LIBRARY ucrtbase.dll\nEXPORTS\n" + "\n".join(MORE) + "\n")
    run("llvm-dlltool", "-m", "i386:x86-64", "-d", KIT / "lib" / "more.def", "-l", KIT / "lib" / "more.lib")
    run(clang(), "/c", "/O2", "/GS-", "/Zl", "--target=x86_64-pc-windows-msvc", HERE / "crt.cpp", f"/Fo{KIT / 'lib' / 'crt.obj'}")
    for name in ("cl", "ml64", "link"):
        tool = KIT / "bin" / name
        tool.write_text(f'#!/bin/sh\nexec "{sys.executable}" "{HERE / "wine.py"}" {name} "$@"\n')
        tool.chmod(0o755)


def clang(tool="clang-cl"):
    return shutil.which(tool) or shutil.which(tool + "-18") or sys.exit(tool + " is not installed")


def cl(arguments):
    # /X: no headers but these. The first ones are clang's own, which have the intrinsics.
    own = subprocess.run(["clang", "-print-resource-dir"], stdout=subprocess.PIPE, text=True, check=True).stdout.strip()
    folders = [f"{own}/include", KIT / "stl" / "stl" / "inc", KIT / "include", MINGW / "include"]
    command = [clang(), "--target=x86_64-pc-windows-msvc", "-fmsc-version=1944", "/X", *(f"-imsvc{folder}" for folder in folders),
               "/FIprelude.h", "/DTSGC_LIKE_MSVC", "-Wno-unused-command-line-argument", "-Wno-invalid-noreturn", *arguments]
    return subprocess.call([str(part) for part in command])


def ml64(arguments):
    """llvm-ml does not know "name label proc", nor SECTIONREL. The second becomes an address of 32 bits, whose relocation is then changed."""
    arguments = [a for a in arguments if a != "/Zi"]
    source, out = Path(arguments[-1]).resolve(), Path(next(a[3:] for a in arguments if a.startswith("/Fo"))).resolve()
    with tempfile.TemporaryDirectory() as temp:
        for file in [*source.parent.glob("*.asm"), *source.parent.glob("*.inc")]:
            text = re.sub(r"(?m)^(\w+) label proc", r"\1:", file.read_text()).replace("SECTIONREL ", "offset ")
            (Path(temp) / file.name).write_text(text)
        code = subprocess.call([clang("llvm-ml"), "-m64", *(a for a in arguments[:-1] if not a.startswith("/Fo")), f"/Fo{out}", source.name], cwd=temp)
        if code:
            return code
    data = bytearray(out.read_bytes())
    sections, symbols, count = struct.unpack_from("<2xH4xII", data)

    def name(i):
        at = symbols + 18 * i
        start = symbols + 18 * count + struct.unpack_from("<I", data, at + 4)[0] if data[at:at + 4] == bytes(4) else at
        return bytes(data[start:start + 40]).split(b"\0")[0]

    for section in range(sections):
        at, relocations = struct.unpack_from("<I4xH", data, 20 + 40 * section + 24)
        for relocation in range(at, at + 10 * relocations, 10):
            symbol, kind = struct.unpack_from("<IH", data, relocation + 4)
            if name(symbol) == b"tls_CurrentThread":
                if kind not in (2, 3):
                    sys.exit(f"{source.name}: a relocation of type {kind}")
                struct.pack_into("<H", data, relocation + 8, 11)  # SECREL
    out.write_bytes(data)
    return 0


def link(arguments):
    response = Path(arguments[0][1:])
    lines = response.read_text(encoding="utf-8-sig").splitlines()
    # What lld-link does not know, and what only debuggers need.
    kept = [re.sub(r"/NOEXP|/NOIMPLIB", "", line) for line in lines if not re.match(r"/SOURCELINK|/NATVIS|/DEBUG", line)]
    changed = response.with_suffix(".lld.rsp")
    changed.write_text("\n".join(kept))
    return subprocess.call([clang("lld-link"), f"@{changed}", KIT / "lib" / "crt.obj", KIT / "lib" / "more.lib", f"/libpath:{KIT / 'lib'}",
                            f"/map:{response.with_suffix('.map')}"])  # for the addresses that a debugger shows


def publish(arguments):
    prepare()
    environment = os.environ | {"PATH": f"{KIT / 'bin'}:{os.environ['PATH']}"}
    return subprocess.call(["dotnet", "publish", "-c", "Release", "-r", "win-x64", "-nologo", "-p:DisableUnsupportedError=true", "-p:IlcUseEnvironmentalTools=true",
                            *arguments], env=environment)


def wine(arguments):
    # Wine 9 crashes with some environments, so it gets nearly nothing.
    environment = {"PATH": "/usr/bin:/bin", "HOME": str(KIT / "home"), "WINEDEBUG": os.environ.get("WINEDEBUG", "-all")}
    environment |= {name: value for name, value in os.environ.items() if re.match("TS|DOTNET_", name)}
    return subprocess.call(["wine", *arguments], env=environment)


def sources(_):
    """clang accepts its own extensions also in MSVC mode. So look into the preprocessed text for what msvc.h has not replaced."""
    prepare()
    found = 0
    for file in [*GC.glob("*.cpp"), *(GC / "windows").glob("*.cpp"), GC / "link" / "select.cpp", GC / "link" / "bulk.cpp"]:
        for defines in ([], ["/DTSSHARP_NO_BARRIERS", "/DTSSHARP_NO_HEADERS"]):
            text = subprocess.run([KIT / "bin" / "cl", "/nologo", "/E", "/std:c++20", "/arch:AVX2", "/D_HAS_EXCEPTIONS=0", "/DTSGC_EPSILON_DEFAULT=0", "/DTSSHARP_LINKED",
                                   *defines, file], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, check=True).stdout
            where = ""
            for line in text.splitlines():
                if marker := re.match(r'#(?:line)? ?\d+ "(.*?)"', line):
                    where = marker[1]
                elif "TsSharp.Gc" in where and (words := set(re.findall(r"\b__(?:builtin|atomic|attribute|asm)\w*|\btypeof\b", line)) - {"__builtin_offsetof"}):
                    print(f"{where}: {', '.join(words)}: {line.strip()[:150]}")
                    found += 1
    print(f"{found} places" if found else "ok")
    return 1 if found else 0


def os_tests(_):
    prepare()
    out = KIT / "os"
    out.mkdir(exist_ok=True)
    (out / "main.cpp").write_text('int main(); extern "C" int wmain(int, wchar_t**, wchar_t**) { return main(); }\n')
    flags = ["/nologo", "/c", "/std:c++20", "/O2", "/MT", "/W3", "/arch:AVX2", "/GR-", "/GS-", "/D_HAS_EXCEPTIONS=0"]
    objects = []
    for source in (ROOT / "tests" / "gcnative" / "os.cpp", GC / "windows" / "os.cpp", out / "main.cpp"):
        objects.append(out / f"{len(objects)}.obj")
        run(KIT / "bin" / "cl", *flags, source, f"/Fo{objects[-1]}")
    run(clang("lld-link"), "/entry:wmainCRTStartup", "/subsystem:console", f"/out:{out / 'os.exe'}", *objects, KIT / "lib" / "crt.obj", KIT / "lib" / "more.lib",
        f"/libpath:{KIT / 'lib'}", "ucrt.lib", "kernel32.lib", "synchronization.lib", "/nodefaultlib:libucrt.lib")
    return wine([out / "os.exe"])


if __name__ == "__main__":
    commands = {"publish": publish, "run": wine, "os": os_tests, "sources": sources, "cl": cl, "ml64": ml64, "link": link}
    if len(sys.argv) < 2 or sys.argv[1] not in commands:
        sys.exit(__doc__)
    sys.exit(commands[sys.argv[1]](sys.argv[2:]))

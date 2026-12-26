"""Check what src/TsSharp.Gc relies on in a version of .NET, before the program is built with that version.

    python scripts/check_gc_runtime.py [--version 11.0.2] [--source DIR | --no-source] [--accept]

The collector is linked into the program in the place of .NET's. It knows where the runtime keeps what, replaces some of its functions, and
changes compiled code (docs/GC-RUNTIME.md). If .NET changes there, a program can still build and start, and destroy its heap later. So the build
refuses every version but the one that was tested (TsSharp.Gc.targets), and this script looks for what has changed:

  layouts   of what both sides use: classes with their virtual functions, structs, enums. Those of the runtime are read from the
            debug information in its libraries, ours from the collector, compiled from its copy of .NET's headers
  code      the assembly functions of the runtime that ours replace must be the ones that ours were written for
  symbols   the functions that ours replace are there, and libstandalonegc has no others
  corelib   the class that takes the place of ObjectHeader in CoreLib fits, and nobody else uses object headers there
  sources   files of dotnet/runtime at the tag of that version: which of them have changed since the tested version, and what
            to look at in them. From GitHub, or from --source, a checkout

The exit code is 1 if anything has changed. When all of it has been looked at, and the tests of docs/GC-TESTS.md pass with
-p:TsSharpGcAnyRuntime=true: put the version into TsSharp.Gc.targets, and run this with --accept, which writes the new state into
src/TsSharp.Gc/runtime-contracts.json. Needs clang and its tools (llvm-dwarfdump, llvm-objdump, llvm-nm), and for "corelib" the .NET SDK.
"""
import argparse
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
COLLECTOR = ROOT / "src" / "TsSharp.Gc"
CONTRACTS = COLLECTOR / "runtime-contracts.json"
PACKAGES = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget" / "packages"))

# What both sides have a declaration of, and must understand in the same way. (IGCToCLR, the way back, is not among them: link/select.cpp has both
# sides of it, and calls functions of the runtime that the linker finds by their names and parameters.)
SHARED = ["IGCHeap", "IGCHandleManager", "IGCHandleStore", "gc_alloc_context", "ScanContext", "WriteBarrierParameters", "WriteBarrierOp",
          "segment_info", "GCConfigurationType", "start_no_gc_region_status", "end_no_gc_region_status", "GC_ALLOC_FLAGS", "collection_mode", "gc_kind"]
# Constants of enums without a name.
CONSTANTS = [f"HNDTYPE_{n}" for n in ("WEAK_SHORT", "WEAK_LONG", "STRONG", "PINNED", "VARIABLE", "REFCOUNTED", "DEPENDENT", "WEAK_NATIVE_COM", "WEAK_INTERIOR_POINTER")]

# What only the runtime declares, and we have as numbers: (class, member) -> where it must be, and who knows that.
NUMBERS = {
    ("RuntimeThreadLocals", "m_eeAllocContext"): (0, "link/alloc.S: tls_CurrentThread is also the address of ee_alloc_context"),
    ("ee_alloc_context", "combined_limit"): (0, "link/alloc.S: LIMIT; link/barriers.S: RUN_END"),
    ("ee_alloc_context", "m_rgbAllocContextBuffer"): (8, "link/alloc.S: NEXT; link/barriers.S: RUN_START, 40 bytes further"),
    ("MethodTable", "m_uBaseSize"): (4, "link/alloc.S: BASE_SIZE; runtime.h: MethodTable"),
}
# Enumerators in classes that we have as numbers in runtime.h.
FLAGS = {"HasPointersFlag": 0x01000000, "HasComponentSizeFlag": 0x80000000, "HasCriticalFinalizerFlag": 0x2}

REPLACED_FILES = {"AllocFast.S.o": "link/alloc.S does the same work with the same registers", "WriteBarriers.S.o": "link/barriers.S has all of its symbols"}
REPLACED = ["RhpNewFast", "RhpNewArrayFast", "RhpNewPtrArrayFast", "RhNewString", "RhBulkMoveWithWriteBarrier", "RhpGetNextFinalizableObject", "tls_CurrentThread"]
SELECTOR = ["GCHeapUtilities::RecordEventStateChange(bool, GCEventKeyword, GCEventLevel)", "InitializeGCEventLock()", "InitializeGCSelector()"]

# The classes of CoreLib that call ObjectHeader. SyncTable is only called by ObjectHeader itself, so it is not used any more.
HEADER_USERS = "System.Runtime.CompilerServices.RuntimeHelpers,System.Threading.Monitor,System.Threading.SyncTable"

SOURCES = {
    "src/coreclr/gc/gcinterface.h": "interface/ has a copy. Constants (GC_CALL_*, GC_ALLOC_*) are not in \"layouts\"",
    "src/coreclr/gc/gcinterface.ee.h": "interface/ has a copy",
    "src/coreclr/gc/gcinterface.dac.h": "interface/ has a copy",
    "src/coreclr/gc/env/gcenv.ee.h": "interface/ has a copy",
    "src/coreclr/gc/env/gctoeeinterface.standalone.inl": "interface/ has a copy",
    "src/coreclr/nativeaot/Runtime/clrgc.disabled.cpp": "link/select.cpp takes the place of this file",
    "src/coreclr/runtime/amd64/AllocFast.S": "link/alloc.S",
    "src/coreclr/runtime/amd64/WriteBarriers.S": "link/barriers.S",
    "src/coreclr/nativeaot/Runtime/AsmOffsets.h": "offsets that link/alloc.S and barriers.S have as numbers",
    "src/coreclr/nativeaot/Runtime/inc/MethodTable.h": "runtime.h: the flags and sizes of a type",
    "src/coreclr/nativeaot/Runtime/ObjectLayout.h": "who uses the header of an object",
    "src/coreclr/nativeaot/Runtime/ObjectLayout.cpp": "who uses the header of an object",
    "src/coreclr/nativeaot/Runtime/MiscHelpers.cpp": "who uses the header of an object",
    "src/coreclr/nativeaot/Runtime/FinalizerHelpers.cpp": "RhpGetNextFinalizableObject reads the header; link/select.cpp has its own",
    "src/coreclr/nativeaot/Runtime/GCHelpers.cpp": "GcAllocInternal: which size it asks for, and what it does with the memory; how objects of the program are announced",
    "src/coreclr/nativeaot/Runtime/GCMemoryHelpers.cpp": "RhBulkMoveWithWriteBarrier; link/bulk.cpp has its own",
    "src/coreclr/nativeaot/Runtime/GcEnum.cpp": "guesses outside of g_lowest_address and g_highest_address are ignored",
    "src/coreclr/nativeaot/Runtime/EHHelpers.cpp": "a store to null: the labels RhpAssignRefAVLocation and others",
    "src/coreclr/nativeaot/Runtime/gcenv.ee.cpp": "what the collector's calls do: GcScanRoots, SuspendEE, EagerFinalized, StompWriteBarrier",
    "src/coreclr/nativeaot/Runtime/HandleTableHelpers.cpp": "the runtime reads the object of a handle at its beginning",
    "src/coreclr/nativeaot/System.Private.CoreLib/src/System/Threading/ObjectHeader.NativeAot.cs": "tools/corelib/patch/ObjectHeader.cs takes the place of this class",
    "src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/CompilerServices/RuntimeHelpers.NativeAot.cs": "hash codes, and TryGetHashCode = 0",
    "src/coreclr/jit/targetamd64.h": "which registers a write barrier gets and may change (REG_WRITE_BARRIER_DST, RBM_CALLEE_TRASH_WRITEBARRIER)",
    "src/coreclr/jit/gcinfo.cpp": "gcIsWriteBarrierCandidate: which stores get a barrier",
}


def output(*command, **options):
    return subprocess.run([str(c) for c in command], check=True, capture_output=True, text=True, **options).stdout


# ---------------------------------------------------------------- Layouts, from debug information

def layouts(file, names):
    """name -> {"size": n, "fields": {name: [offset, type]}, "virtual": {place: signature}, "values": {name: value}}, the first complete one of each name."""
    text = output("llvm-dwarfdump", "--show-children", *[f"--name={n}" for n in names], file)
    found = {}
    for block in re.split(r"\n(?=0x[0-9a-f]+: DW_TAG)", text):
        # Each entry: depth, tag, attributes.
        entries = []
        for entry in re.split(r"\n\n", block):
            head = re.search(r"^0x[0-9a-f]+:( +)DW_TAG_(\w+)", entry, re.M)
            if head:
                entries.append((len(head[1]) // 2, head[2], dict(re.findall(r"^\s+DW_AT_(\w+)\t\((.*)\)$", entry, re.M))))
        if not entries or entries[0][1] not in ("structure_type", "class_type", "enumeration_type"):
            continue
        name = entries[0][2].get("name", "").strip('"')
        if name not in names or name in found or "declaration" in entries[0][2]:
            continue
        layout = {"size": int(entries[0][2].get("byte_size", "0"), 16), "fields": {}, "virtual": {}, "values": {}}
        function = None
        for depth, tag, attributes in entries[1:]:
            own = attributes.get("name", "").strip('"')
            type_name = re.sub(r'^0x[0-9a-f]+ "?|"$', "", attributes.get("type", ""))
            if tag == "member" and depth == 1 and "data_member_location" in attributes:
                layout["fields"][own] = [int(attributes["data_member_location"], 16), type_name]
            elif tag == "enumerator":
                value = attributes["const_value"]
                layout["values"][own] = int(value, 0) & 0xFFFFFFFF
            elif tag == "subprogram" and depth == 1:
                function = None
                place = re.search(r"DW_OP_constu (0x[0-9a-f]+)", attributes.get("vtable_elem_location", ""))
                if place:
                    function = int(place[1], 16)
                    layout["virtual"][function] = [type_name, own]
            elif tag == "formal_parameter" and function is not None and "artificial" not in attributes:
                layout["virtual"][function].append(type_name)
        found[name] = layout
    return found


def constants(file, names):
    text = output("llvm-dwarfdump", *[f"--name={n}" for n in names], file)
    return {name: int(value, 0) & 0xFFFFFFFF for name, value in re.findall(r'DW_AT_name\t\("(\w+)"\)\s+DW_AT_const_value\t\(([-\w]+)\)', text)}


def describe(value):
    return f"{value[0]} {value[1]}({', '.join(value[2:])})" if value else "nothing"


def check_layouts(runtime, complain):
    with tempfile.TemporaryDirectory() as folder:
        mine = Path(folder) / "ours.o"
        subprocess.run(["clang++", "-std=c++20", "-g", "-fno-eliminate-unused-debug-types", "-fno-exceptions", "-fno-rtti", "-fstandalone-debug", "-march=x86-64-v3", "-DTSGC_EPSILON_DEFAULT=0",
                        "-c", COLLECTOR / "interface.cpp", "-o", mine], check=True)
        ours = layouts(mine, SHARED)
        our_constants = constants(mine, CONSTANTS)
    flags = constants(runtime / "libRuntime.ServerGC.a", [*FLAGS, *CONSTANTS])
    for name, value in {**FLAGS, **our_constants}.items():
        if flags.get(name) != value:
            complain(f"{name} is {flags.get(name)}, and ours {value}: runtime.h, interface/gcinterface.h")
    theirs = layouts(runtime / "libRuntime.ServerGC.a", SHARED + sorted({c for c, _ in NUMBERS}))
    for name in SHARED:
        if name not in ours or name not in theirs:
            complain(f"{name}: is not in {'our interface/' if name in theirs else 'the runtime'} any more")
            continue
        a, b = ours[name], theirs[name]
        if a["size"] != b["size"]:
            complain(f"{name}: {b['size']} bytes, and ours {a['size']}")
        for key in list(b["values"]) + [k for k in a["values"] if k not in b["values"]]:
            if a["values"].get(key) != b["values"].get(key):
                complain(f"{name}::{key} is {b['values'].get(key)}, and ours {a['values'].get(key)}")
        x, y = ({at: (kind, field) for field, (at, kind) in t["fields"].items()} for t in (a, b))
        for at in sorted(set(x) | set(y)):
            if x.get(at) != y.get(at) and not (at in x and at in y and x[at][0] == y[at][0] and "_unused" in x[at][1] + y[at][1]):
                complain(f"{name}, at {at}: {' '.join(y.get(at, ['nothing']))}, and ours {' '.join(x.get(at, ['nothing']))}")
        for place in sorted(set(a["virtual"]) | set(b["virtual"])):
            x, y = a["virtual"].get(place), b["virtual"].get(place)
            if x != y:
                complain(f"{name}, virtual function {place}: {describe(y)}, and ours {describe(x)}")
    for (owner, member), (offset, who) in NUMBERS.items():
        real = theirs.get(owner, {"fields": {}})["fields"].get(member, [None])[0]
        if real != offset:
            complain(f"{owner}::{member} is at {real}, and not at {offset}: {who}")
    functions = sum(len(t["virtual"]) for t in theirs.values())
    return f"{len([n for n in SHARED if n in theirs])} types with {functions} virtual functions, {len(NUMBERS)} offsets, {len(flags)} constants"


# ---------------------------------------------------------------- Code and symbols

def code_of(runtime, member):
    """The instructions of an object file, as text without addresses and bytes."""
    with tempfile.TemporaryDirectory() as folder:
        subprocess.run(["llvm-ar", "x", runtime / "libRuntime.ServerGC.a", member], cwd=folder, check=True)
        text = output("llvm-objdump", "-d", "-r", "--no-show-raw-insn", "--no-leading-addr", member, cwd=folder)
    return [line.strip() for line in text.splitlines() if line.strip() and "file format" not in line]


def check_symbols(runtime, complain):
    defined = set(re.findall(r"^\S+ [TWDBu] (.+)$", output("llvm-nm", "-C", "--defined-only", runtime / "libRuntime.ServerGC.a"), re.M))
    for name in REPLACED:
        if name not in defined:
            complain(f"libRuntime has no {name} any more")
    selector = sorted(re.findall(r"^\S+ [TWDB] (.+)$", output("llvm-nm", "-C", "--defined-only", runtime / "libstandalonegc-disabled.a"), re.M))
    if selector != SELECTOR:
        complain(f"libstandalonegc-disabled defines {', '.join(selector)}: link/select.cpp must define the same")


def check_corelib(runtime, complain):
    dotnet = os.environ.get("DOTNET_HOST_PATH", "dotnet")
    with tempfile.TemporaryDirectory() as folder:
        for tool in ("patch", "graft"):
            subprocess.run([dotnet, "build", ROOT / "tools" / "corelib" / tool / f"{tool}.csproj", "-c", "Release", "-v:q", "-nologo", "-o", Path(folder) / tool],
                           check=True, stdout=subprocess.DEVNULL)
        done = subprocess.run([dotnet, Path(folder) / "graft" / "graft.dll", Path(folder) / "patch" / "patch.dll", runtime / "System.Private.CoreLib.dll", Path(folder) / "out.dll", HEADER_USERS],
                              capture_output=True, text=True)
        if done.returncode:
            complain((done.stderr or done.stdout).strip())


# ---------------------------------------------------------------- Sources

def source_hash(args, path):
    if args.source:
        file = args.source / path
        data = file.read_bytes() if file.exists() else None
    else:
        try:
            with urllib.request.urlopen(f"https://raw.githubusercontent.com/dotnet/runtime/v{args.version}/{path}", timeout=60) as answer:
                data = answer.read()
        except urllib.error.HTTPError as e:
            if e.code != 404:
                raise
            data = None
    return data and hashlib.sha256(data.replace(b"\r\n", b"\n")).hexdigest()


def tested_version():
    return re.search(r"tested with the \.NET runtime ([\w.-]+),", (COLLECTOR / "link" / "TsSharp.Gc.targets").read_text())[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--version", default=tested_version(), help="of the package Microsoft.NETCore.App.Runtime.NativeAOT.linux-x64; the tested one if not given")
    parser.add_argument("--runtime", type=Path, help="the folder with its libraries, if it is not where NuGet puts it")
    parser.add_argument("--source", type=Path, help="a checkout of dotnet/runtime at the tag of the version, instead of GitHub")
    parser.add_argument("--no-source", action="store_true")
    parser.add_argument("--accept", action="store_true", help="this version was looked at and tested: write down its state")
    args = parser.parse_args()
    runtime = args.runtime or PACKAGES / "microsoft.netcore.app.runtime.nativeaot.linux-x64" / args.version / "runtimes" / "linux-x64" / "native"
    if not runtime.exists():
        sys.exit(f"{runtime} is not there. A publish with that version of the SDK downloads it (without TsSharpGc)")
    known = json.loads(CONTRACTS.read_text()) if CONTRACTS.exists() else {"code": {}, "sources": {}}
    now = {"version": args.version, "code": {}, "sources": {}}
    problems = 0

    def part(name, check):
        nonlocal problems
        found = []
        note = check(found.append)
        problems += len(found)
        print(f"{'CHANGED' if found else 'ok':<8}{name}{': ' + note if note else ''}", flush=True)
        for line in found:
            print(f"        {line}", flush=True)

    def code(complain):
        for member, why in REPLACED_FILES.items():
            lines = code_of(runtime, member)
            now["code"][member] = hashlib.sha256("\n".join(lines).encode()).hexdigest()
            if known["code"].get(member) != now["code"][member]:
                complain(f"{member} has other instructions: {why}")

    def sources(complain):
        for path, why in SOURCES.items():
            now["sources"][path] = source_hash(args, path)
            if not now["sources"][path] or known["sources"].get(path) != now["sources"][path]:
                complain(f"{path}{'' if now['sources'][path] else ' is gone'}: {why}")
        return f"{len(SOURCES)} files"

    print(f".NET runtime {args.version}, against {known.get('version')}")
    part("layouts", lambda complain: check_layouts(runtime, complain))
    part("code", code)
    part("symbols", lambda complain: check_symbols(runtime, complain))
    part("corelib", lambda complain: check_corelib(runtime, complain))
    if args.no_source:
        now["sources"] = known["sources"]
    else:
        part("sources", sources)
    if args.accept:
        if args.version != tested_version():
            sys.exit("TsSharp.Gc.targets names another version. Change it there first, after the tests of docs/GC-TESTS.md")
        CONTRACTS.write_text(json.dumps(now, indent=2) + "\n")
        print(f"written: {CONTRACTS.relative_to(ROOT)}")
        return 0
    if problems:
        print(f"\n{problems} things to look at before the collector may be used with {args.version} (docs/GC-RUNTIME.md, \"With a new .NET version\")")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())

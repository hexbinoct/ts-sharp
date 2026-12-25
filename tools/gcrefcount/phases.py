"""Writes which addresses of the program belong to which part of the compiler, for TSGC_CENSUS_PHASES: python3 phases.py tssharp.dbg > phases.txt"""
import re
import subprocess
import sys

PHASES = [(1, "Parsing|Scanning"), (2, "Binding"), (3, "Checking|PseudoChecking"),
          (4, "Transformers|Printing|SourceMap|Compiling_Emitter|Execute_Incremental"),
          (5, "LanguageServices|Projects|Formatting|AstNav|Lsp|JsonRpc")]
functions = []
for line in subprocess.run(["nm", "-n", sys.argv[1]], capture_output=True, text=True, check=True).stdout.splitlines():
    address, kind, name = line.rsplit(" ", 2) if line[0] != " " else ("", "", "")
    if kind in ("t", "T"):
        functions.append((int(address, 16), next((phase for phase, names in PHASES if re.match(f"TsSharp_Compiler_TsSharp_(?:{names})_", name)), 0)))
start, current = 0, 0
for address, phase in functions:
    if phase != current:
        if current:
            print(f"{start:x} {address:x} {current}")
        start, current = address, phase

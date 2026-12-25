"""Writes the types of the program with their addresses and fields, for analyze: python3 names.py tssharp.dbg > names.txt

    T name size base        a type; base: "-" if there is none
    M name offset type      a field of the type before it. A type that ends in "&" is a reference
    V address name          the address of a type (its MethodTable)
"""
import re
import subprocess
import sys

path = sys.argv[1]
SHORT = re.compile("TsSharp_Compiler_TsSharp_|S_P_CoreLib_System_Collections_(?:Generic|Concurrent)_|S_P_CoreLib_System_|S_P_CoreLib_|System_Collections_Immutable_System_Collections_Immutable_")


def short(name):
    return SHORT.sub("", name).replace(" ", "_")


types = {}  # name -> (size, base, members)
current = None  # [name, size, base, members]
what = None
depth = 0
process = subprocess.Popen(["llvm-dwarfdump", "--debug-info", path], stdout=subprocess.PIPE, text=True)
START = re.compile(r"0x[0-9a-f]+:( +)(DW_TAG_\w+|NULL)")


def finish():
    if current and current[1] is not None and current[0] not in types:
        types[current[0]] = current[1:]


for line in process.stdout:
    if match := START.match(line):
        level, tag = len(match[1]), match[2]
        if tag in ("DW_TAG_class_type", "DW_TAG_structure_type"):
            finish()
            current, depth, what = [None, None, None, []], level, "type"
        elif current and level > depth and tag in ("DW_TAG_member", "DW_TAG_inheritance"):
            what = tag[7:]
            field = [None, None, None]
        elif level <= depth:
            finish()
            current = what = None
        else:
            what = None
        continue
    if not what:
        continue
    line = line.strip()
    if line.startswith("DW_AT_name"):
        name = line.split('"')[1]
        if what == "type":
            current[0] = short(name)
        else:
            field[0] = name
    elif line.startswith("DW_AT_byte_size") and what == "type":
        current[1] = int(line.split("(")[1].rstrip(")"), 16)
    elif line.startswith("DW_AT_type"):
        name = short(line.split('"')[1]) if '"' in line else "?"
        if what == "inheritance":
            current[2] = name
        elif what == "member":
            field[2] = name.replace("_&", "&")
    elif line.startswith("DW_AT_data_member_location") and what == "member":
        field[1] = int(line.split("(")[1].rstrip(")"), 16)
        current[3].append(tuple(field))
finish()
for name, (size, base, members) in types.items():
    print("T", name, size, base or "-")
    for field in members:
        print("M", field[0], field[1], field[2])
for line in subprocess.run(["nm", path], capture_output=True, text=True, check=True).stdout.splitlines():
    address, _, name = line.partition(" ")
    if match := re.match(r". _ZTV\d+(.*)", name):
        print("V", int(address, 16), short(match[1]))

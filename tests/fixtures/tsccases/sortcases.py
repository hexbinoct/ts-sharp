#!/usr/bin/env python3
"""Sorts the JSON lines written by zz_runner.go.txt into one deterministic cases.json (one case per line)."""
import json
import sys

cases = [json.loads(line) for line in open(sys.argv[1], encoding="utf-8") if line.strip()]
cases.sort(key=lambda c: (c["subfolder"], c["scenario"], c["subScenario"]))
with open(sys.argv[2], "w", encoding="utf-8", newline="\n") as out:
    out.write("[\n")
    for i, c in enumerate(cases):
        c["files"] = dict(sorted(c["files"].items()))
        out.write(json.dumps(c, ensure_ascii=False, sort_keys=False))
        out.write(",\n" if i + 1 < len(cases) else "\n")
    out.write("]\n")
print(f"{len(cases)} cases", file=sys.stderr)

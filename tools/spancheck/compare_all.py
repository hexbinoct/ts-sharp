"""scripts/compare_builds.py for each measuring compiler against "new", over the four work folders.

python compare_all.py OUT.log [--type-fest]
"""
import subprocess
import sys
from pathlib import Path

REPO = Path("F:/ru/myprojects/dec/ts-sharp")
WORK = Path("E:/claude-tmp/ts-sharp-windows")
BIN = WORK / "checker" / "bin"
GROUPS = [("a", "ts6,ts6-build"), ("b", "vscode-languageserver"), ("c", "react-hook-form,ky,zustand"), ("d", "yjs,class-validator")]
out = Path(sys.argv[1])
type_fest = "--type-fest" in sys.argv
with out.open("a", encoding="utf-8") as log:
    for v in ["base", "no-tables", "no-hint", "no-list", "no-sort", "no-template", "no-keys"]:
        for folder, only in ([("d", "type-fest")] if type_fest else GROUPS):
            p = subprocess.run([sys.executable, "-X", "utf8", str(REPO / "scripts" / "compare_builds.py"), "--projects", str(WORK / folder / "src"),
                                "--only", only, str(BIN / v / "tssharp.exe"), str(BIN / "new" / "tssharp.exe")],
                               capture_output=True, text=True, encoding="utf-8", errors="replace")
            log.write(f"== {v} against new, {only}: exit {p.returncode}\n{p.stdout}{p.stderr[-1500:]}")
            log.flush()

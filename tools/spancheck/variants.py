"""Publish the compilers for measuring each idea of wip/span-checker-review by itself.

python variants.py REVISION [names...]

Each variant is a worktree under checker/wt/<name> at REVISION, with the source part of some commits reverted, published
with NativeAOT to checker/bin/<name>/tssharp.exe. "base" is main at the merge.
"""
import subprocess
import sys
from pathlib import Path

REPO = Path("F:/ru/myprojects/dec/ts-sharp")
HERE = Path("E:/claude-tmp/ts-sharp-windows/checker")
VARIANTS = {
    "base": ("5ae7010", []),
    "new": (None, []),
    "no-tables": (None, ["cb001c0"]),
    "no-hint": (None, ["d22b59e", "f2c4222", "74a9b1b"]),
    "no-list": (None, ["4a2b4ed"]),
    "no-sort": (None, ["1593d50", "6d38832"]),
    "no-template": (None, ["356ec38"]),
}


def git(*args, cwd=REPO, **kw):
    return subprocess.run(["git", *args], cwd=cwd, check=True, **kw)


def main():
    rev = sys.argv[1]
    names = sys.argv[2:] or list(VARIANTS)
    for name in names:
        at, reverts = VARIANTS[name]
        wt = HERE / "wt" / name
        if wt.exists():
            git("-C", str(wt), "checkout", "-q", "--detach", at or rev)
            git("-C", str(wt), "reset", "-q", "--hard")
        else:
            git("worktree", "add", "-q", "--detach", str(wt), at or rev)
        for c in reverts:
            patch = subprocess.run(["git", "diff", f"{c}^", c, "--", "src"], cwd=REPO, check=True, capture_output=True).stdout
            subprocess.run(["git", "apply", "-R", "--3way"], cwd=wt, input=patch, check=True)
        out = HERE / "bin" / name
        subprocess.run(["dotnet", "publish", str(wt / "src" / "TsSharp.Cli"), "-c", "Release", "-r", "win-x64",
                        "-o", str(out), "-nologo", "-v:q"], check=True)
        head = subprocess.run(["git", "-C", str(wt), "rev-parse", "--short", "HEAD"], capture_output=True, text=True).stdout.strip()
        (out / "variant.txt").write_text(f"{name}: {head}, reverted {' '.join(reverts) or 'nothing'}\n"
                                         + subprocess.run(["git", "-C", str(wt), "diff", "--stat", "HEAD"],
                                                          capture_output=True, text=True).stdout)
        print(f"{name}: published", flush=True)


main()
